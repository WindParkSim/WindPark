using WindPark.Contracts.Common;
using WindPark.Contracts.Presets;

namespace WindPark.Contracts.Domains;

public sealed record SensorHealthRecord(
    string SensorId,
    string HostEntityId,
    string Category,
    string DisplayName,
    double HealthPct,
    int ExpectedLifespanDays,
    int LastServicedDay,
    bool SoftGlitchActive = false,
    bool HardwareFaultActive = false,
    int RebootTicksRemaining = 0,
    bool IsCriticalControlSensor = false,
    bool HighMechanicalStrain = false,
    string Unit = "",
    double WarningThreshold = 0.0,
    double CriticalThreshold = 0.0,
    bool ThresholdIsLowerBound = false,
    string StrainDescription = "Standard Industrial Service Life",
    int RecommendedServiceIntervalDays = 180,
    string ComponentKey = "",
    string ControllerModuleId = "");

public sealed record SensorAlertRecord(
    string EventId,
    long Tick,
    int DayNumber,
    int MinuteOfDay,
    string AlarmCode,
    AlarmSeverity Severity,
    string Summary,
    string SensorSource);

public sealed record SensorAlertHistorySummary(
    string SensorId,
    int TotalAlertCount,
    IReadOnlyList<SensorAlertRecord> RecentAlerts);

public enum SensorAlarmComparisonOp
{
    GREATER_OR_EQUAL,
    LESS_OR_EQUAL
}

public sealed record UserSensorAlarmRule(
    string RuleId,
    string AlarmCode,
    string SensorId,
    SensorAlarmComparisonOp ComparisonOp,
    double ThresholdValue,
    AlarmSeverity Severity,
    bool Enabled = true,
    string CustomLabel = "",
    bool IsTriggered = false);

public enum WatchlistEntryKind
{
    SENSOR,
    TURBINE_COMPONENT
}

public sealed record WatchlistEntry(
    string EntryId,
    WatchlistEntryKind Kind,
    string TargetId,
    string HostEntityId,
    string DisplayName,
    string OperatorNote = "");

public readonly record struct SensorHistoryPoint(
    long Tick,
    int DayNumber,
    int MinuteOfDay,
    float Value);

public enum ControllerModuleKind
{
    PLC,
    RTU,
    IED,
    IO_MODULE,
    PIDS_PACS_PANEL,
    OT_SECURITY_GATEWAY
}

/// <summary>
/// Canonical tracked industrial controller (PLC, RTU, IED, or I/O Module) that hosts one or more
/// physical sensors and is supervised live in <see cref="ScadaSnapshot.SystemHealth"/>.
/// Shared consistently across Turbines, BESS, Substation, Feeders, and Site Weather stations.
/// </summary>
public sealed record ControllerModuleDefinition(
    string ControllerModuleId,
    string SupervisionModuleId,
    string HostEntityId,
    string ComponentKey,
    string DisplayName,
    ControllerModuleKind Kind,
    EngineId OwnerEngine);

/// <summary>
/// Single source of truth for tracked PLCs, RTUs, IEDs, and I/O Modules across all WindPark equipment.
/// </summary>
public static class ControllerModuleCatalog
{
    public static IReadOnlyList<ControllerModuleDefinition> CreateTurbineModules(
        string turbineId,
        DrivetrainArchetype archetype)
    {
        bool isDirectDrive = archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS;
        return
        [
            new($"{turbineId}-IO-DRVT", $"{turbineId}-drivetrain-gearbox", turbineId, "drivetrain",
                isDirectDrive ? "Main Bearing Lube I/O Module" : "Drivetrain & Lube I/O Module",
                ControllerModuleKind.IO_MODULE, EngineId.TURBINE_SUBSYSTEMS),
            new($"{turbineId}-PLC-PTCH", $"{turbineId}-rotor-blades-pitch", turbineId, "rotor",
                "Hub Pitch PLC", ControllerModuleKind.PLC, EngineId.TURBINE_SUBSYSTEMS),
            new($"{turbineId}-IO-GENR", $"{turbineId}-generator-stator", turbineId, "generator",
                "Generator & Stator I/O Module", ControllerModuleKind.IO_MODULE, EngineId.TURBINE_SUBSYSTEMS),
            new($"{turbineId}-IO-BRAK", $"{turbineId}-braking-speed", turbineId, "braking",
                "Rotor Brake & Overspeed Safety I/O", ControllerModuleKind.IO_MODULE, EngineId.TURBINE_SUBSYSTEMS),
            new($"{turbineId}-PLC-YAWN", $"{turbineId}-yaw-tower-nacelle", turbineId, "yaw",
                "Yaw & Tower Safety PLC", ControllerModuleKind.PLC, EngineId.TURBINE_SUBSYSTEMS),
            new($"{turbineId}-IO-NENV", $"{turbineId}-nacelle-housing-env", turbineId, "seal",
                "Nacelle Enclosure & Env I/O", ControllerModuleKind.IO_MODULE, EngineId.TURBINE_SUBSYSTEMS),
            new($"{turbineId}-PLC-CONV", $"{turbineId}-converter-electrical", turbineId, "converter",
                "Main Turbine & Converter PLC", ControllerModuleKind.PLC, EngineId.TURBINE_SUBSYSTEMS),
            new($"{turbineId}-RTU-CMS", $"{turbineId}-cms-ancillary", turbineId, "cms",
                "CMS & Ancillary RTU", ControllerModuleKind.RTU, EngineId.TURBINE_SUBSYSTEMS)
        ];
    }

    public static ControllerModuleDefinition ResolveForTurbineComponent(
        string turbineId,
        string componentKey,
        DrivetrainArchetype archetype = DrivetrainArchetype.GEARED_DFIG)
    {
        var all = CreateTurbineModules(turbineId, archetype);
        return all.FirstOrDefault(m => string.Equals(m.ComponentKey, componentKey, StringComparison.OrdinalIgnoreCase))
            ?? all[^1];
    }

    public static ControllerModuleDefinition CreateBessRackModule(string rackId)
    {
        string normalized = rackId.Trim().ToUpperInvariant();
        string suffix = normalized.StartsWith("BES-1", StringComparison.Ordinal) && int.TryParse(normalized[4..], out int num)
            ? $"#{num - 100}"
            : normalized;
        return new(
            ControllerModuleId: $"{normalized}-IO-CELL",
            SupervisionModuleId: $"{normalized}-IO-CELL",
            HostEntityId: normalized,
            ComponentKey: "bess-racks",
            DisplayName: $"BESS Rack {suffix} Cell & Converter I/O",
            Kind: ControllerModuleKind.IO_MODULE,
            OwnerEngine: EngineId.PLANT_BESS_GRID);
    }

    public static IReadOnlyList<ControllerModuleDefinition> PlantModules { get; } =
    [
        new("BES-001-PLC-BMS", "BES-001-PLC-BMS", "BES-001", "bess-bank",
            "BESS Master BMS PLC", ControllerModuleKind.PLC, EngineId.PLANT_BESS_GRID),
        new("BES-001-PLC-PCS", "BES-001-PLC-PCS", "BES-001", "bess-pcs",
            "BESS PCS & Isolation PLC", ControllerModuleKind.PLC, EngineId.PLANT_BESS_GRID),
        new("BES-001-RTU-SAFE", "BES-001-RTU-SAFE", "BES-001", "bess-safety",
            "BESS Thermal & Off-Gas RTU", ControllerModuleKind.RTU, EngineId.PLANT_BESS_GRID),
        new("SUB-001-RTU-XFMR", "SUB-001-RTU-XFMR", "SUB-001", "substation-xfmr",
            "138 kV Main Transformer (MPT) RTU", ControllerModuleKind.RTU, EngineId.PLANT_BESS_GRID),
        new("SUB-001-IED-POI", "SUB-001-IED-POI", "SUB-001", "substation-poi",
            "138 kV POI Protective Relay (IED)", ControllerModuleKind.IED, EngineId.PLANT_BESS_GRID),
        new("FDR-001-IED", "FDR-001-IED", "FDR-001", "mv-feeder",
            "34.5 kV Collector Feeder A Relay (IED)", ControllerModuleKind.IED, EngineId.PLANT_BESS_GRID),
        new("FDR-002-IED", "FDR-002-IED", "FDR-002", "mv-feeder",
            "34.5 kV Collector Feeder B Relay (IED)", ControllerModuleKind.IED, EngineId.PLANT_BESS_GRID),
        new("SUB-001-RTU-AUX", "SUB-001-RTU-AUX", "SUB-001", "station-aux",
            "Station Service & Sync (ANSI 25) RTU", ControllerModuleKind.RTU, EngineId.PLANT_BESS_GRID),
        new("SUB-001-IDS-GW", "SUB-001-IDS-GW", "SUB-001", "ot-cybersecurity",
            "Substation & BESS OT-IDS TAP", ControllerModuleKind.OT_SECURITY_GATEWAY, EngineId.PLANT_BESS_GRID)
    ];

    public static IReadOnlyList<ControllerModuleDefinition> BuildPlantModules(IReadOnlyList<BessRackTelemetry>? racks = null)
    {
        var activeRacks = racks ?? PlantBessSubstationTelemetry.DefaultRacks;
        var list = new List<ControllerModuleDefinition>(PlantModules.Count + activeRacks.Count);
        list.Add(PlantModules[0]); // BES-001-PLC-BMS
        foreach (var r in activeRacks)
        {
            list.Add(CreateBessRackModule(r.RackId));
        }
        for (int i = 1; i < PlantModules.Count; i++)
        {
            list.Add(PlantModules[i]);
        }
        return list;
    }

    public static IReadOnlyList<ControllerModuleDefinition> WeatherModules { get; } =
    [
        new("MET-001-RTU", "MET-001-RTU", "MET-001", "site-wind",
            "Met Mast #1 Weather RTU", ControllerModuleKind.RTU, EngineId.WEATHER_SITE),
        new("MET-002-RTU", "MET-002-RTU", "MET-002", "site-wind",
            "Site LiDAR Profiler RTU", ControllerModuleKind.RTU, EngineId.WEATHER_SITE),
        new("CLV-001-RTU", "CLV-001-RTU", "CLV-001", "site-roads",
            "South Culvert Flood RTU", ControllerModuleKind.RTU, EngineId.WEATHER_SITE),
        new("FNC-001-PIDS-PNL", "FNC-001-PIDS-PNL", "FNC-001", "perimeter-pids",
            "West Perimeter PIDS Panel", ControllerModuleKind.PIDS_PACS_PANEL, EngineId.WEATHER_SITE),
        new("FNC-002-PIDS-PNL", "FNC-002-PIDS-PNL", "FNC-002", "perimeter-pids",
            "East Perimeter PIDS Panel", ControllerModuleKind.PIDS_PACS_PANEL, EngineId.WEATHER_SITE),
        new("GAT-001-PACS-PNL", "GAT-001-PACS-PNL", "GAT-001", "site-gates",
            "Entry Gates PACS Panel", ControllerModuleKind.PIDS_PACS_PANEL, EngineId.WEATHER_SITE),
        new("ADM-001-PACS-PNL", "ADM-001-PACS-PNL", "ADM-001", "admin-security",
            "Admin HQ PACS Panel", ControllerModuleKind.PIDS_PACS_PANEL, EngineId.WEATHER_SITE),
        new("ADM-001-IDS-GW", "ADM-001-IDS-GW", "ADM-001", "ot-cybersecurity",
            "SCADA OT Firewall & IDS Gateway", ControllerModuleKind.OT_SECURITY_GATEWAY, EngineId.WEATHER_SITE)
    ];

    public static ControllerModuleDefinition? ResolveByModuleId(
        string? controllerModuleId,
        DrivetrainArchetype turbineArchetype = DrivetrainArchetype.GEARED_DFIG)
    {
        if (string.IsNullOrWhiteSpace(controllerModuleId)) return null;
        string trimmed = controllerModuleId.Trim();

        var plantMatch = PlantModules.FirstOrDefault(m => string.Equals(m.ControllerModuleId, trimmed, StringComparison.OrdinalIgnoreCase));
        if (plantMatch is not null) return plantMatch;

        var wxMatch = WeatherModules.FirstOrDefault(m => string.Equals(m.ControllerModuleId, trimmed, StringComparison.OrdinalIgnoreCase));
        if (wxMatch is not null) return wxMatch;

        if (trimmed.StartsWith("BES-1", StringComparison.OrdinalIgnoreCase)
            && trimmed.EndsWith("-IO-CELL", StringComparison.OrdinalIgnoreCase))
        {
            string rackId = trimmed[..^"-IO-CELL".Length];
            return CreateBessRackModule(rackId);
        }

        if (trimmed.StartsWith("TUR-", StringComparison.OrdinalIgnoreCase))
        {
            int idx = trimmed.IndexOf('-', 4);
            if (idx > 4)
            {
                string turbineId = trimmed[..idx];
                return CreateTurbineModules(turbineId, turbineArchetype)
                    .FirstOrDefault(m => string.Equals(m.ControllerModuleId, trimmed, StringComparison.OrdinalIgnoreCase));
            }
        }

        return null;
    }
}

/// <summary>
/// Pre-defined factory/OEM SCADA telemetry monitor attached to a specific physical sensor.
/// Only sensor monitors listed in <see cref="SensorOemAlertCatalog"/> can be permanently silenced;
/// core plant, LOTO, RTU health, compliance, and field crew alarms can never be silenced.
/// </summary>
public sealed record SensorOemAlertDefinition(
    string MonitorKey,
    string SensorId,
    string AlarmCode,
    AlarmSeverity Severity,
    string ConditionDisplay,
    string Description);

/// <summary>
/// Canonical registry of pre-defined OEM SCADA alerts per sensor and strict allow-list gating
/// which sensor alarms may be silenced by operators.
/// </summary>
public static class SensorOemAlertCatalog
{
    public static string NormalizeSensorId(string sensorId) =>
        string.Equals(sensorId, "MET-001-ANEM-90", StringComparison.OrdinalIgnoreCase)
            ? "MET-001-ANEM-90"
            : sensorId.Trim();

    public static string BuildMonitorKey(string sensorId, string alarmCode) =>
        $"{NormalizeSensorId(sensorId).ToUpperInvariant()}::{alarmCode.Trim().ToUpperInvariant()}";

    public static bool TryParseMonitorKey(string monitorKey, out string sensorId, out string alarmCode)
    {
        sensorId = string.Empty;
        alarmCode = string.Empty;
        if (string.IsNullOrWhiteSpace(monitorKey)) return false;

        int sep = monitorKey.IndexOf("::", StringComparison.Ordinal);
        if (sep <= 0 || sep >= monitorKey.Length - 2) return false;

        sensorId = NormalizeSensorId(monitorKey[..sep]);
        alarmCode = monitorKey[(sep + 2)..].Trim().ToUpperInvariant();
        return !string.IsNullOrWhiteSpace(sensorId) && !string.IsNullOrWhiteSpace(alarmCode);
    }

