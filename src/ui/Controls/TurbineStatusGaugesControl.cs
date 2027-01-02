using System.Globalization;
using System.Windows;
using System.Windows.Media;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.Controls;

/// <summary>
/// Lightweight static vector instrument gauges for the TurbineDetailWindow Status Readout rail (BL-166 Rev 13).
/// Zero animations, zero timers, dual-theme parity, and quiet neutral COMMS_LOSS '---' masking.
/// </summary>
public sealed class TurbineMiniRadialGaugeControl : FrameworkElement
{
    private static readonly Typeface ConsolasBold = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    private static readonly Typeface ConsolasNormal = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    private LinearSlewChannel _valChannel;
    private readonly GaugeAnimationDriver _driver;
    private bool _themeSubscribed;
    private Window? _hostWindow;

    public static readonly DependencyProperty UnitKeyProperty = DependencyProperty.Register(
        nameof(UnitKey), typeof(string), typeof(TurbineMiniRadialGaugeControl),
        new FrameworkPropertyMetadata(null, OnUnitKeyChanged));

    public static readonly DependencyProperty SimulationSpeedMultiplierProperty = DependencyProperty.Register(
        nameof(SimulationSpeedMultiplier), typeof(int), typeof(TurbineMiniRadialGaugeControl),
        new FrameworkPropertyMetadata(1, OnSpeedChanged));

