using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.Theme;

namespace WindPark.UI.Rendering;

/// <summary>
/// Vector SCADA chart renderer for the unified 4-tab Plant Dashboards window:
/// Generation &amp; Fleet, Grid Demand &amp; BESS, Market &amp; Prices, and Financials &amp; P&amp;L (BL-068).
/// </summary>
public static class PlantDashboardChartRenderer
{
    private static SolidColorBrush GridLineBrush => ScadaThemeManager.CurrentPalette.BorderGrid;
    private static SolidColorBrush AxisTextBrush => ScadaThemeManager.CurrentPalette.TextMuted;
    private static SolidColorBrush NominalBrush => ScadaThemeManager.CurrentPalette.NominalBar;
    private static SolidColorBrush SkyBlueBrush => ScadaThemeManager.CurrentPalette.AccentInfo;
    private static SolidColorBrush AmberBrush => ScadaThemeManager.CurrentPalette.AccentWarn;
    private static SolidColorBrush CrimsonBrush => ScadaThemeManager.CurrentPalette.AccentCrit;
    private static SolidColorBrush MutedRefBrush => ScadaThemeManager.CurrentPalette.TextMuted;
    private static readonly FontFamily ConsolasFont = new("Consolas");

    public static void RenderGenerationChart(
        Canvas canvas,
        IReadOnlyList<HistorianSample> samples,
        double ratedCapacityMw,
        double effectivePoiCapMw)
    {
        double w = canvas.ActualWidth;
        double h = canvas.ActualHeight;
        if (w < 120 || h < 80) return;

        canvas.Children.Clear();
        canvas.SnapsToDevicePixels = true;

        var pts = EnsureTwoPoints(samples);
        double maxData = pts.Max(static s => Math.Max(s.TotalGenerationMw + s.CurtailedMw, s.PoiExportMw));
        double maxY = Math.Max(10.0, Math.Max(ratedCapacityMw, maxData) * 1.12);

        const double padL = 48.0, padR = 18.0, padT = 12.0, padB = 22.0;
        double plotW = Math.Max(40.0, w - padL - padR);
        double plotH = Math.Max(30.0, h - padT - padB);

        DrawHorizontalGrid(canvas, padL, padT, plotW, plotH, 0.0, maxY, v => $"{v:F0} MW");

        // Rated capacity dashed line
        if (ratedCapacityMw > 0.1)
        {
            double ry = padT + ((maxY - ratedCapacityMw) / maxY) * plotH;
            DrawDashedRefLine(canvas, padL, plotW, ry, MutedRefBrush, $"Rated {ratedCapacityMw:F1} MW");
        }

        // Active curtailment cap dashed line (when below rated)
        if (effectivePoiCapMw > 0.1 && effectivePoiCapMw < ratedCapacityMw - 0.5)
        {
            double cy = padT + ((maxY - effectivePoiCapMw) / maxY) * plotH;
            DrawDashedRefLine(canvas, padL, plotW, cy, AmberBrush, $"POI Cap {effectivePoiCapMw:F1} MW");
        }

        // Potential (Gen + Curtailed) subtle amber overlay when curtailment occurred
        var nomC = NominalBrush.Color;
        var ambC = AmberBrush.Color;
        if (pts.Any(static s => s.CurtailedMw > 0.2))
        {
            DrawAreaSeries(canvas, pts.Select(static s => s.TotalGenerationMw + s.CurtailedMw).ToList(),
                padL, padT, plotW, plotH, 0.0, maxY, AmberBrush, Color.FromArgb(55, ambC.R, ambC.G, ambC.B), dashed: true);
        }

        // Actual Generation solid calm nominal area/line
        DrawAreaSeries(canvas, pts.Select(static s => s.TotalGenerationMw).ToList(),
            padL, padT, plotW, plotH, 0.0, maxY, NominalBrush, Color.FromArgb(72, nomC.R, nomC.G, nomC.B), dashed: false);

        DrawTimeAxisLabels(canvas, pts, padL, padT + plotH + 4, plotW);
    }

