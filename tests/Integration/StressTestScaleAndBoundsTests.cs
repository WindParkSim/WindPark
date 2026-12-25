using System.Diagnostics;
using System.Text;
using System.Text.Json;
using WindPark.Adapters.Demo;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Diagnostics;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using WindPark.Persistence;
using Xunit;

namespace WindPark.Tests.Integration;

/// <summary>
/// At-scale regression &amp; performance telemetry tests for BL-057:
/// - 48-turbine Nebraska peak-scale world generation (8 feeders, Tier-4 substation, 16 crews, $1T cash),
/// - 100% 4-tier OT/SCADA controller-to-sensor parity at max scale (~2,000+ single-value sensors),
/// - Concurrent non-LOTO stressors &amp; Chaos hold bypass without stalling generation,
/// - Bounded ring buffers &amp; strict Chaos Visibility Firewall across sustained ticks,
/// - StressTestProfiler JSON/CSV export, host hardware fingerprint, and LaunchOptions --stress-test parsing.
/// </summary>
public sealed class StressTestScaleAndBoundsTests
{
    [Fact]
    public void LaunchOptions_ParsesHiddenStressTestFlags_WithSafeClamping()
    {
        var opts = LaunchOptions.Parse(["--stress-test", "--ticks", "2880", "--seed", "99123", "--speed", "100", "--out", "dist/stress-reports"]);
        Assert.True(opts.StressTestMode);
        Assert.Equal(2880, opts.StressTestTicks);
        Assert.Equal(99123UL, opts.StressTestSeed);
        Assert.Equal(100, opts.StressTestSpeed);
        Assert.Equal("dist/stress-reports", opts.ScreenshotOutputDir);
    }

    [Fact]
    public async Task PeakScaleNebraskaStressWorld_MaintainsFourTierOtParity_BoundedBuffers_Firewall_AndExportsProfilerReports()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var (bundle, world) = StressTestScenarioBuilder.BuildPeakScaleWorld(dataDir);

