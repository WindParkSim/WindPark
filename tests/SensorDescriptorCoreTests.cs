using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using Xunit;

namespace WindPark.Tests;

/// <summary>
/// BL-135 Wave 1A unit tests validating the zero-allocation declarative SensorDescriptor contract,
/// threshold evaluation modes, dynamic installation gating, OEM alert generation, and single-pass
/// ScadaSensorStatusBuilder descriptor evaluator precedence.
/// </summary>
public sealed class SensorDescriptorCoreTests
{
    private readonly record struct SampleEntity(
        string Id,
        double TempC,
        double BrakePadMm,
        double BusPu,
        int DiscreteState,
        bool HasOptionalHardware);

    private readonly record struct SampleContext(long Tick);

    [Fact]
    public void SensorThresholdSpec_SupportsUpperLowerBandNoneAndDiscreteModes()
    {
        // Upper bound (inclusive)
        var upper = SensorThresholdSpec.Upper(warning: 75.0, critical: 90.0);
        Assert.False(upper.IsLowerBound);
        Assert.Equal(SensorThresholdSeverity.ONLINE, upper.Evaluate(74.9));
        Assert.Equal(SensorThresholdSeverity.WARNING, upper.Evaluate(75.0));
        Assert.Equal(SensorThresholdSeverity.CRITICAL, upper.Evaluate(90.0));

        // Lower bound (inclusive — e.g. BL-111 yaw brake pad depth <= 4.5 mm)
        var lower = SensorThresholdSpec.Lower(warning: 4.5, critical: 1.5);
        Assert.True(lower.IsLowerBound);
        Assert.Equal(SensorThresholdSeverity.ONLINE, lower.Evaluate(6.0));
        Assert.Equal(SensorThresholdSeverity.WARNING, lower.Evaluate(4.5));
        Assert.Equal(SensorThresholdSeverity.CRITICAL, lower.Evaluate(1.5));

        // Lower bound (exclusive — e.g. BES-001-SYS-SOC < 20% / < 10%)
        var lowerExcl = SensorThresholdSpec.Lower(warning: 20.0, critical: 10.0, exclusiveWarning: true, exclusiveCritical: true);
        Assert.Equal(SensorThresholdSeverity.ONLINE, lowerExcl.Evaluate(20.0));
        Assert.Equal(SensorThresholdSeverity.WARNING, lowerExcl.Evaluate(19.9));
        Assert.Equal(SensorThresholdSeverity.WARNING, lowerExcl.Evaluate(10.0));
        Assert.Equal(SensorThresholdSeverity.CRITICAL, lowerExcl.Evaluate(9.9));

        // Two-sided band (e.g. SUB-001-POI-KV: <= 0.90 || >= 1.10 CRIT, < 0.95 || > 1.05 WARN)
        var band = SensorThresholdSpec.Band(
            warningLow: 0.95,
            warningHigh: 1.05,
            criticalLow: 0.90,
            criticalHigh: 1.10,
            exclusiveWarning: true,
            exclusiveCritical: false);
        Assert.Equal(SensorThresholdSeverity.ONLINE, band.Evaluate(1.00));
        Assert.Equal(SensorThresholdSeverity.ONLINE, band.Evaluate(0.95));
        Assert.Equal(SensorThresholdSeverity.ONLINE, band.Evaluate(1.05));
        Assert.Equal(SensorThresholdSeverity.WARNING, band.Evaluate(0.94));
        Assert.Equal(SensorThresholdSeverity.WARNING, band.Evaluate(1.06));
        Assert.Equal(SensorThresholdSeverity.CRITICAL, band.Evaluate(0.90));
        Assert.Equal(SensorThresholdSeverity.CRITICAL, band.Evaluate(1.10));

        // None & Discrete default to ONLINE
        Assert.Equal(SensorThresholdSeverity.ONLINE, SensorThresholdSpec.None.Evaluate(999.0));
        Assert.Equal(SensorThresholdSeverity.ONLINE, SensorThresholdSpec.Discrete.Evaluate(2.0));
    }

