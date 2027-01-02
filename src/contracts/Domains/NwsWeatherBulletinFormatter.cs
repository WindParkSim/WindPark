using System.Globalization;
using System.Text.Json.Serialization;

namespace WindPark.Contracts.Domains;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum NwsWeatherHazardKind
{
    CLEAR_SYNOPTIC_WINDOW = 0,
    RAIN_FRONT = 1,
    HIGH_WIND_GALE = 2,
    SEVERE_THUNDERSTORM = 3,
    TORNADO = 4,
    HURRICANE_NOR_EASTER = 5,
    WINTER_BLIZZARD_ICE = 6,
    EXCESSIVE_HEAT_WAVE = 7,
    HABOOB_DUST_STORM = 8,
    FLASH_FLOOD = 9,
    WILDFIRE_SMOKE_RED_FLAG = 10,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum NwsAlertTier
{
    WATCH = 0,
    ADVISORY = 1,
    WARNING = 2,
}

/// <summary>
/// INTERNAL_ONLY 7-day rolling weather queue entry maintained by WeatherSiteEngine,
/// persisted for deterministic save/load, and strictly stripped from ScadaSnapshot
/// by ScadaSnapshotProjector. Revealed only via NWS SCADA WX alarms or a Local
/// Weather Bureau 72-Hour Forecast dispatch.
/// </summary>
public sealed record ScheduledWeatherQueueEntry(
    string EntryId,
    NwsWeatherHazardKind HazardKind,
    string? SourceEventOrWrenchId,
    bool IsMajorStorm,
    long StartTick,
    long EndTick,
    double PeakWindMps,
    double PeakGustMps,
    double PeakPrecipMmph,
    double TempDeltaC,
    double HumidityPct,
    double CloudCoverPct,
    bool WatchIssued = false,
    bool AdvisoryIssued = false,
    bool WarningIssued = false);

/// <summary>
/// Standardized 360-character US National Weather Service (NWS) bulletin formatter
/// grounded in the official NWS / Warning Decision Training Division (WDTD) FY17 Glossary
/// (AWIPS, WFO, CWA, SPC, NHC, RFC, NEXRAD/WSR-88D, MRMS, Baroclinic Zone, Frontogenesis,
/// Deep Moist Convection, Supercell, Mesocyclone, Hook Echo, BWER, TVS, TDS, Debris Ball,
/// QLCS, Bow Echo, LEWP, Derecho, Rear Inflow Jet, Outflow Boundary, Gust Front, Downburst,
/// Microburst, Supercooled Water, Graupel, Melting Layer, Flash Flood Guidance, Dust Plume,
/// Burn Scar, Atmospheric Boundary Layer, Special Marine Warning).
/// </summary>
public static class NwsWeatherBulletinFormatter
{
    public const int MaxBulletinLength = 360;

    public static (string WfoCode, string CwaName, string AgencyTag) ResolveWfo(string? mapId)
    {
        return (mapId ?? string.Empty).ToLowerInvariant() switch
        {
            "texas-high-plains" => ("AMA", "Amarillo/Lubbock High Plains CWA TX", "NWS WFO AMA"),
            "nebraska-great-plains" => ("OAX", "Omaha/Valley CWA NE", "NWS WFO OAX"),
            "california-coastal-basin" => ("LOX", "Oxnard/Coastal CWA CA", "NWS WFO LOX"),
            "nevada-mojave-desert" => ("VEF", "Mojave/Las Vegas CWA NV", "NWS WFO VEF"),
            "michigan-upper-peninsula" => ("MQT", "Marquette/U.P. CWA MI", "NWS WFO MQT"),
            "virginia-atlantic-offshore" => ("AKQ", "Wakefield Marine CWA VA", "NWS WFO AKQ"),
            "utah-redrock-canyon" => ("SLC", "Salt Lake/Canyon CWA UT", "NWS WFO SLC"),
            "colorado-front-range" => ("BOU", "Boulder/Front Range CWA CO", "NWS WFO BOU"),
            _ => ("AMA", "Regional CWA", "NWS WFO AMA")
        };
    }

