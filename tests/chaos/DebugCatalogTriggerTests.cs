using WindPark.Adapters.CommandRouter;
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

/// <summary>
/// Deterministic regression tests verifying:
/// - ChaosCatalogEligibility matches ChaosEngine across all 8 US-state maps,
/// - Every one of the 41 Events and 34 Wrenches fires cleanly via DEBUG_TRIGGER_EVENT / DEBUG_TRIGGER_WRENCH
///   (with immediate=true) on an eligible map and produces real observable engine effects / alarms,
/// - ScadaSnapshot Chaos Visibility Firewall and CommandRouter CHAOS_ENGINE block remain intact.
/// </summary>
public sealed class DebugCatalogTriggerTests
{
    [Fact]
    public void ChaosCatalogEligibility_MatchesChaosEngine_AcrossAllEightMaps()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var maps = MapPresetLoader.DiscoverAllMaps(dataDir);
        var events = MapPresetLoader.DiscoverAllEvents(dataDir);
        var wrenches = MapPresetLoader.DiscoverAllWrenches(dataDir);

        Assert.Equal(8, maps.Count);
        Assert.Equal(42, events.Count);
        Assert.Equal(36, wrenches.Count);

        foreach (var map in maps)
        {
            foreach (var ev in events)
            {
                Assert.Equal(
                    ChaosCatalogEligibility.IsEventEligible(ev, map),
                    ChaosEngine.IsEventEligible(ev, map));
            }
            foreach (var wr in wrenches)
            {
                Assert.Equal(
                    ChaosCatalogEligibility.IsWrenchEligible(wr, map),
                    ChaosEngine.IsWrenchEligible(wr, map));
            }
        }
    }

    [Fact]
    public async Task AllFortyOneEvents_FireViaDebugTriggerOnEligibleMap_WithImmediateEffects()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var maps = MapPresetLoader.DiscoverAllMaps(dataDir);
        var allEvents = MapPresetLoader.DiscoverAllEvents(dataDir);

        foreach (var ev in allEvents)
        {
            var eligibleMap = maps.FirstOrDefault(m => ChaosCatalogEligibility.IsEventEligible(ev, m));
            Assert.NotNull(eligibleMap);

            var bundle = MapPresetLoader.LoadMap(dataDir, eligibleMap!.MapId);
            var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.5);
            await using var orch = CreateOrchestrator(seed: 88001UL, minutesPerTick: 10, world: world, bundle: bundle);

            string? explicitTarget = string.Equals(ev.ZoneScope, "turbine-unit", StringComparison.OrdinalIgnoreCase)
                ? world.TurbineFleet.Turbines.FirstOrDefault()?.TurbineId
                : null;

            orch.EnqueueCommand(new CommandEnvelope(
                CommandId: $"dbg-ev-{ev.EventId}",
                IssuedAtTick: 0,
                Issuer: CommandIssuer.DEBUG_TOOLS,
                TargetEngine: EngineId.WEATHER_SITE,
                TargetEntityId: explicitTarget,
                CommandType: CommandType.DEBUG_TRIGGER_EVENT,
                Payload: new Dictionary<string, string>
                {
                    ["eventId"] = ev.EventId,
                    ["immediate"] = "true"
                }));

            var report1 = await orch.StepTickAsync();
            var report2 = await orch.StepTickAsync();
            var combined = report1.EmittedEvents.Concat(report2.EmittedEvents).ToList();

            Assert.True(
                combined.Any(e => e.EventType == "CHAOS_EVENT_TRIGGERED"
                    && string.Equals(e.Metadata?.GetValueOrDefault("eventId"), ev.EventId, StringComparison.OrdinalIgnoreCase)),
                $"Event '{ev.EventId}' did not emit CHAOS_EVENT_TRIGGERED on map '{eligibleMap.MapId}'.");

            // Check specific previously-unhandled or immediate scenarios emit player-visible SCADA alarms.
            if (ev.EventId is "ot-network-lateral-probe"
                or "seismic-tremor-inspection-lockout"
                or "substation-sf6-breaker-leak"
                or "faa-compliance-audit-sweep"
                or "rain-nacelle-seal-ground-fault"
                or "brush-wildfire-front"
                or "regional-grid-blackout"
                or "derecho-squall-line"
                or "haboob-dust-storm")
            {
                Assert.True(
                    combined.Any(e => e.Visibility == EventVisibility.PLAYER_SCADA),
                    $"Event '{ev.EventId}' emitted no PLAYER_SCADA alarm when triggered immediately on '{eligibleMap.MapId}'.");
            }

            if (ev.EventId == "rain-nacelle-seal-ground-fault")
            {
                Assert.Contains(combined, e => e.AlarmCode == "ELEC-402");
            }
            else if (ev.EventId == "substation-sf6-breaker-leak")
            {
                Assert.Contains(combined, e => e.AlarmCode == "SUB-205");
            }
            else if (ev.EventId == "seismic-tremor-inspection-lockout")
            {
                Assert.Contains(combined, e => e.AlarmCode == "SEIS-401");
            }
            else if (ev.EventId == "faa-compliance-audit-sweep")
            {
                Assert.Contains(combined, e => e.AlarmCode == "COMP-201");
            }
            else if (ev.EventId == "brush-wildfire-front")
            {
                Assert.Contains(combined, e => e.AlarmCode == "FIRE-405");
            }
            else if (ev.EventId == "ot-network-lateral-probe")
            {
                Assert.NotEmpty(report2.WorldState.WeatherSite.SafeSiteSecurity.ActiveIncidents);
            }
            else if (ev.EventId == "ot-controller-dc-bus-brownout")
            {
                Assert.Contains(combined, e => e.AlarmCode == "SYS-310");
            }

            // Ensure Chaos Visibility Firewall remains spotless.
            var snap = ScadaSnapshotProjector.Project(report2.WorldState, Array.Empty<EventEnvelope>(), Array.Empty<SubsystemSupervisionRecord>());
            string json = System.Text.Json.JsonSerializer.Serialize(snap);
            Assert.DoesNotContain("chaosInternal", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("wrenchHistory", json, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task AllThirtyFourWrenches_FireViaDebugTriggerOnEligibleMap_WithImmediateEffects()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var maps = MapPresetLoader.DiscoverAllMaps(dataDir);
        var allWrenches = MapPresetLoader.DiscoverAllWrenches(dataDir);

        foreach (var wr in allWrenches)
        {
            var eligibleMap = maps.FirstOrDefault(m =>
                ChaosCatalogEligibility.IsWrenchEligible(wr, m)
                && !string.Equals(m.StartingArchetype, "FROM_SCRATCH", StringComparison.OrdinalIgnoreCase));
            Assert.NotNull(eligibleMap);

            var bundle = MapPresetLoader.LoadMap(dataDir, eligibleMap!.MapId);
            var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.5);
            await using var orch = CreateOrchestrator(seed: 88002UL, minutesPerTick: 10, world: world, bundle: bundle);

            string? explicitTarget = (string.Equals(wr.TargetSelection, "RANDOM_ACTIVE_TURBINE", StringComparison.OrdinalIgnoreCase)
                || string.Equals(wr.OtHierarchyMapping.Tier2HostTarget, "t-XXX", StringComparison.OrdinalIgnoreCase))
                ? world.TurbineFleet.Turbines.First().TurbineId
                : null;

            orch.EnqueueCommand(new CommandEnvelope(
                CommandId: $"dbg-wr-{wr.WrenchId}",
                IssuedAtTick: 0,
                Issuer: CommandIssuer.DEBUG_TOOLS,
                TargetEngine: EngineId.WEATHER_SITE,
                TargetEntityId: explicitTarget,
                CommandType: CommandType.DEBUG_TRIGGER_WRENCH,
                Payload: new Dictionary<string, string>
                {
                    ["wrenchId"] = wr.WrenchId,
                    ["immediate"] = "true"
                }));

            var report1 = await orch.StepTickAsync();
            var report2 = await orch.StepTickAsync();
            var combined = report1.EmittedEvents.Concat(report2.EmittedEvents).ToList();

            Assert.True(
                combined.Any(e => e.EventType == "CHAOS_WRENCH_TRIGGERED"
                    && string.Equals(e.Metadata?.GetValueOrDefault("wrenchId"), wr.WrenchId, StringComparison.OrdinalIgnoreCase)),
                $"Wrench '{wr.WrenchId}' did not emit CHAOS_WRENCH_TRIGGERED on map '{eligibleMap.MapId}'.");

            // Ensure no literal placeholder "t-XXX" escaped into trigger output.
            var trigEv = combined.First(e => e.EventType == "CHAOS_WRENCH_TRIGGERED");
            Assert.NotEqual("t-XXX", trigEv.TargetEntityId);

            // Assert previously dead-lettered / special wrenches emit real PLAYER_SCADA effects.
            if (wr.WrenchId == "converter-igbt-gate-transient")
            {
                Assert.Contains(combined, e => e.AlarmCode == "CONV-301");
            }
            else if (wr.WrenchId == "cooling-fan-contactor-chatter")
            {
                Assert.Contains(combined, e => e.AlarmCode == "COOL-202");
            }
            else if (wr.WrenchId == "gearbox-lube-filter-bypass-clog")
            {
                Assert.Contains(combined, e => e.AlarmCode == "GEAR-203");
            }
            else if (wr.WrenchId == "generator-brush-slip-ring-arc")
            {
                Assert.Contains(combined, e => e.AlarmCode == "GEN-204");
            }
            else if (wr.WrenchId == "pad-transformer-buchholz-gas-bubble")
            {
                Assert.Contains(combined, e => e.AlarmCode == "XFMR-205");
            }
            else if (wr.WrenchId == "wildlife-fence-pids-false-trigger")
            {
                Assert.Contains(combined, e => e.AlarmCode == "SEC-201");
            }
            else if (wr.WrenchId == "windblown-debris-radar-clutter")
            {
                Assert.Contains(combined, e => e.AlarmCode == "SEC-202");
            }
            else if (wr.WrenchId == "unauthorized-drone-flyover")
            {
                Assert.Contains(combined, e => e.AlarmCode == "SEC-204");
            }
            else if (wr.WrenchId == "fatigued-crew-door-held-open")
            {
                Assert.Contains(combined, e => e.AlarmCode == "SEC-205");
            }
            else if (wr.WrenchId == "service-vehicle-flat-delay")
            {
                Assert.Contains(combined, e => e.AlarmCode == "OPS-105");
            }
            else if (wr.WrenchId == "uncalibrated-post-service-sensor")
            {
                Assert.Contains(combined, e => e.AlarmCode == "SENS-206");
            }
            else if (wr.WrenchId == "fatigued-torque-alignment-slip")
            {
                Assert.Contains(combined, e => e.AlarmCode == "VIB-302");
            }
            else if (wr.WrenchId == "marine-fog-swell-spike")
            {
                Assert.Contains(combined, e => e.AlarmCode == "MAR-201");
            }
            else if (wr.WrenchId == "met-rtu-telemetry-buffer-stall")
            {
                Assert.Contains(combined, e => e.AlarmCode == "SYS-214");
            }
            else if (wr.WrenchId == "controller-hardware-card-failure")
            {
                Assert.Contains(combined, e => e.AlarmCode == "SYS-410");
            }
            else if (wr.WrenchId == "nacelle-io-module-comms-loss")
            {
                Assert.Contains(combined, e => e.AlarmCode == "SYS-205");
            }
            else if (wr.WrenchId == "substation-rtu-polling-timeout")
            {
                Assert.Contains(combined, e => e.AlarmCode == "SYS-207");
            }
            else if (wr.WrenchId == "bess-bms-plc-heartbeat-jitter")
            {
                Assert.Contains(combined, e => e.AlarmCode == "SYS-206");
            }
            else if (wr.WrenchId == "feeder-ied-relay-spurious-trip")
            {
                Assert.Contains(combined, e => e.AlarmCode == "FDR-301");
            }
            else if (wr.WrenchId == "sudden-wind-direction-veer")
            {
                Assert.Contains(combined, e => e.AlarmCode == "MET-201");
            }
        }
    }

    [Fact]
    public void CommandRouter_StillRejectsDirectChaosEngineDebugTriggers()
    {
        var evCmd = CommandRouter.Validate(new CommandEnvelope(
            "dbg-bad-ev", 0, CommandIssuer.DEBUG_TOOLS, EngineId.CHAOS_ENGINE, null,
            CommandType.DEBUG_TRIGGER_EVENT, new Dictionary<string, string> { ["eventId"] = "regional-grid-blackout" }));
        Assert.False(evCmd.IsValid);

        var wrCmd = CommandRouter.Validate(new CommandEnvelope(
            "dbg-bad-wr", 0, CommandIssuer.DEBUG_TOOLS, EngineId.CHAOS_ENGINE, null,
            CommandType.DEBUG_TRIGGER_WRENCH, new Dictionary<string, string> { ["wrenchId"] = "converter-igbt-gate-transient" }));
        Assert.False(wrCmd.IsValid);
    }

    private static SimulationOrchestrator CreateOrchestrator(
        ulong seed,
        int minutesPerTick,
        SimulationWorldState world,
        LoadedMapBundle bundle)
    {
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(events: bundle.Events.Values, wrenches: bundle.Wrenches.Values, map: bundle.Map),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile)
        ];

        return new SimulationOrchestrator(seed, minutesPerTick, world, engines, enforceWallClockWatchdog: false);
    }
}
