using System.Globalization;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.WorkFleetEmergency;

public sealed partial class WorkFleetEmergencyEngine
{
    private bool TryAdvanceActiveOrReturningWorkOrder(
        List<WorkOrderRecord> orders,
        int i,
        List<CrewUnitState> roster,
        SimulationWorldState world,
        WeatherSiteState weather,
        WorkEmergencyState prev,
        EngineTickInput input,
        int stepMinutes,
        int currentDay,
        bool debugForceCompleteAll,
        bool isEmergencySafetyInspection,
        TurbineUnitState? targetTurbine,
        ElectricalAssetState? targetElec,
        Dictionary<string, CrewExperienceInternalState> crewExperienceMap,
        Dictionary<string, CrewBurnoutInternalState> crewBurnoutMap,
        WorkforceUpgradeModifiers upgradeMods,
        double payrollMult,
        List<int> oshaViolationDays,
        List<EventEnvelope> emitted,
        ref int orderIndex,
        ref AuthorityFineNotice? pendingFine)
    {
        var wo = orders[i];
        if (wo.Status == WorkOrderStatus.IN_PROGRESS)
        {
            if (isEmergencySafetyInspection)
            {
                AdvancePlantSafetyInspectionOrder(
                    orders,
                    i,
                    roster,
                    world,
                    weather,
                    input.Tick,
                    stepMinutes,
                    debugForceCompleteAll,
                    input.Rng,
                    emitted);
                return true;
            }
            if (weather.SafeSiteSecurity.ShelterInPlaceActive
                && wo.ResourceType != DispatchResourceType.EMERGENCY_SERVICES
                && !IsWeatherBureauForecastTemplate(wo.TemplateId))
            {
                return true;
            }
            if (wo.RequiresHeavyCrane && !weather.CraneMobilizationAllowed)
            {
                // High wind / wave gate safely pauses active heavy lift while crane accrues weather standby.
                return true;
            }

            // Multi-stage Fire Department lifecycle: Phase 1 Active Suppression -> Phase 2 Overhaul & Smoke Clearing -> DEMOBILIZING -> RETURNING -> COMPLETED.
            if (wo.EmergencyAgency == EmergencyAgencyType.FIRE && wo.FireSuppressionCompleted)
            {
                int remOverhaul = debugForceCompleteAll ? 0 : Math.Max(0, wo.FireOverhaulTicksRemaining - stepMinutes);
                if (remOverhaul > 0)
                {
                    orders[i] = wo with
                    {
                        FireOverhaulTicksRemaining = remOverhaul,
                        StatusReasonCode = WorkOrderStatusReason.FIRE_OVERHAUL_AND_SMOKE_CLEARING
                    };
                    return true;
                }

                emitted.Add(new EventEnvelope(
                    EventId: $"fire-ovhl-done-{wo.WorkOrderId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: wo.TargetEntityId,
                    EventType: "FIRE_OVERHAUL_COMPLETE",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "FIRE-102",
                    Summary: $"{wo.TargetEntityId}: Fire overhaul, hot-spot thermal checks, and smoke clearing complete. Apparatus demobilizing and packing gear.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Fire Department Incident Command",
                        ["workOrderId"] = wo.WorkOrderId
                    }));

                if (debugForceCompleteAll)
                {
                    orders[i] = wo with
                    {
                        Status = WorkOrderStatus.COMPLETED,
                        RemainingWorkTicks = 0,
                        FireOverhaulTicksRemaining = 0,
                        RemainingDemobTicks = 0,
                        RemainingReturnTicks = 0,
                        StatusReasonCode = WorkOrderStatusReason.NONE
                    };
                    ReleaseAssignedCrew(roster, wo, completedWork: true, input.Tick, emitted);
                    emitted.Add(new EventEnvelope(
                        EventId: $"fire-rel-{wo.WorkOrderId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: wo.TargetEntityId,
                        EventType: "FIRE_SCENE_RELEASED",
                        Severity: AlarmSeverity.ADVISORY,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "FIRE-100",
                        Summary: $"{wo.TargetEntityId}: Fire apparatus demobilized and released scene. Safe for operator post-incident inspection and maintenance crews.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "Fire Department Incident Command",
                            ["workOrderId"] = wo.WorkOrderId
                        }));
                    return true;
                }

                var fireTpl = DispatchCatalog.FindTemplate(wo.TemplateId, _catalog);
                int fireDemobTicks = Math.Max(60, fireTpl?.EffectiveDemobilizationBaseMinutes ?? 60);
                orders[i] = wo with
                {
                    Status = WorkOrderStatus.DEMOBILIZING,
                    RemainingWorkTicks = 0,
                    FireOverhaulTicksRemaining = 0,
                    RemainingDemobTicks = fireDemobTicks,
                    RemainingReturnTicks = 15,
                    StatusReasonCode = WorkOrderStatusReason.NONE
                };
                UpdateCrewTaskSummary(roster, wo.AssignedCrewId, $"Fire: Packing Gear / Demobilizing @ {wo.TargetEntityId}");
                return true;
            }

