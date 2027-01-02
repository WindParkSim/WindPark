using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using Xunit;

namespace WindPark.Tests.Integration;

/// <summary>
/// BL-170 deterministic regression tests for MET-001-TEMP (WX-204/404/205), MET-001-SMOKE (WX-209),
/// MET-001-DUST (WX-208), MOIST-PRB (MOIST-201), GroundFaultTrip forced-open breaker parity, and
/// SensorAlertHistoryStore sensor mappings.
/// </summary>
public sealed class Bl170WeatherMoistureAndBreakerTests
{
    private static SimulationOrchestrator CreateOrchestrator(string mapId = "california-coastal-basin")
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.5);
        return new SimulationOrchestrator(
            masterSeed: 170001UL,
            simulatedMinutesPerTick: 1,
            initialState: world,
            engines:
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
                new PlantBessGridEngine(
                    economyProfile: bundle.Map.EconomyProfile,
                    marketProfile: bundle.Map.SafeMarketProfile,
                    mapMaxPads: bundle.Map.MaxPads)
            ],
            enforceWallClockWatchdog: false);
    }

    [Fact]
    public void GroundFaultTrip_IsInForcedOpenBreakerMask()
    {
        Assert.True(
            (TurbineLockoutPolicy.ForcedOpenBreakerMask & TurbineLockoutReason.GroundFaultTrip) != 0,
            "GroundFaultTrip must force MV unit breaker open.");
    }

    [Fact]
    public async Task SetWeather_SmokeAndDustPresets_EmitWx209AndWx208ExactlyOnce_AndBackfillSensors()
    {
        await using var orch = CreateOrchestrator();
        await using var session = new SimulationSessionHost("BL-170 Smoke/Dust", orch);

        var s0 = await session.StepOnceAsync();
        var sensors = ScadaSensorStatusBuilder.BuildAllSensors(s0);
        Assert.Contains(sensors, s => s.SensorId == "MET-001-SMOKE");
        Assert.Contains(sensors, s => s.SensorId == "MET-001-DUST");

        orch.EnqueueCommand(new CommandEnvelope(
            CommandId: "bl170-smoke",
            IssuedAtTick: s0.Tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.WEATHER_SITE,
            TargetEntityId: "MET-001",
            CommandType: CommandType.DEBUG_SET_WEATHER,
            Payload: new Dictionary<string, string> { ["preset"] = "SMOKE_PLUME" }));
        orch.EnqueueCommand(new CommandEnvelope(
            CommandId: "bl170-dust",
            IssuedAtTick: s0.Tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.WEATHER_SITE,
            TargetEntityId: "MET-001",
            CommandType: CommandType.DEBUG_SET_WEATHER,
            Payload: new Dictionary<string, string> { ["preset"] = "DUST_STORM" }));

        var res = await orch.StepTickAsync();

        Assert.Single(res.EmittedEvents, e => e.AlarmCode == "WX-209");
        Assert.Single(res.EmittedEvents, e => e.AlarmCode == "WX-208");

        // Stepping again while already above threshold must NOT duplicate alarms (edge-triggered).
        var res2 = await orch.StepTickAsync();
        Assert.DoesNotContain(res2.EmittedEvents, e => e.AlarmCode == "WX-209");
        Assert.DoesNotContain(res2.EmittedEvents, e => e.AlarmCode == "WX-208");
    }

    [Fact]
    public async Task DebugGroundFault_OpensBreakerImmediately_AndEmitsMoist201Once()
    {
        await using var orch = CreateOrchestrator();
        await using var session = new SimulationSessionHost("BL-170 GF", orch);
        var s0 = await session.StepOnceAsync();
        string targetUnit = s0.TurbineFleet.Turbines[0].TurbineId;

        orch.EnqueueCommand(new CommandEnvelope(
            CommandId: "bl170-gf",
            IssuedAtTick: s0.Tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: targetUnit,
            CommandType: CommandType.DEBUG_INJECT_TURBINE_FAULT,
            Payload: new Dictionary<string, string> { ["faultType"] = "GROUND_FAULT" }));

        var res = await orch.StepTickAsync();
        var unit = orch.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == targetUnit);

        Assert.True(unit.GroundFaultAlarm);
        Assert.True(unit.NacelleMoistureAlert);
        Assert.False(unit.BreakerClosed);
        Assert.Contains(res.EmittedEvents, e => e.AlarmCode == "ELEC-402" && e.TargetEntityId == targetUnit);
        Assert.Single(res.EmittedEvents, e => e.AlarmCode == "MOIST-201" && e.TargetEntityId == targetUnit);
    }

    [Fact]
    public void SensorAlertHistoryStore_MapsNewWeatherAndMoistureAlarmCodes()
    {
        var store = new SensorAlertHistoryStore();
        EventEnvelope Make(string id, string code, string target) => TestEventFactory.Create(
            id, 1, EngineId.WEATHER_SITE, target, "TEST", AlarmSeverity.WARNING, EventVisibility.PLAYER_SCADA, code, "Summary");

        store.RecordEvent(Make("e1", "WX-204", "MET-001"), 1, 0);
        store.RecordEvent(Make("e2", "WX-404", "MET-001"), 1, 1);
        store.RecordEvent(Make("e3", "WX-205", "MET-001"), 1, 2);
        store.RecordEvent(Make("e4", "WX-209", "MET-001"), 1, 3);
        store.RecordEvent(Make("e5", "WX-208", "MET-001"), 1, 4);
        store.RecordEvent(Make("e6", "MOIST-201", "TUR-001"), 1, 5);

        Assert.Equal(3, store.GetHistory("MET-001-TEMP").TotalAlertCount);
        Assert.Equal(1, store.GetHistory("MET-001-SMOKE").TotalAlertCount);
        Assert.Equal(1, store.GetHistory("MET-001-DUST").TotalAlertCount);
        Assert.Equal(1, store.GetHistory("TUR-001-MOIST-PRB").TotalAlertCount);
    }

    [Fact]
    public void SensorDescriptors_ContainNewOemAlerts_WithUniquePerScopeBindings()
    {
        var tempAlerts = SensorOemAlertCatalog.GetPredefinedAlertsForSensor("MET-001-TEMP");
        Assert.Contains(tempAlerts, a => a.AlarmCode == "WX-204");
        Assert.Contains(tempAlerts, a => a.AlarmCode == "WX-404");
        Assert.Contains(tempAlerts, a => a.AlarmCode == "WX-205");

        Assert.Contains(SensorOemAlertCatalog.GetPredefinedAlertsForSensor("MET-001-SMOKE"), a => a.AlarmCode == "WX-209");
        Assert.Contains(SensorOemAlertCatalog.GetPredefinedAlertsForSensor("MET-001-DUST"), a => a.AlarmCode == "WX-208");
        Assert.Contains(SensorOemAlertCatalog.GetPredefinedAlertsForSensor("TUR-001-MOIST-PRB"), a => a.AlarmCode == "MOIST-201");
    }

    [Fact]
    public async Task HeatWave_EmitsWx204_AndHardwareFaultedMoistProbeSuppressesMoist201()
    {
        await using var orch = CreateOrchestrator();
        await using var session = new SimulationSessionHost("BL-170 Heat/Moist", orch);
        var s0 = await session.StepOnceAsync();

        // Trigger HEAT_WAVE preset and advance until temperature crosses 35.0 C -> WX-204 emitted.
        orch.EnqueueCommand(new CommandEnvelope(
            CommandId: "bl170-heat",
            IssuedAtTick: s0.Tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.WEATHER_SITE,
            TargetEntityId: "MET-001",
            CommandType: CommandType.DEBUG_SET_WEATHER,
            Payload: new Dictionary<string, string> { ["preset"] = "HEAT_WAVE" }));

        bool sawHeatWarn = false;
        for (int i = 0; i < 60 && !sawHeatWarn; i++)
        {
            var r = await orch.StepTickAsync();
            sawHeatWarn = r.EmittedEvents.Any(e => e.AlarmCode == "WX-204");
        }
        Assert.True(sawHeatWarn, "Expected WX-204 ambient heat warning during HEAT_WAVE.");

        // Fault MOIST-PRB on TUR-001, then inject GROUND_FAULT: ELEC-402 fires & breaker opens, MOIST-201 suppressed.
        string targetUnit = orch.CurrentState.TurbineFleet.Turbines[0].TurbineId;
        orch.EnqueueCommand(new CommandEnvelope(
            CommandId: "bl170-fault-moist",
            IssuedAtTick: orch.CurrentState.Tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: targetUnit,
            CommandType: CommandType.DEBUG_SET_SENSOR_STATE,
            Payload: new Dictionary<string, string>
            {
                ["sensorId"] = $"{targetUnit}-MOIST-PRB",
                ["action"] = "FAIL"
            }));
        await orch.StepTickAsync();

        orch.EnqueueCommand(new CommandEnvelope(
            CommandId: "bl170-gf-suppressed",
            IssuedAtTick: orch.CurrentState.Tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: targetUnit,
            CommandType: CommandType.DEBUG_INJECT_TURBINE_FAULT,
            Payload: new Dictionary<string, string> { ["faultType"] = "GROUND_FAULT" }));
        var gfRes = await orch.StepTickAsync();

        Assert.Contains(gfRes.EmittedEvents, e => e.AlarmCode == "ELEC-402" && e.TargetEntityId == targetUnit);
        Assert.DoesNotContain(gfRes.EmittedEvents, e => e.AlarmCode == "MOIST-201" && e.TargetEntityId == targetUnit);
    }
}
