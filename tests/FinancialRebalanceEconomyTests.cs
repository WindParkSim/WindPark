using WindPark.Adapters.Session;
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

namespace WindPark.Tests;

public sealed class FinancialRebalanceEconomyTests
{
    private static string DataRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null)
            {
                string candidate = Path.Combine(dir.FullName, "data");
                if (Directory.Exists(Path.Combine(candidate, "maps"))) return candidate;
                dir = dir.Parent;
            }
            throw new DirectoryNotFoundException("Could not locate data directory.");
        }
    }

    [Fact]
    public void CrewPayrollAndCapexBlend_EliminatesPayrollCliffAndOffshoreCompounding()
    {
        // BL-108 rebalanced crew payroll baseline ($45 / $65 / $90 / $120 per hr)
        Assert.Equal(45.0, CrewExperiencePolicy.GetBaseHourlyPayrollUsd(CrewExperienceTier.WIND_TECH_1));
        Assert.Equal(65.0, CrewExperiencePolicy.GetBaseHourlyPayrollUsd(CrewExperienceTier.WIND_TECH_2));
        Assert.Equal(90.0, CrewExperiencePolicy.GetBaseHourlyPayrollUsd(CrewExperienceTier.WIND_TECH_3));
        Assert.Equal(120.0, CrewExperiencePolicy.GetBaseHourlyPayrollUsd(CrewExperienceTier.WIND_TECH_4));

        // 4 Tech-II crews on Texas cost $6,240/day (well under starter fleet gross with PTC+REC)
        double fourCrewDaily = 4 * CrewExperiencePolicy.GetBaseHourlyPayrollUsd(CrewExperienceTier.WIND_TECH_2) * 24.0;
        Assert.Equal(6_240.0, fourCrewDaily);

        // Blended CapEx multiplier eliminates raw multiplication explosion on VA Offshore & CA
        var vaBundle = MapPresetLoader.LoadMap(DataRoot, "virginia-atlantic-offshore");
        var vaBlend = ExpansionPricingPolicy.ComputeBlendedTurbineCapexMultiplier(vaBundle.Map.EconomyProfile);
        Assert.InRange(vaBlend, 1.25, 1.35);
        var vaStarter = vaBundle.TurbineModels["offshore-starter-6mw"];
        double vaCapex = ExpansionPricingPolicy.ComputeTurbineCapexUsd(vaStarter, vaBundle.Map);
        Assert.InRange(vaCapex, 2_100_000.0, 2_300_000.0);

        var caBundle = MapPresetLoader.LoadMap(DataRoot, "california-coastal-basin");
        var caBlend = ExpansionPricingPolicy.ComputeBlendedTurbineCapexMultiplier(caBundle.Map.EconomyProfile);
        Assert.InRange(caBlend, 1.35, 1.40);
    }

    [Fact]
    public void NevadaGreenfieldStartingCash_FundsCoreBuildoutWithPositiveBuffer()
    {
        var nv = MapPresetLoader.LoadMap(DataRoot, "nevada-mojave-desert");
        var subT1 = ExpansionPricingPolicy.ComputeSubstationUpgradeCapexUsd(1, nv.Map);
        var starterTurb = ExpansionPricingPolicy.ComputeTurbineCapexUsd(nv.TurbineModels["geared-dfig-3mw"], nv.Map);
        var bessRack = ExpansionPricingPolicy.ComputeBessRackCapexUsd(nv.Map.SafeBessExpansionSlots[0], nv.Map);
        double auxTriad = 42_000.0 + 38_000.0 + 115_000.0; // UPS + ATS + GEN

        double totalInitialBuild = auxTriad + subT1 + (3 * starterTurb) + bessRack;
        Assert.True(nv.Map.StartingCashUsd > totalInitialBuild + 500_000.0,
            $"NV starting cash (${nv.Map.StartingCashUsd:N0}) should fund aux+subT1+3x3MW+BESS (${totalInitialBuild:N0}) plus >= $500k buffer.");
    }

    [Fact]
    public void AdminHqOffices_ViablePricingAndGrantsManagerExactEconomics()
    {
        var grantsMgr = UpgradeCatalog.Find("HQ_GRANTS_MANAGER");
        Assert.NotNull(grantsMgr);
        Assert.Equal(UpgradeCategory.ADMIN_HQ, grantsMgr!.Category);
        Assert.Equal(25_000.0, grantsMgr.CapexUsd);
        Assert.Equal(15.0, grantsMgr.HourlyOverheadUsd);
        Assert.Equal(1440, grantsMgr.DurationTicks);
        Assert.Equal(UpgradeLotoGateKind.NONE, grantsMgr.LotoGateKind);

        var visitors = UpgradeCatalog.Find("HQ_VISITORS_CENTER");
        Assert.NotNull(visitors);
        double visitorsPaybackDays = visitors!.CapexUsd / visitors.DailyRevenueUsd;
        Assert.InRange(visitorsPaybackDays, 60.0, 120.0);

        Assert.Equal(1.10, PlantBessGridEngine.ComputeGovernmentGrantBonusMultiplier(["HQ_GRANTS_MANAGER"]));
        Assert.Equal(1.00, PlantBessGridEngine.ComputeGovernmentGrantBonusMultiplier(Array.Empty<string>()));
    }

    [Fact]
    public async Task TexasAndCalifornia_HeadlessSettlement_VerifiesPtcWindowAndCashIdentity()
    {
        var txBundle = MapPresetLoader.LoadMap(DataRoot, "texas-high-plains");
        var txWorld = MapPresetLoader.CreateInitialWorld(txBundle);
        var txLedger = new FinancialLedgerStore();
        txLedger.InitializeBaseline(txWorld.PlantBessGrid);

        var txEngine = new PlantBessGridEngine(
            economyProfile: txBundle.Map.EconomyProfile,
            marketProfile: txBundle.Map.SafeMarketProfile,
            mapMaxPads: txBundle.Map.MaxPads,
            turbineModels: txBundle.TurbineModels,
            siteAccessMode: SiteAccessMode.ONSHORE);

        // Give Texas steady rated wind for 1 simulated day (24 hourly-equivalent steps via 60 min/tick)
        var runningTx = txWorld with
        {
            TurbineFleet = txWorld.TurbineFleet with
            {
                Turbines = txWorld.TurbineFleet.Turbines
                    .Select(t => t with { ActivePowerMw = t.RatedPowerMw * 0.45, OperatingHours = 1200.0 })
                    .ToList()
            }
        };

        for (int i = 1; i <= 24; i++)
        {
            var res = await txEngine.ExecuteTickAsync(
                new EngineTickInput(i, 60, runningTx, Array.Empty<CommandEnvelope>(), Array.Empty<EventEnvelope>(),
                    new WindPark.Core.Rng.DeterministicRng(42, "tx-econ", i), true),
                CancellationToken.None);
            runningTx = res.StatePatch!(runningTx);
            txLedger.RecordTick(1, 60, runningTx.PlantBessGrid, res.EmittedEvents);
        }

        var txDay = Assert.Single(txLedger.GetLedger());
        Assert.True(txDay.PtcRevenueUsd > 5_000.0, $"Expected meaningful TX PTC revenue, got ${txDay.PtcRevenueUsd:N2}");
        Assert.True(txDay.RecRevenueUsd > 500.0, $"Expected TX REC revenue, got ${txDay.RecRevenueUsd:N2}");
        Assert.True(txDay.NetProfitUsd > 10_000.0, $"Expected strong TX daily operating surplus, got ${txDay.NetProfitUsd:N2}");
        Assert.Equal(runningTx.PlantBessGrid.CashBalanceUsd, txLedger.CurrentCashBalanceUsd, 2);

        // California aged legacy fleet: half of 1.5 MW units start past 87,600 hr PTC expiration window
        var caBundle = MapPresetLoader.LoadMap(DataRoot, "california-coastal-basin");
        var caWorld = MapPresetLoader.CreateInitialWorld(caBundle);
        int expiredCount = caWorld.TurbineFleet.Turbines.Count(t => t.OperatingHours >= ExpansionPricingPolicy.FederalPtcEligibilityOperatingHours);
        int eligibleCount = caWorld.TurbineFleet.Turbines.Count(t => t.OperatingHours < ExpansionPricingPolicy.FederalPtcEligibilityOperatingHours);
        Assert.True(expiredCount >= 6, $"Expected >= 6 CA legacy units past 87,600 hr PTC window, got {expiredCount}");
        Assert.True(eligibleCount >= 6, $"Expected >= 6 CA units still PTC-eligible, got {eligibleCount}");

        // Compare TX full-PTC vs CA expired-PTC unit share on same generation
        var caEngine = new PlantBessGridEngine(
            economyProfile: caBundle.Map.EconomyProfile,
            marketProfile: caBundle.Map.SafeMarketProfile,
            mapMaxPads: caBundle.Map.MaxPads,
            turbineModels: caBundle.TurbineModels,
            siteAccessMode: SiteAccessMode.ONSHORE);
        var caAllExpired = caWorld with
        {
            TurbineFleet = caWorld.TurbineFleet with
            {
                Turbines = caWorld.TurbineFleet.Turbines
                    .Select(t => t with { ActivePowerMw = t.RatedPowerMw * 0.40, OperatingHours = 95_000.0 })
                    .ToList()
            }
        };
        var caRes = await caEngine.ExecuteTickAsync(
            new EngineTickInput(1, 60, caAllExpired, Array.Empty<CommandEnvelope>(), Array.Empty<EventEnvelope>(),
                new WindPark.Core.Rng.DeterministicRng(42, "ca-econ", 1), true),
            CancellationToken.None);
        var caAfter = caRes.StatePatch!(caAllExpired);
        Assert.Equal(0.0, caAfter.PlantBessGrid.TickPtcRevenueUsd, 2);
        Assert.True(caAfter.PlantBessGrid.TickRecRevenueUsd > 0.0);
    }

    [Fact]
    public void AllEightMaps_LoadWithPositiveStateRecAndBalancedCapexScaling()
    {
        var maps = MapPresetLoader.DiscoverAllMaps(DataRoot);
        Assert.Equal(8, maps.Count);
        foreach (var map in maps)
        {
            Assert.True(map.SafeMarketProfile.StateRecUsdPerMwh > 0.0, $"{map.MapId} should define StateRecUsdPerMwh > 0.");
            double blend = ExpansionPricingPolicy.ComputeBlendedTurbineCapexMultiplier(map.EconomyProfile);
            Assert.InRange(blend, 0.85, 1.45);
            Assert.True(map.StartingCashUsd > 0.0);
        }
    }

    [Fact]
    public async Task LowCash_AllowsRoutinePlantCrewWorkOrder_WhileBlockingCapitalExpansion()
    {
        var bundle = MapPresetLoader.LoadMap(DataRoot, "texas-high-plains");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle);
        var lowCashWorld = baseWorld with
        {
            PlantBessGrid = baseWorld.PlantBessGrid with { CashBalanceUsd = 50.0 }
        };

        var workEngine = new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels);
        var routineWo = new CommandEnvelope(
            "wo-routine-lowcash", 1, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER,
            new Dictionary<string, string>
            {
                ["templateId"] = "pw-nacelle-inspection",
                ["dispatchPriority"] = "NORMAL"
            });
        var hireCrew = new CommandEnvelope(
            "hire-lowcash", 1, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "ADM-001",
            CommandType.HIRE_PLANT_CREW,
            new Dictionary<string, string> { ["tier"] = "WIND_TECH_1" });

        var res = await workEngine.ExecuteTickAsync(
            new EngineTickInput(1, 1, lowCashWorld, [routineWo, hireCrew], Array.Empty<EventEnvelope>(),
                new WindPark.Core.Rng.DeterministicRng(99, "lowcash", 1), true),
            CancellationToken.None);
        var after = res.StatePatch!(lowCashWorld);

        Assert.NotEmpty(after.WorkEmergency.WorkOrders ?? Array.Empty<WorkOrderRecord>());
        Assert.Single(after.WorkEmergency.CrewRoster!, static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE);
    }
}
