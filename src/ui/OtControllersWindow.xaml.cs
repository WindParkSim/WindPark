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
/// Dedicated non-modal BL-153 Tier-3 OT Controllers Console listing supervised PLCs, RTUs,
/// IEDs, I/O modules, PIDS/PACS panels, and OT gateways with live health and child sensor counts.
/// </summary>
public partial class OtControllersWindow : Window
{
    private readonly ISimulationSessionHost _session;
    private readonly OtControllersViewModel _viewModel;
    private readonly Action<SensorFilterNavigationRequest, Window>? _openSensors;
    private readonly Action<string>? _openHostAsset;
    private readonly UiSnapshotCoalescer _snapshotCoalescer;

    public OtControllersWindow(
        ISimulationSessionHost session,
        Action<SensorFilterNavigationRequest, Window>? openSensors = null,
        Action<string>? openHostAsset = null,
        string? initialControllerFilter = null)
    {
        InitializeComponent();
        DialogSizeMemory.Attach(this, "OtControllersWindow");

        _session = session ?? throw new ArgumentNullException(nameof(session));
        _openSensors = openSensors;
        _openHostAsset = openHostAsset;

        _viewModel = new OtControllersViewModel(session, initialControllerFilter);
        DataContext = _viewModel;

        var actionsMenu = new MenuItem { Header = "_Actions" };
        actionsMenu.Items.Add(ScadaWindowMenuBar.CreateActionItem("Filter Child Sensors", () =>
        {
            if (_viewModel.SelectedRow is { } row) NavigateSensors(row);
        }, "ScadaIconSensor"));
        actionsMenu.Items.Add(ScadaWindowMenuBar.CreateActionItem("Open Host Asset...", () =>
        {
            if (_viewModel.SelectedRow is { } row) NavigateHost(row);
        }, "ScadaIconTurbine"));
        actionsMenu.Items.Add(ScadaWindowMenuBar.CreateActionItem("Dispatch Crew to Host...", () =>
        {
            if (_viewModel.SelectedRow is { } row) OpenDispatch(row);
        }, "ScadaIconDispatch"));
        WP_OTCTRL_MENUBAR.AddMiddleMenu(actionsMenu);

        _snapshotCoalescer = new UiSnapshotCoalescer(
            Dispatcher,
            _viewModel.RefreshFromSnapshot,
            perfMetric: WindParkPerfMetric.UiRefreshOtherConsolesMs,
            trackOpenConsoleWindow: true);

        ScadaThemeManager.ThemeChanged += OnThemeChanged;
        _session.SnapshotUpdated += OnSnapshotUpdated;
        Closed += (_, _) =>
        {
            _snapshotCoalescer.Cancel();
            ScadaThemeManager.ThemeChanged -= OnThemeChanged;
            _session.SnapshotUpdated -= OnSnapshotUpdated;
        };
    }

    public void FocusController(string controllerModuleId) => _viewModel.FocusController(controllerModuleId);

    private void OnSnapshotUpdated(ScadaSnapshot snapshot) => _snapshotCoalescer.Post(snapshot);

    private void OnThemeChanged(UiThemeMode _)
    {
        if (Dispatcher.CheckAccess()) _viewModel.RefreshFromSnapshot(_session.CurrentSnapshot);
        else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished) Dispatcher.BeginInvoke(() => _viewModel.RefreshFromSnapshot(_session.CurrentSnapshot));
    }

    private void NavigateSensors(OtControllerRowItem row)
    {
        _openSensors?.Invoke(_viewModel.BuildSensorFilterRequest(row), this);
        _viewModel.StatusMessage = $"Filtered main SCADA Sensors Directory to controller {row.ControllerModuleId}.";
    }

    private void NavigateHost(OtControllerRowItem row)
    {
        if (!string.IsNullOrWhiteSpace(row.HostEntityId))
        {
            _openHostAsset?.Invoke(row.HostEntityId);
        }
    }

    private void OpenDispatch(OtControllerRowItem row)
    {
        var req = _viewModel.BuildDispatchRequest(row);
        var dialog = new DispatchOrderWindow(_session, req) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.BuiltCommand is not null)
        {
            var res = _session.SubmitCommand(dialog.BuiltCommand);
            _viewModel.StatusMessage = res.IsValid
                ? $"Dispatched crew to {req.LocationId} (host of {row.ControllerModuleId})."
                : $"Dispatch rejected: {res.RejectionReason}";
        }
    }

    private void RowSensorsButton_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is OtControllerRowItem row)
        {
            NavigateSensors(row);
        }
    }

    private void RowDispatchButton_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is OtControllerRowItem row)
        {
            OpenDispatch(row);
        }
    }

    private void ControllersGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel.SelectedRow is { } row)
        {
            NavigateSensors(row);
        }
    }

    private void FooterFilterSensorsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedRow is { } row) NavigateSensors(row);
    }

    private void FooterOpenHostButton_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedRow is { } row) NavigateHost(row);
    }

    private void FooterDispatchButton_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedRow is { } row) OpenDispatch(row);
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
