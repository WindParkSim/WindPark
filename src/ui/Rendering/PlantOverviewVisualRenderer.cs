using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.Rendering;

/// <summary>
/// Crisp pixel-snapped WPF vector renderers for the redesigned Plant-Wide Operations Overview card:
/// (1) Hybrid 1 Live Power Balance moving GEN/DEM pip bar with Teal Surplus, Red Zebra Negative-LMP
///     Over-Production, and Sky-Blue Zebra Grid Deficit zones.
/// (2) Full-width Split-Color Market Price sparkline that transitions seamlessly across the $0
///     break-even axis without color jumps (BL-068).
/// </summary>
public static class PlantOverviewVisualRenderer
{
    private sealed record OverviewPalette(
        SolidColorBrush TrackBgBrush,
        SolidColorBrush TealBrush,
        SolidColorBrush TealSoftBrush,
        SolidColorBrush TealEdgeBrush,
        SolidColorBrush SkyBlueBrush,
        SolidColorBrush SkyEdgeBrush,
        SolidColorBrush AmberBrush,
        SolidColorBrush CrimsonBrush,
        SolidColorBrush MutedGridBrush,
        SolidColorBrush ZeroAxisBrush,
        SolidColorBrush AxisTextBrush,
        SolidColorBrush DemandPipFillBrush);

    private static readonly OverviewPalette DarkOverviewPalette = new(
        TrackBgBrush: Freeze(Color.FromRgb(32, 38, 45)),
        TealBrush: Freeze(Color.FromRgb(78, 173, 115)),
        TealSoftBrush: Freeze(Color.FromArgb(88, 78, 173, 115)),
        TealEdgeBrush: Freeze(Color.FromArgb(190, 78, 173, 115)),
        SkyBlueBrush: Freeze(Color.FromRgb(88, 164, 214)),
        SkyEdgeBrush: Freeze(Color.FromArgb(190, 88, 164, 214)),
        AmberBrush: Freeze(Color.FromRgb(224, 154, 43)),
        CrimsonBrush: Freeze(Color.FromRgb(229, 89, 96)),
        MutedGridBrush: Freeze(Color.FromRgb(34, 40, 48)),
        ZeroAxisBrush: Freeze(Color.FromRgb(112, 126, 140)),
        AxisTextBrush: Freeze(Color.FromRgb(148, 161, 174)),
        DemandPipFillBrush: Freeze(Colors.White));

    private static readonly OverviewPalette LightOverviewPalette = new(
        TrackBgBrush: Freeze(Color.FromRgb(207, 214, 222)),
        TealBrush: Freeze(Color.FromRgb(30, 107, 62)),
        TealSoftBrush: Freeze(Color.FromArgb(62, 30, 107, 62)),
        TealEdgeBrush: Freeze(Color.FromArgb(185, 30, 107, 62)),
        SkyBlueBrush: Freeze(Color.FromRgb(24, 90, 135)),
        SkyEdgeBrush: Freeze(Color.FromArgb(185, 24, 90, 135)),
        AmberBrush: Freeze(Color.FromRgb(180, 83, 9)),
        CrimsonBrush: Freeze(Color.FromRgb(201, 36, 45)),
        MutedGridBrush: Freeze(Color.FromRgb(197, 206, 215)),
        ZeroAxisBrush: Freeze(Color.FromRgb(99, 112, 124)),
        AxisTextBrush: Freeze(Color.FromRgb(71, 83, 94)),
        DemandPipFillBrush: Freeze(Color.FromRgb(21, 26, 31)));

