using System.Windows;
using System.Windows.Controls;
using WindPark.Adapters.Presets;
using WindPark.Adapters.Session;
using WindPark.Contracts.Diagnostics;
using WindPark.Contracts.Runtime;
using WindPark.UI.Audio;
using WindPark.UI.Controls;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class GlobalFeatheringWindow : Window
{
    private readonly ISimulationSessionHost _session;
    private readonly GlobalFeatheringViewModel _viewModel;
    private readonly UiSnapshotCoalescer _snapshotCoalescer;

    public GlobalFeatheringWindow(ISimulationSessionHost session, FeatheringProfileStore store)
    {
        InitializeComponent();
        DialogSizeMemory.Attach(this, "GlobalFeatheringWindow");
        _session = session;
        _viewModel = new GlobalFeatheringViewModel(session, store);
        _viewModel.ConfirmFleetSupervisoryAction = ConfirmFleetAction;
        DataContext = _viewModel;

        var tabsMenu = new MenuItem { Header = "_Tabs" };
        tabsMenu.Items.Add(ScadaWindowMenuBar.CreateActionItem("Operating & Grid Policies", () => SelectTab(0), "ScadaIconSettings"));
        tabsMenu.Items.Add(ScadaWindowMenuBar.CreateActionItem("Pitch & Yaw Profiles", () => SelectTab(1), "ScadaIconPitch"));
        tabsMenu.Items.Add(ScadaWindowMenuBar.CreateActionItem("Fleet Supervisory & Unit Matrix", () => SelectTab(2), "ScadaIconMatrix"));
        WP_GFEATH_MENUBAR.AddMiddleMenu(tabsMenu);
        WP_GFEATH_MENUBAR.ReplayWalkthroughRequested = StartWalkthrough;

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
        };
    }

    private void OnThemeChanged(UiThemeMode _)
    {
        if (Dispatcher.CheckAccess()) _viewModel.RefreshTheme();
        else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished) Dispatcher.BeginInvoke(_viewModel.RefreshTheme);
    }

    public void SelectTab(int index)
    {
        if (index >= 0 && index < WP_GFEATH_TABS.Items.Count)
        {
            WP_GFEATH_TABS.SelectedIndex = index;
            UpdateLayout();
        }
    }

    private void StartWalkthrough()
    {
        if (UiWalkthroughCatalog.FindBySurfaceId(UiWalkthroughCatalog.FleetPoliciesSurfaceId) is { } def)
        {
            UiWalkthroughCoordinator.StartImmediate(this, def, _session, onBeforeStepDisplay: ApplyWalkthroughStepAction);
        }
    }

    private void ApplyWalkthroughStepAction(UiWalkthroughStep step)
    {
        switch (step.StepActionId)
        {
            case UiWalkthroughCatalog.ActionShowFeatherPoliciesTab:
                SelectTab(0);
                break;
            case UiWalkthroughCatalog.ActionShowFeatherProfilesTab:
                SelectTab(1);
                break;
            case UiWalkthroughCatalog.ActionShowFeatherMatrixTab:
                SelectTab(2);
                break;
        }
    }

    private bool ConfirmFleetAction(FleetSupervisoryConfirmRequest req)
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

    private void OnSnapshotUpdated(ScadaSnapshot snapshot) => _snapshotCoalescer.Post(snapshot);

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
