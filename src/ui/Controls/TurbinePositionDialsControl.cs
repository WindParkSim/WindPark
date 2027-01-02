using System.Globalization;
using System.Windows;
using System.Windows.Media;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.Controls;

/// <summary>
/// Large static vector dials for the TurbineDetailWindow Position tab (BL-166 Rev 13):
/// Rotor Hub Azimuth &amp; Lock Pin dial + Blade Pitch Angle-of-Incidence Airfoil dial.
/// Zero animations, zero timers, dual-theme parity, quiet neutral COMMS_LOSS '---' masking.
/// </summary>
public sealed class TurbineRotorHubDialControl : FrameworkElement
{
    private static readonly Typeface ConsolasBold = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    private static readonly DashStyle PinDashStyle = ScadaThemePalette.FreezeDashStyle(2.0, 2.0);

    private SmoothedChannel _azimuthChannel;
    private SmoothedChannel _rpmChannel;
    private readonly GaugeAnimationDriver _driver;
    private bool _themeSubscribed;
    private Window? _hostWindow;

    public static readonly DependencyProperty UnitKeyProperty = DependencyProperty.Register(
        nameof(UnitKey), typeof(string), typeof(TurbineRotorHubDialControl),
        new FrameworkPropertyMetadata(null, OnUnitKeyChanged));

    public static readonly DependencyProperty HubAzimuthDegProperty = DependencyProperty.Register(
        nameof(HubAzimuthDeg), typeof(double), typeof(TurbineRotorHubDialControl),
        new FrameworkPropertyMetadata(0.0, OnTargetChanged));

    public static readonly DependencyProperty RotorRpmProperty = DependencyProperty.Register(
        nameof(RotorRpm), typeof(double), typeof(TurbineRotorHubDialControl),
        new FrameworkPropertyMetadata(0.0, OnSpinStateChanged));

    public static readonly DependencyProperty IsSimulationPausedProperty = DependencyProperty.Register(
        nameof(IsSimulationPaused), typeof(bool), typeof(TurbineRotorHubDialControl),
        new FrameworkPropertyMetadata(false, OnSpinStateChanged));

    public static readonly DependencyProperty IsLockPinEngagedProperty = DependencyProperty.Register(
        nameof(IsLockPinEngaged), typeof(bool), typeof(TurbineRotorHubDialControl),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsCommsLossProperty = DependencyProperty.Register(
        nameof(IsCommsLoss), typeof(bool), typeof(TurbineRotorHubDialControl),
        new FrameworkPropertyMetadata(false, OnCommsLossChanged));

    public TurbineRotorHubDialControl()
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
        UpdateDriver();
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
    public double HubAzimuthDeg { get => (double)GetValue(HubAzimuthDegProperty); set => SetValue(HubAzimuthDegProperty, value); }
    public double RotorRpm { get => (double)GetValue(RotorRpmProperty); set => SetValue(RotorRpmProperty, value); }
    public bool IsSimulationPaused { get => (bool)GetValue(IsSimulationPausedProperty); set => SetValue(IsSimulationPausedProperty, value); }
    public bool IsLockPinEngaged { get => (bool)GetValue(IsLockPinEngagedProperty); set => SetValue(IsLockPinEngagedProperty, value); }
    public bool IsCommsLoss { get => (bool)GetValue(IsCommsLossProperty); set => SetValue(IsCommsLossProperty, value); }

    private static void OnUnitKeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctl = (TurbineRotorHubDialControl)d;
        ctl._azimuthChannel.Reset();
        ctl._rpmChannel.Reset();
        ctl.InvalidateVisual();
    }

    private static void OnTargetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctl = (TurbineRotorHubDialControl)d;
        double nextVal = (double)e.NewValue;
        if (ctl.IsCommsLoss)
        {
            if (ctl._azimuthChannel.IsInitialized) return;
            ctl._azimuthChannel.SetTarget(nextVal, isCircularAngle: true, snapImmediately: true);
            ctl.InvalidateVisual();
            return;
        }
        bool shouldSnap = !ctl._driver.CanAnimate || ctl.IsSimulationPaused;

        if (ctl.RotorRpm > 0.05 && !shouldSnap)
        {
            // While continuously spinning, keep the visual rotor turning smoothly without jumping back to discrete ticks.
            ctl.UpdateDriver();
            return;
        }

