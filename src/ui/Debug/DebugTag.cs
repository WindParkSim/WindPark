using System.Windows;
using System.Windows.Controls;
using WindPark.UI.Helpers;

namespace WindPark.UI.Debug;

/// <summary>
/// Attached-property manager for optional [WP-...] debug tooltips across all WPF elements,
/// including lazily realized TabItems and DataGrid column headers.
/// </summary>
public static class DebugTag
{
    private static readonly object SyncLock = new();
    private static readonly List<WeakReference<FrameworkElement>> TrackedElements = new();

    public static bool IsEnabled { get; private set; }

    public static readonly DependencyProperty InfoProperty = DependencyProperty.RegisterAttached(
        "Info",
        typeof(string),
        typeof(DebugTag),
        new PropertyMetadata(null, OnDebugMetadataChanged));

    public static readonly DependencyProperty PlayerTipProperty = DependencyProperty.RegisterAttached(
        "PlayerTip",
        typeof(string),
        typeof(DebugTag),
        new PropertyMetadata(null, OnDebugMetadataChanged));

    public static void SetInfo(DependencyObject element, string? value) => element.SetValue(InfoProperty, value);
    public static string? GetInfo(DependencyObject element) => (string?)element.GetValue(InfoProperty);

    public static void SetPlayerTip(DependencyObject element, string? value) => element.SetValue(PlayerTipProperty, value);
    public static string? GetPlayerTip(DependencyObject element) => (string?)element.GetValue(PlayerTipProperty);

    public static void SetEnabled(bool enabled)
    {
        IsEnabled = enabled;
        RefreshAll();
    }

    public static void RefreshAll()
    {
        List<FrameworkElement> alive = new();
        lock (SyncLock)
        {
            for (int i = TrackedElements.Count - 1; i >= 0; i--)
            {
                if (TrackedElements[i].TryGetTarget(out var target))
                {
                    alive.Add(target);
                }
                else
                {
                    TrackedElements.RemoveAt(i);
                }
            }
        }

        foreach (var el in alive)
        {
            if (el.Dispatcher.CheckAccess())
            {
                ApplyToElement(el);
            }
            else if (!el.Dispatcher.HasShutdownStarted && !el.Dispatcher.HasShutdownFinished)
            {
                el.Dispatcher.BeginInvoke(() => ApplyToElement(el));
            }
        }
    }

    public static void ApplyDynamicTooltip(FrameworkElement element, string debugId, string? playerTip, bool showPlayerTipWhenNormal = true)
    {
        string debugText = string.IsNullOrWhiteSpace(playerTip)
            ? $"[{debugId}]"
            : $"[{debugId}] {playerTip}";

        SetInfo(element, debugText);
        SetPlayerTip(element, showPlayerTipWhenNormal ? playerTip : null);
    }

    private static void OnDebugMetadataChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement el)
        {
            return;
        }

        lock (SyncLock)
        {
            bool alreadyTracked = TrackedElements.Any(w => w.TryGetTarget(out var t) && ReferenceEquals(t, el));
            if (!alreadyTracked)
            {
                TrackedElements.Add(new WeakReference<FrameworkElement>(el));
            }
        }

        ApplyToElement(el);
    }

    private static void ApplyToElement(FrameworkElement el)
    {
        if (IsEnabled)
        {
            string? debugInfo = GetInfo(el);
            el.ToolTip = debugInfo;
            ToolTipService.SetIsEnabled(el, !string.IsNullOrWhiteSpace(debugInfo));
            ToolTipService.SetInitialShowDelay(el, ScadaTooltipController.DebugModeHoverDelayMs);
            ToolTipService.SetBetweenShowDelay(el, ScadaTooltipController.DebugModeHoverDelayMs);
            ToolTipService.SetShowDuration(el, 15000);
            ToolTipService.SetShowOnDisabled(el, true);
        }
        else
        {
            string? playerTip = GetPlayerTip(el);
            el.ToolTip = playerTip;
            ToolTipService.SetIsEnabled(el, ScadaTooltipController.TooltipsEnabled && !string.IsNullOrWhiteSpace(playerTip));
            ToolTipService.SetInitialShowDelay(el, ScadaTooltipController.HoverDelayMs);
            ToolTipService.SetBetweenShowDelay(el, ScadaTooltipController.StandardBetweenShowDelayMs);
        }
    }
}
