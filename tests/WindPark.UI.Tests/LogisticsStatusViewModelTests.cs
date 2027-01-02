using WindPark.Adapters.CommandRouter;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

public sealed class LogisticsStatusViewModelTests
{
    [Fact]
    public void LogisticsStatusViewModel_DisplaysShipmentsAndCranes_AndExpeditesWithImmediateFeedback()
    {
        var session = new StubLogisticsSessionHost();
        var vm = new LogisticsStatusViewModel(session);

        var shipRow = Assert.Single(vm.Shipments);
        var craneRow = Assert.Single(vm.Cranes);

        Assert.Equal("Main Gearbox & Drivetrain Assembly", shipRow.ComponentName);
        Assert.True(shipRow.CanExpedite);
        Assert.Equal(CraneBookingStatus.WEATHER_STANDBY, craneRow.Status);
        Assert.Contains("WEATHER STANDBY", vm.WindWindowSummary, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("$19,000", vm.TotalStandbyFeesDisplay);

        shipRow.ExpediteCommand.Execute(null);
        Assert.Single(session.Commands, c => c.CommandType == CommandType.EXPEDITE_WORK_ORDER);
        Assert.False(shipRow.CanExpedite);
        Assert.Equal("Expediting...", shipRow.ExpediteButtonLabel);
    }

    private sealed class StubLogisticsSessionHost : ISimulationSessionHost
    {
        public List<CommandEnvelope> Commands { get; } = new();
        public string MapTitle => "Logistics Test";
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
        public IReadOnlyList<DailyFinancialSummary> GetDailyFinancialLedger() => Array.Empty<DailyFinancialSummary>();
        public void SetSpeedMultiplier(int multiplier) { }
        public void SetPaused(bool paused) { }
        public void Start() { }
        public Task<ScadaSnapshot> StepOnceAsync(CancellationToken ct = default) => Task.FromResult(CurrentSnapshot);
        public Task<ScadaSnapshot> DebugJumpTicksAsync(int tickCount, CancellationToken ct = default) => Task.FromResult(CurrentSnapshot);
        public DebugHiddenDiagnosticsSnapshot? GetDebugHiddenDiagnostics() => null;
        public string? ExportDebugDiagnosticDump(string? outputDirectory = null) => null;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private static ScadaSnapshot CreateSnapshot() => new(
            SchemaVersion: "0.4.0",
            Tick: 42,
            WeatherSite: new WeatherSiteState("0.1.0", 42, 15.2, 18.0, 240, 1.225, 18.0, 0.0, CraneMobilizationAllowed: false, 1.0, new Dictionary<string, TurbineWindSample>()),
            TurbineFleet: new TurbineFleetState("0.1.0", 42, Array.Empty<TurbineUnitState>()),
            PlantBessGrid: new PlantBessGridState("0.1.0", 42, PlantPosture.NORMAL_AUTO_DISPATCH, AuxBusSource.GRID_STATION_SERVICE, BessPcsMode.IDLE, 60.0, 99.0, 12.0, 52.0, 2_500_000, 10.0, 2.0),
            WorkEmergency: new WorkEmergencyState(
                "0.1.0", 42, 95.0, 1, 1, 0,
                PartsShipments: [new PartsShipmentRecord("SHP-HMC-1", "HMC-DRVT-TUR001-01", "TUR-001", "Main Gearbox & Drivetrain Assembly", 2400, 2880, false, 18_500.0, false)],
                CraneBookings: [new CraneBookingRecord("CRN-HMC-1", "HMC-DRVT-TUR001-01", "TUR-001", "600-Ton Heavy Crawler Crane", CraneBookingStatus.WEATHER_STANDBY, 0, 9_500.0, 19_000.0, false)]),
            ActiveAlerts: Array.Empty<EventEnvelope>(),
            ActiveMessages: Array.Empty<EventEnvelope>(),
            MasterHistory: Array.Empty<EventEnvelope>(),
            SystemHealth: Array.Empty<PlayerSystemHealthRecord>(),
            PlantKpis: new PlantKpis(12.0, 100.0, 50.0, 0, 0));
    }
}
