using System.Text.Json;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using WindPark.Persistence;
using Xunit;

namespace WindPark.Tests;

public sealed class AutonomousRoadmapTests
{
    [Fact]
    public async Task AcousticNoiseDba_ScalesWithSpeedFeatheringAlgorithmAndStoppedState()
    {
        double stopped = TurbineSubsystemsEngine.ComputeAcousticNoiseDba(0.0, 9.0, 5.0, 0.1, PitchFeatherAlgorithm.BALANCED_NOMINAL, false);
        double conservative = TurbineSubsystemsEngine.ComputeAcousticNoiseDba(11.0, 10.5, 5.0, 1.4, PitchFeatherAlgorithm.CONSERVATIVE_LOW_WEAR, false);
        double loadShed = TurbineSubsystemsEngine.ComputeAcousticNoiseDba(11.0, 10.5, 5.0, 1.4, PitchFeatherAlgorithm.HIGH_WIND_LOAD_SHED, false);
        double balanced = TurbineSubsystemsEngine.ComputeAcousticNoiseDba(11.0, 10.5, 5.0, 1.4, PitchFeatherAlgorithm.BALANCED_NOMINAL, false);
        double aggressive = TurbineSubsystemsEngine.ComputeAcousticNoiseDba(11.0, 10.5, 5.0, 1.4, PitchFeatherAlgorithm.AGGRESSIVE_MAX_OUTPUT, false);
        double eroded = TurbineSubsystemsEngine.ComputeAcousticNoiseDba(11.0, 10.5, 65.0, 1.4, PitchFeatherAlgorithm.BALANCED_NOMINAL, false);
        double directDrive = TurbineSubsystemsEngine.ComputeAcousticNoiseDba(11.0, 10.5, 5.0, 1.4, PitchFeatherAlgorithm.BALANCED_NOMINAL, true);

        Assert.True(stopped < 45.0, $"Stopped turbine should be quiet ({stopped} dBA)");
        Assert.True(conservative < loadShed);
        Assert.True(loadShed < balanced);
        Assert.True(balanced < aggressive);
        Assert.True(eroded > balanced + 3.0);
        Assert.True(directDrive < balanced);

        // Live orchestrator check: parked turbine drops to quiet ambient noise floor vs running turbine
        var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
        var running = baseWorld.TurbineFleet.Turbines[0] with { PitchAlgorithm = PitchFeatherAlgorithm.AGGRESSIVE_MAX_OUTPUT };
        var parked = baseWorld.TurbineFleet.Turbines[0] with { TurbineId = "TUR-002", ParkedByOperator = true, BreakerClosed = false };
        var initial = baseWorld with { TurbineFleet = baseWorld.TurbineFleet with { Turbines = [running, parked] } };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new PlantBessGridEngine(),
            new WorkFleetEmergencyEngine()
        ];

