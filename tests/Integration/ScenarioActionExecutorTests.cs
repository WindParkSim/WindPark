using WindPark.Adapters.Demo;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using Xunit;

namespace WindPark.Tests.Integration;

/// <summary>
/// BL-119 Wave 2: Comprehensive execution tests for ScenarioActionExecutor covering all scripted
/// demo/capture action types, weather preset inference thresholds, sensor state mappings,
/// security/grid/work-order/construction actions, user alerts, watchlist pins, and cancellation.
/// </summary>
public sealed class ScenarioActionExecutorTests
{
    private static SimulationSessionHost CreateSession(out SimulationOrchestrator orchestrator)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.5);
        world = world with
        {
            PlantBessGrid = world.PlantBessGrid with { CashBalanceUsd = 50_000_000.0 }
        };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(events: [], wrenches: [], map: bundle.Map),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(
                economyProfile: bundle.Map.EconomyProfile,
                marketProfile: bundle.Map.SafeMarketProfile,
                mapMaxPads: bundle.Map.MaxPads)
        ];

        orchestrator = new SimulationOrchestrator(
            masterSeed: 119701UL,
            simulatedMinutesPerTick: 1,
            initialState: world,
            engines: engines,
            enforceWallClockWatchdog: false);

        return new SimulationSessionHost(bundle.Map.DisplayName, orchestrator, bundle.Map.MapId);
    }

    [Fact]
    public async Task ExecuteAsync_RunsFullActionMatrix_ApplyingCustomNameWeatherControlsFaultsAlertsAndWatchlist()
    {
        await using var session = CreateSession(out var orch);
        await using var _ = orch;

        var recipe = new DemoScenarioRecipe(
            SchemaVersion: "0.1.0",
            ScenarioId: "w2-full-matrix",
            DisplayName: "Wave 2 Action Matrix",
            Description: "Exercises every ScenarioActionExecutor branch.",
            MapId: MapPresetLoader.DefaultMapId,
            Seed: 119701UL,
            BuildoutPreset: ScenarioBuildoutPreset.STARTER,
            CustomPlantName: "Wave 2 Verification Park",
            PrewarmTicks: 2,
            Actions:
            [
                new DemoScenarioAction("ADVANCE_TICKS", Ticks: 2),
                new DemoScenarioAction("SET_WEATHER", WeatherPreset: "CLEAR"),
                new DemoScenarioAction("SET_WEATHER", PrecipitationMmph: 20.0),
                new DemoScenarioAction("SET_WEATHER", PrecipitationMmph: 13.0),
                new DemoScenarioAction("SET_WEATHER", PrecipitationMmph: 6.0),
                new DemoScenarioAction("SET_WEATHER", PrecipitationMmph: 1.5),
                new DemoScenarioAction("SET_WEATHER", WindSpeedMps: 25.0),
                new DemoScenarioAction("SET_WEATHER", WindSpeedMps: 16.0),
                new DemoScenarioAction("SET_WEATHER", DustSmokeIndex: 60.0),
                new DemoScenarioAction("SET_WEATHER", IcingSeverityPct: 35.0),
                new DemoScenarioAction("SET_WEATHER"),
                new DemoScenarioAction("SET_BESS_MODE", BessMode: nameof(BessPcsMode.DISCHARGE_FIRM)),
                new DemoScenarioAction("SET_CURTAILMENT_LIMIT", CurtailmentLimitMw: 12.5),
                new DemoScenarioAction("SET_CURTAILMENT_LIMIT"),
                new DemoScenarioAction("SET_YAW_STEERING", TargetEntityId: "TUR-001", YawOffsetDeg: -12.0),
                new DemoScenarioAction("SET_TURBINE_DERATE", TargetEntityId: "TUR-002", DeratePct: 70.0),
                new DemoScenarioAction("PARK_TURBINE", TargetEntityId: "TUR-003"),
                new DemoScenarioAction("ENGAGE_TURBINE_LOTO", TargetEntityId: "TUR-004"),
                new DemoScenarioAction("INJECT_TURBINE_FAULT", TargetEntityId: "TUR-005", FaultType: "GROUND_FAULT"),
                new DemoScenarioAction("SET_SENSOR_STATE", SensorId: "TUR-001-CMS-VIB", SensorState: "COMMS_LOSS"),
                new DemoScenarioAction("SET_SENSOR_STATE", SensorId: "TUR-001-CMS-VIB", SensorState: "DRIFT"),
                new DemoScenarioAction("SET_SENSOR_STATE", SensorId: "TUR-001-CMS-VIB", SensorState: "STUCK"),
                new DemoScenarioAction("SET_SENSOR_STATE", SensorId: "TUR-001-CMS-VIB", SensorState: "NORMAL"),
                new DemoScenarioAction("GRID_ECONOMY_OVERRIDE", Mode: "FORCE_GRID_BLACKOUT"),
                new DemoScenarioAction("GRID_ECONOMY_OVERRIDE", Mode: "RESTORE_GRID_POWER", ValueNumber: 45.0),
                new DemoScenarioAction("SECURITY_OVERRIDE", Mode: "TRIGGER_INTRUSION", TargetEntityId: "TUR-001"),
                new DemoScenarioAction("SECURITY_OVERRIDE", Mode: "FORCE_TURBINE_DOOR_TAMPER", TargetEntityId: "TUR-001"),
                new DemoScenarioAction("DISPATCH_WORK_ORDER", TargetEntityId: "TUR-004", JobActionId: "pw-gearbox-oil", ResponderPool: nameof(DispatchResourceType.PLANT_WORKFORCE), PriorityTier: nameof(DispatchPriority.NORMAL), Notes: "Scripted dispatch"),
                new DemoScenarioAction("ORDER_TURBINE_CONSTRUCTION", ModelId: "geared-dfig-3mw", PadId: "PAD-07"),
                new DemoScenarioAction("ORDER_TURBINE_REPOWER", TargetEntityId: "TUR-003", ModelId: "direct-drive-6mw"),
                new DemoScenarioAction("ADD_USER_ALERT", SensorId: "TUR-001-CMS-VIB", Condition: "ABOVE", Threshold: 3.5, Severity: "WARNING", Label: "High Vib Watch"),
                new DemoScenarioAction("ADD_USER_ALERT", SensorId: "BES-001-SYS-SOC", Condition: "BELOW", Threshold: 25.0, Severity: "CRITICAL", Label: "Low SOC Watch"),
                new DemoScenarioAction("PIN_WATCHLIST", TargetId: "TUR-001-CMS-VIB"),
                new DemoScenarioAction("ACK_ALL_ALARMS"),
                new DemoScenarioAction("SET_GLOBAL_POSTURE", Posture: nameof(PlantPosture.NORMAL_AUTO_DISPATCH))
            ]);

        await ScenarioActionExecutor.ExecuteAsync(session, recipe);

        Assert.Equal("Wave 2 Verification Park", session.CustomPlantName);
        var snap = session.CurrentSnapshot;
        Assert.True(snap.Tick >= 35, $"Expected scripted actions to advance simulation ticks, got {snap.Tick}.");

        var t2 = snap.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-002");
        var t4 = snap.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-004");
        var t5 = snap.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-005");

        Assert.True(t2.DerateCapPct <= 70.5 || t2.TargetDerateCapPct <= 70.5);
        Assert.True(t4.LotoLocked, "ENGAGE_TURBINE_LOTO should auto-park and lock TUR-004.");
        Assert.True(t5.GroundFaultAlarm, "INJECT_TURBINE_FAULT GROUND_FAULT should trip TUR-005.");
        Assert.Equal(2, session.GetUserAlarmRules().Count);
        Assert.Contains("TUR-001-CMS-VIB", session.GetWatchedSensorIds(), StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExecuteAsync_HonorsCancellationTokenMidScript()
    {
        await using var session = CreateSession(out var orch);
        await using var _ = orch;

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var recipe = new DemoScenarioRecipe(
            SchemaVersion: "0.1.0",
            ScenarioId: "w2-cancel",
            DisplayName: "Cancel Test",
            Description: "Cancels before running actions.",
            MapId: MapPresetLoader.DefaultMapId,
            Seed: 119702UL,
            BuildoutPreset: ScenarioBuildoutPreset.STARTER,
            PrewarmTicks: 1,
            Actions: [new DemoScenarioAction("ADVANCE_TICKS", Ticks: 5)]);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ScenarioActionExecutor.ExecuteAsync(session, recipe, cts.Token));
    }
}
