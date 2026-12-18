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

namespace WindPark.Tests;

public sealed class Wave2LogisticsAndCraneTests
{
    [Fact]
    public async Task MajorComponentOrder_CreatesShipmentAndCrane_ExpediteCutsEtaAndSettlesFee_AndReleasesOnCompletion()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 7.0);

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(events: [], map: bundle.Map),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(),
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile)
        ];

        // 60 simulated minutes per tick so multi-day parts/crane countdowns complete rapidly & deterministically.
        await using var orch = new SimulationOrchestrator(51101UL, 60, world, engines, enforceWallClockWatchdog: false);

        // Park + engage LOTO on TUR-001 first
        orch.EnqueueCommand(new CommandEnvelope("park-1", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001", CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, new Dictionary<string, string>()));
        for (int i = 0; i < 6; i++) await orch.StepTickAsync();
        orch.EnqueueCommand(new CommandEnvelope("loto-1", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001", CommandType.ENGAGE_TURBINE_LOTO, new Dictionary<string, string>()));
        await orch.StepTickAsync();

        // Dispatch Heavy-Crane Major Drivetrain Overhaul (normal freight)
        orch.EnqueueCommand(new CommandEnvelope(
            "wo-major", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER,
            new Dictionary<string, string>
            {
                ["templateId"] = "ec-major-drivetrain-overhaul",
                ["resourceType"] = nameof(DispatchResourceType.EXTERNAL_CONTRACTOR),
                ["dispatchPriority"] = nameof(DispatchPriority.NORMAL),
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.DRIVETRAIN_GEARBOX),
                ["workType"] = nameof(WorkOrderType.MAJOR_COMPONENT_SWAP)
            }));
        await orch.StepTickAsync();

        var wo = Assert.Single(orch.CurrentState.WorkEmergency.WorkOrders!);
        Assert.Equal(WorkOrderStatus.WAITING_PARTS_OR_CRANE, wo.Status);
        Assert.True(wo.RequiresHeavyCrane);

        var shipBefore = Assert.Single(orch.CurrentState.WorkEmergency.SafePartsShipments);
        var craneBefore = Assert.Single(orch.CurrentState.WorkEmergency.SafeCraneBookings);
        Assert.False(shipBefore.Arrived);
        Assert.False(shipBefore.Expedited);
        Assert.Equal(CraneBookingStatus.MOBILIZING, craneBefore.Status);
        Assert.False(craneBefore.IsOffshoreJackUp);

        int etaBefore = shipBefore.DeliveryTicksRemaining;
        double cashBeforeExp = orch.CurrentState.PlantBessGrid.CashBalanceUsd;

        // Upgrade in-transit shipment to Expedited Freight!
        orch.EnqueueCommand(new CommandEnvelope(
            "exp-1", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, wo.WorkOrderId,
            CommandType.EXPEDITE_WORK_ORDER,
            new Dictionary<string, string> { ["workOrderId"] = wo.WorkOrderId }));
        await orch.StepTickAsync();
        await orch.StepTickAsync(); // 1 tick later PlantBessGridEngine settles WORK_FLEET_EMERGENCY's PARTS_EXPEDITE_FEE

        var shipAfterExp = Assert.Single(orch.CurrentState.WorkEmergency.SafePartsShipments);
        Assert.True(shipAfterExp.Expedited);
        Assert.True(shipAfterExp.DeliveryTicksRemaining < etaBefore / 2, $"Expected expedited ETA to cut roughly in half (was {etaBefore}, now {shipAfterExp.DeliveryTicksRemaining})");
        Assert.True(orch.CurrentState.PlantBessGrid.CashBalanceUsd < cashBeforeExp - 10_000.0, "Expected $18,500 expedite fee to be deducted from cash");

        // Advance until parts arrive, crane lifts, 660m overhaul + demob + return completes, and crane is released!
        for (int i = 0; i < 120; i++)
        {
            await orch.StepTickAsync();
            var curWo = orch.CurrentState.WorkEmergency.WorkOrders!.Single(o => o.WorkOrderId == wo.WorkOrderId);
            if (curWo.Status == WorkOrderStatus.COMPLETED) break;
        }

        var finalWo = orch.CurrentState.WorkEmergency.WorkOrders!.Single(o => o.WorkOrderId == wo.WorkOrderId);
        var finalShip = orch.CurrentState.WorkEmergency.SafePartsShipments.Single();
        var finalCrane = orch.CurrentState.WorkEmergency.SafeCraneBookings.Single();

        Assert.True(finalShip.Arrived);
        Assert.Equal(WorkOrderStatus.COMPLETED, finalWo.Status);
        Assert.Equal(CraneBookingStatus.RELEASED, finalCrane.Status);
    }

    [Fact]
    public async Task HighWind_TriggersCraneWeatherStandbyFees_AndOffshoreMapsBookJackUpVessel()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "virginia-atlantic-offshore");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 15.5);

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(events: [], map: bundle.Map),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(),
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile)
        ];

        await using var orch = new SimulationOrchestrator(51102UL, 60, world, engines, enforceWallClockWatchdog: false);

        // Trigger HIGH_WIND preset so CraneMobilizationAllowed == false!
        orch.EnqueueCommand(new CommandEnvelope(
            "dbg-wind", 0, CommandIssuer.DEBUG_TOOLS, EngineId.WEATHER_SITE, null,
            CommandType.DEBUG_SET_WEATHER,
            new Dictionary<string, string> { ["preset"] = "HIGH_WIND" }));

        orch.EnqueueCommand(new CommandEnvelope(
            "wo-offshore", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER,
            new Dictionary<string, string>
            {
                ["templateId"] = "ec-major-drivetrain-overhaul",
                ["resourceType"] = nameof(DispatchResourceType.EXTERNAL_CONTRACTOR),
                ["dispatchPriority"] = nameof(DispatchPriority.NORMAL),
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.DRIVETRAIN_GEARBOX),
                ["workType"] = nameof(WorkOrderType.MAJOR_COMPONENT_SWAP)
            }));

        var allAlarms = new List<string>();
        // Run 36 simulated hours (24h offshore Jack-Up mobilization + 12h sustained high-wind weather standby billing!)
        for (int i = 0; i < 36; i++)
        {
            if (i == 22)
            {
                orch.EnqueueCommand(new CommandEnvelope(
                    "dbg-wind-hold", orch.CurrentState.Tick, CommandIssuer.DEBUG_TOOLS, EngineId.WEATHER_SITE, null,
                    CommandType.DEBUG_SET_WEATHER,
                    new Dictionary<string, string> { ["preset"] = "HIGH_WIND" }));
            }
            var tick = await orch.StepTickAsync();
            allAlarms.AddRange(tick.EmittedEvents.Where(e => !string.IsNullOrWhiteSpace(e.AlarmCode)).Select(e => e.AlarmCode!));
        }

        var crane = Assert.Single(orch.CurrentState.WorkEmergency.SafeCraneBookings);
        Assert.True(crane.IsOffshoreJackUp);
        Assert.Contains("Jack-Up", crane.AssetLabel, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(CraneBookingStatus.WEATHER_STANDBY, crane.Status);
        Assert.True(crane.AccruedStandbyFeesUsd > 10_000.0, $"Expected offshore Jack-Up weather standby fees > $10k, got ${crane.AccruedStandbyFeesUsd:N2}");
        Assert.Contains("LOG-201", allAlarms);
    }
}
