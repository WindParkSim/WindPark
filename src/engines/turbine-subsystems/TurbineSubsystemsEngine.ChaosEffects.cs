using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.TurbineSubsystems;

public sealed partial class TurbineSubsystemsEngine
{
    private static string FormatWrenchAlarmText(string? rawText, string fallback)
    {
        if (string.IsNullOrWhiteSpace(rawText)) return fallback;
        string trimmed = rawText.Trim();
        bool hasLetter = false;
        bool allUpper = true;
        foreach (char ch in trimmed)
        {
            if (char.IsLetter(ch))
            {
                hasLetter = true;
                if (!char.IsUpper(ch)) { allUpper = false; break; }
            }
        }
        if (hasLetter && allUpper)
        {
            string lower = trimmed.ToLowerInvariant();
            string sentence = char.ToUpperInvariant(lower[0]) + lower[1..];
            return sentence.EndsWith('.') ? sentence : $"{sentence}.";
        }
        return trimmed;
    }

    private static void ApplyTurbineChaosEffects(
        ref TurbineUnitState current,
        ref TurbineInternalState internalState,
        EngineTickInput input,
        WeatherSiteState weather,
        int currentDay,
        List<OtControllerRuntimeState> ctrlStates,
        TurbineModelCapabilities? capabilities,
        List<EventEnvelope> events)
    {
        var tel = current.SafeTelemetry;
        // Apply ChaosEngine INTERNAL_WRENCH_EFFECT & INTERNAL_EVENT_EFFECT targeting this turbine (zero cross-engine imports!).
        foreach (var ev in input.IncomingEvents.Where(static e =>
            e.Metadata is not null
            && e.EventType is "INTERNAL_WRENCH_EFFECT" or "INTERNAL_EVENT_EFFECT"))
        {
            bool targetsThisUnit = string.Equals(ev.TargetEntityId, current.TurbineId, StringComparison.OrdinalIgnoreCase);
            if (ev.EventType == "INTERNAL_WRENCH_EFFECT" && targetsThisUnit)
            {
                ev.Metadata!.TryGetValue("category", out string? wCat);
                ev.Metadata.TryGetValue("alarmCode", out string? wCode);
                ev.Metadata.TryGetValue("alarmText", out string? wText);
                bool remoteReset = ev.Metadata.TryGetValue("remoteResetClears", out var rr)
                    && string.Equals(rr, "true", StringComparison.OrdinalIgnoreCase);

                if (string.Equals(wCat, "OT_CONTROLLERS", StringComparison.OrdinalIgnoreCase))
                {
                    ApplyTurbineControllerWrench(ref current, ev, input.Tick, ctrlStates, events);
                }
                else if (string.Equals(wCat, "SENSORS_TELEMETRY", StringComparison.OrdinalIgnoreCase))
                {
                    var sensorList = SensorCatalog.EnsureAllTurbineSensors(current.Sensors, current.TurbineId, current.Archetype, currentDay, capabilities);
                    ev.Metadata.TryGetValue("wrenchId", out string? sWrenchId);
                    int sIdx = -1;
                    if (string.Equals(sWrenchId, "aviation-beacon-strobe-burnout", StringComparison.OrdinalIgnoreCase))
                    {
                        sIdx = sensorList.FindIndex(s =>
                            s.SensorId.EndsWith("-AVIA-LGT", StringComparison.OrdinalIgnoreCase));
                        if (sIdx >= 0)
                        {
                            sensorList[sIdx] = sensorList[sIdx] with { HardwareFaultActive = true };
                            current = current with
                            {
                                Sensors = sensorList,
                                AviationBeaconFaultTick = current.AviationBeaconFaultTick ?? input.Tick,
                                AviationBeaconFineLevied = false
                            };
                            events.Add(new EventEnvelope(
                                EventId: $"avia-201-{current.TurbineId}-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                                TargetEntityId: current.TurbineId,
                                EventType: "FAA_AVIATION_BEACON_FAULT",
                                Severity: AlarmSeverity.WARNING,
                                Visibility: EventVisibility.PLAYER_SCADA,
                                AlarmCode: "AVIA-201",
                                Summary: $"{current.TurbineId}: Aviation obstruction beacon strobe fault ({sensorList[sIdx].SensorId}). 48-hour FAA compliance grace window active.",
                                Metadata: new Dictionary<string, string>
                                {
                                    ["sensorId"] = sensorList[sIdx].SensorId,
                                    ["controllerModuleId"] = sensorList[sIdx].ControllerModuleId,
                                    ["sensorSource"] = $"FAA/ICAO Aviation Obstruction Beacon ({sensorList[sIdx].ControllerModuleId})"
                                }));
                            sIdx = -1; // handled cleanly
                            continue;
                        }
                    }
                    else if (string.Equals(sWrenchId, "blade-pitch-encoder-noise", StringComparison.OrdinalIgnoreCase))
                    {
                        sIdx = sensorList.FindIndex(s =>
                            !s.SoftGlitchActive && !s.HardwareFaultActive
                            && (s.SensorId.EndsWith("-PITCH-RES", StringComparison.OrdinalIgnoreCase)
                                || s.SensorId.EndsWith("-PITCH-ASYM", StringComparison.OrdinalIgnoreCase)));
                    }
                    if (sIdx < 0 && ev.Metadata.TryGetValue("sensorIds", out string? rawTargetSensorIds) && !string.IsNullOrWhiteSpace(rawTargetSensorIds))
                    {
                        var requested = rawTargetSensorIds
                            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                            .ToHashSet(StringComparer.OrdinalIgnoreCase);
                        sIdx = sensorList.FindIndex(s => !s.SoftGlitchActive && !s.HardwareFaultActive && requested.Contains(s.SensorId));
                    }
                    if (sIdx < 0)
                    {
                        sIdx = sensorList.FindIndex(s => !s.SoftGlitchActive && !s.HardwareFaultActive);
                    }
                    if (sIdx >= 0)
                    {
                        sensorList[sIdx] = remoteReset
                            ? sensorList[sIdx] with { SoftGlitchActive = true }
                            : sensorList[sIdx] with { HardwareFaultActive = true };
                        current = current with { Sensors = sensorList };
                        string formattedWrenchText = FormatWrenchAlarmText(wText, "Telemetry drift or soft glitch detected.");
                        events.Add(new EventEnvelope(
                            EventId: $"tur-sens-wrench-{sensorList[sIdx].SensorId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "TURBINE_SENSOR_WRENCH_GLITCH",
                            Severity: AlarmSeverity.WARNING,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: string.IsNullOrWhiteSpace(wCode) ? "SENS-201" : wCode,
                            Summary: $"{current.TurbineId}: {sensorList[sIdx].DisplayName}: {formattedWrenchText}",
                            Metadata: new Dictionary<string, string>
                            {
                                ["sensorId"] = sensorList[sIdx].SensorId,
                                ["controllerModuleId"] = sensorList[sIdx].ControllerModuleId,
                                ["sensorSource"] = $"{sensorList[sIdx].DisplayName} ({sensorList[sIdx].ControllerModuleId})"
                            }));
                    }
                }
                else if (string.Equals(wCat, "CREW_OPERATIONS", StringComparison.OrdinalIgnoreCase)
                    && ev.Metadata.TryGetValue("wrenchId", out var crewWid)
                    && string.Equals(crewWid, "uncalibrated-post-service-sensor", StringComparison.OrdinalIgnoreCase))
                {
                    var sensorList = SensorCatalog.EnsureAllTurbineSensors(current.Sensors, current.TurbineId, current.Archetype, currentDay, capabilities);
                    int sIdx = -1;
                    if (ev.Metadata.TryGetValue("sensorIds", out string? rawUncalSensorIds) && !string.IsNullOrWhiteSpace(rawUncalSensorIds))
                    {
                        var requested = rawUncalSensorIds
                            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                            .ToHashSet(StringComparer.OrdinalIgnoreCase);
                        sIdx = sensorList.FindIndex(s => !s.SoftGlitchActive && !s.HardwareFaultActive && requested.Contains(s.SensorId));
                    }
                    if (sIdx < 0)
                    {
                        sIdx = sensorList.FindIndex(static s => !s.SoftGlitchActive && !s.HardwareFaultActive);
                    }
                    if (sIdx >= 0)
                    {
                        sensorList[sIdx] = sensorList[sIdx] with { SoftGlitchActive = true };
                        current = current with { Sensors = sensorList };
                        events.Add(new EventEnvelope(
                            EventId: $"tur-sens-uncal-{sensorList[sIdx].SensorId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "TURBINE_SENSOR_WRENCH_GLITCH",
                            Severity: AlarmSeverity.WARNING,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "SENS-206",
                            Summary: $"{current.TurbineId}: {sensorList[sIdx].DisplayName}: Post-service uncalibrated sensor zero-offset slip.",
                            Metadata: new Dictionary<string, string>
                            {
                                ["sensorId"] = sensorList[sIdx].SensorId,
                                ["controllerModuleId"] = sensorList[sIdx].ControllerModuleId,
                                ["sensorSource"] = $"{sensorList[sIdx].DisplayName} ({sensorList[sIdx].ControllerModuleId})"
                            }));
                    }
                }
                else if (IsMechanicalElectricalWrench(wCat)
                    && ev.Metadata.TryGetValue("wrenchId", out var pWid)
                    && string.Equals(pWid, "hydraulic-pitch-pressure-dip", StringComparison.OrdinalIgnoreCase))
                {
                    // BL-031: Hydraulic Pitch Accumulator Pressure Dip & Repeat-Trip Lockout Escalation
                    tel = current.SafeTelemetry;
                    double nextReserve = Math.Round(Math.Clamp(tel.PitchReservePct - 14.0, 20.0, 100.0), 1);
                    double nextDelta = Math.Round(Math.Clamp(tel.BladePitchDeltaDeg + 0.9, 0.15, 10.0), 2);
                    int nextTrips = current.PitchTripCount + 1;
                    double nextSeepage = Math.Round(Math.Clamp(internalState.PitchSealSeepageRate + 0.015, 0.0, 0.25), 4);
                    internalState = internalState with { PitchSealSeepageRate = nextSeepage };
                    bool lockOut = current.PitchLockoutActive
                        || nextTrips >= 3
                        || nextReserve <= TurbineSensorDescriptors.PitchReserveCriticalPct
                        || nextDelta >= 3.0;

                    tel = tel with { PitchReservePct = nextReserve, BladePitchDeltaDeg = nextDelta };
                    current = current with
                    {
                        OperationalState = TurbineOperationalState.FAULT_TRIP,
                        BreakerClosed = false,
                        ActivePowerMw = 0.0,
                        PitchTripCount = nextTrips,
                        PitchLockoutActive = lockOut,
                        Telemetry = tel
                    };

                    if (lockOut)
                    {
                        events.Add(new EventEnvelope(
                            EventId: $"pitch-401-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "TURBINE_PITCH_LOCKOUT_CRITICAL",
                            Severity: AlarmSeverity.CRITICAL,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "PITCH-401",
                            Summary: $"Pitch safety limit reached (reserve {nextReserve:F0} %; critical limit <= 50.0 %). Pitch protection interlock engaged; remote restart disabled.",
                            Metadata: OtMetadata.ForSensor(TurbineSensorIds.For(current.TurbineId).PitchResv, TurbineControllerIds.For(current.TurbineId).PlcPtch, turbineArchetype: current.Archetype, readingDisplay: $"{nextReserve:F0}% (crit <= 50.0%)")));
                    }
                    else
                    {
                        events.Add(new EventEnvelope(
                            EventId: $"pitch-201-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "TURBINE_PITCH_PRESSURE_DIP",
                            Severity: AlarmSeverity.WARNING,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "PITCH-201",
                            Summary: $"Pitch backup accumulator reserve at {nextReserve:F0} % (warning threshold <= 75.0 %).",
                            Metadata: OtMetadata.ForSensor(TurbineSensorIds.For(current.TurbineId).PitchResv, TurbineControllerIds.For(current.TurbineId).PlcPtch, turbineArchetype: current.Archetype, readingDisplay: $"{nextReserve:F0}% (warn <= 75.0%)")));
                    }
                }
                else if (IsMechanicalElectricalWrench(wCat)
                    && ev.Metadata.TryGetValue("wrenchId", out var yWid)
                    && string.Equals(yWid, "yaw-cable-twist-limit-hang", StringComparison.OrdinalIgnoreCase))
                {
                    // BL-030: Down-Tower Yaw Cable Twist Limit Switch Fault (YAW-301, promoted to CRITICAL)
                    tel = current.SafeTelemetry;
                    double stuckTwist = Math.CopySign(Math.Max(Math.Abs(tel.CableTwistTurns), 2.85), tel.CableTwistTurns == 0.0 ? 1.0 : tel.CableTwistTurns);
                    current = current with
                    {
                        OperationalState = TurbineOperationalState.FAULT_TRIP,
                        BreakerClosed = false,
                        ActivePowerMw = 0.0,
                        YawTwistHangFault = true,
                        Telemetry = tel with { CableTwistTurns = Math.Round(stuckTwist, 3) }
                    };
                    events.Add(new EventEnvelope(
                        EventId: $"yaw-301-{current.TurbineId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                        TargetEntityId: current.TurbineId,
                        EventType: "YAW_CABLE_TWIST_LIMIT_HANG",
                        Severity: AlarmSeverity.CRITICAL,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "YAW-301",
                        Summary: $"Yaw cable twist limit switch fault (reading frozen at {stuckTwist:+0.00;-0.00} turns). Automated protective shutdown in progress.",
                        Metadata: OtMetadata.ForSensor(TurbineSensorIds.For(current.TurbineId).YawTwist, TurbineControllerIds.For(current.TurbineId).PlcYawn, turbineArchetype: current.Archetype, readingDisplay: $"{stuckTwist:+0.00;-0.00} turns (frozen)")));
                    EmitProtectiveShutdownComplete(events, current.TurbineId, input.Tick, "yaw-301");
                }
                else if (IsMechanicalElectricalWrench(wCat))
                {
                    ev.Metadata.TryGetValue("wrenchId", out var mWid);
                    tel = current.SafeTelemetry;
                    if (string.Equals(mWid, "cooling-fan-contactor-chatter", StringComparison.OrdinalIgnoreCase))
                    {
                        double nextFlow = Math.Min(tel.CoolingFlowPct, 48.0);
                        current = current with
                        {
                            GeneratorFanFaulted = true,
                            Telemetry = tel with { CoolingFlowPct = nextFlow }
                        };
                        events.Add(new EventEnvelope(
                            EventId: $"cool-202-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "TURBINE_COOLING_FLOW_DEGRADED",
                            Severity: AlarmSeverity.WARNING,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "COOL-202",
                            Summary: $"{current.TurbineId}: Cooling fan contactor chatter; cooling loop flow dropped to {nextFlow:F0}%.",
                            Metadata: OtMetadata.ForSensor(TurbineSensorIds.For(current.TurbineId).GenCool, TurbineControllerIds.For(current.TurbineId).IoGenr, turbineArchetype: current.Archetype)));
                    }
                    else if (string.Equals(mWid, "gearbox-lube-filter-bypass-clog", StringComparison.OrdinalIgnoreCase))
                    {
                        double nextOilTemp = Math.Min(95.0, tel.GearboxOilTempC + 6.0);
                        current = current with { Telemetry = tel with { GearboxOilTempC = nextOilTemp } };
                        events.Add(new EventEnvelope(
                            EventId: $"gear-203-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "TURBINE_GEAR_FILTER_BYPASS",
                            Severity: AlarmSeverity.WARNING,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "GEAR-203",
                            Summary: $"{current.TurbineId}: Gearbox inline lube filter high-ΔP bypass active (oil temp {nextOilTemp:F1} °C).",
                            Metadata: OtMetadata.ForController(TurbineControllerIds.For(current.TurbineId).IoDrvt, turbineArchetype: current.Archetype)));
                    }
                    else if (string.Equals(mWid, "generator-brush-slip-ring-arc", StringComparison.OrdinalIgnoreCase))
                    {
                        double nextStatorTemp = Math.Min(110.0, tel.StatorWindingTempC + 5.0);
                        if (current.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS)
                        {
                            // Brushless direct-drive synchronous generators have no carbon brushes or slip rings.
                            break;
                        }
                        current = current with { Telemetry = tel with { StatorWindingTempC = nextStatorTemp } };
                        events.Add(new EventEnvelope(
                            EventId: $"gen-204-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "TURBINE_GENERATOR_BRUSH_ARC",
                            Severity: AlarmSeverity.WARNING,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "GEN-204",
                            Summary: $"{current.TurbineId}: Generator carbon-brush and slip-ring arc warning (stator {nextStatorTemp:F1} °C).",
                            Metadata: OtMetadata.ForController(TurbineControllerIds.For(current.TurbineId).IoGenr, turbineArchetype: current.Archetype)));
                    }
                    else if (string.Equals(mWid, "pad-transformer-buchholz-gas-bubble", StringComparison.OrdinalIgnoreCase))
                    {
                        double nextXfmrTemp = Math.Min(105.0, tel.TransformerTempC + 6.0);
                        current = current with { Telemetry = tel with { TransformerTempC = nextXfmrTemp } };
                        events.Add(new EventEnvelope(
                            EventId: $"xfmr-205-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "TURBINE_XFMR_BUCHHOLZ_PREALARM",
                            Severity: AlarmSeverity.WARNING,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "XFMR-205",
                            Summary: $"{current.TurbineId}: Pad-mount step-up transformer Buchholz gas pre-alarm ({nextXfmrTemp:F1} °C).",
                            Metadata: OtMetadata.ForController(TurbineControllerIds.For(current.TurbineId).PlcConv, turbineArchetype: current.Archetype)));
                    }
                    else
                    {
                        current = current with
                        {
                            OperationalState = TurbineOperationalState.FAULT_TRIP,
                            BreakerClosed = false,
                            ActivePowerMw = 0.0
                        };
                        events.Add(new EventEnvelope(
                            EventId: $"tur-mech-wrench-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "TURBINE_GLITCH_TRIP",
                            Severity: AlarmSeverity.CRITICAL,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: string.IsNullOrWhiteSpace(wCode) ? "TUR-205" : wCode,
                            Summary: "Transient subsystem protection fault detected. Automated protective shutdown in progress.",
                            Metadata: new Dictionary<string, string>
                            {
                                ["controllerModuleId"] = TurbineControllerIds.For(current.TurbineId).PlcConv,
                                ["sensorSource"] = "Turbine Protection Relay"
                            }));
                        EmitProtectiveShutdownComplete(events, current.TurbineId, input.Tick, string.IsNullOrWhiteSpace(wCode) ? "tur-205" : wCode.ToLowerInvariant());
                    }
                }
                else if (string.Equals(wCat, "WEATHER_PULSES", StringComparison.OrdinalIgnoreCase)
                    && ev.Metadata.TryGetValue("wrenchId", out var hWid))
                {
                    if (string.Equals(hWid, "brief-hail-squall", StringComparison.OrdinalIgnoreCase))
                    {
                        // Tip-speed-squared hail erosion impulse (BL-027)
                        double tipRatio = Math.Clamp(tel.RotorRpm / 12.0, 0.25, 1.6);
                        double hailDelta = Math.Round(3.5 * tipRatio * tipRatio * (current.LepCoatingActive ? 0.55 : 1.0), 2);
                        tel = tel with { LeadingEdgeErosionPct = Math.Clamp(tel.LeadingEdgeErosionPct + hailDelta, 0.0, 100.0) };
                        current = current with { Telemetry = tel };
                    }
                    else if (hWid.Contains("thunderstorm", StringComparison.OrdinalIgnoreCase)
                        || hWid.Contains("lightning", StringComparison.OrdinalIgnoreCase))
                    {
                        current = ApplyDirectLightningStrike(
                            current,
                            ref internalState,
                            input.Tick,
                            input.Rng.DeriveSubstream($"{current.TurbineId}-lps-wrench"),
                            events);
                        tel = current.SafeTelemetry;
                    }
                }
            }
            else if (ev.EventType == "INTERNAL_EVENT_EFFECT" && ev.Metadata!.TryGetValue("eventId", out var eid))
            {
                if (string.Equals(eid, "blade-delamination-propagation", StringComparison.OrdinalIgnoreCase) && targetsThisUnit)
                {
                    internalState = internalState with { SubsurfaceDelaminationLatent = true };
                }
                else if (string.Equals(eid, "yaw-brake-drag-heat-cascade", StringComparison.OrdinalIgnoreCase) && targetsThisUnit)
                {
                    // BL-006 Chain 1: Silent Yaw Brake Caliper Drag & Nacelle Heat Cascade (unified with BL-111 YawBrakeDragMultiplier)
                    current = current with { YawBrakeDragActive = true };
                    internalState = internalState with { YawBrakeDragMultiplier = Math.Max(internalState.YawBrakeDragMultiplier, 2.5) };
                }
                else if (string.Equals(eid, "rime-icing-rotor-imbalance", StringComparison.OrdinalIgnoreCase) && targetsThisUnit)
                {
                    // BL-006 Chain 5: Deceptive Asymmetric Rime Icing Vibration Trip (normal oil debris!)
                    double icedPct = Math.Max(current.BladeIceAccumulationPct, 40.0);
                    tel = current.SafeTelemetry with
                    {
                        GearboxVibrationMmS = Math.Max(current.SafeTelemetry.GearboxVibrationMmS, 6.8),
                        TowerVibrationMmS = Math.Max(current.SafeTelemetry.TowerVibrationMmS, 4.4)
                    };
                    current = current with
                    {
                        BladeIceAccumulationPct = icedPct,
                        OperationalState = TurbineOperationalState.FAULT_TRIP,
                        BreakerClosed = false,
                        ActivePowerMw = 0.0,
                        Telemetry = tel
                    };
                    events.Add(new EventEnvelope(
                        EventId: $"vib-401-rime-{current.TurbineId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                        TargetEntityId: current.TurbineId,
                        EventType: "TURBINE_HIGH_VIBRATION_TRIP",
                        Severity: AlarmSeverity.CRITICAL,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "VIB-401",
                        Summary: $"Drivetrain CMS vibration at {tel.GearboxVibrationMmS:F1} mm/s (critical limit >= 6.0 mm/s). Automated protective shutdown in progress.",
                        Metadata: OtMetadata.ForSensor(TurbineSensorIds.For(current.TurbineId).CmsVib, TurbineControllerIds.For(current.TurbineId).IoDrvt, turbineArchetype: current.Archetype, readingDisplay: $"{tel.GearboxVibrationMmS:F1} mm/s (crit >= 6.0)")));
                    EmitProtectiveShutdownComplete(events, current.TurbineId, input.Tick, "vib-401");
                }
                else if (string.Equals(eid, "latent-defect-manifest", StringComparison.OrdinalIgnoreCase) && targetsThisUnit)
                {
                    // BL-006 Chain 6: Fatigued-Crew Latent Maintenance Defect manifesting under high load!
                    ev.Metadata.TryGetValue("defectType", out string? defType);
                    if (string.Equals(defType, "INCOMPLETE_SEAL", StringComparison.OrdinalIgnoreCase))
                    {
                        current = current with { HousingSealIntegrityPct = Math.Min(current.HousingSealIntegrityPct, 48.0) };
                    }
                    else
                    {
                        tel = current.SafeTelemetry with
                        {
                            GearboxVibrationMmS = Math.Max(current.SafeTelemetry.GearboxVibrationMmS, 7.2)
                        };
                        current = current with
                        {
                            OperationalState = TurbineOperationalState.FAULT_TRIP,
                            BreakerClosed = false,
                            ActivePowerMw = 0.0,
                            Telemetry = tel
                        };
                        events.Add(new EventEnvelope(
                            EventId: $"vib-302-latent-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "TURBINE_ALIGNMENT_VIBRATION_TRIP",
                            Severity: AlarmSeverity.CRITICAL,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "VIB-302",
                            Summary: $"Drivetrain CMS vibration at {tel.GearboxVibrationMmS:F1} mm/s (critical limit >= 6.0 mm/s). Automated protective shutdown in progress.",
                            Metadata: OtMetadata.ForSensor(TurbineSensorIds.For(current.TurbineId).CmsVib, TurbineControllerIds.For(current.TurbineId).IoDrvt, turbineArchetype: current.Archetype, readingDisplay: $"{tel.GearboxVibrationMmS:F1} mm/s (crit >= 6.0)")));
                        EmitProtectiveShutdownComplete(events, current.TurbineId, input.Tick, "vib-302");
                    }
                }
                else if (string.Equals(eid, "lightning-strike-lps-surge", StringComparison.OrdinalIgnoreCase) && targetsThisUnit)
                {
                    current = ApplyDirectLightningStrike(
                        current,
                        ref internalState,
                        input.Tick,
                        input.Rng.DeriveSubstream($"{current.TurbineId}-lps-event"),
                        events);
                    tel = current.SafeTelemetry;
                }
                else if (string.Equals(eid, "pitch-backup-overspeed-crisis", StringComparison.OrdinalIgnoreCase) && targetsThisUnit)
                {
                    // BL-031: Pitch Backup Failure Crisis - severely degrades accumulator/ultracap reserve so high wind or blackout risks ROTOR-501 overspeed!
                    tel = current.SafeTelemetry;
                    double degradedReserve = Math.Min(tel.PitchReservePct, 52.0);
                    double degradedDelta = Math.Max(tel.BladePitchDeltaDeg, 1.8);
                    tel = tel with { PitchReservePct = degradedReserve, BladePitchDeltaDeg = degradedDelta };
                    internalState = internalState with
                    {
                        PitchSealSeepageRate = Math.Max(internalState.PitchSealSeepageRate, 0.02)
                    };
                    current = current with
                    {
                        Telemetry = tel
                    };
                    events.Add(new EventEnvelope(
                        EventId: $"pitch-201-crisis-{current.TurbineId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                        TargetEntityId: current.TurbineId,
                        EventType: "TURBINE_PITCH_BACKUP_DEGRADED",
                        Severity: AlarmSeverity.WARNING,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "PITCH-201",
                        Summary: $"Pitch backup accumulator reserve at {degradedReserve:F0} % (warning threshold <= 75.0 %).",
                        Metadata: OtMetadata.ForSensor(TurbineSensorIds.For(current.TurbineId).PitchResv, TurbineControllerIds.For(current.TurbineId).PlcPtch, turbineArchetype: current.Archetype, readingDisplay: $"{degradedReserve:F0}% (warn <= 75.0%)")));
                }
                else if (string.Equals(eid, "legacy-gearbox-fatigue-cluster", StringComparison.OrdinalIgnoreCase)
                    && current.ModelId.Contains("legacy", StringComparison.OrdinalIgnoreCase))
                {
                    var curTel = current.SafeTelemetry;
                    double nextOilTempC = Math.Min(96.0, curTel.GearboxOilTempC + 11.0);
                    current = current with
                    {
                        Telemetry = curTel with
                        {
                            GearboxWearPct = Math.Min(98.0, curTel.GearboxWearPct + 12.0),
                            GearboxOilTempC = nextOilTempC,
                            GearboxVibrationMmS = Math.Min(9.5, curTel.GearboxVibrationMmS + 2.2)
                        }
                    };
                    events.Add(new EventEnvelope(
                        EventId: $"tur-tsb-{current.TurbineId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                        TargetEntityId: current.TurbineId,
                        EventType: "LEGACY_GEARBOX_FATIGUE_ALERT",
                        Severity: AlarmSeverity.WARNING,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "GBX-204",
                        Summary: $"Gearbox sump oil temperature elevated to {nextOilTempC:F1} C (warning threshold >= 85.0 C).",
                        Metadata: OtMetadata.ForSensor(TurbineSensorIds.For(current.TurbineId).OilTemp, TurbineControllerIds.For(current.TurbineId).IoDrvt, turbineArchetype: current.Archetype, readingDisplay: $"{nextOilTempC:F1} C (warn >= 85.0 C)")));
                }
                else if (targetsThisUnit
                    && ev.Metadata.TryGetValue("forcesTrip", out var ft)
                    && string.Equals(ft, "true", StringComparison.OrdinalIgnoreCase))
                {
                    ev.Metadata.TryGetValue("alarmCode", out var ac);
                    current = current with
                    {
                        OperationalState = TurbineOperationalState.FAULT_TRIP,
                        BreakerClosed = false,
                        ActivePowerMw = 0.0
                    };
                    events.Add(new EventEnvelope(
                        EventId: $"tur-ev-trip-{current.TurbineId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                        TargetEntityId: current.TurbineId,
                        EventType: "TURBINE_EVENT_FAULT_TRIP",
                        Severity: AlarmSeverity.CRITICAL,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: string.IsNullOrWhiteSpace(ac) ? "TUR-401" : ac,
                        Summary: "Critical subsystem protection fault detected. Automated protective shutdown in progress.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["controllerModuleId"] = TurbineControllerIds.For(current.TurbineId).PlcConv,
                            ["sensorSource"] = "Turbine Protection Relay"
                        }));
                    EmitProtectiveShutdownComplete(events, current.TurbineId, input.Tick, "tur-401");
                }
            }
        }
    }
}
