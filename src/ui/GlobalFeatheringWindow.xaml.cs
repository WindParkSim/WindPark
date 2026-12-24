using System.Windows;
using WindPark.Adapters.Presets;
using WindPark.Adapters.Session;
using WindPark.Contracts.Diagnostics;
using WindPark.Contracts.Runtime;
using WindPark.UI.Helpers;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class GlobalFeatheringWindow : Window
{
    private readonly ISimulationSessionHost _session;
    private readonly GlobalFeatheringViewModel _viewModel;
    private readonly UiSnapshotCoalescer _snapshotCoalescer;

    public GlobalFeatheringWindow(ISimulationSessionHost session, FeatheringProfileStore store)
    {
        InitializeComponent();
        DialogSizeMemory.Attach(this, "GlobalFeatheringWindow");
        _session = session;
        _viewModel = new GlobalFeatheringViewModel(session, store);
        _viewModel.ConfirmFleetSupervisoryAction = ConfirmFleetAction;
        DataContext = _viewModel;
        _snapshotCoalescer = new UiSnapshotCoalescer(
            Dispatcher,
            _viewModel.ApplySnapshot,
            perfMetric: WindParkPerfMetric.UiRefreshOtherConsolesMs,
            trackOpenConsoleWindow: true);

        _session.SnapshotUpdated += OnSnapshotUpdated;
        Closed += (_, _) =>
        {
            _snapshotCoalescer.Cancel();
            _session.SnapshotUpdated -= OnSnapshotUpdated;
        };
    }

    private bool ConfirmFleetAction(FleetSupervisoryConfirmRequest req)
    {
        var dialog = new ConfirmActionDialog(
            title: req.DialogTitle,
            targetLine: req.TargetLine,
            impactSummary: req.ImpactSummary,
            isHighRisk: req.IsHighRisk)
        {
            Owner = this
        };
        return dialog.ShowDialog() == true;
    }

    private void OnSnapshotUpdated(ScadaSnapshot snapshot) => _snapshotCoalescer.Post(snapshot);

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
