using System.IO;
using System.Windows;
using System.Windows.Media;
using WindPark.UI.Audio;
using WindPark.UI.Controls;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class ScadaStatusBarTests
{
    [Fact]
    public void ScadaStatusBar_EnforcesFixedHeights_AllSeverities_AndZeroPulsing()
    {
        WpfTestStaRunner.Run(() =>
        {
            var compact = new ScadaStatusBar
            {
                Variant = ScadaStatusBarVariant.CompactInline,
                Severity = ScadaStatusSeverity.Nominal,
                MessageText = "All systems nominal."
            };
            Assert.Equal(ScadaStatusBar.CompactInlineHeight, compact.Height, 1);
            Assert.Equal(Visibility.Collapsed, compact.BadgeVisibility);
            Assert.Equal(TextWrapping.NoWrap, compact.EffectiveMessageWrapping);

            compact.BadgeText = "ONLINE";
            compact.AccentText = "PLEASE WAIT...";
            Assert.Equal(Visibility.Visible, compact.BadgeVisibility);
            Assert.Equal(" PLEASE WAIT...", compact.FormattedAccentText);

            var twoLine = new ScadaStatusBar
            {
                Variant = ScadaStatusBarVariant.TwoLineBanner,
                Severity = ScadaStatusSeverity.Warning,
                BadgeText = "DERATED",
                MessageText = "Turbine operating at 70% power cap."
            };
            Assert.Equal(ScadaStatusBar.TwoLineBannerHeight, twoLine.Height, 1);
            Assert.Equal(TextWrapping.Wrap, twoLine.EffectiveMessageWrapping);

            // Verify every severity resolves a distinct non-null palette with quiet neutral nominal outer border.
            var nominalPalette = ScadaStatusBar.ResolvePalette(ScadaStatusSeverity.Nominal);
            Assert.Equal(WindPark.UI.Theme.ScadaThemeManager.CurrentPalette.BorderMajor.Color, ((SolidColorBrush)nominalPalette.Border).Color);

            foreach (ScadaStatusSeverity sev in Enum.GetValues<ScadaStatusSeverity>())
            {
                compact.Severity = sev;
                Assert.NotNull(compact.EffectiveBackground);
                Assert.NotNull(compact.EffectiveBorderBrush);
                Assert.NotNull(compact.EffectiveBadgeForeground);
                Assert.NotNull(compact.EffectiveMessageForeground);
                Assert.False(compact.HasAnimatedProperties);
            }
        });
    }

    [Fact]
    public void ScadaStatusBar_XamlContainsZeroStoryboards_AndMigratedConsolesUseUnifiedControl()
    {
        string repoRoot = LocateRepoRoot();
        string controlXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "ui", "Controls", "ScadaStatusBar.xaml"));
        Assert.DoesNotContain("Storyboard", controlXaml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DoubleAnimation", controlXaml, StringComparison.OrdinalIgnoreCase);

        string[] migratedWindows =
        [
            "MainWindow.xaml",
            "TurbineDetailWindow.xaml",
            "BessGridControlWindow.xaml",
            "CrewDetailWindow.xaml",
            "CrewResourceStatusWindow.xaml",
            "GlobalFeatheringWindow.xaml",
            "AlertsManagementWindow.xaml",
            "DebugControlsWindow.xaml"
        ];

        foreach (string file in migratedWindows)
        {
            string xaml = File.ReadAllText(Path.Combine(repoRoot, "src", "ui", file));
            Assert.Contains("<controls:ScadaStatusBar", xaml, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TopBarRedesign_RetiresPoiAndCollapsibleBanners_AndMaintainsZeroHeightJitter()
    {
        string repoRoot = LocateRepoRoot();
        string mainXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "ui", "MainWindow.xaml"));

        // BL-097: Retired POI pill and collapsible startup/emergency banner stack
        Assert.DoesNotContain("WP_TOP_KPI_POI", mainXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("WP_EMERGENCY_BANNER", mainXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("WP_STANDBY_STATUS_BANNER", mainXaml, StringComparison.Ordinal);
        Assert.Contains("WP_TOP_PLANT_STATUS_BAR", mainXaml, StringComparison.Ordinal);

        WpfTestStaRunner.Run(() =>
        {
            var standbySession = new WindPark.Adapters.Session.StandbySimulationSessionHost(debugUiEnabled: false);
            using var silentAudio = new ScadaAudioService(enableDispatcherTimer: false, suppressAllPlayback: true);
            var win = new MainWindow(standbySession, false, audioService: silentAudio)
            {
                Width = 1260,
                Height = 720,
                ShowInTaskbar = false,
                Left = -10000,
                Top = -10000
            };
            win.Show();
            win.UpdateLayout();

            try
            {
                var vm = Assert.IsType<WindPark.UI.ViewModels.ScadaMainViewModel>(win.DataContext);
                var topBar = Assert.IsType<System.Windows.Controls.Border>(win.FindName("WP_TOP_BAR"));
                var plantStatusBar = Assert.IsType<ScadaStatusBar>(win.FindName("WP_TOP_PLANT_STATUS_BAR"));

                // Standby state
                Assert.Equal(ScadaStatusSeverity.Offline, vm.TopPlantStatusSeverity);
                Assert.Equal("OFFLINE STANDBY", vm.TopPlantStatusBadgeText);
                double standbyTopBarHeight = topBar.ActualHeight;
                Assert.Equal(ScadaStatusBar.CompactInlineHeight, plantStatusBar.ActualHeight, 1);

                // Loading state
                vm.SetLoadingBannerState(true, isResuming: false);
                win.UpdateLayout();
                Assert.Equal(ScadaStatusSeverity.Offline, vm.TopPlantStatusSeverity);
                Assert.Equal("LOADING", vm.TopPlantStatusBadgeText);
                Assert.Equal("PLEASE WAIT...", vm.TopPlantStatusAccentText);
                Assert.Equal(standbyTopBarHeight, topBar.ActualHeight, 1);

                // Boot hydration link-up state
                vm.SetBootHydrationBannerState(true, "Synchronizing 138 kV switchyard");
                win.UpdateLayout();
                Assert.Equal(ScadaStatusSeverity.Info, vm.TopPlantStatusSeverity);
                Assert.Equal("LINKING ONLINE", vm.TopPlantStatusBadgeText);
                Assert.Equal(standbyTopBarHeight, topBar.ActualHeight, 1);

                // Complete hydration back to standby / zero height delta
                vm.SetBootHydrationBannerState(false);
                win.UpdateLayout();
                Assert.Equal(standbyTopBarHeight, topBar.ActualHeight, 1);
            }
            finally
            {
                win.Close();
            }
        });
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
