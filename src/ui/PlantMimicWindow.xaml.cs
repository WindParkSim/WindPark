using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WindPark.Adapters.Catalog;
using WindPark.Adapters.Session;
using WindPark.Contracts.Diagnostics;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Runtime;
using WindPark.UI.Helpers;
using WindPark.UI.Rendering;

namespace WindPark.UI;

/// <summary>
/// Standalone multi-monitor passive SCADA Wallboard window hosting the Plant &amp; Grid One-Line Mimic (BL-085).
/// Supports independent monitor maximize, F11 full-bleed wallboard mode, and O(1) viewport-only zoom/pan
/// while remaining strictly passive (zero plant-state mutations).
/// </summary>
public partial class PlantMimicWindow : Window
{
    private readonly ISimulationSessionHost _session;
    private readonly PlantGridDiagramRenderer _renderer = new();
    private readonly UiSnapshotCoalescer _snapshotCoalescer;
    private bool _animHookAttached;
    private long _lastAnimTimestamp;
    private TimeSpan _lastRenderingTime = TimeSpan.MinValue;
    private ScadaSnapshot _latestSnapshot;
    private string? _cachedMapId;
    private MapPreset? _cachedMapPreset;

    private bool _isPanning;
    private Point _lastPanPoint;
    private bool _isFullscreen;
    private WindowStyle _savedWindowStyle = WindowStyle.SingleBorderWindow;
    private WindowState _savedWindowState = WindowState.Normal;
    private ResizeMode _savedResizeMode = ResizeMode.CanResize;

    public PlantMimicWindow(ISimulationSessionHost session)
    {
        InitializeComponent();
        _session = session;
        _latestSnapshot = session.CurrentSnapshot;

        _snapshotCoalescer = new UiSnapshotCoalescer(
            Dispatcher,
            snapshot =>
            {
                _latestSnapshot = snapshot;
                RenderLatest();
            },
            perfMetric: WindParkPerfMetric.UiRefreshMimicMs,
            trackOpenConsoleWindow: true);
        _lastAnimTimestamp = Stopwatch.GetTimestamp();

        _session.SnapshotUpdated += OnSnapshotUpdated;
        _session.PlaybackStateChanged += OnPlaybackStateChanged;
        WindPark.UI.Theme.ScadaThemeManager.ThemeChanged += OnThemeChanged;
        Loaded += (_, _) =>
        {
            RenderLatest();
            SyncAnimationHook();
        };
        StateChanged += (_, _) => SyncAnimationHook();
        Closed += (_, _) =>
        {
            _snapshotCoalescer.Cancel();
            SetAnimationAttached(false);
            WindPark.UI.Theme.ScadaThemeManager.ThemeChanged -= OnThemeChanged;
            _session.SnapshotUpdated -= OnSnapshotUpdated;
            _session.PlaybackStateChanged -= OnPlaybackStateChanged;
        };
    }

    private void OnThemeChanged(WindPark.UI.Audio.UiThemeMode _)
    {
        if (Dispatcher.CheckAccess())
        {
            RenderLatest();
        }
        else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
        {
            Dispatcher.BeginInvoke(RenderLatest);
        }
    }

    private void OnPlaybackStateChanged()
    {
        if (Dispatcher.CheckAccess())
        {
            SyncAnimationHook();
        }
        else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
        {
            Dispatcher.BeginInvoke(SyncAnimationHook);
        }
    }

    private void SyncAnimationHook()
    {
        bool shouldAnimate = IsLoaded
            && WindowState != WindowState.Minimized
            && !_session.IsStandbyMode
            && !_session.IsPaused;
        SetAnimationAttached(shouldAnimate);
    }

    private void SetAnimationAttached(bool attach)
    {
        if (attach && !_animHookAttached)
        {
            _lastAnimTimestamp = Stopwatch.GetTimestamp();
            _lastRenderingTime = TimeSpan.MinValue;
            CompositionTarget.Rendering += OnAnimationFrame;
            _animHookAttached = true;
        }
        else if (!attach && _animHookAttached)
        {
            CompositionTarget.Rendering -= OnAnimationFrame;
            _animHookAttached = false;
            _lastRenderingTime = TimeSpan.MinValue;
        }
    }

    private void OnAnimationFrame(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized || _session.IsStandbyMode || _session.IsPaused)
        {
            SetAnimationAttached(false);
            return;
        }

        if (e is RenderingEventArgs rea)
        {
            if (rea.RenderingTime == _lastRenderingTime)
            {
                return;
            }
            _lastRenderingTime = rea.RenderingTime;
        }

        long now = Stopwatch.GetTimestamp();
        double dt = Stopwatch.GetElapsedTime(_lastAnimTimestamp, now).TotalSeconds;
        if (dt < 0.014)
        {
            return;
        }
        _lastAnimTimestamp = now;

