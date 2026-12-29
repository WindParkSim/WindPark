using WindPark.Contracts.Common;

namespace WindPark.Contracts.Domains;

/// <summary>
/// Stack-allocated evaluation context for site-wide Weather &amp; Physical Security descriptors (zero heap allocation).
/// </summary>
public readonly record struct WeatherSensorContext(
    SiteSecurityState Security,
    bool IsOffshore);

/// <summary>
/// Shared canonical mapper from <see cref="SecuritySensorStatus"/> to contract severity, SCADA status label,
/// and numeric state value. Reused across Site Perimeter, Substation/BESS, and Turbine PACS descriptors.
/// </summary>
public static class SecuritySensorStatusMapper
{
    public static (SensorThresholdSeverity Severity, string Label, double Numeric) Map(SecuritySensorStatus status) => status switch
    {
        SecuritySensorStatus.SECURE => (SensorThresholdSeverity.ONLINE, "SECURE", 0.0),
        SecuritySensorStatus.ARMED => (SensorThresholdSeverity.ONLINE, "ARMED", 0.0),
        SecuritySensorStatus.ACCESS_GRANTED => (SensorThresholdSeverity.ONLINE, "ACCESS GRANTED", 0.0),
        SecuritySensorStatus.BYPASSED => (SensorThresholdSeverity.WARNING, "BYPASSED", 1.0),
        SecuritySensorStatus.MOTION_ALERT => (SensorThresholdSeverity.WARNING, "MOTION ALERT", 1.0),
        SecuritySensorStatus.DOOR_HELD_OPEN => (SensorThresholdSeverity.WARNING, "DOOR HELD OPEN", 1.0),
        SecuritySensorStatus.DOOR_FORCED => (SensorThresholdSeverity.CRITICAL, "DOOR FORCED", 2.0),
        SecuritySensorStatus.TAMPER => (SensorThresholdSeverity.CRITICAL, "TAMPER", 2.0),
        SecuritySensorStatus.COMMS_LOSS => (SensorThresholdSeverity.COMMS_LOSS, "COMMS LOSS", 2.0),
        _ => (SensorThresholdSeverity.ONLINE, "ARMED", 0.0)
    };
}

/// <summary>
/// Single-source declarative registry for all 26 site-wide Weather, Meteorological, Wildlife, Civil Flood,
/// Physical Security (PIDS/PACS/Radar/Seismic/Biometric/Glass-Break), and Core OT-IDS sensors.
/// </summary>
public static class WeatherAndSecuritySensorDescriptors
{
    private const double WindShearExponent = 0.14;
    private static readonly double LowerAnemometerShearFactor = Math.Pow(40.0 / 90.0, WindShearExponent);

    public const double HighWindAdvisoryMps = 14.0;
    public const double SevereWindGaleMps = 22.0;
    public const double GustWarningMps = 18.0;
    public const double GustCriticalMps = 26.0;
    public const double RainWarningMmph = 5.0;
    public const double RainCriticalMmph = 12.0;
    public const double CulvertFloodCriticalMmph = 18.0;
    public const double AmbientTempColdWarnC = -15.0;
    public const double AmbientTempHotWarnC = 35.0;
    public const double AmbientTempHotCritC = 45.0;
    public const double SmokePlumeWarnPct = 35.0;
    public const double SmokePlumeCritPct = 70.0;
    public const double DustStormWarnPct = 35.0;
    public const double DustStormCritPct = 70.0;
    public const double WildlifeActivityWarningPct = 55.0;
    public const double WildlifeActivityCriticalPct = 85.0;

    private static double ComputeBarometricHpa(WeatherSiteState wx) =>
        Math.Round(1013.25 - (wx.PrecipitationMmph * 0.9) - Math.Max(0.0, (wx.FreeStreamWindSpeedMps - 10.0) * 0.6), 1);

    private static double ReadSecurityNumeric(
        WeatherSensorContext ctx,
        string sensorId,
        bool bypassWhenOffshore,
        bool defaultSecure = false)
    {
        if (bypassWhenOffshore && ctx.IsOffshore)
        {
            return 0.0;
        }

        SecuritySensorStatus status = ctx.Security.ZoneStatuses.TryGetValue(sensorId, out var st)
            ? st
            : (defaultSecure ? SecuritySensorStatus.SECURE : SecuritySensorStatus.ARMED);
        return SecuritySensorStatusMapper.Map(status).Numeric;
    }

    private static SensorEvaluationResult EvaluateSiteSecurity(
        WeatherSensorContext ctx,
        string sensorId,
        bool bypassWhenOffshore,
        string detailTag,
        bool defaultSecure = false)
    {
        if (bypassWhenOffshore && ctx.IsOffshore)
        {
            return new SensorEvaluationResult(
                SensorThresholdSeverity.ONLINE,
                "BYPASSED",
                ValueDisplayOverride: "BYPASSED (Offshore Mode: N/A)");
        }

        SecuritySensorStatus status = ctx.Security.ZoneStatuses.TryGetValue(sensorId, out var st)
            ? st
            : (defaultSecure ? SecuritySensorStatus.SECURE : SecuritySensorStatus.ARMED);
        var (sev, lbl, _) = SecuritySensorStatusMapper.Map(status);
        return new SensorEvaluationResult(sev, lbl, ValueDisplayOverride: $"{lbl} ({detailTag})");
    }

