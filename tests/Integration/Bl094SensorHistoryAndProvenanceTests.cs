using System.Text.Json;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Core.Presets;
using WindPark.Persistence;
using Xunit;

namespace WindPark.Tests.Integration;

public sealed class Bl094SensorHistoryAndProvenanceTests
{
    private static ScadaSnapshot MakeSnapshot(string mapId, long tick = 0, int day = 1, int min = 0)
    {
        var bundle = MapPresetLoader.LoadMap(MapPresetLoader.LocateDataDirectory(), mapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        return new ScadaSnapshot(
            SchemaVersion: "0.4.0",
            Tick: tick,
            WeatherSite: world.WeatherSite with { DayNumber = day, MinuteOfDay = min },
            TurbineFleet: world.TurbineFleet,
            PlantBessGrid: world.PlantBessGrid,
            WorkEmergency: world.WorkEmergency,
            ActiveAlerts: [],
            ActiveMessages: [],
            MasterHistory: [],
            SystemHealth: [],
            PlantKpis: new PlantKpis(0, 100, 0, 0, 0));
    }

    [Theory]
    [InlineData("nebraska-great-plains")]
    [InlineData("virginia-atlantic-offshore")]
    [InlineData("california-coastal-basin")]
    public void TryBuildSingleSensor_MatchesBuildAllSensorsAcrossAllMaps(string mapId)
    {
        var snap = MakeSnapshot(mapId, tick: 12);
        var all = ScadaSensorStatusBuilder.BuildAllSensors(snap);
        Assert.NotEmpty(all);

        // Verify exact parity on a sample spanning turbine, BESS, substation, feeder, diesel, weather, and security
        foreach (var expected in all.Take(20).Concat(all.Skip(Math.Max(0, all.Count - 20))))
        {
            Assert.True(ScadaSensorStatusBuilder.TryBuildSingleSensor(snap, expected.SensorId, out var single));
            Assert.NotNull(single);
            Assert.Equal(expected.SensorId, single!.SensorId);
            Assert.Equal(expected.SensorName, single.SensorName);
            Assert.Equal(expected.HealthLevel, single.HealthLevel);
            Assert.Equal(expected.StatusLabel, single.StatusLabel);
            Assert.Equal(expected.CurrentNumericValue, single.CurrentNumericValue);
            Assert.Equal(expected.ThresholdMode, single.ThresholdMode);
            Assert.Equal(expected.WarningThreshold, single.WarningThreshold);
            Assert.Equal(expected.CriticalThreshold, single.CriticalThreshold);
            Assert.Equal(expected.WarningLowThreshold, single.WarningLowThreshold);
            Assert.Equal(expected.CriticalLowThreshold, single.CriticalLowThreshold);
            Assert.Equal(expected.InstalledDay, single.InstalledDay);
            Assert.Equal(expected.ParentAssetLotoLocked, single.ParentAssetLotoLocked);
        }
    }

    [Fact]
    public void SensorHistoryStore_CircularCap_CadenceOverrides_Clear_AndCommsLossNaN()
    {
        var store = new SensorHistoryStore();
        var baseSnap = MakeSnapshot("nebraska-great-plains", tick: 0);
        string sensorId = "BES-101-COOL-FLW";

        Assert.Equal([1, 5, 15, 30, 60, 240], SensorHistoryStore.AllowedSampleIntervalsTicks);
        Assert.True(store.SetSampleIntervalTicks(sensorId, 1, baseSnap));
        Assert.Equal(1, store.GetSampleIntervalTicks(sensorId));

        // Record 80 ticks at 1m cadence -> ring buffer stays strictly capped at 64 points
        for (int t = 1; t <= 80; t++)
        {
            var snap = baseSnap with { Tick = t };
            store.RecordSnapshot(snap);
        }
        var hist = store.GetHistory(sensorId);
        Assert.Equal(SensorHistoryStore.MaxSamplesPerSensor, hist.Count);
        Assert.Equal(80, hist[^1].Tick);
        Assert.All(hist, p => Assert.True(p.HasValue));

        // Inject COMMS_LOSS on BES-101-IO-CELL -> next sample stores float.NaN (UNKN)
        var commsLossSnap = baseSnap with
        {
            Tick = 81,
            SystemHealth =
            [
                new PlayerSystemHealthRecord("BES-101-IO-CELL", EngineId.PLANT_BESS_GRID, SupervisionHealthState.COMMS_LOSS, 0, 80, 3, "Lost")
            ]
        };
        store.RecordSnapshot(commsLossSnap);
        var withGap = store.GetHistory(sensorId);
        Assert.False(withGap[^1].HasValue);
        Assert.True(float.IsNaN(withGap[^1].Value));

        // ClearHistory resets buffer to single live tip (NaN while still in COMMS_LOSS)
        store.ClearHistory(sensorId, commsLossSnap);
        var afterClear = store.GetHistory(sensorId);
        Assert.Single(afterClear);
        Assert.False(afterClear[0].HasValue);
    }

    [Fact]
    public void SaveGameSerializer_RoundTripsNullUnknownHistoryPoints_AndReadsLegacyNumbers()
    {
        var bundle = MapPresetLoader.LoadMap(MapPresetLoader.LocateDataDirectory(), "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var history = new Dictionary<string, List<SensorHistoryPoint>>(StringComparer.OrdinalIgnoreCase)
        {
            ["BES-101-COOL-FLW"] =
            [
                new SensorHistoryPoint(1, 1, 1, 59.4f),
                new SensorHistoryPoint(2, 1, 2, float.NaN),
                new SensorHistoryPoint(3, 1, 3, 58.8f)
            ]
        };
        var buffers = SaveGameMigrator.CreateEmptySessionBuffers() with
        {
            SensorHistory = history,
            SensorSampleIntervals = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["BES-101-COOL-FLW"] = 5
            }
        };
        var doc = new SaveGameDocument(
            SchemaVersion: SaveGameMigrator.CurrentSchemaVersion,
            SaveId: "bl094-test",
            MapId: "nebraska-great-plains",
            SavedAtIso: "2026-12-26T00:00:00Z",
            MasterSeed: 42UL,
            CurrentTick: 3,
            State: world,
            HistorianSummary: new SaveHistorianSummary(1000, 0),
            SessionBuffers: buffers);

        string json = SaveGameSerializer.Serialize(doc);
        Assert.Contains("null", json, StringComparison.Ordinal);

        var loaded = SaveGameSerializer.Deserialize(json);
        Assert.NotNull(loaded?.SessionBuffers?.SensorSampleIntervals);
        Assert.Equal(5, loaded!.SessionBuffers!.SensorSampleIntervals!["BES-101-COOL-FLW"]);
        var pts = loaded.SessionBuffers.SensorHistory["BES-101-COOL-FLW"];
        Assert.Equal(3, pts.Count);
        Assert.True(pts[0].HasValue);
        Assert.Equal(59.4f, pts[0].Value, 2);
        Assert.False(pts[1].HasValue);
        Assert.True(pts[2].HasValue);
        Assert.Equal(58.8f, pts[2].Value, 2);
    }

    [Fact]
    public void UserSensorAlarmStore_EvaluatesSingleSensor_AndPreviewsCopyTargets()
    {
        var snap = MakeSnapshot("nebraska-great-plains", tick: 5);
        var store = new UserSensorAlarmStore();
        var rule = store.AddRule("BES-101-COOL-FLW", SensorAlarmComparisonOp.GREATER_OR_EQUAL, 10.0, AlarmSeverity.INFO, "Flow check");

        var events = store.Evaluate(snap);
        Assert.Single(events);
        Assert.Equal("USR-1", events[0].AlarmCode);

        var (src, targets) = store.PreviewCopyRuleToSensors(rule.RuleId, ["BES-102-COOL-FLW", "BES-103-COOL-FLW"]);
        Assert.NotNull(src);
        Assert.Equal(2, targets.Count);
        Assert.All(targets, t => Assert.False(t.AlreadyExists));

        var (copied, skipped, _) = store.CopyRuleToSensors(rule.RuleId, ["BES-102-COOL-FLW"]);
        Assert.Equal(1, copied);
        Assert.Equal(0, skipped);

        var (_, afterTargets) = store.PreviewCopyRuleToSensors(rule.RuleId, ["BES-102-COOL-FLW", "BES-103-COOL-FLW"]);
        Assert.True(afterTargets[0].AlreadyExists);
        Assert.False(afterTargets[1].AlreadyExists);
    }

    [Fact]
    public void ThreeSensorWorkOrders_AndProvenance_UpdateInspectTestAndServiceProperly()
    {
        var catalog = DispatchCatalog.LoadDefault();
        var insp = DispatchCatalog.FindTemplate("pw-sensor-inspect", catalog);
        var test = DispatchCatalog.FindTemplate("pw-sensor-test", catalog);
        var serv = DispatchCatalog.FindTemplate("pw-sensor-service", catalog);

        Assert.NotNull(insp);
        Assert.NotNull(test);
        Assert.NotNull(serv);
        Assert.False(insp!.RequiresLoto);
        Assert.False(test!.RequiresLoto);
        Assert.True(serv!.RequiresLoto);
        Assert.Equal("INSP", insp.EffectiveWorkOrderRoleCode);
        Assert.Equal("TEST", test.EffectiveWorkOrderRoleCode);
        Assert.Equal("SERV", serv.EffectiveWorkOrderRoleCode);

        var baseSensor = new SensorHealthRecord(
            "BES-101-COOL-FLW", "BES-101", "Safety", "BESS Rack #1 Glycol Coolant Flow",
            HealthPct: 60.0, ExpectedLifespanDays: 260, LastServicedDay: 1,
            SoftGlitchActive: true, HardwareFaultActive: false, InstalledDay: 1);

        var events = new List<EventEnvelope>();
        var afterInspect = SensorCatalog.AdvanceSensor(baseSensor, EngineId.PLANT_BESS_GRID, 100, 10, 1, 1.0, false, true, 0.99, events,
            SensorServiceAction.INSPECTED, SensorServiceType.PLANT_CREW);
        Assert.Equal(1, afterInspect.InstalledDay);
        Assert.Equal(10, afterInspect.LastServicedDay);
        Assert.Equal(SensorServiceAction.INSPECTED, afterInspect.LastServiceAction);
        Assert.Equal(SensorServiceType.PLANT_CREW, afterInspect.LastServiceType);
        Assert.True(afterInspect.SoftGlitchActive); // Inspection alone does not reset glitch

        var afterTest = SensorCatalog.AdvanceSensor(afterInspect, EngineId.PLANT_BESS_GRID, 200, 12, 1, 1.0, false, true, 0.99, events,
            SensorServiceAction.TESTED, SensorServiceType.PLANT_CREW);
        Assert.Equal(12, afterTest.LastServicedDay);
        Assert.Equal(SensorServiceAction.TESTED, afterTest.LastServiceAction);
        Assert.False(afterTest.SoftGlitchActive); // Test clears transient soft glitch

        var faulted = afterTest with { HardwareFaultActive = true, HealthPct = 0.0 };
        var afterService = SensorCatalog.AdvanceSensor(faulted, EngineId.PLANT_BESS_GRID, 300, 15, 1, 1.0, false, true, 0.99, events,
            SensorServiceAction.SERVICED, SensorServiceType.CONTRACTOR);
        Assert.Equal(100.0, afterService.HealthPct);
        Assert.False(afterService.HardwareFaultActive);
        Assert.Equal(15, afterService.LastServicedDay);
        Assert.Equal(SensorServiceAction.SERVICED, afterService.LastServiceAction);
        Assert.Equal(SensorServiceType.CONTRACTOR, afterService.LastServiceType);
    }
}
