using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.Chaos;

public sealed partial class ChaosEngine
{
    private void EmitEventNow(
        EventDefinition evDef,
        string firedSource,
        string? explicitTargetId,
        long tick,
        IReadOnlyList<TurbineUnitState> turbines,
        ISeededRng eventRng,
        ref double currentStress,
        List<ActiveHiddenRootCause> activeRecords,
        List<string> activeIds,
        List<EventRuntimeTracker> trackers,
        List<EventEnvelope> emitted,
        bool immediate = false)
    {
        string zoneScope = string.IsNullOrWhiteSpace(evDef.ZoneScope) ? "site-wide" : evDef.ZoneScope;
        int trackerIdx = trackers.FindIndex(t =>
            string.Equals(t.EventId, evDef.EventId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(t.ZoneScope, zoneScope, StringComparison.OrdinalIgnoreCase));
        var tracker = trackerIdx >= 0
            ? trackers[trackerIdx]
            : new EventRuntimeTracker(evDef.EventId, zoneScope);

        string targetId = !string.IsNullOrWhiteSpace(explicitTargetId)
            ? explicitTargetId
            : (zoneScope == "turbine-unit" && turbines.Count > 0
                ? SelectEligibleEventTurbine(evDef, turbines, immediate, eventRng).TurbineId
                : zoneScope);

        string causeKey = $"{evDef.EventId}:{targetId}";
        if (!activeIds.Contains(causeKey))
        {
            activeIds.Add(causeKey);
            activeRecords.Add(new ActiveHiddenRootCause(
                InstanceId: $"cause-{evDef.EventId}-{targetId}-t{tick}",
                RuleId: evDef.EventId,
                TargetEntityId: targetId,
                RequiredWorkOrderSubsystem: evDef.ResolutionCriteria.RequiredWorkOrderSubsystem,
                SurfaceAlarmCode: evDef.SurfaceSymptom.AlarmCode,
                SurfaceAlarmText: evDef.SurfaceSymptom.ScadaAlarmText,
                ClearedByControllerReboot: evDef.SurfaceSymptom.ClearedByControllerReboot,
                IngressProgress: 1.0));
        }

        int cooldownTicks = Math.Max(0, evDef.CooldownGameDays) * TicksPerGameDay;
        var updatedTracker = tracker with
        {
            TriggerCount = tracker.TriggerCount + 1,
            CooldownTicksRemaining = cooldownTicks,
            LastTriggeredTick = tick,
            LastTriggerSource = firedSource,
            Active = true,
            Flags = new Dictionary<string, string>
            {
                ["lastTargetEntityId"] = targetId,
                ["mapId"] = _mapId,
                ["climateZone"] = _environment.ClimateZone
            }
        };

        if (trackerIdx >= 0)
        {
            trackers[trackerIdx] = updatedTracker;
        }
        else
        {
            trackers.Add(updatedTracker);
        }

        currentStress += evDef.StressWeight;

        emitted.Add(EventEnvelope.CreateInternal(
            eventId: $"chaos-event-{evDef.EventId}-t{tick}",
            tick: tick,
            sourceEngine: EngineId.CHAOS_ENGINE,
            targetEntityId: targetId,
            eventType: "CHAOS_EVENT_TRIGGERED",
            metadata: new Dictionary<string, string>
            {
                ["eventId"] = evDef.EventId,
                ["zoneScope"] = zoneScope,
                ["triggerSource"] = firedSource,
                ["cooldownGameDays"] = evDef.CooldownGameDays.ToString()
            },
            visibility: EventVisibility.DEV_DIAGNOSTIC_ONLY));

        EmitPlayerOutputDirectives(evDef.PlayerOutputs, evDef.EventId, targetId, tick, immediate, emitted);

        if (IsSecurityEventId(evDef.EventId))
        {
            string chosenZone = evDef.EventId.ToLowerInvariant() switch
            {
                "community-protest-escalation" => "GAT-001",
                "ot-network-lateral-probe" => "ADM-001",
                "wayward-hunter-false-alarm" => "FNC-002",
                "lost-mountain-hiker" => "FNC-001",
                "wayward-sailboat-exclusion-breach" => "SUB-001",
                "urban-explorer-trespass" => eventRng.NextUnitDouble() < 0.5 ? "FNC-001" : "FNC-002",
                _ => string.Equals(firedSource, "LOW_PUBLIC_SENTIMENT", StringComparison.OrdinalIgnoreCase)
                    ? "GAT-001"
                    : new[] { "FNC-001", "FNC-002", "GAT-002", "GAT-001", "ADM-001" }[(int)(eventRng.NextUnitDouble() * 5) % 5]
            };
            string targetAsset = !string.IsNullOrWhiteSpace(explicitTargetId)
                ? explicitTargetId
                : (turbines.Count > 0
                    ? turbines[(int)(eventRng.NextUnitDouble() * turbines.Count) % turbines.Count].TurbineId
                    : "SUB-001");

            emitted.Add(EventEnvelope.CreateInternal(
                eventId: $"int-sec-trig-{evDef.EventId}-t{tick}",
                tick: tick,
                sourceEngine: EngineId.CHAOS_ENGINE,
                targetEntityId: chosenZone,
                eventType: "INTERNAL_SECURITY_INCIDENT_TRIGGER",
                metadata: new Dictionary<string, string>
                {
                    ["eventId"] = evDef.EventId,
                    ["zoneId"] = chosenZone,
                    ["targetEntityId"] = targetAsset,
                    ["triggerSource"] = firedSource
                }));
        }
        else if (string.Equals(evDef.EventId, "rain-nacelle-seal-ground-fault", StringComparison.OrdinalIgnoreCase)
            && string.Equals(firedSource, "DEBUG_TRIGGER", StringComparison.OrdinalIgnoreCase))
        {
            emitted.Add(EventEnvelope.CreateInternal(
                eventId: $"chaos-dbg-seepage-{targetId}-t{tick}",
                tick: tick,
                sourceEngine: EngineId.CHAOS_ENGINE,
                targetEntityId: targetId,
                eventType: "INTERNAL_GROUND_FAULT_TRIGGER",
                metadata: new Dictionary<string, string>
                {
                    ["alarmCode"] = evDef.SurfaceSymptom.AlarmCode,
                    ["scadaAlarmText"] = evDef.SurfaceSymptom.ScadaAlarmText,
                    ["triggerMoistureSensor"] = "true"
                }));
        }
        else if (TryBuildWeatherQueuePushForEvent(evDef, tick, immediate, out var wxPushEnvelope))
        {
            emitted.Add(wxPushEnvelope!);
            if (immediate && string.Equals(evDef.EventId, "brush-wildfire-front", StringComparison.OrdinalIgnoreCase))
            {
                emitted.Add(EventEnvelope.CreateInternal(
                    eventId: $"int-ev-eff-{evDef.EventId}-t{tick}",
                    tick: tick,
                    sourceEngine: EngineId.CHAOS_ENGINE,
                    targetEntityId: targetId,
                    eventType: "INTERNAL_EVENT_EFFECT",
                    metadata: new Dictionary<string, string>
                    {
                        ["eventId"] = evDef.EventId,
                        ["category"] = evDef.Category,
                        ["targetEntityId"] = targetId,
                        ["alarmCode"] = evDef.SurfaceSymptom.AlarmCode,
                        ["alarmText"] = evDef.SurfaceSymptom.ScadaAlarmText,
                        ["forcesTrip"] = "false"
                    }));
            }
        }
        else
        {
            emitted.Add(EventEnvelope.CreateInternal(
                eventId: $"int-ev-eff-{evDef.EventId}-t{tick}",
                tick: tick,
                sourceEngine: EngineId.CHAOS_ENGINE,
                targetEntityId: targetId,
                eventType: "INTERNAL_EVENT_EFFECT",
                metadata: new Dictionary<string, string>
                {
                    ["eventId"] = evDef.EventId,
                    ["category"] = evDef.Category,
                    ["targetEntityId"] = targetId,
                    ["alarmCode"] = evDef.SurfaceSymptom.AlarmCode,
                    ["alarmText"] = evDef.SurfaceSymptom.ScadaAlarmText,
                    ["forcesTrip"] = evDef.SurfaceSymptom.ForcesTurbineTrip ? "true" : "false"
                }));
        }
    }

    private static void EmitPlayerOutputDirectives(
        IReadOnlyList<PlayerOutputDirective>? directives,
        string sourceRuleId,
        string? targetEntityId,
        long tick,
        bool immediate,
        List<EventEnvelope> emitted,
        string expectedPhase = "ON_TRIGGER")
    {
        if (directives is null || directives.Count == 0)
        {
            return;
        }

        for (int i = 0; i < directives.Count; i++)
        {
            var dir = directives[i];
            string phase = string.IsNullOrWhiteSpace(dir.TriggerPhase) ? "ON_TRIGGER" : dir.TriggerPhase.Trim();
            bool phaseMatches = string.Equals(phase, expectedPhase, StringComparison.OrdinalIgnoreCase)
                || (immediate && string.Equals(phase, "ON_IMMEDIATE", StringComparison.OrdinalIgnoreCase));
            if (!phaseMatches)
            {
                continue;
            }

            string dirKey = string.IsNullOrWhiteSpace(dir.DirectiveId) ? $"d{i}" : dir.DirectiveId!;
            emitted.Add(ChaosDirectiveProtocol.CreateInternalDirectiveHandoff(
                eventId: $"int-chaos-dir-{sourceRuleId}-{dirKey}-t{tick}",
                tick: tick,
                targetEntityId: targetEntityId,
                directive: dir));
        }
    }

    private bool IsDeferredByGreenfieldOrBurnIn(
        EventDefinition evDef,
        WorkEmergencyState workEmergency,
        int dayNumber,
        IReadOnlyList<TurbineUnitState> turbines)
    {
        bool isSubstationAging = evDef.EventId is "substation-sf6-breaker-leak" or "substation-xfmr-cooling-dga-creep";
        bool isTurbineAging = evDef.EventId is "yaw-brake-drag-heat-cascade" or "blade-delamination-propagation" or "pitch-backup-overspeed-crisis";

        if (_isGreenfieldStart)
        {
            int activePlantCrews = workEmergency.CrewRoster?.Count(static c =>
                c.ResourceType == DispatchResourceType.PLANT_WORKFORCE && !c.IsRemoteMutualAid) ?? 0;
            bool isDisruptiveOrSevere = IsSecurityEventId(evDef.EventId) || isSubstationAging || evDef.StressWeight >= 3.0;
            if (isDisruptiveOrSevere && activePlantCrews == 0 && dayNumber <= 16)
            {
                return true;
            }
            if (isSubstationAging && dayNumber < 10)
            {
                return true;
            }
        }

        if (isTurbineAging && !turbines.Any(static t => t.OperatingHours >= 72.0))
        {
            return true;
        }

        return false;
    }

    private static TurbineUnitState SelectEligibleEventTurbine(
        EventDefinition evDef,
        IReadOnlyList<TurbineUnitState> turbines,
        bool immediate,
        ISeededRng rng)
    {
        bool isTurbineAging = !immediate
            && evDef.EventId is "yaw-brake-drag-heat-cascade" or "blade-delamination-propagation" or "pitch-backup-overspeed-crisis";
        if (isTurbineAging)
        {
            var matured = turbines.Where(static t => t.OperatingHours >= 72.0).ToList();
            if (matured.Count > 0)
            {
                return matured[(int)(rng.NextUnitDouble() * matured.Count) % matured.Count];
            }
        }
        return turbines[(int)(rng.NextUnitDouble() * turbines.Count) % turbines.Count];
    }

    private static bool HasRequiredAssetsForEvent(
        EventDefinition evDef,
        IReadOnlyList<TurbineUnitState> turbines,
        PlantBessGridState plant) => evDef.EventId switch
    {
        "bess-thermal-runaway-cascade" => plant.BessCapacityMwh > 0.01,
        "substation-sf6-breaker-leak" or "substation-xfmr-cooling-dga-creep" => plant.SubstationTier >= 1,
        "subsea-export-cable-anchor-drag" => plant.ElectricalAssets?.Any(a =>
            string.Equals(a.AssetId, "FDR-001", StringComparison.OrdinalIgnoreCase)) ?? false,
        "blade-delamination-propagation"
            or "legacy-gearbox-fatigue-cluster"
            or "pitch-backup-overspeed-crisis"
            or "rain-nacelle-seal-ground-fault"
            or "rime-icing-rotor-imbalance"
            or "yaw-brake-drag-heat-cascade"
            or "faa-compliance-audit-sweep" => turbines.Count > 0,
        _ => true
    };

    private static bool HasRequiredAssetsForWrench(
        WrenchDefinition wrench,
        IReadOnlyList<TurbineUnitState> turbines,
        PlantBessGridState plant)
    {
        if (string.Equals(wrench.TargetSelection, "RANDOM_ACTIVE_TURBINE", StringComparison.OrdinalIgnoreCase)
            && turbines.Count == 0)
        {
            return false;
        }

        string host = wrench.OtHierarchyMapping.Tier2HostTarget;
        string id = wrench.WrenchId;

        if (host.Contains("bess", StringComparison.OrdinalIgnoreCase)
            || host.StartsWith("BES-", StringComparison.OrdinalIgnoreCase)
            || id.Contains("bess", StringComparison.OrdinalIgnoreCase))
        {
            return plant.BessCapacityMwh > 0.01;
        }
        if (host.Contains("substation", StringComparison.OrdinalIgnoreCase)
            || host.StartsWith("SUB-", StringComparison.OrdinalIgnoreCase)
            || id.Contains("substation", StringComparison.OrdinalIgnoreCase))
        {
            return plant.SubstationTier >= 1;
        }
        if (host.Contains("feeder", StringComparison.OrdinalIgnoreCase)
            || host.StartsWith("FDR-", StringComparison.OrdinalIgnoreCase)
            || id.Contains("feeder", StringComparison.OrdinalIgnoreCase))
        {
            return plant.ElectricalAssets?.Any(a =>
                a.AssetId.StartsWith("FDR-", StringComparison.OrdinalIgnoreCase)) ?? false;
        }
        if (host.Contains("diesel", StringComparison.OrdinalIgnoreCase)
            || host.StartsWith("GEN-", StringComparison.OrdinalIgnoreCase)
            || id.Contains("diesel", StringComparison.OrdinalIgnoreCase))
        {
            return plant.IsDieselBuilt;
        }
        if (host.Contains("ups", StringComparison.OrdinalIgnoreCase)
            || host.StartsWith("UPS-", StringComparison.OrdinalIgnoreCase)
            || id.Contains("ups", StringComparison.OrdinalIgnoreCase))
        {
            return plant.IsUpsBuilt;
        }

        return true;
    }

    private void EvaluateAmbientWrench(
        WrenchDefinition wrench,
        EngineTickInput input,
        WeatherSiteState weather,
        IReadOnlyList<TurbineUnitState> turbines,
        PlantBessGridState plant,
        double fleetTempoScale,
        double daysElapsed,
        double maxAllowedStress,
        ref double currentStress,
        int globalCooldownRemaining,
        List<WrenchHistoryRecord> wrenchHistory,
        List<EventEnvelope> emitted)
    {
        if (globalCooldownRemaining > 0 || currentStress + wrench.StressWeight > maxAllowedStress)
        {
            return;
        }

        if (!HasRequiredAssetsForWrench(wrench, turbines, plant))
        {
            return;
        }

        if (string.Equals(wrench.Trigger.TriggerKind, "CREW_FATIGUE_ROLL", StringComparison.OrdinalIgnoreCase)
            || wrench.Trigger.BaseDailyProbability <= 0.0)
        {
            return;
        }

        if (string.Equals(wrench.TargetSelection, "RANDOM_ACTIVE_TURBINE", StringComparison.OrdinalIgnoreCase) && turbines.Count == 0)
        {
            return;
        }

        int existingIdx = wrenchHistory.FindIndex(h => string.Equals(h.WrenchId, wrench.WrenchId, StringComparison.OrdinalIgnoreCase));
        if (existingIdx >= 0 && wrenchHistory[existingIdx].CooldownTicksRemaining > 0)
        {
            return;
        }

        double modifierScale = _modifiers.ResolveMultiplier(wrench.Trigger.MapModifierKey);
        if (modifierScale <= 0.0)
        {
            return;
        }

        bool isNuisanceTelemetryWrench = IsNuisanceTelemetryWrenchCategory(wrench.Category);
        bool isSyntheticBoostedTest = wrench.Trigger.BaseDailyProbability >= 100.0;
        if (isNuisanceTelemetryWrench && !isSyntheticBoostedTest)
        {
            if (input.Tick < NuisanceTelemetryStartupGraceTicks)
            {
                return;
            }

            bool recentTelemetryWrench = wrenchHistory.Any(h =>
                h.LastTriggeredTick > 0
                && (input.Tick - h.LastTriggeredTick) < NuisanceTelemetrySharedSpacingTicks
                && _wrenchCategoryById.TryGetValue(h.WrenchId, out var cat)
                && IsNuisanceTelemetryWrenchCategory(cat));
            if (recentTelemetryWrench)
            {
                return;
            }
        }

        double nuisanceScale = isNuisanceTelemetryWrench ? NuisanceTelemetryWrenchRateScale : 1.0;
        double effectiveDaily = Math.Max(0.0, wrench.Trigger.BaseDailyProbability * fleetTempoScale * modifierScale * nuisanceScale);
        double tickProb = Math.Clamp(1.0 - Math.Exp(-effectiveDaily * daysElapsed), 0.0, 0.9999);
        var wrenchRng = input.Rng.DeriveSubstream($"chaos-wrench-{wrench.WrenchId}");
        if (wrenchRng.NextUnitDouble() >= tickProb)
        {
            return;
        }

        EmitWrenchNow(
            wrench,
            explicitTargetId: null,
            input.Tick,
            turbines,
            wrenchRng,
            ref currentStress,
            wrenchHistory,
            emitted);
    }

    private void EmitWrenchNow(
        WrenchDefinition wrench,
        string? explicitTargetId,
        long tick,
        IReadOnlyList<TurbineUnitState> turbines,
        ISeededRng wrenchRng,
        ref double currentStress,
        List<WrenchHistoryRecord> wrenchHistory,
        List<EventEnvelope> emitted,
        bool immediate = false,
        List<ActiveHiddenRootCause>? activeRecords = null,
        List<string>? activeIds = null,
        List<HiddenPropertyRecord>? hiddenProps = null)
    {
        bool isNuisanceTelemetryWrench = IsNuisanceTelemetryWrenchCategory(wrench.Category);
        int existingIdx = wrenchHistory.FindIndex(h => string.Equals(h.WrenchId, wrench.WrenchId, StringComparison.OrdinalIgnoreCase));

        IReadOnlyList<TurbineUnitState> eligibleTurbines = turbines;
        if (string.Equals(wrench.TargetSelection, "RANDOM_ACTIVE_TURBINE", StringComparison.OrdinalIgnoreCase))
        {
            eligibleTurbines = turbines
                .Where(static t => !t.LotoLocked
                    && !t.ParkedByOperator
                    && t.BreakerClosed
                    && t.OperationalState is not (TurbineOperationalState.FAULT_TRIP or TurbineOperationalState.LOTO_MAINTENANCE))
                .ToList();
        }
        else if (string.Equals(wrench.Category, "OT_CONTROLLERS", StringComparison.OrdinalIgnoreCase))
        {
            eligibleTurbines = turbines.Where(static t => !t.LotoLocked).ToList();
        }

        // Aging/wear mechanical-electrical wrenches (e.g. GEN-204 carbon brush & slip-ring arc) never hit brand-new units.
        bool isAgingWearWrench = string.Equals(wrench.WrenchId, "generator-brush-slip-ring-arc", StringComparison.OrdinalIgnoreCase)
            || (string.Equals(wrench.Category, "MECHANICAL_ELECTRICAL", StringComparison.OrdinalIgnoreCase)
                && string.Equals(wrench.Trigger.MapModifierKey, "legacyAgingWearRisk", StringComparison.OrdinalIgnoreCase));
        if (isAgingWearWrench && !immediate)
        {
            eligibleTurbines = eligibleTurbines
                .Where(static t => t.OperatingHours >= 240.0 || (t.Telemetry?.GeneratorWearPct ?? 0.0) >= 2.0)
                .ToList();
        }
        if (string.Equals(wrench.WrenchId, "generator-brush-slip-ring-arc", StringComparison.OrdinalIgnoreCase))
        {
            eligibleTurbines = eligibleTurbines
                .Where(static t => t.Archetype != DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS)
                .ToList();
        }

        if (string.IsNullOrWhiteSpace(explicitTargetId)
            && (string.Equals(wrench.TargetSelection, "RANDOM_ACTIVE_TURBINE", StringComparison.OrdinalIgnoreCase)
                || string.Equals(wrench.OtHierarchyMapping.Tier2HostTarget, "t-XXX", StringComparison.OrdinalIgnoreCase))
            && eligibleTurbines.Count == 0)
        {
            return;
        }

        string rawHost = wrench.OtHierarchyMapping.Tier2HostTarget;
        bool needsTurbineFallback = string.Equals(wrench.TargetSelection, "RANDOM_ACTIVE_TURBINE", StringComparison.OrdinalIgnoreCase)
            || string.Equals(rawHost, "t-XXX", StringComparison.OrdinalIgnoreCase);
        string targetId = !string.IsNullOrWhiteSpace(explicitTargetId)
            ? explicitTargetId
            : (needsTurbineFallback && eligibleTurbines.Count > 0
                ? eligibleTurbines[(int)(wrenchRng.NextUnitDouble() * eligibleTurbines.Count) % eligibleTurbines.Count].TurbineId
                : rawHost);

        int effectiveCooldownDays = isNuisanceTelemetryWrench
            ? Math.Max(NuisanceTelemetryMinCooldownDays, wrench.CooldownGameDays * 3)
            : Math.Max(1, wrench.CooldownGameDays);
        int cooldownTicks = effectiveCooldownDays * TicksPerGameDay;
        if (existingIdx >= 0)
        {
            wrenchHistory[existingIdx] = wrenchHistory[existingIdx] with
            {
                TargetEntityId = targetId,
                TriggerCount = wrenchHistory[existingIdx].TriggerCount + 1,
                CooldownTicksRemaining = cooldownTicks,
                LastTriggeredTick = tick
            };
        }
        else
        {
            wrenchHistory.Add(new WrenchHistoryRecord(
                WrenchId: wrench.WrenchId,
                TargetEntityId: targetId,
                TriggerCount: 1,
                CooldownTicksRemaining: cooldownTicks,
                LastTriggeredTick: tick));
        }

        currentStress += wrench.StressWeight;

        emitted.Add(EventEnvelope.CreateInternal(
            eventId: $"chaos-wrench-{wrench.WrenchId}-t{tick}",
            tick: tick,
            sourceEngine: EngineId.CHAOS_ENGINE,
            targetEntityId: targetId,
            eventType: "CHAOS_WRENCH_TRIGGERED",
            metadata: new Dictionary<string, string>
            {
                ["wrenchId"] = wrench.WrenchId,
                ["category"] = wrench.Category,
                ["targetEntityId"] = targetId
            },
            visibility: EventVisibility.DEV_DIAGNOSTIC_ONLY));

        EmitPlayerOutputDirectives(wrench.PlayerOutputs, wrench.WrenchId, targetId, tick, immediate, emitted);

        string resolvedController = wrench.OtHierarchyMapping.Tier3Controller.Replace("{uid}", targetId, StringComparison.OrdinalIgnoreCase);
        string resolvedSensors = string.Join(",", wrench.OtHierarchyMapping.Tier4SensorsAffected.Select(s => s.Replace("{uid}", targetId, StringComparison.OrdinalIgnoreCase)));

        if ((string.Equals(wrench.WrenchId, "fatigued-torque-alignment-slip", StringComparison.OrdinalIgnoreCase)
                || string.Equals(wrench.WrenchId, "incomplete-hatch-reseal", StringComparison.OrdinalIgnoreCase))
            && targetId.StartsWith("TUR-", StringComparison.OrdinalIgnoreCase))
        {
            bool isSeal = string.Equals(wrench.WrenchId, "incomplete-hatch-reseal", StringComparison.OrdinalIgnoreCase);
            string defectType = isSeal ? "INCOMPLETE_SEAL" : "IMPROPER_TORQUE_ALIGNMENT";
            string defectKey = $"latent-defect:{defectType}:{targetId}";
            if (activeRecords is not null && activeIds is not null
                && !activeRecords.Any(r => string.Equals(r.InstanceId, defectKey, StringComparison.OrdinalIgnoreCase)))
            {
                activeRecords.Add(new ActiveHiddenRootCause(
                    InstanceId: defectKey,
                    RuleId: wrench.WrenchId,
                    TargetEntityId: targetId,
                    RequiredWorkOrderSubsystem: isSeal ? nameof(WorkOrderSubsystem.NACELLE_HOUSING_SEAL) : nameof(WorkOrderSubsystem.DRIVETRAIN_GEARBOX),
                    SurfaceAlarmCode: isSeal ? "SEAL-201" : "VIB-302",
                    SurfaceAlarmText: wrench.SurfaceAlarmText ?? wrench.DisplayName,
                    ClearedByControllerReboot: false,
                    IngressProgress: immediate ? 1.0 : 0.0));
                activeIds.Add(defectKey);
            }
            if (hiddenProps is not null)
            {
                UpsertHiddenProperty(hiddenProps, new HiddenPropertyRecord(
                    EntityId: targetId,
                    PropertyKey: $"latent_defect_{defectType.ToLowerInvariant()}",
                    Kind: HiddenPropertyKind.BOOL_FLAG,
                    BoolValue: true));
            }
            if (immediate)
            {
                emitted.Add(EventEnvelope.CreateInternal(
                    eventId: $"int-latent-man-{targetId}-t{tick}",
                    tick: tick,
                    sourceEngine: EngineId.CHAOS_ENGINE,
                    targetEntityId: targetId,
                    eventType: "INTERNAL_EVENT_EFFECT",
                    metadata: new Dictionary<string, string>
                    {
                        ["eventId"] = "latent-defect-manifest",
                        ["defectType"] = defectType
                    }));
            }
        }
        else if (TryBuildWeatherQueuePushForWrench(wrench, tick, immediate, out var wxWrenchPush))
        {
            emitted.Add(wxWrenchPush!);
            if (immediate && (string.Equals(wrench.WrenchId, "marine-fog-swell-spike", StringComparison.OrdinalIgnoreCase)
                || string.Equals(wrench.WrenchId, "brief-hail-squall", StringComparison.OrdinalIgnoreCase)
                || string.Equals(wrench.WrenchId, "passing-convective-thunderstorm", StringComparison.OrdinalIgnoreCase)))
            {
                emitted.Add(EventEnvelope.CreateInternal(
                    eventId: $"int-wrench-eff-{wrench.WrenchId}-t{tick}",
                    tick: tick,
                    sourceEngine: EngineId.CHAOS_ENGINE,
                    targetEntityId: targetId,
                    eventType: "INTERNAL_WRENCH_EFFECT",
                    metadata: new Dictionary<string, string>
                    {
                        ["wrenchId"] = wrench.WrenchId,
                        ["category"] = wrench.Category,
                        ["targetEntityId"] = targetId,
                        ["controllerModuleId"] = resolvedController,
                        ["sensorIds"] = resolvedSensors,
                        ["remoteResetClears"] = wrench.RemoteResetClears ? "true" : "false",
                        ["alarmCode"] = wrench.SurfaceAlarmCode ?? "WX-201",
                        ["alarmText"] = wrench.SurfaceAlarmText ?? wrench.DisplayName
                    }));
            }
        }
        else
        {
            emitted.Add(EventEnvelope.CreateInternal(
                eventId: $"int-wrench-eff-{wrench.WrenchId}-t{tick}",
                tick: tick,
                sourceEngine: EngineId.CHAOS_ENGINE,
                targetEntityId: targetId,
                eventType: "INTERNAL_WRENCH_EFFECT",
                metadata: new Dictionary<string, string>
                {
                    ["wrenchId"] = wrench.WrenchId,
                    ["category"] = wrench.Category,
                    ["targetEntityId"] = targetId,
                    ["controllerModuleId"] = resolvedController,
                    ["sensorIds"] = resolvedSensors,
                    ["remoteResetClears"] = wrench.RemoteResetClears ? "true" : "false",
                    ["alarmCode"] = wrench.SurfaceAlarmCode ?? "WRN-200",
                    ["alarmText"] = wrench.SurfaceAlarmText ?? wrench.DisplayName
                }));
        }
    }

    private static bool TryBuildWeatherQueuePushForEvent(EventDefinition evDef, long tick, bool immediate, out EventEnvelope? envelope)
    {
        var spec = evDef.EventId.ToLowerInvariant() switch
        {
            "derecho-squall-line" => (Kind: NwsWeatherHazardKind.SEVERE_THUNDERSTORM, Major: true, Lead: 4320L, Dur: 240L, Wind: 25.0, Gust: 33.0, Precip: 16.0, TempD: -4.0, Rh: 88.0, Cloud: 98.0),
            "canyon-microburst-shear" => (Kind: NwsWeatherHazardKind.SEVERE_THUNDERSTORM, Major: true, Lead: 4320L, Dur: 180L, Wind: 22.0, Gust: 31.0, Precip: 12.0, TempD: -3.5, Rh: 82.0, Cloud: 95.0),
            "atlantic-noreaster-cyclone" => (Kind: NwsWeatherHazardKind.HURRICANE_NOR_EASTER, Major: true, Lead: 4320L, Dur: 420L, Wind: 27.0, Gust: 36.0, Precip: 22.0, TempD: -3.0, Rh: 96.0, Cloud: 100.0),
            "freezing-rain-ice-storm" => (Kind: NwsWeatherHazardKind.WINTER_BLIZZARD_ICE, Major: true, Lead: 4320L, Dur: 300L, Wind: 18.5, Gust: 24.5, Precip: 6.5, TempD: -18.0, Rh: 92.0, Cloud: 98.0),
            "lake-effect-blizzard-lockdown" => (Kind: NwsWeatherHazardKind.WINTER_BLIZZARD_ICE, Major: true, Lead: 4320L, Dur: 360L, Wind: 22.5, Gust: 29.0, Precip: 8.0, TempD: -20.0, Rh: 90.0, Cloud: 100.0),
            "extreme-heat-dome" => (Kind: NwsWeatherHazardKind.EXCESSIVE_HEAT_WAVE, Major: true, Lead: 4320L, Dur: 480L, Wind: 8.5, Gust: 12.0, Precip: 0.0, TempD: 22.0, Rh: 15.0, Cloud: 10.0),
            "haboob-dust-storm" => (Kind: NwsWeatherHazardKind.HABOOB_DUST_STORM, Major: true, Lead: 4320L, Dur: 180L, Wind: 20.0, Gust: 27.0, Precip: 0.0, TempD: 4.0, Rh: 14.0, Cloud: 68.0),
            "canyon-flash-flood-washout" => (Kind: NwsWeatherHazardKind.FLASH_FLOOD, Major: true, Lead: 4320L, Dur: 210L, Wind: 16.5, Gust: 22.5, Precip: 23.0, TempD: -3.0, Rh: 95.0, Cloud: 98.0),
            "dry-santa-ana-wind-event" => (Kind: NwsWeatherHazardKind.WILDFIRE_SMOKE_RED_FLAG, Major: true, Lead: 4320L, Dur: 300L, Wind: 19.5, Gust: 25.5, Precip: 0.0, TempD: 9.0, Rh: 11.0, Cloud: 18.0),
            "wildfire-regional-smoke-plume" => (Kind: NwsWeatherHazardKind.WILDFIRE_SMOKE_RED_FLAG, Major: true, Lead: 4320L, Dur: 360L, Wind: 14.0, Gust: 19.0, Precip: 0.0, TempD: 6.0, Rh: 18.0, Cloud: 72.0),
            "brush-wildfire-front" => (Kind: NwsWeatherHazardKind.WILDFIRE_SMOKE_RED_FLAG, Major: true, Lead: 4320L, Dur: 240L, Wind: 17.5, Gust: 23.5, Precip: 0.0, TempD: 10.0, Rh: 12.0, Cloud: 64.0),
            _ => default
        };

        if (spec.Dur <= 0)
        {
            envelope = null;
            return false;
        }

        envelope = BuildWeatherQueuePushEnvelope(
            sourceId: evDef.EventId,
            tick: tick,
            kind: spec.Kind,
            isMajor: spec.Major,
            leadTicks: immediate ? 0L : spec.Lead,
            durationTicks: spec.Dur,
            peakWindMps: spec.Wind,
            peakGustMps: spec.Gust,
            peakPrecipMmph: spec.Precip,
            tempDeltaC: spec.TempD,
            humidityPct: spec.Rh,
            cloudCoverPct: spec.Cloud,
            replaceExisting: immediate);
        return true;
    }

    private static bool TryBuildWeatherQueuePushForWrench(WrenchDefinition wrench, long tick, bool immediate, out EventEnvelope? envelope)
    {
        if (!string.Equals(wrench.Category, "WEATHER_PULSES", StringComparison.OrdinalIgnoreCase))
        {
            envelope = null;
            return false;
        }

        var spec = wrench.WrenchId.ToLowerInvariant() switch
        {
            "passing-convective-thunderstorm" => (Kind: NwsWeatherHazardKind.SEVERE_THUNDERSTORM, Major: true, Lead: 4320L, Dur: 120L, Wind: 19.5, Gust: 26.5, Precip: 12.5, TempD: -3.0, Rh: 86.0, Cloud: 96.0),
            "brief-hail-squall" => (Kind: NwsWeatherHazardKind.SEVERE_THUNDERSTORM, Major: true, Lead: 4320L, Dur: 90L, Wind: 18.5, Gust: 25.0, Precip: 10.0, TempD: -4.0, Rh: 84.0, Cloud: 95.0),
            "localized-gust-front" => (Kind: NwsWeatherHazardKind.HIGH_WIND_GALE, Major: true, Lead: 4320L, Dur: 90L, Wind: 21.0, Gust: 28.0, Precip: 1.5, TempD: -1.5, Rh: 65.0, Cloud: 80.0),
            "sudden-wind-direction-veer" => (Kind: NwsWeatherHazardKind.HIGH_WIND_GALE, Major: false, Lead: 720L, Dur: 90L, Wind: 16.5, Gust: 21.5, Precip: 0.0, TempD: -1.0, Rh: 54.0, Cloud: 62.0),
            "marine-fog-swell-spike" => (Kind: NwsWeatherHazardKind.RAIN_FRONT, Major: false, Lead: 720L, Dur: 150L, Wind: 14.5, Gust: 19.0, Precip: 3.0, TempD: -2.0, Rh: 94.0, Cloud: 92.0),
            "overnight-radiation-fog-condensation" => (Kind: NwsWeatherHazardKind.RAIN_FRONT, Major: false, Lead: 720L, Dur: 150L, Wind: 7.5, Gust: 10.0, Precip: 0.5, TempD: -3.0, Rh: 96.0, Cloud: 88.0),
            _ => (Kind: NwsWeatherHazardKind.RAIN_FRONT, Major: false, Lead: 720L, Dur: 90L, Wind: 14.0, Gust: 18.5, Precip: 4.0, TempD: -2.0, Rh: 80.0, Cloud: 82.0)
        };

        envelope = BuildWeatherQueuePushEnvelope(
            sourceId: wrench.WrenchId,
            tick: tick,
            kind: spec.Kind,
            isMajor: spec.Major,
            leadTicks: immediate ? 0L : spec.Lead,
            durationTicks: spec.Dur,
            peakWindMps: spec.Wind,
            peakGustMps: spec.Gust,
            peakPrecipMmph: spec.Precip,
            tempDeltaC: spec.TempD,
            humidityPct: spec.Rh,
            cloudCoverPct: spec.Cloud,
            replaceExisting: immediate);
        return true;
    }

    private static EventEnvelope BuildWeatherQueuePushEnvelope(
        string sourceId,
        long tick,
        NwsWeatherHazardKind kind,
        bool isMajor,
        long leadTicks,
        long durationTicks,
        double peakWindMps,
        double peakGustMps,
        double peakPrecipMmph,
        double tempDeltaC,
        double humidityPct,
        double cloudCoverPct,
        bool replaceExisting = false)
    {
        var meta = new Dictionary<string, string>
        {
            ["sourceId"] = sourceId,
            ["hazardKind"] = kind.ToString(),
            ["isMajorStorm"] = isMajor ? "true" : "false",
            ["leadTicks"] = leadTicks.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["durationTicks"] = durationTicks.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["peakWindMps"] = peakWindMps.ToString("F1", System.Globalization.CultureInfo.InvariantCulture),
            ["peakGustMps"] = peakGustMps.ToString("F1", System.Globalization.CultureInfo.InvariantCulture),
            ["peakPrecipMmph"] = peakPrecipMmph.ToString("F1", System.Globalization.CultureInfo.InvariantCulture),
            ["tempDeltaC"] = tempDeltaC.ToString("F1", System.Globalization.CultureInfo.InvariantCulture),
            ["humidityPct"] = humidityPct.ToString("F1", System.Globalization.CultureInfo.InvariantCulture),
            ["cloudCoverPct"] = cloudCoverPct.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)
        };
        var (windStyle, transitionProfile) = sourceId.Trim().ToLowerInvariant() switch
        {
            "localized-gust-front" or "derecho-squall-line" or "passing-convective-thunderstorm" or "canyon-microburst-shear" =>
                ("SQUALL_GUST_FRONT", "SHARP_FRONT"),
            "sudden-wind-direction-veer" =>
                ("SYNOPTIC_FRONT", "VEER_ROTATION"),
            "dry-santa-ana-wind-event" =>
                ("DOWNSLOPE_FOEHN", "SHARP_FRONT"),
            "atlantic-noreaster-cyclone" =>
                ("MARINE_GALE", "VEER_ROTATION"),
            "marine-fog-swell-spike" =>
                ("COASTAL_SEA_BREEZE", "VEER_ROTATION"),
            "overnight-radiation-fog-condensation" =>
                ("THERMAL_LULL", "S_CURVE"),
            _ => kind switch
            {
                NwsWeatherHazardKind.SEVERE_THUNDERSTORM or NwsWeatherHazardKind.TORNADO => ("SQUALL_GUST_FRONT", "SHARP_FRONT"),
                NwsWeatherHazardKind.HURRICANE_NOR_EASTER => ("MARINE_GALE", "VEER_ROTATION"),
                NwsWeatherHazardKind.HIGH_WIND_GALE or NwsWeatherHazardKind.HABOOB_DUST_STORM => ("PRE_FRONTAL_GUSTY", "SHARP_FRONT"),
                NwsWeatherHazardKind.RAIN_FRONT or NwsWeatherHazardKind.WINTER_BLIZZARD_ICE => ("SYNOPTIC_FRONT", "VEER_ROTATION"),
                NwsWeatherHazardKind.EXCESSIVE_HEAT_WAVE => ("THERMAL_LULL", "S_CURVE"),
                NwsWeatherHazardKind.WILDFIRE_SMOKE_RED_FLAG => ("DOWNSLOPE_FOEHN", "SHARP_FRONT"),
                _ => ("SMOOTH_PREVAILING", "S_CURVE")
            }
        };
        meta["windStyle"] = windStyle;
        meta["transitionProfile"] = transitionProfile;
        if (replaceExisting)
        {
            meta["replaceExisting"] = "true";
        }
        return EventEnvelope.CreateInternal(
            eventId: $"int-wxq-push-{sourceId}-t{tick}",
            tick: tick,
            sourceEngine: EngineId.CHAOS_ENGINE,
            targetEntityId: "MET-001",
            eventType: "INTERNAL_WEATHER_QUEUE_PUSH",
            metadata: meta);
    }

