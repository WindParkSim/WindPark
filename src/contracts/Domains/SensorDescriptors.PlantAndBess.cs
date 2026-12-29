using WindPark.Contracts.Common;

namespace WindPark.Contracts.Domains;

/// <summary>
/// Stack-allocated evaluation context for Plant, Substation, MV Feeder, Backup Diesel (GEN-001),
/// BESS System Bank, and Switchyard/BESS Security sensors (zero heap allocation).
/// </summary>
public readonly record struct PlantSensorContext(
    PlantBessSubstationTelemetry SubTel,
    long Tick,
    bool HasPoiDlr,
    double FeederAMw,
    double FeederBMw,
    ElectricalAssetState? FeederAAsset,
    ElectricalAssetState? FeederBAsset,
    double SysCapKwh,
    double SysStoredKwh,
    bool IsSubstationBuilt = true,
    bool IsBessBuilt = true,
    bool IsUpsBuilt = true,
    bool IsAtsBuilt = true,
    bool IsDieselBuilt = true,
    bool IsFeederABuilt = true,
    bool IsFeederBBuilt = true);

/// <summary>
/// Stack-allocated evaluation context for dynamic per-rack BESS sensors (<c>BES-101..BES-1XX</c>).
/// </summary>
public readonly record struct BessRackSensorContext(
    string RackId,
    string RackLabel,
    string ControllerModuleId,
    int BaseRackMs,
    int RackJitter,
    BessThermalLoopState ThermalLoopState = BessThermalLoopState.STANDBY,
    BessThermalLoopMode ThermalLoopMode = BessThermalLoopMode.AUTO_RUN,
    bool IsBesLotoLocked = false)
{
    public static BessRackSensorContext Create(
        string rackId,
        BessThermalLoopState thermalLoopState = BessThermalLoopState.STANDBY,
        BessThermalLoopMode thermalLoopMode = BessThermalLoopMode.AUTO_RUN,
        bool isBesLotoLocked = false)
    {
        string rid = rackId.Trim().ToUpperInvariant();
        int rackNum = 1;
        string rackLabel = rid;
        if (rid.StartsWith("BES-1", StringComparison.Ordinal) && int.TryParse(rid[4..], out int num))
        {
            rackNum = Math.Max(1, num - 100);
            rackLabel = $"#{num - 100}";
        }
        else
        {
            int dashIdx = rid.LastIndexOf('-');
            if (dashIdx >= 0 && int.TryParse(rid[(dashIdx + 1)..], out int parsed))
            {
                rackNum = Math.Max(1, parsed - 100);
            }
        }

        return new BessRackSensorContext(
            RackId: rid,
            RackLabel: rackLabel,
            ControllerModuleId: PlantControllerIds.BessRackCellIo(rid),
            BaseRackMs: 120 + (rackNum * 6),
            RackJitter: 12 + (rackNum % 5),
            ThermalLoopState: thermalLoopState,
            ThermalLoopMode: thermalLoopMode,
            IsBesLotoLocked: isBesLotoLocked);
    }
}

/// <summary>
/// Single-source declarative registry for all Plant, Substation (138 kV POI &amp; MPT), MV Collector Feeders,
/// Station Aux, Backup Diesel Generator (<c>GEN-001</c>), BESS Bank, dynamic per-rack BESS (<c>BES-1XX</c>),
/// and Switchyard/BESS Security &amp; Thermal Camera sensors.
/// </summary>
public static class PlantAndBessSensorDescriptors
{
    public const double MainXfmrTopOilWarningC = 82.0;
    public const double MainXfmrThermalDerateC = 95.0;
    public const double MainXfmrTopOilCriticalC = 98.0;
    public const double MainXfmrTopOilTripC = 105.0;
    public const double MainXfmrDgaWarningPpm = 120.0;
    public const double MainXfmrDgaCriticalPpm = 300.0;
    public const double MainXfmrDgaTripPpm = 350.0;
    public const double BessSysSocWarningPct = 20.0;
    public const double BessSysSocCriticalPct = 10.0;
    public const double BessRackTempWarningC = 42.0;
    public const double BessRackTempCriticalC = 55.0;
    public const double UpsSocWarningPct = 35.0;
    public const double UpsSocCriticalPct = 15.0;
    public const double BessHvacWarningC = 34.0;
    public const double BessHvacCriticalC = 42.0;
    public const double BessRackCoolantFlowWarningPct = 45.0;
    public const double BessRackCoolantFlowCriticalPct = 25.0;
    public const double BessOffGasH2WarningPpm = 25.0;
    public const double BessOffGasH2CriticalPpm = 100.0;
    public const double BessOffGasCoWarningPpm = 35.0;
    public const double BessOffGasCoCriticalPpm = 120.0;
    public const double DieselFuelWarningPct = 30.0;
    public const double DieselFuelCriticalPct = 12.0;
    public const double DieselCoolantWarningC = 96.0;
    public const double DieselCoolantCriticalC = 105.0;
    public const double DieselOilPressureWarningBar = 2.6;
    public const double DieselOilPressureCriticalBar = 1.8;
    public const double DieselStarterBatteryWarningV = 22.2;

    private static SensorEvaluationResult EvaluateFeederAsset(ElectricalAssetState? asset)
    {
        var sev = asset is not null && (asset.Faulted || asset.FireActive)
            ? SensorThresholdSeverity.CRITICAL
            : (asset is not null && (!asset.BreakerClosed || asset.LotoLocked)
                ? SensorThresholdSeverity.WARNING
                : SensorThresholdSeverity.ONLINE);
        string lbl = asset?.LotoLocked == true
            ? "LOTO"
            : (asset?.BreakerClosed == false
                ? "OPEN"
                : SensorDescriptor<PlantBessGridState, PlantSensorContext>.FormatDefaultStatusLabel(sev));
        return new SensorEvaluationResult(sev, lbl);
    }

    private static SensorEvaluationResult EvaluateSecurityContact(SecuritySensorStatus status)
    {
        var (sev, lbl, _) = SecuritySensorStatusMapper.Map(status);
        return new SensorEvaluationResult(sev, lbl, ValueDisplayOverride: lbl);
    }

    private static double ResolveDieselStarterBatteryV(PlantBessGridState plant) =>
        plant.DieselStarterBatteryVoltageV > 0.0
            ? Math.Round(plant.DieselStarterBatteryVoltageV, 2)
            : DispatchPricingPolicy.DieselStarterBatteryNominalV;

    /// <summary>
    /// All 49 always-installed singleton Plant/Substation/BESS/Diesel/Security sensors plus the
    /// upgrade-gated <c>SUB-001-POI-DLR</c> sensor (50 descriptors total).
    /// </summary>
    public static readonly SensorDescriptor<PlantBessGridState, PlantSensorContext>[] PlantSingletonSensors =
    [
        // --- GRID & POI SINGLE-VALUE METERS ---
        new()
        {
            Key = PlantSensorIds.SubPoiMw,
            HostEntityId = "SUB-001",
            Category = "Grid / BESS",
            DisplayName = "138 kV POI Active Power Meter",
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 360,
            IsCriticalControlSensor = true,
            Unit = "MW",
            Thresholds = SensorThresholdSpec.Upper(22.0, 28.0),
            StrainDescription = "Substation Control-House Active Power Revenue Meter (~12 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "substation-poi",
            ControllerModuleId = PlantControllerIds.SubIedPoi,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 38,
            JitterLatencyMs = 9,
            NumericFormat = "F2",
            DisplayUnitSuffix = " MW",
            ReadValue = static (plant, _) => plant.PoiExportMw,
            EvaluateStatus = static (plant, _, _) =>
            {
                bool subOpen = plant.ElectricalAssets?.Any(static a =>
                    string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase) && !a.BreakerClosed) ?? false;
                bool tripped = subOpen
                    || plant.UtilityBlackoutActive
                    || (plant.PlantPosture == PlantPosture.EMERGENCY_PLANT_TRIP && !plant.PlantEmergencyActive);
                var sev = tripped
                    ? SensorThresholdSeverity.CRITICAL
                    : (plant.PlantPosture == PlantPosture.CURTAILMENT_GRID_HOLD
                        ? SensorThresholdSeverity.WARNING
                        : SensorThresholdSeverity.ONLINE);
                return new SensorEvaluationResult(
                    sev,
                    tripped ? "TRIPPED" : "ONLINE");
            }
        },

        new()
        {
            Key = PlantSensorIds.SubPoiHz,
            HostEntityId = "SUB-001",
            Category = "Grid / BESS",
            DisplayName = "138 kV POI Grid Frequency Meter",
            DefaultHealthPct = 99.5,
            ExpectedLifespanDays = 365,
            IsCriticalControlSensor = true,
            Unit = "Hz",
            Thresholds = SensorThresholdSpec.Upper(60.20, 60.50),
            StrainDescription = "Substation Precision Grid Frequency Transducer (~12 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "substation-poi",
            ControllerModuleId = PlantControllerIds.SubIedPoi,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 36,
            JitterLatencyMs = 8,
            NumericFormat = "F2",
            DisplayUnitSuffix = " Hz",
            ReadValue = static (plant, ctx) => plant.UtilityBlackoutActive ? 0.0 : Math.Round(60.00 + ((ctx.Tick % 5 - 2) * 0.005), 2),
            EvaluateStatus = static (plant, _, _) => plant.UtilityBlackoutActive
                ? new SensorEvaluationResult(SensorThresholdSeverity.CRITICAL, "BLACKOUT")
                : new SensorEvaluationResult(SensorThresholdSeverity.ONLINE, "ONLINE")
        },

        new()
        {
            Key = PlantSensorIds.SubPoiDlr,
            HostEntityId = "SUB-001",
            Category = "Grid / BESS",
            DisplayName = "138 kV POI Dynamic Line Rating Sensor",
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 340,
            IsCriticalControlSensor = false,
            Unit = "MW",
            Thresholds = SensorThresholdSpec.Upper(120.0, 165.0),
            StrainDescription = "HTLS Conductor Dynamic Thermal Line-Rating Sensor (~11 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "substation-poi",
            ControllerModuleId = PlantControllerIds.SubIedPoi,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 42,
            JitterLatencyMs = 10,
            NumericFormat = "F1",
            DisplayUnitSuffix = " MW",
            IsInstalled = static (_, ctx) => ctx.HasPoiDlr,
            ReadValue = static (plant, ctx) => ctx.SubTel.PoiDynamicLineRatingMw > 0.1
                ? ctx.SubTel.PoiDynamicLineRatingMw
                : Math.Round(plant.MaxExportMw, 1),
            EvaluateStatus = static (plant, _, dlrMw) => plant.PoiExportMw >= dlrMw * 0.95 && dlrMw > 0.1
                ? new SensorEvaluationResult(SensorThresholdSeverity.WARNING, "HIGH AMPACITY")
                : new SensorEvaluationResult(SensorThresholdSeverity.ONLINE, "ONLINE"),
            OemAlerts =
            [
                new("GRID-215", AlarmSeverity.WARNING, "High DLR Ampacity", ">= 95% DLR", "138 kV POI HTLS conductor approaching live Dynamic Line Rating thermal ceiling")
            ]
        },

        // --- SINGLE-VALUE BESS SYSTEM SENSORS (STRICTLY 1 VALUE PER SENSOR) ---
        new()
        {
            Key = PlantSensorIds.BesSysCap,
            HostEntityId = "BES-001",
            Category = "Grid / BESS",
            DisplayName = "BESS System Usable Capacity Monitor",
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 365,
            IsCriticalControlSensor = true,
            Unit = "kWh",
            Thresholds = SensorThresholdSpec.None,
            StrainDescription = "Master BMS Aggregated Usable Rack Capacity Channel (~12 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "bess-bank",
            ControllerModuleId = PlantControllerIds.BesPlcBms,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 110,
            JitterLatencyMs = 18,
            NumericFormat = "N0",
            DisplayUnitSuffix = " kWh",
            ReadValue = static (_, ctx) => ctx.SysCapKwh
        },

        new()
        {
            Key = PlantSensorIds.BesSysStored,
            HostEntityId = "BES-001",
            Category = "Grid / BESS",
            DisplayName = "BESS System Stored Energy Monitor",
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 365,
            IsCriticalControlSensor = true,
            Unit = "kWh",
            Thresholds = SensorThresholdSpec.None,
            StrainDescription = "Master BMS Aggregated Stored Energy Channel (~12 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "bess-bank",
            ControllerModuleId = PlantControllerIds.BesPlcBms,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 112,
            JitterLatencyMs = 18,
            NumericFormat = "N0",
            DisplayUnitSuffix = " kWh",
            ReadValue = static (_, ctx) => ctx.SysStoredKwh
        },