    public static readonly DependencyProperty IsSimulationPausedProperty = DependencyProperty.Register(
        nameof(IsSimulationPaused), typeof(bool), typeof(TurbineMiniRadialGaugeControl),
        new FrameworkPropertyMetadata(false, OnPausedChanged));

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(TurbineMiniRadialGaugeControl),
        new FrameworkPropertyMetadata(0.0, OnValueChanged));

    public static readonly DependencyProperty MaxValueProperty = DependencyProperty.Register(
        nameof(MaxValue), typeof(double), typeof(TurbineMiniRadialGaugeControl),
        new FrameworkPropertyMetadata(20.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CutInValueProperty = DependencyProperty.Register(
        nameof(CutInValue), typeof(double?), typeof(TurbineMiniRadialGaugeControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty RatedValueProperty = DependencyProperty.Register(
        nameof(RatedValue), typeof(double?), typeof(TurbineMiniRadialGaugeControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CutOutValueProperty = DependencyProperty.Register(
        nameof(CutOutValue), typeof(double?), typeof(TurbineMiniRadialGaugeControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsCommsLossProperty = DependencyProperty.Register(
        nameof(IsCommsLoss), typeof(bool), typeof(TurbineMiniRadialGaugeControl),
        new FrameworkPropertyMetadata(false, OnCommsLossChanged));

    public TurbineMiniRadialGaugeControl()
    {
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        _driver = new GaugeAnimationDriver(this, dt =>
            !IsCommsLoss && !IsSimulationPaused && _valChannel.Step(dt, isCircularAngle: false));
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_themeSubscribed)
        {
            ScadaThemeManager.ThemeChanged += OnThemeChanged;
            _themeSubscribed = true;
        }
        var win = Window.GetWindow(this);
        if (!ReferenceEquals(_hostWindow, win))
        {
            if (_hostWindow is not null) _hostWindow.Closed -= OnHostWindowClosed;
            _hostWindow = win;
            if (_hostWindow is not null) _hostWindow.Closed += OnHostWindowClosed;
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => DetachSubscriptions();

    private void OnHostWindowClosed(object? sender, EventArgs e) => DetachSubscriptions();

    private void DetachSubscriptions()
    {
        if (_themeSubscribed)
        {
            ScadaThemeManager.ThemeChanged -= OnThemeChanged;
            _themeSubscribed = false;
        }
        if (_hostWindow is not null)
        {
            _hostWindow.Closed -= OnHostWindowClosed;
            _hostWindow = null;
        }
        _driver.Stop();
    }

    public string? UnitKey { get => (string?)GetValue(UnitKeyProperty); set => SetValue(UnitKeyProperty, value); }
    public int SimulationSpeedMultiplier { get => (int)GetValue(SimulationSpeedMultiplierProperty); set => SetValue(SimulationSpeedMultiplierProperty, value); }
    public bool IsSimulationPaused { get => (bool)GetValue(IsSimulationPausedProperty); set => SetValue(IsSimulationPausedProperty, value); }
    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double MaxValue { get => (double)GetValue(MaxValueProperty); set => SetValue(MaxValueProperty, value); }
    public double? CutInValue { get => (double?)GetValue(CutInValueProperty); set => SetValue(CutInValueProperty, value); }
    public double? RatedValue { get => (double?)GetValue(RatedValueProperty); set => SetValue(RatedValueProperty, value); }
    public double? CutOutValue { get => (double?)GetValue(CutOutValueProperty); set => SetValue(CutOutValueProperty, value); }
    public bool IsCommsLoss { get => (bool)GetValue(IsCommsLossProperty); set => SetValue(IsCommsLossProperty, value); }

    private static void OnUnitKeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctl = (TurbineMiniRadialGaugeControl)d;
        ctl._valChannel.Reset();
        ctl.InvalidateVisual();
    }

    private static void OnSpeedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctl = (TurbineMiniRadialGaugeControl)d;
        ctl._valChannel.RescaleMaxRemainingDuration(LinearSlewChannel.ComputeRadialSlewDurationSeconds(ctl.SimulationSpeedMultiplier));
    }

    private static void OnPausedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctl = (TurbineMiniRadialGaugeControl)d;
        if (ctl.IsSimulationPaused) ctl._driver.Stop();
        else if (!ctl.IsCommsLoss && ctl._valChannel.IsInitialized && Math.Abs(ctl._valChannel.SignedRemaining) > SmoothedChannel.DefaultLinearEpsilon)
            ctl._driver.EnsureRunning();
    }

    private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctl = (TurbineMiniRadialGaugeControl)d;
        // During COMMS_LOSS, snap only once on initial late-open bind; keep needle frozen against live telemetry thereafter (BL-199).
        if (ctl.IsCommsLoss)
        {
            if (ctl._valChannel.IsInitialized) return;
            ctl._valChannel.SetTarget((double)e.NewValue, 0.0, isCircularAngle: false, snapImmediately: true);
            ctl.InvalidateVisual();
            return;
        }
        bool snap = !ctl._driver.CanAnimate;
        double dur = LinearSlewChannel.ComputeRadialSlewDurationSeconds(ctl.SimulationSpeedMultiplier);
        bool anim = ctl._valChannel.SetTarget((double)e.NewValue, dur, isCircularAngle: false, snapImmediately: snap);
        ctl.InvalidateVisual();
        if (anim && !ctl.IsSimulationPaused) ctl._driver.EnsureRunning();
    }

    private static void OnCommsLossChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctl = (TurbineMiniRadialGaugeControl)d;
        if (ctl.IsCommsLoss)
        {
            ctl._driver.Stop();
        }
        else
        {
            bool snap = !ctl._driver.CanAnimate;
            double dur = LinearSlewChannel.ComputeRadialSlewDurationSeconds(ctl.SimulationSpeedMultiplier);
            bool anim = ctl._valChannel.SetTarget(ctl.Value, dur, isCircularAngle: false, snapImmediately: snap);
            if (anim && !ctl.IsSimulationPaused) ctl._driver.EnsureRunning();
        }
        ctl.InvalidateVisual();
    }

    private void OnThemeChanged(UiThemeMode _) =>
        UiDispatcher.Marshal(Dispatcher, InvalidateVisual);

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 20 || h < 20) return;

        var p = ScadaThemeManager.CurrentPalette;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        double scale = Math.Min(w / 116.0, h / 76.0);
        double ox = (w - (116.0 * scale)) * 0.5;
        double oy = (h - (76.0 * scale)) * 0.5;

        dc.PushTransform(new TranslateTransform(ox, oy));
        dc.PushTransform(new ScaleTransform(scale, scale));

        const double cx = 58.0;
        const double cy = 45.0;
        const double r = 33.5;
        const double startDeg = -125.0;
        const double sweepDeg = 250.0;

        static Point ToXY(double rad, double deg)
        {
            double a = (deg - 90.0) * Math.PI / 180.0;
            return new Point(cx + rad * Math.Cos(a), cy + rad * Math.Sin(a));
        }

        static StreamGeometry ArcGeo(double deg1, double deg2, double rad)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(ToXY(rad, deg1), false, false);
                ctx.ArcTo(ToXY(rad, deg2), new Size(rad, rad), 0.0, Math.Abs(deg2 - deg1) > 180.0, SweepDirection.Clockwise, true, false);
            }
            g.Freeze();
            return g;
        }

        var bgArcPen = MakePen(p.BorderGrid, 5.5);
        dc.DrawGeometry(null, bgArcPen, ArcGeo(startDeg, startDeg + sweepDeg, r));

        if (IsCommsLoss)
        {
            double frozenMax = Math.Max(0.001, MaxValue);
            double frozenVal = _valChannel.IsInitialized ? _valChannel.Current : Value;
            double frozenRatio = Math.Clamp(frozenVal / frozenMax, 0.0, 1.0);
            double frozenDeg = startDeg + (frozenRatio * sweepDeg);
            dc.DrawLine(MakePen(p.TextMuted, 1.8, PenLineCap.Round), new Point(cx, cy), ToXY(r - 4.2, frozenDeg));
            dc.DrawEllipse(p.BgPanel, MakePen(p.TextMuted, 1.4), new Point(cx, cy), 3.4, 3.4);
            dc.Pop();
            dc.Pop();
            return;
        }

        double maxV = Math.Max(0.001, MaxValue);
        double shownVal = _valChannel.IsInitialized && _driver.CanAnimate ? _valChannel.Current : Value;
        double ratio = Math.Clamp(shownVal / maxV, 0.0, 1.0);
        double valDeg = startDeg + (ratio * sweepDeg);

        var minorTickPen = MakePen(p.TextMuted, 0.8);
        var majorTickPen = MakePen(p.TextMuted, 1.2);
        for (int i = 0; i <= 6; i++)
        {
            double d = startDeg + (i / 6.0) * sweepDeg;
            dc.DrawLine(i % 3 == 0 ? majorTickPen : minorTickPen, ToXY(r + 3.5, d), ToXY(r + 6.5, d));
        }

        if (ratio > 0.005)
        {
            dc.DrawGeometry(null, MakePen(p.AccentSteel, 5.5), ArcGeo(startDeg, valDeg, r));
        }

        // Optional cut-in / rated / cut-out rim markers (for Wind Speed gauge)
        var zonePen = MakePen(p.TextSecondary, 1.2);
        foreach (double? z in new[] { CutInValue, RatedValue, CutOutValue })
        {
            if (z.HasValue && z.Value > 0 && z.Value < maxV)
            {
                double zd = startDeg + (z.Value / maxV) * sweepDeg;
                dc.DrawLine(zonePen, ToXY(r - 3.8, zd), ToXY(r + 3.8, zd));
            }
        }

        var needlePen = MakePen(p.TextPrimary, 2.0, PenLineCap.Round);
        dc.DrawLine(needlePen, new Point(cx, cy), ToXY(r - 4.2, valDeg));
        dc.DrawEllipse(p.BgPanel, MakePen(p.AccentSteel, 1.5), new Point(cx, cy), 3.4, 3.4);

        dc.Pop();
        dc.Pop();
    }

    internal static void DrawCenteredText(DrawingContext dc, string text, double cx, double cy, Typeface tf, double size, Brush brush, double dpi)
    {
        var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, size, brush, dpi);
        dc.DrawText(ft, new Point(cx - (ft.Width * 0.5), cy - (ft.Height * 0.5)));
    }

    internal static Pen MakePen(Brush brush, double thickness, PenLineCap cap = PenLineCap.Flat, DashStyle? dash = null)
    {
        var pen = new Pen(brush, thickness) { StartLineCap = cap, EndLineCap = cap, DashStyle = dash ?? DashStyles.Solid };
        pen.Freeze();
        return pen;
    }

    internal static void DrawTriangle(DrawingContext dc, Brush? fill, Pen? pen, Point a, Point b, Point c)
    {
        var tri = new StreamGeometry();
        using (var ctx = tri.Open())
        {
            ctx.BeginFigure(a, fill is not null, true);
            ctx.LineTo(b, true, false);
            ctx.LineTo(c, true, false);
        }
        tri.Freeze();
        dc.DrawGeometry(fill, pen, tri);
    }
}

