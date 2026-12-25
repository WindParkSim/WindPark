using System.Windows;
using System.Windows.Media;

namespace WindPark.UI.Theme;

/// <summary>
/// Active-selection indicator style rendered in the left gutter of a clinical SCADA dropdown MenuItem.
/// </summary>
public enum ScadaMenuSelectionKind
{
    None = 0,
    Check = 1,
    RadioDot = 2
}

/// <summary>
/// Attached properties for WindPark's flat clinical MenuItem template:
/// - IconData: reusable StreamGeometry glyph rendered in the icon column (avoids WPF UIElement single-parent issues).
/// - SelectionKind: visual indicator style (Check square or RadioDot circle) shown in the selection gutter.
/// </summary>
public static class ScadaMenu
{
    public static readonly DependencyProperty IconDataProperty =
        DependencyProperty.RegisterAttached(
            "IconData",
            typeof(Geometry),
            typeof(ScadaMenu),
            new PropertyMetadata(null));

    public static Geometry? GetIconData(DependencyObject element) =>
        (Geometry?)element.GetValue(IconDataProperty);

    public static void SetIconData(DependencyObject element, Geometry? value) =>
        element.SetValue(IconDataProperty, value);

    public static readonly DependencyProperty SelectionKindProperty =
        DependencyProperty.RegisterAttached(
            "SelectionKind",
            typeof(ScadaMenuSelectionKind),
            typeof(ScadaMenu),
            new PropertyMetadata(ScadaMenuSelectionKind.None));

    public static ScadaMenuSelectionKind GetSelectionKind(DependencyObject element) =>
        (ScadaMenuSelectionKind)element.GetValue(SelectionKindProperty);

    public static void SetSelectionKind(DependencyObject element, ScadaMenuSelectionKind value) =>
        element.SetValue(SelectionKindProperty, value);
}
