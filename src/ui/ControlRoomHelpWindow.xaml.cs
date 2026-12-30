using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using WindPark.Adapters.Session;
using WindPark.UI.Helpers;

namespace WindPark.UI;

public partial class ControlRoomHelpWindow : Window
{
    private const string AllowedHost = "windparksim.com";
    private readonly ISimulationSessionHost? _activeSession;

    public ControlRoomHelpWindow(ISimulationSessionHost? activeSession = null)
    {
        InitializeComponent();
        _activeSession = activeSession;
        DialogSizeMemory.Attach(this, "ControlRoomHelpWindow");
    }

    public static bool IsAllowedHelpUrl(string? url) =>
        !string.IsNullOrWhiteSpace(url)
        && Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
        && string.Equals(uri.Host, AllowedHost, StringComparison.OrdinalIgnoreCase);

    private void OpenHelpLink_Click(object sender, RoutedEventArgs e)
    {
        string? url = (sender as FrameworkElement)?.Tag as string;
        if (!IsAllowedHelpUrl(url))
        {
            WP_HELP_FOOTER_STATUS.Text = "Blocked invalid or unapproved help link.";
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(url!) { UseShellExecute = true });
            WP_HELP_FOOTER_STATUS.Text = $"Opened {url} in your default browser.";
        }
        catch (Exception ex)
        {
            WP_HELP_FOOTER_STATUS.Text = $"Unable to open browser for {url}: {ex.Message}";
        }
    }

    private void ExportDiagnosticsButton_Click(object sender, RoutedEventArgs e)
    {
        var result = DiagnosticExportHelper.ExportOfflineBundle(_activeSession, includeActiveSaveSlot: false);
        WP_HELP_FOOTER_STATUS.Text = result.SummaryMessage;
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
