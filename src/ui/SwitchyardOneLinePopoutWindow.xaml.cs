using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using WindPark.Adapters.Session;
using WindPark.Contracts.Diagnostics;
using WindPark.Contracts.Runtime;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Rendering;
using WindPark.UI.Theme;

namespace WindPark.UI;

/// <summary>
/// Standalone multi-monitor wallboard hosting the SwitchyardOneLineRenderer.
/// Automatically stops its 66 ms flow-dash timer while paused, in standby, or minimized.
/// </summary>
public partial class SwitchyardOneLinePopoutWindow : Window
{
    private readonly ISimulationSessionHost _session;
    private readonly SwitchyardOneLineRenderer _renderer = new();
    private readonly UiSnapshotCoalescer _snapshotCoalescer;
    private readonly DispatcherTimer _flowTimer;
    private ScadaSnapshot _latestSnapshot;

    private double _zoom = 1.0;
    private double _tx;
    private double _ty;
    private bool _isDragging;
    private Point _dragStart;
    private double _origTx;
    private double _origTy;

    private bool _isFullscreen;
    private WindowStyle _savedWindowStyle = WindowStyle.SingleBorderWindow;
    private WindowState _savedWindowState = WindowState.Normal;
    private ResizeMode _savedResizeMode = ResizeMode.CanResize;

    public bool IsFlowTimerRunning => _flowTimer.IsEnabled;

    public SwitchyardOneLinePopoutWindow(ISimulationSessionHost session)
    {
        InitializeComponent();
        _session = session;
        _latestSnapshot = session.CurrentSnapshot;

        _flowTimer = new DispatcherTimer(DispatcherPriority.Render, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(66)
        };
        _flowTimer.Tick += (_, _) => _renderer.AdvanceFlowDash(0.36);

        _snapshotCoalescer = new UiSnapshotCoalescer(
            Dispatcher,
            snapshot =>
            {
                _latestSnapshot = snapshot;
                if (WindowState == WindowState.Minimized) return;
                RenderLatest();
            },
            perfMetric: WindParkPerfMetric.UiRefreshOtherConsolesMs,
            trackOpenConsoleWindow: true);

        _session.SnapshotUpdated += OnSnapshotUpdated;
        _session.PlaybackStateChanged += OnPlaybackStateChanged;
        ScadaThemeManager.ThemeChanged += OnThemeChanged;
        Loaded += (_, _) =>
        {
            RenderLatest();
            SyncFlowTimer();
        };
        StateChanged += (_, _) =>
        {
            SyncFlowTimer();
            if (WindowState != WindowState.Minimized) RenderLatest();
        };
        Closed += (_, _) =>
        {
            _flowTimer.Stop();
            _snapshotCoalescer.Cancel();
            _session.SnapshotUpdated -= OnSnapshotUpdated;
            _session.PlaybackStateChanged -= OnPlaybackStateChanged;
            ScadaThemeManager.ThemeChanged -= OnThemeChanged;
        };

        RenderLatest();
        SyncFlowTimer();
    }

    private void OnSnapshotUpdated(ScadaSnapshot snapshot) => _snapshotCoalescer.Post(snapshot);

