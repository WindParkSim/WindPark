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
public sealed class WeatherSiteEngine : ISimulationEngine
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
            emitted: emitted);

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

        double gustSpread = (activeEvent == WeatherEventMode.SEVERE_GALE
            ? input.Rng.NextRange(1.8, 4.4)
            : input.Rng.NextRange(0.7, 2.3)) * gustScale;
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
                    Summary: $"MET-001: Site ambient heat wave ({nextTempC:F1} °C). Fleet thermal derating possible.",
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
                    Summary: $"MET-001: Extreme ambient heat wave ({nextTempC:F1} °C). Severe thermal derating active.",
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
                    Summary: $"MET-001: Site extreme cold advisory ({nextTempC:F1} °C). Cold-weather icing and lube stress elevated.",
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
                        SecondaryReading = $"Power-cycling RTU ({h.RebootTicksRemaining} min remaining) • Health {h.HealthPct:F0}%"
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
                        Summary: $"MET-001: Freezing precipitation and blade icing front active ({nextTempC:F1} °C, {nextPrecip:F1} mm/h).",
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

        var nextSiteSecurity = SiteSecurityCoordinator.EvaluateTick(
            prevWeather: prev,
            input: input,
            sensorHealthById: healthById,
            nextGustMps: nextGust,
            nextMinuteOfDay: nextMinuteOfDay,
            emitted: emitted);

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
            SustainedGaleActive = nextSustainedGale
        };

        var wxControllerRecords = new List<SubsystemSupervisionRecord>(ControllerModuleCatalog.WeatherModules.Count);
        foreach (var mod in ControllerModuleCatalog.WeatherModules)
        {
            var hostedSensors = wxSensorHealth.Where(s => string.Equals(s.ControllerModuleId, mod.ControllerModuleId, StringComparison.OrdinalIgnoreCase)).ToList();
            bool allCommsLost = hostedSensors.Count > 0 && hostedSensors.All(s => s.HardwareFaultActive || s.SoftGlitchActive);
            bool anyDegraded = hostedSensors.Any(s => s.HardwareFaultActive || s.SoftGlitchActive || s.HealthPct <= SensorCatalog.DegradedHealthWarningPct);
            var modState = allCommsLost
                ? SupervisionHealthState.COMMS_LOSS
                : (anyDegraded ? SupervisionHealthState.DEGRADED : SupervisionHealthState.ONLINE);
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
            CycleModifiersInitialized: cycleModifiersInitialized);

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

    private static int NextInt(ISeededRng rng, int minInclusive, int maxExclusive)
    {
        int span = Math.Max(1, maxExclusive - minInclusive);
        return Math.Clamp(minInclusive + (int)Math.Floor(rng.NextUnitDouble() * span), minInclusive, maxExclusive - 1);
    }

    private static double NormalizeSignedAngle(double deg)
    {
        double a = (deg + 180.0) % 360.0;
        if (a < 0.0) a += 360.0;
        return a - 180.0;
    }

    private static double MoveToward(double current, double target, double maxStep)
    {
        double diff = target - current;
        if (Math.Abs(diff) <= maxStep) return target;
        return current + Math.Sign(diff) * maxStep;
    }

    private List<ScheduledWeatherQueueEntry> MaintainAndEvaluate7DayWeatherQueue(
        WeatherSiteState prev,
        IReadOnlyList<ScheduledWeatherQueueEntry> prevInternalQueue,
        EngineTickInput input,
        int nextDay,
        int nextMinuteOfDay,
        bool clearOverrideApplied,
        ref double nextWind,
        ref double nextPrecip,
        ref double nextSmokePlume,
        ref double nextDustStorm,
        out double queuedTempDeltaC,
        out double? queuedHumidityTarget,
        out double? queuedCloudTarget,
        out double? queuedMinGustMps,
        out bool queuedBlocksCrane,
        out double queuedRoadMultiplier,
        out double approachingStormCloudBoost,
        List<EventEnvelope> emitted)
    {
        queuedTempDeltaC = 0.0;
        queuedHumidityTarget = null;
        queuedCloudTarget = null;
        queuedMinGustMps = null;
        queuedBlocksCrane = false;
        queuedRoadMultiplier = 1.0;
        approachingStormCloudBoost = 0.0;

        var queue = prevInternalQueue
            .Where(e => e.EndTick >= input.Tick - 60L)
            .ToList();

        if (clearOverrideApplied)
        {
            queue.RemoveAll(e => e.HazardKind != NwsWeatherHazardKind.CLEAR_SYNOPTIC_WINDOW
                && ((e.StartTick <= input.Tick && e.EndTick > input.Tick)
                    || !string.IsNullOrWhiteSpace(e.SourceEventOrWrenchId)));
        }

        // 1. Ingest INTERNAL_WEATHER_QUEUE_PUSH events pushed by ChaosEngine (or test harness).
        foreach (var push in input.IncomingEvents.Where(static e =>
            e.EventType == "INTERNAL_WEATHER_QUEUE_PUSH" && e.Metadata is not null))
        {
            var meta = push.Metadata!;
            if (!meta.TryGetValue("hazardKind", out var rawHazard)
                || !Enum.TryParse<NwsWeatherHazardKind>(rawHazard, true, out var hazardKind))
            {
                continue;
            }

            meta.TryGetValue("sourceId", out var sourceId);
            string? normalizedSource = string.IsNullOrWhiteSpace(sourceId) ? null : sourceId.Trim();
            bool replaceExisting = meta.TryGetValue("replaceExisting", out var rawReplace)
                && string.Equals(rawReplace, "true", StringComparison.OrdinalIgnoreCase);
            if (normalizedSource is not null)
            {
                if (replaceExisting)
                {
                    queue.RemoveAll(e => string.Equals(e.SourceEventOrWrenchId, normalizedSource, StringComparison.OrdinalIgnoreCase));
                }
                else if (queue.Any(e =>
                    string.Equals(e.SourceEventOrWrenchId, normalizedSource, StringComparison.OrdinalIgnoreCase)
                    && e.EndTick > input.Tick))
                {
                    continue;
                }
            }

            bool isMajor = meta.TryGetValue("isMajorStorm", out var rawMajor) && bool.TryParse(rawMajor, out bool parsedMajor)
                ? parsedMajor
                : NwsWeatherBulletinFormatter.IsMajorStormKind(hazardKind);
            long leadTicks = ParseLongOr(meta, "leadTicks", isMajor ? NwsWatchLeadTicks : 720L);
            long durationTicks = Math.Max(15L, ParseLongOr(meta, "durationTicks", isMajor ? 240L : 90L));
            long startTick = input.Tick + Math.Max(0L, leadTicks);
            long endTick = startTick + durationTicks;
            double peakWind = ParseDoubleOr(meta, "peakWindMps", isMajor ? 20.0 : 14.0);
            double peakGust = Math.Max(peakWind + 3.0, ParseDoubleOr(meta, "peakGustMps", peakWind + 6.0));
            double peakPrecip = Math.Max(0.0, ParseDoubleOr(meta, "peakPrecipMmph", 0.0));
            double tempDelta = ParseDoubleOr(meta, "tempDeltaC", 0.0);
            double humidity = Math.Clamp(ParseDoubleOr(meta, "humidityPct", ResolveBiomeBaselineHumidityPct(prev.MapId, prev.SiteAccessMode)), 5.0, 100.0);
            double cloud = Math.Clamp(ParseDoubleOr(meta, "cloudCoverPct", isMajor ? 92.0 : 65.0), 0.0, 100.0);
            string entryId = meta.TryGetValue("entryId", out var customId) && !string.IsNullOrWhiteSpace(customId)
                ? customId.Trim()
                : $"wxq-{hazardKind.ToString().ToLowerInvariant()}-t{input.Tick}-{queue.Count + 1}";

            queue.Add(new ScheduledWeatherQueueEntry(
                EntryId: entryId,
                HazardKind: hazardKind,
                SourceEventOrWrenchId: normalizedSource,
                IsMajorStorm: isMajor,
                StartTick: startTick,
                EndTick: endTick,
                PeakWindMps: Math.Round(peakWind, 1),
                PeakGustMps: Math.Round(peakGust, 1),
                PeakPrecipMmph: Math.Round(peakPrecip, 1),
                TempDeltaC: Math.Round(tempDelta, 1),
                HumidityPct: Math.Round(humidity, 1),
                CloudCoverPct: Math.Round(cloud, 1)));
        }

        // 2. Deterministically replenish the rolling 7-day horizon (10,080 ticks).
        var queueRng = input.Rng.DeriveSubstream("wx-7day-queue");
        long horizonTarget = input.Tick + WeatherQueueHorizonTicks;
        long furthestEnd = queue.Count > 0 ? queue.Max(static e => e.EndTick) : input.Tick;
        int guard = 0;
        while (furthestEnd < horizonTarget && guard++ < 16)
        {
            long blockStart = Math.Max(input.Tick, furthestEnd);
            long blockDuration = 1440L;
            var generated = BuildNaturalSynopticEntry(
                prev.MapId,
                prev.SiteAccessMode,
                blockStart,
                blockDuration,
                input.Tick,
                queue,
                queueRng);
            queue.Add(generated);
            furthestEnd = generated.EndTick;
        }

        queue.Sort(static (a, b) => a.StartTick.CompareTo(b.StartTick));

        // 3. Evaluate NWS WATCH (72h) -> ADVISORY (24h) -> WARNING (arrival) alerts & active weather blending.
        var (wfo, _, agencyTag) = NwsWeatherBulletinFormatter.ResolveWfo(prev.MapId);
        double baselineTempC = prev.AmbientTempC;

        for (int i = 0; i < queue.Count; i++)
        {
            var entry = queue[i];
            long ticksUntilStart = entry.StartTick - input.Tick;

            if (entry.IsMajorStorm)
            {
                if (input.Tick >= entry.StartTick && input.Tick < entry.EndTick)
                {
                    if (!entry.WarningIssued)
                    {
                        string bulletin = NwsWeatherBulletinFormatter.FormatSevereBulletin(
                            prev.MapId, entry, NwsAlertTier.WARNING, input.Tick, nextDay, nextMinuteOfDay, baselineTempC);
                        emitted.Add(new EventEnvelope(
                            EventId: $"wx-nws-warn-{entry.EntryId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.WEATHER_SITE,
                            TargetEntityId: "MET-001",
                            EventType: "NWS_WEATHER_WARNING",
                            Severity: AlarmSeverity.CRITICAL,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "WX-410",
                            Summary: bulletin,
                            Metadata: new Dictionary<string, string>
                            {
                                ["sensorSource"] = $"{agencyTag} / AWIPS Severe Weather Feed",
                                ["nwsAlertTier"] = nameof(NwsAlertTier.WARNING),
                                ["nwsHazardKind"] = entry.HazardKind.ToString(),
                                ["nwsWfo"] = wfo,
                                ["queueEntryId"] = entry.EntryId
                            }));
                        entry = entry with { WatchIssued = true, AdvisoryIssued = true, WarningIssued = true };
                        queue[i] = entry;
                    }
                }
                else if (input.Tick < entry.StartTick && ticksUntilStart <= NwsAdvisoryLeadTicks)
                {
                    if (!entry.AdvisoryIssued)
                    {
                        string bulletin = NwsWeatherBulletinFormatter.FormatSevereBulletin(
                            prev.MapId, entry, NwsAlertTier.ADVISORY, input.Tick, nextDay, nextMinuteOfDay, baselineTempC);
                        emitted.Add(new EventEnvelope(
                            EventId: $"wx-nws-adv-{entry.EntryId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.WEATHER_SITE,
                            TargetEntityId: "MET-001",
                            EventType: "NWS_WEATHER_ADVISORY",
                            Severity: AlarmSeverity.WARNING,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "WX-211",
                            Summary: bulletin,
                            Metadata: new Dictionary<string, string>
                            {
                                ["sensorSource"] = $"{agencyTag} / AWIPS Severe Weather Feed",
                                ["nwsAlertTier"] = nameof(NwsAlertTier.ADVISORY),
                                ["nwsHazardKind"] = entry.HazardKind.ToString(),
                                ["nwsWfo"] = wfo,
                                ["queueEntryId"] = entry.EntryId
                            }));
                        entry = entry with { WatchIssued = true, AdvisoryIssued = true };
                        queue[i] = entry;
                    }
                }
                else if (input.Tick < entry.StartTick && ticksUntilStart <= NwsWatchLeadTicks)
                {
                    if (!entry.WatchIssued)
                    {
                        string bulletin = NwsWeatherBulletinFormatter.FormatSevereBulletin(
                            prev.MapId, entry, NwsAlertTier.WATCH, input.Tick, nextDay, nextMinuteOfDay, baselineTempC);
                        emitted.Add(new EventEnvelope(
                            EventId: $"wx-nws-watch-{entry.EntryId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.WEATHER_SITE,
                            TargetEntityId: "MET-001",
                            EventType: "NWS_WEATHER_WATCH",
                            Severity: AlarmSeverity.WARNING,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "WX-210",
                            Summary: bulletin,
                            Metadata: new Dictionary<string, string>
                            {
                                ["sensorSource"] = $"{agencyTag} / AWIPS Severe Weather Feed",
                                ["nwsAlertTier"] = nameof(NwsAlertTier.WATCH),
                                ["nwsHazardKind"] = entry.HazardKind.ToString(),
                                ["nwsWfo"] = wfo,
                                ["queueEntryId"] = entry.EntryId
                            }));
                        entry = entry with { WatchIssued = true };
                        queue[i] = entry;
                    }
                }
            }
            else if (!string.IsNullOrWhiteSpace(entry.SourceEventOrWrenchId)
                && input.Tick >= entry.StartTick
                && input.Tick < entry.EndTick
                && !entry.WarningIssued)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"wx-pulse-q-{entry.EntryId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WEATHER_SITE,
                    TargetEntityId: "MET-001",
                    EventType: "WEATHER_PULSE_DETECTED",
                    Severity: AlarmSeverity.ADVISORY,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "MET-201",
                    Summary: $"MET-001: Weather pulse active ({entry.SourceEventOrWrenchId}): {entry.PeakWindMps:F1} m/s wind / {entry.PeakPrecipMmph:F1} mm/h precip.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Met Mast RTU (MET-001-RTU-01)",
                        ["queueEntryId"] = entry.EntryId
                    }));
                entry = entry with { WarningIssued = true };
                queue[i] = entry;
            }

            if (entry.HazardKind == NwsWeatherHazardKind.CLEAR_SYNOPTIC_WINDOW)
            {
                continue;
            }

            if (ticksUntilStart > 0 && ticksUntilStart <= 720L)
            {
                double proximity = 1.0 - (ticksUntilStart / 720.0);
                approachingStormCloudBoost = Math.Max(approachingStormCloudBoost, proximity * 38.0);
            }

            if (!clearOverrideApplied && input.Tick >= entry.StartTick && input.Tick < entry.EndTick)
            {
                nextWind = MoveToward(nextWind, Math.Max(nextWind, entry.PeakWindMps), 1.4);
                queuedMinGustMps = queuedMinGustMps.HasValue
                    ? Math.Max(queuedMinGustMps.Value, entry.PeakGustMps)
                    : entry.PeakGustMps;
                if (entry.PeakPrecipMmph > 0.0)
                {
                    nextPrecip = Math.Round(Math.Max(nextPrecip, MoveToward(prev.PrecipitationMmph, entry.PeakPrecipMmph, 1.5)), 2);
                }
                if (Math.Abs(entry.TempDeltaC) > Math.Abs(queuedTempDeltaC))
                {
                    queuedTempDeltaC = entry.TempDeltaC;
                }
                queuedHumidityTarget = queuedHumidityTarget.HasValue
                    ? Math.Max(queuedHumidityTarget.Value, entry.HumidityPct)
                    : entry.HumidityPct;
                queuedCloudTarget = queuedCloudTarget.HasValue
                    ? Math.Max(queuedCloudTarget.Value, entry.CloudCoverPct)
                    : entry.CloudCoverPct;

                if (entry.IsMajorStorm)
                {
                    queuedBlocksCrane = true;
                }

                switch (entry.HazardKind)
                {
                    case NwsWeatherHazardKind.FLASH_FLOOD:
                        queuedRoadMultiplier = Math.Max(queuedRoadMultiplier, 2.35);
                        break;
                    case NwsWeatherHazardKind.WINTER_BLIZZARD_ICE:
                    case NwsWeatherHazardKind.HURRICANE_NOR_EASTER:
                    case NwsWeatherHazardKind.TORNADO:
                        queuedRoadMultiplier = Math.Max(queuedRoadMultiplier, 1.95);
                        break;
                    case NwsWeatherHazardKind.HABOOB_DUST_STORM:
                        nextDustStorm = Math.Max(nextDustStorm, 0.88);
                        queuedRoadMultiplier = Math.Max(queuedRoadMultiplier, 1.85);
                        break;
                    case NwsWeatherHazardKind.WILDFIRE_SMOKE_RED_FLAG:
                        nextSmokePlume = Math.Max(nextSmokePlume, 0.82);
                        break;
                }
            }
        }

        if (queue.Count > 32)
        {
            queue = queue.Take(32).ToList();
        }

        return queue;
    }

    private ScheduledWeatherQueueEntry BuildNaturalSynopticEntry(
        string? mapId,
        SiteAccessMode accessMode,
        long blockStart,
        long blockDuration,
        long currentTick,
        IReadOnlyList<ScheduledWeatherQueueEntry> existingQueue,
        ISeededRng rng)
    {
        double baseRh = ResolveBiomeBaselineHumidityPct(mapId, accessMode);
        double baseCloud = ResolveBiomeBaselineCloudPct(mapId, accessMode);

        if (_enableDynamicRainFronts)
        {
            bool farEnoughFor72HrWatch = (blockStart - currentTick) >= (NwsWatchLeadTicks + 60L);
            bool stormAlreadyNearby = existingQueue.Any(e => e.IsMajorStorm && Math.Abs(e.StartTick - blockStart) < 2880L);
            double roll = rng.NextUnitDouble();

            if (farEnoughFor72HrWatch && !stormAlreadyNearby && roll < 0.055)
            {
                var stormKind = PickBiomeMajorStorm(mapId, accessMode, rng);
                long stormDur = NextInt(rng, 180, 420);
                return BuildPresetStormEntry($"wxq-nat-{stormKind.ToString().ToLowerInvariant()}-t{blockStart}", stormKind, blockStart, stormDur, baseRh);
            }

            if (roll < 0.22)
            {
                long rainDur = NextInt(rng, 180, 480);
                return new ScheduledWeatherQueueEntry(
                    EntryId: $"wxq-nat-rain-t{blockStart}",
                    HazardKind: NwsWeatherHazardKind.RAIN_FRONT,
                    SourceEventOrWrenchId: null,
                    IsMajorStorm: false,
                    StartTick: blockStart,
                    EndTick: blockStart + rainDur,
                    PeakWindMps: Math.Round(10.5 + rng.NextRange(0.0, 3.0), 1),
                    PeakGustMps: Math.Round(13.5 + rng.NextRange(0.0, 3.5), 1),
                    PeakPrecipMmph: Math.Round(3.5 + rng.NextRange(0.0, 4.0), 1),
                    TempDeltaC: -2.0,
                    HumidityPct: Math.Clamp(baseRh + 26.0, 62.0, 95.0),
                    CloudCoverPct: Math.Round(82.0 + rng.NextRange(0.0, 15.0), 1));
            }
        }

        double clearWind = Math.Round(8.5 + rng.NextRange(-1.5, 2.5), 1);
        return new ScheduledWeatherQueueEntry(
            EntryId: $"wxq-clr-t{blockStart}",
            HazardKind: NwsWeatherHazardKind.CLEAR_SYNOPTIC_WINDOW,
            SourceEventOrWrenchId: null,
            IsMajorStorm: false,
            StartTick: blockStart,
            EndTick: blockStart + blockDuration,
            PeakWindMps: clearWind,
            PeakGustMps: Math.Round(clearWind + 2.2, 1),
            PeakPrecipMmph: 0.0,
            TempDeltaC: 0.0,
            HumidityPct: Math.Round(Math.Clamp(baseRh + rng.NextRange(-6.0, 6.0), 12.0, 92.0), 1),
            CloudCoverPct: Math.Round(Math.Clamp(baseCloud + rng.NextRange(-10.0, 16.0), 5.0, 72.0), 1));
    }

    private static NwsWeatherHazardKind PickBiomeMajorStorm(string? mapId, SiteAccessMode accessMode, ISeededRng rng)
    {
        if (accessMode == SiteAccessMode.OFFSHORE)
        {
            return rng.NextUnitDouble() < 0.65 ? NwsWeatherHazardKind.HURRICANE_NOR_EASTER : NwsWeatherHazardKind.HIGH_WIND_GALE;
        }

        return (mapId ?? string.Empty).ToLowerInvariant() switch
        {
            "texas-high-plains" => rng.NextUnitDouble() switch
            {
                < 0.40 => NwsWeatherHazardKind.SEVERE_THUNDERSTORM,
                < 0.75 => NwsWeatherHazardKind.EXCESSIVE_HEAT_WAVE,
                _ => NwsWeatherHazardKind.HABOOB_DUST_STORM
            },
            "nebraska-great-plains" => rng.NextUnitDouble() < 0.55 ? NwsWeatherHazardKind.TORNADO : NwsWeatherHazardKind.SEVERE_THUNDERSTORM,
            "california-coastal-basin" => rng.NextUnitDouble() < 0.55 ? NwsWeatherHazardKind.WILDFIRE_SMOKE_RED_FLAG : NwsWeatherHazardKind.EXCESSIVE_HEAT_WAVE,
            "nevada-mojave-desert" => rng.NextUnitDouble() < 0.55 ? NwsWeatherHazardKind.HABOOB_DUST_STORM : NwsWeatherHazardKind.EXCESSIVE_HEAT_WAVE,
            "michigan-upper-peninsula" => rng.NextUnitDouble() < 0.70 ? NwsWeatherHazardKind.WINTER_BLIZZARD_ICE : NwsWeatherHazardKind.HIGH_WIND_GALE,
            "utah-redrock-canyon" => rng.NextUnitDouble() < 0.55 ? NwsWeatherHazardKind.FLASH_FLOOD : NwsWeatherHazardKind.SEVERE_THUNDERSTORM,
            "colorado-front-range" => rng.NextUnitDouble() < 0.50 ? NwsWeatherHazardKind.SEVERE_THUNDERSTORM : NwsWeatherHazardKind.WINTER_BLIZZARD_ICE,
            _ => NwsWeatherHazardKind.SEVERE_THUNDERSTORM
        };
    }

    private static ScheduledWeatherQueueEntry BuildPresetStormEntry(
        string entryId,
        NwsWeatherHazardKind kind,
        long startTick,
        long durationTicks,
        double baseRh) => kind switch
    {
        NwsWeatherHazardKind.TORNADO => new(entryId, kind, null, true, startTick, startTick + durationTicks, 24.5, 34.0, 15.0, -4.0, 88.0, 98.0),
        NwsWeatherHazardKind.HURRICANE_NOR_EASTER => new(entryId, kind, null, true, startTick, startTick + durationTicks, 26.0, 35.0, 21.0, -3.0, 96.0, 100.0),
        NwsWeatherHazardKind.SEVERE_THUNDERSTORM => new(entryId, kind, null, true, startTick, startTick + durationTicks, 21.5, 29.0, 14.5, -3.5, 86.0, 96.0),
        NwsWeatherHazardKind.WINTER_BLIZZARD_ICE => new(entryId, kind, null, true, startTick, startTick + durationTicks, 20.5, 27.0, 6.5, -18.0, 90.0, 98.0),
        NwsWeatherHazardKind.EXCESSIVE_HEAT_WAVE => new(entryId, kind, null, true, startTick, startTick + durationTicks, 9.0, 13.0, 0.0, 18.0, Math.Min(baseRh, 18.0), 12.0),
        NwsWeatherHazardKind.HABOOB_DUST_STORM => new(entryId, kind, null, true, startTick, startTick + durationTicks, 19.5, 26.0, 0.0, 4.0, 16.0, 65.0),
        NwsWeatherHazardKind.FLASH_FLOOD => new(entryId, kind, null, true, startTick, startTick + durationTicks, 16.5, 22.0, 22.0, -3.0, 94.0, 98.0),
        NwsWeatherHazardKind.WILDFIRE_SMOKE_RED_FLAG => new(entryId, kind, null, true, startTick, startTick + durationTicks, 18.5, 24.5, 0.0, 9.0, 14.0, 58.0),
        _ => new(entryId, NwsWeatherHazardKind.HIGH_WIND_GALE, null, true, startTick, startTick + durationTicks, 24.0, 30.0, 0.0, -1.0, baseRh, 76.0)
    };

    private static double ResolveBiomeBaselineHumidityPct(string? mapId, SiteAccessMode accessMode)
    {
        if (accessMode == SiteAccessMode.OFFSHORE) return 78.0;
        return (mapId ?? string.Empty).ToLowerInvariant() switch
        {
            "texas-high-plains" => 38.0,
            "nevada-mojave-desert" => 18.0,
            "utah-redrock-canyon" => 26.0,
            "colorado-front-range" => 36.0,
            "california-coastal-basin" => 66.0,
            "michigan-upper-peninsula" => 70.0,
            "virginia-atlantic-offshore" => 78.0,
            _ => 48.0
        };
    }

    private static double ResolveBiomeBaselineCloudPct(string? mapId, SiteAccessMode accessMode)
    {
        if (accessMode == SiteAccessMode.OFFSHORE) return 44.0;
        return (mapId ?? string.Empty).ToLowerInvariant() switch
        {
            "texas-high-plains" => 20.0,
            "nevada-mojave-desert" => 10.0,
            "utah-redrock-canyon" => 16.0,
            "colorado-front-range" => 28.0,
            "california-coastal-basin" => 38.0,
            "michigan-upper-peninsula" => 52.0,
            "virginia-atlantic-offshore" => 44.0,
            _ => 24.0
        };
    }

    private static double ParseDoubleOr(IReadOnlyDictionary<string, string> meta, string key, double fallback) =>
        meta.TryGetValue(key, out var raw)
        && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double val)
            ? val
            : fallback;

    private static long ParseLongOr(IReadOnlyDictionary<string, string> meta, string key, long fallback) =>
        meta.TryGetValue(key, out var raw)
        && long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long val)
            ? val
            : fallback;

    private static IReadOnlyList<WeatherSensorReading> BuildWeatherSensorReadings(
        long tick,
        int minuteOfDay,
        double hubWindMps,
        double gustMps,
        double windDirDeg,
        double prevailingCorridorDeg,
        double airDensityKgM3,
        double ambientTempC,
        double humidityPct,
        double cloudCoverPct,
        double precipMmph,
        double roadMultiplier,
        bool craneAllowed,
        IReadOnlyList<TurbineUnitState> turbines,
        IReadOnlyDictionary<string, TurbineWindSample> samples)
    {
        const double shearExponent = 0.14;
        double lowerWindMps = hubWindMps * Math.Pow(40.0 / 90.0, shearExponent);
        double pressureHpa = precipMmph >= SevereRainThresholdMmph ? 999.8 : (precipMmph >= LightRainThresholdMmph ? 1006.4 : 1014.2);
        string skyCode = NwsWeatherBulletinFormatter.FormatSkyCoverCode(cloudCoverPct);

        WeatherSensorStatus windStatus = hubWindMps >= SevereWindThresholdMps
            ? WeatherSensorStatus.CRITICAL
            : (hubWindMps >= CautionWindThresholdMps ? WeatherSensorStatus.WARNING : WeatherSensorStatus.ONLINE);

        WeatherSensorStatus rainStatus = precipMmph >= SevereRainThresholdMmph
            ? WeatherSensorStatus.CRITICAL
            : (precipMmph >= CautionRainThresholdMmph ? WeatherSensorStatus.WARNING : WeatherSensorStatus.ONLINE);

        WeatherSensorStatus floodStatus = precipMmph >= ExtremeFloodThresholdMmph
            ? WeatherSensorStatus.CRITICAL
            : (precipMmph >= SevereRainThresholdMmph ? WeatherSensorStatus.WARNING : WeatherSensorStatus.ONLINE);

        WeatherSensorStatus iceStatus = ambientTempC <= 0.0 && precipMmph > 0.5
            ? WeatherSensorStatus.WARNING
            : WeatherSensorStatus.ONLINE;

        string rainContext = precipMmph >= ExtremeFloodThresholdMmph
            ? "EXTREME FLOODING: Culvert Threshold Exceeded"
            : (precipMmph >= SevereRainThresholdMmph
                ? "SEVERE RAINFALL: Heavy Surface Runoff"
                : (precipMmph >= CautionRainThresholdMmph
                    ? "Moderate Rainfall Front Active"
                    : (precipMmph >= LightRainThresholdMmph ? "Light Rain Detected (Informational)" : "Dry Conditions")));

        string dayPhase = GetDayPhaseLabel(minuteOfDay);

        var list = new List<WeatherSensorReading>(7 + turbines.Count)
        {
            new(
                SensorId: "MET-001-ANEM-90",
                DisplayName: "Met Mast #1: Hub Anemometer (90m)",
                SensorType: WeatherSensorType.ANEMOMETER_HUB,
                LocationLabel: "Met Mast #1 (90m Hub)",
                Status: windStatus,
                PrimaryReading: $"{hubWindMps:F1} m/s @ {windDirDeg:F0}°",
                SecondaryReading: $"Corridor {prevailingCorridorDeg:F0}° | Gust {gustMps:F1} m/s | Crane: {(craneAllowed ? "OK" : "HOLD")}",
                LastUpdatedTick: tick),
            new(
                SensorId: "MET-001-ANEM-40",
                DisplayName: "Met Mast #1: Lower Anemometer (40m)",
                SensorType: WeatherSensorType.ANEMOMETER_LOWER,
                LocationLabel: "Met Mast #1 (40m Mast)",
                Status: windStatus == WeatherSensorStatus.CRITICAL ? WeatherSensorStatus.WARNING : WeatherSensorStatus.ONLINE,
                PrimaryReading: $"{lowerWindMps:F1} m/s @ {windDirDeg:F0}°",
                SecondaryReading: $"Vertical Shear Exp: {shearExponent:F2}",
                LastUpdatedTick: tick),
            new(
                SensorId: "MET-001-RAIN",
                DisplayName: "Met Mast #1: Tipping-Bucket Rain Gauge",
                SensorType: WeatherSensorType.RAIN_GAUGE,
                LocationLabel: "Met Mast #1 (Pad)",
                Status: rainStatus,
                PrimaryReading: $"{precipMmph:F1} mm/h",
                SecondaryReading: rainContext,
                LastUpdatedTick: tick),
            new(
                SensorId: "MET-002-LIDAR",
                DisplayName: "Site LiDAR Remote Wind Profiler",
                SensorType: WeatherSensorType.LIDAR_PROFILER,
                LocationLabel: "Central Substation Ridge",
                Status: windStatus,
                PrimaryReading: $"{hubWindMps:F1} m/s (Peak {gustMps:F1} m/s)",
                SecondaryReading: $"Rotor Sweep 40m–160m | Dir {windDirDeg:F0}° (Target {prevailingCorridorDeg:F0}°)",
                LastUpdatedTick: tick),
            new(
                SensorId: "CLV-001-FLOOD",
                DisplayName: "South Culvert Flood & Road Sensor",
                SensorType: WeatherSensorType.FLOOD_CULVERT_SENSOR,
                LocationLabel: "South Heavy-Haul Culvert",
                Status: floodStatus,
                PrimaryReading: $"Transit x{roadMultiplier:F2}",
                SecondaryReading: floodStatus == WeatherSensorStatus.CRITICAL
                    ? "CULVERT OVERFLOW / WASHOUT RISK"
                    : (floodStatus == WeatherSensorStatus.WARNING ? "Elevated Culvert Flow / Wet Aggregate" : "Road Clear: Heavy Haul OK"),
                LastUpdatedTick: tick),
            new(
                SensorId: "MET-001-TEMP",
                DisplayName: "Site Ambient Air Temperature Probe",
                SensorType: WeatherSensorType.ATMOSPHERIC_STATION,
                LocationLabel: "Met Mast #1 (10m Shelter)",
                Status: ambientTempC >= 35.0 || ambientTempC <= -15.0 ? WeatherSensorStatus.WARNING : WeatherSensorStatus.ONLINE,
                PrimaryReading: $"{ambientTempC:F1} °C",
                SecondaryReading: $"{pressureHpa:F1} hPa | {humidityPct:F0}% RH | {skyCode} {cloudCoverPct:F0}% ({dayPhase})",
                LastUpdatedTick: tick),
            new(
                SensorId: "MET-002-ICE",
                DisplayName: "Site Ultrasonic Rime-Ice Detector",
                SensorType: WeatherSensorType.ICE_DETECTOR,
                LocationLabel: "North Ridge Met Tower",
                Status: iceStatus,
                PrimaryReading: iceStatus == WeatherSensorStatus.WARNING ? "ICING RISK ACTIVE" : "0.0 mm (Clear)",
                SecondaryReading: $"Ambient {ambientTempC:F1} °C | Dew Margin {(ambientTempC - 4.0):F1} °C",
                LastUpdatedTick: tick)
        };

        foreach (var turbine in turbines)
        {
            var sample = samples.TryGetValue(turbine.TurbineId, out var s)
                ? s
                : new TurbineWindSample(hubWindMps, 0.0, 0.10, 0.0);

            WeatherSensorStatus nacStatus = !turbine.PlcHeartbeatOk
                ? WeatherSensorStatus.FAULT_COMMS
                : (sample.EffectiveWindSpeedMps >= SevereWindThresholdMps
                    ? WeatherSensorStatus.CRITICAL
                    : (sample.EffectiveWindSpeedMps >= CautionWindThresholdMps || turbine.NacelleMoistureAlert
                        ? WeatherSensorStatus.WARNING
                        : WeatherSensorStatus.ONLINE));

            string secondary = turbine.NacelleMoistureAlert
                ? $"Wake -{sample.WakeDeficitRatio * 100.0:F1}% | TI {sample.LocalTurbulenceRatio * 100.0:F0}% | MOISTURE ALERT"
                : $"Wake -{sample.WakeDeficitRatio * 100.0:F1}% | TI {sample.LocalTurbulenceRatio * 100.0:F0}%";

            list.Add(new WeatherSensorReading(
                SensorId: $"{turbine.TurbineId}-NAC-ANEM",
                DisplayName: $"Nacelle Anemometer ({turbine.TurbineId})",
                SensorType: WeatherSensorType.NACELLE_ANEMOMETER,
                LocationLabel: $"Turbine {turbine.TurbineId} ({turbine.FeederId})",
                Status: nacStatus,
                PrimaryReading: $"{sample.EffectiveWindSpeedMps:F1} m/s",
                SecondaryReading: secondary,
                LastUpdatedTick: tick));
        }

        return list;
    }
}
