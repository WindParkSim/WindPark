using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI.Audio;
using WindPark.UI.Controls;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class Phase5BatchAConsolesTests
{
    private static string RepoRoot => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    private static (SimulationSessionHost Session, SimulationOrchestrator Orch, LoadedMapBundle Bundle) CreateLiveSession(string mapId = "nebraska-great-plains")
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.6);
        var orch = new SimulationOrchestrator(42178UL, 1, world, [], enforceWallClockWatchdog: false);
        var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId, debugUiEnabled: false);
        return (session, orch, bundle);
    }

    [Fact]
    public void ControlsAndRenderers_HaveZeroBinaryIsLightModeChecks()
    {
        string[] dirs =
        [
            Path.Combine(RepoRoot, "src", "ui", "Controls"),
            Path.Combine(RepoRoot, "src", "ui", "Rendering")
        ];
        var violations = new List<string>();
        foreach (string dir in dirs)
        {
            foreach (string path in Directory.EnumerateFiles(dir, "*.cs", SearchOption.TopDirectoryOnly))
            {
                string[] lines = File.ReadAllLines(path);
                for (int i = 0; i < lines.Length; i++)
                {
                    if (lines[i].Contains("IsLightMode", StringComparison.Ordinal))
                    {
                        violations.Add($"{Path.GetFileName(path)}:{i + 1}: {lines[i].Trim()}");
                    }
                }
            }
        }
        Assert.True(violations.Count == 0, "Binary IsLightMode checks fall back to Dark in Warm mode:\n" + string.Join('\n', violations));
    }

    [Fact]
    public async Task PlantDashboards_WindHistorianTab_RendersAcrossAllHorizonsAndThemes()
    {
        var (session, _, _) = CreateLiveSession();
        await using (session)
        {
            var prevTheme = ScadaThemeManager.CurrentMode;
            WpfTestStaRunner.Run(() =>
            {
                try
                {
                    foreach (var mode in new[] { UiThemeMode.GraphiteDark, UiThemeMode.Warm, UiThemeMode.WinCcLight })
                    {
                        ScadaThemeManager.ApplyTheme(mode, forceBroadcast: true);
                        var vm = new PlantDashboardsViewModel(session, PlantDashboardTab.WindHistorian);
                        Assert.True(vm.IsWindTab);
                        Assert.Equal(8, vm.KpiCards.Count);
                        Assert.True(vm.LegendItems.Count >= 4);
                        Assert.Contains("WIND SPEED HISTORIAN", vm.ChartTitle, StringComparison.Ordinal);

                        foreach (int horizon in new[] { 2, 24, 168, 720 })
                        {
                            vm.HorizonHours = horizon;
                            Assert.Equal(8, vm.KpiCards.Count);
                        }

                        var win = new PlantDashboardsWindow(session, PlantDashboardTab.WindHistorian);
                        try
                        {
                            var rtb = WpfVisualCaptureHelper.ShowAndCaptureWindow(win, outputPngPath: null);
                            Assert.True(rtb.PixelWidth > 200);
                            var canvas = win.FindName("WP_DASH_CHART_CANVAS") as Canvas;
                            Assert.NotNull(canvas);
                            Assert.True(canvas!.Children.Count > 0, "Wind Historian chart canvas should render vector shapes.");
                        }
                        finally
                        {
                            win.Close();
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
    public async Task DispatchOrder_And_WorkTicket_EnforcePhase5PolishInvariants()
    {
        string workTicketPath = Path.Combine(RepoRoot, "src", "ui", "Controls", "WorkTicketView.xaml");
        string xaml = File.ReadAllText(workTicketPath);
        Assert.DoesNotMatch(new Regex(@"#[0-9A-Fa-f]{6,8}"), xaml);
        Assert.DoesNotContain("MaintenanceWindowHintText", xaml, StringComparison.Ordinal);
        Assert.Contains("WP_TICKET_PRIORITY_STRIP", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "Text=\"{Binding TicketTitleCodeDisplay, Mode=OneWay}\" FontFamily=\"Consolas\" Foreground=\"{DynamicResource ScadaNominalBrush}\"",
            xaml,
            StringComparison.Ordinal);

        var (session, _, _) = CreateLiveSession();
        await using (session)
        {
            var prevTheme = ScadaThemeManager.CurrentMode;
            WpfTestStaRunner.Run(() =>
            {
                try
                {
                    foreach (var mode in new[] { UiThemeMode.GraphiteDark, UiThemeMode.Warm, UiThemeMode.WinCcLight })
                    {
                        ScadaThemeManager.ApplyTheme(mode, forceBroadcast: true);
                        var pal = ScadaThemeManager.CurrentPalette;
                        var vm = new DispatchOrderViewModel(session);

                        vm.SelectedPriority = DispatchPriority.SCHEDULE;
                        Assert.DoesNotContain("Add lead days", vm.DueDateLeadSubline, StringComparison.OrdinalIgnoreCase);
                        Assert.Equal(Visibility.Collapsed, vm.MaintenanceWindowHintVisibility);
                        var schedBrush = Assert.IsType<SolidColorBrush>(vm.TicketPriorityAccentBrush);
                        Assert.Equal(Color.FromRgb(0x69, 0x76, 0x82), schedBrush.Color);

                        vm.SelectedPriority = DispatchPriority.NORMAL;
                        var normBrush = Assert.IsType<SolidColorBrush>(vm.TicketPriorityAccentBrush);
                        Assert.Equal(Color.FromRgb(0x94, 0x77, 0x46), normBrush.Color);

                        vm.SelectedPriority = DispatchPriority.EMERGENCY;
                        var emgBrush = Assert.IsType<SolidColorBrush>(vm.TicketPriorityAccentBrush);
                        Assert.Equal(Color.FromRgb(0x9B, 0x5B, 0x5E), emgBrush.Color);

                        if (vm.SafetyBadge.Contains("LOTO", StringComparison.OrdinalIgnoreCase)
                            && !vm.SafetyBadge.Contains("NO LOTO", StringComparison.OrdinalIgnoreCase))
                        {
                            var safetyBrush = Assert.IsType<SolidColorBrush>(vm.SafetyBrush);
                            Assert.Equal(pal.LotoBadgeTxt.Color, safetyBrush.Color);
                            Assert.NotEqual(pal.AccentWarn.Color, safetyBrush.Color);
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
    public async Task BatchAConsoles_BadgesAndWatchIcons_ConformToRev6()
    {
        string[] xamlFiles =
        [
            "src/ui/TurbineDetailWindow.xaml",
            "src/ui/BessGridControlWindow.xaml",
            "src/ui/BessControlsWindow.xaml",
            "src/ui/PlantDashboardsWindow.xaml",
            "src/ui/FleetAutomationWindow.xaml",
            "src/ui/PlantPoliciesWindow.xaml",
            "src/ui/OtControllersWindow.xaml",
            "src/ui/OtControllerDetailWindow.xaml",
            "src/ui/SensorDetailWindow.xaml",
            "src/ui/AlertsManagementWindow.xaml",
            "src/ui/Controls/ScadaAlarmLongCard.xaml"
        ];
        string[] bannedHexes = ["#0E2A3F", "#2B210B", "#EAB308", "#1A2430"];
        foreach (string rel in xamlFiles)
        {
            string full = Path.Combine(RepoRoot, rel.Replace('/', Path.DirectorySeparatorChar));
            string content = File.ReadAllText(full);
            Assert.DoesNotContain("\u2197", content, StringComparison.Ordinal);
            foreach (string hex in bannedHexes)
            {
                Assert.DoesNotContain(hex, content, StringComparison.OrdinalIgnoreCase);
            }
        }

        // Shared priority tier helper check
        Assert.Equal(ScadaPriorityTier.Critical, ScadaEventRouter.ResolvePriorityTier(AlarmSeverity.CRITICAL, isLoto: false));
        Assert.Equal(ScadaPriorityTier.Warning, ScadaEventRouter.ResolvePriorityTier(AlarmSeverity.WARNING, isLoto: false));
        Assert.Equal(ScadaPriorityTier.Advisory, ScadaEventRouter.ResolvePriorityTier(AlarmSeverity.ADVISORY, isLoto: false));
        Assert.Equal(ScadaPriorityTier.Info, ScadaEventRouter.ResolvePriorityTier(AlarmSeverity.INFO, isLoto: false));
        Assert.Equal(ScadaPriorityTier.Loto, ScadaEventRouter.ResolvePriorityTier(AlarmSeverity.CRITICAL, isLoto: true));

        var (session, _, _) = CreateLiveSession();
        await using (session)
        {
            var sensors = ScadaSensorStatusBuilder.BuildAllSensors(session.CurrentSnapshot);
            Assert.NotEmpty(sensors);
            string sensorId = sensors[0].SensorId;

            WpfTestStaRunner.Run(() =>
            {
                var sensVm = new SensorDetailViewModel(session, sensorId);
                Assert.DoesNotContain("★", sensVm.WatchButtonLabel, StringComparison.Ordinal);
                Assert.DoesNotContain("☆", sensVm.WatchButtonLabel, StringComparison.Ordinal);

                var added = session.AddUserAlarmRule(sensorId, SensorAlarmComparisonOp.GREATER_OR_EQUAL, 999.0, AlarmSeverity.WARNING, "Phase 5 test");
                Assert.NotNull(added);
                var alrmVm = new AlertsManagementViewModel(session);
                Assert.Contains(alrmVm.Rules, r => r.PriorityTier == ScadaPriorityTier.Warning);
            });
        }
    }

    [Fact]
    public async Task Phase5_BatchAConsoles_CaptureThreeThemes_WhenRequested()
    {
        string? captureDir = Environment.GetEnvironmentVariable("WINDPARK_CAPTURE_VERIFY_DIR");
        if (string.IsNullOrWhiteSpace(captureDir))
        {
            return;
        }

        Directory.CreateDirectory(captureDir);
        var (session, orch, _) = CreateLiveSession();
        await using (session)
        {
            // Advance a few ticks so historian charts and telemetry have data points.
            for (int i = 0; i < 6; i++)
            {
                await orch.StepTickAsync();
            }

            var snap = session.CurrentSnapshot;
            string turbineId = snap.TurbineFleet.Turbines[0].TurbineId;
            var allSensors = ScadaSensorStatusBuilder.BuildAllSensors(snap);
            string sensorId = allSensors.FirstOrDefault(s => double.IsFinite(s.WarningThreshold) && Math.Abs(s.WarningThreshold - s.CriticalThreshold) > 0.1)?.SensorId
                ?? allSensors[0].SensorId;
            session.AddUserAlarmRule(sensorId, SensorAlarmComparisonOp.GREATER_OR_EQUAL, 85.0, AlarmSeverity.WARNING, "Temp check");
            session.AddUserAlarmRule(sensorId, SensorAlarmComparisonOp.GREATER_OR_EQUAL, 95.0, AlarmSeverity.CRITICAL, "Trip limit");

            var prevTheme = ScadaThemeManager.CurrentMode;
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

                        (string Slug, Func<Window> Factory)[] targets =
                        [
                            ("turbine-detail", () => new TurbineDetailWindow(session, turbineId)),
                            ("plant-dashboards-wind", () => new PlantDashboardsWindow(session, PlantDashboardTab.WindHistorian)),
                            ("bess-switchyard", () => new BessGridControlWindow(session)),
                            ("bess-controls", () => new BessControlsWindow(session)),
                            ("sensor-detail", () => new SensorDetailWindow(session, sensorId)),
                            ("ot-controllers", () => new OtControllersWindow(session)),
                            ("alerts-management", () => new AlertsManagementWindow(session)),
                            ("dispatch-order", () => new DispatchOrderWindow(session))
                        ];

                        foreach (var (slug, factory) in targets)
                        {
                            var win = factory();
                            try
                            {
                                string outPath = Path.Combine(captureDir, $"phase5-{slug}-{suffix}.png");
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
                }
                finally
                {
                    ScadaThemeManager.ApplyTheme(prevTheme, forceBroadcast: true);
                }
            });
        }
    }
}