            int remaining = debugForceCompleteAll ? 0 : Math.Max(0, wo.RemainingWorkTicks - stepMinutes);
            if (remaining == 0)
            {
                double assignedFatigue = roster.FirstOrDefault(c => string.Equals(c.CrewId, wo.AssignedCrewId, StringComparison.OrdinalIgnoreCase))?.FatiguePct ?? prev.CrewFatiguePct;

                if (wo.ResourceType == DispatchResourceType.EMERGENCY_SERVICES || wo.WorkType == WorkOrderType.EMERGENCY_RESCUE_RESPONSE)
                {
                    if (wo.EmergencyAgency == EmergencyAgencyType.FIRE)
                    {
                        bool isBessFire = ElectricalAssetTargetNormalizer.IsBessPowerTarget(wo.TargetEntityId) && world.PlantBessGrid.BessFireDamageActive;
                        bool activeFireAtTarget = targetElec?.FireActive == true || targetTurbine?.NacelleFireActive == true || isBessFire;
                        int overhaulTicks = debugForceCompleteAll
                            ? 0
                            : (string.Equals(wo.TemplateId, "es-fire-wildfire", StringComparison.OrdinalIgnoreCase)
                                ? 120
                                : (activeFireAtTarget ? 180 : 30));

                        emitted.Add(new EventEnvelope(
                            EventId: $"ems-done-{wo.WorkOrderId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                            TargetEntityId: wo.TargetEntityId,
                            EventType: "EMERGENCY_RESCUE_COMPLETED",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "FIRE-101",
                            Summary: $"{wo.TargetEntityId}: {wo.AssignedCrewName ?? "Fire Department"} extinguished active fire ({wo.DisplayTitle ?? "Fire Suppression"}). {(overhaulTicks > 0 ? $"Transitioning to overhaul, hot-spot monitoring, and smoke clearing ({overhaulTicks} min)." : "Scene stabilized.")}",
                            Metadata: new Dictionary<string, string>
                            {
                                ["sensorSource"] = "Fire Department Incident Command",
                                ["workOrderId"] = wo.WorkOrderId,
                                ["emergencyAgency"] = wo.EmergencyAgency.ToString(),
                                ["emergencyRole"] = wo.EmergencyRole.ToString()
                            }));

                        if (overhaulTicks > 0)
                        {
                            orders[i] = wo with
                            {
                                RemainingWorkTicks = 0,
                                FireSuppressionCompleted = true,
                                FireOverhaulTicksRemaining = overhaulTicks,
                                StatusReasonCode = WorkOrderStatusReason.FIRE_OVERHAUL_AND_SMOKE_CLEARING
                            };
                            UpdateCrewTaskSummary(roster, wo.AssignedCrewId, $"Fire Overhaul & Smoke Clearing @ {wo.TargetEntityId}");
                        }
                        else
                        {
                            orders[i] = wo with
                            {
                                Status = WorkOrderStatus.COMPLETED,
                                RemainingWorkTicks = 0,
                                FireSuppressionCompleted = true,
                                FireOverhaulTicksRemaining = 0,
                                StatusReasonCode = WorkOrderStatusReason.NONE
                            };
                            ReleaseAssignedCrew(roster, wo, completedWork: true, input.Tick, emitted);
                        }
                        return true;
                    }

                    orders[i] = wo with { Status = WorkOrderStatus.COMPLETED, RemainingWorkTicks = 0 };
                    ReleaseAssignedCrew(roster, wo, completedWork: true, input.Tick, emitted);
                    string agencyCode = wo.EmergencyAgency switch
                    {
                        EmergencyAgencyType.POLICE => "POL-100",
                        EmergencyAgencyType.SAR => "SAR-100",
                        _ => "EMS-100"
                    };
                    emitted.Add(new EventEnvelope(
                        EventId: $"ems-done-{wo.WorkOrderId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: wo.TargetEntityId,
                        EventType: "EMERGENCY_RESCUE_COMPLETED",
                        Severity: AlarmSeverity.ADVISORY,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: agencyCode,
                        Summary: $"{wo.TargetEntityId}: {wo.AssignedCrewName ?? "Emergency Response"} completed incident intervention ({wo.DisplayTitle ?? wo.EmergencyAgency.ToString()}). Scene stabilized.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "Emergency Response Command (Police / Fire / EMS / SAR)",
                            ["workOrderId"] = wo.WorkOrderId,
                            ["emergencyAgency"] = wo.EmergencyAgency.ToString(),
                            ["emergencyRole"] = wo.EmergencyRole.ToString()
                        }));
                    return true;
                }

