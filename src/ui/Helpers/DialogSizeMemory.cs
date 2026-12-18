using System.Windows;

namespace WindPark.UI.Helpers;

/// <summary>
/// Remembers user-resized Width and Height for operational WPF dialogs within the current game session.
/// </summary>
public static class DialogSizeMemory
{
    private static readonly Dictionary<string, Size> SavedSizes = new(StringComparer.OrdinalIgnoreCase);

    public static void Attach(Window window, string dialogKey)
    {
        if (SavedSizes.TryGetValue(dialogKey, out var saved))
        {
            var workArea = SystemParameters.WorkArea;
            double minW = window.MinWidth > 0 ? window.MinWidth : 380;
            double minH = window.MinHeight > 0 ? window.MinHeight : 260;
            double maxW = Math.Max(minW, workArea.Width - 40);
            double maxH = Math.Max(minH, workArea.Height - 40);

            window.SizeToContent = SizeToContent.Manual;
            window.Width = Math.Clamp(saved.Width, minW, maxW);
            window.Height = Math.Clamp(saved.Height, minH, maxH);
        }

        window.SizeChanged += (_, _) =>
        {
            if (window.WindowState == WindowState.Normal && window.ActualWidth > 0 && window.ActualHeight > 0)
            {
                SavedSizes[dialogKey] = new Size(window.ActualWidth, window.ActualHeight);
            }
        };

        window.Closing += (_, _) =>
        {
            if (window.WindowState == WindowState.Normal && window.ActualWidth > 0 && window.ActualHeight > 0)
            {
                SavedSizes[dialogKey] = new Size(window.ActualWidth, window.ActualHeight);
            }
        };
    }

    public static Size? TryGetSavedSize(string dialogKey) =>
        SavedSizes.TryGetValue(dialogKey, out var size) ? size : null;
}
