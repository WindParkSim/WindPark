using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using WindPark.Contracts.Presets;
using WindPark.UI.Theme;

namespace WindPark.UI.Rendering;

/// <summary>
/// Renders a miniature full-buildout turbine field layout preview (starter units + expansion pads
/// + MV collector feeders + prevailing wind direction) inside MapSelectorDialog (BL-152).
/// </summary>
public static class MapFieldPreviewRenderer
{
    private static readonly FontFamily ConsolasFont = new("Consolas");
    private static readonly DoubleCollection FeederDash = CreateFrozenDash(3.5, 2.5);

    public static void Render(Canvas canvas, MapPreset? preset)
    {
        canvas.Children.Clear();
        double w = canvas.ActualWidth;
        double h = canvas.ActualHeight;
        if (w < 40 || h < 40) return;

        var pal = ScadaThemeManager.CurrentPalette;
        canvas.Background = pal.BgWell;

        // Subtle clinical coordinate grid
        for (int i = 1; i < 6; i++)
        {
            canvas.Children.Add(new Line
            {
                X1 = w * i / 6.0, Y1 = 0, X2 = w * i / 6.0, Y2 = h,
                Stroke = pal.BorderGrid, StrokeThickness = 1, IsHitTestVisible = false
            });
            canvas.Children.Add(new Line
            {
                X1 = 0, Y1 = h * i / 6.0, X2 = w, Y2 = h * i / 6.0,
                Stroke = pal.BorderGrid, StrokeThickness = 1, IsHitTestVisible = false
            });
        }

        if (preset is null)
        {
            return;
        }

        var starterPads = preset.TurbinePlacements;
        var expansionPads = preset.ExpansionPads;
        var allPoints = new List<(string FeederId, double XM, double YM, bool IsStarter)>(starterPads.Count + expansionPads.Count);
        foreach (var s in starterPads)
        {
            allPoints.Add((s.FeederId, s.Position.XM, s.Position.YM, true));
        }
        foreach (var e in expansionPads)
        {
            allPoints.Add((e.FeederId, e.Position.XM, e.Position.YM, false));
        }

        if (allPoints.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = "No pad coordinates defined for this map.",
                FontFamily = ConsolasFont,
                FontSize = 11,
                Foreground = pal.TextMuted
            };
            empty.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(empty, Math.Max(8, (w - empty.DesiredSize.Width) * 0.5));
            Canvas.SetTop(empty, Math.Max(8, (h - empty.DesiredSize.Height) * 0.5));
            canvas.Children.Add(empty);
            return;
        }

        double minX = allPoints.Min(static p => p.XM) - 220;
        double maxX = allPoints.Max(static p => p.XM) + 220;
        double minY = allPoints.Min(static p => p.YM) - 220;
        double maxY = allPoints.Max(static p => p.YM) + 220;
        double spanX = Math.Max(1.0, maxX - minX);
        double spanY = Math.Max(1.0, maxY - minY);

        const double padX = 26.0;
        const double padTop = 30.0;
        const double padBottom = 28.0;
        double scale = Math.Min((w - (2 * padX)) / spanX, (h - padTop - padBottom) / spanY);
        double offsetX = (w - (spanX * scale)) * 0.5;
        double offsetY = padBottom + ((h - padTop - padBottom - (spanY * scale)) * 0.5);

        Point ToScreen(double xm, double ym) => new(
            offsetX + ((xm - minX) * scale),
            h - (offsetY + ((ym - minY) * scale)));

        // MV collector feeder lines across full buildout (ordered along each feeder's principal axis).
        foreach (var group in allPoints.GroupBy(static p => p.FeederId, StringComparer.OrdinalIgnoreCase))
        {
            double feederSpanX = group.Max(static p => p.XM) - group.Min(static p => p.XM);
            double feederSpanY = group.Max(static p => p.YM) - group.Min(static p => p.YM);
            var ordered = feederSpanY > feederSpanX
                ? group.OrderBy(static p => p.YM).ThenBy(static p => p.XM).ToList()
                : group.OrderBy(static p => p.XM).ThenBy(static p => p.YM).ToList();
            for (int i = 1; i < ordered.Count; i++)
            {
                var p1 = ToScreen(ordered[i - 1].XM, ordered[i - 1].YM);
                var p2 = ToScreen(ordered[i].XM, ordered[i].YM);
                canvas.Children.Add(new Line
                {
                    X1 = p1.X,
                    Y1 = p1.Y,
                    X2 = p2.X,
                    Y2 = p2.Y,
                    Stroke = pal.AccentSteel,
                    Opacity = 0.55,
                    StrokeThickness = 1.2,
                    StrokeDashArray = FeederDash,
                    IsHitTestVisible = false
                });
            }
        }

