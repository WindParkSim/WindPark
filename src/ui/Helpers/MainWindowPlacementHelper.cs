using System.Windows;
using WindPark.UI.Audio;

namespace WindPark.UI.Helpers;

public sealed record MainWindowPlacement(
    double Left,
    double Top,
    double Width,
    double Height,
    WindowState WindowState,
    bool ShouldPersistOnClose);

/// <summary>
/// Deterministic MainWindow startup sizing, monitor-aware first-run defaults, saved bounds validation,
/// and --fixed-screen-size=WxH CLI override logic (BL-079).
/// </summary>
public static class MainWindowPlacementHelper
{
    public const double MinWindowWidth = 1260.0;
    public const double MinWindowHeight = 720.0;
    public const double DefaultRestoreWidth = 1540.0;
    public const double DefaultRestoreHeight = 880.0;
    public const double UltrawideThresholdDipWidth = 2560.0;
    public const double MaxFixedWidth = 7680.0;
    public const double MaxFixedHeight = 4320.0;

    public static Rect GetPrimaryWorkArea() => SystemParameters.WorkArea;

    public static Rect GetVirtualScreenBounds() =>
        new(
            SystemParameters.VirtualScreenLeft,
            SystemParameters.VirtualScreenTop,
            Math.Max(1.0, SystemParameters.VirtualScreenWidth),
            Math.Max(1.0, SystemParameters.VirtualScreenHeight));

    /// <summary>
    /// Computes initial MainWindow placement from CLI override, persisted user preferences,
    /// or monitor-aware smart defaults (Maximized on standard/laptop displays &lt;= 2560 DIPs wide;
    /// centered ~90% height windowed on ultrawide displays &gt; 2560 DIPs wide).
    /// </summary>
    public static MainWindowPlacement ResolveInitialPlacement(
        WindowPreferences? saved,
        int? fixedWidth,
        int? fixedHeight,
        Rect primaryWorkArea,
        Rect virtualScreenBounds)
    {
        Rect safeWork = NormalizeWorkArea(primaryWorkArea);
        Rect safeVirtual = virtualScreenBounds.Width > 0 && virtualScreenBounds.Height > 0
            ? virtualScreenBounds
            : safeWork;

        // 1. Explicit CLI troubleshooting override (--fixed-screen-size=WxH):
        //    Windowed at exact requested dimensions (clamped to min size), centered on primary monitor,
        //    and NEVER overwrites saved user window preferences on close.
        if (fixedWidth.HasValue && fixedHeight.HasValue && fixedWidth.Value > 0 && fixedHeight.Value > 0)
        {
            double w = Math.Clamp(fixedWidth.Value, MinWindowWidth, MaxFixedWidth);
            double h = Math.Clamp(fixedHeight.Value, MinWindowHeight, MaxFixedHeight);
            double left = Math.Max(safeWork.Left, Math.Round(safeWork.Left + ((safeWork.Width - w) / 2.0)));
            double top = Math.Max(safeWork.Top, Math.Round(safeWork.Top + ((safeWork.Height - h) / 2.0)));
            return new MainWindowPlacement(
                Left: left,
                Top: top,
                Width: w,
                Height: h,
                WindowState: WindowState.Normal,
                ShouldPersistOnClose: false);
        }

        // 2. Subsequent launches (without --clean-start): restore saved size, position & maximize state,
        //    clamping safely if a monitor was unplugged or DPI changed.
        if (saved is { HasSavedState: true })
        {
            var copy = saved.Clone();
            double maxSavedW = Math.Max(MinWindowWidth, safeVirtual.Width);
            double maxSavedH = Math.Max(MinWindowHeight, safeVirtual.Height);
            double w = Math.Clamp(Math.Round(copy.Width), MinWindowWidth, maxSavedW);
            double h = Math.Clamp(Math.Round(copy.Height), MinWindowHeight, maxSavedH);

            double left;
            double top;
            if (copy.Left.HasValue
                && copy.Top.HasValue
                && IsRectReachableOnVirtualScreen(new Rect(copy.Left.Value, copy.Top.Value, w, h), safeVirtual))
            {
                left = Math.Round(copy.Left.Value);
                top = Math.Round(copy.Top.Value);
            }
            else
            {
                // Monitor unplugged or bounds off-screen -> re-center cleanly on primary monitor.
                w = Math.Clamp(w, MinWindowWidth, Math.Max(MinWindowWidth, safeWork.Width));
                h = Math.Clamp(h, MinWindowHeight, Math.Max(MinWindowHeight, safeWork.Height));
                left = Math.Max(safeWork.Left, Math.Round(safeWork.Left + ((safeWork.Width - w) / 2.0)));
                top = Math.Max(safeWork.Top, Math.Round(safeWork.Top + ((safeWork.Height - h) / 2.0)));
            }

            return new MainWindowPlacement(
                Left: left,
                Top: top,
                Width: w,
                Height: h,
                WindowState: copy.IsMaximized ? WindowState.Maximized : WindowState.Normal,
                ShouldPersistOnClose: true);
        }

        // 3. First launch (or after --clean-start): monitor-aware smart default!
        if (safeWork.Width <= UltrawideThresholdDipWidth)
        {
            double restoreW = Math.Clamp(Math.Round(Math.Min(DefaultRestoreWidth, safeWork.Width * 0.92)), MinWindowWidth, Math.Max(MinWindowWidth, safeWork.Width));
            double restoreH = Math.Clamp(Math.Round(Math.Min(DefaultRestoreHeight, safeWork.Height * 0.92)), MinWindowHeight, Math.Max(MinWindowHeight, safeWork.Height));
            double left = Math.Max(safeWork.Left, Math.Round(safeWork.Left + ((safeWork.Width - restoreW) / 2.0)));
            double top = Math.Max(safeWork.Top, Math.Round(safeWork.Top + ((safeWork.Height - restoreH) / 2.0)));

            return new MainWindowPlacement(
                Left: left,
                Top: top,
                Width: restoreW,
                Height: restoreH,
                WindowState: WindowState.Maximized,
                ShouldPersistOnClose: true);
        }
        else
        {
            // Ultrawide (> 2560 DIPs wide): open centered at ~90% height so left/right SCADA rails stay cohesive.
            double h = Math.Max(MinWindowHeight, Math.Round(safeWork.Height * 0.90));
            double maxUltrawideW = Math.Max(MinWindowWidth, Math.Min(2240.0, Math.Round(safeWork.Width * 0.85)));
            double w = Math.Clamp(Math.Round(h * 1.72), MinWindowWidth, maxUltrawideW);
            double left = Math.Max(safeWork.Left, Math.Round(safeWork.Left + ((safeWork.Width - w) / 2.0)));
            double top = Math.Max(safeWork.Top, Math.Round(safeWork.Top + ((safeWork.Height - h) / 2.0)));

            return new MainWindowPlacement(
                Left: left,
                Top: top,
                Width: w,
                Height: h,
                WindowState: WindowState.Normal,
                ShouldPersistOnClose: true);
        }
    }