public sealed class TurbineMiniYawCompassControl : FrameworkElement
{
    private static readonly Typeface ConsolasBold = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    private LinearSlewChannel _yawChannel;
    private LinearSlewChannel _windChannel;
    private LinearSlewChannel _cmdYawChannel;
    private readonly GaugeAnimationDriver _driver;
    private bool _themeSubscribed;
    private Window? _hostWindow;

    public static readonly DependencyProperty UnitKeyProperty = DependencyProperty.Register(
        nameof(UnitKey), typeof(string), typeof(TurbineMiniYawCompassControl),
        new FrameworkPropertyMetadata(null, OnUnitKeyChanged));

    public static readonly DependencyProperty SimulationSpeedMultiplierProperty = DependencyProperty.Register(
        nameof(SimulationSpeedMultiplier), typeof(int), typeof(TurbineMiniYawCompassControl),
        new FrameworkPropertyMetadata(1, OnSpeedChanged));

    public static readonly DependencyProperty IsSimulationPausedProperty = DependencyProperty.Register(
        nameof(IsSimulationPaused), typeof(bool), typeof(TurbineMiniYawCompassControl),
        new FrameworkPropertyMetadata(false, OnPausedChanged));

    public static readonly DependencyProperty YawAzimuthDegProperty = DependencyProperty.Register(
        nameof(YawAzimuthDeg), typeof(double), typeof(TurbineMiniYawCompassControl),
        new FrameworkPropertyMetadata(0.0, OnYawChanged));

    public static readonly DependencyProperty WindDirectionDegProperty = DependencyProperty.Register(
        nameof(WindDirectionDeg), typeof(double), typeof(TurbineMiniYawCompassControl),
        new FrameworkPropertyMetadata(0.0, OnWindChanged));

    public static readonly DependencyProperty CommandedYawDegProperty = DependencyProperty.Register(
        nameof(CommandedYawDeg), typeof(double?), typeof(TurbineMiniYawCompassControl),
        new FrameworkPropertyMetadata(null, OnCmdYawChanged));

    public static readonly DependencyProperty YawSystemStateProperty = DependencyProperty.Register(
        nameof(YawSystemState), typeof(string), typeof(TurbineMiniYawCompassControl),
        new FrameworkPropertyMetadata("Holding", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CableTwistTurnsProperty = DependencyProperty.Register(
        nameof(CableTwistTurns), typeof(double), typeof(TurbineMiniYawCompassControl),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsUntwistRealigningProperty = DependencyProperty.Register(
        nameof(IsUntwistRealigning), typeof(bool), typeof(TurbineMiniYawCompassControl),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsCommsLossProperty = DependencyProperty.Register(
        nameof(IsCommsLoss), typeof(bool), typeof(TurbineMiniYawCompassControl),
        new FrameworkPropertyMetadata(false, OnCommsLossChanged));

    public TurbineMiniYawCompassControl()
    {
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        _driver = new GaugeAnimationDriver(this, StepAnimation);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_themeSubscribed)
        {
            ScadaThemeManager.ThemeChanged += OnThemeChanged;
            _themeSubscribed = true;
        }
        var win = Window.GetWindow(this);
        if (!ReferenceEquals(_hostWindow, win))
        {
            if (_hostWindow is not null) _hostWindow.Closed -= OnHostWindowClosed;
            _hostWindow = win;
            if (_hostWindow is not null) _hostWindow.Closed += OnHostWindowClosed;
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => DetachSubscriptions();

    private void OnHostWindowClosed(object? sender, EventArgs e) => DetachSubscriptions();

    private void DetachSubscriptions()
    {
        if (_themeSubscribed)
        {
            ScadaThemeManager.ThemeChanged -= OnThemeChanged;
            _themeSubscribed = false;
        }
        if (_hostWindow is not null)
        {
            _hostWindow.Closed -= OnHostWindowClosed;
            _hostWindow = null;
        }
        _driver.Stop();
    }

    public string? UnitKey { get => (string?)GetValue(UnitKeyProperty); set => SetValue(UnitKeyProperty, value); }
    public int SimulationSpeedMultiplier { get => (int)GetValue(SimulationSpeedMultiplierProperty); set => SetValue(SimulationSpeedMultiplierProperty, value); }
    public bool IsSimulationPaused { get => (bool)GetValue(IsSimulationPausedProperty); set => SetValue(IsSimulationPausedProperty, value); }
    public double YawAzimuthDeg { get => (double)GetValue(YawAzimuthDegProperty); set => SetValue(YawAzimuthDegProperty, value); }
    public double WindDirectionDeg { get => (double)GetValue(WindDirectionDegProperty); set => SetValue(WindDirectionDegProperty, value); }
    public double? CommandedYawDeg { get => (double?)GetValue(CommandedYawDegProperty); set => SetValue(CommandedYawDegProperty, value); }
    public string YawSystemState { get => (string)GetValue(YawSystemStateProperty); set => SetValue(YawSystemStateProperty, value); }
    public double CableTwistTurns { get => (double)GetValue(CableTwistTurnsProperty); set => SetValue(CableTwistTurnsProperty, value); }
    public bool IsUntwistRealigning { get => (bool)GetValue(IsUntwistRealigningProperty); set => SetValue(IsUntwistRealigningProperty, value); }
    public bool IsCommsLoss { get => (bool)GetValue(IsCommsLossProperty); set => SetValue(IsCommsLossProperty, value); }

    private static void OnUnitKeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctl = (TurbineMiniYawCompassControl)d;
        ctl._yawChannel.Reset();
        ctl._windChannel.Reset();
        ctl._cmdYawChannel.Reset();
        ctl.InvalidateVisual();
    }

    private static void OnSpeedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctl = (TurbineMiniYawCompassControl)d;
        double maxSec = LinearSlewChannel.ComputeTickIntervalSeconds(ctl.SimulationSpeedMultiplier);
        ctl._yawChannel.RescaleMaxRemainingDuration(maxSec);
        ctl._windChannel.RescaleMaxRemainingDuration(maxSec);
        ctl._cmdYawChannel.RescaleMaxRemainingDuration(maxSec);
    }

    private static void OnPausedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctl = (TurbineMiniYawCompassControl)d;
        if (ctl.IsSimulationPaused) ctl._driver.Stop();
        else if (!ctl.IsCommsLoss && (Math.Abs(ctl._yawChannel.SignedRemaining) > SmoothedChannel.DefaultAngleEpsilonDeg
            || Math.Abs(ctl._windChannel.SignedRemaining) > SmoothedChannel.DefaultAngleEpsilonDeg
            || (ctl._cmdYawChannel.IsInitialized && Math.Abs(ctl._cmdYawChannel.SignedRemaining) > SmoothedChannel.DefaultAngleEpsilonDeg)))
            ctl._driver.EnsureRunning();
    }

    private static void OnYawChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctl = (TurbineMiniYawCompassControl)d;
        double next = (double)e.NewValue;
        if (ctl.IsCommsLoss)
        {
            if (ctl._yawChannel.IsInitialized) return;
            ctl._yawChannel.SetTarget(next, 0.0, isCircularAngle: true, snapImmediately: true);
            ctl.InvalidateVisual();
            return;
        }
        bool snap = !ctl._driver.CanAnimate;
        int forcedDir = string.Equals(ctl.YawSystemState, "Untwist", StringComparison.OrdinalIgnoreCase)
            && !ctl.IsUntwistRealigning
            && Math.Abs(ctl.CableTwistTurns) >= 0.005
            ? (ctl.CableTwistTurns >= 0.0 ? -1 : 1)
            : 0;
        double absDelta = Math.Abs(ctl._yawChannel.PeekSignedDelta(next, isCircularAngle: true, forcedDirection: forcedDir));
        double dur = LinearSlewChannel.ComputeYawSlewDurationSeconds(absDelta, ctl.SimulationSpeedMultiplier);
        bool anim = ctl._yawChannel.SetTarget(next, dur, isCircularAngle: true, snapImmediately: snap, forcedDirection: forcedDir);
        ctl.InvalidateVisual();
        if (anim && !ctl.IsSimulationPaused) ctl._driver.EnsureRunning();
    }

    private static void OnWindChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctl = (TurbineMiniYawCompassControl)d;
        double next = (double)e.NewValue;
        if (ctl.IsCommsLoss)
        {
            if (ctl._windChannel.IsInitialized) return;
            ctl._windChannel.SetTarget(next, 0.0, isCircularAngle: true, snapImmediately: true);
            ctl.InvalidateVisual();
            return;
        }
        bool snap = !ctl._driver.CanAnimate;
        double absDelta = Math.Abs(ctl._windChannel.PeekSignedDelta(next, isCircularAngle: true));
        double dur = LinearSlewChannel.ComputeYawSlewDurationSeconds(absDelta, ctl.SimulationSpeedMultiplier);
        bool anim = ctl._windChannel.SetTarget(next, dur, isCircularAngle: true, snapImmediately: snap);
        ctl.InvalidateVisual();
        if (anim && !ctl.IsSimulationPaused) ctl._driver.EnsureRunning();
    }

