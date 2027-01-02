using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;
using WindPark.Core.Presets;
using WindPark.Core.Rng;
using WindPark.Engines.TurbineSubsystems;

namespace WindPark.TurbinePhysicsLab;

/// <summary>
/// Steps the actual live <see cref="TurbineSubsystemsEngine"/> tick-by-tick (1 simulated min/tick)
/// through each lab scenario so generated charts overlay the real game behavior against the
/// 0.1 s aero-thermal reference solver.
/// </summary>
public sealed class LiveEngineComparisonHarness
{
    private readonly LoadedMapBundle _baseBundle;
    private readonly IReadOnlyDictionary<string, TurbineModelPreset> _models;

    public LiveEngineComparisonHarness(string dataDir, IReadOnlyDictionary<string, TurbineModelPreset> models)
    {
        _models = models;
        _baseBundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
    }

    public TraceResult Run(
        TurbineModelPreset preset,
        LabScenario scenario,
        double scadaTimeDilation = ReferenceAeroThermalSolver.DefaultScadaTimeDilation)
    {
        var baseWorld = MapPresetLoader.CreateInitialWorld(_baseBundle, initialWindSpeedMps: scenario.InitialWindMps);
        var templateTurbine = baseWorld.TurbineFleet.Turbines[0];
        var rp = preset.EffectiveRotorPhysics;

        // Seed initial state matching the scenario's OEM rotorPhysics conditions on the live engine (BL-182).
        bool isParked = scenario.InitialMode == LabInitialMode.ParkedStopped;
        bool isCurtailed = scenario.InitialMode == LabInitialMode.CurtailedIdle;
        bool isLowWind = scenario.InitialMode == LabInitialMode.LowWindRunning;

        double initWind = scenario.InitialWindMps;
        double cutIn = preset.CutInWindSpeedMps;
        double ratedWind = preset.RatedWindSpeedMps;
        double initRpm;
        double initPitch;
        if (isParked)
        {
            initRpm = 0.0;
            initPitch = 88.0;
        }
        else if (isCurtailed)
        {
            double windRatio = Math.Clamp((initWind - 1.5) / 14.0, 0.0, 1.4);
            double sizeScale = Math.Clamp(120.0 / Math.Max(45.0, preset.RotorDiameterM), 0.55, 1.35);
            double densityScale = Math.Sqrt(Math.Clamp(scenario.AirDensityKgM3 / 1.225, 0.72, 1.25));
            initRpm = initWind < 1.8 ? 0.0 : Math.Clamp(Math.Round((0.25 + (0.85 * windRatio)) * sizeScale * densityScale, 2), 0.2, Math.Min(1.5, rp.BrakeEngagementMaxRpm * 0.65));
            initPitch = 84.0;
        }
        else if (isLowWind)
        {
            double effW = Math.Max(initWind, cutIn * 0.85);
            double norm = Math.Clamp((effW - cutIn) / Math.Max(0.5, ratedWind - cutIn), 0.0, 1.0);
            initRpm = Math.Max(rp.MinOperatingRpm * 0.65, rp.MinOperatingRpm + (Math.Sqrt(norm) * (rp.RatedRotorRpm - rp.MinOperatingRpm)));
            initPitch = 2.0;
        }
        else
        {
            double norm = Math.Clamp((initWind - cutIn) / Math.Max(0.5, ratedWind - cutIn), 0.0, 1.0);
            initRpm = initWind < cutIn ? 0.0 : rp.MinOperatingRpm + (Math.Sqrt(norm) * (rp.RatedRotorRpm - rp.MinOperatingRpm));
            initPitch = initWind <= ratedWind ? 1.5 : Math.Clamp(1.5 + (2.35 * Math.Pow(initWind - ratedWind, 0.88)), 1.5, 30.0);
        }
        double initPowerMw = (isParked || isCurtailed)
            ? 0.0
            : preset.InterpolatePowerMw(initWind);

        var initTel = templateTurbine.SafeTelemetry with
        {
            RotorRpm = Math.Round(initRpm, 2),
            GeneratorRpm = initRpm <= 0.01 ? 0.0 : Math.Round(initRpm * rp.GearboxRatio, 0),
            PitchAngleDeg = Math.Round(initPitch, 1),
            HoldingBrakeEngaged = isParked,
            BrakeDiscTempC = scenario.AmbientTempC + (isParked ? 2.0 : 12.0),
            BrakePadWearPct = scenario.BrakePadWearPct,
            PitchReservePct = scenario.PitchReservePct,
            YawAngleDeg = baseWorld.WeatherSite.WindDirectionDeg,
            YawErrorDeg = scenario.YawErrorDeg,
            GearboxOilLevelPct = 95.0,
            StatorWindingTempC = scenario.AmbientTempC + 38.0,
            ConverterTempC = scenario.AmbientTempC + 30.0
        };

        var startTurbine = templateTurbine with
        {
            ModelId = preset.ModelId,
            Archetype = preset.Archetype,
            RatedPowerMw = preset.RatedPowerMw,
            RotorDiameterM = preset.RotorDiameterM,
            OperationalState = isParked
                ? TurbineOperationalState.PITCH_TO_FEATHER
                : (isCurtailed ? TurbineOperationalState.CURTAILMENT : TurbineOperationalState.NOMINAL),
            ActivePowerMw = initPowerMw,
            BreakerClosed = !isParked && !isCurtailed,
            ParkedByOperator = isParked,
            RemoteFleetControl = false,
            ManualFeatherOverride = false,
            TransitionPhase = TurbineTransitionPhase.NONE,
            TransitionTicksRemaining = 0,
            TransitionTotalTicks = 0,
            SpinDownEmergencyBraking = false,
            EmergencyStopLockout = false,
            CatastrophicFailure = false,
            NacelleFireActive = false,
            BladeIceAccumulationPct = scenario.BladeIcePct,
            OverallHealthPct = 98.0,
            Telemetry = initTel
        };

        var world = baseWorld with
        {
            TurbineFleet = baseWorld.TurbineFleet with { Turbines = [startTurbine] },
            WeatherSite = baseWorld.WeatherSite with
            {
                AmbientTempC = scenario.AmbientTempC,
                AirDensityKgM3 = scenario.AirDensityKgM3,
                FreeStreamWindSpeedMps = initWind,
                GustWindSpeedMps = initWind + 1.0,
                AvianCurtailmentActive = isCurtailed,
                TurbineWindSamples = new Dictionary<string, TurbineWindSample>(StringComparer.OrdinalIgnoreCase)
                {
                    [startTurbine.TurbineId] = new TurbineWindSample(initWind, 0.0, 0.08, scenario.BladeIcePct)
                }
            },
            PlantBessGrid = baseWorld.PlantBessGrid with
            {
                SubstationTier = Math.Max(baseWorld.PlantBessGrid.SubstationTier, preset.RequiredSubstationTier)
            }
        };

        var engine = new TurbineSubsystemsEngine(turbineModels: _models);
        int totalTicks = Math.Max(1, (int)Math.Ceiling((scenario.DurationSec * scadaTimeDilation) / 60.0));
        double secondsPerTick = 60.0 / Math.Max(0.1, scadaTimeDilation);
        int cmdIdx = 0;

        var samples = new List<TimeSeriesSample>(totalTicks + 2);
        var current = world.TurbineFleet.Turbines[0];
        samples.Add(ToSample(0.0, 0, initWind, current));

        bool curtailmentActive = isCurtailed;
        double cmdTriggerTimeSec = scenario.Commands.Count > 0 ? scenario.Commands[0].TimeSec : double.MaxValue;
        double prevBrakeTempC = current.SafeTelemetry.BrakeDiscTempC;
        double brakeEnergyJ = 0.0;

        for (int tick = 1; tick <= totalTicks; tick++)
        {
            double tSec = tick * secondsPerTick;
            double windMps = scenario.EvaluateWindMps(tSec);
            var commands = new List<CommandEnvelope>();
            var workingPlant = world.PlantBessGrid;

            while (cmdIdx < scenario.Commands.Count && tSec + 1e-6 >= scenario.Commands[cmdIdx].TimeSec)
            {
                var ev = scenario.Commands[cmdIdx++];
                string cmdId = $"lab-{scenario.ScenarioId}-{cmdIdx}-t{tick}";
                switch (ev.Kind)
                {
                    case LabCommandKind.NormalPark:
                        commands.Add(new CommandEnvelope(
                            cmdId, tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS,
                            current.TurbineId, CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK,
                            new Dictionary<string, string>()));
                        break;

                    case LabCommandKind.EmergencyStop:
                        commands.Add(new CommandEnvelope(
                            cmdId, tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS,
                            current.TurbineId, CommandType.EMERGENCY_STOP_TURBINE,
                            new Dictionary<string, string>()));
                        break;

                    case LabCommandKind.Startup:
                        curtailmentActive = false;
                        commands.Add(new CommandEnvelope(
                            cmdId, tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS,
                            current.TurbineId, CommandType.COMMAND_TURBINE_RESTART,
                            new Dictionary<string, string>()));
                        break;

                    case LabCommandKind.BreakerTripLoadRejection:
                        var assets = (workingPlant.ElectricalAssets ?? Array.Empty<ElectricalAssetState>())
                            .Select(a => string.Equals(a.AssetId, current.FeederId, StringComparison.OrdinalIgnoreCase)
                                ? a with { BreakerClosed = false }
                                : a)
                            .ToList();
                        workingPlant = workingPlant with { ElectricalAssets = assets };
                        break;

                    case LabCommandKind.EnterCurtailment:
                        curtailmentActive = true;
                        break;
                }
            }

            world = world with
            {
                Tick = tick,
                PlantBessGrid = workingPlant,
                WeatherSite = world.WeatherSite with
                {
                    FreeStreamWindSpeedMps = windMps,
                    GustWindSpeedMps = windMps + 1.0,
                    AvianCurtailmentActive = curtailmentActive,
                    TurbineWindSamples = new Dictionary<string, TurbineWindSample>(StringComparer.OrdinalIgnoreCase)
                    {
                        [current.TurbineId] = new TurbineWindSample(windMps, 0.0, 0.08, scenario.BladeIcePct)
                    }
                }
            };

            var input = new EngineTickInput(
                Tick: tick,
                SimulatedMinutesPerTick: 1,
                ReadOnlyWorld: world,
                Commands: commands,
                IncomingEvents: Array.Empty<EventEnvelope>(),
                Rng: new DeterministicRng(4242UL, engine.ModuleId, tick),
                IsOrchestratedInbox: true);

            var output = engine.ExecuteTickAsync(input, CancellationToken.None).GetAwaiter().GetResult();
            if (output.StatePatch is not null)
            {
                world = output.StatePatch(world);
            }

            current = world.TurbineFleet.Turbines[0];
            double curBrakeTempC = current.SafeTelemetry.BrakeDiscTempC;
            if (current.SafeTelemetry.HoldingBrakeEngaged || curBrakeTempC > prevBrakeTempC + 0.05)
            {
                double dT = curBrakeTempC - prevBrakeTempC;
                double coolingDeltaT = TurbineRotorDynamics.DiscCoolRatePerSec * (prevBrakeTempC - scenario.AmbientTempC) * secondsPerTick;
                double stepEnergyJ = rp.BrakeThermalCapacityKjPerC * 1000.0 * Math.Max(0.0, dT + coolingDeltaT);
                brakeEnergyJ += stepEnergyJ;
            }
            prevBrakeTempC = curBrakeTempC;
            samples.Add(ToSample(tSec, tick, windMps, current));
        }

        double initKeMj = 0.5 * rp.RotorInertiaKgM2
                          * Math.Pow(initRpm * (2.0 * Math.PI / 60.0), 2.0) / 1_000_000.0;
        var metrics = ReferenceAeroThermalSolver.ComputeMetrics(
            samples, scenario, rp, initRpm, initPitch, initKeMj,
            brakeEnergyJ: brakeEnergyJ, commandTriggerTime: cmdTriggerTimeSec, scadaTimeDilation: scadaTimeDilation);
        var invariants = ReferenceAeroThermalSolver.EvaluateInvariants(
            scenario, rp, samples, metrics, cmdTriggerTimeSec);
        return new TraceResult("Live Game Engine (1-min ticks)", samples, metrics, invariants);
    }

