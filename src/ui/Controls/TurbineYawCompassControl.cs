using System.Globalization;
using System.Windows;
using System.Windows.Media;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.Controls;

/// <summary>
/// Pure static vector yaw compass matching the locked Wave 1 Rev 6 Final design (BL-138):
/// N 0° bezel label only, yellow outer wind-direction pip, blue inner commanded pip (when active),
/// green current nacelle heading, and static curved turn-direction arrow strictly on Untwist or Moving.
/// Zero animations, zero timers.
/// </summary>
public sealed class TurbineYawCompassControl : FrameworkElement
{
    private static readonly Typeface ConsolasBold = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    private static readonly Brush WindPipDarkBrush = ScadaThemePalette.Freeze(234, 179, 8);   // #EAB308
    private static readonly Brush WindPipWarmBrush = ScadaThemePalette.Freeze(184, 122, 8);   // #B87A08
    private static readonly Brush WindPipLightBrush = ScadaThemePalette.Freeze(202, 138, 4);  // #CA8A04
    private static readonly DashStyle InnerRingDashStyle = ScadaThemePalette.FreezeDashStyle(3.0, 3.0);
    private static readonly DashStyle TrailArrowDashStyle = ScadaThemePalette.FreezeDashStyle(3.5, 2.5);
    private static readonly Geometry NacelleTrapezoidGeometry = BuildNacelleGeometry();

    private static Geometry BuildNacelleGeometry()
    {
        var body = new StreamGeometry();
        using (var ctx = body.Open())
        {
            ctx.BeginFigure(new Point(-9.0, -34.0), true, true);
            ctx.LineTo(new Point(9.0, -34.0), true, false);
            ctx.LineTo(new Point(7.0, 12.0), true, false);
            ctx.LineTo(new Point(-7.0, 12.0), true, false);
        }
        body.Freeze();
        return body;
    }

    private LinearSlewChannel _yawChannel;
    private LinearSlewChannel _windChannel;
    private LinearSlewChannel _cmdYawChannel;
    private readonly GaugeAnimationDriver _driver;
    private bool _themeSubscribed;
    private Window? _hostWindow;

    public static readonly DependencyProperty UnitKeyProperty = DependencyProperty.Register(
        nameof(UnitKey), typeof(string), typeof(TurbineYawCompassControl),
        new FrameworkPropertyMetadata(null, OnUnitKeyChanged));

    public static readonly DependencyProperty SimulationSpeedMultiplierProperty = DependencyProperty.Register(
        nameof(SimulationSpeedMultiplier), typeof(int), typeof(TurbineYawCompassControl),
        new FrameworkPropertyMetadata(1, OnSpeedChanged));

    public static readonly DependencyProperty IsSimulationPausedProperty = DependencyProperty.Register(
        nameof(IsSimulationPaused), typeof(bool), typeof(TurbineYawCompassControl),
        new FrameworkPropertyMetadata(false, OnPausedChanged));

    public static readonly DependencyProperty YawAzimuthDegProperty = DependencyProperty.Register(
        nameof(YawAzimuthDeg), typeof(double), typeof(TurbineYawCompassControl),
        new FrameworkPropertyMetadata(0.0, OnYawChanged));

    public static readonly DependencyProperty WindDirectionDegProperty = DependencyProperty.Register(
        nameof(WindDirectionDeg), typeof(double), typeof(TurbineYawCompassControl),
        new FrameworkPropertyMetadata(0.0, OnWindChanged));

    public static readonly DependencyProperty CommandedYawDegProperty = DependencyProperty.Register(
        nameof(CommandedYawDeg), typeof(double?), typeof(TurbineYawCompassControl),
        new FrameworkPropertyMetadata(null, OnCmdYawChanged));

