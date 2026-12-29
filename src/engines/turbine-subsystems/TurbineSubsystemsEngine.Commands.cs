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

        // Apply ChaosEngine INTERNAL_WRENCH_EFFECT & INTERNAL_EVENT_EFFECT targeting this turbine (zero cross-engine imports!).
        foreach (var ev in input.IncomingEvents.Where(e =>
            e.Tick == input.Tick
            && e.Metadata is not null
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
                    current = current with { PlcHeartbeatOk = false };
                    events.Add(new EventEnvelope(
                        EventId: $"tur-ot-wrench-{current.TurbineId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                        TargetEntityId: current.TurbineId,
                        EventType: "TURBINE_CONTROLLER_WRENCH_FAULT",
                        Severity: AlarmSeverity.WARNING,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: string.IsNullOrWhiteSpace(wCode) ? "OT-301" : wCode,
                        Summary: $"{current.TurbineId}: {wText ?? "Controller heartbeat timeout detected."}",
                        Metadata: new Dictionary<string, string> { ["sensorSource"] = $"Turbine Master PLC ({current.TurbineId}-PLC-MAIN)" }));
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
                        events.Add(new EventEnvelope(
                            EventId: $"tur-sens-wrench-{sensorList[sIdx].SensorId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "TURBINE_SENSOR_WRENCH_GLITCH",
                            Severity: AlarmSeverity.WARNING,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: string.IsNullOrWhiteSpace(wCode) ? "SENS-201" : wCode,
                            Summary: $"{current.TurbineId}: {sensorList[sIdx].DisplayName}: {wText ?? "Telemetry drift or soft glitch detected."}",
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
                    int sIdx = sensorList.FindIndex(static s => !s.SoftGlitchActive && !s.HardwareFaultActive);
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
                    bool lockOut = current.PitchLockoutActive || nextTrips >= 3 || nextReserve <= 55.0 || nextDelta >= 3.0;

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
                            Metadata: new Dictionary<string, string>
                            {
                                ["controllerModuleId"] = $"{current.TurbineId}-PLC-PTCH",
                                ["sensorId"] = $"{current.TurbineId}-PITCH-RESV",
                                ["readingDisplay"] = $"{nextReserve:F0}% (crit <= 50.0%)",
                                ["sensorSource"] = $"Hub Pitch Backup Reserve ({current.TurbineId}-PLC-PTCH)"
                            }));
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
                            Metadata: new Dictionary<string, string>
                            {
                                ["controllerModuleId"] = $"{current.TurbineId}-PLC-PTCH",
                                ["sensorId"] = $"{current.TurbineId}-PITCH-RESV",
                                ["readingDisplay"] = $"{nextReserve:F0}% (warn <= 75.0%)",
                                ["sensorSource"] = $"Hub Pitch Backup Reserve ({current.TurbineId}-PLC-PTCH)"
                            }));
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
                        Metadata: new Dictionary<string, string>
                        {
                            ["controllerModuleId"] = $"{current.TurbineId}-PLC-YAWN",
                            ["sensorId"] = $"{current.TurbineId}-YAW-TWIST",
                            ["readingDisplay"] = $"{stuckTwist:+0.00;-0.00} turns (frozen)",
                            ["sensorSource"] = $"Yaw Cable Twist Counter ({current.TurbineId}-PLC-YAWN)"
                        }));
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
                            Metadata: new Dictionary<string, string>
                            {
                                ["controllerModuleId"] = $"{current.TurbineId}-IO-GENR",
                                ["sensorId"] = $"{current.TurbineId}-GEN-COOL",
                                ["sensorSource"] = $"Generator Cooling Loop Flow ({current.TurbineId}-IO-GENR)"
                            }));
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
                            Summary: $"{current.TurbineId}: Gearbox inline lube filter high-Î”P bypass active (oil temp {nextOilTemp:F1} Â°C).",
                            Metadata: new Dictionary<string, string>
                            {
                                ["controllerModuleId"] = $"{current.TurbineId}-IO-DRVT",
                                ["sensorSource"] = $"Gearbox Lube Filter Î”P ({current.TurbineId}-IO-DRVT)"
                            }));
                    }
                    else if (string.Equals(mWid, "generator-brush-slip-ring-arc", StringComparison.OrdinalIgnoreCase))
                    {
                        double nextStatorTemp = Math.Min(110.0, tel.StatorWindingTempC + 5.0);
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
                            Summary: $"{current.TurbineId}: Generator carbon-brush and slip-ring arc warning (stator {nextStatorTemp:F1} Â°C).",
                            Metadata: new Dictionary<string, string>
                            {
                                ["controllerModuleId"] = $"{current.TurbineId}-IO-GEN",
                                ["sensorSource"] = $"Generator Slip-Ring Monitor ({current.TurbineId}-IO-GEN)"
                            }));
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
                            Summary: $"{current.TurbineId}: Pad-mount step-up transformer Buchholz gas pre-alarm ({nextXfmrTemp:F1} Â°C).",
                            Metadata: new Dictionary<string, string>
                            {
                                ["controllerModuleId"] = $"{current.TurbineId}-PLC-CONV",
                                ["sensorSource"] = $"Pad Transformer Buchholz Relay ({current.TurbineId}-PLC-CONV)"
                            }));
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
                                ["controllerModuleId"] = $"{current.TurbineId}-PLC-CONV",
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
                        Metadata: new Dictionary<string, string>
                        {
                            ["controllerModuleId"] = $"{current.TurbineId}-IO-DRVT",
                            ["sensorId"] = $"{current.TurbineId}-CMS-VIB",
                            ["readingDisplay"] = $"{tel.GearboxVibrationMmS:F1} mm/s (crit >= 6.0)",
                            ["sensorSource"] = $"Drivetrain CMS Vibration ({current.TurbineId}-IO-DRVT)"
                        }));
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
                            Metadata: new Dictionary<string, string>
                            {
                                ["controllerModuleId"] = $"{current.TurbineId}-IO-DRVT",
                                ["sensorId"] = $"{current.TurbineId}-CMS-VIB",
                                ["readingDisplay"] = $"{tel.GearboxVibrationMmS:F1} mm/s (crit >= 6.0)",
                                ["sensorSource"] = $"Drivetrain CMS Vibration ({current.TurbineId}-IO-DRVT)"
                            }));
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
                    // BL-031: Pitch Backup Failure Crisis â€” severely degrades accumulator/ultracap reserve so high wind or blackout risks ROTOR-501 overspeed!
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
                        Metadata: new Dictionary<string, string>
                        {
                            ["controllerModuleId"] = $"{current.TurbineId}-PLC-PTCH",
                            ["sensorId"] = $"{current.TurbineId}-PITCH-RESV",
                            ["readingDisplay"] = $"{degradedReserve:F0}% (warn <= 75.0%)",
                            ["sensorSource"] = $"Hub Pitch Backup Reserve ({current.TurbineId}-PLC-PTCH)"
                        }));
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
                        Metadata: new Dictionary<string, string>
                        {
                            ["controllerModuleId"] = $"{current.TurbineId}-IO-DRVT",
                            ["sensorId"] = $"{current.TurbineId}-OIL-TEMP",
                            ["readingDisplay"] = $"{nextOilTempC:F1} C (warn >= 85.0 C)",
                            ["sensorSource"] = $"Gearbox Sump Oil Temp RTD ({current.TurbineId}-IO-DRVT)"
                        }));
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
                            ["controllerModuleId"] = $"{current.TurbineId}-PLC-CONV",
                            ["sensorSource"] = "Turbine Protection Relay"
                        }));
                    EmitProtectiveShutdownComplete(events, current.TurbineId, input.Tick, "tur-401");
                }
            }
        }

        // Apply Work Engine LOTO and repair/service completion events.
        foreach (var ev in input.IncomingEvents.Where(e => e.TargetEntityId == current.TurbineId))
        {
            if (ev.EventType == "INTERNAL_FATIGUE_EQUIPMENT_DAMAGE")
            {
                double penalty = 10.0;
                if (ev.Metadata is not null
                    && ev.Metadata.TryGetValue("healthPenaltyPct", out var rawPen)
                    && double.TryParse(rawPen, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double parsedPen))
                {
                    penalty = Math.Clamp(parsedPen, 1.0, 30.0);
                }
                tel = current.SafeTelemetry with
                {
                    GearboxWearPct = Math.Min(100.0, Math.Round(current.SafeTelemetry.GearboxWearPct + 12.0, 2))
                };
                current = current with
                {
                    OverallHealthPct = Math.Max(10.0, Math.Round(current.OverallHealthPct - penalty, 2)),
                    Telemetry = tel
                };
            }
            else if (ev.EventType == "WORK_ORDER_LOTO_ENGAGED")
            {
                current = current with { LotoLocked = true, BreakerClosed = false, ParkedByOperator = true };
            }
            else if (ev.EventType == "INTERNAL_POST_INCIDENT_INSPECTION_CLEAR")
            {
                if (current.Sensors is { Count: > 0 })
                {
                    var clearedSensors = current.Sensors
                        .Select(static s => (s.SoftGlitchActive && !s.HardwareFaultActive) ? s with { SoftGlitchActive = false } : s)
                        .ToList();
                    current = current with { Sensors = clearedSensors };
                }
            }
            else if (ev.EventType == "WORK_ORDER_LOTO_RELEASED")
            {
                current = current with
                {
                    LotoLocked = false,
                    BreakerClosed = !current.ParkedByOperator && !current.CatastrophicFailure && !current.NacelleFireActive && !current.EmergencyStopLockout
                };
            }
            else if (ev.EventType == "LOTO_BREACH_EMERGENCY" && ev.Metadata is not null)
            {
                tel = current.SafeTelemetry;
                bool causeFire = ev.Metadata.TryGetValue("causeFire", out var cf) && string.Equals(cf, "true", StringComparison.OrdinalIgnoreCase);
                bool catastrophic = ev.Metadata.TryGetValue("catastrophicFailure", out var cat) && string.Equals(cat, "true", StringComparison.OrdinalIgnoreCase);
                bool sealDestroyed = ev.Metadata.TryGetValue("sealDestroyed", out var sd) && string.Equals(sd, "true", StringComparison.OrdinalIgnoreCase);
                bool groundFault = ev.Metadata.TryGetValue("groundFault", out var gf) && string.Equals(gf, "true", StringComparison.OrdinalIgnoreCase);
                bool lpsDestroyed = ev.Metadata.TryGetValue("lpsDestroyed", out var ld) && string.Equals(ld, "true", StringComparison.OrdinalIgnoreCase);

                tel = tel with
                {
                    HoldingBrakeEngaged = true,
                    SmokeDetected = causeFire || tel.SmokeDetected,
                    GearboxOilTempC = causeFire ? Math.Max(tel.GearboxOilTempC, 198.0) : tel.GearboxOilTempC,
                    BrakeDiscTempC = causeFire ? Math.Max(tel.BrakeDiscTempC, 210.0) : tel.BrakeDiscTempC,
                    LpsIntact = !lpsDestroyed && tel.LpsIntact
                };

                current = current with
                {
                    LotoLocked = false,
                    ParkedByOperator = true,
                    BreakerClosed = false,
                    TransitionPhase = TurbineTransitionPhase.NONE,
                    TransitionTicksRemaining = 0,
                    TransitionTotalTicks = 0,
                    YawUntwistAfterSpinDown = false,
                    EmergencyStopLockout = true,
                    EmergencyInspectionCompleted = false,
                    EmergencyRepairCompleted = false,
                    NacelleFireActive = causeFire || current.NacelleFireActive,
                    CatastrophicFailure = catastrophic || current.CatastrophicFailure,
                    GroundFaultAlarm = groundFault || current.GroundFaultAlarm,
                    HousingSealIntegrityPct = sealDestroyed ? 20.0 : current.HousingSealIntegrityPct,
                    OverallHealthPct = Math.Min(current.OverallHealthPct, (causeFire || catastrophic) ? 12.0 : 38.0),
                    Telemetry = tel
                };
            }
            else if (ev.EventType == "EMERGENCY_RESCUE_COMPLETED"
                && ev.Metadata is not null
                && ev.Metadata.TryGetValue("emergencyAgency", out var ag)
                && string.Equals(ag, nameof(EmergencyAgencyType.FIRE), StringComparison.OrdinalIgnoreCase)
                && current.NacelleFireActive)
            {
                var fireTel = current.SafeTelemetry;
                current = current with
                {
                    NacelleFireActive = false,
                    Telemetry = fireTel with
                    {
                        SmokeDetected = false,
                        BrakeDiscTempC = Math.Min(fireTel.BrakeDiscTempC, Math.Max(weather.AmbientTempC + 18.0, 65.0)),
                        GearboxOilTempC = Math.Min(fireTel.GearboxOilTempC, Math.Max(weather.AmbientTempC + 18.0, 58.0)),
                        StatorWindingTempC = Math.Min(fireTel.StatorWindingTempC, Math.Max(weather.AmbientTempC + 18.0, 65.0)),
                        ConverterTempC = Math.Min(fireTel.ConverterTempC, Math.Max(weather.AmbientTempC + 15.0, 55.0)),
                        NacelleAmbientTempC = Math.Round(weather.AmbientTempC + 8.0, 1)
                    }
                };
            }
            else if (ev.EventType == "TURBINE_RETROFIT_INSTALLED"
                && ev.Metadata is not null
                && ev.Metadata.TryGetValue("retrofitId", out string? installedRtrf)
                && !string.IsNullOrWhiteSpace(installedRtrf))
            {
                string normId = installedRtrf.Trim().ToUpperInvariant();
                var list = current.SafeInstalledRetrofits.ToList();
                if (!list.Contains(normId, StringComparer.OrdinalIgnoreCase))
                {
                    list.Add(normId);
                    var nextCaps = (capabilities ?? TurbineModelCapabilities.DefaultFor(current.Archetype))
                        .WithInstalledRetrofits(list);
                    var reconciledSensors = SensorCatalog.EnsureAllTurbineSensors(
                        current.Sensors,
                        current.TurbineId,
                        current.Archetype,
                        currentDay,
                        nextCaps);
                    if (string.Equals(normId, "YAW_BACKUP_BATTERY", StringComparison.OrdinalIgnoreCase))
                    {
                        internalState = internalState with { YawBackupBatteryHealthPct = 100.0 };
                    }
                    current = current with
                    {
                        InstalledRetrofits = list,
                        Sensors = reconciledSensors,
                        LepCoatingActive = current.LepCoatingActive || string.Equals(normId, "PROBLADE_LEP", StringComparison.OrdinalIgnoreCase),
                        YawBackupBatterySocPct = string.Equals(normId, "YAW_BACKUP_BATTERY", StringComparison.OrdinalIgnoreCase) ? 100.0 : current.YawBackupBatterySocPct,
                        YawBackupBatteryLastTestedDay = string.Equals(normId, "YAW_BACKUP_BATTERY", StringComparison.OrdinalIgnoreCase) ? currentDay : current.YawBackupBatteryLastTestedDay,
                        LastServiceDay = currentDay,
                        LastServiceMinuteOfDay = currentMin
                    };
                    var rSpec = TurbineRetrofitCatalog.Find(normId);
                    events.Add(new EventEnvelope(
                        EventId: $"rtrf-ok-{current.TurbineId}-{normId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                        TargetEntityId: current.TurbineId,
                        EventType: "TURBINE_RETROFIT_COMMISSIONED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "RETROFIT-101",
                        Summary: $"{current.TurbineId}: OEM Hardware Retrofit [{rSpec?.DisplayName ?? normId}] commissioned and active.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["retrofitId"] = normId,
                            ["sensorSource"] = "OEM Hardware Retrofit Sign-Off"
                        }));
                }
            }
            else if (ev.EventType == "TURBINE_BEARING_REPLACED" && ev.Metadata is not null)
            {
                if (ev.Metadata.TryGetValue("bearingKind", out var rawBk))
                {
                    var kind = rawBk.ToUpperInvariant() switch
                    {
                        "REPLACE_MAIN_BEARING" or "MAIN_SHAFT" => BearingAssemblyKind.MAIN_SHAFT,
                        "REPLACE_PITCH_BEARING" or "PITCH" => BearingAssemblyKind.PITCH,
                        "REPLACE_YAW_BEARING" or "YAW" => BearingAssemblyKind.YAW,
                        _ => BearingAssemblyKind.NONE
                    };
                    if (kind != BearingAssemblyKind.NONE)
                    {
                        ApplyBearingReplacementReset(ref current, ref internalState, kind, weather, currentDay);
                    }
                }
            }
            else if (ev.EventType == "WORK_ORDER_COMPLETED" && ev.Metadata is not null)
            {
                ev.Metadata.TryGetValue("templateId", out string? completedTemplateId);
                if (!string.IsNullOrWhiteSpace(completedTemplateId)
                    && (completedTemplateId.StartsWith("pw-security-", StringComparison.OrdinalIgnoreCase)
                        || completedTemplateId.StartsWith("pw-sensor-", StringComparison.OrdinalIgnoreCase)))
                {
                    // Security patrol, sentry, and sensor inspect/test/service jobs never auto-repair turbine mechanical/electrical subsystems.
                    continue;
                }

                ev.Metadata.TryGetValue("targetSubsystem", out string? subsystem);
                ev.Metadata.TryGetValue("workType", out string? workType);
                tel = current.SafeTelemetry;

                if (string.Equals(workType, nameof(WorkOrderType.ROUTINE_COMPLIANCE), StringComparison.OrdinalIgnoreCase)
                    || string.Equals(workType, nameof(WorkOrderType.EMERGENCY_SAFETY_INSPECTION), StringComparison.OrdinalIgnoreCase))
                {
                    int nextDue = currentDay + ComplianceIntervalDays;
                    bool lpsNeededRefurb = internalState.LpsReceptorIntegrityPct < 85.0 || !tel.LpsIntact;
                    double prevLpsPct = internalState.LpsReceptorIntegrityPct;
                    internalState = internalState with { LpsReceptorIntegrityPct = 100.0 };
                    tel = tel with { LpsIntact = true };
                    current = current with
                    {
                        LastComplianceInspectionDay = currentDay,
                        NextComplianceDueDay = nextDue,
                        ComplianceRequestRaisedDay = null,
                        PendingComplianceKind = null,
                        OperatedWithoutCompliance = false,
                        ComplianceFineLeviedForCycle = false,
                        LastServiceDay = currentDay,
                        LastServiceMinuteOfDay = currentMin,
                        LastLpsCheckDay = currentDay,
                        InspectionBoostTicksRemaining = Math.Max(current.InspectionBoostTicksRemaining, 240),
                        OverallHealthPct = Math.Min(100.0, current.OverallHealthPct + 10.0),
                        Telemetry = tel
                    };
                    var (yawBrakeNote, yawMotorNote, yawFinding) = BuildYawBrakeAndMotorInspectionNotes(current, tel);
                    string bearingFindingNote = BuildBearingDiagnosticFinding(current, internalState);
                    events.Add(new EventEnvelope(
                        EventId: $"maint-passed-{current.TurbineId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                        TargetEntityId: current.TurbineId,
                        EventType: "ROUTINE_COMPLIANCE_PASSED",
                        Severity: (yawFinding || bearingFindingNote.Length > 0) ? AlarmSeverity.WARNING : AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "MAINT-104",
                        Summary: $"{current.TurbineId}: Routine compliance inspection passed (Day {currentDay}). Certified through Day {nextDue}.{yawBrakeNote}{yawMotorNote}{bearingFindingNote}",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "On-Site Compliance & Safety Inspector",
                            ["lastComplianceDay"] = currentDay.ToString(),
                            ["nextComplianceDueDay"] = nextDue.ToString(),
                            ["yawBrakePadDepthMm"] = $"{tel.YawBrakePadDepthMm:F1}",
                            ["yawMotorTempC"] = $"{tel.YawMotorTempC:F1}"
                        }));
                    if (lpsNeededRefurb)
                    {
                        events.Add(new EventEnvelope(
                            EventId: $"lps-refurb-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "LPS_GROUNDING_REFURBISHED",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "LPS-102",
                            Summary: $"{current.TurbineId}: Routine LPS continuity check detected receptor wear (est. {prevLpsPct:F0}%) after {tel.LightningStrikeCount} logged strike(s). Down-conductor and tip receptors restored to 100%.",
                            Metadata: new Dictionary<string, string>
                            {
                                ["controllerModuleId"] = $"{current.TurbineId}-RTU-CMS",
                                ["sensorId"] = $"{current.TurbineId}-LPS-CNT",
                                ["sensorSource"] = $"On-Site Compliance LPS Grounding Continuity Check ({current.TurbineId}-RTU-CMS)"
                            }));
                    }
                }
                else if (string.Equals(workType, nameof(WorkOrderType.LONGEVITY_INSPECTION), StringComparison.OrdinalIgnoreCase))
                {
                    ev.Metadata.TryGetValue("templateId", out string? inspTemplateId);
                    if (string.Equals(inspTemplateId, "ec-blade-drone-inspect", StringComparison.OrdinalIgnoreCase))
                    {
                        double measuredLee = Math.Round(tel.LeadingEdgeErosionPct, 1);
                        bool delamFound = internalState.SubsurfaceDelaminationLatent;
                        current = current with
                        {
                            InspectedLeadingEdgeErosionPct = measuredLee,
                            LastBladeDroneInspectionDay = currentDay,
                            BladeDelaminationDetected = delamFound,
                            LastServiceDay = currentDay,
                            LastServiceMinuteOfDay = currentMin
                        };
                        string delamNote = delamFound
                            ? "Thermal anomaly: subsurface composite delamination detected near outer blade span."
                            : (measuredLee >= 35.0
                                ? $"Elevated leading-edge erosion measured at {measuredLee:F1}%."
                                : $"Blade leading edges measured at {measuredLee:F1}% erosion (within nominal tolerance; no delamination).");
                        events.Add(new EventEnvelope(
                            EventId: $"bld-drone-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "BLADE_DRONE_INSPECTION_REPORT",
                            Severity: delamFound || measuredLee >= 35.0 ? AlarmSeverity.WARNING : AlarmSeverity.INFO,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: delamFound || measuredLee >= 35.0 ? "BLD-205" : "BLD-105",
                            Summary: $"{current.TurbineId}: Drone Optical/Thermal Blade Survey (Day {currentDay}): {delamNote}",
                            Metadata: new Dictionary<string, string>
                            {
                                ["sensorSource"] = "External Contractor UAV Blade Inspection Report",
                                ["measuredLeePct"] = $"{measuredLee:F1}%",
                                ["delaminationDetected"] = delamFound ? "true" : "false"
                            }));
                    }
                    else
                    {
                        current = current with
                        {
                            InspectedSealIntegrityPct = current.HousingSealIntegrityPct,
                            InspectionBoostTicksRemaining = 240, // 4 game hours of longevity boost
                            BladeHeaterLastCheckedDay = currentDay,
                            HvacLastCheckedDay = currentDay,
                            LastServiceDay = currentDay,
                            LastServiceMinuteOfDay = currentMin
                        };

                        string oilLabel = current.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS ? "Main Bearing Lube" : "Gearbox Oil";
                        string htrNote = capabilities is null || capabilities.HasBladeHeaterSystem
                            ? $" Blade Heater: {current.BladeHeaterHoursSinceService:F1}/720 hr since service ({(current.BladeHeaterFaulted ? "FAULTED" : "OK")})."
                            : string.Empty;
                        string hvacNote = capabilities is null || capabilities.NacelleCoolingType == NacelleCoolingType.ACTIVE_HVAC_CHILLER
                            ? $" Active HVAC: {current.HvacHoursSinceLastService:F1}/720 hr since service ({(current.HvacCoolingFaulted ? "CHILLER FAULT" : (current.HvacDamperJammed ? "DAMPER JAM" : "OK"))})."
                            : string.Empty;
                        var (yawBrakeNote, yawMotorNote, yawFinding) = BuildYawBrakeAndMotorInspectionNotes(current, tel);
                        string sealNote = current.HousingSealIntegrityPct < 75.0
                            ? $"Field inspection finding: Degraded nacelle housing seal measured at {current.HousingSealIntegrityPct:F0}%.{htrNote}{hvacNote}{yawBrakeNote}{yawMotorNote}"
                            : $"Nacelle seal nominal ({current.HousingSealIntegrityPct:F0}%). {oilLabel}: {tel.GearboxOilLevelPct:F1}%.{htrNote}{hvacNote}{yawBrakeNote}{yawMotorNote} Longevity boost applied.";
                        bool anyFinding = current.HousingSealIntegrityPct < 75.0
                            || tel.GearboxOilLevelPct <= LowGearOilThresholdPct
                            || current.BladeHeaterFaulted
                            || current.HvacCoolingFaulted
                            || current.HvacDamperJammed
                            || yawFinding;
                        events.Add(new EventEnvelope(
                            EventId: $"inspect-report-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "INSPECTION_REPORT_READY",
                            Severity: anyFinding ? AlarmSeverity.WARNING : AlarmSeverity.INFO,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: anyFinding ? "CMS-305" : "CMS-100",
                            Summary: $"{current.TurbineId}: {sealNote}",
                            Metadata: new Dictionary<string, string>
                            {
                                ["sensorSource"] = "Manual Field Inspection Report (Nacelle Crew)",
                                ["targetSubsystem"] = subsystem ?? "YAW_TOWER_NACELLE",
                                ["measuredSealPct"] = $"{current.HousingSealIntegrityPct:F0}%",
                                ["gearboxOilPct"] = $"{tel.GearboxOilLevelPct:F1}%",
                                ["bladeHeaterServiceHours"] = $"{current.BladeHeaterHoursSinceService:F1}",
                                ["hvacServiceHours"] = $"{current.HvacHoursSinceLastService:F1}",
                                ["yawBrakePadDepthMm"] = $"{tel.YawBrakePadDepthMm:F1}",
                                ["yawMotorTempC"] = $"{tel.YawMotorTempC:F1}"
                            }));
                    }
                }
                else if (string.Equals(subsystem, nameof(WorkOrderSubsystem.DRIVETRAIN_GEARBOX), StringComparison.OrdinalIgnoreCase))
                {
                    ev.Metadata.TryGetValue("templateId", out string? gearTpl);
                    if (string.Equals(gearTpl, "pw-gearbox-full-oil-change", StringComparison.OrdinalIgnoreCase))
                    {
                        tel = tel with
                        {
                            GearboxOilLevelPct = 100.0,
                            OilDebrisPpm = 8.0,
                            LubeFilterDeltaPBar = 0.35,
                            GearboxOilTempC = Math.Min(tel.GearboxOilTempC, Math.Max(42.0, weather.AmbientTempC + 28.0)),
                            GearboxOilPressureBar = 3.3,
                            GearboxLastServiceDay = currentDay
                        };
                        internalState = internalState with { BearingMicroPittingStage = Math.Max(0.0, internalState.BearingMicroPittingStage - 25.0) };
                        current = current with
                        {
                            LastGearboxOilChangeDay = currentDay,
                            OverallHealthPct = Math.Min(100.0, current.OverallHealthPct + 14.0),
                            LastServiceDay = currentDay,
                            LastServiceMinuteOfDay = currentMin,
                            Telemetry = tel
                        };
                        events.Add(new EventEnvelope(
                            EventId: $"gear-full-oil-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "GEARBOX_FULL_OIL_CHANGE_COMPLETED",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "GEAR-107",
                            Summary: $"{current.TurbineId}: Gearbox full oil change complete (Day {currentDay}). Oil-change cycle reset.",
                            Metadata: BuildWorkOrderMetadata(ev.Metadata, "Field Crew Oil Change")));
                    }
                    else if (string.Equals(gearTpl, "pw-gearbox-bearing-overhaul", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(gearTpl, "ec-gearbox-bearing-overhaul", StringComparison.OrdinalIgnoreCase))
                    {
                        bool isFinalShift = !ev.Metadata.TryGetValue("phaseIndex", out var rawPi)
                            || !ev.Metadata.TryGetValue("phaseTotalCount", out var rawPt)
                            || !int.TryParse(rawPi, out int pi)
                            || !int.TryParse(rawPt, out int pt)
                            || pi >= pt;
                        if (isFinalShift)
                        {
                            ApplyBearingReplacementReset(ref current, ref internalState, BearingAssemblyKind.GEARBOX, weather, currentDay);
                            events.Add(new EventEnvelope(
                                EventId: $"brg-gbx-ok-{current.TurbineId}-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                                TargetEntityId: current.TurbineId,
                                EventType: "GEARBOX_BEARING_OVERHAUL_COMPLETED",
                                Severity: AlarmSeverity.INFO,
                                Visibility: EventVisibility.PLAYER_SCADA,
                                AlarmCode: "BRG-105",
                                Summary: $"{current.TurbineId}: Multi-day gearbox bearing overhaul complete. Bearing wear and trip interlock cleared.",
                                Metadata: BuildWorkOrderMetadata(ev.Metadata, "Bearing Overhaul Team")));
                        }
                    }
                    else if (string.Equals(gearTpl, "pw-gearbox-oil-flush", StringComparison.OrdinalIgnoreCase))
                    {
                        tel = tel with
                        {
                            OilDebrisPpm = 8.0,
                            LubeFilterDeltaPBar = 0.35,
                            GearboxVibrationMmS = Math.Min(tel.GearboxVibrationMmS, 1.35),
                            GearboxLastServiceDay = currentDay
                        };
                        internalState = internalState with { BearingMicroPittingStage = 0.0 };
                        current = current with
                        {
                            OverallHealthPct = Math.Min(100.0, current.OverallHealthPct + 12.0),
                            LastServiceDay = currentDay,
                            LastServiceMinuteOfDay = currentMin,
                            Telemetry = tel
                        };
                        events.Add(new EventEnvelope(
                            EventId: $"gear-flush-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "GEARBOX_OIL_FLUSH_COMPLETED",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "GEAR-105",
                            Summary: $"Gearbox kidney-loop oil flush and filtration complete. {current.TurbineId}-OIL-DEBRIS cleared to nominal.",
                            Metadata: BuildWorkOrderMetadata(ev.Metadata, "Field Crew Maintenance")));
                    }
                    else if (string.Equals(gearTpl, "pw-gearbox-oil-service", StringComparison.OrdinalIgnoreCase))
                    {
                        tel = tel with
                        {
                            GearboxOilLevelPct = 100.0,
                            GearboxOilTempC = Math.Min(tel.GearboxOilTempC, Math.Max(42.0, weather.AmbientTempC + 30.0)),
                            GearboxOilPressureBar = Math.Max(tel.GearboxOilPressureBar, 3.1),
                            LubeFilterDeltaPBar = Math.Min(tel.LubeFilterDeltaPBar, 0.45),
                            GearboxWearPct = Math.Max(0.0, Math.Round(tel.GearboxWearPct - 8.0, 2)),
                            GearboxLastServiceDay = currentDay
                        };
                        current = current with
                        {
                            OverallHealthPct = Math.Min(100.0, current.OverallHealthPct + 10.0),
                            LastServiceDay = currentDay,
                            LastServiceMinuteOfDay = currentMin,
                            Telemetry = tel
                        };
                        events.Add(new EventEnvelope(
                            EventId: $"gear-oil-svc-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "GEARBOX_OIL_SERVICE_COMPLETED",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "GEAR-106",
                            Summary: $"Gearbox oil top-off and filter service complete ({current.TurbineId} oil restored to 100.0%).",
                            Metadata: BuildWorkOrderMetadata(ev.Metadata, "Field Crew Oil Service")));
                    }
                    else
                    {
                        tel = tel with
                        {
                            GearboxOilLevelPct = 100.0,
                            GearboxOilTempC = Math.Max(42.0, weather.AmbientTempC + 34.0),
                            GearboxOilPressureBar = 3.3,
                            GearboxVibrationMmS = 1.1,
                            GearboxWearPct = 0.0,
                            OilDebrisPpm = 8.0,
                            LubeFilterDeltaPBar = 0.35,
                            GearboxLastServiceDay = currentDay,
                            SmokeDetected = false,
                            FireSuppressionArmed = true
                        };
                        internalState = internalState with { BearingMicroPittingStage = 0.0 };
                        current = current with
                        {
                            CatastrophicFailure = false,
                            NacelleFireActive = false,
                            BreakerClosed = !current.LotoLocked && !current.ParkedByOperator,
                            ParkedByOperator = current.LotoLocked,
                            OverallHealthPct = Math.Min(100.0, Math.Max(current.OverallHealthPct + 45.0, 92.0)),
                            LastServiceDay = currentDay,
                            LastServiceMinuteOfDay = currentMin,
                            Telemetry = tel
                        };
                    }
                }
                else if (string.Equals(subsystem, nameof(WorkOrderSubsystem.ROTOR_BLADES_PITCH), StringComparison.OrdinalIgnoreCase))
                {
                    ev.Metadata.TryGetValue("templateId", out string? rotorTpl);
                    if (string.Equals(rotorTpl, "ec-blade-rope-access-repair", StringComparison.OrdinalIgnoreCase))
                    {
                        tel = tel with
                        {
                            LeadingEdgeErosionPct = 1.0,
                            RotorLastServiceDay = currentDay
                        };
                        internalState = internalState with { SubsurfaceDelaminationLatent = false };
                        current = current with
                        {
                            InspectedLeadingEdgeErosionPct = 1.0,
                            LastBladeDroneInspectionDay = currentDay,
                            LepCoatingActive = true,
                            BladeDelaminationDetected = false,
                            OverallHealthPct = Math.Min(100.0, current.OverallHealthPct + 22.0),
                            LastServiceDay = currentDay,
                            LastServiceMinuteOfDay = currentMin,
                            Telemetry = tel
                        };
                    }
                    else if (string.Equals(rotorTpl, "ec-heavy-crane-blade-swap", StringComparison.OrdinalIgnoreCase))
                    {
                        tel = tel with
                        {
                            LeadingEdgeErosionPct = 0.0,
                            RotorLastServiceDay = currentDay
                        };
                        internalState = internalState with { SubsurfaceDelaminationLatent = false };
                        current = current with
                        {
                            CatastrophicFailure = false,
                            InspectedLeadingEdgeErosionPct = 0.0,
                            LastBladeDroneInspectionDay = currentDay,
                            LepCoatingActive = true,
                            BladeDelaminationDetected = false,
                            OverallHealthPct = Math.Min(100.0, Math.Max(current.OverallHealthPct + 40.0, 94.0)),
                            LastServiceDay = currentDay,
                            LastServiceMinuteOfDay = currentMin,
                            Telemetry = tel
                        };
                    }
                    else
                    {
                        // BL-027 / BL-031 Clean Split: Plant Workforce pw-rotor-blade-service services Pitch Hydraulics,
                        // Accumulators & Hub Actuators ONLY â€” external blade surface erosion remains untouched!
                        tel = tel with
                        {
                            BladePitchDeltaDeg = 0.15,
                            PitchReservePct = 100.0,
                            RotorLastServiceDay = currentDay
                        };
                        internalState = internalState with { PitchSealSeepageRate = 0.0 };
                        current = current with
                        {
                            PitchTripCount = 0,
                            PitchLockoutActive = false,
                            BladeHeaterHoursSinceService = 0.0,
                            BladeHeaterLastCheckedDay = currentDay,
                            BladeHeaterFaulted = false,
                            OverallHealthPct = Math.Min(100.0, current.OverallHealthPct + 18.0),
                            LastServiceDay = currentDay,
                            LastServiceMinuteOfDay = currentMin,
                            Telemetry = tel
                        };
                    }
                }
                else if (string.Equals(subsystem, nameof(WorkOrderSubsystem.GENERATOR_STATOR), StringComparison.OrdinalIgnoreCase))
                {
                    ev.Metadata.TryGetValue("templateId", out string? genTpl);
                    if (string.Equals(genTpl, "pw-hvac-damper-test", StringComparison.OrdinalIgnoreCase))
                    {
                        var coolType = capabilities?.NacelleCoolingType ?? NacelleCoolingType.ACTIVE_HVAC_CHILLER;
                        if (coolType == NacelleCoolingType.PASSIVE_VENT)
                        {
                            events.Add(new EventEnvelope(
                                EventId: $"hvac-test-na-{current.TurbineId}-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                                TargetEntityId: current.TurbineId,
                                EventType: "HVAC_DAMPER_TEST_COMPLETED",
                                Severity: AlarmSeverity.INFO,
                                Visibility: EventVisibility.PLAYER_SCADA,
                                AlarmCode: "HVAC-105",
                                Summary: $"HVAC/damper test skipped: model {current.ModelId} uses passive louver ventilation.",
                                Metadata: BuildWorkOrderMetadata(ev.Metadata, "Field Crew Load Test")));
                        }
                        else
                        {
                            bool chillerFault = current.HvacCoolingFaulted;
                            bool damperJam = current.HvacDamperJammed;
                            int daysUnchecked = Math.Max(0, currentDay - current.HvacLastCheckedDay);
                            if (daysUnchecked > 90)
                            {
                                if (coolType == NacelleCoolingType.ACTIVE_HVAC_CHILLER && !chillerFault && input.Rng.NextUnitDouble() < 0.30)
                                {
                                    chillerFault = true;
                                    events.Add(new EventEnvelope(
                                        EventId: $"hvac-401-test-{current.TurbineId}-t{input.Tick}",
                                        Tick: input.Tick,
                                        SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                                        TargetEntityId: current.TurbineId,
                                        EventType: "HVAC_CHILLER_FAULT",
                                        Severity: AlarmSeverity.CRITICAL,
                                        Visibility: EventVisibility.PLAYER_SCADA,
                                        AlarmCode: "HVAC-401",
                                        Summary: "Nacelle HVAC chiller failed to run during load test (status OFF, output 0 kW).",
                                        Metadata: BuildWorkOrderMetadata(ev.Metadata, $"Nacelle HVAC Chiller Run Status ({current.TurbineId}-IO-NENV)",
                                            controllerModuleId: $"{current.TurbineId}-IO-NENV",
                                            sensorId: $"{current.TurbineId}-HVAC-RUN",
                                            readingDisplay: "OFF (FAULT)")));
                                }
                                if (!damperJam && input.Rng.NextUnitDouble() < 0.30)
                                {
                                    damperJam = true;
                                    events.Add(new EventEnvelope(
                                        EventId: $"hvac-402-test-{current.TurbineId}-t{input.Tick}",
                                        Tick: input.Tick,
                                        SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                                        TargetEntityId: current.TurbineId,
                                        EventType: "HVAC_DAMPER_JAMMED",
                                        Severity: AlarmSeverity.CRITICAL,
                                        Visibility: EventVisibility.PLAYER_SCADA,
                                        AlarmCode: "HVAC-402",
                                        Summary: "Nacelle intake louver damper actuator failed to reach commanded position during test.",
                                        Metadata: BuildWorkOrderMetadata(ev.Metadata, $"Nacelle Intake Louver Damper Position ({current.TurbineId}-IO-NENV)",
                                            controllerModuleId: $"{current.TurbineId}-IO-NENV",
                                            sensorId: $"{current.TurbineId}-DAMP-POS",
                                            readingDisplay: "JAMMED")));
                                }
                            }

                            double addHrs = coolType == NacelleCoolingType.ACTIVE_HVAC_CHILLER && !chillerFault ? 0.5 : 0.0;
                            double nextRun = Math.Round(current.HvacRuntimeHours + addHrs, 3);
                            double nextSvc = Math.Round(current.HvacHoursSinceLastService + addHrs, 3);
                            current = current with
                            {
                                HvacRuntimeHours = nextRun,
                                HvacHoursSinceLastService = nextSvc,
                                HvacLastCheckedDay = currentDay,
                                HvacCoolingFaulted = chillerFault,
                                HvacDamperJammed = damperJam,
                                LastServiceDay = currentDay,
                                LastServiceMinuteOfDay = currentMin
                            };

                            if (!chillerFault && !damperJam)
                            {
                                double safeRem = Math.Max(0.0, Math.Round(720.0 - nextSvc, 1));
                                events.Add(new EventEnvelope(
                                    EventId: $"hvac-test-ok-{current.TurbineId}-t{input.Tick}",
                                    Tick: input.Tick,
                                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                                    TargetEntityId: current.TurbineId,
                                    EventType: "HVAC_DAMPER_TEST_COMPLETED",
                                    Severity: AlarmSeverity.INFO,
                                    Visibility: EventVisibility.PLAYER_SCADA,
                                    AlarmCode: "HVAC-105",
                                    Summary: $"Nacelle HVAC and intake damper test passed ({nextSvc:F1}/720 hr since service, {safeRem:F1} hr margin; 90-day test window reset).",
                                    Metadata: BuildWorkOrderMetadata(ev.Metadata, "Field Crew Load Test",
                                        extraKey: "hvacServiceHours", extraValue: $"{nextSvc:F1}")));
                            }
                        }
                    }
                    else if (string.Equals(genTpl, "pw-generator-bearing-swap", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(genTpl, "ec-generator-bearing-swap", StringComparison.OrdinalIgnoreCase))
                    {
                        bool isFinalShift = !ev.Metadata.TryGetValue("phaseIndex", out var rawPi)
                            || !ev.Metadata.TryGetValue("phaseTotalCount", out var rawPt)
                            || !int.TryParse(rawPi, out int pi)
                            || !int.TryParse(rawPt, out int pt)
                            || pi >= pt;
                        if (isFinalShift)
                        {
                            ApplyBearingReplacementReset(ref current, ref internalState, BearingAssemblyKind.GENERATOR, weather, currentDay);
                            events.Add(new EventEnvelope(
                                EventId: $"brg-gen-ok-{current.TurbineId}-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                                TargetEntityId: current.TurbineId,
                                EventType: "GENERATOR_BEARING_SWAP_COMPLETED",
                                Severity: AlarmSeverity.INFO,
                                Visibility: EventVisibility.PLAYER_SCADA,
                                AlarmCode: "BRG-106",
                                Summary: $"{current.TurbineId}: Multi-day generator DE/NDE bearing swap complete. Bearing wear and trip interlock cleared.",
                                Metadata: BuildWorkOrderMetadata(ev.Metadata, "Generator Bearing Team")));
                        }
                    }
                    else if (string.Equals(genTpl, "pw-cooling-pump-overhaul", StringComparison.OrdinalIgnoreCase))
                    {
                        internalState = internalState with
                        {
                            GearboxPumpWearPct = 0.0,
                            ConverterPumpWearPct = 0.0
                        };
                        tel = tel with
                        {
                            GearboxOilCoolerFlowPct = current.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS ? 0.0 : 96.0,
                            GearboxOilTempC = Math.Min(tel.GearboxOilTempC, Math.Max(42.0, weather.AmbientTempC + 30.0)),
                            ConverterPumpRunning = true,
                            ConverterTempC = Math.Min(tel.ConverterTempC, Math.Max(weather.AmbientTempC + 22.0, 52.0))
                        };
                        current = current with
                        {
                            GearboxPrimaryPumpFaulted = false,
                            GearboxActivePump = CoolingPumpSelection.PRIMARY,
                            ConverterPrimaryPumpFaulted = false,
                            ConverterActivePump = CoolingPumpSelection.PRIMARY,
                            OverallHealthPct = Math.Min(100.0, current.OverallHealthPct + 8.0),
                            LastServiceDay = currentDay,
                            LastServiceMinuteOfDay = currentMin,
                            Telemetry = tel
                        };
                        events.Add(new EventEnvelope(
                            EventId: $"cool-pump-ok-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "COOLING_PUMP_OVERHAUL_COMPLETED",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "COOL-105",
                            Summary: $"{current.TurbineId}: Cooling circulation pump overhaul complete. Primary pumps restored to service.",
                            Metadata: BuildWorkOrderMetadata(ev.Metadata, "Field Crew Pump Overhaul")));
                    }
                    else if (string.Equals(genTpl, "pw-cooling-fan-contactor-service", StringComparison.OrdinalIgnoreCase))
                    {
                        internalState = internalState with { CoolingFanWearPct = 0.0 };
                        tel = tel with
                        {
                            CoolingFlowPct = 100.0,
                            GearboxCoolerFanRunning = current.Archetype != DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS,
                            StatorWindingTempC = Math.Min(tel.StatorWindingTempC, Math.Max(weather.AmbientTempC + 25.0, 58.0)),
                            GearboxOilTempC = Math.Min(tel.GearboxOilTempC, Math.Max(42.0, weather.AmbientTempC + 30.0))
                        };
                        current = current with
                        {
                            GeneratorFanFaulted = false,
                            GearboxFanFaulted = false,
                            OverallHealthPct = Math.Min(100.0, current.OverallHealthPct + 6.0),
                            LastServiceDay = currentDay,
                            LastServiceMinuteOfDay = currentMin,
                            Telemetry = tel
                        };
                        events.Add(new EventEnvelope(
                            EventId: $"cool-fan-ok-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "COOLING_FAN_SERVICE_COMPLETED",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "COOL-106",
                            Summary: $"{current.TurbineId}: Cooling fan motor and contactor replacement complete. Fan staging restored.",
                            Metadata: BuildWorkOrderMetadata(ev.Metadata, "Field Crew Fan Service")));
                    }
                    else if (string.Equals(genTpl, "pw-cooling-filter-service", StringComparison.OrdinalIgnoreCase))
                    {
                        tel = tel with
                        {
                            CoolingFlowPct = 100.0,
                            IntakeFilterDeltaPPa = 60.0,
                            StatorWindingTempC = Math.Min(tel.StatorWindingTempC, Math.Max(weather.AmbientTempC + 25.0, 58.0)),
                            ConverterTempC = Math.Min(tel.ConverterTempC, Math.Max(weather.AmbientTempC + 22.0, 52.0)),
                            NacelleAmbientTempC = Math.Min(tel.NacelleAmbientTempC, Math.Round(weather.AmbientTempC + 8.0, 1))
                        };
                        current = current with
                        {
                            IntakeFilterFoulingPct = 0.0,
                            ThermalDerateActive = false,
                            AmbientThermalDeratePct = 0.0,
                            HvacHoursSinceLastService = 0.0,
                            HvacLastCheckedDay = currentDay,
                            HvacCoolingFaulted = false,
                            HvacDamperJammed = false,
                            OverallHealthPct = Math.Min(100.0, current.OverallHealthPct + 12.0),
                            LastServiceDay = currentDay,
                            LastServiceMinuteOfDay = currentMin,
                            Telemetry = tel
                        };
                    }
                    else
                    {
                        tel = tel with
                        {
                            CoolingFlowPct = 100.0,
                            IntakeFilterDeltaPPa = 60.0,
                            GeneratorWearPct = 0.0,
                            StatorWindingTempC = Math.Min(tel.StatorWindingTempC, Math.Max(weather.AmbientTempC + 20.0, 52.0)),
                            GeneratorLastServiceDay = currentDay
                        };
                        current = current with
                        {
                            CatastrophicFailure = current.NacelleFireActive ? current.CatastrophicFailure : false,
                            IntakeFilterFoulingPct = 0.0,
                            ThermalDerateActive = false,
                            AmbientThermalDeratePct = 0.0,
                            HvacHoursSinceLastService = 0.0,
                            HvacLastCheckedDay = currentDay,
                            HvacCoolingFaulted = false,
                            HvacDamperJammed = false,
                            OverallHealthPct = Math.Min(100.0, current.OverallHealthPct + 28.0),
                            LastServiceDay = currentDay,
                            LastServiceMinuteOfDay = currentMin,
                            Telemetry = tel
                        };
                    }
                }
                else if (string.Equals(subsystem, nameof(WorkOrderSubsystem.BRAKING_SPEED), StringComparison.OrdinalIgnoreCase))
                {
                    tel = tel with
                    {
                        BrakePadWearPct = 0.0,
                        BrakeDiscTempC = Math.Max(22.0, weather.AmbientTempC + 12.0),
                        BrakeLastServiceDay = currentDay
                    };
                    internalState = internalState with { YawBrakeDragMultiplier = 1.0 };
                    current = current with
                    {
                        CatastrophicFailure = current.NacelleFireActive ? current.CatastrophicFailure : false,
                        YawBrakeDragActive = false,
                        OverallHealthPct = Math.Min(100.0, current.OverallHealthPct + 20.0),
                        LastServiceDay = currentDay,
                        LastServiceMinuteOfDay = currentMin,
                        Telemetry = tel
                    };
                }
                else if (string.Equals(subsystem, nameof(WorkOrderSubsystem.YAW_TOWER_NACELLE), StringComparison.OrdinalIgnoreCase))
                {
                    ev.Metadata.TryGetValue("templateId", out string? yawTpl);
                    if (string.Equals(yawTpl, "pw-yaw-battery-test", StringComparison.OrdinalIgnoreCase))
                    {
                        bool hasBatt = (capabilities is not null && capabilities.HasYawBackupBattery)
                            || current.HasRetrofit("YAW_BACKUP_BATTERY");
                        if (!hasBatt)
                        {
                            events.Add(new EventEnvelope(
                                EventId: $"yaw-batt-na-{current.TurbineId}-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                                TargetEntityId: current.TurbineId,
                                EventType: "YAW_BATTERY_TEST_COMPLETED",
                                Severity: AlarmSeverity.INFO,
                                Visibility: EventVisibility.PLAYER_SCADA,
                                AlarmCode: "YAW-105",
                                Summary: $"Yaw backup battery test skipped: model {current.ModelId} does not include an external yaw storm backup battery.",
                                Metadata: BuildWorkOrderMetadata(ev.Metadata, "Field Crew Load Test")));
                        }
                        else
                        {
                            current = current with
                            {
                                YawBackupBatteryLastTestedDay = currentDay,
                                LastServiceDay = currentDay,
                                LastServiceMinuteOfDay = currentMin
                            };
                            events.Add(new EventEnvelope(
                                EventId: $"yaw-batt-ok-{current.TurbineId}-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                                TargetEntityId: current.TurbineId,
                                EventType: "YAW_BATTERY_TEST_COMPLETED",
                                Severity: internalState.YawBackupBatteryHealthPct < 70.0 ? AlarmSeverity.WARNING : AlarmSeverity.INFO,
                                Visibility: EventVisibility.PLAYER_SCADA,
                                AlarmCode: "YAW-105",
                                Summary: $"Yaw storm backup battery load test complete ({current.TurbineId}-YAW-BATT; SoC {current.YawBackupBatterySocPct:F0} %, cell health {internalState.YawBackupBatteryHealthPct:F0} %; 90-day test window reset).",
                                Metadata: BuildWorkOrderMetadata(ev.Metadata, "Field Crew Load Test",
                                    extraKey: "yawBatteryHealthPct", extraValue: $"{internalState.YawBackupBatteryHealthPct:F0}%")));
                        }
                    }
                    else if (string.Equals(yawTpl, "pw-yaw-brake-service", StringComparison.OrdinalIgnoreCase))
                    {
                        tel = tel with
                        {
                            YawBrakePadDepthMm = TurbineSensorDescriptors.YawBrakePadNominalDepthMm,
                            YawBrakeLastServicedDay = currentDay
                        };
                        internalState = internalState with
                        {
                            YawBrakeDragMultiplier = 1.0
                        };
                        current = current with
                        {
                            YawBrakeDragActive = false,
                            YawBrakeDepletedLockout = false,
                            OverallHealthPct = Math.Min(100.0, current.OverallHealthPct + 8.0),
                            LastServiceDay = currentDay,
                            LastServiceMinuteOfDay = currentMin,
                            Telemetry = tel
                        };
                        events.Add(new EventEnvelope(
                            EventId: $"yaw-brake-svc-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "YAW_BRAKE_SERVICE_COMPLETED",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "YAW-106",
                            Summary: $"Yaw brake and caliper service complete ({current.TurbineId}-YAW-BRK-DEP restored to {TurbineSensorDescriptors.YawBrakePadNominalDepthMm:F1} mm; caliper drag cleared; 180-day maintenance window reset).",
                            Metadata: BuildWorkOrderMetadata(ev.Metadata, "Field Crew Caliper Service",
                                extraKey: "yawBrakePadDepthMm", extraValue: $"{TurbineSensorDescriptors.YawBrakePadNominalDepthMm:F1}")));
                    }
                    else if (string.Equals(yawTpl, "pw-yaw-motor-replacement", StringComparison.OrdinalIgnoreCase))
                    {
                        double ambientMotorTempC = Math.Round(Math.Max(18.0, weather.AmbientTempC + 6.0), 1);
                        tel = tel with
                        {
                            YawMotorTempC = ambientMotorTempC,
                            YawLastServiceDay = currentDay
                        };
                        internalState = internalState with
                        {
                            YawMotorWearPct = 0.0
                        };
                        current = current with
                        {
                            YawMotorFailed = false,
                            YawMotorThermalLockout = false,
                            OverallHealthPct = Math.Min(100.0, current.OverallHealthPct + 15.0),
                            LastServiceDay = currentDay,
                            LastServiceMinuteOfDay = currentMin,
                            Telemetry = tel
                        };
                        events.Add(new EventEnvelope(
                            EventId: $"yaw-motor-repl-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "YAW_MOTOR_REPLACED",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "YAW-107",
                            Summary: $"Yaw drive motor replaced ({current.TurbineId}-YAW-MOT-TMP reset to {ambientMotorTempC:F1} Â°C; thermal and motor fault lockouts cleared).",
                            Metadata: BuildWorkOrderMetadata(ev.Metadata, "Field Crew Motor Replacement",
                                extraKey: "yawMotorTempC", extraValue: $"{ambientMotorTempC:F1}")));
                    }
                    else
                    {
                        double cooledMotorTempC = Math.Min(tel.YawMotorTempC, Math.Round(Math.Max(18.0, weather.AmbientTempC + 8.0), 1));
                        tel = tel with
                        {
                            YawAngleDeg = NormalizeRoundedCompassDeg(weather.WindDirectionDeg),
                            YawErrorDeg = 0.0,
                            CableTwistTurns = 0.0,
                            YawWearPct = 0.0,
                            YawMotorTempC = cooledMotorTempC,
                            YawLastServiceDay = currentDay,
                            YawBrakePadDepthMm = TurbineSensorDescriptors.YawBrakePadNominalDepthMm,
                            YawBrakeLastServicedDay = currentDay,
                            SmokeDetected = current.NacelleFireActive ? tel.SmokeDetected : false,
                            FireSuppressionArmed = true
                        };
                        internalState = internalState with
                        {
                            YawBackupBatteryHealthPct = 100.0,
                            YawMotorWearPct = 0.0,
                            YawBrakeDragMultiplier = 1.0
                        };
                        current = current with
                        {
                            CatastrophicFailure = current.NacelleFireActive ? current.CatastrophicFailure : false,
                            YawTwistHangFault = false,
                            YawBrakeDragActive = false,
                            YawBrakeDepletedLockout = false,
                            YawMotorThermalLockout = false,
                            YawMotorFailed = false,
                            StormBroadsideDamageActive = false,
                            YawBackupBatterySocPct = 100.0,
                            YawBackupBatteryLastTestedDay = currentDay,
                            YawUntwistAfterSpinDown = false,
                            YawUntwistRealigning = false,
                            TransitionPhase = current.TransitionPhase == TurbineTransitionPhase.YAW_UNTWISTING
                                ? TurbineTransitionPhase.NONE
                                : current.TransitionPhase,
                            TransitionTicksRemaining = current.TransitionPhase == TurbineTransitionPhase.YAW_UNTWISTING
                                ? 0
                                : current.TransitionTicksRemaining,
                            TransitionTotalTicks = current.TransitionPhase == TurbineTransitionPhase.YAW_UNTWISTING
                                ? 0
                                : current.TransitionTotalTicks,
                            OverallHealthPct = Math.Min(100.0, current.OverallHealthPct + 25.0),
                            LastServiceDay = currentDay,
                            LastServiceMinuteOfDay = currentMin,
                            Telemetry = tel
                        };
                    }
                }
                else if (string.Equals(subsystem, nameof(WorkOrderSubsystem.NACELLE_HOUSING_SEAL), StringComparison.OrdinalIgnoreCase))
                {
                    tel = tel with { SealLastServiceDay = currentDay };
                    current = current with
                    {
                        HousingSealIntegrityPct = 100.0,
                        InspectedSealIntegrityPct = 100.0,
                        NacelleMoistureAlert = false,
                        GroundFaultAlarm = false,
                        ParkedByOperator = current.LotoLocked,
                        OverallHealthPct = Math.Min(100.0, current.OverallHealthPct + 25.0),
                        LastServiceDay = currentDay,
                        LastServiceMinuteOfDay = currentMin,
                        Telemetry = tel
                    };
                }
                else if (string.Equals(subsystem, nameof(WorkOrderSubsystem.CONVERTER_ELECTRICAL), StringComparison.OrdinalIgnoreCase))
                {
                    ev.Metadata.TryGetValue("templateId", out string? convTpl);
                    if (string.Equals(convTpl, "pw-converter-glycol-service", StringComparison.OrdinalIgnoreCase))
                    {
                        internalState = internalState with { ConverterCoolantSeepageRate = 0.0 };
                        tel = tel with
                        {
                            ConverterGlycolPressureBar = 2.4,
                            ConverterPumpRunning = true,
                            ConverterCoolantTempC = Math.Min(tel.ConverterCoolantTempC, Math.Max(weather.AmbientTempC + 16.0, 42.0)),
                            ConverterTempC = Math.Min(tel.ConverterTempC, Math.Max(weather.AmbientTempC + 18.0, 48.0)),
                            ConverterLastServiceDay = currentDay
                        };
                        current = current with
                        {
                            ConverterCoolantLowFault = false,
                            LastServiceDay = currentDay,
                            LastServiceMinuteOfDay = currentMin,
                            Telemetry = tel
                        };
                        events.Add(new EventEnvelope(
                            EventId: $"conv-glyc-ok-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "CONVERTER_GLYCOL_SERVICE_COMPLETED",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "CONV-105",
                            Summary: $"{current.TurbineId}: Converter glycol loop pressure test and flush complete (restored to 2.40 bar).",
                            Metadata: BuildWorkOrderMetadata(ev.Metadata, "Field Crew Glycol Service")));
                    }
                    else
                    {
                        // Clears immediate electrical trip and post-breach catastrophic lockout, but does NOT repair a degraded nacelle seal!
                        tel = tel with
                        {
                            ConverterWearPct = 0.0,
                            ConverterTempC = Math.Min(tel.ConverterTempC, Math.Max(weather.AmbientTempC + 18.0, 48.0)),
                            ConverterLastServiceDay = currentDay
                        };
                        current = current with
                        {
                            CatastrophicFailure = current.NacelleFireActive ? current.CatastrophicFailure : false,
                            GroundFaultAlarm = false,
                            OverallHealthPct = Math.Min(100.0, current.OverallHealthPct + 30.0),
                            LastServiceDay = currentDay,
                            LastServiceMinuteOfDay = currentMin,
                            Telemetry = tel
                        };
                    }
                }
                else if (string.Equals(subsystem, nameof(WorkOrderSubsystem.CMS_ANCILLARY), StringComparison.OrdinalIgnoreCase))
                {
                    ev.Metadata.TryGetValue("templateId", out string? cmsTpl);
                    if (string.Equals(cmsTpl, "pw-coolertop-fin-wash", StringComparison.OrdinalIgnoreCase))
                    {
                        internalState = internalState with { CoolerTopFoulingPct = 0.0 };
                        tel = tel with
                        {
                            CoolerTopDeltaTC = Math.Max(tel.CoolerTopDeltaTC, 12.5),
                            StatorWindingTempC = Math.Min(tel.StatorWindingTempC, Math.Max(weather.AmbientTempC + 25.0, 58.0)),
                            ConverterTempC = Math.Min(tel.ConverterTempC, Math.Max(weather.AmbientTempC + 22.0, 52.0)),
                            GearboxOilTempC = Math.Min(tel.GearboxOilTempC, Math.Max(weather.AmbientTempC + 30.0, 56.0))
                        };
                        current = current with
                        {
                            ThermalDerateActive = false,
                            AmbientThermalDeratePct = 0.0,
                            LastServiceDay = currentDay,
                            LastServiceMinuteOfDay = currentMin,
                            Telemetry = tel
                        };
                        events.Add(new EventEnvelope(
                            EventId: $"cool-wash-ok-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "COOLERTOP_FIN_WASH_COMPLETED",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "COOL-107",
                            Summary: $"{current.TurbineId}: External CoolerTop radiator fin wash complete. Heat rejection restored.",
                            Metadata: BuildWorkOrderMetadata(ev.Metadata, "Field Crew Radiator Wash")));
                    }
                    else if (string.Equals(cmsTpl, "pw-blade-heater-test", StringComparison.OrdinalIgnoreCase))
                    {
                        bool hasHeaters = capabilities is null || capabilities.HasBladeHeaterSystem;
                        if (!hasHeaters)
                        {
                            events.Add(new EventEnvelope(
                                EventId: $"htr-test-na-{current.TurbineId}-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                                TargetEntityId: current.TurbineId,
                                EventType: "BLADE_HEATER_TEST_COMPLETED",
                                Severity: AlarmSeverity.INFO,
                                Visibility: EventVisibility.PLAYER_SCADA,
                                AlarmCode: "HTR-105",
                                Summary: $"Blade heater test skipped: model {current.ModelId} is not equipped with electro-thermal blade heaters.",
                                Metadata: BuildWorkOrderMetadata(ev.Metadata, "Field Crew Load Test")));
                        }
                        else
                        {
                            bool testFailed = current.BladeHeaterFaulted;
                            int daysUnchecked = Math.Max(0, currentDay - current.BladeHeaterLastCheckedDay);
                            if (!testFailed && daysUnchecked > 90 && input.Rng.NextUnitDouble() < 0.30)
                            {
                                testFailed = true;
                                events.Add(new EventEnvelope(
                                    EventId: $"htr-401-test-{current.TurbineId}-t{input.Tick}",
                                    Tick: input.Tick,
                                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                                    TargetEntityId: current.TurbineId,
                                    EventType: "BLADE_HEATER_FAULT",
                                    Severity: AlarmSeverity.CRITICAL,
                                    Visibility: EventVisibility.PLAYER_SCADA,
                                    AlarmCode: "HTR-401",
                                    Summary: "Blade anti-ice heater contactor failed to engage during load test (output 0 kW).",
                                    Metadata: BuildWorkOrderMetadata(ev.Metadata, $"Blade Anti-Ice Heater Relay ({current.TurbineId}-PLC-PTCH)",
                                        controllerModuleId: $"{current.TurbineId}-PLC-PTCH",
                                        sensorId: $"{current.TurbineId}-HEAT-RLY",
                                        readingDisplay: "FAULT (0 kW)")));
                            }

                            double nextRunHrs = testFailed ? current.BladeHeaterRuntimeHours : Math.Round(current.BladeHeaterRuntimeHours + 0.5, 3);
                            double nextSvcHrs = testFailed ? current.BladeHeaterHoursSinceService : Math.Round(current.BladeHeaterHoursSinceService + 0.5, 3);
                            current = current with
                            {
                                BladeHeaterRuntimeHours = nextRunHrs,
                                BladeHeaterHoursSinceService = nextSvcHrs,
                                BladeHeaterLastCheckedDay = currentDay,
                                BladeHeaterFaulted = testFailed,
                                LastServiceDay = currentDay,
                                LastServiceMinuteOfDay = currentMin
                            };

                            if (!testFailed)
                            {
                                double safeRem = Math.Max(0.0, Math.Round(720.0 - nextSvcHrs, 1));
                                events.Add(new EventEnvelope(
                                    EventId: $"htr-test-ok-{current.TurbineId}-t{input.Tick}",
                                    Tick: input.Tick,
                                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                                    TargetEntityId: current.TurbineId,
                                    EventType: "BLADE_HEATER_TEST_COMPLETED",
                                    Severity: AlarmSeverity.INFO,
                                    Visibility: EventVisibility.PLAYER_SCADA,
                                    AlarmCode: "HTR-105",
                                    Summary: $"Electro-thermal blade heater load test passed ({current.TurbineId}-HTR-HRS; {nextSvcHrs:F1}/720 hr since service, {safeRem:F1} hr margin; 90-day test window reset).",
                                    Metadata: BuildWorkOrderMetadata(ev.Metadata, "Field Crew Load Test",
                                        extraKey: "bladeHeaterServiceHours", extraValue: $"{nextSvcHrs:F1}")));
                            }
                        }
                    }
                    else if (string.Equals(cmsTpl, "pw-blade-heater-service", StringComparison.OrdinalIgnoreCase))
                    {
                        tel = tel with { CmsLastServiceDay = currentDay };
                        current = current with
                        {
                            BladeHeaterHoursSinceService = 0.0,
                            BladeHeaterLastCheckedDay = currentDay,
                            BladeHeaterFaulted = false,
                            OverallHealthPct = Math.Min(100.0, current.OverallHealthPct + 12.0),
                            LastServiceDay = currentDay,
                            LastServiceMinuteOfDay = currentMin,
                            Telemetry = tel
                        };
                        events.Add(new EventEnvelope(
                            EventId: $"htr-svc-done-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "BLADE_HEATER_SERVICED",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "HTR-106",
                            Summary: $"Blade heater element and contactor service complete. {current.TurbineId}-HTR-HRS service timer reset and HTR-401 fault cleared.",
                            Metadata: BuildWorkOrderMetadata(ev.Metadata, "Field Crew Maintenance")));
                    }
                    else
                    {
                        tel = tel with
                        {
                            LpsIntact = true,
                            CmsLastServiceDay = currentDay
                        };
                        internalState = internalState with { LpsReceptorIntegrityPct = 100.0 };
                        current = current with
                        {
                            LastLpsCheckDay = currentDay,
                            BladeHeaterHoursSinceService = 0.0,
                            BladeHeaterLastCheckedDay = currentDay,
                            BladeHeaterFaulted = false,
                            OverallHealthPct = Math.Min(100.0, current.OverallHealthPct + 20.0),
                            LastServiceDay = currentDay,
                            LastServiceMinuteOfDay = currentMin,
                            Telemetry = tel
                        };
                    }
                }
                else
                {
                    current = current with
                    {
                        OverallHealthPct = Math.Min(100.0, current.OverallHealthPct + 35.0),
                        LastServiceDay = currentDay,
                        LastServiceMinuteOfDay = currentMin
                    };
                }

                // Track Emergency-Stop Lockout clearance: requires BOTH an inspection AND a mechanical/safety repair!
                if (current.EmergencyStopLockout)
                {
                    bool completedInspection = string.Equals(workType, nameof(WorkOrderType.LONGEVITY_INSPECTION), StringComparison.OrdinalIgnoreCase)
                        || string.Equals(workType, nameof(WorkOrderType.ROUTINE_COMPLIANCE), StringComparison.OrdinalIgnoreCase)
                        || string.Equals(workType, nameof(WorkOrderType.EMERGENCY_SAFETY_INSPECTION), StringComparison.OrdinalIgnoreCase);

                    bool isDiagnosticTestTemplate = string.Equals(completedTemplateId, "pw-yaw-battery-test", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(completedTemplateId, "pw-hvac-damper-test", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(completedTemplateId, "pw-blade-heater-test", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(completedTemplateId, "pw-coolertop-fin-wash", StringComparison.OrdinalIgnoreCase);

                    bool completedMechRepair = !completedInspection
                        && !isDiagnosticTestTemplate
                        && (string.Equals(workType, nameof(WorkOrderType.CORRECTIVE), StringComparison.OrdinalIgnoreCase)
                            || string.Equals(workType, nameof(WorkOrderType.MAJOR_COMPONENT_SWAP), StringComparison.OrdinalIgnoreCase)
                            || string.Equals(workType, nameof(WorkOrderType.PREVENTIVE), StringComparison.OrdinalIgnoreCase))
                        && (string.Equals(subsystem, nameof(WorkOrderSubsystem.BRAKING_SPEED), StringComparison.OrdinalIgnoreCase)
                            || string.Equals(subsystem, nameof(WorkOrderSubsystem.DRIVETRAIN_GEARBOX), StringComparison.OrdinalIgnoreCase)
                            || string.Equals(subsystem, nameof(WorkOrderSubsystem.YAW_TOWER_NACELLE), StringComparison.OrdinalIgnoreCase)
                            || string.Equals(subsystem, nameof(WorkOrderSubsystem.CONVERTER_ELECTRICAL), StringComparison.OrdinalIgnoreCase)
                            || string.Equals(subsystem, nameof(WorkOrderSubsystem.GENERATOR_STATOR), StringComparison.OrdinalIgnoreCase)
                            || string.Equals(subsystem, nameof(WorkOrderSubsystem.ROTOR_BLADES_PITCH), StringComparison.OrdinalIgnoreCase)
                            || string.Equals(subsystem, nameof(WorkOrderSubsystem.NACELLE_HOUSING_SEAL), StringComparison.OrdinalIgnoreCase)
                            || string.Equals(subsystem, nameof(WorkOrderSubsystem.CMS_ANCILLARY), StringComparison.OrdinalIgnoreCase));

                    bool wasReadyForArm = current.EmergencyInspectionCompleted && current.EmergencyRepairCompleted;
                    bool inspDone = current.EmergencyInspectionCompleted || completedInspection;
                    bool repDone = current.EmergencyRepairCompleted || completedMechRepair;
                    current = current with
                    {
                        EmergencyInspectionCompleted = inspDone,
                        EmergencyRepairCompleted = repDone
                    };

                    if (inspDone && repDone && !wasReadyForArm && !current.CatastrophicFailure && !current.NacelleFireActive)
                    {
                        events.Add(new EventEnvelope(
                            EventId: $"estop-ready-arm-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "EMERGENCY_LOCKOUT_READY_FOR_SYS_ARM",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "MAINT-105",
                            Summary: $"{current.TurbineId}: Emergency safety inspection and brake repair complete. SYS ARM required.",
                            Metadata: new Dictionary<string, string>
                            {
                                ["sensorSource"] = "Site Safety & Maintenance Sign-Off Registry"
                            }));
                    }
                }
            }
        }

        // Apply operator unit & global commands.
        bool stationAuxDeEnergized = input.ReadOnlyWorld.PlantBessGrid.AuxBusSource == AuxBusSource.DE_ENERGIZED;
        foreach (var cmd in input.Commands.Where(c => c.TargetEntityId is null || c.TargetEntityId == current.TurbineId))
        {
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
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = "SUB-001-RTU-AUX",
                        ["sensorSource"] = "Substation Aux RTU (SUB-001-RTU-AUX)"
                    }));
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
                || (cmd.CommandType == CommandType.REBOOT_TURBINE_CONTROLLER && current.TransitionPhase != TurbineTransitionPhase.PLC_REBOOTING);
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
                        ["controllerModuleId"] = $"{current.TurbineId}-PLC-CONV",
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
                                Metadata: new Dictionary<string, string>
                                {
                                    ["controllerModuleId"] = $"{current.TurbineId}-IO-NENV",
                                    ["sensorId"] = $"{current.TurbineId}-DAMP-POS",
                                    ["commandSource"] = "SET_HVAC_MODE",
                                    ["readingDisplay"] = "JAMMED",
                                    ["sensorSource"] = $"Nacelle Intake Louver Damper Position ({current.TurbineId}-IO-NENV)"
                                }));
                            events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: Intake damper jammed."));
                            break;
                        }

                        int damperUncheckedDays = Math.Max(0, currentDay - current.HvacLastCheckedDay);
                        if (parsedHvac != current.HvacRecirculationMode
                            && damperUncheckedDays > 90
                            && input.Rng.NextUnitDouble() < 0.30)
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
                                Metadata: new Dictionary<string, string>
                                {
                                    ["controllerModuleId"] = $"{current.TurbineId}-IO-NENV",
                                    ["sensorId"] = $"{current.TurbineId}-DAMP-POS",
                                    ["commandSource"] = "SET_HVAC_MODE",
                                    ["readingDisplay"] = "JAMMED",
                                    ["sensorSource"] = $"Nacelle Intake Louver Damper Position ({current.TurbineId}-IO-NENV)"
                                }));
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
                    if (cmd.Issuer != CommandIssuer.DEBUG_TOOLS
                        && TurbineLockoutPolicy.TryGetStandardSubsystemControlBlocker(current, "Cooling loop mode", stationAuxDeEnergized: false, underConstruction: false, lockWhenParked: false, out string loopBlockReason, out _))
                    {
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, loopBlockReason));
                        break;
                    }
                    if (cmd.Payload.TryGetValue("loop", out string? rawLoop)
                        && Enum.TryParse<CoolingLoopKind>(rawLoop, true, out var parsedLoop)
                        && cmd.Payload.TryGetValue("mode", out string? rawLoopMode)
                        && Enum.TryParse<CoolingLoopMode>(rawLoopMode, true, out var parsedLoopMode))
                    {
                        if (parsedLoop == CoolingLoopKind.GEARBOX_OIL && current.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS)
                        {
                            events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: Direct-drive unit has no gearbox oil cooling loop."));
                            break;
                        }
                        current = parsedLoop switch
                        {
                            CoolingLoopKind.GEARBOX_OIL => current with { GearboxCoolingMode = parsedLoopMode },
                            CoolingLoopKind.GENERATOR => current with { GeneratorCoolingMode = parsedLoopMode },
                            CoolingLoopKind.CONVERTER_GLYCOL => current with { ConverterCoolingMode = parsedLoopMode },
                            _ => current
                        };
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(
                            input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.COMPLETED,
                            $"{current.TurbineId}: {parsedLoop} cooling set to {parsedLoopMode}."));
                    }
                    break;

                case CommandType.SWITCH_COOLING_STANDBY_PUMP:
                    if (cmd.Issuer != CommandIssuer.DEBUG_TOOLS
                        && TurbineLockoutPolicy.TryGetStandardSubsystemControlBlocker(current, "Cooling pump switchover", stationAuxDeEnergized: false, underConstruction: false, lockWhenParked: false, out string pumpBlockReason, out _))
                    {
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, pumpBlockReason));
                        break;
                    }
                    if (cmd.Payload.TryGetValue("loop", out string? rawPumpLoop)
                        && Enum.TryParse<CoolingLoopKind>(rawPumpLoop, true, out var parsedPumpLoop)
                        && cmd.Payload.TryGetValue("pump", out string? rawPumpSel)
                        && Enum.TryParse<CoolingPumpSelection>(rawPumpSel, true, out var parsedPumpSel))
                    {
                        var coolArch = (capabilities ?? TurbineModelCapabilities.DefaultFor(current.Archetype)).EffectiveCoolingArchitecture(current.Archetype);
                        if (parsedPumpSel == CoolingPumpSelection.STANDBY && !coolArch.HasDualRedundantPumps)
                        {
                            events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: Model lacks dual redundant cooling pumps."));
                            break;
                        }
                        if (parsedPumpLoop == CoolingLoopKind.GEARBOX_OIL)
                        {
                            if (current.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS)
                            {
                                events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: Direct-drive unit has no gearbox oil pump."));
                                break;
                            }
                            current = current with { GearboxActivePump = parsedPumpSel };
                        }
                        else if (parsedPumpLoop == CoolingLoopKind.CONVERTER_GLYCOL)
                        {
                            current = current with { ConverterActivePump = parsedPumpSel };
                        }
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(
                            input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.COMPLETED,
                            $"{current.TurbineId}: {parsedPumpLoop} switched to {parsedPumpSel} pump."));
                    }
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
                        bool nextInherit = ov.InheritFleet;
                        bool nextNightQuiet = ov.NightLowNoiseEnabled;
                        var nextShadow = ov.ShadowFlickerOverride;
                        var nextBat = ov.BatCurtailmentOverride;

                        if (cmd.Payload.TryGetValue("inheritFleet", out string? rawInh) && bool.TryParse(rawInh, out bool parsedInh))
                        {
                            nextInherit = parsedInh;
                        }
                        if (cmd.Payload.TryGetValue("nightLowNoiseEnabled", out string? rawQuiet) && bool.TryParse(rawQuiet, out bool parsedQuiet))
                        {
                            nextNightQuiet = parsedQuiet;
                        }
                        if (cmd.Payload.TryGetValue("shadowFlickerOverride", out string? rawShad) && Enum.TryParse<ComplianceOverrideSetting>(rawShad, true, out var parsedShad))
                        {
                            nextShadow = parsedShad;
                        }
                        if (cmd.Payload.TryGetValue("batCurtailmentOverride", out string? rawBat) && Enum.TryParse<ComplianceOverrideSetting>(rawBat, true, out var parsedBat))
                        {
                            nextBat = parsedBat;
                        }

                        current = current with
                        {
                            EnvironmentalOverrides = new TurbineEnvironmentalOverrides(
                                InheritFleet: nextInherit,
                                NightLowNoiseEnabled: nextNightQuiet,
                                ShadowFlickerOverride: nextShadow,
                                BatCurtailmentOverride: nextBat)
                        };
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
                            Metadata: new Dictionary<string, string>
                            {
                                ["controllerModuleId"] = $"{current.TurbineId}-PLC-YAWN",
                                ["sensorId"] = $"{current.TurbineId}-YAW-TWIST",
                                ["sensorSource"] = $"Yaw Cable Twist Counter ({current.TurbineId}-PLC-YAWN)"
                            }));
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
                            Metadata: new Dictionary<string, string>
                            {
                                ["controllerModuleId"] = $"{current.TurbineId}-IO-BRAK",
                                ["sensorSource"] = $"Rotor Lock Pin Interlock ({current.TurbineId}-IO-BRAK)"
                            }));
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

                    current = current with
                    {
                        LotoLocked = true,
                        ParkedByOperator = true,
                        BreakerClosed = false,
                        OperationalState = TurbineOperationalState.LOTO_MAINTENANCE
                    };
                    events.Add(new EventEnvelope(
                        EventId: $"loto-engaged-{current.TurbineId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                        TargetEntityId: current.TurbineId,
                        EventType: "TURBINE_LOTO_ENGAGED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "LOTO-101",
                        Summary: "Lock-Out / Tag-Out engaged. Breaker locked open and rotor holding brake engaged.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["commandSource"] = "ENGAGE_LOTO",
                            ["isLoto"] = "true",
                            ["sensorSource"] = "CMD: ENGAGE_LOTO"
                        }));
                    break;

                case CommandType.REMOVE_TURBINE_LOTO:
                    if (current.LotoLocked)
                    {
                        current = current with
                        {
                            LotoLocked = false,
                            ParkedByOperator = true,
                            BreakerClosed = false
                        };
                        events.Add(new EventEnvelope(
                            EventId: $"loto-removed-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "TURBINE_LOTO_REMOVED",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "LOTO-104",
                            Summary: "Lock-Out / Tag-Out removed. Unit returned to parked control.",
                            Metadata: new Dictionary<string, string>
                            {
                                ["commandSource"] = "REMOVE_LOTO",
                                ["isLoto"] = "true",
                                ["sensorSource"] = "CMD: REMOVE_LOTO"
                            }));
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
                        var (pitchTicks, brakeTicks) = ComputeSpinDownStageTicks(current, localWindMps, nominalDown, isEmergencyBraking: false);
                        int estTotalMin = pitchTicks + 1 + brakeTicks;
                        current = current with
                        {
                            TransitionPhase = TurbineTransitionPhase.SPINNING_DOWN_PITCH,
                            TransitionTicksRemaining = pitchTicks,
                            TransitionTotalTicks = pitchTicks,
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
                        break;
                    }
                    if (current.EmergencyStopLockout)
                    {
                        break;
                    }
                    {
                        tel = current.SafeTelemetry;
                        double effectiveWind = weather.TurbineWindSamples.TryGetValue(current.TurbineId, out var ws)
                            ? Math.Max(ws.EffectiveWindSpeedMps, weather.FreeStreamWindSpeedMps)
                            : weather.FreeStreamWindSpeedMps;
                        bool isHighWind = effectiveWind >= EmergencyStopHighWindThresholdMps;
                        var (nominalDown, _) = ResolveNominalInertiaTicks(current, turbineModels);
                        double ratedRpm = ComputeRatedRotorRpm(current.Archetype);
                        double rpmRatio = Math.Clamp(tel.RotorRpm / Math.Max(1.0, ratedRpm), 0.15, 1.35);
                        double inertiaScale = Math.Clamp(nominalDown / 5.0, 0.7, 3.0);

                        double padWearDelta = (isHighWind ? 14.0 : 6.0) * Math.Clamp(0.75 + (0.35 * rpmRatio) + (0.15 * (inertiaScale - 1.0)), 0.75, 2.2);
                        double rotorStressDelta = tel.RotorRpm > 0.5
                            ? Math.Round((isHighWind ? 2.6 : 1.2) * rpmRatio * Math.Clamp(0.8 + (0.25 * inertiaScale), 0.8, 2.0), 2)
                            : 0.0;
                        double gearStressDelta = current.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS
                            ? 0.0
                            : Math.Round(rotorStressDelta * 1.45, 2);
                        double brakeDiscTemp = Math.Round(Math.Max(tel.BrakeDiscTempC, weather.AmbientTempC + (isHighWind ? 120.0 : 65.0) + (inertiaScale * 8.0)), 1);
                        bool fireIgnited = isHighWind && input.Rng.DeriveSubstream($"{current.TurbineId}-estop-fire").NextUnitDouble() < EmergencyStopHighWindFireChance;

                        if (fireIgnited)
                        {
                            tel = tel with
                            {
                                HoldingBrakeEngaged = true,
                                RotorRpm = 0.0,
                                GeneratorRpm = 0.0,
                                PitchAngleDeg = 88.0,
                                BrakePadWearPct = Math.Min(100.0, Math.Round(tel.BrakePadWearPct + padWearDelta + 15.0, 2)),
                                LeadingEdgeErosionPct = Math.Min(100.0, Math.Round(tel.LeadingEdgeErosionPct + rotorStressDelta, 2)),
                                GearboxWearPct = Math.Min(100.0, Math.Round(tel.GearboxWearPct + gearStressDelta, 2)),
                                BrakeDiscTempC = 245.0,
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
                                Metadata: new Dictionary<string, string>
                                {
                                    ["controllerModuleId"] = $"{current.TurbineId}-PLC-YAWN",
                                    ["sensorId"] = $"{current.TurbineId}-SMOKE-OPT",
                                    ["readingDisplay"] = "SMOKE / FLAME ALARM",
                                    ["sensorSource"] = $"Nacelle Optical Smoke Detector ({current.TurbineId}-PLC-YAWN)",
                                    ["brakeDiscTempC"] = "245.0 Â°C"
                                }));
                        }
                        else
                        {
                            tel = tel with
                            {
                                HoldingBrakeEngaged = true,
                                BrakePadWearPct = Math.Min(100.0, Math.Round(tel.BrakePadWearPct + padWearDelta, 2)),
                                LeadingEdgeErosionPct = Math.Min(100.0, Math.Round(tel.LeadingEdgeErosionPct + rotorStressDelta, 2)),
                                GearboxWearPct = Math.Min(100.0, Math.Round(tel.GearboxWearPct + gearStressDelta, 2)),
                                BrakeDiscTempC = brakeDiscTemp
                            };
                            current = current with
                            {
                                ParkedByOperator = true,
                                BreakerClosed = false,
                                TransitionPhase = TurbineTransitionPhase.NONE,
                                TransitionTicksRemaining = 0,
                                TransitionTotalTicks = 0,
                                SpinDownEmergencyBraking = true,
                                YawUntwistAfterSpinDown = false,
                                EmergencyStopLockout = true,
                                EmergencyInspectionCompleted = false,
                                EmergencyRepairCompleted = false,
                                OverallHealthPct = Math.Max(15.0, Math.Round(current.OverallHealthPct - (rotorStressDelta * 0.6), 2)),
                                Telemetry = tel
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
                                    ["brakeDiscTempC"] = $"{brakeDiscTemp:F1} Â°C"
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
                    // BL-114: Stage-2 BearingOverridableTrip -> Stage-3 Catastrophic Seizure ONLY on repeated operator restart override!
                    if (current.BearingOverridableTripActive)
                    {
                        int nextOverrideCount = internalState.BearingTripOverrideCount + 1;
                        internalState = internalState with { BearingTripOverrideCount = nextOverrideCount };
                        if (nextOverrideCount >= 2)
                        {
                            current = current with
                            {
                                BearingOverridableTripActive = false,
                                CatastrophicFailure = true,
                                BreakerClosed = false,
                                OperationalState = TurbineOperationalState.FAULT_TRIP,
                                ActivePowerMw = 0.0,
                                OverallHealthPct = Math.Min(current.OverallHealthPct, 12.0),
                                Telemetry = current.SafeTelemetry with { HoldingBrakeEngaged = true, RotorRpm = 0.0, GeneratorRpm = 0.0 }
                            };
                            events.Add(new EventEnvelope(
                                EventId: $"brg-501-{current.TurbineId}-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                                TargetEntityId: current.TurbineId,
                                EventType: "BEARING_CATASTROPHIC_SEIZURE",
                                Severity: AlarmSeverity.EMERGENCY,
                                Visibility: EventVisibility.PLAYER_SCADA,
                                AlarmCode: "BRG-501",
                                Summary: $"{current.TurbineId}: Catastrophic bearing seizure following repeated restart overrides. Secondary shaft/drivetrain damage occurred.",
                                Metadata: new Dictionary<string, string>
                                {
                                    ["controllerModuleId"] = $"{current.TurbineId}-IO-DRVT",
                                    ["sensorId"] = $"{current.TurbineId}-CMS-VIB",
                                    ["sensorSource"] = "Bearing Protection System"
                                }));
                            events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: BRG-501 catastrophic bearing seizure."));
                            break;
                        }
                        current = current with { BearingOverridableTripActive = false };
                        events.Add(new EventEnvelope(
                            EventId: $"brg-202-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "BEARING_TRIP_OVERRIDDEN",
                            Severity: AlarmSeverity.WARNING,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "BRG-202",
                            Summary: $"{current.TurbineId}: Bearing protective trip overridden (override #{nextOverrideCount}). Repeated override risks catastrophic seizure.",
                            Metadata: new Dictionary<string, string>
                            {
                                ["sensorSource"] = "Bearing Protection System"
                            }));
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
                            if (!moistWasAlert && ConverterElectricalSubsystemModule.IsTurbineSensorHealthy(current, $"{current.TurbineId}-MOIST-PRB"))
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
                                        ["controllerModuleId"] = $"{current.TurbineId}-IO-NENV",
                                        ["sensorSource"] = $"{current.TurbineId}-MOIST-PRB"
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
        }

        // BL-024 Dedicated Single-Contact Turbine Security Sensors ({uid}-BASE-DOOR, HATCH-TMPR, LADDER-PIR, NAC-PIR under {uid}-IO-NENV)
        current = ApplyTurbineSecurityEventsAndDebug(current, input, events);

        return current;
    }
}
