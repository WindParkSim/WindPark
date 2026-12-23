using System.Runtime.CompilerServices;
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
    private static readonly ConditionalWeakTable<FrameworkElement, object?> TrackedSet = new();
    private static readonly List<WeakReference<FrameworkElement>> TrackedElements = new();
    private static int _nextPruneThreshold = 512;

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

        string? resolvedPlayerTip = showPlayerTipWhenNormal ? playerTip : null;
        SetInfo(element, debugText);
        if (!string.Equals(GetPlayerTip(element), resolvedPlayerTip, StringComparison.Ordinal))
        {
            SetPlayerTip(element, resolvedPlayerTip);
        }
    }

    private static void OnDebugMetadataChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement el)
        {
            return;
        }

        lock (SyncLock)
        {
            if (!TrackedSet.TryGetValue(el, out _))
            {
                TrackedSet.Add(el, null);
                TrackedElements.Add(new WeakReference<FrameworkElement>(el));
                if (TrackedElements.Count >= _nextPruneThreshold)
                {
                    int write = 0;
                    for (int i = 0; i < TrackedElements.Count; i++)
                    {
                        if (TrackedElements[i].TryGetTarget(out _))
                        {
                            TrackedElements[write++] = TrackedElements[i];
                        }
                    }
                    if (write < TrackedElements.Count)
                    {
                        TrackedElements.RemoveRange(write, TrackedElements.Count - write);
                    }
                    _nextPruneThreshold = Math.Max(512, TrackedElements.Count * 2);
                }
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
