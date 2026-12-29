using WindPark.Adapters.CommandRouter;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

/// <summary>
/// BL-119 Wave 2: Focused ViewModel command &amp; control tests targeting the highest-uncovered
/// UI ViewModel paths: WorkOrderDetailViewModel, TurbineDetailViewModel.Controls, and ScadaMainViewModel.Commands.
/// </summary>
[Collection("WpfUi")]
public sealed class ConsoleViewModelCommandsAndControlsTests
{
    private sealed class RecordingSessionHost : ISimulationSessionHost
    {
        private readonly SimulationSessionHost _inner;
        private ScadaSnapshot? _overrideSnapshot;

        public RecordingSessionHost(SimulationSessionHost inner) => _inner = inner;

        public List<CommandEnvelope> SubmittedCommands { get; } = new();
        public void SetOverrideSnapshot(ScadaSnapshot? snap) => _overrideSnapshot = snap;

        public string MapTitle => _inner.MapTitle;
        public string MapId => _inner.MapId;
        public string? CustomPlantName => _inner.CustomPlantName;
        public string EffectivePlantName => _inner.EffectivePlantName;
        public bool AutosaveEnabled => _inner.AutosaveEnabled;
        public int AutosaveIntervalHours => _inner.AutosaveIntervalHours;
        public bool AutosaveOnExit => _inner.AutosaveOnExit;
        public string? ActiveSaveSlotId => _inner.ActiveSaveSlotId;
        public bool DebugUiEnabled => _inner.DebugUiEnabled;
        public ScadaSnapshot CurrentSnapshot => _overrideSnapshot ?? _inner.CurrentSnapshot;
        public int SpeedMultiplier => _inner.SpeedMultiplier;
        public bool IsPaused => _inner.IsPaused;

        public event Action<ScadaSnapshot>? SnapshotUpdated { add => _inner.SnapshotUpdated += value; remove => _inner.SnapshotUpdated -= value; }
        public event Action<EventEnvelope>? SpeedAutoResetTo1x { add => _inner.SpeedAutoResetTo1x += value; remove => _inner.SpeedAutoResetTo1x -= value; }
        public event Action? WatchedSensorsChanged { add => _inner.WatchedSensorsChanged += value; remove => _inner.WatchedSensorsChanged -= value; }
        public event Action? UserAlarmRulesChanged { add => _inner.UserAlarmRulesChanged += value; remove => _inner.UserAlarmRulesChanged -= value; }
        public event Action? SilencedSensorAlertsChanged { add => _inner.SilencedSensorAlertsChanged += value; remove => _inner.SilencedSensorAlertsChanged -= value; }
        public event Action<string>? SessionSaved { add => _inner.SessionSaved += value; remove => _inner.SessionSaved -= value; }
        public event Action<string>? PlantNameChanged { add => _inner.PlantNameChanged += value; remove => _inner.PlantNameChanged -= value; }

        public CommandValidationResult SubmitCommand(CommandEnvelope command)
        {
            SubmittedCommands.Add(command);
            return _inner.SubmitCommand(command);
        }

        public bool SaveNow(string? overrideSlotId = null) => true;
        public void SetCustomPlantName(string? customPlantName) => _inner.SetCustomPlantName(customPlantName);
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

