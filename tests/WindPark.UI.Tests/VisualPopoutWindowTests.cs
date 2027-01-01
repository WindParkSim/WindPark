using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using WindPark.Adapters.Session;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;
using Xunit;
using PathShape = System.Windows.Shapes.Path;

namespace WindPark.UI.Tests;

/// <summary>
/// Covers all 6 playtest polish items:
/// - Retrofits moved to Controllers tab, Overview & Switching maximized at 1400x860, drill-down & switching controls removed.
/// - MainWindow Unit Details... matches BESS Controls... (ScadaDispatchButtonStyle), Construction... zebra frame.
/// - All 6 pop-out icon buttons use ScadaIconPopOut styling and launch deduplicated standalone wallboard windows.
/// - Turbine pop-outs stay pinned per (kind, turbineId) for side-by-side comparison.
/// </summary>
[Collection("WpfUi")]
public sealed class VisualPopoutWindowTests
{
    private static SimulationSessionHost CreateLiveSession()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.6);
        var orch = new SimulationOrchestrator(138099UL, 1, world, [], enforceWallClockWatchdog: false);
        return new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId, debugUiEnabled: false);
    }

    private static PathShape? FindFirstDescendantPath(DependencyObject? root)
    {
        if (root is null) return null;
        if (root is PathShape p) return p;
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var found = FindFirstDescendantPath(VisualTreeHelper.GetChild(root, i));
            if (found is not null) return found;
        }
        return null;
    }

    private static bool ContainsChildElement(DependencyObject root, DependencyObject target)
    {
        if (ReferenceEquals(root, target)) return true;
        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is DependencyObject dep && ContainsChildElement(dep, target))
            {
                return true;
            }
        }
        return false;
    }

    private static PathShape? FindFirstTemplatePath(FrameworkElement element)
    {
        element.ApplyTemplate();
        int count = VisualTreeHelper.GetChildrenCount(element);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(element, i);
            if (child is PathShape p) return p;
            if (child is FrameworkElement fe)
            {
                var nested = FindFirstTemplatePath(fe);
                if (nested is not null) return nested;
            }
        }
        return null;
    }

    [Fact]
    public void TurbineDetailWindow_MaximizesMimicAndSwitching_MovesRetrofitsToControllers_AndHasPopOutIcons()
    {
        WpfTestStaRunner.Run(() =>
        {
            bool prevSuspended = DialogSizeMemory.IsSuspended;
            DialogSizeMemory.IsSuspended = true;
            var session = CreateLiveSession();
            try
            {
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                var win = new TurbineDetailWindow(session, "TUR-001");
                try
                {
                    Assert.Equal(1400.0, win.Width);
                    Assert.Equal(860.0, win.Height);
                    Assert.Null(win.FindName("WP_TDET_SWITCHING_CONTROLS_CARD"));

                    var controllersTab = Assert.IsType<TabItem>(win.FindName("WP_TDET_TAB_CONTROLLERS"));
                    var retrofitsCard = Assert.IsType<Border>(win.FindName("WP_TDET_RETROFITS_CARD"));
                    Assert.True(ContainsChildElement(controllersTab, retrofitsCard));

                    var mimicPopoutBtn = Assert.IsType<Button>(win.FindName("WP_TDET_MIMIC_POPOUT_BTN"));
                    var swPopoutBtn = Assert.IsType<Button>(win.FindName("WP_TDET_SW_POPOUT_BTN"));
                    var curvePopoutBtn = Assert.IsType<Button>(win.FindName("WP_TDET_CURVE_POPOUT_BTN"));
                    Assert.NotNull(FindFirstTemplatePath(mimicPopoutBtn));
                    Assert.NotNull(FindFirstTemplatePath(swPopoutBtn));
                    Assert.NotNull(FindFirstTemplatePath(curvePopoutBtn));
                }
                finally
                {
                    win.Close();
                }
            }
            finally
            {
                DialogSizeMemory.IsSuspended = prevSuspended;
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }

    [Fact]
    public void MainWindowAndBess_ButtonStyles_ZebraFrame_AndPopOutIcons()
    {
        WpfTestStaRunner.Run(() =>
        {
            bool prevSuspended = DialogSizeMemory.IsSuspended;
            DialogSizeMemory.IsSuspended = true;
            var session = CreateLiveSession();
            try
            {
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                var main = new MainWindow(session, enableDebugTags: false) { PersistWindowPlacementOnClose = false };
                var bess = new BessGridControlWindow(session);
                try
                {
                    var unitDetailsBtn = Assert.IsType<Button>(main.FindName("WP_DETAIL_VIEW_DETAILS_BTN"));
                    var bessBtn = Assert.IsType<Button>(main.FindName("WP_SYS_BESS_CONSOLE_BTN"));
                    var switchyardBtn = Assert.IsType<Button>(main.FindName("WP_SYS_SWITCHYARD_CONSOLE_BTN"));
                    Assert.Same(main.FindResource("ScadaInlineLinkButtonStyle"), unitDetailsBtn.Style);
                    Assert.Same(main.FindResource("ScadaButtonStyle"), bessBtn.Style);
                    Assert.Same(bessBtn.Style, switchyardBtn.Style);

                    Assert.Null(main.FindName("WP_ACT_FARM_EXPANSION_FRAME"));
                    var constructBtn = Assert.IsType<Button>(main.FindName("WP_ACT_FARM_EXPANSION"));
                    Assert.Same(main.FindResource("ScadaButtonStyle"), constructBtn.Style);

                    var mapPopoutBtn = Assert.IsType<Button>(main.FindName("WP_MAP_POPOUT_BTN"));
                    var mimicPopoutBtn = Assert.IsType<Button>(main.FindName("WP_PLANT_DIAG_POPOUT_BTN"));
                    var syPopoutBtn = Assert.IsType<Button>(bess.FindName("WP_BESS_SWITCHYARD_POPOUT_BTN"));
                    Assert.NotNull(FindFirstTemplatePath(mapPopoutBtn) ?? FindFirstDescendantPath(mapPopoutBtn.Content as DependencyObject));
                    Assert.NotNull(FindFirstTemplatePath(mimicPopoutBtn) ?? FindFirstDescendantPath(mimicPopoutBtn.Content as DependencyObject));
                    Assert.NotNull(FindFirstTemplatePath(syPopoutBtn));
                }
                finally
                {
                    bess.Close();
                    main.Close();
                }
            }
            finally
            {
                DialogSizeMemory.IsSuspended = prevSuspended;
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }

    [Fact]
    public void PopoutWindowRegistry_Deduplicates_PinsTurbinesSideBySide_AndStopsSwitchyardTimerOnPause()
    {
        WpfTestStaRunner.Run(() =>
        {
            var session = CreateLiveSession();
            try
            {
                var turbines = session.CurrentSnapshot.TurbineFleet.Turbines;
                Assert.True(turbines.Count >= 2);
                string t1 = turbines[0].TurbineId;
                string t2 = turbines[1].TurbineId;

                var m1a = PopoutWindowRegistry.OpenOrFocusTurbine(session, t1, TurbinePopoutKind.OrthographicMimic);
                var m1b = PopoutWindowRegistry.OpenOrFocusTurbine(session, t1, TurbinePopoutKind.OrthographicMimic);
                Assert.Same(m1a, m1b);

                var m2 = PopoutWindowRegistry.OpenOrFocusTurbine(session, t2, TurbinePopoutKind.OrthographicMimic);
                var sw1 = PopoutWindowRegistry.OpenOrFocusTurbine(session, t1, TurbinePopoutKind.SwitchingOneLine);
                var pc1 = PopoutWindowRegistry.OpenOrFocusTurbine(session, t1, TurbinePopoutKind.PowerCurve);
                Assert.Equal(t1, m1a.PinnedTurbineId);
                Assert.Equal(t2, m2.PinnedTurbineId);
                Assert.Equal(4, PopoutWindowRegistry.OpenTurbinePopoutCount);

                Assert.NotEmpty(Assert.IsType<Canvas>(m1a.FindName("WP_TURBINE_POPOUT_CANVAS")).Children);
                Assert.NotEmpty(Assert.IsType<Canvas>(sw1.FindName("WP_TURBINE_POPOUT_CANVAS")).Children);
                Assert.Equal(Visibility.Visible, Assert.IsType<Grid>(pc1.FindName("WP_TURBINE_POPOUT_CURVE_HOST")).Visibility);

                var siteA = PopoutWindowRegistry.OpenOrFocusSiteMap(session);
                var siteB = PopoutWindowRegistry.OpenOrFocusSiteMap(session);
                Assert.Same(siteA, siteB);
                Assert.True(PopoutWindowRegistry.IsSiteMapPopoutOpen);

                var syA = PopoutWindowRegistry.OpenOrFocusSwitchyard(session);
                var syB = PopoutWindowRegistry.OpenOrFocusSwitchyard(session);
                Assert.Same(syA, syB);
                Assert.True(PopoutWindowRegistry.IsSwitchyardPopoutOpen);

                session.SetPaused(true);
                syA.SyncFlowTimer();
                Assert.False(syA.IsFlowTimerRunning);

                PopoutWindowRegistry.CloseAll();
                Assert.Equal(0, PopoutWindowRegistry.OpenTurbinePopoutCount);
                Assert.False(PopoutWindowRegistry.IsSiteMapPopoutOpen);
                Assert.False(PopoutWindowRegistry.IsSwitchyardPopoutOpen);
            }
            finally
            {
                PopoutWindowRegistry.CloseAll();
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }

    [Fact]
    public void VisualCapture_PlaytestPolish_AllModifiedSurfacesAndPopOuts()
    {
        string? captureDir = WpfVisualCaptureHelper.ResolveOptionalCaptureDir();
        string? Out(string name) => WpfVisualCaptureHelper.OptionalOutputPath(captureDir, name);

        WpfTestStaRunner.Run(() =>
        {
            bool prevSuspended = DialogSizeMemory.IsSuspended;
            DialogSizeMemory.IsSuspended = true;
            var session = CreateLiveSession();
            try
            {
                string t1 = session.CurrentSnapshot.TurbineFleet.Turbines[0].TurbineId;
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);

                var main = new MainWindow(session, enableDebugTags: false) { PersistWindowPlacementOnClose = false, Width = 1440, Height = 900 };
                try
                {
                    var mainRtb = WpfVisualCaptureHelper.ShowAndCaptureWindow(main, Out("01-main-dark.png"));
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(mainRtb, "MainWindow Dark");
                    main.SelectPlantMimicTab();
                    WpfVisualCaptureHelper.CaptureRenderedWindow(main, Out("02-main-plant-mimic-dark.png"));
                }
                finally { main.Close(); }

                var tdet = new TurbineDetailWindow(session, t1);
                try
                {
                    var vm = Assert.IsType<TurbineDetailViewModel>(tdet.DataContext);
                    vm.SelectedTabIndex = TurbineDetailViewModel.OverviewTabIndex;
                    WpfVisualCaptureHelper.ShowAndCaptureWindow(tdet, Out("03-tdet-overview-1400-dark.png"));
                    vm.SelectedTabIndex = TurbineDetailViewModel.SwitchingTabIndex;
                    WpfVisualCaptureHelper.CaptureRenderedWindow(tdet, Out("04-tdet-switching-1400-dark.png"));
                    vm.SelectedTabIndex = TurbineDetailViewModel.PowerTabIndex;
                    WpfVisualCaptureHelper.CaptureRenderedWindow(tdet, Out("05-tdet-power-dark.png"));
                    vm.SelectedTabIndex = TurbineDetailViewModel.ControllersTabIndex;
                    WpfVisualCaptureHelper.ScrollElementIntoViewAndCapture(tdet, "WP_TDET_RETROFITS_CARD", Out("06-tdet-controllers-retrofits-dark.png"));

                    ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight, forceBroadcast: true);
                    vm.SelectedTabIndex = TurbineDetailViewModel.OverviewTabIndex;
                    WpfVisualCaptureHelper.CaptureRenderedWindow(tdet, Out("07-tdet-overview-1400-light.png"));
                }
                finally { tdet.Close(); }

                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                var bess = new BessGridControlWindow(session);
                try
                {
                    var bessRtb = WpfVisualCaptureHelper.ShowAndCaptureWindow(bess, Out("08-bess-switchyard-dark.png"));
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(bessRtb, "BessGridControlWindow Dark");
                }
                finally { bess.Close(); }

                var mimicPop = PopoutWindowRegistry.OpenOrFocusTurbine(session, t1, TurbinePopoutKind.OrthographicMimic, showWindow: false);
                var swPop = PopoutWindowRegistry.OpenOrFocusTurbine(session, t1, TurbinePopoutKind.SwitchingOneLine, showWindow: false);
                var pcPop = PopoutWindowRegistry.OpenOrFocusTurbine(session, t1, TurbinePopoutKind.PowerCurve, showWindow: false);
                var mapPop = PopoutWindowRegistry.OpenOrFocusSiteMap(session, showWindow: false);
                var syPop = PopoutWindowRegistry.OpenOrFocusSwitchyard(session, showWindow: false);
                WpfVisualCaptureHelper.ShowAndCaptureWindow(mimicPop, Out("09-popout-mimic-dark.png"));
                WpfVisualCaptureHelper.ShowAndCaptureWindow(swPop, Out("10-popout-switching-dark.png"));
                WpfVisualCaptureHelper.ShowAndCaptureWindow(pcPop, Out("11-popout-curve-dark.png"));
                WpfVisualCaptureHelper.ShowAndCaptureWindow(mapPop, Out("12-popout-sitemap-dark.png"));
                WpfVisualCaptureHelper.ShowAndCaptureWindow(syPop, Out("13-popout-switchyard-dark.png"));
                PopoutWindowRegistry.CloseAll();
            }
            finally
            {
                PopoutWindowRegistry.CloseAll();
                DialogSizeMemory.IsSuspended = prevSuspended;
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }
}