    private static void OnCmdYawChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctl = (TurbineMiniYawCompassControl)d;
        double? next = (double?)e.NewValue;
        if (ctl.IsCommsLoss)
        {
            if (!next.HasValue || ctl._cmdYawChannel.IsInitialized) return;
            ctl._cmdYawChannel.SetTarget(next.Value, 0.0, isCircularAngle: true, snapImmediately: true);
            ctl.InvalidateVisual();
            return;
        }
        if (!next.HasValue)
        {
            ctl._cmdYawChannel.Reset();
            ctl.InvalidateVisual();
            return;
        }
        bool snap = !ctl._driver.CanAnimate;
        double absDelta = Math.Abs(ctl._cmdYawChannel.PeekSignedDelta(next.Value, isCircularAngle: true));
        double dur = LinearSlewChannel.ComputeYawSlewDurationSeconds(absDelta, ctl.SimulationSpeedMultiplier);
        bool anim = ctl._cmdYawChannel.SetTarget(next.Value, dur, isCircularAngle: true, snapImmediately: snap);
        ctl.InvalidateVisual();
        if (anim && !ctl.IsSimulationPaused) ctl._driver.EnsureRunning();
    }

    private static void OnCommsLossChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctl = (TurbineMiniYawCompassControl)d;
        if (ctl.IsCommsLoss)
        {
            ctl._driver.Stop();
        }
        else
        {
            bool snap = !ctl._driver.CanAnimate;
            double yd = Math.Abs(ctl._yawChannel.PeekSignedDelta(ctl.YawAzimuthDeg, isCircularAngle: true));
            bool a = ctl._yawChannel.SetTarget(ctl.YawAzimuthDeg, LinearSlewChannel.ComputeYawSlewDurationSeconds(yd, ctl.SimulationSpeedMultiplier), isCircularAngle: true, snapImmediately: snap);
            double wd = Math.Abs(ctl._windChannel.PeekSignedDelta(ctl.WindDirectionDeg, isCircularAngle: true));
            bool b = ctl._windChannel.SetTarget(ctl.WindDirectionDeg, LinearSlewChannel.ComputeYawSlewDurationSeconds(wd, ctl.SimulationSpeedMultiplier), isCircularAngle: true, snapImmediately: snap);
            bool c = false;
            if (ctl.CommandedYawDeg.HasValue)
            {
                double cd = Math.Abs(ctl._cmdYawChannel.PeekSignedDelta(ctl.CommandedYawDeg.Value, isCircularAngle: true));
                c = ctl._cmdYawChannel.SetTarget(ctl.CommandedYawDeg.Value, LinearSlewChannel.ComputeYawSlewDurationSeconds(cd, ctl.SimulationSpeedMultiplier), isCircularAngle: true, snapImmediately: snap);
            }
            else
            {
                ctl._cmdYawChannel.Reset();
            }
            if ((a || b || c) && !ctl.IsSimulationPaused) ctl._driver.EnsureRunning();
        }
        ctl.InvalidateVisual();
    }

    private bool StepAnimation(double dtSeconds)
    {
        if (IsCommsLoss || IsSimulationPaused) return false;
        bool a = _yawChannel.Step(dtSeconds, isCircularAngle: true);
        bool b = _windChannel.Step(dtSeconds, isCircularAngle: true);
        bool c = _cmdYawChannel.IsInitialized && _cmdYawChannel.Step(dtSeconds, isCircularAngle: true);
        return a || b || c;
    }

    private void OnThemeChanged(UiThemeMode _) =>
        UiDispatcher.Marshal(Dispatcher, InvalidateVisual);

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 20 || h < 20) return;

        var p = ScadaThemeManager.CurrentPalette;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        double scale = Math.Min(w / 116.0, h / 76.0);
        double ox = (w - (116.0 * scale)) * 0.5;
        double oy = (h - (76.0 * scale)) * 0.5;

        dc.PushTransform(new TranslateTransform(ox, oy));
        dc.PushTransform(new ScaleTransform(scale, scale));

        const double cx = 58.0;
        const double cy = 38.0;
        const double r = 33.5;

        dc.DrawEllipse(null, TurbineMiniRadialGaugeControl.MakePen(p.BorderMajor, 1.2), new Point(cx, cy), r, r);
        TurbineMiniRadialGaugeControl.DrawCenteredText(dc, "N", cx, cy - r + 7.5, ConsolasBold, 7.5, IsCommsLoss ? p.TextMuted : p.TextHdr, dpi);

        if (IsCommsLoss)
        {
            double frozenYaw = _yawChannel.IsInitialized ? _yawChannel.Current : YawAzimuthDeg;
            dc.PushTransform(new TranslateTransform(cx, cy));
            dc.PushTransform(new RotateTransform(frozenYaw));
            dc.DrawLine(TurbineMiniRadialGaugeControl.MakePen(p.TextMuted, 2.6, PenLineCap.Round), new Point(0, 10.0), new Point(0, -18.0));
            TurbineMiniRadialGaugeControl.DrawTriangle(dc, p.TextMuted, null, new Point(0, -23.0), new Point(-3.5, -16.0), new Point(3.5, -16.0));
            dc.Pop();
            dc.Pop();
            dc.Pop();
            dc.Pop();
            return;
        }

        double drawYaw = _yawChannel.IsInitialized && _driver.CanAnimate ? _yawChannel.Current : YawAzimuthDeg;
        double drawWind = _windChannel.IsInitialized && _driver.CanAnimate ? _windChannel.Current : WindDirectionDeg;
        double? drawCmd = CommandedYawDeg.HasValue
            ? (_cmdYawChannel.IsInitialized && _driver.CanAnimate ? _cmdYawChannel.Current : CommandedYawDeg.Value)
            : null;

        var gridPen = TurbineMiniRadialGaugeControl.MakePen(p.BorderGrid, 0.7);
        dc.DrawLine(gridPen, new Point(cx, cy - r + 12.0), new Point(cx, cy + r - 5.5));
        dc.DrawLine(gridPen, new Point(cx - r + 5.5, cy), new Point(cx + r - 5.5, cy));

        var cardPen = TurbineMiniRadialGaugeControl.MakePen(p.TextSecondary, 1.2);
        var tickPen = TurbineMiniRadialGaugeControl.MakePen(p.BorderMinor, 0.8);
        for (int deg = 0; deg < 360; deg += 30)
        {
            bool isCard = deg % 90 == 0;
            dc.PushTransform(new TranslateTransform(cx, cy));
            dc.PushTransform(new RotateTransform(deg));
            dc.DrawLine(isCard ? cardPen : tickPen, new Point(0, -r), new Point(0, -(r - (isCard ? 5.0 : 3.0))));
            dc.Pop();
            dc.Pop();
        }

        // Commanded yaw inner blue arrow with clear radial tail stem (strictly inside rim)
        if (drawCmd.HasValue)
        {
            dc.PushTransform(new TranslateTransform(cx, cy));
            dc.PushTransform(new RotateTransform(drawCmd.Value));
            dc.DrawLine(TurbineMiniRadialGaugeControl.MakePen(p.AccentSteel, 1.6), new Point(0, -(r - 0.5)), new Point(0, -(r - 4.5)));
            TurbineMiniRadialGaugeControl.DrawTriangle(dc, p.AccentSteel, null, new Point(0, -(r - 9.0)), new Point(-3.4, -(r - 4.5)), new Point(3.4, -(r - 4.5)));
            dc.Pop();
            dc.Pop();
        }

        // Curved turn-direction arrow with trailing stem arc on Untwist or Moving
        int turnDir = TurbineYawCompassControl.ResolveTurnDirection(YawSystemState, drawYaw, drawCmd, CableTwistTurns, IsUntwistRealigning, drawWind);
        if (turnDir != 0)
        {
            bool clockwise = turnDir > 0;
            double s = clockwise ? 1.0 : -1.0;
            const double ar = 24.0;
            static Point ArcPt(double deg, double radius)
            {
                double rad = deg * Math.PI / 180.0;
                return new Point(radius * Math.Sin(rad), -radius * Math.Cos(rad));
            }
            var sweep = clockwise ? SweepDirection.Clockwise : SweepDirection.Counterclockwise;
            dc.PushTransform(new TranslateTransform(cx, cy));
            dc.PushTransform(new RotateTransform(drawYaw));

            var trailGeo = new StreamGeometry();
            using (var ctx = trailGeo.Open())
            {
                ctx.BeginFigure(ArcPt(s * 16.0, ar), false, false);
                ctx.ArcTo(ArcPt(s * 62.0, ar), new Size(ar, ar), 0.0, false, sweep, true, false);
            }
            trailGeo.Freeze();
            dc.DrawGeometry(null, TurbineMiniRadialGaugeControl.MakePen(p.AccentSteel, 1.8), trailGeo);

            dc.PushTransform(new RotateTransform(s * 62.0));
            if (clockwise)
                TurbineMiniRadialGaugeControl.DrawTriangle(dc, p.AccentSteel, null, new Point(4.8, -ar), new Point(-2.8, -ar - 3.4), new Point(-2.8, -ar + 3.4));
            else
                TurbineMiniRadialGaugeControl.DrawTriangle(dc, p.AccentSteel, null, new Point(-4.8, -ar), new Point(2.8, -ar - 3.4), new Point(2.8, -ar + 3.4));
            dc.Pop();
            dc.Pop();
            dc.Pop();
        }

        // Nacelle green arrow
        dc.PushTransform(new TranslateTransform(cx, cy));
        dc.PushTransform(new RotateTransform(drawYaw));
        var body = new StreamGeometry();
        using (var ctx = body.Open())
        {
            ctx.BeginFigure(new Point(-5.5, -17.0), true, true);
            ctx.LineTo(new Point(5.5, -17.0), true, false);
            ctx.LineTo(new Point(4.0, 9.0), true, false);
            ctx.LineTo(new Point(-4.0, 9.0), true, false);
        }
        body.Freeze();
        dc.DrawGeometry(p.AccentNomBg, TurbineMiniRadialGaugeControl.MakePen(p.AccentNominal, 1.3), body);
        dc.DrawLine(TurbineMiniRadialGaugeControl.MakePen(p.AccentNominal, 2.6), new Point(-16.5, -17.0), new Point(16.5, -17.0));
        TurbineMiniRadialGaugeControl.DrawTriangle(dc, p.AccentNominal, null, new Point(0, -23.5), new Point(-3.6, -17.0), new Point(3.6, -17.0));
        dc.Pop();
        dc.Pop();

        dc.DrawEllipse(p.BgWell, TurbineMiniRadialGaugeControl.MakePen(p.AccentNominal, 1.2), new Point(cx, cy), 3.0, 3.0);

        dc.Pop();
        dc.Pop();
    }
}

