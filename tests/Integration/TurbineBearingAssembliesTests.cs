using System.Text.Json;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;
using WindPark.Core.Presets;
using WindPark.Core.Rng;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WorkFleetEmergency;
using WindPark.Persistence;
using Xunit;

namespace WindPark.Tests.Integration;

public sealed class TurbineBearingAssembliesTests
{
    private static (SimulationWorldState World, LoadedMapBundle Bundle, string TurbineId) CreateWorld(
        string mapId = "texas-high-plains",
        string modelId = "geared-dfig-3mw",
        TurbineInternalState? internalOverride = null,
        Func<TurbineUnitState, TurbineUnitState>? unitPatch = null)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var model = bundle.TurbineModels[modelId];
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 11.0);
        var t0 = baseWorld.TurbineFleet.Turbines[0];
        var sensors = SensorCatalog.CreateDefaultTurbineSensors(t0.TurbineId, model.Archetype, 1, model.EffectiveCapabilities);
        var nextUnit = t0 with
        {
            ModelId = modelId,
            Archetype = model.Archetype,
            RatedPowerMw = model.RatedPowerMw,
            RotorDiameterM = model.RotorDiameterM,
            OperationalState = TurbineOperationalState.NOMINAL,
            BreakerClosed = true,
            ParkedByOperator = false,
            LotoLocked = false,
            PlcHeartbeatOk = true,
            Sensors = sensors
        };
        if (unitPatch is not null) nextUnit = unitPatch(nextUnit);

        var dom = baseWorld.DomainInternal ?? DomainInternalState.Default;
        var world = baseWorld with
        {
            WeatherSite = baseWorld.WeatherSite with
            {
                AmbientTempC = 25.0,
                FreeStreamWindSpeedMps = 11.0,
                CraneMobilizationAllowed = true,
                TurbineWindSamples = new Dictionary<string, TurbineWindSample>(StringComparer.OrdinalIgnoreCase)
                {
                    [t0.TurbineId] = new TurbineWindSample(11.0, 0.0, 0.14, 0.0)
                }
            },
            TurbineFleet = baseWorld.TurbineFleet with
            {
                Turbines = baseWorld.TurbineFleet.Turbines.Select((t, i) => i == 0 ? nextUnit : t).ToArray()
            },
            DomainInternal = internalOverride is null ? dom : dom.WithTurbine(t0.TurbineId, internalOverride)
        };
        return (world, bundle, t0.TurbineId);
    }

    private static async Task<SimulationWorldState> StepTurbineAsync(
        TurbineSubsystemsEngine engine,
        SimulationWorldState world,
        int ticks = 1,
        int stepMinutes = 1,
        IReadOnlyList<CommandEnvelope>? commands = null,
        IReadOnlyList<EventEnvelope>? events = null)
    {
        for (int i = 0; i < ticks; i++)
        {
            long nextTick = world.Tick + 1;
            var outp = await engine.ExecuteTickAsync(
                new EngineTickInput(nextTick, stepMinutes, world, i == 0 ? (commands ?? []) : [], i == 0 ? (events ?? []) : [],
                    new DeterministicRng(114001UL, "TURBINE_SUBSYSTEMS", nextTick)),
                CancellationToken.None);
            world = outp.StatePatch is not null ? outp.StatePatch(world) with { Tick = nextTick } : world with { Tick = nextTick };
        }
        return world;
    }

    [Fact]
    public async Task FiveBearingWearFields_StayStrippedFromScadaSnapshot_AndGbrgRtdRisesWithWear()
    {
        var (lowWorld, bundle, tid) = CreateWorld(internalOverride: new TurbineInternalState(GeneratorBearingWearPct: 0.0));
        var (highWorld, _, _) = CreateWorld(internalOverride: new TurbineInternalState(GeneratorBearingWearPct: 60.0));
        var eng = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);

        lowWorld = await StepTurbineAsync(eng, lowWorld, 1);
        highWorld = await StepTurbineAsync(eng, highWorld, 1);

        var lowSnap = ScadaSnapshotProjector.Project(lowWorld, [], []);
        var highSnap = ScadaSnapshotProjector.Project(highWorld, [], []);

        var lowGbrg = ScadaSensorStatusBuilder.FindSensorById(lowSnap, $"{tid}-GBRG-RTD");
        var highGbrg = ScadaSensorStatusBuilder.FindSensorById(highSnap, $"{tid}-GBRG-RTD");
        Assert.NotNull(lowGbrg);
        Assert.NotNull(highGbrg);
        Assert.True(highGbrg!.CurrentNumericValue > lowGbrg!.CurrentNumericValue + 10.0);

        string json = JsonSerializer.Serialize(highSnap);
        Assert.DoesNotContain("mainBearingWearPct", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("gearboxBearingWearPct", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("generatorBearingWearPct", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("pitchBearingWearPct", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("yawBearingWearPct", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("bearingTripOverrideCount", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GbrgRtd_CascadesCommsLossFromGeneratorController()
    {
        var (world, _, tid) = CreateWorld();
        var sup = new[]
        {
            new SubsystemSupervisionRecord($"{tid}-IO-GENR", EngineId.TURBINE_SUBSYSTEMS, CriticalityTier.TIER_2_SUBSYSTEM_SUPERVISED, SupervisionHealthState.COMMS_LOSS, 0, world.Tick, 1, "Lost")
        };
        var snap = ScadaSnapshotProjector.Project(world, [], sup);
        var gbrg = ScadaSensorStatusBuilder.FindSensorById(snap, $"{tid}-GBRG-RTD");
        Assert.NotNull(gbrg);
        Assert.Equal(ScadaSensorHealthLevel.COMMS_LOSS, gbrg!.HealthLevel);
    }

    [Fact]
    public async Task DirectDrive_HasZeroGearboxBearingWear_AndPitchExerciseRelievesIncipientWear()
    {
        var (ddWorld, bundle, ddId) = CreateWorld(modelId: "direct-drive-6mw");
        var eng = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);
        ddWorld = await StepTurbineAsync(eng, ddWorld, ticks: 5, stepMinutes: 60);
        Assert.Equal(0.0, (ddWorld.DomainInternal ?? DomainInternalState.Default).GetTurbine(ddId).GearboxBearingWearPct);

        // Parked turbine executes full-stroke 3-tick pitch exercise (88 -> 44 -> 0 -> 88)
        var (pWorld, _, pid) = CreateWorld(
            internalOverride: new TurbineInternalState(PitchBearingWearPct: 25.0),
            unitPatch: static u => u with
            {
                ParkedByOperator = true,
                BreakerClosed = false,
                OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
                LastPitchExerciseDay = 1,
                Telemetry = u.SafeTelemetry with { RotorRpm = 0.0, HoldingBrakeEngaged = true, PitchAngleDeg = 88.0 }
            });
        pWorld = pWorld with { WeatherSite = pWorld.WeatherSite with { DayNumber = 35 } };

        pWorld = await StepTurbineAsync(eng, pWorld, ticks: 1, commands:
        [
            new CommandEnvelope("ex", pWorld.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, pid, CommandType.COMMAND_TURBINE_PITCH_EXERCISE, new Dictionary<string, string>())
        ]);
        Assert.Equal(44.0, pWorld.TurbineFleet.Turbines.Single(t => t.TurbineId == pid).SafeTelemetry.PitchAngleDeg, 1);
        pWorld = await StepTurbineAsync(eng, pWorld, ticks: 1);
        Assert.Equal(0.0, pWorld.TurbineFleet.Turbines.Single(t => t.TurbineId == pid).SafeTelemetry.PitchAngleDeg, 1);
        pWorld = await StepTurbineAsync(eng, pWorld, ticks: 1);

        var after = pWorld.TurbineFleet.Turbines.Single(t => t.TurbineId == pid);
        Assert.Equal(88.0, after.SafeTelemetry.PitchAngleDeg, 1);
        Assert.Equal(35, after.LastPitchExerciseDay);
        Assert.True((pWorld.DomainInternal ?? DomainInternalState.Default).GetTurbine(pid).PitchBearingWearPct < 25.0);
    }

    [Fact]
    public async Task Stage2Trip_EscalatesToStage3Seizure_OnlyAfterRepeatedRestartOverrides()
    {
        var (world, bundle, tid) = CreateWorld(internalOverride: new TurbineInternalState(MainBearingWearPct: 82.0));
        var eng = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);

        // Stage 2: protective trip fires automatically and spins down smoothly (BL-199).
        world = await StepTurbineAsync(eng, world, ticks: 1);
        var tripped = world.TurbineFleet.Turbines.Single(t => t.TurbineId == tid);
        Assert.True(tripped.BearingOverridableTripActive);
        Assert.False(tripped.CatastrophicFailure);
        Assert.False(tripped.BreakerClosed);

        for (int i = 0; i < 15 && world.TurbineFleet.Turbines.Single(t => t.TurbineId == tid).TransitionPhase != TurbineTransitionPhase.NONE; i++)
        {
            world = await StepTurbineAsync(eng, world, ticks: 1);
        }

        // First override: clears trip with BRG-202 warning, NO catastrophic seizure
        world = await StepTurbineAsync(eng, world, ticks: 1, commands:
        [
            new CommandEnvelope("ovr1", world.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid, CommandType.COMMAND_TURBINE_RESTART, new Dictionary<string, string>())
        ]);
        var afterOvr1 = world.TurbineFleet.Turbines.Single(t => t.TurbineId == tid);
        Assert.False(afterOvr1.CatastrophicFailure);
        Assert.Equal(1, (world.DomainInternal ?? DomainInternalState.Default).GetTurbine(tid).BearingTripOverrideCount);

        // Re-trip because bearing is still >= 80% wear -> second override escalates to Stage 3 catastrophic seizure
        world = world with
        {
            TurbineFleet = world.TurbineFleet with
            {
                Turbines = world.TurbineFleet.Turbines.Select(t => t.TurbineId == tid ? t with { BearingOverridableTripActive = true, BreakerClosed = false, ParkedByOperator = true } : t).ToArray()
            }
        };
        world = await StepTurbineAsync(eng, world, ticks: 1, commands:
        [
            new CommandEnvelope("ovr2", world.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid, CommandType.COMMAND_TURBINE_RESTART, new Dictionary<string, string>())
        ]);
        var seized = world.TurbineFleet.Turbines.Single(t => t.TurbineId == tid);
        Assert.True(seized.CatastrophicFailure);
        Assert.False(seized.BreakerClosed);
    }

    [Fact]
    public async Task MultiDayBearingWorkOrder_SpawnsSequentialMasterAndDailyShiftChildren()
    {
        var (world, bundle, tid) = CreateWorld();
        var wfEng = new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels);
        var outp = await wfEng.ExecuteTickAsync(
            new EngineTickInput(1, 1, world,
            [
                new CommandEnvelope("gbx-brg", 1, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, tid,
                    CommandType.CREATE_WORK_ORDER,
                    new Dictionary<string, string> { ["templateId"] = "pw-gearbox-bearing-overhaul" })
            ], [], new DeterministicRng(114002UL, "WORK_FLEET_EMERGENCY", 1)),
            CancellationToken.None);
        var next = outp.StatePatch!(world);
        var master = Assert.Single(next.WorkEmergency.WorkOrders!, w => w.IsMasterWorkOrder);
        var children = next.WorkEmergency.WorkOrders!.Where(w => w.ParentWorkOrderId == master.WorkOrderId).OrderBy(w => w.PhaseIndex).ToList();
        Assert.Equal(4, children.Count);
        Assert.Equal(1, children[0].PhaseIndex);
        Assert.Equal(4, children[3].PhaseIndex);
        Assert.All(children, c => Assert.Equal(4, c.PhaseTotalCount));
    }

    [Fact]
    public async Task MajorBearingCraneProject_GatedByLotoAndWind_AndRestoresBearingHealth()
    {
        var (world, bundle, tid) = CreateWorld(
            internalOverride: new TurbineInternalState(MainBearingWearPct: 85.0),
            unitPatch: static u => u with
            {
                LotoLocked = true,
                ParkedByOperator = true,
                BreakerClosed = false,
                BearingOverridableTripActive = true,
                OperationalState = TurbineOperationalState.LOTO_MAINTENANCE
            });
        var wfEng = new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels);
        var turEng = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);

        var startOut = await wfEng.ExecuteTickAsync(
            new EngineTickInput(1, 1, world,
            [
                new CommandEnvelope("ord-brg", 1, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, tid,
                    CommandType.ORDER_TURBINE_BEARING_REPLACEMENT,
                    new Dictionary<string, string> { ["bearingKind"] = "REPLACE_MAIN_BEARING" })
            ], [], new DeterministicRng(114003UL, "WORK_FLEET_EMERGENCY", 1)),
            CancellationToken.None);
        world = startOut.StatePatch!(world) with { Tick = 1 };
        Assert.Equal(ConstructionProjectKind.REPLACE_MAIN_BEARING, world.WorkEmergency.ActiveConstructionProject!.ProjectKind);

        // Advance until crane mobilizes and completes lift
        EventEnvelope? replacedEv = null;
        for (int i = 0; i < 15; i++)
        {
            long nt = world.Tick + 1;
            var step = await wfEng.ExecuteTickAsync(
                new EngineTickInput(nt, 1, world, [], [], new DeterministicRng(114003UL, "WORK_FLEET_EMERGENCY", nt)),
                CancellationToken.None);
            world = step.StatePatch!(world) with { Tick = nt };
            replacedEv = step.EmittedEvents.FirstOrDefault(e => e.EventType == "TURBINE_BEARING_REPLACED");
            if (replacedEv is not null) break;
        }
        Assert.NotNull(replacedEv);

        world = await StepTurbineAsync(turEng, world, ticks: 1, events: [replacedEv!]);
        Assert.Equal(0.0, (world.DomainInternal ?? DomainInternalState.Default).GetTurbine(tid).MainBearingWearPct);
        Assert.False(world.TurbineFleet.Turbines.Single(t => t.TurbineId == tid).BearingOverridableTripActive);
    }

    [Fact]
    public void AgedLegacyFarm_SeedsDeterministicNonZeroBearingWear()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var mapList = Directory.GetFiles(Path.Combine(dataDir, "maps"), "*.json")
            .Select(p => Path.GetFileNameWithoutExtension(p))
            .ToList();
        LoadedMapBundle? legacyBundle = null;
        foreach (string id in mapList)
        {
            var b = MapPresetLoader.LoadMap(dataDir, id);
            if (string.Equals(b.Map.StartingArchetype, "AGED_LEGACY_FARM", StringComparison.OrdinalIgnoreCase))
            {
                legacyBundle = b;
                break;
            }
        }
        Assert.NotNull(legacyBundle);
        var world = MapPresetLoader.CreateInitialWorld(legacyBundle!, initialWindSpeedMps: 9.0);
        var t0 = world.TurbineFleet.Turbines[0];
        var ti = (world.DomainInternal ?? DomainInternalState.Default).GetTurbine(t0.TurbineId);
        Assert.True(ti.MainBearingWearPct >= 20.0);
        Assert.True(ti.GeneratorBearingWearPct >= 18.0);
    }
}