        Assert.Equal("nebraska-great-plains", bundle.Map.MapId);
        Assert.Equal(48, world.TurbineFleet.Turbines.Count);
        Assert.Equal(8, world.TurbineFleet.Turbines.Select(t => t.FeederId).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(16, world.WorkEmergency.CrewRoster!.Count(c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE));
        Assert.Equal(StressTestScenarioBuilder.StressBudgetUsd, world.PlantBessGrid.CashBalanceUsd);

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: true),
            new ChaosEngine(
                events: bundle.Events.Values,
                wrenches: bundle.Wrenches.Values,
                map: bundle.Map,
                bypassHoldPeriods: true),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(
                economyProfile: bundle.Map.EconomyProfile,
                marketProfile: bundle.Map.SafeMarketProfile,
                mapMaxPads: bundle.Map.MaxPads)
        ];

        await using var orchestrator = new SimulationOrchestrator(
            masterSeed: StressTestScenarioBuilder.DefaultStressSeed,
            simulatedMinutesPerTick: 1,
            initialState: world,
            engines: engines,
            enforceWallClockWatchdog: false,
            enableTickProfiling: true);

        StressTestScenarioBuilder.EnqueuePeakLoadStressors(orchestrator, baseTick: 0);

        var profiler = new StressTestProfiler("TEST_SOAK", bundle.Map.MapId, StressTestScenarioBuilder.DefaultStressSeed);
        TickExecutionReport? lastReport = null;
        WindPark.Contracts.Runtime.ScadaSnapshot? lastSnapshot = null;

        for (int i = 0; i < 60; i++)
        {
            lastReport = await orchestrator.StepTickAsync();
            Assert.NotNull(lastReport.EngineTimingsMs);
            Assert.Equal(5, lastReport.EngineTimingsMs!.Count);

            long projStart = Stopwatch.GetTimestamp();
            lastSnapshot = ScadaSnapshotProjector.Project(lastReport.WorldState, lastReport.EmittedEvents, lastReport.SupervisionRecords);
            double projMs = Stopwatch.GetElapsedTime(projStart).TotalMilliseconds;

            int sensorCount = i == 0 || i == 59
                ? ScadaSensorStatusBuilder.BuildAllSensors(lastSnapshot).Count
                : profiler.Samples[^1].SensorCount;

            profiler.RecordSample(
                tick: lastReport.Tick,
                totalTickMs: lastReport.TotalTickMs,
                engineTimingsMs: lastReport.EngineTimingsMs,
                projectionMs: projMs,
                turbineCount: lastSnapshot.TurbineFleet.Turbines.Count,
                sensorCount: sensorCount,
                controllerCount: lastSnapshot.SystemHealth.Count,
                activeAlarmCount: lastSnapshot.ActiveAlarms.Count,
                workOrderCount: lastSnapshot.WorkEmergency.ActiveWorkOrderCount,
                wrenchHistoryCount: lastReport.WorldState.ChaosInternal.WrenchHistory?.Count ?? 0);
        }

        Assert.NotNull(lastSnapshot);
        Assert.NotNull(lastReport);

        // 1. Verify 100% 4-tier OT/SCADA controller-to-sensor parity at 48-turbine max scale!
        var allSensors = ScadaSensorStatusBuilder.BuildAllSensors(lastSnapshot!);
        var supervisedModules = lastSnapshot!.SystemHealth
            .Select(s => s.ModuleId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.True(allSensors.Count >= 1800, $"Expected >= 1,800 physical single-value sensors at 48-turbine scale, got {allSensors.Count}.");
        Assert.True(supervisedModules.Count >= 350, $"Expected >= 350 supervised OT controller records at 48-turbine scale, got {supervisedModules.Count}.");
        foreach (var sensor in allSensors)
        {
            Assert.False(string.IsNullOrWhiteSpace(sensor.ControllerModuleId), $"Orphan sensor without Tier-3 controller: {sensor.SensorId}");
            var ctrlDef = ControllerModuleCatalog.ResolveByModuleId(sensor.ControllerModuleId);
            Assert.NotNull(ctrlDef);
            Assert.True(
                supervisedModules.Contains(ctrlDef!.ControllerModuleId) || supervisedModules.Contains(ctrlDef.SupervisionModuleId),
                $"Controller '{ctrlDef.ControllerModuleId}' (supervision '{ctrlDef.SupervisionModuleId}') missing from ScadaSnapshot.SystemHealth.");
        }

        // 2. Fleet continues generating power (non-LOTO stressors do not stall generation) and ring buffers stay bounded!
        Assert.True(lastSnapshot.PlantKpis.TotalOutputMw > 10.0, $"Expected active 48-turbine generation, got {lastSnapshot.PlantKpis.TotalOutputMw:F2} MW.");
        Assert.True(lastSnapshot.WorkEmergency.ActiveWorkOrderCount >= 1, "Expected active concurrent non-LOTO work orders / responder dispatch.");

        // 3. Strict Chaos Visibility Firewall check at full scale!
        string snapJson = JsonSerializer.Serialize(lastSnapshot);
        Assert.DoesNotContain("ChaosInternal", snapJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("WrenchHistory", snapJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DayOneTrigger", snapJson, StringComparison.OrdinalIgnoreCase);

        // 4. Verify profiler report export (JSON + CSV) and hardware fingerprint!
        string tempOut = Path.Combine(Path.GetTempPath(), $"windpark-stress-test-{Guid.NewGuid():N}");
        try
        {
            var (jsonPath, csvPath) = profiler.ExportReports(tempOut, "stress-verify");
            Assert.True(File.Exists(jsonPath));
            Assert.True(File.Exists(csvPath));

            var summary = profiler.BuildReport();
            Assert.Equal(60, summary.TotalTicksProfiled);
            Assert.Equal(48, summary.MaxTurbineCount);
            Assert.True(summary.AllRingBuffersBounded);
            Assert.True(summary.HostHardware.LogicalProcessorCount >= 1);
            Assert.True(summary.HostHardware.TotalAvailableMemoryMb > 0);
            Assert.Equal(5, summary.PerEngineLatencyMs.Count);

            string formatted = StressTestProfiler.FormatConsoleSummary(summary);
            Assert.Contains("WindPark Stress-Test Benchmark", formatted);
            Assert.Contains("nebraska-great-plains", formatted);
        }
        finally
        {
            if (Directory.Exists(tempOut)) Directory.Delete(tempOut, recursive: true);
        }
    }

    [Fact]
    public async Task SeedCustomAlertsAndWatchlist_Seeds25RulesAndWatches_WithZeroSaveWrites()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var (bundle, world) = StressTestScenarioBuilder.BuildPeakScaleWorld(dataDir);
        var orch = new SimulationOrchestrator(
            StressTestScenarioBuilder.DefaultStressSeed,
            1,
            world,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new ChaosEngine(events: [], wrenches: [], map: bundle.Map, bypassHoldPeriods: true),
                new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
                new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile, mapMaxPads: bundle.Map.MaxPads)
            ],
            enforceWallClockWatchdog: false);

        await using var session = new SimulationSessionHost(
            mapTitle: bundle.Map.DisplayName,
            orchestrator: orch,
            mapId: bundle.Map.MapId,
            saveRepository: null,
            activeSaveSlotId: null,
            autosaveIntervalTicks: 0,
            readOnlyDemoMode: true);

        int seeded = StressTestScenarioBuilder.SeedCustomAlertsAndWatchlist(session);
        Assert.Equal(25, seeded);
        Assert.Equal(25, session.GetUserAlarmRules().Count);
        Assert.Equal(25, session.GetWatchedSensorIds().Count);
        Assert.False(session.SaveNow("slot-1"));
    }

    [Fact]
    public async Task SeedUltraHardAlertsAndWatchlist_WatchesAllSensors_AndSeeds72CalibratedRules_ZeroSaveWrites()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var (bundle, world) = StressTestScenarioBuilder.BuildPeakScaleWorld(dataDir);
        var orch = new SimulationOrchestrator(
            StressTestScenarioBuilder.DefaultStressSeed,
            1,
            world,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new ChaosEngine(events: [], wrenches: [], map: bundle.Map, bypassHoldPeriods: true),
                new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
                new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile, mapMaxPads: bundle.Map.MaxPads)
            ],
            enforceWallClockWatchdog: false);

        await using var session = new SimulationSessionHost(
            mapTitle: bundle.Map.DisplayName,
            orchestrator: orch,
            mapId: bundle.Map.MapId,
            saveRepository: null,
            activeSaveSlotId: null,
            autosaveIntervalTicks: 0,
            readOnlyDemoMode: true);

        int totalSensors = ScadaSensorStatusBuilder.BuildAllSensors(session.CurrentSnapshot).Count;
        var (watchedCount, ruleCount) = StressTestScenarioBuilder.SeedUltraHardAlertsAndWatchlist(session, StressTestScenarioBuilder.DefaultStressSeed);

        Assert.True(totalSensors >= 2000, $"Expected >= 2,000 sensors, got {totalSensors}.");
        Assert.Equal(totalSensors, watchedCount);
        Assert.Equal(totalSensors, session.GetWatchedSensorIds().Count);
        Assert.Equal(72, ruleCount);
        Assert.Equal(72, session.GetUserAlarmRules().Count);

        var (bytes, elapsedMs) = session.RunInMemorySerializationStressPass();
        Assert.True(bytes > 1024);
        Assert.True(elapsedMs >= 0.0);
        Assert.Equal(totalSensors, session.SampleAllSensorHistoryNow());
        Assert.False(session.SaveNow("slot-1"));
    }

    [Fact]
    public async Task PhasedStressPlan_ExecutesAllSixPhases_CommsLossReboot_Serialization_AndPlantEmergency()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var (bundle, world) = StressTestScenarioBuilder.BuildPeakScaleWorld(dataDir);
        ulong seed = StressTestScenarioBuilder.DefaultStressSeed;

        await using var orchestrator = new SimulationOrchestrator(
            masterSeed: seed,
            simulatedMinutesPerTick: 1,
            initialState: world,
            engines:
            [
                new WeatherSiteEngine(enableDynamicRainFronts: true),
                new ChaosEngine(events: bundle.Events.Values, wrenches: bundle.Wrenches.Values, map: bundle.Map, bypassHoldPeriods: true),
                new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
                new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile, mapMaxPads: bundle.Map.MaxPads)
            ],
            enforceWallClockWatchdog: false,
            enableTickProfiling: true);

        var profiler = new StressTestProfiler("HEADLESS_PHASED_TEST", bundle.Map.MapId, seed);
        var allEvents = new List<EventEnvelope>();
        var executedPhases = new HashSet<int>();
        var executedSubWaves = new HashSet<int>();
        bool sawCommsLoss = false;
        bool sawRebooted = false;
        bool sawPlantEmergency = false;
        int serializationRuns = 0;
        double maxSerializationMs = 0.0;
        int peakActiveWorkOrders = 0;
        const int totalTicks = 48;
        WindPark.Contracts.Runtime.ScadaSnapshot? latestSnapshot = null;

        for (int i = 0; i < totalTicks; i++)
        {
            if (latestSnapshot is not null)
            {
                double progress = i / (double)totalTicks;
                foreach (var phase in StressTestPhasePlan.Phases)
                {
                    if (!executedPhases.Contains(phase.PhaseIndex) && progress >= phase.StartFraction)
                    {
                        executedPhases.Add(phase.PhaseIndex);
                        foreach (var cmd in StressTestPhasePlan.BuildPhaseCommands(phase.PhaseIndex, latestSnapshot, seed))
                        {
                            orchestrator.EnqueueCommand(cmd);
                        }
                        profiler.RecordPhaseMarker(phase.PhaseIndex, phase.PhaseId, phase.PhaseName, latestSnapshot.Tick, phase.Summary);

                        if (phase.PhaseIndex == StressTestPhasePlan.Phase4SerializationHistory)
                        {
                            var sw = Stopwatch.StartNew();
                            var doc = new SaveGameDocument(
                                SchemaVersion: SaveGameMigrator.CurrentSchemaVersion,
                                SaveId: "stress-test-inmemory",
                                MapId: bundle.Map.MapId,
                                SavedAtIso: DateTimeOffset.UtcNow.ToString("O"),
                                MasterSeed: seed,
                                CurrentTick: orchestrator.CurrentState.Tick,
                                State: orchestrator.CurrentState,
                                HistorianSummary: new SaveHistorianSummary(120, 0),
                                MapTitle: bundle.Map.DisplayName,
                                SimulatedMinutesPerTick: bundle.Map.SimulatedMinutesPerTick);
                            int serializedBytes = Encoding.UTF8.GetByteCount(SaveGameSerializer.Serialize(doc));
                            sw.Stop();
                            Assert.True(serializedBytes > 10_000);
                            serializationRuns++;
                            maxSerializationMs = Math.Max(maxSerializationMs, sw.Elapsed.TotalMilliseconds);
                        }
                    }
                }

                if (executedPhases.Contains(StressTestPhasePlan.Phase2OtCommsLoss)
                    && !executedSubWaves.Contains(StressTestPhasePlan.Phase2OtCommsLoss)
                    && progress >= 0.22)
                {
                    executedSubWaves.Add(StressTestPhasePlan.Phase2OtCommsLoss);
                    foreach (var cmd in StressTestPhasePlan.BuildPhaseSubWaveCommands(StressTestPhasePlan.Phase2OtCommsLoss, latestSnapshot))
                    {
                        orchestrator.EnqueueCommand(cmd);
                    }
                }

                if (executedPhases.Contains(StressTestPhasePlan.Phase3MultiSystemSaturation)
                    && !executedSubWaves.Contains(StressTestPhasePlan.Phase3MultiSystemSaturation)
                    && progress >= 0.44)
                {
                    executedSubWaves.Add(StressTestPhasePlan.Phase3MultiSystemSaturation);
                    foreach (var cmd in StressTestPhasePlan.BuildPhaseSubWaveCommands(StressTestPhasePlan.Phase3MultiSystemSaturation, latestSnapshot))
                    {
                        orchestrator.EnqueueCommand(cmd);
                    }
                }
            }

            var report = await orchestrator.StepTickAsync();
            allEvents.AddRange(report.EmittedEvents);
            sawCommsLoss |= report.SupervisionRecords.Any(r => r.HealthState == SupervisionHealthState.COMMS_LOSS)
                || report.EmittedEvents.Any(e => e.AlarmCode == "SYS-902");
            sawRebooted |= report.EmittedEvents.Any(e => e.AlarmCode == "PLC-101");
            sawPlantEmergency |= report.EmittedEvents.Any(e => e.AlarmCode == "EMERG-400");

            latestSnapshot = ScadaSnapshotProjector.Project(report.WorldState, report.EmittedEvents, report.SupervisionRecords);
            peakActiveWorkOrders = Math.Max(peakActiveWorkOrders, latestSnapshot.WorkEmergency.ActiveWorkOrderCount);
            profiler.RecordSample(
                tick: report.Tick,
                totalTickMs: report.TotalTickMs,
                engineTimingsMs: report.EngineTimingsMs,
                projectionMs: 0.0,
                turbineCount: latestSnapshot.TurbineFleet.Turbines.Count,
                sensorCount: 0,
                controllerCount: latestSnapshot.SystemHealth.Count,
                activeAlarmCount: latestSnapshot.ActiveAlarms.Count,
                workOrderCount: latestSnapshot.WorkEmergency.ActiveWorkOrderCount,
                wrenchHistoryCount: report.WorldState.ChaosInternal.WrenchHistory?.Count ?? 0);
        }

        Assert.Equal(6, executedPhases.Count);
        Assert.True(sawCommsLoss, "Expected Phase 2 PLC_COMMS_LOSS (SYS-902 / COMMS_LOSS).");
        Assert.True(sawRebooted, "Expected Phase 2 REBOOT_TURBINE_CONTROLLER recovery (PLC-101).");
        Assert.True(sawPlantEmergency, "Expected Phase 6 PLANT_EMERGENCY_STOP (EMERG-400).");
        Assert.True(serializationRuns >= 1);
        Assert.True(peakActiveWorkOrders >= 12, $"Expected peak >= 12 active work orders before Phase 6 evacuation, got {peakActiveWorkOrders}.");

        // Chaos Visibility Firewall invariant check.
        string snapJson = JsonSerializer.Serialize(latestSnapshot);
        Assert.DoesNotContain("ChaosInternal", snapJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("WrenchHistory", snapJson, StringComparison.OrdinalIgnoreCase);

        profiler.RecordStressMetadata("phased", 0, 0, 0, serializationRuns, maxSerializationMs, 0);
        var built = profiler.BuildReport();
        Assert.Equal("phased", built.StressProfile);
        Assert.True(built.AllRingBuffersBounded);
        Assert.NotNull(built.PhaseMarkers);
        Assert.Equal(6, built.PhaseMarkers!.Count);
        Assert.Contains("Profile=phased", StressTestProfiler.FormatConsoleSummary(built));
    }
}