    private static readonly OverviewPalette WarmOverviewPalette = new(
        TrackBgBrush: Freeze(Color.FromRgb(203, 198, 190)),
        TealBrush: Freeze(Color.FromRgb(107, 102, 94)),
        TealSoftBrush: Freeze(Color.FromArgb(65, 107, 102, 94)),
        TealEdgeBrush: Freeze(Color.FromArgb(185, 107, 102, 94)),
        SkyBlueBrush: Freeze(Color.FromRgb(44, 94, 128)),
        SkyEdgeBrush: Freeze(Color.FromArgb(185, 44, 94, 128)),
        AmberBrush: Freeze(Color.FromRgb(138, 81, 0)),
        CrimsonBrush: Freeze(Color.FromRgb(150, 30, 36)),
        MutedGridBrush: Freeze(Color.FromRgb(207, 202, 193)),
        ZeroAxisBrush: Freeze(Color.FromRgb(92, 87, 80)),
        AxisTextBrush: Freeze(Color.FromRgb(79, 75, 69)),
        DemandPipFillBrush: Freeze(Color.FromRgb(31, 29, 26)));

    private static OverviewPalette ActivePalette => ScadaThemeManager.CurrentMode switch
    {
        UiThemeMode.WinCcLight => LightOverviewPalette,
        UiThemeMode.Warm => WarmOverviewPalette,
        _ => DarkOverviewPalette
    };
    private static SolidColorBrush TrackBgBrush => ActivePalette.TrackBgBrush;
    private static SolidColorBrush TealBrush => ActivePalette.TealBrush;
    private static SolidColorBrush TealSoftBrush => ActivePalette.TealSoftBrush;
    private static SolidColorBrush TealEdgeBrush => ActivePalette.TealEdgeBrush;
    private static SolidColorBrush SkyBlueBrush => ActivePalette.SkyBlueBrush;
    private static SolidColorBrush SkyEdgeBrush => ActivePalette.SkyEdgeBrush;
    private static readonly SolidColorBrush SlateStrokeBrush = Freeze(Color.FromRgb(100, 116, 139));
    private static readonly LinearGradientBrush TealAreaFillBrush = FreezeGradient(
        Color.FromArgb(72, 45, 212, 191), Color.FromArgb(8, 45, 212, 191));
    private static readonly LinearGradientBrush AmberAreaFillBrush = FreezeGradient(
        Color.FromArgb(72, 245, 158, 11), Color.FromArgb(8, 245, 158, 11));
    private static readonly LinearGradientBrush SlateAreaFillBrush = FreezeGradient(
        Color.FromArgb(72, 100, 116, 139), Color.FromArgb(8, 100, 116, 139));
    private static readonly LinearGradientBrush NegAreaFillBrush = FreezeGradient(
        Color.FromArgb(20, 244, 63, 94), Color.FromArgb(92, 244, 63, 94));
    private static readonly DoubleCollection PpaDashArray = FreezeDash(4, 3);
    private static readonly DoubleCollection ZeroAxisDashArray = FreezeDash(3, 2);
    private static readonly double[] CompactGridFractions = [0.25, 0.75];
    private static readonly double[] ExpandedGridFractions = [0.0, 0.25, 0.5, 0.75, 1.0];
    private static SolidColorBrush AmberBrush => ActivePalette.AmberBrush;
    private static SolidColorBrush CrimsonBrush => ActivePalette.CrimsonBrush;
    private static SolidColorBrush MutedGridBrush => ActivePalette.MutedGridBrush;
    private static SolidColorBrush ZeroAxisBrush => ActivePalette.ZeroAxisBrush;
    private static SolidColorBrush AxisTextBrush => ActivePalette.AxisTextBrush;
    private static SolidColorBrush WhiteBrush => ActivePalette.DemandPipFillBrush;

    private static readonly Brush RedZebraBrush = CreateDiagonalZebraBrush(
        stripeColor: Color.FromArgb(145, 244, 63, 94),
        baseColor: Color.FromArgb(36, 244, 63, 94));

    private static readonly Brush BlueZebraBrush = CreateDiagonalZebraBrush(
        stripeColor: Color.FromArgb(108, 56, 189, 248),
        baseColor: Color.FromArgb(24, 56, 189, 248));

    private static readonly FontFamily ConsolasFont = new("Consolas");