public sealed class TurbineMiniPitchGaugeControl : FrameworkElement
{
    private static readonly Typeface ConsolasBold = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    private static readonly Typeface ConsolasNormal = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly DashStyle MiniPitchDashStyle = ScadaThemePalette.FreezeDashStyle(2.5, 2.5);
    private static readonly Geometry MiniAirfoilGeometry = BuildMiniAirfoilGeometry();

    private static Geometry BuildMiniAirfoilGeometry()
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(0.0, -24.0), isFilled: true, isClosed: true);
            ctx.BezierTo(new Point(8.6, -22.0), new Point(9.4, -5.8), new Point(5.0, 9.8), isStroked: true, isSmoothJoin: true);
            ctx.LineTo(new Point(0.0, 19.8), isStroked: true, isSmoothJoin: false);
            ctx.LineTo(new Point(-2.7, 9.8), isStroked: true, isSmoothJoin: true);
            ctx.BezierTo(new Point(-4.4, -5.8), new Point(-4.9, -22.0), new Point(0.0, -24.0), isStroked: true, isSmoothJoin: true);
        }
        geo.Freeze();
        return geo;
    }

    private LinearSlewChannel _pitchChannel;
    private readonly GaugeAnimationDriver _driver;
    private bool _themeSubscribed;
    private Window? _hostWindow;

    public static readonly DependencyProperty UnitKeyProperty = DependencyProperty.Register(
        nameof(UnitKey), typeof(string), typeof(TurbineMiniPitchGaugeControl),
        new FrameworkPropertyMetadata(null, OnUnitKeyChanged));

    public static readonly DependencyProperty SimulationSpeedMultiplierProperty = DependencyProperty.Register(
        nameof(SimulationSpeedMultiplier), typeof(int), typeof(TurbineMiniPitchGaugeControl),
        new FrameworkPropertyMetadata(1, OnSpeedChanged));

    public static readonly DependencyProperty IsSimulationPausedProperty = DependencyProperty.Register(
        nameof(IsSimulationPaused), typeof(bool), typeof(TurbineMiniPitchGaugeControl),
        new FrameworkPropertyMetadata(false, OnPausedChanged));

    public static readonly DependencyProperty PitchAngleDegProperty = DependencyProperty.Register(
        nameof(PitchAngleDeg), typeof(double), typeof(TurbineMiniPitchGaugeControl),
        new FrameworkPropertyMetadata(0.0, OnPitchChanged));

    public static readonly DependencyProperty IsFeatheredProperty = DependencyProperty.Register(
        nameof(IsFeathered), typeof(bool), typeof(TurbineMiniPitchGaugeControl),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsCommsLossProperty = DependencyProperty.Register(
        nameof(IsCommsLoss), typeof(bool), typeof(TurbineMiniPitchGaugeControl),
        new FrameworkPropertyMetadata(false, OnCommsLossChanged));

    public TurbineMiniPitchGaugeControl()
    {
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        _driver = new GaugeAnimationDriver(this, dt =>
            !IsCommsLoss && !IsSimulationPaused && _pitchChannel.Step(dt, isCircularAngle: false));
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_themeSubscribed)
        {
            ScadaThemeManager.ThemeChanged += OnThemeChanged;
            _themeSubscribed = true;
        }
        var win = Window.GetWindow(this);
        if (!ReferenceEquals(_hostWindow, win))
        {
            if (_hostWindow is not null) _hostWindow.Closed -= OnHostWindowClosed;
            _hostWindow = win;
            if (_hostWindow is not null) _hostWindow.Closed += OnHostWindowClosed;
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => DetachSubscriptions();

    private void OnHostWindowClosed(object? sender, EventArgs e) => DetachSubscriptions();

    private void DetachSubscriptions()
    {
        if (_themeSubscribed)
        {
            ScadaThemeManager.ThemeChanged -= OnThemeChanged;
            _themeSubscribed = false;
        }
        if (_hostWindow is not null)
        {
            _hostWindow.Closed -= OnHostWindowClosed;
            _hostWindow = null;
        }
        _driver.Stop();
    }

    public string? UnitKey { get => (string?)GetValue(UnitKeyProperty); set => SetValue(UnitKeyProperty, value); }
    public int SimulationSpeedMultiplier { get => (int)GetValue(SimulationSpeedMultiplierProperty); set => SetValue(SimulationSpeedMultiplierProperty, value); }
    public bool IsSimulationPaused { get => (bool)GetValue(IsSimulationPausedProperty); set => SetValue(IsSimulationPausedProperty, value); }
    public double PitchAngleDeg { get => (double)GetValue(PitchAngleDegProperty); set => SetValue(PitchAngleDegProperty, value); }
    public bool IsFeathered { get => (bool)GetValue(IsFeatheredProperty); set => SetValue(IsFeatheredProperty, value); }
    public bool IsCommsLoss { get => (bool)GetValue(IsCommsLossProperty); set => SetValue(IsCommsLossProperty, value); }

    private static void OnUnitKeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctl = (TurbineMiniPitchGaugeControl)d;
        ctl._pitchChannel.Reset();
        ctl.InvalidateVisual();
    }

    private static void OnSpeedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctl = (TurbineMiniPitchGaugeControl)d;
        ctl._pitchChannel.RescaleMaxRemainingDuration(LinearSlewChannel.ComputeTickIntervalSeconds(ctl.SimulationSpeedMultiplier));
    }

    private static void OnPausedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctl = (TurbineMiniPitchGaugeControl)d;
        if (ctl.IsSimulationPaused) ctl._driver.Stop();
        else if (!ctl.IsCommsLoss && ctl._pitchChannel.IsInitialized && Math.Abs(ctl._pitchChannel.SignedRemaining) > SmoothedChannel.DefaultLinearEpsilon)
            ctl._driver.EnsureRunning();
    }

    private static void OnPitchChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctl = (TurbineMiniPitchGaugeControl)d;
        double next = (double)e.NewValue;
        if (ctl.IsCommsLoss)
        {
            if (ctl._pitchChannel.IsInitialized) return;
            ctl._pitchChannel.SetTarget(next, 0.0, isCircularAngle: false, snapImmediately: true);
            ctl.InvalidateVisual();
            return;
        }
        bool snap = !ctl._driver.CanAnimate;
        double absDelta = Math.Abs(ctl._pitchChannel.PeekSignedDelta(next, isCircularAngle: false));
        double dur = LinearSlewChannel.ComputePitchSlewDurationSeconds(absDelta, ctl.SimulationSpeedMultiplier);
        bool anim = ctl._pitchChannel.SetTarget(next, dur, isCircularAngle: false, snapImmediately: snap);
        ctl.InvalidateVisual();
        if (anim && !ctl.IsSimulationPaused) ctl._driver.EnsureRunning();
    }

    private static void OnCommsLossChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctl = (TurbineMiniPitchGaugeControl)d;
        if (ctl.IsCommsLoss)
        {
            ctl._driver.Stop();
        }
        else
        {
            bool snap = !ctl._driver.CanAnimate;
            double absDelta = Math.Abs(ctl._pitchChannel.PeekSignedDelta(ctl.PitchAngleDeg, isCircularAngle: false));
            double dur = LinearSlewChannel.ComputePitchSlewDurationSeconds(absDelta, ctl.SimulationSpeedMultiplier);
            bool anim = ctl._pitchChannel.SetTarget(ctl.PitchAngleDeg, dur, isCircularAngle: false, snapImmediately: snap);
            if (anim && !ctl.IsSimulationPaused) ctl._driver.EnsureRunning();
        }
        ctl.InvalidateVisual();
    }

    private void OnThemeChanged(UiThemeMode _) =>
        UiDispatcher.Marshal(Dispatcher, InvalidateVisual);

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 20 || h < 20) return;

        var p = ScadaThemeManager.CurrentPalette;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        double scale = Math.Min(w / 116.0, h / 76.0);
        double ox = (w - (116.0 * scale)) * 0.5;
        double oy = (h - (76.0 * scale)) * 0.5;

        dc.PushTransform(new TranslateTransform(ox, oy));
        dc.PushTransform(new ScaleTransform(scale, scale));

        const double px = 82.0;
        const double py = 48.0;
        const double r = 33.0;

        var arcGeo = new StreamGeometry();
        using (var ctx = arcGeo.Open())
        {
            ctx.BeginFigure(new Point(px, py - r), false, false);
            ctx.ArcTo(new Point(px - r, py), new Size(r, r), 0.0, false, SweepDirection.Counterclockwise, true, false);
        }
        arcGeo.Freeze();
        dc.DrawGeometry(null, TurbineMiniRadialGaugeControl.MakePen(p.BorderMajor, 1.2), arcGeo);

        if (IsCommsLoss)
        {
            double frozenDeg = Math.Clamp(_pitchChannel.IsInitialized ? _pitchChannel.Current : PitchAngleDeg, 0.0, 90.0);
            dc.PushTransform(new TranslateTransform(px, py));
            dc.PushTransform(new RotateTransform(-frozenDeg));
            dc.DrawGeometry(null, TurbineMiniRadialGaugeControl.MakePen(p.TextMuted, 1.4), MiniAirfoilGeometry);
            dc.Pop();
            dc.Pop();
            dc.DrawEllipse(p.BgWell, TurbineMiniRadialGaugeControl.MakePen(p.TextMuted, 1.2), new Point(px, py), 2.8, 2.8);
            dc.Pop();
            dc.Pop();
            return;
        }

        // Oncoming wind arrows left -> right
        var windPen = TurbineMiniRadialGaugeControl.MakePen(p.TextMuted, 1.0);
        dc.PushOpacity(0.68);
        foreach ((double y, double xEnd) in new[] { (22.0, 29.0), (40.0, 32.0), (56.0, 29.0) })
        {
            double xStart = y == 40.0 ? 4.0 : 6.0;
            dc.DrawLine(windPen, new Point(xStart, y), new Point(xEnd, y));
            dc.DrawLine(windPen, new Point(xEnd - 3.5, y - 2.5), new Point(xEnd + 0.5, y));
            dc.DrawLine(windPen, new Point(xEnd - 3.5, y + 2.5), new Point(xEnd + 0.5, y));
        }
        dc.Pop();

        double deg = Math.Clamp(_pitchChannel.IsInitialized && _driver.CanAnimate ? _pitchChannel.Current : PitchAngleDeg, 0.0, 90.0);
        double aRad = (-90.0 - deg) * Math.PI / 180.0;
        Point endPt = new(px + r * Math.Cos(aRad), py + r * Math.Sin(aRad));
        Brush strokeCol = IsFeathered ? p.AccentWarn : p.AccentSteel;
        Brush fillCol = IsFeathered ? p.AccentWarnBg : p.AccentSteelBg;

        if (deg > 1.0)
        {
            var sec = new StreamGeometry();
            using (var ctx = sec.Open())
            {
                ctx.BeginFigure(new Point(px, py), true, true);
                ctx.LineTo(new Point(px, py - r), true, false);
                ctx.ArcTo(endPt, new Size(r, r), 0.0, false, SweepDirection.Counterclockwise, true, false);
            }
            sec.Freeze();
            dc.PushOpacity(0.72);
            dc.DrawGeometry(fillCol, null, sec);
            dc.Pop();
        }

        var dashPen = TurbineMiniRadialGaugeControl.MakePen(p.BorderMinor, 1.0, dash: MiniPitchDashStyle);
        dc.DrawLine(dashPen, new Point(px, py), new Point(px, py - r - 2.5));
        dc.DrawLine(dashPen, new Point(px, py), new Point(px - r - 2.5, py));

        TurbineMiniRadialGaugeControl.DrawCenteredText(dc, "0°", px - 7.0, py - r - 4.0, ConsolasNormal, 7.2, p.TextMuted, dpi);
        TurbineMiniRadialGaugeControl.DrawCenteredText(dc, "90°", px - r - 1.0, py + 8.0, ConsolasNormal, 7.2, p.TextMuted, dpi);

        // Counter-clockwise airfoil rotated into oncoming wind
        dc.PushTransform(new TranslateTransform(px, py));
        dc.PushTransform(new RotateTransform(-deg));
        dc.DrawGeometry(fillCol, TurbineMiniRadialGaugeControl.MakePen(strokeCol, 1.65), MiniAirfoilGeometry);
        dc.DrawEllipse(strokeCol, null, new Point(0, -17.6), 1.8, 1.8);
        dc.Pop();
        dc.Pop();

        dc.DrawEllipse(p.BgWell, TurbineMiniRadialGaugeControl.MakePen(strokeCol, 1.25), new Point(px, py), 2.5, 2.5);

        dc.Pop();
        dc.Pop();
    }
}

