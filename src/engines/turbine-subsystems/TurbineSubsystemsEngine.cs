using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.TurbineSubsystems;

/// <summary>
/// Engine 2: Turbine &amp; Subsystem Engine.
/// Executes pluggable ISubsystemModule instances concurrently per turbine with
/// independent watchdog fault isolation, preset power-curve interpolation, leading-edge vs.
/// trailing-edge aerodynamic wear, progressive multi-week gearbox oil consumption/neglect alerts
/// (Low Oil -> Critical Oil -> Catastrophic Seizure / Fire), and per-component servicing.
/// </summary>
public sealed partial class TurbineSubsystemsEngine : ISimulationEngine
{
    public const double LowGearOilThresholdPct = 30.0;
    public const double CriticalGearOilThresholdPct = 15.0;
    public const double CatastrophicGearOilThresholdPct = 3.0;
    public const int ComplianceIntervalDays = 30;
    public const int ComplianceGraceDays = 7;
    public const double ComplianceFineUsd = 15_000.0;
    public const double EmergencyStopHighWindThresholdMps = 14.0;
    public const double EmergencyStopHighWindFireChance = 0.05;

    private readonly IReadOnlyList<ISubsystemModule> _subsystems;
    private readonly ISubsystemModule[] _gearedSubsystems;
    private readonly ISubsystemModule[] _directDriveSubsystems;
    private readonly IReadOnlyDictionary<string, TurbineModelPreset>? _turbineModels;
    private readonly bool _enforceSubmoduleWatchdog;

    public string ModuleId => "engine-turbine-subsystems";
    public EngineId EngineId => EngineId.TURBINE_SUBSYSTEMS;
    public CriticalityTier CriticalityTier => CriticalityTier.TIER_1_ENGINE_SUPERVISED;
    public int SimulatedLatencyTicks { get; }
    public TimeSpan WatchdogTimeout { get; }

    public TurbineSubsystemsEngine(
        IEnumerable<ISubsystemModule>? subsystems = null,
        int simulatedLatencyTicks = 0,
        TimeSpan? watchdogTimeout = null,
        bool enforceSubmoduleWatchdog = true,
        IReadOnlyDictionary<string, TurbineModelPreset>? turbineModels = null)
    {
        var ordered = (subsystems ?? DefaultSubsystemFactory.CreateDefault())
            .OrderBy(static m => m.SubsystemId, StringComparer.Ordinal)
            .ToArray();
        _subsystems = ordered;
        _gearedSubsystems = ordered;
        _directDriveSubsystems = ordered
            .Where(static m => m.SubsystemId != "drivetrain-gearbox")
            .ToArray();
        _turbineModels = turbineModels;
        SimulatedLatencyTicks = simulatedLatencyTicks;
        WatchdogTimeout = watchdogTimeout ?? TimeSpan.FromSeconds(3);
        _enforceSubmoduleWatchdog = enforceSubmoduleWatchdog;
    }

