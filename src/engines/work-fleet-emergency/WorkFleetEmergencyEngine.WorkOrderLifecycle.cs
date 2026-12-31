using System.Globalization;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.WorkFleetEmergency;

public sealed partial class WorkFleetEmergencyEngine
{
    private void HandleApproveWorkOrder(
        CommandEnvelope cmd,
        EngineTickInput input,
        SimulationWorldState world,
        WeatherSiteState weather,
        IReadOnlyList<TurbineUnitState> turbines,
        IReadOnlyList<ElectricalAssetState> electricalAssets,
        List<WorkOrderRecord> orders,
        List<CrewUnitState> roster,
        List<PartsShipmentRecord> shipments,
        List<CraneBookingRecord> cranes,
        List<EventEnvelope> emitted,
        int currentDay,
        ref double fatigueDelta)
    {
        string? woId = cmd.Payload.TryGetValue("workOrderId", out var pid) && !string.IsNullOrWhiteSpace(pid)
            ? pid
            : cmd.TargetEntityId;
        if (string.IsNullOrWhiteSpace(woId)) return;

        int idx = orders.FindIndex(o => string.Equals(o.WorkOrderId, woId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return;

        var wo = orders[idx];
        if (wo.Status != WorkOrderStatus.PENDING_APPROVAL)
        {
            return;
        }

        var priority = wo.Priority;
        if (cmd.Payload.TryGetValue("dispatchPriority", out var rawPri)
            && Enum.TryParse<DispatchPriority>(rawPri, true, out var parsedPri))
        {
            priority = parsedPri;
        }

        int scheduledLeadDays = wo.ScheduledLeadDays;
        if (cmd.Payload.TryGetValue("scheduledLeadDays", out var rawDays) && int.TryParse(rawDays, out int parsedDays))
        {
            scheduledLeadDays = Math.Clamp(parsedDays, DispatchPricingPolicy.MinScheduledLeadDays, DispatchPricingPolicy.MaxScheduledLeadDays);
        }
        else
        {
            scheduledLeadDays = Math.Clamp(scheduledLeadDays, DispatchPricingPolicy.MinScheduledLeadDays, DispatchPricingPolicy.MaxScheduledLeadDays);
        }

        string? nextNotes = cmd.Payload.TryGetValue("operatorNotes", out var updatedNotes)
            ? (string.IsNullOrWhiteSpace(updatedNotes) ? null : updatedNotes.Trim())
            : wo.OperatorNotes;
        string? nextRequestedCrewId = ResolveValidatedRequestedCrewId(wo.ResourceType, cmd.Payload, roster, wo.RequestedCrewId, isContractWindTechDispatch: wo.IsContractWindTechDispatch);
        bool expeditedFreight = cmd.Payload.TryGetValue("expeditedFreight", out string? rawExp)
            && string.Equals(rawExp, "true", StringComparison.OrdinalIgnoreCase);

        var template = DispatchCatalog.FindTemplate(wo.TemplateId, _catalog);
        var upgMods = ComputeWorkforceUpgradeModifiers(world.PlantBessGrid, weather);
        double finalCost;
        if (string.Equals(wo.TemplateId, "ec-bess-rack-cell-refresh", StringComparison.OrdinalIgnoreCase))
        {
            var racks = world.PlantBessGrid.SafeSubstationTelemetry.SafeRacks;
            var matchedRack = racks.FirstOrDefault(r => string.Equals(r.RackId, wo.TargetEntityId, StringComparison.OrdinalIgnoreCase))
                ?? racks.OrderBy(static r => r.CellHealthPct).FirstOrDefault();
            double initialRackCapex = matchedRack is not null && matchedRack.InitialCapexUsd > 0.0
                ? matchedRack.InitialCapexUsd
                : (_activeMap?.SafeBessExpansionSlots.FirstOrDefault() is { } firstSlot
                    ? ExpansionPricingPolicy.ComputeBessRackCapexUsd(firstSlot, _activeMap)
                    : 1_300_000.0);
            finalCost = ExpansionPricingPolicy.ComputeBessRackCellRefreshCostUsd(
                initialRackCapex,
                template?.BaseCostUsd ?? ExpansionPricingPolicy.BessMajorOverhaulFloorUsd);
        }
        else if (template is not null)
        {
            finalCost = DispatchPricingPolicy.ComputeEstimatedCostUsd(template, priority, scheduledLeadDays);
        }
        else
        {
            finalCost = wo.EstimatedCostUsd;
        }
        if (finalCost > 0.0 && wo.ResourceType != DispatchResourceType.EMERGENCY_SERVICES)
        {
            finalCost = Math.Round(finalCost * upgMods.MaintenanceCostScale, 2);
        }

        bool settleUpfrontNow = IsUpfrontFundedMaintenanceTemplate(wo.TemplateId) && !wo.UpfrontCostSettled && finalCost > 0.0;
        if (settleUpfrontNow && world.PlantBessGrid.CashBalanceUsd < finalCost)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"wo-appr-cash-rej-{wo.WorkOrderId}-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: wo.TargetEntityId,
                EventType: "WORK_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "WO-212",
                Summary: $"{wo.TargetEntityId}: Approval of {wo.WorkOrderId} rejected. Insufficient funds (Required: ${finalCost:N0}. Available: ${world.PlantBessGrid.CashBalanceUsd:N0}).",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = "Work Order Management Console",
                    ["workOrderId"] = wo.WorkOrderId,
                    ["templateId"] = wo.TemplateId ?? string.Empty,
                    ["requiredCostUsd"] = finalCost.ToString(CultureInfo.InvariantCulture)
                }));
            return;
        }

        var mode = priority switch
        {
            DispatchPriority.EMERGENCY => WorkSchedulingMode.EMERGENCY_EXPEDITED,
            DispatchPriority.SCHEDULE => WorkSchedulingMode.SCHEDULED_OFFLINE_WINDOW,
            _ => WorkSchedulingMode.PLANNED_WINDOW
        };

        bool keepFixedDuration = wo.WorkType is WorkOrderType.ROUTINE_COMPLIANCE or WorkOrderType.EMERGENCY_SAFETY_INSPECTION
            || string.Equals(wo.TemplateId, "pw-security-sentry", StringComparison.OrdinalIgnoreCase);
        int durationTicks = (template is not null && !keepFixedDuration)
            ? DispatchPricingPolicy.ComputeEffectiveWorkDurationTicks(template.WorkDurationTicks, priority)
            : wo.RemainingWorkTicks;

        long? scheduledArrivalTick = null;
        int stagingTicks = 0;
        int travelTicks = 0;
        string? assignedCrewId = null;
        string? assignedCrewName = null;
        bool lotoWarningRaised = false;
        WorkOrderStatus nextStatus;

        if (priority == DispatchPriority.SCHEDULE)
        {
            scheduledArrivalTick = input.Tick + (scheduledLeadDays * 1440L);
            nextStatus = WorkOrderStatus.SCHEDULED;
        }
        else if (priority == DispatchPriority.NORMAL)
        {
            bool isRapidSecurity = template is not null && template.NormalPlanningHoursMin == 0 && template.NormalPlanningHoursMax <= 2;
            double plantStamina = wo.ResourceType == DispatchResourceType.PLANT_WORKFORCE
                ? ResolvePlantCrewStaminaForNormalBoost(roster, world.WorkEmergency.CrewFatiguePct, nextRequestedCrewId)
                : 80.0;
            (stagingTicks, travelTicks) = RollStagingAndTravelTicks(
                wo.ResourceType,
                DispatchPriority.NORMAL,
                plantStamina,
                weather.RoadTransitMultiplier,
                isRapidSecurity,
                input.Rng,
                wo.StagingDelayMultiplier);
            nextStatus = stagingTicks > 0 ? WorkOrderStatus.STAGING : WorkOrderStatus.EN_ROUTE_STAGING;
        }
        else
        {
            fatigueDelta -= 12.0;
            (stagingTicks, travelTicks) = RollStagingAndTravelTicks(
                wo.ResourceType,
                DispatchPriority.EMERGENCY,
                plantStaminaPct: 80.0,
                weather.RoadTransitMultiplier,
                isRapidSecurity: false,
                input.Rng,
                wo.StagingDelayMultiplier);
            WorkOrderStatus activeMobStatus = stagingTicks > 0 ? WorkOrderStatus.STAGING : WorkOrderStatus.EN_ROUTE_STAGING;
            var probe = wo with
            {
                Priority = DispatchPriority.EMERGENCY,
                SchedulingMode = mode,
                Status = activeMobStatus,
                EstimatedCostUsd = finalCost,
                AssignedCrewId = null,
                AssignedCrewName = null,
                RequestedCrewId = nextRequestedCrewId,
                RemainingStagingTicks = stagingTicks,
                RemainingTravelTicks = travelTicks
            };
            var assigned = TryAssignAvailableCrew(roster, probe, weather)
                ?? TryPreemptWorkingCrewForEmergency(roster, orders, probe, input.Tick, emitted);
            if (assigned is not null)
            {
                assignedCrewId = assigned.CrewId;
                assignedCrewName = assigned.DisplayName;
                nextStatus = activeMobStatus;
            }
            else
            {
                var targetTurbine = turbines.FirstOrDefault(t => string.Equals(t.TurbineId, wo.TargetEntityId, StringComparison.OrdinalIgnoreCase));
                var targetElec = ResolveElectricalAssetForTarget(electricalAssets, wo.TargetEntityId);
                bool lotoReady = IsLocationLotoReady(wo, targetTurbine, targetElec, world.PlantBessGrid);
                nextStatus = (wo.RequiresLoto && !lotoReady) ? WorkOrderStatus.WAITING_OFFLINE_WINDOW : WorkOrderStatus.QUEUED;
                lotoWarningRaised = wo.RequiresLoto && !lotoReady;
            }
        }

        if (wo.ResourceType == DispatchResourceType.PLANT_WORKFORCE)
        {
            double workScale = !string.IsNullOrWhiteSpace(wo.TargetSensorId)
                ? upgMods.SensorWorkScale
                : (wo.JobActionType is DispatchJobActionType.INSP or DispatchJobActionType.TEST
                    ? upgMods.InspectionWorkScale
                    : (wo.JobActionType == DispatchJobActionType.OVHL ? upgMods.OverhaulWorkScale : upgMods.ServiceWorkScale));
            durationTicks = Math.Max(1, (int)Math.Round(durationTicks * workScale));
            if (travelTicks > 0)
            {
                travelTicks = Math.Max(1, (int)Math.Round(travelTicks * upgMods.TravelTimeScale));
            }
        }

        MajorComponentLogisticsSpec? logisticsSpec = MajorComponentLogisticsCatalog.ResolveForOrder(
            wo.TemplateId, wo.WorkType, wo.TargetSubsystem, weather.SiteAccessMode, explicitHeavyCrane: false);
        bool requiresHeavyCrane = logisticsSpec?.RequiresHeavyCrane ?? false;
        string? majorComponentName = logisticsSpec?.ComponentName ?? wo.MajorComponentName;
        if (logisticsSpec is not null)
        {
            int rawLeadMin = expeditedFreight ? logisticsSpec.ExpeditedDeliveryMinutes : logisticsSpec.NormalDeliveryMinutes;
            int leadMin = Math.Max(0, (int)Math.Round(rawLeadMin * upgMods.PartsDeliveryScale));
            shipments.Add(new PartsShipmentRecord(
                ShipmentId: $"SHP-{wo.WorkOrderId}",
                WorkOrderId: wo.WorkOrderId,
                TargetEntityId: wo.TargetEntityId,
                ComponentName: logisticsSpec.ComponentName,
                DeliveryTicksRemaining: leadMin,
                InitialDeliveryTicks: leadMin,
                Expedited: expeditedFreight,
                ExpediteFeeUsd: logisticsSpec.ExpediteFeeUsd,
                Arrived: leadMin <= 0));

            if (logisticsSpec.RequiresHeavyCrane)
            {
                int craneMobMin = Math.Max(15, (int)Math.Round(logisticsSpec.CraneMobilizationMinutes * upgMods.CraneMobScale));
                cranes.Add(new CraneBookingRecord(
                    BookingId: $"CRN-{wo.WorkOrderId}",
                    WorkOrderId: wo.WorkOrderId,
                    TargetEntityId: wo.TargetEntityId,
                    AssetLabel: logisticsSpec.CraneAssetLabel,
                    Status: CraneBookingStatus.MOBILIZING,
                    MobilizationTicksRemaining: craneMobMin,
                    DailyStandbyRateUsd: logisticsSpec.DailyStandbyRateUsd,
                    AccruedStandbyFeesUsd: 0.0,
                    IsOffshoreJackUp: weather.SiteAccessMode == SiteAccessMode.OFFSHORE));
            }

            if (leadMin > 0 || logisticsSpec.RequiresHeavyCrane)
            {
                nextStatus = WorkOrderStatus.WAITING_PARTS_OR_CRANE;
                stagingTicks = 0;
                travelTicks = 0;
            }
        }

        orders[idx] = wo with
        {
            Priority = priority,
            SchedulingMode = mode,
            Status = nextStatus,
            RemainingWorkTicks = durationTicks,
            EstimatedCostUsd = finalCost,
            ScheduledLeadDays = scheduledLeadDays,
            ScheduledArrivalTick = scheduledArrivalTick,
            RemainingStagingTicks = stagingTicks,
            RemainingTravelTicks = travelTicks,
            TwoHourHeadsUpSent = false,
            AssignedCrewId = assignedCrewId,
            AssignedCrewName = assignedCrewName,
            AssignedUnitCallsign = string.IsNullOrWhiteSpace(assignedCrewId) ? null : wo.AssignedUnitCallsign,
            RequestedCrewId = nextRequestedCrewId,
            OperatorNotes = nextNotes,
            LotoRequestRaised = wo.LotoRequestRaised || lotoWarningRaised,
            RequiresHeavyCrane = requiresHeavyCrane,
            ExpeditedFreight = expeditedFreight,
            MajorComponentName = majorComponentName,
            UpfrontCostSettled = wo.UpfrontCostSettled || settleUpfrontNow,
            StatusReasonCode = nextStatus == WorkOrderStatus.WAITING_OFFLINE_WINDOW
                ? WorkOrderStatusReason.AWAITING_LOTO_CLEARANCE
                : WorkOrderStatusReason.NONE
        };

        if (settleUpfrontNow)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"wo-upfront-{wo.WorkOrderId}-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: wo.TargetEntityId,
                EventType: "WORK_ORDER_UPFRONT_COST",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                AlarmCode: null,
                Summary: $"{wo.TargetEntityId}: Upfront funds committed for {wo.WorkOrderId} (${finalCost:N0}).",
                Metadata: new Dictionary<string, string>
                {
                    ["workOrderId"] = wo.WorkOrderId,
                    ["templateId"] = wo.TemplateId ?? string.Empty,
                    ["costUsd"] = finalCost.ToString(CultureInfo.InvariantCulture)
                }));
        }

        emitted.Add(new EventEnvelope(
            EventId: $"wo-appr-{wo.WorkOrderId}-t{input.Tick}",
            Tick: input.Tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: wo.TargetEntityId,
            EventType: "WORK_ORDER_APPROVED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "WO-101",
            Summary: $"{wo.TargetEntityId}: Work order {wo.WorkOrderId} ({wo.DisplayTitle ?? wo.WorkType.ToString()}) approved and dispatched ({priority}, est. ${finalCost:N0}).",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Work Order Management Console",
                ["workOrderId"] = wo.WorkOrderId,
                ["priority"] = priority.ToString()
            }));

        if (lotoWarningRaised)
        {
            EmitCrewLotoRequestWarning(emitted, input.Tick, wo.WorkOrderId, wo.TargetEntityId, wo.WorkType, wo.TargetSubsystem, wo.LotoScope);
        }
    }

    private static void HandleCancelWorkOrder(
        CommandEnvelope cmd,
        EngineTickInput input,
        SimulationWorldState world,
        IReadOnlyList<TurbineUnitState> turbines,
        IReadOnlyList<ElectricalAssetState> electricalAssets,
        List<WorkOrderRecord> orders,
        List<CrewUnitState> roster,
        List<CraneBookingRecord> cranes,
        List<int> falseDispatchDays,
        List<EventEnvelope> emitted,
        int currentDay,
        ref AuthorityFineNotice? pendingFine,
        ref ConstructionProjectRecord? activeConstruction,
        ref SubstationUpgradeProjectRecord? activeSubstationUpgrade,
        ref BessConstructionProjectRecord? activeBessConstruction)
    {
        string? woId = cmd.Payload.TryGetValue("workOrderId", out var pid) && !string.IsNullOrWhiteSpace(pid)
            ? pid
            : cmd.TargetEntityId;
        if (string.IsNullOrWhiteSpace(woId)) return;

        int idx = orders.FindIndex(o => string.Equals(o.WorkOrderId, woId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return;

        var wo = orders[idx];
        if (wo.Status is WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED)
        {
            return;
        }

        // BL-050: Capital Expansion cancellation (allowed prior to final Electrical Tie-In, cascades to Master + Phases + Crane release).
        if (wo.IsCapitalExpansion)
        {
            string projectId = wo.ExpansionProjectId ?? wo.ParentWorkOrderId ?? wo.WorkOrderId;
            if (activeConstruction is not null && string.Equals(activeConstruction.ProjectId, projectId, StringComparison.OrdinalIgnoreCase))
            {
                if (activeConstruction.Stage == ConstructionStage.ELECTRICAL_TIE_IN)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"wo-exp-cxl-blk-{projectId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: activeConstruction.TurbineId,
                        EventType: "WORK_ORDER_CANCEL_REJECTED",
                        Severity: AlarmSeverity.ADVISORY,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "WO-202",
                        Summary: $"{activeConstruction.TurbineId}: Cancellation rejected for capital build {projectId}. Electrical Tie-In (Phase 4/4) in progress."));
                    return;
                }

                double demobFeeUsd = Math.Round(activeConstruction.CapexUsd * 0.10, 2);
                string tid = activeConstruction.TurbineId;
                for (int ci = 0; ci < cranes.Count; ci++)
                {
                    if (string.Equals(cranes[ci].WorkOrderId, projectId, StringComparison.OrdinalIgnoreCase))
                    {
                        cranes[ci] = cranes[ci] with { Status = CraneBookingStatus.RELEASED, MobilizationTicksRemaining = 0 };
                    }
                }
                for (int oi = 0; oi < orders.Count; oi++)
                {
                    var o = orders[oi];
                    if (o.IsCapitalExpansion
                        && string.Equals(o.ExpansionProjectId ?? o.ParentWorkOrderId ?? o.WorkOrderId, projectId, StringComparison.OrdinalIgnoreCase)
                        && o.Status != WorkOrderStatus.COMPLETED)
                    {
                        orders[oi] = o with { Status = WorkOrderStatus.CANCELLED, RemainingWorkTicks = 0, GateBlockedReason = "Cancelled by operator" };
                    }
                }

                activeConstruction = null;
                emitted.Add(new EventEnvelope(
                    EventId: $"wo-exp-cxl-{projectId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: tid,
                    EventType: "WORK_ORDER_CANCELLED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "WO-106",
                    Summary: $"{tid}: Capital construction project {projectId} cancelled prior to Electrical Tie-In. Demobilization fee ${demobFeeUsd:N0} applied, crane released.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Capital Expansion & Construction Desk",
                        ["workOrderId"] = projectId,
                        ["costUsd"] = demobFeeUsd.ToString("F2", CultureInfo.InvariantCulture)
                    }));
                return;
            }

            if (activeSubstationUpgrade is not null && string.Equals(activeSubstationUpgrade.UpgradeId, projectId, StringComparison.OrdinalIgnoreCase))
            {
                var subAsset = electricalAssets.FirstOrDefault(a => string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase));
                bool tieInStarted = subAsset is not null && !subAsset.BreakerClosed && subAsset.LotoLocked && activeSubstationUpgrade.TicksRemaining < 5;
                if (tieInStarted)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"wo-sub-cxl-blk-{projectId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: "SUB-001",
                        EventType: "WORK_ORDER_CANCEL_REJECTED",
                        Severity: AlarmSeverity.ADVISORY,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "WO-202",
                        Summary: $"SUB-001: Cancellation rejected for Substation Tier {activeSubstationUpgrade.TargetTier} upgrade. Transformer tie-in in progress."));
                    return;
                }

                double demobFeeUsd = Math.Round(activeSubstationUpgrade.CapexUsd * 0.10, 2);
                for (int oi = 0; oi < orders.Count; oi++)
                {
                    var o = orders[oi];
                    if (o.IsCapitalExpansion
                        && string.Equals(o.ExpansionProjectId ?? o.ParentWorkOrderId ?? o.WorkOrderId, projectId, StringComparison.OrdinalIgnoreCase)
                        && o.Status != WorkOrderStatus.COMPLETED)
                    {
                        orders[oi] = o with { Status = WorkOrderStatus.CANCELLED, RemainingWorkTicks = 0, GateBlockedReason = "Cancelled by operator" };
                    }
                }

                activeSubstationUpgrade = null;
                emitted.Add(new EventEnvelope(
                    EventId: $"wo-sub-cxl-{projectId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: "SUB-001",
                    EventType: "WORK_ORDER_CANCELLED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "WO-106",
                    Summary: $"SUB-001: Substation upgrade project {projectId} cancelled prior to tie-in. Demobilization fee ${demobFeeUsd:N0} applied.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Capital Expansion & Construction Desk",
                        ["workOrderId"] = projectId,
                        ["costUsd"] = demobFeeUsd.ToString("F2", CultureInfo.InvariantCulture)
                    }));
                return;
            }

            if (activeBessConstruction is not null && string.Equals(activeBessConstruction.ProjectId, projectId, StringComparison.OrdinalIgnoreCase))
            {
                bool installWellUnderway = activeBessConstruction.TicksRemaining < (activeBessConstruction.TotalTicks / 2);
                if (installWellUnderway)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"wo-bess-cxl-blk-{projectId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: "BES-001",
                        EventType: "WORK_ORDER_CANCEL_REJECTED",
                        Severity: AlarmSeverity.ADVISORY,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "WO-202",
                        Summary: $"BES-001: Cancellation rejected for BESS rack build {activeBessConstruction.TargetRackId}. Commissioning is over 50% complete."));
                    return;
                }

                double demobFeeUsd = Math.Round(activeBessConstruction.CapexUsd * 0.10, 2);
                string rackId = activeBessConstruction.TargetRackId;
                for (int oi = 0; oi < orders.Count; oi++)
                {
                    var o = orders[oi];
                    if (o.IsCapitalExpansion
                        && string.Equals(o.ExpansionProjectId ?? o.ParentWorkOrderId ?? o.WorkOrderId, projectId, StringComparison.OrdinalIgnoreCase)
                        && o.Status != WorkOrderStatus.COMPLETED)
                    {
                        orders[oi] = o with { Status = WorkOrderStatus.CANCELLED, RemainingWorkTicks = 0, GateBlockedReason = "Cancelled by operator" };
                    }
                }

                activeBessConstruction = null;
                emitted.Add(new EventEnvelope(
                    EventId: $"wo-bess-cxl-{projectId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: "BES-001",
                    EventType: "WORK_ORDER_CANCELLED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "WO-106",
                    Summary: $"BES-001: BESS rack construction project {projectId} ({rackId}) cancelled. Demobilization fee ${demobFeeUsd:N0} applied.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Capital Expansion & Construction Desk",
                        ["workOrderId"] = projectId,
                        ["costUsd"] = demobFeeUsd.ToString("F2", CultureInfo.InvariantCulture)
                    }));
                return;
            }
            return;
        }

        // BL-051: Cancelling a Tier-1 Plant-Wide Master Work Order cascades cancellation to all unstarted children.
        if (wo.IsMasterWorkOrder)
        {
            int cancelledChildren = 0;
            for (int oi = 0; oi < orders.Count; oi++)
            {
                var child = orders[oi];
                if (!string.Equals(child.ParentWorkOrderId, wo.WorkOrderId, StringComparison.OrdinalIgnoreCase)) continue;
                if (DispatchPricingPolicy.IsWorkOrderNotYetStarted(child.Status))
                {
                    if (!string.IsNullOrWhiteSpace(child.AssignedCrewId))
                    {
                        ReleaseReservedCrewWithoutFatigue(roster, child.AssignedCrewId);
                    }
                    orders[oi] = child with
                    {
                        Status = WorkOrderStatus.CANCELLED,
                        RemainingWorkTicks = 0,
                        RemainingTravelTicks = 0,
                        StatusReasonCode = WorkOrderStatusReason.CANCELLED_OPERATOR,
                        StatusReasonMetric = null
                    };
                    cancelledChildren++;
                }
            }
            orders[idx] = wo with
            {
                Status = WorkOrderStatus.CANCELLED,
                RemainingWorkTicks = 0,
                RemainingTravelTicks = 0,
                StatusReasonCode = WorkOrderStatusReason.CANCELLED_OPERATOR,
                StatusReasonMetric = null
            };
            emitted.Add(new EventEnvelope(
                EventId: $"wo-mstr-cxl-{wo.WorkOrderId}-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: wo.TargetEntityId,
                EventType: "WORK_ORDER_CANCELLED",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "WO-106",
                Summary: $"SITE-WIDE: Master work order {wo.WorkOrderId} cancelled ({cancelledChildren} unstarted child ticket(s) cancelled)."));
            return;
        }

        if (IsNonRecallableSecurityOrder(wo.TemplateId)
            && wo.Status is WorkOrderStatus.STAGING or WorkOrderStatus.EN_ROUTE_STAGING or WorkOrderStatus.QUEUED or WorkOrderStatus.LOTO_ISOLATION or WorkOrderStatus.IN_PROGRESS)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"wo-sentry-norecall-{wo.WorkOrderId}-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: wo.TargetEntityId,
                EventType: "WORK_ORDER_CANCEL_REJECTED",
                Severity: AlarmSeverity.ADVISORY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "WO-202",
                Summary: $"{wo.TargetEntityId}: Recall blocked for active Security Sentry ({wo.WorkOrderId}). {wo.RemainingWorkTicks} min remaining.",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = "Site Security Operations & Dispatch Control",
                    ["workOrderId"] = wo.WorkOrderId
                }));
            return;
        }

        if (wo.ResourceType == DispatchResourceType.EMERGENCY_SERVICES)
        {
            // Emergency 911 stand-down is ALWAYS free regardless of status, but needless-dispatch penalty tracking remains active!
            var targetTurbine = turbines.FirstOrDefault(t => string.Equals(t.TurbineId, wo.TargetEntityId, StringComparison.OrdinalIgnoreCase));
            var targetElec = ResolveElectricalAssetForTarget(electricalAssets, wo.TargetEntityId);
            bool qualifying = HasQualifyingEmergency(wo, world, targetTurbine, targetElec, orders);

            orders[idx] = wo with
            {
                Status = WorkOrderStatus.CANCELLED,
                RemainingWorkTicks = 0,
                RemainingTravelTicks = 0,
                StatusReasonCode = WorkOrderStatusReason.CANCELLED_OPERATOR,
                StatusReasonMetric = null
            };

            if (!string.IsNullOrWhiteSpace(wo.AssignedCrewId))
            {
                ReleaseReservedCrewWithoutFatigue(roster, wo.AssignedCrewId);
            }

            emitted.Add(new EventEnvelope(
                EventId: $"wo-standdown-{wo.WorkOrderId}-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: wo.TargetEntityId,
                EventType: "WORK_ORDER_CANCELLED",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "WO-106",
                Summary: $"{wo.TargetEntityId}: Emergency Services stand-down issued for {wo.AssignedCrewName ?? wo.EmergencyAgency.ToString()} ({wo.WorkOrderId}). Stand-down fee: $0.",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = "Emergency Response Command (Stand-Down)",
                    ["workOrderId"] = wo.WorkOrderId,
                    ["costUsd"] = "0"
                }));

            if (!qualifying)
            {
                HandleFalseEmergencyDispatch(wo, input.Tick, currentDay, falseDispatchDays, emitted, ref pendingFine);
            }
            return;
        }

        // Plant Workforce / External Contractor: only cancellable before LOTO_ISOLATION / IN_PROGRESS.
        if (!DispatchPricingPolicy.IsWorkOrderNotYetStarted(wo.Status))
        {
            return;
        }

        double cancelFeeUsd = DispatchPricingPolicy.ComputeCancellationFeeUsd(wo);
        double refundUsd = 0.0;
        double emittedCancelCostUsd = cancelFeeUsd;
        if (wo.UpfrontCostSettled && wo.EstimatedCostUsd > 0.0)
        {
            emittedCancelCostUsd = 0.0;
            bool beforeWork = wo.Status is not (WorkOrderStatus.IN_PROGRESS or WorkOrderStatus.DEMOBILIZING or WorkOrderStatus.RETURNING);
            if (beforeWork)
            {
                refundUsd = Math.Max(0.0, Math.Round(wo.EstimatedCostUsd - cancelFeeUsd, 2));
            }
        }
        orders[idx] = wo with
        {
            Status = WorkOrderStatus.CANCELLED,
            RemainingWorkTicks = 0,
            RemainingTravelTicks = 0,
            StatusReasonCode = WorkOrderStatusReason.CANCELLED_OPERATOR,
            StatusReasonMetric = null
        };

        if (!string.IsNullOrWhiteSpace(wo.AssignedCrewId))
        {
            ReleaseReservedCrewWithoutFatigue(roster, wo.AssignedCrewId);
        }

        if (refundUsd > 0.0)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"wo-refund-{wo.WorkOrderId}-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: wo.TargetEntityId,
                EventType: "WORK_ORDER_UPFRONT_REFUND",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                AlarmCode: null,
                Summary: $"{wo.TargetEntityId}: Refunded ${refundUsd:N0} for cancelled upfront-funded work order {wo.WorkOrderId}.",
                Metadata: new Dictionary<string, string>
                {
                    ["workOrderId"] = wo.WorkOrderId,
                    ["refundUsd"] = refundUsd.ToString(CultureInfo.InvariantCulture)
                }));
        }

        string feeText = wo.UpfrontCostSettled && refundUsd > 0.0
            ? (cancelFeeUsd > 0.0
                ? $"Refunded ${refundUsd:N0} (10% staging mobilization fee withheld: ${cancelFeeUsd:N0})."
                : $"Refunded ${refundUsd:N0} in full.")
            : (cancelFeeUsd > 0.0
                ? $"10% staging mobilization fee applied (${cancelFeeUsd:N0})."
                : "Cancelled free of charge ($0).");

        emitted.Add(new EventEnvelope(
            EventId: $"wo-cancel-{wo.WorkOrderId}-t{input.Tick}",
            Tick: input.Tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: wo.TargetEntityId,
            EventType: "WORK_ORDER_CANCELLED",
            Severity: cancelFeeUsd > 0.0 ? AlarmSeverity.ADVISORY : AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "WO-106",
            Summary: $"{wo.TargetEntityId}: Work order {wo.WorkOrderId} cancelled ({wo.DisplayTitle ?? wo.WorkType.ToString()}). {feeText}",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Work Order Management Console",
                ["workOrderId"] = wo.WorkOrderId,
                ["costUsd"] = emittedCancelCostUsd.ToString(CultureInfo.InvariantCulture)
            }));
    }

    private static bool IsUpfrontFundedMaintenanceTemplate(string? templateId) =>
        string.Equals(templateId, "ec-bess-rack-cell-refresh", StringComparison.OrdinalIgnoreCase);

    private static int NextWorkOrderSequence(IReadOnlyList<WorkOrderRecord> orders)
    {
        int maxSeq = 0;
        foreach (var order in orders)
        {
            if (string.IsNullOrWhiteSpace(order.WorkOrderId)) continue;
            int lastDash = order.WorkOrderId.LastIndexOf('-');
            if (lastDash >= 0 && lastDash + 1 < order.WorkOrderId.Length
                && int.TryParse(order.WorkOrderId[(lastDash + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int seq)
                && seq > maxSeq)
            {
                maxSeq = seq;
            }
        }
        return Math.Max(orders.Count, maxSeq) + 1;
    }

    private static string GenerateWorkOrderId(
        string typeCode,
        string roleCode,
        string targetEntityId,
        IReadOnlyList<WorkOrderRecord> existingOrders,
        ref int orderIndex)
    {
        string typeToken = string.IsNullOrWhiteSpace(typeCode) ? "MNT" : typeCode.Trim().ToUpperInvariant();
        string roleToken = string.IsNullOrWhiteSpace(roleCode) ? "TASK" : roleCode.Trim().ToUpperInvariant();
        string locToken = string.IsNullOrWhiteSpace(targetEntityId) ? "PLT-000" : targetEntityId.Trim().ToUpperInvariant();

        string candidate;
        do
        {
            candidate = $"{typeToken}-{roleToken}-{locToken}-{orderIndex:D3}";
            orderIndex++;
        }
        while (existingOrders.Any(o => string.Equals(o.WorkOrderId, candidate, StringComparison.OrdinalIgnoreCase)));

        return candidate;
    }

    private static (string TypeCode, string RoleCode) ResolveWorkOrderCodes(
        DispatchOrderTemplate? template,
        WorkOrderType workType,
        WorkOrderSubsystem subsystem,
        EmergencyAgencyType agency,
        EmergencyUnitRole role)
    {
        if (template is not null)
        {
            return (template.EffectiveWorkOrderTypeCode, template.EffectiveWorkOrderRoleCode);
        }

        if (agency != EmergencyAgencyType.NONE)
        {
            return agency switch
            {
                EmergencyAgencyType.POLICE => ("POL", role switch
                {
                    EmergencyUnitRole.POLICE_K9 => "KNIN",
                    EmergencyUnitRole.POLICE_INVESTIGATIVE => "INVS",
                    _ => "SQUD"
                }),
                EmergencyAgencyType.FIRE => ("FIR", role switch
                {
                    EmergencyUnitRole.FIRE_WILDFIRE_TRUCK => "BRSH",
                    EmergencyUnitRole.FIRE_LADDER_COMPANY => "LADR",
                    EmergencyUnitRole.FIRE_HIGH_RISE_AERIAL => "AERI",
                    _ => "PUMP"
                }),
                EmergencyAgencyType.EMS => ("EMS", "AMBL"),
                EmergencyAgencyType.SAR => ("SAR", role switch
                {
                    EmergencyUnitRole.SAR_AERIAL_HELICOPTER => "HELI",
                    _ => "HARN"
                }),
                _ => ("EMS", "AMBL")
            };
        }

        return workType switch
        {
            WorkOrderType.ROUTINE_COMPLIANCE => ("INS", "COMP"),
            WorkOrderType.EMERGENCY_SAFETY_INSPECTION => ("INS", "SAFE"),
            WorkOrderType.LONGEVITY_INSPECTION => ("INS", "LNGV"),
            WorkOrderType.MAJOR_COMPONENT_SWAP => ("HMC", "SWAP"),
            WorkOrderType.PREVENTIVE => ("MNT", "PREV"),
            WorkOrderType.EMERGENCY_RESCUE_RESPONSE => ("EMS", "AMBL"),
            _ => ("MNT", subsystem switch
            {
                WorkOrderSubsystem.DRIVETRAIN_GEARBOX => "GEAR",
                WorkOrderSubsystem.ROTOR_BLADES_PITCH => "PTCH",
                WorkOrderSubsystem.GENERATOR_STATOR => "GENR",
                WorkOrderSubsystem.BRAKING_SPEED => "BRAK",
                WorkOrderSubsystem.NACELLE_HOUSING_SEAL => "SEAL",
                WorkOrderSubsystem.CONVERTER_ELECTRICAL => "CONV",
                WorkOrderSubsystem.CMS_ANCILLARY => "SENS",
                WorkOrderSubsystem.MV_FEEDER_SUBSTATION => "SUBS",
                WorkOrderSubsystem.BESS_PCS => "BESS",
                WorkOrderSubsystem.CIVIL_ROAD_PAD => "ROAD",
                _ => "YAWN"
            })
        };
    }

    private static string FormatInspectionKind(RoutineInspectionKind? kind) => kind switch
    {
        RoutineInspectionKind.SAFETY_INSPECTION => "Safety Inspection",
        RoutineInspectionKind.GROUNDS_INSPECTION => "Grounds Inspection",
        _ => "Compliance Inspection"
    };

    private static void HandleExpediteWorkOrder(
        CommandEnvelope cmd,
        EngineTickInput input,
        List<WorkOrderRecord> orders,
        List<PartsShipmentRecord> shipments,
        List<EventEnvelope> emitted)
    {
        string? woId = cmd.Payload.TryGetValue("workOrderId", out string? pid) && !string.IsNullOrWhiteSpace(pid)
            ? pid
            : cmd.TargetEntityId;
        if (string.IsNullOrWhiteSpace(woId)) return;

        int shipIdx = shipments.FindIndex(s =>
            (string.Equals(s.WorkOrderId, woId, StringComparison.OrdinalIgnoreCase)
             || string.Equals(s.ShipmentId, woId, StringComparison.OrdinalIgnoreCase))
            && !s.Arrived
            && !s.Expedited);
        if (shipIdx < 0) return;

        var ship = shipments[shipIdx];
        int cutTicks = Math.Max(1, ship.DeliveryTicksRemaining / 2);
        shipments[shipIdx] = ship with
        {
            DeliveryTicksRemaining = cutTicks,
            Expedited = true
        };

        int woIdx = orders.FindIndex(o => string.Equals(o.WorkOrderId, ship.WorkOrderId, StringComparison.OrdinalIgnoreCase));
        if (woIdx >= 0)
        {
            orders[woIdx] = orders[woIdx] with { ExpeditedFreight = true };
        }

        emitted.Add(new EventEnvelope(
            EventId: $"log-exp-{ship.ShipmentId}-t{input.Tick}",
            Tick: input.Tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: ship.TargetEntityId,
            EventType: "PARTS_EXPEDITE_FEE",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "LOG-103",
            Summary: $"{ship.TargetEntityId}: Upgraded {ship.ComponentName} ({ship.WorkOrderId}) to expedited freight (+${ship.ExpediteFeeUsd:N0}). Remaining ETA: {cutTicks / 60.0:F1}h.",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Supply-Chain & Crane Logistics Desk",
                ["workOrderId"] = ship.WorkOrderId,
                ["shipmentId"] = ship.ShipmentId,
                ["costUsd"] = ship.ExpediteFeeUsd.ToString(CultureInfo.InvariantCulture)
            }));
    }

    private static void SyncPlantWideMasterWorkOrders(List<WorkOrderRecord> orders)
    {
        bool hasActiveMaster = false;
        for (int i = 0; i < orders.Count; i++)
        {
            var o = orders[i];
            if (o.IsMasterWorkOrder && !o.IsCapitalExpansion && o.Status is not (WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED))
            {
                hasActiveMaster = true;
                break;
            }
        }
        if (!hasActiveMaster)
        {
            return;
        }

        for (int i = 0; i < orders.Count; i++)
        {
            var master = orders[i];
            if (!master.IsMasterWorkOrder || master.IsCapitalExpansion || master.Status is WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED)
            {
                continue;
            }

            int childCount = 0;
            int doneCount = 0;
            int cancelledCount = 0;
            int failedCount = 0;
            int remainingTicks = 0;
            int waitingOfflineCount = 0;
            int waitingWeatherCount = 0;
            bool anyInProgress = false;
            bool anyDemob = false;
            bool anyReturning = false;
            bool anyEmergencyHold = false;
            bool anyEnRoute = false;
            bool anyStaging = false;
            bool anyScheduled = false;

            for (int j = 0; j < orders.Count; j++)
            {
                var c = orders[j];
                if (!string.Equals(c.ParentWorkOrderId, master.WorkOrderId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                childCount++;
                switch (c.Status)
                {
                    case WorkOrderStatus.COMPLETED:
                        doneCount++;
                        break;
                    case WorkOrderStatus.CANCELLED:
                        cancelledCount++;
                        break;
                    case WorkOrderStatus.ABORTED_FAILED:
                        failedCount++;
                        break;
                    default:
                        remainingTicks += c.RemainingWorkTicks + c.RemainingStagingTicks + c.RemainingTravelTicks + c.RemainingDemobTicks + c.RemainingReturnTicks;
                        switch (c.Status)
                        {
                            case WorkOrderStatus.IN_PROGRESS: anyInProgress = true; break;
                            case WorkOrderStatus.DEMOBILIZING: anyDemob = true; break;
                            case WorkOrderStatus.RETURNING: anyReturning = true; break;
                            case WorkOrderStatus.EMERGENCY_HOLD: anyEmergencyHold = true; break;
                            case WorkOrderStatus.WAITING_OFFLINE_WINDOW: waitingOfflineCount++; break;
                            case WorkOrderStatus.WAITING_WEATHER_GATE: waitingWeatherCount++; break;
                            case WorkOrderStatus.EN_ROUTE_STAGING: anyEnRoute = true; break;
                            case WorkOrderStatus.STAGING: anyStaging = true; break;
                            case WorkOrderStatus.SCHEDULED: anyScheduled = true; break;
                        }
                        break;
                }
            }

            if (childCount == 0) continue;

            WorkOrderStatus nextStatus;
            string? blocker = null;
            if (doneCount == childCount)
            {
                nextStatus = WorkOrderStatus.COMPLETED;
            }
            else if (doneCount + cancelledCount + failedCount == childCount)
            {
                nextStatus = failedCount > 0 ? WorkOrderStatus.ABORTED_FAILED : WorkOrderStatus.CANCELLED;
            }
            else if (anyInProgress)
            {
                nextStatus = WorkOrderStatus.IN_PROGRESS;
            }
            else if (anyDemob)
            {
                nextStatus = WorkOrderStatus.DEMOBILIZING;
            }
            else if (anyReturning)
            {
                nextStatus = WorkOrderStatus.RETURNING;
            }
            else if (anyEmergencyHold)
            {
                nextStatus = WorkOrderStatus.EMERGENCY_HOLD;
            }
            else if (waitingOfflineCount > 0)
            {
                nextStatus = WorkOrderStatus.WAITING_OFFLINE_WINDOW;
                blocker = $"One or more child work orders are waiting on LOTO safety clearance ({waitingOfflineCount} ticket(s)).";
            }
            else if (waitingWeatherCount > 0)
            {
                nextStatus = WorkOrderStatus.WAITING_WEATHER_GATE;
                blocker = $"One or more child work orders are holding for weather or site gates ({waitingWeatherCount} ticket(s)).";
            }
            else if (anyEnRoute)
            {
                nextStatus = WorkOrderStatus.EN_ROUTE_STAGING;
            }
            else if (anyStaging)
            {
                nextStatus = WorkOrderStatus.STAGING;
            }
            else if (anyScheduled)
            {
                nextStatus = WorkOrderStatus.SCHEDULED;
            }
            else
            {
                nextStatus = WorkOrderStatus.QUEUED;
            }

            string baseTitle = master.DisplayTitle ?? "Plant-Wide Master Order";
            int progressIdx = baseTitle.IndexOf(" [", StringComparison.Ordinal);
            if (progressIdx > 0) baseTitle = baseTitle[..progressIdx];

            orders[i] = master with
            {
                Status = nextStatus,
                RemainingWorkTicks = remainingTicks,
                DisplayTitle = $"{baseTitle} [{doneCount}/{childCount} Done]",
                GateBlockedReason = blocker
            };
        }
    }

    private static void ClassifyActiveWorkOrderStatusReasons(
        List<WorkOrderRecord> orders,
        SimulationWorldState world,
        IReadOnlyList<TurbineUnitState> turbines,
        IReadOnlyList<ElectricalAssetState> electricalAssets,
        List<CrewUnitState> roster,
        List<PartsShipmentRecord> shipments,
        List<CraneBookingRecord> cranes,
        bool clearWeather,
        bool otherWarningOrCriticalActive,
        bool plantEmergencyActive,
        int plantEmergencyHoldMinutes)
    {
        var weather = world.WeatherSite;
        bool isOffshore = weather.SiteAccessMode == SiteAccessMode.OFFSHORE;
        bool shelterInPlace = weather.SafeSiteSecurity.ShelterInPlaceActive;

        for (int i = 0; i < orders.Count; i++)
        {
            var wo = orders[i];
            if (wo.Status is WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED)
            {
                if (wo.Status == WorkOrderStatus.COMPLETED && wo.StatusReasonCode != WorkOrderStatusReason.NONE)
                {
                    orders[i] = wo with { StatusReasonCode = WorkOrderStatusReason.NONE, StatusReasonMetric = null };
                }
                continue;
            }

            if (wo.Status == WorkOrderStatus.PENDING_APPROVAL)
            {
                if (wo.StatusReasonCode != WorkOrderStatusReason.PENDING_OPERATOR_APPROVAL || wo.StatusReasonMetric is not null)
                {
                    orders[i] = wo with { StatusReasonCode = WorkOrderStatusReason.PENDING_OPERATOR_APPROVAL, StatusReasonMetric = null };
                }
                continue;
            }

            if (wo.Status == WorkOrderStatus.IN_PROGRESS && wo.EmergencyAgency == EmergencyAgencyType.FIRE)
            {
                var fireReason = wo.FireSuppressionCompleted
                    ? WorkOrderStatusReason.FIRE_OVERHAUL_AND_SMOKE_CLEARING
                    : WorkOrderStatusReason.FIRE_ACTIVE_SUPPRESSION;
                if (wo.StatusReasonCode != fireReason || wo.StatusReasonMetric is not null)
                {
                    orders[i] = wo with { StatusReasonCode = fireReason, StatusReasonMetric = null };
                }
                continue;
            }

            if (wo.Status == WorkOrderStatus.WAITING_OFFLINE_WINDOW
                && wo.StatusReasonCode == WorkOrderStatusReason.AWAITING_FIRE_SCENE_RELEASE)
            {
                if (wo.StatusReasonMetric is not null)
                {
                    orders[i] = wo with { StatusReasonMetric = null };
                }
                continue;
            }

            WorkOrderStatusReason reason = WorkOrderStatusReason.NONE;
            string? metric = null;

            // 1. Plant Emergency Shutdown holds, active evacuation returns, and 7-area safety inspection progress (BL-081)
            if (wo.Status == WorkOrderStatus.RETURNING
                && wo.StatusReasonCode is WorkOrderStatusReason.ABORTED_EMERGENCY_EVACUATION
                    or WorkOrderStatusReason.ABORTED_FATIGUE_DAMAGE
                    or WorkOrderStatusReason.FAILED_SAFETY_INSPECTION_HAZARD)
            {
                continue;
            }
            if (IsPlantEmergencySafetyInspection(wo)
                && wo.Status == WorkOrderStatus.IN_PROGRESS
                && wo.StatusReasonCode is WorkOrderStatusReason.SAFETY_INSPECTION_TRAVELING
                    or WorkOrderStatusReason.SAFETY_INSPECTION_INSPECTING)
            {
                continue;
            }
            if (wo.Status == WorkOrderStatus.EMERGENCY_HOLD)
            {
                reason = (wo.ResourceType == DispatchResourceType.EXTERNAL_CONTRACTOR || wo.IsCapitalExpansion)
                    ? WorkOrderStatusReason.CONTRACTOR_SHELTER_IN_PLACE
                    : WorkOrderStatusReason.EMERGENCY_HOLD_AWAITING_RESET;
                orders[i] = wo with { StatusReasonCode = reason, StatusReasonMetric = null };
                continue;
            }
            if (plantEmergencyActive
                && wo.ResourceType != DispatchResourceType.EMERGENCY_SERVICES
                && !wo.IsMasterWorkOrder
                && !(IsPlantEmergencySafetyInspection(wo) && world.PlantBessGrid.PlantEmergencyPhase == PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION))
            {
                reason = WorkOrderStatusReason.EMERGENCY_HOLD_AWAITING_RESET;
                orders[i] = wo with { StatusReasonCode = reason, StatusReasonMetric = null };
                continue;
            }

            // 2. Plant-Wide Master Work Order rollups (non-capital)
            if (wo.IsMasterWorkOrder && !wo.IsCapitalExpansion)
            {
                if (wo.Status == WorkOrderStatus.WAITING_OFFLINE_WINDOW)
                {
                    int n = orders.Count(c => string.Equals(c.ParentWorkOrderId, wo.WorkOrderId, StringComparison.OrdinalIgnoreCase) && c.Status == WorkOrderStatus.WAITING_OFFLINE_WINDOW);
                    reason = WorkOrderStatusReason.MASTER_LOTO_HOLD;
                    metric = Math.Max(1, n).ToString(CultureInfo.InvariantCulture);
                }
                else if (wo.Status == WorkOrderStatus.WAITING_WEATHER_GATE)
                {
                    int n = orders.Count(c => string.Equals(c.ParentWorkOrderId, wo.WorkOrderId, StringComparison.OrdinalIgnoreCase) && c.Status == WorkOrderStatus.WAITING_WEATHER_GATE);
                    reason = WorkOrderStatusReason.MASTER_WEATHER_HOLD;
                    metric = Math.Max(1, n).ToString(CultureInfo.InvariantCulture);
                }
                orders[i] = wo with { StatusReasonCode = reason, StatusReasonMetric = metric };
                continue;
            }

            // 3. Capital Expansion Master & Per-Phase Work Orders
            if (wo.IsCapitalExpansion)
            {
                if (wo.Status == WorkOrderStatus.QUEUED && wo.PhaseIndex is int pIdx && pIdx > 1)
                {
                    reason = WorkOrderStatusReason.WAITING_PRIOR_PHASE;
                    metric = $"{pIdx - 1}/{wo.PhaseTotalCount ?? 4}";
                }
                else if (wo.Status == WorkOrderStatus.WAITING_OFFLINE_WINDOW)
                {
                    if (wo.StatusReasonCode is WorkOrderStatusReason.AWAITING_BESS_SAFETY_GATE
                        or WorkOrderStatusReason.AWAITING_BESS_SOC_LIMIT
                        or WorkOrderStatusReason.AWAITING_ADJACENT_LOTO
                        or WorkOrderStatusReason.AWAITING_CORRIDOR_CLEAR
                        or WorkOrderStatusReason.AWAITING_PLANT_OUTAGE
                        or WorkOrderStatusReason.AWAITING_LOTO_CLEARANCE)
                    {
                        reason = wo.StatusReasonCode;
                    }
                    else
                    {
                        // Legacy save fallback for unmigrated in-flight capital expansion records.
                        string g = wo.GateBlockedReason ?? string.Empty;
                        if (g.Contains("SoC", StringComparison.OrdinalIgnoreCase) && g.Contains("LOTO", StringComparison.OrdinalIgnoreCase))
                            reason = WorkOrderStatusReason.AWAITING_BESS_SAFETY_GATE;
                        else if (g.Contains("SoC", StringComparison.OrdinalIgnoreCase))
                            reason = WorkOrderStatusReason.AWAITING_BESS_SOC_LIMIT;
                        else if (g.Contains("adjacent", StringComparison.OrdinalIgnoreCase))
                            reason = WorkOrderStatusReason.AWAITING_ADJACENT_LOTO;
                        else if (g.Contains("corridor", StringComparison.OrdinalIgnoreCase))
                            reason = WorkOrderStatusReason.AWAITING_CORRIDOR_CLEAR;
                        else if (g.Contains("full-plant", StringComparison.OrdinalIgnoreCase) || g.Contains("outage", StringComparison.OrdinalIgnoreCase) || g.Contains("de-energiz", StringComparison.OrdinalIgnoreCase))
                            reason = WorkOrderStatusReason.AWAITING_PLANT_OUTAGE;
                        else
                            reason = WorkOrderStatusReason.AWAITING_LOTO_CLEARANCE;
                    }
                }
                else if (wo.Status == WorkOrderStatus.WAITING_WEATHER_GATE)
                {
                    reason = isOffshore ? WorkOrderStatusReason.WEATHER_HOLD_SEA_STATE : WorkOrderStatusReason.WEATHER_HOLD_CRANE_WIND;
                    metric = $"{weather.FreeStreamWindSpeedMps:F1} m/s";
                }
                else if (wo.Status == WorkOrderStatus.WAITING_PARTS_OR_CRANE)
                {
                    reason = isOffshore ? WorkOrderStatusReason.WAITING_VESSEL_MOBILIZING : WorkOrderStatusReason.WAITING_CRANE_MOBILIZING;
                }
                orders[i] = wo with { StatusReasonCode = reason, StatusReasonMetric = metric };
                continue;
            }

            // 4. Standard Maintenance / Inspection / Emergency Work Orders
            var targetTurbine = turbines.FirstOrDefault(t => string.Equals(t.TurbineId, wo.TargetEntityId, StringComparison.OrdinalIgnoreCase));
            var targetElec = ResolveElectricalAssetForTarget(electricalAssets, wo.TargetEntityId);
            bool isDeskCall = IsWeatherBureauForecastTemplate(wo.TemplateId);

            if (shelterInPlace
                && wo.ResourceType != DispatchResourceType.EMERGENCY_SERVICES
                && !isDeskCall
                && wo.Status is WorkOrderStatus.QUEUED or WorkOrderStatus.LOTO_ISOLATION or WorkOrderStatus.IN_PROGRESS)
            {
                reason = WorkOrderStatusReason.SECURITY_LOCKDOWN_HOLD;
            }
            else if (wo.Status == WorkOrderStatus.IN_PROGRESS && wo.RequiresHeavyCrane && !weather.CraneMobilizationAllowed)
            {
                reason = isOffshore ? WorkOrderStatusReason.WEATHER_HOLD_SEA_STATE : WorkOrderStatusReason.WEATHER_HOLD_CRANE_WIND;
                metric = $"{weather.FreeStreamWindSpeedMps:F1} m/s";
            }
            else if (wo.Status == WorkOrderStatus.WAITING_OFFLINE_WINDOW)
            {
                if (string.Equals(wo.TemplateId, "ec-bess-rack-cell-refresh", StringComparison.OrdinalIgnoreCase))
                {
                    bool elecLotoOk = targetElec is not null && targetElec.LotoLocked && !targetElec.BreakerClosed;
                    var racks = world.PlantBessGrid.SafeSubstationTelemetry.SafeRacks;
                    bool socOk = racks.All(static r => r.RackSocPct <= BessRackTelemetry.ConstructionMaxSocPct + 0.01);
                    reason = (!socOk && !elecLotoOk)
                        ? WorkOrderStatusReason.AWAITING_BESS_SAFETY_GATE
                        : (!socOk ? WorkOrderStatusReason.AWAITING_BESS_SOC_LIMIT : WorkOrderStatusReason.AWAITING_LOTO_CLEARANCE);
                }
                else if (targetTurbine is not null && targetTurbine.TransitionPhase != TurbineTransitionPhase.NONE)
                {
                    reason = WorkOrderStatusReason.AWAITING_ZERO_ENERGY_STATE;
                }
                else
                {
                    reason = WorkOrderStatusReason.AWAITING_LOTO_CLEARANCE;
                }
            }
            else if (wo.Status == WorkOrderStatus.WAITING_WEATHER_GATE)
            {
                bool iceBlocked = weather.IceThrowExclusionActive
                    && wo.ResourceType != DispatchResourceType.EMERGENCY_SERVICES
                    && targetTurbine is not null
                    && (targetTurbine.SafeTelemetry.RotorRpm > 1.0 || targetTurbine.BladeIceAccumulationPct >= 20.0);

                if (string.Equals(wo.TemplateId, "ec-blade-drone-inspect", StringComparison.OrdinalIgnoreCase))
                {
                    bool windPrecipBlocked = weather.PrecipitationMmph >= 0.5 || weather.FreeStreamWindSpeedMps >= 10.0;
                    bool rotorSpinning = targetTurbine is not null && !targetTurbine.ParkedByOperator && targetTurbine.BreakerClosed;
                    if (windPrecipBlocked)
                    {
                        reason = WorkOrderStatusReason.WEATHER_HOLD_DRONE_LIMIT;
                        metric = $"{weather.FreeStreamWindSpeedMps:F1} m/s";
                    }
                    else if (rotorSpinning)
                    {
                        reason = WorkOrderStatusReason.WAITING_ROTOR_STOPPED;
                    }
                    else
                    {
                        reason = WorkOrderStatusReason.WEATHER_HOLD_DRONE_LIMIT;
                        metric = $"{weather.FreeStreamWindSpeedMps:F1} m/s";
                    }
                }
                else if (string.Equals(wo.TemplateId, "ec-blade-rope-access-repair", StringComparison.OrdinalIgnoreCase))
                {
                    reason = WorkOrderStatusReason.WEATHER_HOLD_ROPE_ACCESS;
                    metric = $"{weather.FreeStreamWindSpeedMps:F1} m/s";
                }
                else if (iceBlocked)
                {
                    reason = WorkOrderStatusReason.HOLD_ICE_THROW_EXCLUSION;
                }
                else if (wo.WorkType == WorkOrderType.ROUTINE_COMPLIANCE && !clearWeather)
                {
                    reason = WorkOrderStatusReason.WEATHER_HOLD_WIND_RAIN;
                    metric = $"{weather.FreeStreamWindSpeedMps:F1} m/s, {weather.PrecipitationMmph:F1} mm/h";
                }
                else if (wo.WorkType == WorkOrderType.ROUTINE_COMPLIANCE && otherWarningOrCriticalActive)
                {
                    reason = WorkOrderStatusReason.HELD_ACTIVE_PLANT_FAULT;
                }
                else
                {
                    reason = WorkOrderStatusReason.WEATHER_HOLD_WIND_RAIN;
                    metric = $"{weather.FreeStreamWindSpeedMps:F1} m/s, {weather.PrecipitationMmph:F1} mm/h";
                }
            }
            else if (wo.Status == WorkOrderStatus.WAITING_PARTS_OR_CRANE)
            {
                var ship = shipments.FirstOrDefault(s => string.Equals(s.WorkOrderId, wo.WorkOrderId, StringComparison.OrdinalIgnoreCase));
                var crane = cranes.FirstOrDefault(c => string.Equals(c.WorkOrderId, wo.WorkOrderId, StringComparison.OrdinalIgnoreCase));
                bool partsReady = ship is null || ship.Arrived;
                bool craneOnSite = !wo.RequiresHeavyCrane || (crane is not null && crane.Status is CraneBookingStatus.READY or CraneBookingStatus.LIFTING);
                if (!partsReady && !craneOnSite)
                {
                    reason = WorkOrderStatusReason.WAITING_PARTS_AND_CRANE;
                    metric = ship?.ComponentName ?? wo.MajorComponentName;
                }
                else if (!partsReady)
                {
                    reason = WorkOrderStatusReason.WAITING_PARTS_SHIPMENT;
                    metric = ship?.ComponentName ?? wo.MajorComponentName;
                }
                else if (!craneOnSite)
                {
                    reason = isOffshore ? WorkOrderStatusReason.WAITING_VESSEL_MOBILIZING : WorkOrderStatusReason.WAITING_CRANE_MOBILIZING;
                }
                else if (wo.RequiresHeavyCrane && !weather.CraneMobilizationAllowed)
                {
                    reason = isOffshore ? WorkOrderStatusReason.WEATHER_HOLD_SEA_STATE : WorkOrderStatusReason.WEATHER_HOLD_CRANE_WIND;
                    metric = $"{weather.FreeStreamWindSpeedMps:F1} m/s";
                }
            }
            else if (wo.Status == WorkOrderStatus.QUEUED && string.IsNullOrWhiteSpace(wo.AssignedCrewId))
            {
                var matchingCrews = roster
                    .Where(c => c.ResourceType == wo.ResourceType && !c.IsRemoteMutualAid && ContractorMatchesSubsystem(c, wo))
                    .ToList();
                var nominalCrews = matchingCrews.Where(static c => c.Status == CrewOperationalStatus.NOMINAL).ToList();
                bool gustWindHeld = matchingCrews.Count > 0
                    && matchingCrews.Any(c => weather.GustWindSpeedMps > c.WeatherWindLimitMps)
                    && nominalCrews.All(c => weather.GustWindSpeedMps > c.WeatherWindLimitMps);
                if (gustWindHeld)
                {
                    reason = WorkOrderStatusReason.WEATHER_HOLD_WIND_GUSTS;
                    metric = $"{weather.GustWindSpeedMps:F1} m/s";
                }
                else if (nominalCrews.Count == 0 && matchingCrews.Count > 0)
                {
                    if (matchingCrews.Any(static c => c.Status is CrewOperationalStatus.WORKING or CrewOperationalStatus.EMERGENCY))
                    {
                        reason = wo.ResourceType == DispatchResourceType.EXTERNAL_CONTRACTOR
                            ? WorkOrderStatusReason.QUEUED_CONTRACTORS_BUSY
                            : WorkOrderStatusReason.QUEUED_CREWS_BUSY;
                    }
                    else if (matchingCrews.Any(static c => c.Status is CrewOperationalStatus.CREW_REST or CrewOperationalStatus.FATIGUED))
                    {
                        reason = WorkOrderStatusReason.QUEUED_CREWS_RESTING;
                    }
                    else
                    {
                        reason = WorkOrderStatusReason.QUEUED_CREW_UNAVAILABLE;
                    }
                }
            }

            if (wo.StatusReasonCode != reason || !string.Equals(wo.StatusReasonMetric, metric, StringComparison.Ordinal))
            {
                orders[i] = wo with { StatusReasonCode = reason, StatusReasonMetric = metric };
            }
        }
    }

    private static bool IsBladeContractorWeatherBlocked(
        WorkOrderRecord wo,
        WeatherSiteState weather,
        TurbineUnitState? targetTurbine)
    {
        if (string.Equals(wo.TemplateId, "ec-blade-drone-inspect", StringComparison.OrdinalIgnoreCase))
        {
            bool turbineSpinning = targetTurbine is not null && !targetTurbine.ParkedByOperator && targetTurbine.BreakerClosed;
            return weather.PrecipitationMmph >= 0.5 || weather.FreeStreamWindSpeedMps >= 10.0 || turbineSpinning;
        }

        if (string.Equals(wo.TemplateId, "ec-blade-rope-access-repair", StringComparison.OrdinalIgnoreCase))
        {
            return weather.PrecipitationMmph >= 0.5 || weather.FreeStreamWindSpeedMps >= 8.0;
        }

        return false;
    }
}
