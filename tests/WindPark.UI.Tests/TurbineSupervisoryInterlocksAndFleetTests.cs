using System.IO;
using WindPark.Adapters.CommandRouter;
using WindPark.Adapters.Presets;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

public sealed class TurbineSupervisoryInterlocksAndFleetTests
{
    private sealed class FakeSessionHost : ISimulationSessionHost
    {
        public FakeSessionHost(ScadaSnapshot initial) => CurrentSnapshot = initial;

        public List<CommandEnvelope> SubmittedCommands { get; } = new();
        public string MapTitle => "Texas High Plains";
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

    private static TurbineUnitState MakeUnit(
        string id,
        TurbineOperationalState state = TurbineOperationalState.NOMINAL,
        double derateCapPct = 100.0,
        bool breakerClosed = true,
        bool parked = false,
        bool loto = false,
        bool emergencyLockout = false,
        bool catastrophic = false,
        bool fire = false,
        bool pitchSafetyLock = false,
        TurbineTransitionPhase transition = TurbineTransitionPhase.NONE)
    {
        return new TurbineUnitState(
            TurbineId: id,
            ModelId: "wp-3mw-dfig-v1",
            Archetype: DrivetrainArchetype.GEARED_DFIG,
            FeederId: "FDR-001",
            Position: new Point2D(0, 0),
            OperationalState: state,
            ActivePowerMw: state == TurbineOperationalState.NOMINAL ? 2.4 * (derateCapPct / 100.0) : 0.0,
            DerateCapPct: derateCapPct,
            LotoLocked: loto,
            BreakerClosed: breakerClosed,
            HousingSealIntegrityPct: 100.0,
            GroundFaultAlarm: false,
            PlcHeartbeatOk: true,
            NacelleMoistureAlert: false,
            Sensors: SensorCatalog.CreateDefaultTurbineSensors(id, DrivetrainArchetype.GEARED_DFIG),
            ParkedByOperator: parked,
            EmergencyStopLockout: emergencyLockout,
            CatastrophicFailure: catastrophic,
            NacelleFireActive: fire,
            PitchLockoutActive: pitchSafetyLock,
            TransitionPhase: transition);
    }

    private static ScadaSnapshot CreateSnapshot(
        IReadOnlyList<TurbineUnitState> turbines,
        ConstructionProjectRecord? activeConstruction = null,
        double windMps = 10.5,
        long tick = 25)
    {
        double totalMw = turbines.Sum(t => t.ActivePowerMw);
        return new ScadaSnapshot(
            SchemaVersion: "0.2.0",
            Tick: tick,
            WeatherSite: new WeatherSiteState(
                SchemaVersion: "0.2.0",
                Tick: tick,
                FreeStreamWindSpeedMps: windMps,
                GustWindSpeedMps: windMps + 1.5,
                WindDirectionDeg: 240.0,
                AirDensityKgM3: 1.225,
                AmbientTempC: 18.0,
                PrecipitationMmph: 0.0,
                CraneMobilizationAllowed: true,
                RoadTransitMultiplier: 1.0,
                TurbineWindSamples: new Dictionary<string, TurbineWindSample>()),
            TurbineFleet: new TurbineFleetState("0.2.0", tick, turbines),
            PlantBessGrid: new PlantBessGridState(
                SchemaVersion: "0.2.0",
                Tick: tick,
                PlantPosture: PlantPosture.NORMAL_AUTO_DISPATCH,
                AuxBusSource: AuxBusSource.GRID_STATION_SERVICE,
                BessPcsMode: BessPcsMode.IDLE,
                BessSocPct: 72.5,
                BessSohPct: 99.0,
                PoiExportMw: totalMw,
                SpotPriceUsdPerMwh: 55.0,
                CashBalanceUsd: 2_500_000.0,
                TickRevenueUsd: 2.2,
                TickOpexUsd: 0.5,
                ElectricalAssets: DispatchPricingPolicy.CreateDefaultElectricalAssets()),
            WorkEmergency: new WorkEmergencyState(
                SchemaVersion: "0.2.0",
                Tick: tick,
                CrewFatiguePct: 5.0,
                AvailableCrewSlots: 2,
                ActiveWorkOrderCount: 0,
                ActiveEmergencyDispatchCount: 0,
                ActiveConstructionProject: activeConstruction),
            ActiveAlarms: Array.Empty<EventEnvelope>(),
            SystemHealth: Array.Empty<PlayerSystemHealthRecord>(),
            PlantKpis: new PlantKpis(totalMw, 100.0, 80.0, 0, 0));
    }

