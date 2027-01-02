using System.IO;
using System.Windows;
using System.Windows.Controls;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI.Audio;
using WindPark.UI.Debug;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class FlatHmiStage1And2Tests
{
    private static SimulationSessionHost CreateLiveSession(bool debugUi = false)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.6);
        var orch = new SimulationOrchestrator(42042UL, 1, world, [], enforceWallClockWatchdog: false);
        return new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId, debugUiEnabled: debugUi);
    }

    private static List<EventEnvelope> CreateSampleAlarms(long tick, string turbineId) =>
    [
        TestEventFactory.Create("s2-crit", tick, EngineId.PLANT_BESS_GRID, "SUB-001", "XFMR_TOP_OIL_HIGH",
            AlarmSeverity.CRITICAL, EventVisibility.PLAYER_SCADA, "THRM-201",
            "Main Step-Up Transformer T1 top-oil temperature exceeded 90.0 C high threshold (91.4 C).",
            new Dictionary<string, string>
            {
                ["controllerModuleId"] = "SUB-001-RTU-XFMR",
                ["sensorId"] = "SUB-001-XFMR-OIL",
                ["readingDisplay"] = "91.4 C (crit >= 90.0)"
            }),
        TestEventFactory.Create("s2-warn", tick, EngineId.PLANT_BESS_GRID, "BES-001", "BESS_RACK_THERMAL_DELTA",
            AlarmSeverity.WARNING, EventVisibility.PLAYER_SCADA, "BESS-101",
            "BESS Rack 3 thermal delta +6.8 C above fleet mean during discharge."),
        TestEventFactory.Create("s2-adv", tick, EngineId.PLANT_BESS_GRID, "SUB-001", "ISO_CAPACITY_ADVISORY",
            AlarmSeverity.ADVISORY, EventVisibility.PLAYER_SCADA, "GRID-209",
            "Regional ISO advisory active: peak demand forecast +12 MW."),
        TestEventFactory.Create("s2-loto", tick, EngineId.TURBINE_SUBSYSTEMS, turbineId, "LOTO_REQUIRES_PARK_FIRST",
            AlarmSeverity.ADVISORY, EventVisibility.PLAYER_SCADA, "LOTO-202",
            "Lock-Out / Tag-Out interlock held prior to scheduled inspection.",
            new Dictionary<string, string> { ["isLoto"] = "true" }),
        TestEventFactory.Create("s2-info", tick, EngineId.WORK_FLEET_EMERGENCY, turbineId, "CREW_LOTO_REQUESTED",
            AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "LOTO-103",
            "Crew entered turbine zone under verified LOTO.")
    ];

    [Fact]
    public void MenuBar_HasEightTopMenus_ClockHidesTickOutsideDebug_AndThemePersists()
    {
        string tempSettings = Path.Combine(Path.GetTempPath(), $"wp-theme-test-{Guid.NewGuid():N}.json");
        try
        {
            var store = new UserSettingsStore(tempSettings);
            var doc = store.Load();
            Assert.Equal(UiThemeMode.GraphiteDark, doc.Appearance.Theme);
            doc.Appearance.Theme = UiThemeMode.WinCcLight;
            store.Save(doc);
            Assert.Equal(UiThemeMode.WinCcLight, store.Load().Appearance.Theme);

            WpfTestStaRunner.Run(() =>
            {
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                using var audio = new ScadaAudioService(enableDispatcherTimer: false, suppressAllPlayback: true, settingsStore: store);
                var session = CreateLiveSession(debugUi: false);
                var win = new MainWindow(session, enableDebugTags: false, audioService: audio)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Width = 1540,
                    Height = 880,
                    Left = -10000,
                    Top = -10000,
                    ShowInTaskbar = false
                };

                try
                {
                    win.Show();
                    win.UpdateLayout();

                    var menu = Assert.IsType<Menu>(win.FindName("WP_TOP_MENUBAR"));
                    var headers = menu.Items.OfType<MenuItem>().Select(m => m.Header?.ToString() ?? string.Empty).ToArray();
                    Assert.Equal(["_File", "_View", "_Plant", "_Operations", "_Turbines", "_Systems", "_Alarms", "_Help"], headers);

                    // BL-150 clinical clock format
                    var vm = Assert.IsType<ScadaMainViewModel>(win.DataContext);
                    Assert.DoesNotContain("(T+", vm.TickDisplay, StringComparison.Ordinal);
                    vm.SetDebugModeEnabled(true);
                    Assert.Contains("(T+", vm.TickDisplay, StringComparison.Ordinal);
                    vm.SetDebugModeEnabled(false);
                    Assert.DoesNotContain("(T+", vm.TickDisplay, StringComparison.Ordinal);

                    // BL-090 contextual hint fallback
                    string originalStatus = vm.LastCommandStatus;
                    vm.SetContextualHint("Open Dispatch & CMMS Ticketing");
                    Assert.Equal("Open Dispatch & CMMS Ticketing", vm.FooterStatusOrHintDisplay);
                    vm.SetContextualHint(null);
                    Assert.Equal(originalStatus, vm.FooterStatusOrHintDisplay);

                    // Theme switch updates ViewModel checked flags & palette
                    ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight, forceBroadcast: true);
                    Assert.True(vm.ThemeLightChecked);
                    Assert.False(vm.ThemeDarkChecked);
                    ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                    Assert.True(vm.ThemeDarkChecked);
                    Assert.False(vm.ThemeLightChecked);
                }
                finally
                {
                    ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                    win.Close();
                    session.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
            });
        }
        finally
        {
            if (File.Exists(tempSettings)) File.Delete(tempSettings);
        }
    }

    [Fact]
    public void StatusBarHintTracker_PrioritizesDisabledInterlock_AndResolvesPlayerTip()
    {
        WpfTestStaRunner.Run(() =>
        {
            var btn = new Button { IsEnabled = true, ToolTip = "Fallback tip" };
            DebugTag.SetPlayerTip(btn, "Player operational tip");
            Assert.Equal("Player operational tip", StatusBarHintTracker.ResolveHintFromElement(btn));

            btn.IsEnabled = false;
            btn.ToolTip = "Locked out: clear LOTO first.";
            Assert.Equal("Locked out: clear LOTO first.", StatusBarHintTracker.ResolveHintFromElement(btn));

            var rawTag = new Button { ToolTip = "[WP-TEST-BTN] internal tag" };
            Assert.Null(StatusBarHintTracker.ResolveHintFromElement(rawTag));
        });
    }

    [Fact]
    public void Stage2_PinnedDispatchAndEmergencyDeck_VisibleWithoutOverlap_AndCapturesDarkAndLight()
    {
        string? captureDir = Environment.GetEnvironmentVariable("WINDPARK_STAGE2_CAPTURE_DIR");

        WpfTestStaRunner.Run(() =>
        {
            ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
            using var audio = new ScadaAudioService(enableDispatcherTimer: false, suppressAllPlayback: true);
            var session = CreateLiveSession(debugUi: false);
            var win = new MainWindow(session, enableDebugTags: false, audioService: audio)
            {
                Width = 1540,
                Height = 880
            };

            try
            {
                var vm = Assert.IsType<ScadaMainViewModel>(win.DataContext);
                var baseSnap = session.CurrentSnapshot;
                string uid = baseSnap.TurbineFleet.Turbines[0].TurbineId;
                var samples = CreateSampleAlarms(baseSnap.Tick, uid);
                var richSnap = baseSnap with
                {
                    ActiveAlerts = samples.Where(static e => e.Channel == EventChannel.ALERT).ToList(),
                    ActiveMessages = samples.Where(static e => e.Channel == EventChannel.MESSAGE).ToList()
                };
                vm.ApplySnapshot(richSnap);
                // Rev 6 3-layer routing: 4 actionable alerts + 1 field message (WO-100).
                Assert.Equal(4, vm.ActiveAlarms.Count);
                Assert.Single(vm.ActiveMessages);
                Assert.Equal(1, vm.CritAlarmCount);
                Assert.Equal(1, vm.WarnAlarmCount);
                Assert.Equal(1, vm.AdvAlarmCount);
                Assert.Equal(1, vm.InfoAlarmCount);
                Assert.Equal(1, vm.LotoAlarmCount);
                vm.SelectedAlarm = vm.ActiveAlarms[0];

                void AssertPinnedDeckBounds(string label)
                {
                    var topBar = Assert.IsType<Border>(win.FindName("WP_TOP_BAR"));
                    var detailCard = Assert.IsType<Border>(win.FindName("WP_DETAIL_CARD"));
                    var heroCard = Assert.IsType<Border>(win.FindName("WP_PLANT_STATS_CARD"));
                    var turbineBlock = Assert.IsType<StackPanel>(win.FindName("WP_DETAIL_HEADER_BLOCK"));
                    var switchyardCard = Assert.IsType<Border>(win.FindName("WP_SYS_SWITCHYARD_CARD"));
                    var dispatchDeck = Assert.IsType<Border>(win.FindName("WP_WO_DISPATCH_CARD"));
                    var dispatchBtn = Assert.IsType<Button>(win.FindName("WP_WO_DISPATCH_BTN"));
                    var emg911Btn = Assert.IsType<Button>(win.FindName("WP_WO_EMERGENCY_911_BTN"));
                    var plantEmgBtn = Assert.IsType<Button>(win.FindName("WP_ACT_PLANT_EMERGENCY"));

                    Assert.Null(win.FindName("WP_ALARMS_MUTE_BTN"));

                    var deckBottom = dispatchDeck.TransformToAncestor(detailCard).Transform(new Point(0, dispatchDeck.ActualHeight)).Y;
                    Assert.True(deckBottom <= detailCard.ActualHeight + 1.0, $"[{label}] Dispatch deck clipped past bottom of WP_DETAIL_CARD.");
                    Assert.True(dispatchBtn.ActualHeight >= 34.0, $"[{label}] Dispatch button too short.");
                    Assert.True(emg911Btn.ActualHeight >= 28.0, $"[{label}] 911 button too short.");
                    Assert.Equal(176.0, plantEmgBtn.ActualWidth, 0.5);
                    Assert.Equal(28.0, plantEmgBtn.ActualHeight, 0.5);
                    Assert.True(topBar.IsAncestorOf(plantEmgBtn), $"[{label}] Plant Emergency must live in Row 1 top toolbar.");

                    double heroBottom = heroCard.TransformToAncestor(detailCard).Transform(new Point(0, heroCard.ActualHeight)).Y;
                    double selectedTop = turbineBlock.TransformToAncestor(detailCard).Transform(new Point(0, 0)).Y;
                    double switchyardTop = switchyardCard.TransformToAncestor(detailCard).Transform(new Point(0, 0)).Y;
                    double dispatchDeckTop = dispatchDeck.TransformToAncestor(detailCard).Transform(new Point(0, 0)).Y;

                    Assert.True(heroBottom <= selectedTop + 1.0, $"[{label}] Hero KPI section must be above Selected Turbine Details.");
                    Assert.True(selectedTop < switchyardTop, $"[{label}] Selected Turbine Details must be above Switchyard.");
                    Assert.True(switchyardTop < dispatchDeckTop || detailCard.ActualHeight <= 740.0, $"[{label}] Switchyard must be above pinned Dispatch deck.");

                    double dispatchRight = dispatchBtn.TransformToAncestor(dispatchDeck).Transform(new Point(dispatchBtn.ActualWidth, 0)).X;
                    double emg911Left = emg911Btn.TransformToAncestor(dispatchDeck).Transform(new Point(0, 0)).X;
                    Assert.True(dispatchRight <= emg911Left - 1.0, $"[{label}] Dispatch and 911 buttons overlap horizontally.");
                }

                string? Out(string name) => string.IsNullOrWhiteSpace(captureDir) ? null : Path.Combine(captureDir, name);

                // 1540x880 Graphite Dark
                var rtbDark = WpfVisualCaptureHelper.ShowAndCaptureWindow(win, Out("stage2-mainwindow-dark.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtbDark, "Stage 2 MainWindow Graphite Dark");
                AssertPinnedDeckBounds("1540x880 Dark");

                // 1540x880 WinCC Light
                ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight, forceBroadcast: true);
                vm.RefreshThemeProperties();
                var rtbLight = WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("stage2-mainwindow-light.png"));
                WpfVisualCaptureHelper.AssertLightScadaSurface(rtbLight, "Stage 2 MainWindow WinCC Light", minLightPixelRatio: 0.25);
                AssertPinnedDeckBounds("1540x880 Light");

                // 1260x720 minimum window size check
                win.Width = 1260;
                win.Height = 720;
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                vm.RefreshThemeProperties();
                WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("stage2-mainwindow-1260x720-dark.png"));
                AssertPinnedDeckBounds("1260x720 Dark");
            }
            finally
            {
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                win.Close();
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }
}
