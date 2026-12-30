using System.Runtime.CompilerServices;
using WindPark.Contracts.Common;
using WindPark.Contracts.Diagnostics;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;

namespace WindPark.Adapters.SnapshotProjector;

public enum ScadaSensorHealthLevel
{
    ONLINE,
    WARNING,
    CRITICAL,
    COMMS_LOSS
}

public sealed record ScadaSensorStatusItem(
    string SensorId,
    string Category,
    string SensorName,
    ScadaSensorHealthLevel HealthLevel,
    string StatusLabel,
    int LatencyMs,
    string LatencyDisplay,
    string HostEntityId = "",
    EngineId OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
    double HealthPct = 100.0,
    int ExpectedLifespanDays = 180,
    int LastServicedDay = 1,
    bool SoftGlitchActive = false,
    bool HardwareFaultActive = false,
    int RebootTicksRemaining = 0,
    bool IsCriticalControlSensor = false,
    bool HighMechanicalStrain = false,
    string StrainDescription = "Standard Industrial Service Life",
    double CurrentNumericValue = 0.0,
    string CurrentValueDisplay = "",
    string Unit = "",
    double WarningThreshold = 0.0,
    double CriticalThreshold = 0.0,
    bool ThresholdIsLowerBound = false,
    int RecommendedServiceIntervalDays = 180,
    string LocationDisplay = "",
    string ComponentKey = "",
    string ComponentDisplay = "",
    string ControllerModuleId = "",
    string ControllerDisplayName = "",
    SupervisionHealthState ControllerHealthState = SupervisionHealthState.ONLINE,
    SensorThresholdMode ThresholdMode = SensorThresholdMode.NONE,
    double WarningLowThreshold = 0.0,
    double CriticalLowThreshold = 0.0,
    bool HasLowerCritical = true,
    bool HasUpperCritical = true,
    int InstalledDay = 1,
    SensorServiceType LastServiceType = SensorServiceType.FACTORY_INSTALL,
    SensorServiceAction LastServiceAction = SensorServiceAction.NONE,
    int DefaultSampleIntervalTicks = 15,
    bool ParentAssetLotoLocked = false,
    SensorQualityFlag QualityFlag = SensorQualityFlag.GOOD);

/// <summary>
/// Builds the live SCADA sensor health, numeric telemetry, and realistic real-world polling latency inventory
/// spanning mechanical, electrical, safety, grid/BESS, and weather field sensors.
/// </summary>
public static partial class ScadaSensorStatusBuilder
{
    private sealed record CachedAllSensors(
        IReadOnlyList<ScadaSensorStatusItem> List,
        Dictionary<string, ScadaSensorStatusItem> ById);

    private static readonly ConditionalWeakTable<ScadaSnapshot, CachedAllSensors> AllSensorsCache = new();

    internal static IReadOnlyDictionary<string, SupervisionHealthState> BuildSystemHealthMap(ScadaSnapshot? snapshot)
    {
        var health = snapshot?.SystemHealth;
        if (health is not { Count: > 0 })
        {
            return EmptyHealthMap;
        }

        var map = new Dictionary<string, SupervisionHealthState>(health.Count, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < health.Count; i++)
        {
            var entry = health[i];
            if (!string.IsNullOrWhiteSpace(entry.ModuleId))
            {
                map.TryAdd(entry.ModuleId, entry.HealthState);
            }
        }
        return map;
    }

    private static readonly IReadOnlyDictionary<string, SupervisionHealthState> EmptyHealthMap =
        new Dictionary<string, SupervisionHealthState>(0, StringComparer.OrdinalIgnoreCase);
    /// <summary>
    /// Normalizes whitespace on a sensor ID for lookups. Any future ID renames belong strictly
    /// in <c>SaveGameMigrator</c>, never as dual runtime aliases.
    /// </summary>
    public static string NormalizeSensorId(string sensorId) => sensorId.Trim();

    public static string ResolveLocationDisplay(string hostEntityId)
    {
        if (string.IsNullOrWhiteSpace(hostEntityId)) return "Plant Site";
        string upper = hostEntityId.ToUpperInvariant();
        if (upper.StartsWith("BES-1", StringComparison.Ordinal) && int.TryParse(upper[4..], out int rackCode) && rackCode >= 101)
        {
            return $"{upper} BESS Rack #{rackCode - 100}";
        }
        return upper switch
        {
            "SUB-001" => "SUB-001 Substation (138 kV)",
            "GEN-001" => "GEN-001 Backup Diesel Generator",
            "BES-001" => "BES-001 BESS Yard",
            "MET-001" => "MET-001 Met Mast #1",
            "MET-002" => "MET-002 Site LiDAR Pad",
            "CLV-001" => "CLV-001 South Culvert",
            "ROD-001" => "ROD-001 Central Access Road",
            "FDR-001" => "FDR-001 MV Feeder A",
            "FDR-002" => "FDR-002 MV Feeder B",
            "FNC-001" => "FNC-001 West Perimeter Fence",
            "FNC-002" => "FNC-002 East Perimeter Fence",
            "GAT-001" => "GAT-001 South Entry Gate",
            "GAT-002" => "GAT-002 North Service Gate",
            "ADM-001" => "ADM-001 Admin & SCADA HQ",
            _ => upper
        };
    }

