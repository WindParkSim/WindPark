using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using WindPark.UI.Debug;

namespace WindPark.UI.Helpers;

/// <summary>
/// BL-090: Lightweight status-bar contextual hint tracker that surfaces hovered control
/// PlayerTip or disabled-interlock ToolTip explanations inside the bottom Win32 status bar
/// without showing intrusive floating hover popups.
/// </summary>
public sealed class StatusBarHintTracker : IDisposable
{
    private readonly Window _window;
    private readonly Action<string?> _onHintChanged;
    private string? _lastHint;
    private bool _disposed;

    public StatusBarHintTracker(Window window, Action<string?> onHintChanged)
    {
        _window = window ?? throw new ArgumentNullException(nameof(window));
        _onHintChanged = onHintChanged ?? throw new ArgumentNullException(nameof(onHintChanged));

        _window.PreviewMouseMove += OnPreviewMouseMove;
        _window.MouseLeave += OnMouseLeave;
    }

    /// <summary>
    /// Resolves the most relevant player-safe contextual hint for the visual element under
    /// the pointer, prioritizing disabled-control interlock messages over routine PlayerTips.
    /// </summary>
    public static string? ResolveHintFromElement(DependencyObject? source)
    {
        var current = source;
        for (int depth = 0; depth < 24 && current is not null; depth++)
        {
            if (current is FrameworkElement fe)
            {
                if (!fe.IsEnabled && fe.ToolTip is string disabledTip && IsPlayerSafeHint(disabledTip))
                {
                    return disabledTip.Trim();
                }

                string? playerTip = DebugTag.GetPlayerTip(fe);
                if (!string.IsNullOrWhiteSpace(playerTip) && IsPlayerSafeHint(playerTip))
                {
                    return playerTip.Trim();
                }

                if (fe.ToolTip is string tip && IsPlayerSafeHint(tip))
                {
                    return tip.Trim();
                }
            }

            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return null;
    }

    private static bool IsPlayerSafeHint(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string trimmed = text.Trim();
        return !trimmed.StartsWith("[WP-", StringComparison.OrdinalIgnoreCase);
    }

    private void OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        string? resolved = ResolveHintFromElement(e.OriginalSource as DependencyObject);
        PublishIfChanged(resolved);
    }

    private void OnMouseLeave(object sender, MouseEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        PublishIfChanged(null);
    }

    private void PublishIfChanged(string? hint)
    {
        if (string.Equals(_lastHint, hint, StringComparison.Ordinal))
        {
            return;
        }

        _lastHint = hint;
        _onHintChanged(hint);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _window.PreviewMouseMove -= OnPreviewMouseMove;
        _window.MouseLeave -= OnMouseLeave;
    }
}
