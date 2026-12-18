using System.Windows;
using System.Windows.Input;
using WindPark.Adapters.Session;
using WindPark.Contracts.Runtime;
using WindPark.UI.Helpers;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class FinancialReportWindow : Window
{
    private readonly ISimulationSessionHost _session;
    private readonly FinancialReportViewModel _viewModel;

    public FinancialReportWindow(ISimulationSessionHost session)
    {
        InitializeComponent();
        DialogSizeMemory.Attach(this, "FinancialReportWindow");

        _session = session;
        _viewModel = new FinancialReportViewModel(session);
        DataContext = _viewModel;

        _session.SnapshotUpdated += OnSnapshotUpdated;
        Closed += (_, _) => _session.SnapshotUpdated -= OnSnapshotUpdated;
    }

    private void OnSnapshotUpdated(ScadaSnapshot snapshot) =>
        Dispatcher.BeginInvoke(() => _viewModel.RefreshFromSnapshot(snapshot));

    private void LedgerGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (WP_FIN_LEDGER_GRID.SelectedItem is DailyFinancialRowItem row)
        {
            _viewModel.InspectDay(row);
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
