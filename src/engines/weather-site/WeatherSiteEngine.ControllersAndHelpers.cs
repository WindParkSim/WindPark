using System.Globalization;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.WeatherSite;

public sealed partial class WeatherSiteEngine
{
    private static List<OtControllerRuntimeState> AdvanceWeatherControllersAndCommands(
        WeatherSiteState prev,
        EngineTickInput input,
        IReadOnlyList<SensorHealthRecord> wxSensorHealth,
        List<EventEnvelope> emitted,
        out HashSet<string> relockedPacsHosts)
    {
        var nextControllerStates = OtControllerPolicy.EnsureStates(prev.ControllerStates, ControllerModuleCatalog.WeatherModules).ToList();
        relockedPacsHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Advance active reboot countdowns on Weather/Security Tier-3 controllers (BL-153).
        OtControllerPolicy.AdvanceRebootCountdowns(
            nextControllerStates,
            ControllerModuleCatalog.WeatherModules,
            input.Tick,
            EngineId.WEATHER_SITE,
            eventIdPrefix: "wx",
            emitted,
            targetControllerIdOnEvent: true);

        // Apply Tier-3 controller Chaos wrenches & from-scratch brownout fallback owned by WEATHER_SITE (BL-153 Wave 3).
        foreach (var ev in input.IncomingEvents.Where(static e =>
            e.Metadata is not null
            && e.EventType is EventTypes.InternalWrenchEffect or EventTypes.InternalEventEffect))
        {
            if (ev.EventType == EventTypes.InternalWrenchEffect
                && ev.Metadata!.TryGetValue("wrenchId", out var wxWid)
                && string.Equals(wxWid, "met-rtu-telemetry-buffer-stall", StringComparison.OrdinalIgnoreCase))
            {
                int metIdx = OtControllerPolicy.FindIndex(nextControllerStates, WeatherControllerIds.Met1Rtu);
                if (metIdx >= 0)
                {
                    var mSt = nextControllerStates[metIdx];
                    nextControllerStates[metIdx] = (mSt with { BufferStalled = true, BufferedFrameCount = 16, PollSuccessPct = 38.0 })
                        .WithAppendedEvent(new OtControllerEventRecord(input.Tick, "POLL-STALL", "RTU_POLL", "Met Mast RTU telemetry buffer stalled; frames queued."));
                }
                emitted.Add(new EventEnvelope(
                    EventId: $"wx-met-stall-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WEATHER_SITE,
                    TargetEntityId: "MET-001",
                    EventType: EventTypes.OtControllerBufferStall,
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "SYS-214",
                    Summary: $"{WeatherControllerIds.Met1Rtu}: Met Mast RTU telemetry buffer stalled. Force poll or reboot controller to clear.",
                    Metadata: OtMetadata.ForController(WeatherControllerIds.Met1Rtu)));
            }
            else if (ev.EventType == EventTypes.InternalEventEffect
                && ev.Metadata!.TryGetValue("eventId", out var wxEid)
                && string.Equals(wxEid, "ot-controller-dc-bus-brownout", StringComparison.OrdinalIgnoreCase)
                && input.ReadOnlyWorld.PlantBessGrid.SubstationTier < 1)
            {
                int metIdx = OtControllerPolicy.FindIndex(nextControllerStates, WeatherControllerIds.Met1Rtu);
                if (metIdx >= 0)
                {
                    var mSt = nextControllerStates[metIdx];
                    nextControllerStates[metIdx] = (mSt with { BufferStalled = true, BufferedFrameCount = 20, PollSuccessPct = 32.0 })
                        .WithAppendedEvent(new OtControllerEventRecord(input.Tick, "DC-SAG", "FAULT", "24V DC control cabinet brownout stalled Met Mast RTU buffer."));
                }
                emitted.Add(new EventEnvelope(
                    EventId: $"wx-dc-brownout-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WEATHER_SITE,
                    TargetEntityId: "MET-001",
                    EventType: "OT_CONTROLLER_DC_BUS_BROWNOUT",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "SYS-310",
                    Summary: $"{WeatherControllerIds.Met1Rtu}: OT control cabinet 24V DC brownout stalled Met Mast RTU telemetry buffer.",
                    Metadata: OtMetadata.ForController(WeatherControllerIds.Met1Rtu)));
            }
        }

        // Handle Tier-3 controller commands owned by WEATHER_SITE (BL-153).
        foreach (var cmd in input.Commands)
        {
            if (!OtControllerPolicy.IsControllerCommand(cmd.CommandType)) continue;
            string? ctrlId = OtControllerPolicy.ResolveCommandControllerModuleId(cmd);
            int ci = OtControllerPolicy.FindIndex(nextControllerStates, ctrlId);
            if (ci < 0) continue;
            var def = ControllerModuleCatalog.WeatherModules[ci];
            var st = nextControllerStates[ci];

            switch (cmd.CommandType)
            {
                case CommandType.REBOOT_OT_CONTROLLER:
                    if (st.RebootTicksRemaining > 0)
                    {
                        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.WEATHER_SITE, cmd, ActuatorProgressState.REJECTED, $"{st.ControllerModuleId}: Reboot already in progress."));
                        break;
                    }
                    st = (st with { RebootTicksRemaining = OtControllerPolicy.DefaultRebootDurationTicks })
                        .WithAppendedEvent(new OtControllerEventRecord(input.Tick, "REBOOT-START", "REBOOT", $"Remote watchdog reset initiated ({OtControllerPolicy.DefaultRebootDurationTicks} min)."));
                    nextControllerStates[ci] = st;
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.WEATHER_SITE, cmd, ActuatorProgressState.EXECUTING, $"{st.ControllerModuleId}: Rebooting controller.", estimatedTicksRemaining: OtControllerPolicy.DefaultRebootDurationTicks));
                    break;

                case CommandType.RUN_CONTROLLER_DIAGNOSTIC:
                    OtControllerPolicy.ExecutePlcDiagnostic(
                        cmd,
                        input.Tick,
                        EngineId.WEATHER_SITE,
                        eventIdPrefix: "wx",
                        def,
                        def.HostEntityId,
                        wxSensorHealth,
                        nextControllerStates,
                        ci,
                        emitted);
                    break;

                case CommandType.FORCE_POLL_RTU:
                    OtControllerPolicy.ExecuteForcePollRtu(
                        cmd,
                        input.Tick,
                        EngineId.WEATHER_SITE,
                        def,
                        def.HostEntityId,
                        nextControllerStates,
                        ci,
                        emitted);
                    break;

                case CommandType.RESET_IED_86_LOCKOUT:
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                        input.Tick,
                        EngineId.WEATHER_SITE,
                        cmd,
                        ActuatorProgressState.REJECTED,
                        $"{st.ControllerModuleId}: ANSI 86 reset applies only to IED protective relays."));
                    break;

                case CommandType.SET_PIDS_ZONE_BYPASS:
                    if (def.Kind != ControllerModuleKind.PIDS_PACS_PANEL || !def.ControllerModuleId.Contains("PIDS", StringComparison.OrdinalIgnoreCase))
                    {
                        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.WEATHER_SITE, cmd, ActuatorProgressState.REJECTED, $"{st.ControllerModuleId}: Not a PIDS perimeter panel."));
                        break;
                    }
                    if (st.HardwareFaultActive || st.RebootTicksRemaining > 0)
                    {
                        OtControllerPolicy.EmitOfflineRejection(emitted, input.Tick, EngineId.WEATHER_SITE, def.HostEntityId, cmd, st.ControllerModuleId, $"{st.ControllerModuleId}: PIDS panel offline or rebooting.");
                        break;
                    }
                    bool bypassed = cmd.Payload.TryGetValue(CommandPayloadKeys.Bypassed, out var rawBp)
                        ? string.Equals(rawBp, "true", StringComparison.OrdinalIgnoreCase)
                        : !st.PidsZoneBypassed;
                    st = (st with { PidsZoneBypassed = bypassed })
                        .WithAppendedEvent(new OtControllerEventRecord(input.Tick, bypassed ? "PIDS-BYPASS" : "PIDS-ARM", "SECURITY_OVERRIDE", bypassed ? "Perimeter zone manually bypassed (shunted)." : "Perimeter zone re-armed."));
                    nextControllerStates[ci] = st;
                    emitted.Add(new EventEnvelope(
                        EventId: $"pids-bp-{st.ControllerModuleId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WEATHER_SITE,
                        TargetEntityId: def.HostEntityId,
                        EventType: bypassed ? "PIDS_ZONE_BYPASSED" : "PIDS_ZONE_REARMED",
                        Severity: bypassed ? AlarmSeverity.ADVISORY : AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: bypassed ? "SEC-215" : "SEC-115",
                        Summary: bypassed
                            ? $"{st.ControllerModuleId}: Perimeter PIDS zone {def.HostEntityId} BYPASSED. Nuisance alerts suppressed; intrusions will not trigger perimeter alarm."
                            : $"{st.ControllerModuleId}: Perimeter PIDS zone {def.HostEntityId} re-armed.",
                        Metadata: new Dictionary<string, string> { [EventMetadataKeys.SensorSource] = $"PIDS Security Panel ({st.ControllerModuleId})" }));
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.WEATHER_SITE, cmd, ActuatorProgressState.COMPLETED, bypassed ? $"{st.ControllerModuleId}: Zone bypassed." : $"{st.ControllerModuleId}: Zone re-armed."));
                    break;

                case CommandType.SET_PACS_ACCESS_CONTROL:
                    if (def.Kind != ControllerModuleKind.PIDS_PACS_PANEL || !def.ControllerModuleId.Contains("PACS", StringComparison.OrdinalIgnoreCase))
                    {
                        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.WEATHER_SITE, cmd, ActuatorProgressState.REJECTED, $"{st.ControllerModuleId}: Not a PACS access panel."));
                        break;
                    }
                    string pacsAction = cmd.Payload.TryGetValue(CommandPayloadKeys.Action, out var rawAct) ? rawAct.Trim().ToUpperInvariant() : "SET_LOCKDOWN";
                    if (pacsAction == "RELOCK")
                    {
                        if (st.HardwareFaultActive || st.RebootTicksRemaining > 0)
                        {
                            OtControllerPolicy.EmitOfflineRejection(emitted, input.Tick, EngineId.WEATHER_SITE, def.HostEntityId, cmd, st.ControllerModuleId, $"{st.ControllerModuleId}: Panel faulted or rebooting.");
                            break;
                        }
                        relockedPacsHosts.Add(def.HostEntityId);
                        st = st.WithAppendedEvent(new OtControllerEventRecord(input.Tick, "PACS-RELOCK", "SECURITY_OVERRIDE", $"Remote door/gate relock issued for {def.HostEntityId}."));
                        nextControllerStates[ci] = st;
                        emitted.Add(new EventEnvelope(
                            EventId: $"pacs-relock-{st.ControllerModuleId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.WEATHER_SITE,
                            TargetEntityId: def.HostEntityId,
                            EventType: "PACS_REMOTE_RELOCK",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "SEC-116",
                            Summary: $"{st.ControllerModuleId}: Remote door/gate relock completed for {def.HostEntityId}.",
                            Metadata: new Dictionary<string, string> { [EventMetadataKeys.SensorSource] = $"PACS Access Panel ({st.ControllerModuleId})" }));
                        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.WEATHER_SITE, cmd, ActuatorProgressState.COMPLETED, $"{st.ControllerModuleId}: Relock issued."));
                    }
                    else
                    {
                        if (st.HardwareFaultActive || st.RebootTicksRemaining > 0)
                        {
                            OtControllerPolicy.EmitOfflineRejection(emitted, input.Tick, EngineId.WEATHER_SITE, def.HostEntityId, cmd, st.ControllerModuleId, $"{st.ControllerModuleId}: Panel faulted or rebooting.");
                            break;
                        }
                        bool locked = cmd.Payload.TryGetValue(CommandPayloadKeys.Locked, out var rawLk)
                            ? string.Equals(rawLk, "true", StringComparison.OrdinalIgnoreCase)
                            : !st.PacsAccessLockdown;
                        st = (st with { PacsAccessLockdown = locked })
                            .WithAppendedEvent(new OtControllerEventRecord(input.Tick, locked ? "PACS-LOCKDOWN" : "PACS-NORMAL", "SECURITY_OVERRIDE", locked ? "Access lockdown enabled (contractor ingress slowed)." : "Access lockdown lifted."));
                        nextControllerStates[ci] = st;
                        emitted.Add(new EventEnvelope(
                            EventId: $"pacs-lock-{st.ControllerModuleId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.WEATHER_SITE,
                            TargetEntityId: def.HostEntityId,
                            EventType: locked ? "PACS_ACCESS_LOCKDOWN_ENABLED" : "PACS_ACCESS_LOCKDOWN_CLEARED",
                            Severity: locked ? AlarmSeverity.ADVISORY : AlarmSeverity.INFO,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: locked ? "SEC-216" : "SEC-117",
                            Summary: locked
                                ? $"{st.ControllerModuleId}: Access Lockdown ACTIVE at {def.HostEntityId}. Contractor ingress slowed."
                                : $"{st.ControllerModuleId}: Access Lockdown lifted at {def.HostEntityId}.",
                            Metadata: new Dictionary<string, string> { [EventMetadataKeys.SensorSource] = $"PACS Access Panel ({st.ControllerModuleId})" }));
                        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.WEATHER_SITE, cmd, ActuatorProgressState.COMPLETED, locked ? $"{st.ControllerModuleId}: Access lockdown enabled." : $"{st.ControllerModuleId}: Access lockdown lifted."));
                    }
                    break;

                case CommandType.SET_OT_IDS_ISOLATION:
                    OtControllerPolicy.ExecuteSetOtIdsIsolation(
                        cmd,
                        input.Tick,
                        EngineId.WEATHER_SITE,
                        def,
                        segmentLabel: "Admin",
                        isolatedLogText: "Segment isolated. Downstream COMMS_LOSS active.",
                        isolatedAlarmText: "Admin OT segment ISOLATED. Lateral probes blocked; child telemetry reporting COMMS_LOSS.",
                        nextControllerStates,
                        ci,
                        emitted);
                    break;

                case CommandType.DEBUG_SET_CONTROLLER_STATE:
                    if (cmd.Issuer != CommandIssuer.DEBUG_TOOLS)
                    {
                        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.WEATHER_SITE, cmd, ActuatorProgressState.REJECTED, $"{st.ControllerModuleId}: Debug command requires DEBUG_TOOLS issuer."));
                        break;
                    }
                    string dbgAction = cmd.Payload.TryGetValue(CommandPayloadKeys.Action, out var rawDbgAct) ? rawDbgAct.Trim().ToUpperInvariant() : string.Empty;
                    switch (dbgAction)
                    {
                        case "SOFT_FAULT":
                            nextControllerStates[ci] = (st with { SoftFaultActive = true })
                                .WithAppendedEvent(new OtControllerEventRecord(input.Tick, "DBG-SOFT", "FAULT", $"[DEBUG] Soft fault injected on {st.ControllerModuleId}."));
                            emitted.Add(new EventEnvelope(
                                EventId: $"wx-otc-soft-{st.ControllerModuleId}-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.WEATHER_SITE,
                                TargetEntityId: def.HostEntityId,
                                EventType: EventTypes.OtControllerCommsLoss,
                                Severity: AlarmSeverity.WARNING,
                                Visibility: EventVisibility.PLAYER_SCADA,
                                AlarmCode: "SYS-205",
                                Summary: $"{st.ControllerModuleId}: Controller communications fault active (child telemetry blind).",
                                Metadata: new Dictionary<string, string>
                                {
                                    [EventMetadataKeys.ControllerModuleId] = st.ControllerModuleId,
                                    [EventMetadataKeys.SensorSource] = $"OT Controller Supervisor ({st.ControllerModuleId})"
                                }));
                            break;
                        case "HARDWARE_FAULT":
                            nextControllerStates[ci] = (st with { HardwareFaultActive = true })
                                .WithAppendedEvent(new OtControllerEventRecord(input.Tick, "DBG-HW", "FAULT", $"[DEBUG] Hardware fault injected on {st.ControllerModuleId}."));
                            emitted.Add(new EventEnvelope(
                                EventId: $"wx-otc-hw-{st.ControllerModuleId}-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.WEATHER_SITE,
                                TargetEntityId: def.HostEntityId,
                                EventType: EventTypes.OtControllerHardwareFault,
                                Severity: AlarmSeverity.WARNING,
                                Visibility: EventVisibility.PLAYER_SCADA,
                                AlarmCode: "SYS-410",
                                Summary: $"{st.ControllerModuleId}: Hardware card failure detected. Field service required.",
                                Metadata: new Dictionary<string, string>
                                {
                                    [EventMetadataKeys.ControllerModuleId] = st.ControllerModuleId,
                                    [EventMetadataKeys.SensorSource] = $"OT Controller Supervisor ({st.ControllerModuleId})"
                                }));
                            break;
                        case "BUFFER_STALL":
                            nextControllerStates[ci] = (st with { BufferStalled = true, BufferedFrameCount = 16, PollSuccessPct = 38.0 })
                                .WithAppendedEvent(new OtControllerEventRecord(input.Tick, "DBG-STALL", "RTU_POLL", $"[DEBUG] Telemetry buffer stall injected on {st.ControllerModuleId}."));
                            emitted.Add(new EventEnvelope(
                                EventId: $"wx-otc-stall-{st.ControllerModuleId}-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.WEATHER_SITE,
                                TargetEntityId: def.HostEntityId,
                                EventType: EventTypes.OtControllerBufferStall,
                                Severity: AlarmSeverity.WARNING,
                                Visibility: EventVisibility.PLAYER_SCADA,
                                AlarmCode: "SYS-214",
                                Summary: $"{st.ControllerModuleId}: Telemetry polling buffer stalled.",
                                Metadata: new Dictionary<string, string>
                                {
                                    [EventMetadataKeys.ControllerModuleId] = st.ControllerModuleId,
                                    [EventMetadataKeys.SensorSource] = $"OT Controller Supervisor ({st.ControllerModuleId})"
                                }));
                            break;
                        case "HEAL":
                            nextControllerStates[ci] = (st with
                            {
                                SoftFaultActive = false,
                                HardwareFaultActive = false,
                                BufferStalled = false,
                                BufferedFrameCount = 0,
                                PollSuccessPct = 100.0,
                                RebootTicksRemaining = 0,
                                RebootInducedSafeStop = false,
                                PidsZoneBypassed = false,
                                PacsAccessLockdown = false,
                                OtIdsSegmentIsolated = false
                            }).WithAppendedEvent(new OtControllerEventRecord(input.Tick, "DBG-HEAL", "RECOVERY", $"[DEBUG] Controller restored to nominal state on {st.ControllerModuleId}."));
                            break;
                    }
                    break;
            }
        }

        // Handle completed Tier-3 controller inspect, test & service work orders targeting WEATHER_SITE modules (BL-153).
        for (int i = 0; i < input.IncomingEvents.Count; i++)
        {
            OtControllerPolicy.TryApplyControllerWorkOrderCompletion(
                input.IncomingEvents[i],
                input.Tick,
                nextControllerStates,
                ControllerModuleCatalog.WeatherModules,
                allowIedRelayService: false,
                out _);
        }
        return nextControllerStates;
    }

    /// <summary>
    /// Smooth 24-hour diurnal wind profile aligned with typical utility demand cycles
    /// (steady overnight ~8.0 m/s, morning ramp ~10.3 m/s, evening demand peak ~11.8 m/s).
    /// </summary>
    public static double ComputeDiurnalWindTargetMps(double hourOfDay, double phaseShiftHours = 0.0, double amplitudeScale = 1.0)
    {
        double shifted = (hourOfDay + phaseShiftHours + 24.0) % 24.0;
        double primaryWave = Math.Cos((shifted - 17.5) * (2.0 * Math.PI / 24.0));
        double morningHarmonic = Math.Cos((shifted - 9.5) * (4.0 * Math.PI / 24.0));
        return 9.85 + (amplitudeScale * ((1.65 * primaryWave) + (0.42 * morningHarmonic)));
    }

    public static string GetDayPhaseLabel(int minuteOfDay) => minuteOfDay switch
    {
        >= 300 and < 480 => "DAWN",
        >= 480 and < 1080 => "DAY",
        >= 1080 and < 1260 => "DUSK",
        _ => "NIGHT"
    };

    private static void EmitAdvanceForecastAlert(
        List<EventEnvelope> emitted,
        long tick,
        int currentDay,
        int currentMinuteOfDay,
        WeatherEventMode pendingEvent,
        int etaMinutes)
    {
        int totalEtaMin = currentMinuteOfDay + etaMinutes;
        int etaDay = currentDay + (totalEtaMin / 1440);
        int etaClockMin = totalEtaMin % 1440;
        string etaClockText = $"Day {etaDay} {etaClockMin / 60:D2}:{etaClockMin % 60:D2}";
        string leadText = etaMinutes >= 60
            ? $"{etaMinutes / 60.0:F1} hr"
            : $"{etaMinutes} min";

        var (eventType, severity, alarmCode, description) = pendingEvent switch
        {
            WeatherEventMode.LIGHT_RAIN => (
                "LIGHT_RAIN_FORECAST",
                AlarmSeverity.INFO,
                "WX-101",
                $"WX Report: Light rain forecast to arrive in ~{leadText} (ETA {etaClockText})."),
            WeatherEventMode.HIGH_WIND_CAUTION => (
                "HIGH_WIND_FORECAST",
                AlarmSeverity.INFO,
                "WX-103",
                $"WX Report: Elevated wind corridor forecast in ~{leadText} (ETA {etaClockText})."),
            WeatherEventMode.RAIN_FRONT => (
                "MODERATE_RAIN_FORECAST",
                AlarmSeverity.INFO,
                "WX-104",
                $"WX Report: Moderate rain front forecast in ~{leadText} (ETA {etaClockText})."),
            WeatherEventMode.SEVERE_RAIN => (
                "SEVERE_WEATHER_FORECAST",
                AlarmSeverity.WARNING,
                "WX-203",
                $"WX Advisory: Severe rainfall cell forecast in ~{leadText} (ETA {etaClockText})."),
            WeatherEventMode.SEVERE_FLOOD => (
                "SEVERE_FLOOD_FORECAST",
                AlarmSeverity.WARNING,
                "WX-203",
                $"WX Advisory: Extreme rainfall & flood-risk system forecast in ~{leadText} (ETA {etaClockText})."),
            WeatherEventMode.SEVERE_GALE => (
                "SEVERE_GALE_FORECAST",
                AlarmSeverity.WARNING,
                "WX-203",
                $"WX Advisory: Severe gale-force wind system forecast in ~{leadText} (ETA {etaClockText})."),
            _ => (
                "WEATHER_FORECAST",
                AlarmSeverity.INFO,
                "WX-101",
                $"WX Report: Weather shift forecast in ~{leadText} (ETA {etaClockText}).")
        };

        emitted.Add(new EventEnvelope(
            EventId: $"wx-forecast-{pendingEvent.ToString().ToLowerInvariant()}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.WEATHER_SITE,
            TargetEntityId: "wx-forecast-feed",
            EventType: eventType,
            Severity: severity,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: alarmCode,
            Summary: description,
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Regional Mesoscale WX Forecast Feed",
                ["forecastLeadMinutes"] = etaMinutes.ToString(),
                ["etaClock"] = etaClockText
            }));
    }

    private void AdvanceActiveEventTimers(
        ISeededRng rng,
        string? mapId,
        SiteAccessMode accessMode,
        ref WeatherEventMode activeEvent,
        ref WeatherEventMode pendingArrivalEvent,
        ref int eventTicksRemaining,
        ref int cooldownTicksRemaining,
        ref bool forecastAnnounced)
    {
        if (activeEvent != WeatherEventMode.NONE)
        {
            eventTicksRemaining--;
            if (eventTicksRemaining <= 0)
            {
                if (activeEvent == WeatherEventMode.FORECAST_PENDING && pendingArrivalEvent != WeatherEventMode.NONE)
                {
                    // Forecast lead time elapsed -> weather system arrives on site!
                    activeEvent = pendingArrivalEvent;
                    pendingArrivalEvent = WeatherEventMode.NONE;
                    eventTicksRemaining = activeEvent switch
                    {
                        WeatherEventMode.LIGHT_RAIN => NextInt(rng, 90, 175),
                        WeatherEventMode.HIGH_WIND_CAUTION => NextInt(rng, 85, 165),
                        WeatherEventMode.RAIN_FRONT => NextInt(rng, 75, 145),
                        WeatherEventMode.SEVERE_RAIN => NextInt(rng, 50, 90),
                        WeatherEventMode.SEVERE_GALE => NextInt(rng, 45, 75),
                        WeatherEventMode.SEVERE_FLOOD => NextInt(rng, 45, 75),
                        _ => 90
                    };
                    return;
                }

                var finished = activeEvent;
                activeEvent = WeatherEventMode.NONE;
                pendingArrivalEvent = WeatherEventMode.NONE;
                forecastAnnounced = false;
                cooldownTicksRemaining = finished switch
                {
                    WeatherEventMode.SEVERE_FLOOD => 2880, // ~2 full game days minimum calm after extreme flood
                    WeatherEventMode.SEVERE_RAIN or WeatherEventMode.SEVERE_GALE => 1440, // ~1 full game day
                    WeatherEventMode.RAIN_FRONT => 420,    // ~7 game hours
                    _ => 210                               // ~3.5 game hours
                };
            }

            return;
        }

        if (!_enableDynamicRainFronts)
        {
            return;
        }

        if (cooldownTicksRemaining > 0)
        {
            cooldownTicksRemaining--;
            return;
        }

        // Biome-calibrated per-minute natural weather probabilities (1,440 ticks = 1 game day).
        // Every natural weather system enters FORECAST_PENDING (0.5-2.0 game hr lead time) first!
        var rainProfile = ResolveBiomeRainProfile(mapId, accessMode);
        double pFlood = 0.000008 * rainProfile.SevereRainScale;
        double pGale = 0.000025;
        double pSevereRain = 0.000035 * rainProfile.SevereRainScale;
        double pModRain = 0.000180 * rainProfile.NaturalRainRateScale;
        double pLightRain = 0.001250 * rainProfile.NaturalRainRateScale;
        double pHighWind = 0.001750;

        double cFlood = pFlood;
        double cGale = cFlood + pGale;
        double cSevereRain = cGale + pSevereRain;
        double cModRain = cSevereRain + pModRain;
        double cLightRain = cModRain + pLightRain;
        double cHighWind = cLightRain + pHighWind;

        double roll = rng.NextUnitDouble();
        WeatherEventMode? nextPending = roll switch
        {
            _ when roll < cFlood => WeatherEventMode.SEVERE_FLOOD,
            _ when roll < cGale => WeatherEventMode.SEVERE_GALE,
            _ when roll < cSevereRain => WeatherEventMode.SEVERE_RAIN,
            _ when roll < cModRain => WeatherEventMode.RAIN_FRONT,
            _ when roll < cLightRain => WeatherEventMode.LIGHT_RAIN,
            _ when roll < cHighWind => WeatherEventMode.HIGH_WIND_CAUTION,
            _ => null
        };

        if (nextPending is not null)
        {
            activeEvent = WeatherEventMode.FORECAST_PENDING;
            pendingArrivalEvent = nextPending.Value;
            eventTicksRemaining = NextInt(rng, MinForecastLeadTicks, MaxForecastLeadTicks + 1);
            forecastAnnounced = false;
        }
    }

    public static IReadOnlyList<string> ComputeShadowFlickerPerimeterTurbineIds(
        IReadOnlyList<TurbineUnitState> turbines,
        bool isOnshore)
    {
        if (!isOnshore || turbines is null || turbines.Count == 0)
        {
            return Array.Empty<string>();
        }

        double cx = 0.0;
        double cy = 0.0;
        for (int i = 0; i < turbines.Count; i++)
        {
            cx += turbines[i].Position.XM;
            cy += turbines[i].Position.YM;
        }
        cx /= turbines.Count;
        cy /= turbines.Count;

        int takeCount = Math.Max(1, (int)Math.Round(turbines.Count * 0.20, MidpointRounding.AwayFromZero));
        return turbines
            .OrderByDescending(t =>
            {
                double dx = t.Position.XM - cx;
                double dy = t.Position.YM - cy;
                return (dx * dx) + (dy * dy);
            })
            .ThenBy(static t => t.TurbineId, StringComparer.OrdinalIgnoreCase)
            .Take(takeCount)
            .Select(static t => t.TurbineId)
            .OrderBy(static id => id, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

}