    private static RecordingSessionHost CreateSession(out SimulationOrchestrator orchestrator)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.5);
        orchestrator = new SimulationOrchestrator(119801UL, 1, world, [], enforceWallClockWatchdog: false);
        var inner = new SimulationSessionHost(bundle.Map.DisplayName, orchestrator, bundle.Map.MapId);
        return new RecordingSessionHost(inner);
    }

    [Fact]
    public async Task WorkOrderDetailViewModel_HandlesPriorityLeadDaysNotesCancelCommandsLinkingAndMultiPageNavigation()
    {
        await using var session = CreateSession(out var orch);
        await using var _ = orch;

        var master = new WorkOrderRecord(
            WorkOrderId: "WO-M1",
            TargetEntityId: "SITE-WIDE",
            TargetSubsystem: WorkOrderSubsystem.DRIVETRAIN_GEARBOX,
            WorkType: WorkOrderType.PREVENTIVE,
            SchedulingMode: WorkSchedulingMode.SCHEDULED_OFFLINE_WINDOW,
            Status: WorkOrderStatus.SCHEDULED,
            RequiresLoto: false,
            RemainingWorkTicks: 30,
            EstimatedCostUsd: 9000.0,
            Priority: DispatchPriority.SCHEDULE,
            IsMasterWorkOrder: true,
            LinkedChildWorkOrderIds: ["WO-C1"]);

        var child = new WorkOrderRecord(
            WorkOrderId: "WO-C1",
            TargetEntityId: "TUR-001",
            TargetSubsystem: WorkOrderSubsystem.DRIVETRAIN_GEARBOX,
            WorkType: WorkOrderType.CORRECTIVE,
            SchedulingMode: WorkSchedulingMode.SCHEDULED_OFFLINE_WINDOW,
            Status: WorkOrderStatus.SCHEDULED,
            RequiresLoto: true,
            RemainingWorkTicks: 40,
            EstimatedCostUsd: 4500.0,
            Priority: DispatchPriority.SCHEDULE,
            ScheduledLeadDays: 3,
            ParentWorkOrderId: "WO-M1",
            DisplayTitle: "Gearbox Oil Service");

        var standalone = new WorkOrderRecord(
            WorkOrderId: "WO-S2",
            TargetEntityId: "TUR-002",
            TargetSubsystem: WorkOrderSubsystem.CONVERTER_ELECTRICAL,
            WorkType: WorkOrderType.CORRECTIVE,
            SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
            Status: WorkOrderStatus.EN_ROUTE_STAGING,
            RequiresLoto: true,
            RemainingWorkTicks: 25,
            EstimatedCostUsd: 6000.0,
            Priority: DispatchPriority.NORMAL,
            DisplayTitle: "Converter IGBT Inspection");

        var shipment = new PartsShipmentRecord(
            ShipmentId: "SHP-1",
            WorkOrderId: "WO-C1",
            TargetEntityId: "TUR-001",
            ComponentName: "Gearbox Bearing Kit",
            DeliveryTicksRemaining: 120,
            InitialDeliveryTicks: 120,
            Expedited: false,
            ExpediteFeeUsd: 1500.0,
            Arrived: false);

        var snap = session.CurrentSnapshot with
        {
            WorkEmergency = session.CurrentSnapshot.WorkEmergency with
            {
                WorkOrders = [master, child, standalone],
                ActiveWorkOrderCount = 3,
                PartsShipments = [shipment]
            }
        };
        session.SetOverrideSnapshot(snap);

        WpfTestStaRunner.Run(() =>
        {
            var vm = new WorkOrderDetailViewModel(session, "WO-M1");

            // 1. Master ticket starts on page 0 and can navigate to child ticket page 1
            Assert.True(vm.IsMasterOrder);
            Assert.False(vm.CanEditPriority);
            Assert.Contains("CANCEL MASTER", vm.CancelButtonLabel, StringComparison.OrdinalIgnoreCase);
            Assert.True(vm.CanNavigateNextPage);
            vm.NextPageCommand.Execute(null);
            Assert.Equal("WO-C1", vm.WorkOrderId);
            Assert.True(vm.CanNavigatePrevPage);

            // 2. Child ticket supports priority, lead-days adjustment, notes, and shipment expedite
            Assert.True(vm.CanEditPriority);
            vm.AdjustLeadDaysCommand.Execute("2");
            Assert.Equal(5, vm.ScheduledLeadDays);
            vm.SelectPriorityCommand.Execute(nameof(DispatchPriority.EMERGENCY));
            Assert.Equal(DispatchPriority.EMERGENCY, vm.SelectedPriority);
            Assert.Contains("Updated Estimate:", vm.UpdatedCostPreviewDisplay);

            vm.OperatorNotes = "Urgent vibration check";
            Assert.True(vm.HasPendingChanges);

            var priCmd = vm.BuildUpdatePriorityCommand();
            Assert.NotNull(priCmd);
            Assert.Equal(CommandType.UPDATE_WORK_ORDER_PRIORITY, priCmd!.CommandType);
            Assert.Equal(nameof(DispatchPriority.EMERGENCY), priCmd.Payload["dispatchPriority"]);

            var metaCmd = vm.BuildUpdateMetadataCommand();
            Assert.NotNull(metaCmd);
            Assert.Equal(CommandType.UPDATE_WORK_ORDER_METADATA, metaCmd!.CommandType);

            var cancelCmd = vm.BuildCancelCommand();
            Assert.NotNull(cancelCmd);
            Assert.Equal(CommandType.CANCEL_WORK_ORDER, cancelCmd!.CommandType);
            Assert.Contains("Cancel unstarted work order", vm.CancelConfirmationSummary, StringComparison.OrdinalIgnoreCase);

            // 3. Expedite shipment submits EXPEDITE_WORK_ORDER and disables repeat click
            Assert.True(vm.CanExpediteShipment);
            vm.ExpediteShipmentCommand.Execute(null);
            Assert.False(vm.CanExpediteShipment);
            Assert.Contains(session.SubmittedCommands, c => c.CommandType == CommandType.EXPEDITE_WORK_ORDER && c.TargetEntityId == "WO-C1");

            // 4. Linking candidates & adding/removing links
            var candidates = vm.BuildLinkCandidates();
            Assert.Contains(candidates, c => c.WorkOrderId == "WO-S2" && c.CanBeChild);
            Assert.True(vm.TryAddTicketLink(isParentLink: false, "WO-S2", out string? linkErr));
            Assert.Null(linkErr);
            Assert.Contains(session.SubmittedCommands, c => c.CommandType == CommandType.UPDATE_WORK_ORDER_METADATA && c.Payload.ContainsKey("addChildWorkOrderId"));

            // 5. Clicking parent link switches page back to WO-M1
            Assert.True(vm.TryHandleLinkedTicketClick("WO-M1"));
            Assert.Equal("WO-M1", vm.WorkOrderId);
            vm.RemoveLinkedTicketCommand.Execute("WO-C1");
            Assert.Contains(session.SubmittedCommands, c => c.CommandType == CommandType.UPDATE_WORK_ORDER_METADATA && c.Payload.ContainsKey("removeChildWorkOrderId"));
        });
    }

    [Fact]
    public async Task TurbineDetailViewModel_Controls_DispatchesEnvironmentalReactiveComplianceAndCancelConfirmations()
    {
        await using var session = CreateSession(out var orch);
        await using var _ = orch;

        var baseUnit = session.CurrentSnapshot.TurbineFleet.Turbines[0];
        var lotoUnit = baseUnit with
        {
            OperationalState = TurbineOperationalState.LOTO_MAINTENANCE,
            LotoLocked = true,
            ParkedByOperator = true,
            BreakerClosed = false,
            ActivePowerMw = 0.0
        };
        session.SetOverrideSnapshot(session.CurrentSnapshot with
        {
            TurbineFleet = session.CurrentSnapshot.TurbineFleet with
            {
                Turbines = session.CurrentSnapshot.TurbineFleet.Turbines.Select((t, i) => i == 0 ? lotoUnit : t).ToList()
            }
        });

        WpfTestStaRunner.Run(() =>
        {
            var vm = new TurbineDetailViewModel(session, baseUnit.TurbineId);
            try
            {
                // 1. Confirmation cancel guards for LOTO OFF and Unit Emergency Stop
                vm.ConfirmRemoveLoto = _ => false;
                vm.RemoveLotoCommand.Execute(null);
                Assert.Contains("cancelled", vm.DispatchStatus, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(session.SubmittedCommands, c => c.CommandType == CommandType.REMOVE_TURBINE_LOTO);

                vm.ConfirmRemoveLoto = _ => true;
                vm.RemoveLotoCommand.Execute(null);
                Assert.Contains(session.SubmittedCommands, c => c.CommandType == CommandType.REMOVE_TURBINE_LOTO);

                // Under LOTO (and while LOTO OFF transition is pending before snapshot confirms removal),
                // Spin-Up and hardware/actuator controls are locked while Env Overrides stay editable (BL-145).
                Assert.False(vm.CanRestart);
                Assert.False(vm.CanDerate70);
                Assert.False(vm.CanControlBladeHeaters);
                Assert.False(vm.CanControlIntakeDamper);
                Assert.False(vm.CanControlActiveChiller);
                Assert.False(vm.CanSetReactiveOnline);
                Assert.True(vm.CanChangeEnvOverrides);

                // Transition mock snapshot to Parked (LOTO removed) on an active-chiller/heater/STATCOM model so Step 2 exercises all subsystem dispatches.
                var parkedUnit = lotoUnit with
                {
                    ModelId = "direct-drive-6mw",
                    LotoLocked = false,
                    OperationalState = TurbineOperationalState.PITCH_TO_FEATHER
                };
                session.SetOverrideSnapshot(session.CurrentSnapshot with
                {
                    TurbineFleet = session.CurrentSnapshot.TurbineFleet with
                    {
                        Turbines = session.CurrentSnapshot.TurbineFleet.Turbines.Select((t, i) => i == 0 ? parkedUnit : t).ToList()
                    }
                });
                vm.ApplySnapshot(session.CurrentSnapshot);

                // 2. Heater, HVAC, Cooling, Reactive, Environmental Overrides & Compliance dispatches
                vm.SetBladeHeaterModeCommand.Execute(nameof(BladeHeaterMode.MANUAL_ON));
                vm.SetHvacModeCommand.Execute(nameof(HvacRecirculationMode.SMOKE_RECIRC));
                vm.SetHvacCoolingModeCommand.Execute(nameof(HvacCoolingMode.ECO_OFF));
                vm.SetReactiveModeCommand.Execute(nameof(ReactivePowerMode.AUTO_VOLTAGE_Q));
                vm.SetEnvInheritCommand.Execute("false");
                vm.SetNightLowNoiseCommand.Execute("true");
                vm.OrderRoutineComplianceCommand.Execute(null);
                vm.OrderEmergencySafetyCommand.Execute(null);

                Assert.Contains(session.SubmittedCommands, c => c.CommandType == CommandType.SET_TURBINE_BLADE_HEATER_MODE);
                Assert.Contains(session.SubmittedCommands, c => c.CommandType == CommandType.SET_TURBINE_HVAC_MODE);
                Assert.Contains(session.SubmittedCommands, c => c.CommandType == CommandType.SET_TURBINE_HVAC_COOLING_MODE);
                Assert.Contains(session.SubmittedCommands, c => c.CommandType == CommandType.SET_TURBINE_REACTIVE_MODE);
                Assert.Contains(session.SubmittedCommands, c => c.CommandType == CommandType.SET_TURBINE_ENV_OVERRIDES);
                Assert.Equal(2, session.SubmittedCommands.Count(c => c.CommandType == CommandType.CREATE_WORK_ORDER));

                // 3. OpenDispatchDialogRequested hook routes compliance clicks to dialog instead of direct submit
                DispatchPrepopulateRequest? captured = null;
                vm.OpenDispatchDialogRequested = req => captured = req;
                vm.OrderRoutineComplianceCommand.Execute(null);
                Assert.NotNull(captured);
                Assert.Equal("pw-routine-compliance", captured!.TemplateId);
            }
            finally
            {
                vm.Cleanup();
            }
        });
    }

    [Fact]
    public async Task ScadaMainViewModel_Commands_EnforcesPlantEmergencyConfirmCancelAndSysArmReadinessGate()
    {
        await using var session = CreateSession(out var orch);
        await using var _ = orch;

        WpfTestStaRunner.Run(() =>
        {
            using var vm = new ScadaMainViewModel(session);

            // 1. Cancelling Plant Emergency confirmation submits zero commands
            vm.ConfirmFleetEmergencyStop = _ => false;
            vm.PlantEmergencyStopCommand.Execute(null);
            Assert.Contains("cancelled", vm.LastCommandStatus, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(session.SubmittedCommands, c => c.CommandType == CommandType.PLANT_EMERGENCY_STOP);

            // 2. Confirming Plant Emergency submits PLANT_EMERGENCY_STOP with canonical ACTION_BTN tag
            vm.ConfirmFleetEmergencyStop = _ => true;
            vm.PlantEmergencyStopCommand.Execute(null);
            Assert.Contains(session.SubmittedCommands, c =>
                c.CommandType == CommandType.PLANT_EMERGENCY_STOP
                && c.ActionBtnTag == "ACTION_BTN:PLANT:EMERGENCY_STOP");

            // 3. When Plant Emergency is active but safety inspection NOT passed -> SYS ARM stays locked
            var awaitingInspectionSnap = session.CurrentSnapshot with
            {
                PlantBessGrid = session.CurrentSnapshot.PlantBessGrid with
                {
                    PlantEmergencyActive = true,
                    PlantEmergencyPhase = PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION,
                    PlantSafetyInspectionPassed = false
                }
            };
            session.SetOverrideSnapshot(awaitingInspectionSnap);
            vm.PlantEmergencyStopCommand.Execute(null);
            Assert.Contains("locked", vm.LastCommandStatus, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(session.SubmittedCommands, c => c.CommandType == CommandType.RESET_PLANT_EMERGENCY);

            // 4. When STEP_8_READY_FOR_RESET + PlantSafetyInspectionPassed -> submits RESET_PLANT_EMERGENCY
            var readyForResetSnap = awaitingInspectionSnap with
            {
                PlantBessGrid = awaitingInspectionSnap.PlantBessGrid with
                {
                    PlantEmergencyPhase = PlantEmergencyPhase.STEP_8_READY_FOR_RESET,
                    PlantSafetyInspectionPassed = true
                }
            };
            session.SetOverrideSnapshot(readyForResetSnap);
            vm.PlantEmergencyStopCommand.Execute(null);
            Assert.Contains(session.SubmittedCommands, c =>
                c.CommandType == CommandType.RESET_PLANT_EMERGENCY
                && c.ActionBtnTag == "ACTION_BTN:PLANT:SYS_ARM");
        });
    }
}
