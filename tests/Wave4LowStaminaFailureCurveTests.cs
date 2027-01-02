using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Presets;
using WindPark.Core.Rng;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WorkFleetEmergency;
using Xunit;

namespace WindPark.Tests;

/// <summary>
/// BL-044 deterministic tests verifying the canonical low-stamina crew failure &amp; accidental
/// equipment damage risk curve identically for both Plant Field Crews and External Contractors
/// (strictly 0% above 20% stamina; 2% at 20% -> 25% at 0%).
/// </summary>
public sealed class Wave4LowStaminaFailureCurveTests
{
    [Fact]
    public void LowStaminaCurve_MatchesExactCanonicalThresholds()
    {
        Assert.Equal(0.0, WorkFleetEmergencyEngine.ComputeLowStaminaFailureProbability(100.0));
        Assert.Equal(0.0, WorkFleetEmergencyEngine.ComputeLowStaminaFailureProbability(20.01));
        Assert.Equal(0.02, WorkFleetEmergencyEngine.ComputeLowStaminaFailureProbability(20.0), 4);
        Assert.Equal(0.03, WorkFleetEmergencyEngine.ComputeLowStaminaFailureProbability(15.0), 4);
        Assert.Equal(0.04, WorkFleetEmergencyEngine.ComputeLowStaminaFailureProbability(10.0), 4);
        Assert.Equal(0.07, WorkFleetEmergencyEngine.ComputeLowStaminaFailureProbability(7.5), 4);
        Assert.Equal(0.10, WorkFleetEmergencyEngine.ComputeLowStaminaFailureProbability(5.0), 4);
        Assert.Equal(0.12, WorkFleetEmergencyEngine.ComputeLowStaminaFailureProbability(4.0), 4);
        Assert.Equal(0.15, WorkFleetEmergencyEngine.ComputeLowStaminaFailureProbability(3.0), 4);
        Assert.Equal(0.18, WorkFleetEmergencyEngine.ComputeLowStaminaFailureProbability(2.0), 4);
        Assert.Equal(0.20, WorkFleetEmergencyEngine.ComputeLowStaminaFailureProbability(1.0), 4);
        Assert.Equal(0.25, WorkFleetEmergencyEngine.ComputeLowStaminaFailureProbability(0.0), 4);
    }

