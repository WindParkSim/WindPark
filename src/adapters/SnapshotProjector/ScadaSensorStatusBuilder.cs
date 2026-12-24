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
    SupervisionHealthState ControllerHealthState = SupervisionHealthState.ONLINE);

/// <summary>
/// Builds the live SCADA sensor health, numeric telemetry, and realistic real-world polling latency inventory
/// spanning mechanical, electrical, safety, grid/BESS, and weather field sensors.
/// </summary>
public static partial class ScadaSensorStatusBuilder
{
    private static readonly ConditionalWeakTable<ScadaSnapshot, IReadOnlyList<ScadaSensorStatusItem>> AllSensorsCache = new();

    private static IReadOnlyDictionary<string, SupervisionHealthState> BuildSystemHealthMap(ScadaSnapshot? snapshot)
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
    public static string NormalizeSensorId(string sensorId)
    {
        if (string.Equals(sensorId, "MET-001-ANEM-90", StringComparison.OrdinalIgnoreCase))
        {
            return "MET-001-ANEM-90";
        }
        return sensorId;
    }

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

        return AllSensorsCache.GetValue(snapshot, static snap =>
        {
            using var perfScope = WindParkPerfEventSource.Log.BeginScope(WindParkPerfMetric.SensorBuilderMs);
            var systemHealthMap = BuildSystemHealthMap(snap);
            var list = new List<ScadaSensorStatusItem>((snap.TurbineFleet.Turbines.Count * 56) + 96);
            foreach (var unit in snap.TurbineFleet.Turbines)
            {
                AppendTurbineSensors(list, snap, unit, systemHealthMap);
            }
            AppendPlantAndSiteSensors(list, snap, systemHealthMap);
            return list.AsReadOnly();
        });
    }

    public static ScadaSensorStatusItem? FindSensorById(ScadaSnapshot snapshot, string sensorId)
    {
        if (string.IsNullOrWhiteSpace(sensorId)) return null;
        string canonical = NormalizeSensorId(sensorId);

        foreach (var item in BuildAllSensors(snapshot))
        {
            if (string.Equals(item.SensorId, canonical, StringComparison.OrdinalIgnoreCase))
            {
                return item;
            }
        }
        return null;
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

    private static void AddSiteSecuritySensor(
        List<ScadaSensorStatusItem> list,
        IReadOnlyDictionary<string, SensorHealthRecord> wxHealthMap,
        SiteSecurityState sec,
        string sensorId,
        string displayName,
        string hostEntityId,
        int baseMs,
        int jitterMs,
        long tick,
        bool isOffshore,
        string detailTag)
    {
        if (isOffshore)
        {
            list.Add(MakeSensor(
                sensorId, "Security", displayName,
                ScadaSensorHealthLevel.ONLINE, "BYPASSED",
                baseMs, jitterMs, tick,
                owner: EngineId.WEATHER_SITE,
                hostEntityId: hostEntityId,
                numericVal: 0.0,
                valDisplay: "BYPASSED (Offshore Mode: N/A)",
                wxHealthMap));
            return;
        }

        SecuritySensorStatus status = sec.ZoneStatuses.TryGetValue(sensorId, out var st)
            ? st
            : (sensorId.EndsWith("-OT-IDS", StringComparison.OrdinalIgnoreCase)
                ? SecuritySensorStatus.SECURE
                : SecuritySensorStatus.ARMED);
        var (lvl, lbl, num) = MapSecurityStatus(status);
        list.Add(MakeSensor(
            sensorId, "Security", displayName,
            lvl, lbl,
            baseMs, jitterMs, tick,
            owner: EngineId.WEATHER_SITE,
            hostEntityId: hostEntityId,
            numericVal: num,
            valDisplay: $"{lbl} ({detailTag})",
            wxHealthMap));
    }

    private static (ScadaSensorHealthLevel Level, string Label, double Numeric) MapSecurityStatus(SecuritySensorStatus status) => status switch
    {
        SecuritySensorStatus.SECURE => (ScadaSensorHealthLevel.ONLINE, "SECURE", 0.0),
        SecuritySensorStatus.ARMED => (ScadaSensorHealthLevel.ONLINE, "ARMED", 0.0),
        SecuritySensorStatus.ACCESS_GRANTED => (ScadaSensorHealthLevel.ONLINE, "ACCESS GRANTED", 0.0),
        SecuritySensorStatus.BYPASSED => (ScadaSensorHealthLevel.WARNING, "BYPASSED", 1.0),
        SecuritySensorStatus.MOTION_ALERT => (ScadaSensorHealthLevel.WARNING, "MOTION ALERT", 1.0),
        SecuritySensorStatus.DOOR_HELD_OPEN => (ScadaSensorHealthLevel.WARNING, "DOOR HELD OPEN", 1.0),
        SecuritySensorStatus.DOOR_FORCED => (ScadaSensorHealthLevel.CRITICAL, "DOOR FORCED", 2.0),
        SecuritySensorStatus.TAMPER => (ScadaSensorHealthLevel.CRITICAL, "TAMPER", 2.0),
        SecuritySensorStatus.COMMS_LOSS => (ScadaSensorHealthLevel.COMMS_LOSS, "COMMS LOSS", 2.0),
        _ => (ScadaSensorHealthLevel.ONLINE, "ARMED", 0.0)
    };

    private static ScadaSensorHealthLevel CombineWorst(ScadaSensorHealthLevel a, ScadaSensorHealthLevel b)
    {
        static int Rank(ScadaSensorHealthLevel l) => l switch
        {
            ScadaSensorHealthLevel.ONLINE => 0,
            ScadaSensorHealthLevel.WARNING => 1,
            ScadaSensorHealthLevel.COMMS_LOSS => 2,
            ScadaSensorHealthLevel.CRITICAL => 3,
            _ => 0
        };
        return Rank(a) >= Rank(b) ? a : b;
    }

    private static string FormatTurbinePacsDisplay(TurbineSecurityPacsState pacs, string label)
    {
        var active = new List<string>(4);
        if (pacs.TowerBaseDoorOpen) active.Add("Base Door");
        if (pacs.NacelleHatchTamper) active.Add("Hatch Tamper");
        if (pacs.TowerLadderMotion) active.Add("Ladder PIR");
        if (pacs.NacelleMotion) active.Add("Nacelle PIR");
        return active.Count == 0
            ? $"{label} (Door/Hatch/Ladder/Nacelle Clear)"
            : $"{label} ({string.Join(" + ", active)})";
    }

    private static void ApplyLiveControllerMetadata(
        List<ScadaSensorStatusItem> list,
        int startIndex,
        IReadOnlyDictionary<string, SupervisionHealthState> systemHealthMap,
        DrivetrainArchetype turbineArchetype)
    {
        for (int i = startIndex; i < list.Count; i++)
        {
            var item = list[i];
            var def = ControllerModuleCatalog.ResolveByModuleId(item.ControllerModuleId, turbineArchetype);
            var health = ResolveControllerHealth(systemHealthMap, def, item.ControllerModuleId);
            string display = def?.DisplayName ?? item.ControllerDisplayName;
            bool controllerDown = health is SupervisionHealthState.COMMS_LOSS or SupervisionHealthState.WATCHDOG_FAULT;
            if (controllerDown && !item.HardwareFaultActive && item.RebootTicksRemaining == 0)
            {
                list[i] = item with
                {
                    ControllerDisplayName = display,
                    ControllerHealthState = health,
                    HealthLevel = ScadaSensorHealthLevel.COMMS_LOSS,
                    StatusLabel = "COMMS LOSS",
                    LatencyMs = 0,
                    LatencyDisplay = "TIMEOUT",
                    CurrentValueDisplay = $"COMMS LOSS ({display} {health})"
                };
            }
            else if (health != item.ControllerHealthState || !string.Equals(display, item.ControllerDisplayName, StringComparison.Ordinal))
            {
                list[i] = item with
                {
                    ControllerDisplayName = display,
                    ControllerHealthState = health
                };
            }
        }
    }

    private static ScadaSensorStatusItem MakeSensor(
        string id,
        string category,
        string name,
        ScadaSensorHealthLevel level,
        string statusLabel,
        int baseMs,
        int jitterMs,
        long tick,
        EngineId owner,
        string hostEntityId,
        double numericVal,
        string valDisplay,
        IReadOnlyDictionary<string, SensorHealthRecord> healthMap,
        bool forceTimeout = false,
        string componentKey = "",
        ScadaSnapshot? snapshot = null,
        DrivetrainArchetype archetype = DrivetrainArchetype.GEARED_DFIG)
    {
        healthMap.TryGetValue(id, out var hr);

        double healthPct = hr?.HealthPct ?? 100.0;
        int lifespanDays = hr?.ExpectedLifespanDays ?? 180;
        int lastServicedDay = hr?.LastServicedDay ?? 1;
        bool softGlitch = hr?.SoftGlitchActive ?? false;
        bool hardFault = hr?.HardwareFaultActive ?? false;
        int rebootRem = hr?.RebootTicksRemaining ?? 0;
        bool isCritical = hr?.IsCriticalControlSensor ?? false;
        bool highStrain = hr?.HighMechanicalStrain ?? false;
        string strainDesc = hr?.StrainDescription ?? "Standard Industrial Service Life";
        string unit = hr?.Unit ?? string.Empty;
        double warnT = hr?.WarningThreshold ?? 0.0;
        double critT = hr?.CriticalThreshold ?? 0.0;
        bool lowerBound = hr?.ThresholdIsLowerBound ?? false;
        int recommendedIntervalDays = hr?.RecommendedServiceIntervalDays ?? 180;
        string locationDisplay = ResolveLocationDisplay(hostEntityId);
        string resolvedComponentKey = !string.IsNullOrWhiteSpace(componentKey)
            ? componentKey
            : (hr?.ComponentKey ?? string.Empty);
        string componentDisplay = SensorCatalog.ResolveComponentDisplay(resolvedComponentKey);
        string resolvedControllerId = hr?.ControllerModuleId ?? string.Empty;
        var controllerDef = ControllerModuleCatalog.ResolveByModuleId(resolvedControllerId, archetype);
        string controllerDisplayName = controllerDef?.DisplayName ?? (string.IsNullOrWhiteSpace(resolvedControllerId) ? "SCADA Controller" : resolvedControllerId);
        SupervisionHealthState controllerHealth = ResolveControllerHealth(snapshot, controllerDef, resolvedControllerId);

        // Overlay persistent sensor health/reboot/glitch state onto live telemetry status!
        bool timedOut = forceTimeout;
        if (rebootRem > 0)
        {
            level = ScadaSensorHealthLevel.WARNING;
            statusLabel = "REBOOTING";
            timedOut = true;
            valDisplay = $"Rebooting ({rebootRem} min left)...";
        }
        else if (hardFault || healthPct <= 0.0)
        {
            level = ScadaSensorHealthLevel.CRITICAL;
            statusLabel = "HW FAULT";
            timedOut = true;
            valDisplay = "NO SIGNAL (Hardware Failure)";
        }
        else if (softGlitch)
        {
            level = ScadaSensorHealthLevel.COMMS_LOSS;
            statusLabel = "TIMEOUT";
            timedOut = true;
            valDisplay = "COMMS TIMEOUT";
        }
        else if (healthPct <= SensorCatalog.DegradedHealthWarningPct && level == ScadaSensorHealthLevel.ONLINE)
        {
            level = ScadaSensorHealthLevel.WARNING;
            statusLabel = "DEGRADED";
        }

        int latencyMs;
        string latencyDisplay;
        if (timedOut)
        {
            latencyMs = 0;
            latencyDisplay = rebootRem > 0 ? "REBOOT" : "TIMEOUT";
        }
        else
        {
            uint h = 2166136261u;
            foreach (char c in id)
            {
                h = (h ^ c) * 16777619u;
            }
            h = (h ^ (uint)(tick & 0xFFFFFFFF)) * 16777619u;
            int offset = (int)(h % (uint)((jitterMs * 2) + 1)) - jitterMs;
            latencyMs = Math.Max(8, baseMs + offset);
            latencyDisplay = latencyMs >= 1000
                ? $"{latencyMs / 1000.0:F1} s"
                : $"{latencyMs} ms";
        }

        return new ScadaSensorStatusItem(
            SensorId: id,
            Category: category,
            SensorName: name,
            HealthLevel: level,
            StatusLabel: statusLabel,
            LatencyMs: latencyMs,
            LatencyDisplay: latencyDisplay,
            HostEntityId: hostEntityId,
            OwnerEngine: owner,
            HealthPct: healthPct,
            ExpectedLifespanDays: lifespanDays,
            LastServicedDay: lastServicedDay,
            SoftGlitchActive: softGlitch,
            HardwareFaultActive: hardFault,
            RebootTicksRemaining: rebootRem,
            IsCriticalControlSensor: isCritical,
            HighMechanicalStrain: highStrain,
            StrainDescription: strainDesc,
            CurrentNumericValue: numericVal,
            CurrentValueDisplay: valDisplay,
            Unit: unit,
            WarningThreshold: warnT,
            CriticalThreshold: critT,
            ThresholdIsLowerBound: lowerBound,
            RecommendedServiceIntervalDays: recommendedIntervalDays,
            LocationDisplay: locationDisplay,
            ComponentKey: resolvedComponentKey,
            ComponentDisplay: componentDisplay,
            ControllerModuleId: resolvedControllerId,
            ControllerDisplayName: controllerDisplayName,
            ControllerHealthState: controllerHealth);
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
