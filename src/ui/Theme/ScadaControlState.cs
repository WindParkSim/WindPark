using System.Windows;
using WindPark.Contracts.Common;

namespace WindPark.UI.Theme;

/// <summary>
/// Legacy compatibility enum bridged directly into ActionButton.State (ActionButtonLifecycleState).
/// Prefer binding theme:ActionButton.State + theme:ActionButton.Tag directly on all operational buttons.
/// </summary>
public enum ScadaButtonVisualState
{
    Normal = 0,
    Pending = 1,
    Executing = 2,
    Selected = 3,
    EmergencySelected = 4,
    Error = 5,
}

/// <summary>
/// Compatibility bridge forwarding legacy ScadaControlState.VisualState updates into theme:ActionButton.State
/// so one canonical Subtle Teal / Red Emergency trigger pipeline governs every SCADA button.
/// </summary>
public static class ScadaControlState
{
    public static readonly DependencyProperty VisualStateProperty =
        DependencyProperty.RegisterAttached(
            "VisualState",
            typeof(ScadaButtonVisualState),
            typeof(ScadaControlState),
            new PropertyMetadata(ScadaButtonVisualState.Normal, OnVisualStateChanged));

    public static ScadaButtonVisualState GetVisualState(DependencyObject element)
        => (ScadaButtonVisualState)element.GetValue(VisualStateProperty);

    public static void SetVisualState(DependencyObject element, ScadaButtonVisualState value)
        => element.SetValue(VisualStateProperty, value);

    private static void OnVisualStateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not ScadaButtonVisualState legacy)
        {
            return;
        }

        ActionButtonLifecycleState mapped = legacy switch
        {
            ScadaButtonVisualState.Pending => ActionButtonLifecycleState.EXECUTING,
            ScadaButtonVisualState.Executing => ActionButtonLifecycleState.EXECUTING,
            ScadaButtonVisualState.Selected => ActionButtonLifecycleState.CONFIRMED_SELECTED,
            ScadaButtonVisualState.EmergencySelected => ActionButtonLifecycleState.EMERGENCY_SELECTED,
            ScadaButtonVisualState.Error => ActionButtonLifecycleState.REJECTED,
            _ => ActionButtonLifecycleState.IDLE
        };

        ActionButton.SetState(d, mapped);
    }
}
