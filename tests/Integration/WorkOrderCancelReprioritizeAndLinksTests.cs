using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using Xunit;

namespace WindPark.Tests.Integration;

/// <summary>
/// BL-119 Wave 2: Focused integration tests covering WorkFleetEmergencyEngine.WorkOrders
/// priority transitions, cancellation fees/rejections/cascades (standard, master, 911 stand-down,
/// security sentry, capital expansion), and WorkOrderLinks metadata/cycle validation.
/// </summary>
public sealed class WorkOrderCancelReprioritizeAndLinksTests
{
    private static SimulationOrchestrator CreateSim(
        Func<SimulationWorldState, SimulationWorldState>? mutator = null,
        ulong seed = 119501UL)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 8.5);
        if (mutator is not null)
        {
            world = mutator(world);
        }

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(events: [], wrenches: [], map: bundle.Map),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(
                economyProfile: bundle.Map.EconomyProfile,
                marketProfile: bundle.Map.SafeMarketProfile,
                mapMaxPads: bundle.Map.MaxPads)
        ];

        return new SimulationOrchestrator(
            masterSeed: seed,
            simulatedMinutesPerTick: 1,
            initialState: world,
            engines: engines,
            enforceWallClockWatchdog: false);
    }

    [Fact]
    public async Task UpdateWorkOrderPriority_TransitionsAcrossScheduleNormalAndEmergency_AndClampsLeadDays()
    {
        await using var orch = CreateSim();
        string tid = orch.CurrentState.TurbineFleet.Turbines[0].TurbineId;

        // 1. Create a SCHEDULED work order with 4-day lead time
        orch.EnqueueCommand(new CommandEnvelope(
            "wo-create-1", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, tid,
            CommandType.CREATE_WORK_ORDER,
            new Dictionary<string, string>
            {
                ["templateId"] = "pw-gearbox-oil",
                ["resourceType"] = nameof(DispatchResourceType.PLANT_WORKFORCE),
                ["dispatchPriority"] = nameof(DispatchPriority.SCHEDULE),
                ["scheduledLeadDays"] = "4"
            }));
        var rCreate = await orch.StepTickAsync();
        var wo = Assert.Single(rCreate.WorldState.WorkEmergency.WorkOrders!);
        Assert.Equal(WorkOrderStatus.SCHEDULED, wo.Status);
        Assert.Equal(4, wo.ScheduledLeadDays);
        double scheduleCost = wo.EstimatedCostUsd;

        // 2. Reprioritize SCHEDULE -> NORMAL with updated notes
        orch.EnqueueCommand(new CommandEnvelope(
            "wo-pri-normal", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, wo.WorkOrderId,
            CommandType.UPDATE_WORK_ORDER_PRIORITY,
            new Dictionary<string, string>
            {
                ["workOrderId"] = wo.WorkOrderId,
                ["dispatchPriority"] = nameof(DispatchPriority.NORMAL),
                ["operatorNotes"] = "Escalated to normal dispatch"
            }));
        var rNormal = await orch.StepTickAsync();
        var woNormal = rNormal.WorldState.WorkEmergency.WorkOrders!.Single(o => o.WorkOrderId == wo.WorkOrderId);
        Assert.Equal(DispatchPriority.NORMAL, woNormal.Priority);
        Assert.Equal(WorkSchedulingMode.PLANNED_WINDOW, woNormal.SchedulingMode);
        Assert.True(woNormal.EstimatedCostUsd > scheduleCost);
        Assert.Equal("Escalated to normal dispatch", woNormal.OperatorNotes);
        Assert.Contains(rNormal.EmittedEvents, e => e.EventType == "WORK_ORDER_PRIORITY_UPDATED" && e.Channel == EventChannel.NOTICE);

        // 3. Reprioritize NORMAL -> EMERGENCY (higher cost, emergency expedited mode)
        orch.EnqueueCommand(new CommandEnvelope(
            "wo-pri-emerg", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, wo.WorkOrderId,
            CommandType.UPDATE_WORK_ORDER_PRIORITY,
            new Dictionary<string, string>
            {
                ["workOrderId"] = wo.WorkOrderId,
                ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY)
            }));
        var rEmerg = await orch.StepTickAsync();
        var woEmerg = rEmerg.WorldState.WorkEmergency.WorkOrders!.Single(o => o.WorkOrderId == wo.WorkOrderId);
        Assert.Equal(DispatchPriority.EMERGENCY, woEmerg.Priority);
        Assert.Equal(WorkSchedulingMode.EMERGENCY_EXPEDITED, woEmerg.SchedulingMode);
        Assert.True(woEmerg.EstimatedCostUsd > woNormal.EstimatedCostUsd);

        // 4. Reprioritize back to SCHEDULE with out-of-range lead days (99 -> clamped to MaxScheduledLeadDays)
        orch.EnqueueCommand(new CommandEnvelope(
            "wo-pri-sched-clamp", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, wo.WorkOrderId,
            CommandType.UPDATE_WORK_ORDER_PRIORITY,
            new Dictionary<string, string>
            {
                ["workOrderId"] = wo.WorkOrderId,
                ["dispatchPriority"] = nameof(DispatchPriority.SCHEDULE),
                ["scheduledLeadDays"] = "99"
            }));
        var rSched = await orch.StepTickAsync();
        var woSched = rSched.WorldState.WorkEmergency.WorkOrders!.Single(o => o.WorkOrderId == wo.WorkOrderId);
        Assert.Equal(WorkOrderStatus.SCHEDULED, woSched.Status);
        Assert.Equal(DispatchPricingPolicy.MaxScheduledLeadDays, woSched.ScheduledLeadDays);
    }

    [Fact]
    public async Task CancelWorkOrder_HandlesMasterCascade_StagingFee_911StandDown_AndSecuritySentryBlock()
    {
        await using var orch = CreateSim(world =>
        {
            var master = new WorkOrderRecord(
                WorkOrderId: "WO-MSTR-1",
                TargetEntityId: "SITE-WIDE",
                TargetSubsystem: WorkOrderSubsystem.YAW_TOWER_NACELLE,
                WorkType: WorkOrderType.PREVENTIVE,
                SchedulingMode: WorkSchedulingMode.SCHEDULED_OFFLINE_WINDOW,
                Status: WorkOrderStatus.SCHEDULED,
                RequiresLoto: false,
                RemainingWorkTicks: 30,
                EstimatedCostUsd: 10_000.0,
                IsMasterWorkOrder: true,
                LinkedChildWorkOrderIds: ["WO-CHLD-1"]);

            var child = new WorkOrderRecord(
                WorkOrderId: "WO-CHLD-1",
                TargetEntityId: "TUR-001",
                TargetSubsystem: WorkOrderSubsystem.YAW_TOWER_NACELLE,
                WorkType: WorkOrderType.PREVENTIVE,
                SchedulingMode: WorkSchedulingMode.SCHEDULED_OFFLINE_WINDOW,
                Status: WorkOrderStatus.SCHEDULED,
                RequiresLoto: false,
                RemainingWorkTicks: 30,
                EstimatedCostUsd: 5_000.0,
                ParentWorkOrderId: "WO-MSTR-1");

            var stagingOrder = new WorkOrderRecord(
                WorkOrderId: "WO-STG-1",
                TargetEntityId: "TUR-002",
                TargetSubsystem: WorkOrderSubsystem.DRIVETRAIN_GEARBOX,
                WorkType: WorkOrderType.CORRECTIVE,
                SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
                Status: WorkOrderStatus.EN_ROUTE_STAGING,
                RequiresLoto: true,
                RemainingWorkTicks: 40,
                EstimatedCostUsd: 8_000.0,
                Priority: DispatchPriority.NORMAL,
                ResourceType: DispatchResourceType.PLANT_WORKFORCE,
                RemainingTravelTicks: 15);

            var securitySentry = new WorkOrderRecord(
                WorkOrderId: "WO-SEC-1",
                TargetEntityId: "FNC-001",
                TargetSubsystem: WorkOrderSubsystem.CMS_ANCILLARY,
                WorkType: WorkOrderType.PREVENTIVE,
                SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
                Status: WorkOrderStatus.IN_PROGRESS,
                RequiresLoto: false,
                RemainingWorkTicks: 25,
                EstimatedCostUsd: 2_000.0,
                TemplateId: "pw-security-sentry");

            var nonQualifying911 = new WorkOrderRecord(
                WorkOrderId: "WO-911-1",
                TargetEntityId: "FNC-001",
                TargetSubsystem: WorkOrderSubsystem.CMS_ANCILLARY,
                WorkType: WorkOrderType.EMERGENCY_RESCUE_RESPONSE,
                SchedulingMode: WorkSchedulingMode.EMERGENCY_EXPEDITED,
                Status: WorkOrderStatus.EN_ROUTE_STAGING,
                RequiresLoto: false,
                RemainingWorkTicks: 15,
                EstimatedCostUsd: 0.0,
                ResourceType: DispatchResourceType.EMERGENCY_SERVICES,
                EmergencyAgency: EmergencyAgencyType.POLICE,
                EmergencyRole: EmergencyUnitRole.POLICE_SQUAD,
                Priority: DispatchPriority.EMERGENCY);

            return world with
            {
                WorkEmergency = world.WorkEmergency with
                {
                    WorkOrders = [master, child, stagingOrder, securitySentry, nonQualifying911],
                    ActiveWorkOrderCount = 5
                }
            };
        });

        // 1. Cancel Master WO -> cascades to unstarted child WO-CHLD-1
        orch.EnqueueCommand(new CommandEnvelope("cxl-mstr", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "WO-MSTR-1",
            CommandType.CANCEL_WORK_ORDER, new Dictionary<string, string> { ["workOrderId"] = "WO-MSTR-1" }));
        // 2. Cancel EN_ROUTE_STAGING WO -> cancels cleanly with 10% mobilization fee (WO-106)
        orch.EnqueueCommand(new CommandEnvelope("cxl-stg", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "WO-STG-1",
            CommandType.CANCEL_WORK_ORDER, new Dictionary<string, string> { ["workOrderId"] = "WO-STG-1" }));
        // 3. Attempt cancel active Security Sentry -> REJECTED with WO-202
        orch.EnqueueCommand(new CommandEnvelope("cxl-sec", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "WO-SEC-1",
            CommandType.CANCEL_WORK_ORDER, new Dictionary<string, string> { ["workOrderId"] = "WO-SEC-1" }));
        // 4. Stand down non-qualifying 911 Police -> free ($0) but records false-dispatch strike
        orch.EnqueueCommand(new CommandEnvelope("cxl-911", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "WO-911-1",
            CommandType.CANCEL_WORK_ORDER, new Dictionary<string, string> { ["workOrderId"] = "WO-911-1" }));

        var r = await orch.StepTickAsync();
        var byId = r.WorldState.WorkEmergency.WorkOrders!.ToDictionary(o => o.WorkOrderId);

        Assert.Equal(WorkOrderStatus.CANCELLED, byId["WO-MSTR-1"].Status);
        Assert.Equal(WorkOrderStatus.CANCELLED, byId["WO-CHLD-1"].Status);
        Assert.Equal(WorkOrderStatus.CANCELLED, byId["WO-STG-1"].Status);
        Assert.Equal(WorkOrderStatus.IN_PROGRESS, byId["WO-SEC-1"].Status);
        Assert.Equal(WorkOrderStatus.CANCELLED, byId["WO-911-1"].Status);

        Assert.Contains(r.EmittedEvents, e => e.AlarmCode == "WO-202" && e.EventType == "WORK_ORDER_CANCEL_REJECTED");
        Assert.Contains(r.EmittedEvents, e => e.EventType == "WORK_ORDER_CANCELLED" && e.Channel == EventChannel.NOTICE && e.Metadata?["workOrderId"] == "WO-STG-1");
        Assert.Contains(r.EmittedEvents, e => e.EventType == "WORK_ORDER_CANCELLED" && e.Channel == EventChannel.NOTICE && e.Metadata?["workOrderId"] == "WO-911-1" && e.Metadata["costUsd"] == "0");
        Assert.NotEmpty(r.WorldState.WorkEmergency.FalseEmergencyDispatchDays ?? []);
    }

    [Fact]
    public async Task CancelCapitalExpansion_SucceedsBeforeTieInWithCraneRelease_AndRejectsDuringFinalTieIn()
    {
        // 1. Turbine build in FOUNDATION_STAGING -> cancellable with 10% demob fee & crane released
        await using (var orch = CreateSim(world =>
        {
            var proj = new ConstructionProjectRecord(
                ProjectId: "EXP-TUR-1",
                PadIndex: 7,
                TurbineId: "TUR-007",
                ModelId: "geared-dfig-3mw",
                FeederId: "FDR-001",
                Position: new Point2D(400, 400),
                Stage: ConstructionStage.FOUNDATION_STAGING,
                StageTicksRemaining: 30,
                RequiredAdjacentLotoUnitIds: [],
                RequiredCorridorShutdownUnitIds: [],
                RequiresFullFarmOutage: false,
                CapexUsd: 2_500_000.0);
            var wo = new WorkOrderRecord(
                WorkOrderId: "EXP-TUR-1",
                TargetEntityId: "TUR-007",
                TargetSubsystem: WorkOrderSubsystem.CIVIL_ROAD_PAD,
                WorkType: WorkOrderType.CIVIL_REPAIR,
                SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
                Status: WorkOrderStatus.IN_PROGRESS,
                RequiresLoto: false,
                RemainingWorkTicks: 30,
                EstimatedCostUsd: 2_500_000.0,
                IsCapitalExpansion: true,
                ExpansionProjectId: "EXP-TUR-1");
            var crane = new CraneBookingRecord(
                BookingId: "CRN-1",
                WorkOrderId: "EXP-TUR-1",
                TargetEntityId: "TUR-007",
                AssetLabel: "650t Crawler Crane",
                Status: CraneBookingStatus.READY,
                MobilizationTicksRemaining: 0,
                DailyStandbyRateUsd: 15_000.0,
                AccruedStandbyFeesUsd: 0.0,
                IsOffshoreJackUp: false);

            return world with
            {
                WorkEmergency = world.WorkEmergency with
                {
                    ActiveConstructionProject = proj,
                    WorkOrders = [wo],
                    CraneBookings = [crane]
                }
            };
        }))
        {
            orch.EnqueueCommand(new CommandEnvelope("cxl-exp", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "EXP-TUR-1",
                CommandType.CANCEL_WORK_ORDER, new Dictionary<string, string> { ["workOrderId"] = "EXP-TUR-1" }));
            var r = await orch.StepTickAsync();
            Assert.Null(r.WorldState.WorkEmergency.ActiveConstructionProject);
            Assert.Equal(WorkOrderStatus.CANCELLED, r.WorldState.WorkEmergency.WorkOrders!.Single(o => o.WorkOrderId == "EXP-TUR-1").Status);
            Assert.Equal(CraneBookingStatus.RELEASED, r.WorldState.WorkEmergency.SafeCraneBookings.Single(c => c.BookingId == "CRN-1").Status);
            Assert.Contains(r.EmittedEvents, e => e.EventType == "WORK_ORDER_CANCELLED" && e.Channel == EventChannel.NOTICE && e.Metadata?["workOrderId"] == "EXP-TUR-1");
        }

        // 2. Turbine build in ELECTRICAL_TIE_IN -> cancellation REJECTED with WO-202
        await using (var orchTieIn = CreateSim(world =>
        {
            var proj = new ConstructionProjectRecord(
                ProjectId: "EXP-TUR-2",
                PadIndex: 7,
                TurbineId: "TUR-007",
                ModelId: "geared-dfig-3mw",
                FeederId: "FDR-001",
                Position: new Point2D(400, 400),
                Stage: ConstructionStage.ELECTRICAL_TIE_IN,
                StageTicksRemaining: 5,
                RequiredAdjacentLotoUnitIds: [],
                RequiredCorridorShutdownUnitIds: [],
                RequiresFullFarmOutage: false,
                CapexUsd: 2_500_000.0);
            var wo = new WorkOrderRecord(
                WorkOrderId: "EXP-TUR-2",
                TargetEntityId: "TUR-007",
                TargetSubsystem: WorkOrderSubsystem.CIVIL_ROAD_PAD,
                WorkType: WorkOrderType.CIVIL_REPAIR,
                SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
                Status: WorkOrderStatus.IN_PROGRESS,
                RequiresLoto: false,
                RemainingWorkTicks: 5,
                EstimatedCostUsd: 2_500_000.0,
                IsCapitalExpansion: true,
                ExpansionProjectId: "EXP-TUR-2");
            return world with
            {
                WorkEmergency = world.WorkEmergency with
                {
                    ActiveConstructionProject = proj,
                    WorkOrders = [wo]
                }
            };
        }))
        {
            orchTieIn.EnqueueCommand(new CommandEnvelope("cxl-exp-tiein", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "EXP-TUR-2",
                CommandType.CANCEL_WORK_ORDER, new Dictionary<string, string> { ["workOrderId"] = "EXP-TUR-2" }));
            var r = await orchTieIn.StepTickAsync();
            Assert.NotNull(r.WorldState.WorkEmergency.ActiveConstructionProject);
            Assert.Contains(r.EmittedEvents, e => e.AlarmCode == "WO-202" && e.EventType == "WORK_ORDER_CANCEL_REJECTED");
        }
    }

    [Fact]
    public async Task UpdateWorkOrderMetadata_LinksParentChildren_ClampsNotes_AndRejectsSelfMissingTerminalAndCyclicLinks()
    {
        await using var orch = CreateSim(world =>
        {
            var woA = new WorkOrderRecord("WO-A", "TUR-001", WorkOrderSubsystem.DRIVETRAIN_GEARBOX, WorkOrderType.PREVENTIVE,
                WorkSchedulingMode.SCHEDULED_OFFLINE_WINDOW, WorkOrderStatus.SCHEDULED, false, 20, 4000.0);
            var woB = new WorkOrderRecord("WO-B", "TUR-002", WorkOrderSubsystem.DRIVETRAIN_GEARBOX, WorkOrderType.PREVENTIVE,
                WorkSchedulingMode.SCHEDULED_OFFLINE_WINDOW, WorkOrderStatus.SCHEDULED, false, 20, 4000.0);
            var woDone = new WorkOrderRecord("WO-DONE", "TUR-003", WorkOrderSubsystem.DRIVETRAIN_GEARBOX, WorkOrderType.PREVENTIVE,
                WorkSchedulingMode.SCHEDULED_OFFLINE_WINDOW, WorkOrderStatus.COMPLETED, false, 0, 4000.0);

            return world with
            {
                WorkEmergency = world.WorkEmergency with { WorkOrders = [woA, woB, woDone] }
            };
        });

        // 1. Valid parent->child link + >1000-char notes clamp
        string longNote = new('X', 1200);
        orch.EnqueueCommand(new CommandEnvelope("meta-ok", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "WO-A",
            CommandType.UPDATE_WORK_ORDER_METADATA,
            new Dictionary<string, string>
            {
                ["workOrderId"] = "WO-A",
                ["operatorNotes"] = longNote,
                ["addChildWorkOrderId"] = "WO-B"
            }));
        var r1 = await orch.StepTickAsync();
        var a1 = r1.WorldState.WorkEmergency.WorkOrders!.Single(o => o.WorkOrderId == "WO-A");
        var b1 = r1.WorldState.WorkEmergency.WorkOrders!.Single(o => o.WorkOrderId == "WO-B");
        Assert.Equal(1000, a1.OperatorNotes!.Length);
        Assert.Contains("WO-B", a1.LinkedChildWorkOrderIds ?? []);
        Assert.Equal("WO-A", b1.ParentWorkOrderId);
        Assert.Contains(r1.EmittedEvents, e => e.EventType == "WORK_ORDER_METADATA_UPDATED" && e.Channel == EventChannel.NOTICE);

        // 2. Reject self-parent, missing parent, terminal parent, and cycle (WO-A -> parent WO-B while WO-B is child of WO-A)
        orch.EnqueueCommand(new CommandEnvelope("meta-self", 1, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "WO-A",
            CommandType.UPDATE_WORK_ORDER_METADATA,
            new Dictionary<string, string> { ["workOrderId"] = "WO-A", ["parentWorkOrderId"] = "WO-A" }));
        orch.EnqueueCommand(new CommandEnvelope("meta-miss", 1, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "WO-A",
            CommandType.UPDATE_WORK_ORDER_METADATA,
            new Dictionary<string, string> { ["workOrderId"] = "WO-A", ["parentWorkOrderId"] = "WO-NOPE" }));
        orch.EnqueueCommand(new CommandEnvelope("meta-term", 1, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "WO-A",
            CommandType.UPDATE_WORK_ORDER_METADATA,
            new Dictionary<string, string> { ["workOrderId"] = "WO-A", ["parentWorkOrderId"] = "WO-DONE" }));
        orch.EnqueueCommand(new CommandEnvelope("meta-cycle", 1, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "WO-A",
            CommandType.UPDATE_WORK_ORDER_METADATA,
            new Dictionary<string, string> { ["workOrderId"] = "WO-A", ["parentWorkOrderId"] = "WO-B" }));

        var r2 = await orch.StepTickAsync();
        var rejEvents = r2.EmittedEvents.Where(e => e.AlarmCode == "WO-204" && e.EventType == "WORK_ORDER_LINK_REJECTED").ToList();
        Assert.Equal(4, rejEvents.Count);

        // 3. Remove child cleanly
        orch.EnqueueCommand(new CommandEnvelope("meta-rem", 2, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "WO-A",
            CommandType.UPDATE_WORK_ORDER_METADATA,
            new Dictionary<string, string> { ["workOrderId"] = "WO-A", ["removeChildWorkOrderId"] = "WO-B" }));
        var r3 = await orch.StepTickAsync();
        var a3 = r3.WorldState.WorkEmergency.WorkOrders!.Single(o => o.WorkOrderId == "WO-A");
        var b3 = r3.WorldState.WorkEmergency.WorkOrders!.Single(o => o.WorkOrderId == "WO-B");
        Assert.DoesNotContain("WO-B", a3.LinkedChildWorkOrderIds ?? []);
        Assert.Null(b3.ParentWorkOrderId);
    }
}
