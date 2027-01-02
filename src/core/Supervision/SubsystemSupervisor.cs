using System.Threading.Channels;
using WindPark.Contracts.Common;
using WindPark.Contracts.Supervision;

namespace WindPark.Core.Supervision;

public sealed record SupervisedExecutionResult<TOutput>(
    bool Succeeded,
    TOutput? Output,
    SubsystemSupervisionRecord SupervisionRecord,
    EventEnvelope? FaultEvent);

/// <summary>
/// Dedicated multi-threaded worker host wrapping a single ISimulationEngine or ISubsystemModule
/// with bounded System.Threading.Channels I/O, watchdog timeout, and bulkhead fault isolation.
/// </summary>
public sealed class SupervisedWorkerHost<TInput, TOutput> : IAsyncDisposable
{
    private sealed record WorkRequest(
        long Tick,
        TInput Input,
        TaskCompletionSource<SupervisedExecutionResult<TOutput>> Completion);

    private readonly string _moduleId;
    private readonly EngineId _ownerEngine;
    private readonly CriticalityTier _criticalityTier;
    private readonly int _simulatedLatencyTicks;
    private readonly TimeSpan _watchdogTimeout;
    private readonly bool _enforceWallClockWatchdog;
    private readonly Func<TInput, CancellationToken, Task<TOutput>> _executor;
    private readonly Channel<WorkRequest> _inputChannel;
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly Task _workerLoopTask;
    private int _disposed;

    private long _lastHeartbeatTick;
    private int _consecutiveFaultCount;
    private SupervisionHealthState _healthState = SupervisionHealthState.ONLINE;
    private string? _lastFaultSummary;

    public SupervisedWorkerHost(
        string moduleId,
        EngineId ownerEngine,
        CriticalityTier criticalityTier,
        int simulatedLatencyTicks,
        TimeSpan watchdogTimeout,
        Func<TInput, CancellationToken, Task<TOutput>> executor,
        bool enforceWallClockWatchdog = true)
    {
        _moduleId = moduleId;
        _ownerEngine = ownerEngine;
        _criticalityTier = criticalityTier;
        _simulatedLatencyTicks = Math.Max(0, simulatedLatencyTicks);
        _watchdogTimeout = watchdogTimeout;
        _executor = executor;
        _enforceWallClockWatchdog = enforceWallClockWatchdog;

        _inputChannel = Channel.CreateBounded<WorkRequest>(new BoundedChannelOptions(16)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait
        });