    public static void RenderPowerBalance(Canvas canvas, PowerBalanceMetrics metrics)
    {
        double w = canvas.ActualWidth;
        double h = canvas.ActualHeight;
        if (w < 80 || h < 44) return;

        canvas.Children.Clear();
        canvas.SnapsToDevicePixels = true;
        canvas.UseLayoutRounding = true;

        const double padX = 4.0;
        double trackW = Math.Max(40.0, w - (padX * 2.0));
        const double trackH = 12.0;
        double trackTop = Math.Round((h - trackH) * 0.5);

        double supplyX = Math.Round(padX + (metrics.SupplyRatio * trackW));
        double demandX = Math.Round(padX + (metrics.DemandRatio * trackW));
        double matchedW = Math.Round(metrics.MatchedRatio * trackW);

        Brush genFillBrush = metrics.IsBlackout
            ? ScadaThemeManager.CurrentPalette.Priority1Bg
            : ScadaThemeManager.CurrentPalette.NominalBar;
        Brush supplyPipBrush = metrics.ZoneKind == PowerBalanceZoneKind.SURPLUS_NEGATIVE_LOSS
            ? CrimsonBrush
            : genFillBrush;

        // 1. Background Track
        var track = new Rectangle
        {
            Width = trackW,
            Height = trackH,
            RadiusX = 0,
            RadiusY = 0,
            Fill = TrackBgBrush
        };
        Canvas.SetLeft(track, padX);
        Canvas.SetTop(track, trackTop);
        canvas.Children.Add(track);

        // 2. Matched Base Supply Fill (0 -> min(supply, demand))
        if (matchedW > 1.0)
        {
            var matched = new Rectangle
            {
                Width = matchedW,
                Height = trackH,
                RadiusX = 0,
                RadiusY = 0,
                Fill = genFillBrush,
                Opacity = 0.86
            };
            Canvas.SetLeft(matched, padX);
            Canvas.SetTop(matched, trackTop);
            canvas.Children.Add(matched);
        }

        // 3. Push/Pull Gap Zone between the two moving pips
        double gapLeft = Math.Min(supplyX, demandX);
        double gapWidth = Math.Abs(supplyX - demandX);
        if (gapWidth > 1.5 && !metrics.IsBlackout)
        {
            Brush gapFill;
            Brush gapStroke;
            switch (metrics.ZoneKind)
            {
                case PowerBalanceZoneKind.SURPLUS_NEGATIVE_LOSS:
                    gapFill = RedZebraBrush;
                    gapStroke = CrimsonBrush;
                    break;
                case PowerBalanceZoneKind.SURPLUS_PROFITABLE:
                    gapFill = TealSoftBrush;
                    gapStroke = TealEdgeBrush;
                    break;
                default:
                    gapFill = BlueZebraBrush;
                    gapStroke = SkyEdgeBrush;
                    break;
            }

            var gapRect = new Rectangle
            {
                Width = gapWidth,
                Height = trackH,
                Fill = gapFill,
                Stroke = gapStroke,
                StrokeThickness = 1.0
            };
            Canvas.SetLeft(gapRect, gapLeft);
            Canvas.SetTop(gapRect, trackTop);
            canvas.Children.Add(gapRect);
        }

        // 4. Moving Supply Vertical Pip Marker (GEN)
        var supplyPip = new Rectangle
        {
            Width = 4.0,
            Height = trackH + 4.0,
            RadiusX = 2,
            RadiusY = 2,
            Fill = supplyPipBrush
        };
        Canvas.SetLeft(supplyPip, Math.Round(supplyX - 2.0));
        Canvas.SetTop(supplyPip, trackTop - 2.0);
        canvas.Children.Add(supplyPip);

        // 5. Moving Demand Vertical Pip Marker (DEM — Crisp White with Sky-Blue border)
        var demandPip = new Rectangle
        {
            Width = 4.5,
            Height = trackH + 4.0,
            RadiusX = 2,
            RadiusY = 2,
            Fill = WhiteBrush,
            Stroke = SkyBlueBrush,
            StrokeThickness = 1.0
        };
        Canvas.SetLeft(demandPip, Math.Round(demandX - 2.25));
        Canvas.SetTop(demandPip, trackTop - 2.0);
        canvas.Children.Add(demandPip);

        // 6. Top Moving Supply Label ("GEN 28.4 ▼")
        string genLabelText = $"GEN {metrics.EffectiveSupplyMw:F1}";
        var genLabel = new TextBlock
        {
            Text = genLabelText,
            FontFamily = ConsolasFont,
            FontSize = 9.5,
            FontWeight = FontWeights.Bold,
            Foreground = supplyPipBrush
        };
        genLabel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double genLabelX = Math.Round(Math.Clamp(supplyX - (genLabel.DesiredSize.Width * 0.5), 2.0, Math.Max(2.0, w - genLabel.DesiredSize.Width - 2.0)));
        Canvas.SetLeft(genLabel, genLabelX);
        Canvas.SetTop(genLabel, Math.Max(0.0, trackTop - 17.5));
        canvas.Children.Add(genLabel);

        var downTri = new Polygon
        {
            Points = new PointCollection { new(0, 0), new(7, 0), new(3.5, 4.5) },
            Fill = supplyPipBrush
        };
        Canvas.SetLeft(downTri, Math.Round(supplyX - 3.5));
        Canvas.SetTop(downTri, trackTop - 6.0);
        canvas.Children.Add(downTri);

        // 7. Bottom Moving Demand Label ("▲ DEM 24.0")
        var upTri = new Polygon
        {
            Points = new PointCollection { new(3.5, 0), new(7, 4.5), new(0, 4.5) },
            Fill = SkyBlueBrush
        };
        Canvas.SetLeft(upTri, Math.Round(demandX - 3.5));
        Canvas.SetTop(upTri, trackTop + trackH + 1.5);
        canvas.Children.Add(upTri);

        string demLabelText = $"DEM {metrics.GridDemandMw:F1}";
        var demLabel = new TextBlock
        {
            Text = demLabelText,
            FontFamily = ConsolasFont,
            FontSize = 9.5,
            FontWeight = FontWeights.Bold,
            Foreground = SkyBlueBrush
        };
        demLabel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double demLabelX = Math.Round(Math.Clamp(demandX - (demLabel.DesiredSize.Width * 0.5), 2.0, Math.Max(2.0, w - demLabel.DesiredSize.Width - 2.0)));
        Canvas.SetLeft(demLabel, demLabelX);
        Canvas.SetTop(demLabel, trackTop + trackH + 5.5);
        canvas.Children.Add(demLabel);
    }

