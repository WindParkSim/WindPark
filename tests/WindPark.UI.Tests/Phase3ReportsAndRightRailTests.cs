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

    private static SimulationSessionHost CreateLiveSession(bool zeroBess = false)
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
        return new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId, debugUiEnabled: false);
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
    public void Phase3_CaptureMainWindowAndReportsDetail_ThreeThemes_WhenRequested()
    {
        string? outDir = Environment.GetEnvironmentVariable("WINDPARK_PHASE3_CAPTURE_DIR");
        if (string.IsNullOrWhiteSpace(outDir)) return;
        Directory.CreateDirectory(outDir);

        var prevTheme = ScadaThemeManager.CurrentMode;
        WpfTestStaRunner.Run(() =>
        {
            using var audio = new ScadaAudioService(enableDispatcherTimer: false, suppressAllPlayback: true);
            var session = CreateLiveSession(zeroBess: false);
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
                    var tabs = (TabControl)main.FindName("WP_TABS_CONTROL");
                    tabs.SelectedIndex = 1; // Sensors tab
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
