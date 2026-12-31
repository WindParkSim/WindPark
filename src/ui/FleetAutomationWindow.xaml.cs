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

public partial class FleetAutomationWindow : Window
{
    private readonly ISimulationSessionHost _session;
    private readonly FleetAutomationViewModel _viewModel;
    private readonly UiSnapshotCoalescer _snapshotCoalescer;

    public Action<string>? OpenTurbineDetailRequested { get; set; }

    public FleetAutomationWindow(ISimulationSessionHost session)
    {
        InitializeComponent();
        DialogSizeMemory.Attach(this, "FleetAutomationWindow");
        _session = session;
        _viewModel = new FleetAutomationViewModel(session);
        _viewModel.OpenTurbineDetailRequested = id => OpenTurbineDetailRequested?.Invoke(id);
        _viewModel.ConfirmFleetAction = ConfirmFleetAction;
        DataContext = _viewModel;

        WP_FAUTO_SCHED_BAR.ScheduleWindowCommitted += (startMin, endMin) =>
        {
            if (!_viewModel.CommitScheduleWindow(startMin, endMin))
            {
                WP_FAUTO_SCHED_BAR.InvalidateVisual();
            }
        };

        var tabsMenu = new MenuItem { Header = "_Tabs" };
        tabsMenu.Items.Add(ScadaWindowMenuBar.CreateActionItem("Programs", () => SelectTab(0), "ScadaIconPitch", "Ctrl+1"));
        tabsMenu.Items.Add(ScadaWindowMenuBar.CreateActionItem("Aux Systems", () => SelectTab(1), "ScadaIconSettings", "Ctrl+2"));
        tabsMenu.Items.Add(ScadaWindowMenuBar.CreateActionItem("Fleet Status", () => SelectTab(2), "ScadaIconMatrix", "Ctrl+3"));
        tabsMenu.Items.Add(ScadaWindowMenuBar.CreateActionItem("History", () => SelectTab(3), "ScadaIconHistory", "Ctrl+4"));
        WP_FAUTO_MENUBAR.AddMiddleMenu(tabsMenu);
        WP_FAUTO_MENUBAR.ReplayWalkthroughRequested = StartWalkthrough;

        PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers == ModifierKeys.Control)
            {
                switch (e.Key)
                {
                    case Key.D1: SelectTab(0); e.Handled = true; break;
                    case Key.D2: SelectTab(1); e.Handled = true; break;
                    case Key.D3: SelectTab(2); e.Handled = true; break;
                    case Key.D4: SelectTab(3); e.Handled = true; break;
                }
            }
        };

        _snapshotCoalescer = new UiSnapshotCoalescer(
            Dispatcher,
            _viewModel.ApplySnapshot,
            perfMetric: WindParkPerfMetric.UiRefreshOtherConsolesMs,
            trackOpenConsoleWindow: true);

        ScadaThemeManager.ThemeChanged += OnThemeChanged;
        _session.SnapshotUpdated += OnSnapshotUpdated;
        Closed += (_, _) =>
        {
            _snapshotCoalescer.Cancel();
            ScadaThemeManager.ThemeChanged -= OnThemeChanged;
            _session.SnapshotUpdated -= OnSnapshotUpdated;
            _viewModel.Cleanup();
            DataContext = null;
        };
    }

    private bool ConfirmFleetAction(FleetAutomationConfirmRequest req)
    {
        var dialog = new ConfirmActionDialog(
            title: req.DialogTitle,
            targetLine: req.TargetLine,
            impactSummary: req.ImpactSummary,
            isHighRisk: req.IsHighRisk)
        {
            Owner = this
        };
        return dialog.ShowDialog() == true;
    }

    public void SelectTab(int index)
    {
        if (index >= 0 && index < WP_FAUTO_TABS.Items.Count)
        {
            WP_FAUTO_TABS.SelectedIndex = index;
            UpdateLayout();
        }
    }

    private void OnSnapshotUpdated(ScadaSnapshot snapshot) => _snapshotCoalescer.Post(snapshot);

    private void OnThemeChanged(UiThemeMode _)
    {
        if (Dispatcher.CheckAccess())
        {
            _viewModel.RefreshTheme();
            WP_FAUTO_SCHED_BAR.InvalidateVisual();
        }
        else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
        {
            Dispatcher.BeginInvoke(() =>
            {
                _viewModel.RefreshTheme();
                WP_FAUTO_SCHED_BAR.InvalidateVisual();
            });
        }
    }

    private void StartWalkthrough()
    {
        if (UiWalkthroughCatalog.FindBySurfaceId(UiWalkthroughCatalog.FleetAutomationSurfaceId) is { } def)
        {
            UiWalkthroughCoordinator.StartImmediate(this, def, _session, onBeforeStepDisplay: ApplyWalkthroughStepAction);
        }
    }

    public void ApplyWalkthroughStepAction(UiWalkthroughStep step)
    {
        switch (step.StepActionId)
        {
            case UiWalkthroughCatalog.ActionShowFleetAutoProgramsTab:
                SelectTab(0);
                break;
            case UiWalkthroughCatalog.ActionShowFleetAutoAuxTab:
                SelectTab(1);
                break;
            case UiWalkthroughCatalog.ActionShowFleetAutoStatusTab:
                SelectTab(2);
                break;
            case UiWalkthroughCatalog.ActionShowFleetAutoHistoryTab:
                SelectTab(3);
                break;
        }
    }

    private void StatusGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (WP_FAUTO_STATUS_GRID.SelectedItem is FleetAutomationStatusRow row)
        {
            _viewModel.OpenUnitDetail(row.TurbineId);
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
