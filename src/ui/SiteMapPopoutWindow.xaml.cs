using System.Windows;
using System.Windows.Input;
using WindPark.Adapters.Session;
using WindPark.Contracts.Diagnostics;
using WindPark.Contracts.Runtime;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Rendering;
using WindPark.UI.Theme;

namespace WindPark.UI;

/// <summary>
/// Standalone multi-monitor wallboard window hosting the shared SiteWakeMapRenderer.
/// Coalesces high-speed snapshots and skips redraws while minimized.
/// </summary>
public partial class SiteMapPopoutWindow : Window
{
    private readonly ISimulationSessionHost _session;
    private readonly Func<string?>? _getSelectedTurbineId;
    private readonly Action<string>? _onSelectTurbine;
    private readonly Action<string>? _onOpenTurbineDetail;
    private readonly SiteWakeMapRenderer _renderer = new();
    private readonly UiSnapshotCoalescer _snapshotCoalescer;

    private ScadaSnapshot _latestSnapshot;
    private string? _localSelectedTurbineId;
    private int _wakeConeMode;
    private double _zoom = 1.0;
    private double _panX;
    private double _panY;
    private bool _isPanning;
    private Point _lastPanPoint;
    private int _lastTurbineCount = -1;

    private bool _isFullscreen;
    private WindowStyle _savedWindowStyle = WindowStyle.SingleBorderWindow;
    private WindowState _savedWindowState = WindowState.Normal;
    private ResizeMode _savedResizeMode = ResizeMode.CanResize;

