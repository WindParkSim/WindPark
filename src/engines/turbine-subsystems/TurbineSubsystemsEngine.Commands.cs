using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.TurbineSubsystems;

public sealed partial class TurbineSubsystemsEngine
{
    private static TurbineUnitState ApplyLifecycleEventsAndCommands(
        TurbineUnitState turbine,
        ref TurbineInternalState internalState,
        EngineTickInput input,
        WeatherSiteState weather,
        List<EventEnvelope> events,
        TurbineModelCapabilities? capabilities = null,
        IReadOnlyDictionary<string, TurbineModelPreset>? turbineModels = null)
    {
        var current = turbine;
        var tel = current.SafeTelemetry;
        int currentDay = Math.Max(1, weather.DayNumber);
        int currentMin = Math.Clamp(weather.MinuteOfDay, 0, 1439);
        var ctrlStates = InitializeAndAdvanceTurbineControllers(current, input.Tick, events, out var ctrlDefs);

        ApplyTurbineChaosEffects(ref current, ref internalState, input, weather, currentDay, ctrlStates, capabilities, events);
        current = ApplyTurbineWorkAndServiceEvents(current, ref internalState, input, weather, currentDay, currentMin, ctrlStates, capabilities, events);
        tel = current.SafeTelemetry;

        // Apply operator unit & global commands.
        bool stationAuxDeEnergized = input.ReadOnlyWorld.PlantBessGrid.AuxBusSource == AuxBusSource.DE_ENERGIZED;
        foreach (var cmd in input.Commands.Where(c =>
            c.TargetEntityId is null
            || c.TargetEntityId == current.TurbineId
            || (OtControllerPolicy.IsControllerCommand(c.CommandType)
                && OtControllerPolicy.ResolveCommandControllerModuleId(c) is { } cid
                && cid.StartsWith($"{current.TurbineId}-", StringComparison.OrdinalIgnoreCase))))
        {
            if (cmd.CommandType is CommandType.UPDATE_FLEET_AUTOMATION_PROGRAMS or CommandType.SET_TURBINE_REMOTE_CONTROL)
            {
                continue;
            }
            if (stationAuxDeEnergized && cmd.Issuer != CommandIssuer.DEBUG_TOOLS)
            {
                events.Add(new EventEnvelope(
                    EventId: $"aux-blk-tur-{current.TurbineId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: current.TurbineId,
                    EventType: "STATION_BLACKOUT_CONTROL_LOCKED",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "AUX-403",
                    Summary: $"{current.TurbineId}: Remote command blocked. Substation auxiliary control bus de-energized (Station Blackout).",
                    Metadata: OtMetadata.ForController(PlantControllerIds.SubRtuAux)));
                events.Add(ActionButtonCatalog.CreateReceiptEvent(
                    input.Tick,
                    EngineId.TURBINE_SUBSYSTEMS,
                    cmd,
                    ActuatorProgressState.REJECTED,
                    $"{current.TurbineId}: Station auxiliary control bus de-energized."));
                continue;
            }

            bool plcOfflineOrRebooting = current.TransitionPhase == TurbineTransitionPhase.PLC_REBOOTING || !current.PlcHeartbeatOk;
            bool allowWhilePlcOffline = cmd.Issuer == CommandIssuer.DEBUG_TOOLS
                || cmd.CommandType is CommandType.DEBUG_CLEAR_TURBINE_FAULTS or CommandType.DEBUG_INJECT_TURBINE_FAULT
                || cmd.CommandType == CommandType.EMERGENCY_STOP_TURBINE
                || cmd.CommandType == CommandType.RENAME_TURBINE
                || cmd.CommandType == CommandType.ENGAGE_TURBINE_LOTO
                || cmd.CommandType == CommandType.REMOVE_TURBINE_LOTO
                || (cmd.CommandType == CommandType.REBOOT_TURBINE_CONTROLLER && current.TransitionPhase != TurbineTransitionPhase.PLC_REBOOTING)
                || (cmd.CommandType == CommandType.REBOOT_OT_CONTROLLER && current.TransitionPhase != TurbineTransitionPhase.PLC_REBOOTING);
            if (plcOfflineOrRebooting && !allowWhilePlcOffline)
            {
                string reason = current.TransitionPhase == TurbineTransitionPhase.PLC_REBOOTING
                    ? $"{current.TurbineId}: Command failed. Local turbine PLC is rebooting."
                    : $"{current.TurbineId}: Command failed. Local turbine PLC heartbeat lost (controller offline).";
                events.Add(new EventEnvelope(
                    EventId: $"plc-offline-rej-{current.TurbineId}-{cmd.CommandType}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: current.TurbineId,
                    EventType: "TURBINE_PLC_OFFLINE_COMMAND_REJECTED",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "PLC-402",
                    Summary: reason,
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = TurbineControllerIds.For(current.TurbineId).PlcConv,
                        ["sensorSource"] = $"Turbine {current.TurbineId} Local PLC Controller"
                    }));
                events.Add(ActionButtonCatalog.CreateReceiptEvent(
                    input.Tick,
                    EngineId.TURBINE_SUBSYSTEMS,
                    cmd,
                    ActuatorProgressState.REJECTED,
                    reason));
                continue;
            }

            switch (cmd.CommandType)
            {
                case CommandType.SET_TURBINE_DERATE_CAP:
                    if (TurbineLockoutPolicy.HasLoto(current.LockoutReasons))
                    {
                        EmitLotoBlockedAdvisory(events, current, input.Tick);
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: LOTO active."));
                        break;
                    }
                    if (TurbineLockoutPolicy.HasNonLotoHardSafetyLockout(current.LockoutReasons))
                    {
                        if (current.EmergencyStopLockout)
                        {
                            EmitLockoutBlockedAdvisory(events, current, input.Tick);
                        }
                        TurbineLockoutPolicy.DescribeNonLotoHardSafetyLockout(current.LockoutReasons, out string derateHardLabel, out _);
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: {derateHardLabel} active."));
                        break;
                    }
                    if (cmd.Issuer != CommandIssuer.DEBUG_TOOLS
                        && TurbineLockoutPolicy.TryGetTransitionBlocker(current, "Derate", out string derateTransReason, out _))
                    {
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, derateTransReason));
                        break;
                    }
                    if (cmd.Payload.TryGetValue("derateCapPct", out string? rawCap)
                        && double.TryParse(rawCap, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double cap))
                    {
                        double minPct = capabilities?.FlexibleRatingMinPct ?? 50.0;
                        double maxPct = capabilities?.FlexibleRatingMaxBoostPct ?? 100.0;
                        double clamped = Math.Clamp(cap, minPct, maxPct);
                        if (clamped > 100.0)
                        {
                            bool boostHealthy = current.OverallHealthPct >= 75.0
                                && !current.ThermalDerateActive
                                && tel.GearboxOilLevelPct > LowGearOilThresholdPct
                                && tel.GearboxVibrationMmS < 2.8;
                            if (!boostHealthy)
                            {
                                clamped = 100.0;
                                events.Add(new EventEnvelope(
                                    EventId: $"pwr-boost-block-{current.TurbineId}-t{input.Tick}",
                                    Tick: input.Tick,
                                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                                    TargetEntityId: current.TurbineId,
                                    EventType: "POWER_BOOST_BLOCKED",
                                    Severity: AlarmSeverity.ADVISORY,
                                    Visibility: EventVisibility.PLAYER_SCADA,
                                    AlarmCode: "PWR-205",
                                    Summary: $"{current.TurbineId}: Power Boost blocked by PLC protection interlock (requires >= 75% health, nominal thermal/oil/vibration). Clamped to 100% Rated."));
                            }
                        }
                        current = current with
                        {
                            TargetDerateCapPct = clamped,
                            BoostAutoBackoffActive = false
                        };
                    }
                    break;

