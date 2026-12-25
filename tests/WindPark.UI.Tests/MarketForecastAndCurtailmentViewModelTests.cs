using System.IO;
using System.Windows;
using WindPark.Adapters.CommandRouter;
using WindPark.Adapters.Presets;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

/// <summary>
/// BL-049 UI ViewModel tests verifying Economic Curtailment &amp; Manual POI Cap controls,
/// Maintenance Window Hinting (both ScadaMainViewModel &amp; DispatchOrderViewModel),
/// and 6-bucket Lost-MWh + BESS-Captured vs. Spilled breakdown in FinancialReportViewModel.
/// </summary>
public sealed class MarketForecastAndCurtailmentViewModelTests
{
    [Fact]
    public void GlobalFeatheringViewModel_SubmitsEconomicCurtailmentAndManualPoiCapWithImmediateFeedback()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"wp-curtail-{Guid.NewGuid():N}.json");
        try
        {
            var session = new StubMarketSessionHost();
            var vm = new GlobalFeatheringViewModel(session, new FeatheringProfileStore(tempPath));

            vm.EconomicCurtailmentEnabled = true;
            vm.EconomicCurtailmentFloorUsdPerMwh = -5.0;
            vm.ApplyEconomicCurtailmentCommand.Execute(null);

            Assert.Contains(session.Commands, c =>
                c.CommandType == CommandType.SET_ECONOMIC_CURTAILMENT_RULE
                && c.Payload["enabled"] == "true"
                && c.Payload["floorUsdPerMwh"] == "-5");
            Assert.Contains("PENDING", vm.CurtailmentSummary, StringComparison.OrdinalIgnoreCase);

            vm.ManualPoiCapText = "12.5";
            vm.ApplyManualPoiCapCommand.Execute(null);
            Assert.Contains(session.Commands, c =>
                c.CommandType == CommandType.SET_MANUAL_POI_CAP
                && c.Payload["capMw"] == "12.5");
            Assert.Contains("12.5 MW", vm.CurtailmentSummary, StringComparison.OrdinalIgnoreCase);

            vm.ClearManualPoiCapCommand.Execute(null);
            Assert.Contains(session.Commands, c =>
                c.CommandType == CommandType.SET_MANUAL_POI_CAP
                && c.Payload["capMw"] == "CLEAR");
            Assert.Equal(string.Empty, vm.ManualPoiCapText);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [Fact]
    public void MaintenanceWindowHinting_AndFinancialReport6Buckets_ProjectForecastAndLostMwhCleanly()
    {
        var session = new StubMarketSessionHost();

        string hint = ScadaMainViewModel.BuildMaintenanceWindowHint(session.CurrentSnapshot.PlantBessGrid.SafeForecast24h);
        Assert.Contains("+3h", hint, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("02:00", hint, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Negative Spot", hint, StringComparison.OrdinalIgnoreCase);

        var dispatchVm = new DispatchOrderViewModel(session);
        Assert.Equal(Visibility.Visible, dispatchVm.MaintenanceWindowHintVisibility);
        Assert.Contains("02:00", dispatchVm.MaintenanceWindowHintText, StringComparison.OrdinalIgnoreCase);

        dispatchVm.SelectedResourceType = DispatchResourceType.EMERGENCY_SERVICES;
        Assert.Equal(Visibility.Collapsed, dispatchVm.MaintenanceWindowHintVisibility);

        var finVm = new FinancialReportViewModel(session);
        Assert.Equal("$1,500,000", finVm.CashBalanceDisplay);
        Assert.Equal("$400,000", finVm.TotalCapexDisplay);
        Assert.Equal("-$350,000", finVm.TotalNetProfitDisplay);
        Assert.Single(finVm.DailyRows);
        Assert.Equal("$400,000", finVm.DailyRows[0].CapexDisplay);
        Assert.Equal("$1,500,000", finVm.DailyRows[0].ClosingBalanceDisplay);
        Assert.Contains("Wind Deficit: 4.50 MWh", finVm.LostWindDeficitLabel);
        Assert.Contains("Grid Curtail (AGC): 2.10 MWh", finVm.LostAgcLabel);
        Assert.Contains("TX Congestion: 1.40 MWh", finVm.LostTxCongLabel);
        Assert.Contains("Econ Curtail: 0.90 MWh", finVm.LostEconLabel);
        Assert.Contains("Fault / Derate: 1.25 MWh", finVm.LostFaultLabel);
        Assert.Contains("Maintenance / LOTO: 0.75 MWh", finVm.LostLotoLabel);
        Assert.Contains("BESS Captured 3.20 MWh", finVm.BessCaptureVsSpillLine);
        Assert.Contains("Spilled Excess 0.65 MWh", finVm.BessCaptureVsSpillLine);
    }

    private sealed class StubMarketSessionHost : ISimulationSessionHost
    {
        public List<CommandEnvelope> Commands { get; } = new();
        public string MapTitle => "Market Forecast Test";
        public string MapId => "nebraska-great-plains";
        public string? ActiveSaveSlotId => "slot-1";
        public bool DebugUiEnabled => false;
        public ScadaSnapshot CurrentSnapshot { get; } = CreateSnapshot();
        public int SpeedMultiplier => 1;
        public bool IsPaused => false;
#pragma warning disable CS0067
        public event Action<ScadaSnapshot>? SnapshotUpdated;
        public event Action<EventEnvelope>? SpeedAutoResetTo1x;
        public event Action? WatchedSensorsChanged;
        public event Action? UserAlarmRulesChanged;
        public event Action? SilencedSensorAlertsChanged;
        public event Action<string>? SessionSaved;
#pragma warning restore CS0067
        public CommandValidationResult SubmitCommand(CommandEnvelope command) { Commands.Add(command); return new(true); }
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
        public UserSensorAlarmRule AddUserAlarmRule(string sensorId, SensorAlarmComparisonOp op, double threshold, AlarmSeverity severity, string? label = null) => throw new NotImplementedException();
        public bool UpdateUserAlarmRule(string ruleId, SensorAlarmComparisonOp op, double threshold, AlarmSeverity severity, string? label, bool enabled) => false;
        public bool DeleteUserAlarmRule(string ruleId) => false;
        public (int, int, int, string) CopyUserAlarmRuleToSimilarSensors(string ruleId) => (0, 0, 0, "USR-1");
        public bool IsOemSensorAlertSilenced(string sensorId, string alarmCode) => false;
        public bool SetOemSensorAlertSilenced(string sensorId, string alarmCode, bool silenced) => false;
        public IReadOnlySet<string> GetSilencedOemSensorAlertKeys() => new HashSet<string>();
        public IReadOnlyList<DailyFinancialSummary> GetDailyFinancialLedger() =>
        [
            new DailyFinancialSummary(
                DayNumber: 1,
                ExportedMwh: 120.0,
                RevenueUsd: 60_000.0,
                BaseAndPayrollOpexUsd: 8_000.0,
                MaintenanceSpendUsd: 2_000.0,
                PenaltiesUsd: 0.0,
                NetProfitUsd: -350_000.0,
                LostMwhCurtailment: 4.40,
                LostMwhFaultDerate: 1.25,
                LostMwhMaintenanceLoto: 0.75,
                CapexSpendUsd: 400_000.0,
                CashAdjustmentsUsd: 0.0,
                ClosingCashBalanceUsd: 1_500_000.0)
        ];
        public double GetLedgerCashBalanceUsd() => 1_500_000.0;
        public double GetLedgerOpeningCashBalanceUsd() => 1_850_000.0;
        public void SetSpeedMultiplier(int multiplier) { }
        public void SetPaused(bool paused) { }
        public void Start() { }
        public Task<ScadaSnapshot> StepOnceAsync(CancellationToken ct = default) => Task.FromResult(CurrentSnapshot);
        public Task<ScadaSnapshot> DebugJumpTicksAsync(int tickCount, CancellationToken ct = default) => Task.FromResult(CurrentSnapshot);
        public DebugHiddenDiagnosticsSnapshot? GetDebugHiddenDiagnostics() => null;
        public string? ExportDebugDiagnosticDump(string? outputDirectory = null) => null;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private static ScadaSnapshot CreateSnapshot()
        {
            var forecast = new List<MarketForecastSlot>
            {
                new(0, 23, 12.0, 14.0, 25.0, 32.0, 50.0, false, CurtailmentCause.NONE),
                new(1, 0, 12.5, 11.0, 25.0, 24.0, 52.0, false, CurtailmentCause.NONE),
                new(2, 1, 13.0, 9.5, 25.0, 18.0, 55.0, false, CurtailmentCause.NONE),
                new(3, 2, 13.5, 8.0, 25.0, -14.5, 65.0, true, CurtailmentCause.NONE),
                new(4, 3, 13.0, 8.2, 25.0, -12.0, 74.0, true, CurtailmentCause.NONE)
            };

            return new ScadaSnapshot(
                SchemaVersion: "0.4.0",
                Tick: 25,
                WeatherSite: new WeatherSiteState("0.1.0", 25, 9.0, 10.5, 240, 1.225, 20.0, 0.0, true, 1.0, new Dictionary<string, TurbineWindSample>()),
                TurbineFleet: new TurbineFleetState("0.1.0", 25, Array.Empty<TurbineUnitState>()),
                PlantBessGrid: new PlantBessGridState(
                    SchemaVersion: "0.11.0",
                    Tick: 25,
                    PlantPosture: PlantPosture.NORMAL_AUTO_DISPATCH,
                    AuxBusSource: AuxBusSource.GRID_STATION_SERVICE,
                    BessPcsMode: BessPcsMode.IDLE,
                    BessSocPct: 50.0,
                    BessSohPct: 99.5,
                    PoiExportMw: 10.5,
                    SpotPriceUsdPerMwh: 32.0,
                    CashBalanceUsd: 1_850_000.0,
                    TickRevenueUsd: 350.0,
                    TickOpexUsd: 120.0,
                    LostMwhByCurtailment: 4.40,
                    LostMwhByFaultDerate: 1.25,
                    LostMwhByMaintenanceLoto: 0.75,
                    GridDemandMw: 14.0,
                    ExternalGridFeedMw: 3.5,
                    MaxExportMw: 25.0,
                    LostMwhByWindDeficit: 4.50,
                    LostMwhByAgcCurtailment: 2.10,
                    LostMwhByTransmissionCongestion: 1.40,
                    LostMwhByEconomicCurtailment: 0.90,
                    SpilledExcessMwh: 0.65,
                    BessCapturedCurtailmentMwh: 3.20,
                    Forecast24h: forecast),
                WorkEmergency: new WorkEmergencyState("0.1.0", 25, 94.0, 1, 0, 0),
                ActiveAlarms: Array.Empty<EventEnvelope>(),
                SystemHealth: Array.Empty<PlayerSystemHealthRecord>(),
                PlantKpis: new PlantKpis(10.5, 100.0, 50.0, 0, 0),
                AcknowledgedAlarms: Array.Empty<AcknowledgedAlarmRecord>(),
                OperationalLog: Array.Empty<OperationalLogEntry>());
        }
    }
}
