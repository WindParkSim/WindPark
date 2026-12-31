using WindPark.Adapters.Demo;
using WindPark.Adapters.Session;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using WindPark.Persistence;

namespace WindPark.Headless;

public sealed record GeneratedDemoSaveSummary(
    string ScenarioId,
    string MapId,
    string OutputPath,
    long FinalTick,
    int TurbineCount,
    int ActiveAlarmCount,
    int WorkOrderCount,
    double PoiExportMw);

/// <summary>
/// Deterministic headless demo-save generator powering BL-053 promotional/tutorial capture
/// and sharing ScenarioBuildoutHelper with BL-057 max-scale world generation.
/// </summary>
public static class DemoSaveGenerator
{
    public static async Task<GeneratedDemoSaveSummary> GenerateOneAsync(
        DemoScenarioRecipe recipe,
        string dataDir,
        string outputDir,
        CancellationToken cancellationToken = default)
    {
        var bundle = MapPresetLoader.LoadMap(dataDir, recipe.MapId);
        var buildoutOptions = new ScenarioBuildoutOptions(
            Preset: recipe.BuildoutPreset,
            TargetTurbineCount: recipe.TargetTurbineCount,
            TargetSubstationTier: recipe.TargetSubstationTier,
            TargetBessRackCount: recipe.TargetBessRackCount,
            TargetPlantCrewCount: recipe.HireTargetCrewCount,
            CashOverrideUsd: recipe.CashOverrideUsd);

        var initialWorld = ScenarioBuildoutHelper.CreateScaledWorld(bundle, buildoutOptions);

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
            masterSeed: recipe.Seed,
            simulatedMinutesPerTick: bundle.Map.SimulatedMinutesPerTick,
            initialState: initialWorld,
            engines: engines,
            enforceWallClockWatchdog: false);

        await using var session = new SimulationSessionHost(
            mapTitle: bundle.Map.DisplayName,
            orchestrator: orchestrator,
            mapId: bundle.Map.MapId,
            saveRepository: null,
            activeSaveSlotId: null,
            restoredBuffers: null,
            autosaveIntervalTicks: 0,
            debugUiEnabled: false,
            customPlantName: recipe.CustomPlantName);

        await ScenarioActionExecutor.ExecuteAsync(session, recipe, cancellationToken).ConfigureAwait(false);

        Directory.CreateDirectory(outputDir);
        string outPath = Path.Combine(outputDir, $"{recipe.ScenarioId}.save.json");
        var saveDoc = session.BuildSaveDocument($"demo-{recipe.ScenarioId}") with
        {
            // Keep SavedAtIso deterministic across regenerations for identical seed + recipe.
            SavedAtIso = "2026-01-01T00:00:00.0000000+00:00"
        };

        using (var fs = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 65536))
        {
            SaveGameSerializer.SerializeToStream(fs, saveDoc);
        }

        var snap = session.CurrentSnapshot;
        return new GeneratedDemoSaveSummary(
            ScenarioId: recipe.ScenarioId,
            MapId: bundle.Map.MapId,
            OutputPath: outPath,
            FinalTick: snap.Tick,
            TurbineCount: snap.TurbineFleet.Turbines.Count,
            ActiveAlarmCount: snap.ActiveAlarms.Count,
            WorkOrderCount: snap.WorkEmergency.WorkOrders?.Count ?? 0,
            PoiExportMw: snap.PlantKpis.TotalOutputMw);
    }

    public static async Task<IReadOnlyList<GeneratedDemoSaveSummary>> GenerateAllAsync(
        string scenariosPath,
        string dataDir,
        string outputDir,
        string? onlyScenarioId = null,
        CancellationToken cancellationToken = default)
    {
        var recipes = DemoScenarioLoader.LoadAll(scenariosPath, onlyScenarioId);
        var results = new List<GeneratedDemoSaveSummary>(recipes.Count);
        foreach (var recipe in recipes)
        {
            var summary = await GenerateOneAsync(recipe, dataDir, outputDir, cancellationToken).ConfigureAwait(false);
            results.Add(summary);
        }

        return results;
    }
}