    public static readonly SensorDescriptor<WeatherSiteState, WeatherSensorContext>[] All =
    [
        // --- SITE-WIDE WEATHER & METEOROLOGICAL MONITORS (14 SINGLE-VALUE SENSORS) ---
        new()
        {
            Key = WeatherSensorIds.Met1Anem90,
            HostEntityId = "MET-001",
            Category = "Weather",
            DisplayName = "Met Mast #1 Hub Wind Speed Anemometer",
            DefaultHealthPct = 92.0,
            ExpectedLifespanDays = 52,
            IsCriticalControlSensor = true,
            HighMechanicalStrain = true,
            Unit = "m/s",
            Thresholds = SensorThresholdSpec.Upper(HighWindAdvisoryMps, SevereWindGaleMps),
            StrainDescription = "Exposed 90m Ultrasonic Wind Speed Sensor (~50d short service life)",
            RecommendedServiceIntervalDays = 120,
            ComponentKey = "site-wind",
            ControllerModuleId = WeatherControllerIds.Met1Rtu,
            OwnerEngine = EngineId.WEATHER_SITE,
            BaseLatencyMs = 860,
            JitterLatencyMs = 120,
            NumericFormat = "F1",
            DisplayUnitSuffix = " m/s",
            ReadValue = static (wx, _) => wx.FreeStreamWindSpeedMps,
            OemAlerts =
            [
                new("WX-202", AlarmSeverity.WARNING, "High Wind", $">= {HighWindAdvisoryMps:F1} m/s", "High-wind advisory. Crane mobilization limit exceeded.")
            ]
        },

        new()
        {
            Key = WeatherSensorIds.Met1Vane90,
            HostEntityId = "MET-001",
            Category = "Weather",
            DisplayName = "Met Mast #1 Hub Wind Direction Vane",
            DefaultHealthPct = 95.0,
            ExpectedLifespanDays = 85,
            IsCriticalControlSensor = true,
            HighMechanicalStrain = true,
            Unit = "deg",
            Thresholds = SensorThresholdSpec.None,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(360.0, 360.0),
            StrainDescription = "Exposed 90m Potentiometric Wind Direction Vane (~85d service life)",
            RecommendedServiceIntervalDays = 120,
            ComponentKey = "site-wind",
            ControllerModuleId = WeatherControllerIds.Met1Rtu,
            OwnerEngine = EngineId.WEATHER_SITE,
            BaseLatencyMs = 870,
            JitterLatencyMs = 120,
            NumericFormat = "F0",
            DisplayUnitSuffix = "°",
            ReadValue = static (wx, _) => wx.WindDirectionDeg
        },

        new()
        {
            Key = WeatherSensorIds.Met1Anem40,
            HostEntityId = "MET-001",
            Category = "Weather",
            DisplayName = "Met Mast #1 Lower Wind Speed Anemometer",
            DefaultHealthPct = 95.0,
            ExpectedLifespanDays = 68,
            IsCriticalControlSensor = false,
            HighMechanicalStrain = true,
            Unit = "m/s",
            Thresholds = SensorThresholdSpec.Upper(HighWindAdvisoryMps, SevereWindGaleMps),
            StrainDescription = "Exposed 40m Lower Mast Anemometer (~65d service life)",
            RecommendedServiceIntervalDays = 120,
            ComponentKey = "site-wind",
            ControllerModuleId = WeatherControllerIds.Met1Rtu,
            OwnerEngine = EngineId.WEATHER_SITE,
            BaseLatencyMs = 910,
            JitterLatencyMs = 125,
            NumericFormat = "F1",
            DisplayUnitSuffix = " m/s",
            ReadValue = static (wx, _) => wx.FreeStreamWindSpeedMps * LowerAnemometerShearFactor,
            EvaluateStatus = static (wx, _, _) => wx.FreeStreamWindSpeedMps >= SevereWindGaleMps
                ? new SensorEvaluationResult(SensorThresholdSeverity.WARNING, "WARNING")
                : new SensorEvaluationResult(SensorThresholdSeverity.ONLINE, "ONLINE")
        },

        new()
        {
            Key = WeatherSensorIds.Met2Lidar,
            HostEntityId = "MET-002",
            Category = "Weather",
            DisplayName = "Site LiDAR Mean Wind Speed Profiler",
            DefaultHealthPct = 98.0,
            ExpectedLifespanDays = 225,
            IsCriticalControlSensor = false,
            HighMechanicalStrain = false,
            Unit = "m/s",
            Thresholds = SensorThresholdSpec.Upper(HighWindAdvisoryMps, SevereWindGaleMps),
            StrainDescription = "Optical Doppler Mean Wind Speed Profiler (~7–8 mo service life)",
            RecommendedServiceIntervalDays = 120,
            ComponentKey = "site-wind",
            ControllerModuleId = WeatherControllerIds.Met2Rtu,
            OwnerEngine = EngineId.WEATHER_SITE,
            BaseLatencyMs = 2_420,
            JitterLatencyMs = 380,
            NumericFormat = "F1",
            DisplayUnitSuffix = " m/s",
            ReadValue = static (wx, _) => wx.FreeStreamWindSpeedMps,
            OemAlerts =
            [
                new("WX-401", AlarmSeverity.CRITICAL, "Severe Gale", $">= {SevereWindGaleMps:F1} m/s", "Severe wind gale. Approaching turbine high-wind cut-out.")
            ]
        },

        new()
        {
            Key = WeatherSensorIds.Met2Gust,
            HostEntityId = "MET-002",
            Category = "Weather",
            DisplayName = "Site LiDAR Peak Wind Gust Sensor",
            DefaultHealthPct = 98.0,
            ExpectedLifespanDays = 225,
            IsCriticalControlSensor = false,
            HighMechanicalStrain = false,
            Unit = "m/s",
            Thresholds = SensorThresholdSpec.Upper(GustWarningMps, GustCriticalMps),
            StrainDescription = "High-Rate Optical Doppler Peak Gust Channel (~7–8 mo service life)",
            RecommendedServiceIntervalDays = 120,
            ComponentKey = "site-wind",
            ControllerModuleId = WeatherControllerIds.Met2Rtu,
            OwnerEngine = EngineId.WEATHER_SITE,
            BaseLatencyMs = 2_450,
            JitterLatencyMs = 380,
            NumericFormat = "F1",
            DisplayUnitSuffix = " m/s",
            ReadValue = static (wx, _) => wx.GustWindSpeedMps
        },

        new()
        {
            Key = WeatherSensorIds.Met1Temp,
            HostEntityId = "MET-001",
            Category = "Weather",
            DisplayName = "Site Ambient Air Temperature Probe",
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 280,
            IsCriticalControlSensor = false,
            HighMechanicalStrain = false,
            Unit = "°C",
            Thresholds = SensorThresholdSpec.Band(
                warningLow: AmbientTempColdWarnC,
                warningHigh: AmbientTempHotWarnC,
                criticalLow: -100.0,
                criticalHigh: AmbientTempHotCritC,
                hasLowerCritical: false),
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(AmbientTempHotWarnC, AmbientTempHotCritC),
            StrainDescription = "Aspirated Meteorological Platinum RTD (~9 mo service life)",
            RecommendedServiceIntervalDays = 180,
            ComponentKey = "site-atmo",
            ControllerModuleId = WeatherControllerIds.Met1Rtu,
            OwnerEngine = EngineId.WEATHER_SITE,
            BaseLatencyMs = 4_180,
            JitterLatencyMs = 540,
            NumericFormat = "F1",
            DisplayUnitSuffix = " °C",
            ReadValue = static (wx, _) => wx.AmbientTempC,
            OemAlerts =
            [
                new("WX-204", AlarmSeverity.WARNING, "Heat Wave Warn", $">= {AmbientTempHotWarnC:F1} °C", "Site ambient heat wave advisory. Fleet thermal derating possible."),
                new("WX-404", AlarmSeverity.CRITICAL, "Extreme Heat", $">= {AmbientTempHotCritC:F1} °C", "Extreme ambient heat wave. Severe thermal derating active."),
                new("WX-205", AlarmSeverity.WARNING, "Extreme Cold", $"<= {AmbientTempColdWarnC:F1} °C", "Site extreme cold advisory. Cold-weather icing and lube stress elevated.")
            ]
        },

        new()
        {
            Key = WeatherSensorIds.Met1Smoke,
            HostEntityId = "MET-001",
            Category = "Weather",
            DisplayName = "Met Mast Optical Smoke Sensor",
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 240,
            IsCriticalControlSensor = false,
            HighMechanicalStrain = false,
            Unit = "%",
            Thresholds = SensorThresholdSpec.Upper(SmokePlumeWarnPct, SmokePlumeCritPct),
            StrainDescription = "Aspirated Optical Smoke Particulate Scattering Sensor (~8 mo service life)",
            RecommendedServiceIntervalDays = 180,
            ComponentKey = "site-atmo",
            ControllerModuleId = WeatherControllerIds.Met1Rtu,
            OwnerEngine = EngineId.WEATHER_SITE,
            BaseLatencyMs = 4_200,
            JitterLatencyMs = 520,
            NumericFormat = "F0",
            DisplayUnitSuffix = "%",
            ReadValue = static (wx, _) => Math.Round(wx.SmokePlumeDensityRatio * 100.0, 1),
            OemAlerts =
            [
                new("WX-209", AlarmSeverity.WARNING, "Smoke Plume", $">= {SmokePlumeWarnPct:F0}%", "Regional wildfire heavy smoke plume detected over site.")
            ]
        },

        new()
        {
            Key = WeatherSensorIds.Met1Dust,
            HostEntityId = "MET-001",
            Category = "Weather",
            DisplayName = "Met Mast Airborne Dust Sensor",
            DefaultHealthPct = 98.0,
            ExpectedLifespanDays = 210,
            IsCriticalControlSensor = false,
            HighMechanicalStrain = true,
            Unit = "%",
            Thresholds = SensorThresholdSpec.Upper(DustStormWarnPct, DustStormCritPct),
            StrainDescription = "Optical Airborne Particulate Dust Concentration Sensor (~7 mo service life)",
            RecommendedServiceIntervalDays = 180,
            ComponentKey = "site-atmo",
            ControllerModuleId = WeatherControllerIds.Met1Rtu,
            OwnerEngine = EngineId.WEATHER_SITE,
            BaseLatencyMs = 4_210,
            JitterLatencyMs = 520,
            NumericFormat = "F0",
            DisplayUnitSuffix = "%",
            ReadValue = static (wx, _) => Math.Round(wx.DustStormIntensityRatio * 100.0, 1),
            OemAlerts =
            [
                new("WX-208", AlarmSeverity.WARNING, "Dust Storm", $">= {DustStormWarnPct:F0}%", "Airborne dust storm particulate warning active. Reduced visibility.")
            ]
        },

        new()
        {
            Key = WeatherSensorIds.Met1Baro,
            HostEntityId = "MET-001",
            Category = "Weather",
            DisplayName = "Site Barometric Pressure Sensor",
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 320,
            IsCriticalControlSensor = false,
            HighMechanicalStrain = false,
            Unit = "hPa",
            Thresholds = SensorThresholdSpec.Lower(985.0, 965.0),
            StrainDescription = "Silicon-Diaphragm Barometric Pressure Transducer (~10–11 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "site-atmo",
            ControllerModuleId = WeatherControllerIds.Met1Rtu,
            OwnerEngine = EngineId.WEATHER_SITE,
            BaseLatencyMs = 4_220,
            JitterLatencyMs = 520,
            NumericFormat = "F1",
            DisplayUnitSuffix = " hPa",
            ReadValue = static (wx, _) => ComputeBarometricHpa(wx)
        },

        new()
        {
            Key = WeatherSensorIds.Met1Humid,
            HostEntityId = "MET-001",
            Category = "Weather",
            DisplayName = "Site Relative Humidity Hygrometer",
            DefaultHealthPct = 98.0,
            ExpectedLifespanDays = 240,
            IsCriticalControlSensor = false,
            HighMechanicalStrain = false,
            Unit = "%",
            Thresholds = SensorThresholdSpec.Upper(88.0, 96.0),
            StrainDescription = "Aspirated Capacitive Relative Humidity Hygrometer (~8 mo service life)",
            RecommendedServiceIntervalDays = 180,
            ComponentKey = "site-atmo",
            ControllerModuleId = WeatherControllerIds.Met1Rtu,
            OwnerEngine = EngineId.WEATHER_SITE,
            BaseLatencyMs = 4_260,
            JitterLatencyMs = 520,
            NumericFormat = "F0",
            DisplayUnitSuffix = "%",
            ReadValue = static (wx, _) => wx.RelativeHumidityPct
        },

        new()
        {
            Key = WeatherSensorIds.Met1Dens,
            HostEntityId = "MET-001",
            Category = "Weather",
            DisplayName = "Site Air Density Transmitter",
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 300,
            IsCriticalControlSensor = false,
            HighMechanicalStrain = false,
            Unit = "kg/m³",
            Thresholds = SensorThresholdSpec.Lower(1.05, 0.95),
            StrainDescription = "Met-Tower Air Density Telemetry Channel (~10 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "site-atmo",
            ControllerModuleId = WeatherControllerIds.Met1Rtu,
            OwnerEngine = EngineId.WEATHER_SITE,
            BaseLatencyMs = 4_300,
            JitterLatencyMs = 520,
            NumericFormat = "F3",
            DisplayUnitSuffix = " kg/m³",
            ReadValue = static (wx, _) => wx.AirDensityKgM3
        },

        new()
        {
            Key = WeatherSensorIds.Met1AvianRdr,
            HostEntityId = "MET-001",
            Category = "Weather",
            DisplayName = "Avian Surveillance Radar",
            DefaultHealthPct = 98.0,
            ExpectedLifespanDays = 240,
            IsCriticalControlSensor = false,
            HighMechanicalStrain = false,
            Unit = "% density",
            Thresholds = SensorThresholdSpec.Upper(WildlifeActivityWarningPct, WildlifeActivityCriticalPct),
            StrainDescription = "X-Band Vertical & Horizontal Avian Migration Radar (~8 mo service life)",
            RecommendedServiceIntervalDays = 180,
            ComponentKey = "site-atmo",
            ControllerModuleId = WeatherControllerIds.Met1Rtu,
            OwnerEngine = EngineId.WEATHER_SITE,
            BaseLatencyMs = 2_850,
            JitterLatencyMs = 320,
            NumericFormat = "F0",
            DisplayUnitSuffix = "%",
            ReadValue = static (wx, _) => Math.Round(wx.AvianFlockActivityRatio * 100.0, 1),
            EvaluateStatus = static (wx, _, pct) =>
            {
                var sev = pct >= WildlifeActivityCriticalPct
                    ? SensorThresholdSeverity.CRITICAL
                    : (pct >= WildlifeActivityWarningPct ? SensorThresholdSeverity.WARNING : SensorThresholdSeverity.ONLINE);
                string lbl = wx.WildlifeCurtailmentActive && pct >= WildlifeActivityWarningPct
                    ? "CURTAILING"
                    : SensorDescriptor<WeatherSiteState, WeatherSensorContext>.FormatDefaultStatusLabel(sev);
                return new SensorEvaluationResult(sev, lbl);
            },
            OemAlerts =
            [
                new("WILD-201", AlarmSeverity.WARNING, "Avian Activity", $">= {WildlifeActivityWarningPct:F0}%", "High migratory raptor / seabird flock activity in rotor corridor")
            ]
        },

        new()
        {
            Key = WeatherSensorIds.Met1BatDet,
            HostEntityId = "MET-001",
            Category = "Weather",
            DisplayName = "Ultrasonic Acoustic Bat Detector",
            DefaultHealthPct = 97.5,
            ExpectedLifespanDays = 210,
            IsCriticalControlSensor = false,
            HighMechanicalStrain = false,
            Unit = "% activity",
            Thresholds = SensorThresholdSpec.Upper(WildlifeActivityWarningPct, WildlifeActivityCriticalPct),
            StrainDescription = "Nacelle-Height Ultrasonic Echolocation Microphone Array (~7 mo service life)",
            RecommendedServiceIntervalDays = 180,
            ComponentKey = "site-atmo",
            ControllerModuleId = WeatherControllerIds.Met1Rtu,
            OwnerEngine = EngineId.WEATHER_SITE,
            BaseLatencyMs = 3_120,
            JitterLatencyMs = 360,
            NumericFormat = "F0",
            DisplayUnitSuffix = "%",
            ReadValue = static (wx, _) => Math.Round(wx.BatActivityRatio * 100.0, 1),
            EvaluateStatus = static (wx, _, pct) =>
            {
                var sev = pct >= WildlifeActivityCriticalPct
                    ? SensorThresholdSeverity.CRITICAL
                    : (pct >= WildlifeActivityWarningPct ? SensorThresholdSeverity.WARNING : SensorThresholdSeverity.ONLINE);
                string lbl = wx.WildlifeCurtailmentActive && pct >= WildlifeActivityWarningPct
                    ? "CURTAILING"
                    : SensorDescriptor<WeatherSiteState, WeatherSensorContext>.FormatDefaultStatusLabel(sev);
                return new SensorEvaluationResult(sev, lbl);
            },
            OemAlerts =
            [
                new("WILD-202", AlarmSeverity.WARNING, "Bat Activity", $">= {WildlifeActivityWarningPct:F0}%", "High warm calm-evening ultrasonic bat activity in rotor corridor")
            ]
        },

        new()
        {
            Key = WeatherSensorIds.Met2Ice,
            HostEntityId = "MET-002",
            Category = "Weather",
            DisplayName = "Ultrasonic Rime-Ice Detector",
            DefaultHealthPct = 96.0,
            ExpectedLifespanDays = 145,
            IsCriticalControlSensor = false,
            HighMechanicalStrain = true,
            Unit = "% risk",
            Thresholds = SensorThresholdSpec.Upper(30.0, 70.0),
            StrainDescription = "Heated Exposed Vibrating Probe (~5 mo service life)",
            RecommendedServiceIntervalDays = 120,
            ComponentKey = "site-atmo",
            ControllerModuleId = WeatherControllerIds.Met2Rtu,
            OwnerEngine = EngineId.WEATHER_SITE,
            BaseLatencyMs = 5_750,
            JitterLatencyMs = 650,
            NumericFormat = "F0",
            DisplayUnitSuffix = "%",
            ReadValue = static (wx, _) => wx.AmbientTempC <= 0.0 && wx.PrecipitationMmph > 0.5 ? 65.0 : 0.0,
            EvaluateStatus = static (wx, _, _) => wx.AmbientTempC <= 0.0 && wx.PrecipitationMmph > 0.5
                ? new SensorEvaluationResult(SensorThresholdSeverity.WARNING, "ICING")
                : new SensorEvaluationResult(SensorThresholdSeverity.ONLINE, "ONLINE")
        },

        new()
        {
            Key = WeatherSensorIds.Met1Rain,
            HostEntityId = "MET-001",
            Category = "Weather",
            DisplayName = "Site Precipitation Rain Gauge",
            DefaultHealthPct = 97.0,
            ExpectedLifespanDays = 240,
            IsCriticalControlSensor = false,
            HighMechanicalStrain = false,
            Unit = "mm/h",
            Thresholds = SensorThresholdSpec.Upper(RainWarningMmph, RainCriticalMmph),
            StrainDescription = "Mechanical Tipping-Bucket Collector (~8 mo service life)",
            RecommendedServiceIntervalDays = 180,
            ComponentKey = "site-atmo",
            ControllerModuleId = WeatherControllerIds.Met1Rtu,
            OwnerEngine = EngineId.WEATHER_SITE,
            BaseLatencyMs = 12_400,
            JitterLatencyMs = 1_200,
            NumericFormat = "F1",
            DisplayUnitSuffix = " mm/h",
            ReadValue = static (wx, _) => wx.PrecipitationMmph,
            OemAlerts =
            [
                new("WX-102", AlarmSeverity.INFO, "Light Rain", ">= 0.8 mm/h", "Light rain detected on site"),
                new("WX-201", AlarmSeverity.WARNING, "Moderate Rain", $">= {RainWarningMmph:F1} mm/h", "Moderate rainfall active. Wet site road surfaces."),
                new("WX-402", AlarmSeverity.CRITICAL, "Severe Rain", $">= {RainCriticalMmph:F1} mm/h", "Severe rainfall alert. Heavy runoff and reduced road transit.")
            ]
        },

        new()
        {
            Key = WeatherSensorIds.Clv1Flood,
            HostEntityId = "CLV-001",
            Category = "Weather",
            DisplayName = "South Culvert Flood Water Depth Sensor",
            DefaultHealthPct = 97.0,
            ExpectedLifespanDays = 190,
            IsCriticalControlSensor = false,
            HighMechanicalStrain = false,
            Unit = "mm",
            Thresholds = SensorThresholdSpec.Upper(200.0, 350.0),
            StrainDescription = "Culvert Water-Depth Ultrasonic Level Sensor (~6 mo service life)",
            RecommendedServiceIntervalDays = 180,
            ComponentKey = "site-roads",
            ControllerModuleId = WeatherControllerIds.Clv1Rtu,
            OwnerEngine = EngineId.WEATHER_SITE,
            BaseLatencyMs = 14_850,
            JitterLatencyMs = 1_450,
            NumericFormat = "F0",
            DisplayUnitSuffix = " mm",
            ReadValue = static (wx, _) => Math.Round(wx.PrecipitationMmph * 22.0, 0),
            EvaluateStatus = static (wx, _, _) => wx.PrecipitationMmph >= CulvertFloodCriticalMmph
                ? new SensorEvaluationResult(SensorThresholdSeverity.CRITICAL, "FLOOD")
                : (wx.PrecipitationMmph >= RainCriticalMmph
                    ? new SensorEvaluationResult(SensorThresholdSeverity.WARNING, "WARNING")
                    : new SensorEvaluationResult(SensorThresholdSeverity.ONLINE, "ONLINE")),
            OemAlerts =
            [
                new("WX-403", AlarmSeverity.CRITICAL, "Culvert Flood", $">= {CulvertFloodCriticalMmph:F1} mm/h", "Extreme rainfall & south culvert flooding / road washout")
            ]
        },

        // --- SITE-WIDE PERIMETER SECURITY (12 SINGLE-CONTACT SENSORS) ---
        new()
        {
            Key = WeatherSensorIds.Fnc1Pids,
            HostEntityId = "FNC-001",
            Category = "Security",
            DisplayName = "West Fence Fiber-Optic PIDS Sensor",
            DefaultHealthPct = 97.5,
            ExpectedLifespanDays = 240,
            Unit = "STATE",
            Thresholds = SensorThresholdSpec.Discrete,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(1.0, 2.0),
            StrainDescription = "Fence-Mounted Fiber Vibration PIDS (West Boundary, -280m, 560m) (~8 mo service life)",
            RecommendedServiceIntervalDays = 180,
            ComponentKey = "perimeter-pids",
            ControllerModuleId = WeatherControllerIds.Fnc1PidsPnl,
            OwnerEngine = EngineId.WEATHER_SITE,
            BaseLatencyMs = 1_450,
            JitterLatencyMs = 210,
            ReadValue = static (_, ctx) => ReadSecurityNumeric(ctx, WeatherSensorIds.Fnc1Pids, bypassWhenOffshore: true),
            EvaluateStatus = static (_, ctx, _) => EvaluateSiteSecurity(ctx, WeatherSensorIds.Fnc1Pids, bypassWhenOffshore: true, "West Boundary"),
            OemAlerts =
            [
                new("SEC-201", AlarmSeverity.WARNING, "Motion / Fence Vib", "= 1", "West perimeter fence PIDS vibration or wildlife/wind motion alert"),
                new("SEC-401", AlarmSeverity.CRITICAL, "Fence Cut / Breach", "= 2", "West perimeter fence PIDS confirmed cut or physical breach")
            ]
        },

        new()
        {
            Key = WeatherSensorIds.Fnc1Radar,
            HostEntityId = "FNC-001",
            Category = "Security",
            DisplayName = "West Perimeter Surveillance Radar",
            DefaultHealthPct = 98.0,
            ExpectedLifespanDays = 270,
            Unit = "STATE",
            Thresholds = SensorThresholdSpec.Discrete,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(1.0, 2.0),
            StrainDescription = "Terrain-Penetrating Perimeter Doppler Radar (West Boundary, -280m, 560m) (~9 mo service life)",
            RecommendedServiceIntervalDays = 180,
            ComponentKey = "perimeter-pids",
            ControllerModuleId = WeatherControllerIds.Fnc1PidsPnl,
            OwnerEngine = EngineId.WEATHER_SITE,
            BaseLatencyMs = 1_120,
            JitterLatencyMs = 165,
            ReadValue = static (_, ctx) => ReadSecurityNumeric(ctx, WeatherSensorIds.Fnc1Radar, bypassWhenOffshore: true),
            EvaluateStatus = static (_, ctx, _) => EvaluateSiteSecurity(ctx, WeatherSensorIds.Fnc1Radar, bypassWhenOffshore: true, "West Ridge Radar"),
            OemAlerts =
            [
                new("SEC-213", AlarmSeverity.WARNING, "Radar Track", "= 1", "West perimeter surveillance radar detected moving track in obscured terrain"),
                new("SEC-413", AlarmSeverity.CRITICAL, "Confirmed Intruder", "= 2", "West perimeter surveillance radar confirmed sustained intrusion track")
            ]
        },

        new()
        {
            Key = WeatherSensorIds.Fnc1Seismic,
            HostEntityId = "FNC-001",
            Category = "Security",
            DisplayName = "West Fence Buried Seismic Array",
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 320,
            Unit = "STATE",
            Thresholds = SensorThresholdSpec.Discrete,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(1.0, 2.0),
            StrainDescription = "Buried 0.6m Geophone Tunneling Detector (West Boundary, -280m, 560m) (~10–11 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "perimeter-pids",
            ControllerModuleId = WeatherControllerIds.Fnc1PidsPnl,
            OwnerEngine = EngineId.WEATHER_SITE,
            BaseLatencyMs = 1_850,
            JitterLatencyMs = 240,
            ReadValue = static (_, ctx) => ReadSecurityNumeric(ctx, WeatherSensorIds.Fnc1Seismic, bypassWhenOffshore: true),
            EvaluateStatus = static (_, ctx, _) => EvaluateSiteSecurity(ctx, WeatherSensorIds.Fnc1Seismic, bypassWhenOffshore: true, "West Tunneling Array"),
            OemAlerts =
            [
                new("SEC-215", AlarmSeverity.WARNING, "Ground Vib", "= 1", "West fence buried seismic array detected footsteps or digging vibration"),
                new("SEC-415", AlarmSeverity.CRITICAL, "Tunneling Alert", "= 2", "West fence buried seismic array confirmed tunneling or sub-grade breach")
            ]
        },

        new()
        {
            Key = WeatherSensorIds.Fnc2Pids,
            HostEntityId = "FNC-002",
            Category = "Security",
            DisplayName = "East Fence Fiber-Optic PIDS Sensor",
            DefaultHealthPct = 97.5,
            ExpectedLifespanDays = 240,
            Unit = "STATE",
            Thresholds = SensorThresholdSpec.Discrete,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(1.0, 2.0),
            StrainDescription = "Fence-Mounted Fiber Vibration PIDS (East Boundary, 1640m, 600m) (~8 mo service life)",
            RecommendedServiceIntervalDays = 180,
            ComponentKey = "perimeter-pids",
            ControllerModuleId = WeatherControllerIds.Fnc2PidsPnl,
            OwnerEngine = EngineId.WEATHER_SITE,
            BaseLatencyMs = 1_520,
            JitterLatencyMs = 220,
            ReadValue = static (_, ctx) => ReadSecurityNumeric(ctx, WeatherSensorIds.Fnc2Pids, bypassWhenOffshore: true),
            EvaluateStatus = static (_, ctx, _) => EvaluateSiteSecurity(ctx, WeatherSensorIds.Fnc2Pids, bypassWhenOffshore: true, "East Boundary"),
            OemAlerts =
            [
                new("SEC-202", AlarmSeverity.WARNING, "Motion / Fence Vib", "= 1", "East perimeter fence PIDS vibration or wildlife/wind motion alert"),
                new("SEC-402", AlarmSeverity.CRITICAL, "Fence Cut / Breach", "= 2", "East perimeter fence PIDS confirmed cut or physical breach")
            ]
        },

        new()
        {
            Key = WeatherSensorIds.Fnc2Radar,
            HostEntityId = "FNC-002",
            Category = "Security",
            DisplayName = "East Perimeter Surveillance Radar",
            DefaultHealthPct = 98.0,
            ExpectedLifespanDays = 270,
            Unit = "STATE",
            Thresholds = SensorThresholdSpec.Discrete,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(1.0, 2.0),
            StrainDescription = "Terrain-Penetrating Perimeter Doppler Radar (East Boundary, 1640m, 600m) (~9 mo service life)",
            RecommendedServiceIntervalDays = 180,
            ComponentKey = "perimeter-pids",
            ControllerModuleId = WeatherControllerIds.Fnc2PidsPnl,
            OwnerEngine = EngineId.WEATHER_SITE,
            BaseLatencyMs = 1_180,
            JitterLatencyMs = 170,
            ReadValue = static (_, ctx) => ReadSecurityNumeric(ctx, WeatherSensorIds.Fnc2Radar, bypassWhenOffshore: true),
            EvaluateStatus = static (_, ctx, _) => EvaluateSiteSecurity(ctx, WeatherSensorIds.Fnc2Radar, bypassWhenOffshore: true, "East Treeline Radar"),
            OemAlerts =
            [
                new("SEC-214", AlarmSeverity.WARNING, "Radar Track", "= 1", "East perimeter surveillance radar detected moving track in obscured terrain"),
                new("SEC-414", AlarmSeverity.CRITICAL, "Confirmed Intruder", "= 2", "East perimeter surveillance radar confirmed sustained intrusion track")
            ]
        },

        new()
        {
            Key = WeatherSensorIds.Fnc2Seismic,
            HostEntityId = "FNC-002",
            Category = "Security",
            DisplayName = "East Fence Buried Seismic Array",
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 320,
            Unit = "STATE",
            Thresholds = SensorThresholdSpec.Discrete,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(1.0, 2.0),
            StrainDescription = "Buried 0.6m Geophone Tunneling Detector (East Boundary, 1640m, 600m) (~10–11 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "perimeter-pids",
            ControllerModuleId = WeatherControllerIds.Fnc2PidsPnl,
            OwnerEngine = EngineId.WEATHER_SITE,
            BaseLatencyMs = 1_910,
            JitterLatencyMs = 250,
            ReadValue = static (_, ctx) => ReadSecurityNumeric(ctx, WeatherSensorIds.Fnc2Seismic, bypassWhenOffshore: true),
            EvaluateStatus = static (_, ctx, _) => EvaluateSiteSecurity(ctx, WeatherSensorIds.Fnc2Seismic, bypassWhenOffshore: true, "East Tunneling Array"),
            OemAlerts =
            [
                new("SEC-216", AlarmSeverity.WARNING, "Ground Vib", "= 1", "East fence buried seismic array detected footsteps or digging vibration"),
                new("SEC-416", AlarmSeverity.CRITICAL, "Tunneling Alert", "= 2", "East fence buried seismic array confirmed tunneling or sub-grade breach")
            ]
        },

        new()
        {
            Key = WeatherSensorIds.Gat1Pacs,
            HostEntityId = "GAT-001",
            Category = "Security",
            DisplayName = "South Entry Gate Position Contact",
            DefaultHealthPct = 98.0,
            ExpectedLifespanDays = 280,
            Unit = "STATE",
            Thresholds = SensorThresholdSpec.Discrete,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(1.0, 2.0),
            StrainDescription = "Main Entry Gate Magnetic Position Contact (South Boundary, 520m, -340m) (~9 mo service life)",
            RecommendedServiceIntervalDays = 180,
            ComponentKey = "site-gates",
            ControllerModuleId = WeatherControllerIds.Gat1PacsPnl,
            OwnerEngine = EngineId.WEATHER_SITE,
            BaseLatencyMs = 310,
            JitterLatencyMs = 55,
            ReadValue = static (_, ctx) => ReadSecurityNumeric(ctx, WeatherSensorIds.Gat1Pacs, bypassWhenOffshore: true),
            EvaluateStatus = static (_, ctx, _) => EvaluateSiteSecurity(ctx, WeatherSensorIds.Gat1Pacs, bypassWhenOffshore: true, "South Gate"),
            OemAlerts =
            [
                new("SEC-203", AlarmSeverity.WARNING, "Badge / Gate Held", "= 1", "South entry gate badge denied, held open, or protest gathering detected"),
                new("SEC-403", AlarmSeverity.CRITICAL, "Gate Forced", "= 2", "South entry gate forced open or perimeter barrier bypassed")
            ]
        },

        new()
        {
            Key = WeatherSensorIds.Gat2Pacs,
            HostEntityId = "GAT-002",
            Category = "Security",
            DisplayName = "North Service Gate Position Contact",
            DefaultHealthPct = 98.0,
            ExpectedLifespanDays = 280,
            Unit = "STATE",
            Thresholds = SensorThresholdSpec.Discrete,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(1.0, 2.0),
            StrainDescription = "North Utility Gate Magnetic Position Contact (North Boundary, 620m, 1480m) (~9 mo service life)",
            RecommendedServiceIntervalDays = 180,
            ComponentKey = "site-gates",
            ControllerModuleId = WeatherControllerIds.Gat1PacsPnl,
            OwnerEngine = EngineId.WEATHER_SITE,
            BaseLatencyMs = 340,
            JitterLatencyMs = 60,
            ReadValue = static (_, ctx) => ReadSecurityNumeric(ctx, WeatherSensorIds.Gat2Pacs, bypassWhenOffshore: true),
            EvaluateStatus = static (_, ctx, _) => EvaluateSiteSecurity(ctx, WeatherSensorIds.Gat2Pacs, bypassWhenOffshore: true, "North Gate"),
            OemAlerts =
            [
                new("SEC-204", AlarmSeverity.WARNING, "Badge / Gate Held", "= 1", "North service gate badge denied or gate contact held open"),
                new("SEC-404", AlarmSeverity.CRITICAL, "Gate Forced", "= 2", "North service gate forced open without valid PACS credential")
            ]
        },

        new()
        {
            Key = WeatherSensorIds.Adm1Pacs,
            HostEntityId = "ADM-001",
            Category = "Security",
            DisplayName = "Admin HQ Main Door Position Contact",
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 330,
            Unit = "STATE",
            Thresholds = SensorThresholdSpec.Discrete,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(1.0, 2.0),
            StrainDescription = "Exterior Main Door Balanced Magnetic Contact (South-Central, 520m, -180m) (~11 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "admin-security",
            ControllerModuleId = WeatherControllerIds.Adm1PacsPnl,
            OwnerEngine = EngineId.WEATHER_SITE,
            BaseLatencyMs = 140,
            JitterLatencyMs = 24,
            ReadValue = static (_, ctx) => ReadSecurityNumeric(ctx, WeatherSensorIds.Adm1Pacs, bypassWhenOffshore: false),
            EvaluateStatus = static (_, ctx, _) => EvaluateSiteSecurity(ctx, WeatherSensorIds.Adm1Pacs, bypassWhenOffshore: false, "Admin HQ Door"),
            OemAlerts =
            [
                new("SEC-205", AlarmSeverity.WARNING, "Door Held / Motion", "= 1", "Admin HQ door held open or after-hours interior motion detected"),
                new("SEC-405", AlarmSeverity.CRITICAL, "Door Forced", "= 2", "Admin HQ exterior door forced open")
            ]
        },

        new()
        {
            Key = WeatherSensorIds.Adm1Biom,
            HostEntityId = "ADM-001",
            Category = "Security",
            DisplayName = "Admin HQ Biometric Access Contact",
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 310,
            Unit = "STATE",
            Thresholds = SensorThresholdSpec.Discrete,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(1.0, 2.0),
            StrainDescription = "Hardened Biometric Entry Reader (Blocks ~95% Unauthorized Entry While Online, 520m, -180m)",
            RecommendedServiceIntervalDays = 180,
            ComponentKey = "admin-security",
            ControllerModuleId = WeatherControllerIds.Adm1PacsPnl,
            OwnerEngine = EngineId.WEATHER_SITE,
            BaseLatencyMs = 110,
            JitterLatencyMs = 18,
            ReadValue = static (_, ctx) => ReadSecurityNumeric(ctx, WeatherSensorIds.Adm1Biom, bypassWhenOffshore: false),
            EvaluateStatus = static (_, ctx, _) => EvaluateSiteSecurity(ctx, WeatherSensorIds.Adm1Biom, bypassWhenOffshore: false, "Admin Biometric Reader"),
            OemAlerts =
            [
                new("SEC-217", AlarmSeverity.WARNING, "Auth Rejected", "= 1", "Admin HQ biometric access reader rejected unauthorized entry attempt"),
                new("SEC-417", AlarmSeverity.CRITICAL, "Reader Tamper", "= 2", "Admin HQ biometric access reader tampered or bypassed")
            ]
        },

        new()
        {
            Key = WeatherSensorIds.Adm1Glass,
            HostEntityId = "ADM-001",
            Category = "Security",
            DisplayName = "Admin HQ Acoustic Glass-Break Array",
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 350,
            Unit = "STATE",
            Thresholds = SensorThresholdSpec.Discrete,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(1.0, 2.0),
            StrainDescription = "Perimeter Glazing Acoustic Shatter Sensor (South-Central, 520m, -180m) (~12 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "admin-security",
            ControllerModuleId = WeatherControllerIds.Adm1PacsPnl,
            OwnerEngine = EngineId.WEATHER_SITE,
            BaseLatencyMs = 125,
            JitterLatencyMs = 20,
            ReadValue = static (_, ctx) => ReadSecurityNumeric(ctx, WeatherSensorIds.Adm1Glass, bypassWhenOffshore: false),
            EvaluateStatus = static (_, ctx, _) => EvaluateSiteSecurity(ctx, WeatherSensorIds.Adm1Glass, bypassWhenOffshore: false, "Admin Glass Array"),
            OemAlerts =
            [
                new("SEC-418", AlarmSeverity.CRITICAL, "Glass Break", "= 2", "Admin HQ acoustic glass-break detector triggered. Window breach detected.")
            ]
        },

        new()
        {
            Key = WeatherSensorIds.Adm1OtIds,
            HostEntityId = "ADM-001",
            Category = "Security",
            DisplayName = "Admin SCADA Core Lateral OT-IDS Probe",
            DefaultHealthPct = 99.5,
            ExpectedLifespanDays = 365,
            Unit = "STATE",
            Thresholds = SensorThresholdSpec.Discrete,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(1.0, 2.0),
            StrainDescription = "Passive Deep-Packet OT Network Intrusion Probe (SCADA Core Switch, 520m, -180m)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "ot-cybersecurity",
            ControllerModuleId = WeatherControllerIds.Adm1IdsGw,
            OwnerEngine = EngineId.WEATHER_SITE,
            BaseLatencyMs = 85,
            JitterLatencyMs = 15,
            ReadValue = static (_, ctx) => ReadSecurityNumeric(ctx, WeatherSensorIds.Adm1OtIds, bypassWhenOffshore: false, defaultSecure: true),
            EvaluateStatus = static (_, ctx, _) => EvaluateSiteSecurity(ctx, WeatherSensorIds.Adm1OtIds, bypassWhenOffshore: false, "SCADA OT-IDS TAP", defaultSecure: true),
            OemAlerts =
            [
                new("CYB-201", AlarmSeverity.WARNING, "Lateral Scan", "= 1", "Admin SCADA OT-IDS detected anomalous lateral network scan from field OT device"),
                new("CYB-401", AlarmSeverity.CRITICAL, "OT Intrusion", "= 2", "Admin SCADA OT-IDS detected unauthorized control-plane intrusion attempt")
            ]
        }
    ];