    public static string FormatSkyCoverCode(double cloudCoverPct) => cloudCoverPct switch
    {
        < 10.0 => "CLR",
        < 26.0 => "FEW",
        < 51.0 => "SCT",
        < 86.0 => "BKN",
        _ => "OVC"
    };

    public static string FormatSkyCoverLabel(double cloudCoverPct) => cloudCoverPct switch
    {
        < 10.0 => "Clear",
        < 26.0 => "Few Clouds",
        < 51.0 => "Scattered",
        < 86.0 => "Broken",
        _ => "Overcast"
    };

    public static bool IsMajorStormKind(NwsWeatherHazardKind kind) => kind is
        NwsWeatherHazardKind.TORNADO
        or NwsWeatherHazardKind.HURRICANE_NOR_EASTER
        or NwsWeatherHazardKind.SEVERE_THUNDERSTORM
        or NwsWeatherHazardKind.WINTER_BLIZZARD_ICE
        or NwsWeatherHazardKind.EXCESSIVE_HEAT_WAVE
        or NwsWeatherHazardKind.HABOOB_DUST_STORM
        or NwsWeatherHazardKind.FLASH_FLOOD
        or NwsWeatherHazardKind.WILDFIRE_SMOKE_RED_FLAG
        or NwsWeatherHazardKind.HIGH_WIND_GALE;

