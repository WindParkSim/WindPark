using System.Diagnostics;
using WindPark.Contracts.Common;
using WindPark.Contracts.Diagnostics;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Rng;
using WindPark.Core.Store;
using WindPark.Core.Supervision;

namespace WindPark.Core.Orchestrator;

public sealed record TickExecutionReport(
    long Tick,
    SimulationWorldState WorldState,
    IReadOnlyList<EventEnvelope> EmittedEvents,
    IReadOnlyList<SubsystemSupervisionRecord> SupervisionRecords,
    double TotalTickMs = 0.0,
    IReadOnlyDictionary<EngineId, double>? EngineTimingsMs = null);

/// <summary>
/// Deterministic 4-stage simulation orchestrator executing the 5 discrete engines
/// inside independent supervised worker threads with virtual-clock simulated latency.
/// </summary>
public sealed class SimulationOrchestrator : IAsyncDisposable
{
    private static readonly EngineId[] FixedExecutionOrder =
    [
        EngineId.WEATHER_SITE,
        EngineId.CHAOS_ENGINE,
        EngineId.TURBINE_SUBSYSTEMS,
        EngineId.WORK_FLEET_EMERGENCY,
        EngineId.PLANT_BESS_GRID
    ];

    private readonly ulong _masterSeed;
    private readonly int _simulatedMinutesPerTick;
    private readonly CanonicalStateStore _store;
    private readonly Dictionary<EngineId, SupervisedWorkerHost<EngineTickInput, EngineTickOutput>> _hosts = new();
    private readonly LatencyDelayQueue<EngineTickOutput> _latencyQueue = new();
    private readonly object _commandQueueLock = new();
    private readonly Queue<CommandEnvelope> _commandQueue = new();
    private long _lastDrainedTick;
    private readonly Dictionary<EngineId, List<EventEnvelope>> _engineEventInboxes = FixedExecutionOrder
        .ToDictionary(static id => id, static _ => new List<EventEnvelope>());
    private readonly bool _enableTickProfiling;
    private int _disposed;

    public SimulationOrchestrator(
        ulong masterSeed,
        int simulatedMinutesPerTick,
        SimulationWorldState initialState,
        IEnumerable<ISimulationEngine> engines,
        bool enforceWallClockWatchdog = true,
        bool enableTickProfiling = false)
    {
        _masterSeed = masterSeed;
        _simulatedMinutesPerTick = simulatedMinutesPerTick;
        _enableTickProfiling = enableTickProfiling;
        _store = new CanonicalStateStore(initialState);
        _lastDrainedTick = initialState.Tick;

        foreach (var engine in engines)
        {
            if (_hosts.ContainsKey(engine.EngineId))
            {
                throw new InvalidOperationException($"Duplicate engine registration for {engine.EngineId}.");
            }

            _hosts[engine.EngineId] = new SupervisedWorkerHost<EngineTickInput, EngineTickOutput>(
                moduleId: engine.ModuleId,
                ownerEngine: engine.EngineId,
                criticalityTier: engine.CriticalityTier,
                simulatedLatencyTicks: engine.SimulatedLatencyTicks,
                watchdogTimeout: engine.WatchdogTimeout,
                executor: engine.ExecuteTickAsync,
                enforceWallClockWatchdog: enforceWallClockWatchdog);
        }
    }

    public ulong MasterSeed => _masterSeed;
    public int SimulatedMinutesPerTick => _simulatedMinutesPerTick;
    public SimulationWorldState CurrentState => _store.Snapshot;

    public void EnqueueCommand(CommandEnvelope command) => _ = EnqueueCommandForNextTick(command);

    public CommandEnvelope EnqueueCommandForNextTick(CommandEnvelope command)
    {
        if (command.TargetEngine == EngineId.CHAOS_ENGINE)
        {
            throw new InvalidOperationException("CHAOS_ENGINE cannot receive operator or automation commands.");
        }

        lock (_commandQueueLock)
        {
            long baseTick = Math.Max(_store.Snapshot.Tick, _lastDrainedTick);
            var effective = command.IssuedAtTick < baseTick
                ? command with { IssuedAtTick = baseTick }
                : command;
            _commandQueue.Enqueue(effective);
            return effective;
        }
    }

