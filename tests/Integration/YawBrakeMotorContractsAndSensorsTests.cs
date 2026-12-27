using System.Text.Json;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Presets;
using WindPark.Persistence;
using Xunit;

namespace WindPark.Tests.Integration;

/// <summary>
/// BL-111 Step 2A deterministic tests verifying 4-tier OT/SCADA registration of
/// {uid}-YAW-BRK-DEP (mm) and {uid}-YAW-MOT-TMP (°C), Format A naming, 1:1 OEM alerts,
/// PLC-YAWN COMMS_LOSS cascade, Chaos/internal Visibility Firewall omission,
/// California age-scaled initial pad depth, and non-ghost legacy save migration backfill.
/// </summary>
public sealed class YawBrakeMotorContractsAndSensorsTests
{
    [Theory]
    [InlineData("texas-high-plains")]
    [InlineData("virginia-atlantic-offshore")]
    public void YawBrakeAndMotorSensors_RegisterUnderPlcYawn_WithFormatANamingAndOneToOneOemAlerts(string mapId)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var unit = world.TurbineFleet.Turbines[0];
        string uid = unit.TurbineId;

        var snap = ScadaSnapshotProjector.Project(world, [], []);
        var brkDep = ScadaSensorStatusBuilder.FindSensorById(snap, $"{uid}-YAW-BRK-DEP");
        var motTmp = ScadaSensorStatusBuilder.FindSensorById(snap, $"{uid}-YAW-MOT-TMP");

        Assert.NotNull(brkDep);
        Assert.NotNull(motTmp);

        Assert.Equal(uid, brkDep!.HostEntityId);
        Assert.Equal("yaw", brkDep.ComponentKey);
        Assert.Equal($"{uid}-PLC-YAWN", brkDep.ControllerModuleId);
        Assert.Equal("mm", brkDep.Unit);
        Assert.Equal("Yaw Brake Caliper Pad Depth Gauge", brkDep.SensorName);
        Assert.DoesNotContain(uid, brkDep.SensorName, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(uid, motTmp!.HostEntityId);
        Assert.Equal("yaw", motTmp.ComponentKey);
        Assert.Equal($"{uid}-PLC-YAWN", motTmp.ControllerModuleId);
        Assert.Equal("°C", motTmp.Unit);
        Assert.Equal("Yaw Drive Motor Temperature RTD", motTmp.SensorName);
        Assert.DoesNotContain(uid, motTmp.SensorName, StringComparison.OrdinalIgnoreCase);

        var brkAlerts = SensorOemAlertCatalog.GetPredefinedAlertsForSensor($"{uid}-YAW-BRK-DEP");
        Assert.Equal(2, brkAlerts.Count);
        Assert.Contains(brkAlerts, static a => a.AlarmCode == "YAW-206" && a.Severity == AlarmSeverity.WARNING);
        Assert.Contains(brkAlerts, static a => a.AlarmCode == "YAW-406" && a.Severity == AlarmSeverity.CRITICAL);
        Assert.True(SensorOemAlertCatalog.CanSilence($"{uid}-YAW-BRK-DEP", "YAW-206"));
        Assert.True(SensorOemAlertCatalog.CanSilence($"{uid}-YAW-BRK-DEP", "YAW-406"));

        var motAlerts = SensorOemAlertCatalog.GetPredefinedAlertsForSensor($"{uid}-YAW-MOT-TMP");
        Assert.Equal(2, motAlerts.Count);
        Assert.Contains(motAlerts, static a => a.AlarmCode == "YAW-207" && a.Severity == AlarmSeverity.WARNING);
        Assert.Contains(motAlerts, static a => a.AlarmCode == "YAW-407" && a.Severity == AlarmSeverity.CRITICAL);
        Assert.True(SensorOemAlertCatalog.CanSilence($"{uid}-YAW-MOT-TMP", "YAW-207"));
        Assert.True(SensorOemAlertCatalog.CanSilence($"{uid}-YAW-MOT-TMP", "YAW-407"));
    }

    [Fact]
    public void PlcYawnCommsLoss_CascadesToBothNewYawSensors_AndFirewallOmitsInternalFields()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var uid = world.TurbineFleet.Turbines[0].TurbineId;

        world = world with
        {
            DomainInternal = world.SafeDomainInternal.WithTurbine(
                uid,
                TurbineInternalState.Default with { YawMotorWearPct = 42.5, YawBrakeDragMultiplier = 2.4 })
        };

        var faultRec = new SubsystemSupervisionRecord(
            ModuleId: $"{uid}-PLC-YAWN",
            OwnerEngine: EngineId.TURBINE_SUBSYSTEMS,
            CriticalityTier: CriticalityTier.TIER_2_SUBSYSTEM_SUPERVISED,
            HealthState: SupervisionHealthState.COMMS_LOSS,
            SimulatedLatencyTicks: 0,
            LastHeartbeatTick: 0,
            ConsecutiveFaultCount: 3,
            LastFaultSummary: "Test comms loss");

