using System.Globalization;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.WorkFleetEmergency;

public sealed partial class WorkFleetEmergencyEngine
{
    private void IngestDispatchCommand(
        CommandEnvelope cmd,
        EngineTickInput input,
        WeatherSiteState weather,
        IReadOnlyList<TurbineUnitState> turbines,
        IReadOnlyList<ElectricalAssetState> electricalAssets,
        List<WorkOrderRecord> orders,
        List<CrewUnitState> roster,
        List<PartsShipmentRecord> shipments,
        List<CraneBookingRecord> cranes,
        List<EventEnvelope> emitted,
        int currentDay,
        int stepMinutes,
        bool clearWeather,
        bool otherWarningOrCriticalActive,
        ref int orderIndex,
        ref double fatigueDelta)
    {
        string rawTargetId = cmd.TargetEntityId!.Trim();
        cmd.Payload.TryGetValue("templateId", out string? templateId);
        var template = DispatchCatalog.FindTemplate(templateId, _catalog);

        bool requestedExt04Early = cmd.Payload.TryGetValue("requestedCrewId", out string? rawReqCrewPre)
            && CrewExperiencePolicy.IsContractWindTech(rawReqCrewPre?.Trim());
        DispatchResponderGroup? parsedEarlyResponder = cmd.Payload.TryGetValue("responderGroup", out var rawGrpEarly)
            && Enum.TryParse<DispatchResponderGroup>(rawGrpEarly, true, out var earlyGrp)
            ? earlyGrp
            : null;
        if ((requestedExt04Early
                || (parsedEarlyResponder == DispatchResponderGroup.EXTERNAL_CONTRACTOR
                    && template is { ResourceType: DispatchResourceType.PLANT_WORKFORCE }))
            && !CrewExperiencePolicy.CanContractWindTechHandleTemplate(template))
        {
            emitted.Add(new EventEnvelope(
                EventId: $"wo-ext04-lockout-{rawTargetId.ToLowerInvariant()}-{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: rawTargetId.ToUpperInvariant(),
                EventType: "WORK_ORDER_REJECTED",
                Severity: AlarmSeverity.ADVISORY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "WO-202",
                Summary: $"{rawTargetId.ToUpperInvariant()}: Dispatch '{template?.DisplayName ?? templateId}' rejected. EXT-04 Wind Technician Contractor is not authorized for this work order template."));
            return;
        }

        // BL-114: Multi-day sequential shift Master/Child WOs for Gearbox & Generator Bearing Overhauls/Swaps.
        int multiDayShifts = templateId?.ToLowerInvariant() switch
        {
            "pw-gearbox-bearing-overhaul" => 4,
            "ec-gearbox-bearing-overhaul" => 3,
            "pw-generator-bearing-swap" => 3,
            "ec-generator-bearing-swap" => 2,
            _ => 0
        };
        if (multiDayShifts > 0 && template is not null && !cmd.Payload.ContainsKey("parentWorkOrderId"))
        {
            var tgt = turbines.FirstOrDefault(t => string.Equals(t.TurbineId, rawTargetId, StringComparison.OrdinalIgnoreCase));
            if (tgt is not null
                && template.MappedSubsystem == WorkOrderSubsystem.DRIVETRAIN_GEARBOX
                && tgt.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"wo-dd-rej-{tgt.TurbineId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: tgt.TurbineId,
                    EventType: "WORK_ORDER_REJECTED",
                    Severity: AlarmSeverity.ADVISORY,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "WO-202",
                    Summary: $"{tgt.TurbineId}: Gearbox bearing overhaul rejected. Direct-drive turbine has no gearbox."));
                return;
            }

            string targetCode = string.IsNullOrWhiteSpace(rawTargetId) ? "TUR" : rawTargetId.ToUpperInvariant();
            string masterId = GenerateWorkOrderId(template.EffectiveWorkOrderTypeCode, template.EffectiveWorkOrderRoleCode, targetCode, orders, ref orderIndex);
            var masterPriority = cmd.Payload.TryGetValue("dispatchPriority", out var bPriRaw)
                && Enum.TryParse<DispatchPriority>(bPriRaw, true, out var bPri)
                ? bPri
                : DispatchPriority.NORMAL;
            var masterWo = new WorkOrderRecord(
                WorkOrderId: masterId,
                TargetEntityId: targetCode,
                TargetSubsystem: template.MappedSubsystem,
                WorkType: template.MappedWorkType,
                SchedulingMode: masterPriority == DispatchPriority.EMERGENCY ? WorkSchedulingMode.EMERGENCY_EXPEDITED : WorkSchedulingMode.PLANNED_WINDOW,
                Status: WorkOrderStatus.QUEUED,
                RequiresLoto: template.RequiresLoto,
                RemainingWorkTicks: template.WorkDurationTicks * multiDayShifts,
                EstimatedCostUsd: template.BaseCostUsd,
                ResourceType: template.ResourceType,
                Priority: masterPriority,
                TemplateId: template.TemplateId,
                DisplayTitle: $"{template.DisplayName} [0/{multiDayShifts} Shifts]",
                AssignedCrewName: $"{DispatchOrderTemplate.FormatResponderGroupLabel(template.EffectiveResponderGroup)} ({multiDayShifts} shifts)",
                TargetTier: DispatchTargetTier.ASSET_LOCATION,
                ResponderGroup: template.EffectiveResponderGroup,
                JobActionType: template.EffectiveJobActionType,
                IsMasterWorkOrder: true,
                PhaseTotalCount: multiDayShifts);
            RegisterWorkOrder(orders, emitted, input.Tick, masterWo, sourceLabel: "CMMS Bearing Overhaul Scheduler");

