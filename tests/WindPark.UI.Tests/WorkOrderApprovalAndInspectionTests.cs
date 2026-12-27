using System.IO;
using System.Windows;
using System.Windows.Controls;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

public sealed class WorkOrderApprovalAndInspectionTests
{
    [Fact]
    public async Task WorkOrderDetailWindow_DisplaysInspectionReport_AndPendingApprovalApproveButton()
    {
        string? captureDir = Environment.GetEnvironmentVariable("WINDPARK_UI_CAPTURE_DIR");
        if (!string.IsNullOrWhiteSpace(captureDir))
        {
            Directory.CreateDirectory(captureDir);
        }
        string? Out(string name) => string.IsNullOrWhiteSpace(captureDir) ? null : Path.Combine(captureDir, name);

        const string report = "BES-001: Post-incident inspection found damage. Severe fire damage on BES-101 (0% cell health, EOL isolated) and enclosure safety systems. 2 hardware-faulted BESS sensor(s): BES-001-HVAC-TMP, BES-001-OFFGAS-H2. Queued 1 follow-up order(s) pending operator approval: ELC-RFRH-BES-101-001.";

        var completedInspection = new WorkOrderRecord(
            WorkOrderId: "INS-EMRG-BES-001-001",
            TargetEntityId: "BES-001",
            TargetSubsystem: WorkOrderSubsystem.BESS_PCS,
            WorkType: WorkOrderType.EMERGENCY_SAFETY_INSPECTION,
            SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
            Status: WorkOrderStatus.COMPLETED,
            RequiresLoto: true,
            RemainingWorkTicks: 0,
            EstimatedCostUsd: 1_500.0,
            ResourceType: DispatchResourceType.PLANT_WORKFORCE,
            Priority: DispatchPriority.NORMAL,
            TemplateId: "pw-emergency-safety-inspection",
            DisplayTitle: "Post-Incident Safety Inspection",
            LotoScope: LotoScope.ELECTRICAL_ASSET,
            LinkedChildWorkOrderIds: ["ELC-RFRH-BES-101-001"],
            InspectionReportSummary: report);

        var pendingOverhaul = new WorkOrderRecord(
            WorkOrderId: "ELC-RFRH-BES-101-001",
            TargetEntityId: "BES-101",
            TargetSubsystem: WorkOrderSubsystem.BESS_PCS,
            WorkType: WorkOrderType.MAJOR_COMPONENT_SWAP,
            SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
            Status: WorkOrderStatus.PENDING_APPROVAL,
            RequiresLoto: true,
            RemainingWorkTicks: 480,
            EstimatedCostUsd: 650_000.0,
            ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
            Priority: DispatchPriority.NORMAL,
            TemplateId: "ec-bess-rack-cell-refresh",
            DisplayTitle: "BESS Rack LFP Cell Refresh & Post-Fire Major Overhaul (50% CapEx)",
            LotoScope: LotoScope.ELECTRICAL_ASSET,
            ParentWorkOrderId: "INS-EMRG-BES-001-001",
            StatusReasonCode: WorkOrderStatusReason.PENDING_OPERATOR_APPROVAL,
            InspectionReportSummary: report,
            OperatorNotes: "Post-fire major overhaul required to replace damaged LFP modules, clear thermal lockout, and restore enclosure sensors.");

        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle);
        var world = baseWorld with
        {
            WorkEmergency = baseWorld.WorkEmergency with
            {
                WorkOrders = [completedInspection, pendingOverhaul]
            }
        };