    public static bool CanSilence(string sensorId, string? alarmCode)
    {
        if (string.IsNullOrWhiteSpace(sensorId) || string.IsNullOrWhiteSpace(alarmCode))
        {
            return false;
        }

        string normalizedCode = alarmCode.Trim().ToUpperInvariant();
        return GetPredefinedAlertsForSensor(sensorId)
            .Any(a => string.Equals(a.AlarmCode, normalizedCode, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsValidSilencedMonitorKey(string monitorKey) =>
        TryParseMonitorKey(monitorKey, out string sid, out string code) && CanSilence(sid, code);

    public static IReadOnlyList<SensorOemAlertDefinition> GetPredefinedAlertsForSensor(string sensorId)
    {
        if (string.IsNullOrWhiteSpace(sensorId))
        {
            return Array.Empty<SensorOemAlertDefinition>();
        }

        string canonical = NormalizeSensorId(sensorId);
        string lower = canonical.ToUpperInvariant();

        // Site Weather & Flood Sensors
        if (lower == "MET-001-RAIN")
        {
            return
            [
                Make(canonical, "WX-102", AlarmSeverity.INFO, ">= 0.8 mm/h", "Light rain detected on site"),
                Make(canonical, "WX-201", AlarmSeverity.WARNING, ">= 5.0 mm/h", "Moderate rainfall active. Wet site road surfaces."),
                Make(canonical, "WX-402", AlarmSeverity.CRITICAL, ">= 12.0 mm/h", "Severe rainfall alert. Heavy runoff and reduced road transit.")
            ];
        }

        if (lower == "CLV-001-FLOOD")
        {
            return
            [
                Make(canonical, "WX-403", AlarmSeverity.CRITICAL, ">= 18.0 mm/h", "Extreme rainfall & south culvert flooding / road washout")
            ];
        }

        if (lower == "MET-001-AVIAN-RDR")
        {
            return
            [
                Make(canonical, "WILD-201", AlarmSeverity.WARNING, ">= 55% density", "High migratory raptor / seabird flock activity in rotor corridor")
            ];
        }

        if (lower == "MET-001-BAT-DET")
        {
            return
            [
                Make(canonical, "WILD-202", AlarmSeverity.WARNING, ">= 55% activity", "High warm calm-evening ultrasonic bat activity in rotor corridor")
            ];
        }

        if (lower == "MET-001-ANEM-90")
        {
            return
            [
                Make(canonical, "WX-202", AlarmSeverity.WARNING, ">= 14.0 m/s", "High-wind advisory. Crane mobilization limit exceeded.")
            ];
        }

        if (lower == "MET-002-LIDAR")
        {
            return
            [
                Make(canonical, "WX-401", AlarmSeverity.CRITICAL, ">= 22.0 m/s", "Severe wind gale. Approaching turbine high-wind cut-out.")
            ];
        }

        // Plant / Substation / Grid Sensors (strict 1:1 physical sensor alignment)
        if (lower == "SUB-001-POI-SYNC")
        {
            return
            [
                Make(canonical, "GRID-401", AlarmSeverity.CRITICAL, "Grid Loss", "138 kV utility grid blackout / POI interconnection loss")
            ];
        }

        if (lower == "SUB-001-XFMR-OIL")
        {
            return
            [
                Make(canonical, "XFMR-201", AlarmSeverity.WARNING, ">= 82.0 °C", "Main 138 kV transformer elevated top-oil / winding temperature")
            ];
        }

        if (lower == "SUB-001-XFMR-DGA")
        {
            return
            [
                Make(canonical, "XFMR-202", AlarmSeverity.WARNING, ">= 120 ppm H₂", "Main 138 kV transformer elevated dissolved gas (DGA H₂) / Buchholz advisory")
            ];
        }

        // Physical Security (PIDS, PACS, Radar, Buried Seismic, Thermal Cameras, Biometric, Glass Break) & Lateral OT-IDS (BL-024)
        if (lower == "FNC-001-PIDS")
        {
            return
            [
                Make(canonical, "SEC-201", AlarmSeverity.WARNING, "Motion / Fence Vib", "West perimeter fence PIDS vibration or wildlife/wind motion alert"),
                Make(canonical, "SEC-401", AlarmSeverity.CRITICAL, "Fence Cut / Breach", "West perimeter fence PIDS confirmed cut or physical breach")
            ];
        }

        if (lower == "FNC-001-RADAR")
        {
            return
            [
                Make(canonical, "SEC-213", AlarmSeverity.WARNING, "Radar Track", "West perimeter surveillance radar detected moving track in obscured terrain"),
                Make(canonical, "SEC-413", AlarmSeverity.CRITICAL, "Confirmed Intruder", "West perimeter surveillance radar confirmed sustained intrusion track")
            ];
        }

        if (lower == "FNC-001-SEISMIC")
        {
            return
            [
                Make(canonical, "SEC-215", AlarmSeverity.WARNING, "Ground Vib", "West fence buried seismic array detected footsteps or digging vibration"),
                Make(canonical, "SEC-415", AlarmSeverity.CRITICAL, "Tunneling Alert", "West fence buried seismic array confirmed tunneling or sub-grade breach")
            ];
        }

        if (lower == "FNC-002-PIDS")
        {
            return
            [
                Make(canonical, "SEC-202", AlarmSeverity.WARNING, "Motion / Fence Vib", "East perimeter fence PIDS vibration or wildlife/wind motion alert"),
                Make(canonical, "SEC-402", AlarmSeverity.CRITICAL, "Fence Cut / Breach", "East perimeter fence PIDS confirmed cut or physical breach")
            ];
        }

        if (lower == "FNC-002-RADAR")
        {
            return
            [
                Make(canonical, "SEC-214", AlarmSeverity.WARNING, "Radar Track", "East perimeter surveillance radar detected moving track in obscured terrain"),
                Make(canonical, "SEC-414", AlarmSeverity.CRITICAL, "Confirmed Intruder", "East perimeter surveillance radar confirmed sustained intrusion track")
            ];
        }

        if (lower == "FNC-002-SEISMIC")
        {
            return
            [
                Make(canonical, "SEC-216", AlarmSeverity.WARNING, "Ground Vib", "East fence buried seismic array detected footsteps or digging vibration"),
                Make(canonical, "SEC-416", AlarmSeverity.CRITICAL, "Tunneling Alert", "East fence buried seismic array confirmed tunneling or sub-grade breach")
            ];
        }

        if (lower == "GAT-001-PACS")
        {
            return
            [
                Make(canonical, "SEC-203", AlarmSeverity.WARNING, "Badge / Gate Held", "South entry gate badge denied, held open, or protest gathering detected"),
                Make(canonical, "SEC-403", AlarmSeverity.CRITICAL, "Gate Forced", "South entry gate forced open or perimeter barrier bypassed")
            ];
        }

        if (lower == "GAT-002-PACS")
        {
            return
            [
                Make(canonical, "SEC-204", AlarmSeverity.WARNING, "Badge / Gate Held", "North service gate badge denied or gate contact held open"),
                Make(canonical, "SEC-404", AlarmSeverity.CRITICAL, "Gate Forced", "North service gate forced open without valid PACS credential")
            ];
        }

        if (lower == "ADM-001-PACS")
        {
            return
            [
                Make(canonical, "SEC-205", AlarmSeverity.WARNING, "Door Held / Motion", "Admin HQ door held open or after-hours interior motion detected"),
                Make(canonical, "SEC-405", AlarmSeverity.CRITICAL, "Door Forced", "Admin HQ exterior door forced open")
            ];
        }

        if (lower == "ADM-001-BIOM")
        {
            return
            [
                Make(canonical, "SEC-217", AlarmSeverity.WARNING, "Auth Rejected", "Admin HQ biometric access reader rejected unauthorized entry attempt"),
                Make(canonical, "SEC-417", AlarmSeverity.CRITICAL, "Reader Tamper", "Admin HQ biometric access reader tampered or bypassed")
            ];
        }

        if (lower == "ADM-001-GLASS")
        {
            return
            [
                Make(canonical, "SEC-418", AlarmSeverity.CRITICAL, "Glass Break", "Admin HQ acoustic glass-break detector triggered. Window breach detected.")
            ];
        }

        if (lower == "SUB-001-DOOR-PACS")
        {
            return
            [
                Make(canonical, "SEC-206", AlarmSeverity.WARNING, "Door Held Open", "Substation control house door left unlatched or held open"),
                Make(canonical, "SEC-406", AlarmSeverity.CRITICAL, "Forced / Tamper", "Substation control house door forced or relay cabinet tamper")
            ];
        }

        if (lower == "SUB-001-THRM-CAM")
        {
            return
            [
                Make(canonical, "THRM-201", AlarmSeverity.WARNING, ">= 78.0 °C", "HV switchyard thermal camera detected exterior transformer/busbar hot-spot"),
                Make(canonical, "THRM-401", AlarmSeverity.CRITICAL, ">= 95.0 °C", "HV switchyard thermal camera detected critical exterior thermal excursion")
            ];
        }

        if (lower == "SUB-001-MOT-CAM")
        {
            return
            [
                Make(canonical, "SEC-211", AlarmSeverity.WARNING, "Yard Motion", "HV switchyard perimeter motion detector detected movement"),
                Make(canonical, "SEC-411", AlarmSeverity.CRITICAL, "HV Yard Intrusion", "HV switchyard perimeter motion detector confirmed unauthorized person in energized yard")
            ];
        }

        if (lower == "BES-001-OFFGAS-H2")
        {
            return
            [
                Make(canonical, "BESS-401", AlarmSeverity.EMERGENCY, ">= 25 ppm H₂", "LFP battery off-gas hydrogen venting detected in BESS container")
            ];
        }

        if (lower == "BES-001-HVAC-TMP")
        {
            return
            [
                Make(canonical, "BESS-201", AlarmSeverity.WARNING, ">= 34.0 °C", "BESS container HVAC chiller supply temperature elevated")
            ];
        }

        if (lower == "BES-001-SYS-TEMP")
        {
            return
            [
                Make(canonical, "BESS-301", AlarmSeverity.CRITICAL, ">= 55.0 °C", "BESS bank temperature exceeded BMS thermal lockout threshold")
            ];
        }

        if (lower.StartsWith("BES-1", StringComparison.Ordinal))
        {
            if (lower.EndsWith("-CELL-HLTH", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "BESS-208", AlarmSeverity.WARNING, "<= 20.0 %", "BESS rack LFP cell health degraded to <= 20%. Usable capacity reduced."),
                    Make(canonical, "BESS-408", AlarmSeverity.CRITICAL, "<= 0.0 %", "BESS rack LFP cells reached End-of-Life. Rack auto-isolated offline.")
                ];
            }
        }

        if (lower == "BES-001-CAB-TMPR")
        {
            return
            [
                Make(canonical, "SEC-207", AlarmSeverity.WARNING, "Cabinet Held Open", "BESS enclosure door or inverter panel left unlatched"),
                Make(canonical, "SEC-407", AlarmSeverity.CRITICAL, "Cabinet Tamper", "BESS enclosure door forced or PCS cabinet tamper switch tripped")
            ];
        }

        if (lower == "BES-001-THRM-CAM")
        {
            return
            [
                Make(canonical, "THRM-202", AlarmSeverity.WARNING, ">= 50.0 °C", "BESS thermal camera detected exterior container or PCS cabinet hot-spot"),
                Make(canonical, "THRM-402", AlarmSeverity.CRITICAL, ">= 68.0 °C", "BESS thermal camera detected critical exterior thermal runaway excursion")
            ];
        }

        if (lower == "BES-001-MOT-CAM")
        {
            return
            [
                Make(canonical, "SEC-212", AlarmSeverity.WARNING, "Yard Motion", "BESS yard perimeter motion detector detected movement"),
                Make(canonical, "SEC-412", AlarmSeverity.CRITICAL, "BESS Intrusion", "BESS yard perimeter motion detector confirmed unauthorized person at battery containers")
            ];
        }

        if (lower == "ADM-001-OT-IDS")
        {
            return
            [
                Make(canonical, "CYB-201", AlarmSeverity.WARNING, "Lateral Scan", "Admin SCADA OT-IDS detected anomalous lateral network scan from field OT device"),
                Make(canonical, "CYB-401", AlarmSeverity.CRITICAL, "OT Intrusion", "Admin SCADA OT-IDS detected unauthorized control-plane intrusion attempt")
            ];
        }

        if (lower == "SUB-001-OT-IDS")
        {
            return
            [
                Make(canonical, "CYB-202", AlarmSeverity.WARNING, "Lateral Scan", "Substation OT-IDS TAP detected unauthorized lateral Modbus/IEC-61850 probe"),
                Make(canonical, "CYB-402", AlarmSeverity.CRITICAL, "Relay Hack Attempt", "Substation OT-IDS TAP blocked unauthorized remote breaker/IED command injection")
            ];
        }

        if (lower == "BES-001-OT-IDS")
        {
            return
            [
                Make(canonical, "CYB-203", AlarmSeverity.WARNING, "Lateral Scan", "BESS OT-IDS TAP detected anomalous lateral scan targeting BMS/PCS VLAN"),
                Make(canonical, "CYB-403", AlarmSeverity.CRITICAL, "PCS Hack Attempt", "BESS OT-IDS TAP detected unauthorized PCS/BMS remote command injection")
            ];
        }

        // Per-Turbine Sensors ({turbineId}-<suffix>, strict 1:1 physical sensor alignment)
        if (lower.StartsWith("TUR-", StringComparison.Ordinal))
        {
            if (lower.EndsWith("-OIL-LVL", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "GEAR-201", AlarmSeverity.WARNING, "<= 30.0 % oil", "Low gearbox oil / main bearing lubrication level warning"),
                    Make(canonical, "GEAR-401", AlarmSeverity.CRITICAL, "<= 15.0 % oil", "Critical lubrication level. Seizure and thermal rise risk.")
                ];
            }

            if (lower.EndsWith("-OIL-DEBRIS", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "GEAR-205", AlarmSeverity.WARNING, ">= 65.0 ppm", "Gearbox oil ferrous wear debris advisory — early bearing micro-pitting detected ahead of CMS vibration spike")
                ];
            }

            if (lower.EndsWith("-CMS-VIB", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "VIB-201", AlarmSeverity.WARNING, ">= 2.8 mm/s", "Elevated rotor / drivetrain CMS vibration amplitude"),
                    Make(canonical, "GEAR-501", AlarmSeverity.EMERGENCY, "Seizure Trip", "Catastrophic drivetrain bearing thermal & CMS vibration seizure trip")
                ];
            }

            if (lower.EndsWith("-SMOKE-OPT", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "FIRE-901", AlarmSeverity.EMERGENCY, "Smoke / Fire", "Nacelle / gearbox thermal runaway fire detected"),
                    Make(canonical, "FIRE-902", AlarmSeverity.EMERGENCY, "E-Stop Fire", "High-wind emergency stop nacelle brake fire detected")
                ];
            }

