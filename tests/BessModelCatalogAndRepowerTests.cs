using WindPark.Adapters.Catalog;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Core.Rng;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using WindPark.Persistence;
using Xunit;

namespace WindPark.Tests;

public sealed class BessModelCatalogAndRepowerTests
{
    private static readonly string[] AllEightMapIds =
    [
        "nebraska-great-plains",
        "nevada-mojave-desert",
        "texas-high-plains",
        "california-coastal-basin",
        "michigan-upper-peninsula",
        "colorado-front-range",
        "utah-redrock-canyon",
        "virginia-atlantic-offshore"
    ];

    [Fact]
    public void AllEightMaps_SatisfySubstationBessCeilingsAndTierModelUnlocks()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var models = MapPresetLoader.DiscoverAllBessModels(dataDir);
        var generac = models[BessModelPreset.Legacy1MwhId];
        var megapack = models[BessModelPreset.Standard4MwhId];
        var envision = models[BessModelPreset.HighDensity8MwhId];

        foreach (string mapId in AllEightMapIds)
        {
            var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
            var world = MapPresetLoader.CreateInitialWorld(bundle);
            int tier = world.PlantBessGrid.SubstationTier;
            var racks = world.PlantBessGrid.SafeSubstationTelemetry.SafeRacks;
            double starterMwh = racks.Sum(static r => r.NominalCapacityKwh) / 1000.0;
            double starterMw = racks.Sum(static r => r.NominalPowerMw);

            Assert.Contains(BessModelPreset.Legacy1MwhId, bundle.Map.SafeAvailableBessModels);
            Assert.Contains(BessModelPreset.Standard4MwhId, bundle.Map.SafeAvailableBessModels);
            Assert.Contains(BessModelPreset.HighDensity8MwhId, bundle.Map.SafeAvailableBessModels);

            if (tier > 0)
            {
                var (maxMw, maxMwh, _) = ExpansionPricingPolicy.GetMaxBessCeilingsForTier(
                    tier,
                    bundle.Map.MaxPads,
                    starterFloorMwh: bundle.Map.StartingBessConfig.CapacityMwh,
                    starterFloorMw: bundle.Map.StartingBessConfig.RatedPowerMw);

                Assert.True(starterMwh <= maxMwh + 0.01, $"{mapId}: starter {starterMwh:F1} MWh exceeds T{tier} ceiling {maxMwh:F1} MWh");
                Assert.True(starterMw <= maxMw + 0.01, $"{mapId}: starter {starterMw:F1} MW exceeds T{tier} ceiling {maxMw:F1} MW");
            }

            // Tier unlock ladder check (using zero projected delta so only tier gate is tested).
            Assert.False(ExpansionPricingPolicy.CheckBessModelEligibility(generac, bundle.Map, 0, 1.0, 0.5).Eligible);
            Assert.True(ExpansionPricingPolicy.CheckBessModelEligibility(generac, bundle.Map, 1, 1.0, 0.5).Eligible);
            Assert.False(ExpansionPricingPolicy.CheckBessModelEligibility(megapack, bundle.Map, 1, 4.0, 1.0).Eligible);
            Assert.True(ExpansionPricingPolicy.CheckBessModelEligibility(megapack, bundle.Map, 2, 4.0, 1.0).Eligible);
            Assert.False(ExpansionPricingPolicy.CheckBessModelEligibility(envision, bundle.Map, 2, 8.0, 2.0).Eligible);
            Assert.True(ExpansionPricingPolicy.CheckBessModelEligibility(envision, bundle.Map, 3, 8.0, 2.0).Eligible);
        }
    }

    [Fact]
    public void CaliforniaStarterYard_StartsWithSixAgedGenerac1MwhRacksAndTwoOpenBays()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var ca = MapPresetLoader.LoadMap(dataDir, "california-coastal-basin");
        var world = MapPresetLoader.CreateInitialWorld(ca);
        var racks = world.PlantBessGrid.SafeSubstationTelemetry.SafeRacks;

        Assert.Equal(8, ca.Map.SafeBessExpansionSlots.Count);
        Assert.Equal(6, racks.Count);
        Assert.Equal(6.0, racks.Sum(static r => r.NominalCapacityKwh) / 1000.0, 2);
        Assert.Equal(3.0, racks.Sum(static r => r.NominalPowerMw), 2);
        Assert.Equal(BessModelPreset.Legacy1MwhId, ca.Map.SafeBessExpansionSlots[0].DefaultModelId);

        Assert.All(racks, r =>
        {
            Assert.Equal(BessModelPreset.Legacy1MwhId, r.ModelId);
            Assert.Equal(1000.0, r.NominalCapacityKwh, 1);
            Assert.Equal(0.5, r.NominalPowerMw, 2);
            Assert.Equal(0.86, r.RoundTripEfficiencyRatio, 3);
            Assert.Equal(1.15, r.CycleWearMultiplier, 3);
            Assert.InRange(r.CellHealthPct, 58.0, 78.0);
        });
    }

    [Fact]
    public async Task OrderNewBessRack_EnforcesModelTierCeiling_AndCommissionsModelMetadata()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var ne = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var initial = MapPresetLoader.CreateInitialWorld(ne);
        initial = initial with
        {
            PlantBessGrid = initial.PlantBessGrid with
            {
                SubstationTier = 1,
                CashBalanceUsd = 10_000_000.0
            }
        };

        await using var orch = new SimulationOrchestrator(
            77101UL, 60, initial,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new TurbineSubsystemsEngine(turbineModels: ne.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(activeMap: ne.Map, turbineModels: ne.TurbineModels, bessModels: ne.SafeBessModels),
                new PlantBessGridEngine(economyProfile: ne.Map.EconomyProfile, marketProfile: ne.Map.SafeMarketProfile, mapMaxPads: ne.Map.MaxPads)
            ],
            enforceWallClockWatchdog: false);

        // 1. Tier 1 rejects Tier 2 Megapack.
        orch.EnqueueCommand(new CommandEnvelope(
            "rej-tier2", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "BES-001",
            CommandType.ORDER_NEW_BESS_RACK,
            new Dictionary<string, string> { ["modelId"] = BessModelPreset.Standard4MwhId }));
        var rejTierRep = await orch.StepTickAsync();
        Assert.Contains(rejTierRep.EmittedEvents, e => e.EventType == "EXPANSION_ORDER_REJECTED");
        Assert.Null(orch.CurrentState.WorkEmergency.ActiveBessConstructionProject);

        // 2. Upgrade to Tier 3 and test ceiling rejection (NE starter 4x4=16 MWh + 50 MWh synthetic rack -> 66 > 64 MWh).
        var ceilingState = orch.CurrentState;
        var bloatedRacks = ceilingState.PlantBessGrid.SafeSubstationTelemetry.SafeRacks.ToList();
        bloatedRacks[0] = bloatedRacks[0] with { NominalCapacityKwh = 50_000.0 };
        var overCeilWorld = ceilingState with
        {
            PlantBessGrid = ceilingState.PlantBessGrid with
            {
                SubstationTier = 3,
                BessSubstationTelemetry = ceilingState.PlantBessGrid.SafeSubstationTelemetry with { BessRacks = bloatedRacks }
            }
        };

        await using var ceilOrch = new SimulationOrchestrator(
            77102UL, 60, overCeilWorld,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new WorkFleetEmergencyEngine(activeMap: ne.Map, turbineModels: ne.TurbineModels, bessModels: ne.SafeBessModels),
                new PlantBessGridEngine(economyProfile: ne.Map.EconomyProfile, marketProfile: ne.Map.SafeMarketProfile, mapMaxPads: ne.Map.MaxPads)
            ],
            enforceWallClockWatchdog: false);

        ceilOrch.EnqueueCommand(new CommandEnvelope(
            "rej-ceil", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "BES-001",
            CommandType.ORDER_NEW_BESS_RACK,
            new Dictionary<string, string> { ["modelId"] = BessModelPreset.HighDensity8MwhId }));
        var rejCeilRep = await ceilOrch.StepTickAsync();
        Assert.Contains(rejCeilRep.EmittedEvents, e => e.EventType == "EXPANSION_ORDER_REJECTED" && MessageCatalog.Default.FormatSummary(e).Contains("ceiling", StringComparison.OrdinalIgnoreCase));

        // 3. Valid Tier 3 Envision 8 MWh commission on healthy Nebraska map (16 + 8 = 24 <= 64 MWh).
        var okWorld = MapPresetLoader.CreateInitialWorld(ne);
        okWorld = okWorld with
        {
            PlantBessGrid = okWorld.PlantBessGrid with { SubstationTier = 3, CashBalanceUsd = 10_000_000.0 }
        };
        await using var okOrch = new SimulationOrchestrator(
            77103UL, 60, okWorld,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new TurbineSubsystemsEngine(turbineModels: ne.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(activeMap: ne.Map, turbineModels: ne.TurbineModels, bessModels: ne.SafeBessModels),
                new PlantBessGridEngine(economyProfile: ne.Map.EconomyProfile, marketProfile: ne.Map.SafeMarketProfile, mapMaxPads: ne.Map.MaxPads)
            ],
            enforceWallClockWatchdog: false);

        okOrch.EnqueueCommand(new CommandEnvelope("iso-b", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001", CommandType.ISOLATE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        okOrch.EnqueueCommand(new CommandEnvelope("iso-a", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-AUX", CommandType.ISOLATE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        await okOrch.StepTickAsync();
        okOrch.EnqueueCommand(new CommandEnvelope("loto-b", 1, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001", CommandType.ENGAGE_ELECTRICAL_LOTO, new Dictionary<string, string>()));
        okOrch.EnqueueCommand(new CommandEnvelope("loto-a", 1, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-AUX", CommandType.ENGAGE_ELECTRICAL_LOTO, new Dictionary<string, string>()));
        okOrch.EnqueueCommand(new CommandEnvelope("soc-low", 1, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001",
            CommandType.DEBUG_GRID_ECONOMY_OVERRIDE, new Dictionary<string, string> { ["action"] = "SET_BESS_SOC", ["value"] = "35" }));
        await okOrch.StepTickAsync();

        okOrch.EnqueueCommand(new CommandEnvelope(
            "ord-env", 2, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "BES-001",
            CommandType.ORDER_NEW_BESS_RACK,
            new Dictionary<string, string> { ["modelId"] = BessModelPreset.HighDensity8MwhId }));

        bool commissioned = false;
        for (int i = 0; i < 60; i++)
        {
            var rep = await okOrch.StepTickAsync();
            if (rep.EmittedEvents.Any(e => e.EventType == "BESS_RACK_COMMISSIONED"))
            {
                commissioned = true;
                break;
            }
        }

        Assert.True(commissioned, "Expected Envision 8 MWh rack to commission within 60 hourly ticks.");
        var newRack = okOrch.CurrentState.PlantBessGrid.SafeSubstationTelemetry.SafeRacks.Single(r => r.RackId == "BES-105");
        Assert.Equal(BessModelPreset.HighDensity8MwhId, newRack.ModelId);
        Assert.Equal(8000.0, newRack.NominalCapacityKwh, 1);
        Assert.Equal(2.0, newRack.NominalPowerMw, 2);
        Assert.Equal(0.92, newRack.RoundTripEfficiencyRatio, 3);
        Assert.Equal(0.85, newRack.CycleWearMultiplier, 3);
    }

    [Fact]
    public async Task OrderBessRackRepower_EnforcesGates_Salvage_Duration_IdPreservation_AndNetCeiling()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var ca = MapPresetLoader.LoadMap(dataDir, "california-coastal-basin");
        var initial = MapPresetLoader.CreateInitialWorld(ca);
        var retiredRack = initial.PlantBessGrid.SafeSubstationTelemetry.SafeRacks.Single(r => r.RackId == "BES-101");
        var envision = ca.SafeBessModels[BessModelPreset.HighDensity8MwhId];

        var (expectedGross, expectedSalvage, expectedNet) = ExpansionPricingPolicy.ComputeBessRackRepowerPricing(
            envision, retiredRack.InitialCapexUsd, retiredRack.CellHealthPct, ca.Map);

        // Salvage rate must sit strictly inside 20%-40% of retired rack CapEx.
        double salvageRate = expectedSalvage / retiredRack.InitialCapexUsd;
        Assert.InRange(salvageRate, 0.20, 0.40);

        initial = initial with
        {
            PlantBessGrid = initial.PlantBessGrid with { CashBalanceUsd = 10_000_000.0 }
        };

        await using var orch = new SimulationOrchestrator(
            77201UL, 60, initial,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new TurbineSubsystemsEngine(turbineModels: ca.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(activeMap: ca.Map, turbineModels: ca.TurbineModels, bessModels: ca.SafeBessModels),
                new PlantBessGridEngine(economyProfile: ca.Map.EconomyProfile, marketProfile: ca.Map.SafeMarketProfile, mapMaxPads: ca.Map.MaxPads)
            ],
            enforceWallClockWatchdog: false);

        // Ensure SoC starts high (>45%) without LOTO -> repower order starts gate-blocked.
        orch.EnqueueCommand(new CommandEnvelope("soc-hi", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001",
            CommandType.DEBUG_GRID_ECONOMY_OVERRIDE, new Dictionary<string, string> { ["action"] = "SET_BESS_SOC", ["value"] = "75" }));
        await orch.StepTickAsync();

        orch.EnqueueCommand(new CommandEnvelope(
            "rep-101", 1, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "BES-101",
            CommandType.ORDER_BESS_RACK_REPOWER,
            new Dictionary<string, string>
            {
                ["rackId"] = "BES-101",
                ["modelId"] = BessModelPreset.HighDensity8MwhId
            }));
        await orch.StepTickAsync();

        var active = orch.CurrentState.WorkEmergency.ActiveBessConstructionProject;
        Assert.NotNull(active);
        Assert.True(active!.IsRepower);
        Assert.Equal(1440, active.TotalTicks);
        Assert.Equal(expectedNet, active.CapexUsd, 1);
        Assert.Equal(expectedGross, active.GrossCapexUsd, 1);
        Assert.Equal(expectedSalvage, active.SalvageCreditUsd, 1);
        Assert.False(active.SocGateCleared);
        Assert.False(active.LotoGateCleared);

        // Clear SoC <= 45% + dual LOTO gates -> advances and finishes in 1440 min (24 hourly ticks).
        orch.EnqueueCommand(new CommandEnvelope("soc-ok", 2, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001",
            CommandType.DEBUG_GRID_ECONOMY_OVERRIDE, new Dictionary<string, string> { ["action"] = "SET_BESS_SOC", ["value"] = "30" }));
        orch.EnqueueCommand(new CommandEnvelope("iso-b", 2, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001", CommandType.ISOLATE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        orch.EnqueueCommand(new CommandEnvelope("iso-a", 2, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-AUX", CommandType.ISOLATE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        await orch.StepTickAsync();
        orch.EnqueueCommand(new CommandEnvelope("loto-b", 3, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001", CommandType.ENGAGE_ELECTRICAL_LOTO, new Dictionary<string, string>()));
        orch.EnqueueCommand(new CommandEnvelope("loto-a", 3, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-AUX", CommandType.ENGAGE_ELECTRICAL_LOTO, new Dictionary<string, string>()));
        await orch.StepTickAsync();

        var events = new List<EventEnvelope>();
        for (int i = 0; i < 40; i++)
        {
            var rep = await orch.StepTickAsync();
            events.AddRange(rep.EmittedEvents);
            if (events.Any(e => e.EventType == EventTypes.BessRackRepowered))
            {
                break;
            }
        }

        Assert.Contains(events, e => e.EventType == EventTypes.BessRackRepowered && e.TargetEntityId == "BES-101");

        var racksAfter = orch.CurrentState.PlantBessGrid.SafeSubstationTelemetry.SafeRacks;
        Assert.Equal(6, racksAfter.Count); // In-place replacement, no duplicate bay
        var repowered = racksAfter.Single(r => r.RackId == "BES-101");
        Assert.Equal(BessModelPreset.HighDensity8MwhId, repowered.ModelId);
        Assert.Equal(8000.0, repowered.NominalCapacityKwh, 1);
        Assert.Equal(2.0, repowered.NominalPowerMw, 2);
        Assert.Equal(0.92, repowered.RoundTripEfficiencyRatio, 3);
        Assert.Equal(0.85, repowered.CycleWearMultiplier, 3);
        Assert.Equal(100.0, repowered.CellHealthPct, 1);
        Assert.Equal(0.0, repowered.EquivalentChargeCycles, 2);
        Assert.Equal(expectedGross, repowered.InitialCapexUsd, 1);
        Assert.All(racksAfter, r => Assert.Equal(BessRackTelemetry.ConstructionMaxSocPct, r.RackSocPct, 1));
    }

    [Fact]
    public async Task MixedModelPhysics_WeightedRte_AndCycleWearMultiplier_ScaleAccurately()
    {
        var r1 = BessRackTelemetry.CreateCommissionedRack("BES-101", 1, 0.5, 1000.0, 80_000.0,
            modelId: BessModelPreset.Legacy1MwhId, roundTripEfficiencyRatio: 0.86, cycleWearMultiplier: 1.15);
        var r2 = BessRackTelemetry.CreateCommissionedRack("BES-102", 2, 1.0, 4000.0, 272_000.0,
            modelId: BessModelPreset.Standard4MwhId, roundTripEfficiencyRatio: 0.90, cycleWearMultiplier: 1.00);
        var r3 = BessRackTelemetry.CreateCommissionedRack("BES-103", 3, 2.0, 8000.0, 464_000.0,
            modelId: BessModelPreset.HighDensity8MwhId, roundTripEfficiencyRatio: 0.92, cycleWearMultiplier: 0.85);

        double expectedWeighted = ((1000.0 * 0.86) + (4000.0 * 0.90) + (8000.0 * 0.92)) / 13_000.0;
        double actualWeighted = PlantBessGridEngine.ComputeWeightedBaseRoundTripEfficiency([r1, r2, r3]);
        Assert.Equal(expectedWeighted, actualWeighted, 4);

        // Isolate CycleWearMultiplier across identical 4 MWh / 1 MW racks (ri = 0 each so ri%4 coolant stagger doesn't confound).
        async Task<double> RunWearAsync(double wearMultiplier)
        {
            var rack = BessRackTelemetry.CreateCommissionedRack("BES-101", 1, 1.0, 4000.0, 272_000.0,
                modelId: BessModelPreset.Standard4MwhId, roundTripEfficiencyRatio: 0.90, cycleWearMultiplier: wearMultiplier) with
            {
                RackSocPct = 15.0,
                StoredEnergyKwh = 600.0,
                RackTempC = 32.0,
                RestingBaselineTempC = 22.0
            };

            string localDataDir = MapPresetLoader.LocateDataDirectory();
            var localNe = MapPresetLoader.LoadMap(localDataDir, "nebraska-great-plains");
            var localWorld = MapPresetLoader.CreateInitialWorld(localNe);
            localWorld = localWorld with
            {
                PlantBessGrid = localWorld.PlantBessGrid with
                {
                    BessPcsMode = BessPcsMode.CHARGE_ARBITRAGE,
                    BessSocPct = 15.0,
                    BessSohPct = 100.0,
                    BessSubstationTelemetry = localWorld.PlantBessGrid.SafeSubstationTelemetry with { BessRacks = [rack] }
                }
            };

            var localEngine = new PlantBessGridEngine(
                economyProfile: localNe.Map.EconomyProfile,
                marketProfile: localNe.Map.SafeMarketProfile,
                mapMaxPads: localNe.Map.MaxPads);

            var localState = localWorld;
            for (int t = 1; t <= 4; t++)
            {
                var res = await localEngine.ExecuteTickAsync(
                    new EngineTickInput(t, 60, localState, Array.Empty<CommandEnvelope>(), Array.Empty<EventEnvelope>(),
                        new DeterministicRng(77301UL, "wear", t), true),
                    CancellationToken.None);
                localState = res.StatePatch!(localState);
            }

            return localState.PlantBessGrid.SafeSubstationTelemetry.SafeRacks.Single().EquivalentChargeCycles;
        }

        double c1 = await RunWearAsync(1.15);
        double c2 = await RunWearAsync(1.00);
        double c3 = await RunWearAsync(0.85);

        Assert.True(c2 > 0.0, "Expected non-zero charge-cycle aging.");
        Assert.Equal(1.15, c1 / c2, 3);
        Assert.Equal(0.85, c3 / c2, 3);
    }

    [Fact]
    public void SaveGameMigrator_InfersLegacyModelMetadataFromRackCapacity()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var ne = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(ne);

        var legacyRacks = new List<BessRackTelemetry>
        {
            BessRackTelemetry.CreateCommissionedRack("BES-101", 1, 0.5, 1000.0, 80_000.0) with { ModelId = "", RoundTripEfficiencyRatio = 0.0, CycleWearMultiplier = 0.0 },
            BessRackTelemetry.CreateCommissionedRack("BES-102", 2, 1.0, 4000.0, 272_000.0) with { ModelId = "", RoundTripEfficiencyRatio = 0.0, CycleWearMultiplier = 0.0 },
            BessRackTelemetry.CreateCommissionedRack("BES-103", 3, 2.0, 8000.0, 464_000.0) with { ModelId = "", RoundTripEfficiencyRatio = 0.0, CycleWearMultiplier = 0.0 }
        };

        var legacyWorld = world with
        {
            PlantBessGrid = world.PlantBessGrid with
            {
                BessSubstationTelemetry = world.PlantBessGrid.SafeSubstationTelemetry with { BessRacks = legacyRacks }
            }
        };

        var doc = new SaveGameDocument(
            SchemaVersion: "0.8.0",
            SaveId: "legacy-bess-test",
            MapId: "nebraska-great-plains",
            SavedAtIso: "2026-01-01T00:00:00Z",
            MasterSeed: 12345UL,
            CurrentTick: 100,
            State: legacyWorld,
            HistorianSummary: new SaveHistorianSummary(100, 0));

        var migrated = SaveGameMigrator.MigrateToCurrent(doc);
        var migratedRacks = migrated.State.PlantBessGrid.SafeSubstationTelemetry.SafeRacks;

        var g = migratedRacks.Single(r => r.RackId == "BES-101");
        Assert.Equal(BessModelPreset.Legacy1MwhId, g.ModelId);
        Assert.Equal(0.86, g.RoundTripEfficiencyRatio, 3);
        Assert.Equal(1.15, g.CycleWearMultiplier, 3);

        var m = migratedRacks.Single(r => r.RackId == "BES-102");
        Assert.Equal(BessModelPreset.Standard4MwhId, m.ModelId);
        Assert.Equal(0.90, m.RoundTripEfficiencyRatio, 3);
        Assert.Equal(1.00, m.CycleWearMultiplier, 3);

        var e = migratedRacks.Single(r => r.RackId == "BES-103");
        Assert.Equal(BessModelPreset.HighDensity8MwhId, e.ModelId);
        Assert.Equal(0.92, e.RoundTripEfficiencyRatio, 3);
        Assert.Equal(0.85, e.CycleWearMultiplier, 3);
    }
}
