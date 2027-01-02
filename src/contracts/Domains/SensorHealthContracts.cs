using System.Collections.Concurrent;
using System.Text.Json.Serialization;
using WindPark.Contracts.Common;
using WindPark.Contracts.Presets;

namespace WindPark.Contracts.Domains;

public enum SensorServiceType
{
    FACTORY_INSTALL = 0,
    PLANT_CREW = 1,
    CONTRACTOR = 2
}

public enum SensorServiceAction
{
    NONE = 0,
    INSPECTED = 1,
    TESTED = 2,
    SERVICED = 3
}

public enum SensorQualityFlag
{
    GOOD = 0,
    STALE = 1,
    BAD = 2
}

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
    string ControllerModuleId = "",
    int InstalledDay = 0,
    SensorServiceType LastServiceType = SensorServiceType.FACTORY_INSTALL,
    SensorServiceAction LastServiceAction = SensorServiceAction.NONE,
    SensorQualityFlag QualityFlag = SensorQualityFlag.GOOD)
{
    [JsonIgnore]
    public int EffectiveInstalledDay => InstalledDay > 0 ? InstalledDay : Math.Max(1, LastServicedDay);

    [JsonIgnore]
    public bool IsOnline => !HardwareFaultActive && !SoftGlitchActive && RebootTicksRemaining <= 0;
}