            if (lower.EndsWith("-GND-IED", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "ELEC-402", AlarmSeverity.CRITICAL, "Ground Fault", "Electrical ground / insulation fault protective trip")
                ];
            }

            if (lower.EndsWith("-BRK-WEAR", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "BRAKE-202", AlarmSeverity.WARNING, ">= 65.0 % wear", "Rotor holding brake pad wear threshold exceeded.")
                ];
            }

            if (lower.EndsWith("-YAW-TWIST", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "YAW-202", AlarmSeverity.WARNING, ">= 2.2 turns", "Yaw cable twist warning. Approaching ±3.0 turn untwist limit."),
                    Make(canonical, "YAW-401", AlarmSeverity.CRITICAL, ">= 3.0 turns", "Maximum yaw cable twist limit reached. Protective untwist hold active.")
                ];
            }

            if (lower.EndsWith("-NAC-ENV", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "YAW-201", AlarmSeverity.WARNING, ">= 45.0 °C", "Elevated nacelle ambient thermal load & yaw-bay heat rise")
                ];
            }

            if (lower.EndsWith("-BASE-DOOR", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "SEC-208", AlarmSeverity.WARNING, "Door Held Open", "Turbine tower base door left unlatched or held open"),
                    Make(canonical, "SEC-408", AlarmSeverity.CRITICAL, "Door Forced", "Turbine tower base door forced open without authorization")
                ];
            }

            if (lower.EndsWith("-HATCH-TMPR", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "SEC-409", AlarmSeverity.CRITICAL, "Hatch Tamper", "Turbine nacelle roof maintenance hatch tamper switch tripped")
                ];
            }

            if (lower.EndsWith("-LADDER-PIR", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "SEC-209", AlarmSeverity.WARNING, "Ladder Motion", "Turbine tower interior ladder PIR motion sensor triggered")
                ];
            }

            if (lower.EndsWith("-NAC-PIR", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "SEC-219", AlarmSeverity.WARNING, "Nacelle Motion", "Turbine nacelle interior PIR motion sensor triggered")
                ];
            }

            if (lower.EndsWith("-AVIA-LGT", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "AVIA-201", AlarmSeverity.WARNING, "Strobe Fault", "FAA/ICAO aviation obstruction beacon strobe burned out (48-hour FAA repair grace window)")
                ];
            }

            if (lower.EndsWith("-HTR-HRS", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "HTR-401", AlarmSeverity.CRITICAL, "Heater Fault", "Electro-thermal blade anti-ice heater element burnout or contactor fault; de-icing disabled until serviced")
                ];
            }

            if (lower.EndsWith("-HVAC-HRS", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "HVAC-401", AlarmSeverity.CRITICAL, "Chiller Fault", "Active nacelle HVAC chiller failed to start or burned out; nacelle thermal penalty active until serviced")
                ];
            }

            if (lower.EndsWith("-AIR-FILT", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "COOL-201", AlarmSeverity.WARNING, ">= 220 Pa ΔP", "Nacelle intake air filter fouling differential pressure elevated"),
                    Make(canonical, "HVAC-402", AlarmSeverity.CRITICAL, "Damper Jammed", "Nacelle intake air damper actuator jammed; airflow mode locked until serviced")
                ];
            }

            if (lower.EndsWith("-YAW-BATT", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "YAW-205", AlarmSeverity.WARNING, "<= 35.0 % SoC", "Low yaw storm backup battery reserve; blackout storm survival endurance reduced")
                ];
            }

            if (lower.EndsWith("-TWR-VIB", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "YAW-405", AlarmSeverity.CRITICAL, "Broadside Lockout", "Blackout broadside storm gust structural damage; yaw & tower service required")
                ];
            }

            if (lower.EndsWith("-ROTOR-ACOUST", StringComparison.Ordinal))
            {
                return
                [
                    Make(canonical, "NOISE-201", AlarmSeverity.WARNING, "> 100.0 dBA (Night)", "Onshore nighttime residential acoustic permit exceeded; enable Night Low-Noise or install Serrated Blades")
                ];
            }
        }

        return Array.Empty<SensorOemAlertDefinition>();
    }

    private static SensorOemAlertDefinition Make(
        string sensorId,
        string alarmCode,
        AlarmSeverity severity,
        string conditionDisplay,
        string description) =>
        new(
            MonitorKey: BuildMonitorKey(sensorId, alarmCode),
            SensorId: sensorId,
            AlarmCode: alarmCode,
            Severity: severity,
            ConditionDisplay: conditionDisplay,
            Description: description);
}

/// <summary>
/// Canonical sensor specification factory and deterministic per-engine lifecycle helper.
/// Shared via WindPark.Contracts so each engine manages its own sensors with zero cross-engine imports.
/// </summary>
public static class SensorCatalog
{
    public const int RebootDurationTicks = 3;
    public const double DegradedHealthWarningPct = 25.0;

    /// <summary>
    /// Resolves a canonical equipment component/subsystem key to its operator-facing display label
    /// used in WP-TAB-SENSORS component filtering and equipment detail navigation.
    /// </summary>
    public static string ResolveComponentDisplay(string? componentKey)
    {
        if (string.IsNullOrWhiteSpace(componentKey)) return "General";
        return componentKey.Trim().ToLowerInvariant() switch
        {
            // Turbine detail components (matches TurbineDetailWindow rows)
            "drivetrain" => "Drivetrain & Lubrication",
            "rotor" => "Rotor, Blades & Pitch",
            "generator" => "Generator & Stator",
            "braking" => "Rotor Holding Brake",
            "yaw" => "Yaw, Tower & Fire",
            "seal" => "Nacelle Structure",
            "converter" => "Converter, XFMR & PLC",
            "cms" => "CMS, Heaters & LPS",

            // BESS & Switchyard / Substation components (for future BESS & Substation detail dialogs)
            "bess-bank" => "BESS Bank & BMS",
            "bess-racks" => "BESS Cell Racks",
            "bess-pcs" => "BESS PCS & Isolation",
            "bess-safety" => "BESS Thermal & Off-Gas",
            "substation-xfmr" => "138 kV Main Transformer",
            "substation-poi" => "Switchyard & POI",
            "mv-feeder" => "MV Collector Feeders",
            "station-aux" => "Station Aux & Sync",

            // Site Meteorological & Civil Access components (for future Weather/Site detail dialogs)
            "site-wind" => "Wind Profiling",
            "site-atmo" => "Atmosphere & Icing",
            "site-roads" => "Access Roads & Drainage",

            // Industrial Physical Security & OT Cybersecurity components (BL-024)
            "perimeter-pids" => "Perimeter PIDS, Radar & Seismic",
            "site-gates" => "Entry Gates PACS",
            "admin-security" => "Admin HQ Access & Intrusion",
            "substation-security" => "Switchyard Security & Thermal Cam",
            "bess-security" => "BESS Security & Thermal Cam",
            "ot-cybersecurity" => "OT Network Cybersecurity IDS",

            _ => componentKey.Trim()
        };
    }

    public static IReadOnlyList<SensorHealthRecord> CreateDefaultTurbineSensors(
        string turbineId,
        DrivetrainArchetype archetype,
        int startDay = 1) =>
        CreateDefaultTurbineSensors(turbineId, archetype, startDay, capabilities: null);

    public static int CountTurbineSensors(
        DrivetrainArchetype archetype,
        TurbineModelCapabilities? capabilities = null) =>
        CreateDefaultTurbineSensors("TUR-000", archetype, 1, capabilities).Count;