        new()
        {
            Key = PlantSensorIds.BesSysSoc,
            HostEntityId = "BES-001",
            Category = "Grid / BESS",
            DisplayName = "BESS System State of Charge Monitor",
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 330,
            IsCriticalControlSensor = true,
            Unit = "%",
            Thresholds = SensorThresholdSpec.Lower(BessSysSocWarningPct, BessSysSocCriticalPct, exclusiveWarning: true, exclusiveCritical: true),
            StrainDescription = "Master BMS Coulomb-Counted System SoC Channel (~11 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "bess-bank",
            ControllerModuleId = PlantControllerIds.BesPlcBms,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 115,
            JitterLatencyMs = 20,
            NumericFormat = "F1",
            DisplayUnitSuffix = "%",
            ReadValue = static (plant, _) => plant.BessSocPct,
            EvaluateStatus = static (plant, ctx, soc) =>
            {
                if (ctx.SubTel.SafeRacks.Count == 0)
                {
                    return new SensorEvaluationResult(SensorThresholdSeverity.ONLINE, "ONLINE");
                }

                var sev = soc < BessSysSocCriticalPct
                    ? SensorThresholdSeverity.CRITICAL
                    : (soc < BessSysSocWarningPct ? SensorThresholdSeverity.WARNING : SensorThresholdSeverity.ONLINE);
                return new SensorEvaluationResult(sev, SensorDescriptor<PlantBessGridState, PlantSensorContext>.FormatDefaultStatusLabel(sev));
            }
        },

        new()
        {
            Key = PlantSensorIds.BesSysChgA,
            HostEntityId = "BES-001",
            Category = "Grid / BESS",
            DisplayName = "BESS System Charge Current Sensor",
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 330,
            IsCriticalControlSensor = true,
            Unit = "A",
            Thresholds = SensorThresholdSpec.Upper(9000.0, 12000.0),
            StrainDescription = "Hall-Effect Main DC Bus Charge Shunt (~11 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "bess-bank",
            ControllerModuleId = PlantControllerIds.BesPlcBms,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 68,
            JitterLatencyMs = 12,
            NumericFormat = "F1",
            DisplayUnitSuffix = " A",
            ReadValue = static (plant, _) => plant.SystemChargeCurrentA,
            EvaluateStatus = static (_, _, val) => new SensorEvaluationResult(
                val >= 12000.0 ? SensorThresholdSeverity.CRITICAL
                    : (val >= 9000.0 ? SensorThresholdSeverity.WARNING : SensorThresholdSeverity.ONLINE),
                "ONLINE")
        },

        new()
        {
            Key = PlantSensorIds.BesSysDisA,
            HostEntityId = "BES-001",
            Category = "Grid / BESS",
            DisplayName = "BESS System Discharge Current Sensor",
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 330,
            IsCriticalControlSensor = true,
            Unit = "A",
            Thresholds = SensorThresholdSpec.Upper(9000.0, 12000.0),
            StrainDescription = "Hall-Effect Main DC Bus Discharge Shunt (~11 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "bess-bank",
            ControllerModuleId = PlantControllerIds.BesPlcBms,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 70,
            JitterLatencyMs = 12,
            NumericFormat = "F1",
            DisplayUnitSuffix = " A",
            ReadValue = static (plant, _) => plant.SystemDischargeCurrentA,
            EvaluateStatus = static (_, _, val) => new SensorEvaluationResult(
                val >= 12000.0 ? SensorThresholdSeverity.CRITICAL
                    : (val >= 9000.0 ? SensorThresholdSeverity.WARNING : SensorThresholdSeverity.ONLINE),
                "ONLINE")
        },

        new()
        {
            Key = PlantSensorIds.BesSysTemp,
            HostEntityId = "BES-001",
            Category = "Grid / BESS",
            DisplayName = "BESS System Average Temperature RTD",
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 330,
            Unit = "°C",
            Thresholds = SensorThresholdSpec.Upper(38.0, 48.0),
            StrainDescription = "Master BMS Rack Thermal Averaging Channel (~11 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "bess-bank",
            ControllerModuleId = PlantControllerIds.BesPlcBms,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 120,
            JitterLatencyMs = 18,
            NumericFormat = "F1",
            DisplayUnitSuffix = " °C",
            ReadValue = static (plant, _) => plant.SystemAvgTempC,
            OemAlerts =
            [
                new("BESS-301", AlarmSeverity.CRITICAL, "Bank Overtemp", $">= {BessRackTempCriticalC:F1} °C", "BESS bank temperature exceeded BMS thermal lockout threshold")
            ]
        },

        new()
        {
            Key = PlantSensorIds.BesSysVolt,
            HostEntityId = "BES-001",
            Category = "Grid / BESS",
            DisplayName = "BESS System Average Voltage Sensor",
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 330,
            IsCriticalControlSensor = true,
            Unit = "V DC",
            Thresholds = SensorThresholdSpec.Upper(1450.0, 1500.0),
            StrainDescription = "Main DC Bus Voltage Transducer (~11 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "bess-bank",
            ControllerModuleId = PlantControllerIds.BesPlcBms,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 72,
            JitterLatencyMs = 14,
            NumericFormat = "F1",
            DisplayUnitSuffix = " V DC",
            ReadValue = static (plant, _) => plant.SystemAvgVoltageV
        },

        new()
        {
            Key = PlantSensorIds.BesPcsPf,
            HostEntityId = "BES-001",
            Category = "Electrical",
            DisplayName = "BESS PCS Power Factor Meter",
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 300,
            IsCriticalControlSensor = true,
            Unit = "PF",
            Thresholds = SensorThresholdSpec.Lower(0.92, 0.85),
            StrainDescription = "PCS AC-Side Power Factor Transducer (~10 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "bess-pcs",
            ControllerModuleId = PlantControllerIds.BesPlcPcs,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 56,
            JitterLatencyMs = 11,
            NumericFormat = "F3",
            DisplayUnitSuffix = " PF",
            ReadValue = static (_, ctx) => ctx.SubTel.BessPcsPowerFactor
        },

        new()
        {
            Key = PlantSensorIds.BesOffgasH2,
            HostEntityId = "BES-001",
            Category = "Safety",
            DisplayName = "BESS Hydrogen Off-Gas Detector",
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 240,
            IsCriticalControlSensor = true,
            Unit = "ppm",
            Thresholds = SensorThresholdSpec.Upper(BessOffGasH2WarningPpm, BessOffGasH2CriticalPpm),
            StrainDescription = "Electrochemical Hydrogen Early Venting Detector (~8 mo calibration)",
            RecommendedServiceIntervalDays = 180,
            ComponentKey = "bess-safety",
            ControllerModuleId = PlantControllerIds.BesRtuSafe,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 150,
            JitterLatencyMs = 24,
            NumericFormat = "F1",
            DisplayUnitSuffix = " ppm",
            ReadValue = static (_, ctx) => ctx.SubTel.BessOffGasPpm,
            EvaluateStatus = static (_, _, val) =>
            {
                var sev = val >= BessOffGasH2CriticalPpm
                    ? SensorThresholdSeverity.CRITICAL
                    : (val >= BessOffGasH2WarningPpm ? SensorThresholdSeverity.WARNING : SensorThresholdSeverity.ONLINE);
                return new SensorEvaluationResult(sev, sev == SensorThresholdSeverity.ONLINE ? "ARMED" : "GAS ALERT");
            },
            OemAlerts =
            [
                new("BESS-401", AlarmSeverity.EMERGENCY, "H₂ Off-Gas Alert", $">= {BessOffGasH2WarningPpm:F0} ppm H₂", "LFP battery off-gas hydrogen venting detected in BESS container")
            ]
        },

        new()
        {
            Key = PlantSensorIds.BesOffgasCo,
            HostEntityId = "BES-001",
            Category = "Safety",
            DisplayName = "BESS Carbon Monoxide Off-Gas Detector",
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 240,
            IsCriticalControlSensor = true,
            Unit = "ppm",
            Thresholds = SensorThresholdSpec.Upper(BessOffGasCoWarningPpm, BessOffGasCoCriticalPpm),
            StrainDescription = "Electrochemical Carbon Monoxide Thermal Venting Detector (~8 mo calibration)",
            RecommendedServiceIntervalDays = 180,
            ComponentKey = "bess-safety",
            ControllerModuleId = PlantControllerIds.BesRtuSafe,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 154,
            JitterLatencyMs = 24,
            NumericFormat = "F1",
            DisplayUnitSuffix = " ppm",
            ReadValue = static (_, ctx) => ctx.SubTel.BessOffGasCoPpm,
            EvaluateStatus = static (_, _, val) =>
            {
                var sev = val >= BessOffGasCoCriticalPpm
                    ? SensorThresholdSeverity.CRITICAL
                    : (val >= BessOffGasCoWarningPpm ? SensorThresholdSeverity.WARNING : SensorThresholdSeverity.ONLINE);
                return new SensorEvaluationResult(sev, sev == SensorThresholdSeverity.ONLINE ? "ARMED" : "GAS ALERT");
            }
        },

        new()
        {
            Key = PlantSensorIds.BesHvacTmp,
            HostEntityId = "BES-001",
            Category = "Safety",
            DisplayName = "BESS Container HVAC Supply Probe",
            DefaultHealthPct = 97.0,
            ExpectedLifespanDays = 210,
            Unit = "°C",
            Thresholds = SensorThresholdSpec.Upper(BessHvacWarningC, BessHvacCriticalC),
            StrainDescription = "Container Glycol Chiller Supply Temperature RTD (~7 mo service life)",
            RecommendedServiceIntervalDays = 180,
            ComponentKey = "bess-safety",
            ControllerModuleId = PlantControllerIds.BesRtuSafe,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 480,
            JitterLatencyMs = 65,
            NumericFormat = "F1",
            DisplayUnitSuffix = " °C",
            ReadValue = static (_, ctx) => ctx.SubTel.BessHvacTempC,
            OemAlerts =
            [
                new("BESS-201", AlarmSeverity.WARNING, "HVAC Supply High", $">= {BessHvacWarningC:F1} °C", "BESS container HVAC chiller supply temperature elevated")
            ]
        },

        new()
        {
            Key = PlantSensorIds.BesDcImd,
            HostEntityId = "BES-001",
            Category = "Electrical",
            DisplayName = "BESS DC Insulation Resistance Monitor",
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 350,
            IsCriticalControlSensor = true,
            Unit = "MΩ",
            Thresholds = SensorThresholdSpec.Lower(100.0, 25.0),
            StrainDescription = "Active DC Ground-Isolation Relay (~12 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "bess-pcs",
            ControllerModuleId = PlantControllerIds.BesPlcPcs,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 195,
            JitterLatencyMs = 28,
            NumericFormat = "F0",
            DisplayUnitSuffix = " MΩ",
            ReadValue = static (_, ctx) => ctx.SubTel.BessInsulationMohm
        },

        // --- SUBSTATION, SWITCHYARD, FEEDERS & BLACK-START AUX ---
        new()
        {
            Key = PlantSensorIds.SubXfmrOil,
            HostEntityId = "SUB-001",
            Category = "Electrical",
            DisplayName = "138 kV Main XFMR Top-Oil RTD",
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 340,
            IsCriticalControlSensor = true,
            Unit = "°C",
            Thresholds = SensorThresholdSpec.Upper(MainXfmrTopOilWarningC, MainXfmrTopOilCriticalC),
            StrainDescription = "Main Step-Up Transformer Top-Oil Immersion RTD (~11 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "substation-xfmr",
            ControllerModuleId = PlantControllerIds.SubRtuXfmr,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 210,
            JitterLatencyMs = 32,
            NumericFormat = "F1",
            DisplayUnitSuffix = " °C",
            ReadValue = static (_, ctx) => ctx.SubTel.MainXfmrTopOilTempC,
            OemAlerts =
            [
                new("XFMR-201", AlarmSeverity.WARNING, "Top-Oil Temp High", $">= {MainXfmrTopOilWarningC:F1} °C", "Main 138 kV transformer top-oil temperature elevated"),
                new("XFMR-401", AlarmSeverity.CRITICAL, "Top-Oil Temp Crit", $">= {MainXfmrTopOilTripC:F1} °C", "Main 138 kV transformer top-oil temperature critical limit exceeded")
            ]
        },