public sealed record SensorAlertRecord(
    string EventId,
    long Tick,
    int DayNumber,
    int MinuteOfDay,
    string AlarmCode,
    AlarmSeverity Severity,
    string Summary,
    string SensorSource,
    string? HostEntityId = null,
    string? ControllerModuleId = null,
    string? WorkOrderId = null,
    string? ReadingDisplay = null,
    bool IsLoto = false);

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
    float Value)
{
    public bool HasValue => float.IsFinite(Value);
}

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
    private sealed class TurbineModuleKeyComparer : IEqualityComparer<(string TurbineId, DrivetrainArchetype Archetype)>
    {
        public static readonly TurbineModuleKeyComparer Instance = new();
        public bool Equals((string TurbineId, DrivetrainArchetype Archetype) x, (string TurbineId, DrivetrainArchetype Archetype) y) =>
            x.Archetype == y.Archetype && string.Equals(x.TurbineId, y.TurbineId, StringComparison.OrdinalIgnoreCase);
        public int GetHashCode((string TurbineId, DrivetrainArchetype Archetype) obj) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.TurbineId), obj.Archetype);
    }

    private static readonly ConcurrentDictionary<(string TurbineId, DrivetrainArchetype Archetype), IReadOnlyList<ControllerModuleDefinition>> TurbineModulesCache = new(TurbineModuleKeyComparer.Instance);

    public static IReadOnlyList<ControllerModuleDefinition> CreateTurbineModules(
        string turbineId,
        DrivetrainArchetype archetype)
    {
        if (TurbineModulesCache.TryGetValue((turbineId, archetype), out var cached))
        {
            return cached;
        }
        string normalizedId = turbineId.Trim().ToUpperInvariant();
        return TurbineModulesCache.GetOrAdd((normalizedId, archetype), static key =>
        {
            bool isDirectDrive = key.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS;
            var ids = TurbineControllerIds.For(key.TurbineId);
            return
            [
                new(ids.IoDrvt, ids.IoDrvt, key.TurbineId, "drivetrain",
                    isDirectDrive ? "Main Bearing Lube I/O Module" : "Drivetrain & Lube I/O Module",
                    ControllerModuleKind.IO_MODULE, EngineId.TURBINE_SUBSYSTEMS),
                new(ids.PlcPtch, ids.PlcPtch, key.TurbineId, "rotor",
                    "Hub Pitch PLC", ControllerModuleKind.PLC, EngineId.TURBINE_SUBSYSTEMS),
                new(ids.IoGenr, ids.IoGenr, key.TurbineId, "generator",
                    "Generator & Stator I/O Module", ControllerModuleKind.IO_MODULE, EngineId.TURBINE_SUBSYSTEMS),
                new(ids.IoBrak, ids.IoBrak, key.TurbineId, "braking",
                    "Rotor Brake & Overspeed Safety I/O", ControllerModuleKind.IO_MODULE, EngineId.TURBINE_SUBSYSTEMS),
                new(ids.PlcYawn, ids.PlcYawn, key.TurbineId, "yaw",
                    "Yaw & Tower Safety PLC", ControllerModuleKind.PLC, EngineId.TURBINE_SUBSYSTEMS),
                new(ids.IoNenv, ids.IoNenv, key.TurbineId, "seal",
                    "Nacelle Enclosure & Env I/O", ControllerModuleKind.IO_MODULE, EngineId.TURBINE_SUBSYSTEMS),
                new(ids.PlcConv, ids.PlcConv, key.TurbineId, "converter",
                    "Main Turbine & Converter PLC", ControllerModuleKind.PLC, EngineId.TURBINE_SUBSYSTEMS),
                new(ids.RtuCms, ids.RtuCms, key.TurbineId, "cms",
                    "CMS & Ancillary RTU", ControllerModuleKind.RTU, EngineId.TURBINE_SUBSYSTEMS)
            ];
        });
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
        string cellIoId = PlantControllerIds.BessRackCellIo(normalized);
        return new(
            ControllerModuleId: cellIoId,
            SupervisionModuleId: cellIoId,
            HostEntityId: normalized,
            ComponentKey: "bess-racks",
            DisplayName: $"BESS Rack {suffix} Cell & Converter I/O",
            Kind: ControllerModuleKind.IO_MODULE,
            OwnerEngine: EngineId.PLANT_BESS_GRID);
    }

    public static IReadOnlyList<ControllerModuleDefinition> PlantModules { get; } =
    [
        new(PlantControllerIds.BesPlcBms, PlantControllerIds.BesPlcBms, "BES-001", "bess-bank",
            "BESS Master BMS PLC", ControllerModuleKind.PLC, EngineId.PLANT_BESS_GRID),
        new(PlantControllerIds.BesPlcPcs, PlantControllerIds.BesPlcPcs, "BES-001", "bess-pcs",
            "BESS PCS & Isolation PLC", ControllerModuleKind.PLC, EngineId.PLANT_BESS_GRID),
        new(PlantControllerIds.BesRtuSafe, PlantControllerIds.BesRtuSafe, "BES-001", "bess-safety",
            "BESS Thermal & Off-Gas RTU", ControllerModuleKind.RTU, EngineId.PLANT_BESS_GRID),
        new(PlantControllerIds.SubRtuXfmr, PlantControllerIds.SubRtuXfmr, "SUB-001", "substation-xfmr",
            "138 kV Main Transformer (MPT) RTU", ControllerModuleKind.RTU, EngineId.PLANT_BESS_GRID),
        new(PlantControllerIds.SubIedPoi, PlantControllerIds.SubIedPoi, "SUB-001", "substation-poi",
            "138 kV POI Protective Relay (IED)", ControllerModuleKind.IED, EngineId.PLANT_BESS_GRID),
        new(PlantControllerIds.Fdr1Ied, PlantControllerIds.Fdr1Ied, "FDR-001", "mv-feeder",
            "34.5 kV Collector Feeder A Relay (IED)", ControllerModuleKind.IED, EngineId.PLANT_BESS_GRID),
        new(PlantControllerIds.Fdr2Ied, PlantControllerIds.Fdr2Ied, "FDR-002", "mv-feeder",
            "34.5 kV Collector Feeder B Relay (IED)", ControllerModuleKind.IED, EngineId.PLANT_BESS_GRID),
        new(PlantControllerIds.SubRtuAux, PlantControllerIds.SubRtuAux, "SUB-001", "station-aux",
            "Station Service & Sync (ANSI 25) RTU", ControllerModuleKind.RTU, EngineId.PLANT_BESS_GRID),
        new(PlantControllerIds.UpsPlc, PlantControllerIds.UpsPlc, "UPS-001", "station-ups",
            "Station Emergency UPS PLC", ControllerModuleKind.PLC, EngineId.PLANT_BESS_GRID),
        new(PlantControllerIds.AtsPlc, PlantControllerIds.AtsPlc, "ATS-001", "station-ats",
            "Automatic Transfer Switch PLC", ControllerModuleKind.PLC, EngineId.PLANT_BESS_GRID),
        new(PlantControllerIds.GenRtuAux, PlantControllerIds.GenRtuAux, "GEN-001", "diesel-gen",
            "Backup Diesel Generator Control RTU", ControllerModuleKind.RTU, EngineId.PLANT_BESS_GRID),
        new(PlantControllerIds.SubIdsGw, PlantControllerIds.SubIdsGw, "SUB-001", "ot-cybersecurity",
            "Substation & BESS OT-IDS TAP", ControllerModuleKind.OT_SECURITY_GATEWAY, EngineId.PLANT_BESS_GRID)
    ];

    public static IReadOnlyList<ControllerModuleDefinition> BuildPlantModules(
        IReadOnlyList<BessRackTelemetry>? racks = null,
        bool isSubstationBuilt = true,
        bool isBessBuilt = true,
        bool isUpsBuilt = true,
        bool isAtsBuilt = true,
        bool isDieselBuilt = true,
        IReadOnlyCollection<string>? activeFeederIds = null)
    {
        var activeRacks = isBessBuilt
            ? (racks ?? PlantBessSubstationTelemetry.DefaultRacks)
            : Array.Empty<BessRackTelemetry>();
        var list = new List<ControllerModuleDefinition>(PlantModules.Count + activeRacks.Count);
        foreach (var mod in PlantModules)
        {
            bool include = mod.HostEntityId switch
            {
                "SUB-001" => mod.ControllerModuleId == PlantControllerIds.SubIdsGw ? (isSubstationBuilt || isBessBuilt) : isSubstationBuilt,
                "BES-001" => isBessBuilt,
                "UPS-001" => isUpsBuilt,
                "ATS-001" => isAtsBuilt,
                "GEN-001" => isDieselBuilt,
                "FDR-001" or "FDR-002" => activeFeederIds is null
                    ? isSubstationBuilt
                    : activeFeederIds.Contains(mod.HostEntityId, StringComparer.OrdinalIgnoreCase),
                _ => true
            };
            if (!include) continue;
            list.Add(mod);
            if (string.Equals(mod.ControllerModuleId, PlantControllerIds.BesPlcBms, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var r in activeRacks)
                {
                    list.Add(CreateBessRackModule(r.RackId));
                }
            }
        }
        return list;
    }

    public static IReadOnlyList<ControllerModuleDefinition> WeatherModules { get; } =
    [
        new(WeatherControllerIds.Met1Rtu, WeatherControllerIds.Met1Rtu, "MET-001", "site-wind",
            "Met Mast #1 Weather RTU", ControllerModuleKind.RTU, EngineId.WEATHER_SITE),
        new(WeatherControllerIds.Met2Rtu, WeatherControllerIds.Met2Rtu, "MET-002", "site-wind",
            "Site LiDAR Profiler RTU", ControllerModuleKind.RTU, EngineId.WEATHER_SITE),
        new(WeatherControllerIds.Clv1Rtu, WeatherControllerIds.Clv1Rtu, "CLV-001", "site-roads",
            "South Culvert Flood RTU", ControllerModuleKind.RTU, EngineId.WEATHER_SITE),
        new(WeatherControllerIds.Fnc1PidsPnl, WeatherControllerIds.Fnc1PidsPnl, "FNC-001", "perimeter-pids",
            "West Perimeter PIDS Panel", ControllerModuleKind.PIDS_PACS_PANEL, EngineId.WEATHER_SITE),
        new(WeatherControllerIds.Fnc2PidsPnl, WeatherControllerIds.Fnc2PidsPnl, "FNC-002", "perimeter-pids",
            "East Perimeter PIDS Panel", ControllerModuleKind.PIDS_PACS_PANEL, EngineId.WEATHER_SITE),
        new(WeatherControllerIds.Gat1PacsPnl, WeatherControllerIds.Gat1PacsPnl, "GAT-001", "site-gates",
            "Entry Gates PACS Panel", ControllerModuleKind.PIDS_PACS_PANEL, EngineId.WEATHER_SITE),
        new(WeatherControllerIds.Adm1PacsPnl, WeatherControllerIds.Adm1PacsPnl, "ADM-001", "admin-security",
            "Admin HQ PACS Panel", ControllerModuleKind.PIDS_PACS_PANEL, EngineId.WEATHER_SITE),
        new(WeatherControllerIds.Adm1IdsGw, WeatherControllerIds.Adm1IdsGw, "ADM-001", "ot-cybersecurity",
            "SCADA OT Firewall & IDS Gateway", ControllerModuleKind.OT_SECURITY_GATEWAY, EngineId.WEATHER_SITE)
    ];

    private static readonly Dictionary<string, ControllerModuleDefinition> StaticModulesById =
        PlantModules.Concat(WeatherModules)
            .ToDictionary(static m => m.ControllerModuleId, StringComparer.OrdinalIgnoreCase);

    private static readonly ConcurrentDictionary<string, ControllerModuleDefinition?> GearedModuleCache =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly ConcurrentDictionary<string, ControllerModuleDefinition?> DirectDriveModuleCache =
        new(StringComparer.OrdinalIgnoreCase);

    public static ControllerModuleDefinition? ResolveByModuleId(
        string? controllerModuleId,
        DrivetrainArchetype turbineArchetype = DrivetrainArchetype.GEARED_DFIG)
    {
        if (string.IsNullOrWhiteSpace(controllerModuleId)) return null;
        string trimmed = controllerModuleId.Trim();

        if (StaticModulesById.TryGetValue(trimmed, out var staticMatch))
        {
            return staticMatch;
        }

        var cache = turbineArchetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS
            ? DirectDriveModuleCache
            : GearedModuleCache;

        return cache.GetOrAdd(trimmed, static (key, arch) => ResolveDynamicModule(key, arch), turbineArchetype);
    }

    private static ControllerModuleDefinition? ResolveDynamicModule(string trimmed, DrivetrainArchetype turbineArchetype)
    {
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
