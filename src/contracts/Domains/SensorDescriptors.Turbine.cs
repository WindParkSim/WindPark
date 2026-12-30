using System.Collections.Concurrent;
using WindPark.Contracts.Common;
using WindPark.Contracts.Presets;

namespace WindPark.Contracts.Domains;

/// <summary>
/// Pre-allocated per-turbine Tier-3 controller module ID set cached once per TurbineId
/// so 48-turbine sensor evaluation allocates zero controller-ID strings per tick.
/// </summary>
public sealed record TurbineControllerIds(
    string IoDrvt,
    string PlcPtch,
    string IoGenr,
    string IoBrak,
    string PlcYawn,
    string IoNenv,
    string PlcConv,
    string RtuCms)
{
    private static readonly ConcurrentDictionary<string, TurbineControllerIds> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static TurbineControllerIds For(string turbineId) =>
        Cache.GetOrAdd(turbineId, static uid => new TurbineControllerIds(
            IoDrvt: $"{uid}-IO-DRVT",
            PlcPtch: $"{uid}-PLC-PTCH",
            IoGenr: $"{uid}-IO-GENR",
            IoBrak: $"{uid}-IO-BRAK",
            PlcYawn: $"{uid}-PLC-YAWN",
            IoNenv: $"{uid}-IO-NENV",
            PlcConv: $"{uid}-PLC-CONV",
            RtuCms: $"{uid}-RTU-CMS"));
}

/// <summary>
/// Stack-allocated evaluation context for per-turbine sensor descriptors (zero heap allocation).
/// </summary>
public readonly record struct TurbineSensorContext(
    string TurbineId,
    bool IsDirectDrive,
    TurbineComponentTelemetry Telemetry,
    TurbineSecurityPacsState SecurityPacs,
    TurbineControllerIds Controllers,
    double LocalWindMps,
    bool ConverterCommsLost,
    IReadOnlyDictionary<string, SensorHealthRecord>? HealthMap,
    TurbineModelCapabilities? Capabilities,
    bool IsCatalogCreation)
{
    public bool IsOptionalInstalled(string suffix, bool installedByCapabilities)
    {
        if (IsCatalogCreation)
        {
            return installedByCapabilities;
        }

        if (HealthMap is { Count: > 0 })
        {
            return HealthMap.ContainsKey($"{TurbineId}-{suffix}");
        }

        return installedByCapabilities;
    }
}

/// <summary>
/// Single-source declarative registry for all 56 per-turbine Tier-4 sensors covering Mechanical,
/// Electrical, Safety, Security (4 single-contact PACS), Nacelle Met, Converter/XFMR, Generator/Bearings,
/// Oil CMS, Blade Heaters, Active HVAC, Ice, Yaw, Yaw Brake/Motor, Reactive MVAr, and Yaw Backup Battery instrumentation.
/// </summary>
public static class TurbineSensorDescriptors
{
    // Canonical shared threshold constants consumed by both SCADA descriptors and TurbineSubsystemsEngine
    public const double RotorOverspeedWarningRpm = 17.5;
    public const double RotorOverspeedCriticalRpm = 21.0;
    public const double AcousticNoiseWarningDba = 104.0;
    public const double AcousticNoiseCriticalDba = 109.0;
    public const double DrivetrainVibWarningMmS = 2.8;
    public const double DrivetrainVibCriticalMmS = 5.0;
    public const double BrakePadWearWarningPct = 65.0;
    public const double BrakePadWearCriticalPct = 85.0;
    public const double BrakeDiscTempWarningC = 110.0;
    public const double BrakeDiscTempCriticalC = 180.0;
    public const double OilLevelWarningPct = 30.0;
    public const double OilLevelCriticalPct = 15.0;
    public const double OilTempWarningC = 72.0;
    public const double OilTempCriticalC = 88.0;
    public const double OilDebrisWarningPpm = 65.0;
    public const double OilDebrisCriticalPpm = 120.0;
    public const double LubeFilterDeltaPWarningBar = 1.6;
    public const double LubeFilterDeltaPCriticalBar = 2.4;
    public const double YawTwistWarningTurns = 2.2;
    public const double YawTwistCriticalTurns = 3.0;
    public const double YawErrorWarningDeg = 20.0;
    public const double YawErrorCriticalDeg = 35.0;
    public const double YawBackupBatteryWarningSocPct = 35.0;
    public const double YawBackupBatteryCriticalSocPct = 15.0;
    public const double YawBrakePadNominalDepthMm = 18.0;
    public const double YawBrakePadWarningDepthMm = 4.5;
    public const double YawBrakePadCriticalDepthMm = 2.0;
    public const double YawMotorTempWarningC = 85.0;
    public const double YawMotorTempCriticalC = 105.0;
    public const double TowerVibWarningMmS = 2.5;
    public const double TowerVibCriticalMmS = 4.5;
    public const double StatorTempWarningC = 92.0;
    public const double StatorTempDerateC = 102.0;
    public const double StatorTempCriticalC = 105.0;
    public const double ConverterTempWarningC = 78.0;
    public const double ConverterTempDerateC = 88.0;
    public const double ConverterTempCriticalC = 95.0;
    public const double ConverterTempTripC = 96.0;
    public const double DefaultAmbientDerateStartC = 30.0;
    public const double NacelleAmbientTempWarningC = 45.0;
    public const double NacelleAmbientTempCriticalC = 65.0;
    public const double NacelleHumidityWarnPct = 78.0;
    public const double NacelleHumidityCritPct = 92.0;
    public const double PitchAsymmetryWarningDeg = 1.5;
    public const double PitchAsymmetryCriticalDeg = 3.0;
    public const double PitchReserveWarningPct = 75.0;
    public const double PitchReserveCriticalPct = 55.0;
    public const double BladeIceWarningPct = 20.0;
    public const double BladeIceCriticalPct = 45.0;
    public const double IntakeFilterWarningPa = 220.0;
    public const double IntakeFilterCriticalPa = 340.0;
    public const double RuntimeServiceWarningHours = 720.0;
    public const double RuntimeServiceCriticalHours = 1440.0;

    private static SecuritySensorStatus ResolveBaseDoorStatus(TurbineSecurityPacsState pacs) =>
        pacs.TowerBaseDoorOpen
            ? (pacs.SecurityStatus is SecuritySensorStatus.DOOR_FORCED or SecuritySensorStatus.TAMPER
                ? SecuritySensorStatus.DOOR_FORCED
                : (pacs.SecurityStatus == SecuritySensorStatus.ACCESS_GRANTED
                    ? SecuritySensorStatus.ACCESS_GRANTED
                    : SecuritySensorStatus.DOOR_HELD_OPEN))
            : SecuritySensorStatus.ARMED;

    private static SensorEvaluationResult EvaluateSecurityStatus(SecuritySensorStatus status)
    {
        var (sev, lbl, _) = SecuritySensorStatusMapper.Map(status);
        return new SensorEvaluationResult(sev, lbl, ValueDisplayOverride: lbl);
    }

    private static SensorEvaluationResult EvaluateConverterThreshold(
        TurbineSensorContext ctx,
        double value,
        SensorThresholdSpec spec)
    {
        if (ctx.ConverterCommsLost)
        {
            return new SensorEvaluationResult(SensorThresholdSeverity.COMMS_LOSS, "COMMS LOSS", ForceTimeout: true);
        }

        var sev = spec.Evaluate(value);
        return new SensorEvaluationResult(sev, SensorDescriptor<TurbineUnitState, TurbineSensorContext>.FormatDefaultStatusLabel(sev));
    }

    public static readonly SensorDescriptor<TurbineUnitState, TurbineSensorContext>[] All =
    [
        // --- MECHANICAL SENSORS (Lowest latency: 12-210 ms) ---
        new()
        {
            Key = TurbineSensorSuffix.GearSpd,
            Category = "Mechanical",
            ComponentKey = "drivetrain",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 96.0,
            ExpectedLifespanDays = 165,
            IsCriticalControlSensor = true,
            Unit = "RPM",
            Thresholds = SensorThresholdSpec.Upper(RotorOverspeedWarningRpm, RotorOverspeedCriticalRpm),
            StrainDescription = "Rotating Shaft Optical Encoder (~5–6 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 14,
            JitterLatencyMs = 4,
            NumericFormat = "F1",
            DisplayUnitSuffix = " RPM",
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.GearSpd}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.IoDrvt,
            ResolveDisplayName = static (_, ctx) => ctx.IsDirectDrive
                ? "Main Shaft Speed Encoder"
                : "Gearbox Speed Encoder",
            ReadValue = static (_, ctx) => ctx.Telemetry.RotorRpm,
            EvaluateStatus = static (unit, _, _) => unit.CatastrophicFailure
                ? new SensorEvaluationResult(SensorThresholdSeverity.CRITICAL, "FAULT")
                : new SensorEvaluationResult(SensorThresholdSeverity.ONLINE, "ONLINE"),
            OemAlerts =
            [
                new("ROTOR-501", AlarmSeverity.CRITICAL, "Rotor Overspeed", $">= {RotorOverspeedCriticalRpm:F1} RPM", "Rotor overspeed detected; automated protective shutdown in progress")
            ]
        },

