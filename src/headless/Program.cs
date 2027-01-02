using System.Diagnostics;
using System.Text;
using WindPark.Adapters.Demo;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Diagnostics;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Headless.Playtester;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using WindPark.Persistence;

namespace WindPark.Headless;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.Any(a => string.Equals(a, "--generate-demo-saves", StringComparison.OrdinalIgnoreCase)))
        {
            return await RunDemoSaveGenerationAsync(args).ConfigureAwait(false);
        }

        if (args.Any(a => string.Equals(a, "--stress-test", StringComparison.OrdinalIgnoreCase)
                       || string.Equals(a, "-stress-test", StringComparison.OrdinalIgnoreCase)))
        {
            return await RunHeadlessStressTestAsync(args).ConfigureAwait(false);
        }

        if (args.Any(a => string.Equals(a, "--playtest", StringComparison.OrdinalIgnoreCase)))
        {
            return await RunPlaytestProceduresAsync(args).ConfigureAwait(false);
        }

        if (args.Any(a => string.Equals(a, "--playtest-nevada", StringComparison.OrdinalIgnoreCase)))
        {
            return await RunNevadaBuildoutPlaytestAsync(args).ConfigureAwait(false);
        }

        int ticksToRun = args.Length > 0 && int.TryParse(args[0], out int parsedTicks) ? parsedTicks : 12;
        string dataDir = MapPresetLoader.LocateDataDirectory();
        string mapId = args.Length > 2 && !string.IsNullOrWhiteSpace(args[2]) ? args[2] : MapPresetLoader.DefaultMapId;
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        ulong seed = args.Length > 1 && ulong.TryParse(args[1], out ulong parsedSeed) ? parsedSeed : bundle.Map.DefaultSeed;

        var initialWorld = MapPresetLoader.CreateInitialWorld(bundle);

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: true),
            new ChaosEngine(
                events: bundle.Events.Values,
                wrenches: bundle.Wrenches.Values,
                map: bundle.Map),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(
                economyProfile: bundle.Map.EconomyProfile,
                marketProfile: bundle.Map.SafeMarketProfile,
                mapMaxPads: bundle.Map.MaxPads,
                turbineModels: bundle.TurbineModels,
                siteAccessMode: Enum.TryParse<SiteAccessMode>(bundle.Map.SiteAccessMode, true, out var accMode) ? accMode : SiteAccessMode.ONSHORE)
        ];

        await using var orchestrator = new SimulationOrchestrator(
            masterSeed: seed,
            simulatedMinutesPerTick: bundle.Map.SimulatedMinutesPerTick,
            initialState: initialWorld,
            engines: engines,
            enforceWallClockWatchdog: true);

        Console.WriteLine($"WindPark Headless Runner — Map={bundle.Map.MapId} ({bundle.Map.UsState}), Seed={seed}, Ticks={ticksToRun}");
        for (int i = 0; i < ticksToRun; i++)
        {
            var report = await orchestrator.StepTickAsync();
            var snapshot = ScadaSnapshotProjector.Project(report.WorldState, report.EmittedEvents, report.SupervisionRecords);

            Console.WriteLine(
                $"Tick {snapshot.Tick,3} | Wind={snapshot.WeatherSite.FreeStreamWindSpeedMps,5:F2} m/s | " +
                $"Rain={snapshot.WeatherSite.PrecipitationMmph,4:F1} | POI={snapshot.PlantKpis.TotalOutputMw,6:F2} MW | " +
                $"Cash=${snapshot.PlantBessGrid.CashBalanceUsd,10:N2} | Alarms={snapshot.PlantKpis.ActiveAlarmCount} | " +
                $"ModulesOK={snapshot.SystemHealth.Count(s => s.HealthState == SupervisionHealthState.ONLINE)}/{snapshot.SystemHealth.Count}");
        }

        return 0;
    }

    private static async Task<int> RunDemoSaveGenerationAsync(string[] args)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        string repoRoot = Directory.GetParent(dataDir)?.FullName ?? Environment.CurrentDirectory;
        string scenariosPath = GetOptionValue(args, "--scenarios")
            ?? Path.Combine(repoRoot, "tools", "demo-screenshots", "scenarios");
        string outputDir = GetOptionValue(args, "--out")
            ?? Path.Combine(repoRoot, "dist", "demo-saves");
        string? onlyScenario = GetOptionValue(args, "--only");

        Console.WriteLine($"WindPark Demo-Save Generator — Scenarios='{scenariosPath}', Output='{outputDir}'");
        var summaries = await DemoSaveGenerator.GenerateAllAsync(scenariosPath, dataDir, outputDir, onlyScenario)
            .ConfigureAwait(false);

        if (summaries.Count == 0)
        {
            Console.Error.WriteLine($"No demo scenarios matched (filter='{onlyScenario ?? "*"}').");
            return 2;
        }

        foreach (var s in summaries)
        {
            Console.WriteLine(
                $"  [OK] {s.ScenarioId,-30} | Map={s.MapId,-26} | T+{s.FinalTick,4} | " +
                $"Turbines={s.TurbineCount,2} | POI={s.PoiExportMw,6:F1} MW | Alarms={s.ActiveAlarmCount,2} | WO={s.WorkOrderCount,2}");
        }

        Console.WriteLine($"Generated {summaries.Count} deterministic demo save(s) in '{outputDir}'.");
        return 0;
    }

    private static async Task<int> RunHeadlessStressTestAsync(string[] args)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        string repoRoot = Directory.GetParent(dataDir)?.FullName ?? Environment.CurrentDirectory;
        int ticksToRun = int.TryParse(GetOptionValue(args, "--ticks"), out int parsedTicks)
            ? Math.Clamp(parsedTicks, 10, 100_000)
            : 1440;
        ulong seed = ulong.TryParse(GetOptionValue(args, "--seed"), out ulong parsedSeed)
            ? parsedSeed
            : StressTestScenarioBuilder.DefaultStressSeed;
        string outputDir = GetOptionValue(args, "--out")
            ?? Path.Combine(repoRoot, "dist", "stress-reports");
        string stressProfile = string.Equals(GetOptionValue(args, "--stress-profile"), "steady", StringComparison.OrdinalIgnoreCase)
            ? "steady"
            : "phased";
        bool isPhased = string.Equals(stressProfile, "phased", StringComparison.OrdinalIgnoreCase);

        var (bundle, world) = StressTestScenarioBuilder.BuildPeakScaleWorld(dataDir);

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: true),
            new ChaosEngine(
                events: bundle.Events.Values,
                wrenches: bundle.Wrenches.Values,
                map: bundle.Map,
                bypassHoldPeriods: true),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(
                economyProfile: bundle.Map.EconomyProfile,
                marketProfile: bundle.Map.SafeMarketProfile,
                mapMaxPads: bundle.Map.MaxPads,
                turbineModels: bundle.TurbineModels,
                siteAccessMode: Enum.TryParse<SiteAccessMode>(bundle.Map.SiteAccessMode, true, out var accMode) ? accMode : SiteAccessMode.ONSHORE)
        ];

        await using var orchestrator = new SimulationOrchestrator(
            masterSeed: seed,
            simulatedMinutesPerTick: bundle.Map.SimulatedMinutesPerTick,
            initialState: world,
            engines: engines,
            enforceWallClockWatchdog: false,
            enableTickProfiling: true);

        StressTestScenarioBuilder.EnqueuePeakLoadStressors(orchestrator, baseTick: 0);

        var profiler = new StressTestProfiler("HEADLESS", bundle.Map.MapId, seed);
        int cachedSensorCount = 0;
        var executedPhases = new HashSet<int>();
        var executedSubWaves = new HashSet<int>();
        int serializationRuns = 0;
        double maxSerializationMs = 0.0;
        WindPark.Contracts.Runtime.ScadaSnapshot? latestSnapshot = null;

        Console.WriteLine($"WindPark At-Scale Stress Test — Map={bundle.Map.MapId}, Profile={stressProfile}, Turbines={world.TurbineFleet.Turbines.Count}, Seed={seed}, Ticks={ticksToRun}");
        for (int i = 0; i < ticksToRun; i++)
        {
            if (isPhased && latestSnapshot is not null)
            {
                double progress = i / (double)Math.Max(1, ticksToRun);
                foreach (var phase in StressTestPhasePlan.Phases)
                {
                    if (!executedPhases.Contains(phase.PhaseIndex) && progress >= phase.StartFraction)
                    {
                        executedPhases.Add(phase.PhaseIndex);
                        var phaseCmds = StressTestPhasePlan.BuildPhaseCommands(phase.PhaseIndex, latestSnapshot, seed);
                        foreach (var cmd in phaseCmds)
                        {
                            orchestrator.EnqueueCommand(cmd);
                        }
                        profiler.RecordPhaseMarker(phase.PhaseIndex, phase.PhaseId, phase.PhaseName, latestSnapshot.Tick, phase.Summary);

                        if (phase.PhaseIndex == StressTestPhasePlan.Phase4SerializationHistory)
                        {
                            for (int sRun = 0; sRun < 3; sRun++)
                            {
                                var sw = Stopwatch.StartNew();
                                var doc = new SaveGameDocument(
                                    SchemaVersion: SaveGameMigrator.CurrentSchemaVersion,
                                    SaveId: "stress-headless-inmemory",
                                    MapId: bundle.Map.MapId,
                                    SavedAtIso: DateTimeOffset.UtcNow.ToString("O"),
                                    MasterSeed: seed,
                                    CurrentTick: orchestrator.CurrentState.Tick,
                                    State: orchestrator.CurrentState,
                                    HistorianSummary: new SaveHistorianSummary(120, 0),
                                    MapTitle: bundle.Map.DisplayName,
                                    SimulatedMinutesPerTick: bundle.Map.SimulatedMinutesPerTick);
                                _ = SaveGameSerializer.MeasureSerializedUtf8Bytes(doc);
                                sw.Stop();
                                serializationRuns++;
                                maxSerializationMs = Math.Max(maxSerializationMs, sw.Elapsed.TotalMilliseconds);
                            }
                        }
                    }
                }

                // Follow-up sub-waves: PLC reboot recovery after Phase 2, gale/BESS flip mid Phase 3.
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

            var report = await orchestrator.StepTickAsync().ConfigureAwait(false);

            long projStart = Stopwatch.GetTimestamp();
            var snapshot = ScadaSnapshotProjector.Project(report.WorldState, report.EmittedEvents, report.SupervisionRecords);
            latestSnapshot = snapshot;
            if (i == 0 || (i + 1) % 60 == 0)
            {
                cachedSensorCount = ScadaSensorStatusBuilder.BuildAllSensors(snapshot).Count;
            }
            double projMs = Stopwatch.GetElapsedTime(projStart).TotalMilliseconds;

            profiler.RecordSample(
                tick: report.Tick,
                totalTickMs: report.TotalTickMs,
                engineTimingsMs: report.EngineTimingsMs,
                projectionMs: projMs,
                turbineCount: snapshot.TurbineFleet.Turbines.Count,
                sensorCount: cachedSensorCount,
                controllerCount: snapshot.SystemHealth.Count,
                activeAlarmCount: snapshot.SafeActiveAlerts.Count,
                workOrderCount: snapshot.WorkEmergency.ActiveWorkOrderCount,
                wrenchHistoryCount: report.WorldState.ChaosInternal.WrenchHistory?.Count ?? 0);
        }

        profiler.RecordStressMetadata(
            stressProfile: stressProfile,
            watchedSensorCount: 0,
            userAlarmRuleCount: 0,
            uiChurnActionsExecuted: 0,
            serializationStressRuns: serializationRuns,
            maxSerializationMs: maxSerializationMs,
            finalOpenChildWindowCount: 0);

        var (jsonPath, csvPath) = profiler.ExportReports(outputDir, "stress-headless");
        var summaryReport = profiler.BuildReport();
        Console.WriteLine(StressTestProfiler.FormatConsoleSummary(summaryReport));
        Console.WriteLine($"Exported JSON: {jsonPath}");
        Console.WriteLine($"Exported CSV : {csvPath}");
        return summaryReport.AllRingBuffersBounded ? 0 : 2;
    }

    private static async Task<int> RunPlaytestProceduresAsync(string[] args)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        string repoRoot = Directory.GetParent(dataDir)?.FullName ?? Environment.CurrentDirectory;
        string manifestPath = GetOptionValue(args, "--manifest")
            ?? PlaytestManifestLoader.LocateDefaultManifestPath(repoRoot);
        string? filter = GetOptionValue(args, "--filter")
            ?? args.SkipWhile(a => !string.Equals(a, "--playtest", StringComparison.OrdinalIgnoreCase))
                   .Skip(1)
                   .FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));

        var manifest = PlaytestManifestLoader.Load(manifestPath);
        var selected = string.IsNullOrWhiteSpace(filter)
            ? manifest.Procedures
            : manifest.Procedures
                .Where(p => p.ProcedureId.Contains(filter, StringComparison.OrdinalIgnoreCase)
                         || p.SpecId.Contains(filter, StringComparison.OrdinalIgnoreCase))
                .ToList();

        if (selected.Count == 0)
        {
            Console.Error.WriteLine($"No playtest procedures matched filter '{filter ?? "*"}' in '{manifestPath}'.");
            return 2;
        }

        var results = new List<PlaytestProcedureResult>(selected.Count);
        foreach (var proc in selected)
        {
            results.Add(await PlaytestProcedureRunner.RunAsync(proc, dataDir, repoRoot).ConfigureAwait(false));
        }

        Console.WriteLine(PlaytestProcedureRunner.FormatSummaryReport(results));
        return results.All(r => r.Passed) ? 0 : 1;
    }

    private static async Task<int> RunNevadaBuildoutPlaytestAsync(string[] args)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        bool enableChaos = args.Any(a => string.Equals(a, "--chaos", StringComparison.OrdinalIgnoreCase));
        bool bypassHolds = args.Any(a => string.Equals(a, "--bypass-holds", StringComparison.OrdinalIgnoreCase));
        bool skipSaveReload = args.Any(a => string.Equals(a, "--no-save-reload", StringComparison.OrdinalIgnoreCase));
        ulong seed = ulong.TryParse(GetOptionValue(args, "--seed"), out ulong parsedSeed) ? parsedSeed : 58411UL;
        int turbines = int.TryParse(GetOptionValue(args, "--turbines"), out int parsedTurbines) ? Math.Clamp(parsedTurbines, 1, 10) : 4;
        int maxTicks = int.TryParse(GetOptionValue(args, "--max-ticks"), out int parsedMax) ? Math.Clamp(parsedMax, 1000, 100_000) : 25000;

        var options = new NevadaBuildoutOptions(
            Seed: seed,
            TargetTurbineCount: turbines,
            EnableLiveChaos: enableChaos,
            BypassChaosHoldPeriods: bypassHolds,
            IncludeMidBuildoutSaveReload: !skipSaveReload,
            MaxTotalTicks: maxTicks);

        var result = await NevadaBuildoutPlaytestRunner.RunAsync(options, dataDir).ConfigureAwait(false);
        Console.WriteLine(NevadaBuildoutPlaytestRunner.FormatAuditReport(result));
        return result.CompletedAllPhases && result.ChaosFirewallIntact && result.NoNaNOrInfinity && result.SaveReloadRoundTripPassed ? 0 : 1;
    }

    private static string? GetOptionValue(string[] args, string flagName)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], flagName, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }

        return null;
    }
}
