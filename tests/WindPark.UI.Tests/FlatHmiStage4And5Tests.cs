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
        new("p2-crit", tick, EngineId.PLANT_BESS_GRID, "SUB-001", "XFMR_TOP_OIL_HIGH",
            AlarmSeverity.CRITICAL, EventVisibility.PLAYER_SCADA, "THRM-201",
            "Main Step-Up Transformer T1 top-oil temperature exceeded 90.0 C high threshold (91.4 C).",
            new Dictionary<string, string>
            {
                ["controllerModuleId"] = "SUB-001-RTU-XFMR",
                ["sensorId"] = "SUB-001-XFMR-OIL",
                ["readingDisplay"] = "91.4 C (crit >= 90.0)"
            }),
        new("p2-warn", tick, EngineId.PLANT_BESS_GRID, "BES-001", "BESS_RACK_THERMAL_DELTA",
            AlarmSeverity.WARNING, EventVisibility.PLAYER_SCADA, "BESS-101",
            "BESS Rack 3 thermal delta +6.8 C above fleet mean during discharge."),
        new("p2-adv", tick, EngineId.PLANT_BESS_GRID, "SUB-001", "ISO_CAPACITY_ADVISORY",
            AlarmSeverity.ADVISORY, EventVisibility.PLAYER_SCADA, "GRID-209",
            "Regional ISO advisory active: peak demand forecast +12 MW."),
        new("p2-info", tick, EngineId.WEATHER_SITE, "SITE", "MET_REFRESH",
            AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "WX-101",
            "Regional meteorological station feed updated."),
        new("p2-loto", tick, EngineId.TURBINE_SUBSYSTEMS, turbineId, "TURBINE_LOTO_ENGAGED",
            AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "LOTO-101",
            "Lock-Out / Tag-Out permit verified prior to scheduled inspection.",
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
                    Telemetry = turbines[2].SafeTelemetry with { YawAngleDeg = 0.0, CableTwistTurns = 0.25 }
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

                // Enlarged 62x62 wind compass
                var compass = canvas.Children.OfType<Ellipse>()
                    .FirstOrDefault(el => (el.ToolTip?.ToString() ?? string.Empty).Contains("Wind Flow Direction:", StringComparison.Ordinal));
                Assert.NotNull(compass);
                Assert.Equal(62.0, compass!.Width);
                Assert.Equal(62.0, compass.Height);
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
                var acked = new List<AcknowledgedAlarmRecord>
                {
                    new(alarms[0], baseSnap.Tick),
                    new(alarms[1], baseSnap.Tick)
                };
                var richSnap = baseSnap with
                {
                    ActiveAlarms = alarms,
                    AcknowledgedAlarms = acked
                };

                var applyCoalesced = typeof(MainWindow).GetMethod("ApplyCoalescedSnapshot", BindingFlags.Instance | BindingFlags.NonPublic)!;
                applyCoalesced.Invoke(win, [richSnap]);
                WpfVisualCaptureHelper.ShowAndCaptureWindow(win);

                Assert.Equal(5, vm.ActiveAlarmsView.Cast<object>().Count());

                // Multi-select union filtering: CRIT -> 1, CRIT + WARN -> 2, clear -> 5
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
                Assert.Equal(1, vm.InfoAlarmCount);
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

                // Toggle both off -> shows all 5 alerts
                vm.ToggleAlarmBucketFilterCommand.Execute("CRIT");
                vm.ToggleAlarmBucketFilterCommand.Execute("WARN");
                Assert.False(vm.HasAlarmBucketFilter);
                Assert.Equal(5, vm.ActiveAlarmsView.Cast<object>().Count());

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
                        WpfVisualCaptureHelper.CaptureRenderedWindow(note, Out("p2-stickynote-expanded-light.png"));
                        ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                        WpfVisualCaptureHelper.CaptureRenderedWindow(note, Out("p2-stickynote-expanded-dark.png"));
                    }
                    else
                    {
                        note.SetMemoExpanded(true);
                    }

                    Assert.True(note.IsMemoExpanded);
                    Assert.Equal(Visibility.Visible, memoBox.Visibility);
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
            "ScadaMessageDialog.xaml",
            "AuthorityFineDialog.xaml",
            "AlarmStickyNoteWindow.xaml"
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

        Assert.Equal(4, withoutMenu);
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

                // BL-146: GlobalFeatheringWindow 3-tab refactor & matrix width parity
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                var gf = new GlobalFeatheringWindow(session, new WindPark.Adapters.Presets.FeatheringProfileStore());
                try
                {
                    var tabs = Assert.IsType<TabControl>(gf.FindName("WP_GFEATH_TABS"));
                    Assert.Equal(3, tabs.Items.Count);
                    var rtb0 = WpfVisualCaptureHelper.ShowAndCaptureWindow(gf, Out("stage5-gfeath-tab0-dark.png"));
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb0, "BL-146 Tab 0 Dark");

                    gf.SelectTab(2);
                    var rtb2 = WpfVisualCaptureHelper.CaptureRenderedWindow(gf, Out("stage5-gfeath-tab2-dark.png"));
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb2, "BL-146 Tab 2 Dark");

                    var masterRow = Assert.IsType<ContentControl>(gf.FindName("WP_GFEATH_MASTER_ROW"));
                    var turbineList = Assert.IsType<ItemsControl>(gf.FindName("WP_GFEATH_TURBINE_LIST"));
                    Assert.InRange(Math.Abs(masterRow.ActualWidth - turbineList.ActualWidth), 0.0, 2.0);

                    if (!string.IsNullOrWhiteSpace(captureDir))
                    {
                        ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight, forceBroadcast: true);
                        WpfVisualCaptureHelper.CaptureRenderedWindow(gf, Out("stage5-gfeath-tab2-light.png"));
                    }
                }
                finally
                {
                    gf.Close();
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
                var alarms = CreateMixedAlarms(baseSnap.Tick, turId);

                int resetCount = 0;
                vm.ActiveAlarmsView.CollectionChanged += (_, e) =>
                {
                    if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
                    {
                        resetCount++;
                    }
                };

                vm.ApplySnapshot(baseSnap with { Tick = baseSnap.Tick + 1, ActiveAlarms = alarms });
                vm.SelectedAlarm = vm.ActiveAlarms[0];
                vm.ApplySnapshot(baseSnap with { Tick = baseSnap.Tick + 2, ActiveAlarms = alarms });
                Assert.Equal(0, resetCount);

                vm.ToggleAlarmBucketFilter("CRIT");
                Assert.Equal(1, resetCount);
                var critOnly = vm.ActiveAlarmsView.Cast<AlarmRowItem>().ToList();
                Assert.Single(critOnly);
                Assert.Equal("p2-crit", critOnly[0].EventId);

                resetCount = 0;
                var nextAlarms = alarms
                    .Where(a => a.EventId != "p2-crit")
                    .Append(new EventEnvelope(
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
                vm.ApplySnapshot(baseSnap with { Tick = baseSnap.Tick + 3, ActiveAlarms = nextAlarms });
                Assert.Equal(0, resetCount);
                var critAfter = vm.ActiveAlarmsView.Cast<AlarmRowItem>().ToList();
                Assert.Single(critAfter);
                Assert.Equal("p2-crit-2", critAfter[0].EventId);

                vm.ClearAlarmBucketFilters();
                Assert.Equal(1, resetCount);
                Assert.Equal(nextAlarms.Count, vm.ActiveAlarmsView.Cast<AlarmRowItem>().Count());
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
}
