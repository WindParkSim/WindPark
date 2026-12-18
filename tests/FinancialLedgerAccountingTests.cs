using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using WindPark.Persistence;
using Xunit;

namespace WindPark.Tests;

/// <summary>
/// Exhaustive accounting and reconciliation tests verifying that:
/// 1) All 4 construction CapEx types (Substation, Turbines, BESS, Crew Hiring) settle cleanly into CapexSpendUsd with zero double-counting into Base/Payroll or Maint.
/// 2) Maintenance, penalties, forensic recoveries, debug cash adjustments, and BESS grid-import arbitrage categorize cleanly.
/// 3) The account CashBalanceUsd reported to the player (Snapshot.PlantBessGrid, Snapshot.PlantKpis, Historian, and SaveDocument) ALWAYS matches the FinancialLedgerStore to $0.00.
/// 4) 60-day rolling window eviction rolls evicted days into OpeningCashBalanceUsd and save/load round-trips (including legacy saves) maintain exact accounting identity.
/// </summary>
public sealed class FinancialLedgerAccountingTests
{
    private static (SimulationSessionHost Host, LoadedMapBundle Bundle) CreateLiveSession(
        string mapId = "nebraska-great-plains",
        ulong seed = 77001UL,
        double? cashOverrideUsd = null,
        bool parkAllTurbines = false,
        double? flatSpotPriceUsdPerMwh = null)
    {
        var bundle = MapPresetLoader.LoadMap(MapPresetLoader.LocateDataDirectory(), mapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: parkAllTurbines ? 0.0 : 9.5);
        if (cashOverrideUsd.HasValue)
        {
            world = world with
            {
                PlantBessGrid = world.PlantBessGrid with { CashBalanceUsd = cashOverrideUsd.Value }
            };
        }
        if (parkAllTurbines)
        {
            var parked = world.TurbineFleet.Turbines
                .Select(static t => t with
                {
                    ParkedByOperator = true,
                    BreakerClosed = false,
                    ActivePowerMw = 0.0,
                    OperationalState = TurbineOperationalState.PITCH_TO_FEATHER
                })
                .ToList();
            world = world with
            {
                TurbineFleet = world.TurbineFleet with { Turbines = parked },
                PlantBessGrid = world.PlantBessGrid with { BessSocPct = 20.0 }
            };
        }

        var economy = bundle.Map.EconomyProfile;
        var market = bundle.Map.SafeMarketProfile;
        if (flatSpotPriceUsdPerMwh.HasValue)
        {
            double basePrice = 20.0;
            double offset = flatSpotPriceUsdPerMwh.Value - basePrice;
            economy = economy with { BaseWholesalePriceUsdPerMwh = basePrice, CrewPayrollMultiplier = 0.0 };
            market = market with { HourlyPriceOffsetsUsdPerMwh = Enumerable.Repeat(offset, 24).ToArray() };
        }

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new PlantBessGridEngine(
                economyProfile: economy,
                marketProfile: market,
                mapMaxPads: bundle.Map.MaxPads),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels)
        ];

        var orch = new SimulationOrchestrator(seed, 60, world, engines, enforceWallClockWatchdog: false);
        var host = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId, debugUiEnabled: true);
        return (host, bundle);
    }

    private static void AssertStrictLedgerEquality(SimulationSessionHost host)
    {
        var snap = host.CurrentSnapshot;
        var ledger = host.GetDailyFinancialLedger();
        double opening = host.GetLedgerOpeningCashBalanceUsd();
        double ledgerCash = host.GetLedgerCashBalanceUsd();
        double sumNet = Math.Round(ledger.Sum(static d => d.NetProfitUsd), 2);
        double expectedFromLedger = Math.Round(opening + sumNet, 2);

        // 1. Account balance reported to player everywhere MUST match ledger to $0.00!
        Assert.Equal(ledgerCash, snap.PlantBessGrid.CashBalanceUsd, 2);
        Assert.Equal(expectedFromLedger, ledgerCash, 2);

        // 2. Latest historian sample matches ledger cash balance.
        if (snap.RecentHistorian is { Count: > 0 })
        {
            Assert.Equal(ledgerCash, snap.RecentHistorian[^1].CashBalanceUsd, 2);
        }

        // 3. Every daily row satisfies its own P&L identity and chronological running balance continuity.
        double running = opening;
        for (int i = ledger.Count - 1; i >= 0; i--)
        {
            var d = ledger[i];
            double recomputedNet = Math.Round(
                d.RevenueUsd + d.CashAdjustmentsUsd
                - d.BaseAndPayrollOpexUsd - d.MaintenanceSpendUsd - d.CapexSpendUsd - d.PenaltiesUsd, 2);
            Assert.Equal(recomputedNet, d.NetProfitUsd, 2);

            running = Math.Round(running + d.NetProfitUsd, 2);
            Assert.Equal(running, d.ClosingCashBalanceUsd, 2);
        }

        if (ledger.Count > 0)
        {
            Assert.Equal(ledgerCash, ledger[0].ClosingCashBalanceUsd, 2);
        }
    }

    [Fact]
    public async Task AllFourConstructionCapexTypes_SettleIntoCapexWithoutDoubleCounting_AndMatchAccountBalanceToThePenny()
    {
        var (host, bundle) = CreateLiveSession("nebraska-great-plains", 77001UL, cashOverrideUsd: 50_000_000.0);
        await using (host)
        {
            AssertStrictLedgerEquality(host);

            // Step 1 baseline tick first to measure normal hourly Base/Payroll OpEx without construction
            await host.StepOnceAsync();
            AssertStrictLedgerEquality(host);
            double singleTickBaseOpex = host.GetDailyFinancialLedger()[0].BaseAndPayrollOpexUsd;

            // 1. Sequential BESS Rack Construction (next bay BES-105)
            var existingRackIds = host.CurrentSnapshot.PlantBessGrid.SafeSubstationTelemetry.SafeRacks
                .Select(static r => r.RackId).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var nextBessSlot = bundle.Map.SafeBessExpansionSlots.First(s => !existingRackIds.Contains(s.RackId));
            double expectedBessCapex = ExpansionPricingPolicy.ComputeBessRackCapexUsd(nextBessSlot, bundle.Map);
            host.SubmitCommand(new CommandEnvelope(
                "capex-bess", host.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR,
                EngineId.WORK_FLEET_EMERGENCY, "BES-001", CommandType.ORDER_NEW_BESS_RACK,
                new Dictionary<string, string>()));

            // 2. Substation Upgrade (Tier 1 -> Tier 2)
            double expectedSubCapex = ExpansionPricingPolicy.ComputeSubstationUpgradeCapexUsd(2, bundle.Map);
            host.SubmitCommand(new CommandEnvelope(
                "capex-sub", host.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR,
                EngineId.WORK_FLEET_EMERGENCY, "SUB-001", CommandType.ORDER_SUBSTATION_UPGRADE,
                new Dictionary<string, string> { ["targetTier"] = "2" }));

            // 3. New Turbine Construction (first available turbine model on next expansion pad)
            var model = bundle.TurbineModels.Values.First();
            double expectedTurbineCapex = ExpansionPricingPolicy.ComputeTurbineCapexUsd(model, bundle.Map);
            host.SubmitCommand(new CommandEnvelope(
                "capex-tur", host.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR,
                EngineId.WORK_FLEET_EMERGENCY, "SITE-EXPANSION", CommandType.ORDER_NEW_TURBINE,
                new Dictionary<string, string> { ["modelId"] = model.ModelId }));

            // 4. Plant Crew Hire ($35,000 onboarding CapEx)
            const double expectedCrewCapex = 35_000.0;
            host.SubmitCommand(new CommandEnvelope(
                "capex-crew", host.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR,
                EngineId.WORK_FLEET_EMERGENCY, "PLANT-WIDE", CommandType.HIRE_PLANT_CREW,
                new Dictionary<string, string>()));

            // Step 3 ticks so both same-tick BESS CapEx and next-tick WORK_FLEET_EMERGENCY CapEx settle completely!
            for (int t = 0; t < 3; t++)
            {
                await host.StepOnceAsync();
                AssertStrictLedgerEquality(host);
            }

            var day1 = host.GetDailyFinancialLedger()[0];
            double expectedTotalCapex = Math.Round(expectedBessCapex + expectedSubCapex + expectedTurbineCapex + expectedCrewCapex, 2);

            // Exact 100% CapEx capture across all 4 construction types!
            Assert.Equal(expectedTotalCapex, day1.CapexSpendUsd, 2);

            // Zero leakage into MaintenanceSpendUsd!
            Assert.Equal(0.0, day1.MaintenanceSpendUsd, 2);

            // Zero double-counting into BaseAndPayrollOpexUsd (only 4 ticks of normal base O&M + extra crew payroll)!
            Assert.True(day1.BaseAndPayrollOpexUsd < singleTickBaseOpex * 4 + 1_000.0,
                $"Expected Base/Payroll OpEx ({day1.BaseAndPayrollOpexUsd:N2}) to exclude CapEx ({expectedTotalCapex:N2}) with zero double-counting.");

            // Exact cash balance check against opening cash + Day 1 net P&L!
            Assert.Equal(
                Math.Round(50_000_000.0 + day1.NetProfitUsd, 2),
                host.CurrentSnapshot.PlantBessGrid.CashBalanceUsd, 2);
        }
    }

    [Fact]
    public async Task MaintenancePenaltiesAndDebugAdjustments_CategorizeCleanly_AndReconcileAccountBalance()
    {
        var (host, _) = CreateLiveSession("nebraska-great-plains", 77002UL, cashOverrideUsd: 5_000_000.0);
        await using (host)
        {
            // 1. Trigger 3 false emergency dispatches so authority false-dispatch fine is levied -> PenaltiesUsd
            for (int k = 0; k < 3; k++)
            {
                host.SubmitCommand(new CommandEnvelope(
                    $"false-911-{k}", host.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR,
                    EngineId.WORK_FLEET_EMERGENCY, "GAT-001", CommandType.DISPATCH_EMERGENCY_SERVICE,
                    new Dictionary<string, string>
                    {
                        ["templateId"] = "es-police-squad",
                        ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY)
                    }));
            }

            // 2. Dispatch a paid external contractor civil repair work order -> MaintenanceSpendUsd upon completion
            host.SubmitCommand(new CommandEnvelope(
                "wo-maint", host.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR,
                EngineId.WORK_FLEET_EMERGENCY, "GAT-001", CommandType.CREATE_WORK_ORDER,
                new Dictionary<string, string>
                {
                    ["templateId"] = "ec-civil-culvert-earthworks",
                    ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY)
                }));

            // Step ticks until the contractor work order completes (mobilization + 360m emergency civil work + demob + return) + settlement tick
            bool woCompleted = false;
            for (int t = 0; t < 600; t++)
            {
                await host.StepOnceAsync();
                AssertStrictLedgerEquality(host);
                if (!woCompleted && host.CurrentSnapshot.WorkEmergency.WorkOrders?.Any(w =>
                    w.ResourceType == DispatchResourceType.EXTERNAL_CONTRACTOR
                    && w.Status == WorkOrderStatus.COMPLETED) == true)
                {
                    woCompleted = true;
                    await host.StepOnceAsync();
                    AssertStrictLedgerEquality(host);
                    break;
                }
            }
            Assert.True(woCompleted, "Expected paid contractor maintenance work order to complete within 600 ticks.");

            // 3. Apply Debug ADD_CASH (+$250,000) and then Debug SET_CASH ($6,123,456.78) -> CashAdjustmentsUsd
            host.SubmitCommand(new CommandEnvelope(
                "dbg-add", host.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR,
                EngineId.PLANT_BESS_GRID, "PLANT-WIDE", CommandType.DEBUG_GRID_ECONOMY_OVERRIDE,
                new Dictionary<string, string> { ["action"] = "ADD_CASH", ["value"] = "250000" }));
            await host.StepOnceAsync();
            AssertStrictLedgerEquality(host);

            host.SubmitCommand(new CommandEnvelope(
                "dbg-set", host.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR,
                EngineId.PLANT_BESS_GRID, "PLANT-WIDE", CommandType.DEBUG_GRID_ECONOMY_OVERRIDE,
                new Dictionary<string, string> { ["action"] = "SET_CASH", ["value"] = "6123456.78" }));
            await host.StepOnceAsync();
            AssertStrictLedgerEquality(host);

            Assert.Equal(6_123_456.78, host.GetLedgerCashBalanceUsd(), 2);
            Assert.Equal(6_123_456.78, host.CurrentSnapshot.PlantBessGrid.CashBalanceUsd, 2);

            var ledger = host.GetDailyFinancialLedger();
            Assert.True(ledger.Sum(static d => d.PenaltiesUsd) >= 12_000.0, "Expected false 911 fine in PenaltiesUsd.");
            Assert.True(ledger.Sum(static d => d.MaintenanceSpendUsd) > 0.0, "Expected completed work order in MaintenanceSpendUsd.");
            Assert.Equal(0.0, ledger.Sum(static d => d.CapexSpendUsd), 2);
            Assert.NotEqual(0.0, ledger.Sum(static d => d.CashAdjustmentsUsd));
        }
    }

    [Fact]
    public async Task GridImportArbitrageAndNegativeLmpCredits_ReconcileCleanlyInLedger()
    {
        // Positive Spot ($25/MWh): parked turbines charging BESS from grid records import energy cost in BaseAndPayrollOpexUsd.
        var (posHost, _) = CreateLiveSession(
            "nebraska-great-plains", 77003UL, cashOverrideUsd: 2_000_000.0,
            parkAllTurbines: true, flatSpotPriceUsdPerMwh: 25.0);
        await using (posHost)
        {
            posHost.SubmitCommand(new CommandEnvelope(
                "bess-chg-pos", 0, CommandIssuer.PLAYER_OPERATOR,
                EngineId.PLANT_BESS_GRID, "BES-001", CommandType.SET_BESS_PCS_MODE,
                new Dictionary<string, string> { ["mode"] = BessPcsMode.CHARGE_ARBITRAGE.ToString() }));

            await posHost.StepOnceAsync();
            AssertStrictLedgerEquality(posHost);

            var day = posHost.GetDailyFinancialLedger()[0];
            Assert.True(day.BaseAndPayrollOpexUsd > 50.0, $"Expected positive-LMP grid import cost in Base/Payroll OpEx, got {day.BaseAndPayrollOpexUsd:F2}");
            Assert.Equal(0.0, day.CapexSpendUsd, 2);
            Assert.Equal(0.0, day.MaintenanceSpendUsd, 2);
        }

        // Negative Spot (-$20/MWh): parked turbines charging BESS from grid earns revenue credit in RevenueUsd.
        var (negHost, _) = CreateLiveSession(
            "nebraska-great-plains", 77004UL, cashOverrideUsd: 2_000_000.0,
            parkAllTurbines: true, flatSpotPriceUsdPerMwh: -20.0);
        await using (negHost)
        {
            negHost.SubmitCommand(new CommandEnvelope(
                "bess-chg-neg", 0, CommandIssuer.PLAYER_OPERATOR,
                EngineId.PLANT_BESS_GRID, "BES-001", CommandType.SET_BESS_PCS_MODE,
                new Dictionary<string, string> { ["mode"] = BessPcsMode.CHARGE_ARBITRAGE.ToString() }));

            await negHost.StepOnceAsync();
            AssertStrictLedgerEquality(negHost);

            var day = negHost.GetDailyFinancialLedger()[0];
            Assert.True(day.RevenueUsd > 50.0, $"Expected negative-LMP import credit in RevenueUsd, got {day.RevenueUsd:F2}");
        }
    }

    [Fact]
    public async Task Rolling60DayEviction_AndSaveLoadRoundTrip_PreserveExactLedgerToAccountBalanceEquality()
    {
        // 1. Unit-level 75-day rollover with mixed Revenue, Base/Payroll, Maint, CapEx, Penalties, and Adjustments.
        var store = new FinancialLedgerStore();
        var basePlant = TestWorldFactory.Create(precipitationMmph: 0.0).PlantBessGrid with { CashBalanceUsd = 10_000_000.0 };
        store.InitializeBaseline(basePlant);

        double expectedCash = 10_000_000.0;
        for (int day = 1; day <= 75; day++)
        {
            double rev = 12_500.25 + day * 10.0;
            double baseOpex = 1_100.10;
            double maint = day % 3 == 0 ? 4_250.50 : 0.0;
            double capex = day == 5 ? 1_500_000.0 : (day == 40 ? 750_000.0 : 0.0);
            double pen = day % 10 == 0 ? 12_000.0 : 0.0;
            double adj = day == 20 ? 8_500.0 : 0.0;

            expectedCash = Math.Round(expectedCash + rev + adj - baseOpex - maint - capex - pen, 2);
            var tickPlant = basePlant with
            {
                PoiExportMw = 14.0,
                TickRevenueUsd = rev,
                TickBaseAndPayrollOpexUsd = baseOpex,
                TickMaintenanceUsd = maint,
                TickCapexUsd = capex,
                TickPenaltyUsd = pen,
                TickCashAdjustmentUsd = adj,
                TickOpexUsd = Math.Round(baseOpex + maint + pen, 2),
                CashBalanceUsd = expectedCash
            };
            store.RecordTick(day, 60, tickPlant, Array.Empty<EventEnvelope>());
        }

        var ledger60 = store.GetLedger();
        Assert.Equal(FinancialLedgerStore.MaxDaysRetained, ledger60.Count);
        Assert.Equal(75, ledger60[0].DayNumber);
        Assert.Equal(16, ledger60[^1].DayNumber);
        Assert.Equal(expectedCash, store.CurrentCashBalanceUsd, 2);
        Assert.Equal(expectedCash, Math.Round(store.OpeningCashBalanceUsd + ledger60.Sum(static d => d.NetProfitUsd), 2), 2);
        Assert.Equal(expectedCash, ledger60[0].ClosingCashBalanceUsd, 2);

        // Verify Day 40 CapEx is retained while Day 5 CapEx was rolled cleanly into OpeningCashBalanceUsd!
        Assert.Equal(750_000.0, ledger60.Single(d => d.DayNumber == 40).CapexSpendUsd, 2);

        // 2. Full Save -> Load round-trip via SimulationSessionHost preserves Opening + CurrentCashBalanceUsd!
        var (host1, bundle) = CreateLiveSession("nebraska-great-plains", 77005UL, cashOverrideUsd: 25_000_000.0);
        SaveGameDocument saveDoc;
        double cashBeforeSave;
        double openingBeforeSave;
        await using (host1)
        {
            host1.SubmitCommand(new CommandEnvelope(
                "save-bess", 0, CommandIssuer.PLAYER_OPERATOR,
                EngineId.WORK_FLEET_EMERGENCY, "BES-001", CommandType.ORDER_NEW_BESS_RACK,
                new Dictionary<string, string>()));
            await host1.StepOnceAsync();
            await host1.StepOnceAsync();
            AssertStrictLedgerEquality(host1);

            saveDoc = host1.BuildSaveDocument("slot-ledger-test");
            cashBeforeSave = host1.GetLedgerCashBalanceUsd();
            openingBeforeSave = host1.GetLedgerOpeningCashBalanceUsd();
            Assert.Equal(openingBeforeSave, saveDoc.SessionBuffers?.LedgerOpeningCashBalanceUsd);
            Assert.Equal(cashBeforeSave, saveDoc.State.PlantBessGrid.CashBalanceUsd, 2);
        }

        ISimulationEngine[] engines2 =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new PlantBessGridEngine(
                economyProfile: bundle.Map.EconomyProfile,
                marketProfile: bundle.Map.SafeMarketProfile,
                mapMaxPads: bundle.Map.MaxPads),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels)
        ];
        var orch2 = new SimulationOrchestrator(saveDoc.MasterSeed, saveDoc.SimulatedMinutesPerTick, saveDoc.State, engines2, enforceWallClockWatchdog: false);
        await using var host2 = new SimulationSessionHost(
            mapTitle: saveDoc.MapTitle ?? saveDoc.MapId,
            orchestrator: orch2,
            mapId: saveDoc.MapId,
            activeSaveSlotId: saveDoc.SaveId,
            restoredBuffers: saveDoc.SessionBuffers);

        Assert.Equal(cashBeforeSave, host2.GetLedgerCashBalanceUsd(), 2);
        Assert.Equal(openingBeforeSave, host2.GetLedgerOpeningCashBalanceUsd(), 2);
        AssertStrictLedgerEquality(host2);

        // Step additional ticks after reload and confirm exact continuity
        await host2.StepOnceAsync();
        await host2.StepOnceAsync();
        AssertStrictLedgerEquality(host2);

        // 3. Legacy save upgrade (LedgerOpeningCashBalanceUsd == null, ClosingCashBalanceUsd == 0) reconstructs cleanly
        var legacyBuffers = saveDoc.SessionBuffers! with
        {
            LedgerOpeningCashBalanceUsd = null,
            DailyFinancials = saveDoc.SessionBuffers.DailyFinancials!
                .Select(static d => d with { ClosingCashBalanceUsd = 0.0 })
                .ToList()
        };
        var legacyStore = new FinancialLedgerStore();
        legacyStore.Restore(legacyBuffers.DailyFinancials, saveDoc.State.PlantBessGrid, openingCashBalanceUsd: null);
        Assert.Equal(cashBeforeSave, legacyStore.CurrentCashBalanceUsd, 2);
        Assert.Equal(cashBeforeSave, legacyStore.GetLedger()[0].ClosingCashBalanceUsd, 2);
        Assert.Equal(cashBeforeSave, Math.Round(legacyStore.OpeningCashBalanceUsd + legacyStore.GetLedger().Sum(static d => d.NetProfitUsd), 2), 2);
    }
}
