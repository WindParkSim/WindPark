using System.Collections;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Threading;

namespace WindPark.UI.Helpers;

/// <summary>
/// Canonical WPF Dispatcher marshaling and CollectionView synchronization helpers.
/// All ViewModel state and ObservableCollection mutations belong to the ViewModel's owner Dispatcher thread.
/// </summary>
public static class UiDispatcher
{
    /// <summary>
    /// Returns true when the current thread owns <paramref name="dispatcher"/> (or when no dispatcher
    /// is attached), allowing hot paths to avoid delegate/closure allocations completely.
    /// </summary>
    public static bool IsOnOwnerThread(Dispatcher? dispatcher) =>
        dispatcher is null || dispatcher.CheckAccess();

    /// <summary>
    /// Runs <paramref name="work"/> inline when already on <paramref name="dispatcher"/> (or when no
    /// dispatcher is attached), otherwise queues it asynchronously with shutdown and disposal guards.
    /// </summary>
    public static void Marshal(
        Dispatcher? dispatcher,
        Action work,
        Func<bool>? isDisposed = null,
        DispatcherPriority priority = DispatcherPriority.Normal)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (isDisposed?.Invoke() == true)
        {
            return;
        }

        if (dispatcher is null || dispatcher.CheckAccess())
        {
            work();
            return;
        }

        if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
        {
            return;
        }

        dispatcher.BeginInvoke(() =>
        {
            if (isDisposed?.Invoke() == true)
            {
                return;
            }
            work();
        }, priority);
    }

    /// <summary>
    /// Always queues <paramref name="work"/> asynchronously on <paramref name="dispatcher"/>
    /// (for post-layout focus/measurement callbacks) with shutdown and disposal guards.
    /// </summary>
    public static void Post(
        Dispatcher? dispatcher,
        Action work,
        Func<bool>? isDisposed = null,
        DispatcherPriority priority = DispatcherPriority.Normal)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (isDisposed?.Invoke() == true || dispatcher is null)
        {
            return;
        }

        if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
        {
            return;
        }

        dispatcher.BeginInvoke(() =>
        {
            if (isDisposed?.Invoke() == true)
            {
                return;
            }
            work();
        }, priority);
    }

    /// <summary>
    /// Captures the owner thread's Dispatcher after CollectionView initialization so lazy
    /// Dispatcher attachment on ThreadPool threads is never missed.
    /// </summary>
    public static Dispatcher? CaptureOwner(params ICollectionView?[] views)
    {
        var current = Dispatcher.FromThread(Thread.CurrentThread);
        if (current is not null)
        {
            return current;
        }

        foreach (var view in views)
        {
            if (view is DispatcherObject { Dispatcher: { } disp })
            {
                return disp;
            }
        }

        return null;
    }

    /// <summary>
    /// Enables WPF cross-thread collection synchronization and returns the default ICollectionView.
    /// Call <see cref="DisableSynchronization"/> during Dispose/Cleanup.
    /// </summary>
    public static ICollectionView CreateSynchronizedView<T>(
        ObservableCollection<T> collection,
        object syncLock,
        Predicate<object>? filter = null)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(syncLock);

        BindingOperations.EnableCollectionSynchronization(collection, syncLock);
        var view = CollectionViewSource.GetDefaultView(collection);
        if (filter is not null)
        {
            view.Filter = filter;
        }

        return view;
    }

    /// <summary>
    /// Enables WPF cross-thread collection synchronization for each supplied collection.
    /// Call <see cref="DisableSynchronization"/> during Dispose/Cleanup.
    /// </summary>
    public static void EnableSynchronization(object syncLock, params IEnumerable[] collections)
    {
        ArgumentNullException.ThrowIfNull(syncLock);
        foreach (var col in collections)
        {
            if (col is not null)
            {
                BindingOperations.EnableCollectionSynchronization(col, syncLock);
            }
        }
    }

    /// <summary>
    /// Disables cross-thread collection synchronization for each supplied collection.
    /// </summary>
    public static void DisableSynchronization(params IEnumerable[] collections)
    {
        foreach (var col in collections)
        {
            if (col is not null)
            {
                BindingOperations.DisableCollectionSynchronization(col);
            }
        }
    }
}
