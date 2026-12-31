using System.IO;
using System.Windows;
using System.Windows.Controls;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Presets;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Persistence;
using WindPark.UI.Audio;
using WindPark.UI.Settings;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class Phase6BatchBAndGlobalComplianceTests
{
    private static string RepoRoot => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    private static (SimulationSessionHost Session, LoadedMapBundle Bundle) CreateLiveSession(string mapId = "nebraska-great-plains")
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.6);
        var orch = new SimulationOrchestrator(42178UL, 1, world, [], enforceWallClockWatchdog: false);
        var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId, debugUiEnabled: false);
        return (session, bundle);
    }

    [Fact]
    public void EntireUiTree_HasZeroBareUpRightArrows_ZeroLegacyTeal_ZeroBlueButtons_AndZeroIsLightModeCallers()
    {
        string uiDir = Path.Combine(RepoRoot, "src", "ui");
        var violations = new List<string>();

        foreach (string path in Directory.EnumerateFiles(uiDir, "*.*", SearchOption.AllDirectories))
        {
            if (path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                || path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string ext = Path.GetExtension(path);
            if (!ext.Equals(".xaml", StringComparison.OrdinalIgnoreCase)
                && !ext.Equals(".cs", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string rel = Path.GetRelativePath(uiDir, path).Replace('\\', '/');
            string text = File.ReadAllText(path);

            if (text.Contains("\u2197", StringComparison.Ordinal))
            {
                violations.Add($"{rel}: contains bare '\u2197' arrow (use Option A IconOpenInNewGeometry).");
            }
            if (text.Contains("#2DD4BF", StringComparison.OrdinalIgnoreCase))
            {
                violations.Add($"{rel}: contains legacy teal '#2DD4BF'.");
            }
            if (ext.Equals(".xaml", StringComparison.OrdinalIgnoreCase)
                && (text.Contains("ScadaAccentButtonStyle", StringComparison.Ordinal)
                    || text.Contains("ScadaPrimaryButtonStyle", StringComparison.Ordinal)))
            {
                violations.Add($"{rel}: contains non-neutral button style (use ScadaButtonStyle or ScadaProceedButtonStyle).");
            }
            if (ext.Equals(".cs", StringComparison.OrdinalIgnoreCase)
                && !rel.Equals("Theme/ScadaThemeManager.cs", StringComparison.OrdinalIgnoreCase)
                && text.Contains("IsLightMode", StringComparison.Ordinal))
            {
                violations.Add($"{rel}: contains binary IsLightMode check (use 3-way ScadaThemeManager.CurrentMode).");
            }
        }

        string farmExp = File.ReadAllText(Path.Combine(uiDir, "FarmExpansionWindow.xaml"));
        Assert.DoesNotContain("DrawingBrush", farmExp, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Hazard", farmExp, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Stripe", farmExp, StringComparison.OrdinalIgnoreCase);

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void Settings_PlantSettingsSection_SupportsAllThreeThemes_AndAudioCatalogIncludesInboxMessage()
    {
        var inboxDef = ScadaAudioCatalog.Get(ScadaAudioSoundId.INBOX_MESSAGE);
        Assert.Equal("inbox_message", inboxDef.Key);

        string tempDir = Path.Combine(Path.GetTempPath(), "windpark-phase6-audio-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var prev = ScadaThemeManager.CurrentMode;
        try
        {
            var store = new UserSettingsStore(Path.Combine(tempDir, "settings.json"));
            using var audioSvc = new ScadaAudioService(store);
            var audioVm = new AudioSettingsViewModel(audioSvc, static _ => { });
            Assert.Contains(audioVm.AlarmSounds.Concat(audioVm.TactileSounds), r => r.SoundId == ScadaAudioSoundId.INBOX_MESSAGE);

            WpfTestStaRunner.Run(() =>
            {
                var section = new PlantSettingsSection();
                var host = new Window
                {
                    Width = 720,
                    Height = 400,
                    Content = section,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -3400,
                    Top = 0,
                    ShowActivated = false,
                    ShowInTaskbar = false
                };
                try
                {
                    host.Show();
                    var darkBtn = Assert.IsType<Button>(section.FindName("WP_SETTINGS_THEME_DARK_BTN"));
                    var warmBtn = Assert.IsType<Button>(section.FindName("WP_SETTINGS_THEME_WARM_BTN"));
                    var lightBtn = Assert.IsType<Button>(section.FindName("WP_SETTINGS_THEME_LIGHT_BTN"));

                    ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                    host.UpdateLayout();
                    Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, ActionButton.GetState(darkBtn));
                    Assert.NotEqual(ActionButtonLifecycleState.CONFIRMED_SELECTED, ActionButton.GetState(warmBtn));
                    Assert.NotEqual(ActionButtonLifecycleState.CONFIRMED_SELECTED, ActionButton.GetState(lightBtn));

                    ScadaThemeManager.ApplyTheme(UiThemeMode.Warm, forceBroadcast: true);
                    host.UpdateLayout();
                    Assert.NotEqual(ActionButtonLifecycleState.CONFIRMED_SELECTED, ActionButton.GetState(darkBtn));
                    Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, ActionButton.GetState(warmBtn));
                    Assert.NotEqual(ActionButtonLifecycleState.CONFIRMED_SELECTED, ActionButton.GetState(lightBtn));

                    ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight, forceBroadcast: true);
                    host.UpdateLayout();
                    Assert.NotEqual(ActionButtonLifecycleState.CONFIRMED_SELECTED, ActionButton.GetState(darkBtn));
                    Assert.NotEqual(ActionButtonLifecycleState.CONFIRMED_SELECTED, ActionButton.GetState(warmBtn));
                    Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, ActionButton.GetState(lightBtn));
                }
                finally
                {
                    host.Close();
                }
            });
        }
        finally
        {
            ScadaThemeManager.ApplyTheme(prev, forceBroadcast: true);
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void MainWindow_SiteOverview_HeaderButtons_MatchPhase6OrderAndHistorianLabel()
    {
        string xaml = File.ReadAllText(Path.Combine(RepoRoot, "src", "ui", "MainWindow.xaml"));
        int start = xaml.IndexOf("x:Name=\"WP_MAP_HEADER\"", StringComparison.Ordinal);
        Assert.True(start >= 0);
        int end = xaml.IndexOf("x:Name=\"WP_MAP_VIEWPORT\"", start, StringComparison.Ordinal);
        Assert.True(end > start);
        string header = xaml[start..end];

        int iWakes = header.IndexOf("x:Name=\"WP_MAP_WAKE_TOGGLE\"", StringComparison.Ordinal);
        int iSpark = header.IndexOf("x:Name=\"WP_MAP_WINDSPARK_TOGGLE\"", StringComparison.Ordinal);
        int iHist = header.IndexOf("x:Name=\"WP_MAP_DASHBOARDS_BTN\"", StringComparison.Ordinal);
        int iReset = header.IndexOf("x:Name=\"WP_MAP_RESET_VIEW\"", StringComparison.Ordinal);
        int iPopout = header.IndexOf("x:Name=\"WP_MAP_POPOUT_BTN\"", StringComparison.Ordinal);

        Assert.True(iWakes >= 0 && iWakes < iSpark && iSpark < iHist && iHist < iReset && iReset < iPopout,
            "Site Overview button order must be: Wakes, Wind Spark, Historian..., Reset View, Pop-Out.");
        Assert.Contains("Text=\"Historian...\"", header, StringComparison.Ordinal);
        Assert.DoesNotContain("Text=\"Dashboards...\"", header, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Phase6_BatchBAndDialogs_CaptureThreeThemes_WhenRequested()
    {
        string? captureDir = Environment.GetEnvironmentVariable("WINDPARK_CAPTURE_VERIFY_DIR");
        if (string.IsNullOrWhiteSpace(captureDir))
        {
            return;
        }

        Directory.CreateDirectory(captureDir);
        string tempDir = Path.Combine(Path.GetTempPath(), "windpark-phase6-cap-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        var (session, _) = CreateLiveSession();
        var store = new UserSettingsStore(Path.Combine(tempDir, "settings.json"));
        using var audioSvc = new ScadaAudioService(store);
        var saveRepo = new SaveSlotRepository(Path.Combine(tempDir, "saves"));
        var prevTheme = ScadaThemeManager.CurrentMode;

        try
        {
            await using (session)
            {
                var turbines = session.CurrentSnapshot.TurbineFleet.Turbines;
                WpfTestStaRunner.Run(() =>
                {
                    foreach (var (mode, suffix) in new[]
                    {
                        (UiThemeMode.GraphiteDark, "dark"),
                        (UiThemeMode.Warm, "warm"),
                        (UiThemeMode.WinCcLight, "light")
                    })
                    {
                        ScadaThemeManager.ApplyTheme(mode, forceBroadcast: true);

                        (string Slug, Func<Window> Factory)[] targets =
                        [
                            ("farm-expansion", () => new FarmExpansionWindow(session)),
                            ("financial-report", () => new FinancialReportWindow(session)),
                            ("contracts", () => new ContractsWindow(session)),
                            ("crew-status", () => new CrewResourceStatusWindow(session)),
                            ("logistics", () => new LogisticsStatusWindow(session)),
                            ("settings-plant", () => new SettingsWindow(audioSvc, "plant", session)),
                            ("help", () => new ControlRoomHelpWindow(session)),
                            ("game-menu", () => new GameMenuWindow(saveRepo, isStartupLaunch: true, audioService: audioSvc)),
                            ("add-log-note", () => new AddLogNoteWindow(turbines)),
                            ("post-open-pos", () => new PostOpenPositionDialog(session)),
                            ("scada-message", () => new ScadaMessageDialog("Test Notice", "Verify 3-theme canonical dialog chrome.", "SYSTEM NOTICE")),
                            ("confirm-action", () => new ConfirmActionDialog("Confirm LOTO Removal", "TUR-001", "Confirm personnel are clear before removing lock."))
                        ];

                        foreach (var (slug, factory) in targets)
                        {
                            var win = factory();
                            try
                            {
                                string outPath = Path.Combine(captureDir, $"phase6-{slug}-{suffix}.png");
                                var rtb = WpfVisualCaptureHelper.ShowAndCaptureWindow(win, outPath);
                                if (mode == UiThemeMode.GraphiteDark)
                                    WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb, $"{slug} ({suffix})");
                                else if (mode == UiThemeMode.Warm)
                                    WpfVisualCaptureHelper.AssertWarmScadaSurface(rtb, $"{slug} ({suffix})");
                                else
                                    WpfVisualCaptureHelper.AssertLightScadaSurface(rtb, $"{slug} ({suffix})");
                            }
                            finally
                            {
                                win.Close();
                            }
                        }
                    }
                });
            }
        }
        finally
        {
            ScadaThemeManager.ApplyTheme(prevTheme, forceBroadcast: true);
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