    public static void RenderSplitPriceChart(
        Canvas canvas,
        IReadOnlyList<double> prices,
        Color positiveColor,
        double? referencePrice = null,
        string? referenceLabel = null,
        bool compactMode = true)
    {
        double w = canvas.ActualWidth;
        double h = canvas.ActualHeight;
        if (w < 80 || h < 28) return;

        canvas.Children.Clear();
        canvas.SnapsToDevicePixels = true;
        canvas.UseLayoutRounding = true;

        var series = prices.Count >= 2
            ? prices
            : (prices.Count == 1 ? new[] { prices[0], prices[0] } : new[] { 40.0, 40.0 });

        double padL = compactMode ? 4.0 : 46.0;
        double padR = compactMode ? 34.0 : 18.0;
        double padT = compactMode ? 5.0 : 12.0;
        double padB = compactMode ? 5.0 : 22.0;
        double plotW = Math.Max(30.0, w - padL - padR);
        double plotH = Math.Max(18.0, h - padT - padB);

        var (minV, maxV) = PlantOverviewMetricsCalculator.ComputeSmoothPriceYRange(series, referencePrice);
        double span = Math.Max(1.0, maxV - minV);

        double ToX(int idx) => padL + ((double)idx / Math.Max(1, series.Count - 1)) * plotW;
        double ToY(double v) => padT + ((maxV - v) / span) * plotH;

        double zeroY = ToY(0.0);
        double clampedZeroY = Math.Clamp(zeroY, padT, padT + plotH);

        // 1. Subtle horizontal gridlines
        foreach (double frac in compactMode ? CompactGridFractions : ExpandedGridFractions)
        {
            double gy = Math.Round(padT + (plotH * frac)) + 0.5;
            canvas.Children.Add(new Line
            {
                X1 = padL,
                Y1 = gy,
                X2 = padL + plotW,
                Y2 = gy,
                Stroke = MutedGridBrush,
                StrokeThickness = 1.0
            });

            if (!compactMode)
            {
                double val = maxV - (span * frac);
                string txt = val < 0 ? $"-${Math.Abs(val):F0}" : $"${val:F0}";
                var lbl = new TextBlock
                {
                    Text = txt,
                    FontFamily = ConsolasFont,
                    FontSize = 10,
                    Foreground = AxisTextBrush
                };
                Canvas.SetLeft(lbl, 4);
                Canvas.SetTop(lbl, gy - 7);
                canvas.Children.Add(lbl);
            }
        }

        // 2. Optional Contracted PPA reference line
        if (referencePrice.HasValue)
        {
            double ry = ToY(referencePrice.Value);
            if (ry >= padT && ry <= padT + plotH)
            {
                canvas.Children.Add(new Line
                {
                    X1 = padL,
                    Y1 = ry,
                    X2 = padL + plotW,
                    Y2 = ry,
                    Stroke = TealEdgeBrush,
                    StrokeThickness = 1.1,
                    StrokeDashArray = PpaDashArray
                });
                if (!compactMode && !string.IsNullOrWhiteSpace(referenceLabel))
                {
                    var rLbl = new TextBlock
                    {
                        Text = referenceLabel,
                        FontFamily = ConsolasFont,
                        FontSize = 9.5,
                        Foreground = TealBrush
                    };
                    Canvas.SetLeft(rLbl, padL + 6);
                    Canvas.SetTop(rLbl, Math.Max(padT, ry - 14));
                    canvas.Children.Add(rLbl);
                }
            }
        }

        // 3. Split-Color Positive (>= $0) & Negative (< $0) Fills + Segments batched into <= 4 frozen StreamGeometry Paths.
        var (posStrokeBrush, posFillBrush) = ResolvePositivePalette(positiveColor);
        double strokeThickness = compactMode ? 1.9 : 2.2;

        StreamGeometry? posFillGeo = null;
        StreamGeometryContext? posFillCtx = null;
        StreamGeometry? negFillGeo = null;
        StreamGeometryContext? negFillCtx = null;
        StreamGeometry? posStrokeGeo = null;
        StreamGeometryContext? posStrokeCtx = null;
        StreamGeometry? negStrokeGeo = null;
        StreamGeometryContext? negStrokeCtx = null;
        double posLastX = double.NaN, posLastY = double.NaN;
        double negLastX = double.NaN, negLastY = double.NaN;

        void AddSegment(bool isNeg, double x1, double y1, double x2, double y2)
        {
            if (isNeg)
            {
                AddFillQuad(ref negFillGeo, ref negFillCtx, x1, y1, x2, y2, clampedZeroY);
                AddStrokeSeg(ref negStrokeGeo, ref negStrokeCtx, ref negLastX, ref negLastY, x1, y1, x2, y2);
            }
            else
            {
                AddFillQuad(ref posFillGeo, ref posFillCtx, x1, y1, x2, y2, clampedZeroY);
                AddStrokeSeg(ref posStrokeGeo, ref posStrokeCtx, ref posLastX, ref posLastY, x1, y1, x2, y2);
            }
        }

        for (int i = 0; i < series.Count - 1; i++)
        {
            double v1 = series[i];
            double v2 = series[i + 1];
            double x1 = ToX(i);
            double y1 = ToY(v1);
            double x2 = ToX(i + 1);
            double y2 = ToY(v2);

            if ((v1 >= 0.0 && v2 >= 0.0) || (v1 <= 0.0 && v2 <= 0.0))
            {
                AddSegment(v1 < 0.0 || v2 < 0.0, x1, y1, x2, y2);
            }
            else
            {
                // Interpolate exact $0 crossing so positive & negative geometries meet seamlessly at zeroY!
                double t = v1 / (v1 - v2);
                double xCross = x1 + ((x2 - x1) * t);
                bool firstNeg = v1 < 0.0;
                AddSegment(firstNeg, x1, y1, xCross, zeroY);
                AddSegment(!firstNeg, xCross, zeroY, x2, y2);
            }
        }

        EmitFillPath(canvas, posFillGeo, posFillCtx, posFillBrush);
        EmitFillPath(canvas, negFillGeo, negFillCtx, NegAreaFillBrush);
        EmitStrokePath(canvas, posStrokeGeo, posStrokeCtx, posStrokeBrush, strokeThickness);
        EmitStrokePath(canvas, negStrokeGeo, negStrokeCtx, CrimsonBrush, strokeThickness);

        // 4. $0 Break-Even Axis & Compact Right-Edge Labels
        bool showZero = zeroY >= padT - 1.0 && zeroY <= padT + plotH + 1.0;
        if (showZero)
        {
            double zy = Math.Round(zeroY) + 0.5;
            canvas.Children.Add(new Line
            {
                X1 = padL,
                Y1 = zy,
                X2 = padL + plotW,
                Y2 = zy,
                Stroke = ZeroAxisBrush,
                StrokeThickness = 1.0,
                StrokeDashArray = ZeroAxisDashArray
            });

            if (compactMode)
            {
                var zLbl = new TextBlock
                {
                    Text = "$0",
                    FontFamily = ConsolasFont,
                    FontSize = 9.5,
                    Foreground = AxisTextBrush
                };
                Canvas.SetLeft(zLbl, padL + plotW + 5);
                Canvas.SetTop(zLbl, Math.Clamp(zy - 6.5, 0, Math.Max(0, h - 13)));
                canvas.Children.Add(zLbl);
            }
        }
        else if (compactMode)
        {
            var topLbl = new TextBlock
            {
                Text = $"${Math.Round(maxV):F0}",
                FontFamily = ConsolasFont,
                FontSize = 9,
                Foreground = ZeroAxisBrush
            };
            Canvas.SetLeft(topLbl, padL + plotW + 5);
            Canvas.SetTop(topLbl, padT - 2);
            canvas.Children.Add(topLbl);

            var botLbl = new TextBlock
            {
                Text = minV < 0 ? $"-${Math.Round(Math.Abs(minV)):F0}" : $"${Math.Round(minV):F0}",
                FontFamily = ConsolasFont,
                FontSize = 9,
                Foreground = ZeroAxisBrush
            };
            Canvas.SetLeft(botLbl, padL + plotW + 5);
            Canvas.SetTop(botLbl, Math.Max(padT + 10, padT + plotH - 11));
            canvas.Children.Add(botLbl);
        }

        // 5. Endpoint Dot
        double lastVal = series[^1];
        double lx = ToX(series.Count - 1);
        double ly = ToY(lastVal);
        var dot = new Ellipse
        {
            Width = compactMode ? 6.0 : 7.5,
            Height = compactMode ? 6.0 : 7.5,
            Fill = lastVal < 0.0 ? CrimsonBrush : posStrokeBrush
        };
        Canvas.SetLeft(dot, lx - (dot.Width * 0.5));
        Canvas.SetTop(dot, ly - (dot.Height * 0.5));
        canvas.Children.Add(dot);
    }

