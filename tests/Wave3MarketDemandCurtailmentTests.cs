using WindPark.Adapters.SnapshotProjector;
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

/// <summary>
/// BL-047 headless verification suite covering realistic diurnal/seasonal electricity demand &amp; wholesale pricing,
/// negative-price BESS charging, economic curtailment preventing negative-price losses, transmission congestion
/// capping export while BESS absorbs excess, external utility grid feed, multi-month demand growth,
/// and non-double-counted 6-bucket Lost-MWh attribution.
/// </summary>
public sealed class Wave3MarketDemandCurtailmentTests
{
    private static SimulationOrchestrator BuildOrchestrator(
        string mapId,
        double initialWindMps,
        int dayNumber,
        int minuteOfDay,
        double? bessSocPct = null,
        double? overridePpaShare = null,
        int minutesPerTick = 10,
        ulong seed = 60101UL,
        bool expirePtcAndRec = false)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var market = bundle.Map.SafeMarketProfile;
        if (overridePpaShare.HasValue)
        {
            market = market with { PpaShareRatio = overridePpaShare.Value };
        }
        if (expirePtcAndRec)
        {
            market = market with { StateRecUsdPerMwh = 0.0 };
        }

        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: initialWindMps);
        world = world with
        {
            WeatherSite = world.WeatherSite with
            {
                DayNumber = dayNumber,
                MinuteOfDay = minuteOfDay
            },
            PlantBessGrid = world.PlantBessGrid with
            {
                BessSocPct = bessSocPct ?? world.PlantBessGrid.BessSocPct
            }
        };
        if (expirePtcAndRec)
        {
            world = world with
            {
                TurbineFleet = world.TurbineFleet with
                {
                    Turbines = world.TurbineFleet.Turbines
                        .Select(static t => t with { OperatingHours = ExpansionPricingPolicy.FederalPtcEligibilityOperatingHours + 1_000.0 })
                        .ToList()
                }
            };
        }

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(events: [], map: bundle.Map),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(),
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: market)
        ];

        return new SimulationOrchestrator(seed, minutesPerTick, world, engines, enforceWallClockWatchdog: false);
    }

    [Fact]
    public async Task OvernightNegativePriceSurge_BessChargesInsteadOfSpilling_AndSoCStaysClamped()
    {
        // Nebraska SPP at 02:00 AM (MinuteOfDay = 120) in Spring shoulder has deep negative wholesale spot prices.
        await using var orch = BuildOrchestrator(
            mapId: "nebraska-great-plains",
            initialWindMps: 11.5,
            dayNumber: 45,
            minuteOfDay: 120,
            bessSocPct: 40.0,
            minutesPerTick: 10);

        // Enable unified Auto mode and EMS Arbitrage rules with charge threshold at $5/MWh so negative prices immediately route wind to BESS.
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-neg-mode", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001",
            CommandType.SET_BESS_PCS_MODE,
            new Dictionary<string, string> { ["mode"] = nameof(BessPcsMode.AUTO_PLANT_BALANCE) }));
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-neg-ems", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001",
            CommandType.SET_BESS_EMS_RULES,
            new Dictionary<string, string>
            {
                ["autoArbitrageEnabled"] = "true",
                ["chargeBelowUsdPerMwh"] = "5",
                ["dischargeAboveUsdPerMwh"] = "65",
                ["reserveSocFloorPct"] = "20"
            }));

        double initialSoc = orch.CurrentState.PlantBessGrid.BessSocPct;
        double initialSoh = orch.CurrentState.PlantBessGrid.BessSohPct;

        for (int i = 0; i < 8; i++)
        {
            await orch.StepTickAsync();
            var p = orch.CurrentState.PlantBessGrid;
            Assert.InRange(p.BessSocPct, 0.0, 100.0);
            Assert.True(p.PoiExportMw <= p.MaxExportMw + 0.05, $"POI export {p.PoiExportMw} exceeded maxExportMw {p.MaxExportMw}");
        }

        var endPlant = orch.CurrentState.PlantBessGrid;
        Assert.True(endPlant.SpotPriceUsdPerMwh < 0.0, $"Expected negative overnight SPP spot price, got ${endPlant.SpotPriceUsdPerMwh:F2}/MWh");
        Assert.Equal(BessPcsMode.AUTO_PLANT_BALANCE, endPlant.BessPcsMode);
        Assert.Equal(BessAutoBalanceSubState.CHARGING, endPlant.AutoBalanceSubState);
        Assert.True(endPlant.BessSocPct > initialSoc + 2.0, $"Expected BESS to charge during negative-price wind surge ({initialSoc:F1}% -> {endPlant.BessSocPct:F1}%)");
        Assert.True(endPlant.BessSohPct < initialSoh, "Expected cycling SoH wear from BESS charge operation");
        Assert.Equal(24, endPlant.SafeForecast24h.Count);
    }

    [Fact]
    public async Task EconomicCurtailment_PreventsNegativePriceLoss_AndPitchesTurbinesSmoothlyToFeather()
    {
        // Pure merchant spot farm (PPA share = 0) past 10-year PTC window with 0 REC at 02:00 AM in Nebraska
        // so negative spot prices yield a genuine net negative margin (with active PTC+REC, mild negative spot stays net profitable).
        await using var orchNoCurtail = BuildOrchestrator(
            mapId: "nebraska-great-plains",
            initialWindMps: 11.5,
            dayNumber: 45,
            minuteOfDay: 120,
            bessSocPct: 50.0,
            overridePpaShare: 0.0,
            minutesPerTick: 10,
            expirePtcAndRec: true);

        await using var orchWithCurtail = BuildOrchestrator(
            mapId: "nebraska-great-plains",
            initialWindMps: 11.5,
            dayNumber: 45,
            minuteOfDay: 120,
            bessSocPct: 50.0,
            overridePpaShare: 0.0,
            minutesPerTick: 10,
            expirePtcAndRec: true);

        // Enable Economic Curtailment floor at $0/MWh on the second run (with BESS IDLE so all negative export is curtailed).
        orchWithCurtail.EnqueueCommand(new CommandEnvelope(
            "cmd-econ-curt", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.SET_ECONOMIC_CURTAILMENT_RULE,
            new Dictionary<string, string>
            {
                ["enabled"] = "true",
                ["floorUsdPerMwh"] = "0.0"
            }));

        for (int i = 0; i < 6; i++)
        {
            await orchNoCurtail.StepTickAsync();
            await orchWithCurtail.StepTickAsync();
        }

        var uncurtailed = orchNoCurtail.CurrentState.PlantBessGrid;
        var curtailed = orchWithCurtail.CurrentState.PlantBessGrid;

        Assert.True(uncurtailed.SpotPriceUsdPerMwh < 0.0);
        Assert.True(uncurtailed.PoiExportMw > 1.0, "Uncurtailed merchant farm should still be exporting into negative spot price");
        Assert.Equal(CurtailmentCause.ECONOMIC_FLOOR, curtailed.ActiveCurtailmentCause);
        Assert.Equal(0.0, curtailed.PoiExportMw, precision: 2);
        Assert.True(curtailed.CashBalanceUsd > uncurtailed.CashBalanceUsd,
            $"Economic curtailment should prevent negative-price losses (curtailed=${curtailed.CashBalanceUsd:F2} vs uncurtailed=${uncurtailed.CashBalanceUsd:F2})");
        Assert.True(curtailed.LostMwhByEconomicCurtailment > 0.5,
            "Expected curtailed MWh to be attributed cleanly to LostMwhByEconomicCurtailment");

        // Verify PPC smoothly derates turbines by pitching toward feather while keeping them spinning/ready rather than tripping offline!
        var curtailedTurbines = orchWithCurtail.CurrentState.TurbineFleet.Turbines;
        Assert.All(curtailedTurbines, t =>
        {
            Assert.NotEqual(TurbineOperationalState.FAULT_TRIP, t.OperationalState);
            Assert.Equal(TurbineOperationalState.CURTAILMENT, t.OperationalState);
            Assert.True(t.SafeTelemetry.PitchAngleDeg >= 18.0, $"Expected PPC pitch-to-feather on {t.TurbineId}, got {t.SafeTelemetry.PitchAngleDeg:F1} deg");
            Assert.True(t.SafeTelemetry.RotorRpm > 1.0, $"Expected curtailed turbine {t.TurbineId} to stay spinning/ready");
        });
    }

    [Fact]
    public async Task TransmissionCongestion_CapsPoiExport_WhileBessAbsorbsExcessAndAttributesLoss()
    {
        // Daytime moderate-high wind in Nebraska (~12 MW fleet output), apply a 4.0 MW local transmission line cap.
        await using var orch = BuildOrchestrator(
            mapId: "nebraska-great-plains",
            initialWindMps: 11.5,
            dayNumber: 45,
            minuteOfDay: 600,
            bessSocPct: 35.0,
            minutesPerTick: 10);

        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-ems-cap-mode", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001",
            CommandType.SET_BESS_PCS_MODE,
            new Dictionary<string, string> { ["mode"] = nameof(BessPcsMode.AUTO_PLANT_BALANCE) }));
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-ems-cap", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001",
            CommandType.SET_BESS_EMS_RULES,
            new Dictionary<string, string>
            {
                ["autoArbitrageEnabled"] = "true",
                ["chargeBelowUsdPerMwh"] = "5",
                ["dischargeAboveUsdPerMwh"] = "95",
                ["reserveSocFloorPct"] = "20"
            }));

        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-tx-cong", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.DEBUG_GRID_ECONOMY_OVERRIDE,
            new Dictionary<string, string>
            {
                ["action"] = "SET_TRANSMISSION_CONGESTION_CAP",
                ["value"] = "4.0"
            }));

        double startSoc = orch.CurrentState.PlantBessGrid.BessSocPct;
        for (int i = 0; i < 6; i++)
        {
            await orch.StepTickAsync();
            var p = orch.CurrentState.PlantBessGrid;
            Assert.True(p.PoiExportMw <= p.MaxExportMw + 0.05,
                $"POI export ({p.PoiExportMw:F2} MW) must stay <= maxExportMw ({p.MaxExportMw:F2} MW)");
            Assert.InRange(p.BessSocPct, 0.0, 100.0);
        }

        var endPlant = orch.CurrentState.PlantBessGrid;
        Assert.Equal(CurtailmentCause.TRANSMISSION_CONGESTION, endPlant.ActiveCurtailmentCause);
        Assert.True(endPlant.MaxExportMw <= 4.01);
        Assert.True(endPlant.BessSocPct > startSoc, "BESS should absorb excess congested wind");
        Assert.True(endPlant.BessCapturedCurtailmentMwh > 0.1, "Expected BessCapturedCurtailmentMwh > 0 during congestion capture");
        Assert.True(endPlant.LostMwhByTransmissionCongestion > 0.1, "Expected excess beyond POI cap + BESS power to attribute to LostMwhByTransmissionCongestion");
        Assert.Equal(0.0, endPlant.LostMwhByEconomicCurtailment, precision: 4);
    }

    [Fact]
    public async Task LostMwhAttribution_SumsCleanlyWithoutDoubleCounting_AndExternalGridFeedKeepsConsumersSteady()
    {
        // Put TUR-001 into parked + LOTO lockout so Maintenance/LOTO bucket is populated cleanly.
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var lotoWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 8.5);
        var updatedTurbs = lotoWorld.TurbineFleet.Turbines.Select(t =>
            t.TurbineId == "TUR-001"
                ? t with { LotoLocked = true, ParkedByOperator = true, BreakerClosed = false, OperationalState = TurbineOperationalState.LOTO_MAINTENANCE, ActivePowerMw = 0.0 }
                : t).ToList();
        lotoWorld = lotoWorld with
        {
            WeatherSite = lotoWorld.WeatherSite with { DayNumber = 120, MinuteOfDay = 1080 },
            TurbineFleet = lotoWorld.TurbineFleet with { Turbines = updatedTurbs }
        };
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(events: [], map: bundle.Map),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(),
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile)
        ];
        await using var orch = new SimulationOrchestrator(60109UL, 10, lotoWorld, engines, enforceWallClockWatchdog: false);

        // Apply AGC curtailment cap of 5.0 MW while BESS is IDLE (no BESS discharge distorting energy balance).
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-agc-cap", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.DEBUG_GRID_ECONOMY_OVERRIDE,
            new Dictionary<string, string>
            {
                ["action"] = "SET_AGC_CURTAILMENT_CAP",
                ["value"] = "5.0"
            }));

        double totalRatedMwh = 0.0;
        double totalExportedMwh = 0.0;
        double tickHours = 10.0 / 60.0;

        for (int i = 0; i < 6; i++)
        {
            await orch.StepTickAsync();
            var w = orch.CurrentState;
            totalRatedMwh += w.TurbineFleet.Turbines.Sum(t => t.RatedPowerMw) * tickHours;
            totalExportedMwh += w.PlantBessGrid.PoiExportMw * tickHours;
        }

        var plant = orch.CurrentState.PlantBessGrid;
        double sumLostBuckets = plant.LostMwhByWindDeficit
            + plant.LostMwhByMaintenanceLoto
            + plant.LostMwhByFaultDerate
            + plant.LostMwhByAgcCurtailment
            + plant.LostMwhByTransmissionCongestion
            + plant.LostMwhByEconomicCurtailment;

        // Verify summary roll-up equals sum of the 3 curtailment causes with zero double-counting.
        Assert.Equal(
            plant.LostMwhByAgcCurtailment + plant.LostMwhByTransmissionCongestion + plant.LostMwhByEconomicCurtailment,
            plant.LostMwhByCurtailment,
            precision: 3);

        // Verify total accounting balance: Exported + All 6 Lost Buckets == Total Rated MWh (within rounding tolerance).
        Assert.InRange(Math.Abs((totalExportedMwh + sumLostBuckets) - totalRatedMwh), 0.0, 0.35);
        Assert.True(plant.LostMwhByWindDeficit > 0.0, "Expected wind deficit at 8.5 m/s");
        Assert.True(plant.LostMwhByMaintenanceLoto > 0.0, "Expected LOTO loss for TUR-001");

        // Verify External Utility Grid Feed bridges unmet evening demand & keeps consumers NOMINAL_STEADY!
        Assert.True(plant.ExternalGridFeedMw > 1.0,
            $"Expected ExternalGridFeedMw > 1 MW during evening peak (demand={plant.GridDemandMw:F1}, export={plant.PoiExportMw:F1})");

        var snap = ScadaSnapshotProjector.Project(orch.CurrentState, [], [], []);
        var consumerVisual = ConsumerGridPowerEvaluator.Evaluate(snap);
        Assert.Equal(ConsumerPowerVisualState.NOMINAL_STEADY, consumerVisual.VisualState);
        Assert.Contains("EXT GRID", consumerVisual.StatusLabel, StringComparison.OrdinalIgnoreCase);

        // Verify multi-month secular demand growth (Day 105 Summer peak > Day 15 Spring shoulder at same evening hour,
        // anchored to the April 1 Spring career start SeasonStartDayOfYear = 91).
        await using var orchMonth1 = BuildOrchestrator("nebraska-great-plains", 9.0, dayNumber: 15, minuteOfDay: 1080);
        await using var orchMonth4 = BuildOrchestrator("nebraska-great-plains", 9.0, dayNumber: 105, minuteOfDay: 1080);
        await orchMonth1.StepTickAsync();
        await orchMonth4.StepTickAsync();
        Assert.Equal(SeasonPreset.SPRING_FALL, orchMonth1.CurrentState.PlantBessGrid.SeasonPreset);
        Assert.Equal(SeasonPreset.SUMMER, orchMonth4.CurrentState.PlantBessGrid.SeasonPreset);
        Assert.True(orchMonth4.CurrentState.PlantBessGrid.GridDemandMw > orchMonth1.CurrentState.PlantBessGrid.GridDemandMw,
            $"Expected Summer Peak demand ({orchMonth4.CurrentState.PlantBessGrid.GridDemandMw:F1} MW) > Spring demand ({orchMonth1.CurrentState.PlantBessGrid.GridDemandMw:F1} MW)");
    }
}