    public static IReadOnlyList<ScadaSensorStatusItem> Build(ScadaSnapshot snapshot, string selectedTurbineId)
    {
        using var perfScope = WindParkPerfEventSource.Log.BeginScope(WindParkPerfMetric.SensorBuilderMs);
        var unit = snapshot.TurbineFleet.Turbines.FirstOrDefault(t => string.Equals(t.TurbineId, selectedTurbineId, StringComparison.OrdinalIgnoreCase))
            ?? snapshot.TurbineFleet.Turbines.FirstOrDefault();

        var systemHealthMap = BuildSystemHealthMap(snapshot);
        var list = new List<ScadaSensorStatusItem>(20);
        if (unit is not null)
        {
            AppendTurbineSensors(list, snapshot, unit, systemHealthMap);
        }
        AppendPlantAndSiteSensors(list, snapshot, systemHealthMap);
        return list;
    }

    public static IReadOnlyList<ScadaSensorStatusItem> BuildAllSensors(ScadaSnapshot snapshot)
    {
        if (snapshot is null)
        {
            return Array.Empty<ScadaSensorStatusItem>();
        }

        return GetOrCreateCachedAllSensors(snapshot).List;
    }

    private static CachedAllSensors GetOrCreateCachedAllSensors(ScadaSnapshot snapshot) =>
        AllSensorsCache.GetValue(snapshot, static snap =>
        {
            using var perfScope = WindParkPerfEventSource.Log.BeginScope(WindParkPerfMetric.SensorBuilderMs);
            var systemHealthMap = BuildSystemHealthMap(snap);
            int estimated = (snap.TurbineFleet.Turbines.Count * 56) + 96;
            var list = new List<ScadaSensorStatusItem>(estimated);
            foreach (var unit in snap.TurbineFleet.Turbines)
            {
                AppendTurbineSensors(list, snap, unit, systemHealthMap);
            }
            AppendPlantAndSiteSensors(list, snap, systemHealthMap);

            var byId = new Dictionary<string, ScadaSensorStatusItem>(list.Count, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < list.Count; i++)
            {
                byId.TryAdd(list[i].SensorId, list[i]);
            }
            return new CachedAllSensors(list.AsReadOnly(), byId);
        });

    public static ScadaSensorStatusItem? FindSensorById(ScadaSnapshot snapshot, string sensorId)
    {
        if (snapshot is null || string.IsNullOrWhiteSpace(sensorId)) return null;
        string canonical = NormalizeSensorId(sensorId);

        if (AllSensorsCache.TryGetValue(snapshot, out var cached))
        {
            return cached.ById.TryGetValue(canonical, out var found) ? found : null;
        }

        return TryBuildSingleSensor(snapshot, canonical, out var single) ? single : null;
    }

    /// <summary>
    /// Zero-allocation helper for mimics, one-lines, and hero tiles to look up a single Tier-4 sensor's
    /// evaluated threshold severity with automatic Tier-3 controller <c>COMMS_LOSS</c> propagation.
    /// </summary>
    public static SensorThresholdSeverity EvaluateSingleSensorSeverity(
        ScadaSnapshot snapshot,
        string sensorId,
        out bool isCommsLoss)
    {
        if (TryBuildSingleSensor(snapshot, sensorId, out var item) && item is not null)
        {
            isCommsLoss = item.HealthLevel == ScadaSensorHealthLevel.COMMS_LOSS
                || item.ControllerHealthState is SupervisionHealthState.COMMS_LOSS
                    or SupervisionHealthState.WATCHDOG_FAULT
                    or SupervisionHealthState.ISOLATED_RESTARTING;
            return item.HealthLevel switch
            {
                ScadaSensorHealthLevel.COMMS_LOSS => SensorThresholdSeverity.COMMS_LOSS,
                ScadaSensorHealthLevel.CRITICAL => SensorThresholdSeverity.CRITICAL,
                ScadaSensorHealthLevel.WARNING => SensorThresholdSeverity.WARNING,
                _ => SensorThresholdSeverity.ONLINE
            };
        }

        isCommsLoss = false;
        return SensorThresholdSeverity.ONLINE;
    }

