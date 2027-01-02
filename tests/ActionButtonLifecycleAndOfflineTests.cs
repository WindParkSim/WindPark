using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using Xunit;

namespace WindPark.Tests;

/// <summary>
/// Focused end-to-end tests for the unified ACTION_BTN lifecycle contract:
/// ScadaActionButtonTracker transitions (pause/resume, indefinite executing hold, mutex supersession,
/// one-shot completion, rejected stop), Unit SYS ARM 5-tick sequence, Offline/Rebooting PLC rule,
/// and switchyard breaker/LOTO rejection receipts.
/// </summary>
public sealed class ActionButtonLifecycleAndOfflineTests
{
    private static ScadaSnapshot CreateEmptySnapshot(long tick, IReadOnlyList<ActiveActuatorRecord>? actuators = null) =>
        new(
            SchemaVersion: "0.2.0",
            Tick: tick,
            WeatherSite: new WeatherSiteState("0.2.0", tick, 9.5, 11.0, 220.0, 1.225, 18.0, 0.0, true, 1.0, new Dictionary<string, TurbineWindSample>()),
            TurbineFleet: new TurbineFleetState("0.2.0", tick, Array.Empty<TurbineUnitState>()),
            PlantBessGrid: new PlantBessGridState("0.2.0", tick, PlantPosture.NORMAL_AUTO_DISPATCH, AuxBusSource.GRID_STATION_SERVICE, BessPcsMode.IDLE, 70.0, 99.0, 0.0, 45.0, 1_000_000.0, 0.0, 0.0),
            WorkEmergency: new WorkEmergencyState("0.2.0", tick, 5.0, 2, 0, 0),
            ActiveAlerts: Array.Empty<EventEnvelope>(),
            ActiveMessages: Array.Empty<EventEnvelope>(),
            MasterHistory: Array.Empty<EventEnvelope>(),
            SystemHealth: Array.Empty<PlayerSystemHealthRecord>(),
            PlantKpis: new PlantKpis(0.0, 100.0, 0.0, 0, 0),
            ActiveActuators: actuators ?? Array.Empty<ActiveActuatorRecord>());

