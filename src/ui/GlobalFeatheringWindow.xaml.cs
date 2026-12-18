using System.Windows;
using WindPark.Adapters.Presets;
using WindPark.Adapters.Session;
using WindPark.Contracts.Runtime;
using WindPark.UI.Helpers;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class GlobalFeatheringWindow : Window
{
    private readonly ISimulationSessionHost _session;
    private readonly GlobalFeatheringViewModel _viewModel;

    public GlobalFeatheringWindow(ISimulationSessionHost session, FeatheringProfileStore store)
    {
        InitializeComponent();
        DialogSizeMemory.Attach(this, "GlobalFeatheringWindow");
        _session = session;
        _viewModel = new GlobalFeatheringViewModel(session, store);
        _viewModel.ConfirmFleetSupervisoryAction = ConfirmFleetAction;
        DataContext = _viewModel;

        _session.SnapshotUpdated += OnSnapshotUpdated;
        Closed += (_, _) => _session.SnapshotUpdated -= OnSnapshotUpdated;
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

    private void OnSnapshotUpdated(ScadaSnapshot snapshot)
    {
        Dispatcher.BeginInvoke(() => _viewModel.ApplySnapshot(snapshot));
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
