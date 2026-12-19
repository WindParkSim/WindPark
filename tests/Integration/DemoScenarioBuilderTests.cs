using WindPark.Adapters.Demo;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;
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

public sealed class DemoScenarioBuilderTests
{
    [Fact]
    public async Task Full48ScaleBuildout_OnNebraska_Produces48Turbines_8Feeders_And100PctOtScadaParity()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");

        var world = ScenarioBuildoutHelper.CreateScaledWorld(bundle, new ScenarioBuildoutOptions(
            Preset: ScenarioBuildoutPreset.FULL_48_SCALE));

        Assert.Equal(48, world.TurbineFleet.Turbines.Count);
        Assert.True(world.PlantBessGrid.SubstationTier >= 3);
        Assert.True(world.PlantBessGrid.CashBalanceUsd >= 1_000_000_000_000.0);
        Assert.Equal(8, world.TurbineFleet.Turbines.Select(static t => t.FeederId).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.True((world.WorkEmergency.CrewRoster ?? []).Count(static c => c.ResourceType == Contracts.Domains.DispatchResourceType.PLANT_WORKFORCE) >= 15);

        await using var orchestrator = CreateOrchestrator(bundle, world, seed: 484801UL);
        await using var session = new SimulationSessionHost(
            mapTitle: bundle.Map.DisplayName,
            orchestrator: orchestrator,
            mapId: bundle.Map.MapId,
            autosaveIntervalTicks: 0);

        for (int i = 0; i < 6; i++)
        {
            await session.StepOnceAsync();
        }

        var snap = session.CurrentSnapshot;
        var sensors = ScadaSensorStatusBuilder.BuildAllSensors(snap);
        var archetypeByTurbine = snap.TurbineFleet.Turbines
            .ToDictionary(static t => t.TurbineId, static t => t.Archetype, StringComparer.OrdinalIgnoreCase);
        var supervisedIds = snap.SystemHealth
            .Select(static h => h.ModuleId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.True(sensors.Count >= 1400, $"Expected 1,400+ live physical sensors at 48-turbine scale, got {sensors.Count}.");
        Assert.All(sensors, s =>
        {
            Assert.False(string.IsNullOrWhiteSpace(s.ControllerModuleId));
            var archetype = archetypeByTurbine.TryGetValue(s.HostEntityId, out var a) ? a : Contracts.Domains.DrivetrainArchetype.GEARED_DFIG;
            var ctrlDef = Contracts.Domains.ControllerModuleCatalog.ResolveByModuleId(s.ControllerModuleId, archetype);
            Assert.NotNull(ctrlDef);
            Assert.True(
                supervisedIds.Contains(ctrlDef!.SupervisionModuleId) || supervisedIds.Contains(ctrlDef.ControllerModuleId),
                $"Controller '{ctrlDef.ControllerModuleId}' for sensor '{s.SensorId}' is not tracked in SystemHealth.");
        });
        Assert.DoesNotContain(snap.SystemHealth, static h => h.OwnerEngine == EngineId.CHAOS_ENGINE);
        Assert.DoesNotContain(snap.ActiveAlarms, static a => a.SourceEngine == EngineId.CHAOS_ENGINE);
    }

    [Fact]
    public async Task ScenarioActionExecutor_IsStrictlyDeterministic_AndPopulatesSessionBuffers()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var recipe = new DemoScenarioRecipe(
            SchemaVersion: "1.0.0",
            ScenarioId: "test-determinism",
            DisplayName: "Determinism Verification",
            Description: "Verifies identical save output and populated session buffers across runs.",
            MapId: "texas-high-plains",
            Seed: 777123UL,
            BuildoutPreset: ScenarioBuildoutPreset.MID_EXPANSION,
            CustomPlantName: "High Plains Test Station",
            PrewarmTicks: 24,
            Actions:
            [
                new DemoScenarioAction("SET_BESS_MODE", BessMode: "AUTO_PLANT_BALANCE"),
                new DemoScenarioAction("SET_YAW_STEERING", TargetEntityId: "TUR-001", YawOffsetDeg: -15.0),
                new DemoScenarioAction("ADD_USER_ALERT", SensorId: "TUR-001-GBX-OIL-TEMP", Condition: "ABOVE", Threshold: 72.0, Severity: "WARNING", Label: "High Gear Oil Temp"),
                new DemoScenarioAction("PIN_WATCHLIST", Kind: "SENSOR", TargetId: "TUR-001-GBX-OIL-TEMP"),
                new DemoScenarioAction("ADVANCE_TICKS", Ticks: 12)
            ]);

        string saveJsonA = await BuildDeterministicSaveJsonAsync(dataDir, recipe);
        string saveJsonB = await BuildDeterministicSaveJsonAsync(dataDir, recipe);

        Assert.Equal(saveJsonA, saveJsonB);

        var restored = SaveGameSerializer.Deserialize(saveJsonA);
        Assert.Equal("High Plains Test Station", restored.CustomPlantName);
        Assert.NotNull(restored.SessionBuffers);
        Assert.True(restored.SessionBuffers!.Historian.Count >= 35);
        Assert.Single(restored.SessionBuffers.UserAlarmRules);
        Assert.Single(restored.SessionBuffers.WatchlistEntries);
        Assert.True((restored.SessionBuffers.DailyFinancials?.Count ?? 0) >= 1);
    }

