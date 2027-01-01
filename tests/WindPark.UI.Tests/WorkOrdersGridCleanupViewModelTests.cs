using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class WorkOrdersGridCleanupViewModelTests
{
    [Fact]
    public async Task WorkOrdersGrid_SortsNewestFirstFlat_HidesTerminalByDefault_AndDisplaysShortResourceAndUnitCallsigns()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle);

        var seededOrders = new List<WorkOrderRecord>
        {
            new("WO-OLD-DONE", "TUR-001", WorkOrderSubsystem.DRIVETRAIN_GEARBOX, WorkOrderType.PREVENTIVE, WorkSchedulingMode.PLANNED_WINDOW, WorkOrderStatus.COMPLETED, true, 0, 1625,
                ResourceType: DispatchResourceType.PLANT_WORKFORCE, Priority: DispatchPriority.NORMAL, CreatedAtTick: 10, ArrivalSequence: 1, AssignedCrewId: "plant-crew-alpha", AssignedUnitCallsign: "PLT-01"),
            new("WO-CANCELLED", "TUR-002", WorkOrderSubsystem.BRAKING_SPEED, WorkOrderType.CORRECTIVE, WorkSchedulingMode.PLANNED_WINDOW, WorkOrderStatus.CANCELLED, true, 0, 0,
                ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR, Priority: DispatchPriority.SCHEDULE, CreatedAtTick: 20, ArrivalSequence: 2),
            new("WO-ABORTED", "TUR-003", WorkOrderSubsystem.ROTOR_BLADES_PITCH, WorkOrderType.CORRECTIVE, WorkSchedulingMode.PLANNED_WINDOW, WorkOrderStatus.ABORTED_FAILED, true, 0, 875,
                ResourceType: DispatchResourceType.PLANT_WORKFORCE, Priority: DispatchPriority.NORMAL, CreatedAtTick: 30, ArrivalSequence: 3, AssignedCrewId: "plant-crew-alpha", AssignedUnitCallsign: "PLT-01"),
            new("WO-SCHED-PEND", "SUB-001", WorkOrderSubsystem.MV_FEEDER_SUBSTATION, WorkOrderType.CORRECTIVE, WorkSchedulingMode.SCHEDULED_OFFLINE_WINDOW, WorkOrderStatus.SCHEDULED, true, 6, 4000,
                ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR, Priority: DispatchPriority.SCHEDULE, ScheduledArrivalTick: 4320, CreatedAtTick: 40, ArrivalSequence: 4),
            new("WO-PD-FIRST", "GAT-001", WorkOrderSubsystem.CIVIL_ROAD_PAD, WorkOrderType.EMERGENCY_RESCUE_RESPONSE, WorkSchedulingMode.EMERGENCY_EXPEDITED, WorkOrderStatus.EN_ROUTE_STAGING, false, 4, 0,
                ResourceType: DispatchResourceType.EMERGENCY_SERVICES, Priority: DispatchPriority.EMERGENCY, EmergencyAgency: EmergencyAgencyType.POLICE, RemainingTravelTicks: 12, CreatedAtTick: 50, ArrivalSequence: 5, AssignedCrewId: "pol-k9-1", AssignedUnitCallsign: "PD-01"),
            new("WO-SAR-NEWEST", "TUR-004", WorkOrderSubsystem.ROTOR_BLADES_PITCH, WorkOrderType.EMERGENCY_RESCUE_RESPONSE, WorkSchedulingMode.EMERGENCY_EXPEDITED, WorkOrderStatus.EN_ROUTE_STAGING, false, 5, 0,
                ResourceType: DispatchResourceType.EMERGENCY_SERVICES, Priority: DispatchPriority.EMERGENCY, EmergencyAgency: EmergencyAgencyType.SAR, RemainingTravelTicks: 20, CreatedAtTick: 60, ArrivalSequence: 6, AssignedCrewId: "sar-heli-1", AssignedUnitCallsign: "SAR-01")
        };

        var world = baseWorld with
        {
            WorkEmergency = baseWorld.WorkEmergency with { WorkOrders = seededOrders }
        };

        var orch = new SimulationOrchestrator(50211UL, 1, world, [], enforceWallClockWatchdog: false);
        await using var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);
        using var vm = new ScadaMainViewModel(session, false);
        vm.ApplySnapshot(session.CurrentSnapshot);

        // Hide Completed is ON by default and hides COMPLETED, CANCELLED, and ABORTED_FAILED.
        Assert.True(vm.WorkOrdersHideCompleted);
        var visibleDefault = vm.WorkOrdersView.Cast<WorkOrderRowItem>().ToList();
        Assert.Equal(3, visibleDefault.Count);

        // Strictly newest-first arrival order.
        Assert.Equal(["WO-SAR-NEWEST", "WO-PD-FIRST", "WO-SCHED-PEND"], visibleDefault.Select(r => r.WorkOrderId).ToArray());

        // Short Resource abbreviations & Assigned Unit callsign / Pending.
        Assert.Equal("SAR", visibleDefault[0].ResourceDisplay);
        Assert.Equal("SAR-01", visibleDefault[0].CrewDisplay);
        Assert.Equal("5m", visibleDefault[0].WorkDisplay);

        Assert.Equal("PD", visibleDefault[1].ResourceDisplay);
        Assert.Equal("PD-01", visibleDefault[1].CrewDisplay);

        Assert.Equal("EXT", visibleDefault[2].ResourceDisplay);
        Assert.Equal("Pending", visibleDefault[2].CrewDisplay);

        // Unchecking Hide Completed reveals all 6 orders, still strictly newest-first.
        vm.WorkOrdersHideCompleted = false;
        var visibleAll = vm.WorkOrdersView.Cast<WorkOrderRowItem>().ToList();
        Assert.Equal(6, visibleAll.Count);
        Assert.Equal(
            ["WO-SAR-NEWEST", "WO-PD-FIRST", "WO-SCHED-PEND", "WO-ABORTED", "WO-CANCELLED", "WO-OLD-DONE"],
            visibleAll.Select(r => r.WorkOrderId).ToArray());
    }
}