    /// <summary>
    /// Formats a standardized <= 360-character NWS WATCH (72h), ADVISORY (24h), or WARNING (arrival)
    /// bulletin using authentic NWS/WDTD FY17 Glossary terminology.
    /// </summary>
    public static string FormatSevereBulletin(
        string? mapId,
        ScheduledWeatherQueueEntry entry,
        NwsAlertTier tier,
        long currentTick,
        int currentDay,
        int currentMinuteOfDay,
        double baselineTempC)
    {
        var (wfo, cwa, _) = ResolveWfo(mapId);
        string window = FormatValidWindow(currentTick, currentDay, currentMinuteOfDay, entry.StartTick, entry.EndTick);
        double estTempC = Math.Round(baselineTempC + entry.TempDeltaC, 1);
        int windMps = (int)Math.Round(entry.PeakWindMps);
        int gustMps = (int)Math.Round(Math.Max(entry.PeakGustMps, entry.PeakWindMps + 4.0));
        string precipTxt = entry.PeakPrecipMmph >= 0.5 ? $"{entry.PeakPrecipMmph:F0} mm/h" : "dry";

        string raw = (entry.HazardKind, tier) switch
        {
            (NwsWeatherHazardKind.TORNADO, NwsAlertTier.WATCH) =>
                $"NWS {wfo} TORNADO WATCH (SPC): {cwa}. Valid {window}. Synoptic baroclinic zone, strong deep-layer vertical shear, veering winds, and nocturnal LLJ favor Deep Moist Convection (DMC) and cyclic supercells with rotating mesocyclones. Damaging gusts {gustMps} m/s and tornadoes possible. Monitor AWIPS/SCADA feeds.",

            (NwsWeatherHazardKind.TORNADO, NwsAlertTier.ADVISORY) =>
                $"NWS {wfo} TORNADO ADVISORY (AWIPS): {cwa}. Valid {window}. Loaded gun sounding with weakening cap near triple point boundary; mesocyclogenesis and HP supercells expected within 24h. NEXRAD watch for BWER, hook echo, and rear flank downdraft (RFD) gusts to {gustMps} m/s. Defer crane lifts and verify pitch reserves.",

            (NwsWeatherHazardKind.TORNADO, NwsAlertTier.WARNING) =>
                $"NWS {wfo} TORNADO WARNING (WSR-88D): {cwa} NOW! Doppler radar confirms hook echo, Tornadic Vortex Signature (TVS), and Tornado Debris Signature (TDS) debris ball entering sector. Destructive RFD gusts {gustMps} m/s and large hail. THIS IS A PARTICULARLY DANGEROUS SITUATION. Shelter personnel immediately.",

            (NwsWeatherHazardKind.HURRICANE_NOR_EASTER, NwsAlertTier.WATCH) =>
                $"NWS {wfo} HURRICANE/COASTAL STORM WATCH (NHC): {cwa}. Valid {window}. Deep synoptic scale baroclinic zone and frontogenesis steering intense cyclone toward coastal sector. Sustained winds {windMps} m/s, gusts {gustMps} m/s, heavy rain {precipTxt}, and Special Marine Warning potential. Prepare offshore/coastal assets.",

            (NwsWeatherHazardKind.HURRICANE_NOR_EASTER, NwsAlertTier.ADVISORY) =>
                $"NWS {wfo} COASTAL STORM ADVISORY (NHC/WFO): {cwa}. Valid {window}. Outer inflow bands and anafront rain shield arriving within 24h with backing winds, gusts {gustMps} m/s, precip {precipTxt}, and Flash Flood Guidance (FFG) risk. Suspend CTV marine transfers and heavy lifts ahead of core arrival.",

            (NwsWeatherHazardKind.HURRICANE_NOR_EASTER, NwsAlertTier.WARNING) =>
                $"NWS {wfo} HURRICANE & SPECIAL MARINE WARNING (WSR-88D): {cwa} NOW! Comma echo and intense eyewall forcing over site with sustained winds {windMps} m/s, destructive gusts {gustMps} m/s, and torrential rain {precipTxt}. Extreme marine surge and cut-out hazard active. Hold all field/marine crews.",

            (NwsWeatherHazardKind.SEVERE_THUNDERSTORM, NwsAlertTier.WATCH) =>
                $"NWS {wfo} SEVERE THUNDERSTORM WATCH (SPC): {cwa}. Valid {window}. Strong vertical wind shear and boundary forcing favor Mesoscale Convective System (MCS), QLCS squall line, and derecho development across sector. Damaging straight-line gusts {gustMps} m/s, hail >1 in, and frequent cloud-to-ground lightning possible.",

            (NwsWeatherHazardKind.SEVERE_THUNDERSTORM, NwsAlertTier.ADVISORY) =>
                $"NWS {wfo} SEVERE THUNDERSTORM ADVISORY (AWIPS): {cwa}. Valid {window}. Organizing QLCS with bow echo, Line Echo Wave Pattern (LEWP), and Mid-Altitude Radial Convergence (MARC) tracking into sector within 24h. Expect downburst gusts {gustMps} m/s, hail growth zone activity, and rain {precipTxt}.",

            (NwsWeatherHazardKind.SEVERE_THUNDERSTORM, NwsAlertTier.WARNING) =>
                $"NWS {wfo} SEVERE THUNDERSTORM WARNING (WSR-88D): {cwa} NOW! Bow echo with Rear Inflow Jet (RIJ) and sharp gust front crossing site. Three-Body Scatter Spike (TBSS) confirms severe hail; macroburst gusts {gustMps} m/s and rain {precipTxt} active. Suspend outdoor work and verify LPS/pitch protection.",

            (NwsWeatherHazardKind.WINTER_BLIZZARD_ICE, NwsAlertTier.WATCH) =>
                $"NWS {wfo} WINTER STORM/ICE WATCH: {cwa}. Valid {window}. Strong anafront and baroclinic zone forcing over shallow sub-freezing cold pool ({estTempC:F1}C). Supercooled water aloft favors freezing rain, graupel, and blizzard gusts {gustMps} m/s. Inspect blade anti-icing heaters and site access plans.",

            (NwsWeatherHazardKind.WINTER_BLIZZARD_ICE, NwsAlertTier.ADVISORY) =>
                $"NWS {wfo} WINTER WEATHER ADVISORY (MRMS): {cwa}. Valid {window}. Melting layer above freezing surface cold pool ({estTempC:F1}C) confirming supercooled liquid water glaze and freezing rain ({precipTxt}) within 24h. Gusts {gustMps} m/s. Pre-stage blade heaters and prepare ice-throw safety exclusion.",

            (NwsWeatherHazardKind.WINTER_BLIZZARD_ICE, NwsAlertTier.WARNING) =>
                $"NWS {wfo} BLIZZARD & ICE STORM WARNING (AWIPS): {cwa} NOW! Heavy freezing rain/graupel ({precipTxt}, {estTempC:F1}C) and sustained winds {windMps} m/s (gusts {gustMps} m/s) impacting site. Severe rotor glaze accretion and ice-throw hazard active. Suspend crane lifts and restrict pad travel.",

            (NwsWeatherHazardKind.EXCESSIVE_HEAT_WAVE, NwsAlertTier.WATCH) =>
                $"NWS {wfo} EXCESSIVE HEAT WATCH: {cwa}. Valid {window}. Persistent synoptic scale ridge and strong capping inversion (cap) suppressing deep convection across sector. Deep Atmospheric Boundary Layer (ABL) heating pushing ambient temps to {estTempC:F1}C; reduced air density and cooling derate risk.",

            (NwsWeatherHazardKind.EXCESSIVE_HEAT_WAVE, NwsAlertTier.ADVISORY) =>
                $"NWS {wfo} HEAT ADVISORY (WFO): {cwa}. Valid {window}. Intense mixed layer (ML) subsidence locking over sector within 24h. Forecast peak {estTempC:F1}C, RH {entry.HumidityPct:F0}%. Verify substation transformer top-oil cooling, BESS HVAC chillers, and nacelle intake filters before peak load.",

            (NwsWeatherHazardKind.EXCESSIVE_HEAT_WAVE, NwsAlertTier.WARNING) =>
                $"NWS {wfo} EXCESSIVE HEAT WARNING: {cwa} NOW! Extreme ABL thermal dome active ({estTempC:F1}C, RH {entry.HumidityPct:F0}%). Elevated crew heat-stress risk, low air density, and accelerated gearbox, converter, BESS rack, and main XFMR thermal loading. Monitor thermal sensors closely.",

            (NwsWeatherHazardKind.HABOOB_DUST_STORM, NwsAlertTier.WATCH) =>
                $"NWS {wfo} DUST STORM WATCH: {cwa}. Valid {window}. Deep desert mixed layer (ML) and dry microburst downdraft potential favor convective outflow boundary and haboob dust plume advancing into sector. Gusts to {gustMps} m/s and sharp visibility drop possible.",

            (NwsWeatherHazardKind.HABOOB_DUST_STORM, NwsAlertTier.ADVISORY) =>
                $"NWS {wfo} BLOWING DUST ADVISORY (AWIPS): {cwa}. Valid {window}. Convective gust front and outflow boundary lofting dense dust plume and dust whirl activity toward site within 24h. Gusts {gustMps} m/s expected; prepare nacelle HVAC Smoke Recirculation to curb rapid intake filter fouling.",

            (NwsWeatherHazardKind.HABOOB_DUST_STORM, NwsAlertTier.WARNING) =>
                $"NWS {wfo} DUST STORM WARNING (NEXRAD): {cwa} NOW! Wall of dense haboob dust plume along sharp outflow boundary striking site with gusts {gustMps} m/s and near-zero visibility. Heavy particulate filter fouling active; engage nacelle HVAC recirculation and halt non-emergency road transit.",

            (NwsWeatherHazardKind.FLASH_FLOOD, NwsAlertTier.WATCH) =>
                $"NWS {wfo} FLASH FLOOD WATCH (RFC): {cwa}. Valid {window}. Slow-moving Mesoscale Convective Complex (MCC) with high precipitation efficiency threatens Flash Flood Guidance (FFG) across sector. Training rain echoes and limited soil infiltration capacity risk culvert washouts.",

            (NwsWeatherHazardKind.FLASH_FLOOD, NwsAlertTier.ADVISORY) =>
                $"NWS {wfo} FLOOD ADVISORY (RFC/MRMS): {cwa}. Valid {window}. Dual-pol KDP column and training echoes approaching within 24h with rainfall {precipTxt} exceeding infiltration rate. Rapid basin lag runoff may flood low access culverts and burn scar drainages; stage civil crews.",

            (NwsWeatherHazardKind.FLASH_FLOOD, NwsAlertTier.WARNING) =>
                $"NWS {wfo} FLASH FLOOD WARNING (RFC/WSR-88D): {cwa} NOW! Training HP supercell/MCC echoes dumping {precipTxt} over site! Rapid runoff exceeding Flash Flood Guidance; culvert overflow and access road washout imminent. Keep crews clear of flooded drainages.",

            (NwsWeatherHazardKind.WILDFIRE_SMOKE_RED_FLAG, NwsAlertTier.WATCH) =>
                $"NWS {wfo} FIRE WEATHER WATCH (SPC): {cwa}. Valid {window}. Deep dry mixed layer (ML), critically low RH ({entry.HumidityPct:F0}%), and gusty veering winds ({gustMps} m/s) create extreme fire weather and regional wildfire smoke plume transport near burn scar zones.",

            (NwsWeatherHazardKind.WILDFIRE_SMOKE_RED_FLAG, NwsAlertTier.ADVISORY) =>
                $"NWS {wfo} RED FLAG & SMOKE ADVISORY: {cwa}. Valid {window}. Dry ABL boundary and gusts {gustMps} m/s pushing dense wildfire smoke plume into sector within 24h (RH {entry.HumidityPct:F0}%). Prepare nacelle HVAC Smoke Recirculation and monitor perimeter thermal/air-quality sensors.",

            (NwsWeatherHazardKind.WILDFIRE_SMOKE_RED_FLAG, NwsAlertTier.WARNING) =>
                $"NWS {wfo} RED FLAG & WILDFIRE WARNING: {cwa} NOW! Critical fire weather and heavy wildfire smoke plume over site with gusts {gustMps} m/s and RH {entry.HumidityPct:F0}%. Rapid intake fouling and perimeter fire hazard active; engage HVAC recirculation and monitor thermal alerts.",

            (NwsWeatherHazardKind.HIGH_WIND_GALE, NwsAlertTier.WATCH) =>
                $"NWS {wfo} HIGH WIND WATCH: {cwa}. Valid {window}. Tightening synoptic scale baroclinic zone and Low-Level Jet (LLJ) momentum transfer favor sustained gale winds {windMps} m/s (gusts {gustMps} m/s) across sector. Plan crane lifts and blade feathering profiles accordingly.",

            (NwsWeatherHazardKind.HIGH_WIND_GALE, NwsAlertTier.ADVISORY) =>
                $"NWS {wfo} WIND ADVISORY (AWIPS): {cwa}. Valid {window}. Strong katafront pressure gradient and vertical wind shear entering sector within 24h. Sustained winds {windMps} m/s, gusts {gustMps} m/s. Expect crane wind-holds and high-wind cut-out exposure on leading-edge units.",

            (NwsWeatherHazardKind.HIGH_WIND_GALE, NwsAlertTier.WARNING) =>
                $"NWS {wfo} HIGH WIND WARNING: {cwa} NOW! Severe synoptic wind corridor and LLJ downward mixing active across site! Sustained {windMps} m/s, damaging gusts {gustMps} m/s. Heavy crane lifts suspended; verify pitch backup reserves and fleet feathering posture.",

            _ =>
                $"NWS {wfo} WEATHER {tier}: {cwa}. Valid {window}. Winds {windMps} m/s (gusts {gustMps} m/s), precip {precipTxt}, temp {estTempC:F1}C."
        };

        return Enforce360Chars(raw);
    }

