using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;

namespace WindPark.Adapters.SnapshotProjector;

/// <summary>
/// Presentation boundary enforcing the Hidden Chaos Visibility Firewall.
/// Strips ChaosInternalState, non-PLAYER_SCADA events, and any CHAOS_ENGINE supervision status.
/// </summary>
public static class ScadaSnapshotProjector
{
    public static ScadaSnapshot Project(
        SimulationWorldState world,
        IReadOnlyList<EventEnvelope> tickEvents,
        IReadOnlyList<SubsystemSupervisionRecord> supervisionRecords,
        IReadOnlyList<HistorianSample>? recentHistorian = null,
        IReadOnlyList<EventEnvelope>? rawTickEvents = null)
    {
        var playerEvents = tickEvents
            .Where(static e => e.Visibility == EventVisibility.PLAYER_SCADA && e.SourceEngine != EngineId.CHAOS_ENGINE)
            .ToList();
        var activeAlerts = playerEvents
            .Where(static e => e.Channel == EventChannel.ALERT && e.InboxState == EventInboxState.ACTIVE)
            .ToList();
        var activeMessages = playerEvents
            .Where(static e => e.Channel == EventChannel.MESSAGE && e.InboxState == EventInboxState.ACTIVE)
            .OrderByDescending(static m => !m.IsRead && m.Message?.Urgency == MessageUrgency.URGENT)
            .ThenByDescending(static m => m.SequenceId)
            .ThenByDescending(static m => m.Tick)
            .ToList();
        var masterHistory = playerEvents
            .OrderByDescending(static e => e.SequenceId)
            .ThenByDescending(static e => e.Tick)
            .ToList();

        var activeActuators = ProjectActiveActuators(world, rawTickEvents);

        var playerSystemHealth = supervisionRecords
            .Where(static r => r.OwnerEngine != EngineId.CHAOS_ENGINE)
            .Select(static r => new PlayerSystemHealthRecord(
                ModuleId: r.ModuleId,
                OwnerEngine: r.OwnerEngine,
                HealthState: r.HealthState,
                SimulatedLatencyTicks: r.SimulatedLatencyTicks,
                LastHeartbeatTick: r.LastHeartbeatTick,
                ConsecutiveFaultCount: r.ConsecutiveFaultCount,
                LastFaultSummary: r.LastFaultSummary))
            .ToList();

        int totalTurbines = world.TurbineFleet.Turbines.Count;
        int availableTurbines = world.TurbineFleet.Turbines.Count(static t =>
            t.OperationalState is not TurbineOperationalState.FAULT_TRIP
            and not TurbineOperationalState.LOTO_MAINTENANCE);

        double totalRatedMw = world.TurbineFleet.Turbines.Sum(static t => t.RatedPowerMw);
        var elecAssets = world.PlantBessGrid.ElectricalAssets ?? Array.Empty<ElectricalAssetState>();
        var subAsset = elecAssets.FirstOrDefault(static a => string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase));
        bool subIsolated = world.PlantBessGrid.UtilityBlackoutActive
            || (subAsset is not null && (!subAsset.BreakerClosed || subAsset.LotoLocked || subAsset.Faulted));
        double totalOutputMw = subIsolated
            ? 0.0
            : world.TurbineFleet.Turbines.Sum(t =>
            {
                var fdr = elecAssets.FirstOrDefault(a => string.Equals(a.AssetId, t.FeederId, StringComparison.OrdinalIgnoreCase));
                bool fdrBlocked = fdr is not null && (!fdr.BreakerClosed || fdr.LotoLocked || fdr.Faulted);
                return fdrBlocked ? 0.0 : t.ActivePowerMw;
            });

