using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.Audio;
using WindPark.UI.Theme;

namespace WindPark.UI.Rendering;

/// <summary>
/// Vector SCADA chart renderer for the 24-Hour Grid Market, Demand, Wholesale Spot Price,
/// POI maxExportMW Ceiling, Wind Availability &amp; Projected BESS SoC dashboard (BL-049).
/// </summary>
public sealed class GridForecastChartRenderer
{
    private sealed record ForecastPalette(
        Brush GridLineBrush,
        Brush ZeroPriceLineBrush,
        Brush NegPriceBandBrush,
        Brush MaintBandBrush,
        Brush DemandBrush,
        Brush WindBrush,
        Brush MaxExportBrush,
        Brush PriceBrush,
        Brush NegPriceDotBrush,
        Brush SocLineBrush,
        Brush SocFillBrush,
        Brush MutedTextBrush,
        Brush BrightTextBrush,
        Brush DividerBrush);

    private static readonly ForecastPalette DarkPalette = new(
        GridLineBrush: Freeze(Color.FromArgb(42, 148, 163, 184)),
        ZeroPriceLineBrush: Freeze(Color.FromArgb(145, 229, 89, 96)),
        NegPriceBandBrush: Freeze(Color.FromArgb(36, 207, 52, 60)),
        MaintBandBrush: Freeze(Color.FromArgb(30, 78, 173, 115)),
        DemandBrush: Freeze(Color.FromRgb(88, 164, 214)),
        WindBrush: Freeze(Color.FromRgb(78, 173, 115)),
        MaxExportBrush: Freeze(Color.FromRgb(224, 154, 43)),
        PriceBrush: Freeze(Color.FromRgb(192, 132, 252)),
        NegPriceDotBrush: Freeze(Color.FromRgb(229, 89, 96)),
        SocLineBrush: Freeze(Color.FromRgb(78, 173, 115)),
        SocFillBrush: Freeze(Color.FromArgb(44, 78, 173, 115)),
        MutedTextBrush: Freeze(Color.FromRgb(148, 161, 174)),
        BrightTextBrush: Freeze(Color.FromRgb(213, 220, 227)),
        DividerBrush: Freeze(Color.FromRgb(65, 75, 86)));

    private static readonly ForecastPalette LightPalette = new(
        GridLineBrush: Freeze(Color.FromRgb(197, 206, 215)),
        ZeroPriceLineBrush: Freeze(Color.FromArgb(180, 201, 36, 45)),
        NegPriceBandBrush: Freeze(Color.FromArgb(32, 201, 36, 45)),
        MaintBandBrush: Freeze(Color.FromArgb(26, 30, 107, 62)),
        DemandBrush: Freeze(Color.FromRgb(24, 90, 135)),
        WindBrush: Freeze(Color.FromRgb(30, 107, 62)),
        MaxExportBrush: Freeze(Color.FromRgb(180, 83, 9)),
        PriceBrush: Freeze(Color.FromRgb(109, 40, 217)),
        NegPriceDotBrush: Freeze(Color.FromRgb(166, 27, 34)),
        SocLineBrush: Freeze(Color.FromRgb(30, 107, 62)),
        SocFillBrush: Freeze(Color.FromArgb(38, 30, 107, 62)),
        MutedTextBrush: Freeze(Color.FromRgb(71, 83, 94)),
        BrightTextBrush: Freeze(Color.FromRgb(21, 26, 31)),
        DividerBrush: Freeze(Color.FromRgb(133, 145, 158)));