    [Fact]
    public void DescriptorEvaluator_EnforcesIsInstalledGating_OemAlerts_AndOverlayPrecedence()
    {
        SensorDescriptor<SampleEntity, SampleContext>[] descriptors =
        [
            new()
            {
                Key = "TEMP",
                Category = "Mechanical",
                ComponentKey = "drivetrain",
                OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
                Unit = "°C",
                Thresholds = SensorThresholdSpec.Upper(72.0, 88.0),
                NumericFormat = "F1",
                DisplayUnitSuffix = " °C",
                BaseLatencyMs = 100,
                JitterLatencyMs = 10,
                DefaultSampleIntervalTicks = 5,
                ResolveSensorId = static (e, _) => $"{e.Id}-OIL-TEMP",
                ResolveHostEntityId = static (e, _) => e.Id,
                ResolveControllerModuleId = static (e, _) => $"{e.Id}-IO-DRVT",
                ResolveDisplayName = static (e, _) => $"Gearbox Oil Temp ({e.Id})",
                ReadValue = static (e, _) => e.TempC,
                OemAlerts =
                [
                    new SensorOemAlertSpec("GBX-204", AlarmSeverity.WARNING, ScadaEventEmitter.SensorOemTurbine.AltOemGbx204OilTempHigh, ">= 85.0 °C")
                ]
            },
            new()
            {
                Key = "OPT-BRK",
                Category = "Mechanical",
                ComponentKey = "yaw",
                OwnerEngine = EngineId.TURBINE_SUBSYSTEMS,
                Unit = "mm",
                Thresholds = SensorThresholdSpec.Lower(4.5, 1.0),
                NumericFormat = "F1",
                DisplayUnitSuffix = " mm",
                IsInstalled = static (e, _) => e.HasOptionalHardware,
                ResolveSensorId = static (e, _) => $"{e.Id}-YAW-BRK-DEP",
                ResolveHostEntityId = static (e, _) => e.Id,
                ResolveControllerModuleId = static (e, _) => $"{e.Id}-PLC-YAWN",
                ResolveDisplayName = static (e, _) => $"Yaw Brake Pad Depth ({e.Id})",
                ReadValue = static (e, _) => e.BrakePadMm
            },
            new()
            {
                Key = "DISCRETE",
                Category = "Electrical",
                ComponentKey = "station-aux",
                OwnerEngine = EngineId.PLANT_BESS_GRID,
                Unit = "state",
                Thresholds = SensorThresholdSpec.Discrete,
                HostEntityId = "SUB-001",
                ControllerModuleId = "SUB-001-RTU-AUX",
                DisplayName = "ATS Mode Switch",
                ReadValue = static (e, _) => e.DiscreteState,
                EvaluateStatus = static (e, _, v) => v >= 2.0
                    ? new SensorEvaluationResult(SensorThresholdSeverity.CRITICAL, "FAULT", ValueDisplayOverride: "FAULTED")
                    : new SensorEvaluationResult(SensorThresholdSeverity.ONLINE, "NORMAL", ValueDisplayOverride: "GRID PRIMARY")
            }
        ];

        var entityNoOpt = new SampleEntity("TUR-001", TempC: 76.5, BrakePadMm: 3.0, BusPu: 1.0, DiscreteState: 0, HasOptionalHardware: false);
        var ctx = new SampleContext(Tick: 42);

        // 1. CreateHealthRecord + OemAlerts + Sample cadence
        var hr = descriptors[0].CreateHealthRecord(entityNoOpt, ctx, startDay: 3);
        Assert.Equal("TUR-001-OIL-TEMP", hr.SensorId);
        Assert.Equal("TUR-001", hr.HostEntityId);
        Assert.Equal("TUR-001-IO-DRVT", hr.ControllerModuleId);
        Assert.Equal(72.0, hr.WarningThreshold);
        Assert.Equal(88.0, hr.CriticalThreshold);
        Assert.False(hr.ThresholdIsLowerBound);
        Assert.Equal(5, descriptors[0].DefaultSampleIntervalTicks);

        var oems = descriptors[0].BuildOemAlertDefinitions(hr.SensorId);
        Assert.Single(oems);
        Assert.Equal("TUR-001-OIL-TEMP::GBX-204", oems[0].MonitorKey);

        // 2. Evaluate with IsInstalled == false (only 2 of 3 emitted)
        var healthMap = new Dictionary<string, SensorHealthRecord>(StringComparer.OrdinalIgnoreCase)
        {
            [hr.SensorId] = hr
        };
        var sysHealth = new Dictionary<string, SupervisionHealthState>(StringComparer.OrdinalIgnoreCase);

        var items = new List<ScadaSensorStatusItem>();
        ScadaSensorStatusBuilder.EvaluateDescriptors(items, descriptors, entityNoOpt, ctx, ctx.Tick, healthMap, sysHealth);
        Assert.Equal(2, items.Count);
        Assert.Equal(ScadaSensorHealthLevel.WARNING, items[0].HealthLevel);
        Assert.Equal("WARNING", items[0].StatusLabel);
        Assert.Equal("76.5 °C", items[0].CurrentValueDisplay);
        Assert.Equal("GRID PRIMARY", items[1].CurrentValueDisplay);

        // 3. Tier-3 controller COMMS_LOSS cascades to child sensor without affecting sibling controller
        sysHealth["TUR-001-IO-DRVT"] = SupervisionHealthState.COMMS_LOSS;
        var commsItems = new List<ScadaSensorStatusItem>();
        ScadaSensorStatusBuilder.EvaluateDescriptors(commsItems, descriptors, entityNoOpt, ctx, ctx.Tick, healthMap, sysHealth);
        Assert.Equal(ScadaSensorHealthLevel.COMMS_LOSS, commsItems[0].HealthLevel);
        Assert.Equal("COMMS LOSS", commsItems[0].StatusLabel);
        Assert.Equal(0, commsItems[0].LatencyMs);
        Assert.Contains("COMMS LOSS", commsItems[0].CurrentValueDisplay);
        Assert.Equal(ScadaSensorHealthLevel.ONLINE, commsItems[1].HealthLevel);

        // 4. Reboot and HardwareFault take precedence over controller COMMS_LOSS
        healthMap[hr.SensorId] = hr with { RebootTicksRemaining = 2 };
        var rebootItems = new List<ScadaSensorStatusItem>();
        ScadaSensorStatusBuilder.EvaluateDescriptors(rebootItems, descriptors, entityNoOpt, ctx, ctx.Tick, healthMap, sysHealth);
        Assert.Equal(ScadaSensorHealthLevel.WARNING, rebootItems[0].HealthLevel);
        Assert.Equal("REBOOTING", rebootItems[0].StatusLabel);

        healthMap[hr.SensorId] = hr with { HardwareFaultActive = true };
        var hwItems = new List<ScadaSensorStatusItem>();
        ScadaSensorStatusBuilder.EvaluateDescriptors(hwItems, descriptors, entityNoOpt, ctx, ctx.Tick, healthMap, sysHealth);
        Assert.Equal(ScadaSensorHealthLevel.CRITICAL, hwItems[0].HealthLevel);
        Assert.Equal("HW FAULT", hwItems[0].StatusLabel);
    }
}