                case CommandType.SET_TURBINE_BLADE_HEATER_MODE:
                    if (cmd.Issuer != CommandIssuer.DEBUG_TOOLS
                        && TurbineLockoutPolicy.TryGetStandardSubsystemControlBlocker(current, "Blade heater", stationAuxDeEnergized: false, underConstruction: false, lockWhenParked: false, out string htrBlockReason, out _))
                    {
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, htrBlockReason));
                        break;
                    }
                    if (capabilities is not null && !capabilities.HasBladeHeaterSystem)
                    {
                        current = current with { BladeHeaterMode = BladeHeaterMode.OFF };
                        break;
                    }
                    if (cmd.Payload.TryGetValue("mode", out string? rawHeaterMode)
                        && Enum.TryParse<BladeHeaterMode>(rawHeaterMode, true, out var parsedHeater))
                    {
                        current = current with { BladeHeaterMode = parsedHeater };
                    }
                    break;

                case CommandType.SET_TURBINE_HVAC_MODE:
                    if (cmd.Issuer != CommandIssuer.DEBUG_TOOLS
                        && TurbineLockoutPolicy.TryGetStandardSubsystemControlBlocker(current, "Nacelle intake damper", stationAuxDeEnergized: false, underConstruction: false, lockWhenParked: false, out string hvacBlockReason, out _))
                    {
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, hvacBlockReason));
                        break;
                    }
                    if (capabilities is not null && capabilities.NacelleCoolingType == NacelleCoolingType.PASSIVE_VENT)
                    {
                        current = current with { HvacRecirculationMode = HvacRecirculationMode.FRESH_AIR };
                        break;
                    }
                    if (cmd.Payload.TryGetValue("mode", out string? rawHvacMode)
                        && Enum.TryParse<HvacRecirculationMode>(rawHvacMode, true, out var parsedHvac))
                    {
                        if (current.HvacDamperJammed)
                        {
                            events.Add(new EventEnvelope(
                                EventId: $"hvac-jam-blk-{current.TurbineId}-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                                TargetEntityId: current.TurbineId,
                                EventType: "HVAC_DAMPER_JAM_BLOCKED",
                                Severity: AlarmSeverity.WARNING,
                                Visibility: EventVisibility.PLAYER_SCADA,
                                AlarmCode: "HVAC-402",
                                Summary: $"Nacelle intake louver damper actuator failed to reach commanded position {parsedHvac}.",
                                Metadata: OtMetadata.ForSensor(TurbineSensorIds.For(current.TurbineId).DampPos, TurbineControllerIds.For(current.TurbineId).IoNenv, turbineArchetype: current.Archetype, readingDisplay: "JAMMED", extra: [new("commandSource", "SET_HVAC_MODE")])));
                            events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: Intake damper jammed."));
                            break;
                        }

                        int damperUncheckedDays = Math.Max(0, currentDay - current.HvacLastCheckedDay);
                        if (parsedHvac != current.HvacRecirculationMode
                            && damperUncheckedDays > 90
                            && input.Rng.DeriveSubstream($"{current.TurbineId}-hvac-cmd").NextUnitDouble() < 0.30)
                        {
                            current = current with { HvacDamperJammed = true };
                            events.Add(new EventEnvelope(
                                EventId: $"hvac-402-cmd-{current.TurbineId}-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                                TargetEntityId: current.TurbineId,
                                EventType: "HVAC_DAMPER_JAMMED",
                                Severity: AlarmSeverity.CRITICAL,
                                Visibility: EventVisibility.PLAYER_SCADA,
                                AlarmCode: "HVAC-402",
                                Summary: $"Nacelle intake louver damper actuator failed to reach commanded position {parsedHvac}.",
                                Metadata: OtMetadata.ForSensor(TurbineSensorIds.For(current.TurbineId).DampPos, TurbineControllerIds.For(current.TurbineId).IoNenv, turbineArchetype: current.Archetype, readingDisplay: "JAMMED", extra: [new("commandSource", "SET_HVAC_MODE")])));
                            events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: Intake damper jammed."));
                            break;
                        }

                        current = current with { HvacRecirculationMode = parsedHvac };
                    }
                    break;

                case CommandType.SET_TURBINE_HVAC_COOLING_MODE:
                    if (cmd.Issuer != CommandIssuer.DEBUG_TOOLS
                        && TurbineLockoutPolicy.TryGetStandardSubsystemControlBlocker(current, "Active chiller", stationAuxDeEnergized: false, underConstruction: false, lockWhenParked: false, out string coolBlockReason, out _))
                    {
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, coolBlockReason));
                        break;
                    }
                    if (capabilities is not null && capabilities.NacelleCoolingType != NacelleCoolingType.ACTIVE_HVAC_CHILLER)
                    {
                        current = current with { HvacCoolingMode = HvacCoolingMode.ECO_OFF };
                        break;
                    }
                    if (cmd.Payload.TryGetValue("mode", out string? rawCoolMode)
                        && Enum.TryParse<HvacCoolingMode>(rawCoolMode, true, out var parsedCool))
                    {
                        current = current with { HvacCoolingMode = parsedCool };
                    }
                    break;

                case CommandType.SET_COOLING_LOOP_MODE:
                    HandleSetCoolingLoopModeCommand(cmd, ref current, input.Tick, events);
                    break;

                case CommandType.SWITCH_COOLING_STANDBY_PUMP:
                    HandleSwitchCoolingStandbyPumpCommand(cmd, ref current, capabilities, input.Tick, events);
                    break;

                case CommandType.SET_TURBINE_HIGH_WIND_MODE:
                    if (cmd.Issuer != CommandIssuer.DEBUG_TOOLS
                        && TurbineLockoutPolicy.TryGetStandardSubsystemControlBlocker(current, "High-wind mode", stationAuxDeEnergized: false, underConstruction: false, lockWhenParked: false, out string hwBlockReason, out _))
                    {
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, hwBlockReason));
                        break;
                    }
                    if (cmd.Payload.TryGetValue("mode", out string? rawHwMode)
                        && Enum.TryParse<HighWindOperationMode>(rawHwMode, true, out var parsedHw))
                    {
                        if (parsedHw == HighWindOperationMode.HIGH_WIND_RIDE_THROUGH
                            && capabilities is not null
                            && !capabilities.HighWindRideThroughSupported)
                        {
                            current = current with { HighWindOperationMode = HighWindOperationMode.STANDARD_CUTOUT };
                        }
                        else
                        {
                            current = current with { HighWindOperationMode = parsedHw };
                        }
                    }
                    break;

                case CommandType.SET_TURBINE_ENV_OVERRIDES:
                    {
                        var ov = current.SafeEnvironmentalOverrides;
                        bool nextLowNoise = ov.LowNoiseEnabled;

                        if (cmd.Payload.TryGetValue("lowNoiseEnabled", out string? rawQuiet) && bool.TryParse(rawQuiet, out bool parsedQuiet))
                        {
                            nextLowNoise = parsedQuiet;
                        }
                        else if (cmd.Payload.TryGetValue("nightLowNoiseEnabled", out string? rawLegacy) && bool.TryParse(rawLegacy, out bool parsedLegacy))
                        {
                            nextLowNoise = parsedLegacy;
                        }

                        current = current with
                        {
                            EnvironmentalOverrides = new TurbineEnvironmentalOverrides(LowNoiseEnabled: nextLowNoise)
                        };
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(
                            input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.COMPLETED,
                            $"{current.TurbineId}: Acoustic mode set to {(nextLowNoise ? "Low-Noise" : "Standard")}."));
                    }
                    break;

                case CommandType.SET_TURBINE_REACTIVE_MODE:
                    if (cmd.Issuer != CommandIssuer.DEBUG_TOOLS
                        && TurbineLockoutPolicy.TryGetStandardSubsystemControlBlocker(current, "Reactive power mode", stationAuxDeEnergized: false, underConstruction: false, lockWhenParked: false, out string reactBlockReason, out _))
                    {
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, reactBlockReason));
                        break;
                    }
                    {
                        var reactCap = capabilities?.ReactivePowerCapability ?? ReactivePowerCapability.DYNAMIC_ONLINE_ONLY;
                        double maxQ = capabilities?.MaxReactiveMvar ?? 1.2;
                        if (reactCap == ReactivePowerCapability.NONE)
                        {
                            current = current with
                            {
                                ReactivePowerMode = ReactivePowerMode.UNITY_PF,
                                ReactivePowerTargetMvar = 0.0,
                                ReactivePowerMvar = 0.0
                            };
                            break;
                        }
                        if (cmd.Payload.TryGetValue("mode", out string? rawQMode)
                            && Enum.TryParse<ReactivePowerMode>(rawQMode, true, out var parsedQ))
                        {
                            if (parsedQ == ReactivePowerMode.STOPPED_ROTOR_STATCOM
                                && reactCap != ReactivePowerCapability.STOPPED_ROTOR_STATCOM)
                            {
                                parsedQ = ReactivePowerMode.AUTO_VOLTAGE_Q;
                            }
                            double nextTargetQ = current.ReactivePowerTargetMvar;
                            if (cmd.Payload.TryGetValue("targetMvar", out string? rawTargetQ)
                                && double.TryParse(rawTargetQ, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double parsedTargetQ))
                            {
                                nextTargetQ = Math.Round(Math.Clamp(parsedTargetQ, -maxQ, maxQ), 2);
                            }
                            else if (parsedQ == ReactivePowerMode.UNITY_PF)
                            {
                                nextTargetQ = 0.0;
                            }
                            else if (parsedQ == ReactivePowerMode.MANUAL_MVAR && Math.Abs(nextTargetQ) < 0.05)
                            {
                                nextTargetQ = Math.Round(Math.Min(maxQ, Math.Max(0.5, maxQ * 0.65)), 2);
                            }
                            current = current with
                            {
                                ReactivePowerMode = parsedQ,
                                ReactivePowerTargetMvar = nextTargetQ
                            };
                        }
                    }
                    break;

                case CommandType.RENAME_TURBINE:
                {
                    cmd.Payload.TryGetValue("customName", out string? rawCustomName);
                    string? sanitized = TurbineUnitState.SanitizeCustomName(rawCustomName);
                    if (!string.Equals(current.CustomName, sanitized, StringComparison.Ordinal))
                    {
                        current = current with { CustomName = sanitized };
                        string display = sanitized is null ? "(default model name)" : sanitized;
                        events.Add(new EventEnvelope(
                            EventId: $"tur-rename-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "TURBINE_RENAMED",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "UNIT-101",
                            Summary: $"{current.TurbineId}: Unit display suffix updated to '{display}'.",
                            Metadata: new Dictionary<string, string>
                            {
                                ["customName"] = sanitized ?? string.Empty
                            }));
                    }
                    break;
                }

                case CommandType.SET_WAKE_STEERING_OFFSET:
                    if (TurbineLockoutPolicy.HasLoto(current.LockoutReasons))
                    {
                        EmitLotoBlockedAdvisory(events, current, input.Tick);
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: LOTO active."));
                        break;
                    }
                    if (TurbineLockoutPolicy.HasNonLotoHardSafetyLockout(current.LockoutReasons))
                    {
                        if (current.EmergencyStopLockout)
                        {
                            EmitLockoutBlockedAdvisory(events, current, input.Tick);
                        }
                        TurbineLockoutPolicy.DescribeNonLotoHardSafetyLockout(current.LockoutReasons, out string yawHardLabel, out _);
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: {yawHardLabel} active."));
                        break;
                    }
                    if (cmd.Issuer != CommandIssuer.DEBUG_TOOLS
                        && TurbineLockoutPolicy.TryGetStandardSubsystemControlBlocker(current, "Yaw wake-steering offset", stationAuxDeEnergized: false, underConstruction: false, lockWhenParked: true, out string yawBlockReason, out _))
                    {
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, yawBlockReason));
                        break;
                    }
                    if (cmd.Payload.TryGetValue("offsetDeg", out string? rawOffset)
                        && double.TryParse(rawOffset, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double parsedOffset))
                    {
                        double clampedOffset = Math.Round(Math.Clamp(parsedOffset, -15.0, 15.0), 1);
                        current = current with { TargetWakeSteeringOffsetDeg = clampedOffset };
                    }
                    break;

                case CommandType.COMMAND_YAW_UNTWIST:
                    if (TurbineLockoutPolicy.HasLoto(current.LockoutReasons))
                    {
                        EmitLotoBlockedAdvisory(events, current, input.Tick);
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: LOTO active."));
                        break;
                    }
                    if (TurbineLockoutPolicy.HasNonLotoHardSafetyLockout(current.LockoutReasons))
                    {
                        if (current.EmergencyStopLockout)
                        {
                            EmitLockoutBlockedAdvisory(events, current, input.Tick);
                        }
                        TurbineLockoutPolicy.DescribeNonLotoHardSafetyLockout(current.LockoutReasons, out string untwistHardLabel, out _);
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: {untwistHardLabel} active."));
                        break;
                    }
                    if (current.IsYawUntwistSequenceActive)
                    {
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: Yaw cable untwist already active."));
                        break;
                    }
                    if (cmd.Issuer != CommandIssuer.DEBUG_TOOLS
                        && TurbineLockoutPolicy.TryGetTransitionBlocker(current, "Yaw cable untwist", out string untwistTransReason, out _))
                    {
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, untwistTransReason));
                        break;
                    }
                    {
                        int untwistMinutes = TurbineUnitState.ComputeYawUntwistDurationTicks(
                            current.SafeTelemetry.CableTwistTurns,
                            current.SafeTelemetry.YawAngleDeg,
                            weather.WindDirectionDeg);
                        bool needsSpinDown = current.BreakerClosed || current.SafeTelemetry.RotorRpm > 0.1 || current.ActivePowerMw > 0.01;
                        if (needsSpinDown)
                        {
                            double localWindMps = weather.TurbineWindSamples.TryGetValue(current.TurbineId, out var untwistWs)
                                ? untwistWs.EffectiveWindSpeedMps
                                : weather.FreeStreamWindSpeedMps;
                            var (nominalDown, _) = ResolveNominalInertiaTicks(current, turbineModels);
                            var (pitchTicks, _) = ComputeSpinDownStageTicks(current, localWindMps, nominalDown, isEmergencyBraking: false);
                            current = current with
                            {
                                YawTwistHangFault = false,
                                YawUntwistAfterSpinDown = true,
                                YawUntwistRealigning = false,
                                TransitionPhase = TurbineTransitionPhase.SPINNING_DOWN_PITCH,
                                TransitionTicksRemaining = pitchTicks,
                                TransitionTotalTicks = pitchTicks,
                                SpinDownEmergencyBraking = false
                            };
                        }
                        else
                        {
                            current = current with
                            {
                                YawTwistHangFault = false,
                                YawUntwistAfterSpinDown = false,
                                YawUntwistRealigning = false,
                                TransitionPhase = TurbineTransitionPhase.YAW_UNTWISTING,
                                TransitionTicksRemaining = untwistMinutes,
                                TransitionTotalTicks = untwistMinutes,
                                OperationalState = TurbineOperationalState.YAW_CABLE_UNTWIST
                            };
                        }
                        events.Add(new EventEnvelope(
                            EventId: $"yaw-untwist-start-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "YAW_CABLE_UNTWIST_STARTED",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "YAW-103",
                            Summary: needsSpinDown
                                ? $"{current.TurbineId}: Staged pitch-to-feather spin-down and down-tower cable untwist initiated ({current.SafeTelemetry.CableTwistTurns:+0.00;-0.00;0.00} turns to 0.00, ~{untwistMinutes} min unwind)."
                                : $"{current.TurbineId}: Down-tower cable untwist cycle started ({current.SafeTelemetry.CableTwistTurns:+0.00;-0.00;0.00} turns to 0.00, ~{untwistMinutes} min).",
                            Metadata: OtMetadata.ForSensor(TurbineSensorIds.For(current.TurbineId).YawTwist, TurbineControllerIds.For(current.TurbineId).PlcYawn, turbineArchetype: current.Archetype)));
                    }
                    break;

                case CommandType.SET_TURBINE_PITCH_ALGORITHM:
                    if (TurbineLockoutPolicy.HasLoto(current.LockoutReasons))
                    {
                        EmitLotoBlockedAdvisory(events, current, input.Tick);
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: LOTO active."));
                        break;
                    }
                    if (TurbineLockoutPolicy.HasNonLotoHardSafetyLockout(current.LockoutReasons))
                    {
                        if (current.EmergencyStopLockout)
                        {
                            EmitLockoutBlockedAdvisory(events, current, input.Tick);
                        }
                        TurbineLockoutPolicy.DescribeNonLotoHardSafetyLockout(current.LockoutReasons, out string pitchHardLabel, out _);
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: {pitchHardLabel} active."));
                        break;
                    }
                    if (cmd.Issuer != CommandIssuer.DEBUG_TOOLS
                        && TurbineLockoutPolicy.TryGetTransitionBlocker(current, "Blade pitch profile", out string pitchTransReason, out _))
                    {
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, pitchTransReason));
                        break;
                    }
                    if (cmd.Payload.TryGetValue("algorithm", out string? rawAlgo)
                        && Enum.TryParse<PitchFeatherAlgorithm>(rawAlgo, ignoreCase: true, out var parsedAlgo)
                        && parsedAlgo != current.PitchAlgorithm)
                    {
                        current = current with
                        {
                            TargetPitchAlgorithm = parsedAlgo,
                            PitchAlgorithmTransitionTicks = 2
                        };
                    }
                    break;

                case CommandType.SET_TURBINE_ROTOR_LOCK_PIN:
                    if (cmd.Issuer != CommandIssuer.DEBUG_TOOLS
                        && TurbineLockoutPolicy.TryGetRotorLockPinBlocker(current, stationAuxDeEnergized: false, underConstruction: false, out string pinBlockReason, out _))
                    {
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, pinBlockReason));
                        break;
                    }
                    if (cmd.Payload.TryGetValue("engaged", out string? rawPin) && bool.TryParse(rawPin, out bool targetPinEngaged))
                    {
                        current = current with { RotorLockPinEngaged = targetPinEngaged };
                        events.Add(new EventEnvelope(
                            EventId: $"rotor-pin-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: targetPinEngaged ? "TURBINE_ROTOR_LOCK_PIN_ENGAGED" : "TURBINE_ROTOR_LOCK_PIN_RELEASED",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: targetPinEngaged ? "ROTOR-101" : "ROTOR-102",
                            Summary: targetPinEngaged
                                ? $"{current.TurbineId}: Mechanical rotor lock pin engaged (hub azimuth {current.SafeTelemetry.RotorHubAzimuthDeg:F0}Â°)."
                                : $"{current.TurbineId}: Mechanical rotor lock pin released.",
                            Metadata: OtMetadata.ForController(TurbineControllerIds.For(current.TurbineId).IoBrak, turbineArchetype: current.Archetype)));
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(
                            input.Tick,
                            EngineId.TURBINE_SUBSYSTEMS,
                            cmd,
                            ActuatorProgressState.COMPLETED,
                            targetPinEngaged ? $"{current.TurbineId}: Rotor lock pin engaged." : $"{current.TurbineId}: Rotor lock pin released."));
                    }
                    break;

                case CommandType.COMMAND_TURBINE_ROTOR_INDEX:
                    if (cmd.Issuer != CommandIssuer.DEBUG_TOOLS
                        && TurbineLockoutPolicy.TryGetRotorIndexBlocker(current, stationAuxDeEnergized: false, underConstruction: false, out string idxBlockReason, out _))
                    {
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, idxBlockReason));
                        break;
                    }
                    {
                        cmd.Payload.TryGetValue("mode", out string? idxMode);
                        double angleDeg = 0.0;
                        if (cmd.Payload.TryGetValue("angleDeg", out string? rawAng))
                        {
                            double.TryParse(rawAng, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out angleDeg);
                        }
                        double curAz = current.SafeTelemetry.RotorHubAzimuthDeg;
                        double targetAz = string.Equals(idxMode, "JOG", StringComparison.OrdinalIgnoreCase)
                            ? NormalizeCompassDeg(curAz + angleDeg)
                            : NormalizeCompassDeg(angleDeg);
                        current = current with
                        {
                            TransitionPhase = TurbineTransitionPhase.ROTOR_INDEXING,
                            TransitionTicksRemaining = 2,
                            TransitionTotalTicks = 2,
                            TargetRotorHubAzimuthDeg = targetAz
                        };
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(
                            input.Tick,
                            EngineId.TURBINE_SUBSYSTEMS,
                            cmd,
                            ActuatorProgressState.EXECUTING,
                            $"{current.TurbineId}: Rotor indexing to {targetAz:F0}Â°.",
                            estimatedTicksRemaining: 2));
                    }
                    break;

                case CommandType.SET_TURBINE_PITCH_MANUAL_FEATHER:
                    if (cmd.Issuer != CommandIssuer.DEBUG_TOOLS
                        && TurbineLockoutPolicy.TryGetManualFeatherBlocker(current, stationAuxDeEnergized: false, underConstruction: false, out string mfBlockReason, out _))
                    {
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, mfBlockReason));
                        break;
                    }
                    if (cmd.Payload.TryGetValue("enabled", out string? rawMf) && bool.TryParse(rawMf, out bool mfEnabled))
                    {
                        if (mfEnabled)
                        {
                            bool needsSpinDown = current.BreakerClosed || current.SafeTelemetry.RotorRpm > 0.1 || current.ActivePowerMw > 0.01;
                            if (needsSpinDown)
                            {
                                double localWindMps = weather.TurbineWindSamples.TryGetValue(current.TurbineId, out var mfWs)
                                    ? mfWs.EffectiveWindSpeedMps
                                    : weather.FreeStreamWindSpeedMps;
                                var (nominalDown, _) = ResolveNominalInertiaTicks(current, turbineModels);
                                var (pitchTicks, _) = ComputeSpinDownStageTicks(current, localWindMps, nominalDown, isEmergencyBraking: false);
                                current = current with
                                {
                                    ManualFeatherOverride = true,
                                    TransitionPhase = TurbineTransitionPhase.SPINNING_DOWN_PITCH,
                                    TransitionTicksRemaining = pitchTicks,
                                    TransitionTotalTicks = pitchTicks,
                                    SpinDownEmergencyBraking = false
                                };
                            }
                            else
                            {
                                current = current with
                                {
                                    ManualFeatherOverride = true,
                                    ParkedByOperator = true,
                                    BreakerClosed = false,
                                    OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
                                    Telemetry = current.SafeTelemetry with { PitchAngleDeg = 88.0 }
                                };
                            }
                            events.Add(ActionButtonCatalog.CreateReceiptEvent(
                                input.Tick,
                                EngineId.TURBINE_SUBSYSTEMS,
                                cmd,
                                ActuatorProgressState.COMPLETED,
                                $"{current.TurbineId}: Manual feather (88Â°) override engaged."));
                        }
                        else
                        {
                            current = current with { ManualFeatherOverride = false };
                            events.Add(ActionButtonCatalog.CreateReceiptEvent(
                                input.Tick,
                                EngineId.TURBINE_SUBSYSTEMS,
                                cmd,
                                ActuatorProgressState.COMPLETED,
                                $"{current.TurbineId}: Auto pitch mode restored."));
                        }
                    }
                    break;

                case CommandType.COMMAND_TURBINE_PITCH_EXERCISE:
                    if (cmd.Issuer != CommandIssuer.DEBUG_TOOLS
                        && TurbineLockoutPolicy.TryGetPitchExerciseBlocker(current, stationAuxDeEnergized: false, underConstruction: false, out string exBlockReason, out _))
                    {
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, exBlockReason));
                        break;
                    }
                    current = current with
                    {
                        TransitionPhase = TurbineTransitionPhase.PITCH_EXERCISING,
                        TransitionTicksRemaining = 3,
                        TransitionTotalTicks = 3
                    };
                    events.Add(ActionButtonCatalog.CreateReceiptEvent(
                        input.Tick,
                        EngineId.TURBINE_SUBSYSTEMS,
                        cmd,
                        ActuatorProgressState.EXECUTING,
                        $"{current.TurbineId}: Full-stroke pitch exercise started.",
                        estimatedTicksRemaining: 3));
                    break;

                case CommandType.ENGAGE_TURBINE_LOTO:
                    if (current.LotoLocked)
                    {
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.COMPLETED, $"{current.TurbineId}: LOTO already active."));
                        break;
                    }
                    if (current.TransitionPhase is TurbineTransitionPhase.ENGAGING_LOTO or TurbineTransitionPhase.REMOVING_LOTO)
                    {
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.EXECUTING, $"{current.TurbineId}: LOTO verification in progress."));
                        break;
                    }

                    bool isCatastrophicOrEmergencySecured = current.CatastrophicFailure
                        || current.NacelleFireActive
                        || current.EmergencyStopLockout;

                    bool isSafelyParkedForLoto = current.TransitionPhase == TurbineTransitionPhase.NONE
                        && !current.IsYawUntwistSequenceActive
                        && (current.ParkedByOperator || isCatastrophicOrEmergencySecured);

                    if (!isSafelyParkedForLoto)
                    {
                        events.Add(new EventEnvelope(
                            EventId: $"loto-need-park-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "LOTO_REQUIRES_PARK_FIRST",
                            Severity: AlarmSeverity.ADVISORY,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "LOTO-202",
                            Summary: $"{current.TurbineId}: LOTO engagement rejected. Unit not parked (rotor energized/spinning).",
                            Metadata: new Dictionary<string, string>
                            {
                                ["sensorSource"] = $"Safety Interlock & LOTO Panel ({current.TurbineId})"
                            }));
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: Unit must be parked before LOTO."));
                        break;
                    }

                    // 3-tick physical LOTO verification & padlock engagement transition (Playtest #9 / #21).
                    current = current with
                    {
                        ParkedByOperator = true,
                        BreakerClosed = false,
                        TransitionPhase = TurbineTransitionPhase.ENGAGING_LOTO,
                        TransitionTicksRemaining = 3,
                        TransitionTotalTicks = 3
                    };
                    events.Add(ActionButtonCatalog.CreateReceiptEvent(
                        input.Tick,
                        EngineId.TURBINE_SUBSYSTEMS,
                        cmd,
                        ActuatorProgressState.EXECUTING,
                        $"{current.TurbineId}: Engaging LOTO (3 min verification)...",
                        estimatedTicksRemaining: 3));
                    break;

                case CommandType.REMOVE_TURBINE_LOTO:
                    if (current.TransitionPhase is TurbineTransitionPhase.ENGAGING_LOTO or TurbineTransitionPhase.REMOVING_LOTO)
                    {
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.EXECUTING, $"{current.TurbineId}: LOTO verification in progress."));
                        break;
                    }
                    if (current.LotoLocked)
                    {
                        var activeConst = input.ReadOnlyWorld.WorkEmergency.ActiveConstructionProject;
                        if (activeConst is not null
                            && activeConst.Stage == ConstructionStage.DEMOBILIZING
                            && (string.Equals(activeConst.TurbineId, current.TurbineId, StringComparison.OrdinalIgnoreCase)
                                || activeConst.RequiredAdjacentLotoUnitIds.Contains(current.TurbineId, StringComparer.OrdinalIgnoreCase)))
                        {
                            events.Add(new EventEnvelope(
                                EventId: $"loto-demob-blk-{current.TurbineId}-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                                TargetEntityId: current.TurbineId,
                                EventType: "LOTO_COMMAND_BLOCKED",
                                Severity: AlarmSeverity.ADVISORY,
                                Visibility: EventVisibility.PLAYER_SCADA,
                                AlarmCode: "LOTO-203",
                                Summary: $"{current.TurbineId}: LOTO removal held: construction crew still demobilizing ({activeConst.StageTicksRemaining} min remaining).",
                                Metadata: new Dictionary<string, string>
                                {
                                    ["sensorSource"] = $"Safety Interlock & LOTO Panel ({current.TurbineId})",
                                    ["isLoto"] = "true"
                                }));
                            events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: Construction crew still demobilizing."));
                            break;
                        }

                        // 3-tick physical LOTO tag removal & zero-energy verification transition (Playtest #9 / #21).
                        current = current with
                        {
                            ParkedByOperator = true,
                            BreakerClosed = false,
                            TransitionPhase = TurbineTransitionPhase.REMOVING_LOTO,
                            TransitionTicksRemaining = 3,
                            TransitionTotalTicks = 3
                        };
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(
                            input.Tick,
                            EngineId.TURBINE_SUBSYSTEMS,
                            cmd,
                            ActuatorProgressState.EXECUTING,
                            $"{current.TurbineId}: Removing LOTO (3 min verification)...",
                            estimatedTicksRemaining: 3));
                    }
                    else
                    {
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.COMPLETED, $"{current.TurbineId}: LOTO already clear."));
                    }
                    break;

                case CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK:
                    if (current.LotoLocked)
                    {
                        EmitLotoBlockedAdvisory(events, current, input.Tick);
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: LOTO active."));
                        break;
                    }
                    if (current.CatastrophicFailure || current.NacelleFireActive || current.EmergencyStopLockout)
                    {
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: Unit locked out."));
                        break;
                    }
                    if (current.IsYawUntwistSequenceActive)
                    {
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: Locked during yaw cable untwist."));
                        break;
                    }
                    if (current.TransitionPhase is TurbineTransitionPhase.STARTING_YAW_ALIGNMENT or TurbineTransitionPhase.STARTING_BRAKE_RELEASE or TurbineTransitionPhase.STARTING_GRID_SYNC)
                    {
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: Spin-up in progress; wait for grid synchronization."));
                        break;
                    }
                    if (!current.ParkedByOperator && current.TransitionPhase is not (TurbineTransitionPhase.SPINNING_DOWN_PITCH or TurbineTransitionPhase.SPINNING_DOWN_BREAKER or TurbineTransitionPhase.SPINNING_DOWN_BRAKE))
                    {
                        double localWindMps = weather.TurbineWindSamples.TryGetValue(current.TurbineId, out var parkWs)
                            ? parkWs.EffectiveWindSpeedMps
                            : weather.FreeStreamWindSpeedMps;
                        var (nominalDown, _) = ResolveNominalInertiaTicks(current, turbineModels);
                        var (pitchTicks, brakeTicks) = ComputeSpinDownStageTicks(current, localWindMps, nominalDown, isEmergencyBraking: false, weather.AirDensityKgM3, turbineModels);
                        bool alreadyFeatheredStopped = current.SafeTelemetry.RotorRpm <= 0.15 && current.SafeTelemetry.PitchAngleDeg >= 85.0;
                        int estTotalMin = alreadyFeatheredStopped ? 1 : Math.Max(1, pitchTicks + brakeTicks);
                        current = current with
                        {
                            TransitionPhase = pitchTicks > 0 ? TurbineTransitionPhase.SPINNING_DOWN_PITCH : TurbineTransitionPhase.SPINNING_DOWN_BRAKE,
                            TransitionTicksRemaining = pitchTicks > 0 ? pitchTicks : Math.Max(1, brakeTicks),
                            TransitionTotalTicks = pitchTicks > 0 ? pitchTicks : Math.Max(1, brakeTicks),
                            SpinDownEmergencyBraking = false
                        };
                        events.Add(new EventEnvelope(
                            EventId: $"park-start-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "TURBINE_PARK_INITIATED",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                            AlarmCode: null,
                            Summary: $"{current.TurbineId}: Spin-down initiated (~{estTotalMin} min). Pitching blades to feather and ramping RPM down."));
                    }
                    break;

                case CommandType.EMERGENCY_STOP_TURBINE:
                    if (current.LotoLocked)
                    {
                        EmitLotoBlockedAdvisory(events, current, input.Tick);
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(
                            input.Tick,
                            EngineId.TURBINE_SUBSYSTEMS,
                            cmd,
                            ActuatorProgressState.REJECTED,
                            $"{current.TurbineId}: LOTO active."));
                        break;
                    }
                    if (current.EmergencyStopLockout || current.TransitionPhase == TurbineTransitionPhase.ENGAGING_LOTO)
                    {
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(
                            input.Tick,
                            EngineId.TURBINE_SUBSYSTEMS,
                            cmd,
                            ActuatorProgressState.REJECTED,
                            current.TransitionPhase == TurbineTransitionPhase.ENGAGING_LOTO
                                ? $"{current.TurbineId}: Unit is already parked and engaging LOTO."
                                : $"{current.TurbineId}: Unit E-Stop already active."));
                        break;
                    }
                    {
                        tel = current.SafeTelemetry;
                        double effectiveWind = weather.TurbineWindSamples.TryGetValue(current.TurbineId, out var ws)
                            ? Math.Max(ws.EffectiveWindSpeedMps, weather.FreeStreamWindSpeedMps)
                            : weather.FreeStreamWindSpeedMps;
                        bool isHighWind = effectiveWind >= EmergencyStopHighWindThresholdMps;
                        TurbineModelPreset? emModelPreset = null;
                        if (turbineModels is not null)
                        {
                            turbineModels.TryGetValue(current.ModelId, out emModelPreset);
                        }
                        var emRp = TurbineRotorDynamics.ResolvePhysics(emModelPreset, current.RotorDiameterM, current.RatedPowerMw, current.Archetype);
                        double rpmRatio = Math.Clamp(tel.RotorRpm / Math.Max(1.0, emRp.RatedRotorRpm), 0.0, 1.45);
                        bool hasSignificantKe = tel.RotorRpm > emRp.BrakeEngagementMaxRpm;

                        // Step the first tick of emergency braking through the calibrated 1/2 J w^2 solver (BL-182).
                        var emStep = TurbineRotorDynamics.StepRotorTick(new RotorStepInput(
                            Preset: emModelPreset,
                            Archetype: current.Archetype,
                            RotorDiameterM: current.RotorDiameterM,
                            RatedPowerMw: current.RatedPowerMw,
                            CurrentRpm: tel.RotorRpm,
                            CurrentPitchDeg: tel.PitchAngleDeg,
                            CurrentBrakeDiscTempC: tel.BrakeDiscTempC,
                            CurrentBrakePadWearPct: tel.BrakePadWearPct,
                            WindSpeedMps: effectiveWind,
                            AirDensityKgM3: weather.AirDensityKgM3,
                            AmbientTempC: weather.AmbientTempC,
                            YawErrorDeg: tel.YawErrorDeg,
                            BladeIcePct: current.BladeIceAccumulationPct,
                            LeadingEdgeErosionPct: tel.LeadingEdgeErosionPct,
                            PitchReservePct: tel.PitchReservePct,
                            PitchBearingWearPct: 10.0,
                            DerateFactor: 0.0,
                            AlgoPitchBiasDeg: 0.0,
                            HwrtPitchExtraDeg: 0.0,
                            BreakerClosed: false,
                            HoldingBrakeEngaged: false,
                            Mode: RotorOperatingMode.EmergencyStop,
                            StepMinutes: 1));

                        double rotorStressDelta = hasSignificantKe
                            ? Math.Round((isHighWind ? 2.6 : 1.6) * rpmRatio, 2)
                            : 0.0;
                        double gearStressDelta = current.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS
                            ? 0.0
                            : Math.Round(rotorStressDelta * 1.45, 2);
                        double brakeDiscTemp = emStep.NextBrakeDiscTempC;
                        double padWearAfter = emStep.NextBrakePadWearPct;
                        // Fire ignition requires genuine kinetic energy arrested in high wind or overheated worn pads (never on a stationary unit!).
                        double energyRatio = emStep.BrakeEnergyDissipatedMj / Math.Max(0.5, emRp.RatedKineticEnergyMj);
                        double fireChance = (hasSignificantKe && isHighWind && energyRatio >= 0.20)
                            ? Math.Clamp(EmergencyStopHighWindFireChance * Math.Clamp(energyRatio + (tel.BrakePadWearPct / 200.0), 0.5, 2.5), 0.0, 0.20)
                            : 0.0;
                        bool fireIgnited = fireChance > 0.0 && input.Rng.DeriveSubstream($"{current.TurbineId}-estop-fire").NextUnitDouble() < fireChance;

                        if (fireIgnited)
                        {
                            tel = tel with
                            {
                                HoldingBrakeEngaged = true,
                                RotorRpm = emStep.NextRpm,
                                GeneratorRpm = emStep.NextGeneratorRpm,
                                PitchAngleDeg = emStep.NextPitchDeg,
                                BrakePadWearPct = Math.Min(100.0, Math.Round(padWearAfter + 12.0, 2)),
                                LeadingEdgeErosionPct = Math.Min(100.0, Math.Round(tel.LeadingEdgeErosionPct + rotorStressDelta, 2)),
                                GearboxWearPct = Math.Min(100.0, Math.Round(tel.GearboxWearPct + gearStressDelta, 2)),
                                BrakeDiscTempC = Math.Max(brakeDiscTemp, 245.0),
                                GearboxOilTempC = Math.Max(tel.GearboxOilTempC, 188.0),
                                SmokeDetected = true
                            };
                            current = current with
                            {
                                ParkedByOperator = true,
                                BreakerClosed = false,
                                TransitionPhase = TurbineTransitionPhase.NONE,
                                TransitionTicksRemaining = 0,
                                TransitionTotalTicks = 0,
                                SpinDownEmergencyBraking = false,
                                YawUntwistAfterSpinDown = false,
                                EmergencyStopLockout = true,
                                EmergencyInspectionCompleted = false,
                                EmergencyRepairCompleted = false,
                                CatastrophicFailure = true,
                                NacelleFireActive = true,
                                OverallHealthPct = Math.Min(current.OverallHealthPct, 8.0),
                                Telemetry = tel
                            };
                            events.Add(new EventEnvelope(
                                EventId: $"fire-902-{current.TurbineId}-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                                TargetEntityId: current.TurbineId,
                                EventType: "EMERGENCY_STOP_NACELLE_FIRE",
                                Severity: AlarmSeverity.EMERGENCY,
                                Visibility: EventVisibility.PLAYER_SCADA,
                                AlarmCode: "FIRE-902",
                                Summary: "Nacelle fire detected. Breaker automatically opened to isolate unit. Dispatch Emergency Services (Fire / 911).",
                                Metadata: OtMetadata.ForSensor(TurbineSensorIds.For(current.TurbineId).SmokeOpt, TurbineControllerIds.For(current.TurbineId).PlcYawn, turbineArchetype: current.Archetype, readingDisplay: "SMOKE / FLAME ALARM", extra: [new("brakeDiscTempC", $"{tel.BrakeDiscTempC:F1} °C")])));
                        }
                        else
                        {
                            // Let TryEvaluateTransitionOrStoppedState perform the single authoritative StepRotorTick for this tick
                            // so Emergency Stop never double-steps physics on the trigger tick.
                            bool needsBrakeDecel = tel.RotorRpm > 0.05;
                            current = current with
                            {
                                ParkedByOperator = true,
                                BreakerClosed = false,
                                TransitionPhase = TurbineTransitionPhase.NONE,
                                TransitionTicksRemaining = 0,
                                TransitionTotalTicks = 0,
                                SpinDownEmergencyBraking = needsBrakeDecel,
                                YawUntwistAfterSpinDown = false,
                                EmergencyStopLockout = true,
                                EmergencyInspectionCompleted = false,
                                EmergencyRepairCompleted = false,
                                Telemetry = tel with
                                {
                                    HoldingBrakeEngaged = true,
                                    LeadingEdgeErosionPct = Math.Min(100.0, Math.Round(tel.LeadingEdgeErosionPct + rotorStressDelta, 2)),
                                    GearboxWearPct = Math.Min(100.0, Math.Round(tel.GearboxWearPct + gearStressDelta, 2))
                                }
                            };
                            events.Add(new EventEnvelope(
                                EventId: $"estop-{current.TurbineId}-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                                TargetEntityId: current.TurbineId,
                                EventType: "TURBINE_EMERGENCY_STOP",
                                Severity: isHighWind ? AlarmSeverity.WARNING : AlarmSeverity.ADVISORY,
                                Visibility: EventVisibility.PLAYER_SCADA,
                                AlarmCode: "BRAKE-201",
                                Summary: $"E-Stop activated. Emergency braking engaged (disc temp {brakeDiscTemp:F1} C). Breaker automatically opened to isolate unit. E-Stop safety interlock engaged; remote restart disabled.",
                                Metadata: new Dictionary<string, string>
                                {
                                    ["commandSource"] = "UNIT EMERGENCY",
                                    ["readingDisplay"] = $"Disc {brakeDiscTemp:F1} C",
                                    ["sensorSource"] = "CMD: UNIT EMERGENCY",
                                    ["brakeDiscTempC"] = $"{brakeDiscTemp:F1} °C"
                                }));
                            events.Add(new EventEnvelope(
                                EventId: $"emerg-401-{current.TurbineId}-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                                TargetEntityId: current.TurbineId,
                                EventType: "TURBINE_EMERGENCY_STOP_LOCKOUT",
                                Severity: AlarmSeverity.CRITICAL,
                                Visibility: EventVisibility.PLAYER_SCADA,
                                AlarmCode: "EMERG-401",
                                Summary: "Unit Emergency Stop safety lockout active. Complete mandatory safety inspection, brake/drivetrain repair, and SYS ARM before returning unit to service.",
                                Metadata: new Dictionary<string, string>
                                {
                                    ["commandSource"] = "UNIT EMERGENCY",
                                    ["sensorSource"] = $"Safety Interlock & E-Stop Panel ({current.TurbineId})"
                                }));
                        }
                    }
                    break;

                case CommandType.ARM_TURBINE_EMERGENCY:
                    if (!current.EmergencyStopLockout
                        || !current.EmergencyInspectionCompleted
                        || !current.EmergencyRepairCompleted
                        || current.CatastrophicFailure
                        || current.NacelleFireActive)
                    {
                        events.Add(new EventEnvelope(
                            EventId: $"unit-sysarm-blk-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "UNIT_EMERGENCY_SYS_ARM_BLOCKED",
                            Severity: AlarmSeverity.WARNING,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "EMERG-201",
                            Summary: $"{current.TurbineId}: SYS ARM blocked. Mandatory safety inspection and brake repair must complete first.",
                            Metadata: new Dictionary<string, string>
                            {
                                ["sensorSource"] = $"Safety Interlock & E-Stop Panel ({current.TurbineId})"
                            }));
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: SYS ARM prerequisites incomplete."));
                        break;
                    }

                    if (current.TransitionPhase != TurbineTransitionPhase.EMERGENCY_SYS_ARMING)
                    {
                        current = current with
                        {
                            TransitionPhase = TurbineTransitionPhase.EMERGENCY_SYS_ARMING,
                            TransitionTicksRemaining = 5,
                            TransitionTotalTicks = 5,
                            YawUntwistAfterSpinDown = false
                        };
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(
                            input.Tick,
                            EngineId.TURBINE_SUBSYSTEMS,
                            cmd,
                            ActuatorProgressState.EXECUTING,
                            $"{current.TurbineId}: SYS ARM interlock self-check initiated.",
                            estimatedTicksRemaining: 5));
                    }
                    break;

                case CommandType.COMMAND_TURBINE_RESTART:
                    if (input.ReadOnlyWorld.PlantBessGrid.PlantEmergencyActive)
                    {
                        events.Add(new EventEnvelope(
                            EventId: $"emerg-tur-blk-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "PLANT_EMERGENCY_COMMAND_BLOCKED",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "EMERG-202",
                            Summary: $"{current.TurbineId}: Turbine start command failed. Plant Emergency isolation is active.",
                            Metadata: new Dictionary<string, string>
                            {
                                ["sensorSource"] = "Plant Emergency Shutdown Controller"
                            }));
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: Plant Emergency active."));
                        break;
                    }
                    if (TurbineLockoutPolicy.HasLoto(current.LockoutReasons))
                    {
                        EmitLotoBlockedAdvisory(events, current, input.Tick);
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: LOTO active."));
                        break;
                    }
                    if (current.HasLockout(TurbineLockoutReason.EmergencyStop))
                    {
                        EmitLockoutBlockedAdvisory(events, current, input.Tick);
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: Emergency lockout active."));
                        break;
                    }
                    if (TurbineLockoutPolicy.HasNonLotoHardSafetyLockout(current.LockoutReasons))
                    {
                        TurbineLockoutPolicy.DescribeNonLotoHardSafetyLockout(current.LockoutReasons, out string hardLabel, out _);
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: {hardLabel} active."));
                        break;
                    }
                    if (TurbineLockoutPolicy.TryGetHardwareFaultRestartBlocker(
                        current.LockoutReasons,
                        current.TurbineId,
                        out var blockingHwFault,
                        out string hwAlarmCode,
                        out _,
                        out _))
                    {
                        EmitHardwareFaultRestartOrBreakerBlockedAdvisory(events, current.TurbineId, blockingHwFault, hwAlarmCode, isBreakerClose: false, input.Tick);
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(
                            input.Tick,
                            EngineId.TURBINE_SUBSYSTEMS,
                            cmd,
                            ActuatorProgressState.REJECTED,
                            $"{current.TurbineId}: {hwAlarmCode} safety lockout active."));
                        break;
                    }
                    if (current.IsYawUntwistSequenceActive)
                    {
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: Locked during yaw cable untwist."));
                        break;
                    }
                    if (current.TransitionPhase is TurbineTransitionPhase.SPINNING_DOWN_PITCH or TurbineTransitionPhase.SPINNING_DOWN_BREAKER or TurbineTransitionPhase.SPINNING_DOWN_BRAKE)
                    {
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: Spin-down in progress; wait for rotor park."));
                        break;
                    }
                    if (current.EffectiveRotorLockPinEngaged)
                    {
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: Rotor lock pin engaged; release lock pin before Spin-Up / Run."));
                        break;
                    }
                    if (current.ManualFeatherOverride)
                    {
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: Manual feather override active; restore Auto Pitch before Spin-Up / Run."));
                        break;
                    }
                    if (!IsTurbineFeederEnergized(current, input.ReadOnlyWorld.PlantBessGrid, out string startFeederReason))
                    {
                        events.Add(new EventEnvelope(
                            EventId: $"elec-202-start-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: EventTypes.TurbineStartBlockedFeederOpen,
                            Severity: AlarmSeverity.ADVISORY,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "ELEC-202",
                            Summary: $"{current.TurbineId}: Cannot start: {startFeederReason}",
                            Metadata: OtMetadata.ForController(TurbineControllerIds.For(current.TurbineId).PlcConv, turbineArchetype: current.Archetype)));
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: {startFeederReason}"));
                        break;
                    }
                    if (TryHandleBearingTripRestartOverride(cmd, ref current, ref internalState, input.Tick, events))
                    {
                        break;
                    }
                    if (cmd.Issuer != CommandIssuer.DEBUG_TOOLS
                        && (current.SafeTelemetry.StatorWindingTempC >= 100.0 || current.SafeTelemetry.ConverterTempC >= 86.0))
                    {
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(
                            input.Tick,
                            EngineId.TURBINE_SUBSYSTEMS,
                            cmd,
                            ActuatorProgressState.REJECTED,
                            $"{current.TurbineId}: Thermal cooldown active (stator {current.SafeTelemetry.StatorWindingTempC:F1} °C, converter {current.SafeTelemetry.ConverterTempC:F1} °C). Restart blocked until cooled."));
                        break;
                    }
                    if (current.ParkedByOperator || !current.BreakerClosed)
                    {
                        var (_, nominalUp) = ResolveNominalInertiaTicks(current, turbineModels);
                        var (brakeRelTicks, syncTicks) = ComputeSpinUpStageTicks(nominalUp);
                        double yawErrDeg = ComputeYawErrorDeg(current.SafeTelemetry.YawAngleDeg, weather.WindDirectionDeg);
                        if (Math.Abs(yawErrDeg) > PreStartYawAlignEnterDeg)
                        {
                            if (current.YawMotorFailed)
                            {
                                events.Add(ActionButtonCatalog.CreateReceiptEvent(
                                    input.Tick,
                                    EngineId.TURBINE_SUBSYSTEMS,
                                    cmd,
                                    ActuatorProgressState.REJECTED,
                                    $"{current.TurbineId}: Yaw motor failed; cannot perform pre-start yaw alignment."));
                                break;
                            }
                            var (_, alignTicks) = ComputePreStartYawAlignmentPlan(
                                current.SafeTelemetry.YawAngleDeg,
                                current.SafeTelemetry.CableTwistTurns,
                                weather.WindDirectionDeg);
                            int totalEst = Math.Max(1, alignTicks) + brakeRelTicks + syncTicks;
                            current = current with
                            {
                                ParkedByOperator = false,
                                TransitionPhase = TurbineTransitionPhase.STARTING_YAW_ALIGNMENT,
                                TransitionTicksRemaining = Math.Max(1, alignTicks),
                                TransitionTotalTicks = Math.Max(1, alignTicks),
                                SpinDownEmergencyBraking = false
                            };
                            events.Add(new EventEnvelope(
                                EventId: $"start-init-{current.TurbineId}-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                                TargetEntityId: current.TurbineId,
                                EventType: "TURBINE_STARTUP_INITIATED",
                                Severity: AlarmSeverity.INFO,
                                Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                                AlarmCode: null,
                                Summary: $"{current.TurbineId}: Startup sequence initiated (~{totalEst} min). Aligning nacelle into wind ({yawErrDeg:+0.0;-0.0;0.0} deg error) before releasing holding brake."));
                        }
                        else
                        {
                            current = current with
                            {
                                ParkedByOperator = false,
                                TransitionPhase = TurbineTransitionPhase.STARTING_BRAKE_RELEASE,
                                TransitionTicksRemaining = brakeRelTicks,
                                TransitionTotalTicks = brakeRelTicks,
                                SpinDownEmergencyBraking = false
                            };
                            events.Add(new EventEnvelope(
                                EventId: $"start-init-{current.TurbineId}-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                                TargetEntityId: current.TurbineId,
                                EventType: "TURBINE_STARTUP_INITIATED",
                                Severity: AlarmSeverity.INFO,
                                Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                                AlarmCode: null,
                                Summary: $"{current.TurbineId}: Startup sequence initiated (~{brakeRelTicks + syncTicks} min). Releasing holding brake and unwinding blade pitch."));
                        }
                    }
                    break;

                case CommandType.REBOOT_TURBINE_CONTROLLER:
                    if (TurbineLockoutPolicy.HasLoto(current.LockoutReasons))
                    {
                        EmitLotoBlockedAdvisory(events, current, input.Tick);
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: LOTO active."));
                        break;
                    }
                    if (current.HasLockout(TurbineLockoutReason.EmergencyStop))
                    {
                        EmitLockoutBlockedAdvisory(events, current, input.Tick);
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: Emergency lockout active."));
                        break;
                    }
                    if (TurbineLockoutPolicy.HasNonLotoHardSafetyLockout(current.LockoutReasons))
                    {
                        TurbineLockoutPolicy.DescribeNonLotoHardSafetyLockout(current.LockoutReasons, out string hardLabel, out _);
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: {hardLabel} active."));
                        break;
                    }
                    if (cmd.Issuer != CommandIssuer.DEBUG_TOOLS
                        && TurbineLockoutPolicy.TryGetPlcRebootBlocker(current, stationAuxDeEnergized: false, underConstruction: false, out string rebootBlockReason, out _))
                    {
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, rebootBlockReason));
                        break;
                    }
                    // Abort any in-progress turbine actuators cleanly when PLC goes offline for reboot (Offline Systems Rule).
                    current = AbortInProgressTurbineActuators(current, input.Tick, events, $"{current.TurbineId}: In-progress command aborted due to local PLC reboot.");
                    // Staged 2-tick PLC firmware reboot & relay self-test (clears soft electrical trips, NOT physical seizure/fire).
                    current = current with
                    {
                        PlcHeartbeatOk = false,
                        TransitionPhase = TurbineTransitionPhase.PLC_REBOOTING,
                        TransitionTicksRemaining = 2
                    };
                    events.Add(ActionButtonCatalog.CreateReceiptEvent(
                        input.Tick,
                        EngineId.TURBINE_SUBSYSTEMS,
                        cmd,
                        ActuatorProgressState.EXECUTING,
                        $"{current.TurbineId}: Local PLC rebooting.",
                        estimatedTicksRemaining: 2));
                    break;

                case CommandType.REBOOT_OT_CONTROLLER:
                case CommandType.RUN_CONTROLLER_DIAGNOSTIC:
                case CommandType.FORCE_POLL_RTU:
                case CommandType.DEBUG_SET_CONTROLLER_STATE:
                    TryHandleTurbineControllerCommand(ref current, cmd, input.Tick, ctrlDefs, ctrlStates, events);
                    break;

                case CommandType.OPEN_ELECTRICAL_BREAKER:
                    if (cmd.Issuer != CommandIssuer.DEBUG_TOOLS
                        && TurbineLockoutPolicy.TryGetStandardSubsystemControlBlocker(current, "Unit MV breaker", stationAuxDeEnergized: false, underConstruction: false, lockWhenParked: false, out string openBrkBlockReason, out _))
                    {
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, openBrkBlockReason));
                        break;
                    }
                    current = current with { BreakerClosed = false };
                    break;

                case CommandType.CLOSE_ELECTRICAL_BREAKER:
                    if (TurbineLockoutPolicy.HasLoto(current.LockoutReasons))
                    {
                        EmitLotoBlockedAdvisory(events, current, input.Tick);
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: LOTO active."));
                        break;
                    }
                    if (current.HasLockout(TurbineLockoutReason.EmergencyStop))
                    {
                        EmitLockoutBlockedAdvisory(events, current, input.Tick);
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: Emergency lockout active."));
                        break;
                    }
                    if (TurbineLockoutPolicy.HasNonLotoHardSafetyLockout(current.LockoutReasons))
                    {
                        TurbineLockoutPolicy.DescribeNonLotoHardSafetyLockout(current.LockoutReasons, out string brkHardLabel, out _);
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: {brkHardLabel} active."));
                        break;
                    }
                    if (cmd.Issuer != CommandIssuer.DEBUG_TOOLS
                        && TurbineLockoutPolicy.TryGetTransitionBlocker(current, "Unit MV breaker", out string closeBrkTransReason, out _))
                    {
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, closeBrkTransReason));
                        break;
                    }
                    if (current.EffectiveRotorLockPinEngaged)
                    {
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: Rotor lock pin engaged; release lock pin before closing breaker."));
                        break;
                    }
                    if (current.ManualFeatherOverride)
                    {
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: Manual feather override active; restore Auto Pitch before closing breaker."));
                        break;
                    }
                    if (cmd.Issuer != CommandIssuer.DEBUG_TOOLS
                        && !IsTurbineFeederEnergized(current, input.ReadOnlyWorld.PlantBessGrid, out string closeBrkFeederReason))
                    {
                        events.Add(new EventEnvelope(
                            EventId: $"elec-202-brk-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: EventTypes.TurbineStartBlockedFeederOpen,
                            Severity: AlarmSeverity.ADVISORY,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "ELEC-202",
                            Summary: $"{current.TurbineId}: Cannot close unit breaker: {closeBrkFeederReason}",
                            Metadata: OtMetadata.ForController(TurbineControllerIds.For(current.TurbineId).PlcConv, turbineArchetype: current.Archetype)));
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: {closeBrkFeederReason}"));
                        break;
                    }
                    if (TurbineLockoutPolicy.TryGetHardwareFaultRestartBlocker(
                        current.LockoutReasons,
                        current.TurbineId,
                        out var brkHwFault,
                        out string brkHwCode,
                        out _,
                        out _))
                    {
                        EmitHardwareFaultRestartOrBreakerBlockedAdvisory(events, current.TurbineId, brkHwFault, brkHwCode, isBreakerClose: true, input.Tick);
                        break;
                    }
                    if (TurbineLockoutPolicy.CanCloseBreaker(current.LockoutReasons, input.ReadOnlyWorld.PlantBessGrid.PlantEmergencyActive))
                    {
                        if (cmd.Issuer != CommandIssuer.DEBUG_TOOLS
                            && (current.SafeTelemetry.StatorWindingTempC >= 100.0 || current.SafeTelemetry.ConverterTempC >= 86.0))
                        {
                            events.Add(ActionButtonCatalog.CreateReceiptEvent(
                                input.Tick,
                                EngineId.TURBINE_SUBSYSTEMS,
                                cmd,
                                ActuatorProgressState.REJECTED,
                                $"{current.TurbineId}: Thermal cooldown active (stator {current.SafeTelemetry.StatorWindingTempC:F1} °C, converter {current.SafeTelemetry.ConverterTempC:F1} °C). Breaker close blocked until cooled."));
                            break;
                        }
                        current = current with { BreakerClosed = true };
                    }
                    break;

                case CommandType.DEBUG_INJECT_TURBINE_FAULT:
                    if (cmd.Payload.TryGetValue("faultType", out string? faultType))
                    {
                        tel = current.SafeTelemetry;
                        if (string.Equals(faultType, "GROUND_FAULT", StringComparison.OrdinalIgnoreCase))
                        {
                            bool moistWasAlert = current.NacelleMoistureAlert;
                            current = current with { GroundFaultAlarm = true, BreakerClosed = false, NacelleMoistureAlert = true };
                            events.Add(new EventEnvelope(
                                EventId: $"dbg-elec402-{current.TurbineId}-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                                TargetEntityId: current.TurbineId,
                                EventType: "TURBINE_GROUND_FAULT_TRIP",
                                Severity: AlarmSeverity.CRITICAL,
                                Visibility: EventVisibility.PLAYER_SCADA,
                                AlarmCode: "ELEC-402",
                                Summary: $"{current.TurbineId}: Electrical ground-fault protection trip. Breaker open.",
                                Metadata: new Dictionary<string, string>
                                {
                                    ["sensorSource"] = $"Converter Ground-Fault Relay (IED-04 @ {current.TurbineId}) [Debug]"
                                }));
                            if (!moistWasAlert && ConverterElectricalSubsystemModule.IsTurbineSensorHealthy(current, TurbineSensorIds.For(current.TurbineId).MoistPrb))
                            {
                                events.Add(new EventEnvelope(
                                    EventId: $"dbg-moist201-{current.TurbineId}-t{input.Tick}",
                                    Tick: input.Tick,
                                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                                    TargetEntityId: current.TurbineId,
                                    EventType: "NACELLE_MOISTURE_INGRESS_ALERT",
                                    Severity: AlarmSeverity.WARNING,
                                    Visibility: EventVisibility.PLAYER_SCADA,
                                    AlarmCode: "MOIST-201",
                                    Summary: $"{current.TurbineId}: Nacelle moisture ingress detected. Enclosure condensation risk.",
                                    Metadata: new Dictionary<string, string>
                                    {
                                        ["controllerModuleId"] = TurbineControllerIds.For(current.TurbineId).IoNenv,
                                        ["sensorSource"] = TurbineSensorIds.For(current.TurbineId).MoistPrb
                                    }));
                            }
                        }
                        else if (string.Equals(faultType, "DEGRADE_SEAL", StringComparison.OrdinalIgnoreCase))
                        {
                            current = current with { HousingSealIntegrityPct = 60.0 };
                        }
                        else if (string.Equals(faultType, "DRAIN_OIL_LOW", StringComparison.OrdinalIgnoreCase))
                        {
                            current = current with { Telemetry = tel with { GearboxOilLevelPct = 28.0 } };
                            EmitLowOilWarning(events, current.TurbineId, current.Archetype, 28.0, input.Tick);
                        }
                        else if (string.Equals(faultType, "DRAIN_OIL_CRITICAL", StringComparison.OrdinalIgnoreCase))
                        {
                            current = current with { Telemetry = tel with { GearboxOilLevelPct = 12.0 } };
                            EmitCriticalOilAlert(events, current.TurbineId, current.Archetype, 12.0, input.Tick);
                        }
                        else if (string.Equals(faultType, "DRAIN_OIL_DRY", StringComparison.OrdinalIgnoreCase))
                        {
                            // Drop just above catastrophic cutoff so this tick immediately escalates through the real dry-run path.
                            current = current with { Telemetry = tel with { GearboxOilLevelPct = CatastrophicGearOilThresholdPct + 0.001 } };
                        }
                        else if (string.Equals(faultType, "ROUTINE_MAINT_DUE", StringComparison.OrdinalIgnoreCase))
                        {
                            current = current with
                            {
                                NextComplianceDueDay = currentDay,
                                ComplianceRequestRaisedDay = null,
                                ComplianceFineLeviedForCycle = false
                            };
                        }
                    }
                    break;

                case CommandType.DEBUG_CLEAR_TURBINE_FAULTS:
                    tel = current.SafeTelemetry with
                    {
                        GearboxOilLevelPct = 100.0,
                        GearboxOilTempC = 55.0,
                        GearboxOilPressureBar = 3.3,
                        GearboxVibrationMmS = 1.1,
                        GearboxWearPct = 0.0,
                        LeadingEdgeErosionPct = 0.0,
                        GeneratorWearPct = 0.0,
                        BrakePadWearPct = 0.0,
                        YawWearPct = 0.0,
                        ConverterWearPct = 0.0,
                        SmokeDetected = false,
                        FireSuppressionArmed = true,
                        LpsIntact = true,
                        PitchReservePct = 98.0,
                        BladePitchDeltaDeg = 0.2,
                        IntakeFilterDeltaPPa = 60.0
                    };
                    current = current with
                    {
                        LockoutReasons = TurbineLockoutReason.None,
                        NacelleMoistureAlert = false,
                        BreakerClosed = true,
                        PlcHeartbeatOk = true,
                        DerateCapPct = 100.0,
                        HousingSealIntegrityPct = 100.0,
                        InspectedSealIntegrityPct = 100.0,
                        OverallHealthPct = 100.0,
                        WearRateMultiplier = 1.0,
                        LastComplianceInspectionDay = currentDay,
                        NextComplianceDueDay = currentDay + ComplianceIntervalDays,
                        ComplianceRequestRaisedDay = null,
                        PendingComplianceKind = null,
                        OperatedWithoutCompliance = false,
                        ComplianceFineLeviedForCycle = false,
                        EmergencyInspectionCompleted = false,
                        EmergencyRepairCompleted = false,
                        PitchTripCount = 0,
                        HvacRecirculationMode = HvacRecirculationMode.FRESH_AIR,
                        IntakeFilterFoulingPct = 0.0,
                        ThermalDerateActive = false,
                        LastLpsCheckDay = currentDay,
                        WakeSteeringOffsetDeg = 0.0,
                        TargetWakeSteeringOffsetDeg = null,
                        YawUntwistAfterSpinDown = false,
                        YawBrakeDragActive = false,
                        AviationBeaconFaultTick = null,
                        AviationBeaconFineLevied = false,
                        TransitionPhase = TurbineTransitionPhase.NONE,
                        TransitionTicksRemaining = 0,
                        TransitionTotalTicks = 0,
                        SpinDownEmergencyBraking = false,
                        TargetDerateCapPct = null,
                        TargetPitchAlgorithm = null,
                        PitchAlgorithmTransitionTicks = 0,
                        RotorLockPinEngaged = false,
                        ManualFeatherOverride = false,
                        TargetRotorHubAzimuthDeg = null,
                        Telemetry = tel,
                        Sensors = SensorCatalog.CreateDefaultTurbineSensors(current.TurbineId, current.Archetype, currentDay, capabilities),
                        SecurityPacs = TurbineSecurityPacsState.Default
                    };
                    internalState = TurbineInternalState.Default;
                    break;
            }

            // Safety auto-revert to Local on LOTO / Unit E-Stop, and bumpless transfer to Local
            // when a targeted direct manual setpoint command is issued on a Remote / Fleet unit.
            if (current.RemoteFleetControl)
            {
                bool safetyRevert = (cmd.CommandType == CommandType.ENGAGE_TURBINE_LOTO
                        && (current.LotoLocked || current.TransitionPhase == TurbineTransitionPhase.ENGAGING_LOTO))
                    || (cmd.CommandType == CommandType.EMERGENCY_STOP_TURBINE && current.EmergencyStopLockout);
                bool isEnvProgramOverride = cmd.CommandType == CommandType.SET_TURBINE_ENV_OVERRIDES
                    && (cmd.Payload.ContainsKey("lowNoiseEnabled")
                        || cmd.Payload.ContainsKey("nightLowNoiseEnabled"));
                bool directManualProgramOverride = cmd.TargetEntityId is not null
                    && cmd.Issuer is CommandIssuer.PLAYER_OPERATOR or CommandIssuer.SCENARIO_SCRIPT
                    && (isEnvProgramOverride
                        || cmd.CommandType is CommandType.SET_TURBINE_DERATE_CAP
                            or CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK
                            or CommandType.COMMAND_TURBINE_RESTART
                            or CommandType.SET_TURBINE_PITCH_ALGORITHM
                            or CommandType.SET_TURBINE_PITCH_MANUAL_FEATHER
                            or CommandType.SET_TURBINE_HIGH_WIND_MODE
                            or CommandType.SET_TURBINE_BLADE_HEATER_MODE
                            or CommandType.SET_TURBINE_HVAC_MODE
                            or CommandType.SET_TURBINE_HVAC_COOLING_MODE);
                if (safetyRevert || directManualProgramOverride)
                {
                    current = current with { RemoteFleetControl = false };
                }
            }
        }

        // BL-024 Dedicated Single-Contact Turbine Security Sensors ({uid}-BASE-DOOR, HATCH-TMPR, LADDER-PIR, NAC-PIR under {uid}-IO-NENV)
        current = ApplyTurbineSecurityEventsAndDebug(current, input, events);
        current = current with { ControllerStates = ctrlStates };
        current = RestoreCatastropheFaultedNacelleControllers(current, input.Tick);

        return current;
    }
}