    /// <summary>
    /// Formats a standardized <= 360-character Local Weather Bureau (NWS WFO) 72-Hour Site Forecast
    /// briefing revealing ONLY the next 72 hours of the internal 7-day weather queue.
    /// </summary>
    public static string Format72HourBureauForecast(
        string? mapId,
        long currentTick,
        int currentDay,
        int currentMinuteOfDay,
        double baselineWindMps,
        double baselineTempC,
        double baselineHumidityPct,
        double baselineCloudPct,
        IReadOnlyList<ScheduledWeatherQueueEntry> queue)
    {
        var (wfo, _, _) = ResolveWfo(mapId);
        long horizonEnd = currentTick + 4320L;
        var upcoming = queue
            .Where(e => e.EndTick > currentTick && e.StartTick <= horizonEnd)
            .OrderBy(e => e.StartTick)
            .ToList();

        var daySummaries = new List<string>(3);
        for (int d = 0; d < 3; d++)
        {
            long winStart = currentTick + (d * 1440L);
            long winEnd = winStart + 1440L;
            var dayItems = upcoming.Where(e => e.StartTick < winEnd && e.EndTick > winStart).ToList();

            double wMps = dayItems.Count > 0 ? dayItems.Max(e => e.PeakWindMps) : Math.Round(baselineWindMps, 1);
            double tC = dayItems.Count > 0 ? baselineTempC + dayItems.Average(e => e.TempDeltaC) : baselineTempC;
            double rh = dayItems.Count > 0 ? dayItems.Max(e => e.HumidityPct) : baselineHumidityPct;
            double cld = dayItems.Count > 0 ? dayItems.Max(e => e.CloudCoverPct) : baselineCloudPct;
            string sky = FormatSkyCoverCode(cld);
            daySummaries.Add($"D{currentDay + d}:{sky} {wMps:F0}m/s {tC:F0}C RH{rh:F0}%");
        }

        var notable = upcoming
            .Where(e => e.HazardKind != NwsWeatherHazardKind.CLEAR_SYNOPTIC_WINDOW)
            .Take(2)
            .Select(e =>
            {
                string eta = FormatTickClock(currentTick, currentDay, currentMinuteOfDay, Math.Max(currentTick, e.StartTick));
                string tag = e.HazardKind switch
                {
                    NwsWeatherHazardKind.TORNADO => "TORNADO/SUPERCELL",
                    NwsWeatherHazardKind.HURRICANE_NOR_EASTER => "COASTAL CYCLONE",
                    NwsWeatherHazardKind.SEVERE_THUNDERSTORM => "SEVERE T-STORM/QLCS",
                    NwsWeatherHazardKind.WINTER_BLIZZARD_ICE => "ICE/BLIZZARD",
                    NwsWeatherHazardKind.EXCESSIVE_HEAT_WAVE => "HEAT WAVE",
                    NwsWeatherHazardKind.HABOOB_DUST_STORM => "HABOOB DUST",
                    NwsWeatherHazardKind.FLASH_FLOOD => "FLASH FLOOD/MCC",
                    NwsWeatherHazardKind.WILDFIRE_SMOKE_RED_FLAG => "RED FLAG/SMOKE",
                    NwsWeatherHazardKind.HIGH_WIND_GALE => "GALE/LLJ",
                    NwsWeatherHazardKind.RAIN_FRONT => "ANAFRONT RAIN",
                    _ => "FRONT"
                };
                return $"{tag}({eta}, G{e.PeakGustMps:F0}m/s)";
            })
            .ToList();

        string outlook = notable.Count > 0
            ? $"SYSTEMS: {string.Join("; ", notable)}."
            : "SYNOPTIC: Stable ABL; no severe boundaries or deep moist convection in 72h CWA window.";

        string raw = $"NWS {wfo} 72-HR BRIEFING: {string.Join(" | ", daySummaries)}. {outlook}";
        return Enforce360Chars(raw);
    }

