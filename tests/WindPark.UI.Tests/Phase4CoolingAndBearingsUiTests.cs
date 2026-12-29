using System.IO;
using System.Windows;
using WindPark.Adapters.Session;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class Phase4CoolingAndBearingsUiTests
{
    private static readonly string CaptureDir = Path.Combine(Path.GetTempPath(), "WindParkUiCaptures", "phase4-captures");

    private static (SimulationSessionHost Session, LoadedMapBundle Bundle) CreateSessionWithModel(string modelId)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var model = bundle.TurbineModels[modelId];
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.8);
        var t0 = baseWorld.TurbineFleet.Turbines[0];
        var patched = t0 with
        {
            ModelId = modelId,
            Archetype = model.Archetype,
            RatedPowerMw = model.RatedPowerMw,
            RotorDiameterM = model.RotorDiameterM,
            OperationalState = TurbineOperationalState.NOMINAL,
            BreakerClosed = true,
            ParkedByOperator = false,
            PlcHeartbeatOk = true,
            Sensors = SensorCatalog.CreateDefaultTurbineSensors(t0.TurbineId, model.Archetype, 1, model.EffectiveCapabilities)
        };
        var world = baseWorld with
        {
            TurbineFleet = baseWorld.TurbineFleet with
            {
                Turbines = [patched, .. baseWorld.TurbineFleet.Turbines.Skip(1)]
            }
        };
        var orch = new SimulationOrchestrator(140401UL, 1, world, [], enforceWallClockWatchdog: false);
        return (new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId, debugUiEnabled: false), bundle);
    }

    [Fact]
    public void InspectionTrackerCatalog_AddsOnlyTwoBearingRows_GearedOnlyOilChange_AndCmsExtension()
    {
        var (gearedSession, gearedBundle) = CreateSessionWithModel("cold-climate-dfig-3p6mw");
        var (ddSession, ddBundle) = CreateSessionWithModel("direct-drive-6mw");
        var (noCmsSession, noCmsBundle) = CreateSessionWithModel("legacy-geared-1p5mw");

        string gId = gearedSession.CurrentSnapshot.TurbineFleet.Turbines[0].TurbineId;
        var gRows = InspectionTrackerCatalog.BuildRows(gearedSession.CurrentSnapshot, [], gearedBundle.TurbineModels);
        var gOil = Assert.Single(gRows, r => r.RawLocationId == gId && r.Description == "Gearbox Full Oil Change");
        Assert.Contains("18-Month", gOil.CycleWindowDisplay);
        Assert.Single(gRows, r => r.RawLocationId == gId && r.Description == "Pitch Bearing Full-Stroke Exercise Cycle");

        string ddId = ddSession.CurrentSnapshot.TurbineFleet.Turbines[0].TurbineId;
        var ddRows = InspectionTrackerCatalog.BuildRows(ddSession.CurrentSnapshot, [], ddBundle.TurbineModels);
        Assert.DoesNotContain(ddRows, r => r.RawLocationId == ddId && r.Description == "Gearbox Full Oil Change");
        Assert.Single(ddRows, r => r.RawLocationId == ddId && r.Description == "Pitch Bearing Full-Stroke Exercise Cycle");

        string nId = noCmsSession.CurrentSnapshot.TurbineFleet.Turbines[0].TurbineId;
        var nRows = InspectionTrackerCatalog.BuildRows(noCmsSession.CurrentSnapshot, [], noCmsBundle.TurbineModels);
        var nOil = Assert.Single(nRows, r => r.RawLocationId == nId && r.Description == "Gearbox Full Oil Change");
        Assert.Contains("12-Month", nOil.CycleWindowDisplay);
    }

    [Fact]
    public void Phase4_CapabilityGatingAndDualTheme96DpiCaptures()
    {
        WpfTestStaRunner.Run(() =>
        {
            bool prevSuspended = DialogSizeMemory.IsSuspended;
            DialogSizeMemory.IsSuspended = true;
            Directory.CreateDirectory(CaptureDir);
            try
            {
                string Out(string name) => Path.Combine(CaptureDir, name);

                // 1. Geared + Verified CoolerTop (Vestas V136)
                var (v136Session, _) = CreateSessionWithModel("cold-climate-dfig-3p6mw");
                string v136Id = v136Session.CurrentSnapshot.TurbineFleet.Turbines[0].TurbineId;
                var win = new TurbineDetailWindow(v136Session, v136Id);
                try
                {
                    var vm = Assert.IsType<TurbineDetailViewModel>(win.DataContext);
                    Assert.Equal(Visibility.Visible, vm.GearboxCoolingLoopVisibility);
                    Assert.Equal(Visibility.Visible, vm.CoolerTopRowVisibility);
                    Assert.Equal(Visibility.Visible, vm.DrivetrainGearboxVisibility);

                    ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                    vm.SelectedTabIndex = TurbineDetailViewModel.EcsTabIndex;
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(
                        WpfVisualCaptureHelper.ShowAndCaptureWindow(win, Out("v136-ecs-dark.png")),
                        "V136 ECS Dark");

                    vm.SelectedTabIndex = TurbineDetailViewModel.DrivetrainTabIndex;
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(
                        WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("v136-drivetrain-dark.png")),
                        "V136 Drivetrain Dark");

                    vm.SelectedTabIndex = TurbineDetailViewModel.MaintenanceTabIndex;
                    WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("v136-maintenance-dark.png"));

                    // WinCC Light Theme Parity
                    ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight, forceBroadcast: true);
                    vm.SelectedTabIndex = TurbineDetailViewModel.EcsTabIndex;
                    WpfVisualCaptureHelper.AssertLightScadaSurface(
                        WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("v136-ecs-light.png")),
                        "V136 ECS Light");

                    vm.SelectedTabIndex = TurbineDetailViewModel.DrivetrainTabIndex;
                    WpfVisualCaptureHelper.AssertLightScadaSurface(
                        WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("v136-drivetrain-light.png")),
                        "V136 Drivetrain Light");
                }
                finally
                {
                    win.Close();
                    v136Session.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }

                // 2. Direct-Drive + Verified CoolerTop (GE Cypress 6.1) — hides gearbox rows cleanly
                var (ddSession, _) = CreateSessionWithModel("direct-drive-6mw");
                string ddId = ddSession.CurrentSnapshot.TurbineFleet.Turbines[0].TurbineId;
                var ddWin = new TurbineDetailWindow(ddSession, ddId);
                try
                {
                    var vm = Assert.IsType<TurbineDetailViewModel>(ddWin.DataContext);
                    Assert.Equal(Visibility.Collapsed, vm.GearboxCoolingLoopVisibility);
                    Assert.Equal(Visibility.Visible, vm.CoolerTopRowVisibility);
                    Assert.Equal(Visibility.Collapsed, vm.DrivetrainGearboxVisibility);

                    ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                    vm.SelectedTabIndex = TurbineDetailViewModel.EcsTabIndex;
                    WpfVisualCaptureHelper.ShowAndCaptureWindow(ddWin, Out("cypress-ecs-dark.png"));

                    vm.SelectedTabIndex = TurbineDetailViewModel.DrivetrainTabIndex;
                    WpfVisualCaptureHelper.CaptureRenderedWindow(ddWin, Out("cypress-drivetrain-dark.png"));
                }
                finally
                {
                    ddWin.Close();
                    ddSession.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }

                // 3. Geared + Excluded CoolerTop (GE 3.0-127) — hides CoolerTop row cleanly
                var (geSession, _) = CreateSessionWithModel("geared-dfig-3mw");
                string geId = geSession.CurrentSnapshot.TurbineFleet.Turbines[0].TurbineId;
                var geWin = new TurbineDetailWindow(geSession, geId);
                try
                {
                    var vm = Assert.IsType<TurbineDetailViewModel>(geWin.DataContext);
                    Assert.Equal(Visibility.Visible, vm.GearboxCoolingLoopVisibility);
                    Assert.Equal(Visibility.Collapsed, vm.CoolerTopRowVisibility);

                    ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                    vm.SelectedTabIndex = TurbineDetailViewModel.EcsTabIndex;
                    WpfVisualCaptureHelper.ShowAndCaptureWindow(geWin, Out("ge30-ecs-dark.png"));
                }
                finally
                {
                    geWin.Close();
                    geSession.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
            }
            finally
            {
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                DialogSizeMemory.IsSuspended = prevSuspended;
            }
        });
    }
}
