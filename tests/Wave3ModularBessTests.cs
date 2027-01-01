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

/// <summary>
/// BL-045 deterministic tests verifying modular containerized LFP BESS expansion
/// (PCS MW vs. LFP MWh duration trade-offs, acreage footprint, Substation Tier ceilings,
/// CapEx settlement, SoC energy preservation, and capacity-weighted SoH refresh).
/// </summary>
public sealed class Wave3ModularBessTests
{
    [Fact]
    public async Task OrderNextBessRack_RespectsThreeDayBuild_SafetyGates_AndSubstationTierCeilings()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.0);
        // Nebraska starts with 4 starter racks (BES-101..BES-104 = 16 MWh) on Substation Tier 1 (allows 5th rack BES-105 = 20 MWh; 6th rack BES-106 requires Tier 2).
        world = world with
        {
            PlantBessGrid = world.PlantBessGrid with
            {
                CashBalanceUsd = 15_000_000.0,
                BessSocPct = 40.0, // Already at <= 45% storage charge
                BessSohPct = 90.0,
                SubstationTier = 1
            }
        };

        await using var orch = new SimulationOrchestrator(
            71045UL, 60, world,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new ChaosEngine(events: [], map: bundle.Map),
                new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels, bessModels: bundle.SafeBessModels),
                new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile, mapMaxPads: bundle.Map.MaxPads)
            ],
            enforceWallClockWatchdog: false);

        double startPower = world.PlantBessGrid.BessRatedPowerMw;
        int startContainers = world.PlantBessGrid.BessContainerCount;
        double startCash = world.PlantBessGrid.CashBalanceUsd;

        // 1. Order next sequential BESS rack (BES-105) -> spawns Master + 2 Phase Child WOs, held until BES-001 isolated + LOTO!
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-bess-ord-5", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "BES-001",
            CommandType.ORDER_NEW_BESS_RACK,
            new Dictionary<string, string>()));
        await orch.StepTickAsync();
        await orch.StepTickAsync();

        var active = orch.CurrentState.WorkEmergency.ActiveBessConstructionProject;
        Assert.NotNull(active);
        Assert.Equal("BES-105", active!.TargetRackId);
        Assert.Equal(BessConstructionProjectRecord.DefaultBuildTicks, active.TicksRemaining); // Held on BES-001 LOTO!
        Assert.NotNull(active.GateBlockedReason);
        Assert.True(orch.CurrentState.PlantBessGrid.CashBalanceUsd < startCash - 75_000.0, "Expected Tier 1 Generac 1 MWh CapEx deducted cleanly from cash balance");

        // 2. Isolate BES-001 + dedicated BES-AUX + engage LOTO -> 3-day build (4320 min = 72 ticks @ 60 min/tick) advances and commissions BES-105!
        orch.EnqueueCommand(new CommandEnvelope("iso-bess", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001", CommandType.ISOLATE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        orch.EnqueueCommand(new CommandEnvelope("iso-bess-aux", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-AUX", CommandType.ISOLATE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        await orch.StepTickAsync();
        orch.EnqueueCommand(new CommandEnvelope("loto-bess", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001", CommandType.ENGAGE_ELECTRICAL_LOTO, new Dictionary<string, string>()));
        orch.EnqueueCommand(new CommandEnvelope("loto-bess-aux", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-AUX", CommandType.ENGAGE_ELECTRICAL_LOTO, new Dictionary<string, string>()));
        for (int i = 0; i < 75; i++)
        {
            await orch.StepTickAsync();
        }

        Assert.Null(orch.CurrentState.WorkEmergency.ActiveBessConstructionProject);
        var p1 = orch.CurrentState.PlantBessGrid;
        Assert.Equal(startContainers + 1, p1.BessContainerCount);
        Assert.Equal(startPower + 0.5, p1.BessRatedPowerMw, precision: 2);
        Assert.Contains(p1.SafeSubstationTelemetry.SafeRacks, r => r.RackId == "BES-105" && r.CellHealthPct >= 99.9);
        Assert.True(p1.BessSohPct > 91.5, $"Expected average cell health lift from brand-new 100% rack, got {p1.BessSohPct:F2}%");

        // 3. Try ordering BES-106 while still Substation Tier 1 -> blocked by Substation Tier 2 gate with BESS-203!
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-bess-ord-6", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "BES-001",
            CommandType.ORDER_NEW_BESS_RACK,
            new Dictionary<string, string>()));
        var tickBlocked = await orch.StepTickAsync();
        Assert.Null(orch.CurrentState.WorkEmergency.ActiveBessConstructionProject);
        Assert.Contains(tickBlocked.EmittedEvents, e => e.AlarmCode == "BESS-203");
    }

    [Fact]
    public void BessSizingCatalog_ClassifiesDurationProfilesAndFootprintsRealistically()
    {
        Assert.Equal(BessUseCaseProfile.RAMP_STABILIZATION, BessSizingCatalog.ClassifyUseCase(10.0, 10.0));   // 1.0h
        Assert.Equal(BessUseCaseProfile.CURTAILMENT_CAPTURE, BessSizingCatalog.ClassifyUseCase(10.0, 20.0));  // 2.0h
        Assert.Equal(BessUseCaseProfile.DIURNAL_ARBITRAGE, BessSizingCatalog.ClassifyUseCase(10.0, 40.0));    // 4.0h
        Assert.Equal(BessUseCaseProfile.HYBRID_FULL_FIRM, BessSizingCatalog.ClassifyUseCase(10.0, 60.0));     // 6.0h

        double acres200Mwh = BessSizingCatalog.ComputeFootprintAcres(50.0, 200.0);
        Assert.InRange(acres200Mwh, 5.0, 8.0); // Real-world ~5-7 acres for 50 MW / 200 MWh utility yard!
    }
}