    private static bool IsNuisanceTelemetryWrenchCategory(string? category) =>
        string.Equals(category, "SENSORS_TELEMETRY", StringComparison.OrdinalIgnoreCase)
        || string.Equals(category, "OT_CONTROLLERS", StringComparison.OrdinalIgnoreCase);

    private const int MaxConcurrentSeepageCausesPerRule = 2;

    private static double ComputeDeterministicUnitFactor(string ruleId, string entityId, double min, double max)
    {
        unchecked
        {
            uint hash = 2166136261u;
            string combined = string.Concat(ruleId, ":", entityId);
            for (int i = 0; i < combined.Length; i++)
            {
                hash ^= combined[i];
                hash *= 16777619u;
            }

            double t = (hash & 0x00FFFFFFu) / (double)0x01000000u;
            return min + ((max - min) * t);
        }
    }

    private static void EvaluateSeepageEvent(
        EventDefinition evDef,
        EngineTickInput input,
        WeatherSiteState weather,
        IReadOnlyList<TurbineUnitState> turbines,
        double maxAllowedStress,
        ref double currentStress,
        int globalCooldownRemaining,
        List<ActiveHiddenRootCause> activeRecords,
        List<string> activeIds,
        List<EventRuntimeTracker> trackers,
        List<EventEnvelope> emitted)
    {
        var cond = evDef.TriggerConditions!;
        double minPrecip = cond.MinPrecipitationMmph ?? 0.0;
        double maxSeal = cond.MaxSealIntegrityPct ?? 72.0;
        bool windMet = cond.MinWindSpeedMps is null || weather.FreeStreamWindSpeedMps >= cond.MinWindSpeedMps.Value;
        bool precipMet = weather.PrecipitationMmph >= minPrecip;
        int delayTicks = Math.Max(1, cond.IngressDelayTicks ?? 40);
        double moistureSensorThreshold = cond.MoistureSensorThresholdMmph ?? 8.0;

        int activeRuleSeepageCount = activeRecords.Count(r =>
            string.Equals(r.RuleId, evDef.EventId, StringComparison.OrdinalIgnoreCase));

        var orderedTurbines = turbines
            .OrderBy(static t => t.HousingSealIntegrityPct)
            .ThenBy(static t => t.TurbineId, StringComparer.Ordinal)
            .ToList();

        foreach (var turbine in orderedTurbines)
        {
            int existingIdx = activeRecords.FindIndex(r => r.RuleId == evDef.EventId && r.TargetEntityId == turbine.TurbineId);

            bool sealVulnerable = cond.MaxSealIntegrityPct is null
                || turbine.HousingSealIntegrityPct <= cond.MaxSealIntegrityPct.Value;
            if (!sealVulnerable)
            {
                if (existingIdx >= 0)
                {
                    activeRecords.RemoveAt(existingIdx);
                    activeIds.RemoveAll(id => id == $"{evDef.EventId}:{turbine.TurbineId}");
                    activeRuleSeepageCount = Math.Max(0, activeRuleSeepageCount - 1);
                }
                continue;
            }

            if (!precipMet || !windMet)
            {
                if (existingIdx >= 0)
                {
                    var rec = activeRecords[existingIdx];
                    double dried = Math.Max(0.0, Math.Round(rec.IngressProgress - 0.15, 4));
                    activeRecords[existingIdx] = rec with { IngressProgress = dried };
                }
                continue;
            }

            if (turbine.LotoLocked)
            {
                continue;
            }

            if (existingIdx < 0)
            {
                if (currentStress >= maxAllowedStress
                    || globalCooldownRemaining > 0
                    || activeRuleSeepageCount >= MaxConcurrentSeepageCausesPerRule)
                {
                    continue;
                }

                string causeKey = $"{evDef.EventId}:{turbine.TurbineId}";
                activeIds.Add(causeKey);
                activeRecords.Add(new ActiveHiddenRootCause(
                    InstanceId: $"cause-{evDef.EventId}-{turbine.TurbineId}",
                    RuleId: evDef.EventId,
                    TargetEntityId: turbine.TurbineId,
                    RequiredWorkOrderSubsystem: evDef.ResolutionCriteria.RequiredWorkOrderSubsystem,
                    SurfaceAlarmCode: evDef.SurfaceSymptom.AlarmCode,
                    SurfaceAlarmText: evDef.SurfaceSymptom.ScadaAlarmText,
                    ClearedByControllerReboot: evDef.SurfaceSymptom.ClearedByControllerReboot,
                    IngressProgress: 0.0));
                existingIdx = activeRecords.Count - 1;
                activeRuleSeepageCount++;
                currentStress += Math.Max(0.5, evDef.StressWeight);
            }

            var currentCause = activeRecords[existingIdx];
            double intensityBoost = weather.PrecipitationMmph > 3.5
                ? Math.Clamp(weather.PrecipitationMmph / 3.5, 1.0, 2.4)
                : 1.0;
            double sealDeficit = Math.Clamp((maxSeal - turbine.HousingSealIntegrityPct) / 30.0, 0.0, 1.0);
            double sealSeverityFactor = 0.80 + (0.60 * sealDeficit);
            double unitJitter = ComputeDeterministicUnitFactor(evDef.EventId, turbine.TurbineId, 0.85, 1.15);
            double step = (1.0 / delayTicks) * intensityBoost * sealSeverityFactor * unitJitter;
            double nextProgress = Math.Min(1.0, Math.Round(currentCause.IngressProgress + step, 4));
            activeRecords[existingIdx] = currentCause with { IngressProgress = nextProgress };

            if (nextProgress >= 1.0 && !turbine.GroundFaultAlarm)
            {
                bool tripMoistureSensor = weather.PrecipitationMmph >= moistureSensorThreshold;

                emitted.Add(EventEnvelope.CreateInternal(
                    eventId: $"chaos-trigger-{turbine.TurbineId}-t{input.Tick}",
                    tick: input.Tick,
                    sourceEngine: EngineId.CHAOS_ENGINE,
                    targetEntityId: turbine.TurbineId,
                    eventType: "INTERNAL_GROUND_FAULT_TRIGGER",
                    metadata: new Dictionary<string, string>
                    {
                        ["alarmCode"] = evDef.SurfaceSymptom.AlarmCode,
                        ["scadaAlarmText"] = evDef.SurfaceSymptom.ScadaAlarmText,
                        ["triggerMoistureSensor"] = tripMoistureSensor ? "true" : "false"
                    }));

                EmitPlayerOutputDirectives(
                    evDef.PlayerOutputs,
                    evDef.EventId,
                    turbine.TurbineId,
                    input.Tick,
                    immediate: false,
                    emitted: emitted,
                    expectedPhase: "ON_SEEPAGE_MANIFEST");

                emitted.Add(EventEnvelope.CreateInternal(
                    eventId: $"chaos-devtrace-{turbine.TurbineId}-t{input.Tick}",
                    tick: input.Tick,
                    sourceEngine: EngineId.CHAOS_ENGINE,
                    targetEntityId: turbine.TurbineId,
                    eventType: "CHAOS_ROOT_CAUSE_ACTIVATED",
                    metadata: new Dictionary<string, string>
                    {
                        ["eventId"] = evDef.EventId,
                        ["ingressProgress"] = nextProgress.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
                        ["alarmCode"] = evDef.SurfaceSymptom.AlarmCode,
                        ["moistureSensor"] = tripMoistureSensor ? "true" : "false"
                    },
                    visibility: EventVisibility.DEV_DIAGNOSTIC_ONLY));

                UpsertTrackerOnSeepage(trackers, evDef.EventId, turbine.TurbineId, input.Tick);
            }
        }
    }

