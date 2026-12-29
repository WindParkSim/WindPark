using System.IO;
using System.Windows;
using System.Windows.Media;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI.Helpers;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

/// <summary>
/// BL-096 UI tests verifying unified WorkTicketView synchronization between DispatchOrderWindow &amp; WorkOrderDetailWindow,
/// Jira-style PLANT/LOC/UNIT/CTRLS/SENSR scopes, selectable Tier-3 controller in SENSR mode,
/// Scheduled/Normal/Immediate priority terminology, consistent Sky Blue Estimated Cost,
/// zero stamina-drain coaching copy, multi-ticket paging, and Parent/Child link candidate filtering.
/// </summary>
[Collection("WpfUi")]
public sealed class WorkTicketSyncAndPriorityTests
{
    private static SimulationSessionHost CreateSession(string mapId = "nebraska-great-plains", ulong seed = 960501UL)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var orch = new SimulationOrchestrator(seed, 1, world, [], enforceWallClockWatchdog: false);
        return new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);
    }

    private static string LocateUiSourceDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "src", "ui");
            if (Directory.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate src/ui directory.");
    }

    [Fact]
    public void UnifiedWorkTicketView_BothDispatchAndDetailWindowsEmbedSameControl_AndPriorityLabelsAreClean()
    {
        string uiDir = LocateUiSourceDir();
        string dispatchXaml = File.ReadAllText(Path.Combine(uiDir, "DispatchOrderWindow.xaml"));
        string detailXaml = File.ReadAllText(Path.Combine(uiDir, "WorkOrderDetailWindow.xaml"));
        string ticketXaml = File.ReadAllText(Path.Combine(uiDir, "Controls", "WorkTicketView.xaml"));

        Assert.Contains("<controls:WorkTicketView", dispatchXaml, StringComparison.Ordinal);
        Assert.Contains("<controls:WorkTicketView", detailXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("ScadaStatusBar", dispatchXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("ScadaStatusBar", detailXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Text=\"EDITABLE\"", ticketXaml, StringComparison.Ordinal);
        Assert.Contains("WORK ORDER TEMPLATE", ticketXaml, StringComparison.Ordinal);
        Assert.Contains("WP_DISP_TEMPLATE_COMBO", ticketXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Template...", ticketXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("WP_TICKET_TEMPLATE_DONE_BTN", ticketXaml, StringComparison.Ordinal);
        Assert.Contains("Link Ticket...", ticketXaml, StringComparison.Ordinal);
        Assert.Contains("Scheduled", ticketXaml, StringComparison.Ordinal);
        Assert.Contains("Normal", ticketXaml, StringComparison.Ordinal);
        Assert.Contains("Immediate", ticketXaml, StringComparison.Ordinal);

        Assert.Equal("Scheduled", DispatchPriorityFormatter.FormatLabel(DispatchPriority.SCHEDULE));
        Assert.Equal("Normal", DispatchPriorityFormatter.FormatLabel(DispatchPriority.NORMAL));
        Assert.Equal("Immediate", DispatchPriorityFormatter.FormatLabel(DispatchPriority.EMERGENCY));

        var costBrush = Assert.IsType<SolidColorBrush>(DispatchPriorityFormatter.EstimatedCostBrush);
        Assert.Equal(WindPark.UI.Theme.ScadaThemeManager.CurrentPalette.AccentInfo.Color, costBrush.Color);
    }

    [Fact]
    public async Task ProjectScopeBreadcrumb_OrdersPlantLocUnitCtrlsSensr_ExposesSelectableControllerInSensr_And911Agencies()
    {
        await using var session = CreateSession();
        var vm = new DispatchOrderViewModel(session);

        // 1. Exact Jira scope order: PLANT -> LOC -> UNIT -> CTRLS -> SENSR
        Assert.Equal(["PLANT", "LOC", "UNIT", "CTRLS", "SENSR"], vm.ProjectScopeChoices.Select(c => c.ProjectKey).ToArray());

        // 2. LOC includes BAY-001, ADM-001, GAT-001 (and excludes turbines)
        vm.SelectedProjectScope = vm.ProjectScopeChoices.Single(c => c.ProjectKey == "LOC");
        Assert.Contains(vm.AvailableLocations, l => l.LocationId == "BAY-001");
        Assert.Contains(vm.AvailableLocations, l => l.LocationId == "ADM-001");
        Assert.Contains(vm.AvailableLocations, l => l.LocationId == "GAT-001");
        Assert.DoesNotContain(vm.AvailableLocations, l => l.LocationId == "TUR-001");

        // 3. 911 / USCG works at BAY-001 with Police / Fire / EMS / SAR agency chips and single-line Auto Assigned
        vm.SelectedLocation = vm.AvailableLocations.Single(l => l.LocationId == "BAY-001");
        Assert.True(vm.CanSelectEmergency);
        vm.SelectResponderGroupCommand.Execute("EMERGENCY_SERVICES");
        Assert.Equal(["All Agencies", "Police", "Fire", "EMS", "SAR"], vm.FilterChips.Select(c => c.Label).ToArray());
        Assert.Equal("Auto Assigned", vm.AssigneeReadOnlyText);
        Assert.Equal(Visibility.Collapsed, vm.AssigneePickerVisibility);
        Assert.Equal(Visibility.Visible, vm.AssigneeReadOnlyVisibility);

        // 4. UNIT includes BES-001, SUB-001, MET-001, TUR-001 with full Inspect/Test/Service/Security coverage
        vm.SelectedProjectScope = vm.ProjectScopeChoices.Single(c => c.ProjectKey == "UNIT");
        Assert.Contains(vm.AvailableLocations, l => l.LocationId == "BES-001");
        Assert.Contains(vm.AvailableLocations, l => l.LocationId == "SUB-001");
        Assert.Contains(vm.AvailableLocations, l => l.LocationId == "MET-001");
        vm.SelectedLocation = vm.AvailableLocations.Single(l => l.LocationId == "BES-001");
        vm.SelectResponderGroupCommand.Execute("PLANT_WORKFORCE");
        var bessChips = vm.FilterChips.Select(c => c.Label).ToList();
        Assert.Contains("Inspect", bessChips);
        Assert.Contains("Test & Calibrate", bessChips);
        Assert.Contains("Service", bessChips);
        Assert.Contains("Security", bessChips);

        // 5. SENSR mode exposes selectable Tier-3 controller that narrows Tier-4 sensors
        vm.SelectedProjectScope = vm.ProjectScopeChoices.Single(c => c.ProjectKey == "SENSR");
        vm.SelectedLocation = vm.AvailableLocations.First(l => l.LocationId == "TUR-001");
        Assert.Equal(Visibility.Visible, vm.BreadcrumbControllerVisibility);
        Assert.Equal(Visibility.Visible, vm.BreadcrumbSensorVisibility);
        Assert.NotEmpty(vm.AvailableControllers);
        Assert.NotNull(vm.SelectedController);
        Assert.NotEmpty(vm.AvailableSensors);
        Assert.All(vm.AvailableSensors, s => Assert.Equal(vm.SelectedController!.ControllerModuleId, s.ControllerModuleId));

        if (vm.AvailableControllers.Count > 1)
        {
            var otherCtrl = vm.AvailableControllers[1];
            vm.SelectedController = otherCtrl;
            Assert.NotEmpty(vm.AvailableSensors);
            Assert.All(vm.AvailableSensors, s => Assert.Equal(otherCtrl.ControllerModuleId, s.ControllerModuleId));
        }
    }

    [Fact]
    public async Task TicketInvariants_SkyBlueCost_AlwaysVisibleDueDate_ZeroStaminaCopy_MultiTicketPager_AndActiveOnlyLinks()
    {
        // Seed 2 existing orders directly into the initial world: one active, one completed (terminal)
        var activeWo = new WorkOrderRecord(
            "WO-ACT-001", "TUR-001", WorkOrderSubsystem.YAW_TOWER_NACELLE, WorkOrderType.PREVENTIVE,
            WorkSchedulingMode.PLANNED_WINDOW, WorkOrderStatus.SCHEDULED, true, 60, 1200,
            DisplayTitle: "Active Gearbox Service");
        var completedWo = new WorkOrderRecord(
            "WO-DONE-001", "TUR-002", WorkOrderSubsystem.YAW_TOWER_NACELLE, WorkOrderType.PREVENTIVE,
            WorkSchedulingMode.PLANNED_WINDOW, WorkOrderStatus.COMPLETED, true, 0, 1200,
            DisplayTitle: "Completed Inspection");

        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        world = world with
        {
            WorkEmergency = world.WorkEmergency with
            {
                WorkOrders = [activeWo, completedWo]
            }
        };
        var orch = new SimulationOrchestrator(960502UL, 1, world, [], enforceWallClockWatchdog: false);
        await using var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);

        var vm = new DispatchOrderViewModel(session, new DispatchPrepopulateRequest(
            LocationId: "TUR-001",
            TemplateId: "pw-gearbox-oil-service",
            Priority: DispatchPriority.SCHEDULE,
            SourceContextBadge: "From Inspection & Test Tracker"));

        // Title format: "[SHORT-CODE] - Detailed Title"
        Assert.StartsWith("[", vm.TicketTitleDisplay);
        Assert.Contains("] - ", vm.TicketTitleDisplay);
        Assert.Equal("From Inspection & Test Tracker", vm.SourceContextBadgeText);

        // Estimated Cost is ALWAYS Sky Blue across Scheduled, Normal, Immediate, and 911
        var skyBlue = DispatchPriorityFormatter.EstimatedCostBrush;
        foreach (var pri in new[] { DispatchPriority.SCHEDULE, DispatchPriority.NORMAL, DispatchPriority.EMERGENCY })
        {
            vm.SelectedPriority = pri;
            Assert.Same(skyBlue, vm.MetricCostBrush);
            Assert.False(string.IsNullOrWhiteSpace(vm.DueDateDisplay));
            Assert.Equal(pri == DispatchPriority.SCHEDULE ? Visibility.Visible : Visibility.Collapsed, vm.DueDateStepperVisibility);
            Assert.DoesNotContain("stamina drain", vm.PreviewCrewAssignmentLine, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Slight fatigue", vm.PreviewCostLine, StringComparison.OrdinalIgnoreCase);
        }

        // Link candidates strictly exclude COMPLETED/CANCELLED/ABORTED_FAILED tickets
        var candidates = vm.BuildLinkCandidates();
        Assert.Contains(candidates, c => c.WorkOrderId == "WO-ACT-001");
        Assert.DoesNotContain(candidates, c => c.WorkOrderId == "WO-DONE-001");

        // Linking WO-ACT-001 as parent prevents linking the same ticket as child
        Assert.True(vm.TryAddTicketLink(isParentLink: true, "WO-ACT-001", out _));
        Assert.False(vm.TryAddTicketLink(isParentLink: false, "WO-ACT-001", out _));
        var cmd = vm.BuildDispatchCommand();
        Assert.NotNull(cmd);
        Assert.Equal("WO-ACT-001", cmd!.Payload["parentWorkOrderId"]);

        // Tier-1 PLANT sweep activates multi-ticket pager (MASTER + CHILD 1..N)
        vm.SelectedProjectScope = vm.ProjectScopeChoices.Single(c => c.ProjectKey == "PLANT");
        vm.SelectedTemplate = vm.AvailableTemplates.First(t => t.TemplateId == "pw-fleet-compliance-sweep");
        Assert.Equal(Visibility.Visible, vm.MultiTicketPagerVisibility);
        Assert.Equal("MASTER", vm.MultiTicketRoleBadge);
        Assert.StartsWith("1 / ", vm.MultiTicketPageCounter);
        Assert.True(vm.CanNavigateNextPage);
        vm.NextPageCommand.Execute(null);
        Assert.Equal("CHILD 1", vm.MultiTicketRoleBadge);
        Assert.StartsWith("2 / ", vm.MultiTicketPageCounter);

        // Live WorkOrderDetailViewModel also implements IWorkTicketContext with Sky Blue cost,
        // clean description (no Live Status clutter; crew updates land in SCADA Alarms), & editable notes on COMPLETED order
        var detailVm = new WorkOrderDetailViewModel(session, "WO-DONE-001");
        Assert.IsAssignableFrom<IWorkTicketContext>(detailVm);
        Assert.Same(skyBlue, detailVm.MetricCostBrush);
        Assert.Equal(Visibility.Collapsed, detailVm.DescriptionLiveStatusVisibility);
        Assert.Equal(string.Empty, detailVm.DescriptionLiveStatusText);
        detailVm.OperatorNotes = "Closed ticket shift note.";
        Assert.True(detailVm.HasPendingChanges);
        var metaCmd = detailVm.BuildUpdateMetadataCommand();
        Assert.NotNull(metaCmd);
        Assert.Equal(CommandType.UPDATE_WORK_ORDER_METADATA, metaCmd!.CommandType);
        Assert.Equal("Closed ticket shift note.", metaCmd.Payload["operatorNotes"]);
    }
}