    [Fact]
    public async Task SimulationSessionHost_ReadOnlyDemoMode_NeverWritesToSaveSlotRepository()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle);

        string tempSavesDir = Path.Combine(Path.GetTempPath(), $"windpark-demo-ro-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempSavesDir);
        try
        {
            var repo = new SaveSlotRepository(tempSavesDir);
            await using var orchestrator = CreateOrchestrator(bundle, world, 12345UL);
            await using var session = new SimulationSessionHost(
                mapTitle: bundle.Map.DisplayName,
                orchestrator: orchestrator,
                mapId: bundle.Map.MapId,
                saveRepository: repo,
                activeSaveSlotId: "slot-1",
                autosaveIntervalTicks: 1,
                readOnlyDemoMode: true);

            session.ConfigureAutosave(true, 1, true);
            Assert.False(session.AutosaveEnabled);
            Assert.False(session.AutosaveOnExit);
            Assert.False(session.SaveNow("slot-1"));
            await session.StepOnceAsync();
            Assert.Empty(Directory.GetFiles(tempSavesDir));
        }
        finally
        {
            if (Directory.Exists(tempSavesDir))
            {
                Directory.Delete(tempSavesDir, recursive: true);
            }
        }
    }

    private static async Task<string> BuildDeterministicSaveJsonAsync(string dataDir, DemoScenarioRecipe recipe)
    {
        var bundle = MapPresetLoader.LoadMap(dataDir, recipe.MapId);
        var world = ScenarioBuildoutHelper.CreateScaledWorld(bundle, new ScenarioBuildoutOptions(recipe.BuildoutPreset));
        await using var orchestrator = CreateOrchestrator(bundle, world, recipe.Seed);
        await using var session = new SimulationSessionHost(
            mapTitle: bundle.Map.DisplayName,
            orchestrator: orchestrator,
            mapId: bundle.Map.MapId,
            autosaveIntervalTicks: 0,
            customPlantName: recipe.CustomPlantName);

        await ScenarioActionExecutor.ExecuteAsync(session, recipe);
        var doc = session.BuildSaveDocument("demo-test") with
        {
            SavedAtIso = "2026-01-01T00:00:00.0000000+00:00"
        };
        return SaveGameSerializer.Serialize(doc);
    }

    private static SimulationOrchestrator CreateOrchestrator(
        LoadedMapBundle bundle,
        Contracts.Domains.SimulationWorldState world,
        ulong seed)
    {
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: true),
            new ChaosEngine(events: bundle.Events.Values, wrenches: bundle.Wrenches.Values, map: bundle.Map),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile, mapMaxPads: bundle.Map.MaxPads)
        ];

        return new SimulationOrchestrator(
            masterSeed: seed,
            simulatedMinutesPerTick: bundle.Map.SimulatedMinutesPerTick,
            initialState: world,
            engines: engines,
            enforceWallClockWatchdog: false);
    }
}
