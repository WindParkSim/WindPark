using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;

namespace WindPark.Headless;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.Any(a => string.Equals(a, "--generate-demo-saves", StringComparison.OrdinalIgnoreCase)))
        {
            return await RunDemoSaveGenerationAsync(args).ConfigureAwait(false);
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
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile, mapMaxPads: bundle.Map.MaxPads)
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
