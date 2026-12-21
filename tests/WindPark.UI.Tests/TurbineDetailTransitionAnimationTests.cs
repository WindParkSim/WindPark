using System.Windows.Controls;
using System.Windows.Threading;
using WindPark.Adapters.CommandRouter;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

/// <summary>
/// Regression tests verifying that Spin-Down / Park and Spin-Up / Run on TurbineDetailWindow
/// drive both the ScadaButtonStyle ExecutingPulseOverlay storyboard and the WP_TDET_STATUS_BAR
/// transition pulse storyboard across immediate click, multi-tick transitions, mid-transition
/// reversals, and settled completion.
/// </summary>
public sealed class TurbineDetailTransitionAnimationTests
{
    private sealed class FakeSessionHost : ISimulationSessionHost
    {
        public FakeSessionHost(ScadaSnapshot initial) => CurrentSnapshot = initial;

        public List<CommandEnvelope> SubmittedCommands { get; } = new();
        public string MapTitle => "Transition Animation Test";
        public string MapId => "texas-high-plains";
        public string? ActiveSaveSlotId => "slot-1";
        public bool DebugUiEnabled => false;
        public ScadaSnapshot CurrentSnapshot { get; set; }
        public int SpeedMultiplier { get; private set; } = 1;
        public bool IsPaused { get; private set; }

        public event Action<ScadaSnapshot>? SnapshotUpdated { add { } remove { } }
        public event Action<EventEnvelope>? SpeedAutoResetTo1x { add { } remove { } }
        public event Action? WatchedSensorsChanged { add { } remove { } }
        public event Action? UserAlarmRulesChanged { add { } remove { } }
        public event Action? SilencedSensorAlertsChanged { add { } remove { } }
        public event Action<string>? SessionSaved { add { } remove { } }

        public CommandValidationResult SubmitCommand(CommandEnvelope command)
        {
            SubmittedCommands.Add(command);
            return new CommandValidationResult(true);
        }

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
        public IReadOnlyList<DailyFinancialSummary> GetDailyFinancialLedger() => Array.Empty<DailyFinancialSummary>();
        public void SetSpeedMultiplier(int multiplier) => SpeedMultiplier = multiplier;
        public void SetPaused(bool paused) => IsPaused = paused;
        public void Start() { }
        public Task<ScadaSnapshot> StepOnceAsync(CancellationToken cancellationToken = default) => Task.FromResult(CurrentSnapshot);
        public Task<ScadaSnapshot> DebugJumpTicksAsync(int tickCount, CancellationToken cancellationToken = default) => Task.FromResult(CurrentSnapshot);
        public DebugHiddenDiagnosticsSnapshot? GetDebugHiddenDiagnostics() => null;
        public string? ExportDebugDiagnosticDump(string? outputDirectory = null) => null;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static ScadaSnapshot CreateSnapshot(long tick, TurbineUnitState unit)
    {
        return new ScadaSnapshot(
            SchemaVersion: "0.2.0",
            Tick: tick,
            WeatherSite: new WeatherSiteState(
                SchemaVersion: "0.2.0",
                Tick: tick,
                FreeStreamWindSpeedMps: 10.2,
                GustWindSpeedMps: 11.8,
                WindDirectionDeg: 240.0,
                AirDensityKgM3: 1.225,
                AmbientTempC: 18.0,
                PrecipitationMmph: 0.0,
                CraneMobilizationAllowed: true,
                RoadTransitMultiplier: 1.0,
                TurbineWindSamples: new Dictionary<string, TurbineWindSample>()),
            TurbineFleet: new TurbineFleetState("0.2.0", tick, [unit]),
            PlantBessGrid: new PlantBessGridState(
                SchemaVersion: "0.2.0",
                Tick: tick,
                PlantPosture: PlantPosture.NORMAL_AUTO_DISPATCH,
                AuxBusSource: AuxBusSource.GRID_STATION_SERVICE,
                BessPcsMode: BessPcsMode.IDLE,
                BessSocPct: 72.5,
                BessSohPct: 99.0,
                PoiExportMw: unit.ActivePowerMw,
                SpotPriceUsdPerMwh: 55.0,
                CashBalanceUsd: 2_500_000.0,
                TickRevenueUsd: 2.2,
                TickOpexUsd: 0.5,
                ElectricalAssets: DispatchPricingPolicy.CreateDefaultElectricalAssets()),
            WorkEmergency: new WorkEmergencyState("0.2.0", tick, 5.0, 2, 0, 0),
            ActiveAlarms: Array.Empty<EventEnvelope>(),
            SystemHealth: Array.Empty<PlayerSystemHealthRecord>(),
            PlantKpis: new PlantKpis(unit.ActivePowerMw, 100.0, 80.0, 0, 0));
    }

