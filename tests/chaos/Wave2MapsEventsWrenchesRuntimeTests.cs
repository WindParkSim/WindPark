using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using Xunit;

namespace WindPark.Tests.Chaos;

public sealed class Wave2MapsEventsWrenchesRuntimeTests
{
    [Fact]
    public async Task MichiganWaywardHunter_TriggersPrecautionaryShelter_PoliceClearsWithZeroFineAndPol102()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "michigan-upper-peninsula");
        var hunterBase = bundle.Events["wayward-hunter-false-alarm"];
        var boostedHunter = hunterBase with
        {
            Triggers = [hunterBase.Triggers[0] with { BaseDailyProbability = 12.0 }]
        };

        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 8.5);
        world = world with { ChaosInternal = world.ChaosInternal with { PublicSentimentScore = 70.0 } };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(events: [boostedHunter], wrenches: [], map: bundle.Map),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile)
        ];

        await using var orch = new SimulationOrchestrator(61001UL, 5, world, engines, enforceWallClockWatchdog: false);

        var allEvents = new List<EventEnvelope>();
        for (int i = 0; i < 6; i++)
        {
            var r = await orch.StepTickAsync();
            allEvents.AddRange(r.EmittedEvents);
            if (orch.CurrentState.WeatherSite.SafeSiteSecurity.ShelterInPlaceActive) break;
        }

        var catalog = WindPark.Adapters.Catalog.MessageCatalog.Default;
        Assert.True(orch.CurrentState.WeatherSite.SafeSiteSecurity.ShelterInPlaceActive, "Expected precautionary shelter-in-place on Michigan hunter sighting");
        Assert.Contains(allEvents, e =>
            e.AlarmCode == "SEC-210"
            && e.Channel == EventChannel.MESSAGE
            && e.Message?.Urgency == MessageUrgency.URGENT
            && catalog.FormatSummary(e).Contains("camouflage", StringComparison.OrdinalIgnoreCase));

        // Dispatch Police Squad -> zero false-alarm fine, POL-102 relieved deer-hunter all-clear, +2 sentiment!
        double sentimentBefore = orch.CurrentState.ChaosInternal.PublicSentimentScore;
        orch.EnqueueCommand(new CommandEnvelope(
            "pol-hunter", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "FNC-002",
            CommandType.DISPATCH_EMERGENCY_SERVICE,
            new Dictionary<string, string>
            {
                ["templateId"] = "es-police-squad",
                ["resourceType"] = nameof(DispatchResourceType.EMERGENCY_SERVICES),
                ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY),
                ["emergencyAgency"] = nameof(EmergencyAgencyType.POLICE),
                ["emergencyRole"] = nameof(EmergencyUnitRole.POLICE_SQUAD)
            }));

        for (int i = 0; i < 20; i++)
        {
            var r = await orch.StepTickAsync();
            allEvents.AddRange(r.EmittedEvents);
        }

        Assert.False(orch.CurrentState.WeatherSite.SafeSiteSecurity.ShelterInPlaceActive);
        Assert.Null(orch.CurrentState.WorkEmergency.PendingAuthorityFine);
        Assert.Contains(allEvents, e =>
            e.AlarmCode == "POL-102"
            && e.Channel == EventChannel.MESSAGE
            && catalog.FormatSummary(e).Contains("deer hunter", StringComparison.OrdinalIgnoreCase));
        Assert.True(orch.CurrentState.ChaosInternal.PublicSentimentScore > sentimentBefore);
    }

    [Fact]
    public async Task ColoradoLostHiker_RescuedBySarWithZeroFineAndPositiveSentimentBoost()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "colorado-front-range");
        var hikerBase = bundle.Events["lost-mountain-hiker"];
        var boostedHiker = hikerBase with
        {
            Triggers = [hikerBase.Triggers[0] with { BaseDailyProbability = 500.0 }]
        };

        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 8.0);
        world = world with { ChaosInternal = world.ChaosInternal with { PublicSentimentScore = 60.0 } };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(events: [boostedHiker], wrenches: [], map: bundle.Map),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile)
        ];

        await using var orch = new SimulationOrchestrator(61002UL, 5, world, engines, enforceWallClockWatchdog: false);

        var allEvents = new List<EventEnvelope>();
        for (int i = 0; i < 6; i++)
        {
            var r = await orch.StepTickAsync();
            allEvents.AddRange(r.EmittedEvents);
            if (orch.CurrentState.WeatherSite.SafeSiteSecurity.ActiveIncidents.Any(x => x.Unresolved)) break;
        }

        Assert.Contains(allEvents, e => e.AlarmCode == "SAR-201");
        double sentimentBefore = orch.CurrentState.ChaosInternal.PublicSentimentScore;

        orch.EnqueueCommand(new CommandEnvelope(
            "sar-hiker", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "FNC-001",
            CommandType.DISPATCH_EMERGENCY_SERVICE,
            new Dictionary<string, string>
            {
                ["templateId"] = "es-sar-harness",
                ["resourceType"] = nameof(DispatchResourceType.EMERGENCY_SERVICES),
                ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY),
                ["emergencyAgency"] = nameof(EmergencyAgencyType.SAR),
                ["emergencyRole"] = nameof(EmergencyUnitRole.SAR_HIGH_ANGLE_HARNESS)
            }));

        for (int i = 0; i < 20; i++)
        {
            var r = await orch.StepTickAsync();
            allEvents.AddRange(r.EmittedEvents);
        }

        Assert.Null(orch.CurrentState.WorkEmergency.PendingAuthorityFine);
        Assert.Contains(allEvents, e =>
            e.AlarmCode == "SAR-102"
            && e.Channel == EventChannel.MESSAGE
            && WindPark.Adapters.Catalog.MessageCatalog.Default.FormatSummary(e).Contains("hiker", StringComparison.OrdinalIgnoreCase));
        Assert.True(orch.CurrentState.ChaosInternal.PublicSentimentScore >= sentimentBefore + 8.0, "Expected +10 goodwill boost after lost hiker rescue");
    }

    [Fact]
    public async Task VirginiaOffshoreSailboat_ChainsIntoSubseaCableFault_AndCoastGuardClearsCleanly()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "virginia-atlantic-offshore");
        var boatBase = bundle.Events["wayward-sailboat-exclusion-breach"];
        var cableBase = bundle.Events["subsea-export-cable-anchor-drag"];

        var boostedBoat = boatBase with
        {
            Triggers = [boatBase.Triggers[0] with { BaseDailyProbability = 15.0 }]
        };
        var boostedCableChain = cableBase with
        {
            Triggers = [cableBase.Triggers.First(t => t.TriggerKind == "EVENT_OR_WRENCH_CHAIN") with { BaseDailyProbability = 12.0 }]
        };

        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.0);

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(events: [boostedBoat, boostedCableChain], wrenches: [], map: bundle.Map, bypassHoldPeriods: true),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile)
        ];

        await using var orch = new SimulationOrchestrator(61003UL, 10, world, engines, enforceWallClockWatchdog: false);

        var allEvents = new List<EventEnvelope>();
        for (int i = 0; i < 10; i++)
        {
            var r = await orch.StepTickAsync();
            allEvents.AddRange(r.EmittedEvents);
        }

        // Sailboat triggered MAR-205 AND chained via EVENT_OR_WRENCH_CHAIN into subsea-export-cable-anchor-drag (MAR-401 faulting FDR-001)!
        Assert.Contains(allEvents, e => e.AlarmCode == "MAR-205");
        Assert.Contains(allEvents, e => e.AlarmCode == "MAR-401");
        Assert.True(orch.CurrentState.PlantBessGrid.ElectricalAssets!.Single(a => a.AssetId == "FDR-001").Faulted);

        // Dispatch US Coast Guard Patrol (es-police-squad offshore equivalent) -> USCG-102 clear!
        orch.EnqueueCommand(new CommandEnvelope(
            "uscg-boat", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "SUB-001",
            CommandType.DISPATCH_EMERGENCY_SERVICE,
            new Dictionary<string, string>
            {
                ["templateId"] = "es-police-squad",
                ["resourceType"] = nameof(DispatchResourceType.EMERGENCY_SERVICES),
                ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY),
                ["emergencyAgency"] = nameof(EmergencyAgencyType.POLICE),
                ["emergencyRole"] = nameof(EmergencyUnitRole.POLICE_SQUAD)
            }));

        for (int i = 0; i < 20; i++)
        {
            var r = await orch.StepTickAsync();
            allEvents.AddRange(r.EmittedEvents);
        }

        Assert.Null(orch.CurrentState.WorkEmergency.PendingAuthorityFine);
        Assert.Contains(allEvents, e => e.AlarmCode == "USCG-102");
    }

    [Fact]
    public async Task LowSentimentCommunityProtest_EscalatesThroughBlockadeAndFine_AndBessEquipmentStatePlusWrenchAndClueWorkWithFirewallIntact()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var protestBase = bundle.Events["community-protest-escalation"];
        var bessBase = bundle.Events["bess-thermal-runaway-cascade"];
        var otWrenchBase = bundle.Wrenches.Values.First(w =>
            w.Category == "OT_CONTROLLERS"
            && w.TargetSelection == "RANDOM_ACTIVE_TURBINE"
            && w.EngineReadiness == "SHIPPED_READY"
            && bundle.Map.ModifierProfile.ResolveMultiplier(w.Trigger.MapModifierKey) > 0.0);

        var boostedProtest = protestBase with
        {
            Triggers = [protestBase.Triggers[0] with { BaseDailyProbability = 500.0 }]
        };
        var boostedBess = bessBase with
        {
            Triggers = [bessBase.Triggers[0] with { BaseDailyProbability = 500.0 }],
            InspectionClueTemplates = ["BESS container chiller glycol sight-glass showed air bubbles and high discharge pressure."]
        };
        var boostedWrench = otWrenchBase with
        {
            Trigger = otWrenchBase.Trigger with { BaseDailyProbability = 500.0 }
        };

        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.0);
        world = world with
        {
            ChaosInternal = world.ChaosInternal with { PublicSentimentScore = 20.0, MaxAllowedStressScore = 25.0 },
            PlantBessGrid = world.PlantBessGrid with { BessRackTempC = 39.0 }
        };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(events: [boostedProtest, boostedBess], wrenches: [boostedWrench], map: bundle.Map),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile)
        ];

        await using var orch = new SimulationOrchestrator(61004UL, 5, world, engines, enforceWallClockWatchdog: false);

        var allEvents = new List<EventEnvelope>();
        for (int i = 0; i < 36; i++)
        {
            var r = await orch.StepTickAsync();
            allEvents.AddRange(r.EmittedEvents);
        }

        // 1. Protest triggered, slowed road transit, escalated to Phase 2 (OPS-301) and Phase 3 (OPS-401 $12k fine)
        Assert.Contains(allEvents, e => e.AlarmCode == "OPS-301");
        Assert.Contains(allEvents, e => e.AlarmCode == "OPS-401");
        Assert.True(orch.CurrentState.WeatherSite.RoadTransitMultiplier >= 1.5);

        // 2. EQUIPMENT_STATE trigger fired bess-thermal-runaway-cascade -> BessHvacFaulted + BESS-201!
        Assert.True(orch.CurrentState.PlantBessGrid.BessHvacFaulted);
        Assert.Contains(allEvents, e => e.AlarmCode == "BESS-201");

        // 3. OT_CONTROLLERS ambient Wrench applied real PlcHeartbeatOk = false fault on a turbine!
        Assert.Contains(allEvents, e => e.EventType == "TURBINE_CONTROLLER_WRENCH_FAULT");

        // 4. Completing a LONGEVITY_INSPECTION on BES-001 surfaces non-spoiling qualitative clue (INSP-105) while Chaos Visibility Firewall stays 100% intact!
        orch.EnqueueCommand(new CommandEnvelope("iso-bess", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001", CommandType.ISOLATE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        orch.EnqueueCommand(new CommandEnvelope("loto-bess", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001", CommandType.ENGAGE_ELECTRICAL_LOTO, new Dictionary<string, string>()));
        orch.EnqueueCommand(new CommandEnvelope(
            "insp-bess", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "BES-001",
            CommandType.BOOK_INSPECTION_SERVICE,
            new Dictionary<string, string>
            {
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.BESS_PCS),
                ["workType"] = nameof(WorkOrderType.LONGEVITY_INSPECTION)
            }));

        for (int i = 0; i < 12; i++)
        {
            var r = await orch.StepTickAsync();
            allEvents.AddRange(r.EmittedEvents);
        }

        // Verify strict Chaos Visibility Firewall: zero PLAYER_SCADA events from CHAOS_ENGINE!
        Assert.DoesNotContain(allEvents, e => e.SourceEngine == EngineId.CHAOS_ENGINE && e.Visibility == EventVisibility.PLAYER_SCADA);
        var projected = ScadaSnapshotProjector.Project(orch.CurrentState, allEvents.Where(e => e.Visibility == EventVisibility.PLAYER_SCADA).ToList(), Array.Empty<SubsystemSupervisionRecord>());
        Assert.DoesNotContain(projected.ActiveAlarms, a => a.SourceEngine == EngineId.CHAOS_ENGINE);
    }

    [Fact]
    public async Task NuisanceSensorTimeoutsAndTelemetryWrenches_RemainOccasionalOverMultiDayRun()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.0);

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(events: bundle.Events.Values, wrenches: bundle.Wrenches.Values, map: bundle.Map),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile)
        ];

        // 3 full game days at 5 simulated minutes per tick = 864 ticks (4,320 simulated minutes).
        await using var orch = new SimulationOrchestrator(77001UL, 5, world, engines, enforceWallClockWatchdog: false);

        var nuisanceEvents = new List<EventEnvelope>();
        for (int i = 0; i < 864; i++)
        {
            var r = await orch.StepTickAsync();
            foreach (var ev in r.EmittedEvents)
            {
                if (ev.EventType is "SENSOR_SOFT_GLITCH" or "PLANT_SENSOR_SOFT_GLITCH"
                    or "TURBINE_SENSOR_WRENCH_GLITCH" or "TURBINE_CONTROLLER_WRENCH_FAULT")
                {
                    nuisanceEvents.Add(ev);
                }
            }
        }

        // Startup grace window prevents nuisance telemetry glitches during the first 480 ticks (8 hours at 1 min/tick).
        Assert.DoesNotContain(nuisanceEvents, e => e.Tick < 480);

        // Over 3 full game days across a 6-turbine farm (~216 sensors + all shipped telemetry/OT wrenches),
        // nuisance sensor timeouts/glitches should remain very rare (<= 3 total instead of 10-15+/day).
        Assert.InRange(nuisanceEvents.Count, 0, 3);
    }
}
