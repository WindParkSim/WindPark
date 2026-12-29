using System.Globalization;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.WeatherSite;

/// <summary>
/// Engine 1: Weather &amp; Site Engine.
/// Models slow-evolving weather systems with 12-48 game-hour (720-2,880 min) advance forecasts,
/// rarity-tiered rain/wind hazards (rare moderate rain, very rare severe rain/gale, extremely rare flooding),
/// a geo-engineered reliable wind corridor, and a realistic 24-hour diurnal wind cycle with subtle unpredictability.
/// </summary>
public sealed partial class WeatherSiteEngine : ISimulationEngine
{
    public const double LightRainThresholdMmph = 1.0;
    public const double CautionRainThresholdMmph = WeatherAndSecuritySensorDescriptors.RainWarningMmph;
    public const double SevereRainThresholdMmph = WeatherAndSecuritySensorDescriptors.RainCriticalMmph;
    public const double ExtremeFloodThresholdMmph = WeatherAndSecuritySensorDescriptors.CulvertFloodCriticalMmph;
    public const double CautionWindThresholdMps = WeatherAndSecuritySensorDescriptors.HighWindAdvisoryMps;
    public const double SevereWindThresholdMps = WeatherAndSecuritySensorDescriptors.SevereWindGaleMps;

    public const int MinForecastLeadTicks = 720;  // 12 game hours at 1 min/tick
    public const int MaxForecastLeadTicks = 2880; // 48 game hours at 1 min/tick

    public const long WeatherQueueHorizonTicks = 10_080L; // 7 simulated days at 1 min/tick
    public const long NwsWatchLeadTicks = 4_320L;         // 72 simulated hours out
    public const long NwsAdvisoryLeadTicks = 1_440L;      // 24 simulated hours out

    private readonly bool _enableDynamicRainFronts;

    public string ModuleId => "engine-weather-site";
    public EngineId EngineId => EngineId.WEATHER_SITE;
    public CriticalityTier CriticalityTier => CriticalityTier.TIER_1_ENGINE_SUPERVISED;
    public int SimulatedLatencyTicks { get; }
    public TimeSpan WatchdogTimeout { get; }

    public WeatherSiteEngine(
        int simulatedLatencyTicks = 0,
        TimeSpan? watchdogTimeout = null,
        bool enableDynamicRainFronts = false)
    {
        SimulatedLatencyTicks = simulatedLatencyTicks;
        WatchdogTimeout = watchdogTimeout ?? TimeSpan.FromSeconds(2);
        _enableDynamicRainFronts = enableDynamicRainFronts;
    }

