using System.Windows;
using System.Windows.Controls;
using WindPark.Adapters.Session;
using WindPark.Contracts.Diagnostics;
using WindPark.Contracts.Runtime;
using WindPark.UI.Helpers;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class BessControlsWindow : Window
{
    private readonly ISimulationSessionHost _session;
    private readonly BessGridControlViewModel _viewModel;
    private readonly Action<SensorFilterNavigationRequest, Window>? _openSensors;
    private readonly UiSnapshotCoalescer _snapshotCoalescer;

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

        _snapshotCoalescer = new UiSnapshotCoalescer(
            Dispatcher,
            _viewModel.RefreshFromSnapshot,
            perfMetric: WindParkPerfMetric.UiRefreshOtherConsolesMs,
            trackOpenConsoleWindow: true);

        _session.SnapshotUpdated += OnSnapshotUpdated;
        Closed += (_, _) =>
        {
            _snapshotCoalescer.Cancel();
            _session.SnapshotUpdated -= OnSnapshotUpdated;
        };
    }

    private void OnSnapshotUpdated(ScadaSnapshot snapshot) => _snapshotCoalescer.Post(snapshot);

    private void ControllerSensorsButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: PlantControllerDetailItem ctrl } && _openSensors is not null)
        {
            _openSensors(new SensorFilterNavigationRequest(ctrl.HostEntityId, ctrl.ComponentKey), this);
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
