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

public sealed class TurbineCatalogAndRepoweringTests
{
    [Fact]
    public void CatalogHas14RealWorldOemModels_AndMapRestrictionsEnforceRotorOffshoreAndMegaGates()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var texas = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var nebraska = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var utah = MapPresetLoader.LoadMap(dataDir, "utah-redrock-canyon");
        var colorado = MapPresetLoader.LoadMap(dataDir, "colorado-front-range");
        var virginia = MapPresetLoader.LoadMap(dataDir, "virginia-atlantic-offshore");

        // All 14 OEM utility models loaded cleanly
        Assert.Equal(14, texas.TurbineModels.Count);
        Assert.Contains("compact-starter-0p85mw", texas.TurbineModels.Keys);
        Assert.Contains("starter-low-wind-2p2mw", texas.TurbineModels.Keys);
        Assert.Contains("mega-onshore-7p5mw", texas.TurbineModels.Keys);
        Assert.Contains("mega-onshore-9mw", texas.TurbineModels.Keys);
        Assert.Contains("offshore-starter-6mw", texas.TurbineModels.Keys);
        Assert.Contains("offshore-mega-15mw", texas.TurbineModels.Keys);
        Assert.Contains("offshore-mega-18mw", texas.TurbineModels.Keys);

        // Utah & Colorado rotor caps exclude 6.1 MW (158m) and Mega-Class turbines
        Assert.Equal(135.0, utah.Map.MaxRotorDiameterM);
        Assert.False(utah.Map.AllowMegaTurbines);
        Assert.DoesNotContain("direct-drive-6mw", utah.Map.AvailableTurbineModels);
        Assert.DoesNotContain("mega-onshore-9mw", utah.Map.AvailableTurbineModels);

        Assert.Equal(140.0, colorado.Map.MaxRotorDiameterM);
        Assert.False(colorado.Map.AllowMegaTurbines);
        Assert.DoesNotContain("direct-drive-6mw", colorado.Map.AvailableTurbineModels);

        // Virginia Offshore is 100% exclusive to offshore marine models + Tier-4 offshore mega-class
        Assert.True(virginia.Map.AllowMegaTurbines);
        Assert.All(virginia.Map.AvailableTurbineModels, mid =>
            Assert.Equal("OFFSHORE", virginia.TurbineModels[mid].SiteAccessMode));
        Assert.Contains("offshore-mega-15mw", virginia.Map.AvailableTurbineModels);
        Assert.Contains("offshore-mega-18mw", virginia.Map.AvailableTurbineModels);

        // Eligibility checks enforce Substation Tier 4 for Mega-Class, rotor caps, and offshore exclusivity
        var megaOnshore = texas.TurbineModels["mega-onshore-9mw"];
        var megaOffshore = virginia.TurbineModels["offshore-mega-18mw"];
        var cypress6 = texas.TurbineModels["direct-drive-6mw"];

        Assert.False(ExpansionPricingPolicy.CheckTurbineModelEligibility(megaOnshore, texas.Map, substationTier: 3).Eligible);
        Assert.True(ExpansionPricingPolicy.CheckTurbineModelEligibility(megaOnshore, texas.Map, substationTier: 4).Eligible);
        Assert.True(ExpansionPricingPolicy.CheckTurbineModelEligibility(megaOnshore, nebraska.Map, substationTier: 4).Eligible);

        Assert.False(ExpansionPricingPolicy.CheckTurbineModelEligibility(megaOffshore, virginia.Map, substationTier: 3).Eligible);
        Assert.True(ExpansionPricingPolicy.CheckTurbineModelEligibility(megaOffshore, virginia.Map, substationTier: 4).Eligible);