            for (int shift = 1; shift <= multiDayShifts; shift++)
            {
                string childId = $"{masterId}-S{shift}";
                var childWo = new WorkOrderRecord(
                    WorkOrderId: childId,
                    TargetEntityId: targetCode,
                    TargetSubsystem: template.MappedSubsystem,
                    WorkType: template.MappedWorkType,
                    SchedulingMode: masterPriority == DispatchPriority.EMERGENCY ? WorkSchedulingMode.EMERGENCY_EXPEDITED : WorkSchedulingMode.PLANNED_WINDOW,
                    Status: WorkOrderStatus.QUEUED,
                    RequiresLoto: template.RequiresLoto,
                    RemainingWorkTicks: template.WorkDurationTicks,
                    EstimatedCostUsd: Math.Round(template.BaseCostUsd / multiDayShifts, 0),
                    ResourceType: template.ResourceType,
                    Priority: masterPriority,
                    TemplateId: template.TemplateId,
                    DisplayTitle: $"{template.DisplayName} (Shift {shift}/{multiDayShifts})",
                    TargetTier: DispatchTargetTier.ASSET_LOCATION,
                    ResponderGroup: template.EffectiveResponderGroup,
                    JobActionType: template.EffectiveJobActionType,
                    ParentWorkOrderId: masterId,
                    PhaseIndex: shift,
                    PhaseTotalCount: multiDayShifts,
                    GateBlockedReason: shift > 1 ? $"Waiting for Shift {shift - 1}/{multiDayShifts} completion." : null);
                RegisterWorkOrder(orders, emitted, input.Tick, childWo, sourceLabel: "CMMS Bearing Overhaul Scheduler");
            }
            return;
        }

        // BL-051: Tier-1 Plant-Wide tickets ALWAYS expand into a live Master Work Order + linked child tickets for every unit/zone!
        if (template is not null
            && !string.IsNullOrWhiteSpace(template.PlantWideChildTemplateId)
            && !cmd.Payload.ContainsKey("parentWorkOrderId"))
        {
            var childTargets = ResolvePlantWideChildTargets(template, weather.SiteAccessMode, turbines, input.ReadOnlyWorld.PlantBessGrid);
            if (string.Equals(template.TemplateId, "pw-fleet-gearbox-oil-change", StringComparison.OrdinalIgnoreCase))
            {
                childTargets = childTargets
                    .Where(id => turbines.Any(t => string.Equals(t.TurbineId, id, StringComparison.OrdinalIgnoreCase) && t.Archetype != DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS))
                    .ToList();
            }
            if (childTargets.Count == 0)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"wo-pw-empty-{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: "SITE-WIDE",
                    EventType: "WORK_ORDER_REJECTED",
                    Severity: AlarmSeverity.ADVISORY,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "WO-202",
                    Summary: $"SITE-WIDE: Dispatch '{template.DisplayName}' rejected. No commissioned target units on site."));
                return;
            }

            string masterId = GenerateWorkOrderId(template.EffectiveWorkOrderTypeCode, template.EffectiveWorkOrderRoleCode, "SITE", orders, ref orderIndex);
            var masterPriority = cmd.Payload.TryGetValue("dispatchPriority", out var mPriRaw)
                && Enum.TryParse<DispatchPriority>(mPriRaw, true, out var mPri)
                ? mPri
                : DispatchPriority.SCHEDULE;

            var masterWo = new WorkOrderRecord(
                WorkOrderId: masterId,
                TargetEntityId: "SITE-WIDE",
                TargetSubsystem: template.MappedSubsystem,
                WorkType: template.MappedWorkType,
                SchedulingMode: masterPriority == DispatchPriority.EMERGENCY ? WorkSchedulingMode.EMERGENCY_EXPEDITED : WorkSchedulingMode.PLANNED_WINDOW,
                Status: masterPriority == DispatchPriority.SCHEDULE ? WorkOrderStatus.SCHEDULED : WorkOrderStatus.QUEUED,
                RequiresLoto: template.RequiresLoto,
                RemainingWorkTicks: template.WorkDurationTicks * childTargets.Count,
                EstimatedCostUsd: 0.0,
                ResourceType: template.ResourceType,
                Priority: masterPriority,
                TemplateId: template.TemplateId,
                DisplayTitle: $"{template.DisplayName} [0/{childTargets.Count} Done]",
                AssignedCrewName: $"{DispatchOrderTemplate.FormatResponderGroupLabel(template.EffectiveResponderGroup)} ({childTargets.Count} tickets)",
                TargetTier: DispatchTargetTier.PLANT_WIDE,
                ResponderGroup: template.EffectiveResponderGroup,
                JobActionType: template.EffectiveJobActionType,
                IsMasterWorkOrder: true,
                PhaseTotalCount: childTargets.Count);

            RegisterWorkOrder(
                orders,
                emitted,
                input.Tick,
                masterWo,
                sourceLabel: "CMMS Hierarchy Dispatch Console",
                detailSuffix: $" Linked child tickets ({childTargets.Count}): {string.Join(", ", childTargets.Take(6))}{(childTargets.Count > 6 ? ", ..." : string.Empty)}.");

            for (int ci = 0; ci < childTargets.Count; ci++)
            {
                var childPayload = new Dictionary<string, string>(cmd.Payload, StringComparer.OrdinalIgnoreCase)
                {
                    ["templateId"] = template.PlantWideChildTemplateId!,
                    ["parentWorkOrderId"] = masterId,
                    ["targetTier"] = nameof(DispatchTargetTier.ASSET_LOCATION),
                    ["responderGroup"] = template.EffectiveResponderGroup.ToString(),
                    ["jobActionType"] = template.EffectiveJobActionType.ToString()
                };
                var childCmd = cmd with
                {
                    CommandId = $"{cmd.CommandId}-c{ci + 1}",
                    TargetEntityId = childTargets[ci],
                    Payload = childPayload
                };
                IngestDispatchCommand(
                    childCmd, input, weather, turbines, electricalAssets, orders, roster, shipments, cranes,
                    emitted, currentDay, stepMinutes, clearWeather, otherWarningOrCriticalActive, ref orderIndex, ref fatigueDelta);
            }
            return;
        }

        var plantGrid = input.ReadOnlyWorld.PlantBessGrid;
        var bessRacks = plantGrid.SafeSubstationTelemetry.SafeRacks;
        var location = DispatchCatalog.FindLocation(rawTargetId, turbines, _catalog, weather.SiteAccessMode, bessRacks, plantGrid);
        string targetId = location?.LocationId ?? rawTargetId.ToUpperInvariant();

        if (!string.Equals(targetId, "SITE-WIDE", StringComparison.OrdinalIgnoreCase)
            && !DispatchCatalog.IsElectricalLocationCommissioned(rawTargetId, plantGrid))
        {
            emitted.Add(new EventEnvelope(
                EventId: $"wo-unbuilt-{rawTargetId.ToLowerInvariant()}-{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: rawTargetId.ToUpperInvariant(),
                EventType: "WORK_ORDER_REJECTED",
                Severity: AlarmSeverity.ADVISORY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "WO-202",
                Summary: $"{rawTargetId.ToUpperInvariant()}: Dispatch rejected. Target asset is not commissioned on site."));
            return;
        }

        if (template is not null
            && !string.Equals(targetId, "SITE-WIDE", StringComparison.OrdinalIgnoreCase)
            && !template.MatchesLocationId(targetId))
        {
            emitted.Add(new EventEnvelope(
                EventId: $"wo-mismatch-{targetId.ToLowerInvariant()}-{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: targetId,
                EventType: "WORK_ORDER_REJECTED",
                Severity: AlarmSeverity.ADVISORY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "WO-202",
                Summary: $"{targetId}: Dispatch '{template.DisplayName}' is not applicable to this asset."));
            return;
        }

        var resourceType = template?.ResourceType
            ?? (cmd.Payload.TryGetValue("resourceType", out var rawRes) && Enum.TryParse<DispatchResourceType>(rawRes, true, out var parsedRes)
                ? parsedRes
                : (cmd.CommandType == CommandType.DISPATCH_EMERGENCY_SERVICE
                    ? DispatchResourceType.EMERGENCY_SERVICES
                    : DispatchResourceType.PLANT_WORKFORCE));

        bool hasExplicitPriority = cmd.Payload.TryGetValue("dispatchPriority", out string? rawPri)
            && Enum.TryParse<DispatchPriority>(rawPri, true, out var explicitPriority);

        var workType = template?.MappedWorkType
            ?? (cmd.CommandType == CommandType.BOOK_INSPECTION_SERVICE
                ? WorkOrderType.LONGEVITY_INSPECTION
                : (cmd.CommandType == CommandType.DISPATCH_EMERGENCY_SERVICE
                    ? WorkOrderType.EMERGENCY_RESCUE_RESPONSE
                    : (cmd.Payload.TryGetValue("workType", out string? rawType)
                        && Enum.TryParse<WorkOrderType>(rawType, true, out var parsedType)
                        ? parsedType
                        : WorkOrderType.CORRECTIVE)));

        bool isPostIncidentSafety = IsPostIncidentSafetyInspection(templateId, workType);
        bool isContractWindTechDispatch = false;
        if (resourceType == DispatchResourceType.PLANT_WORKFORCE
            && (requestedExt04Early || parsedEarlyResponder == DispatchResponderGroup.EXTERNAL_CONTRACTOR))
        {
            if (isPostIncidentSafety || !CrewExperiencePolicy.CanContractWindTechHandleTemplate(template))
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"wo-ext04-lockout-{targetId.ToLowerInvariant()}-{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: targetId,
                    EventType: "WORK_ORDER_REJECTED",
                    Severity: AlarmSeverity.ADVISORY,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "WO-202",
                    Summary: $"{targetId}: Dispatch '{template?.DisplayName ?? templateId}' rejected. EXT-04 Wind Technician Contractor is not authorized for this work order template."));
                return;
            }

            isContractWindTechDispatch = true;
            resourceType = DispatchResourceType.EXTERNAL_CONTRACTOR;
        }

        var priority = resourceType == DispatchResourceType.EMERGENCY_SERVICES || isPostIncidentSafety
            ? DispatchPriority.EMERGENCY
            : (hasExplicitPriority
                ? (Enum.TryParse<DispatchPriority>(rawPri, true, out var p) ? p : DispatchPriority.NORMAL)
                : (cmd.Payload.TryGetValue("schedulingMode", out var smRaw)
                   && string.Equals(smRaw, nameof(WorkSchedulingMode.EMERGENCY_EXPEDITED), StringComparison.OrdinalIgnoreCase)
                    ? DispatchPriority.EMERGENCY
                    : DispatchPriority.NORMAL));

        var subsystem = template?.MappedSubsystem
            ?? (cmd.Payload.TryGetValue("targetSubsystem", out string? rawSub)
                && Enum.TryParse<WorkOrderSubsystem>(rawSub, true, out var parsedSub)
                ? parsedSub
                : WorkOrderSubsystem.YAW_TOWER_NACELLE);

        var targetTurbine = turbines.FirstOrDefault(t => string.Equals(t.TurbineId, targetId, StringComparison.OrdinalIgnoreCase));
        var targetElec = ResolveElectricalAssetForTarget(electricalAssets, targetId);

        if (isPostIncidentSafety && subsystem == WorkOrderSubsystem.YAW_TOWER_NACELLE && targetTurbine is null)
        {
            subsystem = ElectricalAssetTargetNormalizer.IsBessPowerTarget(targetId)
                ? WorkOrderSubsystem.BESS_PCS
                : (targetElec is not null || location?.Category == SiteLocationCategory.ELECTRICAL_SYSTEM
                    ? WorkOrderSubsystem.MV_FEEDER_SUBSTATION
                    : WorkOrderSubsystem.CIVIL_ROAD_PAD);
        }

        var emergencyAgency = template?.EmergencyAgency
            ?? (cmd.Payload.TryGetValue("emergencyAgency", out var rawAg) && Enum.TryParse<EmergencyAgencyType>(rawAg, true, out var parsedAg)
                ? parsedAg
                : EmergencyAgencyType.NONE);

        var emergencyRole = template?.EmergencyRole
            ?? (cmd.Payload.TryGetValue("emergencyRole", out var rawRole) && Enum.TryParse<EmergencyUnitRole>(rawRole, true, out var parsedRole)
                ? parsedRole
                : EmergencyUnitRole.NONE);

        var mode = priority switch
        {
            DispatchPriority.EMERGENCY => WorkSchedulingMode.EMERGENCY_EXPEDITED,
            DispatchPriority.SCHEDULE => WorkSchedulingMode.SCHEDULED_OFFLINE_WINDOW,
            _ => cmd.Payload.TryGetValue("schedulingMode", out var rawMode) && Enum.TryParse<WorkSchedulingMode>(rawMode, true, out var pm)
                ? pm
                : WorkSchedulingMode.PLANNED_WINDOW
        };

        cmd.Payload.TryGetValue("targetControllerModuleId", out string? earlyTargetControllerId);
        LotoScope lotoScope = LotoScope.NONE;
        bool requiresLoto = false;
        bool templateRequiresLoto = template?.RequiresLoto ?? true;
        bool isStandaloneControllerService = string.Equals(templateId, "pw-ot-controller-service", StringComparison.OrdinalIgnoreCase)
            && (string.Equals(earlyTargetControllerId, PlantControllerIds.SubIdsGw, StringComparison.OrdinalIgnoreCase)
                || string.Equals(earlyTargetControllerId, WeatherControllerIds.Adm1IdsGw, StringComparison.OrdinalIgnoreCase)
                || (location is not null && location.LotoScope == LotoScope.NONE));
        if (templateRequiresLoto && !isStandaloneControllerService && resourceType != DispatchResourceType.EMERGENCY_SERVICES && workType != WorkOrderType.EMERGENCY_RESCUE_RESPONSE)
        {
            if (targetTurbine is not null && WorkOrderPolicy.RequiresTurbineLoto(subsystem, workType))
            {
                requiresLoto = true;
                lotoScope = LotoScope.TURBINE;
            }
            else if (targetElec is not null || location?.LotoScope == LotoScope.ELECTRICAL_ASSET)
            {
                requiresLoto = true;
                lotoScope = LotoScope.ELECTRICAL_ASSET;
            }
        }

        bool isRoutineCompliance = workType == WorkOrderType.ROUTINE_COMPLIANCE;
        bool requiresVehicleExit = template?.RequiresVehicleExit
            ?? (resourceType != DispatchResourceType.EMERGENCY_SERVICES
                && workType != WorkOrderType.EMERGENCY_RESCUE_RESPONSE
                && !IsWeatherBureauForecastTemplate(templateId));
        double stagingDelayMultiplier = template?.EffectiveStagingDelayMultiplier ?? 1.0;

        int baseTicks = template?.WorkDurationTicks ?? workType switch
        {
            WorkOrderType.LONGEVITY_INSPECTION => 4,
            WorkOrderType.PREVENTIVE => 5,
            WorkOrderType.ROUTINE_COMPLIANCE => 5,
            WorkOrderType.EMERGENCY_SAFETY_INSPECTION => 3,
            WorkOrderType.MAJOR_COMPONENT_SWAP => 8,
            WorkOrderType.EMERGENCY_RESCUE_RESPONSE => 5,
            _ => 6
        };
        bool isSentryOrder = string.Equals(templateId, "pw-security-sentry", StringComparison.OrdinalIgnoreCase);
        bool keepFixedDuration = workType is WorkOrderType.ROUTINE_COMPLIANCE or WorkOrderType.EMERGENCY_SAFETY_INSPECTION || isSentryOrder;
        int durationTicks = keepFixedDuration
            ? baseTicks
            : (priority == DispatchPriority.EMERGENCY && resourceType != DispatchResourceType.EMERGENCY_SERVICES
                ? DispatchPricingPolicy.ComputeEffectiveWorkDurationTicks(baseTicks, DispatchPriority.EMERGENCY)
                : baseTicks);

        // Determine scheduled lead days (3–10 days) early so sliding scheduled discount applies accurately.
        int scheduledLeadDays = DispatchPricingPolicy.MinScheduledLeadDays;
        if (cmd.Payload.TryGetValue("scheduledLeadDays", out var rawLeadDays) && int.TryParse(rawLeadDays, out int parsedLeadDays))
        {
            scheduledLeadDays = Math.Clamp(parsedLeadDays, DispatchPricingPolicy.MinScheduledLeadDays, DispatchPricingPolicy.MaxScheduledLeadDays);
        }

        double baseCostForRecord = template?.BaseCostUsd ?? workType switch
        {
            WorkOrderType.LONGEVITY_INSPECTION => 1_125.0,
            WorkOrderType.PREVENTIVE => 1_625.0,
            WorkOrderType.ROUTINE_COMPLIANCE => RoutineComplianceBaseCostUsd,
            WorkOrderType.EMERGENCY_SAFETY_INSPECTION => RoutineComplianceBaseCostUsd * EmergencySafetyMultiplier,
            WorkOrderType.MAJOR_COMPONENT_SWAP => 21_250.0,
            _ => 3_000.0
        };

        // Cost computation: Emergency Services are ALWAYS $0!
        double finalCost;
        string costNote = string.Empty;
        if (resourceType == DispatchResourceType.EMERGENCY_SERVICES)
        {
            finalCost = 0.0;
            costNote = string.Empty;
        }
        else if (isPostIncidentSafety)
        {
            finalCost = 0.0;
            costNote = string.Empty;
        }
        else if (string.Equals(templateId, "ec-bess-rack-cell-refresh", StringComparison.OrdinalIgnoreCase))
        {
            var matchedRack = bessRacks.FirstOrDefault(r => string.Equals(r.RackId, targetId, StringComparison.OrdinalIgnoreCase))
                ?? bessRacks.OrderBy(static r => r.CellHealthPct).FirstOrDefault();
            double initialRackCapex = matchedRack is not null && matchedRack.InitialCapexUsd > 0.0
                ? matchedRack.InitialCapexUsd
                : (_activeMap?.SafeBessExpansionSlots.FirstOrDefault() is { } firstSlot
                    ? ExpansionPricingPolicy.ComputeBessRackCapexUsd(firstSlot, _activeMap)
                    : 1_300_000.0);
            finalCost = ExpansionPricingPolicy.ComputeBessRackCellRefreshCostUsd(initialRackCapex, template?.BaseCostUsd ?? ExpansionPricingPolicy.BessMajorOverhaulFloorUsd);
            costNote = " [Major BESS Overhaul]";
        }
        else if (string.Equals(templateId, "ec-diesel-fuel-delivery", StringComparison.OrdinalIgnoreCase))
        {
            var (gallonsNeeded, bulkTotalUsd) = DispatchPricingPolicy.ComputeDieselRefuelPricing(
                input.ReadOnlyWorld.PlantBessGrid.DieselFuelReservePct,
                input.ReadOnlyWorld.PlantBessGrid.DieselTankCapacityGal,
                priority,
                scheduledLeadDays);
            finalCost = bulkTotalUsd;
            costNote = $" [{gallonsNeeded:N0} gal bulk ULSD @ ${DispatchPricingPolicy.DieselBulkPricePerGallonUsd:F2}/gal]";
        }
        else if (workType == WorkOrderType.ROUTINE_COMPLIANCE)
        {
            bool orderedEarly = targetTurbine is not null
                && targetTurbine.ComplianceRequestRaisedDay is null
                && currentDay < targetTurbine.NextComplianceDueDay;
            finalCost = orderedEarly
                ? Math.Round(RoutineComplianceBaseCostUsd * EarlyRoutineSurchargeMultiplier, 2)
                : RoutineComplianceBaseCostUsd;
            if (orderedEarly) costNote = " [+20% Early Order]";
        }
        else if (isContractWindTechDispatch)
        {
            double contractorMult = _activeMap?.EconomyProfile.ContractorDispatchMultiplier ?? 1.0;
            double contractBase = CrewExperiencePolicy.ComputeContractWindTechJobCostUsd(baseCostForRecord, contractorMult);
            double priMult = priority switch
            {
                DispatchPriority.SCHEDULE => DispatchPricingPolicy.ScheduleCostMultiplier * (1.0 - DispatchPricingPolicy.ComputeLeadTimeAdditionalDiscountPct(scheduledLeadDays)),
                DispatchPriority.EMERGENCY => DispatchPricingPolicy.EmergencyCostMultiplier,
                _ => DispatchPricingPolicy.NormalCostMultiplier
            };
            finalCost = Math.Round(contractBase * priMult, 2);
            costNote = " [EXT-04 Contract Tech III]";
        }
        else if (template is not null && hasExplicitPriority)
        {
            finalCost = DispatchPricingPolicy.ComputeEstimatedCostUsd(template, priority, scheduledLeadDays);
            double extraPct = DispatchPricingPolicy.ComputeLeadTimeAdditionalDiscountPct(scheduledLeadDays);
            costNote = priority switch
            {
                DispatchPriority.SCHEDULE => extraPct > 0.0
                    ? $" [Scheduled -20% + Extra -{extraPct * 100.0:F1}% Lead]"
                    : " [Scheduled -20%]",
                DispatchPriority.EMERGENCY => " [Emergency Premium]",
                _ => string.Empty
            };
        }
        else
        {
            finalCost = priority == DispatchPriority.EMERGENCY ? baseCostForRecord * 1.75 : baseCostForRecord;
        }

        if (priority == DispatchPriority.EMERGENCY && resourceType != DispatchResourceType.EMERGENCY_SERVICES && !isPostIncidentSafety)
        {
            fatigueDelta -= 12.0;
        }

        cmd.Payload.TryGetValue("operatorNotes", out string? operatorNotes);
        cmd.Payload.TryGetValue("targetSensorId", out string? targetSensorId);
        cmd.Payload.TryGetValue("targetControllerModuleId", out string? targetControllerId);
        cmd.Payload.TryGetValue("parentWorkOrderId", out string? requestedParentWorkOrderId);
        cmd.Payload.TryGetValue("linkedChildWorkOrderIds", out string? rawLinkedChildIds);
        string? requestedCrewId = ResolveValidatedRequestedCrewId(resourceType, cmd.Payload, roster, isContractWindTechDispatch: isContractWindTechDispatch);
        DispatchTargetTier targetTier = cmd.Payload.TryGetValue("targetTier", out var rawTier)
            && Enum.TryParse<DispatchTargetTier>(rawTier, true, out var parsedTier)
            ? parsedTier
            : (!string.IsNullOrWhiteSpace(targetSensorId)
                ? DispatchTargetTier.SENSOR
                : (!string.IsNullOrWhiteSpace(targetControllerId)
                    ? DispatchTargetTier.CONTROLLER_SUBSYSTEM
                    : DispatchTargetTier.ASSET_LOCATION));
        DispatchResponderGroup? responderGroup = cmd.Payload.TryGetValue("responderGroup", out var rawGrp)
            && Enum.TryParse<DispatchResponderGroup>(rawGrp, true, out var parsedGrp)
            ? DispatchOrderTemplate.NormalizeResponderGroup(parsedGrp, resourceType)
            : template?.EffectiveResponderGroup;
        DispatchJobActionType? jobActionType = cmd.Payload.TryGetValue("jobActionType", out var rawAct)
            && Enum.TryParse<DispatchJobActionType>(rawAct, true, out var parsedAct)
            ? DispatchOrderTemplate.NormalizeJobAction(parsedAct)
            : template?.EffectiveJobActionType;
        string displayTitle = template?.DisplayName ?? $"{workType} ({subsystem})";
        if (!string.IsNullOrWhiteSpace(targetSensorId) && !displayTitle.Contains(targetSensorId, StringComparison.OrdinalIgnoreCase))
        {
            displayTitle = $"{displayTitle} [{targetSensorId}]";
        }
        else if (!string.IsNullOrWhiteSpace(targetControllerId) && !displayTitle.Contains(targetControllerId, StringComparison.OrdinalIgnoreCase))
        {
            displayTitle = $"{displayTitle} [{targetControllerId}]";
        }
        var (woTypeCode, woRoleCode) = ResolveWorkOrderCodes(template, workType, subsystem, emergencyAgency, emergencyRole);
        string woId = GenerateWorkOrderId(woTypeCode, woRoleCode, targetId, orders, ref orderIndex);

        // Determine lead time / 2-stage staging + travel delay & crew assignment!
        long? scheduledArrivalTick = null;
        int stagingTicks = 0;
        int travelTicks = 0;
        string? assignedCrewId = null;
        string? assignedCrewName = null;
        WorkOrderStatus initialStatus = WorkOrderStatus.QUEUED;
        bool lotoWarningRaised = false;

        if (resourceType == DispatchResourceType.EMERGENCY_SERVICES)
        {
            // Nearest available matching local unit (5-7 min), overflowing to Regional Mutual Aid Pool (20m + 10m/unit)!
            var (chosenCrew, etaMin) = AssignEmergencyServiceUnit(roster, emergencyAgency, emergencyRole, weather, orders, woId, targetId, displayTitle);
            var upgMods = ComputeWorkforceUpgradeModifiers(input.ReadOnlyWorld.PlantBessGrid, weather);
            assignedCrewId = chosenCrew.CrewId;
            assignedCrewName = chosenCrew.DisplayName;
            travelTicks = Math.Max(1, (int)Math.Round(etaMin * upgMods.EmergencyEtaScale));
            initialStatus = WorkOrderStatus.EN_ROUTE_STAGING;
        }
        else if (priority == DispatchPriority.SCHEDULE)
        {
            int leadTicks = scheduledLeadDays * 1440;
            scheduledArrivalTick = input.Tick + leadTicks;
            initialStatus = WorkOrderStatus.SCHEDULED;
        }
        else if (hasExplicitPriority && priority == DispatchPriority.NORMAL)
        {
            if (IsWeatherBureauForecastTemplate(templateId))
            {
                // Control-room phone/AWIPS desk call to local NWS Weather Forecast Office (unaffected by road washouts).
                travelTicks = 5;
                initialStatus = WorkOrderStatus.EN_ROUTE_STAGING;
            }
            else
            {
                bool isRapidSecurity = template is not null && template.NormalPlanningHoursMin == 0 && template.NormalPlanningHoursMax <= 2;
                double plantStamina = resourceType == DispatchResourceType.PLANT_WORKFORCE
                    ? ResolvePlantCrewStaminaForNormalBoost(roster, input.ReadOnlyWorld.WorkEmergency.CrewFatiguePct, requestedCrewId)
                    : 80.0;
                (stagingTicks, travelTicks) = RollStagingAndTravelTicks(
                    resourceType,
                    DispatchPriority.NORMAL,
                    plantStamina,
                    weather.RoadTransitMultiplier,
                    isRapidSecurity,
                    input.Rng,
                    stagingDelayMultiplier);
                if (resourceType == DispatchResourceType.EXTERNAL_CONTRACTOR
                    && OtControllerPolicy.FindState(weather.SafeControllerStates, WeatherControllerIds.Gat1PacsPnl)?.PacsAccessLockdown == true)
                {
                    travelTicks = Math.Max(1, (int)Math.Round(travelTicks * 1.35));
                }
                initialStatus = stagingTicks > 0 ? WorkOrderStatus.STAGING : WorkOrderStatus.EN_ROUTE_STAGING;
            }
        }
        else if (hasExplicitPriority && priority == DispatchPriority.EMERGENCY)
        {
            if (IsWeatherBureauForecastTemplate(templateId))
            {
                travelTicks = 2;
            }
            else
            {
                (stagingTicks, travelTicks) = RollStagingAndTravelTicks(
                    resourceType,
                    DispatchPriority.EMERGENCY,
                    plantStaminaPct: 80.0,
                    weather.RoadTransitMultiplier,
                    isRapidSecurity: false,
                    input.Rng,
                    stagingDelayMultiplier);
                if (resourceType == DispatchResourceType.EXTERNAL_CONTRACTOR
                    && OtControllerPolicy.FindState(weather.SafeControllerStates, WeatherControllerIds.Gat1PacsPnl)?.PacsAccessLockdown == true)
                {
                    travelTicks = Math.Max(1, (int)Math.Round(travelTicks * 1.35));
                }
            }

            WorkOrderStatus activeMobStatus = stagingTicks > 0 ? WorkOrderStatus.STAGING : WorkOrderStatus.EN_ROUTE_STAGING;

            // Emergency maintenance tries a NOMINAL crew first, otherwise preempts a WORKING (non-emergency) crew with abort penalty!
            // Strictly NEVER overrides FATIGUED or UNAVAILABLE crews!
            var tempWo = new WorkOrderRecord(woId, targetId, subsystem, workType, mode, activeMobStatus, requiresLoto, durationTicks, finalCost, resourceType, priority, emergencyAgency, emergencyRole, templateId, displayTitle, null, null, null, travelTicks, false, false, operatorNotes, lotoScope, RemainingStagingTicks: stagingTicks, RequestedCrewId: requestedCrewId, IsContractWindTechDispatch: isContractWindTechDispatch);
            var assigned = TryAssignAvailableCrew(roster, tempWo, weather);
            if (assigned is null)
            {
                assigned = TryPreemptWorkingCrewForEmergency(roster, orders, tempWo, input.Tick, emitted);
            }

            if (assigned is not null)
            {
                assignedCrewId = assigned.CrewId;
                assignedCrewName = assigned.DisplayName;
                initialStatus = activeMobStatus;
            }
            else
            {
                // All compatible crews are FATIGUED, UNAVAILABLE, or already on another EMERGENCY!
                initialStatus = WorkOrderStatus.QUEUED;
                emitted.Add(new EventEnvelope(
                    EventId: $"crew-lockout-{woId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: targetId,
                    EventType: "CREW_FATIGUED_OR_UNAVAILABLE",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "CREW-201",
                    Summary: $"{targetId}: No eligible {resourceType} crew available for EMERGENCY order '{displayTitle}'. Order queued pending crew availability.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Workforce Dispatch & Fatigue Safety Desk",
                        ["workOrderId"] = woId
                    }));
            }
        }
        else
        {
            // Legacy/direct engine call (no explicit dispatchPriority): immediate arrival behavior for backwards compatibility.
            bool readyForCrewEntry = IsLocationLotoReady(
                new WorkOrderRecord(woId, targetId, subsystem, workType, mode, WorkOrderStatus.QUEUED, requiresLoto, durationTicks, finalCost, resourceType, priority, TemplateId: templateId, LotoScope: lotoScope),
                targetTurbine,
                targetElec,
                input.ReadOnlyWorld.PlantBessGrid);

            if (requiresLoto && !readyForCrewEntry)
            {
                initialStatus = WorkOrderStatus.WAITING_OFFLINE_WINDOW;
                lotoWarningRaised = true;
            }
            else if (isRoutineCompliance && (!clearWeather || otherWarningOrCriticalActive))
            {
                initialStatus = WorkOrderStatus.WAITING_WEATHER_GATE;
            }
        }

        // BL-011: Automatic major-component supply-chain shipment & Heavy Crane / Jack-Up Vessel booking
        // for major swaps / heavy-lift templates (preserves instant direct-command legacy test path).
        bool explicitLogistics = cmd.Payload.TryGetValue("enableLogistics", out string? rawEnLog)
            && string.Equals(rawEnLog, "true", StringComparison.OrdinalIgnoreCase);
        bool explicitHeavyCrane = cmd.Payload.TryGetValue("requiresHeavyCrane", out string? rawHc)
            && string.Equals(rawHc, "true", StringComparison.OrdinalIgnoreCase);
        bool expeditedFreight = cmd.Payload.TryGetValue("expeditedFreight", out string? rawExp)
            && string.Equals(rawExp, "true", StringComparison.OrdinalIgnoreCase);

        MajorComponentLogisticsSpec? logisticsSpec = (hasExplicitPriority || template is not null || explicitLogistics || explicitHeavyCrane)
            ? MajorComponentLogisticsCatalog.ResolveForOrder(templateId, workType, subsystem, weather.SiteAccessMode, explicitHeavyCrane)
            : null;

        bool requiresHeavyCrane = logisticsSpec?.RequiresHeavyCrane ?? false;
        string? majorComponentName = logisticsSpec?.ComponentName;

        var orderUpgMods = ComputeWorkforceUpgradeModifiers(input.ReadOnlyWorld.PlantBessGrid, weather);
        if (resourceType == DispatchResourceType.PLANT_WORKFORCE)
        {
            double workScale = !string.IsNullOrWhiteSpace(targetSensorId)
                ? orderUpgMods.SensorWorkScale
                : (jobActionType is DispatchJobActionType.INSP or DispatchJobActionType.TEST
                    ? orderUpgMods.InspectionWorkScale
                    : (jobActionType == DispatchJobActionType.OVHL ? orderUpgMods.OverhaulWorkScale : orderUpgMods.ServiceWorkScale));
            durationTicks = Math.Max(1, (int)Math.Round(durationTicks * workScale));
            if (travelTicks > 0)
            {
                travelTicks = Math.Max(1, (int)Math.Round(travelTicks * orderUpgMods.TravelTimeScale));
            }
        }
        if (finalCost > 0.0 && resourceType != DispatchResourceType.EMERGENCY_SERVICES)
        {
            finalCost = Math.Round(finalCost * orderUpgMods.MaintenanceCostScale, 2);
        }

        bool upfrontFunded = IsUpfrontFundedMaintenanceTemplate(templateId) && finalCost > 0.0;
        if (upfrontFunded && input.ReadOnlyWorld.PlantBessGrid.CashBalanceUsd < finalCost)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"wo-cash-rej-{woId}-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: targetId,
                EventType: "WORK_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "WO-212",
                Summary: $"{targetId}: Work order {template?.DisplayName ?? templateId} rejected. Insufficient funds (Required: ${finalCost:N0}. Available: ${input.ReadOnlyWorld.PlantBessGrid.CashBalanceUsd:N0}).",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = "Work Order Management Console",
                    ["templateId"] = templateId ?? string.Empty,
                    ["requiredCostUsd"] = finalCost.ToString(CultureInfo.InvariantCulture)
                }));
            return;
        }

        if (logisticsSpec is not null)
        {
            int rawLeadMin = expeditedFreight ? logisticsSpec.ExpeditedDeliveryMinutes : logisticsSpec.NormalDeliveryMinutes;
            int leadMin = Math.Max(0, (int)Math.Round(rawLeadMin * orderUpgMods.PartsDeliveryScale));
            shipments.Add(new PartsShipmentRecord(
                ShipmentId: $"SHP-{woId}",
                WorkOrderId: woId,
                TargetEntityId: targetId,
                ComponentName: logisticsSpec.ComponentName,
                DeliveryTicksRemaining: leadMin,
                InitialDeliveryTicks: leadMin,
                Expedited: expeditedFreight,
                ExpediteFeeUsd: logisticsSpec.ExpediteFeeUsd,
                Arrived: leadMin <= 0));

            if (expeditedFreight && logisticsSpec.ExpediteFeeUsd > 0.0)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"log-exp-init-{woId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: targetId,
                    EventType: "PARTS_EXPEDITE_FEE",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "LOG-103",
                    Summary: $"{targetId}: Expedited freight booked for {logisticsSpec.ComponentName} ({woId}). Lead time reduced to {leadMin / 60.0:F0}h (+${logisticsSpec.ExpediteFeeUsd:N0}).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Supply-Chain & Crane Logistics Desk",
                        ["workOrderId"] = woId,
                        ["costUsd"] = logisticsSpec.ExpediteFeeUsd.ToString(CultureInfo.InvariantCulture)
                    }));
            }

            if (logisticsSpec.RequiresHeavyCrane)
            {
                int craneMobMin = Math.Max(15, (int)Math.Round(logisticsSpec.CraneMobilizationMinutes * orderUpgMods.CraneMobScale));
                cranes.Add(new CraneBookingRecord(
                    BookingId: $"CRN-{woId}",
                    WorkOrderId: woId,
                    TargetEntityId: targetId,
                    AssetLabel: logisticsSpec.CraneAssetLabel,
                    Status: CraneBookingStatus.MOBILIZING,
                    MobilizationTicksRemaining: craneMobMin,
                    DailyStandbyRateUsd: logisticsSpec.DailyStandbyRateUsd,
                    AccruedStandbyFeesUsd: 0.0,
                    IsOffshoreJackUp: weather.SiteAccessMode == SiteAccessMode.OFFSHORE));
            }

            initialStatus = WorkOrderStatus.WAITING_PARTS_OR_CRANE;
            lotoWarningRaised = false;
        }

        var created = new WorkOrderRecord(
            WorkOrderId: woId,
            TargetEntityId: targetId,
            TargetSubsystem: subsystem,
            WorkType: workType,
            SchedulingMode: mode,
            Status: initialStatus,
            RequiresLoto: requiresLoto,
            RemainingWorkTicks: durationTicks,
            EstimatedCostUsd: finalCost,
            ResourceType: resourceType,
            Priority: priority,
            EmergencyAgency: emergencyAgency,
            EmergencyRole: emergencyRole,
            TemplateId: templateId,
            DisplayTitle: displayTitle,
            AssignedCrewId: assignedCrewId,
            AssignedCrewName: assignedCrewName,
            ScheduledArrivalTick: scheduledArrivalTick,
            RemainingTravelTicks: travelTicks,
            TwoHourHeadsUpSent: false,
            LotoRequestRaised: lotoWarningRaised,
            OperatorNotes: operatorNotes,
            LotoScope: lotoScope,
            TargetSensorId: string.IsNullOrWhiteSpace(targetSensorId) ? null : targetSensorId,
            ScheduledLeadDays: scheduledLeadDays,
            BaseCostUsd: baseCostForRecord,
            RequiresHeavyCrane: requiresHeavyCrane,
            ExpeditedFreight: expeditedFreight,
            MajorComponentName: majorComponentName,
            TargetTier: targetTier,
            TargetControllerModuleId: string.IsNullOrWhiteSpace(targetControllerId) ? null : targetControllerId,
            ResponderGroup: responderGroup,
            JobActionType: jobActionType,
            ParentWorkOrderId: null,
            RemainingStagingTicks: stagingTicks,
            RequiresVehicleExit: requiresVehicleExit,
            StagingDelayMultiplier: stagingDelayMultiplier,
            RequestedCrewId: requestedCrewId,
            PhaseIndex: string.Equals(templateId, "ec-bess-rack-cell-refresh", StringComparison.OrdinalIgnoreCase) ? 1 : null,
            PhaseTotalCount: string.Equals(templateId, "ec-bess-rack-cell-refresh", StringComparison.OrdinalIgnoreCase) ? 2 : null,
            UpfrontCostSettled: upfrontFunded,
            IsContractWindTechDispatch: isContractWindTechDispatch);

        bool isSafetyInspectionCreated = IsPlantEmergencySafetyInspection(created);
        bool allowSafetyInspectionNow = isSafetyInspectionCreated
            && input.ReadOnlyWorld.PlantBessGrid.PlantEmergencyPhase == PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION;
        if (input.ReadOnlyWorld.PlantBessGrid.PlantEmergencyActive
            && resourceType != DispatchResourceType.EMERGENCY_SERVICES
            && !allowSafetyInspectionNow)
        {
            // BL-081: Allow operators to queue work orders during Plant Emergency Shutdown; hold execution until reset
            // (or Step 8 for the Plant-Wide Safety Inspection).
            if (!string.IsNullOrWhiteSpace(assignedCrewId))
            {
                var releaseStub = created with { AssignedCrewId = assignedCrewId, AssignedCrewName = assignedCrewName };
                ReleaseAssignedCrew(roster, releaseStub, completedWork: false, input.Tick, emitted);
            }
            created = created with
            {
                PreEmergencyStatus = resourceType == DispatchResourceType.EXTERNAL_CONTRACTOR ? initialStatus : null,
                Status = resourceType == DispatchResourceType.EXTERNAL_CONTRACTOR ? WorkOrderStatus.EMERGENCY_HOLD : WorkOrderStatus.QUEUED,
                StatusReasonCode = resourceType == DispatchResourceType.EXTERNAL_CONTRACTOR ? WorkOrderStatusReason.CONTRACTOR_SHELTER_IN_PLACE : WorkOrderStatusReason.NONE,
                AssignedCrewId = null,
                AssignedCrewName = null,
                AssignedUnitCallsign = null
            };
        }

        int totalEtaMin = stagingTicks + travelTicks;
        string statusHint = initialStatus switch
        {
            WorkOrderStatus.SCHEDULED => $" Scheduled for Day {currentDay + (int)((scheduledArrivalTick!.Value - input.Tick) / 1440)}.",
            WorkOrderStatus.STAGING => $" {(assignedCrewName is not null ? $"{assignedCrewName} staging" : "Staging")} (~{FormatCompactEta(stagingTicks)}), on-site ETA ~{FormatCompactEta(totalEtaMin)}.",
            WorkOrderStatus.EN_ROUTE_STAGING => $" {(assignedCrewName is not null ? $"{assignedCrewName} en route" : "En route")}. ETA ~{FormatCompactEta(travelTicks)}.",
            WorkOrderStatus.WAITING_PARTS_OR_CRANE => $" Parts shipment ({majorComponentName}) and {(requiresHeavyCrane ? (weather.SiteAccessMode == SiteAccessMode.OFFSHORE ? "Jack-Up Vessel" : "Heavy Crane") : "staging")} booked. Status: WAITING_PARTS_OR_CRANE.",
            WorkOrderStatus.WAITING_OFFLINE_WINDOW => $" Status: WAITING_OFFLINE_WINDOW ({(lotoScope == LotoScope.ELECTRICAL_ASSET ? "Electrical" : "Turbine")} LOTO not active).",
            WorkOrderStatus.WAITING_WEATHER_GATE => " Holding for clear weather & zero WARNING/CRITICAL alerts.",
            _ => string.Empty
        };

        RegisterWorkOrder(
            orders,
            emitted,
            input.Tick,
            created,
            sourceLabel: "Modular Dispatch Console (Operator Command)",
            detailSuffix: string.IsNullOrEmpty(costNote) ? statusHint : $" ({costNote.TrimStart(',', ' ')}).{statusHint}");

        if (upfrontFunded)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"wo-upfront-{woId}-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: targetId,
                EventType: "WORK_ORDER_UPFRONT_COST",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                AlarmCode: null,
                Summary: $"{targetId}: Upfront funds committed for {woId} (${finalCost:N0}).",
                Metadata: new Dictionary<string, string>
                {
                    ["workOrderId"] = woId,
                    ["templateId"] = templateId ?? string.Empty,
                    ["costUsd"] = finalCost.ToString(CultureInfo.InvariantCulture)
                }));
        }

        // Apply and reciprocally sync parent/child links (validates non-terminal targets, no self-link, no identical parent/child, no cycles).
        bool hasInitialParent = !string.IsNullOrWhiteSpace(requestedParentWorkOrderId);
        var initialChildren = ParseWorkOrderIdList(rawLinkedChildIds);
        if (hasInitialParent || initialChildren.Count > 0)
        {
            if (!ApplyWorkOrderLinks(
                    orders,
                    woId,
                    hasInitialParent ? requestedParentWorkOrderId!.Trim() : null,
                    initialChildren.Count > 0 ? initialChildren : null,
                    replaceParent: hasInitialParent,
                    replaceChildren: initialChildren.Count > 0,
                    out string? linkRejectReason)
                && !string.IsNullOrWhiteSpace(linkRejectReason))
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"wo-link-rej-{woId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: targetId,
                    EventType: "WORK_ORDER_LINK_REJECTED",
                    Severity: AlarmSeverity.ADVISORY,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "WO-204",
                    Summary: $"{targetId}: Work order {woId} created, but requested ticket link was rejected: {linkRejectReason}",
                    Metadata: new Dictionary<string, string>
                    {
                        ["workOrderId"] = woId
                    }));
            }
        }

        if (lotoWarningRaised)
        {
            EmitCrewLotoRequestWarning(emitted, input.Tick, woId, targetId, workType, subsystem, lotoScope);
        }
    }

    /// <summary>
    /// Single canonical work-order creation pathway: appends the WorkOrderRecord to the engine state list
    /// and ALWAYS emits one standardized player-facing WO-100 INFO alarm for every created work order item
    /// (standalone, master, child, construction phase, retrofit, or auto-spawned inspection/rescue).
    /// </summary>
    private static bool IsPostIncidentSafetyInspection(string? templateId, WorkOrderType workType) =>
        string.Equals(templateId, "pw-emergency-safety-inspection", StringComparison.OrdinalIgnoreCase)
        || workType == WorkOrderType.EMERGENCY_SAFETY_INSPECTION;

    private static void RegisterWorkOrder(
        List<WorkOrderRecord> orders,
        List<EventEnvelope> emitted,
        long tick,
        WorkOrderRecord workOrder,
        string sourceLabel,
        string? detailSuffix = null,
        IReadOnlyDictionary<string, string>? extraMetadata = null)
    {
        orders.Add(workOrder);

        string title = string.IsNullOrWhiteSpace(workOrder.DisplayTitle)
            ? $"{workOrder.WorkType} ({workOrder.TargetSubsystem})"
            : workOrder.DisplayTitle;
        string kindLabel = workOrder.IsMasterWorkOrder ? "Master work order" : "Work order";
        string costPart = workOrder.EstimatedCostUsd > 0.0
            ? $", est. ${workOrder.EstimatedCostUsd:N0}"
            : string.Empty;

        string trailing;
        if (!string.IsNullOrWhiteSpace(detailSuffix))
        {
            trailing = detailSuffix.StartsWith(' ') ? detailSuffix : $" {detailSuffix}";
        }
        else if (!string.IsNullOrWhiteSpace(workOrder.GateBlockedReason))
        {
            trailing = $" Status: {workOrder.Status} ({workOrder.GateBlockedReason})";
        }
        else
        {
            trailing = $" Status: {workOrder.Status}.";
        }

        var metadata = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["sensorSource"] = sourceLabel,
            ["workOrderId"] = workOrder.WorkOrderId,
            ["resourceType"] = workOrder.ResourceType.ToString(),
            ["priority"] = workOrder.Priority.ToString()
        };
        if (workOrder.IsMasterWorkOrder)
        {
            metadata["isMasterWorkOrder"] = "true";
        }
        if (!string.IsNullOrWhiteSpace(workOrder.ParentWorkOrderId))
        {
            metadata["parentWorkOrderId"] = workOrder.ParentWorkOrderId!;
        }
        if (extraMetadata is not null)
        {
            foreach (var kv in extraMetadata)
            {
                metadata[kv.Key] = kv.Value;
            }
        }

        emitted.Add(new EventEnvelope(
            EventId: $"wo-created-{workOrder.WorkOrderId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: workOrder.TargetEntityId,
            EventType: "WORK_ORDER_CREATED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "WO-100",
            Summary: $"{workOrder.TargetEntityId}: {kindLabel} {workOrder.WorkOrderId} created: {title} [{workOrder.ResourceType} / {workOrder.Priority}{costPart}].{trailing}",
            Metadata: metadata));
    }

    private static List<string> ResolvePlantWideChildTargets(
        DispatchOrderTemplate template,
        SiteAccessMode accessMode,
        IReadOnlyList<TurbineUnitState> turbines,
        PlantBessGridState plant)
    {
        var scope = template.PlantWideChildScope ?? PlantWideChildScope.ALL_TURBINES;
        return scope switch
        {
            PlantWideChildScope.ALL_TURBINES => turbines
                .OrderBy(static t => t.TurbineId, StringComparer.OrdinalIgnoreCase)
                .Select(static t => t.TurbineId)
                .ToList(),
            PlantWideChildScope.PERIMETER_ZONES => accessMode == SiteAccessMode.OFFSHORE
                ? new[] { "SUB-001", "MET-001", "ADM-001" }
                    .Where(id => DispatchCatalog.IsElectricalLocationCommissioned(id, plant))
                    .ToList()
                : (string.Equals(template.TemplateId, "pw-site-grounds-wildlife-survey", StringComparison.OrdinalIgnoreCase)
                    ? ["FNC-001", "FNC-002", "CLV-001", "ROD-001", "MET-001"]
                    : ["GAT-001", "GAT-002", "FNC-001", "FNC-002"]),
            PlantWideChildScope.ALL_ASSETS => turbines
                .OrderBy(static t => t.TurbineId, StringComparer.OrdinalIgnoreCase)
                .Select(static t => t.TurbineId)
                .Concat(new[] { "SUB-001", "BES-001", "GEN-001", "UPS-001", "ATS-001" }
                    .Where(id => DispatchCatalog.IsElectricalLocationCommissioned(id, plant)))
                .ToList(),
            _ => turbines.Select(static t => t.TurbineId).ToList()
        };
    }

    private void HandleUpdateWorkOrderPriority(
        CommandEnvelope cmd,
        EngineTickInput input,
        WeatherSiteState weather,
        List<WorkOrderRecord> orders,
        List<CrewUnitState> roster,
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
        if (wo.ResourceType == DispatchResourceType.EMERGENCY_SERVICES
            || wo.IsCapitalExpansion
            || wo.IsMasterWorkOrder
            || IsPostIncidentSafetyInspection(wo.TemplateId, wo.WorkType))
        {
            return; // Emergency services, post-incident safety inspections, capital expansions, and master roll-up tickets keep priority locked.
        }

        if (!DispatchPricingPolicy.IsWorkOrderNotYetStarted(wo.Status))
        {
            return; // Cannot reprioritize work orders already in LOTO_ISOLATION, IN_PROGRESS, or terminal states.
        }

        if (!cmd.Payload.TryGetValue("dispatchPriority", out var rawPri)
            || !Enum.TryParse<DispatchPriority>(rawPri, true, out var newPriority))
        {
            return;
        }

        int newLeadDays = wo.ScheduledLeadDays;
        if (cmd.Payload.TryGetValue("scheduledLeadDays", out var rawDays) && int.TryParse(rawDays, out int parsedDays))
        {
            newLeadDays = Math.Clamp(parsedDays, DispatchPricingPolicy.MinScheduledLeadDays, DispatchPricingPolicy.MaxScheduledLeadDays);
        }
        else
        {
            newLeadDays = Math.Clamp(newLeadDays, DispatchPricingPolicy.MinScheduledLeadDays, DispatchPricingPolicy.MaxScheduledLeadDays);
        }

        string? nextNotes = cmd.Payload.TryGetValue("operatorNotes", out var updatedNotes)
            ? (string.IsNullOrWhiteSpace(updatedNotes) ? null : updatedNotes.Trim())
            : wo.OperatorNotes;
        string? nextRequestedCrewId = ResolveValidatedRequestedCrewId(wo.ResourceType, cmd.Payload, roster, wo.RequestedCrewId, isContractWindTechDispatch: wo.IsContractWindTechDispatch);

        var template = DispatchCatalog.FindTemplate(wo.TemplateId, _catalog);
        double baseCost = template?.BaseCostUsd ?? (wo.BaseCostUsd > 0.0 ? wo.BaseCostUsd : wo.EstimatedCostUsd);
        double newCost;
        if (string.Equals(wo.TemplateId, "ec-bess-rack-cell-refresh", StringComparison.OrdinalIgnoreCase))
        {
            newCost = wo.EstimatedCostUsd;
        }
        else
        {
            newCost = template is not null
                ? DispatchPricingPolicy.ComputeEstimatedCostUsd(template, newPriority, newLeadDays)
                : Math.Round(baseCost * (newPriority switch
                {
                    DispatchPriority.SCHEDULE => DispatchPricingPolicy.ScheduleCostMultiplier * (1.0 - DispatchPricingPolicy.ComputeLeadTimeAdditionalDiscountPct(newLeadDays)),
                    DispatchPriority.EMERGENCY => DispatchPricingPolicy.EmergencyCostMultiplier,
                    _ => DispatchPricingPolicy.NormalCostMultiplier
                }), 2);
        }

        var newMode = newPriority switch
        {
            DispatchPriority.EMERGENCY => WorkSchedulingMode.EMERGENCY_EXPEDITED,
            DispatchPriority.SCHEDULE => WorkSchedulingMode.SCHEDULED_OFFLINE_WINDOW,
            _ => WorkSchedulingMode.PLANNED_WINDOW
        };

        if (wo.Status == WorkOrderStatus.PENDING_APPROVAL)
        {
            bool keepFixedPending = wo.WorkType is WorkOrderType.ROUTINE_COMPLIANCE or WorkOrderType.EMERGENCY_SAFETY_INSPECTION
                || string.Equals(wo.TemplateId, "pw-security-sentry", StringComparison.OrdinalIgnoreCase);
            int pendingWorkTicks = (template is not null && !keepFixedPending)
                ? DispatchPricingPolicy.ComputeEffectiveWorkDurationTicks(template.WorkDurationTicks, newPriority)
                : wo.RemainingWorkTicks;
            orders[idx] = wo with
            {
                Priority = newPriority,
                SchedulingMode = newMode,
                RemainingWorkTicks = pendingWorkTicks,
                EstimatedCostUsd = newCost,
                ScheduledLeadDays = newLeadDays,
                RequestedCrewId = nextRequestedCrewId,
                OperatorNotes = nextNotes,
                Status = WorkOrderStatus.PENDING_APPROVAL,
                StatusReasonCode = WorkOrderStatusReason.PENDING_OPERATOR_APPROVAL
            };
            emitted.Add(new EventEnvelope(
                EventId: $"wo-pri-{wo.WorkOrderId}-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: wo.TargetEntityId,
                EventType: "WORK_ORDER_PRIORITY_UPDATED",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "WO-105",
                Summary: $"{wo.TargetEntityId}: Pending work order {wo.WorkOrderId} updated to {newPriority} (est. ${newCost:N0}). Still pending operator approval.",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = "Work Order Management Console",
                    ["workOrderId"] = wo.WorkOrderId,
                    ["oldPriority"] = wo.Priority.ToString(),
                    ["newPriority"] = newPriority.ToString()
                }));
            return;
        }

        // Release any currently reserved crew before re-staging under the new priority.
        if (!string.IsNullOrWhiteSpace(wo.AssignedCrewId))
        {
            ReleaseReservedCrewWithoutFatigue(roster, wo.AssignedCrewId);
        }

        long? scheduledArrivalTick = null;
        int stagingTicks = 0;
        int travelTicks = 0;
        string? assignedCrewId = null;
        string? assignedCrewName = null;
        WorkOrderStatus nextStatus;

        if (newPriority == DispatchPriority.SCHEDULE)
        {
            scheduledArrivalTick = input.Tick + (newLeadDays * 1440L);
            nextStatus = WorkOrderStatus.SCHEDULED;
        }
        else if (newPriority == DispatchPriority.NORMAL)
        {
            bool isRapidSecurity = template is not null && template.NormalPlanningHoursMin == 0 && template.NormalPlanningHoursMax <= 2;
            double plantStamina = wo.ResourceType == DispatchResourceType.PLANT_WORKFORCE
                ? ResolvePlantCrewStaminaForNormalBoost(roster, input.ReadOnlyWorld.WorkEmergency.CrewFatiguePct, nextRequestedCrewId)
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
            // Escalated to EMERGENCY: short staging (<=15m plant * stagingDelayMultiplier) + try NOMINAL crew, else preempt WORKING non-emergency crew!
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
                SchedulingMode = newMode,
                Status = activeMobStatus,
                EstimatedCostUsd = newCost,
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
                nextStatus = WorkOrderStatus.QUEUED;
                emitted.Add(new EventEnvelope(
                    EventId: $"crew-lockout-upd-{wo.WorkOrderId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: wo.TargetEntityId,
                    EventType: "CREW_FATIGUED_OR_UNAVAILABLE",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "CREW-201",
                    Summary: $"{wo.TargetEntityId}: Reprioritized '{wo.DisplayTitle ?? wo.WorkOrderId}' to EMERGENCY. No eligible crew available; order queued.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Workforce Dispatch & Fatigue Safety Desk",
                        ["workOrderId"] = wo.WorkOrderId
                    }));
            }
        }

        bool keepFixedDuration = wo.WorkType is WorkOrderType.ROUTINE_COMPLIANCE or WorkOrderType.EMERGENCY_SAFETY_INSPECTION
            || string.Equals(wo.TemplateId, "pw-security-sentry", StringComparison.OrdinalIgnoreCase);
        int updatedWorkTicks = (template is not null && !keepFixedDuration)
            ? DispatchPricingPolicy.ComputeEffectiveWorkDurationTicks(template.WorkDurationTicks, newPriority)
            : wo.RemainingWorkTicks;

        orders[idx] = wo with
        {
            Priority = newPriority,
            SchedulingMode = newMode,
            Status = nextStatus,
            RemainingWorkTicks = updatedWorkTicks,
            EstimatedCostUsd = newCost,
            ScheduledLeadDays = newLeadDays,
            ScheduledArrivalTick = scheduledArrivalTick,
            RemainingStagingTicks = stagingTicks,
            RemainingTravelTicks = travelTicks,
            TwoHourHeadsUpSent = false,
            AssignedCrewId = assignedCrewId,
            AssignedCrewName = assignedCrewName,
            AssignedUnitCallsign = string.IsNullOrWhiteSpace(assignedCrewId) ? null : wo.AssignedUnitCallsign,
            RequestedCrewId = nextRequestedCrewId,
            OperatorNotes = nextNotes
        };

        string scheduleNote = newPriority == DispatchPriority.SCHEDULE
            ? $" (Day {currentDay + newLeadDays}, {newLeadDays}d lead)"
            : (travelTicks > 0 ? $" (ETA ~{(travelTicks >= 120 ? $"{travelTicks / 60.0:F1} hr" : $"{travelTicks} min")})" : string.Empty);

        emitted.Add(new EventEnvelope(
            EventId: $"wo-pri-{wo.WorkOrderId}-t{input.Tick}",
            Tick: input.Tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: wo.TargetEntityId,
            EventType: "WORK_ORDER_PRIORITY_UPDATED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "WO-105",
            Summary: $"{wo.TargetEntityId}: Work order {wo.WorkOrderId} priority changed {wo.Priority} -> {newPriority}{scheduleNote}. Updated est. cost: ${newCost:N0}.",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Work Order Management Console",
                ["workOrderId"] = wo.WorkOrderId,
                ["oldPriority"] = wo.Priority.ToString(),
                ["newPriority"] = newPriority.ToString()
            }));
    }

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
