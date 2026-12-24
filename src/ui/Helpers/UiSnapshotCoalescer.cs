using System.Windows.Threading;
using WindPark.Contracts.Diagnostics;
using WindPark.Contracts.Runtime;

namespace WindPark.UI.Helpers;

/// <summary>
/// Coalesces rapid bursts of <see cref="ScadaSnapshot"/> updates (e.g., 48-turbine fleet commands or
/// 100x fast-forward ticks) onto the WPF UI thread so at most one refresh is queued at a time,
/// always applying the latest snapshot while preventing UI-thread starvation.
/// </summary>
public sealed class UiSnapshotCoalescer
{
    private readonly Action<Action> _schedule;
    private readonly Action<ScadaSnapshot> _apply;
    private readonly WindParkPerfMetric? _perfMetric;
    private readonly bool _trackOpenConsoleWindow;
    private ScadaSnapshot? _pendingSnapshot;
    private int _dispatchScheduled;
    private int _disposed;

    public UiSnapshotCoalescer(
        Dispatcher dispatcher,
        Action<ScadaSnapshot> apply,
        DispatcherPriority priority = DispatcherPriority.Normal,
        WindParkPerfMetric? perfMetric = null,
        bool trackOpenConsoleWindow = false)
        : this(
            schedule: work =>
            {
                if (!dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
                {
                    dispatcher.BeginInvoke(work, priority);
                }
            },
            apply: apply,
            perfMetric: perfMetric,
            trackOpenConsoleWindow: trackOpenConsoleWindow)
    {
    }

    public UiSnapshotCoalescer(
        Action<Action> schedule,
        Action<ScadaSnapshot> apply,
        WindParkPerfMetric? perfMetric = null,
        bool trackOpenConsoleWindow = false)
    {
        _schedule = schedule ?? throw new ArgumentNullException(nameof(schedule));
        _apply = apply ?? throw new ArgumentNullException(nameof(apply));
        _perfMetric = perfMetric;
        _trackOpenConsoleWindow = trackOpenConsoleWindow;
        if (_trackOpenConsoleWindow)
        {
            WindParkPerfEventSource.Log.TrackConsoleWindowOpen();
        }
    }

    public void Post(ScadaSnapshot snapshot)
    {
        if (snapshot is null || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        Volatile.Write(ref _pendingSnapshot, snapshot);
        if (Interlocked.Exchange(ref _dispatchScheduled, 1) == 0)
        {
            _schedule(Drain);
        }
    }

    public void Cancel()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0 && _trackOpenConsoleWindow)
        {
            WindParkPerfEventSource.Log.TrackConsoleWindowClosed();
        }

        Interlocked.Exchange(ref _pendingSnapshot, null);
    }

    private void Drain()
    {
        Interlocked.Exchange(ref _dispatchScheduled, 0);
        if (Volatile.Read(ref _disposed) != 0)
        {
            Interlocked.Exchange(ref _pendingSnapshot, null);
            return;
        }

        var latest = Interlocked.Exchange(ref _pendingSnapshot, null);
        if (latest is null)
        {
            return;
        }

        using (var _ = _perfMetric.HasValue ? WindParkPerfEventSource.Log.BeginScope(_perfMetric.Value) : default)
        {
            _apply(latest);
        }

        if (Volatile.Read(ref _disposed) == 0
            && Volatile.Read(ref _pendingSnapshot) is not null
            && Interlocked.Exchange(ref _dispatchScheduled, 1) == 0)
        {
            _schedule(Drain);
        }
    }
}
