using System.Windows;
using System.Windows.Input;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Diagnostics;
using WindPark.Contracts.Runtime;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class CrewDetailWindow : Window
{
    private readonly ISimulationSessionHost _session;
    private readonly CrewDetailViewModel _viewModel;
    private readonly UiSnapshotCoalescer _snapshotCoalescer;

    public string? LastActionStatus { get; private set; }

    public CrewDetailWindow(ISimulationSessionHost session, string crewId)
    {
        InitializeComponent();
        _session = session;
        _viewModel = new CrewDetailViewModel(session, crewId);
        DataContext = _viewModel;
        _snapshotCoalescer = new UiSnapshotCoalescer(
            Dispatcher,
            _viewModel.ApplySnapshot,
            perfMetric: WindParkPerfMetric.UiRefreshOtherConsolesMs,
            trackOpenConsoleWindow: true);
        DialogSizeMemory.AttachVariableContentFit(this, WP_CREWDET_SCROLL);

        _session.SnapshotUpdated += OnSnapshotUpdated;
        ScadaThemeManager.ThemeChanged += OnThemeChanged;
        Closed += (_, _) =>
        {
            _snapshotCoalescer.Cancel();
            _session.SnapshotUpdated -= OnSnapshotUpdated;
            ScadaThemeManager.ThemeChanged -= OnThemeChanged;
        };
    }

    private void OnThemeChanged(UiThemeMode _)
    {
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            {
                Dispatcher.BeginInvoke(() => _viewModel.ApplySnapshot(_session.CurrentSnapshot));
            }
            return;
        }
        _viewModel.ApplySnapshot(_session.CurrentSnapshot);
    }

    private void OnSnapshotUpdated(ScadaSnapshot snapshot) => _snapshotCoalescer.Post(snapshot);

    private void BeginRenameButton_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.BeginRename();
        UiDispatcher.Post(Dispatcher, () =>
        {
            WP_CREWDET_RENAME_BOX.Focus();
            WP_CREWDET_RENAME_BOX.SelectAll();
        });
    }

    private void SaveRenameButton_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SaveRename())
        {
            LastActionStatus = _viewModel.FooterStatusMessage;
        }
    }

    private void CancelRenameButton_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.CancelRename();
    }

    private void RenameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            SaveRenameButton_Click(sender, e);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            _viewModel.CancelRename();
        }
    }

    private void OpenActiveWorkOrder_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_viewModel.ActiveWorkOrderId))
        {
            return;
        }

        var dialog = new WorkOrderDetailWindow(_session, _viewModel.ActiveWorkOrderId)
        {
            Owner = this
        };
        dialog.ShowDialog();
        if (!string.IsNullOrWhiteSpace(dialog.LastActionStatus))
        {
            _viewModel.FooterStatusMessage = dialog.LastActionStatus;
            LastActionStatus = dialog.LastActionStatus;
        }
        _viewModel.ApplySnapshot(_session.CurrentSnapshot);
    }

    private void OrderCrewRest_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.CanOrderCrewRest)
        {
            return;
        }

        var confirm = new ConfirmActionDialog(
            title: "CONFIRM MANDATORY 24-HOUR CREW REST",
            targetLine: $"{_viewModel.HeaderPrefix}{_viewModel.CustomNameDisplay.ToUpperInvariant()}  ->  24-HOUR MANDATORY CREW REST",
            impactSummary: $"Place {_viewModel.CustomNameDisplay} off duty for 24 hours. Crew unavailable for all dispatches, including emergencies. Stamina recovery rate: 5x.",
            isHighRisk: true)
        {
            Owner = this
        };

        if (confirm.ShowDialog() != true)
        {
            _viewModel.FooterStatusMessage = $"Cancelled mandatory 24-hour crew rest order for {_viewModel.CustomNameDisplay}.";
            return;
        }

        var snap = _session.CurrentSnapshot;
        var res = _session.SubmitCommand(new CommandEnvelope(
            CommandId: $"rest-crew-{snap.Tick}-{Guid.NewGuid():N}"[..24],
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: _viewModel.CrewId,
            CommandType: CommandType.ORDER_CREW_REST,
            Payload: new Dictionary<string, string> { ["crewId"] = _viewModel.CrewId }));

        if (res.IsValid)
        {
            _viewModel.MarkCrewRestOrdered();
            string msg = $"Command queued: Mandatory 24-hour rest ordered for {_viewModel.CustomNameDisplay}.";
            _viewModel.FooterStatusMessage = msg;
            LastActionStatus = msg;
        }
        else
        {
            _viewModel.FooterStatusMessage = res.RejectionReason ?? "Crew rest command rejected.";
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
