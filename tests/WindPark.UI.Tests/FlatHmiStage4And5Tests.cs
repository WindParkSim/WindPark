using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI.Audio;
using WindPark.UI.Controls;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class FlatHmiStage4And5Tests
{
    private static SimulationSessionHost CreateLiveSession()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.6);
        var orch = new SimulationOrchestrator(42044UL, 1, world, [], enforceWallClockWatchdog: false);
        return new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId, debugUiEnabled: false);
    }

    private static List<EventEnvelope> CreateMixedAlarms(long tick, string turbineId) =>
    [
        TestEventFactory.Create("p2-crit", tick, EngineId.PLANT_BESS_GRID, "SUB-001", "XFMR_TOP_OIL_HIGH",
            AlarmSeverity.CRITICAL, EventVisibility.PLAYER_SCADA, "THRM-201",
            "Main Step-Up Transformer T1 top-oil temperature exceeded 90.0 C high threshold (91.4 C).",
            new Dictionary<string, string>
            {
                ["controllerModuleId"] = "SUB-001-RTU-XFMR",
                ["sensorId"] = "SUB-001-XFMR-OIL",
                ["readingDisplay"] = "91.4 C (crit >= 90.0)"
            }),
        TestEventFactory.Create("p2-warn", tick, EngineId.PLANT_BESS_GRID, "BES-001", "BESS_RACK_THERMAL_DELTA",
            AlarmSeverity.WARNING, EventVisibility.PLAYER_SCADA, "BESS-101",
            "BESS Rack 3 thermal delta +6.8 C above fleet mean during discharge."),
        TestEventFactory.Create("p2-adv", tick, EngineId.PLANT_BESS_GRID, "SUB-001", "ISO_CAPACITY_ADVISORY",
            AlarmSeverity.ADVISORY, EventVisibility.PLAYER_SCADA, "GRID-209",
            "Regional ISO advisory active: peak demand forecast +12 MW."),
        TestEventFactory.Create("p2-info", tick, EngineId.WEATHER_SITE, "SITE", "MET_REFRESH",
            AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "WX-101",
            "Regional meteorological station feed updated."),
        TestEventFactory.Create("p2-loto", tick, EngineId.TURBINE_SUBSYSTEMS, turbineId, "LOTO_REQUIRES_PARK_FIRST",
            AlarmSeverity.ADVISORY, EventVisibility.PLAYER_SCADA, "LOTO-202",
            "Lock-Out / Tag-Out interlock held prior to scheduled inspection.",
            new Dictionary<string, string> { ["isLoto"] = "true" })
    ];

    [Fact]
    public void Playtest2_TangentBladePlane_YawAndUntwist_NoStem_AndEnlargedCompass()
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

                var baseSnap = session.CurrentSnapshot;
                var turbines = baseSnap.TurbineFleet.Turbines.ToList();
                Assert.True(turbines.Count >= 3);

                string northId = turbines[0].TurbineId;
                string eastId = turbines[1].TurbineId;
                string untwistId = turbines[2].TurbineId;

                turbines[0] = turbines[0] with
                {
                    Telemetry = turbines[0].SafeTelemetry with { YawAngleDeg = 0.0, CableTwistTurns = 0.0 }
                };
                turbines[1] = turbines[1] with
                {
                    Telemetry = turbines[1].SafeTelemetry with { YawAngleDeg = 90.0, CableTwistTurns = 0.0 }
                };
                turbines[2] = turbines[2] with
                {
                    OperationalState = TurbineOperationalState.YAW_CABLE_UNTWIST,
                    Telemetry = turbines[2].SafeTelemetry with { YawAngleDeg = 90.0, CableTwistTurns = 0.25 }
                };

                Assert.Equal(0.0, MainWindow.ComputeTurbineMapHeadingDeg(turbines[0], 240.0), 1);
                Assert.Equal(90.0, MainWindow.ComputeTurbineMapHeadingDeg(turbines[1], 240.0), 1);
                Assert.Equal(90.0, MainWindow.ComputeTurbineMapHeadingDeg(turbines[2], 240.0), 1);

                var applyCoalesced = typeof(MainWindow).GetMethod("ApplyCoalescedSnapshot", BindingFlags.Instance | BindingFlags.NonPublic)!;
                applyCoalesced.Invoke(win, [baseSnap with { TurbineFleet = baseSnap.TurbineFleet with { Turbines = turbines } }]);
                win.UpdateLayout();

                var canvas = Assert.IsType<Canvas>(win.FindName("SiteWakeCanvas"));
                Line? FindBlade(string id) => canvas.Children.OfType<Line>()
                    .FirstOrDefault(l => (l.ToolTip?.ToString() ?? string.Empty).Contains($"Rotor Span for {id}:", StringComparison.Ordinal));
                Ellipse? FindNode(string id) => canvas.Children.OfType<Ellipse>()
                    .FirstOrDefault(e => (e.ToolTip?.ToString() ?? string.Empty).Contains($"Turbine {id} ", StringComparison.Ordinal));

                var nBlade = FindBlade(northId);
                var eBlade = FindBlade(eastId);
                var nNode = FindNode(northId);
                var eNode = FindNode(eastId);
                Assert.NotNull(nBlade);
                Assert.NotNull(eBlade);
                Assert.NotNull(nNode);
                Assert.NotNull(eNode);

                // North-facing rotor plane is horizontal (Y1 == Y2) and sits just north of node top edge.
                Assert.True(Math.Abs(nBlade!.Y1 - nBlade.Y2) < 0.1, $"Expected horizontal North blade, got dY={Math.Abs(nBlade.Y1 - nBlade.Y2):F2}");
                double nNodeCenterY = Canvas.GetTop(nNode!) + (nNode!.Height * 0.5);
                Assert.True(nBlade.Y1 < nNodeCenterY - (nNode.Height * 0.5));

                // East-facing rotor plane is vertical (X1 == X2) and sits just east of node right edge.
                Assert.True(Math.Abs(eBlade!.X1 - eBlade.X2) < 0.1, $"Expected vertical East blade, got dX={Math.Abs(eBlade.X1 - eBlade.X2):F2}");
                double eNodeCenterX = Canvas.GetLeft(eNode!) + (eNode!.Width * 0.5);
                Assert.True(eBlade.X1 > eNodeCenterX + (eNode.Width * 0.5));

                // Zero hubCap dots (3.6px ellipses) and zero short stem lines (1.6px thickness)
                Assert.DoesNotContain(canvas.Children.OfType<Ellipse>(), el => Math.Abs(el.Width - 3.6) < 0.1);
                Assert.DoesNotContain(canvas.Children.OfType<Line>(), l => Math.Abs(l.StrokeThickness - 1.6) < 0.05);

                // Assert: Enlarged 62x62 wind compass positioned strictly BELOW wind readout (>= 14px)
                var compass = canvas.Children.OfType<Ellipse>()
                    .FirstOrDefault(el => (el.ToolTip?.ToString() ?? string.Empty).Contains("Wind Flow Direction:", StringComparison.Ordinal));
                var readout = canvas.Children.OfType<Border>()
                    .FirstOrDefault(b => (b.ToolTip?.ToString() ?? string.Empty).Contains("Average Fleet Wind Speed", StringComparison.Ordinal));
                Assert.NotNull(compass);
                Assert.NotNull(readout);
                Assert.Equal(62.0, compass!.Width);
                Assert.Equal(62.0, compass.Height);
                Assert.True(Canvas.GetTop(readout!) < Canvas.GetTop(compass),
                    $"Expected wind readout above compass, got readoutTop={Canvas.GetTop(readout):F1}, compassTop={Canvas.GetTop(compass):F1}");
                var readoutText = Assert.IsType<TextBlock>(readout.Child);
                Assert.True(readoutText.FontSize >= 14.0, $"Expected readout FontSize >= 14, got {readoutText.FontSize}");

                // Assert: Selecting vs deselecting turbine keeps blade plane coordinates and color identical (0.00px shift)
                var bladeBefore = FindBlade(northId)!;
                double bx1 = bladeBefore.X1, by1 = bladeBefore.Y1, bx2 = bladeBefore.X2, by2 = bladeBefore.Y2;
                Brush brushBefore = bladeBefore.Stroke;

                var vm = Assert.IsType<ScadaMainViewModel>(win.DataContext);
                vm.SelectTurbineById(northId);
                applyCoalesced.Invoke(win, [baseSnap with { TurbineFleet = baseSnap.TurbineFleet with { Turbines = turbines } }]);
                win.UpdateLayout();

                var bladeAfter = FindBlade(northId)!;
                Assert.Equal(bx1, bladeAfter.X1, 3);
                Assert.Equal(by1, bladeAfter.Y1, 3);
                Assert.Equal(bx2, bladeAfter.X2, 3);
                Assert.Equal(by2, bladeAfter.Y2, 3);
                Assert.Same(brushBefore, bladeAfter.Stroke);

                // Outer 24x24 selection halo ring exists without enlarging inner 17x17 node
                var halo = canvas.Children.OfType<Ellipse>().FirstOrDefault(el => Math.Abs(el.Width - 24.0) < 0.1 && Math.Abs(el.Height - 24.0) < 0.1);
                var nNodeSelected = FindNode(northId)!;
                Assert.NotNull(halo);
                Assert.Equal(17.0, nNodeSelected.Width, 1);

                // Assert: Right rail widened to 452px (col 4 with 2 splitters), scaled clock >= 13.5px, and full-span weather register
                var split = Assert.IsType<Grid>(win.FindName("WP_MAIN_SPLIT"));
                Assert.Equal(452.0, split.ColumnDefinitions[4].Width.Value, 1);
                var topTick = Assert.IsType<TextBlock>(win.FindName("WP_TOP_TICK"));
                Assert.True(topTick.FontSize >= 13.5, $"Expected WP_TOP_TICK FontSize >= 13.5, got {topTick.FontSize}");
                var topKpisFrame = Assert.IsType<Border>(win.FindName("WP_TOP_KPIS_FRAME"));
                Assert.Equal(1, Grid.GetColumn(topKpisFrame));
                Assert.Equal(HorizontalAlignment.Stretch, topKpisFrame.HorizontalAlignment);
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
    public void Playtest2_AlarmCounterMultiSelect_HistoryPopOut_AndStickyNoteCollapsibleMemo()
    {
        string? captureDir = Environment.GetEnvironmentVariable("WINDPARK_STAGE45_CAPTURE_DIR");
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
                var tur0 = baseSnap.TurbineFleet.Turbines[0];
                var alarms = CreateMixedAlarms(baseSnap.Tick, tur0.TurbineId);
                var activeAlerts = alarms.Where(static e => e.Channel == EventChannel.ALERT).ToList();
                var acked = new List<EventEnvelope>
                {
                    alarms[0] with { SequenceId = 9002, InboxState = EventInboxState.SHELVED, LastUpdatedTick = baseSnap.Tick },
                    alarms[1] with { SequenceId = 9001, InboxState = EventInboxState.SHELVED, LastUpdatedTick = baseSnap.Tick }
                };
                var richSnap = baseSnap with
                {
                    HistoryVersion = baseSnap.HistoryVersion + 1,
                    ActiveAlerts = activeAlerts,
                    MasterHistory = acked
                };

                var applyCoalesced = typeof(MainWindow).GetMethod("ApplyCoalescedSnapshot", BindingFlags.Instance | BindingFlags.NonPublic)!;
                applyCoalesced.Invoke(win, [richSnap]);
                WpfVisualCaptureHelper.ShowAndCaptureWindow(win);

                // Rev 6: 4 actionable alerts in ALERTS (WX-101 routes to OpsLogOnly)
                Assert.Equal(4, vm.ActiveAlarmsView.Cast<object>().Count());

                // Multi-select union filtering: CRIT -> 1, CRIT + WARN -> 2, clear -> 4
                vm.ToggleAlarmBucketFilterCommand.Execute("CRIT");
                Assert.True(vm.IsCritAlarmFilterActive);
                Assert.Single(vm.ActiveAlarmsView.Cast<object>());

                vm.ToggleAlarmBucketFilterCommand.Execute("WARN");
                Assert.True(vm.IsWarnAlarmFilterActive);
                Assert.Equal(2, vm.ActiveAlarmsView.Cast<object>().Count());

                // Counters still show total active counts across all buckets
                Assert.Equal(1, vm.CritAlarmCount);
                Assert.Equal(1, vm.WarnAlarmCount);
                Assert.Equal(1, vm.AdvAlarmCount);
                Assert.Equal(0, vm.InfoAlarmCount);
                Assert.Equal(1, vm.LotoAlarmCount);

                // Capture MainWindow (Dark) with CRIT + WARN outlines active and Alarms History tab visible
                win.SelectOperationalTabByIndex(6);
                win.UpdateLayout();
                if (!string.IsNullOrWhiteSpace(captureDir))
                {
                    WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("p2-mainwindow-filters-history-dark.png"));
                    ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight, forceBroadcast: true);
                    WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("p2-mainwindow-filters-history-light.png"));
                    ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                }

                // Return to ALERTS before toggling both filters off -> shows all 4 alerts
                vm.ActiveBrowserTab = ScadaAlertsBrowserTab.Alerts;
                vm.ToggleAlarmBucketFilterCommand.Execute("CRIT");
                vm.ToggleAlarmBucketFilterCommand.Execute("WARN");
                Assert.False(vm.HasAlarmBucketFilter);
                Assert.Equal(4, vm.ActiveAlarmsView.Cast<object>().Count());

                // Historical alarm sticky-note pop-out button present and works
                var histItem = vm.AcknowledgedAlarms[0];
                Assert.NotNull(histItem.RawEvent);
                var note = win.PopOutAlarmStickyNote(histItem.RawEvent, histItem.AlarmCode);
                Assert.NotNull(note);
                try
                {
                    var sevBar = Assert.IsType<Rectangle>(note!.FindName("WP_STICKY_SEV_BAR"));
                    var memoBox = Assert.IsType<TextBox>(note.FindName("WP_STICKY_MEMO_BOX"));
                    var memoArrowRotate = Assert.IsType<RotateTransform>(note.FindName("WP_STICKY_MEMO_ARROW_ROTATE"));
                    var stickySummary = Assert.IsType<TextBlock>(note.FindName("WP_STICKY_SUMMARY"));

                    Assert.True(note.AllowsTransparency);
                    Assert.Equal(WindowStyle.None, note.WindowStyle);
                    Assert.True(stickySummary.FontSize >= 13.0);
                    Assert.Equal(4.0, sevBar.Height);
                    Assert.Equal(0, Grid.GetRow(sevBar));
                    Assert.False(note.IsMemoExpanded);
                    Assert.Equal(Visibility.Collapsed, memoBox.Visibility);
                    Assert.Equal(0.0, memoArrowRotate.Angle);

                    if (!string.IsNullOrWhiteSpace(captureDir))
                    {
                        WpfVisualCaptureHelper.ShowAndCaptureWindow(note, Out("p2-stickynote-collapsed-dark.png"));
                        ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight, forceBroadcast: true);
                        WpfVisualCaptureHelper.CaptureRenderedWindow(note, Out("p2-stickynote-collapsed-light.png"));
                        note.SetMemoExpanded(true);
                        note.MemoText = "Verify cooling pump differential pressure.";
                        note.UpdateLayout();
                        WpfVisualCaptureHelper.CaptureRenderedWindow(note, Out("p2-stickynote-expanded-light.png"));
                        ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                        WpfVisualCaptureHelper.CaptureRenderedWindow(note, Out("p2-stickynote-expanded-dark.png"));
                    }
                    else
                    {
                        note.Show();
                        note.SetMemoExpanded(true);
                        note.UpdateLayout();
                    }

                    Assert.True(note.IsMemoExpanded);
                    Assert.Equal(Visibility.Visible, memoBox.Visibility);
                    Assert.True(memoBox.ActualHeight >= 60.0, $"Expected visible editable memo box >= 60px tall, got {memoBox.ActualHeight:F1}");
                    Assert.Equal(90.0, memoArrowRotate.Angle);
                }
                finally
                {
                    note?.Close();
                }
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
    public void Stage4_SubWindows_DualTheme_RenderCleanly_AndCapturePngs()
    {
        string? captureDir = Environment.GetEnvironmentVariable("WINDPARK_STAGE45_CAPTURE_DIR");
        string? Out(string name) => string.IsNullOrWhiteSpace(captureDir) ? null : System.IO.Path.Combine(captureDir, name);

        WpfTestStaRunner.Run(() =>
        {
            bool prevSuspended = WindPark.UI.Helpers.DialogSizeMemory.IsSuspended;
            WindPark.UI.Helpers.DialogSizeMemory.IsSuspended = true;
            var session = CreateLiveSession();
            using var audio = new ScadaAudioService(enableDispatcherTimer: false, suppressAllPlayback: true);
            try
            {
                string turId = session.CurrentSnapshot.TurbineFleet.Turbines[0].TurbineId;

                void CheckPair(string label, Func<Window> factory)
                {
                    ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                    var wDark = factory();
                    try
                    {
                        var rtbDark = WpfVisualCaptureHelper.ShowAndCaptureWindow(wDark, Out($"stage4-{label}-dark.png"));
                        WpfVisualCaptureHelper.AssertDarkScadaSurface(rtbDark, $"Stage4 {label} Dark");
                    }
                    finally
                    {
                        wDark.Close();
                    }

                    if (!string.IsNullOrWhiteSpace(captureDir))
                    {
                        ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight, forceBroadcast: true);
                        var wLight = factory();
                        try
                        {
                            WpfVisualCaptureHelper.ShowAndCaptureWindow(wLight, Out($"stage4-{label}-light.png"));
                        }
                        finally
                        {
                            wLight.Close();
                        }
                    }
                }

                CheckPair("turbine-detail", () => new TurbineDetailWindow(session, turId));
                CheckPair("bess-switchyard", () => new BessGridControlWindow(session));
                CheckPair("dispatch", () => new DispatchOrderWindow(session, new DispatchPrepopulateRequest(DispatchResourceType.PLANT_WORKFORCE, turId)));
                CheckPair("construction", () => new FarmExpansionWindow(session));
                CheckPair("dashboards", () => new PlantDashboardsWindow(session));
                CheckPair("crew-status", () => new CrewResourceStatusWindow(session));
                CheckPair("settings", () => new SettingsWindow(audio, initialSectionId: "plant", activeSession: session));
                CheckPair("confirm", () => new ConfirmActionDialog(
                    title: "CONFIRM SUPERVISORY COMMAND",
                    targetLine: $"ENGAGE LOTO ISOLATION  ->  {turId}",
                    impactSummary: $"Engage mechanical & electrical Lock-Out / Tag-Out on {turId}. Turbine will remain parked until cleared.",
                    isHighRisk: true));
            }
            finally
            {
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                WindPark.UI.Helpers.DialogSizeMemory.IsSuspended = prevSuspended;
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }

    [Fact]
    public void Stage4_TopMenuBarCoverage_MatchesExactRuleAcrossAllWindowXpaths()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(System.IO.Path.Combine(dir.FullName, "src", "ui")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);
        string uiDir = System.IO.Path.Combine(dir!.FullName, "src", "ui");

        string[] excluded =
        [
            "ConfirmActionDialog.xaml",
            "CopyUserRulePreviewDialog.xaml",
            "ScadaMessageDialog.xaml",
            "AuthorityFineDialog.xaml",
            "AlarmStickyNoteWindow.xaml",
            "SensorsSummaryDefaultViewDialog.xaml"
        ];

        var xamls = Directory.GetFiles(uiDir, "*.xaml", SearchOption.TopDirectoryOnly);
        int withMenu = 0;
        int withoutMenu = 0;
        foreach (string path in xamls)
        {
            string name = System.IO.Path.GetFileName(path);
            string txt = File.ReadAllText(path);
            bool hasMenu = txt.Contains("<Menu ", StringComparison.Ordinal)
                || txt.Contains("<controls:ScadaWindowMenuBar", StringComparison.Ordinal);

            if (excluded.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                Assert.False(hasMenu, $"Excluded dialog '{name}' must NOT have a top Menu bar.");
                withoutMenu++;
            }
            else
            {
                Assert.True(hasMenu, $"Window '{name}' is missing the required top Menu bar.");
                withMenu++;
            }
        }

        Assert.Equal(6, withoutMenu);
        Assert.True(withMenu >= 26, $"Expected >= 26 windows with top menubars (MainWindow + sub-windows + OtControllersWindow), got {withMenu}.");
    }

    [Fact]
    public void Stage5_BL146_BL094_BL153_RenderCleanly_DualTheme_AndProjectLiveData()
    {
        string? captureDir = Environment.GetEnvironmentVariable("WINDPARK_STAGE45_CAPTURE_DIR");
        string? Out(string name) => string.IsNullOrWhiteSpace(captureDir) ? null : System.IO.Path.Combine(captureDir, name);

        WpfTestStaRunner.Run(() =>
        {
            bool prevSuspended = WindPark.UI.Helpers.DialogSizeMemory.IsSuspended;
            WindPark.UI.Helpers.DialogSizeMemory.IsSuspended = true;
            var session = CreateLiveSession();
            try
            {
                string turId = session.CurrentSnapshot.TurbineFleet.Turbines[0].TurbineId;

                // BL-160: PlantPoliciesWindow 2-tab layout
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                var pp = new PlantPoliciesWindow(session);
                try
                {
                    var tabs = Assert.IsType<TabControl>(pp.FindName("WP_PPOL_TABS"));
                    Assert.Equal(2, tabs.Items.Count);
                    var rtb0 = WpfVisualCaptureHelper.ShowAndCaptureWindow(pp, Out("stage5-ppol-tab0-dark.png"));
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb0, "BL-160 Tab 0 Dark");

                    pp.SelectTab(1);
                    var rtb1 = WpfVisualCaptureHelper.CaptureRenderedWindow(pp, Out("stage5-ppol-tab1-dark.png"));
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb1, "BL-160 Tab 1 Dark");

                    if (!string.IsNullOrWhiteSpace(captureDir))
                    {
                        ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight, forceBroadcast: true);
                        WpfVisualCaptureHelper.CaptureRenderedWindow(pp, Out("stage5-ppol-tab1-light.png"));
                    }
                }
                finally
                {
                    pp.Close();
                }

                // BL-094: SensorDetailWindow 3-tab refactor
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                var sdet = new SensorDetailWindow(session, $"{turId}-CMS-VIB", debugUiEnabled: false);
                try
                {
                    var tabs = Assert.IsType<TabControl>(sdet.FindName("WP_SENSDET_TABS"));
                    Assert.Equal(3, tabs.Items.Count);
                    var rtb0 = WpfVisualCaptureHelper.ShowAndCaptureWindow(sdet, Out("stage5-sensdet-tab0-dark.png"));
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb0, "BL-094 Tab 0 Dark");

                    if (!string.IsNullOrWhiteSpace(captureDir))
                    {
                        sdet.SelectTab(1);
                        WpfVisualCaptureHelper.CaptureRenderedWindow(sdet, Out("stage5-sensdet-tab1-dark.png"));
                        ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight, forceBroadcast: true);
                        sdet.SelectTab(0);
                        WpfVisualCaptureHelper.CaptureRenderedWindow(sdet, Out("stage5-sensdet-tab0-light.png"));
                    }
                }
                finally
                {
                    sdet.Close();
                }

                // BL-153: OtControllersWindow live supervision projection
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                var ot = new OtControllersWindow(session);
                try
                {
                    var vm = Assert.IsType<OtControllersViewModel>(ot.DataContext);
                    Assert.True(vm.TotalCount > 0, "Expected active Tier-3 OT controllers in OtControllersWindow.");
                    var rtbDark = WpfVisualCaptureHelper.ShowAndCaptureWindow(ot, Out("stage5-otcontrollers-dark.png"));
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(rtbDark, "BL-153 OtControllers Dark");

                    if (!string.IsNullOrWhiteSpace(captureDir))
                    {
                        ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight, forceBroadcast: true);
                        WpfVisualCaptureHelper.CaptureRenderedWindow(ot, Out("stage5-otcontrollers-light.png"));
                    }
                }
                finally
                {
                    ot.Close();
                }
            }
            finally
            {
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                WindPark.UI.Helpers.DialogSizeMemory.IsSuspended = prevSuspended;
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }

    [Fact]
    public void HotPath_ActiveAlarmsView_ZeroResetsOnLiveSnapshotsAndReadTransition_StillFiltersIncrementally()
    {
        WpfTestStaRunner.Run(() =>
        {
            ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
            using var audio = new ScadaAudioService(enableDispatcherTimer: false, suppressAllPlayback: true);
            var session = CreateLiveSession();
            var vm = new ScadaMainViewModel(session, debugModeEnabled: false, audioService: audio);
            try
            {
                var baseSnap = session.CurrentSnapshot;
                string turId = baseSnap.TurbineFleet.Turbines[0].TurbineId;
                var alarms = CreateMixedAlarms(baseSnap.Tick, turId)
                    .Where(static e => e.Channel == EventChannel.ALERT)
                    .ToList();

                int resetCount = 0;
                vm.ActiveAlarmsView.CollectionChanged += (_, e) =>
                {
                    if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
                    {
                        resetCount++;
                    }
                };

                vm.ApplySnapshot(baseSnap with { Tick = baseSnap.Tick + 1, ActiveAlerts = alarms });
                vm.SelectedAlarm = vm.ActiveAlarms[0];
                vm.ApplySnapshot(baseSnap with { Tick = baseSnap.Tick + 2, ActiveAlerts = alarms });
                Assert.Equal(0, resetCount);

                vm.ToggleAlarmBucketFilter("CRIT");
                Assert.Equal(1, resetCount);
                var critOnly = vm.ActiveAlarmsView.Cast<AlarmRowItem>().ToList();
                Assert.Single(critOnly);
                Assert.Equal("p2-crit", critOnly[0].EventId);

                resetCount = 0;
                var nextAlarms = alarms
                    .Where(a => a.EventId != "p2-crit")
                    .Append(TestEventFactory.Create(
                        "p2-crit-2",
                        baseSnap.Tick + 3,
                        EngineId.PLANT_BESS_GRID,
                        "SUB-001",
                        "XFMR_BUCHHOLZ_TRIP",
                        AlarmSeverity.CRITICAL,
                        EventVisibility.PLAYER_SCADA,
                        "XFMR-202",
                        "Main Step-Up Transformer T1 Buchholz gas relay trip."))
                    .ToList();
                vm.ApplySnapshot(baseSnap with { Tick = baseSnap.Tick + 3, ActiveAlerts = nextAlarms });
                Assert.Equal(0, resetCount);
                var critAfter = vm.ActiveAlarmsView.Cast<AlarmRowItem>().ToList();
                Assert.Single(critAfter);
                Assert.Equal("p2-crit-2", critAfter[0].EventId);

                vm.ClearAlarmBucketFilters();
                Assert.Equal(1, resetCount);
                Assert.Equal(4, vm.ActiveAlarmsView.Cast<AlarmRowItem>().Count());
            }
            finally
            {
                vm.DetachAudioHandlers();
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }

    [Fact]
    public void HotPath_TurbineRowItem_IgnoresRawStateJitter_AndMatrixTabGatingDefersWhileHidden()
    {
        WpfTestStaRunner.Run(() =>
        {
            ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
            using var audio = new ScadaAudioService(enableDispatcherTimer: false, suppressAllPlayback: true);
            var session = CreateLiveSession();
            var vm = new ScadaMainViewModel(session, debugModeEnabled: false, audioService: audio);
            try
            {
                var baseSnap = session.CurrentSnapshot;
                var t0 = baseSnap.TurbineFleet.Turbines[0];
                var t0Jitter = t0 with { ActivePowerMw = t0.ActivePowerMw + 0.004 };
                var brushA = new SolidColorBrush(Colors.LimeGreen);
                var brushB = new SolidColorBrush(Colors.OrangeRed);

                var rowA = new TurbineRowItem("TUR-001", "M1", "DFIG", "FDR-001", "NOMINAL", "2.0 MW", "0.0%", "100%", "Nominal", brushA, brushA, t0);
                var rowB = rowA with { RawState = t0Jitter };
                var rowC = rowA with { PowerDisplay = "2.1 MW" };
                var rowD = rowA with { StatusBrush = brushB };

                Assert.Equal(rowA, rowB);
                Assert.Equal(rowA.GetHashCode(), rowB.GetHashCode());
                Assert.NotEqual(rowA, rowC);
                Assert.NotEqual(rowA, rowD);

                vm.ApplySnapshot(baseSnap);
                string initialPower = vm.Turbines[0].PowerDisplay;

                vm.SetOperationalTabsVisibility(false, false, false, false, false, false, fleetMatrix: false);
                var changedFleet = baseSnap.TurbineFleet.Turbines.ToList();
                changedFleet[0] = changedFleet[0] with { ActivePowerMw = changedFleet[0].ActivePowerMw + 1.25 };
                var nextSnap = baseSnap with
                {
                    Tick = baseSnap.Tick + 1,
                    TurbineFleet = baseSnap.TurbineFleet with { Turbines = changedFleet }
                };

                vm.ApplySnapshot(nextSnap);
                Assert.Equal(initialPower, vm.Turbines[0].PowerDisplay);

                vm.SetOperationalTabsVisibility(false, false, false, false, false, false, fleetMatrix: true);
                Assert.NotEqual(initialPower, vm.Turbines[0].PowerDisplay);
            }
            finally
            {
                vm.DetachAudioHandlers();
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }

    [Fact]
    public void Bl152Slice_And_StyleUnification_RenderCleanly_AndVerifyFiltersAndStateIcons()
    {
        string? captureDir = Environment.GetEnvironmentVariable("WINDPARK_STAGE45_CAPTURE_DIR");
        string? Out(string name) => string.IsNullOrWhiteSpace(captureDir) ? null : System.IO.Path.Combine(captureDir, name);

        // 1. Verify all 8 maps resolve distinct US state outlines & postal codes
        var seenCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string mapId in WindPark.UI.Helpers.UsStateOutlineCatalog.KnownMapIds)
        {
            var icon = WindPark.UI.Helpers.UsStateOutlineCatalog.Resolve(mapId);
            Assert.True(icon.IsStateOutline);
            Assert.True(seenCodes.Add(icon.PostalCode), $"Duplicate postal code {icon.PostalCode}");
            Assert.NotNull(icon.OutlineGeometry);
        }
        Assert.Equal(8, seenCodes.Count);

        // 2. Verify zero leftover #223042 / #1C2735 / #7F1D1D hexes outside Theme/
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(System.IO.Path.Combine(dir.FullName, "src", "ui")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);
        foreach (string xamlPath in Directory.GetFiles(System.IO.Path.Combine(dir!.FullName, "src", "ui"), "*.xaml", SearchOption.AllDirectories))
        {
            if (xamlPath.Contains($"{System.IO.Path.DirectorySeparatorChar}Theme{System.IO.Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)) continue;
            string txt = File.ReadAllText(xamlPath);
            Assert.DoesNotContain("#223042", txt, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("#1C2735", txt, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("#7F1D1D", txt, StringComparison.OrdinalIgnoreCase);
        }

        // 3. Verify MapSelector filtering & live full-buildout preview + GameMenuWindow state icon rendering
        WpfTestStaRunner.Run(() =>
        {
            ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
            bool prevSuspended = WindPark.UI.Helpers.DialogSizeMemory.IsSuspended;
            WindPark.UI.Helpers.DialogSizeMemory.IsSuspended = true;
            string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"wp-bl152-test-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                // MapSelectorDialog filter + preview + Dark/Light captures
                var mapDlg = new MapSelectorDialog();
                try
                {
                    var mapVm = Assert.IsType<MapSelectorViewModel>(mapDlg.DataContext);
                    Assert.Equal(8, mapVm.MapsView.Cast<object>().Count());
                    mapVm.AccessFilter = "OFFSHORE";
                    Assert.Single(mapVm.MapsView.Cast<object>());
                    mapVm.AccessFilter = "ALL";
                    mapVm.SearchText = "Nebraska";
                    Assert.Single(mapVm.MapsView.Cast<object>());
                    mapVm.SearchText = string.Empty;
                    Assert.Equal(8, mapVm.MapsView.Cast<object>().Count());

                    mapVm.SelectedMap = mapVm.Maps.First(m => m.MapId == "nebraska-great-plains");
                    var rtbDark = WpfVisualCaptureHelper.ShowAndCaptureWindow(mapDlg, Out("bl152-mapselector-dark.png"));
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(rtbDark, "BL-152 MapSelector Dark");

                    var preview = Assert.IsType<Canvas>(mapDlg.FindName("WP_MAPSEL_PREVIEW_CANVAS"));
                    Assert.True(preview.Children.Count > 10, $"Expected full-buildout preview shapes, got {preview.Children.Count}");

                    if (!string.IsNullOrWhiteSpace(captureDir))
                    {
                        ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight, forceBroadcast: true);
                        WpfVisualCaptureHelper.CaptureRenderedWindow(mapDlg, Out("bl152-mapselector-light.png"));
                        ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                    }
                }
                finally
                {
                    mapDlg.Close();
                }

                // GameMenuWindow with 1 occupied Nebraska slot + 1 empty +NEW slot
                var repo = new WindPark.Persistence.SaveSlotRepository(System.IO.Path.Combine(tempDir, "saves"));
                string dataDir = MapPresetLoader.LocateDataDirectory();
                var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
                var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.6);
                repo.SaveSlot("slot-1", new WindPark.Persistence.SaveGameDocument(
                    SchemaVersion: WindPark.Persistence.SaveGameMigrator.CurrentSchemaVersion,
                    SaveId: "slot-1",
                    MapId: bundle.Map.MapId,
                    SavedAtIso: "2026-12-25T16:00:00Z",
                    MasterSeed: bundle.Map.DefaultSeed,
                    CurrentTick: 142,
                    State: world,
                    HistorianSummary: new WindPark.Persistence.SaveHistorianSummary(120, 1),
                    MapTitle: bundle.Map.DisplayName,
                    SimulatedMinutesPerTick: bundle.Map.SimulatedMinutesPerTick));
                using var audio = new ScadaAudioService(enableDispatcherTimer: false, suppressAllPlayback: true);
                var menuWin = new GameMenuWindow(repo, activeSlotId: "slot-1", isStartupLaunch: false, audioService: audio);
                try
                {
                    var rtbDark = WpfVisualCaptureHelper.ShowAndCaptureWindow(menuWin, Out("bl152-gamemenu-dark.png"));
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(rtbDark, "BL-152 GameMenu Dark");

                    if (!string.IsNullOrWhiteSpace(captureDir))
                    {
                        ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight, forceBroadcast: true);
                        WpfVisualCaptureHelper.CaptureRenderedWindow(menuWin, Out("bl152-gamemenu-light.png"));
                        ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                    }
                }
                finally
                {
                    menuWin.Close();
                }

                // Additional Dark/Light captures for visual verification of tweaked MainWindow, Settings, FinancialReport, Help
                if (!string.IsNullOrWhiteSpace(captureDir))
                {
                    using var audio2 = new ScadaAudioService(enableDispatcherTimer: false, suppressAllPlayback: true);
                    var liveSession = CreateLiveSession();
                    var mainWin = new MainWindow(liveSession, enableDebugTags: false, audioService: audio2)
                    {
                        Width = 1560,
                        Height = 900
                    };
                    try
                    {
                        var vm = Assert.IsType<ScadaMainViewModel>(mainWin.DataContext);
                        vm.SelectTurbineById(liveSession.CurrentSnapshot.TurbineFleet.Turbines[0].TurbineId);
                        var mixed = CreateMixedAlarms(liveSession.CurrentSnapshot.Tick, liveSession.CurrentSnapshot.TurbineFleet.Turbines[0].TurbineId);
                        var richSnap = liveSession.CurrentSnapshot with
                        {
                            ActiveAlerts = mixed.Where(static e => e.Channel == EventChannel.ALERT).ToList()
                        };
                        var applyCoalesced = typeof(MainWindow).GetMethod("ApplyCoalescedSnapshot", BindingFlags.Instance | BindingFlags.NonPublic)!;
                        applyCoalesced.Invoke(mainWin, [richSnap]);
                        WpfVisualCaptureHelper.ShowAndCaptureWindow(mainWin, Out("tweaks-mainwindow-dark.png"));
                        ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight, forceBroadcast: true);
                        WpfVisualCaptureHelper.CaptureRenderedWindow(mainWin, Out("tweaks-mainwindow-light.png"));
                        ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);

                        var finWin = new FinancialReportWindow(liveSession);
                        try
                        {
                            WpfVisualCaptureHelper.ShowAndCaptureWindow(finWin, Out("align-financial-dark.png"));
                            ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight, forceBroadcast: true);
                            WpfVisualCaptureHelper.CaptureRenderedWindow(finWin, Out("align-financial-light.png"));
                            ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                        }
                        finally { finWin.Close(); }

                        var helpWin = new ControlRoomHelpWindow();
                        try
                        {
                            WpfVisualCaptureHelper.ShowAndCaptureWindow(helpWin, Out("align-help-dark.png"));
                            ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight, forceBroadcast: true);
                            WpfVisualCaptureHelper.CaptureRenderedWindow(helpWin, Out("align-help-light.png"));
                            ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                        }
                        finally { helpWin.Close(); }
                    }
                    finally
                    {
                        mainWin.Close();
                        liveSession.DisposeAsync().AsTask().GetAwaiter().GetResult();
                    }
                }
            }
            finally
            {
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                WindPark.UI.Helpers.DialogSizeMemory.IsSuspended = prevSuspended;
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        });
    }

    [Fact]
    public void Playtest3_StickyMemoLiveClick_RightRailButtons_AndAllWindowStyleAlignment()
    {
        string? captureDir = Environment.GetEnvironmentVariable("WINDPARK_STAGE45_CAPTURE_DIR");
        string? Out(string name) => string.IsNullOrWhiteSpace(captureDir) ? null : System.IO.Path.Combine(captureDir, name);

        WpfTestStaRunner.Run(() =>
        {
            ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
            bool prevSuspended = WindPark.UI.Helpers.DialogSizeMemory.IsSuspended;
            WindPark.UI.Helpers.DialogSizeMemory.IsSuspended = true;
            using var audio = new ScadaAudioService(enableDispatcherTimer: false, suppressAllPlayback: true);
            var session = CreateLiveSession();
            var win = new MainWindow(session, enableDebugTags: false, audioService: audio)
            {
                Width = 1560,
                Height = 900
            };
            try
            {
                var baseSnap = session.CurrentSnapshot;
                var tur0 = baseSnap.TurbineFleet.Turbines[0];
                var alarms = CreateMixedAlarms(baseSnap.Tick, tur0.TurbineId)
                    .Where(static e => e.Channel == EventChannel.ALERT)
                    .ToList();
                var applyCoalesced = typeof(MainWindow).GetMethod("ApplyCoalescedSnapshot", BindingFlags.Instance | BindingFlags.NonPublic)!;
                applyCoalesced.Invoke(win, [baseSnap with { ActiveAlerts = alarms }]);
                win.SelectPlantMimicTab(); // Plant & Grid Mimic tab (zoomed out to fit center viewport)
                WpfVisualCaptureHelper.ShowAndCaptureWindow(win, Out("p3-mainwindow-mimic-dark.png"));

                // 1. Verify right-rail Buildings & Assets card, Construction... & Switchyard... buttons match
                Assert.IsType<Border>(win.FindName("WP_SYS_ASSETS_CARD"));
                var constructBtn = Assert.IsType<Button>(win.FindName("WP_ACT_FARM_EXPANSION"));
                Assert.Equal(11.0, constructBtn.FontSize);
                Assert.Equal(26.0, constructBtn.MinHeight);

                var switchyardBtn = Assert.IsType<Button>(win.FindName("WP_SYS_SWITCHYARD_CONSOLE_BTN"));
                Assert.Equal("Switchyard...", switchyardBtn.Content?.ToString());
                var buttonStyle = Assert.IsType<Style>(win.TryFindResource("ScadaButtonStyle"));
                Assert.Same(buttonStyle, constructBtn.Style);
                Assert.Same(buttonStyle, switchyardBtn.Style);

                if (!string.IsNullOrWhiteSpace(captureDir))
                {
                    ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight, forceBroadcast: true);
                    WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("p3-mainwindow-mimic-light.png"));
                    ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                }

                // 2. Live interactive Button.ClickEvent on AlarmStickyNoteWindow WITHOUT any ApplyTheme call
                var note = win.PopOutAlarmStickyNote(alarms[0], "THRM-201");
                Assert.NotNull(note);
                try
                {
                    WpfVisualCaptureHelper.ShowAndCaptureWindow(note!);
                    var toggleBtn = Assert.IsType<Button>(note!.FindName("WP_STICKY_MEMO_TOGGLE_BTN"));
                    var memoBox = Assert.IsType<TextBox>(note.FindName("WP_STICKY_MEMO_BOX"));

                    Assert.False(note.IsMemoExpanded);
                    Assert.Equal(Visibility.Collapsed, memoBox.Visibility);

                    toggleBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    WpfVisualCaptureHelper.PumpLayoutAndRender(note);

                    Assert.True(note.IsMemoExpanded);
                    Assert.Equal(Visibility.Visible, memoBox.Visibility);
                    var topLeft = memoBox.TranslatePoint(new Point(0, 0), note);
                    double bottom = topLeft.Y + memoBox.ActualHeight;
                    Assert.True(memoBox.ActualHeight >= 60.0, $"Memo box height too small: {memoBox.ActualHeight:F1}");
                    Assert.True(bottom <= note.ActualHeight - 4.0, $"Memo box clipped below window bottom: bottom={bottom:F1}, winH={note.ActualHeight:F1}");

                    var hitPt = memoBox.TranslatePoint(new Point(20, 20), note);
                    var hit = VisualTreeHelper.HitTest(note, hitPt);
                    Assert.NotNull(hit);

                    memoBox.Text = "Checked top-oil cooling stage 2 pump.";
                    if (!string.IsNullOrWhiteSpace(captureDir))
                    {
                        WpfVisualCaptureHelper.CaptureRenderedWindow(note, Out("p3-stickynote-clicked-dark.png"));
                    }

                    // Collapse via real click and confirm "(has note)" indicator appears
                    toggleBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    WpfVisualCaptureHelper.PumpLayoutAndRender(note);
                    Assert.False(note.IsMemoExpanded);
                    Assert.Equal(Visibility.Collapsed, memoBox.Visibility);
                    var memoHint = Assert.IsType<TextBlock>(note.FindName("WP_STICKY_MEMO_HINT"));
                    Assert.Equal("(has note)", memoHint.Text);
                }
                finally
                {
                    note?.Close();
                }

                // 3. Verify aligned Construction Suite, Crew, Inspection, Link, and Message windows (Dark & Light)
                void VerifyPair(string name, Func<Window> factory, Action<Window>? afterShow = null)
                {
                    ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                    var wd = factory();
                    try
                    {
                        var rtbD = WpfVisualCaptureHelper.ShowAndCaptureWindow(wd, Out($"p3-{name}-dark.png"));
                        WpfVisualCaptureHelper.AssertDarkScadaSurface(rtbD, $"P3 {name} Dark");
                        afterShow?.Invoke(wd);
                    }
                    finally { wd.Close(); }

                    if (!string.IsNullOrWhiteSpace(captureDir))
                    {
                        ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight, forceBroadcast: true);
                        var wl = factory();
                        try
                        {
                            var rtbL = WpfVisualCaptureHelper.ShowAndCaptureWindow(wl, Out($"p3-{name}-light.png"));
                            WpfVisualCaptureHelper.AssertLightScadaSurface(rtbL, $"P3 {name} Light");
                        }
                        finally { wl.Close(); }
                        ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                    }
                }

                VerifyPair("construction-active", () => new FarmExpansionWindow(session), w =>
                {
                    var fvm = Assert.IsType<FarmExpansionViewModel>(w.DataContext);
                    fvm.SelectTabCommand.Execute("TURBINES");
                    WpfVisualCaptureHelper.PumpLayoutAndRender(w);
                    var matrixGrid = Assert.IsType<DataGrid>(w.FindName("WP_EXP_TURBINES_MATRIX_GRID"));
                    Assert.True(matrixGrid.Columns.Count >= 16, $"Expected >= 16 columns (3 frozen + 13 retrofit), got {matrixGrid.Columns.Count}");
                    if (!string.IsNullOrWhiteSpace(captureDir))
                    {
                        WpfVisualCaptureHelper.CaptureRenderedWindow(w, Out("p3-construction-turbines-dark.png"));
                        fvm.SelectTabCommand.Execute("SUBSTATION");
                        WpfVisualCaptureHelper.CaptureRenderedWindow(w, Out("p3-construction-substation-dark.png"));
                    }
                });
                VerifyPair("walkthrough-step1", () => new NewProjectWalkthroughWindow(session));
                VerifyPair("catalog-browser", () => new ProjectCatalogBrowserWindow(session));
                VerifyPair("crew-status", () => new CrewResourceStatusWindow(session));
                VerifyPair("crew-detail", () =>
                {
                    string crewId = session.CurrentSnapshot.WorkEmergency.CrewRoster![0].CrewId;
                    return new CrewDetailWindow(session, crewId);
                });
                VerifyPair("inspection-tracker", () => new InspectionTrackerDialog(session.CurrentSnapshot));
                VerifyPair("welcome-dialog", ScadaMessageDialog.CreateWelcomeDialog);
            }
            finally
            {
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                WindPark.UI.Helpers.DialogSizeMemory.IsSuspended = prevSuspended;
                win.Close();
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }
}
