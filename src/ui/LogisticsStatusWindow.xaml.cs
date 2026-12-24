using System.Windows;
using WindPark.Adapters.Session;
using WindPark.Contracts.Diagnostics;
using WindPark.Contracts.Runtime;
using WindPark.UI.Helpers;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class LogisticsStatusWindow : Window
{
    private readonly ISimulationSessionHost _session;
    private readonly LogisticsStatusViewModel _vm;
    private readonly UiSnapshotCoalescer _snapshotCoalescer;

    public LogisticsStatusWindow(ISimulationSessionHost session)
    {
        InitializeComponent();
        _session = session;
        _vm = new LogisticsStatusViewModel(session);
        DataContext = _vm;
        _snapshotCoalescer = new UiSnapshotCoalescer(
            Dispatcher,
            _vm.RefreshFromSnapshot,
            perfMetric: WindParkPerfMetric.UiRefreshOtherConsolesMs,
            trackOpenConsoleWindow: true);

        DialogSizeMemory.Attach(this, "LogisticsStatusWindow");
        _session.SnapshotUpdated += OnSnapshotUpdated;
        Closed += (_, _) =>
        {
            _snapshotCoalescer.Cancel();
            _session.SnapshotUpdated -= OnSnapshotUpdated;
        };
    }

    private void OnSnapshotUpdated(ScadaSnapshot snap) => _snapshotCoalescer.Post(snap);

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
