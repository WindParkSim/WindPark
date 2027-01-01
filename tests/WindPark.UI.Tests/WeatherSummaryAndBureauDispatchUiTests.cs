using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class WeatherSummaryAndBureauDispatchUiTests
{
    private static SimulationSessionHost CreateSession(string mapId, ulong seed)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var orch = new SimulationOrchestrator(seed, 1, world, [], enforceWallClockWatchdog: false);
        return new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);
    }

    [Fact]
    public async Task ScadaMainViewModel_WeatherSummaryDisplay_ShowsTempHumidityAndNwsSkyCover()
    {
        await using var session = CreateSession("nevada-mojave-desert", 44201UL);
        using var vm = new ScadaMainViewModel(session, false);

        await session.StepOnceAsync();
        vm.ApplySnapshot(session.CurrentSnapshot);

        Assert.Contains("°C", vm.WeatherSummaryDisplay);
        Assert.Contains("RH ", vm.WeatherSummaryDisplay);
        Assert.Contains("%", vm.WeatherSummaryDisplay);
        string expectedSky = NwsWeatherBulletinFormatter.FormatSkyCoverCode(session.CurrentSnapshot.WeatherSite.CloudCoverPct);
        Assert.Contains(expectedSky, vm.WeatherSummaryDisplay);
    }

    [Fact]
    public async Task DispatchOrderViewModel_PlantWideWeatherBureauJob_SurfacesAsSingleSiteWideTicket()
    {
        await using var session = CreateSession("nebraska-great-plains", 44202UL);
        var vm = new DispatchOrderViewModel(session);

        vm.SelectTargetTierCommand.Execute("PLANT_WIDE");
        vm.SelectResponderGroupCommand.Execute("PLANT_WORKFORCE");
        vm.SelectedJobActionFilter = "Inspect";

        var wxTemplate = Assert.Single(vm.AvailableTemplates, t => t.TemplateId == "pw-nws-weather-forecast-briefing");
        vm.SelectedTemplate = wxTemplate;

        Assert.Contains("Facility-wide work order", vm.PreviewLocationLine, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("child tickets", vm.PreviewCostLine, StringComparison.OrdinalIgnoreCase);

        var cmd = vm.BuildDispatchCommand();
        Assert.NotNull(cmd);
        Assert.Equal("SITE-WIDE", cmd!.TargetEntityId);
        Assert.Equal("pw-nws-weather-forecast-briefing", cmd.Payload["templateId"]);
        Assert.Equal("PLANT_WIDE", cmd.Payload["targetTier"]);
        Assert.Equal("PLANT_WORKFORCE", cmd.Payload["responderGroup"]);
        Assert.Equal("INSP", cmd.Payload["jobActionType"]);
    }
}