                // PACS exit fires ONLY when hands-on work finishes and ONLY for jobs where crews exited vehicles into a work zone.
                if (wo.RequiresVehicleExit && !IsWeatherBureauForecastTemplate(wo.TemplateId))
                {
                    EmitAuthorizedCrewPacsAndObservations(
                        wo,
                        input.Tick,
                        weather,
                        emitted,
                        isExit: true,
                        crewFatiguePct: assignedFatigue,
                        fatigueRoll01: input.Rng.DeriveSubstream($"crew-pacs-{wo.WorkOrderId}").NextUnitDouble());
                }

                // BL-110 unified multi-factor field work quality risk (complexity, grade, XP, stamina, burnout, urgency, upgrades, weather).
                bool skipXp = false;
                var woTemplate = DispatchCatalog.FindTemplate(wo.TemplateId, _catalog);
                var assignedUnit = roster.FirstOrDefault(c => string.Equals(c.CrewId, wo.AssignedCrewId, StringComparison.OrdinalIgnoreCase));
                if (wo.ResourceType is DispatchResourceType.PLANT_WORKFORCE or DispatchResourceType.EXTERNAL_CONTRACTOR
                    && assignedUnit is not null
                    && !IsWeatherBureauForecastTemplate(wo.TemplateId)
                    && !IsPostIncidentSafetyInspection(wo.TemplateId, wo.WorkType))
                {
                    double crewXp = crewExperienceMap.TryGetValue(assignedUnit.CrewId, out var xpRec) ? xpRec.ExperienceXp : 0.0;
                    double crewBurnout = crewBurnoutMap.TryGetValue(assignedUnit.CrewId, out var brRec) ? brRec.BurnoutPct : 0.0;
                    var quality = EvaluateWorkQualityRisk(wo, woTemplate, assignedUnit, crewXp, crewBurnout, weather, upgradeMods);
                    var qualityRng = input.Rng.DeriveSubstream($"crew-quality-{wo.WorkOrderId}");
                    if (quality.CombinedRiskProb > 0.0 && qualityRng.NextUnitDouble() < quality.CombinedRiskProb)
                    {
                        skipXp = true;
                        bool isYawBrakeTpl = string.Equals(wo.TemplateId, "pw-yaw-brake-service", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(wo.TemplateId, "pw-fleet-yaw-brake-service", StringComparison.OrdinalIgnoreCase);

                        if (quality.Complexity == TaskComplexityTier.COMPLEX && isYawBrakeTpl)
                        {
                            // Deferred BL-111 hook: appears completed, silently leaves caliper drag active with 0 XP.
                            emitted.Add(new EventEnvelope(
                                EventId: $"int-yaw-botch-{wo.WorkOrderId}-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                                TargetEntityId: wo.TargetEntityId,
                                EventType: "INTERNAL_YAW_BRAKE_BOTCH",
                                Severity: AlarmSeverity.INFO,
                                Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                                AlarmCode: null,
                                Summary: "Internal yaw brake caliper drag defect handoff.",
                                Metadata: new Dictionary<string, string>
                                {
                                    ["workOrderId"] = wo.WorkOrderId,
                                    ["templateId"] = wo.TemplateId ?? string.Empty
                                }));
                        }
                        else if (quality.Complexity == TaskComplexityTier.COMPLEX
                            && qualityRng.NextUnitDouble() < 0.55
                            && wo.TargetEntityId.StartsWith("TUR-", StringComparison.OrdinalIgnoreCase))
                        {
                            string defectType = wo.TargetSubsystem == WorkOrderSubsystem.NACELLE_HOUSING_SEAL
                                ? "INCOMPLETE_SEAL"
                                : (IsSensorOrControllerTemplate(wo.TemplateId)
                                    ? "UNCALIBRATED_SENSOR"
                                    : "IMPROPER_TORQUE_ALIGNMENT");
                            emitted.Add(new EventEnvelope(
                                EventId: $"int-skill-def-{wo.WorkOrderId}-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                                TargetEntityId: wo.TargetEntityId,
                                EventType: "INTERNAL_SKILL_LATENT_DEFECT",
                                Severity: AlarmSeverity.INFO,
                                Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                                AlarmCode: null,
                                Summary: "Internal latent maintenance defect handoff.",
                                Metadata: new Dictionary<string, string>
                                {
                                    ["workOrderId"] = wo.WorkOrderId,
                                    ["targetSubsystem"] = wo.TargetSubsystem.ToString(),
                                    ["defectType"] = defectType
                                }));
                        }
                        else
                        {
                            bool equipDamage = (quality.Complexity == TaskComplexityTier.COMPLEX && quality.SkillGap > 0)
                                || (quality.LowStaminaZoneActive && qualityRng.NextUnitDouble() >= 0.50);
                            orders[i] = wo with
                            {
                                Status = WorkOrderStatus.ABORTED_FAILED,
                                RemainingWorkTicks = 0,
                                StatusReasonCode = equipDamage
                                    ? WorkOrderStatusReason.ABORTED_FATIGUE_DAMAGE
                                    : WorkOrderStatusReason.FAILED_CREW_FATIGUE,
                                StatusReasonMetric = null
                            };
                            ReleaseAssignedCrew(roster, wo, completedWork: true, input.Tick, emitted);
                            if (equipDamage)
                            {
                                emitted.Add(new EventEnvelope(
                                    EventId: $"wo-fat-dmg-{wo.WorkOrderId}-t{input.Tick}",
                                    Tick: input.Tick,
                                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                                    TargetEntityId: wo.TargetEntityId,
                                    EventType: "CREW_FATIGUE_EQUIPMENT_DAMAGE",
                                    Severity: AlarmSeverity.WARNING,
                                    Visibility: EventVisibility.PLAYER_SCADA,
                                    AlarmCode: "WO-302",
                                    Summary: $"{wo.TargetEntityId}: Workmanship incident. {wo.AssignedCrewName ?? wo.ResourceType.ToString()} damaged equipment during {wo.DisplayTitle ?? wo.WorkType.ToString()}. Order aborted.",
                                    Metadata: new Dictionary<string, string>
                                    {
                                        ["sensorSource"] = "Field Operations Safety & Quality Audit",
                                        ["workOrderId"] = wo.WorkOrderId,
                                        ["targetSubsystem"] = wo.TargetSubsystem.ToString(),
                                        ["crewStaminaPct"] = assignedFatigue.ToString("F1", CultureInfo.InvariantCulture)
                                    }));
                                emitted.Add(new EventEnvelope(
                                    EventId: $"int-fat-dmg-{wo.WorkOrderId}-t{input.Tick}",
                                    Tick: input.Tick,
                                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                                    TargetEntityId: wo.TargetEntityId,
                                    EventType: "INTERNAL_FATIGUE_EQUIPMENT_DAMAGE",
                                    Severity: AlarmSeverity.INFO,
                                    Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                                    AlarmCode: null,
                                    Summary: "Internal equipment damage handoff.",
                                    Metadata: new Dictionary<string, string>
                                    {
                                        ["targetSubsystem"] = wo.TargetSubsystem.ToString(),
                                        ["healthPenaltyPct"] = "10.0"
                                    }));
                            }
                            else
                            {
                                string alarmCode = quality.LowStaminaZoneActive && quality.SkillGap == 0 ? "WO-301" : "WO-303";
                                string eventType = alarmCode == "WO-301" ? "WORK_ORDER_FAILED_FATIGUE" : "WORK_ORDER_FAILED_QUALITY";
                                emitted.Add(new EventEnvelope(
                                    EventId: $"wo-qual-fail-{wo.WorkOrderId}-t{input.Tick}",
                                    Tick: input.Tick,
                                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                                    TargetEntityId: wo.TargetEntityId,
                                    EventType: eventType,
                                    Severity: AlarmSeverity.WARNING,
                                    Visibility: EventVisibility.PLAYER_SCADA,
                                    AlarmCode: alarmCode,
                                    Summary: $"{wo.TargetEntityId}: Incomplete work. {wo.AssignedCrewName ?? wo.ResourceType.ToString()} unable to complete {wo.DisplayTitle ?? wo.WorkType.ToString()}; rework required.",
                                    Metadata: new Dictionary<string, string>
                                    {
                                        ["sensorSource"] = "Field Operations Safety & Quality Audit",
                                        ["workOrderId"] = wo.WorkOrderId,
                                        ["crewStaminaPct"] = assignedFatigue.ToString("F1", CultureInfo.InvariantCulture)
                                    }));
                            }
                            return true;
                        }
                    }
                }

                if (!skipXp)
                {
                    AwardCrewExperienceAndCheckPromotion(
                        roster,
                        crewExperienceMap,
                        wo,
                        woTemplate?.TaskComplexityTier ?? TaskComplexityTier.INTERMEDIATE,
                        upgradeMods,
                        payrollMult,
                        input.Tick,
                        emitted);
                }

                bool isDeskCall = IsWeatherBureauForecastTemplate(wo.TemplateId);
                var (demobTicks, returnTicks) = (debugForceCompleteAll || isDeskCall)
                    ? (0, 0)
                    : RollDemobAndReturnTicks(wo, _catalog, weather.RoadTransitMultiplier, input.Rng.DeriveSubstream($"demob-ret-{wo.WorkOrderId}"));

                if (demobTicks > 0)
                {
                    orders[i] = wo with
                    {
                        Status = WorkOrderStatus.DEMOBILIZING,
                        RemainingWorkTicks = 0,
                        RemainingDemobTicks = demobTicks,
                        RemainingReturnTicks = returnTicks
                    };
                    UpdateCrewTaskSummary(roster, wo.AssignedCrewId, $"Packing Up / Demobilizing @ {wo.TargetEntityId}");
                }
                else if (returnTicks > 0)
                {
                    orders[i] = wo with
                    {
                        Status = WorkOrderStatus.RETURNING,
                        RemainingWorkTicks = 0,
                        RemainingDemobTicks = 0,
                        RemainingReturnTicks = returnTicks
                    };
                    UpdateCrewTaskSummary(roster, wo.AssignedCrewId, $"En Route to Maintenance Bay (from {wo.TargetEntityId})");
                }
                else
                {
                    orders[i] = wo with
                    {
                        Status = WorkOrderStatus.COMPLETED,
                        RemainingWorkTicks = 0,
                        RemainingDemobTicks = 0,
                        RemainingReturnTicks = 0
                    };
                    ReleaseAssignedCrew(roster, wo, completedWork: true, input.Tick, emitted);
                }

                string lotoClearNote = wo.RequiresLoto
                    ? (demobTicks > 0
                        ? " Crew exited work zone; equipment pack-up and demobilization in progress."
                        : " All personnel and tools clear of work zone.")
                    : string.Empty;

                var completedMeta = new Dictionary<string, string>
                {
                    ["sensorSource"] = "Field Maintenance Crew Completion Report",
                    ["workOrderId"] = wo.WorkOrderId,
                    ["templateId"] = wo.TemplateId ?? string.Empty,
                    ["targetSubsystem"] = wo.TargetSubsystem.ToString(),
                    ["workType"] = wo.WorkType.ToString(),
                    ["lotoScope"] = wo.LotoScope.ToString(),
                    ["costUsd"] = wo.UpfrontCostSettled ? "0" : wo.EstimatedCostUsd.ToString(CultureInfo.InvariantCulture),
                    ["resourceType"] = wo.ResourceType.ToString(),
                    ["priority"] = wo.Priority.ToString(),
                    ["crewStaminaPct"] = assignedFatigue.ToString("F1", CultureInfo.InvariantCulture)
                };
                if (!string.IsNullOrWhiteSpace(wo.TargetSensorId))
                {
                    completedMeta["targetSensorId"] = wo.TargetSensorId;
                }
                if (!string.IsNullOrWhiteSpace(wo.TargetControllerModuleId))
                {
                    completedMeta["targetControllerModuleId"] = wo.TargetControllerModuleId;
                }
                if (wo.UpfrontCostSettled)
                {
                    completedMeta["upfrontCostSettled"] = "true";
                }
                if (wo.PhaseIndex.HasValue)
                {
                    completedMeta["phaseIndex"] = wo.PhaseIndex.Value.ToString(CultureInfo.InvariantCulture);
                }
                if (wo.PhaseTotalCount.HasValue)
                {
                    completedMeta["phaseTotalCount"] = wo.PhaseTotalCount.Value.ToString(CultureInfo.InvariantCulture);
                }

                if (IsSecurityDispatchTemplate(wo.TemplateId))
                {
                    ExecuteSecurityDispatchCompletion(wo, world, input, emitted);
                }
                else if (isDeskCall)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"int-wx-fcst-req-{wo.WorkOrderId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: "MET-001",
                        EventType: "INTERNAL_WEATHER_FORECAST_REQUESTED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                        AlarmCode: null,
                        Summary: "Control-room request for NWS WFO 72-hour site weather forecast briefing.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["workOrderId"] = wo.WorkOrderId,
                            ["templateId"] = wo.TemplateId ?? string.Empty
                        }));
                }
                else if (string.Equals(wo.TemplateId, "ec-bess-rack-cell-refresh", StringComparison.OrdinalIgnoreCase))
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"bess-rfrh-done-{wo.WorkOrderId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: wo.TargetEntityId,
                        EventType: "BESS_RACK_CELLS_REFRESHED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                        AlarmCode: null,
                        Summary: $"{wo.TargetEntityId}: BESS rack LFP cell module refresh work order completed.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["workOrderId"] = wo.WorkOrderId,
                            ["rackId"] = wo.TargetEntityId
                        }));
                }

                if (string.Equals(wo.TemplateId, "ec-turbine-oem-retrofit", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(wo.MajorComponentName))
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"rtrf-done-{wo.WorkOrderId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: wo.TargetEntityId,
                        EventType: "TURBINE_RETROFIT_INSTALLED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                        AlarmCode: null,
                        Summary: $"{wo.TargetEntityId}: OEM hardware retrofit {wo.MajorComponentName} installation completed.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["workOrderId"] = wo.WorkOrderId,
                            ["retrofitId"] = wo.MajorComponentName
                        }));
                }

                if (string.Equals(wo.TemplateId, "pw-emergency-safety-inspection", StringComparison.OrdinalIgnoreCase)
                    && !isEmergencySafetyInspection)
                {
                    ExecutePerAssetPostIncidentSurvey(orders, i, world, weather, input.Tick, ref orderIndex, emitted);
                }

                string completionCostPart = wo.EstimatedCostUsd > 0.0
                    ? (wo.UpfrontCostSettled
                        ? $" (${wo.EstimatedCostUsd:N0}, paid upfront)"
                        : $" (${wo.EstimatedCostUsd:N0})")
                    : string.Empty;

                emitted.Add(new EventEnvelope(
                    EventId: $"wo-done-{wo.WorkOrderId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: wo.TargetEntityId,
                    EventType: "WORK_ORDER_COMPLETED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "WO-200",
                    Summary: $"{wo.TargetEntityId}: {wo.AssignedCrewName ?? "Crew"} completed {wo.DisplayTitle ?? wo.WorkType.ToString()}{completionCostPart}.{lotoClearNote}",
                    Metadata: completedMeta));

                if (wo.RequiresLoto && demobTicks <= 0)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"loto-clear-ready-{wo.WorkOrderId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: wo.TargetEntityId,
                        EventType: "WORK_ORDER_CREW_CLEAR",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "LOTO-102",
                        Summary: $"{wo.TargetEntityId}: Crew signed off and clear of hazard zone ({wo.WorkOrderId}). Zero personnel in LOTO zone.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "Field Crew Safety Tag / Site LOTO Registry",
                            ["workOrderId"] = wo.WorkOrderId
                        }));
                }
            }
            else
            {
                bool isBessOverhaul = string.Equals(wo.TemplateId, "ec-bess-rack-cell-refresh", StringComparison.OrdinalIgnoreCase);
                int? nextPhaseIndex = wo.PhaseIndex ?? (isBessOverhaul ? 1 : null);
                int? nextPhaseTotal = wo.PhaseTotalCount ?? (isBessOverhaul ? 2 : null);
                if (isBessOverhaul)
                {
                    var rfrhTpl = DispatchCatalog.FindTemplate(wo.TemplateId, _catalog);
                    int totalDur = rfrhTpl is not null
                        ? DispatchPricingPolicy.ComputeEffectiveWorkDurationTicks(rfrhTpl.WorkDurationTicks, wo.Priority)
                        : 8640;
                    int halfDur = Math.Max(1, totalDur / 2);
                    int desiredPhase = remaining <= halfDur ? 2 : 1;
                    if (nextPhaseIndex != desiredPhase)
                    {
                        nextPhaseIndex = desiredPhase;
                        nextPhaseTotal = 2;
                        string phaseTask = desiredPhase == 1
                            ? $"Phase 1/2: Damaged Rack Removal & Disposal @ {wo.TargetEntityId}"
                            : $"Phase 2/2: Replacement Install, Commissioning & 45% Bank Equalization @ {wo.TargetEntityId}";
                        UpdateCrewTaskSummary(roster, wo.AssignedCrewId, phaseTask);
                    }
                }

                orders[i] = wo with
                {
                    RemainingWorkTicks = remaining,
                    PhaseIndex = nextPhaseIndex,
                    PhaseTotalCount = nextPhaseTotal
                };
            }
            return true;
        }

        // 3F. DEMOBILIZING: Crew exited work zone (PACS Exit logged, repair applied) and is packing up tools/equipment before rolling back.
        // Removing LOTO in this window triggers an escalating non-injury, non-damage OSHA Procedural Violation ($15k -> $30k -> $50k).
        if (wo.Status == WorkOrderStatus.DEMOBILIZING)
        {
            if (wo.RequiresLoto
                && !wo.OshaProceduralViolationLogged
                && !IsLocationLotoReady(wo, targetTurbine, targetElec, world.PlantBessGrid))
            {
                HandleOshaProceduralLotoViolation(
                    wo,
                    input.Tick,
                    currentDay,
                    oshaViolationDays,
                    emitted,
                    ref pendingFine);
                wo = wo with { OshaProceduralViolationLogged = true };
                orders[i] = wo;
            }

            int remDemob = Math.Max(0, wo.RemainingDemobTicks - stepMinutes);
            if (remDemob > 0)
            {
                orders[i] = wo with { RemainingDemobTicks = remDemob };
                return true;
            }

            // Pack-up finished -> crew is now EN ROUTE back to maintenance bay; LOTO is now safe to remove!
            if (wo.RemainingReturnTicks > 0)
            {
                orders[i] = wo with { Status = WorkOrderStatus.RETURNING, RemainingDemobTicks = 0 };
                UpdateCrewTaskSummary(roster, wo.AssignedCrewId, $"En Route to Maintenance Bay (from {wo.TargetEntityId})");
            }
            else
            {
                orders[i] = wo with { Status = WorkOrderStatus.COMPLETED, RemainingDemobTicks = 0, RemainingReturnTicks = 0 };
                ReleaseAssignedCrew(roster, wo, completedWork: true, input.Tick, emitted);
            }

            if (wo.EmergencyAgency == EmergencyAgencyType.FIRE)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"fire-rel-{wo.WorkOrderId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: wo.TargetEntityId,
                    EventType: "FIRE_SCENE_RELEASED",
                    Severity: AlarmSeverity.ADVISORY,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "FIRE-100",
                    Summary: $"{wo.TargetEntityId}: Fire apparatus demobilized and released scene. Safe for operator post-incident inspection and maintenance crews.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Fire Department Incident Command",
                        ["workOrderId"] = wo.WorkOrderId
                    }));
            }

            if (wo.RequiresLoto)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"loto-clear-ready-{wo.WorkOrderId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: wo.TargetEntityId,
                    EventType: "WORK_ORDER_CREW_CLEAR",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "LOTO-102",
                    Summary: $"{wo.TargetEntityId}: {wo.AssignedCrewName ?? "Crew"} completed demobilization and departed site ({wo.WorkOrderId}). Zero personnel in LOTO zone.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Field Crew Safety Tag / Site LOTO Registry",
                        ["workOrderId"] = wo.WorkOrderId
                    }));
            }
            return true;
        }

        // 3G. RETURNING: Crew is en route back to the maintenance bay / depot. LOTO removal is 100% safe here.
        if (wo.Status == WorkOrderStatus.RETURNING)
        {
            int remReturn = Math.Max(0, wo.RemainingReturnTicks - stepMinutes);
            if (remReturn > 0)
            {
                orders[i] = wo with { RemainingReturnTicks = remReturn };
                return true;
            }

            bool abortedReturn = wo.StatusReasonCode is WorkOrderStatusReason.ABORTED_EMERGENCY_EVACUATION
                or WorkOrderStatusReason.ABORTED_FATIGUE_DAMAGE
                or WorkOrderStatusReason.FAILED_SAFETY_INSPECTION_HAZARD;
            orders[i] = wo with
            {
                Status = abortedReturn ? WorkOrderStatus.ABORTED_FAILED : WorkOrderStatus.COMPLETED,
                RemainingReturnTicks = 0
            };
            ReleaseAssignedCrew(roster, wo, completedWork: !abortedReturn, input.Tick, emitted);
            return true;
        }
        return false;
    }
}
