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

public sealed class Wave2FarmExpansionTests
{
    [Fact]
    public async Task NevadaFromScratch_OrderNewTurbine_CompletesFourStages_CommissionsTur001WithSensorsAndGeneratesMw()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nevada-mojave-desert");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.0);
        // Nevada FROM_SCRATCH starts with zero infrastructure: Tier 0 substation, 0 turbines, 0 BESS, 0 plant crews, 0 electrical assets!
        Assert.Empty(world.TurbineFleet.Turbines);
        Assert.Equal(0, world.PlantBessGrid.SubstationTier);
        Assert.Equal(0.0, world.PlantBessGrid.BessRatedPowerMw);
        Assert.Equal(0.0, world.PlantBessGrid.BessCapacityMwh);
        Assert.Empty(world.PlantBessGrid.ElectricalAssets!);
        Assert.Equal(0, world.WorkEmergency.MaxHireablePlantCrews);
        Assert.DoesNotContain(world.WorkEmergency.CrewRoster!, c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE);

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(events: [], map: bundle.Map),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile, mapMaxPads: bundle.Map.MaxPads)
        ];

        // 60 min/tick so 12h construction crane mobilization completes quickly and deterministically.
        await using var orch = new SimulationOrchestrator(54101UL, 60, world, engines, enforceWallClockWatchdog: false);

        double cashBefore = orch.CurrentState.PlantBessGrid.CashBalanceUsd;
        string modelId = bundle.Map.AvailableTurbineModels[0];

        // Attempting to build a turbine OR BESS rack at Tier 0 MUST be rejected until Tier 1 Substation is built!
        orch.EnqueueCommand(new CommandEnvelope(
            "ord-nv-blocked", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "SITE",
            CommandType.ORDER_NEW_TURBINE,
            new Dictionary<string, string> { ["modelId"] = modelId }));
        orch.EnqueueCommand(new CommandEnvelope(
            "bess-nv-blocked", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "BES-001",
            CommandType.ORDER_NEW_BESS_RACK,
            new Dictionary<string, string>()));
        var blockedRep = await orch.StepTickAsync();
        Assert.Null(orch.CurrentState.WorkEmergency.ActiveConstructionProject);
        Assert.Null(orch.CurrentState.WorkEmergency.ActiveBessConstructionProject);
        Assert.Contains(blockedRep.EmittedEvents, e => e.AlarmCode == "EXP-203");
        Assert.Contains(blockedRep.EmittedEvents, e => e.AlarmCode == "BESS-203");

        // Build greenfield Tier 1 Substation first (no LOTO required when Tier 0).
        orch.EnqueueCommand(new CommandEnvelope(
            "sub-nv-t1", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "SUB-001",
            CommandType.ORDER_SUBSTATION_UPGRADE,
            new Dictionary<string, string> { ["targetTier"] = "1" }));
        for (int i = 0; i < 30; i++)
        {
            await orch.StepTickAsync();
            if (orch.CurrentState.PlantBessGrid.SubstationTier >= 1
                && orch.CurrentState.WorkEmergency.ActiveSubstationUpgrade is null) break;
        }
        Assert.Equal(1, orch.CurrentState.PlantBessGrid.SubstationTier);
        Assert.Equal(4, orch.CurrentState.WorkEmergency.MaxHireablePlantCrews);

        // Contractor hands over newly built greenfield Tier 1 Substation with ONLY SUB-001 (OPEN + LOTO).
        // Feeders FDR-001/002+ appear dynamically with their first turbines, and UPS/ATS/GEN are built independently (BL-133).
        var tier1Assets = orch.CurrentState.PlantBessGrid.ElectricalAssets!;
        Assert.Contains(tier1Assets, a => a.AssetId == "SUB-001" && !a.BreakerClosed && a.LotoLocked);
        Assert.DoesNotContain(tier1Assets, a => a.AssetId == "GEN-001");
        Assert.DoesNotContain(tier1Assets, a => a.AssetId == "FDR-001");
        Assert.DoesNotContain(tier1Assets, a => a.AssetId == "FDR-002");
        Assert.Equal(AuxBusSource.DE_ENERGIZED, orch.CurrentState.PlantBessGrid.AuxBusSource);

        // Build UPS-001 + ATS-001 to supply sensor-verified control power to SUB-001 (zero 0 V stopgap!).
        orch.EnqueueCommand(new CommandEnvelope("bld-ups", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "UPS-001", CommandType.ORDER_PLANT_UPGRADE, new Dictionary<string, string> { ["upgradeId"] = "BUILD_UPS_001" }));
        orch.EnqueueCommand(new CommandEnvelope("bld-ats", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "ATS-001", CommandType.ORDER_PLANT_UPGRADE, new Dictionary<string, string> { ["upgradeId"] = "BUILD_ATS_001" }));
        for (int i = 0; i < 6; i++)
        {
            await orch.StepTickAsync();
        }
        orch.EnqueueCommand(new CommandEnvelope("loto-off-ups", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "UPS-001", CommandType.REMOVE_ELECTRICAL_LOTO, new Dictionary<string, string>()));
        orch.EnqueueCommand(new CommandEnvelope("loto-off-ats", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "ATS-001", CommandType.REMOVE_ELECTRICAL_LOTO, new Dictionary<string, string>()));
        orch.EnqueueCommand(new CommandEnvelope("loto-off-sub", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001", CommandType.REMOVE_ELECTRICAL_LOTO, new Dictionary<string, string>()));
        await orch.StepTickAsync();
        await orch.StepTickAsync();
        await orch.StepTickAsync();

        orch.EnqueueCommand(new CommandEnvelope("start-ups", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "UPS-001", CommandType.SET_AUX_UNIT_MODE, new Dictionary<string, string> { ["mode"] = "START_RUN" }));
        await orch.StepTickAsync();
        await orch.StepTickAsync();
        orch.EnqueueCommand(new CommandEnvelope("close-ups", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "UPS-001", CommandType.RESTORE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        await orch.StepTickAsync();
        orch.EnqueueCommand(new CommandEnvelope("close-ats", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "ATS-001", CommandType.RESTORE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        await orch.StepTickAsync();

        // Operator closes SUB-001 onto live 138 kV utility grid -> energizes station aux bus.
        orch.EnqueueCommand(new CommandEnvelope("close-sub", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001", CommandType.RESTORE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        await orch.StepTickAsync();
        await orch.StepTickAsync();
        Assert.Equal(AuxBusSource.GRID_STATION_SERVICE, orch.CurrentState.PlantBessGrid.AuxBusSource);

        // Now ordering Pad #1 (TUR-001) and first sequential BESS rack (BES-101, 3-day build) succeed cleanly!
        orch.EnqueueCommand(new CommandEnvelope(
            "ord-nv-1", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "SITE",
            CommandType.ORDER_NEW_TURBINE,
            new Dictionary<string, string> { ["modelId"] = modelId }));
        orch.EnqueueCommand(new CommandEnvelope(
            "bess-nv-1", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "BES-001",
            CommandType.ORDER_NEW_BESS_RACK,
            new Dictionary<string, string>()));
        await orch.StepTickAsync();

        var activeProj = orch.CurrentState.WorkEmergency.ActiveConstructionProject;
        Assert.NotNull(activeProj);
        Assert.Equal("TUR-001", activeProj!.TurbineId);
        Assert.Equal(ConstructionStage.FOUNDATION_STAGING, activeProj.Stage);
        Assert.Single(orch.CurrentState.WorkEmergency.SafeCraneBookings, c => c.WorkOrderId == "CONSTR-TUR-001");
        var activeBessProj = orch.CurrentState.WorkEmergency.ActiveBessConstructionProject;
        Assert.NotNull(activeBessProj);
        Assert.Equal("BES-101", activeBessProj!.TargetRackId);

        // Advance through all 4 turbine construction stages AND the 1.5-day (36h) BESS rack build + 20-tick demob!
        for (int i = 0; i < 80; i++)
        {
            await orch.StepTickAsync();
        }

        Assert.Null(orch.CurrentState.WorkEmergency.ActiveConstructionProject);
        Assert.Null(orch.CurrentState.WorkEmergency.ActiveBessConstructionProject);
        Assert.Single(orch.CurrentState.PlantBessGrid.SafeSubstationTelemetry.SafeRacks, r => r.RackId == "BES-101");
        Assert.Equal(0.50, orch.CurrentState.PlantBessGrid.BessRatedPowerMw, precision: 2);
        Assert.Equal(1.0, orch.CurrentState.PlantBessGrid.BessCapacityMwh, precision: 2);
        Assert.Contains(orch.CurrentState.PlantBessGrid.ElectricalAssets!, a => a.AssetId == "BES-001" && !a.BreakerClosed && a.LotoLocked);
        Assert.True(orch.CurrentState.PlantBessGrid.CashBalanceUsd < cashBefore - 500_000.0, "Expected turbine CapEx to be deducted");

        // Contractor hands over newly built TUR-001 parked, breaker OPEN, and IN LOTO (0 MW until operator brings it online)!
        var tur1 = Assert.Single(orch.CurrentState.TurbineFleet.Turbines);
        Assert.Equal("TUR-001", tur1.TurbineId);
        Assert.Equal(modelId, tur1.ModelId);
        Assert.NotEmpty(tur1.Sensors!);
        Assert.True(tur1.LotoLocked);
        Assert.False(tur1.BreakerClosed);
        Assert.True(tur1.ParkedByOperator);
        Assert.Equal(TurbineOperationalState.LOTO_MAINTENANCE, tur1.OperationalState);
        Assert.Equal(0.0, tur1.ActivePowerMw);

        // Operator removes LOTO on FDR-001 and TUR-001 (3-tick physical verification), closes FDR-001, and spins up TUR-001 -> synchronizes and generates MW!
        orch.EnqueueCommand(new CommandEnvelope("loto-off-fdr1", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "FDR-001", CommandType.REMOVE_ELECTRICAL_LOTO, new Dictionary<string, string>()));
        orch.EnqueueCommand(new CommandEnvelope("loto-off-tur1", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001", CommandType.REMOVE_TURBINE_LOTO, new Dictionary<string, string>()));
        await orch.StepTickAsync();
        await orch.StepTickAsync();
        await orch.StepTickAsync();
        orch.EnqueueCommand(new CommandEnvelope("close-fdr1", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "FDR-001", CommandType.RESTORE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        await orch.StepTickAsync();
        orch.EnqueueCommand(new CommandEnvelope("start-tur1", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001", CommandType.COMMAND_TURBINE_RESTART, new Dictionary<string, string>()));
        for (int i = 0; i < 6; i++)
        {
            await orch.StepTickAsync();
        }
        tur1 = Assert.Single(orch.CurrentState.TurbineFleet.Turbines);
        Assert.False(tur1.LotoLocked);
        Assert.True(tur1.BreakerClosed);
        Assert.True(tur1.ActivePowerMw > 0.0, $"Expected operator-energized TUR-001 to generate MW, got {tur1.ActivePowerMw}");

        var crane = Assert.Single(orch.CurrentState.WorkEmergency.SafeCraneBookings);
        Assert.Equal(CraneBookingStatus.RELEASED, crane.Status);
    }

    [Fact]
    public async Task NebraskaExpansion_EnforcesLotoCorridorAndTieInGates_ProvisionsDynamicFeeder_AndUpgradesSubstationTierTo10Crews()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 8.0);
        Assert.Equal(6, world.TurbineFleet.Turbines.Count);
        Assert.Equal(1, world.PlantBessGrid.SubstationTier);
        Assert.Equal(5, world.WorkEmergency.MaxHireablePlantCrews);

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(events: [], map: bundle.Map),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile)
        ];

        await using var orch = new SimulationOrchestrator(54102UL, 60, world, engines, enforceWallClockWatchdog: false);

        // Grant CapEx budget for Pad #7 + Substation Tier 2 upgrade
        orch.EnqueueCommand(new CommandEnvelope(
            "dbg-cash", 0, CommandIssuer.DEBUG_TOOLS, EngineId.PLANT_BESS_GRID, null,
            CommandType.DEBUG_GRID_ECONOMY_OVERRIDE,
            new Dictionary<string, string> { ["action"] = "SET_CASH", ["value"] = "15000000" }));
        await orch.StepTickAsync();

        // Order Pad #7 (TUR-007 on FDR-003)
        orch.EnqueueCommand(new CommandEnvelope(
            "ord-ne-7", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "SITE",
            CommandType.ORDER_NEW_TURBINE,
            new Dictionary<string, string> { ["modelId"] = "geared-dfig-3mw" }));
        await orch.StepTickAsync();

        var proj = orch.CurrentState.WorkEmergency.ActiveConstructionProject!;
        Assert.Equal("TUR-007", proj.TurbineId);
        Assert.Equal(ConstructionStage.FOUNDATION_STAGING, proj.Stage);

        // If adjacent LOTO units exist, Foundation MUST hold until we Park + LOTO them!
        if (proj.RequiredAdjacentLotoUnitIds.Count > 0)
        {
            await orch.StepTickAsync();
            Assert.NotNull(orch.CurrentState.WorkEmergency.ActiveConstructionProject!.GateBlockedReason);
            Assert.Equal(ConstructionStage.FOUNDATION_STAGING, orch.CurrentState.WorkEmergency.ActiveConstructionProject!.Stage);

            foreach (string uid in proj.RequiredAdjacentLotoUnitIds)
            {
                orch.EnqueueCommand(new CommandEnvelope($"park-{uid}", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, uid, CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, new Dictionary<string, string>()));
            }
            for (int i = 0; i < 20 && proj.RequiredAdjacentLotoUnitIds.Any(id => !orch.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == id).ParkedByOperator); i++)
            {
                await orch.StepTickAsync();
            }
            foreach (string uid in proj.RequiredAdjacentLotoUnitIds)
            {
                orch.EnqueueCommand(new CommandEnvelope($"loto-{uid}", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, uid, CommandType.ENGAGE_TURBINE_LOTO, new Dictionary<string, string>()));
            }
            await orch.StepTickAsync();
        }

        // Park corridor units too so Stage 2 advances cleanly
        foreach (string uid in proj.RequiredCorridorShutdownUnitIds.Except(proj.RequiredAdjacentLotoUnitIds, StringComparer.OrdinalIgnoreCase))
        {
            orch.EnqueueCommand(new CommandEnvelope($"park-c-{uid}", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, uid, CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, new Dictionary<string, string>()));
        }

        // Advance until Stage 4 (ELECTRICAL_TIE_IN), where full-farm outage gate holds until SUB-001 opens!
        for (int i = 0; i < 35; i++)
        {
            await orch.StepTickAsync();
            if (orch.CurrentState.WorkEmergency.ActiveConstructionProject?.Stage == ConstructionStage.ELECTRICAL_TIE_IN)
            {
                break;
            }
        }

        Assert.Equal(ConstructionStage.ELECTRICAL_TIE_IN, orch.CurrentState.WorkEmergency.ActiveConstructionProject?.Stage);
        // Step once more while SUB-001 is closed -> still gated!
        await orch.StepTickAsync();
        Assert.NotNull(orch.CurrentState.WorkEmergency.ActiveConstructionProject?.GateBlockedReason);

        // Open SUB-001 POI breaker -> tie-in completes, enters 20-tick demob, & commissions TUR-007!
        orch.EnqueueCommand(new CommandEnvelope("iso-sub", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001", CommandType.ISOLATE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        for (int i = 0; i < 30; i++) await orch.StepTickAsync();

        Assert.Null(orch.CurrentState.WorkEmergency.ActiveConstructionProject);
        Assert.Equal(7, orch.CurrentState.TurbineFleet.Turbines.Count);
        var tur7 = orch.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-007");
        Assert.NotEmpty(tur7.Sensors!);
        Assert.Contains(orch.CurrentState.PlantBessGrid.ElectricalAssets!, a => a.AssetId == tur7.FeederId);

        // Now order Substation Tier 2 upgrade (SUB-001 is already open; engage Electrical LOTO!)
        orch.EnqueueCommand(new CommandEnvelope("upg-sub-2", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "SUB-001", CommandType.ORDER_SUBSTATION_UPGRADE, new Dictionary<string, string>()));
        orch.EnqueueCommand(new CommandEnvelope("loto-sub", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001", CommandType.ENGAGE_ELECTRICAL_LOTO, new Dictionary<string, string>()));
        for (int i = 0; i < 10; i++) await orch.StepTickAsync();

        Assert.Null(orch.CurrentState.WorkEmergency.ActiveSubstationUpgrade);
        Assert.Equal(2, orch.CurrentState.PlantBessGrid.SubstationTier);
        Assert.Equal(10, orch.CurrentState.WorkEmergency.MaxHireablePlantCrews);
    }

    [Fact]
    public async Task SubstationProgression_EnforcesSequentialOrder_AndScalesCapsAndPricingByMapSize()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var nebraska = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var utah = MapPresetLoader.LoadMap(dataDir, "utah-redrock-canyon");
        var virginia = MapPresetLoader.LoadMap(dataDir, "virginia-atlantic-offshore");
        var california = MapPresetLoader.LoadMap(dataDir, "california-coastal-basin");

        // 1. Exact Nebraska 48-pad baseline: Crews 5/10/15/25, Turbines 10/20/30/48, BESS 20/36/64/96 MWh.
        Assert.Equal(5, ExpansionPricingPolicy.GetMaxHireablePlantCrewsForTier(1, 48));
        Assert.Equal(10, ExpansionPricingPolicy.GetMaxHireablePlantCrewsForTier(2, 48));
        Assert.Equal(15, ExpansionPricingPolicy.GetMaxHireablePlantCrewsForTier(3, 48));
        Assert.Equal(25, ExpansionPricingPolicy.GetMaxHireablePlantCrewsForTier(4, 48));

        Assert.Equal(10, ExpansionPricingPolicy.GetMaxTurbinesForTier(1, 48));
        Assert.Equal(20, ExpansionPricingPolicy.GetMaxTurbinesForTier(2, 48));
        Assert.Equal(30, ExpansionPricingPolicy.GetMaxTurbinesForTier(3, 48));
        Assert.Equal(48, ExpansionPricingPolicy.GetMaxTurbinesForTier(4, 48));

        Assert.Equal(20.0, ExpansionPricingPolicy.GetMaxBessCeilingsForTier(1, 48).MaxEnergyMwh);
        Assert.Equal(36.0, ExpansionPricingPolicy.GetMaxBessCeilingsForTier(2, 48).MaxEnergyMwh);
        Assert.Equal(64.0, ExpansionPricingPolicy.GetMaxBessCeilingsForTier(3, 48).MaxEnergyMwh);
        Assert.Equal(96.0, ExpansionPricingPolicy.GetMaxBessCeilingsForTier(4, 48).MaxEnergyMwh);

        // 2. Smaller 24-pad Utah scales down caps and prices proportionally; offshore Virginia costs more per tier.
        Assert.True(ExpansionPricingPolicy.GetMaxTurbinesForTier(1, utah.Map.MaxPads) < 10);
        Assert.True(ExpansionPricingPolicy.GetMaxBessCeilingsForTier(4, utah.Map.MaxPads).MaxEnergyMwh < 96.0);
        Assert.True(ExpansionPricingPolicy.ComputeSubstationUpgradeCapexUsd(2, utah.Map) < ExpansionPricingPolicy.ComputeSubstationUpgradeCapexUsd(2, nebraska.Map));
        Assert.True(ExpansionPricingPolicy.ComputeSubstationUpgradeCapexUsd(2, virginia.Map) / virginia.Map.MaxPads > ExpansionPricingPolicy.ComputeSubstationUpgradeCapexUsd(2, nebraska.Map) / nebraska.Map.MaxPads);

        // 3. California Aged Legacy Farm (18 starter units on 24 pads) starts at Tier 3 with Tier 4 as final upgrade.
        var caWorld = MapPresetLoader.CreateInitialWorld(california);
        Assert.Equal(3, caWorld.PlantBessGrid.SubstationTier);
        Assert.Equal(18, caWorld.TurbineFleet.Turbines.Count);

        // 4. Engine strictly blocks skipping Substation Tiers (e.g., Tier 2 -> Tier 4 without building Tier 3)!
        var neWorld = MapPresetLoader.CreateInitialWorld(nebraska);
        neWorld = neWorld with
        {
            PlantBessGrid = neWorld.PlantBessGrid with { SubstationTier = 2, CashBalanceUsd = 20_000_000.0 }
        };
        await using var orch = new SimulationOrchestrator(
            54199UL, 1, neWorld,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new WorkFleetEmergencyEngine(activeMap: nebraska.Map, turbineModels: nebraska.TurbineModels),
                new PlantBessGridEngine(economyProfile: nebraska.Map.EconomyProfile, marketProfile: nebraska.Map.SafeMarketProfile, mapMaxPads: nebraska.Map.MaxPads)
            ],
            enforceWallClockWatchdog: false);

        orch.EnqueueCommand(new CommandEnvelope(
            "skip-t4", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "SUB-001",
            CommandType.ORDER_SUBSTATION_UPGRADE,
            new Dictionary<string, string> { ["targetTier"] = "4" }));
        var rep = await orch.StepTickAsync();
        Assert.Null(orch.CurrentState.WorkEmergency.ActiveSubstationUpgrade);
        Assert.Contains(rep.EmittedEvents, e => e.AlarmCode == "EXP-204");
        Assert.Equal(2, orch.CurrentState.PlantBessGrid.SubstationTier);
    }
}
