using System.Windows;

namespace WindPark.UI.Theme;

/// <summary>
/// Canonical visual lifecycle state for SCADA buttons and choice controls per ui-style-guide:
/// Normal -> Pending (teal outline) -> Executing (teal outline + slow-flashing subtle teal fill)
/// -> Selected (teal outline + solid subtle teal fill), with EmergencySelected (red) reserved solely
/// for Emergency Services (911 / USCG) and Error (brief dim red flash) on unexpected command rejection.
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
/// Attached dependency properties enabling unified selection, execution-pulse, and error-flash
/// styling across all ScadaButtonStyle controls without duplicating XAML storyboards.
/// </summary>
public static class ScadaControlState
{
    public static readonly DependencyProperty VisualStateProperty =
        DependencyProperty.RegisterAttached(
            "VisualState",
            typeof(ScadaButtonVisualState),
            typeof(ScadaControlState),
            new PropertyMetadata(ScadaButtonVisualState.Normal));

    public static ScadaButtonVisualState GetVisualState(DependencyObject element)
        => (ScadaButtonVisualState)element.GetValue(VisualStateProperty);

    public static void SetVisualState(DependencyObject element, ScadaButtonVisualState value)
        => element.SetValue(VisualStateProperty, value);
}
