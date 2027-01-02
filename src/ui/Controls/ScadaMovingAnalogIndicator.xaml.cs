using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.Controls;

public enum ScadaMaiTrend
{
    Flat = 0,
    Up = 1,
    Down = 2
}

/// <summary>
/// Flat, borderless inline ISA-101 Moving Analog Indicator (MAI): shaded normal operating band,
/// amber warning tick, red critical tick, triangular value pointer, vertical hairline, and tabular trend arrow.
/// </summary>
public partial class ScadaMovingAnalogIndicator : UserControl
{
    private const double TrackWidth = 180.0;
    private const double TrackHeight = 20.0;
    private bool _themeSubscribed;
    private Window? _hostWindow;

    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(ScadaMovingAnalogIndicator),
        new PropertyMetadata(string.Empty, OnVisualChanged));
    public static readonly DependencyProperty MinValueProperty = DependencyProperty.Register(
        nameof(MinValue), typeof(double), typeof(ScadaMovingAnalogIndicator),
        new PropertyMetadata(0.0, OnVisualChanged));
    public static readonly DependencyProperty MaxValueProperty = DependencyProperty.Register(
        nameof(MaxValue), typeof(double), typeof(ScadaMovingAnalogIndicator),
        new PropertyMetadata(100.0, OnVisualChanged));
    public static readonly DependencyProperty NormalLowProperty = DependencyProperty.Register(
        nameof(NormalLow), typeof(double), typeof(ScadaMovingAnalogIndicator),
        new PropertyMetadata(20.0, OnVisualChanged));
    public static readonly DependencyProperty NormalHighProperty = DependencyProperty.Register(
        nameof(NormalHigh), typeof(double), typeof(ScadaMovingAnalogIndicator),
        new PropertyMetadata(80.0, OnVisualChanged));
    public static readonly DependencyProperty WarnThresholdProperty = DependencyProperty.Register(
        nameof(WarnThreshold), typeof(double), typeof(ScadaMovingAnalogIndicator),
        new PropertyMetadata(85.0, OnVisualChanged));
    public static readonly DependencyProperty CritThresholdProperty = DependencyProperty.Register(
        nameof(CritThreshold), typeof(double), typeof(ScadaMovingAnalogIndicator),
        new PropertyMetadata(95.0, OnVisualChanged));
    public static readonly DependencyProperty CurrentValueProperty = DependencyProperty.Register(
        nameof(CurrentValue), typeof(double), typeof(ScadaMovingAnalogIndicator),
        new PropertyMetadata(50.0, OnVisualChanged));
    public static readonly DependencyProperty UnitProperty = DependencyProperty.Register(
        nameof(Unit), typeof(string), typeof(ScadaMovingAnalogIndicator),
        new PropertyMetadata(string.Empty, OnVisualChanged));
    public static readonly DependencyProperty TrendProperty = DependencyProperty.Register(
        nameof(Trend), typeof(ScadaMaiTrend), typeof(ScadaMovingAnalogIndicator),
        new PropertyMetadata(ScadaMaiTrend.Flat, OnVisualChanged));
    public static readonly DependencyProperty IsCriticalProperty = DependencyProperty.Register(
        nameof(IsCritical), typeof(bool), typeof(ScadaMovingAnalogIndicator),
        new PropertyMetadata(false, OnVisualChanged));

    public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public double MinValue { get => (double)GetValue(MinValueProperty); set => SetValue(MinValueProperty, value); }
    public double MaxValue { get => (double)GetValue(MaxValueProperty); set => SetValue(MaxValueProperty, value); }
    public double NormalLow { get => (double)GetValue(NormalLowProperty); set => SetValue(NormalLowProperty, value); }
    public double NormalHigh { get => (double)GetValue(NormalHighProperty); set => SetValue(NormalHighProperty, value); }
    public double WarnThreshold { get => (double)GetValue(WarnThresholdProperty); set => SetValue(WarnThresholdProperty, value); }
    public double CritThreshold { get => (double)GetValue(CritThresholdProperty); set => SetValue(CritThresholdProperty, value); }
    public double CurrentValue { get => (double)GetValue(CurrentValueProperty); set => SetValue(CurrentValueProperty, value); }
    public string Unit { get => (string)GetValue(UnitProperty); set => SetValue(UnitProperty, value); }
    public ScadaMaiTrend Trend { get => (ScadaMaiTrend)GetValue(TrendProperty); set => SetValue(TrendProperty, value); }
    public bool IsCritical { get => (bool)GetValue(IsCriticalProperty); set => SetValue(IsCriticalProperty, value); }

    public ScadaMovingAnalogIndicator()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        RenderIndicator();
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
        RenderIndicator();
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
        UiDispatcher.Marshal(Dispatcher, RenderIndicator);

    private static void OnVisualChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ScadaMovingAnalogIndicator mai) mai.RenderIndicator();
    }

    private void RenderIndicator()
    {
        var p = ScadaThemeManager.CurrentPalette;
        PART_Label.Text = Label ?? string.Empty;

        string arrow = Trend switch
        {
            ScadaMaiTrend.Up => "↑",
            ScadaMaiTrend.Down => "↓",
            _ => "→"
        };
        string unitPart = string.IsNullOrWhiteSpace(Unit) ? string.Empty : $" {Unit}";
        PART_Value.Text = $"{CurrentValue.ToString("0.#", CultureInfo.InvariantCulture)}{unitPart} {arrow}";

        PART_Canvas.Children.Clear();
        double range = MaxValue - MinValue;
        if (range <= 1e-6 || !double.IsFinite(range)) range = 100.0;

        double Pct(double v) => Math.Clamp((v - MinValue) / range, 0.0, 1.0) * TrackWidth;
        double xVal = Pct(CurrentValue);
        double xN0 = Pct(NormalLow);
        double xN1 = Pct(NormalHigh);
        double xW = Pct(WarnThreshold);
        double xC = Pct(CritThreshold);

        // Background track
        var track = new Rectangle
        {
            Width = TrackWidth, Height = 10,
            Fill = p.MaiTrack,
            Stroke = p.BorderMinor,
            StrokeThickness = 1
        };
        Canvas.SetLeft(track, 0);
        Canvas.SetTop(track, 5);
        PART_Canvas.Children.Add(track);

        // Normal operating band
        var band = new Rectangle
        {
            Width = Math.Max(2.0, Math.Abs(xN1 - xN0)), Height = 8,
            Fill = p.MaiNormal
        };
        Canvas.SetLeft(band, Math.Min(xN0, xN1));
        Canvas.SetTop(band, 6);
        PART_Canvas.Children.Add(band);

        // Warning & Critical threshold ticks
        PART_Canvas.Children.Add(new Line { X1 = xW, Y1 = 2, X2 = xW, Y2 = 18, Stroke = p.Priority2Bg, StrokeThickness = 1.6 });
        PART_Canvas.Children.Add(new Line { X1 = xC, Y1 = 1, X2 = xC, Y2 = 19, Stroke = p.Priority1Bg, StrokeThickness = 2.0 });

        // Triangular value pointer (neutral when inside normal operating band; amber warn / red crit otherwise)
        bool inNormalBand = CurrentValue >= Math.Min(NormalLow, NormalHigh)
                            && CurrentValue <= Math.Max(NormalLow, NormalHigh);
        Brush pointerFill = IsCritical
            ? p.Priority1Bg
            : (inNormalBand ? p.MaiPointer : p.Priority2Bg);
        var tri = new Polygon
        {
            Fill = pointerFill,
            Stroke = p.BgWell,
            StrokeThickness = 0.6,
            Points = new PointCollection
            {
                new Point(xVal, 10),
                new Point(xVal - 4.5, 2),
                new Point(xVal + 4.5, 2)
            }
        };
        PART_Canvas.Children.Add(tri);
        PART_Canvas.Children.Add(new Line { X1 = xVal, Y1 = 4, X2 = xVal, Y2 = 17, Stroke = p.MaiPointer, StrokeThickness = 1.5 });
    }
}