        var orch = new SimulationOrchestrator(71099UL, 1, world, [], enforceWallClockWatchdog: false);
        await using var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);

        WpfTestStaRunner.Run(() =>
        {
            // 1. Completed Post-Incident Inspection showing report summary (Approve hidden).
            var inspWin = new WorkOrderDetailWindow(session, completedInspection.WorkOrderId);
            try
            {
                var inspVm = Assert.IsType<WorkOrderDetailViewModel>(inspWin.DataContext);
                Assert.False(inspVm.IsPendingApproval);
                Assert.Equal(Visibility.Collapsed, inspVm.ApproveButtonVisibility);
                Assert.Contains("Severe fire damage on BES-101", inspVm.DescriptionDisplay);

                var rtb1 = WpfVisualCaptureHelper.ShowAndCaptureWindow(inspWin, Out("01-completed-inspection-report.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb1, "WorkOrderDetailWindow Completed Inspection");
            }
            finally
            {
                inspWin.Close();
            }

            // 2. Pending Approval Major Overhaul showing Approve & Dispatch + DISMISS / CANCEL ($0).
            var pendWin = new WorkOrderDetailWindow(session, pendingOverhaul.WorkOrderId);
            try
            {
                var pendVm = Assert.IsType<WorkOrderDetailViewModel>(pendWin.DataContext);
                Assert.True(pendVm.IsPendingApproval);
                Assert.Equal(Visibility.Visible, pendVm.ApproveButtonVisibility);
                Assert.Equal("DISMISS / CANCEL ($0)", pendVm.CancelButtonLabel);
                Assert.Contains("Pending operator approval", pendVm.LockReasonDisplay);
                Assert.Contains("Severe fire damage on BES-101", pendVm.DescriptionDisplay);

                var approveCmd = pendVm.BuildApproveCommand();
                Assert.NotNull(approveCmd);
                Assert.Equal(CommandType.APPROVE_WORK_ORDER, approveCmd.CommandType);
                Assert.Equal(pendingOverhaul.WorkOrderId, approveCmd.Payload["workOrderId"]);

                var approveBtn = Assert.IsType<Button>(pendWin.FindName("WP_WODET_APPROVE_BTN"));
                Assert.Equal(Visibility.Visible, approveBtn.Visibility);

                var rtb2 = WpfVisualCaptureHelper.ShowAndCaptureWindow(pendWin, Out("02-pending-approval-repair.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb2, "WorkOrderDetailWindow Pending Approval");
            }
            finally
            {
                pendWin.Close();
            }
        });
    }

    [Fact]
    public async Task PostIncidentSafetyInspection_LocksImmediatePriorityAndZeroCostInDispatchAndDetail()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle);
        var activeInspection = new WorkOrderRecord(
            WorkOrderId: "INS-SAFE-BES-001-001",
            TargetEntityId: "BES-001",
            TargetSubsystem: WorkOrderSubsystem.BESS_PCS,
            WorkType: WorkOrderType.EMERGENCY_SAFETY_INSPECTION,
            SchedulingMode: WorkSchedulingMode.EMERGENCY_EXPEDITED,
            Status: WorkOrderStatus.QUEUED,
            RequiresLoto: true,
            RemainingWorkTicks: 90,
            EstimatedCostUsd: 0.0,
            ResourceType: DispatchResourceType.PLANT_WORKFORCE,
            Priority: DispatchPriority.EMERGENCY,
            TemplateId: "pw-emergency-safety-inspection",
            DisplayTitle: "Post-Incident Safety & Service Inspection",
            LotoScope: LotoScope.ELECTRICAL_ASSET);
        var world = baseWorld with
        {
            WorkEmergency = baseWorld.WorkEmergency with { WorkOrders = [activeInspection] }
        };

        var orch = new SimulationOrchestrator(71100UL, 1, world, [], enforceWallClockWatchdog: false);
        await using var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);

        var dispatchVm = new DispatchOrderViewModel(session, new DispatchPrepopulateRequest(
            LocationId: "BES-001",
            TemplateId: "pw-emergency-safety-inspection",
            Priority: DispatchPriority.SCHEDULE));
        Assert.Equal(DispatchPriority.EMERGENCY, dispatchVm.SelectedPriority);
        Assert.False(dispatchVm.CanSelectNonEmergencyPriority);
        dispatchVm.SelectPriorityCommand.Execute(nameof(DispatchPriority.NORMAL));
        Assert.Equal(DispatchPriority.EMERGENCY, dispatchVm.SelectedPriority);
        Assert.Equal("$0", dispatchVm.MetricCostDisplay);

        // Verify DispatchOrderViewModel previews $650,000 (not $370,000) for ec-bess-rack-cell-refresh on Nebraska starter racks.
        var overhaulVm = new DispatchOrderViewModel(session, new DispatchPrepopulateRequest(
            LocationId: "BES-101",
            TemplateId: "ec-bess-rack-cell-refresh",
            Priority: DispatchPriority.NORMAL));
        Assert.Equal("$650,000", overhaulVm.MetricCostDisplay);

        var detailVm = new WorkOrderDetailViewModel(session, activeInspection.WorkOrderId);
        Assert.True(detailVm.IsImmediateLockedInspection);
        Assert.False(detailVm.CanEditPriority);
        Assert.Contains("Immediate priority ($0)", detailVm.LockReasonDisplay);
    }
}