    public async Task<TickExecutionReport> StepTickAsync(CancellationToken cancellationToken = default)
    {
        bool emitPerfCounters = WindParkPerfEventSource.Log.IsProfilingActive;
        bool measureTimings = _enableTickProfiling || emitPerfCounters;
        long tickStartStamp = measureTimings ? Stopwatch.GetTimestamp() : 0L;
        Dictionary<EngineId, double>? engineTimings = _enableTickProfiling ? new Dictionary<EngineId, double>(5) : null;

        long nextTick = _store.Snapshot.Tick + 1;
        _store.Commit(s => s with
        {
            Tick = nextTick,
            DomainInternal = s.SafeDomainInternal with { Tick = nextTick }
        });

        // Stage 2: Drain queued commands for this tick.
        var tickCommands = new List<CommandEnvelope>();
        lock (_commandQueueLock)
        {
            _lastDrainedTick = nextTick;
            while (_commandQueue.Count > 0)
            {
                tickCommands.Add(_commandQueue.Dequeue());
            }
        }

        var tickEvents = new List<EventEnvelope>();
        var supervisionRecords = new List<SubsystemSupervisionRecord>();

        // Stage 3: Execute engines in deterministic order on their dedicated supervised worker threads.
        foreach (var engineId in FixedExecutionOrder)
        {
            if (!_hosts.TryGetValue(engineId, out var host))
            {
                continue;
            }

            var scopedCommands = tickCommands.Where(c => c.TargetEngine == engineId).ToList();
            var rng = new DeterministicRng(_masterSeed, host.ModuleId, nextTick);
            var engineInbox = _engineEventInboxes[engineId];
            var incomingForEngine = engineInbox.Count > 0 ? engineInbox.ToList() : new List<EventEnvelope>();
            engineInbox.Clear();
            var input = new EngineTickInput(
                Tick: nextTick,
                SimulatedMinutesPerTick: _simulatedMinutesPerTick,
                ReadOnlyWorld: _store.Snapshot,
                Commands: scopedCommands,
                IncomingEvents: incomingForEngine,
                Rng: rng,
                IsOrchestratedInbox: true);

            long engStartStamp = measureTimings ? Stopwatch.GetTimestamp() : 0L;
            var result = await host.DispatchAsync(nextTick, input, cancellationToken).ConfigureAwait(false);
            if (measureTimings)
            {
                double engineElapsedMs = Stopwatch.GetElapsedTime(engStartStamp).TotalMilliseconds;
                if (engineTimings is not null)
                {
                    engineTimings[engineId] = engineElapsedMs;
                }

                if (emitPerfCounters)
                {
                    WindParkPerfEventSource.Log.RecordEngineTickMs(engineId, engineElapsedMs);
                }
            }
            supervisionRecords.Add(result.SupervisionRecord);

            if (result.FaultEvent is not null)
            {
                tickEvents.Add(result.FaultEvent);
                RouteEventToPeerEngines(result.FaultEvent, result.FaultEvent.SourceEngine);
            }

            if (result.Succeeded && result.Output is not null)
            {
                if (result.Output.ChildSupervisionRecords is not null)
                {
                    supervisionRecords.AddRange(result.Output.ChildSupervisionRecords);
                }

                long deliverAt = Math.Max(nextTick, result.Output.DeliverAtTick);
                _latencyQueue.Enqueue(deliverAt, $"{(int)engineId:D2}-{result.Output.ModuleId}", result.Output);
            }

            // Apply all outputs whose virtual-clock simulated latency has elapsed by nextTick.
            foreach (var readyOutput in _latencyQueue.DrainReady(nextTick))
            {
                if (readyOutput.StatePatch is not null)
                {
                    _store.Commit(readyOutput.StatePatch);
                }

                tickEvents.AddRange(readyOutput.EmittedEvents);
                foreach (var emittedEv in readyOutput.EmittedEvents)
                {
                    RouteEventToPeerEngines(emittedEv, readyOutput.OwnerEngine);
                }
            }
        }

        double totalTickMs = measureTimings
            ? Stopwatch.GetElapsedTime(tickStartStamp).TotalMilliseconds
            : 0.0;
        if (emitPerfCounters)
        {
            WindParkPerfEventSource.Log.RecordMetric(WindParkPerfMetric.TickTotalMs, totalTickMs);
        }

        return new TickExecutionReport(
            Tick: nextTick,
            WorldState: _store.Snapshot,
            EmittedEvents: tickEvents,
            SupervisionRecords: supervisionRecords,
            TotalTickMs: _enableTickProfiling ? totalTickMs : 0.0,
            EngineTimingsMs: engineTimings);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        foreach (var host in _hosts.Values)
        {
            await host.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void RouteEventToPeerEngines(EventEnvelope ev, EngineId sourceEngine)
    {
        for (int i = 0; i < FixedExecutionOrder.Length; i++)
        {
            var targetId = FixedExecutionOrder[i];
            if (targetId != sourceEngine)
            {
                _engineEventInboxes[targetId].Add(ev);
            }
        }
    }
}