    public static void RenderWindHistorianChart(
        Canvas canvas,
        IReadOnlyList<HistorianSample> samples,
        double cutInMps,
        double ratedMps,
        double cutOutMps)
    {
        double w = canvas.ActualWidth;
        double h = canvas.ActualHeight;
        if (w < 120 || h < 80) return;

        canvas.Children.Clear();
        canvas.SnapsToDevicePixels = true;

        var pts = EnsureTwoPoints(samples);
        double maxData = pts.Max(static s => s.FreeStreamWindSpeedMps);
        double maxY = Math.Max(15.0, Math.Max(cutOutMps * 1.12, maxData * 1.15));

        const double padL = 48.0, padR = 18.0, padT = 12.0, padB = 22.0;
        double plotW = Math.Max(40.0, w - padL - padR);
        double plotH = Math.Max(30.0, h - padT - padB);

        DrawHorizontalGrid(canvas, padL, padT, plotW, plotH, 0.0, maxY, v => $"{v:F0} m/s");

        if (cutInMps > 0.1 && cutInMps < maxY)
        {
            double y = padT + ((maxY - cutInMps) / maxY) * plotH;
            DrawDashedRefLine(canvas, padL, plotW, y, MutedRefBrush, $"Cut-In {cutInMps:F1} m/s");
        }
        if (ratedMps > 0.1 && ratedMps < maxY)
        {
            double y = padT + ((maxY - ratedMps) / maxY) * plotH;
            DrawDashedRefLine(canvas, padL, plotW, y, SkyBlueBrush, $"Rated {ratedMps:F1} m/s");
        }
        if (cutOutMps > 0.1 && cutOutMps < maxY)
        {
            double y = padT + ((maxY - cutOutMps) / maxY) * plotH;
            DrawDashedRefLine(canvas, padL, plotW, y, CrimsonBrush, $"Cut-Out {cutOutMps:F1} m/s");
        }

        var nomC = NominalBrush.Color;
        DrawAreaSeries(canvas, pts.Select(static s => s.FreeStreamWindSpeedMps).ToList(),
            padL, padT, plotW, plotH, 0.0, maxY, NominalBrush, Color.FromArgb(68, nomC.R, nomC.G, nomC.B), dashed: false);

        DrawTimeAxisLabels(canvas, pts, padL, padT + plotH + 4, plotW);
    }

    public static void RenderDemandAndBessChart(
        Canvas canvas,
        IReadOnlyList<HistorianSample> samples,
        double ratedCapacityMw)
    {
        double w = canvas.ActualWidth;
        double h = canvas.ActualHeight;
        if (w < 120 || h < 80) return;

        canvas.Children.Clear();
        canvas.SnapsToDevicePixels = true;

        var pts = EnsureTwoPoints(samples);
        double maxData = pts.Max(static s => Math.Max(Math.Max(s.TotalGenerationMw + s.BessPowerMw, s.GridDemandMw), s.PoiExportMw));
        double maxY = Math.Max(10.0, Math.Max(ratedCapacityMw * 0.6, maxData) * 1.15);

        const double padL = 48.0, padR = 18.0, padT = 12.0, padB = 22.0;
        double plotW = Math.Max(40.0, w - padL - padR);
        double plotH = Math.Max(30.0, h - padT - padB);

        DrawHorizontalGrid(canvas, padL, padT, plotW, plotH, 0.0, maxY, v => $"{v:F0} MW");

        // Effective Plant Supply (Wind + BESS net) in solid calm nominal
        var nomC = NominalBrush.Color;
        var supplySeries = pts.Select(static s => Math.Max(0.0, s.TotalGenerationMw + s.BessPowerMw)).ToList();
        DrawAreaSeries(canvas, supplySeries, padL, padT, plotW, plotH, 0.0, maxY, NominalBrush, Color.FromArgb(64, nomC.R, nomC.G, nomC.B), dashed: false);

        // Utility Grid Demand in crisp dashed Sky Blue
        var demandSeries = pts.Select(static s => s.GridDemandMw).ToList();
        DrawAreaSeries(canvas, demandSeries, padL, padT, plotW, plotH, 0.0, maxY, SkyBlueBrush, Color.FromArgb(0, 56, 189, 248), dashed: true);

        DrawTimeAxisLabels(canvas, pts, padL, padT + plotH + 4, plotW);
    }

    public static void RenderMarketPriceChart(
        Canvas canvas,
        IReadOnlyList<HistorianSample> samples,
        double ppaPriceUsdPerMwh)
    {
        var pts = EnsureTwoPoints(samples);
        var prices = pts.Select(static s => s.SpotPriceUsdPerMwh).ToList();
        double latest = prices[^1];
        Color posColor = latest >= 85.0
            ? AmberBrush.Color
            : NominalBrush.Color;

        PlantOverviewVisualRenderer.RenderSplitPriceChart(
            canvas,
            prices,
            posColor,
            referencePrice: ppaPriceUsdPerMwh > 0.1 ? ppaPriceUsdPerMwh : null,
            referenceLabel: ppaPriceUsdPerMwh > 0.1 ? $"PPA ${ppaPriceUsdPerMwh:F0}/MWh" : null,
            compactMode: false);

        double w = canvas.ActualWidth;
        double h = canvas.ActualHeight;
        if (w >= 120 && h >= 80)
        {
            DrawTimeAxisLabels(canvas, pts, 46.0, h - 18.0, Math.Max(40.0, w - 64.0));
        }
    }

