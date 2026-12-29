using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using Xunit;

namespace WindPark.Tests;

public sealed class SimulatedLatencyAndDeterminismTests
{
    [Fact]
    public async Task SimulatedLatencyTicks_DelaysPatchDeliveryByExactVirtualTicks()
    {
        var initial = TestWorldFactory.Create();
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(simulatedLatencyTicks: 2),
            new ChaosEngine(),
            new TurbineSubsystemsEngine(),
            new WorkFleetEmergencyEngine(),
            new PlantBessGridEngine()
        ];

        await using var orchestrator = new SimulationOrchestrator(777UL, 10, initial, engines, enforceWallClockWatchdog: false);

        // Tick 1 & Tick 2: weather output produced at Tick 1 is scheduled for DeliverAtTick = 3.
        var r1 = await orchestrator.StepTickAsync();
        Assert.Equal(0, r1.WorldState.WeatherSite.Tick);

        var r2 = await orchestrator.StepTickAsync();
        Assert.Equal(0, r2.WorldState.WeatherSite.Tick);

        // Tick 3: Tick 1 weather output arrives deterministically.
        var r3 = await orchestrator.StepTickAsync();
        Assert.Equal(1, r3.WorldState.WeatherSite.Tick);
    }

    [Fact]
    public async Task IdenticalSeedAndCommands_ProduceIdenticalFinalStateAcrossRuns()
    {
        var stateA = await RunSeededScenarioAsync(seed: 99123UL, ticks: 15);
        var stateB = await RunSeededScenarioAsync(seed: 99123UL, ticks: 15);

        Assert.Equal(stateA.Tick, stateB.Tick);
        Assert.Equal(stateA.WeatherSite.FreeStreamWindSpeedMps, stateB.WeatherSite.FreeStreamWindSpeedMps);
        Assert.Equal(stateA.WeatherSite.WindDirectionDeg, stateB.WeatherSite.WindDirectionDeg);
        Assert.Equal(stateA.PlantBessGrid.PoiExportMw, stateB.PlantBessGrid.PoiExportMw);
        Assert.Equal(stateA.PlantBessGrid.CashBalanceUsd, stateB.PlantBessGrid.CashBalanceUsd);
        Assert.Equal(stateA.WeatherSite.SensorHealth, stateB.WeatherSite.SensorHealth);
        Assert.Equal(stateA.PlantBessGrid.SensorHealth, stateB.PlantBessGrid.SensorHealth);
        Assert.Equal(stateA.TurbineFleet.Turbines.Count, stateB.TurbineFleet.Turbines.Count);
        for (int i = 0; i < stateA.TurbineFleet.Turbines.Count; i++)
        {
            Assert.Equal(stateA.TurbineFleet.Turbines[i] with { Sensors = null, ControllerStates = null }, stateB.TurbineFleet.Turbines[i] with { Sensors = null, ControllerStates = null });
            Assert.Equal(stateA.TurbineFleet.Turbines[i].Sensors, stateB.TurbineFleet.Turbines[i].Sensors);
            Assert.Equal(stateA.TurbineFleet.Turbines[i].ControllerStates, stateB.TurbineFleet.Turbines[i].ControllerStates);
        }
    }

    private static async Task<SimulationWorldState> RunSeededScenarioAsync(ulong seed, int ticks)
    {
        var initial = TestWorldFactory.Create();
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(),
            new ChaosEngine(),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(),
            new PlantBessGridEngine()
        ];

        await using var orchestrator = new SimulationOrchestrator(seed, 10, initial, engines, enforceWallClockWatchdog: false);
        for (int i = 0; i < ticks; i++)
        {
            if (i == 5)
            {
                orchestrator.EnqueueCommand(new CommandEnvelope(
                    CommandId: "cmd-posture-1",
                    IssuedAtTick: i,
                    Issuer: CommandIssuer.PLAYER_OPERATOR,
                    TargetEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: null,
                    CommandType: CommandType.SET_PLANT_POSTURE,
                    Payload: new Dictionary<string, string> { ["posture"] = nameof(PlantPosture.CURTAILMENT_GRID_HOLD) }));
            }

            await orchestrator.StepTickAsync();
        }

        return orchestrator.CurrentState;
    }
}

