using System.Text.RegularExpressions;
using WindPark.Contracts.Domains;
using WindPark.UI.Helpers;
using Xunit;

namespace WindPark.UI.Tests;

public sealed class WorkOrderStatusFormatterTests
{
    private static WorkOrderRecord MakeOrder(
        WorkOrderStatus status,
        WorkOrderStatusReason reason = WorkOrderStatusReason.NONE,
        string? metric = null,
        bool requiresLoto = false,
        DispatchResourceType resource = DispatchResourceType.PLANT_WORKFORCE) =>
        new(
            WorkOrderId: "MNT-DRVT-TUR-001-01",
            TargetEntityId: "TUR-001",
            TargetSubsystem: WorkOrderSubsystem.DRIVETRAIN_GEARBOX,
            WorkType: WorkOrderType.CORRECTIVE,
            SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
            Status: status,
            RequiresLoto: requiresLoto,
            RemainingWorkTicks: 30,
            EstimatedCostUsd: 1200.0,
            ResourceType: resource,
            Priority: DispatchPriority.NORMAL,
            StatusReasonCode: reason,
            StatusReasonMetric: metric);

    [Fact]
    public void AllStatusesAndReasonCodes_ProducePlainEnglish_ZeroRawEnums_AndZeroTooltipEtas()
    {
        var forbiddenEtaPattern = new Regex(@"\b(ETA|remaining|min|mins|hr|hrs|hours|days)\b", RegexOptions.IgnoreCase);

        foreach (var status in Enum.GetValues<WorkOrderStatus>())
        {
            var pres = WorkOrderStatusFormatter.Format(MakeOrder(status));
            Assert.False(string.IsNullOrWhiteSpace(pres.GridLabel));
            Assert.False(string.IsNullOrWhiteSpace(pres.DetailTooltip));
            Assert.DoesNotContain("_", pres.GridLabel);
            Assert.DoesNotContain("_", pres.DetailTooltip);
            Assert.DoesNotMatch(forbiddenEtaPattern, pres.GridLabel);
            Assert.DoesNotMatch(forbiddenEtaPattern, pres.DetailTooltip);
        }

        foreach (var reason in Enum.GetValues<WorkOrderStatusReason>())
        {
            if (reason == WorkOrderStatusReason.NONE) continue;
            string? sampleMetric = reason switch
            {
                WorkOrderStatusReason.MASTER_LOTO_HOLD or WorkOrderStatusReason.MASTER_WEATHER_HOLD => "3",
                WorkOrderStatusReason.WAITING_PRIOR_PHASE => "1/4",
                WorkOrderStatusReason.WAITING_PARTS_SHIPMENT or WorkOrderStatusReason.WAITING_PARTS_AND_CRANE => "Main Gearbox",
                WorkOrderStatusReason.WEATHER_HOLD_WIND_RAIN => "15.2 m/s, 2.1 mm/h",
                _ => "12.4 m/s"
            };
            var pres = WorkOrderStatusFormatter.Format(MakeOrder(WorkOrderStatus.QUEUED, reason, sampleMetric));
            Assert.False(string.IsNullOrWhiteSpace(pres.GridLabel));
            Assert.False(string.IsNullOrWhiteSpace(pres.DetailTooltip));
            Assert.DoesNotContain("_", pres.GridLabel);
            Assert.DoesNotContain("_", pres.DetailTooltip);
            Assert.DoesNotMatch(forbiddenEtaPattern, pres.GridLabel);
            Assert.DoesNotMatch(forbiddenEtaPattern, pres.DetailTooltip);
        }
    }