    public async Task<EngineTickOutput> ExecuteTickAsync(EngineTickInput input, CancellationToken cancellationToken)
    {
        var events = new List<EventEnvelope>();
        var childSupervision = new List<SubsystemSupervisionRecord>();
        var sourceTurbines = input.ReadOnlyWorld.TurbineFleet.Turbines.ToList();
        var fleetAutomation = input.ReadOnlyWorld.TurbineFleet.SafeFleetAutomation;
        var updatedTurbines = new List<TurbineUnitState>(sourceTurbines.Count);
        var nextTurbinesInternal = new Dictionary<string, TurbineInternalState>(
            sourceTurbines.Count + 2,
            StringComparer.OrdinalIgnoreCase);
        var weather = input.ReadOnlyWorld.WeatherSite;
        bool parkTurbinesNow = input.IncomingEvents.Any(static e => e.EventType == "INTERNAL_PLANT_EMERGENCY_PARK_TURBINES")
            || input.Commands.Any(static c => c.CommandType == CommandType.PLANT_EMERGENCY_STOP);
        bool normalizeControlsNow = input.IncomingEvents.Any(static e => e.EventType == "INTERNAL_PLANT_EMERGENCY_NORMALIZE_CONTROLS");
        bool plantEmergencyActive = input.ReadOnlyWorld.PlantBessGrid.PlantEmergencyActive || parkTurbinesNow;

        if (input.Commands.Count > 0)
        {
            fleetAutomation = ApplyFleetAutomationCommands(fleetAutomation, input.Commands, sourceTurbines, weather, input.Tick, events);
        }
        int remoteApplyingCount = 0;
        for (int ri = 0; ri < sourceTurbines.Count; ri++)
        {
            if (sourceTurbines[ri].RemoteFleetControl && !IsFleetAutomationUnitBlocked(sourceTurbines[ri]))
            {
                remoteApplyingCount++;
            }
        }
        fleetAutomation = EvaluateFleetAutomationActiveProgram(
            fleetAutomation,
            weather,
            Math.Max(1, input.SimulatedMinutesPerTick),
            remoteApplyingCount,
            input.Tick,
            events);

        // Pre-bucket commands once per tick instead of re-filtering input.Commands inside every (turbine x subsystem) call.
        List<CommandEnvelope>? globalCommands = null;
        Dictionary<string, List<CommandEnvelope>>? commandsByTurbine = null;
        if (input.Commands.Count > 0)
        {
            for (int ci = 0; ci < input.Commands.Count; ci++)
            {
                var cmd = input.Commands[ci];
                if (cmd.TargetEntityId is null)
                {
                    globalCommands ??= new List<CommandEnvelope>(input.Commands.Count);
                    globalCommands.Add(cmd);
                }
                else
                {
                    commandsByTurbine ??= new Dictionary<string, List<CommandEnvelope>>(StringComparer.Ordinal);
                    if (!commandsByTurbine.TryGetValue(cmd.TargetEntityId, out var list))
                    {
                        list = new List<CommandEnvelope>(2);
                        commandsByTurbine[cmd.TargetEntityId] = list;
                    }
                    list.Add(cmd);
                }
            }
        }

        // Pre-extract sensor tick actions once per tick instead of 48 times inside EvaluateTurbineSensorHealth.
        var sensorTickActions = SensorCatalog.ExtractSensorTickActions(input.Commands, input.IncomingEvents);

        foreach (var turbine in sourceTurbines)
        {
            var localWind = weather.TurbineWindSamples.TryGetValue(turbine.TurbineId, out var sample)
                ? sample
                : new TurbineWindSample(weather.FreeStreamWindSpeedMps, 0.0, 0.1, 0.0);

            var caps = ResolveModelCapabilities(turbine.ModelId, turbine.Archetype).WithInstalledRetrofits(turbine.InstalledRetrofits);
            var turbineInternal = input.ReadOnlyWorld.SafeDomainInternal.GetTurbine(turbine.TurbineId);
            double prevYawDeg = turbine.SafeTelemetry.YawAngleDeg;
            double prevTwistTurns = turbine.SafeTelemetry.CableTwistTurns;
            var prevPhase = turbine.TransitionPhase;
            bool prevParked = turbine.ParkedByOperator;
            bool prevEmergBraking = turbine.SpinDownEmergencyBraking;

            // Apply LOTO / Work-Order completion events and operator commands targeting this turbine before subsystems run.
            bool wasRemoteBeforeCommands = turbine.RemoteFleetControl;
            TurbineUnitState workingTurbine = ApplyLifecycleEventsAndCommands(
                turbine,
                ref turbineInternal,
                input,
                weather,
                events,
                caps,
                _turbineModels);

            if (wasRemoteBeforeCommands && !workingTurbine.RemoteFleetControl)
            {
                string revertReason = (workingTurbine.LotoLocked || workingTurbine.TransitionPhase == TurbineTransitionPhase.ENGAGING_LOTO)
                    ? "Reverted to Local on LOTO ON engagement."
                    : (workingTurbine.EmergencyStopLockout
                        ? "Reverted to Local on Unit E-Stop engagement."
                        : "Switched Remote / Fleet -> Local on direct unit command (bumpless transfer).");
                fleetAutomation = fleetAutomation.AppendHistory(
                    Math.Max(1, weather.DayNumber),
                    Math.Clamp(weather.MinuteOfDay, 0, 1439),
                    FleetAutomationHistoryCategory.UNITS,
                    "Unit Control Mode",
                    workingTurbine.TurbineId,
                    revertReason);
            }

            workingTurbine = ReconcileTurbineWithFleetAutomation(
                workingTurbine,
                fleetAutomation,
                caps,
                weather,
                input.ReadOnlyWorld.PlantBessGrid,
                plantEmergencyActive,
                _turbineModels);

            // BL-081 Step 5: Heavy-Braking Plant Emergency Spin-Down / Park (~2x faster with accelerated brake & rotor wear; zero E-Stop lockout, zero yaw change, strict LOTO preservation).
            if (parkTurbinesNow)
            {
                if (!workingTurbine.LotoLocked && !workingTurbine.CatastrophicFailure && !workingTurbine.NacelleFireActive && !workingTurbine.EmergencyStopLockout)
                {
                    bool alreadyStopped = workingTurbine.ParkedByOperator && workingTurbine.SafeTelemetry.RotorRpm <= 0.5 && !workingTurbine.BreakerClosed;
                    if (alreadyStopped)
                    {
                        workingTurbine = workingTurbine with
                        {
                            ParkedByOperator = true,
                            BreakerClosed = false,
                            OperationalState = workingTurbine.OperationalState == TurbineOperationalState.YAW_CABLE_UNTWIST
                                ? TurbineOperationalState.PITCH_TO_FEATHER
                                : workingTurbine.OperationalState,
                            TransitionPhase = TurbineTransitionPhase.NONE,
                            TransitionTicksRemaining = 0,
                            TransitionTotalTicks = 0,
                            SpinDownEmergencyBraking = false,
                            YawUntwistAfterSpinDown = false,
                            YawUntwistRealigning = false
                        };
                    }
                    else if (workingTurbine.TransitionPhase is TurbineTransitionPhase.SPINNING_DOWN_PITCH or TurbineTransitionPhase.SPINNING_DOWN_BREAKER or TurbineTransitionPhase.SPINNING_DOWN_BRAKE)
                    {
                        int boostedRem = !workingTurbine.SpinDownEmergencyBraking
                            ? Math.Max(1, (int)Math.Ceiling(workingTurbine.TransitionTicksRemaining * 0.5))
                            : workingTurbine.TransitionTicksRemaining;
                        workingTurbine = workingTurbine with
                        {
                            BreakerClosed = false,
                            TransitionTicksRemaining = boostedRem,
                            TransitionTotalTicks = Math.Max(boostedRem, workingTurbine.TransitionTotalTicks),
                            SpinDownEmergencyBraking = true,
                            YawUntwistAfterSpinDown = false,
                            YawUntwistRealigning = false
                        };
                    }
                    else
                    {
                        var (nominalDown, _) = ResolveNominalInertiaTicks(workingTurbine, _turbineModels);
                        var (pitchTicks, brakeTicks) = ComputeSpinDownStageTicks(workingTurbine, localWind.EffectiveWindSpeedMps, nominalDown, isEmergencyBraking: true, weather.AirDensityKgM3, _turbineModels);
                        workingTurbine = workingTurbine with
                        {
                            BreakerClosed = false,
                            TransitionPhase = pitchTicks > 0 ? TurbineTransitionPhase.SPINNING_DOWN_PITCH : TurbineTransitionPhase.SPINNING_DOWN_BRAKE,
                            TransitionTicksRemaining = pitchTicks > 0 ? pitchTicks : brakeTicks,
                            TransitionTotalTicks = pitchTicks > 0 ? pitchTicks : brakeTicks,
                            SpinDownEmergencyBraking = true,
                            YawUntwistAfterSpinDown = false,
                            YawUntwistRealigning = false
                        };
                    }
                }
            }

            // BL-081 Step 7: Emergency fleet normalization (heaters OFF, vents closed where equipped, cooling ECO-OFF, feathering OEM default; zero yaw/LOTO changes).
            if (normalizeControlsNow)
            {
                var nextHvacMode = (caps.NacelleCoolingType == NacelleCoolingType.PASSIVE_VENT || workingTurbine.HvacDamperJammed)
                    ? workingTurbine.HvacRecirculationMode
                    : HvacRecirculationMode.SMOKE_RECIRC;

                workingTurbine = workingTurbine with
                {
                    BladeHeaterMode = BladeHeaterMode.OFF,
                    HvacRecirculationMode = nextHvacMode,
                    HvacCoolingMode = HvacCoolingMode.ECO_OFF,
                    PitchAlgorithm = PitchFeatherAlgorithm.BALANCED_NOMINAL,
                    TargetPitchAlgorithm = null,
                    PitchAlgorithmTransitionTicks = 0
                };
            }

            ISubsystemModule[] activeModules = workingTurbine.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS
                ? _directDriveSubsystems
                : _gearedSubsystems;
            IReadOnlyList<CommandEnvelope> turbineCommands = ResolveCommandsForTurbine(
                input.Commands,
                globalCommands,
                commandsByTurbine,
                workingTurbine.TurbineId);

            // Fast-path: collect synchronous subsystem completions without allocating Task[] or Task.WhenAll.
            var results = new (SubsystemTickOutput? Output, SubsystemSupervisionRecord Record, EventEnvelope? FaultEvent)[activeModules.Length];
            List<(int Index, Task<(SubsystemTickOutput? Output, SubsystemSupervisionRecord Record, EventEnvelope? FaultEvent)> Task)>? pendingTasks = null;
            for (int mi = 0; mi < activeModules.Length; mi++)
            {
                var moduleTask = RunSubsystemIsolatedAsync(
                    activeModules[mi],
                    input,
                    workingTurbine,
                    localWind,
                    turbineCommands,
                    cancellationToken);
                if (moduleTask.IsCompletedSuccessfully)
                {
                    results[mi] = moduleTask.Result;
                }
                else
                {
                    pendingTasks ??= new(activeModules.Length);
                    pendingTasks.Add((mi, moduleTask));
                }
            }

            if (pendingTasks is not null)
            {
                for (int pi = 0; pi < pendingTasks.Count; pi++)
                {
                    var (idx, pendingTask) = pendingTasks[pi];
                    results[idx] = await pendingTask.ConfigureAwait(false);
                }
            }

            TurbineUnitState nextTurbine = workingTurbine;
            bool anySubsystemFaulted = false;

            var turbineCtrlDefs = ControllerModuleCatalog.CreateTurbineModules(workingTurbine.TurbineId, workingTurbine.Archetype);

            // activeModules is pre-sorted ordinally by SubsystemId, so "{turbineId}-{SubsystemId}" is already sorted.
            for (int ri = 0; ri < results.Length; ri++)
            {
                var r = results[ri];
                var matchedDef = turbineCtrlDefs.FirstOrDefault(d => string.Equals(d.SupervisionModuleId, r.Record.ModuleId, StringComparison.OrdinalIgnoreCase));
                var ctrlState = matchedDef is not null
                    ? OtControllerPolicy.FindState(workingTurbine.SafeControllerStates, matchedDef.ControllerModuleId)
                    : null;
                var effectiveState = OtControllerPolicy.ResolveSupervisionOverride(ctrlState, r.Record.HealthState);
                childSupervision.Add(effectiveState == r.Record.HealthState
                    ? r.Record
                    : r.Record with
                    {
                        HealthState = effectiveState,
                        ConsecutiveFaultCount = effectiveState == SupervisionHealthState.ONLINE ? 0 : Math.Max(1, r.Record.ConsecutiveFaultCount),
                        LastFaultSummary = effectiveState == SupervisionHealthState.ONLINE ? null : $"{matchedDef?.DisplayName ?? r.Record.ModuleId} reporting {effectiveState}"
                    });
                if (r.FaultEvent is not null)
                {
                    anySubsystemFaulted = true;
                    events.Add(r.FaultEvent);
                }

                if (r.Output?.TurbinePatch is not null)
                {
                    nextTurbine = r.Output.TurbinePatch(nextTurbine);
                }

                if (r.Output is not null && r.Output.EmittedEvents.Count > 0)
                {
                    events.AddRange(r.Output.EmittedEvents);
                }
            }

            // Direct-Drive turbines omit the gearbox module but still track their Main Bearing Lube I/O Module.
            if (workingTurbine.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS)
            {
                var drvtBase = workingTurbine.CatastrophicFailure ? SupervisionHealthState.DEGRADED : SupervisionHealthState.ONLINE;
                var drvtState = OtControllerPolicy.ResolveSupervisionOverride(
                    OtControllerPolicy.FindState(workingTurbine.SafeControllerStates, TurbineControllerIds.For(workingTurbine.TurbineId).IoDrvt),
                    drvtBase);
                childSupervision.Add(new SubsystemSupervisionRecord(
                    ModuleId: TurbineControllerIds.For(workingTurbine.TurbineId).IoDrvt,
                    OwnerEngine: EngineId.TURBINE_SUBSYSTEMS,
                    CriticalityTier: CriticalityTier.TIER_2_SUBSYSTEM_SUPERVISED,
                    HealthState: drvtState,
                    SimulatedLatencyTicks: 0,
                    LastHeartbeatTick: input.Tick,
                    ConsecutiveFaultCount: drvtState == SupervisionHealthState.ONLINE ? 0 : 1,
                    LastFaultSummary: drvtState == SupervisionHealthState.ONLINE ? null : $"{TurbineControllerIds.For(workingTurbine.TurbineId).IoDrvt} reporting {drvtState}"));
            }

            if (nextTurbine.InspectionBoostTicksRemaining > 0)
            {
                nextTurbine = nextTurbine with { InspectionBoostTicksRemaining = nextTurbine.InspectionBoostTicksRemaining - 1 };
            }

            nextTurbine = EvaluateOperationalStateAndTelemetry(
                nextTurbine,
                ref turbineInternal,
                localWind,
                weather,
                input.ReadOnlyWorld.PlantBessGrid.PlantPosture,
                anySubsystemFaulted,
                input.Tick,
                Math.Max(1, input.SimulatedMinutesPerTick),
                input.Rng.DeriveSubstream($"{turbine.TurbineId}-wear-oil"),
                _turbineModels,
                events,
                input.ReadOnlyWorld.PlantBessGrid.UtilityBlackoutActive,
                input.ReadOnlyWorld.PlantBessGrid.PoiReactiveTargetMvar,
                Math.Max(1, input.ReadOnlyWorld.TurbineFleet.Turbines.Count),
                plantEmergencyActive,
                input.ReadOnlyWorld.PlantBessGrid.AuxBusSource,
                input.ReadOnlyWorld.PlantBessGrid);

            double yawAngleDelta = Math.Abs(WrapSignedAngleDeltaDeg(prevYawDeg, nextTurbine.SafeTelemetry.YawAngleDeg));
            double twistDegDelta = Math.Abs(nextTurbine.SafeTelemetry.CableTwistTurns - prevTwistTurns) * 360.0;
            double slewedDegThisTick = Math.Max(yawAngleDelta, twistDegDelta);
            bool startStopClampCycle = (prevPhase == TurbineTransitionPhase.SPINNING_DOWN_BRAKE && nextTurbine.TransitionPhase != TurbineTransitionPhase.SPINNING_DOWN_BRAKE)
                || (prevPhase != TurbineTransitionPhase.STARTING_BRAKE_RELEASE && nextTurbine.TransitionPhase == TurbineTransitionPhase.STARTING_BRAKE_RELEASE)
                || (prevParked != nextTurbine.ParkedByOperator);
            nextTurbine = EvaluateYawBrakeAndMotorStep(
                nextTurbine,
                ref turbineInternal,
                localWind,
                weather,
                slewedDegThisTick,
                startStopClampCycle,
                prevEmergBraking,
                input.Tick,
                Math.Max(1, input.SimulatedMinutesPerTick),
                events);

            nextTurbine = EvaluateStormYawBackupStep(
                nextTurbine,
                ref turbineInternal,
                localWind,
                weather,
                input.ReadOnlyWorld.PlantBessGrid.AuxBusSource,
                caps,
                input.Tick,
                Math.Max(1, input.SimulatedMinutesPerTick),
                events);

            nextTurbine = EvaluateTurbineSensorHealth(
                nextTurbine,
                localWind,
                weather,
                input,
                input.Rng.DeriveSubstream($"{turbine.TurbineId}-sensors"),
                events,
                sensorTickActions,
                caps);

            // BL-033: Synchronized FAA/ICAO Aviation Beacon 48-hour (2880 simulated-minute) repair grace compliance!
            var aviaSensor = nextTurbine.Sensors?.FirstOrDefault(static s =>
                s.SensorId.EndsWith("-AVIA-LGT", StringComparison.OrdinalIgnoreCase));
            if (aviaSensor is not null)
            {
                if (aviaSensor.HardwareFaultActive)
                {
                    long faultStart = nextTurbine.AviationBeaconFaultTick ?? input.Tick;
                    if (!nextTurbine.AviationBeaconFaultTick.HasValue)
                    {
                        nextTurbine = nextTurbine with { AviationBeaconFaultTick = faultStart };
                    }
                    long elapsedSimMin = Math.Max(0, (input.Tick - faultStart) * Math.Max(1, input.SimulatedMinutesPerTick));
                    if (!nextTurbine.AviationBeaconFineLevied && elapsedSimMin >= 2880)
                    {
                        nextTurbine = nextTurbine with { AviationBeaconFineLevied = true };
                        events.Add(new EventEnvelope(
                            EventId: $"avia-401-{nextTurbine.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: nextTurbine.TurbineId,
                            EventType: "FAA_AVIATION_BEACON_FINE",
                            Severity: AlarmSeverity.CRITICAL,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "AVIA-401",
                            Summary: $"{nextTurbine.TurbineId}: FAA compliance fine levied ($20,000). Aviation obstruction beacon unlit past 48-hour grace window.",
                            Metadata: new Dictionary<string, string>
                            {
                                ["sensorId"] = aviaSensor.SensorId,
                                ["controllerModuleId"] = aviaSensor.ControllerModuleId,
                                ["sensorSource"] = $"FAA/ICAO Aviation Obstruction Beacon ({aviaSensor.ControllerModuleId})",
                                ["costUsd"] = "20000.00"
                            }));
                    }
                }
                else if (nextTurbine.AviationBeaconFaultTick.HasValue || nextTurbine.AviationBeaconFineLevied)
                {
                    nextTurbine = nextTurbine with
                    {
                        AviationBeaconFaultTick = null,
                        AviationBeaconFineLevied = false
                    };
                }
            }

            nextTurbine = EvaluateRoutineCompliance(
                nextTurbine,
                weather,
                input.Tick,
                input.Rng.DeriveSubstream($"{turbine.TurbineId}-compliance"),
                events);

            nextTurbine = SyncCatastrophicNacelleControllers(nextTurbine, input.Tick, childSupervision);

            // Clear latched threshold hysteresis bits once cooled/recovered (covers stopped, parked, LOTO, and running paths).
            ClearRecoveredTurbineHysteresisLatches(ref turbineInternal, nextTurbine);

            nextTurbinesInternal[nextTurbine.TurbineId] = turbineInternal;
            updatedTurbines.Add(nextTurbine);
        }

        // BL-081: Step 5 and Step 7 player-facing SCADA alerts are emitted in strict chronological sequence by PlantBessGridEngine.

        // BL-033 / BL-028 / BL-047: Real-world PPC Ramp-Rate Control for environmental curtailment
        // (Shadow Flicker & Wildlife Smart Curtailment) ramp-down and post-curtailment ramp-up.
        // Targets 85% of the utility POI interconnection ramp limit so smooth pitch-to-feather
        // regulatory curtailment never trips GRID-208 utility ramp-rate violation penalties.
        var plantSlice = input.ReadOnlyWorld.PlantBessGrid;
        double poiRampLimitMwPerMin = plantSlice.PoiRampRateLimitMwPerMin > 0.5
            ? plantSlice.PoiRampRateLimitMwPerMin
            : 8.0;
        double ppcSafeRampStepMw = Math.Max(0.5, poiRampLimitMwPerMin * 0.85) * Math.Max(1, input.SimulatedMinutesPerTick);
        bool envCurtailmentActive = weather.AvianCurtailmentActive
            || weather.BatCurtailmentActive
            || (weather.ShadowFlickerWindowActive && weather.SafeShadowFlickerAffectedTurbineIds.Count > 0);

        var prevFleet = input.ReadOnlyWorld.TurbineFleet;
        if (prevFleet.Tick > 0 && updatedTurbines.Count > 0)
        {
            var prevById = prevFleet.Turbines.ToDictionary(static t => t.TurbineId, StringComparer.OrdinalIgnoreCase);

            // 1) Smooth PPC ramp-down into Shadow Flicker / Wildlife curtailment
            if (envCurtailmentActive)
            {
                double curtailingPrevMw = 0.0;
                for (int ti = 0; ti < updatedTurbines.Count; ti++)
                {
                    var u = updatedTurbines[ti];
                    if (u.OperationalState == TurbineOperationalState.CURTAILMENT
                        && u.ActivePowerMw <= 0.01
                        && prevById.TryGetValue(u.TurbineId, out var prevUnit)
                        && prevUnit.ActivePowerMw > 0.01)
                    {
                        curtailingPrevMw += prevUnit.ActivePowerMw;
                    }
                }

                if (curtailingPrevMw > ppcSafeRampStepMw + 0.01)
                {
                    double targetRemainingMw = Math.Max(0.0, curtailingPrevMw - ppcSafeRampStepMw);
                    double retainRatio = Math.Clamp(targetRemainingMw / curtailingPrevMw, 0.0, 1.0);
                    for (int ti = 0; ti < updatedTurbines.Count; ti++)
                    {
                        var u = updatedTurbines[ti];
                        if (u.OperationalState != TurbineOperationalState.CURTAILMENT
                            || u.ActivePowerMw > 0.01
                            || !prevById.TryGetValue(u.TurbineId, out var prevUnit)
                            || prevUnit.ActivePowerMw <= 0.01)
                        {
                            continue;
                        }

                        double nextMw = Math.Round(prevUnit.ActivePowerMw * retainRatio, 3);
                        double progressToStop = Math.Clamp(1.0 - (nextMw / Math.Max(0.1, u.RatedPowerMw)), 0.0, 1.0);
                        double nextPitch = Math.Round(Math.Clamp(2.5 + (progressToStop * 73.5), 2.5, 76.0), 1);
                        double nextRpm = Math.Round(Math.Max(0.8, prevUnit.SafeTelemetry.RotorRpm * retainRatio), 2);
                        var tel = u.SafeTelemetry;
                        updatedTurbines[ti] = u with
                        {
                            OperationalState = TurbineOperationalState.CURTAILMENT,
                            ActivePowerMw = nextMw,
                            Telemetry = tel with
                            {
                                PitchAngleDeg = nextPitch,
                                RotorRpm = nextRpm
                            }
                        };
                    }
                }
            }

            // 2) Smooth PPC upward ramp-rate limiter (e.g., resuming after Shadow Flicker, Wildlife, or AGC curtailment)
            double prevFleetMw = prevFleet.Turbines.Sum(static t => t.ActivePowerMw);
            double desiredFleetMw = updatedTurbines.Sum(static t => t.ActivePowerMw);
            if (desiredFleetMw - prevFleetMw > ppcSafeRampStepMw + 0.01)
            {
                double totalIncreaseMw = 0.0;
                for (int ti = 0; ti < updatedTurbines.Count; ti++)
                {
                    var u = updatedTurbines[ti];
                    double prevMw = prevById.TryGetValue(u.TurbineId, out var prevUnit) ? prevUnit.ActivePowerMw : 0.0;
                    if (u.ActivePowerMw > prevMw + 0.001)
                    {
                        totalIncreaseMw += (u.ActivePowerMw - prevMw);
                    }
                }

                if (totalIncreaseMw > 0.001)
                {
                    double excessIncreaseMw = (desiredFleetMw - prevFleetMw) - ppcSafeRampStepMw;
                    double allowedIncreaseRatio = Math.Clamp(1.0 - (excessIncreaseMw / totalIncreaseMw), 0.0, 1.0);
                    for (int ti = 0; ti < updatedTurbines.Count; ti++)
                    {
                        var u = updatedTurbines[ti];
                        double prevMw = prevById.TryGetValue(u.TurbineId, out var prevUnit) ? prevUnit.ActivePowerMw : 0.0;
                        if (u.ActivePowerMw <= prevMw + 0.001)
                        {
                            continue;
                        }

                        double rampedMw = Math.Round(prevMw + ((u.ActivePowerMw - prevMw) * allowedIncreaseRatio), 3);
                        double powerRatio = Math.Clamp(rampedMw / Math.Max(0.1, u.ActivePowerMw), 0.0, 1.0);
                        var tel = u.SafeTelemetry;
                        double rampedPitch = Math.Round(Math.Clamp(tel.PitchAngleDeg + ((1.0 - powerRatio) * 28.0), 2.5, 76.0), 1);
                        updatedTurbines[ti] = u with
                        {
                            ActivePowerMw = rampedMw,
                            Telemetry = tel with { PitchAngleDeg = rampedPitch }
                        };
                    }
                }
            }
        }

        // BL-047: PPC Active Power Regulation — smoothly derate spinning turbines via pitch-to-feather
        // when fleet output exceeds EffectivePoiCapMw (never abruptly tripping units offline!).
        if (plantSlice.ActiveCurtailmentCause != CurtailmentCause.NONE
            && plantSlice.EffectivePoiCapMw >= 0.0
            && updatedTurbines.Count > 0)
        {
            double fleetActiveMw = updatedTurbines.Sum(static t => t.ActivePowerMw);
            if (fleetActiveMw > plantSlice.EffectivePoiCapMw + 0.05)
            {
                double ratio = Math.Clamp(plantSlice.EffectivePoiCapMw / fleetActiveMw, 0.0, 1.0);
                for (int ti = 0; ti < updatedTurbines.Count; ti++)
                {
                    var u = updatedTurbines[ti];
                    if (u.ActivePowerMw <= 0.01
                        || u.OperationalState is TurbineOperationalState.FAULT_TRIP or TurbineOperationalState.LOTO_MAINTENANCE)
                    {
                        continue;
                    }

                    var tel = u.SafeTelemetry;
                    double targetPitch = Math.Round(Math.Clamp(2.5 + ((1.0 - ratio) * 21.5), 2.5, 28.0), 1);
                    updatedTurbines[ti] = u with
                    {
                        OperationalState = TurbineOperationalState.CURTAILMENT,
                        ActivePowerMw = Math.Round(u.ActivePowerMw * ratio, 3),
                        Telemetry = tel with { PitchAngleDeg = targetPitch }
                    };
                }
            }
        }

        // BL-041: Commission any newly constructed turbines emitted by WorkFleetEmergencyEngine (zero cross-engine imports!).
        foreach (var ev in input.IncomingEvents.Where(static e => e.EventType == "TURBINE_COMMISSIONED"))
        {
            if (ev.Metadata is null) continue;
            string turbineId = ev.Metadata.TryGetValue("turbineId", out var tid) && !string.IsNullOrWhiteSpace(tid)
                ? tid
                : (ev.TargetEntityId ?? string.Empty);
            if (string.IsNullOrWhiteSpace(turbineId)
                || updatedTurbines.Any(t => string.Equals(t.TurbineId, turbineId, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            string modelId = ev.Metadata.TryGetValue("modelId", out var mid) && !string.IsNullOrWhiteSpace(mid)
                ? mid
                : "geared-dfig-3mw";
            string feederId = ev.Metadata.TryGetValue("feederId", out var fid) && !string.IsNullOrWhiteSpace(fid)
                ? fid
                : "FDR-001";
            double posX = ev.Metadata.TryGetValue("posX", out var px)
                && double.TryParse(px, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double parsedX)
                ? parsedX : 0.0;
            double posY = ev.Metadata.TryGetValue("posY", out var py)
                && double.TryParse(py, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double parsedY)
                ? parsedY : 0.0;

            TurbineModelPreset? model = _turbineModels is not null && _turbineModels.TryGetValue(modelId, out var m)
                ? m
                : _turbineModels?.Values.FirstOrDefault();

            var archetype = model?.Archetype ?? DrivetrainArchetype.GEARED_DFIG;
            var modelCaps = model?.EffectiveCapabilities ?? TurbineModelCapabilities.DefaultFor(archetype);
            double ratedMw = model?.RatedPowerMw ?? 3.0;
            int currentDay = Math.Max(1, weather.DayNumber);
            var initialSensors = SensorCatalog.CreateDefaultTurbineSensors(turbineId, archetype, currentDay, modelCaps);

            // Contractor installs the turbine parked, breaker OPEN, and in LOTO; operator removes LOTO and spins up to bring online.
            updatedTurbines.Add(new TurbineUnitState(
                TurbineId: turbineId,
                ModelId: model?.ModelId ?? modelId,
                Archetype: archetype,
                FeederId: feederId,
                Position: new Point2D(posX, posY),
                OperationalState: TurbineOperationalState.LOTO_MAINTENANCE,
                ActivePowerMw: 0.0,
                DerateCapPct: 100.0,
                BreakerClosed: false,
                HousingSealIntegrityPct: 100.0,
                PlcHeartbeatOk: true,
                NacelleMoistureAlert: false,
                LockoutReasons: TurbineLockoutReason.Loto | TurbineLockoutReason.OperatorParked,
                RotorDiameterM: model?.RotorDiameterM ?? 127.0,
                RatedPowerMw: ratedMw,
                OverallHealthPct: 100.0,
                LastServiceDay: currentDay,
                LastServiceMinuteOfDay: Math.Clamp(weather.MinuteOfDay, 0, 1439),
                Telemetry: TurbineComponentTelemetry.Default with { RotorRpm = 0.0, PitchAngleDeg = 88.0, HoldingBrakeEngaged = true, CableTwistTurns = 0.0, YawAngleDeg = weather.WindDirectionDeg },
                OperatingHours: 0.0,
                LastComplianceInspectionDay: currentDay,
                NextComplianceDueDay: currentDay + ComplianceIntervalDays,
                Sensors: initialSensors));
            nextTurbinesInternal[turbineId] = TurbineInternalState.Default;
        }

        // BL-060: Upgrade existing commissioned turbine in-place upon TURBINE_REPOWERED, resetting pad wear and
        // cleanly migrating 4-tier OT/SCADA controllers and single-value physical sensors if drivetrain archetype changed.
        foreach (var ev in input.IncomingEvents.Where(static e => e.EventType == "TURBINE_REPOWERED"))
        {
            if (ev.Metadata is null) continue;
            string turbineId = ev.Metadata.TryGetValue("turbineId", out var tid) && !string.IsNullOrWhiteSpace(tid)
                ? tid
                : (ev.TargetEntityId ?? string.Empty);
            int idx = updatedTurbines.FindIndex(t => string.Equals(t.TurbineId, turbineId, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) continue;

            string modelId = ev.Metadata.TryGetValue("modelId", out var mid) && !string.IsNullOrWhiteSpace(mid)
                ? mid
                : updatedTurbines[idx].ModelId;

            TurbineModelPreset? model = _turbineModels is not null && _turbineModels.TryGetValue(modelId, out var m)
                ? m
                : _turbineModels?.Values.FirstOrDefault();

            var prevUnit = updatedTurbines[idx];
            var archetype = model?.Archetype ?? prevUnit.Archetype;
            var modelCaps = model?.EffectiveCapabilities ?? TurbineModelCapabilities.DefaultFor(archetype);
            double ratedMw = model?.RatedPowerMw ?? prevUnit.RatedPowerMw;
            double rotorDiameterM = model?.RotorDiameterM ?? prevUnit.RotorDiameterM;
            int currentDay = Math.Max(1, weather.DayNumber);
            var migratedSensors = SensorCatalog.CreateDefaultTurbineSensors(prevUnit.TurbineId, archetype, currentDay, modelCaps);

            // Contractor hands over repowered turbine parked, breaker OPEN, and in LOTO; operator removes LOTO and spins up to bring online.
            updatedTurbines[idx] = new TurbineUnitState(
                TurbineId: prevUnit.TurbineId,
                ModelId: model?.ModelId ?? modelId,
                Archetype: archetype,
                FeederId: prevUnit.FeederId,
                Position: prevUnit.Position,
                OperationalState: TurbineOperationalState.LOTO_MAINTENANCE,
                ActivePowerMw: 0.0,
                DerateCapPct: 100.0,
                BreakerClosed: false,
                HousingSealIntegrityPct: 100.0,
                PlcHeartbeatOk: true,
                NacelleMoistureAlert: false,
                LockoutReasons: TurbineLockoutReason.Loto | TurbineLockoutReason.OperatorParked,
                RotorDiameterM: rotorDiameterM,
                RatedPowerMw: ratedMw,
                OverallHealthPct: 100.0,
                WindExposureTier: prevUnit.WindExposureTier,
                LastServiceDay: currentDay,
                LastServiceMinuteOfDay: Math.Clamp(weather.MinuteOfDay, 0, 1439),
                Telemetry: TurbineComponentTelemetry.Default with { RotorRpm = 0.0, PitchAngleDeg = 88.0, HoldingBrakeEngaged = true, CableTwistTurns = 0.0, YawAngleDeg = weather.WindDirectionDeg },
                OperatingHours: 0.0,
                LastComplianceInspectionDay: currentDay,
                NextComplianceDueDay: currentDay + ComplianceIntervalDays,
                PitchAlgorithm: prevUnit.PitchAlgorithm,
                Sensors: migratedSensors,
                SecurityPacs: TurbineSecurityPacsState.Default,
                BladeHeaterMode: modelCaps.HasBladeHeaterSystem ? prevUnit.BladeHeaterMode : BladeHeaterMode.OFF,
                BladeHeaterRuntimeHours: 0.0,
                BladeHeaterHoursSinceService: 0.0,
                BladeHeaterLastCheckedDay: currentDay,
                BladeHeaterFaulted: false,
                HvacRecirculationMode: modelCaps.NacelleCoolingType == NacelleCoolingType.PASSIVE_VENT ? HvacRecirculationMode.FRESH_AIR : prevUnit.HvacRecirculationMode,
                HvacCoolingMode: modelCaps.NacelleCoolingType == NacelleCoolingType.ACTIVE_HVAC_CHILLER ? prevUnit.HvacCoolingMode : HvacCoolingMode.ECO_OFF,
                AmbientThermalDeratePct: 0.0,
                HvacDrawMw: 0.0,
                HvacRuntimeHours: 0.0,
                HvacHoursSinceLastService: 0.0,
                HvacLastCheckedDay: currentDay,
                HvacCoolingFaulted: false,
                HvacDamperJammed: false,
                LastLpsCheckDay: currentDay,
                CustomName: prevUnit.CustomName);
            nextTurbinesInternal[prevUnit.TurbineId] = TurbineInternalState.Default;
        }

        var nextFleet = input.ReadOnlyWorld.TurbineFleet with
        {
            Tick = input.Tick,
            Turbines = updatedTurbines,
            FleetAutomation = fleetAutomation
        };

        return new EngineTickOutput(
            ModuleId: ModuleId,
            OwnerEngine: EngineId,
            ProducedAtTick: input.Tick,
            DeliverAtTick: input.Tick + SimulatedLatencyTicks,
            StatePatch: world => world with
            {
                TurbineFleet = nextFleet,
                DomainInternal = world.SafeDomainInternal with
                {
                    Tick = input.Tick,
                    Turbines = nextTurbinesInternal
                }
            },
            EmittedEvents: events,
            ChildSupervisionRecords: childSupervision);
    }

    private TurbineModelCapabilities ResolveModelCapabilities(string modelId, DrivetrainArchetype archetype) =>
        _turbineModels is not null && _turbineModels.TryGetValue(modelId, out var preset)
            ? preset.EffectiveCapabilities
            : TurbineModelCapabilities.DefaultFor(archetype);

    private static IReadOnlyList<CommandEnvelope> ResolveCommandsForTurbine(
        IReadOnlyList<CommandEnvelope> allCommands,
        List<CommandEnvelope>? globalCommands,
        Dictionary<string, List<CommandEnvelope>>? commandsByTurbine,
        string turbineId)
    {
        if (allCommands.Count == 0)
        {
            return Array.Empty<CommandEnvelope>();
        }

        List<CommandEnvelope>? targeted = null;
        commandsByTurbine?.TryGetValue(turbineId, out targeted);

        if (globalCommands is null)
        {
            return targeted is not null ? targeted : Array.Empty<CommandEnvelope>();
        }

        if (targeted is null)
        {
            return globalCommands;
        }

        // Preserve original command ordering when both global and targeted commands exist this tick.
        var merged = new List<CommandEnvelope>(globalCommands.Count + targeted.Count);
        for (int i = 0; i < allCommands.Count; i++)
        {
            var cmd = allCommands[i];
            if (cmd.TargetEntityId is null || cmd.TargetEntityId == turbineId)
            {
                merged.Add(cmd);
            }
        }
        return merged;
    }

    private static string MapSubsystemIdToControllerModuleId(string turbineId, string subsystemId) => subsystemId switch
    {
        "drivetrain-gearbox" => TurbineControllerIds.For(turbineId).IoDrvt,
        "rotor-blades-pitch" => TurbineControllerIds.For(turbineId).PlcPtch,
        "generator-stator" => TurbineControllerIds.For(turbineId).IoGenr,
        "braking-speed" => TurbineControllerIds.For(turbineId).IoBrak,
        "yaw-tower-nacelle" => TurbineControllerIds.For(turbineId).PlcYawn,
        "nacelle-housing-env" => TurbineControllerIds.For(turbineId).IoNenv,
        "converter-electrical" => TurbineControllerIds.For(turbineId).PlcConv,
        "cms-ancillary" => TurbineControllerIds.For(turbineId).RtuCms,
        _ => $"{turbineId}-{subsystemId}"
    };

    private async Task<(SubsystemTickOutput? Output, SubsystemSupervisionRecord Record, EventEnvelope? FaultEvent)> RunSubsystemIsolatedAsync(
        ISubsystemModule module,
        EngineTickInput engineInput,
        TurbineUnitState turbine,
        TurbineWindSample localWind,
        IReadOnlyList<CommandEnvelope> turbineCommands,
        CancellationToken parentToken)
    {
        string scopedModuleId = MapSubsystemIdToControllerModuleId(turbine.TurbineId, module.SubsystemId);
        ISeededRng moduleRng = module is PassiveSubsystemModule
            ? engineInput.Rng
            : engineInput.Rng.DeriveSubstream($"{turbine.TurbineId}-{module.SubsystemId}");
        var subInput = new SubsystemTickInput(
            Tick: engineInput.Tick,
            TurbineId: turbine.TurbineId,
            CurrentTurbine: turbine,
            LocalWind: localWind,
            Commands: turbineCommands,
            IncomingEvents: engineInput.IncomingEvents,
            Rng: moduleRng,
            IsOrchestratedInbox: engineInput.IsOrchestratedInbox);

        try
        {
            Task<SubsystemTickOutput> task = module.ExecuteTickAsync(subInput, parentToken);
            SubsystemTickOutput output;
            if (task.IsCompletedSuccessfully)
            {
                // Synchronous in-process fast-path: zero timer-backed CancellationTokenSource or Task.WaitAsync allocations.
                output = task.Result;
            }
            else if (task.IsCompleted)
            {
                output = await task.ConfigureAwait(false);
            }
            else
            {
                output = _enforceSubmoduleWatchdog
                    ? await task.WaitAsync(module.WatchdogTimeout, parentToken).ConfigureAwait(false)
                    : await task.ConfigureAwait(false);
            }

            var okRecord = new SubsystemSupervisionRecord(
                ModuleId: scopedModuleId,
                OwnerEngine: EngineId.TURBINE_SUBSYSTEMS,
                CriticalityTier: module.CriticalityTier,
                HealthState: SupervisionHealthState.ONLINE,
                SimulatedLatencyTicks: module.SimulatedLatencyTicks,
                LastHeartbeatTick: engineInput.Tick,
                ConsecutiveFaultCount: 0,
                LastFaultSummary: null);

            return (output, okRecord, null);
        }
        catch (TimeoutException ex)
        {
            return BuildSubmoduleFault(module, scopedModuleId, turbine.TurbineId, engineInput.Tick, SupervisionHealthState.COMMS_LOSS, "SYS-902", ex.Message, ex);
        }
        catch (OperationCanceledException ex) when (!parentToken.IsCancellationRequested)
        {
            return BuildSubmoduleFault(module, scopedModuleId, turbine.TurbineId, engineInput.Tick, SupervisionHealthState.COMMS_LOSS, "SYS-902", "Subsystem watchdog timeout.", ex);
        }
        catch (Exception ex) when (ex is not KernelCriticalException)
        {
            return BuildSubmoduleFault(module, scopedModuleId, turbine.TurbineId, engineInput.Tick, SupervisionHealthState.WATCHDOG_FAULT, "SYS-901", ex.Message, ex);
        }
    }

    private static (SubsystemTickOutput?, SubsystemSupervisionRecord, EventEnvelope?) BuildSubmoduleFault(
        ISubsystemModule module,
        string scopedModuleId,
        string turbineId,
        long tick,
        SupervisionHealthState state,
        string alarmCode,
        string detail,
        Exception ex)
    {
        if (module.CriticalityTier == CriticalityTier.TIER_0_KERNEL_CRITICAL)
        {
            throw new KernelCriticalException(scopedModuleId, detail, ex);
        }

        string safeSummary = detail.Length > 200 ? detail[..200] : detail;
        var record = new SubsystemSupervisionRecord(
            ModuleId: scopedModuleId,
            OwnerEngine: EngineId.TURBINE_SUBSYSTEMS,
            CriticalityTier: module.CriticalityTier,
            HealthState: state,
            SimulatedLatencyTicks: module.SimulatedLatencyTicks,
            LastHeartbeatTick: Math.Max(0, tick - 1),
            ConsecutiveFaultCount: 1,
            LastFaultSummary: safeSummary);

        var faultEvent = new EventEnvelope(
            EventId: $"subfault-{scopedModuleId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: turbineId,
            EventType: state == SupervisionHealthState.COMMS_LOSS ? "SUBSYSTEM_COMMS_LOSS" : "SUBSYSTEM_WATCHDOG_FAULT",
            Severity: AlarmSeverity.CRITICAL,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: alarmCode,
            Summary: $"{turbineId}: Subsystem '{module.SubsystemId}' fault. {safeSummary}",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = $"SCADA Watchdog Monitor ({scopedModuleId})",
                ["subsystem"] = module.SubsystemId
            });

        return (null, record, faultEvent);
    }

    private static void ClearRecoveredTurbineHysteresisLatches(ref TurbineInternalState internalState, TurbineUnitState turbine)
    {
        uint mask = internalState.AlarmHysteresisMask;
        if (mask == 0u) return;

        var tel = turbine.SafeTelemetry;
        AlarmHysteresis.ClearIfAtOrBelow(ref mask, (uint)TurbineAlarmHysteresisFlags.StatorWarn, tel.StatorWindingTempC, 90.0);
        AlarmHysteresis.ClearIfAtOrBelow(ref mask, (uint)TurbineAlarmHysteresisFlags.StatorDerate, tel.StatorWindingTempC, TurbineSensorDescriptors.StatorTempDerateC - 5.0);
        AlarmHysteresis.ClearIfAtOrBelow(ref mask, (uint)TurbineAlarmHysteresisFlags.StatorTrip, tel.StatorWindingTempC, 100.0);
        AlarmHysteresis.ClearIfAtOrBelow(ref mask, (uint)TurbineAlarmHysteresisFlags.ConvWarn, tel.ConverterTempC, 77.0);
        AlarmHysteresis.ClearIfAtOrBelow(ref mask, (uint)TurbineAlarmHysteresisFlags.ConvDerate, tel.ConverterTempC, TurbineSensorDescriptors.ConverterTempDerateC - 5.0);
        AlarmHysteresis.ClearIfAtOrBelow(ref mask, (uint)TurbineAlarmHysteresisFlags.ConvTrip, tel.ConverterTempC, 86.0);
        AlarmHysteresis.ClearIfAtOrBelow(ref mask, (uint)TurbineAlarmHysteresisFlags.AmbientDerate, turbine.AmbientThermalDeratePct, 0.0);
        AlarmHysteresis.ClearIfAtOrBelow(ref mask, (uint)TurbineAlarmHysteresisFlags.IntakeFouling, turbine.IntakeFilterFoulingPct, 35.0);
        AlarmHysteresis.ClearIfAtOrAbove(ref mask, (uint)TurbineAlarmHysteresisFlags.CoolerTopDeltaT, tel.CoolerTopDeltaTC, 6.5);
        AlarmHysteresis.ClearIfAtOrBelow(ref mask, (uint)TurbineAlarmHysteresisFlags.VibWarn, tel.GearboxVibrationMmS, TurbineSensorDescriptors.DrivetrainVibWarningMmS - 0.45);
        AlarmHysteresis.ClearIfAtOrBelow(ref mask, (uint)TurbineAlarmHysteresisFlags.NoiseWarn, tel.AcousticNoiseDba, 97.5);
        AlarmHysteresis.ClearIfAtOrBelow(ref mask, (uint)TurbineAlarmHysteresisFlags.YawAmbientWarn, tel.NacelleAmbientTempC, TurbineSensorDescriptors.NacelleAmbientTempWarningC - 4.0);
        AlarmHysteresis.ClearIfAtOrBelow(ref mask, (uint)TurbineAlarmHysteresisFlags.YawMotorWarn, tel.YawMotorTempC, TurbineSensorDescriptors.YawMotorTempWarningC - 7.0);
        AlarmHysteresis.ClearIfAtOrBelow(ref mask, (uint)TurbineAlarmHysteresisFlags.YawMotorTrip, tel.YawMotorTempC, YawMotorThermalRecoveryC);
        AlarmHysteresis.ClearIfAtOrBelow(ref mask, (uint)TurbineAlarmHysteresisFlags.GearOilDebris, tel.OilDebrisPpm, 55.0);
        AlarmHysteresis.ClearIfAtOrBelow(ref mask, (uint)TurbineAlarmHysteresisFlags.BladeIceWarn, turbine.BladeIceAccumulationPct, TurbineSensorDescriptors.BladeIceWarningPct - 5.0);
        AlarmHysteresis.ClearIfAtOrBelow(ref mask, (uint)TurbineAlarmHysteresisFlags.BladeIceCrit, turbine.BladeIceAccumulationPct, TurbineSensorDescriptors.BladeIceCriticalPct - 7.0);

        if (mask != internalState.AlarmHysteresisMask)
        {
            internalState = internalState with { AlarmHysteresisMask = mask };
        }
    }

}

public static class DefaultSubsystemFactory
{
    public static IReadOnlyList<ISubsystemModule> CreateDefault() =>
    [
        new PassiveSubsystemModule("rotor-blades-pitch", simulatedLatencyTicks: 0),
        new PassiveSubsystemModule("drivetrain-gearbox", simulatedLatencyTicks: 0),
        new PassiveSubsystemModule("generator-stator", simulatedLatencyTicks: 0),
        new PassiveSubsystemModule("braking-speed", simulatedLatencyTicks: 0),
        new PassiveSubsystemModule("yaw-tower-nacelle", simulatedLatencyTicks: 0),
        new PassiveSubsystemModule("nacelle-housing-env", simulatedLatencyTicks: 0),
        new ConverterElectricalSubsystemModule(),
        new PassiveSubsystemModule("cms-ancillary", simulatedLatencyTicks: 1)
    ];
}

public sealed class PassiveSubsystemModule : ISubsystemModule
{
    public string SubsystemId { get; }
    public CriticalityTier CriticalityTier => CriticalityTier.TIER_2_SUBSYSTEM_SUPERVISED;
    public int SimulatedLatencyTicks { get; }
    public TimeSpan WatchdogTimeout => TimeSpan.FromMilliseconds(500);

    public PassiveSubsystemModule(string subsystemId, int simulatedLatencyTicks = 0)
    {
        SubsystemId = subsystemId;
        SimulatedLatencyTicks = simulatedLatencyTicks;
    }

    public Task<SubsystemTickOutput> ExecuteTickAsync(SubsystemTickInput input, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new SubsystemTickOutput(
            SubsystemId: SubsystemId,
            TurbineId: input.TurbineId,
            ProducedAtTick: input.Tick,
            DeliverAtTick: input.Tick + SimulatedLatencyTicks,
            TurbinePatch: null,
            EmittedEvents: Array.Empty<EventEnvelope>()));
    }
}

/// <summary>
/// Translates internal cross-system fault injection events (e.g., from Chaos Engine)
/// into authentic SCADA electrical ground-fault trips without exposing hidden root causes.
/// </summary>
public sealed class ConverterElectricalSubsystemModule : ISubsystemModule
{
    public string SubsystemId => "converter-electrical";
    public CriticalityTier CriticalityTier => CriticalityTier.TIER_2_SUBSYSTEM_SUPERVISED;
    public int SimulatedLatencyTicks => 0;
    public TimeSpan WatchdogTimeout => TimeSpan.FromMilliseconds(500);

    public Task<SubsystemTickOutput> ExecuteTickAsync(SubsystemTickInput input, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Support opt-in debug watchdog crash injection to test real bulkhead fault isolation live in SCADA.
        bool debugWatchdogCrash = input.Commands.Any(c =>
            c.CommandType == CommandType.DEBUG_INJECT_TURBINE_FAULT
            && (c.TargetEntityId is null || c.TargetEntityId == input.TurbineId)
            && c.Payload.TryGetValue("faultType", out string? ft)
            && string.Equals(ft, "WATCHDOG_CRASH", StringComparison.OrdinalIgnoreCase));

        if (debugWatchdogCrash)
        {
            throw new InvalidOperationException($"Debug-injected converter PLC watchdog fault on {input.TurbineId}.");
        }

        // Support opt-in debug PLC comms-loss injection to exercise COMMS_LOSS cascades & reboot recovery.
        bool debugPlcCommsLoss = input.Commands.Any(c =>
            c.CommandType == CommandType.DEBUG_INJECT_TURBINE_FAULT
            && (c.TargetEntityId is null || c.TargetEntityId == input.TurbineId)
            && c.Payload.TryGetValue("faultType", out string? ft)
            && string.Equals(ft, "PLC_COMMS_LOSS", StringComparison.OrdinalIgnoreCase));

        if (debugPlcCommsLoss)
        {
            throw new TimeoutException($"Debug-injected converter PLC comms loss on {input.TurbineId}.");
        }

        var trigger = input.IncomingEvents.FirstOrDefault(e =>
            input.IsFreshEvent(e)
            && e.Visibility == EventVisibility.INTERNAL_BUS_ONLY
            && e.EventType == "INTERNAL_GROUND_FAULT_TRIGGER"
            && string.Equals(e.TargetEntityId, input.TurbineId, StringComparison.OrdinalIgnoreCase));

        if (trigger is null)
        {
            return Task.FromResult(new SubsystemTickOutput(
                SubsystemId,
                input.TurbineId,
                input.Tick,
                input.Tick,
                null,
                Array.Empty<EventEnvelope>()));
        }

        string alarmCode = trigger.Metadata is not null && trigger.Metadata.TryGetValue("alarmCode", out string? code)
            ? code
            : "ELEC-402";
        string alarmText = trigger.Metadata is not null && trigger.Metadata.TryGetValue("scadaAlarmText", out string? text)
            ? text
            : "ELECTRICAL GROUND/INSULATION FAULT: PROTECTIVE TRIP";

        bool triggerMoisture = trigger.Metadata is not null
            && trigger.Metadata.TryGetValue("triggerMoistureSensor", out string? rawMoist)
            && string.Equals(rawMoist, "true", StringComparison.OrdinalIgnoreCase);

        bool moistWasAlert = input.CurrentTurbine.NacelleMoistureAlert;
        bool moistSensorHealthy = IsTurbineSensorHealthy(input.CurrentTurbine, TurbineSensorIds.For(input.TurbineId).MoistPrb);

        var events = new List<EventEnvelope>(2)
        {
            new(
                EventId: $"elec402-{input.TurbineId}-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: input.TurbineId,
                EventType: "TURBINE_GROUND_FAULT_TRIP",
                Severity: AlarmSeverity.CRITICAL,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: alarmCode,
                Summary: $"{input.TurbineId}: {alarmText} Breaker open.",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = $"Converter Ground-Fault Relay (IED-04 @ {input.TurbineId})",
                    ["subsystem"] = "CONVERTER_ELECTRICAL"
                })
        };

        if (triggerMoisture && !moistWasAlert && moistSensorHealthy)
        {
            events.Add(new EventEnvelope(
                EventId: $"moist201-{input.TurbineId}-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: input.TurbineId,
                EventType: "NACELLE_MOISTURE_INGRESS_ALERT",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "MOIST-201",
                Summary: $"{input.TurbineId}: Nacelle moisture ingress detected. Enclosure condensation risk.",
                Metadata: new Dictionary<string, string>
                {
                    ["controllerModuleId"] = TurbineControllerIds.For(input.TurbineId).IoNenv,
                    ["sensorSource"] = TurbineSensorIds.For(input.TurbineId).MoistPrb
                }));
        }

        return Task.FromResult(new SubsystemTickOutput(
            SubsystemId,
            input.TurbineId,
            input.Tick,
            input.Tick,
            t => t with
            {
                GroundFaultAlarm = true,
                BreakerClosed = false,
                NacelleMoistureAlert = triggerMoisture ? true : t.NacelleMoistureAlert
            },
            events));
    }

    internal static bool IsTurbineSensorHealthy(TurbineUnitState turbine, string sensorId)
    {
        if (turbine.Sensors is not { Count: > 0 }) return true;
        for (int i = 0; i < turbine.Sensors.Count; i++)
        {
            var s = turbine.Sensors[i];
            if (string.Equals(s.SensorId, sensorId, StringComparison.OrdinalIgnoreCase))
            {
                return s.IsOnline;
            }
        }
        return true;
    }
}
