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

        // State-colored wind plot: gap (no fill) below cut-in, neutral slate in operating band, red at/above cut-out.
        var nomC = NominalBrush.Color;
        var critC = CrimsonBrush.Color;
        var mutC = MutedRefBrush.Color;
        var nomFill = ScadaThemePalette.Freeze(72, nomC.R, nomC.G, nomC.B);
        var critFill = ScadaThemePalette.Freeze(96, critC.R, critC.G, critC.B);
        var gapStroke = ScadaThemePalette.Freeze(150, mutC.R, mutC.G, mutC.B);
        DrawSegmentedWindSeries(
            canvas,
            pts,
            padL, padT, plotW, plotH, maxY,
            cutInMps, cutOutMps,
            nomFill, NominalBrush,
            critFill, CrimsonBrush,
            gapStroke,
            normalThickness: 2.0,
            cutOutThickness: 2.2,
            gapThickness: 1.1);

        // Vertical Day 1 handover marker when pre-commissioning wind study transitions into live ticks.
        if (pts[0].Tick < 0 && pts[^1].Tick >= 0)
        {
            int day1Idx = -1;
            for (int i = 0; i < pts.Count; i++)
            {
                if (pts[i].Tick >= 0)
                {
                    day1Idx = i;
                    break;
                }
            }
            if (day1Idx > 0 && day1Idx < pts.Count - 1)
            {
                double x = padL + ((double)day1Idx / Math.Max(1, pts.Count - 1)) * plotW;
                canvas.Children.Add(new Line
                {
                    X1 = x,
                    Y1 = padT,
                    X2 = x,
                    Y2 = padT + plotH,
                    Stroke = MutedRefBrush,
                    StrokeThickness = 1.0,
                    StrokeDashArray = ScadaThemePalette.FreezeDash(3, 3),
                    IsHitTestVisible = false
                });
                var d1Label = new TextBlock
                {
                    Text = "Day 1",
                    FontFamily = ConsolasFont,
                    FontSize = 9.0,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = MutedRefBrush,
                    IsHitTestVisible = false
                };
                d1Label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                double lx = Math.Clamp(x - (d1Label.DesiredSize.Width * 0.5), padL, Math.Max(padL, padL + plotW - d1Label.DesiredSize.Width));
                Canvas.SetLeft(d1Label, lx);
                Canvas.SetTop(d1Label, padT + 1);
                canvas.Children.Add(d1Label);
            }
        }

        DrawTimeAxisLabels(canvas, pts, padL, padT + plotH + 4, plotW);
    }

    /// <summary>
    /// Renders a wind-speed series using frozen StreamGeometries split cleanly at cut-in and cut-out thresholds:
    /// below cut-in = unfilled gap with faint trace; operating = neutral fill + stroke; cut-out = red fill + stroke.
    /// Shared by PlantDashboardChartRenderer and SiteWakeMapRenderer's translucent wind sparkline overlay.
    /// </summary>
    public static void DrawSegmentedWindSeries(
        Canvas canvas,
        IReadOnlyList<HistorianSample> pts,
        double padL,
        double padT,
        double plotW,
        double plotH,
        double maxY,
        double cutInMps,
        double cutOutMps,
        Brush operatingFill,
        Brush operatingStroke,
        Brush cutOutFill,
        Brush cutOutStroke,
        Brush gapStroke,
        double normalThickness,
        double cutOutThickness,
        double gapThickness)
    {
        if (pts.Count < 2 || maxY <= 0.01) return;

        double baseY = padT + plotH;
        double MapX(double idx) => padL + (idx / Math.Max(1, pts.Count - 1)) * plotW;
        double MapY(double wind) => padT + ((maxY - Math.Clamp(wind, 0.0, maxY)) / maxY) * plotH;

        var gapLine = new StreamGeometry();
        var opFill = new StreamGeometry();
        var opLine = new StreamGeometry();
        var coFill = new StreamGeometry();
        var coLine = new StreamGeometry();

        using var gapCtx = gapLine.Open();
        using var opFillCtx = opFill.Open();
        using var opLineCtx = opLine.Open();
        using var coFillCtx = coFill.Open();
        using var coLineCtx = coLine.Open();

        static int Classify(double v, double cutIn, double cutOut) =>
            v < cutIn ? 0 : (v >= cutOut ? 2 : 1);

        void EmitSegment(int regime, double x0, double y0, double x1, double y1)
        {
            if (regime == 0)
            {
                gapCtx.BeginFigure(new Point(x0, y0), isFilled: false, isClosed: false);
                gapCtx.LineTo(new Point(x1, y1), isStroked: true, isSmoothJoin: false);
            }
            else if (regime == 1)
            {
                opFillCtx.BeginFigure(new Point(x0, baseY), isFilled: true, isClosed: true);
                opFillCtx.LineTo(new Point(x0, y0), isStroked: false, isSmoothJoin: false);
                opFillCtx.LineTo(new Point(x1, y1), isStroked: false, isSmoothJoin: false);
                opFillCtx.LineTo(new Point(x1, baseY), isStroked: false, isSmoothJoin: false);

                opLineCtx.BeginFigure(new Point(x0, y0), isFilled: false, isClosed: false);
                opLineCtx.LineTo(new Point(x1, y1), isStroked: true, isSmoothJoin: false);
            }
            else
            {
                coFillCtx.BeginFigure(new Point(x0, baseY), isFilled: true, isClosed: true);
                coFillCtx.LineTo(new Point(x0, y0), isStroked: false, isSmoothJoin: false);
                coFillCtx.LineTo(new Point(x1, y1), isStroked: false, isSmoothJoin: false);
                coFillCtx.LineTo(new Point(x1, baseY), isStroked: false, isSmoothJoin: false);

                coLineCtx.BeginFigure(new Point(x0, y0), isFilled: false, isClosed: false);
                coLineCtx.LineTo(new Point(x1, y1), isStroked: true, isSmoothJoin: false);
            }
        }

        Span<double> ts = stackalloc double[4];
        for (int i = 0; i < pts.Count - 1; i++)
        {
            double v0 = Math.Max(0.0, pts[i].FreeStreamWindSpeedMps);
            double v1 = Math.Max(0.0, pts[i + 1].FreeStreamWindSpeedMps);
            double x0 = MapX(i);
            double x1 = MapX(i + 1);

            double dv = v1 - v0;
            // Collect exact fractional split points at cutIn and cutOut crossings.
            int count = 0;
            ts[count++] = 0.0;
            if (Math.Abs(dv) > 1e-6)
            {
                double tIn = (cutInMps - v0) / dv;
                if (tIn > 0.001 && tIn < 0.999) ts[count++] = tIn;
                double tOut = (cutOutMps - v0) / dv;
                if (tOut > 0.001 && tOut < 0.999) ts[count++] = tOut;
            }
            ts[count++] = 1.0;

            // Sort tiny span (at most 4 elements).
            for (int a = 0; a < count - 1; a++)
            {
                for (int b = a + 1; b < count; b++)
                {
                    if (ts[b] < ts[a]) (ts[a], ts[b]) = (ts[b], ts[a]);
                }
            }

            for (int s = 0; s < count - 1; s++)
            {
                double ta = ts[s];
                double tb = ts[s + 1];
                double va = v0 + (dv * ta);
                double vb = v0 + (dv * tb);
                double vMid = 0.5 * (va + vb);
                int regime = Classify(vMid, cutInMps, cutOutMps);
                EmitSegment(regime, x0 + ((x1 - x0) * ta), MapY(va), x0 + ((x1 - x0) * tb), MapY(vb));
            }
        }

        gapLine.Freeze();
        opFill.Freeze();
        opLine.Freeze();
        coFill.Freeze();
        coLine.Freeze();

        canvas.Children.Add(new Path { Data = opFill, Fill = operatingFill, IsHitTestVisible = false });
        canvas.Children.Add(new Path { Data = coFill, Fill = cutOutFill, IsHitTestVisible = false });
        canvas.Children.Add(new Path { Data = gapLine, Stroke = gapStroke, StrokeThickness = gapThickness, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, IsHitTestVisible = false });
        canvas.Children.Add(new Path { Data = opLine, Stroke = operatingStroke, StrokeThickness = normalThickness, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, IsHitTestVisible = false });
        canvas.Children.Add(new Path { Data = coLine, Stroke = cutOutStroke, StrokeThickness = cutOutThickness, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, IsHitTestVisible = false });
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
        var bgC = ScadaThemeManager.CurrentPalette.BgWell.Color;
        var pillBg = ScadaThemePalette.Freeze(216, bgC.R, bgC.G, bgC.B);
        var txt = new Border
        {
            Background = pillBg,
            Padding = new Thickness(3, 0, 3, 0),
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                Text = label,
                FontFamily = ConsolasFont,
                FontSize = 9.5,
                Foreground = brush
            }
        };
        Canvas.SetLeft(txt, padL + 4);
        Canvas.SetTop(txt, Math.Max(2, y - 14));
        Panel.SetZIndex(txt, 10);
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
            string label;
            if (tick < 0)
            {
                long absMin = Math.Abs(tick);
                label = absMin >= 1440
                    ? $"Study -{(int)Math.Ceiling(absMin / 1440.0)}d"
                    : $"Study -{Math.Max(1, (int)Math.Round(absMin / 60.0))}h";
            }
            else
            {
                int day = (int)(tick / 1440) + 1;
                int min = (int)(tick % 1440);
                label = $"D{day} {min / 60:00}:{min % 60:00}";
            }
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
