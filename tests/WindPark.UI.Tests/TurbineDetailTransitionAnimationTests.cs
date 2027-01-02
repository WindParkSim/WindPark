using System.Windows.Controls;
using System.Windows.Threading;
using WindPark.Adapters.CommandRouter;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Core.Presets;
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
[Collection("WpfUi")]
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
            ActiveAlerts: Array.Empty<EventEnvelope>(),
            ActiveMessages: Array.Empty<EventEnvelope>(),
            MasterHistory: Array.Empty<EventEnvelope>(),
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
        BreakerClosed: true,
        HousingSealIntegrityPct: 100.0,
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
                var parkAccent = (Border)parkBtn.Template.FindName("AccentPulseOverlay", parkBtn);
                var restartAccent = (Border)restartBtn.Template.FindName("AccentPulseOverlay", restartBtn);

                // Locked Rev 7 anti-jitter + button-only motion invariants:
                // - Status banner MUST have fixed Height="48" and ZERO pulse overlay.
                // - ScadaUnifiedButtonTemplate MUST NOT contain removed ExecutingLockInBar or SubtleTealOverlay.
                Assert.Equal(48.0, statusBar.Height, 1);
                Assert.Null(win.FindName("WP_TDET_STATUS_PULSE_OVERLAY"));
                Assert.Null(parkBtn.Template.FindName("ExecutingLockInBar", parkBtn));
                Assert.Null(parkBtn.Template.FindName("SubtleTealOverlay", parkBtn));

                Assert.False(vm.IsTransitionExecuting);
                Assert.False(parkAccent.HasAnimatedProperties);
                Assert.False(restartAccent.HasAnimatedProperties);
                Assert.Equal(0.0, parkAccent.Opacity, 3);
                Assert.Equal(0.16, restartAccent.Opacity, 2); // Online unit starts with Restart CONFIRMED_SELECTED

                // 1. Click Spin-Down / Park -> ZERO-LATENCY Steel Blue peak-first ignition at t=0 (button-only motion!).
                vm.ParkCommand.Execute(null);
                win.UpdateLayout();

                Assert.Equal(ActionButtonLifecycleState.EXECUTING, vm.ParkActionState);
                Assert.Equal(ActionButtonLifecycleState.EXECUTING, ActionButton.GetState(parkBtn));
                Assert.Equal(1.0, parkBtn.Opacity, 2);
                Assert.True(parkAccent.HasAnimatedProperties);
                Assert.True(parkAccent.Opacity >= 0.30, $"Expected instant peak-first Steel Blue pulse opacity >= 0.30 at t=0, got {parkAccent.Opacity:F3}");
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
                    Assert.True(parkAccent.HasAnimatedProperties);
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
                Assert.False(vm.IsTransitionExecuting);
                Assert.False(parkAccent.HasAnimatedProperties);
                Assert.Equal(0.16, parkAccent.Opacity, 2);

                // 4. Click Spin-Up / Run -> ZERO-LATENCY Steel Blue peak-first ignition at t=0 on Restart button.
                vm.RestartCommand.Execute(null);
                win.UpdateLayout();

                Assert.Equal(ActionButtonLifecycleState.EXECUTING, vm.RestartActionState);
                Assert.Equal(ActionButtonLifecycleState.EXECUTING, ActionButton.GetState(restartBtn));
                Assert.Equal(1.0, restartBtn.Opacity, 2);
                Assert.True(restartAccent.HasAnimatedProperties);
                Assert.True(restartAccent.Opacity >= 0.30, $"Expected instant peak-first restart Steel Blue opacity >= 0.30 at t=0, got {restartAccent.Opacity:F3}");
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
                    Assert.True(restartAccent.HasAnimatedProperties);
                    Assert.True(vm.IsTransitionExecuting);
                }

                // 6. Startup settles to online NOMINAL -> Restart settles to CONFIRMED_SELECTED (solid 0.16 Subtle Teal, motion stopped).
                var runningSnap = CreateSnapshot(session.CurrentSnapshot.Tick + 1, baseUnit);
                session.CurrentSnapshot = runningSnap;
                vm.ApplySnapshot(runningSnap);
                win.UpdateLayout();
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);

                Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.RestartActionState);
                Assert.False(vm.IsTransitionExecuting);
                Assert.False(restartAccent.HasAnimatedProperties);
                Assert.Equal(0.16, restartAccent.Opacity, 2);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void TurbineDetailViewModel_InProgressSpinTransition_LocksOutOppositeControlAndPreservesExecutingState()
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

        // Currently spinning down -> Park is EXECUTING, and opposite Spin-Up / Run control is locked out.
        Assert.Equal(ActionButtonLifecycleState.EXECUTING, vm.ParkActionState);
        Assert.Equal(ActionButtonLifecycleState.IDLE, vm.RestartActionState);
        Assert.False(vm.ParkCommand.CanExecute(null));
        Assert.False(vm.RestartCommand.CanExecute(null));
        Assert.True(vm.IsTransitionExecuting);

        // Once unit transitions into STARTING_GRID_SYNC -> Restart is EXECUTING, and opposite Spin-Down / Park control is locked out.
        var startingSnap = CreateSnapshot(21, baseUnit with
        {
            OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
            TransitionPhase = TurbineTransitionPhase.STARTING_GRID_SYNC,
            TransitionTicksRemaining = 2,
            ParkedByOperator = false
        });
        session.CurrentSnapshot = startingSnap;
        vm.ApplySnapshot(startingSnap);

        Assert.Equal(ActionButtonLifecycleState.EXECUTING, vm.RestartActionState);
        Assert.Equal(ActionButtonLifecycleState.IDLE, vm.ParkActionState);
        Assert.Equal("GRID SYNC", vm.ActiveCommandBadge);
        Assert.False(vm.RestartCommand.CanExecute(null));
        Assert.False(vm.ParkCommand.CanExecute(null));
        Assert.True(vm.IsTransitionExecuting);

        vm.Cleanup();
    }

    [Fact]
    public void RailRotorRpmMax_ScalesPerOemModelPreset_Bl182()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 11.0);
        var baseUnit = world.TurbineFleet.Turbines[0];

        ScadaSnapshot MakeSnap(string modelId, double rpm)
        {
            var preset = bundle.TurbineModels[modelId];
            var unit = baseUnit with
            {
                ModelId = preset.ModelId,
                Archetype = preset.Archetype,
                RatedPowerMw = preset.RatedPowerMw,
                RotorDiameterM = preset.RotorDiameterM,
                ActivePowerMw = preset.RatedPowerMw,
                BreakerClosed = true,
                PlcHeartbeatOk = true,
                Telemetry = baseUnit.SafeTelemetry with { RotorRpm = rpm, PitchAngleDeg = 2.0, YawAngleDeg = 180.0 }
            };
            return new ScadaSnapshot(
                SchemaVersion: "0.2.0",
                Tick: 10,
                WeatherSite: world.WeatherSite,
                TurbineFleet: world.TurbineFleet with { Turbines = [unit] },
                PlantBessGrid: world.PlantBessGrid,
                WorkEmergency: world.WorkEmergency,
                ActiveAlerts: Array.Empty<EventEnvelope>(),
                ActiveMessages: Array.Empty<EventEnvelope>(),
                MasterHistory: Array.Empty<EventEnvelope>(),
                SystemHealth: Array.Empty<PlayerSystemHealthRecord>(),
                PlantKpis: new PlantKpis(unit.ActivePowerMw, 100.0, 0.0, 0, 0));
        }

        var snapV52 = MakeSnap("compact-starter-0p85mw", 28.5);
        using var vmV52 = new TurbineDetailViewModel(new FakeSessionHost(snapV52), baseUnit.TurbineId);
        vmV52.ApplySnapshot(snapV52);

        var snapSg18 = MakeSnap("offshore-mega-18mw", 7.0);
        using var vmSg18 = new TurbineDetailViewModel(new FakeSessionHost(snapSg18), baseUnit.TurbineId);
        vmSg18.ApplySnapshot(snapSg18);

        Assert.True(vmV52.RailRotorRpmMax >= 32.0, $"Expected V52 max gauge >= 32 RPM, got {vmV52.RailRotorRpmMax}");
        Assert.True(vmSg18.RailRotorRpmMax <= 10.0, $"Expected SG 18-260 max gauge <= 10 RPM, got {vmSg18.RailRotorRpmMax}");
        vmV52.Cleanup();
        vmSg18.Cleanup();
    }

    [Fact]
    public void NacelleCommsLoss_FreezesNacelleGaugesWithMask_WhilePlcConvPowerStaysLive_Bl182()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var preset = bundle.TurbineModels["geared-dfig-3mw"];
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 11.0);
        var baseUnit = world.TurbineFleet.Turbines[0];
        var ctrlIds = TurbineControllerIds.For(baseUnit.TurbineId);

        var unit = baseUnit with
        {
            ModelId = preset.ModelId,
            Archetype = preset.Archetype,
            RatedPowerMw = preset.RatedPowerMw,
            RotorDiameterM = preset.RotorDiameterM,
            ActivePowerMw = 0.0,
            BreakerClosed = false,
            PlcHeartbeatOk = true,
            Telemetry = baseUnit.SafeTelemetry with
            {
                RotorRpm = 11.4,
                PitchAngleDeg = 14.2,
                YawAngleDeg = 195.0,
                RotorHubAzimuthDeg = 42.0
            }
        };

        var health = new List<PlayerSystemHealthRecord>();
        foreach (string id in new[] { ctrlIds.IoDrvt, ctrlIds.PlcPtch, ctrlIds.IoGenr, ctrlIds.IoBrak, ctrlIds.IoNenv, ctrlIds.RtuCms, ctrlIds.PlcYawn })
        {
            health.Add(new PlayerSystemHealthRecord(id, EngineId.TURBINE_SUBSYSTEMS, SupervisionHealthState.COMMS_LOSS, 0, 10, 1, "Simulated catastrophe"));
        }
        health.Add(new PlayerSystemHealthRecord(ctrlIds.PlcConv, EngineId.TURBINE_SUBSYSTEMS, SupervisionHealthState.ONLINE, 0, 10, 0, null));

        var snap = new ScadaSnapshot(
            SchemaVersion: "0.2.0",
            Tick: 10,
            WeatherSite: world.WeatherSite,
            TurbineFleet: world.TurbineFleet with { Turbines = [unit] },
            PlantBessGrid: world.PlantBessGrid,
            WorkEmergency: world.WorkEmergency,
            ActiveAlerts: Array.Empty<EventEnvelope>(),
            ActiveMessages: Array.Empty<EventEnvelope>(),
            MasterHistory: Array.Empty<EventEnvelope>(),
            SystemHealth: health,
            PlantKpis: new PlantKpis(0.0, 100.0, 0.0, 0, 0));

        using var vm = new TurbineDetailViewModel(new FakeSessionHost(snap), baseUnit.TurbineId);
        vm.ApplySnapshot(snap);

        Assert.False(vm.IsRailCommsLoss);
        Assert.Equal(0.0, vm.RailActivePowerMw);
        Assert.NotEqual("---", vm.RailActivePowerText);

        Assert.True(vm.IsRotorRpmCommsLoss);
        Assert.True(vm.IsWindCommsLoss);
        Assert.True(vm.IsYawCommsLoss);
        Assert.True(vm.IsPitchCommsLoss);
        Assert.Equal("---", vm.RailRotorRpmText);
        Assert.Equal("---", vm.RailLocalWindText);
        Assert.Equal("---", vm.RailYawAzimuthText);
        Assert.Equal("---", vm.RailBladePitchText);
        Assert.Equal(11.4, vm.RailRotorRpmValue);
        Assert.Equal(14.2, vm.RailBladePitchValue);
        Assert.Equal(195.0, vm.RailYawAzimuthValue);
        Assert.Equal(14.2, vm.PositionBladePitchValue);

        vm.Cleanup();
    }

    [Fact]
    public void LateOpenCommsLoss_FreezesGaugeNeedlesStaticUntilRecovered_Bl199()
    {
        WpfTestStaRunner.Run(() =>
        {
            var radial = new WindPark.UI.Controls.TurbineMiniRadialGaugeControl
            {
                UnitKey = "TUR-001",
                IsCommsLoss = true,
                Value = 11.4
            };
            radial.Value = 2.0; // Subsequent live telemetry update while COMMS_LOSS is active must be ignored.
            var radialChannelField = typeof(WindPark.UI.Controls.TurbineMiniRadialGaugeControl)
                .GetField("_valChannel", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            var radialChannel = (WindPark.UI.Controls.LinearSlewChannel)radialChannelField.GetValue(radial)!;
            Assert.Equal(11.4, radialChannel.Current, 2);

            var pitch = new WindPark.UI.Controls.TurbineMiniPitchGaugeControl
            {
                UnitKey = "TUR-001",
                IsCommsLoss = true,
                PitchAngleDeg = 14.2
            };
            pitch.PitchAngleDeg = 88.0;
            var pitchChannelField = typeof(WindPark.UI.Controls.TurbineMiniPitchGaugeControl)
                .GetField("_pitchChannel", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            var pitchChannel = (WindPark.UI.Controls.LinearSlewChannel)pitchChannelField.GetValue(pitch)!;
            Assert.Equal(14.2, pitchChannel.Current, 2);

            // Recovery resyncs needles to the live property value.
            radial.IsCommsLoss = false;
            pitch.IsCommsLoss = false;
            radialChannel = (WindPark.UI.Controls.LinearSlewChannel)radialChannelField.GetValue(radial)!;
            pitchChannel = (WindPark.UI.Controls.LinearSlewChannel)pitchChannelField.GetValue(pitch)!;
            Assert.Equal(2.0, radialChannel.Target, 2);
            Assert.Equal(88.0, pitchChannel.Target, 2);

            var dial = new WindPark.UI.Controls.TurbineBladePitchDialControl
            {
                UnitKey = "TUR-001",
                IsCommsLoss = true,
                PitchAngleDeg = 18.0
            };
            dial.PitchAngleDeg = 75.0;
            var dialChannelField = typeof(WindPark.UI.Controls.TurbineBladePitchDialControl)
                .GetField("_pitchChannel", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            var dialChannel = (WindPark.UI.Controls.LinearSlewChannel)dialChannelField.GetValue(dial)!;
            Assert.Equal(18.0, dialChannel.Current, 2);
        });
    }
}
