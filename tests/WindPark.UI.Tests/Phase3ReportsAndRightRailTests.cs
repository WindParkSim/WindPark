using System.IO;
using System.Windows;
using System.Windows.Controls;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class Phase3ReportsAndRightRailTests
{
    private static string RepoRoot => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    private static SimulationSessionHost CreateLiveSession(bool zeroBess = false, IReadOnlyList<EventEnvelope>? initialAlarms = null)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.6);
        if (zeroBess)
        {
            world = world with
            {
                PlantBessGrid = world.PlantBessGrid with
                {
                    BessCapacityMwh = 0.0,
                    BessRatedPowerMw = 0.0
                }
            };
        }
        var orch = new SimulationOrchestrator(42178UL, 1, world, [], enforceWallClockWatchdog: false);
        WindPark.Persistence.SaveSessionBuffers? buffers = initialAlarms is null
            ? null
            : new WindPark.Persistence.SaveSessionBuffers(
                Historian: Array.Empty<HistorianSample>(),
                ActiveAlarms: initialAlarms,
                AcknowledgedAlarms: Array.Empty<AcknowledgedAlarmRecord>(),
                OperationalLog: Array.Empty<OperationalLogEntry>(),
                UserAlarmNextSequence: 1,
                UserAlarmRules: Array.Empty<UserSensorAlarmRule>(),
                WatchlistEntries: Array.Empty<WatchlistEntry>(),
                SensorHistory: new Dictionary<string, List<SensorHistoryPoint>>(),
                SensorAlerts: new Dictionary<string, SensorAlertHistorySummary>());
        return new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId, restoredBuffers: buffers, debugUiEnabled: false);
    }

    [Fact]
    public void Phase3Xaml_ContainsZeroBareDiagonalArrows_AndControlRoomShortcutSupportsCtrlE()
    {
        string[] files =
        [
            Path.Combine(RepoRoot, "src", "ui", "MainWindow.xaml"),
            Path.Combine(RepoRoot, "src", "ui", "ReportsDetailWindow.xaml"),
            Path.Combine(RepoRoot, "src", "ui", "SensorsSummaryDefaultViewDialog.xaml")
        ];
        foreach (string path in files)
        {
            string text = File.ReadAllText(path);
            Assert.DoesNotContain("↗", text, StringComparison.Ordinal);
        }

        bool opened = false;
        var actions = new ControlRoomShortcutActions(
            TogglePauseResume: () => { },
            SetSpeed: _ => { },
            OpenHelp: () => { },
            SilenceAlarms: () => { },
            OpenDispatch: () => { },
            SaveNow: () => { },
            ToggleAudioMute: () => { },
            OpenReportsDetail: () => opened = true);
        Assert.True(ControlRoomKeyboardShortcuts.TryHandleKeyDown(
            System.Windows.Input.Key.E,
            System.Windows.Input.ModifierKeys.Control,
            focusedElement: null,
            actions));
        Assert.True(opened);
    }

    [Fact]
    public async Task SensorsSummaryDefaultView_IsStrictlyIsolatedFromReportsDetailViewModel()
    {
        await using var session = CreateLiveSession();
        WpfTestStaRunner.Run(() =>
        {
            using var audio = new ScadaAudioService(enableDispatcherTimer: false, suppressAllPlayback: true);
            using var mainVm = new ScadaMainViewModel(session, false, audio);
            using var reportsVm = new ReportsDetailViewModel(session);

            var custom = new SensorsSummaryDefaultViewPreferences
            {
                Category = "Electrical",
                AlertsOnly = true,
                SearchText = "VOLT"
            };
            mainVm.ApplySensorsSummaryDefaultView(custom);

            Assert.Equal("Electrical", mainVm.SelectedSensorCategory);
            Assert.True(mainVm.SensorsAlertsOnly);
            Assert.Equal("VOLT", mainVm.SensorsFilterText);

            // ReportsDetailViewModel MUST remain completely independent / unfiltered!
            Assert.Equal("All Categories", reportsVm.SelectedSensorCategory);
            Assert.False(reportsVm.SensorsAlertsOnly);
            Assert.Equal(string.Empty, reportsVm.SensorsFilterText);
            Assert.Equal(reportsVm.ScadaSensors.Count, reportsVm.ScadaSensorsView.Cast<object>().Count());
        });
    }

    [Fact]
    public async Task LeftRailLog_ExcludesFieldMessages_WhileReportsDetailRetainsAll_AndInlineNotePosts()
    {
        await using var session = CreateLiveSession();
        WpfTestStaRunner.Run(() =>
        {
            using var audio = new ScadaAudioService(enableDispatcherTimer: false, suppressAllPlayback: true);
            using var mainVm = new ScadaMainViewModel(session, false, audio);
            using var reportsVm = new ReportsDetailViewModel(session);

            mainVm.LogNoteDraftText = "Shift handover verified.";
            Assert.True(mainVm.PostLogNoteCommand.CanExecute(null));
            mainVm.PostLogNoteCommand.Execute(null);
            Assert.False(mainVm.IsLogNoteComposerOpen);
            Assert.Equal(string.Empty, mainVm.LogNoteDraftText);

            mainVm.ApplySnapshot(session.CurrentSnapshot);
            reportsVm.ApplySnapshot(session.CurrentSnapshot);
            Assert.Contains(reportsVm.OperationalLog, r => r.Summary.Contains("Shift handover verified.", StringComparison.Ordinal));
            Assert.Contains(mainVm.LeftRailOperationalLogView.Cast<OperationalLogRowItem>(), r => r.Summary.Contains("Shift handover verified.", StringComparison.Ordinal));

            // Verify filter rule directly: SYSTEM_MILESTONE from Field Crew excluded from left rail only
            var fieldMsgRow = new OperationalLogRowItem(
                EntryId: "msg-1",
                CategoryLabel: "MILESTONE",
                CategoryBrush: ScadaThemeManager.CurrentPalette.TextPrimary,
                BadgeBackgroundBrush: ScadaThemeManager.CurrentPalette.BgToolbar,
                CardBorderBrush: ScadaThemeManager.CurrentPalette.TextMuted,
                HeaderLineDisplay: "Day 1 06:00",
                Summary: "Crew PLT-01 arrived",
                ShowInLeftRailLog: ScadaEventRouter.ShouldShowInLeftRailLog(
                    new OperationalLogEntry("msg-1", 1, 1, 360, OperationalLogCategory.SYSTEM_MILESTONE, "Field Crew", "PLT-01", "Crew PLT-01 arrived")));
            Assert.False(fieldMsgRow.ShowInLeftRailLog);
        });
    }

    [Fact]
    public async Task RightRail_CollapsesBessWhenUnbuilt_AndOption2CUsesCanonicalActionBtnTags()
    {
        await using var builtSession = CreateLiveSession(zeroBess: false);
        using var builtVm = new ScadaMainViewModel(builtSession, false);
        Assert.True(builtVm.IsBessBuilt);
        Assert.Equal(Visibility.Visible, builtVm.BessBuiltVisibility);

        await using var unbuiltSession = CreateLiveSession(zeroBess: true);
        using var unbuiltVm = new ScadaMainViewModel(unbuiltSession, false);
        Assert.False(unbuiltVm.IsBessBuilt);
        Assert.Equal(Visibility.Collapsed, unbuiltVm.BessBuiltVisibility);

        string mainXaml = File.ReadAllText(Path.Combine(RepoRoot, "src", "ui", "MainWindow.xaml"));
        Assert.Contains("ACTION_BTN:BESS:PCS_MODE:AUTO_PLANT_BALANCE", mainXaml, StringComparison.Ordinal);
        Assert.Contains("ACTION_BTN:BESS:PCS_MODE:IDLE", mainXaml, StringComparison.Ordinal);
        Assert.Contains("ACTION_BTN:BESS:PCS_MODE:CHARGE_ARBITRAGE", mainXaml, StringComparison.Ordinal);
        Assert.Contains("ACTION_BTN:BESS:PCS_MODE:DISCHARGE_FIRM", mainXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("WP_TAB_WATCHLIST", mainXaml, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ToggleWatchSensorCommand_AcceptsRowItemAndString_AndUpdatesImmediately()
    {
        await using var session = CreateLiveSession();
        WpfTestStaRunner.Run(() =>
        {
            using var audio = new ScadaAudioService(enableDispatcherTimer: false, suppressAllPlayback: true);
            using var mainVm = new ScadaMainViewModel(session, false, audio);
            using var reportsVm = new ReportsDetailViewModel(session);

            var row = mainVm.ScadaSensors[0];
            Assert.False(row.IsWatched);

            mainVm.ToggleWatchSensorCommand.Execute(row);
            Assert.True(session.IsSensorWatched(row.SensorId));
            Assert.True(row.IsWatched);

            reportsVm.ToggleWatchSensorCommand.Execute(reportsVm.ScadaSensors[0]);
            Assert.False(session.IsSensorWatched(row.SensorId));
            Assert.False(reportsVm.ScadaSensors[0].IsWatched);

            var mainWin = new MainWindow(session, enableDebugTags: false, audioService: audio);
            var repWin = new ReportsDetailWindow(session);
            try
            {
                var mainSenGrid = Assert.IsType<DataGrid>(mainWin.FindName("WP_SCADA_SENSORS_GRID"));
                var repSenGrid = Assert.IsType<DataGrid>(repWin.FindName("WP_REPDET_SENSORS_GRID"));
                Assert.Same(mainWin.FindResource("ScadaDataGridHeaderStyle"), mainSenGrid.ColumnHeaderStyle);
                Assert.Same(mainWin.FindResource("ScadaDataGridCellStyle"), mainSenGrid.CellStyle);
                Assert.Same(repWin.FindResource("ScadaDataGridHeaderStyle"), repSenGrid.ColumnHeaderStyle);
                Assert.Same(repWin.FindResource("ScadaDataGridCellStyle"), repSenGrid.CellStyle);
                var closeBtn = Assert.IsType<Button>(repWin.FindName("WP_REPDET_CLOSE_BTN"));
                Assert.Equal("Close", closeBtn.Content?.ToString());
                Assert.NotNull(mainWin.FindName("WP_SENSORS_DEFAULT_VIEW_BTN"));
                Assert.Equal(WindowStartupLocation.CenterOwner, repWin.WindowStartupLocation);
                string repXaml = File.ReadAllText(Path.Combine(RepoRoot, "src", "ui", "ReportsDetailWindow.xaml"));
                string repCode = File.ReadAllText(Path.Combine(RepoRoot, "src", "ui", "ReportsDetailWindow.xaml.cs"));
                Assert.Contains("WindowStartupLocation=\"CenterOwner\"", repXaml, StringComparison.Ordinal);
                Assert.DoesNotContain("ComputeInitialBounds", repCode, StringComparison.Ordinal);
                Assert.DoesNotContain("WindowStartupLocation.Manual", repCode, StringComparison.Ordinal);

                try
                {
                    var ownerless = PopoutWindowRegistry.OpenOrFocusReportsDetail(session, showWindow: false);
                    Assert.Equal(WindowStartupLocation.CenterScreen, ownerless.WindowStartupLocation);
                }
                finally
                {
                    PopoutWindowRegistry.CloseAll();
                }

                string themeXaml = File.ReadAllText(Path.Combine(RepoRoot, "src", "ui", "Theme", "ScadaTheme.xaml"));
                Assert.Contains("MenuItem.SeparatorStyleKey", themeXaml, StringComparison.Ordinal);

                var link = new WindPark.UI.Controls.ScadaOpenWindowLink { Text = "TUR-001" };
                var partBtn = Assert.IsType<Button>(link.FindName("PART_Button"));
                Assert.Equal(HorizontalAlignment.Left, partBtn.HorizontalAlignment);
            }
            finally
            {
                repWin.Close();
                mainWin.Close();
            }
        });
    }

    [Fact]
    public async Task DispatchOrderWindow_SwitchingContractorBackToPlantCrew_RestoresAutoAssignedInComboBox()
    {
        await using var session = CreateLiveSession();
        WpfTestStaRunner.Run(() =>
        {
            bool prevSuspended = DialogSizeMemory.IsSuspended;
            DialogSizeMemory.IsSuspended = true;
            var request = new DispatchPrepopulateRequest(
                ResourceType: DispatchResourceType.PLANT_WORKFORCE,
                TemplateId: "pw-routine-compliance",
                LocationId: "TUR-001",
                Priority: DispatchPriority.SCHEDULE);
            var win = new DispatchOrderWindow(session, request)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -32000,
                Top = -32000,
                ShowActivated = false,
                ShowInTaskbar = false
            };
            try
            {
                win.Show();
                win.UpdateLayout();
                win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);

                var vm = Assert.IsType<DispatchOrderViewModel>(win.DataContext);
                var combo = FindVisualDescendantByName<ComboBox>(win, "WP_TICKET_ASSIGNEE_COMBO");
                Assert.NotNull(combo);

                var initial = Assert.IsType<TicketCrewAssigneeChoice>(combo!.SelectedItem);
                Assert.True(initial.IsAutoAssigned);

                vm.SelectedResponderGroup = DispatchResponderGroup.EXTERNAL_CONTRACTOR;
                win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                var contractor = Assert.IsType<TicketCrewAssigneeChoice>(combo.SelectedItem);
                Assert.False(contractor.IsAutoAssigned);
                Assert.Equal(CrewExperiencePolicy.ContractWindTechCrewId, contractor.CrewId);

                vm.SelectedResponderGroup = DispatchResponderGroup.PLANT_WORKFORCE;
                win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                var restored = Assert.IsType<TicketCrewAssigneeChoice>(combo.SelectedItem);
                Assert.True(restored.IsAutoAssigned);
                Assert.Same(TicketCrewAssigneeChoice.AutoAssigned, restored);
                Assert.Same(TicketCrewAssigneeChoice.AutoAssigned, vm.SelectedCrewAssignee);
            }
            finally
            {
                win.Close();
                DialogSizeMemory.IsSuspended = prevSuspended;
            }
        });
    }

    private static T? FindVisualDescendantByName<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T fe && string.Equals(fe.Name, name, StringComparison.Ordinal))
            {
                return fe;
            }
            var found = FindVisualDescendantByName<T>(child, name);
            if (found is not null)
            {
                return found;
            }
        }
        return null;
    }

    [Fact]
    public async Task MainWindow_AlertsDebugLine_IsCollapsedWhenDebugOff_AndTogglesLive()
    {
        var seedEvents = new List<EventEnvelope>
        {
            new("dbg-crit-1", 1, EngineId.TURBINE_SUBSYSTEMS, "TUR-001", "GEARBOX_OIL_LEVEL_LOW",
                AlarmSeverity.CRITICAL, EventVisibility.PLAYER_SCADA, "GEAR-401",
                "Gearbox sump oil level at 12.4% (below critical threshold). Active power capped.")
        };
        await using var session = CreateLiveSession(initialAlarms: seedEvents);
        WpfTestStaRunner.Run(() =>
        {
            bool prevSuspended = DialogSizeMemory.IsSuspended;
            DialogSizeMemory.IsSuspended = true;
            using var audio = new ScadaAudioService(enableDispatcherTimer: false, suppressAllPlayback: true);
            var main = new MainWindow(session, enableDebugTags: false, audioService: audio)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -32000,
                Top = -32000,
                Width = 1480,
                Height = 860,
                ShowActivated = false,
                ShowInTaskbar = false,
                PersistWindowPlacementOnClose = false
            };
            try
            {
                main.Show();
                main.UpdateLayout();
                var vm = Assert.IsType<ScadaMainViewModel>(main.DataContext);
                Assert.NotEmpty(vm.ActiveAlarms);
                vm.ToggleAlertRowExpansion(vm.ActiveAlarms[0]);
                main.UpdateLayout();
                main.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);

                var debugBlock = FindVisualDescendant<TextBlock>(main, tb => tb.Text.StartsWith("[-debug-ui]", StringComparison.Ordinal));
                Assert.NotNull(debugBlock);
                Assert.Equal(Visibility.Collapsed, debugBlock!.Visibility);

                vm.SetDebugModeEnabled(true);
                main.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                Assert.Equal(Visibility.Visible, debugBlock.Visibility);

                vm.SetDebugModeEnabled(false);
                main.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                Assert.Equal(Visibility.Collapsed, debugBlock.Visibility);
            }
            finally
            {
                main.Close();
                DialogSizeMemory.IsSuspended = prevSuspended;
            }
        });
    }

    private static T? FindVisualDescendant<T>(DependencyObject root, Func<T, bool> predicate) where T : DependencyObject
    {
        int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T match && predicate(match))
            {
                return match;
            }
            var found = FindVisualDescendant(child, predicate);
            if (found is not null)
            {
                return found;
            }
        }
        return null;
    }

    [Fact]
    public void Phase3_CaptureMainWindowAndReportsDetail_ThreeThemes_WhenRequested()
    {
        string? outDir = Environment.GetEnvironmentVariable("WINDPARK_PHASE3_CAPTURE_DIR");
        if (string.IsNullOrWhiteSpace(outDir)) return;
        Directory.CreateDirectory(outDir);

        var prevTheme = ScadaThemeManager.CurrentMode;
        WpfTestStaRunner.Run(() =>
        {
            using var audio = new ScadaAudioService(enableDispatcherTimer: false, suppressAllPlayback: true);
            var seedEvents = new List<EventEnvelope>
            {
                new("p3-crit-1", 1, EngineId.TURBINE_SUBSYSTEMS, "TUR-001", "GEARBOX_OIL_LEVEL_LOW",
                    AlarmSeverity.CRITICAL, EventVisibility.PLAYER_SCADA, "GEAR-401",
                    "Gearbox sump oil level at 12.4% (below critical threshold). Active power capped."),
                new("p3-warn-1", 1, EngineId.PLANT_BESS_GRID, "FDR-002", "FEEDER_BREAKER_OPEN",
                    AlarmSeverity.WARNING, EventVisibility.PLAYER_SCADA, "ELEC-204",
                    "Collector breaker FDR-002 is OPEN. Downstream turbines isolated."),
                new("p3-msg-1", 1, EngineId.WORK_FLEET_EMERGENCY, "PLT-01", "CREW_ARRIVED_ON_SITE",
                    AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "CREW-102",
                    "Crew PLT-01 on site at SUB-001 gate.",
                    new Dictionary<string, string> { ["unitCode"] = "PLT-01" })
            };
            var session = CreateLiveSession(zeroBess: false, initialAlarms: seedEvents);
            try
            {
                foreach (var (mode, slug) in new[]
                {
                    (UiThemeMode.GraphiteDark, "dark"),
                    (UiThemeMode.Warm, "warm"),
                    (UiThemeMode.WinCcLight, "light")
                })
                {
                    ScadaThemeManager.ApplyTheme(mode, forceBroadcast: true);
                    var main = new MainWindow(session, enableDebugTags: false, audioService: audio)
                    {
                        Width = 1480,
                        Height = 860,
                        PersistWindowPlacementOnClose = false
                    };
                    var vm = (ScadaMainViewModel)main.DataContext;
                    vm.ResetAllSensorFilters();
                    var tabs = (TabControl)main.FindName("WP_TABS_CONTROL");
                    tabs.SelectedIndex = 1; // Sensors tab
                    var senGrid = (DataGrid)main.FindName("WP_SCADA_SENSORS_GRID");
                    if (vm.ScadaSensors.Count > 1)
                    {
                        session.SetSensorWatched(vm.ScadaSensors[0].SensorId, true);
                        vm.RefreshScadaSensors(session.CurrentSnapshot);
                        senGrid.SelectedIndex = 2;
                    }
                    vm.LogNoteDraftText = "Shift started cleanly.";
                    vm.PostLogNoteCommand.Execute(null);
                    try
                    {
                        var rtb = WpfVisualCaptureHelper.ShowAndCaptureWindow(main, Path.Combine(outDir, $"phase3-mainwindow-{slug}.png"));
                        if (mode == UiThemeMode.GraphiteDark) WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb, "Phase3 Dark");
                        else if (mode == UiThemeMode.Warm) WpfVisualCaptureHelper.AssertWarmScadaSurface(rtb, "Phase3 Warm");
                        else WpfVisualCaptureHelper.AssertLightScadaSurface(rtb, "Phase3 Light");

                        if (mode == UiThemeMode.GraphiteDark)
                        {
                            tabs.SelectedIndex = 4; // Log tab
                            WpfVisualCaptureHelper.CaptureRenderedWindow(main, Path.Combine(outDir, "phase3-mainwindow-log-dark.png"));
                        }
                    }
                    finally
                    {
                        main.Close();
                    }

                    if (mode is UiThemeMode.GraphiteDark or UiThemeMode.Warm)
                    {
                        var repWin = new ReportsDetailWindow(session) { Width = 1180, Height = 720 };
                        try
                        {
                            repWin.SelectTab(1); // Sensors Directory
                            var repGrid = (DataGrid)repWin.FindName("WP_REPDET_SENSORS_GRID");
                            repGrid.SelectedIndex = 2;
                            WpfVisualCaptureHelper.ShowAndCaptureWindow(repWin, Path.Combine(outDir, $"phase3-reports-detail-{slug}.png"));
                        }
                        finally
                        {
                            repWin.Close();
                        }
                    }
                }
            }
            finally
            {
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
                ScadaThemeManager.ApplyTheme(prevTheme, forceBroadcast: true);
            }
        });
    }
}
