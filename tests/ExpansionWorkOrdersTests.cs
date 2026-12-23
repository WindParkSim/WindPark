using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using Xunit;

namespace WindPark.Tests;

/// <summary>
/// BL-050 deterministic headless tests verifying that ordering Turbine Construction or
/// Substation Tier Upgrades spawns a live-updating Master Capital Work Order plus linked
/// per-phase child Work Orders in WorkOrders, enforces locked priority and pre-tie-in
/// cancellation cascade (releasing heavy cranes), and transitions cleanly to COMPLETED.
/// </summary>
public sealed class ExpansionWorkOrdersTests
{
    [Fact]
    public async Task TurbineConstruction_SpawnsMasterAndFourPhaseWorkOrders_AndCancelsCleanlyBeforeTieIn()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var nevada = MapPresetLoader.LoadMap(dataDir, "nevada-mojave-desert");
        var world = MapPresetLoader.CreateInitialWorld(nevada, initialWindSpeedMps: 6.5);
        // Nevada starts at Tier 0 greenfield; set SubstationTier = 1 to focus this test on Turbine 4-phase Master/Child cancellation.
        world = world with
        {
            PlantBessGrid = world.PlantBessGrid with { CashBalanceUsd = 10_000_000.0, SubstationTier = 1 }
        };