    [Fact]
    public void IndividualInterlockMatrix_EnforcesEveryOperationalAndSafetyRule()
    {
        // 1. Healthy online unit at 100%: Derate 70%, Park, Reboot PLC, Emergency Stop enabled; Full 100%, LOTO, Restart disabled.
        var online100 = TurbineSupervisoryEligibility.Evaluate(MakeUnit("TUR-001", derateCapPct: 100.0));
        Assert.True(online100.CanDerate70);
        Assert.False(online100.CanFull100);
        Assert.True(online100.CanPark);
        Assert.False(online100.CanEngageLoto);
        Assert.False(online100.CanRemoveLoto);
        Assert.False(online100.CanRestart);
        Assert.True(online100.CanRebootPlc);
        Assert.True(online100.CanEmergencyStop);

        // 2. Healthy online unit at 70%: Derate 70% disabled, Full 100% enabled.
        var online70 = TurbineSupervisoryEligibility.Evaluate(MakeUnit("TUR-002", derateCapPct: 70.0));
        Assert.False(online70.CanDerate70);
        Assert.True(online70.CanFull100);
        Assert.True(online70.CanRebootPlc);

        // 3. Parked non-LOTO unit at 100%: Pre-staging Derate 70% enabled, Engage LOTO enabled, Restart enabled, Reboot PLC enabled, Park & E-Stop disabled.
        var parked100 = TurbineSupervisoryEligibility.Evaluate(MakeUnit("TUR-003", state: TurbineOperationalState.PITCH_TO_FEATHER, breakerClosed: false, parked: true, derateCapPct: 100.0));
        Assert.True(parked100.CanDerate70);
        Assert.False(parked100.CanFull100);
        Assert.False(parked100.CanPark);
        Assert.True(parked100.CanEngageLoto);
        Assert.False(parked100.CanRemoveLoto);
        Assert.True(parked100.CanRestart);
        Assert.True(parked100.CanRebootPlc);
        Assert.False(parked100.CanEmergencyStop);

        // 4. LOTO-locked unit: ONLY Remove LOTO is enabled; Reboot PLC and Emergency Stop are disabled.
        var lotoUnit = TurbineSupervisoryEligibility.Evaluate(MakeUnit("TUR-004", state: TurbineOperationalState.LOTO_MAINTENANCE, breakerClosed: false, parked: true, loto: true));
        Assert.False(lotoUnit.CanDerate70);
        Assert.False(lotoUnit.CanFull100);
        Assert.False(lotoUnit.CanPark);
        Assert.False(lotoUnit.CanEngageLoto);
        Assert.True(lotoUnit.CanRemoveLoto);
        Assert.False(lotoUnit.CanRestart);
        Assert.False(lotoUnit.CanRebootPlc);
        Assert.False(lotoUnit.CanEmergencyStop);

        // 5. E-Stop locked unit: only Engage LOTO is enabled; Reboot PLC, Derate, Park, Restart, E-Stop are disabled.
        var estopUnit = TurbineSupervisoryEligibility.Evaluate(MakeUnit("TUR-005", state: TurbineOperationalState.FAULT_TRIP, breakerClosed: false, emergencyLockout: true));
        Assert.False(estopUnit.CanDerate70);
        Assert.False(estopUnit.CanFull100);
        Assert.False(estopUnit.CanPark);
        Assert.True(estopUnit.CanEngageLoto);
        Assert.False(estopUnit.CanRemoveLoto);
        Assert.False(estopUnit.CanRestart);
        Assert.False(estopUnit.CanRebootPlc);
        Assert.False(estopUnit.CanEmergencyStop);

        // 6. Pitch-safety-locked tripped unit: Restart disabled, Reboot PLC enabled, Engage LOTO enabled.
        var pitchLock = TurbineSupervisoryEligibility.Evaluate(MakeUnit("TUR-006", state: TurbineOperationalState.FAULT_TRIP, breakerClosed: false, pitchSafetyLock: true));
        Assert.False(pitchLock.CanRestart);
        Assert.True(pitchLock.CanRebootPlc);
        Assert.True(pitchLock.CanEngageLoto);

        // 7. Under construction unit: all commands disabled.
        var construction = new ConstructionProjectRecord(
            ProjectId: "con-1",
            PadIndex: 7,
            TurbineId: "TUR-007",
            ModelId: "wp-3mw-dfig-v1",
            FeederId: "FDR-001",
            Position: new Point2D(500, 0),
            Stage: ConstructionStage.FOUNDATION_STAGING,
            StageTicksRemaining: 100,
            RequiredAdjacentLotoUnitIds: Array.Empty<string>(),
            RequiredCorridorShutdownUnitIds: Array.Empty<string>(),
            RequiresFullFarmOutage: false,
            CapexUsd: 3_000_000.0);
        var underConst = TurbineSupervisoryEligibility.Evaluate(MakeUnit("TUR-007", state: TurbineOperationalState.STANDBY, breakerClosed: false), construction);
        Assert.True(underConst.IsUnderConstruction);
        Assert.False(underConst.CanDerate70);
        Assert.False(underConst.CanFull100);
        Assert.False(underConst.CanPark);
        Assert.False(underConst.CanEngageLoto);
        Assert.False(underConst.CanRemoveLoto);
        Assert.False(underConst.CanRestart);
        Assert.False(underConst.CanRebootPlc);
        Assert.False(underConst.CanEmergencyStop);

        // Copy style guard: zero em-dashes in any disabled reason.
        string[] reasons =
        [
            online100.Full100DisabledReason, online100.EngageLotoDisabledReason, online100.RestartDisabledReason,
            parked100.ParkDisabledReason, parked100.EmergencyStopDisabledReason,
            lotoUnit.Derate70DisabledReason, lotoUnit.RebootPlcDisabledReason, lotoUnit.EmergencyStopDisabledReason,
            estopUnit.RebootPlcDisabledReason, pitchLock.RestartDisabledReason, underConst.Derate70DisabledReason
        ];
        Assert.All(reasons, r => Assert.DoesNotContain("\u2014", r));
    }

