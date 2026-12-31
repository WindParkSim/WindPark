using WindPark.Contracts.Common;

namespace WindPark.Contracts.Domains;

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
    bool IsBesLotoLocked = false,
    BessRackSensorIds? PrecomputedSensorIds = null)
{
    public BessRackSensorIds SensorIds => PrecomputedSensorIds ?? BessRackSensorIds.For(RackId);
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
            IsBesLotoLocked: isBesLotoLocked,
            PrecomputedSensorIds: BessRackSensorIds.For(rid));
    }
}

public static partial class PlantAndBessSensorDescriptors
{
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
            ResolveSensorId = static (_, ctx) => ctx.SensorIds.Volt,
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
            ResolveSensorId = static (_, ctx) => ctx.SensorIds.Temp,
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
            ResolveSensorId = static (_, ctx) => ctx.SensorIds.Stored,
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
            ResolveSensorId = static (_, ctx) => ctx.SensorIds.Cap,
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
            ResolveSensorId = static (_, ctx) => ctx.SensorIds.ChgA,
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
            ResolveSensorId = static (_, ctx) => ctx.SensorIds.DisA,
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
            ResolveSensorId = static (_, ctx) => ctx.SensorIds.InvTmp,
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
            ResolveSensorId = static (_, ctx) => ctx.SensorIds.ChgrTmp,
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
            ResolveSensorId = static (_, ctx) => ctx.SensorIds.CellHlth,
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
            ResolveSensorId = static (_, ctx) => ctx.SensorIds.CellDv,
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
            ResolveSensorId = static (_, ctx) => ctx.SensorIds.Cycles,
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
            ResolveSensorId = static (_, ctx) => ctx.SensorIds.CoolFlw,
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

    private static readonly Dictionary<string, SensorDescriptorBase> RackBySuffix =
        BessRackSensors.ToDictionary(static d => d.Key, static d => (SensorDescriptorBase)d, StringComparer.OrdinalIgnoreCase);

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
