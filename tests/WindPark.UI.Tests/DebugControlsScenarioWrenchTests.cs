using System.IO;
using System.Windows.Controls;
using WindPark.Adapters.CommandRouter;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class DebugControlsScenarioWrenchTests
{
    private sealed class CapturingSessionHost : ISimulationSessionHost
    {
        private readonly SimulationSessionHost _inner;
        public List<CommandEnvelope> SubmittedCommands { get; } = new();

        public CapturingSessionHost(SimulationSessionHost inner) => _inner = inner;

        public bool IsStandbyMode => ((ISimulationSessionHost)_inner).IsStandbyMode;
        public string MapTitle => _inner.MapTitle;
        public string MapId => _inner.MapId;
        public string? ActiveSaveSlotId => _inner.ActiveSaveSlotId;
        public bool DebugUiEnabled => _inner.DebugUiEnabled;
        public ScadaSnapshot CurrentSnapshot => _inner.CurrentSnapshot;
        public int SpeedMultiplier => _inner.SpeedMultiplier;
        public bool IsPaused => _inner.IsPaused;

        public event Action<ScadaSnapshot>? SnapshotUpdated
        {
            add => _inner.SnapshotUpdated += value;
            remove => _inner.SnapshotUpdated -= value;
        }
        public event Action<EventEnvelope>? SpeedAutoResetTo1x
        {
            add => _inner.SpeedAutoResetTo1x += value;
            remove => _inner.SpeedAutoResetTo1x -= value;
        }
        public event Action? WatchedSensorsChanged
        {
            add => _inner.WatchedSensorsChanged += value;
            remove => _inner.WatchedSensorsChanged -= value;
        }
        public event Action? UserAlarmRulesChanged
        {
            add => _inner.UserAlarmRulesChanged += value;
            remove => _inner.UserAlarmRulesChanged -= value;
        }
        public event Action? SilencedSensorAlertsChanged
        {
            add => _inner.SilencedSensorAlertsChanged += value;
            remove => _inner.SilencedSensorAlertsChanged -= value;
        }
        public event Action<string>? SessionSaved
        {
            add => _inner.SessionSaved += value;
            remove => _inner.SessionSaved -= value;
        }

        public CommandValidationResult SubmitCommand(CommandEnvelope command)
        {
            SubmittedCommands.Add(command);
            return _inner.SubmitCommand(command);
        }

        public bool SaveNow(string? overrideSlotId = null) => _inner.SaveNow(overrideSlotId);
        public IReadOnlyList<SensorHistoryPoint> GetSensorHistory(string sensorId) => _inner.GetSensorHistory(sensorId);
        public SensorAlertHistorySummary GetSensorAlertHistory(string sensorId) => _inner.GetSensorAlertHistory(sensorId);
        public bool IsSensorWatched(string sensorId) => _inner.IsSensorWatched(sensorId);
        public void SetSensorWatched(string sensorId, bool watched) => _inner.SetSensorWatched(sensorId, watched);
        public IReadOnlySet<string> GetWatchedSensorIds() => _inner.GetWatchedSensorIds();
        public bool IsTurbineComponentWatched(string turbineId, string componentKey) => _inner.IsTurbineComponentWatched(turbineId, componentKey);
        public void SetTurbineComponentWatched(string turbineId, string componentKey, string displayName, bool watched) => _inner.SetTurbineComponentWatched(turbineId, componentKey, displayName, watched);
        public IReadOnlyList<WatchlistEntry> GetWatchlistEntries() => _inner.GetWatchlistEntries();
        public bool RemoveWatchlistEntry(string entryId) => _inner.RemoveWatchlistEntry(entryId);
        public IReadOnlyList<UserSensorAlarmRule> GetUserAlarmRules(string? sensorId = null) => _inner.GetUserAlarmRules(sensorId);
        public UserSensorAlarmRule AddUserAlarmRule(string sensorId, SensorAlarmComparisonOp comparisonOp, double thresholdValue, AlarmSeverity severity, string? customLabel = null) => _inner.AddUserAlarmRule(sensorId, comparisonOp, thresholdValue, severity, customLabel);
        public bool UpdateUserAlarmRule(string ruleId, SensorAlarmComparisonOp comparisonOp, double thresholdValue, AlarmSeverity severity, string? customLabel, bool enabled) => _inner.UpdateUserAlarmRule(ruleId, comparisonOp, thresholdValue, severity, customLabel, enabled);
        public bool DeleteUserAlarmRule(string ruleId) => _inner.DeleteUserAlarmRule(ruleId);
        public (int CopiedCount, int SkippedExistingCount, int TotalSimilarSensors, string AlarmCode) CopyUserAlarmRuleToSimilarSensors(string ruleId) => _inner.CopyUserAlarmRuleToSimilarSensors(ruleId);
        public bool IsOemSensorAlertSilenced(string sensorId, string alarmCode) => _inner.IsOemSensorAlertSilenced(sensorId, alarmCode);
        public bool SetOemSensorAlertSilenced(string sensorId, string alarmCode, bool silenced) => _inner.SetOemSensorAlertSilenced(sensorId, alarmCode, silenced);
        public IReadOnlySet<string> GetSilencedOemSensorAlertKeys() => _inner.GetSilencedOemSensorAlertKeys();
        public IReadOnlyList<DailyFinancialSummary> GetDailyFinancialLedger() => _inner.GetDailyFinancialLedger();
        public void SetSpeedMultiplier(int multiplier) => _inner.SetSpeedMultiplier(multiplier);
        public void SetPaused(bool paused) => _inner.SetPaused(paused);
        public void Start() => _inner.Start();
        public Task<ScadaSnapshot> StepOnceAsync(CancellationToken cancellationToken = default) => _inner.StepOnceAsync(cancellationToken);
        public Task<ScadaSnapshot> DebugJumpTicksAsync(int tickCount, CancellationToken cancellationToken = default) => _inner.DebugJumpTicksAsync(tickCount, cancellationToken);
        public DebugHiddenDiagnosticsSnapshot? GetDebugHiddenDiagnostics() => _inner.GetDebugHiddenDiagnostics();
        public string? ExportDebugDiagnosticDump(string? outputDirectory = null) => _inner.ExportDebugDiagnosticDump(outputDirectory);
        public ValueTask DisposeAsync() => _inner.DisposeAsync();
    }

    [Fact]
    public async Task DebugControlsViewModel_FiltersByMap_AndSubmitsTypedTriggers()
    {
        await using var txHost = CreateSession("texas-high-plains", 99001UL);
        await using var vaHost = CreateSession("virginia-atlantic-offshore", 99002UL);
        await using var standbyHost = new StandbySimulationSessionHost(debugUiEnabled: true);

        WpfTestStaRunner.Run(() =>
        {
            using var txMain = new ScadaMainViewModel(txHost);
            using var txVm = new DebugControlsViewModel(txHost, txMain);
            Assert.True(txVm.IsScenarioMode);
            Assert.True(txVm.FilteredCatalogItems.Count > 15);
            Assert.DoesNotContain(txVm.FilteredCatalogItems, i => i.Id == "atlantic-noreaster-cyclone");
            Assert.Contains(txVm.FilteredCatalogItems, i => i.Id == "regional-grid-blackout");

            // Search & filter
            txVm.CatalogSearchText = "ground";
            Assert.Contains(txVm.FilteredCatalogItems, i => i.Id == "rain-nacelle-seal-ground-fault");
            txVm.ClearCatalogSearchCommand.Execute(null);
            Assert.True(txVm.FilteredCatalogItems.Count > 15);

            // Trigger selected scenario with explicit turbine target
            txVm.SelectedCatalogItem = txVm.FilteredCatalogItems.First(i => i.Id == "rain-nacelle-seal-ground-fault");
            txVm.SelectedTargetOption = txVm.TargetOptions.First(t => t.TargetId == "TUR-001");
            txVm.ImmediateArrival = true;
            txVm.TriggerSelectedCatalogItemCommand.Execute(null);
            var evCmd = Assert.Single(txHost.SubmittedCommands);
            Assert.Equal(CommandType.DEBUG_TRIGGER_EVENT, evCmd.CommandType);
            Assert.Equal(CommandIssuer.DEBUG_TOOLS, evCmd.Issuer);
            Assert.Equal(EngineId.WEATHER_SITE, evCmd.TargetEngine);
            Assert.Equal("TUR-001", evCmd.TargetEntityId);
            Assert.Equal("rain-nacelle-seal-ground-fault", evCmd.Payload["eventId"]);
            Assert.Equal("true", evCmd.Payload["immediate"]);

            // Switch to Wrenches mode and trigger random
            txVm.SelectCatalogModeCommand.Execute("WRENCH");
            Assert.True(txVm.IsWrenchMode);
            Assert.DoesNotContain(txVm.FilteredCatalogItems, i => i.Id == "marine-fog-swell-spike");
            Assert.Contains(txVm.FilteredCatalogItems, i => i.Id == "converter-igbt-gate-transient");
            txVm.TriggerRandomCatalogItemCommand.Execute(null);
            Assert.Contains(txHost.SubmittedCommands, c => c.CommandType == CommandType.DEBUG_TRIGGER_WRENCH && c.Issuer == CommandIssuer.DEBUG_TOOLS);

            // Preserved direct condition injection works
            txVm.SetWeatherConditionCommand.Execute("FREEZING_RAIN");
            Assert.Contains(txHost.SubmittedCommands, c => c.CommandType == CommandType.DEBUG_SET_WEATHER && c.Payload["preset"] == "FREEZING_RAIN");
            txVm.InjectTurbineConditionCommand.Execute("DRAIN_OIL_LOW");
            Assert.Contains(txHost.SubmittedCommands, c => c.CommandType == CommandType.DEBUG_INJECT_TURBINE_FAULT && c.Payload["faultType"] == "DRAIN_OIL_LOW");

            // Offshore map shows offshore-only events & wrenches
            using var vaMain = new ScadaMainViewModel(vaHost);
            using var vaVm = new DebugControlsViewModel(vaHost, vaMain);
            Assert.Contains(vaVm.FilteredCatalogItems, i => i.Id == "atlantic-noreaster-cyclone");
            Assert.DoesNotContain(vaVm.FilteredCatalogItems, i => i.Id == "derecho-squall-line");
            vaVm.SelectCatalogModeCommand.Execute("WRENCH");
            Assert.Contains(vaVm.FilteredCatalogItems, i => i.Id == "marine-fog-swell-spike");

            // Standby mode is safely empty
            using var sbMain = new ScadaMainViewModel(standbyHost);
            using var sbVm = new DebugControlsViewModel(standbyHost, sbMain);
            Assert.Empty(sbVm.FilteredCatalogItems);
            Assert.False(sbVm.TriggerSelectedCatalogItemCommand.CanExecute(null));
        });
    }

    [Fact]
    public async Task DebugControlsWindow_RemovesDuplicates_PreservesConditions_AndRendersDarkScadaTabs()
    {
        string? captureDir = Environment.GetEnvironmentVariable("WINDPARK_CAPTURE_VERIFY_DIR");
        await using var host = CreateSession("texas-high-plains", 99003UL, seedChaosInspector: true);

        WpfTestStaRunner.Run(() =>
        {
            using var mainVm = new ScadaMainViewModel(host);
            var win = new DebugControlsWindow(host, mainVm);
            try
            {
                // Removed duplicate buttons must be absent
                string[] removedDuplicates =
                [
                    "WP_DBG_FLT_GROUND",
                    "WP_DBG_SEC_NUISANCE",
                    "WP_DBG_SEC_INTRUSION",
                    "WP_DBG_SEC_CYBER",
                    "WP_DBG_SEC_PROTEST",
                    "WP_DBG_GRID_BLACKOUT"
                ];
                foreach (string name in removedDuplicates)
                {
                    Assert.Null(win.FindName(name));
                }

                // Preserved unique condition buttons & new catalog controls must exist
                string[] requiredControls =
                [
                    "WP_DBG_CATALOG_GRID",
                    "WP_DBG_TRIGGER_SELECTED_BTN",
                    "WP_DBG_TRIGGER_RANDOM_BTN",
                    "WP_DBG_WX_LIGHTRAIN",
                    "WP_DBG_WX_FREEZE",
                    "WP_DBG_WX_HEAT",
                    "WP_DBG_FLT_SEAL",
                    "WP_DBG_FLT_OIL_LOW",
                    "WP_DBG_SEC_TUNNEL",
                    "WP_DBG_SEC_ADMIN",
                    "WP_DBG_SEC_TURB_TAMPER",
                    "WP_DBG_SEC_ASSAULT",
                    "WP_DBG_SEC_CLEAR",
                    "WP_DBG_GRID_RESTORE",
                    "WP_DBG_WRENCH_HIST_GRID"
                ];
                foreach (string name in requiredControls)
                {
                    Assert.NotNull(win.FindName(name));
                }

                var tabs = Assert.IsType<TabControl>(win.FindName("WP_DBG_TABS"));
                var vm = Assert.IsType<DebugControlsViewModel>(win.DataContext);
                Assert.NotEmpty(vm.WrenchHistory);

                // Tab 1: Scenarios mode
                tabs.SelectedIndex = 0;
                var rtb1 = WpfVisualCaptureHelper.ShowAndCaptureWindow(win, Out(captureDir, "01-scenarios-tab.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb1, "DebugControls Tab 1 Scenarios");

                // Tab 1: Wrenches mode
                vm.SelectCatalogModeCommand.Execute("WRENCH");
                var catCombo = Assert.IsType<ComboBox>(win.FindName("WP_DBG_CATALOG_CATEGORY"));
                var rtb2 = WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out(captureDir, "02-wrenches-mode.png"));
                Assert.Equal(DebugControlsViewModel.AllCategoriesLabel, catCombo.SelectedItem);
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb2, "DebugControls Tab 1 Wrenches");

                // Tab 2: Time & Weather
                tabs.SelectedIndex = 1;
                var rtb3 = WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out(captureDir, "03-time-weather-tab.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb3, "DebugControls Tab 2 Time & Weather");

                // Tab 3: Turbines & Sensors
                tabs.SelectedIndex = 2;
                var rtb4 = WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out(captureDir, "04-turbines-sensors-tab.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb4, "DebugControls Tab 3 Turbines & Sensors");

                // Tab 4: Workforce & Security
                tabs.SelectedIndex = 3;
                var rtb5 = WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out(captureDir, "05-workforce-security-tab.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb5, "DebugControls Tab 4 Workforce & Security");

                // Tab 5: Grid, BESS & Economy
                tabs.SelectedIndex = 4;
                var rtb6 = WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out(captureDir, "06-grid-econ-tab.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb6, "DebugControls Tab 5 Grid, BESS & Economy");

                // Tab 6: Hidden Chaos Inspector
                tabs.SelectedIndex = 5;
                vm.RefreshInspectorCommand.Execute(null);
                var rtb7 = WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out(captureDir, "07-hidden-chaos-tab.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb7, "DebugControls Tab 6 Hidden Chaos Inspector");
            }
            finally
            {
                win.Close();
            }
        });
    }

    private static string? Out(string? dir, string fileName) =>
        string.IsNullOrWhiteSpace(dir) ? null : Path.Combine(dir, fileName);

    private static CapturingSessionHost CreateSession(string mapId, ulong seed, bool seedChaosInspector = false)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.5);
        if (seedChaosInspector)
        {
            world = world with
            {
                ChaosInternal = world.ChaosInternal with
                {
                    CurrentStressScore = 4.9,
                    ActiveHiddenRootCauseIds = ["rain-nacelle-seal-ground-fault:TUR-001"],
                    ActiveHiddenRootCauses =
                    [
                        new ActiveHiddenRootCause(
                            "cause-rain-nacelle-seal-ground-fault-TUR-001-t1",
                            "rain-nacelle-seal-ground-fault",
                            "TUR-001",
                            nameof(WorkOrderSubsystem.NACELLE_HOUSING_SEAL),
                            "ELEC-402",
                            "ELECTRICAL GROUND/INSULATION FAULT: PROTECTIVE TRIP",
                            ClearedByControllerReboot: false,
                            IngressProgress: 1.0)
                    ],
                    EventTrackers =
                    [
                        new EventRuntimeTracker("rain-nacelle-seal-ground-fault", "turbine-unit", 1, 64800, 1, "DEBUG_TRIGGER", Active: true)
                    ],
                    WrenchHistory =
                    [
                        new WrenchHistoryRecord("converter-igbt-gate-transient", "TUR-002", 1, 14400, 1)
                    ]
                }
            };
        }

        var orch = new SimulationOrchestrator(seed, bundle.Map.SimulatedMinutesPerTick, world, [], enforceWallClockWatchdog: false);
        var inner = new SimulationSessionHost(bundle.Map.DisplayName, orch, mapId: bundle.Map.MapId, debugUiEnabled: true);
        return new CapturingSessionHost(inner);
    }
}
