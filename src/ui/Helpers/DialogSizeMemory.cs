using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace WindPark.UI.Helpers;

/// <summary>
/// Remembers user-resized Width and Height for fixed-layout operational WPF dialogs within the current game session,
/// provides first-open fit-to-content sizing for variable-length modal dialogs, and preserves owner/main-window
/// foreground Z-order when dialogs close (preventing WPF's Win32 focus-drop quirk).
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

    /// <summary>
    /// Clears session-cached dialog sizes and closing-window tracking. Intended for deterministic test isolation.
    /// </summary>
    public static void ClearSessionMemory()
    {
        SavedSizes.Clear();
        ClosingWindows.Clear();
    }

    /// <summary>
    /// Clamps a desired dialog size into the available work area with a symmetric margin.
    /// </summary>
    public static Size ComputeClampedSize(Size desired, double minWidth, double minHeight, Rect workArea, double margin = 40.0)
    {
        double safeMinW = minWidth > 0 ? minWidth : 380;
        double safeMinH = minHeight > 0 ? minHeight : 260;
        double maxW = Math.Max(safeMinW, workArea.Width - margin);
        double maxH = Math.Max(safeMinH, workArea.Height - margin);
        return new Size(Math.Clamp(desired.Width, safeMinW, maxW), Math.Clamp(desired.Height, safeMinH, maxH));
    }

    /// <summary>
    /// Attaches session size persistence and owner foreground restoration for fixed-layout resizable operational windows.
    /// Do NOT use on variable-content confirmation/message dialogs (use <see cref="AttachVariableContentFit"/> instead).
    /// </summary>
    public static void Attach(Window window, string dialogKey)
    {
        if (IsSuspended)
        {
            return;
        }

        if (SavedSizes.TryGetValue(dialogKey, out var saved))
        {
            var clamped = ComputeClampedSize(saved, window.MinWidth, window.MinHeight, SystemParameters.WorkArea, margin: 40.0);
            window.SizeToContent = SizeToContent.Manual;
            window.Width = clamped.Width;
            window.Height = clamped.Height;
        }

        window.SizeChanged += (_, _) =>
        {
            if (window.WindowState == WindowState.Normal && window.ActualWidth > 0 && window.ActualHeight > 0)
            {
                SavedSizes[dialogKey] = new Size(window.ActualWidth, window.ActualHeight);
            }
        };

        AttachForegroundRestore(window, onClosingSaveSize: () =>
        {
            if (window.WindowState == WindowState.Normal && window.ActualWidth > 0 && window.ActualHeight > 0)
            {
                SavedSizes[dialogKey] = new Size(window.ActualWidth, window.ActualHeight);
            }
        });
    }

    /// <summary>
    /// Configures variable-content modal dialogs (confirmations, notices, framed prose messages) so they ALWAYS
    /// scale to show 100% of their body and pinned footer buttons on first open whenever the content fits on screen,
    /// without persisting a shared session size that could shrink subsequent longer prompts.
    /// </summary>
    public static void AttachVariableContentFit(
        Window window,
        ScrollViewer? bodyScrollViewer = null,
        double workAreaMargin = 48.0)
    {
        var workArea = SystemParameters.WorkArea;
        double minW = window.MinWidth > 0 ? window.MinWidth : 380;
        double minH = window.MinHeight > 0 ? window.MinHeight : 220;
        double maxW = Math.Max(minW, workArea.Width - workAreaMargin);
        double maxH = Math.Max(minH, workArea.Height - workAreaMargin);

        window.MaxWidth = maxW;
        window.MaxHeight = maxH;
        if (!double.IsNaN(window.Width) && window.Width > maxW)
        {
            window.Width = maxW;
        }

        window.SizeToContent = SizeToContent.Height;

        window.Loaded += (_, _) =>
        {
            EnsureBodyFitsWithoutClipping(window, bodyScrollViewer, workAreaMargin);
            UiDispatcher.Post(
                window.Dispatcher,
                () => EnsureBodyFitsWithoutClipping(window, bodyScrollViewer, workAreaMargin),
                priority: DispatcherPriority.Loaded);
        };

        if (!IsSuspended)
        {
            AttachForegroundRestore(window, onClosingSaveSize: null);
        }
    }

    /// <summary>
    /// Expands a loaded variable-content dialog vertically (up to <c>WorkArea.Height - workAreaMargin</c>)
    /// if Win32 non-client chrome or DPI text-wrapping caused the body <see cref="ScrollViewer"/> to overflow
    /// after initial <see cref="SizeToContent.Height"/> layout, then keeps the window inside the screen work area.
    /// </summary>
    internal static void EnsureBodyFitsWithoutClipping(
        Window window,
        ScrollViewer? bodyScrollViewer,
        double workAreaMargin = 48.0)
    {
        var workArea = SystemParameters.WorkArea;
        double minH = window.MinHeight > 0 ? window.MinHeight : 220;
        double maxH = Math.Max(minH, workArea.Height - workAreaMargin);
        window.MaxHeight = maxH;

        window.UpdateLayout();

        if (bodyScrollViewer is not null && window.ActualHeight > 0)
        {
            double overflow = bodyScrollViewer.ExtentHeight - bodyScrollViewer.ViewportHeight;
            if (overflow > 0.5 && window.ActualHeight < maxH - 0.5)
            {
                double targetHeight = Math.Min(maxH, Math.Ceiling(window.ActualHeight + overflow + 8.0));
                window.SizeToContent = SizeToContent.Manual;
                window.Height = Math.Max(minH, targetHeight);
                window.UpdateLayout();
            }
        }

        if (window.IsVisible && window.ActualHeight > 0 && !double.IsNaN(window.Top))
        {
            double bottomLimit = workArea.Bottom - 12.0;
            if (window.Top + window.ActualHeight > bottomLimit)
            {
                window.Top = Math.Max(workArea.Top + 12.0, bottomLimit - window.ActualHeight);
            }
        }
    }

    private static void AttachForegroundRestore(Window window, Action? onClosingSaveSize)
    {
        bool wasActiveOnClosing = false;
        Window? restoreTarget = null;

        window.Closing += (_, e) =>
        {
            if (e.Cancel)
            {
                return;
            }

            ClosingWindows.Add(window);
            onClosingSaveSize?.Invoke();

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
            UiDispatcher.Post(
                target.Dispatcher,
                () => TryRestoreForeground(target, closingWindow: window, allowTopmostNudge: true),
                priority: DispatcherPriority.Input);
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