        var kpis = new PlantKpis(
            TotalOutputMw: Math.Round(totalOutputMw, 3),
            PlantAvailabilityPct: totalTurbines > 0 ? Math.Round((availableTurbines / (double)totalTurbines) * 100.0, 2) : 0.0,
            CapacityFactorPct: totalRatedMw > 0.0 ? Math.Round((totalOutputMw / totalRatedMw) * 100.0, 2) : 0.0,
            ActiveAlarmCount: activeAlerts.Count,
            CriticalAlarmCount: activeAlerts.Count(static a => a.Severity is AlarmSeverity.CRITICAL or AlarmSeverity.EMERGENCY),
            ActiveMessageCount: activeMessages.Count,
            UnreadAlertCount: activeAlerts.Count(static a => !a.IsRead),
            UnreadMessageCount: activeMessages.Count(static m => !m.IsRead),
            UnreadUrgentMessageCount: activeMessages.Count(static m => !m.IsRead && m.Message?.Urgency == MessageUrgency.URGENT));

        // Compile-time Visibility Firewall (BL-135 Phase 2): ChaosInternalState and DomainInternalState
        // live strictly on SimulationWorldState outside ScadaSnapshot, so public domain slices project
        // directly with zero per-tick 48-turbine cloning!
        return new ScadaSnapshot(
            SchemaVersion: "0.2.0",
            Tick: world.Tick,
            WeatherSite: world.WeatherSite,
            TurbineFleet: world.TurbineFleet,
            PlantBessGrid: world.PlantBessGrid,
            WorkEmergency: world.WorkEmergency,
            ActiveAlerts: activeAlerts,
            ActiveMessages: activeMessages,
            MasterHistory: masterHistory,
            SystemHealth: playerSystemHealth,
            PlantKpis: kpis,
            HistoryVersion: 1,
            RecentHistorian: recentHistorian ?? Array.Empty<HistorianSample>(),
            ActiveActuators: activeActuators);
    }

    private static IReadOnlyList<ActiveActuatorRecord> ProjectActiveActuators(
        SimulationWorldState world,
        IReadOnlyList<EventEnvelope>? rawTickEvents)
    {
        var list = new List<ActiveActuatorRecord>();
        long tick = world.Tick;

        // 1. Live ongoing turbine actuators
        foreach (var t in world.TurbineFleet.Turbines)
        {
            string scope = t.TurbineId.ToUpperInvariant();
            switch (t.TransitionPhase)
            {
                case TurbineTransitionPhase.SPINNING_DOWN_PITCH:
                case TurbineTransitionPhase.SPINNING_DOWN_BREAKER:
                case TurbineTransitionPhase.SPINNING_DOWN_BRAKE:
                    list.Add(new ActiveActuatorRecord(
                        "ACTION_BTN:TURBINE:SPIN_DOWN_PARK",
                        CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK,
                        ActionButtonKind.STATEFUL,
                        t.TurbineId,
                        $"{scope}:RUN_STATE",
                        ActuatorProgressState.EXECUTING,
                        tick,
                        EstimatedTicksRemaining: Math.Max(1, t.TransitionTicksRemaining)));
                    break;

                case TurbineTransitionPhase.STARTING_YAW_ALIGNMENT:
                case TurbineTransitionPhase.STARTING_BRAKE_RELEASE:
                case TurbineTransitionPhase.STARTING_GRID_SYNC:
                    list.Add(new ActiveActuatorRecord(
                        "ACTION_BTN:TURBINE:SPIN_UP_RUN",
                        CommandType.COMMAND_TURBINE_RESTART,
                        ActionButtonKind.STATEFUL,
                        t.TurbineId,
                        $"{scope}:RUN_STATE",
                        ActuatorProgressState.EXECUTING,
                        tick,
                        EstimatedTicksRemaining: Math.Max(1, t.TransitionTicksRemaining)));
                    break;

                case TurbineTransitionPhase.PLC_REBOOTING:
                    list.Add(new ActiveActuatorRecord(
                        "ACTION_BTN:TURBINE:REBOOT_PLC",
                        CommandType.REBOOT_TURBINE_CONTROLLER,
                        ActionButtonKind.ONE_SHOT,
                        t.TurbineId,
                        $"{scope}:REBOOT_PLC",
                        ActuatorProgressState.EXECUTING,
                        tick,
                        EstimatedTicksRemaining: Math.Max(1, t.TransitionTicksRemaining)));
                    break;

                case TurbineTransitionPhase.EMERGENCY_SYS_ARMING:
                    list.Add(new ActiveActuatorRecord(
                        "ACTION_BTN:TURBINE:UNIT_SYS_ARM",
                        CommandType.ARM_TURBINE_EMERGENCY,
                        ActionButtonKind.SYS_ARM_RED,
                        t.TurbineId,
                        $"{scope}:EMERGENCY",
                        ActuatorProgressState.EXECUTING,
                        tick,
                        EstimatedTicksRemaining: Math.Max(1, t.TransitionTicksRemaining)));
                    break;

                case TurbineTransitionPhase.ROTOR_INDEXING:
                    list.Add(new ActiveActuatorRecord(
                        "ACTION_BTN:TURBINE:ROTOR_INDEX:ACTIVE",
                        CommandType.COMMAND_TURBINE_ROTOR_INDEX,
                        ActionButtonKind.ONE_SHOT,
                        t.TurbineId,
                        $"{scope}:ROTOR_INDEX",
                        ActuatorProgressState.EXECUTING,
                        tick,
                        EstimatedTicksRemaining: Math.Max(1, t.TransitionTicksRemaining)));
                    break;

                case TurbineTransitionPhase.PITCH_EXERCISING:
                    list.Add(new ActiveActuatorRecord(
                        "ACTION_BTN:TURBINE:PITCH_EXERCISE",
                        CommandType.COMMAND_TURBINE_PITCH_EXERCISE,
                        ActionButtonKind.ONE_SHOT,
                        t.TurbineId,
                        $"{scope}:PITCH_EXERCISE",
                        ActuatorProgressState.EXECUTING,
                        tick,
                        EstimatedTicksRemaining: Math.Max(1, t.TransitionTicksRemaining)));
                    break;

                case TurbineTransitionPhase.ENGAGING_LOTO:
                    list.Add(new ActiveActuatorRecord(
                        "ACTION_BTN:TURBINE:LOTO:ON",
                        CommandType.ENGAGE_TURBINE_LOTO,
                        ActionButtonKind.STATEFUL,
                        t.TurbineId,
                        $"{scope}:LOTO",
                        ActuatorProgressState.EXECUTING,
                        tick,
                        EstimatedTicksRemaining: Math.Max(1, t.TransitionTicksRemaining)));
                    break;

                case TurbineTransitionPhase.REMOVING_LOTO:
                    list.Add(new ActiveActuatorRecord(
                        "ACTION_BTN:TURBINE:LOTO:OFF",
                        CommandType.REMOVE_TURBINE_LOTO,
                        ActionButtonKind.STATEFUL,
                        t.TurbineId,
                        $"{scope}:LOTO",
                        ActuatorProgressState.EXECUTING,
                        tick,
                        EstimatedTicksRemaining: Math.Max(1, t.TransitionTicksRemaining)));
                    break;
            }

            if (t.TargetDerateCapPct.HasValue)
            {
                int pct = (int)Math.Round(t.TargetDerateCapPct.Value);
                list.Add(new ActiveActuatorRecord(
                    $"ACTION_BTN:TURBINE:DERATE:{pct}",
                    CommandType.SET_TURBINE_DERATE_CAP,
                    ActionButtonKind.STATEFUL,
                    t.TurbineId,
                    $"{scope}:DERATE",
                    ActuatorProgressState.EXECUTING,
                    tick,
                    EstimatedTicksRemaining: 1));
            }

            if (t.TargetPitchAlgorithm.HasValue && t.PitchAlgorithmTransitionTicks > 0)
            {
                list.Add(new ActiveActuatorRecord(
                    $"ACTION_BTN:TURBINE:PITCH:{t.TargetPitchAlgorithm.Value}",
                    CommandType.SET_TURBINE_PITCH_ALGORITHM,
                    ActionButtonKind.STATEFUL,
                    t.TurbineId,
                    $"{scope}:PITCH",
                    ActuatorProgressState.EXECUTING,
                    tick,
                    EstimatedTicksRemaining: t.PitchAlgorithmTransitionTicks));
            }

            if (t.IsYawUntwistSequenceActive && t.ActiveYawUntwistTicksRemaining > 0)
            {
                list.Add(new ActiveActuatorRecord(
                    "ACTION_BTN:TURBINE:YAW_UNTWIST",
                    CommandType.COMMAND_YAW_UNTWIST,
                    ActionButtonKind.ONE_SHOT,
                    t.TurbineId,
                    $"{scope}:YAW_UNTWIST",
                    ActuatorProgressState.EXECUTING,
                    tick,
                    EstimatedTicksRemaining: Math.Max(1, t.ActiveYawUntwistTicksRemaining)));
            }

            if (t.TargetWakeSteeringOffsetDeg.HasValue)
            {
                int deg = (int)Math.Round(t.TargetWakeSteeringOffsetDeg.Value);
                list.Add(new ActiveActuatorRecord(
                    $"ACTION_BTN:TURBINE:WAKE_STEER:{deg}",
                    CommandType.SET_WAKE_STEERING_OFFSET,
                    ActionButtonKind.STATEFUL,
                    t.TurbineId,
                    $"{scope}:WAKE_STEER",
                    ActuatorProgressState.EXECUTING,
                    tick,
                    EstimatedTicksRemaining: 1));
            }

            if (t.Sensors is not null)
            {
                foreach (var s in t.Sensors)
                {
                    if (s.RebootTicksRemaining > 0)
                    {
                        string sid = s.SensorId.ToUpperInvariant();
                        list.Add(new ActiveActuatorRecord(
                            "ACTION_BTN:SENSOR:REBOOT",
                            CommandType.REBOOT_SENSOR,
                            ActionButtonKind.ONE_SHOT,
                            s.SensorId,
                            $"{sid}:SENSOR_REBOOT:{sid}",
                            ActuatorProgressState.EXECUTING,
                            tick,
                            EstimatedTicksRemaining: s.RebootTicksRemaining));
                    }
                }
            }

            AppendRebootingControllers(t.SafeControllerStates, tick, list);
        }

        // 1b. Live multi-tick Fleet Automation acoustic transitions (BL-161)
        var fleetAuto = world.TurbineFleet.SafeFleetAutomation;
        if (fleetAuto.TargetDefaultAcousticMode.HasValue && fleetAuto.DefaultAcousticTransitionTicks > 0)
        {
            list.Add(new ActiveActuatorRecord(
                fleetAuto.TargetDefaultAcousticMode.Value == FleetAcousticMode.LOW_NOISE
                    ? "ACTION_BTN:FLEET:AUTO_DEF_AC_LOW"
                    : "ACTION_BTN:FLEET:AUTO_DEF_AC_STD",
                CommandType.UPDATE_FLEET_AUTOMATION_PROGRAMS,
                ActionButtonKind.STATEFUL,
                null,
                "PLANT:FLEET_AUTO:DEF_AC",
                ActuatorProgressState.EXECUTING,
                tick,
                EstimatedTicksRemaining: fleetAuto.DefaultAcousticTransitionTicks));
        }

        if (fleetAuto.TargetScheduleAcousticMode.HasValue && fleetAuto.ScheduleAcousticTransitionTicks > 0)
        {
            list.Add(new ActiveActuatorRecord(
                fleetAuto.TargetScheduleAcousticMode.Value == FleetAcousticMode.LOW_NOISE
                    ? "ACTION_BTN:FLEET:AUTO_SCHED_LOW"
                    : "ACTION_BTN:FLEET:AUTO_SCHED_STD",
                CommandType.UPDATE_FLEET_AUTOMATION_PROGRAMS,
                ActionButtonKind.STATEFUL,
                null,
                "PLANT:FLEET_AUTO:SCHED_AC",
                ActuatorProgressState.EXECUTING,
                tick,
                EstimatedTicksRemaining: fleetAuto.ScheduleAcousticTransitionTicks));
        }

        // 2. Live ongoing plant / BESS / switchyard / emergency actuators
        var plant = world.PlantBessGrid;
        foreach (var asset in plant.ElectricalAssets ?? Array.Empty<ElectricalAssetState>())
        {
            if (asset.LotoTransitionTicksRemaining > 0 && asset.PendingLotoTarget.HasValue)
            {
                bool engaging = asset.PendingLotoTarget.Value;
                string assetScope = asset.AssetId.ToUpperInvariant();
                list.Add(new ActiveActuatorRecord(
                    engaging ? "ACTION_BTN:SWITCHYARD:LOTO:ON" : "ACTION_BTN:SWITCHYARD:LOTO:OFF",
                    engaging ? CommandType.ENGAGE_ELECTRICAL_LOTO : CommandType.REMOVE_ELECTRICAL_LOTO,
                    ActionButtonKind.STATEFUL,
                    asset.AssetId,
                    $"{assetScope}:LOTO",
                    ActuatorProgressState.EXECUTING,
                    tick,
                    EstimatedTicksRemaining: Math.Max(1, asset.LotoTransitionTicksRemaining)));
            }
        }
        if (plant.TargetPlantPosture.HasValue && plant.PostureTransitionTicksRemaining > 0)
        {
            list.Add(new ActiveActuatorRecord(
                $"ACTION_BTN:PLANT:POSTURE:{plant.TargetPlantPosture.Value}",
                CommandType.SET_PLANT_POSTURE,
                ActionButtonKind.STATEFUL,
                null,
                "PLANT:POSTURE",
                ActuatorProgressState.EXECUTING,
                tick,
                EstimatedTicksRemaining: plant.PostureTransitionTicksRemaining));
        }

        if (plant.SequentialRampInActive && plant.SequentialRampInRemainingTicks > 0)
        {
            list.Add(new ActiveActuatorRecord(
                "ACTION_BTN:PLANT:SEQUENTIAL_RAMP_IN",
                CommandType.START_SEQUENTIAL_RAMP_IN,
                ActionButtonKind.ONE_SHOT,
                "SUB-001",
                "PLANT:RAMP_IN",
                ActuatorProgressState.EXECUTING,
                tick,
                EstimatedTicksRemaining: plant.SequentialRampInRemainingTicks));
        }

        if (plant.DieselSpoolUpTicksRemaining > 0)
        {
            list.Add(new ActiveActuatorRecord(
                "ACTION_BTN:AUX:SOURCE:BACKUP_DIESEL_GENERATOR",
                CommandType.SET_AUX_BLACK_START_SOURCE,
                ActionButtonKind.STATEFUL,
                "SUB-001",
                "PLANT:AUX_SOURCE",
                ActuatorProgressState.EXECUTING,
                tick,
                EstimatedTicksRemaining: plant.DieselSpoolUpTicksRemaining));
        }

        if (plant.PlantEmergencyActive)
        {
            if (plant.PlantEmergencyPhase is PlantEmergencyPhase.STEP_1_GENERAL_ALARM_EVACUATION
                or PlantEmergencyPhase.STEP_4_BESS_IDLE
                or PlantEmergencyPhase.STEP_5_TURBINE_SPIN_DOWN
                or PlantEmergencyPhase.STEP_6_ISOLATE_SWITCHYARD
                or PlantEmergencyPhase.STEP_7_NORMALIZE_CONTROLS)
            {
                list.Add(new ActiveActuatorRecord(
                    "ACTION_BTN:PLANT:EMERGENCY_STOP",
                    CommandType.PLANT_EMERGENCY_STOP,
                    ActionButtonKind.EMERGENCY_RED,
                    null,
                    "PLANT:EMERGENCY",
                    ActuatorProgressState.EXECUTING,
                    plant.PlantEmergencyInitiatedTick ?? tick));
            }
            else if (plant.PlantEmergencyPhase == PlantEmergencyPhase.STEP_9_SYS_ARMING)
            {
                list.Add(new ActiveActuatorRecord(
                    "ACTION_BTN:PLANT:SYS_ARM",
                    CommandType.RESET_PLANT_EMERGENCY,
                    ActionButtonKind.SYS_ARM_RED,
                    null,
                    "PLANT:EMERGENCY",
                    ActuatorProgressState.EXECUTING,
                    tick,
                    EstimatedTicksRemaining: Math.Max(1, plant.PlantEmergencyArmingTicksRemaining)));
            }
        }

        if (plant.SensorHealth is not null)
        {
            foreach (var s in plant.SensorHealth)
            {
                if (s.RebootTicksRemaining > 0)
                {
                    string sid = s.SensorId.ToUpperInvariant();
                    list.Add(new ActiveActuatorRecord(
                        "ACTION_BTN:SENSOR:REBOOT",
                        CommandType.REBOOT_SENSOR,
                        ActionButtonKind.ONE_SHOT,
                        s.SensorId,
                        $"{sid}:SENSOR_REBOOT:{sid}",
                        ActuatorProgressState.EXECUTING,
                        tick,
                        EstimatedTicksRemaining: s.RebootTicksRemaining));
                }
            }
        }

        if (world.WeatherSite.SensorHealth is not null)
        {
            foreach (var s in world.WeatherSite.SensorHealth)
            {
                if (s.RebootTicksRemaining > 0)
                {
                    string sid = s.SensorId.ToUpperInvariant();
                    list.Add(new ActiveActuatorRecord(
                        "ACTION_BTN:SENSOR:REBOOT",
                        CommandType.REBOOT_SENSOR,
                        ActionButtonKind.ONE_SHOT,
                        s.SensorId,
                        $"{sid}:SENSOR_REBOOT:{sid}",
                        ActuatorProgressState.EXECUTING,
                        tick,
                        EstimatedTicksRemaining: s.RebootTicksRemaining));
                }
            }
        }

        AppendRebootingControllers(plant.SafeControllerStates, tick, list);
        AppendRebootingControllers(world.WeatherSite.SafeControllerStates, tick, list);

        // 3. Explicit engine ACTUATOR_RECEIPT events emitted on this tick (COMPLETED / REJECTED / EXECUTING)
        if (rawTickEvents is not null)
        {
            foreach (var ev in rawTickEvents)
            {
                if (ActionButtonCatalog.TryParseReceiptEvent(ev, out var receipt) && receipt is not null)
                {
                    // Avoid duplicate EXECUTING entries when live state already projected the same mutex group & tag
                    bool alreadyExecuting = receipt.ProgressState == ActuatorProgressState.EXECUTING
                        && list.Any(r =>
                            r.ProgressState == ActuatorProgressState.EXECUTING
                            && string.Equals(r.MutexGroupKey, receipt.MutexGroupKey, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(r.ActionBtnTag, receipt.ActionBtnTag, StringComparison.OrdinalIgnoreCase));
                    if (!alreadyExecuting)
                    {
                        list.Add(receipt);
                    }
                }
            }
        }

        return list;
    }

    private static void AppendRebootingControllers(
        IReadOnlyList<OtControllerRuntimeState> states,
        long tick,
        List<ActiveActuatorRecord> list)
    {
        for (int i = 0; i < states.Count; i++)
        {
            var st = states[i];
            if (st.RebootTicksRemaining <= 0) continue;
            string token = st.ControllerModuleId.ToUpperInvariant();
            list.Add(new ActiveActuatorRecord(
                $"ACTION_BTN:OT_CTRL:REBOOT:{token}",
                CommandType.REBOOT_OT_CONTROLLER,
                ActionButtonKind.ONE_SHOT,
                st.ControllerModuleId,
                $"OT_CTRL:{token}:REBOOT",
                ActuatorProgressState.EXECUTING,
                tick,
                EstimatedTicksRemaining: st.RebootTicksRemaining));
        }
    }
}