        new()
        {
            Key = TurbineSensorSuffix.PitchRes,
            Category = "Mechanical",
            ComponentKey = "rotor",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 93.0,
            ExpectedLifespanDays = 78,
            IsCriticalControlSensor = true,
            HighMechanicalStrain = true,
            Unit = "deg",
            Thresholds = SensorThresholdSpec.Upper(45.0, 80.0),
            StrainDescription = "High Cyclic Hub Pitch Strain (~2.5 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 22,
            JitterLatencyMs = 6,
            NumericFormat = "F1",
            DisplayUnitSuffix = "°",
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.PitchRes}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.PlcPtch,
            ResolveDisplayName = static (_, _) => "Blade Pitch Angle Resolver",
            ReadValue = static (_, ctx) => ctx.Telemetry.PitchAngleDeg,
            EvaluateStatus = static (unit, _, _) => unit.BladeDelaminationDetected
                ? new SensorEvaluationResult(SensorThresholdSeverity.CRITICAL, "CRITICAL")
                : (unit.InspectedLeadingEdgeErosionPct >= 35.0
                    ? new SensorEvaluationResult(SensorThresholdSeverity.WARNING, "WARNING")
                    : new SensorEvaluationResult(SensorThresholdSeverity.ONLINE, "ONLINE"))
        },

        new()
        {
            Key = TurbineSensorSuffix.RotorAcoust,
            Category = "Mechanical",
            ComponentKey = "rotor",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 97.0,
            ExpectedLifespanDays = 195,
            Unit = "dBA",
            Thresholds = SensorThresholdSpec.Upper(AcousticNoiseWarningDba, AcousticNoiseCriticalDba),
            StrainDescription = "Nacelle-Mounted Acoustic Emission Microphone (~6–7 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 124,
            JitterLatencyMs = 18,
            NumericFormat = "F1",
            DisplayUnitSuffix = " dBA",
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.RotorAcoust}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.PlcPtch,
            ResolveDisplayName = static (_, _) => "Rotor Acoustic Noise Monitor",
            ReadValue = static (_, ctx) => ctx.Telemetry.AcousticNoiseDba,
            OemAlerts =
            [
                new("NOISE-201", AlarmSeverity.WARNING, "Night Acoustic", "> 100.0 dBA", "Nighttime rotor acoustic reading exceeded residential permit limit")
            ]
        },

        new()
        {
            Key = TurbineSensorSuffix.CmsVib,
            Category = "Mechanical",
            ComponentKey = "drivetrain",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 94.0,
            ExpectedLifespanDays = 68,
            HighMechanicalStrain = true,
            Unit = "mm/s",
            Thresholds = SensorThresholdSpec.Upper(DrivetrainVibWarningMmS, DrivetrainVibCriticalMmS),
            StrainDescription = "High-Vibration Drivetrain Accelerometer (~2 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 66,
            JitterLatencyMs = 14,
            NumericFormat = "F2",
            DisplayUnitSuffix = " mm/s",
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.CmsVib}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.IoDrvt,
            ResolveDisplayName = static (_, _) => "Drivetrain CMS Vibration Sensor",
            ReadValue = static (_, ctx) => ctx.Telemetry.GearboxVibrationMmS,
            EvaluateStatus = static (unit, _, vib) =>
            {
                var sev = vib >= DrivetrainVibCriticalMmS || unit.CatastrophicFailure
                    ? SensorThresholdSeverity.CRITICAL
                    : (vib >= DrivetrainVibWarningMmS ? SensorThresholdSeverity.WARNING : SensorThresholdSeverity.ONLINE);
                return new SensorEvaluationResult(sev, SensorDescriptor<TurbineUnitState, TurbineSensorContext>.FormatDefaultStatusLabel(sev));
            },
            OemAlerts =
            [
                new("VIB-201", AlarmSeverity.WARNING, "Vibration Warn", $">= {DrivetrainVibWarningMmS:F1} mm/s", "Drivetrain CMS vibration amplitude elevated"),
                new("GEAR-501", AlarmSeverity.EMERGENCY, "Vibration Crit", ">= 8.0 mm/s", "Drivetrain CMS vibration critical limit exceeded")
            ]
        },

        new()
        {
            Key = TurbineSensorSuffix.BrkWear,
            Category = "Mechanical",
            ComponentKey = "braking",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 97.0,
            ExpectedLifespanDays = 155,
            Unit = "%",
            Thresholds = SensorThresholdSpec.Upper(BrakePadWearWarningPct, BrakePadWearCriticalPct),
            StrainDescription = "Brake Caliper Pad Wear Linear Sensor (~5 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 84,
            JitterLatencyMs = 16,
            NumericFormat = "F0",
            DisplayUnitSuffix = "%",
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.BrkWear}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.IoBrak,
            ResolveDisplayName = static (_, _) => "Rotor Holding Brake Pad Wear Sensor",
            ReadValue = static (_, ctx) => ctx.Telemetry.BrakePadWearPct,
            OemAlerts =
            [
                new("BRAKE-202", AlarmSeverity.WARNING, "Brake Pad Wear", $">= {BrakePadWearWarningPct:F1}%", "Rotor holding brake pad wear threshold exceeded.")
            ]
        },

        new()
        {
            Key = TurbineSensorSuffix.BrkTemp,
            Category = "Mechanical",
            ComponentKey = "braking",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 97.0,
            ExpectedLifespanDays = 165,
            Unit = "°C",
            Thresholds = SensorThresholdSpec.Upper(BrakeDiscTempWarningC, BrakeDiscTempCriticalC),
            StrainDescription = "High-Speed Rotor Brake Disc Infrared Pyrometer (~5–6 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 92,
            JitterLatencyMs = 16,
            NumericFormat = "F1",
            DisplayUnitSuffix = " °C",
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.BrkTemp}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.IoBrak,
            ResolveDisplayName = static (_, _) => "Rotor Holding Brake Disc Temperature RTD",
            ReadValue = static (_, ctx) => ctx.Telemetry.BrakeDiscTempC
        },

        new()
        {
            Key = TurbineSensorSuffix.OilLvl,
            Category = "Mechanical",
            ComponentKey = "drivetrain",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 98.0,
            ExpectedLifespanDays = 210,
            Unit = "%",
            Thresholds = SensorThresholdSpec.Lower(OilLevelWarningPct, OilLevelCriticalPct),
            StrainDescription = "Submerged Sump Oil Float Level Transmitter (~7 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 188,
            JitterLatencyMs = 28,
            NumericFormat = "F1",
            DisplayUnitSuffix = "%",
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.OilLvl}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.IoDrvt,
            ResolveDisplayName = static (_, ctx) => ctx.IsDirectDrive
                ? "Main Bearing Lube Level Sensor"
                : "Gearbox Sump Oil Level Sensor",
            ReadValue = static (_, ctx) => ctx.Telemetry.GearboxOilLevelPct,
            EvaluateStatus = static (unit, _, lvl) =>
            {
                var sev = unit.CatastrophicFailure || unit.NacelleFireActive || lvl <= OilLevelCriticalPct
                    ? SensorThresholdSeverity.CRITICAL
                    : (lvl <= OilLevelWarningPct ? SensorThresholdSeverity.WARNING : SensorThresholdSeverity.ONLINE);
                string lbl = sev == SensorThresholdSeverity.ONLINE
                    ? "ONLINE"
                    : (sev == SensorThresholdSeverity.WARNING ? "LOW OIL" : "CRITICAL");
                return new SensorEvaluationResult(sev, lbl);
            },
            OemAlerts =
            [
                new("GEAR-201", AlarmSeverity.WARNING, "Low Lube Level", $"<= {OilLevelWarningPct:F1}%", "Low gearbox oil / main bearing lubrication level warning"),
                new("GEAR-401", AlarmSeverity.CRITICAL, "Crit Lube Level", $"<= {OilLevelCriticalPct:F1}%", "Critical lubrication level. Seizure and thermal rise risk.")
            ]
        },

        new()
        {
            Key = TurbineSensorSuffix.OilTemp,
            Category = "Mechanical",
            ComponentKey = "drivetrain",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 98.0,
            ExpectedLifespanDays = 230,
            Unit = "°C",
            Thresholds = SensorThresholdSpec.Upper(OilTempWarningC, OilTempCriticalC),
            StrainDescription = "Submerged Sump Oil Immersion RTD (~7–8 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 192,
            JitterLatencyMs = 26,
            NumericFormat = "F1",
            DisplayUnitSuffix = " °C",
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.OilTemp}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.IoDrvt,
            ResolveDisplayName = static (_, ctx) => ctx.IsDirectDrive
                ? "Main Bearing Lube Temperature RTD"
                : "Gearbox Sump Oil Temperature RTD",
            ReadValue = static (_, ctx) => ctx.Telemetry.GearboxOilTempC,
            OemAlerts =
            [
                new("GBX-204", AlarmSeverity.WARNING, "Oil Temp High", ">= 85.0 °C", "Gearbox sump oil temperature elevated")
            ]
        },

        new()
        {
            Key = TurbineSensorSuffix.YawAzim,
            Category = "Mechanical",
            ComponentKey = "yaw",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 96.0,
            ExpectedLifespanDays = 165,
            IsCriticalControlSensor = true,
            Unit = "deg",
            Thresholds = SensorThresholdSpec.None,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(360.0, 360.0),
            StrainDescription = "Yaw Ring Absolute Azimuth Encoder (~5–6 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 74,
            JitterLatencyMs = 12,
            NumericFormat = "F0",
            DisplayUnitSuffix = "°",
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.YawAzim}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.PlcYawn,
            ResolveDisplayName = static (_, _) => "Yaw Nacelle Azimuth Encoder",
            ReadValue = static (_, ctx) => ctx.Telemetry.YawAngleDeg
        },

        new()
        {
            Key = TurbineSensorSuffix.YawTwist,
            Category = "Mechanical",
            ComponentKey = "yaw",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 95.0,
            ExpectedLifespanDays = 135,
            IsCriticalControlSensor = true,
            HighMechanicalStrain = true,
            Unit = "turns",
            Thresholds = SensorThresholdSpec.Upper(YawTwistWarningTurns, YawTwistCriticalTurns),
            StrainDescription = "Nacelle Drop-Loop Cable Twist Limit Switch (~4.5 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 76,
            JitterLatencyMs = 14,
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.YawTwist}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.PlcYawn,
            ResolveDisplayName = static (_, _) => "Yaw Cable Twist Counter",
            ReadValue = static (_, ctx) => Math.Abs(ctx.Telemetry.CableTwistTurns),
            FormatValue = static (_, ctx, _) => $"{ctx.Telemetry.CableTwistTurns:F2} turns",
            EvaluateStatus = static (unit, _, absTwist) =>
            {
                var sev = absTwist >= YawTwistCriticalTurns
                    ? SensorThresholdSeverity.CRITICAL
                    : (absTwist >= YawTwistWarningTurns || unit.OperationalState == TurbineOperationalState.YAW_CABLE_UNTWIST
                        ? SensorThresholdSeverity.WARNING
                        : SensorThresholdSeverity.ONLINE);
                string lbl = unit.OperationalState == TurbineOperationalState.YAW_CABLE_UNTWIST
                    ? "UNTWIST"
                    : (absTwist >= YawTwistWarningTurns
                        ? "TWIST WARN"
                        : SensorDescriptor<TurbineUnitState, TurbineSensorContext>.FormatDefaultStatusLabel(sev));
                return new SensorEvaluationResult(sev, lbl);
            },
            OemAlerts =
            [
                new("YAW-202", AlarmSeverity.WARNING, "Cable Twist Warn", $">= {YawTwistWarningTurns:F1} turns", "Yaw cable twist warning. Approaching ±3.0 turn untwist limit."),
                new("YAW-401", AlarmSeverity.CRITICAL, "Cable Twist Limit", $">= {YawTwistCriticalTurns:F1} turns", "Maximum yaw cable twist limit reached. Protective untwist hold active.")
            ]
        },

        new()
        {
            Key = TurbineSensorSuffix.TwrVib,
            Category = "Mechanical",
            ComponentKey = "yaw",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 96.5,
            ExpectedLifespanDays = 190,
            Unit = "mm/s",
            Thresholds = SensorThresholdSpec.Upper(TowerVibWarningMmS, TowerVibCriticalMmS),
            StrainDescription = "Tower-Top Structural Sway Accelerometer (~6 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 82,
            JitterLatencyMs = 14,
            NumericFormat = "F2",
            DisplayUnitSuffix = " mm/s",
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.TwrVib}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.PlcYawn,
            ResolveDisplayName = static (_, _) => "Tower Fore-Aft Vibration Sensor",
            ReadValue = static (_, ctx) => ctx.Telemetry.TowerVibrationMmS
        },

        // --- ELECTRICAL SENSORS (16-180 ms) ---
        new()
        {
            Key = TurbineSensorSuffix.GndIed,
            Category = "Electrical",
            ComponentKey = "converter",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 320,
            IsCriticalControlSensor = true,
            Unit = "mA",
            Thresholds = SensorThresholdSpec.Upper(40.0, 100.0),
            StrainDescription = "Solid-State Protection IED (~10–12 mo service life)",
            RecommendedServiceIntervalDays = 365,
            BaseLatencyMs = 18,
            JitterLatencyMs = 5,
            NumericFormat = "F1",
            DisplayUnitSuffix = " mA",
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.GndIed}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.PlcConv,
            ResolveDisplayName = static (_, _) => "Converter Ground-Fault Relay",
            ReadValue = static (unit, _) => unit.GroundFaultAlarm ? 145.0 : 4.2,
            EvaluateStatus = static (unit, ctx, _) => ctx.ConverterCommsLost
                ? new SensorEvaluationResult(SensorThresholdSeverity.COMMS_LOSS, "COMMS LOSS", ForceTimeout: true)
                : (unit.GroundFaultAlarm
                    ? new SensorEvaluationResult(SensorThresholdSeverity.CRITICAL, "TRIPPED")
                    : new SensorEvaluationResult(SensorThresholdSeverity.ONLINE, "ONLINE")),
            OemAlerts =
            [
                new("ELEC-402", AlarmSeverity.CRITICAL, "Ground Fault", ">= 100.0 mA", "Electrical ground fault detected; breaker automatically opened")
            ]
        },

        new()
        {
            Key = TurbineSensorSuffix.BrkAux,
            Category = "Electrical",
            ComponentKey = "converter",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 340,
            Unit = "STATE",
            Thresholds = SensorThresholdSpec.Discrete,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(1.0, 2.0),
            StrainDescription = "Dry-Contact MV Circuit Breaker Position Switch (~12 mo service life)",
            RecommendedServiceIntervalDays = 365,
            BaseLatencyMs = 26,
            JitterLatencyMs = 6,
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.BrkAux}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.PlcConv,
            ResolveDisplayName = static (_, _) => "MV Breaker Auxiliary Contact",
            ReadValue = static (unit, _) => unit.BreakerClosed ? 0.0 : 1.0,
            EvaluateStatus = static (unit, _, _) => unit.BreakerClosed
                ? new SensorEvaluationResult(SensorThresholdSeverity.ONLINE, "CLOSED", ValueDisplayOverride: "CLOSED")
                : new SensorEvaluationResult(SensorThresholdSeverity.WARNING, "OPEN", ValueDisplayOverride: "OPEN")
        },

        new()
        {
            Key = TurbineSensorSuffix.LotoSw,
            Category = "Safety",
            ComponentKey = "converter",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 99.5,
            ExpectedLifespanDays = 365,
            Unit = "STATE",
            Thresholds = SensorThresholdSpec.Discrete,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(1.0, 2.0),
            StrainDescription = "Keyed LOTO Lock-Out Safety Interlock Contact (~12 mo service life)",
            RecommendedServiceIntervalDays = 365,
            BaseLatencyMs = 28,
            JitterLatencyMs = 6,
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.LotoSw}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.PlcConv,
            ResolveDisplayName = static (_, _) => "Turbine LOTO Isolation Interlock",
            ReadValue = static (unit, _) => unit.LotoLocked ? 1.0 : 0.0,
            EvaluateStatus = static (unit, _, _) => unit.LotoLocked
                ? new SensorEvaluationResult(SensorThresholdSeverity.WARNING, "LOTO", ValueDisplayOverride: "LOTO LOCKED")
                : new SensorEvaluationResult(SensorThresholdSeverity.ONLINE, "UNLOCKED", ValueDisplayOverride: "UNLOCKED")
        },

        new()
        {
            Key = TurbineSensorSuffix.StatRtd,
            Category = "Electrical",
            ComponentKey = "generator",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 98.0,
            ExpectedLifespanDays = 280,
            Unit = "°C",
            Thresholds = SensorThresholdSpec.Upper(StatorTempWarningC, StatorTempCriticalC),
            StrainDescription = "Embedded Stator Slot Platinum RTD (~9 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 142,
            JitterLatencyMs = 22,
            NumericFormat = "F1",
            DisplayUnitSuffix = " °C",
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.StatRtd}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.IoGenr,
            ResolveDisplayName = static (_, _) => "Generator Stator Winding Temperature RTD",
            ReadValue = static (_, ctx) => ctx.Telemetry.StatorWindingTempC,
            OemAlerts =
            [
                new("THERM-201", AlarmSeverity.WARNING, "Stator Temp High", ">= 95.0 °C", "Generator stator winding temperature elevated"),
                new("THERM-202", AlarmSeverity.WARNING, "Stator Thermal Derate", $">= {StatorTempDerateC:F1} °C", "Generator stator winding temperature exceeded thermal derate threshold. Protective output derate active."),
                new("THERM-401", AlarmSeverity.CRITICAL, "Stator Temp Crit", ">= 112.0 °C", "Generator stator winding temperature critical limit exceeded")
            ]
        },

        new()
        {
            Key = TurbineSensorSuffix.MbrgRtd,
            Category = "Mechanical",
            ComponentKey = "drivetrain",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 98.0,
            ExpectedLifespanDays = 260,
            Unit = "°C",
            Thresholds = SensorThresholdSpec.Upper(72.0, 88.0),
            StrainDescription = "Main Rotor Bearing Outer-Race RTD (~8–9 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 146,
            JitterLatencyMs = 22,
            NumericFormat = "F1",
            DisplayUnitSuffix = " °C",
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.MbrgRtd}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.IoDrvt,
            ResolveDisplayName = static (_, _) => "Main Shaft Bearing Temperature RTD",
            ReadValue = static (_, ctx) => ctx.Telemetry.MainBearingTempC
        },

        new()
        {
            Key = TurbineSensorSuffix.GenCool,
            Category = "Electrical",
            ComponentKey = "generator",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 97.5,
            ExpectedLifespanDays = 230,
            Unit = "%",
            Thresholds = SensorThresholdSpec.Lower(65.0, 40.0),
            StrainDescription = "Generator Air/Glycol Cooling Manifold Flow Sensor (~7–8 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 112,
            JitterLatencyMs = 18,
            NumericFormat = "F0",
            DisplayUnitSuffix = "%",
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.GenCool}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.IoGenr,
            ResolveDisplayName = static (_, _) => "Generator Cooling Loop Flow Sensor",
            ReadValue = static (_, ctx) => ctx.Telemetry.CoolingFlowPct
        },

        new()
        {
            Key = TurbineSensorSuffix.GenRpm,
            Category = "Mechanical",
            ComponentKey = "generator",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 98.0,
            ExpectedLifespanDays = 240,
            Unit = "RPM",
            Thresholds = SensorThresholdSpec.Upper(1850.0, 2100.0),
            StrainDescription = "High-Speed Generator Shaft Optical Tachometer (~8 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 116,
            JitterLatencyMs = 16,
            NumericFormat = "F0",
            DisplayUnitSuffix = " RPM",
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.GenRpm}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.IoGenr,
            ResolveDisplayName = static (_, _) => "Generator Shaft Speed Tachometer",
            ReadValue = static (_, ctx) => ctx.Telemetry.GeneratorRpm
        },

        new()
        {
            Key = TurbineSensorSuffix.ConvTmp,
            Category = "Electrical",
            ComponentKey = "converter",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 98.0,
            ExpectedLifespanDays = 260,
            Unit = "°C",
            Thresholds = SensorThresholdSpec.Upper(ConverterTempWarningC, ConverterTempCriticalC),
            StrainDescription = "Converter IGBT Power-Stack Thermal Probe (~8–9 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 168,
            JitterLatencyMs = 26,
            NumericFormat = "F1",
            DisplayUnitSuffix = " °C",
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.ConvTmp}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.PlcConv,
            ResolveDisplayName = static (_, _) => "Converter IGBT Junction Temperature RTD",
            ReadValue = static (_, ctx) => ctx.Telemetry.ConverterTempC,
            EvaluateStatus = static (_, ctx, v) => EvaluateConverterThreshold(ctx, v, SensorThresholdSpec.Upper(ConverterTempWarningC, ConverterTempCriticalC)),
            OemAlerts =
            [
                new("CONV-201", AlarmSeverity.WARNING, "IGBT Temp High", ">= 82.0 °C", "Converter IGBT junction temperature elevated"),
                new("CONV-203", AlarmSeverity.WARNING, "IGBT Thermal Derate", $">= {ConverterTempDerateC:F1} °C", "Converter IGBT junction temperature exceeded thermal derate threshold. Protective output derate active."),
                new("CONV-401", AlarmSeverity.CRITICAL, "IGBT Temp Crit", $">= {ConverterTempTripC:F1} °C", "Converter IGBT junction temperature critical limit exceeded")
            ]
        },

        // --- SAFETY & SECURITY SENSORS (STRICTLY SINGLE-VALUE / SINGLE-CONTACT) ---
        new()
        {
            Key = TurbineSensorSuffix.SmokeOpt,
            Category = "Safety",
            ComponentKey = "yaw",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 300,
            Unit = "STATE",
            Thresholds = SensorThresholdSpec.Discrete,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(1.0, 2.0),
            StrainDescription = "Photoelectric Nacelle Smoke Chamber (~10 mo service life)",
            RecommendedServiceIntervalDays = 365,
            BaseLatencyMs = 118,
            JitterLatencyMs = 20,
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.SmokeOpt}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.PlcYawn,
            ResolveDisplayName = static (_, _) => "Nacelle Optical Smoke Detector",
            ReadValue = static (unit, ctx) => unit.NacelleFireActive || ctx.Telemetry.SmokeDetected ? 2.0 : 0.0,
            EvaluateStatus = static (unit, ctx, _) => unit.NacelleFireActive || ctx.Telemetry.SmokeDetected
                ? new SensorEvaluationResult(SensorThresholdSeverity.CRITICAL, "SMOKE ALERT", ValueDisplayOverride: "SMOKE DETECTED")
                : new SensorEvaluationResult(SensorThresholdSeverity.ONLINE, "ARMED", ValueDisplayOverride: "CLEAR"),
            OemAlerts =
            [
                new("FIRE-901", AlarmSeverity.EMERGENCY, "Smoke / Fire", "= 2", "Nacelle optical smoke or flame detected"),
                new("FIRE-902", AlarmSeverity.EMERGENCY, "E-Stop Fire", "= 2", "Nacelle fire detected following emergency stop")
            ]
        },

        new()
        {
            Key = TurbineSensorSuffix.FireTmp,
            Category = "Safety",
            ComponentKey = "yaw",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 310,
            Unit = "°C",
            Thresholds = SensorThresholdSpec.Upper(55.0, 80.0),
            StrainDescription = "Rate-of-Rise Fire Suppression Thermal Probe (~10 mo service life)",
            RecommendedServiceIntervalDays = 365,
            BaseLatencyMs = 122,
            JitterLatencyMs = 20,
            NumericFormat = "F1",
            DisplayUnitSuffix = " °C",
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.FireTmp}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.PlcYawn,
            ResolveDisplayName = static (_, _) => "Nacelle Fire Thermal Detector",
            ReadValue = static (_, ctx) => ctx.Telemetry.NacelleAmbientTempC,
            EvaluateStatus = static (unit, _, tempC) =>
            {
                var sev = unit.NacelleFireActive || tempC >= 80.0
                    ? SensorThresholdSeverity.CRITICAL
                    : (tempC >= 55.0 ? SensorThresholdSeverity.WARNING : SensorThresholdSeverity.ONLINE);
                return new SensorEvaluationResult(sev, sev == SensorThresholdSeverity.CRITICAL ? "FIRE TEMP" : "ARMED");
            }
        },

        new()
        {
            Key = TurbineSensorSuffix.MoistPrb,
            Category = "Safety",
            ComponentKey = "seal",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 96.0,
            ExpectedLifespanDays = 185,
            Unit = "% RH",
            Thresholds = SensorThresholdSpec.Upper(NacelleHumidityWarnPct, NacelleHumidityCritPct),
            StrainDescription = "Capacitive Relative Humidity Hygrometer (~6 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 245,
            JitterLatencyMs = 36,
            NumericFormat = "F0",
            DisplayUnitSuffix = "% RH",
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.MoistPrb}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.IoNenv,
            ResolveDisplayName = static (_, _) => "Nacelle Relative Humidity Hygrometer",
            ReadValue = static (_, ctx) => ctx.Telemetry.NacelleHumidityPct,
            EvaluateStatus = static (unit, _, _) => unit.NacelleMoistureAlert
                ? new SensorEvaluationResult(SensorThresholdSeverity.WARNING, "WET ALERT")
                : new SensorEvaluationResult(SensorThresholdSeverity.ONLINE, "ONLINE"),
            OemAlerts =
            [
                new("MOIST-201", AlarmSeverity.WARNING, "Nacelle Moisture", $">= {NacelleHumidityWarnPct:F0}% RH", "Nacelle moisture ingress detected. Enclosure condensation risk.")
            ]
        },

        new()
        {
            Key = TurbineSensorSuffix.NacEnv,
            Category = "Safety",
            ComponentKey = "seal",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 98.0,
            ExpectedLifespanDays = 270,
            Unit = "°C",
            Thresholds = SensorThresholdSpec.Upper(NacelleAmbientTempWarningC, NacelleAmbientTempCriticalC),
            StrainDescription = "Nacelle Bay Ambient Thermal Transmitter (~9 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 225,
            JitterLatencyMs = 32,
            NumericFormat = "F1",
            DisplayUnitSuffix = " °C",
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.NacEnv}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.IoNenv,
            ResolveDisplayName = static (_, _) => "Nacelle Bay Ambient Temperature Probe",
            ReadValue = static (_, ctx) => ctx.Telemetry.NacelleAmbientTempC,
            OemAlerts =
            [
                new("YAW-201", AlarmSeverity.WARNING, "Nacelle Temp High", $">= {NacelleAmbientTempWarningC:F1} °C", "Elevated nacelle ambient thermal load & yaw-bay heat rise"),
                new("THERM-203", AlarmSeverity.WARNING, "Ambient Thermal Derate", $"> {DefaultAmbientDerateStartC:F1} °C (OEM default)", "Ambient temperature exceeded OEM thermal derate threshold. Protective output derate active.")
            ]
        },

        new()
        {
            Key = TurbineSensorSuffix.BaseDoor,
            Category = "Security",
            ComponentKey = "seal",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 310,
            Unit = "STATE",
            Thresholds = SensorThresholdSpec.Discrete,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(1.0, 2.0),
            StrainDescription = "Tower Base Entry Door Balanced Magnetic Switch (~10 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 185,
            JitterLatencyMs = 24,
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.BaseDoor}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.IoNenv,
            ResolveDisplayName = static (_, _) => "Tower Base Door Contact",
            ReadValue = static (_, ctx) => SecuritySensorStatusMapper.Map(ResolveBaseDoorStatus(ctx.SecurityPacs)).Numeric,
            EvaluateStatus = static (_, ctx, _) => EvaluateSecurityStatus(ResolveBaseDoorStatus(ctx.SecurityPacs)),
            OemAlerts =
            [
                new("SEC-208", AlarmSeverity.WARNING, "Door Held Open", "= 1", "Turbine tower base door left unlatched or held open"),
                new("SEC-408", AlarmSeverity.CRITICAL, "Door Forced", "= 2", "Turbine tower base door forced open without authorization")
            ]
        },

        new()
        {
            Key = TurbineSensorSuffix.HatchTmpr,
            Category = "Security",
            ComponentKey = "seal",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 310,
            Unit = "STATE",
            Thresholds = SensorThresholdSpec.Discrete,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(1.0, 2.0),
            StrainDescription = "Nacelle Roof Skylight Maintenance Hatch Tamper Contact (~10 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 188,
            JitterLatencyMs = 24,
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.HatchTmpr}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.IoNenv,
            ResolveDisplayName = static (_, _) => "Nacelle Roof Hatch Tamper Switch",
            ReadValue = static (_, ctx) => SecuritySensorStatusMapper.Map(ctx.SecurityPacs.NacelleHatchTamper ? SecuritySensorStatus.TAMPER : SecuritySensorStatus.ARMED).Numeric,
            EvaluateStatus = static (_, ctx, _) => EvaluateSecurityStatus(ctx.SecurityPacs.NacelleHatchTamper ? SecuritySensorStatus.TAMPER : SecuritySensorStatus.ARMED),
            OemAlerts =
            [
                new("SEC-409", AlarmSeverity.CRITICAL, "Hatch Tamper", "= 2", "Turbine nacelle roof maintenance hatch tamper switch tripped")
            ]
        },

        new()
        {
            Key = TurbineSensorSuffix.LadderPir,
            Category = "Security",
            ComponentKey = "seal",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 300,
            Unit = "STATE",
            Thresholds = SensorThresholdSpec.Discrete,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(1.0, 2.0),
            StrainDescription = "Tower Interior Ladder-Well Infrared Motion Detector (~10 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 192,
            JitterLatencyMs = 24,
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.LadderPir}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.IoNenv,
            ResolveDisplayName = static (_, _) => "Tower Ladder Motion Sensor",
            ReadValue = static (_, ctx) => SecuritySensorStatusMapper.Map(ctx.SecurityPacs.TowerLadderMotion ? SecuritySensorStatus.MOTION_ALERT : SecuritySensorStatus.ARMED).Numeric,
            EvaluateStatus = static (_, ctx, _) => EvaluateSecurityStatus(ctx.SecurityPacs.TowerLadderMotion ? SecuritySensorStatus.MOTION_ALERT : SecuritySensorStatus.ARMED),
            OemAlerts =
            [
                new("SEC-209", AlarmSeverity.WARNING, "Ladder Motion", "= 1", "Turbine tower interior ladder PIR motion sensor triggered")
            ]
        },

        new()
        {
            Key = TurbineSensorSuffix.NacPir,
            Category = "Security",
            ComponentKey = "seal",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 300,
            Unit = "STATE",
            Thresholds = SensorThresholdSpec.Discrete,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(1.0, 2.0),
            StrainDescription = "Nacelle Deck Interior Infrared Motion Detector (~10 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 196,
            JitterLatencyMs = 24,
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.NacPir}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.IoNenv,
            ResolveDisplayName = static (_, _) => "Nacelle Interior Motion Sensor",
            ReadValue = static (_, ctx) => SecuritySensorStatusMapper.Map(ctx.SecurityPacs.NacelleMotion ? SecuritySensorStatus.MOTION_ALERT : SecuritySensorStatus.ARMED).Numeric,
            EvaluateStatus = static (_, ctx, _) => EvaluateSecurityStatus(ctx.SecurityPacs.NacelleMotion ? SecuritySensorStatus.MOTION_ALERT : SecuritySensorStatus.ARMED),
            OemAlerts =
            [
                new("SEC-219", AlarmSeverity.WARNING, "Nacelle Motion", "= 1", "Turbine nacelle interior PIR motion sensor triggered")
            ]
        },

        new()
        {
            Key = TurbineSensorSuffix.LpsMon,
            Category = "Safety",
            ComponentKey = "cms",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 98.0,
            ExpectedLifespanDays = 260,
            Unit = "STATE",
            Thresholds = SensorThresholdSpec.Discrete,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(1.0, 2.0),
            StrainDescription = "Lightning Down-Conductor Grounding Continuity Sensor (~8–9 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 210,
            JitterLatencyMs = 30,
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.LpsMon}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.RtuCms,
            ResolveDisplayName = static (_, _) => "Lightning Protection Continuity Sensor",
            ReadValue = static (_, ctx) => ctx.Telemetry.LpsIntact ? 0.0 : 2.0,
            EvaluateStatus = static (_, ctx, _) => ctx.Telemetry.LpsIntact
                ? new SensorEvaluationResult(SensorThresholdSeverity.ONLINE, "INTACT", ValueDisplayOverride: "INTACT")
                : new SensorEvaluationResult(SensorThresholdSeverity.WARNING, "LPS FAULT", ValueDisplayOverride: "FAULT")
        },

        new()
        {
            Key = TurbineSensorSuffix.HeatRly,
            Category = "Safety",
            ComponentKey = "rotor",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 280,
            Unit = "STATE",
            Thresholds = SensorThresholdSpec.Discrete,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(2.0, 3.0),
            StrainDescription = "Blade Anti-Ice Thermal Element Contactor Auxiliary Contact (~9 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 214,
            JitterLatencyMs = 28,
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.HeatRly}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.PlcPtch,
            ResolveDisplayName = static (_, _) => "Blade Anti-Ice Heater Status Relay",
            ReadValue = static (unit, ctx) => unit.BladeHeaterFaulted ? 3.0 : (ctx.Telemetry.HeatersActive ? 1.0 : 0.0),
            EvaluateStatus = static (unit, ctx, _) => unit.BladeHeaterFaulted
                ? new SensorEvaluationResult(SensorThresholdSeverity.CRITICAL, "FAULT", ValueDisplayOverride: "FAULT")
                : (ctx.Telemetry.HeatersActive
                    ? new SensorEvaluationResult(SensorThresholdSeverity.ONLINE, "ON", ValueDisplayOverride: "ON")
                    : new SensorEvaluationResult(SensorThresholdSeverity.ONLINE, "OFF", ValueDisplayOverride: "OFF")),
            OemAlerts =
            [
                new("HTR-401", AlarmSeverity.CRITICAL, "Contactor Fault", "= 3", "Blade anti-ice heater contactor failed to engage (output 0 kW)")
            ]
        },

        new()
        {
            Key = TurbineSensorSuffix.HtrHrs,
            Category = "Safety",
            ComponentKey = "cms",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 330,
            Unit = "hr",
            Thresholds = SensorThresholdSpec.Upper(RuntimeServiceWarningHours, RuntimeServiceCriticalHours),
            StrainDescription = "Blade Anti-Ice Contactor Cumulative Runtime Hour Meter (~11 mo service life)",
            RecommendedServiceIntervalDays = 90,
            BaseLatencyMs = 222,
            JitterLatencyMs = 28,
            NumericFormat = "F1",
            DisplayUnitSuffix = " hr",
            IsInstalled = static (_, ctx) => ctx.IsOptionalInstalled(TurbineSensorSuffix.HtrHrs, ctx.Capabilities is null || ctx.Capabilities.HasBladeHeaterSystem),
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.HtrHrs}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.RtuCms,
            ResolveDisplayName = static (_, _) => "Blade Heater Runtime Counter",
            ReadValue = static (unit, _) => unit.BladeHeaterRuntimeHours,
            EvaluateStatus = static (unit, _, hrs) =>
            {
                if (unit.BladeHeaterFaulted)
                {
                    return new SensorEvaluationResult(SensorThresholdSeverity.CRITICAL, "FAULT");
                }
                var sev = hrs >= RuntimeServiceCriticalHours
                    ? SensorThresholdSeverity.CRITICAL
                    : (hrs >= RuntimeServiceWarningHours ? SensorThresholdSeverity.WARNING : SensorThresholdSeverity.ONLINE);
                return new SensorEvaluationResult(sev, SensorDescriptor<TurbineUnitState, TurbineSensorContext>.FormatDefaultStatusLabel(sev));
            }
        },

        // --- NACELLE MET SENSOR (~420 ms) ---
        new()
        {
            Key = TurbineSensorSuffix.NacAnem,
            Category = "Weather",
            ComponentKey = "rotor",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 91.0,
            ExpectedLifespanDays = 45,
            IsCriticalControlSensor = true,
            HighMechanicalStrain = true,
            Unit = "m/s",
            Thresholds = SensorThresholdSpec.Upper(WeatherAndSecuritySensorDescriptors.HighWindAdvisoryMps, WeatherAndSecuritySensorDescriptors.SevereWindGaleMps),
            StrainDescription = "High Mechanical Rotor-Wash Wind Strain (~45d short service life)",
            RecommendedServiceIntervalDays = 120,
            BaseLatencyMs = 420,
            JitterLatencyMs = 65,
            NumericFormat = "F1",
            DisplayUnitSuffix = " m/s",
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.NacAnem}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.PlcPtch,
            ResolveDisplayName = static (_, _) => "Nacelle Wind Speed Anemometer",
            ReadValue = static (_, ctx) => ctx.LocalWindMps
        },

        // --- RETROFIT-GATED INFLOW LIDAR & TURBULENCE INTENSITY (BL-162 / BL-163) ---
        new()
        {
            Key = TurbineSensorSuffix.LidarInfl,
            Category = "Weather",
            ComponentKey = "rotor",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 240,
            Unit = "m/s",
            Thresholds = SensorThresholdSpec.Upper(22.0, 26.0),
            StrainDescription = "Hub/Spinner Optical Inflow Preview LiDAR (~8 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 85,
            JitterLatencyMs = 15,
            NumericFormat = "F1",
            DisplayUnitSuffix = " m/s",
            IsInstalled = static (_, ctx) => ctx.IsOptionalInstalled(TurbineSensorSuffix.LidarInfl, ctx.Capabilities is not null && ctx.Capabilities.HasSpinnerLidarPack),
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.LidarInfl}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.PlcPtch,
            ResolveDisplayName = static (_, _) => "Spinner Inflow Wind Speed LiDAR",
            ReadValue = static (_, ctx) => ctx.Telemetry.LidarPreviewWindSpeedMps > 0.01 ? ctx.Telemetry.LidarPreviewWindSpeedMps : ctx.LocalWindMps,
            OemAlerts =
            [
                new("LIDAR-201", AlarmSeverity.WARNING, "Inflow Gust Front", ">= 22.0 m/s", "Spinner inflow LiDAR detected high-wind gust front ahead of rotor")
            ]
        },

        new()
        {
            Key = TurbineSensorSuffix.AnemTi,
            Category = "Weather",
            ComponentKey = "cms",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 270,
            Unit = "%",
            Thresholds = SensorThresholdSpec.Upper(24.0, 32.0),
            StrainDescription = "Heated 3-Axis Ultrasonic Anemometer Turbulence Channel (~9 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 120,
            JitterLatencyMs = 18,
            NumericFormat = "F1",
            DisplayUnitSuffix = " %",
            IsInstalled = static (_, ctx) => ctx.IsOptionalInstalled(TurbineSensorSuffix.AnemTi, ctx.Capabilities is not null && ctx.Capabilities.HasHeatedSonicAnemometer),
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.AnemTi}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.RtuCms,
            ResolveDisplayName = static (_, _) => "Nacelle Turbulence Intensity Sensor",
            ReadValue = static (_, ctx) => ctx.Telemetry.LocalTurbulenceIntensityPct,
            OemAlerts =
            [
                new("TURB-201", AlarmSeverity.WARNING, "High Turbulence", ">= 24.0%", "Local rotor turbulence intensity elevated")
            ]
        },

        // --- CONVERTER DC-LINK, POWER FACTOR, SYNCHROSCOPE, LIQUID COOLING & PAD-MOUNT XFMR ---
        new()
        {
            Key = TurbineSensorSuffix.ConvDc,
            Category = "Electrical",
            ComponentKey = "converter",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 98.0,
            ExpectedLifespanDays = 290,
            IsCriticalControlSensor = true,
            Unit = "V DC",
            Thresholds = SensorThresholdSpec.Upper(1220.0, 1280.0),
            StrainDescription = "High-Voltage DC-Link Bus Voltage Transducer (~9–10 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 28,
            JitterLatencyMs = 6,
            NumericFormat = "F0",
            DisplayUnitSuffix = " V DC",
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.ConvDc}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.PlcConv,
            ResolveDisplayName = static (_, _) => "Converter DC-Link Bus Voltage Sensor",
            ReadValue = static (_, ctx) => ctx.Telemetry.DcLinkVoltageV,
            EvaluateStatus = static (_, ctx, v) => EvaluateConverterThreshold(ctx, v, SensorThresholdSpec.Upper(1220.0, 1280.0))
        },

        new()
        {
            Key = TurbineSensorSuffix.ConvPf,
            Category = "Electrical",
            ComponentKey = "converter",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 300,
            Unit = "PF",
            Thresholds = SensorThresholdSpec.Lower(0.92, 0.85),
            StrainDescription = "3-Phase Grid Inverter Power-Factor Transducer (~10 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 30,
            JitterLatencyMs = 7,
            NumericFormat = "F3",
            DisplayUnitSuffix = " PF",
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.ConvPf}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.PlcConv,
            ResolveDisplayName = static (_, _) => "Grid-Side Inverter Power Factor Meter",
            ReadValue = static (_, ctx) => ctx.Telemetry.PowerFactor,
            EvaluateStatus = static (_, ctx, v) => EvaluateConverterThreshold(ctx, v, SensorThresholdSpec.Lower(0.92, 0.85))
        },

        new()
        {
            Key = TurbineSensorSuffix.ConvSync,
            Category = "Electrical",
            ComponentKey = "converter",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 300,
            IsCriticalControlSensor = true,
            Unit = "Hz",
            Thresholds = SensorThresholdSpec.Upper(0.25, 0.60),
            StrainDescription = "ANSI 25 Grid Synchroscope Slip-Frequency Relay (~10 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 32,
            JitterLatencyMs = 7,
            NumericFormat = "F2",
            DisplayUnitSuffix = " Hz",
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.ConvSync}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.PlcConv,
            ResolveDisplayName = static (_, _) => "Grid-Side ANSI 25 Sync Frequency Meter",
            ReadValue = static (_, ctx) => ctx.Telemetry.GridSyncDeltaHz,
            EvaluateStatus = static (_, ctx, v) => EvaluateConverterThreshold(ctx, v, SensorThresholdSpec.Upper(0.25, 0.60))
        },

        new()
        {
            Key = TurbineSensorSuffix.ConvCool,
            Category = "Electrical",
            ComponentKey = "converter",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 97.5,
            ExpectedLifespanDays = 240,
            Unit = "°C",
            Thresholds = SensorThresholdSpec.Upper(68.0, 82.0),
            StrainDescription = "IGBT Glycol Liquid-Cooling Thermal Loop RTD (~8 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 135,
            JitterLatencyMs = 18,
            NumericFormat = "F1",
            DisplayUnitSuffix = " °C",
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.ConvCool}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.PlcConv,
            ResolveDisplayName = static (_, _) => "Converter Liquid-Cooling Loop Temperature RTD",
            ReadValue = static (_, ctx) => ctx.Telemetry.ConverterCoolantTempC
        },

        new()
        {
            Key = TurbineSensorSuffix.PadXfmr,
            Category = "Electrical",
            ComponentKey = "converter",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 320,
            Unit = "°C",
            Thresholds = SensorThresholdSpec.Upper(82.0, 96.0),
            StrainDescription = "34.5kV Pad-Mount Transformer Top-Oil RTD (~11 mo service life)",
            RecommendedServiceIntervalDays = 365,
            BaseLatencyMs = 176,
            JitterLatencyMs = 24,
            NumericFormat = "F1",
            DisplayUnitSuffix = " °C",
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.PadXfmr}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.PlcConv,
            ResolveDisplayName = static (_, _) => "Pad-Mount GSU Transformer Top-Oil RTD",
            ReadValue = static (_, ctx) => ctx.Telemetry.TransformerTempC
        },

        // --- GENERATOR PHASES, SEPARATE DE/NDE BEARINGS, OIL DEBRIS & FILTER ΔP ---
        new()
        {
            Key = TurbineSensorSuffix.GenPhases,
            Category = "Electrical",
            ComponentKey = "generator",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 98.0,
            ExpectedLifespanDays = 280,
            Unit = "°C",
            Thresholds = SensorThresholdSpec.Upper(8.0, 15.0),
            StrainDescription = "Tri-Phase Stator Winding Balance RTD Bridge (~9 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 128,
            JitterLatencyMs = 16,
            NumericFormat = "F1",
            DisplayUnitSuffix = " °C",
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.GenPhases}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.IoGenr,
            ResolveDisplayName = static (_, _) => "Stator Winding Phase Temperature Spread Monitor",
            ReadValue = static (_, ctx) => ctx.Telemetry.StatorPhaseDeltaC
        },

        new()
        {
            Key = TurbineSensorSuffix.GenBrgDe,
            Category = "Mechanical",
            ComponentKey = "generator",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 97.0,
            ExpectedLifespanDays = 220,
            Unit = "°C",
            Thresholds = SensorThresholdSpec.Upper(82.0, 95.0),
            StrainDescription = "Generator Drive-End Bearing Temperature RTD (~7 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 118,
            JitterLatencyMs = 16,
            NumericFormat = "F1",
            DisplayUnitSuffix = " °C",
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.GenBrgDe}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.IoGenr,
            ResolveDisplayName = static (_, _) => "Generator Drive-End Bearing RTD",
            ReadValue = static (_, ctx) => ctx.Telemetry.GenBearingDeTempC
        },

        new()
        {
            Key = TurbineSensorSuffix.GenBrgNde,
            Category = "Mechanical",
            ComponentKey = "generator",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 97.5,
            ExpectedLifespanDays = 220,
            Unit = "°C",
            Thresholds = SensorThresholdSpec.Upper(80.0, 92.0),
            StrainDescription = "Generator Non-Drive-End Bearing Temperature RTD (~7 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 120,
            JitterLatencyMs = 16,
            NumericFormat = "F1",
            DisplayUnitSuffix = " °C",
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.GenBrgNde}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.IoGenr,
            ResolveDisplayName = static (_, _) => "Generator Non-Drive-End Bearing RTD",
            ReadValue = static (_, ctx) => ctx.Telemetry.GenBearingNdeTempC
        },

        new()
        {
            Key = TurbineSensorSuffix.OilDebris,
            Category = "Mechanical",
            ComponentKey = "drivetrain",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 97.0,
            ExpectedLifespanDays = 195,
            Unit = "ppm",
            Thresholds = SensorThresholdSpec.Upper(OilDebrisWarningPpm, OilDebrisCriticalPpm),
            StrainDescription = "Inductive Ferrous Wear Particle Counter (~6–7 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 194,
            JitterLatencyMs = 26,
            NumericFormat = "F0",
            DisplayUnitSuffix = " ppm",
            IsInstalled = static (_, ctx) => ctx.IsOptionalInstalled(TurbineSensorSuffix.OilDebris, ctx.Capabilities is null || ctx.Capabilities.HasOilDebrisMonitor),
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.OilDebris}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.IoDrvt,
            ResolveDisplayName = static (_, ctx) => ctx.IsDirectDrive
                ? "Main Bearing Grease Wear Debris Sensor"
                : "Gearbox Oil Ferrous Wear Debris Sensor",
            ReadValue = static (_, ctx) => ctx.Telemetry.OilDebrisPpm,
            OemAlerts =
            [
                new("GEAR-205", AlarmSeverity.WARNING, "Oil Wear Debris", $">= {OilDebrisWarningPpm:F1} ppm", "Gearbox oil ferrous wear debris concentration elevated")
            ]
        },

        new()
        {
            Key = TurbineSensorSuffix.OilFiltDp,
            Category = "Mechanical",
            ComponentKey = "drivetrain",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 97.5,
            ExpectedLifespanDays = 210,
            Unit = "bar",
            Thresholds = SensorThresholdSpec.Upper(LubeFilterDeltaPWarningBar, LubeFilterDeltaPCriticalBar),
            StrainDescription = "Inline Oil Filtration Differential-Pressure Transmitter (~7 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 198,
            JitterLatencyMs = 26,
            NumericFormat = "F2",
            DisplayUnitSuffix = " bar",
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.OilFiltDp}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.IoDrvt,
            ResolveDisplayName = static (_, ctx) => ctx.IsDirectDrive
                ? "Main Bearing Lube Filter Delta-P Sensor"
                : "Gearbox Oil Filter Delta-P Sensor",
            ReadValue = static (_, ctx) => ctx.Telemetry.LubeFilterDeltaPBar
        },

        new()
        {
            Key = TurbineSensorSuffix.PitchAsym,
            Category = "Mechanical",
            ComponentKey = "rotor",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 95.0,
            ExpectedLifespanDays = 95,
            IsCriticalControlSensor = true,
            HighMechanicalStrain = true,
            Unit = "deg Δ",
            Thresholds = SensorThresholdSpec.Upper(PitchAsymmetryWarningDeg, PitchAsymmetryCriticalDeg),
            StrainDescription = "Rotating Hub 3-Blade Optical Pitch Comparator (~3 mo high-cycle life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 24,
            JitterLatencyMs = 6,
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.PitchAsym}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.PlcPtch,
            ResolveDisplayName = static (_, _) => "Blade Pitch Asymmetry Encoder",
            ReadValue = static (_, ctx) => ctx.Telemetry.BladePitchDeltaDeg,
            FormatValue = static (_, _, v) => $"Δ{v:F2}° across B1–B3",
            OemAlerts =
            [
                new("PITCH-402", AlarmSeverity.CRITICAL, "Pitch Asymmetry", $">= {PitchAsymmetryCriticalDeg:F1} deg Δ", "Blade pitch asymmetry limit exceeded")
            ]
        },

        new()
        {
            Key = TurbineSensorSuffix.PitchResv,
            Category = "Safety",
            ComponentKey = "rotor",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 97.5,
            ExpectedLifespanDays = 210,
            IsCriticalControlSensor = true,
            Unit = "%",
            Thresholds = SensorThresholdSpec.Lower(PitchReserveWarningPct, PitchReserveCriticalPct),
            StrainDescription = "Hub Pitch Nitrogen Accumulator / Ultracap Emergency Feather Reserve (~7 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 92,
            JitterLatencyMs = 14,
            NumericFormat = "F0",
            DisplayUnitSuffix = "% reserve",
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.PitchResv}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.PlcPtch,
            ResolveDisplayName = static (_, _) => "Emergency Pitch Backup Reserve Sensor",
            ReadValue = static (_, ctx) => ctx.Telemetry.PitchReservePct,
            OemAlerts =
            [
                new("PITCH-201", AlarmSeverity.WARNING, "Pitch Reserve Low", $"<= {PitchReserveWarningPct:F1}%", "Pitch backup accumulator reserve low"),
                new("PITCH-401", AlarmSeverity.CRITICAL, "Pitch Reserve Crit", "<= 50.0%", "Pitch backup accumulator reserve critical limit reached")
            ]
        },

        new()
        {
            Key = TurbineSensorSuffix.BldStrain,
            Category = "Mechanical",
            ComponentKey = "rotor",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 94.5,
            ExpectedLifespanDays = 105,
            HighMechanicalStrain = true,
            Unit = "µε",
            Thresholds = SensorThresholdSpec.Upper(1400.0, 1900.0),
            StrainDescription = "Cyclic Flapwise/Edgewise Blade Root Fiber-Bragg Strain Array (~3.5 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 48,
            JitterLatencyMs = 10,
            NumericFormat = "F0",
            DisplayUnitSuffix = " µε",
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.BldStrain}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.PlcPtch,
            ResolveDisplayName = static (_, _) => "Blade Root Strain Gauge",
            ReadValue = static (_, ctx) => ctx.Telemetry.BladeRootStrainUe
        },

        new()
        {
            Key = TurbineSensorSuffix.LpsCnt,
            Category = "Safety",
            ComponentKey = "cms",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 365,
            Unit = "strikes",
            Thresholds = SensorThresholdSpec.Upper(3.0, 6.0),
            StrainDescription = "Tower-Base Inductive Down-Conductor Lightning Impulse Counter (~12 mo service life)",
            RecommendedServiceIntervalDays = 365,
            BaseLatencyMs = 240,
            JitterLatencyMs = 30,
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.LpsCnt}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.RtuCms,
            ResolveDisplayName = static (_, _) => "Lightning Protection Strike Counter",
            ReadValue = static (_, ctx) => ctx.Telemetry.LightningStrikeCount,
            FormatValue = static (_, ctx, _) => $"{ctx.Telemetry.LightningStrikeCount} strikes logged"
        },

        new()
        {
            Key = TurbineSensorSuffix.AviaLgt,
            Category = "Safety",
            ComponentKey = "cms",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 300,
            Unit = "status",
            Thresholds = SensorThresholdSpec.Discrete,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(1.0, 2.0),
            StrainDescription = "Synchronized Red/White Nacelle Aviation Strobe & Photocell (~10 mo service life; 48h FAA repair grace)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 260,
            JitterLatencyMs = 30,
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.AviaLgt}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.RtuCms,
            ResolveDisplayName = static (_, _) => "Aviation Obstruction Beacon Monitor",
            ReadValue = static (unit, _) => unit.AviationBeaconFaultTick.HasValue ? 1.0 : 0.0,
            EvaluateStatus = static (unit, _, _) => unit.AviationBeaconFaultTick.HasValue
                ? new SensorEvaluationResult(SensorThresholdSeverity.WARNING, "UNLIT", ValueDisplayOverride: "STROBE FAULT (48h FAA Grace)")
                : new SensorEvaluationResult(SensorThresholdSeverity.ONLINE, "SYNCED", ValueDisplayOverride: "Strobe Synced (OK)"),
            OemAlerts =
            [
                new("AVIA-201", AlarmSeverity.WARNING, "Strobe Fault", "= 1", "FAA/ICAO aviation obstruction beacon strobe burned out (48-hour FAA repair grace window)")
            ]
        },

        new()
        {
            Key = TurbineSensorSuffix.AirFilt,
            Category = "Safety",
            ComponentKey = "seal",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 97.5,
            ExpectedLifespanDays = 230,
            Unit = "Pa",
            Thresholds = SensorThresholdSpec.Upper(IntakeFilterWarningPa, IntakeFilterCriticalPa),
            StrainDescription = "Nacelle Louver Intake Differential Pressure & Dust/Smoke Fouling Sensor (~7–8 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 196,
            JitterLatencyMs = 22,
            NumericFormat = "F0",
            DisplayUnitSuffix = " Pa ΔP",
            IsInstalled = static (_, ctx) => ctx.IsOptionalInstalled(TurbineSensorSuffix.AirFilt, ctx.Capabilities is null || ctx.Capabilities.NacelleCoolingType != NacelleCoolingType.PASSIVE_VENT),
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.AirFilt}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.IoNenv,
            ResolveDisplayName = static (_, _) => "Nacelle Intake Air Filter Delta-P Monitor",
            ReadValue = static (_, ctx) => ctx.Telemetry.IntakeFilterDeltaPPa,
            OemAlerts =
            [
                new("COOL-201", AlarmSeverity.WARNING, "Filter Delta-P", $">= {IntakeFilterWarningPa:F0} Pa ΔP", "Nacelle intake air filter differential pressure elevated")
            ]
        },

        new()
        {
            Key = TurbineSensorSuffix.DampPos,
            Category = "Safety",
            ComponentKey = "seal",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 280,
            Unit = "STATE",
            Thresholds = SensorThresholdSpec.Discrete,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(1.0, 2.0),
            StrainDescription = "Intake Louver Actuator End-Switch Position Sensor (~9 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 198,
            JitterLatencyMs = 22,
            IsInstalled = static (_, ctx) => ctx.IsOptionalInstalled(TurbineSensorSuffix.DampPos, ctx.Capabilities is null || ctx.Capabilities.NacelleCoolingType != NacelleCoolingType.PASSIVE_VENT),
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.DampPos}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.IoNenv,
            ResolveDisplayName = static (_, _) => "Nacelle Intake Damper Position Sensor",
            ReadValue = static (unit, _) => unit.HvacDamperJammed ? 2.0 : (unit.HvacRecirculationMode == HvacRecirculationMode.SMOKE_RECIRC ? 1.0 : 0.0),
            EvaluateStatus = static (unit, _, _) => unit.HvacDamperJammed
                ? new SensorEvaluationResult(SensorThresholdSeverity.CRITICAL, "JAMMED", ValueDisplayOverride: "JAMMED")
                : new SensorEvaluationResult(SensorThresholdSeverity.ONLINE, "ONLINE", ValueDisplayOverride: unit.HvacRecirculationMode.ToString()),
            OemAlerts =
            [
                new("HVAC-402", AlarmSeverity.CRITICAL, "Damper Fault", "= 2", "Nacelle intake louver damper actuator failed to reach commanded position")
            ]
        },

        new()
        {
            Key = TurbineSensorSuffix.HvacHrs,
            Category = "Safety",
            ComponentKey = "seal",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 330,
            Unit = "hr",
            Thresholds = SensorThresholdSpec.Upper(RuntimeServiceWarningHours, RuntimeServiceCriticalHours),
            StrainDescription = "Active Nacelle Chiller Compressor Runtime Hour Meter (~11 mo service life)",
            RecommendedServiceIntervalDays = 90,
            BaseLatencyMs = 204,
            JitterLatencyMs = 24,
            NumericFormat = "F1",
            DisplayUnitSuffix = " hr",
            IsInstalled = static (_, ctx) => ctx.IsOptionalInstalled(TurbineSensorSuffix.HvacHrs, ctx.Capabilities is not null && ctx.Capabilities.NacelleCoolingType == NacelleCoolingType.ACTIVE_HVAC_CHILLER),
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.HvacHrs}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.IoNenv,
            ResolveDisplayName = static (_, _) => "Nacelle HVAC Chiller Runtime Counter",
            ReadValue = static (unit, _) => unit.HvacRuntimeHours
        },

        new()
        {
            Key = TurbineSensorSuffix.HvacRun,
            Category = "Safety",
            ComponentKey = "seal",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 290,
            Unit = "STATE",
            Thresholds = SensorThresholdSpec.Discrete,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(2.0, 2.0),
            StrainDescription = "Active Nacelle Chiller Compressor Contactor Run-Status Auxiliary Contact (~9–10 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 206,
            JitterLatencyMs = 24,
            IsInstalled = static (_, ctx) => ctx.IsOptionalInstalled(TurbineSensorSuffix.HvacRun, ctx.Capabilities is not null && ctx.Capabilities.NacelleCoolingType == NacelleCoolingType.ACTIVE_HVAC_CHILLER),
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.HvacRun}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.IoNenv,
            ResolveDisplayName = static (_, _) => "Nacelle HVAC Chiller Status Contact",
            ReadValue = static (unit, _) => unit.HvacCoolingFaulted ? 2.0 : (unit.HvacDrawMw > 0.001 ? 1.0 : 0.0),
            EvaluateStatus = static (unit, _, _) =>
            {
                if (unit.HvacCoolingFaulted)
                {
                    return new SensorEvaluationResult(SensorThresholdSeverity.CRITICAL, "FAULT", ValueDisplayOverride: "OFF (FAULT)");
                }
                bool running = unit.HvacDrawMw > 0.001;
                return new SensorEvaluationResult(
                    SensorThresholdSeverity.ONLINE,
                    running ? "RUNNING" : "STANDBY",
                    ValueDisplayOverride: running ? "RUNNING" : "STANDBY");
            },
            OemAlerts =
            [
                new("HVAC-401", AlarmSeverity.CRITICAL, "Chiller Fault", "= 2", "Nacelle HVAC chiller failed to run (status OFF, output 0 kW)")
            ]
        },

        new()
        {
            Key = TurbineSensorSuffix.IceDet,
            Category = "Safety",
            ComponentKey = "rotor",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 260,
            Unit = "%",
            Thresholds = SensorThresholdSpec.Upper(BladeIceWarningPct, BladeIceCriticalPct),
            StrainDescription = "Capacitive Blade-Surface Ice Accretion Probe (~8–9 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 132,
            JitterLatencyMs = 18,
            NumericFormat = "F0",
            DisplayUnitSuffix = "%",
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.IceDet}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.PlcPtch,
            ResolveDisplayName = static (_, _) => "Blade Ice Accretion Detector",
            ReadValue = static (unit, _) => unit.BladeIceAccumulationPct,
            OemAlerts =
            [
                new("ICE-201", AlarmSeverity.WARNING, "Blade Ice Warn", $">= {BladeIceWarningPct:F0}%", "Blade ice accretion warning threshold reached"),
                new("ICE-401", AlarmSeverity.CRITICAL, "Blade Ice Crit", $">= {BladeIceCriticalPct:F0}%", "Blade ice accretion critical threshold reached")
            ]
        },

        // BL-135 Phase 1 split-brain fix: reads canonical Math.Abs(tel.YawErrorDeg) directly matching TurbineSubsystemsEngine
        // (eliminating previous discrepancy where ScadaSensorStatusBuilder recomputed YawAngleDeg - WindDirectionDeg).
        new()
        {
            Key = TurbineSensorSuffix.YawErr,
            Category = "Mechanical",
            ComponentKey = "yaw",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 97.5,
            ExpectedLifespanDays = 220,
            Unit = "deg",
            Thresholds = SensorThresholdSpec.Upper(YawErrorWarningDeg, YawErrorCriticalDeg),
            StrainDescription = "Nacelle Vane-to-Azimuth Yaw Misalignment Comparator (~7 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 78,
            JitterLatencyMs = 14,
            NumericFormat = "F0",
            DisplayUnitSuffix = "°",
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.YawErr}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.PlcYawn,
            ResolveDisplayName = static (_, _) => "Nacelle Yaw Heading Error Sensor",
            ReadValue = static (_, ctx) => Math.Abs(ctx.Telemetry.YawErrorDeg),
            EvaluateStatus = static (unit, _, yawErrAbs) =>
            {
                var sev = unit.StormBroadsideDamageActive || yawErrAbs >= YawErrorCriticalDeg
                    ? SensorThresholdSeverity.CRITICAL
                    : (yawErrAbs >= YawErrorWarningDeg ? SensorThresholdSeverity.WARNING : SensorThresholdSeverity.ONLINE);
                string lbl = unit.StormBroadsideDamageActive
                    ? "ALIGN FAULT"
                    : SensorDescriptor<TurbineUnitState, TurbineSensorContext>.FormatDefaultStatusLabel(sev);
                return new SensorEvaluationResult(sev, lbl);
            },
            OemAlerts =
            [
                new("YAW-405", AlarmSeverity.CRITICAL, "Yaw Alignment", $">= {YawErrorCriticalDeg:F0} deg", "Yaw heading alignment fault; yaw setting cannot be maintained")
            ]
        },

        new()
        {
            Key = TurbineSensorSuffix.ConvMvar,
            Category = "Electrical",
            ComponentKey = "converter",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 320,
            Unit = "MVAr",
            Thresholds = SensorThresholdSpec.Upper(3.5, 5.5),
            StrainDescription = "Grid-Side Converter Reactive Power / STATCOM Transducer (~10–11 mo service life)",
            RecommendedServiceIntervalDays = 180,
            BaseLatencyMs = 36,
            JitterLatencyMs = 8,
            NumericFormat = "+0.00;-0.00;0.00",
            DisplayUnitSuffix = " MVAr",
            IsInstalled = static (_, ctx) => ctx.IsOptionalInstalled(TurbineSensorSuffix.ConvMvar, ctx.Capabilities is null || ctx.Capabilities.ReactivePowerCapability != ReactivePowerCapability.NONE),
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.ConvMvar}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.PlcConv,
            ResolveDisplayName = static (_, _) => "Converter Reactive Power Meter",
            ReadValue = static (unit, _) => unit.ReactivePowerMvar,
            EvaluateStatus = static (unit, ctx, qVal) =>
            {
                if (ctx.ConverterCommsLost)
                {
                    return new SensorEvaluationResult(SensorThresholdSeverity.COMMS_LOSS, "COMMS LOSS", ForceTimeout: true);
                }

                double absQ = Math.Abs(qVal);
                var sev = absQ >= 5.5
                    ? SensorThresholdSeverity.CRITICAL
                    : (absQ >= 3.5 ? SensorThresholdSeverity.WARNING : SensorThresholdSeverity.ONLINE);
                string lbl = unit.ActivePowerMw <= 0.01 && absQ >= 0.05
                    ? "STATCOM"
                    : SensorDescriptor<TurbineUnitState, TurbineSensorContext>.FormatDefaultStatusLabel(sev);
                return new SensorEvaluationResult(sev, lbl);
            }
        },

        new()
        {
            Key = TurbineSensorSuffix.YawBatt,
            Category = "Safety",
            ComponentKey = "yaw",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 300,
            Unit = "%",
            Thresholds = SensorThresholdSpec.Lower(YawBackupBatteryWarningSocPct, YawBackupBatteryCriticalSocPct),
            StrainDescription = "External Storm Yaw Backup Battery Pack BMS SoC Monitor (~10 mo service life)",
            RecommendedServiceIntervalDays = 90,
            BaseLatencyMs = 148,
            JitterLatencyMs = 20,
            NumericFormat = "F0",
            DisplayUnitSuffix = "% SoC",
            IsInstalled = static (_, ctx) => ctx.IsOptionalInstalled(TurbineSensorSuffix.YawBatt, ctx.Capabilities is not null && ctx.Capabilities.HasYawBackupBattery),
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.YawBatt}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.PlcYawn,
            ResolveDisplayName = static (_, _) => "Yaw Backup Battery Charge Sensor",
            ReadValue = static (unit, _) => unit.YawBackupBatterySocPct,
            EvaluateStatus = static (_, _, soc) =>
            {
                var sev = soc <= YawBackupBatteryCriticalSocPct
                    ? SensorThresholdSeverity.CRITICAL
                    : (soc <= YawBackupBatteryWarningSocPct ? SensorThresholdSeverity.WARNING : SensorThresholdSeverity.ONLINE);
                return new SensorEvaluationResult(
                    sev,
                    soc <= YawBackupBatteryCriticalSocPct
                        ? "DEPLETED"
                        : SensorDescriptor<TurbineUnitState, TurbineSensorContext>.FormatDefaultStatusLabel(sev));
            },
            OemAlerts =
            [
                new("YAW-205", AlarmSeverity.WARNING, "Yaw Battery Low", $"<= {YawBackupBatteryWarningSocPct:F1}%", "Yaw storm backup battery state of charge low")
            ]
        },

        new()
        {
            Key = TurbineSensorSuffix.YawBrkDep,
            Category = "Mechanical",
            ComponentKey = "yaw",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 260,
            Unit = "mm",
            Thresholds = SensorThresholdSpec.Lower(YawBrakePadWarningDepthMm, YawBrakePadCriticalDepthMm),
            StrainDescription = "Yaw Brake Caliper Friction Pad Depth Gauge (~8-9 mo service life)",
            RecommendedServiceIntervalDays = 180,
            DefaultSampleIntervalTicks = 15,
            BaseLatencyMs = 82,
            JitterLatencyMs = 14,
            NumericFormat = "F1",
            DisplayUnitSuffix = " mm",
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.YawBrkDep}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.PlcYawn,
            ResolveDisplayName = static (_, _) => "Yaw Brake Caliper Pad Depth Gauge",
            ReadValue = static (_, ctx) => ctx.Telemetry.YawBrakePadDepthMm,
            EvaluateStatus = static (unit, _, depthMm) =>
            {
                if (unit.HasLockout(TurbineLockoutReason.YawBrakeDepletedLockout) || depthMm <= 0.05)
                {
                    return new SensorEvaluationResult(SensorThresholdSeverity.CRITICAL, "DEPLETED");
                }

                var sev = depthMm <= YawBrakePadCriticalDepthMm
                    ? SensorThresholdSeverity.CRITICAL
                    : (depthMm <= YawBrakePadWarningDepthMm ? SensorThresholdSeverity.WARNING : SensorThresholdSeverity.ONLINE);
                return new SensorEvaluationResult(
                    sev,
                    SensorDescriptor<TurbineUnitState, TurbineSensorContext>.FormatDefaultStatusLabel(sev));
            },
            OemAlerts =
            [
                new("YAW-206", AlarmSeverity.WARNING, "Yaw Pad Low", $"<= {YawBrakePadWarningDepthMm:F1} mm", "Yaw brake caliper pad depth low; service due"),
                new("YAW-406", AlarmSeverity.CRITICAL, "Yaw Pad Critical", $"<= {YawBrakePadCriticalDepthMm:F1} mm", "Yaw brake pad depth critical; high-wind yaw holding loss risk")
            ]
        },

        new()
        {
            Key = TurbineSensorSuffix.YawMotTmp,
            Category = "Thermal",
            ComponentKey = "yaw",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 98.0,
            ExpectedLifespanDays = 240,
            Unit = "°C",
            Thresholds = SensorThresholdSpec.Upper(YawMotorTempWarningC, YawMotorTempCriticalC),
            StrainDescription = "Yaw Drive Motor Winding Temperature RTD (~8 mo service life)",
            RecommendedServiceIntervalDays = 180,
            DefaultSampleIntervalTicks = 15,
            BaseLatencyMs = 74,
            JitterLatencyMs = 12,
            NumericFormat = "F1",
            DisplayUnitSuffix = " °C",
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.YawMotTmp}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.PlcYawn,
            ResolveDisplayName = static (_, _) => "Yaw Drive Motor Temperature RTD",
            ReadValue = static (_, ctx) => ctx.Telemetry.YawMotorTempC,
            EvaluateStatus = static (unit, _, tempC) =>
            {
                if (unit.YawMotorFailed)
                {
                    return new SensorEvaluationResult(SensorThresholdSeverity.CRITICAL, "MOTOR FAULT");
                }
                if (tempC >= YawMotorTempCriticalC)
                {
                    return new SensorEvaluationResult(SensorThresholdSeverity.CRITICAL, "CRITICAL");
                }
                if (unit.YawMotorThermalLockout)
                {
                    return new SensorEvaluationResult(SensorThresholdSeverity.WARNING, "THERMAL HOLD");
                }

                var sev = tempC >= YawMotorTempWarningC
                    ? SensorThresholdSeverity.WARNING
                    : SensorThresholdSeverity.ONLINE;
                return new SensorEvaluationResult(
                    sev,
                    SensorDescriptor<TurbineUnitState, TurbineSensorContext>.FormatDefaultStatusLabel(sev));
            },
            OemAlerts =
            [
                new("YAW-207", AlarmSeverity.WARNING, "Yaw Motor High", $">= {YawMotorTempWarningC:F1} °C", "Yaw drive motor winding temperature elevated"),
                new("YAW-407", AlarmSeverity.CRITICAL, "Yaw Motor Crit", $">= {YawMotorTempCriticalC:F1} °C", "Yaw drive motor over-temperature; yaw tracking paused or locked")
            ]
        },

        // --- BL-137: MULTI-LOOP COOLING & COOLERTOP SENSORS ---
        new()
        {
            Key = TurbineSensorSuffix.GbxCflw,
            Category = "Mechanical",
            ComponentKey = "drivetrain",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 98.0,
            ExpectedLifespanDays = 240,
            Unit = "%",
            Thresholds = SensorThresholdSpec.Lower(55.0, 30.0),
            StrainDescription = "Gearbox Oil Cooler Circulation Flow Transmitter (~8 mo service life)",
            RecommendedServiceIntervalDays = 180,
            DefaultSampleIntervalTicks = 15,
            BaseLatencyMs = 156,
            JitterLatencyMs = 20,
            NumericFormat = "F0",
            DisplayUnitSuffix = "%",
            IsInstalled = static (_, ctx) => !ctx.IsDirectDrive && ctx.IsOptionalInstalled(
                "GBX-CFLW",
                ctx.Capabilities?.CoolingArchitecture?.GearboxCoolingKind != GearboxCoolingKind.NONE),
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.GbxCflw}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.IoDrvt,
            ResolveDisplayName = static (_, _) => "Gearbox Oil Cooler Flow Sensor",
            ReadValue = static (_, ctx) => ctx.Telemetry.GearboxOilCoolerFlowPct,
            EvaluateStatus = static (unit, _, flow) =>
            {
                if (unit.GearboxPrimaryPumpFaulted && unit.GearboxActivePump == CoolingPumpSelection.PRIMARY)
                {
                    return new SensorEvaluationResult(SensorThresholdSeverity.CRITICAL, "PUMP FAULT");
                }
                if (unit.ParkedByOperator || unit.LotoLocked || unit.ActivePowerMw <= 0.01)
                {
                    return new SensorEvaluationResult(SensorThresholdSeverity.ONLINE, "STANDBY");
                }
                var sev = flow <= 30.0
                    ? SensorThresholdSeverity.CRITICAL
                    : (flow <= 55.0 ? SensorThresholdSeverity.WARNING : SensorThresholdSeverity.ONLINE);
                return new SensorEvaluationResult(sev, SensorDescriptor<TurbineUnitState, TurbineSensorContext>.FormatDefaultStatusLabel(sev));
            },
            OemAlerts =
            [
                new("COOL-203", AlarmSeverity.WARNING, "Oil Flow Low", "<= 55.0%", "Gearbox oil cooler flow degraded"),
                new("COOL-403", AlarmSeverity.CRITICAL, "Oil Flow Crit", "<= 30.0%", "Gearbox oil cooler circulation flow critical")
            ]
        },

        new()
        {
            Key = TurbineSensorSuffix.GbxCfan,
            Category = "Mechanical",
            ComponentKey = "drivetrain",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 250,
            Unit = "STATE",
            Thresholds = SensorThresholdSpec.Discrete,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(1.0, 2.0),
            StrainDescription = "Gearbox Oil Cooler Fan Contactor Status Contact (~8-9 mo service life)",
            RecommendedServiceIntervalDays = 180,
            DefaultSampleIntervalTicks = 15,
            BaseLatencyMs = 158,
            JitterLatencyMs = 20,
            IsInstalled = static (_, ctx) => !ctx.IsDirectDrive && ctx.IsOptionalInstalled(
                "GBX-CFAN",
                ctx.Capabilities?.CoolingArchitecture?.GearboxCoolingKind != GearboxCoolingKind.NONE),
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.GbxCfan}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.IoDrvt,
            ResolveDisplayName = static (_, _) => "Gearbox Oil Cooler Fan Status Contact",
            ReadValue = static (unit, ctx) => unit.GearboxFanFaulted ? 2.0 : (ctx.Telemetry.GearboxCoolerFanRunning ? 1.0 : 0.0),
            EvaluateStatus = static (unit, ctx, _) =>
            {
                if (unit.GearboxFanFaulted)
                {
                    return new SensorEvaluationResult(SensorThresholdSeverity.CRITICAL, "FAULT", ValueDisplayOverride: "FAULT");
                }
                bool running = ctx.Telemetry.GearboxCoolerFanRunning;
                return new SensorEvaluationResult(
                    SensorThresholdSeverity.ONLINE,
                    running ? "RUNNING" : "STANDBY",
                    ValueDisplayOverride: running ? "RUNNING" : "STANDBY");
            },
            OemAlerts =
            [
                new("COOL-404", AlarmSeverity.CRITICAL, "Fan Fault", "= 2", "Gearbox oil cooler fan motor or contactor fault")
            ]
        },

        new()
        {
            Key = TurbineSensorSuffix.ConvPbar,
            Category = "Electrical",
            ComponentKey = "converter",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 260,
            Unit = "bar",
            Thresholds = SensorThresholdSpec.Lower(1.4, 0.9),
            StrainDescription = "Converter Liquid Glycol Loop Pressure Transmitter (~8-9 mo service life)",
            RecommendedServiceIntervalDays = 180,
            DefaultSampleIntervalTicks = 15,
            BaseLatencyMs = 170,
            JitterLatencyMs = 22,
            NumericFormat = "F2",
            DisplayUnitSuffix = " bar",
            IsInstalled = static (_, ctx) => ctx.IsOptionalInstalled(
                "CONV-PBAR",
                ctx.Capabilities is null
                    || ctx.Capabilities.EffectiveCoolingArchitecture(ctx.IsDirectDrive ? DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS : DrivetrainArchetype.GEARED_DFIG).ConverterCoolingKind == ConverterCoolingKind.LIQUID_GLYCOL_LOOP),
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.ConvPbar}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.PlcConv,
            ResolveDisplayName = static (_, _) => "Converter Glycol Loop Pressure Sensor",
            ReadValue = static (_, ctx) => ctx.Telemetry.ConverterGlycolPressureBar,
            EvaluateStatus = static (unit, ctx, bar) =>
            {
                if (ctx.ConverterCommsLost)
                {
                    return new SensorEvaluationResult(SensorThresholdSeverity.COMMS_LOSS, "COMMS LOSS", ForceTimeout: true);
                }
                if (unit.ConverterCoolantLowFault || bar <= 0.9)
                {
                    return new SensorEvaluationResult(SensorThresholdSeverity.CRITICAL, "LOW PRESS");
                }
                if (bar <= 1.4)
                {
                    return new SensorEvaluationResult(SensorThresholdSeverity.WARNING, "WARNING");
                }
                return new SensorEvaluationResult(SensorThresholdSeverity.ONLINE, "ONLINE");
            },
            OemAlerts =
            [
                new("CONV-202", AlarmSeverity.WARNING, "Glycol Press Low", "<= 1.40 bar", "Converter glycol cooling loop pressure low"),
                new("CONV-402", AlarmSeverity.CRITICAL, "Glycol Press Crit", "<= 0.90 bar", "Converter glycol cooling loop pressure critical; coolant loss")
            ]
        },

        new()
        {
            Key = TurbineSensorSuffix.ConvPrun,
            Category = "Electrical",
            ComponentKey = "converter",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 260,
            Unit = "STATE",
            Thresholds = SensorThresholdSpec.Discrete,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(1.0, 2.0),
            StrainDescription = "Converter Glycol Pump Run Auxiliary Contact (~8-9 mo service life)",
            RecommendedServiceIntervalDays = 180,
            DefaultSampleIntervalTicks = 15,
            BaseLatencyMs = 172,
            JitterLatencyMs = 22,
            IsInstalled = static (_, ctx) => ctx.IsOptionalInstalled(
                "CONV-PRUN",
                ctx.Capabilities is null
                    || ctx.Capabilities.EffectiveCoolingArchitecture(ctx.IsDirectDrive ? DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS : DrivetrainArchetype.GEARED_DFIG).ConverterCoolingKind == ConverterCoolingKind.LIQUID_GLYCOL_LOOP),
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.ConvPrun}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.PlcConv,
            ResolveDisplayName = static (_, _) => "Converter Glycol Pump Status Contact",
            ReadValue = static (unit, ctx) =>
                unit.ConverterPrimaryPumpFaulted && unit.ConverterActivePump == CoolingPumpSelection.PRIMARY
                    ? 2.0
                    : (ctx.Telemetry.ConverterPumpRunning ? 1.0 : 0.0),
            EvaluateStatus = static (unit, ctx, _) =>
            {
                if (ctx.ConverterCommsLost)
                {
                    return new SensorEvaluationResult(SensorThresholdSeverity.COMMS_LOSS, "COMMS LOSS", ForceTimeout: true);
                }
                if (unit.ConverterPrimaryPumpFaulted && unit.ConverterActivePump == CoolingPumpSelection.PRIMARY)
                {
                    return new SensorEvaluationResult(SensorThresholdSeverity.CRITICAL, "PRI FAULT", ValueDisplayOverride: "PRI FAULT");
                }
                if (!ctx.Telemetry.ConverterPumpRunning)
                {
                    return new SensorEvaluationResult(SensorThresholdSeverity.ONLINE, "STANDBY", ValueDisplayOverride: "STANDBY");
                }
                string lbl = unit.ConverterActivePump == CoolingPumpSelection.STANDBY ? "STBY RUN" : "PRI RUN";
                return new SensorEvaluationResult(SensorThresholdSeverity.ONLINE, lbl, ValueDisplayOverride: lbl);
            },
            OemAlerts =
            [
                new("CONV-403", AlarmSeverity.CRITICAL, "Pump Fault", "= 2", "Converter primary glycol circulation pump faulted")
            ]
        },

        new()
        {
            Key = TurbineSensorSuffix.CtopDt,
            Category = "Safety",
            ComponentKey = "seal",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 98.0,
            ExpectedLifespanDays = 260,
            Unit = "°C",
            Thresholds = SensorThresholdSpec.Lower(5.0, 2.5),
            StrainDescription = "External CoolerTop Radiator Heat-Rejection Delta-T Probe (~8-9 mo service life)",
            RecommendedServiceIntervalDays = 180,
            DefaultSampleIntervalTicks = 15,
            BaseLatencyMs = 208,
            JitterLatencyMs = 24,
            NumericFormat = "F1",
            DisplayUnitSuffix = " °C",
            IsInstalled = static (_, ctx) => ctx.IsOptionalInstalled(
                "CTOP-DT",
                ctx.Capabilities?.CoolingArchitecture?.HasFactoryCoolerTop == true),
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.CtopDt}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.IoNenv,
            ResolveDisplayName = static (_, _) => "CoolerTop Heat Rejection Delta-T Sensor",
            ReadValue = static (_, ctx) => ctx.Telemetry.CoolerTopDeltaTC,
            EvaluateStatus = static (unit, _, dt) =>
            {
                if (unit.ParkedByOperator || unit.LotoLocked || unit.ActivePowerMw <= 0.05)
                {
                    return new SensorEvaluationResult(SensorThresholdSeverity.ONLINE, "STANDBY");
                }
                var sev = dt <= 2.5
                    ? SensorThresholdSeverity.CRITICAL
                    : (dt <= 5.0 ? SensorThresholdSeverity.WARNING : SensorThresholdSeverity.ONLINE);
                return new SensorEvaluationResult(sev, SensorDescriptor<TurbineUnitState, TurbineSensorContext>.FormatDefaultStatusLabel(sev));
            },
            OemAlerts =
            [
                new("COOL-204", AlarmSeverity.WARNING, "CoolerTop Low ΔT", "<= 5.0 °C ΔT", "External CoolerTop radiator heat rejection degraded; fin fouling suspected")
            ]
        },

        // --- BL-114: GENERATOR BEARING RTD ---
        new()
        {
            Key = TurbineSensorSuffix.GbrgRtd,
            Category = "Mechanical",
            ComponentKey = "generator",
            OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
            DefaultHealthPct = 98.0,
            ExpectedLifespanDays = 260,
            Unit = "°C",
            Thresholds = SensorThresholdSpec.Upper(78.0, 94.0),
            StrainDescription = "Generator DE/NDE Bearing Outer-Race Platinum RTD (~8-9 mo service life)",
            RecommendedServiceIntervalDays = 180,
            DefaultSampleIntervalTicks = 15,
            BaseLatencyMs = 144,
            JitterLatencyMs = 22,
            NumericFormat = "F1",
            DisplayUnitSuffix = " °C",
            ResolveSensorId = static (_, ctx) => $"{ctx.TurbineId}-{TurbineSensorSuffix.GbrgRtd}",
            ResolveHostEntityId = static (_, ctx) => ctx.TurbineId,
            ResolveControllerModuleId = static (_, ctx) => ctx.Controllers.IoGenr,
            ResolveDisplayName = static (_, _) => "Generator Bearing Temperature RTD",
            ReadValue = static (_, ctx) => Math.Max(ctx.Telemetry.GenBearingDeTempC, ctx.Telemetry.GenBearingNdeTempC),
            OemAlerts =
            [
                new("GEN-205", AlarmSeverity.WARNING, "Gen Bearing High", ">= 78.0 °C", "Generator bearing temperature elevated"),
                new("GEN-405", AlarmSeverity.CRITICAL, "Gen Bearing Crit", ">= 94.0 °C", "Generator bearing temperature critical; protective shutdown risk")
            ]
        }
    ];

    private static readonly Dictionary<string, SensorDescriptorBase> BySuffix =
        All.ToDictionary(static d => d.Key, static d => (SensorDescriptorBase)d, StringComparer.OrdinalIgnoreCase);

    public static bool TryGetBySensorId(string sensorId, out SensorDescriptorBase? descriptor)
    {
        if (sensorId.StartsWith("TUR-", StringComparison.OrdinalIgnoreCase))
        {
            int secondDash = sensorId.IndexOf('-', 4);
            if (secondDash > 4 && secondDash < sensorId.Length - 1)
            {
                string suffix = sensorId[(secondDash + 1)..];
                if (BySuffix.TryGetValue(suffix, out descriptor))
                {
                    return true;
                }
            }
        }

        descriptor = null;
        return false;
    }

    public static List<SensorHealthRecord> CreateDefaultHealthRecords(
        string turbineId,
        DrivetrainArchetype archetype,
        int startDay = 1,
        TurbineModelCapabilities? capabilities = null)
    {
        var dummyUnit = new TurbineUnitState(
            TurbineId: turbineId,
            ModelId: string.Empty,
            Archetype: archetype,
            FeederId: string.Empty,
            Position: new Point2D(0.0, 0.0),
            OperationalState: TurbineOperationalState.STANDBY,
            ActivePowerMw: 0.0,
            DerateCapPct: 100.0,
            BreakerClosed: false,
            HousingSealIntegrityPct: 100.0,
            PlcHeartbeatOk: true,
            NacelleMoistureAlert: false);
        var ctx = new TurbineSensorContext(
            TurbineId: turbineId,
            IsDirectDrive: archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS,
            Telemetry: TurbineComponentTelemetry.Default,
            SecurityPacs: TurbineSecurityPacsState.Default,
            Controllers: TurbineControllerIds.For(turbineId),
            LocalWindMps: 0.0,
            ConverterCommsLost: false,
            HealthMap: null,
            Capabilities: capabilities,
            IsCatalogCreation: true);

        var list = new List<SensorHealthRecord>(All.Length);
        for (int i = 0; i < All.Length; i++)
        {
            var desc = All[i];
            if (desc.CheckInstalled(dummyUnit, ctx))
            {
                list.Add(desc.CreateHealthRecord(dummyUnit, ctx, startDay));
            }
        }
        return list;
    }
}
