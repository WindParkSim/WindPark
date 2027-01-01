using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WindPark.UI.Helpers;

/// <summary>
/// Loads WindPark.ico preserving all embedded native resolutions (16..256px) so Windows titlebars,
/// Alt-Tab switchers, and taskbar buttons always select the crispest native frame.
/// </summary>
public static class AppIconHelper
{
    public const string UiPackUriString = "pack://application:,,,/WindPark.UI;component/Assets/WindPark.ico";
    private const string AppFallbackUriString = "pack://application:,,,/Assets/WindPark.ico";

    private static readonly object SyncRoot = new();
    private static ImageSource? _sharedIcon;
    private static bool _classHandlerRegistered;

    public static ImageSource? SharedIcon
    {
        get
        {
            if (_sharedIcon is not null)
            {
                return _sharedIcon;
            }

            lock (SyncRoot)
            {
                if (_sharedIcon is not null)
                {
                    return _sharedIcon;
                }

                _sharedIcon = TryLoadMultiResIcon(UiPackUriString)
                    ?? TryLoadMultiResIcon(AppFallbackUriString);
                return _sharedIcon;
            }
        }
    }

    public static void ApplyToWindow(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (window.Icon is null && SharedIcon is { } icon)
        {
            window.Icon = icon;
        }
    }

    public static void RegisterGlobalWindowIcon()
    {
        lock (SyncRoot)
        {
            if (_classHandlerRegistered)
            {
                return;
            }

            if (SharedIcon is { } icon)
            {
                try
                {
                    // Set default Window.Icon metadata so every WPF Window carries the 7-frame ICO
                    // BEFORE Win32 CreateWindowEx / HSHELL_WINDOWCREATED fires (prevents blank taskbar icons).
                    Window.IconProperty.OverrideMetadata(
                        typeof(Window),
                        new FrameworkPropertyMetadata(icon));
                    _classHandlerRegistered = true;
                    return;
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                {
                    // Fallback for test hosts that already registered metadata or instantiated a Window.
                    Trace.TraceWarning($"AppIconHelper: OverrideMetadata unavailable, using Loaded fallback: {ex.Message}");
                }
            }

            EventManager.RegisterClassHandler(
                typeof(Window),
                FrameworkElement.LoadedEvent,
                new RoutedEventHandler((sender, _) =>
                {
                    if (sender is Window win)
                    {
                        ApplyToWindow(win);
                    }
                }));
            _classHandlerRegistered = true;
        }
    }

    private static ImageSource? TryLoadMultiResIcon(string uriString)
    {
        try
        {
            var uri = new Uri(uriString, UriKind.Absolute);
            // BitmapFrame.Create preserves the entire IconBitmapDecoder (all 7 frames: 16..256px),
            // letting WPF pick native 16/24px for ICON_SMALL and 32/48px for ICON_BIG.
            var frame = BitmapFrame.Create(uri, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            frame.Freeze();
            return frame;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"AppIconHelper: Failed to load icon from '{uriString}': {ex.Message}");
            return null;
        }
    }
}
