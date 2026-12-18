using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.PlantBessGrid;
using Xunit;

namespace WindPark.Tests;

public sealed class BessGridImportArbitrageTests
{
    private static SimulationWorldState CreateParkedFarmWorld(double spotPriceUsdPerMwh, double initialSocPct = 30.0)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 0.0);

        // Park every turbine so preBessFarmMw == 0.0 MW.
        var parked = world.TurbineFleet.Turbines
            .Select(t => t with
            {
                ParkedByOperator = true,
                ActivePowerMw = 0.0,
                OperationalState = TurbineOperationalState.PITCH_TO_FEATHER
            })
            .ToList();

        return world with
        {
            TurbineFleet = world.TurbineFleet with { Turbines = parked },
            PlantBessGrid = world.PlantBessGrid with
            {
                BessRatedPowerMw = 4.0,
                BessCapacityMwh = 16.0,
                BessSocPct = initialSocPct,
                BessSohPct = 100.0,
                SpotPriceUsdPerMwh = spotPriceUsdPerMwh,
                CashBalanceUsd = 1_000_000.0
            }
        };
    }

    [Fact]
    public async Task ParkedTurbines_ChargeArbitrage_ImportsFromGridAtSpotPrice_AndSellsAtPeakSpotForNetProfit()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var initial = CreateParkedFarmWorld(spotPriceUsdPerMwh: 20.0, initialSocPct: 25.0);

        // Flat hourly offsets so hour 6 = $20/MWh (cheap off-peak) and hour 17 = $100/MWh (peak)!
        double[] offsets = new double[24];
        offsets[17] = 80.0;
        var flatMarket = bundle.Map.SafeMarketProfile with
        {
            PpaShareRatio = 0.60,
            PpaPriceUsdPerMwh = 44.0,
            BasePeakDemandMw = 40.0,
            HourlyPriceOffsetsUsdPerMwh = offsets
        };
        var lowEconomy = bundle.Map.EconomyProfile with { BaseWholesalePriceUsdPerMwh = 20.0, CrewPayrollMultiplier = 0.0 };

        var engine = new PlantBessGridEngine(economyProfile: lowEconomy, marketProfile: flatMarket, mapMaxPads: bundle.Map.MaxPads);

        // Tick 1 at hour 06:00 ($20/MWh off-peak): engage CHARGE_ARBITRAGE while all turbines are parked!
        var chargeCmd = new CommandEnvelope(
            "bess-chg", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001",
            CommandType.SET_BESS_PCS_MODE,
            new Dictionary<string, string> { ["mode"] = nameof(BessPcsMode.CHARGE_ARBITRAGE) });

        double cashBeforeCharge = initial.PlantBessGrid.CashBalanceUsd;
        double socBeforeCharge = initial.PlantBessGrid.BessSocPct;

        var chargeOut = await engine.ExecuteTickAsync(
            new EngineTickInput(1, 60, initial, [chargeCmd], [], new WindPark.Core.Rng.DeterministicRng(94101UL, "pbg", 1)),
            CancellationToken.None);
        var worldAfterCharge = chargeOut.StatePatch!(initial);
        var afterCharge = worldAfterCharge.PlantBessGrid;

        Assert.Equal(4.0, afterCharge.PoiImportMw, precision: 2);
        Assert.Equal(0.0, afterCharge.PoiExportMw, precision: 2);
        Assert.True(afterCharge.BessSocPct > socBeforeCharge + 20.0, $"Expected SoC to rise from grid import, got {afterCharge.BessSocPct:F2}%");
        Assert.Equal(afterCharge.SpotPriceUsdPerMwh * 4.0, afterCharge.TickGridImportCostUsd, precision: 1);
        double buyCost = cashBeforeCharge - afterCharge.CashBalanceUsd;
        Assert.True(buyCost > 50.0, $"Expected grid import Spot cost deducted from cash, got ${buyCost:F2}");

        // Now jump clock to peak hour 17:00 ($100/MWh) and discharge BESS -> settles at 100% Spot (ignoring 60% PPA $44)!
        var peakWorld = worldAfterCharge with
        {
            WeatherSite = worldAfterCharge.WeatherSite with { MinuteOfDay = 17 * 60 }
        };
        var disCmd = new CommandEnvelope(
            "bess-dis", 2, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001",
            CommandType.SET_BESS_PCS_MODE,
            new Dictionary<string, string> { ["mode"] = nameof(BessPcsMode.DISCHARGE_ARBITRAGE) });

        double cashBeforeDischarge = peakWorld.PlantBessGrid.CashBalanceUsd;
        var disOut = await engine.ExecuteTickAsync(
            new EngineTickInput(2, 60, peakWorld, [disCmd], [], new WindPark.Core.Rng.DeterministicRng(94101UL, "pbg", 2)),
            CancellationToken.None);
        var afterDischarge = disOut.StatePatch!(peakWorld).PlantBessGrid;

        Assert.Equal(0.0, afterDischarge.PoiImportMw, precision: 2);
        Assert.True(afterDischarge.PoiExportMw >= 3.5, $"Expected ~4 MW discharge export, got {afterDischarge.PoiExportMw:F2} MW");
        // At $100/MWh 100% Spot, 4 MWh earns $400 (far above blended PPA $66.40/MWh -> $265.60) and yields huge net profit over $80 buy cost!
        double sellRevenue = afterDischarge.CashBalanceUsd - cashBeforeDischarge;
        Assert.True(sellRevenue >= 350.0, $"Expected 100% Spot discharge revenue (~$400), got ${sellRevenue:F2}");
        Assert.True(sellRevenue > buyCost * 3.0, $"Expected strong buy-low/sell-high arbitrage profit (buy=${buyCost:F2}, sell=${sellRevenue:F2})");
    }

    [Fact]
    public async Task PartialWind_UsesFreeWindFirst_AndImportsOnlyShortfallFromGrid()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var initial = CreateParkedFarmWorld(spotPriceUsdPerMwh: 25.0, initialSocPct: 20.0);

        // Give TUR-001 1.5 MW of live wind output; BESS is 4.0 MW -> must use 1.5 MW free wind + import only 2.5 MW!
        var turbines = initial.TurbineFleet.Turbines.ToList();
        turbines[0] = turbines[0] with { ParkedByOperator = false, ActivePowerMw = 1.5, OperationalState = TurbineOperationalState.NOMINAL };
        initial = initial with { TurbineFleet = initial.TurbineFleet with { Turbines = turbines } };

        var flatMarket = bundle.Map.SafeMarketProfile with { HourlyPriceOffsetsUsdPerMwh = new double[24] };
        var economy = bundle.Map.EconomyProfile with { BaseWholesalePriceUsdPerMwh = 25.0, CrewPayrollMultiplier = 0.0 };
        await using var orch = new SimulationOrchestrator(
            94102UL, 60, initial,
            [new PlantBessGridEngine(economyProfile: economy, marketProfile: flatMarket, mapMaxPads: bundle.Map.MaxPads)],
            enforceWallClockWatchdog: false);

        orch.EnqueueCommand(new CommandEnvelope(
            "bess-chg", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001",
            CommandType.SET_BESS_PCS_MODE,
            new Dictionary<string, string> { ["mode"] = nameof(BessPcsMode.CHARGE_ARBITRAGE) }));

        await orch.StepTickAsync();
        var p = orch.CurrentState.PlantBessGrid;

        Assert.Equal(2.5, p.PoiImportMw, precision: 2);
        Assert.Equal(0.0, p.PoiExportMw, precision: 2);
        Assert.Equal(Math.Round(2.5 * p.SpotPriceUsdPerMwh, 2), p.TickGridImportCostUsd, precision: 1);
    }

    [Fact]
    public async Task NegativeSpotPrice_GridImportCharging_PaysOperatorToAbsorbOversupply()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var initial = CreateParkedFarmWorld(spotPriceUsdPerMwh: -15.0, initialSocPct: 20.0);

        double[] negOffsets = Enumerable.Repeat(-35.0, 24).ToArray();
        var negMarket = bundle.Map.SafeMarketProfile with { HourlyPriceOffsetsUsdPerMwh = negOffsets };
        var economy = bundle.Map.EconomyProfile with { BaseWholesalePriceUsdPerMwh = 20.0, CrewPayrollMultiplier = 0.0 };

        await using var orch = new SimulationOrchestrator(
            94103UL, 60, initial,
            [new PlantBessGridEngine(economyProfile: economy, marketProfile: negMarket, mapMaxPads: bundle.Map.MaxPads)],
            enforceWallClockWatchdog: false);

        orch.EnqueueCommand(new CommandEnvelope(
            "bess-chg", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001",
            CommandType.SET_BESS_PCS_MODE,
            new Dictionary<string, string> { ["mode"] = nameof(BessPcsMode.CHARGE_ARBITRAGE) }));

        double cashBefore = orch.CurrentState.PlantBessGrid.CashBalanceUsd;
        await orch.StepTickAsync();
        var p = orch.CurrentState.PlantBessGrid;

        Assert.True(p.SpotPriceUsdPerMwh < 0.0, $"Expected negative spot price, got {p.SpotPriceUsdPerMwh}");
        Assert.Equal(4.0, p.PoiImportMw, precision: 2);
        Assert.True(p.TickGridImportCostUsd < 0.0, $"Expected negative grid import cost (credit), got {p.TickGridImportCostUsd}");
        Assert.True(p.CashBalanceUsd > cashBefore + 40.0, $"Expected revenue credit from negative spot import, delta=${p.CashBalanceUsd - cashBefore:F2}");
        Assert.True(p.BessSocPct > 40.0);
    }

    [Fact]
    public async Task AutoPlantBalance_ChargeCurtailment_AndOpenSubstation_NeverImportFromGrid()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var initial = CreateParkedFarmWorld(spotPriceUsdPerMwh: 15.0, initialSocPct: 30.0);

        await using var orch = new SimulationOrchestrator(
            94104UL, 60, initial,
            [new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile, mapMaxPads: bundle.Map.MaxPads)],
            enforceWallClockWatchdog: false);

        // 1. AUTO_PLANT_BALANCE stays wind-only (0 MW grid import).
        orch.EnqueueCommand(new CommandEnvelope(
            "bess-auto", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001",
            CommandType.SET_BESS_PCS_MODE,
            new Dictionary<string, string> { ["mode"] = nameof(BessPcsMode.AUTO_PLANT_BALANCE) }));
        await orch.StepTickAsync();
        Assert.Equal(0.0, orch.CurrentState.PlantBessGrid.PoiImportMw, precision: 2);

        // 2. CHARGE_CURTAILMENT stays wind-only (0 MW grid import).
        orch.EnqueueCommand(new CommandEnvelope(
            "bess-curt", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001",
            CommandType.SET_BESS_PCS_MODE,
            new Dictionary<string, string> { ["mode"] = nameof(BessPcsMode.CHARGE_CURTAILMENT) }));
        await orch.StepTickAsync();
        Assert.Equal(0.0, orch.CurrentState.PlantBessGrid.PoiImportMw, precision: 2);

        // 3. Open SUB-001 breaker + CHARGE_ARBITRAGE -> islanded from grid, MUST NOT import!
        orch.EnqueueCommand(new CommandEnvelope(
            "open-sub", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.ISOLATE_ELECTRICAL_ASSET,
            new Dictionary<string, string>()));
        orch.EnqueueCommand(new CommandEnvelope(
            "bess-arb-open", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001",
            CommandType.SET_BESS_PCS_MODE,
            new Dictionary<string, string> { ["mode"] = nameof(BessPcsMode.CHARGE_ARBITRAGE) }));
        await orch.StepTickAsync();
        Assert.Equal(0.0, orch.CurrentState.PlantBessGrid.PoiImportMw, precision: 2);
    }
}
