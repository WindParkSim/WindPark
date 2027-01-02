using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.TurbineSubsystems;

public sealed partial class TurbineSubsystemsEngine
{
    private static TurbineUnitState ApplyDirectLightningStrike(
        TurbineUnitState current,
        ref TurbineInternalState internalState,
        long tick,
        ISeededRng rng,
        List<EventEnvelope> events)
    {
        var tel = current.SafeTelemetry;
        int nextStrikes = tel.LightningStrikeCount + 1;
        double lightningMitigation = current.HasRetrofit("LIGHTNING_BRUSH_KIT") ? 0.50 : 1.0;
        double integrityLoss = Math.Round((14.0 + (rng.NextUnitDouble() * 8.0)) * lightningMitigation, 1);
        double nextIntegrity = Math.Round(Math.Clamp(internalState.LpsReceptorIntegrityPct - integrityLoss, 0.0, 100.0), 1);
        internalState = internalState with { LpsReceptorIntegrityPct = nextIntegrity };

        if (nextIntegrity >= 55.0)
        {
            // Intact LPS shunts lightning surge cleanly to earth!
            tel = tel with { LightningStrikeCount = nextStrikes };
            events.Add(ScadaEventEmitter.Turbine.EmitAltTurbLightningStrikeShunted(
                eventId: $"lps-101-{current.TurbineId}-t{tick}",
                tick: tick,
                targetEntityId: current.TurbineId,
                unitId: current.TurbineId,
                strikeCount: nextStrikes,
                sensorId: TurbineSensorIds.For(current.TurbineId).LpsCnt,
                controllerModuleId: TurbineControllerIds.For(current.TurbineId).RtuCms,
                readingValue: nextStrikes,
                metadata: OtMetadata.ForSensor(TurbineSensorIds.For(current.TurbineId).LpsCnt, TurbineControllerIds.For(current.TurbineId).RtuCms, turbineArchetype: current.Archetype, extra: [new("strikeCount", nextStrikes.ToString())])));
            return current with
            {
                Telemetry = tel
            };
        }

        if (nextIntegrity >= 25.0)
        {
            // Degraded LPS: partial surge leakage trips converter/ground-fault relay!
            tel = tel with
            {
                LightningStrikeCount = nextStrikes,
                LpsIntact = false
            };
            events.Add(ScadaEventEmitter.Turbine.EmitAltTurbLightningSurgeTrip(
                eventId: $"lps-201-{current.TurbineId}-t{tick}",
                tick: tick,
                targetEntityId: current.TurbineId,
                unitId: current.TurbineId,
                strikeCount: nextStrikes,
                sensorId: TurbineSensorIds.For(current.TurbineId).LpsCnt,
                controllerModuleId: TurbineControllerIds.For(current.TurbineId).RtuCms,
                readingValue: nextStrikes,
                metadata: OtMetadata.ForSensor(TurbineSensorIds.For(current.TurbineId).LpsCnt, TurbineControllerIds.For(current.TurbineId).RtuCms, turbineArchetype: current.Archetype, readingDisplay: $"Strike #{nextStrikes}", extra: [new("strikeCount", nextStrikes.ToString())])));
            return current with
            {
                GroundFaultAlarm = true,
                BreakerClosed = false,
                OperationalState = TurbineOperationalState.FAULT_TRIP,
                ActivePowerMw = 0.0,
                OverallHealthPct = Math.Max(15.0, Math.Round(current.OverallHealthPct - 6.0, 2)),
                Telemetry = tel
            };
        }

        // Compromised LPS (< 25%): shattered blade tip composite + severe surge trip + 20% blade/nacelle fire chance!
        bool fireIgnited = rng.NextUnitDouble() < 0.20;
        internalState = internalState with { SubsurfaceDelaminationLatent = true };
        tel = tel with
        {
            LightningStrikeCount = nextStrikes,
            LpsIntact = false,
            LeadingEdgeErosionPct = Math.Clamp(Math.Round(tel.LeadingEdgeErosionPct + 25.0, 2), 0.0, 100.0),
            SmokeDetected = fireIgnited || tel.SmokeDetected
        };
        string lpsSensId = fireIgnited ? TurbineSensorIds.For(current.TurbineId).SmokeOpt : TurbineSensorIds.For(current.TurbineId).LpsCnt;
        string lpsCtrlId = fireIgnited ? TurbineControllerIds.For(current.TurbineId).PlcYawn : TurbineControllerIds.For(current.TurbineId).RtuCms;
        var lpsMeta = OtMetadata.ForSensor(lpsSensId, lpsCtrlId, turbineArchetype: current.Archetype, readingDisplay: fireIgnited ? "SMOKE / FLAME ALARM" : $"Strike #{nextStrikes}", extra: [new("strikeCount", nextStrikes.ToString())]);
        events.Add(fireIgnited
            ? ScadaEventEmitter.Turbine.EmitAltTurbNacelleFire(
                eventId: $"lps-401-{current.TurbineId}-t{tick}",
                tick: tick,
                targetEntityId: current.TurbineId,
                unitId: current.TurbineId,
                sensorId: lpsSensId,
                controllerModuleId: lpsCtrlId,
                eventTypeOverride: "TURBINE_LIGHTNING_BLADE_DAMAGE",
                metadata: lpsMeta)
            : ScadaEventEmitter.Turbine.EmitAltTurbLightningBladeDamage(
                eventId: $"lps-401-{current.TurbineId}-t{tick}",
                tick: tick,
                targetEntityId: current.TurbineId,
                unitId: current.TurbineId,
                strikeCount: nextStrikes,
                sensorId: lpsSensId,
                controllerModuleId: lpsCtrlId,
                readingValue: nextStrikes,
                metadata: lpsMeta));
        return current with
        {
            GroundFaultAlarm = true,
            BreakerClosed = false,
            OperationalState = TurbineOperationalState.FAULT_TRIP,
            ActivePowerMw = 0.0,
            NacelleFireActive = fireIgnited || current.NacelleFireActive,
            OverallHealthPct = Math.Max(10.0, Math.Round(current.OverallHealthPct - 24.0, 2)),
            Telemetry = tel
        };
    }

