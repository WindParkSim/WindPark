using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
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

public sealed class Bl148HotPathDeterminismAndIsolationTests
{
    private sealed class HungAsyncSubsystemModule : ISubsystemModule
    {
        public string SubsystemId => "hung-async-test";
        public CriticalityTier CriticalityTier => CriticalityTier.TIER_2_SUBSYSTEM_SUPERVISED;
        public int SimulatedLatencyTicks => 0;
        public TimeSpan WatchdogTimeout => TimeSpan.FromMilliseconds(40);

        public async Task<SubsystemTickOutput> ExecuteTickAsync(SubsystemTickInput input, CancellationToken cancellationToken)
        {
            await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
            return new SubsystemTickOutput(SubsystemId, input.TurbineId, input.Tick, input.Tick, null, Array.Empty<EventEnvelope>());
        }
    }

    private static async Task<(SimulationWorldState FinalState, List<EventEnvelope> Events, List<SubsystemSupervisionRecord> Supervision)> RunDeterministicScenarioAsync(
        ulong seed = 148001UL)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.0);

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(events: bundle.Events.Values, wrenches: [], map: bundle.Map),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: true),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(
                economyProfile: bundle.Map.EconomyProfile,
                marketProfile: bundle.Map.SafeMarketProfile,
                mapMaxPads: bundle.Map.MaxPads)
        ];

        await using var orch = new SimulationOrchestrator(seed, 1, world, engines, enforceWallClockWatchdog: false);
        var allEvents = new List<EventEnvelope>();
        var lastSupervision = new List<SubsystemSupervisionRecord>();

        string t0 = world.TurbineFleet.Turbines[0].TurbineId;
        string t1 = world.TurbineFleet.Turbines[1].TurbineId;

        for (int tick = 0; tick < 6; tick++)
        {
            if (tick == 1)
            {
                orch.EnqueueCommand(new CommandEnvelope("derate-t0", tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, t0, CommandType.SET_TURBINE_DERATE_CAP, new Dictionary<string, string> { ["derateCapPct"] = "70" }));
            }
            if (tick == 2)
            {
                orch.EnqueueCommand(new CommandEnvelope("crash-t0", tick, CommandIssuer.DEBUG_TOOLS, EngineId.TURBINE_SUBSYSTEMS, t0, CommandType.DEBUG_INJECT_TURBINE_FAULT, new Dictionary<string, string> { ["faultType"] = "WATCHDOG_CRASH" }));
                orch.EnqueueCommand(new CommandEnvelope("loss-t1", tick, CommandIssuer.DEBUG_TOOLS, EngineId.TURBINE_SUBSYSTEMS, t1, CommandType.DEBUG_INJECT_TURBINE_FAULT, new Dictionary<string, string> { ["faultType"] = "PLC_COMMS_LOSS" }));
            }

            var report = await orch.StepTickAsync();
            allEvents.AddRange(report.EmittedEvents);
            lastSupervision = report.SupervisionRecords.ToList();
        }

        return (orch.CurrentState, allEvents, lastSupervision);
    }

    [Fact]
    public async Task TurbineSubsystemsEngine_SyncFastPathAndCommandBucketing_PreservesDeterminismAndFaultIsolation()
    {
        var runA = await RunDeterministicScenarioAsync(148001UL);
        var runB = await RunDeterministicScenarioAsync(148001UL);

        Assert.Equal(runA.FinalState.Tick, runB.FinalState.Tick);
        Assert.Equal(runA.FinalState.PlantBessGrid.CashBalanceUsd, runB.FinalState.PlantBessGrid.CashBalanceUsd);
        Assert.Equal(runA.FinalState.TurbineFleet.Turbines.Count, runB.FinalState.TurbineFleet.Turbines.Count);
        for (int i = 0; i < runA.FinalState.TurbineFleet.Turbines.Count; i++)
        {
            Assert.Equal(runA.FinalState.TurbineFleet.Turbines[i].ActivePowerMw, runB.FinalState.TurbineFleet.Turbines[i].ActivePowerMw);
            Assert.Equal(runA.FinalState.TurbineFleet.Turbines[i].DerateCapPct, runB.FinalState.TurbineFleet.Turbines[i].DerateCapPct);
            Assert.Equal(runA.FinalState.TurbineFleet.Turbines[i].OverallHealthPct, runB.FinalState.TurbineFleet.Turbines[i].OverallHealthPct);
        }

        // Verify bulkhead fault isolation fired both SYS-901 and SYS-902 on targeted units.
        Assert.Contains(runA.Events, e => e.AlarmCode == "SYS-901" && e.TargetEntityId == runA.FinalState.TurbineFleet.Turbines[0].TurbineId);
        Assert.Contains(runA.Events, e => e.AlarmCode == "SYS-902" && e.TargetEntityId == runA.FinalState.TurbineFleet.Turbines[1].TurbineId);
        Assert.Equal(
            runA.Supervision.Select(s => (s.ModuleId, s.HealthState)).ToArray(),
            runB.Supervision.Select(s => (s.ModuleId, s.HealthState)).ToArray());
    }

    [Fact]
    public async Task TurbineSubsystemsEngine_HungAsyncSubsystem_StillTripsWatchdogCommsLoss()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.0);
        string firstId = world.TurbineFleet.Turbines[0].TurbineId;
        var singleTurbineWorld = world with
        {
            TurbineFleet = world.TurbineFleet with { Turbines = [world.TurbineFleet.Turbines[0]] }
        };

        var modules = DefaultSubsystemFactory.CreateDefault().Append(new HungAsyncSubsystemModule()).ToList();
        var engine = new TurbineSubsystemsEngine(subsystems: modules, enforceSubmoduleWatchdog: true, turbineModels: bundle.TurbineModels);
        await using var orch = new SimulationOrchestrator(148002UL, 1, singleTurbineWorld, [engine], enforceWallClockWatchdog: false);

        var report = await orch.StepTickAsync();
        Assert.Contains(report.SupervisionRecords, r => r.ModuleId == $"{firstId}-hung-async-test" && r.HealthState == SupervisionHealthState.COMMS_LOSS);
        Assert.Contains(report.EmittedEvents, e => e.AlarmCode == "SYS-902" && e.TargetEntityId == firstId);
    }

    [Fact]
    public async Task WorkFleetEmergencyEngine_MasterWorkOrderRollup_HandlesEmptyFastPathAndChildAggregation()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 8.0);

        // 1. Zero master work orders fast-path executes cleanly.
        var emptyEngine = new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels);
        await using (var orch = new SimulationOrchestrator(148003UL, 1, baseWorld, [emptyEngine], enforceWallClockWatchdog: false))
        {
            var r = await orch.StepTickAsync();
            Assert.NotNull(r.WorldState.WorkEmergency.WorkOrders);
        }

        // 2. Active non-capital master WO rolls up completed & LOTO-blocked children accurately.
        var master = new WorkOrderRecord(
            "WO-MSTR-148", "SITE-WIDE", WorkOrderSubsystem.YAW_TOWER_NACELLE, WorkOrderType.LONGEVITY_INSPECTION,
            WorkSchedulingMode.PLANNED_WINDOW, WorkOrderStatus.QUEUED, false, 0, 1000,
            DisplayTitle: "Fleet Sweep", IsMasterWorkOrder: true, IsCapitalExpansion: false, ArrivalSequence: 1, CreatedAtTick: 0);
        var childDone = new WorkOrderRecord(
            "WO-CH-1", "TUR-001", WorkOrderSubsystem.YAW_TOWER_NACELLE, WorkOrderType.LONGEVITY_INSPECTION,
            WorkSchedulingMode.PLANNED_WINDOW, WorkOrderStatus.COMPLETED, true, 0, 500,
            ParentWorkOrderId: "WO-MSTR-148", ArrivalSequence: 2, CreatedAtTick: 0);
        var childWait = new WorkOrderRecord(
            "WO-CH-2", "TUR-002", WorkOrderSubsystem.YAW_TOWER_NACELLE, WorkOrderType.LONGEVITY_INSPECTION,
            WorkSchedulingMode.PLANNED_WINDOW, WorkOrderStatus.WAITING_OFFLINE_WINDOW, true, 45, 500,
            ParentWorkOrderId: "WO-MSTR-148", ArrivalSequence: 3, CreatedAtTick: 0);

        var masterWorld = baseWorld with
        {
            WorkEmergency = baseWorld.WorkEmergency with { WorkOrders = [master, childDone, childWait] }
        };
        await using var masterOrch = new SimulationOrchestrator(148004UL, 1, masterWorld, [emptyEngine], enforceWallClockWatchdog: false);
        var rolled = await masterOrch.StepTickAsync();
        var updatedMaster = rolled.WorldState.WorkEmergency.WorkOrders!.Single(w => w.WorkOrderId == "WO-MSTR-148");
        Assert.Equal("Fleet Sweep [1/2 Done]", updatedMaster.DisplayTitle);
        Assert.Equal(WorkOrderStatus.WAITING_OFFLINE_WINDOW, updatedMaster.Status);
        Assert.Contains("1 ticket(s)", updatedMaster.GateBlockedReason);
    }
}
