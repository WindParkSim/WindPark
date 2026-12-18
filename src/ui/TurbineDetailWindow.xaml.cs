using System.Windows;
using WindPark.Adapters.Session;
using WindPark.Contracts.Runtime;
using WindPark.UI.Helpers;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class TurbineDetailWindow : Window
{
    private readonly ISimulationSessionHost _session;
    private readonly TurbineDetailViewModel _viewModel;

    public TurbineDetailWindow(ISimulationSessionHost session, string turbineId)
    {
        InitializeComponent();
        DialogSizeMemory.Attach(this, "TurbineDetailWindow");
        _session = session;
        _viewModel = new TurbineDetailViewModel(session, turbineId);
        _viewModel.ConfirmUnitEmergencyStop = ConfirmUnitEmergency;
        _viewModel.ConfirmRemoveLoto = ConfirmLotoRemoval;
        _viewModel.OpenDispatchDialogRequested = OpenPrepopulatedDispatch;
        _viewModel.OpenFilteredSensorsRequested = req => OpenFilteredSensorsRequested?.Invoke(req);
        DataContext = _viewModel;

        _session.SnapshotUpdated += OnSnapshotUpdated;
        Closed += (_, _) => _session.SnapshotUpdated -= OnSnapshotUpdated;
    }

    private void OpenPrepopulatedDispatch(DispatchPrepopulateRequest prepopulate)
    {
        var dialog = new DispatchOrderWindow(_session, prepopulate)
        {
            Owner = this
        };
        if (dialog.ShowDialog() == true && dialog.BuiltCommand is not null)
        {
            _session.SubmitCommand(dialog.BuiltCommand);
        }
    }

    private bool ConfirmUnitEmergency(string turbineId, double currentWindMps)
    {
        string windRisk = currentWindMps >= 14.0
            ? $"Site wind: {currentWindMps:F1} m/s. High-wind brake fire risk active (>= 14.0 m/s)."
            : $"Site wind: {currentWindMps:F1} m/s.";

        var dialog = new ConfirmActionDialog(
            title: "CONFIRM UNIT EMERGENCY STOP",
            targetLine: $"UNIT EMERGENCY STOP  ->  {turbineId.ToUpperInvariant()}",
            impactSummary:
                $"Engage mechanical holding brake on {turbineId}. Open unit breaker. Lock out unit until safety inspection and mechanical repair complete. {windRisk}",
            isHighRisk: true)
        {
            Owner = this
        };

        return dialog.ShowDialog() == true;
    }

    private bool ConfirmLotoRemoval(string turbineId)
    {
        var dialog = new ConfirmActionDialog(
            title: "CONFIRM LOTO REMOVAL",
            targetLine: $"REMOVE LOTO  ->  {turbineId.ToUpperInvariant()}",
            impactSummary: $"Remove LOTO isolation on {turbineId}. Return unit to operational control.",
            isHighRisk: false)
        {
            Owner = this
        };

        return dialog.ShowDialog() == true;
    }

    public Action<SensorFilterNavigationRequest>? OpenFilteredSensorsRequested { get; set; }

    public void FocusTurbine(string turbineId)
    {
        _viewModel.SwitchTurbine(turbineId, _session.CurrentSnapshot);
    }

    private void OnSnapshotUpdated(ScadaSnapshot snapshot)
    {
        Dispatcher.BeginInvoke(() => _viewModel.ApplySnapshot(snapshot));
    }

    private void RepowerUpgradeButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new TurbineUpgradeWindow(_session, initialTurbineId: _viewModel.TurbineId)
        {
            Owner = this
        };
        dialog.ShowDialog();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
