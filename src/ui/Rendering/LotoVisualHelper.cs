using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using WindPark.UI.Theme;

namespace WindPark.UI.Rendering;

/// <summary>
/// Shared frozen padlock geometry and badge builder for Option A ISA-101 physical LOTO
/// indicators across vector renderers (Site Overview, Plant Mimic, Switchyard, Turbine Switching).
/// </summary>
public static class LotoVisualHelper
{
    public const string PadlockTag = "LOTO_PADLOCK";

    public static readonly Geometry ShackleGeometry = FreezeGeometry("M 8.5,11 L 8.5,8.5 A 3.5,3.5 0 0 1 15.5,8.5 L 15.5,11");
    public static readonly Geometry BodyGeometry = FreezeGeometry("M 8,10.8 L 16,10.8 A 1,1 0 0 1 17,11.8 L 17,17.8 A 1,1 0 0 1 16,18.8 L 8,18.8 A 1,1 0 0 1 7,17.8 L 7,11.8 A 1,1 0 0 1 8,10.8 Z");

    public static Border CreatePadlockBadge(double size, ScadaThemePalette pal)
    {
        var iconCanvas = new Canvas
        {
            Width = 24,
            Height = 24,
            IsHitTestVisible = false
        };
        iconCanvas.Children.Add(new Path
        {
            Data = ShackleGeometry,
            Stroke = pal.LotoBadgeFg,
            StrokeThickness = 2.4,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            IsHitTestVisible = false
        });
        iconCanvas.Children.Add(new Path
        {
            Data = BodyGeometry,
            Fill = pal.LotoBadgeFg,
            Stroke = pal.LotoBadgeBg,
            StrokeThickness = 0.6,
            IsHitTestVisible = false
        });

        var viewbox = new Viewbox
        {
            Stretch = Stretch.Uniform,
            Child = iconCanvas,
            IsHitTestVisible = false
        };

        return new Border
        {
            Width = size,
            Height = size,
            Background = pal.LotoBadgeBg,
            BorderBrush = pal.LotoBadgeFg,
            BorderThickness = new Thickness(0.9),
            CornerRadius = new CornerRadius(1.5),
            Padding = new Thickness(0.5),
            Child = viewbox,
            Tag = PadlockTag,
            IsHitTestVisible = false
        };
    }

    private static Geometry FreezeGeometry(string pathData)
    {
        var geo = Geometry.Parse(pathData);
        geo.Freeze();
        return geo;
    }
}
