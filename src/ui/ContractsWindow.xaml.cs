using System.Windows;
using System.Windows.Controls;
using WindPark.Adapters.Session;
using WindPark.Contracts.Diagnostics;
using WindPark.Contracts.Runtime;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class ContractsWindow : Window
{
    private readonly ISimulationSessionHost _session;
    private readonly ContractsViewModel _viewModel;
    private readonly UiSnapshotCoalescer _snapshotCoalescer;

    public ContractsWindow(ISimulationSessionHost session)
    {
        InitializeComponent();
        DialogSizeMemory.Attach(this, "ContractsWindow");

        _session = session;
        _viewModel = new ContractsViewModel(session);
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

    private void ContractGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is DataGrid grid && grid.SelectedItem is ContractCatalogRow row)
        {
            _viewModel.SelectedContract = row;
        }
    }

    private void AcceptButton_Click(object sender, RoutedEventArgs e) =>
        _viewModel.AcceptSelected();

    private void AbandonButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ActiveContractSlotRow slot })
        {
            return;
        }

        var dlg = new ConfirmActionDialog(
            title: "ABANDON ACTIVE CONTRACT",
            targetLine: slot.Title,
            impactSummary: "Abandoning forfeits all accumulated progress and starts a 7-day re-enrollment cooldown.",
            isHighRisk: false)
        {
            Owner = this
        };

        if (dlg.ShowDialog() == true)
        {
            _viewModel.AbandonContract(slot.ContractId, slot.Title);
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
