using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.Chaos;

/// <summary>
/// Engine 5: Hidden Chaos Engine (INTERNAL_ONLY).
/// Evaluates declarative Event definitions (data/events/**) and ambient Wrench definitions (data/wrenches/**)
/// against the active US-state MapPreset (data/maps/*.json) using:
/// - Map eligibility, ONSHORE/OFFSHORE scope, biome/fuel gates, and MapModifierProfile scaling,
/// - Weighted multi-path probabilistic triggers via isolated seeded PRNG substreams,
/// - Per-event/per-zone EventRuntimeTrackers with long-horizon cooldowns (e.g., 730-day wildfire vegetation regrowth),
/// - Bounded ambient WrenchHistory cooldown tracking,
/// - Organic fleet-scaled tempo (relaxed at 6 starter units, scaling naturally up to 48 units),
/// - Delayed rainwater seepage for nacelle seal ground-fault diagnostics.
/// Never emits PLAYER_SCADA events directly.
/// </summary>
public sealed partial class ChaosEngine : ISimulationEngine
{
    public const int TicksPerGameDay = 1440;
    public const int MaxRetainedWrenchHistory = 128;

    // Substantially dampen nuisance sensor/controller telemetry glitches so they feel occasional rather than spammy.
    public const double NuisanceTelemetryWrenchRateScale = 0.15;
    public const int NuisanceTelemetryMinCooldownDays = 14;
    public const int NuisanceTelemetrySharedSpacingTicks = 2 * TicksPerGameDay;
    public const int NuisanceTelemetryStartupGraceTicks = 480;

    private readonly IReadOnlyList<EventDefinition> _events;
    private readonly IReadOnlyList<WrenchDefinition> _wrenches;
    private readonly IReadOnlyDictionary<string, string> _wrenchCategoryById;
    private readonly string _mapId;
    private readonly MapEnvironmentProfile _environment;
    private readonly MapModifierProfile _modifiers;
    private readonly string _siteAccessMode;
    private readonly bool _includePlannedGate;
    private readonly int _chaosHoldDays;
    private readonly MapDayOneTriggerConfig? _dayOneTrigger;
    private readonly bool _bypassHoldPeriods;
    private readonly bool _isGreenfieldStart;

    public string ModuleId => "engine-chaos-internal";
    public EngineId EngineId => EngineId.CHAOS_ENGINE;
    public CriticalityTier CriticalityTier => CriticalityTier.TIER_1_ENGINE_SUPERVISED;
    public int SimulatedLatencyTicks { get; }
    public TimeSpan WatchdogTimeout { get; }

