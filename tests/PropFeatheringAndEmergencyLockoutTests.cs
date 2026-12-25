using WindPark.Adapters.Presets;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using Xunit;

namespace WindPark.Tests;

public sealed class PropFeatheringAndEmergencyLockoutTests
{
    [Fact]
    public async Task AggressiveFeathering_DeepensDownstreamWakeAndRaisesWear_WhileConservativeShrinksWakeAndWear()
    {
        var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
        baseWorld = baseWorld with { WeatherSite = baseWorld.WeatherSite with { FreeStreamWindSpeedMps = 10.0 } };

        // Place t-lead upwind (0,0) and t-trail downwind (346,200) along 240 deg wind vector.
        var lead = baseWorld.TurbineFleet.Turbines[0] with
        {
            TurbineId = "t-lead",
            Position = new Point2D(0.0, 0.0),
            PitchAlgorithm = PitchFeatherAlgorithm.BALANCED_NOMINAL
        };
        var trail = baseWorld.TurbineFleet.Turbines[0] with
        {
            TurbineId = "t-trail",
            Position = new Point2D(346.4, 200.0),
            PitchAlgorithm = PitchFeatherAlgorithm.BALANCED_NOMINAL
        };
        var initial = baseWorld with { TurbineFleet = baseWorld.TurbineFleet with { Turbines = [lead, trail] } };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false)
        ];

        await using var orch = new SimulationOrchestrator(42019UL, 1, initial, engines, enforceWallClockWatchdog: false);

        // 1. Baseline nominal wake & wear
        var rNom = await orch.StepTickAsync();
        double nomWake = rNom.WorldState.WeatherSite.TurbineWindSamples["t-trail"].WakeDeficitRatio;
        double nomLeadWear = rNom.WorldState.TurbineFleet.Turbines.Single(t => t.TurbineId == "t-lead").WearRateMultiplier;

        // 2. Switch upstream unit to AGGRESSIVE_MAX_OUTPUT -> allow 2-tick pitch slew + 1 tick wake update -> deeper wake & higher wear!
        orch.EnqueueCommand(new CommandEnvelope(
            "set-agg", rNom.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "t-lead",
            CommandType.SET_TURBINE_PITCH_ALGORITHM, new Dictionary<string, string> { ["algorithm"] = nameof(PitchFeatherAlgorithm.AGGRESSIVE_MAX_OUTPUT) }));
        await orch.StepTickAsync();
        await orch.StepTickAsync();
        var rAgg = await orch.StepTickAsync();
        double aggWake = rAgg.WorldState.WeatherSite.TurbineWindSamples["t-trail"].WakeDeficitRatio;
        double aggLeadWear = rAgg.WorldState.TurbineFleet.Turbines.Single(t => t.TurbineId == "t-lead").WearRateMultiplier;

        Assert.True(aggWake > nomWake * 1.25, $"Expected aggressive feathering to deepen wake ({aggWake:F3} vs {nomWake:F3}).");
        Assert.True(aggLeadWear > nomLeadWear * 1.30, $"Expected aggressive feathering to raise wear ({aggLeadWear:F2} vs {nomLeadWear:F2}).");

        // 3. Switch upstream unit to CONSERVATIVE_LOW_WEAR -> allow 2-tick pitch slew + 1 tick wake update -> smaller wake & lower wear!
        orch.EnqueueCommand(new CommandEnvelope(
            "set-cons", rAgg.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "t-lead",
            CommandType.SET_TURBINE_PITCH_ALGORITHM, new Dictionary<string, string> { ["algorithm"] = nameof(PitchFeatherAlgorithm.CONSERVATIVE_LOW_WEAR) }));
        await orch.StepTickAsync();
        await orch.StepTickAsync();
        var rCons = await orch.StepTickAsync();
        double consWake = rCons.WorldState.WeatherSite.TurbineWindSamples["t-trail"].WakeDeficitRatio;
        double consLeadWear = rCons.WorldState.TurbineFleet.Turbines.Single(t => t.TurbineId == "t-lead").WearRateMultiplier;

        Assert.True(consWake < nomWake * 0.85, $"Expected conservative feathering to shrink wake ({consWake:F3} vs {nomWake:F3}).");
        Assert.True(consLeadWear < nomLeadWear * 0.75, $"Expected conservative feathering to cut wear ({consLeadWear:F2} vs {nomLeadWear:F2}).");
    }

    [Fact]
    public async Task WakeShadowRecoveryAndHighWindLoadShed_ImproveTargetRegimes()
    {
        var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
        baseWorld = baseWorld with { WeatherSite = baseWorld.WeatherSite with { FreeStreamWindSpeedMps = 8.5 } };
        var lead = baseWorld.TurbineFleet.Turbines[0] with { TurbineId = "t-lead", Position = new Point2D(0.0, 0.0) };
        var trail = baseWorld.TurbineFleet.Turbines[0] with { TurbineId = "t-trail", Position = new Point2D(346.4, 200.0) };
        var initial = baseWorld with { TurbineFleet = baseWorld.TurbineFleet with { Turbines = [lead, trail] } };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false)
        ];

        await using var orch = new SimulationOrchestrator(42019UL, 1, initial, engines, enforceWallClockWatchdog: false);
        var rNom = await orch.StepTickAsync();
        double trailNomMw = rNom.WorldState.TurbineFleet.Turbines.Single(t => t.TurbineId == "t-trail").ActivePowerMw;

        // Switching shadowed downstream unit to WAKE_SHADOW_RECOVERY improves yield after 2-tick pitch slew.
        orch.EnqueueCommand(new CommandEnvelope(
            "wake-rec", rNom.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "t-trail",
            CommandType.SET_TURBINE_PITCH_ALGORITHM, new Dictionary<string, string> { ["algorithm"] = nameof(PitchFeatherAlgorithm.WAKE_SHADOW_RECOVERY) }));
        await orch.StepTickAsync();
        var rRec = await orch.StepTickAsync();
        double trailRecMw = rRec.WorldState.TurbineFleet.Turbines.Single(t => t.TurbineId == "t-trail").ActivePowerMw;
        Assert.True(trailRecMw > trailNomMw * 1.05, $"Expected wake recovery output ({trailRecMw:F2} MW) > nominal ({trailNomMw:F2} MW).");
    }

    [Fact]
    public void FeatheringProfileStore_ProvidesNonDeletableOemDefault_AndSavesReloadsDeletesCustomProfiles()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"windpark-profiles-{Guid.NewGuid():N}.json");
        try
        {
            var store = new FeatheringProfileStore(tempPath);
            store.EnsureDefaultProfiles(["TUR-001", "TUR-002", "TUR-003"]);

            // Only built-in OEM Default exists initially; legacy seeded defaults are removed.
            Assert.Single(store.Profiles);
            var oem = store.Find("OEM Default");
            Assert.NotNull(oem);
            Assert.True(oem.IsBuiltIn);
            Assert.Null(store.Find("High Wind Advisory"));
            Assert.Null(store.Find("Low Demand"));
            Assert.Null(store.Find("Wake-Balanced Fleet"));
            Assert.Null(store.Find("Peak Demand Over-Boost"));
            Assert.All(oem.TurbineAlgorithms.Values, a => Assert.Equal(PitchFeatherAlgorithm.BALANCED_NOMINAL, a));
            Assert.NotNull(oem.TurbineYawOffsetsDeg);
            Assert.All(oem.TurbineYawOffsetsDeg.Values, y => Assert.Equal(0.0, y, 2));

            // Built-in OEM Default cannot be deleted or overwritten.
            Assert.False(store.DeleteProfile("OEM Default"));
            Assert.NotNull(store.Find("OEM Default"));
            Assert.Throws<InvalidOperationException>(() =>
                store.SaveProfile("OEM Default", "Attempted overwrite", new Dictionary<string, PitchFeatherAlgorithm>()));

            var customMix = new Dictionary<string, PitchFeatherAlgorithm>
            {
                ["TUR-001"] = PitchFeatherAlgorithm.LEADING_LOW_WIND_BOOST,
                ["TUR-002"] = PitchFeatherAlgorithm.WAKE_SHADOW_RECOVERY,
                ["TUR-003"] = PitchFeatherAlgorithm.CONSERVATIVE_LOW_WEAR
            };
            store.SaveProfile("Night Shift Custom", "Custom operator mix", customMix);

            // Reload from disk in a fresh store instance -> verifies persistence + built-in OEM Default intact!
            var reloaded = new FeatheringProfileStore(tempPath);
            Assert.NotNull(reloaded.Find("OEM Default"));
            var recalled = reloaded.Find("Night Shift Custom");
            Assert.NotNull(recalled);
            Assert.False(recalled.IsBuiltIn);
            Assert.Equal(PitchFeatherAlgorithm.LEADING_LOW_WIND_BOOST, recalled.TurbineAlgorithms["TUR-001"]);
            Assert.Equal(PitchFeatherAlgorithm.WAKE_SHADOW_RECOVERY, recalled.TurbineAlgorithms["TUR-002"]);
            Assert.Equal(PitchFeatherAlgorithm.CONSERVATIVE_LOW_WEAR, recalled.TurbineAlgorithms["TUR-003"]);

            Assert.True(reloaded.DeleteProfile("Night Shift Custom"));
            Assert.Null(reloaded.Find("Night Shift Custom"));
            Assert.NotNull(reloaded.Find("OEM Default"));
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [Fact]
    public async Task PlantAndUnitEmergencyStop_LockOutControlsUntilBothInspectionAndMechanicalRepairComplete()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine()
        ];

        await using var orch = new SimulationOrchestrator(42019UL, 1, initial, engines, enforceWallClockWatchdog: false);

        // Execute EMERGENCY_STOP_TURBINE across every turbine in the fleet -> mechanical E-Stop lockout on each unit!
        foreach (var unit in initial.TurbineFleet.Turbines)
        {
            orch.EnqueueCommand(new CommandEnvelope(
                $"unit-estop-{unit.TurbineId}", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, unit.TurbineId,
                CommandType.EMERGENCY_STOP_TURBINE, new Dictionary<string, string>()));
        }
        var rStopped = await orch.StepTickAsync();

        Assert.All(rStopped.WorldState.TurbineFleet.Turbines, t =>
        {
            Assert.True(t.EmergencyStopLockout);
            Assert.Equal(0.0, t.ActivePowerMw);
            Assert.False(t.BreakerClosed);
        });

        // Attempting to restart or change feathering algorithm on locked-out TUR-001 MUST BE BLOCKED (LOCK-201)!
        orch.EnqueueCommand(new CommandEnvelope(
            "try-restart", rStopped.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.COMMAND_TURBINE_RESTART, new Dictionary<string, string>()));
        orch.EnqueueCommand(new CommandEnvelope(
            "try-algo", rStopped.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.SET_TURBINE_PITCH_ALGORITHM, new Dictionary<string, string> { ["algorithm"] = nameof(PitchFeatherAlgorithm.AGGRESSIVE_MAX_OUTPUT) }));
        var rBlocked = await orch.StepTickAsync();
        Assert.Contains(rBlocked.EmittedEvents, e => e.AlarmCode == "LOCK-201" && e.TargetEntityId == "TUR-001");
        var t1Blocked = rBlocked.WorldState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
        Assert.True(t1Blocked.EmergencyStopLockout);
        Assert.Equal(PitchFeatherAlgorithm.BALANCED_NOMINAL, t1Blocked.PitchAlgorithm);

        // Step A: Engage LOTO on stopped TUR-001 & complete ONLY inspection -> STILL locked out until mechanical repair completes!
        orch.EnqueueCommand(new CommandEnvelope(
            "loto-t1", rBlocked.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.ENGAGE_TURBINE_LOTO, new Dictionary<string, string>()));
        orch.EnqueueCommand(new CommandEnvelope(
            "insp-t1", rBlocked.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.BOOK_INSPECTION_SERVICE, new Dictionary<string, string>()));
        for (int i = 0; i < 8; i++) await orch.StepTickAsync();

        var t1AfterInsp = orch.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
        Assert.True(t1AfterInsp.EmergencyInspectionCompleted);
        Assert.True(t1AfterInsp.EmergencyStopLockout);

        // Step B: Complete BRAKING_SPEED mechanical repair -> clears EmergencyStopLockout and emits MAINT-105!
        orch.EnqueueCommand(new CommandEnvelope(
            "rep-brake-t1", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.BRAKING_SPEED),
                ["workType"] = nameof(WorkOrderType.CORRECTIVE),
                ["schedulingMode"] = nameof(WorkSchedulingMode.EMERGENCY_EXPEDITED)
            }));

        bool sawUnlockedEvent = false;
        for (int i = 0; i < 80; i++)
        {
            var r = await orch.StepTickAsync();
            if (r.EmittedEvents.Any(e => e.AlarmCode == "MAINT-105" && e.TargetEntityId == "TUR-001"))
            {
                sawUnlockedEvent = true;
                break;
            }
        }
        // Let crew finish demobilizing so LOTO removal is safe with zero OSHA procedural violation
        for (int i = 0; i < 40; i++)
        {
            await orch.StepTickAsync();
            if (orch.CurrentState.WorkEmergency.WorkOrders!.All(o => o.Status is WorkOrderStatus.RETURNING or WorkOrderStatus.COMPLETED)) break;
        }

        Assert.True(sawUnlockedEvent, "Expected MAINT-105 alert when emergency-stop inspection & repair finish.");
        var t1AwaitingSysArm = orch.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
        Assert.True(t1AwaitingSysArm.EmergencyStopLockout, "Unit should remain in E-Stop lockout until operator executes SYS ARM.");
        Assert.True(t1AwaitingSysArm.EmergencyInspectionCompleted);
        Assert.True(t1AwaitingSysArm.EmergencyRepairCompleted);
        Assert.True(t1AwaitingSysArm.LotoLocked, "Unit should stay in LOTO until operator manually removes LOTO.");

        // Operator executes Unit SYS ARM (5-tick pulsing-Red arming sequence) -> clears emergency lockout while keeping LOTO active.
        orch.EnqueueCommand(new CommandEnvelope(
            "sys-arm-t1", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.ARM_TURBINE_EMERGENCY, new Dictionary<string, string>()));
        for (int i = 0; i < 6; i++) await orch.StepTickAsync();

        var t1StillLoto = orch.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
        Assert.False(t1StillLoto.EmergencyStopLockout, "Unit E-Stop lockout should clear once 5-tick SYS ARM finishes.");
        Assert.True(t1StillLoto.LotoLocked, "Unit should stay in LOTO until operator manually removes LOTO.");

        // Operator removes LOTO & restarts unit -> resumes normal generation!
        orch.EnqueueCommand(new CommandEnvelope(
            "rm-loto-t1", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.REMOVE_TURBINE_LOTO, new Dictionary<string, string>()));
        await orch.StepTickAsync();
        orch.EnqueueCommand(new CommandEnvelope(
            "restart-t1", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.COMMAND_TURBINE_RESTART, new Dictionary<string, string>()));
        for (int i = 0; i < 5; i++) await orch.StepTickAsync();

        var t1Unlocked = orch.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
        Assert.False(t1Unlocked.LotoLocked);
        Assert.True(t1Unlocked.ActivePowerMw > 0.0);
    }

    [Fact]
    public async Task EmergencySafetyInspection_AfterPlantEmergencyStop_DoesNotDeadlockInWaitingWeatherGate()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.0);

        await using var orch = new SimulationOrchestrator(
            masterSeed: 88211UL,
            simulatedMinutesPerTick: 10,
            initialState: world,
            engines:
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new ChaosEngine(events: [], wrenches: [], map: bundle.Map),
                new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
                new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile)
            ],
            enforceWallClockWatchdog: false);

        // 1. Trigger EMERGENCY_STOP_TURBINE on all turbines + EMERGENCY_PLANT_TRIP posture -> all units enter EmergencyStopLockout & FAULT_TRIP!
        foreach (var unit in world.TurbineFleet.Turbines)
        {
            orch.EnqueueCommand(new CommandEnvelope(
                $"unit-estop-{unit.TurbineId}", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, unit.TurbineId,
                CommandType.EMERGENCY_STOP_TURBINE, new Dictionary<string, string>()));
        }
        orch.EnqueueCommand(new CommandEnvelope(
            "posture-trip", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, null,
            CommandType.SET_PLANT_POSTURE, new Dictionary<string, string> { ["posture"] = nameof(PlantPosture.EMERGENCY_PLANT_TRIP) }));
        await orch.StepTickAsync();

        // 2. Engage LOTO on TUR-001 and dispatch EMERGENCY_SAFETY_INSPECTION while other units remain in FAULT_TRIP!
        orch.EnqueueCommand(new CommandEnvelope(
            "loto-t1", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.ENGAGE_TURBINE_LOTO, new Dictionary<string, string>()));
        await orch.StepTickAsync();

        orch.EnqueueCommand(new CommandEnvelope(
            "emg-insp-t1", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["templateId"] = "pw-emergency-safety-inspection",
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.YAW_TOWER_NACELLE),
                ["workType"] = nameof(WorkOrderType.EMERGENCY_SAFETY_INSPECTION),
                ["resourceType"] = nameof(DispatchResourceType.PLANT_WORKFORCE),
                ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY)
            }));

        bool enteredWeatherGate = false;
        bool inspectionDone = false;
        for (int i = 0; i < 60; i++)
        {
            await orch.StepTickAsync();
            var wo = orch.CurrentState.WorkEmergency.WorkOrders!.FirstOrDefault(o =>
                o.TargetEntityId == "TUR-001" && o.WorkType == WorkOrderType.EMERGENCY_SAFETY_INSPECTION);
            if (wo is not null && wo.Status == WorkOrderStatus.WAITING_WEATHER_GATE)
            {
                enteredWeatherGate = true;
            }
            if (orch.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001").EmergencyInspectionCompleted)
            {
                inspectionDone = true;
                break;
            }
        }

        Assert.False(enteredWeatherGate, "EMERGENCY_SAFETY_INSPECTION must never deadlock in WAITING_WEATHER_GATE after an emergency stop.");
        Assert.True(inspectionDone, "Expected EMERGENCY_SAFETY_INSPECTION to complete cleanly while plant/other turbines are still in emergency trip.");
    }

    [Fact]
    public async Task UnitEmergencyStop_NonFire_EmitsPersistentCriticalEmerg401Alarm_UntilExplicitlyAcknowledged()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        initial = initial with
        {
            WeatherSite = initial.WeatherSite with { FreeStreamWindSpeedMps = 8.0 }
        };
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine()
        ];

        await using var orch = new SimulationOrchestrator(42020UL, 1, initial, engines, enforceWallClockWatchdog: false);
        await using var session = new WindPark.Adapters.Session.SimulationSessionHost("Test Map", orch, "test-map");

        // Trigger non-fire EMERGENCY_STOP_TURBINE on TUR-001 at moderate wind (8.0 m/s).
        orch.EnqueueCommand(new CommandEnvelope(
            "unit-estop-t1", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.EMERGENCY_STOP_TURBINE, new Dictionary<string, string>()));
        var rStopped = await orch.StepTickAsync();

        // Both BRAKE-201 and separate non-sensor CRITICAL EMERG-401 must be emitted.
        Assert.Contains(rStopped.EmittedEvents, e => e.AlarmCode == "BRAKE-201" && e.TargetEntityId == "TUR-001");
        var emerg401 = Assert.Single(rStopped.EmittedEvents, e =>
            e.AlarmCode == "EMERG-401"
            && e.EventType == "TURBINE_EMERGENCY_STOP_LOCKOUT"
            && e.TargetEntityId == "TUR-001");
        Assert.Equal(AlarmSeverity.CRITICAL, emerg401.Severity);
        Assert.Equal(EventVisibility.PLAYER_SCADA, emerg401.Visibility);
        Assert.True(emerg401.Metadata is null || !emerg401.Metadata.ContainsKey("sensorId"));
        Assert.True(emerg401.Metadata is null || !emerg401.Metadata.ContainsKey("controllerModuleId"));
        Assert.DoesNotContain("\u2014", emerg401.Summary);

        // Now run through SimulationSessionHost to verify EMERG-401 persists through SYS ARM until explicit ACK.
        await using var orch2 = new SimulationOrchestrator(42021UL, 1, initial,
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine()
        ], enforceWallClockWatchdog: false);
        await using var session2 = new WindPark.Adapters.Session.SimulationSessionHost("Test Map", orch2, "test-map");
        session2.SubmitCommand(new CommandEnvelope(
            "s-estop-t1", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.EMERGENCY_STOP_TURBINE, new Dictionary<string, string>()));
        await session2.StepOnceAsync();

        var activeEmerg = Assert.Single(session2.CurrentSnapshot.ActiveAlarms, a => a.AlarmCode == "EMERG-401" && a.TargetEntityId == "TUR-001");

        // Complete LOTO + inspection + repair + SYS ARM.
        session2.SubmitCommand(new CommandEnvelope(
            "s-loto-t1", session2.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.ENGAGE_TURBINE_LOTO, new Dictionary<string, string>()));
        session2.SubmitCommand(new CommandEnvelope(
            "s-insp-t1", session2.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.BOOK_INSPECTION_SERVICE, new Dictionary<string, string>()));
        session2.SubmitCommand(new CommandEnvelope(
            "s-rep-t1", session2.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.BRAKING_SPEED),
                ["workType"] = nameof(WorkOrderType.CORRECTIVE),
                ["schedulingMode"] = nameof(WorkSchedulingMode.EMERGENCY_EXPEDITED)
            }));
        for (int i = 0; i < 80; i++)
        {
            await session2.StepOnceAsync();
            var t1 = session2.CurrentSnapshot.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
            if (t1.EmergencyInspectionCompleted && t1.EmergencyRepairCompleted) break;
        }
        session2.SubmitCommand(new CommandEnvelope(
            "s-sysarm-t1", session2.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.ARM_TURBINE_EMERGENCY, new Dictionary<string, string>()));
        for (int i = 0; i < 6; i++) await session2.StepOnceAsync();

        var t1Armed = session2.CurrentSnapshot.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
        Assert.False(t1Armed.EmergencyStopLockout);
        Assert.Contains(session2.CurrentSnapshot.ActiveAlarms, a => a.EventId == activeEmerg.EventId);

        // Explicit ACK moves EMERG-401 out of ActiveAlarms into AcknowledgedAlarms.
        session2.SubmitCommand(new CommandEnvelope(
            "s-ack-emerg", session2.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, null,
            CommandType.ACKNOWLEDGE_ALARM, new Dictionary<string, string> { ["eventId"] = activeEmerg.EventId }));
        Assert.DoesNotContain(session2.CurrentSnapshot.ActiveAlarms, a => a.EventId == activeEmerg.EventId);
        Assert.Contains(session2.CurrentSnapshot.AcknowledgedAlarms!, h => h.Alarm.EventId == activeEmerg.EventId);
    }

    [Fact]
    public async Task UnitEmergencyStop_RaisesEmerg401ImmediatelyAtFrame0_DeduplicatesOnNextTick_AndSkipsIneligibleLotoUnit()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        initial = initial with
        {
            WeatherSite = initial.WeatherSite with { FreeStreamWindSpeedMps = 8.0 }
        };
        var turbines = initial.TurbineFleet.Turbines.ToList();
        int idx2 = turbines.FindIndex(t => t.TurbineId == "TUR-002");
        turbines[idx2] = turbines[idx2] with { LotoLocked = true };
        initial = initial with { TurbineFleet = initial.TurbineFleet with { Turbines = turbines } };

        await using var orch = new SimulationOrchestrator(42022UL, 1, initial,
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine()
        ], enforceWallClockWatchdog: false);
        await using var session = new WindPark.Adapters.Session.SimulationSessionHost("Test Map", orch, "test-map");

        // Submitting EMERGENCY_STOP_TURBINE on eligible TUR-001 raises EMERG-401 synchronously at t = 0 ms (before StepOnceAsync).
        session.SubmitCommand(new CommandEnvelope(
            "imm-estop-t1", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.EMERGENCY_STOP_TURBINE, new Dictionary<string, string>()));

        var immediateEmerg = Assert.Single(session.CurrentSnapshot.ActiveAlarms, a =>
            a.AlarmCode == "EMERG-401" && a.TargetEntityId == "TUR-001");
        Assert.Equal(AlarmSeverity.CRITICAL, immediateEmerg.Severity);
        Assert.Equal("TURBINE_EMERGENCY_STOP_LOCKOUT", immediateEmerg.EventType);
        Assert.True(immediateEmerg.Metadata is null || !immediateEmerg.Metadata.ContainsKey("sensorId"));
        Assert.True(immediateEmerg.Metadata is null || !immediateEmerg.Metadata.ContainsKey("controllerModuleId"));

        // Submitting EMERGENCY_STOP_TURBINE on LOTO-locked TUR-002 must NOT raise an immediate phantom EMERG-401.
        session.SubmitCommand(new CommandEnvelope(
            "imm-estop-t2", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-002",
            CommandType.EMERGENCY_STOP_TURBINE, new Dictionary<string, string>()));
        Assert.DoesNotContain(session.CurrentSnapshot.ActiveAlarms, a =>
            a.AlarmCode == "EMERG-401" && a.TargetEntityId == "TUR-002");

        // Stepping 1 tick deduplicates the engine's EMERG-401 for TUR-001 while surfacing BRAKE-201 normally.
        await session.StepOnceAsync();
        Assert.Single(session.CurrentSnapshot.ActiveAlarms, a =>
            a.AlarmCode == "EMERG-401" && a.TargetEntityId == "TUR-001");
        Assert.Contains(session.CurrentSnapshot.ActiveAlarms, a =>
            a.AlarmCode == "BRAKE-201" && a.TargetEntityId == "TUR-001");
    }

    [Fact]
    public async Task UnitEmergencyStop_DebugJumpTicks_DeduplicatesEmerg401()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        initial = initial with
        {
            WeatherSite = initial.WeatherSite with { FreeStreamWindSpeedMps = 8.0 }
        };

        await using var orch = new SimulationOrchestrator(42023UL, 1, initial,
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine()
        ], enforceWallClockWatchdog: false);
        await using var session = new WindPark.Adapters.Session.SimulationSessionHost(
            "Test Map", orch, "test-map", debugUiEnabled: true);

        session.SubmitCommand(new CommandEnvelope(
            "jump-estop-t1", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.EMERGENCY_STOP_TURBINE, new Dictionary<string, string>()));
        Assert.Single(session.CurrentSnapshot.ActiveAlarms, a =>
            a.AlarmCode == "EMERG-401" && a.TargetEntityId == "TUR-001");

        await session.DebugJumpTicksAsync(3);
        Assert.Single(session.CurrentSnapshot.ActiveAlarms, a =>
            a.AlarmCode == "EMERG-401" && a.TargetEntityId == "TUR-001");
        Assert.Contains(session.CurrentSnapshot.ActiveAlarms, a =>
            a.AlarmCode == "BRAKE-201" && a.TargetEntityId == "TUR-001");
    }
}
