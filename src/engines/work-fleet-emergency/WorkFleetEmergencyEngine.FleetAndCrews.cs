using System.Globalization;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.WorkFleetEmergency;

public sealed partial class WorkFleetEmergencyEngine
{
    private static void ReleaseReservedCrewWithoutFatigue(List<CrewUnitState> roster, string crewId)
    {
        int idx = roster.FindIndex(c => string.Equals(c.CrewId, crewId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0 || roster[idx].IsRemoteMutualAid) return;

        var c = roster[idx];
        if (c.Status is CrewOperationalStatus.WORKING or CrewOperationalStatus.EMERGENCY)
        {
            roster[idx] = c with
            {
                Status = CrewOperationalStatus.NOMINAL,
                AssignedWorkOrderId = null,
                AssignedLocationId = null,
                CurrentTaskSummary = "Standby: Ready for dispatch"
            };
        }
    }

    private static (CrewUnitState Assigned, int EtaMin) AssignEmergencyServiceUnit(
        List<CrewUnitState> roster,
        EmergencyAgencyType agency,
        EmergencyUnitRole role,
        WeatherSiteState weather,
        List<WorkOrderRecord> orders,
        string workOrderId,
        string targetId,
        string taskTitle)
    {
        // Pick the nearest NOMINAL local unit matching exact role (or agency fallback) whose wind limit is safe.
        int bestIndex = -1;
        int bestEta = int.MaxValue;

        for (int i = 0; i < roster.Count; i++)
        {
            var c = roster[i];
            if (c.ResourceType != DispatchResourceType.EMERGENCY_SERVICES || c.IsRemoteMutualAid) continue;
            if (c.Status != CrewOperationalStatus.NOMINAL) continue;
            if (weather.FreeStreamWindSpeedMps > c.WeatherWindLimitMps) continue;

            bool roleMatch = role != EmergencyUnitRole.NONE
                ? c.EmergencyRole == role
                : (agency == EmergencyAgencyType.NONE || c.EmergencyAgency == agency);

            if (!roleMatch) continue;

            if (c.BaseEtaMin < bestEta)
            {
                bestEta = c.BaseEtaMin;
                bestIndex = i;
            }
        }

        if (bestIndex >= 0)
        {
            var unit = roster[bestIndex];
            bool isAir = unit.EmergencyRole == EmergencyUnitRole.SAR_AERIAL_HELICOPTER;
            int eta = isAir
                ? unit.BaseEtaMin
                : Math.Max(5, (int)Math.Round(unit.BaseEtaMin * Math.Max(1.0, weather.RoadTransitMultiplier)));

            var updated = unit with
            {
                Status = CrewOperationalStatus.EMERGENCY,
                AssignedWorkOrderId = workOrderId,
                AssignedLocationId = targetId,
                CurrentTaskSummary = $"Responding to {targetId}: {taskTitle}"
            };
            roster[bestIndex] = updated;
            return (updated, eta);
        }

        // All local matching units busy or weather-grounded -> overflow to infinite Remote Emergency Services with escalating ETA!
        int activeRemote = orders.Count(static o =>
            string.Equals(o.AssignedCrewId, "remote-ems-pool", StringComparison.OrdinalIgnoreCase)
            && o.Status is not (WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED));
        int remoteEta = DispatchPricingPolicy.ComputeRemoteMutualAidEtaMin(activeRemote, weather.RoadTransitMultiplier);

        var remotePool = roster.FirstOrDefault(static c => c.IsRemoteMutualAid)
            ?? new CrewUnitState("remote-ems-pool", "Remote Emergency Services (Regional Mutual Aid)", DispatchResourceType.EMERGENCY_SERVICES, agency, role, "Regional Mutual Aid", 45, true, 40.0, CrewOperationalStatus.EMERGENCY);
        return (remotePool, remoteEta);
    }

    private static double ResolvePlantCrewStaminaForNormalBoost(
        IReadOnlyList<CrewUnitState> roster,
        double fallbackAvgStamina,
        string? requestedCrewId = null)
    {
        if (!string.IsNullOrWhiteSpace(requestedCrewId))
        {
            var specific = roster.FirstOrDefault(c =>
                c.ResourceType == DispatchResourceType.PLANT_WORKFORCE
                && !c.IsRemoteMutualAid
                && string.Equals(c.CrewId, requestedCrewId, StringComparison.OrdinalIgnoreCase));
            if (specific is not null)
            {
                return specific.FatiguePct;
            }
        }

        double bestNominal = -1.0;
        foreach (var c in roster)
        {
            if (c.ResourceType == DispatchResourceType.PLANT_WORKFORCE
                && !c.IsRemoteMutualAid
                && c.Status == CrewOperationalStatus.NOMINAL
                && c.FatiguePct > bestNominal)
            {
                bestNominal = c.FatiguePct;
            }
        }
        return bestNominal >= 0.0 ? bestNominal : fallbackAvgStamina;
    }

    private static CrewUnitState? TryAssignAvailableCrew(
        List<CrewUnitState> roster,
        WorkOrderRecord wo,
        WeatherSiteState weather)
    {
        bool hasPinnedPlantCrew = wo.ResourceType == DispatchResourceType.PLANT_WORKFORCE
            && !string.IsNullOrWhiteSpace(wo.RequestedCrewId);
        int bestIdx = -1;
        double bestStamina = -1.0;
        for (int i = 0; i < roster.Count; i++)
        {
            var c = roster[i];
            if (c.ResourceType != wo.ResourceType || c.IsRemoteMutualAid) continue;
            if (hasPinnedPlantCrew && !string.Equals(c.CrewId, wo.RequestedCrewId, StringComparison.OrdinalIgnoreCase)) continue;
            if (c.Status != CrewOperationalStatus.NOMINAL) continue;
            if (!ContractorMatchesSubsystem(c, wo)) continue;
            if (weather.GustWindSpeedMps > c.WeatherWindLimitMps) continue;

            if (wo.ResourceType == DispatchResourceType.PLANT_WORKFORCE)
            {
                if (bestIdx < 0 || c.FatiguePct > bestStamina)
                {
                    bestIdx = i;
                    bestStamina = c.FatiguePct;
                }
            }
            else
            {
                bestIdx = i;
                break;
            }
        }

        if (bestIdx >= 0)
        {
            var c = roster[bestIdx];
            string phasePrefix = wo.Status switch
            {
                WorkOrderStatus.STAGING => "Staging",
                WorkOrderStatus.EN_ROUTE_STAGING => "En Route",
                _ => wo.Priority.ToString()
            };
            var updated = c with
            {
                Status = wo.Priority == DispatchPriority.EMERGENCY ? CrewOperationalStatus.EMERGENCY : CrewOperationalStatus.WORKING,
                AssignedWorkOrderId = wo.WorkOrderId,
                AssignedLocationId = wo.TargetEntityId,
                CurrentTaskSummary = $"{phasePrefix}: {wo.DisplayTitle ?? wo.WorkType.ToString()} @ {wo.TargetEntityId}"
            };
            roster[bestIdx] = updated;
            return updated;
        }

        return null;
    }

    private static void UpdateCrewTaskSummary(List<CrewUnitState> roster, string? crewId, string summary, string? assignedLocationId = null)
    {
        if (string.IsNullOrWhiteSpace(crewId)) return;
        int idx = roster.FindIndex(c => string.Equals(c.CrewId, crewId, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0 && !roster[idx].IsRemoteMutualAid)
        {
            roster[idx] = roster[idx] with
            {
                CurrentTaskSummary = summary,
                AssignedLocationId = assignedLocationId ?? roster[idx].AssignedLocationId
            };
        }
    }

    private static (int StagingTicks, int TravelTicks) RollStagingAndTravelTicks(
        DispatchResourceType resourceType,
        DispatchPriority priority,
        double plantStaminaPct,
        double roadMultiplier,
        bool isRapidSecurity,
        ISeededRng rng,
        double stagingDelayMultiplier = 1.0)
    {
        var bounds = DispatchPricingPolicy.ComputeMobilizationBounds(
            resourceType,
            priority,
            plantStaminaPct,
            roadMultiplier,
            isRapidSecurity,
            stagingDelayMultiplier);

        int stage = bounds.MinStagingMin >= bounds.MaxStagingMin
            ? bounds.MinStagingMin
            : bounds.MinStagingMin + (int)Math.Round(rng.NextUnitDouble() * (bounds.MaxStagingMin - bounds.MinStagingMin));
        stage = Math.Clamp(stage, bounds.MinStagingMin, bounds.MaxStagingMin);

        int maxTravelFit = Math.Min(bounds.MaxTravelMin, Math.Max(bounds.MinTravelMin, bounds.MaxTotalOnSiteMin - stage));
        int travel = bounds.MinTravelMin >= maxTravelFit
            ? bounds.MinTravelMin
            : bounds.MinTravelMin + (int)Math.Round(rng.NextUnitDouble() * (maxTravelFit - bounds.MinTravelMin));
        travel = Math.Clamp(travel, bounds.MinTravelMin, maxTravelFit);

        return (stage, travel);
    }

    private static (int DemobTicks, int ReturnTicks) RollDemobAndReturnTicks(
        WorkOrderRecord wo,
        DispatchCatalogPreset catalog,
        double roadMultiplier,
        ISeededRng rng)
    {
        var template = DispatchCatalog.FindTemplate(wo.TemplateId, catalog);
        int? demobBase = template?.EffectiveDemobilizationBaseMinutes ?? (wo.RequiresVehicleExit ? 12 : 0);
        var bounds = DispatchPricingPolicy.ComputeDemobAndReturnBounds(
            wo.ResourceType,
            wo.RequiresVehicleExit,
            wo.StagingDelayMultiplier,
            demobBase,
            roadMultiplier,
            skipReturnTransit: IsWeatherBureauForecastTemplate(wo.TemplateId));

        int demob = bounds.MinDemobMin >= bounds.MaxDemobMin
            ? bounds.MinDemobMin
            : bounds.MinDemobMin + (int)Math.Round(rng.NextUnitDouble() * (bounds.MaxDemobMin - bounds.MinDemobMin));
        demob = Math.Clamp(demob, bounds.MinDemobMin, bounds.MaxDemobMin);

        int ret = bounds.MinReturnMin >= bounds.MaxReturnMin
            ? bounds.MinReturnMin
            : bounds.MinReturnMin + (int)Math.Round(rng.NextUnitDouble() * (bounds.MaxReturnMin - bounds.MinReturnMin));
        ret = Math.Clamp(ret, bounds.MinReturnMin, bounds.MaxReturnMin);

        return (demob, ret);
    }

    private static string FormatCompactEta(int minutes) =>
        minutes >= 120 ? $"{minutes / 60.0:F1} hr" : $"{minutes} min";

    private static CrewUnitState? TryPreemptWorkingCrewForEmergency(
        List<CrewUnitState> roster,
        List<WorkOrderRecord> orders,
        WorkOrderRecord emergencyWo,
        long tick,
        List<EventEnvelope> emitted)
    {
        // Only preempt a WORKING (non-emergency) crew; NEVER preempt FATIGUED, UNAVAILABLE, or already-EMERGENCY crews!
        bool hasPinnedPlantCrew = emergencyWo.ResourceType == DispatchResourceType.PLANT_WORKFORCE
            && !string.IsNullOrWhiteSpace(emergencyWo.RequestedCrewId);
        for (int i = 0; i < roster.Count; i++)
        {
            var c = roster[i];
            if (c.ResourceType != emergencyWo.ResourceType || c.IsRemoteMutualAid) continue;
            if (hasPinnedPlantCrew && !string.Equals(c.CrewId, emergencyWo.RequestedCrewId, StringComparison.OrdinalIgnoreCase)) continue;
            if (c.Status != CrewOperationalStatus.WORKING) continue;
            if (!ContractorMatchesSubsystem(c, emergencyWo)) continue;

            string? interruptedId = c.AssignedWorkOrderId;
            WorkOrderRecord? existingOrder = !string.IsNullOrWhiteSpace(interruptedId)
                ? orders.FirstOrDefault(o => o.WorkOrderId == interruptedId)
                : null;
            if (existingOrder is not null)
            {
                if (IsNonRecallableSecurityOrder(existingOrder.TemplateId))
                {
                    // Never pull a crew off a non-recallable active Security Sentry post!
                    continue;
                }
                if (existingOrder.Status == WorkOrderStatus.DEMOBILIZING)
                {
                    // Do not pull crews mid-pack-up with loose tools/equipment still on the pad.
                    continue;
                }
                if (existingOrder.Status == WorkOrderStatus.RETURNING
                    && existingOrder.StatusReasonCode is WorkOrderStatusReason.ABORTED_EMERGENCY_EVACUATION
                        or WorkOrderStatusReason.ABORTED_FATIGUE_DAMAGE
                        or WorkOrderStatusReason.FAILED_SAFETY_INSPECTION_HAZARD)
                {
                    // Allow evacuating or aborted crews to finish returning safely to the maintenance bay.
                    continue;
                }
            }

            bool wasReturning = existingOrder is not null && existingOrder.Status == WorkOrderStatus.RETURNING;
            double abortPenaltyUsd = wasReturning ? 0.0 : DispatchPricingPolicy.MinAbortedWorkPenaltyUsd;
            string interruptedLocation = c.AssignedLocationId ?? "unknown";

            if (!string.IsNullOrWhiteSpace(interruptedId))
            {
                int woIdx = orders.FindIndex(o => o.WorkOrderId == interruptedId);
                if (woIdx >= 0)
                {
                    var oldWo = orders[woIdx];
                    interruptedLocation = oldWo.TargetEntityId;
                    if (wasReturning)
                    {
                        // Work already completed; crew simply redirects from return drive without aborting or penalizing the completed job.
                        orders[woIdx] = oldWo with
                        {
                            Status = WorkOrderStatus.COMPLETED,
                            RemainingReturnTicks = 0
                        };
                    }
                    else
                    {
                        abortPenaltyUsd = DispatchPricingPolicy.ComputeAbortedWorkPenaltyUsd(oldWo.EstimatedCostUsd);
                        orders[woIdx] = oldWo with
                        {
                            Status = WorkOrderStatus.ABORTED_FAILED,
                            RemainingWorkTicks = 0,
                            AssignedCrewId = null,
                            AssignedCrewName = null
                        };
                    }
                }
            }

            double nextStamina = Math.Max(0.0, c.FatiguePct - 20.0); // Immediate emergency reassignment stamina drain
            var reassigned = c with
            {
                Status = CrewOperationalStatus.EMERGENCY,
                FatiguePct = Math.Round(nextStamina, 1),
                AssignedWorkOrderId = emergencyWo.WorkOrderId,
                AssignedLocationId = emergencyWo.TargetEntityId,
                CurrentTaskSummary = $"EMERGENCY OVERRIDE: {emergencyWo.DisplayTitle ?? emergencyWo.WorkType.ToString()} @ {emergencyWo.TargetEntityId}"
            };
            roster[i] = reassigned;

            if (!wasReturning)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"wo-abort-{interruptedId ?? "job"}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: interruptedLocation,
                    EventType: "WORK_ORDER_ABORTED_PENALTY",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "WO-301",
                    Summary: $"{interruptedLocation}: {c.DisplayName} reassigned from active job ({interruptedId}) to emergency order at {emergencyWo.TargetEntityId}. Interrupted job aborted (penalty: ${abortPenaltyUsd:N0}).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Workforce Dispatch & Cost Control",
                        ["abortedWorkOrderId"] = interruptedId ?? string.Empty,
                        ["crewId"] = c.CrewId,
                        ["costUsd"] = abortPenaltyUsd.ToString(CultureInfo.InvariantCulture)
                    }));
            }

