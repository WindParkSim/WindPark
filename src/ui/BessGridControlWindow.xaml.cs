using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using WindPark.Adapters.Session;
using WindPark.Contracts.Diagnostics;
using WindPark.Contracts.Runtime;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Rendering;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class BessGridControlWindow : Window
{
    private readonly ISimulationSessionHost _session;
    private readonly BessGridControlViewModel _viewModel;
    private readonly Action<SensorFilterNavigationRequest, Window>? _openSensors;
    private readonly Action? _openBessControls;
    private readonly UiSnapshotCoalescer _snapshotCoalescer;
    private readonly SwitchyardOneLineRenderer _oneLineRenderer = new();
    private readonly DispatcherTimer _flowTimer;
    private readonly DispatcherTimer _highlightClearTimer;

    public BessGridControlWindow(
        ISimulationSessionHost session,
        Action<SensorFilterNavigationRequest, Window>? openSensors = null,
        Action? openBessControls = null)
    {
        InitializeComponent();
        DialogSizeMemory.Attach(this, "BessGridControlWindow");

        _session = session;
        _openSensors = openSensors;
        _openBessControls = openBessControls;
        _viewModel = new BessGridControlViewModel(session)
        {
            ConfirmRemoveElectricalLoto = ConfirmElectricalLotoRemoval
        };
        DataContext = _viewModel;

        _flowTimer = new DispatcherTimer(DispatcherPriority.Render, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(66)
        };
        _flowTimer.Tick += (_, _) => _oneLineRenderer.AdvanceFlowDash(0.36);

        _highlightClearTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(1300)
        };
        _highlightClearTimer.Tick += (_, _) =>
        {
            _highlightClearTimer.Stop();
            _viewModel.HighlightAsset(null);
        };

        _snapshotCoalescer = new UiSnapshotCoalescer(
            Dispatcher,
            snap =>
            {
                _viewModel.RefreshFromSnapshot(snap);
                RenderOneLine(snap);
            },
            perfMetric: WindParkPerfMetric.UiRefreshOtherConsolesMs,
            trackOpenConsoleWindow: true);

        RenderOneLine(_session.CurrentSnapshot);
        Loaded += (_, _) => SyncFlowTimer();
        StateChanged += (_, _) => SyncFlowTimer();
        _session.SnapshotUpdated += OnSnapshotUpdated;
        _session.PlaybackStateChanged += OnPlaybackStateChanged;
        ScadaThemeManager.ThemeChanged += OnThemeChanged;
        Closed += (_, _) =>
        {
            _flowTimer.Stop();
            _highlightClearTimer.Stop();
            _snapshotCoalescer.Cancel();
            _viewModel.Cleanup();
            ScadaThemeManager.ThemeChanged -= OnThemeChanged;
            _session.SnapshotUpdated -= OnSnapshotUpdated;
            _session.PlaybackStateChanged -= OnPlaybackStateChanged;
            DataContext = null;
        };
    }

    private void OnPlaybackStateChanged()
    {
        if (Dispatcher.CheckAccess()) SyncFlowTimer();
        else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished) Dispatcher.BeginInvoke(SyncFlowTimer);
    }

    public void SyncFlowTimer()
    {
        bool shouldRun = IsLoaded
            && WindowState != WindowState.Minimized
            && !_session.IsStandbyMode
            && !_session.IsPaused;
        if (shouldRun && !_flowTimer.IsEnabled) _flowTimer.Start();
        else if (!shouldRun && _flowTimer.IsEnabled) _flowTimer.Stop();
    }

    private void OnThemeChanged(UiThemeMode _)
    {
        void RefreshTheme()
        {
            var snap = _session.CurrentSnapshot;
            _viewModel.RefreshFromSnapshot(snap);
            RenderOneLine(snap);
        }

        if (Dispatcher.CheckAccess()) RefreshTheme();
        else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished) Dispatcher.BeginInvoke(RefreshTheme);
    }

    private void RenderOneLine(ScadaSnapshot snapshot) =>
        _oneLineRenderer.Render(SwitchyardOneLineCanvas, snapshot, ScrollToBreakerRow);

    private void ScrollToBreakerRow(string assetId)
    {
        _viewModel.HighlightAsset(assetId);
        _highlightClearTimer.Stop();
        _highlightClearTimer.Start();

        var match = _viewModel.Feeders.FirstOrDefault(f =>
            string.Equals(f.AssetId, assetId, StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            return;
        }

        if (WP_BESS_FEEDERS_LIST.ItemContainerGenerator.ContainerFromItem(match) is FrameworkElement container)
        {
            container.BringIntoView();
        }
    }

    private bool ConfirmElectricalLotoRemoval(string assetId)
    {
        var dialog = new ConfirmActionDialog(
            title: "CONFIRM LOTO REMOVAL",
            targetLine: $"REMOVE LOTO  ->  {assetId.ToUpperInvariant()}",
            impactSummary: $"Remove electrical LOTO isolation on {assetId}. Breaker remains OPEN until closed with verified control power.",
            isHighRisk: false)
        {
            Owner = this
        };

        return dialog.ShowDialog() == true;
    }

    private void OnSnapshotUpdated(ScadaSnapshot snapshot) => _snapshotCoalescer.Post(snapshot);

    private void AuxUnitModeButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: DynamicFeederBreakerItem item, Tag: string mode })
        {
            _viewModel.SetAuxUnitModeCommand.Execute($"{item.AssetId}|{mode}");
        }
    }

    private void BreakerRowSensorsButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: DynamicFeederBreakerItem item } && _openSensors is not null)
        {
            _openSensors(new SensorFilterNavigationRequest(item.SensorHostEntityId, item.SensorComponentKey), this);
        }
    }

    private void OpenBessControlsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_openBessControls is not null)
        {
            _openBessControls();
            return;
        }

        var dlg = new BessControlsWindow(_session, _openSensors)
        {
            Owner = this
        };
        dlg.Show();
    }

    private void OpenSwitchyardPopoutButton_Click(object sender, RoutedEventArgs e)
    {
        if (_session.IsStandbyMode) return;
        PopoutWindowRegistry.OpenOrFocusSwitchyard(_session);
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