    public static IReadOnlyList<SensorHealthRecord> CreateDefaultTurbineSensors(
        string turbineId,
        DrivetrainArchetype archetype,
        int startDay,
        TurbineModelCapabilities? capabilities)
    {
        bool isDirectDrive = archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS;
        bool includeOilDebris = capabilities is null ? true : capabilities.HasOilDebrisMonitor;
        bool includeIntakeFilter = capabilities is null ? true : capabilities.NacelleCoolingType != NacelleCoolingType.PASSIVE_VENT;
        bool includeBladeHeaters = capabilities is null ? true : capabilities.HasBladeHeaterSystem;
        bool includeActiveHvac = capabilities is not null && capabilities.NacelleCoolingType == NacelleCoolingType.ACTIVE_HVAC_CHILLER;
        bool includeReactiveMvar = capabilities is null ? true : capabilities.ReactivePowerCapability != ReactivePowerCapability.NONE;
        bool includeYawBattery = capabilities is not null && capabilities.HasYawBackupBattery;

        var list = new List<SensorHealthRecord>
        {
            new(
                SensorId: $"{turbineId}-GEAR-SPD",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: isDirectDrive ? $"Main Shaft Speed Encoder ({turbineId})" : $"Gearbox Speed Encoder ({turbineId})",
                HealthPct: 96.0,
                ExpectedLifespanDays: 165,
                LastServicedDay: startDay,
                IsCriticalControlSensor: true,
                HighMechanicalStrain: false,
                Unit: "RPM",
                WarningThreshold: 17.5,
                CriticalThreshold: 21.0,
                StrainDescription: "Rotating Shaft Optical Encoder (~5–6 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "drivetrain",
                ControllerModuleId: $"{turbineId}-IO-DRVT"),

            new(
                SensorId: $"{turbineId}-PITCH-RES",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: $"Blade Pitch Angle Resolver ({turbineId})",
                HealthPct: 93.0,
                ExpectedLifespanDays: 78,
                LastServicedDay: startDay,
                IsCriticalControlSensor: true,
                HighMechanicalStrain: true,
                Unit: "deg",
                WarningThreshold: 45.0,
                CriticalThreshold: 80.0,
                StrainDescription: "High Cyclic Hub Pitch Strain (~2.5 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "rotor",
                ControllerModuleId: $"{turbineId}-PLC-PTCH"),

            new(
                SensorId: $"{turbineId}-ROTOR-ACOUST",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: $"Rotor Acoustic Noise Monitor ({turbineId})",
                HealthPct: 97.0,
                ExpectedLifespanDays: 195,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "dBA",
                WarningThreshold: 104.0,
                CriticalThreshold: 109.0,
                StrainDescription: "Nacelle-Mounted Acoustic Emission Microphone (~6–7 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "rotor",
                ControllerModuleId: $"{turbineId}-PLC-PTCH"),

            new(
                SensorId: $"{turbineId}-CMS-VIB",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: $"Drivetrain CMS Vibration Sensor ({turbineId})",
                HealthPct: 94.0,
                ExpectedLifespanDays: 68,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: true,
                Unit: "mm/s",
                WarningThreshold: 2.8,
                CriticalThreshold: 5.0,
                StrainDescription: "High-Vibration Drivetrain Accelerometer (~2 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "drivetrain",
                ControllerModuleId: $"{turbineId}-IO-DRVT"),

            new(
                SensorId: $"{turbineId}-BRK-WEAR",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: $"Rotor Holding Brake Pad Wear Sensor ({turbineId})",
                HealthPct: 97.0,
                ExpectedLifespanDays: 155,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "%",
                WarningThreshold: 65.0,
                CriticalThreshold: 85.0,
                StrainDescription: "Brake Caliper Pad Wear Linear Sensor (~5 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "braking",
                ControllerModuleId: $"{turbineId}-IO-BRAK"),

            new(
                SensorId: $"{turbineId}-BRK-TEMP",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: $"Rotor Holding Brake Disc Temp RTD ({turbineId})",
                HealthPct: 97.0,
                ExpectedLifespanDays: 165,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "°C",
                WarningThreshold: 110.0,
                CriticalThreshold: 180.0,
                StrainDescription: "High-Speed Rotor Brake Disc Infrared Pyrometer (~5–6 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "braking",
                ControllerModuleId: $"{turbineId}-IO-BRAK"),

            new(
                SensorId: $"{turbineId}-OIL-LVL",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: isDirectDrive ? $"Main Bearing Lube Level Sensor ({turbineId})" : $"Gearbox Sump Oil Level Sensor ({turbineId})",
                HealthPct: 98.0,
                ExpectedLifespanDays: 210,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "%",
                WarningThreshold: 30.0,
                CriticalThreshold: 15.0,
                ThresholdIsLowerBound: true,
                StrainDescription: "Submerged Sump Oil Float Level Transmitter (~7 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "drivetrain",
                ControllerModuleId: $"{turbineId}-IO-DRVT"),

            new(
                SensorId: $"{turbineId}-OIL-TEMP",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: isDirectDrive ? $"Main Bearing Lube Temp RTD ({turbineId})" : $"Gearbox Sump Oil Temp RTD ({turbineId})",
                HealthPct: 98.0,
                ExpectedLifespanDays: 230,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "°C",
                WarningThreshold: 72.0,
                CriticalThreshold: 88.0,
                StrainDescription: "Submerged Sump Oil Immersion RTD (~7–8 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "drivetrain",
                ControllerModuleId: $"{turbineId}-IO-DRVT"),

            new(
                SensorId: $"{turbineId}-YAW-AZIM",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: $"Yaw Nacelle Azimuth Encoder ({turbineId})",
                HealthPct: 96.0,
                ExpectedLifespanDays: 165,
                LastServicedDay: startDay,
                IsCriticalControlSensor: true,
                HighMechanicalStrain: false,
                Unit: "deg",
                WarningThreshold: 360.0,
                CriticalThreshold: 360.0,
                StrainDescription: "Yaw Ring Absolute Azimuth Encoder (~5–6 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "yaw",
                ControllerModuleId: $"{turbineId}-PLC-YAWN"),

            new(
                SensorId: $"{turbineId}-YAW-TWIST",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: $"Yaw Cable Twist Counter ({turbineId})",
                HealthPct: 95.0,
                ExpectedLifespanDays: 135,
                LastServicedDay: startDay,
                IsCriticalControlSensor: true,
                HighMechanicalStrain: true,
                Unit: "turns",
                WarningThreshold: 2.2,
                CriticalThreshold: 3.0,
                StrainDescription: "Nacelle Drop-Loop Cable Twist Limit Switch (~4.5 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "yaw",
                ControllerModuleId: $"{turbineId}-PLC-YAWN"),

            new(
                SensorId: $"{turbineId}-TWR-VIB",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: $"Tower Fore-Aft Accelerometer ({turbineId})",
                HealthPct: 96.5,
                ExpectedLifespanDays: 190,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "mm/s",
                WarningThreshold: 2.5,
                CriticalThreshold: 4.5,
                StrainDescription: "Tower-Top Structural Sway Accelerometer (~6 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "yaw",
                ControllerModuleId: $"{turbineId}-PLC-YAWN"),

            new(
                SensorId: $"{turbineId}-GND-IED",
                HostEntityId: turbineId,
                Category: "Electrical",
                DisplayName: $"Converter Ground-Fault Relay ({turbineId})",
                HealthPct: 99.0,
                ExpectedLifespanDays: 320,
                LastServicedDay: startDay,
                IsCriticalControlSensor: true,
                HighMechanicalStrain: false,
                Unit: "mA",
                WarningThreshold: 40.0,
                CriticalThreshold: 100.0,
                StrainDescription: "Solid-State Protection IED (~10–12 mo service life)",
                RecommendedServiceIntervalDays: 365,
                ComponentKey: "converter",
                ControllerModuleId: $"{turbineId}-PLC-CONV"),

            new(
                SensorId: $"{turbineId}-BRK-AUX",
                HostEntityId: turbineId,
                Category: "Electrical",
                DisplayName: $"MV Breaker Auxiliary Contact ({turbineId})",
                HealthPct: 99.0,
                ExpectedLifespanDays: 340,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "STATE",
                WarningThreshold: 1.0,
                CriticalThreshold: 2.0,
                StrainDescription: "Dry-Contact MV Circuit Breaker Position Switch (~12 mo service life)",
                RecommendedServiceIntervalDays: 365,
                ComponentKey: "converter",
                ControllerModuleId: $"{turbineId}-PLC-CONV"),

            new(
                SensorId: $"{turbineId}-LOTO-SW",
                HostEntityId: turbineId,
                Category: "Safety",
                DisplayName: $"Turbine LOTO Isolation Interlock ({turbineId})",
                HealthPct: 99.5,
                ExpectedLifespanDays: 365,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "STATE",
                WarningThreshold: 1.0,
                CriticalThreshold: 2.0,
                StrainDescription: "Keyed LOTO Lock-Out Safety Interlock Contact (~12 mo service life)",
                RecommendedServiceIntervalDays: 365,
                ComponentKey: "converter",
                ControllerModuleId: $"{turbineId}-PLC-CONV"),

            new(
                SensorId: $"{turbineId}-STAT-RTD",
                HostEntityId: turbineId,
                Category: "Electrical",
                DisplayName: $"Generator Stator Winding RTD ({turbineId})",
                HealthPct: 98.0,
                ExpectedLifespanDays: 280,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "°C",
                WarningThreshold: 92.0,
                CriticalThreshold: 105.0,
                StrainDescription: "Embedded Stator Slot Platinum RTD (~9 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "generator",
                ControllerModuleId: $"{turbineId}-IO-GENR"),

            new(
                SensorId: $"{turbineId}-MBRG-RTD",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: $"Main Shaft Bearing Temp RTD ({turbineId})",
                HealthPct: 98.0,
                ExpectedLifespanDays: 260,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "°C",
                WarningThreshold: 72.0,
                CriticalThreshold: 88.0,
                StrainDescription: "Main Rotor Bearing Outer-Race RTD (~8–9 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "drivetrain",
                ControllerModuleId: $"{turbineId}-IO-DRVT"),

            new(
                SensorId: $"{turbineId}-GEN-COOL",
                HostEntityId: turbineId,
                Category: "Electrical",
                DisplayName: $"Generator Cooling Loop Flow ({turbineId})",
                HealthPct: 97.5,
                ExpectedLifespanDays: 230,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "%",
                WarningThreshold: 65.0,
                CriticalThreshold: 40.0,
                ThresholdIsLowerBound: true,
                StrainDescription: "Generator Air/Glycol Cooling Manifold Flow Sensor (~7–8 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "generator",
                ControllerModuleId: $"{turbineId}-IO-GENR"),

            new(
                SensorId: $"{turbineId}-GEN-RPM",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: $"Generator Shaft Speed Tachometer ({turbineId})",
                HealthPct: 98.0,
                ExpectedLifespanDays: 240,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "RPM",
                WarningThreshold: 1850.0,
                CriticalThreshold: 2100.0,
                StrainDescription: "High-Speed Generator Shaft Optical Tachometer (~8 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "generator",
                ControllerModuleId: $"{turbineId}-IO-GENR"),

            new(
                SensorId: $"{turbineId}-CONV-TMP",
                HostEntityId: turbineId,
                Category: "Electrical",
                DisplayName: $"Converter IGBT Junction Temp RTD ({turbineId})",
                HealthPct: 98.0,
                ExpectedLifespanDays: 260,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "°C",
                WarningThreshold: 78.0,
                CriticalThreshold: 95.0,
                StrainDescription: "Converter IGBT Power-Stack Thermal Probe (~8–9 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "converter",
                ControllerModuleId: $"{turbineId}-PLC-CONV"),

            new(
                SensorId: $"{turbineId}-SMOKE-OPT",
                HostEntityId: turbineId,
                Category: "Safety",
                DisplayName: $"Nacelle Optical Smoke Detector ({turbineId})",
                HealthPct: 99.0,
                ExpectedLifespanDays: 300,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "STATE",
                WarningThreshold: 1.0,
                CriticalThreshold: 2.0,
                StrainDescription: "Photoelectric Nacelle Smoke Chamber (~10 mo service life)",
                RecommendedServiceIntervalDays: 365,
                ComponentKey: "yaw",
                ControllerModuleId: $"{turbineId}-PLC-YAWN"),

            new(
                SensorId: $"{turbineId}-FIRE-TMP",
                HostEntityId: turbineId,
                Category: "Safety",
                DisplayName: $"Nacelle Fire Thermal Detector ({turbineId})",
                HealthPct: 99.0,
                ExpectedLifespanDays: 310,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "°C",
                WarningThreshold: 55.0,
                CriticalThreshold: 80.0,
                StrainDescription: "Rate-of-Rise Fire Suppression Thermal Probe (~10 mo service life)",
                RecommendedServiceIntervalDays: 365,
                ComponentKey: "yaw",
                ControllerModuleId: $"{turbineId}-PLC-YAWN"),

            new(
                SensorId: $"{turbineId}-MOIST-PRB",
                HostEntityId: turbineId,
                Category: "Safety",
                DisplayName: $"Nacelle Relative Humidity Sensor ({turbineId})",
                HealthPct: 96.0,
                ExpectedLifespanDays: 185,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "% RH",
                WarningThreshold: 78.0,
                CriticalThreshold: 92.0,
                StrainDescription: "Capacitive Relative Humidity Hygrometer (~6 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "seal",
                ControllerModuleId: $"{turbineId}-IO-NENV"),

            new(
                SensorId: $"{turbineId}-NAC-ENV",
                HostEntityId: turbineId,
                Category: "Safety",
                DisplayName: $"Nacelle Bay Ambient Temp Probe ({turbineId})",
                HealthPct: 98.0,
                ExpectedLifespanDays: 270,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "°C",
                WarningThreshold: 45.0,
                CriticalThreshold: 65.0,
                StrainDescription: "Nacelle Bay Ambient Thermal Transmitter (~9 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "seal",
                ControllerModuleId: $"{turbineId}-IO-NENV"),

            new(
                SensorId: $"{turbineId}-BASE-DOOR",
                HostEntityId: turbineId,
                Category: "Security",
                DisplayName: $"Tower Base Door Contact ({turbineId})",
                HealthPct: 98.5,
                ExpectedLifespanDays: 310,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "STATE",
                WarningThreshold: 1.0,
                CriticalThreshold: 2.0,
                StrainDescription: "Tower Base Entry Door Balanced Magnetic Switch (~10 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "seal",
                ControllerModuleId: $"{turbineId}-IO-NENV"),

            new(
                SensorId: $"{turbineId}-HATCH-TMPR",
                HostEntityId: turbineId,
                Category: "Security",
                DisplayName: $"Nacelle Roof Hatch Tamper Switch ({turbineId})",
                HealthPct: 98.5,
                ExpectedLifespanDays: 310,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "STATE",
                WarningThreshold: 1.0,
                CriticalThreshold: 2.0,
                StrainDescription: "Nacelle Roof Skylight Maintenance Hatch Tamper Contact (~10 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "seal",
                ControllerModuleId: $"{turbineId}-IO-NENV"),

            new(
                SensorId: $"{turbineId}-LADDER-PIR",
                HostEntityId: turbineId,
                Category: "Security",
                DisplayName: $"Tower Ladder PIR Motion Sensor ({turbineId})",
                HealthPct: 98.5,
                ExpectedLifespanDays: 300,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "STATE",
                WarningThreshold: 1.0,
                CriticalThreshold: 2.0,
                StrainDescription: "Tower Interior Ladder-Well Infrared Motion Detector (~10 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "seal",
                ControllerModuleId: $"{turbineId}-IO-NENV"),

            new(
                SensorId: $"{turbineId}-NAC-PIR",
                HostEntityId: turbineId,
                Category: "Security",
                DisplayName: $"Nacelle Interior PIR Motion Sensor ({turbineId})",
                HealthPct: 98.5,
                ExpectedLifespanDays: 300,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "STATE",
                WarningThreshold: 1.0,
                CriticalThreshold: 2.0,
                StrainDescription: "Nacelle Deck Interior Infrared Motion Detector (~10 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "seal",
                ControllerModuleId: $"{turbineId}-IO-NENV"),

            new(
                SensorId: $"{turbineId}-LPS-MON",
                HostEntityId: turbineId,
                Category: "Safety",
                DisplayName: $"Lightning Protection Continuity Sensor ({turbineId})",
                HealthPct: 98.0,
                ExpectedLifespanDays: 260,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "STATE",
                WarningThreshold: 1.0,
                CriticalThreshold: 2.0,
                StrainDescription: "Lightning Down-Conductor Grounding Continuity Sensor (~8–9 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "cms",
                ControllerModuleId: $"{turbineId}-RTU-CMS"),

            new(
                SensorId: $"{turbineId}-HEAT-RLY",
                HostEntityId: turbineId,
                Category: "Safety",
                DisplayName: $"Blade Anti-Ice Heater Relay Status ({turbineId})",
                HealthPct: 98.5,
                ExpectedLifespanDays: 280,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "STATE",
                WarningThreshold: 2.0,
                CriticalThreshold: 3.0,
                StrainDescription: "Blade Anti-Ice Thermal Element Contactor Auxiliary Contact (~9 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "rotor",
                ControllerModuleId: $"{turbineId}-PLC-PTCH"),

            new(
                SensorId: $"{turbineId}-NAC-ANEM",
                HostEntityId: turbineId,
                Category: "Weather",
                DisplayName: $"Nacelle Ultrasonic Anemometer ({turbineId})",
                HealthPct: 91.0,
                ExpectedLifespanDays: 45,
                LastServicedDay: startDay,
                IsCriticalControlSensor: true,
                HighMechanicalStrain: true,
                Unit: "m/s",
                WarningThreshold: 14.0,
                CriticalThreshold: 22.0,
                StrainDescription: "High Mechanical Rotor-Wash Wind Strain (~45d short service life)",
                RecommendedServiceIntervalDays: 120,
                ComponentKey: "rotor",
                ControllerModuleId: $"{turbineId}-PLC-PTCH"),

            new(
                SensorId: $"{turbineId}-CONV-DC",
                HostEntityId: turbineId,
                Category: "Electrical",
                DisplayName: $"Converter DC-Link Bus Voltage ({turbineId})",
                HealthPct: 98.0,
                ExpectedLifespanDays: 290,
                LastServicedDay: startDay,
                IsCriticalControlSensor: true,
                HighMechanicalStrain: false,
                Unit: "V DC",
                WarningThreshold: 1220.0,
                CriticalThreshold: 1280.0,
                StrainDescription: "High-Voltage DC-Link Bus Voltage Transducer (~9–10 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "converter",
                ControllerModuleId: $"{turbineId}-PLC-CONV"),

            new(
                SensorId: $"{turbineId}-CONV-PF",
                HostEntityId: turbineId,
                Category: "Electrical",
                DisplayName: $"Grid-Side Inverter Power Factor ({turbineId})",
                HealthPct: 98.5,
                ExpectedLifespanDays: 300,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "PF",
                WarningThreshold: 0.92,
                CriticalThreshold: 0.85,
                ThresholdIsLowerBound: true,
                StrainDescription: "3-Phase Grid Inverter Power-Factor Transducer (~10 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "converter",
                ControllerModuleId: $"{turbineId}-PLC-CONV"),

            new(
                SensorId: $"{turbineId}-CONV-SYNC",
                HostEntityId: turbineId,
                Category: "Electrical",
                DisplayName: $"Grid-Side ANSI 25 Sync Delta Hz ({turbineId})",
                HealthPct: 98.5,
                ExpectedLifespanDays: 300,
                LastServicedDay: startDay,
                IsCriticalControlSensor: true,
                HighMechanicalStrain: false,
                Unit: "Hz",
                WarningThreshold: 0.25,
                CriticalThreshold: 0.60,
                StrainDescription: "ANSI 25 Grid Synchroscope Slip-Frequency Relay (~10 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "converter",
                ControllerModuleId: $"{turbineId}-PLC-CONV"),

            new(
                SensorId: $"{turbineId}-CONV-COOL",
                HostEntityId: turbineId,
                Category: "Electrical",
                DisplayName: $"Converter Liquid-Cooling Loop Temp ({turbineId})",
                HealthPct: 97.5,
                ExpectedLifespanDays: 240,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "°C",
                WarningThreshold: 68.0,
                CriticalThreshold: 82.0,
                StrainDescription: "IGBT Glycol Liquid-Cooling Thermal Loop RTD (~8 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "converter",
                ControllerModuleId: $"{turbineId}-PLC-CONV"),

            new(
                SensorId: $"{turbineId}-PAD-XFMR",
                HostEntityId: turbineId,
                Category: "Electrical",
                DisplayName: $"Pad-Mount GSU Transformer Top-Oil RTD ({turbineId})",
                HealthPct: 98.5,
                ExpectedLifespanDays: 320,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "°C",
                WarningThreshold: 82.0,
                CriticalThreshold: 96.0,
                StrainDescription: "34.5kV Pad-Mount Transformer Top-Oil RTD (~11 mo service life)",
                RecommendedServiceIntervalDays: 365,
                ComponentKey: "converter",
                ControllerModuleId: $"{turbineId}-PLC-CONV"),

            new(
                SensorId: $"{turbineId}-GEN-PHASES",
                HostEntityId: turbineId,
                Category: "Electrical",
                DisplayName: $"Stator Winding Phase Spread Delta ({turbineId})",
                HealthPct: 98.0,
                ExpectedLifespanDays: 280,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "°C",
                WarningThreshold: 8.0,
                CriticalThreshold: 15.0,
                StrainDescription: "Tri-Phase Stator Winding Balance RTD Bridge (~9 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "generator",
                ControllerModuleId: $"{turbineId}-IO-GENR"),

            new(
                SensorId: $"{turbineId}-GEN-BRG-DE",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: $"Generator Drive-End Bearing RTD ({turbineId})",
                HealthPct: 97.0,
                ExpectedLifespanDays: 220,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "°C",
                WarningThreshold: 82.0,
                CriticalThreshold: 95.0,
                StrainDescription: "Generator Drive-End Bearing Temperature RTD (~7 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "generator",
                ControllerModuleId: $"{turbineId}-IO-GENR"),

            new(
                SensorId: $"{turbineId}-GEN-BRG-NDE",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: $"Generator Non-Drive-End Bearing RTD ({turbineId})",
                HealthPct: 97.5,
                ExpectedLifespanDays: 220,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "°C",
                WarningThreshold: 80.0,
                CriticalThreshold: 92.0,
                StrainDescription: "Generator Non-Drive-End Bearing Temperature RTD (~7 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "generator",
                ControllerModuleId: $"{turbineId}-IO-GENR"),

            new(
                SensorId: $"{turbineId}-OIL-DEBRIS",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: isDirectDrive ? $"Main Bearing Grease Wear Debris ({turbineId})" : $"Gearbox Oil Ferrous Wear Debris ({turbineId})",
                HealthPct: 97.0,
                ExpectedLifespanDays: 195,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "ppm",
                WarningThreshold: 65.0,
                CriticalThreshold: 120.0,
                StrainDescription: "Inductive Ferrous Wear Particle Counter (~6–7 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "drivetrain",
                ControllerModuleId: $"{turbineId}-IO-DRVT"),

            new(
                SensorId: $"{turbineId}-OIL-FILT-DP",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: isDirectDrive ? $"Main Bearing Lube Filter ΔP ({turbineId})" : $"Gearbox Oil Filter Diff Pressure ({turbineId})",
                HealthPct: 97.5,
                ExpectedLifespanDays: 210,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "bar",
                WarningThreshold: 1.6,
                CriticalThreshold: 2.4,
                StrainDescription: "Inline Oil Filtration Differential-Pressure Transmitter (~7 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "drivetrain",
                ControllerModuleId: $"{turbineId}-IO-DRVT"),

            new(
                SensorId: $"{turbineId}-PITCH-ASYM",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: $"Per-Blade Pitch Encoder Asymmetry B1/B2/B3 ({turbineId})",
                HealthPct: 95.0,
                ExpectedLifespanDays: 95,
                LastServicedDay: startDay,
                IsCriticalControlSensor: true,
                HighMechanicalStrain: true,
                Unit: "deg Δ",
                WarningThreshold: 1.5,
                CriticalThreshold: 3.0,
                StrainDescription: "Rotating Hub 3-Blade Optical Pitch Comparator (~3 mo high-cycle life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "rotor",
                ControllerModuleId: $"{turbineId}-PLC-PTCH"),

            new(
                SensorId: $"{turbineId}-PITCH-RESV",
                HostEntityId: turbineId,
                Category: "Safety",
                DisplayName: $"Emergency Pitch Backup Reserve ({turbineId})",
                HealthPct: 97.5,
                ExpectedLifespanDays: 210,
                LastServicedDay: startDay,
                IsCriticalControlSensor: true,
                HighMechanicalStrain: false,
                Unit: "%",
                WarningThreshold: 75.0,
                CriticalThreshold: 55.0,
                ThresholdIsLowerBound: true,
                StrainDescription: "Hub Pitch Nitrogen Accumulator / Ultracap Emergency Feather Reserve (~7 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "rotor",
                ControllerModuleId: $"{turbineId}-PLC-PTCH"),

            new(
                SensorId: $"{turbineId}-BLD-STRAIN",
                HostEntityId: turbineId,
                Category: "Mechanical",
                DisplayName: $"Blade Root Fiber-Optic Strain Gauge ({turbineId})",
                HealthPct: 94.5,
                ExpectedLifespanDays: 105,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: true,
                Unit: "µε",
                WarningThreshold: 1400.0,
                CriticalThreshold: 1900.0,
                StrainDescription: "Cyclic Flapwise/Edgewise Blade Root Fiber-Bragg Strain Array (~3.5 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "rotor",
                ControllerModuleId: $"{turbineId}-PLC-PTCH"),

            new(
                SensorId: $"{turbineId}-LPS-CNT",
                HostEntityId: turbineId,
                Category: "Safety",
                DisplayName: $"Lightning Protection (LPS) Strike Counter ({turbineId})",
                HealthPct: 99.0,
                ExpectedLifespanDays: 365,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "strikes",
                WarningThreshold: 3.0,
                CriticalThreshold: 6.0,
                StrainDescription: "Tower-Base Inductive Down-Conductor Lightning Impulse Counter (~12 mo service life)",
                RecommendedServiceIntervalDays: 365,
                ComponentKey: "cms",
                ControllerModuleId: $"{turbineId}-RTU-CMS"),

            new(
                SensorId: $"{turbineId}-AIR-FILT",
                HostEntityId: turbineId,
                Category: "Safety",
                DisplayName: $"Nacelle Intake Air Filter ΔP Monitor ({turbineId})",
                HealthPct: 97.5,
                ExpectedLifespanDays: 230,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "Pa",
                WarningThreshold: 220.0,
                CriticalThreshold: 340.0,
                StrainDescription: "Nacelle Louver Intake Differential Pressure & Dust/Smoke Fouling Sensor (~7–8 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "seal",
                ControllerModuleId: $"{turbineId}-IO-NENV"),

            // BL-033: Synchronized FAA/ICAO Aviation Obstruction Lighting Strobe (~300d lifespan)
            new(
                SensorId: $"{turbineId}-AVIA-LGT",
                HostEntityId: turbineId,
                Category: "Safety",
                DisplayName: $"FAA/ICAO Aviation Obstruction Beacon ({turbineId})",
                HealthPct: 99.0,
                ExpectedLifespanDays: 300,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "status",
                WarningThreshold: 1.0,
                CriticalThreshold: 2.0,
                StrainDescription: "Synchronized Red/White Nacelle Aviation Strobe & Photocell (~10 mo service life; 48h FAA repair grace)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "cms",
                ControllerModuleId: $"{turbineId}-RTU-CMS"),

            // BL-063: Electro-Thermal Blade Heater Cumulative Runtime Hour Meter (heater-equipped models only)
            new(
                SensorId: $"{turbineId}-HTR-HRS",
                HostEntityId: turbineId,
                Category: "Safety",
                DisplayName: $"Blade Heater Runtime Hours ({turbineId})",
                HealthPct: 99.0,
                ExpectedLifespanDays: 330,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "hr",
                WarningThreshold: 720.0,
                CriticalThreshold: 1440.0,
                StrainDescription: "Blade Anti-Ice Contactor Cumulative Runtime Hour Meter (~11 mo service life)",
                RecommendedServiceIntervalDays: 90,
                ComponentKey: "cms",
                ControllerModuleId: $"{turbineId}-RTU-CMS"),

            // BL-064: Active Nacelle HVAC Chiller Runtime Hour Meter (ACTIVE_HVAC_CHILLER models only)
            new(
                SensorId: $"{turbineId}-HVAC-HRS",
                HostEntityId: turbineId,
                Category: "Safety",
                DisplayName: $"Nacelle HVAC Chiller Runtime Hours ({turbineId})",
                HealthPct: 99.0,
                ExpectedLifespanDays: 330,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "hr",
                WarningThreshold: 720.0,
                CriticalThreshold: 1440.0,
                StrainDescription: "Active Nacelle Chiller Compressor Runtime Hour Meter (~11 mo service life)",
                RecommendedServiceIntervalDays: 90,
                ComponentKey: "seal",
                ControllerModuleId: $"{turbineId}-IO-NENV"),

            // BL-072: Converter Reactive Power Output Transducer (MVAr, reactive-capable models only)
            new(
                SensorId: $"{turbineId}-CONV-MVAR",
                HostEntityId: turbineId,
                Category: "Electrical",
                DisplayName: $"Converter Reactive Power Output ({turbineId})",
                HealthPct: 99.0,
                ExpectedLifespanDays: 320,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "MVAr",
                WarningThreshold: 3.5,
                CriticalThreshold: 5.5,
                StrainDescription: "Grid-Side Converter Reactive Power / STATCOM Transducer (~10–11 mo service life)",
                RecommendedServiceIntervalDays: 180,
                ComponentKey: "converter",
                ControllerModuleId: $"{turbineId}-PLC-CONV"),

            // BL-074: External Yaw Control Storm Backup Battery SoC Monitor (equipped/retrofitted models only)
            new(
                SensorId: $"{turbineId}-YAW-BATT",
                HostEntityId: turbineId,
                Category: "Safety",
                DisplayName: $"Yaw Backup Battery State of Charge ({turbineId})",
                HealthPct: 99.0,
                ExpectedLifespanDays: 300,
                LastServicedDay: startDay,
                IsCriticalControlSensor: false,
                HighMechanicalStrain: false,
                Unit: "%",
                WarningThreshold: 35.0,
                CriticalThreshold: 15.0,
                ThresholdIsLowerBound: true,
                StrainDescription: "External Storm Yaw Backup Battery Pack BMS SoC Monitor (~10 mo service life)",
                RecommendedServiceIntervalDays: 90,
                ComponentKey: "yaw",
                ControllerModuleId: $"{turbineId}-PLC-YAWN")
        };

        if (!includeOilDebris)
        {
            list.RemoveAll(s => s.SensorId.EndsWith("-OIL-DEBRIS", StringComparison.OrdinalIgnoreCase));
        }

        if (!includeIntakeFilter)
        {
            list.RemoveAll(s => s.SensorId.EndsWith("-AIR-FILT", StringComparison.OrdinalIgnoreCase));
        }

        if (!includeBladeHeaters)
        {
            list.RemoveAll(s => s.SensorId.EndsWith("-HTR-HRS", StringComparison.OrdinalIgnoreCase));
        }

        if (!includeActiveHvac)
        {
            list.RemoveAll(s => s.SensorId.EndsWith("-HVAC-HRS", StringComparison.OrdinalIgnoreCase));
        }

        if (!includeReactiveMvar)
        {
            list.RemoveAll(s => s.SensorId.EndsWith("-CONV-MVAR", StringComparison.OrdinalIgnoreCase));
        }

        if (!includeYawBattery)
        {
            list.RemoveAll(s => s.SensorId.EndsWith("-YAW-BATT", StringComparison.OrdinalIgnoreCase));
        }

        return list;
    }

