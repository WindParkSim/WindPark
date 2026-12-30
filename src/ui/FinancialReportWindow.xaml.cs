using System.Windows;
using System.Windows.Input;
using WindPark.Adapters.Session;
using WindPark.Contracts.Diagnostics;
using WindPark.Contracts.Runtime;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class FinancialReportWindow : Window
{
    private readonly ISimulationSessionHost _session;
    private readonly FinancialReportViewModel _viewModel;
    private readonly Action? _openFinancialDashboard;
    private readonly UiSnapshotCoalescer _snapshotCoalescer;

    public FinancialReportWindow(ISimulationSessionHost session, Action? openFinancialDashboard = null)
    {
        InitializeComponent();
        DialogSizeMemory.Attach(this, "FinancialReportWindow");

        _session = session;
        _openFinancialDashboard = openFinancialDashboard;
        if (_openFinancialDashboard is null)
        {
            WP_FIN_DASHBOARD_BTN.Visibility = Visibility.Collapsed;
        }
        _viewModel = new FinancialReportViewModel(session);
        DataContext = _viewModel;
        _snapshotCoalescer = new UiSnapshotCoalescer(
            Dispatcher,
            _viewModel.RefreshFromSnapshot,
            perfMetric: WindParkPerfMetric.UiRefreshOtherConsolesMs,
            trackOpenConsoleWindow: true);

        _session.SnapshotUpdated += OnSnapshotUpdated;
        ScadaThemeManager.ThemeChanged += OnThemeChanged;
        Closed += (_, _) =>
        {
            _snapshotCoalescer.Cancel();
            ScadaThemeManager.ThemeChanged -= OnThemeChanged;
            _session.SnapshotUpdated -= OnSnapshotUpdated;
            DataContext = null;
        };
    }

    private void OnThemeChanged(UiThemeMode _)
    {
        if (Dispatcher.CheckAccess()) _viewModel.RefreshFromSnapshot(_session.CurrentSnapshot);
        else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished) Dispatcher.BeginInvoke(() => _viewModel.RefreshFromSnapshot(_session.CurrentSnapshot));
    }

    private void OnSnapshotUpdated(ScadaSnapshot snapshot) =>
        _snapshotCoalescer.Post(snapshot);

    private void LedgerGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (WP_FIN_LEDGER_GRID.SelectedItem is DailyFinancialRowItem row)
        {
            _viewModel.InspectDay(row);
        }
    }

    private void OpenFinancialDashboardButton_Click(object sender, RoutedEventArgs e) =>
        _openFinancialDashboard?.Invoke();

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