        bool needsAnim = ctl._azimuthChannel.SetTarget(nextVal, isCircularAngle: true, snapImmediately: shouldSnap);
        ctl.InvalidateVisual();
        if (needsAnim) ctl._driver.EnsureRunning();
        else ctl.UpdateDriver();
    }

    private static void OnSpinStateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctl = (TurbineRotorHubDialControl)d;
        if (ctl.IsCommsLoss)
        {
            if (!ctl._rpmChannel.IsInitialized)
            {
                ctl._rpmChannel.SetTarget(ctl.RotorRpm, isCircularAngle: false, snapImmediately: true);
            }
            ctl._driver.Stop();
            ctl.InvalidateVisual();
            return;
        }
        bool snap = !ctl._driver.CanAnimate || ctl.IsSimulationPaused;
        ctl._rpmChannel.SetTarget(ctl.RotorRpm, isCircularAngle: false, snapImmediately: snap);
        ctl.UpdateDriver();
        ctl.InvalidateVisual();
    }

    private static void OnCommsLossChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctl = (TurbineRotorHubDialControl)d;
        if (ctl.IsCommsLoss)
        {
            ctl._driver.Stop();
        }
        else
        {
            bool snap = !ctl._driver.CanAnimate || ctl.IsSimulationPaused;
            ctl._azimuthChannel.SetTarget(ctl.HubAzimuthDeg, isCircularAngle: true, snapImmediately: snap);
            ctl._rpmChannel.SetTarget(ctl.RotorRpm, isCircularAngle: false, snapImmediately: snap);
            ctl.UpdateDriver();
        }
        ctl.InvalidateVisual();
    }

    private void UpdateDriver()
    {
        if (IsCommsLoss || IsSimulationPaused || !_driver.CanAnimate)
        {
            _driver.Stop();
            return;
        }

        if (!_rpmChannel.IsInitialized)
        {
            _rpmChannel.Snap(RotorRpm, isCircularAngle: false);
        }

        if (RotorRpm > 0.05 || _rpmChannel.Current > 0.05)
        {
            if (!_azimuthChannel.IsInitialized)
            {
                _azimuthChannel.Snap(HubAzimuthDeg, isCircularAngle: true);
            }
            _driver.EnsureRunning();
            return;
        }

        if (_azimuthChannel.IsInitialized && Math.Abs(SmoothedChannel.ShortestAngleDelta(_azimuthChannel.Current, _azimuthChannel.Target)) > SmoothedChannel.DefaultAngleEpsilonDeg)
        {
            _driver.EnsureRunning();
        }
    }

    private bool StepAnimation(double dtSeconds)
    {
        if (IsCommsLoss || IsSimulationPaused)
        {
            return false;
        }

        _rpmChannel.Step(dtSeconds, isCircularAngle: false, smoothTimeSeconds: 0.60);
        double shownRpm = Math.Max(0.0, _rpmChannel.Current);

        if (RotorRpm > 0.05 || shownRpm > 0.05)
        {
            double degPerSec = Math.Min(shownRpm * 6.0, 180.0);
            double nextAz = SmoothedChannel.NormalizeAngle360(_azimuthChannel.Current + (degPerSec * dtSeconds));
            _azimuthChannel.Snap(nextAz, isCircularAngle: true);
            return true;
        }

        return _azimuthChannel.Step(dtSeconds, isCircularAngle: true, smoothTimeSeconds: 0.75);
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
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // Effective viewBox: x=16..144 (128), y=2..124 (122)
        double scale = Math.Min(w / 128.0, h / 122.0);
        double ox = (w - (128.0 * scale)) * 0.5 - (16.0 * scale);
        double oy = (h - (122.0 * scale)) * 0.5 - (2.0 * scale);

        dc.PushTransform(new TranslateTransform(ox, oy));
        dc.PushTransform(new ScaleTransform(scale, scale));

        const double cx = 80.0;
        const double cy = 69.0;
        const double r = 50.0;

        dc.DrawEllipse(p.BgWell, TurbineMiniRadialGaugeControl.MakePen(p.BorderMajor, 1.3), new Point(cx, cy), r, r);
        dc.DrawEllipse(p.BgPanel, TurbineMiniRadialGaugeControl.MakePen(p.BorderMajor, 1.2), new Point(cx, cy), 12.5, 12.5);

        var cardPen = TurbineMiniRadialGaugeControl.MakePen(IsCommsLoss ? p.BorderMinor : p.TextSecondary, 1.2);
        var tickPen = TurbineMiniRadialGaugeControl.MakePen(p.BorderMinor, 0.8);
        for (int deg = 0; deg < 360; deg += 30)
        {
            bool isCard = deg % 90 == 0;
            double len = isCard ? 6.5 : 3.5;
            dc.PushTransform(new TranslateTransform(cx, cy));
            dc.PushTransform(new RotateTransform(deg));
            dc.DrawLine(isCard ? cardPen : tickPen, new Point(0, -r), new Point(0, -(r - len)));
            dc.Pop();
            dc.Pop();
        }

        TurbineMiniRadialGaugeControl.DrawCenteredText(dc, "0°", cx, 9.5, ConsolasBold, 8.2, IsCommsLoss ? p.TextMuted : p.TextHdr, dpi);

        if (IsCommsLoss)
        {
            double frozenHubAz = _azimuthChannel.IsInitialized ? _azimuthChannel.Current : HubAzimuthDeg;
            foreach (double off in new[] { 0.0, 120.0, 240.0 })
            {
                double ang = ((frozenHubAz + off) % 360.0 + 360.0) % 360.0;
                dc.PushTransform(new TranslateTransform(cx, cy));
                dc.PushTransform(new RotateTransform(ang));
                dc.DrawLine(TurbineMiniRadialGaugeControl.MakePen(p.TextMuted, 3.4), new Point(0, -11.0), new Point(0, -39.0));
                TurbineMiniRadialGaugeControl.DrawTriangle(dc, p.TextMuted, null, new Point(0, -44.0), new Point(-3.5, -37.0), new Point(3.5, -37.0));
                dc.Pop();
                dc.Pop();
            }
            TurbineMiniRadialGaugeControl.DrawCenteredText(dc, "COMMS LOSS", cx, cy + 28.0, ConsolasBold, 7.2, p.TextMuted, dpi);
        }
        else
        {
            (double Off, string Label, Brush Color, double Width)[] blades =
            [
                (0.0, "B1", p.AccentSteel, 5.0),
                (120.0, "B2", p.TextPrimary, 3.6),
                (240.0, "B3", p.TextPrimary, 3.6)
            ];

            double displayHubAz = _azimuthChannel.IsInitialized && _driver.CanAnimate
                ? _azimuthChannel.Current
                : HubAzimuthDeg;

            foreach (var b in blades)
            {
                double ang = ((displayHubAz + b.Off) % 360.0 + 360.0) % 360.0;
                double rad = ang * Math.PI / 180.0;
                double lx = cx + (29.0 * Math.Sin(rad));
                double ly = cy - (29.0 * Math.Cos(rad));

                dc.PushTransform(new TranslateTransform(cx, cy));
                dc.PushTransform(new RotateTransform(ang));
                dc.DrawLine(TurbineMiniRadialGaugeControl.MakePen(b.Color, b.Width), new Point(0, -11.0), new Point(0, -39.0));
                TurbineMiniRadialGaugeControl.DrawTriangle(dc, b.Color, null, new Point(0, -44.0), new Point(-3.5, -37.0), new Point(3.5, -37.0));
                dc.Pop();
                dc.Pop();

                var ft = new FormattedText(b.Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, ConsolasBold, 7.5, b.Color, dpi);
                // Small backing rect matching mockup paint-order stroke for crisp legibility over blade line
                dc.DrawRectangle(p.BgWell, null, new Rect(lx - (ft.Width * 0.5) - 1.5, ly - (ft.Height * 0.5) - 0.5, ft.Width + 3.0, ft.Height + 1.0));
                dc.DrawText(ft, new Point(lx - (ft.Width * 0.5), ly - (ft.Height * 0.5)));
            }
        }

        dc.DrawEllipse(p.BgWell, TurbineMiniRadialGaugeControl.MakePen(IsCommsLoss ? p.BorderMajor : p.AccentNominal, 1.3), new Point(cx, cy), 4.2, 4.2);

        // Mechanical lock pin bolt on the right side of the hub
        Brush pinStroke = IsCommsLoss ? p.TextMuted : (IsLockPinEngaged ? p.AccentLoto : p.TextMuted);
        Brush pinFill = IsCommsLoss ? Brushes.Transparent : (IsLockPinEngaged ? p.AccentLotoBg : p.BgWell);
        double pinX = IsLockPinEngaged ? cx + 10.0 : cx + 20.0;
        dc.DrawRectangle(pinFill, TurbineMiniRadialGaugeControl.MakePen(pinStroke, 1.2), new Rect(pinX, cy - 4.0, 16.0, 8.0));
        dc.DrawLine(TurbineMiniRadialGaugeControl.MakePen(pinStroke, 1.0, dash: PinDashStyle), new Point(pinX + 16.0, cy), new Point(cx + 46.0, cy));

        dc.Pop();
        dc.Pop();
    }
}

