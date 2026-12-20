using WindPark.Contracts.Common;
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
public static class ScadaSensorStatusBuilder
{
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
        var unit = snapshot.TurbineFleet.Turbines.FirstOrDefault(t => string.Equals(t.TurbineId, selectedTurbineId, StringComparison.OrdinalIgnoreCase))
            ?? snapshot.TurbineFleet.Turbines.FirstOrDefault();

        var list = new List<ScadaSensorStatusItem>(20);
        if (unit is not null)
        {
            AppendTurbineSensors(list, snapshot, unit);
        }
        AppendPlantAndSiteSensors(list, snapshot);
        return list;
    }

    public static IReadOnlyList<ScadaSensorStatusItem> BuildAllSensors(ScadaSnapshot snapshot)
    {
        var list = new List<ScadaSensorStatusItem>((snapshot.TurbineFleet.Turbines.Count * 18) + 45);
        foreach (var unit in snapshot.TurbineFleet.Turbines)
        {
            AppendTurbineSensors(list, snapshot, unit);
        }
        AppendPlantAndSiteSensors(list, snapshot);
        return list;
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

    private static void AppendTurbineSensors(List<ScadaSensorStatusItem> list, ScadaSnapshot snapshot, TurbineUnitState unit)
    {
        var wx = snapshot.WeatherSite;
        long tick = snapshot.Tick;
        var tel = unit.SafeTelemetry;
        bool isDirectDrive = unit.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS;
        string uid = unit.TurbineId;

        int startIndex = list.Count;
        var healthMap = SensorCatalog.EnsureAllTurbineSensors(unit.Sensors, uid, unit.Archetype, Math.Max(1, wx.DayNumber))
            .ToDictionary(static s => s.SensorId, StringComparer.OrdinalIgnoreCase);

        bool converterCommsLost = !unit.PlcHeartbeatOk
            || snapshot.SystemHealth.Any(h =>
                h.ModuleId == $"{uid}-converter-electrical"
                && h.HealthState is SupervisionHealthState.WATCHDOG_FAULT or SupervisionHealthState.COMMS_LOSS);

        double localWind = wx.TurbineWindSamples.TryGetValue(uid, out var sample)
            ? sample.EffectiveWindSpeedMps
            : wx.FreeStreamWindSpeedMps;

        // --- MECHANICAL SENSORS (Lowest latency: 12-210 ms) ---
        list.Add(MakeSensor(
            $"{uid}-GEAR-SPD", "Mechanical",
            isDirectDrive ? $"Main Shaft Speed Encoder ({uid})" : $"Gearbox Speed Encoder ({uid})",
            unit.CatastrophicFailure ? ScadaSensorHealthLevel.CRITICAL : ScadaSensorHealthLevel.ONLINE,
            unit.CatastrophicFailure ? "FAULT" : "ONLINE",
            baseMs: 14, jitterMs: 4, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: tel.RotorRpm,
            valDisplay: $"{tel.RotorRpm:F1} RPM",
            healthMap,
            componentKey: "drivetrain"));

        list.Add(MakeSensor(
            $"{uid}-PITCH-RES", "Mechanical",
            $"Blade Pitch Angle Resolver ({uid})",
            unit.BladeDelaminationDetected ? ScadaSensorHealthLevel.CRITICAL
                : (unit.InspectedLeadingEdgeErosionPct >= 35.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE),
            unit.BladeDelaminationDetected ? "CRITICAL"
                : (unit.InspectedLeadingEdgeErosionPct >= 35.0 ? "WARNING" : "ONLINE"),
            baseMs: 22, jitterMs: 6, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: tel.PitchAngleDeg,
            valDisplay: $"{tel.PitchAngleDeg:F1}°",
            healthMap,
            componentKey: "rotor"));

        var acoustLevel = tel.AcousticNoiseDba >= 109.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (tel.AcousticNoiseDba >= 104.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            $"{uid}-ROTOR-ACOUST", "Mechanical",
            $"Rotor Acoustic Noise Monitor ({uid})",
            acoustLevel, acoustLevel.ToString(),
            baseMs: 124, jitterMs: 18, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: tel.AcousticNoiseDba,
            valDisplay: $"{tel.AcousticNoiseDba:F1} dBA",
            healthMap,
            componentKey: "rotor"));

        var vibLevel = tel.GearboxVibrationMmS >= 5.0 || unit.CatastrophicFailure
            ? ScadaSensorHealthLevel.CRITICAL
            : (tel.GearboxVibrationMmS >= 2.8 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            $"{uid}-CMS-VIB", "Mechanical",
            $"Drivetrain CMS Vibration Sensor ({uid})",
            vibLevel, vibLevel.ToString(),
            baseMs: 66, jitterMs: 14, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: tel.GearboxVibrationMmS,
            valDisplay: $"{tel.GearboxVibrationMmS:F2} mm/s",
            healthMap,
            componentKey: "drivetrain"));

        var brakeWearLevel = tel.BrakePadWearPct >= 85.0 ? ScadaSensorHealthLevel.CRITICAL
            : (tel.BrakePadWearPct >= 65.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            $"{uid}-BRK-WEAR", "Mechanical",
            $"Rotor Holding Brake Pad Wear Sensor ({uid})",
            brakeWearLevel, brakeWearLevel.ToString(),
            baseMs: 84, jitterMs: 16, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: tel.BrakePadWearPct,
            valDisplay: $"{tel.BrakePadWearPct:F0}%",
            healthMap,
            componentKey: "braking"));

        var brakeTempLevel = tel.BrakeDiscTempC >= 180.0 ? ScadaSensorHealthLevel.CRITICAL
            : (tel.BrakeDiscTempC >= 110.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            $"{uid}-BRK-TEMP", "Mechanical",
            $"Rotor Holding Brake Disc Temp RTD ({uid})",
            brakeTempLevel, brakeTempLevel.ToString(),
            baseMs: 92, jitterMs: 16, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: tel.BrakeDiscTempC,
            valDisplay: $"{tel.BrakeDiscTempC:F1} °C",
            healthMap,
            componentKey: "braking"));

        var oilLevel = unit.CatastrophicFailure || unit.NacelleFireActive || tel.GearboxOilLevelPct <= 15.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (tel.GearboxOilLevelPct <= 30.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            $"{uid}-OIL-LVL", "Mechanical",
            isDirectDrive ? $"Main Bearing Lube Level Sensor ({uid})" : $"Gearbox Sump Oil Level Sensor ({uid})",
            oilLevel, oilLevel == ScadaSensorHealthLevel.ONLINE ? "ONLINE" : (oilLevel == ScadaSensorHealthLevel.WARNING ? "LOW OIL" : "CRITICAL"),
            baseMs: 188, jitterMs: 28, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: tel.GearboxOilLevelPct,
            valDisplay: $"{tel.GearboxOilLevelPct:F1}%",
            healthMap,
            componentKey: "drivetrain"));

        var oilTempLevel = tel.GearboxOilTempC >= 88.0 ? ScadaSensorHealthLevel.CRITICAL
            : (tel.GearboxOilTempC >= 72.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            $"{uid}-OIL-TEMP", "Mechanical",
            isDirectDrive ? $"Main Bearing Lube Temp RTD ({uid})" : $"Gearbox Sump Oil Temp RTD ({uid})",
            oilTempLevel, oilTempLevel.ToString(),
            baseMs: 192, jitterMs: 26, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: tel.GearboxOilTempC,
            valDisplay: $"{tel.GearboxOilTempC:F1} °C",
            healthMap,
            componentKey: "drivetrain"));

        list.Add(MakeSensor(
            $"{uid}-YAW-AZIM", "Mechanical",
            $"Yaw Nacelle Azimuth Encoder ({uid})",
            ScadaSensorHealthLevel.ONLINE, "ONLINE",
            baseMs: 74, jitterMs: 12, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: tel.YawAngleDeg,
            valDisplay: $"{tel.YawAngleDeg:F0}°",
            healthMap,
            componentKey: "yaw"));

        double absTwist = Math.Abs(tel.CableTwistTurns);
        var yawTwistLevel = absTwist >= 3.0 ? ScadaSensorHealthLevel.CRITICAL
            : (absTwist >= 2.2 || unit.OperationalState == TurbineOperationalState.YAW_CABLE_UNTWIST
                ? ScadaSensorHealthLevel.WARNING
                : ScadaSensorHealthLevel.ONLINE);
        string yawTwistStatus = unit.OperationalState == TurbineOperationalState.YAW_CABLE_UNTWIST
            ? "UNTWIST"
            : (absTwist >= 2.2 ? "TWIST WARN" : yawTwistLevel.ToString());
        list.Add(MakeSensor(
            $"{uid}-YAW-TWIST", "Mechanical",
            $"Yaw Cable Twist Counter ({uid})",
            yawTwistLevel, yawTwistStatus,
            baseMs: 76, jitterMs: 14, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: absTwist,
            valDisplay: $"{tel.CableTwistTurns:F2} turns",
            healthMap,
            componentKey: "yaw"));

        var twrVibLevel = tel.TowerVibrationMmS >= 4.5 ? ScadaSensorHealthLevel.CRITICAL
            : (tel.TowerVibrationMmS >= 2.5 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            $"{uid}-TWR-VIB", "Mechanical",
            $"Tower Fore-Aft Accelerometer ({uid})",
            twrVibLevel, twrVibLevel.ToString(),
            baseMs: 82, jitterMs: 14, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: tel.TowerVibrationMmS,
            valDisplay: $"{tel.TowerVibrationMmS:F2} mm/s",
            healthMap,
            componentKey: "yaw"));

        // --- ELECTRICAL SENSORS (16-180 ms) ---
        var gndLevel = converterCommsLost
            ? ScadaSensorHealthLevel.COMMS_LOSS
            : (unit.GroundFaultAlarm ? ScadaSensorHealthLevel.CRITICAL : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            $"{uid}-GND-IED", "Electrical",
            $"Converter Ground-Fault Relay ({uid})",
            gndLevel,
            converterCommsLost ? "COMMS LOSS" : (unit.GroundFaultAlarm ? "TRIPPED" : "ONLINE"),
            baseMs: 18, jitterMs: 5, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: unit.GroundFaultAlarm ? 145.0 : 4.2,
            valDisplay: unit.GroundFaultAlarm ? "145.0 mA" : "4.2 mA",
            healthMap,
            forceTimeout: converterCommsLost,
            componentKey: "converter"));

        list.Add(MakeSensor(
            $"{uid}-BRK-AUX", "Electrical",
            $"MV Breaker Auxiliary Contact ({uid})",
            !unit.BreakerClosed ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE,
            unit.BreakerClosed ? "CLOSED" : "OPEN",
            baseMs: 26, jitterMs: 6, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: unit.BreakerClosed ? 0.0 : 1.0,
            valDisplay: unit.BreakerClosed ? "CLOSED" : "OPEN",
            healthMap,
            componentKey: "converter"));

        list.Add(MakeSensor(
            $"{uid}-LOTO-SW", "Safety",
            $"Turbine LOTO Isolation Interlock ({uid})",
            unit.LotoLocked ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE,
            unit.LotoLocked ? "LOTO" : "UNLOCKED",
            baseMs: 28, jitterMs: 6, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: unit.LotoLocked ? 1.0 : 0.0,
            valDisplay: unit.LotoLocked ? "LOTO LOCKED" : "UNLOCKED",
            healthMap,
            componentKey: "converter"));

        var statorLevel = tel.StatorWindingTempC >= 105.0 ? ScadaSensorHealthLevel.CRITICAL
            : (tel.StatorWindingTempC >= 92.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            $"{uid}-STAT-RTD", "Electrical",
            $"Generator Stator Winding RTD ({uid})",
            statorLevel, statorLevel.ToString(),
            baseMs: 142, jitterMs: 22, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: tel.StatorWindingTempC,
            valDisplay: $"{tel.StatorWindingTempC:F1} °C",
            healthMap,
            componentKey: "generator"));

        var mbrgLevel = tel.MainBearingTempC >= 88.0 ? ScadaSensorHealthLevel.CRITICAL
            : (tel.MainBearingTempC >= 72.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            $"{uid}-MBRG-RTD", "Mechanical",
            $"Main Shaft Bearing Temp RTD ({uid})",
            mbrgLevel, mbrgLevel.ToString(),
            baseMs: 146, jitterMs: 22, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: tel.MainBearingTempC,
            valDisplay: $"{tel.MainBearingTempC:F1} °C",
            healthMap,
            componentKey: "drivetrain"));

        var genCoolLevel = tel.CoolingFlowPct <= 40.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (tel.CoolingFlowPct <= 65.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            $"{uid}-GEN-COOL", "Electrical",
            $"Generator Cooling Loop Flow ({uid})",
            genCoolLevel, genCoolLevel.ToString(),
            baseMs: 112, jitterMs: 18, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: tel.CoolingFlowPct,
            valDisplay: $"{tel.CoolingFlowPct:F0}%",
            healthMap,
            componentKey: "generator"));

        var genRpmLevel = tel.GeneratorRpm >= 2100.0 ? ScadaSensorHealthLevel.CRITICAL
            : (tel.GeneratorRpm >= 1850.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            $"{uid}-GEN-RPM", "Mechanical",
            $"Generator Shaft Speed Tachometer ({uid})",
            genRpmLevel, genRpmLevel.ToString(),
            baseMs: 116, jitterMs: 16, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: tel.GeneratorRpm,
            valDisplay: $"{tel.GeneratorRpm:F0} RPM",
            healthMap,
            componentKey: "generator"));

        var convTmpLevel = converterCommsLost ? ScadaSensorHealthLevel.COMMS_LOSS
            : (tel.ConverterTempC >= 95.0 ? ScadaSensorHealthLevel.CRITICAL
                : (tel.ConverterTempC >= 78.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE));
        list.Add(MakeSensor(
            $"{uid}-CONV-TMP", "Electrical",
            $"Converter IGBT Junction Temp RTD ({uid})",
            convTmpLevel,
            converterCommsLost ? "COMMS LOSS" : convTmpLevel.ToString(),
            baseMs: 168, jitterMs: 26, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: tel.ConverterTempC,
            valDisplay: $"{tel.ConverterTempC:F1} °C",
            healthMap,
            forceTimeout: converterCommsLost,
            componentKey: "converter"));

        // --- SAFETY & SECURITY SENSORS (STRICTLY SINGLE-VALUE / SINGLE-CONTACT) ---
        var smokeLevel = unit.NacelleFireActive || tel.SmokeDetected
            ? ScadaSensorHealthLevel.CRITICAL
            : ScadaSensorHealthLevel.ONLINE;
        list.Add(MakeSensor(
            $"{uid}-SMOKE-OPT", "Safety",
            $"Nacelle Optical Smoke Detector ({uid})",
            smokeLevel, smokeLevel == ScadaSensorHealthLevel.CRITICAL ? "SMOKE ALERT" : "ARMED",
            baseMs: 118, jitterMs: 20, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: smokeLevel == ScadaSensorHealthLevel.CRITICAL ? 2.0 : 0.0,
            valDisplay: smokeLevel == ScadaSensorHealthLevel.CRITICAL ? "SMOKE DETECTED" : "CLEAR",
            healthMap,
            componentKey: "yaw"));

        var fireTmpLevel = unit.NacelleFireActive || tel.NacelleAmbientTempC >= 80.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (tel.NacelleAmbientTempC >= 55.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            $"{uid}-FIRE-TMP", "Safety",
            $"Nacelle Fire Thermal Detector ({uid})",
            fireTmpLevel, fireTmpLevel == ScadaSensorHealthLevel.CRITICAL ? "FIRE TEMP" : "ARMED",
            baseMs: 122, jitterMs: 20, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: tel.NacelleAmbientTempC,
            valDisplay: $"{tel.NacelleAmbientTempC:F1} °C",
            healthMap,
            componentKey: "yaw"));

        var moistLevel = unit.NacelleMoistureAlert ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE;
        list.Add(MakeSensor(
            $"{uid}-MOIST-PRB", "Safety",
            $"Nacelle Relative Humidity Sensor ({uid})",
            moistLevel, unit.NacelleMoistureAlert ? "WET ALERT" : "ONLINE",
            baseMs: 245, jitterMs: 36, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: tel.NacelleHumidityPct,
            valDisplay: $"{tel.NacelleHumidityPct:F0}% RH",
            healthMap,
            componentKey: "seal",
            snapshot: snapshot,
            archetype: unit.Archetype));

        var nacEnvLevel = tel.NacelleAmbientTempC >= 65.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (tel.NacelleAmbientTempC >= 45.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            $"{uid}-NAC-ENV", "Safety",
            $"Nacelle Bay Ambient Temp Probe ({uid})",
            nacEnvLevel, nacEnvLevel.ToString(),
            baseMs: 225, jitterMs: 32, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: tel.NacelleAmbientTempC,
            valDisplay: $"{tel.NacelleAmbientTempC:F1} °C",
            healthMap,
            componentKey: "seal",
            snapshot: snapshot,
            archetype: unit.Archetype));

        // 4 Dedicated Single-Contact Turbine Security Sensors (split from legacy combined DOOR-PACS)
        var pacs = unit.SafeSecurityPacs;
        var baseDoorStatus = pacs.TowerBaseDoorOpen
            ? (pacs.SecurityStatus is SecuritySensorStatus.DOOR_FORCED or SecuritySensorStatus.TAMPER
                ? SecuritySensorStatus.DOOR_FORCED
                : (pacs.SecurityStatus == SecuritySensorStatus.ACCESS_GRANTED ? SecuritySensorStatus.ACCESS_GRANTED : SecuritySensorStatus.DOOR_HELD_OPEN))
            : SecuritySensorStatus.ARMED;
        var (bdLvl, bdLbl, bdNum) = MapSecurityStatus(baseDoorStatus);
        list.Add(MakeSensor(
            $"{uid}-BASE-DOOR", "Security",
            $"Tower Base Door Contact ({uid})",
            bdLvl, bdLbl,
            baseMs: 185, jitterMs: 24, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: bdNum,
            valDisplay: bdLbl,
            healthMap,
            componentKey: "seal",
            snapshot: snapshot,
            archetype: unit.Archetype));

        var hatchStatus = pacs.NacelleHatchTamper ? SecuritySensorStatus.TAMPER : SecuritySensorStatus.ARMED;
        var (htLvl, htLbl, htNum) = MapSecurityStatus(hatchStatus);
        list.Add(MakeSensor(
            $"{uid}-HATCH-TMPR", "Security",
            $"Nacelle Roof Hatch Tamper Switch ({uid})",
            htLvl, htLbl,
            baseMs: 188, jitterMs: 24, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: htNum,
            valDisplay: htLbl,
            healthMap,
            componentKey: "seal",
            snapshot: snapshot,
            archetype: unit.Archetype));

        var ladderStatus = pacs.TowerLadderMotion ? SecuritySensorStatus.MOTION_ALERT : SecuritySensorStatus.ARMED;
        var (ldLvl, ldLbl, ldNum) = MapSecurityStatus(ladderStatus);
        list.Add(MakeSensor(
            $"{uid}-LADDER-PIR", "Security",
            $"Tower Ladder PIR Motion Sensor ({uid})",
            ldLvl, ldLbl,
            baseMs: 192, jitterMs: 24, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: ldNum,
            valDisplay: ldLbl,
            healthMap,
            componentKey: "seal",
            snapshot: snapshot,
            archetype: unit.Archetype));

        var nacPirStatus = pacs.NacelleMotion ? SecuritySensorStatus.MOTION_ALERT : SecuritySensorStatus.ARMED;
        var (npLvl, npLbl, npNum) = MapSecurityStatus(nacPirStatus);
        list.Add(MakeSensor(
            $"{uid}-NAC-PIR", "Security",
            $"Nacelle Interior PIR Motion Sensor ({uid})",
            npLvl, npLbl,
            baseMs: 196, jitterMs: 24, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: npNum,
            valDisplay: npLbl,
            healthMap,
            componentKey: "seal",
            snapshot: snapshot,
            archetype: unit.Archetype));

        var lpsLevel = !tel.LpsIntact ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE;
        list.Add(MakeSensor(
            $"{uid}-LPS-MON", "Safety",
            $"Lightning Protection Continuity Sensor ({uid})",
            lpsLevel, !tel.LpsIntact ? "LPS FAULT" : "INTACT",
            baseMs: 210, jitterMs: 30, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: tel.LpsIntact ? 0.0 : 2.0,
            valDisplay: tel.LpsIntact ? "INTACT" : "FAULT",
            healthMap,
            componentKey: "cms",
            snapshot: snapshot,
            archetype: unit.Archetype));

        var heatRlyLevel = unit.BladeHeaterFaulted ? ScadaSensorHealthLevel.CRITICAL : ScadaSensorHealthLevel.ONLINE;
        list.Add(MakeSensor(
            $"{uid}-HEAT-RLY", "Safety",
            $"Blade Anti-Ice Heater Relay Status ({uid})",
            heatRlyLevel, unit.BladeHeaterFaulted ? "FAULT" : (tel.HeatersActive ? "ON" : "OFF"),
            baseMs: 214, jitterMs: 28, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: unit.BladeHeaterFaulted ? 3.0 : (tel.HeatersActive ? 1.0 : 0.0),
            valDisplay: unit.BladeHeaterFaulted ? "FAULT" : (tel.HeatersActive ? "ON" : "OFF"),
            healthMap,
            componentKey: "rotor",
            snapshot: snapshot,
            archetype: unit.Archetype));

        if (healthMap.ContainsKey($"{uid}-HTR-HRS"))
        {
            var htrHrsLevel = unit.BladeHeaterFaulted
                ? ScadaSensorHealthLevel.CRITICAL
                : (unit.BladeHeaterRuntimeHours >= 1440.0
                    ? ScadaSensorHealthLevel.CRITICAL
                    : (unit.BladeHeaterRuntimeHours >= 720.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE));
            list.Add(MakeSensor(
                $"{uid}-HTR-HRS", "Safety",
                $"Blade Heater Runtime Hours ({uid})",
                htrHrsLevel, unit.BladeHeaterFaulted ? "FAULT" : htrHrsLevel.ToString(),
                baseMs: 222, jitterMs: 28, tick,
                owner: EngineId.TURBINE_SUBSYSTEMS,
                hostEntityId: uid,
                numericVal: unit.BladeHeaterRuntimeHours,
                valDisplay: $"{unit.BladeHeaterRuntimeHours:F1} hr",
                healthMap,
                componentKey: "cms",
                snapshot: snapshot,
                archetype: unit.Archetype));
        }

        // --- NACELLE MET SENSOR (~420 ms) ---
        var nacWindLevel = localWind >= 22.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (localWind >= 14.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            $"{uid}-NAC-ANEM", "Weather",
            $"Nacelle Ultrasonic Anemometer ({uid})",
            converterCommsLost ? ScadaSensorHealthLevel.COMMS_LOSS : nacWindLevel,
            converterCommsLost ? "COMMS LOSS" : nacWindLevel.ToString(),
            baseMs: 420, jitterMs: 65, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: localWind,
            valDisplay: $"{localWind:F1} m/s",
            healthMap,
            forceTimeout: converterCommsLost,
            componentKey: "rotor"));

        // --- CONVERTER DC-LINK, POWER FACTOR, SYNCHROSCOPE, LIQUID COOLING & PAD-MOUNT XFMR ---
        var dcLevel = tel.DcLinkVoltageV >= 1280.0 ? ScadaSensorHealthLevel.CRITICAL
            : (tel.DcLinkVoltageV >= 1220.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            $"{uid}-CONV-DC", "Electrical",
            $"Converter DC-Link Bus Voltage ({uid})",
            converterCommsLost ? ScadaSensorHealthLevel.COMMS_LOSS : dcLevel,
            converterCommsLost ? "COMMS LOSS" : dcLevel.ToString(),
            baseMs: 28, jitterMs: 6, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: tel.DcLinkVoltageV,
            valDisplay: $"{tel.DcLinkVoltageV:F0} V DC",
            healthMap,
            forceTimeout: converterCommsLost,
            componentKey: "converter"));

        var pfLevel = tel.PowerFactor <= 0.85 ? ScadaSensorHealthLevel.CRITICAL
            : (tel.PowerFactor <= 0.92 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            $"{uid}-CONV-PF", "Electrical",
            $"Grid-Side Inverter Power Factor ({uid})",
            converterCommsLost ? ScadaSensorHealthLevel.COMMS_LOSS : pfLevel,
            converterCommsLost ? "COMMS LOSS" : pfLevel.ToString(),
            baseMs: 30, jitterMs: 7, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: tel.PowerFactor,
            valDisplay: $"{tel.PowerFactor:F3} PF",
            healthMap,
            forceTimeout: converterCommsLost,
            componentKey: "converter"));

        var syncLevel = tel.GridSyncDeltaHz >= 0.60 ? ScadaSensorHealthLevel.CRITICAL
            : (tel.GridSyncDeltaHz >= 0.25 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            $"{uid}-CONV-SYNC", "Electrical",
            $"Grid-Side ANSI 25 Sync Delta Hz ({uid})",
            converterCommsLost ? ScadaSensorHealthLevel.COMMS_LOSS : syncLevel,
            converterCommsLost ? "COMMS LOSS" : syncLevel.ToString(),
            baseMs: 32, jitterMs: 7, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: tel.GridSyncDeltaHz,
            valDisplay: $"{tel.GridSyncDeltaHz:F2} Hz",
            healthMap,
            forceTimeout: converterCommsLost,
            componentKey: "converter"));

        var convCoolLevel = tel.ConverterCoolantTempC >= 82.0 ? ScadaSensorHealthLevel.CRITICAL
            : (tel.ConverterCoolantTempC >= 68.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            $"{uid}-CONV-COOL", "Electrical",
            $"Converter Liquid-Cooling Loop Temp ({uid})",
            convCoolLevel, convCoolLevel.ToString(),
            baseMs: 135, jitterMs: 18, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: tel.ConverterCoolantTempC,
            valDisplay: $"{tel.ConverterCoolantTempC:F1} °C",
            healthMap,
            componentKey: "converter"));

        var padXfmrLevel = tel.TransformerTempC >= 96.0 ? ScadaSensorHealthLevel.CRITICAL
            : (tel.TransformerTempC >= 82.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            $"{uid}-PAD-XFMR", "Electrical",
            $"Pad-Mount GSU Transformer Top-Oil RTD ({uid})",
            padXfmrLevel, padXfmrLevel.ToString(),
            baseMs: 176, jitterMs: 24, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: tel.TransformerTempC,
            valDisplay: $"{tel.TransformerTempC:F1} °C",
            healthMap,
            componentKey: "converter"));

        // --- GENERATOR PHASES, SEPARATE DE/NDE BEARINGS, SEPARATE OIL DEBRIS & FILTER ΔP ---
        var phaseLevel = tel.StatorPhaseDeltaC >= 15.0 ? ScadaSensorHealthLevel.CRITICAL
            : (tel.StatorPhaseDeltaC >= 8.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            $"{uid}-GEN-PHASES", "Electrical",
            $"Stator Winding Phase Spread Delta ({uid})",
            phaseLevel, phaseLevel.ToString(),
            baseMs: 128, jitterMs: 16, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: tel.StatorPhaseDeltaC,
            valDisplay: $"{tel.StatorPhaseDeltaC:F1} °C",
            healthMap,
            componentKey: "generator"));

        var brgDeLevel = tel.GenBearingDeTempC >= 95.0 ? ScadaSensorHealthLevel.CRITICAL
            : (tel.GenBearingDeTempC >= 82.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            $"{uid}-GEN-BRG-DE", "Mechanical",
            $"Generator Drive-End Bearing RTD ({uid})",
            brgDeLevel, brgDeLevel.ToString(),
            baseMs: 118, jitterMs: 16, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: tel.GenBearingDeTempC,
            valDisplay: $"{tel.GenBearingDeTempC:F1} °C",
            healthMap,
            componentKey: "generator"));

        var brgNdeLevel = tel.GenBearingNdeTempC >= 92.0 ? ScadaSensorHealthLevel.CRITICAL
            : (tel.GenBearingNdeTempC >= 80.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            $"{uid}-GEN-BRG-NDE", "Mechanical",
            $"Generator Non-Drive-End Bearing RTD ({uid})",
            brgNdeLevel, brgNdeLevel.ToString(),
            baseMs: 120, jitterMs: 16, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: tel.GenBearingNdeTempC,
            valDisplay: $"{tel.GenBearingNdeTempC:F1} °C",
            healthMap,
            componentKey: "generator"));

        if (healthMap.ContainsKey($"{uid}-OIL-DEBRIS"))
        {
            var debrisLevel = tel.OilDebrisPpm >= 120.0 ? ScadaSensorHealthLevel.CRITICAL
                : (tel.OilDebrisPpm >= 65.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
            list.Add(MakeSensor(
                $"{uid}-OIL-DEBRIS", "Mechanical",
                isDirectDrive ? $"Main Bearing Grease Wear Debris ({uid})" : $"Gearbox Oil Ferrous Wear Debris ({uid})",
                debrisLevel, debrisLevel.ToString(),
                baseMs: 194, jitterMs: 26, tick,
                owner: EngineId.TURBINE_SUBSYSTEMS,
                hostEntityId: uid,
                numericVal: tel.OilDebrisPpm,
                valDisplay: $"{tel.OilDebrisPpm:F0} ppm",
                healthMap,
                componentKey: "drivetrain"));
        }

        var filtDpLevel = tel.LubeFilterDeltaPBar >= 2.4 ? ScadaSensorHealthLevel.CRITICAL
            : (tel.LubeFilterDeltaPBar >= 1.6 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            $"{uid}-OIL-FILT-DP", "Mechanical",
            isDirectDrive ? $"Main Bearing Lube Filter ΔP ({uid})" : $"Gearbox Oil Filter Diff Pressure ({uid})",
            filtDpLevel, filtDpLevel.ToString(),
            baseMs: 198, jitterMs: 26, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: tel.LubeFilterDeltaPBar,
            valDisplay: $"{tel.LubeFilterDeltaPBar:F2} bar",
            healthMap,
            componentKey: "drivetrain"));

        var pitchAsymLevel = tel.BladePitchDeltaDeg >= 3.0 ? ScadaSensorHealthLevel.CRITICAL
            : (tel.BladePitchDeltaDeg >= 1.5 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            $"{uid}-PITCH-ASYM", "Mechanical",
            $"Per-Blade Pitch Encoder Asymmetry B1/B2/B3 ({uid})",
            pitchAsymLevel, pitchAsymLevel.ToString(),
            baseMs: 24, jitterMs: 6, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: tel.BladePitchDeltaDeg,
            valDisplay: $"Δ{tel.BladePitchDeltaDeg:F2}° across B1–B3",
            healthMap,
            componentKey: "rotor"));

        var pitchResvLevel = tel.PitchReservePct <= 55.0 ? ScadaSensorHealthLevel.CRITICAL
            : (tel.PitchReservePct <= 75.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            $"{uid}-PITCH-RESV", "Safety",
            $"Emergency Pitch Backup Reserve ({uid})",
            pitchResvLevel, pitchResvLevel.ToString(),
            baseMs: 92, jitterMs: 14, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: tel.PitchReservePct,
            valDisplay: $"{tel.PitchReservePct:F0}% reserve",
            healthMap,
            componentKey: "rotor"));

        var strainLevel = tel.BladeRootStrainUe >= 1900.0 ? ScadaSensorHealthLevel.CRITICAL
            : (tel.BladeRootStrainUe >= 1400.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            $"{uid}-BLD-STRAIN", "Mechanical",
            $"Blade Root Fiber-Optic Strain Gauge ({uid})",
            strainLevel, strainLevel.ToString(),
            baseMs: 48, jitterMs: 10, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: tel.BladeRootStrainUe,
            valDisplay: $"{tel.BladeRootStrainUe:F0} µε",
            healthMap,
            componentKey: "rotor"));

        var lpsCntLevel = tel.LightningStrikeCount >= 6 ? ScadaSensorHealthLevel.CRITICAL
            : (tel.LightningStrikeCount >= 3 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            $"{uid}-LPS-CNT", "Safety",
            $"Lightning Protection (LPS) Strike Counter ({uid})",
            lpsCntLevel, lpsCntLevel.ToString(),
            baseMs: 240, jitterMs: 30, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: tel.LightningStrikeCount,
            valDisplay: $"{tel.LightningStrikeCount} strikes logged",
            healthMap,
            componentKey: "cms"));

        bool aviaFaulted = unit.AviationBeaconFaultTick.HasValue;
        list.Add(MakeSensor(
            $"{uid}-AVIA-LGT", "Safety",
            $"FAA/ICAO Aviation Obstruction Beacon ({uid})",
            aviaFaulted ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE,
            aviaFaulted ? "UNLIT" : "SYNCED",
            baseMs: 260, jitterMs: 30, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: aviaFaulted ? 1.0 : 0.0,
            valDisplay: aviaFaulted ? "STROBE FAULT (48h FAA Grace)" : "Strobe Synced (OK)",
            healthMap,
            componentKey: "cms"));

        if (healthMap.ContainsKey($"{uid}-AIR-FILT"))
        {
            var airFiltLevel = unit.HvacDamperJammed || tel.IntakeFilterDeltaPPa >= 340.0 ? ScadaSensorHealthLevel.CRITICAL
                : (tel.IntakeFilterDeltaPPa >= 220.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
            list.Add(MakeSensor(
                $"{uid}-AIR-FILT", "Safety",
                $"Nacelle Intake Air Filter ΔP Monitor ({uid})",
                airFiltLevel, unit.HvacDamperJammed ? "DAMPER JAM" : airFiltLevel.ToString(),
                baseMs: 196, jitterMs: 22, tick,
                owner: EngineId.TURBINE_SUBSYSTEMS,
                hostEntityId: uid,
                numericVal: tel.IntakeFilterDeltaPPa,
                valDisplay: $"{tel.IntakeFilterDeltaPPa:F0} Pa ΔP",
                healthMap,
                componentKey: "seal"));
        }

        if (healthMap.ContainsKey($"{uid}-HVAC-HRS"))
        {
            var hvacHrsLevel = unit.HvacCoolingFaulted || unit.HvacRuntimeHours >= 1440.0
                ? ScadaSensorHealthLevel.CRITICAL
                : (unit.HvacRuntimeHours >= 720.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
            list.Add(MakeSensor(
                $"{uid}-HVAC-HRS", "Safety",
                $"Nacelle HVAC Chiller Runtime Hours ({uid})",
                hvacHrsLevel, unit.HvacCoolingFaulted ? "CHILLER FAULT" : hvacHrsLevel.ToString(),
                baseMs: 204, jitterMs: 24, tick,
                owner: EngineId.TURBINE_SUBSYSTEMS,
                hostEntityId: uid,
                numericVal: unit.HvacRuntimeHours,
                valDisplay: $"{unit.HvacRuntimeHours:F1} hr",
                healthMap,
                componentKey: "seal"));
        }

        if (healthMap.ContainsKey($"{uid}-CONV-MVAR"))
        {
            double absQ = Math.Abs(unit.ReactivePowerMvar);
            var qLevel = converterCommsLost
                ? ScadaSensorHealthLevel.COMMS_LOSS
                : (absQ >= 5.5 ? ScadaSensorHealthLevel.CRITICAL : (absQ >= 3.5 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE));
            string qStatus = converterCommsLost
                ? "COMMS LOSS"
                : (unit.ActivePowerMw <= 0.01 && absQ >= 0.05 ? "STATCOM" : qLevel.ToString());
            list.Add(MakeSensor(
                $"{uid}-CONV-MVAR", "Electrical",
                $"Converter Reactive Power Output ({uid})",
                qLevel, qStatus,
                baseMs: 36, jitterMs: 8, tick,
                owner: EngineId.TURBINE_SUBSYSTEMS,
                hostEntityId: uid,
                numericVal: unit.ReactivePowerMvar,
                valDisplay: $"{unit.ReactivePowerMvar:+0.00;-0.00;0.00} MVAr",
                healthMap,
                forceTimeout: converterCommsLost,
                componentKey: "converter"));
        }

        if (healthMap.ContainsKey($"{uid}-YAW-BATT"))
        {
            var ybLevel = unit.YawBackupBatterySocPct <= 15.0 ? ScadaSensorHealthLevel.CRITICAL
                : (unit.YawBackupBatterySocPct <= 35.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
            list.Add(MakeSensor(
                $"{uid}-YAW-BATT", "Safety",
                $"Yaw Backup Battery State of Charge ({uid})",
                ybLevel, unit.YawBackupBatterySocPct <= 15.0 ? "DEPLETED" : ybLevel.ToString(),
                baseMs: 148, jitterMs: 20, tick,
                owner: EngineId.TURBINE_SUBSYSTEMS,
                hostEntityId: uid,
                numericVal: unit.YawBackupBatterySocPct,
                valDisplay: $"{unit.YawBackupBatterySocPct:F0}% SoC",
                healthMap,
                componentKey: "yaw"));
        }

        ApplyLiveControllerMetadata(list, startIndex, snapshot, unit.Archetype);
    }

    private static void AppendPlantAndSiteSensors(List<ScadaSensorStatusItem> list, ScadaSnapshot snapshot)
    {
        int startIndex = list.Count;
        var wx = snapshot.WeatherSite;
        var plant = snapshot.PlantBessGrid;
        long tick = snapshot.Tick;
        int day = Math.Max(1, wx.DayNumber);

        var subTel = plant.SafeSubstationTelemetry;
        var plantHealthMap = SensorCatalog.EnsureAllPlantSensors(plant.SensorHealth, day, subTel.SafeRacks)
            .ToDictionary(static s => s.SensorId, StringComparer.OrdinalIgnoreCase);

        var wxHealthMap = SensorCatalog.EnsureAllWeatherSensors(wx.SensorHealth, day)
            .ToDictionary(static s => s.SensorId, StringComparer.OrdinalIgnoreCase);
        var assetsById = (plant.ElectricalAssets ?? Array.Empty<ElectricalAssetState>())
            .ToDictionary(static a => a.AssetId, StringComparer.OrdinalIgnoreCase);
        assetsById.TryGetValue("FDR-001", out var feederAAsset);
        assetsById.TryGetValue("FDR-002", out var feederBAsset);
        double feederAMw = snapshot.TurbineFleet.Turbines
            .Where(static t => string.Equals(t.FeederId, "FDR-001", StringComparison.OrdinalIgnoreCase))
            .Sum(static t => t.ActivePowerMw);
        double feederBMw = snapshot.TurbineFleet.Turbines
            .Where(static t => string.Equals(t.FeederId, "FDR-002", StringComparison.OrdinalIgnoreCase))
            .Sum(static t => t.ActivePowerMw);

        // --- GRID & POI SINGLE-VALUE METERS ---
        var poiLevel = plant.PlantPosture == PlantPosture.EMERGENCY_PLANT_TRIP
            ? ScadaSensorHealthLevel.CRITICAL
            : (plant.PlantPosture == PlantPosture.CURTAILMENT_GRID_HOLD ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "SUB-001-POI-MW", "Grid / BESS",
            "138 kV POI Revenue Meter (MW)",
            poiLevel,
            plant.PlantPosture == PlantPosture.EMERGENCY_PLANT_TRIP ? "TRIPPED" : "ONLINE",
            baseMs: 38, jitterMs: 9, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: plant.PoiExportMw,
            valDisplay: $"{plant.PoiExportMw:F2} MW",
            plantHealthMap));

        double gridFreqHz = plant.UtilityBlackoutActive ? 0.0 : Math.Round(60.00 + ((tick % 5 - 2) * 0.005), 2);
        list.Add(MakeSensor(
            "SUB-001-POI-HZ", "Grid / BESS",
            "138 kV POI Grid Frequency Meter",
            plant.UtilityBlackoutActive ? ScadaSensorHealthLevel.CRITICAL : ScadaSensorHealthLevel.ONLINE,
            plant.UtilityBlackoutActive ? "BLACKOUT" : "ONLINE",
            baseMs: 36, jitterMs: 8, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: gridFreqHz,
            valDisplay: $"{gridFreqHz:F2} Hz",
            plantHealthMap));

        // --- SINGLE-VALUE BESS SYSTEM SENSORS (STRICTLY 1 VALUE PER SENSOR) ---
        var sysCapKwh = subTel.SafeRacks.Where(static r => !r.IsEolIsolated).Sum(static r => r.EffectiveCapacityKwh);
        var sysStoredKwh = subTel.SafeRacks.Where(static r => !r.IsEolIsolated).Sum(static r => r.StoredEnergyKwh);
        list.Add(MakeSensor(
            "BES-001-SYS-CAP", "Grid / BESS",
            "BESS System Usable Capacity",
            ScadaSensorHealthLevel.ONLINE, "ONLINE",
            baseMs: 110, jitterMs: 18, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "BES-001",
            numericVal: sysCapKwh,
            valDisplay: $"{sysCapKwh:N0} kWh",
            plantHealthMap));

        list.Add(MakeSensor(
            "BES-001-SYS-STORED", "Grid / BESS",
            "BESS System Stored Energy",
            ScadaSensorHealthLevel.ONLINE, "ONLINE",
            baseMs: 112, jitterMs: 18, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "BES-001",
            numericVal: sysStoredKwh,
            valDisplay: $"{sysStoredKwh:N0} kWh",
            plantHealthMap));

        var bessSocLevel = subTel.SafeRacks.Count > 0 && plant.BessSocPct < 10.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.SafeRacks.Count > 0 && plant.BessSocPct < 20.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "BES-001-SYS-SOC", "Grid / BESS",
            "BESS System State of Charge",
            bessSocLevel, bessSocLevel.ToString(),
            baseMs: 115, jitterMs: 20, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "BES-001",
            numericVal: plant.BessSocPct,
            valDisplay: $"{plant.BessSocPct:F1}%",
            plantHealthMap));

        list.Add(MakeSensor(
            "BES-001-SYS-CHG-A", "Grid / BESS",
            "BESS System Charge Current",
            plant.SystemChargeCurrentA >= 12000.0 ? ScadaSensorHealthLevel.CRITICAL
                : (plant.SystemChargeCurrentA >= 9000.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE),
            "ONLINE",
            baseMs: 68, jitterMs: 12, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "BES-001",
            numericVal: plant.SystemChargeCurrentA,
            valDisplay: $"{plant.SystemChargeCurrentA:F1} A",
            plantHealthMap));

        list.Add(MakeSensor(
            "BES-001-SYS-DIS-A", "Grid / BESS",
            "BESS System Discharge Current",
            plant.SystemDischargeCurrentA >= 12000.0 ? ScadaSensorHealthLevel.CRITICAL
                : (plant.SystemDischargeCurrentA >= 9000.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE),
            "ONLINE",
            baseMs: 70, jitterMs: 12, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "BES-001",
            numericVal: plant.SystemDischargeCurrentA,
            valDisplay: $"{plant.SystemDischargeCurrentA:F1} A",
            plantHealthMap));

        var sysTempLevel = plant.SystemAvgTempC >= 48.0 ? ScadaSensorHealthLevel.CRITICAL
            : (plant.SystemAvgTempC >= 38.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "BES-001-SYS-TEMP", "Grid / BESS",
            "BESS System Average Temperature",
            sysTempLevel, sysTempLevel.ToString(),
            baseMs: 120, jitterMs: 18, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "BES-001",
            numericVal: plant.SystemAvgTempC,
            valDisplay: $"{plant.SystemAvgTempC:F1} °C",
            plantHealthMap));

        var sysVoltLevel = plant.SystemAvgVoltageV >= 1500.0 ? ScadaSensorHealthLevel.CRITICAL
            : (plant.SystemAvgVoltageV >= 1450.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "BES-001-SYS-VOLT", "Grid / BESS",
            "BESS System Average Voltage",
            sysVoltLevel, sysVoltLevel.ToString(),
            baseMs: 72, jitterMs: 14, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "BES-001",
            numericVal: plant.SystemAvgVoltageV,
            valDisplay: $"{plant.SystemAvgVoltageV:F1} V DC",
            plantHealthMap));

        // --- 12 STRICTLY SINGLE-VALUE SENSORS PER COMMISSIONED BESS RACK (BES-101..BES-1XX) ---
        foreach (var rack in subTel.SafeRacks)
        {
            int rackNum = int.TryParse(rack.RackId.Split('-').LastOrDefault(), out int rn) ? Math.Max(1, rn - 100) : 1;
            int rackJitter = 12 + (rackNum % 5);
            int baseRackMs = 120 + (rackNum * 6);

            var rVoltLvl = rack.RackVoltageV >= 1500.0 ? ScadaSensorHealthLevel.CRITICAL
                : (rack.RackVoltageV >= 1450.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
            list.Add(MakeSensor(
                $"{rack.RackId}-VOLT", "Grid / BESS", $"BESS Rack #{rackNum} Voltage",
                rVoltLvl, rVoltLvl.ToString(), baseRackMs, rackJitter, tick,
                owner: EngineId.PLANT_BESS_GRID, hostEntityId: rack.RackId,
                numericVal: rack.RackVoltageV, valDisplay: $"{rack.RackVoltageV:F1} V DC", plantHealthMap));

            var rTempLvl = rack.RackTempC >= 55.0 ? ScadaSensorHealthLevel.CRITICAL
                : (rack.RackTempC >= 42.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
            list.Add(MakeSensor(
                $"{rack.RackId}-TEMP", "Grid / BESS", $"BESS Rack #{rackNum} Temperature",
                rTempLvl, rTempLvl.ToString(), baseRackMs + 4, rackJitter, tick,
                owner: EngineId.PLANT_BESS_GRID, hostEntityId: rack.RackId,
                numericVal: rack.RackTempC, valDisplay: $"{rack.RackTempC:F1} °C", plantHealthMap));

            list.Add(MakeSensor(
                $"{rack.RackId}-STORED", "Grid / BESS", $"BESS Rack #{rackNum} Stored Energy",
                ScadaSensorHealthLevel.ONLINE, rack.IsEolIsolated ? "ISOLATED" : "ONLINE", baseRackMs + 8, rackJitter, tick,
                owner: EngineId.PLANT_BESS_GRID, hostEntityId: rack.RackId,
                numericVal: rack.StoredEnergyKwh, valDisplay: $"{rack.StoredEnergyKwh:N0} kWh", plantHealthMap));

            var rCapLvl = rack.EffectiveCapacityKwh <= rack.NominalCapacityKwh * 0.82 ? ScadaSensorHealthLevel.CRITICAL
                : (rack.EffectiveCapacityKwh <= rack.NominalCapacityKwh * 0.85 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
            list.Add(MakeSensor(
                $"{rack.RackId}-CAP", "Grid / BESS", $"BESS Rack #{rackNum} Usable Capacity",
                rCapLvl, rCapLvl.ToString(), baseRackMs + 10, rackJitter, tick,
                owner: EngineId.PLANT_BESS_GRID, hostEntityId: rack.RackId,
                numericVal: rack.EffectiveCapacityKwh, valDisplay: $"{rack.EffectiveCapacityKwh:N0} kWh", plantHealthMap));

            list.Add(MakeSensor(
                $"{rack.RackId}-CHG-A", "Electrical", $"BESS Rack #{rackNum} Charge Current",
                rack.ChargeCurrentA >= 1350.0 ? ScadaSensorHealthLevel.CRITICAL
                    : (rack.ChargeCurrentA >= 1000.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE),
                "ONLINE", baseRackMs + 12, rackJitter, tick,
                owner: EngineId.PLANT_BESS_GRID, hostEntityId: rack.RackId,
                numericVal: rack.ChargeCurrentA, valDisplay: $"{rack.ChargeCurrentA:F1} A", plantHealthMap));

            list.Add(MakeSensor(
                $"{rack.RackId}-DIS-A", "Electrical", $"BESS Rack #{rackNum} Discharge Current",
                rack.DischargeCurrentA >= 1350.0 ? ScadaSensorHealthLevel.CRITICAL
                    : (rack.DischargeCurrentA >= 1000.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE),
                "ONLINE", baseRackMs + 14, rackJitter, tick,
                owner: EngineId.PLANT_BESS_GRID, hostEntityId: rack.RackId,
                numericVal: rack.DischargeCurrentA, valDisplay: $"{rack.DischargeCurrentA:F1} A", plantHealthMap));

            var rInvLvl = rack.DcAcInverterTempC >= 88.0 ? ScadaSensorHealthLevel.CRITICAL
                : (rack.DcAcInverterTempC >= 72.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
            list.Add(MakeSensor(
                $"{rack.RackId}-INV-TMP", "Electrical", $"BESS Rack #{rackNum} DC/AC Converter Temp",
                rInvLvl, rInvLvl.ToString(), baseRackMs + 16, rackJitter, tick,
                owner: EngineId.PLANT_BESS_GRID, hostEntityId: rack.RackId,
                numericVal: rack.DcAcInverterTempC, valDisplay: $"{rack.DcAcInverterTempC:F1} °C", plantHealthMap));

            var rChgrLvl = rack.AcDcChargerTempC >= 86.0 ? ScadaSensorHealthLevel.CRITICAL
                : (rack.AcDcChargerTempC >= 70.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
            list.Add(MakeSensor(
                $"{rack.RackId}-CHGR-TMP", "Electrical", $"BESS Rack #{rackNum} AC/DC Charge Controller Temp",
                rChgrLvl, rChgrLvl.ToString(), baseRackMs + 18, rackJitter, tick,
                owner: EngineId.PLANT_BESS_GRID, hostEntityId: rack.RackId,
                numericVal: rack.AcDcChargerTempC, valDisplay: $"{rack.AcDcChargerTempC:F1} °C", plantHealthMap));

            var rHealthLvl = rack.IsEolIsolated || rack.CellHealthPct <= 5.0 ? ScadaSensorHealthLevel.CRITICAL
                : (rack.CellHealthPct <= BessRackTelemetry.CellHealthWarningThresholdPct ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
            list.Add(MakeSensor(
                $"{rack.RackId}-CELL-HLTH", "Grid / BESS", $"BESS Rack #{rackNum} Cell Health",
                rHealthLvl, rack.IsEolIsolated ? "EOL ISOLATED" : rHealthLvl.ToString(), baseRackMs + 20, rackJitter, tick,
                owner: EngineId.PLANT_BESS_GRID, hostEntityId: rack.RackId,
                numericVal: rack.CellHealthPct, valDisplay: $"{rack.CellHealthPct:F1}%", plantHealthMap));

            var rDvLvl = rack.DeltaCellMv >= 80.0 ? ScadaSensorHealthLevel.CRITICAL
                : (rack.DeltaCellMv >= 45.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
            list.Add(MakeSensor(
                $"{rack.RackId}-CELL-DV", "Grid / BESS", $"BESS Rack #{rackNum} Cell Voltage Spread",
                rDvLvl, rDvLvl.ToString(), baseRackMs + 22, rackJitter, tick,
                owner: EngineId.PLANT_BESS_GRID, hostEntityId: rack.RackId,
                numericVal: rack.DeltaCellMv, valDisplay: $"{rack.DeltaCellMv:F1} mV", plantHealthMap));

            var rCycLvl = rack.EquivalentChargeCycles >= 1950.0 ? ScadaSensorHealthLevel.CRITICAL
                : (rack.EquivalentChargeCycles >= 1600.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
            list.Add(MakeSensor(
                $"{rack.RackId}-CYCLES", "Grid / BESS", $"BESS Rack #{rackNum} Thermal Cycle Counter",
                rCycLvl, rCycLvl.ToString(), baseRackMs + 24, rackJitter, tick,
                owner: EngineId.PLANT_BESS_GRID, hostEntityId: rack.RackId,
                numericVal: rack.EquivalentChargeCycles, valDisplay: $"{rack.EquivalentChargeCycles:F0} cycles", plantHealthMap));

            var rCoolLvl = rack.CoolantFlowPct <= 30.0 ? ScadaSensorHealthLevel.CRITICAL
                : (rack.CoolantFlowPct <= 60.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
            list.Add(MakeSensor(
                $"{rack.RackId}-COOL-FLW", "Safety", $"BESS Rack #{rackNum} Glycol Coolant Flow",
                rCoolLvl, rCoolLvl.ToString(), baseRackMs + 26, rackJitter, tick,
                owner: EngineId.PLANT_BESS_GRID, hostEntityId: rack.RackId,
                numericVal: rack.CoolantFlowPct, valDisplay: $"{rack.CoolantFlowPct:F0}%", plantHealthMap));
        }

        var pcsPfLevel = subTel.BessPcsPowerFactor <= 0.85 ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.BessPcsPowerFactor <= 0.92 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "BES-001-PCS-PF", "Electrical",
            "BESS PCS Power Factor Meter",
            pcsPfLevel, pcsPfLevel.ToString(),
            baseMs: 56, jitterMs: 11, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "BES-001",
            numericVal: subTel.BessPcsPowerFactor,
            valDisplay: $"{subTel.BessPcsPowerFactor:F3} PF",
            plantHealthMap));

        var offGasH2Level = subTel.BessOffGasPpm >= 100.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.BessOffGasPpm >= 25.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "BES-001-OFFGAS-H2", "Safety",
            "BESS Hydrogen (H₂) Off-Gas Detector",
            offGasH2Level, offGasH2Level == ScadaSensorHealthLevel.ONLINE ? "ARMED" : "GAS ALERT",
            baseMs: 150, jitterMs: 24, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "BES-001",
            numericVal: subTel.BessOffGasPpm,
            valDisplay: $"{subTel.BessOffGasPpm:F1} ppm",
            plantHealthMap));

        var offGasCoLevel = subTel.BessOffGasCoPpm >= 120.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.BessOffGasCoPpm >= 35.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "BES-001-OFFGAS-CO", "Safety",
            "BESS Carbon Monoxide (CO) Off-Gas Detector",
            offGasCoLevel, offGasCoLevel == ScadaSensorHealthLevel.ONLINE ? "ARMED" : "GAS ALERT",
            baseMs: 154, jitterMs: 24, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "BES-001",
            numericVal: subTel.BessOffGasCoPpm,
            valDisplay: $"{subTel.BessOffGasCoPpm:F1} ppm",
            plantHealthMap));

        var hvacLevel = subTel.BessHvacTempC >= 42.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.BessHvacTempC >= 34.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "BES-001-HVAC-TMP", "Safety",
            "BESS Container HVAC Supply Temp",
            hvacLevel, hvacLevel.ToString(),
            baseMs: 480, jitterMs: 65, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "BES-001",
            numericVal: subTel.BessHvacTempC,
            valDisplay: $"{subTel.BessHvacTempC:F1} °C",
            plantHealthMap));

        var imdLevel = subTel.BessInsulationMohm <= 25.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.BessInsulationMohm <= 100.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "BES-001-DC-IMD", "Electrical",
            "BESS DC Insulation Resistance (IMD)",
            imdLevel, imdLevel.ToString(),
            baseMs: 195, jitterMs: 28, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "BES-001",
            numericVal: subTel.BessInsulationMohm,
            valDisplay: $"{subTel.BessInsulationMohm:F0} MΩ",
            plantHealthMap));

        var xfmrOilLevel = subTel.MainXfmrTopOilTempC >= 98.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.MainXfmrTopOilTempC >= 82.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "SUB-001-XFMR-OIL", "Electrical",
            "138 kV Main XFMR Top-Oil Temp RTD",
            xfmrOilLevel, xfmrOilLevel.ToString(),
            baseMs: 210, jitterMs: 32, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: subTel.MainXfmrTopOilTempC,
            valDisplay: $"{subTel.MainXfmrTopOilTempC:F1} °C",
            plantHealthMap));

        double xfmrWdgTempC = Math.Round(subTel.MainXfmrTopOilTempC + 9.0, 1);
        var xfmrWdgLevel = xfmrWdgTempC >= 110.0 ? ScadaSensorHealthLevel.CRITICAL
            : (xfmrWdgTempC >= 92.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "SUB-001-XFMR-WDG", "Electrical",
            "138 kV Main XFMR Winding Hotspot RTD",
            xfmrWdgLevel, xfmrWdgLevel.ToString(),
            baseMs: 214, jitterMs: 32, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: xfmrWdgTempC,
            valDisplay: $"{xfmrWdgTempC:F1} °C",
            plantHealthMap));

        var dgaLevel = subTel.MainXfmrDgaH2Ppm >= 300.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.MainXfmrDgaH2Ppm >= 120.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "SUB-001-XFMR-DGA", "Electrical",
            "138 kV Main XFMR Dissolved Gas (DGA H₂)",
            dgaLevel, dgaLevel.ToString(),
            baseMs: 1_250, jitterMs: 180, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: subTel.MainXfmrDgaH2Ppm,
            valDisplay: $"{subTel.MainXfmrDgaH2Ppm:F1} ppm",
            plantHealthMap));

        list.Add(MakeSensor(
            "SUB-001-XFMR-BUCH", "Safety",
            "138 kV Main XFMR Buchholz Gas Relay",
            subTel.MainXfmrBuchholzNormal ? ScadaSensorHealthLevel.ONLINE : ScadaSensorHealthLevel.CRITICAL,
            subTel.MainXfmrBuchholzNormal ? "NORMAL" : "TRIPPED",
            baseMs: 120, jitterMs: 20, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: subTel.MainXfmrBuchholzNormal ? 0.0 : 2.0,
            valDisplay: subTel.MainXfmrBuchholzNormal ? "NORMAL" : "TRIPPED",
            plantHealthMap));

        var sf6Level = subTel.PoiBreakerSf6PressureBar <= 5.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.PoiBreakerSf6PressureBar <= 5.5 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "SUB-001-BRK-SF6", "Safety",
            "138 kV Main Breaker SF₆ Gas Pressure",
            sf6Level, sf6Level.ToString(),
            baseMs: 260, jitterMs: 35, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: subTel.PoiBreakerSf6PressureBar,
            valDisplay: $"{subTel.PoiBreakerSf6PressureBar:F2} bar",
            plantHealthMap));

        var syncLevel = subTel.PoiSyncDeltaHz >= 0.50
            ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.PoiSyncDeltaHz >= 0.15 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "SUB-001-POI-SYNC", "Grid / BESS",
            "POI ANSI 25 Synchroscope Delta Hz",
            syncLevel, syncLevel == ScadaSensorHealthLevel.ONLINE ? "IN SYNC" : "OUT OF SYNC",
            baseMs: 24, jitterMs: 6, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: subTel.PoiSyncDeltaHz,
            valDisplay: $"{subTel.PoiSyncDeltaHz:F2} Hz",
            plantHealthMap));

        var poiPfLevel = subTel.PoiPowerFactor <= 0.85 ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.PoiPowerFactor <= 0.92 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "SUB-001-POI-PF", "Grid / BESS",
            "138 kV POI Power Factor Meter",
            poiPfLevel, poiPfLevel.ToString(),
            baseMs: 28, jitterMs: 6, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: subTel.PoiPowerFactor,
            valDisplay: $"{subTel.PoiPowerFactor:F3} PF",
            plantHealthMap));

        var faLevel = feederAAsset is not null && (feederAAsset.Faulted || feederAAsset.FireActive)
            ? ScadaSensorHealthLevel.CRITICAL
            : (feederAAsset is not null && (!feederAAsset.BreakerClosed || feederAAsset.LotoLocked) ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        string faStatus = feederAAsset?.LotoLocked == true ? "LOTO" : (feederAAsset?.BreakerClosed == false ? "OPEN" : faLevel.ToString());
        list.Add(MakeSensor(
            "FDR-001-PWR", "Electrical",
            "34.5 kV Collector Feeder A Power Meter",
            faLevel, faStatus,
            baseMs: 46, jitterMs: 10, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "FDR-001",
            numericVal: feederAMw,
            valDisplay: $"{feederAMw:F2} MW",
            plantHealthMap));

        double feederAAmps = Math.Round(feederAMw * 16.7, 1);
        list.Add(MakeSensor(
            "FDR-001-CURR", "Electrical",
            "34.5 kV Collector Feeder A Current CT",
            faLevel, faStatus,
            baseMs: 48, jitterMs: 10, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "FDR-001",
            numericVal: feederAAmps,
            valDisplay: $"{feederAAmps:F0} A",
            plantHealthMap));

        var fbLevel = feederBAsset is not null && (feederBAsset.Faulted || feederBAsset.FireActive)
            ? ScadaSensorHealthLevel.CRITICAL
            : (feederBAsset is not null && (!feederBAsset.BreakerClosed || feederBAsset.LotoLocked) ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        string fbStatus = feederBAsset?.LotoLocked == true ? "LOTO" : (feederBAsset?.BreakerClosed == false ? "OPEN" : fbLevel.ToString());
        list.Add(MakeSensor(
            "FDR-002-PWR", "Electrical",
            "34.5 kV Collector Feeder B Power Meter",
            fbLevel, fbStatus,
            baseMs: 48, jitterMs: 10, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "FDR-002",
            numericVal: feederBMw,
            valDisplay: $"{feederBMw:F2} MW",
            plantHealthMap));

        double feederBAmps = Math.Round(feederBMw * 16.7, 1);
        list.Add(MakeSensor(
            "FDR-002-CURR", "Electrical",
            "34.5 kV Collector Feeder B Current CT",
            fbLevel, fbStatus,
            baseMs: 50, jitterMs: 10, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "FDR-002",
            numericVal: feederBAmps,
            valDisplay: $"{feederBAmps:F0} A",
            plantHealthMap));

        var dc125Level = subTel.StationDcBusVoltageV <= 108.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.StationDcBusVoltageV <= 118.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "SUB-001-DC-125V", "Electrical",
            "Station 125 V DC Control Bus Voltage",
            dc125Level, dc125Level.ToString(),
            baseMs: 88, jitterMs: 15, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: subTel.StationDcBusVoltageV,
            valDisplay: $"{subTel.StationDcBusVoltageV:F1} V DC",
            plantHealthMap));

        var dieselLevel = subTel.DieselFuelReservePct <= 12.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.DieselFuelReservePct <= 30.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "SUB-001-AUX-DSL", "Grid / BESS",
            "Black-Start Diesel Fuel Level",
            dieselLevel, subTel.DieselRunState == 1 ? "RUNNING" : dieselLevel.ToString(),
            baseMs: 920, jitterMs: 110, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: subTel.DieselFuelReservePct,
            valDisplay: $"{subTel.DieselFuelReservePct:F1}%",
            plantHealthMap));

        var dieselTempLevel = subTel.DieselTempC >= 105.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.DieselTempC >= 96.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "SUB-001-DSL-TEMP", "Grid / BESS",
            "Backup Diesel Coolant Temperature",
            dieselTempLevel, dieselTempLevel.ToString(),
            baseMs: 840, jitterMs: 95, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: subTel.DieselTempC,
            valDisplay: $"{subTel.DieselTempC:F1} °C",
            plantHealthMap));

        var dieselOilLevel = subTel.DieselRunState == 1
            ? (subTel.DieselOilPressureBar <= 1.8
                ? ScadaSensorHealthLevel.CRITICAL
                : (subTel.DieselOilPressureBar <= 2.6 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE))
            : ScadaSensorHealthLevel.ONLINE;
        list.Add(MakeSensor(
            "SUB-001-DSL-OILP", "Grid / BESS",
            "Backup Diesel Oil Pressure",
            dieselOilLevel, subTel.DieselRunState == 1 ? dieselOilLevel.ToString() : "IDLE",
            baseMs: 820, jitterMs: 90, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: subTel.DieselOilPressureBar,
            valDisplay: $"{subTel.DieselOilPressureBar:F2} bar",
            plantHealthMap));

        var dieselRunLevel = plant.DieselFailedToStartLocked
            ? ScadaSensorHealthLevel.CRITICAL
            : ScadaSensorHealthLevel.ONLINE;
        string dieselRunLabel = subTel.DieselRunState == 1
            ? "RUN (1)"
            : (plant.DieselFailedToStartLocked ? "LOCKED (0)" : "OFF (0)");
        list.Add(MakeSensor(
            "SUB-001-DSL-RUN", "Grid / BESS",
            "Backup Diesel Run State",
            dieselRunLevel, dieselRunLabel,
            baseMs: 780, jitterMs: 80, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: subTel.DieselRunState,
            valDisplay: subTel.DieselRunState == 1 ? "1 (RUN)" : "0 (OFF)",
            plantHealthMap));

        list.Add(MakeSensor(
            "SUB-001-DSL-HRS", "Grid / BESS",
            "Backup Diesel Runtime Hours",
            ScadaSensorHealthLevel.ONLINE, "LOGGED",
            baseMs: 960, jitterMs: 100, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: subTel.DieselTotalRuntimeHours,
            valDisplay: $"{subTel.DieselTotalRuntimeHours:F1} hr",
            plantHealthMap));

        var ptpLevel = subTel.PtpSyncOffsetNs >= 2000.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.PtpSyncOffsetNs >= 500.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "SUB-001-PTP-CLK", "Grid / BESS",
            "Substation GPS/PTP Time Offset",
            ptpLevel, ptpLevel == ScadaSensorHealthLevel.ONLINE ? "LOCKED" : "DRIFT",
            baseMs: 640, jitterMs: 85, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: subTel.PtpSyncOffsetNs,
            valDisplay: $"{subTel.PtpSyncOffsetNs:F0} ns",
            plantHealthMap));

        // --- HV SWITCHYARD, BESS SECURITY CONTACTS, SEPARATE THERMAL & MOTION CAMERAS & LATERAL OT-IDS ---
        var (subSecLvl, subSecLbl, subSecNum) = MapSecurityStatus(subTel.SubstationSecurityStatus);
        list.Add(MakeSensor(
            "SUB-001-DOOR-PACS", "Security",
            "Substation Control House Door Contact",
            subSecLvl, subSecLbl,
            baseMs: 145, jitterMs: 25, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: subSecNum,
            valDisplay: subSecLbl,
            plantHealthMap));

        var subThermalLvl = subTel.SubstationThermalCamMaxTempC >= 95.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.SubstationThermalCamMaxTempC >= 78.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "SUB-001-THRM-CAM", "Safety",
            "HV Switchyard Radiometric Thermal Camera",
            subThermalLvl,
            subThermalLvl == ScadaSensorHealthLevel.CRITICAL ? "HOT SPOT CRIT" : (subThermalLvl == ScadaSensorHealthLevel.WARNING ? "HOT SPOT" : "ONLINE"),
            baseMs: 420, jitterMs: 65, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: subTel.SubstationThermalCamMaxTempC,
            valDisplay: $"{subTel.SubstationThermalCamMaxTempC:F1} °C",
            plantHealthMap));

        var (subCamLvl, subCamLbl, subCamNum) = MapSecurityStatus(subTel.SubstationThermalCamStatus);
        list.Add(MakeSensor(
            "SUB-001-MOT-CAM", "Security",
            "HV Switchyard Perimeter Motion Detector",
            subCamLvl, subCamLbl,
            baseMs: 380, jitterMs: 55, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: subCamNum,
            valDisplay: subCamLbl,
            plantHealthMap));

        var (bessSecLvl, bessSecLbl, bessSecNum) = MapSecurityStatus(subTel.BessSecurityStatus);
        list.Add(MakeSensor(
            "BES-001-CAB-TMPR", "Security",
            "BESS Enclosure Door Tamper Switch",
            bessSecLvl, bessSecLbl,
            baseMs: 165, jitterMs: 28, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "BES-001",
            numericVal: bessSecNum,
            valDisplay: bessSecLbl,
            plantHealthMap));

        var bessThermalLvl = subTel.BessThermalCamMaxTempC >= 68.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (subTel.BessThermalCamMaxTempC >= 50.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "BES-001-THRM-CAM", "Safety",
            "BESS Yard Radiometric Thermal Camera",
            bessThermalLvl,
            bessThermalLvl == ScadaSensorHealthLevel.CRITICAL ? "HOT SPOT CRIT" : (bessThermalLvl == ScadaSensorHealthLevel.WARNING ? "HOT SPOT" : "ONLINE"),
            baseMs: 440, jitterMs: 70, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "BES-001",
            numericVal: subTel.BessThermalCamMaxTempC,
            valDisplay: $"{subTel.BessThermalCamMaxTempC:F1} °C",
            plantHealthMap));

        var (bessCamLvl, bessCamLbl, bessCamNum) = MapSecurityStatus(subTel.BessThermalCamStatus);
        list.Add(MakeSensor(
            "BES-001-MOT-CAM", "Security",
            "BESS Yard Perimeter Motion Detector",
            bessCamLvl, bessCamLbl,
            baseMs: 400, jitterMs: 60, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "BES-001",
            numericVal: bessCamNum,
            valDisplay: bessCamLbl,
            plantHealthMap));

        var (subIdsLvl, subIdsLbl, subIdsNum) = MapSecurityStatus(subTel.SubstationOtIdsStatus);
        list.Add(MakeSensor(
            "SUB-001-OT-IDS", "Security",
            "Substation OT-IDS Network TAP",
            subIdsLvl, subIdsLbl,
            baseMs: 95, jitterMs: 18, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "SUB-001",
            numericVal: subIdsNum,
            valDisplay: subIdsLbl,
            plantHealthMap));

        var (bessIdsLvl, bessIdsLbl, bessIdsNum) = MapSecurityStatus(subTel.BessOtIdsStatus);
        list.Add(MakeSensor(
            "BES-001-OT-IDS", "Security",
            "BESS VLAN Lateral OT-IDS TAP",
            bessIdsLvl, bessIdsLbl,
            baseMs: 98, jitterMs: 18, tick,
            owner: EngineId.PLANT_BESS_GRID,
            hostEntityId: "BES-001",
            numericVal: bessIdsNum,
            valDisplay: bessIdsLbl,
            plantHealthMap));

        // --- SITE-WIDE WEATHER & METEOROLOGICAL MONITORS (STRICTLY SINGLE-VALUE) ---
        var windLevel = wx.FreeStreamWindSpeedMps >= 22.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (wx.FreeStreamWindSpeedMps >= 14.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);

        list.Add(MakeSensor(
            "MET-001-ANEM-90", "Weather",
            "Met Mast #1 Hub Wind Speed (90m)",
            windLevel, windLevel.ToString(),
            baseMs: 860, jitterMs: 120, tick,
            owner: EngineId.WEATHER_SITE,
            hostEntityId: "MET-001",
            numericVal: wx.FreeStreamWindSpeedMps,
            valDisplay: $"{wx.FreeStreamWindSpeedMps:F1} m/s",
            wxHealthMap));

        list.Add(MakeSensor(
            "MET-001-VANE-90", "Weather",
            "Met Mast #1 Hub Wind Direction Vane",
            ScadaSensorHealthLevel.ONLINE, "ONLINE",
            baseMs: 870, jitterMs: 120, tick,
            owner: EngineId.WEATHER_SITE,
            hostEntityId: "MET-001",
            numericVal: wx.WindDirectionDeg,
            valDisplay: $"{wx.WindDirectionDeg:F0}°",
            wxHealthMap));

        const double shearExponent = 0.14;
        double lowerWindMps = wx.FreeStreamWindSpeedMps * Math.Pow(40.0 / 90.0, shearExponent);
        var lowerWindLevel = windLevel == ScadaSensorHealthLevel.CRITICAL
            ? ScadaSensorHealthLevel.WARNING
            : ScadaSensorHealthLevel.ONLINE;
        list.Add(MakeSensor(
            "MET-001-ANEM-40", "Weather",
            "Met Mast #1 Lower Wind Speed (40m)",
            lowerWindLevel, lowerWindLevel.ToString(),
            baseMs: 910, jitterMs: 125, tick,
            owner: EngineId.WEATHER_SITE,
            hostEntityId: "MET-001",
            numericVal: lowerWindMps,
            valDisplay: $"{lowerWindMps:F1} m/s",
            wxHealthMap));

        list.Add(MakeSensor(
            "MET-002-LIDAR", "Weather",
            "Site LiDAR Mean Wind Speed Profiler",
            windLevel, windLevel.ToString(),
            baseMs: 2_420, jitterMs: 380, tick,
            owner: EngineId.WEATHER_SITE,
            hostEntityId: "MET-002",
            numericVal: wx.FreeStreamWindSpeedMps,
            valDisplay: $"{wx.FreeStreamWindSpeedMps:F1} m/s",
            wxHealthMap));

        var gustLevel = wx.GustWindSpeedMps >= 26.0 ? ScadaSensorHealthLevel.CRITICAL
            : (wx.GustWindSpeedMps >= 18.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "MET-002-GUST", "Weather",
            "Site LiDAR Peak Wind Gust Sensor",
            gustLevel, gustLevel.ToString(),
            baseMs: 2_450, jitterMs: 380, tick,
            owner: EngineId.WEATHER_SITE,
            hostEntityId: "MET-002",
            numericVal: wx.GustWindSpeedMps,
            valDisplay: $"{wx.GustWindSpeedMps:F1} m/s",
            wxHealthMap));

        var atmoTempLevel = wx.AmbientTempC >= 45.0 ? ScadaSensorHealthLevel.CRITICAL
            : (wx.AmbientTempC >= 35.0 || wx.AmbientTempC <= -15.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "MET-001-TEMP", "Weather",
            "Site Ambient Air Temperature Probe",
            atmoTempLevel, atmoTempLevel.ToString(),
            baseMs: 4_180, jitterMs: 540, tick,
            owner: EngineId.WEATHER_SITE,
            hostEntityId: "MET-001",
            numericVal: wx.AmbientTempC,
            valDisplay: $"{wx.AmbientTempC:F1} °C",
            wxHealthMap));

        double baroHpa = Math.Round(1013.25 - (wx.PrecipitationMmph * 0.9) - Math.Max(0.0, (wx.FreeStreamWindSpeedMps - 10.0) * 0.6), 1);
        var baroLevel = baroHpa <= 965.0 ? ScadaSensorHealthLevel.CRITICAL
            : (baroHpa <= 985.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "MET-001-BARO", "Weather",
            "Site Barometric Pressure Sensor",
            baroLevel, baroLevel.ToString(),
            baseMs: 4_220, jitterMs: 520, tick,
            owner: EngineId.WEATHER_SITE,
            hostEntityId: "MET-001",
            numericVal: baroHpa,
            valDisplay: $"{baroHpa:F1} hPa",
            wxHealthMap));

        var humidLevel = wx.RelativeHumidityPct >= 96.0 ? ScadaSensorHealthLevel.CRITICAL
            : (wx.RelativeHumidityPct >= 88.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "MET-001-HUMID", "Weather",
            "Site Relative Humidity Hygrometer",
            humidLevel, humidLevel.ToString(),
            baseMs: 4_260, jitterMs: 520, tick,
            owner: EngineId.WEATHER_SITE,
            hostEntityId: "MET-001",
            numericVal: wx.RelativeHumidityPct,
            valDisplay: $"{wx.RelativeHumidityPct:F0}%",
            wxHealthMap));

        var densLevel = wx.AirDensityKgM3 <= 0.95 ? ScadaSensorHealthLevel.CRITICAL
            : (wx.AirDensityKgM3 <= 1.05 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "MET-001-DENS", "Weather",
            "Site Air Density Transmitter",
            densLevel, densLevel.ToString(),
            baseMs: 4_300, jitterMs: 520, tick,
            owner: EngineId.WEATHER_SITE,
            hostEntityId: "MET-001",
            numericVal: wx.AirDensityKgM3,
            valDisplay: $"{wx.AirDensityKgM3:F3} kg/m³",
            wxHealthMap));

        double avianPct = Math.Round(wx.AvianFlockActivityRatio * 100.0, 1);
        var avianLevel = avianPct >= 85.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (avianPct >= 55.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "MET-001-AVIAN-RDR", "Weather",
            "Avian Surveillance Radar",
            avianLevel, wx.WildlifeCurtailmentActive && avianPct >= 55.0 ? "CURTAILING" : avianLevel.ToString(),
            baseMs: 2_850, jitterMs: 320, tick,
            owner: EngineId.WEATHER_SITE,
            hostEntityId: "MET-001",
            numericVal: avianPct,
            valDisplay: $"{avianPct:F0}%",
            wxHealthMap));

        double batPct = Math.Round(wx.BatActivityRatio * 100.0, 1);
        var batLevel = batPct >= 85.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (batPct >= 55.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "MET-001-BAT-DET", "Weather",
            "Ultrasonic Acoustic Bat Detector",
            batLevel, wx.WildlifeCurtailmentActive && batPct >= 55.0 ? "CURTAILING" : batLevel.ToString(),
            baseMs: 3_120, jitterMs: 360, tick,
            owner: EngineId.WEATHER_SITE,
            hostEntityId: "MET-001",
            numericVal: batPct,
            valDisplay: $"{batPct:F0}%",
            wxHealthMap));

        var iceLevel = wx.AmbientTempC <= 0.0 && wx.PrecipitationMmph > 0.5
            ? ScadaSensorHealthLevel.WARNING
            : ScadaSensorHealthLevel.ONLINE;
        double iceRiskPct = iceLevel == ScadaSensorHealthLevel.WARNING ? 65.0 : 0.0;
        list.Add(MakeSensor(
            "MET-002-ICE", "Weather",
            "Ultrasonic Rime-Ice Detector",
            iceLevel, iceLevel == ScadaSensorHealthLevel.WARNING ? "ICING" : "ONLINE",
            baseMs: 5_750, jitterMs: 650, tick,
            owner: EngineId.WEATHER_SITE,
            hostEntityId: "MET-002",
            numericVal: iceRiskPct,
            valDisplay: $"{iceRiskPct:F0}%",
            wxHealthMap));

        var rainLevel = wx.PrecipitationMmph >= 12.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (wx.PrecipitationMmph >= 5.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "MET-001-RAIN", "Weather",
            "Tipping-Bucket Rain Gauge",
            rainLevel, rainLevel.ToString(),
            baseMs: 12_400, jitterMs: 1_200, tick,
            owner: EngineId.WEATHER_SITE,
            hostEntityId: "MET-001",
            numericVal: wx.PrecipitationMmph,
            valDisplay: $"{wx.PrecipitationMmph:F1} mm/h",
            wxHealthMap));

        double culvertDepthMm = Math.Round(wx.PrecipitationMmph * 22.0, 0);
        var floodLevel = wx.PrecipitationMmph >= 18.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (wx.PrecipitationMmph >= 12.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            "CLV-001-FLOOD", "Weather",
            "South Culvert Flood Water Depth Sensor",
            floodLevel, floodLevel == ScadaSensorHealthLevel.CRITICAL ? "FLOOD" : floodLevel.ToString(),
            baseMs: 14_850, jitterMs: 1_450, tick,
            owner: EngineId.WEATHER_SITE,
            hostEntityId: "CLV-001",
            numericVal: culvertDepthMm,
            valDisplay: $"{culvertDepthMm:F0} mm",
            wxHealthMap));

        // --- SITE-WIDE PERIMETER SECURITY (SINGLE-CONTACT PER SENSOR) ---
        var sec = wx.SafeSiteSecurity;
        bool isOffshore = wx.SiteAccessMode == SiteAccessMode.OFFSHORE;

        AddSiteSecuritySensor(list, wxHealthMap, sec, "FNC-001-PIDS", "West Fence Fiber-Optic PIDS", "FNC-001",
            baseMs: 1_450, jitterMs: 210, tick, isOffshore, "West Boundary");
        AddSiteSecuritySensor(list, wxHealthMap, sec, "FNC-001-RADAR", "West Perimeter Surveillance Radar", "FNC-001",
            baseMs: 1_120, jitterMs: 165, tick, isOffshore, "West Ridge Radar");
        AddSiteSecuritySensor(list, wxHealthMap, sec, "FNC-001-SEISMIC", "West Fence Buried Seismic Array", "FNC-001",
            baseMs: 1_850, jitterMs: 240, tick, isOffshore, "West Tunneling Array");

        AddSiteSecuritySensor(list, wxHealthMap, sec, "FNC-002-PIDS", "East Fence Fiber-Optic PIDS", "FNC-002",
            baseMs: 1_520, jitterMs: 220, tick, isOffshore, "East Boundary");
        AddSiteSecuritySensor(list, wxHealthMap, sec, "FNC-002-RADAR", "East Perimeter Surveillance Radar", "FNC-002",
            baseMs: 1_180, jitterMs: 170, tick, isOffshore, "East Treeline Radar");
        AddSiteSecuritySensor(list, wxHealthMap, sec, "FNC-002-SEISMIC", "East Fence Buried Seismic Array", "FNC-002",
            baseMs: 1_910, jitterMs: 250, tick, isOffshore, "East Tunneling Array");

        AddSiteSecuritySensor(list, wxHealthMap, sec, "GAT-001-PACS", "South Entry Gate Contact Sensor", "GAT-001",
            baseMs: 310, jitterMs: 55, tick, isOffshore, "South Gate");
        AddSiteSecuritySensor(list, wxHealthMap, sec, "GAT-002-PACS", "North Service Gate Contact Sensor", "GAT-002",
            baseMs: 340, jitterMs: 60, tick, isOffshore, "North Gate");

        AddSiteSecuritySensor(list, wxHealthMap, sec, "ADM-001-PACS", "Admin HQ Main Door Contact Sensor", "ADM-001",
            baseMs: 140, jitterMs: 24, tick, isOffshore: false, "Admin HQ Door");
        AddSiteSecuritySensor(list, wxHealthMap, sec, "ADM-001-BIOM", "Admin HQ Biometric Access Reader", "ADM-001",
            baseMs: 110, jitterMs: 18, tick, isOffshore: false, "Admin Biometric Reader");
        AddSiteSecuritySensor(list, wxHealthMap, sec, "ADM-001-GLASS", "Admin HQ Acoustic Glass-Break Array", "ADM-001",
            baseMs: 125, jitterMs: 20, tick, isOffshore: false, "Admin Glass Array");
        AddSiteSecuritySensor(list, wxHealthMap, sec, "ADM-001-OT-IDS", "Admin SCADA Core Lateral OT-IDS Probe", "ADM-001",
            baseMs: 85, jitterMs: 15, tick, isOffshore: false, "SCADA OT-IDS TAP");

        ApplyLiveControllerMetadata(list, startIndex, snapshot, DrivetrainArchetype.GEARED_DFIG);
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
        ScadaSnapshot snapshot,
        DrivetrainArchetype turbineArchetype)
    {
        for (int i = startIndex; i < list.Count; i++)
        {
            var item = list[i];
            var def = ControllerModuleCatalog.ResolveByModuleId(item.ControllerModuleId, turbineArchetype);
            var health = ResolveControllerHealth(snapshot, def, item.ControllerModuleId);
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