        new()
        {
            Key = PlantSensorIds.SubXfmrWdg,
            HostEntityId = "SUB-001",
            Category = "Electrical",
            DisplayName = "138 kV Main XFMR Winding Hotspot RTD",
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 340,
            IsCriticalControlSensor = true,
            Unit = "°C",
            Thresholds = SensorThresholdSpec.Upper(92.0, 110.0),
            StrainDescription = "Main Step-Up Transformer Fiber-Optic Winding Hotspot RTD (~11 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "substation-xfmr",
            ControllerModuleId = PlantControllerIds.SubRtuXfmr,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 214,
            JitterLatencyMs = 32,
            NumericFormat = "F1",
            DisplayUnitSuffix = " °C",
            ReadValue = static (_, ctx) => Math.Round(ctx.SubTel.MainXfmrTopOilTempC + 9.0, 1)
        },

        new()
        {
            Key = PlantSensorIds.SubXfmrDga,
            HostEntityId = "SUB-001",
            Category = "Electrical",
            DisplayName = "138 kV Main XFMR Dissolved Gas Detector",
            DefaultHealthPct = 98.0,
            ExpectedLifespanDays = 300,
            Unit = "ppm",
            Thresholds = SensorThresholdSpec.Upper(MainXfmrDgaWarningPpm, MainXfmrDgaCriticalPpm),
            StrainDescription = "Online Dissolved Hydrogen Gas Analyzer (~10 mo service life)",
            RecommendedServiceIntervalDays = 180,
            ComponentKey = "substation-xfmr",
            ControllerModuleId = PlantControllerIds.SubRtuXfmr,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 1_250,
            JitterLatencyMs = 180,
            NumericFormat = "F1",
            DisplayUnitSuffix = " ppm",
            ReadValue = static (_, ctx) => ctx.SubTel.MainXfmrDgaH2Ppm,
            OemAlerts =
            [
                new("XFMR-202", AlarmSeverity.WARNING, "DGA H₂ Elevated", $">= {MainXfmrDgaWarningPpm:F0} ppm H₂", "Main 138 kV transformer dissolved gas (H₂) concentration elevated"),
                new("XFMR-402", AlarmSeverity.CRITICAL, "DGA H₂ Critical", $">= {MainXfmrDgaTripPpm:F0} ppm H₂", "Main 138 kV transformer dissolved gas (H₂) critical limit exceeded")
            ]
        },

        new()
        {
            Key = PlantSensorIds.SubXfmrBuch,
            HostEntityId = "SUB-001",
            Category = "Safety",
            DisplayName = "138 kV Main XFMR Buchholz Gas Relay",
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 365,
            IsCriticalControlSensor = true,
            Unit = "STATE",
            Thresholds = SensorThresholdSpec.Discrete,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(1.0, 2.0),
            StrainDescription = "Conservator Tank Buchholz Gas Accumulation Trip Relay (~12 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "substation-xfmr",
            ControllerModuleId = PlantControllerIds.SubRtuXfmr,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 120,
            JitterLatencyMs = 20,
            ReadValue = static (_, ctx) => ctx.SubTel.MainXfmrBuchholzNormal ? 0.0 : 2.0,
            EvaluateStatus = static (_, ctx, _) => ctx.SubTel.MainXfmrBuchholzNormal
                ? new SensorEvaluationResult(SensorThresholdSeverity.ONLINE, "NORMAL", ValueDisplayOverride: "NORMAL")
                : new SensorEvaluationResult(SensorThresholdSeverity.CRITICAL, "TRIPPED", ValueDisplayOverride: "TRIPPED")
        },

        new()
        {
            Key = PlantSensorIds.SubBrkSf6,
            HostEntityId = "SUB-001",
            Category = "Safety",
            DisplayName = "138 kV Main Breaker SF₆ Pressure Sensor",
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 365,
            IsCriticalControlSensor = true,
            Unit = "bar",
            Thresholds = SensorThresholdSpec.Lower(5.5, 5.0),
            StrainDescription = "HV Circuit-Breaker SF₆ Density Transmitter (~12 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "substation-poi",
            ControllerModuleId = PlantControllerIds.SubIedPoi,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 260,
            JitterLatencyMs = 35,
            NumericFormat = "F2",
            DisplayUnitSuffix = " bar",
            ReadValue = static (_, ctx) => ctx.SubTel.PoiBreakerSf6PressureBar
        },

        new()
        {
            Key = PlantSensorIds.SubPoiSync,
            HostEntityId = "SUB-001",
            Category = "Grid / BESS",
            DisplayName = "138 kV POI Synchroscope Frequency Meter",
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 365,
            IsCriticalControlSensor = true,
            Unit = "Hz",
            Thresholds = SensorThresholdSpec.Upper(0.15, 0.50),
            StrainDescription = "Substation ANSI 25 Sync-Check Slip Frequency Relay (~12 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "substation-poi",
            ControllerModuleId = PlantControllerIds.SubIedPoi,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 24,
            JitterLatencyMs = 6,
            NumericFormat = "F2",
            DisplayUnitSuffix = " Hz",
            ReadValue = static (_, ctx) => ctx.SubTel.PoiSyncDeltaHz,
            EvaluateStatus = static (_, _, val) =>
            {
                var sev = val >= 0.50
                    ? SensorThresholdSeverity.CRITICAL
                    : (val >= 0.15 ? SensorThresholdSeverity.WARNING : SensorThresholdSeverity.ONLINE);
                return new SensorEvaluationResult(sev, sev == SensorThresholdSeverity.ONLINE ? "IN SYNC" : "OUT OF SYNC");
            },
            OemAlerts =
            [
                new("GRID-401", AlarmSeverity.CRITICAL, "Grid Loss", ">= 0.50 Hz", "138 kV utility grid blackout / POI interconnection loss")
            ]
        },

        new()
        {
            Key = PlantSensorIds.SubPoiPf,
            HostEntityId = "SUB-001",
            Category = "Grid / BESS",
            DisplayName = "138 kV POI Power Factor Meter",
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 365,
            Unit = "PF",
            Thresholds = SensorThresholdSpec.Lower(0.92, 0.85),
            StrainDescription = "Substation 138 kV Interconnection Power Factor Meter (~12 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "substation-poi",
            ControllerModuleId = PlantControllerIds.SubIedPoi,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 28,
            JitterLatencyMs = 6,
            NumericFormat = "F3",
            DisplayUnitSuffix = " PF",
            ReadValue = static (_, ctx) => ctx.SubTel.PoiPowerFactor
        },

        new()
        {
            Key = PlantSensorIds.SubPoiKv,
            HostEntityId = "SUB-001",
            Category = "Grid / BESS",
            DisplayName = "138 kV POI Bus Voltage Sensor",
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 365,
            IsCriticalControlSensor = true,
            Unit = "p.u.",
            Thresholds = SensorThresholdSpec.Band(
                warningLow: 0.95,
                warningHigh: 1.05,
                criticalLow: 0.90,
                criticalHigh: 1.10,
                exclusiveWarning: true,
                exclusiveCritical: false),
            CatalogThresholdsOverride = SensorThresholdSpec.Lower(0.95, 0.90),
            StrainDescription = "138 kV POI Capacitive Voltage Transformer (CVT) Bus Voltmeter (~12 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "substation-poi",
            ControllerModuleId = PlantControllerIds.SubIedPoi,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 26,
            JitterLatencyMs = 6,
            NumericFormat = "F3",
            DisplayUnitSuffix = " p.u.",
            ReadValue = static (plant, _) => plant.UtilityBlackoutActive ? 0.0 : plant.PoiVoltagePu,
            EvaluateStatus = static (_, _, poiPu) =>
            {
                var sev = poiPu <= 0.90 || poiPu >= 1.10
                    ? SensorThresholdSeverity.CRITICAL
                    : (poiPu < 0.95 || poiPu > 1.05 ? SensorThresholdSeverity.WARNING : SensorThresholdSeverity.ONLINE);
                return new SensorEvaluationResult(
                    sev,
                    poiPu <= 0.01 ? "DE-ENERGIZED" : SensorDescriptor<PlantBessGridState, PlantSensorContext>.FormatDefaultStatusLabel(sev));
            },
            OemAlerts =
            [
                new("GRID-210", AlarmSeverity.WARNING, "POI Voltage Band", "< 0.95 or > 1.05 p.u.", "138 kV POI bus voltage outside nominal band (0.950 to 1.050 p.u.)")
            ]
        },

        new()
        {
            Key = PlantSensorIds.Fdr1Pwr,
            HostEntityId = "FDR-001",
            Category = "Electrical",
            DisplayName = "34.5 kV Collector Feeder A Power Meter",
            DefaultHealthPct = 98.0,
            ExpectedLifespanDays = 310,
            Unit = "MW",
            Thresholds = SensorThresholdSpec.Upper(18.0, 24.0),
            StrainDescription = "34.5kV Collector Feeder A Active Power Transducer (~10 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "mv-feeder",
            ControllerModuleId = PlantControllerIds.Fdr1Ied,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 46,
            JitterLatencyMs = 10,
            NumericFormat = "F2",
            DisplayUnitSuffix = " MW",
            ReadValue = static (_, ctx) => ctx.FeederAMw,
            EvaluateStatus = static (_, ctx, _) => EvaluateFeederAsset(ctx.FeederAAsset)
        },

        new()
        {
            Key = PlantSensorIds.Fdr1Curr,
            HostEntityId = "FDR-001",
            Category = "Electrical",
            DisplayName = "34.5 kV Collector Feeder A Current CT",
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 320,
            Unit = "A",
            Thresholds = SensorThresholdSpec.Upper(320.0, 450.0),
            StrainDescription = "34.5kV Collector Feeder A Current Transformer (~10–11 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "mv-feeder",
            ControllerModuleId = PlantControllerIds.Fdr1Ied,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 48,
            JitterLatencyMs = 10,
            NumericFormat = "F0",
            DisplayUnitSuffix = " A",
            ReadValue = static (_, ctx) => Math.Round(ctx.FeederAMw * 16.7, 1),
            EvaluateStatus = static (_, ctx, _) => EvaluateFeederAsset(ctx.FeederAAsset)
        },

        new()
        {
            Key = PlantSensorIds.Fdr2Pwr,
            HostEntityId = "FDR-002",
            Category = "Electrical",
            DisplayName = "34.5 kV Collector Feeder B Power Meter",
            DefaultHealthPct = 98.0,
            ExpectedLifespanDays = 310,
            Unit = "MW",
            Thresholds = SensorThresholdSpec.Upper(18.0, 24.0),
            StrainDescription = "34.5kV Collector Feeder B Active Power Transducer (~10 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "mv-feeder",
            ControllerModuleId = PlantControllerIds.Fdr2Ied,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 48,
            JitterLatencyMs = 10,
            NumericFormat = "F2",
            DisplayUnitSuffix = " MW",
            ReadValue = static (_, ctx) => ctx.FeederBMw,
            EvaluateStatus = static (_, ctx, _) => EvaluateFeederAsset(ctx.FeederBAsset)
        },

        new()
        {
            Key = PlantSensorIds.Fdr2Curr,
            HostEntityId = "FDR-002",
            Category = "Electrical",
            DisplayName = "34.5 kV Collector Feeder B Current CT",
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 320,
            Unit = "A",
            Thresholds = SensorThresholdSpec.Upper(320.0, 450.0),
            StrainDescription = "34.5kV Collector Feeder B Current Transformer (~10–11 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "mv-feeder",
            ControllerModuleId = PlantControllerIds.Fdr2Ied,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 50,
            JitterLatencyMs = 10,
            NumericFormat = "F0",
            DisplayUnitSuffix = " A",
            ReadValue = static (_, ctx) => Math.Round(ctx.FeederBMw * 16.7, 1),
            EvaluateStatus = static (_, ctx, _) => EvaluateFeederAsset(ctx.FeederBAsset)
        },

        new()
        {
            Key = PlantSensorIds.SubDc125v,
            HostEntityId = "SUB-001",
            Category = "Electrical",
            DisplayName = "Station 125 V DC Control Bus Voltage Sensor",
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 340,
            IsCriticalControlSensor = true,
            Unit = "V DC",
            Thresholds = SensorThresholdSpec.Lower(118.0, 108.0),
            StrainDescription = "Control-House Protection Relay 125 V DC Bus Voltmeter (~12 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "station-aux",
            ControllerModuleId = PlantControllerIds.SubRtuAux,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 88,
            JitterLatencyMs = 15,
            NumericFormat = "F1",
            DisplayUnitSuffix = " V DC",
            ReadValue = static (_, ctx) => ctx.SubTel.StationDcBusVoltageV
        },

