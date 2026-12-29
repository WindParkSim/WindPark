using System.Text.Json;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;
using WindPark.Core.Presets;
using WindPark.Core.Rng;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Persistence;
using Xunit;

namespace WindPark.Tests.Integration;

public sealed class MultiLoopCoolingAndCoolerTopTests
{
    private static readonly string[] VerifiedCoolerTopModels =
    [
        "starter-low-wind-2p2mw",
        "cold-climate-dfig-3p6mw",
        "high-wind-class1-4p2mw",
        "mega-onshore-7p5mw",
        "direct-drive-6mw",
        "offshore-starter-6mw",
        "offshore-mega-18mw"
    ];

    private static readonly string[] ExcludedCoolerTopModels =
    [
        "compact-starter-0p85mw",
        "legacy-geared-1p5mw",
        "geared-dfig-3mw",
        "desert-high-temp-4mw",
        "mega-onshore-9mw",
        "offshore-direct-drive-10mw",
        "offshore-mega-15mw"
    ];

    private static (SimulationWorldState World, TurbineSubsystemsEngine Engine, string TurbineId) CreateFixture(
        string modelId,
        double ambientTempC = 32.0,
        double dustIntensity = 0.0,
        double smokeDensity = 0.0,
        SiteAccessMode siteAccess = SiteAccessMode.ONSHORE,
        TurbineInternalState? internalOverride = null,
        Func<TurbineUnitState, TurbineUnitState>? unitPatch = null)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var model = bundle.TurbineModels[modelId];
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 11.5);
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
        if (unitPatch is not null)
        {
            nextUnit = unitPatch(nextUnit);
        }

        var baseDom = baseWorld.DomainInternal ?? DomainInternalState.Default;
        var world = baseWorld with
        {
            WeatherSite = baseWorld.WeatherSite with
            {
                SiteAccessMode = siteAccess,
                AmbientTempC = ambientTempC,
                FreeStreamWindSpeedMps = 11.5,
                DustStormIntensityRatio = dustIntensity,
                SmokePlumeDensityRatio = smokeDensity,
                TurbineWindSamples = new Dictionary<string, TurbineWindSample>(StringComparer.OrdinalIgnoreCase)
                {
                    [t0.TurbineId] = new TurbineWindSample(11.5, 0.0, 0.08, 0.0)
                }
            },
            TurbineFleet = baseWorld.TurbineFleet with
            {
                Turbines = baseWorld.TurbineFleet.Turbines.Select((t, i) => i == 0 ? nextUnit : t).ToArray()
            },
            DomainInternal = internalOverride is null
                ? baseDom
                : baseDom.WithTurbine(t0.TurbineId, internalOverride)
        };

        var engine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);
        return (world, engine, t0.TurbineId);
    }

    private static async Task<SimulationWorldState> StepAsync(
        TurbineSubsystemsEngine engine,
        SimulationWorldState world,
        int ticks = 1,
        int stepMinutes = 1,
        IReadOnlyList<CommandEnvelope>? commands = null,
        IReadOnlyList<EventEnvelope>? events = null,
        ulong seed = 137001UL)
    {
        for (int i = 0; i < ticks; i++)
        {
            long nextTick = world.Tick + 1;
            var outp = await engine.ExecuteTickAsync(
                new EngineTickInput(
                    Tick: nextTick,
                    SimulatedMinutesPerTick: stepMinutes,
                    ReadOnlyWorld: world,
                    Commands: i == 0 ? (commands ?? []) : [],
                    IncomingEvents: i == 0 ? (events ?? []) : [],
                    Rng: new DeterministicRng(seed, "TURBINE_SUBSYSTEMS", nextTick)),
                CancellationToken.None);
            world = outp.StatePatch is not null ? outp.StatePatch(world) with { Tick = nextTick } : world with { Tick = nextTick };
        }
        return world;
    }

    [Fact]
    public void CoolerTopMatrix_ExactSevenVerifiedAndSevenExcluded_ZeroGhostSensors()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        Assert.Equal(14, bundle.TurbineModels.Count);

        foreach (string id in VerifiedCoolerTopModels)
        {
            Assert.True(bundle.TurbineModels.TryGetValue(id, out var model), $"Missing model {id}");
            var arch = model!.EffectiveCapabilities.CoolingArchitecture;
            Assert.NotNull(arch);
            Assert.True(arch!.HasFactoryCoolerTop, $"{id} must have factory CoolerTop");
            Assert.True(arch.SupportsExtendedCoolerTopUpgrade, $"{id} must support extended CoolerTop upgrade");

            var sensors = SensorCatalog.CreateDefaultTurbineSensors("TUR-001", model.Archetype, 1, model.EffectiveCapabilities);
            Assert.Contains(sensors, s => s.SensorId == "TUR-001-CTOP-DT");

            bool isDD = model.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS;
            Assert.Equal(!isDD, sensors.Any(s => s.SensorId == "TUR-001-GBX-CFLW"));
            Assert.Equal(!isDD, sensors.Any(s => s.SensorId == "TUR-001-GBX-CFAN"));
        }

        foreach (string id in ExcludedCoolerTopModels)
        {
            Assert.True(bundle.TurbineModels.TryGetValue(id, out var model), $"Missing model {id}");
            var arch = model!.EffectiveCapabilities.CoolingArchitecture;
            Assert.NotNull(arch);
            Assert.False(arch!.HasFactoryCoolerTop, $"{id} must NOT have factory CoolerTop");
            Assert.Equal(CoolerTopKind.NONE, arch.CoolerTopKind);
            Assert.False(arch.SupportsExtendedCoolerTopUpgrade, $"{id} must NOT support extended CoolerTop upgrade");

            var sensors = SensorCatalog.CreateDefaultTurbineSensors("TUR-001", model.Archetype, 1, model.EffectiveCapabilities);
            Assert.DoesNotContain(sensors, s => s.SensorId == "TUR-001-CTOP-DT");

            bool isDD = model.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS;
            Assert.Equal(!isDD, sensors.Any(s => s.SensorId == "TUR-001-GBX-CFLW"));
            Assert.Equal(!isDD, sensors.Any(s => s.SensorId == "TUR-001-GBX-CFAN"));
        }
    }

    [Fact]
    public async Task ManualBoost_IncreasesThermalMargin_ParasiticDraw_AndWear_AndHiddenWearStaysFirewalled()
    {
        var (autoWorld, autoEng, tid) = CreateFixture("geared-dfig-3mw", ambientTempC: 34.0);
        var (boostWorld, boostEng, _) = CreateFixture("geared-dfig-3mw", ambientTempC: 34.0);

        var boostCmds = new[] { "GEARBOX_OIL", "GENERATOR", "CONVERTER_GLYCOL" }
            .Select(loop => new CommandEnvelope(
                $"boost-{loop}", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid,
                CommandType.SET_COOLING_LOOP_MODE,
                new Dictionary<string, string> { ["loop"] = loop, ["mode"] = "MANUAL_BOOST" }))
            .ToArray();

        autoWorld = await StepAsync(autoEng, autoWorld, ticks: 6);
        boostWorld = await StepAsync(boostEng, boostWorld, ticks: 6, commands: boostCmds);

        var autoU = autoWorld.TurbineFleet.Turbines.Single(t => t.TurbineId == tid);
        var boostU = boostWorld.TurbineFleet.Turbines.Single(t => t.TurbineId == tid);
        Assert.True(boostU.CoolingBoostDrawMw > autoU.CoolingBoostDrawMw);
        Assert.True(boostU.SafeTelemetry.GearboxOilTempC < autoU.SafeTelemetry.GearboxOilTempC);
        Assert.True(boostU.SafeTelemetry.StatorWindingTempC < autoU.SafeTelemetry.StatorWindingTempC);
        Assert.True(boostU.SafeTelemetry.ConverterTempC < autoU.SafeTelemetry.ConverterTempC);

        var autoInt = (autoWorld.DomainInternal ?? DomainInternalState.Default).GetTurbine(tid);
        var boostInt = (boostWorld.DomainInternal ?? DomainInternalState.Default).GetTurbine(tid);
        Assert.True(boostInt.GearboxPumpWearPct > autoInt.GearboxPumpWearPct);
        Assert.True(boostInt.CoolingFanWearPct > autoInt.CoolingFanWearPct);

        string snapJson = JsonSerializer.Serialize(ScadaSnapshotProjector.Project(boostWorld, [], []));
        Assert.DoesNotContain("gearboxPumpWearPct", snapJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("coolingFanWearPct", snapJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("converterPumpWearPct", snapJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("converterCoolantSeepageRate", snapJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("coolerTopFoulingPct", snapJson, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task StandbyPumpFailover_SustainsCooling_AndOverhaulRestoresPrimary()
    {
        var (world, engine, tid) = CreateFixture(
            "cold-climate-dfig-3p6mw",
            unitPatch: static u => u with { GearboxPrimaryPumpFaulted = true });

        world = await StepAsync(engine, world, ticks: 1);
        Assert.True(world.TurbineFleet.Turbines.Single(t => t.TurbineId == tid).SafeTelemetry.GearboxOilCoolerFlowPct < 30.0);

        world = await StepAsync(engine, world, ticks: 1, commands:
        [
            new CommandEnvelope(
                "sw-stby", world.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid,
                CommandType.SWITCH_COOLING_STANDBY_PUMP,
                new Dictionary<string, string> { ["loop"] = "GEARBOX_OIL", ["pump"] = "STANDBY" })
        ]);
        var stby = world.TurbineFleet.Turbines.Single(t => t.TurbineId == tid);
        Assert.Equal(CoolingPumpSelection.STANDBY, stby.GearboxActivePump);
        Assert.True(stby.SafeTelemetry.GearboxOilCoolerFlowPct >= 85.0);

        world = await StepAsync(engine, world, ticks: 1, events:
        [
            new EventEnvelope(
                EventId: "wo-done-pump",
                Tick: world.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: tid,
                EventType: "WORK_ORDER_COMPLETED",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                AlarmCode: null,
                Summary: "Pump overhaul done",
                Metadata: new Dictionary<string, string>
                {
                    ["targetSubsystem"] = nameof(WorkOrderSubsystem.GENERATOR_STATOR),
                    ["workType"] = nameof(WorkOrderType.CORRECTIVE),
                    ["templateId"] = "pw-cooling-pump-overhaul"
                })
        ]);
        var repaired = world.TurbineFleet.Turbines.Single(t => t.TurbineId == tid);
        Assert.False(repaired.GearboxPrimaryPumpFaulted);
        Assert.Equal(CoolingPumpSelection.PRIMARY, repaired.GearboxActivePump);
    }

    [Fact]
    public async Task CoolerTopFouling_RespondsToDustAndSmoke_AndFinWashClearsIt()
    {
        var (world, engine, tid) = CreateFixture(
            "cold-climate-dfig-3p6mw",
            dustIntensity: 0.9,
            smokeDensity: 0.7,
            siteAccess: SiteAccessMode.OFFSHORE);

        world = await StepAsync(engine, world, ticks: 40, stepMinutes: 10);
        double fouled = (world.DomainInternal ?? DomainInternalState.Default).GetTurbine(tid).CoolerTopFoulingPct;
        Assert.True(fouled > 10.0, $"Expected CoolerTop fouling > 10%, got {fouled}");

        world = await StepAsync(engine, world, ticks: 1, stepMinutes: 1, events:
        [
            new EventEnvelope(
                EventId: "wo-done-wash",
                Tick: world.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: tid,
                EventType: "WORK_ORDER_COMPLETED",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                AlarmCode: null,
                Summary: "Fin wash done",
                Metadata: new Dictionary<string, string>
                {
                    ["targetSubsystem"] = nameof(WorkOrderSubsystem.CMS_ANCILLARY),
                    ["workType"] = nameof(WorkOrderType.PREVENTIVE),
                    ["templateId"] = "pw-coolertop-fin-wash"
                })
        ]);
        Assert.True((world.DomainInternal ?? DomainInternalState.Default).GetTurbine(tid).CoolerTopFoulingPct < 1.0);
    }

    [Fact]
    public async Task SaveMigration_RoundTripsNewCoolingInternalAndUnitFields()
    {
        var (world, engine, tid) = CreateFixture(
            "cold-climate-dfig-3p6mw",
            internalOverride: new TurbineInternalState(
                GearboxPumpWearPct: 42.5,
                CoolingFanWearPct: 18.2,
                ConverterPumpWearPct: 27.9,
                ConverterCoolantSeepageRate: 0.015,
                CoolerTopFoulingPct: 61.4));
        world = await StepAsync(engine, world, ticks: 1);

        var doc = new SaveGameDocument(
            SchemaVersion: SaveGameMigrator.CurrentSchemaVersion,
            SaveId: "test-bl137",
            MapId: "texas-high-plains",
            SavedAtIso: DateTimeOffset.UtcNow.ToString("O"),
            MasterSeed: 137001UL,
            CurrentTick: world.Tick,
            State: world,
            HistorianSummary: new SaveHistorianSummary(0, 0),
            MapTitle: "Texas High Plains",
            SimulatedMinutesPerTick: 10);
        string json = SaveGameSerializer.Serialize(doc);
        var loaded = SaveGameSerializer.Deserialize(json);
        var migrated = SaveGameMigrator.MigrateToCurrent(loaded);
        var ti = (migrated.State.DomainInternal ?? DomainInternalState.Default).GetTurbine(tid);
        Assert.True(ti.GearboxPumpWearPct >= 42.5);
        Assert.True(ti.CoolerTopFoulingPct >= 61.4);
        Assert.Equal(0.015, ti.ConverterCoolantSeepageRate, precision: 4);
    }

    [Fact]
    public void NewCoolingSensors_CascadeCommsLossFromParentController()
    {
        var (world, _, tid) = CreateFixture("cold-climate-dfig-3p6mw");
        var sup = new[]
        {
            new SubsystemSupervisionRecord($"{tid}-drivetrain-gearbox", EngineId.TURBINE_SUBSYSTEMS, CriticalityTier.TIER_2_SUBSYSTEM_SUPERVISED, SupervisionHealthState.COMMS_LOSS, 0, world.Tick, 1, "Lost"),
            new SubsystemSupervisionRecord($"{tid}-converter-electrical", EngineId.TURBINE_SUBSYSTEMS, CriticalityTier.TIER_2_SUBSYSTEM_SUPERVISED, SupervisionHealthState.COMMS_LOSS, 0, world.Tick, 1, "Lost"),
            new SubsystemSupervisionRecord($"{tid}-nacelle-housing-env", EngineId.TURBINE_SUBSYSTEMS, CriticalityTier.TIER_2_SUBSYSTEM_SUPERVISED, SupervisionHealthState.COMMS_LOSS, 0, world.Tick, 1, "Lost")
        };
        var snap = ScadaSnapshotProjector.Project(world, [], sup);
        foreach (string suffix in new[] { "GBX-CFLW", "GBX-CFAN", "CONV-PBAR", "CONV-PRUN", "CTOP-DT" })
        {
            var item = ScadaSensorStatusBuilder.FindSensorById(snap, $"{tid}-{suffix}");
            Assert.NotNull(item);
            Assert.Equal(ScadaSensorHealthLevel.COMMS_LOSS, item!.HealthLevel);
        }
    }
}
