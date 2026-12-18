using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;

namespace WindPark.UI.Rendering;

/// <summary>
/// Vector SCADA chart renderer for the 24-Hour Grid Market, Demand, Wholesale Spot Price,
/// POI maxExportMW Ceiling, Wind Availability &amp; Projected BESS SoC dashboard (BL-049).
/// </summary>
public sealed class GridForecastChartRenderer
{
    private static readonly Brush GridLineBrush = Freeze(Color.FromArgb(42, 148, 163, 184));
    private static readonly Brush ZeroPriceLineBrush = Freeze(Color.FromArgb(140, 244, 63, 94));
    private static readonly Brush NegPriceBandBrush = Freeze(Color.FromArgb(36, 244, 63, 94));
    private static readonly Brush MaintBandBrush = Freeze(Color.FromArgb(30, 45, 212, 191));
    private static readonly Brush DemandBrush = Freeze(Color.FromRgb(56, 189, 248));
    private static readonly Brush WindBrush = Freeze(Color.FromRgb(45, 212, 191));
    private static readonly Brush MaxExportBrush = Freeze(Color.FromRgb(251, 191, 36));
    private static readonly Brush PriceBrush = Freeze(Color.FromRgb(192, 132, 252));
    private static readonly Brush NegPriceDotBrush = Freeze(Color.FromRgb(244, 63, 94));
    private static readonly Brush SocLineBrush = Freeze(Color.FromRgb(52, 211, 153));
    private static readonly Brush SocFillBrush = Freeze(Color.FromArgb(44, 52, 211, 153));
    private static readonly Brush MutedTextBrush = Freeze(Color.FromRgb(148, 163, 184));
    private static readonly Brush BrightTextBrush = Freeze(Color.FromRgb(241, 245, 249));
    private static readonly Brush DividerBrush = Freeze(Color.FromArgb(90, 51, 65, 85));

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

    private static Brush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
