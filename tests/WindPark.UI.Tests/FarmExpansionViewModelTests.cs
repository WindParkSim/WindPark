using WindPark.Adapters.CommandRouter;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Core.Presets;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

public sealed class FarmExpansionViewModelTests
{
    [Fact]
    public void FarmExpansionViewModel_ListsMapModels_OrdersTurbineAndSubstationUpgradeWithImmediateFeedback()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nevada-mojave-desert");
        var session = new StubExpansionSessionHost(substationTier: 1);
        var vm = new FarmExpansionViewModel(session, bundle);

        Assert.NotEmpty(vm.ModelOptions);
        Assert.Contains("0 / 13", vm.BessSizingSummary);
        Assert.Contains("BES-101", vm.NextBessRackSummary);
        Assert.Contains("0 / 42", vm.FleetCountDisplay);
        Assert.Contains("CURRENT: TIER 1", vm.CurrentTierTitle);
        Assert.Contains("NEXT: TIER 2", vm.NextTierTitle);
        Assert.True(vm.CanOrderSubstationUpgrade);

        var firstModel = vm.ModelOptions[0];
        Assert.True(firstModel.CanOrder);
        firstModel.OrderCommand.Execute(null);
        Assert.Single(session.Commands, c => c.CommandType == CommandType.ORDER_NEW_TURBINE);
        Assert.Equal("Ordering...", firstModel.OrderButtonLabel);
        Assert.False(firstModel.CanOrder);

        vm.OrderSubstationUpgradeCommand.Execute(null);
        var subCmd = Assert.Single(session.Commands, c => c.CommandType == CommandType.ORDER_SUBSTATION_UPGRADE);
        Assert.Equal("2", subCmd.Payload["targetTier"]);
        Assert.Contains("Funding", vm.SubstationUpgradeButtonLabel, StringComparison.OrdinalIgnoreCase);
        Assert.False(vm.CanOrderSubstationUpgrade);

        // Sequential BESS rack construction & Plant Workforce hiring commands work directly from the Construction dialog.
        Assert.True(vm.CanOrderNextBessRack);
        vm.OrderNextBessRackCommand.Execute(null);
        Assert.Single(session.Commands, c => c.CommandType == CommandType.ORDER_NEW_BESS_RACK && c.TargetEngine == EngineId.WORK_FLEET_EMERGENCY);
        Assert.False(vm.CanOrderNextBessRack);

        Assert.True(vm.CanHirePlantCrew);
        vm.HirePlantCrewCommand.Execute(null);
        Assert.Single(session.Commands, c => c.CommandType == CommandType.HIRE_PLANT_CREW);
    }

    [Fact]
    public void FarmExpansionViewModel_NevadaTier0Greenfield_LocksTurbinesBessAndCrewsUntilTier1Built()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nevada-mojave-desert");
        var session = new StubExpansionSessionHost(substationTier: 0);
        var vm = new FarmExpansionViewModel(session, bundle);

        Assert.Contains("TIER 0", vm.CurrentTierTitle);
        Assert.Contains("BUILD TIER 1", vm.NextTierTitle);
        Assert.True(vm.CanOrderSubstationUpgrade);
        Assert.Contains("Build Tier 1 Substation", vm.SubstationUpgradeButtonLabel);

        Assert.All(vm.ModelOptions, opt => Assert.False(opt.CanOrder));
        Assert.False(vm.CanOrderNextBessRack);
        Assert.False(vm.CanHirePlantCrew);
    }

    private sealed class StubExpansionSessionHost : ISimulationSessionHost
    {
        public StubExpansionSessionHost(int substationTier = 1)
        {
            CurrentSnapshot = CreateSnapshot(substationTier);
        }

        public List<CommandEnvelope> Commands { get; } = new();
        public string MapTitle => "Nevada Mojave High Desert";
        public string MapId => "nevada-mojave-desert";
        public string? ActiveSaveSlotId => "slot-1";
        public bool DebugUiEnabled => false;
        public ScadaSnapshot CurrentSnapshot { get; }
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

        private static ScadaSnapshot CreateSnapshot(int substationTier) => new(
            SchemaVersion: "0.4.0",
            Tick: 10,
            WeatherSite: new WeatherSiteState("0.1.0", 10, 8.5, 10.0, 240, 1.225, 28.0, 0.0, true, 1.0, new Dictionary<string, TurbineWindSample>()),
            TurbineFleet: new TurbineFleetState("0.1.0", 10, Array.Empty<TurbineUnitState>()),
            PlantBessGrid: new PlantBessGridState(
                "0.1.0", 10, PlantPosture.NORMAL_AUTO_DISPATCH, AuxBusSource.GRID_STATION_SERVICE, BessPcsMode.IDLE,
                substationTier == 0 ? 0.0 : 60.0, 99.0, 0.0, 52.0, 18_000_000, 0.0, 0.0,
                BessRatedPowerMw: 0.0,
                BessCapacityMwh: 0.0,
                BessSubstationTelemetry: new PlantBessSubstationTelemetry(BessRacks: Array.Empty<BessRackTelemetry>()),
                SubstationTier: substationTier),
            WorkEmergency: new WorkEmergencyState("0.1.0", 10, 100.0, substationTier == 0 ? 0 : 1, 0, 0, MaxHireablePlantCrews: ExpansionPricingPolicy.GetMaxHireablePlantCrewsForTier(substationTier, 42)),
            ActiveAlerts: Array.Empty<EventEnvelope>(),
            ActiveMessages: Array.Empty<EventEnvelope>(),
            MasterHistory: Array.Empty<EventEnvelope>(),
            SystemHealth: Array.Empty<PlayerSystemHealthRecord>(),
            PlantKpis: new PlantKpis(0.0, 100.0, 0.0, 0, 0));
    }
}
