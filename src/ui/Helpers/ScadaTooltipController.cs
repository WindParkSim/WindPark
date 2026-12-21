using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WindPark.UI.Audio;
using WindPark.UI.Debug;

namespace WindPark.UI.Helpers;

/// <summary>
/// Global WPF tooltip controller enforcing the player's enable/disable preference (disabled by default
/// to keep the SCADA console uncluttered), hover pause duration (default 4,000 ms when enabled),
/// and zero between-show cascade delay (0 ms) across every control, DataGrid header, chart, and dialog.
/// Debug Tags mode ([WP-...]) keeps snappy 150 ms tooltips when explicitly enabled for playtesting.
/// </summary>
public static class ScadaTooltipController
{
    public const string InitialShowDelayResourceKey = "ScadaTooltipInitialShowDelayMs";
    public const string BetweenShowDelayResourceKey = "ScadaTooltipBetweenShowDelayMs";
    public const int DebugModeHoverDelayMs = 150;
    public const int StandardBetweenShowDelayMs = 0;

    private static readonly object InitLock = new();
    private static bool _initialized;

    public static bool TooltipsEnabled { get; private set; } = false;
    public static int HoverDelayMs { get; private set; } = TooltipPreferences.DefaultHoverDelayMs;

    /// <summary>
    /// Registers global WPF class handlers and default ToolTipService metadata once per process.
    /// Safe to call multiple times or in headless unit tests.
    /// </summary>
    public static void Initialize()
    {
        lock (InitLock)
        {
            if (_initialized) return;
            _initialized = true;
        }

        try
        {
            ToolTipService.InitialShowDelayProperty.OverrideMetadata(
                typeof(FrameworkElement),
                new FrameworkPropertyMetadata(TooltipPreferences.DefaultHoverDelayMs));
            ToolTipService.BetweenShowDelayProperty.OverrideMetadata(
                typeof(FrameworkElement),
                new FrameworkPropertyMetadata(StandardBetweenShowDelayMs));
        }
        catch
        {
            // Metadata already overridden in this AppDomain (e.g. repeated test host setup).
        }

        EventManager.RegisterClassHandler(
            typeof(FrameworkElement),
            FrameworkElement.ToolTipOpeningEvent,
            new ToolTipEventHandler(OnAnyToolTipOpening),
            handledEventsToo: true);

        EventManager.RegisterClassHandler(
            typeof(FrameworkContentElement),
            FrameworkContentElement.ToolTipOpeningEvent,
            new ToolTipEventHandler(OnAnyToolTipOpening),
            handledEventsToo: true);

        EventManager.RegisterClassHandler(
            typeof(FrameworkElement),
            FrameworkElement.LoadedEvent,
            new RoutedEventHandler(OnAnyElementLoaded),
            handledEventsToo: false);
    }

    public static void Apply(TooltipPreferences? preferences)
    {
        var prefs = preferences ?? new TooltipPreferences();
        prefs.EnsureDefaults();
        Apply(prefs.Enabled, prefs.HoverDelayMs);
    }

    public static void Apply(bool enabled, int hoverDelayMs)
    {
        Initialize();
        TooltipsEnabled = enabled;
        HoverDelayMs = hoverDelayMs <= 0
            ? TooltipPreferences.DefaultHoverDelayMs
            : Math.Clamp(hoverDelayMs, TooltipPreferences.MinHoverDelayMs, TooltipPreferences.MaxHoverDelayMs);

        var app = Application.Current;
        if (app is not null)
        {
            void UpdateAppResourcesAndWindows()
            {
                app.Resources[InitialShowDelayResourceKey] = HoverDelayMs;
                app.Resources[BetweenShowDelayResourceKey] = StandardBetweenShowDelayMs;

                foreach (Window window in app.Windows)
                {
                    if (window is not null)
                    {
                        ApplyDelayToVisualTree(window);
                    }
                }
            }

            if (app.Dispatcher.CheckAccess())
            {
                UpdateAppResourcesAndWindows();
            }
            else if (!app.Dispatcher.HasShutdownStarted && !app.Dispatcher.HasShutdownFinished)
            {
                app.Dispatcher.BeginInvoke(UpdateAppResourcesAndWindows);
            }
        }

        DebugTag.RefreshAll();
    }

    public static bool ShouldSuppressToolTipOpening() => !TooltipsEnabled && !DebugTag.IsEnabled;

    private static void OnAnyToolTipOpening(object sender, ToolTipEventArgs e)
    {
        if (ShouldSuppressToolTipOpening())
        {
            e.Handled = true;
        }
    }

    private static void OnAnyElementLoaded(object sender, RoutedEventArgs e)
    {
        if (DebugTag.IsEnabled || sender is not FrameworkElement el)
        {
            return;
        }

        if (el.ToolTip is not null && string.IsNullOrEmpty(DebugTag.GetInfo(el)))
        {
            ToolTipService.SetInitialShowDelay(el, HoverDelayMs);
            ToolTipService.SetBetweenShowDelay(el, StandardBetweenShowDelayMs);
        }
    }

    private static void ApplyDelayToVisualTree(DependencyObject root)
    {
        if (DebugTag.IsEnabled)
        {
            return;
        }

        if (root is FrameworkElement el && el.ToolTip is not null)
        {
            ToolTipService.SetInitialShowDelay(el, HoverDelayMs);
            ToolTipService.SetBetweenShowDelay(el, StandardBetweenShowDelayMs);
        }

        int childCount = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < childCount; i++)
        {
            ApplyDelayToVisualTree(VisualTreeHelper.GetChild(root, i));
        }
    }
}