    public static void ApplyToWindow(Window window, MainWindowPlacement placement)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(placement);

        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = placement.Left;
        window.Top = placement.Top;
        window.Width = placement.Width;
        window.Height = placement.Height;
        window.WindowState = placement.WindowState;
    }

    public static WindowPreferences CaptureFromWindow(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        bool isMaximized = window.WindowState == WindowState.Maximized;
        Rect bounds = window.WindowState == WindowState.Normal
            ? new Rect(
                window.Left,
                window.Top,
                window.ActualWidth > 0 ? window.ActualWidth : window.Width,
                window.ActualHeight > 0 ? window.ActualHeight : window.Height)
            : window.RestoreBounds;

        if (bounds.IsEmpty || !double.IsFinite(bounds.Width) || bounds.Width < MinWindowWidth || !double.IsFinite(bounds.Height) || bounds.Height < MinWindowHeight)
        {
            bounds = new Rect(
                double.IsFinite(window.Left) ? window.Left : 0,
                double.IsFinite(window.Top) ? window.Top : 0,
                Math.Max(MinWindowWidth, double.IsFinite(window.Width) ? window.Width : DefaultRestoreWidth),
                Math.Max(MinWindowHeight, double.IsFinite(window.Height) ? window.Height : DefaultRestoreHeight));
        }

        var prefs = new WindowPreferences
        {
            HasSavedState = true,
            IsMaximized = isMaximized,
            Width = Math.Round(Math.Max(MinWindowWidth, bounds.Width)),
            Height = Math.Round(Math.Max(MinWindowHeight, bounds.Height)),
            Left = double.IsFinite(bounds.Left) ? Math.Round(bounds.Left) : null,
            Top = double.IsFinite(bounds.Top) ? Math.Round(bounds.Top) : null
        };
        prefs.EnsureDefaults();
        return prefs;
    }

    private static Rect NormalizeWorkArea(Rect workArea)
    {
        if (workArea.IsEmpty || !double.IsFinite(workArea.Width) || workArea.Width <= 0 || !double.IsFinite(workArea.Height) || workArea.Height <= 0)
        {
            return new Rect(0, 0, DefaultRestoreWidth, DefaultRestoreHeight);
        }
        return workArea;
    }

    private static bool IsRectReachableOnVirtualScreen(Rect candidate, Rect virtualBounds)
    {
        if (!double.IsFinite(candidate.Left) || !double.IsFinite(candidate.Top))
        {
            return false;
        }

        // Title bar must stay reachable (not buried above the top of the virtual desktop).
        if (candidate.Top < virtualBounds.Top - 8.0)
        {
            return false;
        }

        Rect overlap = Rect.Intersect(candidate, virtualBounds);
        if (overlap.IsEmpty)
        {
            return false;
        }

        return overlap.Width >= 120.0 && overlap.Height >= 60.0;
    }
}