    public static void RenderFinancialsBarChart(
        Canvas canvas,
        IReadOnlyList<DailyFinancialSummary> ledgerDays,
        int maxDays)
    {
        double w = canvas.ActualWidth;
        double h = canvas.ActualHeight;
        if (w < 120 || h < 80) return;

        canvas.Children.Clear();
        canvas.SnapsToDevicePixels = true;

        var days = ledgerDays
            .OrderBy(static d => d.DayNumber)
            .TakeLast(Math.Max(1, maxDays))
            .ToList();

        if (days.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = "Daily financial settlement bars will appear as plant operations progress.",
                FontFamily = ConsolasFont,
                FontSize = 11.5,
                Foreground = AxisTextBrush
            };
            Canvas.SetLeft(empty, 18);
            Canvas.SetTop(empty, h * 0.42);
            canvas.Children.Add(empty);
            return;
        }

        const double padL = 56.0, padR = 18.0, padT = 14.0, padB = 24.0;
        double plotW = Math.Max(60.0, w - padL - padR);
        double plotH = Math.Max(36.0, h - padT - padB);

        double maxUsd = Math.Max(1000.0, days.Max(static d => Math.Max(Math.Abs(d.RevenueUsd), d.BaseAndPayrollOpexUsd + d.MaintenanceSpendUsd + d.PenaltiesUsd)) * 1.15);
        DrawHorizontalGrid(canvas, padL, padT, plotW, plotH, 0.0, maxUsd, FormatCompactUsd);

        double slotW = plotW / days.Count;
        double barW = Math.Clamp((slotW - 10.0) * 0.44, 5.0, 22.0);
        int labelStride = Math.Max(1, (int)Math.Ceiling(days.Count / 10.0));

