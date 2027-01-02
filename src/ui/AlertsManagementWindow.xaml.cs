using System.Windows;
using System.Windows.Input;
using WindPark.Adapters.Session;
using WindPark.Contracts.Diagnostics;
using WindPark.Contracts.Runtime;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class AlertsManagementWindow : Window
{
    private readonly ISimulationSessionHost _session;
    private readonly AlertsManagementViewModel _viewModel;
    private readonly bool _debugUiEnabled;
    private readonly UiSnapshotCoalescer _snapshotCoalescer;
    private volatile bool _isClosed;

    public AlertsManagementWindow(ISimulationSessionHost session, bool debugUiEnabled = false)
    {
        InitializeComponent();
        DialogSizeMemory.Attach(this, "AlertsManagementWindow");

        _session = session;
        _debugUiEnabled = debugUiEnabled;
        _viewModel = new AlertsManagementViewModel(session);
        DataContext = _viewModel;
        _snapshotCoalescer = new UiSnapshotCoalescer(
            Dispatcher,
            _viewModel.RefreshRules,
            perfMetric: WindParkPerfMetric.UiRefreshOtherConsolesMs,
            trackOpenConsoleWindow: true);

        _session.SnapshotUpdated += OnSnapshotUpdated;
        _session.UserAlarmRulesChanged += OnUserAlarmRulesChanged;
        ScadaThemeManager.ThemeChanged += OnThemeChanged;
        Closed += (_, _) =>
        {
            _isClosed = true;
            _snapshotCoalescer.Cancel();
            ScadaThemeManager.ThemeChanged -= OnThemeChanged;
            _session.SnapshotUpdated -= OnSnapshotUpdated;
            _session.UserAlarmRulesChanged -= OnUserAlarmRulesChanged;
            // Detach visual tree, XAML handlers, & ItemsSources so WPF's TextEditor/DataGrid WeakEventTable cannot retain the closed window (BL-201).
            WP_ALRMGMT_GRID.MouseDoubleClick -= RulesGrid_MouseDoubleClick;
            WP_ALRMGMT_SAVE_BTN.Click -= SaveEditButton_Click;
            WP_ALRMGMT_TOGGLE_BTN.Click -= ToggleButton_Click;
            WP_ALRMGMT_DELETE_BTN.Click -= DeleteButton_Click;
            WP_ALRMGMT_CLOSE_BTN.Click -= CloseButton_Click;
            System.Windows.Data.BindingOperations.ClearAllBindings(WP_ALRMGMT_GRID);
            WP_ALRMGMT_GRID.ItemsSource = null;
            WP_ALRMGMT_EDIT_OP.ItemsSource = null;
            WP_ALRMGMT_EDIT_SEV.ItemsSource = null;
            DataContext = null;
            Content = null;
        };
    }

    private void OnThemeChanged(UiThemeMode _) =>
        UiDispatcher.Marshal(Dispatcher, () => _viewModel.RefreshRules(_session.CurrentSnapshot), () => _isClosed);

    private void OnSnapshotUpdated(ScadaSnapshot snapshot) =>
        _snapshotCoalescer.Post(snapshot);

    private void OnUserAlarmRulesChanged() =>
        UiDispatcher.Marshal(Dispatcher, () => _viewModel.RefreshRules(_session.CurrentSnapshot), () => _isClosed);

    private void RulesGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (WP_ALRMGMT_GRID.SelectedItem is not UserSensorAlarmRowItem row) return;
        var win = new SensorDetailWindow(_session, row.SensorId, _debugUiEnabled)
        {
            Owner = this,
            OpenAlarmEntityRequested = Owner is MainWindow main ? main.HandleAlarmEntityNavigation : null
        };
        win.Show();
    }

    private void SaveEditButton_Click(object sender, RoutedEventArgs e) => _viewModel.SaveSelectedEdit();
    private void ToggleButton_Click(object sender, RoutedEventArgs e) => _viewModel.ToggleSelectedEnabled();
    private void DeleteButton_Click(object sender, RoutedEventArgs e) => _viewModel.DeleteSelected();
    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
