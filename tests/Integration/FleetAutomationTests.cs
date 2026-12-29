using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Core.Rng;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Persistence;
using Xunit;

namespace WindPark.Tests.Integration;

/// <summary>
/// Deterministic BL-161 integration tests for simplified fleet-wide automation:
/// Texas starter baselines, fixed priority preemption (Wind -> Schedule -> Default),
/// -2.0 m/s deadband + 10 min release dwell, capability clamping, bumpless Local transfer,
/// safety auto-revert on LOTO/E-Stop, returnAllEligible, and save/load round-trip.
/// </summary>
public sealed class FleetAutomationTests
{
    private static (SimulationWorldState World, LoadedMapBundle Bundle, TurbineSubsystemsEngine Engine) LoadMapSetup(
        string mapId,
        double windMps = 10.0,
        int minuteOfDay = 360)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: windMps);
        world = world with
        {
            WeatherSite = world.WeatherSite with
            {
                FreeStreamWindSpeedMps = windMps,
                MinuteOfDay = minuteOfDay,
                TurbineWindSamples = world.TurbineFleet.Turbines.ToDictionary(
                    t => t.TurbineId,
                    _ => new TurbineWindSample(windMps, 0.0, 0.08, 0.0),
                    StringComparer.OrdinalIgnoreCase)
            }
        };
        var engine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);
        return (world, bundle, engine);
    }

    private static async Task<(SimulationWorldState World, IReadOnlyList<EventEnvelope> Events)> StepAsync(
        TurbineSubsystemsEngine engine,
        SimulationWorldState world,
        long tick,
        int stepMinutes = 1,
        IReadOnlyList<CommandEnvelope>? commands = null,
        double? windMps = null,
        int? minuteOfDay = null)
    {
        var w = world.WeatherSite;
        double effWind = windMps ?? w.FreeStreamWindSpeedMps;
        var nextWeather = w with
        {
            FreeStreamWindSpeedMps = effWind,
            MinuteOfDay = minuteOfDay ?? w.MinuteOfDay,
            TurbineWindSamples = world.TurbineFleet.Turbines.ToDictionary(
                t => t.TurbineId,
                _ => new TurbineWindSample(effWind, 0.0, 0.08, 0.0),
                StringComparer.OrdinalIgnoreCase)
        };
        var inputWorld = world with { Tick = tick, WeatherSite = nextWeather };
        var output = await engine.ExecuteTickAsync(
            new EngineTickInput(
                Tick: tick,
                SimulatedMinutesPerTick: stepMinutes,
                ReadOnlyWorld: inputWorld,
                Commands: commands ?? Array.Empty<CommandEnvelope>(),
                IncomingEvents: Array.Empty<EventEnvelope>(),
                Rng: new DeterministicRng(161001UL, "engine-turbine-subsystems", tick)),
            CancellationToken.None);
        var patched = output.StatePatch is not null ? output.StatePatch(inputWorld) : inputWorld;
        return (patched, output.EmittedEvents);
    }

    [Fact]
    public void MapPresets_TexasStarterHasPreconfiguredBaselines_WhileOtherMapsStartLocalAndDisabled()
    {
        var (txWorld, _, _) = LoadMapSetup("texas-high-plains");
        var txAuto = txWorld.TurbineFleet.SafeFleetAutomation;
        Assert.Equal(6, txWorld.TurbineFleet.Turbines.Count);
        Assert.All(txWorld.TurbineFleet.Turbines, t => Assert.True(t.RemoteFleetControl));
        Assert.True(txAuto.Wind.Enabled);
        Assert.Equal(22.0, txAuto.Wind.ThresholdMps);
        Assert.True(txAuto.Schedule.Enabled);
        Assert.Equal(22 * 60, txAuto.Schedule.StartMinuteOfDay);
        Assert.Equal(6 * 60, txAuto.Schedule.EndMinuteOfDay);
        Assert.Equal(FleetAcousticMode.LOW_NOISE, txAuto.Schedule.AcousticMode);
        Assert.Equal(85, txAuto.Schedule.PowerLimitPct);
        Assert.True(txAuto.Schedule.BatSmartCurtailment);
        Assert.Equal(FleetAutomationProgramId.DEFAULT, txAuto.ActiveProgram);
        Assert.NotEmpty(txAuto.History);
        Assert.Equal("Baseline Started", txAuto.History[0].EventLabel);
        Assert.Contains("Baseline program started", txAuto.History[0].Details, StringComparison.Ordinal);
        Assert.DoesNotContain("Texas", txAuto.History[0].Details, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("starter", txAuto.History[0].Details, StringComparison.OrdinalIgnoreCase);

        var (otherWorld, _, _) = LoadMapSetup("colorado-front-range");
        var otherAuto = otherWorld.TurbineFleet.SafeFleetAutomation;
        Assert.All(otherWorld.TurbineFleet.Turbines, t => Assert.False(t.RemoteFleetControl));
        Assert.False(otherAuto.Wind.Enabled);
        Assert.False(otherAuto.Schedule.Enabled);
    }

    [Fact]
    public async Task PriorityAndHysteresis_ScheduleActivatesOvernight_WindPreempts_AndHoldsForDeadbandAndDwell()
    {
        var (world, _, engine) = LoadMapSetup("texas-high-plains", windMps: 10.0, minuteOfDay: 23 * 60);

        // Overnight 23:00 with calm wind -> Schedule activates (85%, Low-Noise, Bat Auto Smart)
        (world, _) = await StepAsync(engine, world, tick: 1, stepMinutes: 1, windMps: 10.0, minuteOfDay: 23 * 60);
        Assert.Equal(FleetAutomationProgramId.SCHEDULE, world.TurbineFleet.SafeFleetAutomation.ActiveProgram);
        var u0Sched = world.TurbineFleet.Turbines[0];
        Assert.Equal(85.0, u0Sched.DerateCapPct);
        Assert.True(u0Sched.SafeEnvironmentalOverrides.NightLowNoiseEnabled);
        Assert.Equal(ComplianceOverrideSetting.FORCE_ON, u0Sched.SafeEnvironmentalOverrides.BatCurtailmentOverride);

        // Wind hits 22.5 m/s -> Wind preempts Schedule immediately!
        (world, _) = await StepAsync(engine, world, tick: 2, stepMinutes: 1, windMps: 22.5, minuteOfDay: 23 * 60);
        Assert.Equal(FleetAutomationProgramId.WIND, world.TurbineFleet.SafeFleetAutomation.ActiveProgram);

        // Wind drops to 20.5 m/s (above 22.0 - 2.0 = 20.0 m/s release deadband) -> stays in Wind and resets dwell!
        (world, _) = await StepAsync(engine, world, tick: 3, stepMinutes: 5, windMps: 20.5, minuteOfDay: 23 * 60);
        Assert.Equal(FleetAutomationProgramId.WIND, world.TurbineFleet.SafeFleetAutomation.ActiveProgram);
        Assert.Equal(FleetAutomationState.WindReleaseDwellMin, world.TurbineFleet.SafeFleetAutomation.WindDwellRemainingMin);

        // Wind drops to 19.0 m/s (below 20.0 m/s) for 6 min -> dwell counts down, still holds Wind!
        (world, _) = await StepAsync(engine, world, tick: 4, stepMinutes: 6, windMps: 19.0, minuteOfDay: 23 * 60);
        Assert.Equal(FleetAutomationProgramId.WIND, world.TurbineFleet.SafeFleetAutomation.ActiveProgram);
        Assert.Equal(4, world.TurbineFleet.SafeFleetAutomation.WindDwellRemainingMin);

        // Another 4 min at 19.0 m/s -> dwell expires, drops cleanly back to Schedule (still overnight)!
        (world, _) = await StepAsync(engine, world, tick: 5, stepMinutes: 4, windMps: 19.0, minuteOfDay: 23 * 60);
        Assert.Equal(FleetAutomationProgramId.SCHEDULE, world.TurbineFleet.SafeFleetAutomation.ActiveProgram);
        Assert.Equal(85.0, world.TurbineFleet.Turbines[0].DerateCapPct);
    }

    [Fact]
    public async Task CapabilityClamping_DuringWind_HwrtUnitEngagesRideThrough_WhileStandardUnitLoadSheds70()
    {
        var (world, bundle, engine) = LoadMapSetup("texas-high-plains", windMps: 22.5, minuteOfDay: 12 * 60);

        // Tick 1: starts physical 15%/tick slew (100% -> 85% targeting 70%) on standard units.
        (world, _) = await StepAsync(engine, world, tick: 1, stepMinutes: 1, windMps: 22.5, minuteOfDay: 12 * 60);
        Assert.Equal(FleetAutomationProgramId.WIND, world.TurbineFleet.SafeFleetAutomation.ActiveProgram);

        foreach (var t in world.TurbineFleet.Turbines)
        {
            var caps = bundle.TurbineModels[t.ModelId].EffectiveCapabilities.WithInstalledRetrofits(t.InstalledRetrofits);
            if (!caps.HighWindRideThroughSupported)
            {
                Assert.Equal(85.0, t.DerateCapPct);
                Assert.Equal(70.0, t.TargetDerateCapPct);
            }
        }

        // Tick 2: finishes physical slew to 70% (and 2-tick pitch profile actuation).
        (world, _) = await StepAsync(engine, world, tick: 2, stepMinutes: 1, windMps: 22.5, minuteOfDay: 12 * 60);
        foreach (var t in world.TurbineFleet.Turbines)
        {
            var caps = bundle.TurbineModels[t.ModelId].EffectiveCapabilities.WithInstalledRetrofits(t.InstalledRetrofits);
            if (caps.HighWindRideThroughSupported)
            {
                Assert.Equal(HighWindOperationMode.HIGH_WIND_RIDE_THROUGH, t.HighWindOperationMode);
                Assert.Equal(85.0, t.DerateCapPct);
            }
            else
            {
                Assert.Equal(HighWindOperationMode.STANDARD_CUTOUT, t.HighWindOperationMode);
                Assert.Equal(70.0, t.DerateCapPct);
                Assert.Null(t.TargetDerateCapPct);
            }
        }
    }

    [Fact]
    public async Task BumplessLocalTransfer_PreservesActiveSetpoints_AndIgnoresSubsequentProgramChanges()
    {
        var (world, _, engine) = LoadMapSetup("texas-high-plains", windMps: 10.0, minuteOfDay: 23 * 60);

        // Engage Schedule (85%, Low-Noise)
        (world, _) = await StepAsync(engine, world, tick: 1, stepMinutes: 1, windMps: 10.0, minuteOfDay: 23 * 60);
        var before = world.TurbineFleet.Turbines[0];
        Assert.Equal(85.0, before.DerateCapPct);
        Assert.True(before.SafeEnvironmentalOverrides.NightLowNoiseEnabled);

        // Switch TUR-001 to Local -> must preserve 85% and Low-Noise without parking!
        var toLocalCmd = new CommandEnvelope(
            CommandId: "cmd-local-1",
            IssuedAtTick: 1,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: before.TurbineId,
            CommandType: CommandType.SET_TURBINE_REMOTE_CONTROL,
            Payload: new Dictionary<string, string> { ["enabled"] = "false" });
        (world, _) = await StepAsync(engine, world, tick: 2, commands: [toLocalCmd], windMps: 10.0, minuteOfDay: 23 * 60);

        var localUnit = world.TurbineFleet.Turbines[0];
        Assert.False(localUnit.RemoteFleetControl);
        Assert.Equal(85.0, localUnit.DerateCapPct);
        Assert.True(localUnit.SafeEnvironmentalOverrides.NightLowNoiseEnabled);
        Assert.False(localUnit.ParkedByOperator);

        // Move to daytime (Default 100%, Standard) -> TUR-002 updates to 100%, Local TUR-001 keeps 85% & Low-Noise!
        (world, _) = await StepAsync(engine, world, tick: 3, windMps: 10.0, minuteOfDay: 12 * 60);
        Assert.Equal(FleetAutomationProgramId.DEFAULT, world.TurbineFleet.SafeFleetAutomation.ActiveProgram);
        Assert.Equal(85.0, world.TurbineFleet.Turbines[0].DerateCapPct);
        Assert.True(world.TurbineFleet.Turbines[0].SafeEnvironmentalOverrides.NightLowNoiseEnabled);
        Assert.Equal(100.0, world.TurbineFleet.Turbines[1].DerateCapPct);
        Assert.False(world.TurbineFleet.Turbines[1].SafeEnvironmentalOverrides.NightLowNoiseEnabled);
    }

    [Fact]
    public async Task SafetyAutoRevert_OnLotoAndEStop_AndReturnAllEligibleSkipsBlockedUnits()
    {
        var (world, _, engine) = LoadMapSetup("texas-high-plains", windMps: 10.0, minuteOfDay: 12 * 60);
        var turbines = world.TurbineFleet.Turbines.ToList();
        // Pre-park TUR-001 so LOTO ON engages cleanly.
        turbines[0] = turbines[0] with { ParkedByOperator = true, BreakerClosed = false, OperationalState = TurbineOperationalState.PITCH_TO_FEATHER, RemoteFleetControl = true };
        // Put TUR-003 into Local (eligible) and TUR-004 into comms loss (blocked).
        turbines[2] = turbines[2] with { RemoteFleetControl = false };
        turbines[3] = turbines[3] with { RemoteFleetControl = false, PlcHeartbeatOk = false };
        world = world with { TurbineFleet = world.TurbineFleet with { Turbines = turbines } };

        var safetyCmds = new CommandEnvelope[]
        {
            new("loto-1", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, turbines[0].TurbineId, CommandType.ENGAGE_TURBINE_LOTO, new Dictionary<string, string>()),
            new("estop-2", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, turbines[1].TurbineId, CommandType.EMERGENCY_STOP_TURBINE, new Dictionary<string, string>())
        };
        (world, _) = await StepAsync(engine, world, tick: 1, commands: safetyCmds);

        Assert.True(world.TurbineFleet.Turbines[0].LotoLocked);
        Assert.False(world.TurbineFleet.Turbines[0].RemoteFleetControl);
        Assert.True(world.TurbineFleet.Turbines[1].EmergencyStopLockout);
        Assert.False(world.TurbineFleet.Turbines[1].RemoteFleetControl);
        Assert.Contains(world.TurbineFleet.SafeFleetAutomation.History, h => h.Category == FleetAutomationHistoryCategory.UNITS && h.Target == turbines[0].TurbineId && h.Details.Contains("LOTO", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(world.TurbineFleet.SafeFleetAutomation.History, h => h.Category == FleetAutomationHistoryCategory.UNITS && h.Target == turbines[1].TurbineId && h.Details.Contains("E-Stop", StringComparison.OrdinalIgnoreCase));

        // Return Eligible to Remote must return TUR-003 ONLY (skipping LOTO TUR-001, E-Stop TUR-002, and Comms-Loss TUR-004)!
        var returnCmd = new CommandEnvelope(
            "ret-all",
            1,
            CommandIssuer.PLAYER_OPERATOR,
            EngineId.TURBINE_SUBSYSTEMS,
            null,
            CommandType.SET_TURBINE_REMOTE_CONTROL,
            new Dictionary<string, string> { ["returnAllEligible"] = "true" });
        (world, _) = await StepAsync(engine, world, tick: 2, commands: [returnCmd]);

        Assert.False(world.TurbineFleet.Turbines[0].RemoteFleetControl);
        Assert.False(world.TurbineFleet.Turbines[1].RemoteFleetControl);
        Assert.True(world.TurbineFleet.Turbines[2].RemoteFleetControl);
        Assert.False(world.TurbineFleet.Turbines[3].RemoteFleetControl);
    }

    [Fact]
    public void SaveGameSerializer_RoundTripsFleetAutomationStateAndUnitRemoteFlags()
    {
        var (world, bundle, _) = LoadMapSetup("texas-high-plains", windMps: 23.0, minuteOfDay: 22 * 60 + 30);
        var updatedAuto = world.TurbineFleet.SafeFleetAutomation with
        {
            ActiveProgram = FleetAutomationProgramId.WIND,
            ManualOverrideHold = true,
            BumplessSuppressWindUntilClear = true,
            BumplessSuppressScheduleUntilClear = true,
            TargetDefaultAcousticMode = FleetAcousticMode.LOW_NOISE,
            DefaultAcousticTransitionTicks = 1,
            TargetScheduleAcousticMode = FleetAcousticMode.STANDARD,
            ScheduleAcousticTransitionTicks = 2,
            WindProgramLatched = true,
            WindDwellRemainingMin = 7,
            Wind = world.TurbineFleet.SafeFleetAutomation.Wind with { ThresholdMps = 21.5 }
        };
        var turbines = world.TurbineFleet.Turbines.ToList();
        turbines[1] = turbines[1] with { RemoteFleetControl = false };
        world = world with
        {
            TurbineFleet = world.TurbineFleet with
            {
                Turbines = turbines,
                FleetAutomation = updatedAuto
            }
        };

        var doc = new SaveGameDocument(
            SchemaVersion: "0.4.0",
            SaveId: "bl161-rt",
            MapId: bundle.Map.MapId,
            SavedAtIso: "2026-12-29T00:00:00Z",
            MasterSeed: 161UL,
            CurrentTick: 12,
            State: world,
            HistorianSummary: new SaveHistorianSummary(100, 0));

        string json = SaveGameSerializer.Serialize(doc);
        var restored = SaveGameSerializer.Deserialize(json);

        var rAuto = restored.State.TurbineFleet.SafeFleetAutomation;
        Assert.Equal(FleetAutomationProgramId.WIND, rAuto.ActiveProgram);
        Assert.True(rAuto.ManualOverrideHold);
        Assert.True(rAuto.BumplessSuppressWindUntilClear);
        Assert.True(rAuto.BumplessSuppressScheduleUntilClear);
        Assert.Equal(FleetAcousticMode.LOW_NOISE, rAuto.TargetDefaultAcousticMode);
        Assert.Equal(1, rAuto.DefaultAcousticTransitionTicks);
        Assert.Equal(FleetAcousticMode.STANDARD, rAuto.TargetScheduleAcousticMode);
        Assert.Equal(2, rAuto.ScheduleAcousticTransitionTicks);
        Assert.True(rAuto.WindProgramLatched);
        Assert.Equal(7, rAuto.WindDwellRemainingMin);
        Assert.Equal(21.5, rAuto.Wind.ThresholdMps);
        Assert.Equal(22 * 60, rAuto.Schedule.StartMinuteOfDay);
        Assert.True(restored.State.TurbineFleet.Turbines[0].RemoteFleetControl);
        Assert.False(restored.State.TurbineFleet.Turbines[1].RemoteFleetControl);
        Assert.NotEmpty(rAuto.History);
    }

    [Fact]
    public async Task DefaultParkOverrideHold_BlocksWindAndSchedulePreemption_UntilRunProgramClearsHold()
    {
        var (world, _, engine) = LoadMapSetup("texas-high-plains", windMps: 23.0, minuteOfDay: 23 * 60);

        // Engage Wind first (23.0 m/s >= 22.0 m/s during overnight Schedule window)
        (world, _) = await StepAsync(engine, world, tick: 1, stepMinutes: 1, windMps: 23.0, minuteOfDay: 23 * 60);
        Assert.Equal(FleetAutomationProgramId.WIND, world.TurbineFleet.SafeFleetAutomation.ActiveProgram);
        Assert.False(world.TurbineFleet.SafeFleetAutomation.ManualOverrideHold);

        // Operator commands Default -> Spin-Down / Park -> enters OVERRIDE / HOLD on Default
        var parkCmd = new CommandEnvelope(
            CommandId: "cmd-def-park",
            IssuedAtTick: 1,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: null,
            CommandType: CommandType.UPDATE_FLEET_AUTOMATION_PROGRAMS,
            Payload: new Dictionary<string, string>
            {
                ["program"] = "DEFAULT",
                ["runPosture"] = "PARKED"
            });
        (world, _) = await StepAsync(engine, world, tick: 2, commands: [parkCmd], windMps: 23.0, minuteOfDay: 23 * 60);

        var held = world.TurbineFleet.SafeFleetAutomation;
        Assert.True(held.ManualOverrideHold);
        Assert.Equal(FleetAutomationProgramId.DEFAULT, held.ActiveProgram);
        Assert.Equal(FleetDefaultRunPosture.PARKED, held.DefaultProgram.RunPosture);
        Assert.False(held.WindProgramLatched);
        Assert.Contains(held.History, h => h.EventLabel == "Override / Hold");

        // Subsequent ticks keep OVERRIDE / HOLD even though wind is still 23 m/s and time is 23:00
        (world, _) = await StepAsync(engine, world, tick: 3, stepMinutes: 5, windMps: 23.0, minuteOfDay: 23 * 60);
        Assert.True(world.TurbineFleet.SafeFleetAutomation.ManualOverrideHold);
        Assert.Equal(FleetAutomationProgramId.DEFAULT, world.TurbineFleet.SafeFleetAutomation.ActiveProgram);

        // Operator presses RUN PROGRAM -> bumpless re-arm: clears hold, preserves PARKED posture,
        // suppresses already-satisfied Wind & Schedule until their next clear/transition edge!
        var runProgCmd = new CommandEnvelope(
            CommandId: "cmd-run-prog",
            IssuedAtTick: 3,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: null,
            CommandType: CommandType.UPDATE_FLEET_AUTOMATION_PROGRAMS,
            Payload: new Dictionary<string, string>
            {
                ["program"] = "DEFAULT",
                ["action"] = "RUN_PROGRAM"
            });
        (world, _) = await StepAsync(engine, world, tick: 4, commands: [runProgCmd], windMps: 23.0, minuteOfDay: 23 * 60);

        var resumed = world.TurbineFleet.SafeFleetAutomation;
        Assert.False(resumed.ManualOverrideHold);
        Assert.Equal(FleetDefaultRunPosture.PARKED, resumed.DefaultProgram.RunPosture);
        Assert.Equal(FleetAutomationProgramId.DEFAULT, resumed.ActiveProgram);
        Assert.True(resumed.BumplessSuppressWindUntilClear);
        Assert.True(resumed.BumplessSuppressScheduleUntilClear);
        Assert.Contains(resumed.History, h => h.EventLabel == "Program Resumed");
    }

    [Fact]
    public async Task BumplessRunProgram_PreservesParkedPosture_AllowsParkedPreStaging_AndWaitsForNextTriggerEdge()
    {
        var (world, _, engine) = LoadMapSetup("texas-high-plains", windMps: 10.0, minuteOfDay: 23 * 60);

        // Engage Schedule (23:00 overnight window, 85%, Low-Noise)
        (world, _) = await StepAsync(engine, world, tick: 1, stepMinutes: 1, windMps: 10.0, minuteOfDay: 23 * 60);
        Assert.Equal(FleetAutomationProgramId.SCHEDULE, world.TurbineFleet.SafeFleetAutomation.ActiveProgram);

        // Override via Default -> Spin-Down / Park
        var parkCmd = new CommandEnvelope(
            "cmd-park", 1, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, null,
            CommandType.UPDATE_FLEET_AUTOMATION_PROGRAMS,
            new Dictionary<string, string> { ["program"] = "DEFAULT", ["runPosture"] = "PARKED" });
        (world, _) = await StepAsync(engine, world, tick: 2, commands: [parkCmd], windMps: 10.0, minuteOfDay: 23 * 60);
        // Mark turbines steady-state parked to test post-park bumpless transfer & pre-staging.
        world = world with
        {
            TurbineFleet = world.TurbineFleet with
            {
                Turbines = world.TurbineFleet.Turbines
                    .Select(t => t with
                    {
                        ParkedByOperator = true,
                        BreakerClosed = false,
                        TransitionPhase = TurbineTransitionPhase.NONE,
                        TransitionTicksRemaining = 0,
                        TransitionTotalTicks = 0
                    })
                    .ToList()
            }
        };

        // RUN PROGRAM at 23:00 (still inside Schedule window) -> bumpless: clears hold, stays PARKED, suppresses Schedule!
        var runProgCmd = new CommandEnvelope(
            "cmd-resume", 2, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, null,
            CommandType.UPDATE_FLEET_AUTOMATION_PROGRAMS,
            new Dictionary<string, string> { ["program"] = "DEFAULT", ["action"] = "RUN_PROGRAM" });
        (world, _) = await StepAsync(engine, world, tick: 3, commands: [runProgCmd], windMps: 10.0, minuteOfDay: 23 * 60);
        var auto = world.TurbineFleet.SafeFleetAutomation;
        Assert.False(auto.ManualOverrideHold);
        Assert.Equal(FleetDefaultRunPosture.PARKED, auto.DefaultProgram.RunPosture);
        Assert.Equal(FleetAutomationProgramId.DEFAULT, auto.ActiveProgram);
        Assert.True(auto.BumplessSuppressScheduleUntilClear);
        Assert.All(world.TurbineFleet.Turbines, t => Assert.True(t.ParkedByOperator));

        // Pre-stage Default power = 70% while steady-state PARKED -> ramps DerateCapPct (100 -> 85 -> 70) WITHOUT spinning up or re-entering hold!
        var prestageCmd = new CommandEnvelope(
            "cmd-prestage-70", 3, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, null,
            CommandType.UPDATE_FLEET_AUTOMATION_PROGRAMS,
            new Dictionary<string, string> { ["program"] = "DEFAULT", ["powerLimitPct"] = "70" });
        (world, _) = await StepAsync(engine, world, tick: 4, commands: [prestageCmd], windMps: 10.0, minuteOfDay: 23 * 60);
        Assert.False(world.TurbineFleet.SafeFleetAutomation.ManualOverrideHold);
        Assert.Equal(FleetDefaultRunPosture.PARKED, world.TurbineFleet.SafeFleetAutomation.DefaultProgram.RunPosture);
        Assert.Equal(70, world.TurbineFleet.SafeFleetAutomation.DefaultProgram.PowerLimitPct);
        Assert.All(world.TurbineFleet.Turbines, t =>
        {
            Assert.True(t.ParkedByOperator);
            Assert.Equal(85.0, t.DerateCapPct);
            Assert.Equal(70.0, t.TargetDerateCapPct);
        });
        (world, _) = await StepAsync(engine, world, tick: 5, stepMinutes: 1, windMps: 10.0, minuteOfDay: 23 * 60);
        Assert.All(world.TurbineFleet.Turbines, t =>
        {
            Assert.True(t.ParkedByOperator);
            Assert.Equal(70.0, t.DerateCapPct);
            Assert.Null(t.TargetDerateCapPct);
        });

        // Exiting the Schedule window at 06:00 clears suppression (still parked until operator says Spin-Up / Run)
        (world, _) = await StepAsync(engine, world, tick: 6, stepMinutes: 1, windMps: 10.0, minuteOfDay: 6 * 60);
        Assert.False(world.TurbineFleet.SafeFleetAutomation.BumplessSuppressScheduleUntilClear);
        Assert.Equal(FleetAutomationProgramId.DEFAULT, world.TurbineFleet.SafeFleetAutomation.ActiveProgram);
        Assert.All(world.TurbineFleet.Turbines, t => Assert.True(t.ParkedByOperator));

        // Even when next Schedule window enters at 22:00, manually PARKED posture never auto-spins up!
        (world, _) = await StepAsync(engine, world, tick: 7, stepMinutes: 1, windMps: 10.0, minuteOfDay: 22 * 60);
        Assert.Equal(FleetAutomationProgramId.SCHEDULE, world.TurbineFleet.SafeFleetAutomation.ActiveProgram);
        Assert.All(world.TurbineFleet.Turbines, t => Assert.True(t.ParkedByOperator));

        // Explicit Spin-Up / Run restores RUN posture and allows turbines to start
        var runCmd = new CommandEnvelope(
            "cmd-run", 7, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, null,
            CommandType.UPDATE_FLEET_AUTOMATION_PROGRAMS,
            new Dictionary<string, string> { ["program"] = "DEFAULT", ["runPosture"] = "RUN" });
        (world, _) = await StepAsync(engine, world, tick: 8, commands: [runCmd], windMps: 10.0, minuteOfDay: 12 * 60);
        Assert.Equal(FleetDefaultRunPosture.RUN, world.TurbineFleet.SafeFleetAutomation.DefaultProgram.RunPosture);
        Assert.All(world.TurbineFleet.Turbines, t =>
        {
            Assert.False(t.ParkedByOperator);
            Assert.Equal(70.0, t.DerateCapPct);
        });
    }

    [Fact]
    public async Task FleetPowerAndPitchChanges_RampOverMultiplePhysicalTicks_MatchingUnitControls()
    {
        var (world, bundle, engine) = LoadMapSetup("texas-high-plains", windMps: 10.0, minuteOfDay: 12 * 60);
        double ExpectedTarget(TurbineUnitState u) =>
            Math.Max(50.0, bundle.TurbineModels[u.ModelId].EffectiveCapabilities.WithInstalledRetrofits(u.InstalledRetrofits).FlexibleRatingMinPct);

        // 100% -> 50% power limit (capability-clamped per unit) slews 15%/tick (85 -> 70 -> 55 -> 50)
        var pwr50 = new CommandEnvelope(
            "cmd-def-50", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, null,
            CommandType.UPDATE_FLEET_AUTOMATION_PROGRAMS,
            new Dictionary<string, string> { ["program"] = "DEFAULT", ["powerLimitPct"] = "50" });

        (world, _) = await StepAsync(engine, world, tick: 1, commands: [pwr50], windMps: 10.0, minuteOfDay: 12 * 60);
        Assert.All(world.TurbineFleet.Turbines, t =>
        {
            Assert.Equal(85.0, t.DerateCapPct);
            Assert.Equal(ExpectedTarget(t), t.TargetDerateCapPct);
        });

        (world, _) = await StepAsync(engine, world, tick: 2, windMps: 10.0, minuteOfDay: 12 * 60);
        Assert.All(world.TurbineFleet.Turbines, t =>
        {
            double target = ExpectedTarget(t);
            Assert.Equal(70.0, t.DerateCapPct);
            if (target >= 70.0) Assert.Null(t.TargetDerateCapPct);
            else Assert.Equal(target, t.TargetDerateCapPct);
        });

        (world, _) = await StepAsync(engine, world, tick: 3, windMps: 10.0, minuteOfDay: 12 * 60);
        Assert.All(world.TurbineFleet.Turbines, t =>
        {
            double target = ExpectedTarget(t);
            if (target >= 70.0)
            {
                Assert.Equal(target, t.DerateCapPct);
                Assert.Null(t.TargetDerateCapPct);
            }
            else
            {
                Assert.Equal(55.0, t.DerateCapPct);
                Assert.Equal(target, t.TargetDerateCapPct);
            }
        });

        (world, _) = await StepAsync(engine, world, tick: 4, windMps: 10.0, minuteOfDay: 12 * 60);
        Assert.All(world.TurbineFleet.Turbines, t =>
        {
            Assert.Equal(ExpectedTarget(t), t.DerateCapPct);
            Assert.Null(t.TargetDerateCapPct);
        });

        // Pitch profile change actuates over 2 ticks (matching SET_TURBINE_PITCH_ALGORITHM)
        var pitchCmd = new CommandEnvelope(
            "cmd-def-pitch", 4, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, null,
            CommandType.UPDATE_FLEET_AUTOMATION_PROGRAMS,
            new Dictionary<string, string> { ["program"] = "DEFAULT", ["pitchAlgorithm"] = nameof(PitchFeatherAlgorithm.HIGH_WIND_LOAD_SHED) });

        (world, _) = await StepAsync(engine, world, tick: 5, commands: [pitchCmd], windMps: 10.0, minuteOfDay: 12 * 60);
        Assert.All(world.TurbineFleet.Turbines, t =>
        {
            Assert.Equal(PitchFeatherAlgorithm.HIGH_WIND_LOAD_SHED, t.TargetPitchAlgorithm);
            Assert.Equal(1, t.PitchAlgorithmTransitionTicks);
        });

        (world, _) = await StepAsync(engine, world, tick: 6, windMps: 10.0, minuteOfDay: 12 * 60);
        Assert.All(world.TurbineFleet.Turbines, t =>
        {
            Assert.Equal(PitchFeatherAlgorithm.HIGH_WIND_LOAD_SHED, t.PitchAlgorithm);
            Assert.Null(t.TargetPitchAlgorithm);
            Assert.Equal(0, t.PitchAlgorithmTransitionTicks);
        });
    }

    [Fact]
    public async Task AcousticToggle_RoundTripsStandardToLowNoiseAndBack_OnDefaultAndSchedule()
    {
        var (world, _, engine) = LoadMapSetup("texas-high-plains", windMps: 10.0, minuteOfDay: 12 * 60);

        // Default: STANDARD -> LOW_NOISE takes 2 full ticks (Tick 1 staged EXECUTING, Tick 2 committed COMPLETED)
        var defLow = new CommandEnvelope(
            "def-ac-low", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, null,
            CommandType.UPDATE_FLEET_AUTOMATION_PROGRAMS,
            new Dictionary<string, string> { ["program"] = "DEFAULT", ["acousticMode"] = "LOW_NOISE" });
        (world, var evLow1) = await StepAsync(engine, world, tick: 1, commands: [defLow], windMps: 10.0, minuteOfDay: 12 * 60);
        Assert.Equal(FleetAcousticMode.LOW_NOISE, world.TurbineFleet.SafeFleetAutomation.TargetDefaultAcousticMode);
        Assert.Equal(1, world.TurbineFleet.SafeFleetAutomation.DefaultAcousticTransitionTicks);
        Assert.Equal(FleetAcousticMode.STANDARD, world.TurbineFleet.SafeFleetAutomation.DefaultProgram.AcousticMode);
        Assert.All(world.TurbineFleet.Turbines, t => Assert.False(t.SafeEnvironmentalOverrides.NightLowNoiseEnabled));
        Assert.Contains(evLow1, e => e.EventType == ActionButtonCatalog.ActuatorReceiptEventType
            && e.Metadata is not null && e.Metadata["actionBtnTag"] == "ACTION_BTN:FLEET:AUTO_DEF_AC_LOW"
            && e.Metadata["progressState"] == "EXECUTING");
        Assert.DoesNotContain(evLow1, e => e.EventType == ActionButtonCatalog.ActuatorReceiptEventType
            && e.Metadata is not null && e.Metadata["actionBtnTag"] == "ACTION_BTN:FLEET:AUTO_DEF_AC_LOW"
            && e.Metadata["progressState"] == "COMPLETED");

        var snapLow1 = ScadaSnapshotProjector.Project(world, Array.Empty<EventEnvelope>(), Array.Empty<SubsystemSupervisionRecord>());
        Assert.Contains(snapLow1.ActiveActuators ?? [], a =>
            a.ActionBtnTag == "ACTION_BTN:FLEET:AUTO_DEF_AC_LOW"
            && a.MutexGroupKey == "PLANT:FLEET_AUTO:DEF_AC"
            && a.ProgressState == ActuatorProgressState.EXECUTING
            && a.EstimatedTicksRemaining == 1);

        (world, var evLow2) = await StepAsync(engine, world, tick: 2, windMps: 10.0, minuteOfDay: 12 * 60);
        Assert.Null(world.TurbineFleet.SafeFleetAutomation.TargetDefaultAcousticMode);
        Assert.Equal(0, world.TurbineFleet.SafeFleetAutomation.DefaultAcousticTransitionTicks);
        Assert.Equal(FleetAcousticMode.LOW_NOISE, world.TurbineFleet.SafeFleetAutomation.DefaultProgram.AcousticMode);
        Assert.All(world.TurbineFleet.Turbines, t => Assert.True(t.SafeEnvironmentalOverrides.NightLowNoiseEnabled));
        Assert.Contains(evLow2, e => e.EventType == ActionButtonCatalog.ActuatorReceiptEventType
            && e.Metadata is not null && e.Metadata["actionBtnTag"] == "ACTION_BTN:FLEET:AUTO_DEF_AC_LOW"
            && e.Metadata["progressState"] == "COMPLETED");

        // Default: LOW_NOISE -> STANDARD takes 2 full ticks
        var defStd = new CommandEnvelope(
            "def-ac-std", 2, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, null,
            CommandType.UPDATE_FLEET_AUTOMATION_PROGRAMS,
            new Dictionary<string, string> { ["program"] = "DEFAULT", ["acousticMode"] = "STANDARD" });
        (world, var evStd1) = await StepAsync(engine, world, tick: 3, commands: [defStd], windMps: 10.0, minuteOfDay: 12 * 60);
        Assert.Equal(FleetAcousticMode.STANDARD, world.TurbineFleet.SafeFleetAutomation.TargetDefaultAcousticMode);
        Assert.Equal(1, world.TurbineFleet.SafeFleetAutomation.DefaultAcousticTransitionTicks);
        Assert.Equal(FleetAcousticMode.LOW_NOISE, world.TurbineFleet.SafeFleetAutomation.DefaultProgram.AcousticMode);
        Assert.All(world.TurbineFleet.Turbines, t => Assert.True(t.SafeEnvironmentalOverrides.NightLowNoiseEnabled));
        Assert.Contains(evStd1, e => e.EventType == ActionButtonCatalog.ActuatorReceiptEventType
            && e.Metadata is not null && e.Metadata["actionBtnTag"] == "ACTION_BTN:FLEET:AUTO_DEF_AC_STD"
            && e.Metadata["progressState"] == "EXECUTING");

        (world, var evStd2) = await StepAsync(engine, world, tick: 4, windMps: 10.0, minuteOfDay: 12 * 60);
        Assert.Null(world.TurbineFleet.SafeFleetAutomation.TargetDefaultAcousticMode);
        Assert.Equal(0, world.TurbineFleet.SafeFleetAutomation.DefaultAcousticTransitionTicks);
        Assert.Equal(FleetAcousticMode.STANDARD, world.TurbineFleet.SafeFleetAutomation.DefaultProgram.AcousticMode);
        Assert.All(world.TurbineFleet.Turbines, t => Assert.False(t.SafeEnvironmentalOverrides.NightLowNoiseEnabled));
        Assert.Contains(evStd2, e => e.EventType == ActionButtonCatalog.ActuatorReceiptEventType
            && e.Metadata is not null && e.Metadata["actionBtnTag"] == "ACTION_BTN:FLEET:AUTO_DEF_AC_STD"
            && e.Metadata["progressState"] == "COMPLETED");

        // Standby Schedule (daytime 12:00): pure config edit commits immediately in 1 tick
        var schedStandby = new CommandEnvelope(
            "sch-standby-std", 4, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, null,
            CommandType.UPDATE_FLEET_AUTOMATION_PROGRAMS,
            new Dictionary<string, string> { ["program"] = "SCHEDULE", ["acousticMode"] = "STANDARD" });
        (world, var evStandby) = await StepAsync(engine, world, tick: 5, commands: [schedStandby], windMps: 10.0, minuteOfDay: 12 * 60);
        Assert.Equal(FleetAutomationProgramId.DEFAULT, world.TurbineFleet.SafeFleetAutomation.ActiveProgram);
        Assert.Null(world.TurbineFleet.SafeFleetAutomation.TargetScheduleAcousticMode);
        Assert.Equal(0, world.TurbineFleet.SafeFleetAutomation.ScheduleAcousticTransitionTicks);
        Assert.Equal(FleetAcousticMode.STANDARD, world.TurbineFleet.SafeFleetAutomation.Schedule.AcousticMode);
        Assert.Contains(evStandby, e => e.EventType == ActionButtonCatalog.ActuatorReceiptEventType
            && e.Metadata is not null && e.Metadata["actionBtnTag"] == "ACTION_BTN:FLEET:AUTO_SCHED_STD"
            && e.Metadata["progressState"] == "COMPLETED");

        // Active Schedule (overnight 23:00): STANDARD -> LOW_NOISE -> STANDARD takes 2 full ticks each
        var schedLow = new CommandEnvelope(
            "sch-ac-low", 5, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, null,
            CommandType.UPDATE_FLEET_AUTOMATION_PROGRAMS,
            new Dictionary<string, string> { ["program"] = "SCHEDULE", ["acousticMode"] = "LOW_NOISE" });
        (world, var evSchLow1) = await StepAsync(engine, world, tick: 6, commands: [schedLow], windMps: 10.0, minuteOfDay: 23 * 60);
        Assert.Equal(FleetAutomationProgramId.SCHEDULE, world.TurbineFleet.SafeFleetAutomation.ActiveProgram);
        Assert.Equal(FleetAcousticMode.LOW_NOISE, world.TurbineFleet.SafeFleetAutomation.TargetScheduleAcousticMode);
        Assert.Equal(1, world.TurbineFleet.SafeFleetAutomation.ScheduleAcousticTransitionTicks);
        Assert.Equal(FleetAcousticMode.STANDARD, world.TurbineFleet.SafeFleetAutomation.Schedule.AcousticMode);
        Assert.All(world.TurbineFleet.Turbines, t => Assert.False(t.SafeEnvironmentalOverrides.NightLowNoiseEnabled));
        Assert.Contains(evSchLow1, e => e.EventType == ActionButtonCatalog.ActuatorReceiptEventType
            && e.Metadata is not null && e.Metadata["actionBtnTag"] == "ACTION_BTN:FLEET:AUTO_SCHED_LOW"
            && e.Metadata["progressState"] == "EXECUTING");

        var snapSch1 = ScadaSnapshotProjector.Project(world, Array.Empty<EventEnvelope>(), Array.Empty<SubsystemSupervisionRecord>());
        Assert.Contains(snapSch1.ActiveActuators ?? [], a =>
            a.ActionBtnTag == "ACTION_BTN:FLEET:AUTO_SCHED_LOW"
            && a.MutexGroupKey == "PLANT:FLEET_AUTO:SCHED_AC"
            && a.ProgressState == ActuatorProgressState.EXECUTING
            && a.EstimatedTicksRemaining == 1);

        (world, var evSchLow2) = await StepAsync(engine, world, tick: 7, windMps: 10.0, minuteOfDay: 23 * 60);
        Assert.Null(world.TurbineFleet.SafeFleetAutomation.TargetScheduleAcousticMode);
        Assert.Equal(0, world.TurbineFleet.SafeFleetAutomation.ScheduleAcousticTransitionTicks);
        Assert.Equal(FleetAcousticMode.LOW_NOISE, world.TurbineFleet.SafeFleetAutomation.Schedule.AcousticMode);
        Assert.All(world.TurbineFleet.Turbines, t => Assert.True(t.SafeEnvironmentalOverrides.NightLowNoiseEnabled));
        Assert.Contains(evSchLow2, e => e.EventType == ActionButtonCatalog.ActuatorReceiptEventType
            && e.Metadata is not null && e.Metadata["actionBtnTag"] == "ACTION_BTN:FLEET:AUTO_SCHED_LOW"
            && e.Metadata["progressState"] == "COMPLETED");

        var schedStd = new CommandEnvelope(
            "sch-ac-std", 7, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, null,
            CommandType.UPDATE_FLEET_AUTOMATION_PROGRAMS,
            new Dictionary<string, string> { ["program"] = "SCHEDULE", ["acousticMode"] = "STANDARD" });
        (world, _) = await StepAsync(engine, world, tick: 8, commands: [schedStd], windMps: 10.0, minuteOfDay: 23 * 60);
        Assert.Equal(FleetAcousticMode.STANDARD, world.TurbineFleet.SafeFleetAutomation.TargetScheduleAcousticMode);
        Assert.Equal(1, world.TurbineFleet.SafeFleetAutomation.ScheduleAcousticTransitionTicks);
        Assert.All(world.TurbineFleet.Turbines, t => Assert.True(t.SafeEnvironmentalOverrides.NightLowNoiseEnabled));

        (world, var evSchStd2) = await StepAsync(engine, world, tick: 9, windMps: 10.0, minuteOfDay: 23 * 60);
        Assert.Null(world.TurbineFleet.SafeFleetAutomation.TargetScheduleAcousticMode);
        Assert.Equal(FleetAcousticMode.STANDARD, world.TurbineFleet.SafeFleetAutomation.Schedule.AcousticMode);
        Assert.All(world.TurbineFleet.Turbines, t => Assert.False(t.SafeEnvironmentalOverrides.NightLowNoiseEnabled));
        Assert.Contains(evSchStd2, e => e.EventType == ActionButtonCatalog.ActuatorReceiptEventType
            && e.Metadata is not null && e.Metadata["actionBtnTag"] == "ACTION_BTN:FLEET:AUTO_SCHED_STD"
            && e.Metadata["progressState"] == "COMPLETED");

        // Active Schedule -> Default acoustic override engages ManualOverrideHold immediately AND still completes on tick 2!
        var defHoldLow = new CommandEnvelope(
            "def-hold-ac-low", 9, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, null,
            CommandType.UPDATE_FLEET_AUTOMATION_PROGRAMS,
            new Dictionary<string, string> { ["program"] = "DEFAULT", ["acousticMode"] = "LOW_NOISE" });
        (world, var evHold1) = await StepAsync(engine, world, tick: 10, commands: [defHoldLow], windMps: 10.0, minuteOfDay: 23 * 60);
        Assert.True(world.TurbineFleet.SafeFleetAutomation.ManualOverrideHold);
        Assert.Equal(FleetAutomationProgramId.DEFAULT, world.TurbineFleet.SafeFleetAutomation.ActiveProgram);
        Assert.Equal(FleetAcousticMode.LOW_NOISE, world.TurbineFleet.SafeFleetAutomation.TargetDefaultAcousticMode);
        Assert.Equal(1, world.TurbineFleet.SafeFleetAutomation.DefaultAcousticTransitionTicks);
        Assert.All(world.TurbineFleet.Turbines, t => Assert.False(t.SafeEnvironmentalOverrides.NightLowNoiseEnabled));
        Assert.Contains(evHold1, e => e.EventType == ActionButtonCatalog.ActuatorReceiptEventType
            && e.Metadata is not null && e.Metadata["actionBtnTag"] == "ACTION_BTN:FLEET:AUTO_DEF_AC_LOW"
            && e.Metadata["progressState"] == "EXECUTING");

        (world, var evHold2) = await StepAsync(engine, world, tick: 11, windMps: 10.0, minuteOfDay: 23 * 60);
        Assert.True(world.TurbineFleet.SafeFleetAutomation.ManualOverrideHold);
        Assert.Null(world.TurbineFleet.SafeFleetAutomation.TargetDefaultAcousticMode);
        Assert.Equal(0, world.TurbineFleet.SafeFleetAutomation.DefaultAcousticTransitionTicks);
        Assert.Equal(FleetAcousticMode.LOW_NOISE, world.TurbineFleet.SafeFleetAutomation.DefaultProgram.AcousticMode);
        Assert.All(world.TurbineFleet.Turbines, t => Assert.True(t.SafeEnvironmentalOverrides.NightLowNoiseEnabled));
        Assert.Contains(evHold2, e => e.EventType == ActionButtonCatalog.ActuatorReceiptEventType
            && e.Metadata is not null && e.Metadata["actionBtnTag"] == "ACTION_BTN:FLEET:AUTO_DEF_AC_LOW"
            && e.Metadata["progressState"] == "COMPLETED");
    }
}