    public static string Enforce360Chars(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        string normalized = text.Replace("\r", " ").Replace("\n", " ").Trim();
        if (normalized.Length <= MaxBulletinLength) return normalized;
        int cut = normalized.LastIndexOf(' ', MaxBulletinLength - 3);
        if (cut < MaxBulletinLength - 45) cut = MaxBulletinLength - 3;
        return normalized[..cut].TrimEnd('.', ',', ';', ' ') + "...";
    }

    private static string FormatValidWindow(long currentTick, int currentDay, int currentMinuteOfDay, long startTick, long endTick)
    {
        string start = FormatTickClock(currentTick, currentDay, currentMinuteOfDay, startTick);
        string end = FormatTickClock(currentTick, currentDay, currentMinuteOfDay, endTick);
        return $"{start}-{end}";
    }

    private static string FormatTickClock(long currentTick, int currentDay, int currentMinuteOfDay, long targetTick)
    {
        long deltaMin = Math.Max(0, targetTick - currentTick);
        long totalMin = currentMinuteOfDay + deltaMin;
        long day = currentDay + (totalMin / 1440L);
        int clockMin = (int)(totalMin % 1440L);
        return string.Create(CultureInfo.InvariantCulture, $"D{day} {clockMin / 60:D2}:{clockMin % 60:D2}Z");
    }
}