        Brush starterFill = pal.AccentInfo;
        double windRad = preset.SiteModifiers.PrevailingWindDeg * Math.PI / 180.0;
        double frontX = Math.Sin(windRad);
        double frontY = -Math.Cos(windRad);
        double bladeDirX = Math.Cos(windRad);
        double bladeDirY = Math.Sin(windRad);

        // Expansion pads (hollow rings)
        foreach (var pad in expansionPads)
        {
            var pt = ToScreen(pad.Position.XM, pad.Position.YM);
            const double r = 3.5;
            var ring = new Ellipse
            {
                Width = r * 2.0,
                Height = r * 2.0,
                Fill = pal.BgPanel,
                Stroke = pal.BorderMajor,
                StrokeThickness = 1.2,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(ring, pt.X - r);
            Canvas.SetTop(ring, pt.Y - r);
            canvas.Children.Add(ring);
        }

        // Starter turbines (filled nodes + tangent upwind blade plane)
        foreach (var t in starterPads)
        {
            var pt = ToScreen(t.Position.XM, t.Position.YM);
            const double r = 4.5;
            double touchDist = r + 1.5;
            double hx = pt.X + (frontX * touchDist);
            double hy = pt.Y + (frontY * touchDist);
            const double halfBlade = 6.5;

            canvas.Children.Add(new Line
            {
                X1 = hx - (bladeDirX * halfBlade),
                Y1 = hy - (bladeDirY * halfBlade),
                X2 = hx + (bladeDirX * halfBlade),
                Y2 = hy + (bladeDirY * halfBlade),
                Stroke = pal.TextPrimary,
                StrokeThickness = 1.5,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                IsHitTestVisible = false
            });

            var node = new Ellipse
            {
                Width = r * 2.0,
                Height = r * 2.0,
                Fill = starterFill,
                Stroke = pal.TextPrimary,
                StrokeThickness = 0.8,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(node, pt.X - r);
            Canvas.SetTop(node, pt.Y - r);
            canvas.Children.Add(node);
        }

        // Top-right prevailing wind badge
        var windBadge = new Border
        {
            Background = pal.BgPanel,
            BorderBrush = pal.BorderMajor,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 2, 6, 2),
            Child = new TextBlock
            {
                Text = $"PREVAILING {preset.SiteModifiers.PrevailingWindDeg:F0}° • {preset.EnvironmentProfile.MeanWindSpeedMps:F1} m/s",
                FontFamily = ConsolasFont,
                FontSize = 9.5,
                FontWeight = FontWeights.Bold,
                Foreground = pal.TextSecondary
            }
        };
        windBadge.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(windBadge, Math.Max(6, w - windBadge.DesiredSize.Width - 8));
        Canvas.SetTop(windBadge, 6);
        canvas.Children.Add(windBadge);

        // Bottom-left buildout legend badge
        var legendBadge = new Border
        {
            Background = pal.BgPanel,
            BorderBrush = pal.BorderMajor,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 2, 6, 2),
            Child = new TextBlock
            {
                Text = $"{starterPads.Count} Starter  •  {expansionPads.Count} Expansion Pads  ({preset.MaxPads} Max)",
                FontFamily = ConsolasFont,
                FontSize = 9.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = pal.TextSecondary
            }
        };
        legendBadge.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(legendBadge, 8);
        Canvas.SetTop(legendBadge, Math.Max(6, h - legendBadge.DesiredSize.Height - 6));
        canvas.Children.Add(legendBadge);
    }

    private static DoubleCollection CreateFrozenDash(double on, double off)
    {
        var d = new DoubleCollection { on, off };
        d.Freeze();
        return d;
    }
}
