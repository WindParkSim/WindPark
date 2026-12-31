using System.Windows;
using System.Windows.Input;
using WindPark.Adapters.Session;
using WindPark.UI.Helpers;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class ReportsDetailWindow : Window
{
    private readonly ReportsDetailViewModel _viewModel;
    private readonly Action<string>? _onOpenTurbine;
    private readonly Action<string>? _onOpenSensor;
    private readonly Action<string>? _onOpenWorkOrder;
    private readonly Action<DispatchPrepopulateRequest>? _onOpenDispatch;
    private readonly Action? _onAddInspection;

    public ReportsDetailWindow(
        ISimulationSessionHost session,
        Action<string>? onOpenTurbine = null,
        Action<string>? onOpenSensor = null,
        Action<string>? onOpenWorkOrder = null,
        Action<DispatchPrepopulateRequest>? onOpenDispatch = null,
        Action? onAddInspection = null)
    {
        InitializeComponent();
        if (!DialogSizeMemory.IsSuspended && DialogSizeMemory.TryGetSavedSize("ReportsDetailWindow") is null)
        {
            Rect? ownerBounds = null;
            if (Application.Current?.MainWindow is { IsLoaded: true } main)
            {
                ownerBounds = new Rect(main.Left, main.Top,
                    main.ActualWidth > 0 ? main.ActualWidth : main.Width,
                    main.ActualHeight > 0 ? main.ActualHeight : main.Height);
            }
            var centered = DispatchOrderWindow.ComputeInitialBounds(Width, Height, MinWidth, MinHeight, SystemParameters.WorkArea, ownerBounds);
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = centered.Left;
            Top = centered.Top;
            Width = centered.Width;
            Height = centered.Height;
        }
        DialogSizeMemory.Attach(this, "ReportsDetailWindow");

        _onOpenTurbine = onOpenTurbine;
        _onOpenSensor = onOpenSensor;
        _onOpenWorkOrder = onOpenWorkOrder;
        _onOpenDispatch = onOpenDispatch;
        _onAddInspection = onAddInspection;

        _viewModel = new ReportsDetailViewModel(session);
        DataContext = _viewModel;

        Closed += (_, _) =>
        {
            _viewModel.Dispose();
            DataContext = null;
        };
    }

    public ReportsDetailViewModel ViewModel => _viewModel;

    public void SelectTab(int index)
    {
        if (index >= 0 && index < WP_REPDET_TABS.Items.Count)
        {
            WP_REPDET_TABS.SelectedIndex = index;
        }
    }

    public void ApplySensorFilter(SensorFilterNavigationRequest request)
    {
        WP_REPDET_TABS.SelectedItem = WP_REPDET_TAB_SENSORS;
        _viewModel.ApplySensorFilter(request);
    }

    private void OpenTurbineLink_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id } && !string.IsNullOrWhiteSpace(id))
        {
            _onOpenTurbine?.Invoke(id);
        }
    }

    private void TurbineGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (WP_REPDET_MATRIX_GRID.SelectedItem is TurbineRowItem row)
        {
            _onOpenTurbine?.Invoke(row.TurbineId);
        }
    }

    private void OpenSensorLink_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id } && !string.IsNullOrWhiteSpace(id))
        {
            _onOpenSensor?.Invoke(id);
        }
    }

    private void SensorGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (WP_REPDET_SENSORS_GRID.SelectedItem is ScadaSensorRowItem row)
        {
            _onOpenSensor?.Invoke(row.SensorId);
        }
    }

    private void OpenWorkOrderLink_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id } && !string.IsNullOrWhiteSpace(id))
        {
            _onOpenWorkOrder?.Invoke(id);
        }
    }

    private void WorkOrderGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (WP_REPDET_WORKORDERS_GRID.SelectedItem is WorkOrderRowItem row)
        {
            _onOpenWorkOrder?.Invoke(row.WorkOrderId);
        }
    }

    private void DispatchInspectionAsset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: InspectionTrackerRowItem row })
        {
            _onOpenDispatch?.Invoke(row.Data.DispatchRequest);
        }
    }

    private void AddInspection_Click(object sender, RoutedEventArgs e) => _onAddInspection?.Invoke();

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