    /// <summary>
    /// Ensures all canonical turbine sensors exist without overwriting existing persisted health records
    /// (preserving forward-compatibility when loading older save slots and backfilling missing ComponentKey values).
    /// </summary>
    public static List<SensorHealthRecord> EnsureAllTurbineSensors(
        IReadOnlyList<SensorHealthRecord>? existing,
        string turbineId,
        DrivetrainArchetype archetype,
        int startDay = 1,
        TurbineModelCapabilities? capabilities = null) =>
        EnsureSensorsMerged(existing, CreateDefaultTurbineSensors(turbineId, archetype, startDay, capabilities));

    public static IReadOnlyList<SensorHealthRecord> CreateDefaultWeatherSensors(int startDay = 1) =>
    [
        new(
            SensorId: "MET-001-ANEM-90",
            HostEntityId: "MET-001",
            Category: "Weather",
            DisplayName: "Met Mast #1 Hub Wind Speed (90m)",
            HealthPct: 92.0,
            ExpectedLifespanDays: 52,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: true,
            Unit: "m/s",
            WarningThreshold: 14.0,
            CriticalThreshold: 22.0,
            StrainDescription: "Exposed 90m Ultrasonic Wind Speed Sensor (~50d short service life)",
            RecommendedServiceIntervalDays: 120,
            ComponentKey: "site-wind",
            ControllerModuleId: "MET-001-RTU"),

        new(
            SensorId: "MET-001-VANE-90",
            HostEntityId: "MET-001",
            Category: "Weather",
            DisplayName: "Met Mast #1 Hub Wind Direction Vane",
            HealthPct: 95.0,
            ExpectedLifespanDays: 85,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: true,
            Unit: "deg",
            WarningThreshold: 360.0,
            CriticalThreshold: 360.0,
            StrainDescription: "Exposed 90m Potentiometric Wind Direction Vane (~85d service life)",
            RecommendedServiceIntervalDays: 120,
            ComponentKey: "site-wind",
            ControllerModuleId: "MET-001-RTU"),

        new(
            SensorId: "MET-001-ANEM-40",
            HostEntityId: "MET-001",
            Category: "Weather",
            DisplayName: "Met Mast #1 Lower Wind Speed (40m)",
            HealthPct: 95.0,
            ExpectedLifespanDays: 68,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: true,
            Unit: "m/s",
            WarningThreshold: 14.0,
            CriticalThreshold: 22.0,
            StrainDescription: "Exposed 40m Lower Mast Anemometer (~65d service life)",
            RecommendedServiceIntervalDays: 120,
            ComponentKey: "site-wind",
            ControllerModuleId: "MET-001-RTU"),

        new(
            SensorId: "MET-002-LIDAR",
            HostEntityId: "MET-002",
            Category: "Weather",
            DisplayName: "Site LiDAR Mean Wind Speed Profiler",
            HealthPct: 98.0,
            ExpectedLifespanDays: 225,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "m/s",
            WarningThreshold: 14.0,
            CriticalThreshold: 22.0,
            StrainDescription: "Optical Doppler Mean Wind Speed Profiler (~7–8 mo service life)",
            RecommendedServiceIntervalDays: 120,
            ComponentKey: "site-wind",
            ControllerModuleId: "MET-002-RTU"),

        new(
            SensorId: "MET-002-GUST",
            HostEntityId: "MET-002",
            Category: "Weather",
            DisplayName: "Site LiDAR Peak Wind Gust Sensor",
            HealthPct: 98.0,
            ExpectedLifespanDays: 225,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "m/s",
            WarningThreshold: 18.0,
            CriticalThreshold: 26.0,
            StrainDescription: "High-Rate Optical Doppler Peak Gust Channel (~7–8 mo service life)",
            RecommendedServiceIntervalDays: 120,
            ComponentKey: "site-wind",
            ControllerModuleId: "MET-002-RTU"),

        new(
            SensorId: "MET-001-TEMP",
            HostEntityId: "MET-001",
            Category: "Weather",
            DisplayName: "Site Ambient Air Temperature Probe",
            HealthPct: 99.0,
            ExpectedLifespanDays: 280,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "°C",
            WarningThreshold: 35.0,
            CriticalThreshold: 45.0,
            StrainDescription: "Aspirated Meteorological Platinum RTD (~9 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "site-atmo",
            ControllerModuleId: "MET-001-RTU"),

        new(
            SensorId: "MET-001-BARO",
            HostEntityId: "MET-001",
            Category: "Weather",
            DisplayName: "Site Barometric Pressure Sensor",
            HealthPct: 99.0,
            ExpectedLifespanDays: 320,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "hPa",
            WarningThreshold: 985.0,
            CriticalThreshold: 965.0,
            ThresholdIsLowerBound: true,
            StrainDescription: "Silicon-Diaphragm Barometric Pressure Transducer (~10–11 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "site-atmo",
            ControllerModuleId: "MET-001-RTU"),

        new(
            SensorId: "MET-001-HUMID",
            HostEntityId: "MET-001",
            Category: "Weather",
            DisplayName: "Site Relative Humidity Hygrometer",
            HealthPct: 98.0,
            ExpectedLifespanDays: 240,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "%",
            WarningThreshold: 88.0,
            CriticalThreshold: 96.0,
            StrainDescription: "Aspirated Capacitive Relative Humidity Hygrometer (~8 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "site-atmo",
            ControllerModuleId: "MET-001-RTU"),

        new(
            SensorId: "MET-001-DENS",
            HostEntityId: "MET-001",
            Category: "Weather",
            DisplayName: "Site Air Density Transmitter",
            HealthPct: 99.0,
            ExpectedLifespanDays: 300,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "kg/m³",
            WarningThreshold: 1.05,
            CriticalThreshold: 0.95,
            ThresholdIsLowerBound: true,
            StrainDescription: "Met-Tower Air Density Telemetry Channel (~10 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "site-atmo",
            ControllerModuleId: "MET-001-RTU"),

        new(
            SensorId: "MET-001-AVIAN-RDR",
            HostEntityId: "MET-001",
            Category: "Weather",
            DisplayName: "Avian / Raptor Surveillance Radar",
            HealthPct: 98.0,
            ExpectedLifespanDays: 240,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "% density",
            WarningThreshold: 55.0,
            CriticalThreshold: 85.0,
            StrainDescription: "X-Band Vertical & Horizontal Avian Migration Radar (~8 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "site-atmo",
            ControllerModuleId: "MET-001-RTU"),

        new(
            SensorId: "MET-001-BAT-DET",
            HostEntityId: "MET-001",
            Category: "Weather",
            DisplayName: "Ultrasonic Acoustic Bat Detector",
            HealthPct: 97.5,
            ExpectedLifespanDays: 210,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "% activity",
            WarningThreshold: 55.0,
            CriticalThreshold: 85.0,
            StrainDescription: "Nacelle-Height Ultrasonic Echolocation Microphone Array (~7 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "site-atmo",
            ControllerModuleId: "MET-001-RTU"),

        new(
            SensorId: "MET-002-ICE",
            HostEntityId: "MET-002",
            Category: "Weather",
            DisplayName: "Ultrasonic Rime-Ice Detector",
            HealthPct: 96.0,
            ExpectedLifespanDays: 145,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: true,
            Unit: "% risk",
            WarningThreshold: 30.0,
            CriticalThreshold: 70.0,
            StrainDescription: "Heated Exposed Vibrating Probe (~5 mo service life)",
            RecommendedServiceIntervalDays: 120,
            ComponentKey: "site-atmo",
            ControllerModuleId: "MET-002-RTU"),

        new(
            SensorId: "MET-001-RAIN",
            HostEntityId: "MET-001",
            Category: "Weather",
            DisplayName: "Tipping-Bucket Rain Gauge",
            HealthPct: 97.0,
            ExpectedLifespanDays: 240,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "mm/h",
            WarningThreshold: 5.0,
            CriticalThreshold: 12.0,
            StrainDescription: "Mechanical Tipping-Bucket Collector (~8 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "site-atmo",
            ControllerModuleId: "MET-001-RTU"),

        new(
            SensorId: "CLV-001-FLOOD",
            HostEntityId: "CLV-001",
            Category: "Weather",
            DisplayName: "South Culvert Flood Water Depth Sensor",
            HealthPct: 97.0,
            ExpectedLifespanDays: 190,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "mm",
            WarningThreshold: 200.0,
            CriticalThreshold: 350.0,
            StrainDescription: "Culvert Water-Depth Ultrasonic Level Sensor (~6 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "site-roads",
            ControllerModuleId: "CLV-001-RTU"),

        // Onshore Perimeter Security (Terrain-Obscured West & East Fences: PIDS + Radar + Buried Seismic)
        new(
            SensorId: "FNC-001-PIDS",
            HostEntityId: "FNC-001",
            Category: "Security",
            DisplayName: "West Fence Fiber-Optic PIDS",
            HealthPct: 97.5,
            ExpectedLifespanDays: 240,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "Fence-Mounted Fiber Vibration PIDS (West Boundary, -280m, 560m) (~8 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "perimeter-pids",
            ControllerModuleId: "FNC-001-PIDS-PNL"),

        new(
            SensorId: "FNC-001-RADAR",
            HostEntityId: "FNC-001",
            Category: "Security",
            DisplayName: "West Perimeter Surveillance Radar",
            HealthPct: 98.0,
            ExpectedLifespanDays: 270,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "Terrain-Penetrating Perimeter Doppler Radar (West Boundary, -280m, 560m) (~9 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "perimeter-pids",
            ControllerModuleId: "FNC-001-PIDS-PNL"),

        new(
            SensorId: "FNC-001-SEISMIC",
            HostEntityId: "FNC-001",
            Category: "Security",
            DisplayName: "West Fence Buried Seismic Array",
            HealthPct: 98.5,
            ExpectedLifespanDays: 320,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "Buried 0.6m Geophone Tunneling Detector (West Boundary, -280m, 560m) (~10–11 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "perimeter-pids",
            ControllerModuleId: "FNC-001-PIDS-PNL"),

        new(
            SensorId: "FNC-002-PIDS",
            HostEntityId: "FNC-002",
            Category: "Security",
            DisplayName: "East Fence Fiber-Optic PIDS",
            HealthPct: 97.5,
            ExpectedLifespanDays: 240,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "Fence-Mounted Fiber Vibration PIDS (East Boundary, 1640m, 600m) (~8 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "perimeter-pids",
            ControllerModuleId: "FNC-002-PIDS-PNL"),

        new(
            SensorId: "FNC-002-RADAR",
            HostEntityId: "FNC-002",
            Category: "Security",
            DisplayName: "East Perimeter Surveillance Radar",
            HealthPct: 98.0,
            ExpectedLifespanDays: 270,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "Terrain-Penetrating Perimeter Doppler Radar (East Boundary, 1640m, 600m) (~9 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "perimeter-pids",
            ControllerModuleId: "FNC-002-PIDS-PNL"),

        new(
            SensorId: "FNC-002-SEISMIC",
            HostEntityId: "FNC-002",
            Category: "Security",
            DisplayName: "East Fence Buried Seismic Array",
            HealthPct: 98.5,
            ExpectedLifespanDays: 320,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "Buried 0.6m Geophone Tunneling Detector (East Boundary, 1640m, 600m) (~10–11 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "perimeter-pids",
            ControllerModuleId: "FNC-002-PIDS-PNL"),

        // High Foot-Traffic South & North Entry Gates + Admin HQ Security + Lateral OT-IDS Core
        new(
            SensorId: "GAT-001-PACS",
            HostEntityId: "GAT-001",
            Category: "Security",
            DisplayName: "South Entry Gate Contact Sensor",
            HealthPct: 98.0,
            ExpectedLifespanDays: 280,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "Main Entry Gate Magnetic Position Contact (South Boundary, 520m, -340m) (~9 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "site-gates",
            ControllerModuleId: "GAT-001-PACS-PNL"),

        new(
            SensorId: "GAT-002-PACS",
            HostEntityId: "GAT-002",
            Category: "Security",
            DisplayName: "North Service Gate Contact Sensor",
            HealthPct: 98.0,
            ExpectedLifespanDays: 280,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "North Utility Gate Magnetic Position Contact (North Boundary, 620m, 1480m) (~9 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "site-gates",
            ControllerModuleId: "GAT-001-PACS-PNL"),

        new(
            SensorId: "ADM-001-PACS",
            HostEntityId: "ADM-001",
            Category: "Security",
            DisplayName: "Admin HQ Main Door Contact Sensor",
            HealthPct: 99.0,
            ExpectedLifespanDays: 330,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "Exterior Main Door Balanced Magnetic Contact (South-Central, 520m, -180m) (~11 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "admin-security",
            ControllerModuleId: "ADM-001-PACS-PNL"),

        new(
            SensorId: "ADM-001-BIOM",
            HostEntityId: "ADM-001",
            Category: "Security",
            DisplayName: "Admin HQ Biometric Access Reader",
            HealthPct: 99.0,
            ExpectedLifespanDays: 310,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "Hardened Biometric Entry Reader (Blocks ~95% Unauthorized Entry While Online, 520m, -180m)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "admin-security",
            ControllerModuleId: "ADM-001-PACS-PNL"),

        new(
            SensorId: "ADM-001-GLASS",
            HostEntityId: "ADM-001",
            Category: "Security",
            DisplayName: "Admin HQ Acoustic Glass-Break Array",
            HealthPct: 99.0,
            ExpectedLifespanDays: 350,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "Perimeter Glazing Acoustic Shatter Sensor (South-Central, 520m, -180m) (~12 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "admin-security",
            ControllerModuleId: "ADM-001-PACS-PNL"),

        new(
            SensorId: "ADM-001-OT-IDS",
            HostEntityId: "ADM-001",
            Category: "Security",
            DisplayName: "Admin SCADA Core Lateral OT-IDS Probe",
            HealthPct: 99.5,
            ExpectedLifespanDays: 365,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "Passive Deep-Packet OT Network Intrusion Probe (SCADA Core Switch, 520m, -180m)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "ot-cybersecurity",
            ControllerModuleId: "ADM-001-IDS-GW")
    ];