        await using var orch = new SimulationOrchestrator(
            850501UL, 1, world,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new ChaosEngine(events: [], map: nevada.Map),
                new TurbineSubsystemsEngine(turbineModels: nevada.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(activeMap: nevada.Map, turbineModels: nevada.TurbineModels),
                new PlantBessGridEngine(economyProfile: nevada.Map.EconomyProfile, marketProfile: nevada.Map.SafeMarketProfile)
            ],
            enforceWallClockWatchdog: false);

        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-ord-tur", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "SITE",
            CommandType.ORDER_NEW_TURBINE, new Dictionary<string, string>()));

        var r1 = await orch.StepTickAsync();
        var orders = r1.WorldState.WorkEmergency.WorkOrders!;
        var master = orders.Single(o => o.IsMasterWorkOrder && o.IsCapitalExpansion);
        var children = orders.Where(o => string.Equals(o.ParentWorkOrderId, master.WorkOrderId, StringComparison.OrdinalIgnoreCase))
            .OrderBy(o => o.PhaseIndex)
            .ToList();

        Assert.Equal(4, children.Count);
        Assert.Equal(1, children[0].PhaseIndex);
        Assert.Equal(4, children[3].PhaseIndex);
        Assert.Equal(WorkOrderStatus.IN_PROGRESS, children[0].Status);
        Assert.Equal(WorkOrderStatus.QUEUED, children[1].Status);

        // Attempt to change priority on Capital Expansion -> locked/ignored!
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-pri-lock", r1.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, master.TargetEntityId,
            CommandType.UPDATE_WORK_ORDER_PRIORITY,
            new Dictionary<string, string>
            {
                ["workOrderId"] = master.WorkOrderId,
                ["dispatchPriority"] = "EMERGENCY"
            }));
        var r2 = await orch.StepTickAsync();
        Assert.Equal(DispatchPriority.NORMAL, r2.WorldState.WorkEmergency.WorkOrders!.Single(o => o.WorkOrderId == master.WorkOrderId).Priority);

        // Cancel construction prior to Electrical Tie-In -> cancels Master + all 4 children & releases crane!
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-cxl-exp", r2.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, master.TargetEntityId,
            CommandType.CANCEL_WORK_ORDER,
            new Dictionary<string, string> { ["workOrderId"] = master.WorkOrderId }));
        var r3 = await orch.StepTickAsync();

        Assert.Null(r3.WorldState.WorkEmergency.ActiveConstructionProject);
        Assert.All(
            r3.WorldState.WorkEmergency.WorkOrders!.Where(o => o.IsCapitalExpansion),
            o => Assert.Equal(WorkOrderStatus.CANCELLED, o.Status));
        Assert.All(
            r3.WorldState.WorkEmergency.SafeCraneBookings.Where(c => c.WorkOrderId == master.WorkOrderId),
            c => Assert.Equal(CraneBookingStatus.RELEASED, c.Status));
    }

    [Fact]
    public async Task SubstationTierUpgrade_SpawnsMasterAndTwoPhaseOrders_SurfacesSub001LotoGate_AndCompletes()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var nebraska = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(nebraska, initialWindSpeedMps: 7.0);
        world = world with
        {
            PlantBessGrid = world.PlantBessGrid with { CashBalanceUsd = 10_000_000.0 }
        };

        await using var orch = new SimulationOrchestrator(
            850502UL, 1, world,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new ChaosEngine(events: [], map: nebraska.Map),
                new TurbineSubsystemsEngine(turbineModels: nebraska.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(activeMap: nebraska.Map, turbineModels: nebraska.TurbineModels),
                new PlantBessGridEngine(economyProfile: nebraska.Map.EconomyProfile, marketProfile: nebraska.Map.SafeMarketProfile)
            ],
            enforceWallClockWatchdog: false);

        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-sub-upg", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "SUB-001",
            CommandType.ORDER_SUBSTATION_UPGRADE, new Dictionary<string, string>()));

        var r1 = await orch.StepTickAsync();
        var orders = r1.WorldState.WorkEmergency.WorkOrders!;
        var master = orders.Single(o => o.WorkOrderId == "SUB-UPG-T2" && o.IsMasterWorkOrder);
        var p1 = orders.Single(o => o.WorkOrderId == "SUB-UPG-T2-P1");
        var p2 = orders.Single(o => o.WorkOrderId == "SUB-UPG-T2-P2");

        // Blocked on SUB-001 Electrical LOTO!
        Assert.Equal(WorkOrderStatus.WAITING_OFFLINE_WINDOW, master.Status);
        Assert.Equal(WorkOrderStatus.WAITING_OFFLINE_WINDOW, p1.Status);
        Assert.Contains("LOTO", p1.GateBlockedReason ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(WorkOrderStatus.QUEUED, p2.Status);

        // Isolate SUB-001 breaker + engage Electrical LOTO -> P1 completes, P2 runs to completion!
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-sub-open", r1.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.ISOLATE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        await orch.StepTickAsync();

        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-sub-loto", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.ENGAGE_ELECTRICAL_LOTO, new Dictionary<string, string>()));

        // Tier 2 substation upgrade takes 480 simulated minutes (8 hours) once SUB-001 LOTO is verified.
        for (int i = 0; i < 485; i++)
        {
            await orch.StepTickAsync();
        }

        Assert.Null(orch.CurrentState.WorkEmergency.ActiveSubstationUpgrade);
        Assert.Equal(2, orch.CurrentState.PlantBessGrid.SubstationTier);
        var finalOrders = orch.CurrentState.WorkEmergency.WorkOrders!;
        Assert.Equal(WorkOrderStatus.COMPLETED, finalOrders.Single(o => o.WorkOrderId == "SUB-UPG-T2").Status);
        Assert.Equal(WorkOrderStatus.COMPLETED, finalOrders.Single(o => o.WorkOrderId == "SUB-UPG-T2-P1").Status);
        Assert.Equal(WorkOrderStatus.COMPLETED, finalOrders.Single(o => o.WorkOrderId == "SUB-UPG-T2-P2").Status);
    }

    [Fact]
    public async Task NevadaGreenfield_Tier1SubstationBuildout_ProgressesTwoNoLotoPhasesOver360Minutes_AndCommissionsCleanly()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var nevada = MapPresetLoader.LoadMap(dataDir, "nevada-mojave-desert");
        // Verify Nevada map narrative reflects true greenfield Tier 0 start (BL-130).
        Assert.DoesNotContain("freshly energized substation", nevada.Map.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Tier 0 greenfield", nevada.Map.Description, StringComparison.OrdinalIgnoreCase);

        var world = MapPresetLoader.CreateInitialWorld(nevada, initialWindSpeedMps: 8.5);
        Assert.Equal(0, world.PlantBessGrid.SubstationTier);
        Assert.Empty(world.PlantBessGrid.ElectricalAssets!);
        Assert.Equal(0, world.WorkEmergency.MaxHireablePlantCrews);

        await using var orch = new SimulationOrchestrator(
            850599UL, 1, world,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new ChaosEngine(events: [], map: nevada.Map),
                new TurbineSubsystemsEngine(turbineModels: nevada.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(activeMap: nevada.Map, turbineModels: nevada.TurbineModels),
                new PlantBessGridEngine(economyProfile: nevada.Map.EconomyProfile, marketProfile: nevada.Map.SafeMarketProfile, mapMaxPads: nevada.Map.MaxPads)
            ],
            enforceWallClockWatchdog: false);

        // Order greenfield Tier 1 Substation construction.
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-nv-sub-t1", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "SUB-001",
            CommandType.ORDER_SUBSTATION_UPGRADE, new Dictionary<string, string> { ["targetTier"] = "1" }));

        var r1 = await orch.StepTickAsync();
        var active = r1.WorldState.WorkEmergency.ActiveSubstationUpgrade;
        Assert.NotNull(active);
        Assert.Equal("SUB-UPG-T1", active!.UpgradeId);
        Assert.False(active.RequiresFullSubstationLoto);
        Assert.Null(active.GateBlockedReason);
        Assert.Equal(359, active.TicksRemaining); // 360 min total minus 1 min on tick 1

        var fundedEvent = Assert.Single(r1.EmittedEvents, e => e.AlarmCode == "EXP-110");
        Assert.Contains("no LOTO required", fundedEvent.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Awaiting SUB-001", fundedEvent.Summary, StringComparison.OrdinalIgnoreCase);

        var ordersTick1 = r1.WorldState.WorkEmergency.WorkOrders!;
        var master1 = ordersTick1.Single(o => o.WorkOrderId == "SUB-UPG-T1" && o.IsMasterWorkOrder);
        var p1Tick1 = ordersTick1.Single(o => o.WorkOrderId == "SUB-UPG-T1-P1");
        var p2Tick1 = ordersTick1.Single(o => o.WorkOrderId == "SUB-UPG-T1-P2");

        // Must be visibly IN_PROGRESS in Phase 1/2 (never falsely overwritten to WAITING_OFFLINE_WINDOW / Awaiting SUB-001 LOTO).
        Assert.Equal(WorkOrderStatus.IN_PROGRESS, master1.Status);
        Assert.Equal(1, master1.PhaseIndex);
        Assert.Contains("Phase 1/2", master1.DisplayTitle, StringComparison.Ordinal);
        Assert.Equal("EXT-HV", master1.AssignedUnitCallsign);
        Assert.Null(master1.GateBlockedReason);

        Assert.Equal(WorkOrderStatus.IN_PROGRESS, p1Tick1.Status);
        Assert.False(p1Tick1.RequiresLoto);
        Assert.Equal("EXT-HV", p1Tick1.AssignedUnitCallsign);
        Assert.Null(p1Tick1.GateBlockedReason);

        Assert.Equal(WorkOrderStatus.QUEUED, p2Tick1.Status);
        Assert.False(p2Tick1.RequiresLoto);

        // Advance to minute 185 (past Phase 1/2 midpoint of 180 min) -> Phase 1 completed, Phase 2 IN_PROGRESS!
        for (int i = 0; i < 184; i++)
        {
            await orch.StepTickAsync();
        }
        var ordersMid = orch.CurrentState.WorkEmergency.WorkOrders!;
        Assert.Equal(WorkOrderStatus.IN_PROGRESS, ordersMid.Single(o => o.WorkOrderId == "SUB-UPG-T1").Status);
        Assert.Equal(2, ordersMid.Single(o => o.WorkOrderId == "SUB-UPG-T1").PhaseIndex);
        Assert.Contains("Phase 2/2", ordersMid.Single(o => o.WorkOrderId == "SUB-UPG-T1").DisplayTitle, StringComparison.Ordinal);
        Assert.Equal(WorkOrderStatus.COMPLETED, ordersMid.Single(o => o.WorkOrderId == "SUB-UPG-T1-P1").Status);
        Assert.Equal(WorkOrderStatus.IN_PROGRESS, ordersMid.Single(o => o.WorkOrderId == "SUB-UPG-T1-P2").Status);
        Assert.Equal(0, orch.CurrentState.PlantBessGrid.SubstationTier); // Still building until minute 360

        // Finish remaining 175 minutes (+2 buffer ticks) -> Tier 1 Substation commissioned cleanly!
        bool sawCommissionEvent = false;
        for (int i = 0; i < 177; i++)
        {
            var rep = await orch.StepTickAsync();
            if (rep.EmittedEvents.Any(e => e.AlarmCode == "EXP-111"))
            {
                sawCommissionEvent = true;
            }
        }

        Assert.True(sawCommissionEvent, "Expected EXP-111 commissioning event on Tier 1 completion.");
        Assert.Null(orch.CurrentState.WorkEmergency.ActiveSubstationUpgrade);
        Assert.Equal(1, orch.CurrentState.PlantBessGrid.SubstationTier);
        Assert.Contains(orch.CurrentState.PlantBessGrid.ElectricalAssets!, a => a.AssetId == "SUB-001");
        Assert.Contains(orch.CurrentState.PlantBessGrid.ElectricalAssets!, a => a.AssetId == "GEN-001");
        Assert.Equal(4, orch.CurrentState.WorkEmergency.MaxHireablePlantCrews);

        var finalOrders = orch.CurrentState.WorkEmergency.WorkOrders!;
        Assert.Equal(WorkOrderStatus.COMPLETED, finalOrders.Single(o => o.WorkOrderId == "SUB-UPG-T1").Status);
        Assert.Equal(WorkOrderStatus.COMPLETED, finalOrders.Single(o => o.WorkOrderId == "SUB-UPG-T1-P1").Status);
        Assert.Equal(WorkOrderStatus.COMPLETED, finalOrders.Single(o => o.WorkOrderId == "SUB-UPG-T1-P2").Status);
    }

    [Fact]
    public async Task Tier1PlantWideDispatch_ExpandsIntoMasterAndPerUnitChildren_RollsUpProgress_AndCascadesCancel()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var nebraska = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(nebraska, initialWindSpeedMps: 7.5);
        int turbineCount = world.TurbineFleet.Turbines.Count;
        Assert.True(turbineCount >= 4);

        await using var orch = new SimulationOrchestrator(
            850511UL, 1, world,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new ChaosEngine(events: [], map: nebraska.Map),
                new TurbineSubsystemsEngine(turbineModels: nebraska.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(activeMap: nebraska.Map, turbineModels: nebraska.TurbineModels),
                new PlantBessGridEngine(economyProfile: nebraska.Map.EconomyProfile, marketProfile: nebraska.Map.SafeMarketProfile)
            ],
            enforceWallClockWatchdog: false);

        // 1. Dispatch Tier-1 Plant-Wide Fleet Compliance Sweep -> expands into 1 Master + N child turbine tickets!
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-pw-fleet-comp", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "SITE-WIDE",
            CommandType.CREATE_WORK_ORDER,
            new Dictionary<string, string>
            {
                ["templateId"] = "pw-fleet-compliance-sweep",
                ["targetTier"] = "PLANT_WIDE",
                ["responderGroup"] = "PLANT_WORKFORCE",
                ["jobActionType"] = "COMP",
                ["dispatchPriority"] = "SCHEDULE",
                ["scheduledLeadDays"] = "3"
            }));

        var r1 = await orch.StepTickAsync();
        var orders = r1.WorldState.WorkEmergency.WorkOrders!;
        var master = orders.Single(o => o.IsMasterWorkOrder && o.TargetTier == DispatchTargetTier.PLANT_WIDE);
        var children = orders.Where(o => string.Equals(o.ParentWorkOrderId, master.WorkOrderId, StringComparison.OrdinalIgnoreCase)).ToList();

        Assert.Equal("SITE-WIDE", master.TargetEntityId);
        Assert.Equal(turbineCount, children.Count);
        Assert.Equal(DispatchResponderGroup.PLANT_WORKFORCE, master.ResponderGroup);
        Assert.Equal(DispatchJobActionType.INSP, master.JobActionType);
        Assert.Contains($"[0/{turbineCount} Done]", master.DisplayTitle ?? string.Empty);

        // 2. Cancelling the Master cascades cancellation cleanly to every unstarted child ticket!
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-pw-cxl", r1.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "SITE-WIDE",
            CommandType.CANCEL_WORK_ORDER,
            new Dictionary<string, string> { ["workOrderId"] = master.WorkOrderId }));

        var r2 = await orch.StepTickAsync();
        var finalMaster = r2.WorldState.WorkEmergency.WorkOrders!.Single(o => o.WorkOrderId == master.WorkOrderId);
        var finalChildren = r2.WorldState.WorkEmergency.WorkOrders!
            .Where(o => string.Equals(o.ParentWorkOrderId, master.WorkOrderId, StringComparison.OrdinalIgnoreCase))
            .ToList();

        Assert.Equal(WorkOrderStatus.CANCELLED, finalMaster.Status);
        Assert.All(finalChildren, c => Assert.Equal(WorkOrderStatus.CANCELLED, c.Status));
    }
}
