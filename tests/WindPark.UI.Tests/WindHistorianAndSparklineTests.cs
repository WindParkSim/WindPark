using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using WindPark.Adapters.Session;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Runtime;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI.Audio;
using WindPark.UI.Rendering;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class WindHistorianAndSparklineTests
{
    private static (SimulationSessionHost Session, SimulationOrchestrator Orch, LoadedMapBundle Bundle) CreateLiveSession(string mapId, ulong seed = 42178UL)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.6);
        var orch = new SimulationOrchestrator(seed, 1, world, [], enforceWallClockWatchdog: false);
        var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId, debugUiEnabled: false);
        return (session, orch, bundle);
    }

    private static List<HistorianSample> CreateRegimeTestSeries()
    {
        // 96 points spanning calm below-cut-in (<3 m/s gap), operating (3-25 m/s slate), and cut-out (>=25 m/s red).
        var list = new List<HistorianSample>(96);
        for (int i = 0; i < 96; i++)
        {
            long tick = -(96 - i) * 15L;
            double w = i switch
            {
                < 14 => 7.0 + (i * 0.25),
                < 28 => 1.4 + (0.6 * Math.Sin(i * 0.5)),          // Below cut-in gap
                < 54 => 6.0 + (8.0 * Math.Sin((i - 28) * 0.14)),   // Operating neutral slate
                < 66 => 25.8 + (1.8 * Math.Sin((i - 54) * 0.45)),  // Cut-out red exceedance
                < 80 => 14.0 - ((i - 66) * 0.85),                  // Ramp back down (crosses cut-in)
                _ => 9.8 + (1.2 * Math.Sin(i * 0.4))               // Steady operating
            };
            list.Add(new HistorianSample(tick, Math.Round(Math.Clamp(w, 0.5, 29.0), 2), 0.0, 0.0, 0.0));
        }
        return list;
    }

    [Fact]
    public async Task SimulationSessionHost_PrePopulates30DayWindStudy_AndFixes30DayHourlyBuffer()
    {
        var (sessionNeA, _, _) = CreateLiveSession("nebraska-great-plains", 42178UL);
        var (sessionNeB, _, _) = CreateLiveSession("nebraska-great-plains", 42178UL);
        var (sessionNv, _, _) = CreateLiveSession("nevada-mojave-desert", 99001UL);
        await using (sessionNeA)
        await using (sessionNeB)
        await using (sessionNv)
        {
            // 30D wind study populated on Day 1 for both populated and greenfield maps.
            var wind30NeA = sessionNeA.GetWindHistorian(720);
            var wind30NeB = sessionNeB.GetWindHistorian(720);
            var wind30Nv = sessionNv.GetWindHistorian(720);

            Assert.Equal(721, wind30NeA.Count); // 720 hourly study points + Tick 0 live anchor
            Assert.Equal(721, wind30Nv.Count);
            Assert.True(wind30NeA[0].Tick < 0);
            Assert.Equal(0, wind30NeA[^1].Tick);
            Assert.Equal(10.6, wind30NeA[^1].FreeStreamWindSpeedMps, 2);

            // Determinism check for identical (mapId, seed).
            for (int i = 0; i < wind30NeA.Count; i++)
            {
                Assert.Equal(wind30NeA[i].Tick, wind30NeB[i].Tick);
                Assert.Equal(wind30NeA[i].FreeStreamWindSpeedMps, wind30NeB[i].FreeStreamWindSpeedMps);
            }

            // 24H, 7D, and 2H wind windows are pre-populated immediately too.
            Assert.Equal(97, sessionNeA.GetWindHistorian(24).Count);   // 96 15-min study + Tick 0 live
            Assert.Equal(169, sessionNeA.GetWindHistorian(168).Count); // 168 hourly study + Tick 0 live
            Assert.Equal(120, sessionNeA.GetWindHistorian(2).Count);   // 119 1-min study + Tick 0 live

            // Operational plant historian strictly contains ONLY live Tick >= 0 points (no fake MW/cash).
            var plant30 = sessionNeA.GetPlantHistorian(720);
            Assert.All(plant30, s => Assert.True(s.Tick >= 0));
            Assert.All(wind30NeA.Where(s => s.Tick < 0), s =>
            {
                Assert.Equal(0.0, s.TotalGenerationMw);
                Assert.Equal(0.0, s.CashBalanceUsd);
                Assert.Equal(0.0, s.PoiExportMw);
            });
        }
    }

    [Fact]
    public async Task SiteWakeMapRenderer_WindSparkOverlay_SupportsAllThreeModesAndThreeThemes()
    {
        var (session, _, _) = CreateLiveSession("nebraska-great-plains");
        await using (session)
        {
            var prevTheme = ScadaThemeManager.CurrentMode;
            var series = CreateRegimeTestSeries();
            WpfTestStaRunner.Run(() =>
            {
                try
                {
                    foreach (var mode in new[] { UiThemeMode.GraphiteDark, UiThemeMode.Warm, UiThemeMode.WinCcLight })
                    {
                        ScadaThemeManager.ApplyTheme(mode, forceBroadcast: true);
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

                            // Default is SiteWindSparkMode.On (no dashed lines, borderless transparent edge-to-edge flush at bottom, no right readout).
                            Assert.Equal(SiteWindSparkMode.On, default(SiteWindSparkMode));
                            renderer.Render(canvas, snap, null, wakeConeMode: 0, zoom: 1.0, panX: 0, panY: 0, speedMultiplier: 1, force: true,
                                windHistory: series);
                            host.UpdateLayout();
                            var sparkOn = canvas.Children.OfType<Border>().FirstOrDefault(b => b.Name == "WP_MAP_WIND_SPARK");
                            Assert.NotNull(sparkOn);
                            Assert.Equal(new Thickness(0), sparkOn!.BorderThickness);
                            Assert.Equal(Brushes.Transparent, sparkOn.Background);
                            Assert.Equal(0.0, Canvas.GetLeft(sparkOn));
                            Assert.True(Math.Abs((Canvas.GetTop(sparkOn) + sparkOn.Height) - canvas.ActualHeight) < 0.5);
                            var innerOn = (Canvas)sparkOn.Child;
                            Assert.Empty(innerOn.Children.OfType<Line>());
                            Assert.DoesNotContain(innerOn.Children.OfType<TextBlock>(), tb => tb.Text.EndsWith(" m/s", StringComparison.Ordinal));
                            Assert.Equal(5, innerOn.Children.OfType<System.Windows.Shapes.Path>().Count());

                            // Ensure zero turbine label overlap with sparkline rect.
                            var sparkRect = new Rect(Canvas.GetLeft(sparkOn), Canvas.GetTop(sparkOn), sparkOn.Width, sparkOn.Height);
                            foreach (var tb in canvas.Children.OfType<TextBlock>().Where(t => t.Text.StartsWith("TUR-", StringComparison.Ordinal)))
                            {
                                tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                                var lr = new Rect(Canvas.GetLeft(tb), Canvas.GetTop(tb), tb.DesiredSize.Width, tb.DesiredSize.Height);
                                Assert.False(lr.IntersectsWith(sparkRect), $"Turbine label '{tb.Text}' overlapped wind spark overlay.");
                            }

                            // OnWithLines: overlay present + 3 dashed reference lines.
                            renderer.Render(canvas, snap, null, wakeConeMode: 0, zoom: 1.0, panX: 0, panY: 0, speedMultiplier: 1, force: true,
                                windHistory: series, windSparkMode: SiteWindSparkMode.OnWithLines);
                            host.UpdateLayout();
                            var sparkOnLines = canvas.Children.OfType<Border>().FirstOrDefault(b => b.Name == "WP_MAP_WIND_SPARK");
                            Assert.NotNull(sparkOnLines);
                            Assert.Equal(3, ((Canvas)sparkOnLines!.Child).Children.OfType<Line>().Count());

                            // Hide: overlay completely absent.
                            renderer.Render(canvas, snap, null, wakeConeMode: 0, zoom: 1.0, panX: 0, panY: 0, speedMultiplier: 1, force: true,
                                windHistory: series, windSparkMode: SiteWindSparkMode.Hide);
                            host.UpdateLayout();
                            Assert.DoesNotContain(canvas.Children.OfType<Border>(), b => b.Name == "WP_MAP_WIND_SPARK");

                            // Floating WIND 24H label tracks left-side wind height (higher wind => smaller Y).
                            var calmLeft = series.Select((s, idx) => s with { FreeStreamWindSpeedMps = idx < 12 ? 4.0 : 12.0 }).ToList();
                            var windyLeft = series.Select((s, idx) => s with { FreeStreamWindSpeedMps = idx < 12 ? 20.0 : 12.0 }).ToList();

                            renderer.Render(canvas, snap, null, wakeConeMode: 0, zoom: 1.0, panX: 0, panY: 0, speedMultiplier: 1, force: true,
                                windHistory: calmLeft, windSparkMode: SiteWindSparkMode.On);
                            host.UpdateLayout();
                            var calmLabel = ((Canvas)((Border)canvas.Children.OfType<Border>().First(b => b.Name == "WP_MAP_WIND_SPARK")).Child)
                                .Children.OfType<TextBlock>().First(tb => tb.Text == "WIND 24H");
                            double calmTop = Canvas.GetTop(calmLabel);

                            renderer.Render(canvas, snap, null, wakeConeMode: 0, zoom: 1.0, panX: 0, panY: 0, speedMultiplier: 1, force: true,
                                windHistory: windyLeft, windSparkMode: SiteWindSparkMode.On);
                            host.UpdateLayout();
                            var windyLabel = ((Canvas)((Border)canvas.Children.OfType<Border>().First(b => b.Name == "WP_MAP_WIND_SPARK")).Child)
                                .Children.OfType<TextBlock>().First(tb => tb.Text == "WIND 24H");
                            double windyTop = Canvas.GetTop(windyLabel);

                            Assert.True(windyTop < calmTop, $"Expected WIND 24H label to float higher under 20 m/s left wind ({windyTop}) than 4 m/s ({calmTop}).");
                            Assert.InRange(windyTop, 1.0, 63.0);
                            Assert.InRange(calmTop, 1.0, 63.0);
                        }
                        finally
                        {
                            host.Close();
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

    [Fact]
    public async Task MapCatalogAdapter_PrewarmCatalogAsync_PopulatesMapsAndBundleCache()
    {
        await WindPark.Adapters.Catalog.MapCatalogAdapter.PrewarmCatalogAsync();
        var maps = WindPark.Adapters.Catalog.MapCatalogAdapter.DiscoverAvailableMaps();
        Assert.NotEmpty(maps);
        var bundle = WindPark.Adapters.Catalog.MapCatalogAdapter.LoadMapBundle("texas-high-plains");
        Assert.Equal("texas-high-plains", bundle.Map.MapId);
        Assert.NotEmpty(bundle.TurbineModels);
    }

    [Fact]
    public async Task WindSpark_And_30DayWindStudy_CaptureThreeThemes_WhenRequested()
    {
        string? captureDir = Environment.GetEnvironmentVariable("WINDPARK_CAPTURE_VERIFY_DIR");
        if (string.IsNullOrWhiteSpace(captureDir))
        {
            return;
        }

        Directory.CreateDirectory(captureDir);
        var (session, _, _) = CreateLiveSession("nebraska-great-plains");
        await using (session)
        {
            var prevTheme = ScadaThemeManager.CurrentMode;
            var regimeSeries = CreateRegimeTestSeries();
            WpfTestStaRunner.Run(() =>
            {
                try
                {
                    foreach (var (mode, suffix) in new[]
                    {
                        (UiThemeMode.GraphiteDark, "dark"),
                        (UiThemeMode.Warm, "warm"),
                        (UiThemeMode.WinCcLight, "light")
                    })
                    {
                        ScadaThemeManager.ApplyTheme(mode, forceBroadcast: true);
                        var snap = session.CurrentSnapshot;
                        var wind24 = session.GetWindHistorian(24);

                        CaptureMap(captureDir, $"site-windspark-on-{suffix}.png", snap, wind24, SiteWindSparkMode.On, mode);
                        if (mode == UiThemeMode.Warm)
                        {
                            CaptureMap(captureDir, "site-windspark-onlines-warm.png", snap, wind24, SiteWindSparkMode.OnWithLines, mode);
                            CaptureMap(captureDir, "site-windspark-hide-warm.png", snap, wind24, SiteWindSparkMode.Hide, mode);
                            CaptureMap(captureDir, "site-windspark-regimes-warm.png", snap, regimeSeries, SiteWindSparkMode.OnWithLines, mode);
                        }
                        if (mode == UiThemeMode.GraphiteDark)
                        {
                            CaptureMap(captureDir, "site-windspark-regimes-dark.png", snap, regimeSeries, SiteWindSparkMode.On, mode);
                        }

                        var dashWin = new PlantDashboardsWindow(session, PlantDashboardTab.WindHistorian);
                        try
                        {
                            var vm = (PlantDashboardsViewModel)dashWin.DataContext;
                            vm.HorizonHours = 720;
                            WpfVisualCaptureHelper.ShowAndCaptureWindow(dashWin, System.IO.Path.Combine(captureDir, $"dashboards-wind-30d-{suffix}.png"));
                        }
                        finally
                        {
                            dashWin.Close();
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

    private static void CaptureMap(
        string captureDir,
        string fileName,
        ScadaSnapshot snap,
        IReadOnlyList<HistorianSample> windHistory,
        SiteWindSparkMode sparkMode,
        UiThemeMode mode)
    {
        var canvas = new Canvas { Width = 920, Height = 460 };
        var host = new Window
        {
            Title = fileName,
            Width = 920,
            Height = 460,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            Background = ScadaThemeManager.CurrentPalette.BgWell,
            Content = canvas
        };
        try
        {
            var renderer = new SiteWakeMapRenderer();
            host.Loaded += (_, _) =>
            {
                host.UpdateLayout();
                renderer.Render(canvas, snap, null, wakeConeMode: 0, zoom: 1.0, panX: 0, panY: 0, speedMultiplier: 1, force: true,
                    windHistory: windHistory, windSparkMode: sparkMode);
            };
            var rtb = WpfVisualCaptureHelper.ShowAndCaptureWindow(host, System.IO.Path.Combine(captureDir, fileName));
            if (mode == UiThemeMode.GraphiteDark)
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb, fileName);
            else if (mode == UiThemeMode.Warm)
                WpfVisualCaptureHelper.AssertWarmScadaSurface(rtb, fileName);
            else
                WpfVisualCaptureHelper.AssertLightScadaSurface(rtb, fileName);
        }
        finally
        {
            host.Close();
        }
    }
}
