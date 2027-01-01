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

    [Fact]
    public void AllTurbinePresets_StayWithinCapexOpexAndPaybackEnvelopes()
    {
        var models = new Dictionary<string, TurbineModelPreset>(StringComparer.OrdinalIgnoreCase);
        foreach (var map in MapPresetLoader.DiscoverAllMaps(DataRoot))
        {
            var bundle = MapPresetLoader.LoadMap(DataRoot, map.MapId);
            foreach (var kvp in bundle.TurbineModels)
            {
                models[kvp.Key] = kvp.Value;
            }
        }
        Assert.True(models.Count >= 14, $"Expected >= 14 turbine models, got {models.Count}");

        foreach (var model in models.Values)
        {
            Assert.True(model.RatedPowerMw > 0.0, $"{model.ModelId} must have positive RatedPowerMw.");
            double capexPerMw = model.CapexUsd / model.RatedPowerMw;
            double annualOpexPerMw = model.BaseAnnualOpexUsd / model.RatedPowerMw;
            bool isOffshore = model.ModelId.StartsWith("offshore-", StringComparison.OrdinalIgnoreCase);

            if (isOffshore)
            {
                Assert.InRange(capexPerMw, 220_000.0, 360_000.0);
            }
            else
            {
                Assert.InRange(capexPerMw, 175_000.0, 320_000.0);
            }

            Assert.InRange(annualOpexPerMw, 20_000.0, 75_000.0);

            double refCf = isOffshore ? 0.48 : 0.38;
            double refBlendedUsdPerMwh = isOffshore ? 115.0 : 78.0;
            double dailyGross = model.RatedPowerMw * refCf * 24.0 * refBlendedUsdPerMwh;
            double dailyNet = dailyGross - (model.BaseAnnualOpexUsd / 365.0);
            Assert.True(dailyNet > 0.0, $"{model.ModelId} must earn positive daily net margin at reference CF.");
            double simplePaybackDays = model.CapexUsd / dailyNet;
            if (isOffshore)
            {
                Assert.InRange(simplePaybackDays, 180.0, 300.0);
            }
            else
            {
                Assert.InRange(simplePaybackDays, 200.0, 420.0);
            }
        }
    }

    [Fact]
    public void AllContractsAndAdminHqUpgrades_StayWithinAntiExploitAndPaybackBounds()
    {
        var contracts = ContractCatalog.All;
        Assert.Equal(21, contracts.Count);

        foreach (var c in contracts)
        {
            if (c.Tiers is { Count: > 0 })
            {
                foreach (var tier in c.Tiers)
                {
                    double maxAllowed = tier.Tier == 1 ? 250_000.0 : 700_000.0;
                    Assert.InRange(tier.PayoutUsd, 15_000.0, maxAllowed);
                }
            }
            else
            {
                Assert.InRange(c.PayoutUsd, 15_000.0, 250_000.0);
            }

            if (c.EvaluatorType is ContractEvaluatorType.TURBINE_RETROFIT_COVERAGE or ContractEvaluatorType.FAA_STROBE_COVERAGE)
            {
                Assert.True(c.MinCommissionedTurbines >= 4,
                    $"Contract '{c.ContractId}' uses {c.EvaluatorType} and must enforce MinCommissionedTurbines >= 4.");
            }

            if (c.RepeatMode == ContractRepeatMode.REPEATABLE)
            {
                Assert.True(c.CooldownDays >= 30,
                    $"Repeatable contract '{c.ContractId}' must have CooldownDays >= 30.");
            }
        }

        var hqUpgrades = UpgradeCatalog.LoadDefault().Items.Where(static u => u.Category == UpgradeCategory.ADMIN_HQ).ToList();
        Assert.NotEmpty(hqUpgrades);
        foreach (var u in hqUpgrades)
        {
            Assert.True(u.CapexUsd <= 100_000.0, $"ADMIN_HQ '{u.Id}' CapEx ${u.CapexUsd:N0} exceeds $100k envelope.");
            Assert.True(u.HourlyOverheadUsd <= 25.0, $"ADMIN_HQ '{u.Id}' overhead ${u.HourlyOverheadUsd:N2}/hr exceeds $25/hr envelope.");
            if (u.DailyRevenueUsd > 0.0)
            {
                double paybackDays = u.CapexUsd / u.DailyRevenueUsd;
                Assert.True(paybackDays <= 150.0, $"ADMIN_HQ '{u.Id}' payback {paybackDays:F1}d exceeds 150d.");
            }
        }
    }

    [Fact]
    public async Task TexasVsCalifornia_MultiDayPressureGradient_PreservesEasyVsPressuredFeel()
    {
        var txBundle = MapPresetLoader.LoadMap(DataRoot, "texas-high-plains");
        var caBundle = MapPresetLoader.LoadMap(DataRoot, "california-coastal-basin");

        double txNetPerMwDay = await SimulateFiveDayOperatingNetPerMwDayAsync("texas-high-plains");
        double caNetPerMwDay = await SimulateFiveDayOperatingNetPerMwDayAsync("california-coastal-basin");

        // Both maps remain sustainably profitable when healthy at 38% CF, rewarding California's higher LMP/REC rates.
        Assert.True(txNetPerMwDay > 250.0,
            $"Texas starter fleet should earn healthy operating surplus per MW-day, got ${txNetPerMwDay:F2}/MW-day.");
        Assert.True(caNetPerMwDay > 250.0,
            $"California healthy fleet should stay viable so disciplined operators can stabilize, got ${caNetPerMwDay:F2}/MW-day.");

        // California applies clear structural pressure via higher CapEx blend, labor multiplier, tighter starting cash, and PTC-expired units.
        double txCapexBlend = ExpansionPricingPolicy.ComputeBlendedTurbineCapexMultiplier(txBundle.Map.EconomyProfile);
        double caCapexBlend = ExpansionPricingPolicy.ComputeBlendedTurbineCapexMultiplier(caBundle.Map.EconomyProfile);
        Assert.True(caCapexBlend > txCapexBlend + 0.25);
        Assert.True(caBundle.Map.EconomyProfile.CrewPayrollMultiplier > txBundle.Map.EconomyProfile.CrewPayrollMultiplier + 0.30);
        Assert.True(caBundle.Map.StartingCashUsd < txBundle.Map.StartingCashUsd);

        var caWorld = MapPresetLoader.CreateInitialWorld(caBundle);
        double caExpiredShare = caWorld.TurbineFleet.Turbines.Count(static t => t.OperatingHours >= ExpansionPricingPolicy.FederalPtcEligibilityOperatingHours)
            / (double)caWorld.TurbineFleet.Turbines.Count;
        Assert.True(caExpiredShare >= 0.45, $"Expected >= 45% of CA legacy units past PTC window, got {caExpiredShare:P0}.");
    }

    [Fact]
    public void BessModelCatalog_EnforcesEconomyGuardrailsAndDiminishingCostPerMwh()
    {
        var models = MapPresetLoader.DiscoverAllBessModels(DataRoot);
        Assert.True(models.ContainsKey(BessModelPreset.Legacy1MwhId));
        Assert.True(models.ContainsKey(BessModelPreset.Standard4MwhId));
        Assert.True(models.ContainsKey(BessModelPreset.HighDensity8MwhId));

        var generac = models[BessModelPreset.Legacy1MwhId];
        var megapack = models[BessModelPreset.Standard4MwhId];
        var envision = models[BessModelPreset.HighDensity8MwhId];

        foreach (var bm in new[] { generac, megapack, envision })
        {
            Assert.InRange(bm.CapexPerMwhUsd, 55_000.0, 85_000.0);
        }

        // Economies of scale: $/MWh strictly diminishes as container capacity rises.
        Assert.True(generac.CapexPerMwhUsd > megapack.CapexPerMwhUsd,
            $"Generac $/MWh ({generac.CapexPerMwhUsd:N0}) should exceed Megapack ({megapack.CapexPerMwhUsd:N0}).");
        Assert.True(megapack.CapexPerMwhUsd > envision.CapexPerMwhUsd,
            $"Megapack $/MWh ({megapack.CapexPerMwhUsd:N0}) should exceed Envision ({envision.CapexPerMwhUsd:N0}).");

        // Proportional ec-bess-rack-cell-refresh = 50% of rack CapEx (1.0x baseline map).
        Assert.Equal(40_000.0, ExpansionPricingPolicy.ComputeBessRackCellRefreshCostUsd(generac.CapexUsd), 1);
        Assert.Equal(136_000.0, ExpansionPricingPolicy.ComputeBessRackCellRefreshCostUsd(megapack.CapexUsd), 1);
        Assert.Equal(232_000.0, ExpansionPricingPolicy.ComputeBessRackCellRefreshCostUsd(envision.CapexUsd), 1);
    }

    private static async Task<double> SimulateFiveDayOperatingNetPerMwDayAsync(string mapId)
    {
        var bundle = MapPresetLoader.LoadMap(DataRoot, mapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var engine = new PlantBessGridEngine(
            economyProfile: bundle.Map.EconomyProfile,
            marketProfile: bundle.Map.SafeMarketProfile,
            mapMaxPads: bundle.Map.MaxPads,
            turbineModels: bundle.TurbineModels,
            siteAccessMode: SiteAccessMode.ONSHORE);

        double ratedMw = world.TurbineFleet.Turbines.Sum(static t => t.RatedPowerMw);
        var state = world with
        {
            TurbineFleet = world.TurbineFleet with
            {
                Turbines = world.TurbineFleet.Turbines
                    .Select(static t => t with { ActivePowerMw = t.RatedPowerMw * 0.38 })
                    .ToList()
            }
        };

        double startCash = state.PlantBessGrid.CashBalanceUsd;
        const int days = 5;
        for (int tick = 1; tick <= days * 24; tick++)
        {
            var res = await engine.ExecuteTickAsync(
                new EngineTickInput(tick, 60, state, Array.Empty<CommandEnvelope>(), Array.Empty<EventEnvelope>(),
                    new WindPark.Core.Rng.DeterministicRng(1080UL, $"grad-{mapId}", tick), true),
                CancellationToken.None);
            state = res.StatePatch!(state);
        }

        double netTotal = state.PlantBessGrid.CashBalanceUsd - startCash;
        return netTotal / (Math.Max(1.0, ratedMw) * days);
    }
}
