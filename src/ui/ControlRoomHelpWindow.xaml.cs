using System.Windows;
using WindPark.Adapters.Session;
using WindPark.UI.Helpers;

namespace WindPark.UI;

public partial class ControlRoomHelpWindow : Window
{
    private readonly ISimulationSessionHost? _activeSession;

    public ControlRoomHelpWindow(ISimulationSessionHost? activeSession = null)
    {
        InitializeComponent();
        _activeSession = activeSession;
        DialogSizeMemory.Attach(this, "ControlRoomHelpWindow");
    }

    private void ExportDiagnosticsButton_Click(object sender, RoutedEventArgs e)
    {
        var result = DiagnosticExportHelper.ExportOfflineBundle(_activeSession, includeActiveSaveSlot: false);
        WP_HELP_FOOTER_STATUS.Text = result.SummaryMessage;
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
