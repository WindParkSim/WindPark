using System.Windows;
using WindPark.Adapters.Session;
using WindPark.Contracts.Diagnostics;
using WindPark.Contracts.Runtime;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class WorkOrderDetailWindow : Window
{
    private readonly ISimulationSessionHost _session;
    private readonly WorkOrderDetailViewModel _viewModel;
    private readonly UiSnapshotCoalescer _snapshotCoalescer;

    public WorkOrderDetailWindow(ISimulationSessionHost session, string workOrderId)
    {
        InitializeComponent();
        if (!DialogSizeMemory.IsSuspended && DialogSizeMemory.TryGetSavedSize("WorkOrderDetailWindow") is null)
        {
            var bounds = DispatchOrderWindow.ComputeInitialBounds(
                Width, Height, MinWidth, MinHeight, SystemParameters.WorkArea, ownerBounds: null);
            Width = bounds.Width;
            Height = bounds.Height;
        }
        DialogSizeMemory.Attach(this, "WorkOrderDetailWindow");

        _session = session;
        _viewModel = new WorkOrderDetailViewModel(session, workOrderId);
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

    public string? LastActionStatus { get; private set; }

    private void OnSnapshotUpdated(ScadaSnapshot snapshot) => _snapshotCoalescer.Post(snapshot);

    private void SaveChangesButton_Click(object sender, RoutedEventArgs e)
    {
        bool anySubmitted = false;
        bool allValid = true;
        string? lastRejection = null;

        if (_viewModel.HasPriorityOrAssigneeChange)
        {
            var priCmd = _viewModel.BuildUpdatePriorityCommand();
            if (priCmd is not null)
            {
                var res = _session.SubmitCommand(priCmd);
                anySubmitted = true;
                if (!res.IsValid)
                {
                    allValid = false;
                    lastRejection = res.RejectionReason;
                }
            }
        }
        else if (_viewModel.HasNotesChange)
        {
            var metaCmd = _viewModel.BuildUpdateMetadataCommand();
            if (metaCmd is not null)
            {
                var res = _session.SubmitCommand(metaCmd);
                anySubmitted = true;
                if (!res.IsValid)
                {
                    allValid = false;
                    lastRejection = res.RejectionReason;
                }
            }
        }

        if (!anySubmitted) return;

        LastActionStatus = allValid
            ? $"Saved updates to work order {_viewModel.WorkOrderId}."
            : $"Update rejected: {lastRejection}";

        if (allValid)
        {
            Close();
        }
    }

    private void TicketView_LinkedTicketOpenRequested(object? sender, string linkedWorkOrderId)
    {
        if (string.IsNullOrWhiteSpace(linkedWorkOrderId)) return;
        var linkedWin = new WorkOrderDetailWindow(_session, linkedWorkOrderId)
        {
            Owner = this
        };
        linkedWin.ShowDialog();
    }

    private void ApproveOrderButton_Click(object sender, RoutedEventArgs e)
    {
        var cmd = _viewModel.BuildApproveCommand();
        if (cmd is null) return;

        var confirm = new ConfirmActionDialog(
            title: "CONFIRM WORK ORDER APPROVAL",
            targetLine: $"APPROVE & DISPATCH  →  {_viewModel.WorkOrderId}",
            impactSummary: _viewModel.ApproveConfirmationSummary,
            isHighRisk: false)
        {
            Owner = this
        };

        if (confirm.ShowDialog() != true)
        {
            return;
        }

        var res = _session.SubmitCommand(cmd);
        LastActionStatus = res.IsValid
            ? $"Approved and dispatched work order {_viewModel.WorkOrderId}."
            : $"Approval rejected: {res.RejectionReason}";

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