        Assert.False(ExpansionPricingPolicy.CheckTurbineModelEligibility(megaOffshore, texas.Map, substationTier: 4).Eligible);
        Assert.False(ExpansionPricingPolicy.CheckTurbineModelEligibility(megaOnshore, virginia.Map, substationTier: 4).Eligible);
        Assert.False(ExpansionPricingPolicy.CheckTurbineModelEligibility(cypress6, utah.Map, substationTier: 4).Eligible);
        Assert.False(ExpansionPricingPolicy.CheckTurbineModelEligibility(cypress6, colorado.Map, substationTier: 4).Eligible);
    }

    [Fact]
    public async Task OrderNewTurbine_EnforcesTier4MegaClassGate_AndUnlocksAtSubstationTier4()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 7.5);
        var tier1RichWorld = baseWorld with
        {
            PlantBessGrid = baseWorld.PlantBessGrid with { CashBalanceUsd = 30_000_000.0, SubstationTier = 1 }
        };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(events: [], map: bundle.Map),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile, mapMaxPads: bundle.Map.MaxPads)
        ];

        await using var orchT1 = new SimulationOrchestrator(88101UL, simulatedMinutesPerTick: 1, tier1RichWorld, engines, enforceWallClockWatchdog: false);
        orchT1.EnqueueCommand(new CommandEnvelope(
            "ord-mega-blocked", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "SITE",
            CommandType.ORDER_NEW_TURBINE, new Dictionary<string, string> { ["modelId"] = "mega-onshore-9mw" }));
        var rBlocked = await orchT1.StepTickAsync();
        Assert.Null(rBlocked.WorldState.WorkEmergency.ActiveConstructionProject);
        Assert.Contains(rBlocked.EmittedEvents, e => e.EventType == "EXPANSION_ORDER_REJECTED" && e.AlarmCode == "EXP-203");

        // Now at Substation Tier 4 -> Mega-Class order succeeds!
        var tier4RichWorld = tier1RichWorld with
        {
            PlantBessGrid = tier1RichWorld.PlantBessGrid with { SubstationTier = 4 }
        };
        await using var orchT4 = new SimulationOrchestrator(88102UL, simulatedMinutesPerTick: 1, tier4RichWorld, engines, enforceWallClockWatchdog: false);
        orchT4.EnqueueCommand(new CommandEnvelope(
            "ord-mega-ok", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "SITE",
            CommandType.ORDER_NEW_TURBINE, new Dictionary<string, string> { ["modelId"] = "mega-onshore-9mw" }));
        var rOk = await orchT4.StepTickAsync();
        var proj = rOk.WorldState.WorkEmergency.ActiveConstructionProject;
        Assert.NotNull(proj);
        Assert.Equal("mega-onshore-9mw", proj!.ModelId);
        Assert.Equal(ConstructionProjectKind.NEW_PAD, proj.ProjectKind);
    }

    [Fact]
    public async Task PhasedTurbineRepowering_AppliesHealthScaledSalvageCredit_EnforcesTargetLoto_AndMigratesSensorsAcrossArchetype()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 7.0);

        // Set TUR-001 (geared-dfig-3mw) to 80% health -> salvage rate = 20% + 20%*0.80 = 36% of $3.9M = $1,404,000
        var tunedTurbines = baseWorld.TurbineFleet.Turbines.Select(t =>
            t.TurbineId == "TUR-001"
                ? t with { OverallHealthPct = 80.0, HousingSealIntegrityPct = 62.0 }
                : t).ToList();

        var initialWorld = baseWorld with
        {
            TurbineFleet = baseWorld.TurbineFleet with { Turbines = tunedTurbines },
            PlantBessGrid = baseWorld.PlantBessGrid with
            {
                CashBalanceUsd = 25_000_000.0,
                SubstationTier = 4
            }
        };

        var retiredModel = bundle.TurbineModels["geared-dfig-3mw"];
        var targetModel = bundle.TurbineModels["mega-onshore-9mw"];
        var (expectedGross, expectedSalvage, expectedNet) = ExpansionPricingPolicy.ComputeTurbineRepowerPricing(
            targetModel, retiredModel, bundle.Map, currentHealthPct: 80.0);
        Assert.Equal(2_020_000.0, expectedGross);
        Assert.Equal(237_600.0, expectedSalvage);
        Assert.Equal(1_782_400.0, expectedNet);

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(events: [], map: bundle.Map),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile, mapMaxPads: bundle.Map.MaxPads)
        ];

        await using var orch = new SimulationOrchestrator(88103UL, simulatedMinutesPerTick: 60, initialWorld, engines, enforceWallClockWatchdog: false);

        double cashBefore = orch.CurrentState.PlantBessGrid.CashBalanceUsd;
        orch.EnqueueCommand(new CommandEnvelope(
            "repower-t1", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.ORDER_TURBINE_REPOWER, new Dictionary<string, string>
            {
                ["turbineId"] = "TUR-001",
                ["modelId"] = "mega-onshore-9mw"
            }));

        await orch.StepTickAsync();
        await orch.StepTickAsync(); // settle CAPEX

        var proj = orch.CurrentState.WorkEmergency.ActiveConstructionProject;
        Assert.NotNull(proj);
        Assert.Equal(ConstructionProjectKind.REPOWER_EXISTING, proj!.ProjectKind);
        Assert.Equal("TUR-001", proj.TurbineId);
        Assert.Equal("geared-dfig-3mw", proj.PreviousModelId);
        Assert.Equal("mega-onshore-9mw", proj.ModelId);
        Assert.InRange(proj.SalvageCreditUsd, expectedSalvage - 5_000.0, expectedSalvage);
        Assert.Equal(expectedGross - proj.SalvageCreditUsd, proj.CapexUsd);
        Assert.Contains("TUR-001", proj.RequiredAdjacentLotoUnitIds);
        Assert.False(string.IsNullOrWhiteSpace(proj.GateBlockedReason), "Expected repowering held on Park + LOTO gate.");

        // Net CAPEX (not gross CAPEX!) deducted from cash balance
        double cashSpent = cashBefore - orch.CurrentState.PlantBessGrid.CashBalanceUsd;
        Assert.InRange(cashSpent, expectedNet - 25_000.0, expectedNet + 25_000.0);

        // Park & LOTO all turbines so target LOTO, corridor shutdown, and Stage 4 full-farm tie-in all clear smoothly!
        foreach (var t in orch.CurrentState.TurbineFleet.Turbines)
        {
            orch.EnqueueCommand(new CommandEnvelope(
                $"park-{t.TurbineId}", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, t.TurbineId,
                CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, new Dictionary<string, string>()));
        }
        for (int i = 0; i < 6; i++) await orch.StepTickAsync();

        foreach (var t in orch.CurrentState.TurbineFleet.Turbines)
        {
            orch.EnqueueCommand(new CommandEnvelope(
                $"loto-{t.TurbineId}", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, t.TurbineId,
                CommandType.ENGAGE_TURBINE_LOTO, new Dictionary<string, string>()));
        }

        bool sawRepoweredEvent = false;
        for (int i = 0; i < 50; i++)
        {
            var rep = await orch.StepTickAsync();
            if (rep.EmittedEvents.Any(e => e.EventType == "TURBINE_REPOWERED" && e.TargetEntityId == "TUR-001"))
            {
                sawRepoweredEvent = true;
                // Wait for TURBINE_REPOWERED + 20-tick construction demobilization to finish.
                for (int d = 0; d < 22; d++) await orch.StepTickAsync();
                break;
            }
        }

        Assert.True(sawRepoweredEvent, "Expected TURBINE_REPOWERED event upon commissioning.");
        Assert.Null(orch.CurrentState.WorkEmergency.ActiveConstructionProject);
        Assert.All(orch.CurrentState.WorkEmergency.SafeCraneBookings, c => Assert.Equal(CraneBookingStatus.RELEASED, c.Status));

        // Verify TUR-001 upgraded cleanly in-place with factory-fresh health and migrated Direct-Drive sensors!
        var upgraded = orch.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
        Assert.Equal(6, orch.CurrentState.TurbineFleet.Turbines.Count); // Same pad count, upgraded in-place!
        Assert.Equal("mega-onshore-9mw", upgraded.ModelId);
        Assert.Equal(DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS, upgraded.Archetype);
        Assert.Equal(9.0, upgraded.RatedPowerMw);
        Assert.Equal(185.0, upgraded.RotorDiameterM);
        Assert.True(upgraded.OverallHealthPct >= 99.5);
        Assert.True(upgraded.HousingSealIntegrityPct >= 99.5);
        Assert.NotNull(upgraded.Sensors);
        Assert.NotEmpty(upgraded.Sensors!);
        Assert.DoesNotContain(upgraded.Sensors!, s => s.DisplayName.Contains("Gearbox", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(upgraded.Sensors!, s => s.SensorId == "TUR-001-OIL-LVL" && s.DisplayName.Contains("Main Bearing Lube", StringComparison.OrdinalIgnoreCase));
        Assert.All(upgraded.Sensors!, s =>
        {
            Assert.Equal("TUR-001", s.HostEntityId);
            Assert.False(string.IsNullOrWhiteSpace(s.ControllerModuleId));
        });
    }
}