        await using var orch = new SimulationOrchestrator(51001UL, 1, initial, engines, enforceWallClockWatchdog: false);
        var r = await orch.StepTickAsync();
        double runDba = r.WorldState.TurbineFleet.Turbines[0].SafeTelemetry.AcousticNoiseDba;
        double parkDba = r.WorldState.TurbineFleet.Turbines[1].SafeTelemetry.AcousticNoiseDba;
        Assert.True(runDba > 90.0 && runDba <= 118.0, $"Expected running dBA in utility range, got {runDba}");
        Assert.True(parkDba < 45.0, $"Expected parked dBA near ambient floor, got {parkDba}");
    }

    [Fact]
    public async Task HiddenEquipmentProperties_AdvanceDeterministicallyInChaosEngine_AndNeverLeakToScadaSnapshot()
    {
        var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
        var seededHidden = new List<HiddenPropertyRecord>
        {
            new("TUR-001", "latent_blade_delamination", HiddenPropertyKind.BOOL_FLAG, BoolValue: true),
            new("BES-001", "thermal_runaway_countdown", HiddenPropertyKind.COUNTDOWN_TIMER, TicksRemaining: 3),
            new("TUR-001-NAC-ANEM", "ice_drift_rate_modifier", HiddenPropertyKind.RATE_MODIFIER, NumericValue: 1.65)
        };
        var initial = baseWorld with
        {
            ChaosInternal = baseWorld.ChaosInternal with { HiddenProperties = seededHidden }
        };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new PlantBessGridEngine(),
            new WorkFleetEmergencyEngine()
        ];

        await using var orch = new SimulationOrchestrator(51002UL, 1, initial, engines, enforceWallClockWatchdog: false);
        var r1 = await orch.StepTickAsync();
        var r2 = await orch.StepTickAsync();

        var countdown = ChaosEngine.GetHiddenProperty(r2.WorldState.ChaosInternal, "BES-001", "thermal_runaway_countdown");
        Assert.NotNull(countdown);
        Assert.Equal(1, countdown!.TicksRemaining);

        var sealHidden = ChaosEngine.GetHiddenProperty(r2.WorldState.ChaosInternal, "TUR-001", "nacelle_weather_seal_integrity");
        Assert.NotNull(sealHidden);
        Assert.Equal(HiddenPropertyKind.HEALTH_PCT, sealHidden!.Kind);
        Assert.Equal(r2.WorldState.TurbineFleet.Turbines[0].HousingSealIntegrityPct, sealHidden.NumericValue);

        var flagProp = ChaosEngine.GetHiddenProperty(r2.WorldState.ChaosInternal, "TUR-001", "latent_blade_delamination");
        Assert.True(flagProp!.BoolValue);

        // Strict Chaos Visibility Firewall: ScadaSnapshot JSON MUST NEVER contain HiddenProperties or any property keys!
        var snap = ScadaSnapshotProjector.Project(r2.WorldState, r2.EmittedEvents, r2.SupervisionRecords);
        string snapJson = JsonSerializer.Serialize(snap);
        Assert.DoesNotContain("latent_blade_delamination", snapJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("thermal_runaway_countdown", snapJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("nacelle_weather_seal_integrity", snapJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("HiddenProperties", snapJson, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UserCustomSensorAlarms_TriggerSequentially_HonorHysteresisAndAutoSlow_AndSupportEditDelete()
    {
        var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
        // Set brake pad wear at 68% so >= 65% rule triggers immediately on tick 1
        var worn = baseWorld.TurbineFleet.Turbines[0] with
        {
            Telemetry = baseWorld.TurbineFleet.Turbines[0].SafeTelemetry with { BrakePadWearPct = 68.0 }
        };
        var initial = baseWorld with { TurbineFleet = baseWorld.TurbineFleet with { Turbines = [worn] } };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new PlantBessGridEngine(),
            new WorkFleetEmergencyEngine()
        ];

        await using var orch = new SimulationOrchestrator(51003UL, 1, initial, engines, enforceWallClockWatchdog: false);
        await using var host = new SimulationSessionHost("Custom Alarm Test", orch);
        host.SetSpeedMultiplier(50);

        var r1 = host.AddUserAlarmRule("TUR-001-BRK-WEAR", SensorAlarmComparisonOp.GREATER_OR_EQUAL, 65.0, AlarmSeverity.INFO, "Brake wear advisory");
        var r2 = host.AddUserAlarmRule("TUR-001-OIL-LVL", SensorAlarmComparisonOp.LESS_OR_EQUAL, 99.0, AlarmSeverity.WARNING, "Early oil watch");
        Assert.Equal("USR-1", r1.AlarmCode);
        Assert.Equal("USR-2", r2.AlarmCode);

        var snap1 = await host.StepOnceAsync();
        Assert.Contains(snap1.ActiveAlarms, a => a.AlarmCode == "USR-1" && a.Severity == AlarmSeverity.INFO);
        Assert.Contains(snap1.ActiveAlarms, a => a.AlarmCode == "USR-2" && a.Severity == AlarmSeverity.WARNING);
        // WARNING user alert must auto-slow speed back to 1X!
        Assert.Equal(1, host.SpeedMultiplier);

        // SensorAlertHistory must record USR-1 on TUR-001-BRK-WEAR!
        var brkHist = host.GetSensorAlertHistory("TUR-001-BRK-WEAR");
        Assert.Contains(brkHist.RecentAlerts, a => a.AlarmCode == "USR-1");

        // Tick 2: Hysteresis latch prevents duplicate USR-1 / USR-2 spam while still over threshold!
        var snap2 = await host.StepOnceAsync();
        Assert.Equal(1, snap2.ActiveAlarms.Count(a => a.AlarmCode == "USR-1"));
        Assert.Equal(1, snap2.ActiveAlarms.Count(a => a.AlarmCode == "USR-2"));

        // Edit & Delete rules
        Assert.True(host.UpdateUserAlarmRule(r1.RuleId, SensorAlarmComparisonOp.GREATER_OR_EQUAL, 80.0, AlarmSeverity.CRITICAL, "Updated", enabled: false));
        var updated = host.GetUserAlarmRules("TUR-001-BRK-WEAR").Single();
        Assert.False(updated.Enabled);
        Assert.Equal(80.0, updated.ThresholdValue);
        Assert.True(host.DeleteUserAlarmRule(r2.RuleId));
        Assert.Single(host.GetUserAlarmRules());
    }

    [Fact]
    public async Task Watchlist_TracksBothSensorsAndTurbineComponents_AndStaysSyncedOnRemove()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new PlantBessGridEngine(),
            new WorkFleetEmergencyEngine()
        ];

        await using var orch = new SimulationOrchestrator(51004UL, 1, initial, engines, enforceWallClockWatchdog: false);
        await using var host = new SimulationSessionHost("Watchlist Test", orch);

        host.SetSensorWatched("TUR-001-OIL-LVL", true);
        host.SetTurbineComponentWatched("TUR-001", "drivetrain", "Gearbox & Oil Reservoir", true);

        Assert.True(host.IsSensorWatched("TUR-001-OIL-LVL"));
        Assert.True(host.IsTurbineComponentWatched("TUR-001", "drivetrain"));

        var entries = host.GetWatchlistEntries();
        Assert.Equal(2, entries.Count);
        Assert.Contains(entries, e => e.Kind == WatchlistEntryKind.SENSOR && e.TargetId == "TUR-001-OIL-LVL");
        Assert.Contains(entries, e => e.Kind == WatchlistEntryKind.TURBINE_COMPONENT && e.HostEntityId == "TUR-001" && e.TargetId == "drivetrain");

        // Removing the sensor entry via RemoveWatchlistEntry also clears IsSensorWatched!
        var sensorEntry = entries.Single(e => e.Kind == WatchlistEntryKind.SENSOR);
        Assert.True(host.RemoveWatchlistEntry(sensorEntry.EntryId));
        Assert.False(host.IsSensorWatched("TUR-001-OIL-LVL"));
        Assert.Single(host.GetWatchlistEntries());
    }

    [Fact]
    public async Task VersionedSaveLoad_PersistsFull5EngineState_ChaosHiddenProps_SessionBuffers_PeriodicAndExitAutosave()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"windpark-save-test-{Guid.NewGuid():N}");
        try
        {
            var repo = new SaveSlotRepository(tempDir);
            var initialSlots = repo.ListAllSlots();
            Assert.Single(initialSlots);
            Assert.Equal("slot-1", initialSlots[0].SlotId);
            Assert.False(initialSlots[0].IsOccupied);

            var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
            var seeded = baseWorld with
            {
                ChaosInternal = baseWorld.ChaosInternal with
                {
                    HiddenProperties = [new HiddenPropertyRecord("TUR-001", "save_roundtrip_flag", HiddenPropertyKind.BOOL_FLAG, BoolValue: true)]
                }
            };

            ISimulationEngine[] CreateEngines() =>
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new ChaosEngine(),
                new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
                new PlantBessGridEngine(),
                new WorkFleetEmergencyEngine()
            ];

            int autosaveHits = 0;
            await using (var orch = new SimulationOrchestrator(51005UL, 1, seeded, CreateEngines(), enforceWallClockWatchdog: false))
            await using (var host = new SimulationSessionHost(
                mapTitle: "Nebraska Great Plains Test",
                orchestrator: orch,
                mapId: "nebraska-great-plains",
                saveRepository: repo,
                activeSaveSlotId: "slot-2",
                autosaveIntervalTicks: 5))
            {
                host.SessionSaved += _ => autosaveHits++;
                host.SetSensorWatched("TUR-001-OIL-LVL", true);
                host.SetTurbineComponentWatched("TUR-001", "drivetrain", "Gearbox & Oil Reservoir", true);
                host.AddUserAlarmRule("TUR-001-BRK-WEAR", SensorAlarmComparisonOp.GREATER_OR_EQUAL, 60.0, AlarmSeverity.WARNING, "Saved brake rule");

                for (int i = 0; i < 6; i++)
                {
                    await host.StepOnceAsync();
                }

                // Periodic autosave fired at tick 5!
                Assert.True(autosaveHits >= 1);
            }
            // Exit autosave flushed tick 6!

            var slotsAfter = repo.ListAllSlots();
            var slot2 = slotsAfter.Single(s => s.SlotId == "slot-2");
            Assert.True(slot2.IsOccupied);
            Assert.Equal(6, slot2.CurrentTick);
            Assert.Equal("Nebraska Great Plains Test", slot2.MapTitle);

            var loaded = repo.LoadSlot("slot-2");
            Assert.NotNull(loaded);
            Assert.Equal(SaveGameMigrator.CurrentSchemaVersion, loaded!.SchemaVersion);
            Assert.Equal(51005UL, loaded.MasterSeed);
            Assert.Equal(6, loaded.CurrentTick);
            Assert.NotNull(ChaosEngine.GetHiddenProperty(loaded.State.ChaosInternal, "TUR-001", "save_roundtrip_flag"));
            Assert.True(ChaosEngine.GetHiddenProperty(loaded.State.ChaosInternal, "TUR-001", "save_roundtrip_flag")!.BoolValue);

            // Resume into a brand-new session host and verify buffers & rules survived intact!
            await using var orch2 = new SimulationOrchestrator(loaded.MasterSeed, loaded.SimulatedMinutesPerTick, loaded.State, CreateEngines(), enforceWallClockWatchdog: false);
            await using var host2 = new SimulationSessionHost(
                mapTitle: loaded.MapTitle ?? loaded.MapId,
                orchestrator: orch2,
                mapId: loaded.MapId,
                saveRepository: repo,
                activeSaveSlotId: "slot-2",
                restoredBuffers: loaded.SessionBuffers);

            Assert.True(host2.IsSensorWatched("TUR-001-OIL-LVL"));
            Assert.True(host2.IsTurbineComponentWatched("TUR-001", "drivetrain"));
            var restoredRule = Assert.Single(host2.GetUserAlarmRules());
            Assert.Equal("USR-1", restoredRule.AlarmCode);
            Assert.Equal("Saved brake rule", restoredRule.CustomLabel);

            // Verify clean-break 0.4.0 save normalization fills null session buffers and defaults cleanly
            var unbufferedDoc = loaded with
            {
                SchemaVersion = "0.4.0",
                MapTitle = null,
                SessionBuffers = null
            };
            var normalized = SaveGameMigrator.MigrateToCurrent(unbufferedDoc);
            Assert.Equal(SaveGameMigrator.CurrentSchemaVersion, normalized.SchemaVersion);
            Assert.NotNull(normalized.SessionBuffers);
            Assert.Equal("nebraska-great-plains", normalized.MapTitle);

            Assert.True(repo.DeleteSlot("slot-2"));
            Assert.Null(repo.LoadSlot("slot-2"));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task WorkforceExpansion_HireCrewDeductsOnboarding_AddsPayroll_EnablesConcurrentWork_AndAllowsIdleDismissal()
    {
        var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
        var t1 = baseWorld.TurbineFleet.Turbines[0] with { ParkedByOperator = true, LotoLocked = true, BreakerClosed = false, OperationalState = TurbineOperationalState.LOTO_MAINTENANCE };
        var t2 = t1 with { TurbineId = "TUR-002" };
        var initial = baseWorld with { TurbineFleet = baseWorld.TurbineFleet with { Turbines = [t1, t2] } };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new PlantBessGridEngine(),
            new WorkFleetEmergencyEngine()
        ];

        await using var orch = new SimulationOrchestrator(51006UL, 60, initial, engines, enforceWallClockWatchdog: false);
        var rBase = await orch.StepTickAsync();
        double baseOpex1Crew = rBase.WorldState.PlantBessGrid.TickOpexUsd;
        double cashBeforeHire = rBase.WorldState.PlantBessGrid.CashBalanceUsd;

        // Hire Plant Field Crew Bravo
        orch.EnqueueCommand(new CommandEnvelope(
            "hire-bravo", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, null,
            CommandType.HIRE_PLANT_CREW, new Dictionary<string, string>()));
        var rHire = await orch.StepTickAsync();
        Assert.Contains(rHire.EmittedEvents, e => e.EventType == "PLANT_CREW_HIRED" && e.AlarmCode == "CREW-101");
        Assert.Equal(2, rHire.WorldState.WorkEmergency.CrewRoster!.Count(c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE));

        // Settlement tick deducts $35,000 onboarding cost
        var rSettle = await orch.StepTickAsync();
        Assert.True(rSettle.WorldState.PlantBessGrid.CashBalanceUsd < cashBeforeHire - 30_000.0);

        // Next clean tick reflects +$145/hr recurring shift payroll OpEx
        var rPayroll = await orch.StepTickAsync();
        Assert.True(rPayroll.WorldState.PlantBessGrid.TickOpexUsd >= baseOpex1Crew + 140.0);

        // Dispatch TWO concurrent plant crew jobs simultaneously — BOTH run IN_PROGRESS concurrently (zero queuing)!
        orch.EnqueueCommand(new CommandEnvelope("wo-a", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001", CommandType.CREATE_WORK_ORDER, new Dictionary<string, string> { ["targetSubsystem"] = nameof(WorkOrderSubsystem.DRIVETRAIN_GEARBOX), ["workType"] = nameof(WorkOrderType.PREVENTIVE) }));
        orch.EnqueueCommand(new CommandEnvelope("wo-b", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-002", CommandType.CREATE_WORK_ORDER, new Dictionary<string, string> { ["targetSubsystem"] = nameof(WorkOrderSubsystem.DRIVETRAIN_GEARBOX), ["workType"] = nameof(WorkOrderType.PREVENTIVE) }));
        await orch.StepTickAsync();
        await orch.StepTickAsync();
        Assert.Equal(2, orch.CurrentState.WorkEmergency.WorkOrders!.Count(o => o.Status == WorkOrderStatus.IN_PROGRESS));

        // Let both finish hands-on work, demobilization, and return transit to bay, then dismiss idle Bravo cleanly
        for (int i = 0; i < 60; i++)
        {
            await orch.StepTickAsync();
            if (orch.CurrentState.WorkEmergency.WorkOrders!.All(o => o.Status == WorkOrderStatus.COMPLETED))
            {
                break;
            }
        }
        orch.EnqueueCommand(new CommandEnvelope("dism-1", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, null, CommandType.DISMISS_PLANT_CREW, new Dictionary<string, string>()));
        var rDism1 = await orch.StepTickAsync();
        Assert.Contains(rDism1.EmittedEvents, e => e.EventType == "PLANT_CREW_DISMISSED");
        Assert.Equal(1, rDism1.WorldState.WorkEmergency.CrewRoster!.Count(c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE));

        orch.EnqueueCommand(new CommandEnvelope("dism-last", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, null, CommandType.DISMISS_PLANT_CREW, new Dictionary<string, string>()));
        var rDismLast = await orch.StepTickAsync();
        Assert.Contains(rDismLast.EmittedEvents, e => e.EventType == "PLANT_CREW_DISMISS_REJECTED");
        Assert.Equal(1, rDismLast.WorldState.WorkEmergency.CrewRoster!.Count(c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE));
    }

    [Fact]
    public async Task FinancialLedger_TracksDailyRevenueOpexPenaltiesLostMwh_AndBoundsTo60Days()
    {
        var store = new FinancialLedgerStore();
        var dummyPlant = TestWorldFactory.Create(precipitationMmph: 0.0).PlantBessGrid;
        store.InitializeBaseline(dummyPlant);

        // Record 70 distinct days -> strictly bounded to MaxDaysRetained (60) newest-first!
        for (int day = 1; day <= 70; day++)
        {
            var p = dummyPlant with
            {
                PoiExportMw = 10.0,
                TickRevenueUsd = 500.0,
                TickOpexUsd = 100.0,
                LostMwhByCurtailment = day * 0.5
            };
            store.RecordTick(day, 60, p, Array.Empty<EventEnvelope>());
        }

        var ledger = store.GetLedger();
        Assert.Equal(FinancialLedgerStore.MaxDaysRetained, ledger.Count);
        Assert.Equal(70, ledger[0].DayNumber);
        Assert.Equal(11, ledger[^1].DayNumber);
        Assert.Equal(400.0, ledger[0].NetProfitUsd);
        Assert.Equal(0.5, ledger[0].LostMwhCurtailment);

        // Live SimulationSessionHost populates daily ledger and persists it in BuildSaveDocument()
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new PlantBessGridEngine(),
            new WorkFleetEmergencyEngine()
        ];

        await using var orch = new SimulationOrchestrator(51007UL, 60, initial, engines, enforceWallClockWatchdog: false);
        await using var host = new SimulationSessionHost("Ledger Test", orch);
        await host.StepOnceAsync();
        await host.StepOnceAsync();

        var liveLedger = host.GetDailyFinancialLedger();
        Assert.NotEmpty(liveLedger);
        Assert.True(liveLedger[0].RevenueUsd > 0.0);
        var saveDoc = host.BuildSaveDocument("slot-1");
        Assert.NotNull(saveDoc.SessionBuffers?.DailyFinancials);
        Assert.NotEmpty(saveDoc.SessionBuffers!.DailyFinancials!);
    }
}
