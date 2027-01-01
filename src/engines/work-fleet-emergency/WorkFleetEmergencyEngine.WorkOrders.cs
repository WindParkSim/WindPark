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
        bool requestedExt05Early = CrewExperiencePolicy.IsSecurityContractor(rawReqCrewPre?.Trim());
        DispatchResponderGroup? parsedEarlyResponder = cmd.Payload.TryGetValue("responderGroup", out var rawGrpEarly)
            && Enum.TryParse<DispatchResponderGroup>(rawGrpEarly, true, out var earlyGrp)
            ? earlyGrp
            : null;
        if (requestedExt05Early && !CrewExperiencePolicy.CanSecurityContractorHandleTemplate(template))
        {
            emitted.Add(new EventEnvelope(
                EventId: $"wo-ext05-lockout-{rawTargetId.ToLowerInvariant()}-{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: rawTargetId.ToUpperInvariant(),
                EventType: "WORK_ORDER_REJECTED",
                Severity: AlarmSeverity.ADVISORY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "WO-202",
                Summary: $"{rawTargetId.ToUpperInvariant()}: Dispatch '{template?.DisplayName ?? templateId}' rejected. EXT-05 Security Services Contractor is not authorized for this work order template."));
            return;
        }
        if (!requestedExt05Early
            && (requestedExt04Early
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
        bool isSecurityContractorDispatch = (requestedExt05Early && CrewExperiencePolicy.CanSecurityContractorHandleTemplate(template))
            || string.Equals(templateId, "ec-security-patrol", StringComparison.OrdinalIgnoreCase)
            || string.Equals(templateId, "ec-security-sentry", StringComparison.OrdinalIgnoreCase);

        if (isSecurityContractorDispatch
            && !CrewExperiencePolicy.IsLocationAllowedForSecurityContractor(targetId, weather.SiteAccessMode))
        {
            emitted.Add(new EventEnvelope(
                EventId: $"wo-ext05-offshore-{targetId.ToLowerInvariant()}-{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: targetId,
                EventType: "WORK_ORDER_REJECTED",
                Severity: AlarmSeverity.ADVISORY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "WO-202",
                Summary: $"{targetId}: EXT-05 Security Services Contractor is limited to onshore port and coastal landing facilities (ADM-001, BAY-001, GAT-001, BES-001) on offshore maps."));
            return;
        }

        bool isContractWindTechDispatch = false;
        if (isSecurityContractorDispatch)
        {
            resourceType = DispatchResourceType.EXTERNAL_CONTRACTOR;
        }
        else if (resourceType == DispatchResourceType.PLANT_WORKFORCE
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
        bool isSentryOrder = CrewExperiencePolicy.IsSecuritySentryTemplate(templateId);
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
                    : 240_000.0);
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
        else if (isSecurityContractorDispatch && CrewExperiencePolicy.IsSecurityTestInspectionTemplate(templateId))
        {
            double contractorMult = _activeMap?.EconomyProfile.ContractorDispatchMultiplier ?? 1.0;
            finalCost = CrewExperiencePolicy.ComputeSecurityContractorTestInspectionCostUsd(priority, contractorMult, scheduledLeadDays);
            costNote = " [EXT-05 Security Contractor]";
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
        string? requestedCrewId = ResolveValidatedRequestedCrewId(
            resourceType,
            cmd.Payload,
            roster,
            isContractWindTechDispatch: isContractWindTechDispatch,
            isSecurityContractorDispatch: isSecurityContractorDispatch);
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
                || CrewExperiencePolicy.IsSecuritySentryTemplate(wo.TemplateId);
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
            || CrewExperiencePolicy.IsSecuritySentryTemplate(wo.TemplateId);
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
}