    private static readonly Dictionary<string, SensorDescriptor<WeatherSiteState, WeatherSensorContext>> BySensorId =
        All.ToDictionary(static d => d.Key, StringComparer.OrdinalIgnoreCase);

    public static bool TryGetBySensorId(string sensorId, out SensorDescriptor<WeatherSiteState, WeatherSensorContext>? descriptor) =>
        BySensorId.TryGetValue(sensorId, out descriptor);

    public static SensorHealthRecord[] CreateDefaultHealthRecords(int startDay = 1)
    {
        var list = new SensorHealthRecord[All.Length];
        var dummyWx = new WeatherSiteState(
            SchemaVersion: "0.4.0",
            Tick: 0,
            FreeStreamWindSpeedMps: 0.0,
            GustWindSpeedMps: 0.0,
            WindDirectionDeg: 0.0,
            AirDensityKgM3: 1.225,
            AmbientTempC: 15.0,
            PrecipitationMmph: 0.0,
            CraneMobilizationAllowed: true,
            RoadTransitMultiplier: 1.0,
            TurbineWindSamples: EmptyWindSamples);
        var dummyCtx = new WeatherSensorContext(SiteSecurityState.Default, IsOffshore: false);

        for (int i = 0; i < All.Length; i++)
        {
            list[i] = All[i].CreateHealthRecord(dummyWx, dummyCtx, startDay);
        }
        return list;
    }

    private static readonly IReadOnlyDictionary<string, TurbineWindSample> EmptyWindSamples =
        new Dictionary<string, TurbineWindSample>(0, StringComparer.OrdinalIgnoreCase);
}
