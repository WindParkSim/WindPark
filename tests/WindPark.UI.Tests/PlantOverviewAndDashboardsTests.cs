using WindPark.Adapters.CommandRouter;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.Helpers;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

public sealed class PlantOverviewAndDashboardsTests
{
    [Fact]
    public void PowerBalanceAndBorders_NegativePriceOverProduction_HighlightsOnlyMarketCardBorderAndTriggersRedZebraLoss()
    {
        var snap = BuildSnapshot(
            genMw: 35.6,
            ratedMw: 42.0,
            demandMw: 14.0,
            poiExportMw: 31.6, // BESS charging 4 MW -> effective supply 31.6 MW > 14.0 MW demand
            spotPrice: -14.5,
            bessSoc: 41.0,
            blackout: false,
            faultUnits: 0);

        var balance = PlantOverviewMetricsCalculator.ComputePowerBalance(snap);
        var price = PlantOverviewMetricsCalculator.ComputeMarketPrice(snap);
        var strip = PlantOverviewMetricsCalculator.ComputeStatusStrip(snap);

        Assert.Equal(PowerBalanceZoneKind.SURPLUS_NEGATIVE_LOSS, balance.ZoneKind);
        Assert.Contains("OVER-PROD (LOSS)", balance.BalanceBadgeText, StringComparison.Ordinal);
        Assert.True(balance.SupplyRatio > balance.DemandRatio);

        // Restrained exception borders: ONLY Market Price card border turns red on negative LMP!
        Assert.Equal(MarketPriceTier.NEGATIVE, price.Tier);
        Assert.True(price.ShowRedCardBorder);
        Assert.Equal("-$14.5", price.FormattedPrice);

        // Fleet online badge & bottom status strip MUST remain calm nominal when fleet & grid hardware are healthy!
        Assert.Equal(OverviewStatusSeverity.NOMINAL, strip.FleetBadgeSeverity);
        Assert.Equal(OverviewStatusSeverity.NOMINAL, strip.Severity);
        Assert.Equal("12/12 ONLINE", strip.FleetBadgeText);
        Assert.Contains("Switchyard Nominal", strip.SummaryText, StringComparison.Ordinal);
    }

    [Fact]
    public void PowerBalance_DistinguishesProfitableSurplus_GridDeficit_AndBlackout()
    {
        var surplusSnap = BuildSnapshot(genMw: 28.4, ratedMw: 42.0, demandMw: 24.0, poiExportMw: 28.4, spotPrice: 46.5, bessSoc: 68.0, blackout: false, faultUnits: 0);
        var surplus = PlantOverviewMetricsCalculator.ComputePowerBalance(surplusSnap);
        Assert.Equal(PowerBalanceZoneKind.SURPLUS_PROFITABLE, surplus.ZoneKind);
        Assert.Contains("SURPLUS", surplus.BalanceBadgeText, StringComparison.Ordinal);
        Assert.False(PlantOverviewMetricsCalculator.ComputeMarketPrice(surplusSnap).ShowRedCardBorder);

        var deficitSnap = BuildSnapshot(genMw: 16.2, ratedMw: 42.0, demandMw: 31.8, poiExportMw: 20.2, spotPrice: 64.0, bessSoc: 54.0, blackout: false, faultUnits: 0);
        var deficit = PlantOverviewMetricsCalculator.ComputePowerBalance(deficitSnap);
        Assert.Equal(PowerBalanceZoneKind.DEFICIT_EXTERNAL, deficit.ZoneKind);
        Assert.Contains("DEFICIT", deficit.BalanceBadgeText, StringComparison.Ordinal);
        Assert.True(deficit.DemandRatio > deficit.SupplyRatio);

        var blackoutSnap = BuildSnapshot(genMw: 0.0, ratedMw: 42.0, demandMw: 31.0, poiExportMw: 0.0, spotPrice: 0.0, bessSoc: 16.0, blackout: true, faultUnits: 1);
        var blackout = PlantOverviewMetricsCalculator.ComputePowerBalance(blackoutSnap);
        var blackoutStrip = PlantOverviewMetricsCalculator.ComputeStatusStrip(blackoutSnap);
        Assert.Equal(PowerBalanceZoneKind.BLACKOUT_OFFLINE, blackout.ZoneKind);
        Assert.Equal(OverviewStatusSeverity.CRITICAL, blackoutStrip.Severity);
        Assert.Equal(OverviewStatusSeverity.CRITICAL, blackoutStrip.FleetBadgeSeverity);
        Assert.Contains("BLACKOUT", blackoutStrip.SummaryText, StringComparison.Ordinal);
    }

