using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WindPark.Persistence;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Rendering;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class MapSelectorViewModelTests
{
    [Fact]
    public void MapSelectorViewModel_DiscoversAll8UsStateMapsStartsUnselectedAndEnablesProceedOnSelect()
    {
        using var vm = new MapSelectorViewModel();

        Assert.Equal(8, vm.Maps.Count);
        Assert.Null(vm.SelectedMap);
        Assert.False(vm.CanStartCareer);
        Assert.Equal(string.Empty, vm.SelectedFooterSummary);
        Assert.Contains("Select an operating region", vm.ProceedButtonToolTip, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("8 US-STATE", vm.HeaderTitle, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(string.Empty, vm.HeaderSubtitle);
        Assert.DoesNotContain("double-click", vm.SelectedFooterSummary, StringComparison.OrdinalIgnoreCase);

        // Canonical difficulty order: TUTORIAL (Texas Beginner) -> STANDARD (Nebraska Intermediate) -> CHALLENGE -> EXTREME.
        Assert.Equal("texas-high-plains", vm.Maps[0].MapId);
        Assert.Equal("BEGINNER", vm.Maps[0].DifficultyBadge);

        Assert.Equal("nebraska-great-plains", vm.Maps[1].MapId);
        Assert.Equal("INTERMEDIATE", vm.Maps[1].DifficultyBadge);

        var nevada = Assert.Single(vm.Maps, m => m.MapId == "nevada-mojave-desert");
        Assert.Equal("CHALLENGE", nevada.DifficultyBadge);
        Assert.Contains("FROM SCRATCH", nevada.ArchetypeBadge, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("MWh", nevada.BessStat, StringComparison.Ordinal);
        Assert.DoesNotContain("MW /", nevada.BessStat, StringComparison.Ordinal);
        Assert.EndsWith(" m", nevada.ElevationStat, StringComparison.Ordinal);

        var california = Assert.Single(vm.Maps, m => m.MapId == "california-coastal-basin");
        Assert.Equal("EXTREME", california.DifficultyBadge);
        Assert.Contains("AGED LEGACY", california.ArchetypeBadge, StringComparison.OrdinalIgnoreCase);

        var virginia = Assert.Single(vm.Maps, m => m.MapId == "virginia-atlantic-offshore");
        Assert.Equal("OFFSHORE", virginia.AccessModeBadge);
        Assert.Equal("EXTREME", virginia.DifficultyBadge);

        vm.SelectedMap = virginia;
        Assert.True(vm.CanStartCareer);
        Assert.Equal(virginia.DisplayName, vm.SelectedFooterSummary);
        Assert.Contains("Virginia", vm.ProceedButtonToolTip, StringComparison.OrdinalIgnoreCase);
        Assert.True(vm.GenerateFreshWorldSeed() >= 10_000);
    }

    [Fact]
    public void GameMenuAndMapSelector_DisableMouseDoubleClickLaunch_AndPreserveEnterConfirmation()
    {
        string repoRoot = LocateRepoRoot();
        string gameMenuXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "ui", "GameMenuWindow.xaml"));
        string gameMenuCs = File.ReadAllText(Path.Combine(repoRoot, "src", "ui", "GameMenuWindow.xaml.cs"));
        string mapSelXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "ui", "MapSelectorDialog.xaml"));
        string mapSelCs = File.ReadAllText(Path.Combine(repoRoot, "src", "ui", "MapSelectorDialog.xaml.cs"));

        // BL-095: Neither dialog may launch/confirm on MouseDoubleClick.
        Assert.DoesNotContain("MouseDoubleClick", gameMenuXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("SlotList_MouseDoubleClick", gameMenuCs, StringComparison.Ordinal);
        Assert.DoesNotContain("MouseDoubleClick", mapSelXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("MapList_MouseDoubleClick", mapSelCs, StringComparison.Ordinal);

        // Both dialogs preserve keyboard Enter confirmation and default Purple commit button.
        Assert.Contains("KeyDown=\"SlotList_KeyDown\"", gameMenuXaml, StringComparison.Ordinal);
        Assert.Contains("Key.Enter", gameMenuCs, StringComparison.Ordinal);
        Assert.Contains("KeyDown=\"MapList_KeyDown\"", mapSelXaml, StringComparison.Ordinal);
        Assert.Contains("Key.Enter", mapSelCs, StringComparison.Ordinal);

        // Verify ViewModel copy never advertises double-click launch.
        string tempDir = Path.Combine(Path.GetTempPath(), $"windpark-bl095-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var repo = new SaveSlotRepository(tempDir);
            var menuVm = new GameMenuViewModel(repo, activeSlotId: null, isStartupLaunch: true);
            Assert.DoesNotContain("double-click", menuVm.HeaderSubtitle, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("double-click", menuVm.StatusMessage, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }

        // Verify STA-thread default commit button wiring on both dialogs.
        WpfTestStaRunner.Run(() =>
        {
            var mapDialog = new MapSelectorDialog();
            var mapProceed = Assert.IsType<Button>(mapDialog.FindName("WP_MAPSEL_START_BTN"));
            Assert.True(mapProceed.IsDefault);

            string slotTempDir = Path.Combine(Path.GetTempPath(), $"windpark-bl095-sta-{Guid.NewGuid():N}");
            Directory.CreateDirectory(slotTempDir);
            try
            {
                var repo = new SaveSlotRepository(slotTempDir);
                using var audio = new WindPark.UI.Audio.ScadaAudioService(enableDispatcherTimer: false, suppressAllPlayback: true);
                var menuDialog = new GameMenuWindow(repo, activeSlotId: null, isStartupLaunch: true, audioService: audio);
                var menuProceed = Assert.IsType<Button>(menuDialog.FindName("WP_MENU_PROCEED_BTN"));
                Assert.True(menuProceed.IsDefault);
            }
            finally
            {
                if (Directory.Exists(slotTempDir))
                {
                    Directory.Delete(slotTempDir, recursive: true);
                }
            }
        });
    }

    [Fact]
    public void MapSelector_KeepsGreenForTexasAndNebraska_AndUsesUnifiedBluePreviewTurbines()
    {
        var prev = ScadaThemeManager.CurrentMode;
        try
        {
            WpfTestStaRunner.Run(() =>
            {
                using var vm = new MapSelectorViewModel();
                var texas = Assert.Single(vm.Maps, m => m.MapId == "texas-high-plains");
                var virginia = Assert.Single(vm.Maps, m => m.MapId == "virginia-atlantic-offshore");

                foreach (var mode in new[] { UiThemeMode.GraphiteDark, UiThemeMode.Warm, UiThemeMode.WinCcLight })
                {
                    ScadaThemeManager.ApplyTheme(mode, forceBroadcast: true);
                    vm.RefreshTheme();

                    var txCard = Assert.Single(vm.Maps, m => m.MapId == "texas-high-plains");
                    var neCard = Assert.Single(vm.Maps, m => m.MapId == "nebraska-great-plains");
                    var caCard = Assert.Single(vm.Maps, m => m.MapId == "california-coastal-basin");
                    var vaCard = Assert.Single(vm.Maps, m => m.MapId == "virginia-atlantic-offshore");

                    var txColor = Assert.IsType<SolidColorBrush>(txCard.AccentBrush).Color;
                    var neColor = Assert.IsType<SolidColorBrush>(neCard.AccentBrush).Color;
                    var caColor = Assert.IsType<SolidColorBrush>(caCard.AccentBrush).Color;
                    var vaColor = Assert.IsType<SolidColorBrush>(vaCard.AccentBrush).Color;

                    // Green for Beginner (TX), Blue for Intermediate (NE), matching Red for Extreme (CA & VA).
                    Assert.True(txColor.G > txColor.R && txColor.G > txColor.B, $"TX accent should be green in {mode}, got {txColor}.");
                    Assert.True(neColor.B > neColor.R && neColor.B > neColor.G, $"NE accent should be blue in {mode}, got {neColor}.");
                    Assert.True(caColor.R > caColor.G && caColor.R > caColor.B, $"CA accent should be red in {mode}, got {caColor}.");
                    Assert.Equal(caColor, vaColor);

                    var expectedFill = ScadaThemeManager.CurrentPalette.AccentInfo.Color;
                    foreach (var map in new[] { texas, virginia })
                    {
                        var canvas = new Canvas { Width = 520, Height = 320 };
                        canvas.Measure(new Size(520, 320));
                        canvas.Arrange(new Rect(0, 0, 520, 320));
                        MapFieldPreviewRenderer.Render(canvas, map.Preset);

                        var starterNodes = canvas.Children.OfType<System.Windows.Shapes.Ellipse>()
                            .Where(e => Math.Abs(e.Width - 9.0) < 0.01)
                            .ToList();
                        Assert.NotEmpty(starterNodes);
                        foreach (var node in starterNodes)
                        {
                            var fill = Assert.IsType<SolidColorBrush>(node.Fill).Color;
                            Assert.Equal(expectedFill, fill);
                        }
                    }
                }
            });
        }
        finally
        {
            ScadaThemeManager.ApplyTheme(prev, forceBroadcast: true);
        }
    }

    [Fact]
    public void UsStateOutlineCatalog_ContainsAll50StatesPlusPuertoRico_AndCapturesMapPickerVisuals()
    {
        string? captureDir = Environment.GetEnvironmentVariable("WINDPARK_CAPTURE_VERIFY_DIR");
        string? Out(string name) => string.IsNullOrWhiteSpace(captureDir) ? null : Path.Combine(captureDir, name);

        Assert.Equal(51, UsStateOutlineCatalog.AllStatesByCode.Count);
        Assert.True(UsStateOutlineCatalog.AllStatesByCode.ContainsKey("PR"));
        foreach (var (code, info) in UsStateOutlineCatalog.AllStatesByCode)
        {
            Assert.True(info.IsStateOutline, $"{code} should be flagged IsStateOutline.");
            Assert.True(info.OutlineGeometry.IsFrozen, $"{code} geometry should be frozen.");
            var bounds = info.OutlineGeometry.Bounds;
            Assert.True(bounds.Width > 0 && bounds.Height > 0, $"{code} geometry has empty bounds.");
            Assert.Equal(code, UsStateOutlineCatalog.Resolve(null, code).PostalCode);
        }
        Assert.Equal("PR", UsStateOutlineCatalog.Resolve(null, "Puerto Rico").PostalCode);
        Assert.Equal("VA", UsStateOutlineCatalog.Resolve("virginia-atlantic-offshore").PostalCode);

        var prev = ScadaThemeManager.CurrentMode;
        bool prevSuspended = WindPark.UI.Helpers.DialogSizeMemory.IsSuspended;
        try
        {
            WindPark.UI.Helpers.DialogSizeMemory.IsSuspended = true;
            WpfTestStaRunner.Run(() =>
            {
                // 1. Render 9x6 contact sheet of all 51 state/PR outlines
                if (!string.IsNullOrWhiteSpace(captureDir))
                {
                    ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                    var pal = ScadaThemeManager.CurrentPalette;
                    var ordered = UsStateOutlineCatalog.AllStatesByCode.Values
                        .OrderBy(static s => s.PostalCode, StringComparer.Ordinal)
                        .ToList();

                    const int cols = 9;
                    const int cellW = 104;
                    const int cellH = 98;
                    int rows = (int)Math.Ceiling(ordered.Count / (double)cols);
                    var grid = new Grid { Width = cols * cellW, Height = rows * cellH, Background = pal.BgCanvas };
                    for (int c = 0; c < cols; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(cellW) });
                    for (int r = 0; r < rows; r++) grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(cellH) });

                    for (int i = 0; i < ordered.Count; i++)
                    {
                        var item = ordered[i];
                        var cell = new Border
                        {
                            Margin = new Thickness(4),
                            Background = pal.BgPanel,
                            BorderBrush = pal.BorderMinor,
                            BorderThickness = new Thickness(1),
                            Padding = new Thickness(4)
                        };
                        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                        var iconBox = new Border
                        {
                            Width = 62,
                            Height = 62,
                            Background = pal.BgWell,
                            BorderBrush = pal.AccentInfo,
                            BorderThickness = new Thickness(1),
                            Padding = new Thickness(6),
                            HorizontalAlignment = HorizontalAlignment.Center,
                            Child = new System.Windows.Shapes.Path
                            {
                                Data = item.OutlineGeometry,
                                Stretch = Stretch.Uniform,
                                Stroke = pal.AccentInfo,
                                Fill = pal.AccentInfoBg,
                                StrokeThickness = 1.5,
                                StrokeLineJoin = PenLineJoin.Round,
                                HorizontalAlignment = HorizontalAlignment.Center,
                                VerticalAlignment = VerticalAlignment.Center
                            }
                        };
                        sp.Children.Add(iconBox);
                        sp.Children.Add(new TextBlock
                        {
                            Text = item.PostalCode,
                            FontFamily = new FontFamily("Consolas"),
                            FontSize = 10,
                            FontWeight = FontWeights.Bold,
                            Foreground = pal.TextPrimary,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            Margin = new Thickness(0, 4, 0, 0)
                        });
                        cell.Child = sp;
                        Grid.SetRow(cell, i / cols);
                        Grid.SetColumn(cell, i % cols);
                        grid.Children.Add(cell);
                    }

                    var sheetWin = new Window
                    {
                        Width = cols * cellW + 16,
                        Height = rows * cellH + 40,
                        Background = pal.BgCanvas,
                        Content = grid
                    };
                    try
                    {
                        WpfVisualCaptureHelper.ShowAndCaptureWindow(sheetWin, Out("states-51-contact-sheet.png"));
                    }
                    finally
                    {
                        sheetWin.Close();
                    }
                }

                // 2. Render MapSelectorDialog across all 3 themes (Nebraska blue + Virginia red matching California)
                foreach (var (mode, slug) in new[]
                         {
                             (UiThemeMode.GraphiteDark, "dark"),
                             (UiThemeMode.Warm, "warm"),
                             (UiThemeMode.WinCcLight, "light")
                         })
                {
                    ScadaThemeManager.ApplyTheme(mode, forceBroadcast: true);
                    var dlg = new MapSelectorDialog();
                    try
                    {
                        var dlgVm = Assert.IsType<MapSelectorViewModel>(dlg.DataContext);
                        dlgVm.SelectedMap = dlgVm.Maps.First(m => m.MapId == "nebraska-great-plains");
                        var neRtb = WpfVisualCaptureHelper.ShowAndCaptureWindow(dlg, Out($"mapselector-nebraska-{slug}.png"));
                        AssertMapThemeSurface(mode, neRtb, $"MapSelector Nebraska ({slug})");

                        dlgVm.SelectedMap = dlgVm.Maps.First(m => m.MapId == "virginia-atlantic-offshore");
                        var vaRtb = WpfVisualCaptureHelper.CaptureRenderedWindow(dlg, Out($"mapselector-virginia-{slug}.png"));
                        AssertMapThemeSurface(mode, vaRtb, $"MapSelector Virginia ({slug})");
                    }
                    finally
                    {
                        dlg.Close();
                    }
                }
            });
        }
        finally
        {
            WindPark.UI.Helpers.DialogSizeMemory.IsSuspended = prevSuspended;
            ScadaThemeManager.ApplyTheme(prev, forceBroadcast: true);
        }
    }

    private static void AssertMapThemeSurface(UiThemeMode mode, System.Windows.Media.Imaging.RenderTargetBitmap rtb, string label)
    {
        switch (mode)
        {
            case UiThemeMode.GraphiteDark:
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb, label);
                break;
            case UiThemeMode.Warm:
                WpfVisualCaptureHelper.AssertWarmScadaSurface(rtb, label);
                break;
            case UiThemeMode.WinCcLight:
                WpfVisualCaptureHelper.AssertLightScadaSurface(rtb, label);
                break;
        }
    }

    private static string LocateRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "WindPark.sln")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Unable to locate WindPark repository root.");
    }
}
