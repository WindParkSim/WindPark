using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using WindPark.Persistence;
using Xunit;

namespace WindPark.Tests;

/// <summary>
/// BL-166 headless deterministic regression tests covering Rotor Lock Pin, Rotor Indexing,
/// Manual Feather (88°), Full-Stroke Pitch Exercise, hybrid blade pitch asymmetry coupling,
/// -5°/+5° wake steering, LOTO pin auto-securing compatibility, and SaveGameMigrator parity.
/// </summary>
public sealed class TurbinePositionControlsTests
{
    private static (SimulationOrchestrator Orch, string TurbineId) CreateLiveOrch(ulong seed = 166001UL)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.5);
        var orch = new SimulationOrchestrator(
            masterSeed: seed,
            simulatedMinutesPerTick: 1,
            initialState: world,
            engines:
            [
                new WeatherSiteEngine(),
                new TurbineSubsystemsEngine(),
                new PlantBessGridEngine(),
                new WorkFleetEmergencyEngine(),
                new ChaosEngine()
            ],
            enforceWallClockWatchdog: false);
        return (orch, world.TurbineFleet.Turbines[0].TurbineId);
    }

    private static async Task StepTicksAsync(SimulationOrchestrator orch, int count)
    {
        for (int i = 0; i < count; i++)
        {
            await orch.StepTickAsync();
        }
    }

    private static async Task ParkUnitToZeroRpmAsync(SimulationOrchestrator orch, string turbineId)
    {
        orch.EnqueueCommand(new CommandEnvelope(
            $"park-{turbineId}", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR,
            EngineId.TURBINE_SUBSYSTEMS, turbineId, CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK,
            new Dictionary<string, string>()));
        for (int i = 0; i < 40; i++)
        {
            await orch.StepTickAsync();
            var u = orch.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == turbineId);
            if (u.ParkedByOperator && u.TransitionPhase == TurbineTransitionPhase.NONE && u.SafeTelemetry.RotorRpm <= 0.05)
            {
                return;
            }
        }
        throw new InvalidOperationException($"Unit {turbineId} failed to reach parked 0 RPM within 40 ticks.");
    }

    [Fact]
    public async Task RotorLockPin_And_RotorIndex_EnforceParkedAndInterlockRules()
    {
        var (orch, tid) = CreateLiveOrch();
        await using var _ = orch;
        await orch.StepTickAsync();

        // Spinning unit MUST reject Rotor Lock Pin & Indexing
        orch.EnqueueCommand(new CommandEnvelope(
            "pin-spin", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR,
            EngineId.TURBINE_SUBSYSTEMS, tid, CommandType.SET_TURBINE_ROTOR_LOCK_PIN,
            new Dictionary<string, string> { ["engaged"] = "true" }));
        await orch.StepTickAsync();
        Assert.False(orch.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == tid).RotorLockPinEngaged);

        // Park unit to 0.0 RPM
        await ParkUnitToZeroRpmAsync(orch, tid);

        // Index 60° (2-tick slew)
        orch.EnqueueCommand(new CommandEnvelope(
            "idx-60", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR,
            EngineId.TURBINE_SUBSYSTEMS, tid, CommandType.COMMAND_TURBINE_ROTOR_INDEX,
            new Dictionary<string, string> { ["mode"] = "ABSOLUTE", ["angleDeg"] = "60" }));
        await orch.StepTickAsync();
        Assert.Equal(TurbineTransitionPhase.ROTOR_INDEXING, orch.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == tid).TransitionPhase);
        await orch.StepTickAsync();
        var afterIdx = orch.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == tid);
        Assert.Equal(TurbineTransitionPhase.NONE, afterIdx.TransitionPhase);
        Assert.Equal(60.0, afterIdx.SafeTelemetry.RotorHubAzimuthDeg, precision: 1);
        Assert.True(afterIdx.SafeTelemetry.HoldingBrakeEngaged);

        // Engage Rotor Lock Pin -> blocks Indexing and Spin-Up / Run
        orch.EnqueueCommand(new CommandEnvelope(
            "pin-on", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR,
            EngineId.TURBINE_SUBSYSTEMS, tid, CommandType.SET_TURBINE_ROTOR_LOCK_PIN,
            new Dictionary<string, string> { ["engaged"] = "true" }));
        await orch.StepTickAsync();
        Assert.True(orch.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == tid).EffectiveRotorLockPinEngaged);

        orch.EnqueueCommand(new CommandEnvelope(
            "idx-blocked", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR,
            EngineId.TURBINE_SUBSYSTEMS, tid, CommandType.COMMAND_TURBINE_ROTOR_INDEX,
            new Dictionary<string, string> { ["mode"] = "JOG", ["angleDeg"] = "15" }));
        orch.EnqueueCommand(new CommandEnvelope(
            "run-blocked", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR,
            EngineId.TURBINE_SUBSYSTEMS, tid, CommandType.COMMAND_TURBINE_RESTART,
            new Dictionary<string, string>()));
        await orch.StepTickAsync();
        var blocked = orch.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == tid);
        Assert.Equal(TurbineTransitionPhase.NONE, blocked.TransitionPhase);
        Assert.True(blocked.ParkedByOperator);

        // Release Pin -> Jog +15° succeeds (60 -> 75)
        orch.EnqueueCommand(new CommandEnvelope(
            "pin-off", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR,
            EngineId.TURBINE_SUBSYSTEMS, tid, CommandType.SET_TURBINE_ROTOR_LOCK_PIN,
            new Dictionary<string, string> { ["engaged"] = "false" }));
        await orch.StepTickAsync();
        orch.EnqueueCommand(new CommandEnvelope(
            "jog-15", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR,
            EngineId.TURBINE_SUBSYSTEMS, tid, CommandType.COMMAND_TURBINE_ROTOR_INDEX,
            new Dictionary<string, string> { ["mode"] = "JOG", ["angleDeg"] = "15" }));
        await StepTicksAsync(orch, 2);
        Assert.Equal(75.0, orch.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == tid).SafeTelemetry.RotorHubAzimuthDeg, precision: 1);

        // LOTO ON auto-secures EffectiveRotorLockPinEngaged without mutating manual RotorLockPinEngaged
        orch.EnqueueCommand(new CommandEnvelope(
            "loto-on", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR,
            EngineId.TURBINE_SUBSYSTEMS, tid, CommandType.ENGAGE_TURBINE_LOTO,
            new Dictionary<string, string>()));
        await StepTicksAsync(orch, 3);
        var lotoUnit = orch.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == tid);
        Assert.True(lotoUnit.EffectiveRotorLockPinEngaged);
        Assert.False(lotoUnit.RotorLockPinEngaged);
    }

    [Fact]
    public async Task ManualFeather_BlocksRestart_And_PitchExercise_RunsThreeTickCycle()
    {
        var (orch, tid) = CreateLiveOrch(166002UL);
        await using var _ = orch;
        await orch.StepTickAsync();

        // Manual Feather (88°) from running spins down and holds ManualFeatherOverride
        orch.EnqueueCommand(new CommandEnvelope(
            "mf-on", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR,
            EngineId.TURBINE_SUBSYSTEMS, tid, CommandType.SET_TURBINE_PITCH_MANUAL_FEATHER,
            new Dictionary<string, string> { ["enabled"] = "true" }));
        for (int i = 0; i < 40; i++)
        {
            await orch.StepTickAsync();
            var u = orch.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == tid);
            if (u.ParkedByOperator && u.TransitionPhase == TurbineTransitionPhase.NONE) break;
        }
        var feathered = orch.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == tid);
        Assert.True(feathered.ManualFeatherOverride);
        Assert.Equal(88.0, feathered.SafeTelemetry.PitchAngleDeg, precision: 1);

        // Restart MUST be blocked while ManualFeatherOverride is active
        orch.EnqueueCommand(new CommandEnvelope(
            "restart-blk", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR,
            EngineId.TURBINE_SUBSYSTEMS, tid, CommandType.COMMAND_TURBINE_RESTART,
            new Dictionary<string, string>()));
        await orch.StepTickAsync();
        Assert.True(orch.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == tid).ParkedByOperator);

        // Full-Stroke Pitch Exercise (88° -> 44° -> 0° -> 88°)
        orch.EnqueueCommand(new CommandEnvelope(
            "ex-start", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR,
            EngineId.TURBINE_SUBSYSTEMS, tid, CommandType.COMMAND_TURBINE_PITCH_EXERCISE,
            new Dictionary<string, string>()));
        await orch.StepTickAsync();
        Assert.Equal(44.0, orch.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == tid).SafeTelemetry.PitchAngleDeg, precision: 1);
        await orch.StepTickAsync();
        Assert.Equal(0.0, orch.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == tid).SafeTelemetry.PitchAngleDeg, precision: 1);
        await orch.StepTickAsync();
        var afterEx = orch.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == tid);
        Assert.Equal(TurbineTransitionPhase.NONE, afterEx.TransitionPhase);
        Assert.Equal(88.0, afterEx.SafeTelemetry.PitchAngleDeg, precision: 1);

        // Restore Auto Pitch -> Restart succeeds
        orch.EnqueueCommand(new CommandEnvelope(
            "mf-off", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR,
            EngineId.TURBINE_SUBSYSTEMS, tid, CommandType.SET_TURBINE_PITCH_MANUAL_FEATHER,
            new Dictionary<string, string> { ["enabled"] = "false" }));
        await orch.StepTickAsync();
        Assert.False(orch.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == tid).ManualFeatherOverride);
        orch.EnqueueCommand(new CommandEnvelope(
            "restart-ok", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR,
            EngineId.TURBINE_SUBSYSTEMS, tid, CommandType.COMMAND_TURBINE_RESTART,
            new Dictionary<string, string>()));
        await orch.StepTickAsync();
        Assert.False(orch.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == tid).ParkedByOperator);
    }

    [Fact]
    public async Task WakeSteering_SupportsMinus5AndPlus5_And_SaveMigrationNormalizesHubAzimuth()
    {
        var (orch, tid) = CreateLiveOrch(166003UL);
        await using var _ = orch;
        orch.EnqueueCommand(new CommandEnvelope(
            "ws-m5", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR,
            EngineId.TURBINE_SUBSYSTEMS, tid, CommandType.SET_WAKE_STEERING_OFFSET,
            new Dictionary<string, string> { ["offsetDeg"] = "-5.0" }));
        await StepTicksAsync(orch, 3);
        Assert.Equal(-5.0, orch.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == tid).WakeSteeringOffsetDeg, precision: 1);

        orch.EnqueueCommand(new CommandEnvelope(
            "ws-p5", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR,
            EngineId.TURBINE_SUBSYSTEMS, tid, CommandType.SET_WAKE_STEERING_OFFSET,
            new Dictionary<string, string> { ["offsetDeg"] = "5.0" }));
        await StepTicksAsync(orch, 4);
        Assert.Equal(5.0, orch.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == tid).WakeSteeringOffsetDeg, precision: 1);

        var world = orch.CurrentState;
        var staleWorld = world with
        {
            TurbineFleet = world.TurbineFleet with
            {
                Turbines =
                [
                    world.TurbineFleet.Turbines[0] with
                    {
                        TargetRotorHubAzimuthDeg = 123.0,
                        TransitionPhase = TurbineTransitionPhase.NONE,
                        Telemetry = world.TurbineFleet.Turbines[0].SafeTelemetry with { RotorHubAzimuthDeg = -30.0 }
                    },
                    .. world.TurbineFleet.Turbines.Skip(1)
                ]
            }
        };
        var doc = new SaveGameDocument(
            SchemaVersion: SaveGameMigrator.CurrentSchemaVersion,
            SaveId: "test-bl166",
            MapId: MapPresetLoader.DefaultMapId,
            SavedAtIso: DateTimeOffset.UtcNow.ToString("O"),
            MasterSeed: 166003UL,
            CurrentTick: world.Tick,
            State: staleWorld,
            HistorianSummary: new SaveHistorianSummary(0, 0),
            MapTitle: "Test",
            SimulatedMinutesPerTick: 1);
        var migrated = SaveGameMigrator.MigrateToCurrent(doc);
        var t0 = migrated.State.TurbineFleet.Turbines[0];
        Assert.Null(t0.TargetRotorHubAzimuthDeg);
        Assert.Equal(330.0, t0.SafeTelemetry.RotorHubAzimuthDeg, precision: 1);
    }

    [Fact]
    public void EffectiveRotorLockPinEngaged_AutoEngagesDuringUntwist_AndDisengagesAfter()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.5);
        var u = world.TurbineFleet.Turbines[0] with { RotorLockPinEngaged = false, LotoLocked = false };

        Assert.False(u.EffectiveRotorLockPinEngaged);
        Assert.True((u with { TransitionPhase = TurbineTransitionPhase.YAW_UNTWISTING }).EffectiveRotorLockPinEngaged);
        Assert.True((u with { OperationalState = TurbineOperationalState.YAW_CABLE_UNTWIST }).EffectiveRotorLockPinEngaged);
        Assert.False((u with { TransitionPhase = TurbineTransitionPhase.NONE, OperationalState = TurbineOperationalState.PITCH_TO_FEATHER }).EffectiveRotorLockPinEngaged);
    }
}