    [Fact]
    public void GlobalFeatheringViewModel_MixedFleetPlans_ConfirmationCancellation_AndSelectiveDispatch()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"wp-bl058-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var construction = new ConstructionProjectRecord(
                ProjectId: "con-6",
                PadIndex: 6,
                TurbineId: "TUR-006",
                ModelId: "wp-3mw-dfig-v1",
                FeederId: "FDR-001",
                Position: new Point2D(400, 0),
                Stage: ConstructionStage.TOWER_ERECTION,
                StageTicksRemaining: 50,
                RequiredAdjacentLotoUnitIds: Array.Empty<string>(),
                RequiredCorridorShutdownUnitIds: Array.Empty<string>(),
                RequiresFullFarmOutage: false,
                CapexUsd: 3_000_000.0);

            var snap = CreateSnapshot(
                turbines:
                [
                    MakeUnit("TUR-001", state: TurbineOperationalState.NOMINAL, derateCapPct: 100.0),
                    MakeUnit("TUR-002", state: TurbineOperationalState.NOMINAL, derateCapPct: 70.0),
                    MakeUnit("TUR-003", state: TurbineOperationalState.PITCH_TO_FEATHER, breakerClosed: false, parked: true, derateCapPct: 100.0),
                    MakeUnit("TUR-004", state: TurbineOperationalState.LOTO_MAINTENANCE, breakerClosed: false, parked: true, loto: true),
                    MakeUnit("TUR-005", state: TurbineOperationalState.FAULT_TRIP, breakerClosed: false, emergencyLockout: true)
                ],
                activeConstruction: construction,
                windMps: 15.2);

            var session = new FakeSessionHost(snap);
            var store = new FeatheringProfileStore(Path.Combine(tempDir, "profiles.json"));
            var vm = new GlobalFeatheringViewModel(session, store);

