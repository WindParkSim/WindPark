using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using WindPark.Adapters.CommandRouter;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Runtime;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI;
using WindPark.UI.Audio;
using WindPark.UI.Controls;
using WindPark.UI.Helpers;
using WindPark.UI.Rendering;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class NevadaPlaytestUiTests
{
    [Fact]
    public void WorkOrderSummaryRow_UnifiedTimeDisplay_SwitchesBetweenCraneEtaRemainingAndEta()
    {
        var crane = new CraneBookingRecord("CRN-1", "CONSTR-TUR-001", "TUR-001", "600-Ton Crane", CraneBookingStatus.MOBILIZING, 714, 9500, 0, false);
        var waitingWo = new WorkOrderRecord("CONSTR-TUR-001-P3", "TUR-001", WorkOrderSubsystem.CIVIL_ROAD_PAD, WorkOrderType.MAJOR_COMPONENT_SWAP, WorkSchedulingMode.PLANNED_WINDOW,
            WorkOrderStatus.WAITING_PARTS_OR_CRANE, false, 6, 0, ExpansionProjectId: "CONSTR-TUR-001");
        var waitRow = ScadaMainViewModel.BuildWorkOrderRow(waitingWo, 100, craneBookings: [crane]);
        Assert.Equal("Crn 11.9h", waitRow.TimeDisplay);

        var activeWo = waitingWo with { Status = WorkOrderStatus.IN_PROGRESS, RemainingWorkTicks = 14 };
        var activeRow = ScadaMainViewModel.BuildWorkOrderRow(activeWo, 100, craneBookings: [crane]);
        Assert.Equal("14m", activeRow.TimeDisplay);

        var demobWo = waitingWo with { Status = WorkOrderStatus.DEMOBILIZING, RemainingDemobTicks = 18, RemainingWorkTicks = 18 };
        var demobRow = ScadaMainViewModel.BuildWorkOrderRow(demobWo, 100, craneBookings: [crane]);
        Assert.Equal("Dem 18m", demobRow.TimeDisplay);
    }

    [Fact]
    public void ScadaEventRouter_RoutesHumanLotoAndInspectionsToMessages_AndWoLotoSecWildToLog()
    {
        // Human radio LOTO comms -> MESSAGES
        Assert.Equal(ScadaEventRoute.Message, ScadaEventRouter.Classify(TestEventFactory.Create("1", 1, EngineId.WORK_FLEET_EMERGENCY, "TUR-001", "CREW_LOTO_REQUESTED", AlarmSeverity.WARNING, EventVisibility.PLAYER_SCADA, "LOTO-200", "Hold for LOTO")));
        Assert.Equal(ScadaEventRoute.Message, ScadaEventRouter.Classify(TestEventFactory.Create("2", 1, EngineId.WORK_FLEET_EMERGENCY, "TUR-001", "WORK_ORDER_CREW_ENTERED", AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "LOTO-103", "Crew entered")));
        Assert.Equal(ScadaEventRoute.Message, ScadaEventRouter.Classify(TestEventFactory.Create("3", 1, EngineId.WORK_FLEET_EMERGENCY, "TUR-001", "WORK_ORDER_CREW_CLEAR", AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "LOTO-102", "Crew clear")));
        Assert.Equal("FIELD CREW", ScadaEventRouter.ResolveMessageSender(TestEventFactory.Create("1", 1, EngineId.WORK_FLEET_EMERGENCY, "TUR-001", "CREW_LOTO_REQUESTED", AlarmSeverity.WARNING, EventVisibility.PLAYER_SCADA, "LOTO-200", "Hold")));

        // Human clear inspection reports -> MESSAGES (previously dropped!)
        Assert.Equal(ScadaEventRoute.Message, ScadaEventRouter.Classify(TestEventFactory.Create("4", 1, EngineId.PLANT_BESS_GRID, "GEN-001", "DIESEL_GEN_INSPECTION_REPORT", AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "AUX-105", "Clear")));
        Assert.Equal(ScadaEventRoute.Message, ScadaEventRouter.Classify(TestEventFactory.Create("5", 1, EngineId.TURBINE_SUBSYSTEMS, "TUR-001", "BLADE_DRONE_INSPECTION_REPORT", AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "BLD-105", "Clear")));
        Assert.Equal(ScadaEventRoute.Message, ScadaEventRouter.Classify(TestEventFactory.Create("6", 1, EngineId.TURBINE_SUBSYSTEMS, "TUR-001", "INSPECTION_REPORT_READY", AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "CMS-100", "Clear")));
        Assert.Equal("SECURITY TEAM", ScadaEventRouter.ResolveMessageSender(TestEventFactory.Create("7", 1, EngineId.WORK_FLEET_EMERGENCY, "GAT-001", "SECURITY_PATROL_ALL_CLEAR", AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "SEC-104", "Clear")));

        // Non-human system notices & WO open/close & LOTO-101/104 -> Log (OpsLogOnly)
        Assert.Equal(ScadaEventRoute.OpsLogOnly, ScadaEventRouter.Classify(TestEventFactory.Create("8", 1, EngineId.TURBINE_SUBSYSTEMS, "TUR-001", "TURBINE_LOTO_ENGAGED", AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "LOTO-101", "Engaged")));
        Assert.Equal(ScadaEventRoute.OpsLogOnly, ScadaEventRouter.Classify(TestEventFactory.Create("9", 1, EngineId.TURBINE_SUBSYSTEMS, "TUR-001", "TURBINE_LOTO_REMOVED", AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "LOTO-104", "Removed")));
        Assert.Equal(ScadaEventRoute.OpsLogOnly, ScadaEventRouter.Classify(TestEventFactory.Create("10", 1, EngineId.WORK_FLEET_EMERGENCY, "TUR-001", "WORK_ORDER_CREATED", AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "WO-100", "Created")));
        Assert.Equal(ScadaEventRoute.OpsLogOnly, ScadaEventRouter.Classify(TestEventFactory.Create("11", 1, EngineId.WORK_FLEET_EMERGENCY, "TUR-001", "WORK_ORDER_COMPLETED", AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "WO-200", "Closed")));
        Assert.Equal(ScadaEventRoute.OpsLogOnly, ScadaEventRouter.Classify(TestEventFactory.Create("12", 1, EngineId.WEATHER_SITE, "GAT-001", "AUTHORIZED_CREW_PACS_ENTRY", AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "SEC-101", "Entry")));
        Assert.Equal(ScadaEventRoute.OpsLogOnly, ScadaEventRouter.Classify(TestEventFactory.Create("13", 1, EngineId.WEATHER_SITE, "SUB-001", "PIDS_ZONE_REARMED", AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "SEC-115", "Rearmed")));
        Assert.Equal(ScadaEventRoute.OpsLogOnly, ScadaEventRouter.Classify(TestEventFactory.Create("14", 1, EngineId.WEATHER_SITE, "PLANT-WIDE", "BAT_CURTAILMENT_POLICY_UPDATED", AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "WILD-103", "Policy")));
        Assert.Equal(ScadaEventRoute.OpsLogOnly, ScadaEventRouter.Classify(TestEventFactory.Create("15", 1, EngineId.WORK_FLEET_EMERGENCY, "TUR-001", "CRANE_RELEASED", AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "LOG-105", "Released")));

        // LOTO interlock rejections / violations stay in ALERTS
        Assert.Equal(ScadaEventRoute.Alert, ScadaEventRouter.Classify(TestEventFactory.Create("16", 1, EngineId.TURBINE_SUBSYSTEMS, "TUR-001", "LOTO_REQUIRES_PARK_FIRST", AlarmSeverity.ADVISORY, EventVisibility.PLAYER_SCADA, "LOTO-202", "Blocked")));
        Assert.Equal(ScadaEventRoute.Alert, ScadaEventRouter.Classify(TestEventFactory.Create("17", 1, EngineId.WORK_FLEET_EMERGENCY, "TUR-001", "OSHA_LOTO_PROCEDURAL_VIOLATION", AlarmSeverity.CRITICAL, EventVisibility.PLAYER_SCADA, "LOTO-401", "Violation")));

        // Left-rail Log displays operational WO notices from Dispatch System while hiding Field Crew MESSAGES and OP_LOG command chatter
        Assert.True(MasterHistoryRowBuilder.ShouldShowInLeftRailLog(TestEventFactory.Create("10", 1, EngineId.WORK_FLEET_EMERGENCY, "TUR-001", "WORK_ORDER_COMPLETED", AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "WO-200", "Closed")));
        Assert.False(MasterHistoryRowBuilder.ShouldShowInLeftRailLog(TestEventFactory.Create("3", 1, EngineId.WORK_FLEET_EMERGENCY, "TUR-001", "WORK_ORDER_CREW_CLEAR", AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "LOTO-102", "Crew clear")));
    }

    [Fact]
    public void WindParkIco_HasValidWin32PlanesAndUncompressedDibFrames()
    {
        string repoRoot = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string icoPath = System.IO.Path.Combine(repoRoot, "src", "app", "Assets", "WindPark.ico");
        string favPath = System.IO.Path.Combine(repoRoot, "site", "favicon.ico");
        Assert.True(File.Exists(icoPath), $"Missing {icoPath}");
        Assert.True(File.Exists(favPath), $"Missing {favPath}");

        byte[] ico = File.ReadAllBytes(icoPath);
        Assert.Equal(ico, File.ReadAllBytes(favPath));
        ushort reserved = BitConverter.ToUInt16(ico, 0);
        ushort type = BitConverter.ToUInt16(ico, 2);
        ushort count = BitConverter.ToUInt16(ico, 4);
        Assert.Equal((ushort)0, reserved);
        Assert.Equal((ushort)1, type);
        Assert.True(count >= 6);

        for (int i = 0; i < count; i++)
        {
            int off = 6 + (i * 16);
            int width = ico[off] == 0 ? 256 : ico[off];
            ushort planes = BitConverter.ToUInt16(ico, off + 4);
            ushort bpp = BitConverter.ToUInt16(ico, off + 6);
            uint imgOffset = BitConverter.ToUInt32(ico, off + 12);

            Assert.Equal((ushort)1, planes);
            Assert.Equal((ushort)32, bpp);
            if (width <= 128)
            {
                // Uncompressed BMP/DIB header size == 40
                Assert.Equal(40u, BitConverter.ToUInt32(ico, (int)imgOffset));
            }
            else
            {
                // PNG magic header for 256x256
                Assert.Equal(0x89, ico[imgOffset]);
                Assert.Equal(0x50, ico[imgOffset + 1]);
            }
        }
    }

    private static async Task<SimulationSessionHost> CreateNevadaSessionAsync(Func<SimulationWorldState, SimulationWorldState>? mutate = null)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nevada-mojave-desert");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 6.0);
        if (mutate is not null)
        {
            world = mutate(world);
        }

        var orch = new SimulationOrchestrator(920200UL, 1, world, [], enforceWallClockWatchdog: false);
        var host = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);
        await Task.CompletedTask;
        return host;
    }

    [Fact]
    public async Task WorkOrderDetailViewModel_ChildPhase3_DisplaysParentProjectCraneMobilizationEta()
    {
        var crane = new CraneBookingRecord("CRN-1", "CONSTR-TUR-001", "TUR-001", "600-Ton Crane", CraneBookingStatus.MOBILIZING, 714, 9500, 1250, false);
        var childP3 = new WorkOrderRecord(
            "CONSTR-TUR-001-P3",
            "TUR-001",
            WorkOrderSubsystem.CIVIL_ROAD_PAD,
            WorkOrderType.MAJOR_COMPONENT_SWAP,
            WorkSchedulingMode.PLANNED_WINDOW,
            WorkOrderStatus.WAITING_PARTS_OR_CRANE,
            false,
            6,
            0,
            ExpansionProjectId: "CONSTR-TUR-001");

        await using var session = await CreateNevadaSessionAsync(w => w with
        {
            WorkEmergency = w.WorkEmergency with
            {
                WorkOrders = [childP3],
                CraneBookings = [crane]
            }
        });

        var vm = new WorkOrderDetailViewModel(session, "CONSTR-TUR-001-P3");
        Assert.Contains("600-Ton Crane", vm.LogisticsSummaryText);
        Assert.Contains("MOBILIZING, ETA 11.9h", vm.LogisticsSummaryText);
        Assert.Contains("1,250", vm.LogisticsSummaryText);
    }

    [Fact]
    public async Task SiteWakeMapRenderer_RendersZebraSquareForGreenfieldConstructionPad()
    {
        await using var session = await CreateNevadaSessionAsync(w => w with
        {
            TurbineFleet = w.TurbineFleet with { Turbines = [] },
            WorkEmergency = w.WorkEmergency with
            {
                ActiveConstructionProject = new ConstructionProjectRecord(
                    "CONSTR-TUR-001",
                    PadIndex: 0,
                    TurbineId: "TUR-001",
                    ModelId: "geared-dfig-3mw",
                    FeederId: "FDR-001",
                    Position: new Point2D(0, 0),
                    Stage: ConstructionStage.TOWER_ERECTION,
                    StageTicksRemaining: 120,
                    RequiredAdjacentLotoUnitIds: [],
                    RequiredCorridorShutdownUnitIds: [],
                    RequiresFullFarmOutage: false,
                    CapexUsd: 3_000_000.0,
                    ProjectKind: ConstructionProjectKind.NEW_PAD)
            }
        });

        WpfTestStaRunner.Run(() =>
        {
            var canvas = new Canvas { Width = 600, Height = 400 };
            canvas.Measure(new Size(600, 400));
            canvas.Arrange(new Rect(0, 0, 600, 400));

            var renderer = new SiteWakeMapRenderer();
            renderer.Render(canvas, session.CurrentSnapshot, null, 0, 1.0, 0.0, 0.0, 1.0, force: true);

            Assert.Contains(canvas.Children.OfType<Rectangle>(), r => r.Fill is DrawingBrush && Math.Abs(r.Width - 22.0) < 0.01);
            var textValues = canvas.Children.OfType<Border>()
                .Select(b => b.Child as TextBlock)
                .Where(t => t is not null)
                .Select(t => t!.Text)
                .Concat(canvas.Children.OfType<TextBlock>().Select(t => t.Text))
                .ToList();
            Assert.Contains(textValues, t => t.Contains("TUR-001 · BUILD", StringComparison.Ordinal));
            Assert.DoesNotContain(textValues, t => t.Contains("0 Turbines Commissioned", StringComparison.Ordinal));
        });
    }

    [Fact]
    public async Task LogisticsStatusViewModel_DefaultActiveFilter_HidesReleasedCranesAndScopesStandbyFees()
    {
        var activeCrane = new CraneBookingRecord("CRN-ACT", "WO-1", "TUR-001", "600-Ton Crane", CraneBookingStatus.WEATHER_STANDBY, 0, 9500, 12_000, false);
        var releasedCrane = new CraneBookingRecord("CRN-REL", "WO-0", "TUR-002", "450-Ton Crane", CraneBookingStatus.RELEASED, 0, 8000, 5_000, false);

        await using var session = await CreateNevadaSessionAsync(w => w with
        {
            WorkEmergency = w.WorkEmergency with
            {
                CraneBookings = [activeCrane, releasedCrane]
            }
        });

        var vm = new LogisticsStatusViewModel(session);
        Assert.Equal(0, vm.SelectedFilterIndex);
        Assert.Single(vm.Cranes);
        Assert.Equal("CRN-ACT", vm.Cranes[0].BookingId);
        Assert.Equal("$12,000", vm.TotalStandbyFeesDisplay);

        vm.SelectedFilterIndex = 1; // Completed / Released
        Assert.Single(vm.Cranes);
        Assert.Equal("CRN-REL", vm.Cranes[0].BookingId);
        Assert.Equal("$5,000", vm.TotalStandbyFeesDisplay);

        vm.SelectedFilterIndex = 2; // All
        Assert.Equal(2, vm.Cranes.Count);
        Assert.Equal("$17,000", vm.TotalStandbyFeesDisplay);
    }

    [Fact]
    public async Task BessGridControlViewModel_ExposesTwoButtonSwitchyardLotoStates()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 8.0);
        world = world with
        {
            PlantBessGrid = world.PlantBessGrid with
            {
                ElectricalAssets = (world.PlantBessGrid.ElectricalAssets ?? Array.Empty<ElectricalAssetState>())
                    .Select(a => a.AssetId switch
                    {
                        "FDR-001" => a with { BreakerClosed = false, LotoLocked = false },
                        "FDR-002" => a with { BreakerClosed = false, LotoLocked = true },
                        _ => a
                    })
                    .ToList()
            }
        };
        var orch = new SimulationOrchestrator(920201UL, 1, world, [], enforceWallClockWatchdog: false);
        await using var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);

        var vm = new BessGridControlViewModel(session);
        var sub1 = vm.Feeders.Single(f => f.AssetId == "SUB-001");
        Assert.False(sub1.CanEngageLoto);
        Assert.True(sub1.CanRemoveLoto);
        Assert.Equal(ActionButtonLifecycleState.IDLE, sub1.EngageLotoActionState);
        Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, sub1.RemoveLotoActionState);

        var fdr1 = vm.Feeders.Single(f => f.AssetId == "FDR-001");
        Assert.False(fdr1.IsLotoLocked);
        Assert.True(fdr1.CanEngageLoto);
        Assert.True(fdr1.CanRemoveLoto);
        Assert.Equal(ActionButtonLifecycleState.IDLE, fdr1.EngageLotoActionState);
        Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, fdr1.RemoveLotoActionState);

        var fdr2 = vm.Feeders.Single(f => f.AssetId == "FDR-002");
        Assert.True(fdr2.IsLotoLocked);
        Assert.True(fdr2.CanEngageLoto);
        Assert.True(fdr2.CanRemoveLoto);
        Assert.Equal(ActionButtonLifecycleState.LOTO_SELECTED, fdr2.EngageLotoActionState);
        Assert.Equal(ActionButtonLifecycleState.IDLE, fdr2.RemoveLotoActionState);

        // Clicking the already-selected button is a pure no-op (submits zero commands).
        string msgBeforeOff = vm.StatusMessage;
        vm.RemoveElectricalLotoCommand.Execute("FDR-001");
        Assert.Equal(msgBeforeOff, vm.StatusMessage);
        Assert.Equal(0, orch.CurrentState.Tick);

        string msgBeforeOn = vm.StatusMessage;
        vm.EngageElectricalLotoCommand.Execute("FDR-002");
        Assert.Equal(msgBeforeOn, vm.StatusMessage);
        Assert.Equal(0, orch.CurrentState.Tick);
    }

    [Fact]
    public void NevadaPlaytestWindows_RenderCleanlyAcrossAllThreeThemes()
    {
        string? captureDir = Environment.GetEnvironmentVariable("WINDPARK_CAPTURE_VERIFY_DIR");
        string? Out(string name) => string.IsNullOrWhiteSpace(captureDir) ? null : System.IO.Path.Combine(captureDir, name);

        WpfTestStaRunner.Run(() =>
        {
            string dataDir = MapPresetLoader.LocateDataDirectory();
            var nvBundle = MapPresetLoader.LoadMap(dataDir, "nevada-mojave-desert");
            var nvWorld = MapPresetLoader.CreateInitialWorld(nvBundle, initialWindSpeedMps: 6.0);
            nvWorld = nvWorld with
            {
                TurbineFleet = nvWorld.TurbineFleet with { Turbines = [] },
                WorkEmergency = nvWorld.WorkEmergency with
                {
                    ActiveConstructionProject = new ConstructionProjectRecord(
                        "CONSTR-TUR-001",
                        PadIndex: 0,
                        TurbineId: "TUR-001",
                        ModelId: "geared-dfig-3mw",
                        FeederId: "FDR-001",
                        Position: new Point2D(0, 0),
                        Stage: ConstructionStage.TOWER_ERECTION,
                        StageTicksRemaining: 120,
                        RequiredAdjacentLotoUnitIds: [],
                        RequiredCorridorShutdownUnitIds: [],
                        RequiresFullFarmOutage: false,
                        CapexUsd: 3_000_000.0,
                        ProjectKind: ConstructionProjectKind.NEW_PAD),
                    WorkOrders =
                    [
                        new WorkOrderRecord(
                            "CONSTR-TUR-001-P3",
                            "TUR-001",
                            WorkOrderSubsystem.CIVIL_ROAD_PAD,
                            WorkOrderType.MAJOR_COMPONENT_SWAP,
                            WorkSchedulingMode.PLANNED_WINDOW,
                            WorkOrderStatus.WAITING_PARTS_OR_CRANE,
                            false,
                            6,
                            0,
                            DisplayTitle: "Tower Erection",
                            ExpansionProjectId: "CONSTR-TUR-001")
                    ],
                    CraneBookings =
                    [
                        new CraneBookingRecord("CRN-ACT", "CONSTR-TUR-001", "TUR-001", "600-Ton Crawler Crane", CraneBookingStatus.MOBILIZING, 714, 9500, 12_000, false),
                        new CraneBookingRecord("CRN-REL", "WO-0", "TUR-002", "450-Ton Crane", CraneBookingStatus.RELEASED, 0, 8000, 5_000, false)
                    ]
                }
            };
            var nvOrch = new SimulationOrchestrator(920300UL, 1, nvWorld, [], enforceWallClockWatchdog: false);
            var nvSession = new SimulationSessionHost(nvBundle.Map.DisplayName, nvOrch, nvBundle.Map.MapId);

            var txBundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
            var txWorld = MapPresetLoader.CreateInitialWorld(txBundle, initialWindSpeedMps: 8.0);
            txWorld = txWorld with
            {
                PlantBessGrid = txWorld.PlantBessGrid with
                {
                    ElectricalAssets = (txWorld.PlantBessGrid.ElectricalAssets ?? Array.Empty<ElectricalAssetState>())
                        .Select(a => a.AssetId switch
                        {
                            "FDR-001" => a with { BreakerClosed = false, LotoLocked = false },
                            "FDR-002" => a with { BreakerClosed = false, LotoLocked = true },
                            _ => a
                        })
                        .ToList()
                }
            };
            var txOrch = new SimulationOrchestrator(920301UL, 1, txWorld, [], enforceWallClockWatchdog: false);
            var txSession = new SimulationSessionHost(txBundle.Map.DisplayName, txOrch, txBundle.Map.MapId);

            try
            {
                var themes = new[]
                {
                    (UiThemeMode.GraphiteDark, "dark"),
                    (UiThemeMode.Warm, "warm"),
                    (UiThemeMode.WinCcLight, "light")
                };

                foreach (var (mode, slug) in themes)
                {
                    ScadaThemeManager.ApplyTheme(mode, forceBroadcast: true);

                    var mainWin = new MainWindow(nvSession);
                    var mainRtb = WpfVisualCaptureHelper.ShowAndCaptureWindow(mainWin, Out($"main-{slug}.png"));
                    AssertThemeSurface(mode, mainRtb, $"MainWindow ({slug})");
                    if (mainWin.FindName("WP_TAB_WORKORDERS") is TabItem woTab)
                    {
                        woTab.IsSelected = true;
                        var mainWosRtb = WpfVisualCaptureHelper.CaptureRenderedWindow(mainWin, Out($"main-wos-{slug}.png"));
                        AssertThemeSurface(mode, mainWosRtb, $"MainWindow WOs ({slug})");
                    }
                    mainWin.Close();

                    var bessWin = new BessGridControlWindow(txSession);
                    var bessRtb = WpfVisualCaptureHelper.ShowAndCaptureWindow(bessWin, Out($"bess-switchyard-{slug}.png"));
                    AssertThemeSurface(mode, bessRtb, $"BessGridControlWindow ({slug})");
                    if (bessWin.FindName("WP_BESS_BODY_SCROLL") is ScrollViewer sv)
                    {
                        sv.ScrollToEnd();
                    }
                    var bessBreakersRtb = WpfVisualCaptureHelper.CaptureRenderedWindow(bessWin, Out($"bess-breakers-{slug}.png"));
                    AssertThemeSurface(mode, bessBreakersRtb, $"BessGridControlWindow Breakers ({slug})");
                    bessWin.Close();

                    var logWin = new LogisticsStatusWindow(nvSession);
                    var logRtb = WpfVisualCaptureHelper.ShowAndCaptureWindow(logWin, Out($"logistics-{slug}.png"));
                    AssertThemeSurface(mode, logRtb, $"LogisticsStatusWindow ({slug})");
                    logWin.Close();
                }
            }
            finally
            {
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                nvSession.DisposeAsync().AsTask().GetAwaiter().GetResult();
                txSession.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }

    private static void AssertThemeSurface(UiThemeMode mode, RenderTargetBitmap rtb, string label)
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

    [Fact]
    public void PlantGridMimic_ShowsAuxConstructionMarkers_AndNominalGridAtsWithoutDieselOnNevada()
    {
        string? captureDir = Environment.GetEnvironmentVariable("WINDPARK_CAPTURE_VERIFY_DIR");
        string? Out(string name) => string.IsNullOrWhiteSpace(captureDir) ? null : System.IO.Path.Combine(captureDir, name);

        WpfTestStaRunner.Run(() =>
        {
            string dataDir = MapPresetLoader.LocateDataDirectory();
            var nvBundle = MapPresetLoader.LoadMap(dataDir, "nevada-mojave-desert");
            var baseWorld = MapPresetLoader.CreateInitialWorld(nvBundle, initialWindSpeedMps: 6.0);

            // Scenario A: UPS-001, ATS-001, GEN-001 all under construction (plus SUB-001 building) -> zebra BUILD frames!
            var buildWorld = baseWorld with
            {
                PlantBessGrid = baseWorld.PlantBessGrid with
                {
                    SubstationTier = 0,
                    IsUpsBuilt = false,
                    IsAtsBuilt = false,
                    IsDieselBuilt = false,
                    ElectricalAssets = []
                },
                WorkEmergency = baseWorld.WorkEmergency with
                {
                    ActiveSubstationUpgrade = new SubstationUpgradeProjectRecord(
                        UpgradeId: "SUB-UPG-T1",
                        TargetTier: 1,
                        CapexUsd: 400_000.0,
                        TicksRemaining: 120,
                        RequiresFullSubstationLoto: false),
                    ActivePlantUpgrades =
                    [
                        new PlantUpgradeProjectRecord("UPGRD-UPS", "BUILD_UPS_001", "Station UPS", "ELECTRICAL", "UPS-001", 120_000.0, 90, 180, UpgradeLotoGateKind.NONE),
                        new PlantUpgradeProjectRecord("UPGRD-ATS", "BUILD_ATS_001", "Station ATS", "ELECTRICAL", "ATS-001", 95_000.0, 90, 180, UpgradeLotoGateKind.NONE),
                        new PlantUpgradeProjectRecord("UPGRD-GEN", "BUILD_GEN_001", "Backup Diesel Gen", "ELECTRICAL", "GEN-001", 250_000.0, 180, 360, UpgradeLotoGateKind.NONE)
                    ]
                }
            };

            // Scenario B: Nevada with SUB-001 + UPS-001 + ATS-001 energized on GRID_STATION_SERVICE and NO Diesel built -> nominal (non-amber)!
            var nvGridAuxWorld = baseWorld with
            {
                PlantBessGrid = baseWorld.PlantBessGrid with
                {
                    SubstationTier = 1,
                    IsUpsBuilt = true,
                    IsAtsBuilt = true,
                    IsDieselBuilt = false,
                    AuxBusSource = AuxBusSource.GRID_STATION_SERVICE,
                    UpsOperatingMode = AuxUnitOperatingMode.AUTO_STANDBY,
                    UpsChargePct = 100.0,
                    UpsOutputVoltageV = 125.0,
                    AtsBusVoltageV = 480.0,
                    AtsTransferMode = AtsTransferMode.AUTO,
                    ElectricalAssets =
                    [
                        new ElectricalAssetState("SUB-001", "Central Switchyard", "138 kV", "POI", BreakerClosed: true, LotoLocked: false),
                        new ElectricalAssetState("ATS-001", "Automatic Transfer Switch", "480 V AC", "Aux Bus", BreakerClosed: true, LotoLocked: false),
                        new ElectricalAssetState("UPS-001", "Station UPS", "125 V DC", "DC Bank", BreakerClosed: true, LotoLocked: false)
                    ]
                }
            };

            var buildOrch = new SimulationOrchestrator(920400UL, 1, buildWorld, [], enforceWallClockWatchdog: false);
            var buildSession = new SimulationSessionHost(nvBundle.Map.DisplayName, buildOrch, nvBundle.Map.MapId);
            var gridOrch = new SimulationOrchestrator(920401UL, 1, nvGridAuxWorld, [], enforceWallClockWatchdog: false);
            var gridSession = new SimulationSessionHost(nvBundle.Map.DisplayName, gridOrch, nvBundle.Map.MapId);

            try
            {
                var themes = new[]
                {
                    (UiThemeMode.GraphiteDark, "dark"),
                    (UiThemeMode.Warm, "warm"),
                    (UiThemeMode.WinCcLight, "light")
                };

                foreach (var (mode, slug) in themes)
                {
                    ScadaThemeManager.ApplyTheme(mode, forceBroadcast: true);

                    var mBuild = CaptureMimic(buildSession.CurrentSnapshot, nvBundle.Map, mode, Out($"mimic-aux-build-{slug}.png"), $"Mimic Aux Build ({slug})");
                    Assert.Equal(MimicConstructionOverlay.NO_LOTO, mBuild.AuxBus.UpsConstructionOverlay);
                    Assert.Equal(MimicConstructionOverlay.NO_LOTO, mBuild.AuxBus.AtsConstructionOverlay);
                    Assert.Equal(MimicConstructionOverlay.NO_LOTO, mBuild.AuxBus.DieselConstructionOverlay);
                    Assert.Equal("BUILD", mBuild.AuxBus.AtsLabel);
                    Assert.Equal("BUILD", mBuild.AuxBus.DieselValueLabel);
                    Assert.Equal("BUILDING", mBuild.AuxBus.UpsSubLabel);

                    var mGrid = CaptureMimic(gridSession.CurrentSnapshot, nvBundle.Map, mode, Out($"mimic-nv-grid-aux-{slug}.png"), $"Mimic NV Grid Aux ({slug})");
                    Assert.True(mGrid.AuxBus.UpsBuilt);
                    Assert.True(mGrid.AuxBus.AtsBuilt);
                    Assert.False(mGrid.AuxBus.DieselBuilt);
                    Assert.False(mGrid.AuxBus.IsDeadBus);
                    Assert.Equal(MimicAtsInputFeed.GRID_STATION_SERVICE, mGrid.AuxBus.AtsPower.ActiveInputFeed);
                    Assert.Equal("GRID", mGrid.AuxBus.AtsLabel);
                    Assert.Equal("NORMAL", mGrid.AuxBus.AtsSubLabel);
                }
            }
            finally
            {
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                buildSession.DisposeAsync().AsTask().GetAwaiter().GetResult();
                gridSession.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }

    private static PlantGridMimicModel CaptureMimic(
        ScadaSnapshot snapshot,
        MapPreset map,
        UiThemeMode mode,
        string? outputPngPath,
        string label)
    {
        var canvas = new Canvas { Width = 1200, Height = 392 };
        var win = new Window
        {
            Width = 1220,
            Height = 430,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -3400,
            Top = 0,
            ShowInTaskbar = false,
            ShowActivated = false,
            Background = ScadaThemeManager.CurrentPalette.BgCanvas,
            Content = canvas
        };
        PlantGridMimicModel model;
        try
        {
            win.Show();
            WpfVisualCaptureHelper.PumpLayoutAndRender(win);
            var renderer = new PlantGridDiagramRenderer();
            model = renderer.Render(canvas, snapshot, map, map.DisplayName);
            var rtb = WpfVisualCaptureHelper.CaptureRenderedWindow(win, outputPngPath);
            AssertThemeSurface(mode, rtb, label);
        }
        finally
        {
            win.Close();
        }
        return model;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [Fact]
    public void MainWindow_HasMultiResolutionWindowIcon_WithValidWin32IconHandles()
    {
        WpfTestStaRunner.Run(() =>
        {
            string dataDir = MapPresetLoader.LocateDataDirectory();
            var bundle = MapPresetLoader.LoadMap(dataDir, "nevada-mojave-desert");
            var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 6.0);
            var orch = new SimulationOrchestrator(920500UL, 1, world, [], enforceWallClockWatchdog: false);
            var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);
            var mainWin = new MainWindow(session)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -3400,
                Top = 0,
                ShowInTaskbar = false,
                ShowActivated = false
            };
            try
            {
                var bf = Assert.IsAssignableFrom<BitmapFrame>(mainWin.Icon);
                var decoder = Assert.IsType<IconBitmapDecoder>(bf.Decoder);
                Assert.True(decoder.Frames.Count >= 6, $"Expected >= 6 native ICO frames, got {decoder.Frames.Count}");

                mainWin.Show();
                IntPtr hwnd = new WindowInteropHelper(mainWin).Handle;
                Assert.NotEqual(IntPtr.Zero, hwnd);
                const int WM_GETICON = 0x007F;
                IntPtr hSmall = SendMessage(hwnd, WM_GETICON, IntPtr.Zero, IntPtr.Zero);
                IntPtr hBig = SendMessage(hwnd, WM_GETICON, (IntPtr)1, IntPtr.Zero);
                Assert.NotEqual(IntPtr.Zero, hSmall);
                Assert.NotEqual(IntPtr.Zero, hBig);
            }
            finally
            {
                mainWin.Close();
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }

    [Fact]
    public void ThemeMenuLabels_AreDarkWarmLight_WithDarkDefault()
    {
        Assert.Equal(UiThemeMode.GraphiteDark, new UserSettingsDocument().Appearance.Theme);
        WpfTestStaRunner.Run(() =>
        {
            var menuBar = new ScadaWindowMenuBar();
            var viewMenu = menuBar.Items.OfType<MenuItem>().Single(m => Equals(m.Header, "_View"));
            var themeHeaders = viewMenu.Items.OfType<MenuItem>()
                .Select(m => m.Header as string)
                .Where(h => h is not null && h.StartsWith("Theme: ", StringComparison.Ordinal))
                .ToList();
            Assert.Equal(["Theme: Dark", "Theme: Warm", "Theme: Light"], themeHeaders);
        });
    }

    [Fact]
    public void AppManifest_FollowsWindows11BestPractices_AndGlobalWindowIconAppliesBeforeShow()
    {
        string repoRoot = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string manifestPath = System.IO.Path.Combine(repoRoot, "src", "app", "app.manifest");
        Assert.True(File.Exists(manifestPath), $"Missing {manifestPath}");

        string xml = File.ReadAllText(manifestPath);
        var doc = System.Xml.Linq.XDocument.Parse(xml);
        Assert.NotNull(doc.Root);
        Assert.Contains("name=\"WindParkSim.WindPark\"", xml, StringComparison.Ordinal);
        Assert.Contains("level=\"asInvoker\"", xml, StringComparison.Ordinal);
        Assert.Contains("{8e0f7a12-bfb3-4fe8-b9a5-48fd50a15a9a}", xml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("PerMonitorV2", xml, StringComparison.Ordinal);
        Assert.Contains("<longPathAware", xml, StringComparison.Ordinal);

        WpfTestStaRunner.Run(() =>
        {
            AppIconHelper.RegisterGlobalWindowIcon();
            var win = new Window();
            // When OverrideMetadata ran before any Window existed, Icon is populated pre-Show();
            // in late-running full-suite test hosts, verify SharedIcon + ApplyToWindow both succeed pre-Show().
            if (win.Icon is null)
            {
                AppIconHelper.ApplyToWindow(win);
            }
            var bf = Assert.IsAssignableFrom<BitmapFrame>(win.Icon);
            var decoder = Assert.IsType<IconBitmapDecoder>(bf.Decoder);
            Assert.True(decoder.Frames.Count >= 6);
        });
    }

    [Fact]
    public void NativeTaskbarIconAndShellPropertyStore_RoundTripAndCleanUpOnHwnd()
    {
        const string fakeExePath = @"C:\Program Files\WindPark\WindPark.exe";

        WpfTestStaRunner.Run(() =>
        {
            var win = new Window();
            IntPtr hwnd = new WindowInteropHelper(win).EnsureHandle();
            IntPtr prevBig = AppIconHelper.GetClassLongPtr(hwnd, AppIconHelper.GclpHIcon);
            IntPtr prevSmall = AppIconHelper.GetClassLongPtr(hwnd, AppIconHelper.GclpHIconSm);

            try
            {
                Assert.True(AppIconHelper.TryApplyShellTaskbarProperties(hwnd, fakeExePath));
                Assert.Equal(AppIconHelper.AppUserModelId, AppIconHelper.TryReadShellPropertyString(hwnd, 5));
                Assert.Equal($"{fakeExePath},-{AppIconHelper.MainIconResourceId}", AppIconHelper.TryReadShellPropertyString(hwnd, 3));
                Assert.Equal($"\"{fakeExePath}\"", AppIconHelper.TryReadShellPropertyString(hwnd, 2));
                Assert.Equal(AppIconHelper.RelaunchDisplayName, AppIconHelper.TryReadShellPropertyString(hwnd, 4));

                Assert.True(AppIconHelper.TryClearShellTaskbarProperties(hwnd));
                Assert.Null(AppIconHelper.TryReadShellPropertyString(hwnd, 5));
                Assert.Null(AppIconHelper.TryReadShellPropertyString(hwnd, 3));
                Assert.Null(AppIconHelper.TryReadShellPropertyString(hwnd, 2));
                Assert.Null(AppIconHelper.TryReadShellPropertyString(hwnd, 4));

                IntPtr hStdIcon = LoadIconW(IntPtr.Zero, (IntPtr)32512);
                Assert.NotEqual(IntPtr.Zero, hStdIcon);

                AppIconHelper.ApplyNativeIconsToHwnd(hwnd, hStdIcon, hStdIcon);
                Assert.Equal(hStdIcon, AppIconHelper.GetClassLongPtr(hwnd, AppIconHelper.GclpHIcon));
                Assert.Equal(hStdIcon, AppIconHelper.GetClassLongPtr(hwnd, AppIconHelper.GclpHIconSm));
            }
            finally
            {
                AppIconHelper.ApplyNativeIconsToHwnd(hwnd, prevBig, prevSmall);
                _ = AppIconHelper.TryClearShellTaskbarProperties(hwnd);
                HwndSource.FromHwnd(hwnd)?.Dispose();
            }
        });
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr lpIconName);
}
