using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;

namespace WindPark.Contracts.Supervision;

/// <summary>
/// Thrown exclusively when a TIER_0_KERNEL_CRITICAL service fails and the application must terminate safely.
/// </summary>
public sealed class KernelCriticalException : Exception
{
    public string ModuleId { get; }

    public KernelCriticalException(string moduleId, string message, Exception? innerException = null)
        : base($"Critical kernel failure in '{moduleId}': {message}", innerException)
    {
        ModuleId = moduleId;
    }
}

public interface ISeededRng
{
    ulong NextUInt64();
    double NextUnitDouble();
    double NextRange(double minInclusive, double maxExclusive);
    ISeededRng DeriveSubstream(string childScope);
}

public sealed record SubsystemSupervisionRecord(
    string ModuleId,
    EngineId OwnerEngine,
    CriticalityTier CriticalityTier,
    SupervisionHealthState HealthState,
    int SimulatedLatencyTicks,
    long LastHeartbeatTick,
    int ConsecutiveFaultCount,
    string? LastFaultSummary = null);

public sealed record EngineTickInput(
    long Tick,
    int SimulatedMinutesPerTick,
    SimulationWorldState ReadOnlyWorld,
    IReadOnlyList<CommandEnvelope> Commands,
    IReadOnlyList<EventEnvelope> IncomingEvents,
    ISeededRng Rng,
    bool IsOrchestratedInbox = false)
{
    public bool IsFreshEvent(EventEnvelope ev, EngineId consumerEngine) =>
        IsOrchestratedInbox || EventInboxFreshness.IsFreshForDirectHarness(Tick, ev, consumerEngine);
}

internal static class EventInboxFreshness
{
    private static int StageIndex(EngineId id) => id switch
    {
        EngineId.WEATHER_SITE => 0,
        EngineId.CHAOS_ENGINE => 1,
        EngineId.TURBINE_SUBSYSTEMS => 2,
        EngineId.WORK_FLEET_EMERGENCY => 3,
        EngineId.PLANT_BESS_GRID => 4,
        _ => 5
    };

    public static bool IsFreshForDirectHarness(long currentTick, EventEnvelope ev, EngineId consumerEngine) =>
        StageIndex(ev.SourceEngine) < StageIndex(consumerEngine)
            ? ev.Tick == currentTick
            : (ev.Tick == currentTick || ev.Tick == currentTick - 1);
}

public sealed record EngineTickOutput(
    string ModuleId,
    EngineId OwnerEngine,
    long ProducedAtTick,
    long DeliverAtTick,
    Func<SimulationWorldState, SimulationWorldState>? StatePatch,
    IReadOnlyList<EventEnvelope> EmittedEvents,
    IReadOnlyList<SubsystemSupervisionRecord>? ChildSupervisionRecords = null);

/// <summary>
/// Uniform contract implemented by each of the 5 discrete simulation engines.
/// </summary>
public interface ISimulationEngine
{
    string ModuleId { get; }
    EngineId EngineId { get; }
    CriticalityTier CriticalityTier { get; }
    int SimulatedLatencyTicks { get; }
    TimeSpan WatchdogTimeout { get; }

    Task<EngineTickOutput> ExecuteTickAsync(EngineTickInput input, CancellationToken cancellationToken);
}

public sealed record SubsystemTickInput(
    long Tick,
    string TurbineId,
    TurbineUnitState CurrentTurbine,
    TurbineWindSample LocalWind,
    IReadOnlyList<CommandEnvelope> Commands,
    IReadOnlyList<EventEnvelope> IncomingEvents,
    ISeededRng Rng,
    bool IsOrchestratedInbox = false)
{
    public bool IsFreshEvent(EventEnvelope ev, EngineId consumerEngine = EngineId.TURBINE_SUBSYSTEMS) =>
        IsOrchestratedInbox || EventInboxFreshness.IsFreshForDirectHarness(Tick, ev, consumerEngine);
}

public sealed record SubsystemTickOutput(
    string SubsystemId,
    string TurbineId,
    long ProducedAtTick,
    long DeliverAtTick,
    Func<TurbineUnitState, TurbineUnitState>? TurbinePatch,
    IReadOnlyList<EventEnvelope> EmittedEvents);

/// <summary>
/// Pluggable contract for individual turbine subsystems (rotor/pitch, gearbox, generator, braking, yaw, converter, CMS).
/// Each subsystem executes independently with its own simulated latency and watchdog fault boundary.
/// </summary>
public interface ISubsystemModule
{
    string SubsystemId { get; }
    CriticalityTier CriticalityTier { get; }
    int SimulatedLatencyTicks { get; }
    TimeSpan WatchdogTimeout { get; }

    Task<SubsystemTickOutput> ExecuteTickAsync(SubsystemTickInput input, CancellationToken cancellationToken);
}
