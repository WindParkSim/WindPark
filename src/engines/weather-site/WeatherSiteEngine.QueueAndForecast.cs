using System.Globalization;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.WeatherSite;

public sealed partial class WeatherSiteEngine
{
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
        out WindStyleKind? requestedWindStyle,
        out WindTransitionProfile? requestedWindProfile,
        List<EventEnvelope> emitted)
    {
        queuedTempDeltaC = 0.0;
        requestedWindStyle = null;
        requestedWindProfile = null;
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

        // 1. Ingest unified INTERNAL_WEATHER_QUEUE_PUSH / INTERNAL_WEATHER_SHIFT_REQUEST events pushed by ChaosEngine (or test harness).
        foreach (var push in input.IncomingEvents.Where(static e =>
            (e.EventType == "INTERNAL_WEATHER_QUEUE_PUSH" || e.EventType == "INTERNAL_WEATHER_SHIFT_REQUEST")
            && e.Metadata is not null))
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
            if (leadTicks <= 0L)
            {
                if (meta.TryGetValue("windStyle", out var rawStyle)
                    && Enum.TryParse<WindStyleKind>(rawStyle, ignoreCase: true, out var parsedStyle))
                {
                    requestedWindStyle = parsedStyle;
                }
                else
                {
                    var mapped = WindDynamicsSubsystem.MapEventToWindStyle(normalizedSource, hazardKind);
                    requestedWindStyle = mapped.Style;
                    requestedWindProfile = mapped.Profile;
                }

                if (meta.TryGetValue("transitionProfile", out var rawProfile)
                    && Enum.TryParse<WindTransitionProfile>(rawProfile, ignoreCase: true, out var parsedProf))
                {
                    requestedWindProfile = parsedProf;
                }
            }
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
                    Metadata: OtMetadata.ForController(WeatherControllerIds.Met1Rtu, extra: [new("queueEntryId", entry.EntryId)])));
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

    internal readonly record struct BiomeRainProfile(
        double SynopticRainProb,
        double NaturalRainRateScale,
        double SevereRainScale,
        double MaxSynopticRainMmph);

    internal static BiomeRainProfile ResolveBiomeRainProfile(string? mapId, SiteAccessMode accessMode)
    {
        if (accessMode == SiteAccessMode.OFFSHORE)
        {
            return new BiomeRainProfile(0.24, 1.10, 1.05, 8.0);
        }

        return (mapId ?? string.Empty).ToLowerInvariant() switch
        {
            "nevada-mojave-desert" => new BiomeRainProfile(0.025, 0.08, 0.05, 4.0),
            "utah-redrock-canyon" => new BiomeRainProfile(0.07, 0.30, 0.35, 5.5),
            "california-coastal-basin" => new BiomeRainProfile(0.10, 0.45, 0.40, 6.0),
            "texas-high-plains" => new BiomeRainProfile(0.17, 0.85, 0.90, 7.5),
            "colorado-front-range" => new BiomeRainProfile(0.17, 0.85, 0.90, 7.5),
            "nebraska-great-plains" => new BiomeRainProfile(0.18, 0.90, 0.95, 7.5),
            "michigan-upper-peninsula" => new BiomeRainProfile(0.24, 1.10, 1.05, 8.0),
            _ => new BiomeRainProfile(0.18, 1.00, 1.00, 7.5)
        };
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
        var rainProfile = ResolveBiomeRainProfile(mapId, accessMode);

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

            if (roll < 0.055 + rainProfile.SynopticRainProb && roll >= 0.055)
            {
                long rainDur = NextInt(rng, 180, 480);
                double rawRain = Math.Min(rainProfile.MaxSynopticRainMmph, 2.0 + rng.NextRange(0.0, 5.5));
                return new ScheduledWeatherQueueEntry(
                    EntryId: $"wxq-nat-rain-t{blockStart}",
                    HazardKind: NwsWeatherHazardKind.RAIN_FRONT,
                    SourceEventOrWrenchId: null,
                    IsMajorStorm: false,
                    StartTick: blockStart,
                    EndTick: blockStart + rainDur,
                    PeakWindMps: Math.Round(10.5 + rng.NextRange(0.0, 3.0), 1),
                    PeakGustMps: Math.Round(13.5 + rng.NextRange(0.0, 3.5), 1),
                    PeakPrecipMmph: Math.Round(rawRain, 1),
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
                SensorId: WeatherSensorIds.Met1Anem90,
                DisplayName: "Met Mast #1: Hub Anemometer (90m)",
                SensorType: WeatherSensorType.ANEMOMETER_HUB,
                LocationLabel: "Met Mast #1 (90m Hub)",
                Status: windStatus,
                PrimaryReading: $"{hubWindMps:F1} m/s @ {windDirDeg:F0}Â°",
                SecondaryReading: $"Corridor {prevailingCorridorDeg:F0}Â° | Gust {gustMps:F1} m/s | Crane: {(craneAllowed ? "OK" : "HOLD")}",
                LastUpdatedTick: tick),
            new(
                SensorId: WeatherSensorIds.Met1Anem40,
                DisplayName: "Met Mast #1: Lower Anemometer (40m)",
                SensorType: WeatherSensorType.ANEMOMETER_LOWER,
                LocationLabel: "Met Mast #1 (40m Mast)",
                Status: windStatus == WeatherSensorStatus.CRITICAL ? WeatherSensorStatus.WARNING : WeatherSensorStatus.ONLINE,
                PrimaryReading: $"{lowerWindMps:F1} m/s @ {windDirDeg:F0}Â°",
                SecondaryReading: $"Vertical Shear Exp: {shearExponent:F2}",
                LastUpdatedTick: tick),
            new(
                SensorId: WeatherSensorIds.Met1Rain,
                DisplayName: "Met Mast #1: Tipping-Bucket Rain Gauge",
                SensorType: WeatherSensorType.RAIN_GAUGE,
                LocationLabel: "Met Mast #1 (Pad)",
                Status: rainStatus,
                PrimaryReading: $"{precipMmph:F1} mm/h",
                SecondaryReading: rainContext,
                LastUpdatedTick: tick),
            new(
                SensorId: WeatherSensorIds.Met2Lidar,
                DisplayName: "Site LiDAR Remote Wind Profiler",
                SensorType: WeatherSensorType.LIDAR_PROFILER,
                LocationLabel: "Central Substation Ridge",
                Status: windStatus,
                PrimaryReading: $"{hubWindMps:F1} m/s (Peak {gustMps:F1} m/s)",
                SecondaryReading: $"Rotor Sweep 40mâ€“160m | Dir {windDirDeg:F0}Â° (Target {prevailingCorridorDeg:F0}Â°)",
                LastUpdatedTick: tick),
            new(
                SensorId: WeatherSensorIds.Clv1Flood,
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
                SensorId: WeatherSensorIds.Met1Temp,
                DisplayName: "Site Ambient Air Temperature Probe",
                SensorType: WeatherSensorType.ATMOSPHERIC_STATION,
                LocationLabel: "Met Mast #1 (10m Shelter)",
                Status: ambientTempC >= 35.0 || ambientTempC <= -15.0 ? WeatherSensorStatus.WARNING : WeatherSensorStatus.ONLINE,
                PrimaryReading: $"{ambientTempC:F1} Â°C",
                SecondaryReading: $"{pressureHpa:F1} hPa | {humidityPct:F0}% RH | {skyCode} {cloudCoverPct:F0}% ({dayPhase})",
                LastUpdatedTick: tick),
            new(
                SensorId: WeatherSensorIds.Met2Ice,
                DisplayName: "Site Ultrasonic Rime-Ice Detector",
                SensorType: WeatherSensorType.ICE_DETECTOR,
                LocationLabel: "North Ridge Met Tower",
                Status: iceStatus,
                PrimaryReading: iceStatus == WeatherSensorStatus.WARNING ? "ICING RISK ACTIVE" : "0.0 mm (Clear)",
                SecondaryReading: $"Ambient {ambientTempC:F1} Â°C | Dew Margin {(ambientTempC - 4.0):F1} Â°C",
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
                SensorId: TurbineSensorIds.For(turbine.TurbineId).NacAnem,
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
