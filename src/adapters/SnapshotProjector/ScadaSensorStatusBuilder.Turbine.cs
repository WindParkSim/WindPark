using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;

namespace WindPark.Adapters.SnapshotProjector;

public static partial class ScadaSensorStatusBuilder
{
    private static void AppendTurbineSensors(
        List<ScadaSensorStatusItem> list,
        ScadaSnapshot snapshot,
        TurbineUnitState unit,
        IReadOnlyDictionary<string, SupervisionHealthState> systemHealthMap)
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
            || (systemHealthMap.TryGetValue($"{uid}-converter-electrical", out var convHealth)
                && convHealth is SupervisionHealthState.WATCHDOG_FAULT or SupervisionHealthState.COMMS_LOSS);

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
            var airFiltLevel = tel.IntakeFilterDeltaPPa >= 340.0 ? ScadaSensorHealthLevel.CRITICAL
                : (tel.IntakeFilterDeltaPPa >= 220.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
            list.Add(MakeSensor(
                $"{uid}-AIR-FILT", "Safety",
                $"Nacelle Intake Air Filter ΔP Monitor ({uid})",
                airFiltLevel, airFiltLevel.ToString(),
                baseMs: 196, jitterMs: 22, tick,
                owner: EngineId.TURBINE_SUBSYSTEMS,
                hostEntityId: uid,
                numericVal: tel.IntakeFilterDeltaPPa,
                valDisplay: $"{tel.IntakeFilterDeltaPPa:F0} Pa ΔP",
                healthMap,
                componentKey: "seal"));
        }

        if (healthMap.ContainsKey($"{uid}-DAMP-POS"))
        {
            var dampLevel = unit.HvacDamperJammed ? ScadaSensorHealthLevel.CRITICAL : ScadaSensorHealthLevel.ONLINE;
            string dampVal = unit.HvacDamperJammed ? "JAMMED" : unit.HvacRecirculationMode.ToString();
            list.Add(MakeSensor(
                $"{uid}-DAMP-POS", "Safety",
                $"Nacelle Intake Louver Damper Position ({uid})",
                dampLevel, unit.HvacDamperJammed ? "JAMMED" : "ONLINE",
                baseMs: 198, jitterMs: 22, tick,
                owner: EngineId.TURBINE_SUBSYSTEMS,
                hostEntityId: uid,
                numericVal: unit.HvacDamperJammed ? 2.0 : (unit.HvacRecirculationMode == HvacRecirculationMode.SMOKE_RECIRC ? 1.0 : 0.0),
                valDisplay: dampVal,
                healthMap,
                componentKey: "seal"));
        }

        if (healthMap.ContainsKey($"{uid}-HVAC-HRS"))
        {
            var hvacHrsLevel = unit.HvacRuntimeHours >= 1440.0
                ? ScadaSensorHealthLevel.CRITICAL
                : (unit.HvacRuntimeHours >= 720.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
            list.Add(MakeSensor(
                $"{uid}-HVAC-HRS", "Safety",
                $"Nacelle HVAC Chiller Runtime Hours ({uid})",
                hvacHrsLevel, hvacHrsLevel.ToString(),
                baseMs: 204, jitterMs: 24, tick,
                owner: EngineId.TURBINE_SUBSYSTEMS,
                hostEntityId: uid,
                numericVal: unit.HvacRuntimeHours,
                valDisplay: $"{unit.HvacRuntimeHours:F1} hr",
                healthMap,
                componentKey: "seal"));
        }

        if (healthMap.ContainsKey($"{uid}-HVAC-RUN"))
        {
            var hvacRunLevel = unit.HvacCoolingFaulted ? ScadaSensorHealthLevel.CRITICAL : ScadaSensorHealthLevel.ONLINE;
            bool running = !unit.HvacCoolingFaulted && unit.HvacDrawMw > 0.001;
            list.Add(MakeSensor(
                $"{uid}-HVAC-RUN", "Safety",
                $"Nacelle HVAC Chiller Run Status ({uid})",
                hvacRunLevel, unit.HvacCoolingFaulted ? "FAULT" : (running ? "RUNNING" : "STANDBY"),
                baseMs: 206, jitterMs: 24, tick,
                owner: EngineId.TURBINE_SUBSYSTEMS,
                hostEntityId: uid,
                numericVal: unit.HvacCoolingFaulted ? 2.0 : (running ? 1.0 : 0.0),
                valDisplay: unit.HvacCoolingFaulted ? "OFF (FAULT)" : (running ? "RUNNING" : "STANDBY"),
                healthMap,
                componentKey: "seal"));
        }

        var iceDetLevel = unit.BladeIceAccumulationPct >= 60.0 ? ScadaSensorHealthLevel.CRITICAL
            : (unit.BladeIceAccumulationPct >= 25.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            $"{uid}-ICE-DET", "Safety",
            $"Blade Ice Accretion Detector ({uid})",
            iceDetLevel, iceDetLevel.ToString(),
            baseMs: 132, jitterMs: 18, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: unit.BladeIceAccumulationPct,
            valDisplay: $"{unit.BladeIceAccumulationPct:F0}%",
            healthMap,
            componentKey: "rotor"));

        double yawDelta = Math.Abs(((tel.YawAngleDeg - wx.WindDirectionDeg + 540.0) % 360.0) - 180.0);
        var yawErrLevel = unit.StormBroadsideDamageActive || yawDelta >= 35.0
            ? ScadaSensorHealthLevel.CRITICAL
            : (yawDelta >= 20.0 ? ScadaSensorHealthLevel.WARNING : ScadaSensorHealthLevel.ONLINE);
        list.Add(MakeSensor(
            $"{uid}-YAW-ERR", "Mechanical",
            $"Nacelle Yaw Heading Error Sensor ({uid})",
            yawErrLevel, unit.StormBroadsideDamageActive ? "ALIGN FAULT" : yawErrLevel.ToString(),
            baseMs: 78, jitterMs: 14, tick,
            owner: EngineId.TURBINE_SUBSYSTEMS,
            hostEntityId: uid,
            numericVal: yawDelta,
            valDisplay: $"{yawDelta:F0}°",
            healthMap,
            componentKey: "yaw"));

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

        ApplyLiveControllerMetadata(list, startIndex, systemHealthMap, unit.Archetype);
    }
}
