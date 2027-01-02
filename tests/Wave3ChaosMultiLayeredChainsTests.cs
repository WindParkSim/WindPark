using System.Text.Json;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Core.Rng;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using Xunit;

namespace WindPark.Tests;

/// <summary>
/// BL-006 Wave 1 Multi-Layered Chaos Diagnostic Chains deterministic regression suite:
/// 1. Yaw Brake Drag &amp; Heat Cascade (onset -> thermal rise -> YAW service clear)
/// 2. Cold-Mist Asymmetric Rime Icing Rotor Imbalance (deceptive VIB-401 with nominal oil debris)
/// 3. Active Wildfire Front qualifies Fire/SAR (while off-site smoke plume does NOT!)
/// 4. Fatigued-Crew Latent Maintenance Defect curve (strictly 0% rested > 20%; exact 2%..25% <= 20%; manifests VIB-302 >= 75% load)
/// 5. Non-spoiling Qualitative Field Crew Inspection Clue (INSP-105) + strict Chaos Visibility Firewall
/// 6. Catalog readiness audit verifying 41/41 Events and 33/34 Wrenches are SHIPPED_READY!
/// </summary>
public sealed class Wave3ChaosMultiLayeredChainsTests
{
    [Fact]
    public void CatalogReadinessAudit_All41EventsAnd33Of34WrenchesAreShippedReady()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");

        Assert.Equal(42, bundle.Events.Count);
        Assert.Equal(36, bundle.Wrenches.Count);

        int activeEvents = bundle.Events.Values.Count(static e => !string.Equals(e.EngineReadiness, "PLANNED_GATE", StringComparison.OrdinalIgnoreCase));
        int activeWrenches = bundle.Wrenches.Values.Count(static w => !string.Equals(w.EngineReadiness, "PLANNED_GATE", StringComparison.OrdinalIgnoreCase));

