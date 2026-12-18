using System.Windows;
using WindPark.Adapters.Session;
using WindPark.Contracts.Runtime;
using WindPark.UI.Helpers;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class WorkOrderDetailWindow : Window
{
    private readonly ISimulationSessionHost _session;
    private readonly WorkOrderDetailViewModel _viewModel;

    public WorkOrderDetailWindow(ISimulationSessionHost session, string workOrderId)
    {
        InitializeComponent();
        DialogSizeMemory.Attach(this, "WorkOrderDetailWindow");

        _session = session;
        _viewModel = new WorkOrderDetailViewModel(session, workOrderId);
        DataContext = _viewModel;

        _session.SnapshotUpdated += OnSnapshotUpdated;
        Closed += (_, _) => _session.SnapshotUpdated -= OnSnapshotUpdated;
    }

    public string? LastActionStatus { get; private set; }

    private void OnSnapshotUpdated(ScadaSnapshot snapshot)
    {
        Dispatcher.BeginInvoke(() => _viewModel.RefreshFromSnapshot(snapshot));
    }

    private void ApplyPriorityButton_Click(object sender, RoutedEventArgs e)
    {
        var cmd = _viewModel.BuildUpdatePriorityCommand();
        if (cmd is null) return;

        var res = _session.SubmitCommand(cmd);
        LastActionStatus = res.IsValid
            ? $"Updated work order {_viewModel.WorkOrderId} priority to {_viewModel.SelectedPriority}."
            : $"Priority update rejected: {res.RejectionReason}";

        if (res.IsValid)
        {
            Close();
        }
    }

    private void CancelOrderButton_Click(object sender, RoutedEventArgs e)
    {
        var cmd = _viewModel.BuildCancelCommand();
        if (cmd is null) return;

        string title = _viewModel.IsEmergencyServiceOrder
            ? "CONFIRM EMERGENCY SERVICES STAND-DOWN"
            : "CONFIRM WORK ORDER CANCELLATION";

        string targetLine = _viewModel.IsEmergencyServiceOrder
            ? $"STAND DOWN 911  →  {_viewModel.WorkOrderId}"
            : $"CANCEL WORK ORDER  →  {_viewModel.WorkOrderId}";

        var confirm = new ConfirmActionDialog(
            title: title,
            targetLine: targetLine,
            impactSummary: _viewModel.CancelConfirmationSummary,
            isHighRisk: _viewModel.ComputedCancellationFeeUsd > 0.0 || _viewModel.IsEmergencyServiceOrder)
        {
            Owner = this
        };

        if (confirm.ShowDialog() != true)
        {
            return;
        }

        var res = _session.SubmitCommand(cmd);
        LastActionStatus = res.IsValid
            ? $"Cancelled work order {_viewModel.WorkOrderId}."
            : $"Cancellation rejected: {res.RejectionReason}";

        if (res.IsValid)
        {
            Close();
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
