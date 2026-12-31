using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace WindPark.UI.Controls;

/// <summary>
/// Borderless-at-rest inline entity link paired with locked Option A OpenInNew box-arrow icon
/// (replacing all bare diagonal arrow glyphs).
/// </summary>
public partial class ScadaOpenWindowLink : UserControl
{
    private static readonly FontFamily ConsolasFont = new("Consolas");
    private static readonly FontFamily SegoeUiFont = new("Segoe UI");

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(ScadaOpenWindowLink), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty CommandProperty = DependencyProperty.Register(
        nameof(Command), typeof(ICommand), typeof(ScadaOpenWindowLink), new PropertyMetadata(null));

    public static readonly DependencyProperty CommandParameterProperty = DependencyProperty.Register(
        nameof(CommandParameter), typeof(object), typeof(ScadaOpenWindowLink), new PropertyMetadata(null));

    public static readonly DependencyProperty IconSizeProperty = DependencyProperty.Register(
        nameof(IconSize), typeof(double), typeof(ScadaOpenWindowLink), new PropertyMetadata(11.0));

    public static readonly DependencyProperty UseMonospaceProperty = DependencyProperty.Register(
        nameof(UseMonospace), typeof(bool), typeof(ScadaOpenWindowLink), new PropertyMetadata(false, OnStyleChanged));

    public static readonly DependencyProperty IsBoldProperty = DependencyProperty.Register(
        nameof(IsBold), typeof(bool), typeof(ScadaOpenWindowLink), new PropertyMetadata(false, OnStyleChanged));

    public static readonly DependencyProperty TextForegroundProperty = DependencyProperty.Register(
        nameof(TextForeground), typeof(Brush), typeof(ScadaOpenWindowLink), new PropertyMetadata(null, OnStyleChanged));

    private static readonly DependencyPropertyKey EffectiveFontFamilyPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(EffectiveFontFamily), typeof(FontFamily), typeof(ScadaOpenWindowLink), new PropertyMetadata(SegoeUiFont));
    public static readonly DependencyProperty EffectiveFontFamilyProperty = EffectiveFontFamilyPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey EffectiveFontWeightPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(EffectiveFontWeight), typeof(FontWeight), typeof(ScadaOpenWindowLink), new PropertyMetadata(FontWeights.Normal));
    public static readonly DependencyProperty EffectiveFontWeightProperty = EffectiveFontWeightPropertyKey.DependencyProperty;

    public static readonly DependencyProperty EffectiveForegroundProperty = DependencyProperty.Register(
        nameof(EffectiveForeground), typeof(Brush), typeof(ScadaOpenWindowLink), new PropertyMetadata(null));

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public ICommand? Command { get => (ICommand?)GetValue(CommandProperty); set => SetValue(CommandProperty, value); }
    public object? CommandParameter { get => GetValue(CommandParameterProperty); set => SetValue(CommandParameterProperty, value); }
    public double IconSize { get => (double)GetValue(IconSizeProperty); set => SetValue(IconSizeProperty, value); }
    public bool UseMonospace { get => (bool)GetValue(UseMonospaceProperty); set => SetValue(UseMonospaceProperty, value); }
    public bool IsBold { get => (bool)GetValue(IsBoldProperty); set => SetValue(IsBoldProperty, value); }
    public Brush? TextForeground { get => (Brush?)GetValue(TextForegroundProperty); set => SetValue(TextForegroundProperty, value); }
    public FontFamily EffectiveFontFamily => (FontFamily)GetValue(EffectiveFontFamilyProperty);
    public FontWeight EffectiveFontWeight => (FontWeight)GetValue(EffectiveFontWeightProperty);
    public Brush EffectiveForeground => (Brush)GetValue(EffectiveForegroundProperty);

    public static readonly RoutedEvent ClickEvent = EventManager.RegisterRoutedEvent(
        nameof(Click), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(ScadaOpenWindowLink));

    public event RoutedEventHandler Click
    {
        add => AddHandler(ClickEvent, value);
        remove => RemoveHandler(ClickEvent, value);
    }

    private void PartButton_Click(object sender, RoutedEventArgs e)
    {
        RaiseEvent(new RoutedEventArgs(ClickEvent, this));
    }

    public ScadaOpenWindowLink()
    {
        InitializeComponent();
        Loaded += (_, _) => ApplyStyle();
        ApplyStyle();
    }

    private static void OnStyleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ScadaOpenWindowLink link) link.ApplyStyle();
    }

    private void ApplyStyle()
    {
        SetValue(EffectiveFontFamilyPropertyKey, UseMonospace ? ConsolasFont : SegoeUiFont);
        SetValue(EffectiveFontWeightPropertyKey, IsBold ? FontWeights.Bold : FontWeights.Normal);
        if (TextForeground is not null)
        {
            SetValue(EffectiveForegroundProperty, TextForeground);
        }
        else
        {
            SetResourceReference(EffectiveForegroundProperty, "ScadaTextBrush");
        }
    }
}