    public static readonly DependencyProperty YawSystemStateProperty = DependencyProperty.Register(
        nameof(YawSystemState), typeof(string), typeof(TurbineYawCompassControl),
        new FrameworkPropertyMetadata("Holding", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CableTwistTurnsProperty = DependencyProperty.Register(
        nameof(CableTwistTurns), typeof(double), typeof(TurbineYawCompassControl),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsUntwistRealigningProperty = DependencyProperty.Register(
        nameof(IsUntwistRealigning), typeof(bool), typeof(TurbineYawCompassControl),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsCommsLossProperty = DependencyProperty.Register(
        nameof(IsCommsLoss), typeof(bool), typeof(TurbineYawCompassControl),
        new FrameworkPropertyMetadata(false, OnCommsLossChanged));

    public TurbineYawCompassControl()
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

    public string? UnitKey
    {
        get => (string?)GetValue(UnitKeyProperty);
        set => SetValue(UnitKeyProperty, value);
    }

    public int SimulationSpeedMultiplier
    {
        get => (int)GetValue(SimulationSpeedMultiplierProperty);
        set => SetValue(SimulationSpeedMultiplierProperty, value);
    }

    public bool IsSimulationPaused
    {
        get => (bool)GetValue(IsSimulationPausedProperty);
        set => SetValue(IsSimulationPausedProperty, value);
    }

    private static void OnUnitKeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctl = (TurbineYawCompassControl)d;
        ctl._yawChannel.Reset();
        ctl._windChannel.Reset();
        ctl._cmdYawChannel.Reset();
        ctl.InvalidateVisual();
    }

    private static void OnSpeedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctl = (TurbineYawCompassControl)d;
        double maxSec = LinearSlewChannel.ComputeTickIntervalSeconds(ctl.SimulationSpeedMultiplier);
        ctl._yawChannel.RescaleMaxRemainingDuration(maxSec);
        ctl._windChannel.RescaleMaxRemainingDuration(maxSec);
        ctl._cmdYawChannel.RescaleMaxRemainingDuration(maxSec);
    }

    private static void OnPausedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctl = (TurbineYawCompassControl)d;
        if (ctl.IsSimulationPaused) ctl._driver.Stop();
        else if (!ctl.IsCommsLoss && (Math.Abs(ctl._yawChannel.SignedRemaining) > SmoothedChannel.DefaultAngleEpsilonDeg
            || Math.Abs(ctl._windChannel.SignedRemaining) > SmoothedChannel.DefaultAngleEpsilonDeg
            || (ctl._cmdYawChannel.IsInitialized && Math.Abs(ctl._cmdYawChannel.SignedRemaining) > SmoothedChannel.DefaultAngleEpsilonDeg)))
            ctl._driver.EnsureRunning();
    }

    private static void OnYawChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctl = (TurbineYawCompassControl)d;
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
        var ctl = (TurbineYawCompassControl)d;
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
        var ctl = (TurbineYawCompassControl)d;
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
        var ctl = (TurbineYawCompassControl)d;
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

    public double YawAzimuthDeg
    {
        get => (double)GetValue(YawAzimuthDegProperty);
        set => SetValue(YawAzimuthDegProperty, value);
    }

    public double WindDirectionDeg
    {
        get => (double)GetValue(WindDirectionDegProperty);
        set => SetValue(WindDirectionDegProperty, value);
    }

    public double? CommandedYawDeg
    {
        get => (double?)GetValue(CommandedYawDegProperty);
        set => SetValue(CommandedYawDegProperty, value);
    }

    public string YawSystemState
    {
        get => (string)GetValue(YawSystemStateProperty);
        set => SetValue(YawSystemStateProperty, value);
    }

    public double CableTwistTurns
    {
        get => (double)GetValue(CableTwistTurnsProperty);
        set => SetValue(CableTwistTurnsProperty, value);
    }

    public bool IsUntwistRealigning
    {
        get => (bool)GetValue(IsUntwistRealigningProperty);
        set => SetValue(IsUntwistRealigningProperty, value);
    }

    public bool IsCommsLoss
    {
        get => (bool)GetValue(IsCommsLossProperty);
        set => SetValue(IsCommsLossProperty, value);
    }

    private void OnThemeChanged(UiThemeMode _) =>
        UiDispatcher.Marshal(Dispatcher, InvalidateVisual);

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 40 || h < 40) return;