    private static SimulationOrchestrator CreateDefaultOrchestrator(
        ulong seed,
        Func<SimulationWorldState, SimulationWorldState>? mutator = null,
        int simulatedMinutesPerTick = 10)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.5);
        if (mutator is not null)
        {
            world = mutator(world);
        }

        return new SimulationOrchestrator(
            masterSeed: seed,
            simulatedMinutesPerTick: simulatedMinutesPerTick,
            initialState: world,
            engines:
            [
                new WeatherSiteEngine(),
                new TurbineSubsystemsEngine(),
                new PlantBessGridEngine(),
                new WorkFleetEmergencyEngine(),
                new ChaosEngine()
            ]);
    }

    [Fact]
    public void Tracker_PauseAndResume_FlipsQueuedPausedImmediatelyToExecuting()
    {
        using var tracker = new ScadaActionButtonTracker();

        var parkCmd = new CommandEnvelope(
            "cmd-park-1", 10, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, new Dictionary<string, string>());
        tracker.RecordSubmission(parkCmd, isPaused: true);

        Assert.Equal(
            ActionButtonLifecycleState.QUEUED_PAUSED,
            tracker.ResolveState("ACTION_BTN:TURBINE:SPIN_DOWN_PARK", "TUR-001", isConfirmedOnSnapshot: false));

        tracker.SetPaused(false);
        Assert.Equal(
            ActionButtonLifecycleState.EXECUTING,
            tracker.ResolveState("ACTION_BTN:TURBINE:SPIN_DOWN_PARK", "TUR-001", isConfirmedOnSnapshot: false));
    }

    [Fact]
    public void Tracker_IndefiniteExecutingHold_NeverTimesOutWhileEngineReportsExecuting()
    {
        using var tracker = new ScadaActionButtonTracker();
        var parkCmd = new CommandEnvelope(
            "cmd-park-hold", 10, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, new Dictionary<string, string>());
        tracker.RecordSubmission(parkCmd, isPaused: false);

        for (long t = 11; t <= 26; t++)
        {
            var runningActuator = new ActiveActuatorRecord(
                ActionBtnTag: "ACTION_BTN:TURBINE:SPIN_DOWN_PARK",
                CommandType: CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK,
                Kind: ActionButtonKind.STATEFUL,
                TargetEntityId: "TUR-001",
                MutexGroupKey: "TUR-001:RUN_STATE",
                ProgressState: ActuatorProgressState.EXECUTING,
                StartedTick: 11,
                EstimatedTicksRemaining: (int)Math.Max(1, 27 - t));
            tracker.ReconcileSnapshot(CreateEmptySnapshot(t, [runningActuator]));

            Assert.Equal(
                ActionButtonLifecycleState.EXECUTING,
                tracker.ResolveState("ACTION_BTN:TURBINE:SPIN_DOWN_PARK", "TUR-001", isConfirmedOnSnapshot: false));
        }
    }

    [Fact]
    public void Tracker_MutexSupersession_ReplacesPreviousCommandAndSettlesToConfirmedSelected()
    {
        using var tracker = new ScadaActionButtonTracker();
        tracker.RecordSubmission(new CommandEnvelope(
            "cmd-park-m", 10, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, new Dictionary<string, string>()), isPaused: false);

        tracker.RecordSubmission(new CommandEnvelope(
            "cmd-restart-m", 11, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.COMMAND_TURBINE_RESTART, new Dictionary<string, string>()), isPaused: false);

        Assert.Equal(
            ActionButtonLifecycleState.IDLE,
            tracker.ResolveState("ACTION_BTN:TURBINE:SPIN_DOWN_PARK", "TUR-001", isConfirmedOnSnapshot: false));
        Assert.Equal(
            ActionButtonLifecycleState.EXECUTING,
            tracker.ResolveState("ACTION_BTN:TURBINE:SPIN_UP_RUN", "TUR-001", isConfirmedOnSnapshot: false));

        tracker.ReconcileSnapshot(CreateEmptySnapshot(13, [
            new ActiveActuatorRecord(
                "ACTION_BTN:TURBINE:SPIN_UP_RUN", CommandType.COMMAND_TURBINE_RESTART, ActionButtonKind.STATEFUL,
                "TUR-001", "TUR-001:RUN_STATE", ActuatorProgressState.COMPLETED, 12, 13)
        ]));

        Assert.Equal(
            ActionButtonLifecycleState.CONFIRMED_SELECTED,
            tracker.ResolveState("ACTION_BTN:TURBINE:SPIN_UP_RUN", "TUR-001", isConfirmedOnSnapshot: true));
    }

    [Fact]
    public void Tracker_OneShotCompletionAndRejectedReceipt_TransitionCleanly()
    {
        using var tracker = new ScadaActionButtonTracker();

        // One-Shot (Reboot PLC): EXECUTING -> COMPLETED enters CONFIRMED_COMPLETE
        tracker.RecordSubmission(new CommandEnvelope(
            "cmd-reboot-1", 28, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.REBOOT_TURBINE_CONTROLLER, new Dictionary<string, string>()), isPaused: false);
        Assert.Equal(
            ActionButtonLifecycleState.EXECUTING,
            tracker.ResolveState("ACTION_BTN:TURBINE:REBOOT_PLC", "TUR-001", isConfirmedOnSnapshot: false));

        tracker.ReconcileSnapshot(CreateEmptySnapshot(31, [
            new ActiveActuatorRecord(
                "ACTION_BTN:TURBINE:REBOOT_PLC", CommandType.REBOOT_TURBINE_CONTROLLER, ActionButtonKind.ONE_SHOT,
                "TUR-001", "TUR-001:REBOOT_PLC", ActuatorProgressState.COMPLETED, 29, 31)
        ]));
        Assert.Equal(
            ActionButtonLifecycleState.CONFIRMED_COMPLETE,
            tracker.ResolveState("ACTION_BTN:TURBINE:REBOOT_PLC", "TUR-001", isConfirmedOnSnapshot: false));

        // REJECTED receipt stops pulse immediately and holds quiet 1.0s dim-amber REJECTED outline (Rev 7)
        tracker.RecordSubmission(new CommandEnvelope(
            "cmd-derate-1", 31, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.SET_TURBINE_DERATE_CAP, new Dictionary<string, string> { ["derateCapPct"] = "70" }), isPaused: false);
        tracker.ReconcileSnapshot(CreateEmptySnapshot(32, [
            new ActiveActuatorRecord(
                "ACTION_BTN:TURBINE:DERATE:70", CommandType.SET_TURBINE_DERATE_CAP, ActionButtonKind.STATEFUL,
                "TUR-001", "TUR-001:DERATE", ActuatorProgressState.REJECTED, 32, 32)
        ]));
        Assert.Equal(
            ActionButtonLifecycleState.REJECTED,
            tracker.ResolveState("ACTION_BTN:TURBINE:DERATE:70", "TUR-001", isConfirmedOnSnapshot: false));
    }

    [Fact]
    public async Task OfflinePlcReboot_AbortsInProgressSpinDown_AndRejectsNewCommandsWithScadaAlarmAndReceipt()
    {
        await using var orch = CreateDefaultOrchestrator(77401UL, simulatedMinutesPerTick: 1);
        await orch.StepTickAsync();

        // 1. Start Spin-Down / Park on TUR-001
        orch.EnqueueCommand(new CommandEnvelope(
            "park-t1", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, new Dictionary<string, string>()));
        var rPark = await orch.StepTickAsync();
        Assert.True(orch.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001").TransitionPhase is TurbineTransitionPhase.SPINNING_DOWN_PITCH or TurbineTransitionPhase.SPINNING_DOWN_BREAKER);

        var snapPark = ScadaSnapshotProjector.Project(orch.CurrentState, Array.Empty<EventEnvelope>(), Array.Empty<SubsystemSupervisionRecord>(), rawTickEvents: rPark.EmittedEvents);
        Assert.Contains(snapPark.ActiveActuators!, a =>
            a.ActionBtnTag == "ACTION_BTN:TURBINE:SPIN_DOWN_PARK" && a.TargetEntityId == "TUR-001" && a.ProgressState == ActuatorProgressState.EXECUTING);

        // 2a. Player-issued PLC reboot while healthy PLC is actively spinning down must be rejected (BL-145 transition lockout).
        orch.EnqueueCommand(new CommandEnvelope(
            "reboot-t1-blocked", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.REBOOT_TURBINE_CONTROLLER, new Dictionary<string, string>()));
        var rRebootBlocked = await orch.StepTickAsync();
        Assert.True(orch.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001").TransitionPhase is TurbineTransitionPhase.SPINNING_DOWN_PITCH or TurbineTransitionPhase.SPINNING_DOWN_BREAKER or TurbineTransitionPhase.SPINNING_DOWN_BRAKE);
        Assert.Contains(rRebootBlocked.EmittedEvents, e =>
            e.EventType == "ACTUATOR_RECEIPT"
            && e.EventId.Contains("REBOOT_TURBINE_CONTROLLER-REJECTED", StringComparison.OrdinalIgnoreCase));

        // 2b. Forced PLC reboot (DEBUG_TOOLS) aborts in-progress spin-down with REJECTED receipt + PLC-402 alarm
        orch.EnqueueCommand(new CommandEnvelope(
            "reboot-t1", orch.CurrentState.Tick, CommandIssuer.DEBUG_TOOLS, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.REBOOT_TURBINE_CONTROLLER, new Dictionary<string, string>()));
        var rReboot = await orch.StepTickAsync();
        Assert.Equal(TurbineTransitionPhase.PLC_REBOOTING, orch.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001").TransitionPhase);
        Assert.Contains(rReboot.EmittedEvents, e => e.AlarmCode == "PLC-402" && e.TargetEntityId == "TUR-001");
        var snapReboot = ScadaSnapshotProjector.Project(orch.CurrentState, Array.Empty<EventEnvelope>(), Array.Empty<SubsystemSupervisionRecord>(), rawTickEvents: rReboot.EmittedEvents);
        Assert.Contains(snapReboot.ActiveActuators!, a =>
            a.ActionBtnTag == "ACTION_BTN:TURBINE:SPIN_DOWN_PARK" && a.TargetEntityId == "TUR-001" && a.ProgressState == ActuatorProgressState.REJECTED);

        // 3. New command while PLC_REBOOTING rejects with PLC-402 + REJECTED receipt
        orch.EnqueueCommand(new CommandEnvelope(
            "derate-while-offline", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.SET_TURBINE_DERATE_CAP, new Dictionary<string, string> { ["derateCapPct"] = "70" }));
        var rOfflineCmd = await orch.StepTickAsync();
        Assert.Contains(rOfflineCmd.EmittedEvents, e => e.AlarmCode == "PLC-402" && e.TargetEntityId == "TUR-001");
        var snapOffline = ScadaSnapshotProjector.Project(orch.CurrentState, Array.Empty<EventEnvelope>(), Array.Empty<SubsystemSupervisionRecord>(), rawTickEvents: rOfflineCmd.EmittedEvents);
        Assert.Contains(snapOffline.ActiveActuators!, a =>
            a.ActionBtnTag == "ACTION_BTN:TURBINE:DERATE:70" && a.TargetEntityId == "TUR-001" && a.ProgressState == ActuatorProgressState.REJECTED);

        // 4. PLC reboot completes cleanly with COMPLETED receipt
        bool sawRebootComplete = snapOffline.ActiveActuators!.Any(a =>
            a.ActionBtnTag == "ACTION_BTN:TURBINE:REBOOT_PLC" && a.TargetEntityId == "TUR-001" && a.ProgressState == ActuatorProgressState.COMPLETED);
        for (int i = 0; i < 6 && !sawRebootComplete; i++)
        {
            var rNext = await orch.StepTickAsync();
            var snapNext = ScadaSnapshotProjector.Project(orch.CurrentState, Array.Empty<EventEnvelope>(), Array.Empty<SubsystemSupervisionRecord>(), rawTickEvents: rNext.EmittedEvents);
            sawRebootComplete = snapNext.ActiveActuators!.Any(a =>
                a.ActionBtnTag == "ACTION_BTN:TURBINE:REBOOT_PLC" && a.TargetEntityId == "TUR-001" && a.ProgressState == ActuatorProgressState.COMPLETED);
        }
        Assert.True(sawRebootComplete, "Expected ACTUATOR_RECEIPT COMPLETED when TUR-001 PLC reboot completes.");
    }

    [Fact]
    public async Task UnitEmergencyStop_Requires5TickArmTurbineEmergencyAndEmitsCompletedReceipt()
    {
        await using var orch = CreateDefaultOrchestrator(77402UL, world =>
        {
            var t1Ready = world.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001") with
            {
                OperationalState = TurbineOperationalState.LOTO_MAINTENANCE,
                LotoLocked = true,
                BreakerClosed = false,
                ParkedByOperator = true,
                ActivePowerMw = 0.0,
                EmergencyStopLockout = true,
                EmergencyInspectionCompleted = true,
                EmergencyRepairCompleted = true
            };
            return world with
            {
                TurbineFleet = world.TurbineFleet with
                {
                    Turbines = world.TurbineFleet.Turbines.Select(t => t.TurbineId == "TUR-001" ? t1Ready : t).ToList()
                }
            };
        });

        orch.EnqueueCommand(new CommandEnvelope(
            "arm-t1", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.ARM_TURBINE_EMERGENCY, new Dictionary<string, string>()));
        var r1 = await orch.StepTickAsync();

        var t1Arming = orch.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
        Assert.Equal(TurbineTransitionPhase.EMERGENCY_SYS_ARMING, t1Arming.TransitionPhase);
        Assert.True(t1Arming.EmergencyStopLockout);
        Assert.True(t1Arming.TransitionTicksRemaining >= 4);

        var snap1 = ScadaSnapshotProjector.Project(orch.CurrentState, Array.Empty<EventEnvelope>(), Array.Empty<SubsystemSupervisionRecord>(), rawTickEvents: r1.EmittedEvents);
        Assert.Contains(snap1.ActiveActuators!, a =>
            a.ActionBtnTag == "ACTION_BTN:TURBINE:UNIT_SYS_ARM" && a.TargetEntityId == "TUR-001" && a.ProgressState == ActuatorProgressState.EXECUTING);

        var allEvents = r1.EmittedEvents.ToList();
        bool sawCompletedReceipt = false;
        for (int i = 0; i < 6; i++)
        {
            var rNext = await orch.StepTickAsync();
            allEvents.AddRange(rNext.EmittedEvents);
            var snapNext = ScadaSnapshotProjector.Project(orch.CurrentState, Array.Empty<EventEnvelope>(), Array.Empty<SubsystemSupervisionRecord>(), rawTickEvents: rNext.EmittedEvents);
            if (snapNext.ActiveActuators!.Any(a =>
                a.ActionBtnTag == "ACTION_BTN:TURBINE:UNIT_SYS_ARM" && a.TargetEntityId == "TUR-001" && a.ProgressState == ActuatorProgressState.COMPLETED))
            {
                sawCompletedReceipt = true;
            }
        }

        var t1Armed = orch.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
        Assert.False(t1Armed.EmergencyStopLockout);
        Assert.Equal(TurbineTransitionPhase.NONE, t1Armed.TransitionPhase);
        Assert.True(sawCompletedReceipt);
        Assert.Contains(allEvents, e => e.AlarmCode == "MAINT-105" && e.TargetEntityId == "TUR-001");
    }

    [Fact]
    public async Task PlantEmergency_RejectsSwitchyardBreakerCloseWithReceipt_WhilePermittingLotoAndBackupDiesel()
    {
        await using var orch = CreateDefaultOrchestrator(77405UL, world =>
        {
            var isolatedAssets = (world.PlantBessGrid.ElectricalAssets ?? DispatchPricingPolicy.CreateDefaultElectricalAssets())
                .Select(a => a with { BreakerClosed = string.Equals(a.AssetId, "GEN-001", StringComparison.OrdinalIgnoreCase), LotoLocked = false, Faulted = false, FireActive = false, EmergencyLockout = false })
                .ToList();
            return world with
            {
                PlantBessGrid = world.PlantBessGrid with
                {
                    PlantEmergencyActive = true,
                    PlantEmergencyPhase = PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION,
                    PlantSafetyInspectionPassed = false,
                    ElectricalAssets = isolatedAssets
                }
            };
        });

        using var tracker = new ScadaActionButtonTracker();
        var closeSubCmd = new CommandEnvelope(
            "close-sub-emerg", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.RESTORE_ELECTRICAL_ASSET, new Dictionary<string, string>());
        tracker.RecordSubmission(closeSubCmd, isPaused: false);

        orch.EnqueueCommand(closeSubCmd);
        var rEmerg = await orch.StepTickAsync();
        Assert.Contains(rEmerg.EmittedEvents, e => e.AlarmCode == "EMERG-203" && e.TargetEntityId == "SUB-001");
        var snapEmerg = ScadaSnapshotProjector.Project(orch.CurrentState, Array.Empty<EventEnvelope>(), Array.Empty<SubsystemSupervisionRecord>(), rawTickEvents: rEmerg.EmittedEvents);
        Assert.Contains(snapEmerg.ActiveActuators!, a =>
            a.ActionBtnTag == "ACTION_BTN:SWITCHYARD:BREAKER:CLOSE" && a.TargetEntityId == "SUB-001" && a.ProgressState == ActuatorProgressState.REJECTED);

        tracker.ReconcileSnapshot(snapEmerg);
        Assert.Equal(ActionButtonLifecycleState.REJECTED, tracker.ResolveState("ACTION_BTN:SWITCHYARD:BREAKER:CLOSE", "SUB-001", isConfirmedOnSnapshot: false));

        // LOTO on isolated asset + Backup Diesel remain allowed during Plant Emergency
        orch.EnqueueCommand(new CommandEnvelope(
            "loto-fdr1-emerg", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "FDR-001",
            CommandType.ENGAGE_ELECTRICAL_LOTO, new Dictionary<string, string>()));
        orch.EnqueueCommand(new CommandEnvelope(
            "aux-diesel-emerg", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.SET_AUX_BLACK_START_SOURCE, new Dictionary<string, string> { ["source"] = nameof(AuxBusSource.BACKUP_DIESEL_GENERATOR) }));
        var rAllowed = await orch.StepTickAsync();
        Assert.True(orch.CurrentState.PlantBessGrid.ElectricalAssets!.Single(a => a.AssetId == "FDR-001").LotoLocked);
        Assert.True(orch.CurrentState.PlantBessGrid.DieselSpoolUpTicksRemaining > 0
            || orch.CurrentState.PlantBessGrid.AuxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR);
        Assert.Contains(rAllowed.EmittedEvents, e => e.Channel == EventChannel.NOTICE && e.EventType == "ELECTRICAL_LOTO_ENGAGED" && e.TargetEntityId == "FDR-001");
    }

    [Fact]
    public async Task SwitchyardBreakerAndLotoPreconditions_EmitRejectedReceiptsForLotoFaultAndClosedBreaker()
    {
        await using var orch = CreateDefaultOrchestrator(77406UL, world =>
        {
            var assets = (world.PlantBessGrid.ElectricalAssets ?? DispatchPricingPolicy.CreateDefaultElectricalAssets())
                .Select(a => a.AssetId switch
                {
                    "FDR-001" => a with { BreakerClosed = false, LotoLocked = true, Faulted = false },
                    "FDR-002" => a with { BreakerClosed = true, LotoLocked = false, Faulted = false },
                    "BES-001" => a with { BreakerClosed = false, LotoLocked = false, Faulted = true },
                    _ => a
                })
                .ToList();
            return world with
            {
                PlantBessGrid = world.PlantBessGrid with
                {
                    PlantEmergencyActive = false,
                    PlantEmergencyPhase = PlantEmergencyPhase.NONE,
                    PlantSafetyInspectionPassed = true,
                    ElectricalAssets = assets
                }
            };
        });

        orch.EnqueueCommand(new CommandEnvelope("close-loto-fdr1", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "FDR-001", CommandType.RESTORE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        orch.EnqueueCommand(new CommandEnvelope("close-fault-bes1", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001", CommandType.RESTORE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        orch.EnqueueCommand(new CommandEnvelope("loto-closed-fdr2", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "FDR-002", CommandType.ENGAGE_ELECTRICAL_LOTO, new Dictionary<string, string>()));

        var rRej = await orch.StepTickAsync();
        Assert.Contains(rRej.EmittedEvents, e => e.AlarmCode == "LOTO-203" && e.TargetEntityId == "FDR-001");
        Assert.Contains(rRej.EmittedEvents, e => e.AlarmCode == "ELEC-204" && e.TargetEntityId == "BES-001");
        Assert.Contains(rRej.EmittedEvents, e => e.AlarmCode == "LOTO-202" && e.TargetEntityId == "FDR-002");

        var snapRej = ScadaSnapshotProjector.Project(orch.CurrentState, Array.Empty<EventEnvelope>(), Array.Empty<SubsystemSupervisionRecord>(), rawTickEvents: rRej.EmittedEvents);
        Assert.Contains(snapRej.ActiveActuators!, a => a.MutexGroupKey == "FDR-001:BREAKER" && a.ProgressState == ActuatorProgressState.REJECTED);
        Assert.Contains(snapRej.ActiveActuators!, a => a.MutexGroupKey == "BES-001:BREAKER" && a.ProgressState == ActuatorProgressState.REJECTED);
        Assert.Contains(snapRej.ActiveActuators!, a => a.MutexGroupKey == "FDR-002:ELEC_LOTO" && a.ProgressState == ActuatorProgressState.REJECTED);
    }

    [Fact]
    public async Task SubmitCommand_WithStaleIssuedAtTick_AndRealEngines_KeepsOrderQueuedUntilNextTickExecution()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nevada-mojave-desert");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 8.0);
        var orch = new SimulationOrchestrator(
            masterSeed: 910200UL,
            simulatedMinutesPerTick: 1,
            initialState: world,
            engines:
            [
                new WeatherSiteEngine(),
                new TurbineSubsystemsEngine(),
                new PlantBessGridEngine(),
                new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
                new ChaosEngine()
            ],
            enforceWallClockWatchdog: false);

        await using var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);
        session.SetPaused(false);
        await session.StepOnceAsync();
        await session.StepOnceAsync();
        await session.StepOnceAsync();
        Assert.Equal(3, session.CurrentSnapshot.Tick);

        // Submit BUILD_UPS_001 with a deliberately stale IssuedAtTick = 0 (simulating dialog opened earlier).
        var upsCmd = new CommandEnvelope(
            CommandId: "stale-ups-order-1",
            IssuedAtTick: 0,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "UPS-001",
            CommandType: CommandType.ORDER_PLANT_UPGRADE,
            Payload: new Dictionary<string, string> { ["upgradeId"] = "BUILD_UPS_001" });

        var res = session.SubmitCommand(upsCmd);
        Assert.True(res.IsValid);

        // Reconciling at Tick 3 must NOT evict the pending order before Tick 4 executes it.
        session.ActionButtons.ReconcileSnapshot(session.CurrentSnapshot);
        Assert.True(session.ActionButtons.TryGetPendingByMutex("PLANT:ORDER_UPGRADE:BUILD_UPS_001", out var pending));
        Assert.Equal(ActionButtonLifecycleState.EXECUTING, pending!.State);

        // Submitting BUILD_ATS_001 with a stale tick too verifies both orders execute cleanly together.
        var atsCmd = new CommandEnvelope(
            CommandId: "stale-ats-order-1",
            IssuedAtTick: 0,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "ATS-001",
            CommandType: CommandType.ORDER_PLANT_UPGRADE,
            Payload: new Dictionary<string, string> { ["upgradeId"] = "BUILD_ATS_001" });
        Assert.True(session.SubmitCommand(atsCmd).IsValid);

        // Tick 4 executes real WorkFleetEmergencyEngine + PlantBessGridEngine and creates both projects + work orders.
        var afterTick4 = await session.StepOnceAsync();
        Assert.Equal(4, afterTick4.Tick);
        Assert.Contains(afterTick4.WorkEmergency.SafeActivePlantUpgrades, p =>
            p.UpgradeId == "BUILD_UPS_001" && p.ProjectId == "UPGRD-BLD-UPS");
        Assert.Contains(afterTick4.WorkEmergency.SafeActivePlantUpgrades, p =>
            p.UpgradeId == "BUILD_ATS_001" && p.ProjectId == "UPGRD-BLD-ATS");
        Assert.Contains(afterTick4.WorkEmergency.WorkOrders!, w => w.WorkOrderId == "UPGRD-BLD-UPS");
        Assert.Contains(afterTick4.WorkEmergency.WorkOrders!, w => w.WorkOrderId == "UPGRD-BLD-ATS");
        Assert.False(session.ActionButtons.TryGetPendingByMutex("PLANT:ORDER_UPGRADE:BUILD_UPS_001", out _));
        Assert.False(session.ActionButtons.TryGetPendingByMutex("PLANT:ORDER_UPGRADE:BUILD_ATS_001", out _));
    }
}