    public ChaosEngine(
        int simulatedLatencyTicks = 0,
        TimeSpan? watchdogTimeout = null,
        IEnumerable<EventDefinition>? events = null,
        IEnumerable<WrenchDefinition>? wrenches = null,
        MapPreset? map = null,
        MapEnvironmentProfile? environmentProfile = null,
        MapModifierProfile? modifierProfile = null,
        string? mapId = null,
        string? siteAccessMode = null,
        bool includePlannedGate = false,
        int? chaosHoldDays = null,
        MapDayOneTriggerConfig? dayOneTrigger = null,
        bool bypassHoldPeriods = false)
    {
        SimulatedLatencyTicks = simulatedLatencyTicks;
        WatchdogTimeout = watchdogTimeout ?? TimeSpan.FromSeconds(2);
        _events = (events ?? CreateDefaultEvents()).ToList();
        _wrenches = (wrenches ?? Array.Empty<WrenchDefinition>()).ToList();
        _wrenchCategoryById = new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(
            _wrenches.ToDictionary(w => w.WrenchId, w => w.Category, StringComparer.OrdinalIgnoreCase));
        _mapId = map?.MapId ?? (string.IsNullOrWhiteSpace(mapId) ? "texas-high-plains" : mapId.Trim());
        _environment = map?.EnvironmentProfile ?? environmentProfile ?? MapEnvironmentProfile.DefaultTemperatePlains;
        _modifiers = map?.ModifierProfile ?? modifierProfile ?? MapModifierProfile.Default;
        string rawAccess = map?.SiteAccessMode ?? siteAccessMode ?? "ONSHORE";
        _siteAccessMode = string.IsNullOrWhiteSpace(rawAccess) ? "ONSHORE" : rawAccess.Trim().ToUpperInvariant();
        _includePlannedGate = includePlannedGate;
        _chaosHoldDays = Math.Max(0, chaosHoldDays ?? map?.ChaosHoldDays ?? 0);
        _dayOneTrigger = dayOneTrigger ?? map?.DayOneTrigger;
        _bypassHoldPeriods = bypassHoldPeriods;
        _isGreenfieldStart = string.Equals(map?.StartingArchetype, "FROM_SCRATCH", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Computes the organic slow-burn incident rate multiplier based on active turbine count:
    /// relaxed at 6 starter turbines (~0.70x), balanced at 16 (~1.12x), demanding at 48 (~2.45x).
    /// </summary>
    public static double ComputeFleetTempoScale(int turbineCount) =>
        Math.Clamp(0.45 + (Math.Max(0, turbineCount) / 24.0), 0.55, 2.50);

    /// <summary>
    /// Verifies whether a declarative EventDefinition is eligible on the active MapPreset.
    /// </summary>
    public static bool IsEventEligible(
        EventDefinition ev,
        string mapId,
        MapEnvironmentProfile env,
        string siteAccessMode,
        bool includePlannedGate = false) =>
        ChaosCatalogEligibility.IsEventEligible(ev, mapId, env, siteAccessMode, includePlannedGate);

    public static bool IsEventEligible(EventDefinition ev, MapPreset map, bool includePlannedGate = false) =>
        ChaosCatalogEligibility.IsEventEligible(ev, map, includePlannedGate);

    /// <summary>
    /// Verifies whether an ambient WrenchDefinition is eligible on the active MapPreset.
    /// </summary>
    public static bool IsWrenchEligible(
        WrenchDefinition wrench,
        string mapId,
        string siteAccessMode,
        bool includePlannedGate = false) =>
        ChaosCatalogEligibility.IsWrenchEligible(wrench, mapId, siteAccessMode, includePlannedGate);

    public static bool IsWrenchEligible(WrenchDefinition wrench, MapPreset map, bool includePlannedGate = false) =>
        ChaosCatalogEligibility.IsWrenchEligible(wrench, map, includePlannedGate);

    public Task<EngineTickOutput> ExecuteTickAsync(EngineTickInput input, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var prev = input.ReadOnlyWorld.ChaosInternal;
        var emitted = new List<EventEnvelope>();
        var activeRecords = (prev.ActiveHiddenRootCauses ?? Array.Empty<ActiveHiddenRootCause>()).ToList();
        var activeIds = prev.ActiveHiddenRootCauseIds.ToList();
        var hiddenProps = (prev.HiddenProperties ?? Array.Empty<HiddenPropertyRecord>()).ToList();
        var trackers = (prev.EventTrackers ?? Array.Empty<EventRuntimeTracker>()).ToList();
        var wrenchHistory = (prev.WrenchHistory ?? Array.Empty<WrenchHistoryRecord>()).ToList();
        int stepMinutes = Math.Max(1, input.SimulatedMinutesPerTick);

        // 0. Advance hidden COUNTDOWN_TIMER properties, mirror turbine seals, and decrement event/wrench cooldowns.
        for (int i = 0; i < hiddenProps.Count; i++)
        {
            if (hiddenProps[i].Kind == HiddenPropertyKind.COUNTDOWN_TIMER && hiddenProps[i].TicksRemaining > 0)
            {
                hiddenProps[i] = hiddenProps[i] with { TicksRemaining = Math.Max(0, hiddenProps[i].TicksRemaining - stepMinutes) };
            }
        }
        foreach (var turbine in input.ReadOnlyWorld.TurbineFleet.Turbines)
        {
            UpsertHiddenProperty(
                hiddenProps,
                new HiddenPropertyRecord(
                    EntityId: turbine.TurbineId,
                    PropertyKey: "nacelle_weather_seal_integrity",
                    Kind: HiddenPropertyKind.HEALTH_PCT,
                    NumericValue: Math.Round(turbine.HousingSealIntegrityPct, 2)));
        }
        for (int i = 0; i < trackers.Count; i++)
        {
            if (trackers[i].CooldownTicksRemaining > 0)
            {
                trackers[i] = trackers[i] with
                {
                    CooldownTicksRemaining = Math.Max(0, trackers[i].CooldownTicksRemaining - stepMinutes)
                };
            }
        }
        for (int i = 0; i < wrenchHistory.Count; i++)
        {
            if (wrenchHistory[i].CooldownTicksRemaining > 0)
            {
                wrenchHistory[i] = wrenchHistory[i] with
                {
                    CooldownTicksRemaining = Math.Max(0, wrenchHistory[i].CooldownTicksRemaining - stepMinutes)
                };
            }
        }

        // 1. Handle completed work orders & PLC reboots.
        foreach (var ev in input.IncomingEvents)
        {
            if (ev.TargetEntityId is null) continue;

            if (ev.EventType == "WORK_ORDER_COMPLETED" && ev.Metadata is not null
                && ev.Metadata.TryGetValue("targetSubsystem", out string? repairedSubsystem))
            {
                var removedRecords = activeRecords
                    .Where(r => string.Equals(r.TargetEntityId, ev.TargetEntityId, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(r.RequiredWorkOrderSubsystem, repairedSubsystem, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (removedRecords.Count > 0)
                {
                    var matchingEvents = removedRecords
                        .Select(static r => r.RuleId)
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var removedInstanceIds = removedRecords
                        .Select(static r => r.InstanceId)
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);

                    activeRecords.RemoveAll(r => removedInstanceIds.Contains(r.InstanceId));
                    activeIds.RemoveAll(id => removedInstanceIds.Contains(id));
                    for (int ti = 0; ti < trackers.Count; ti++)
                    {
                        if (matchingEvents.Contains(trackers[ti].EventId))
                        {
                            trackers[ti] = trackers[ti] with { Active = false };
                        }
                    }

                    emitted.Add(EventEnvelope.CreateInternal(
                        eventId: $"chaos-resolved-{ev.TargetEntityId}-t{input.Tick}",
                        tick: input.Tick,
                        sourceEngine: EngineId.CHAOS_ENGINE,
                        targetEntityId: ev.TargetEntityId,
                        eventType: "CHAOS_ROOT_CAUSE_RESOLVED",
                        metadata: new Dictionary<string, string>
                        {
                            ["repairedSubsystem"] = repairedSubsystem
                        },
                        visibility: EventVisibility.DEV_DIAGNOSTIC_ONLY));
                }
                else if (string.Equals(repairedSubsystem, nameof(WorkOrderSubsystem.CONVERTER_ELECTRICAL), StringComparison.OrdinalIgnoreCase))
                {
                    ResetSeepageProgress(activeRecords, ev.TargetEntityId);
                }

                // BL-006 / BL-044: Fatigued-crew latent maintenance defect roller.
                // Strictly 0% defect risk for rested crews (> 20% stamina); follows exact BL-044 curve (2% at 20% -> 25% at 0%)!
                if (ev.Metadata.TryGetValue("crewStaminaPct", out var rawStamina)
                    && double.TryParse(rawStamina, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double staminaPct)
                    && staminaPct <= 20.0
                    && ev.TargetEntityId.StartsWith("TUR-", StringComparison.OrdinalIgnoreCase)
                    && (!ev.Metadata.TryGetValue("workType", out var defectWorkType)
                        || defectWorkType is not ("LONGEVITY_INSPECTION" or "ROUTINE_COMPLIANCE" or "EMERGENCY_SAFETY_INSPECTION" or "EMERGENCY_RESCUE_RESPONSE")))
                {
                    double defectChance = ComputeFatiguedDefectProbability(staminaPct);
                    double roll = input.Rng.DeriveSubstream($"chaos-fatigue-defect-{ev.TargetEntityId}-{ev.EventId}").NextUnitDouble();
                    if (roll < defectChance)
                    {
                        string defectType = string.Equals(repairedSubsystem, nameof(WorkOrderSubsystem.NACELLE_HOUSING_SEAL), StringComparison.OrdinalIgnoreCase)
                            ? "INCOMPLETE_SEAL"
                            : "IMPROPER_TORQUE_ALIGNMENT";
                        string defectKey = $"latent-defect:{defectType}:{ev.TargetEntityId}";
                        if (!activeRecords.Any(r => string.Equals(r.InstanceId, defectKey, StringComparison.OrdinalIgnoreCase)))
                        {
                            activeRecords.Add(new ActiveHiddenRootCause(
                                InstanceId: defectKey,
                                RuleId: defectType == "INCOMPLETE_SEAL" ? "incomplete-hatch-reseal" : "fatigued-torque-alignment-slip",
                                TargetEntityId: ev.TargetEntityId,
                                RequiredWorkOrderSubsystem: repairedSubsystem,
                                SurfaceAlarmCode: "VIB-302",
                                SurfaceAlarmText: "High-load coupling/alignment vibration trip",
                                ClearedByControllerReboot: false,
                                IngressProgress: 0.0));
                            activeIds.Add(defectKey);
                            UpsertHiddenProperty(hiddenProps, new HiddenPropertyRecord(
                                EntityId: ev.TargetEntityId,
                                PropertyKey: $"latent_defect_{defectType.ToLowerInvariant()}",
                                Kind: HiddenPropertyKind.BOOL_FLAG,
                                BoolValue: true));
                        }
                    }
                }

                // Emit qualitative, non-spoiling field crew inspection clues when an inspection completes on an asset with an active hidden root cause (BL-006).
                if (ev.Metadata.TryGetValue("workType", out string? compWorkType)
                    && (string.Equals(compWorkType, nameof(WorkOrderType.LONGEVITY_INSPECTION), StringComparison.OrdinalIgnoreCase)
                        || string.Equals(compWorkType, nameof(WorkOrderType.ROUTINE_COMPLIANCE), StringComparison.OrdinalIgnoreCase)))
                {
                    var activeCause = activeRecords.FirstOrDefault(r =>
                        string.Equals(r.TargetEntityId, ev.TargetEntityId, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(r.TargetEntityId, "site-wide", StringComparison.OrdinalIgnoreCase));
                    if (activeCause is not null)
                    {
                        var evSpec = _events.FirstOrDefault(e => string.Equals(e.EventId, activeCause.RuleId, StringComparison.OrdinalIgnoreCase));
                        IReadOnlyList<string>? pool = evSpec?.InspectionClueTemplates is { Count: > 0 }
                            ? evSpec.InspectionClueTemplates
                            : evSpec?.CorroboratingClues;
                        if (pool is { Count: > 0 })
                        {
                            var clueRng = input.Rng.DeriveSubstream($"chaos-clue-{activeCause.RuleId}-{ev.TargetEntityId}");
                            string chosenClue = pool[(int)(clueRng.NextUnitDouble() * pool.Count) % pool.Count];
                            emitted.Add(EventEnvelope.CreateInternal(
                                eventId: $"int-clue-{ev.TargetEntityId}-t{input.Tick}",
                                tick: input.Tick,
                                sourceEngine: EngineId.CHAOS_ENGINE,
                                targetEntityId: ev.TargetEntityId,
                                eventType: "INTERNAL_QUALITATIVE_CLUE",
                                metadata: new Dictionary<string, string>
                                {
                                    ["clueText"] = chosenClue,
                                    ["targetEntityId"] = ev.TargetEntityId
                                }));
                        }
                        else if (activeCause.InstanceId.StartsWith("latent-defect:", StringComparison.OrdinalIgnoreCase))
                        {
                            string clueText = activeCause.RuleId == "incomplete-hatch-reseal"
                                ? "Rear nacelle service hatch latches found half-engaged with pinched weatherstrip gasket."
                                : "Laser alignment check revealed misaligned high-speed coupling shims and uneven bolt torque marks.";
                            emitted.Add(EventEnvelope.CreateInternal(
                                eventId: $"int-clue-def-{ev.TargetEntityId}-t{input.Tick}",
                                tick: input.Tick,
                                sourceEngine: EngineId.CHAOS_ENGINE,
                                targetEntityId: ev.TargetEntityId,
                                eventType: "INTERNAL_QUALITATIVE_CLUE",
                                metadata: new Dictionary<string, string>
                                {
                                    ["clueText"] = clueText,
                                    ["targetEntityId"] = ev.TargetEntityId
                                }));
                        }
                    }
                }
            }
            else if (ev.EventType == "INTERNAL_SKILL_LATENT_DEFECT" && ev.Metadata is not null)
            {
                ev.Metadata.TryGetValue("targetSubsystem", out string? defSubsystem);
                ev.Metadata.TryGetValue("defectType", out string? rawDefType);
                string defectType = string.IsNullOrWhiteSpace(rawDefType) ? "IMPROPER_TORQUE_ALIGNMENT" : rawDefType.Trim().ToUpperInvariant();
                string defectKey = $"latent-defect:{defectType}:{ev.TargetEntityId}";
                if (!activeRecords.Any(r => string.Equals(r.InstanceId, defectKey, StringComparison.OrdinalIgnoreCase)))
                {
                    string ruleId = defectType switch
                    {
                        "INCOMPLETE_SEAL" => "incomplete-hatch-reseal",
                        "UNCALIBRATED_SENSOR" => "uncalibrated-sensor-drift",
                        _ => "botched-bolt-torque-fatigue"
                    };
                    string alarmCode = defectType switch
                    {
                        "INCOMPLETE_SEAL" => "ELEC-402",
                        "UNCALIBRATED_SENSOR" => "SENS-202",
                        _ => "VIB-302"
                    };
                    string alarmText = defectType switch
                    {
                        "INCOMPLETE_SEAL" => "Moisture ingress fault following incomplete hatch reseal",
                        "UNCALIBRATED_SENSOR" => "Sensor calibration drift following improper bench setup",
                        _ => "High-load coupling vibration and cyclic bolt-torque fatigue"
                    };
                    activeRecords.Add(new ActiveHiddenRootCause(
                        InstanceId: defectKey,
                        RuleId: ruleId,
                        TargetEntityId: ev.TargetEntityId,
                        RequiredWorkOrderSubsystem: defSubsystem ?? nameof(WorkOrderSubsystem.YAW_TOWER_NACELLE),
                        SurfaceAlarmCode: alarmCode,
                        SurfaceAlarmText: alarmText,
                        ClearedByControllerReboot: false,
                        IngressProgress: 0.0));
                    activeIds.Add(defectKey);
                    UpsertHiddenProperty(hiddenProps, new HiddenPropertyRecord(
                        EntityId: ev.TargetEntityId,
                        PropertyKey: $"latent_defect_{defectType.ToLowerInvariant()}",
                        Kind: HiddenPropertyKind.BOOL_FLAG,
                        BoolValue: true));
                }
            }
            else if (ev.EventType == "TURBINE_CONTROLLER_REBOOTED")
            {
                ResetSeepageProgress(activeRecords, ev.TargetEntityId);
            }
        }

        // Apply INTERNAL_PUBLIC_SENTIMENT_DELTA updates + organic sentiment drift from shipped acoustics, fires, and fines.
        var weather = input.ReadOnlyWorld.WeatherSite;
        var turbines = input.ReadOnlyWorld.TurbineFleet.Turbines;
        var plant = input.ReadOnlyWorld.PlantBessGrid;
        double daysElapsed = stepMinutes / (double)TicksPerGameDay;

        double nextPublicSentiment = prev.PublicSentimentScore;
        foreach (var ev in input.IncomingEvents.Where(static e => e.EventType == "INTERNAL_PUBLIC_SENTIMENT_DELTA"))
        {
            if (ev.Metadata is not null
                && ev.Metadata.TryGetValue("delta", out var rawDelta)
                && double.TryParse(rawDelta, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double delta))
            {
                nextPublicSentiment = Math.Clamp(nextPublicSentiment + delta, 0.0, 100.0);
            }
        }
        bool residentialPermitsEnabled = weather.EffectiveResidentialNoisePermitEnabled;
        foreach (var ev in input.IncomingEvents.Where(static e =>
            e.EventType is "COMPLIANCE_FINE_LEVIED" or "LOTO_BREACH_EMERGENCY" or "SHADOW_FLICKER_PERMIT_FINE"))
        {
            if (ev.EventType == "SHADOW_FLICKER_PERMIT_FINE" && !residentialPermitsEnabled)
            {
                continue;
            }
            double scrutinyWeight = residentialPermitsEnabled ? Math.Max(0.4, _modifiers.CommunityScrutinyRisk) : _modifiers.CommunityScrutinyRisk;
            nextPublicSentiment = Math.Clamp(nextPublicSentiment - (4.5 * scrutinyWeight), 0.0, 100.0);
        }
        if (residentialPermitsEnabled)
        {
            foreach (var ev in input.IncomingEvents.Where(static e =>
                e.EventType == "NIGHTTIME_ACOUSTIC_BREACH"))
            {
                nextPublicSentiment = Math.Clamp(nextPublicSentiment - (1.8 * Math.Max(0.4, _modifiers.CommunityScrutinyRisk)), 0.0, 100.0);
            }
        }

        bool isNighttime = weather.MinuteOfDay < 360 || weather.MinuteOfDay >= 1320;
        int radarStrobeUnits = isNighttime && weather.SiteAccessMode == SiteAccessMode.ONSHORE
            ? turbines.Count(static t => t.HasRetrofit("RADAR_AVIATION_STROBE"))
            : 0;
        if (radarStrobeUnits > 0 && nextPublicSentiment < 100.0)
        {
            nextPublicSentiment = Math.Clamp(nextPublicSentiment + (radarStrobeUnits * 0.25 * daysElapsed), 0.0, 100.0);
        }
        // BL-100: INTERNAL_ONLY passive public sentiment support from Admin HQ CMO & Visitor's Center (never surfaced in SCADA UI).
        if (plant.HasPlantUpgrade("HQ_CMO_OFFICE") && nextPublicSentiment < 100.0)
        {
            nextPublicSentiment = Math.Clamp(nextPublicSentiment + (0.40 * daysElapsed), 0.0, 100.0);
        }
        if (plant.HasPlantUpgrade("HQ_VISITORS_CENTER") && nextPublicSentiment < 100.0)
        {
            nextPublicSentiment = Math.Clamp(nextPublicSentiment + (0.45 * daysElapsed), 0.0, 100.0);
        }
        int noisyNightUnits = isNighttime && residentialPermitsEnabled
            ? turbines.Count(static t => t.ActivePowerMw > 0.1 && t.SafeTelemetry.AcousticNoiseDba >= 52.0)
            : 0;
        bool anyActiveFire = turbines.Any(static t => t.NacelleFireActive)
            || (plant.ElectricalAssets?.Any(static a => a.FireActive) ?? false);
        bool anyUnresolvedProtest = weather.SafeSiteSecurity.ActiveIncidents.Any(static i => i.Unresolved && i.Stage == SecurityIncidentStage.PROTEST);

        if (noisyNightUnits > 0)
        {
            nextPublicSentiment = Math.Clamp(nextPublicSentiment - (noisyNightUnits * 0.65 * daysElapsed * Math.Max(0.4, _modifiers.CommunityScrutinyRisk)), 0.0, 100.0);
        }
        if (anyActiveFire)
        {
            nextPublicSentiment = Math.Clamp(nextPublicSentiment - (4.0 * daysElapsed * Math.Max(0.5, _modifiers.CommunityScrutinyRisk)), 0.0, 100.0);
        }
        if (noisyNightUnits == 0 && !anyActiveFire && !anyUnresolvedProtest && nextPublicSentiment < 100.0)
        {
            nextPublicSentiment = Math.Clamp(nextPublicSentiment + (0.5 * daysElapsed), 0.0, 100.0);
        }

        // BL-028: INTERNAL_ONLY wildlife strike accumulation & delayed grounds discovery (never announced instantly;
        // zero strikes when curtailed or parked; delayed WILD-301 fine + sharp hidden PublicSentimentScore erosion!).
        bool highWildlifeCorridor = weather.EffectiveWildlifeCurtailmentSiteEnabled
            && (weather.AvianFlockActivityRatio >= 0.55
                || (weather.EffectiveBatActivityEnabled && weather.BatActivityRatio >= 0.55 && weather.FreeStreamWindSpeedMps < 6.5));
        int exposedSpinningUnits = turbines.Count(static t =>
            t.ActivePowerMw > 0.1
            && t.OperationalState is not (TurbineOperationalState.CURTAILMENT
                or TurbineOperationalState.PITCH_TO_FEATHER
                or TurbineOperationalState.LOTO_MAINTENANCE
                or TurbineOperationalState.FAULT_TRIP));

        var strikeProp = hiddenProps.FirstOrDefault(static p =>
            string.Equals(p.EntityId, "site-wide", StringComparison.OrdinalIgnoreCase)
            && string.Equals(p.PropertyKey, "undiscovered_wildlife_strikes", StringComparison.OrdinalIgnoreCase));
        var discTimerProp = hiddenProps.FirstOrDefault(static p =>
            string.Equals(p.EntityId, "site-wide", StringComparison.OrdinalIgnoreCase)
            && string.Equals(p.PropertyKey, "wildlife_discovery_timer", StringComparison.OrdinalIgnoreCase));

        double pendingStrikes = strikeProp?.NumericValue ?? 0.0;
        int discTimerTicks = discTimerProp?.TicksRemaining ?? 0;

        bool wildlifeCurtailActive = weather.AvianCurtailmentActive || weather.BatCurtailmentActive;
        if (highWildlifeCorridor)
        {
            if (exposedSpinningUnits > 0 && !wildlifeCurtailActive)
            {
                double peakIntensity = Math.Max(weather.AvianFlockActivityRatio, weather.BatActivityRatio);
                double wildlifeMitigation = (plant.HasPlantUpgrade("SITE_AVIAN_RADAR") ? 0.30 : 1.0)
                    * (plant.HasPlantUpgrade("HQ_WILDLIFE_ECOLOGIST") ? 0.60 : 1.0);
                double strikeChance = Math.Clamp(0.015 * exposedSpinningUnits * peakIntensity * wildlifeMitigation * (stepMinutes / 5.0), 0.0, 0.45);
                if (input.Rng.DeriveSubstream("chaos-wildlife-strike").NextUnitDouble() < strikeChance)
                {
                    pendingStrikes += 1.0;
                    if (discTimerTicks <= 0)
                    {
                        discTimerTicks = 1440; // Discover realistically ~1 simulated day later during grounds check!
                    }
                }
            }
            else if (wildlifeCurtailActive && nextPublicSentiment < 100.0)
            {
                nextPublicSentiment = Math.Clamp(nextPublicSentiment + (0.8 * daysElapsed), 0.0, 100.0);
            }
        }

        bool groundsInspectionCompleted = input.IncomingEvents.Any(static e =>
            e.EventType == "WORK_ORDER_COMPLETED"
            && e.Metadata is not null
            && e.Metadata.TryGetValue("workType", out var wt)
            && (string.Equals(wt, nameof(WorkOrderType.ROUTINE_COMPLIANCE), StringComparison.OrdinalIgnoreCase)
                || string.Equals(wt, nameof(WorkOrderType.CIVIL_REPAIR), StringComparison.OrdinalIgnoreCase)));

        if (pendingStrikes >= 1.0 && (discTimerTicks <= 0 || groundsInspectionCompleted))
        {
            int discoveredCount = Math.Max(1, (int)Math.Round(pendingStrikes));
            double fineUsd = discoveredCount * 18000.0;
            nextPublicSentiment = Math.Clamp(nextPublicSentiment - (discoveredCount * 12.0 * Math.Max(0.5, _modifiers.CommunityScrutinyRisk)), 0.0, 100.0);
            pendingStrikes = 0.0;
            discTimerTicks = 0;

            emitted.Add(EventEnvelope.CreateInternal(
                eventId: $"int-wild-301-t{input.Tick}",
                tick: input.Tick,
                sourceEngine: EngineId.CHAOS_ENGINE,
                targetEntityId: "site-wide",
                eventType: "INTERNAL_WILDLIFE_STRIKE_DISCOVERED",
                metadata: new Dictionary<string, string>
                {
                    ["costUsd"] = fineUsd.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
                    ["discoveredStrikes"] = discoveredCount.ToString(System.Globalization.CultureInfo.InvariantCulture)
                }));
        }

        UpsertHiddenProperty(hiddenProps, new HiddenPropertyRecord(
            EntityId: "site-wide",
            PropertyKey: "undiscovered_wildlife_strikes",
            Kind: HiddenPropertyKind.RATE_MODIFIER,
            NumericValue: pendingStrikes));
        UpsertHiddenProperty(hiddenProps, new HiddenPropertyRecord(
            EntityId: "site-wide",
            PropertyKey: "wildlife_discovery_timer",
            Kind: HiddenPropertyKind.COUNTDOWN_TIMER,
            TicksRemaining: discTimerTicks));

        // Clear resolved security/community Event trackers when Police stabilize security incidents.
        foreach (var ev in input.IncomingEvents.Where(static e => e.EventType == "POLICE_SECURITY_CLEARED"))
        {
            for (int r = activeRecords.Count - 1; r >= 0; r--)
            {
                if (IsSecurityEventId(activeRecords[r].RuleId))
                {
                    string removedEvent = activeRecords[r].RuleId;
                    activeIds.Remove($"{removedEvent}:{activeRecords[r].TargetEntityId}");
                    activeRecords.RemoveAt(r);
                    for (int t = 0; t < trackers.Count; t++)
                    {
                        if (string.Equals(trackers[t].EventId, removedEvent, StringComparison.OrdinalIgnoreCase))
                        {
                            trackers[t] = trackers[t] with { Active = false };
                        }
                    }
                }
            }
        }

        // Manifest latent maintenance defects when target turbine crosses >= 75% rated load (BL-006).
        for (int r = 0; r < activeRecords.Count; r++)
        {
            var rec = activeRecords[r];
            if (!rec.InstanceId.StartsWith("latent-defect:", StringComparison.OrdinalIgnoreCase) || rec.IngressProgress >= 1.0)
            {
                continue;
            }
            var targetUnit = turbines.FirstOrDefault(t => string.Equals(t.TurbineId, rec.TargetEntityId, StringComparison.OrdinalIgnoreCase));
            if (targetUnit is null) continue;
            double loadFrac = targetUnit.ActivePowerMw / Math.Max(0.1, targetUnit.RatedPowerMw);
            if (loadFrac >= 0.75)
            {
                string defType = rec.RuleId == "incomplete-hatch-reseal" ? "INCOMPLETE_SEAL" : "IMPROPER_TORQUE_ALIGNMENT";
                activeRecords[r] = rec with { IngressProgress = 1.0 };
                emitted.Add(EventEnvelope.CreateInternal(
                    eventId: $"int-latent-man-{targetUnit.TurbineId}-t{input.Tick}",
                    tick: input.Tick,
                    sourceEngine: EngineId.CHAOS_ENGINE,
                    targetEntityId: targetUnit.TurbineId,
                    eventType: "INTERNAL_EVENT_EFFECT",
                    metadata: new Dictionary<string, string>
                    {
                        ["eventId"] = "latent-defect-manifest",
                        ["defectType"] = defType
                    }));
            }
        }

        // 2. Evaluate explicit DEBUG triggers (always bypass map hold periods), map-hold pacing, Day-1 challenge, and autonomous Events/Wrenches (BL-056).
        double fleetTempoScale = ComputeFleetTempoScale(turbines.Count);
        double currentStress = activeRecords.Count * 3.5;
        int nextCooldownTicks = Math.Max(0, prev.CooldownTicksRemaining - 1);
        bool nextDayOneTriggerFired = prev.DayOneTriggerFired;
        int? nextDayOneTargetMinute = prev.DayOneTargetMinuteOfDay;

        // 2a. Explicit debug-tool triggers bypass map chaosHoldDays so demos & tests can always fire Events/Wrenches on demand.
        ProcessDebugChaosTriggers(
            input,
            turbines,
            ref currentStress,
            activeRecords,
            activeIds,
            hiddenProps,
            trackers,
            wrenchHistory,
            emitted);

        // 2b. Map-specific Day-1 opening challenge (e.g., California Coastal Basin: 1 eligible non-catastrophic Event or Wrench).
        if (_dayOneTrigger is { Enabled: true } d1 && !nextDayOneTriggerFired && weather.DayNumber == 1)
        {
            if (!nextDayOneTargetMinute.HasValue)
            {
                int minMinute = Math.Clamp(d1.EarliestHour, 0, 23) * 60;
                int maxMinute = Math.Clamp(Math.Max(d1.EarliestHour, d1.LatestHour), 0, 23) * 60;
                var slotRng = input.Rng.DeriveSubstream("chaos-day1-slot");
                nextDayOneTargetMinute = minMinute + (int)(slotRng.NextUnitDouble() * Math.Max(1, maxMinute - minMinute + 1));
            }

            bool windowReached = weather.MinuteOfDay >= nextDayOneTargetMinute.Value
                || (weather.MinuteOfDay == 360 && input.Tick >= Math.Max(1, nextDayOneTargetMinute.Value - 360));
            if (windowReached)
            {
                if (TryFireDayOneChallenge(
                    d1,
                    input,
                    turbines,
                    ref currentStress,
                    activeRecords,
                    activeIds,
                    trackers,
                    wrenchHistory,
                    emitted))
                {
                    nextDayOneTriggerFired = true;
                }
            }
        }
        else if (weather.DayNumber > 1 && !nextDayOneTriggerFired)
        {
            nextDayOneTriggerFired = true;
        }

        // 2c. Autonomous Event & Wrench evaluation — suppressed during map-specific chaosHoldDays (Days 1..chaosHoldDays unless bypassed).
        bool autonomousHoldActive = !_bypassHoldPeriods
            && _chaosHoldDays > 0
            && weather.DayNumber <= _chaosHoldDays;

        if (!autonomousHoldActive)
        {
            foreach (var evDef in _events)
            {
                if (!IsEventEligible(evDef, _mapId, _environment, _siteAccessMode, _includePlannedGate))
                {
                    continue;
                }

                if (evDef.TriggerConditions?.MaxSealIntegrityPct is not null)
                {
                    EvaluateSeepageEvent(
                        evDef,
                        input,
                        weather,
                        turbines,
                        prev.MaxAllowedStressScore,
                        ref currentStress,
                        nextCooldownTicks,
                        activeRecords,
                        activeIds,
                        trackers,
                        emitted);
                    continue;
                }

                if (evDef.Triggers.Count > 0)
                {
                    EvaluateProbabilisticEvent(
                        evDef,
                        input,
                        weather,
                        turbines,
                        plant,
                        nextPublicSentiment,
                        fleetTempoScale,
                        daysElapsed,
                        prev.MaxAllowedStressScore,
                        ref currentStress,
                        nextCooldownTicks,
                        activeRecords,
                        activeIds,
                        trackers,
                        wrenchHistory,
                        emitted);
                }
            }

            foreach (var wrench in _wrenches)
            {
                if (!IsWrenchEligible(wrench, _mapId, _siteAccessMode, _includePlannedGate))
                {
                    continue;
                }

                EvaluateAmbientWrench(
                    wrench,
                    input,
                    weather,
                    turbines,
                    plant,
                    fleetTempoScale,
                    daysElapsed,
                    prev.MaxAllowedStressScore,
                    ref currentStress,
                    nextCooldownTicks,
                    wrenchHistory,
                    emitted);
            }
        }

        if (wrenchHistory.Count > MaxRetainedWrenchHistory)
        {
            wrenchHistory.RemoveRange(0, wrenchHistory.Count - MaxRetainedWrenchHistory);
        }

        double stressScore = Math.Min(prev.MaxAllowedStressScore, activeRecords.Count * 3.5);
        var nextChaos = prev with
        {
            Tick = input.Tick,
            CalmStreakTicks = emitted.Count > 0 ? 0 : prev.CalmStreakTicks + 1,
            CurrentStressScore = stressScore,
            CooldownTicksRemaining = nextCooldownTicks,
            ActiveHiddenRootCauseIds = activeIds,
            ActiveHiddenRootCauses = activeRecords,
            HiddenProperties = hiddenProps,
            PublicSentimentScore = Math.Round(nextPublicSentiment, 1),
            EventTrackers = trackers,
            WrenchHistory = wrenchHistory,
            DayOneTriggerFired = nextDayOneTriggerFired,
            DayOneTargetMinuteOfDay = nextDayOneTargetMinute
        };

        return Task.FromResult(new EngineTickOutput(
            ModuleId: ModuleId,
            OwnerEngine: EngineId,
            ProducedAtTick: input.Tick,
            DeliverAtTick: input.Tick + SimulatedLatencyTicks,
            StatePatch: world => world with { ChaosInternal = nextChaos },
            EmittedEvents: emitted));
    }

    private void EvaluateProbabilisticEvent(
        EventDefinition evDef,
        EngineTickInput input,
        WeatherSiteState weather,
        IReadOnlyList<TurbineUnitState> turbines,
        PlantBessGridState plant,
        double publicSentimentScore,
        double fleetTempoScale,
        double daysElapsed,
        double maxAllowedStress,
        ref double currentStress,
        int globalCooldownRemaining,
        List<ActiveHiddenRootCause> activeRecords,
        List<string> activeIds,
        List<EventRuntimeTracker> trackers,
        IReadOnlyList<WrenchHistoryRecord> wrenchHistory,
        List<EventEnvelope> emitted)
    {
        if (!HasRequiredAssetsForEvent(evDef, turbines, plant))
        {
            return;
        }

        // BL-183: Greenfield crew-readiness gate & asset-maturity burn-in guard.
        if (!_bypassHoldPeriods && IsDeferredByGreenfieldOrBurnIn(evDef, input.ReadOnlyWorld.WorkEmergency, weather.DayNumber, turbines))
        {
            return;
        }

        string zoneScope = string.IsNullOrWhiteSpace(evDef.ZoneScope) ? "site-wide" : evDef.ZoneScope;
        int trackerIdx = trackers.FindIndex(t =>
            string.Equals(t.EventId, evDef.EventId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(t.ZoneScope, zoneScope, StringComparison.OrdinalIgnoreCase));

        var tracker = trackerIdx >= 0
            ? trackers[trackerIdx]
            : new EventRuntimeTracker(evDef.EventId, zoneScope);

        if (tracker.Active)
        {
            return;
        }
        if (string.Equals(evDef.RetriggerPolicy, "ONCE_PER_CAREER", StringComparison.OrdinalIgnoreCase) && tracker.TriggerCount >= 1)
        {
            return;
        }
        if (tracker.CooldownTicksRemaining > 0)
        {
            return;
        }
        if (globalCooldownRemaining > 0 || currentStress + evDef.StressWeight > maxAllowedStress + 2.0)
        {
            return;
        }

        if (evDef.TriggerConditions is { } cond)
        {
            if (cond.MinAmbientTempC.HasValue && weather.AmbientTempC < cond.MinAmbientTempC.Value) return;
            if (cond.MaxAmbientTempC.HasValue && weather.AmbientTempC > cond.MaxAmbientTempC.Value) return;
            if (cond.MinWindSpeedMps.HasValue && weather.FreeStreamWindSpeedMps < cond.MinWindSpeedMps.Value) return;
            if (cond.MinPrecipitationMmph.HasValue && weather.PrecipitationMmph < cond.MinPrecipitationMmph.Value) return;
        }

        bool anyBurningNacelle = turbines.Any(static t => t.NacelleFireActive);
        bool convectiveStorm = weather.PrecipitationMmph >= 8.0 && weather.FreeStreamWindSpeedMps >= 14.0;
        bool freezingPrecip = weather.AmbientTempC <= 1.0 && weather.PrecipitationMmph >= 0.5;
        bool highWind = weather.FreeStreamWindSpeedMps >= 14.0;
        bool chainParentActive = evDef.ChainsFrom.Count > 0 && evDef.ChainsFrom.Any(parentId =>
            trackers.Any(t => string.Equals(t.EventId, parentId, StringComparison.OrdinalIgnoreCase)
                && (t.Active || (t.LastTriggeredTick > 0 && input.Tick - t.LastTriggeredTick <= TicksPerGameDay)))
            || wrenchHistory.Any(w => string.Equals(w.WrenchId, parentId, StringComparison.OrdinalIgnoreCase)
                && w.LastTriggeredTick > 0 && input.Tick - w.LastTriggeredTick <= TicksPerGameDay));

        bool equipmentStressMet = evDef.EventId switch
        {
            "bess-thermal-runaway-cascade" => plant.BessHvacFaulted
                || plant.BessRackTempC >= 36.0
                || (weather.AmbientTempC >= 30.0 && plant.BessPcsMode != BessPcsMode.IDLE),
            "legacy-gearbox-fatigue-cluster" => turbines.Count(static t =>
                t.ModelId.Contains("legacy", StringComparison.OrdinalIgnoreCase)
                && t.SafeTelemetry.GearboxWearPct >= 20.0) >= 3,
            _ => turbines.Any(static t =>
                t.OverallHealthPct < 65.0
                || t.SafeTelemetry.GearboxOilLevelPct < 40.0
                || t.SafeTelemetry.GearboxWearPct > 55.0)
        };

        double mapOverride = 1.0;
        if (evDef.MapWeightOverrides is not null && evDef.MapWeightOverrides.TryGetValue(_mapId, out double ov))
        {
            mapOverride = ov;
        }

        var eventRng = input.Rng.DeriveSubstream($"chaos-event-{evDef.EventId}");
        string? firedSource = null;

        foreach (var trig in evDef.Triggers)
        {
            double modifierScale = _modifiers.ResolveMultiplier(trig.MapModifierKey) * mapOverride;
            if (modifierScale <= 0.0)
            {
                continue;
            }

            double effectiveDailyProb = trig.SourceTag.ToUpperInvariant() switch
            {
                "BURNING_NACELLE" => anyBurningNacelle ? trig.BaseDailyProbability * 144.0 * modifierScale : 0.0,
                "LIGHTNING_STRIKE" => convectiveStorm ? trig.BaseDailyProbability * 24.0 * modifierScale : 0.0,
                "FREEZING_PRECIP_BAND" or "SUBZERO_FOG_RIME" => freezingPrecip ? trig.BaseDailyProbability * 8.0 * modifierScale : 0.0,
                "LOW_PUBLIC_SENTIMENT" => publicSentimentScore < 45.0
                    ? trig.BaseDailyProbability * (publicSentimentScore < 25.0 ? 3.0 : 1.0) * modifierScale
                    : 0.0,
                "ARSON_TRESPASS" => trig.BaseDailyProbability
                    * (publicSentimentScore < 50.0 ? 3.0 : 1.0)
                    * (plant.HasPlantUpgrade("SITE_PERIMETER_LIGHTING") ? 0.65 : 1.0)
                    * (plant.HasPlantUpgrade("SITE_REINFORCED_FENCING") ? 0.45 : 1.0)
                    * modifierScale,
                "HIGH_WIND" => highWind ? trig.BaseDailyProbability * fleetTempoScale * modifierScale : 0.0,
                _ when string.Equals(trig.TriggerKind, "EVENT_OR_WRENCH_CHAIN", StringComparison.OrdinalIgnoreCase) =>
                    chainParentActive ? trig.BaseDailyProbability * 12.0 * modifierScale : 0.0,
                _ when string.Equals(trig.TriggerKind, "EQUIPMENT_STATE", StringComparison.OrdinalIgnoreCase) =>
                    equipmentStressMet ? trig.BaseDailyProbability * 10.0 * fleetTempoScale * modifierScale : 0.0,
                _ => trig.BaseDailyProbability * fleetTempoScale * modifierScale
            };

            if (effectiveDailyProb <= 0.0)
            {
                continue;
            }

            // Continuous Poisson hazard rate conversion: P_tick = 1 - exp(-rate_per_day * daysElapsed).
            double tickProb = Math.Clamp(1.0 - Math.Exp(-effectiveDailyProb * daysElapsed), 0.0, 0.9999);
            if (eventRng.NextUnitDouble() < tickProb)
            {
                firedSource = trig.SourceTag;
                break;
            }
        }

        if (firedSource is null)
        {
            return;
        }

        EmitEventNow(
            evDef,
            firedSource,
            explicitTargetId: null,
            input.Tick,
            turbines,
            eventRng,
            ref currentStress,
            activeRecords,
            activeIds,
            trackers,
            emitted);
    }

    private void ProcessDebugChaosTriggers(
        EngineTickInput input,
        IReadOnlyList<TurbineUnitState> turbines,
        ref double currentStress,
        List<ActiveHiddenRootCause> activeRecords,
        List<string> activeIds,
        List<HiddenPropertyRecord> hiddenProps,
        List<EventRuntimeTracker> trackers,
        List<WrenchHistoryRecord> wrenchHistory,
        List<EventEnvelope> emitted)
    {
        var requests = new List<(string Kind, string? Id, string? TargetId, bool Immediate)>();
        foreach (var ev in input.IncomingEvents.Where(static e => e.EventType == "INTERNAL_DEBUG_CHAOS_TRIGGER"))
        {
            if (ev.Metadata is null) continue;
            ev.Metadata.TryGetValue("triggerKind", out string? kind);
            ev.Metadata.TryGetValue("eventId", out string? evId);
            ev.Metadata.TryGetValue("wrenchId", out string? wrId);
            ev.Metadata.TryGetValue("targetEntityId", out string? target);
            bool immediate = ev.Metadata.TryGetValue("immediate", out string? rawImm)
                && string.Equals(rawImm, "true", StringComparison.OrdinalIgnoreCase);
            requests.Add((kind ?? string.Empty, string.Equals(kind, "WRENCH", StringComparison.OrdinalIgnoreCase) ? wrId : evId, target, immediate));
        }
        foreach (var cmd in input.Commands.Where(static c =>
            c.Issuer == CommandIssuer.DEBUG_TOOLS
            && c.CommandType is CommandType.DEBUG_TRIGGER_EVENT or CommandType.DEBUG_TRIGGER_WRENCH))
        {
            bool isWrench = cmd.CommandType == CommandType.DEBUG_TRIGGER_WRENCH;
            cmd.Payload.TryGetValue(isWrench ? "wrenchId" : "eventId", out string? id);
            bool immediate = cmd.Payload.TryGetValue("immediate", out string? rawImm)
                && string.Equals(rawImm, "true", StringComparison.OrdinalIgnoreCase);
            requests.Add((isWrench ? "WRENCH" : "EVENT", id, cmd.TargetEntityId, immediate));
        }

        int seq = 0;
        foreach (var req in requests)
        {
            var dbgRng = input.Rng.DeriveSubstream($"chaos-debug-trigger-{seq++}");
            if (string.Equals(req.Kind, "EVENT", StringComparison.OrdinalIgnoreCase))
            {
                var evDef = !string.IsNullOrWhiteSpace(req.Id)
                    ? _events.FirstOrDefault(e => string.Equals(e.EventId, req.Id, StringComparison.OrdinalIgnoreCase))
                    : _events.FirstOrDefault(e => IsEventEligible(e, _mapId, _environment, _siteAccessMode, _includePlannedGate));
                if (evDef is not null)
                {
                    EmitEventNow(
                        evDef,
                        firedSource: "DEBUG_TRIGGER",
                        explicitTargetId: req.TargetId,
                        input.Tick,
                        turbines,
                        dbgRng,
                        ref currentStress,
                        activeRecords,
                        activeIds,
                        trackers,
                        emitted,
                        immediate: req.Immediate);
                }
            }
            else if (string.Equals(req.Kind, "WRENCH", StringComparison.OrdinalIgnoreCase))
            {
                var wrench = !string.IsNullOrWhiteSpace(req.Id)
                    ? _wrenches.FirstOrDefault(w => string.Equals(w.WrenchId, req.Id, StringComparison.OrdinalIgnoreCase))
                    : _wrenches.FirstOrDefault(w => IsWrenchEligible(w, _mapId, _siteAccessMode, _includePlannedGate));
                if (wrench is not null)
                {
                    EmitWrenchNow(
                        wrench,
                        explicitTargetId: req.TargetId,
                        input.Tick,
                        turbines,
                        dbgRng,
                        ref currentStress,
                        wrenchHistory,
                        emitted,
                        immediate: req.Immediate,
                        activeRecords: activeRecords,
                        activeIds: activeIds,
                        hiddenProps: hiddenProps);
                }
            }
        }
    }

    private bool TryFireDayOneChallenge(
        MapDayOneTriggerConfig config,
        EngineTickInput input,
        IReadOnlyList<TurbineUnitState> turbines,
        ref double currentStress,
        List<ActiveHiddenRootCause> activeRecords,
        List<string> activeIds,
        List<EventRuntimeTracker> trackers,
        List<WrenchHistoryRecord> wrenchHistory,
        List<EventEnvelope> emitted)
    {
        var eligibleEvents = _events
            .Where(e => IsEventEligible(e, _mapId, _environment, _siteAccessMode, _includePlannedGate)
                && e.TriggerConditions?.MaxSealIntegrityPct is null
                && (!config.ExcludeCatastrophic || IsNonCatastrophicDayOneEvent(e)))
            .OrderBy(static e => e.EventId, StringComparer.Ordinal)
            .ToList();

        var eligibleWrenches = _wrenches
            .Where(w => IsWrenchEligible(w, _mapId, _siteAccessMode, _includePlannedGate)
                && !string.Equals(w.Trigger.TriggerKind, "CREW_FATIGUE_ROLL", StringComparison.OrdinalIgnoreCase)
                && w.Trigger.BaseDailyProbability > 0.0
                && !string.Equals(w.TargetSelection, "COMPLETING_WORK_ORDER", StringComparison.OrdinalIgnoreCase)
                && (!string.Equals(w.TargetSelection, "RANDOM_ACTIVE_TURBINE", StringComparison.OrdinalIgnoreCase) || turbines.Count > 0)
                && (!config.ExcludeCatastrophic || w.StressWeight <= 2.0))
            .OrderBy(static w => w.WrenchId, StringComparer.Ordinal)
            .ToList();

        if (eligibleEvents.Count == 0 && eligibleWrenches.Count == 0)
        {
            return false;
        }

        var fireRng = input.Rng.DeriveSubstream("chaos-day1-fire");
        bool pickEvent = eligibleEvents.Count > 0
            && (eligibleWrenches.Count == 0 || fireRng.NextUnitDouble() < 0.60);

        if (pickEvent)
        {
            var chosen = eligibleEvents[(int)(fireRng.NextUnitDouble() * eligibleEvents.Count) % eligibleEvents.Count];
            EmitEventNow(
                chosen,
                firedSource: "DAY_ONE_CHALLENGE",
                explicitTargetId: null,
                input.Tick,
                turbines,
                fireRng,
                ref currentStress,
                activeRecords,
                activeIds,
                trackers,
                emitted);
            return true;
        }

        var chosenWrench = eligibleWrenches[(int)(fireRng.NextUnitDouble() * eligibleWrenches.Count) % eligibleWrenches.Count];
        EmitWrenchNow(
            chosenWrench,
            explicitTargetId: null,
            input.Tick,
            turbines,
            fireRng,
            ref currentStress,
            wrenchHistory,
            emitted);
        return true;
    }

    public static bool IsNonCatastrophicDayOneEvent(EventDefinition ev) =>
        ev.SurfaceSymptom.Severity != AlarmSeverity.EMERGENCY
        && ev.StressWeight <= 5.0;

}
