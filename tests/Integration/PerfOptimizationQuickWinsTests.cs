using System.Diagnostics;
using WindPark.Adapters.Catalog;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Runtime;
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

public sealed class PerfOptimizationQuickWinsTests
{
    [Fact]
    public void BuildAllSensors_CachesResultPerImmutableSnapshot_AndReflectsControllerCommsLoss()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var snapshot = ScadaSnapshotProjector.Project(world, Array.Empty<EventEnvelope>(), Array.Empty<SubsystemSupervisionRecord>());

        var first = ScadaSensorStatusBuilder.BuildAllSensors(snapshot);
        var second = ScadaSensorStatusBuilder.BuildAllSensors(snapshot);

        Assert.Same(first, second);
        Assert.NotEmpty(first);

        // Verify COMMS_LOSS cascades via O(1) controller lookup when a turbine controller is down.
        string turbineId = snapshot.TurbineFleet.Turbines[0].TurbineId;
        var faultedHealth = snapshot.SystemHealth.ToList();
        faultedHealth.RemoveAll(h => string.Equals(h.ModuleId, $"{turbineId}-rotor-blades-pitch", StringComparison.OrdinalIgnoreCase));
        faultedHealth.Add(new PlayerSystemHealthRecord(
            ModuleId: $"{turbineId}-rotor-blades-pitch",
            OwnerEngine: EngineId.TURBINE_SUBSYSTEMS,
            HealthState: SupervisionHealthState.COMMS_LOSS,
            SimulatedLatencyTicks: 0,
            LastHeartbeatTick: snapshot.Tick,
            ConsecutiveFaultCount: 3,
            LastFaultSummary: "Simulated COMMS_LOSS"));

        var faultedSnapshot = snapshot with { SystemHealth = faultedHealth };
        var faultedSensors = ScadaSensorStatusBuilder.BuildAllSensors(faultedSnapshot);

        Assert.NotSame(first, faultedSensors);
        var pitchSensor = faultedSensors.First(s => string.Equals(s.SensorId, $"{turbineId}-PITCH-RES", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(ScadaSensorHealthLevel.COMMS_LOSS, pitchSensor.HealthLevel);
        Assert.Equal(SupervisionHealthState.COMMS_LOSS, pitchSensor.ControllerHealthState);
    }

    [Fact]
    public void MapCatalogAdapter_AndUpgradeCatalog_CacheImmutableReads()
    {
        var bundle1 = MapCatalogAdapter.LoadMapBundle(MapPresetLoader.DefaultMapId);
        var bundle2 = MapCatalogAdapter.LoadMapBundle(MapPresetLoader.DefaultMapId);
        Assert.Same(bundle1, bundle2);

        var maps1 = MapCatalogAdapter.DiscoverAvailableMaps();
        var maps2 = MapCatalogAdapter.DiscoverAvailableMaps();
        Assert.Same(maps1, maps2);

        var upgrades1 = UpgradeCatalog.LoadDefault();
        var upgrades2 = UpgradeCatalog.LoadDefault();
        Assert.Same(upgrades1, upgrades2);
        Assert.NotNull(UpgradeCatalog.Find("INF_STATION_UPS_UPGRADE"));
    }

    [Fact]
    public async Task SimulationSessionHost_EventDrivenPacing_WakesImmediatelyOnUnpauseAndSpeedChange()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(),
            new ChaosEngine(events: bundle.Events.Values, wrenches: bundle.Wrenches.Values, map: bundle.Map),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(
                economyProfile: bundle.Map.EconomyProfile,
                marketProfile: bundle.Map.SafeMarketProfile,
                mapMaxPads: bundle.Map.MaxPads)
        ];

        var orchestrator = new SimulationOrchestrator(bundle.Map.DefaultSeed, bundle.Map.SimulatedMinutesPerTick, world, engines);
        await using var host = new SimulationSessionHost(bundle.Map.DisplayName, orchestrator, bundle.Map.MapId, readOnlyDemoMode: true);

        host.SetPaused(true);
        host.Start();

        // Give the background loop a brief moment to settle in its paused event-driven wait.
        await Task.Delay(80);
        long pausedTick = host.CurrentSnapshot.Tick;

        // Switching to 100x must wake the pacing semaphore immediately (well below a 10s 1x interval).
        var sw = Stopwatch.StartNew();
        host.SetSpeedMultiplier(100);

        while (host.CurrentSnapshot.Tick < pausedTick + 2 && sw.ElapsedMilliseconds < 2500)
        {
            await Task.Delay(25);
        }

        Assert.True(host.CurrentSnapshot.Tick >= pausedTick + 2, $"Expected rapid tick advance after waking from pause, elapsed={sw.ElapsedMilliseconds}ms");
    }

    [Fact]
    public async Task SimulationSessionHost_DisableAutoSlowdownOnAlert_Holds100xOnlyWhenOptedIn()
    {
        var opts = LaunchOptions.Parse(["--stress-test", "--stress-mimic", "--speed", "100"]);
        Assert.True(opts.StressTestMode);
        Assert.True(opts.StressTestOpenMimic);
        Assert.Equal(100, opts.StressTestSpeed);

        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle);

        SimulationSessionHost CreateHost(bool disableAutoSlowdown)
        {
            ISimulationEngine[] engines =
            [
                new WeatherSiteEngine(),
                new ChaosEngine(events: bundle.Events.Values, wrenches: bundle.Wrenches.Values, map: bundle.Map),
                new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels),
                new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
                new PlantBessGridEngine(
                    economyProfile: bundle.Map.EconomyProfile,
                    marketProfile: bundle.Map.SafeMarketProfile,
                    mapMaxPads: bundle.Map.MaxPads)
            ];
            var orch = new SimulationOrchestrator(bundle.Map.DefaultSeed, bundle.Map.SimulatedMinutesPerTick, world, engines);
            return new SimulationSessionHost(
                bundle.Map.DisplayName,
                orch,
                bundle.Map.MapId,
                readOnlyDemoMode: true,
                disableAutoSlowdownOnAlert: disableAutoSlowdown);
        }

        var estop = new CommandEnvelope(
            CommandId: "test-estop-1",
            IssuedAtTick: 0,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "SUB-001",
            CommandType: CommandType.PLANT_EMERGENCY_STOP,
            Payload: new Dictionary<string, string>());

        await using var normalHost = CreateHost(disableAutoSlowdown: false);
        normalHost.SetSpeedMultiplier(100);
        normalHost.SubmitCommand(estop);
        Assert.Equal(1, normalHost.SpeedMultiplier);

        await using var stressHost = CreateHost(disableAutoSlowdown: true);
        stressHost.SetSpeedMultiplier(100);
        stressHost.SubmitCommand(estop);
        Assert.Equal(100, stressHost.SpeedMultiplier);
    }
}