    [Fact]
    public void LotoHoldMessages_NeverLeakSpecificTargetIdsOrActionPrompts()
    {
        WorkOrderStatusReason[] lotoReasons =
        [
            WorkOrderStatusReason.AWAITING_LOTO_CLEARANCE,
            WorkOrderStatusReason.AWAITING_ZERO_ENERGY_STATE,
            WorkOrderStatusReason.AWAITING_BESS_SAFETY_GATE,
            WorkOrderStatusReason.AWAITING_BESS_SOC_LIMIT,
            WorkOrderStatusReason.AWAITING_ADJACENT_LOTO,
            WorkOrderStatusReason.AWAITING_CORRIDOR_CLEAR,
            WorkOrderStatusReason.AWAITING_PLANT_OUTAGE,
            WorkOrderStatusReason.MASTER_LOTO_HOLD
        ];

        foreach (var reason in lotoReasons)
        {
            var pres = WorkOrderStatusFormatter.Format(MakeOrder(WorkOrderStatus.WAITING_OFFLINE_WINDOW, reason, requiresLoto: true));
            string combined = $"{pres.GridLabel} | {pres.DetailTooltip}";
            Assert.DoesNotContain("TUR-", combined, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("SUB-", combined, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("BES-001", combined, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("FDR-", combined, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Engage", combined, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Open ", combined, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Click ", combined, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void EmergencyHoldAndSafetyHold_FormatPlainEnglishDistinctly()
    {
        var duringHold = WorkOrderStatusFormatter.Format(
            MakeOrder(WorkOrderStatus.EMERGENCY_HOLD, WorkOrderStatusReason.MANDATORY_SAFETY_HOLD, resource: DispatchResourceType.EXTERNAL_CONTRACTOR),
            plantEmergencyActive: true,
            plantEmergencyHoldMinutes: 22);
        Assert.Equal("Mandatory Safety Hold", duringHold.GridLabel);
        Assert.DoesNotContain("22", duringHold.DetailTooltip);

        var readyForReset = WorkOrderStatusFormatter.Format(
            MakeOrder(WorkOrderStatus.EMERGENCY_HOLD, WorkOrderStatusReason.EMERGENCY_HOLD_AWAITING_RESET, resource: DispatchResourceType.EXTERNAL_CONTRACTOR),
            plantEmergencyActive: true,
            plantEmergencyHoldMinutes: 0);
        Assert.Equal("Emergency Hold", readyForReset.GridLabel);
        Assert.Contains("emergency system reset", readyForReset.DetailTooltip, StringComparison.OrdinalIgnoreCase);

        var shelter = WorkOrderStatusFormatter.Format(
            MakeOrder(WorkOrderStatus.EMERGENCY_HOLD, WorkOrderStatusReason.CONTRACTOR_SHELTER_IN_PLACE, resource: DispatchResourceType.EXTERNAL_CONTRACTOR));
        Assert.Equal("Shelter in Place", shelter.GridLabel);

        var evacReturn = WorkOrderStatusFormatter.Format(
            MakeOrder(WorkOrderStatus.RETURNING, WorkOrderStatusReason.ABORTED_EMERGENCY_EVACUATION));
        Assert.Equal("Evacuating -> Bay", evacReturn.GridLabel);

        var inspTravel = WorkOrderStatusFormatter.Format(
            MakeOrder(WorkOrderStatus.IN_PROGRESS, WorkOrderStatusReason.SAFETY_INSPECTION_TRAVELING, metric: "BESS Yard (4/7)"));
        Assert.Equal("En Route: BESS Yard (4/7)", inspTravel.GridLabel);

        var inspActive = WorkOrderStatusFormatter.Format(
            MakeOrder(WorkOrderStatus.IN_PROGRESS, WorkOrderStatusReason.SAFETY_INSPECTION_INSPECTING, metric: "Central Switchyard (3/7)"));
        Assert.Equal("Inspecting: Central Switchyard (3/7)", inspActive.GridLabel);

        var inspFail = WorkOrderStatusFormatter.Format(
            MakeOrder(WorkOrderStatus.ABORTED_FAILED, WorkOrderStatusReason.FAILED_SAFETY_INSPECTION_HAZARD, metric: "Wind Turbine Field"));
        Assert.Equal("Failed: Safety Hazard", inspFail.GridLabel);
        Assert.Contains("Wind Turbine Field", inspFail.DetailTooltip);
    }
}