        new()
        {
            Key = PlantSensorIds.SubAuxBusV,
            HostEntityId = "SUB-001",
            Category = "Electrical",
            DisplayName = "Station Auxiliary 480 V Bus Voltage Sensor",
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 365,
            IsCriticalControlSensor = true,
            Unit = "V AC",
            Thresholds = SensorThresholdSpec.Lower(430.0, 100.0),
            StrainDescription = "Station Service 480 V AC Auxiliary Bus Potential Transformer (~12 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "station-aux",
            ControllerModuleId = PlantControllerIds.SubRtuAux,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 84,
            JitterLatencyMs = 14,
            NumericFormat = "F0",
            DisplayUnitSuffix = " V AC",
            ReadValue = static (plant, _) => plant.AuxBusSource == AuxBusSource.DE_ENERGIZED ? 0.0 : 480.0,
            EvaluateStatus = static (plant, _, _) => plant.AuxBusSource == AuxBusSource.DE_ENERGIZED
                ? new SensorEvaluationResult(SensorThresholdSeverity.CRITICAL, "DE-ENERGIZED")
                : new SensorEvaluationResult(SensorThresholdSeverity.ONLINE, "ENERGIZED"),
            OemAlerts =
            [
                new("AUX-403", AlarmSeverity.CRITICAL, "Aux Bus Loss", "= 0 V AC", "Station auxiliary bus de-energized; remote SCADA switching disabled")
            ]
        },

        // --- STATION EMERGENCY UPS (UPS-001, BL-133/BL-120) ---
        new()
        {
            Key = PlantSensorIds.UpsOutV,
            HostEntityId = "UPS-001",
            Category = "Electrical",
            DisplayName = "Station UPS Output Voltage Sensor",
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 365,
            IsCriticalControlSensor = true,
            Unit = "V DC",
            Thresholds = SensorThresholdSpec.Lower(115.0, 100.0),
            StrainDescription = "UPS-001 125 V DC Output Bus Voltmeter (~12 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "station-ups",
            ControllerModuleId = PlantControllerIds.UpsPlc,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 72,
            JitterLatencyMs = 12,
            NumericFormat = "F1",
            DisplayUnitSuffix = " V DC",
            ReadValue = static (plant, _) => plant.IsUpsBuilt ? plant.UpsOutputVoltageV : 0.0,
            EvaluateStatus = static (plant, _, v) => v >= 100.0
                ? new SensorEvaluationResult(SensorThresholdSeverity.ONLINE, "ENERGIZED")
                : new SensorEvaluationResult(
                    plant.UpsOperatingMode == AuxUnitOperatingMode.IDLE_OFF ? SensorThresholdSeverity.WARNING : SensorThresholdSeverity.CRITICAL,
                    plant.UpsOperatingMode == AuxUnitOperatingMode.IDLE_OFF ? "IDLE / OFF" : "DE-ENERGIZED")
        },

        new()
        {
            Key = PlantSensorIds.UpsSoc,
            HostEntityId = "UPS-001",
            Category = "Electrical",
            DisplayName = "Station UPS Battery Charge Sensor",
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 340,
            IsCriticalControlSensor = true,
            Unit = "%",
            Thresholds = SensorThresholdSpec.Lower(UpsSocWarningPct, UpsSocCriticalPct),
            StrainDescription = "UPS-001 DC Battery Bank State-of-Charge Monitor (~11 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "station-ups",
            ControllerModuleId = PlantControllerIds.UpsPlc,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 74,
            JitterLatencyMs = 12,
            NumericFormat = "F1",
            DisplayUnitSuffix = "%",
            ReadValue = static (plant, _) => plant.UpsChargePct
        },

        new()
        {
            Key = PlantSensorIds.UpsChgA,
            HostEntityId = "UPS-001",
            Category = "Electrical",
            DisplayName = "Station UPS Charger Current Sensor",
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 340,
            Unit = "A",
            Thresholds = SensorThresholdSpec.Upper(40.0, 60.0),
            StrainDescription = "UPS-001 Rectifier Float-Charge Shunt (~11 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "station-ups",
            ControllerModuleId = PlantControllerIds.UpsPlc,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 76,
            JitterLatencyMs = 12,
            NumericFormat = "F1",
            DisplayUnitSuffix = " A",
            ReadValue = static (plant, _) =>
            {
                bool floating = plant.IsUpsBuilt
                    && plant.UpsOperatingMode == AuxUnitOperatingMode.AUTO_STANDBY
                    && plant.AuxBusSource is AuxBusSource.GRID_STATION_SERVICE or AuxBusSource.BACKUP_DIESEL_GENERATOR or AuxBusSource.BESS_ISLANDED_PCS;
                return floating ? (plant.UpsChargePct < 99.5 ? 24.0 : 2.5) : 0.0;
            }
        },

        new()
        {
            Key = PlantSensorIds.UpsInvT,
            HostEntityId = "UPS-001",
            Category = "Electrical",
            DisplayName = "Station UPS Inverter Temperature RTD",
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 320,
            Unit = "°C",
            Thresholds = SensorThresholdSpec.Upper(55.0, 72.0),
            StrainDescription = "UPS-001 Dual-Conversion Inverter Heatsink RTD (~10-11 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "station-ups",
            ControllerModuleId = PlantControllerIds.UpsPlc,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 78,
            JitterLatencyMs = 12,
            NumericFormat = "F1",
            DisplayUnitSuffix = " °C",
            ReadValue = static (plant, _) =>
                !plant.IsUpsBuilt || plant.UpsOperatingMode == AuxUnitOperatingMode.IDLE_OFF
                    ? 22.0
                    : (plant.AuxBusSource == AuxBusSource.UPS_BATTERY ? 46.5 : 31.0)
        },

        // --- AUTOMATIC TRANSFER SWITCH (ATS-001, BL-133) ---
        new()
        {
            Key = PlantSensorIds.AtsBusV,
            HostEntityId = "ATS-001",
            Category = "Electrical",
            DisplayName = "ATS Output Bus Voltage Sensor",
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 365,
            IsCriticalControlSensor = true,
            Unit = "V AC",
            Thresholds = SensorThresholdSpec.Lower(430.0, 100.0),
            StrainDescription = "ATS-001 Station Auxiliary Output Bus Voltmeter (~12 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "station-ats",
            ControllerModuleId = PlantControllerIds.AtsPlc,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 68,
            JitterLatencyMs = 10,
            NumericFormat = "F0",
            DisplayUnitSuffix = " V AC",
            ReadValue = static (plant, _) => plant.IsAtsBuilt ? plant.AtsBusVoltageV : 0.0,
            EvaluateStatus = static (plant, _, v) => v >= 100.0
                ? new SensorEvaluationResult(SensorThresholdSeverity.ONLINE, "ENERGIZED")
                : new SensorEvaluationResult(SensorThresholdSeverity.CRITICAL, "DE-ENERGIZED")
        },

        new()
        {
            Key = PlantSensorIds.AtsState,
            HostEntityId = "ATS-001",
            Category = "Electrical",
            DisplayName = "ATS Active Source Contact",
            DefaultHealthPct = 99.5,
            ExpectedLifespanDays = 365,
            IsCriticalControlSensor = true,
            Unit = "STATE",
            Thresholds = SensorThresholdSpec.Discrete,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(4.0, 4.0),
            StrainDescription = "ATS-001 Transfer Switch Auxiliary Contact Position (~12 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "station-ats",
            ControllerModuleId = PlantControllerIds.AtsPlc,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 66,
            JitterLatencyMs = 10,
            ReadValue = static (plant, _) => plant.AuxBusSource switch
            {
                AuxBusSource.GRID_STATION_SERVICE => 1,
                AuxBusSource.BACKUP_DIESEL_GENERATOR => 2,
                AuxBusSource.BESS_ISLANDED_PCS => 3,
                AuxBusSource.UPS_BATTERY => 4,
                _ => 0
            },
            EvaluateStatus = static (plant, _, _) =>
            {
                string label = plant.AuxBusSource switch
                {
                    AuxBusSource.GRID_STATION_SERVICE => "GRID",
                    AuxBusSource.BACKUP_DIESEL_GENERATOR => "DIESEL",
                    AuxBusSource.BESS_ISLANDED_PCS => "BESS",
                    AuxBusSource.UPS_BATTERY => "UPS",
                    _ => "OFF"
                };
                var sev = plant.AuxBusSource == AuxBusSource.DE_ENERGIZED
                    ? SensorThresholdSeverity.CRITICAL
                    : (plant.AuxBusSource == AuxBusSource.GRID_STATION_SERVICE
                        ? SensorThresholdSeverity.ONLINE
                        : SensorThresholdSeverity.WARNING);
                return new SensorEvaluationResult(sev, label, ValueDisplayOverride: label);
            }
        },

        // --- BACKUP DIESEL GENERATOR (GEN-001) ---
        new()
        {
            Key = PlantSensorIds.GenOutV,
            HostEntityId = "GEN-001",
            Category = "Electrical",
            DisplayName = "Backup Diesel Output Voltage Sensor",
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 365,
            IsCriticalControlSensor = true,
            Unit = "V AC",
            Thresholds = SensorThresholdSpec.Lower(430.0, 400.0),
            StrainDescription = "GEN-001 480 V AC Alternator Output Voltmeter (~12 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "diesel-gen",
            ControllerModuleId = PlantControllerIds.GenRtuAux,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 770,
            JitterLatencyMs = 80,
            NumericFormat = "F0",
            DisplayUnitSuffix = " V AC",
            ReadValue = static (plant, _) => plant.IsDieselBuilt ? plant.DieselOutputVoltageV : 0.0,
            EvaluateStatus = static (_, _, v) => v >= 400.0
                ? new SensorEvaluationResult(SensorThresholdSeverity.ONLINE, "ENERGIZED")
                : new SensorEvaluationResult(SensorThresholdSeverity.ONLINE, "OFFLINE")
        },
        new()
        {
            Key = PlantSensorIds.GenAuxDsl,
            HostEntityId = "GEN-001",
            Category = "Grid / BESS",
            DisplayName = "Black-Start Diesel Fuel Level Sensor",
            DefaultHealthPct = 98.0,
            ExpectedLifespanDays = 260,
            Unit = "%",
            Thresholds = SensorThresholdSpec.Lower(DieselFuelWarningPct, DieselFuelCriticalPct),
            StrainDescription = "Standby Generator Ultrasonic Fuel Tank Level Probe (~9 mo service life)",
            RecommendedServiceIntervalDays = 180,
            ComponentKey = "diesel-gen",
            ControllerModuleId = PlantControllerIds.GenRtuAux,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 920,
            JitterLatencyMs = 110,
            NumericFormat = "F1",
            DisplayUnitSuffix = "%",
            ReadValue = static (plant, _) => plant.DieselFuelReservePct,
            EvaluateStatus = static (_, ctx, fuelPct) =>
            {
                var sev = fuelPct <= DieselFuelCriticalPct
                    ? SensorThresholdSeverity.CRITICAL
                    : (fuelPct <= DieselFuelWarningPct ? SensorThresholdSeverity.WARNING : SensorThresholdSeverity.ONLINE);
                string lbl = ctx.SubTel.DieselRunState == 1
                    ? "RUNNING"
                    : SensorDescriptor<PlantBessGridState, PlantSensorContext>.FormatDefaultStatusLabel(sev);
                return new SensorEvaluationResult(sev, lbl);
            },
            OemAlerts =
            [
                new("AUX-401", AlarmSeverity.CRITICAL, "Fuel Depleted", "<= 0.0%", "Backup diesel fuel tank depleted; generator shut down")
            ]
        },

