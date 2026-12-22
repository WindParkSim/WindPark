using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

/// <summary>
/// BL-100 WPF UI and ViewModel verification tests validating the unified 7-tab Plant Construction Hub,
/// Compact B 3-step New Project Walkthrough (embedding unmodified WorkTicketView), dedicated 52-item
/// Catalog Browser, and TurbineDetailWindow Tab 6 read-only consolidation.
/// </summary>
public sealed class Bl100ConstructionUiTests
{
    private static SimulationSessionHost CreateSession(
        string mapId = "texas-high-plains",
        ulong seed = 910100UL,
        int subTier = 2,
        double cashUsd = 20_000_000.0,
        IReadOnlyList<string>? installedPlantUpgrades = null)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 8.0);
        world = world with
        {
            PlantBessGrid = world.PlantBessGrid with
            {
                SubstationTier = subTier,
                CashBalanceUsd = cashUsd,
                InstalledPlantUpgrades = installedPlantUpgrades ?? Array.Empty<string>()
            }
        };
        var orch = new SimulationOrchestrator(seed, 1, world, [], enforceWallClockWatchdog: false);
        return new SimulationSessionHost(
            mapTitle: bundle.Map.DisplayName,
            orchestrator: orch,
            mapId: bundle.Map.MapId);
    }

    [Fact]
    public async Task FarmExpansionViewModel_Projects7Tabs_TerseHeroMetrics_TurbinesMatrix_AndHqCards()
    {
        await using var session = CreateSession();
        var vm = new FarmExpansionViewModel(session);

        // Terse non-redundant hero metrics & 7-tab architecture
        Assert.EndsWith(" MW", vm.HeroNameplateDisplay);
        Assert.EndsWith("%", vm.HeroRetrofitCoverageDisplay);
        Assert.Contains("/", vm.HeroCrewsDisplay);
        Assert.Equal("TURBINES", vm.ActiveTabKey);

        // Turbines matrix projects all 13 retrofit columns and every commissioned turbine row
        Assert.Equal(13, vm.RetrofitColumns.Count);
        Assert.Equal(session.CurrentSnapshot.TurbineFleet.Turbines.Count, vm.TurbineMatrixRows.Count);
        Assert.All(vm.TurbineMatrixRows, row => Assert.Equal(13, row.Pins.Count));

        // Switch across BESS, Substation, Workforce, Plant & Access, Admin HQ, Active Projects
        vm.SelectTabCommand.Execute("BESS");
        Assert.NotEmpty(vm.BessRackChips);
        Assert.NotEmpty(vm.CurrentSystemCards);

        vm.SelectTabCommand.Execute("HQ");
        Assert.Equal(6, vm.CurrentSystemCards.Count);
        Assert.Contains(vm.CurrentSystemCards, c => c.UpgradeId == "HQ_CMO_OFFICE");
        Assert.Contains(vm.CurrentSystemCards, c => c.UpgradeId == "HQ_VISITORS_CENTER");

        vm.SelectTabCommand.Execute("ACTIVE");
        Assert.Equal("ACTIVE", vm.ActiveTabKey);
    }

    [Fact]
    public async Task NewProjectWalkthroughViewModel_CompactB_InspectsInstalledItems_AndSubmitsPlantAndBatchRetrofit()
    {
        await using var session = CreateSession(installedPlantUpgrades: ["HQ_CFO_OFFICE"]);

        var vm = new NewProjectWalkthroughViewModel(session);
        Assert.Equal(1, vm.Step);
        Assert.Equal(52, vm.Step1Rows.Count);

        // Compact B requirement: installed items remain selectable/inspectable, while Next Step is disabled!
        var installedRow = vm.Step1Rows.Single(r => r.Item.Id == "HQ_CFO_OFFICE");
        vm.SelectedRow = installedRow;
        Assert.Equal("Installed", vm.SelectedItemStatusLabel);
        Assert.False(vm.CanAdvance);

        // Select an orderable Plant Upgrade (HQ_CMO_OFFICE), walk Steps 1 -> 2 -> 3, verify Planned Window lock, and submit!
        var cmoRow = vm.Step1Rows.Single(r => r.Item.Id == "HQ_CMO_OFFICE");
        vm.SelectedRow = cmoRow;
        Assert.True(vm.CanAdvance);

        vm.NextCommand.Execute(null);
        Assert.Equal(2, vm.Step);
        Assert.True(vm.CanAdvance);

        vm.NextCommand.Execute(null);
        Assert.Equal(3, vm.Step);
        Assert.Equal("PLANNED WINDOW", vm.TicketContext.PriorityReadOnlyBadge);
        Assert.False(vm.TicketContext.CanSelectPlantCrew);
        Assert.True(vm.TrySubmitProject());

        // Also test batch retrofit walkthrough pre-opened to AERO_VORTEX_GEN selecting all eligible units.
        var rtrVm = new NewProjectWalkthroughViewModel(session, initialUpgradeId: "AERO_VORTEX_GEN", selectAllEligibleForRetrofit: true);
        Assert.Equal(2, rtrVm.Step);
        Assert.True(rtrVm.RetrofitUnits.Count(u => u.IsSelected) >= 2);
        rtrVm.NextCommand.Execute(null);
        Assert.Equal(3, rtrVm.Step);
        Assert.True(rtrVm.TicketContext.ChildLinkedTickets.Count >= 2); // Master links >=2 per-unit child tickets
        Assert.Equal(Visibility.Visible, rtrVm.TicketContext.ChildLinksGroupVisibility);
        Assert.True(rtrVm.TrySubmitProject());
    }

    [Fact]
    public async Task Bl100Windows_InstantiateCleanlyOnStaThread_WithLockedDimensionsAndCleanFooter()
    {
        await using var session = CreateSession();

        // Verify FarmExpansionWindow.xaml has zero ScadaStatusBar (clean CLOSE-only footer per locked mockup).
        string repoRoot = LocateRepoRoot();
        string farmXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "ui", "FarmExpansionWindow.xaml"));
        Assert.DoesNotContain("ScadaStatusBar", farmXaml, StringComparison.Ordinal);
        Assert.Contains("FrozenColumnCount=\"3\"", farmXaml, StringComparison.Ordinal);

        // Verify WorkTicketView is embedded verbatim in NewProjectWalkthroughWindow.
        string walkthroughXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "ui", "NewProjectWalkthroughWindow.xaml"));
        Assert.Contains("<controls:WorkTicketView", walkthroughXaml, StringComparison.Ordinal);

        WpfTestStaRunner.Run(() =>
        {
            var hub = new FarmExpansionWindow(session, initialTurbineId: "TUR-001");
            Assert.Equal(1240, hub.Width);
            Assert.Equal(780, hub.Height);
            hub.Close();

            var walkthrough = new NewProjectWalkthroughWindow(session);
            Assert.Equal(1060, walkthrough.Width);
            Assert.Equal(720, walkthrough.Height);
            Assert.Equal(ResizeMode.NoResize, walkthrough.ResizeMode);
            walkthrough.Close();

            var browser = new ProjectCatalogBrowserWindow(session);
            Assert.Equal(1140, browser.Width);
            Assert.Equal(740, browser.Height);
            browser.Close();

            var tdet = new TurbineDetailWindow(session, "TUR-001");
            var vm = Assert.IsType<TurbineDetailViewModel>(tdet.DataContext);
            Assert.StartsWith("$", vm.EstimatedRepowerSalvageDisplay);
            tdet.Close();
        });
    }

    [Fact]
    public async Task Bl100Windows_RenderDarkScadaSurfaceWithoutWhiteDataGridLeakage()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 8.5);
        var upgradedTurbines = world.TurbineFleet.Turbines
            .Select((t, idx) => idx switch
            {
                0 => t with { InstalledRetrofits = ["SERRATED_BLADES", "AERO_VORTEX_GEN", "PROBLADE_LEP", "LIGHTNING_BRUSH_KIT"] },
                1 => t with { InstalledRetrofits = ["SERRATED_BLADES", "HIGH_TEMP_COOLING", "YAW_BACKUP_BATTERY"] },
                2 => t with { InstalledRetrofits = ["AERO_VORTEX_GEN", "NACELLE_WEATHER_SEALS"] },
                _ => t
            })
            .ToList();

        var activePlant = new List<PlantUpgradeProjectRecord>
        {
            new("UPGRD-INF-TXL", "INF_TX_LINE_UPRATE", "POI Transmission Line Uprate & Dynamic Line Rating", "INFRASTRUCTURE", "POI LINE", 240_000.0, 2100, 3600, UpgradeLotoGateKind.NONE, null),
            new("HQ-HQ-SEC", "HQ_SECURITY_CENTER", "Site Security Operations & 911 Coordination Center", "ADMIN_HQ", "ADM-001", 88_000.0, 900, 1440, UpgradeLotoGateKind.NONE, null)
        };
        var activeOrders = new List<WorkOrderRecord>
        {
            new("UPGRD-INF-TXL", "SUB-001", WorkOrderSubsystem.MV_FEEDER_SUBSTATION, WorkOrderType.PREVENTIVE, WorkSchedulingMode.PLANNED_WINDOW, WorkOrderStatus.IN_PROGRESS, false, 2100, 240_000.0, DispatchResourceType.EXTERNAL_CONTRACTOR, DispatchPriority.NORMAL, TemplateId: "ec-plant-upgrade", DisplayTitle: "[INF-TXL] POI Transmission Line Uprate & Dynamic Line Rating", AssignedCrewName: "External HV Contractor", IsCapitalExpansion: true, ExpansionProjectId: "UPGRD-INF-TXL"),
            new("MNT-RTRF-TUR-003-01", "TUR-003", WorkOrderSubsystem.CMS_ANCILLARY, WorkOrderType.PREVENTIVE, WorkSchedulingMode.PLANNED_WINDOW, WorkOrderStatus.WAITING_OFFLINE_WINDOW, true, 90, 15_000.0, DispatchResourceType.EXTERNAL_CONTRACTOR, DispatchPriority.NORMAL, TemplateId: "ec-turbine-oem-retrofit", DisplayTitle: "OEM Retrofit: High-Wind Ride-Through", MajorComponentName: "HWRT_CONTROL_PACK", LotoScope: LotoScope.TURBINE)
        };

        world = world with
        {
            TurbineFleet = world.TurbineFleet with { Turbines = upgradedTurbines },
            PlantBessGrid = world.PlantBessGrid with
            {
                SubstationTier = 3,
                CashBalanceUsd = 14_250_000.0,
                InstalledPlantUpgrades = ["SUB_ONLINE_DGA", "SUB_TX_ONAF_COOLING", "BESS_OFFGAS_DETECT", "BAY_BREAK_ROOM", "SITE_ROAD_STABILIZATION", "HQ_CMO_OFFICE", "HQ_CHIEF_ENGINEER"]
            },
            WorkEmergency = world.WorkEmergency with
            {
                ActivePlantUpgrades = activePlant,
                WorkOrders = activeOrders
            }
        };

        var orch = new SimulationOrchestrator(910200UL, 1, world, [], enforceWallClockWatchdog: false);
        await using var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);
        string? captureDir = Environment.GetEnvironmentVariable("WINDPARK_CAPTURE_BL100_DIR");
        if (!string.IsNullOrWhiteSpace(captureDir))
        {
            Directory.CreateDirectory(captureDir);
        }

        WpfTestStaRunner.Run(() =>
        {
            static RenderTargetBitmap CaptureWindowBitmap(Window win, string? outPath)
            {
                var root = (FrameworkElement)win.Content;
                int w = Math.Max(1, (int)Math.Ceiling(root.ActualWidth + root.Margin.Left + root.Margin.Right));
                int h = Math.Max(1, (int)Math.Ceiling(root.ActualHeight + root.Margin.Top + root.Margin.Bottom));
                var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen())
                {
                    dc.DrawRectangle(win.Background ?? new SolidColorBrush(Color.FromRgb(13, 17, 23)), null, new Rect(0, 0, w, h));
                    var vb = new VisualBrush(root) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top };
                    dc.DrawRectangle(vb, null, new Rect(root.Margin.Left, root.Margin.Top, root.ActualWidth, root.ActualHeight));
                }
                rtb.Render(dv);

                if (!string.IsNullOrWhiteSpace(outPath))
                {
                    var enc = new PngBitmapEncoder();
                    enc.Frames.Add(BitmapFrame.Create(rtb));
                    using var fs = File.Create(outPath);
                    enc.Save(fs);
                }
                return rtb;
            }

            static RenderTargetBitmap RenderWindowOffscreen(Window win, string? outPath)
            {
                win.WindowStartupLocation = WindowStartupLocation.Manual;
                win.Left = -3400;
                win.Top = 0;
                win.ShowInTaskbar = false;
                win.ShowActivated = false;
                win.Show();
                PumpDispatcher(win.Dispatcher);
                win.UpdateLayout();
                PumpDispatcher(win.Dispatcher);
                return CaptureWindowBitmap(win, outPath);
            }

            static double ComputeBrightWhitePixelRatio(RenderTargetBitmap rtb)
            {
                int w = rtb.PixelWidth;
                int h = rtb.PixelHeight;
                int stride = w * 4;
                byte[] pixels = new byte[h * stride];
                rtb.CopyPixels(pixels, stride, 0);
                int brightCount = 0;
                int total = w * h;
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    byte b = pixels[i];
                    byte g = pixels[i + 1];
                    byte r = pixels[i + 2];
                    if (r > 225 && g > 225 && b > 225)
                    {
                        brightCount++;
                    }
                }
                return total == 0 ? 0.0 : (double)brightCount / total;
            }

            string? Out(string name) => string.IsNullOrWhiteSpace(captureDir) ? null : Path.Combine(captureDir, name);

            var hub = new FarmExpansionWindow(session, initialTurbineId: "TUR-001");
            try
            {
                var vm = Assert.IsType<FarmExpansionViewModel>(hub.DataContext);
                var rtbTurbines = RenderWindowOffscreen(hub, Out("01-hub-turbines-matrix.png"));
                Assert.True(ComputeBrightWhitePixelRatio(rtbTurbines) < 0.05, "Turbines Matrix rendered bright white background leakage!");

                if (!string.IsNullOrWhiteSpace(captureDir))
                {
                    void CaptureTab(string tabKey, string filename)
                    {
                        vm.SelectTabCommand.Execute(tabKey);
                        PumpDispatcher(hub.Dispatcher);
                        hub.UpdateLayout();
                        PumpDispatcher(hub.Dispatcher);
                        CaptureWindowBitmap(hub, Path.Combine(captureDir, filename));
                    }

                    CaptureTab("SUBSTATION", "02-hub-substation-cards.png");
                    CaptureTab("BESS", "03-hub-bess-cards.png");
                    CaptureTab("WORKFORCE", "04-hub-workforce-cards.png");
                    CaptureTab("PLANT", "05-hub-plant-cards.png");
                    CaptureTab("HQ", "06-hub-hq-cards.png");
                    CaptureTab("ACTIVE", "07-hub-active-projects.png");
                }
            }
            finally
            {
                hub.Close();
            }

            var w1 = new NewProjectWalkthroughWindow(session);
            try
            {
                var rtbStep1 = RenderWindowOffscreen(w1, Out("08-walkthrough-step1.png"));
                Assert.True(ComputeBrightWhitePixelRatio(rtbStep1) < 0.05, "Walkthrough Step 1 DataGrid rendered bright white background leakage!");
            }
            finally
            {
                w1.Close();
            }

            if (!string.IsNullOrWhiteSpace(captureDir))
            {
                var w2 = new NewProjectWalkthroughWindow(session, initialUpgradeId: "AERO_VORTEX_GEN", selectAllEligibleForRetrofit: true);
                try
                {
                    RenderWindowOffscreen(w2, Out("09-walkthrough-step2-retrofit.png"));
                    var w2Vm = Assert.IsType<NewProjectWalkthroughViewModel>(w2.DataContext);
                    w2Vm.NextCommand.Execute(null);
                    PumpDispatcher(w2.Dispatcher);
                    w2.UpdateLayout();
                    PumpDispatcher(w2.Dispatcher);
                    CaptureWindowBitmap(w2, Path.Combine(captureDir, "11-walkthrough-step3-ticket.png"));
                }
                finally
                {
                    w2.Close();
                }

                var w2p = new NewProjectWalkthroughWindow(session, initialUpgradeId: "HQ_VISITORS_CENTER");
                try
                {
                    RenderWindowOffscreen(w2p, Out("10-walkthrough-step2-plant.png"));
                }
                finally
                {
                    w2p.Close();
                }

                var w2pad = new NewProjectWalkthroughWindow(session, initialUpgradeId: "TURB-NEW-PAD");
                try
                {
                    RenderWindowOffscreen(w2pad, Out("14-walkthrough-step2-newpad.png"));
                }
                finally
                {
                    w2pad.Close();
                }

                var w2rep = new NewProjectWalkthroughWindow(session, initialUpgradeId: "TURB-REPOWER", preselectedUnitId: "TUR-001");
                try
                {
                    RenderWindowOffscreen(w2rep, Out("15-walkthrough-step2-repower.png"));
                }
                finally
                {
                    w2rep.Close();
                }
            }

            var browser = new ProjectCatalogBrowserWindow(session);
            try
            {
                var rtbCat = RenderWindowOffscreen(browser, Out("12-catalog-browser.png"));
                Assert.True(ComputeBrightWhitePixelRatio(rtbCat) < 0.05, "Project Catalog Browser DataGrid rendered bright white background leakage!");
            }
            finally
            {
                browser.Close();
            }

            if (!string.IsNullOrWhiteSpace(captureDir))
            {
                var tdet = new TurbineDetailWindow(session, "TUR-001");
                try
                {
                    var tvm = Assert.IsType<TurbineDetailViewModel>(tdet.DataContext);
                    tvm.SelectedTabIndex = 5;
                    RenderWindowOffscreen(tdet, null);
                    if (tdet.FindName("WP_TDET_RETROFITS_CARD") is FrameworkElement card)
                    {
                        card.BringIntoView();
                        PumpDispatcher(tdet.Dispatcher);
                        tdet.UpdateLayout();
                        PumpDispatcher(tdet.Dispatcher);
                    }
                    CaptureWindowBitmap(tdet, Out("13-turbine-detail-tab6.png"));
                }
                finally
                {
                    tdet.Close();
                }
            }
        });
    }

    private static void PumpDispatcher(Dispatcher dispatcher)
    {
        var frame = new DispatcherFrame();
        dispatcher.BeginInvoke(DispatcherPriority.Render, new DispatcherOperationCallback(_ =>
        {
            frame.Continue = false;
            return null;
        }), null);
        Dispatcher.PushFrame(frame);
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
        throw new InvalidOperationException("Unable to locate WindPark.sln.");
    }
}