    private static TurbineUnitState AbortInProgressTurbineActuators(
        TurbineUnitState unit,
        long tick,
        List<EventEnvelope> events,
        string abortReasonKey,
        string reason)
    {
        string scope = unit.TurbineId.ToUpperInvariant();
        bool abortedAny = false;

        if (unit.TransitionPhase is TurbineTransitionPhase.SPINNING_DOWN_PITCH
            or TurbineTransitionPhase.SPINNING_DOWN_BREAKER
            or TurbineTransitionPhase.SPINNING_DOWN_BRAKE)
        {
            events.Add(ActionButtonCatalog.CreateReceiptEvent(
                tick, EngineId.TURBINE_SUBSYSTEMS, "ACTION_BTN:TURBINE:SPIN_DOWN_PARK",
                CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, ActionButtonKind.STATEFUL,
                unit.TurbineId, $"{scope}:RUN_STATE", ActuatorProgressState.REJECTED, reason));
            abortedAny = true;
        }
        else if (unit.TransitionPhase is TurbineTransitionPhase.STARTING_YAW_ALIGNMENT
            or TurbineTransitionPhase.STARTING_BRAKE_RELEASE
            or TurbineTransitionPhase.STARTING_GRID_SYNC)
        {
            events.Add(ActionButtonCatalog.CreateReceiptEvent(
                tick, EngineId.TURBINE_SUBSYSTEMS, "ACTION_BTN:TURBINE:SPIN_UP_RUN",
                CommandType.COMMAND_TURBINE_RESTART, ActionButtonKind.STATEFUL,
                unit.TurbineId, $"{scope}:RUN_STATE", ActuatorProgressState.REJECTED, reason));
            abortedAny = true;
        }
        else if (unit.TransitionPhase == TurbineTransitionPhase.EMERGENCY_SYS_ARMING)
        {
            events.Add(ActionButtonCatalog.CreateReceiptEvent(
                tick, EngineId.TURBINE_SUBSYSTEMS, "ACTION_BTN:TURBINE:UNIT_SYS_ARM",
                CommandType.ARM_TURBINE_EMERGENCY, ActionButtonKind.SYS_ARM_RED,
                unit.TurbineId, $"{scope}:EMERGENCY", ActuatorProgressState.REJECTED, reason));
            abortedAny = true;
        }

        if (unit.TargetDerateCapPct.HasValue)
        {
            int pct = (int)Math.Round(unit.TargetDerateCapPct.Value);
            events.Add(ActionButtonCatalog.CreateReceiptEvent(
                tick, EngineId.TURBINE_SUBSYSTEMS, $"ACTION_BTN:TURBINE:DERATE:{pct}",
                CommandType.SET_TURBINE_DERATE_CAP, ActionButtonKind.STATEFUL,
                unit.TurbineId, $"{scope}:DERATE", ActuatorProgressState.REJECTED, reason));
            abortedAny = true;
        }

        if (unit.TargetPitchAlgorithm.HasValue && unit.PitchAlgorithmTransitionTicks > 0)
        {
            events.Add(ActionButtonCatalog.CreateReceiptEvent(
                tick, EngineId.TURBINE_SUBSYSTEMS, $"ACTION_BTN:TURBINE:PITCH:{unit.TargetPitchAlgorithm.Value}",
                CommandType.SET_TURBINE_PITCH_ALGORITHM, ActionButtonKind.STATEFUL,
                unit.TurbineId, $"{scope}:PITCH", ActuatorProgressState.REJECTED, reason));
            abortedAny = true;
        }

        if (unit.TargetWakeSteeringOffsetDeg.HasValue)
        {
            int deg = (int)Math.Round(unit.TargetWakeSteeringOffsetDeg.Value);
            events.Add(ActionButtonCatalog.CreateReceiptEvent(
                tick, EngineId.TURBINE_SUBSYSTEMS, $"ACTION_BTN:TURBINE:WAKE_STEER:{deg}",
                CommandType.SET_WAKE_STEERING_OFFSET, ActionButtonKind.STATEFUL,
                unit.TurbineId, $"{scope}:WAKE_STEER", ActuatorProgressState.REJECTED, reason));
            abortedAny = true;
        }

        if (unit.IsYawUntwistSequenceActive)
        {
            events.Add(ActionButtonCatalog.CreateReceiptEvent(
                tick, EngineId.TURBINE_SUBSYSTEMS, "ACTION_BTN:TURBINE:YAW_UNTWIST",
                CommandType.COMMAND_YAW_UNTWIST, ActionButtonKind.ONE_SHOT,
                unit.TurbineId, $"{scope}:YAW_UNTWIST", ActuatorProgressState.REJECTED, reason));
            abortedAny = true;
        }

        if (!abortedAny)
        {
            return unit;
        }

        events.Add(ScadaEventEmitter.Turbine.EmitAltTurbActuatorAbortedPlcOffline(
            eventId: $"plc-abort-{unit.TurbineId}-t{tick}",
            tick: tick,
            targetEntityId: unit.TurbineId,
            unitId: unit.TurbineId,
            abortReasonKey: abortReasonKey,
            controllerModuleId: TurbineControllerIds.For(unit.TurbineId).PlcConv,
            metadata: new Dictionary<string, string>
            {
                ["controllerModuleId"] = TurbineControllerIds.For(unit.TurbineId).PlcConv,
                ["sensorSource"] = $"Turbine {unit.TurbineId} Local PLC Controller"
            }));

        return unit with
        {
            TransitionPhase = TurbineTransitionPhase.NONE,
            TransitionTicksRemaining = 0,
            TransitionTotalTicks = 0,
            TargetDerateCapPct = null,
            TargetPitchAlgorithm = null,
            PitchAlgorithmTransitionTicks = 0,
            TargetWakeSteeringOffsetDeg = null,
            YawUntwistAfterSpinDown = false
        };
    }

    private static (double PowerFactor, double WearFactor, double PitchBiasDeg) EvaluatePitchAlgorithmModifiers(
        PitchFeatherAlgorithm algorithm,
        double localWindMps,
        double wakeDeficitRatio,
        WindExposureTier exposure) => algorithm switch
    {
        PitchFeatherAlgorithm.WAKE_SHADOW_RECOVERY => wakeDeficitRatio >= 0.04
            ? (1.13, 0.94, -0.6)  // Strong recovery in turbulent wake shadow
            : (0.95, 0.96, 0.4),  // Slightly suboptimal in unobstructed leading-edge air

        PitchFeatherAlgorithm.LEADING_LOW_WIND_BOOST => exposure == WindExposureTier.LEADING_EDGE && localWindMps < 9.5
            ? (1.15, 1.04, -1.0)  // Fine-pitch high-lift capture in calm leading-edge air
            : (localWindMps >= 11.5 ? (1.00, 1.22, -0.8) : (1.05, 1.06, -0.5)),

        PitchFeatherAlgorithm.HIGH_WIND_LOAD_SHED => localWindMps >= 12.5
            ? (0.98, 0.72, 4.2)   // Major wear reduction under high winds
            : (0.93, 0.85, 2.0),  // Slight yield trade-off in calm/moderate air

        PitchFeatherAlgorithm.AGGRESSIVE_MAX_OUTPUT => (1.12, 1.42, -1.2),

        PitchFeatherAlgorithm.CONSERVATIVE_LOW_WEAR => (0.74, 0.65, 6.5),

        _ => (1.00, 1.00, 0.0)    // BALANCED_NOMINAL
    };

