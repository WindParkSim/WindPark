using System.Windows;
using System.Windows.Controls;
using WindPark.Adapters.Session;
using WindPark.Contracts.Diagnostics;
using WindPark.Contracts.Runtime;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Rendering;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class PlantDashboardsWindow : Window
{
    private readonly ISimulationSessionHost _session;
    private readonly PlantDashboardsViewModel _viewModel;
    private readonly Action? _openFleetPolicies;
    private readonly Action? _openBessSwitchyard;
    private readonly Action? _openFinancialLedger;
    private readonly UiSnapshotCoalescer _snapshotCoalescer;

    public PlantDashboardsWindow(
        ISimulationSessionHost session,
        PlantDashboardTab initialTab = PlantDashboardTab.Generation,
        Action? openFleetPolicies = null,
        Action? openBessSwitchyard = null,
        Action? openFinancialLedger = null)
    {
        InitializeComponent();
        // Scale cleanly to fit all contents on first open while never overflowing shorter displays (e.g., 1280x720).
        MaxHeight = Math.Max(MinHeight, SystemParameters.WorkArea.Height - 36.0);
        DialogSizeMemory.Attach(this, "PlantDashboardsWindow");

        _session = session;
        _openFleetPolicies = openFleetPolicies;
        _openBessSwitchyard = openBessSwitchyard;
        _openFinancialLedger = openFinancialLedger;

        _viewModel = new PlantDashboardsViewModel(session, initialTab);
        DataContext = _viewModel;
        _snapshotCoalescer = new UiSnapshotCoalescer(
            Dispatcher,
            _viewModel.RefreshFromSnapshot,
            perfMetric: WindParkPerfMetric.UiRefreshOtherConsolesMs,
            trackOpenConsoleWindow: true);

        _viewModel.ChartDataChanged += RenderActiveChart;
        _session.SnapshotUpdated += OnSnapshotUpdated;
        ScadaThemeManager.ThemeChanged += OnThemeChanged;
        Loaded += (_, _) => RenderActiveChart();
        Closed += (_, _) =>
        {
            _snapshotCoalescer.Cancel();
            ScadaThemeManager.ThemeChanged -= OnThemeChanged;
            _session.SnapshotUpdated -= OnSnapshotUpdated;
            _viewModel.ChartDataChanged -= RenderActiveChart;
            DataContext = null;
        };
    }

    private void OnThemeChanged(UiThemeMode _)
    {
        if (Dispatcher.CheckAccess()) _viewModel.Refresh();
        else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished) Dispatcher.BeginInvoke(_viewModel.Refresh);
    }

    public void SelectTab(PlantDashboardTab tab) => _viewModel.ActiveTab = tab;
    public void SelectHorizonHours(int hours) => _viewModel.HorizonHours = hours;

    private void OnSnapshotUpdated(ScadaSnapshot snapshot) =>
        _snapshotCoalescer.Post(snapshot);

    private void TabButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && Enum.TryParse<PlantDashboardTab>(tag, out var tab))
        {
            _viewModel.ActiveTab = tab;
        }
    }

    private void RangeButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && int.TryParse(tag, out int hours))
        {
            _viewModel.HorizonHours = hours;
        }
    }

    private void ChartCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => RenderActiveChart();

    private void RenderActiveChart()
    {
        if (!IsLoaded || WP_DASH_CHART_CANVAS is null) return;
        var snap = _viewModel.LatestSnapshot;
        var plant = snap.PlantBessGrid;
        double ratedMw = snap.TurbineFleet.Turbines.Sum(static t => t.RatedPowerMw);

        switch (_viewModel.ActiveTab)
        {
            case PlantDashboardTab.Generation:
                PlantDashboardChartRenderer.RenderGenerationChart(
                    WP_DASH_CHART_CANVAS,
                    _viewModel.GetCurrentHistorianSeries(),
                    ratedMw,
                    plant.EffectivePoiCapMw);
                break;

            case PlantDashboardTab.WindHistorian:
                PlantDashboardChartRenderer.RenderWindHistorianChart(
                    WP_DASH_CHART_CANVAS,
                    _viewModel.GetCurrentWindHistorianSeries(),
                    cutInMps: 3.0,
                    ratedMps: 11.5,
                    cutOutMps: 25.0);
                break;

            case PlantDashboardTab.DemandAndBess:
                PlantDashboardChartRenderer.RenderDemandAndBessChart(
                    WP_DASH_CHART_CANVAS,
                    _viewModel.GetCurrentHistorianSeries(),
                    ratedMw);
                break;

            case PlantDashboardTab.MarketAndPrices:
                PlantDashboardChartRenderer.RenderMarketPriceChart(
                    WP_DASH_CHART_CANVAS,
                    _viewModel.GetCurrentHistorianSeries(),
                    plant.PpaPriceUsdPerMwh);
                break;

            case PlantDashboardTab.Financials:
                PlantDashboardChartRenderer.RenderFinancialsBarChart(
                    WP_DASH_CHART_CANVAS,
                    _viewModel.GetDailyFinancialLedger(),
                    _viewModel.FinancialChartDayCount);
                break;
        }
    }

    private void ContextActionButton_Click(object sender, RoutedEventArgs e)
    {
        switch (_viewModel.ActiveTab)
        {
            case PlantDashboardTab.Generation:
            case PlantDashboardTab.WindHistorian:
                _openFleetPolicies?.Invoke();
                break;
            case PlantDashboardTab.DemandAndBess:
                _openBessSwitchyard?.Invoke();
                break;
            case PlantDashboardTab.MarketAndPrices:
            case PlantDashboardTab.Financials:
                _openFinancialLedger?.Invoke();
                break;
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