            // Verify exact Affected vs Skipped counts across all 8 fleet commands
            Assert.Equal(["TUR-001", "TUR-003"], vm.GetFleetPlan(FleetSupervisoryAction.DERATE_70).EligibleTurbineIds);
            Assert.Equal(4, vm.GetFleetPlan(FleetSupervisoryAction.DERATE_70).SkippedCount);

            Assert.Equal(["TUR-002"], vm.GetFleetPlan(FleetSupervisoryAction.FULL_100).EligibleTurbineIds);
            Assert.Equal(["TUR-001", "TUR-002"], vm.GetFleetPlan(FleetSupervisoryAction.PARK).EligibleTurbineIds);
            Assert.Equal(["TUR-003", "TUR-005"], vm.GetFleetPlan(FleetSupervisoryAction.ENGAGE_LOTO).EligibleTurbineIds);
            Assert.Equal(["TUR-004"], vm.GetFleetPlan(FleetSupervisoryAction.REMOVE_LOTO).EligibleTurbineIds);
            Assert.Equal(["TUR-003"], vm.GetFleetPlan(FleetSupervisoryAction.RESTART).EligibleTurbineIds);
            Assert.Equal(["TUR-001", "TUR-002", "TUR-003"], vm.GetFleetPlan(FleetSupervisoryAction.REBOOT_PLC).EligibleTurbineIds);
            Assert.Equal(["TUR-001", "TUR-002"], vm.GetFleetPlan(FleetSupervisoryAction.EMERGENCY_STOP).EligibleTurbineIds);

            // Cancelling confirmation dispatches ZERO commands.
            FleetSupervisoryConfirmRequest? capturedConfirm = null;
            vm.ConfirmFleetSupervisoryAction = req =>
            {
                capturedConfirm = req;
                return false;
            };
            vm.FleetEmergencyStopCommand.Execute(null);
            Assert.NotNull(capturedConfirm);
            Assert.True(capturedConfirm!.IsHighRisk);
            Assert.Equal(2, capturedConfirm.AffectedCount);
            Assert.Equal(4, capturedConfirm.SkippedCount);
            Assert.Contains("LOTO-locked", capturedConfirm.ImpactSummary);
            Assert.Contains("under construction", capturedConfirm.ImpactSummary);
            Assert.Contains("15.2 m/s", capturedConfirm.ImpactSummary);
            Assert.Empty(session.SubmittedCommands);

            // Confirming FLEET EMERGENCY dispatches strictly to TUR-001 & TUR-002 (never LOTO-locked TUR-004).
            vm.ConfirmFleetSupervisoryAction = _ => true;
            vm.FleetEmergencyStopCommand.Execute(null);
            Assert.Equal(2, session.SubmittedCommands.Count);
            Assert.All(session.SubmittedCommands, c => Assert.Equal(CommandType.EMERGENCY_STOP_TURBINE, c.CommandType));
            Assert.Equal(["TUR-001", "TUR-002"], session.SubmittedCommands.Select(c => c.TargetEntityId ?? string.Empty).ToArray());