    public SiteMapPopoutWindow(
        ISimulationSessionHost session,
        Func<string?>? getSelectedTurbineId = null,
        Action<string>? onSelectTurbine = null,
        Action<string>? onOpenTurbineDetail = null)
    {
        InitializeComponent();
        _session = session;
        _getSelectedTurbineId = getSelectedTurbineId;
        _onSelectTurbine = onSelectTurbine;
        _onOpenTurbineDetail = onOpenTurbineDetail;
        _latestSnapshot = session.CurrentSnapshot;
        _localSelectedTurbineId = getSelectedTurbineId?.Invoke() ?? _latestSnapshot.TurbineFleet.Turbines.FirstOrDefault()?.TurbineId;

        _snapshotCoalescer = new UiSnapshotCoalescer(
            Dispatcher,
            snapshot =>
            {
                _latestSnapshot = snapshot;
                if (WindowState == WindowState.Minimized) return;
                RenderLatest(force: false);
            },
            perfMetric: WindParkPerfMetric.UiRefreshMimicMs,
            trackOpenConsoleWindow: true);

        _session.SnapshotUpdated += OnSnapshotUpdated;
        ScadaThemeManager.ThemeChanged += OnThemeChanged;
        Loaded += (_, _) => RenderLatest(force: true);
        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Minimized) RenderLatest(force: true);
        };
        Closed += (_, _) =>
        {
            _snapshotCoalescer.Cancel();
            _session.SnapshotUpdated -= OnSnapshotUpdated;
            ScadaThemeManager.ThemeChanged -= OnThemeChanged;
        };
    }

    private void OnSnapshotUpdated(ScadaSnapshot snapshot) => _snapshotCoalescer.Post(snapshot);

    private void OnThemeChanged(UiThemeMode _)
    {
        if (Dispatcher.CheckAccess()) RenderLatest(force: true);
        else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished) Dispatcher.BeginInvoke(() => RenderLatest(force: true));
    }

    private void RenderLatest(bool force)
    {
        if (_session.IsStandbyMode)
        {
            WP_SITEMAP_POPOUT_CANVAS.Children.Clear();
            return;
        }

        var turbines = _latestSnapshot.TurbineFleet.Turbines;
        if (turbines.Count != _lastTurbineCount)
        {
            _lastTurbineCount = turbines.Count;
            _zoom = 1.0;
            _panX = 0.0;
            _panY = 0.0;
            WP_SITEMAP_POPOUT_RESET_BTN.Content = "Reset View (100%)";
            force = true;
        }

        string? selectedId = _getSelectedTurbineId?.Invoke() ?? _localSelectedTurbineId;
        _renderer.Render(
            WP_SITEMAP_POPOUT_CANVAS,
            _latestSnapshot,
            selectedId,
            _wakeConeMode,
            _zoom,
            _panX,
            _panY,
            _session.SpeedMultiplier,
            force: force,
            onTurbineClick: HandleTurbineClick);

        int mins = Math.Clamp(_latestSnapshot.WeatherSite.MinuteOfDay, 0, 1439);
        WP_SITEMAP_POPOUT_PLANT_PILL.Text = $"{_session.EffectivePlantName} • {turbines.Count} Units";
        WP_SITEMAP_POPOUT_TELEMETRY.Text =
            $"Day {_latestSnapshot.WeatherSite.DayNumber} {mins / 60:D2}:{mins % 60:D2} • {_latestSnapshot.WeatherSite.FreeStreamWindSpeedMps:F1} m/s";
    }

    private void HandleTurbineClick(string turbineId, MouseButtonEventArgs e)
    {
        _localSelectedTurbineId = turbineId;
        _onSelectTurbine?.Invoke(turbineId);
        RenderLatest(force: true);
        if (e.ClickCount >= 2)
        {
            _onOpenTurbineDetail?.Invoke(turbineId);
        }
    }

    private void CycleWakeMode_Click(object sender, RoutedEventArgs e)
    {
        _wakeConeMode = (_wakeConeMode + 1) % 3;
        WP_SITEMAP_POPOUT_WAKE_BTN.Content = _wakeConeMode switch
        {
            1 => "Wakes: Selected",
            2 => "Wakes: Off",
            _ => "Wakes: All"
        };
        RenderLatest(force: true);
    }

    private void ResetView_Click(object sender, RoutedEventArgs e)
    {
        _zoom = 1.0;
        _panX = 0.0;
        _panY = 0.0;
        WP_SITEMAP_POPOUT_RESET_BTN.Content = "Reset View (100%)";
        RenderLatest(force: true);
    }

    private void SiteMapCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => RenderLatest(force: true);

    private void SiteMapCanvas_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        double factor = e.Delta > 0 ? 1.15 : (1.0 / 1.15);
        _zoom = Math.Clamp(_zoom * factor, 0.5, 4.0);
        WP_SITEMAP_POPOUT_RESET_BTN.Content = $"Reset View ({_zoom * 100.0:F0}%)";
        RenderLatest(force: true);
        e.Handled = true;
    }

    private void SiteMapCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, WP_SITEMAP_POPOUT_CANVAS))
        {
            _isPanning = true;
            _lastPanPoint = e.GetPosition(WP_SITEMAP_POPOUT_CANVAS);
            WP_SITEMAP_POPOUT_CANVAS.CaptureMouse();
        }
    }

    private void SiteMapCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isPanning) return;
        Point cur = e.GetPosition(WP_SITEMAP_POPOUT_CANVAS);
        _panX += cur.X - _lastPanPoint.X;
        _panY += cur.Y - _lastPanPoint.Y;
        _lastPanPoint = cur;
        RenderLatest(force: true);
    }

    private void SiteMapCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isPanning)
        {
            _isPanning = false;
            WP_SITEMAP_POPOUT_CANVAS.ReleaseMouseCapture();
        }
    }

    private void SiteMapCanvas_LostMouseCapture(object sender, MouseEventArgs e) => _isPanning = false;

    private void ToggleFullscreenButton_Click(object sender, RoutedEventArgs e) => ToggleFullscreen();

    private void PopoutWindow_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F11)
        {
            ToggleFullscreen();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _isFullscreen)
        {
            ExitFullscreen();
            e.Handled = true;
        }
    }

    private void ToggleFullscreen()
    {
        if (_isFullscreen)
        {
            ExitFullscreen();
            return;
        }
        _savedWindowStyle = WindowStyle;
        _savedWindowState = WindowState;
        _savedResizeMode = ResizeMode;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowState = WindowState.Normal;
        WindowState = WindowState.Maximized;
        _isFullscreen = true;
        WP_SITEMAP_POPOUT_FULLSCREEN_BTN.Content = "Exit Fullscreen (Esc)";
    }

    private void ExitFullscreen()
    {
        if (!_isFullscreen) return;
        WindowStyle = _savedWindowStyle;
        ResizeMode = _savedResizeMode;
        WindowState = _savedWindowState;
        _isFullscreen = false;
        WP_SITEMAP_POPOUT_FULLSCREEN_BTN.Content = "Fullscreen (F11)";
    }
}