        new()
        {
            Key = PlantSensorIds.GenDslTemp,
            HostEntityId = "GEN-001",
            Category = "Grid / BESS",
            DisplayName = "Backup Diesel Coolant Temperature RTD",
            DefaultHealthPct = 98.0,
            ExpectedLifespanDays = 300,
            Unit = "°C",
            Thresholds = SensorThresholdSpec.Upper(DieselCoolantWarningC, DieselCoolantCriticalC),
            StrainDescription = "Backup Diesel Engine Jacket Coolant RTD (~10 mo service life)",
            RecommendedServiceIntervalDays = 180,
            ComponentKey = "diesel-gen",
            ControllerModuleId = PlantControllerIds.GenRtuAux,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 840,
            JitterLatencyMs = 95,
            NumericFormat = "F1",
            DisplayUnitSuffix = " °C",
            ReadValue = static (_, ctx) => ctx.SubTel.DieselTempC
        },

        new()
        {
            Key = PlantSensorIds.GenDslOilP,
            HostEntityId = "GEN-001",
            Category = "Grid / BESS",
            DisplayName = "Backup Diesel Oil Pressure Sensor",
            DefaultHealthPct = 98.0,
            ExpectedLifespanDays = 280,
            Unit = "bar",
            Thresholds = SensorThresholdSpec.Lower(DieselOilPressureWarningBar, DieselOilPressureCriticalBar),
            StrainDescription = "Backup Diesel Lube Oil Gallery Pressure Transducer (~9 mo service life)",
            RecommendedServiceIntervalDays = 180,
            ComponentKey = "diesel-gen",
            ControllerModuleId = PlantControllerIds.GenRtuAux,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 820,
            JitterLatencyMs = 90,
            NumericFormat = "F2",
            DisplayUnitSuffix = " bar",
            ReadValue = static (_, ctx) => ctx.SubTel.DieselOilPressureBar,
            EvaluateStatus = static (_, ctx, oilBar) =>
            {
                if (ctx.SubTel.DieselRunState != 1)
                {
                    return new SensorEvaluationResult(SensorThresholdSeverity.ONLINE, "IDLE");
                }

                var sev = oilBar <= DieselOilPressureCriticalBar
                    ? SensorThresholdSeverity.CRITICAL
                    : (oilBar <= DieselOilPressureWarningBar ? SensorThresholdSeverity.WARNING : SensorThresholdSeverity.ONLINE);
                return new SensorEvaluationResult(sev, SensorDescriptor<PlantBessGridState, PlantSensorContext>.FormatDefaultStatusLabel(sev));
            }
        },

        new()
        {
            Key = PlantSensorIds.GenDslRun,
            HostEntityId = "GEN-001",
            Category = "Grid / BESS",
            DisplayName = "Backup Diesel Run Status Contact",
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 365,
            IsCriticalControlSensor = true,
            Unit = "STATE",
            Thresholds = SensorThresholdSpec.Discrete,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(99.0, 99.0),
            StrainDescription = "Backup Diesel Auxiliary Run Contact (1 = Running, 0 = Off) (~12 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "diesel-gen",
            ControllerModuleId = PlantControllerIds.GenRtuAux,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 780,
            JitterLatencyMs = 80,
            ReadValue = static (_, ctx) => ctx.SubTel.DieselRunState,
            EvaluateStatus = static (plant, ctx, _) =>
            {
                var sev = plant.DieselFailedToStartLocked ? SensorThresholdSeverity.CRITICAL : SensorThresholdSeverity.ONLINE;
                string lbl = ctx.SubTel.DieselRunState == 1
                    ? "RUN (1)"
                    : (plant.DieselFailedToStartLocked ? "LOCKED (0)" : "OFF (0)");
                string valDisp = ctx.SubTel.DieselRunState == 1 ? "1 (RUN)" : "0 (OFF)";
                return new SensorEvaluationResult(sev, lbl, ValueDisplayOverride: valDisp);
            }
        },

        new()
        {
            Key = PlantSensorIds.GenDslHrs,
            HostEntityId = "GEN-001",
            Category = "Grid / BESS",
            DisplayName = "Backup Diesel Runtime Counter",
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 365,
            Unit = "hr",
            Thresholds = SensorThresholdSpec.None,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(999999.0, 999999.0),
            StrainDescription = "Backup Diesel Engine Cumulative Hour Meter (~12 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "diesel-gen",
            ControllerModuleId = PlantControllerIds.GenRtuAux,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 960,
            JitterLatencyMs = 100,
            NumericFormat = "F1",
            DisplayUnitSuffix = " hr",
            ReadValue = static (plant, _) => Math.Round(plant.DieselTotalRuntimeHours, 2),
            EvaluateStatus = static (_, _, _) => new SensorEvaluationResult(SensorThresholdSeverity.ONLINE, "LOGGED"),
            OemAlerts =
            [
                new("AUX-404", AlarmSeverity.CRITICAL, "Service Hr Limit", ">= 720.0 hr", "Backup diesel continuous service hour limit reached; automated shutdown complete")
            ]
        },

        new()
        {
            Key = PlantSensorIds.GenPwrKw,
            HostEntityId = "GEN-001",
            Category = "Electrical",
            DisplayName = "Backup Diesel Power Output Meter",
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 365,
            Unit = "kW",
            Thresholds = SensorThresholdSpec.Upper(1350.0, 1480.0),
            StrainDescription = "Generator Output Wattmeter Transducer (~12 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "diesel-gen",
            ControllerModuleId = PlantControllerIds.GenRtuAux,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 790,
            JitterLatencyMs = 85,
            NumericFormat = "F0",
            DisplayUnitSuffix = " kW",
            ReadValue = static (_, ctx) => ctx.SubTel.DieselActivePowerKw,
            EvaluateStatus = static (_, ctx, kw) =>
            {
                var sev = kw >= 1480.0
                    ? SensorThresholdSeverity.CRITICAL
                    : (kw >= 1350.0 ? SensorThresholdSeverity.WARNING : SensorThresholdSeverity.ONLINE);
                return new SensorEvaluationResult(
                    sev,
                    ctx.SubTel.DieselRunState == 1
                        ? SensorDescriptor<PlantBessGridState, PlantSensorContext>.FormatDefaultStatusLabel(sev)
                        : "STANDBY");
            }
        },

        new()
        {
            Key = PlantSensorIds.GenStatTemp,
            HostEntityId = "GEN-001",
            Category = "Electrical",
            DisplayName = "Backup Diesel Stator Winding Temperature RTD",
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 300,
            Unit = "°C",
            Thresholds = SensorThresholdSpec.Upper(110.0, 128.0),
            StrainDescription = "Alternator Stator Slot Pt100 RTD (~10 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "diesel-gen",
            ControllerModuleId = PlantControllerIds.GenRtuAux,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 830,
            JitterLatencyMs = 90,
            NumericFormat = "F1",
            DisplayUnitSuffix = " °C",
            ReadValue = static (_, ctx) => ctx.SubTel.DieselStatorWindingTempC
        },

        new()
        {
            Key = PlantSensorIds.GenPadVib,
            HostEntityId = "GEN-001",
            Category = "Mechanical",
            DisplayName = "Backup Diesel Pad Vibration Sensor",
            DefaultHealthPct = 97.5,
            ExpectedLifespanDays = 190,
            HighMechanicalStrain = true,
            Unit = "mm/s",
            Thresholds = SensorThresholdSpec.Upper(4.5, 7.5),
            StrainDescription = "Generator Skid Triaxial Piezo Accelerometer (~6 mo service life)",
            RecommendedServiceIntervalDays = 180,
            ComponentKey = "diesel-gen",
            ControllerModuleId = PlantControllerIds.GenRtuAux,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 810,
            JitterLatencyMs = 90,
            NumericFormat = "F2",
            DisplayUnitSuffix = " mm/s",
            ReadValue = static (_, ctx) => ctx.SubTel.DieselPadVibrationMms,
            EvaluateStatus = static (_, ctx, vib) =>
            {
                var sev = vib >= 7.5
                    ? SensorThresholdSeverity.CRITICAL
                    : (vib >= 4.5 ? SensorThresholdSeverity.WARNING : SensorThresholdSeverity.ONLINE);
                return new SensorEvaluationResult(
                    sev,
                    ctx.SubTel.DieselRunState == 1
                        ? SensorDescriptor<PlantBessGridState, PlantSensorContext>.FormatDefaultStatusLabel(sev)
                        : "IDLE");
            }
        },

        new()
        {
            Key = PlantSensorIds.GenOilTemp,
            HostEntityId = "GEN-001",
            Category = "Mechanical",
            DisplayName = "Backup Diesel Lubricating Oil Temperature RTD",
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 280,
            Unit = "°C",
            Thresholds = SensorThresholdSpec.Upper(102.0, 115.0),
            StrainDescription = "Crankcase Lube-Oil Immersion RTD (~9 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "diesel-gen",
            ControllerModuleId = PlantControllerIds.GenRtuAux,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 835,
            JitterLatencyMs = 90,
            NumericFormat = "F1",
            DisplayUnitSuffix = " °C",
            ReadValue = static (_, ctx) => ctx.SubTel.DieselLubeOilTempC
        },

        new()
        {
            Key = PlantSensorIds.GenFuelFlow,
            HostEntityId = "GEN-001",
            Category = "Grid / BESS",
            DisplayName = "Backup Diesel Fuel Flow Sensor",
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 260,
            Unit = "gal/h",
            Thresholds = SensorThresholdSpec.Upper(60.0, 80.0),
            StrainDescription = "Fuel Supply Positive-Displacement Flowmeter (~8-9 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "diesel-gen",
            ControllerModuleId = PlantControllerIds.GenRtuAux,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 850,
            JitterLatencyMs = 95,
            NumericFormat = "F1",
            DisplayUnitSuffix = " gal/h",
            ReadValue = static (_, ctx) => ctx.SubTel.DieselFuelFlowRateGph,
            EvaluateStatus = static (_, ctx, gph) =>
            {
                var sev = gph >= 80.0
                    ? SensorThresholdSeverity.CRITICAL
                    : (gph >= 60.0 ? SensorThresholdSeverity.WARNING : SensorThresholdSeverity.ONLINE);
                return new SensorEvaluationResult(
                    sev,
                    ctx.SubTel.DieselRunState == 1
                        ? SensorDescriptor<PlantBessGridState, PlantSensorContext>.FormatDefaultStatusLabel(sev)
                        : "IDLE");
            }
        },

        new()
        {
            Key = PlantSensorIds.GenEngRpm,
            HostEntityId = "GEN-001",
            Category = "Mechanical",
            DisplayName = "Backup Diesel Engine Speed Tachometer",
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 300,
            IsCriticalControlSensor = true,
            Unit = "RPM",
            Thresholds = SensorThresholdSpec.Upper(1890.0, 1980.0),
            StrainDescription = "Flywheel Magnetic Pickup Speed Sensor (~10 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "diesel-gen",
            ControllerModuleId = PlantControllerIds.GenRtuAux,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 775,
            JitterLatencyMs = 80,
            NumericFormat = "F0",
            DisplayUnitSuffix = " RPM",
            ReadValue = static (_, ctx) => ctx.SubTel.DieselRpm,
            EvaluateStatus = static (_, ctx, rpm) =>
            {
                var sev = rpm >= 1980.0
                    ? SensorThresholdSeverity.CRITICAL
                    : (rpm >= 1890.0 ? SensorThresholdSeverity.WARNING : SensorThresholdSeverity.ONLINE);
                return new SensorEvaluationResult(sev, ctx.SubTel.DieselRunState == 1 ? "SYNC" : "STOPPED");
            }
        },

        // Strict BL-116 gameplay invariant: GEN-001-BATT-V intentionally has ZERO predefined OEM alerts
        // (idle decay stays silent unless the operator configures a custom USR-* threshold or tests GEN-001).
        new()
        {
            Key = PlantSensorIds.GenBattV,
            HostEntityId = "GEN-001",
            Category = "Electrical",
            DisplayName = "Backup Diesel Starting Battery Voltage Sensor",
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 340,
            Unit = "V DC",
            Thresholds = SensorThresholdSpec.Lower(DieselStarterBatteryWarningV, DispatchPricingPolicy.DieselStarterBatteryMinCrankV),
            StrainDescription = "24 V Lead-Acid Starting Battery Bus Voltmeter (~11 mo service life; no OEM low-voltage alarm)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "diesel-gen",
            ControllerModuleId = PlantControllerIds.GenRtuAux,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 860,
            JitterLatencyMs = 90,
            NumericFormat = "F2",
            DisplayUnitSuffix = " V DC",
            ReadValue = static (plant, _) => ResolveDieselStarterBatteryV(plant),
            EvaluateStatus = static (_, _, battV) =>
            {
                var sev = battV <= DispatchPricingPolicy.DieselStarterBatteryMinCrankV
                    ? SensorThresholdSeverity.CRITICAL
                    : (battV <= DieselStarterBatteryWarningV ? SensorThresholdSeverity.WARNING : SensorThresholdSeverity.ONLINE);
                return new SensorEvaluationResult(
                    sev,
                    sev == SensorThresholdSeverity.CRITICAL
                        ? "LOW CRANK V"
                        : SensorDescriptor<PlantBessGridState, PlantSensorContext>.FormatDefaultStatusLabel(sev));
            }
        },

