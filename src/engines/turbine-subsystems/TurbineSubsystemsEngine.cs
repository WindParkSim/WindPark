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
public sealed class TurbineSubsystemsEngine : ISimulationEngine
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
        _subsystems = (subsystems ?? DefaultSubsystemFactory.CreateDefault()).ToList();
        _turbineModels = turbineModels;
        SimulatedLatencyTicks = simulatedLatencyTicks;
        WatchdogTimeout = watchdogTimeout ?? TimeSpan.FromSeconds(3);
        _enforceSubmoduleWatchdog = enforceSubmoduleWatchdog;
    }

    public async Task<EngineTickOutput> ExecuteTickAsync(EngineTickInput input, CancellationToken cancellationToken)
    {
        var events = new List<EventEnvelope>();
        var childSupervision = new List<SubsystemSupervisionRecord>();
        var updatedTurbines = new List<TurbineUnitState>(input.ReadOnlyWorld.TurbineFleet.Turbines.Count);
        var weather = input.ReadOnlyWorld.WeatherSite;
        bool parkTurbinesNow = input.IncomingEvents.Any(static e => e.EventType == "INTERNAL_PLANT_EMERGENCY_PARK_TURBINES")
            || input.Commands.Any(static c => c.CommandType == CommandType.PLANT_EMERGENCY_STOP);
        bool normalizeControlsNow = input.IncomingEvents.Any(static e => e.EventType == "INTERNAL_PLANT_EMERGENCY_NORMALIZE_CONTROLS");
        bool plantEmergencyActive = input.ReadOnlyWorld.PlantBessGrid.PlantEmergencyActive || parkTurbinesNow;

        foreach (var turbine in input.ReadOnlyWorld.TurbineFleet.Turbines)
        {
            var localWind = weather.TurbineWindSamples.TryGetValue(turbine.TurbineId, out var sample)
                ? sample
                : new TurbineWindSample(weather.FreeStreamWindSpeedMps, 0.0, 0.1, 0.0);

            var caps = ResolveModelCapabilities(turbine.ModelId, turbine.Archetype);

            // Apply LOTO / Work-Order completion events and operator commands targeting this turbine before subsystems run.
            TurbineUnitState workingTurbine = ApplyLifecycleEventsAndCommands(turbine, input, weather, events, caps);

            // BL-081 Step 5: Controlled Plant Emergency Spin-Down / Park (zero E-Stop lockout, zero yaw change, strict LOTO preservation).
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
                            TransitionPhase = TurbineTransitionPhase.NONE,
                            TransitionTicksRemaining = 0
                        };
                    }
                    else if (workingTurbine.TransitionPhase is not (TurbineTransitionPhase.SPINNING_DOWN_PITCH or TurbineTransitionPhase.SPINNING_DOWN_BREAKER or TurbineTransitionPhase.SPINNING_DOWN_BRAKE))
                    {
                        workingTurbine = workingTurbine with
                        {
                            BreakerClosed = false,
                            TransitionPhase = TurbineTransitionPhase.SPINNING_DOWN_PITCH,
                            TransitionTicksRemaining = 2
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

            var activeModules = _subsystems
                .Where(m => !(workingTurbine.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS && m.SubsystemId == "drivetrain-gearbox"))
                .ToList();

            var moduleTasks = activeModules.Select(module => RunSubsystemIsolatedAsync(
                module,
                input,
                workingTurbine,
                localWind,
                cancellationToken)).ToArray();

            var results = await Task.WhenAll(moduleTasks).ConfigureAwait(false);

            TurbineUnitState nextTurbine = workingTurbine;
            bool anySubsystemFaulted = false;

            foreach (var r in results.OrderBy(static x => x.Record.ModuleId, StringComparer.Ordinal))
            {
                childSupervision.Add(r.Record);
                if (r.FaultEvent is not null)
                {
                    anySubsystemFaulted = true;
                    events.Add(r.FaultEvent);
                }

                if (r.Output?.TurbinePatch is not null)
                {
                    nextTurbine = r.Output.TurbinePatch(nextTurbine);
                }

                if (r.Output is not null)
                {
                    events.AddRange(r.Output.EmittedEvents);
                }
            }

            // Direct-Drive turbines omit the gearbox module but still track their Main Bearing Lube I/O Module.
            if (workingTurbine.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS)
            {
                childSupervision.Add(new SubsystemSupervisionRecord(
                    ModuleId: $"{workingTurbine.TurbineId}-IO-DRVT",
                    OwnerEngine: EngineId.TURBINE_SUBSYSTEMS,
                    CriticalityTier: CriticalityTier.TIER_2_SUBSYSTEM_SUPERVISED,
                    HealthState: workingTurbine.CatastrophicFailure ? SupervisionHealthState.DEGRADED : SupervisionHealthState.ONLINE,
                    SimulatedLatencyTicks: 0,
                    LastHeartbeatTick: input.Tick,
                    ConsecutiveFaultCount: 0,
                    LastFaultSummary: null));
            }

            if (nextTurbine.InspectionBoostTicksRemaining > 0)
            {
                nextTurbine = nextTurbine with { InspectionBoostTicksRemaining = nextTurbine.InspectionBoostTicksRemaining - 1 };
            }

            nextTurbine = EvaluateOperationalStateAndTelemetry(
                nextTurbine,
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
                plantEmergencyActive);

            nextTurbine = EvaluateStormYawBackupStep(
                nextTurbine,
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
        bool envCurtailmentActive = weather.WildlifeCurtailmentActive
            || (weather.ShadowFlickerWindowActive && weather.ShadowFlickerCurtailmentEnabled);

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

            updatedTurbines.Add(new TurbineUnitState(
                TurbineId: turbineId,
                ModelId: model?.ModelId ?? modelId,
                Archetype: archetype,
                FeederId: feederId,
                Position: new Point2D(posX, posY),
                OperationalState: TurbineOperationalState.NOMINAL,
                ActivePowerMw: 0.0,
                DerateCapPct: 100.0,
                LotoLocked: false,
                BreakerClosed: true,
                HousingSealIntegrityPct: 100.0,
                GroundFaultAlarm: false,
                PlcHeartbeatOk: true,
                NacelleMoistureAlert: false,
                RotorDiameterM: model?.RotorDiameterM ?? 127.0,
                RatedPowerMw: ratedMw,
                OverallHealthPct: 100.0,
                LastServiceDay: currentDay,
                LastServiceMinuteOfDay: Math.Clamp(weather.MinuteOfDay, 0, 1439),
                Telemetry: TurbineComponentTelemetry.Default,
                LastComplianceInspectionDay: currentDay,
                NextComplianceDueDay: currentDay + ComplianceIntervalDays,
                Sensors: initialSensors));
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

            updatedTurbines[idx] = new TurbineUnitState(
                TurbineId: prevUnit.TurbineId,
                ModelId: model?.ModelId ?? modelId,
                Archetype: archetype,
                FeederId: prevUnit.FeederId,
                Position: prevUnit.Position,
                OperationalState: TurbineOperationalState.NOMINAL,
                ActivePowerMw: 0.0,
                DerateCapPct: 100.0,
                LotoLocked: false,
                BreakerClosed: true,
                HousingSealIntegrityPct: 100.0,
                GroundFaultAlarm: false,
                PlcHeartbeatOk: true,
                NacelleMoistureAlert: false,
                ParkedByOperator: false,
                RotorDiameterM: rotorDiameterM,
                RatedPowerMw: ratedMw,
                OverallHealthPct: 100.0,
                WindExposureTier: prevUnit.WindExposureTier,
                LastServiceDay: currentDay,
                LastServiceMinuteOfDay: Math.Clamp(weather.MinuteOfDay, 0, 1439),
                Telemetry: TurbineComponentTelemetry.Default,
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
                LpsReceptorIntegrityPct: 100.0,
                CustomName: prevUnit.CustomName);
        }

        var nextFleet = input.ReadOnlyWorld.TurbineFleet with
        {
            Tick = input.Tick,
            Turbines = updatedTurbines
        };

        return new EngineTickOutput(
            ModuleId: ModuleId,
            OwnerEngine: EngineId,
            ProducedAtTick: input.Tick,
            DeliverAtTick: input.Tick + SimulatedLatencyTicks,
            StatePatch: world => world with { TurbineFleet = nextFleet },
            EmittedEvents: events,
            ChildSupervisionRecords: childSupervision);
    }

    private TurbineModelCapabilities ResolveModelCapabilities(string modelId, DrivetrainArchetype archetype) =>
        _turbineModels is not null && _turbineModels.TryGetValue(modelId, out var preset)
            ? preset.EffectiveCapabilities
            : TurbineModelCapabilities.DefaultFor(archetype);

    private static TurbineUnitState ApplyLifecycleEventsAndCommands(
        TurbineUnitState turbine,
        EngineTickInput input,
        WeatherSiteState weather,
        List<EventEnvelope> events,
        TurbineModelCapabilities? capabilities = null)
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
                else if (string.Equals(wCat, "MECHANICAL_ELECTRICAL_GLITCHES", StringComparison.OrdinalIgnoreCase)
                    && ev.Metadata.TryGetValue("wrenchId", out var pWid)
                    && string.Equals(pWid, "hydraulic-pitch-pressure-dip", StringComparison.OrdinalIgnoreCase))
                {
                    // BL-031: Hydraulic Pitch Accumulator Pressure Dip & Repeat-Trip Lockout Escalation
                    tel = current.SafeTelemetry;
                    double nextReserve = Math.Round(Math.Clamp(tel.PitchReservePct - 14.0, 20.0, 100.0), 1);
                    double nextDelta = Math.Round(Math.Clamp(tel.BladePitchDeltaDeg + 0.9, 0.15, 10.0), 2);
                    int nextTrips = current.PitchTripCount + 1;
                    double nextSeepage = Math.Round(Math.Clamp(current.PitchSealSeepageRate + 0.015, 0.0, 0.25), 4);
                    bool lockOut = current.PitchLockoutActive || nextTrips >= 3 || nextReserve <= 55.0 || nextDelta >= 3.0;

                    tel = tel with { PitchReservePct = nextReserve, BladePitchDeltaDeg = nextDelta };
                    current = current with
                    {
                        OperationalState = TurbineOperationalState.FAULT_TRIP,
                        BreakerClosed = false,
                        ActivePowerMw = 0.0,
                        PitchTripCount = nextTrips,
                        PitchLockoutActive = lockOut,
                        PitchSealSeepageRate = nextSeepage,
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
                            Summary: $"{current.TurbineId}: Pitch safety lockout engaged. Repeated pitch hydraulic trips ({nextTrips}x, reserve {nextReserve:F0}%, delta {nextDelta:F1}°). Remote restart blocked.",
                            Metadata: new Dictionary<string, string>
                            {
                                ["controllerModuleId"] = $"{current.TurbineId}-PLC-PTCH",
                                ["sensorId"] = $"{current.TurbineId}-PITCH-RESV",
                                ["sensorSource"] = $"Hub Pitch Backup Battery/Accumulator Reserve ({current.TurbineId}-PLC-PTCH)"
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
                            Summary: $"{current.TurbineId}: Hydraulic pitch accumulator pressure dip detected (trip #{nextTrips}, reserve {nextReserve:F0}%, blade delta {nextDelta:F1}°).",
                            Metadata: new Dictionary<string, string>
                            {
                                ["controllerModuleId"] = $"{current.TurbineId}-PLC-PTCH",
                                ["sensorId"] = $"{current.TurbineId}-PITCH-RESV",
                                ["sensorSource"] = $"Hub Pitch Backup Battery/Accumulator Reserve ({current.TurbineId}-PLC-PTCH)"
                            }));
                    }
                }
                else if (string.Equals(wCat, "MECHANICAL_ELECTRICAL_GLITCHES", StringComparison.OrdinalIgnoreCase)
                    && ev.Metadata.TryGetValue("wrenchId", out var yWid)
                    && string.Equals(yWid, "yaw-cable-twist-limit-hang", StringComparison.OrdinalIgnoreCase))
                {
                    // BL-030: Down-Tower Yaw Cable-Twist Limit Switch Hang (YAW-301)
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
                        Severity: AlarmSeverity.WARNING,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "YAW-301",
                        Summary: $"{current.TurbineId}: Down-tower yaw cable-twist limit switch hung at {stuckTwist:+0.00;-0.00} turns.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["controllerModuleId"] = $"{current.TurbineId}-PLC-YAWN",
                            ["sensorId"] = $"{current.TurbineId}-YAW-TWIST",
                            ["sensorSource"] = $"Yaw Cable Twist Counter ({current.TurbineId}-PLC-YAWN)"
                        }));
                }
                else if (string.Equals(wCat, "MECHANICAL_ELECTRICAL_GLITCHES", StringComparison.OrdinalIgnoreCase))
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
                        Severity: AlarmSeverity.WARNING,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: string.IsNullOrWhiteSpace(wCode) ? "TUR-205" : wCode,
                        Summary: $"{current.TurbineId}: {wText ?? "Transient mechanical/electrical protective trip initiated."}",
                        Metadata: new Dictionary<string, string> { ["sensorSource"] = $"Turbine Master PLC ({current.TurbineId}-PLC-MAIN)" }));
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
                    current = current with { SubsurfaceDelaminationLatent = true };
                }
                else if (string.Equals(eid, "yaw-brake-drag-heat-cascade", StringComparison.OrdinalIgnoreCase) && targetsThisUnit)
                {
                    // BL-006 Chain 1: Silent Yaw Brake Caliper Drag & Nacelle Heat Cascade
                    current = current with { YawBrakeDragActive = true };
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
                        Summary: $"{current.TurbineId}: Excessive rotor/drivetrain vibration trip ({tel.GearboxVibrationMmS:F1} mm/s). Protective shutdown initiated.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["controllerModuleId"] = $"{current.TurbineId}-RTU-CMS",
                            ["sensorId"] = $"{current.TurbineId}-VIB-MAIN",
                            ["sensorSource"] = $"Main Bearing & Rotor CMS Vibration ({current.TurbineId}-RTU-CMS)"
                        }));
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
                            Summary: $"{current.TurbineId}: High-load coupling/alignment vibration trip ({tel.GearboxVibrationMmS:F1} mm/s). Protective shutdown initiated.",
                            Metadata: new Dictionary<string, string>
                            {
                                ["controllerModuleId"] = $"{current.TurbineId}-RTU-CMS",
                                ["sensorId"] = $"{current.TurbineId}-VIB-MAIN",
                                ["sensorSource"] = $"Main Bearing & Coupling CMS Vibration ({current.TurbineId}-RTU-CMS)"
                            }));
                    }
                }
                else if (string.Equals(eid, "lightning-strike-lps-surge", StringComparison.OrdinalIgnoreCase) && targetsThisUnit)
                {
                    current = ApplyDirectLightningStrike(
                        current,
                        input.Tick,
                        input.Rng.DeriveSubstream($"{current.TurbineId}-lps-event"),
                        events);
                    tel = current.SafeTelemetry;
                }
                else if (string.Equals(eid, "pitch-backup-overspeed-crisis", StringComparison.OrdinalIgnoreCase) && targetsThisUnit)
                {
                    // BL-031: Pitch Backup Failure Crisis — severely degrades accumulator/ultracap reserve so high wind or blackout risks ROTOR-501 overspeed!
                    tel = current.SafeTelemetry;
                    double degradedReserve = Math.Min(tel.PitchReservePct, 52.0);
                    double degradedDelta = Math.Max(tel.BladePitchDeltaDeg, 1.8);
                    tel = tel with { PitchReservePct = degradedReserve, BladePitchDeltaDeg = degradedDelta };
                    current = current with
                    {
                        PitchSealSeepageRate = Math.Max(current.PitchSealSeepageRate, 0.02),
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
                        Summary: $"{current.TurbineId}: Pitch backup battery/accumulator reserve critically low ({degradedReserve:F0}%).",
                        Metadata: new Dictionary<string, string>
                        {
                            ["controllerModuleId"] = $"{current.TurbineId}-PLC-PTCH",
                            ["sensorId"] = $"{current.TurbineId}-PITCH-RESV",
                            ["sensorSource"] = $"Hub Pitch Backup Battery/Accumulator Reserve ({current.TurbineId}-PLC-PTCH)"
                        }));
                }
                else if (string.Equals(eid, "legacy-gearbox-fatigue-cluster", StringComparison.OrdinalIgnoreCase)
                    && current.ModelId.Contains("legacy", StringComparison.OrdinalIgnoreCase))
                {
                    var curTel = current.SafeTelemetry;
                    current = current with
                    {
                        Telemetry = curTel with
                        {
                            GearboxWearPct = Math.Min(98.0, curTel.GearboxWearPct + 12.0),
                            GearboxOilTempC = Math.Min(96.0, curTel.GearboxOilTempC + 11.0),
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
                        Summary: $"{current.TurbineId}: Legacy 1.5 MW gearbox bearing wear and oil temperature spike detected.",
                        Metadata: new Dictionary<string, string> { ["sensorSource"] = $"Drivetrain CMS ({current.TurbineId}-IO-DRIVETRAIN)" }));
                }
                else if (targetsThisUnit
                    && ev.Metadata.TryGetValue("forcesTrip", out var ft)
                    && string.Equals(ft, "true", StringComparison.OrdinalIgnoreCase))
                {
                    ev.Metadata.TryGetValue("alarmCode", out var ac);
                    ev.Metadata.TryGetValue("alarmText", out var at);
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
                        Summary: $"{current.TurbineId}: {at ?? "Unit tripped on active subsystem fault."}",
                        Metadata: new Dictionary<string, string> { ["sensorSource"] = $"Turbine Master PLC ({current.TurbineId}-PLC-MAIN)" }));
                }
            }
        }

        // BL-006: Surface non-spoiling qualitative field crew diagnostic observations emitted on inspection completion!
        foreach (var ev in input.IncomingEvents.Where(e =>
            e.EventType == "INTERNAL_QUALITATIVE_CLUE"
            && e.Metadata is not null
            && (string.Equals(e.TargetEntityId, current.TurbineId, StringComparison.OrdinalIgnoreCase)
                || (e.Metadata.TryGetValue("targetEntityId", out var tid) && string.Equals(tid, current.TurbineId, StringComparison.OrdinalIgnoreCase)))))
        {
            if (ev.Metadata!.TryGetValue("clueText", out var clueText) && !string.IsNullOrWhiteSpace(clueText))
            {
                events.Add(new EventEnvelope(
                    EventId: $"insp-clue-{current.TurbineId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: current.TurbineId,
                    EventType: "FIELD_CREW_INSPECTION_CLUE",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "INSP-105",
                    Summary: $"{current.TurbineId}: Field Crew Diagnostic Observation: {clueText}",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "On-Site Field Crew Diagnostic Report"
                    }));
            }
        }

        // Apply Work Engine LOTO and repair/service completion events.
        foreach (var ev in input.IncomingEvents.Where(e => e.TargetEntityId == current.TurbineId))
        {
            if (ev.EventType == "INTERNAL_FATIGUE_EQUIPMENT_DAMAGE" && ev.Tick == input.Tick - 1)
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
                current = current with
                {
                    NacelleFireActive = false,
                    Telemetry = current.SafeTelemetry with { SmokeDetected = false }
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
                    var nextCaps = capabilities ?? TurbineModelCapabilities.DefaultFor(current.Archetype);
                    var effectiveCaps = nextCaps with
                    {
                        HasYawBackupBattery = nextCaps.HasYawBackupBattery || list.Contains("YAW_BACKUP_BATTERY", StringComparer.OrdinalIgnoreCase),
                        HasOilDebrisMonitor = nextCaps.HasOilDebrisMonitor || list.Contains("OIL_DEBRIS_CMS", StringComparer.OrdinalIgnoreCase)
                    };
                    var reconciledSensors = SensorCatalog.EnsureAllTurbineSensors(
                        current.Sensors,
                        current.TurbineId,
                        current.Archetype,
                        currentDay,
                        effectiveCaps);
                    current = current with
                    {
                        InstalledRetrofits = list,
                        Sensors = reconciledSensors,
                        LepCoatingActive = current.LepCoatingActive || string.Equals(normId, "PROBLADE_LEP", StringComparison.OrdinalIgnoreCase),
                        YawBackupBatterySocPct = string.Equals(normId, "YAW_BACKUP_BATTERY", StringComparison.OrdinalIgnoreCase) ? 100.0 : current.YawBackupBatterySocPct,
                        YawBackupBatteryHealthPct = string.Equals(normId, "YAW_BACKUP_BATTERY", StringComparison.OrdinalIgnoreCase) ? 100.0 : current.YawBackupBatteryHealthPct,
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
            else if (ev.EventType == "WORK_ORDER_COMPLETED" && ev.Metadata is not null)
            {
                ev.Metadata.TryGetValue("templateId", out string? completedTemplateId);
                if (!string.IsNullOrWhiteSpace(completedTemplateId)
                    && completedTemplateId.StartsWith("pw-security-", StringComparison.OrdinalIgnoreCase))
                {
                    // Security patrol, sentry, and sensor test/inspection jobs never auto-repair turbine faults or sensors.
                    continue;
                }

                ev.Metadata.TryGetValue("targetSubsystem", out string? subsystem);
                ev.Metadata.TryGetValue("workType", out string? workType);
                tel = current.SafeTelemetry;

                if (string.Equals(workType, nameof(WorkOrderType.ROUTINE_COMPLIANCE), StringComparison.OrdinalIgnoreCase)
                    || string.Equals(workType, nameof(WorkOrderType.EMERGENCY_SAFETY_INSPECTION), StringComparison.OrdinalIgnoreCase))
                {
                    int nextDue = currentDay + ComplianceIntervalDays;
                    bool lpsNeededRefurb = current.LpsReceptorIntegrityPct < 85.0 || !tel.LpsIntact;
                    double prevLpsPct = current.LpsReceptorIntegrityPct;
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
                        LpsReceptorIntegrityPct = 100.0,
                        InspectionBoostTicksRemaining = Math.Max(current.InspectionBoostTicksRemaining, 240),
                        OverallHealthPct = Math.Min(100.0, current.OverallHealthPct + 10.0),
                        Telemetry = tel
                    };
                    events.Add(new EventEnvelope(
                        EventId: $"maint-passed-{current.TurbineId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                        TargetEntityId: current.TurbineId,
                        EventType: "ROUTINE_COMPLIANCE_PASSED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "MAINT-104",
                        Summary: $"{current.TurbineId}: Routine compliance inspection passed (Day {currentDay}). Certified through Day {nextDue}.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "On-Site Compliance & Safety Inspector",
                            ["lastComplianceDay"] = currentDay.ToString(),
                            ["nextComplianceDueDay"] = nextDue.ToString()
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
                        bool delamFound = current.SubsurfaceDelaminationLatent;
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
                        string sealNote = current.HousingSealIntegrityPct < 75.0
                            ? $"Field inspection finding: Degraded nacelle housing seal measured at {current.HousingSealIntegrityPct:F0}%.{htrNote}{hvacNote}"
                            : $"Nacelle seal nominal ({current.HousingSealIntegrityPct:F0}%). {oilLabel}: {tel.GearboxOilLevelPct:F1}%.{htrNote}{hvacNote} Longevity boost applied.";
                        bool anyFinding = current.HousingSealIntegrityPct < 75.0
                            || tel.GearboxOilLevelPct <= LowGearOilThresholdPct
                            || current.BladeHeaterFaulted
                            || current.HvacCoolingFaulted
                            || current.HvacDamperJammed;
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
                                ["hvacServiceHours"] = $"{current.HvacHoursSinceLastService:F1}"
                            }));
                    }
                }
                else if (string.Equals(subsystem, nameof(WorkOrderSubsystem.DRIVETRAIN_GEARBOX), StringComparison.OrdinalIgnoreCase))
                {
                    ev.Metadata.TryGetValue("templateId", out string? gearTpl);
                    if (string.Equals(gearTpl, "pw-gearbox-oil-flush", StringComparison.OrdinalIgnoreCase))
                    {
                        tel = tel with
                        {
                            OilDebrisPpm = 8.0,
                            LubeFilterDeltaPBar = 0.35,
                            GearboxVibrationMmS = Math.Min(tel.GearboxVibrationMmS, 1.35),
                            GearboxLastServiceDay = currentDay
                        };
                        current = current with
                        {
                            BearingMicroPittingStage = 0.0,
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
                            Summary: $"{current.TurbineId}: Gearbox kidney-loop oil flush & filtration complete. Ferrous wear debris cleared (8.0 ppm) and early bearing micro-pitting arrested.",
                            Metadata: new Dictionary<string, string>
                            {
                                ["sensorSource"] = "Field Crew Service Sign-Off (Drivetrain Filtration)"
                            }));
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
                        current = current with
                        {
                            BearingMicroPittingStage = 0.0,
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
                        current = current with
                        {
                            InspectedLeadingEdgeErosionPct = 1.0,
                            LastBladeDroneInspectionDay = currentDay,
                            LepCoatingActive = true,
                            SubsurfaceDelaminationLatent = false,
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
                        current = current with
                        {
                            CatastrophicFailure = false,
                            InspectedLeadingEdgeErosionPct = 0.0,
                            LastBladeDroneInspectionDay = currentDay,
                            LepCoatingActive = true,
                            SubsurfaceDelaminationLatent = false,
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
                        // Accumulators & Hub Actuators ONLY — external blade surface erosion remains untouched!
                        tel = tel with
                        {
                            BladePitchDeltaDeg = 0.15,
                            PitchReservePct = 100.0,
                            RotorLastServiceDay = currentDay
                        };
                        current = current with
                        {
                            PitchTripCount = 0,
                            PitchLockoutActive = false,
                            PitchSealSeepageRate = 0.0,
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
                                Summary: $"{current.TurbineId}: HVAC/damper test skipped — model {current.ModelId} uses passive louver ventilation.",
                                Metadata: new Dictionary<string, string>
                                {
                                    ["sensorSource"] = "Field Crew Test Report (Nacelle HVAC)"
                                }));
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
                                        Summary: $"{current.TurbineId}: Active HVAC chiller failed to start during damper/cooling test ({daysUnchecked}d untested). Cooling service required.",
                                        Metadata: new Dictionary<string, string>
                                        {
                                            ["controllerModuleId"] = $"{current.TurbineId}-IO-NENV",
                                            ["sensorId"] = $"{current.TurbineId}-HVAC-HRS",
                                            ["sensorSource"] = $"Nacelle HVAC Chiller Runtime Hours ({current.TurbineId}-IO-NENV)"
                                        }));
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
                                        Summary: $"{current.TurbineId}: Nacelle intake louver damper actuator jammed during exercise test ({daysUnchecked}d untested). Cooling filter/damper service required.",
                                        Metadata: new Dictionary<string, string>
                                        {
                                            ["controllerModuleId"] = $"{current.TurbineId}-IO-NENV",
                                            ["sensorId"] = $"{current.TurbineId}-AIR-FILT",
                                            ["sensorSource"] = $"Nacelle Intake Air Filter ΔP ({current.TurbineId}-IO-NENV)"
                                        }));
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
                                    Summary: $"{current.TurbineId}: Nacelle HVAC & damper actuator test PASSED ({nextSvc:F1}/720 hr wear since service, {safeRem:F1} hr safe margin; 90-day test window reset).",
                                    Metadata: new Dictionary<string, string>
                                    {
                                        ["sensorSource"] = "Field Crew Test Report (Nacelle HVAC)",
                                        ["hvacServiceHours"] = $"{nextSvc:F1}"
                                    }));
                            }
                        }
                    }
                    else
                    {
                        tel = tel with
                        {
                            CoolingFlowPct = 100.0,
                            IntakeFilterDeltaPPa = 60.0,
                            GeneratorWearPct = 0.0,
                            GeneratorLastServiceDay = currentDay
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
                    current = current with
                    {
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
                        bool hasBatt = capabilities is not null && capabilities.HasYawBackupBattery;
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
                                Summary: $"{current.TurbineId}: Yaw backup battery test skipped — model {current.ModelId} does not have an external yaw storm backup battery.",
                                Metadata: new Dictionary<string, string>
                                {
                                    ["sensorSource"] = "Field Crew Test Report (Yaw Backup Battery)"
                                }));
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
                                Severity: current.YawBackupBatteryHealthPct < 70.0 ? AlarmSeverity.WARNING : AlarmSeverity.INFO,
                                Visibility: EventVisibility.PLAYER_SCADA,
                                AlarmCode: "YAW-105",
                                Summary: $"{current.TurbineId}: Yaw storm backup battery load test complete — SoC {current.YawBackupBatterySocPct:F0}%, Cell Health {current.YawBackupBatteryHealthPct:F0}% (90-day test window reset).",
                                Metadata: new Dictionary<string, string>
                                {
                                    ["sensorSource"] = "Field Crew Test Report (Yaw Backup Battery)",
                                    ["yawBatteryHealthPct"] = $"{current.YawBackupBatteryHealthPct:F0}%"
                                }));
                        }
                    }
                    else
                    {
                        tel = tel with
                        {
                            YawErrorDeg = 0.0,
                            CableTwistTurns = 0.0,
                            YawWearPct = 0.0,
                            YawLastServiceDay = currentDay,
                            SmokeDetected = false,
                            FireSuppressionArmed = true
                        };
                        current = current with
                        {
                            NacelleFireActive = false,
                            YawTwistHangFault = false,
                            YawBrakeDragActive = false,
                            StormBroadsideDamageActive = false,
                            YawBackupBatterySocPct = 100.0,
                            YawBackupBatteryHealthPct = 100.0,
                            YawBackupBatteryLastTestedDay = currentDay,
                            YawUntwistTicksRemaining = 0,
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
                    // Clears immediate electrical trip, but does NOT repair a degraded nacelle seal!
                    tel = tel with
                    {
                        ConverterWearPct = 0.0,
                        ConverterLastServiceDay = currentDay
                    };
                    current = current with
                    {
                        GroundFaultAlarm = false,
                        OverallHealthPct = Math.Min(100.0, current.OverallHealthPct + 30.0),
                        LastServiceDay = currentDay,
                        LastServiceMinuteOfDay = currentMin,
                        Telemetry = tel
                    };
                }
                else if (string.Equals(subsystem, nameof(WorkOrderSubsystem.CMS_ANCILLARY), StringComparison.OrdinalIgnoreCase))
                {
                    ev.Metadata.TryGetValue("templateId", out string? cmsTpl);
                    if (string.Equals(cmsTpl, "pw-blade-heater-test", StringComparison.OrdinalIgnoreCase))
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
                                Summary: $"{current.TurbineId}: Blade heater test skipped — model {current.ModelId} is not equipped with electro-thermal blade heaters.",
                                Metadata: new Dictionary<string, string>
                                {
                                    ["sensorSource"] = "Field Crew Test Report (Blade Anti-Ice)"
                                }));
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
                                    Summary: $"{current.TurbineId}: Blade heater contactor failed to engage during pre-winter load test ({daysUnchecked}d untested). Heater service required.",
                                    Metadata: new Dictionary<string, string>
                                    {
                                        ["controllerModuleId"] = $"{current.TurbineId}-RTU-CMS",
                                        ["sensorId"] = $"{current.TurbineId}-HTR-HRS",
                                        ["sensorSource"] = $"Blade Heater Runtime Hours ({current.TurbineId}-RTU-CMS)"
                                    }));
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
                                    Summary: $"{current.TurbineId}: Blade heater load test PASSED (0.5 hr run; {nextSvcHrs:F1}/720 hr since service, {safeRem:F1} hr safe margin; 90-day test window reset).",
                                    Metadata: new Dictionary<string, string>
                                    {
                                        ["sensorSource"] = "Field Crew Test Report (Blade Anti-Ice)",
                                        ["bladeHeaterServiceHours"] = $"{nextSvcHrs:F1}"
                                    }));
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
                            Summary: $"{current.TurbineId}: Blade heater element & contactor service complete. 30-day (720 hr) safe runtime window reset and any HTR-401 fault cleared.",
                            Metadata: new Dictionary<string, string>
                            {
                                ["sensorSource"] = "Field Crew Service Sign-Off (Blade Anti-Ice)"
                            }));
                    }
                    else
                    {
                        tel = tel with
                        {
                            LpsIntact = true,
                            CmsLastServiceDay = currentDay
                        };
                        current = current with
                        {
                            LastLpsCheckDay = currentDay,
                            LpsReceptorIntegrityPct = 100.0,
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

                    bool completedMechRepair = !completedInspection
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
                || cmd.CommandType == CommandType.EMERGENCY_STOP_TURBINE
                || cmd.CommandType == CommandType.RENAME_TURBINE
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
                    if (current.LotoLocked)
                    {
                        EmitLotoBlockedAdvisory(events, current, input.Tick);
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: LOTO active."));
                        break;
                    }
                    if (current.EmergencyStopLockout)
                    {
                        EmitLockoutBlockedAdvisory(events, current, input.Tick);
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: Emergency lockout active."));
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
                                Summary: $"{current.TurbineId}: Intake damper actuator jammed — cannot switch airflow to {parsedHvac} until cooling filter/damper service completes.",
                                Metadata: new Dictionary<string, string>
                                {
                                    ["controllerModuleId"] = $"{current.TurbineId}-IO-NENV",
                                    ["sensorId"] = $"{current.TurbineId}-AIR-FILT",
                                    ["sensorSource"] = $"Nacelle Intake Air Filter ΔP ({current.TurbineId}-IO-NENV)"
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
                                Summary: $"{current.TurbineId}: Intake louver damper actuator jammed while switching to {parsedHvac} ({damperUncheckedDays}d since last test/service; > 90-day window).",
                                Metadata: new Dictionary<string, string>
                                {
                                    ["controllerModuleId"] = $"{current.TurbineId}-IO-NENV",
                                    ["sensorId"] = $"{current.TurbineId}-AIR-FILT",
                                    ["sensorSource"] = $"Nacelle Intake Air Filter ΔP ({current.TurbineId}-IO-NENV)"
                                }));
                            events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: Intake damper jammed."));
                            break;
                        }

                        current = current with { HvacRecirculationMode = parsedHvac };
                    }
                    break;

                case CommandType.SET_TURBINE_HVAC_COOLING_MODE:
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

                case CommandType.SET_TURBINE_HIGH_WIND_MODE:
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
                    if (current.LotoLocked)
                    {
                        EmitLotoBlockedAdvisory(events, current, input.Tick);
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: LOTO active."));
                        break;
                    }
                    if (current.EmergencyStopLockout)
                    {
                        EmitLockoutBlockedAdvisory(events, current, input.Tick);
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: Emergency lockout active."));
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
                    if (current.LotoLocked)
                    {
                        EmitLotoBlockedAdvisory(events, current, input.Tick);
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: LOTO active."));
                        break;
                    }
                    if (current.EmergencyStopLockout)
                    {
                        EmitLockoutBlockedAdvisory(events, current, input.Tick);
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: Emergency lockout active."));
                        break;
                    }
                    {
                        int untwistMinutes = Math.Max(15, (int)Math.Ceiling(Math.Abs(current.SafeTelemetry.CableTwistTurns) * 5.0));
                        current = current with
                        {
                            YawTwistHangFault = false,
                            YawUntwistTicksRemaining = untwistMinutes
                        };
                        events.Add(new EventEnvelope(
                            EventId: $"yaw-untwist-start-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "YAW_CABLE_UNTWIST_STARTED",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "YAW-103",
                            Summary: $"{current.TurbineId}: Down-tower cable untwist cycle started ({current.SafeTelemetry.CableTwistTurns:+0.00;-0.00;0.00} turns to 0.00, ~{untwistMinutes} min).",
                            Metadata: new Dictionary<string, string>
                            {
                                ["controllerModuleId"] = $"{current.TurbineId}-PLC-YAWN",
                                ["sensorId"] = $"{current.TurbineId}-YAW-TWIST",
                                ["sensorSource"] = $"Yaw Cable Twist Counter ({current.TurbineId}-PLC-YAWN)"
                            }));
                    }
                    break;

                case CommandType.SET_TURBINE_PITCH_ALGORITHM:
                    if (current.LotoLocked)
                    {
                        EmitLotoBlockedAdvisory(events, current, input.Tick);
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: LOTO active."));
                        break;
                    }
                    if (current.EmergencyStopLockout)
                    {
                        EmitLockoutBlockedAdvisory(events, current, input.Tick);
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: Emergency lockout active."));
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

                case CommandType.ENGAGE_TURBINE_LOTO:
                    if (current.LotoLocked)
                    {
                        break;
                    }

                    bool isCatastrophicOrEmergencySecured = current.CatastrophicFailure
                        || current.NacelleFireActive
                        || current.EmergencyStopLockout;

                    bool isSafelyParkedForLoto = current.TransitionPhase == TurbineTransitionPhase.NONE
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
                        Summary: $"{current.TurbineId}: LOTO engaged. Breaker locked open, holding brake latched.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = $"Safety Interlock & LOTO Panel ({current.TurbineId})"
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
                            Summary: $"{current.TurbineId}: LOTO removed by operator. Unit returned to parked control.",
                            Metadata: new Dictionary<string, string>
                            {
                                ["sensorSource"] = $"Safety Interlock & LOTO Panel ({current.TurbineId})"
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
                    if (!current.ParkedByOperator && current.TransitionPhase is not (TurbineTransitionPhase.SPINNING_DOWN_PITCH or TurbineTransitionPhase.SPINNING_DOWN_BREAKER or TurbineTransitionPhase.SPINNING_DOWN_BRAKE))
                    {
                        current = current with
                        {
                            TransitionPhase = TurbineTransitionPhase.SPINNING_DOWN_PITCH,
                            TransitionTicksRemaining = 2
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
                            Summary: $"{current.TurbineId}: Spin-down initiated. Pitching blades to feather and ramping RPM down."));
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

                        double padWearDelta = isHighWind ? 14.0 : 6.0;
                        double brakeDiscTemp = Math.Round(Math.Max(tel.BrakeDiscTempC, weather.AmbientTempC + (isHighWind ? 120.0 : 65.0)), 1);
                        bool fireIgnited = isHighWind && input.Rng.DeriveSubstream($"{current.TurbineId}-estop-fire").NextUnitDouble() < EmergencyStopHighWindFireChance;

                        if (fireIgnited)
                        {
                            tel = tel with
                            {
                                HoldingBrakeEngaged = true,
                                BrakePadWearPct = Math.Min(100.0, Math.Round(tel.BrakePadWearPct + padWearDelta + 15.0, 2)),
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
                                Summary: $"{current.TurbineId}: Nacelle brake fire detected during high-wind E-Stop ({effectiveWind:F1} m/s). Unit locked out.",
                                Metadata: new Dictionary<string, string>
                                {
                                    ["sensorSource"] = $"Nacelle Optical Smoke & Brake Thermal Detector (FD-902 @ {current.TurbineId})",
                                    ["windSpeedMps"] = $"{effectiveWind:F1} m/s",
                                    ["brakeDiscTempC"] = "245.0 °C"
                                }));
                        }
                        else
                        {
                            tel = tel with
                            {
                                HoldingBrakeEngaged = true,
                                BrakePadWearPct = Math.Min(100.0, Math.Round(tel.BrakePadWearPct + padWearDelta, 2)),
                                BrakeDiscTempC = brakeDiscTemp
                            };
                            current = current with
                            {
                                ParkedByOperator = true,
                                BreakerClosed = false,
                                TransitionPhase = TurbineTransitionPhase.NONE,
                                TransitionTicksRemaining = 0,
                                EmergencyStopLockout = true,
                                EmergencyInspectionCompleted = false,
                                EmergencyRepairCompleted = false,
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
                                Summary: isHighWind
                                    ? $"{current.TurbineId}: High-wind E-Stop activated ({effectiveWind:F1} m/s). Holding brake engaged (disc {brakeDiscTemp:F0} °C). Unit locked out."
                                    : $"{current.TurbineId}: E-Stop activated. Holding brake engaged, breaker opened. Unit locked out.",
                                Metadata: new Dictionary<string, string>
                                {
                                    ["sensorSource"] = $"High-Speed Shaft Mechanical Brake Controller ({current.TurbineId})",
                                    ["windSpeedMps"] = $"{effectiveWind:F1} m/s",
                                    ["brakeDiscTempC"] = $"{brakeDiscTemp:F1} °C"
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
                            EmergencySysArmTicksRemaining = 5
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
                    if (current.LotoLocked)
                    {
                        EmitLotoBlockedAdvisory(events, current, input.Tick);
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: LOTO active."));
                        break;
                    }
                    if (current.EmergencyStopLockout)
                    {
                        EmitLockoutBlockedAdvisory(events, current, input.Tick);
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: Emergency lockout active."));
                        break;
                    }
                    if (current.PitchLockoutActive)
                    {
                        events.Add(new EventEnvelope(
                            EventId: $"pitch-401-blk-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "PITCH_LOCKOUT_COMMAND_BLOCKED",
                            Severity: AlarmSeverity.ADVISORY,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "PITCH-401",
                            Summary: $"{current.TurbineId}: Remote restart blocked. Pitch safety lockout active.",
                            Metadata: new Dictionary<string, string>
                            {
                                ["controllerModuleId"] = $"{current.TurbineId}-PLC-PTCH",
                                ["sensorId"] = $"{current.TurbineId}-PITCH-RESV",
                                ["sensorSource"] = $"Hub Pitch PLC ({current.TurbineId}-PLC-PTCH)"
                            }));
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: Pitch safety lockout active."));
                        break;
                    }
                    if (current.ParkedByOperator || !current.BreakerClosed || current.TransitionPhase is TurbineTransitionPhase.SPINNING_DOWN_PITCH or TurbineTransitionPhase.SPINNING_DOWN_BREAKER or TurbineTransitionPhase.SPINNING_DOWN_BRAKE)
                    {
                        current = current with
                        {
                            ParkedByOperator = false,
                            TransitionPhase = TurbineTransitionPhase.STARTING_BRAKE_RELEASE,
                            TransitionTicksRemaining = 1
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
                            Summary: $"{current.TurbineId}: Startup sequence initiated. Releasing holding brake and unwinding blade pitch."));
                    }
                    break;

                case CommandType.REBOOT_TURBINE_CONTROLLER:
                    if (current.LotoLocked)
                    {
                        EmitLotoBlockedAdvisory(events, current, input.Tick);
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: LOTO active."));
                        break;
                    }
                    if (current.EmergencyStopLockout)
                    {
                        EmitLockoutBlockedAdvisory(events, current, input.Tick);
                        events.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: Emergency lockout active."));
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
                    current = current with { BreakerClosed = false };
                    break;

                case CommandType.CLOSE_ELECTRICAL_BREAKER:
                    if (current.LotoLocked)
                    {
                        EmitLotoBlockedAdvisory(events, current, input.Tick);
                        break;
                    }
                    if (current.EmergencyStopLockout)
                    {
                        EmitLockoutBlockedAdvisory(events, current, input.Tick);
                        break;
                    }
                    if (current.PitchLockoutActive)
                    {
                        events.Add(new EventEnvelope(
                            EventId: $"pitch-401-brk-{current.TurbineId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: current.TurbineId,
                            EventType: "PITCH_LOCKOUT_COMMAND_BLOCKED",
                            Severity: AlarmSeverity.ADVISORY,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "PITCH-401",
                            Summary: $"{current.TurbineId}: Breaker close blocked. Pitch safety lockout active.",
                            Metadata: new Dictionary<string, string>
                            {
                                ["controllerModuleId"] = $"{current.TurbineId}-PLC-PTCH",
                                ["sensorId"] = $"{current.TurbineId}-PITCH-RESV",
                                ["sensorSource"] = $"Hub Pitch PLC ({current.TurbineId}-PLC-PTCH)"
                            }));
                        break;
                    }
                    if (!current.CatastrophicFailure && !current.NacelleFireActive)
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
                            current = current with { GroundFaultAlarm = true, NacelleMoistureAlert = true };
                            events.Add(new EventEnvelope(
                                EventId: $"dbg-elec402-{current.TurbineId}-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                                TargetEntityId: current.TurbineId,
                                EventType: "TURBINE_GROUND_FAULT_TRIP",
                                Severity: AlarmSeverity.CRITICAL,
                                Visibility: EventVisibility.PLAYER_SCADA,
                                AlarmCode: "ELEC-402",
                                Summary: $"{current.TurbineId}: Electrical ground/insulation fault protective trip (Debug Injected).",
                                Metadata: new Dictionary<string, string>
                                {
                                    ["sensorSource"] = $"Converter Ground-Fault Relay (IED-04 @ {current.TurbineId}) [Debug]"
                                }));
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
                        GroundFaultAlarm = false,
                        NacelleMoistureAlert = false,
                        CatastrophicFailure = false,
                        NacelleFireActive = false,
                        LotoLocked = false,
                        BreakerClosed = true,
                        ParkedByOperator = false,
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
                        EmergencyStopLockout = false,
                        EmergencyInspectionCompleted = false,
                        EmergencyRepairCompleted = false,
                        PitchTripCount = 0,
                        PitchLockoutActive = false,
                        PitchSealSeepageRate = 0.0,
                        HvacRecirculationMode = HvacRecirculationMode.FRESH_AIR,
                        IntakeFilterFoulingPct = 0.0,
                        ThermalDerateActive = false,
                        LastLpsCheckDay = currentDay,
                        LpsReceptorIntegrityPct = 100.0,
                        WakeSteeringOffsetDeg = 0.0,
                        TargetWakeSteeringOffsetDeg = null,
                        YawUntwistTicksRemaining = 0,
                        YawTwistHangFault = false,
                        YawBrakeDragActive = false,
                        AviationBeaconFaultTick = null,
                        AviationBeaconFineLevied = false,
                        TransitionPhase = TurbineTransitionPhase.NONE,
                        TransitionTicksRemaining = 0,
                        TargetDerateCapPct = null,
                        TargetPitchAlgorithm = null,
                        PitchAlgorithmTransitionTicks = 0,
                        Telemetry = tel,
                        Sensors = SensorCatalog.CreateDefaultTurbineSensors(current.TurbineId, current.Archetype, currentDay, capabilities),
                        SecurityPacs = TurbineSecurityPacsState.Default
                    };
                    break;
            }
        }

        // BL-024 Dedicated Single-Contact Turbine Security Sensors ({uid}-BASE-DOOR, HATCH-TMPR, LADDER-PIR, NAC-PIR under {uid}-IO-NENV)
        current = ApplyTurbineSecurityEventsAndDebug(current, input, events);

        return current;
    }

    private static TurbineUnitState ApplyTurbineSecurityEventsAndDebug(
        TurbineUnitState current,
        EngineTickInput input,
        List<EventEnvelope> events)
    {
        var pacs = current.SafeSecurityPacs;
        string pacsSensorId = $"{current.TurbineId}-BASE-DOOR";
        bool pacsOnline = current.Sensors is null
            || current.Sensors.FirstOrDefault(s => string.Equals(s.SensorId, pacsSensorId, StringComparison.OrdinalIgnoreCase)) is not { } sr
            || (!sr.HardwareFaultActive && !sr.SoftGlitchActive && sr.RebootTicksRemaining == 0);

        // 1. Police security clearance or Debug Clear
        bool clearSecurity = input.IncomingEvents.Any(e => e.EventType == "POLICE_SECURITY_CLEARED" && e.Tick == input.Tick)
            || input.Commands.Any(c =>
                c.CommandType == CommandType.DEBUG_SECURITY_OVERRIDE
                && (string.IsNullOrWhiteSpace(c.TargetEntityId) || string.Equals(c.TargetEntityId, current.TurbineId, StringComparison.OrdinalIgnoreCase))
                && c.Payload.TryGetValue("action", out var a)
                && string.Equals(a, "CLEAR_ALL", StringComparison.OrdinalIgnoreCase));
        if (clearSecurity)
        {
            pacs = TurbineSecurityPacsState.Default;
            current = current with { SecurityPacs = pacs };
        }

        // 2. Authorized crew PACS access (ENTRY -> ACCESS_GRANTED; EXIT -> ARMED or fatigued DOOR_HELD_OPEN)
        foreach (var ev in input.IncomingEvents.Where(e =>
            e.EventType == "CREW_PACS_ACCESS"
            && e.Tick == input.Tick - 1
            && string.Equals(e.TargetEntityId, current.TurbineId, StringComparison.OrdinalIgnoreCase)))
        {
            bool heldOpen = ev.Metadata is not null
                && ev.Metadata.TryGetValue("doorHeldOpen", out var ho)
                && string.Equals(ho, "true", StringComparison.OrdinalIgnoreCase);
            bool crewExit = ev.Metadata is not null
                && ev.Metadata.TryGetValue("phase", out var ph)
                && string.Equals(ph, "EXIT", StringComparison.OrdinalIgnoreCase);

            if (heldOpen)
            {
                pacs = pacs with
                {
                    SecurityStatus = SecuritySensorStatus.DOOR_HELD_OPEN,
                    TowerBaseDoorOpen = true,
                    NacelleHatchTamper = false,
                    TowerLadderMotion = false,
                    NacelleMotion = false
                };
                current = current with { SecurityPacs = pacs };
                if (pacsOnline)
                {
                    events.Add(new EventEnvelope(
                        EventId: $"sec-208-held-{current.TurbineId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                        TargetEntityId: current.TurbineId,
                        EventType: "TURBINE_DOOR_HELD_OPEN",
                        Severity: AlarmSeverity.WARNING,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "SEC-208",
                        Summary: $"{current.TurbineId}: Tower base door or nacelle hatch unlatched (DOOR HELD OPEN).",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = $"Tower Door, Hatch & Motion PACS ({current.TurbineId}-IO-NENV)",
                            ["sensorId"] = pacsSensorId
                        }));
                }
            }
            else if (crewExit)
            {
                pacs = TurbineSecurityPacsState.Default;
                current = current with { SecurityPacs = pacs };
            }
            else
            {
                pacs = pacs with
                {
                    SecurityStatus = SecuritySensorStatus.ACCESS_GRANTED,
                    TowerBaseDoorOpen = true,
                    TowerLadderMotion = true,
                    NacelleMotion = true,
                    NacelleHatchTamper = false
                };
                current = current with { SecurityPacs = pacs };
            }
        }

        // 3. Real security intrusion target impact (Vandalism, Theft, Sabotage, Arson, Intruder Injury Lockout)
        foreach (var ev in input.IncomingEvents.Where(e =>
            e.EventType == "INTERNAL_SECURITY_TARGET_IMPACT"
            && e.Tick == input.Tick
            && string.Equals(e.TargetEntityId, current.TurbineId, StringComparison.OrdinalIgnoreCase)))
        {
            string kind = ev.Metadata is not null && ev.Metadata.TryGetValue("impactKind", out var k) ? k : string.Empty;
            pacs = new TurbineSecurityPacsState(
                SecurityStatus: SecuritySensorStatus.DOOR_FORCED,
                TowerBaseDoorOpen: true,
                NacelleHatchTamper: kind is "SABOTAGE_SUBTERFUGE" or "ARSON_FIRE",
                TowerLadderMotion: true,
                NacelleMotion: kind is "SABOTAGE_SUBTERFUGE" or "ARSON_FIRE" or "INTRUDER_INJURY" or "SAFETY_LOCKOUT",
                IntrusionLockoutActive: kind == "SAFETY_LOCKOUT");

            if (kind is "VANDALISM_TRIP" or "THEFT_TRIP")
            {
                current = current with
                {
                    GroundFaultAlarm = true,
                    BreakerClosed = false,
                    OperationalState = TurbineOperationalState.FAULT_TRIP,
                    ActivePowerMw = 0.0,
                    SecurityPacs = pacs
                };
            }
            else if (kind == "SABOTAGE_SUBTERFUGE")
            {
                // Subterfuge: covertly degrades nacelle seal & tampers converter/nacelle without obvious smash-and-grab
                current = current with
                {
                    HousingSealIntegrityPct = Math.Min(current.HousingSealIntegrityPct, 42.0),
                    GroundFaultAlarm = true,
                    BreakerClosed = false,
                    OperationalState = TurbineOperationalState.FAULT_TRIP,
                    ActivePowerMw = 0.0,
                    SecurityPacs = pacs with { SecurityStatus = SecuritySensorStatus.TAMPER }
                };
            }
            else if (kind == "ARSON_FIRE")
            {
                current = current with
                {
                    NacelleFireActive = true,
                    BreakerClosed = false,
                    ParkedByOperator = true,
                    OperationalState = TurbineOperationalState.FAULT_TRIP,
                    ActivePowerMw = 0.0,
                    Telemetry = current.SafeTelemetry with { SmokeDetected = true, HoldingBrakeEngaged = true },
                    SecurityPacs = pacs
                };
            }
            else if (kind == "SAFETY_LOCKOUT")
            {
                current = current with
                {
                    ParkedByOperator = true,
                    BreakerClosed = false,
                    OperationalState = TurbineOperationalState.STANDBY,
                    ActivePowerMw = 0.0,
                    SecurityPacs = pacs
                };
            }
            else
            {
                current = current with { SecurityPacs = pacs };
            }

            if (pacsOnline)
            {
                events.Add(new EventEnvelope(
                    EventId: $"sec-408-{current.TurbineId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: current.TurbineId,
                    EventType: "TURBINE_DOOR_FORCED_TAMPER",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "SEC-408",
                    Summary: $"{current.TurbineId}: PACS breach detected. Tower door or nacelle hatch tamper and motion ({kind}).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = $"Tower Door, Hatch & Motion PACS ({current.TurbineId}-IO-NENV)",
                        ["sensorId"] = pacsSensorId
                    }));
            }
        }

        // 4. -debug-ui direct turbine door/hatch tamper injection
        foreach (var cmd in input.Commands.Where(c =>
            c.CommandType == CommandType.DEBUG_SECURITY_OVERRIDE
            && string.Equals(c.TargetEntityId, current.TurbineId, StringComparison.OrdinalIgnoreCase)
            && c.Payload.TryGetValue("action", out var a)
            && string.Equals(a, "FORCE_TURBINE_DOOR_TAMPER", StringComparison.OrdinalIgnoreCase)))
        {
            pacs = new TurbineSecurityPacsState(
                SecurityStatus: SecuritySensorStatus.DOOR_FORCED,
                TowerBaseDoorOpen: true,
                NacelleHatchTamper: true,
                TowerLadderMotion: true,
                NacelleMotion: true,
                IntrusionLockoutActive: false);
            current = current with { SecurityPacs = pacs };
            if (pacsOnline)
            {
                events.Add(new EventEnvelope(
                    EventId: $"sec-408-dbg-{current.TurbineId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: current.TurbineId,
                    EventType: "TURBINE_DOOR_FORCED_TAMPER",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "SEC-408",
                    Summary: $"{current.TurbineId}: PACS breach detected. Tower door forced, nacelle hatch tamper, and motion (Debug Injected).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = $"Tower Door, Hatch & Motion PACS ({current.TurbineId}-IO-NENV)",
                        ["sensorId"] = pacsSensorId
                    }));
            }
        }

        return current;
    }

    private async Task<(SubsystemTickOutput? Output, SubsystemSupervisionRecord Record, EventEnvelope? FaultEvent)> RunSubsystemIsolatedAsync(
        ISubsystemModule module,
        EngineTickInput engineInput,
        TurbineUnitState turbine,
        TurbineWindSample localWind,
        CancellationToken parentToken)
    {
        string scopedModuleId = $"{turbine.TurbineId}-{module.SubsystemId}";
        using var watchdogCts = _enforceSubmoduleWatchdog
            ? new CancellationTokenSource(module.WatchdogTimeout)
            : new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(parentToken, watchdogCts.Token);

        var subInput = new SubsystemTickInput(
            Tick: engineInput.Tick,
            TurbineId: turbine.TurbineId,
            CurrentTurbine: turbine,
            LocalWind: localWind,
            Commands: engineInput.Commands.Where(c => c.TargetEntityId is null || c.TargetEntityId == turbine.TurbineId).ToList(),
            IncomingEvents: engineInput.IncomingEvents,
            Rng: engineInput.Rng.DeriveSubstream(scopedModuleId));

        try
        {
            Task<SubsystemTickOutput> task = module.ExecuteTickAsync(subInput, linked.Token);
            SubsystemTickOutput output = _enforceSubmoduleWatchdog
                ? await task.WaitAsync(module.WatchdogTimeout, parentToken).ConfigureAwait(false)
                : await task.ConfigureAwait(false);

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
        catch (OperationCanceledException ex) when (watchdogCts.IsCancellationRequested && !parentToken.IsCancellationRequested)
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

    private static TurbineUnitState EvaluateOperationalStateAndTelemetry(
        TurbineUnitState turbine,
        TurbineWindSample wind,
        WeatherSiteState weather,
        PlantPosture posture,
        bool anySubsystemFaulted,
        long tick,
        int stepMinutes,
        ISeededRng rng,
        IReadOnlyDictionary<string, TurbineModelPreset>? models,
        List<EventEnvelope> events,
        bool utilityBlackoutActive = false,
        double poiReactiveTargetMvar = 0.0,
        int fleetUnitCount = 1,
        bool plantEmergencyActive = false)
    {
        var tel = turbine.SafeTelemetry;

        // Classify leading-edge vs. trailing-edge wind exposure from upstream wake shielding.
        WindExposureTier exposureTier = wind.WakeDeficitRatio switch
        {
            < 0.03 => WindExposureTier.LEADING_EDGE,
            < 0.09 => WindExposureTier.MID_ARRAY,
            _ => WindExposureTier.TRAILING_WAKE
        };

        double exposureWearFactor = exposureTier switch
        {
            WindExposureTier.LEADING_EDGE => 1.22,
            WindExposureTier.MID_ARRAY => 1.04,
            _ => 0.88
        };

        // Smoothly slew derate cap & blade pitch feathering algorithm transitions over realistic physical ticks.
        if (turbine.TargetDerateCapPct.HasValue)
        {
            double targetCap = turbine.TargetDerateCapPct.Value;
            double diff = targetCap - turbine.DerateCapPct;
            if (Math.Abs(diff) <= 15.0)
            {
                turbine = turbine with { DerateCapPct = targetCap, TargetDerateCapPct = null };
                events.Add(new EventEnvelope(
                    EventId: $"derate-done-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "TURBINE_DERATE_APPLIED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                    AlarmCode: null,
                    Summary: $"{turbine.TurbineId}: Output derate cap ramp complete ({targetCap:F0}%)."));
            }
            else
            {
                turbine = turbine with { DerateCapPct = Math.Round(turbine.DerateCapPct + Math.Sign(diff) * 15.0, 1) };
            }
        }

        if (turbine.TargetPitchAlgorithm.HasValue)
        {
            int remAlgo = turbine.PitchAlgorithmTransitionTicks - 1;
            if (remAlgo <= 0)
            {
                var appliedAlgo = turbine.TargetPitchAlgorithm.Value;
                turbine = turbine with
                {
                    PitchAlgorithm = appliedAlgo,
                    TargetPitchAlgorithm = null,
                    PitchAlgorithmTransitionTicks = 0
                };
                events.Add(new EventEnvelope(
                    EventId: $"algo-done-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "TURBINE_PITCH_ALGORITHM_APPLIED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                    AlarmCode: null,
                    Summary: $"{turbine.TurbineId}: Blade pitch profile applied: {PitchAlgorithmCatalog.Get(appliedAlgo).DisplayName}."));
            }
            else
            {
                turbine = turbine with { PitchAlgorithmTransitionTicks = remAlgo };
            }
        }

        // BL-030: Smoothly slew intentional yaw-offset wake steering (-15°..+15°) over realistic nacelle slew ticks.
        if (turbine.TargetWakeSteeringOffsetDeg.HasValue)
        {
            double targetYawOff = Math.Clamp(turbine.TargetWakeSteeringOffsetDeg.Value, -15.0, 15.0);
            double diffYaw = targetYawOff - turbine.WakeSteeringOffsetDeg;
            double maxStepDeg = Math.Max(5.0, 2.5 * stepMinutes);
            if (Math.Abs(diffYaw) <= maxStepDeg)
            {
                turbine = turbine with { WakeSteeringOffsetDeg = Math.Round(targetYawOff, 1), TargetWakeSteeringOffsetDeg = null };
            }
            else
            {
                turbine = turbine with { WakeSteeringOffsetDeg = Math.Round(turbine.WakeSteeringOffsetDeg + Math.Sign(diffYaw) * maxStepDeg, 1) };
            }
        }

        // Handle multi-tick pulsing-Red Unit SYS ARM re-arming sequence before LOTO/lockout early returns
        // (post-E-Stop units remain LOTO-locked until the operator explicitly removes LOTO after SYS ARM).
        if (turbine.TransitionPhase == TurbineTransitionPhase.EMERGENCY_SYS_ARMING)
        {
            int remArm = Math.Max(0, (turbine.EmergencySysArmTicksRemaining > 0 ? turbine.EmergencySysArmTicksRemaining : turbine.TransitionTicksRemaining) - 1);
            if (remArm <= 0)
            {
                string scope = turbine.TurbineId.ToUpperInvariant();
                events.Add(new EventEnvelope(
                    EventId: $"estop-armed-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "EMERGENCY_LOCKOUT_CLEARED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "MAINT-105",
                    Summary: $"{turbine.TurbineId}: Emergency safety interlocks verified and armed. Unit ready for normal operation.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = $"Safety Interlock & E-Stop Panel ({turbine.TurbineId})"
                    }));
                events.Add(ActionButtonCatalog.CreateReceiptEvent(
                    tick,
                    EngineId.TURBINE_SUBSYSTEMS,
                    "ACTION_BTN:TURBINE:UNIT_SYS_ARM",
                    CommandType.ARM_TURBINE_EMERGENCY,
                    ActionButtonKind.SYS_ARM_RED,
                    turbine.TurbineId,
                    $"{scope}:EMERGENCY",
                    ActuatorProgressState.COMPLETED,
                    $"{turbine.TurbineId}: Emergency interlocks armed."));
                return turbine with
                {
                    EmergencyStopLockout = false,
                    EmergencyInspectionCompleted = false,
                    EmergencyRepairCompleted = false,
                    TransitionPhase = TurbineTransitionPhase.NONE,
                    TransitionTicksRemaining = 0,
                    EmergencySysArmTicksRemaining = 0,
                    ParkedByOperator = true,
                    BreakerClosed = false,
                    OperationalState = turbine.LotoLocked
                        ? TurbineOperationalState.LOTO_MAINTENANCE
                        : TurbineOperationalState.STANDBY,
                    ActivePowerMw = 0.0,
                    ReactivePowerMvar = 0.0,
                    WindExposureTier = exposureTier,
                    Telemetry = UpdateStoppedTelemetry(tel, weather, holdingBrake: true, turbine.NacelleFireActive)
                };
            }

            return turbine with
            {
                TransitionTicksRemaining = remArm,
                EmergencySysArmTicksRemaining = remArm,
                OperationalState = turbine.LotoLocked
                    ? TurbineOperationalState.LOTO_MAINTENANCE
                    : TurbineOperationalState.FAULT_TRIP,
                ActivePowerMw = 0.0,
                ReactivePowerMvar = 0.0,
                BreakerClosed = false,
                WindExposureTier = exposureTier,
                Telemetry = UpdateStoppedTelemetry(tel, weather, holdingBrake: true, turbine.NacelleFireActive)
            };
        }

        // Determine stopped / faulted / LOTO states first.
        if (turbine.LotoLocked)
        {
            return turbine with
            {
                OperationalState = TurbineOperationalState.LOTO_MAINTENANCE,
                ActivePowerMw = 0.0,
                ReactivePowerMvar = 0.0,
                BreakerClosed = false,
                WindExposureTier = exposureTier,
                Telemetry = UpdateStoppedTelemetry(tel, weather, holdingBrake: true, turbine.NacelleFireActive)
            };
        }

        // Handle staged physical PLC reboot before general fault check so reboot completes smoothly!
        if (turbine.TransitionPhase == TurbineTransitionPhase.PLC_REBOOTING)
        {
            int rem = turbine.TransitionTicksRemaining - 1;
            if (rem <= 0)
            {
                string scope = turbine.TurbineId.ToUpperInvariant();
                events.Add(new EventEnvelope(
                    EventId: $"plc-reboot-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "TURBINE_CONTROLLER_REBOOTED",
                    Severity: AlarmSeverity.ADVISORY,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "PLC-101",
                    Summary: $"{turbine.TurbineId}: Local PLC reboot complete. Soft protection trip reset, grid resync initiated.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = $"Turbine {turbine.TurbineId} Local PLC Controller"
                    }));
                events.Add(ActionButtonCatalog.CreateReceiptEvent(
                    tick,
                    EngineId.TURBINE_SUBSYSTEMS,
                    "ACTION_BTN:TURBINE:REBOOT_PLC",
                    CommandType.REBOOT_TURBINE_CONTROLLER,
                    ActionButtonKind.ONE_SHOT,
                    turbine.TurbineId,
                    $"{scope}:REBOOT_PLC",
                    ActuatorProgressState.COMPLETED,
                    $"{turbine.TurbineId}: Local PLC reboot complete."));
                return turbine with
                {
                    GroundFaultAlarm = false,
                    YawTwistHangFault = false,
                    PlcHeartbeatOk = true,
                    ParkedByOperator = false,
                    TransitionPhase = TurbineTransitionPhase.STARTING_GRID_SYNC,
                    TransitionTicksRemaining = 1,
                    OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
                    ActivePowerMw = 0.0,
                    WindExposureTier = exposureTier,
                    Telemetry = tel with { RotorRpm = 3.2, PitchAngleDeg = 38.0, HoldingBrakeEngaged = false }
                };
            }

            return turbine with
            {
                TransitionTicksRemaining = rem,
                PlcHeartbeatOk = false,
                OperationalState = TurbineOperationalState.FAULT_TRIP,
                ActivePowerMw = 0.0,
                WindExposureTier = exposureTier,
                Telemetry = UpdateStoppedTelemetry(tel, weather, holdingBrake: true, turbine.NacelleFireActive)
            };
        }

        // Critical SCADA sensor hardware faults impact turbine safety or tracking efficiency!
        var unitSensors = turbine.Sensors;
        bool criticalTripSensorFailed = unitSensors is not null && unitSensors.Any(static s =>
            s.HardwareFaultActive
            && (s.SensorId.EndsWith("-GEAR-SPD", StringComparison.OrdinalIgnoreCase)
                || s.SensorId.EndsWith("-GND-IED", StringComparison.OrdinalIgnoreCase)));

        bool hasCatastrophicOrEmergencyLock = turbine.EmergencyStopLockout || turbine.CatastrophicFailure || turbine.NacelleFireActive;
        bool hasNonCatastrophicTrip = criticalTripSensorFailed || turbine.PitchLockoutActive || turbine.YawTwistHangFault || turbine.StormBroadsideDamageActive || turbine.GroundFaultAlarm || anySubsystemFaulted || (posture == PlantPosture.EMERGENCY_PLANT_TRIP && !plantEmergencyActive);

        // Execute realistic staged physical spin-down & park sequence (pitch -> breaker trip -> holding brake -> parked)
        // BEFORE non-catastrophic FAULT_TRIP short-circuits so operators can always spin down & park faulted units (e.g., ELEC-402) before engaging LOTO!
        if (!hasCatastrophicOrEmergencyLock && turbine.TransitionPhase == TurbineTransitionPhase.SPINNING_DOWN_PITCH)
        {
            int rem = turbine.TransitionTicksRemaining - 1;
            double rampFrac = rem > 0 ? 0.50 : 0.18;
            double pitchVal = rem > 0 ? 48.0 : 74.0;
            double nextRpm = Math.Round(Math.Max(2.2, tel.RotorRpm * (rem > 0 ? 0.58 : 0.45)), 2);
            double nextMw = hasNonCatastrophicTrip ? 0.0 : Math.Round(turbine.ActivePowerMw * rampFrac, 3);
            var nextPhase = rem > 0 ? TurbineTransitionPhase.SPINNING_DOWN_PITCH : TurbineTransitionPhase.SPINNING_DOWN_BREAKER;
            return turbine with
            {
                TransitionPhase = nextPhase,
                TransitionTicksRemaining = rem > 0 ? rem : 1,
                OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
                ActivePowerMw = nextMw,
                WindExposureTier = exposureTier,
                Telemetry = tel with
                {
                    RotorRpm = nextRpm,
                    GeneratorRpm = Math.Round(tel.GeneratorRpm * 0.5, 0),
                    PitchAngleDeg = pitchVal,
                    HoldingBrakeEngaged = false
                }
            };
        }

        if (!hasCatastrophicOrEmergencyLock && turbine.TransitionPhase == TurbineTransitionPhase.SPINNING_DOWN_BREAKER)
        {
            events.Add(new EventEnvelope(
                EventId: $"park-brk-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "TURBINE_BREAKER_OPENED_PARK",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                AlarmCode: null,
                Summary: $"{turbine.TurbineId}: Generator unloaded to 0.0 MW. MV unit breaker opened, rotor coasting to stop."));
            return turbine with
            {
                TransitionPhase = TurbineTransitionPhase.SPINNING_DOWN_BRAKE,
                TransitionTicksRemaining = 1,
                BreakerClosed = false,
                OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
                ActivePowerMw = 0.0,
                WindExposureTier = exposureTier,
                Telemetry = tel with
                {
                    RotorRpm = 1.4,
                    GeneratorRpm = 0.0,
                    PitchAngleDeg = 85.0,
                    HoldingBrakeEngaged = false
                }
            };
        }

        if (!hasCatastrophicOrEmergencyLock && turbine.TransitionPhase == TurbineTransitionPhase.SPINNING_DOWN_BRAKE)
        {
            events.Add(new EventEnvelope(
                EventId: $"park-done-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "TURBINE_PARK_COMPLETED",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                AlarmCode: null,
                Summary: $"{turbine.TurbineId}: Mechanical holding brake engaged (0.0 RPM, 88° feather). Unit parked."));
            return turbine with
            {
                TransitionPhase = TurbineTransitionPhase.NONE,
                TransitionTicksRemaining = 0,
                ParkedByOperator = true,
                BreakerClosed = false,
                OperationalState = hasNonCatastrophicTrip ? TurbineOperationalState.FAULT_TRIP : TurbineOperationalState.PITCH_TO_FEATHER,
                ActivePowerMw = 0.0,
                WindExposureTier = exposureTier,
                Telemetry = UpdateStoppedTelemetry(tel, weather, holdingBrake: true, fireActive: false)
            };
        }

        if (hasCatastrophicOrEmergencyLock || hasNonCatastrophicTrip)
        {
            return turbine with
            {
                TransitionPhase = TurbineTransitionPhase.NONE,
                TransitionTicksRemaining = 0,
                OperationalState = TurbineOperationalState.FAULT_TRIP,
                ActivePowerMw = 0.0,
                BreakerClosed = !turbine.ParkedByOperator && !(turbine.EmergencyStopLockout || turbine.PitchLockoutActive || turbine.YawTwistHangFault || turbine.CatastrophicFailure || turbine.NacelleFireActive || posture == PlantPosture.EMERGENCY_PLANT_TRIP) && turbine.BreakerClosed,
                PlcHeartbeatOk = !anySubsystemFaulted,
                WindExposureTier = exposureTier,
                Telemetry = UpdateStoppedTelemetry(tel, weather, holdingBrake: true, turbine.NacelleFireActive)
            };
        }

        // BL-030: Active down-tower cable untwist cycle (pauses generation while nacelle unwinds to 0.0 turns, then resumes cleanly).
        if (turbine.YawUntwistTicksRemaining > 0)
        {
            int remUntwist = Math.Max(0, turbine.YawUntwistTicksRemaining - stepMinutes);
            double fracLeft = turbine.YawUntwistTicksRemaining > 0
                ? remUntwist / (double)turbine.YawUntwistTicksRemaining
                : 0.0;
            double unwoundTwist = remUntwist == 0 ? 0.0 : Math.Round(tel.CableTwistTurns * fracLeft, 3);
            if (remUntwist == 0)
            {
                events.Add(new EventEnvelope(
                    EventId: $"yaw-untwist-done-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "YAW_CABLE_UNTWIST_COMPLETED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "YAW-104",
                    Summary: $"{turbine.TurbineId}: Down-tower cable untwist complete (0.00 turns). Returning to generation.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = $"{turbine.TurbineId}-PLC-YAWN",
                        ["sensorId"] = $"{turbine.TurbineId}-YAW-TWIST",
                        ["sensorSource"] = $"Yaw Cable Twist Counter ({turbine.TurbineId}-PLC-YAWN)"
                    }));
            }
            return turbine with
            {
                YawUntwistTicksRemaining = remUntwist,
                OperationalState = remUntwist > 0 ? TurbineOperationalState.YAW_CABLE_UNTWIST : TurbineOperationalState.NOMINAL,
                ActivePowerMw = 0.0,
                BreakerClosed = remUntwist == 0 && !turbine.ParkedByOperator,
                WindExposureTier = exposureTier,
                Telemetry = UpdateStoppedTelemetry(tel, weather, holdingBrake: false, fireActive: false) with
                {
                    CableTwistTurns = unwoundTwist,
                    YawAngleDeg = Math.Round((weather.WindDirectionDeg + turbine.WakeSteeringOffsetDeg + 360.0) % 360.0, 1)
                }
            };
        }

        // Execute realistic staged startup sequence (release brake -> freewheel & sync breaker -> ramp up)!
        if (turbine.TransitionPhase == TurbineTransitionPhase.STARTING_BRAKE_RELEASE)
        {
            return turbine with
            {
                TransitionPhase = TurbineTransitionPhase.STARTING_GRID_SYNC,
                TransitionTicksRemaining = 2,
                ParkedByOperator = false,
                OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
                ActivePowerMw = 0.0,
                WindExposureTier = exposureTier,
                Telemetry = tel with
                {
                    RotorRpm = 2.8,
                    GeneratorRpm = 240.0,
                    PitchAngleDeg = 42.0,
                    HoldingBrakeEngaged = false
                }
            };
        }

        double startupRampFactor = 1.0;
        if (turbine.TransitionPhase == TurbineTransitionPhase.STARTING_GRID_SYNC)
        {
            int rem = turbine.TransitionTicksRemaining - 1;
            turbine = turbine with
            {
                BreakerClosed = true,
                TransitionPhase = rem > 0 ? TurbineTransitionPhase.STARTING_GRID_SYNC : TurbineTransitionPhase.NONE,
                TransitionTicksRemaining = Math.Max(0, rem)
            };
            startupRampFactor = rem > 0 ? 0.42 : 0.85;
            if (rem <= 0)
            {
                events.Add(new EventEnvelope(
                    EventId: $"start-done-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "TURBINE_STARTUP_COMPLETED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                    AlarmCode: null,
                    Summary: $"{turbine.TurbineId}: Unit breaker closed. Generator synchronized to grid."));
            }
        }

        TurbineModelCapabilities modelCaps = TurbineModelCapabilities.DefaultFor(turbine.Archetype);
        TurbineModelPreset? resolvedModel = null;
        if (models is not null && models.TryGetValue(turbine.ModelId, out var matchedModel))
        {
            resolvedModel = matchedModel;
            modelCaps = matchedModel.EffectiveCapabilities;
        }

        if (turbine.ParkedByOperator || !turbine.BreakerClosed)
        {
            var parkedHtr = EvaluateBladeHeaterStep(
                turbine,
                modelCaps,
                weather,
                turbine.BladeIceAccumulationPct,
                stepMinutes,
                tick,
                rng,
                events);
            var parkedHvac = EvaluateNacelleCoolingAndHvacStep(
                turbine,
                modelCaps,
                weather,
                turbine.IntakeFilterFoulingPct,
                turbine.RatedPowerMw,
                stepMinutes,
                tick,
                rng,
                events);
            double parkedMelt = (parkedHtr.Engaged ? 1.40 : 0.0) + (weather.AmbientTempC >= 3.0 ? 0.30 : 0.0);
            double parkedIce = Math.Round(Math.Clamp(turbine.BladeIceAccumulationPct - (parkedMelt * stepMinutes), 0.0, 100.0), 2);
            var stoppedTel = UpdateStoppedTelemetry(tel, weather, holdingBrake: true, fireActive: false) with
            {
                HeatersActive = parkedHtr.Engaged
            };
            var stoppedOpState = !turbine.ParkedByOperator && turbine.OperationalState == TurbineOperationalState.FAULT_TRIP
                ? TurbineOperationalState.FAULT_TRIP
                : TurbineOperationalState.PITCH_TO_FEATHER;
            return turbine with
            {
                OperationalState = stoppedOpState,
                ActivePowerMw = 0.0,
                WindExposureTier = exposureTier,
                BladeHeaterDrawMw = parkedHtr.DrawMw,
                BladeHeaterRuntimeHours = parkedHtr.RuntimeHours,
                BladeHeaterHoursSinceService = parkedHtr.HoursSinceService,
                BladeHeaterFaulted = parkedHtr.Faulted,
                HvacDrawMw = parkedHvac.DrawMw,
                HvacRuntimeHours = parkedHvac.RuntimeHours,
                HvacHoursSinceLastService = parkedHvac.HoursSinceLastService,
                HvacCoolingFaulted = parkedHvac.CoolingFaulted,
                AmbientThermalDeratePct = 0.0,
                BladeIceAccumulationPct = parkedIce,
                Telemetry = stoppedTel
            };
        }

        double cutIn = 3.0;
        double cutOut = 25.0;
        double reCutIn = 20.0;
        double rawPowerMw;
        double ratedRef = turbine.RatedPowerMw > 0.0
            ? turbine.RatedPowerMw
            : (turbine.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS ? 6.0 : 3.0);

        if (resolvedModel is not null)
        {
            cutIn = resolvedModel.CutInWindSpeedMps;
            cutOut = resolvedModel.CutOutWindSpeedMps;
            reCutIn = resolvedModel.ReCutInWindSpeedMps;
            rawPowerMw = resolvedModel.InterpolatePowerMw(wind.EffectiveWindSpeedMps);
        }
        else
        {
            double normalized = Math.Clamp((wind.EffectiveWindSpeedMps - cutIn) / 8.5, 0.0, 1.0);
            rawPowerMw = wind.EffectiveWindSpeedMps < cutIn || wind.EffectiveWindSpeedMps >= cutOut
                ? 0.0
                : ratedRef * normalized;
        }

        // BL-071: High-Wind Ride-Through (HWRT) progressive power taper & true re-cut-in hysteresis
        bool hwrtEnabled = turbine.HighWindOperationMode == HighWindOperationMode.HIGH_WIND_RIDE_THROUGH
            && modelCaps.HighWindRideThroughSupported
            && modelCaps.HwrtRampStartMps.HasValue
            && modelCaps.HwrtFinalCutOutMps.HasValue
            && modelCaps.HwrtFinalCutOutMps.Value > modelCaps.HwrtRampStartMps.Value;
        double effectiveCutOut = hwrtEnabled ? modelCaps.HwrtFinalCutOutMps!.Value : cutOut;
        bool nextHighWindLatched = turbine.HighWindCutOutLatched;
        if (wind.EffectiveWindSpeedMps >= effectiveCutOut)
        {
            nextHighWindLatched = true;
        }
        else if (nextHighWindLatched && wind.EffectiveWindSpeedMps <= reCutIn)
        {
            nextHighWindLatched = false;
        }

        bool hwrtActiveNow = false;
        double hwrtPitchExtraDeg = 0.0;
        double hwrtFatigueFactor = 1.0;
        double hwrtTowerVibExtra = 0.0;
        if (!nextHighWindLatched && hwrtEnabled && wind.EffectiveWindSpeedMps >= modelCaps.HwrtRampStartMps!.Value && wind.EffectiveWindSpeedMps < effectiveCutOut)
        {
            hwrtActiveNow = true;
            double rampStart = modelCaps.HwrtRampStartMps!.Value;
            double taperRatio = Math.Clamp((effectiveCutOut - wind.EffectiveWindSpeedMps) / Math.Max(0.5, effectiveCutOut - rampStart), 0.08, 1.0);
            rawPowerMw = ratedRef * taperRatio;
            hwrtPitchExtraDeg = (1.0 - taperRatio) * 32.0;
            hwrtFatigueFactor = 1.35;
            hwrtTowerVibExtra = 0.40 * (1.0 - taperRatio);
            if (!turbine.HwrtActive)
            {
                events.Add(new EventEnvelope(
                    EventId: $"wind-105-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "TURBINE_HWRT_ACTIVE",
                    Severity: AlarmSeverity.ADVISORY,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "WIND-105",
                    Summary: $"{turbine.TurbineId}: High-Wind Ride-Through active ({wind.EffectiveWindSpeedMps:F1} m/s). Progressively tapering output to {taperRatio * 100.0:F0}% rated."));
            }
        }

        // BL-029: Deterministic convective thunderstorm direct lightning strike evaluation
        if (weather.PrecipitationMmph >= 8.0 && weather.FreeStreamWindSpeedMps >= 12.0 && !turbine.CatastrophicFailure)
        {
            double strikeProb = Math.Clamp(0.0022 * stepMinutes, 0.0, 0.08);
            if (rng.NextUnitDouble() < strikeProb)
            {
                turbine = ApplyDirectLightningStrike(turbine, tick, rng, events);
                tel = turbine.SafeTelemetry;
                if (turbine.GroundFaultAlarm || turbine.NacelleFireActive || !turbine.BreakerClosed)
                {
                    return turbine with
                    {
                        OperationalState = TurbineOperationalState.FAULT_TRIP,
                        ActivePowerMw = 0.0,
                        WindExposureTier = exposureTier
                    };
                }
            }
        }

        // BL-031: Compound Blackout / High-Wind Cut-Out Overspeed Crisis (ROTOR-501).
        // Healthy pitch backup (> 60% reserve) safely feathers blades; degraded reserve (<= 60%) risks uncontrolled rotor overspeed!
        if ((utilityBlackoutActive || wind.EffectiveWindSpeedMps >= effectiveCutOut)
            && wind.EffectiveWindSpeedMps >= cutIn
            && tel.PitchReservePct <= 60.0)
        {
            double nextGearWearOverspeed = Math.Min(100.0, Math.Round(tel.GearboxWearPct + 40.0, 2));
            double nextHealthOverspeed = Math.Max(5.0, Math.Round(turbine.OverallHealthPct - 35.0, 2));
            events.Add(new EventEnvelope(
                EventId: $"rotor-501-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "TURBINE_ROTOR_OVERSPEED_EMERGENCY",
                Severity: AlarmSeverity.EMERGENCY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "ROTOR-501",
                Summary: $"{turbine.TurbineId}: Uncontrolled rotor overspeed detected. Pitch backup reserve ({tel.PitchReservePct:F0}%) failed to feather during {(utilityBlackoutActive ? "utility blackout load rejection" : $"high-wind cut-out ({wind.EffectiveWindSpeedMps:F1} m/s)")}. Drivetrain damage and hard lockout active.",
                Metadata: new Dictionary<string, string>
                {
                    ["controllerModuleId"] = $"{turbine.TurbineId}-PLC-PTCH",
                    ["sensorId"] = $"{turbine.TurbineId}-GEAR-SPD",
                    ["sensorSource"] = $"High-Speed Shaft Overspeed Tachometer & Pitch PLC ({turbine.TurbineId}-PLC-PTCH)",
                    ["pitchReservePct"] = $"{tel.PitchReservePct:F1}%",
                    ["trigger"] = utilityBlackoutActive ? "UTILITY_BLACKOUT" : "HIGH_WIND_CUTOUT"
                }));

            return turbine with
            {
                OperationalState = TurbineOperationalState.FAULT_TRIP,
                ActivePowerMw = 0.0,
                BreakerClosed = false,
                CatastrophicFailure = true,
                PitchLockoutActive = true,
                OverallHealthPct = nextHealthOverspeed,
                WindExposureTier = exposureTier,
                Telemetry = UpdateStoppedTelemetry(tel, weather, holdingBrake: true, fireActive: false) with
                {
                    GearboxWearPct = nextGearWearOverspeed,
                    GearboxVibrationMmS = 9.5,
                    BrakePadWearPct = Math.Min(100.0, Math.Round(tel.BrakePadWearPct + 25.0, 2)),
                    PitchReservePct = Math.Max(15.0, Math.Round(tel.PitchReservePct - 18.0, 1))
                }
            };
        }

        if (posture == PlantPosture.STORM_HIGH_WIND_SAFE_MODE || nextHighWindLatched || wind.EffectiveWindSpeedMps >= effectiveCutOut)
        {
            double cutOutQ = ComputeReactivePowerMvar(turbine, modelCaps, poiReactiveTargetMvar, fleetUnitCount, utilityBlackoutActive, isSpinningOnline: false);
            var cutOutTel = UpdateStoppedTelemetry(tel, weather, holdingBrake: false, fireActive: false);
            if (Math.Abs(cutOutQ) > 0.01)
            {
                cutOutTel = cutOutTel with
                {
                    ConverterTempC = Math.Round(Math.Max(cutOutTel.ConverterTempC, weather.AmbientTempC + 20.0 + (Math.Abs(cutOutQ) * 4.0)), 1)
                };
            }
            return turbine with
            {
                OperationalState = TurbineOperationalState.HIGH_WIND_WARN,
                ActivePowerMw = 0.0,
                ReactivePowerMvar = cutOutQ,
                WindExposureTier = exposureTier,
                HighWindCutOutLatched = nextHighWindLatched,
                HwrtActive = false,
                Telemetry = cutOutTel
            };
        }

        // BL-075: Per-turbine environmental overrides & Ultrasonic Bat Deterrent retrofit evaluation
        var envOv = turbine.SafeEnvironmentalOverrides;
        bool unitShadowEnabled = !envOv.InheritFleet && envOv.ShadowFlickerOverride != ComplianceOverrideSetting.INHERIT
            ? envOv.ShadowFlickerOverride == ComplianceOverrideSetting.FORCE_ON
            : weather.ShadowFlickerCurtailmentEnabled;
        bool unitShadowCurtail = weather.ShadowFlickerWindowActive && unitShadowEnabled;

        bool batOnlyWindow = weather.WildlifeCurtailmentActive && weather.AvianFlockActivityRatio < 0.35 && weather.BatActivityRatio >= 0.30;
        bool unitWildlifeCurtail = weather.WildlifeCurtailmentActive;
        if (batOnlyWindow && turbine.HasRetrofit("ULTRASONIC_BAT"))
        {
            // Ultrasonic bat deterrent array keeps unit online during bat-only curtailment windows!
            unitWildlifeCurtail = false;
        }
        else if (!envOv.InheritFleet && envOv.BatCurtailmentOverride != ComplianceOverrideSetting.INHERIT && batOnlyWindow)
        {
            unitWildlifeCurtail = envOv.BatCurtailmentOverride == ComplianceOverrideSetting.FORCE_ON;
        }

        if (unitWildlifeCurtail || unitShadowCurtail)
        {
            double curtQ = ComputeReactivePowerMvar(turbine, modelCaps, poiReactiveTargetMvar, fleetUnitCount, utilityBlackoutActive, isSpinningOnline: false);
            var curtTel = UpdateStoppedTelemetry(tel, weather, holdingBrake: false, fireActive: false) with
            {
                PitchAngleDeg = 76.0,
                RotorRpm = 0.8
            };
            if (Math.Abs(curtQ) > 0.01)
            {
                curtTel = curtTel with
                {
                    ConverterTempC = Math.Round(Math.Max(curtTel.ConverterTempC, weather.AmbientTempC + 20.0 + (Math.Abs(curtQ) * 4.0)), 1)
                };
            }
            return turbine with
            {
                OperationalState = TurbineOperationalState.CURTAILMENT,
                ActivePowerMw = 0.0,
                ReactivePowerMvar = curtQ,
                WindExposureTier = exposureTier,
                Telemetry = curtTel
            };
        }

        if (wind.EffectiveWindSpeedMps < cutIn)
        {
            double lullQ = ComputeReactivePowerMvar(turbine, modelCaps, poiReactiveTargetMvar, fleetUnitCount, utilityBlackoutActive, isSpinningOnline: false);
            var lullTel = UpdateStoppedTelemetry(tel, weather, holdingBrake: false, fireActive: false);
            if (Math.Abs(lullQ) > 0.01)
            {
                lullTel = lullTel with
                {
                    ConverterTempC = Math.Round(Math.Max(lullTel.ConverterTempC, weather.AmbientTempC + 20.0 + (Math.Abs(lullQ) * 4.0)), 1)
                };
            }
            return turbine with
            {
                OperationalState = TurbineOperationalState.STANDBY,
                ActivePowerMw = 0.0,
                ReactivePowerMvar = lullQ,
                WindExposureTier = exposureTier,
                Telemetry = lullTel
            };
        }

        // Apply selectable blade pitch / prop feathering algorithm efficiency & wear modifiers!
        var (algoPowerFactor, algoWearFactor, algoPitchBiasDeg) = EvaluatePitchAlgorithmModifiers(
            turbine.PitchAlgorithm,
            wind.EffectiveWindSpeedMps,
            wind.WakeDeficitRatio,
            exposureTier);

        double criticalSensorAeroFactor = (turbine.Sensors is not null && turbine.Sensors.Any(static s =>
            s.HardwareFaultActive
            && (s.SensorId.EndsWith("-NAC-ANEM", StringComparison.OrdinalIgnoreCase)
                || s.SensorId.EndsWith("-PITCH-RES", StringComparison.OrdinalIgnoreCase))))
            ? 0.86
            : 1.0;

        // BL-070: Health & thermal protection interlock for Power Boost (> 100% rated output)
        bool boostBackedOff = turbine.BoostAutoBackoffActive;
        if (turbine.DerateCapPct > 100.1)
        {
            bool unsafeForBoost = turbine.OverallHealthPct < 75.0
                || turbine.ThermalDerateActive
                || tel.GearboxOilLevelPct <= LowGearOilThresholdPct
                || tel.GearboxVibrationMmS >= 2.8;
            if (unsafeForBoost)
            {
                turbine = turbine with
                {
                    DerateCapPct = 100.0,
                    TargetDerateCapPct = null,
                    BoostAutoBackoffActive = true
                };
                boostBackedOff = true;
                events.Add(new EventEnvelope(
                    EventId: $"pwr-boost-backoff-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "POWER_BOOST_AUTO_BACKOFF",
                    Severity: AlarmSeverity.ADVISORY,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "PWR-206",
                    Summary: $"{turbine.TurbineId}: Power Boost automatically backed off to 100% Rated due to thermal/health protection margin."));
            }
        }
        else if (turbine.DerateCapPct <= 100.0 && boostBackedOff && !turbine.ThermalDerateActive && turbine.OverallHealthPct >= 75.0)
        {
            boostBackedOff = false;
        }

        double postureFactor = posture == PlantPosture.CURTAILMENT_GRID_HOLD ? 0.25 : 1.0;
        double derateFactor = turbine.DerateCapPct / 100.0;
        double boostExcessRatio = Math.Max(0.0, derateFactor - 1.0);
        double boostWearFactor = boostExcessRatio > 0.0
            ? 1.0 + (boostExcessRatio * 6.5) + (boostExcessRatio * boostExcessRatio * 10.0)
            : 1.0;
        double boostThermalPenaltyC = boostExcessRatio * 85.0;
        // BL-026 + BL-063: Blade Icing Accumulation & Electro-Thermal Anti-Icing / Reliability Physics
        double prevIcePct = turbine.BladeIceAccumulationPct;
        bool icingWeatherActive = weather.AmbientTempC <= 1.5 && (weather.PrecipitationMmph >= 0.3 || wind.BladeIceAccumulationPct >= 2.0);
        var heaterEval = EvaluateBladeHeaterStep(
            turbine,
            modelCaps,
            weather,
            prevIcePct,
            stepMinutes,
            tick,
            rng,
            events);
        bool bladeHeatersEngaged = heaterEval.Engaged;
        double heaterDrawMw = heaterEval.DrawMw;
        double iceAccretionPerMin = icingWeatherActive
            ? (0.18 + Math.Min(0.45, weather.PrecipitationMmph * 0.07))
            : 0.0;
        double iceMeltPerMin = 0.0;
        if (weather.AmbientTempC >= 3.0)
        {
            iceMeltPerMin += 0.25 + ((weather.AmbientTempC - 3.0) * 0.04);
        }
        if (bladeHeatersEngaged)
        {
            // Light/moderate ice (<= 35%) melts in-flight; heavy ice (> 35%) requires parked/feathered rotor for full de-icing!
            iceMeltPerMin += prevIcePct <= 35.0 ? 0.55 : 0.14;
        }
        double nextIcePct = Math.Round(Math.Clamp(prevIcePct + ((iceAccretionPerMin - iceMeltPerMin) * stepMinutes), 0.0, 100.0), 2);
        double iceAeroFactor = Math.Clamp(1.0 - (nextIcePct * 0.0085), 0.45, 1.0);

        if (prevIcePct < 20.0 && nextIcePct >= 20.0)
        {
            events.Add(new EventEnvelope(
                EventId: $"ice-201-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "TURBINE_BLADE_ICING_WARNING",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "ICE-201",
                Summary: $"{turbine.TurbineId}: Blade ice accretion reached {nextIcePct:F0}%. Aerodynamic drag and rotor imbalance vibration elevated.",
                Metadata: new Dictionary<string, string>
                {
                    ["controllerModuleId"] = $"{turbine.TurbineId}-PLC-PTCH",
                    ["sensorId"] = $"{turbine.TurbineId}-BLD-STRAIN",
                    ["sensorSource"] = $"Hub Pitch PLC & Blade Root Strain ({turbine.TurbineId}-PLC-PTCH)"
                }));
        }
        else if (prevIcePct < 45.0 && nextIcePct >= 45.0)
        {
            events.Add(new EventEnvelope(
                EventId: $"ice-401-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "TURBINE_HEAVY_BLADE_ICING_CRITICAL",
                Severity: AlarmSeverity.CRITICAL,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "ICE-401",
                Summary: $"{turbine.TurbineId}: Heavy blade icing ({nextIcePct:F0}%) exceeded in-flight melt capacity.",
                Metadata: new Dictionary<string, string>
                {
                    ["controllerModuleId"] = $"{turbine.TurbineId}-PLC-PTCH",
                    ["sensorId"] = $"{turbine.TurbineId}-BLD-STRAIN",
                    ["sensorSource"] = $"Hub Pitch PLC & Blade Root Strain ({turbine.TurbineId}-PLC-PTCH)"
                }));
        }

        // BL-027: Hidden Leading-Edge Erosion aerodynamic drag (negligible until gelcoat breaks through >35% LEE, then up to -12% AEP)
        double leeAeroFactor = tel.LeadingEdgeErosionPct <= 35.0
            ? 1.0
            : Math.Clamp(1.0 - ((tel.LeadingEdgeErosionPct - 35.0) * 0.0018), 0.88, 1.0);
        // BL-032: Air-density aerodynamic scaling (heat waves lower air density rho and peak aerodynamic capture)
        double airDensityFactor = weather.AirDensityKgM3 > 0.5
            ? Math.Clamp(weather.AirDensityKgM3 / 1.225, 0.82, 1.08)
            : 1.0;
        // BL-030: Deliberate Yaw-Offset Wake Steering cosine-squared output & cyclic yaw-wear trade-off!
        double yawSteeringRad = Math.Clamp(turbine.WakeSteeringOffsetDeg, -15.0, 15.0) * (Math.PI / 180.0);
        double yawSteeringPowerFactor = Math.Pow(Math.Cos(yawSteeringRad), 2.0);
        double yawSteeringWearFactor = 1.0 + ((Math.Abs(turbine.WakeSteeringOffsetDeg) / 15.0) * 0.14);
        double maxPowerCeiling = ratedRef * Math.Max(
            turbine.PitchAlgorithm == PitchFeatherAlgorithm.AGGRESSIVE_MAX_OUTPUT ? 1.06 : 1.0,
            derateFactor);
        // BL-075: Per-turbine Nighttime Low-Noise compliance mode & Serrated Blades retrofit
        bool isNightWindow = weather.MinuteOfDay < 360 || weather.MinuteOfDay >= 1320;
        bool nightLowNoiseActive = isNightWindow && turbine.SafeEnvironmentalOverrides.NightLowNoiseEnabled;
        double retrofitAeroFactor = (turbine.HasRetrofit("SERRATED_BLADES") ? 0.996 : 1.0)
            * (nightLowNoiseActive ? 0.92 : 1.0);
        double scaledAeroMw = rawPowerMw * airDensityFactor * yawSteeringPowerFactor * algoPowerFactor * criticalSensorAeroFactor * iceAeroFactor * leeAeroFactor * retrofitAeroFactor;
        double desiredPostDerateMw = derateFactor > 1.0
            ? Math.Min(maxPowerCeiling, scaledAeroMw * derateFactor) * postureFactor * startupRampFactor
            : Math.Min(maxPowerCeiling, scaledAeroMw) * postureFactor * derateFactor * startupRampFactor;
        double finalPowerMw = Math.Max(0.0, desiredPostDerateMw - heaterDrawMw);
        double loadRatio = Math.Clamp(finalPowerMw / Math.Max(0.1, ratedRef), 0.0, 1.15);

        // BL-032 + BL-064: Smoke/dust intake filter fouling, cooling hardware class, active HVAC reliability & OEM ambient thermal derating (> 30 C)
        bool smokeRecircActive = modelCaps.NacelleCoolingType != NacelleCoolingType.PASSIVE_VENT
            && turbine.HvacRecirculationMode == HvacRecirculationMode.SMOKE_RECIRC;
        double prevFoulingPct = turbine.IntakeFilterFoulingPct;
        double airborneParticulateRate = modelCaps.NacelleCoolingType == NacelleCoolingType.PASSIVE_VENT
            ? 0.0
            : (weather.SmokePlumeDensityRatio * 0.14) + (weather.DustStormIntensityRatio * 0.30);
        double nextFoulingPct = Math.Round(Math.Clamp(prevFoulingPct + (airborneParticulateRate * (smokeRecircActive ? 0.20 : 1.0) * stepMinutes), 0.0, 100.0), 2);
        double nextIntakeDpPa = Math.Round(Math.Clamp(Math.Max(tel.IntakeFilterDeltaPPa, 60.0 + (nextFoulingPct * 3.6)), 55.0, 420.0), 1);

        if (prevFoulingPct < 45.0 && nextFoulingPct >= 45.0)
        {
            events.Add(new EventEnvelope(
                EventId: $"cool-201-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "TURBINE_INTAKE_FILTER_FOULED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "COOL-201",
                Summary: $"{turbine.TurbineId}: Nacelle intake filter ΔP exceeded threshold ({nextIntakeDpPa:F0} Pa, {nextFoulingPct:F0}% fouled).",
                Metadata: new Dictionary<string, string>
                {
                    ["controllerModuleId"] = $"{turbine.TurbineId}-IO-NENV",
                    ["sensorId"] = $"{turbine.TurbineId}-AIR-FILT",
                    ["sensorSource"] = $"Nacelle Air Intake Filter ΔP ({turbine.TurbineId}-IO-NENV)"
                }));
        }

        var hvacEval = EvaluateNacelleCoolingAndHvacStep(
            turbine,
            modelCaps,
            weather,
            nextFoulingPct,
            ratedRef,
            stepMinutes,
            tick,
            rng,
            events);

        // Apply smooth OEM ambient thermal envelope derating above modelCaps.AmbientDerateStartC and HVAC parasitic draw
        double ambientThermalDeratePct = hvacEval.AmbientThermalDeratePct;
        if (ambientThermalDeratePct > 0.0)
        {
            finalPowerMw = Math.Round(finalPowerMw * (1.0 - (ambientThermalDeratePct / 100.0)), 3);
        }
        finalPowerMw = Math.Max(0.0, Math.Round(finalPowerMw - hvacEval.DrawMw, 3));
        loadRatio = Math.Clamp(finalPowerMw / Math.Max(0.1, ratedRef), 0.0, 1.15);

        double foulingThermalPenaltyC = (nextFoulingPct * 0.42) + (smokeRecircActive ? 6.5 : 0.0) + boostThermalPenaltyC + hvacEval.InternalTempOffsetC;
        double nextStatorTempC = Math.Round(weather.AmbientTempC + 34.0 + (loadRatio * 26.0) + foulingThermalPenaltyC, 1);
        double nextConvTempC = Math.Round(weather.AmbientTempC + 24.0 + (loadRatio * 21.0) + (foulingThermalPenaltyC * 0.92), 1);
        bool nextThermalDerate = ambientThermalDeratePct >= 1.0;
        bool thermalTripOccurred = false;

        if ((tel.StatorWindingTempC < 95.0 && nextStatorTempC >= 95.0) || (tel.ConverterTempC < 82.0 && nextConvTempC >= 82.0))
        {
            events.Add(new EventEnvelope(
                EventId: $"therm-201-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "TURBINE_THERMAL_WARNING",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "THERM-201",
                Summary: $"{turbine.TurbineId}: Winding/converter temperatures elevated (Stator {nextStatorTempC:F1} °C, Conv {nextConvTempC:F1} °C).",
                Metadata: new Dictionary<string, string>
                {
                    ["controllerModuleId"] = $"{turbine.TurbineId}-PLC-CONV",
                    ["sensorId"] = $"{turbine.TurbineId}-CONV-COOL",
                    ["sensorSource"] = $"Converter & Stator Cooling Loop Monitor ({turbine.TurbineId}-PLC-CONV)"
                }));
        }

        if (nextStatorTempC >= 112.0 || nextConvTempC >= 96.0)
        {
            thermalTripOccurred = true;
            finalPowerMw = 0.0;
            loadRatio = 0.0;
            events.Add(new EventEnvelope(
                EventId: $"therm-401-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "TURBINE_OVERTEMP_TRIP",
                Severity: AlarmSeverity.CRITICAL,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "THERM-401",
                Summary: $"{turbine.TurbineId}: Over-temperature protective trip (Stator {nextStatorTempC:F1} °C, Conv {nextConvTempC:F1} °C, filter fouling {nextFoulingPct:F0}%). Breaker opened.",
                Metadata: new Dictionary<string, string>
                {
                    ["controllerModuleId"] = $"{turbine.TurbineId}-PLC-CONV",
                    ["sensorId"] = $"{turbine.TurbineId}-CONV-COOL",
                    ["sensorSource"] = $"Converter & Stator Cooling Loop Monitor ({turbine.TurbineId}-PLC-CONV)"
                }));
        }
        else if (nextStatorTempC >= 102.0 || nextConvTempC >= 88.0)
        {
            nextThermalDerate = true;
            finalPowerMw = Math.Round(finalPowerMw * 0.70, 3);
            loadRatio = Math.Clamp(finalPowerMw / Math.Max(0.1, ratedRef), 0.0, 1.0);
        }

        TurbineOperationalState opState;
        if (thermalTripOccurred)
        {
            opState = TurbineOperationalState.FAULT_TRIP;
        }
        else if (posture == PlantPosture.CURTAILMENT_GRID_HOLD)
        {
            opState = TurbineOperationalState.CURTAILMENT;
        }
        else if (turbine.DerateCapPct < 99.9 || nextThermalDerate)
        {
            opState = TurbineOperationalState.DERATED;
        }
        else
        {
            opState = finalPowerMw >= ratedRef * 0.98
                ? TurbineOperationalState.POWER_MAX
                : TurbineOperationalState.NOMINAL;
        }

        // Combined wear rate: aerodynamic wind exposure (leading-edge > mid-array > trailing-wake)
        // + selectable pitch/feathering algorithm + high-wind stress (>= 14 m/s) + low-oil friction penalty.
        double highWindFactor = wind.EffectiveWindSpeedMps >= 14.0
            ? 1.0 + ((wind.EffectiveWindSpeedMps - 13.5) * 0.45)
            : 1.0;
        double oilStressFactor = tel.GearboxOilLevelPct <= CriticalGearOilThresholdPct
            ? 3.5
            : (tel.GearboxOilLevelPct <= LowGearOilThresholdPct ? 1.65 : 1.0);
        double wearMult = exposureWearFactor * algoWearFactor * yawSteeringWearFactor * highWindFactor * oilStressFactor * boostWearFactor * hwrtFatigueFactor * (0.4 + (0.6 * Math.Min(1.0, derateFactor)));
        if (turbine.InspectionBoostTicksRemaining > 0)
        {
            wearMult *= 0.60;
        }

        // Multi-week Gearbox Oil (or Direct-Drive Main Bearing Lube) consumption:
        // Leading-edge turbines and aggressive feathering algorithms consume oil faster than trailing/conservative units.
        double prevOilPct = tel.GearboxOilLevelPct;
        double baseOilBurnPerMin = turbine.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS
            ? 0.00075
            : 0.00210;
        double oilBurn = baseOilBurnPerMin * stepMinutes * exposureWearFactor * algoWearFactor * highWindFactor * (0.55 + (0.45 * loadRatio));
        if (turbine.InspectionBoostTicksRemaining > 0)
        {
            oilBurn *= 0.70;
        }
        double nextOilPct = Math.Clamp(prevOilPct - oilBurn, 0.0, 100.0);

        bool nextCatastrophic = turbine.CatastrophicFailure;
        bool nextFire = turbine.NacelleFireActive;
        bool nextSmoke = tel.SmokeDetected;
        double nextHealthPct = Math.Clamp(turbine.OverallHealthPct - (0.0025 * stepMinutes * wearMult), 0.0, 100.0);

        // Edge-triggered progressive oil neglect escalation chain!
        if (prevOilPct > LowGearOilThresholdPct && nextOilPct <= LowGearOilThresholdPct && nextOilPct > CriticalGearOilThresholdPct)
        {
            EmitLowOilWarning(events, turbine.TurbineId, turbine.Archetype, nextOilPct, tick);
        }
        else if (prevOilPct > CriticalGearOilThresholdPct && nextOilPct <= CriticalGearOilThresholdPct && nextOilPct > CatastrophicGearOilThresholdPct)
        {
            EmitCriticalOilAlert(events, turbine.TurbineId, turbine.Archetype, nextOilPct, tick);
        }
        else if (prevOilPct > CatastrophicGearOilThresholdPct && nextOilPct <= CatastrophicGearOilThresholdPct)
        {
            nextCatastrophic = true;
            opState = TurbineOperationalState.FAULT_TRIP;
            finalPowerMw = 0.0;

            bool fireOccurs = rng.NextUnitDouble() < 0.45;
            if (fireOccurs)
            {
                nextFire = true;
                nextSmoke = true;
                nextHealthPct = Math.Min(nextHealthPct, 5.0);
                events.Add(new EventEnvelope(
                    EventId: $"fire-901-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "TURBINE_NACELLE_FIRE",
                    Severity: AlarmSeverity.EMERGENCY,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "FIRE-901",
                    Summary: $"{turbine.TurbineId}: Nacelle/gearbox fire detected. Thermal runaway from exhausted lubrication oil.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = $"Nacelle Optical Smoke & Thermal Fire Detector (FD-901 @ {turbine.TurbineId})",
                        ["gearboxOilPct"] = $"{nextOilPct:F1}%",
                        ["subsystem"] = "DRIVETRAIN_GEARBOX"
                    }));
            }
            else
            {
                nextHealthPct = Math.Min(nextHealthPct, 12.0);
                events.Add(new EventEnvelope(
                    EventId: $"gear-501-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "TURBINE_CATASTROPHIC_FAILURE",
                    Severity: AlarmSeverity.EMERGENCY,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "GEAR-501",
                    Summary: $"{turbine.TurbineId}: Catastrophic drivetrain seizure. Lubrication oil exhausted ({nextOilPct:F1}%). Unit offline.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = $"Gearbox Bearing Thermal & CMS Vibration Trip (VT-501 @ {turbine.TurbineId})",
                        ["gearboxOilPct"] = $"{nextOilPct:F1}%",
                        ["subsystem"] = "DRIVETRAIN_GEARBOX"
                    }));
            }
        }

        // Compute live component telemetry & per-component wear progression.
        bool isDirectDrive = turbine.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS;
        double rotorRpm = nextCatastrophic ? 0.0 : Math.Round((isDirectDrive ? 5.2 + (loadRatio * 6.0) : 7.5 + (loadRatio * 7.8)), 2);
        double basePitch = wind.EffectiveWindSpeedMps > 11.5
            ? Math.Clamp((wind.EffectiveWindSpeedMps - 11.0) * 1.9, 2.0, 26.0)
            : 1.5 + (1.0 - derateFactor) * 14.0;
        double pitchDeg = nextCatastrophic ? 88.0 : Math.Round(Math.Clamp(basePitch + algoPitchBiasDeg + hwrtPitchExtraDeg, 0.0, 72.0), 1);
        double genRpm = nextCatastrophic ? 0.0 : Math.Round(isDirectDrive ? rotorRpm : rotorRpm * 104.5, 0);

        double oilTempPenalty = nextFire ? 130.0 : (nextCatastrophic ? 78.0 : (nextOilPct <= CriticalGearOilThresholdPct ? 30.0 : (nextOilPct <= LowGearOilThresholdPct ? 11.0 : 0.0)));
        double gearOilTempC = Math.Round(weather.AmbientTempC + 26.0 + (loadRatio * 20.0) + oilTempPenalty + (boostThermalPenaltyC * 0.85), 1);
        double gearOilBar = nextCatastrophic ? 0.1 : Math.Round(nextOilPct <= CriticalGearOilThresholdPct ? 1.05 : (nextOilPct <= LowGearOilThresholdPct ? 2.15 : 3.25), 2);
        // BL-073: Predictive Drivetrain CMS — Leading-indicator ferrous micro-pitting progression
        // OilDebrisPpm climbs days ahead of CMS vibration spikes (stage 0..45 -> debris advisory GEAR-205 >= 65 ppm; stage > 45 -> spalling drives VIB-201 >= 2.8 mm/s)
        double pittingStressRate = isDirectDrive ? 0.0
            : ((boostExcessRatio > 0.0 ? 0.024 * (1.0 + boostExcessRatio * 10.0) : 0.0)
               + (nextOilPct <= 40.0 ? 0.018 : 0.0)
               + (gearOilTempC >= 70.0 ? 0.012 : 0.0)
               + (loadRatio >= 0.85 ? 0.0022 * wearMult : 0.0));
        double nextMicroPitting = isDirectDrive
            ? 0.0
            : Math.Round(Math.Clamp(turbine.BearingMicroPittingStage + (pittingStressRate * stepMinutes), 0.0, 100.0), 3);
        double spallingVibExtra = nextMicroPitting > 45.0
            ? (nextMicroPitting - 45.0) * 0.068
            : (nextMicroPitting * 0.006);
        double spallingWearExtra = nextMicroPitting > 45.0
            ? (nextMicroPitting - 45.0) * 0.0012 * stepMinutes
            : 0.0;

        double gearVibMmS = nextCatastrophic ? 9.8 : Math.Round(1.0 + (loadRatio * 0.7) + (nextIcePct * 0.065) + spallingVibExtra + (nextOilPct <= CriticalGearOilThresholdPct ? 4.8 : (nextOilPct <= LowGearOilThresholdPct ? 1.8 : 0.0)), 2);

        double rainErosionBoost = weather.PrecipitationMmph >= 1.0 ? 1.6 : 1.0;
        double lepProtectionScale = turbine.HasRetrofit("PROBLADE_LEP")
            ? 0.45
            : (turbine.LepCoatingActive ? 0.55 : 1.0);
        double nextLeadingEdgeErosion = Math.Clamp(tel.LeadingEdgeErosionPct + (0.0014 * stepMinutes * exposureWearFactor * highWindFactor * rainErosionBoost * lepProtectionScale), 0.0, 100.0);
        double nextGearWear = nextCatastrophic ? 100.0 : Math.Clamp(tel.GearboxWearPct + (0.0018 * stepMinutes * wearMult) + spallingWearExtra, 0.0, 100.0);
        double nextOilDebrisPpm = Math.Round(8.0 + (nextGearWear * 0.95) + (oilTempPenalty * 0.5) + (nextMicroPitting * 1.85), 1);
        double nextLubeFilterDpBar = Math.Round(0.35 + (nextGearWear * 0.018) + (nextMicroPitting * 0.014), 2);

        if ((modelCaps.HasOilDebrisMonitor || turbine.HasRetrofit("OIL_DEBRIS_CMS")) && tel.OilDebrisPpm < 65.0 && nextOilDebrisPpm >= 65.0)
        {
            events.Add(new EventEnvelope(
                EventId: $"gear-205-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "GEARBOX_OIL_DEBRIS_ADVISORY",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "GEAR-205",
                Summary: $"{turbine.TurbineId}: Gearbox oil ferrous wear debris reached {nextOilDebrisPpm:F1} ppm (threshold >= 65 ppm). Early bearing micro-pitting detected — dispatch Gearbox Oil Flush before CMS vibration escalates.",
                Metadata: new Dictionary<string, string>
                {
                    ["controllerModuleId"] = $"{turbine.TurbineId}-IO-DRVT",
                    ["sensorId"] = $"{turbine.TurbineId}-OIL-DEBRIS",
                    ["sensorSource"] = $"Gearbox Oil Ferrous Wear Debris ({turbine.TurbineId}-IO-DRVT)"
                }));
        }

        if (nextMicroPitting > 45.0 && tel.GearboxVibrationMmS < 2.8 && gearVibMmS >= 2.8 && !nextCatastrophic)
        {
            events.Add(new EventEnvelope(
                EventId: $"vib-201-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "DRIVETRAIN_VIBRATION_WARNING",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "VIB-201",
                Summary: $"{turbine.TurbineId}: Drivetrain CMS vibration elevated to {gearVibMmS:F2} mm/s (threshold >= 2.80 mm/s).",
                Metadata: new Dictionary<string, string>
                {
                    ["controllerModuleId"] = $"{turbine.TurbineId}-IO-DRVT",
                    ["sensorId"] = $"{turbine.TurbineId}-CMS-VIB",
                    ["sensorSource"] = $"Drivetrain CMS Vibration Sensor ({turbine.TurbineId}-IO-DRVT)"
                }));
        }
        double nextGenWear = Math.Clamp(tel.GeneratorWearPct + (0.0010 * stepMinutes * exposureWearFactor * (0.6 + 0.4 * loadRatio)), 0.0, 100.0);
        double nextBrakeWear = Math.Clamp(tel.BrakePadWearPct + (nextCatastrophic ? 18.0 : 0.0004 * stepMinutes * highWindFactor), 0.0, 100.0);
        double nextYawWear = Math.Clamp(tel.YawWearPct + (0.0008 * stepMinutes * exposureWearFactor), 0.0, 100.0);
        double nextConvWear = Math.Clamp(tel.ConverterWearPct + (0.0009 * stepMinutes * (0.5 + 0.5 * loadRatio)), 0.0, 100.0);

        double yawErr = Math.Round(rng.NextRange(-1.6, 1.6), 2);
        double acousticNoiseDba = ComputeAcousticNoiseDba(
            rotorRpm,
            wind.EffectiveWindSpeedMps,
            nextLeadingEdgeErosion,
            gearVibMmS,
            turbine.PitchAlgorithm,
            isDirectDrive);
        if (turbine.HasRetrofit("SERRATED_BLADES"))
        {
            acousticNoiseDba = Math.Round(Math.Max(32.0, acousticNoiseDba - 5.2), 1);
        }
        if (nightLowNoiseActive)
        {
            acousticNoiseDba = Math.Round(Math.Max(32.0, acousticNoiseDba - 8.0), 1);
        }

        // BL-075: Onshore nighttime residential acoustic permit monitoring (> 100.0 dBA emits NOISE-201 & erodes sentiment)
        if (isNightWindow
            && weather.SiteAccessMode == SiteAccessMode.ONSHORE
            && finalPowerMw > 0.1
            && acousticNoiseDba > 100.0
            && tel.AcousticNoiseDba <= 100.0)
        {
            events.Add(new EventEnvelope(
                EventId: $"noise-201-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "NIGHTTIME_ACOUSTIC_BREACH",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "NOISE-201",
                Summary: $"{turbine.TurbineId}: Nighttime onshore acoustic emission ({acousticNoiseDba:F1} dBA) exceeded 100.0 dBA residential permit. Enable Night Low-Noise mode or install Serrated Blades retrofit.",
                Metadata: new Dictionary<string, string>
                {
                    ["controllerModuleId"] = $"{turbine.TurbineId}-PLC-PTCH",
                    ["sensorId"] = $"{turbine.TurbineId}-ROTOR-ACOUST",
                    ["sensorSource"] = $"Rotor Acoustic Noise Monitor ({turbine.TurbineId}-PLC-PTCH)"
                }));
        }
        double nextBrakeWearRounded = Math.Round(Math.Clamp(nextBrakeWear + (turbine.YawBrakeDragActive ? 0.12 * stepMinutes : 0.0), 0.0, 100.0), 2);
        double yawDragHeatC = turbine.YawBrakeDragActive ? Math.Min(32.0, 14.0 + (tel.YawWearPct * 0.45)) : 0.0;
        double nextNacelleTempC = Math.Round(weather.AmbientTempC + 9.0 + yawDragHeatC + (nextFire ? 95.0 : 0.0), 1);
        double desiredYawDeg = (weather.WindDirectionDeg + turbine.WakeSteeringOffsetDeg + 360.0) % 360.0;
        double yawDeltaDeg = ((desiredYawDeg - tel.YawAngleDeg + 540.0) % 360.0) - 180.0;
        double nextCableTwist = Math.Round(Math.Clamp(tel.CableTwistTurns + (yawDeltaDeg / 360.0), -3.2, 3.2), 3);
        double prevAbsTwist = Math.Abs(tel.CableTwistTurns);
        double nextAbsTwist = Math.Abs(nextCableTwist);

        // BL-030: Automatic PLC cable untwist at >= 2.8 turns (or YAW-301 hang fault if yaw twist encoder hardware is faulted)
        int autoUntwistTicks = turbine.YawUntwistTicksRemaining;
        bool autoTwistHang = turbine.YawTwistHangFault;
        if (nextAbsTwist >= 2.8 && autoUntwistTicks == 0 && !nextCatastrophic)
        {
            bool yawEncFaulted = turbine.Sensors is not null && turbine.Sensors.Any(static s =>
                s.HardwareFaultActive && s.SensorId.EndsWith("-YAW-TWIST", StringComparison.OrdinalIgnoreCase));
            if (yawEncFaulted)
            {
                autoTwistHang = true;
                opState = TurbineOperationalState.FAULT_TRIP;
                finalPowerMw = 0.0;
            }
            else
            {
                autoUntwistTicks = 15;
                opState = TurbineOperationalState.YAW_CABLE_UNTWIST;
                finalPowerMw = 0.0;
                events.Add(new EventEnvelope(
                    EventId: $"yaw-auto-untwist-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "YAW_CABLE_UNTWIST_STARTED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "YAW-103",
                    Summary: $"{turbine.TurbineId}: Automatic down-tower cable untwist initiated at {nextCableTwist:+0.00;-0.00} turns (~15 min).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = $"{turbine.TurbineId}-PLC-YAWN",
                        ["sensorId"] = $"{turbine.TurbineId}-YAW-TWIST",
                        ["sensorSource"] = $"Yaw Cable Twist Counter ({turbine.TurbineId}-PLC-YAWN)"
                    }));
            }
        }

        // Authentic OEM threshold-crossing alerts tied 1:1 to their physical sensors & tracked PLC/I/O modules.
        if (prevAbsTwist < 2.2 && nextAbsTwist >= 2.2 && nextAbsTwist < 3.0)
        {
            events.Add(new EventEnvelope(
                EventId: $"yaw-202-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "YAW_CABLE_TWIST_WARNING",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "YAW-202",
                Summary: $"{turbine.TurbineId}: Yaw cable twist reached {nextCableTwist:+0.00;-0.00;0.00} turns (limit: ±3.0 turns).",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = $"Yaw Cable Twist Counter ({turbine.TurbineId})",
                    ["sensorId"] = $"{turbine.TurbineId}-YAW-TWIST",
                    ["controllerModuleId"] = $"{turbine.TurbineId}-PLC-YAWN"
                }));
        }

        if (prevAbsTwist < 3.0 && nextAbsTwist >= 3.0)
        {
            events.Add(new EventEnvelope(
                EventId: $"yaw-401-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "YAW_MAX_CABLE_TWIST_LIMIT",
                Severity: AlarmSeverity.CRITICAL,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "YAW-401",
                Summary: $"{turbine.TurbineId}: Maximum yaw cable twist limit reached ({nextCableTwist:+0.00;-0.00;0.00} turns).",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = $"Yaw Cable Twist Counter ({turbine.TurbineId})",
                    ["sensorId"] = $"{turbine.TurbineId}-YAW-TWIST",
                    ["controllerModuleId"] = $"{turbine.TurbineId}-PLC-YAWN"
                }));
        }
        if (tel.BrakePadWearPct < 65.0 && nextBrakeWearRounded >= 65.0)
        {
            events.Add(new EventEnvelope(
                EventId: $"brake-202-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "BRAKE_PAD_WEAR_WARNING",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "BRAKE-202",
                Summary: $"{turbine.TurbineId}: Holding brake pad wear reached {nextBrakeWearRounded:F1}% (limit: 65.0%).",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = $"Mechanical Brake Pad Wear Sensor ({turbine.TurbineId})",
                    ["sensorId"] = $"{turbine.TurbineId}-BRK-WEAR",
                    ["controllerModuleId"] = $"{turbine.TurbineId}-IO-BRAK"
                }));
        }

        if (tel.NacelleAmbientTempC < 45.0 && nextNacelleTempC >= 45.0 && !nextFire)
        {
            events.Add(new EventEnvelope(
                EventId: $"yaw-201-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "NACELLE_THERMAL_LOAD_WARNING",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "YAW-201",
                Summary: $"{turbine.TurbineId}: Nacelle ambient temperature exceeded threshold ({nextNacelleTempC:F1} °C, limit: 45.0 °C).",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = $"Nacelle Environmental Thermal Probe ({turbine.TurbineId})",
                    ["sensorId"] = $"{turbine.TurbineId}-NAC-ENV",
                    ["controllerModuleId"] = $"{turbine.TurbineId}-IO-NENV"
                }));
        }

        // BL-031: Pitch hydraulic / backup accumulator degradation under high cycling or seal seepage
        double prevPitchReserve = tel.PitchReservePct > 0.0 ? tel.PitchReservePct : 98.0;
        double pitchCyclicDecayPerMin = turbine.PitchSealSeepageRate
            + (turbine.PitchAlgorithm == PitchFeatherAlgorithm.AGGRESSIVE_MAX_OUTPUT ? 0.0025 : 0.0)
            + (wind.LocalTurbulenceRatio >= 0.25 ? 0.0020 : 0.0);
        double nextPitchReserve = Math.Round(Math.Clamp(prevPitchReserve - (pitchCyclicDecayPerMin * stepMinutes), 15.0, 100.0), 2);
        double nextBladePitchDelta = Math.Round(Math.Clamp(
            Math.Max(tel.BladePitchDeltaDeg, 0.15 + (wind.LocalTurbulenceRatio * 0.45)) + (turbine.PitchSealSeepageRate * 0.15 * stepMinutes),
            0.15,
            10.0), 2);
        bool nextPitchLockout = turbine.PitchLockoutActive;

        if (prevPitchReserve > 75.0 && nextPitchReserve <= 75.0)
        {
            events.Add(new EventEnvelope(
                EventId: $"pitch-201-wear-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "TURBINE_PITCH_RESERVE_WARNING",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "PITCH-201",
                Summary: $"{turbine.TurbineId}: Pitch backup accumulator/battery reserve dropped to {nextPitchReserve:F1}% (limit: 75.0%).",
                Metadata: new Dictionary<string, string>
                {
                    ["controllerModuleId"] = $"{turbine.TurbineId}-PLC-PTCH",
                    ["sensorId"] = $"{turbine.TurbineId}-PITCH-RESV",
                    ["sensorSource"] = $"Hub Pitch Backup Battery/Accumulator Reserve ({turbine.TurbineId}-PLC-PTCH)"
                }));
        }
        else if ((prevPitchReserve > 50.0 && nextPitchReserve <= 50.0) || (tel.BladePitchDeltaDeg < 3.0 && nextBladePitchDelta >= 3.0))
        {
            nextPitchLockout = true;
            opState = TurbineOperationalState.FAULT_TRIP;
            finalPowerMw = 0.0;
            events.Add(new EventEnvelope(
                EventId: $"pitch-401-wear-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "TURBINE_PITCH_LOCKOUT_CRITICAL",
                Severity: AlarmSeverity.CRITICAL,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "PITCH-401",
                Summary: $"{turbine.TurbineId}: Pitch safety lockout engaged (Reserve {nextPitchReserve:F1}%, Blade Asymmetry {nextBladePitchDelta:F2}°). Remote restart blocked.",
                Metadata: new Dictionary<string, string>
                {
                    ["controllerModuleId"] = $"{turbine.TurbineId}-PLC-PTCH",
                    ["sensorId"] = $"{turbine.TurbineId}-PITCH-RESV",
                    ["sensorSource"] = $"Hub Pitch Backup Battery/Accumulator Reserve ({turbine.TurbineId}-PLC-PTCH)"
                }));
        }

        double nextReactiveMvar = nextCatastrophic || thermalTripOccurred
            ? 0.0
            : ComputeReactivePowerMvar(turbine, modelCaps, poiReactiveTargetMvar, fleetUnitCount, utilityBlackoutActive, isSpinningOnline: finalPowerMw > 0.01);
        double statcomConvThermalC = Math.Abs(nextReactiveMvar) * 2.4;
        double nextConvTempWithQ = Math.Round(nextConvTempC + statcomConvThermalC, 1);

        var nextTel = tel with
        {
            RotorRpm = rotorRpm,
            PitchAngleDeg = pitchDeg,
            LeadingEdgeErosionPct = Math.Round(nextLeadingEdgeErosion, 2),
            GearboxOilLevelPct = Math.Round(nextOilPct, 3),
            GearboxOilTempC = gearOilTempC,
            GearboxOilPressureBar = gearOilBar,
            GearboxVibrationMmS = gearVibMmS,
            GearboxWearPct = Math.Round(nextGearWear, 2),
            GeneratorRpm = genRpm,
            StatorWindingTempC = nextStatorTempC,
            MainBearingTempC = Math.Round(weather.AmbientTempC + 22.0 + (loadRatio * 18.0) + (oilTempPenalty * 0.35), 1),
            CoolingFlowPct = Math.Round(Math.Clamp(98.0 - (nextGenWear * 0.15) - (nextFoulingPct * 0.55), 25.0, 100.0), 1),
            GeneratorWearPct = Math.Round(Math.Clamp(nextGenWear + (thermalTripOccurred ? 1.5 : 0.0), 0.0, 100.0), 2),
            HoldingBrakeEngaged = nextCatastrophic || thermalTripOccurred,
            BrakePadWearPct = nextBrakeWearRounded,
            BrakeDiscTempC = Math.Round(weather.AmbientTempC + (nextCatastrophic ? 95.0 : 16.0), 1),
            YawAngleDeg = Math.Round(desiredYawDeg, 1),
            YawErrorDeg = Math.Round(yawErr + turbine.WakeSteeringOffsetDeg, 2),
            CableTwistTurns = nextCableTwist,
            TowerVibrationMmS = Math.Round(0.55 + (loadRatio * 0.45) + (wind.LocalTurbulenceRatio * 2.4) + (nextIcePct * 0.045) + hwrtTowerVibExtra, 2),
            YawWearPct = Math.Round(nextYawWear, 2),
            SmokeDetected = nextSmoke,
            ConverterTempC = nextConvTempWithQ,
            TransformerTempC = Math.Round(weather.AmbientTempC + 28.0 + (loadRatio * 24.0) + (nextFoulingPct * 0.25), 1),
            ConverterWearPct = Math.Round(Math.Clamp(nextConvWear + (thermalTripOccurred ? 1.5 : 0.0), 0.0, 100.0), 2),
            NacelleAmbientTempC = Math.Round(nextNacelleTempC + (smokeRecircActive ? 4.5 : 0.0), 1),
            NacelleHumidityPct = Math.Round(weather.PrecipitationMmph >= 1.0 ? 74.0 : 46.0, 1),
            HeatersActive = bladeHeatersEngaged,
            AcousticNoiseDba = acousticNoiseDba,
            DcLinkVoltageV = Math.Round(nextCatastrophic || thermalTripOccurred ? 0.0 : 1095.0 + (loadRatio * 52.0), 1),
            GridSyncDeltaHz = Math.Round(nextCatastrophic || thermalTripOccurred ? 0.0 : 0.01 + (wind.LocalTurbulenceRatio * 0.08), 3),
            PowerFactor = Math.Round(nextCatastrophic || thermalTripOccurred ? 0.0 : Math.Clamp(0.995 - (loadRatio * 0.012), 0.95, 1.0), 3),
            ConverterCoolantTempC = Math.Round(weather.AmbientTempC + 19.0 + (loadRatio * 20.0) + (foulingThermalPenaltyC * 0.85), 1),
            StatorPhaseDeltaC = Math.Round(1.8 + (nextGenWear * 0.06) + (loadRatio * 1.4), 1),
            GenBearingDeTempC = Math.Round(weather.AmbientTempC + 24.0 + (loadRatio * 21.0) + (nextGenWear * 0.14), 1),
            GenBearingNdeTempC = Math.Round(weather.AmbientTempC + 20.0 + (loadRatio * 17.0) + (nextGenWear * 0.10), 1),
            OilDebrisPpm = nextOilDebrisPpm,
            LubeFilterDeltaPBar = nextLubeFilterDpBar,
            BladePitchDeltaDeg = nextBladePitchDelta,
            PitchReservePct = nextPitchReserve,
            BladeRootStrainUe = Math.Round(240.0 + (loadRatio * 640.0) + (nextIcePct * 11.5) + (nextLeadingEdgeErosion * 4.2) + (turbine.SubsurfaceDelaminationLatent ? 420.0 : 0.0) + (wind.LocalTurbulenceRatio * 220.0), 0),
            LightningStrikeCount = tel.LightningStrikeCount,
            IntakeFilterDeltaPPa = nextIntakeDpPa
        };

        return turbine with
        {
            OperationalState = opState,
            ActivePowerMw = Math.Round(finalPowerMw, 3),
            ReactivePowerMvar = nextReactiveMvar,
            BreakerClosed = !nextCatastrophic && !nextPitchLockout && !thermalTripOccurred && turbine.BreakerClosed,
            PlcHeartbeatOk = true,
            OverallHealthPct = Math.Round(nextHealthPct, 2),
            WearRateMultiplier = Math.Round(wearMult, 2),
            WindExposureTier = exposureTier,
            CatastrophicFailure = nextCatastrophic,
            NacelleFireActive = nextFire,
            PitchLockoutActive = nextPitchLockout,
            YawUntwistTicksRemaining = autoUntwistTicks,
            YawTwistHangFault = autoTwistHang,
            IntakeFilterFoulingPct = nextFoulingPct,
            ThermalDerateActive = nextThermalDerate,
            AmbientThermalDeratePct = ambientThermalDeratePct,
            HvacDrawMw = hvacEval.DrawMw,
            HvacRuntimeHours = hvacEval.RuntimeHours,
            HvacHoursSinceLastService = hvacEval.HoursSinceLastService,
            HvacCoolingFaulted = hvacEval.CoolingFaulted,
            BladeHeaterDrawMw = heaterDrawMw,
            BladeHeaterRuntimeHours = heaterEval.RuntimeHours,
            BladeHeaterHoursSinceService = heaterEval.HoursSinceService,
            BladeHeaterFaulted = heaterEval.Faulted,
            BladeIceAccumulationPct = nextIcePct,
            BoostAutoBackoffActive = boostBackedOff,
            BearingMicroPittingStage = nextMicroPitting,
            HighWindCutOutLatched = nextHighWindLatched,
            HwrtActive = hwrtActiveNow,
            Telemetry = nextTel
        };
    }

    private static TurbineUnitState ApplyDirectLightningStrike(
        TurbineUnitState current,
        long tick,
        ISeededRng rng,
        List<EventEnvelope> events)
    {
        var tel = current.SafeTelemetry;
        int nextStrikes = tel.LightningStrikeCount + 1;
        double integrityLoss = Math.Round(14.0 + (rng.NextUnitDouble() * 8.0), 1);
        double nextIntegrity = Math.Round(Math.Clamp(current.LpsReceptorIntegrityPct - integrityLoss, 0.0, 100.0), 1);

        if (nextIntegrity >= 55.0)
        {
            // Intact LPS shunts lightning surge cleanly to earth!
            tel = tel with { LightningStrikeCount = nextStrikes };
            events.Add(new EventEnvelope(
                EventId: $"lps-101-{current.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: current.TurbineId,
                EventType: "TURBINE_LIGHTNING_STRIKE_SHUNTED",
                Severity: AlarmSeverity.ADVISORY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "LPS-101",
                Summary: $"{current.TurbineId}: Direct lightning strike logged ({nextStrikes} total). Blade LPS shunted surge to ground.",
                Metadata: new Dictionary<string, string>
                {
                    ["controllerModuleId"] = $"{current.TurbineId}-RTU-CMS",
                    ["sensorId"] = $"{current.TurbineId}-LPS-CNT",
                    ["sensorSource"] = $"Blade Lightning Protection Strike Counter ({current.TurbineId}-RTU-CMS)",
                    ["strikeCount"] = nextStrikes.ToString()
                }));
            return current with
            {
                LpsReceptorIntegrityPct = nextIntegrity,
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
            events.Add(new EventEnvelope(
                EventId: $"lps-201-{current.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: current.TurbineId,
                EventType: "TURBINE_LIGHTNING_SURGE_TRIP",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "LPS-201",
                Summary: $"{current.TurbineId}: Direct lightning strike (#{nextStrikes}) triggered converter surge trip. LPS degradation suspected.",
                Metadata: new Dictionary<string, string>
                {
                    ["controllerModuleId"] = $"{current.TurbineId}-RTU-CMS",
                    ["sensorId"] = $"{current.TurbineId}-LPS-CNT",
                    ["sensorSource"] = $"Blade Lightning Protection Strike Counter ({current.TurbineId}-RTU-CMS)",
                    ["strikeCount"] = nextStrikes.ToString()
                }));
            return current with
            {
                GroundFaultAlarm = true,
                BreakerClosed = false,
                OperationalState = TurbineOperationalState.FAULT_TRIP,
                ActivePowerMw = 0.0,
                LpsReceptorIntegrityPct = nextIntegrity,
                OverallHealthPct = Math.Max(15.0, Math.Round(current.OverallHealthPct - 6.0, 2)),
                Telemetry = tel
            };
        }

        // Compromised LPS (< 25%): shattered blade tip composite + severe surge trip + 20% blade/nacelle fire chance!
        bool fireIgnited = rng.NextUnitDouble() < 0.20;
        tel = tel with
        {
            LightningStrikeCount = nextStrikes,
            LpsIntact = false,
            LeadingEdgeErosionPct = Math.Clamp(Math.Round(tel.LeadingEdgeErosionPct + 25.0, 2), 0.0, 100.0),
            SmokeDetected = fireIgnited || tel.SmokeDetected
        };
        events.Add(new EventEnvelope(
            EventId: $"lps-401-{current.TurbineId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: current.TurbineId,
            EventType: "TURBINE_LIGHTNING_BLADE_DAMAGE",
            Severity: fireIgnited ? AlarmSeverity.EMERGENCY : AlarmSeverity.CRITICAL,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: fireIgnited ? "FIRE-901" : "LPS-401",
            Summary: fireIgnited
                ? $"{current.TurbineId}: Compromised LPS failed during direct lightning strike (#{nextStrikes}). Blade/nacelle fire detected."
                : $"{current.TurbineId}: Direct lightning strike (#{nextStrikes}) bypassed compromised LPS receptor. Blade tip structural damage and converter surge trip.",
            Metadata: new Dictionary<string, string>
            {
                ["controllerModuleId"] = $"{current.TurbineId}-RTU-CMS",
                ["sensorId"] = $"{current.TurbineId}-LPS-CNT",
                ["sensorSource"] = $"Blade Lightning Protection Strike Counter ({current.TurbineId}-RTU-CMS)",
                ["strikeCount"] = nextStrikes.ToString()
            }));
        return current with
        {
            GroundFaultAlarm = true,
            BreakerClosed = false,
            OperationalState = TurbineOperationalState.FAULT_TRIP,
            ActivePowerMw = 0.0,
            SubsurfaceDelaminationLatent = true,
            NacelleFireActive = fireIgnited || current.NacelleFireActive,
            LpsReceptorIntegrityPct = nextIntegrity,
            OverallHealthPct = Math.Max(10.0, Math.Round(current.OverallHealthPct - 24.0, 2)),
            Telemetry = tel
        };
    }

    private static TurbineUnitState AbortInProgressTurbineActuators(
        TurbineUnitState unit,
        long tick,
        List<EventEnvelope> events,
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
        else if (unit.TransitionPhase is TurbineTransitionPhase.STARTING_BRAKE_RELEASE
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

        if (unit.YawUntwistTicksRemaining > 0)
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

        events.Add(new EventEnvelope(
            EventId: $"plc-abort-{unit.TurbineId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: unit.TurbineId,
            EventType: "TURBINE_ACTUATOR_ABORTED_PLC_OFFLINE",
            Severity: AlarmSeverity.WARNING,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "PLC-402",
            Summary: reason,
            Metadata: new Dictionary<string, string>
            {
                ["controllerModuleId"] = $"{unit.TurbineId}-PLC-CONV",
                ["sensorSource"] = $"Turbine {unit.TurbineId} Local PLC Controller"
            }));

        return unit with
        {
            TransitionPhase = TurbineTransitionPhase.NONE,
            TransitionTicksRemaining = 0,
            EmergencySysArmTicksRemaining = 0,
            TargetDerateCapPct = null,
            TargetPitchAlgorithm = null,
            PitchAlgorithmTransitionTicks = 0,
            TargetWakeSteeringOffsetDeg = null,
            YawUntwistTicksRemaining = 0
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

        PitchFeatherAlgorithm.NOISE_SUPPRESSION_TIP_TURBULENCE => (0.97, 0.94, 1.8),

        _ => (1.00, 1.00, 0.0)    // BALANCED_NOMINAL
    };

    private static void EmitLotoBlockedAdvisory(List<EventEnvelope> events, TurbineUnitState unit, long tick)
    {
        events.Add(new EventEnvelope(
            EventId: $"loto-203-{unit.TurbineId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: unit.TurbineId,
            EventType: "LOTO_COMMAND_BLOCKED",
            Severity: AlarmSeverity.ADVISORY,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "LOTO-203",
            Summary: $"{unit.TurbineId}: Control command blocked. LOTO active.",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = $"Safety Interlock & LOTO Panel ({unit.TurbineId})"
            }));
    }

    private static void EmitLockoutBlockedAdvisory(List<EventEnvelope> events, TurbineUnitState unit, long tick)
    {
        string needed = (!unit.EmergencyInspectionCompleted, !unit.EmergencyRepairCompleted) switch
        {
            (true, true) => "safety inspection AND mechanical brake/drivetrain repair",
            (true, false) => "safety inspection",
            (false, true) => "mechanical brake/drivetrain repair",
            _ => "active hazard clearance"
        };

        events.Add(new EventEnvelope(
            EventId: $"lock-201-{unit.TurbineId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: unit.TurbineId,
            EventType: "EMERGENCY_LOCKOUT_COMMAND_BLOCKED",
            Severity: AlarmSeverity.ADVISORY,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "LOCK-201",
            Summary: $"{unit.TurbineId}: Control command blocked. E-Stop lockout active (pending: {needed}).",
            Metadata: new Dictionary<string, string>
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

            string kindText = kind switch
            {
                RoutineInspectionKind.SAFETY_INSPECTION => "Safety Inspection",
                RoutineInspectionKind.GROUNDS_INSPECTION => "Grounds Inspection",
                _ => "Compliance Inspection"
            };

            current = current with
            {
                ComplianceRequestRaisedDay = currentDay,
                PendingComplianceKind = kind
            };

            events.Add(new EventEnvelope(
                EventId: $"maint-101-{current.TurbineId}-d{currentDay}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: current.TurbineId,
                EventType: "ROUTINE_MAINTENANCE_REQUESTED",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "MAINT-101",
                Summary: $"{current.TurbineId}: 30-day routine {kindText} due within {ComplianceGraceDays} days.",
                Metadata: new Dictionary<string, string>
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
                events.Add(new EventEnvelope(
                    EventId: $"maint-205-{current.TurbineId}-d{currentDay}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: current.TurbineId,
                    EventType: "COMPLIANCE_FINE_LEVIED",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "MAINT-205",
                    Summary: $"{current.TurbineId}: Compliance fine levied (${ComplianceFineUsd:N0}). Operated past 7-day routine inspection deadline.",
                    Metadata: new Dictionary<string, string>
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

        var rebootSensorIds = input.Commands
            .Where(static c => c.CommandType == CommandType.REBOOT_SENSOR)
            .Select(static c => c.Payload.TryGetValue("sensorId", out var sid) && !string.IsNullOrWhiteSpace(sid) ? sid : c.TargetEntityId)
            .Where(static s => !string.IsNullOrWhiteSpace(s))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var servicedSensorIds = input.IncomingEvents
            .Where(static e => e.EventType == "WORK_ORDER_COMPLETED" && e.Metadata is not null && e.Metadata.ContainsKey("targetSensorId"))
            .Select(static e => e.Metadata!["targetSensorId"])
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        double windFactor = 0.8 + Math.Clamp(localWind.EffectiveWindSpeedMps / 12.0, 0.2, 2.2);
        double exposureFactor = turbine.WindExposureTier switch
        {
            WindExposureTier.LEADING_EDGE => 1.25,
            WindExposureTier.MID_ARRAY => 1.0,
            _ => 0.90
        };

        var debugSensorActions = input.Commands
            .Where(static c => c.CommandType == CommandType.DEBUG_SET_SENSOR_STATE
                && c.Payload.ContainsKey("sensorId")
                && c.Payload.ContainsKey("action"))
            .ToDictionary(
                static c => c.Payload["sensorId"],
                static c => c.Payload["action"],
                StringComparer.OrdinalIgnoreCase);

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

            sensors[i] = SensorCatalog.AdvanceSensor(
                rec,
                EngineId.TURBINE_SUBSYSTEMS,
                input.Tick,
                currentDay,
                stepMinutes,
                stress,
                rebootRequested: rebootSensorIds.Contains(rec.SensorId),
                servicedCompleted: servicedSensorIds.Contains(rec.SensorId),
                glitchRoll01: rng.NextUnitDouble(),
                events);
        }

        return turbine with { Sensors = sensors };
    }

    private static TurbineComponentTelemetry UpdateStoppedTelemetry(
        TurbineComponentTelemetry tel,
        WeatherSiteState weather,
        bool holdingBrake,
        bool fireActive) =>
        tel with
        {
            RotorRpm = 0.0,
            PitchAngleDeg = 88.0,
            GeneratorRpm = 0.0,
            GearboxOilPressureBar = 0.0,
            GearboxOilTempC = Math.Round(fireActive ? 192.0 : Math.Max(weather.AmbientTempC + 8.0, tel.GearboxOilTempC - 0.8), 1),
            GearboxVibrationMmS = 0.1,
            HoldingBrakeEngaged = holdingBrake,
            TowerVibrationMmS = 0.2,
            NacelleAmbientTempC = Math.Round(weather.AmbientTempC + (fireActive ? 110.0 : 4.0), 1),
            HeatersActive = false,
            AcousticNoiseDba = Math.Round(32.0 + Math.Clamp(weather.FreeStreamWindSpeedMps * 0.45, 0.0, 12.0), 1)
        };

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
                events.Add(new EventEnvelope(
                    EventId: $"htr-401-90d-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "BLADE_HEATER_FAULT",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "HTR-401",
                    Summary: $"{turbine.TurbineId}: Blade heater contactor failed to engage ({daysSinceChecked}d since last test/service; > 90-day window). Drawing 0 kW until serviced.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = $"{turbine.TurbineId}-RTU-CMS",
                        ["sensorId"] = $"{turbine.TurbineId}-HTR-HRS",
                        ["sensorSource"] = $"Blade Heater Runtime Hours ({turbine.TurbineId}-RTU-CMS)"
                    }));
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
                events.Add(new EventEnvelope(
                    EventId: $"htr-401-wear-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "BLADE_HEATER_FAULT",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "HTR-401",
                    Summary: $"{turbine.TurbineId}: Blade anti-ice heater element/contactor burnout fault detected. De-icing disabled (0 kW) until serviced.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = $"{turbine.TurbineId}-RTU-CMS",
                        ["sensorId"] = $"{turbine.TurbineId}-HTR-HRS",
                        ["sensorSource"] = $"Blade Heater Runtime Hours ({turbine.TurbineId}-RTU-CMS)"
                    }));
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
                events.Add(new EventEnvelope(
                    EventId: $"hvac-401-90d-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "HVAC_CHILLER_FAULT",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "HVAC-401",
                    Summary: $"{turbine.TurbineId}: Active nacelle HVAC chiller failed to start ({daysSinceChecked}d since last test/service; > 90-day window). +14 °C thermal penalty until serviced.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = $"{turbine.TurbineId}-IO-NENV",
                        ["sensorId"] = $"{turbine.TurbineId}-HVAC-HRS",
                        ["sensorSource"] = $"Nacelle HVAC Chiller Runtime Hours ({turbine.TurbineId}-IO-NENV)"
                    }));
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
                events.Add(new EventEnvelope(
                    EventId: $"hvac-401-wear-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "HVAC_CHILLER_FAULT",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "HVAC-401",
                    Summary: $"{turbine.TurbineId}: Active nacelle HVAC chiller compressor burnout detected. +14 °C thermal penalty active until serviced.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = $"{turbine.TurbineId}-IO-NENV",
                        ["sensorId"] = $"{turbine.TurbineId}-HVAC-HRS",
                        ["sensorSource"] = $"Nacelle HVAC Chiller Runtime Hours ({turbine.TurbineId}-IO-NENV)"
                    }));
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

    /// <summary>
    /// BL-074: Evaluates external Yaw Control Power Backup during high-wind blackouts (AuxBusSource == DE_ENERGIZED &amp;&amp; wind &gt;= 18 m/s).
    /// Equipped units drain backup battery to hold nacelle into shifting storm gusts (recharging once BESS/Diesel restores aux bus);
    /// unequipped or depleted units stall broadside (&gt;35 deg), amplifying tower/blade structural damage and latching YAW-405.
    /// </summary>
    private static TurbineUnitState EvaluateStormYawBackupStep(
        TurbineUnitState turbine,
        TurbineWindSample wind,
        WeatherSiteState weather,
        AuxBusSource auxBusSource,
        TurbineModelCapabilities modelCaps,
        long tick,
        int stepMinutes,
        List<EventEnvelope> events)
    {
        if (turbine.LotoLocked || turbine.CatastrophicFailure)
        {
            return turbine;
        }

        bool hasBatt = modelCaps.HasYawBackupBattery || turbine.HasRetrofit("YAW_BACKUP_BATTERY");
        double extendedEnduranceScale = (modelCaps.HasYawBackupBattery && turbine.HasRetrofit("YAW_BACKUP_BATTERY")) ? 0.50 : 1.0;
        int currentDay = Math.Max(1, weather.DayNumber);
        int daysSinceTest = Math.Max(0, currentDay - turbine.YawBackupBatteryLastTestedDay);
        double nextHealthPct = turbine.YawBackupBatteryHealthPct;
        if (hasBatt && daysSinceTest > 90)
        {
            // Gradual calendar capacity degradation past 90-day test/service window
            double targetHealth = Math.Clamp(100.0 - ((daysSinceTest - 90) * 0.35), 35.0, 100.0);
            nextHealthPct = Math.Min(nextHealthPct, Math.Round(targetHealth, 2));
        }

        if (auxBusSource != AuxBusSource.DE_ENERGIZED)
        {
            if (hasBatt && turbine.YawBackupBatterySocPct < 100.0)
            {
                double recharged = Math.Round(Math.Clamp(turbine.YawBackupBatterySocPct + (0.80 * stepMinutes), 0.0, 100.0), 2);
                return turbine with { YawBackupBatterySocPct = recharged, YawBackupBatteryHealthPct = nextHealthPct };
            }
            return nextHealthPct < turbine.YawBackupBatteryHealthPct
                ? turbine with { YawBackupBatteryHealthPct = nextHealthPct }
                : turbine;
        }

        // Station aux bus is DE_ENERGIZED (blackout without BESS/Diesel black-start)
        if (wind.EffectiveWindSpeedMps < 18.0)
        {
            return nextHealthPct < turbine.YawBackupBatteryHealthPct
                ? turbine with { YawBackupBatteryHealthPct = nextHealthPct }
                : turbine;
        }

        // High-wind blackout (>= 18 m/s): shifting storm gusts demand active yaw torque!
        if (hasBatt && turbine.YawBackupBatterySocPct > 0.5)
        {
            double healthScale = 100.0 / Math.Max(35.0, nextHealthPct);
            double drain = 0.55 * stepMinutes * healthScale * extendedEnduranceScale;
            double prevSoc = turbine.YawBackupBatterySocPct;
            double nextSoc = Math.Round(Math.Clamp(prevSoc - drain, 0.0, 100.0), 2);

            if (prevSoc > 35.0 && nextSoc <= 35.0)
            {
                events.Add(new EventEnvelope(
                    EventId: $"yaw-205-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "YAW_BACKUP_BATTERY_LOW",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "YAW-205",
                    Summary: $"{turbine.TurbineId}: Yaw storm backup battery reserve dropped to {nextSoc:F0}% during blackout ({wind.EffectiveWindSpeedMps:F1} m/s). Restore BESS or Backup Diesel aux bus to prevent broadside storm damage.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = $"{turbine.TurbineId}-PLC-YAWN",
                        ["sensorId"] = $"{turbine.TurbineId}-YAW-BATT",
                        ["sensorSource"] = $"Yaw Backup Battery State of Charge ({turbine.TurbineId}-PLC-YAWN)"
                    }));
            }

            if (nextSoc > 0.5)
            {
                // Battery kept nacelle pointed safely into incoming storm winds!
                return turbine with
                {
                    YawBackupBatterySocPct = nextSoc,
                    YawBackupBatteryHealthPct = nextHealthPct
                };
            }

            // Battery depleted during this step -> fall through into broadside gust exposure!
            turbine = turbine with { YawBackupBatterySocPct = 0.0, YawBackupBatteryHealthPct = nextHealthPct };
        }

        // Unequipped or depleted yaw backup battery during high-wind blackout -> nacelle stalls broadside (>35 deg)!
        var tel = turbine.SafeTelemetry;
        double broadsideErrDeg = Math.Round(Math.Clamp(Math.Max(Math.Abs(tel.YawErrorDeg), 44.0) + (wind.LocalTurbulenceRatio * 18.0), 42.0, 75.0), 1);
        double nextTowerVib = Math.Round(Math.Max(tel.TowerVibrationMmS, 5.2 + (wind.EffectiveWindSpeedMps - 18.0) * 0.25), 2);
        double nextBladeStrain = Math.Round(Math.Max(tel.BladeRootStrainUe, 1650.0 + (wind.EffectiveWindSpeedMps - 18.0) * 45.0), 0);
        double nextYawWear = Math.Round(Math.Clamp(tel.YawWearPct + (0.35 * stepMinutes), 0.0, 100.0), 2);
        double nextHealth = Math.Round(Math.Clamp(turbine.OverallHealthPct - (0.45 * stepMinutes), 5.0, 100.0), 2);

        if (!turbine.StormBroadsideDamageActive)
        {
            events.Add(new EventEnvelope(
                EventId: $"yaw-405-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "TURBINE_STORM_BROADSIDE_DAMAGE",
                Severity: AlarmSeverity.CRITICAL,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "YAW-405",
                Summary: $"{turbine.TurbineId}: Nacelle stalled broadside ({broadsideErrDeg:F0}° yaw error) to {wind.EffectiveWindSpeedMps:F1} m/s blackout storm gusts ({(hasBatt ? "yaw backup battery depleted" : "no yaw backup battery equipped")}). Structural lockout active until Yaw & Nacelle service completes.",
                Metadata: new Dictionary<string, string>
                {
                    ["controllerModuleId"] = $"{turbine.TurbineId}-PLC-YAWN",
                    ["sensorId"] = $"{turbine.TurbineId}-TWR-VIB",
                    ["sensorSource"] = $"Tower Fore-Aft Accelerometer & Yaw Safety PLC ({turbine.TurbineId}-PLC-YAWN)"
                }));
        }

        return turbine with
        {
            OperationalState = TurbineOperationalState.FAULT_TRIP,
            ActivePowerMw = 0.0,
            ReactivePowerMvar = 0.0,
            BreakerClosed = false,
            StormBroadsideDamageActive = true,
            OverallHealthPct = nextHealth,
            YawBackupBatteryHealthPct = nextHealthPct,
            Telemetry = tel with
            {
                YawErrorDeg = broadsideErrDeg,
                TowerVibrationMmS = nextTowerVib,
                BladeRootStrainUe = nextBladeStrain,
                YawWearPct = nextYawWear
            }
        };
    }

    public static double ComputeAcousticNoiseDba(
        double rotorRpm,
        double localWindMps,
        double leadingEdgeErosionPct,
        double gearboxVibrationMmS,
        PitchFeatherAlgorithm pitchAlgorithm,
        bool isDirectDrive)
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
            PitchFeatherAlgorithm.NOISE_SUPPRESSION_TIP_TURBULENCE => -15.0,
            _ => 0.0
        };

        double driveDeltaDba = isDirectDrive ? -1.8 : 0.0;
        double rawDba = 76.0
            + (rotorRpm * 1.45)
            + (Math.Clamp(localWindMps, 0.0, 28.0) * 0.65)
            + (Math.Clamp(leadingEdgeErosionPct, 0.0, 100.0) * 0.08)
            + (Math.Clamp(gearboxVibrationMmS, 0.0, 12.0) * 0.85)
            + algoDeltaDba
            + driveDeltaDba;

        return Math.Round(Math.Clamp(rawDba, 32.0, 118.0), 1);
    }

    private static void EmitLowOilWarning(List<EventEnvelope> events, string turbineId, DrivetrainArchetype archetype, double oilPct, long tick)
    {
        string label = archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS ? "MAIN BEARING LUBE" : "GEARBOX OIL";
        events.Add(new EventEnvelope(
            EventId: $"gear-201-{turbineId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: turbineId,
            EventType: "LOW_GEARBOX_OIL_WARNING",
            Severity: AlarmSeverity.WARNING,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "GEAR-201",
            Summary: $"{turbineId}: Low {label} level ({oilPct:F1}%).",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = $"Gearbox Sump Level Transmitter (LT-201 @ {turbineId})",
                ["gearboxOilPct"] = $"{oilPct:F1}%",
                ["subsystem"] = "DRIVETRAIN_GEARBOX"
            }));
    }

    private static void EmitCriticalOilAlert(List<EventEnvelope> events, string turbineId, DrivetrainArchetype archetype, double oilPct, long tick)
    {
        string label = archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS ? "MAIN BEARING LUBE" : "GEARBOX OIL";
        events.Add(new EventEnvelope(
            EventId: $"gear-401-{turbineId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: turbineId,
            EventType: "CRITICAL_GEARBOX_OIL_ALERT",
            Severity: AlarmSeverity.CRITICAL,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "GEAR-401",
            Summary: $"{turbineId}: Critical {label} level ({oilPct:F1}%). Lubrication pressure critical.",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = $"Gearbox Sump Low-Low Switch (LSL-202 @ {turbineId})",
                ["gearboxOilPct"] = $"{oilPct:F1}%",
                ["subsystem"] = "DRIVETRAIN_GEARBOX"
            }));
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

        var trigger = input.IncomingEvents.FirstOrDefault(e =>
            e.Visibility == EventVisibility.INTERNAL_BUS_ONLY
            && e.EventType == "INTERNAL_GROUND_FAULT_TRIGGER"
            && e.TargetEntityId == input.TurbineId);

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

        var scadaAlarm = new EventEnvelope(
            EventId: $"elec402-{input.TurbineId}-t{input.Tick}",
            Tick: input.Tick,
            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: input.TurbineId,
            EventType: "TURBINE_GROUND_FAULT_TRIP",
            Severity: AlarmSeverity.CRITICAL,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: alarmCode,
            Summary: $"{input.TurbineId}: {alarmText}",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = $"Converter Ground-Fault Relay (IED-04 @ {input.TurbineId})",
                ["subsystem"] = "CONVERTER_ELECTRICAL"
            });

        return Task.FromResult(new SubsystemTickOutput(
            SubsystemId,
            input.TurbineId,
            input.Tick,
            input.Tick,
            t => t with
            {
                GroundFaultAlarm = true,
                NacelleMoistureAlert = triggerMoisture ? true : t.NacelleMoistureAlert
            },
            [scadaAlarm]));
    }
}
