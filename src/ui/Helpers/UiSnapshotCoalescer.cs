using System.Windows.Threading;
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
    private ScadaSnapshot? _pendingSnapshot;
    private int _dispatchScheduled;
    private int _disposed;

    public UiSnapshotCoalescer(
        Dispatcher dispatcher,
        Action<ScadaSnapshot> apply,
        DispatcherPriority priority = DispatcherPriority.Normal)
        : this(
            schedule: work =>
            {
                if (!dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
                {
                    dispatcher.BeginInvoke(work, priority);
                }
            },
            apply: apply)
    {
    }

    public UiSnapshotCoalescer(Action<Action> schedule, Action<ScadaSnapshot> apply)
    {
        _schedule = schedule ?? throw new ArgumentNullException(nameof(schedule));
        _apply = apply ?? throw new ArgumentNullException(nameof(apply));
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
        Interlocked.Exchange(ref _disposed, 1);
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

        _apply(latest);

        if (Volatile.Read(ref _disposed) == 0
            && Volatile.Read(ref _pendingSnapshot) is not null
            && Interlocked.Exchange(ref _dispatchScheduled, 1) == 0)
        {
            _schedule(Drain);
        }
    }
}