    /// <summary>
    /// Ensures all canonical site weather sensors exist without overwriting existing persisted health records
    /// (preserving forward-compatibility when loading older save slots).
    /// </summary>
    public static List<SensorHealthRecord> EnsureAllWeatherSensors(IReadOnlyList<SensorHealthRecord>? existing, int startDay = 1) =>
        EnsureSensorsMerged(existing, CreateDefaultWeatherSensors(startDay));

    public static IReadOnlyList<SensorHealthRecord> CreateDefaultPlantSensors(int startDay = 1) =>
    [
        new(
            SensorId: "SUB-001-POI-MW",
            HostEntityId: "SUB-001",
            Category: "Grid / BESS",
            DisplayName: "138 kV POI Revenue Meter (MW)",
            HealthPct: 99.0,
            ExpectedLifespanDays: 360,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "MW",
            WarningThreshold: 22.0,
            CriticalThreshold: 28.0,
            StrainDescription: "Substation Control-House Active Power Revenue Meter (~12 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "substation-poi",
            ControllerModuleId: "SUB-001-IED-POI"),

        new(
            SensorId: "SUB-001-POI-HZ",
            HostEntityId: "SUB-001",
            Category: "Grid / BESS",
            DisplayName: "138 kV POI Grid Frequency Meter",
            HealthPct: 99.5,
            ExpectedLifespanDays: 365,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "Hz",
            WarningThreshold: 60.20,
            CriticalThreshold: 60.50,
            StrainDescription: "Substation Precision Grid Frequency Transducer (~12 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "substation-poi",
            ControllerModuleId: "SUB-001-IED-POI"),

        // --- SINGLE-VALUE BESS SYSTEM SENSORS (STRICTLY 1 VALUE PER SENSOR) ---
        new(
            SensorId: "BES-001-SYS-CAP",
            HostEntityId: "BES-001",
            Category: "Grid / BESS",
            DisplayName: "BESS System Usable Capacity",
            HealthPct: 99.0,
            ExpectedLifespanDays: 365,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "kWh",
            WarningThreshold: 0.0,
            CriticalThreshold: 0.0,
            StrainDescription: "Master BMS Aggregated Usable Rack Capacity Channel (~12 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "bess-bank",
            ControllerModuleId: "BES-001-PLC-BMS"),

        new(
            SensorId: "BES-001-SYS-STORED",
            HostEntityId: "BES-001",
            Category: "Grid / BESS",
            DisplayName: "BESS System Stored Energy",
            HealthPct: 99.0,
            ExpectedLifespanDays: 365,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "kWh",
            WarningThreshold: 0.0,
            CriticalThreshold: 0.0,
            StrainDescription: "Master BMS Aggregated Stored Energy Channel (~12 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "bess-bank",
            ControllerModuleId: "BES-001-PLC-BMS"),

        new(
            SensorId: "BES-001-SYS-SOC",
            HostEntityId: "BES-001",
            Category: "Grid / BESS",
            DisplayName: "BESS System State of Charge",
            HealthPct: 98.5,
            ExpectedLifespanDays: 330,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "%",
            WarningThreshold: 20.0,
            CriticalThreshold: 10.0,
            ThresholdIsLowerBound: true,
            StrainDescription: "Master BMS Coulomb-Counted System SoC Channel (~11 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "bess-bank",
            ControllerModuleId: "BES-001-PLC-BMS"),

        new(
            SensorId: "BES-001-SYS-CHG-A",
            HostEntityId: "BES-001",
            Category: "Grid / BESS",
            DisplayName: "BESS System Charge Current",
            HealthPct: 98.5,
            ExpectedLifespanDays: 330,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "A",
            WarningThreshold: 9000.0,
            CriticalThreshold: 12000.0,
            StrainDescription: "Hall-Effect Main DC Bus Charge Shunt (~11 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "bess-bank",
            ControllerModuleId: "BES-001-PLC-BMS"),

        new(
            SensorId: "BES-001-SYS-DIS-A",
            HostEntityId: "BES-001",
            Category: "Grid / BESS",
            DisplayName: "BESS System Discharge Current",
            HealthPct: 98.5,
            ExpectedLifespanDays: 330,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "A",
            WarningThreshold: 9000.0,
            CriticalThreshold: 12000.0,
            StrainDescription: "Hall-Effect Main DC Bus Discharge Shunt (~11 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "bess-bank",
            ControllerModuleId: "BES-001-PLC-BMS"),

        new(
            SensorId: "BES-001-SYS-TEMP",
            HostEntityId: "BES-001",
            Category: "Grid / BESS",
            DisplayName: "BESS System Average Temperature",
            HealthPct: 98.5,
            ExpectedLifespanDays: 330,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "°C",
            WarningThreshold: 38.0,
            CriticalThreshold: 48.0,
            StrainDescription: "Master BMS Rack Thermal Averaging Channel (~11 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "bess-bank",
            ControllerModuleId: "BES-001-PLC-BMS"),

        new(
            SensorId: "BES-001-SYS-VOLT",
            HostEntityId: "BES-001",
            Category: "Grid / BESS",
            DisplayName: "BESS System Average Voltage",
            HealthPct: 98.5,
            ExpectedLifespanDays: 330,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "V DC",
            WarningThreshold: 1450.0,
            CriticalThreshold: 1500.0,
            StrainDescription: "Main DC Bus Voltage Transducer (~11 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "bess-bank",
            ControllerModuleId: "BES-001-PLC-BMS"),

        new(
            SensorId: "BES-001-PCS-PF",
            HostEntityId: "BES-001",
            Category: "Electrical",
            DisplayName: "BESS PCS Power Factor Meter",
            HealthPct: 98.5,
            ExpectedLifespanDays: 300,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "PF",
            WarningThreshold: 0.92,
            CriticalThreshold: 0.85,
            ThresholdIsLowerBound: true,
            StrainDescription: "PCS AC-Side Power Factor Transducer (~10 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "bess-pcs",
            ControllerModuleId: "BES-001-PLC-PCS"),

        new(
            SensorId: "BES-001-OFFGAS-H2",
            HostEntityId: "BES-001",
            Category: "Safety",
            DisplayName: "BESS Hydrogen (H₂) Off-Gas Detector",
            HealthPct: 99.0,
            ExpectedLifespanDays: 240,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "ppm",
            WarningThreshold: 25.0,
            CriticalThreshold: 100.0,
            StrainDescription: "Electrochemical Hydrogen Early Venting Detector (~8 mo calibration)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "bess-safety",
            ControllerModuleId: "BES-001-RTU-SAFE"),

        new(
            SensorId: "BES-001-OFFGAS-CO",
            HostEntityId: "BES-001",
            Category: "Safety",
            DisplayName: "BESS Carbon Monoxide (CO) Off-Gas Detector",
            HealthPct: 99.0,
            ExpectedLifespanDays: 240,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "ppm",
            WarningThreshold: 35.0,
            CriticalThreshold: 120.0,
            StrainDescription: "Electrochemical Carbon Monoxide Thermal Venting Detector (~8 mo calibration)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "bess-safety",
            ControllerModuleId: "BES-001-RTU-SAFE"),

        new(
            SensorId: "BES-001-HVAC-TMP",
            HostEntityId: "BES-001",
            Category: "Safety",
            DisplayName: "BESS Container HVAC Supply Temp",
            HealthPct: 97.0,
            ExpectedLifespanDays: 210,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "°C",
            WarningThreshold: 34.0,
            CriticalThreshold: 42.0,
            StrainDescription: "Container Glycol Chiller Supply Temperature RTD (~7 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "bess-safety",
            ControllerModuleId: "BES-001-RTU-SAFE"),

        new(
            SensorId: "BES-001-DC-IMD",
            HostEntityId: "BES-001",
            Category: "Electrical",
            DisplayName: "BESS DC Insulation Resistance (IMD)",
            HealthPct: 99.0,
            ExpectedLifespanDays: 350,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "MΩ",
            WarningThreshold: 100.0,
            CriticalThreshold: 25.0,
            ThresholdIsLowerBound: true,
            StrainDescription: "Active DC Ground-Isolation Relay (~12 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "bess-pcs",
            ControllerModuleId: "BES-001-PLC-PCS"),

        // --- SUBSTATION, SWITCHYARD, FEEDERS & BLACK-START AUX (STRICTLY SINGLE-VALUE) ---
        new(
            SensorId: "SUB-001-XFMR-OIL",
            HostEntityId: "SUB-001",
            Category: "Electrical",
            DisplayName: "138 kV Main XFMR Top-Oil Temp RTD",
            HealthPct: 98.5,
            ExpectedLifespanDays: 340,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "°C",
            WarningThreshold: 82.0,
            CriticalThreshold: 98.0,
            StrainDescription: "Main Step-Up Transformer Top-Oil Immersion RTD (~11 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "substation-xfmr",
            ControllerModuleId: "SUB-001-RTU-XFMR"),

        new(
            SensorId: "SUB-001-XFMR-WDG",
            HostEntityId: "SUB-001",
            Category: "Electrical",
            DisplayName: "138 kV Main XFMR Winding Hotspot RTD",
            HealthPct: 98.5,
            ExpectedLifespanDays: 340,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "°C",
            WarningThreshold: 92.0,
            CriticalThreshold: 110.0,
            StrainDescription: "Main Step-Up Transformer Fiber-Optic Winding Hotspot RTD (~11 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "substation-xfmr",
            ControllerModuleId: "SUB-001-RTU-XFMR"),

        new(
            SensorId: "SUB-001-XFMR-DGA",
            HostEntityId: "SUB-001",
            Category: "Electrical",
            DisplayName: "138 kV Main XFMR Dissolved Gas (DGA H₂)",
            HealthPct: 98.0,
            ExpectedLifespanDays: 300,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "ppm",
            WarningThreshold: 120.0,
            CriticalThreshold: 300.0,
            StrainDescription: "Online Dissolved Hydrogen Gas Analyzer (~10 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "substation-xfmr",
            ControllerModuleId: "SUB-001-RTU-XFMR"),

        new(
            SensorId: "SUB-001-XFMR-BUCH",
            HostEntityId: "SUB-001",
            Category: "Safety",
            DisplayName: "138 kV Main XFMR Buchholz Gas Relay",
            HealthPct: 99.0,
            ExpectedLifespanDays: 365,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "Conservator Tank Buchholz Gas Accumulation Trip Relay (~12 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "substation-xfmr",
            ControllerModuleId: "SUB-001-RTU-XFMR"),

        new(
            SensorId: "SUB-001-BRK-SF6",
            HostEntityId: "SUB-001",
            Category: "Safety",
            DisplayName: "138 kV Main Breaker SF₆ Gas Pressure",
            HealthPct: 99.0,
            ExpectedLifespanDays: 365,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "bar",
            WarningThreshold: 5.5,
            CriticalThreshold: 5.0,
            ThresholdIsLowerBound: true,
            StrainDescription: "HV Circuit-Breaker SF₆ Density Transmitter (~12 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "substation-poi",
            ControllerModuleId: "SUB-001-IED-POI"),

        new(
            SensorId: "SUB-001-POI-SYNC",
            HostEntityId: "SUB-001",
            Category: "Grid / BESS",
            DisplayName: "POI ANSI 25 Synchroscope Delta Hz",
            HealthPct: 99.0,
            ExpectedLifespanDays: 365,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "Hz",
            WarningThreshold: 0.15,
            CriticalThreshold: 0.50,
            StrainDescription: "Substation ANSI 25 Sync-Check Slip Frequency Relay (~12 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "substation-poi",
            ControllerModuleId: "SUB-001-IED-POI"),

        new(
            SensorId: "SUB-001-POI-PF",
            HostEntityId: "SUB-001",
            Category: "Grid / BESS",
            DisplayName: "138 kV POI Power Factor Meter",
            HealthPct: 99.0,
            ExpectedLifespanDays: 365,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "PF",
            WarningThreshold: 0.92,
            CriticalThreshold: 0.85,
            ThresholdIsLowerBound: true,
            StrainDescription: "Substation 138 kV Interconnection Power Factor Meter (~12 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "substation-poi",
            ControllerModuleId: "SUB-001-IED-POI"),

        new(
            SensorId: "FDR-001-PWR",
            HostEntityId: "FDR-001",
            Category: "Electrical",
            DisplayName: "34.5 kV Collector Feeder A Power Meter",
            HealthPct: 98.0,
            ExpectedLifespanDays: 310,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "MW",
            WarningThreshold: 18.0,
            CriticalThreshold: 24.0,
            StrainDescription: "34.5kV Collector Feeder A Active Power Transducer (~10 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "mv-feeder",
            ControllerModuleId: "FDR-001-IED"),

        new(
            SensorId: "FDR-001-CURR",
            HostEntityId: "FDR-001",
            Category: "Electrical",
            DisplayName: "34.5 kV Collector Feeder A Current CT",
            HealthPct: 98.5,
            ExpectedLifespanDays: 320,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "A",
            WarningThreshold: 320.0,
            CriticalThreshold: 450.0,
            StrainDescription: "34.5kV Collector Feeder A Current Transformer (~10–11 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "mv-feeder",
            ControllerModuleId: "FDR-001-IED"),

        new(
            SensorId: "FDR-002-PWR",
            HostEntityId: "FDR-002",
            Category: "Electrical",
            DisplayName: "34.5 kV Collector Feeder B Power Meter",
            HealthPct: 98.0,
            ExpectedLifespanDays: 310,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "MW",
            WarningThreshold: 18.0,
            CriticalThreshold: 24.0,
            StrainDescription: "34.5kV Collector Feeder B Active Power Transducer (~10 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "mv-feeder",
            ControllerModuleId: "FDR-002-IED"),

        new(
            SensorId: "FDR-002-CURR",
            HostEntityId: "FDR-002",
            Category: "Electrical",
            DisplayName: "34.5 kV Collector Feeder B Current CT",
            HealthPct: 98.5,
            ExpectedLifespanDays: 320,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "A",
            WarningThreshold: 320.0,
            CriticalThreshold: 450.0,
            StrainDescription: "34.5kV Collector Feeder B Current Transformer (~10–11 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "mv-feeder",
            ControllerModuleId: "FDR-002-IED"),

        new(
            SensorId: "SUB-001-DC-125V",
            HostEntityId: "SUB-001",
            Category: "Electrical",
            DisplayName: "Station 125 V DC Control Bus Voltage",
            HealthPct: 99.0,
            ExpectedLifespanDays: 340,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "V DC",
            WarningThreshold: 118.0,
            CriticalThreshold: 108.0,
            ThresholdIsLowerBound: true,
            StrainDescription: "Control-House Protection Relay 125 V DC Bus Voltmeter (~12 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "station-aux",
            ControllerModuleId: "SUB-001-RTU-AUX"),

        new(
            SensorId: "SUB-001-AUX-DSL",
            HostEntityId: "SUB-001",
            Category: "Grid / BESS",
            DisplayName: "Black-Start Diesel Fuel Level",
            HealthPct: 98.0,
            ExpectedLifespanDays: 260,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "%",
            WarningThreshold: 30.0,
            CriticalThreshold: 12.0,
            ThresholdIsLowerBound: true,
            StrainDescription: "Standby Generator Ultrasonic Fuel Tank Level Probe (~9 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "station-aux",
            ControllerModuleId: "SUB-001-RTU-AUX"),

        new(
            SensorId: "SUB-001-DSL-TEMP",
            HostEntityId: "SUB-001",
            Category: "Grid / BESS",
            DisplayName: "Backup Diesel Coolant Temperature",
            HealthPct: 98.0,
            ExpectedLifespanDays: 300,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "°C",
            WarningThreshold: 96.0,
            CriticalThreshold: 105.0,
            ThresholdIsLowerBound: false,
            StrainDescription: "Backup Diesel Engine Jacket Coolant RTD (~10 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "station-aux",
            ControllerModuleId: "SUB-001-RTU-AUX"),

        new(
            SensorId: "SUB-001-DSL-OILP",
            HostEntityId: "SUB-001",
            Category: "Grid / BESS",
            DisplayName: "Backup Diesel Oil Pressure",
            HealthPct: 98.0,
            ExpectedLifespanDays: 280,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "bar",
            WarningThreshold: 2.6,
            CriticalThreshold: 1.8,
            ThresholdIsLowerBound: true,
            StrainDescription: "Backup Diesel Lube Oil Gallery Pressure Transducer (~9 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "station-aux",
            ControllerModuleId: "SUB-001-RTU-AUX"),

        new(
            SensorId: "SUB-001-DSL-RUN",
            HostEntityId: "SUB-001",
            Category: "Grid / BESS",
            DisplayName: "Backup Diesel Run State",
            HealthPct: 99.0,
            ExpectedLifespanDays: 365,
            LastServicedDay: startDay,
            IsCriticalControlSensor: true,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 99.0,
            CriticalThreshold: 99.0,
            ThresholdIsLowerBound: false,
            StrainDescription: "Backup Diesel Auxiliary Run Contact (1 = Running, 0 = Off) (~12 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "station-aux",
            ControllerModuleId: "SUB-001-RTU-AUX"),

        new(
            SensorId: "SUB-001-DSL-HRS",
            HostEntityId: "SUB-001",
            Category: "Grid / BESS",
            DisplayName: "Backup Diesel Runtime Hours",
            HealthPct: 99.0,
            ExpectedLifespanDays: 365,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "hr",
            WarningThreshold: 999999.0,
            CriticalThreshold: 999999.0,
            ThresholdIsLowerBound: false,
            StrainDescription: "Backup Diesel Engine Cumulative Hour Meter (~12 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "station-aux",
            ControllerModuleId: "SUB-001-RTU-AUX"),

        new(
            SensorId: "SUB-001-PTP-CLK",
            HostEntityId: "SUB-001",
            Category: "Grid / BESS",
            DisplayName: "Substation GPS/PTP Time Offset",
            HealthPct: 99.0,
            ExpectedLifespanDays: 365,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "ns",
            WarningThreshold: 500.0,
            CriticalThreshold: 2000.0,
            StrainDescription: "IEEE 1588 PTP Grandmaster Synchrophasor Offset Monitor (~12 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "station-aux",
            ControllerModuleId: "SUB-001-RTU-AUX"),

        // HV Switchyard & BESS Physical Security Contacts, Separated Thermal vs Motion Sensors & Lateral OT-IDS (BL-024)
        new(
            SensorId: "SUB-001-DOOR-PACS",
            HostEntityId: "SUB-001",
            Category: "Security",
            DisplayName: "Substation Control House Door Contact",
            HealthPct: 99.0,
            ExpectedLifespanDays: 340,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "Control-House Entry Door Magnetic Contact (Central Ridge, 650m, 620m) (~11 mo service life)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "substation-security",
            ControllerModuleId: "SUB-001-RTU-AUX"),

        new(
            SensorId: "SUB-001-THRM-CAM",
            HostEntityId: "SUB-001",
            Category: "Safety",
            DisplayName: "HV Switchyard Radiometric Thermal Camera",
            HealthPct: 98.0,
            ExpectedLifespanDays: 260,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "°C",
            WarningThreshold: 78.0,
            CriticalThreshold: 95.0,
            StrainDescription: "Radiometric Exterior Thermal Hotspot Camera (Central Ridge, 650m, 620m)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "substation-security",
            ControllerModuleId: "SUB-001-RTU-AUX"),

        new(
            SensorId: "SUB-001-MOT-CAM",
            HostEntityId: "SUB-001",
            Category: "Security",
            DisplayName: "HV Switchyard Perimeter Motion Detector",
            HealthPct: 98.5,
            ExpectedLifespanDays: 270,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "Optical Perimeter Intrusion Motion Detector (Central Ridge, 650m, 620m)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "substation-security",
            ControllerModuleId: "SUB-001-RTU-AUX"),

        new(
            SensorId: "BES-001-CAB-TMPR",
            HostEntityId: "BES-001",
            Category: "Security",
            DisplayName: "BESS Enclosure Door Tamper Switch",
            HealthPct: 98.5,
            ExpectedLifespanDays: 310,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "Container Door Tamper Microswitch (Central-East, 820m, 620m) (~10 mo service life)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "bess-security",
            ControllerModuleId: "BES-001-RTU-SAFE"),

        new(
            SensorId: "BES-001-THRM-CAM",
            HostEntityId: "BES-001",
            Category: "Safety",
            DisplayName: "BESS Yard Radiometric Thermal Camera",
            HealthPct: 98.0,
            ExpectedLifespanDays: 260,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "°C",
            WarningThreshold: 50.0,
            CriticalThreshold: 68.0,
            StrainDescription: "Radiometric Exterior BESS Thermal Hotspot Camera (Central-East, 820m, 620m)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "bess-security",
            ControllerModuleId: "BES-001-RTU-SAFE"),

        new(
            SensorId: "BES-001-MOT-CAM",
            HostEntityId: "BES-001",
            Category: "Security",
            DisplayName: "BESS Yard Perimeter Motion Detector",
            HealthPct: 98.5,
            ExpectedLifespanDays: 270,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "Optical Perimeter Intrusion Motion Detector (Central-East, 820m, 620m)",
            RecommendedServiceIntervalDays: 180,
            ComponentKey: "bess-security",
            ControllerModuleId: "BES-001-RTU-SAFE"),

        new(
            SensorId: "SUB-001-OT-IDS",
            HostEntityId: "SUB-001",
            Category: "Security",
            DisplayName: "Substation OT-IDS Network TAP",
            HealthPct: 99.5,
            ExpectedLifespanDays: 365,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "Passive Lateral Modbus/IEC-61850 Intrusion Sensor (Central Ridge, 650m, 620m)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "ot-cybersecurity",
            ControllerModuleId: "SUB-001-IDS-GW"),

        new(
            SensorId: "BES-001-OT-IDS",
            HostEntityId: "BES-001",
            Category: "Security",
            DisplayName: "BESS VLAN Lateral OT-IDS TAP",
            HealthPct: 99.5,
            ExpectedLifespanDays: 365,
            LastServicedDay: startDay,
            IsCriticalControlSensor: false,
            HighMechanicalStrain: false,
            Unit: "STATE",
            WarningThreshold: 1.0,
            CriticalThreshold: 2.0,
            StrainDescription: "Passive Lateral BMS/PCS VLAN Intrusion Sensor (Central-East, 820m, 620m)",
            RecommendedServiceIntervalDays: 365,
            ComponentKey: "ot-cybersecurity",
            ControllerModuleId: "SUB-001-IDS-GW")
    ];

