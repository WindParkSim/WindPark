using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.TurbineSubsystems;

public sealed partial class TurbineSubsystemsEngine
{
    private static TurbineUnitState ApplyTurbineWorkAndServiceEvents(
        TurbineUnitState turbine,
        ref TurbineInternalState internalState,
        EngineTickInput input,
        WeatherSiteState weather,
        int currentDay,
        int currentMin,
        ref IReadOnlyList<OtControllerRuntimeState> ctrlStates,
        TurbineModelCapabilities? capabilities,
        List<EventEnvelope> events)
    {
        var current = turbine;
        var tel = current.SafeTelemetry;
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
                current = current with { LotoLocked = true, BreakerClosed = false, ParkedByOperator = true, RemoteFleetControl = false };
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
                    events.Add(ScadaEventEmitter.Turbine.EmitNtcTurbRetrofitCommissioned(
                        eventId: $"rtrf-ok-{current.TurbineId}-{normId}-t{input.Tick}",
                        tick: input.Tick,
                        targetEntityId: current.TurbineId,
                        unitId: current.TurbineId,
                        retrofitName: rSpec?.DisplayName ?? normId,
                        metadata: new Dictionary<string, string>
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
                ev.Metadata.TryGetValue("workOrderId", out string? completedWorkOrderId);
                if (TryHandleTurbineControllerServiceCompletion(ref current, ev, input.Tick, ref ctrlStates))
                {
                    // Tier-3 controller service never falsely clears mechanical/electrical subsystem faults.
                    continue;
                }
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
                    string compNotes = $"{yawBrakeNote}{yawMotorNote}{bearingFindingNote}";
                    var compMeta = new Dictionary<string, string>
                    {
                        ["sensorSource"] = "On-Site Compliance & Safety Inspector",
                        ["lastComplianceDay"] = currentDay.ToString(),
                        ["nextComplianceDueDay"] = nextDue.ToString(),
                        ["yawBrakePadDepthMm"] = $"{tel.YawBrakePadDepthMm:F1}",
                        ["yawMotorTempC"] = $"{tel.YawMotorTempC:F1}"
                    };
                    events.Add((yawFinding || bearingFindingNote.Length > 0)
                        ? ScadaEventEmitter.Turbine.EmitAltTurbRoutineComplianceFindings(
                            eventId: $"maint-passed-{current.TurbineId}-t{input.Tick}",
                            tick: input.Tick,
                            targetEntityId: current.TurbineId,
                            unitId: current.TurbineId,
                            dayNumber: currentDay,
                            nextDueDay: nextDue,
                            findingsNote: compNotes,
                            metadata: compMeta)
                        : ScadaEventEmitter.Turbine.EmitMsgTurbRoutineCompliancePassed(
                            eventId: $"maint-passed-{current.TurbineId}-t{input.Tick}",
                            tick: input.Tick,
                            targetEntityId: current.TurbineId,
                            unitId: current.TurbineId,
                            dayNumber: currentDay,
                            nextDueDay: nextDue,
                            statusNote: compNotes,
                            metadata: compMeta));
                    if (lpsNeededRefurb)
                    {
                        events.Add(ScadaEventEmitter.Turbine.EmitMsgTurbLpsGroundingRefurbished(
                            eventId: $"lps-refurb-{current.TurbineId}-t{input.Tick}",
                            tick: input.Tick,
                            targetEntityId: current.TurbineId,
                            unitId: current.TurbineId,
                            prevLpsPct: prevLpsPct,
                            strikeCount: tel.LightningStrikeCount,
                            metadata: OtMetadata.ForSensor(TurbineSensorIds.For(current.TurbineId).LpsCnt, TurbineControllerIds.For(current.TurbineId).RtuCms, turbineArchetype: current.Archetype)));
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
                        var droneMeta = new Dictionary<string, string>
                        {
                            ["sensorSource"] = "External Contractor UAV Blade Inspection Report",
                            ["measuredLeePct"] = $"{measuredLee:F1}%",
                            ["delaminationDetected"] = delamFound ? "true" : "false"
                        };
                        string droneEventId = $"bld-drone-{current.TurbineId}-t{input.Tick}";
                        events.Add(delamFound
                            ? ScadaEventEmitter.Turbine.EmitAltTurbDroneBladeDelamination(
                                eventId: droneEventId,
                                tick: input.Tick,
                                targetEntityId: current.TurbineId,
                                unitId: current.TurbineId,
                                dayNumber: currentDay,
                                metadata: droneMeta)
                            : (measuredLee >= 35.0
                                ? ScadaEventEmitter.Turbine.EmitAltTurbDroneBladeErosion(
                                    eventId: droneEventId,
                                    tick: input.Tick,
                                    targetEntityId: current.TurbineId,
                                    unitId: current.TurbineId,
                                    dayNumber: currentDay,
                                    leePct: measuredLee,
                                    metadata: droneMeta)
                                : ScadaEventEmitter.Turbine.EmitMsgTurbDroneBladeSurveyOk(
                                    eventId: droneEventId,
                                    tick: input.Tick,
                                    targetEntityId: current.TurbineId,
                                    unitId: current.TurbineId,
                                    dayNumber: currentDay,
                                    leePct: measuredLee,
                                    metadata: droneMeta)));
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

                        bool isDd = current.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS;
                        string oilLabel = isDd ? "Main Bearing Lube" : "Gearbox Oil";
                        string oilLabelKey = isDd ? "oil_label.main_bearing" : "oil_label.gearbox";
                        string htrNote = capabilities is null || capabilities.HasBladeHeaterSystem
                            ? $" Blade Heater: {current.BladeHeaterHoursSinceService:F1}/720 hr since service ({(current.BladeHeaterFaulted ? "FAULTED" : "OK")})."
                            : string.Empty;
                        string hvacNote = capabilities is null || capabilities.NacelleCoolingType == NacelleCoolingType.ACTIVE_HVAC_CHILLER
                            ? $" Active HVAC: {current.HvacHoursSinceLastService:F1}/720 hr since service ({(current.HvacCoolingFaulted ? "CHILLER FAULT" : (current.HvacDamperJammed ? "DAMPER JAM" : "OK"))})."
                            : string.Empty;
                        var (yawBrakeNote, yawMotorNote, yawFinding) = BuildYawBrakeAndMotorInspectionNotes(current, tel);
                        string detailNotes = $"{htrNote}{hvacNote}{yawBrakeNote}{yawMotorNote}";
                        string findingBody = current.HousingSealIntegrityPct < 75.0
                            ? $"Field inspection finding: Degraded nacelle housing seal measured at {current.HousingSealIntegrityPct:F0}%.{detailNotes}"
                            : $"Field inspection finding: Nacelle seal {current.HousingSealIntegrityPct:F0}%. {oilLabel}: {tel.GearboxOilLevelPct:F1}%.{detailNotes}";
                        bool anyFinding = current.HousingSealIntegrityPct < 75.0
                            || tel.GearboxOilLevelPct <= LowGearOilThresholdPct
                            || current.BladeHeaterFaulted
                            || current.HvacCoolingFaulted
                            || current.HvacDamperJammed
                            || yawFinding;
                        var inspMeta = new Dictionary<string, string>
                        {
                            ["sensorSource"] = "Manual Field Inspection Report (Nacelle Crew)",
                            ["targetSubsystem"] = subsystem ?? "YAW_TOWER_NACELLE",
                            ["measuredSealPct"] = $"{current.HousingSealIntegrityPct:F0}%",
                            ["gearboxOilPct"] = $"{tel.GearboxOilLevelPct:F1}%",
                            ["bladeHeaterServiceHours"] = $"{current.BladeHeaterHoursSinceService:F1}",
                            ["hvacServiceHours"] = $"{current.HvacHoursSinceLastService:F1}",
                            ["yawBrakePadDepthMm"] = $"{tel.YawBrakePadDepthMm:F1}",
                            ["yawMotorTempC"] = $"{tel.YawMotorTempC:F1}"
                        };
                        events.Add(anyFinding
                            ? ScadaEventEmitter.Turbine.EmitAltTurbLongevityInspectionFinding(
                                eventId: $"inspect-report-{current.TurbineId}-t{input.Tick}",
                                tick: input.Tick,
                                targetEntityId: current.TurbineId,
                                unitId: current.TurbineId,
                                reportBody: findingBody,
                                metadata: inspMeta)
                            : ScadaEventEmitter.Turbine.EmitMsgTurbLongevityInspectionOk(
                                eventId: $"inspect-report-{current.TurbineId}-t{input.Tick}",
                                tick: input.Tick,
                                targetEntityId: current.TurbineId,
                                unitId: current.TurbineId,
                                sealPct: current.HousingSealIntegrityPct,
                                oilLabelKey: oilLabelKey,
                                oilPct: tel.GearboxOilLevelPct,
                                detailNotes: detailNotes,
                                metadata: inspMeta));
                    }
                }
                else if (string.Equals(subsystem, nameof(WorkOrderSubsystem.DRIVETRAIN_GEARBOX), StringComparison.OrdinalIgnoreCase))
                {
                    ev.Metadata.TryGetValue("templateId", out string? gearTpl);
                    if (TryHandlePhase4WorkOrderTemplate(gearTpl, ref current, ref internalState, ref tel, weather, ev, input.Tick, currentDay, currentMin, events))
                    {
                        // Handled in CoolingAndBearings partial.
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
                        events.Add(ScadaEventEmitter.Turbine.EmitMsgTurbGearboxOilFlushOk(
                            eventId: $"gear-flush-{current.TurbineId}-t{input.Tick}",
                            tick: input.Tick,
                            targetEntityId: current.TurbineId,
                            unitId: current.TurbineId,
                            sensorId: TurbineSensorIds.For(current.TurbineId).OilDebris,
                            metadata: BuildWorkOrderMetadata(ev.Metadata, "Field Crew Maintenance")));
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
                        events.Add(ScadaEventEmitter.Turbine.EmitMsgTurbGearboxOilServiceOk(
                            eventId: $"gear-oil-svc-{current.TurbineId}-t{input.Tick}",
                            tick: input.Tick,
                            targetEntityId: current.TurbineId,
                            unitId: current.TurbineId,
                            metadata: BuildWorkOrderMetadata(ev.Metadata, "Field Crew Oil Service")));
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
                        // Accumulators & Hub Actuators ONLY - external blade surface erosion remains untouched!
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
                            events.Add(ScadaEventEmitter.Turbine.EmitMsgTurbHvacTestSkipped(
                                eventId: $"hvac-test-na-{current.TurbineId}-t{input.Tick}",
                                tick: input.Tick,
                                targetEntityId: current.TurbineId,
                                unitId: current.TurbineId,
                                modelId: current.ModelId,
                                metadata: BuildWorkOrderMetadata(ev.Metadata, "Field Crew Load Test")));
                        }
                        else
                        {
                            bool chillerFault = current.HvacCoolingFaulted;
                            bool damperJam = current.HvacDamperJammed;
                            int daysUnchecked = Math.Max(0, currentDay - current.HvacLastCheckedDay);
                            if (daysUnchecked > 90)
                            {
                                var hvacTestRng = input.Rng.DeriveSubstream($"{current.TurbineId}-hvac-test");
                                if (coolType == NacelleCoolingType.ACTIVE_HVAC_CHILLER && !chillerFault && hvacTestRng.NextUnitDouble() < 0.30)
                                {
                                    chillerFault = true;
                                    events.Add(ScadaEventEmitter.Turbine.EmitAltTurbHvacChillerTestFault(
                                        eventId: $"hvac-401-test-{current.TurbineId}-t{input.Tick}",
                                        tick: input.Tick,
                                        targetEntityId: current.TurbineId,
                                        unitId: current.TurbineId,
                                        sensorId: TurbineSensorIds.For(current.TurbineId).HvacRun,
                                        controllerModuleId: TurbineControllerIds.For(current.TurbineId).IoNenv,
                                        metadata: BuildWorkOrderMetadata(ev.Metadata, $"Nacelle HVAC Chiller Status Contact ({TurbineSensorIds.For(current.TurbineId).HvacRun})",
                                            controllerModuleId: TurbineControllerIds.For(current.TurbineId).IoNenv,
                                            sensorId: TurbineSensorIds.For(current.TurbineId).HvacRun,
                                            readingDisplay: "OFF (FAULT)")));
                                }
                                if (!damperJam && hvacTestRng.NextUnitDouble() < 0.30)
                                {
                                    damperJam = true;
                                    events.Add(ScadaEventEmitter.Turbine.EmitAltTurbHvacDamperTestJammed(
                                        eventId: $"hvac-402-test-{current.TurbineId}-t{input.Tick}",
                                        tick: input.Tick,
                                        targetEntityId: current.TurbineId,
                                        unitId: current.TurbineId,
                                        sensorId: TurbineSensorIds.For(current.TurbineId).DampPos,
                                        controllerModuleId: TurbineControllerIds.For(current.TurbineId).IoNenv,
                                        metadata: BuildWorkOrderMetadata(ev.Metadata, $"Nacelle Intake Damper Position Sensor ({TurbineSensorIds.For(current.TurbineId).DampPos})",
                                            controllerModuleId: TurbineControllerIds.For(current.TurbineId).IoNenv,
                                            sensorId: TurbineSensorIds.For(current.TurbineId).DampPos,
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
                                events.Add(ScadaEventEmitter.Turbine.EmitMsgTurbHvacTestPassed(
                                    eventId: $"hvac-test-ok-{current.TurbineId}-t{input.Tick}",
                                    tick: input.Tick,
                                    targetEntityId: current.TurbineId,
                                    unitId: current.TurbineId,
                                    serviceHours: nextSvc,
                                    marginHours: safeRem,
                                    metadata: BuildWorkOrderMetadata(ev.Metadata, "Field Crew Load Test",
                                        extraKey: "hvacServiceHours", extraValue: $"{nextSvc:F1}")));
                            }
                        }
                    }
                    else if (TryHandlePhase4WorkOrderTemplate(genTpl, ref current, ref internalState, ref tel, weather, ev, input.Tick, currentDay, currentMin, events))
                    {
                        // Handled in CoolingAndBearings partial.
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
                            events.Add(ScadaEventEmitter.Turbine.EmitMsgTurbYawBatteryTestSkipped(
                                eventId: $"yaw-batt-na-{current.TurbineId}-t{input.Tick}",
                                tick: input.Tick,
                                targetEntityId: current.TurbineId,
                                unitId: current.TurbineId,
                                modelId: current.ModelId,
                                metadata: BuildWorkOrderMetadata(ev.Metadata, "Field Crew Load Test")));
                        }
                        else
                        {
                            current = current with
                            {
                                YawBackupBatteryLastTestedDay = currentDay,
                                LastServiceDay = currentDay,
                                LastServiceMinuteOfDay = currentMin
                            };
                            var battMeta = BuildWorkOrderMetadata(ev.Metadata, "Field Crew Load Test",
                                extraKey: "yawBatteryHealthPct", extraValue: $"{internalState.YawBackupBatteryHealthPct:F0}%");
                            string yawBattSensId = TurbineSensorIds.For(current.TurbineId).YawBatt;
                            events.Add(internalState.YawBackupBatteryHealthPct < 70.0
                                ? ScadaEventEmitter.Turbine.EmitAltTurbYawBatteryTestDegraded(
                                    eventId: $"yaw-batt-ok-{current.TurbineId}-t{input.Tick}",
                                    tick: input.Tick,
                                    targetEntityId: current.TurbineId,
                                    unitId: current.TurbineId,
                                    sensorId: yawBattSensId,
                                    socPct: current.YawBackupBatterySocPct,
                                    healthPct: internalState.YawBackupBatteryHealthPct,
                                    controllerModuleId: TurbineControllerIds.For(current.TurbineId).PlcYawn,
                                    metadata: battMeta)
                                : ScadaEventEmitter.Turbine.EmitMsgTurbYawBatteryTestOk(
                                    eventId: $"yaw-batt-ok-{current.TurbineId}-t{input.Tick}",
                                    tick: input.Tick,
                                    targetEntityId: current.TurbineId,
                                    unitId: current.TurbineId,
                                    sensorId: yawBattSensId,
                                    socPct: current.YawBackupBatterySocPct,
                                    healthPct: internalState.YawBackupBatteryHealthPct,
                                    metadata: battMeta));
                        }
                    }
                    else if (string.Equals(yawTpl, "pw-yaw-brake-service", StringComparison.OrdinalIgnoreCase))
                    {
                        bool botchedYawBrake = input.IncomingEvents.Any(e =>
                            string.Equals(e.EventType, "INTERNAL_YAW_BRAKE_BOTCH", StringComparison.Ordinal)
                            && string.Equals(e.TargetEntityId, current.TurbineId, StringComparison.OrdinalIgnoreCase)
                            && (string.IsNullOrWhiteSpace(completedWorkOrderId)
                                || (e.Metadata is not null
                                    && e.Metadata.TryGetValue("workOrderId", out var bwo)
                                    && string.Equals(bwo, completedWorkOrderId, StringComparison.OrdinalIgnoreCase))));
                        tel = tel with
                        {
                            YawBrakePadDepthMm = TurbineSensorDescriptors.YawBrakePadNominalDepthMm,
                            YawBrakeLastServicedDay = currentDay
                        };
                        internalState = internalState with
                        {
                            YawBrakeDragMultiplier = botchedYawBrake ? 2.5 : 1.0
                        };
                        current = current with
                        {
                            YawBrakeDragActive = botchedYawBrake,
                            YawBrakeDepletedLockout = false,
                            OverallHealthPct = Math.Min(100.0, current.OverallHealthPct + 8.0),
                            LastServiceDay = currentDay,
                            LastServiceMinuteOfDay = currentMin,
                            Telemetry = tel
                        };
                        events.Add(ScadaEventEmitter.Turbine.EmitMsgTurbYawBrakeServiceOk(
                            eventId: $"yaw-brake-svc-{current.TurbineId}-t{input.Tick}",
                            tick: input.Tick,
                            targetEntityId: current.TurbineId,
                            unitId: current.TurbineId,
                            sensorId: TurbineSensorIds.For(current.TurbineId).YawBrkDep,
                            nominalDepthMm: TurbineSensorDescriptors.YawBrakePadNominalDepthMm,
                            metadata: BuildWorkOrderMetadata(ev.Metadata, "Field Crew Caliper Service",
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
                        events.Add(ScadaEventEmitter.Turbine.EmitMsgTurbYawMotorReplaced(
                            eventId: $"yaw-motor-repl-{current.TurbineId}-t{input.Tick}",
                            tick: input.Tick,
                            targetEntityId: current.TurbineId,
                            unitId: current.TurbineId,
                            sensorId: TurbineSensorIds.For(current.TurbineId).YawMotTmp,
                            motorTempC: ambientMotorTempC,
                            metadata: BuildWorkOrderMetadata(ev.Metadata, "Field Crew Motor Replacement",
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
                        events.Add(ScadaEventEmitter.Turbine.EmitMsgTurbConverterGlycolServiceOk(
                            eventId: $"conv-glyc-ok-{current.TurbineId}-t{input.Tick}",
                            tick: input.Tick,
                            targetEntityId: current.TurbineId,
                            unitId: current.TurbineId,
                            metadata: BuildWorkOrderMetadata(ev.Metadata, "Field Crew Glycol Service")));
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
                        events.Add(ScadaEventEmitter.Turbine.EmitMsgTurbCoolertopFinWashOk(
                            eventId: $"cool-wash-ok-{current.TurbineId}-t{input.Tick}",
                            tick: input.Tick,
                            targetEntityId: current.TurbineId,
                            unitId: current.TurbineId,
                            metadata: BuildWorkOrderMetadata(ev.Metadata, "Field Crew Radiator Wash")));
                    }
                    else if (string.Equals(cmsTpl, "pw-blade-heater-test", StringComparison.OrdinalIgnoreCase))
                    {
                        bool hasHeaters = capabilities is null || capabilities.HasBladeHeaterSystem;
                        if (!hasHeaters)
                        {
                            events.Add(ScadaEventEmitter.Turbine.EmitMsgTurbBladeHeaterTestSkipped(
                                eventId: $"htr-test-na-{current.TurbineId}-t{input.Tick}",
                                tick: input.Tick,
                                targetEntityId: current.TurbineId,
                                unitId: current.TurbineId,
                                modelId: current.ModelId,
                                metadata: BuildWorkOrderMetadata(ev.Metadata, "Field Crew Load Test")));
                        }
                        else
                        {
                            bool testFailed = current.BladeHeaterFaulted;
                            int daysUnchecked = Math.Max(0, currentDay - current.BladeHeaterLastCheckedDay);
                            if (!testFailed && daysUnchecked > 90 && input.Rng.NextUnitDouble() < 0.30)
                            {
                                testFailed = true;
                                events.Add(ScadaEventEmitter.Turbine.EmitAltTurbBladeHeaterTestFault(
                                    eventId: $"htr-401-test-{current.TurbineId}-t{input.Tick}",
                                    tick: input.Tick,
                                    targetEntityId: current.TurbineId,
                                    unitId: current.TurbineId,
                                    sensorId: TurbineSensorIds.For(current.TurbineId).HeatRly,
                                    controllerModuleId: TurbineControllerIds.For(current.TurbineId).PlcPtch,
                                    metadata: BuildWorkOrderMetadata(ev.Metadata, $"Blade Anti-Ice Heater Status Relay ({TurbineSensorIds.For(current.TurbineId).HeatRly})",
                                        controllerModuleId: TurbineControllerIds.For(current.TurbineId).PlcPtch,
                                        sensorId: TurbineSensorIds.For(current.TurbineId).HeatRly,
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
                                events.Add(ScadaEventEmitter.Turbine.EmitMsgTurbBladeHeaterTestPassed(
                                    eventId: $"htr-test-ok-{current.TurbineId}-t{input.Tick}",
                                    tick: input.Tick,
                                    targetEntityId: current.TurbineId,
                                    unitId: current.TurbineId,
                                    sensorId: TurbineSensorIds.For(current.TurbineId).HtrHrs,
                                    serviceHours: nextSvcHrs,
                                    marginHours: safeRem,
                                    metadata: BuildWorkOrderMetadata(ev.Metadata, "Field Crew Load Test",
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
                        events.Add(ScadaEventEmitter.Turbine.EmitMsgTurbBladeHeaterServiced(
                            eventId: $"htr-svc-done-{current.TurbineId}-t{input.Tick}",
                            tick: input.Tick,
                            targetEntityId: current.TurbineId,
                            unitId: current.TurbineId,
                            sensorId: TurbineSensorIds.For(current.TurbineId).HtrHrs,
                            metadata: BuildWorkOrderMetadata(ev.Metadata, "Field Crew Maintenance")));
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
                        events.Add(ScadaEventEmitter.Turbine.EmitAltTurbEstopReadyForSysArm(
                            eventId: $"estop-ready-arm-{current.TurbineId}-t{input.Tick}",
                            tick: input.Tick,
                            targetEntityId: current.TurbineId,
                            unitId: current.TurbineId,
                            metadata: new Dictionary<string, string>
                            {
                                ["sensorSource"] = "Site Safety & Maintenance Sign-Off Registry"
                            }));
                    }
                }
            }
        }

        return RestoreCatastropheFaultedNacelleControllers(current, input.Tick);
    }
}
