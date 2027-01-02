using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI.Audio;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class FlatHmiStage3Tests
{
    private static SimulationSessionHost CreateLiveSession()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.6);
        var orch = new SimulationOrchestrator(42043UL, 1, world, [], enforceWallClockWatchdog: false);
        return new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId, debugUiEnabled: false);
    }

    private static List<EventEnvelope> CreateSampleAlarms(long tick, string turbineId) =>
    [
        TestEventFactory.Create("s3-crit", tick, EngineId.PLANT_BESS_GRID, "SUB-001", "XFMR_TOP_OIL_HIGH",
            AlarmSeverity.CRITICAL, EventVisibility.PLAYER_SCADA, "THRM-201",
            "Main Step-Up Transformer T1 top-oil temperature exceeded 90.0 C high threshold (91.4 C).",
            new Dictionary<string, string>
            {
                ["controllerModuleId"] = "SUB-001-RTU-XFMR",
                ["sensorId"] = "SUB-001-XFMR-OIL",
                ["readingDisplay"] = "91.4 C (crit >= 90.0)"
            }),
        TestEventFactory.Create("s3-warn", tick, EngineId.PLANT_BESS_GRID, "BES-001", "BESS_RACK_THERMAL_DELTA",
            AlarmSeverity.WARNING, EventVisibility.PLAYER_SCADA, "BESS-101",
            "BESS Rack 3 thermal delta +6.8 C above fleet mean during discharge."),
        TestEventFactory.Create("s3-adv", tick, EngineId.PLANT_BESS_GRID, "SUB-001", "ISO_CAPACITY_ADVISORY",
            AlarmSeverity.ADVISORY, EventVisibility.PLAYER_SCADA, "GRID-209",
            "Regional ISO advisory active: peak demand forecast +12 MW."),
        TestEventFactory.Create("s3-loto", tick, EngineId.TURBINE_SUBSYSTEMS, turbineId, "TURBINE_LOTO_ENGAGED",
            AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "LOTO-101",
            "Lock-Out / Tag-Out permit verified prior to scheduled inspection.",
            new Dictionary<string, string> { ["isLoto"] = "true" })
    ];

    private static List<string> CollectLeafHeaders(MenuItem root)
    {
        var list = new List<string>();
        foreach (var item in root.Items)
        {
            if (item is MenuItem mi)
            {
                if (mi.Items.Count > 0)
                {
                    list.AddRange(CollectLeafHeaders(mi));
                }
                else if (mi.Header is string s)
                {
                    list.Add(s);
                }
            }
        }
        return list;
    }

    [Fact]
    public void Stage3_RightPanelOrdering_MenuConsolidation_SelectionDots_AndMuteRemoval()
    {
        WpfTestStaRunner.Run(() =>
        {
            ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
            using var audio = new ScadaAudioService(enableDispatcherTimer: false, suppressAllPlayback: true);
            var session = CreateLiveSession();
            var win = new MainWindow(session, enableDebugTags: false, audioService: audio)
            {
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

                var vm = Assert.IsType<ScadaMainViewModel>(win.DataContext);

                // Rev 6: Left rail = WP_TABS_CARD (304px), Center bottom = WP_ALARMS_PANEL, Right rail = WP_DETAIL_CARD (452px)
                var tabsCard = Assert.IsType<Border>(win.FindName("WP_TABS_CARD"));
                var alarmsPanel = Assert.IsType<Border>(win.FindName("WP_ALARMS_PANEL"));
                var detailCard = Assert.IsType<Border>(win.FindName("WP_DETAIL_CARD"));
                Assert.True(tabsCard.ActualWidth >= 300.0, $"Expected left rail >= 300px, got {tabsCard.ActualWidth}");
                Assert.True(alarmsPanel.ActualWidth >= 480.0, $"Expected center Alerts Browser >= 480px, got {alarmsPanel.ActualWidth}");
                Assert.True(detailCard.ActualWidth >= 408.0, $"Expected right rail >= 408px, got {detailCard.ActualWidth}");

                // Tweak #2: Mute button removed from left rail, active state lives in Alarms menu
                Assert.Null(win.FindName("WP_ALARMS_MUTE_BTN"));
                var muteMenuItem = Assert.IsType<MenuItem>(win.FindName("WP_MENU_ALARMS_MUTE"));
                Assert.False(muteMenuItem.IsChecked);
                vm.ToggleAudioMuteCommand.Execute(null);
                Assert.True(vm.IsAudioMuted);
                Assert.True(muteMenuItem.IsChecked);
                vm.ToggleAudioMuteCommand.Execute(null);
                Assert.False(muteMenuItem.IsChecked);

                // Rev 6: Fixed 176px Plant Emergency in top toolbar; Right-panel vertical ordering preserved
                var topBar = Assert.IsType<Border>(win.FindName("WP_TOP_BAR"));
                var plantEmgBtn = Assert.IsType<Button>(win.FindName("WP_ACT_PLANT_EMERGENCY"));
                var turbineBlock = Assert.IsType<StackPanel>(win.FindName("WP_DETAIL_HEADER_BLOCK"));
                var switchyardCard = Assert.IsType<Border>(win.FindName("WP_SYS_SWITCHYARD_CARD"));
                var dispatchDeck = Assert.IsType<Border>(win.FindName("WP_WO_DISPATCH_CARD"));
                var dispatchBtn = Assert.IsType<Button>(win.FindName("WP_WO_DISPATCH_BTN"));
                var emg911Btn = Assert.IsType<Button>(win.FindName("WP_WO_EMERGENCY_911_BTN"));

                Assert.True(topBar.IsAncestorOf(plantEmgBtn));
                Assert.Equal(176.0, plantEmgBtn.ActualWidth, 0.5);
                double turbineY = turbineBlock.TransformToAncestor(detailCard).Transform(new Point(0, 0)).Y;
                double switchyardY = switchyardCard.TransformToAncestor(detailCard).Transform(new Point(0, 0)).Y;
                double dispatchDeckY = dispatchDeck.TransformToAncestor(detailCard).Transform(new Point(0, 0)).Y;
                double dispatchBtnX = dispatchBtn.TransformToAncestor(detailCard).Transform(new Point(0, 0)).X;
                double dispatchBtnY = dispatchBtn.TransformToAncestor(detailCard).Transform(new Point(0, 0)).Y;
                double emg911X = emg911Btn.TransformToAncestor(detailCard).Transform(new Point(0, 0)).X;
                double emg911Y = emg911Btn.TransformToAncestor(detailCard).Transform(new Point(0, 0)).Y;

                Assert.True(turbineY < switchyardY);
                Assert.True(switchyardY < dispatchDeckY);
                Assert.True(dispatchBtnX < emg911X, "Rev 6 places Dispatch left of compact 911 button.");
                Assert.Equal(dispatchBtnY, emg911Y, 1.5);
                Assert.Equal(68.0, emg911Btn.ActualWidth, 1.0);
                Assert.Equal("911", emg911Btn.Content?.ToString());
                Assert.DoesNotContain("Ctrl+D", dispatchBtn.Content?.ToString() ?? string.Empty, StringComparison.OrdinalIgnoreCase);

                // Tweak #5 & #8: All 10 view jumpers + Pop-Outs submenu live under View, not duplicated elsewhere
                var menu = Assert.IsType<Menu>(win.FindName("WP_TOP_MENUBAR"));
                var topMenus = menu.Items.OfType<MenuItem>().ToDictionary(m => m.Header?.ToString() ?? string.Empty);

                var viewLeaves = CollectLeafHeaders(topMenus["_View"]);
                string[] requiredViews =
                [
                    "Site Overview",
                    "Plant & Grid Mimic",
                    "Grid Market & Forecast",
                    "Turbine Matrix",
                    "SCADA Sensors Directory",
                    "Operator Watchlist",
                    "Operational Log",
                    "Work Orders Queue",
                    "Inspections Tracker",
                    "Alarms History"
                ];
                foreach (string v in requiredViews)
                {
                    Assert.Contains(v, viewLeaves);
                }

                var popoutsMenu = Assert.IsType<MenuItem>(win.FindName("WP_MENU_VIEW_POPOUTS"));
                Assert.Equal("Pop-Outs", popoutsMenu.Header?.ToString());
                Assert.Contains("Plant & Grid Mimic Wallboard...", CollectLeafHeaders(popoutsMenu));

                string[] tabOnlyLabels =
                [
                    "Turbine Matrix",
                    "SCADA Sensors Directory",
                    "Operator Watchlist",
                    "Operational Log",
                    "Work Orders Queue",
                    "Inspections Tracker",
                    "Alarms History"
                ];
                foreach (string key in new[] { "_Operations", "_Turbines", "_Systems", "_Alarms" })
                {
                    var leaves = CollectLeafHeaders(topMenus[key]);
                    foreach (string lbl in tabOnlyLabels)
                    {
                        Assert.DoesNotContain(lbl, leaves);
                    }
                }

                // Tweak #7: Selection dots update dynamically on tab & wake mode changes
                var siteOverviewMi = Assert.IsType<MenuItem>(win.FindName("WP_MENU_VIEW_SITE_OVERVIEW"));
                var plantMimicMi = Assert.IsType<MenuItem>(win.FindName("WP_MENU_VIEW_PLANT_MIMIC"));
                var sensorsMi = Assert.IsType<MenuItem>(win.FindName("WP_MENU_VIEW_SENSORS"));
                var wakeAllMi = Assert.IsType<MenuItem>(win.FindName("WP_MENU_WAKE_ALL"));
                var wakeSelMi = Assert.IsType<MenuItem>(win.FindName("WP_MENU_WAKE_SELECTED"));

                Assert.True(siteOverviewMi.IsChecked);
                Assert.False(plantMimicMi.IsChecked);
                Assert.True(wakeAllMi.IsChecked);
                Assert.False(wakeSelMi.IsChecked);

                win.SelectMapTabByIndex(1);
                win.SelectOperationalTabByIndex(1);
                Assert.False(siteOverviewMi.IsChecked);
                Assert.True(plantMimicMi.IsChecked);
                Assert.True(sensorsMi.IsChecked);

                var wakeBtn = Assert.IsType<Button>(win.FindName("WP_MAP_WAKE_TOGGLE"));
                wakeBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.False(wakeAllMi.IsChecked);
                Assert.True(wakeSelMi.IsChecked);
            }
            finally
            {
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                win.Close();
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }

    [Fact]
    public void Stage3_WakeMapRotorBladeLines_ScaleWithRotorDiameter_AndStickyNotePopOutWorks()
    {
        WpfTestStaRunner.Run(() =>
        {
            ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
            using var audio = new ScadaAudioService(enableDispatcherTimer: false, suppressAllPlayback: true);
            var session = CreateLiveSession();
            var win = new MainWindow(session, enableDebugTags: true, audioService: audio)
            {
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

                var vm = Assert.IsType<ScadaMainViewModel>(win.DataContext);
                var baseSnap = session.CurrentSnapshot;
                var turbines = baseSnap.TurbineFleet.Turbines.ToList();
                Assert.True(turbines.Count >= 2);

                string smallId = turbines[0].TurbineId;
                string largeId = turbines[1].TurbineId;
                turbines[0] = turbines[0] with { RotorDiameterM = 90.0 };
                turbines[1] = turbines[1] with { RotorDiameterM = 162.0 };

                var sampleAlerts = CreateSampleAlarms(baseSnap.Tick, smallId)
                    .Where(static e => e.Channel == EventChannel.ALERT)
                    .ToList();
                var snapWithBlades = baseSnap with
                {
                    TurbineFleet = baseSnap.TurbineFleet with { Turbines = turbines },
                    ActiveAlerts = sampleAlerts
                };
                var applyCoalesced = typeof(MainWindow).GetMethod("ApplyCoalescedSnapshot", BindingFlags.Instance | BindingFlags.NonPublic)!;
                applyCoalesced.Invoke(win, [snapWithBlades]);
                win.SelectMapTabByIndex(0);
                win.SelectOperationalTabByIndex(0);
                vm.SelectTurbineById(smallId);
                vm.SelectedAlarm = vm.ActiveAlarms[0];
                win.UpdateLayout();

                var canvas = Assert.IsType<Canvas>(win.FindName("SiteWakeCanvas"));
                Line? smallBlade = null;
                Line? largeBlade = null;
                foreach (var line in canvas.Children.OfType<Line>())
                {
                    string tip = line.ToolTip?.ToString() ?? string.Empty;
                    if (tip.Contains($"Rotor Span for {smallId}:", StringComparison.Ordinal))
                    {
                        smallBlade = line;
                    }
                    else if (tip.Contains($"Rotor Span for {largeId}:", StringComparison.Ordinal))
                    {
                        largeBlade = line;
                    }
                }

                Assert.NotNull(smallBlade);
                Assert.NotNull(largeBlade);

                double lenSmall = Math.Sqrt(Math.Pow(smallBlade!.X2 - smallBlade.X1, 2) + Math.Pow(smallBlade.Y2 - smallBlade.Y1, 2));
                double lenLarge = Math.Sqrt(Math.Pow(largeBlade!.X2 - largeBlade.X1, 2) + Math.Pow(largeBlade.Y2 - largeBlade.Y1, 2));
                Assert.True(lenLarge > lenSmall + 2.0, $"Expected 162m blade ({lenLarge:F1}px) > 90m blade ({lenSmall:F1}px).");

                // Tweak #10: Detachable alert sticky-note pop-out lifecycle
                Assert.NotNull(vm.SelectedAlarm);
                var note1 = win.PopOutAlarmStickyNote(vm.SelectedAlarm);
                Assert.NotNull(note1);
                Assert.True(note1!.IsLoaded);
                Assert.True(note1.IsAlarmStillActive);
                Assert.Single(win.OpenAlarmStickyNotes);

                // Deduplicate when detaching the same alert again
                var note2 = win.PopOutAlarmStickyNote(vm.SelectedAlarm);
                Assert.Same(note1, note2);
                Assert.Single(win.OpenAlarmStickyNotes);

                note1.MemoText = "Check cooling pumps on next round.";
                Assert.Equal("Check cooling pumps on next round.", note1.MemoText);

                // Live cleared state when alarm leaves active list
                note1.RefreshFromSnapshot(snapWithBlades with { ActiveAlerts = [] });
                Assert.False(note1.IsAlarmStillActive);

                // Closes cleanly on CloseAllStressChildWindows
                win.CloseAllStressChildWindows();
                Assert.Empty(win.OpenAlarmStickyNotes);
            }
            finally
            {
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                win.Close();
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }

    [Fact]
    public void Stage3_DualThemeCenterWorkspaceAndCanvases_PassSurfaceAudits_AndCapturePngs()
    {
        string? captureDir = Environment.GetEnvironmentVariable("WINDPARK_STAGE3_CAPTURE_DIR");
        string? Out(string name) => string.IsNullOrWhiteSpace(captureDir) ? null : System.IO.Path.Combine(captureDir, name);

        WpfTestStaRunner.Run(() =>
        {
            ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
            using var audio = new ScadaAudioService(enableDispatcherTimer: false, suppressAllPlayback: true);
            var session = CreateLiveSession();
            var win = new MainWindow(session, enableDebugTags: false, audioService: audio)
            {
                Width = 1540,
                Height = 880
            };

            try
            {
                var vm = Assert.IsType<ScadaMainViewModel>(win.DataContext);
                var baseSnap = session.CurrentSnapshot;
                var turbines = baseSnap.TurbineFleet.Turbines.ToList();
                if (turbines.Count >= 2)
                {
                    turbines[0] = turbines[0] with { RotorDiameterM = 92.0 };
                    turbines[1] = turbines[1] with { RotorDiameterM = 162.0 };
                }
                var sampleForecast = Enumerable.Range(0, 24)
                    .Select(h =>
                    {
                        double price = 14.0 + (34.0 * Math.Sin((h - 5) * Math.PI / 12.0));
                        return new MarketForecastSlot(
                            HourOffset: h,
                            HourOfDay: (6 + h) % 24,
                            ForecastWindAvailableMw: 12.0 + (4.0 * Math.Cos(h * Math.PI / 10.0)),
                            ForecastDemandMw: 10.0 + (6.0 * Math.Sin((h - 4) * Math.PI / 12.0)),
                            ForecastMaxExportMw: 18.0,
                            ForecastSpotPriceUsdPerMwh: price,
                            ProjectedBessSocPct: Math.Clamp(52.0 + (18.0 * Math.Sin(h * Math.PI / 11.0)), 15.0, 95.0),
                            IsGoodMaintenanceWindow: h is >= 1 and <= 4,
                            ExpectedCurtailmentCause: price < 0.0 ? CurtailmentCause.ECONOMIC_FLOOR : CurtailmentCause.NONE);
                    })
                    .ToList();
                var richSnap = baseSnap with
                {
                    TurbineFleet = baseSnap.TurbineFleet with { Turbines = turbines },
                    PlantBessGrid = baseSnap.PlantBessGrid with { Forecast24h = sampleForecast },
                    ActiveAlerts = CreateSampleAlarms(baseSnap.Tick, turbines[0].TurbineId)
                        .Where(static e => e.Channel == EventChannel.ALERT)
                        .ToList()
                };
                vm.ApplySnapshot(richSnap);
                vm.SelectedAlarm = vm.ActiveAlarms[0];

                // 1. Site Overview + Turbine Matrix (Dark & Light)
                win.SelectMapTabByIndex(0);
                win.SelectOperationalTabByIndex(0);
                var rtbOverviewDark = WpfVisualCaptureHelper.ShowAndCaptureWindow(win, Out("stage3-overview-dark.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtbOverviewDark, "Stage 3 Overview Dark");

                ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight, forceBroadcast: true);
                vm.RefreshThemeProperties();
                win.SelectMapTabByIndex(0);
                win.SelectOperationalTabByIndex(0);
                vm.SelectTurbineById(turbines[1].TurbineId);
                vm.SelectTurbineById(turbines[0].TurbineId);
                var rtbOverviewLight = WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("stage3-overview-light.png"));
                WpfVisualCaptureHelper.AssertLightScadaSurface(rtbOverviewLight, "Stage 3 Overview Light", minLightPixelRatio: 0.55);

                // 2. Plant & Grid Mimic + Sensors (Dark & Light)
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                vm.RefreshThemeProperties();
                win.SelectMapTabByIndex(1);
                win.SelectOperationalTabByIndex(1);
                var rtbMimicDark = WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("stage3-mimic-dark.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtbMimicDark, "Stage 3 Mimic Dark");

                ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight, forceBroadcast: true);
                vm.RefreshThemeProperties();
                win.SelectMapTabByIndex(1);
                win.SelectOperationalTabByIndex(1);
                var rtbMimicLight = WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("stage3-mimic-light.png"));
                WpfVisualCaptureHelper.AssertLightScadaSurface(rtbMimicLight, "Stage 3 Mimic Light", minLightPixelRatio: 0.55);

                // 3. Grid Market & Forecast + Work Orders (Dark & Light)
                var forecastRenderer = new WindPark.UI.Rendering.GridForecastChartRenderer();
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                vm.RefreshThemeProperties();
                win.SelectMapTabByIndex(2);
                win.SelectOperationalTabByIndex(4);
                WpfVisualCaptureHelper.PumpLayoutAndRender(win);
                forecastRenderer.Render(Assert.IsType<Canvas>(win.FindName("MarketForecastCanvas")), richSnap);
                var rtbForecastDark = WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("stage3-forecast-dark.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtbForecastDark, "Stage 3 Forecast Dark");

                ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight, forceBroadcast: true);
                vm.RefreshThemeProperties();
                win.SelectMapTabByIndex(2);
                win.SelectOperationalTabByIndex(4);
                WpfVisualCaptureHelper.PumpLayoutAndRender(win);
                forecastRenderer.Render(Assert.IsType<Canvas>(win.FindName("MarketForecastCanvas")), richSnap);
                var rtbForecastLight = WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("stage3-forecast-light.png"));
                WpfVisualCaptureHelper.AssertLightScadaSurface(rtbForecastLight, "Stage 3 Forecast Light", minLightPixelRatio: 0.55);

                // 4. Detached Alarm Sticky Note (Dark & Light)
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                vm.RefreshThemeProperties();
                var note = win.PopOutAlarmStickyNote(vm.ActiveAlarms[0]);
                Assert.NotNull(note);
                note!.MemoText = "Dispatch tech to verify T1 cooling fans.";
                note.RefreshFromSnapshot(richSnap);
                var rtbNoteDark = WpfVisualCaptureHelper.ShowAndCaptureWindow(note, Out("stage3-stickynote-dark.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtbNoteDark, "Stage 3 Sticky Note Dark");

                ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight, forceBroadcast: true);
                note.RefreshFromSnapshot(richSnap);
                var rtbNoteLight = WpfVisualCaptureHelper.CaptureRenderedWindow(note, Out("stage3-stickynote-light.png"));
                WpfVisualCaptureHelper.AssertLightScadaSurface(rtbNoteLight, "Stage 3 Sticky Note Light", minLightPixelRatio: 0.55);

                // 5. _View dropdown menu popup (Dark & Light)
                static void CaptureViewMenuPopup(MainWindow w, string? pngPath)
                {
                    var menu = Assert.IsType<Menu>(w.FindName("WP_TOP_MENUBAR"));
                    var viewMenu = menu.Items.OfType<MenuItem>().First(m => (m.Header?.ToString() ?? string.Empty) == "_View");
                    viewMenu.IsSubmenuOpen = true;
                    WpfVisualCaptureHelper.PumpLayoutAndRender(w);
                    if (!string.IsNullOrWhiteSpace(pngPath))
                    {
                        var popup = viewMenu.Template?.FindName("PART_Popup", viewMenu) as System.Windows.Controls.Primitives.Popup;
                        if (popup?.Child is FrameworkElement child)
                        {
                            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                            child.Arrange(new Rect(new Point(0, 0), child.DesiredSize));
                            child.UpdateLayout();
                            int pw = Math.Max(1, (int)Math.Ceiling(child.ActualWidth > 0 ? child.ActualWidth : child.DesiredSize.Width));
                            int ph = Math.Max(1, (int)Math.Ceiling(child.ActualHeight > 0 ? child.ActualHeight : child.DesiredSize.Height));
                            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
                            rtb.Render(child);
                            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                            using var fs = File.Create(pngPath);
                            enc.Save(fs);
                        }
                    }
                    viewMenu.IsSubmenuOpen = false;
                }

                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                vm.RefreshThemeProperties();
                CaptureViewMenuPopup(win, Out("stage3-viewmenu-dark.png"));

                ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight, forceBroadcast: true);
                vm.RefreshThemeProperties();
                CaptureViewMenuPopup(win, Out("stage3-viewmenu-light.png"));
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