        using var perfScope = WindParkPerfEventSource.Log.BeginScope(WindParkPerfMetric.TimerMimicAnimMs);
        _renderer.AdvanceAnimationInPlace(dt, isPaused: false);
    }

    private void OnSnapshotUpdated(ScadaSnapshot snapshot)
    {
        _snapshotCoalescer.Post(snapshot);
    }

    private void RenderLatest()
    {
        if (_session.IsStandbyMode)
        {
            PopoutDiagramCanvas.Children.Clear();
            return;
        }

        int minNumericIntervalMs = _session.SpeedMultiplier >= 50
            ? 500
            : (_session.SpeedMultiplier >= 10 ? 350 : 120);
        var model = _renderer.Render(
            PopoutDiagramCanvas,
            _latestSnapshot,
            ResolveCachedMapPreset(),
            _session.EffectivePlantName,
            minNumericRebuildIntervalMs: minNumericIntervalMs);

        WP_MIMIC_POPOUT_MAP_PILL.Text = model.HeaderMapPillText;

        int mins = Math.Clamp(_latestSnapshot.WeatherSite.MinuteOfDay, 0, 1439);
        WP_MIMIC_POPOUT_TELEMETRY.Text =
            $"Day {_latestSnapshot.WeatherSite.DayNumber} {mins / 60:D2}:{mins % 60:D2}  •  {_latestSnapshot.WeatherSite.FreeStreamWindSpeedMps:F1} m/s";
        SyncResetButtonVisibility();
    }

    private MapPreset? ResolveCachedMapPreset()
    {
        string mapId = _session.MapId;
        if (string.IsNullOrWhiteSpace(mapId)) return null;
        if (string.Equals(_cachedMapId, mapId, StringComparison.OrdinalIgnoreCase))
        {
            return _cachedMapPreset;
        }

        _cachedMapId = mapId;
        try
        {
            _cachedMapPreset = MapCatalogAdapter.LoadMapBundle(mapId).Map;
        }
        catch
        {
            _cachedMapPreset = null;
        }

        return _cachedMapPreset;
    }

    private void PopoutDiagramCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (PopoutDiagramCanvas.Children.Count == 0 || _renderer.LatestModel is null || _renderer.NeedsFluidRelayout(PopoutDiagramCanvas))
        {
            RenderLatest();
        }
        else
        {
            _renderer.UpdateViewportFit(PopoutDiagramCanvas);
        }
    }

    private void Viewport_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        double factor = e.Delta > 0 ? 1.15 : (1.0 / 1.15);
        Point pos = e.GetPosition(PopoutDiagramCanvas);
        if (_renderer.ZoomAt(PopoutDiagramCanvas, factor, pos))
        {
            SyncResetButtonVisibility();
            e.Handled = true;
        }
    }

    private void Viewport_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_renderer.ZoomFactor <= 1.005) return;
        _isPanning = true;
        _lastPanPoint = e.GetPosition(WP_MIMIC_POPOUT_VIEWPORT);
        WP_MIMIC_POPOUT_VIEWPORT.CaptureMouse();
        e.Handled = true;
    }

    private void Viewport_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isPanning) return;
        Point cur = e.GetPosition(WP_MIMIC_POPOUT_VIEWPORT);
        double dx = cur.X - _lastPanPoint.X;
        double dy = cur.Y - _lastPanPoint.Y;
        _lastPanPoint = cur;
        _renderer.PanBy(PopoutDiagramCanvas, dx, dy);
        SyncResetButtonVisibility();
    }

    private void Viewport_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isPanning) return;
        _isPanning = false;
        WP_MIMIC_POPOUT_VIEWPORT.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void ResetZoomButton_Click(object sender, RoutedEventArgs e)
    {
        _renderer.ResetZoomAndPan(PopoutDiagramCanvas);
        SyncResetButtonVisibility();
    }

    private void SyncResetButtonVisibility()
    {
        if (_renderer.IsZoomedOrPanned)
        {
            WP_MIMIC_POPOUT_RESET_BTN.Content = $"Reset ({_renderer.ZoomFactor * 100.0:F0}%)";
            WP_MIMIC_POPOUT_RESET_BTN.Visibility = Visibility.Visible;
        }
        else
        {
            WP_MIMIC_POPOUT_RESET_BTN.Visibility = Visibility.Collapsed;
        }
    }

    private void ToggleFullscreenButton_Click(object sender, RoutedEventArgs e) => ToggleFullscreen();

    private void PlantMimicWindow_KeyDown(object sender, KeyEventArgs e)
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
        WindowState = WindowState.Normal; // ensure clean monitor-bound maximize transition
        WindowState = WindowState.Maximized;
        _isFullscreen = true;
        WP_MIMIC_POPOUT_FULLSCREEN_BTN.Content = "Exit Fullscreen (Esc)";
    }

    private void ExitFullscreen()
    {
        if (!_isFullscreen) return;
        WindowStyle = _savedWindowStyle;
        ResizeMode = _savedResizeMode;
        WindowState = _savedWindowState;
        _isFullscreen = false;
        WP_MIMIC_POPOUT_FULLSCREEN_BTN.Content = "Fullscreen (F11)";
    }
}
