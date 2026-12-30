using System.Windows;
using WindPark.Adapters.Session;
using WindPark.Contracts.Diagnostics;
using WindPark.Contracts.Runtime;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;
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
        if (Dispatcher.CheckAccess()) _vm.RefreshFromSnapshot(_session.CurrentSnapshot);
        else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished) Dispatcher.BeginInvoke(() => _vm.RefreshFromSnapshot(_session.CurrentSnapshot));
    }

    private void OnSnapshotUpdated(ScadaSnapshot snap) => _snapshotCoalescer.Post(snap);

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