    private static readonly ForecastPalette WarmPalette = new(
        GridLineBrush: Freeze(Color.FromRgb(207, 202, 193)),
        ZeroPriceLineBrush: Freeze(Color.FromArgb(180, 186, 50, 56)),
        NegPriceBandBrush: Freeze(Color.FromArgb(32, 186, 50, 56)),
        MaintBandBrush: Freeze(Color.FromArgb(26, 61, 107, 79)),
        DemandBrush: Freeze(Color.FromRgb(44, 94, 128)),
        WindBrush: Freeze(Color.FromRgb(61, 107, 79)),
        MaxExportBrush: Freeze(Color.FromRgb(138, 81, 0)),
        PriceBrush: Freeze(Color.FromRgb(126, 34, 206)),
        NegPriceDotBrush: Freeze(Color.FromRgb(150, 30, 36)),
        SocLineBrush: Freeze(Color.FromRgb(61, 107, 79)),
        SocFillBrush: Freeze(Color.FromArgb(36, 61, 107, 79)),
        MutedTextBrush: Freeze(Color.FromRgb(79, 75, 69)),
        BrightTextBrush: Freeze(Color.FromRgb(31, 29, 26)),
        DividerBrush: Freeze(Color.FromRgb(139, 134, 126)));

    private static ForecastPalette Active => ScadaThemeManager.CurrentMode switch
    {
        UiThemeMode.WinCcLight => LightPalette,
        UiThemeMode.Warm => WarmPalette,
        _ => DarkPalette
    };
    private static Brush GridLineBrush => Active.GridLineBrush;
    private static Brush ZeroPriceLineBrush => Active.ZeroPriceLineBrush;
    private static Brush NegPriceBandBrush => Active.NegPriceBandBrush;
    private static Brush MaintBandBrush => Active.MaintBandBrush;
    private static Brush DemandBrush => Active.DemandBrush;
    private static Brush WindBrush => Active.WindBrush;
    private static Brush MaxExportBrush => Active.MaxExportBrush;
    private static Brush PriceBrush => Active.PriceBrush;
    private static Brush NegPriceDotBrush => Active.NegPriceDotBrush;
    private static Brush SocLineBrush => Active.SocLineBrush;
    private static Brush SocFillBrush => Active.SocFillBrush;
    private static Brush MutedTextBrush => Active.MutedTextBrush;
    private static Brush BrightTextBrush => Active.BrightTextBrush;
    private static Brush DividerBrush => Active.DividerBrush;