    private static TurbineUnitState CreateRunningTurbine() => new(
        TurbineId: "TUR-001",
        ModelId: "wp-3mw-dfig-v1",
        Archetype: DrivetrainArchetype.GEARED_DFIG,
        FeederId: "FDR-001",
        Position: new Point2D(0, 0),
        OperationalState: TurbineOperationalState.NOMINAL,
        ActivePowerMw: 2.4,
        DerateCapPct: 100.0,
        LotoLocked: false,
        BreakerClosed: true,
        HousingSealIntegrityPct: 100.0,
        GroundFaultAlarm: false,
        PlcHeartbeatOk: true,
        NacelleMoistureAlert: false,
        Sensors: SensorCatalog.CreateDefaultTurbineSensors("TUR-001", DrivetrainArchetype.GEARED_DFIG));

    [Fact]
    public void TurbineDetailWindow_ParkAndRestart_ActivateButtonAndStatusBarPulseStoryboards()
    {
        var baseUnit = CreateRunningTurbine();
        var session = new FakeSessionHost(CreateSnapshot(10, baseUnit));

        WpfTestStaRunner.Run(() =>
        {
            var win = new TurbineDetailWindow(session, "TUR-001")
            {
                ShowInTaskbar = false,
                Left = -10000,
                Top = -10000
            };
            win.Show();
            win.UpdateLayout();

            try
            {
                var vm = (TurbineDetailViewModel)win.DataContext;
                var parkBtn = (Button)win.FindName("WP_TDET_ACT_PARK");
                var restartBtn = (Button)win.FindName("WP_TDET_ACT_RESTART");
                var statusBar = (WindPark.UI.Controls.ScadaStatusBar)win.FindName("WP_TDET_STATUS_BAR");
                var parkSubtleTeal = (Border)parkBtn.Template.FindName("SubtleTealOverlay", parkBtn);
                var restartSubtleTeal = (Border)restartBtn.Template.FindName("SubtleTealOverlay", restartBtn);

                // Locked Rev 6 anti-jitter + button-only motion invariants:
                // - Status banner MUST have fixed Height="48" and ZERO pulse overlay.
                // - ScadaButtonStyle MUST NOT contain removed ExecutingLockInBar.
                Assert.Equal(48.0, statusBar.Height, 1);
                Assert.Null(win.FindName("WP_TDET_STATUS_PULSE_OVERLAY"));
                Assert.Null(parkBtn.Template.FindName("ExecutingLockInBar", parkBtn));

                Assert.False(vm.IsTransitionExecuting);
                Assert.False(parkSubtleTeal.HasAnimatedProperties);
                Assert.False(restartSubtleTeal.HasAnimatedProperties);
                Assert.Equal(0.0, parkSubtleTeal.Opacity, 3);
                Assert.Equal(0.16, restartSubtleTeal.Opacity, 2); // Online unit starts with Restart CONFIRMED_SELECTED

                // 1. Click Spin-Down / Park -> ZERO-LATENCY Subtle Teal peak-first ignition at t=0 (button-only motion!).
                vm.ParkCommand.Execute(null);
                win.UpdateLayout();

                Assert.Equal(ActionButtonLifecycleState.EXECUTING, vm.ParkActionState);
                Assert.Equal(ActionButtonLifecycleState.EXECUTING, ActionButton.GetState(parkBtn));
                Assert.Equal(ScadaButtonVisualState.Executing, vm.ParkVisualState);
                Assert.Equal(1.0, parkBtn.Opacity, 2);
                Assert.True(parkSubtleTeal.HasAnimatedProperties);
                Assert.True(parkSubtleTeal.Opacity >= 0.30, $"Expected instant peak-first Subtle Teal pulse opacity >= 0.30 at t=0, got {parkSubtleTeal.Opacity:F3}");
                Assert.True(vm.IsTransitionExecuting);

                // 2. Engine advances through SPINNING_DOWN_PITCH -> BREAKER -> BRAKE -> pulse remains active on button only.
                foreach (var phase in new[]
                {
                    TurbineTransitionPhase.SPINNING_DOWN_PITCH,
                    TurbineTransitionPhase.SPINNING_DOWN_BREAKER,
                    TurbineTransitionPhase.SPINNING_DOWN_BRAKE
                })
                {
                    var next = CreateSnapshot(session.CurrentSnapshot.Tick + 1, baseUnit with
                    {
                        OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
                        TransitionPhase = phase,
                        TransitionTicksRemaining = 1,
                        ActivePowerMw = 0.0
                    });
                    session.CurrentSnapshot = next;
                    vm.ApplySnapshot(next);
                    win.UpdateLayout();

                    Assert.Equal(ActionButtonLifecycleState.EXECUTING, vm.ParkActionState);
                    Assert.True(parkSubtleTeal.HasAnimatedProperties);
                    Assert.True(vm.IsTransitionExecuting);
                }

                // 3. Spin-down settles to parked -> Park settles to CONFIRMED_SELECTED (solid 0.16 Subtle Teal + Bright Teal outline, motion stopped).
                var parkedSnap = CreateSnapshot(session.CurrentSnapshot.Tick + 1, baseUnit with
                {
                    OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
                    TransitionPhase = TurbineTransitionPhase.NONE,
                    TransitionTicksRemaining = 0,
                    ParkedByOperator = true,
                    BreakerClosed = false,
                    ActivePowerMw = 0.0
                });
                session.CurrentSnapshot = parkedSnap;
                vm.ApplySnapshot(parkedSnap);
                win.UpdateLayout();
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);

                Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.ParkActionState);
                Assert.Equal(ScadaButtonVisualState.Selected, vm.ParkVisualState);
                Assert.False(vm.IsTransitionExecuting);
                Assert.False(parkSubtleTeal.HasAnimatedProperties);
                Assert.Equal(0.16, parkSubtleTeal.Opacity, 2);

                // 4. Click Spin-Up / Run -> ZERO-LATENCY Subtle Teal peak-first ignition at t=0 on Restart button.
                vm.RestartCommand.Execute(null);
                win.UpdateLayout();

                Assert.Equal(ActionButtonLifecycleState.EXECUTING, vm.RestartActionState);
                Assert.Equal(ActionButtonLifecycleState.EXECUTING, ActionButton.GetState(restartBtn));
                Assert.Equal(ScadaButtonVisualState.Executing, vm.RestartVisualState);
                Assert.Equal(1.0, restartBtn.Opacity, 2);
                Assert.True(restartSubtleTeal.HasAnimatedProperties);
                Assert.True(restartSubtleTeal.Opacity >= 0.30, $"Expected instant peak-first restart Subtle Teal opacity >= 0.30 at t=0, got {restartSubtleTeal.Opacity:F3}");
                Assert.True(vm.IsTransitionExecuting);

                // 5. Engine advances through STARTING_BRAKE_RELEASE -> STARTING_GRID_SYNC -> pulse remains active.
                foreach (var phase in new[]
                {
                    TurbineTransitionPhase.STARTING_BRAKE_RELEASE,
                    TurbineTransitionPhase.STARTING_GRID_SYNC
                })
                {
                    var next = CreateSnapshot(session.CurrentSnapshot.Tick + 1, baseUnit with
                    {
                        OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
                        TransitionPhase = phase,
                        TransitionTicksRemaining = 1,
                        ParkedByOperator = false,
                        BreakerClosed = phase == TurbineTransitionPhase.STARTING_GRID_SYNC
                    });
                    session.CurrentSnapshot = next;
                    vm.ApplySnapshot(next);
                    win.UpdateLayout();

                    Assert.Equal(ActionButtonLifecycleState.EXECUTING, vm.RestartActionState);
                    Assert.True(restartSubtleTeal.HasAnimatedProperties);
                    Assert.True(vm.IsTransitionExecuting);
                }

                // 6. Startup settles to online NOMINAL -> Restart settles to CONFIRMED_SELECTED (solid 0.16 Subtle Teal, motion stopped).
                var runningSnap = CreateSnapshot(session.CurrentSnapshot.Tick + 1, baseUnit);
                session.CurrentSnapshot = runningSnap;
                vm.ApplySnapshot(runningSnap);
                win.UpdateLayout();
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);

                Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.RestartActionState);
                Assert.Equal(ScadaButtonVisualState.Selected, vm.RestartVisualState);
                Assert.False(vm.IsTransitionExecuting);
                Assert.False(restartSubtleTeal.HasAnimatedProperties);
                Assert.Equal(0.16, restartSubtleTeal.Opacity, 2);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void TurbineDetailViewModel_MidTransitionReversal_PreservesPendingExecutingVisualState()
    {
        var baseUnit = CreateRunningTurbine();
        var spinningDown = baseUnit with
        {
            OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
            TransitionPhase = TurbineTransitionPhase.SPINNING_DOWN_PITCH,
            TransitionTicksRemaining = 2,
            ActivePowerMw = 1.2
        };
        var session = new FakeSessionHost(CreateSnapshot(20, spinningDown));
        var vm = new TurbineDetailViewModel(session, "TUR-001");

        // Currently spinning down -> Park is Executing, Restart is enabled to reverse direction.
        Assert.Equal(ScadaButtonVisualState.Executing, vm.ParkVisualState);
        Assert.Equal(ScadaButtonVisualState.Normal, vm.RestartVisualState);
        Assert.True(vm.RestartCommand.CanExecute(null));

        // Click Spin-Up / Run while still in SPINNING_DOWN_PITCH -> MUST immediately flip Executing to Restart!
        vm.RestartCommand.Execute(null);
        Assert.Equal(ScadaButtonVisualState.Executing, vm.RestartVisualState);
        Assert.Equal(ScadaButtonVisualState.Normal, vm.ParkVisualState);
        Assert.Equal("SPIN-UP ORDERED", vm.ActiveCommandBadge);
        Assert.True(vm.IsTransitionExecuting);

        // Next tick switches engine into STARTING_GRID_SYNC -> hands off seamlessly.
        var startingSnap = CreateSnapshot(21, baseUnit with
        {
            OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
            TransitionPhase = TurbineTransitionPhase.STARTING_GRID_SYNC,
            TransitionTicksRemaining = 2,
            ParkedByOperator = false
        });
        session.CurrentSnapshot = startingSnap;
        vm.ApplySnapshot(startingSnap);

        Assert.Equal(ScadaButtonVisualState.Executing, vm.RestartVisualState);
        Assert.Equal(ScadaButtonVisualState.Normal, vm.ParkVisualState);
        Assert.Equal("GRID SYNC", vm.ActiveCommandBadge);
        Assert.True(vm.IsTransitionExecuting);

        // Now reverse back to Spin-Down / Park while still in STARTING_GRID_SYNC -> MUST immediately flip Executing to Park!
        Assert.True(vm.ParkCommand.CanExecute(null));
        vm.ParkCommand.Execute(null);
        Assert.Equal(ScadaButtonVisualState.Executing, vm.ParkVisualState);
        Assert.Equal(ScadaButtonVisualState.Normal, vm.RestartVisualState);
        Assert.Equal("SPIN-DOWN ORDERED", vm.ActiveCommandBadge);
        Assert.True(vm.IsTransitionExecuting);

        vm.Cleanup();
    }
}
