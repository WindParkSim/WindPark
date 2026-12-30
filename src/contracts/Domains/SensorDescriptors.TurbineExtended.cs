using WindPark.Contracts.Common;
using WindPark.Contracts.Presets;

namespace WindPark.Contracts.Domains;

public static partial class TurbineSensorDescriptors
{
    private static SensorDescriptor<TurbineUnitState, TurbineSensorContext>[] CreateExtendedSensors() =>
    [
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
}
