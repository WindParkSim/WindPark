using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Presets;
using WindPark.Core.Rng;
using WindPark.Engines.TurbineSubsystems;
using Xunit;

namespace WindPark.Tests;

/// <summary>
/// Deterministic tests for BL-074: Battery-Backed Storm Yaw Survival during high-wind blackouts,
/// single-value TUR-XXX-YAW-BATT sensor &amp; YAW-205 low-reserve warning, aux bus recharge via
/// BESS/Diesel, broadside structural damage lockout (YAW-405) on unequipped/depleted units,
/// firewall stripping of internal battery health, and pw-yaw-nacelle-service recovery.
/// </summary>
public sealed class StormYawBackupBatteryTests
{
    [Fact]
    public async Task HighWindBlackout_EquippedBatteryProtectsAndDrainsToYaw205_WhileUnequippedStallsBroadsideWithYaw405()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 24.0);
        var megaModel = bundle.TurbineModels["mega-onshore-7p5mw"];     // HasYawBackupBattery = true
        var v52Model = bundle.TurbineModels["compact-starter-0p85mw"];  // HasYawBackupBattery = false

        var tBatt = baseWorld.TurbineFleet.Turbines[0] with
        {
            TurbineId = "TUR-001",
            ModelId = megaModel.ModelId,
            RatedPowerMw = megaModel.RatedPowerMw,
            YawBackupBatterySocPct = 55.0,
            YawBackupBatteryLastTestedDay = 10,
            Sensors = SensorCatalog.CreateDefaultTurbineSensors("TUR-001", megaModel.Archetype, 1, megaModel.EffectiveCapabilities).ToList()
        };
        var tNoBatt = baseWorld.TurbineFleet.Turbines[0] with
        {
            TurbineId = "TUR-002",
            ModelId = v52Model.ModelId,
            RatedPowerMw = v52Model.RatedPowerMw,
            Sensors = SensorCatalog.CreateDefaultTurbineSensors("TUR-002", v52Model.Archetype, 1, v52Model.EffectiveCapabilities).ToList()
        };

        var blackoutStormWorld = baseWorld with
        {
            WeatherSite = baseWorld.WeatherSite with
            {
                FreeStreamWindSpeedMps = 24.0,
                DayNumber = 10,
                TurbineWindSamples = new Dictionary<string, TurbineWindSample>(StringComparer.OrdinalIgnoreCase)
                {
                    ["TUR-001"] = new(24.0, 0.0, 0.25, 0.0),
                    ["TUR-002"] = new(24.0, 0.0, 0.25, 0.0)
                }
            },
            TurbineFleet = baseWorld.TurbineFleet with { Turbines = [tBatt, tNoBatt] },
            PlantBessGrid = baseWorld.PlantBessGrid with
            {
                UtilityBlackoutActive = true,
                AuxBusSource = AuxBusSource.DE_ENERGIZED
            },
            DomainInternal = baseWorld.SafeDomainInternal
                .WithTurbine("TUR-001", TurbineInternalState.Default with { YawBackupBatteryHealthPct = 82.0 })
                .WithTurbine("TUR-002", TurbineInternalState.Default)
        };

        var engine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);
        var res = await engine.ExecuteTickAsync(
            new EngineTickInput(1, 45, blackoutStormWorld, [], [], new DeterministicRng(74001UL, "engine-turbine-subsystems", 1)),
            CancellationToken.None);
        var afterStorm = res.StatePatch!(blackoutStormWorld);

        var uBatt = afterStorm.TurbineFleet.Turbines[0];
        var uNoBatt = afterStorm.TurbineFleet.Turbines[1];

        // Equipped battery drains below 35%, emits YAW-205, and AVOIDS broadside damage!
        Assert.InRange(uBatt.YawBackupBatterySocPct, 10.0, 35.0);
        Assert.False(uBatt.StormBroadsideDamageActive);
        Assert.Contains(res.EmittedEvents, e => e.AlarmCode == "YAW-205" && e.TargetEntityId == "TUR-001" && e.Metadata?["sensorId"] == "TUR-001-YAW-BATT");

        // Snapshot projects TUR-001-YAW-BATT and structurally omits internal YawBackupBatteryHealthPct at compile time
        var snap = ScadaSnapshotProjector.Project(afterStorm, res.EmittedEvents, []);
        Assert.Equal(82.0, afterStorm.SafeDomainInternal.GetTurbine("TUR-001").YawBackupBatteryHealthPct);
        Assert.DoesNotContain("yawBackupBatteryHealthPct", System.Text.Json.JsonSerializer.Serialize(snap), StringComparison.OrdinalIgnoreCase);
        var battSensor = ScadaSensorStatusBuilder.FindSensorById(snap, "TUR-001-YAW-BATT");
        Assert.NotNull(battSensor);
        Assert.Equal("TUR-001-PLC-YAWN", battSensor!.ControllerModuleId);

        // Unequipped compact starter stalls broadside (>35 deg), spikes tower vib, latches YAW-405!
        Assert.True(uNoBatt.StormBroadsideDamageActive);
        Assert.Equal(TurbineOperationalState.FAULT_TRIP, uNoBatt.OperationalState);
        Assert.True(Math.Abs(uNoBatt.SafeTelemetry.YawErrorDeg) > 35.0);
        Assert.True(uNoBatt.SafeTelemetry.TowerVibrationMmS >= 5.2);
        Assert.Contains(res.EmittedEvents, e => e.AlarmCode == "YAW-405" && e.TargetEntityId == "TUR-002" && e.Metadata?["sensorId"] == "TUR-002-YAW-ERR");

        // BL-135 Wave 1D split-brain regression guard: TUR-002-YAW-ERR must project the canonical engine YawErrorDeg (>35 deg)
        // with CRITICAL / ALIGN FAULT status matching the YAW-405 alarm.
        var yawErrSensor = ScadaSensorStatusBuilder.FindSensorById(snap, "TUR-002-YAW-ERR");
        Assert.NotNull(yawErrSensor);
        Assert.True(yawErrSensor!.CurrentNumericValue > 35.0);
        Assert.Equal(ScadaSensorHealthLevel.CRITICAL, yawErrSensor.HealthLevel);
        Assert.Equal("ALIGN FAULT", yawErrSensor.StatusLabel);

        // Restore station aux bus via Backup Diesel -> equipped yaw battery recharges automatically!
        var auxRestoredWorld = afterStorm with
        {
            PlantBessGrid = afterStorm.PlantBessGrid with { AuxBusSource = AuxBusSource.BACKUP_DIESEL_GENERATOR }
        };
        var rechargeOut = await engine.ExecuteTickAsync(
            new EngineTickInput(2, 30, auxRestoredWorld, [], [], new DeterministicRng(74002UL, "engine-turbine-subsystems", 2)),
            CancellationToken.None);
        var rechargedBatt = rechargeOut.StatePatch!(auxRestoredWorld).TurbineFleet.Turbines[0];
        Assert.True(rechargedBatt.YawBackupBatterySocPct > uBatt.YawBackupBatterySocPct + 15.0);

        // Completing pw-yaw-nacelle-service clears StormBroadsideDamageActive on TUR-002!
        var yawSvcEv = TestEventFactory.Create(
            EventId: "wo-yaw-svc-2",
            Tick: 3,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "TUR-002",
            EventType: "WORK_ORDER_COMPLETED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: "Yaw service complete",
            Metadata: new Dictionary<string, string>
            {
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.YAW_TOWER_NACELLE),
                ["workType"] = nameof(WorkOrderType.CORRECTIVE),
                ["templateId"] = "pw-yaw-nacelle-service"
            });
        var repairedOut = await engine.ExecuteTickAsync(
            new EngineTickInput(3, 10, auxRestoredWorld, [], [yawSvcEv], new DeterministicRng(74003UL, "engine-turbine-subsystems", 3)),
            CancellationToken.None);
        Assert.False(repairedOut.StatePatch!(auxRestoredWorld).TurbineFleet.Turbines[1].StormBroadsideDamageActive);
    }
}
