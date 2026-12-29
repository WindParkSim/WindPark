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
        bool groundFault = false,
        TurbineTransitionPhase transition = TurbineTransitionPhase.NONE)
    {
        TurbineLockoutReason lockouts = TurbineLockoutReason.None;
        if (loto) lockouts |= TurbineLockoutReason.Loto;
        if (parked) lockouts |= TurbineLockoutReason.OperatorParked;
        if (emergencyLockout) lockouts |= TurbineLockoutReason.EmergencyStop;
        if (catastrophic) lockouts |= TurbineLockoutReason.CatastrophicFailure;
        if (fire) lockouts |= TurbineLockoutReason.NacelleFire;
        if (pitchSafetyLock) lockouts |= TurbineLockoutReason.PitchSafetyLockout;
        if (groundFault) lockouts |= TurbineLockoutReason.GroundFaultTrip;

        return new TurbineUnitState(
            TurbineId: id,
            ModelId: "wp-3mw-dfig-v1",
            Archetype: DrivetrainArchetype.GEARED_DFIG,
            FeederId: "FDR-001",
            Position: new Point2D(0, 0),
            OperationalState: state,
            ActivePowerMw: state == TurbineOperationalState.NOMINAL ? 2.4 * (derateCapPct / 100.0) : 0.0,
            DerateCapPct: derateCapPct,
            BreakerClosed: breakerClosed,
            HousingSealIntegrityPct: 100.0,
            PlcHeartbeatOk: true,
            NacelleMoistureAlert: false,
            LockoutReasons: lockouts,
            Sensors: SensorCatalog.CreateDefaultTurbineSensors(id, DrivetrainArchetype.GEARED_DFIG),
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

        // 5. Catastrophic / Fire / E-Stop locked units: manual spin-down NOT required -> Engage LOTO immediately enabled; Derate/Park/Restart/Reboot PLC/E-Stop disabled.
        var estopUnit = TurbineSupervisoryEligibility.Evaluate(MakeUnit("TUR-005", state: TurbineOperationalState.FAULT_TRIP, breakerClosed: false, emergencyLockout: true));
        Assert.False(estopUnit.CanDerate70);
        Assert.False(estopUnit.CanFull100);
        Assert.False(estopUnit.CanSelectDerateChoice);
        Assert.False(estopUnit.CanPark);
        Assert.True(estopUnit.CanEngageLoto);
        Assert.False(estopUnit.CanRemoveLoto);
        Assert.False(estopUnit.CanRestart);
        Assert.False(estopUnit.CanRebootPlc);
        Assert.False(estopUnit.CanEmergencyStop);

        var catastrophicUnit = TurbineSupervisoryEligibility.Evaluate(MakeUnit("TUR-005B", state: TurbineOperationalState.FAULT_TRIP, breakerClosed: false, catastrophic: true));
        Assert.False(catastrophicUnit.CanPark);
        Assert.True(catastrophicUnit.CanEngageLoto);

        var fireUnit = TurbineSupervisoryEligibility.Evaluate(MakeUnit("TUR-005C", state: TurbineOperationalState.FAULT_TRIP, breakerClosed: false, fire: true));
        Assert.False(fireUnit.CanPark);
        Assert.True(fireUnit.CanEngageLoto);

        // 6. Non-catastrophic faults (ELEC-402 Ground Fault, Pitch Safety Lockout, Standby): manual Spin-Down / Park IS required before Engage LOTO!
        var elec402Unparked = TurbineSupervisoryEligibility.Evaluate(MakeUnit("TUR-006A", state: TurbineOperationalState.FAULT_TRIP, breakerClosed: false, parked: false, groundFault: true));
        Assert.True(elec402Unparked.CanPark);
        Assert.False(elec402Unparked.CanEngageLoto);
        Assert.Contains("manually spun down and parked", elec402Unparked.EngageLotoDisabledReason);
        Assert.True(elec402Unparked.CanRebootPlc);

        var elec402Parked = TurbineSupervisoryEligibility.Evaluate(MakeUnit("TUR-006B", state: TurbineOperationalState.FAULT_TRIP, breakerClosed: false, parked: true, groundFault: true));
        Assert.False(elec402Parked.CanPark);
        Assert.True(elec402Parked.CanEngageLoto);

        var pitchLockUnparked = TurbineSupervisoryEligibility.Evaluate(MakeUnit("TUR-006", state: TurbineOperationalState.FAULT_TRIP, breakerClosed: false, parked: false, pitchSafetyLock: true));
        Assert.False(pitchLockUnparked.CanRestart);
        Assert.True(pitchLockUnparked.CanRebootPlc);
        Assert.True(pitchLockUnparked.CanPark);
        Assert.False(pitchLockUnparked.CanEngageLoto);

        var standbyUnparked = TurbineSupervisoryEligibility.Evaluate(MakeUnit("TUR-006C", state: TurbineOperationalState.STANDBY, breakerClosed: false, parked: false));
        Assert.True(standbyUnparked.CanPark);
        Assert.False(standbyUnparked.CanEngageLoto);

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
            estopUnit.RebootPlcDisabledReason, pitchLockUnparked.RestartDisabledReason, elec402Unparked.EngageLotoDisabledReason, underConst.Derate70DisabledReason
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

            // BL-081: FLEET EMERGENCY was removed from GlobalFeatheringWindow/ViewModel so only PLANT EMERGENCY triggers plant-wide emergency operations.
            Assert.Null(typeof(GlobalFeatheringViewModel).GetProperty("FleetEmergencyStopCommand"));

            // Cancelling confirmation on Fleet Park dispatches ZERO commands.
            FleetSupervisoryConfirmRequest? capturedConfirm = null;
            vm.ConfirmFleetSupervisoryAction = req =>
            {
                capturedConfirm = req;
                return false;
            };
            vm.FleetParkCommand.Execute(null);
            Assert.NotNull(capturedConfirm);
            Assert.Equal(2, capturedConfirm!.AffectedCount);
            Assert.Equal(4, capturedConfirm.SkippedCount);
            Assert.Contains("LOTO-locked", capturedConfirm.ImpactSummary);
            Assert.Contains("under construction", capturedConfirm.ImpactSummary);
            Assert.Empty(session.SubmittedCommands);

            // Confirming Fleet Park dispatches strictly to TUR-001 & TUR-002 (never LOTO-locked TUR-004).
            vm.ConfirmFleetSupervisoryAction = _ => true;
            vm.FleetParkCommand.Execute(null);
            Assert.Equal(2, session.SubmittedCommands.Count);
            Assert.All(session.SubmittedCommands, c => Assert.Equal(CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, c.CommandType));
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
            Assert.Equal(ActionButtonLifecycleState.EXECUTING, vm.FleetRemoveLotoActionState);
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

        // 1. TurbineDetailViewModel enforces exact CanExecute predicates, UI Style Guide selection borders & tooltips.
        using var detailVm = new TurbineDetailViewModel(session, "TUR-001");
        Assert.True(detailVm.DerateCommand.CanExecute("70"));
        Assert.True(detailVm.DerateCommand.CanExecute("100")); // Active choice stays enabled so Teal Selected border renders cleanly
        Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, detailVm.Derate100ActionState);
        Assert.Equal(ActionButtonLifecycleState.IDLE, detailVm.Derate70ActionState);
        detailVm.DerateCommand.Execute("100"); // Repeat-click on active choice is a no-op
        Assert.Empty(session.SubmittedCommands);

        Assert.True(detailVm.ParkCommand.CanExecute(null));
        Assert.False(detailVm.EngageLotoCommand.CanExecute(null));
        Assert.True(detailVm.RemoveLotoCommand.CanExecute(null)); // Active LOTO OFF choice stays enabled (no-op) so Steel Blue CONFIRMED_SELECTED border renders cleanly
        Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, detailVm.RemoveLotoActionState);
        Assert.Equal(ActionButtonLifecycleState.IDLE, detailVm.EngageLotoActionState);
        Assert.True(detailVm.RestartCommand.CanExecute(null)); // Active Spin-Up / Run choice stays enabled (no-op)
        Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, detailVm.RestartActionState);
        detailVm.RestartCommand.Execute(null);
        detailVm.RemoveLotoCommand.Execute(null);
        Assert.Empty(session.SubmittedCommands);
        Assert.True(detailVm.RebootPlcCommand.CanExecute(null));
        Assert.True(detailVm.UnitEmergencyStopCommand.CanExecute(null));
        Assert.Contains("100% rated output", detailVm.Full100ToolTip);

        // Switch to LOTO-locked TUR-002: ONLY LOTO ON is LOTO_SELECTED (inverted physical lockout tag), LOTO OFF is enabled to unlock, and all other controls are disabled & IDLE!
        detailVm.SwitchTurbine("TUR-002", snap);
        Assert.False(detailVm.DerateCommand.CanExecute("70"));
        Assert.False(detailVm.DerateCommand.CanExecute("100"));
        Assert.Equal(ActionButtonLifecycleState.IDLE, detailVm.Derate70ActionState);
        Assert.Equal(ActionButtonLifecycleState.IDLE, detailVm.Derate100ActionState);
        Assert.False(detailVm.ParkCommand.CanExecute(null));
        Assert.Equal(ActionButtonLifecycleState.IDLE, detailVm.ParkActionState);
        Assert.True(detailVm.EngageLotoCommand.CanExecute(null)); // Active LOTO ON choice stays enabled (no-op)
        Assert.Equal(ActionButtonLifecycleState.LOTO_SELECTED, detailVm.EngageLotoActionState);
        Assert.True(detailVm.RemoveLotoCommand.CanExecute(null));
        Assert.Equal(ActionButtonLifecycleState.IDLE, detailVm.RemoveLotoActionState);
        Assert.False(detailVm.RestartCommand.CanExecute(null));
        Assert.Equal(ActionButtonLifecycleState.IDLE, detailVm.RestartActionState);
        Assert.False(detailVm.RebootPlcCommand.CanExecute(null));
        Assert.False(detailVm.UnitEmergencyStopCommand.CanExecute(null));
        Assert.Contains("LOTO", detailVm.UnitEmergencyStopToolTip);

        // 2. ScadaMainViewModel PLANT EMERGENCY (BL-076): dispatches PLANT_EMERGENCY_STOP to PLANT_BESS_GRID,
        //    preserves LOTO-locked units, enforces 30-min safety hold, and transitions to RESET EMERGENCY SYSTEM.
        using var mainVm = new ScadaMainViewModel(session);
        Assert.True(mainVm.PlantEmergencyStopCommand.CanExecute(null));
        Assert.Equal("PLANT EMERGENCY", mainVm.PlantEmergencyButtonLabel);

        FleetSupervisoryConfirmRequest? plantConfirm = null;
        mainVm.ConfirmFleetEmergencyStop = req =>
        {
            plantConfirm = req;
            return true;
        };
        mainVm.PlantEmergencyStopCommand.Execute(null);
        Assert.NotNull(plantConfirm);
        Assert.Equal("CONFIRM PLANT EMERGENCY SHUTDOWN", plantConfirm!.DialogTitle);
        Assert.True(plantConfirm.IsHighRisk);
        Assert.Equal(1, plantConfirm.AffectedCount);
        Assert.Equal(1, plantConfirm.SkippedCount);
        Assert.Contains("Plant-Wide Safety Inspection", plantConfirm.ImpactSummary, StringComparison.OrdinalIgnoreCase);

        var estopCmd = Assert.Single(session.SubmittedCommands);
        Assert.Equal(CommandType.PLANT_EMERGENCY_STOP, estopCmd.CommandType);
        Assert.Equal(EngineId.PLANT_BESS_GRID, estopCmd.TargetEngine);
        Assert.Equal("ISOLATING PLANT...", mainVm.PlantEmergencyButtonLabel);
        Assert.Equal(System.Windows.Visibility.Visible, mainVm.PlantEmergencyBannerVisibility);
        Assert.False(mainVm.PlantEmergencyStopCommand.CanExecute(null));

        // 3. During Step 8 awaiting safety inspection, reset remains locked; once inspection passes, button becomes RESET EMERGENCY SYSTEM.
        var holdingSnap = CreateSnapshot(
            turbines:
            [
                MakeUnit("TUR-001", state: TurbineOperationalState.PITCH_TO_FEATHER, breakerClosed: false, parked: true),
                MakeUnit("TUR-002", state: TurbineOperationalState.LOTO_MAINTENANCE, breakerClosed: false, parked: true, loto: true)
            ],
            tick: 15);
        holdingSnap = holdingSnap with
        {
            PlantBessGrid = holdingSnap.PlantBessGrid with
            {
                PlantEmergencyActive = true,
                PlantEmergencyInitiatedTick = 1,
                PlantEmergencyPhase = PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION,
                PlantSafetyInspectionPassed = false
            }
        };
        session.CurrentSnapshot = holdingSnap;
        mainVm.ApplySnapshot(holdingSnap);
        Assert.False(mainVm.PlantEmergencyStopCommand.CanExecute(null));
        Assert.Equal("INSPECTION REQUIRED", mainVm.PlantEmergencyButtonLabel);
        Assert.Contains("Safety Inspection", mainVm.PlantEmergencyStopToolTip, StringComparison.OrdinalIgnoreCase);

        var resetReadySnap = holdingSnap with
        {
            Tick = 95,
            PlantBessGrid = holdingSnap.PlantBessGrid with
            {
                PlantEmergencyActive = true,
                PlantEmergencyPhase = PlantEmergencyPhase.STEP_8_READY_FOR_RESET,
                PlantSafetyInspectionPassed = true
            }
        };
        session.CurrentSnapshot = resetReadySnap;
        mainVm.ApplySnapshot(resetReadySnap);
        Assert.True(mainVm.PlantEmergencyStopCommand.CanExecute(null));
        Assert.Equal("SYS ARM", mainVm.PlantEmergencyButtonLabel);

        mainVm.PlantEmergencyStopCommand.Execute(null);
        Assert.Equal(2, session.SubmittedCommands.Count);
        Assert.Equal(CommandType.RESET_PLANT_EMERGENCY, session.SubmittedCommands[1].CommandType);
        Assert.Equal(EngineId.PLANT_BESS_GRID, session.SubmittedCommands[1].TargetEngine);
    }

    [Fact]
    public void UnitSupervisoryButtons_FollowFullUiStyleGuideSelectionAndExecutingAnimationCycle()
    {
        var initialSnap = CreateSnapshot([MakeUnit("TUR-001", state: TurbineOperationalState.NOMINAL, derateCapPct: 100.0)], tick: 10);
        var session = new FakeSessionHost(initialSnap);
        using var vm = new TurbineDetailViewModel(session, "TUR-001");

        // Initial resting state for nominal running unit: Full 100%, Spin-Up / Run, and LOTO OFF CONFIRMED_SELECTED; others IDLE
        Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.Derate100ActionState);
        Assert.Equal(ActionButtonLifecycleState.IDLE, vm.Derate70ActionState);
        Assert.Equal(ActionButtonLifecycleState.IDLE, vm.ParkActionState);
        Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.RestartActionState);
        Assert.Equal(ActionButtonLifecycleState.IDLE, vm.EngageLotoActionState);
        Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.RemoveLotoActionState);
        Assert.Equal(ActionButtonLifecycleState.IDLE, vm.RebootPlcActionState);

        // 1. Derate 70%: immediately enters EXECUTING, then settles into CONFIRMED_SELECTED on confirming snapshot
        vm.DerateCommand.Execute("70");
        Assert.Equal(ActionButtonLifecycleState.EXECUTING, vm.Derate70ActionState);
        Assert.Equal(ActionButtonLifecycleState.IDLE, vm.Derate100ActionState);

        var deratedSnap = CreateSnapshot([MakeUnit("TUR-001", state: TurbineOperationalState.DERATED, derateCapPct: 70.0)], tick: 11);
        session.CurrentSnapshot = deratedSnap;
        vm.ApplySnapshot(deratedSnap);
        Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.Derate70ActionState);
        Assert.Equal(ActionButtonLifecycleState.IDLE, vm.Derate100ActionState);

        // 2. Spin-Down / Park: immediately EXECUTING on click, stays EXECUTING during SPINNING_DOWN_PITCH, settles CONFIRMED_SELECTED when parked
        vm.ParkCommand.Execute(null);
        Assert.Equal(ActionButtonLifecycleState.EXECUTING, vm.ParkActionState);
        Assert.Equal(ActionButtonLifecycleState.IDLE, vm.RestartActionState);

        var spinningDownSnap = CreateSnapshot([MakeUnit("TUR-001", state: TurbineOperationalState.PITCH_TO_FEATHER, derateCapPct: 70.0, transition: TurbineTransitionPhase.SPINNING_DOWN_PITCH)], tick: 12);
        session.CurrentSnapshot = spinningDownSnap;
        vm.ApplySnapshot(spinningDownSnap);
        Assert.Equal(ActionButtonLifecycleState.EXECUTING, vm.ParkActionState);
        Assert.False(vm.ParkCommand.CanExecute(null));

        var parkedSnap = CreateSnapshot([MakeUnit("TUR-001", state: TurbineOperationalState.PITCH_TO_FEATHER, derateCapPct: 70.0, breakerClosed: false, parked: true)], tick: 15);
        session.CurrentSnapshot = parkedSnap;
        vm.ApplySnapshot(parkedSnap);
        Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.ParkActionState);
        Assert.Equal(ActionButtonLifecycleState.IDLE, vm.RestartActionState);
        Assert.Equal(ActionButtonLifecycleState.IDLE, vm.EngageLotoActionState);
        Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.RemoveLotoActionState);
        Assert.True(vm.EngageLotoCommand.CanExecute(null));

        // 3. LOTO ON: immediately EXECUTING on click; when confirmed LOTO-locked, ONLY LOTO ON is LOTO_SELECTED
        vm.EngageLotoCommand.Execute(null);
        Assert.Equal(ActionButtonLifecycleState.EXECUTING, vm.EngageLotoActionState);
        Assert.Equal(ActionButtonLifecycleState.IDLE, vm.RemoveLotoActionState);

        var lotoSnap = CreateSnapshot([MakeUnit("TUR-001", state: TurbineOperationalState.LOTO_MAINTENANCE, derateCapPct: 70.0, breakerClosed: false, parked: true, loto: true)], tick: 16);
        session.CurrentSnapshot = lotoSnap;
        vm.ApplySnapshot(lotoSnap);
        Assert.Equal(ActionButtonLifecycleState.LOTO_SELECTED, vm.EngageLotoActionState);
        Assert.Equal(ActionButtonLifecycleState.IDLE, vm.RemoveLotoActionState);
        Assert.Equal(ActionButtonLifecycleState.IDLE, vm.ParkActionState);
        Assert.False(vm.ParkCommand.CanExecute(null));
        Assert.Equal(ActionButtonLifecycleState.IDLE, vm.Derate70ActionState);
        Assert.True(vm.RemoveLotoCommand.CanExecute(null));

        // 4. LOTO OFF -> EXECUTING -> settles CONFIRMED_SELECTED on LOTO OFF + Spin-Down / Park -> Spin-Up / Run -> EXECUTING -> CONFIRMED_SELECTED
        vm.ConfirmRemoveLoto = _ => true;
        vm.RemoveLotoCommand.Execute(null);
        Assert.Equal(ActionButtonLifecycleState.EXECUTING, vm.RemoveLotoActionState);
        Assert.Equal(ActionButtonLifecycleState.IDLE, vm.EngageLotoActionState);

        session.CurrentSnapshot = parkedSnap with { Tick = 17 };
        vm.ApplySnapshot(session.CurrentSnapshot);
        Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.RemoveLotoActionState);
        Assert.Equal(ActionButtonLifecycleState.IDLE, vm.EngageLotoActionState);
        Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.ParkActionState);
        Assert.True(vm.RestartCommand.CanExecute(null));

        vm.RestartCommand.Execute(null);
        Assert.Equal(ActionButtonLifecycleState.EXECUTING, vm.RestartActionState);
        Assert.Equal(ActionButtonLifecycleState.IDLE, vm.ParkActionState);

        var startingSnap = CreateSnapshot([MakeUnit("TUR-001", state: TurbineOperationalState.PITCH_TO_FEATHER, derateCapPct: 70.0, transition: TurbineTransitionPhase.STARTING_GRID_SYNC)], tick: 18);
        session.CurrentSnapshot = startingSnap;
        vm.ApplySnapshot(startingSnap);
        Assert.Equal(ActionButtonLifecycleState.EXECUTING, vm.RestartActionState);

        // 5. Online settled -> Spin-Up / Run CONFIRMED_SELECTED; Reboot PLC -> EXECUTING -> CONFIRMED_COMPLETE hold (then IDLE after 1.4s)
        var onlineSnap = CreateSnapshot([MakeUnit("TUR-001", state: TurbineOperationalState.NOMINAL, derateCapPct: 70.0)], tick: 20);
        session.CurrentSnapshot = onlineSnap;
        vm.ApplySnapshot(onlineSnap);
        Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.RestartActionState);
        Assert.Equal(ActionButtonLifecycleState.IDLE, vm.ParkActionState);
        Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.RemoveLotoActionState);

        vm.RebootPlcCommand.Execute(null);
        Assert.Equal(ActionButtonLifecycleState.EXECUTING, vm.RebootPlcActionState);

        var rebootingSnap = CreateSnapshot([MakeUnit("TUR-001", state: TurbineOperationalState.FAULT_TRIP, derateCapPct: 70.0, transition: TurbineTransitionPhase.PLC_REBOOTING)], tick: 21);
        session.CurrentSnapshot = rebootingSnap;
        vm.ApplySnapshot(rebootingSnap);
        Assert.Equal(ActionButtonLifecycleState.EXECUTING, vm.RebootPlcActionState);

        var tracker = ((ISimulationSessionHost)session).ActionButtons;
        session.CurrentSnapshot = onlineSnap with { Tick = 23 };
        tracker.ReconcileSnapshot(session.CurrentSnapshot);
        vm.ApplySnapshot(session.CurrentSnapshot);
        Assert.Equal(ActionButtonLifecycleState.CONFIRMED_COMPLETE, vm.RebootPlcActionState);
        Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.RestartActionState);
        tracker.ClearCompletedOneShots();
        vm.ApplySnapshot(session.CurrentSnapshot);
        Assert.Equal(ActionButtonLifecycleState.IDLE, vm.RebootPlcActionState);
    }

    [Fact]
    public void FleetSupervisoryButtons_FollowUiStyleGuideSelectionAndElec402ManualParkRules()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"wp-bl058-style-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            // 1. Uniform 100% fleet including an unparked ELEC-402 unit:
            //    - Full 100% stays enabled & Selected (Teal); clicking it is a clean no-op with 0 confirmations/commands
            //    - PARK includes the ELEC-402 unit; ENGAGE_LOTO skips the unparked ELEC-402 unit!
            var snap = CreateSnapshot(
                turbines:
                [
                    MakeUnit("TUR-001", state: TurbineOperationalState.NOMINAL, derateCapPct: 100.0),
                    MakeUnit("TUR-002", state: TurbineOperationalState.FAULT_TRIP, derateCapPct: 100.0, breakerClosed: false, parked: false, groundFault: true),
                    MakeUnit("TUR-003", state: TurbineOperationalState.PITCH_TO_FEATHER, derateCapPct: 100.0, breakerClosed: false, parked: true)
                ],
                tick: 30);

            var session = new FakeSessionHost(snap);
            var store = new FeatheringProfileStore(Path.Combine(tempDir, "profiles.json"));
            var vm = new GlobalFeatheringViewModel(session, store);

            Assert.True(vm.FleetFull100Command.CanExecute(null));
            Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.FleetFull100ActionState);
            Assert.Equal(ActionButtonLifecycleState.IDLE, vm.FleetDerate70ActionState);
            // Mixed run/park state leaves BOTH Spin-Down / Park and Spin-Up / Run unselected (IDLE); all unlocked leaves LOTO OFF CONFIRMED_SELECTED!
            Assert.Equal(ActionButtonLifecycleState.IDLE, vm.FleetParkActionState);
            Assert.Equal(ActionButtonLifecycleState.IDLE, vm.FleetRestartActionState);
            Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.FleetRemoveLotoActionState);
            Assert.Equal(ActionButtonLifecycleState.IDLE, vm.FleetEngageLotoActionState);

            bool confirmCalled = false;
            vm.ConfirmFleetSupervisoryAction = _ =>
            {
                confirmCalled = true;
                return true;
            };
            vm.FleetFull100Command.Execute(null);
            vm.FleetRemoveLotoCommand.Execute(null);
            Assert.False(confirmCalled);
            Assert.Empty(session.SubmittedCommands);

            // ELEC-402 unparked TUR-002 MUST be eligible for Spin-Down / Park and SKIPPED for LOTO ON!
            var parkPlan = vm.GetFleetPlan(FleetSupervisoryAction.PARK);
            Assert.Equal(["TUR-001", "TUR-002"], parkPlan.EligibleTurbineIds);

            var engageLotoPlan = vm.GetFleetPlan(FleetSupervisoryAction.ENGAGE_LOTO);
            Assert.Equal(["TUR-003"], engageLotoPlan.EligibleTurbineIds);

            // Executing Spin-Down / Park sets FleetParkActionState to EXECUTING immediately
            vm.FleetParkCommand.Execute(null);
            Assert.True(confirmCalled);
            Assert.Equal(ActionButtonLifecycleState.EXECUTING, vm.FleetParkActionState);
            Assert.Equal(2, session.SubmittedCommands.Count);
            Assert.All(session.SubmittedCommands, c => Assert.Equal(CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, c.CommandType));

            // Executing Reboot PLC sets FleetRebootPlcActionState to EXECUTING immediately
            session.SubmittedCommands.Clear();
            vm.FleetRebootPlcCommand.Execute(null);
            Assert.Equal(ActionButtonLifecycleState.EXECUTING, vm.FleetRebootPlcActionState);
            Assert.Equal(3, session.SubmittedCommands.Count);

            // 2. Uniformly running nominal fleet: Full 100%, Spin-Up / Run, and LOTO OFF are CONFIRMED_SELECTED; clicking them is a clean no-op
            var uniformOnlineSnap = CreateSnapshot(
                turbines:
                [
                    MakeUnit("TUR-001", state: TurbineOperationalState.NOMINAL, derateCapPct: 100.0),
                    MakeUnit("TUR-002", state: TurbineOperationalState.NOMINAL, derateCapPct: 100.0)
                ],
                tick: 40);
            session.CurrentSnapshot = uniformOnlineSnap;
            vm.ApplySnapshot(uniformOnlineSnap);
            Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.FleetFull100ActionState);
            Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.FleetRestartActionState);
            Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, vm.FleetRemoveLotoActionState);
            Assert.Equal(ActionButtonLifecycleState.IDLE, vm.FleetParkActionState);
            Assert.Equal(ActionButtonLifecycleState.IDLE, vm.FleetEngageLotoActionState);
            Assert.Equal(ActionButtonLifecycleState.IDLE, vm.FleetRebootPlcActionState);

            // 3. Uniformly LOTO-locked fleet: ONLY LOTO ON is LOTO_SELECTED (inverted physical lockout tag)
            var uniformLotoSnap = CreateSnapshot(
                turbines:
                [
                    MakeUnit("TUR-001", state: TurbineOperationalState.LOTO_MAINTENANCE, breakerClosed: false, parked: true, loto: true),
                    MakeUnit("TUR-002", state: TurbineOperationalState.LOTO_MAINTENANCE, breakerClosed: false, parked: true, loto: true)
                ],
                tick: 45);
            session.CurrentSnapshot = uniformLotoSnap;
            vm.ApplySnapshot(uniformLotoSnap);
            Assert.Equal(ActionButtonLifecycleState.LOTO_SELECTED, vm.FleetEngageLotoActionState);
            Assert.Equal(ActionButtonLifecycleState.IDLE, vm.FleetRemoveLotoActionState);
            Assert.Equal(ActionButtonLifecycleState.IDLE, vm.FleetParkActionState);
            Assert.Equal(ActionButtonLifecycleState.IDLE, vm.FleetRestartActionState);
            Assert.Equal(ActionButtonLifecycleState.IDLE, vm.FleetFull100ActionState);
            Assert.False(vm.FleetParkCommand.CanExecute(null));
            Assert.True(vm.FleetRemoveLotoCommand.CanExecute(null));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }
}
