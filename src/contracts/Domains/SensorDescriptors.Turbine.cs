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
public static partial class TurbineSensorDescriptors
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
        .. CreateExtendedSensors()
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
