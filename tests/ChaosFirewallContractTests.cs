using WindPark.Adapters.CommandRouter;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using Xunit;

namespace WindPark.Tests;

public sealed class ChaosFirewallContractTests
{
    [Fact]
    public async Task RainAndDegradedSeal_ProducesAuthenticScadaAlarm_WithZeroChaosLeakage()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 6.5, turbine1SealIntegrityPct: 60.0);
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(),
            new ChaosEngine(),
            new TurbineSubsystemsEngine(),
            new WorkFleetEmergencyEngine(),
            new PlantBessGridEngine()
        ];

        await using var orchestrator = new SimulationOrchestrator(42019UL, 1, initial, engines, enforceWallClockWatchdog: false);

        // Maintain sustained moderate rain so seepage develops cleanly over the delayed ingress window.
        orchestrator.EnqueueCommand(new CommandEnvelope(
            "wx-sustain-rain", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WEATHER_SITE, null,
            CommandType.DEBUG_SET_WEATHER, new Dictionary<string, string> { ["preset"] = "RAIN" }));

        // Tick 1 of rain: should NOT trip immediately (delayed seepage).
        var tick1 = await orchestrator.StepTickAsync();
        var snap1 = ScadaSnapshotProjector.Project(tick1.WorldState, tick1.EmittedEvents, tick1.SupervisionRecords);
        Assert.DoesNotContain(snap1.ActiveAlarms, a => a.AlarmCode == "ELEC-402");

        // Advance until seepage threshold triggers ELEC-402 (still zero Chaos leakage and no moisture sensor trip in moderate/light rain).
        WindPark.Core.Orchestrator.TickExecutionReport? tripReport = null;
        WindPark.Contracts.Runtime.ScadaSnapshot? tripSnapshot = null;
        for (int i = 0; i < 45; i++)
        {
            var r = await orchestrator.StepTickAsync();
            var s = ScadaSnapshotProjector.Project(r.WorldState, r.EmittedEvents, r.SupervisionRecords);
            if (s.ActiveAlarms.Any(a => a.AlarmCode == "ELEC-402"))
            {
                tripReport = r;
                tripSnapshot = s;
                break;
            }
        }

        Assert.NotNull(tripReport);
        Assert.NotNull(tripSnapshot);
        // Authentic symptom surfaced by TURBINE_SUBSYSTEMS, not CHAOS_ENGINE.
        Assert.Contains(tripSnapshot.ActiveAlarms, a => a.AlarmCode == "ELEC-402" && a.SourceEngine == EngineId.TURBINE_SUBSYSTEMS);
        // Zero Chaos Engine alarms or supervision records in SCADA snapshot.
        Assert.DoesNotContain(tripSnapshot.ActiveAlarms, a => a.SourceEngine == EngineId.CHAOS_ENGINE);
        Assert.DoesNotContain(tripSnapshot.SystemHealth, h => h.OwnerEngine == EngineId.CHAOS_ENGINE);
        // Dev diagnostic trace still exists on raw report for headless debugging.
        Assert.Contains(tripReport.EmittedEvents, e => e.SourceEngine == EngineId.CHAOS_ENGINE && e.Visibility == EventVisibility.DEV_DIAGNOSTIC_ONLY);
    }

    [Fact]
    public async Task ChaosEngineRuntimeFailure_IsIsolatedAndNeverExposedToPlayerScada()
    {
        var initial = TestWorldFactory.Create();
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(),
            new ThrowingEngine(EngineId.CHAOS_ENGINE, "engine-chaos-internal", CriticalityTier.TIER_1_ENGINE_SUPERVISED),
            new TurbineSubsystemsEngine(),
            new WorkFleetEmergencyEngine(),
            new PlantBessGridEngine()
        ];

        await using var orchestrator = new SimulationOrchestrator(42019UL, 10, initial, engines, enforceWallClockWatchdog: false);
        var report = await orchestrator.StepTickAsync();
        var snapshot = ScadaSnapshotProjector.Project(report.WorldState, report.EmittedEvents, report.SupervisionRecords);

        // Simulation survived, and Chaos Engine fault stays DEV_DIAGNOSTIC_ONLY.
        Assert.Equal(1, snapshot.Tick);
        Assert.DoesNotContain(snapshot.ActiveAlarms, a => a.SourceEngine == EngineId.CHAOS_ENGINE);
        Assert.DoesNotContain(snapshot.SystemHealth, h => h.OwnerEngine == EngineId.CHAOS_ENGINE);
        Assert.Contains(report.EmittedEvents, e => e.SourceEngine == EngineId.CHAOS_ENGINE && e.Visibility == EventVisibility.DEV_DIAGNOSTIC_ONLY);
    }

    [Fact]
    public void CommandRouter_RejectsCommandsTargetingChaosEngine()
    {
        var cmd = new CommandEnvelope(
            CommandId: "cmd-001",
            IssuedAtTick: 1,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.CHAOS_ENGINE,
            TargetEntityId: null,
            CommandType: CommandType.SET_PLANT_POSTURE,
            Payload: new Dictionary<string, string>());

        var validation = CommandRouter.Validate(cmd);
        Assert.False(validation.IsValid);
    }
}
