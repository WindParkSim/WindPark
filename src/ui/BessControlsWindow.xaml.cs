using System.Windows;
using System.Windows.Controls;
using WindPark.Adapters.Session;
using WindPark.Contracts.Diagnostics;
using WindPark.Contracts.Runtime;
using WindPark.UI.Audio;
using WindPark.UI.Controls;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class BessControlsWindow : Window
{
    private readonly ISimulationSessionHost _session;
    private readonly BessGridControlViewModel _viewModel;
    private readonly Action<SensorFilterNavigationRequest, Window>? _openSensors;
    private readonly UiSnapshotCoalescer _snapshotCoalescer;
    private readonly MenuItem _viewChargeItem;
    private readonly MenuItem _viewThermalItem;
    private readonly MenuItem _viewControllersItem;

    public BessControlsWindow(
        ISimulationSessionHost session,
        Action<SensorFilterNavigationRequest, Window>? openSensors = null)
    {
        InitializeComponent();
        DialogSizeMemory.Attach(this, "BessControlsWindow");

        _session = session;
        _openSensors = openSensors;
        _viewModel = new BessGridControlViewModel(session);
        DataContext = _viewModel;

        // Place tab switcher inside View menu (matching MainWindow convention).
        _viewChargeItem = ScadaWindowMenuBar.CreateActionItem("Charge Control", () => SelectTab(0), "ScadaIconBattery", "Ctrl+1", ScadaMenuSelectionKind.RadioDot, isChecked: true);
        _viewThermalItem = ScadaWindowMenuBar.CreateActionItem("Thermal", () => SelectTab(1), "ScadaIconSettings", "Ctrl+2", ScadaMenuSelectionKind.RadioDot, isChecked: false);
        _viewControllersItem = ScadaWindowMenuBar.CreateActionItem("Controllers", () => SelectTab(2), "ScadaIconController", "Ctrl+3", ScadaMenuSelectionKind.RadioDot, isChecked: false);
        WP_BESS_CTRL_MENUBAR.AddViewItem(_viewChargeItem);
        WP_BESS_CTRL_MENUBAR.AddViewItem(_viewThermalItem);
        WP_BESS_CTRL_MENUBAR.AddViewItem(_viewControllersItem);
        WP_BESS_CTRL_MENUBAR.ReplayWalkthroughRequested = StartWalkthrough;

        PreviewKeyDown += (_, e) =>
        {
            if (System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control)
            {
                switch (e.Key)
                {
                    case System.Windows.Input.Key.D1: SelectTab(0); e.Handled = true; break;
                    case System.Windows.Input.Key.D2: SelectTab(1); e.Handled = true; break;
                    case System.Windows.Input.Key.D3: SelectTab(2); e.Handled = true; break;
                }
            }
        };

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
            _viewModel.Cleanup();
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

    public void SelectTab(int index)
    {
        if (WP_BESS_TABS is not null && index >= 0 && index < WP_BESS_TABS.Items.Count)
        {
            WP_BESS_TABS.SelectedIndex = index;
            SyncViewMenuRadioDots(index);
        }
    }

    public void ApplyWalkthroughStepAction(UiWalkthroughStep step)
    {
        switch (step.StepActionId)
        {
            case UiWalkthroughCatalog.ActionShowBessChargeControlTab:
                SelectTab(0);
                break;
            case UiWalkthroughCatalog.ActionShowBessThermalTab:
                SelectTab(1);
                break;
            case UiWalkthroughCatalog.ActionShowBessControllersTab:
                SelectTab(2);
                break;
        }
    }

    private void StartWalkthrough()
    {
        var def = UiWalkthroughCatalog.FindBySurfaceId(UiWalkthroughCatalog.BessControlsSurfaceId);
        if (def is not null)
        {
            UiWalkthroughCoordinator.StartImmediate(this, def, _session, onBeforeStepDisplay: ApplyWalkthroughStepAction);
        }
    }

    private void BessTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(e.Source, WP_BESS_TABS))
        {
            SyncViewMenuRadioDots(WP_BESS_TABS.SelectedIndex);
        }
    }

    private void SyncViewMenuRadioDots(int index)
    {
        if (_viewChargeItem is null || _viewThermalItem is null || _viewControllersItem is null) return;
        _viewChargeItem.IsChecked = index == 0;
        _viewThermalItem.IsChecked = index == 1;
        _viewControllersItem.IsChecked = index == 2;
    }

    private void OnSnapshotUpdated(ScadaSnapshot snapshot) => _snapshotCoalescer.Post(snapshot);

    private void MasterBmsSensorsButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: BessMasterBmsViewItem bms } && _openSensors is not null)
        {
            _openSensors(new SensorFilterNavigationRequest(bms.HostEntityId, bms.ComponentKey), this);
        }
    }

    private void ControllerSensorsButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: PlantControllerDetailItem ctrl } && _openSensors is not null)
        {
            _openSensors(new SensorFilterNavigationRequest(ctrl.HostEntityId, ctrl.ComponentKey), this);
        }
    }

    private void RackSensorsButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: BessRackDetailItem rack } && _openSensors is not null)
        {
            _openSensors(new SensorFilterNavigationRequest(rack.HostEntityId, rack.ComponentKey), this);
        }
    }

    private void ThermalRackSensorsButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: BessRackThermalItem rack } && _openSensors is not null)
        {
            _openSensors(new SensorFilterNavigationRequest(rack.HostEntityId, rack.ComponentKey), this);
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
