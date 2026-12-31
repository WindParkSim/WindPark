using System.Windows;
using System.Windows.Controls;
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

/// <summary>
/// Dedicated modeless BL-153 Tier-3 OT Controller Details window exposing device-class diagnostics,
/// canonical ACTION_BTN operational controls, child Tier-4 sensors, and bounded event/ANSI SOE logs.
/// </summary>
public partial class OtControllerDetailWindow : Window
{
    private readonly ISimulationSessionHost _session;
    private readonly OtControllerDetailViewModel _viewModel;
    private readonly Action<SensorFilterNavigationRequest, Window>? _openSensors;
    private readonly Action<string>? _openHostAsset;
    private readonly Action<string>? _openControllersConsole;
    private readonly Action<string>? _openSensor;
    private readonly UiSnapshotCoalescer _snapshotCoalescer;
    private readonly MenuItem _viewOverviewItem;
    private readonly MenuItem _viewSensorsItem;
    private readonly MenuItem _viewLogItem;
    private volatile bool _isClosed;

    public OtControllerDetailWindow(
        ISimulationSessionHost session,
        string controllerModuleId,
        Action<SensorFilterNavigationRequest, Window>? openSensors = null,
        Action<string>? openHostAsset = null,
        Action<string>? openControllersConsole = null,
        Action<string>? openSensor = null)
    {
        InitializeComponent();
        DialogSizeMemory.Attach(this, "OtControllerDetailWindow");

        _session = session ?? throw new ArgumentNullException(nameof(session));
        _openSensors = openSensors;
        _openHostAsset = openHostAsset;
        _openControllersConsole = openControllersConsole;
        _openSensor = openSensor;

        _viewModel = new OtControllerDetailViewModel(session, controllerModuleId);
        DataContext = _viewModel;
        Title = $"WindPark SCADA - {_viewModel.ControllerModuleId} ({_viewModel.KindDisplay})";

        _viewOverviewItem = ScadaWindowMenuBar.CreateActionItem("Overview & Controls", () => SelectTab(0), "ScadaIconSettings", "Ctrl+1", ScadaMenuSelectionKind.RadioDot, isChecked: true);
        _viewSensorsItem = ScadaWindowMenuBar.CreateActionItem("Child Sensors", () => SelectTab(1), "ScadaIconSensor", "Ctrl+2", ScadaMenuSelectionKind.RadioDot, isChecked: false);
        _viewLogItem = ScadaWindowMenuBar.CreateActionItem("Event & SOE Log", () => SelectTab(2), "ScadaIconHistory", "Ctrl+3", ScadaMenuSelectionKind.RadioDot, isChecked: false);
        WP_OTCDET_MENUBAR.AddViewItem(_viewOverviewItem);
        WP_OTCDET_MENUBAR.AddViewItem(_viewSensorsItem);
        WP_OTCDET_MENUBAR.AddViewItem(_viewLogItem);

        var actionsMenu = new MenuItem { Header = "_Actions" };
        actionsMenu.Items.Add(ScadaWindowMenuBar.CreateActionItem("Open OT Controllers Console...", OpenControllersConsole, "ScadaIconDashboard"));
        actionsMenu.Items.Add(ScadaWindowMenuBar.CreateActionItem("Open Host Asset...", OpenHostAsset, "ScadaIconTurbine"));
        actionsMenu.Items.Add(ScadaWindowMenuBar.CreateActionItem("Filter Child Sensors", FilterSensors, "ScadaIconSensor"));
        actionsMenu.Items.Add(new Separator());
        actionsMenu.Items.Add(ScadaWindowMenuBar.CreateActionItem("Inspect Controller...", () => OpenDispatch(_viewModel.BuildInspectDispatchRequest(), "inspection"), "ScadaIconDispatch"));
        actionsMenu.Items.Add(ScadaWindowMenuBar.CreateActionItem("Test Controller...", () => OpenDispatch(_viewModel.BuildTestDispatchRequest(), "bench & loop test"), "ScadaIconDispatch"));
        actionsMenu.Items.Add(ScadaWindowMenuBar.CreateActionItem("Service Controller...", () => OpenDispatch(_viewModel.BuildServiceDispatchRequest(), "service"), "ScadaIconDispatch"));
        WP_OTCDET_MENUBAR.AddMiddleMenu(actionsMenu);

        PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers == ModifierKeys.Control)
            {
                switch (e.Key)
                {
                    case Key.D1: SelectTab(0); e.Handled = true; break;
                    case Key.D2: SelectTab(1); e.Handled = true; break;
                    case Key.D3: SelectTab(2); e.Handled = true; break;
                }
            }
        };

        _snapshotCoalescer = new UiSnapshotCoalescer(
            Dispatcher,
            _viewModel.RefreshFromSnapshot,
            perfMetric: WindParkPerfMetric.UiRefreshOtherConsolesMs,
            trackOpenConsoleWindow: true);

        ScadaThemeManager.ThemeChanged += OnThemeChanged;
        _session.SnapshotUpdated += OnSnapshotUpdated;
        _session.ActionButtons.StatesChanged += OnActionButtonStateChanged;
        Closed += (_, _) =>
        {
            _isClosed = true;
            _snapshotCoalescer.Cancel();
            ScadaThemeManager.ThemeChanged -= OnThemeChanged;
            _session.SnapshotUpdated -= OnSnapshotUpdated;
            _session.ActionButtons.StatesChanged -= OnActionButtonStateChanged;
            DataContext = null;
        };
    }

    public string ControllerModuleId => _viewModel.ControllerModuleId;

    public void SelectTab(int index)
    {
        if (index < 0 || index >= WP_OTCDET_TABS.Items.Count) return;
        WP_OTCDET_TABS.SelectedIndex = index;
        SyncViewMenuChecks(index);
    }

    private void SyncViewMenuChecks(int index)
    {
        _viewOverviewItem.IsChecked = index == 0;
        _viewSensorsItem.IsChecked = index == 1;
        _viewLogItem.IsChecked = index == 2;
    }

    private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(e.Source, WP_OTCDET_TABS))
        {
            SyncViewMenuChecks(WP_OTCDET_TABS.SelectedIndex);
        }
    }

    private void OnSnapshotUpdated(ScadaSnapshot snapshot) => _snapshotCoalescer.Post(snapshot);

    private void OnActionButtonStateChanged() =>
        UiDispatcher.Marshal(Dispatcher, () => _viewModel.RefreshActionButtonStates(), () => _isClosed);

    private void OnThemeChanged(UiThemeMode _) =>
        UiDispatcher.Marshal(Dispatcher, () => _viewModel.RefreshFromSnapshot(_session.CurrentSnapshot), () => _isClosed);

    private void OpenControllersConsole()
    {
        if (_openControllersConsole is not null)
        {
            _openControllersConsole(_viewModel.ControllerModuleId);
            return;
        }

        var win = new OtControllersWindow(_session, _openSensors, _openHostAsset, _viewModel.ControllerModuleId) { Owner = this };
        win.Show();
    }

    private void OpenHostAsset()
    {
        if (_viewModel.CanOpenHostAsset)
        {
            _openHostAsset?.Invoke(_viewModel.HostEntityId);
        }
    }

    private void FilterSensors()
    {
        _openSensors?.Invoke(_viewModel.BuildSensorFilterRequest(), this);
        _viewModel.StatusMessage = $"Filtered main SCADA Sensors Directory to {_viewModel.ControllerModuleId}.";
    }

    private void OpenDispatch(DispatchPrepopulateRequest req, string jobLabel)
    {
        var dialog = new DispatchOrderWindow(_session, req) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.BuiltCommand is not null)
        {
            var res = _session.SubmitCommand(dialog.BuiltCommand);
            _viewModel.StatusMessage = res.IsValid
                ? $"Dispatched Tier-3 {jobLabel} for {_viewModel.ControllerModuleId}."
                : $"Dispatch rejected: {res.RejectionReason}";
        }
    }

    private bool ConfirmHighImpact(string title, string targetLine, string impactSummary)
    {
        var dlg = new ConfirmActionDialog(title, targetLine, impactSummary, isHighRisk: true) { Owner = this };
        return dlg.ShowDialog() == true;
    }

    private void RebootButton_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.IsRebootPendingOrActive) return;
        if (_viewModel.RequiresLiveSafeStopConfirmation
            && !ConfirmHighImpact(
                "CONFIRM CONTROL-CRITICAL REBOOT",
                $"REBOOT {_viewModel.ControllerModuleId}  ->  {_viewModel.HostEntityId}",
                $"Live reboot of {_viewModel.ControllerModuleId} will force {_viewModel.HostEntityId} into safe stop/standby while restarting."))
        {
            return;
        }
        _viewModel.SubmitReboot();
    }

    private void SelfTestButton_Click(object sender, RoutedEventArgs e) => _viewModel.SubmitSelfTest();
    private void ForcePollButton_Click(object sender, RoutedEventArgs e) => _viewModel.SubmitForcePoll();
    private void Reset86Button_Click(object sender, RoutedEventArgs e) => _viewModel.SubmitResetAnsi86();
    private void PidsArmButton_Click(object sender, RoutedEventArgs e) => _viewModel.SubmitPidsBypass(false);

    private void PidsBypassButton_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmHighImpact(
                "CONFIRM PIDS ZONE BYPASS",
                $"BYPASS {_viewModel.ControllerModuleId}  ->  {_viewModel.HostEntityId}",
                "Bypassing this perimeter PIDS zone suppresses nuisance alerts and disables perimeter intruder alarms until re-armed."))
        {
            return;
        }
        _viewModel.SubmitPidsBypass(true);
    }

    private void PacsRelockButton_Click(object sender, RoutedEventArgs e) => _viewModel.SubmitPacsRelock();
    private void PacsStandardButton_Click(object sender, RoutedEventArgs e) => _viewModel.SubmitPacsLockdown(false);
    private void PacsLockdownButton_Click(object sender, RoutedEventArgs e) => _viewModel.SubmitPacsLockdown(true);
    private void IdsRestoreButton_Click(object sender, RoutedEventArgs e) => _viewModel.SubmitOtIdsIsolation(false);

    private void IdsIsolateButton_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmHighImpact(
                "CONFIRM OT-IDS SEGMENT ISOLATION",
                $"ISOLATE {_viewModel.ControllerModuleId}  ->  {_viewModel.HostEntityId}",
                "Isolating this OT segment blocks lateral cyber probes and causes downstream COMMS_LOSS (and blocks remote switching on SUB-001/BESS) until restored."))
        {
            return;
        }
        _viewModel.SubmitOtIdsIsolation(true);
    }

    private void ChildSensorsGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (WP_OTCDET_SENSORS_GRID.SelectedItem is OtControllerChildSensorRow row)
        {
            _openSensor?.Invoke(row.SensorId);
        }
    }

    private void ConsoleBreadcrumb_Click(object sender, RoutedEventArgs e) => OpenControllersConsole();
    private void HostBreadcrumb_Click(object sender, RoutedEventArgs e) => OpenHostAsset();
    private void FilterSensorsButton_Click(object sender, RoutedEventArgs e) => FilterSensors();
    private void InspectControllerButton_Click(object sender, RoutedEventArgs e) => OpenDispatch(_viewModel.BuildInspectDispatchRequest(), "inspection");
    private void TestControllerButton_Click(object sender, RoutedEventArgs e) => OpenDispatch(_viewModel.BuildTestDispatchRequest(), "bench & loop test");
    private void ServiceControllerButton_Click(object sender, RoutedEventArgs e) => OpenDispatch(_viewModel.BuildServiceDispatchRequest(), "service");
    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
