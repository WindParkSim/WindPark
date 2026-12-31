using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.Controls;

/// <summary>
/// Interactive midnight-centered 24-hour schedule timeline bar (12:00 -> 00:00 -> 12:00)
/// with 15-minute snapping, draggable start/end edge handles, draggable bar body,
/// noon-wrap visualization, and live plant clock marker (BL-161).
/// </summary>
public sealed class ScheduleWindowBarControl : FrameworkElement
{
    public static readonly DependencyProperty StartMinuteOfDayProperty = DependencyProperty.Register(
        nameof(StartMinuteOfDay),
        typeof(int),
        typeof(ScheduleWindowBarControl),
        new FrameworkPropertyMetadata(1320, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty EndMinuteOfDayProperty = DependencyProperty.Register(
        nameof(EndMinuteOfDay),
        typeof(int),
        typeof(ScheduleWindowBarControl),
        new FrameworkPropertyMetadata(360, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CurrentMinuteOfDayProperty = DependencyProperty.Register(
        nameof(CurrentMinuteOfDay),
        typeof(int),
        typeof(ScheduleWindowBarControl),
        new FrameworkPropertyMetadata(360, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsScheduleEnabledProperty = DependencyProperty.Register(
        nameof(IsScheduleEnabled),
        typeof(bool),
        typeof(ScheduleWindowBarControl),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowShadowFlickerBandsProperty = DependencyProperty.Register(
        nameof(ShowShadowFlickerBands),
        typeof(bool),
        typeof(ScheduleWindowBarControl),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    private enum DragMode { None, Start, End, Move }

    private const double MetaRowHeight = 16.0;
    private const double TrackTop = 20.0;
    private const double TrackHeight = 32.0;
    private const double HandleHalfWidth = 6.0;

    private DragMode _dragMode = DragMode.None;
    private double _dragStartX;
    private int _origStart;
    private int _origEnd;
    private int _previewStart;
    private int _previewEnd;

    public int StartMinuteOfDay
    {
        get => (int)GetValue(StartMinuteOfDayProperty);
        set => SetValue(StartMinuteOfDayProperty, value);
    }

    public int EndMinuteOfDay
    {
        get => (int)GetValue(EndMinuteOfDayProperty);
        set => SetValue(EndMinuteOfDayProperty, value);
    }

    public int CurrentMinuteOfDay
    {
        get => (int)GetValue(CurrentMinuteOfDayProperty);
        set => SetValue(CurrentMinuteOfDayProperty, value);
    }

    public bool IsScheduleEnabled
    {
        get => (bool)GetValue(IsScheduleEnabledProperty);
        set => SetValue(IsScheduleEnabledProperty, value);
    }

    public bool ShowShadowFlickerBands
    {
        get => (bool)GetValue(ShowShadowFlickerBandsProperty);
        set => SetValue(ShowShadowFlickerBandsProperty, value);
    }

    private static readonly Typeface ConsolasNormal = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface ConsolasBold = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    private sealed record ScheduleBarThemeCache(
        Pen TrackBorderPen,
        Pen MidnightGridPen,
        Pen SixHourGridPen,
        Pen TwoHourGridPen,
        Pen SpanBorderPen,
        Pen ClockHaloPen,
        Pen ClockLinePen,
        Pen ClockPipOutlinePen)
    {
        public static ScheduleBarThemeCache Create(ScadaThemePalette p) => new(
            TrackBorderPen: ScadaThemePalette.FreezePen(p.BorderMajor, 1.0),
            MidnightGridPen: ScadaThemePalette.FreezePen(p.BorderMajor, 1.5),
            SixHourGridPen: ScadaThemePalette.FreezePen(p.BorderMinor, 1.0),
            TwoHourGridPen: ScadaThemePalette.FreezePen(p.BorderGrid, 1.0),
            SpanBorderPen: ScadaThemePalette.FreezePen(p.AccentSteel, 1.5),
            ClockHaloPen: ScadaThemePalette.FreezePen(p.BgWell, 4.0),
            ClockLinePen: ScadaThemePalette.FreezePen(p.AccentWarn, 2.0),
            ClockPipOutlinePen: ScadaThemePalette.FreezePen(p.BgWell, 0.8));
    }

    private static readonly ScheduleBarThemeCache DarkCache = ScheduleBarThemeCache.Create(ScadaThemePalette.GraphiteDark);
    private static readonly ScheduleBarThemeCache WarmCache = ScheduleBarThemeCache.Create(ScadaThemePalette.WarmSoft);
    private static readonly ScheduleBarThemeCache LightCache = ScheduleBarThemeCache.Create(ScadaThemePalette.WinCcLight);

    private bool _themeSubscribed;
    private Window? _hostWindow;

    /// <summary>
    /// Raised once when the operator releases a drag gesture (15-minute snapped).
    /// </summary>
    public event Action<int, int>? ScheduleWindowCommitted;

    public ScheduleWindowBarControl()
    {
        Height = 72;
        MinWidth = 300;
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

    private void OnThemeChanged(UiThemeMode _) =>
        UiDispatcher.Marshal(Dispatcher, InvalidateVisual);

    private int ActiveStart => _dragMode != DragMode.None ? _previewStart : NormalizeMinute(StartMinuteOfDay);
    private int ActiveEnd => _dragMode != DragMode.None ? _previewEnd : NormalizeMinute(EndMinuteOfDay);

    private static int NormalizeMinute(int min) => ((min % 1440) + 1440) % 1440;
    private static int ToAxisMin(int clockMin) => ((NormalizeMinute(clockMin) - 720) % 1440 + 1440) % 1440;

    private static int FromAxisX(double x, double width)
    {
        if (width <= 1.0) return 0;
        double ratio = Math.Clamp(x / width, 0.0, 1.0);
        int snapped = (int)Math.Round((ratio * 1440.0) / 15.0) * 15;
        return NormalizeMinute(snapped + 720);
    }

    private static string FmtTime(int min)
    {
        int m = NormalizeMinute(min);
        return $"{m / 60:D2}:{m % 60:D2}";
    }

    private static string FmtDuration(int startMin, int endMin)
    {
        int d = ((endMin - startMin) % 1440 + 1440) % 1440;
        return d == 0 ? "24h 00m" : $"{d / 60}h {d % 60:D2}m";
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double w = ActualWidth;
        if (w < 40) return;

        var pal = ScadaThemeManager.CurrentPalette;
        var cache = ScadaThemeManager.CurrentMode switch
        {
            UiThemeMode.WinCcLight => LightCache,
            UiThemeMode.Warm => WarmCache,
            _ => DarkCache
        };
        var wellBrush = pal.BgWell;
        var borderMinor = pal.BorderMinor;
        var steelBrush = pal.AccentSteel;
        var steelBg = pal.AccentSteelBg;
        var warnBrush = pal.AccentWarn;
        var textBrush = pal.TextPrimary;
        var secBrush = pal.TextSecondary;
        var mutedBrush = pal.TextMuted;
        var headerBrush = pal.TextHdr;

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        int startMin = ActiveStart;
        int endMin = ActiveEnd;
        int nowMin = NormalizeMinute(CurrentMinuteOfDay);

        string leftMeta = $"Start: {FmtTime(startMin)}  |  End: {FmtTime(endMin)}  |  Duration: {FmtDuration(startMin, endMin)}";
        string rightMeta = $"Centered on 00:00 (midnight)  |  Drag handles or bar (15 min snap)  |  Plant Time: {FmtTime(nowMin)}";

        var leftFt = new FormattedText(leftMeta, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, ConsolasBold, 10.5, textBrush, dpi);
        dc.DrawText(leftFt, new Point(0, 0));

        var rightFt = new FormattedText(rightMeta, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, ConsolasNormal, 9.5, mutedBrush, dpi);
        if (rightFt.Width + leftFt.Width + 16 < w)
        {
            dc.DrawText(rightFt, new Point(w - rightFt.Width, 1));
        }

        // Fixed automatic onshore Shadow Flicker bands (06:15-06:45 and 18:00-18:30),
        // drawn behind the draggable schedule span and visible even when Schedule is disabled.
        var trackRect = new Rect(0, TrackTop, w, TrackHeight);
        dc.DrawRectangle(wellBrush, cache.TrackBorderPen, trackRect);

        if (ShowShadowFlickerBands)
        {
            foreach (var (sMin, eMin) in new[] { (375, 405), (1080, 1110) })
            {
                double sx = (ToAxisMin(sMin) / 1440.0) * w;
                double ex = (ToAxisMin(eMin) / 1440.0) * w;
                double bw = Math.Max(3.0, ex - sx);
                dc.DrawRectangle(borderMinor, null, new Rect(sx, TrackTop + 1.0, bw, TrackHeight - 2.0));
            }
        }

        double trackOpacity = (IsScheduleEnabled && IsEnabled) ? 1.0 : 0.45;
        dc.PushOpacity(trackOpacity);

        // 2-hour gridlines with emphasized 00:00 midnight center line.
        for (int ah = 2; ah < 24; ah += 2)
        {
            int clockH = (ah + 12) % 24;
            double gx = (ah / 24.0) * w;
            var pen = clockH == 0
                ? cache.MidnightGridPen
                : (clockH % 6 == 0 ? cache.SixHourGridPen : cache.TwoHourGridPen);
            dc.DrawLine(pen, new Point(gx, TrackTop + 1), new Point(gx, TrackTop + TrackHeight - 1));
        }

        double sp = (ToAxisMin(startMin) / 1440.0) * w;
        double ep = (ToAxisMin(endMin) / 1440.0) * w;
        var spanPen = cache.SpanBorderPen;
        double spanTop = TrackTop + 3.0;
        double spanH = TrackHeight - 6.0;

        if (startMin == endMin)
        {
            dc.DrawRectangle(steelBg, null, new Rect(1, spanTop, Math.Max(0, w - 2), spanH));
            dc.DrawLine(spanPen, new Point(1, spanTop), new Point(w - 1, spanTop));
            dc.DrawLine(spanPen, new Point(1, spanTop + spanH), new Point(w - 1, spanTop + spanH));
        }
        else if (ToAxisMin(startMin) < ToAxisMin(endMin))
        {
            dc.DrawRectangle(steelBg, null, new Rect(sp, spanTop, Math.Max(2, ep - sp), spanH));
            dc.DrawLine(spanPen, new Point(sp, spanTop), new Point(ep, spanTop));
            dc.DrawLine(spanPen, new Point(sp, spanTop + spanH), new Point(ep, spanTop + spanH));
        }
        else
        {
            dc.DrawRectangle(steelBg, null, new Rect(1, spanTop, Math.Max(0, ep - 1), spanH));
            dc.DrawLine(spanPen, new Point(1, spanTop), new Point(ep, spanTop));
            dc.DrawLine(spanPen, new Point(1, spanTop + spanH), new Point(ep, spanTop + spanH));

            dc.DrawRectangle(steelBg, null, new Rect(sp, spanTop, Math.Max(0, w - sp - 1), spanH));
            dc.DrawLine(spanPen, new Point(sp, spanTop), new Point(w - 1, spanTop));
            dc.DrawLine(spanPen, new Point(sp, spanTop + spanH), new Point(w - 1, spanTop + spanH));
        }

        // Start & End draggable edge handles (drawn before live clock pip so the pip always sits on top)
        DrawHandle(dc, sp, steelBrush, wellBrush);
        DrawHandle(dc, ep, steelBrush, wellBrush);

        dc.Pop();

        // Amber live plant clock marker (always full opacity & highest Z-order above handles)
        double nowX = (ToAxisMin(nowMin) / 1440.0) * w;
        dc.DrawLine(cache.ClockHaloPen, new Point(nowX, TrackTop - 2.0), new Point(nowX, TrackTop + TrackHeight + 2.0));
        dc.DrawLine(cache.ClockLinePen, new Point(nowX, TrackTop - 2.0), new Point(nowX, TrackTop + TrackHeight + 2.0));

        var pipGeo = new StreamGeometry();
        using (var ctx = pipGeo.Open())
        {
            ctx.BeginFigure(new Point(nowX - 4.0, TrackTop - 6.0), isFilled: true, isClosed: true);
            ctx.LineTo(new Point(nowX + 4.0, TrackTop - 6.0), isStroked: true, isSmoothJoin: false);
            ctx.LineTo(new Point(nowX, TrackTop - 1.0), isStroked: true, isSmoothJoin: false);
        }
        pipGeo.Freeze();
        dc.DrawGeometry(warnBrush, cache.ClockPipOutlinePen, pipGeo);

        // Axis ticks (12:00 -> 00:00 -> 12:00)
        double tickY = TrackTop + TrackHeight + 3.0;
        for (int ah = 0; ah <= 24; ah += 2)
        {
            int clockH = (ah + 12) % 24;
            bool isMidnight = clockH == 0;
            string lbl = $"{clockH:D2}:00";
            var ft = new FormattedText(
                lbl,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                isMidnight ? ConsolasBold : ConsolasNormal,
                9.5,
                isMidnight ? headerBrush : secBrush,
                dpi);
            double tx = (ah / 24.0) * w;
            if (ah == 0) tx = 0;
            else if (ah == 24) tx = w - ft.Width;
            else tx -= ft.Width / 2.0;
            dc.DrawText(ft, new Point(tx, tickY));
        }
    }

    private static void DrawHandle(DrawingContext dc, double x, Brush fill, Brush notch)
    {
        var rect = new Rect(x - 4.5, TrackTop, 9.0, TrackHeight);
        dc.DrawRectangle(fill, null, rect);
        dc.DrawRectangle(notch, null, new Rect(x - 1.0, TrackTop + 9.0, 2.0, TrackHeight - 18.0));
    }

    private DragMode HitTestDrag(Point pt)
    {
        if (!IsScheduleEnabled || !IsEnabled || pt.Y < TrackTop - 2 || pt.Y > TrackTop + TrackHeight + 2)
        {
            return DragMode.None;
        }

        double w = ActualWidth;
        double sp = (ToAxisMin(NormalizeMinute(StartMinuteOfDay)) / 1440.0) * w;
        double ep = (ToAxisMin(NormalizeMinute(EndMinuteOfDay)) / 1440.0) * w;

        if (Math.Abs(pt.X - sp) <= HandleHalfWidth + 3) return DragMode.Start;
        if (Math.Abs(pt.X - ep) <= HandleHalfWidth + 3) return DragMode.End;

        int clickedMin = FromAxisX(pt.X, w);
        int s = NormalizeMinute(StartMinuteOfDay);
        int e = NormalizeMinute(EndMinuteOfDay);
        bool inSpan = s == e || (s < e ? (clickedMin >= s && clickedMin < e) : (clickedMin >= s || clickedMin < e));
        return inSpan ? DragMode.Move : DragMode.None;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var pt = e.GetPosition(this);
        if (_dragMode == DragMode.None)
        {
            Cursor = HitTestDrag(pt) switch
            {
                DragMode.Start or DragMode.End => Cursors.SizeWE,
                DragMode.Move => Cursors.SizeAll,
                _ => Cursors.Arrow
            };
            return;
        }

        double w = Math.Max(1.0, ActualWidth);
        if (_dragMode == DragMode.Start)
        {
            _previewStart = FromAxisX(pt.X, w);
        }
        else if (_dragMode == DragMode.End)
        {
            _previewEnd = FromAxisX(pt.X, w);
        }
        else if (_dragMode == DragMode.Move)
        {
            int deltaMin = (int)Math.Round((((pt.X - _dragStartX) / w) * 1440.0) / 15.0) * 15;
            _previewStart = NormalizeMinute(_origStart + deltaMin);
            _previewEnd = NormalizeMinute(_origEnd + deltaMin);
        }
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var pt = e.GetPosition(this);
        var mode = HitTestDrag(pt);
        if (mode == DragMode.None) return;

        _dragMode = mode;
        _dragStartX = pt.X;
        _origStart = NormalizeMinute(StartMinuteOfDay);
        _origEnd = NormalizeMinute(EndMinuteOfDay);
        _previewStart = _origStart;
        _previewEnd = _origEnd;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_dragMode == DragMode.None) return;

        bool changed = _previewStart != _origStart || _previewEnd != _origEnd;
        int nextStart = _previewStart;
        int nextEnd = _previewEnd;
        _dragMode = DragMode.None;
        ReleaseMouseCapture();
        Cursor = Cursors.Arrow;
        InvalidateVisual();

        if (changed)
        {
            StartMinuteOfDay = nextStart;
            EndMinuteOfDay = nextEnd;
            ScheduleWindowCommitted?.Invoke(nextStart, nextEnd);
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_dragMode != DragMode.None)
        {
            _dragMode = DragMode.None;
            InvalidateVisual();
        }
    }
}