    [Fact]
    public void SmoothPriceYRange_MaintainsMinimumSpanAndTransitionsSmoothlyAcrossZero()
    {
        var (minPos, maxPos) = PlantOverviewMetricsCalculator.ComputeSmoothPriceYRange(new[] { 4.0, 2.0, 0.5 });
        var (minNeg, maxNeg) = PlantOverviewMetricsCalculator.ComputeSmoothPriceYRange(new[] { 4.0, 2.0, -0.5 });

        Assert.True(maxPos - minPos >= 30.0);
        Assert.True(maxNeg - minNeg >= 30.0);
        // Crossing from +0.5 to -0.5 must NOT cause a large jump in Y-domain bounds!
        Assert.True(Math.Abs(minPos - minNeg) < 4.0, $"Expected smooth minY transition across $0, got {minPos} -> {minNeg}");
        Assert.True(Math.Abs(maxPos - maxNeg) < 4.0, $"Expected smooth maxY transition across $0, got {maxPos} -> {maxNeg}");
        Assert.True(minNeg < 0.0 && maxNeg > 0.0);
    }

    [Fact]
    public void PlantDashboardsViewModel_AllFourTabsRenderPlainEnglishCards_AndSwitchTimeframesCleanly()
    {
        var snap = BuildSnapshot(genMw: 28.4, ratedMw: 42.0, demandMw: 24.0, poiExportMw: 28.4, spotPrice: -8.5, bessSoc: 68.0, blackout: false, faultUnits: 0);
        var host = new StubDashboardSessionHost(snap);
        var vm = new PlantDashboardsViewModel(host, PlantDashboardTab.Generation);

        foreach (var tab in Enum.GetValues<PlantDashboardTab>())
        {
            vm.ActiveTab = tab;
            Assert.Equal(8, vm.KpiCards.Count);
            Assert.NotEmpty(vm.LegendItems);
            Assert.False(string.IsNullOrWhiteSpace(vm.ChartTitle));
            foreach (var card in vm.KpiCards)
            {
                Assert.False(string.IsNullOrWhiteSpace(card.Label));
                Assert.False(string.IsNullOrWhiteSpace(card.Value));
                Assert.DoesNotContain("—", card.Label);
                Assert.DoesNotContain("—", card.Value);
            }
        }

        vm.HorizonHours = 2;
        Assert.True(vm.Is2hRange);
        Assert.Equal(7, vm.FinancialChartDayCount);

        vm.HorizonHours = 720;
        Assert.True(vm.Is30dRange);
        Assert.Equal(30, vm.FinancialChartDayCount);
    }

    [Fact]
    public void PlantDashboardsWindow_InstantiatesCleanlyAcrossAllTabsOnStaThread()
    {
        WpfTestStaRunner.Run(() =>
        {
            var snap = BuildSnapshot(genMw: 28.4, ratedMw: 42.0, demandMw: 24.0, poiExportMw: 28.4, spotPrice: 46.5, bessSoc: 68.0, blackout: false, faultUnits: 0);
            var host = new StubDashboardSessionHost(snap);
            var win = new PlantDashboardsWindow(host, PlantDashboardTab.MarketAndPrices);
            Assert.Equal(System.Windows.SizeToContent.Height, win.SizeToContent);
            win.SelectTab(PlantDashboardTab.Generation);
            win.SelectTab(PlantDashboardTab.DemandAndBess);
            win.SelectTab(PlantDashboardTab.Financials);
            win.Close();
        });
    }