        var snap = ScadaSnapshotProjector.Project(world, [], [faultRec]);
        var brkDep = ScadaSensorStatusBuilder.FindSensorById(snap, $"{uid}-YAW-BRK-DEP");
        var motTmp = ScadaSensorStatusBuilder.FindSensorById(snap, $"{uid}-YAW-MOT-TMP");

        Assert.Equal(ScadaSensorHealthLevel.COMMS_LOSS, brkDep!.HealthLevel);
        Assert.Equal(ScadaSensorHealthLevel.COMMS_LOSS, motTmp!.HealthLevel);

        string json = JsonSerializer.Serialize(snap);
        Assert.DoesNotContain("yawMotorWearPct", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("yawBrakeDragMultiplier", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void InitialPadDepth_IsAgeScaledForCalifornia_AndFreshForTexas()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var caWorld = MapPresetLoader.CreateInitialWorld(MapPresetLoader.LoadMap(dataDir, "california-coastal-basin"));
        var txWorld = MapPresetLoader.CreateInitialWorld(MapPresetLoader.LoadMap(dataDir, "texas-high-plains"));

        Assert.All(caWorld.TurbineFleet.Turbines, static t =>
            Assert.InRange(t.SafeTelemetry.YawBrakePadDepthMm, 5.5, 11.5));
        Assert.All(txWorld.TurbineFleet.Turbines, static t =>
            Assert.InRange(t.SafeTelemetry.YawBrakePadDepthMm, 16.4, 18.0));
    }

    [Fact]
    public void LegacySaveMigration_PopulatesYawBrakeMotorDefaultsAndBackfillsOnlyTwoNewSensors()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "california-coastal-basin");
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var t0 = world.TurbineFleet.Turbines[0];

        // Simulate a legacy save missing YAW-BRK-DEP, YAW-MOT-TMP, new telemetry fields, and new internal fields.
        var strippedSensors = t0.Sensors!
            .Where(s => !s.SensorId.EndsWith("-YAW-BRK-DEP", StringComparison.OrdinalIgnoreCase)
                     && !s.SensorId.EndsWith("-YAW-MOT-TMP", StringComparison.OrdinalIgnoreCase))
            .ToList();
        int strippedCount = strippedSensors.Count;
        var legacyDoc = new SaveGameDocument(
            SchemaVersion: "0.5.0",
            SaveId: "slot-legacy",
            MapId: bundle.Map.MapId,
            SavedAtIso: "2026-01-01T00:00:00Z",
            MasterSeed: 111201UL,
            CurrentTick: 100,
            State: world with
            {
                WeatherSite = world.WeatherSite with { DayNumber = 12, AmbientTempC = 22.0 },
                TurbineFleet = world.TurbineFleet with { Turbines = [t0 with { Sensors = strippedSensors }] }
            },
            HistorianSummary: new SaveHistorianSummary(0, 0),
            MapTitle: bundle.Map.DisplayName,
            SimulatedMinutesPerTick: 1);

        string rawJson = SaveGameSerializer.Serialize(legacyDoc);
        var jsonNode = System.Text.Json.Nodes.JsonNode.Parse(rawJson)!;
        var turNode = jsonNode["state"]!["turbineFleet"]!["turbines"]![0]!.AsObject();
        var telNode = turNode["telemetry"]!.AsObject();
        telNode.Remove("yawBrakePadDepthMm");
        telNode.Remove("yawMotorTempC");
        telNode.Remove("yawBrakeLastServicedDay");
        var intMap = jsonNode["state"]!["domainInternal"]!["turbines"]!.AsObject();
        intMap.Remove(t0.TurbineId);

        var deserialized = SaveGameSerializer.Deserialize(jsonNode.ToJsonString())!;
        var migrated = SaveGameMigrator.MigrateToCurrent(deserialized);
        var mt0 = migrated.State.TurbineFleet.Turbines[0];
        var mint = migrated.State.SafeDomainInternal.GetTurbine(t0.TurbineId);

        Assert.Equal(18.0, mt0.SafeTelemetry.YawBrakePadDepthMm);
        Assert.Equal(28.0, mt0.SafeTelemetry.YawMotorTempC);
        Assert.Equal(12, mt0.SafeTelemetry.YawBrakeLastServicedDay);
        Assert.Equal(0.0, mint.YawMotorWearPct);
        Assert.Equal(1.0, mint.YawBrakeDragMultiplier);
        Assert.Equal(strippedCount + 2, mt0.Sensors!.Count);
        Assert.Contains(mt0.Sensors, s => s.SensorId == $"{t0.TurbineId}-YAW-BRK-DEP");
        Assert.Contains(mt0.Sensors, s => s.SensorId == $"{t0.TurbineId}-YAW-MOT-TMP");
    }
}