    private static TimeSeriesSample ToSample(double tSec, int tick, double windMps, TurbineUnitState unit)
    {
        var tel = unit.SafeTelemetry;
        string mode = unit.TransitionPhase != TurbineTransitionPhase.NONE
            ? unit.TransitionPhase.ToString()
            : unit.OperationalState.ToString();
        return new TimeSeriesSample(
            TimeSec: Math.Round(tSec, 2),
            SimulatedTick: tick,
            WindMps: Math.Round(windMps, 2),
            PitchDeg: Math.Round(tel.PitchAngleDeg, 2),
            RotorRpm: Math.Round(tel.RotorRpm, 3),
            GeneratorRpm: Math.Round(tel.GeneratorRpm, 1),
            ActiveMw: Math.Round(unit.ActivePowerMw, 3),
            AeroTorqueKnm: 0.0,
            GenTorqueKnm: 0.0,
            BrakeTorqueKnm: 0.0,
            FrictionTorqueKnm: 0.0,
            BrakeDiscTempC: Math.Round(tel.BrakeDiscTempC, 2),
            BrakePadWearPct: Math.Round(tel.BrakePadWearPct, 3),
            HoldingBrakeEngaged: tel.HoldingBrakeEngaged,
            BreakerClosed: unit.BreakerClosed,
            ModeLabel: mode);
    }
}