internal static class TestWorldFactory
{
    public static SimulationWorldState Create(double precipitationMmph = 0.0, double turbine1SealIntegrityPct = 95.0)
    {
        var weather = new WeatherSiteState(
            SchemaVersion: "0.1.0",
            Tick: 0,
            FreeStreamWindSpeedMps: 9.5,
            GustWindSpeedMps: 11.0,
            WindDirectionDeg: 240.0,
            AirDensityKgM3: 1.225,
            AmbientTempC: 15.0,
            PrecipitationMmph: precipitationMmph,
            CraneMobilizationAllowed: true,
            RoadTransitMultiplier: 1.0,
            TurbineWindSamples: new Dictionary<string, TurbineWindSample>());

        var fleet = new TurbineFleetState(
            SchemaVersion: "0.1.0",
            Tick: 0,
            Turbines:
            [
                new TurbineUnitState("TUR-001", "geared-dfig-3mw", DrivetrainArchetype.GEARED_DFIG, "FDR-001", new Point2D(0, 0), TurbineOperationalState.NOMINAL, 0, 100, true, turbine1SealIntegrityPct, true, false),
                new TurbineUnitState("TUR-002", "direct-drive-6mw", DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS, "FDR-002", new Point2D(850, 1180), TurbineOperationalState.NOMINAL, 0, 100, true, 96.0, true, false)
            ]);

        var plant = new PlantBessGridState(
            SchemaVersion: "0.1.0",
            Tick: 0,
            PlantPosture: PlantPosture.NORMAL_AUTO_DISPATCH,
            AuxBusSource: AuxBusSource.GRID_STATION_SERVICE,
            BessPcsMode: BessPcsMode.IDLE,
            BessSocPct: 55.0,
            BessSohPct: 99.2,
            PoiExportMw: 0.0,
            SpotPriceUsdPerMwh: 42.0,
            CashBalanceUsd: 2_500_000.0,
            TickRevenueUsd: 0.0,
            TickOpexUsd: 0.0);

        var work = new WorkEmergencyState("0.1.0", 0, 90.0, 4, 0, 0);
        var chaos = new ChaosInternalState("0.1.0", 0, "INTERNAL_ONLY", 0, 0.0, 10.0, 0, Array.Empty<string>());

        return new SimulationWorldState(0, weather, fleet, plant, work, chaos);
    }
}

internal sealed class ThrowingEngine : ISimulationEngine
{
    public string ModuleId { get; }
    public EngineId EngineId { get; }
    public CriticalityTier CriticalityTier { get; }
    public int SimulatedLatencyTicks => 0;
    public TimeSpan WatchdogTimeout => TimeSpan.FromSeconds(1);

    public ThrowingEngine(EngineId engineId, string moduleId, CriticalityTier tier)
    {
        EngineId = engineId;
        ModuleId = moduleId;
        CriticalityTier = tier;
    }

    public Task<EngineTickOutput> ExecuteTickAsync(EngineTickInput input, CancellationToken cancellationToken)
        => throw new InvalidOperationException("Simulated engine crash for fault-isolation test.");
}

internal sealed class HangingEngine : ISimulationEngine
{
    public string ModuleId { get; }
    public EngineId EngineId { get; }
    public CriticalityTier CriticalityTier => CriticalityTier.TIER_1_ENGINE_SUPERVISED;
    public int SimulatedLatencyTicks => 0;
    public TimeSpan WatchdogTimeout { get; }

    public HangingEngine(EngineId engineId, string moduleId, TimeSpan watchdogTimeout)
    {
        EngineId = engineId;
        ModuleId = moduleId;
        WatchdogTimeout = watchdogTimeout;
    }

    public async Task<EngineTickOutput> ExecuteTickAsync(EngineTickInput input, CancellationToken cancellationToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
        throw new InvalidOperationException("Should have timed out before reaching here.");
    }
}

internal sealed class ThrowingSubsystemModule : ISubsystemModule
{
    public string SubsystemId { get; }
    public CriticalityTier CriticalityTier => CriticalityTier.TIER_2_SUBSYSTEM_SUPERVISED;
    public int SimulatedLatencyTicks => 0;
    public TimeSpan WatchdogTimeout => TimeSpan.FromMilliseconds(200);

    public ThrowingSubsystemModule(string subsystemId) => SubsystemId = subsystemId;

    public Task<SubsystemTickOutput> ExecuteTickAsync(SubsystemTickInput input, CancellationToken cancellationToken)
        => throw new InvalidOperationException("Simulated PLC/gearbox controller fault.");
}
