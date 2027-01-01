using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI.Audio;
using WindPark.UI.Controls;
using WindPark.UI.Rendering;
using WindPark.UI.Theme;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class Phase4RenderersAndPopoutsTests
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
    public void AllRenderers_HandleAllThreeThemes_ZeroBinaryIsLightModeFallbacks()
    {
        string renderingDir = Path.Combine(RepoRoot, "src", "ui", "Rendering");
        var violations = new List<string>();
        foreach (string path in Directory.EnumerateFiles(renderingDir, "*.cs", SearchOption.TopDirectoryOnly))
        {
            string[] lines = File.ReadAllLines(path);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line.Contains("IsLightMode", StringComparison.Ordinal)
                    || line.Contains("mode == UiThemeMode.WinCcLight ?", StringComparison.Ordinal))
                {
                    violations.Add($"{Path.GetFileName(path)}:{i + 1}: {line.Trim()}");
                }
            }
        }
        Assert.True(violations.Count == 0, "Binary theme checks silently fall back to Dark in Warm mode:\n" + string.Join('\n', violations));
    }

    [Fact]
    public void PopoutWindows_ContainZeroShortcutKeycapsOnButtons()
    {
        string[] files =
        [
            Path.Combine(RepoRoot, "src", "ui", "PlantMimicWindow.xaml"),
            Path.Combine(RepoRoot, "src", "ui", "SiteMapPopoutWindow.xaml"),
            Path.Combine(RepoRoot, "src", "ui", "SwitchyardOneLinePopoutWindow.xaml"),
            Path.Combine(RepoRoot, "src", "ui", "TurbineVisualPopoutWindow.xaml"),
            Path.Combine(RepoRoot, "src", "ui", "Helpers", "WallboardWindowHelper.cs")
        ];
        foreach (string path in files)
        {
            string text = File.ReadAllText(path);
            Assert.DoesNotContain("Content=\"Fullscreen (F11)\"", text, StringComparison.Ordinal);
            Assert.DoesNotContain("\"Fullscreen (F11)\"", text, StringComparison.Ordinal);
            Assert.DoesNotContain("\"Exit Fullscreen (Esc)\"", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task SiteWakeMapRenderer_WarmPaletteAndDenseAltamontDeClutter()
    {
        var (session, _) = CreateLiveSession("california-coastal-basin");
        await using (session)
        {
            var prevTheme = ScadaThemeManager.CurrentMode;
            WpfTestStaRunner.Run(() =>
            {
                try
                {
                    ScadaThemeManager.ApplyTheme(UiThemeMode.Warm, forceBroadcast: true);
                    Assert.Equal(Color.FromArgb(238, 223, 219, 212), SiteWakeMapRenderer.ActivePalette.CompassFillBrush.Color);

                    var renderer = new SiteWakeMapRenderer();
                    var canvas = new Canvas { Width = 920, Height = 460 };
                    var host = new Window
                    {
                        Width = 940,
                        Height = 490,
                        Background = ScadaThemeManager.CurrentPalette.BgWell,
                        Content = canvas,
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

                        var snap = session.CurrentSnapshot;
                        string selectedId = snap.TurbineFleet.Turbines[0].TurbineId;
                        renderer.Render(canvas, snap, selectedId, wakeConeMode: 0, zoom: 1.0, panX: 0, panY: 0, speedMultiplier: 1, force: true);
                        host.UpdateLayout();

                        var labels = canvas.Children.OfType<TextBlock>()
                            .Where(tb => tb.Text.StartsWith("TUR-", StringComparison.Ordinal))
                            .ToList();
                        Assert.Contains(labels, tb => tb.Text.StartsWith(selectedId, StringComparison.Ordinal));

                        var labelRects = labels.Select(tb =>
                        {
                            tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                            return new Rect(Canvas.GetLeft(tb), Canvas.GetTop(tb), tb.DesiredSize.Width, tb.DesiredSize.Height);
                        }).ToList();

                        for (int i = 0; i < labelRects.Count; i++)
                        {
                            for (int j = i + 1; j < labelRects.Count; j++)
                            {
                                Assert.False(
                                    labelRects[i].IntersectsWith(labelRects[j]),
                                    $"Altamont labels overlapped at zoom=1.0: '{labels[i].Text}' {labelRects[i]} vs '{labels[j].Text}' {labelRects[j]}");
                            }
                        }

                        // Zooming in restores full MW telemetry labels
                        renderer.Render(canvas, snap, selectedId, wakeConeMode: 0, zoom: 2.2, panX: 0, panY: 0, speedMultiplier: 1, force: true);
                        var zoomedLabels = canvas.Children.OfType<TextBlock>()
                            .Where(tb => tb.Text.StartsWith("TUR-", StringComparison.Ordinal))
                            .ToList();
                        Assert.Contains(zoomedLabels, tb => tb.Text.Contains("MW", StringComparison.Ordinal));
                    }
                    finally
                    {
                        host.Close();
                    }
                }
                finally
                {
                    ScadaThemeManager.ApplyTheme(prevTheme, forceBroadcast: true);
                }
            });
        }
    }

    [Fact]
    public async Task VectorRenderers_ProduceDistinctWarmStoneSurfaces_MatchingSwitchyardOneLine()
    {
        var (session, bundle) = CreateLiveSession("nebraska-great-plains");
        await using (session)
        {
            var prevTheme = ScadaThemeManager.CurrentMode;
            WpfTestStaRunner.Run(() =>
            {
                try
                {
                    var snap = session.CurrentSnapshot;
                    var unit = snap.TurbineFleet.Turbines[0];
                    bundle.TurbineModels.TryGetValue(unit.ModelId, out var preset);
                    var mimicModel = TurbineMimicModel.FromSnapshot(unit, preset, snap);

                    foreach (var mode in new[] { UiThemeMode.GraphiteDark, UiThemeMode.Warm, UiThemeMode.WinCcLight })
                    {
                        ScadaThemeManager.ApplyTheme(mode, forceBroadcast: true);
                        AssertCanvasSurface(mode, "SwitchyardOneLine", 860, 238, c => new SwitchyardOneLineRenderer().Render(c, snap, _ => { }));
                        AssertCanvasSurface(mode, "SiteWakeMap", 920, 460, c => new SiteWakeMapRenderer().Render(c, snap, unit.TurbineId, 0, 1.0, 0, 0, 1, force: true));
                        AssertCanvasSurface(mode, "PlantGrid", 980, 392, c => new PlantGridDiagramRenderer().Render(c, snap, bundle.Map, bundle.Map.DisplayName));
                        AssertCanvasSurface(mode, "TurbineMimic", 940, 370, c => new TurbineMimicRenderer().TryRender(c, mimicModel, showCalloutCards: true, forceRebuild: true));
                        AssertCanvasSurface(mode, "TurbineSwitching", 940, 370, c => new TurbineSwitchingRenderer().TryRender(c, mimicModel, forceRebuild: true));
                    }
                }
                finally
                {
                    ScadaThemeManager.ApplyTheme(prevTheme, forceBroadcast: true);
                }
            });
        }
    }

    [Fact]
    public async Task Phase4_ThreeThemeRenderers_RenderCleanly()
    {
        string? outDir = WpfVisualCaptureHelper.ResolveOptionalCaptureDir();

        var (altSession, _) = CreateLiveSession("california-coastal-basin");
        var (nebSession, nebBundle) = CreateLiveSession("nebraska-great-plains");
        await using (altSession)
        await using (nebSession)
        {
            var prevTheme = ScadaThemeManager.CurrentMode;
            WpfTestStaRunner.Run(() =>
            {
                try
                {
                    var nebSnap = nebSession.CurrentSnapshot;
                    var altSnap = altSession.CurrentSnapshot;
                    var unit = nebSnap.TurbineFleet.Turbines[0];
                    nebBundle.TurbineModels.TryGetValue(unit.ModelId, out var preset);
                    var mimicModel = TurbineMimicModel.FromSnapshot(unit, preset, nebSnap);

                    foreach (var (mode, slug) in new[]
                    {
                        (UiThemeMode.GraphiteDark, "dark"),
                        (UiThemeMode.Warm, "warm"),
                        (UiThemeMode.WinCcLight, "light")
                    })
                    {
                        ScadaThemeManager.ApplyTheme(mode, forceBroadcast: true);
                        CaptureCanvas(mode, WpfVisualCaptureHelper.OptionalOutputPath(outDir, $"phase4-site-map-altamont-{slug}.png"), $"phase4-site-map-altamont-{slug}", 920, 460,
                            c => new SiteWakeMapRenderer().Render(c, altSnap, altSnap.TurbineFleet.Turbines[0].TurbineId, 0, 1.0, 0, 0, 1, force: true));
                        CaptureCanvas(mode, WpfVisualCaptureHelper.OptionalOutputPath(outDir, $"phase4-plant-mimic-{slug}.png"), $"phase4-plant-mimic-{slug}", 980, 392,
                            c => new PlantGridDiagramRenderer().Render(c, nebSnap, nebBundle.Map, nebBundle.Map.DisplayName));
                        CaptureCanvas(mode, WpfVisualCaptureHelper.OptionalOutputPath(outDir, $"phase4-turbine-mimic-{slug}.png"), $"phase4-turbine-mimic-{slug}", 940, 370,
                            c => new TurbineMimicRenderer().TryRender(c, mimicModel, showCalloutCards: true, forceRebuild: true));
                        CaptureCanvas(mode, WpfVisualCaptureHelper.OptionalOutputPath(outDir, $"phase4-turbine-switching-{slug}.png"), $"phase4-turbine-switching-{slug}", 940, 370,
                            c => new TurbineSwitchingRenderer().TryRender(c, mimicModel, forceRebuild: true));

                        if (mode == UiThemeMode.Warm)
                        {
                            CaptureCanvas(mode, WpfVisualCaptureHelper.OptionalOutputPath(outDir, "phase4-switchyard-oneline-warm.png"), "phase4-switchyard-oneline-warm", 860, 238,
                                c => new SwitchyardOneLineRenderer().Render(c, nebSnap, _ => { }));
                        }
                    }
                }
                finally
                {
                    ScadaThemeManager.ApplyTheme(prevTheme, forceBroadcast: true);
                }
            });
        }
    }

    private static void AssertCanvasSurface(UiThemeMode mode, string label, double w, double h, Action<Canvas> draw)
    {
        var canvas = new Canvas { Width = w, Height = h, Background = ScadaThemeManager.CurrentPalette.BgWell };
        var host = new Window
        {
            Width = w + 16,
            Height = h + 16,
            Background = ScadaThemeManager.CurrentPalette.BgWell,
            Content = canvas,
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
            var rtb = WpfVisualCaptureHelper.CaptureRenderedWindow(host);
            if (mode == UiThemeMode.GraphiteDark) WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb, $"{label} Dark");
            else if (mode == UiThemeMode.Warm) WpfVisualCaptureHelper.AssertWarmScadaSurface(rtb, $"{label} Warm");
            else WpfVisualCaptureHelper.AssertLightScadaSurface(rtb, $"{label} Light");
        }
        finally
        {
            host.Close();
        }
    }

    private static void CaptureCanvas(UiThemeMode mode, string? path, string label, double w, double h, Action<Canvas> draw)
    {
        var canvas = new Canvas { Width = w, Height = h, Background = ScadaThemeManager.CurrentPalette.BgWell };
        var host = new Window
        {
            Width = w,
            Height = h,
            Background = ScadaThemeManager.CurrentPalette.BgWell,
            Content = canvas,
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
            var rtb = WpfVisualCaptureHelper.CaptureRenderedWindow(host, path);
            if (mode == UiThemeMode.GraphiteDark) WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb, label);
            else if (mode == UiThemeMode.Warm) WpfVisualCaptureHelper.AssertWarmScadaSurface(rtb, label);
            else WpfVisualCaptureHelper.AssertLightScadaSurface(rtb, label);
        }
        finally
        {
            host.Close();
        }
    }
}
