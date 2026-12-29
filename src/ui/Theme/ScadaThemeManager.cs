using System.Windows;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;

namespace WindPark.UI.Theme;

/// <summary>
/// Runtime dual-theme coordinator that swaps Graphite Dark and WinCC Light resource dictionaries
/// on Application.Current and broadcasts ThemeChanged to ViewModels and Canvas renderers.
/// </summary>
public static class ScadaThemeManager
{
    private const string DarkUriString = "pack://application:,,,/WindPark.UI;component/Theme/ScadaTheme.Dark.xaml";
    private const string LightUriString = "pack://application:,,,/WindPark.UI;component/Theme/ScadaTheme.Light.xaml";

    public static UiThemeMode CurrentMode { get; private set; } = UiThemeMode.GraphiteDark;

    public static ScadaThemePalette CurrentPalette =>
        CurrentMode == UiThemeMode.WinCcLight ? ScadaThemePalette.WinCcLight : ScadaThemePalette.GraphiteDark;

    public static bool IsLightMode => CurrentMode == UiThemeMode.WinCcLight;

    public static event Action<UiThemeMode>? ThemeChanged;

    public static int ThemeChangedSubscriberCount => ThemeChanged?.GetInvocationList().Length ?? 0;

    public static void ApplyTheme(UiThemeMode mode, bool forceBroadcast = false)
    {
        bool changed = CurrentMode != mode;
        CurrentMode = mode;

        TrySwapApplicationPalette(mode);

        if (changed || forceBroadcast)
        {
            ThemeChanged?.Invoke(mode);
        }
    }

    private static void TrySwapApplicationPalette(UiThemeMode mode)
    {
        var app = Application.Current;
        if (app is null)
        {
            return;
        }

        void Swap()
        {
            string targetUri = mode == UiThemeMode.WinCcLight ? LightUriString : DarkUriString;
            var merged = app.Resources.MergedDictionaries;

            ResourceDictionary? existing = null;
            int existingIndex = -1;
            for (int i = 0; i < merged.Count; i++)
            {
                var src = merged[i].Source?.OriginalString;
                if (src is not null &&
                    (src.EndsWith("Theme/ScadaTheme.Dark.xaml", StringComparison.OrdinalIgnoreCase)
                     || src.EndsWith("Theme/ScadaTheme.Light.xaml", StringComparison.OrdinalIgnoreCase)))
                {
                    existing = merged[i];
                    existingIndex = i;
                    break;
                }
            }

            if (existing is not null &&
                existing.Source?.OriginalString is { } currentSrc &&
                string.Equals(currentSrc, targetUri, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            ResourceDictionary replacement;
            try
            {
                replacement = new ResourceDictionary { Source = new Uri(targetUri, UriKind.Absolute) };
            }
            catch
            {
                // Headless unit-test hosts without pack URI registration safely keep CurrentMode updated.
                return;
            }

            if (existingIndex >= 0)
            {
                merged[existingIndex] = replacement;
            }
            else
            {
                merged.Insert(0, replacement);
            }
        }

        UiDispatcher.Marshal(app.Dispatcher, Swap);
    }
}
