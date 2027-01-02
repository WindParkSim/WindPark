using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WindPark.UI.Audio;
using WindPark.UI.Rendering;
using WindPark.UI.Theme;

namespace WindPark.UI.Controls;

/// <summary>
/// Slim 1-line static breaker legend footer mounted directly beneath the Plant &amp; Grid Mimic
/// viewport in both the embedded tab and standalone pop-out wallboard (BL-121).
/// Reuses <see cref="PlantGridDiagramRenderer.DrawLegendBreakerGlyph"/> for exact symbol and theme parity.
/// </summary>
public partial class PlantMimicLegendBar : UserControl
{
    private static readonly FontFamily ConsolasFont = new("Consolas");

    private static readonly (MimicSwitchKind Kind, string Label)[] LegendEntries =
    [
        (MimicSwitchKind.FLOW, "Closed (Flow)"),
        (MimicSwitchKind.IDLE_CLOSED, "Closed (Idle)"),
        (MimicSwitchKind.OPEN, "Open"),
        (MimicSwitchKind.FAULT, "Fault / Trip"),
        (MimicSwitchKind.LOTO, "LOTO"),
        (MimicSwitchKind.COMMS_LOSS, "Comms Loss")
    ];

    private bool _themeSubscribed;
    private Window? _hostWindow;

    public PlantMimicLegendBar()
    {
        InitializeComponent();
        RebuildLegendItems();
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
        RebuildLegendItems();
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

    private void OnThemeChanged(UiThemeMode _)
    {
        if (Dispatcher.CheckAccess())
        {
            RebuildLegendItems();
        }
        else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
        {
            Dispatcher.BeginInvoke(RebuildLegendItems);
        }
    }

    private void RebuildLegendItems()
    {
        LegendItemsPanel.Children.Clear();
        for (int i = 0; i < LegendEntries.Length; i++)
        {
            var (kind, label) = LegendEntries[i];
            var item = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = i == LegendEntries.Length - 1 ? new Thickness(0) : new Thickness(0, 0, 12, 0)
            };

            var glyph = new Canvas
            {
                Width = 12,
                Height = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 0),
                IsHitTestVisible = false
            };
            PlantGridDiagramRenderer.DrawLegendBreakerGlyph(glyph, kind);
            item.Children.Add(glyph);

            var tb = new TextBlock
            {
                Text = label,
                FontFamily = ConsolasFont,
                FontSize = 9.8,
                VerticalAlignment = VerticalAlignment.Center
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "ScadaSecondaryTextBrush");
            item.Children.Add(tb);

            LegendItemsPanel.Children.Add(item);
        }
    }
}
