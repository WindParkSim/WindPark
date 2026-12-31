using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace WindPark.UI.Controls;

/// <summary>
/// Locked Rev 6 24x22 Eye Watch Toggle button (zero Aero2 white chrome).
/// </summary>
public partial class ScadaWatchToggleButton : UserControl
{
    public static readonly DependencyProperty IsWatchedProperty = DependencyProperty.Register(
        nameof(IsWatched), typeof(bool), typeof(ScadaWatchToggleButton),
        new FrameworkPropertyMetadata(false));

    public static readonly DependencyProperty CommandProperty = DependencyProperty.Register(
        nameof(Command), typeof(ICommand), typeof(ScadaWatchToggleButton),
        new PropertyMetadata(null));

    public static readonly DependencyProperty CommandParameterProperty = DependencyProperty.Register(
        nameof(CommandParameter), typeof(object), typeof(ScadaWatchToggleButton),
        new PropertyMetadata(null));

    public bool IsWatched
    {
        get => (bool)GetValue(IsWatchedProperty);
        set => SetValue(IsWatchedProperty, value);
    }

    public ICommand? Command
    {
        get => (ICommand?)GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }

    public object? CommandParameter
    {
        get => GetValue(CommandParameterProperty);
        set => SetValue(CommandParameterProperty, value);
    }

    public ScadaWatchToggleButton()
    {
        InitializeComponent();
        PART_Button.Click += OnButtonClick;
        PART_Button.PreviewMouseDoubleClick += OnButtonPreviewMouseDoubleClick;
    }

    private static void OnButtonPreviewMouseDoubleClick(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void OnButtonClick(object sender, RoutedEventArgs e)
    {
        if (Command is null)
        {
            IsWatched = !IsWatched;
        }
    }
}
