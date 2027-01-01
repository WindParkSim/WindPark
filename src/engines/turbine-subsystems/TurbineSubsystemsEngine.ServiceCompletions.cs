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
        List<OtControllerRuntimeState> ctrlStates,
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
                ev.Metadata.TryGetValue("workOrderId", out string? completedWorkOrderId);
                if (TryHandleTurbineControllerServiceCompletion(ref current, ev, input.Tick, ctrlStates))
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
                            Metadata: OtMetadata.ForSensor(TurbineSensorIds.For(current.TurbineId).LpsCnt, TurbineControllerIds.For(current.TurbineId).RtuCms, turbineArchetype: current.Archetype)));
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
                        events.Add(new EventEnvelope(
                            EventId: $"gear-flush-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "GEARBOX_OIL_FLUSH_COMPLETED",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "GEAR-105",
                            Summary: $"Gearbox kidney-loop oil flush and filtration complete. {TurbineSensorIds.For(current.TurbineId).OilDebris} cleared to nominal.",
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
                                var hvacTestRng = input.Rng.DeriveSubstream($"{current.TurbineId}-hvac-test");
                                if (coolType == NacelleCoolingType.ACTIVE_HVAC_CHILLER && !chillerFault && hvacTestRng.NextUnitDouble() < 0.30)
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
                                        Metadata: BuildWorkOrderMetadata(ev.Metadata, $"Nacelle HVAC Chiller Status Contact ({TurbineSensorIds.For(current.TurbineId).HvacRun})",
                                            controllerModuleId: TurbineControllerIds.For(current.TurbineId).IoNenv,
                                            sensorId: TurbineSensorIds.For(current.TurbineId).HvacRun,
                                            readingDisplay: "OFF (FAULT)")));
                                }
                                if (!damperJam && hvacTestRng.NextUnitDouble() < 0.30)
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
                                        Metadata: BuildWorkOrderMetadata(ev.Metadata, $"Nacelle Intake Damper Position Sensor ({TurbineSensorIds.For(current.TurbineId).DampPos})",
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
                                Summary: $"Yaw storm backup battery load test complete ({TurbineSensorIds.For(current.TurbineId).YawBatt}; SoC {current.YawBackupBatterySocPct:F0} %, cell health {internalState.YawBackupBatteryHealthPct:F0} %; 90-day test window reset).",
                                Metadata: BuildWorkOrderMetadata(ev.Metadata, "Field Crew Load Test",
                                    extraKey: "yawBatteryHealthPct", extraValue: $"{internalState.YawBackupBatteryHealthPct:F0}%")));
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
                        events.Add(new EventEnvelope(
                            EventId: $"yaw-brake-svc-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "YAW_BRAKE_SERVICE_COMPLETED",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "YAW-106",
                            Summary: $"Yaw brake and caliper service complete ({TurbineSensorIds.For(current.TurbineId).YawBrkDep} restored to {TurbineSensorDescriptors.YawBrakePadNominalDepthMm:F1} mm; caliper drag cleared; 180-day maintenance window reset).",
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
                            Summary: $"Yaw drive motor replaced ({TurbineSensorIds.For(current.TurbineId).YawMotTmp} reset to {ambientMotorTempC:F1} Â°C; thermal and motor fault lockouts cleared).",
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
                                    Metadata: BuildWorkOrderMetadata(ev.Metadata, $"Blade Anti-Ice Heater Status Relay ({TurbineSensorIds.For(current.TurbineId).HeatRly})",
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
                                events.Add(new EventEnvelope(
                                    EventId: $"htr-test-ok-{current.TurbineId}-t{input.Tick}",
                                    Tick: input.Tick,
                                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                                    TargetEntityId: current.TurbineId,
                                    EventType: "BLADE_HEATER_TEST_COMPLETED",
                                    Severity: AlarmSeverity.INFO,
                                    Visibility: EventVisibility.PLAYER_SCADA,
                                    AlarmCode: "HTR-105",
                                    Summary: $"Electro-thermal blade heater load test passed ({TurbineSensorIds.For(current.TurbineId).HtrHrs}; {nextSvcHrs:F1}/720 hr since service, {safeRem:F1} hr margin; 90-day test window reset).",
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
                            Summary: $"Blade heater element and contactor service complete. {TurbineSensorIds.For(current.TurbineId).HtrHrs} service timer reset and HTR-401 fault cleared.",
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

        return RestoreCatastropheFaultedNacelleControllers(current, input.Tick);
    }
}
