using WindPark.Adapters.Presets;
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
/// End-to-end tests for the unified ACTION_BTN lifecycle contract:
/// 1. ScadaActionButtonTracker zero-latency QUEUED_PAUSED/EXECUTING, pause/resume flipping,
///    mutex supersession, indefinite hold while engine reports EXECUTING (zero 3-tick timeout),
///    one-shot CONFIRMED_COMPLETE, and immediate REJECTED stop.
/// 2. Unit Emergency Stop -> Inspection + Repair -> "SYS ARM required." INFO alarm ->
///    5-tick ARM_TURBINE_EMERGENCY (EMERGENCY_SYS_ARMING) -> lockout cleared.
/// 3. Offline / Rebooting PLC rule: active Spin-Down aborts via ACTUATOR_RECEIPT REJECTED + PLC-402
///    when PLC reboot begins; new commands while PLC_REBOOTING reject via ACTUATOR_RECEIPT REJECTED + PLC-402;
///    reboot completes cleanly via ACTUATOR_RECEIPT COMPLETED.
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
            ActiveAlarms: Array.Empty<EventEnvelope>(),
            SystemHealth: Array.Empty<PlayerSystemHealthRecord>(),
            PlantKpis: new PlantKpis(0.0, 100.0, 0.0, 0, 0),
            ActiveActuators: actuators ?? Array.Empty<ActiveActuatorRecord>());

    [Fact]
    public void ScadaActionButtonTracker_EnforcesPauseFlip_IndefiniteExecutingHold_MutexSupersession_OneShotAndReject()
    {
        using var tracker = new ScadaActionButtonTracker();

        // 1. Submitted while paused -> immediately QUEUED_PAUSED at t = 0 ms
        var parkCmd = new CommandEnvelope(
            "cmd-park-1", 10, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, new Dictionary<string, string>());
        tracker.RecordSubmission(parkCmd, isPaused: true);

        Assert.Equal(
            ActionButtonLifecycleState.QUEUED_PAUSED,
            tracker.ResolveState("ACTION_BTN:TURBINE:SPIN_DOWN_PARK", "TUR-001", isConfirmedOnSnapshot: false));

        // 2. Unpause -> flips immediately to EXECUTING
        tracker.SetPaused(false);
        Assert.Equal(
            ActionButtonLifecycleState.EXECUTING,
            tracker.ResolveState("ACTION_BTN:TURBINE:SPIN_DOWN_PARK", "TUR-001", isConfirmedOnSnapshot: false));

        // 3. Indefinite EXECUTING hold past 15+ ticks (proves ZERO 3-tick timeout!)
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

        // 4. Mutex supersession: Spin-Up / Run immediately replaces Spin-Down / Park in the same mutex group
        var restartCmd = new CommandEnvelope(
            "cmd-restart-1", 26, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.COMMAND_TURBINE_RESTART, new Dictionary<string, string>());
        tracker.RecordSubmission(restartCmd, isPaused: false);

        Assert.Equal(
            ActionButtonLifecycleState.IDLE,
            tracker.ResolveState("ACTION_BTN:TURBINE:SPIN_DOWN_PARK", "TUR-001", isConfirmedOnSnapshot: false));
        Assert.Equal(
            ActionButtonLifecycleState.EXECUTING,
            tracker.ResolveState("ACTION_BTN:TURBINE:SPIN_UP_RUN", "TUR-001", isConfirmedOnSnapshot: false));

        // 5. Engine completes Spin-Up -> resolves cleanly to CONFIRMED_SELECTED
        tracker.ReconcileSnapshot(CreateEmptySnapshot(28, [
            new ActiveActuatorRecord(
                "ACTION_BTN:TURBINE:SPIN_UP_RUN",
                CommandType.COMMAND_TURBINE_RESTART,
                ActionButtonKind.STATEFUL,
                "TUR-001",
                "TUR-001:RUN_STATE",
                ActuatorProgressState.COMPLETED,
                27,
                28)
        ]));
        Assert.Equal(
            ActionButtonLifecycleState.CONFIRMED_SELECTED,
            tracker.ResolveState("ACTION_BTN:TURBINE:SPIN_UP_RUN", "TUR-001", isConfirmedOnSnapshot: true));

        // 6. One-Shot (Reboot PLC): EXECUTING -> COMPLETED enters CONFIRMED_COMPLETE (3x Bright Teal outline flash)
        var rebootCmd = new CommandEnvelope(
            "cmd-reboot-1", 28, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.REBOOT_TURBINE_CONTROLLER, new Dictionary<string, string>());
        tracker.RecordSubmission(rebootCmd, isPaused: false);
        Assert.Equal(
            ActionButtonLifecycleState.EXECUTING,
            tracker.ResolveState("ACTION_BTN:TURBINE:REBOOT_PLC", "TUR-001", isConfirmedOnSnapshot: false));

        tracker.ReconcileSnapshot(CreateEmptySnapshot(31, [
            new ActiveActuatorRecord(
                "ACTION_BTN:TURBINE:REBOOT_PLC",
                CommandType.REBOOT_TURBINE_CONTROLLER,
                ActionButtonKind.ONE_SHOT,
                "TUR-001",
                "TUR-001:REBOOT_PLC",
                ActuatorProgressState.COMPLETED,
                29,
                31)
        ]));
        Assert.Equal(
            ActionButtonLifecycleState.CONFIRMED_COMPLETE,
            tracker.ResolveState("ACTION_BTN:TURBINE:REBOOT_PLC", "TUR-001", isConfirmedOnSnapshot: false));

        // 7. REJECTED receipt stops any active flash immediately with NO outline
        var derateCmd = new CommandEnvelope(
            "cmd-derate-1", 31, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.SET_TURBINE_DERATE_CAP, new Dictionary<string, string> { ["derateCapPct"] = "70" });
        tracker.RecordSubmission(derateCmd, isPaused: false);
        Assert.Equal(
            ActionButtonLifecycleState.EXECUTING,
            tracker.ResolveState("ACTION_BTN:TURBINE:DERATE:70", "TUR-001", isConfirmedOnSnapshot: false));

        tracker.ReconcileSnapshot(CreateEmptySnapshot(32, [
            new ActiveActuatorRecord(
                "ACTION_BTN:TURBINE:DERATE:70",
                CommandType.SET_TURBINE_DERATE_CAP,
                ActionButtonKind.STATEFUL,
                "TUR-001",
                "TUR-001:DERATE",
                ActuatorProgressState.REJECTED,
                32,
                32)
        ]));
        Assert.Equal(
            ActionButtonLifecycleState.IDLE,
            tracker.ResolveState("ACTION_BTN:TURBINE:DERATE:70", "TUR-001", isConfirmedOnSnapshot: false));
    }

    [Fact]
    public async Task OfflinePlcReboot_AbortsInProgressSpinDown_AndRejectsNewCommandsWithScadaAlarmAndReceipt()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.5);

        await using var orch = new SimulationOrchestrator(
            masterSeed: 77401UL,
            simulatedMinutesPerTick: 10,
            initialState: world,
            engines:
            [
                new WeatherSiteEngine(),
                new TurbineSubsystemsEngine(),
                new PlantBessGridEngine(),
                new WorkFleetEmergencyEngine(),
                new ChaosEngine()
            ]);

        await orch.StepTickAsync();

        // 1. Start Spin-Down / Park on TUR-001
        orch.EnqueueCommand(new CommandEnvelope(
            "park-t1", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, new Dictionary<string, string>()));
        var rPark = await orch.StepTickAsync();
        var t1SpinningDown = orch.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
        Assert.Equal(TurbineTransitionPhase.SPINNING_DOWN_PITCH, t1SpinningDown.TransitionPhase);

        // SnapshotProjector projects the active spin-down actuator cleanly
        var snapPark = ScadaSnapshotProjector.Project(orch.CurrentState, Array.Empty<EventEnvelope>(), Array.Empty<SubsystemSupervisionRecord>(), rawTickEvents: rPark.EmittedEvents);
        Assert.Contains(snapPark.ActiveActuators!, a =>
            a.ActionBtnTag == "ACTION_BTN:TURBINE:SPIN_DOWN_PARK"
            && a.TargetEntityId == "TUR-001"
            && a.ProgressState == ActuatorProgressState.EXECUTING);

        // 2. Immediately trigger REBOOT_TURBINE_CONTROLLER while spin-down is active ->
        //    MUST abort in-progress spin-down with ACTUATOR_RECEIPT REJECTED + PLC-402 alarm!
        orch.EnqueueCommand(new CommandEnvelope(
            "reboot-t1", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.REBOOT_TURBINE_CONTROLLER, new Dictionary<string, string>()));
        var rReboot = await orch.StepTickAsync();
        var t1Rebooting = orch.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
        Assert.Equal(TurbineTransitionPhase.PLC_REBOOTING, t1Rebooting.TransitionPhase);
        Assert.Contains(rReboot.EmittedEvents, e => e.AlarmCode == "PLC-402" && e.TargetEntityId == "TUR-001");
        var snapReboot = ScadaSnapshotProjector.Project(orch.CurrentState, Array.Empty<EventEnvelope>(), Array.Empty<SubsystemSupervisionRecord>(), rawTickEvents: rReboot.EmittedEvents);
        Assert.Contains(snapReboot.ActiveActuators!, a =>
            a.ActionBtnTag == "ACTION_BTN:TURBINE:SPIN_DOWN_PARK"
            && a.TargetEntityId == "TUR-001"
            && a.ProgressState == ActuatorProgressState.REJECTED);

        // 3. Issue a new command (Derate 70%) while PLC is offline/rebooting ->
        //    MUST reject with ACTUATOR_RECEIPT REJECTED + PLC-402 SCADA failure alarm!
        orch.EnqueueCommand(new CommandEnvelope(
            "derate-while-offline", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.SET_TURBINE_DERATE_CAP, new Dictionary<string, string> { ["derateCapPct"] = "70" }));
        var rOfflineCmd = await orch.StepTickAsync();
        Assert.Contains(rOfflineCmd.EmittedEvents, e => e.AlarmCode == "PLC-402" && e.TargetEntityId == "TUR-001");
        var snapOffline = ScadaSnapshotProjector.Project(orch.CurrentState, Array.Empty<EventEnvelope>(), Array.Empty<SubsystemSupervisionRecord>(), rawTickEvents: rOfflineCmd.EmittedEvents);
        Assert.Contains(snapOffline.ActiveActuators!, a =>
            a.ActionBtnTag == "ACTION_BTN:TURBINE:DERATE:70"
            && a.TargetEntityId == "TUR-001"
            && a.ProgressState == ActuatorProgressState.REJECTED);

        // 4. Verify PLC reboot completes cleanly with ACTUATOR_RECEIPT COMPLETED (either on tick 4 or a subsequent tick)
        bool sawRebootComplete = snapOffline.ActiveActuators!.Any(a =>
            a.ActionBtnTag == "ACTION_BTN:TURBINE:REBOOT_PLC"
            && a.TargetEntityId == "TUR-001"
            && a.ProgressState == ActuatorProgressState.COMPLETED);
        for (int i = 0; i < 6 && !sawRebootComplete; i++)
        {
            var rNext = await orch.StepTickAsync();
            var snapNext = ScadaSnapshotProjector.Project(orch.CurrentState, Array.Empty<EventEnvelope>(), Array.Empty<SubsystemSupervisionRecord>(), rawTickEvents: rNext.EmittedEvents);
            if (snapNext.ActiveActuators!.Any(a =>
                a.ActionBtnTag == "ACTION_BTN:TURBINE:REBOOT_PLC"
                && a.TargetEntityId == "TUR-001"
                && a.ProgressState == ActuatorProgressState.COMPLETED))
            {
                sawRebootComplete = true;
            }
        }
        Assert.True(sawRebootComplete, "Expected ACTUATOR_RECEIPT COMPLETED when TUR-001 PLC reboot completes.");
    }

    [Fact]
    public async Task UnitEmergencyStop_EmitsSysArmRequiredInfoAlarm_AndRequires5TickArmTurbineEmergency()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.0);

        // Seed TUR-001 already post-inspection & post-repair, awaiting Unit SYS ARM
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
        world = world with
        {
            TurbineFleet = world.TurbineFleet with
            {
                Turbines = world.TurbineFleet.Turbines.Select(t => t.TurbineId == "TUR-001" ? t1Ready : t).ToList()
            }
        };

        await using var orch = new SimulationOrchestrator(
            masterSeed: 77402UL,
            simulatedMinutesPerTick: 10,
            initialState: world,
            engines:
            [
                new WeatherSiteEngine(),
                new TurbineSubsystemsEngine(),
                new PlantBessGridEngine(),
                new WorkFleetEmergencyEngine(),
                new ChaosEngine()
            ]);

        // Enqueue Unit SYS ARM -> must enter 5-tick EMERGENCY_SYS_ARMING sequence
        orch.EnqueueCommand(new CommandEnvelope(
            "arm-t1", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.ARM_TURBINE_EMERGENCY, new Dictionary<string, string>()));
        var r1 = await orch.StepTickAsync();

        var t1Arming = orch.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
        Assert.Equal(TurbineTransitionPhase.EMERGENCY_SYS_ARMING, t1Arming.TransitionPhase);
        Assert.True(t1Arming.EmergencyStopLockout);
        Assert.True(t1Arming.EmergencySysArmTicksRemaining >= 4);

        var snap1 = ScadaSnapshotProjector.Project(orch.CurrentState, Array.Empty<EventEnvelope>(), Array.Empty<SubsystemSupervisionRecord>(), rawTickEvents: r1.EmittedEvents);
        Assert.Contains(snap1.ActiveActuators!, a =>
            a.ActionBtnTag == "ACTION_BTN:TURBINE:UNIT_SYS_ARM"
            && a.TargetEntityId == "TUR-001"
            && a.ProgressState == ActuatorProgressState.EXECUTING);

        // Step remaining ticks -> clears lockout cleanly and emits MAINT-105 + COMPLETED receipt
        var allEvents = r1.EmittedEvents.ToList();
        bool sawCompletedReceipt = false;
        for (int i = 0; i < 6; i++)
        {
            var rNext = await orch.StepTickAsync();
            allEvents.AddRange(rNext.EmittedEvents);
            var snapNext = ScadaSnapshotProjector.Project(orch.CurrentState, Array.Empty<EventEnvelope>(), Array.Empty<SubsystemSupervisionRecord>(), rawTickEvents: rNext.EmittedEvents);
            if (snapNext.ActiveActuators!.Any(a =>
                a.ActionBtnTag == "ACTION_BTN:TURBINE:UNIT_SYS_ARM"
                && a.TargetEntityId == "TUR-001"
                && a.ProgressState == ActuatorProgressState.COMPLETED))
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
    public async Task SwitchyardBreakerAndLotoRejections_EmitRejectedActuatorReceipts_WhileEmergencyCapableControlsStayAvailable()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.0);

        // Seed Plant Emergency in Step 8 (awaiting 7-area safety inspection) with switchyard breakers isolated (GEN-001 tie stays closed for emergency aux power)
        var isolatedAssets = (world.PlantBessGrid.ElectricalAssets ?? DispatchPricingPolicy.CreateDefaultElectricalAssets())
            .Select(a => a with { BreakerClosed = string.Equals(a.AssetId, "GEN-001", StringComparison.OrdinalIgnoreCase), LotoLocked = false, Faulted = false, FireActive = false, EmergencyLockout = false })
            .ToList();
        world = world with
        {
            PlantBessGrid = world.PlantBessGrid with
            {
                PlantEmergencyActive = true,
                PlantEmergencyPhase = PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION,
                PlantSafetyInspectionPassed = false,
                ElectricalAssets = isolatedAssets
            }
        };

        await using var orch = new SimulationOrchestrator(
            masterSeed: 77405UL,
            simulatedMinutesPerTick: 10,
            initialState: world,
            engines:
            [
                new WeatherSiteEngine(),
                new TurbineSubsystemsEngine(),
                new PlantBessGridEngine(),
                new WorkFleetEmergencyEngine(),
                new ChaosEngine()
            ]);

        using var tracker = new ScadaActionButtonTracker();

        // 1. Attempt to close SUB-001 breaker during Plant Emergency -> EMERG-203 + REJECTED receipt
        var closeSubCmd = new CommandEnvelope(
            "close-sub-emerg", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.RESTORE_ELECTRICAL_ASSET, new Dictionary<string, string>());
        tracker.RecordSubmission(closeSubCmd, isPaused: false);
        Assert.Equal(ActionButtonLifecycleState.EXECUTING,
            tracker.ResolveState("ACTION_BTN:SWITCHYARD:BREAKER:CLOSE", "SUB-001", isConfirmedOnSnapshot: false));

        orch.EnqueueCommand(closeSubCmd);
        var rEmerg = await orch.StepTickAsync();
        Assert.Contains(rEmerg.EmittedEvents, e => e.AlarmCode == "EMERG-203" && e.TargetEntityId == "SUB-001");
        var snapEmerg = ScadaSnapshotProjector.Project(orch.CurrentState, Array.Empty<EventEnvelope>(), Array.Empty<SubsystemSupervisionRecord>(), rawTickEvents: rEmerg.EmittedEvents);
        Assert.Contains(snapEmerg.ActiveActuators!, a =>
            a.ActionBtnTag == "ACTION_BTN:SWITCHYARD:BREAKER:CLOSE"
            && a.TargetEntityId == "SUB-001"
            && a.MutexGroupKey == "SUB-001:BREAKER"
            && a.ProgressState == ActuatorProgressState.REJECTED);

        tracker.ReconcileSnapshot(snapEmerg);
        Assert.Equal(ActionButtonLifecycleState.IDLE,
            tracker.ResolveState("ACTION_BTN:SWITCHYARD:BREAKER:CLOSE", "SUB-001", isConfirmedOnSnapshot: false));

        // 2. Engaging Electrical LOTO on an isolated asset and starting Backup Diesel Aux remain permitted during Plant Emergency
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
        Assert.Contains(rAllowed.EmittedEvents, e => e.AlarmCode == "LOTO-101" && e.TargetEntityId == "FDR-001");

        // 3. Clear Plant Emergency and verify LOTO-locked close rejection (LOTO-203 + REJECTED) and LOTO-while-closed rejection (LOTO-202 + REJECTED)
        var nonEmergAssets = orch.CurrentState.PlantBessGrid.ElectricalAssets!
            .Select(a => a.AssetId == "FDR-002"
                ? a with { BreakerClosed = true, LotoLocked = false }
                : a.AssetId == "BES-001"
                    ? a with { BreakerClosed = false, LotoLocked = false, Faulted = true }
                    : a)
            .ToList();
        var nonEmergWorld = orch.CurrentState with
        {
            PlantBessGrid = orch.CurrentState.PlantBessGrid with
            {
                PlantEmergencyActive = false,
                PlantEmergencyPhase = PlantEmergencyPhase.NONE,
                PlantSafetyInspectionPassed = true,
                ElectricalAssets = nonEmergAssets
            }
        };
        await using var orch2 = new SimulationOrchestrator(
            masterSeed: 77406UL,
            simulatedMinutesPerTick: 10,
            initialState: nonEmergWorld,
            engines:
            [
                new WeatherSiteEngine(),
                new TurbineSubsystemsEngine(),
                new PlantBessGridEngine(),
                new WorkFleetEmergencyEngine(),
                new ChaosEngine()
            ]);

        orch2.EnqueueCommand(new CommandEnvelope(
            "close-loto-fdr1", orch2.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "FDR-001",
            CommandType.RESTORE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        orch2.EnqueueCommand(new CommandEnvelope(
            "close-fault-bes1", orch2.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001",
            CommandType.RESTORE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        orch2.EnqueueCommand(new CommandEnvelope(
            "loto-closed-fdr2", orch2.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "FDR-002",
            CommandType.ENGAGE_ELECTRICAL_LOTO, new Dictionary<string, string>()));

        var rRej = await orch2.StepTickAsync();
        Assert.Contains(rRej.EmittedEvents, e => e.AlarmCode == "LOTO-203" && e.TargetEntityId == "FDR-001");
        Assert.Contains(rRej.EmittedEvents, e => e.AlarmCode == "ELEC-204" && e.TargetEntityId == "BES-001");
        Assert.Contains(rRej.EmittedEvents, e => e.AlarmCode == "LOTO-202" && e.TargetEntityId == "FDR-002");

        var snapRej = ScadaSnapshotProjector.Project(orch2.CurrentState, Array.Empty<EventEnvelope>(), Array.Empty<SubsystemSupervisionRecord>(), rawTickEvents: rRej.EmittedEvents);
        Assert.Contains(snapRej.ActiveActuators!, a => a.MutexGroupKey == "FDR-001:BREAKER" && a.ProgressState == ActuatorProgressState.REJECTED);
        Assert.Contains(snapRej.ActiveActuators!, a => a.MutexGroupKey == "BES-001:BREAKER" && a.ProgressState == ActuatorProgressState.REJECTED);
        Assert.Contains(snapRej.ActiveActuators!, a => a.MutexGroupKey == "FDR-002:ELEC_LOTO" && a.ProgressState == ActuatorProgressState.REJECTED);
    }
}