            return reassigned;
        }

        return null;
    }

    private static bool ContractorMatchesSubsystem(CrewUnitState crew, WorkOrderRecord wo)
    {
        if (crew.ResourceType != DispatchResourceType.EXTERNAL_CONTRACTOR) return true;
        return crew.CrewId switch
        {
            "contractor-crane-1" => wo.TargetSubsystem is WorkOrderSubsystem.DRIVETRAIN_GEARBOX or WorkOrderSubsystem.ROTOR_BLADES_PITCH or WorkOrderSubsystem.GENERATOR_STATOR or WorkOrderSubsystem.CMS_ANCILLARY,
            "contractor-hv-1" => wo.TargetSubsystem is WorkOrderSubsystem.MV_FEEDER_SUBSTATION or WorkOrderSubsystem.BESS_PCS or WorkOrderSubsystem.CONVERTER_ELECTRICAL,
            "contractor-civil-1" => wo.TargetSubsystem == WorkOrderSubsystem.CIVIL_ROAD_PAD,
            _ => true
        };
    }

    private static void ReleaseAssignedCrew(
        List<CrewUnitState> roster,
        WorkOrderRecord wo,
        bool completedWork,
        long tick,
        List<EventEnvelope> emitted,
        bool injured = false)
    {
        if (string.IsNullOrWhiteSpace(wo.AssignedCrewId)) return;
        int idx = roster.FindIndex(c => c.CrewId == wo.AssignedCrewId);
        if (idx < 0 || roster[idx].IsRemoteMutualAid) return;

        var c = roster[idx];
        if (injured)
        {
            roster[idx] = c with
            {
                Status = CrewOperationalStatus.UNAVAILABLE,
                FatiguePct = Math.Max(0.0, c.FatiguePct - 30.0),
                CooldownTicksRemaining = InjuredCrewRecoveryTicks,
                AssignedWorkOrderId = null,
                AssignedLocationId = null,
                CurrentTaskSummary = "UNAVAILABLE: Crew member injured in LOTO breach incident"
            };
            return;
        }

        if (c.ResourceType == DispatchResourceType.EMERGENCY_SERVICES)
        {
            // Short 15-min restock/turnaround before local emergency unit returns to NOMINAL.
            roster[idx] = c with
            {
                Status = CrewOperationalStatus.UNAVAILABLE,
                CooldownTicksRemaining = 15,
                AssignedWorkOrderId = null,
                AssignedLocationId = null,
                CurrentTaskSummary = "Returning to station / restocking apparatus"
            };
            return;
        }

        bool isCompletedSentry = completedWork && string.Equals(wo.TemplateId, "pw-security-sentry", StringComparison.OrdinalIgnoreCase);
        double staminaDrain = isCompletedSentry
            ? 14.0
            : (completedWork
                ? wo.Priority switch
                {
                    DispatchPriority.EMERGENCY => 34.0,
                    DispatchPriority.NORMAL => 18.0,
                    _ => 10.0
                }
                : 6.0);

        double nextStamina = Math.Clamp(c.FatiguePct - staminaDrain, 0.0, 100.0);
        if (c.ResourceType == DispatchResourceType.PLANT_WORKFORCE && nextStamina < AutoCrewRestThresholdPct)
        {
            // Unified mandatory 24-hour CREW REST automatically ordered upon job completion when stamina drops below 10%.
            roster[idx] = c with
            {
                Status = CrewOperationalStatus.CREW_REST,
                FatiguePct = nextStamina,
                CooldownTicksRemaining = MandatoryCrewRestMinutes,
                AssignedWorkOrderId = null,
                AssignedLocationId = null,
                CurrentTaskSummary = $"Mandatory 24-Hour Crew Rest: {FormatRestCountdown(MandatoryCrewRestMinutes)} remaining (5x Recovery)"
            };
            emitted.Add(new EventEnvelope(
                EventId: $"crew-rest-auto-{c.CrewId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: c.CrewId,
                EventType: "CREW_REST_STARTED",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "CREW-103",
                Summary: $"{c.DisplayName}: Automatic mandatory 24-hour crew rest started (Stamina {nextStamina:F0}% < 10%). Unavailable until rest expires.",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = "Workforce Fatigue & Safety Compliance Monitor",
                    ["crewId"] = c.CrewId,
                    ["trigger"] = "AUTOMATIC_LOW_STAMINA"
                }));
        }
        else if (c.ResourceType == DispatchResourceType.EXTERNAL_CONTRACTOR && nextStamina <= AutoCrewRestThresholdPct)
        {
            // Automatic 12-hour contractor CREW REST once reaching <= 10% stamina upon job completion (10x recovery).
            roster[idx] = c with
            {
                Status = CrewOperationalStatus.CREW_REST,
                FatiguePct = nextStamina,
                CooldownTicksRemaining = ContractorCrewRestMinutes,
                AssignedWorkOrderId = null,
                AssignedLocationId = null,
                CurrentTaskSummary = $"Automatic 12-Hour Contractor Crew Rest: {FormatRestCountdown(ContractorCrewRestMinutes)} remaining (10x Recovery)"
            };
            emitted.Add(new EventEnvelope(
                EventId: $"crew-rest-auto-{c.CrewId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: c.CrewId,
                EventType: "CREW_REST_STARTED",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "CREW-103",
                Summary: $"{c.DisplayName}: Automatic 12-hour contractor crew rest started (Stamina {nextStamina:F0}% <= 10%). Unavailable until rest expires.",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = "Workforce Fatigue & Safety Compliance Monitor",
                    ["crewId"] = c.CrewId,
                    ["trigger"] = "AUTOMATIC_CONTRACTOR_LOW_STAMINA"
                }));
        }
        else if (isCompletedSentry)
        {
            // 3-hour Sentry incurs a modest stamina drain (-14%) plus a 90-minute post-sentry recovery period.
            const int sentryRecoveryMin = 90;
            roster[idx] = c with
            {
                Status = CrewOperationalStatus.UNAVAILABLE,
                FatiguePct = nextStamina,
                CooldownTicksRemaining = sentryRecoveryMin,
                AssignedWorkOrderId = null,
                AssignedLocationId = null,
                CurrentTaskSummary = $"Post-sentry recovery & rest ({sentryRecoveryMin} min remaining)"
            };
        }
        else
        {
            roster[idx] = c with
            {
                Status = CrewOperationalStatus.NOMINAL,
                FatiguePct = nextStamina,
                CooldownTicksRemaining = 0,
                AssignedWorkOrderId = null,
                AssignedLocationId = null,
                CurrentTaskSummary = "Standby: Ready for dispatch"
            };
        }
    }

    private static void AdvanceCrewRosterStates(
        List<CrewUnitState> roster,
        WeatherSiteState weather,
        int injuredCrewCount,
        int stepMinutes,
        long tick,
        List<EventEnvelope> emitted,
        double plantRestRecoveryScale = 1.0)
    {
        for (int i = 0; i < roster.Count; i++)
        {
            var c = roster[i];
            if (c.IsRemoteMutualAid) continue;

            if (c.Status == CrewOperationalStatus.CREW_REST)
            {
                bool isContractor = c.ResourceType == DispatchResourceType.EXTERNAL_CONTRACTOR;
                double restRecoveryRate = isContractor
                    ? ContractorCrewRestFatigueRecoveryPerMin
                    : CrewRestFatigueRecoveryPerMin * Math.Max(1.0, plantRestRecoveryScale);
                int nextCd = Math.Max(0, c.CooldownTicksRemaining - stepMinutes);
                double nextStamina = Math.Min(100.0, c.FatiguePct + (restRecoveryRate * stepMinutes));
                if (nextCd <= 0)
                {
                    roster[i] = c with
                    {
                        Status = CrewOperationalStatus.NOMINAL,
                        FatiguePct = nextStamina,
                        CooldownTicksRemaining = 0,
                        CurrentTaskSummary = "Standby: Ready for dispatch"
                    };
                    string restWindowLabel = isContractor ? "Automatic 12-hour contractor" : "Mandatory 24-hour";
                    emitted.Add(new EventEnvelope(
                        EventId: $"crew-rest-done-{c.CrewId}-t{tick}",
                        Tick: tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: c.CrewId,
                        EventType: "CREW_REST_COMPLETED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "CREW-104",
                        Summary: $"{c.DisplayName}: {restWindowLabel} crew rest complete. Crew returned to standby (NOMINAL, Stamina {nextStamina:F0}%).",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "Workforce Fatigue & Safety Compliance Monitor",
                            ["crewId"] = c.CrewId
                        }));
                }
                else
                {
                    string remDisplay = FormatRestCountdown(nextCd);
                    string restDetail = isContractor
                        ? (nextStamina >= 99.95
                            ? $"Automatic 12-Hour Contractor Crew Rest: {remDisplay} remaining (100% Rested, holding full 12h)"
                            : $"Automatic 12-Hour Contractor Crew Rest: {remDisplay} remaining (10x Recovery)")
                        : (nextStamina >= 99.95
                            ? $"Mandatory 24-Hour Crew Rest: {remDisplay} remaining (100% Rested, holding full 24h)"
                            : $"Mandatory 24-Hour Crew Rest: {remDisplay} remaining (5x Recovery)");
                    roster[i] = c with
                    {
                        FatiguePct = nextStamina,
                        CooldownTicksRemaining = nextCd,
                        CurrentTaskSummary = restDetail
                    };
                }
            }
            else if (c.Status == CrewOperationalStatus.FATIGUED)
            {
                int nextCd = Math.Max(0, c.CooldownTicksRemaining - stepMinutes);
                double nextStamina = Math.Min(85.0, c.FatiguePct + (0.18 * stepMinutes));
                if (nextCd <= 0 && nextStamina >= FatigueRecoveryTargetPct)
                {
                    roster[i] = c with
                    {
                        Status = CrewOperationalStatus.NOMINAL,
                        FatiguePct = Math.Round(nextStamina, 1),
                        CooldownTicksRemaining = 0,
                        CurrentTaskSummary = "Restored: Ready for dispatch"
                    };
                    emitted.Add(new EventEnvelope(
                        EventId: $"crew-ready-{c.CrewId}-t{tick}",
                        Tick: tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: c.CrewId,
                        EventType: "CREW_COOLDOWN_COMPLETE",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "CREW-100",
                        Summary: $"{c.DisplayName}: Fatigue cool-down complete. Crew returned to NOMINAL status.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "Workforce Fatigue & Safety Compliance Monitor",
                            ["crewId"] = c.CrewId
                        }));
                }
                else
                {
                    roster[i] = c with
                    {
                        FatiguePct = Math.Round(nextStamina, 1),
                        CooldownTicksRemaining = nextCd,
                        CurrentTaskSummary = $"Mandatory Fatigue Cool-Down (~{Math.Max(0.1, nextCd / 60.0):F1} hr remaining)"
                    };
                }
            }
            else if (c.Status == CrewOperationalStatus.UNAVAILABLE && c.CooldownTicksRemaining > 0)
            {
                int nextCd = Math.Max(0, c.CooldownTicksRemaining - stepMinutes);
                double standbyRate = c.ResourceType == DispatchResourceType.EXTERNAL_CONTRACTOR
                    ? ContractorStandbyFatigueRecoveryPerMin
                    : StandbyFatigueRecoveryPerMin;
                double nextStamina = Math.Min(100.0, c.FatiguePct + (standbyRate * stepMinutes));
                if (nextCd <= 0)
                {
                    roster[i] = c with
                    {
                        Status = CrewOperationalStatus.NOMINAL,
                        CooldownTicksRemaining = 0,
                        FatiguePct = nextStamina,
                        CurrentTaskSummary = "Standby: Ready for dispatch"
                    };
                }
                else
                {
                    roster[i] = c with
                    {
                        CooldownTicksRemaining = nextCd,
                        FatiguePct = nextStamina
                    };
                }
            }
            else if (c.Status == CrewOperationalStatus.NOMINAL)
            {
                // Check weather hold on wind-sensitive units (e.g., SAR Helicopter or Heavy Crane)
                double checkWind = c.ResourceType == DispatchResourceType.EXTERNAL_CONTRACTOR
                    ? weather.GustWindSpeedMps
                    : weather.FreeStreamWindSpeedMps;
                if (checkWind > c.WeatherWindLimitMps)
                {
                    roster[i] = c with
                    {
                        Status = CrewOperationalStatus.UNAVAILABLE,
                        CurrentTaskSummary = $"Weather Hold (wind > {c.WeatherWindLimitMps:F1} m/s)"
                    };
                }
                else if (c.FatiguePct < 100.0)
                {
                    double standbyRate = c.ResourceType == DispatchResourceType.EXTERNAL_CONTRACTOR
                        ? ContractorStandbyFatigueRecoveryPerMin
                        : StandbyFatigueRecoveryPerMin;
                    double nextStamina = Math.Min(100.0, c.FatiguePct + (standbyRate * stepMinutes));
                    roster[i] = c with { FatiguePct = nextStamina };
                }
            }
            else if (c.Status == CrewOperationalStatus.UNAVAILABLE && c.CooldownTicksRemaining == 0)
            {
                double checkWind = c.ResourceType == DispatchResourceType.EXTERNAL_CONTRACTOR
                    ? weather.GustWindSpeedMps
                    : weather.FreeStreamWindSpeedMps;
                double standbyRate = c.ResourceType == DispatchResourceType.EXTERNAL_CONTRACTOR
                    ? ContractorStandbyFatigueRecoveryPerMin
                    : StandbyFatigueRecoveryPerMin;
                double nextStamina = c.FatiguePct < 100.0
                    ? Math.Min(100.0, c.FatiguePct + (standbyRate * stepMinutes))
                    : c.FatiguePct;
                if (checkWind <= c.WeatherWindLimitMps && injuredCrewCount == 0)
                {
                    roster[i] = c with
                    {
                        Status = CrewOperationalStatus.NOMINAL,
                        FatiguePct = nextStamina,
                        CurrentTaskSummary = "Standby: Ready for dispatch"
                    };
                }
                else if (nextStamina > c.FatiguePct)
                {
                    roster[i] = c with { FatiguePct = nextStamina };
                }
            }
        }
    }

    /// <summary>
    /// Canonical BL-044 Low-Stamina Failure Risk Curve (identical for Plant Field Crews &amp; External Contractors):
    /// strictly 0% above 20% stamina; 2% at 20%, 4% at 10%, 10% at 5%, 12% at 4%, 15% at 3%, 18% at 2%, 20% at 1%, 25% at 0%.
    /// </summary>
    public static double ComputeLowStaminaFailureProbability(double staminaPct)
    {
        if (staminaPct > 20.0) return 0.0;
        double s = Math.Clamp(staminaPct, 0.0, 20.0);
        if (s >= 10.0) return 0.04 - ((s - 10.0) / 10.0) * 0.02;
        if (s >= 5.0) return 0.10 - ((s - 5.0) / 5.0) * 0.06;
        if (s >= 4.0) return 0.12 - (s - 4.0) * 0.02;
        if (s >= 3.0) return 0.15 - (s - 3.0) * 0.03;
        if (s >= 2.0) return 0.18 - (s - 2.0) * 0.03;
        if (s >= 1.0) return 0.20 - (s - 1.0) * 0.02;
        return 0.25 - s * 0.05;
    }

    private static void HandleHirePlantCrew(
        EngineTickInput input,
        SimulationWorldState world,
        int maxHireable,
        List<CrewUnitState> roster,
        List<EventEnvelope> emitted)
    {
        var plantCrews = roster.Where(static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE).ToList();
        if (plantCrews.Count >= Math.Max(1, maxHireable))
        {
            emitted.Add(new EventEnvelope(
                EventId: $"crew-hire-cap-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: null,
                EventType: "PLANT_CREW_HIRE_REJECTED",
                Severity: AlarmSeverity.ADVISORY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "CREW-205",
                Summary: $"OPS: Crew hire rejected. Workforce at maximum capacity ({plantCrews.Count}/{maxHireable}).",
                Metadata: new Dictionary<string, string> { ["sensorSource"] = "Site Operations HR & Shift Desk" }));
            return;
        }

        if (world.PlantBessGrid.CashBalanceUsd < PlantCrewHiringCostUsd)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"crew-hire-funds-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: null,
                EventType: "PLANT_CREW_HIRE_REJECTED",
                Severity: AlarmSeverity.ADVISORY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "CREW-205",
                Summary: $"OPS: Crew hire rejected. Insufficient funds (Required: ${PlantCrewHiringCostUsd:N0}. Available: ${world.PlantBessGrid.CashBalanceUsd:N0}).",
                Metadata: new Dictionary<string, string> { ["sensorSource"] = "Site Operations HR & Shift Desk" }));
            return;
        }

        // Allocate next unused PLT-XX slot (re-uses PLT-01 if starter plant-crew-alpha resigned).
        int nextSlot = 1;
        while (roster.Any(c =>
            string.Equals(c.CrewId, nextSlot == 1 ? "plant-crew-alpha" : $"plant-crew-{nextSlot}", StringComparison.OrdinalIgnoreCase)
            || string.Equals(c.CrewId, $"plant-crew-{nextSlot}", StringComparison.OrdinalIgnoreCase)
            || string.Equals(c.EffectiveUnitCode, $"PLT-{nextSlot:D2}", StringComparison.OrdinalIgnoreCase)))
        {
            nextSlot++;
        }

        string phonetic = nextSlot <= PlantCrewDesignations.Length
            ? PlantCrewDesignations[nextSlot - 1]
            : $"Unit {nextSlot}";
        string crewId = nextSlot == 1 ? "plant-crew-alpha" : $"plant-crew-{nextSlot}";
        string unitCode = $"PLT-{nextSlot:D2}";
        string displayName = $"Plant Field Crew {phonetic}";

        int insertIdx = roster.FindLastIndex(static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE);
        var newCrew = new CrewUnitState(
            CrewId: crewId,
            DisplayName: displayName,
            ResourceType: DispatchResourceType.PLANT_WORKFORCE,
            EmergencyAgency: EmergencyAgencyType.NONE,
            EmergencyRole: EmergencyUnitRole.NONE,
            HomeStation: "On-Site Maintenance Bay (Admin HQ)",
            BaseEtaMin: 15,
            Status: CrewOperationalStatus.NOMINAL,
            FatiguePct: 100.0,
            CooldownTicksRemaining: 0,
            AssignedWorkOrderId: null,
            CurrentTaskSummary: "Standby: Ready for dispatch",
            WeatherWindLimitMps: 15.0,
            IsRemoteMutualAid: false,
            UnitCode: unitCode,
            CustomName: null);

        if (insertIdx >= 0) roster.Insert(insertIdx + 1, newCrew);
        else roster.Insert(0, newCrew);

        emitted.Add(new EventEnvelope(
            EventId: $"crew-hired-{crewId}-t{input.Tick}",
            Tick: input.Tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: crewId,
            EventType: "PLANT_CREW_HIRED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "CREW-101",
            Summary: $"OPS: Onboarded {displayName} ({plantCrews.Count + 1}/{maxHireable} plant crews). Onboarding: ${PlantCrewHiringCostUsd:N0}. Payroll: +${ExtraPlantCrewHourlyPayrollUsd:N0}/hr.",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Site Operations HR & Shift Desk",
                ["costUsd"] = PlantCrewHiringCostUsd.ToString(CultureInfo.InvariantCulture),
                ["crewId"] = crewId
            }));
    }

    private static void HandleDismissPlantCrew(
        CommandEnvelope cmd,
        EngineTickInput input,
        List<CrewUnitState> roster,
        List<EventEnvelope> emitted)
    {
        var plantCrews = roster.Where(static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE).ToList();
        if (plantCrews.Count <= 1)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"crew-dismiss-min-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: null,
                EventType: "PLANT_CREW_DISMISS_REJECTED",
                Severity: AlarmSeverity.ADVISORY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "CREW-206",
                Summary: "OPS: Crew dismissal rejected. Minimum 1 on-site plant crew required.",
                Metadata: new Dictionary<string, string> { ["sensorSource"] = "Site Operations HR & Shift Desk" }));
            return;
        }

        CrewUnitState? target = !string.IsNullOrWhiteSpace(cmd.TargetEntityId)
            ? plantCrews.FirstOrDefault(c => string.Equals(c.CrewId, cmd.TargetEntityId, StringComparison.OrdinalIgnoreCase))
            : plantCrews.LastOrDefault(c => c.Status is CrewOperationalStatus.NOMINAL or CrewOperationalStatus.FATIGUED);

        if (target is null || target.Status is CrewOperationalStatus.WORKING or CrewOperationalStatus.EMERGENCY or CrewOperationalStatus.CREW_REST)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"crew-dismiss-busy-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: target?.CrewId,
                EventType: "PLANT_CREW_DISMISS_REJECTED",
                Severity: AlarmSeverity.ADVISORY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "CREW-206",
                Summary: "OPS: Crew dismissal rejected. Crew assigned to active work, emergency, or mandatory rest.",
                Metadata: new Dictionary<string, string> { ["sensorSource"] = "Site Operations HR & Shift Desk" }));
            return;
        }

        roster.RemoveAll(c => string.Equals(c.CrewId, target.CrewId, StringComparison.OrdinalIgnoreCase));
        emitted.Add(new EventEnvelope(
            EventId: $"crew-dismissed-{target.CrewId}-t{input.Tick}",
            Tick: input.Tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: target.CrewId,
            EventType: "PLANT_CREW_DISMISSED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "CREW-102",
            Summary: $"OPS: Dismissed {target.DisplayName} ({plantCrews.Count - 1} plant crew(s) remaining). Payroll reduced by ${ExtraPlantCrewHourlyPayrollUsd:N0}/hr.",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Site Operations HR & Shift Desk",
                ["crewId"] = target.CrewId
            }));
    }

    private static void HandleOrderCrewRest(
        CommandEnvelope cmd,
        EngineTickInput input,
        List<CrewUnitState> roster,
        List<EventEnvelope> emitted)
    {
        string? crewId = !string.IsNullOrWhiteSpace(cmd.TargetEntityId)
            ? cmd.TargetEntityId
            : (cmd.Payload.TryGetValue("crewId", out string? payloadCrewId) ? payloadCrewId : null);

        if (string.IsNullOrWhiteSpace(crewId))
        {
            return;
        }

        int idx = roster.FindIndex(c => string.Equals(c.CrewId, crewId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0)
        {
            return;
        }

        var crew = roster[idx];
        if (crew.ResourceType != DispatchResourceType.PLANT_WORKFORCE)
        {
            return;
        }

        if (crew.Status == CrewOperationalStatus.CREW_REST)
        {
            return;
        }

        if (crew.Status is CrewOperationalStatus.WORKING or CrewOperationalStatus.EMERGENCY)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"crew-rest-busy-{crew.CrewId}-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: crew.CrewId,
                EventType: "CREW_REST_REJECTED",
                Severity: AlarmSeverity.ADVISORY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "CREW-207",
                Summary: $"{crew.DisplayName}: Crew rest rejected. Crew assigned to active task or emergency.",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = "Workforce Fatigue & Safety Compliance Monitor",
                    ["crewId"] = crew.CrewId
                }));
            return;
        }

        // Preserve HomeStation (On-Site Maintenance Bay / Admin HQ) since crew members take personal vehicles home.
        roster[idx] = crew with
        {
            Status = CrewOperationalStatus.CREW_REST,
            CooldownTicksRemaining = MandatoryCrewRestMinutes,
            AssignedWorkOrderId = null,
            AssignedLocationId = null,
            CurrentTaskSummary = $"Mandatory 24-Hour Crew Rest: {FormatRestCountdown(MandatoryCrewRestMinutes)} remaining (5x Fatigue Recovery)"
        };

        emitted.Add(new EventEnvelope(
            EventId: $"crew-rest-start-{crew.CrewId}-t{input.Tick}",
            Tick: input.Tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: crew.CrewId,
            EventType: "CREW_REST_STARTED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "CREW-103",
            Summary: $"{crew.EffectiveUnitCode} ({crew.EffectiveDisplayName}): Mandatory 24-hour crew rest started. Unavailable until rest expires (5x recovery).",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Workforce Fatigue & Safety Compliance Monitor",
                ["crewId"] = crew.CrewId
            }));
    }

    private static void HandleRenamePlantCrew(
        CommandEnvelope cmd,
        EngineTickInput input,
        List<CrewUnitState> roster,
        List<EventEnvelope> emitted)
    {
        string? crewId = !string.IsNullOrWhiteSpace(cmd.TargetEntityId)
            ? cmd.TargetEntityId
            : (cmd.Payload.TryGetValue("crewId", out string? payloadCrewId) ? payloadCrewId : null);

        if (string.IsNullOrWhiteSpace(crewId))
        {
            return;
        }

        int idx = roster.FindIndex(c => string.Equals(c.CrewId, crewId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0)
        {
            return;
        }

        var crew = roster[idx];
        if (crew.ResourceType != DispatchResourceType.PLANT_WORKFORCE)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"crew-rename-rej-{crew.CrewId}-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: crew.CrewId,
                EventType: "PLANT_CREW_RENAME_REJECTED",
                Severity: AlarmSeverity.ADVISORY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "CREW-208",
                Summary: $"{crew.EffectiveUnitCode}: Crew rename rejected. Custom names apply only to on-site plant field crews.",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = "Site Operations HR & Shift Desk",
                    ["crewId"] = crew.CrewId
                }));
            return;
        }

        cmd.Payload.TryGetValue("customName", out string? rawName);
        string? sanitized = CrewUnitState.SanitizeCustomName(rawName);
        string unitCode = crew.EffectiveUnitCode;
        var updated = crew with { UnitCode = unitCode, CustomName = sanitized };
        roster[idx] = updated;

        string summary = sanitized is null
            ? $"{unitCode}: Custom crew name cleared. Reverted to default designation ({crew.DisplayName})."
            : $"{unitCode}: Plant crew display name updated to \"{sanitized}\".";

        emitted.Add(new EventEnvelope(
            EventId: $"crew-renamed-{crew.CrewId}-t{input.Tick}",
            Tick: input.Tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: crew.CrewId,
            EventType: "PLANT_CREW_RENAMED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "CREW-105",
            Summary: summary,
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Site Operations HR & Shift Desk",
                ["crewId"] = crew.CrewId,
                ["unitCode"] = unitCode,
                ["customName"] = sanitized ?? string.Empty
            }));
    }

    private static string FormatRestCountdown(int remainingMinutes)
    {
        int clamped = Math.Max(0, remainingMinutes);
        int hours = clamped / 60;
        int mins = clamped % 60;
        return $"{hours:D2}h {mins:D2}m";
    }
}