    /// <summary>
    /// Canonical BL-006 / BL-044 low-stamina failure &amp; latent-defect risk curve delegated to <see cref="CrewExperiencePolicy"/>.
    /// </summary>
    public static double ComputeFatiguedDefectProbability(double staminaPct) =>
        CrewExperiencePolicy.ComputeLowStaminaFailureProbability(staminaPct);

    private static bool IsSecurityEventId(string eventId) =>
        eventId.Contains("intrusion", StringComparison.OrdinalIgnoreCase)
        || eventId.Contains("security", StringComparison.OrdinalIgnoreCase)
        || eventId.Contains("trespass", StringComparison.OrdinalIgnoreCase)
        || eventId.Contains("protest", StringComparison.OrdinalIgnoreCase)
        || eventId.Contains("hiker", StringComparison.OrdinalIgnoreCase)
        || eventId.Contains("hunter", StringComparison.OrdinalIgnoreCase)
        || eventId.Contains("sailboat", StringComparison.OrdinalIgnoreCase)
        || eventId.Contains("theft", StringComparison.OrdinalIgnoreCase)
        || eventId.Contains("ot-network", StringComparison.OrdinalIgnoreCase)
        || eventId.Contains("cyber", StringComparison.OrdinalIgnoreCase);

    private static void UpsertTrackerOnSeepage(List<EventRuntimeTracker> trackers, string eventId, string turbineId, long tick)
    {
        int idx = trackers.FindIndex(t =>
            string.Equals(t.EventId, eventId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(t.ZoneScope, turbineId, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
        {
            trackers[idx] = trackers[idx] with
            {
                TriggerCount = trackers[idx].TriggerCount + 1,
                LastTriggeredTick = tick,
                LastTriggerSource = "RAIN_SEEPAGE",
                Active = true
            };
        }
        else
        {
            trackers.Add(new EventRuntimeTracker(
                EventId: eventId,
                ZoneScope: turbineId,
                TriggerCount: 1,
                CooldownTicksRemaining: 0,
                LastTriggeredTick: tick,
                LastTriggerSource: "RAIN_SEEPAGE",
                Active: true));
        }
    }

    public static HiddenPropertyRecord? GetHiddenProperty(
        ChaosInternalState chaosState,
        string entityId,
        string propertyKey) =>
        chaosState.HiddenProperties?.FirstOrDefault(p =>
            string.Equals(p.EntityId, entityId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(p.PropertyKey, propertyKey, StringComparison.OrdinalIgnoreCase));

    public static void UpsertHiddenProperty(List<HiddenPropertyRecord> list, HiddenPropertyRecord record)
    {
        int idx = list.FindIndex(p =>
            string.Equals(p.EntityId, record.EntityId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(p.PropertyKey, record.PropertyKey, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
        {
            list[idx] = record;
        }
        else
        {
            list.Add(record);
        }
    }

    private static void ResetSeepageProgress(List<ActiveHiddenRootCause> activeRecords, string targetEntityId)
    {
        for (int i = 0; i < activeRecords.Count; i++)
        {
            if (activeRecords[i].TargetEntityId == targetEntityId)
            {
                activeRecords[i] = activeRecords[i] with { IngressProgress = 0.0 };
            }
        }
    }

    private static IReadOnlyList<EventDefinition> CreateDefaultEvents() =>
    [
        new EventDefinition(
            SchemaVersion: "0.3.0",
            EventId: "rain-nacelle-seal-ground-fault",
            DisplayName: "Rain-Correlated Nacelle Seal Ground Fault",
            Description: "Degraded nacelle housing seal slowly leaks rainwater into electrical cabinet.",
            Category: "MECHANICAL_STRUCTURAL",
            Structure: "MULTI_PHASED",
            Scope: "UNIVERSAL",
            EligibleMaps: ["ALL"],
            ExcludedMaps: [],
            StressWeight: 3.5,
            ZoneScope: "turbine-unit",
            RetriggerPolicy: "COOLDOWN_RETRIGGER",
            CooldownGameDays: 45,
            Triggers:
            [
                new EventTriggerSpec("WEATHER_CONDITION", "RAIN_ON_DEGRADED_SEAL", 0.02, "marineCorrosionRisk", "Precipitation >= 1.0 mm/h on seal <= 72%.")
            ],
            ChainsFrom: [],
            ChainsTo: [],
            HiddenRootCause: new EventHiddenRootCause("NACELLE_HOUSING_SEAL", "Degraded nacelle housing seal slowly leaks rainwater into electrical cabinet."),
            SurfaceSymptom: new EventSurfaceSymptom("CONVERTER_ELECTRICAL", "ELEC-402", AlarmSeverity.CRITICAL, "ELECTRICAL GROUND/INSULATION FAULT: PROTECTIVE TRIP", true, false),
            CorroboratingClues: ["Fault recurs after sustained rain even after electrical resets; nacelle inspection reveals degraded seal."],
            ResolutionCriteria: new EventResolutionCriteria("NACELLE_HOUSING_SEAL", "CORRECTIVE", true),
            OtHierarchyMapping: new EventOtHierarchyMapping(["t-XXX"], ["{uid}-" + "PLC-CONV", "{uid}-" + "IO-NENV"], ["{uid}-" + TurbineSensorSuffix.GndIed, "{uid}-" + TurbineSensorSuffix.MoistPrb], []),
            EngineReadiness: "SHIPPED_READY",
            BacklogDependencies: [],
            TriggerConditions: new EventTriggerConditions(
                MinPrecipitationMmph: 1.0,
                MaxSealIntegrityPct: 72.0,
                IngressDelayTicks: 40,
                MoistureSensorThresholdMmph: 8.0))
    ];
}