            // Confirming Remove Fleet LOTO uses neutral confirmation (IsHighRisk = false) and targets strictly TUR-004.
            session.SubmittedCommands.Clear();
            FleetSupervisoryConfirmRequest? lotoConfirm = null;
            vm.ConfirmFleetSupervisoryAction = req =>
            {
                lotoConfirm = req;
                return true;
            };
            vm.FleetRemoveLotoCommand.Execute(null);
            Assert.NotNull(lotoConfirm);
            Assert.False(lotoConfirm!.IsHighRisk);
            Assert.Equal(1, lotoConfirm.AffectedCount);
            var lotoCmd = Assert.Single(session.SubmittedCommands);
            Assert.Equal(CommandType.REMOVE_TURBINE_LOTO, lotoCmd.CommandType);
            Assert.Equal("TUR-004", lotoCmd.TargetEntityId);
            Assert.Equal(ScadaButtonVisualState.Executing, vm.FleetRemoveLotoVisualState);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void TurbineDetailViewModel_And_MainWindowPlantEmergency_MatchSharedInterlocks()
    {
        var snap = CreateSnapshot(
            turbines:
            [
                MakeUnit("TUR-001", state: TurbineOperationalState.NOMINAL, derateCapPct: 100.0),
                MakeUnit("TUR-002", state: TurbineOperationalState.LOTO_MAINTENANCE, breakerClosed: false, parked: true, loto: true)
            ]);
        var session = new FakeSessionHost(snap);

        // 1. TurbineDetailViewModel enforces exact CanExecute predicates & tooltips.
        var detailVm = new TurbineDetailViewModel(session, "TUR-001");
        Assert.True(detailVm.DerateCommand.CanExecute("70"));
        Assert.False(detailVm.DerateCommand.CanExecute("100"));
        Assert.True(detailVm.ParkCommand.CanExecute(null));
        Assert.False(detailVm.ToggleLotoCommand.CanExecute(null));
        Assert.False(detailVm.RestartCommand.CanExecute(null));
        Assert.True(detailVm.RebootPlcCommand.CanExecute(null));
        Assert.True(detailVm.UnitEmergencyStopCommand.CanExecute(null));
        Assert.Contains("already at 100%", detailVm.Full100ToolTip);

        // Switch to LOTO-locked TUR-002: only Remove LOTO enabled.
        detailVm.SwitchTurbine("TUR-002", snap);
        Assert.False(detailVm.DerateCommand.CanExecute("70"));
        Assert.False(detailVm.DerateCommand.CanExecute("100"));
        Assert.False(detailVm.ParkCommand.CanExecute(null));
        Assert.True(detailVm.ToggleLotoCommand.CanExecute(null));
        Assert.Equal("Remove LOTO", detailVm.LotoButtonLabel);
        Assert.False(detailVm.RestartCommand.CanExecute(null));
        Assert.False(detailVm.RebootPlcCommand.CanExecute(null));
        Assert.False(detailVm.UnitEmergencyStopCommand.CanExecute(null));
        Assert.Contains("LOTO", detailVm.UnitEmergencyStopToolTip);

        // 2. ScadaMainViewModel PLANT EMERGENCY matches FLEET EMERGENCY rules: skips LOTO-locked TUR-002.
        var mainVm = new ScadaMainViewModel(session);
        Assert.True(mainVm.PlantEmergencyStopCommand.CanExecute(null));

        FleetSupervisoryConfirmRequest? plantConfirm = null;
        mainVm.ConfirmFleetEmergencyStop = req =>
        {
            plantConfirm = req;
            return true;
        };
        mainVm.PlantEmergencyStopCommand.Execute(null);
        Assert.NotNull(plantConfirm);
        Assert.Equal("CONFIRM PLANT EMERGENCY STOP", plantConfirm!.DialogTitle);
        Assert.True(plantConfirm.IsHighRisk);
        Assert.Equal(1, plantConfirm.AffectedCount);
        Assert.Equal(1, plantConfirm.SkippedCount);
        Assert.Contains("LOTO-locked", plantConfirm.ImpactSummary);

        var estopCmd = Assert.Single(session.SubmittedCommands);
        Assert.Equal(CommandType.EMERGENCY_STOP_TURBINE, estopCmd.CommandType);
        Assert.Equal("TUR-001", estopCmd.TargetEntityId);

        // 3. When all units are LOTO-locked or parked, PLANT EMERGENCY disables cleanly.
        var allLockedSnap = CreateSnapshot(
            turbines:
            [
                MakeUnit("TUR-001", state: TurbineOperationalState.PITCH_TO_FEATHER, breakerClosed: false, parked: true),
                MakeUnit("TUR-002", state: TurbineOperationalState.LOTO_MAINTENANCE, breakerClosed: false, parked: true, loto: true)
            ]);
        session.CurrentSnapshot = allLockedSnap;
        mainVm.ApplySnapshot(allLockedSnap);
        Assert.False(mainVm.PlantEmergencyStopCommand.CanExecute(null));
        Assert.Contains("Skipped:", mainVm.PlantEmergencyStopToolTip);
    }
}