    private static readonly ConcurrentDictionary<Color, (Brush Stroke, Brush Fill)> PositivePaletteCache = new();

    private static (Brush Stroke, Brush Fill) ResolvePositivePalette(Color color) =>
        PositivePaletteCache.GetOrAdd(
            color,
            static c => (
                ScadaThemePalette.Freeze(c),
                FreezeGradient(Color.FromArgb(72, c.R, c.G, c.B), Color.FromArgb(8, c.R, c.G, c.B))));

    private static void AddFillQuad(
        ref StreamGeometry? geo,
        ref StreamGeometryContext? ctx,
        double x1,
        double y1,
        double x2,
        double y2,
        double baseY)
    {
        if (geo is null)
        {
            geo = new StreamGeometry();
            ctx = geo.Open();
        }
        ctx!.BeginFigure(new Point(x1, baseY), isFilled: true, isClosed: true);
        ctx.LineTo(new Point(x1, y1), isStroked: false, isSmoothJoin: false);
        ctx.LineTo(new Point(x2, y2), isStroked: false, isSmoothJoin: false);
        ctx.LineTo(new Point(x2, baseY), isStroked: false, isSmoothJoin: false);
    }

    private static void AddStrokeSeg(
        ref StreamGeometry? geo,
        ref StreamGeometryContext? ctx,
        ref double lastX,
        ref double lastY,
        double x1,
        double y1,
        double x2,
        double y2)
    {
        if (geo is null)
        {
            geo = new StreamGeometry();
            ctx = geo.Open();
        }
        if (double.IsNaN(lastX) || Math.Abs(lastX - x1) > 1e-4 || Math.Abs(lastY - y1) > 1e-4)
        {
            ctx!.BeginFigure(new Point(x1, y1), isFilled: false, isClosed: false);
        }
        ctx!.LineTo(new Point(x2, y2), isStroked: true, isSmoothJoin: false);
        lastX = x2;
        lastY = y2;
    }