    public Task<EngineTickOutput> ExecuteTickAsync(EngineTickInput input, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var prev = input.ReadOnlyWorld.WeatherSite;
        var prevWxInt = input.ReadOnlyWorld.SafeDomainInternal.SafeWeather;
        var activeEvent = prevWxInt.ActiveEvent;
        var pendingArrivalEvent = prevWxInt.PendingArrivalEvent;
        int eventTicksRemaining = prevWxInt.EventTicksRemaining;
        int cooldownTicksRemaining = prevWxInt.CooldownTicksRemaining;
        bool forecastAnnounced = prevWxInt.ForecastAnnounced;
        double synopticWindOffsetMps = prevWxInt.SynopticWindOffsetMps;
        double gustPerturbationMps = prevWxInt.GustPerturbationMps;
        double diurnalPhaseShiftHours = prevWxInt.DiurnalPhaseShiftHours;
        double diurnalAmplitudeScale = prevWxInt.DiurnalAmplitudeScale <= 0.0 ? 1.0 : prevWxInt.DiurnalAmplitudeScale;
        bool cycleModifiersInitialized = prevWxInt.CycleModifiersInitialized;
        var prevInternalQueue = prevWxInt.SafeInternalWeatherQueue;
        var windDynamics = prevWxInt.SafeWindDynamics;
        bool manualWindStyleOverride = false;
        var emitted = new List<EventEnvelope>();

        // 0. Advance 24-hour simulation clock (1 tick = SimulatedMinutesPerTick, default 1 min).
        int stepMinutes = Math.Max(1, input.SimulatedMinutesPerTick);
        int totalMinutes = prev.MinuteOfDay + stepMinutes;
        int nextDay = prev.DayNumber + (totalMinutes / 1440);
        int nextMinuteOfDay = totalMinutes % 1440;
        double hourOfDay = nextMinuteOfDay / 60.0;

        // Initialize or subtly perturb daily wind-cycle modifiers at midnight for realistic day-to-day variation.
        if (!cycleModifiersInitialized)
        {
            diurnalPhaseShiftHours = input.Rng.NextRange(-0.9, 0.9);
            diurnalAmplitudeScale = input.Rng.NextRange(0.90, 1.12);
            cycleModifiersInitialized = true;
        }
        else if (nextDay > prev.DayNumber)
        {
            diurnalPhaseShiftHours = Math.Clamp(diurnalPhaseShiftHours + input.Rng.NextRange(-0.45, 0.45), -1.5, 1.5);
            diurnalAmplitudeScale = Math.Clamp(diurnalAmplitudeScale + input.Rng.NextRange(-0.08, 0.08), 0.82, 1.18);
        }

        // Update slow synoptic wind drift + responsive per-minute turbulent fluctuation.
        synopticWindOffsetMps = Math.Clamp(
            (synopticWindOffsetMps * 0.985) + input.Rng.NextRange(-0.07, 0.07),
            -1.5,
            1.5);
        var regime = prev.SafeWindRegimeProfile;
        var regimeRng = input.Rng.DeriveSubstream("wx-regime");
        double daysElapsed = stepMinutes / 1440.0;
        bool nextFrontFlipped = prev.SynopticFrontFlipped;
        bool nextDesertLull = prev.DesertLullActive;
        bool nextSustainedGale = prev.SustainedGaleActive;
        int nextRegimePhaseMin = Math.Max(0, prev.RegimePhaseMinutesRemaining - stepMinutes);

        if (nextRegimePhaseMin <= 0)
        {
            // Transition synoptic frontal/monsoon flip, desert lull, or sustained Great Lakes gale cleanly on seeded PRNG!
            if (nextFrontFlipped)
            {
                nextFrontFlipped = false;
            }
            else if (regime.FrontalFlipIntervalDays > 0.5 && regimeRng.NextUnitDouble() < (daysElapsed / regime.FrontalFlipIntervalDays))
            {
                nextFrontFlipped = true;
                nextRegimePhaseMin = (int)Math.Round(regimeRng.NextRange(18.0, 48.0) * 60.0);
            }

            if (nextDesertLull)
            {
                nextDesertLull = false;
            }
            else if (regime.LullProbabilityPerDay > 0.01 && regimeRng.NextUnitDouble() < (regime.LullProbabilityPerDay * daysElapsed))
            {
                nextDesertLull = true;
                nextRegimePhaseMin = Math.Max(nextRegimePhaseMin, (int)Math.Round(regimeRng.NextRange(3.0, 8.0) * 60.0));
            }

            if (nextSustainedGale)
            {
                nextSustainedGale = false;
            }
            else if (regime.RegimeType == WindRegimeType.SUSTAINED_LAKES_GALES && regimeRng.NextUnitDouble() < (0.14 * daysElapsed))
            {
                nextSustainedGale = true;
                nextRegimePhaseMin = Math.Max(nextRegimePhaseMin, (int)Math.Round(regime.GalePersistenceHours * 60.0));
            }
        }

        double prevSynopticBearing = prev.ActiveSynopticBearingDeg ?? prev.PrevailingWindCorridorDeg;
        double desiredSynopticBearing = nextFrontFlipped ? regime.SecondaryWindDeg : prev.PrevailingWindCorridorDeg;
        double bearingDelta = NormalizeSignedAngle(desiredSynopticBearing - prevSynopticBearing);
        double maxBearingStep = Math.Max(1.0, (stepMinutes / 60.0) * 14.0);
        double nextSynopticBearing = (prevSynopticBearing + Math.Clamp(bearingDelta, -maxBearingStep, maxBearingStep) + 360.0) % 360.0;

        double gustScale = Math.Clamp(regime.GustVariabilityScale, 0.4, 2.5);
        gustPerturbationMps = Math.Clamp(
            (gustPerturbationMps * 0.80) + input.Rng.NextRange(-0.38 * gustScale, 0.38 * gustScale),
            -1.2 * gustScale,
            1.2 * gustScale);

        double regimeDiurnalFactor = Math.Clamp(regime.DiurnalSpeedAmplitudeMps / 2.4, 0.75, 1.25);
        double diurnalTargetWind = ComputeDiurnalWindTargetMps(hourOfDay, diurnalPhaseShiftHours, diurnalAmplitudeScale * regimeDiurnalFactor)
            + synopticWindOffsetMps
            + gustPerturbationMps;
        if (regime.RegimeType == WindRegimeType.MARINE_HIGH_CAPACITY)
        {
            diurnalTargetWind += 1.4;
        }
        else if (nextDesertLull)
        {
            diurnalTargetWind = Math.Clamp(2.2 + (gustPerturbationMps * 0.35), 1.2, 3.2);
        }
        else if (nextSustainedGale)
        {
            diurnalTargetWind = Math.Clamp(16.8 + (gustPerturbationMps * 0.9), 14.5, 20.5);
        }
        diurnalTargetWind = nextDesertLull
            ? Math.Clamp(diurnalTargetWind, 1.2, 3.4)
            : (nextSustainedGale ? Math.Clamp(diurnalTargetWind, 14.0, 21.0) : Math.Clamp(diurnalTargetWind, 5.6, 14.8));

        double nextWind = prev.FreeStreamWindSpeedMps;
        double nextPrecip = prev.PrecipitationMmph;
        double nextDir = prev.WindDirectionDeg;
        bool nextIceExclusion = prev.IceThrowExclusionActive;
        double nextSmokePlume = Math.Max(0.0, Math.Round(prev.SmokePlumeDensityRatio - (0.0025 * stepMinutes), 4));
        double nextDustStorm = Math.Max(0.0, Math.Round(prev.DustStormIntensityRatio - (0.0080 * stepMinutes), 4));
        var nextWildlifePolicy = prev.WildlifeCurtailmentPolicy;
        double nextAvianActivity = Math.Max(0.0, Math.Round(prev.AvianFlockActivityRatio - (0.0015 * stepMinutes), 4));
        double nextBatActivity = Math.Max(0.0, Math.Round(prev.BatActivityRatio - (0.0020 * stepMinutes), 4));
        bool nextShadowFlickerEnabled = prev.SiteAccessMode == SiteAccessMode.ONSHORE && prev.ShadowFlickerCurtailmentEnabled;
        double nextAnnualFlickerHours = prev.AnnualShadowFlickerHours;
        bool nextFlickerFineLevied = prev.ShadowFlickerFineLevied;
        if (nextDay > prev.DayNumber && ((nextDay - 1) % 365) == 0)
        {
            nextAnnualFlickerHours = 0.0;
            nextFlickerFineLevied = false;
        }
        bool nextWildlifeCurtailActive = false;
        bool nextWildfireFront = prev.ActiveWildfireFront;
        if (input.IncomingEvents.Any(static e =>
            e.EventType == "EMERGENCY_RESCUE_COMPLETED"
            && e.Metadata is not null
            && e.Metadata.TryGetValue("emergencyAgency", out var ag)
            && string.Equals(ag, nameof(EmergencyAgencyType.FIRE), StringComparison.OrdinalIgnoreCase)))
        {
            nextWildfireFront = false;
        }
        bool heatWaveForced = false;
        bool freezingEventForced = false;
        bool manualOverrideApplied = false;
        bool clearOverrideApplied = false;

        foreach (var cmd in input.Commands.Where(static c => c.CommandType == CommandType.SET_CURTAILMENT_MODE))
        {
            if (cmd.Payload.TryGetValue("shadowFlickerEnabled", out var rawFlick)
                && bool.TryParse(rawFlick, out bool parsedFlick))
            {
                nextShadowFlickerEnabled = prev.SiteAccessMode == SiteAccessMode.ONSHORE && parsedFlick;
                emitted.Add(new EventEnvelope(
                    EventId: $"flick-101-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WEATHER_SITE,
                    TargetEntityId: "MET-001",
                    EventType: "SHADOW_FLICKER_POLICY_UPDATED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "FLICK-101",
                    Summary: prev.SiteAccessMode == SiteAccessMode.OFFSHORE
                        ? "MET-001: Shadow flicker curtailment is N/A for offshore marine sites."
                        : (nextShadowFlickerEnabled
                            ? "MET-001: Auto shadow-flicker curtailment enabled."
                            : "MET-001: Auto shadow-flicker curtailment disabled."),
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = "MET-001-RTU",
                        ["sensorSource"] = "Site Environmental Compliance Controller (MET-001-RTU)"
                    }));
            }

            string? rawWild = null;
            if (!cmd.Payload.TryGetValue("wildlifeMode", out rawWild))
            {
                cmd.Payload.TryGetValue("mode", out rawWild);
            }
            if (!string.IsNullOrWhiteSpace(rawWild)
                && Enum.TryParse<WildlifeCurtailmentPolicy>(rawWild, true, out var parsedWild))
            {
                nextWildlifePolicy = parsedWild;
                emitted.Add(new EventEnvelope(
                    EventId: $"wild-101-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WEATHER_SITE,
                    TargetEntityId: "MET-001",
                    EventType: "WILDLIFE_CURTAILMENT_POLICY_UPDATED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "WILD-101",
                    Summary: parsedWild == WildlifeCurtailmentPolicy.AUTO_SMART
                        ? "MET-001: Wildlife smart curtailment set to AUTO_SMART."
                        : "MET-001: Wildlife curtailment set to MANUAL.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = "MET-001-RTU",
                        ["sensorSource"] = "Site Wildlife Monitoring & Curtailment Controller (MET-001-RTU)"
                    }));
            }
        }

        foreach (var cmd in input.Commands.Where(static c => c.CommandType == CommandType.ENFORCE_EXCLUSION_LOCKOUT))
        {
            if (cmd.Payload.TryGetValue("active", out var rawActive) && bool.TryParse(rawActive, out bool parsedActive))
            {
                nextIceExclusion = parsedActive;
            }
            else
            {
                nextIceExclusion = !nextIceExclusion;
            }
            emitted.Add(new EventEnvelope(
                EventId: $"ice-excl-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WEATHER_SITE,
                TargetEntityId: "MET-001",
                EventType: "ICE_THROW_EXCLUSION_UPDATED",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "ICE-102",
                Summary: nextIceExclusion
                    ? "SITE: Ice-throw safety exclusion zone engaged. Field crews held clear of iced rotors."
                    : "SITE: Ice-throw safety exclusion zone cleared. Normal site crew access restored.",
                Metadata: new Dictionary<string, string>
                {
                    ["controllerModuleId"] = "MET-001-RTU",
                    ["sensorSource"] = "Site Weather & Ice-Throw Safety Controller (MET-001-RTU)"
                }));
        }

        // 0a-2. BL-081 Step 7: Plant Emergency Shutdown compliance normalization (disable ice-throw, wildlife manual, shadow flicker off).
        if (input.IncomingEvents.Any(static e => e.EventType == "INTERNAL_PLANT_EMERGENCY_NORMALIZE_CONTROLS"))
        {
            nextIceExclusion = false;
            nextWildlifePolicy = WildlifeCurtailmentPolicy.MANUAL;
            nextWildlifeCurtailActive = false;
            nextShadowFlickerEnabled = false;
        }

        // 0b. Forward DEBUG_TOOLS Chaos Event/Wrench injection commands via INTERNAL_BUS_ONLY handoff
        // (preserving CommandRouter / schema invariant that CHAOS_ENGINE is never a command targetEngine, BL-056).
        foreach (var cmd in input.Commands.Where(static c =>
            c.Issuer == CommandIssuer.DEBUG_TOOLS
            && c.CommandType is CommandType.DEBUG_TRIGGER_EVENT or CommandType.DEBUG_TRIGGER_WRENCH))
        {
            var meta = new Dictionary<string, string>(cmd.Payload, StringComparer.OrdinalIgnoreCase)
            {
                ["triggerKind"] = cmd.CommandType == CommandType.DEBUG_TRIGGER_EVENT ? "EVENT" : "WRENCH"
            };
            if (!string.IsNullOrWhiteSpace(cmd.TargetEntityId))
            {
                meta["targetEntityId"] = cmd.TargetEntityId;
            }
            emitted.Add(new EventEnvelope(
                EventId: $"int-dbg-chaos-{cmd.CommandId}-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WEATHER_SITE,
                TargetEntityId: cmd.TargetEntityId ?? "site-wide",
                EventType: "INTERNAL_DEBUG_CHAOS_TRIGGER",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                AlarmCode: null,
                Summary: "Internal debug Chaos trigger handoff bypassing map hold periods.",
                Metadata: meta));
        }

        // 1. Handle explicit DEBUG_SET_WEATHER commands first.
        foreach (var cmd in input.Commands.Where(static c => c.CommandType == CommandType.DEBUG_SET_WEATHER))
        {
            if (!cmd.Payload.TryGetValue("preset", out string? preset)) continue;
            manualOverrideApplied = true;

            switch (preset.ToUpperInvariant())
            {
                case "LIGHT_RAIN_FORECAST":
                    activeEvent = WeatherEventMode.FORECAST_PENDING;
                    pendingArrivalEvent = WeatherEventMode.LIGHT_RAIN;
                    eventTicksRemaining = MinForecastLeadTicks; // 720 sim min (12 game hr)
                    forecastAnnounced = false;
                    nextPrecip = 0.0;
                    break;
                case "LIGHT_RAIN":
                    activeEvent = WeatherEventMode.LIGHT_RAIN;
                    pendingArrivalEvent = WeatherEventMode.NONE;
                    eventTicksRemaining = 110;
                    forecastAnnounced = true;
                    nextPrecip = 2.0;
                    break;
                case "RAIN":
                    activeEvent = WeatherEventMode.RAIN_FRONT;
                    pendingArrivalEvent = WeatherEventMode.NONE;
                    eventTicksRemaining = 95;
                    forecastAnnounced = true;
                    nextPrecip = 6.2;
                    break;
                case "SEVERE_RAIN":
                    activeEvent = WeatherEventMode.SEVERE_RAIN;
                    pendingArrivalEvent = WeatherEventMode.NONE;
                    eventTicksRemaining = 65;
                    forecastAnnounced = true;
                    nextPrecip = 14.0;
                    break;
                case "FLOOD":
                    activeEvent = WeatherEventMode.SEVERE_FLOOD;
                    pendingArrivalEvent = WeatherEventMode.NONE;
                    eventTicksRemaining = 60;
                    forecastAnnounced = true;
                    nextPrecip = 19.5;
                    break;
                case "HIGH_WIND":
                    activeEvent = WeatherEventMode.HIGH_WIND_CAUTION;
                    pendingArrivalEvent = WeatherEventMode.NONE;
                    eventTicksRemaining = 90;
                    forecastAnnounced = true;
                    nextWind = 16.5;
                    break;
                case "SEVERE_GALE":
                    activeEvent = WeatherEventMode.SEVERE_GALE;
                    pendingArrivalEvent = WeatherEventMode.NONE;
                    eventTicksRemaining = 50;
                    forecastAnnounced = true;
                    nextWind = 25.5;
                    break;
                case "FREEZING_RAIN":
                    activeEvent = WeatherEventMode.RAIN_FRONT;
                    pendingArrivalEvent = WeatherEventMode.NONE;
                    eventTicksRemaining = 120;
                    forecastAnnounced = true;
                    nextPrecip = 4.5;
                    freezingEventForced = true;
                    break;
                case "HEAT_WAVE":
                    activeEvent = WeatherEventMode.NONE;
                    pendingArrivalEvent = WeatherEventMode.NONE;
                    eventTicksRemaining = 180;
                    heatWaveForced = true;
                    nextPrecip = 0.0;
                    break;
                case "SMOKE_PLUME":
                    nextSmokePlume = 0.85;
                    break;
                case "DUST_STORM":
                    nextDustStorm = 0.90;
                    nextWind = Math.Max(nextWind, 18.0);
                    break;
                case "WILDLIFE_PEAK":
                    nextAvianActivity = 0.82;
                    nextBatActivity = 0.78;
                    break;
                case "CLEAR":
                    clearOverrideApplied = true;
                    activeEvent = WeatherEventMode.NONE;
                    pendingArrivalEvent = WeatherEventMode.NONE;
                    eventTicksRemaining = 0;
                    cooldownTicksRemaining = 180;
                    forecastAnnounced = false;
                    synopticWindOffsetMps = 0.0;
                    gustPerturbationMps = 0.0;
                    windDynamics = WindDynamicsInternalState.Default;
                    nextWind = 9.5;
                    nextPrecip = 0.0;
                    nextSmokePlume = 0.0;
                    nextDustStorm = 0.0;
                    nextAvianActivity = 0.0;
                    nextBatActivity = 0.0;
                    nextWildfireFront = false;
                    nextDir = prev.PrevailingWindCorridorDeg;
                    emitted.Add(new EventEnvelope(
                        EventId: $"wx-clear-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WEATHER_SITE,
                        TargetEntityId: "MET-001",
                        EventType: "WEATHER_CONDITIONS_CLEARED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "WX-100",
                        Summary: "MET-001: Weather conditions cleared to nominal baseline (9.5 m/s, dry).",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "Debug Simulation Console Override"
                        }));
                    break;
            }
        }

        // 1B. Handle explicit DEBUG_SET_WIND_STYLE commands (BL-136) for testing natural wind boundaries.
        foreach (var cmd in input.Commands.Where(static c => c.CommandType == CommandType.DEBUG_SET_WIND_STYLE))
        {
            if (!cmd.Payload.TryGetValue("style", out string? rawStyle)
                || !Enum.TryParse<WindStyleKind>(rawStyle, ignoreCase: true, out var targetStyle))
            {
                continue;
            }

            WindTransitionProfile? profileOverride = null;
            if (cmd.Payload.TryGetValue("profile", out string? rawProfile)
                && Enum.TryParse<WindTransitionProfile>(rawProfile, ignoreCase: true, out var parsedProfile))
            {
                profileOverride = parsedProfile;
            }

            int? durOverride = cmd.Payload.TryGetValue("durationTicks", out string? rawDur)
                && int.TryParse(rawDur, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedDur)
                ? parsedDur
                : null;
            int? holdOverride = cmd.Payload.TryGetValue("holdTicks", out string? rawHold)
                && int.TryParse(rawHold, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedHold)
                ? parsedHold
                : null;
            bool immediateStyle = cmd.Payload.TryGetValue("immediate", out string? rawImm)
                && string.Equals(rawImm, "true", StringComparison.OrdinalIgnoreCase);

            windDynamics = WindDynamicsSubsystem.BeginTransition(
                windDynamics,
                targetStyle,
                profileOverride,
                durOverride,
                holdOverride,
                immediateStyle);
            manualWindStyleOverride = true;
        }

        // 2. Advance active weather event timers & natural slow-paced weather transitions.
        if (!manualOverrideApplied)
        {
            AdvanceActiveEventTimers(
                input.Rng,
                ref activeEvent,
                ref pendingArrivalEvent,
                ref eventTicksRemaining,
                ref cooldownTicksRemaining,
                ref forecastAnnounced);

            switch (activeEvent)
            {
                case WeatherEventMode.FORECAST_PENDING:
                    // Weather front is still approaching (0.5 - 2.0h away): follow dynamic diurnal wind, stay dry.
                    nextWind = MoveToward(prev.FreeStreamWindSpeedMps, diurnalTargetWind, 0.45);
                    nextPrecip = Math.Max(0.0, Math.Round(prev.PrecipitationMmph - 0.25, 2));
                    break;

                case WeatherEventMode.LIGHT_RAIN:
                    // Gentle light rain (1.3-2.6 mm/h): slow gradual ramp, blue INFO alert, subtle seepage.
                    nextWind = MoveToward(prev.FreeStreamWindSpeedMps, Math.Clamp(diurnalTargetWind + 0.3, 5.8, 13.6), 0.40);
                    nextPrecip = Math.Round(MoveToward(prev.PrecipitationMmph, 1.95 + input.Rng.NextRange(-0.35, 0.45), 0.35), 2);
                    break;

                case WeatherEventMode.HIGH_WIND_CAUTION:
                    // Elevated wind corridor (14.6-18.2 m/s): yellow caution + elevated wear, stays online.
                    nextWind = MoveToward(prev.FreeStreamWindSpeedMps, 16.2 + (gustPerturbationMps * 1.15), 0.42);
                    nextPrecip = Math.Max(0.0, Math.Round(prev.PrecipitationMmph - 0.25, 2));
                    break;

                case WeatherEventMode.RAIN_FRONT:
                    // Rare moderate rain front (5.4-8.8 mm/h): yellow caution alert.
                    nextWind = MoveToward(prev.FreeStreamWindSpeedMps, Math.Clamp(diurnalTargetWind + 0.8, 6.0, 13.8), 0.45);
                    nextPrecip = Math.Round(MoveToward(prev.PrecipitationMmph, 6.6 + input.Rng.NextRange(-0.8, 1.3), 0.45), 2);
                    break;

                case WeatherEventMode.SEVERE_RAIN:
                    // Very rare severe rainfall (12.5-16.2 mm/h): red critical alert.
                    nextWind = MoveToward(prev.FreeStreamWindSpeedMps, Math.Clamp(diurnalTargetWind + 2.2, 8.0, 17.5), 0.50);
                    nextPrecip = Math.Round(MoveToward(prev.PrecipitationMmph, 14.2 + input.Rng.NextRange(-1.0, 1.5), 0.65), 2);
                    break;

                case WeatherEventMode.SEVERE_FLOOD:
                    // Extremely rare torrential flooding (18.5-22.5 mm/h): red critical flood & culvert washout.
                    nextWind = MoveToward(prev.FreeStreamWindSpeedMps, Math.Clamp(diurnalTargetWind + 3.0, 9.0, 18.5), 0.55);
                    nextPrecip = Math.Round(MoveToward(prev.PrecipitationMmph, 19.8 + input.Rng.NextRange(-1.0, 2.0), 0.80), 2);
                    break;

                case WeatherEventMode.SEVERE_GALE:
                    // Very rare station-level gale (23.2-26.2 m/s): red critical alert & cut-out risk.
                    nextWind = MoveToward(prev.FreeStreamWindSpeedMps, 24.8 + (gustPerturbationMps * 1.25), 0.65);
                    nextPrecip = Math.Max(0.0, Math.Round(prev.PrecipitationMmph - 0.20, 2));
                    break;

                default:
                    // Nominal weather: smooth dynamic diurnal wind + gentle gradual drying.
                    double nominalWindStep = (nextDesertLull || nextSustainedGale)
                        ? Math.Max(0.48, 0.35 * Math.Max(1.0, stepMinutes / 10.0))
                        : 0.48;
                    nextWind = MoveToward(prev.FreeStreamWindSpeedMps, diurnalTargetWind, nominalWindStep);
                    nextPrecip = Math.Max(0.0, Math.Round(prev.PrecipitationMmph - 0.22, 2));
                    break;
            }
        }

        // Emit advance forecast alert (12 - 48 game hours before arrival) once on entering FORECAST_PENDING.
        if (activeEvent == WeatherEventMode.FORECAST_PENDING && !forecastAnnounced)
        {
            forecastAnnounced = true;
            EmitAdvanceForecastAlert(emitted, input.Tick, nextDay, nextMinuteOfDay, pendingArrivalEvent, eventTicksRemaining * stepMinutes);
        }

        // BL-052: Map-specific wind direction anchored to PrevailingWindCorridorDeg + synoptic fronts / diurnal coastal swings / regional spread.
        if (!manualOverrideApplied)
        {
            double baseBearing = nextSynopticBearing;
            if (regime.RegimeType == WindRegimeType.DIURNAL_COASTAL_BREEZE)
            {
                // Afternoon onshore sea breeze (~15:00) smoothly reversing toward overnight offshore drainage (~03:00)!
                double onshoreWeight = 0.5 + (0.5 * Math.Sin((hourOfDay - 9.0) * (Math.PI / 12.0)));
                double swingDeg = NormalizeSignedAngle(regime.SecondaryWindDeg - prev.PrevailingWindCorridorDeg);
                baseBearing = (prev.PrevailingWindCorridorDeg + ((1.0 - onshoreWeight) * swingDeg) + 360.0) % 360.0;
            }
            double offsetFromCorridor = NormalizeSignedAngle(prev.WindDirectionDeg - baseBearing);
            double diurnalBreezeShift = (regime.RegimeType == WindRegimeType.DIURNAL_COASTAL_BREEZE ? 4.0 : Math.Min(28.0, regime.DiurnalDirectionSwingDeg * 0.45))
                * Math.Sin((hourOfDay - 9.0) * (Math.PI / 12.0));
            double pullToCorridor = (diurnalBreezeShift - offsetFromCorridor) * (regime.RegimeType == WindRegimeType.DIURNAL_COASTAL_BREEZE ? 0.25 : 0.12);
            double veerScale = Math.Clamp(regime.DirectionalSpreadDeg / 17.5, 0.55, 2.8);
            double veerJitter = input.Rng.NextRange(-1.15 * veerScale, 1.15 * veerScale);
            double maxCorridorSpread = activeEvent == WeatherEventMode.SEVERE_GALE
                ? Math.Max(26.0, regime.DirectionalSpreadDeg + 10.0)
                : regime.DirectionalSpreadDeg;
            double clampedOffset = Math.Clamp(offsetFromCorridor + pullToCorridor + veerJitter, -maxCorridorSpread, maxCorridorSpread);
            nextDir = (baseBearing + clampedOffset + 360.0) % 360.0;
        }

        // 2B. Maintain hidden 7-day rolling InternalWeatherQueue (INTERNAL_ONLY, persisted in DomainInternal.Weather).
        //     Ingest Chaos weather queue pushes, deterministically replenish out to +7 days (10,080 min),
        //     apply active queued storm effects, and emit standardized <=360-char NWS WATCH/ADVISORY/WARNING bulletins.
        var weatherQueue = MaintainAndEvaluate7DayWeatherQueue(
            prev: prev,
            prevInternalQueue: prevInternalQueue,
            input: input,
            nextDay: nextDay,
            nextMinuteOfDay: nextMinuteOfDay,
            clearOverrideApplied: clearOverrideApplied,
            ref nextWind,
            ref nextPrecip,
            ref nextSmokePlume,
            ref nextDustStorm,
            out double queuedTempDeltaC,
            out double? queuedHumidityTarget,
            out double? queuedCloudTarget,
            out double? queuedMinGustMps,
            out bool queuedBlocksCrane,
            out double queuedRoadMultiplier,
            out double approachingStormCloudBoost,
            out WindStyleKind? requestedWindStyle,
            out WindTransitionProfile? requestedWindProfile,
            emitted: emitted);

        if (!manualWindStyleOverride && requestedWindStyle.HasValue && requestedWindStyle.Value != windDynamics.TargetStyle)
        {
            windDynamics = WindDynamicsSubsystem.BeginTransition(
                windDynamics,
                requestedWindStyle.Value,
                requestedWindProfile);
        }

        // Real 4-season + diurnal ambient temperature (preserving cold-climate / freezing-rain events cleanly) & air density.
        int calendarDayOfYear = SeasonalClimateMath.ResolveCalendarDayOfYear(nextDay, prev.SeasonStartDayOfYear);
        double tempDiurnal = SeasonalClimateMath.ComputeSeasonalDiurnalTargetTempC(
                calendarDayOfYear,
                hourOfDay,
                prev.BaselineAmbientTempC,
                prev.SeasonalTempAmplitudeC)
            - (nextPrecip >= LightRainThresholdMmph ? 2.2 : 0.0)
            + queuedTempDeltaC;
        double nextTempC = heatWaveForced
            ? 44.0
            : (freezingEventForced
                ? -3.5
                : (Math.Abs(queuedTempDeltaC) >= 8.0
                    ? Math.Round(MoveToward(prev.AmbientTempC, Math.Clamp(tempDiurnal, -32.0, 48.0), 0.35), 2)
                    : (prev.AmbientTempC <= 1.5 && nextPrecip >= 0.4
                        ? Math.Round(Math.Clamp(prev.AmbientTempC, -24.0, 0.5), 2)
                        : Math.Round(MoveToward(prev.AmbientTempC, tempDiurnal, 0.12), 2))));
        double nextAirDensity = Math.Round(1.225 * (288.15 / (273.15 + nextTempC)), 4);

        // Live relative humidity (%) and sky cloud cover (%) driven by biome baseline, diurnal cycle, precip, and queued fronts.
        double baselineHumidity = ResolveBiomeBaselineHumidityPct(prev.MapId, prev.SiteAccessMode);
        double diurnalHumidityOffset = 10.0 * Math.Cos((hourOfDay - 4.5) * (Math.PI / 12.0));
        double precipHumidityBoost = nextPrecip >= SevereRainThresholdMmph
            ? 38.0
            : (nextPrecip >= LightRainThresholdMmph ? 22.0 + (nextPrecip * 1.4) : 0.0);
        double targetHumidityPct = queuedHumidityTarget ?? Math.Clamp(
            baselineHumidity + diurnalHumidityOffset + precipHumidityBoost
            - (heatWaveForced ? 26.0 : 0.0)
            - (nextDustStorm * 18.0)
            - (nextSmokePlume * 12.0),
            10.0,
            99.0);
        if (clearOverrideApplied)
        {
            targetHumidityPct = baselineHumidity;
        }
        double nextHumidityPct = Math.Round(
            clearOverrideApplied
                ? targetHumidityPct
                : MoveToward(prev.RelativeHumidityPct, Math.Clamp(targetHumidityPct, 8.0, 100.0), 0.65),
            1);

        double baselineCloud = ResolveBiomeBaselineCloudPct(prev.MapId, prev.SiteAccessMode);
        double precipCloudTarget = nextPrecip >= CautionRainThresholdMmph
            ? 96.0
            : (nextPrecip >= LightRainThresholdMmph ? 82.0 : 0.0);
        double targetCloudPct = queuedCloudTarget ?? Math.Clamp(
            Math.Max(
                baselineCloud + ((nextHumidityPct - baselineHumidity) * 0.45) + approachingStormCloudBoost,
                precipCloudTarget),
            0.0,
            100.0);
        if (clearOverrideApplied)
        {
            targetCloudPct = Math.Min(20.0, baselineCloud);
        }
        double nextCloudCoverPct = Math.Round(
            clearOverrideApplied
                ? targetCloudPct
                : MoveToward(prev.CloudCoverPct, Math.Clamp(targetCloudPct, 0.0, 100.0), 0.90),
            1);

        var windDynRng = input.Rng.DeriveSubstream("wx-wind-dynamics");
        var windDynOut = WindDynamicsSubsystem.Step(
            windDynamics,
            hourOfDay,
            nextCloudCoverPct,
            stepMinutes,
            manualWindStyleOverride,
            _enableDynamicRainFronts,
            windDynRng);
        windDynamics = windDynOut.NextState;

        if (!manualOverrideApplied && !clearOverrideApplied)
        {
            bool hasNonDefaultStyle = windDynamics.CurrentStyle != WindStyleKind.SMOOTH_PREVAILING
                || windDynamics.TargetStyle != WindStyleKind.SMOOTH_PREVAILING
                || windDynamics.TransitionElapsedTicks < windDynamics.TransitionDurationTicks;
            if (hasNonDefaultStyle)
            {
                nextWind = Math.Clamp((nextWind * windDynOut.SpeedScale) + windDynOut.NocturnalJetBoostMps, 0.8, 38.0);
                nextDir = (nextDir + windDynOut.DirectionOffsetDeg + 360.0) % 360.0;
            }
            else if (windDynOut.NocturnalJetBoostMps > 0.0 && nextWind > 2.5)
            {
                nextWind = Math.Clamp(nextWind + windDynOut.NocturnalJetBoostMps, 0.8, 38.0);
            }
        }

        double gustSpread = (activeEvent == WeatherEventMode.SEVERE_GALE
            ? input.Rng.NextRange(1.8, 4.4)
            : input.Rng.NextRange(0.7, 2.3)) * gustScale * windDynOut.GustSpreadMultiplier;
        double nextGust = Math.Max(nextWind, nextWind + gustSpread);
        if (queuedMinGustMps.HasValue)
        {
            nextGust = Math.Max(nextGust, queuedMinGustMps.Value);
        }
        var plantUpgrades = input.ReadOnlyWorld.PlantBessGrid;
        bool hasServiceFleetUpgrade = plantUpgrades.HasPlantUpgrade("ACC_SERVICE_FLEET_SPECIAL");
        bool craneAllowed = !queuedBlocksCrane && nextGust < (hasServiceFleetUpgrade ? 13.5 : 12.5);
        double rawRoadMultiplier = Math.Max(
            queuedRoadMultiplier,
            nextPrecip >= ExtremeFloodThresholdMmph
                ? 2.40
                : (nextPrecip >= SevereRainThresholdMmph ? 1.65 : (nextPrecip >= 8.0 ? 1.25 : 1.0)));
        double roadMultiplier = (rawRoadMultiplier > 1.0 && plantUpgrades.HasPlantUpgrade("SITE_ROAD_STABILIZATION"))
            ? Math.Round(1.0 + ((rawRoadMultiplier - 1.0) * 0.40), 2)
            : rawRoadMultiplier;

        // Handle Local Weather Bureau (NWS WFO) 72-Hour Forecast Briefing dispatch completion!
        foreach (var req in input.IncomingEvents.Where(static e => e.EventType == "INTERNAL_WEATHER_FORECAST_REQUESTED"))
        {
            var (wfo, _, agencyTag) = NwsWeatherBulletinFormatter.ResolveWfo(prev.MapId);
            string forecastText = NwsWeatherBulletinFormatter.Format72HourBureauForecast(
                mapId: prev.MapId,
                currentTick: input.Tick,
                currentDay: nextDay,
                currentMinuteOfDay: nextMinuteOfDay,
                baselineWindMps: nextWind,
                baselineTempC: nextTempC,
                baselineHumidityPct: nextHumidityPct,
                baselineCloudPct: nextCloudCoverPct,
                queue: weatherQueue);

            var fcstMeta = new Dictionary<string, string>
            {
                ["sensorSource"] = $"{agencyTag} / AWIPS 72-Hour Forecast Briefing",
                ["nwsWfo"] = wfo,
                ["forecastHorizonHours"] = "72"
            };
            if (req.Metadata is not null && req.Metadata.TryGetValue("workOrderId", out var woId))
            {
                fcstMeta["workOrderId"] = woId;
            }

            emitted.Add(new EventEnvelope(
                EventId: $"wx-nws-fcst72-t{input.Tick}-{req.EventId}",
                Tick: input.Tick,
                SourceEngine: EngineId.WEATHER_SITE,
                TargetEntityId: "MET-001",
                EventType: "NWS_72HR_FORECAST_BRIEFING",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "WX-105",
                Summary: forecastText,
                Metadata: fcstMeta));
        }

        // Directional wake geometry (canonical world-space basis shared with 2D SCADA renderer).
        var (downX, downY, perpX, perpY) = WakeConeGeometry.ComputeWorldWakeBasis(nextDir);

        var turbines = input.ReadOnlyWorld.TurbineFleet.Turbines;
        var samples = new Dictionary<string, TurbineWindSample>(turbines.Count);

        foreach (var target in turbines)
        {
            double deficitSqSum = 0.0;

            foreach (var upstream in turbines)
            {
                double effectiveDeficit = WakeConeGeometry.EvaluateWakeDeficit(
                    upstream,
                    target,
                    downX,
                    downY,
                    perpX,
                    perpY);

                if (effectiveDeficit > 0.0)
                {
                    deficitSqSum += effectiveDeficit * effectiveDeficit;
                }
            }

            double totalDeficit = Math.Clamp(Math.Sqrt(deficitSqSum), 0.0, 0.62);
            double localWind = nextWind * (1.0 - totalDeficit);
            samples[target.TurbineId] = new TurbineWindSample(
                EffectiveWindSpeedMps: Math.Round(localWind, 3),
                WakeDeficitRatio: Math.Round(totalDeficit, 3),
                LocalTurbulenceRatio: Math.Round(0.08 + (totalDeficit * 0.55) + (nextWind >= CautionWindThresholdMps ? 0.06 : 0.0), 3),
                BladeIceAccumulationPct: nextTempC < 0.0 ? 5.0 : 0.0);
        }

        // 3. Emit tiered live weather arrival alerts:
        //    Blue INFO = Light rain; Yellow WARNING = Moderate rain / High wind; Red CRITICAL = Severe rain / Flood / Gale.
        if (prev.PrecipitationMmph < LightRainThresholdMmph && nextPrecip >= LightRainThresholdMmph && nextPrecip < CautionRainThresholdMmph)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"wx-lightrain-start-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WEATHER_SITE,
                TargetEntityId: "MET-001",
                EventType: "LIGHT_RAIN_DETECTED",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "WX-102",
                Summary: $"MET-001: Light rain detected ({nextPrecip:F1} mm/h).",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = "Met Mast #1: Tipping-Bucket Rain Gauge",
                    ["precipitationMmph"] = $"{nextPrecip:F1} mm/h"
                }));
        }

        if (prev.PrecipitationMmph < CautionRainThresholdMmph && nextPrecip >= CautionRainThresholdMmph && nextPrecip < SevereRainThresholdMmph)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"wx-rain-start-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WEATHER_SITE,
                TargetEntityId: "MET-001",
                EventType: "RAIN_EVENT_STARTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "WX-201",
                Summary: $"MET-001: Moderate rainfall active ({nextPrecip:F1} mm/h). Wet site road surfaces.",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = "Met Mast #1: Tipping-Bucket Rain Gauge",
                    ["precipitationMmph"] = $"{nextPrecip:F1} mm/h"
                }));
        }

        if (prev.PrecipitationMmph < SevereRainThresholdMmph && nextPrecip >= SevereRainThresholdMmph && nextPrecip < ExtremeFloodThresholdMmph)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"wx-rain-severe-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WEATHER_SITE,
                TargetEntityId: "MET-001",
                EventType: "SEVERE_RAINFALL_ALERT",
                Severity: AlarmSeverity.CRITICAL,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "WX-402",
                Summary: $"MET-001: Severe rainfall active ({nextPrecip:F1} mm/h). Surface runoff and reduced access speeds (transit x{roadMultiplier:F2}).",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = "Met Mast #1: Tipping-Bucket Rain Gauge",
                    ["precipitationMmph"] = $"{nextPrecip:F1} mm/h",
                    ["roadTransitMultiplier"] = $"{roadMultiplier:F2}x"
                }));
        }

        if (prev.PrecipitationMmph < ExtremeFloodThresholdMmph && nextPrecip >= ExtremeFloodThresholdMmph)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"wx-flood-extreme-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WEATHER_SITE,
                TargetEntityId: "CLV-001",
                EventType: "EXTREME_FLOODING_ALERT",
                Severity: AlarmSeverity.CRITICAL,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "WX-403",
                Summary: $"MET-001: Extreme rainfall and site flooding ({nextPrecip:F1} mm/h). South culvert overflow/washout (transit x{roadMultiplier:F2}).",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = "South Culvert Flood Gauge & Field Crew Report",
                    ["precipitationMmph"] = $"{nextPrecip:F1} mm/h",
                    ["roadTransitMultiplier"] = $"{roadMultiplier:F2}x"
                }));
        }

        if (prev.FreeStreamWindSpeedMps < CautionWindThresholdMps && nextWind >= CautionWindThresholdMps && nextWind < SevereWindThresholdMps)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"wx-wind-high-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WEATHER_SITE,
                TargetEntityId: "MET-001",
                EventType: "HIGH_WIND_EVENT_STARTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "WX-202",
                Summary: $"MET-001: High-wind advisory ({nextWind:F1} m/s, gusts {nextGust:F1} m/s). Crane mobilization wind threshold exceeded.",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = "Met Mast #1: Hub-Height Anemometer (90m)",
                    ["windSpeedMps"] = $"{nextWind:F1} m/s",
                    ["gustSpeedMps"] = $"{nextGust:F1} m/s"
                }));
        }

        if (prev.FreeStreamWindSpeedMps < SevereWindThresholdMps && nextWind >= SevereWindThresholdMps)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"wx-wind-severe-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WEATHER_SITE,
                TargetEntityId: "MET-002",
                EventType: "SEVERE_HIGH_WIND_ALERT",
                Severity: AlarmSeverity.CRITICAL,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "WX-401",
                Summary: $"MET-001: Severe wind gale ({nextWind:F1} m/s, gusts {nextGust:F1} m/s). Approaching turbine cut-out threshold.",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = "Site LiDAR Profiler / Met Mast #1",
                    ["windSpeedMps"] = $"{nextWind:F1} m/s",
                    ["gustSpeedMps"] = $"{nextGust:F1} m/s"
                }));
        }

        var sensorReadings = BuildWeatherSensorReadings(
            input.Tick,
            nextMinuteOfDay,
            nextWind,
            nextGust,
            nextDir,
            prev.PrevailingWindCorridorDeg,
            nextAirDensity,
            nextTempC,
            nextHumidityPct,
            nextCloudCoverPct,
            nextPrecip,
            roadMultiplier,
            craneAllowed,
            turbines,
            samples);

        // Advance persistent health, wear, soft glitches, reboots, and replacements for site weather sensors.
        var wxSensorHealth = SensorCatalog.EnsureAllWeatherSensors(prev.SensorHealth, nextDay);

        var rebootSensorIds = input.Commands
            .Where(static c => c.CommandType == CommandType.REBOOT_SENSOR)
            .Select(static c => c.Payload.TryGetValue("sensorId", out var sid) && !string.IsNullOrWhiteSpace(sid) ? sid : c.TargetEntityId)
            .Where(static s => !string.IsNullOrWhiteSpace(s))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var completedSensorWork = SensorCatalog.ExtractSensorWorkCompletions(input.IncomingEvents);

        var debugSensorActions = input.Commands
            .Where(static c => c.CommandType == CommandType.DEBUG_SET_SENSOR_STATE
                && c.Payload.ContainsKey("sensorId")
                && c.Payload.ContainsKey("action"))
            .ToDictionary(
                static c => c.Payload["sensorId"],
                static c => c.Payload["action"],
                StringComparer.OrdinalIgnoreCase);

        var wxSensorRng = input.Rng.DeriveSubstream("wx-sensors");
        for (int s = 0; s < wxSensorHealth.Count; s++)
        {
            var rec = wxSensorHealth[s];
            if (debugSensorActions.TryGetValue(rec.SensorId, out string? dbgAction))
            {
                wxSensorHealth[s] = SensorCatalog.ApplyDebugSensorAction(
                    rec, dbgAction, EngineId.WEATHER_SITE, input.Tick, nextDay, emitted);
                continue;
            }

            double stress = 1.0;
            if (rec.HighMechanicalStrain)
            {
                stress *= 0.85 + Math.Clamp(nextWind / 14.0, 0.2, 2.0);
                if (nextTempC <= 0.5 && nextPrecip > 0.2) stress *= 1.35;
            }
            else if (nextPrecip >= CautionRainThresholdMmph)
            {
                stress *= 1.15;
            }
            if (plantUpgrades.HasPlantUpgrade("SITE_WEATHER_SUITE"))
            {
                stress *= 0.60;
            }

            bool hasWork = completedSensorWork.TryGetValue(rec.SensorId, out var workInfo);
            wxSensorHealth[s] = SensorCatalog.AdvanceSensor(
                rec,
                EngineId.WEATHER_SITE,
                input.Tick,
                nextDay,
                stepMinutes,
                stress,
                rebootRequested: rebootSensorIds.Contains(rec.SensorId),
                servicedCompleted: hasWork,
                glitchRoll01: wxSensorRng.NextUnitDouble(),
                emitted,
                completedAction: hasWork ? workInfo.Action : SensorServiceAction.SERVICED,
                completedTeamType: hasWork ? workInfo.TeamType : SensorServiceType.PLANT_CREW);
        }

        // Reflect hardware faults, soft glitches, and reboots into live WeatherSensors telemetry cards.
        var healthById = wxSensorHealth.ToDictionary(static h => h.SensorId, StringComparer.OrdinalIgnoreCase);

        static bool IsSensorLive(IReadOnlyDictionary<string, SensorHealthRecord> map, string sensorId) =>
            !map.TryGetValue(sensorId, out var sr)
            || (!sr.HardwareFaultActive && !sr.SoftGlitchActive && sr.RebootTicksRemaining == 0);

        bool tempSensorLive = IsSensorLive(healthById, "MET-001-TEMP");
        if (tempSensorLive)
        {
            if (prev.AmbientTempC < WeatherAndSecuritySensorDescriptors.AmbientTempHotWarnC
                && nextTempC >= WeatherAndSecuritySensorDescriptors.AmbientTempHotWarnC
                && nextTempC < WeatherAndSecuritySensorDescriptors.AmbientTempHotCritC)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"wx-heat-warn-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WEATHER_SITE,
                    TargetEntityId: "MET-001",
                    EventType: "AMBIENT_HEAT_WARNING",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "WX-204",
                    Summary: $"MET-001: Site ambient heat wave ({nextTempC:F1} Â°C). Fleet thermal derating possible.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = "MET-001-RTU",
                        ["sensorSource"] = "MET-001-TEMP"
                    }));
            }
            if (prev.AmbientTempC < WeatherAndSecuritySensorDescriptors.AmbientTempHotCritC
                && nextTempC >= WeatherAndSecuritySensorDescriptors.AmbientTempHotCritC)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"wx-heat-crit-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WEATHER_SITE,
                    TargetEntityId: "MET-001",
                    EventType: "EXTREME_HEAT_ALERT",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "WX-404",
                    Summary: $"MET-001: Extreme ambient heat wave ({nextTempC:F1} Â°C). Severe thermal derating active.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = "MET-001-RTU",
                        ["sensorSource"] = "MET-001-TEMP"
                    }));
            }
            if (prev.AmbientTempC > WeatherAndSecuritySensorDescriptors.AmbientTempColdWarnC
                && nextTempC <= WeatherAndSecuritySensorDescriptors.AmbientTempColdWarnC)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"wx-cold-warn-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WEATHER_SITE,
                    TargetEntityId: "MET-001",
                    EventType: "EXTREME_COLD_ADVISORY",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "WX-205",
                    Summary: $"MET-001: Site extreme cold advisory ({nextTempC:F1} Â°C). Cold-weather icing and lube stress elevated.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = "MET-001-RTU",
                        ["sensorSource"] = "MET-001-TEMP"
                    }));
            }
        }

        // Unified threshold-crossing emission for smoke (WX-209) and dust (WX-208), deduplicated across
        // Chaos Event handlers, NWS queue entries, and SET_WEATHER presets (BL-170).
        double prevSmokePct = prev.SmokePlumeDensityRatio * 100.0;
        double nextSmokePct = nextSmokePlume * 100.0;
        if (IsSensorLive(healthById, "MET-001-SMOKE")
            && prevSmokePct < WeatherAndSecuritySensorDescriptors.SmokePlumeWarnPct
            && nextSmokePct >= WeatherAndSecuritySensorDescriptors.SmokePlumeWarnPct
            && !emitted.Any(static e => string.Equals(e.AlarmCode, "WX-209", StringComparison.OrdinalIgnoreCase)))
        {
            emitted.Add(new EventEnvelope(
                EventId: $"wx-smoke-plume-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WEATHER_SITE,
                TargetEntityId: "MET-001",
                EventType: "REGIONAL_WILDFIRE_SMOKE_PLUME",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "WX-209",
                Summary: $"MET-001: Regional wildfire smoke plume detected ({nextSmokePct:F0}% density).",
                Metadata: new Dictionary<string, string>
                {
                    ["controllerModuleId"] = "MET-001-RTU",
                    ["sensorSource"] = "MET-001-SMOKE"
                }));
        }

        double prevDustPct = prev.DustStormIntensityRatio * 100.0;
        double nextDustPct = nextDustStorm * 100.0;
        if (IsSensorLive(healthById, "MET-001-DUST")
            && prevDustPct < WeatherAndSecuritySensorDescriptors.DustStormWarnPct
            && nextDustPct >= WeatherAndSecuritySensorDescriptors.DustStormWarnPct
            && !emitted.Any(static e => string.Equals(e.AlarmCode, "WX-208", StringComparison.OrdinalIgnoreCase)))
        {
            emitted.Add(new EventEnvelope(
                EventId: $"wx-haboob-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WEATHER_SITE,
                TargetEntityId: "MET-001",
                EventType: "HABOOB_DUST_STORM_WARNING",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "WX-208",
                Summary: $"MET-001: Airborne dust storm particulate warning active ({nextDustPct:F0}% density).",
                Metadata: new Dictionary<string, string>
                {
                    ["controllerModuleId"] = "MET-001-RTU",
                    ["sensorSource"] = "MET-001-DUST"
                }));
        }
        var projectedReadings = new List<WeatherSensorReading>(sensorReadings.Count);
        foreach (var sr in sensorReadings)
        {
            string lookupId = string.Equals(sr.SensorId, "MET-001-ANEM-90", StringComparison.OrdinalIgnoreCase)
                ? "MET-001-ANEM-90"
                : sr.SensorId;
            if (healthById.TryGetValue(lookupId, out var h))
            {
                if (h.RebootTicksRemaining > 0)
                {
                    projectedReadings.Add(sr with
                    {
                        Status = WeatherSensorStatus.FAULT_COMMS,
                        PrimaryReading = "REBOOTING...",
                        SecondaryReading = $"Power-cycling RTU ({h.RebootTicksRemaining} min remaining) â€¢ Health {h.HealthPct:F0}%"
                    });
                    continue;
                }
                if (h.HardwareFaultActive)
                {
                    projectedReadings.Add(sr with
                    {
                        Status = WeatherSensorStatus.FAULT_COMMS,
                        PrimaryReading = "HW FAULT",
                        SecondaryReading = "Hardware fault: no signal"
                    });
                    continue;
                }
                if (h.SoftGlitchActive)
                {
                    projectedReadings.Add(sr with
                    {
                        Status = WeatherSensorStatus.FAULT_COMMS,
                        PrimaryReading = "COMMS TIMEOUT",
                        SecondaryReading = "Telemetry polling timeout: no response from RTU"
                    });
                    continue;
                }
            }
            projectedReadings.Add(sr);
        }

        // Apply ChaosEngine INTERNAL_WRENCH_EFFECT (WEATHER_PULSES) & INTERNAL_EVENT_EFFECT (tsunami / frost road ban / Santa Ana winds).
        foreach (var ev in input.IncomingEvents.Where(e =>
            e.Tick == input.Tick - 1
            && e.Metadata is not null
            && e.EventType is "INTERNAL_WRENCH_EFFECT" or "INTERNAL_EVENT_EFFECT"))
        {
            if (ev.EventType == "INTERNAL_WRENCH_EFFECT"
                && ev.Metadata!.TryGetValue("category", out var wCat)
                && string.Equals(wCat, "WEATHER_PULSES", StringComparison.OrdinalIgnoreCase))
            {
                ev.Metadata.TryGetValue("wrenchId", out var wid);
                if (string.Equals(wid, "marine-fog-swell-spike", StringComparison.OrdinalIgnoreCase))
                {
                    craneAllowed = false;
                    roadMultiplier = Math.Max(roadMultiplier, 1.8);
                    emitted.Add(new EventEnvelope(
                        EventId: $"wx-swell-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WEATHER_SITE,
                        TargetEntityId: "MET-001",
                        EventType: "OFFSHORE_SWELL_ADVISORY",
                        Severity: AlarmSeverity.WARNING,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "MAR-201",
                        Summary: "MET-001: Atlantic groundswell spike (> 1.8 m) and marine fog. CTV landings and Jack-Up Vessel lifts held.",
                        Metadata: new Dictionary<string, string> { ["sensorSource"] = "Metocean Buoy RTU (MET-001-RTU-01)" }));
                }
                else
                {
                    nextGust = Math.Max(nextGust, nextWind + 5.5);
                    if (wid is not null && wid.Contains("thunderstorm", StringComparison.OrdinalIgnoreCase))
                    {
                        nextPrecip = Math.Max(nextPrecip, 9.5);
                    }
                    string alarmText = ev.Metadata.TryGetValue("alarmText", out var at) && !string.IsNullOrWhiteSpace(at)
                        ? at
                        : "Transient convective wind gust / weather pulse detected at Met Mast.";
                    emitted.Add(new EventEnvelope(
                        EventId: $"wx-pulse-{wid}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WEATHER_SITE,
                        TargetEntityId: "MET-001",
                        EventType: "WEATHER_PULSE_DETECTED",
                        Severity: AlarmSeverity.ADVISORY,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "MET-201",
                        Summary: $"MET-001: {alarmText}",
                        Metadata: new Dictionary<string, string> { ["sensorSource"] = "Met Mast RTU (MET-001-RTU-01)" }));
                }
            }
            else if (ev.EventType == "INTERNAL_EVENT_EFFECT" && ev.Metadata!.TryGetValue("eventId", out var eid))
            {
                if (string.Equals(eid, "freezing-rain-ice-storm", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(eid, "lake-effect-blizzard-lockdown", StringComparison.OrdinalIgnoreCase))
                {
                    nextTempC = Math.Min(nextTempC, -3.8);
                    nextPrecip = Math.Max(nextPrecip, 4.8);
                    craneAllowed = false;
                    roadMultiplier = Math.Max(roadMultiplier, 1.85);
                    emitted.Add(new EventEnvelope(
                        EventId: $"wx-ice-ev-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WEATHER_SITE,
                        TargetEntityId: "MET-001",
                        EventType: "FREEZING_PRECIP_ICING_ALERT",
                        Severity: AlarmSeverity.WARNING,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "ICE-202",
                        Summary: $"MET-001: Freezing precipitation and blade icing front active ({nextTempC:F1} Â°C, {nextPrecip:F1} mm/h).",
                        Metadata: new Dictionary<string, string>
                        {
                            ["controllerModuleId"] = "MET-001-RTU",
                            ["sensorSource"] = "Met Mast #1 Ice Detector & Atmo Station (MET-001-RTU)"
                        }));
                }
                else if (string.Equals(eid, "coastal-tsunami-advisory", StringComparison.OrdinalIgnoreCase))
                {
                    craneAllowed = false;
                    roadMultiplier = Math.Max(roadMultiplier, 2.2);
                    emitted.Add(new EventEnvelope(
                        EventId: $"wx-tsunami-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WEATHER_SITE,
                        TargetEntityId: "MET-001",
                        EventType: "COASTAL_TSUNAMI_ADVISORY",
                        Severity: AlarmSeverity.CRITICAL,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "MAR-405",
                        Summary: "MET-001: NOAA coastal tsunami surge warning. Offshore marine transfers and Jack-Up Vessel lifts suspended.",
                        Metadata: new Dictionary<string, string> { ["sensorSource"] = "NOAA / Metocean Buoy RTU (MET-001-RTU-01)" }));
                }
                else if (string.Equals(eid, "spring-frost-road-weight-ban", StringComparison.OrdinalIgnoreCase))
                {
                    craneAllowed = false;
                    roadMultiplier = Math.Max(roadMultiplier, 1.6);
                    emitted.Add(new EventEnvelope(
                        EventId: $"wx-frostban-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WEATHER_SITE,
                        TargetEntityId: "ROD-001",
                        EventType: "SPRING_FROST_ROAD_BAN",
                        Severity: AlarmSeverity.WARNING,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "ROAD-205",
                        Summary: "ROD-001: County DOT spring frost-law weight restriction active. Overweight heavy crane and blade deliveries deferred.",
                        Metadata: new Dictionary<string, string> { ["sensorSource"] = "County DOT / Site Access Logistics" }));
                }
                else if (string.Equals(eid, "brush-wildfire-front", StringComparison.OrdinalIgnoreCase))
                {
                    nextWildfireFront = true;
                    nextSmokePlume = Math.Max(nextSmokePlume, 0.90);
                    emitted.Add(new EventEnvelope(
                        EventId: $"wx-wildfire-front-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WEATHER_SITE,
                        TargetEntityId: "MET-001",
                        EventType: "SITE_WILDFIRE_FRONT_ACTIVE",
                        Severity: AlarmSeverity.EMERGENCY,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "FIRE-405",
                        Summary: "Active brush wildfire front approaching plant perimeter. Dispatch Emergency Services (Fire / 911).",
                        Metadata: new Dictionary<string, string>
                        {
                            ["controllerModuleId"] = "MET-001-RTU",
                            ["sensorSource"] = "Emergency Fire Notice"
                        }));
                }
                else if (string.Equals(eid, "migratory-raptor-peak-window", StringComparison.OrdinalIgnoreCase))
                {
                    nextAvianActivity = Math.Max(nextAvianActivity, 0.82);
                    if (nextTempC >= 8.0 && nextWind < 7.0)
                    {
                        nextBatActivity = Math.Max(nextBatActivity, 0.78);
                    }
                }
                else if (string.Equals(eid, "wildfire-regional-smoke-plume", StringComparison.OrdinalIgnoreCase))
                {
                    nextSmokePlume = Math.Max(nextSmokePlume, 0.85);
                }
                else if (string.Equals(eid, "haboob-dust-storm", StringComparison.OrdinalIgnoreCase))
                {
                    nextDustStorm = Math.Max(nextDustStorm, 0.90);
                    nextWind = Math.Max(nextWind, 18.5);
                    nextGust = Math.Max(nextGust, 23.0);
                    craneAllowed = false;
                    roadMultiplier = Math.Max(roadMultiplier, 1.85);
                }
                else if (string.Equals(eid, "dry-santa-ana-wind-event", StringComparison.OrdinalIgnoreCase))
                {
                    nextWind = Math.Max(nextWind, 17.5);
                    nextGust = Math.Max(nextGust, 22.5);
                    craneAllowed = false;
                    emitted.Add(new EventEnvelope(
                        EventId: $"wx-santaana-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WEATHER_SITE,
                        TargetEntityId: "MET-001",
                        EventType: "DRY_SANTA_ANA_WINDS",
                        Severity: AlarmSeverity.WARNING,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "MET-302",
                        Summary: "MET-001: Extreme dry Santa Ana wind event active. Elevated high-wind and wildfire risk.",
                        Metadata: new Dictionary<string, string> { ["sensorSource"] = "Met Mast RTU (MET-001-RTU-01)" }));
                }
                else if (string.Equals(eid, "seismic-tremor-inspection-lockout", StringComparison.OrdinalIgnoreCase))
                {
                    craneAllowed = false;
                    roadMultiplier = Math.Max(roadMultiplier, 1.5);
                    emitted.Add(new EventEnvelope(
                        EventId: $"wx-seis-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WEATHER_SITE,
                        TargetEntityId: "MET-001",
                        EventType: "SEISMIC_TREMOR_LOCKOUT",
                        Severity: AlarmSeverity.CRITICAL,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "SEIS-401",
                        Summary: "MET-001: Regional seismic tremor detected. Mandatory post-seismic structural inspection hold active.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["controllerModuleId"] = "MET-001-RTU",
                            ["sensorSource"] = "USGS Seismic Telemetry & Site Structural Monitor"
                        }));
                }
                else if (string.Equals(eid, "faa-compliance-audit-sweep", StringComparison.OrdinalIgnoreCase))
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"wx-comp-audit-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WEATHER_SITE,
                        TargetEntityId: "ADM-001",
                        EventType: "COMPLIANCE_AUDIT_ACTIVE",
                        Severity: AlarmSeverity.WARNING,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "COMP-201",
                        Summary: "ADM-001: Surprise FAA / State regulatory compliance audit active (24h review window).",
                        Metadata: new Dictionary<string, string> { ["sensorSource"] = "Regulatory Compliance Desk" }));
                }
            }
        }

        var nextControllerStates = OtControllerPolicy.EnsureStates(prev.ControllerStates, ControllerModuleCatalog.WeatherModules).ToList();
        var relockedPacsHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        int FindWxCtrlIndex(string? id)
        {
            if (string.IsNullOrWhiteSpace(id)) return -1;
            for (int i = 0; i < nextControllerStates.Count; i++)
            {
                if (string.Equals(nextControllerStates[i].ControllerModuleId, id, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return -1;
        }

        // Advance active reboot countdowns on Weather/Security Tier-3 controllers (BL-153).
        for (int ci = 0; ci < nextControllerStates.Count; ci++)
        {
            var st = nextControllerStates[ci];
            if (st.RebootTicksRemaining > 0)
            {
                int rem = st.RebootTicksRemaining - 1;
                if (rem <= 0)
                {
                    bool hwPersists = st.HardwareFaultActive;
                    st = st with
                    {
                        RebootTicksRemaining = 0,
                        SoftFaultActive = false,
                        BufferStalled = false,
                        BufferedFrameCount = 0,
                        PollSuccessPct = hwPersists ? st.PollSuccessPct : 100.0
                    };
                    st = st.WithAppendedEvent(new OtControllerEventRecord(
                        input.Tick,
                        hwPersists ? "REBOOT-HW-PERSIST" : "REBOOT-OK",
                        "REBOOT",
                        hwPersists
                            ? $"{st.ControllerModuleId}: Reboot completed, but hardware fault persists. Field service required."
                            : $"{st.ControllerModuleId}: Controller reboot completed. Communications restored."));
                    emitted.Add(new EventEnvelope(
                        EventId: $"wx-ctrl-rbdone-{st.ControllerModuleId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WEATHER_SITE,
                        TargetEntityId: st.ControllerModuleId,
                        EventType: hwPersists ? "OT_CONTROLLER_HW_FAULT_PERSISTS" : "OT_CONTROLLER_REBOOT_COMPLETED",
                        Severity: hwPersists ? AlarmSeverity.WARNING : AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: hwPersists ? "SYS-211" : "SYS-110",
                        Summary: hwPersists
                            ? $"{st.ControllerModuleId}: Remote reboot completed, but hardware fault persists. Dispatch field controller service."
                            : $"{st.ControllerModuleId}: Remote reboot completed. Controller online.",
                        Metadata: new Dictionary<string, string> { ["sensorSource"] = $"OT Controller Supervisor ({st.ControllerModuleId})" }));
                    var doneCmd = new CommandEnvelope(
                        $"rbdone-{st.ControllerModuleId}-t{input.Tick}",
                        input.Tick,
                        CommandIssuer.PLAYER_OPERATOR,
                        EngineId.WEATHER_SITE,
                        st.ControllerModuleId,
                        CommandType.REBOOT_OT_CONTROLLER,
                        new Dictionary<string, string> { ["controllerModuleId"] = st.ControllerModuleId });
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                        input.Tick,
                        EngineId.WEATHER_SITE,
                        doneCmd,
                        hwPersists ? ActuatorProgressState.REJECTED : ActuatorProgressState.COMPLETED,
                        hwPersists
                            ? $"{st.ControllerModuleId}: Hardware fault persists."
                            : $"{st.ControllerModuleId}: Reboot complete."));
                }
                else
                {
                    st = st with { RebootTicksRemaining = rem };
                }
                nextControllerStates[ci] = st;
            }
        }

        // Apply Tier-3 controller Chaos wrenches & from-scratch brownout fallback owned by WEATHER_SITE (BL-153 Wave 3).
        foreach (var ev in input.IncomingEvents.Where(e =>
            e.Tick == input.Tick - 1
            && e.Metadata is not null
            && e.EventType is "INTERNAL_WRENCH_EFFECT" or "INTERNAL_EVENT_EFFECT"))
        {
            if (ev.EventType == "INTERNAL_WRENCH_EFFECT"
                && ev.Metadata!.TryGetValue("wrenchId", out var wxWid)
                && string.Equals(wxWid, "met-rtu-telemetry-buffer-stall", StringComparison.OrdinalIgnoreCase))
            {
                int metIdx = FindWxCtrlIndex("MET-001-RTU");
                if (metIdx >= 0)
                {
                    var mSt = nextControllerStates[metIdx];
                    nextControllerStates[metIdx] = (mSt with { BufferStalled = true, BufferedFrameCount = 16, PollSuccessPct = 38.0 })
                        .WithAppendedEvent(new OtControllerEventRecord(input.Tick, "POLL-STALL", "RTU_POLL", "Met Mast RTU telemetry buffer stalled; frames queued."));
                }
                emitted.Add(new EventEnvelope(
                    EventId: $"wx-met-stall-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WEATHER_SITE,
                    TargetEntityId: "MET-001",
                    EventType: "OT_CONTROLLER_BUFFER_STALL",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "SYS-214",
                    Summary: "MET-001-RTU: Met Mast RTU telemetry buffer stalled. Force poll or reboot controller to clear.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = "MET-001-RTU",
                        ["sensorSource"] = "OT Controller Supervisor (MET-001-RTU)"
                    }));
            }
            else if (ev.EventType == "INTERNAL_EVENT_EFFECT"
                && ev.Metadata!.TryGetValue("eventId", out var wxEid)
                && string.Equals(wxEid, "ot-controller-dc-bus-brownout", StringComparison.OrdinalIgnoreCase)
                && input.ReadOnlyWorld.PlantBessGrid.SubstationTier < 1)
            {
                int metIdx = FindWxCtrlIndex("MET-001-RTU");
                if (metIdx >= 0)
                {
                    var mSt = nextControllerStates[metIdx];
                    nextControllerStates[metIdx] = (mSt with { BufferStalled = true, BufferedFrameCount = 20, PollSuccessPct = 32.0 })
                        .WithAppendedEvent(new OtControllerEventRecord(input.Tick, "DC-SAG", "FAULT", "24V DC control cabinet brownout stalled Met Mast RTU buffer."));
                }
                emitted.Add(new EventEnvelope(
                    EventId: $"wx-dc-brownout-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WEATHER_SITE,
                    TargetEntityId: "MET-001",
                    EventType: "OT_CONTROLLER_DC_BUS_BROWNOUT",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "SYS-310",
                    Summary: "MET-001-RTU: OT control cabinet 24V DC brownout stalled Met Mast RTU telemetry buffer.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = "MET-001-RTU",
                        ["sensorSource"] = "OT Controller Supervisor (MET-001-RTU)"
                    }));
            }
        }

        // Handle Tier-3 controller commands owned by WEATHER_SITE (BL-153).
        foreach (var cmd in input.Commands)
        {
            if (!OtControllerPolicy.IsControllerCommand(cmd.CommandType)) continue;
            string? ctrlId = OtControllerPolicy.ResolveCommandControllerModuleId(cmd);
            int ci = FindWxCtrlIndex(ctrlId);
            if (ci < 0) continue;
            var def = ControllerModuleCatalog.WeatherModules[ci];
            var st = nextControllerStates[ci];

            switch (cmd.CommandType)
            {
                case CommandType.REBOOT_OT_CONTROLLER:
                    if (st.RebootTicksRemaining > 0)
                    {
                        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.WEATHER_SITE, cmd, ActuatorProgressState.REJECTED, $"{st.ControllerModuleId}: Reboot already in progress."));
                        break;
                    }
                    st = st with { RebootTicksRemaining = OtControllerPolicy.DefaultRebootDurationTicks };
                    st = st.WithAppendedEvent(new OtControllerEventRecord(input.Tick, "REBOOT-START", "REBOOT", $"Remote watchdog reset initiated ({OtControllerPolicy.DefaultRebootDurationTicks} min)."));
                    nextControllerStates[ci] = st;
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.WEATHER_SITE, cmd, ActuatorProgressState.EXECUTING, $"{st.ControllerModuleId}: Rebooting controller.", estimatedTicksRemaining: OtControllerPolicy.DefaultRebootDurationTicks));
                    break;

                case CommandType.FORCE_POLL_RTU:
                    if (def.Kind != ControllerModuleKind.RTU)
                    {
                        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.WEATHER_SITE, cmd, ActuatorProgressState.REJECTED, $"{st.ControllerModuleId}: Force poll applies only to RTU controllers."));
                        break;
                    }
                    if (st.HardwareFaultActive || st.RebootTicksRemaining > 0)
                    {
                        EmitWxControllerOfflineRejection(emitted, input.Tick, def.HostEntityId, cmd, st.ControllerModuleId, $"{st.ControllerModuleId}: RTU offline or rebooting.");
                        break;
                    }
                    st = st with { BufferStalled = false, BufferedFrameCount = 0, PollSuccessPct = 100.0 };
                    st = st.WithAppendedEvent(new OtControllerEventRecord(input.Tick, "POLL-OK", "RTU_POLL", "Force poll executed and telemetry buffer flushed."));
                    nextControllerStates[ci] = st;
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.WEATHER_SITE, cmd, ActuatorProgressState.COMPLETED, $"{st.ControllerModuleId}: Poll complete; buffer flushed."));
                    break;

                case CommandType.SET_PIDS_ZONE_BYPASS:
                    if (def.Kind != ControllerModuleKind.PIDS_PACS_PANEL || !def.ControllerModuleId.Contains("PIDS", StringComparison.OrdinalIgnoreCase))
                    {
                        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.WEATHER_SITE, cmd, ActuatorProgressState.REJECTED, $"{st.ControllerModuleId}: Not a PIDS perimeter panel."));
                        break;
                    }
                    if (st.HardwareFaultActive || st.RebootTicksRemaining > 0)
                    {
                        EmitWxControllerOfflineRejection(emitted, input.Tick, def.HostEntityId, cmd, st.ControllerModuleId, $"{st.ControllerModuleId}: PIDS panel offline or rebooting.");
                        break;
                    }
                    bool bypassed = cmd.Payload.TryGetValue("bypassed", out var rawBp)
                        ? string.Equals(rawBp, "true", StringComparison.OrdinalIgnoreCase)
                        : !st.PidsZoneBypassed;
                    st = st with { PidsZoneBypassed = bypassed };
                    st = st.WithAppendedEvent(new OtControllerEventRecord(input.Tick, bypassed ? "PIDS-BYPASS" : "PIDS-ARM", "SECURITY_OVERRIDE", bypassed ? "Perimeter zone manually bypassed (shunted)." : "Perimeter zone re-armed."));
                    nextControllerStates[ci] = st;
                    emitted.Add(new EventEnvelope(
                        EventId: $"pids-bp-{st.ControllerModuleId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WEATHER_SITE,
                        TargetEntityId: def.HostEntityId,
                        EventType: bypassed ? "PIDS_ZONE_BYPASSED" : "PIDS_ZONE_REARMED",
                        Severity: bypassed ? AlarmSeverity.ADVISORY : AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: bypassed ? "SEC-215" : "SEC-115",
                        Summary: bypassed
                            ? $"{st.ControllerModuleId}: Perimeter PIDS zone {def.HostEntityId} BYPASSED. Nuisance alerts suppressed; intrusions will not trigger perimeter alarm."
                            : $"{st.ControllerModuleId}: Perimeter PIDS zone {def.HostEntityId} re-armed.",
                        Metadata: new Dictionary<string, string> { ["sensorSource"] = $"PIDS Security Panel ({st.ControllerModuleId})" }));
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.WEATHER_SITE, cmd, ActuatorProgressState.COMPLETED, bypassed ? $"{st.ControllerModuleId}: Zone bypassed." : $"{st.ControllerModuleId}: Zone re-armed."));
                    break;

                case CommandType.SET_PACS_ACCESS_CONTROL:
                    if (def.Kind != ControllerModuleKind.PIDS_PACS_PANEL || !def.ControllerModuleId.Contains("PACS", StringComparison.OrdinalIgnoreCase))
                    {
                        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.WEATHER_SITE, cmd, ActuatorProgressState.REJECTED, $"{st.ControllerModuleId}: Not a PACS access panel."));
                        break;
                    }
                    string pacsAction = cmd.Payload.TryGetValue("action", out var rawAct) ? rawAct.Trim().ToUpperInvariant() : "SET_LOCKDOWN";
                    if (pacsAction == "RELOCK")
                    {
                        if (st.HardwareFaultActive || st.RebootTicksRemaining > 0)
                        {
                            EmitWxControllerOfflineRejection(emitted, input.Tick, def.HostEntityId, cmd, st.ControllerModuleId, $"{st.ControllerModuleId}: Panel faulted or rebooting.");
                            break;
                        }
                        relockedPacsHosts.Add(def.HostEntityId);
                        st = st.WithAppendedEvent(new OtControllerEventRecord(input.Tick, "PACS-RELOCK", "SECURITY_OVERRIDE", $"Remote door/gate relock issued for {def.HostEntityId}."));
                        nextControllerStates[ci] = st;
                        emitted.Add(new EventEnvelope(
                            EventId: $"pacs-relock-{st.ControllerModuleId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.WEATHER_SITE,
                            TargetEntityId: def.HostEntityId,
                            EventType: "PACS_REMOTE_RELOCK",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "SEC-116",
                            Summary: $"{st.ControllerModuleId}: Remote door/gate relock completed for {def.HostEntityId}.",
                            Metadata: new Dictionary<string, string> { ["sensorSource"] = $"PACS Access Panel ({st.ControllerModuleId})" }));
                        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.WEATHER_SITE, cmd, ActuatorProgressState.COMPLETED, $"{st.ControllerModuleId}: Relock issued."));
                    }
                    else
                    {
                        if (st.HardwareFaultActive || st.RebootTicksRemaining > 0)
                        {
                            EmitWxControllerOfflineRejection(emitted, input.Tick, def.HostEntityId, cmd, st.ControllerModuleId, $"{st.ControllerModuleId}: Panel faulted or rebooting.");
                            break;
                        }
                        bool locked = cmd.Payload.TryGetValue("locked", out var rawLk)
                            ? string.Equals(rawLk, "true", StringComparison.OrdinalIgnoreCase)
                            : !st.PacsAccessLockdown;
                        st = st with { PacsAccessLockdown = locked };
                        st = st.WithAppendedEvent(new OtControllerEventRecord(input.Tick, locked ? "PACS-LOCKDOWN" : "PACS-NORMAL", "SECURITY_OVERRIDE", locked ? "Access lockdown enabled (contractor ingress slowed)." : "Access lockdown lifted."));
                        nextControllerStates[ci] = st;
                        emitted.Add(new EventEnvelope(
                            EventId: $"pacs-lock-{st.ControllerModuleId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.WEATHER_SITE,
                            TargetEntityId: def.HostEntityId,
                            EventType: locked ? "PACS_ACCESS_LOCKDOWN_ENABLED" : "PACS_ACCESS_LOCKDOWN_CLEARED",
                            Severity: locked ? AlarmSeverity.ADVISORY : AlarmSeverity.INFO,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: locked ? "SEC-216" : "SEC-117",
                            Summary: locked
                                ? $"{st.ControllerModuleId}: Access Lockdown ACTIVE at {def.HostEntityId}. Contractor ingress slowed."
                                : $"{st.ControllerModuleId}: Access Lockdown lifted at {def.HostEntityId}.",
                            Metadata: new Dictionary<string, string> { ["sensorSource"] = $"PACS Access Panel ({st.ControllerModuleId})" }));
                        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.WEATHER_SITE, cmd, ActuatorProgressState.COMPLETED, locked ? $"{st.ControllerModuleId}: Access lockdown enabled." : $"{st.ControllerModuleId}: Access lockdown lifted."));
                    }
                    break;

                case CommandType.SET_OT_IDS_ISOLATION:
                    if (def.Kind != ControllerModuleKind.OT_SECURITY_GATEWAY)
                    {
                        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.WEATHER_SITE, cmd, ActuatorProgressState.REJECTED, $"{st.ControllerModuleId}: Not an OT-IDS gateway."));
                        break;
                    }
                    if (st.HardwareFaultActive || st.RebootTicksRemaining > 0)
                    {
                        EmitWxControllerOfflineRejection(emitted, input.Tick, def.HostEntityId, cmd, st.ControllerModuleId, $"{st.ControllerModuleId}: OT-IDS gateway offline or rebooting.");
                        break;
                    }
                    bool isolated = cmd.Payload.TryGetValue("isolated", out var rawIso)
                        ? string.Equals(rawIso, "true", StringComparison.OrdinalIgnoreCase)
                        : !st.OtIdsSegmentIsolated;
                    st = st with { OtIdsSegmentIsolated = isolated };
                    st = st.WithAppendedEvent(new OtControllerEventRecord(input.Tick, isolated ? "IDS-ISOLATE" : "IDS-RESTORE", "CYBER_ISOLATION", isolated ? "Segment isolated. Downstream COMMS_LOSS active." : "Segment restored online."));
                    nextControllerStates[ci] = st;
                    emitted.Add(new EventEnvelope(
                        EventId: $"ids-iso-{st.ControllerModuleId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WEATHER_SITE,
                        TargetEntityId: def.HostEntityId,
                        EventType: isolated ? "OT_IDS_SEGMENT_ISOLATED" : "OT_IDS_SEGMENT_RESTORED",
                        Severity: isolated ? AlarmSeverity.WARNING : AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: isolated ? "CYB-215" : "CYB-115",
                        Summary: isolated
                            ? $"{st.ControllerModuleId}: Admin OT segment ISOLATED. Lateral probes blocked; child telemetry reporting COMMS_LOSS."
                            : $"{st.ControllerModuleId}: Admin OT segment restored online.",
                        Metadata: new Dictionary<string, string> { ["sensorSource"] = $"OT-IDS Gateway ({st.ControllerModuleId})" }));
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.WEATHER_SITE, cmd, ActuatorProgressState.COMPLETED, isolated ? $"{st.ControllerModuleId}: Segment isolated." : $"{st.ControllerModuleId}: Segment restored."));
                    break;

                case CommandType.DEBUG_SET_CONTROLLER_STATE:
                    if (cmd.Issuer != CommandIssuer.DEBUG_TOOLS)
                    {
                        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.WEATHER_SITE, cmd, ActuatorProgressState.REJECTED, $"{st.ControllerModuleId}: Debug command requires DEBUG_TOOLS issuer."));
                        break;
                    }
                    string dbgAction = cmd.Payload.TryGetValue("action", out var rawDbgAct) ? rawDbgAct.Trim().ToUpperInvariant() : string.Empty;
                    switch (dbgAction)
                    {
                        case "SOFT_FAULT":
                            nextControllerStates[ci] = (st with { SoftFaultActive = true })
                                .WithAppendedEvent(new OtControllerEventRecord(input.Tick, "DBG-SOFT", "FAULT", $"[DEBUG] Soft fault injected on {st.ControllerModuleId}."));
                            emitted.Add(new EventEnvelope(
                                EventId: $"wx-otc-soft-{st.ControllerModuleId}-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.WEATHER_SITE,
                                TargetEntityId: def.HostEntityId,
                                EventType: "OT_CONTROLLER_COMMS_LOSS",
                                Severity: AlarmSeverity.WARNING,
                                Visibility: EventVisibility.PLAYER_SCADA,
                                AlarmCode: "SYS-205",
                                Summary: $"{st.ControllerModuleId}: Controller communications fault active (child telemetry blind).",
                                Metadata: new Dictionary<string, string>
                                {
                                    ["controllerModuleId"] = st.ControllerModuleId,
                                    ["sensorSource"] = $"OT Controller Supervisor ({st.ControllerModuleId})"
                                }));
                            break;
                        case "HARDWARE_FAULT":
                            nextControllerStates[ci] = (st with { HardwareFaultActive = true })
                                .WithAppendedEvent(new OtControllerEventRecord(input.Tick, "DBG-HW", "FAULT", $"[DEBUG] Hardware fault injected on {st.ControllerModuleId}."));
                            emitted.Add(new EventEnvelope(
                                EventId: $"wx-otc-hw-{st.ControllerModuleId}-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.WEATHER_SITE,
                                TargetEntityId: def.HostEntityId,
                                EventType: "OT_CONTROLLER_HARDWARE_FAULT",
                                Severity: AlarmSeverity.WARNING,
                                Visibility: EventVisibility.PLAYER_SCADA,
                                AlarmCode: "SYS-410",
                                Summary: $"{st.ControllerModuleId}: Hardware card failure detected. Field service required.",
                                Metadata: new Dictionary<string, string>
                                {
                                    ["controllerModuleId"] = st.ControllerModuleId,
                                    ["sensorSource"] = $"OT Controller Supervisor ({st.ControllerModuleId})"
                                }));
                            break;
                        case "BUFFER_STALL":
                            nextControllerStates[ci] = (st with { BufferStalled = true, BufferedFrameCount = 16, PollSuccessPct = 38.0 })
                                .WithAppendedEvent(new OtControllerEventRecord(input.Tick, "DBG-STALL", "RTU_POLL", $"[DEBUG] Telemetry buffer stall injected on {st.ControllerModuleId}."));
                            emitted.Add(new EventEnvelope(
                                EventId: $"wx-otc-stall-{st.ControllerModuleId}-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.WEATHER_SITE,
                                TargetEntityId: def.HostEntityId,
                                EventType: "OT_CONTROLLER_BUFFER_STALL",
                                Severity: AlarmSeverity.WARNING,
                                Visibility: EventVisibility.PLAYER_SCADA,
                                AlarmCode: "SYS-214",
                                Summary: $"{st.ControllerModuleId}: Telemetry polling buffer stalled.",
                                Metadata: new Dictionary<string, string>
                                {
                                    ["controllerModuleId"] = st.ControllerModuleId,
                                    ["sensorSource"] = $"OT Controller Supervisor ({st.ControllerModuleId})"
                                }));
                            break;
                        case "HEAL":
                            nextControllerStates[ci] = (st with
                            {
                                SoftFaultActive = false,
                                HardwareFaultActive = false,
                                BufferStalled = false,
                                BufferedFrameCount = 0,
                                PollSuccessPct = 100.0,
                                RebootTicksRemaining = 0,
                                RebootInducedSafeStop = false,
                                PidsZoneBypassed = false,
                                PacsAccessLockdown = false,
                                OtIdsSegmentIsolated = false
                            }).WithAppendedEvent(new OtControllerEventRecord(input.Tick, "DBG-HEAL", "RECOVERY", $"[DEBUG] Controller restored to nominal state on {st.ControllerModuleId}."));
                            break;
                    }
                    break;
            }
        }

        // Handle completed Tier-3 controller inspect, test & service work orders targeting WEATHER_SITE modules (BL-153).
        foreach (var ev in input.IncomingEvents.Where(e =>
            e.EventType == "WORK_ORDER_COMPLETED"
            && e.Tick == input.Tick - 1
            && e.Metadata is not null
            && e.Metadata.TryGetValue("templateId", out var tpl)
            && tpl is "pw-ot-controller-inspect" or "pw-ot-controller-test" or "pw-ot-controller-service"
            && e.Metadata.TryGetValue("targetControllerModuleId", out var tgtCtrl)
            && !string.IsNullOrWhiteSpace(tgtCtrl)))
        {
            string tpl = ev.Metadata!["templateId"];
            int ci = FindWxCtrlIndex(ev.Metadata["targetControllerModuleId"]);
            if (ci >= 0)
            {
                var st = nextControllerStates[ci];
                if (string.Equals(tpl, "pw-ot-controller-inspect", StringComparison.OrdinalIgnoreCase))
                {
                    string status = st.HardwareFaultActive ? "hardware fault present"
                        : (st.SoftFaultActive ? "soft fault active"
                        : (st.BufferStalled ? "buffer stall active" : "enclosure & LEDs nominal"));
                    nextControllerStates[ci] = st.WithAppendedEvent(new OtControllerEventRecord(input.Tick, "INSP-OK", "MAINTENANCE", $"Visual & cabinet inspection complete on {st.ControllerModuleId}: {status}."));
                }
                else if (string.Equals(tpl, "pw-ot-controller-test", StringComparison.OrdinalIgnoreCase))
                {
                    bool hwPersists = st.HardwareFaultActive;
                    nextControllerStates[ci] = (st with
                    {
                        SoftFaultActive = false,
                        BufferStalled = false,
                        BufferedFrameCount = 0,
                        PollSuccessPct = hwPersists ? st.PollSuccessPct : 100.0
                    }).WithAppendedEvent(new OtControllerEventRecord(
                        input.Tick,
                        "TEST-OK",
                        "MAINTENANCE",
                        hwPersists
                            ? $"Bench & loop test complete on {st.ControllerModuleId}. Hardware fault persists; service replacement required."
                            : $"Bench & loop test passed on {st.ControllerModuleId}. Soft faults and buffer stalls cleared."));
                }
                else
                {
                    nextControllerStates[ci] = (st with
                    {
                        HardwareFaultActive = false,
                        SoftFaultActive = false,
                        BufferStalled = false,
                        RebootTicksRemaining = 0,
                        BufferedFrameCount = 0,
                        PollSuccessPct = 100.0
                    }).WithAppendedEvent(new OtControllerEventRecord(input.Tick, "SVC-OK", "MAINTENANCE", $"Field service completed on {st.ControllerModuleId}."));
                }
            }
        }

        var nextSiteSecurity = SiteSecurityCoordinator.EvaluateTick(
            prevWeather: prev,
            input: input,
            sensorHealthById: healthById,
            nextGustMps: nextGust,
            nextMinuteOfDay: nextMinuteOfDay,
            emitted: emitted,
            out int admIdsBlockedProbes,
            controllerStates: nextControllerStates,
            relockedPacsHosts: relockedPacsHosts);

        if (admIdsBlockedProbes > 0)
        {
            int gwIdx = FindWxCtrlIndex("ADM-001-IDS-GW");
            if (gwIdx >= 0)
            {
                var gw = nextControllerStates[gwIdx];
                nextControllerStates[gwIdx] = (gw with { OtIdsBlockedProbeCount = gw.OtIdsBlockedProbeCount + admIdsBlockedProbes })
                    .WithAppendedEvent(new OtControllerEventRecord(input.Tick, "CYB-BLOCK", "CYBER_ISOLATION", $"Blocked {admIdsBlockedProbes} lateral probe(s) at isolated segment."));
            }
        }

        // Active gate protest slows crew & contractor access by +50%!
        if (nextSiteSecurity.ActiveIncidents.Any(static i => i.Unresolved && i.Stage == SecurityIncidentStage.PROTEST))
        {
            roadMultiplier = Math.Max(roadMultiplier, 1.5);
        }

        // On-site active nacelle fire also raises local smoke density slightly.
        if (turbines.Any(static t => t.NacelleFireActive))
        {
            nextSmokePlume = Math.Max(nextSmokePlume, 0.45);
        }

        // BL-028: Seasonal/diurnal avian & bat activity + fail-open Smart Curtailment gated on live radar/acoustic sensor health!
        int dayOfYear = calendarDayOfYear;
        bool inMigrationSeason = (dayOfYear >= 80 && dayOfYear <= 145) || (dayOfYear >= 245 && dayOfYear <= 310);
        if (inMigrationSeason && hourOfDay >= 8.0 && hourOfDay <= 17.0 && nextPrecip < 2.0)
        {
            nextAvianActivity = Math.Max(nextAvianActivity, 0.28);
        }
        if (nextTempC >= 12.0 && nextWind < 6.0 && (hourOfDay >= 19.5 || hourOfDay <= 5.5) && prev.SiteAccessMode == SiteAccessMode.ONSHORE)
        {
            nextBatActivity = Math.Max(nextBatActivity, 0.30);
        }

        bool avianSensorOnline = !healthById.TryGetValue("MET-001-AVIAN-RDR", out var avH)
            || (!avH.HardwareFaultActive && !avH.SoftGlitchActive && avH.RebootTicksRemaining == 0);
        bool batSensorOnline = !healthById.TryGetValue("MET-001-BAT-DET", out var batH)
            || (!batH.HardwareFaultActive && !batH.SoftGlitchActive && batH.RebootTicksRemaining == 0);

        if (avianSensorOnline && prev.AvianFlockActivityRatio < 0.55 && nextAvianActivity >= 0.55)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"wild-201-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WEATHER_SITE,
                TargetEntityId: "MET-001",
                EventType: "AVIAN_MIGRATION_CORRIDOR_ALERT",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "WILD-201",
                Summary: prev.SiteAccessMode == SiteAccessMode.OFFSHORE
                    ? $"MET-001: High pelagic seabird flock density ({nextAvianActivity * 100.0:F0}%) detected in rotor corridor."
                    : $"MET-001: High migratory raptor flock density ({nextAvianActivity * 100.0:F0}%) detected on Avian Radar.",
                Metadata: new Dictionary<string, string>
                {
                    ["controllerModuleId"] = "MET-001-RTU",
                    ["sensorId"] = "MET-001-AVIAN-RDR",
                    ["sensorSource"] = "Avian / Raptor Surveillance Radar (MET-001-RTU)"
                }));
        }

        if (batSensorOnline && prev.BatActivityRatio < 0.55 && nextBatActivity >= 0.55)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"wild-202-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WEATHER_SITE,
                TargetEntityId: "MET-001",
                EventType: "BAT_ACTIVITY_CORRIDOR_ALERT",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "WILD-202",
                Summary: $"MET-001: High evening bat activity ({nextBatActivity * 100.0:F0}%) detected on Acoustic Bat Detector.",
                Metadata: new Dictionary<string, string>
                {
                    ["controllerModuleId"] = "MET-001-RTU",
                    ["sensorId"] = "MET-001-BAT-DET",
                    ["sensorSource"] = "Ultrasonic Acoustic Bat Detector (MET-001-RTU)"
                }));
        }

        nextWildlifeCurtailActive = nextWildlifePolicy == WildlifeCurtailmentPolicy.AUTO_SMART
            && ((avianSensorOnline && nextAvianActivity >= 0.55)
                || (batSensorOnline && nextBatActivity >= 0.55 && nextWind < 6.5));

        // BL-033: Onshore clear-sky low-angle sunrise/sunset shadow flicker envelope (strictly disabled OFFSHORE!)
        bool nextShadowFlickerWindow = prev.SiteAccessMode == SiteAccessMode.ONSHORE
            && nextPrecip < 0.2
            && ((hourOfDay >= 6.0 && hourOfDay <= 7.5) || (hourOfDay >= 17.5 && hourOfDay <= 19.0));

        if (nextShadowFlickerWindow
            && !nextShadowFlickerEnabled
            && turbines.Any(static t => t.ActivePowerMw > 0.1))
        {
            nextAnnualFlickerHours = Math.Round(nextAnnualFlickerHours + (stepMinutes / 60.0), 3);
            if (!nextFlickerFineLevied && nextAnnualFlickerHours >= 30.0)
            {
                nextFlickerFineLevied = true;
                emitted.Add(new EventEnvelope(
                    EventId: $"flick-301-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WEATHER_SITE,
                    TargetEntityId: "MET-001",
                    EventType: "SHADOW_FLICKER_PERMIT_FINE",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "FLICK-301",
                    Summary: $"SITE: Annual residential shadow flicker permit ceiling exceeded ({nextAnnualFlickerHours:F1} / 30.0 hr). County permit fine levied ($12,000).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "County Environmental Zoning & Shadow Flicker Permit Registry",
                        ["costUsd"] = "12000.00"
                    }));
            }
        }

        var nextWeather = prev with
        {
            Tick = input.Tick,
            DayNumber = nextDay,
            MinuteOfDay = nextMinuteOfDay,
            FreeStreamWindSpeedMps = Math.Round(nextWind, 3),
            GustWindSpeedMps = Math.Round(nextGust, 3),
            WindDirectionDeg = Math.Round(nextDir, 2),
            AmbientTempC = nextTempC,
            AirDensityKgM3 = nextAirDensity,
            PrecipitationMmph = nextPrecip,
            CraneMobilizationAllowed = craneAllowed,
            RoadTransitMultiplier = roadMultiplier,
            TurbineWindSamples = samples,
            SmokePlumeDensityRatio = nextSmokePlume,
            DustStormIntensityRatio = nextDustStorm,
            WildlifeCurtailmentPolicy = nextWildlifePolicy,
            AvianFlockActivityRatio = nextAvianActivity,
            BatActivityRatio = nextBatActivity,
            WildlifeCurtailmentActive = nextWildlifeCurtailActive,
            ActiveWildfireFront = nextWildfireFront,
            ShadowFlickerCurtailmentEnabled = nextShadowFlickerEnabled,
            ShadowFlickerWindowActive = nextShadowFlickerWindow,
            AnnualShadowFlickerHours = nextAnnualFlickerHours,
            ShadowFlickerFineLevied = nextFlickerFineLevied,
            WeatherSensors = projectedReadings,
            SensorHealth = wxSensorHealth,
            SiteSecurity = nextSiteSecurity,
            IceThrowExclusionActive = nextIceExclusion,
            RelativeHumidityPct = nextHumidityPct,
            CloudCoverPct = nextCloudCoverPct,
            MapId = prev.MapId,
            ActiveSynopticBearingDeg = Math.Round(nextSynopticBearing, 2),
            SynopticFrontFlipped = nextFrontFlipped,
            RegimePhaseMinutesRemaining = nextRegimePhaseMin,
            DesertLullActive = nextDesertLull,
            SustainedGaleActive = nextSustainedGale,
            ControllerStates = nextControllerStates
        };

        var wxControllerRecords = new List<SubsystemSupervisionRecord>(ControllerModuleCatalog.WeatherModules.Count);
        foreach (var mod in ControllerModuleCatalog.WeatherModules)
        {
            var hostedSensors = wxSensorHealth.Where(s => string.Equals(s.ControllerModuleId, mod.ControllerModuleId, StringComparison.OrdinalIgnoreCase)).ToList();
            bool allCommsLost = hostedSensors.Count > 0 && hostedSensors.All(s => s.HardwareFaultActive || s.SoftGlitchActive);
            bool anyDegraded = hostedSensors.Any(s => s.HardwareFaultActive || s.SoftGlitchActive || s.HealthPct <= SensorCatalog.DegradedHealthWarningPct);
            var baseState = allCommsLost
                ? SupervisionHealthState.COMMS_LOSS
                : (anyDegraded ? SupervisionHealthState.DEGRADED : SupervisionHealthState.ONLINE);
            var ctrlState = OtControllerPolicy.FindState(nextControllerStates, mod.ControllerModuleId);
            var modState = OtControllerPolicy.ResolveSupervisionOverride(ctrlState, baseState);
            wxControllerRecords.Add(new SubsystemSupervisionRecord(
                ModuleId: mod.SupervisionModuleId,
                OwnerEngine: EngineId.WEATHER_SITE,
                CriticalityTier: CriticalityTier.TIER_2_SUBSYSTEM_SUPERVISED,
                HealthState: modState,
                SimulatedLatencyTicks: 0,
                LastHeartbeatTick: input.Tick,
                ConsecutiveFaultCount: modState == SupervisionHealthState.ONLINE ? 0 : 1,
                LastFaultSummary: modState == SupervisionHealthState.ONLINE ? null : $"{mod.DisplayName} reporting {modState}"));
        }

        var nextWeatherInternal = new WeatherInternalState(
            InternalWeatherQueue: weatherQueue,
            ActiveEvent: activeEvent,
            PendingArrivalEvent: pendingArrivalEvent,
            EventTicksRemaining: Math.Max(0, eventTicksRemaining),
            CooldownTicksRemaining: Math.Max(0, cooldownTicksRemaining),
            ForecastAnnounced: forecastAnnounced,
            SynopticWindOffsetMps: synopticWindOffsetMps,
            GustPerturbationMps: gustPerturbationMps,
            DiurnalPhaseShiftHours: diurnalPhaseShiftHours,
            DiurnalAmplitudeScale: diurnalAmplitudeScale,
            CycleModifiersInitialized: cycleModifiersInitialized,
            WindDynamics: windDynamics);

        return Task.FromResult(new EngineTickOutput(
            ModuleId: ModuleId,
            OwnerEngine: EngineId,
            ProducedAtTick: input.Tick,
            DeliverAtTick: input.Tick + SimulatedLatencyTicks,
            StatePatch: world => world with
            {
                WeatherSite = nextWeather,
                DomainInternal = world.SafeDomainInternal with
                {
                    Tick = input.Tick,
                    Weather = nextWeatherInternal
                }
            },
            EmittedEvents: emitted,
            ChildSupervisionRecords: wxControllerRecords));
    }

    /// <summary>
    /// Smooth 24-hour diurnal wind profile aligned with typical utility demand cycles
    /// (steady overnight ~8.0 m/s, morning ramp ~10.3 m/s, evening demand peak ~11.8 m/s).
    /// </summary>
    public static double ComputeDiurnalWindTargetMps(double hourOfDay, double phaseShiftHours = 0.0, double amplitudeScale = 1.0)
    {
        double shifted = (hourOfDay + phaseShiftHours + 24.0) % 24.0;
        double primaryWave = Math.Cos((shifted - 17.5) * (2.0 * Math.PI / 24.0));
        double morningHarmonic = Math.Cos((shifted - 9.5) * (4.0 * Math.PI / 24.0));
        return 9.85 + (amplitudeScale * ((1.65 * primaryWave) + (0.42 * morningHarmonic)));
    }

    public static string GetDayPhaseLabel(int minuteOfDay) => minuteOfDay switch
    {
        >= 300 and < 480 => "DAWN",
        >= 480 and < 1080 => "DAY",
        >= 1080 and < 1260 => "DUSK",
        _ => "NIGHT"
    };

    private static void EmitAdvanceForecastAlert(
        List<EventEnvelope> emitted,
        long tick,
        int currentDay,
        int currentMinuteOfDay,
        WeatherEventMode pendingEvent,
        int etaMinutes)
    {
        int totalEtaMin = currentMinuteOfDay + etaMinutes;
        int etaDay = currentDay + (totalEtaMin / 1440);
        int etaClockMin = totalEtaMin % 1440;
        string etaClockText = $"Day {etaDay} {etaClockMin / 60:D2}:{etaClockMin % 60:D2}";
        string leadText = etaMinutes >= 60
            ? $"{etaMinutes / 60.0:F1} hr"
            : $"{etaMinutes} min";

        var (eventType, severity, alarmCode, description) = pendingEvent switch
        {
            WeatherEventMode.LIGHT_RAIN => (
                "LIGHT_RAIN_FORECAST",
                AlarmSeverity.INFO,
                "WX-101",
                $"WX Report: Light rain forecast to arrive in ~{leadText} (ETA {etaClockText})."),
            WeatherEventMode.HIGH_WIND_CAUTION => (
                "HIGH_WIND_FORECAST",
                AlarmSeverity.INFO,
                "WX-103",
                $"WX Report: Elevated wind corridor forecast in ~{leadText} (ETA {etaClockText})."),
            WeatherEventMode.RAIN_FRONT => (
                "MODERATE_RAIN_FORECAST",
                AlarmSeverity.INFO,
                "WX-104",
                $"WX Report: Moderate rain front forecast in ~{leadText} (ETA {etaClockText})."),
            WeatherEventMode.SEVERE_RAIN => (
                "SEVERE_WEATHER_FORECAST",
                AlarmSeverity.WARNING,
                "WX-203",
                $"WX Advisory: Severe rainfall cell forecast in ~{leadText} (ETA {etaClockText})."),
            WeatherEventMode.SEVERE_FLOOD => (
                "SEVERE_FLOOD_FORECAST",
                AlarmSeverity.WARNING,
                "WX-203",
                $"WX Advisory: Extreme rainfall & flood-risk system forecast in ~{leadText} (ETA {etaClockText})."),
            WeatherEventMode.SEVERE_GALE => (
                "SEVERE_GALE_FORECAST",
                AlarmSeverity.WARNING,
                "WX-203",
                $"WX Advisory: Severe gale-force wind system forecast in ~{leadText} (ETA {etaClockText})."),
            _ => (
                "WEATHER_FORECAST",
                AlarmSeverity.INFO,
                "WX-101",
                $"WX Report: Weather shift forecast in ~{leadText} (ETA {etaClockText}).")
        };

        emitted.Add(new EventEnvelope(
            EventId: $"wx-forecast-{pendingEvent.ToString().ToLowerInvariant()}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.WEATHER_SITE,
            TargetEntityId: "wx-forecast-feed",
            EventType: eventType,
            Severity: severity,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: alarmCode,
            Summary: description,
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Regional Mesoscale WX Forecast Feed",
                ["forecastLeadMinutes"] = etaMinutes.ToString(),
                ["etaClock"] = etaClockText
            }));
    }

    private void AdvanceActiveEventTimers(
        ISeededRng rng,
        ref WeatherEventMode activeEvent,
        ref WeatherEventMode pendingArrivalEvent,
        ref int eventTicksRemaining,
        ref int cooldownTicksRemaining,
        ref bool forecastAnnounced)
    {
        if (activeEvent != WeatherEventMode.NONE)
        {
            eventTicksRemaining--;
            if (eventTicksRemaining <= 0)
            {
                if (activeEvent == WeatherEventMode.FORECAST_PENDING && pendingArrivalEvent != WeatherEventMode.NONE)
                {
                    // Forecast lead time elapsed -> weather system arrives on site!
                    activeEvent = pendingArrivalEvent;
                    pendingArrivalEvent = WeatherEventMode.NONE;
                    eventTicksRemaining = activeEvent switch
                    {
                        WeatherEventMode.LIGHT_RAIN => NextInt(rng, 90, 175),
                        WeatherEventMode.HIGH_WIND_CAUTION => NextInt(rng, 85, 165),
                        WeatherEventMode.RAIN_FRONT => NextInt(rng, 75, 145),
                        WeatherEventMode.SEVERE_RAIN => NextInt(rng, 50, 90),
                        WeatherEventMode.SEVERE_GALE => NextInt(rng, 45, 75),
                        WeatherEventMode.SEVERE_FLOOD => NextInt(rng, 45, 75),
                        _ => 90
                    };
                    return;
                }

                var finished = activeEvent;
                activeEvent = WeatherEventMode.NONE;
                pendingArrivalEvent = WeatherEventMode.NONE;
                forecastAnnounced = false;
                cooldownTicksRemaining = finished switch
                {
                    WeatherEventMode.SEVERE_FLOOD => 2880, // ~2 full game days minimum calm after extreme flood
                    WeatherEventMode.SEVERE_RAIN or WeatherEventMode.SEVERE_GALE => 1440, // ~1 full game day
                    WeatherEventMode.RAIN_FRONT => 420,    // ~7 game hours
                    _ => 210                               // ~3.5 game hours
                };
            }

            return;
        }

        if (!_enableDynamicRainFronts)
        {
            return;
        }

        if (cooldownTicksRemaining > 0)
        {
            cooldownTicksRemaining--;
            return;
        }

        // Slow, realistic per-minute weather probabilities (1,440 ticks = 1 game day).
        // Every natural weather system enters FORECAST_PENDING (0.5-2.0 game hr lead time) first!
        // - Extreme flooding:  extremely rare (~0.0008% / min)
        // - Severe gale:       very rare      (~0.0025% / min)
        // - Severe rain:       very rare      (~0.0035% / min)
        // - Moderate rain:     rare           (~0.0180% / min)
        // - Light rain:        occasional     (~0.1250% / min)
        // - High-wind caution: slightly more common (~0.1750% / min)
        double roll = rng.NextUnitDouble();
        WeatherEventMode? nextPending = roll switch
        {
            < 0.000008 => WeatherEventMode.SEVERE_FLOOD,
            < 0.000033 => WeatherEventMode.SEVERE_GALE,
            < 0.000068 => WeatherEventMode.SEVERE_RAIN,
            < 0.000248 => WeatherEventMode.RAIN_FRONT,
            < 0.001498 => WeatherEventMode.LIGHT_RAIN,
            < 0.003248 => WeatherEventMode.HIGH_WIND_CAUTION,
            _ => null
        };

        if (nextPending is not null)
        {
            activeEvent = WeatherEventMode.FORECAST_PENDING;
            pendingArrivalEvent = nextPending.Value;
            eventTicksRemaining = NextInt(rng, MinForecastLeadTicks, MaxForecastLeadTicks + 1);
            forecastAnnounced = false;
        }
    }

    private static void EmitWxControllerOfflineRejection(
        List<EventEnvelope> emitted,
        long tick,
        string targetEntityId,
        CommandEnvelope cmd,
        string controllerModuleId,
        string reason)
    {
        emitted.Add(new EventEnvelope(
            EventId: $"otc-offline-rej-{controllerModuleId}-{cmd.CommandType}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.WEATHER_SITE,
            TargetEntityId: targetEntityId,
            EventType: "OT_CONTROLLER_OFFLINE_COMMAND_REJECTED",
            Severity: AlarmSeverity.WARNING,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "SYS-213",
            Summary: reason,
            Metadata: new Dictionary<string, string>
            {
                ["controllerModuleId"] = controllerModuleId,
                ["sensorSource"] = $"OT Controller Supervisor ({controllerModuleId})"
            }));
        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.WEATHER_SITE, cmd, ActuatorProgressState.REJECTED, reason));
    }

}