    public static IReadOnlyList<SensorHealthRecord> CreateBessRackSensors(string rackId, int startDay = 1)
    {
        string rid = rackId.Trim().ToUpperInvariant();
        string rackLabel = rid.StartsWith("BES-1", StringComparison.Ordinal) && int.TryParse(rid[4..], out int num)
            ? $"#{num - 100}"
            : rid;
        string ctrlId = $"{rid}-IO-CELL";
        return
        [
            new($"{rid}-VOLT", rid, "Grid / BESS", $"BESS Rack {rackLabel} Voltage", 98.5, 320, startDay,
                IsCriticalControlSensor: true, Unit: "V DC", WarningThreshold: 1450.0, CriticalThreshold: 1500.0,
                StrainDescription: "Rack String Voltage Transducer (~10–11 mo service life)", RecommendedServiceIntervalDays: 365,
                ComponentKey: "bess-racks", ControllerModuleId: ctrlId),
            new($"{rid}-TEMP", rid, "Grid / BESS", $"BESS Rack {rackLabel} Temperature", 98.5, 300, startDay,
                IsCriticalControlSensor: true, Unit: "°C", WarningThreshold: 42.0, CriticalThreshold: 55.0,
                StrainDescription: "LFP Rack Cell Stack RTD Array (~10 mo service life)", RecommendedServiceIntervalDays: 365,
                ComponentKey: "bess-racks", ControllerModuleId: ctrlId),
            new($"{rid}-STORED", rid, "Grid / BESS", $"BESS Rack {rackLabel} Stored Energy", 99.0, 365, startDay,
                IsCriticalControlSensor: false, Unit: "kWh", WarningThreshold: 400.0, CriticalThreshold: 200.0, ThresholdIsLowerBound: true,
                StrainDescription: "Rack Coulomb-Counted Stored Energy Integrator (~12 mo service life)", RecommendedServiceIntervalDays: 365,
                ComponentKey: "bess-racks", ControllerModuleId: ctrlId),
            new($"{rid}-CAP", rid, "Grid / BESS", $"BESS Rack {rackLabel} Usable Capacity", 99.0, 365, startDay,
                IsCriticalControlSensor: false, Unit: "kWh", WarningThreshold: 3360.0, CriticalThreshold: 3240.0, ThresholdIsLowerBound: true,
                StrainDescription: "Rack Effective Capacity Fade Estimator (~12 mo service life)", RecommendedServiceIntervalDays: 365,
                ComponentKey: "bess-racks", ControllerModuleId: ctrlId),
            new($"{rid}-CHG-A", rid, "Electrical", $"BESS Rack {rackLabel} Charge Current", 98.5, 310, startDay,
                IsCriticalControlSensor: false, Unit: "A", WarningThreshold: 1000.0, CriticalThreshold: 1350.0,
                StrainDescription: "Rack Input Hall-Effect Charge Shunt (~10 mo service life)", RecommendedServiceIntervalDays: 365,
                ComponentKey: "bess-racks", ControllerModuleId: ctrlId),
            new($"{rid}-DIS-A", rid, "Electrical", $"BESS Rack {rackLabel} Discharge Current", 98.5, 310, startDay,
                IsCriticalControlSensor: false, Unit: "A", WarningThreshold: 1000.0, CriticalThreshold: 1350.0,
                StrainDescription: "Rack Output Hall-Effect Discharge Shunt (~10 mo service life)", RecommendedServiceIntervalDays: 365,
                ComponentKey: "bess-racks", ControllerModuleId: ctrlId),
            new($"{rid}-INV-TMP", rid, "Electrical", $"BESS Rack {rackLabel} DC/AC Converter Temp", 98.0, 270, startDay,
                IsCriticalControlSensor: true, Unit: "°C", WarningThreshold: 72.0, CriticalThreshold: 88.0,
                StrainDescription: "Integrated Rack DC/AC Inverter IGBT Heatsink RTD (~9 mo service life)", RecommendedServiceIntervalDays: 180,
                ComponentKey: "bess-racks", ControllerModuleId: ctrlId),
            new($"{rid}-CHGR-TMP", rid, "Electrical", $"BESS Rack {rackLabel} AC/DC Charge Controller Temp", 98.0, 270, startDay,
                IsCriticalControlSensor: true, Unit: "°C", WarningThreshold: 70.0, CriticalThreshold: 86.0,
                StrainDescription: "Integrated Rack AC/DC Rectifier Heatsink RTD (~9 mo service life)", RecommendedServiceIntervalDays: 180,
                ComponentKey: "bess-racks", ControllerModuleId: ctrlId),
            new($"{rid}-CELL-HLTH", rid, "Grid / BESS", $"BESS Rack {rackLabel} Cell Health", 99.0, 365, startDay,
                IsCriticalControlSensor: false, Unit: "%", WarningThreshold: 20.0, CriticalThreshold: 5.0, ThresholdIsLowerBound: true,
                StrainDescription: "LFP Rack State-of-Health Impedance Estimator (~12 mo service life)", RecommendedServiceIntervalDays: 365,
                ComponentKey: "bess-racks", ControllerModuleId: ctrlId),
            new($"{rid}-CELL-DV", rid, "Grid / BESS", $"BESS Rack {rackLabel} Cell Voltage Spread", 98.0, 290, startDay,
                IsCriticalControlSensor: false, Unit: "mV", WarningThreshold: 45.0, CriticalThreshold: 80.0,
                StrainDescription: "LFP Rack Cell-Balancing ΔV Monitor (~9–10 mo service life)", RecommendedServiceIntervalDays: 365,
                ComponentKey: "bess-racks", ControllerModuleId: ctrlId),
            new($"{rid}-CYCLES", rid, "Grid / BESS", $"BESS Rack {rackLabel} Thermal Cycle Counter", 99.5, 365, startDay,
                IsCriticalControlSensor: false, Unit: "cycles", WarningThreshold: 1600.0, CriticalThreshold: 1950.0,
                StrainDescription: "Non-Volatile Thermal-Weighted Charge Cycle Counter (~12 mo service life)", RecommendedServiceIntervalDays: 365,
                ComponentKey: "bess-racks", ControllerModuleId: ctrlId),
            new($"{rid}-COOL-FLW", rid, "Safety", $"BESS Rack {rackLabel} Glycol Coolant Flow", 98.0, 260, startDay,
                IsCriticalControlSensor: false, Unit: "%", WarningThreshold: 60.0, CriticalThreshold: 30.0, ThresholdIsLowerBound: true,
                StrainDescription: "Rack Cold-Plate Glycol Manifold Flow Sensor (~9 mo service life)", RecommendedServiceIntervalDays: 180,
                ComponentKey: "bess-racks", ControllerModuleId: ctrlId)
        ];
    }