    [Fact]
    public void SelectedTurbineSummaryCard_FormatsHeaderWithoutHealthOrWear_AndSurfacesPlcLossAndLoto()
    {
        var snap = BuildSnapshot(genMw: 28.4, ratedMw: 42.0, demandMw: 24.0, poiExportMw: 28.4, spotPrice: 46.5, bessSoc: 68.0, blackout: false, faultUnits: 0);
        // Set custom name on TUR-001 to verify "TURBINE // ID - {NAME}" format
        var units = snap.TurbineFleet.Turbines.ToList();
        units[0] = units[0] with { CustomName = "North Ridge Sentinel #1" };
        snap = snap with { TurbineFleet = snap.TurbineFleet with { Turbines = units } };

        var host = new StubDashboardSessionHost(snap);
        var vm = new ScadaMainViewModel(host);

        Assert.Equal("TURBINE // TUR-001", vm.SelectedTurbineHeaderPrefix);
        Assert.Equal("- North Ridge Sentinel #1", vm.SelectedTurbineHeaderName);
        Assert.Equal("BRK: CLOSED", vm.SelectedBreakerPillText);
        Assert.Equal("LOTO: CLEAR", vm.SelectedLotoPillText);
        Assert.Equal("PLC: OK", vm.SelectedPlcPillText);
        Assert.DoesNotContain("Health", vm.SelectedPowerHealthDisplay, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Wear", vm.SelectedPowerHealthDisplay, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Wear", vm.SelectedExposureDisplay, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Health", vm.SelectedTurbineClueSummary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Wear", vm.SelectedTurbineClueSummary, StringComparison.OrdinalIgnoreCase);

        // Simulate PLC Comms Loss -> live telemetry masks to "---" and hazard banner pops immediately!
        units[0] = units[0] with { PlcHeartbeatOk = false, ActivePowerMw = 0.0 };
        vm.ApplySnapshot(snap with { TurbineFleet = snap.TurbineFleet with { Turbines = units } });
        Assert.Equal("---", vm.SelectedActivePowerNumber);
        Assert.Equal("---", vm.SelectedLocalWindDisplay);
        Assert.Equal("---", vm.SelectedRotorRpmDisplay);
        Assert.Equal("---", vm.SelectedBladePitchDisplay);
        Assert.Equal("PLC: FAULT", vm.SelectedPlcPillText);
        Assert.Equal("BRK: UNKNOWN", vm.SelectedBreakerPillText);
        Assert.Equal(System.Windows.Visibility.Visible, vm.SelectedHazardVisibility);
        Assert.Contains("CONTROLLER COMMS LOSS", vm.SelectedHazardText, StringComparison.Ordinal);

        // TurbineDetailViewModel: verify BREAKER / PLC KPI replaces Unit Health & WindExposureNote omits wear multipliers!
        var detailVm = new TurbineDetailViewModel(host, "TUR-001");
        detailVm.ApplySnapshot(snap with { TurbineFleet = snap.TurbineFleet with { Turbines = units } });
        Assert.Equal("PLC COMMS LOSS", detailVm.KpiInterlockPlcDisplay);
        Assert.DoesNotContain("wear", detailVm.WindExposureNote, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CashBalanceHeroTile_ComputesFormattingRateAndExceptionSeverity_AndRelocatesOutOfTopBar()
    {
        var nominalSnap = BuildSnapshot(genMw: 28.4, ratedMw: 42.0, demandMw: 24.0, poiExportMw: 28.4, spotPrice: 46.5, bessSoc: 68.0, blackout: false, faultUnits: 0);
        nominalSnap = nominalSnap with
        {
            PlantBessGrid = nominalSnap.PlantBessGrid with
            {
                CashBalanceUsd = 4_812_400.0,
                TickRevenueUsd = 80.0,
                TickOpexUsd = 11.3333333333
            }
        };

        var nominalCash = PlantOverviewMetricsCalculator.ComputeCashBalance(nominalSnap);
        Assert.Equal("$4,812,400", nominalCash.FormattedBalance);
        Assert.Equal("+$4,120/hr", nominalCash.FormattedNetPerHour);
        Assert.False(nominalCash.IsNegativeCashflow);
        Assert.Equal(OverviewStatusSeverity.NOMINAL, nominalCash.Severity);
        Assert.Equal(string.Empty, nominalCash.StatusBadgeText);

        var lowSnap = nominalSnap with { PlantBessGrid = nominalSnap.PlantBessGrid with { CashBalanceUsd = 185_400.0 } };
        var lowCash = PlantOverviewMetricsCalculator.ComputeCashBalance(lowSnap);
        Assert.Equal("$185,400", lowCash.FormattedBalance);
        Assert.Equal(OverviewStatusSeverity.WARNING, lowCash.Severity);
        Assert.Equal("LOW", lowCash.StatusBadgeText);

        var overdrawnSnap = nominalSnap with
        {
            PlantBessGrid = nominalSnap.PlantBessGrid with
            {
                CashBalanceUsd = -42_500.0,
                TickRevenueUsd = 5.0,
                TickOpexUsd = 40.8333333333
            }
        };
        var overdrawnCash = PlantOverviewMetricsCalculator.ComputeCashBalance(overdrawnSnap);
        Assert.Equal("-$42,500", overdrawnCash.FormattedBalance);
        Assert.Equal("-$2,150/hr", overdrawnCash.FormattedNetPerHour);
        Assert.True(overdrawnCash.IsNegativeCashflow);
        Assert.Equal(OverviewStatusSeverity.CRITICAL, overdrawnCash.Severity);
        Assert.Equal("OVERDRAWN", overdrawnCash.StatusBadgeText);

        var standbySnap = StandbySimulationSessionHost.BuildEmptyStandbySnapshot();
        var standbyCash = PlantOverviewMetricsCalculator.ComputeCashBalance(standbySnap, isStandby: true);
        Assert.Equal("$0", standbyCash.FormattedBalance);
        Assert.Equal("+$0/hr", standbyCash.FormattedNetPerHour);
        Assert.Equal(OverviewStatusSeverity.NOMINAL, standbyCash.Severity);

        // Verify ViewModel updates live cash display and net hourly rate
        var host = new StubDashboardSessionHost(nominalSnap);
        var vm = new ScadaMainViewModel(host);
        Assert.Equal("$4,812,400", vm.CashDisplay);
        Assert.Equal("+$4,120/hr", vm.PlantHeroCashRateText);

        vm.ApplySnapshot(overdrawnSnap);
        Assert.Equal("-$42,500", vm.CashDisplay);
        Assert.Equal("-$2,150/hr", vm.PlantHeroCashRateText);

        // Verify MainWindow.xaml removes WP_TOP_KPI_CASH from top bar and embeds WP_PLANT_STAT_CASH in WP_PLANT_STATS_CARD
        var repoRoot = LocateRepoRoot();
        string mainXaml = System.IO.File.ReadAllText(System.IO.Path.Combine(repoRoot, "src", "ui", "MainWindow.xaml"));
        Assert.DoesNotContain("x:Name=\"WP_TOP_KPI_CASH\"", mainXaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"WP_PLANT_STAT_CASH\"", mainXaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"WP_PLANT_STAT_CASH_VAL\"", mainXaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"WP_PLANT_STAT_CASH_RATE\"", mainXaml, StringComparison.Ordinal);
        Assert.Contains("PlantStatCashCard_Click", mainXaml, StringComparison.Ordinal);

        string helpGuideHtml = System.IO.File.ReadAllText(System.IO.Path.Combine(repoRoot, "docs", "help", "operations-overview-guide.html"));
        Assert.Contains("CASH BALANCE", helpGuideHtml, StringComparison.Ordinal);
        Assert.Contains("UX Element Key", helpGuideHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("—", helpGuideHtml, StringComparison.Ordinal);
    }

    private static string LocateRepoRoot()
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "WindPark.sln")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new System.IO.DirectoryNotFoundException("Could not locate WindPark repository root.");
    }

    private static ScadaSnapshot BuildSnapshot(
        double genMw,
        double ratedMw,
        double demandMw,
        double poiExportMw,
        double spotPrice,
        double bessSoc,
        bool blackout,
        int faultUnits)
    {
        var baseSnap = StandbySimulationSessionHost.BuildEmptyStandbySnapshot();
        int count = 12;
        double perUnitRated = ratedMw / count;
        double perUnitGen = (count - faultUnits) > 0 ? genMw / (count - faultUnits) : 0.0;
        var turbines = Enumerable.Range(1, count).Select(i =>
        {
            bool isFault = i <= faultUnits;
            return new TurbineUnitState(
                TurbineId: $"TUR-{i:D3}",
                ModelId: "vestas-v136-3.5",
                Archetype: DrivetrainArchetype.GEARED_DFIG,
                FeederId: "FDR-1",
                Position: new Point2D(i * 400.0, 400.0),
                OperationalState: isFault ? TurbineOperationalState.FAULT_TRIP : TurbineOperationalState.NOMINAL,
                ActivePowerMw: isFault ? 0.0 : perUnitGen,
                DerateCapPct: 100.0,
                LotoLocked: false,
                BreakerClosed: !isFault,
                HousingSealIntegrityPct: 98.0,
                GroundFaultAlarm: false,
                PlcHeartbeatOk: true,
                NacelleMoistureAlert: false,
                RatedPowerMw: perUnitRated,
                OverallHealthPct: isFault ? 40.0 : 98.0);
        }).ToList();

        var hist = new[]
        {
            new HistorianSample(10, 9.0, 0, poiExportMw, 2_500_000, genMw, demandMw, spotPrice + 4.0, poiExportMw - genMw, bessSoc, 0, 145.0, 1200.0),
            new HistorianSample(11, 9.2, 0, poiExportMw, 2_500_100, genMw, demandMw, spotPrice, poiExportMw - genMw, bessSoc, 0, 145.0, 1150.0)
        };

        return baseSnap with
        {
            Tick = 11,
            TurbineFleet = new TurbineFleetState("0.1.0", 11, turbines),
            PlantBessGrid = baseSnap.PlantBessGrid with
            {
                Tick = 11,
                PoiExportMw = poiExportMw,
                GridDemandMw = demandMw,
                SpotPriceUsdPerMwh = spotPrice,
                BessSocPct = bessSoc,
                BessCapacityMwh = 32.0,
                BessRatedPowerMw = 8.0,
                UtilityBlackoutActive = blackout,
                AuxBusSource = blackout ? AuxBusSource.BACKUP_DIESEL_GENERATOR : AuxBusSource.GRID_STATION_SERVICE,
                SubstationTier = 2,
                EffectivePoiCapMw = blackout ? 0.0 : 145.0,
                MaxExportMw = 145.0
            },
            PlantKpis = new PlantKpis(
                TotalOutputMw: genMw,
                PlantAvailabilityPct: ((double)(count - faultUnits) / count) * 100.0,
                CapacityFactorPct: ratedMw > 0.01 ? (genMw / ratedMw) * 100.0 : 0.0,
                ActiveAlarmCount: faultUnits,
                CriticalAlarmCount: faultUnits),
            RecentHistorian = hist
        };
    }

    private sealed class StubDashboardSessionHost : ISimulationSessionHost
    {
        public StubDashboardSessionHost(ScadaSnapshot snap) => CurrentSnapshot = snap;

        public string MapTitle => "West Texas";
        public string MapId => "texas-high-plains";
        public string? ActiveSaveSlotId => "slot-1";
        public bool DebugUiEnabled => false;
        public ScadaSnapshot CurrentSnapshot { get; }
        public int SpeedMultiplier => 1;
        public bool IsPaused => false;

        public event Action<ScadaSnapshot>? SnapshotUpdated { add { } remove { } }
        public event Action<EventEnvelope>? SpeedAutoResetTo1x { add { } remove { } }
        public event Action? WatchedSensorsChanged { add { } remove { } }
        public event Action? UserAlarmRulesChanged { add { } remove { } }
        public event Action? SilencedSensorAlertsChanged { add { } remove { } }
        public event Action<string>? SessionSaved { add { } remove { } }

        public CommandValidationResult SubmitCommand(CommandEnvelope command) => new(true);
        public bool SaveNow(string? overrideSlotId = null) => true;
        public IReadOnlyList<SensorHistoryPoint> GetSensorHistory(string sensorId) => Array.Empty<SensorHistoryPoint>();
        public SensorAlertHistorySummary GetSensorAlertHistory(string sensorId) => new(sensorId, 0, Array.Empty<SensorAlertRecord>());
        public bool IsSensorWatched(string sensorId) => false;
        public void SetSensorWatched(string sensorId, bool watched) { }
        public IReadOnlySet<string> GetWatchedSensorIds() => new HashSet<string>();
        public bool IsTurbineComponentWatched(string turbineId, string componentKey) => false;
        public void SetTurbineComponentWatched(string turbineId, string componentKey, string displayName, bool watched) { }
        public IReadOnlyList<WatchlistEntry> GetWatchlistEntries() => Array.Empty<WatchlistEntry>();
        public bool RemoveWatchlistEntry(string entryId) => false;
        public IReadOnlyList<UserSensorAlarmRule> GetUserAlarmRules(string? sensorId = null) => Array.Empty<UserSensorAlarmRule>();
        public UserSensorAlarmRule AddUserAlarmRule(string sensorId, SensorAlarmComparisonOp comparisonOp, double thresholdValue, AlarmSeverity severity, string? customLabel = null) => throw new NotSupportedException();
        public bool UpdateUserAlarmRule(string ruleId, SensorAlarmComparisonOp comparisonOp, double thresholdValue, AlarmSeverity severity, string? customLabel, bool enabled) => false;
        public bool DeleteUserAlarmRule(string ruleId) => false;
        public (int CopiedCount, int SkippedExistingCount, int TotalSimilarSensors, string AlarmCode) CopyUserAlarmRuleToSimilarSensors(string ruleId) => (0, 0, 0, string.Empty);
        public bool IsOemSensorAlertSilenced(string sensorId, string alarmCode) => false;
        public bool SetOemSensorAlertSilenced(string sensorId, string alarmCode, bool silenced) => false;
        public IReadOnlySet<string> GetSilencedOemSensorAlertKeys() => new HashSet<string>();
        public IReadOnlyList<DailyFinancialSummary> GetDailyFinancialLedger() => new[]
        {
            new DailyFinancialSummary(1, 310.0, 22_400.0, 6_000.0, 2_100.0, 0.0, 14_300.0, 0.0, 0.0, 0.0)
        };
        public void SetSpeedMultiplier(int multiplier) { }
        public void SetPaused(bool paused) { }
        public void Start() { }
        public Task<ScadaSnapshot> StepOnceAsync(CancellationToken cancellationToken = default) => Task.FromResult(CurrentSnapshot);
        public Task<ScadaSnapshot> DebugJumpTicksAsync(int tickCount, CancellationToken cancellationToken = default) => Task.FromResult(CurrentSnapshot);
        public DebugHiddenDiagnosticsSnapshot? GetDebugHiddenDiagnostics() => null;
        public string? ExportDebugDiagnosticDump(string? outputDirectory = null) => null;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
