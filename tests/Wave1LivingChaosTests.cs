using System.Text.Json;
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
using Xunit;

namespace WindPark.Tests;

public sealed class Wave1LivingChaosTests
{
    [Fact]
    public void CatalogDiscovery_LoadsAll8UsStateMaps_41Events_34Wrenches_And14TurbineModels()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();

        var allMaps = MapPresetLoader.DiscoverAllMaps(dataDir);
        Assert.Equal(8, allMaps.Count);
        Assert.Equal("texas-high-plains", allMaps[0].MapId);
        Assert.Equal("nebraska-great-plains", allMaps[1].MapId);
        Assert.Contains(allMaps, m => m.MapId == "texas-high-plains" && m.UsState == "Texas" && m.Difficulty == "TUTORIAL" && m.StartingTurbineCount == 6 && m.MaxPads == 48);
        Assert.Contains(allMaps, m => m.MapId == "nebraska-great-plains" && m.UsState == "Nebraska" && m.Difficulty == "STANDARD" && m.StartingTurbineCount == 6 && m.MaxPads == 48);
        Assert.Contains(allMaps, m => m.MapId == "nevada-mojave-desert" && m.UsState == "Nevada" && m.StartingArchetype == "FROM_SCRATCH" && m.StartingTurbineCount == 0);
        Assert.Contains(allMaps, m => m.MapId == "colorado-front-range" && m.UsState == "Colorado" && m.GeometryType == "TIERED_RIDGELINE");
        Assert.Contains(allMaps, m => m.MapId == "utah-redrock-canyon" && m.UsState == "Utah" && m.GeometryType == "TRAPEZOIDAL_CANYON");
        Assert.Contains(allMaps, m => m.MapId == "michigan-upper-peninsula" && m.UsState == "Michigan" && m.GeometryType == "LAKESHORE_PENINSULA");
        Assert.Contains(allMaps, m => m.MapId == "california-coastal-basin" && m.UsState == "California" && m.StartingArchetype == "AGED_LEGACY_FARM" && m.StartingTurbineCount == 18);
        Assert.Contains(allMaps, m => m.MapId == "virginia-atlantic-offshore" && m.UsState == "Virginia" && m.SiteAccessMode == "OFFSHORE");

        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        Assert.Equal("texas-high-plains", bundle.Map.MapId);
        Assert.Equal(14, bundle.TurbineModels.Count);
        Assert.Equal(41, bundle.Events.Count);
        Assert.Equal(34, bundle.Wrenches.Count);
    }

    [Fact]
    public void MapEligibilityAndRegionalSecurityEvents_RespectStateBiomeAndAccessRules()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var nebraska = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var nevada = MapPresetLoader.LoadMap(dataDir, "nevada-mojave-desert");
        var colorado = MapPresetLoader.LoadMap(dataDir, "colorado-front-range");
        var utah = MapPresetLoader.LoadMap(dataDir, "utah-redrock-canyon");
        var michigan = MapPresetLoader.LoadMap(dataDir, "michigan-upper-peninsula");
        var california = MapPresetLoader.LoadMap(dataDir, "california-coastal-basin");
        var virginia = MapPresetLoader.LoadMap(dataDir, "virginia-atlantic-offshore");

        // Wildfire: active on Nebraska/California/Colorado, suppressed in sparse Nevada desert (< 0.20 fuel) & Virginia offshore.
        var wildfire = nebraska.Events["brush-wildfire-front"];
        Assert.True(ChaosEngine.IsEventEligible(wildfire, nebraska.Map));
        Assert.True(ChaosEngine.IsEventEligible(wildfire, california.Map));
        Assert.False(ChaosEngine.IsEventEligible(wildfire, nevada.Map));
        Assert.False(ChaosEngine.IsEventEligible(wildfire, virginia.Map));

        // Regional human/security events strictly honor map assignments:
        var urbanExplorer = nebraska.Events["urban-explorer-trespass"];
        Assert.True(ChaosEngine.IsEventEligible(urbanExplorer, nebraska.Map));
        Assert.True(ChaosEngine.IsEventEligible(urbanExplorer, utah.Map));
        Assert.True(ChaosEngine.IsEventEligible(urbanExplorer, california.Map));
        Assert.False(ChaosEngine.IsEventEligible(urbanExplorer, colorado.Map));
        Assert.False(ChaosEngine.IsEventEligible(urbanExplorer, michigan.Map));
        Assert.False(ChaosEngine.IsEventEligible(urbanExplorer, virginia.Map));

        var lostHiker = colorado.Events["lost-mountain-hiker"];
        Assert.True(ChaosEngine.IsEventEligible(lostHiker, colorado.Map));
        Assert.False(ChaosEngine.IsEventEligible(lostHiker, nebraska.Map));

        var waywardHunter = michigan.Events["wayward-hunter-false-alarm"];
        Assert.True(ChaosEngine.IsEventEligible(waywardHunter, michigan.Map));
        Assert.False(ChaosEngine.IsEventEligible(waywardHunter, california.Map));

        var sailboat = virginia.Events["wayward-sailboat-exclusion-breach"];
        Assert.True(ChaosEngine.IsEventEligible(sailboat, virginia.Map, includePlannedGate: true));
        Assert.False(ChaosEngine.IsEventEligible(sailboat, nebraska.Map, includePlannedGate: true));

        // Community Protest Escalation is universal across ALL 7 maps (including Virginia offshore port terminal)!
        var protest = nebraska.Events["community-protest-escalation"];
        foreach (var map in new[] { nebraska.Map, nevada.Map, colorado.Map, utah.Map, michigan.Map, california.Map, virginia.Map })
        {
            Assert.True(ChaosEngine.IsEventEligible(protest, map), $"Expected community-protest-escalation eligible on {map.MapId}");
        }

        // Organic fleet-scaled tempo: relaxed at 6 starter units, scaling up cleanly to 48 units.
        double scale6 = ChaosEngine.ComputeFleetTempoScale(6);
        double scale24 = ChaosEngine.ComputeFleetTempoScale(24);
        double scale48 = ChaosEngine.ComputeFleetTempoScale(48);
        Assert.True(scale6 < 0.80);
        Assert.True(scale6 < scale24 && scale24 < scale48);
    }

    [Fact]
    public async Task All7Maps_InitializeAndStepDeterministically_Including0UnitNevadaAnd18UnitAgedCalifornia()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        foreach (var map in MapPresetLoader.DiscoverAllMaps(dataDir))
        {
            var bundle = MapPresetLoader.LoadMap(dataDir, map.MapId);
            var initial = MapPresetLoader.CreateInitialWorld(bundle);

            Assert.Equal(map.StartingTurbineCount, initial.TurbineFleet.Turbines.Count);
            if (map.MapId == "nevada-mojave-desert")
            {
                Assert.Empty(initial.TurbineFleet.Turbines);
            }
            else if (map.MapId == "california-coastal-basin")
            {
                Assert.Equal(18, initial.TurbineFleet.Turbines.Count);
                Assert.Contains(initial.TurbineFleet.Turbines, t => t.ModelId == "legacy-geared-1p5mw" && t.OverallHealthPct < 90.0);
            }

            ISimulationEngine[] engines =
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new ChaosEngine(events: bundle.Events.Values, wrenches: bundle.Wrenches.Values, map: bundle.Map),
                new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(),
                new PlantBessGridEngine()
            ];

            await using var orch = new SimulationOrchestrator(bundle.Map.DefaultSeed, 1, initial, engines, enforceWallClockWatchdog: false);
            var r1 = await orch.StepTickAsync();
            var r2 = await orch.StepTickAsync();
            Assert.Equal(2, r2.WorldState.Tick);
            Assert.False(double.IsNaN(r2.WorldState.PlantBessGrid.PoiExportMw));
            Assert.False(double.IsNaN(r2.WorldState.PlantBessGrid.CashBalanceUsd));
        }
    }

    [Fact]
    public async Task MultiTriggerWildfire_IgnitesFromBurningNacelle_EnforcesTwoYearRegrowthCooldown_AndRespectsFirewall()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var wildfireEvent = bundle.Events["brush-wildfire-front"];

        var initial = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.0, initialPrecipitationMmph: 0.0);
        var burningTurbines = initial.TurbineFleet.Turbines.ToList();
        burningTurbines[0] = burningTurbines[0] with { NacelleFireActive = true };
        initial = initial with
        {
            WeatherSite = initial.WeatherSite with { AmbientTempC = 24.0 },
            TurbineFleet = initial.TurbineFleet with { Turbines = burningTurbines }
        };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(events: [wildfireEvent], map: bundle.Map),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(),
            new PlantBessGridEngine()
        ];

        await using var orch = new SimulationOrchestrator(72001UL, 1, initial, engines, enforceWallClockWatchdog: false);
        await using var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId, debugUiEnabled: true);

        await session.DebugJumpTicksAsync(180);

        var diag = session.GetDebugHiddenDiagnostics();
        Assert.NotNull(diag);
        var wfTracker = diag!.EventTrackers.FirstOrDefault(t => t.EventId == "brush-wildfire-front");
        Assert.NotNull(wfTracker);
        Assert.Equal(1, wfTracker!.TriggerCount);
        Assert.Equal("sector-north", wfTracker.ZoneScope);
        Assert.Equal("BURNING_NACELLE", wfTracker.LastTriggerSource);
        Assert.True(wfTracker.CooldownDaysRemaining >= 729, $"Expected 2-year (~730d) regrowth lockout, got {wfTracker.CooldownDaysRemaining}d");

        await session.DebugJumpTicksAsync(120);
        var diagAfter = session.GetDebugHiddenDiagnostics();
        var wfTrackerAfter = diagAfter!.EventTrackers.First(t => t.EventId == "brush-wildfire-front");
        Assert.Equal(1, wfTrackerAfter.TriggerCount);

        // Confirm Chaos Visibility Firewall: zero hidden fields leak into ScadaSnapshot!
        string scadaJson = JsonSerializer.Serialize(session.CurrentSnapshot);
        Assert.DoesNotContain("PublicSentimentScore", scadaJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("EventTrackers", scadaJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("WrenchHistory", scadaJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("brush-wildfire-front", scadaJson, StringComparison.OrdinalIgnoreCase);

        // Confirm 0.4.0 clean-break save/load round-trip preserves MapId, EventTrackers, and PublicSentimentScore cleanly!
        var saveDoc = session.BuildSaveDocument("slot-3");
        string serialized = SaveGameSerializer.Serialize(saveDoc);
        var deserialized = SaveGameSerializer.Deserialize(serialized);
        Assert.Equal(SaveGameMigrator.CurrentSchemaVersion, deserialized.SchemaVersion);
        Assert.Equal("nebraska-great-plains", deserialized.MapId);
        Assert.NotNull(deserialized.State.ChaosInternal.EventTrackers);
        Assert.Contains(deserialized.State.ChaosInternal.EventTrackers!, t => t.EventId == "brush-wildfire-front" && t.TriggerCount == 1);
        Assert.Equal(100.0, deserialized.State.ChaosInternal.PublicSentimentScore, 1);
    }

    [Fact]
    public async Task DesertBiome_NeverTriggersWildfireEvenWithBurningNacelle()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var desertBundle = MapPresetLoader.LoadMap(dataDir, "nevada-mojave-desert");
        var wildfireEvent = desertBundle.Events["brush-wildfire-front"];

        var initial = MapPresetLoader.CreateInitialWorld(desertBundle, initialWindSpeedMps: 10.0, initialPrecipitationMmph: 0.0);

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(events: [wildfireEvent], map: desertBundle.Map),
            new TurbineSubsystemsEngine(turbineModels: desertBundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(),
            new PlantBessGridEngine()
        ];

        await using var orch = new SimulationOrchestrator(72002UL, 1, initial, engines, enforceWallClockWatchdog: false);
        await using var session = new SimulationSessionHost(desertBundle.Map.DisplayName, orch, desertBundle.Map.MapId, debugUiEnabled: true);

        await session.DebugJumpTicksAsync(180);
        var diag = session.GetDebugHiddenDiagnostics();
        Assert.DoesNotContain(diag!.EventTrackers, t => t.EventId == "brush-wildfire-front");
    }
}