        new()
        {
            Key = PlantSensorIds.SubPtpClk,
            HostEntityId = "SUB-001",
            Category = "Grid / BESS",
            DisplayName = "Substation GPS PTP Time Offset Monitor",
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 365,
            Unit = "ns",
            Thresholds = SensorThresholdSpec.Upper(500.0, 2000.0),
            StrainDescription = "IEEE 1588 PTP Grandmaster Synchrophasor Offset Monitor (~12 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "station-aux",
            ControllerModuleId = PlantControllerIds.SubRtuAux,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 640,
            JitterLatencyMs = 85,
            NumericFormat = "F0",
            DisplayUnitSuffix = " ns",
            ReadValue = static (_, ctx) => ctx.SubTel.PtpSyncOffsetNs,
            EvaluateStatus = static (_, _, ns) =>
            {
                var sev = ns >= 2000.0
                    ? SensorThresholdSeverity.CRITICAL
                    : (ns >= 500.0 ? SensorThresholdSeverity.WARNING : SensorThresholdSeverity.ONLINE);
                return new SensorEvaluationResult(sev, sev == SensorThresholdSeverity.ONLINE ? "LOCKED" : "DRIFT");
            }
        },

        // --- HV SWITCHYARD & BESS PHYSICAL SECURITY CONTACTS, THERMAL/MOTION CAMERAS & LATERAL OT-IDS ---
        new()
        {
            Key = PlantSensorIds.SubDoorPacs,
            HostEntityId = "SUB-001",
            Category = "Security",
            DisplayName = "Substation Control House Door Contact",
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 340,
            Unit = "STATE",
            Thresholds = SensorThresholdSpec.Discrete,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(1.0, 2.0),
            StrainDescription = "Control-House Entry Door Magnetic Contact (Central Ridge, 650m, 620m) (~11 mo service life)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "substation-security",
            ControllerModuleId = PlantControllerIds.SubRtuAux,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 145,
            JitterLatencyMs = 25,
            ReadValue = static (_, ctx) => SecuritySensorStatusMapper.Map(ctx.SubTel.SubstationSecurityStatus).Numeric,
            EvaluateStatus = static (_, ctx, _) => EvaluateSecurityContact(ctx.SubTel.SubstationSecurityStatus),
            OemAlerts =
            [
                new("SEC-206", AlarmSeverity.WARNING, "Door Held Open", "= 1", "Substation control house door left unlatched or held open"),
                new("SEC-406", AlarmSeverity.CRITICAL, "Forced / Tamper", "= 2", "Substation control house door forced or relay cabinet tamper")
            ]
        },

        new()
        {
            Key = PlantSensorIds.SubThrmCam,
            HostEntityId = "SUB-001",
            Category = "Safety",
            DisplayName = "HV Switchyard Radiometric Thermal Probe",
            DefaultHealthPct = 98.0,
            ExpectedLifespanDays = 260,
            Unit = "°C",
            Thresholds = SensorThresholdSpec.Upper(78.0, 95.0),
            StrainDescription = "Radiometric Exterior Thermal Hotspot Camera (Central Ridge, 650m, 620m)",
            RecommendedServiceIntervalDays = 180,
            ComponentKey = "substation-security",
            ControllerModuleId = PlantControllerIds.SubRtuAux,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 420,
            JitterLatencyMs = 65,
            NumericFormat = "F1",
            DisplayUnitSuffix = " °C",
            ReadValue = static (_, ctx) => ctx.SubTel.SubstationThermalCamMaxTempC,
            EvaluateStatus = static (_, _, tempC) =>
            {
                var sev = tempC >= 95.0
                    ? SensorThresholdSeverity.CRITICAL
                    : (tempC >= 78.0 ? SensorThresholdSeverity.WARNING : SensorThresholdSeverity.ONLINE);
                string lbl = sev == SensorThresholdSeverity.CRITICAL
                    ? "HOT SPOT CRIT"
                    : (sev == SensorThresholdSeverity.WARNING ? "HOT SPOT" : "ONLINE");
                return new SensorEvaluationResult(sev, lbl);
            },
            OemAlerts =
            [
                new("THRM-201", AlarmSeverity.WARNING, "Switchyard Hot-Spot", ">= 78.0 °C", "HV switchyard thermal camera detected exterior transformer/busbar hot-spot"),
                new("THRM-401", AlarmSeverity.CRITICAL, "Switchyard Thermal", ">= 95.0 °C", "HV switchyard thermal camera detected critical exterior thermal excursion")
            ]
        },

        new()
        {
            Key = PlantSensorIds.SubMotCam,
            HostEntityId = "SUB-001",
            Category = "Security",
            DisplayName = "HV Switchyard Perimeter Motion Detector",
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 270,
            Unit = "STATE",
            Thresholds = SensorThresholdSpec.Discrete,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(1.0, 2.0),
            StrainDescription = "Optical Perimeter Intrusion Motion Detector (Central Ridge, 650m, 620m)",
            RecommendedServiceIntervalDays = 180,
            ComponentKey = "substation-security",
            ControllerModuleId = PlantControllerIds.SubRtuAux,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 380,
            JitterLatencyMs = 55,
            ReadValue = static (_, ctx) => SecuritySensorStatusMapper.Map(ctx.SubTel.SubstationThermalCamStatus).Numeric,
            EvaluateStatus = static (_, ctx, _) => EvaluateSecurityContact(ctx.SubTel.SubstationThermalCamStatus),
            OemAlerts =
            [
                new("SEC-211", AlarmSeverity.WARNING, "Yard Motion", "= 1", "HV switchyard perimeter motion detector detected movement"),
                new("SEC-411", AlarmSeverity.CRITICAL, "HV Yard Intrusion", "= 2", "HV switchyard perimeter motion detector confirmed unauthorized person in energized yard")
            ]
        },

        new()
        {
            Key = PlantSensorIds.BesCabTmpr,
            HostEntityId = "BES-001",
            Category = "Security",
            DisplayName = "BESS Enclosure Door Tamper Switch",
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 310,
            Unit = "STATE",
            Thresholds = SensorThresholdSpec.Discrete,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(1.0, 2.0),
            StrainDescription = "Container Door Tamper Microswitch (Central-East, 820m, 620m) (~10 mo service life)",
            RecommendedServiceIntervalDays = 180,
            ComponentKey = "bess-security",
            ControllerModuleId = PlantControllerIds.BesRtuSafe,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 165,
            JitterLatencyMs = 28,
            ReadValue = static (_, ctx) => SecuritySensorStatusMapper.Map(ctx.SubTel.BessSecurityStatus).Numeric,
            EvaluateStatus = static (_, ctx, _) => EvaluateSecurityContact(ctx.SubTel.BessSecurityStatus),
            OemAlerts =
            [
                new("SEC-207", AlarmSeverity.WARNING, "Cabinet Held Open", "= 1", "BESS enclosure door or inverter panel left unlatched"),
                new("SEC-407", AlarmSeverity.CRITICAL, "Cabinet Tamper", "= 2", "BESS enclosure door forced or PCS cabinet tamper switch tripped")
            ]
        },

        new()
        {
            Key = PlantSensorIds.BesThrmCam,
            HostEntityId = "BES-001",
            Category = "Safety",
            DisplayName = "BESS Yard Radiometric Thermal Probe",
            DefaultHealthPct = 98.0,
            ExpectedLifespanDays = 260,
            Unit = "°C",
            Thresholds = SensorThresholdSpec.Upper(50.0, 68.0),
            StrainDescription = "Radiometric Exterior BESS Thermal Hotspot Camera (Central-East, 820m, 620m)",
            RecommendedServiceIntervalDays = 180,
            ComponentKey = "bess-security",
            ControllerModuleId = PlantControllerIds.BesRtuSafe,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 440,
            JitterLatencyMs = 70,
            NumericFormat = "F1",
            DisplayUnitSuffix = " °C",
            ReadValue = static (_, ctx) => ctx.SubTel.BessThermalCamMaxTempC,
            EvaluateStatus = static (_, _, tempC) =>
            {
                var sev = tempC >= 68.0
                    ? SensorThresholdSeverity.CRITICAL
                    : (tempC >= 50.0 ? SensorThresholdSeverity.WARNING : SensorThresholdSeverity.ONLINE);
                string lbl = sev == SensorThresholdSeverity.CRITICAL
                    ? "HOT SPOT CRIT"
                    : (sev == SensorThresholdSeverity.WARNING ? "HOT SPOT" : "ONLINE");
                return new SensorEvaluationResult(sev, lbl);
            },
            OemAlerts =
            [
                new("THRM-202", AlarmSeverity.WARNING, "BESS Hot-Spot", ">= 50.0 °C", "BESS thermal camera detected exterior container or PCS cabinet hot-spot"),
                new("THRM-402", AlarmSeverity.CRITICAL, "BESS Thermal Crit", ">= 68.0 °C", "BESS thermal camera detected critical exterior thermal runaway excursion")
            ]
        },

        new()
        {
            Key = PlantSensorIds.BesMotCam,
            HostEntityId = "BES-001",
            Category = "Security",
            DisplayName = "BESS Yard Perimeter Motion Detector",
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 270,
            Unit = "STATE",
            Thresholds = SensorThresholdSpec.Discrete,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(1.0, 2.0),
            StrainDescription = "Optical Perimeter Intrusion Motion Detector (Central-East, 820m, 620m)",
            RecommendedServiceIntervalDays = 180,
            ComponentKey = "bess-security",
            ControllerModuleId = PlantControllerIds.BesRtuSafe,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 400,
            JitterLatencyMs = 60,
            ReadValue = static (_, ctx) => SecuritySensorStatusMapper.Map(ctx.SubTel.BessThermalCamStatus).Numeric,
            EvaluateStatus = static (_, ctx, _) => EvaluateSecurityContact(ctx.SubTel.BessThermalCamStatus),
            OemAlerts =
            [
                new("SEC-212", AlarmSeverity.WARNING, "Yard Motion", "= 1", "BESS yard perimeter motion detector detected movement"),
                new("SEC-412", AlarmSeverity.CRITICAL, "BESS Intrusion", "= 2", "BESS yard perimeter motion detector confirmed unauthorized person at battery containers")
            ]
        },

        new()
        {
            Key = PlantSensorIds.SubOtIds,
            HostEntityId = "SUB-001",
            Category = "Security",
            DisplayName = "Substation OT-IDS Network Monitor",
            DefaultHealthPct = 99.5,
            ExpectedLifespanDays = 365,
            Unit = "STATE",
            Thresholds = SensorThresholdSpec.Discrete,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(1.0, 2.0),
            StrainDescription = "Passive Lateral Modbus/IEC-61850 Intrusion Sensor (Central Ridge, 650m, 620m)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "ot-cybersecurity",
            ControllerModuleId = PlantControllerIds.SubIdsGw,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 95,
            JitterLatencyMs = 18,
            ReadValue = static (_, ctx) => SecuritySensorStatusMapper.Map(ctx.SubTel.SubstationOtIdsStatus).Numeric,
            EvaluateStatus = static (_, ctx, _) => EvaluateSecurityContact(ctx.SubTel.SubstationOtIdsStatus),
            OemAlerts =
            [
                new("CYB-202", AlarmSeverity.WARNING, "Lateral Scan", "= 1", "Substation OT-IDS TAP detected unauthorized lateral Modbus/IEC-61850 probe"),
                new("CYB-402", AlarmSeverity.CRITICAL, "Relay Hack Attempt", "= 2", "Substation OT-IDS TAP blocked unauthorized remote breaker/IED command injection")
            ]
        },

