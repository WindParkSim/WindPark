using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;

namespace WindPark.Adapters.SnapshotProjector;

public enum ConsumerPowerVisualState
{
    NOMINAL_STEADY,
    DEGRADED_FLICKERING,
    MAJOR_FAULT_OUTAGE
}

public sealed record ConsumerGridAssessment(
    ConsumerPowerVisualState VisualState,
    string StatusLabel,
    string ReasonSummary);

/// <summary>
/// Pure evaluator mapping a player-safe ScadaSnapshot to the visual consumer lighting state
/// (steady lit buildings, flickering brownout, or dark outage during major power faults).
/// </summary>
public static class ConsumerGridPowerEvaluator
{
    public static ConsumerGridAssessment Evaluate(ScadaSnapshot snapshot)
    {
        var posture = snapshot.PlantBessGrid.PlantPosture;
        var turbines = snapshot.TurbineFleet.Turbines;
        int totalUnits = turbines.Count;
        int faultedUnits = turbines.Count(static t => t.OperationalState == TurbineOperationalState.FAULT_TRIP);
        int offlineUnits = turbines.Count(static t => t.ActivePowerMw <= 0.05);
        bool anyWatchdogFault = snapshot.SystemHealth.Any(static h =>
            h.HealthState is SupervisionHealthState.WATCHDOG_FAULT or SupervisionHealthState.COMMS_LOSS);

        double totalRatedMw = turbines.Sum(static t => t.RatedPowerMw);
        double exportMw = snapshot.PlantKpis.TotalOutputMw;
        double externalFeedMw = snapshot.PlantBessGrid.ExternalGridFeedMw;
        bool utilityBlackout = snapshot.PlantBessGrid.UtilityBlackoutActive;
        bool subOpen = snapshot.PlantBessGrid.ElectricalAssets?.Any(static a =>
            string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase) && !a.BreakerClosed) ?? false;
        double loadRatio = totalRatedMw > 0.0 ? exportMw / totalRatedMw : 0.0;

        // 1. Major power fault / blackout -> lights OFF.
        bool legacyEmergencyTrip = posture == PlantPosture.EMERGENCY_PLANT_TRIP && !snapshot.PlantBessGrid.PlantEmergencyActive;
        if (legacyEmergencyTrip || utilityBlackout || subOpen)
        {
            return new ConsumerGridAssessment(
                ConsumerPowerVisualState.MAJOR_FAULT_OUTAGE,
                utilityBlackout ? "OUTAGE: 138kV BLACKOUT" : "OUTAGE: EMERGENCY TRIP",
                utilityBlackout ? "Utility 138kV transmission outage active." : "HV POI breaker open; grid delivery interrupted.");
        }

        // BL-047: When the external utility grid feed is active and covering unmet consumer demand,
        // consumers remain lit steady (shortfalls cost WindPark lost revenue, not fake consumer blackouts!).
        if (externalFeedMw > 0.05 && faultedUnits == 0 && !anyWatchdogFault)
        {
            return new ConsumerGridAssessment(
                ConsumerPowerVisualState.NOMINAL_STEADY,
                $"EXT GRID FEED ({exportMw:F1} + {externalFeedMw:F1} MW)",
                $"Wind+BESS delivering {exportMw:F1} MW; External Utility Grid supplying remaining {externalFeedMw:F1} MW.");
        }

        if (exportMw <= 0.05 || (totalUnits > 0 && faultedUnits >= Math.Ceiling(totalUnits / 2.0)))
        {
            return new ConsumerGridAssessment(
                ConsumerPowerVisualState.MAJOR_FAULT_OUTAGE,
                "OUTAGE: ZERO EXPORT",
                faultedUnits > 0
                    ? $"Major generation loss ({faultedUnits}/{totalUnits} units faulted)."
                    : "Zero active power delivered to utility distribution grid.");
        }

        // 2. Degraded / brownout / fault stress -> lights FLICKERING.
        if (faultedUnits > 0
            || anyWatchdogFault
            || posture == PlantPosture.CURTAILMENT_GRID_HOLD
            || posture == PlantPosture.STORM_HIGH_WIND_SAFE_MODE
            || (totalUnits > 0 && offlineUnits >= Math.Ceiling(totalUnits / 2.0))
            || loadRatio < 0.25)
        {
            string reason = faultedUnits > 0
                ? $"{faultedUnits} turbine fault trip(s) causing voltage/frequency sag."
                : anyWatchdogFault
                    ? "SCADA subsystem watchdog fault degrading dispatch stability."
                    : posture == PlantPosture.CURTAILMENT_GRID_HOLD
                        ? "Curtailment hold active. Reduced consumer feeder margin."
                        : "Low generation margin. Unstable consumer feeder supply.";

            return new ConsumerGridAssessment(
                ConsumerPowerVisualState.DEGRADED_FLICKERING,
                "BROWNOUT: FLICKERING",
                reason);
        }

        // 3. Nominal operation -> steady warm lights on all houses & factories.
        return new ConsumerGridAssessment(
            ConsumerPowerVisualState.NOMINAL_STEADY,
            "GRID NOMINAL: LIT",
            $"Steady {exportMw:F2} MW supplying homes & industrial loads.");
    }
}
