using System.Windows;
using System.Windows.Threading;

namespace WindPark.UI.Helpers;

/// <summary>
/// Remembers user-resized Width and Height for operational WPF dialogs within the current game session
/// and preserves owner/main-window foreground Z-order when dialogs close (preventing WPF's Win32 focus-drop quirk).
/// </summary>
public static class DialogSizeMemory
{
    private static readonly Dictionary<string, Size> SavedSizes = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<Window> ClosingWindows = new();

    /// <summary>
    /// When true (e.g., during automated BL-053 screenshot capture), dialogs keep their deterministic
    /// native design dimensions and do not mutate session size memory or nudge OS foreground Z-order.
    /// </summary>
    public static bool IsSuspended { get; set; }

    /// <summary>
    /// Tracks an owner window (such as MainWindow) so closing child dialogs do not fight app shutdown or slot switches.
    /// </summary>
    public static void TrackOwnerWindow(Window ownerWindow)
    {
        ownerWindow.Closing += (_, e) =>
        {
            if (!e.Cancel)
            {
                ClosingWindows.Add(ownerWindow);
            }
        };
        ownerWindow.Closed += (_, _) => ClosingWindows.Remove(ownerWindow);
    }

    public static void Attach(Window window, string dialogKey)
    {
        if (IsSuspended)
        {
            return;
        }

        if (SavedSizes.TryGetValue(dialogKey, out var saved))
        {
            var workArea = SystemParameters.WorkArea;
            double minW = window.MinWidth > 0 ? window.MinWidth : 380;
            double minH = window.MinHeight > 0 ? window.MinHeight : 260;
            double maxW = Math.Max(minW, workArea.Width - 40);
            double maxH = Math.Max(minH, workArea.Height - 40);

            window.SizeToContent = SizeToContent.Manual;
            window.Width = Math.Clamp(saved.Width, minW, maxW);
            window.Height = Math.Clamp(saved.Height, minH, maxH);
        }

        window.SizeChanged += (_, _) =>
        {
            if (window.WindowState == WindowState.Normal && window.ActualWidth > 0 && window.ActualHeight > 0)
            {
                SavedSizes[dialogKey] = new Size(window.ActualWidth, window.ActualHeight);
            }
        };

        bool wasActiveOnClosing = false;
        Window? restoreTarget = null;

        window.Closing += (_, e) =>
        {
            if (e.Cancel)
            {
                return;
            }

            ClosingWindows.Add(window);

            if (window.WindowState == WindowState.Normal && window.ActualWidth > 0 && window.ActualHeight > 0)
            {
                SavedSizes[dialogKey] = new Size(window.ActualWidth, window.ActualHeight);
            }

            wasActiveOnClosing = window.IsActive;
            restoreTarget = ResolveRestoreTarget(window);

            // For modeless owned windows (where Owner is already enabled), hand foreground focus directly
            // to the owner before Win32 destroys the child window so the OS does not drop WindPark behind other apps.
            if (wasActiveOnClosing && restoreTarget is not null && restoreTarget.IsEnabled)
            {
                restoreTarget.Activate();
            }
        };

        window.Closed += (_, _) =>
        {
            ClosingWindows.Remove(window);

            if (!wasActiveOnClosing || restoreTarget is null)
            {
                return;
            }

            var target = restoreTarget;
            restoreTarget = null;

            // Immediate pass plus deferred pass after ShowDialog() re-enables the owner window.
            TryRestoreForeground(target, closingWindow: window, allowTopmostNudge: false);
            target.Dispatcher.BeginInvoke(
                DispatcherPriority.Input,
                new Action(() => TryRestoreForeground(target, closingWindow: window, allowTopmostNudge: true)));
        };
    }

    public static Size? TryGetSavedSize(string dialogKey) =>
        SavedSizes.TryGetValue(dialogKey, out var size) ? size : null;

    internal static Window? ResolveRestoreTarget(Window closingWindow)
    {
        if (IsEligibleRestoreTarget(closingWindow.Owner, closingWindow))
        {
            return closingWindow.Owner;
        }

        var main = Application.Current?.MainWindow;
        if (IsEligibleRestoreTarget(main, closingWindow))
        {
            return main;
        }

        return null;
    }

    private static bool IsEligibleRestoreTarget(Window? candidate, Window closingWindow) =>
        candidate is not null
        && !ReferenceEquals(candidate, closingWindow)
        && candidate.IsLoaded
        && candidate.IsVisible
        && candidate.WindowState != WindowState.Minimized
        && !ClosingWindows.Contains(candidate);

    private static void TryRestoreForeground(Window target, Window closingWindow, bool allowTopmostNudge)
    {
        if (!IsEligibleRestoreTarget(target, closingWindow))
        {
            return;
        }

        // If another WindPark window already received foreground focus, respect it.
        var appWindows = Application.Current?.Windows;
        if (appWindows is not null)
        {
            foreach (var obj in appWindows)
            {
                if (obj is Window w
                    && !ReferenceEquals(w, closingWindow)
                    && w.IsLoaded
                    && w.IsVisible
                    && w.IsActive)
                {
                    return;
                }
            }
        }

        target.Activate();

        // Fallback for Windows 11 Z-order drop during ShowDialog() Win32 teardown:
        // briefly nudge Topmost ONLY if WindPark was active on close and Activate() alone did not reclaim focus.
        if (allowTopmostNudge && !target.IsActive)
        {
            bool previousTopmost = target.Topmost;
            try
            {
                target.Topmost = true;
                target.Activate();
            }
            finally
            {
                target.Topmost = previousTopmost;
            }
        }
    }
}