    private static void EmitLotoBlockedAdvisory(List<EventEnvelope> events, TurbineUnitState unit, long tick)
    {
        events.Add(ScadaEventEmitter.Turbine.EmitAltTurbLotoCmdBlocked(
            eventId: $"loto-203-{unit.TurbineId}-t{tick}",
            tick: tick,
            targetEntityId: unit.TurbineId,
            unitId: unit.TurbineId,
            metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = $"Safety Interlock & LOTO Panel ({unit.TurbineId})"
            }));
    }

    private static void EmitLockoutBlockedAdvisory(List<EventEnvelope> events, TurbineUnitState unit, long tick)
    {
        string pendingKey = (!unit.EmergencyInspectionCompleted, !unit.EmergencyRepairCompleted) switch
        {
            (true, true) => "estop_pending.both",
            (true, false) => "estop_pending.inspection",
            (false, true) => "estop_pending.repair",
            _ => "estop_pending.hazard_clear"
        };

        events.Add(ScadaEventEmitter.Turbine.EmitAltTurbEstopLockoutCmdBlocked(
            eventId: $"lock-201-{unit.TurbineId}-t{tick}",
            tick: tick,
            targetEntityId: unit.TurbineId,
            unitId: unit.TurbineId,
            pendingKey: pendingKey,
            metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = $"Safety Interlock & Lockout PLC ({unit.TurbineId})"
            }));
    }

    private static TurbineUnitState EvaluateRoutineCompliance(
        TurbineUnitState turbine,
        WeatherSiteState weather,
        long tick,
        ISeededRng rng,
        List<EventEnvelope> events)
    {
        int currentDay = Math.Max(1, weather.DayNumber);
        var current = turbine;

        // 1. Raise SCADA informational alert once turbine reaches its 30-day routine compliance due date.
        if (currentDay >= current.NextComplianceDueDay && current.ComplianceRequestRaisedDay is null)
        {
            double roll = rng.NextUnitDouble();
            RoutineInspectionKind kind = roll switch
            {
                < 0.34 => RoutineInspectionKind.COMPLIANCE_INSPECTION,
                < 0.67 => RoutineInspectionKind.SAFETY_INSPECTION,
                _ => RoutineInspectionKind.GROUNDS_INSPECTION
            };

            string inspKindKey = kind switch
            {
                RoutineInspectionKind.SAFETY_INSPECTION => "insp_kind.safety",
                RoutineInspectionKind.GROUNDS_INSPECTION => "insp_kind.grounds",
                _ => "insp_kind.compliance"
            };

            current = current with
            {
                ComplianceRequestRaisedDay = currentDay,
                PendingComplianceKind = kind
            };

            events.Add(ScadaEventEmitter.Turbine.EmitAltTurbRoutineMaintenanceDue(
                eventId: $"maint-101-{current.TurbineId}-d{currentDay}-t{tick}",
                tick: tick,
                targetEntityId: current.TurbineId,
                unitId: current.TurbineId,
                inspKindKey: inspKindKey,
                graceDays: ComplianceGraceDays,
                metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = "Site Compliance & Routine Maintenance Scheduler",
                    ["inspectionKind"] = kind.ToString(),
                    ["graceDeadlineDay"] = (currentDay + ComplianceGraceDays).ToString()
                }));
        }

        // 2. Track whether the turbine is actively operated while a routine compliance inspection is required.
        //    If parked before due and kept out of service until inspected, OperatedWithoutCompliance remains false (no fine!).
        if (current.ComplianceRequestRaisedDay is not null)
        {
            bool activelyOperating = !current.ParkedByOperator
                && !current.LotoLocked
                && current.OperationalState is TurbineOperationalState.NOMINAL
                    or TurbineOperationalState.POWER_MAX
                    or TurbineOperationalState.DERATED
                    or TurbineOperationalState.CURTAILMENT
                && current.ActivePowerMw > 0.05;

            if (activelyOperating && !current.OperatedWithoutCompliance)
            {
                current = current with { OperatedWithoutCompliance = true };
            }

            // 3. After 7 overdue days, levy a regulatory compliance fine ONLY if the unit was operated without inspection.
            if (currentDay >= current.ComplianceRequestRaisedDay.Value + ComplianceGraceDays
                && current.OperatedWithoutCompliance
                && !current.ComplianceFineLeviedForCycle)
            {
                current = current with { ComplianceFineLeviedForCycle = true };
                events.Add(ScadaEventEmitter.Turbine.EmitAltTurbComplianceFineLevied(
                    eventId: $"maint-205-{current.TurbineId}-d{currentDay}-t{tick}",
                    tick: tick,
                    targetEntityId: current.TurbineId,
                    unitId: current.TurbineId,
                    fineUsd: ComplianceFineUsd,
                    metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Regulatory Compliance Audit Monitor",
                        ["costUsd"] = ComplianceFineUsd.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        ["fineUsd"] = ComplianceFineUsd.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    }));
            }
        }

        return current;
    }

    private static TurbineUnitState EvaluateTurbineSensorHealth(
        TurbineUnitState turbine,
        TurbineWindSample localWind,
        WeatherSiteState weather,
        EngineTickInput input,
        ISeededRng rng,
        List<EventEnvelope> events,
        (HashSet<string> RebootSensorIds, Dictionary<string, (SensorServiceAction Action, SensorServiceType TeamType)> CompletedSensorWork, Dictionary<string, string> DebugSensorActions) sensorTickActions,
        TurbineModelCapabilities? capabilities = null)
    {
        int currentDay = Math.Max(1, weather.DayNumber);
        int stepMinutes = Math.Max(1, input.SimulatedMinutesPerTick);

        var sensors = SensorCatalog.EnsureAllTurbineSensors(
            turbine.Sensors,
            turbine.TurbineId,
            turbine.Archetype,
            currentDay,
            capabilities);

        var (rebootSensorIds, completedSensorWork, debugSensorActions) = sensorTickActions;

        double windFactor = 0.8 + Math.Clamp(localWind.EffectiveWindSpeedMps / 12.0, 0.2, 2.2);
        double exposureFactor = turbine.WindExposureTier switch
        {
            WindExposureTier.LEADING_EDGE => 1.25,
            WindExposureTier.MID_ARRAY => 1.0,
            _ => 0.90
        };

        for (int i = 0; i < sensors.Count; i++)
        {
            var rec = sensors[i];
            if (debugSensorActions.TryGetValue(rec.SensorId, out string? dbgAction))
            {
                sensors[i] = SensorCatalog.ApplyDebugSensorAction(
                    rec, dbgAction, EngineId.TURBINE_SUBSYSTEMS, input.Tick, currentDay, events);
                continue;
            }

            double stress = rec.HighMechanicalStrain
                ? windFactor * exposureFactor * (1.0 + (localWind.LocalTurbulenceRatio * 1.4))
                : 1.0;

            if (turbine.NacelleFireActive)
            {
                stress *= 3.0;
            }

            bool hasWork = completedSensorWork.TryGetValue(rec.SensorId, out var workInfo);
            sensors[i] = SensorCatalog.AdvanceSensor(
                rec,
                EngineId.TURBINE_SUBSYSTEMS,
                input.Tick,
                currentDay,
                stepMinutes,
                stress,
                rebootRequested: rebootSensorIds.Contains(rec.SensorId),
                servicedCompleted: hasWork,
                glitchRoll01: rng.NextUnitDouble(),
                events,
                completedAction: hasWork ? workInfo.Action : SensorServiceAction.SERVICED,
                completedTeamType: hasWork ? workInfo.TeamType : SensorServiceType.PLANT_CREW);
        }

        return turbine with { Sensors = sensors };
    }

    internal static (int SpinDownTicks, int SpinUpTicks) ResolveNominalInertiaTicks(
        TurbineUnitState turbine,
        IReadOnlyDictionary<string, TurbineModelPreset>? models)
    {
        if (models is not null && models.TryGetValue(turbine.ModelId, out var preset))
        {
            return (preset.EffectiveNominalSpinDownTicks, preset.EffectiveNominalSpinUpTicks);
        }

        int down = TurbineModelPreset.ComputeFallbackNominalSpinDownTicks(
            turbine.RotorDiameterM,
            turbine.RatedPowerMw,
            turbine.Archetype);
        int up = TurbineModelPreset.ComputeFallbackNominalSpinUpTicks(down);
        return (down, up);
    }

    internal static double ComputeRatedRotorRpm(DrivetrainArchetype archetype) =>
        TurbineRotorPhysics.ComputeFallback(
            archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS ? 158.0 : 127.0,
            archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS ? 6.1 : 3.0,
            archetype).RatedRotorRpm;

    internal static double ComputeRatedRotorRpm(
        TurbineUnitState turbine,
        IReadOnlyDictionary<string, TurbineModelPreset>? models) =>
        TurbineRotorDynamics.ResolvePhysics(turbine, models).RatedRotorRpm;

    public static (int BrakeReleaseTicks, int SyncTicks) ComputeSpinUpStageTicks(int nominalSpinUpTicks) =>
        ComputeSpinUpStageTicks(nominalSpinUpTicks, localWindMps: 9.0, airDensityKgM3: 1.225, bladeIcePct: 0.0, yawErrorDeg: 0.0, archetype: DrivetrainArchetype.GEARED_DFIG);

    public static (int BrakeReleaseTicks, int SyncTicks) ComputeSpinUpStageTicks(
        int nominalSpinUpTicks,
        double localWindMps,
        double airDensityKgM3,
        double bladeIcePct,
        double yawErrorDeg,
        DrivetrainArchetype archetype)
    {
        double densityRatio = Math.Clamp(airDensityKgM3 / 1.225, 0.72, 1.25);
        double icingInertia = 1.0 + (Math.Clamp(bladeIcePct, 0.0, 100.0) / 100.0 * 0.35);
        double yawCos = Math.Max(0.25, Math.Abs(Math.Cos(yawErrorDeg * Math.PI / 180.0)));
        double effWind = localWindMps * yawCos;
        double windAccelScale = Math.Clamp((effWind - 3.5) / 10.0, -0.25, 0.45);
        double ddInertia = archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS ? 1.12 : 1.0;

        // Higher wind & denser air shorten un-feathering spin-up; icing, yaw misalignment & direct-drive inertia lengthen it.
        double scale = Math.Clamp((1.0 - (0.35 * windAccelScale)) * icingInertia * ddInertia / Math.Sqrt(densityRatio), 0.72, 1.55);
        int clamped = Math.Clamp((int)Math.Round(nominalSpinUpTicks * scale), 2, 16);
        int releaseTicks = clamped >= 6 ? 2 : 1;
        int syncTicks = Math.Max(1, clamped - releaseTicks);
        return (releaseTicks, syncTicks);
    }

    public static (double NextPitchDeg, double NextRpm, double NextActiveMw) ComputeAerodynamicFeatherStep(
        TurbineUnitState turbine,
        double localWindMps,
        double airDensityKgM3,
        int totalPitchTicks,
        int remainingTicksAfterStep,
        bool isEmergencyBraking,
        bool breakerClosedAndHealthy,
        IReadOnlyDictionary<string, TurbineModelPreset>? models = null)
    {
        var tel = turbine.SafeTelemetry;
        TurbineModelPreset? preset = null;
        if (models is not null)
        {
            models.TryGetValue(turbine.ModelId, out preset);
        }

        // Preserve already-feathered blades (never clamp 88° down to 76°!).
        if (tel.RotorRpm <= 0.15 && tel.PitchAngleDeg >= 85.0)
        {
            return (88.0, 0.0, 0.0);
        }

        var step = TurbineRotorDynamics.StepRotorTick(new RotorStepInput(
            Preset: preset,
            Archetype: turbine.Archetype,
            RotorDiameterM: turbine.RotorDiameterM,
            RatedPowerMw: turbine.RatedPowerMw,
            CurrentRpm: tel.RotorRpm,
            CurrentPitchDeg: tel.PitchAngleDeg,
            CurrentBrakeDiscTempC: tel.BrakeDiscTempC,
            CurrentBrakePadWearPct: tel.BrakePadWearPct,
            WindSpeedMps: localWindMps,
            AirDensityKgM3: airDensityKgM3,
            AmbientTempC: 18.0,
            YawErrorDeg: tel.YawErrorDeg,
            BladeIcePct: turbine.BladeIceAccumulationPct,
            LeadingEdgeErosionPct: tel.LeadingEdgeErosionPct,
            PitchReservePct: tel.PitchReservePct,
            PitchBearingWearPct: 10.0,
            DerateFactor: turbine.DerateCapPct / 100.0,
            AlgoPitchBiasDeg: 0.0,
            HwrtPitchExtraDeg: 0.0,
            BreakerClosed: breakerClosedAndHealthy && turbine.BreakerClosed,
            HoldingBrakeEngaged: isEmergencyBraking && tel.HoldingBrakeEngaged,
            Mode: isEmergencyBraking ? RotorOperatingMode.EmergencyStop : RotorOperatingMode.NormalSpinDown,
            StepMinutes: 1));
        return (step.NextPitchDeg, step.NextRpm, breakerClosedAndHealthy ? step.NextActiveMw : 0.0);
    }

    internal static int ComputeSpinDownBrakeTicks(
        TurbineUnitState turbine,
        int nominalSpinDownTicks,
        bool isEmergencyBraking,
        IReadOnlyDictionary<string, TurbineModelPreset>? models = null,
        double localWindMps = 10.0,
        double airDensityKgM3 = 1.225,
        int stepMinutes = 1)
    {
        var tel = turbine.SafeTelemetry;
        if (tel.RotorRpm <= 0.15)
        {
            return 1;
        }
        var (_, brakeTicks) = TurbineRotorDynamics.EstimateSpinDownTicks(turbine, models, localWindMps, airDensityKgM3, isEmergencyBraking, stepMinutes);
        return Math.Max(1, brakeTicks);
    }

    public static (int PitchTicks, int BrakeTicks) ComputeSpinDownStageTicks(
        TurbineUnitState turbine,
        double localWindMps,
        int nominalSpinDownTicks,
        bool isEmergencyBraking,
        double airDensityKgM3 = 1.225,
        IReadOnlyDictionary<string, TurbineModelPreset>? models = null,
        int stepMinutes = 1)
    {
        var tel = turbine.SafeTelemetry;
        if (tel.RotorRpm <= 0.15 && tel.PitchAngleDeg >= 85.0)
        {
            // Already parked & feathered: immediate 1-tick brake latch, zero un-feathering.
            return (0, 1);
        }
        return TurbineRotorDynamics.EstimateSpinDownTicks(turbine, models, localWindMps, airDensityKgM3, isEmergencyBraking, stepMinutes);
    }

    private static TurbineComponentTelemetry UpdateCoastingOrStoppedTelemetry(
        TurbineComponentTelemetry tel,
        WeatherSiteState weather,
        bool holdingBrake,
        bool fireActive,
        int nominalSpinDownTicks,
        double ratedRpm,
        bool isDirectDrive,
        TurbineUnitState? turbine = null,
        TurbineModelPreset? preset = null,
        double localWindMps = 0.0,
        int stepMinutes = 1,
        bool highWindProtectiveFeather = false)
    {
        if (turbine is not null && !fireActive && !holdingBrake && (tel.RotorRpm > 0.05 || localWindMps >= 1.8))
        {
            bool useProtectiveCutOut = highWindProtectiveFeather && tel.PitchAngleDeg < 60.0;
            var step = TurbineRotorDynamics.StepRotorTick(new RotorStepInput(
                Preset: preset,
                Archetype: turbine.Archetype,
                RotorDiameterM: turbine.RotorDiameterM,
                RatedPowerMw: turbine.RatedPowerMw,
                CurrentRpm: tel.RotorRpm,
                CurrentPitchDeg: tel.PitchAngleDeg,
                CurrentBrakeDiscTempC: tel.BrakeDiscTempC,
                CurrentBrakePadWearPct: tel.BrakePadWearPct,
                WindSpeedMps: localWindMps,
                AirDensityKgM3: weather.AirDensityKgM3,
                AmbientTempC: weather.AmbientTempC,
                YawErrorDeg: tel.YawErrorDeg,
                BladeIcePct: turbine.BladeIceAccumulationPct,
                LeadingEdgeErosionPct: tel.LeadingEdgeErosionPct,
                PitchReservePct: tel.PitchReservePct,
                PitchBearingWearPct: 10.0,
                DerateFactor: 0.0,
                AlgoPitchBiasDeg: 0.0,
                HwrtPitchExtraDeg: 0.0,
                BreakerClosed: useProtectiveCutOut && turbine.BreakerClosed && tel.PitchAngleDeg < 52.0,
                HoldingBrakeEngaged: false,
                Mode: useProtectiveCutOut ? RotorOperatingMode.ProtectiveCutOut : RotorOperatingMode.FreewheelIdle,
                StepMinutes: stepMinutes));

            var rp = TurbineRotorDynamics.ResolvePhysics(preset, turbine.RotorDiameterM, turbine.RatedPowerMw, turbine.Archetype);
            var stoppedBase = UpdateStoppedTelemetry(tel, weather, holdingBrake: false, fireActive: false, stepMinutes: stepMinutes);
            var coasted = stoppedBase with
            {
                RotorRpm = step.NextRpm,
                GeneratorRpm = step.NextGeneratorRpm,
                PitchAngleDeg = step.NextPitchDeg,
                BrakeDiscTempC = step.NextBrakeDiscTempC,
                BrakePadWearPct = step.NextBrakePadWearPct,
                HoldingBrakeEngaged = false
            };
            return TurbineRotorDynamics.ApplyPhysicalTransitionBounds(tel, coasted, rp, isEmergency: useProtectiveCutOut, stepMinutes: stepMinutes);
        }

        var stopped = UpdateStoppedTelemetry(tel, weather, holdingBrake, fireActive, stepMinutes);
        if (fireActive || holdingBrake || tel.RotorRpm <= 0.15)
        {
            return stopped;
        }

        double coastStep = Math.Max(0.45, ratedRpm / Math.Max(2.0, nominalSpinDownTicks * 0.85));
        double nextRpm = tel.RotorRpm <= coastStep + 0.15
            ? 0.0
            : Math.Round(tel.RotorRpm - coastStep, 2);
        if (nextRpm <= 0.05)
        {
            return stopped;
        }

        double nextPitch = Math.Round(Math.Min(88.0, Math.Max(tel.PitchAngleDeg + 14.0, 74.0)), 1);
        double nextGenRpm = Math.Round(isDirectDrive ? nextRpm : nextRpm * 65.0, 0);
        return stopped with
        {
            RotorRpm = nextRpm,
            GeneratorRpm = nextGenRpm,
            PitchAngleDeg = nextPitch
        };
    }

    /// <summary>
    /// Preserves frozen mechanical telemetry (RPM, pitch, yaw, rotor hub azimuth) during a nacelle fire
    /// or catastrophic mechanical failure while nacelle Tier-3 controllers report COMMS_LOSS (BL-182).
    /// Thermal channels continue cooling cleanly after fire suppression so post-quench invariants hold.
    /// </summary>
    private static TurbineComponentTelemetry FreezeCatastrophicTelemetry(
        TurbineComponentTelemetry tel,
        WeatherSiteState weather,
        bool fireActive,
        int stepMinutes = 1)
    {
        var cooled = UpdateStoppedTelemetry(tel, weather, holdingBrake: true, fireActive: fireActive, stepMinutes: stepMinutes);
        return cooled with
        {
            RotorRpm = tel.RotorRpm,
            GeneratorRpm = tel.GeneratorRpm,
            PitchAngleDeg = tel.PitchAngleDeg,
            YawAngleDeg = tel.YawAngleDeg,
            YawErrorDeg = tel.YawErrorDeg,
            RotorHubAzimuthDeg = tel.RotorHubAzimuthDeg
        };
    }

    private static TurbineComponentTelemetry UpdateStoppedTelemetry(
        TurbineComponentTelemetry tel,
        WeatherSiteState weather,
        bool holdingBrake,
        bool fireActive,
        int stepMinutes = 1)
    {
        double coolAlpha = Math.Clamp(1.0 - Math.Pow(1.0 - 0.08, Math.Max(1, stepMinutes)), 0.08, 0.75);
        double ambBase = weather.AmbientTempC + 4.0;
        double CoolTemp(double prevC, double targetOffsetC = 0.0)
        {
            double target = ambBase + targetOffsetC;
            return prevC <= target
                ? Math.Round(prevC, 1)
                : Math.Round(prevC - ((prevC - target) * coolAlpha), 1);
        }

        return tel with
        {
            RotorRpm = 0.0,
            PitchAngleDeg = 88.0,
            GeneratorRpm = 0.0,
            GearboxOilPressureBar = 0.0,
            GearboxOilTempC = fireActive ? 192.0 : CoolTemp(tel.GearboxOilTempC, 4.0),
            GearboxVibrationMmS = 0.1,
            HoldingBrakeEngaged = holdingBrake,
            TowerVibrationMmS = 0.2,
            NacelleAmbientTempC = Math.Round(weather.AmbientTempC + (fireActive ? 110.0 : 4.0), 1),
            BrakeDiscTempC = fireActive ? tel.BrakeDiscTempC : CoolTemp(tel.BrakeDiscTempC, 2.0),
            StatorWindingTempC = fireActive ? tel.StatorWindingTempC : CoolTemp(tel.StatorWindingTempC, 2.0),
            ConverterTempC = fireActive ? tel.ConverterTempC : CoolTemp(tel.ConverterTempC, 2.0),
            GearboxOilCoolerFlowPct = 0.0,
            GearboxCoolerFanRunning = false,
            ConverterPumpRunning = false,
            CoolerTopDeltaTC = Math.Round(Math.Max(0.0, tel.CoolerTopDeltaTC * (1.0 - coolAlpha)), 1),
            ConverterCoolantTempC = fireActive ? tel.ConverterCoolantTempC : CoolTemp(tel.ConverterCoolantTempC, 0.0),
            TransformerTempC = fireActive ? tel.TransformerTempC : CoolTemp(tel.TransformerTempC, 3.0),
            MainBearingTempC = fireActive ? tel.MainBearingTempC : CoolTemp(tel.MainBearingTempC, 2.0),
            GenBearingDeTempC = fireActive ? tel.GenBearingDeTempC : CoolTemp(tel.GenBearingDeTempC, 2.0),
            GenBearingNdeTempC = fireActive ? tel.GenBearingNdeTempC : CoolTemp(tel.GenBearingNdeTempC, 2.0),
            HeatersActive = false,
            AcousticNoiseDba = Math.Round(32.0 + Math.Clamp(weather.FreeStreamWindSpeedMps * 0.45, 0.0, 12.0), 1),
            YawAngleDeg = NormalizeRoundedCompassDeg(tel.YawAngleDeg),
            YawErrorDeg = ComputeYawErrorDeg(tel.YawAngleDeg, weather.WindDirectionDeg)
        };
    }

    private readonly record struct BladeHeaterStepResult(
        bool Engaged,
        double DrawMw,
        double RuntimeHours,
        double HoursSinceService,
        bool Faulted);

    /// <summary>
    /// BL-063: Evaluates electro-thermal blade heater engagement (including dry-cold AUTO false-activation at &lt;= 2.0 C),
    /// model-scaled draw (bladeHeaterDrawKw), cumulative runtime hours, 90-day calendar 30% fail-to-engage risk,
    /// and the 30-day (720 hr) safe floor -> 90-day (2,160 hr) linear 75% runtime wear failure curve.
    /// </summary>
    private static BladeHeaterStepResult EvaluateBladeHeaterStep(
        TurbineUnitState turbine,
        TurbineModelCapabilities modelCaps,
        WeatherSiteState weather,
        double prevIcePct,
        int stepMinutes,
        long tick,
        ISeededRng rng,
        List<EventEnvelope> events)
    {
        if (!modelCaps.HasBladeHeaterSystem)
        {
            return new BladeHeaterStepResult(false, 0.0, turbine.BladeHeaterRuntimeHours, turbine.BladeHeaterHoursSinceService, false);
        }

        bool wantsHeater = !turbine.LotoLocked
            && (turbine.BladeHeaterMode == BladeHeaterMode.MANUAL_ON
                || (turbine.BladeHeaterMode == BladeHeaterMode.AUTO && (weather.AmbientTempC <= 2.0 || prevIcePct > 1.0)));

        if (!wantsHeater)
        {
            return new BladeHeaterStepResult(false, 0.0, turbine.BladeHeaterRuntimeHours, turbine.BladeHeaterHoursSinceService, turbine.BladeHeaterFaulted);
        }

        if (turbine.BladeHeaterFaulted)
        {
            return new BladeHeaterStepResult(false, 0.0, turbine.BladeHeaterRuntimeHours, turbine.BladeHeaterHoursSinceService, true);
        }

        bool wasEngaged = turbine.SafeTelemetry.HeatersActive || turbine.BladeHeaterDrawMw > 0.001;
        int currentDay = Math.Max(1, weather.DayNumber);
        if (!wasEngaged)
        {
            int daysSinceChecked = Math.Max(0, currentDay - turbine.BladeHeaterLastCheckedDay);
            if (daysSinceChecked > 90 && rng.NextUnitDouble() < 0.30)
            {
                events.Add(ScadaEventEmitter.Turbine.EmitAltTurbBladeHeaterFault(
                    eventId: $"htr-401-90d-{turbine.TurbineId}-t{tick}",
                    tick: tick,
                    targetEntityId: turbine.TurbineId,
                    unitId: turbine.TurbineId,
                    sensorId: TurbineSensorIds.For(turbine.TurbineId).HeatRly,
                    controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).PlcPtch,
                    metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).HeatRly, TurbineControllerIds.For(turbine.TurbineId).PlcPtch, turbineArchetype: turbine.Archetype, readingDisplay: "FAULT (0 kW)")));
                return new BladeHeaterStepResult(false, 0.0, turbine.BladeHeaterRuntimeHours, turbine.BladeHeaterHoursSinceService, true);
            }
        }

        double deltaHours = Math.Max(1, stepMinutes) / 60.0;
        double nextRuntimeHrs = Math.Round(turbine.BladeHeaterRuntimeHours + deltaHours, 4);
        double nextServiceHrs = Math.Round(turbine.BladeHeaterHoursSinceService + deltaHours, 4);

        // 30-day safe floor (720 hr) -> linear 0%..75% cumulative failure probability across 720..2,160 hr (step-size invariant hazard rate)
        if (nextServiceHrs > 720.0)
        {
            double progress = Math.Clamp((nextServiceHrs - 720.0) / 1440.0, 0.0, 1.0);
            double dx = deltaHours / 1440.0;
            double pFailStep = Math.Clamp((0.75 * dx) / Math.Max(0.25, 1.0 - (0.75 * progress)), 0.0, 1.0);
            if (rng.NextUnitDouble() < pFailStep)
            {
                events.Add(ScadaEventEmitter.Turbine.EmitAltTurbBladeHeaterFault(
                    eventId: $"htr-401-wear-{turbine.TurbineId}-t{tick}",
                    tick: tick,
                    targetEntityId: turbine.TurbineId,
                    unitId: turbine.TurbineId,
                    sensorId: TurbineSensorIds.For(turbine.TurbineId).HeatRly,
                    controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).PlcPtch,
                    metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).HeatRly, TurbineControllerIds.For(turbine.TurbineId).PlcPtch, turbineArchetype: turbine.Archetype, readingDisplay: "FAULT (0 kW)")));
                return new BladeHeaterStepResult(false, 0.0, nextRuntimeHrs, nextServiceHrs, true);
            }
        }

        double drawMw = Math.Round(Math.Max(0.01, modelCaps.BladeHeaterDrawKw / 1000.0), 4);
        return new BladeHeaterStepResult(true, drawMw, nextRuntimeHrs, nextServiceHrs, false);
    }

    private readonly record struct NacelleHvacStepResult(
        double DrawMw,
        double RuntimeHours,
        double HoursSinceLastService,
        bool CoolingFaulted,
        double InternalTempOffsetC,
        double AmbientThermalDeratePct);

    /// <summary>
    /// BL-064: Evaluates model-specific nacelle cooling hardware (PASSIVE_VENT / FORCED_AIR_FANS / ACTIVE_HVAC_CHILLER),
    /// smooth OEM ambient high-temperature power curve derating (> ambientDerateStartC up to ambientTempMaxC),
    /// mild-weather AUTO chiller trap (>= 22 C or SMOKE_RECIRC), 1.75x fouled-filter wear acceleration,
    /// 90-day untested 30% fail-to-start risk, and the 720..2,160 hr linear 0..75% burnout curve (HVAC-401).
    /// </summary>
    private static NacelleHvacStepResult EvaluateNacelleCoolingAndHvacStep(
        TurbineUnitState turbine,
        TurbineModelCapabilities modelCaps,
        WeatherSiteState weather,
        double foulingPct,
        double ratedRefMw,
        int stepMinutes,
        long tick,
        ISeededRng rng,
        List<EventEnvelope> events)
    {
        double derateStartC = modelCaps.AmbientDerateStartC + (turbine.HasRetrofit("HIGH_TEMP_COOLING") ? 5.0 : 0.0);
        double highTempBonusC = turbine.HasRetrofit("HIGH_TEMP_COOLING") ? -4.0 : 0.0;
        double tempMaxC = Math.Max(derateStartC + 1.0, modelCaps.AmbientTempMaxC + (turbine.HasRetrofit("HIGH_TEMP_COOLING") ? 3.0 : 0.0));
        double overRatio = weather.AmbientTempC > derateStartC
            ? Math.Clamp((weather.AmbientTempC - derateStartC) / (tempMaxC - derateStartC), 0.0, 1.0)
            : 0.0;

        if (modelCaps.NacelleCoolingType == NacelleCoolingType.PASSIVE_VENT)
        {
            double passiveDeratePct = overRatio > 0.0 ? Math.Round(overRatio * 55.0, 1) : 0.0;
            return new NacelleHvacStepResult(0.0, turbine.HvacRuntimeHours, turbine.HvacHoursSinceLastService, false, 4.5 + highTempBonusC, passiveDeratePct);
        }

        if (modelCaps.NacelleCoolingType == NacelleCoolingType.FORCED_AIR_FANS)
        {
            bool fansRunning = !turbine.LotoLocked && (weather.AmbientTempC >= 24.0 || turbine.HvacRecirculationMode == HvacRecirculationMode.SMOKE_RECIRC);
            double fanDraw = fansRunning ? 0.02 : 0.0;
            double fanDeratePct = overRatio > 0.0 ? Math.Round(overRatio * 42.0, 1) : 0.0;
            double starvedFanPenaltyC = foulingPct >= 45.0 ? 3.5 : 0.0;
            return new NacelleHvacStepResult(fanDraw, turbine.HvacRuntimeHours, turbine.HvacHoursSinceLastService, false, starvedFanPenaltyC + highTempBonusC, fanDeratePct);
        }

        // ACTIVE_HVAC_CHILLER
        bool smokeRecirc = turbine.HvacRecirculationMode == HvacRecirculationMode.SMOKE_RECIRC;
        bool wantsChiller = !turbine.LotoLocked
            && turbine.HvacCoolingMode == HvacCoolingMode.AUTO
            && (weather.AmbientTempC >= 22.0 || smokeRecirc);

        if (turbine.HvacCoolingFaulted)
        {
            double faultDeratePct = overRatio > 0.0 ? Math.Round(overRatio * 48.0, 1) : 0.0;
            return new NacelleHvacStepResult(0.0, turbine.HvacRuntimeHours, turbine.HvacHoursSinceLastService, true, 14.0, faultDeratePct);
        }

        if (!wantsChiller)
        {
            double ecoDeratePct = overRatio > 0.0 ? Math.Round(overRatio * 40.0, 1) : 0.0;
            return new NacelleHvacStepResult(0.0, turbine.HvacRuntimeHours, turbine.HvacHoursSinceLastService, false, 2.0, ecoDeratePct);
        }

        bool wasRunning = turbine.HvacDrawMw > 0.025;
        int currentDay = Math.Max(1, weather.DayNumber);
        if (!wasRunning)
        {
            int daysSinceChecked = Math.Max(0, currentDay - turbine.HvacLastCheckedDay);
            if (daysSinceChecked > 90 && rng.NextUnitDouble() < 0.30)
            {
                events.Add(ScadaEventEmitter.Turbine.EmitAltTurbHvacChillerFault(
                    eventId: $"hvac-401-90d-{turbine.TurbineId}-t{tick}",
                    tick: tick,
                    targetEntityId: turbine.TurbineId,
                    unitId: turbine.TurbineId,
                    sensorId: TurbineSensorIds.For(turbine.TurbineId).HvacRun,
                    controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).IoNenv,
                    metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).HvacRun, TurbineControllerIds.For(turbine.TurbineId).IoNenv, turbineArchetype: turbine.Archetype, readingDisplay: "OFF (FAULT)")));
                double faultDeratePct = overRatio > 0.0 ? Math.Round(overRatio * 48.0, 1) : 0.0;
                return new NacelleHvacStepResult(0.0, turbine.HvacRuntimeHours, turbine.HvacHoursSinceLastService, true, 14.0, faultDeratePct);
            }
        }

        double deltaHours = Math.Max(1, stepMinutes) / 60.0;
        double foulingWearMult = foulingPct >= 45.0 ? 1.75 : 1.0;
        double nextRunHrs = Math.Round(turbine.HvacRuntimeHours + deltaHours, 4);
        double nextSvcHrs = Math.Round(turbine.HvacHoursSinceLastService + (deltaHours * foulingWearMult), 4);

        if (nextSvcHrs > 720.0)
        {
            double progress = Math.Clamp((nextSvcHrs - 720.0) / 1440.0, 0.0, 1.0);
            double dx = (deltaHours * foulingWearMult) / 1440.0;
            double pFailStep = Math.Clamp((0.75 * dx) / Math.Max(0.25, 1.0 - (0.75 * progress)), 0.0, 1.0);
            if (rng.NextUnitDouble() < pFailStep)
            {
                events.Add(ScadaEventEmitter.Turbine.EmitAltTurbHvacChillerFault(
                    eventId: $"hvac-401-wear-{turbine.TurbineId}-t{tick}",
                    tick: tick,
                    targetEntityId: turbine.TurbineId,
                    unitId: turbine.TurbineId,
                    sensorId: TurbineSensorIds.For(turbine.TurbineId).HvacRun,
                    controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).IoNenv,
                    metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).HvacRun, TurbineControllerIds.For(turbine.TurbineId).IoNenv, turbineArchetype: turbine.Archetype, readingDisplay: "OFF (FAULT)")));
                double faultDeratePct = overRatio > 0.0 ? Math.Round(overRatio * 48.0, 1) : 0.0;
                return new NacelleHvacStepResult(0.0, nextRunHrs, nextSvcHrs, true, 14.0, faultDeratePct);
            }
        }

        double chillerDrawMw = Math.Round(Math.Clamp(0.05 + (ratedRefMw * 0.003), 0.05, 0.08), 4);
        double activeDeratePct = overRatio > 0.0 ? Math.Round(overRatio * 22.0, 1) : 0.0;
        return new NacelleHvacStepResult(chillerDrawMw, nextRunHrs, nextSvcHrs, false, -5.5, activeDeratePct);
    }

    /// <summary>
    /// BL-072: Computes live converter reactive power output (MVAr) gated by capabilities.ReactivePowerCapability,
    /// supporting stopped-rotor STATCOM (WindFREE™) grid voltage support below cut-in and during storm cut-out.
    /// </summary>
    private static double ComputeReactivePowerMvar(
        TurbineUnitState turbine,
        TurbineModelCapabilities modelCaps,
        double poiReactiveTargetMvar,
        int fleetUnitCount,
        bool utilityBlackoutActive,
        bool isSpinningOnline)
    {
        if (utilityBlackoutActive
            || turbine.LotoLocked
            || !turbine.BreakerClosed
            || turbine.CatastrophicFailure
            || turbine.GroundFaultAlarm
            || !turbine.PlcHeartbeatOk
            || modelCaps.ReactivePowerCapability == ReactivePowerCapability.NONE
            || modelCaps.MaxReactiveMvar <= 0.01)
        {
            return 0.0;
        }

        double maxQ = modelCaps.MaxReactiveMvar;
        if (isSpinningOnline)
        {
            return turbine.ReactivePowerMode switch
            {
                ReactivePowerMode.UNITY_PF => 0.0,
                ReactivePowerMode.MANUAL_MVAR => Math.Round(Math.Clamp(turbine.ReactivePowerTargetMvar, -maxQ, maxQ), 2),
                ReactivePowerMode.AUTO_VOLTAGE_Q or ReactivePowerMode.STOPPED_ROTOR_STATCOM =>
                    Math.Round(Math.Clamp(poiReactiveTargetMvar / Math.Max(1, fleetUnitCount), -maxQ, maxQ), 2),
                _ => 0.0
            };
        }

        // Stopped rotor (below cut-in, storm cut-out, or environmental curtailment):
        // ONLY STOPPED_ROTOR_STATCOM (WindFREE™) models in STOPPED_ROTOR_STATCOM mode supply reactive MVAr!
        if (modelCaps.ReactivePowerCapability == ReactivePowerCapability.STOPPED_ROTOR_STATCOM
            && turbine.ReactivePowerMode == ReactivePowerMode.STOPPED_ROTOR_STATCOM)
        {
            double desired = Math.Abs(poiReactiveTargetMvar) >= 0.1
                ? poiReactiveTargetMvar / Math.Max(1, fleetUnitCount)
                : (Math.Abs(turbine.ReactivePowerTargetMvar) >= 0.1 ? turbine.ReactivePowerTargetMvar : maxQ * 0.6);
            return Math.Round(Math.Clamp(desired, -maxQ, maxQ), 2);
        }

        return 0.0;
    }

    public static double ComputeAcousticNoiseDba(
        double rotorRpm,
        double localWindMps,
        double leadingEdgeErosionPct,
        double gearboxVibrationMmS,
        PitchFeatherAlgorithm pitchAlgorithm,
        bool isDirectDrive,
        bool hasSerratedBlades = false,
        bool lowNoiseActive = false,
        double drivetrainWearPct = 0.0)
    {
        if (rotorRpm <= 0.2)
        {
            return Math.Round(32.0 + Math.Clamp(localWindMps * 0.45, 0.0, 12.0), 1);
        }

        double algoDeltaDba = pitchAlgorithm switch
        {
            PitchFeatherAlgorithm.AGGRESSIVE_MAX_OUTPUT => 4.5,
            PitchFeatherAlgorithm.LEADING_LOW_WIND_BOOST => 1.5,
            PitchFeatherAlgorithm.WAKE_SHADOW_RECOVERY => 0.8,
            PitchFeatherAlgorithm.HIGH_WIND_LOAD_SHED => -2.8,
            PitchFeatherAlgorithm.CONSERVATIVE_LOW_WEAR => -5.2,
            _ => 0.0
        };

        double driveDeltaDba = isDirectDrive ? -1.8 : 0.0;
        double retrofitDeltaDba = hasSerratedBlades ? -5.2 : 0.0;
        double lowNoiseDeltaDba = lowNoiseActive ? -8.0 : 0.0;
        double rawDba = 72.5
            + (rotorRpm * 1.35)
            + (Math.Clamp(localWindMps, 0.0, 28.0) * 0.55)
            + (Math.Clamp(leadingEdgeErosionPct, 0.0, 100.0) * 0.08)
            + (Math.Clamp(gearboxVibrationMmS, 0.0, 12.0) * 0.90)
            + (Math.Clamp(drivetrainWearPct, 0.0, 100.0) * 0.05)
            + algoDeltaDba
            + driveDeltaDba
            + retrofitDeltaDba
            + lowNoiseDeltaDba;

        return Math.Round(Math.Clamp(rawDba, 32.0, 118.0), 1);
    }

    private static void EmitLowOilWarning(List<EventEnvelope> events, string turbineId, DrivetrainArchetype archetype, double oilPct, long tick)
    {
        string lubeSystemKey = archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS
            ? "lube_system.main_bearing"
            : "lube_system.gearbox";
        events.Add(ScadaEventEmitter.Turbine.EmitAltTurbLowOilWarning(
            eventId: $"gear-201-{turbineId}-t{tick}",
            tick: tick,
            targetEntityId: turbineId,
            unitId: turbineId,
            lubeSystemKey: lubeSystemKey,
            oilPct: oilPct,
            sensorId: TurbineSensorIds.For(turbineId).OilLvl,
            controllerModuleId: TurbineControllerIds.For(turbineId).IoDrvt,
            readingValue: oilPct,
            metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbineId).OilLvl, TurbineControllerIds.For(turbineId).IoDrvt, readingDisplay: $"{oilPct:F1}% (warn <= 30.0%)", extra: [new("gearboxOilPct", $"{oilPct:F1}%"), new("subsystem", "DRIVETRAIN_GEARBOX")])));
    }

    private static void EmitCriticalOilAlert(List<EventEnvelope> events, string turbineId, DrivetrainArchetype archetype, double oilPct, long tick)
    {
        string lubeSystemKey = archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS
            ? "lube_system.main_bearing"
            : "lube_system.gearbox";
        events.Add(ScadaEventEmitter.Turbine.EmitAltTurbCriticalOilAlert(
            eventId: $"gear-401-{turbineId}-t{tick}",
            tick: tick,
            targetEntityId: turbineId,
            unitId: turbineId,
            lubeSystemKey: lubeSystemKey,
            oilPct: oilPct,
            sensorId: TurbineSensorIds.For(turbineId).OilLvl,
            controllerModuleId: TurbineControllerIds.For(turbineId).IoDrvt,
            readingValue: oilPct,
            metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbineId).OilLvl, TurbineControllerIds.For(turbineId).IoDrvt, readingDisplay: $"{oilPct:F1}% (crit <= 15.0%)", extra: [new("gearboxOilPct", $"{oilPct:F1}%"), new("subsystem", "DRIVETRAIN_GEARBOX")])));
    }

    private static void EmitProtectiveShutdownComplete(List<EventEnvelope> events, string turbineId, long tick, string causeTag)
    {
        events.Add(ScadaEventEmitter.Turbine.EmitNtcTurbProtectiveShutdownCompleted(
            eventId: $"tur-104-{causeTag}-{turbineId}-t{tick}",
            tick: tick,
            targetEntityId: turbineId,
            unitId: turbineId,
            metadata: new Dictionary<string, string>
            {
                ["controllerModuleId"] = TurbineControllerIds.For(turbineId).PlcConv,
                ["sensorSource"] = "Turbine Protection Relay"
            }));
    }

    private static Dictionary<string, string> BuildWorkOrderMetadata(
        IReadOnlyDictionary<string, string>? incomingMeta,
        string fallbackSource,
        string? controllerModuleId = null,
        string? sensorId = null,
        string? readingDisplay = null,
        string? extraKey = null,
        string? extraValue = null)
    {
        var meta = new Dictionary<string, string>
        {
            ["sensorSource"] = fallbackSource
        };
        if (incomingMeta is not null
            && incomingMeta.TryGetValue("workOrderId", out var woId)
            && !string.IsNullOrWhiteSpace(woId))
        {
            meta["workOrderId"] = woId.Trim().ToUpperInvariant();
        }
        if (!string.IsNullOrWhiteSpace(controllerModuleId)) meta["controllerModuleId"] = controllerModuleId;
        if (!string.IsNullOrWhiteSpace(sensorId)) meta["sensorId"] = sensorId;
        if (!string.IsNullOrWhiteSpace(readingDisplay)) meta["readingDisplay"] = readingDisplay;
        if (!string.IsNullOrWhiteSpace(extraKey) && extraValue is not null) meta[extraKey] = extraValue;
        return meta;
    }
}
