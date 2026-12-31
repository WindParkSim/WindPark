using System.IO;
using System.Windows;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI;
using WindPark.UI.Audio;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

/// <summary>
/// BL-100 WPF UI and ViewModel verification tests validating the unified 7-tab Plant Construction Hub,
/// Compact B 3-step New Project Walkthrough (embedding unmodified WorkTicketView), dedicated 52-item
/// Catalog Browser, and TurbineDetailWindow Tab 6 read-only consolidation.
/// </summary>
[Collection("WpfUi")]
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
        Assert.Equal("ACTIVE", vm.ActiveTabKey);

        // Switch to Turbines matrix: projects all 15 retrofit columns and every commissioned turbine row
        vm.SelectTabCommand.Execute("TURBINES");
        Assert.Equal("TURBINES", vm.ActiveTabKey);
        Assert.Equal(15, vm.RetrofitColumns.Count);
        Assert.Equal(session.CurrentSnapshot.TurbineFleet.Turbines.Count, vm.TurbineMatrixRows.Count);
        Assert.All(vm.TurbineMatrixRows, row => Assert.Equal(15, row.Pins.Count));

        // Switch across BESS, Substation, Workforce, Plant & Access, Admin HQ, Active Projects
        vm.SelectTabCommand.Execute("BESS");
        Assert.NotEmpty(vm.BessRackChips);
        Assert.NotEmpty(vm.CurrentSystemCards);

        vm.SelectTabCommand.Execute("HQ");
        Assert.Equal(7, vm.CurrentSystemCards.Count);
        Assert.Contains(vm.CurrentSystemCards, c => c.UpgradeId == "HQ_CMO_OFFICE");
        Assert.Contains(vm.CurrentSystemCards, c => c.UpgradeId == "HQ_VISITORS_CENTER");
        Assert.Contains(vm.CurrentSystemCards, c => c.UpgradeId == "HQ_GRANTS_MANAGER");

        vm.SelectTabCommand.Execute("ACTIVE");
        Assert.Equal("ACTIVE", vm.ActiveTabKey);
    }

    [Fact]
    public async Task NewProjectWalkthroughViewModel_CompactB_InspectsInstalledItems_AndSubmitsPlantAndBatchRetrofit()
    {
        await using var session = CreateSession(installedPlantUpgrades: ["HQ_CFO_OFFICE"]);

        var vm = new NewProjectWalkthroughViewModel(session);
        Assert.Equal(1, vm.Step);
        Assert.True(vm.BuildReadyOnly);
        Assert.True(vm.Step1Rows.Count < 63);
        Assert.DoesNotContain(vm.Step1Rows, r => r.Item.Id == "HQ_CFO_OFFICE");

        // Unchecking Build Ready reveals all 63 catalog rows (including installed items for Compact B inspection).
        vm.BuildReadyOnly = false;
        Assert.Equal(63, vm.Step1Rows.Count);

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
            string? Out(string name) => string.IsNullOrWhiteSpace(captureDir) ? null : Path.Combine(captureDir, name);

            var hub = new FarmExpansionWindow(session, initialTurbineId: "TUR-001");
            try
            {
                var vm = Assert.IsType<FarmExpansionViewModel>(hub.DataContext);
                var rtbTurbines = WpfVisualCaptureHelper.ShowAndCaptureWindow(hub, Out("01-hub-turbines-matrix.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtbTurbines, "FarmExpansionWindow Turbines Matrix");

                if (!string.IsNullOrWhiteSpace(captureDir))
                {
                    void CaptureTab(string tabKey, string filename)
                    {
                        vm.SelectTabCommand.Execute(tabKey);
                        var rtb = WpfVisualCaptureHelper.CaptureRenderedWindow(hub, Out(filename));
                        WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb, $"FarmExpansionWindow Tab {tabKey}");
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
                var rtbStep1 = WpfVisualCaptureHelper.ShowAndCaptureWindow(w1, Out("08-walkthrough-step1.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtbStep1, "NewProjectWalkthroughWindow Step 1");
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
                    WpfVisualCaptureHelper.ShowAndCaptureWindow(w2, Out("09-walkthrough-step2-retrofit.png"));
                    var w2Vm = Assert.IsType<NewProjectWalkthroughViewModel>(w2.DataContext);
                    w2Vm.NextCommand.Execute(null);
                    var rtbStep3 = WpfVisualCaptureHelper.CaptureRenderedWindow(w2, Out("11-walkthrough-step3-ticket.png"));
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(rtbStep3, "NewProjectWalkthroughWindow Step 3 WorkTicketView");
                }
                finally
                {
                    w2.Close();
                }

                var w2p = new NewProjectWalkthroughWindow(session, initialUpgradeId: "HQ_VISITORS_CENTER");
                try
                {
                    WpfVisualCaptureHelper.ShowAndCaptureWindow(w2p, Out("10-walkthrough-step2-plant.png"));
                }
                finally
                {
                    w2p.Close();
                }

                var w2pad = new NewProjectWalkthroughWindow(session, initialUpgradeId: "TURB-NEW-PAD");
                try
                {
                    WpfVisualCaptureHelper.ShowAndCaptureWindow(w2pad, Out("14-walkthrough-step2-newpad.png"));
                }
                finally
                {
                    w2pad.Close();
                }

                var w2rep = new NewProjectWalkthroughWindow(session, initialUpgradeId: "TURB-REPOWER", preselectedUnitId: "TUR-001");
                try
                {
                    WpfVisualCaptureHelper.ShowAndCaptureWindow(w2rep, Out("15-walkthrough-step2-repower.png"));
                }
                finally
                {
                    w2rep.Close();
                }
            }

            var browser = new ProjectCatalogBrowserWindow(session);
            try
            {
                var rtbCat = WpfVisualCaptureHelper.ShowAndCaptureWindow(browser, Out("12-catalog-browser.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtbCat, "ProjectCatalogBrowserWindow");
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
                    tvm.SelectedTabIndex = TurbineDetailViewModel.ControllersTabIndex;
                    WpfVisualCaptureHelper.ShowAndCaptureWindow(tdet, null);
                    WpfVisualCaptureHelper.ScrollElementIntoViewAndCapture(tdet, "WP_TDET_RETROFITS_CARD", Out("13-turbine-detail-tab6.png"));
                }
                finally
                {
                    tdet.Close();
                }
            }
        });
    }

    [Fact]
    public async Task Bl128_Bl131_NevadaWalkthrough_BuildReadyDefaultChecked_NextStepUpdatesOnFilterToggle_AndCatalogParity()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var nvBundle = MapPresetLoader.LoadMap(dataDir, "nevada-mojave-desert");
        var nvWorld = MapPresetLoader.CreateInitialWorld(nvBundle, initialWindSpeedMps: 8.5);
        var nvOrch = new SimulationOrchestrator(910205UL, 1, nvWorld, [], enforceWallClockWatchdog: false);
        await using var nvSession = new SimulationSessionHost(nvBundle.Map.DisplayName, nvOrch, nvBundle.Map.MapId);

        var vm = new NewProjectWalkthroughViewModel(nvSession, nvBundle);
        Assert.True(vm.BuildReadyOnly);
        Assert.All(vm.Step1Rows, r => Assert.True(r.CanOrder));

        // Select Substation Sequential Tier Expansion while Build Ready is checked -> Next Step MUST be enabled!
        var subRow = vm.Step1Rows.Single(r => r.Item.Id == "SUB-TIER-UPG");
        vm.SelectedRow = subRow;
        Assert.True(vm.CanAdvance);

        // Toggle Build Ready OFF and back ON without switching rows -> Next Step MUST stay enabled (BL-128 regression)!
        vm.BuildReadyOnly = false;
        Assert.Equal("SUB-TIER-UPG", vm.SelectedRow?.Item.Id);
        Assert.True(vm.CanAdvance);

        vm.BuildReadyOnly = true;
        Assert.Equal("SUB-TIER-UPG", vm.SelectedRow?.Item.Id);
        Assert.True(vm.CanAdvance);

        // Walk Steps 1 -> 2 -> 3 for greenfield Tier 1 Substation and verify 2 no-LOTO phases in Step 3 preview!
        vm.NextCommand.Execute(null);
        Assert.Equal(2, vm.Step);
        Assert.Contains("No LOTO required", vm.SelectedItemLoto, StringComparison.OrdinalIgnoreCase);
        Assert.True(vm.CanAdvance);
        vm.NextCommand.Execute(null);
        Assert.Equal(3, vm.Step);
        Assert.Equal("[INF-SUB]", vm.TicketContext.TicketTitleCodeDisplay);
        Assert.Equal("NO LOTO", vm.TicketContext.SafetyBadge);
        Assert.Equal(2, vm.TicketContext.ChildLinkedTickets.Count);

        // Verify toggling Build Ready ON from an unorderable row immediately selects a build-ready item and enables Next Step!
        vm.JumpStepCommand.Execute("1");
        vm.BuildReadyOnly = false;
        var lockedPad = vm.Step1Rows.Single(r => r.Item.Id == "TURB-NEW-PAD");
        vm.SelectedRow = lockedPad;
        Assert.False(vm.CanAdvance);
        vm.BuildReadyOnly = true;
        Assert.NotNull(vm.SelectedRow);
        Assert.True(vm.SelectedRow!.CanOrder);
        Assert.True(vm.CanAdvance);

        // Deep-linking to an already-installed item automatically unchecks Build Ready so it remains inspectable.
        await using var txSession = CreateSession(installedPlantUpgrades: ["HQ_CFO_OFFICE"]);
        var deepVm = new NewProjectWalkthroughViewModel(txSession, initialUpgradeId: "HQ_CFO_OFFICE");
        Assert.False(deepVm.BuildReadyOnly);
        Assert.Equal("HQ_CFO_OFFICE", deepVm.SelectedRow?.Item.Id);
        Assert.Equal(1, deepVm.Step);
        Assert.False(deepVm.CanAdvance);

        // Verify XAML & Help mock-up parity for renamed "Build Ready" label (zero legacy "Ready Only").
        string repoRoot = LocateRepoRoot();
        string walkthroughXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "ui", "NewProjectWalkthroughWindow.xaml"));
        string catalogXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "ui", "ProjectCatalogBrowserWindow.xaml"));
        string helpHtml = File.ReadAllText(Path.Combine(repoRoot, "docs", "help", "construction-projects-guide.html"));

        Assert.Contains("Content=\"Build Ready\"", walkthroughXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Content=\"Ready Only\"", walkthroughXaml, StringComparison.Ordinal);
        Assert.Contains("Content=\"Build Ready\"", catalogXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Content=\"Ready Only\"", catalogXaml, StringComparison.Ordinal);
        Assert.Contains("Build Ready", helpHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("Ready Only", helpHtml, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Bl130_Bl129_NevadaTier0SwitchyardEmptyState_UnifiedCardHeaders_AndVisualCapture()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var nvBundle = MapPresetLoader.LoadMap(dataDir, "nevada-mojave-desert");
        var nvWorld = MapPresetLoader.CreateInitialWorld(nvBundle, initialWindSpeedMps: 8.5);
        var nvOrch = new SimulationOrchestrator(910209UL, 1, nvWorld, [], enforceWallClockWatchdog: false);
        await using var nvSession = new SimulationSessionHost(nvBundle.Map.DisplayName, nvOrch, nvBundle.Map.MapId);

        // BL-130: Tier 0 Switchyard MUST NOT synthesize phantom breakers or allow aux switching.
        var bessVm = new BessGridControlViewModel(nvSession);
        Assert.Empty(bessVm.Feeders);
        Assert.Equal(Visibility.Visible, bessVm.SwitchyardEmptyVisibility);
        Assert.Equal(Visibility.Visible, bessVm.BessRacksEmptyVisibility);
        Assert.False(bessVm.CanOperateSubstationAux);
        Assert.Contains("TIER 0 GREENFIELD", bessVm.SwitchyardEmptyTitle, StringComparison.OrdinalIgnoreCase);

        // BL-130: Active greenfield Tier 1 build updates Switchyard empty guidance and shows EXT-HV in Work Orders.
        var buildingWorld = nvWorld with
        {
            WorkEmergency = nvWorld.WorkEmergency with
            {
                ActiveSubstationUpgrade = new SubstationUpgradeProjectRecord("SUB-UPG-T1", 1, 515_000.0, 240, RequiresFullSubstationLoto: false, GateBlockedReason: null),
                WorkOrders =
                [
                    new WorkOrderRecord("SUB-UPG-T1", "SUB-001", WorkOrderSubsystem.MV_FEEDER_SUBSTATION, WorkOrderType.MAJOR_COMPONENT_SWAP, WorkSchedulingMode.PLANNED_WINDOW, WorkOrderStatus.IN_PROGRESS, false, 240, 515_000.0, DispatchResourceType.EXTERNAL_CONTRACTOR, DispatchPriority.NORMAL, DisplayTitle: "Build Tier 1 Substation (SUB-001) | Phase 1/2 (Site Prep & Grounding)", AssignedCrewName: "HV Switchyard Engineering Contractor", AssignedUnitCallsign: "EXT-HV", IsMasterWorkOrder: true, IsCapitalExpansion: true, ExpansionProjectId: "SUB-UPG-T1", PhaseIndex: 1, PhaseTotalCount: 2)
                ]
            }
        };
        var buildingOrch = new SimulationOrchestrator(910210UL, 1, buildingWorld, [], enforceWallClockWatchdog: false);
        await using var buildingSession = new SimulationSessionHost(nvBundle.Map.DisplayName, buildingOrch, nvBundle.Map.MapId);
        bessVm.RefreshFromSnapshot(buildingSession.CurrentSnapshot);
        Assert.Empty(bessVm.Feeders);
        Assert.Contains("UNDER CONSTRUCTION", bessVm.SwitchyardEmptyTitle, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("no switchyard LOTO is required", bessVm.SwitchyardEmptyMessage, StringComparison.OrdinalIgnoreCase);

        using var mainVm = new ScadaMainViewModel(buildingSession);
        var woRow = Assert.Single(mainVm.WorkOrders, w => w.WorkOrderId == "SUB-UPG-T1");
        Assert.Equal("EXT-HV", woRow.CrewDisplay);

        // BL-129: Canonical ScadaCardHeaderTextStyle exists and is applied across MainWindow, Switchyard, and WorkTicketView.
        string repoRoot = LocateRepoRoot();
        string themeXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "ui", "Theme", "ScadaTheme.xaml"));
        string mainXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "ui", "MainWindow.xaml"));
        string bessXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "ui", "BessGridControlWindow.xaml"));
        string ticketXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "ui", "Controls", "WorkTicketView.xaml"));
        Assert.Contains("x:Key=\"ScadaCardHeaderTextStyle\"", themeXaml, StringComparison.Ordinal);
        Assert.Contains("WP_ALARMS_HEADER\" Grid.Column=\"0\" Text=\"SCADA ALARM ANNUNCIATOR\" Style=\"{StaticResource ScadaCardHeaderTextStyle}\"", mainXaml, StringComparison.Ordinal);
        Assert.Contains("WP_WO_DISPATCH_LABEL\" Grid.Column=\"0\" Text=\"DISPATCH &amp; EMERGENCY RESPONSE\" Style=\"{StaticResource ScadaCardHeaderTextStyle}\"", mainXaml, StringComparison.Ordinal);
        Assert.Contains("WP_SYS_SWITCHYARD_LABEL\" Text=\"SWITCHYARD &amp; AUXILIARY POWER\" Style=\"{StaticResource ScadaCardHeaderTextStyle}\"", mainXaml, StringComparison.Ordinal);
        Assert.Contains("Text=\"BLACK-START AUXILIARY BUS &amp; SEQUENTIAL RAMP-IN\" Style=\"{StaticResource ScadaCardHeaderTextStyle}\"", bessXaml, StringComparison.Ordinal);
        Assert.Contains("Text=\"WORK ORDER TEMPLATE\" Style=\"{StaticResource ScadaCardHeaderTextStyle}\"", ticketXaml, StringComparison.Ordinal);

        // Visual verification capture + dark-surface assertion for all modified screens.
        string? captureDir = Environment.GetEnvironmentVariable("WINDPARK_CAPTURE_BL128_DIR");
        if (!string.IsNullOrWhiteSpace(captureDir))
        {
            Directory.CreateDirectory(captureDir);
        }

        await using var txSession = CreateSession();
        WpfTestStaRunner.Run(() =>
        {
            string? Out(string name) => string.IsNullOrWhiteSpace(captureDir) ? null : Path.Combine(captureDir, name);

            var bessWin = new BessGridControlWindow(nvSession);
            try
            {
                var rtb = WpfVisualCaptureHelper.ShowAndCaptureWindow(bessWin, Out("01-nevada-tier0-switchyard-empty.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb, "BessGridControlWindow Nevada Tier 0");
            }
            finally
            {
                bessWin.Close();
            }

            var w1 = new NewProjectWalkthroughWindow(nvSession);
            try
            {
                var w1Vm = Assert.IsType<NewProjectWalkthroughViewModel>(w1.DataContext);
                w1Vm.SelectedRow = w1Vm.Step1Rows.Single(r => r.Item.Id == "SUB-TIER-UPG");
                var rtb = WpfVisualCaptureHelper.ShowAndCaptureWindow(w1, Out("02-nevada-tier0-walkthrough-step1.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb, "NewProjectWalkthroughWindow Nevada Tier 0 Step 1");
            }
            finally
            {
                w1.Close();
            }

            var browser = new ProjectCatalogBrowserWindow(txSession);
            try
            {
                var rtb = WpfVisualCaptureHelper.ShowAndCaptureWindow(browser, Out("03-catalog-browser-aligned-row.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb, "ProjectCatalogBrowserWindow Aligned Row");
            }
            finally
            {
                browser.Close();
            }

            if (!string.IsNullOrWhiteSpace(captureDir))
            {
                using var silentAudio = new ScadaAudioService(enableDispatcherTimer: false, suppressAllPlayback: true);
                var mainWin = new MainWindow(txSession, audioService: silentAudio);
                try
                {
                    var rtb = WpfVisualCaptureHelper.ShowAndCaptureWindow(mainWin, Out("04-mainwindow-unified-headers.png"));
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb, "MainWindow Unified Card Headers");
                }
                finally
                {
                    mainWin.Close();
                }
            }
        });
    }

    [Fact]
    public async Task QueuedConstructionOrder_ImmediatelyMarksProjectQueued_BlocksDuplicateOrder_AndReconcilesOnNextTick()
    {
        await using var nvSession = CreateSession("nevada-mojave-desert");
        nvSession.SetPaused(true);

        var hubVm = new FarmExpansionViewModel(nvSession);
        hubVm.SelectTabCommand.Execute("SUBSTATION");
        Assert.True(hubVm.CurrentSystemCards.Single(c => c.UpgradeId == "BUILD_ATS_001").CanOrder);

        // 1. Order BUILD_ATS_001 while paused (no tick has elapsed yet).
        var walkthrough = new NewProjectWalkthroughViewModel(nvSession, hubVm.MapBundle, initialUpgradeId: "BUILD_ATS_001");
        Assert.Equal(2, walkthrough.Step);
        walkthrough.NextCommand.Execute(null);
        Assert.Equal(3, walkthrough.Step);
        Assert.True(walkthrough.TrySubmitProject());

        // Immediately locked in walkthrough (no duplicate submission allowed).
        Assert.False(walkthrough.CanAdvance);
        Assert.False(walkthrough.TrySubmitProject());

        // Immediately reflected on Construction Hub cards & Active Projects tab.
        hubVm.RefreshFromSnapshot(nvSession.CurrentSnapshot);
        var atsCard = hubVm.CurrentSystemCards.Single(c => c.UpgradeId == "BUILD_ATS_001");
        Assert.False(atsCard.CanOrder);
        Assert.Equal("◐ QUEUED", atsCard.StatusBadge);
        Assert.Equal("Queued", atsCard.ButtonLabel);
        Assert.Contains(hubVm.ActiveProjectRows, r => r.WorkOrderId == "QUEUED" && r.GateBadge == "QUEUED" && r.Title.Contains("Transfer Switch", StringComparison.OrdinalIgnoreCase));

        // Opening a brand-new walkthrough before the next tick also sees BUILD_ATS_001 as Queued / non-orderable.
        var freshWalkthrough = new NewProjectWalkthroughViewModel(nvSession, hubVm.MapBundle, initialUpgradeId: "BUILD_ATS_001");
        Assert.False(freshWalkthrough.BuildReadyOnly);
        Assert.NotNull(freshWalkthrough.SelectedRow);
        Assert.False(freshWalkthrough.SelectedRow!.CanOrder);
        Assert.Equal("Queued", freshWalkthrough.SelectedRow.StatusLabel);
        Assert.False(freshWalkthrough.CanAdvance);

        // 2. Order SUB-TIER-UPG directly from hubVm while paused -> immediately queued & disabled.
        var subUpg = new NewProjectWalkthroughViewModel(nvSession, hubVm.MapBundle, initialUpgradeId: "SUB-TIER-UPG");
        subUpg.NextCommand.Execute(null);
        Assert.True(subUpg.TrySubmitProject());
        hubVm.RefreshFromSnapshot(nvSession.CurrentSnapshot);
        Assert.False(hubVm.PrimaryTabActionEnabled);
        Assert.Contains("Queued", hubVm.PrimaryTabActionLabel, StringComparison.OrdinalIgnoreCase);

        // 3. Step simulation by 1 tick with engine-authoritative active projects -> QUEUED placeholders clear cleanly with zero duplicates.
        var steppedSnap = await nvSession.StepOnceAsync();
        var nextSnap = steppedSnap with
        {
            WorkEmergency = steppedSnap.WorkEmergency with
            {
                ActivePlantUpgrades =
                [
                    new PlantUpgradeProjectRecord(
                        ProjectId: "UPGRD-BLD-ATS",
                        UpgradeId: "BUILD_ATS_001",
                        DisplayName: "Automatic Transfer Switch (ATS-001)",
                        Category: "SUBSTATION",
                        TargetScope: "ATS-001",
                        CapexUsd: 38_000.0,
                        TicksRemaining: 240,
                        TotalTicks: 240,
                        LotoGateKind: UpgradeLotoGateKind.NONE,
                        GateBlockedReason: null)
                ],
                ActiveSubstationUpgrade = new SubstationUpgradeProjectRecord(
                    UpgradeId: "SUB-UPG-T3",
                    TargetTier: 3,
                    CapexUsd: 500_000.0,
                    TicksRemaining: 720,
                    RequiresFullSubstationLoto: true,
                    GateBlockedReason: null)
            }
        };
        hubVm.RefreshFromSnapshot(nextSnap);
        Assert.DoesNotContain(hubVm.ActiveProjectRows, r => r.WorkOrderId == "QUEUED");
        atsCard = hubVm.CurrentSystemCards.Single(c => c.UpgradeId == "BUILD_ATS_001");
        Assert.False(atsCard.CanOrder);
        Assert.Equal("◐ BUILDING", atsCard.StatusBadge);
        Assert.Equal("In Progress", atsCard.ButtonLabel);
        Assert.Single(hubVm.ActiveProjectRows, r => r.Target == "ATS-001");
        Assert.Single(hubVm.ActiveProjectRows, r => r.Target == "SUB-001");
    }

    [Fact]
    public async Task UnpausedWalkthrough_AcrossTickBoundary_OrdersBuildUpsAndAts_RemainsQueuedUntilExecuted()
    {
        await using var nvSession = CreateSession("nevada-mojave-desert");
        nvSession.SetPaused(false);
        await nvSession.StepOnceAsync();
        Assert.Equal(1, nvSession.CurrentSnapshot.Tick);

        var hubVm = new FarmExpansionViewModel(nvSession);
        Assert.Equal("ACTIVE", hubVm.ActiveTabKey);

        // Open UPS walkthrough at Tick 1, then advance 2 ticks while dialog stays open (Tick -> 3).
        var upsWalkthrough = new NewProjectWalkthroughViewModel(nvSession, hubVm.MapBundle, initialUpgradeId: "BUILD_UPS_001");
        Assert.Equal(2, upsWalkthrough.Step);
        await nvSession.StepOnceAsync();
        await nvSession.StepOnceAsync();
        Assert.Equal(3, nvSession.CurrentSnapshot.Tick);

        // Submitting at Tick 3 must NOT immediately evict BUILD_UPS_001 on ReconcileSnapshot(Tick 3).
        upsWalkthrough.NextCommand.Execute(null);
        Assert.Equal(3, upsWalkthrough.Step);
        Assert.True(upsWalkthrough.TrySubmitProject());

        hubVm.RefreshFromSnapshot(nvSession.CurrentSnapshot);
        Assert.Equal(Visibility.Collapsed, hubVm.EmptyActiveProjectsVisibility);
        var queuedUpsRow = hubVm.ActiveProjectRows.Single(r =>
            r.WorkOrderId == "QUEUED" && r.GateBadge == "QUEUED" && r.Title.Contains("UPS", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("Job queued", queuedUpsRow.PhaseDisplay);
        Assert.Equal("Job queued", queuedUpsRow.GateSubline);
        Assert.DoesNotContain("tick", queuedUpsRow.PhaseDisplay, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("tick", queuedUpsRow.GateSubline, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("simulation", queuedUpsRow.GateSubline, StringComparison.OrdinalIgnoreCase);

        hubVm.SelectTabCommand.Execute("SUBSTATION");
        var upsCard = hubVm.CurrentSystemCards.Single(c => c.UpgradeId == "BUILD_UPS_001");
        Assert.False(upsCard.CanOrder);
        Assert.Equal("◐ QUEUED", upsCard.StatusBadge);
        Assert.Equal("Queued", upsCard.ButtonLabel);
        Assert.DoesNotContain("tick", upsCard.ButtonToolTip, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("simulation", upsCard.ButtonToolTip, StringComparison.OrdinalIgnoreCase);

        var freshUps = new NewProjectWalkthroughViewModel(nvSession, hubVm.MapBundle, initialUpgradeId: "BUILD_UPS_001");
        Assert.False(freshUps.BuildReadyOnly);
        Assert.NotNull(freshUps.SelectedRow);
        Assert.False(freshUps.SelectedRow!.CanOrder);
        Assert.Equal("Queued", freshUps.SelectedRow.StatusLabel);
        Assert.False(freshUps.CanAdvance);

        // Repeat cross-tick submission for BUILD_ATS_001: open at Tick 3, advance to Tick 5, submit.
        var atsWalkthrough = new NewProjectWalkthroughViewModel(nvSession, hubVm.MapBundle, initialUpgradeId: "BUILD_ATS_001");
        await nvSession.StepOnceAsync();
        await nvSession.StepOnceAsync();
        Assert.Equal(5, nvSession.CurrentSnapshot.Tick);

        atsWalkthrough.NextCommand.Execute(null);
        Assert.True(atsWalkthrough.TrySubmitProject());

        hubVm.RefreshFromSnapshot(nvSession.CurrentSnapshot);
        // UPS (submitted at Tick 3) has reconciled after Tick 4+; ATS (submitted at Tick 5) stays queued at Tick 5.
        Assert.Contains(hubVm.ActiveProjectRows, r =>
            r.WorkOrderId == "QUEUED" && r.GateBadge == "QUEUED" && r.Title.Contains("Transfer Switch", StringComparison.OrdinalIgnoreCase));
        var atsCard = hubVm.CurrentSystemCards.Single(c => c.UpgradeId == "BUILD_ATS_001");
        Assert.False(atsCard.CanOrder);
        Assert.Equal("◐ QUEUED", atsCard.StatusBadge);
        Assert.Equal("Queued", atsCard.ButtonLabel);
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