    private static void EmitFillPath(Canvas canvas, StreamGeometry? geo, StreamGeometryContext? ctx, Brush fill)
    {
        if (geo is null || ctx is null) return;
        ctx.Close();
        geo.Freeze();
        canvas.Children.Add(new System.Windows.Shapes.Path
        {
            Data = geo,
            Fill = fill,
            IsHitTestVisible = false
        });
    }

    private static void EmitStrokePath(Canvas canvas, StreamGeometry? geo, StreamGeometryContext? ctx, Brush stroke, double strokeThickness)
    {
        if (geo is null || ctx is null) return;
        ctx.Close();
        geo.Freeze();
        canvas.Children.Add(new System.Windows.Shapes.Path
        {
            Data = geo,
            Stroke = stroke,
            StrokeThickness = strokeThickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            IsHitTestVisible = false
        });
    }

    private static LinearGradientBrush FreezeGradient(Color top, Color bottom)
    {
        var b = new LinearGradientBrush(top, bottom, new Point(0, 0), new Point(0, 1));
        b.Freeze();
        return b;
    }

    private static DoubleCollection FreezeDash(double on, double off) =>
        ScadaThemePalette.FreezeDash(on, off);

    private static Brush CreateDiagonalZebraBrush(Color stripeColor, Color baseColor)
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(
            Freeze(baseColor),
            null,
            new RectangleGeometry(new Rect(0, 0, 8, 8))));

        var stripePen = new Pen(Freeze(stripeColor), 2.8);
        stripePen.Freeze();
        group.Children.Add(new GeometryDrawing(null, stripePen, new LineGeometry(new Point(-2, 10), new Point(10, -2))));
        group.Children.Add(new GeometryDrawing(null, stripePen, new LineGeometry(new Point(-2, 2), new Point(2, -2))));
        group.Children.Add(new GeometryDrawing(null, stripePen, new LineGeometry(new Point(6, 10), new Point(10, 6))));

        var brush = new DrawingBrush(group)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, 8, 8),
            ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, 8, 8),
            ViewboxUnits = BrushMappingMode.Absolute
        };
        brush.Freeze();
        return brush;
    }

    private static SolidColorBrush Freeze(Color c) => ScadaThemePalette.Freeze(c);
}