public sealed class TurbinePowerBargraphControl : FrameworkElement
{
    private static readonly Typeface ConsolasNormal = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    public static readonly DependencyProperty ActivePowerMwProperty = DependencyProperty.Register(
        nameof(ActivePowerMw), typeof(double), typeof(TurbinePowerBargraphControl),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty RatedPowerMwProperty = DependencyProperty.Register(
        nameof(RatedPowerMw), typeof(double), typeof(TurbinePowerBargraphControl),
        new FrameworkPropertyMetadata(3.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaxRatingPctProperty = DependencyProperty.Register(
        nameof(MaxRatingPct), typeof(double), typeof(TurbinePowerBargraphControl),
        new FrameworkPropertyMetadata(100.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsCommsLossProperty = DependencyProperty.Register(
        nameof(IsCommsLoss), typeof(bool), typeof(TurbinePowerBargraphControl),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    private bool _themeSubscribed;
    private Window? _hostWindow;

    public TurbinePowerBargraphControl()
    {
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_themeSubscribed)
        {
            ScadaThemeManager.ThemeChanged += OnThemeChanged;
            _themeSubscribed = true;
        }
        var win = Window.GetWindow(this);
        if (!ReferenceEquals(_hostWindow, win))
        {
            if (_hostWindow is not null) _hostWindow.Closed -= OnHostWindowClosed;
            _hostWindow = win;
            if (_hostWindow is not null) _hostWindow.Closed += OnHostWindowClosed;
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => DetachSubscriptions();

    private void OnHostWindowClosed(object? sender, EventArgs e) => DetachSubscriptions();

    private void DetachSubscriptions()
    {
        if (_themeSubscribed)
        {
            ScadaThemeManager.ThemeChanged -= OnThemeChanged;
            _themeSubscribed = false;
        }
        if (_hostWindow is not null)
        {
            _hostWindow.Closed -= OnHostWindowClosed;
            _hostWindow = null;
        }
    }

    public double ActivePowerMw { get => (double)GetValue(ActivePowerMwProperty); set => SetValue(ActivePowerMwProperty, value); }
    public double RatedPowerMw { get => (double)GetValue(RatedPowerMwProperty); set => SetValue(RatedPowerMwProperty, value); }
    public double MaxRatingPct { get => (double)GetValue(MaxRatingPctProperty); set => SetValue(MaxRatingPctProperty, value); }
    public bool IsCommsLoss { get => (bool)GetValue(IsCommsLossProperty); set => SetValue(IsCommsLossProperty, value); }

    private void OnThemeChanged(UiThemeMode _) =>
        UiDispatcher.Marshal(Dispatcher, InvalidateVisual);

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 40 || h < 14) return;

        var p = ScadaThemeManager.CurrentPalette;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        const int segs = 20;
        bool hasBoost = MaxRatingPct > 100.5;
        double rated = Math.Max(0.001, RatedPowerMw);
        double maxScale = hasBoost ? rated * (MaxRatingPct / 100.0) : rated;
        int filled = IsCommsLoss ? 0 : (int)Math.Round(Math.Clamp(ActivePowerMw / maxScale, 0.0, 1.0) * segs);

        double pad = 2.0;
        double slotW = (w - (pad * 2.0)) / segs;
        double barW = Math.Max(2.0, slotW - 2.2);
        double barH = Math.Min(9.5, Math.Max(6.0, h - 10.5));

        var onBrush = p.AccentSteel;
        var offBrush = p.BgWell;
        var onPen = TurbineMiniRadialGaugeControl.MakePen(p.AccentSteel, 0.7);
        var offPen = TurbineMiniRadialGaugeControl.MakePen(p.BorderGrid, 0.7);

        for (int i = 0; i < segs; i++)
        {
            double x = pad + (i * slotW);
            bool on = i < filled;
            dc.DrawRectangle(on ? onBrush : offBrush, on ? onPen : offPen, new Rect(x, 1.0, barW, barH));
        }

        double ratedX = hasBoost ? (pad + (rated / maxScale) * (w - (pad * 2.0))) : (w - pad);
        if (hasBoost)
        {
            dc.DrawLine(TurbineMiniRadialGaugeControl.MakePen(p.TextSecondary, 1.0), new Point(ratedX, 0.0), new Point(ratedX, barH + 2.5));
        }

        double lblY = barH + 5.8;
        var ft0 = new FormattedText("0%", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, ConsolasNormal, 6.8, p.TextMuted, dpi);
        dc.DrawText(ft0, new Point(pad, lblY - (ft0.Height * 0.5)));

        var ft50 = new FormattedText("50%", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, ConsolasNormal, 6.8, p.TextMuted, dpi);
        dc.DrawText(ft50, new Point((w * 0.5) - (ft50.Width * 0.5), lblY - (ft50.Height * 0.5)));

        string rightText = hasBoost
            ? $"{Math.Round(MaxRatingPct).ToString(CultureInfo.InvariantCulture)}%"
            : "100%";
        var ftRight = new FormattedText(rightText, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, ConsolasNormal, 6.8, p.TextMuted, dpi);
        dc.DrawText(ftRight, new Point(w - pad - ftRight.Width, lblY - (ftRight.Height * 0.5)));
    }
}