        new()
        {
            Key = PlantSensorIds.BesOtIds,
            HostEntityId = "BES-001",
            Category = "Security",
            DisplayName = "BESS VLAN Lateral OT-IDS Monitor",
            DefaultHealthPct = 99.5,
            ExpectedLifespanDays = 365,
            Unit = "STATE",
            Thresholds = SensorThresholdSpec.Discrete,
            CatalogThresholdsOverride = SensorThresholdSpec.Upper(1.0, 2.0),
            StrainDescription = "Passive Lateral BMS/PCS VLAN Intrusion Sensor (Central-East, 820m, 620m)",
            RecommendedServiceIntervalDays = 365,
            ComponentKey = "ot-cybersecurity",
            ControllerModuleId = PlantControllerIds.SubIdsGw,
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            BaseLatencyMs = 98,
            JitterLatencyMs = 18,
            ReadValue = static (_, ctx) => SecuritySensorStatusMapper.Map(ctx.SubTel.BessOtIdsStatus).Numeric,
            EvaluateStatus = static (_, ctx, _) => EvaluateSecurityContact(ctx.SubTel.BessOtIdsStatus),
            OemAlerts =
            [
                new("CYB-203", AlarmSeverity.WARNING, "Lateral Scan", "= 1", "BESS OT-IDS TAP detected anomalous lateral scan targeting BMS/PCS VLAN"),
                new("CYB-403", AlarmSeverity.CRITICAL, "PCS Hack Attempt", "= 2", "BESS OT-IDS TAP detected unauthorized PCS/BMS remote command injection")
            ]
        }
    ];

    /// <summary>
    /// All 12 strictly single-value templated sensors instantiated per commissioned BESS Rack (<c>BES-101..BES-1XX</c>).
    /// </summary>
    public static readonly SensorDescriptor<BessRackTelemetry, BessRackSensorContext>[] BessRackSensors =
    [
        new()
        {
            Key = BessRackSensorSuffix.Volt,
            Category = "Grid / BESS",
            ComponentKey = "bess-racks",
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 320,
            IsCriticalControlSensor = true,
            Unit = "V DC",
            Thresholds = SensorThresholdSpec.Upper(1450.0, 1500.0),
            StrainDescription = "Rack String Voltage Transducer (~10–11 mo service life)",
            RecommendedServiceIntervalDays = 365,
            NumericFormat = "F1",
            DisplayUnitSuffix = " V DC",
            ResolveSensorId = static (_, ctx) => $"{ctx.RackId}-{BessRackSensorSuffix.Volt}",
            ResolveHostEntityId = static (_, ctx) => ctx.RackId,
            ResolveControllerModuleId = static (_, ctx) => ctx.ControllerModuleId,
            ResolveDisplayName = static (_, ctx) => $"BESS Rack {ctx.RackLabel} Voltage Sensor",
            ResolveLatency = static (_, ctx) => (ctx.BaseRackMs, ctx.RackJitter),
            ReadValue = static (rack, _) => rack.RackVoltageV
        },

        new()
        {
            Key = BessRackSensorSuffix.Temp,
            Category = "Grid / BESS",
            ComponentKey = "bess-racks",
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 300,
            IsCriticalControlSensor = true,
            Unit = "°C",
            Thresholds = SensorThresholdSpec.Upper(BessRackTempWarningC, BessRackTempCriticalC),
            StrainDescription = "LFP Rack Cell Stack RTD Array (~10 mo service life)",
            RecommendedServiceIntervalDays = 365,
            NumericFormat = "F1",
            DisplayUnitSuffix = " °C",
            ResolveSensorId = static (_, ctx) => $"{ctx.RackId}-{BessRackSensorSuffix.Temp}",
            ResolveHostEntityId = static (_, ctx) => ctx.RackId,
            ResolveControllerModuleId = static (_, ctx) => ctx.ControllerModuleId,
            ResolveDisplayName = static (_, ctx) => $"BESS Rack {ctx.RackLabel} Temperature RTD",
            ResolveLatency = static (_, ctx) => (ctx.BaseRackMs + 4, ctx.RackJitter),
            ReadValue = static (rack, _) => rack.RackTempC
        },

        new()
        {
            Key = BessRackSensorSuffix.Stored,
            Category = "Grid / BESS",
            ComponentKey = "bess-racks",
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 365,
            Unit = "kWh",
            Thresholds = SensorThresholdSpec.None,
            CatalogThresholdsOverride = SensorThresholdSpec.Lower(400.0, 200.0),
            StrainDescription = "Rack Coulomb-Counted Stored Energy Integrator (~12 mo service life)",
            RecommendedServiceIntervalDays = 365,
            NumericFormat = "N0",
            DisplayUnitSuffix = " kWh",
            ResolveSensorId = static (_, ctx) => $"{ctx.RackId}-{BessRackSensorSuffix.Stored}",
            ResolveHostEntityId = static (_, ctx) => ctx.RackId,
            ResolveControllerModuleId = static (_, ctx) => ctx.ControllerModuleId,
            ResolveDisplayName = static (_, ctx) => $"BESS Rack {ctx.RackLabel} Stored Energy Monitor",
            ResolveLatency = static (_, ctx) => (ctx.BaseRackMs + 8, ctx.RackJitter),
            ReadValue = static (rack, _) => rack.StoredEnergyKwh,
            EvaluateStatus = static (rack, _, _) => new SensorEvaluationResult(
                SensorThresholdSeverity.ONLINE,
                rack.IsEolIsolated ? "ISOLATED" : "ONLINE")
        },

        new()
        {
            Key = BessRackSensorSuffix.Cap,
            Category = "Grid / BESS",
            ComponentKey = "bess-racks",
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 365,
            Unit = "kWh",
            Thresholds = SensorThresholdSpec.Lower(3360.0, 3240.0),
            StrainDescription = "Rack Effective Capacity Fade Estimator (~12 mo service life)",
            RecommendedServiceIntervalDays = 365,
            NumericFormat = "N0",
            DisplayUnitSuffix = " kWh",
            ResolveSensorId = static (_, ctx) => $"{ctx.RackId}-{BessRackSensorSuffix.Cap}",
            ResolveHostEntityId = static (_, ctx) => ctx.RackId,
            ResolveControllerModuleId = static (_, ctx) => ctx.ControllerModuleId,
            ResolveDisplayName = static (_, ctx) => $"BESS Rack {ctx.RackLabel} Usable Capacity Monitor",
            ResolveLatency = static (_, ctx) => (ctx.BaseRackMs + 10, ctx.RackJitter),
            ReadValue = static (rack, _) => rack.EffectiveCapacityKwh,
            EvaluateStatus = static (rack, _, effCap) =>
            {
                var sev = effCap <= rack.NominalCapacityKwh * 0.82
                    ? SensorThresholdSeverity.CRITICAL
                    : (effCap <= rack.NominalCapacityKwh * 0.85 ? SensorThresholdSeverity.WARNING : SensorThresholdSeverity.ONLINE);
                return new SensorEvaluationResult(sev, SensorDescriptor<BessRackTelemetry, BessRackSensorContext>.FormatDefaultStatusLabel(sev));
            }
        },

        new()
        {
            Key = BessRackSensorSuffix.ChgA,
            Category = "Electrical",
            ComponentKey = "bess-racks",
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 310,
            Unit = "A",
            Thresholds = SensorThresholdSpec.Upper(1000.0, 1350.0),
            StrainDescription = "Rack Input Hall-Effect Charge Shunt (~10 mo service life)",
            RecommendedServiceIntervalDays = 365,
            NumericFormat = "F1",
            DisplayUnitSuffix = " A",
            ResolveSensorId = static (_, ctx) => $"{ctx.RackId}-{BessRackSensorSuffix.ChgA}",
            ResolveHostEntityId = static (_, ctx) => ctx.RackId,
            ResolveControllerModuleId = static (_, ctx) => ctx.ControllerModuleId,
            ResolveDisplayName = static (_, ctx) => $"BESS Rack {ctx.RackLabel} Charge Current Sensor",
            ResolveLatency = static (_, ctx) => (ctx.BaseRackMs + 12, ctx.RackJitter),
            ReadValue = static (rack, _) => rack.ChargeCurrentA,
            EvaluateStatus = static (_, _, val) => new SensorEvaluationResult(
                val >= 1350.0 ? SensorThresholdSeverity.CRITICAL
                    : (val >= 1000.0 ? SensorThresholdSeverity.WARNING : SensorThresholdSeverity.ONLINE),
                "ONLINE")
        },

        new()
        {
            Key = BessRackSensorSuffix.DisA,
            Category = "Electrical",
            ComponentKey = "bess-racks",
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            DefaultHealthPct = 98.5,
            ExpectedLifespanDays = 310,
            Unit = "A",
            Thresholds = SensorThresholdSpec.Upper(1000.0, 1350.0),
            StrainDescription = "Rack Output Hall-Effect Discharge Shunt (~10 mo service life)",
            RecommendedServiceIntervalDays = 365,
            NumericFormat = "F1",
            DisplayUnitSuffix = " A",
            ResolveSensorId = static (_, ctx) => $"{ctx.RackId}-{BessRackSensorSuffix.DisA}",
            ResolveHostEntityId = static (_, ctx) => ctx.RackId,
            ResolveControllerModuleId = static (_, ctx) => ctx.ControllerModuleId,
            ResolveDisplayName = static (_, ctx) => $"BESS Rack {ctx.RackLabel} Discharge Current Sensor",
            ResolveLatency = static (_, ctx) => (ctx.BaseRackMs + 14, ctx.RackJitter),
            ReadValue = static (rack, _) => rack.DischargeCurrentA,
            EvaluateStatus = static (_, _, val) => new SensorEvaluationResult(
                val >= 1350.0 ? SensorThresholdSeverity.CRITICAL
                    : (val >= 1000.0 ? SensorThresholdSeverity.WARNING : SensorThresholdSeverity.ONLINE),
                "ONLINE")
        },

        new()
        {
            Key = BessRackSensorSuffix.InvTmp,
            Category = "Electrical",
            ComponentKey = "bess-racks",
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            DefaultHealthPct = 98.0,
            ExpectedLifespanDays = 270,
            IsCriticalControlSensor = true,
            Unit = "°C",
            Thresholds = SensorThresholdSpec.Upper(72.0, 88.0),
            StrainDescription = "Integrated Rack DC/AC Inverter IGBT Heatsink RTD (~9 mo service life)",
            RecommendedServiceIntervalDays = 180,
            NumericFormat = "F1",
            DisplayUnitSuffix = " °C",
            ResolveSensorId = static (_, ctx) => $"{ctx.RackId}-{BessRackSensorSuffix.InvTmp}",
            ResolveHostEntityId = static (_, ctx) => ctx.RackId,
            ResolveControllerModuleId = static (_, ctx) => ctx.ControllerModuleId,
            ResolveDisplayName = static (_, ctx) => $"BESS Rack {ctx.RackLabel} DC/AC Converter RTD",
            ResolveLatency = static (_, ctx) => (ctx.BaseRackMs + 16, ctx.RackJitter),
            ReadValue = static (rack, _) => rack.DcAcInverterTempC
        },

        new()
        {
            Key = BessRackSensorSuffix.ChgrTmp,
            Category = "Electrical",
            ComponentKey = "bess-racks",
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            DefaultHealthPct = 98.0,
            ExpectedLifespanDays = 270,
            IsCriticalControlSensor = true,
            Unit = "°C",
            Thresholds = SensorThresholdSpec.Upper(70.0, 86.0),
            StrainDescription = "Integrated Rack AC/DC Rectifier Heatsink RTD (~9 mo service life)",
            RecommendedServiceIntervalDays = 180,
            NumericFormat = "F1",
            DisplayUnitSuffix = " °C",
            ResolveSensorId = static (_, ctx) => $"{ctx.RackId}-{BessRackSensorSuffix.ChgrTmp}",
            ResolveHostEntityId = static (_, ctx) => ctx.RackId,
            ResolveControllerModuleId = static (_, ctx) => ctx.ControllerModuleId,
            ResolveDisplayName = static (_, ctx) => $"BESS Rack {ctx.RackLabel} AC/DC Charge Controller RTD",
            ResolveLatency = static (_, ctx) => (ctx.BaseRackMs + 18, ctx.RackJitter),
            ReadValue = static (rack, _) => rack.AcDcChargerTempC
        },

        new()
        {
            Key = BessRackSensorSuffix.CellHlth,
            Category = "Grid / BESS",
            ComponentKey = "bess-racks",
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            DefaultHealthPct = 99.0,
            ExpectedLifespanDays = 365,
            Unit = "%",
            Thresholds = SensorThresholdSpec.Lower(BessRackTelemetry.CellHealthWarningThresholdPct, 5.0),
            StrainDescription = "LFP Rack State-of-Health Impedance Estimator (~12 mo service life)",
            RecommendedServiceIntervalDays = 365,
            NumericFormat = "F1",
            DisplayUnitSuffix = "%",
            ResolveSensorId = static (_, ctx) => $"{ctx.RackId}-{BessRackSensorSuffix.CellHlth}",
            ResolveHostEntityId = static (_, ctx) => ctx.RackId,
            ResolveControllerModuleId = static (_, ctx) => ctx.ControllerModuleId,
            ResolveDisplayName = static (_, ctx) => $"BESS Rack {ctx.RackLabel} Cell Health Monitor",
            ResolveLatency = static (_, ctx) => (ctx.BaseRackMs + 20, ctx.RackJitter),
            ReadValue = static (rack, _) => rack.CellHealthPct,
            EvaluateStatus = static (rack, _, hlth) =>
            {
                var sev = rack.IsEolIsolated || hlth <= 5.0
                    ? SensorThresholdSeverity.CRITICAL
                    : (hlth <= BessRackTelemetry.CellHealthWarningThresholdPct
                        ? SensorThresholdSeverity.WARNING
                        : SensorThresholdSeverity.ONLINE);
                return new SensorEvaluationResult(
                    sev,
                    rack.IsEolIsolated
                        ? "EOL ISOLATED"
                        : SensorDescriptor<BessRackTelemetry, BessRackSensorContext>.FormatDefaultStatusLabel(sev));
            },
            OemAlerts =
            [
                new("BESS-208", AlarmSeverity.WARNING, "Cell Health Low", "<= 20.0%", "BESS rack LFP cell health degraded to <= 20%. Usable capacity reduced."),
                new("BESS-408", AlarmSeverity.CRITICAL, "Cell End-of-Life", "<= 0.0%", "BESS rack LFP cells reached End-of-Life. Rack auto-isolated offline.")
            ]
        },

        new()
        {
            Key = BessRackSensorSuffix.CellDv,
            Category = "Grid / BESS",
            ComponentKey = "bess-racks",
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            DefaultHealthPct = 98.0,
            ExpectedLifespanDays = 290,
            Unit = "mV",
            Thresholds = SensorThresholdSpec.Upper(45.0, 80.0),
            StrainDescription = "LFP Rack Cell-Balancing ΔV Monitor (~9–10 mo service life)",
            RecommendedServiceIntervalDays = 365,
            NumericFormat = "F1",
            DisplayUnitSuffix = " mV",
            ResolveSensorId = static (_, ctx) => $"{ctx.RackId}-{BessRackSensorSuffix.CellDv}",
            ResolveHostEntityId = static (_, ctx) => ctx.RackId,
            ResolveControllerModuleId = static (_, ctx) => ctx.ControllerModuleId,
            ResolveDisplayName = static (_, ctx) => $"BESS Rack {ctx.RackLabel} Cell Voltage Spread Monitor",
            ResolveLatency = static (_, ctx) => (ctx.BaseRackMs + 22, ctx.RackJitter),
            ReadValue = static (rack, _) => rack.DeltaCellMv
        },

        new()
        {
            Key = BessRackSensorSuffix.Cycles,
            Category = "Grid / BESS",
            ComponentKey = "bess-racks",
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            DefaultHealthPct = 99.5,
            ExpectedLifespanDays = 365,
            Unit = "cycles",
            Thresholds = SensorThresholdSpec.Upper(1600.0, 1950.0),
            StrainDescription = "Non-Volatile Thermal-Weighted Charge Cycle Counter (~12 mo service life)",
            RecommendedServiceIntervalDays = 365,
            NumericFormat = "F0",
            DisplayUnitSuffix = " cycles",
            ResolveSensorId = static (_, ctx) => $"{ctx.RackId}-{BessRackSensorSuffix.Cycles}",
            ResolveHostEntityId = static (_, ctx) => ctx.RackId,
            ResolveControllerModuleId = static (_, ctx) => ctx.ControllerModuleId,
            ResolveDisplayName = static (_, ctx) => $"BESS Rack {ctx.RackLabel} Thermal Cycle Counter",
            ResolveLatency = static (_, ctx) => (ctx.BaseRackMs + 24, ctx.RackJitter),
            ReadValue = static (rack, _) => rack.EquivalentChargeCycles
        },

        new()
        {
            Key = BessRackSensorSuffix.CoolFlw,
            Category = "Safety",
            ComponentKey = "bess-racks",
            OwnerEngine = EngineId.PLANT_BESS_GRID,
            DefaultHealthPct = 98.0,
            ExpectedLifespanDays = 260,
            Unit = "%",
            Thresholds = SensorThresholdSpec.Lower(BessRackCoolantFlowWarningPct, BessRackCoolantFlowCriticalPct),
            StrainDescription = "Rack Cold-Plate Glycol Manifold Flow Sensor (~9 mo service life)",
            RecommendedServiceIntervalDays = 180,
            NumericFormat = "F0",
            DisplayUnitSuffix = "%",
            ResolveSensorId = static (_, ctx) => $"{ctx.RackId}-{BessRackSensorSuffix.CoolFlw}",
            ResolveHostEntityId = static (_, ctx) => ctx.RackId,
            ResolveControllerModuleId = static (_, ctx) => ctx.ControllerModuleId,
            ResolveDisplayName = static (_, ctx) => $"BESS Rack {ctx.RackLabel} Glycol Coolant Flow Sensor",
            ResolveLatency = static (_, ctx) => (ctx.BaseRackMs + 26, ctx.RackJitter),
            ReadValue = static (rack, _) => rack.CoolantFlowPct,
            EvaluateStatus = static (rack, ctx, flowPct) =>
            {
                if (rack.IsEolIsolated)
                {
                    return new SensorEvaluationResult(SensorThresholdSeverity.ONLINE, "ISOLATED");
                }
                if (ctx.IsBesLotoLocked)
                {
                    return new SensorEvaluationResult(SensorThresholdSeverity.ONLINE, "LOTO");
                }
                if (ctx.ThermalLoopMode == BessThermalLoopMode.IDLE_OFF && ctx.ThermalLoopState == BessThermalLoopState.OFF)
                {
                    return new SensorEvaluationResult(SensorThresholdSeverity.ONLINE, "OFF");
                }
                var sev = flowPct <= BessRackCoolantFlowCriticalPct
                    ? SensorThresholdSeverity.CRITICAL
                    : (flowPct <= BessRackCoolantFlowWarningPct
                        ? SensorThresholdSeverity.WARNING
                        : SensorThresholdSeverity.ONLINE);
                return new SensorEvaluationResult(sev, SensorDescriptor<BessRackTelemetry, BessRackSensorContext>.FormatDefaultStatusLabel(sev));
            }
        }
    ];

    private static readonly Dictionary<string, SensorDescriptorBase> SingletonById =
        PlantSingletonSensors.ToDictionary(static d => d.Key, static d => (SensorDescriptorBase)d, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, SensorDescriptorBase> RackBySuffix =
        BessRackSensors.ToDictionary(static d => d.Key, static d => (SensorDescriptorBase)d, StringComparer.OrdinalIgnoreCase);

    private static readonly SensorDescriptor<PlantBessGridState, PlantSensorContext> PoiDlrDescriptor =
        PlantSingletonSensors.Single(static d => d.Key == PlantSensorIds.SubPoiDlr);

    public static bool TryGetBySensorId(string sensorId, out SensorDescriptorBase? descriptor)
    {
        if (SingletonById.TryGetValue(sensorId, out descriptor))
        {
            return true;
        }

        if (sensorId.StartsWith("BES-1", StringComparison.OrdinalIgnoreCase))
        {
            int dashIdx = sensorId.IndexOf('-', 4);
            if (dashIdx > 4 && dashIdx < sensorId.Length - 1)
            {
                string suffix = sensorId[(dashIdx + 1)..];
                if (RackBySuffix.TryGetValue(suffix, out descriptor))
                {
                    return true;
                }
            }
        }

        descriptor = null;
        return false;
    }

    public static bool IsInstalledForContext(
        SensorDescriptor<PlantBessGridState, PlantSensorContext> descriptor,
        PlantSensorContext ctx)
    {
        if (string.Equals(descriptor.Key, PlantSensorIds.SubPoiDlr, StringComparison.OrdinalIgnoreCase))
        {
            return ctx.IsSubstationBuilt && ctx.HasPoiDlr;
        }
        if (string.Equals(descriptor.ControllerModuleId, PlantControllerIds.SubIdsGw, StringComparison.OrdinalIgnoreCase))
        {
            return string.Equals(descriptor.HostEntityId, "BES-001", StringComparison.OrdinalIgnoreCase)
                ? ctx.IsBessBuilt
                : ctx.IsSubstationBuilt;
        }
        return descriptor.HostEntityId switch
        {
            "SUB-001" => ctx.IsSubstationBuilt,
            "BES-001" => ctx.IsBessBuilt,
            "FDR-001" => ctx.IsFeederABuilt,
            "FDR-002" => ctx.IsFeederBBuilt,
            "GEN-001" => ctx.IsDieselBuilt,
            "UPS-001" => ctx.IsUpsBuilt,
            "ATS-001" => ctx.IsAtsBuilt,
            _ => true
        };
    }

    public static SensorHealthRecord[] CreateDefaultPlantHealthRecords(int startDay = 1)
    {
        var dummyPlant = new PlantBessGridState(
            SchemaVersion: "0.4.0",
            Tick: 0,
            PlantPosture: PlantPosture.NORMAL_AUTO_DISPATCH,
            AuxBusSource: AuxBusSource.GRID_STATION_SERVICE,
            BessPcsMode: BessPcsMode.IDLE,
            BessSocPct: 55.0,
            BessSohPct: 100.0,
            PoiExportMw: 0.0,
            SpotPriceUsdPerMwh: 45.0,
            CashBalanceUsd: 0.0,
            TickRevenueUsd: 0.0,
            TickOpexUsd: 0.0);
        var dummyCtx = new PlantSensorContext(
            SubTel: PlantBessSubstationTelemetry.Default,
            Tick: 0,
            HasPoiDlr: false,
            FeederAMw: 0.0,
            FeederBMw: 0.0,
            FeederAAsset: null,
            FeederBAsset: null,
            SysCapKwh: 0.0,
            SysStoredKwh: 0.0);

        var list = new List<SensorHealthRecord>(PlantSingletonSensors.Length);
        for (int i = 0; i < PlantSingletonSensors.Length; i++)
        {
            var desc = PlantSingletonSensors[i];
            if (desc.CheckInstalled(dummyPlant, dummyCtx))
            {
                list.Add(desc.CreateHealthRecord(dummyPlant, dummyCtx, startDay));
            }
        }
        return list.ToArray();
    }

    public static SensorHealthRecord CreatePoiDlrHealthRecord(int startDay = 1)
    {
        var dummyPlant = new PlantBessGridState(
            SchemaVersion: "0.4.0",
            Tick: 0,
            PlantPosture: PlantPosture.NORMAL_AUTO_DISPATCH,
            AuxBusSource: AuxBusSource.GRID_STATION_SERVICE,
            BessPcsMode: BessPcsMode.IDLE,
            BessSocPct: 55.0,
            BessSohPct: 100.0,
            PoiExportMw: 0.0,
            SpotPriceUsdPerMwh: 45.0,
            CashBalanceUsd: 0.0,
            TickRevenueUsd: 0.0,
            TickOpexUsd: 0.0);
        var dummyCtx = new PlantSensorContext(
            SubTel: PlantBessSubstationTelemetry.Default,
            Tick: 0,
            HasPoiDlr: true,
            FeederAMw: 0.0,
            FeederBMw: 0.0,
            FeederAAsset: null,
            FeederBAsset: null,
            SysCapKwh: 0.0,
            SysStoredKwh: 0.0);
        return PoiDlrDescriptor.CreateHealthRecord(dummyPlant, dummyCtx, startDay);
    }

    public static SensorHealthRecord[] CreateBessRackHealthRecords(string rackId, int startDay = 1)
    {
        var ctx = BessRackSensorContext.Create(rackId);
        var dummyRack = new BessRackTelemetry(ctx.RackId);
        var records = new SensorHealthRecord[BessRackSensors.Length];
        for (int i = 0; i < BessRackSensors.Length; i++)
        {
            records[i] = BessRackSensors[i].CreateHealthRecord(dummyRack, ctx, startDay);
        }
        return records;
    }
}
