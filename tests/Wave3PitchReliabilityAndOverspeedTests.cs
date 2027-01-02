using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Presets;
using WindPark.Core.Rng;
using WindPark.Engines.TurbineSubsystems;
using Xunit;

namespace WindPark.Tests;

/// <summary>
/// BL-031 deterministic headless tests verifying hydraulic pitch pressure dip repeat-trip escalation
/// (transient PITCH-201 -> hard PITCH-401 lockout cleared only by physical pw-rotor-blade-service),
/// and compound blackout / high-wind cut-out rotor overspeed emergency (ROTOR-501) vs. healthy ride-through.
/// </summary>
public sealed class Wave3PitchReliabilityAndOverspeedTests
{
    [Fact]
    public async Task HydraulicPitchPressureDip_EscalatesAfterThreeTripsToHardLockout_ClearedOnlyByPhysicalPitchService()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.0);
        var engine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);
        var rng = new DeterministicRng(75031UL, "turbine-subsystems", 1);

        EventEnvelope MakePitchDipWrench(long tick) => TestEventFactory.Create(
            EventId: $"wrench-pitch-{tick}",
            Tick: tick,
            SourceEngine: EngineId.CHAOS_ENGINE,
            TargetEntityId: "TUR-001",
            EventType: "INTERNAL_WRENCH_EFFECT",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: "Hydraulic pitch pressure dip",
            Metadata: new Dictionary<string, string>
            {
                ["wrenchId"] = "hydraulic-pitch-pressure-dip",
                ["category"] = "MECHANICAL_ELECTRICAL_GLITCHES",
                ["alarmCode"] = "PITCH-201",
                ["alarmText"] = "Hydraulic pitch accumulator pressure dip",
                ["remoteResetClears"] = "true"
            });

        // 1. First pitch dip trips unit with WARNING PITCH-201 (not hard locked out yet)
        var out1 = await engine.ExecuteTickAsync(
            new EngineTickInput(1, 5, world, [], [MakePitchDipWrench(1)], rng.DeriveSubstream("t1")),
            CancellationToken.None);
        world = out1.StatePatch!(world);
        var t1 = world.TurbineFleet.Turbines[0];
        Assert.Equal(TurbineOperationalState.FAULT_TRIP, t1.OperationalState);
        Assert.Equal(1, t1.PitchTripCount);
        Assert.False(t1.PitchLockoutActive);
        Assert.Contains(out1.EmittedEvents, e => e.AlarmCode == "PITCH-201" && e.TargetEntityId == "TUR-001");

        // 2. Remote COMMAND_TURBINE_RESTART succeeds on early transient trip!
        var restartCmd1 = new CommandEnvelope(
            "cmd-restart-1", 2, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.COMMAND_TURBINE_RESTART, new Dictionary<string, string>());
        var out2 = await engine.ExecuteTickAsync(
            new EngineTickInput(2, 5, world, [restartCmd1], [], rng.DeriveSubstream("t2")),
            CancellationToken.None);
        world = out2.StatePatch!(world);
        Assert.Equal(TurbineTransitionPhase.STARTING_GRID_SYNC, world.TurbineFleet.Turbines[0].TransitionPhase);
        Assert.DoesNotContain(out2.EmittedEvents, e => e.EventType == "PITCH_LOCKOUT_COMMAND_BLOCKED");

        // 3. Second & third dips escalate to hard PITCH-401 lockout (PitchTripCount >= 3)!
        var out3 = await engine.ExecuteTickAsync(
            new EngineTickInput(3, 5, world, [], [MakePitchDipWrench(3)], rng.DeriveSubstream("t3")),
            CancellationToken.None);
        world = out3.StatePatch!(world);
        Assert.Equal(2, world.TurbineFleet.Turbines[0].PitchTripCount);
        Assert.False(world.TurbineFleet.Turbines[0].PitchLockoutActive);

        var out4 = await engine.ExecuteTickAsync(
            new EngineTickInput(4, 5, world, [], [MakePitchDipWrench(4)], rng.DeriveSubstream("t4")),
            CancellationToken.None);
        world = out4.StatePatch!(world);
        var tLocked = world.TurbineFleet.Turbines[0];
        Assert.Equal(3, tLocked.PitchTripCount);
        Assert.True(tLocked.PitchLockoutActive);
        Assert.Equal(TurbineOperationalState.FAULT_TRIP, tLocked.OperationalState);
        Assert.False(tLocked.BreakerClosed);
        Assert.Contains(out4.EmittedEvents, e => e.AlarmCode == "PITCH-401" && e.Severity == AlarmSeverity.CRITICAL);

        // 4. Remote COMMAND_TURBINE_RESTART is now BLOCKED by Pitch Safety Lockout!
        var restartBlockedCmd = new CommandEnvelope(
            "cmd-restart-blocked", 5, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.COMMAND_TURBINE_RESTART, new Dictionary<string, string>());
        var out5 = await engine.ExecuteTickAsync(
            new EngineTickInput(5, 5, world, [restartBlockedCmd], [], rng.DeriveSubstream("t5")),
            CancellationToken.None);
        world = out5.StatePatch!(world);
        Assert.True(world.TurbineFleet.Turbines[0].PitchLockoutActive);
        Assert.Equal(TurbineOperationalState.FAULT_TRIP, world.TurbineFleet.Turbines[0].OperationalState);
        Assert.Contains(out5.EmittedEvents, e => e.EventType == "PITCH_LOCKOUT_COMMAND_BLOCKED" && e.AlarmCode == "PITCH-401");

        // 5. Physical pw-rotor-blade-service completion clears PitchLockoutActive, resets PitchTripCount & restores 100% reserve!
        var workDoneEv = TestEventFactory.Create(
            EventId: "wo-done-pitch",
            Tick: 6,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "TUR-001",
            EventType: "WORK_ORDER_COMPLETED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: "Pitch hydraulics service complete",
            Metadata: new Dictionary<string, string>
            {
                ["templateId"] = "pw-rotor-blade-service",
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.ROTOR_BLADES_PITCH),
                ["workType"] = nameof(WorkOrderType.CORRECTIVE)
            });
        var out6 = await engine.ExecuteTickAsync(
            new EngineTickInput(6, 5, world, [], [workDoneEv], rng.DeriveSubstream("t6")),
            CancellationToken.None);
        world = out6.StatePatch!(world);
        var tRepaired = world.TurbineFleet.Turbines[0];
        Assert.False(tRepaired.PitchLockoutActive);
        Assert.Equal(0, tRepaired.PitchTripCount);
        Assert.Equal(100.0, tRepaired.SafeTelemetry.PitchReservePct);

        // Remote restart now succeeds cleanly!
        var restartOkCmd = new CommandEnvelope(
            "cmd-restart-ok", 7, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.COMMAND_TURBINE_RESTART, new Dictionary<string, string>());
        var out7 = await engine.ExecuteTickAsync(
            new EngineTickInput(7, 5, world, [restartOkCmd], [], rng.DeriveSubstream("t7")),
            CancellationToken.None);
        world = out7.StatePatch!(world);
        Assert.Equal(TurbineTransitionPhase.STARTING_GRID_SYNC, world.TurbineFleet.Turbines[0].TransitionPhase);
    }

    [Fact]
    public async Task DegradedPitchReserve_TriggersRotor501OverspeedOnBlackoutOrHighWind_WhileHealthyUnitRidesThroughCleanly()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 11.0);

        // TUR-001 has degraded pitch backup reserve (52%); TUR-002 has healthy pitch backup reserve (98%).
        var turbines = world.TurbineFleet.Turbines.ToList();
        turbines[0] = turbines[0] with
        {
            Telemetry = turbines[0].SafeTelemetry with { PitchReservePct = 52.0, GearboxWearPct = 10.0 }
        };
        turbines[1] = turbines[1] with
        {
            Telemetry = turbines[1].SafeTelemetry with { PitchReservePct = 98.0, GearboxWearPct = 10.0 }
        };

        // Simulate utility blackout load rejection!
        world = world with
        {
            TurbineFleet = world.TurbineFleet with { Turbines = turbines },
            PlantBessGrid = world.PlantBessGrid with { UtilityBlackoutActive = true }
        };

        var engine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);
        var outBlackout = await engine.ExecuteTickAsync(
            new EngineTickInput(1, 5, world, [], [], new DeterministicRng(75032UL, "turbine-subsystems", 1)),
            CancellationToken.None);
        var nextWorld = outBlackout.StatePatch!(world);

        var tDegraded = nextWorld.TurbineFleet.Turbines[0];
        var tHealthy = nextWorld.TurbineFleet.Turbines[1];

        // Degraded TUR-001 suffers catastrophic ROTOR-501 overspeed emergency!
        Assert.True(tDegraded.CatastrophicFailure);
        Assert.True(tDegraded.PitchLockoutActive);
        Assert.Equal(TurbineOperationalState.FAULT_TRIP, tDegraded.OperationalState);
        Assert.True(tDegraded.SafeTelemetry.GearboxWearPct >= 49.0, $"Expected heavy gearbox wear jump, got {tDegraded.SafeTelemetry.GearboxWearPct}");
        Assert.Contains(outBlackout.EmittedEvents, e => e.AlarmCode == "ROTOR-501" && e.TargetEntityId == "TUR-001" && e.Severity == AlarmSeverity.EMERGENCY);

        // Healthy TUR-002 rides through the exact same blackout with zero overspeed damage!
        Assert.False(tHealthy.CatastrophicFailure);
        Assert.False(tHealthy.PitchLockoutActive);
        Assert.DoesNotContain(outBlackout.EmittedEvents, e => e.AlarmCode == "ROTOR-501" && e.TargetEntityId == "TUR-002");

        // Now verify high-wind cut-out (>= 25 m/s) also triggers ROTOR-501 on a degraded pitch reserve unit vs. safe cut-out on healthy unit!
        var highWindWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 26.5);
        var hwTurbines = highWindWorld.TurbineFleet.Turbines.ToList();
        hwTurbines[0] = hwTurbines[0] with
        {
            Telemetry = hwTurbines[0].SafeTelemetry with { PitchReservePct = 55.0 }
        };
        hwTurbines[1] = hwTurbines[1] with
        {
            Telemetry = hwTurbines[1].SafeTelemetry with { PitchReservePct = 98.0 }
        };
        highWindWorld = highWindWorld with
        {
            TurbineFleet = highWindWorld.TurbineFleet with { Turbines = hwTurbines }
        };

        var outHighWind = await engine.ExecuteTickAsync(
            new EngineTickInput(1, 5, highWindWorld, [], [], new DeterministicRng(75033UL, "turbine-subsystems", 1)),
            CancellationToken.None);
        var hwNext = outHighWind.StatePatch!(highWindWorld);

        Assert.True(hwNext.TurbineFleet.Turbines[0].CatastrophicFailure);
        Assert.Contains(outHighWind.EmittedEvents, e => e.AlarmCode == "ROTOR-501" && e.TargetEntityId == "TUR-001");
        Assert.False(hwNext.TurbineFleet.Turbines[1].CatastrophicFailure);
        Assert.Equal(TurbineOperationalState.HIGH_WIND_WARN, hwNext.TurbineFleet.Turbines[1].OperationalState);
    }
}