    private void OnPlaybackStateChanged()
    {
        if (Dispatcher.CheckAccess()) SyncFlowTimer();
        else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished) Dispatcher.BeginInvoke(SyncFlowTimer);
    }

    private void OnThemeChanged(UiThemeMode _)
    {
        if (Dispatcher.CheckAccess()) RenderLatest();
        else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished) Dispatcher.BeginInvoke(RenderLatest);
    }

    public void SyncFlowTimer()
    {
        bool shouldRun = WindowState != WindowState.Minimized
            && !_session.IsStandbyMode
            && !_session.IsPaused;
        if (shouldRun && !_flowTimer.IsEnabled) _flowTimer.Start();
        else if (!shouldRun && _flowTimer.IsEnabled) _flowTimer.Stop();
    }

    private void RenderLatest()
    {
        if (_session.IsStandbyMode)
        {
            WP_SWITCHYARD_POPOUT_CANVAS.Children.Clear();
            WP_SWITCHYARD_POPOUT_STATUS_PILL.Text = "STANDBY";
            return;
        }

        _renderer.Render(WP_SWITCHYARD_POPOUT_CANVAS, _latestSnapshot, static _ => { });
        var grid = _latestSnapshot.PlantBessGrid;
        string poi = grid.UtilityBlackoutActive ? "GRID OUTAGE" : (grid.PoiExportMw > 0.01 ? "EXPORTING" : "ONLINE");
        WP_SWITCHYARD_POPOUT_STATUS_PILL.Text = $"{poi} • {grid.PoiExportMw:F1} MW • AUX {grid.AuxBusSource}";
    }

    private void ApplyTransform()
    {
        double w = WP_SWITCHYARD_POPOUT_VIEWPORT.ActualWidth > 1 ? WP_SWITCHYARD_POPOUT_VIEWPORT.ActualWidth : 860.0;
        double h = WP_SWITCHYARD_POPOUT_VIEWPORT.ActualHeight > 1 ? WP_SWITCHYARD_POPOUT_VIEWPORT.ActualHeight : 238.0;
        if (_zoom <= 1.001)
        {
            _zoom = 1.0;
            _tx = 0;
            _ty = 0;
        }
        else
        {
            _tx = Math.Min(40, Math.Max(w * (1 - _zoom) - 40, _tx));
            _ty = Math.Min(40, Math.Max(h * (1 - _zoom) - 40, _ty));
        }
        WP_SWITCHYARD_POPOUT_SCALE.ScaleX = _zoom;
        WP_SWITCHYARD_POPOUT_SCALE.ScaleY = _zoom;
        WP_SWITCHYARD_POPOUT_TRANSLATE.X = _tx;
        WP_SWITCHYARD_POPOUT_TRANSLATE.Y = _ty;
        WP_SWITCHYARD_POPOUT_ZOOM_TEXT.Text = $"{Math.Round(_zoom * 100):F0}%";
        WP_SWITCHYARD_POPOUT_RESET_BTN.IsEnabled = _zoom > 1.001 || Math.Abs(_tx) >= 1 || Math.Abs(_ty) >= 1;
        WP_SWITCHYARD_POPOUT_VIEWPORT.Cursor = _zoom > 1.001 ? (_isDragging ? Cursors.ScrollAll : Cursors.SizeAll) : Cursors.Arrow;
    }

    private void SetZoomAt(double newScale, double ax, double ay)
    {
        double clamped = Math.Clamp(newScale, 1.0, 3.0);
        double ratio = clamped / _zoom;
        _tx = ax - (ax - _tx) * ratio;
        _ty = ay - (ay - _ty) * ratio;
        _zoom = clamped;
        ApplyTransform();
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e)
        => SetZoomAt(_zoom * 1.25, WP_SWITCHYARD_POPOUT_VIEWPORT.ActualWidth * 0.5, WP_SWITCHYARD_POPOUT_VIEWPORT.ActualHeight * 0.5);

    private void ZoomOut_Click(object sender, RoutedEventArgs e)
        => SetZoomAt(_zoom / 1.25, WP_SWITCHYARD_POPOUT_VIEWPORT.ActualWidth * 0.5, WP_SWITCHYARD_POPOUT_VIEWPORT.ActualHeight * 0.5);

    private void ZoomReset_Click(object sender, RoutedEventArgs e)
    {
        _zoom = 1.0;
        _tx = 0;
        _ty = 0;
        _isDragging = false;
        ApplyTransform();
    }

    private void Viewport_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var pos = e.GetPosition(WP_SWITCHYARD_POPOUT_VIEWPORT);
        SetZoomAt(_zoom * (e.Delta > 0 ? 1.15 : 1.0 / 1.15), pos.X, pos.Y);
        e.Handled = true;
    }

    private void Viewport_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_zoom <= 1.001) return;
        _isDragging = true;
        _dragStart = e.GetPosition(WP_SWITCHYARD_POPOUT_VIEWPORT);
        _origTx = _tx;
        _origTy = _ty;
        WP_SWITCHYARD_POPOUT_VIEWPORT.CaptureMouse();
    }

    private void Viewport_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDragging) return;
        var pos = e.GetPosition(WP_SWITCHYARD_POPOUT_VIEWPORT);
        _tx = _origTx + (pos.X - _dragStart.X);
        _ty = _origTy + (pos.Y - _dragStart.Y);
        ApplyTransform();
    }

    private void Viewport_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging) return;
        _isDragging = false;
        WP_SWITCHYARD_POPOUT_VIEWPORT.ReleaseMouseCapture();
        ApplyTransform();
    }

    private void Viewport_LostMouseCapture(object sender, MouseEventArgs e) => _isDragging = false;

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
        WP_SWITCHYARD_POPOUT_FULLSCREEN_BTN.Content = "Exit Fullscreen (Esc)";
    }

    private void ExitFullscreen()
    {
        if (!_isFullscreen) return;
        WindowStyle = _savedWindowStyle;
        ResizeMode = _savedResizeMode;
        WindowState = _savedWindowState;
        _isFullscreen = false;
        WP_SWITCHYARD_POPOUT_FULLSCREEN_BTN.Content = "Fullscreen (F11)";
    }
}