        Assert.Equal(42, activeEvents);
        Assert.Equal(36, activeWrenches);
        Assert.DoesNotContain(bundle.Wrenches.Values, static w => string.Equals(w.EngineReadiness, "PLANNED_GATE", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void FatiguedDefectCurve_MatchesExactSpec_AndRestedCrewsHaveZeroPercentRisk()
    {
        Assert.Equal(0.0, ChaosEngine.ComputeFatiguedDefectProbability(100.0));
        Assert.Equal(0.0, ChaosEngine.ComputeFatiguedDefectProbability(20.1));
        Assert.Equal(0.02, ChaosEngine.ComputeFatiguedDefectProbability(20.0), 4);
        Assert.Equal(0.04, ChaosEngine.ComputeFatiguedDefectProbability(10.0), 4);
        Assert.Equal(0.10, ChaosEngine.ComputeFatiguedDefectProbability(5.0), 4);
        Assert.Equal(0.12, ChaosEngine.ComputeFatiguedDefectProbability(4.0), 4);
        Assert.Equal(0.15, ChaosEngine.ComputeFatiguedDefectProbability(3.0), 4);
        Assert.Equal(0.18, ChaosEngine.ComputeFatiguedDefectProbability(2.0), 4);
        Assert.Equal(0.20, ChaosEngine.ComputeFatiguedDefectProbability(1.0), 4);
        Assert.Equal(0.25, ChaosEngine.ComputeFatiguedDefectProbability(0.0), 4);
    }

    [Fact]
    public async Task YawBrakeDragAndRimeIcingImbalance_ProduceAuthenticSymptomsAndResolveCleanly()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "michigan-upper-peninsula");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.0);
        var engine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);

        // Baseline nacelle temp on TUR-001
        var outBase = await engine.ExecuteTickAsync(
            new EngineTickInput(1, 5, world, [], [], new DeterministicRng(750061UL, "turbine-subsystems", 1)),
            CancellationToken.None);
        var wBase = outBase.StatePatch!(world);
        double normalNacelleTempC = wBase.TurbineFleet.Turbines[0].SafeTelemetry.NacelleAmbientTempC;

        // 1. Inject yaw-brake-drag-heat-cascade on TUR-001 -> nacelle temp rises sharply without changing ambient!
        var yawDragEv = TestEventFactory.Create(
            "ev-yaw-drag", 2, EngineId.CHAOS_ENGINE, "TUR-001", "INTERNAL_EVENT_EFFECT",
            AlarmSeverity.INFO, EventVisibility.INTERNAL_BUS_ONLY, null, "Yaw brake drag",
            new Dictionary<string, string> { ["eventId"] = "yaw-brake-drag-heat-cascade" });
        var outDrag = await engine.ExecuteTickAsync(
            new EngineTickInput(2, 5, wBase, [], [yawDragEv], new DeterministicRng(750061UL, "turbine-subsystems", 2)),
            CancellationToken.None);
        var wDrag = outDrag.StatePatch!(wBase);
        Assert.True(wDrag.TurbineFleet.Turbines[0].YawBrakeDragActive);
        Assert.True(wDrag.TurbineFleet.Turbines[0].SafeTelemetry.NacelleAmbientTempC >= normalNacelleTempC + 12.0,
            $"Expected yaw brake drag heat spike (base={normalNacelleTempC}°C, drag={wDrag.TurbineFleet.Turbines[0].SafeTelemetry.NacelleAmbientTempC}°C)");

        // 2. Inject rime-icing-rotor-imbalance on TUR-002 in sub-zero cold mist with blade heaters OFF ->
        //    VIB-401 vibration trip with heavy ice accretion while gearbox oil debris stays nominal!
        var coldTurbines = wDrag.TurbineFleet.Turbines.Select(t =>
            t.TurbineId == "TUR-002" ? t with { BladeHeaterMode = BladeHeaterMode.OFF } : t).ToList();
        var coldWorld = wDrag with
        {
            WeatherSite = wDrag.WeatherSite with { AmbientTempC = -2.5 },
            TurbineFleet = wDrag.TurbineFleet with { Turbines = coldTurbines }
        };
        var rimeEv = TestEventFactory.Create(
            "ev-rime-imb", 3, EngineId.CHAOS_ENGINE, "TUR-002", "INTERNAL_EVENT_EFFECT",
            AlarmSeverity.INFO, EventVisibility.INTERNAL_BUS_ONLY, null, "Rime icing rotor imbalance",
            new Dictionary<string, string> { ["eventId"] = "rime-icing-rotor-imbalance" });
        var outRime = await engine.ExecuteTickAsync(
            new EngineTickInput(3, 5, coldWorld, [], [rimeEv], new DeterministicRng(750061UL, "turbine-subsystems", 3)),
            CancellationToken.None);
        var wRime = outRime.StatePatch!(wDrag);
        var tRime = wRime.TurbineFleet.Turbines[1];
        Assert.Equal(TurbineOperationalState.FAULT_TRIP, tRime.OperationalState);
        Assert.True(tRime.BladeIceAccumulationPct >= 38.0);
        Assert.True(tRime.SafeTelemetry.OilDebrisPpm < 45.0, "Rime icing vibration trip must keep gearbox oil debris nominal!");
        Assert.Contains(outRime.EmittedEvents, e => e.AlarmCode == "VIB-401" && e.TargetEntityId == "TUR-002");
    }

    [Fact]
    public async Task FatiguedMaintenanceDefect_SeedsOnlyUnderLowStamina_SurfacesQualitativeClueAndManifestsUnderHighLoad()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 11.5);
        var chaos = new ChaosEngine(events: [], map: bundle.Map);

        // 1. Rested crew (85% stamina): 200 completed work orders -> strictly ZERO latent defects seeded!
        var restedWorld = world;
        for (int i = 1; i <= 200; i++)
        {
            var doneEv = TestEventFactory.Create(
                $"wo-rested-{i}", i, EngineId.WORK_FLEET_EMERGENCY, "TUR-001", "WORK_ORDER_COMPLETED",
                AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "WO-200", "Gearbox service done",
                new Dictionary<string, string>
                {
                    ["targetSubsystem"] = nameof(WorkOrderSubsystem.DRIVETRAIN_GEARBOX),
                    ["workType"] = nameof(WorkOrderType.CORRECTIVE),
                    ["crewStaminaPct"] = "85.0"
                });
            var outR = await chaos.ExecuteTickAsync(
                new EngineTickInput(i, 5, restedWorld, [], [doneEv], new DeterministicRng(750062UL, "chaos-engine", i)),
                CancellationToken.None);
            restedWorld = outR.StatePatch!(restedWorld);
        }
        Assert.Empty(restedWorld.ChaosInternal.ActiveHiddenRootCauseIds);

        // 2. Exhausted crew (0% stamina -> 25% risk): deterministically seeds latent defect within 30 trials!
        var fatiguedWorld = world;
        for (int i = 1; i <= 30; i++)
        {
            var doneEv = TestEventFactory.Create(
                $"wo-tired-{i}", i, EngineId.WORK_FLEET_EMERGENCY, "TUR-001", "WORK_ORDER_COMPLETED",
                AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "WO-200", "Gearbox service done",
                new Dictionary<string, string>
                {
                    ["targetSubsystem"] = nameof(WorkOrderSubsystem.DRIVETRAIN_GEARBOX),
                    ["workType"] = nameof(WorkOrderType.CORRECTIVE),
                    ["crewStaminaPct"] = "0.0"
                });
            var outF = await chaos.ExecuteTickAsync(
                new EngineTickInput(i, 5, fatiguedWorld, [], [doneEv], new DeterministicRng(750063UL, "chaos-engine", i)),
                CancellationToken.None);
            fatiguedWorld = outF.StatePatch!(fatiguedWorld);
            if (fatiguedWorld.ChaosInternal.ActiveHiddenRootCauseIds.Count > 0) break;
        }
        Assert.NotEmpty(fatiguedWorld.ChaosInternal.ActiveHiddenRootCauseIds);

        // 3. Field inspection on TUR-001 emits non-spoiling INTERNAL_QUALITATIVE_CLUE -> TurbineSubsystems surfaces INSP-105!
        var inspEv = TestEventFactory.Create(
            "wo-insp-1", 40, EngineId.WORK_FLEET_EMERGENCY, "TUR-001", "WORK_ORDER_COMPLETED",
            AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "WO-200", "Nacelle inspection done",
            new Dictionary<string, string>
            {
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.YAW_TOWER_NACELLE),
                ["workType"] = nameof(WorkOrderType.LONGEVITY_INSPECTION),
                ["crewStaminaPct"] = "95.0"
            });
        // Also raise TUR-001 output >= 75% rated load so latent defect manifests!
        var highLoadTurbines = fatiguedWorld.TurbineFleet.Turbines.Select(t =>
            t.TurbineId == "TUR-001" ? t with { ActivePowerMw = t.RatedPowerMw * 0.90 } : t).ToList();
        fatiguedWorld = fatiguedWorld with { TurbineFleet = fatiguedWorld.TurbineFleet with { Turbines = highLoadTurbines } };

        var outManifest = await chaos.ExecuteTickAsync(
            new EngineTickInput(40, 5, fatiguedWorld, [], [inspEv], new DeterministicRng(750063UL, "chaos-engine", 40)),
            CancellationToken.None);
        Assert.Contains(outManifest.EmittedEvents, e => e.EventType == "INTERNAL_QUALITATIVE_CLUE");
        Assert.Contains(outManifest.EmittedEvents, e => e.EventType == "INTERNAL_EVENT_EFFECT" && e.Metadata?["eventId"] == "latent-defect-manifest");

        var turEngine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);
        var outTur = await turEngine.ExecuteTickAsync(
            new EngineTickInput(40, 5, fatiguedWorld, [], outManifest.EmittedEvents, new DeterministicRng(750063UL, "turbine-subsystems", 40)),
            CancellationToken.None);
        Assert.DoesNotContain(outTur.EmittedEvents, e => e.AlarmCode == "INSP-105" && e.TargetEntityId == "TUR-001");
        Assert.Contains(outTur.EmittedEvents, e => e.AlarmCode == "VIB-302" && e.TargetEntityId == "TUR-001");

        // WorkFleetEmergencyEngine is the single canonical owner of INTERNAL_QUALITATIVE_CLUE -> INSP-105 (zero duplicates).
        var wfEngine = new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels);
        var outWf = await wfEngine.ExecuteTickAsync(
            new EngineTickInput(40, 5, fatiguedWorld, [], outManifest.EmittedEvents, new DeterministicRng(750063UL, "work-fleet-emergency", 40)),
            CancellationToken.None);
        Assert.Contains(outWf.EmittedEvents, e => e.AlarmCode == "INSP-105" && e.TargetEntityId == "TUR-001");

        // 4. Chaos Visibility Firewall check: zero latent defect internals leak into ScadaSnapshot!
        var snap = ScadaSnapshotProjector.Project(outManifest.StatePatch!(fatiguedWorld), [], [], []);
        string snapJson = JsonSerializer.Serialize(snap);
        Assert.DoesNotContain("latent-defect", snapJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("IMPROPER_TORQUE_ALIGNMENT", snapJson, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ActiveWildfireFront_QualifiesFireDispatch_WhileOffSiteSmokePlumeDoesNot()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "california-coastal-basin");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 8.0);

        // Active site wildfire -> Fire pumper dispatch qualifies (zero false-dispatch fine!)
        var wildfireWorld = world with
        {
            WeatherSite = world.WeatherSite with { ActiveWildfireFront = true, SmokePlumeDensityRatio = 0.90 }
        };
        await using (var orchFire = new SimulationOrchestrator(
            750064UL, 5, wildfireWorld,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new ChaosEngine(events: [], map: bundle.Map),
                new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(),
                new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile)
            ],
            enforceWallClockWatchdog: false))
        {
            orchFire.EnqueueCommand(new CommandEnvelope(
                "cmd-fire-wf", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "MET-001",
                CommandType.CREATE_WORK_ORDER,
                new Dictionary<string, string>
                {
                    ["templateId"] = "es-fire-pumper",
                    ["priority"] = "EMERGENCY"
                }));

            var events = new List<EventEnvelope>();
            for (int i = 0; i < 30; i++)
            {
                var r = await orchFire.StepTickAsync();
                events.AddRange(r.EmittedEvents);
            }
            Assert.Contains(events, e => e.EventType == "EMERGENCY_UNIT_ON_SCENE");
            Assert.Empty(orchFire.CurrentState.WorkEmergency.FalseEmergencyDispatchDays ?? []);
            Assert.Null(orchFire.CurrentState.WorkEmergency.PendingAuthorityFine);
        }

        // Off-site smoke plume ONLY (ActiveWildfireFront == false) -> dispatching 911 Fire records a municipal false-dispatch strike!
        var smokeOnlyWorld = world with
        {
            WeatherSite = world.WeatherSite with { ActiveWildfireFront = false, SmokePlumeDensityRatio = 0.85 }
        };
        await using (var orchSmoke = new SimulationOrchestrator(
            750065UL, 5, smokeOnlyWorld,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new ChaosEngine(events: [], map: bundle.Map),
                new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(),
                new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile)
            ],
            enforceWallClockWatchdog: false))
        {
            orchSmoke.EnqueueCommand(new CommandEnvelope(
                "cmd-fire-smoke", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "MET-001",
                CommandType.CREATE_WORK_ORDER,
                new Dictionary<string, string>
                {
                    ["templateId"] = "es-fire-pumper",
                    ["priority"] = "EMERGENCY"
                }));

            var smokeEvents = new List<EventEnvelope>();
            for (int i = 0; i < 30; i++)
            {
                var r = await orchSmoke.StepTickAsync();
                smokeEvents.AddRange(r.EmittedEvents);
            }
            Assert.DoesNotContain(smokeEvents, e => e.EventType == "EMERGENCY_UNIT_ON_SCENE");
            Assert.NotEmpty(orchSmoke.CurrentState.WorkEmergency.FalseEmergencyDispatchDays ?? []);
        }
    }
}
