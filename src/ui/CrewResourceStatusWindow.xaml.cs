using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Diagnostics;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class CrewResourceStatusWindow : Window
{
    private readonly ISimulationSessionHost _session;
    private readonly CrewResourceStatusViewModel _viewModel;
    private readonly UiSnapshotCoalescer _snapshotCoalescer;

    public CrewResourceStatusWindow(ISimulationSessionHost session)
    {
        InitializeComponent();
        DialogSizeMemory.Attach(this, "CrewResourceStatusWindow");
        _session = session;
        _viewModel = new CrewResourceStatusViewModel(session.CurrentSnapshot, session);
        DataContext = _viewModel;
        _snapshotCoalescer = new UiSnapshotCoalescer(
            Dispatcher,
            _viewModel.ApplySnapshot,
            perfMetric: WindParkPerfMetric.UiRefreshOtherConsolesMs,
            trackOpenConsoleWindow: true);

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

    private void PostOpenPositionButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new PostOpenPositionDialog(_session)
        {
            Owner = this
        };
        if (dialog.ShowDialog() == true)
        {
            if (dialog.PostedTier is CrewExperienceTier postedTier)
            {
                _viewModel.MarkPositionPosted(
                    postedTier,
                    dialog.PostedEscrowUsd,
                    dialog.PostedHourlyPayrollUsd,
                    dialog.PostedLeadTimeDisplay ?? "pending",
                    _session.CurrentSnapshot);
            }
            if (!string.IsNullOrWhiteSpace(dialog.LastActionStatus))
            {
                _viewModel.ActionStatusMessage = dialog.LastActionStatus;
            }
        }
        else
        {
            _viewModel.ApplySnapshot(_session.CurrentSnapshot);
        }
    }

    private void CancelPostingButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button { Tag: OpenPositionCardItem posting })
        {
            return;
        }

        var confirm = new ConfirmActionDialog(
            title: "CONFIRM OPEN POSITION CANCELLATION",
            targetLine: $"{posting.ReservedUnitCode} {posting.TargetTitleDisplay.ToUpperInvariant()}",
            impactSummary: $"Cancel open position posting. Escrow refunded: ${posting.RefundUsd:N0} (80%). Non-refundable fee retained: ${posting.ForfeitUsd:N0} (20%). Reserved slot released immediately.",
            isHighRisk: true)
        {
            Owner = this
        };

        if (confirm.ShowDialog() != true)
        {
            return;
        }

        var snap = _session.CurrentSnapshot;
        var res = _session.SubmitCommand(new CommandEnvelope(
            CommandId: $"cnl-pos-{snap.Tick}-{Guid.NewGuid():N}"[..24],
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: posting.PostingId,
            CommandType: CommandType.CANCEL_OPEN_POSITION,
            Payload: new Dictionary<string, string> { ["postingId"] = posting.PostingId }));

        if (res.IsValid)
        {
            _viewModel.MarkPostingCancelled(posting.PostingId);
            _viewModel.ActionStatusMessage = $"Command queued: Cancelled {posting.ReservedUnitCode} posting (refund ${posting.RefundUsd:N0}).";
        }
        else
        {
            _viewModel.ActionStatusMessage = res.RejectionReason ?? "Cancellation command rejected.";
        }
    }

    private void DismissCrewButton_Click(object sender, RoutedEventArgs e)
    {
        var idleTarget = _viewModel.PlantCrews.LastOrDefault(static c => c.StatusLabel is "NOMINAL" or "FATIGUED");
        string payrollNote = idleTarget is not null
            ? $"Reduce recurring shift payroll by {idleTarget.HourlyPayrollDisplay}."
            : "Reduce recurring shift payroll by the dismissed crew's hourly rate.";
        var confirm = new ConfirmActionDialog(
            title: "CONFIRM PLANT CREW DISMISSAL",
            targetLine: "REDUCE ON-SITE PLANT WORKFORCE BY 1 CREW",
            impactSummary: $"Dismiss 1 idle plant field crew. {payrollNote}",
            isHighRisk: true)
        {
            Owner = this
        };

        if (confirm.ShowDialog() != true) return;

        var res = _session.SubmitCommand(new CommandEnvelope(
            CommandId: $"dism-crew-{_session.CurrentSnapshot.Tick}-{Guid.NewGuid():N}"[..24],
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: null,
            CommandType: CommandType.DISMISS_PLANT_CREW,
            Payload: new Dictionary<string, string>()));
        _viewModel.ActionStatusMessage = res.IsValid
            ? "Command queued: Idle extra Plant Field Crew dismissal."
            : (res.RejectionReason ?? "Dismissal command rejected.");
    }

    private void CrewRestButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button { Tag: CrewResourceCardItem card } || !card.CanOrderCrewRest)
        {
            return;
        }

        var confirm = new ConfirmActionDialog(
            title: "CONFIRM MANDATORY 24-HOUR CREW REST",
            targetLine: $"{card.UnitCode} {card.DisplayName.ToUpperInvariant()}  ->  24-HOUR MANDATORY CREW REST",
            impactSummary: $"Place {card.UnitCode} ({card.DisplayName}) off duty for 24 hours. Crew unavailable for all dispatches, including emergencies. Stamina recovery rate: 5x.",
            isHighRisk: true)
        {
            Owner = this
        };

        if (confirm.ShowDialog() != true)
        {
            _viewModel.ActionStatusMessage = $"Cancelled mandatory 24-hour crew rest order for {card.UnitCode} ({card.DisplayName}).";
            return;
        }

        var snap = _session.CurrentSnapshot;
        var res = _session.SubmitCommand(new CommandEnvelope(
            CommandId: $"rest-crew-{snap.Tick}-{Guid.NewGuid():N}"[..24],
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: card.CrewId,
            CommandType: CommandType.ORDER_CREW_REST,
            Payload: new Dictionary<string, string> { ["crewId"] = card.CrewId }));

        if (res.IsValid)
        {
            _viewModel.MarkCrewRestOrdered(card.CrewId, snap);
            _viewModel.ActionStatusMessage = $"Command queued: Mandatory 24-hour rest ordered for {card.UnitCode} ({card.DisplayName}).";
        }
        else
        {
            _viewModel.ActionStatusMessage = res.RejectionReason ?? "Crew rest command rejected.";
        }
    }

    private void WoTagButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button { Tag: string workOrderId } || string.IsNullOrWhiteSpace(workOrderId))
        {
            return;
        }

        var dialog = new WorkOrderDetailWindow(_session, workOrderId)
        {
            Owner = this
        };
        dialog.ShowDialog();
        if (!string.IsNullOrWhiteSpace(dialog.LastActionStatus))
        {
            _viewModel.ActionStatusMessage = dialog.LastActionStatus;
        }
        _viewModel.ApplySnapshot(_session.CurrentSnapshot);
    }

    private void CrewGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not DataGrid { SelectedItem: CrewResourceCardItem card })
        {
            return;
        }

        OpenCrewDetail(card.CrewId);
    }

    private void InspectMutualAidButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_viewModel.RemoteMutualAidCard is not null)
        {
            OpenCrewDetail(_viewModel.RemoteMutualAidCard.CrewId);
        }
    }

    private void MutualAidStrip_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount >= 2 && _viewModel.RemoteMutualAidCard is not null)
        {
            OpenCrewDetail(_viewModel.RemoteMutualAidCard.CrewId);
        }
    }

    private void OpenCrewDetail(string crewId)
    {
        var detail = new CrewDetailWindow(_session, crewId)
        {
            Owner = this
        };
        detail.ShowDialog();
        if (!string.IsNullOrWhiteSpace(detail.LastActionStatus))
        {
            _viewModel.ActionStatusMessage = detail.LastActionStatus;
        }
        _viewModel.ApplySnapshot(_session.CurrentSnapshot);
    }

    private void AgencyFilterButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string agency })
        {
            _viewModel.EmergencyAgencyFilter = agency;
        }
    }

    private void ClearPlantSearch_Click(object sender, RoutedEventArgs e) => _viewModel.PlantSearchText = string.Empty;
    private void ClearContractorSearch_Click(object sender, RoutedEventArgs e) => _viewModel.ContractorSearchText = string.Empty;
    private void ClearEmergencySearch_Click(object sender, RoutedEventArgs e) => _viewModel.EmergencySearchText = string.Empty;

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
