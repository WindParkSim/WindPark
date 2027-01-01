using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Persistence;
using WindPark.UI.Audio;
using WindPark.UI.Controls;
using WindPark.UI.Rendering;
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
            try { Directory.Delete(tempDir, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* best-effort temp cleanup */ }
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
    public void ScadaWindowMenuBar_HasAllThreeThemes_AndSyncsCheckedState()
    {
        var prev = ScadaThemeManager.CurrentMode;
        try
        {
            WpfTestStaRunner.Run(() =>
            {
                var menuBar = new ScadaWindowMenuBar();
                var host = new Window
                {
                    Width = 600,
                    Height = 300,
                    Content = new DockPanel { Children = { menuBar } },
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -3400,
                    Top = 0,
                    ShowActivated = false,
                    ShowInTaskbar = false
                };
                try
                {
                    host.Show();
                    var viewMenu = menuBar.Items.OfType<MenuItem>().Single(m => Equals(m.Header, "_View"));
                    var themeItems = viewMenu.Items.OfType<MenuItem>()
                        .Where(m => m.Header is string s && s.StartsWith("Theme: ", StringComparison.Ordinal))
                        .ToList();

                    Assert.Equal(3, themeItems.Count);
                    Assert.Equal("Theme: Dark", themeItems[0].Header);
                    Assert.Equal("Theme: Warm", themeItems[1].Header);
                    Assert.Equal("Theme: Light", themeItems[2].Header);

                    foreach (var item in themeItems)
                    {
                        Assert.NotNull(ScadaMenu.GetIconData(item));
                        Assert.Equal(ScadaMenuSelectionKind.RadioDot, ScadaMenu.GetSelectionKind(item));
                    }

                    ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                    Assert.True(themeItems[0].IsChecked);
                    Assert.False(themeItems[1].IsChecked);
                    Assert.False(themeItems[2].IsChecked);

                    ScadaThemeManager.ApplyTheme(UiThemeMode.Warm, forceBroadcast: true);
                    Assert.False(themeItems[0].IsChecked);
                    Assert.True(themeItems[1].IsChecked);
                    Assert.False(themeItems[2].IsChecked);

                    ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight, forceBroadcast: true);
                    Assert.False(themeItems[0].IsChecked);
                    Assert.False(themeItems[1].IsChecked);
                    Assert.True(themeItems[2].IsChecked);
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
        }
    }

    [Fact]
    public void AllReferencedScadaIconKeys_ExistInScadaTheme_AndAllCreateActionItemsHaveValidIcons()
    {
        string uiDir = Path.Combine(RepoRoot, "src", "ui");
        string themeXaml = File.ReadAllText(Path.Combine(uiDir, "Theme", "ScadaTheme.xaml"));
        var defined = Regex.Matches(themeXaml, @"x:Key=""(ScadaIcon[^""]+)""")
            .Select(m => m.Groups[1].Value)
            .ToHashSet(StringComparer.Ordinal);

        var missing = new List<string>();
        var actionItemMissingIcon = new List<string>();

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

            foreach (Match m in Regex.Matches(text, @"ScadaIcon[A-Za-z0-9_]+"))
            {
                string key = m.Value;
                if (key == "ScadaIcons")
                {
                    continue;
                }
                if (!defined.Contains(key))
                {
                    missing.Add($"{rel}: missing Geometry resource '{key}' in ScadaTheme.xaml");
                }
            }

            if (ext.Equals(".cs", StringComparison.OrdinalIgnoreCase)
                && !rel.Equals("Controls/ScadaWindowMenuBar.cs", StringComparison.OrdinalIgnoreCase))
            {
                const string marker = "CreateActionItem(";
                int idx = 0;
                while ((idx = text.IndexOf(marker, idx, StringComparison.Ordinal)) >= 0)
                {
                    int start = idx + marker.Length;
                    int depth = 1;
                    int pos = start;
                    while (pos < text.Length && depth > 0)
                    {
                        if (text[pos] == '(') depth++;
                        else if (text[pos] == ')') depth--;
                        pos++;
                    }
                    string args = text[start..Math.Max(start, pos - 1)];
                    var iconMatch = Regex.Match(args, @"""(ScadaIcon[A-Za-z0-9_]+)""");
                    if (!iconMatch.Success || !defined.Contains(iconMatch.Groups[1].Value))
                    {
                        actionItemMissingIcon.Add($"{rel}: CreateActionItem missing valid ScadaIcon* key -> {args}");
                    }
                    idx = pos;
                }
            }
        }

        Assert.True(missing.Count == 0, string.Join(Environment.NewLine, missing));
        Assert.True(actionItemMissingIcon.Count == 0, string.Join(Environment.NewLine, actionItemMissingIcon));
    }

    [Fact]
    public async Task PlantPoliciesViewModel_ManualPoiCap_RejectsNegativeNonFiniteAndOutOfRangeValues()
    {
        var (session, _) = CreateLiveSession();
        await using (session)
        {
            using var vm = new PlantPoliciesViewModel(session);

            foreach (string bad in new[] { "-23432343323", "-1", "2000.1", "999999", "NaN", "Infinity", "-Infinity", "abc" })
            {
                vm.ManualPoiCapText = bad;
                vm.ApplyManualPoiCapCommand.Execute(null);
                Assert.Contains("0 and 2000 MW", vm.StatusMessageText, StringComparison.Ordinal);
                Assert.NotEqual(ActionButtonLifecycleState.EXECUTING, vm.SetPoiCapActionState);
            }

            foreach (string valid in new[] { "0", "12.5", "2000" })
            {
                vm.ManualPoiCapText = valid;
                vm.ApplyManualPoiCapCommand.Execute(null);
                Assert.DoesNotContain("0 and 2000 MW", vm.StatusMessageText, StringComparison.Ordinal);
                Assert.Equal(ActionButtonLifecycleState.EXECUTING, vm.SetPoiCapActionState);

                vm.ClearManualPoiCapCommand.Execute(null);
                Assert.Equal(string.Empty, vm.ManualPoiCapText);
            }
        }
    }

    [Fact]
    public void AllThreeThemes_UseQuietNeutralNominalBrushes_ZeroGreenNominal()
    {
        static int Chroma(Color c) => Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B));

        foreach (var (name, pal) in new[]
        {
            ("GraphiteDark", ScadaThemePalette.GraphiteDark),
            ("WarmSoft", ScadaThemePalette.WarmSoft),
            ("WinCcLight", ScadaThemePalette.WinCcLight)
        })
        {
            Color nom = pal.AccentNominal.Color;
            Color nomBg = pal.AccentNomBg.Color;
            Assert.True(Chroma(nom) <= 35, $"{name} AccentNominal ({nom}) is not neutral grey/slate (chroma={Chroma(nom)}).");
            Assert.True(Chroma(nomBg) <= 35, $"{name} AccentNomBg ({nomBg}) is not neutral grey/slate (chroma={Chroma(nomBg)}).");
        }

        // Preserve IEC 60073 physical green annunciator lamps across all 3 themes.
        string themeDir = Path.Combine(RepoRoot, "src", "ui", "Theme");
        foreach (string file in new[] { "ScadaTheme.Dark.xaml", "ScadaTheme.Warm.xaml", "ScadaTheme.Light.xaml" })
        {
            string xaml = File.ReadAllText(Path.Combine(themeDir, file));
            Assert.Contains("x:Key=\"ScadaIecGreenLitBrush\" Color=\"#22C55E\"", xaml, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void WarmAndLight_NominalBadgeBg_IsDistinctFromButtonBg()
    {
        static double RgbDistance(Color a, Color b)
        {
            int dr = a.R - b.R;
            int dg = a.G - b.G;
            int db = a.B - b.B;
            return Math.Sqrt((dr * dr) + (dg * dg) + (db * db));
        }

        double darkDist = RgbDistance(ScadaThemePalette.GraphiteDark.AccentNomBg.Color, ScadaThemePalette.GraphiteDark.BgBtn.Color);
        double warmDist = RgbDistance(ScadaThemePalette.WarmSoft.AccentNomBg.Color, ScadaThemePalette.WarmSoft.BgBtn.Color);
        double lightDist = RgbDistance(ScadaThemePalette.WinCcLight.AccentNomBg.Color, ScadaThemePalette.WinCcLight.BgBtn.Color);

        Assert.True(darkDist >= 8.0, $"GraphiteDark AccentNomBg too close to BgBtn (dist={darkDist:F1}).");
        Assert.True(warmDist >= 14.0, $"WarmSoft AccentNomBg too close to BgBtn (dist={warmDist:F1}).");
        Assert.True(lightDist >= 14.0, $"WinCcLight AccentNomBg too close to BgBtn (dist={lightDist:F1}).");
    }

    [Fact]
    public async Task OptionALoto_ZebraBrushAndPadlockOverlays_RenderAcrossStatusBarMapMimicAndSwitchyard()
    {
        string themeDir = Path.Combine(RepoRoot, "src", "ui", "Theme");
        foreach (string file in new[] { "ScadaTheme.Dark.xaml", "ScadaTheme.Warm.xaml", "ScadaTheme.Light.xaml" })
        {
            string xaml = File.ReadAllText(Path.Combine(themeDir, file));
            Assert.Contains("x:Key=\"ScadaLotoZebraBrush\"", xaml, StringComparison.Ordinal);
        }

        Assert.True(ScadaThemePalette.GraphiteDark.LotoZebraBrush.IsFrozen);
        Assert.True(ScadaThemePalette.WarmSoft.LotoZebraBrush.IsFrozen);
        Assert.True(ScadaThemePalette.WinCcLight.LotoZebraBrush.IsFrozen);

        var (session, _) = CreateLiveSession();
        var prev = ScadaThemeManager.CurrentMode;
        try
        {
            await using (session)
            {
                var baseSnap = session.CurrentSnapshot;
                var turbines = baseSnap.TurbineFleet.Turbines.ToList();
                Assert.True(turbines.Count >= 3);

                turbines[0] = turbines[0] with { OperationalState = TurbineOperationalState.NOMINAL, ActivePowerMw = 2.8, BreakerClosed = true, ParkedByOperator = false, LotoLocked = false, ThermalDerateActive = false };
                turbines[1] = turbines[1] with { OperationalState = TurbineOperationalState.STANDBY, ActivePowerMw = 0.0, BreakerClosed = true, ParkedByOperator = false, LotoLocked = false, ThermalDerateActive = false };
                turbines[2] = turbines[2] with { OperationalState = TurbineOperationalState.LOTO_MAINTENANCE, ActivePowerMw = 0.0, BreakerClosed = false, ParkedByOperator = true, LotoLocked = true, ThermalDerateActive = false };
                if (turbines.Count >= 5)
                {
                    turbines[3] = turbines[3] with { OperationalState = TurbineOperationalState.CURTAILMENT, ActivePowerMw = 1.2, BreakerClosed = true, ParkedByOperator = false, LotoLocked = false, ThermalDerateActive = false };
                    turbines[4] = turbines[4] with { OperationalState = TurbineOperationalState.DERATED, ThermalDerateActive = true, ActivePowerMw = 1.5, BreakerClosed = true, ParkedByOperator = false, LotoLocked = false };
                }

                var elecAssets = (baseSnap.PlantBessGrid.ElectricalAssets ?? []).ToList();
                if (elecAssets.Count > 0)
                {
                    elecAssets[0] = elecAssets[0] with { BreakerClosed = false, LotoLocked = true };
                }

                var lotoSnap = baseSnap with
                {
                    TurbineFleet = baseSnap.TurbineFleet with { Turbines = turbines },
                    PlantBessGrid = baseSnap.PlantBessGrid with { ElectricalAssets = elecAssets }
                };

                WpfTestStaRunner.Run(() =>
                {
                    var bar = new ScadaStatusBar { BadgeText = "NOMINAL", Severity = ScadaStatusSeverity.Nominal };
                    Assert.Equal(Visibility.Collapsed, bar.LotoIconVisibility);
                    bar.Severity = ScadaStatusSeverity.Loto;
                    bar.BadgeText = "LOTO";
                    Assert.Equal(Visibility.Visible, bar.LotoIconVisibility);

                    ScadaThemeManager.ApplyTheme(UiThemeMode.Warm, forceBroadcast: true);

                    // Site Overview: solid Running vs. hollow Parked + LOTO_PADLOCK
                    var mapCanvas = new Canvas { Width = 780, Height = 460 };
                    mapCanvas.Measure(new Size(780, 460));
                    mapCanvas.Arrange(new Rect(0, 0, 780, 460));
                    new SiteWakeMapRenderer().Render(mapCanvas, lotoSnap, selectedTurbineId: null, wakeConeMode: 1, zoom: 1.0, panX: 0, panY: 0, speedMultiplier: 1.0, force: true);

                    Assert.Contains(mapCanvas.Children.OfType<Border>(), b => Equals(b.Tag, LotoVisualHelper.PadlockTag));
                    var nodeCircles = mapCanvas.Children.OfType<System.Windows.Shapes.Ellipse>()
                        .Where(e => Math.Abs(e.Width - 17.0) < 0.01)
                        .ToList();
                    Assert.True(nodeCircles.Count >= 3);
                    var runningFill = ((SolidColorBrush)nodeCircles[0].Fill).Color;
                    var parkedFill = ((SolidColorBrush)nodeCircles[1].Fill).Color;
                    Assert.NotEqual(runningFill, parkedFill);
                    Assert.Equal(ScadaThemeManager.CurrentPalette.BgWell.Color, parkedFill);

                    // Plant & Grid Mimic: LOTO padlock on turbine &/or breaker
                    var mimicCanvas = new Canvas { Width = 860, Height = 430 };
                    mimicCanvas.Measure(new Size(860, 430));
                    mimicCanvas.Arrange(new Rect(0, 0, 860, 430));
                    var mimicRenderer = new PlantGridDiagramRenderer();
                    mimicRenderer.Render(mimicCanvas, lotoSnap);
                    Assert.True(HasPadlockTag(mimicCanvas), "PlantGridDiagramRenderer must render LOTO_PADLOCK badge for LOTO turbine/breaker.");

                    // Switchyard One-Line: LOTO padlock on locked breaker
                    if (elecAssets.Count > 0)
                    {
                        var swCanvas = new Canvas { Width = 860, Height = 260 };
                        swCanvas.Measure(new Size(860, 260));
                        swCanvas.Arrange(new Rect(0, 0, 860, 260));
                        new SwitchyardOneLineRenderer().Render(swCanvas, lotoSnap, _ => { });
                        Assert.True(HasPadlockTag(swCanvas), "SwitchyardOneLineRenderer must render LOTO_PADLOCK badge for LOTO breaker.");
                    }

                    string? captureDir = Environment.GetEnvironmentVariable("WINDPARK_CAPTURE_VERIFY_DIR");
                    if (!string.IsNullOrWhiteSpace(captureDir))
                    {
                        Directory.CreateDirectory(captureDir);
                        foreach (var (mode, suffix) in new[]
                        {
                            (UiThemeMode.GraphiteDark, "dark"),
                            (UiThemeMode.Warm, "warm"),
                            (UiThemeMode.WinCcLight, "light")
                        })
                        {
                            ScadaThemeManager.ApplyTheme(mode, forceBroadcast: true);
                            CaptureCanvasHost($"loto-sitemap-{suffix}", 780, 460, c =>
                                new SiteWakeMapRenderer().Render(c, lotoSnap, selectedTurbineId: turbines[0].TurbineId, wakeConeMode: 1, zoom: 1.0, panX: 0, panY: 0, speedMultiplier: 1.0, force: true), captureDir);
                            CaptureCanvasHost($"loto-mimic-{suffix}", 920, 440, c =>
                                new PlantGridDiagramRenderer().Render(c, lotoSnap), captureDir);
                            if (elecAssets.Count > 0)
                            {
                                CaptureCanvasHost($"loto-switchyard-{suffix}", 860, 260, c =>
                                    new SwitchyardOneLineRenderer().Render(c, lotoSnap, _ => { }), captureDir);
                            }
                        }
                    }
                });
            }
        }
        finally
        {
            ScadaThemeManager.ApplyTheme(prev, forceBroadcast: true);
        }
    }

    private static void CaptureCanvasHost(string slug, double w, double h, Action<Canvas> draw, string captureDir)
    {
        var canvas = new Canvas { Width = w, Height = h, Background = ScadaThemeManager.CurrentPalette.BgCanvas };
        var host = new Window
        {
            Width = w + 24,
            Height = h + 46,
            Content = canvas,
            Background = ScadaThemeManager.CurrentPalette.BgCanvas,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -3400,
            Top = 0,
            ShowActivated = false,
            ShowInTaskbar = false
        };
        try
        {
            host.Show();
            host.UpdateLayout();
            draw(canvas);
            host.UpdateLayout();
            WpfVisualCaptureHelper.CaptureRenderedWindow(host, Path.Combine(captureDir, $"{slug}.png"));
        }
        finally
        {
            host.Close();
        }
    }

    private static bool HasPadlockTag(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement fe && Equals(fe.Tag, LotoVisualHelper.PadlockTag))
            {
                return true;
            }
            if (HasPadlockTag(child))
            {
                return true;
            }
        }
        return false;
    }

    [Fact]
    public async Task TurbineStateTaxonomy_MatchesSixTierStandardAcrossMatrixBannerMapAndMimic()
    {
        var (session, _) = CreateLiveSession();
        var prev = ScadaThemeManager.CurrentMode;
        try
        {
            await using (session)
            {
                var baseUnit = session.CurrentSnapshot.TurbineFleet.Turbines[0];

                foreach (var mode in new[] { UiThemeMode.GraphiteDark, UiThemeMode.Warm, UiThemeMode.WinCcLight })
                {
                    ScadaThemeManager.ApplyTheme(mode, forceBroadcast: true);
                    var pal = ScadaThemeManager.CurrentPalette;

                    var nominal = baseUnit with { OperationalState = TurbineOperationalState.NOMINAL, ActivePowerMw = 2.8, BreakerClosed = true, ParkedByOperator = false, LotoLocked = false, ThermalDerateActive = false };
                    var parked = baseUnit with { OperationalState = TurbineOperationalState.PITCH_TO_FEATHER, ActivePowerMw = 0.0, BreakerClosed = false, ParkedByOperator = true, LotoLocked = false, ThermalDerateActive = false };
                    var standby = baseUnit with { OperationalState = TurbineOperationalState.STANDBY, ActivePowerMw = 0.0, BreakerClosed = true, ParkedByOperator = false, LotoLocked = false, ThermalDerateActive = false };
                    var curtailed = baseUnit with { OperationalState = TurbineOperationalState.CURTAILMENT, ActivePowerMw = 1.2, BreakerClosed = true, ParkedByOperator = false, LotoLocked = false, ThermalDerateActive = false };
                    var derated = baseUnit with { OperationalState = TurbineOperationalState.DERATED, DerateCapPct = 70.0, ActivePowerMw = 1.8, BreakerClosed = true, ParkedByOperator = false, LotoLocked = false, ThermalDerateActive = false };
                    var loto = baseUnit with { OperationalState = TurbineOperationalState.LOTO_MAINTENANCE, ActivePowerMw = 0.0, BreakerClosed = false, ParkedByOperator = true, LotoLocked = true, ThermalDerateActive = false };
                    var thermal = baseUnit with { OperationalState = TurbineOperationalState.DERATED, ThermalDerateActive = true, BreakerClosed = true, ParkedByOperator = false, LotoLocked = false, ActivePowerMw = 1.5 };
                    var fault = baseUnit with { OperationalState = TurbineOperationalState.FAULT_TRIP, ActivePowerMw = 0.0, BreakerClosed = false, LotoLocked = false, ThermalDerateActive = false };

                    // 1. Labels (<LOTO>, PARKED, CURTAILED, etc.)
                    Assert.Equal("NOMINAL", WindPark.UI.Helpers.TurbineStatusFormatter.GetUnitStateLabel(nominal));
                    Assert.Equal("PARKED", WindPark.UI.Helpers.TurbineStatusFormatter.GetUnitStateLabel(parked));
                    Assert.Equal("STANDBY", WindPark.UI.Helpers.TurbineStatusFormatter.GetUnitStateLabel(standby));
                    Assert.Equal("CURTAILED", WindPark.UI.Helpers.TurbineStatusFormatter.GetUnitStateLabel(curtailed));
                    Assert.Equal("DERATED", WindPark.UI.Helpers.TurbineStatusFormatter.GetUnitStateLabel(derated));
                    Assert.Equal("<LOTO>", WindPark.UI.Helpers.TurbineStatusFormatter.GetUnitStateLabel(loto));
                    Assert.Equal("THERMAL ALERT", WindPark.UI.Helpers.TurbineStatusFormatter.GetUnitStateLabel(thermal));
                    Assert.Equal("FAULT TRIP", WindPark.UI.Helpers.TurbineStatusFormatter.GetUnitStateLabel(fault));

                    // 2. Unified Tier Classification & Colors across Matrix/Banner
                    Assert.Equal(pal.TextPrimary, ScadaMainViewModel.GetUnitStateBrush(nominal));
                    Assert.Equal(pal.TextMuted, ScadaMainViewModel.GetUnitStateBrush(parked));
                    Assert.Equal(pal.TextMuted, ScadaMainViewModel.GetUnitStateBrush(standby));
                    Assert.Equal(pal.AccentInfo, ScadaMainViewModel.GetUnitStateBrush(curtailed));
                    Assert.Equal(pal.AccentInfo, ScadaMainViewModel.GetUnitStateBrush(derated));
                    Assert.Equal(pal.LotoSleepText, ScadaMainViewModel.GetUnitStateBrush(loto));
                    Assert.Equal(pal.AccentWarn, ScadaMainViewModel.GetUnitStateBrush(thermal));
                    Assert.Equal(pal.AccentCrit, ScadaMainViewModel.GetUnitStateBrush(fault));

                    // 3. Status Banner Alignment
                    Assert.Equal(pal.AccentInfo, WindPark.UI.Helpers.TurbineStatusFormatter.Evaluate(curtailed, 10.0).AccentBrush);
                    Assert.Equal(pal.AccentInfo, WindPark.UI.Helpers.TurbineStatusFormatter.Evaluate(derated, 10.0).AccentBrush);
                    Assert.Equal(pal.TextMuted, WindPark.UI.Helpers.TurbineStatusFormatter.Evaluate(parked, 10.0).AccentBrush);
                    Assert.Equal(pal.TextMuted, WindPark.UI.Helpers.TurbineStatusFormatter.Evaluate(standby, 2.0).AccentBrush);
                    Assert.Equal("<LOTO>", WindPark.UI.Helpers.TurbineStatusFormatter.Evaluate(loto, 10.0).BadgeText);

                    // 4. Plant Grid Mimic Classification
                    var baseSnap = session.CurrentSnapshot;
                    var tTemplate = baseSnap.TurbineFleet.Turbines;
                    var mimicUnits = new[]
                    {
                        nominal with { TurbineId = tTemplate[0].TurbineId, FeederId = tTemplate[0].FeederId },
                        parked with { TurbineId = tTemplate[1].TurbineId, FeederId = tTemplate[1].FeederId },
                        curtailed with { TurbineId = tTemplate[2].TurbineId, FeederId = tTemplate[2].FeederId },
                        loto with { TurbineId = tTemplate[3].TurbineId, FeederId = tTemplate[3].FeederId },
                        thermal with { TurbineId = tTemplate[4].TurbineId, FeederId = tTemplate[4].FeederId },
                        fault with { TurbineId = tTemplate[5].TurbineId, FeederId = tTemplate[5].FeederId }
                    };
                    var mimicModel = PlantGridMimicModelBuilder.Build(baseSnap with
                    {
                        TurbineFleet = baseSnap.TurbineFleet with { Turbines = mimicUnits }
                    });
                    var slots = mimicModel.VisibleFeeders.SelectMany(f => f.Slots).Where(s => s.TurbineId is not null).ToDictionary(s => s.TurbineId!);
                    Assert.Equal(MimicTurbineVisualState.NOMINAL, slots[tTemplate[0].TurbineId].VisualState);
                    Assert.Equal(MimicTurbineVisualState.PARKED_OFFLINE, slots[tTemplate[1].TurbineId].VisualState);
                    Assert.Equal(MimicTurbineVisualState.CONSTRAINED_COMMAND, slots[tTemplate[2].TurbineId].VisualState);
                    Assert.Equal(MimicTurbineVisualState.LOTO, slots[tTemplate[3].TurbineId].VisualState);
                    Assert.Equal(MimicTurbineVisualState.DERATED_CURTAILED, slots[tTemplate[4].TurbineId].VisualState);
                    Assert.Equal(MimicTurbineVisualState.FAULT_TRIP, slots[tTemplate[5].TurbineId].VisualState);
                }
            }
        }
        finally
        {
            ScadaThemeManager.ApplyTheme(prev, forceBroadcast: true);
        }
    }

    [Fact]
    public async Task Phase6_BatchBAndDialogs_RenderThreeThemesCleanly()
    {
        string? captureDir = WpfVisualCaptureHelper.ResolveOptionalCaptureDir();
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
                            ("confirm-action", () => new ConfirmActionDialog("Confirm LOTO Removal", "TUR-001", "Confirm personnel are clear before removing lock.")),
                            ("plant-policies", () => new PlantPoliciesWindow(session))
                        ];

                        foreach (var (slug, factory) in targets)
                        {
                            var win = factory();
                            try
                            {
                                string? outPath = WpfVisualCaptureHelper.OptionalOutputPath(captureDir, $"phase6-{slug}-{suffix}.png");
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
            try { Directory.Delete(tempDir, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* best-effort temp cleanup */ }
        }
    }
}