        var p = ScadaThemeManager.CurrentPalette;
        Brush windPipBrush = ScadaThemeManager.CurrentMode switch
        {
            UiThemeMode.WinCcLight => WindPipLightBrush,
            UiThemeMode.Warm => WindPipWarmBrush,
            _ => WindPipDarkBrush
        };

        // Slightly zoomed 232x222 effective framing so compass fills the box cleanly without clipping N 0° or outer wind pip.
        double scale = Math.Min(w / 232.0, h / 222.0);
        double offsetX = (w - (264.0 * scale)) * 0.5;
        double offsetY = (h - (252.0 * scale)) * 0.5;

        dc.PushTransform(new TranslateTransform(offsetX, offsetY));
        dc.PushTransform(new ScaleTransform(scale, scale));

        const double cx = 132.0;
        const double cy = 128.0;
        const double r = 88.0;
        const double ri = 68.0;

        // Outer faint ring + recessed main dial + inner dashed ring + crosshairs
        var faintPen = MakePen(p.BorderMinor, 1.0);
        var bezelPen = MakePen(p.BorderMajor, 1.4);
        var dashedPen = MakePen(p.BorderMinor, 0.9, InnerRingDashStyle);
        var gridPen = MakePen(p.BorderGrid, 0.8);

        dc.DrawEllipse(null, faintPen, new Point(cx, cy), r + 2.0, r + 2.0);
        dc.DrawEllipse(p.BgWell, bezelPen, new Point(cx, cy), r, r);
        dc.DrawEllipse(null, dashedPen, new Point(cx, cy), ri, ri);
        dc.DrawLine(gridPen, new Point(cx, cy - ri), new Point(cx, cy + ri));
        dc.DrawLine(gridPen, new Point(cx - ri, cy), new Point(cx + ri, cy));

        // Degree graduation ticks (10° minor, 30° major, 90° cardinal)
        var minorTickPen = MakePen(p.BorderMinor, 0.75);
        var majorTickPen = MakePen(p.BorderMajor, 1.0);
        var cardTickPen = MakePen(p.TextSecondary, 1.4);

        for (int deg = 0; deg < 360; deg += 10)
        {
            bool isCard = deg % 90 == 0;
            bool isMaj = deg % 30 == 0;
            double len = isCard ? 9.0 : (isMaj ? 6.5 : 3.5);
            Pen pen = isCard ? cardTickPen : (isMaj ? majorTickPen : minorTickPen);

            dc.PushTransform(new TranslateTransform(cx, cy));
            dc.PushTransform(new RotateTransform(deg));
            dc.DrawLine(pen, new Point(0, -r), new Point(0, -(r - len)));
            dc.Pop();
            dc.Pop();
        }

