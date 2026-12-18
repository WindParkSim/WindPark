using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using Xunit;

namespace WindPark.Tests;

public sealed class ConsumerGridPowerEvaluatorTests
{
    [Fact]
    public void NominalGeneration_ProducesSteadyLitConsumers()
    {
        var world = TestWorldFactory.Create();
        var activeWorld = world with
        {
            TurbineFleet = world.TurbineFleet with
            {
                Turbines =
                [
                    world.TurbineFleet.Turbines[0] with { OperationalState = TurbineOperationalState.POWER_MAX, ActivePowerMw = 3.0 },
                    world.TurbineFleet.Turbines[1] with { OperationalState = TurbineOperationalState.POWER_MAX, ActivePowerMw = 6.0 }
                ]
            }
        };

        var snap = ScadaSnapshotProjector.Project(activeWorld, Array.Empty<EventEnvelope>(), Array.Empty<SubsystemSupervisionRecord>());
        var result = ConsumerGridPowerEvaluator.Evaluate(snap);

        Assert.Equal(ConsumerPowerVisualState.NOMINAL_STEADY, result.VisualState);
    }

    [Fact]
    public void SingleUnitFaultOrCurtailment_ProducesFlickeringBrownout()
    {
        var world = TestWorldFactory.Create();
        var degradedWorld = world with
        {
            TurbineFleet = world.TurbineFleet with
            {
                Turbines =
                [
                    world.TurbineFleet.Turbines[0] with { OperationalState = TurbineOperationalState.FAULT_TRIP, ActivePowerMw = 0.0 },
                    world.TurbineFleet.Turbines[1] with { OperationalState = TurbineOperationalState.POWER_MAX, ActivePowerMw = 6.0 },
                    world.TurbineFleet.Turbines[1] with { TurbineId = "TUR-003", OperationalState = TurbineOperationalState.POWER_MAX, ActivePowerMw = 6.0 }
                ]
            }
        };

        var snap = ScadaSnapshotProjector.Project(degradedWorld, Array.Empty<EventEnvelope>(), Array.Empty<SubsystemSupervisionRecord>());
        var result = ConsumerGridPowerEvaluator.Evaluate(snap);

        Assert.Equal(ConsumerPowerVisualState.DEGRADED_FLICKERING, result.VisualState);
    }

    [Fact]
    public void EmergencyPlantTrip_ProducesMajorFaultOutageDarkBuildings()
    {
        var world = TestWorldFactory.Create();
        var trippedWorld = world with
        {
            PlantBessGrid = world.PlantBessGrid with { PlantPosture = PlantPosture.EMERGENCY_PLANT_TRIP }
        };

        var snap = ScadaSnapshotProjector.Project(trippedWorld, Array.Empty<EventEnvelope>(), Array.Empty<SubsystemSupervisionRecord>());
        var result = ConsumerGridPowerEvaluator.Evaluate(snap);

        Assert.Equal(ConsumerPowerVisualState.MAJOR_FAULT_OUTAGE, result.VisualState);
    }
}