    public void Render(Canvas canvas, ScadaSnapshot snapshot)
    {
        double w = canvas.ActualWidth;
        double h = canvas.ActualHeight;
        if (w < 120 || h < 100) return;

        canvas.Children.Clear();

        var plant = snapshot.PlantBessGrid;
        var slots = plant.SafeForecast24h;
        if (slots.Count < 2)
        {
            var empty = new TextBlock
            {
                Text = "Waiting for 24-hour regional grid market forecast telemetry...",
                Foreground = MutedTextBrush,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11.5
            };
            Canvas.SetLeft(empty, 14);
            Canvas.SetTop(empty, 14);
            canvas.Children.Add(empty);
            return;
        }

        double padLeft = 44.0;
        double padRight = 50.0;
        double padTop = 10.0;
        double padBottom = 20.0;
        double plotW = Math.Max(40.0, w - padLeft - padRight);
        double usableH = Math.Max(60.0, h - padTop - padBottom);
        double mainH = usableH * 0.72;
        double gapH = 10.0;
        double socTop = padTop + mainH + gapH;
        double socH = Math.Max(22.0, usableH - mainH - gapH);

        double maxMw = Math.Max(
            10.0,
            slots.Max(s => Math.Max(s.ForecastDemandMw, Math.Max(s.ForecastWindAvailableMw, Math.Min(s.ForecastMaxExportMw, Math.Max(s.ForecastDemandMw, s.ForecastWindAvailableMw) * 1.25)))) * 1.15);
        double minPrice = Math.Min(0.0, slots.Min(s => s.ForecastSpotPriceUsdPerMwh) - 8.0);
        double maxPrice = Math.Max(60.0, slots.Max(s => s.ForecastSpotPriceUsdPerMwh) + 12.0);
        double priceSpan = Math.Max(10.0, maxPrice - minPrice);

        double XAt(int i) => padLeft + (plotW * i / Math.Max(1, slots.Count - 1));
        double YMw(double mw) => padTop + mainH - (Math.Clamp(mw / maxMw, 0.0, 1.0) * mainH);
        double YPrice(double usd) => padTop + mainH - (Math.Clamp((usd - minPrice) / priceSpan, 0.0, 1.0) * mainH);
        double YSoc(double socPct) => socTop + socH - (Math.Clamp(socPct / 100.0, 0.0, 1.0) * socH);

        double colW = plotW / Math.Max(1, slots.Count - 1);

        // 1. Shaded background bands for negative-price hours and optimal off-peak maintenance windows.
        for (int i = 0; i < slots.Count; i++)
        {
            var s = slots[i];
            double cx = XAt(i);
            double left = Math.Max(padLeft, cx - (colW * 0.5));
            double right = Math.Min(padLeft + plotW, cx + (colW * 0.5));
            double bw = Math.Max(1.0, right - left);

            if (s.ForecastSpotPriceUsdPerMwh < 0.0)
            {
                var negRect = new Rectangle { Width = bw, Height = mainH, Fill = NegPriceBandBrush, IsHitTestVisible = false };
                Canvas.SetLeft(negRect, left);
                Canvas.SetTop(negRect, padTop);
                canvas.Children.Add(negRect);
            }
            else if (s.IsGoodMaintenanceWindow)
            {
                var maintRect = new Rectangle { Width = bw, Height = mainH, Fill = MaintBandBrush, IsHitTestVisible = false };
                Canvas.SetLeft(maintRect, left);
                Canvas.SetTop(maintRect, padTop);
                canvas.Children.Add(maintRect);
            }
        }

        // 2. Horizontal gridlines & left (MW) / right ($/MWh) axis labels.
        for (int g = 0; g <= 3; g++)
        {
            double frac = g / 3.0;
            double gy = padTop + (mainH * (1.0 - frac));
            canvas.Children.Add(new Line
            {
                X1 = padLeft,
                Y1 = gy,
                X2 = padLeft + plotW,
                Y2 = gy,
                Stroke = GridLineBrush,
                StrokeThickness = 1,
                IsHitTestVisible = false
            });

            double mwTick = maxMw * frac;
            var leftLbl = new TextBlock
            {
                Text = $"{mwTick:F0}MW",
                Foreground = MutedTextBrush,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 9.5
            };
            Canvas.SetLeft(leftLbl, 2);
            Canvas.SetTop(leftLbl, gy - 6);
            canvas.Children.Add(leftLbl);

            double prTick = minPrice + (priceSpan * frac);
            var rightLbl = new TextBlock
            {
                Text = $"${prTick:F0}",
                Foreground = PriceBrush,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 9.5
            };
            Canvas.SetLeft(rightLbl, padLeft + plotW + 5);
            Canvas.SetTop(rightLbl, gy - 6);
            canvas.Children.Add(rightLbl);
        }

        // $0/MWh dashed reference line when negative pricing exists in range.
        if (minPrice < 0.0 && maxPrice > 0.0)
        {
            double y0 = YPrice(0.0);
            canvas.Children.Add(new Line
            {
                X1 = padLeft,
                Y1 = y0,
                X2 = padLeft + plotW,
                Y2 = y0,
                Stroke = ZeroPriceLineBrush,
                StrokeThickness = 1,
                StrokeDashArray = [3, 3],
                IsHitTestVisible = false
            });
        }

        // 3. Plot primary polylines: Demand MW (blue), Wind Available MW (teal), maxExportMW ceiling (amber dashed), Spot Price (purple).
        var demandPts = new PointCollection();
        var windPts = new PointCollection();
        var capPts = new PointCollection();
        var pricePts = new PointCollection();
        var socPts = new PointCollection();
        var socAreaPts = new PointCollection { new Point(XAt(0), socTop + socH) };

        for (int i = 0; i < slots.Count; i++)
        {
            var s = slots[i];
            double x = XAt(i);
            demandPts.Add(new Point(x, YMw(s.ForecastDemandMw)));
            windPts.Add(new Point(x, YMw(s.ForecastWindAvailableMw)));
            capPts.Add(new Point(x, YMw(Math.Min(maxMw, s.ForecastMaxExportMw))));
            pricePts.Add(new Point(x, YPrice(s.ForecastSpotPriceUsdPerMwh)));
            double sy = YSoc(s.ProjectedBessSocPct);
            socPts.Add(new Point(x, sy));
            socAreaPts.Add(new Point(x, sy));
        }
        socAreaPts.Add(new Point(XAt(slots.Count - 1), socTop + socH));

        canvas.Children.Add(new Polyline { Points = capPts, Stroke = MaxExportBrush, StrokeThickness = 1.6, StrokeDashArray = [5, 3], IsHitTestVisible = false });
        canvas.Children.Add(new Polyline { Points = demandPts, Stroke = DemandBrush, StrokeThickness = 2.0, IsHitTestVisible = false });
        canvas.Children.Add(new Polyline { Points = windPts, Stroke = WindBrush, StrokeThickness = 2.0, IsHitTestVisible = false });
        canvas.Children.Add(new Polyline { Points = pricePts, Stroke = PriceBrush, StrokeThickness = 1.8, IsHitTestVisible = false });

        // Highlight negative-price dots and current live POI export marker at Hour 0.
        for (int i = 0; i < slots.Count; i++)
        {
            if (slots[i].ForecastSpotPriceUsdPerMwh < 0.0)
            {
                var dot = new Ellipse { Width = 5, Height = 5, Fill = NegPriceDotBrush, IsHitTestVisible = false };
                Canvas.SetLeft(dot, XAt(i) - 2.5);
                Canvas.SetTop(dot, YPrice(slots[i].ForecastSpotPriceUsdPerMwh) - 2.5);
                canvas.Children.Add(dot);
            }
        }

        double liveExportY = YMw(plant.PoiExportMw);
        var liveDot = new Ellipse { Width = 8, Height = 8, Fill = BrightTextBrush, Stroke = WindBrush, StrokeThickness = 2, IsHitTestVisible = false };
        Canvas.SetLeft(liveDot, XAt(0) - 4);
        Canvas.SetTop(liveDot, liveExportY - 4);
        canvas.Children.Add(liveDot);

        // 4. Lower BESS SoC % strip.
        canvas.Children.Add(new Line
        {
            X1 = padLeft,
            Y1 = socTop - 3,
            X2 = padLeft + plotW,
            Y2 = socTop - 3,
            Stroke = DividerBrush,
            StrokeThickness = 1,
            IsHitTestVisible = false
        });
        canvas.Children.Add(new Polygon { Points = socAreaPts, Fill = SocFillBrush, IsHitTestVisible = false });
        canvas.Children.Add(new Polyline { Points = socPts, Stroke = SocLineBrush, StrokeThickness = 1.6, IsHitTestVisible = false });

        var socLbl = new TextBlock
        {
            Text = $"SoC\n{plant.BessSocPct:F0}%",
            Foreground = SocLineBrush,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 9,
            LineHeight = 10
        };
        Canvas.SetLeft(socLbl, 4);
        Canvas.SetTop(socLbl, socTop + 1);
        canvas.Children.Add(socLbl);

        // 5. X-axis local hour labels every 4 hours.
        for (int i = 0; i < slots.Count; i += 4)
        {
            double x = XAt(i);
            string label = i == 0
                ? $"NOW ({slots[i].HourOfDay:00}h)"
                : $"{slots[i].HourOfDay:00}:00";
            var xl = new TextBlock
            {
                Text = label,
                Foreground = i == 0 ? BrightTextBrush : MutedTextBrush,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 9.5
            };
            Canvas.SetLeft(xl, Math.Max(padLeft - 6, Math.Min(w - 44, x - 16)));
            Canvas.SetTop(xl, socTop + socH + 3);
            canvas.Children.Add(xl);
        }
    }

    private static Brush Freeze(Color c) => Theme.ScadaThemePalette.Freeze(c);
}