    [Theory]
    [InlineData(DispatchResourceType.PLANT_WORKFORCE, "crew-plant-1", "pw-gearbox-oil-service")]
    [InlineData(DispatchResourceType.EXTERNAL_CONTRACTOR, "crew-ext-1", "ec-blade-rope-access-repair")]
    public async Task RestedCrewHasZeroFailures_WhileExhaustedCrewExperiencesFailedDispatchesAndDamage(
        DispatchResourceType resourceType,
        string crewId,
        string templateId)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 6.0);
        var lotoTurbines = baseWorld.TurbineFleet.Turbines.Select(t =>
            t.TurbineId == "TUR-001" ? t with { LotoLocked = true, ParkedByOperator = true, BreakerClosed = false } : t).ToList();
        baseWorld = baseWorld with { TurbineFleet = baseWorld.TurbineFleet with { Turbines = lotoTurbines } };
        var workEngine = new WorkFleetEmergencyEngine();

        async Task<(int Completed, int Failed, int Damaged)> RunTrialsAsync(double crewStaminaPct, int trials)
        {
            int completed = 0, failed = 0, damaged = 0;
            for (int i = 1; i <= trials; i++)
            {
                var crew = new CrewUnitState(
                    CrewId: crewId,
                    DisplayName: "Test Crew",
                    ResourceType: resourceType,
                    EmergencyAgency: EmergencyAgencyType.NONE,
                    EmergencyRole: EmergencyUnitRole.NONE,
                    HomeStation: "Plant Ops HQ",
                    BaseEtaMin: 5,
                    IsRemoteMutualAid: false,
                    WeatherWindLimitMps: 15.0,
                    Status: CrewOperationalStatus.NOMINAL,
                    FatiguePct: crewStaminaPct,
                    AssignedWorkOrderId: $"WO-{i}");
                var order = new WorkOrderRecord(
                    WorkOrderId: $"WO-{i}",
                    TargetEntityId: "TUR-001",
                    TargetSubsystem: WorkOrderSubsystem.DRIVETRAIN_GEARBOX,
                    WorkType: WorkOrderType.CORRECTIVE,
                    SchedulingMode: WorkSchedulingMode.EMERGENCY_EXPEDITED,
                    Status: WorkOrderStatus.IN_PROGRESS,
                    RequiresLoto: true,
                    RemainingWorkTicks: 1,
                    EstimatedCostUsd: 6500.0,
                    ResourceType: resourceType,
                    Priority: DispatchPriority.EMERGENCY,
                    TemplateId: templateId,
                    DisplayTitle: "Test Service",
                    AssignedCrewId: crewId,
                    AssignedCrewName: "Test Crew");
                var trialWorld = baseWorld with
                {
                    WorkEmergency = baseWorld.WorkEmergency with
                    {
                        CrewRoster = [crew],
                        WorkOrders = [order]
                    }
                };
                var outTick = await workEngine.ExecuteTickAsync(
                    new EngineTickInput(i, 5, trialWorld, [], [], new DeterministicRng(75044UL + (ulong)i, "work-fleet-emergency", i)),
                    CancellationToken.None);

                if (outTick.EmittedEvents.Any(e => e.EventType == "WORK_ORDER_COMPLETED")) completed++;
                if (outTick.EmittedEvents.Any(e => e.EventType == "WORK_ORDER_FAILED_FATIGUE")) failed++;
                if (outTick.EmittedEvents.Any(e => e.EventType == "CREW_FATIGUE_EQUIPMENT_DAMAGE")) damaged++;
            }
            return (completed, failed, damaged);
        }

        // 1. Rested crew (85% stamina) -> strictly 0 failures across 60 completions!
        var rested = await RunTrialsAsync(85.0, 60);
        Assert.Equal(60, rested.Completed);
        Assert.Equal(0, rested.Failed);
        Assert.Equal(0, rested.Damaged);

        // 2. Exhausted crew (0% stamina -> 25% risk) -> deterministic mix of failed dispatches & accidental equipment damage!
        var exhausted = await RunTrialsAsync(0.0, 80);
        Assert.True(exhausted.Failed + exhausted.Damaged >= 10,
            $"Expected ~25% failures at 0% stamina for {resourceType}, got failed={exhausted.Failed}, damaged={exhausted.Damaged}");
        Assert.True(exhausted.Failed > 0, $"Expected at least one WO-301 failed dispatch for {resourceType}");
        Assert.True(exhausted.Damaged > 0, $"Expected at least one WO-302 accidental equipment damage event for {resourceType}");

        // 3. Verify INTERNAL_FATIGUE_EQUIPMENT_DAMAGE reduces turbine health cleanly in TurbineSubsystemsEngine!
        var turEngine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);
        double healthBefore = baseWorld.TurbineFleet.Turbines[0].OverallHealthPct;
        var dmgEv = TestEventFactory.Create(
            "int-dmg-1", 1, EngineId.WORK_FLEET_EMERGENCY, "TUR-001", "INTERNAL_FATIGUE_EQUIPMENT_DAMAGE",
            AlarmSeverity.INFO, EventVisibility.INTERNAL_BUS_ONLY, null, "Fatigue damage",
            new Dictionary<string, string> { ["healthPenaltyPct"] = "10.0" });
        var outTur = await turEngine.ExecuteTickAsync(
            new EngineTickInput(2, 5, baseWorld, [], [dmgEv], new DeterministicRng(75045UL, "turbine-subsystems", 2)),
            CancellationToken.None);
        Assert.True(outTur.StatePatch!(baseWorld).TurbineFleet.Turbines[0].OverallHealthPct <= healthBefore - 9.5);
    }
}
