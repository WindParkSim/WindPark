using System.Windows;
using System.Windows.Controls;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.Settings;

public partial class PlantSettingsSection : UserControl
{
    private bool _themeSubscribed;
    private Window? _hostWindow;

    public PlantSettingsSection()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SyncThemeButtons();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_themeSubscribed)
        {
            ScadaThemeManager.ThemeChanged += OnThemeChanged;
            _themeSubscribed = true;
        }
        var win = Window.GetWindow(this);
        if (!ReferenceEquals(win, _hostWindow))
        {
            if (_hostWindow is not null)
            {
                _hostWindow.Closed -= OnHostWindowClosed;
            }
            _hostWindow = win;
            if (_hostWindow is not null)
            {
                _hostWindow.Closed += OnHostWindowClosed;
            }
        }
        SyncThemeButtons();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => DetachThemeSubscription();

    private void OnHostWindowClosed(object? sender, EventArgs e)
    {
        if (_hostWindow is not null)
        {
            _hostWindow.Closed -= OnHostWindowClosed;
            _hostWindow = null;
        }
        DetachThemeSubscription();
    }

    private void DetachThemeSubscription()
    {
        if (_themeSubscribed)
        {
            ScadaThemeManager.ThemeChanged -= OnThemeChanged;
            _themeSubscribed = false;
        }
    }

    private void OnThemeChanged(UiThemeMode _)
    {
        if (Dispatcher.CheckAccess()) SyncThemeButtons();
        else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished) Dispatcher.BeginInvoke(SyncThemeButtons);
    }

    private void SyncThemeButtons()
    {
        var mode = ScadaThemeManager.CurrentMode;
        ActionButton.SetState(WP_SETTINGS_THEME_DARK_BTN, ActionButtonDispatch.ResolveInstantToggle(mode == UiThemeMode.GraphiteDark));
        ActionButton.SetState(WP_SETTINGS_THEME_WARM_BTN, ActionButtonDispatch.ResolveInstantToggle(mode == UiThemeMode.Warm));
        ActionButton.SetState(WP_SETTINGS_THEME_LIGHT_BTN, ActionButtonDispatch.ResolveInstantToggle(mode == UiThemeMode.WinCcLight));
    }

    private void ThemeDarkButton_Click(object sender, RoutedEventArgs e) => ApplyAndPersistTheme(UiThemeMode.GraphiteDark);

    private void ThemeWarmButton_Click(object sender, RoutedEventArgs e) => ApplyAndPersistTheme(UiThemeMode.Warm);

    private void ThemeLightButton_Click(object sender, RoutedEventArgs e) => ApplyAndPersistTheme(UiThemeMode.WinCcLight);

    private void ApplyAndPersistTheme(UiThemeMode mode)
    {
        ScadaThemeManager.ApplyTheme(mode);
        try
        {
            var store = new UserSettingsStore();
            var settings = store.Load();
            settings.Appearance.Theme = mode;
            store.Save(settings);
        }
        catch
        {
            // Keep theme applied in-session even if user settings persistence is unavailable.
        }
        SyncThemeButtons();
    }
}
