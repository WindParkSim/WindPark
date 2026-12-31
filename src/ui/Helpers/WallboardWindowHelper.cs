using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace WindPark.UI.Helpers;

/// <summary>
/// Shared F11 / Esc borderless fullscreen controller for multi-monitor SCADA wallboard pop-out windows
/// (<c>PlantMimicWindow</c>, <c>SiteMapPopoutWindow</c>, <c>SwitchyardOneLinePopoutWindow</c>, <c>TurbineVisualPopoutWindow</c>).
/// </summary>
public sealed class WallboardFullscreenController
{
    private bool _isFullscreen;
    private WindowStyle _savedWindowStyle = WindowStyle.SingleBorderWindow;
    private WindowState _savedWindowState = WindowState.Normal;
    private ResizeMode _savedResizeMode = ResizeMode.CanResize;

    public bool IsFullscreen => _isFullscreen;

    public void Toggle(Window window, Button? fullscreenButton = null)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (_isFullscreen)
        {
            Exit(window, fullscreenButton);
            return;
        }

        _savedWindowStyle = window.WindowStyle;
        _savedWindowState = window.WindowState;
        _savedResizeMode = window.ResizeMode;
        window.WindowStyle = WindowStyle.None;
        window.ResizeMode = ResizeMode.NoResize;
        window.WindowState = WindowState.Normal;
        window.WindowState = WindowState.Maximized;
        _isFullscreen = true;
        if (fullscreenButton is not null)
        {
            fullscreenButton.Content = "Exit Fullscreen";
            fullscreenButton.ToolTip = "Exit fullscreen wallboard mode (Esc)";
        }
    }

    public void Exit(Window window, Button? fullscreenButton = null)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (!_isFullscreen)
        {
            return;
        }

        window.WindowStyle = _savedWindowStyle;
        window.ResizeMode = _savedResizeMode;
        window.WindowState = _savedWindowState;
        _isFullscreen = false;
        if (fullscreenButton is not null)
        {
            fullscreenButton.Content = "Fullscreen";
            fullscreenButton.ToolTip = "Toggle borderless fullscreen wallboard mode (F11; Esc to exit)";
        }
    }

    public bool HandleKeyDown(Window window, KeyEventArgs e, Button? fullscreenButton = null)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(e);

        if (e.Key == Key.F11)
        {
            Toggle(window, fullscreenButton);
            e.Handled = true;
            return true;
        }

        if (e.Key == Key.Escape && _isFullscreen)
        {
            Exit(window, fullscreenButton);
            e.Handled = true;
            return true;
        }

        return false;
    }
}
