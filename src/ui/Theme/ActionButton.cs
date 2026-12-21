using System.Windows;
using WindPark.Contracts.Common;

namespace WindPark.UI.Theme;

/// <summary>
/// Canonical WPF attached properties for interactive SCADA action buttons (ACTION_BTN contract).
/// Locked to the frozen master visual &amp; interaction reference at docs/ui/action-btn-reference.html.
/// </summary>
public static class ActionButton
{
    public static readonly DependencyProperty TagProperty =
        DependencyProperty.RegisterAttached(
            "Tag",
            typeof(string),
            typeof(ActionButton),
            new PropertyMetadata(null));

    public static string? GetTag(DependencyObject element)
        => (string?)element.GetValue(TagProperty);

    public static void SetTag(DependencyObject element, string? value)
        => element.SetValue(TagProperty, value);

    public static readonly DependencyProperty KindProperty =
        DependencyProperty.RegisterAttached(
            "Kind",
            typeof(ActionButtonKind),
            typeof(ActionButton),
            new PropertyMetadata(ActionButtonKind.STATEFUL));

    public static ActionButtonKind GetKind(DependencyObject element)
        => (ActionButtonKind)element.GetValue(KindProperty);

    public static void SetKind(DependencyObject element, ActionButtonKind value)
        => element.SetValue(KindProperty, value);

    public static readonly DependencyProperty StateProperty =
        DependencyProperty.RegisterAttached(
            "State",
            typeof(ActionButtonLifecycleState),
            typeof(ActionButton),
            new PropertyMetadata(ActionButtonLifecycleState.IDLE));

    public static ActionButtonLifecycleState GetState(DependencyObject element)
        => (ActionButtonLifecycleState)element.GetValue(StateProperty);

    public static void SetState(DependencyObject element, ActionButtonLifecycleState value)
        => element.SetValue(StateProperty, value);
}
