using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.Controls;

public enum ScadaPriorityTier
{
    Critical = 1,
    Warning = 2,
    Advisory = 3,
    Info = 4,
    Loto = 5
}

/// <summary>
/// Redundant ISA-101 / ISA-18.2 geometric priority badge (color + distinct shape + numeral/padlock).
/// P1 Red Square "1", P2 Amber Triangle "2", P3 Yellow Diamond "3", P4 Steel Circle "4", LOTO Hatched Grey Padlock.
/// </summary>
public partial class ScadaPriorityBadge : UserControl
{
    private static readonly FontFamily BadgeFont = new("Segoe UI");
    private static readonly Geometry TriangleGeom = FreezeGeom("M 12,1.8 L 22.5,20.8 L 1.5,20.8 Z");
    private static readonly Geometry DiamondGeom = FreezeGeom("M 12,1.5 L 22.5,12 L 12,22.5 L 1.5,12 Z");
    private static readonly Geometry HatchGeom = FreezeGeom("M 2,10 L 10,2 M 2,18 L 18,2 M 8,22 L 22,8 M 16,22 L 22,16");
    private static readonly Geometry LotoClipGeom = FreezeRectClip(2, 2, 20, 20, 2, 2);
    private static readonly Geometry LotoShackleGeom = FreezeGeom("M 8.5,11 L 8.5,8.5 A 3.5,3.5 0 0 1 15.5,8.5 L 15.5,11");
    private static readonly Geometry LotoBodyGeom = FreezeGeom("M 8,10.8 L 16,10.8 A 1,1 0 0 1 17,11.8 L 17,17.8 A 1,1 0 0 1 16,18.8 L 8,18.8 A 1,1 0 0 1 7,17.8 L 7,11.8 A 1,1 0 0 1 8,10.8 Z");
    private static readonly SolidColorBrush LightOutline = ScadaThemePalette.Freeze(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush DarkOutline = ScadaThemePalette.Freeze(Color.FromArgb(0x2E, 0x00, 0x00, 0x00));

    private bool _themeSubscribed;
    private Window? _hostWindow;

    public static readonly DependencyProperty TierProperty = DependencyProperty.Register(
        nameof(Tier), typeof(ScadaPriorityTier), typeof(ScadaPriorityBadge),
        new PropertyMetadata(ScadaPriorityTier.Critical, OnVisualPropertyChanged));

    public static readonly DependencyProperty BadgeSizeProperty = DependencyProperty.Register(
        nameof(BadgeSize), typeof(double), typeof(ScadaPriorityBadge),
        new PropertyMetadata(22.0, OnSizeChanged));

    public static readonly DependencyProperty IsReadDimmedProperty = DependencyProperty.Register(
        nameof(IsReadDimmed), typeof(bool), typeof(ScadaPriorityBadge),
        new PropertyMetadata(false, OnOpacityChanged));

    public ScadaPriorityTier Tier
    {
        get => (ScadaPriorityTier)GetValue(TierProperty);
        set => SetValue(TierProperty, value);
    }

    public double BadgeSize
    {
        get => (double)GetValue(BadgeSizeProperty);
        set => SetValue(BadgeSizeProperty, value);
    }

    public bool IsReadDimmed
    {
        get => (bool)GetValue(IsReadDimmedProperty);
        set => SetValue(IsReadDimmedProperty, value);
    }

    public ScadaPriorityBadge()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        RenderBadge();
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
        RenderBadge();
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
        UiDispatcher.Marshal(Dispatcher, RenderBadge);

    private static void OnVisualPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ScadaPriorityBadge badge) badge.RenderBadge();
    }

    private static void OnSizeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ScadaPriorityBadge badge)
        {
            double sz = Math.Clamp(badge.BadgeSize, 10.0, 48.0);
            badge.PART_Viewbox.Width = sz;
            badge.PART_Viewbox.Height = sz;
        }
    }

    private static void OnOpacityChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ScadaPriorityBadge badge)
        {
            badge.PART_Viewbox.Opacity = badge.IsReadDimmed ? 0.72 : 1.0;
        }
    }

    private void RenderBadge()
    {
        double sz = Math.Clamp(BadgeSize, 10.0, 48.0);
        PART_Viewbox.Width = sz;
        PART_Viewbox.Height = sz;
        PART_Viewbox.Opacity = IsReadDimmed ? 0.72 : 1.0;
        PART_Canvas.Children.Clear();
        TextOptions.SetTextFormattingMode(PART_Viewbox, TextFormattingMode.Ideal);

        var p = ScadaThemeManager.CurrentPalette;
        switch (Tier)
        {
            case ScadaPriorityTier.Critical:
                DrawRect(p.Priority1Bg, LightOutline);
                DrawNumeral("1", p.Priority1Fg, 13.5, 4.0);
                break;
            case ScadaPriorityTier.Warning:
                DrawShape(TriangleGeom, p.Priority2Bg, DarkOutline);
                DrawNumeral("2", p.Priority2Fg, 11.5, 7.2);
                break;
            case ScadaPriorityTier.Advisory:
                DrawShape(DiamondGeom, p.Priority3Bg, DarkOutline);
                DrawNumeral("3", p.Priority3Fg, 11.5, 4.6);
                break;
            case ScadaPriorityTier.Info:
                var ell = new Ellipse
                {
                    Width = 20, Height = 20,
                    Fill = p.Priority4Bg,
                    Stroke = LightOutline,
                    StrokeThickness = 1
                };
                Canvas.SetLeft(ell, 2);
                Canvas.SetTop(ell, 2);
                PART_Canvas.Children.Add(ell);
                DrawNumeral("4", p.Priority4Fg, 13.0, 3.5);
                break;
            case ScadaPriorityTier.Loto:
                DrawRect(p.LotoBadgeBg, p.TextPrimary);
                var hatch = new Path { Data = HatchGeom, Stroke = DarkOutline, StrokeThickness = 1.5, Clip = LotoClipGeom };
                PART_Canvas.Children.Add(hatch);
                var shackle = new Path
                {
                    Data = LotoShackleGeom,
                    Stroke = p.LotoBadgeFg,
                    StrokeThickness = 2.0,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round
                };
                PART_Canvas.Children.Add(shackle);
                var body = new Path { Data = LotoBodyGeom, Fill = p.LotoBadgeFg };
                PART_Canvas.Children.Add(body);
                break;
        }
    }

    private void DrawRect(Brush fill, Brush stroke)
    {
        var rect = new Rectangle
        {
            Width = 20, Height = 20, RadiusX = 2, RadiusY = 2,
            Fill = fill,
            Stroke = stroke,
            StrokeThickness = stroke == DarkOutline || stroke == LightOutline ? 1.0 : 0.6
        };
        Canvas.SetLeft(rect, 2);
        Canvas.SetTop(rect, 2);
        PART_Canvas.Children.Add(rect);
    }

    private void DrawShape(Geometry geom, Brush fill, Brush stroke)
    {
        var path = new Path
        {
            Data = geom,
            Fill = fill,
            Stroke = stroke,
            StrokeThickness = 1.0,
            StrokeLineJoin = PenLineJoin.Round
        };
        PART_Canvas.Children.Add(path);
    }

    private void DrawNumeral(string text, Brush fg, double fontSize, double top)
    {
        var tb = new TextBlock
        {
            Text = text,
            Width = 24,
            TextAlignment = TextAlignment.Center,
            FontFamily = BadgeFont,
            FontSize = fontSize,
            FontWeight = FontWeights.ExtraBold,
            Foreground = fg
        };
        Canvas.SetLeft(tb, 0);
        Canvas.SetTop(tb, top);
        PART_Canvas.Children.Add(tb);
    }

    private static Geometry FreezeGeom(string data)
    {
        var g = Geometry.Parse(data);
        g.Freeze();
        return g;
    }

    private static Geometry FreezeRectClip(double x, double y, double w, double h, double rx, double ry)
    {
        var g = new RectangleGeometry(new Rect(x, y, w, h), rx, ry);
        g.Freeze();
        return g;
    }
}