    /// <summary>
    /// Ensures all canonical plant/BESS/substation sensors (plus 12 single-value sensors per commissioned BESS rack)
    /// exist without overwriting existing persisted health records.
    /// </summary>
    public static List<SensorHealthRecord> EnsureAllPlantSensors(
        IReadOnlyList<SensorHealthRecord>? existing,
        int startDay = 1,
        IReadOnlyList<BessRackTelemetry>? racks = null)
    {
        var activeRacks = racks ?? PlantBessSubstationTelemetry.DefaultRacks;
        var defaults = new List<SensorHealthRecord>(CreateDefaultPlantSensors(startDay));
        foreach (var r in activeRacks)
        {
            defaults.AddRange(CreateBessRackSensors(r.RackId, startDay));
        }
        return EnsureSensorsMerged(existing, defaults);
    }

    private static List<SensorHealthRecord> EnsureSensorsMerged(
        IReadOnlyList<SensorHealthRecord>? existing,
        IReadOnlyList<SensorHealthRecord> defaults)
    {
        if (existing is null || existing.Count == 0)
        {
            return defaults.ToList();
        }

        var defaultsById = defaults.ToDictionary(static d => d.SensorId, StringComparer.OrdinalIgnoreCase);
        var result = new List<SensorHealthRecord>(Math.Max(existing.Count, defaults.Count));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rec in existing)
        {
            seen.Add(rec.SensorId);
            if (defaultsById.TryGetValue(rec.SensorId, out var def))
            {
                string compKey = string.IsNullOrWhiteSpace(rec.ComponentKey) ? def.ComponentKey : rec.ComponentKey;
                string ctrlId = string.IsNullOrWhiteSpace(rec.ControllerModuleId) ? def.ControllerModuleId : rec.ControllerModuleId;
                result.Add(rec with { ComponentKey = compKey, ControllerModuleId = ctrlId });
            }
            else
            {
                result.Add(rec);
            }
        }

        foreach (var def in defaults)
        {
            if (seen.Add(def.SensorId))
            {
                result.Add(def);
            }
        }
        return result;
    }

    /// <summary>
    /// Deterministically advances a single sensor's health, soft glitches, reboot timer, and hardware failure events.
    /// </summary>
    public static SensorHealthRecord AdvanceSensor(
        SensorHealthRecord sensor,
        EngineId ownerEngine,
        long tick,
        int currentDay,
        int stepMinutes,
        double environmentalStressMultiplier,
        bool rebootRequested,
        bool servicedCompleted,
        double glitchRoll01,
        List<EventEnvelope> emitted)
    {
        // 1. Field crew inspection / replacement restores sensor to 100% factory health!
        if (servicedCompleted)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"sens-replaced-{sensor.SensorId}-t{tick}",
                Tick: tick,
                SourceEngine: ownerEngine,
                TargetEntityId: sensor.HostEntityId,
                EventType: "SENSOR_SERVICED_REPLACED",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "SENS-103",
                Summary: $"{sensor.HostEntityId}: Field crew calibrated/replaced {sensor.DisplayName} ({sensor.SensorId}). Service interval reset and telemetry verified nominal.",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = "SCADA Instrumentation & Field Maintenance",
                    ["sensorId"] = sensor.SensorId
                }));

            return sensor with
            {
                HealthPct = 100.0,
                LastServicedDay = currentDay,
                SoftGlitchActive = false,
                HardwareFaultActive = false,
                RebootTicksRemaining = 0
            };
        }

        double health = sensor.HealthPct;
        bool softGlitch = sensor.SoftGlitchActive;
        bool hardFault = sensor.HardwareFaultActive;
        int rebootRem = sensor.RebootTicksRemaining;

        // 2. Operator requested sensor reboot
        if (rebootRequested && rebootRem == 0)
        {
            rebootRem = RebootDurationTicks;
            emitted.Add(new EventEnvelope(
                EventId: $"sens-reboot-start-{sensor.SensorId}-t{tick}",
                Tick: tick,
                SourceEngine: ownerEngine,
                TargetEntityId: sensor.HostEntityId,
                EventType: "SENSOR_REBOOT_INITIATED",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "SENS-101",
                Summary: $"{sensor.HostEntityId}: Remote SCADA reboot command sent to {sensor.DisplayName} ({sensor.SensorId}). Running power-cycle & self-diagnostics.",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = "SCADA RTU / Sensor Diagnostics",
                    ["sensorId"] = sensor.SensorId
                }));
        }
        else if (rebootRem > 0)
        {
            rebootRem = Math.Max(0, rebootRem - 1);
            if (rebootRem == 0)
            {
                if (hardFault || health <= 0.0)
                {
                    // Hardware wear fault cannot be cleared by a remote reboot!
                    emitted.Add(new EventEnvelope(
                        EventId: $"sens-reboot-fail-{sensor.SensorId}-t{tick}",
                        Tick: tick,
                        SourceEngine: ownerEngine,
                        TargetEntityId: sensor.HostEntityId,
                        EventType: "SENSOR_REBOOT_HARDWARE_FAULT_PERSISTS",
                        Severity: AlarmSeverity.WARNING,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "SENS-202",
                        Summary: $"{sensor.HostEntityId}: {sensor.DisplayName} ({sensor.SensorId}) reboot complete. Hardware fault persists.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "SCADA RTU / Sensor Diagnostics",
                            ["sensorId"] = sensor.SensorId
                        }));
                }
                else
                {
                    bool clearedGlitch = softGlitch;
                    softGlitch = false;
                    emitted.Add(new EventEnvelope(
                        EventId: $"sens-reboot-ok-{sensor.SensorId}-t{tick}",
                        Tick: tick,
                        SourceEngine: ownerEngine,
                        TargetEntityId: sensor.HostEntityId,
                        EventType: "SENSOR_REBOOT_COMPLETED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "SENS-102",
                        Summary: clearedGlitch
                            ? $"{sensor.HostEntityId}: {sensor.DisplayName} ({sensor.SensorId}) reboot complete. Telemetry communications restored."
                            : $"{sensor.HostEntityId}: {sensor.DisplayName} ({sensor.SensorId}) reboot complete. Self-test passed, telemetry nominal.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "SCADA RTU / Sensor Diagnostics",
                            ["sensorId"] = sensor.SensorId
                        }));
                }
            }
        }

        // 3. Gradual deterministic wear based on expected lifespan & environmental/mechanical stress
        double prevHealth = health;
        double daysElapsed = stepMinutes / 1440.0;
        double baseWearPct = (daysElapsed / Math.Max(1.0, sensor.ExpectedLifespanDays)) * 100.0;
        double wear = baseWearPct * Math.Clamp(environmentalStressMultiplier, 0.4, 3.5);
        health = Math.Clamp(health - wear, 0.0, 100.0);

        // Threshold crossings: <= 25% Degraded WARNING, 0% Hard Hardware Fault CRITICAL
        if (prevHealth > DegradedHealthWarningPct && health <= DegradedHealthWarningPct && !hardFault)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"sens-degraded-{sensor.SensorId}-t{tick}",
                Tick: tick,
                SourceEngine: ownerEngine,
                TargetEntityId: sensor.HostEntityId,
                EventType: "SENSOR_HEALTH_DEGRADED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "SENS-201",
                Summary: $"{sensor.HostEntityId}: {sensor.DisplayName} ({sensor.SensorId}) signal quality degraded / calibration drift detected.",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = sensor.DisplayName,
                    ["sensorId"] = sensor.SensorId
                }));
        }

        if (health <= 0.0 && !hardFault)
        {
            hardFault = true;
            softGlitch = false;
            emitted.Add(new EventEnvelope(
                EventId: $"sens-hard-fault-{sensor.SensorId}-t{tick}",
                Tick: tick,
                SourceEngine: ownerEngine,
                TargetEntityId: sensor.HostEntityId,
                EventType: "SENSOR_HARDWARE_FAILED",
                Severity: AlarmSeverity.CRITICAL,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "SENS-401",
                Summary: $"{sensor.HostEntityId}: {sensor.DisplayName} ({sensor.SensorId}) HARDWARE FAILURE. Signal lost.{(sensor.IsCriticalControlSensor ? " Critical control telemetry unavailable." : string.Empty)}",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = sensor.DisplayName,
                    ["sensorId"] = sensor.SensorId
                }));
        }

        // 4. Rare transient soft telemetry glitch (can be cleared by Reboot Sensor!)
        // Tuned conservatively so fleet-wide nuisance timeouts remain occasional (~1 every ~9-10 game days on a 6-unit farm)
        // with an 8-game-hour startup grace window.
        if (!hardFault && !softGlitch && rebootRem == 0 && tick > 480)
        {
            double baseGlitchPerDay = sensor.HighMechanicalStrain ? 0.0012 : 0.00035;
            double ageFactor = health < 50.0 ? 1.5 : 1.0;
            double prob = baseGlitchPerDay * ageFactor * daysElapsed;
            if (glitchRoll01 < prob)
            {
                softGlitch = true;
                emitted.Add(new EventEnvelope(
                    EventId: $"sens-glitch-{sensor.SensorId}-t{tick}",
                    Tick: tick,
                    SourceEngine: ownerEngine,
                    TargetEntityId: sensor.HostEntityId,
                    EventType: "SENSOR_SOFT_GLITCH",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "SENS-201",
                    Summary: $"{sensor.HostEntityId}: {sensor.DisplayName} ({sensor.SensorId}) telemetry comms timeout. No response from sensor.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = sensor.DisplayName,
                        ["sensorId"] = sensor.SensorId
                    }));
            }
        }

        return sensor with
        {
            HealthPct = Math.Round(health, 2),
            SoftGlitchActive = softGlitch,
            HardwareFaultActive = hardFault,
            RebootTicksRemaining = rebootRem
        };
    }

    /// <summary>
    /// Applies a -debug-ui sensor fault/heal override deterministically inside the owning engine.
    /// </summary>
    public static SensorHealthRecord ApplyDebugSensorAction(
        SensorHealthRecord sensor,
        string action,
        EngineId ownerEngine,
        long tick,
        int currentDay,
        List<EventEnvelope> emitted)
    {
        switch (action.Trim().ToUpperInvariant())
        {
            case "GLITCH":
                emitted.Add(new EventEnvelope(
                    EventId: $"dbg-sens-glitch-{sensor.SensorId}-t{tick}",
                    Tick: tick,
                    SourceEngine: ownerEngine,
                    TargetEntityId: sensor.HostEntityId,
                    EventType: "SENSOR_SOFT_GLITCH",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "SENS-201",
                    Summary: $"{sensor.HostEntityId}: {sensor.DisplayName} ({sensor.SensorId}) telemetry comms timeout (Debug Injected).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = $"{sensor.DisplayName} [Debug]",
                        ["sensorId"] = sensor.SensorId
                    }));
                return sensor with { SoftGlitchActive = true, HardwareFaultActive = false, RebootTicksRemaining = 0 };

            case "FAIL":
                emitted.Add(new EventEnvelope(
                    EventId: $"dbg-sens-fail-{sensor.SensorId}-t{tick}",
                    Tick: tick,
                    SourceEngine: ownerEngine,
                    TargetEntityId: sensor.HostEntityId,
                    EventType: "SENSOR_HARDWARE_FAILED",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "SENS-401",
                    Summary: $"{sensor.HostEntityId}: {sensor.DisplayName} ({sensor.SensorId}) HARDWARE FAILURE (Debug Injected).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = $"{sensor.DisplayName} [Debug]",
                        ["sensorId"] = sensor.SensorId
                    }));
                return sensor with { HealthPct = 0.0, SoftGlitchActive = false, HardwareFaultActive = true, RebootTicksRemaining = 0 };

            case "DEGRADE_LOW":
                emitted.Add(new EventEnvelope(
                    EventId: $"dbg-sens-deg-{sensor.SensorId}-t{tick}",
                    Tick: tick,
                    SourceEngine: ownerEngine,
                    TargetEntityId: sensor.HostEntityId,
                    EventType: "SENSOR_HEALTH_DEGRADED",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "SENS-201",
                    Summary: $"{sensor.HostEntityId}: {sensor.DisplayName} ({sensor.SensorId}) signal quality degraded (Debug Injected).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = $"{sensor.DisplayName} [Debug]",
                        ["sensorId"] = sensor.SensorId
                    }));
                return sensor with { HealthPct = 18.0, SoftGlitchActive = false, HardwareFaultActive = false, RebootTicksRemaining = 0 };

            case "HEAL":
            default:
                return sensor with
                {
                    HealthPct = 100.0,
                    LastServicedDay = currentDay,
                    SoftGlitchActive = false,
                    HardwareFaultActive = false,
                    RebootTicksRemaining = 0
                };
        }
    }
}
