using System.Windows;
using System.Windows.Controls;
using WindPark.UI.Audio;
using WindPark.UI.Theme;

namespace WindPark.UI.Settings;

public partial class PlantSettingsSection : UserControl
{
    private bool _subscribed;

    public PlantSettingsSection()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (!_subscribed)
            {
                ScadaThemeManager.ThemeChanged += OnThemeChanged;
                _subscribed = true;
            }
            SyncThemeButtons();
        };
        Unloaded += (_, _) =>
        {
            if (_subscribed)
            {
                ScadaThemeManager.ThemeChanged -= OnThemeChanged;
                _subscribed = false;
            }
        };
        SyncThemeButtons();
    }

    private void OnThemeChanged(UiThemeMode _)
    {
        if (Dispatcher.CheckAccess()) SyncThemeButtons();
        else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished) Dispatcher.BeginInvoke(SyncThemeButtons);
    }

    private void SyncThemeButtons()
    {
        bool isLight = ScadaThemeManager.CurrentMode == UiThemeMode.WinCcLight;
        ScadaControlState.SetVisualState(WP_SETTINGS_THEME_DARK_BTN, isLight ? ScadaButtonVisualState.Normal : ScadaButtonVisualState.Selected);
        ScadaControlState.SetVisualState(WP_SETTINGS_THEME_LIGHT_BTN, isLight ? ScadaButtonVisualState.Selected : ScadaButtonVisualState.Normal);
    }

    private void ThemeDarkButton_Click(object sender, RoutedEventArgs e) => ApplyAndPersistTheme(UiThemeMode.GraphiteDark);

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
