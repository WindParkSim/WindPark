using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;

namespace WindPark.TurbinePhysicsLab;

public enum LabInitialMode
{
    GeneratingSteady,
    ParkedStopped,
    CurtailedIdle,
    LowWindRunning
}

public enum LabCommandKind
{
    None,
    NormalPark,
    EmergencyStop,
    Startup,
    BreakerTripLoadRejection,
    EnterCurtailment
}

public sealed record WindTimelineSegment(
    double StartTimeSec,
    double WindSpeedMps);

public sealed record LabCommandEvent(
    double TimeSec,
    LabCommandKind Kind,
    string Label);

public sealed record LabScenario(
    string ScenarioId,
    string DisplayName,
    string Description,
    double DurationSec,
    LabInitialMode InitialMode,
    double InitialWindMps,
    double AmbientTempC,
    double AirDensityKgM3,
    double BladeIcePct,
    double BrakePadWearPct,
    double PitchReservePct,
    double PitchBearingWearPct,
    double YawErrorDeg,
    IReadOnlyList<WindTimelineSegment> WindTimeline,
    IReadOnlyList<LabCommandEvent> Commands,
    string PrimaryMetricNote)
{
    public double EvaluateWindMps(double timeSec)
    {
        double wind = InitialWindMps;
        for (int i = 0; i < WindTimeline.Count; i++)
        {
            if (timeSec >= WindTimeline[i].StartTimeSec)
            {
                wind = WindTimeline[i].WindSpeedMps;
            }
            else
            {
                break;
            }
        }
        return wind;
    }
}

public sealed record TimeSeriesSample(
    double TimeSec,
    double SimulatedTick,
    double WindMps,
    double PitchDeg,
    double RotorRpm,
    double GeneratorRpm,
    double ActiveMw,
    double AeroTorqueKnm,
    double GenTorqueKnm,
    double BrakeTorqueKnm,
    double FrictionTorqueKnm,
    double BrakeDiscTempC,
    double BrakePadWearPct,
    bool HoldingBrakeEngaged,
    bool BreakerClosed,
    string ModeLabel);

public sealed record InvariantCheckResult(
    string Name,
    bool Passed,
    string Expected,
    string Actual);

public sealed record RunMetrics(
    double InitialRpm,
    double PeakRpm,
    double FinalRpm,
    double InitialPitchDeg,
    double FinalPitchDeg,
    double StopTimeSec,
    double StopTimeTicks,
    double StartupSyncTimeSec,
    double StartupSyncTimeTicks,
    double PeakBrakeDiscTempC,
    double BrakePadWearDeltaPct,
    double MaxPitchJumpDegPerTick,
    double MaxRpmJumpPerTick,
    double InitialKineticEnergyMj,
    double BrakeEnergyDissipatedMj,
    bool UnfeatheredFrom88Deg,
    bool DeceleratedBeforeFeather);

public sealed record TraceResult(
    string SourceLabel,
    IReadOnlyList<TimeSeriesSample> Samples,
    RunMetrics Metrics,
    IReadOnlyList<InvariantCheckResult> Invariants);

public sealed record ScenarioRunBundle(
    string ModelId,
    string DisplayName,
    double RatedPowerMw,
    double RotorDiameterM,
    DrivetrainArchetype Archetype,
    TurbineRotorPhysics RotorPhysics,
    string ScenarioId,
    string ScenarioName,
    string ScenarioDescription,
    string PrimaryMetricNote,
    TraceResult ReferenceTrace,
    TraceResult? LiveEngineTrace);

public sealed record LabSummaryDocument(
    string GeneratedUtc,
    double ReferenceDtSec,
    double ScadaTimeDilation,
    int ModelCount,
    int ScenarioCount,
    IReadOnlyList<ScenarioRunBundle> Runs);