public sealed class TurbineBladePitchDialControl : FrameworkElement
{
    private static readonly Typeface ConsolasBold = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    private static readonly Typeface ConsolasNormal = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly DashStyle PitchRefDashStyle = ScadaThemePalette.FreezeDashStyle(2.5, 2.5);
    private static readonly Geometry AirfoilGeometry = BuildAirfoilGeometry();

    private static Geometry BuildAirfoilGeometry()
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(0.0, -34.0), isFilled: true, isClosed: true);
            ctx.BezierTo(new Point(11.4, -31.0), new Point(12.6, -8.5), new Point(6.8, 13.0), isStroked: true, isSmoothJoin: true);
            ctx.LineTo(new Point(0.0, 36.0), isStroked: true, isSmoothJoin: false);
            ctx.LineTo(new Point(-3.6, 13.0), isStroked: true, isSmoothJoin: true);
            ctx.BezierTo(new Point(-6.0, -8.5), new Point(-6.8, -31.0), new Point(0.0, -34.0), isStroked: true, isSmoothJoin: true);
        }
        geo.Freeze();
        return geo;
    }

    private LinearSlewChannel _pitchChannel;
    private readonly GaugeAnimationDriver _driver;
    private bool _themeSubscribed;
    private Window? _hostWindow;

    public static readonly DependencyProperty UnitKeyProperty = DependencyProperty.Register(
        nameof(UnitKey), typeof(string), typeof(TurbineBladePitchDialControl),
        new FrameworkPropertyMetadata(null, OnUnitKeyChanged));

    public static readonly DependencyProperty SimulationSpeedMultiplierProperty = DependencyProperty.Register(
        nameof(SimulationSpeedMultiplier), typeof(int), typeof(TurbineBladePitchDialControl),
        new FrameworkPropertyMetadata(1, OnSpeedChanged));

    public static readonly DependencyProperty IsSimulationPausedProperty = DependencyProperty.Register(
        nameof(IsSimulationPaused), typeof(bool), typeof(TurbineBladePitchDialControl),
        new FrameworkPropertyMetadata(false, OnPausedChanged));

    public static readonly DependencyProperty PitchAngleDegProperty = DependencyProperty.Register(
        nameof(PitchAngleDeg), typeof(double), typeof(TurbineBladePitchDialControl),
        new FrameworkPropertyMetadata(0.0, OnPitchChanged));

    public static readonly DependencyProperty IsFeatheredProperty = DependencyProperty.Register(
        nameof(IsFeathered), typeof(bool), typeof(TurbineBladePitchDialControl),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsCommsLossProperty = DependencyProperty.Register(
        nameof(IsCommsLoss), typeof(bool), typeof(TurbineBladePitchDialControl),
        new FrameworkPropertyMetadata(false, OnCommsLossChanged));

    public TurbineBladePitchDialControl()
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
        var ctl = (TurbineBladePitchDialControl)d;
        ctl._pitchChannel.Reset();
        ctl.InvalidateVisual();
    }

    private static void OnSpeedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctl = (TurbineBladePitchDialControl)d;
        ctl._pitchChannel.RescaleMaxRemainingDuration(LinearSlewChannel.ComputeTickIntervalSeconds(ctl.SimulationSpeedMultiplier));
    }

    private static void OnPausedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctl = (TurbineBladePitchDialControl)d;
        if (ctl.IsSimulationPaused) ctl._driver.Stop();
        else if (!ctl.IsCommsLoss && ctl._pitchChannel.IsInitialized && Math.Abs(ctl._pitchChannel.SignedRemaining) > SmoothedChannel.DefaultLinearEpsilon)
            ctl._driver.EnsureRunning();
    }

    private static void OnPitchChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctl = (TurbineBladePitchDialControl)d;
        double next = (double)e.NewValue;
        if (ctl.IsCommsLoss)
        {
            if (ctl._pitchChannel.IsInitialized) return;
            ctl._pitchChannel.SetTarget(next, 0.0, isCircularAngle: false, snapImmediately: true);
            ctl.InvalidateVisual();
            return;
        }
        bool shouldSnap = !ctl._driver.CanAnimate;
        double absDelta = Math.Abs(ctl._pitchChannel.PeekSignedDelta(next, isCircularAngle: false));
        double dur = LinearSlewChannel.ComputePitchSlewDurationSeconds(absDelta, ctl.SimulationSpeedMultiplier);
        bool needsAnim = ctl._pitchChannel.SetTarget(next, dur, isCircularAngle: false, snapImmediately: shouldSnap);
        ctl.InvalidateVisual();
        if (needsAnim && !ctl.IsSimulationPaused) ctl._driver.EnsureRunning();
    }

    private static void OnCommsLossChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctl = (TurbineBladePitchDialControl)d;
        if (ctl.IsCommsLoss)
        {
            ctl._driver.Stop();
        }
        else
        {
            bool shouldSnap = !ctl._driver.CanAnimate;
            double absDelta = Math.Abs(ctl._pitchChannel.PeekSignedDelta(ctl.PitchAngleDeg, isCircularAngle: false));
            double dur = LinearSlewChannel.ComputePitchSlewDurationSeconds(absDelta, ctl.SimulationSpeedMultiplier);
            bool needsAnim = ctl._pitchChannel.SetTarget(ctl.PitchAngleDeg, dur, isCircularAngle: false, snapImmediately: shouldSnap);
            if (needsAnim && !ctl.IsSimulationPaused) ctl._driver.EnsureRunning();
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
        if (w < 40 || h < 40) return;

        var p = ScadaThemeManager.CurrentPalette;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        double scale = Math.Min(w / 160.0, h / 134.0);
        double ox = (w - (160.0 * scale)) * 0.5;
        double oy = (h - (134.0 * scale)) * 0.5;

        dc.PushTransform(new TranslateTransform(ox, oy));
        dc.PushTransform(new ScaleTransform(scale, scale));

        const double px = 98.0;
        const double py = 82.0;
        const double r = 49.0;

        Brush strokeCol = IsCommsLoss ? p.TextMuted : (IsFeathered ? p.AccentWarn : p.AccentSteel);
        Brush fillCol = IsCommsLoss ? Brushes.Transparent : (IsFeathered ? p.AccentWarnBg : p.AccentSteelBg);

        // Recessed CAD frame
        dc.DrawRectangle(p.BgWell, TurbineMiniRadialGaugeControl.MakePen(p.BorderMajor, 1.1), new Rect(4.0, 4.0, 152.0, 126.0));

        var windLbl = new FormattedText("WIND →", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, ConsolasBold, 7.5, IsCommsLoss ? p.TextMuted : p.TextSecondary, dpi);
        dc.DrawText(windLbl, new Point(12.0, 10.5));

        var windPen = TurbineMiniRadialGaugeControl.MakePen(IsCommsLoss ? p.BorderMinor : p.TextMuted, 1.05);
        dc.PushOpacity(IsCommsLoss ? 0.45 : 0.75);
        foreach ((double y, double xEnd) in new[] { (42.0, 34.0), (68.0, 38.0), (94.0, 34.0), (114.0, 30.0) })
        {
            dc.DrawLine(windPen, new Point(10.0, y), new Point(xEnd, y));
            dc.DrawLine(windPen, new Point(xEnd - 3.5, y - 2.5), new Point(xEnd + 0.5, y));
            dc.DrawLine(windPen, new Point(xEnd - 3.5, y + 2.5), new Point(xEnd + 0.5, y));
        }
        dc.Pop();

        // 0° to 90° reference arc
        var arcGeo = new StreamGeometry();
        using (var ctx = arcGeo.Open())
        {
            ctx.BeginFigure(new Point(px, py - r), false, false);
            ctx.ArcTo(new Point(px - r, py), new Size(r, r), 0.0, false, SweepDirection.Counterclockwise, true, false);
        }
        arcGeo.Freeze();
        dc.DrawGeometry(null, TurbineMiniRadialGaugeControl.MakePen(p.BorderMajor, 1.2), arcGeo);

        var dashPen = TurbineMiniRadialGaugeControl.MakePen(p.BorderMinor, 0.9, dash: PitchRefDashStyle);
        dc.DrawLine(dashPen, new Point(px, py), new Point(px, py - r - 4.0));
        dc.DrawLine(dashPen, new Point(px, py), new Point(px - r - 4.0, py));

        var majTickPen = TurbineMiniRadialGaugeControl.MakePen(p.TextSecondary, 1.2);
        var minTickPen = TurbineMiniRadialGaugeControl.MakePen(p.BorderMinor, 0.8);
        for (int d = 0; d <= 90; d += 15)
        {
            bool isMaj = d % 45 == 0;
            double rad = (-90.0 - d) * Math.PI / 180.0;
            double len = isMaj ? 7.0 : 3.8;
            dc.DrawLine(isMaj ? majTickPen : minTickPen,
                new Point(px + r * Math.Cos(rad), py + r * Math.Sin(rad)),
                new Point(px + (r - len) * Math.Cos(rad), py + (r - len) * Math.Sin(rad)));
        }

        TurbineMiniRadialGaugeControl.DrawCenteredText(dc, "0°", px, 20.0, ConsolasBold, 8.0, IsCommsLoss ? p.TextMuted : p.TextHdr, dpi);
        TurbineMiniRadialGaugeControl.DrawCenteredText(dc, "90°", px - r - 12.0, py, ConsolasNormal, 7.5, p.TextMuted, dpi);

        if (IsCommsLoss)
        {
            double frozenDeg = Math.Clamp(_pitchChannel.IsInitialized ? _pitchChannel.Current : PitchAngleDeg, 0.0, 90.0);
            dc.PushTransform(new TranslateTransform(px, py));
            dc.PushTransform(new RotateTransform(-frozenDeg));
            dc.DrawGeometry(null, TurbineMiniRadialGaugeControl.MakePen(p.TextMuted, 1.6), AirfoilGeometry);
            dc.Pop();
            dc.Pop();
            dc.DrawEllipse(p.BgWell, TurbineMiniRadialGaugeControl.MakePen(p.TextMuted, 1.4), new Point(px, py), 3.4, 3.4);
            TurbineMiniRadialGaugeControl.DrawCenteredText(dc, "COMMS LOSS", px - 36.0, py - 10.0, ConsolasBold, 7.2, p.TextMuted, dpi);
        }
        else
        {
            double deg = Math.Clamp(_pitchChannel.IsInitialized && _driver.CanAnimate ? _pitchChannel.Current : PitchAngleDeg, 0.0, 90.0);
            double aRad = (-90.0 - deg) * Math.PI / 180.0;
            Point endPt = new(px + r * Math.Cos(aRad), py + r * Math.Sin(aRad));

            if (deg > 0.5)
            {
                var sec = new StreamGeometry();
                using (var ctx = sec.Open())
                {
                    ctx.BeginFigure(new Point(px, py), true, true);
                    ctx.LineTo(new Point(px, py - r), true, false);
                    ctx.ArcTo(endPt, new Size(r, r), 0.0, false, SweepDirection.Counterclockwise, true, false);
                }
                sec.Freeze();
                dc.PushOpacity(0.65);
                dc.DrawGeometry(fillCol, null, sec);
                dc.Pop();
            }

            dc.PushTransform(new TranslateTransform(px, py));
            dc.PushTransform(new RotateTransform(-deg));
            dc.DrawGeometry(fillCol, TurbineMiniRadialGaugeControl.MakePen(strokeCol, 1.8), AirfoilGeometry);
            dc.DrawLine(TurbineMiniRadialGaugeControl.MakePen(strokeCol, 0.7, dash: PitchRefDashStyle), new Point(0, -32.0), new Point(0, 32.0));
            dc.DrawEllipse(strokeCol, null, new Point(0, -25.5), 2.2, 2.2);
            dc.Pop();
            dc.Pop();

            dc.DrawEllipse(p.BgWell, TurbineMiniRadialGaugeControl.MakePen(strokeCol, 1.4), new Point(px, py), 3.4, 3.4);
        }

        dc.Pop();
        dc.Pop();
    }
}