    /// <summary>
    /// Evaluates a single Tier-4 sensor directly from its declarative descriptor without materializing
    /// the full fleet sensor list (BL-094 hot-path optimization for live charts and USR-* alarm rules).
    /// </summary>
    public static bool TryBuildSingleSensor(
        ScadaSnapshot snapshot,
        string sensorId,
        out ScadaSensorStatusItem? sensor)
    {
        IReadOnlyDictionary<string, SupervisionHealthState>? lazySystemHealthMap = null;
        Dictionary<string, TurbineUnitState>? lazyTurbinesById = null;
        return TryBuildSingleSensorShared(snapshot, sensorId, ref lazySystemHealthMap, ref lazyTurbinesById, out sensor);
    }

    internal static bool TryBuildSingleSensorShared(
        ScadaSnapshot snapshot,
        string sensorId,
        ref IReadOnlyDictionary<string, SupervisionHealthState>? lazySystemHealthMap,
        ref Dictionary<string, TurbineUnitState>? lazyTurbinesById,
        out ScadaSensorStatusItem? sensor)
    {
        sensor = null;
        if (snapshot is null || string.IsNullOrWhiteSpace(sensorId))
        {
            return false;
        }

        string canonical = NormalizeSensorId(sensorId.Trim());
        if (AllSensorsCache.TryGetValue(snapshot, out var cached))
        {
            return cached.ById.TryGetValue(canonical, out sensor);
        }

        lazySystemHealthMap ??= BuildSystemHealthMap(snapshot);
        if (canonical.StartsWith("TUR-", StringComparison.OrdinalIgnoreCase))
        {
            return TryBuildSingleTurbineSensor(snapshot, canonical, lazySystemHealthMap, ref lazyTurbinesById, out sensor);
        }

        return TryBuildSinglePlantOrSiteSensor(snapshot, canonical, lazySystemHealthMap, out sensor);
    }

    /// <summary>
    /// Reads numeric telemetry directly from descriptors for only the sensors whose sampling cadence
    /// elapsed on the current tick, emitting <see cref="float.NaN"/> when the sensor is in
    /// <c>COMMS_LOSS</c>, <c>TIMEOUT</c>, <c>HW FAULT</c>, or <c>REBOOTING</c>.
    /// </summary>
    public static void SampleNumericReadings(
        ScadaSnapshot snapshot,
        Func<string, int, bool> shouldSample,
        Action<string, float> onSample)
    {
        if (snapshot is null || shouldSample is null || onSample is null)
        {
            return;
        }

        var systemHealthMap = BuildSystemHealthMap(snapshot);
        var turbines = snapshot.TurbineFleet.Turbines;
        for (int i = 0; i < turbines.Count; i++)
        {
            SampleTurbineNumericReadings(snapshot, turbines[i], systemHealthMap, shouldSample, onSample);
        }
        SamplePlantAndSiteNumericReadings(snapshot, systemHealthMap, shouldSample, onSample);
    }