        _workerLoopTask = Task.Factory.StartNew(
            RunWorkerLoopAsync,
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default).Unwrap();
    }

    public string ModuleId => _moduleId;
    public EngineId OwnerEngine => _ownerEngine;
    public int SimulatedLatencyTicks => _simulatedLatencyTicks;

    public SubsystemSupervisionRecord CurrentRecord => new(
        _moduleId,
        _ownerEngine,
        _criticalityTier,
        _healthState,
        _simulatedLatencyTicks,
        _lastHeartbeatTick,
        _consecutiveFaultCount,
        _lastFaultSummary);

    public async Task<SupervisedExecutionResult<TOutput>> DispatchAsync(
        long tick,
        TInput input,
        CancellationToken cancellationToken)
    {
        var tcs = new TaskCompletionSource<SupervisedExecutionResult<TOutput>>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        await _inputChannel.Writer.WriteAsync(new WorkRequest(tick, input, tcs), cancellationToken)
            .ConfigureAwait(false);

        return await tcs.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task RunWorkerLoopAsync()
    {
        try
        {
            await foreach (var request in _inputChannel.Reader.ReadAllAsync(_shutdownCts.Token).ConfigureAwait(false))
            {
                try
                {
                    var result = await ExecuteSupervisedAsync(request).ConfigureAwait(false);
                    request.Completion.TrySetResult(result);
                }
                catch (KernelCriticalException ex)
                {
                    request.Completion.TrySetException(ex);
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (_shutdownCts.IsCancellationRequested)
        {
            // Clean shutdown.
        }
    }

    private async Task<SupervisedExecutionResult<TOutput>> ExecuteSupervisedAsync(WorkRequest request)
    {
        if (!_enforceWallClockWatchdog)
        {
            try
            {
                TOutput fastOutput = await _executor(request.Input, _shutdownCts.Token).ConfigureAwait(false);
                _lastHeartbeatTick = request.Tick;
                _consecutiveFaultCount = 0;
                _healthState = SupervisionHealthState.ONLINE;
                _lastFaultSummary = null;
                return new SupervisedExecutionResult<TOutput>(true, fastOutput, CurrentRecord, null);
            }
            catch (TimeoutException ex)
            {
                return HandleFault(request.Tick, SupervisionHealthState.COMMS_LOSS, "SYS-902", $"Telemetry communication lost with controller {_moduleId}. Child sensors reporting COMMS_LOSS.", ex);
            }
            catch (Exception ex) when (ex is not KernelCriticalException && !(ex is OperationCanceledException && _shutdownCts.IsCancellationRequested))
            {
                return HandleFault(request.Tick, SupervisionHealthState.WATCHDOG_FAULT, "SYS-901", $"Controller {_moduleId} entered WATCHDOG_FAULT. Child sensors reporting COMMS_LOSS.", ex);
            }
        }

        using var watchdogCts = new CancellationTokenSource(_watchdogTimeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(_shutdownCts.Token, watchdogCts.Token);

        try
        {
            Task<TOutput> execTask = _executor(request.Input, linkedCts.Token);
            TOutput output = await execTask.WaitAsync(_watchdogTimeout, _shutdownCts.Token).ConfigureAwait(false);

            _lastHeartbeatTick = request.Tick;
            _consecutiveFaultCount = 0;
            _healthState = SupervisionHealthState.ONLINE;
            _lastFaultSummary = null;

            return new SupervisedExecutionResult<TOutput>(true, output, CurrentRecord, null);
        }
        catch (TimeoutException ex)
        {
            return HandleFault(request.Tick, SupervisionHealthState.COMMS_LOSS, "SYS-902", $"Telemetry communication lost with controller {_moduleId}. Child sensors reporting COMMS_LOSS.", ex);
        }
        catch (OperationCanceledException ex) when (watchdogCts.IsCancellationRequested && !_shutdownCts.IsCancellationRequested)
        {
            return HandleFault(request.Tick, SupervisionHealthState.COMMS_LOSS, "SYS-902", $"Telemetry communication lost with controller {_moduleId}. Child sensors reporting COMMS_LOSS.", ex);
        }
        catch (Exception ex) when (ex is not KernelCriticalException)
        {
            return HandleFault(request.Tick, SupervisionHealthState.WATCHDOG_FAULT, "SYS-901", $"Controller {_moduleId} entered WATCHDOG_FAULT. Child sensors reporting COMMS_LOSS.", ex);
        }
    }

    private SupervisedExecutionResult<TOutput> HandleFault(
        long tick,
        SupervisionHealthState faultState,
        string alarmCode,
        string summary,
        Exception ex)
    {
        if (_criticalityTier == CriticalityTier.TIER_0_KERNEL_CRITICAL)
        {
            throw new KernelCriticalException(_moduleId, summary, ex);
        }

        _consecutiveFaultCount++;
        _healthState = faultState;
        _lastFaultSummary = summary.Length > 240 ? summary[..240] : summary;

        // Chaos Visibility Firewall: CHAOS_ENGINE faults are DEV_DIAGNOSTIC_ONLY, never PLAYER_SCADA.
        string evId = $"fault-{_moduleId}-t{tick}";
        var meta = new Dictionary<string, string>
        {
            ["sensorSource"] = $"SCADA Kernel Watchdog Supervisor ({_moduleId})"
        };

        EventEnvelope faultEvent;
        if (_ownerEngine == EngineId.CHAOS_ENGINE)
        {
            faultEvent = EventEnvelope.CreateInternal(
                eventId: evId,
                tick: tick,
                sourceEngine: _ownerEngine,
                targetEntityId: _moduleId,
                eventType: faultState == SupervisionHealthState.COMMS_LOSS
                    ? "SUBSYSTEM_COMMS_LOSS"
                    : "SUBSYSTEM_WATCHDOG_FAULT",
                metadata: meta,
                visibility: EventVisibility.DEV_DIAGNOSTIC_ONLY);
        }
        else if (faultState == SupervisionHealthState.COMMS_LOSS)
        {
            faultEvent = ScadaEventEmitter.SessionUi.EmitAltSysSubsystemCommsLoss(
                sourceEngine: _ownerEngine,
                eventId: evId,
                tick: tick,
                targetEntityId: _moduleId,
                moduleId: _moduleId,
                faultSummary: _lastFaultSummary,
                controllerModuleId: _moduleId,
                metadata: meta);
        }
        else
        {
            faultEvent = ScadaEventEmitter.SessionUi.EmitAltSysSubsystemWatchdogFault(
                sourceEngine: _ownerEngine,
                eventId: evId,
                tick: tick,
                targetEntityId: _moduleId,
                moduleId: _moduleId,
                faultSummary: _lastFaultSummary,
                controllerModuleId: _moduleId,
                metadata: meta);
        }

        return new SupervisedExecutionResult<TOutput>(false, default, CurrentRecord, faultEvent);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _inputChannel.Writer.TryComplete();
        await _shutdownCts.CancelAsync().ConfigureAwait(false);
        try
        {
            await _workerLoopTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Ignore expected cancellation.
        }
        _shutdownCts.Dispose();
    }
}
