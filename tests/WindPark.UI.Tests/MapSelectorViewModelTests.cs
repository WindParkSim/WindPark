using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WindPark.Persistence;
using WindPark.UI.Audio;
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
        Assert.Contains("Select a US-state", vm.SelectedFooterSummary, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Select a US-state", vm.ProceedButtonToolTip, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("8 US-STATE", vm.HeaderTitle, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("double-click", vm.HeaderSubtitle, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("double-click", vm.SelectedFooterSummary, StringComparison.OrdinalIgnoreCase);

        // Canonical difficulty order: TUTORIAL (Texas Beginner) -> STANDARD (Nebraska Intermediate) -> CHALLENGE -> EXTREME.
        Assert.Equal("texas-high-plains", vm.Maps[0].MapId);
        Assert.Equal("BEGINNER", vm.Maps[0].DifficultyBadge);

        Assert.Equal("nebraska-great-plains", vm.Maps[1].MapId);
        Assert.Equal("INTERMEDIATE", vm.Maps[1].DifficultyBadge);

        var nevada = Assert.Single(vm.Maps, m => m.MapId == "nevada-mojave-desert");
        Assert.Equal("CHALLENGE", nevada.DifficultyBadge);
        Assert.Contains("FROM SCRATCH", nevada.ArchetypeBadge, StringComparison.OrdinalIgnoreCase);

        var california = Assert.Single(vm.Maps, m => m.MapId == "california-coastal-basin");
        Assert.Equal("EXTREME", california.DifficultyBadge);
        Assert.Contains("AGED LEGACY", california.ArchetypeBadge, StringComparison.OrdinalIgnoreCase);

        var virginia = Assert.Single(vm.Maps, m => m.MapId == "virginia-atlantic-offshore");
        Assert.Equal("OFFSHORE", virginia.AccessModeBadge);
        Assert.Equal("EXTREME", virginia.DifficultyBadge);

        vm.SelectedMap = virginia;
        Assert.True(vm.CanStartCareer);
        Assert.Contains("Virginia", vm.SelectedFooterSummary, StringComparison.OrdinalIgnoreCase);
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

                    var txColor = Assert.IsType<SolidColorBrush>(txCard.AccentBrush).Color;
                    var neColor = Assert.IsType<SolidColorBrush>(neCard.AccentBrush).Color;
                    Assert.True(txColor.G > txColor.R && txColor.G > txColor.B, $"TX accent should be green in {mode}, got {txColor}.");
                    Assert.True(neColor.G > neColor.R && neColor.G > neColor.B, $"NE accent should be green in {mode}, got {neColor}.");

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