    /// <summary>
    /// Returns all other live sensor IDs in <paramref name="snapshot"/> belonging to the same sensor
    /// type/family regardless of physical location (e.g., TUR-001-OIL-SUMP -> TUR-002..TUR-048-OIL-SUMP,
    /// BES-101-CELLS -> BES-102..4-CELLS, FNC-001-PIDS -> FNC-002-PIDS, etc.).
    /// </summary>
    public static IReadOnlyList<string> FindSimilarSensorIds(ScadaSnapshot snapshot, string sourceSensorId)
    {
        if (string.IsNullOrWhiteSpace(sourceSensorId))
        {
            return Array.Empty<string>();
        }

        string canonical = NormalizeSensorId(sourceSensorId);
        string? familyKey = ExtractSensorFamilyKey(canonical);
        if (string.IsNullOrWhiteSpace(familyKey))
        {
            return Array.Empty<string>();
        }

        var result = new List<string>();
        foreach (var sensor in BuildAllSensors(snapshot))
        {
            if (string.Equals(sensor.SensorId, canonical, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (string.Equals(ExtractSensorFamilyKey(sensor.SensorId), familyKey, StringComparison.OrdinalIgnoreCase))
            {
                result.Add(sensor.SensorId);
            }
        }

        return result;
    }

    public static string? ExtractSensorFamilyKey(string sensorId)
    {
        if (string.IsNullOrWhiteSpace(sensorId)) return null;
        string upper = NormalizeSensorId(sensorId).ToUpperInvariant();

        // 1. Per-turbine sensors: TUR-001-<SUFFIX> -> turbine:<SUFFIX>
        if (upper.StartsWith("TUR-", StringComparison.Ordinal))
        {
            int secondDash = upper.IndexOf('-', 4);
            if (secondDash > 4 && secondDash < upper.Length - 1)
            {
                return $"turbine:{upper[(secondDash + 1)..]}";
            }
        }

        // 2. BESS cell racks: BES-101-CELLS..BES-104-CELLS -> bess-rack:<SUFFIX>
        if (upper.StartsWith("BES-1", StringComparison.Ordinal))
        {
            int nextDash = upper.IndexOf('-', 4);
            if (nextDash > 4 && nextDash < upper.Length - 1)
            {
                return $"bess-rack:{upper[(nextDash + 1)..]}";
            }
        }

        // 3. MV collector feeders: FDR-001-<SUFFIX> -> feeder:<SUFFIX>
        if (upper.StartsWith("FDR-", StringComparison.Ordinal))
        {
            int nextDash = upper.IndexOf('-', 4);
            if (nextDash > 4 && nextDash < upper.Length - 1)
            {
                return $"feeder:{upper[(nextDash + 1)..]}";
            }
        }

        // 4. Perimeter fences (FNC-001/FNC-002): FNC-001-<SUFFIX> -> fence:<SUFFIX>
        if (upper.StartsWith("FNC-", StringComparison.Ordinal))
        {
            int nextDash = upper.IndexOf('-', 4);
            if (nextDash > 4 && nextDash < upper.Length - 1)
            {
                return $"fence:{upper[(nextDash + 1)..]}";
            }
        }

        // 5. Entry gates (GAT-001/GAT-002): GAT-001-<SUFFIX> -> gate:<SUFFIX>
        if (upper.StartsWith("GAT-", StringComparison.Ordinal))
        {
            int nextDash = upper.IndexOf('-', 4);
            if (nextDash > 4 && nextDash < upper.Length - 1)
            {
                return $"gate:{upper[(nextDash + 1)..]}";
            }
        }

        // 6. Radiometric thermal cameras & perimeter motion detectors
        if (upper.EndsWith("-THRM-CAM", StringComparison.Ordinal))
        {
            return "site:thermal-cam";
        }

        if (upper.EndsWith("-MOT-CAM", StringComparison.Ordinal))
        {
            return "site:motion-cam";
        }

        // 7. Lateral OT-IDS probes: *-OT-IDS -> site:ot-ids
        if (upper.EndsWith("-OT-IDS", StringComparison.Ordinal))
        {
            return "site:ot-ids";
        }

        // 8. Met-mast anemometers: MET-001-ANEM-90 / MET-001-ANEM-40 -> site:met-anem
        if (upper.StartsWith("MET-", StringComparison.Ordinal) && upper.Contains("-ANEM", StringComparison.Ordinal))
        {
            return "site:met-anem";
        }

        return null;
    }

    private static SupervisionHealthState ResolveControllerHealth(
        IReadOnlyDictionary<string, SupervisionHealthState> systemHealthMap,
        ControllerModuleDefinition? def,
        string? controllerModuleId = null)
    {
        if (systemHealthMap.Count == 0)
        {
            return SupervisionHealthState.ONLINE;
        }

        string? supId = def?.SupervisionModuleId;
        if (!string.IsNullOrWhiteSpace(supId) && systemHealthMap.TryGetValue(supId, out var supState))
        {
            return supState;
        }

        string? ctrlId = def?.ControllerModuleId ?? controllerModuleId;
        if (!string.IsNullOrWhiteSpace(ctrlId) && systemHealthMap.TryGetValue(ctrlId, out var ctrlState))
        {
            return ctrlState;
        }

        return SupervisionHealthState.ONLINE;
    }

    public static SupervisionHealthState ResolveControllerHealth(
        ScadaSnapshot? snapshot,
        ControllerModuleDefinition? def,
        string? controllerModuleId = null)
    {
        if (snapshot?.SystemHealth is not { Count: > 0 })
        {
            return SupervisionHealthState.ONLINE;
        }

        string? supId = def?.SupervisionModuleId;
        string? ctrlId = def?.ControllerModuleId ?? controllerModuleId;
        var match = snapshot.SystemHealth.FirstOrDefault(h =>
            (!string.IsNullOrWhiteSpace(supId) && string.Equals(h.ModuleId, supId, StringComparison.OrdinalIgnoreCase))
            || (!string.IsNullOrWhiteSpace(ctrlId) && string.Equals(h.ModuleId, ctrlId, StringComparison.OrdinalIgnoreCase)));

        return match?.HealthState ?? SupervisionHealthState.ONLINE;
    }
}