        // N 0° label ONLY at top bezel
        var northText = new FormattedText(
            "N 0°",
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            ConsolasBold,
            10.5,
            p.TextPrimary,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(northText, new Point(cx - (northText.Width * 0.5), 6.0));

        if (IsCommsLoss)
        {
            var clText = new FormattedText(
                "---",
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                ConsolasBold,
                16.0,
                p.TextMuted,
                VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(clText, new Point(cx - (clText.Width * 0.5), cy - (clText.Height * 0.5)));
            dc.Pop();
            dc.Pop();
            return;
        }

        double drawYaw = _yawChannel.IsInitialized && _driver.CanAnimate ? _yawChannel.Current : YawAzimuthDeg;
        double drawWind = _windChannel.IsInitialized && _driver.CanAnimate ? _windChannel.Current : WindDirectionDeg;
        double? drawCmd = CommandedYawDeg.HasValue
            ? (_cmdYawChannel.IsInitialized && _driver.CanAnimate ? _cmdYawChannel.Current : CommandedYawDeg.Value)
            : null;

        // 1) Outer wind direction arrow pip pointing INWARD — Yellow
        DrawWindPip(dc, cx, cy, r, drawWind, windPipBrush);

        // 2) Inner commanded yaw position arrow pip — Blue (only when commanded target exists)
        if (drawCmd.HasValue)
        {
            DrawCommandedPip(dc, cx, cy, ri, drawCmd.Value, p.AccentSteel);
        }

        // 3) Static curved turn-direction arrow — STRICTLY on Untwist or Moving
        int turnDir = ResolveTurnDirection(YawSystemState, drawYaw, drawCmd, CableTwistTurns, IsUntwistRealigning, drawWind);
        if (turnDir != 0)
        {
            DrawTurnArrow(dc, cx, cy, drawYaw, turnDir > 0, p.AccentSteel);
        }

        // 4) Current nacelle & rotor — Green
        DrawNacelle(dc, cx, cy, drawYaw, p.AccentNomBg, p.AccentNominal, p.BgPanel);

        dc.Pop();
        dc.Pop();
    }

    public static int ResolveTurnDirection(
        string? yawSystemState,
        double yawAzimuthDeg,
        double? commandedYawDeg,
        double cableTwistTurns,
        bool isUntwistRealigning = false,
        double? windDirectionDeg = null)
    {
        if (string.Equals(yawSystemState, "Untwist", StringComparison.OrdinalIgnoreCase))
        {
            if ((isUntwistRealigning || Math.Abs(cableTwistTurns) < 0.005) && windDirectionDeg.HasValue)
            {
                double alignDelta = ((windDirectionDeg.Value - yawAzimuthDeg + 540.0) % 360.0) - 180.0;
                if (alignDelta > 1.0) return 1;
                if (alignDelta < -1.0) return -1;
                return 0;
            }
            return cableTwistTurns >= 0.0 ? -1 : 1; // CCW to unwind positive twist, CW for negative twist
        }

        if (string.Equals(yawSystemState, "Moving", StringComparison.OrdinalIgnoreCase) && commandedYawDeg.HasValue)
        {
            double delta = ((commandedYawDeg.Value - yawAzimuthDeg + 540.0) % 360.0) - 180.0;
            if (delta > 1.0) return 1;
            if (delta < -1.0) return -1;
        }

        return 0;
    }

    private static void DrawWindPip(DrawingContext dc, double cx, double cy, double r, double windDirDeg, Brush brush)
    {
        var pen = MakePen(brush, 2.2);
        dc.PushTransform(new TranslateTransform(cx, cy));
        dc.PushTransform(new RotateTransform(windDirDeg));
        dc.DrawLine(pen, new Point(0, -(r + 18.0)), new Point(0, -(r + 4.0)));
        DrawTriangle(dc, brush, new Point(0, -(r + 1.0)), new Point(-6.5, -(r + 13.0)), new Point(6.5, -(r + 13.0)));
        dc.Pop();
        dc.Pop();
    }

    private static void DrawCommandedPip(DrawingContext dc, double cx, double cy, double ri, double cmdDeg, Brush brush)
    {
        var pen = MakePen(brush, 2.0);
        dc.PushTransform(new TranslateTransform(cx, cy));
        dc.PushTransform(new RotateTransform(cmdDeg));
        dc.DrawLine(pen, new Point(0, -(ri + 10.0)), new Point(0, -(ri + 2.0)));
        DrawTriangle(dc, brush, new Point(0, -(ri - 4.0)), new Point(-5.5, -(ri + 6.0)), new Point(5.5, -(ri + 6.0)));
        dc.Pop();
        dc.Pop();
    }

    private static void DrawTurnArrow(DrawingContext dc, double cx, double cy, double yawAzDeg, bool clockwise, Brush brush)
    {
        const double ar = 57.0;
        double s = clockwise ? 1.0 : -1.0;

        static Point ArcPt(double deg, double radius)
        {
            double rad = deg * Math.PI / 180.0;
            return new Point(radius * Math.Sin(rad), -radius * Math.Cos(rad));
        }

        var sweep = clockwise ? SweepDirection.Clockwise : SweepDirection.Counterclockwise;
        var trailPen = MakePen(brush, 1.8, TrailArrowDashStyle);
        var leadPen = MakePen(brush, 2.4);

        dc.PushTransform(new TranslateTransform(cx, cy));
        dc.PushTransform(new RotateTransform(yawAzDeg));

        // Dashed trailing arc (14°..40°)
        var trailGeo = new StreamGeometry();
        using (var ctx = trailGeo.Open())
        {
            ctx.BeginFigure(ArcPt(s * 14.0, ar), false, false);
            ctx.ArcTo(ArcPt(s * 40.0, ar), new Size(ar, ar), 0.0, false, sweep, true, false);
        }
        trailGeo.Freeze();
        dc.PushOpacity(0.72);
        dc.DrawGeometry(null, trailPen, trailGeo);
        dc.Pop();

        // Solid leading arc (40°..64°)
        var leadGeo = new StreamGeometry();
        using (var ctx = leadGeo.Open())
        {
            ctx.BeginFigure(ArcPt(s * 40.0, ar), false, false);
            ctx.ArcTo(ArcPt(s * 64.0, ar), new Size(ar, ar), 0.0, false, sweep, true, false);
        }
        leadGeo.Freeze();
        dc.DrawGeometry(null, leadPen, leadGeo);

        // Arrowhead at 64°
        dc.PushTransform(new RotateTransform(s * 64.0));
        if (clockwise)
        {
            DrawTriangle(dc, brush, new Point(6.0, -ar), new Point(-4.0, -ar - 4.5), new Point(-4.0, -ar + 4.5));
        }
        else
        {
            DrawTriangle(dc, brush, new Point(-6.0, -ar), new Point(4.0, -ar - 4.5), new Point(4.0, -ar + 4.5));
        }
        dc.Pop();

        dc.Pop();
        dc.Pop();
    }

    private static void DrawNacelle(DrawingContext dc, double cx, double cy, double yawAzDeg, Brush fill, Brush stroke, Brush pivotFill)
    {
        var outlinePen = MakePen(stroke, 1.6);
        var bladePen = MakePen(stroke, 3.2);
        var spinePen = MakePen(stroke, 1.0);

        dc.PushTransform(new TranslateTransform(cx, cy));
        dc.PushTransform(new RotateTransform(yawAzDeg));

        // Nacelle trapezoid
        dc.DrawGeometry(fill, outlinePen, NacelleTrapezoidGeometry);

        // Rotor bar & nose cone
        dc.DrawLine(bladePen, new Point(-26.0, -34.0), new Point(26.0, -34.0));
        DrawTriangle(dc, stroke, new Point(0.0, -46.0), new Point(-6.0, -34.0), new Point(6.0, -34.0));

        // Subtle nacelle spine
        dc.PushOpacity(0.6);
        dc.DrawLine(spinePen, new Point(0.0, -26.0), new Point(0.0, 5.0));
        dc.Pop();

        dc.Pop();
        dc.Pop();

        // Center pivot ring
        dc.DrawEllipse(pivotFill, MakePen(stroke, 1.5), new Point(cx, cy), 5.0, 5.0);
    }

    private static void DrawTriangle(DrawingContext dc, Brush brush, Point a, Point b, Point c)
    {
        var tri = new StreamGeometry();
        using (var ctx = tri.Open())
        {
            ctx.BeginFigure(a, true, true);
            ctx.LineTo(b, true, false);
            ctx.LineTo(c, true, false);
        }
        tri.Freeze();
        dc.DrawGeometry(brush, null, tri);
    }

    private static Pen MakePen(Brush brush, double thickness, DashStyle? dash = null) =>
        ScadaThemePalette.FreezePen(brush, thickness, dash);
}
