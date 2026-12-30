using System.Globalization;
using System.Windows;
using System.Windows.Media;
using WindPark.Contracts.Presets;
using WindPark.UI.Audio;
using WindPark.UI.Theme;

namespace WindPark.UI.Controls;

/// <summary>
/// Lightweight vector WPF canvas plotting an OEM turbine's power curve, Cut-In / Rated / Re-Cut-In / Cut-Out
/// operating envelope, active rating/boost ceiling, optional HWRT taper, and live (wind m/s, active MW) point.
/// </summary>
public sealed class TurbinePowerCurveControl : FrameworkElement
{
    public static readonly DependencyProperty ModelPresetProperty = DependencyProperty.Register(
        nameof(ModelPreset), typeof(TurbineModelPreset), typeof(TurbinePowerCurveControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LocalWindMpsProperty = DependencyProperty.Register(
        nameof(LocalWindMps), typeof(double), typeof(TurbinePowerCurveControl),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ActivePowerMwProperty = DependencyProperty.Register(
        nameof(ActivePowerMw), typeof(double), typeof(TurbinePowerCurveControl),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty RatedPowerMwProperty = DependencyProperty.Register(
        nameof(RatedPowerMw), typeof(double), typeof(TurbinePowerCurveControl),
        new FrameworkPropertyMetadata(3.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty DerateCapPctProperty = DependencyProperty.Register(
        nameof(DerateCapPct), typeof(double), typeof(TurbinePowerCurveControl),
        new FrameworkPropertyMetadata(100.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ThermalDerateActiveProperty = DependencyProperty.Register(
        nameof(ThermalDerateActive), typeof(bool), typeof(TurbinePowerCurveControl),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty HwrtRampStartMpsProperty = DependencyProperty.Register(
        nameof(HwrtRampStartMps), typeof(double?), typeof(TurbinePowerCurveControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty HwrtFinalCutOutMpsProperty = DependencyProperty.Register(
        nameof(HwrtFinalCutOutMps), typeof(double?), typeof(TurbinePowerCurveControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty OperatingDotBrushProperty = DependencyProperty.Register(
        nameof(OperatingDotBrush), typeof(Brush), typeof(TurbinePowerCurveControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public TurbineModelPreset? ModelPreset
    {
        get => (TurbineModelPreset?)GetValue(ModelPresetProperty);
        set => SetValue(ModelPresetProperty, value);
    }

    public double LocalWindMps
    {
        get => (double)GetValue(LocalWindMpsProperty);
        set => SetValue(LocalWindMpsProperty, value);
    }

    public double ActivePowerMw
    {
        get => (double)GetValue(ActivePowerMwProperty);
        set => SetValue(ActivePowerMwProperty, value);
    }

    public double RatedPowerMw
    {
        get => (double)GetValue(RatedPowerMwProperty);
        set => SetValue(RatedPowerMwProperty, value);
    }

    public double DerateCapPct
    {
        get => (double)GetValue(DerateCapPctProperty);
        set => SetValue(DerateCapPctProperty, value);
    }

    public bool ThermalDerateActive
    {
        get => (bool)GetValue(ThermalDerateActiveProperty);
        set => SetValue(ThermalDerateActiveProperty, value);
    }

    public double? HwrtRampStartMps
    {
        get => (double?)GetValue(HwrtRampStartMpsProperty);
        set => SetValue(HwrtRampStartMpsProperty, value);
    }

    public double? HwrtFinalCutOutMps
    {
        get => (double?)GetValue(HwrtFinalCutOutMpsProperty);
        set => SetValue(HwrtFinalCutOutMpsProperty, value);
    }

    public Brush? OperatingDotBrush
    {
        get => (Brush?)GetValue(OperatingDotBrushProperty);
        set => SetValue(OperatingDotBrushProperty, value);
    }

    private static readonly Typeface MonoTypeface = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface MonoBoldTypeface = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    public TurbinePowerCurveControl()
    {
        Loaded += (_, _) => ScadaThemeManager.ThemeChanged += OnThemeChanged;
        Unloaded += (_, _) => ScadaThemeManager.ThemeChanged -= OnThemeChanged;
    }

    private void OnThemeChanged(UiThemeMode _)
    {
        if (Dispatcher.CheckAccess())
        {
            InvalidateVisual();
        }
        else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
        {
            Dispatcher.BeginInvoke(InvalidateVisual);
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 120 || h < 80) return;

        var pal = ScadaThemeManager.CurrentPalette;
        bool isLight = ScadaThemeManager.IsLightMode;
        var surfaceBrush = pal.BgWell;
        var mutedTextBrush = pal.TextMuted;
        var brightTextBrush = pal.TextPrimary;
        var nominalBrush = pal.AccentNominal;
        var nominalFillColor = pal.AccentNominal.Color;
        var nominalFillBrush = Freeze(Color.FromArgb(isLight ? (byte)34 : (byte)38, nominalFillColor.R, nominalFillColor.G, nominalFillColor.B));
        var warningBrush = pal.AccentWarn;
        var criticalBrush = pal.AccentCrit;
        var skyBlueBrush = pal.AccentInfo;
        var hysteresisBandBrush = Freeze(Color.FromArgb(isLight ? (byte)28 : (byte)26, pal.AccentWarn.Color.R, pal.AccentWarn.Color.G, pal.AccentWarn.Color.B));
        var hwrtBandBrush = Freeze(Color.FromArgb(isLight ? (byte)28 : (byte)26, pal.AccentInfo.Color.R, pal.AccentInfo.Color.G, pal.AccentInfo.Color.B));

        var borderPen = FreezePen(pal.BorderMajor.Color, 1.0);
        var gridPen = FreezePen(pal.BorderGrid.Color, 1.0);
        var axisPen = FreezePen(pal.BorderMajor.Color, 1.0);
        var curvePen = FreezePen(pal.AccentNominal.Color, 2.0);
        var hwrtCurvePen = FreezePen(pal.AccentInfo.Color, 2.0, DashStyles.Dash);
        var cutInPen = FreezePen(pal.TextMuted.Color, 1.0, DashStyles.Dot);
        var cutOutPen = FreezePen(pal.AccentCrit.Color, 1.2, DashStyles.Dash);
        var reCutInPen = FreezePen(pal.AccentWarn.Color, 1.0, DashStyles.Dot);
        var capLinePen = FreezePen(pal.AccentNominal.Color, 1.3, DashStyles.Dash);
        var boostLinePen = FreezePen(pal.AccentInfo.Color, 1.3, DashStyles.Dash);
        var crosshairPen = FreezePen(Color.FromArgb(145, pal.TextPrimary.Color.R, pal.TextPrimary.Color.G, pal.TextPrimary.Color.B), 1.0, DashStyles.Dot);
        var dotOutlinePen = FreezePen(pal.BgWell.Color, 1.5);
        var pillBgBrush = Freeze(Color.FromArgb(230, pal.BgPanel.Color.R, pal.BgPanel.Color.G, pal.BgPanel.Color.B));

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        dc.DrawRectangle(surfaceBrush, borderPen, new Rect(0, 0, w, h));

        const double padLeft = 46;
        const double padRight = 16;
        const double padTop = 28;
        const double padBottom = 26;
        double plotW = Math.Max(40, w - padLeft - padRight);
        double plotH = Math.Max(30, h - padTop - padBottom);

        double ratedMw = Math.Max(0.5, ModelPreset?.RatedPowerMw ?? RatedPowerMw);
        double cutIn = ModelPreset?.CutInWindSpeedMps ?? 3.0;
        double ratedWind = ModelPreset?.RatedWindSpeedMps ?? 11.5;
        double cutOut = ModelPreset?.CutOutWindSpeedMps ?? 25.0;
        double reCutIn = ModelPreset?.ReCutInWindSpeedMps ?? Math.Max(cutIn + 2.0, cutOut - 5.0);
        double hwrtEnd = HwrtFinalCutOutMps ?? cutOut;
        double maxWind = Math.Max(30.0, Math.Ceiling(Math.Max(cutOut, hwrtEnd) / 5.0) * 5.0 + 2.0);
        double maxMw = Math.Max(ratedMw * 1.15, ActivePowerMw * 1.10);

        double MapX(double wind) => padLeft + (Math.Clamp(wind / maxWind, 0.0, 1.0) * plotW);
        double MapY(double mw) => padTop + ((1.0 - Math.Clamp(mw / maxMw, 0.0, 1.0)) * plotH);

        // Horizontal gridlines (0%, 25%, 50%, 75%, 100% of rated)
        for (int i = 0; i <= 4; i++)
        {
            double mwTick = ratedMw * (i * 0.25);
            double y = MapY(mwTick);
            dc.DrawLine(i == 0 ? axisPen : gridPen, new Point(padLeft, y), new Point(padLeft + plotW, y));
            var lbl = MakeText($"{mwTick:F1}", 9.5, mutedTextBrush, dpi);
            dc.DrawText(lbl, new Point(Math.Max(2, padLeft - lbl.Width - 6), y - (lbl.Height / 2.0)));
        }

        // Vertical wind gridlines (every 5 m/s)
        for (double ws = 0; ws <= maxWind + 0.01; ws += 5.0)
        {
            double x = MapX(ws);
            dc.DrawLine(ws <= 0.01 ? axisPen : gridPen, new Point(x, padTop), new Point(x, padTop + plotH));
            var lbl = MakeText($"{ws:F0}", 9.5, mutedTextBrush, dpi);
            dc.DrawText(lbl, new Point(x - (lbl.Width / 2.0), padTop + plotH + 4));
        }

        // Axis titles
        dc.DrawText(MakeText("MW", 9.5, mutedTextBrush, dpi, bold: true), new Point(6, 3));
        var windAxisTitle = MakeText("Wind (m/s)", 9.5, mutedTextBrush, dpi);
        dc.DrawText(windAxisTitle, new Point(padLeft + plotW - windAxisTitle.Width, padTop + plotH + 12));

        // Re-Cut-In hysteresis shaded band
        if (reCutIn < cutOut)
        {
            double x1 = MapX(reCutIn);
            double x2 = MapX(cutOut);
            dc.DrawRectangle(hysteresisBandBrush, null, new Rect(x1, padTop, Math.Max(1, x2 - x1), plotH));
        }

        // HWRT ramp band (when equipped/active)
        if (HwrtRampStartMps is double hrStart && HwrtFinalCutOutMps is double hrEnd && hrEnd > hrStart)
        {
            double x1 = MapX(hrStart);
            double x2 = MapX(hrEnd);
            dc.DrawRectangle(hwrtBandBrush, null, new Rect(x1, padTop, Math.Max(1, x2 - x1), plotH));
        }

        // Build OEM power curve geometry
        var pts = BuildCurvePoints(ModelPreset, ratedMw, cutIn, ratedWind, cutOut);
        if (pts.Count >= 2)
        {
            var areaGeom = new StreamGeometry();
            using (var ctx = areaGeom.Open())
            {
                ctx.BeginFigure(new Point(MapX(pts[0].WindSpeedMps), MapY(0.0)), isFilled: true, isClosed: true);
                foreach (var p in pts)
                {
                    ctx.LineTo(new Point(MapX(p.WindSpeedMps), MapY(p.PowerMw)), isStroked: false, isSmoothJoin: false);
                }
                ctx.LineTo(new Point(MapX(pts[^1].WindSpeedMps), MapY(0.0)), isStroked: false, isSmoothJoin: false);
            }
            areaGeom.Freeze();
            dc.DrawGeometry(nominalFillBrush, null, areaGeom);

            var lineGeom = new StreamGeometry();
            using (var ctx = lineGeom.Open())
            {
                ctx.BeginFigure(new Point(MapX(pts[0].WindSpeedMps), MapY(pts[0].PowerMw)), isFilled: false, isClosed: false);
                for (int i = 1; i < pts.Count; i++)
                {
                    ctx.LineTo(new Point(MapX(pts[i].WindSpeedMps), MapY(pts[i].PowerMw)), isStroked: true, isSmoothJoin: true);
                }
            }
            lineGeom.Freeze();
            dc.DrawGeometry(null, curvePen, lineGeom);
        }

        // Optional HWRT progressive taper line
        if (HwrtRampStartMps is double rs && HwrtFinalCutOutMps is double re && re > rs)
        {
            dc.DrawLine(hwrtCurvePen, new Point(MapX(rs), MapY(ratedMw)), new Point(MapX(re), MapY(0.0)));
            var hwrtLbl = MakeText($"HWRT {re:F0}", 9, skyBlueBrush, dpi, bold: true);
            dc.DrawText(hwrtLbl, new Point(Math.Min(padLeft + plotW - hwrtLbl.Width, MapX(rs) + 3), padTop + 2));
        }

        // Vertical envelope markers: Cut-In, Re-Cut-In, Cut-Out
        double xCutIn = MapX(cutIn);
        dc.DrawLine(cutInPen, new Point(xCutIn, padTop), new Point(xCutIn, padTop + plotH));
        dc.DrawText(MakeText($"In {cutIn:F0}", 8.5, mutedTextBrush, dpi), new Point(xCutIn + 3, padTop + 2));

        double xReCut = MapX(reCutIn);
        dc.DrawLine(reCutInPen, new Point(xReCut, padTop), new Point(xReCut, padTop + plotH));

        double xCutOut = MapX(cutOut);
        dc.DrawLine(cutOutPen, new Point(xCutOut, padTop), new Point(xCutOut, padTop + plotH));
        var cutLbl = MakeText($"Out {cutOut:F0}", 8.5, criticalBrush, dpi);
        dc.DrawText(cutLbl, new Point(Math.Max(padLeft + 2, xCutOut - cutLbl.Width - 3), padTop + 2));

        // Active Rating / Boost / Derate Ceiling Line (only when != 100%)
        if (Math.Abs(DerateCapPct - 100.0) >= 0.5)
        {
            double capMw = ratedMw * (DerateCapPct / 100.0);
            double yCap = MapY(capMw);
            bool isBoost = DerateCapPct > 100.0;
            dc.DrawLine(isBoost ? boostLinePen : capLinePen, new Point(padLeft, yCap), new Point(padLeft + plotW, yCap));
            var capLbl = MakeText(
                isBoost ? $"BOOST {DerateCapPct:F0}% ({capMw:F2} MW)" : $"CAP {DerateCapPct:F0}% ({capMw:F2} MW)",
                9,
                isBoost ? skyBlueBrush : nominalBrush,
                dpi,
                bold: true);
            dc.DrawText(capLbl, new Point(padLeft + 6, Math.Max(padTop + 1, yCap - capLbl.Height - 2)));
        }

        if (ThermalDerateActive)
        {
            var thLbl = MakeText("THERMAL DERATE ACTIVE", 9, criticalBrush, dpi, bold: true);
            dc.DrawText(thLbl, new Point(padLeft + plotW - thLbl.Width - 4, padTop + 14));
        }

        // Live Operating Point Crosshair & Dot
        double dotX = MapX(LocalWindMps);
        double dotY = MapY(ActivePowerMw);
        dc.DrawLine(crosshairPen, new Point(dotX, padTop), new Point(dotX, padTop + plotH));
        dc.DrawLine(crosshairPen, new Point(padLeft, dotY), new Point(padLeft + plotW, dotY));

        Brush dotBrush = OperatingDotBrush ?? nominalBrush;
        dc.DrawEllipse(Freeze(Color.FromArgb(55, nominalFillColor.R, nominalFillColor.G, nominalFillColor.B)), null, new Point(dotX, dotY), 9.0, 9.0);
        dc.DrawEllipse(dotBrush, dotOutlinePen, new Point(dotX, dotY), 4.8, 4.8);

        // Live operating point pill readout
        var liveTxt = MakeText($"LIVE {LocalWindMps:F1} m/s → {ActivePowerMw:F2} MW", 9.5, brightTextBrush, dpi, bold: true);
        double lblX = dotX + 10 + liveTxt.Width > padLeft + plotW ? dotX - liveTxt.Width - 10 : dotX + 10;
        double lblY = Math.Clamp(dotY - liveTxt.Height - 6, padTop + 14, padTop + plotH - liveTxt.Height - 4);
        dc.DrawRectangle(pillBgBrush, axisPen, new Rect(lblX - 4, lblY - 2, liveTxt.Width + 8, liveTxt.Height + 4));
        dc.DrawText(liveTxt, new Point(lblX, lblY));
    }

    private static IReadOnlyList<PowerCurvePoint> BuildCurvePoints(
        TurbineModelPreset? preset,
        double ratedMw,
        double cutIn,
        double ratedWind,
        double cutOut)
    {
        if (preset is not null && preset.PowerCurvePoints.Count >= 2)
        {
            return preset.PowerCurvePoints;
        }

        return
        [
            new(0.0, 0.0),
            new(cutIn, 0.02 * ratedMw),
            new((cutIn + ratedWind) * 0.5, 0.42 * ratedMw),
            new(ratedWind, ratedMw),
            new(cutOut, ratedMw),
            new(cutOut + 0.1, 0.0)
        ];
    }

    private static FormattedText MakeText(string text, double size, Brush brush, double dpi, bool bold = false) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            bold ? MonoBoldTypeface : MonoTypeface, size, brush, dpi);

    private static SolidColorBrush Freeze(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }

    private static Pen FreezePen(Color color, double thickness, DashStyle? dash = null)
    {
        var p = new Pen(Freeze(color), thickness);
        if (dash is not null) p.DashStyle = dash;
        p.Freeze();
        return p;
    }
}
