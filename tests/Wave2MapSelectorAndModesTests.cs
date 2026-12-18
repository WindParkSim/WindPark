using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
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

public sealed class Wave2MapSelectorAndModesTests
{
    [Fact]
    public void OffshoreSiteAccessMode_MapsLocationsAndAgenciesToMarineEquivalents_AndExcludesLandOnlyAssets()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var virginia = MapPresetLoader.LoadMap(dataDir, "virginia-atlantic-offshore");
        var world = MapPresetLoader.CreateInitialWorld(virginia);

        var locations = DispatchCatalog.BuildAllLocations(world.TurbineFleet.Turbines, siteAccessMode: SiteAccessMode.OFFSHORE);
        Assert.Contains(locations, l => l.LocationId == "SUB-001" && l.DisplayName.Contains("Offshore Substation Platform", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(locations, l => l.LocationId == "MET-001" && l.DisplayName.Contains("Metocean", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(locations, l => l.LocationId == "ADM-001" && l.DisplayName.Contains("Port", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(locations, l => l.LocationId is "FNC-001" or "FNC-002" or "CLV-001" or "GAT-002");

        var templates = DispatchCatalog.GetTemplatesForSiteMode(SiteAccessMode.OFFSHORE);
        Assert.Contains(templates, t => t.TemplateId == "ec-major-drivetrain-overhaul" && t.DisplayName.Contains("Jack-Up Vessel", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(templates, t => t.TemplateId == "es-police-squad" && t.DisplayName.Contains("Coast Guard", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(templates, t => t.TemplateId == "es-fire-pumper" && t.DisplayName.Contains("Fireboat", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(templates, t => t.TemplateId is "es-fire-wildfire" or "ec-civil-culvert-earthworks");
    }

    [Fact]
    public async Task NevadaFromScratchZeroUnitMap_WaivesStarterPayrollAndStepsWithZeroErrors()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var nevada = MapPresetLoader.LoadMap(dataDir, "nevada-mojave-desert");
        var world = MapPresetLoader.CreateInitialWorld(nevada);
        Assert.Empty(world.TurbineFleet.Turbines);

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(events: nevada.Events.Values, wrenches: nevada.Wrenches.Values, map: nevada.Map),
            new TurbineSubsystemsEngine(turbineModels: nevada.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(),
            new PlantBessGridEngine(economyProfile: nevada.Map.EconomyProfile)
        ];

        await using var orch = new SimulationOrchestrator(nevada.Map.DefaultSeed, 1, world, engines, enforceWallClockWatchdog: false);
        var r = await orch.StepTickAsync();
        Assert.Equal(0.0, r.WorldState.PlantBessGrid.TickOpexUsd, 2);
        Assert.Equal(nevada.Map.StartingCashUsd, r.WorldState.PlantBessGrid.CashBalanceUsd, 2);
    }

    [Fact]
    public void MapEconomyProfiles_DriveDistinctWholesaleDuckCurveAndEveningPeakPricing()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var nevada = MapPresetLoader.LoadMap(dataDir, "nevada-mojave-desert").Map.EconomyProfile;
        var california = MapPresetLoader.LoadMap(dataDir, "california-coastal-basin").Map.EconomyProfile;
        var nebraska = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains").Map.EconomyProfile;

        double nvMidday = PlantBessGridEngine.ComputeMapSpotPriceUsdPerMwh(13.0, 0.55, nevada);
        double nvEvening = PlantBessGridEngine.ComputeMapSpotPriceUsdPerMwh(19.0, 0.78, nevada);
        double caEvening = PlantBessGridEngine.ComputeMapSpotPriceUsdPerMwh(19.0, 0.78, california);
        double neEvening = PlantBessGridEngine.ComputeMapSpotPriceUsdPerMwh(19.0, 0.78, nebraska);

        Assert.True(nvEvening > nvMidday * 3.0, $"Expected Nevada duck-curve evening surge ({nvEvening} vs midday {nvMidday})");
        Assert.True(caEvening > neEvening * 1.8, $"Expected California congestion peak ({caEvening}) well above Nebraska ({neEvening})");
    }
}
