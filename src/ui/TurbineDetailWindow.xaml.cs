using System.Windows;
using System.Windows.Input;
using WindPark.Adapters.Session;
using WindPark.Contracts.Diagnostics;
using WindPark.Contracts.Runtime;
using WindPark.UI.Audio;
using WindPark.UI.Controls;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class TurbineDetailWindow : Window
{
    private readonly ISimulationSessionHost _session;
    private readonly TurbineDetailViewModel _viewModel;
    private readonly UiSnapshotCoalescer _snapshotCoalescer;

    public TurbineDetailWindow(ISimulationSessionHost session, string turbineId)
    {
        InitializeComponent();
        DialogSizeMemory.Attach(this, "TurbineDetailWindow");
        _session = session;
        _viewModel = new TurbineDetailViewModel(session, turbineId);
        _viewModel.ConfirmUnitEmergencyStop = ConfirmUnitEmergency;
        _viewModel.ConfirmRemoveLoto = ConfirmLotoRemoval;
        _viewModel.ConfirmYawUntwistOffline = ConfirmYawUntwistOffline;
        _viewModel.OpenDispatchDialogRequested = OpenPrepopulatedDispatch;
        _viewModel.OpenFilteredSensorsRequested = req => OpenFilteredSensorsRequested?.Invoke(req);
        _viewModel.OpenSensorDetailRequested = OpenSensorDetail;
        _viewModel.OpenWorkOrderDetailRequested = OpenWorkOrderDetail;
        _viewModel.ActiveTurbineChanged = id => ActiveTurbineChanged?.Invoke(id);
        DataContext = _viewModel;
        _snapshotCoalescer = new UiSnapshotCoalescer(
            Dispatcher,
            _viewModel.ApplySnapshot,
            perfMetric: WindParkPerfMetric.UiRefreshTurbineDetailMs,
            trackOpenConsoleWindow: true);

        _session.SnapshotUpdated += OnSnapshotUpdated;
        ScadaThemeManager.ThemeChanged += OnThemeChanged;
        Closed += (_, _) =>
        {
            _snapshotCoalescer.Cancel();
            _session.SnapshotUpdated -= OnSnapshotUpdated;
            ScadaThemeManager.ThemeChanged -= OnThemeChanged;
            _viewModel.Cleanup();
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

    public Action<SensorFilterNavigationRequest>? OpenFilteredSensorsRequested { get; set; }
    public Action<string>? ActiveTurbineChanged { get; set; }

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

    private void OpenSensorDetail(string sensorId)
    {
        if (string.IsNullOrWhiteSpace(sensorId)) return;
        var win = new SensorDetailWindow(_session, sensorId, _session.DebugUiEnabled)
        {
            Owner = this,
            OpenAlarmEntityRequested = Owner is MainWindow main ? main.HandleAlarmEntityNavigation : null
        };
        win.Show();
    }

    private void OpenWorkOrderDetail(string workOrderId)
    {
        if (string.IsNullOrWhiteSpace(workOrderId)) return;
        var dialog = new WorkOrderDetailWindow(_session, workOrderId)
        {
            Owner = this
        };
        dialog.ShowDialog();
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

    private bool ConfirmYawUntwistOffline(string turbineId, double activePowerMw, double cableTwistTurns)
    {
        var dialog = new ConfirmActionDialog(
            title: "CONFIRM YAW CABLE UNTWIST",
            targetLine: $"YAW CABLE UNTWIST  ->  {turbineId.ToUpperInvariant()}",
            impactSummary:
                $"Initiating a down-tower cable untwist on {turbineId} will automatically spin down the rotor, open the unit breaker, and take the turbine offline (dropping current output of {activePowerMw:F2} MW to 0.00 MW) while unwinding {cableTwistTurns:+0.00;-0.00;0.00} turns to 0.00. Once unwound, the unit will remain parked until you command Spin-Up / Run.",
            isHighRisk: false)
        {
            Owner = this
        };

        return dialog.ShowDialog() == true;
    }

    public void FocusTurbine(string turbineId)
    {
        _viewModel.SwitchTurbine(turbineId, _session.CurrentSnapshot);
    }

    private void OnSnapshotUpdated(ScadaSnapshot snapshot) => _snapshotCoalescer.Post(snapshot);

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_viewModel.IsEditingCustomName) return;
        if (Keyboard.Modifiers == ModifierKeys.Alt && e.SystemKey == Key.Left && _viewModel.PreviousTurbineCommand.CanExecute(null))
        {
            _viewModel.PreviousTurbineCommand.Execute(null);
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Alt && e.SystemKey == Key.Right && _viewModel.NextTurbineCommand.CanExecute(null))
        {
            _viewModel.NextTurbineCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void RenameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _viewModel.SaveRenameCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _viewModel.CancelRenameCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void TurbineSensorsGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (WP_TDET_SENSORS_GRID.SelectedItem is TurbineSensorRowItem row)
        {
            OpenSensorDetail(row.SensorId);
        }
    }

    private void UnitAlarmCard_EntityLinkClicked(object sender, RoutedEventArgs e)
    {
        if (e is not AlarmEntityLinkRoutedEventArgs args) return;
        var req = args.Request;
        if (req.Kind == AlarmEntityLinkKind.SENSOR && !string.IsNullOrWhiteSpace(req.EntityId))
        {
            OpenSensorDetail(req.EntityId);
            e.Handled = true;
        }
        else if (req.Kind == AlarmEntityLinkKind.WORK_ORDER && !string.IsNullOrWhiteSpace(req.EntityId))
        {
            OpenWorkOrderDetail(req.EntityId);
            e.Handled = true;
        }
    }

    private void UnitWorkOrdersList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (WP_TDET_WOS_LIST.SelectedItem is TurbineWorkOrderRowItem row)
        {
            OpenWorkOrderDetail(row.WorkOrderId);
        }
    }

    private void ManageRetrofitsAndRepower_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new FarmExpansionWindow(_session, initialTurbineId: _viewModel.TurbineId)
        {
            Owner = this
        };
        dialog.ShowDialog();
    }

    private void RepowerUpgradeButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new NewProjectWalkthroughWindow(
            _session,
            initialUpgradeId: "TURB-REPOWER",
            preselectedUnitId: _viewModel.TurbineId)
        {
            Owner = this
        };
        dialog.ShowDialog();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