        for (int i = 0; i < days.Count; i++)
        {
            var d = days[i];
            double cx = padL + (i * slotW) + (slotW * 0.5);

            double revVal = Math.Max(0.0, d.RevenueUsd);
            double costVal = Math.Max(0.0, d.BaseAndPayrollOpexUsd + d.MaintenanceSpendUsd + d.PenaltiesUsd);

            double revH = (revVal / maxUsd) * plotH;
            double costH = (costVal / maxUsd) * plotH;

            if (revH > 0.5)
            {
                var rBar = new Rectangle
                {
                    Width = barW,
                    Height = revH,
                    RadiusX = 0,
                    RadiusY = 0,
                    Fill = d.RevenueUsd < 0 ? CrimsonBrush : NominalBrush,
                    Opacity = 0.88
                };
                Canvas.SetLeft(rBar, Math.Round(cx - barW - 1.5));
                Canvas.SetTop(rBar, Math.Round(padT + plotH - revH));
                canvas.Children.Add(rBar);
            }

            if (costH > 0.5)
            {
                var cBar = new Rectangle
                {
                    Width = barW,
                    Height = costH,
                    RadiusX = 0,
                    RadiusY = 0,
                    Fill = AmberBrush,
                    Opacity = 0.85
                };
                Canvas.SetLeft(cBar, Math.Round(cx + 1.5));
                Canvas.SetTop(cBar, Math.Round(padT + plotH - costH));
                canvas.Children.Add(cBar);
            }

            if (i % labelStride == 0 || i == days.Count - 1)
            {
                var lbl = new TextBlock
                {
                    Text = $"D{d.DayNumber}",
                    FontFamily = ConsolasFont,
                    FontSize = 9.5,
                    Foreground = AxisTextBrush
                };
                lbl.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Canvas.SetLeft(lbl, Math.Round(cx - (lbl.DesiredSize.Width * 0.5)));
                Canvas.SetTop(lbl, padT + plotH + 5);
                canvas.Children.Add(lbl);
            }
        }
    }

    private static IReadOnlyList<HistorianSample> EnsureTwoPoints(IReadOnlyList<HistorianSample> samples)
    {
        if (samples.Count >= 2) return samples;
        if (samples.Count == 1) return new[] { samples[0], samples[0] };
        var zero = new HistorianSample(0, 0, 0, 0, 0);
        return new[] { zero, zero };
    }

    private static void DrawHorizontalGrid(
        Canvas canvas,
        double padL,
        double padT,
        double plotW,
        double plotH,
        double minY,
        double maxY,
        Func<double, string> formatter)
    {
        double span = Math.Max(0.01, maxY - minY);
        foreach (double frac in new[] { 0.0, 0.25, 0.5, 0.75, 1.0 })
        {
            double gy = Math.Round(padT + (plotH * frac)) + 0.5;
            canvas.Children.Add(new Line
            {
                X1 = padL,
                Y1 = gy,
                X2 = padL + plotW,
                Y2 = gy,
                Stroke = GridLineBrush,
                StrokeThickness = 1.0
            });

            double val = maxY - (span * frac);
            var lbl = new TextBlock
            {
                Text = formatter(val),
                FontFamily = ConsolasFont,
                FontSize = 9.5,
                Foreground = AxisTextBrush
            };
            Canvas.SetLeft(lbl, 4);
            Canvas.SetTop(lbl, gy - 6.5);
            canvas.Children.Add(lbl);
        }
    }

    private static void DrawDashedRefLine(Canvas canvas, double padL, double plotW, double y, Brush brush, string label)
    {
        canvas.Children.Add(new Line
        {
            X1 = padL,
            Y1 = y,
            X2 = padL + plotW,
            Y2 = y,
            Stroke = brush,
            StrokeThickness = 1.1,
            StrokeDashArray = new DoubleCollection { 4, 3 }
        });
        var txt = new TextBlock
        {
            Text = label,
            FontFamily = ConsolasFont,
            FontSize = 9.5,
            Foreground = brush
        };
        Canvas.SetLeft(txt, padL + 6);
        Canvas.SetTop(txt, Math.Max(2, y - 13));
        canvas.Children.Add(txt);
    }

    private static void DrawAreaSeries(
        Canvas canvas,
        IReadOnlyList<double> values,
        double padL,
        double padT,
        double plotW,
        double plotH,
        double minY,
        double maxY,
        Brush strokeBrush,
        Color fillTopColor,
        bool dashed)
    {
        double span = Math.Max(0.01, maxY - minY);
        var linePoints = new PointCollection(values.Count);
        var areaPoints = new PointCollection(values.Count + 2);
        double baseY = padT + plotH;

        for (int i = 0; i < values.Count; i++)
        {
            double x = padL + ((double)i / Math.Max(1, values.Count - 1)) * plotW;
            double y = padT + ((maxY - Math.Clamp(values[i], minY, maxY)) / span) * plotH;
            if (i == 0) areaPoints.Add(new Point(x, baseY));
            linePoints.Add(new Point(x, y));
            areaPoints.Add(new Point(x, y));
            if (i == values.Count - 1) areaPoints.Add(new Point(x, baseY));
        }

        if (fillTopColor.A > 0)
        {
            var grad = new LinearGradientBrush(
                fillTopColor,
                Color.FromArgb(4, fillTopColor.R, fillTopColor.G, fillTopColor.B),
                new Point(0, 0),
                new Point(0, 1));
            grad.Freeze();
            canvas.Children.Add(new Polygon
            {
                Points = areaPoints,
                Fill = grad,
                IsHitTestVisible = false
            });
        }

        var poly = new Polyline
        {
            Points = linePoints,
            Stroke = strokeBrush,
            StrokeThickness = dashed ? 1.8 : 2.2,
            StrokeLineJoin = PenLineJoin.Round,
            IsHitTestVisible = false
        };
        if (dashed)
        {
            poly.StrokeDashArray = new DoubleCollection { 5, 3 };
        }
        canvas.Children.Add(poly);
    }

    private static void DrawTimeAxisLabels(
        Canvas canvas,
        IReadOnlyList<HistorianSample> pts,
        double padL,
        double topY,
        double plotW)
    {
        if (pts.Count < 2) return;
        int[] indices = { 0, pts.Count / 2, pts.Count - 1 };
        foreach (int idx in indices.Distinct())
        {
            long tick = pts[idx].Tick;
            int day = (int)(tick / 1440) + 1;
            int min = (int)(tick % 1440);
            string label = $"D{day} {min / 60:00}:{min % 60:00}";
            var tb = new TextBlock
            {
                Text = label,
                FontFamily = ConsolasFont,
                FontSize = 9.5,
                Foreground = AxisTextBrush
            };
            tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double x = padL + ((double)idx / Math.Max(1, pts.Count - 1)) * plotW;
            double clampedX = Math.Clamp(x - (tb.DesiredSize.Width * 0.5), padL, Math.Max(padL, padL + plotW - tb.DesiredSize.Width));
            Canvas.SetLeft(tb, Math.Round(clampedX));
            Canvas.SetTop(tb, topY);
            canvas.Children.Add(tb);
        }
    }

    private static string FormatCompactUsd(double usd)
    {
        double abs = Math.Abs(usd);
        string sign = usd < 0 ? "-" : string.Empty;
        if (abs >= 1_000_000) return $"{sign}${abs / 1_000_000.0:F1}M";
        if (abs >= 1_000) return $"{sign}${abs / 1_000.0:F0}k";
        return $"{sign}${abs:F0}";
    }

    private static SolidColorBrush Freeze(Color c) => Theme.ScadaThemePalette.Freeze(c);
}
