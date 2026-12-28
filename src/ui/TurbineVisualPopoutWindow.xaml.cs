using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using WindPark.Adapters.Catalog;
using WindPark.Adapters.Session;
using WindPark.Contracts.Diagnostics;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Runtime;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Rendering;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

/// <summary>
/// Standalone multi-monitor window pinned to a specific turbine ID hosting one of the three static
/// visual views: Orthographic Mimic, Switching One-Line, or OEM Power Curve (zero animation timers).
/// </summary>
public partial class TurbineVisualPopoutWindow : Window
{
    private readonly ISimulationSessionHost _session;
    private readonly string _turbineId;
    private readonly TurbinePopoutKind _kind;
    private readonly UiSnapshotCoalescer _snapshotCoalescer;
    private readonly TurbineMimicRenderer _mimicRenderer = new();
    private readonly TurbineSwitchingRenderer _switchingRenderer = new();

    private ScadaSnapshot _latestSnapshot;
    private string? _cachedMapId;
    private IReadOnlyDictionary<string, TurbineModelPreset>? _cachedModels;
    private bool _showCallouts = true;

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

    public string PinnedTurbineId => _turbineId;
    public TurbinePopoutKind PopoutKind => _kind;

    public TurbineVisualPopoutWindow(ISimulationSessionHost session, string turbineId, TurbinePopoutKind kind)
    {
        InitializeComponent();
        _session = session;
        _turbineId = turbineId;
        _kind = kind;
        _latestSnapshot = session.CurrentSnapshot;

        string kindLabel = kind switch
        {
            TurbinePopoutKind.OrthographicMimic => "ORTHOGRAPHIC MIMIC",
            TurbinePopoutKind.SwitchingOneLine => "SWITCHING ONE-LINE",
            TurbinePopoutKind.PowerCurve => "POWER CURVE",
            _ => "VISUAL"
        };
        string titleLabel = kind switch
        {
            TurbinePopoutKind.OrthographicMimic => "Orthographic Mimic",
            TurbinePopoutKind.SwitchingOneLine => "Switching One-Line",
            TurbinePopoutKind.PowerCurve => "Power Curve",
            _ => "Visual"
        };
        Title = $"WindPark SCADA - {turbineId} {titleLabel}";
        WP_TURBINE_POPOUT_TITLE.Text = $"{turbineId} // {kindLabel}";

        if (kind == TurbinePopoutKind.PowerCurve)
        {
            WP_TURBINE_POPOUT_CURVE_HOST.Visibility = Visibility.Visible;
            Width = 980;
            Height = 500;
        }
        else
        {
            WP_TURBINE_POPOUT_CANVAS_HOST.Visibility = Visibility.Visible;
            WP_TURBINE_POPOUT_ZOOM_BAR.Visibility = Visibility.Visible;
            WP_TURBINE_POPOUT_CALLOUTS_CHK.Visibility = kind == TurbinePopoutKind.OrthographicMimic
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        _snapshotCoalescer = new UiSnapshotCoalescer(
            Dispatcher,
            snapshot =>
            {
                _latestSnapshot = snapshot;
                if (WindowState == WindowState.Minimized) return;
                RenderLatest(forceRebuild: false);
            },
            perfMetric: WindParkPerfMetric.UiRefreshTurbineDetailMs,
            trackOpenConsoleWindow: true);

        _session.SnapshotUpdated += OnSnapshotUpdated;
        ScadaThemeManager.ThemeChanged += OnThemeChanged;
        Loaded += (_, _) => RenderLatest(forceRebuild: false);
        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Minimized) RenderLatest(forceRebuild: false);
        };
        Closed += (_, _) =>
        {
            _snapshotCoalescer.Cancel();
            _session.SnapshotUpdated -= OnSnapshotUpdated;
            ScadaThemeManager.ThemeChanged -= OnThemeChanged;
        };

        RenderLatest(forceRebuild: true);
    }

    private void OnSnapshotUpdated(ScadaSnapshot snapshot) => _snapshotCoalescer.Post(snapshot);

    private void OnThemeChanged(UiThemeMode _)
    {
        if (Dispatcher.CheckAccess()) RenderLatest(forceRebuild: true);
        else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished) Dispatcher.BeginInvoke(() => RenderLatest(forceRebuild: true));
    }

    private void RenderLatest(bool forceRebuild)
    {
        if (WP_TURBINE_POPOUT_CANVAS is null || WP_TURBINE_POPOUT_CURVE_CONTROL is null) return;

        if (_session.IsStandbyMode)
        {
            ShowEmpty("Simulation in standby.");
            return;
        }

        var unit = _latestSnapshot.TurbineFleet.Turbines.FirstOrDefault(t =>
            string.Equals(t.TurbineId, _turbineId, StringComparison.OrdinalIgnoreCase));
        if (unit is null)
        {
            ShowEmpty("Unit not present in active fleet.");
            return;
        }

        WP_TURBINE_POPOUT_EMPTY.Visibility = Visibility.Collapsed;
        var models = ResolveCachedModels();
        models.TryGetValue(unit.ModelId, out var preset);

        int mins = Math.Clamp(_latestSnapshot.WeatherSite.MinuteOfDay, 0, 1439);
        double localWind = _latestSnapshot.WeatherSite.TurbineWindSamples.TryGetValue(unit.TurbineId, out var sample)
            ? sample.EffectiveWindSpeedMps
            : _latestSnapshot.WeatherSite.FreeStreamWindSpeedMps;

        WP_TURBINE_POPOUT_MODEL_PILL.Text = preset?.DisplayName ?? unit.ModelId;
        string unitDisplaySuffix = string.IsNullOrWhiteSpace(unit.CustomName) ? (preset?.DisplayName ?? unit.ModelId) : unit.CustomName!;
        WP_TURBINE_POPOUT_TAG_PREFIX.Text = $"TURBINE {unit.TurbineId.ToUpperInvariant()} // ";
        WP_TURBINE_POPOUT_TAG_NAME.Text = unitDisplaySuffix;
        WP_TURBINE_POPOUT_CURVE_TAG_PREFIX.Text = $"TURBINE {unit.TurbineId.ToUpperInvariant()} // ";
        WP_TURBINE_POPOUT_CURVE_TAG_NAME.Text = unitDisplaySuffix;
        WP_TURBINE_POPOUT_UNIT_TAG.Visibility = _kind == TurbinePopoutKind.PowerCurve ? Visibility.Collapsed : Visibility.Visible;
        WP_TURBINE_POPOUT_STATE_PILL.Text = unit.LotoLocked ? "LOTO" : unit.OperationalState.ToString();
        WP_TURBINE_POPOUT_STATE_PILL.Foreground = ScadaMainViewModel.GetStateBrush(unit.OperationalState);
        WP_TURBINE_POPOUT_TELEMETRY.Text =
            $"Day {_latestSnapshot.WeatherSite.DayNumber} {mins / 60:D2}:{mins % 60:D2} • {localWind:F1} m/s • {unit.ActivePowerMw:F2} MW";

        if (_kind == TurbinePopoutKind.PowerCurve)
        {
            WP_TURBINE_POPOUT_CURVE_HOST.Visibility = Visibility.Visible;
            WP_TURBINE_POPOUT_CANVAS_HOST.Visibility = Visibility.Collapsed;

            var modelCaps = preset?.EffectiveCapabilities ?? TurbineModelCapabilities.DefaultFor(unit.Archetype);
            bool hwrtActive = unit.HighWindOperationMode == HighWindOperationMode.HIGH_WIND_RIDE_THROUGH && modelCaps.HighWindRideThroughSupported;
            WP_TURBINE_POPOUT_CURVE_CONTROL.ModelPreset = preset;
            WP_TURBINE_POPOUT_CURVE_CONTROL.LocalWindMps = localWind;
            WP_TURBINE_POPOUT_CURVE_CONTROL.ActivePowerMw = unit.ActivePowerMw;
            WP_TURBINE_POPOUT_CURVE_CONTROL.RatedPowerMw = unit.RatedPowerMw;
            WP_TURBINE_POPOUT_CURVE_CONTROL.DerateCapPct = unit.DerateCapPct;
            WP_TURBINE_POPOUT_CURVE_CONTROL.ThermalDerateActive = unit.ThermalDerateActive;
            WP_TURBINE_POPOUT_CURVE_CONTROL.HwrtRampStartMps = hwrtActive ? modelCaps.HwrtRampStartMps : null;
            WP_TURBINE_POPOUT_CURVE_CONTROL.HwrtFinalCutOutMps = hwrtActive ? modelCaps.HwrtFinalCutOutMps : null;
            WP_TURBINE_POPOUT_CURVE_CONTROL.OperatingDotBrush = ScadaMainViewModel.GetStateBrush(unit.OperationalState);
            WP_TURBINE_POPOUT_CURVE_CONTROL.InvalidateVisual();

            WP_TURBINE_POPOUT_CURVE_HEADER.Text =
                $"Actual: {unit.ActivePowerMw:F2} / {unit.RatedPowerMw:F2} MW  •  Local Wind: {localWind:F1} m/s  •  Limit: {unit.DerateCapPct:F0}%";
            string cutIn = preset is not null ? $"{preset.CutInWindSpeedMps:F1}" : "-";
            string rated = preset is not null ? $"{preset.RatedWindSpeedMps:F1}" : "-";
            string cutOut = preset is not null ? $"{preset.CutOutWindSpeedMps:F1}" : "-";
            WP_TURBINE_POPOUT_CURVE_FOOTER.Text =
                $"Cut-In: {cutIn} m/s  •  Rated: {rated} m/s  •  Cut-Out: {cutOut} m/s  •  Mode: {unit.HighWindOperationMode}";
            return;
        }

        WP_TURBINE_POPOUT_CURVE_HOST.Visibility = Visibility.Collapsed;
        WP_TURBINE_POPOUT_CANVAS_HOST.Visibility = Visibility.Visible;

        var mimicModel = TurbineMimicModel.FromSnapshot(unit, preset, _latestSnapshot);
        if (_kind == TurbinePopoutKind.OrthographicMimic)
        {
            _mimicRenderer.TryRender(WP_TURBINE_POPOUT_CANVAS, mimicModel, _showCallouts, onDrillDownTab: null, forceRebuild: forceRebuild);
        }
        else
        {
            _switchingRenderer.TryRender(WP_TURBINE_POPOUT_CANVAS, mimicModel, forceRebuild: forceRebuild);
        }
    }

    private void ShowEmpty(string message)
    {
        WP_TURBINE_POPOUT_CANVAS.Children.Clear();
        WP_TURBINE_POPOUT_CANVAS_HOST.Visibility = Visibility.Collapsed;
        WP_TURBINE_POPOUT_CURVE_HOST.Visibility = Visibility.Collapsed;
        WP_TURBINE_POPOUT_EMPTY.Text = message;
        WP_TURBINE_POPOUT_EMPTY.Visibility = Visibility.Visible;
        WP_TURBINE_POPOUT_UNIT_TAG.Visibility = Visibility.Collapsed;
    }

    private IReadOnlyDictionary<string, TurbineModelPreset> ResolveCachedModels()
    {
        string mapId = _session.MapId;
        if (_cachedModels is not null && string.Equals(_cachedMapId, mapId, StringComparison.OrdinalIgnoreCase))
        {
            return _cachedModels;
        }
        _cachedMapId = mapId;
        try
        {
            _cachedModels = MapCatalogAdapter.LoadMapBundle(mapId).TurbineModels;
        }
        catch
        {
            _cachedModels = new Dictionary<string, TurbineModelPreset>(StringComparer.OrdinalIgnoreCase);
        }
        return _cachedModels;
    }

    private void CalloutsCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        _showCallouts = WP_TURBINE_POPOUT_CALLOUTS_CHK?.IsChecked == true;
        RenderLatest(forceRebuild: false);
    }

    private void ApplyTransform()
    {
        if (WP_TURBINE_POPOUT_VIEWPORT is null || WP_TURBINE_POPOUT_SCALE is null || WP_TURBINE_POPOUT_TRANSLATE is null) return;
        double w = WP_TURBINE_POPOUT_VIEWPORT.ActualWidth > 1 ? WP_TURBINE_POPOUT_VIEWPORT.ActualWidth : 940.0;
        double h = WP_TURBINE_POPOUT_VIEWPORT.ActualHeight > 1 ? WP_TURBINE_POPOUT_VIEWPORT.ActualHeight : 370.0;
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
        WP_TURBINE_POPOUT_SCALE.ScaleX = _zoom;
        WP_TURBINE_POPOUT_SCALE.ScaleY = _zoom;
        WP_TURBINE_POPOUT_TRANSLATE.X = _tx;
        WP_TURBINE_POPOUT_TRANSLATE.Y = _ty;
        WP_TURBINE_POPOUT_ZOOM_TEXT.Text = $"{Math.Round(_zoom * 100):F0}%";
        WP_TURBINE_POPOUT_ZOOM_RESET.IsEnabled = _zoom > 1.001 || Math.Abs(_tx) >= 1 || Math.Abs(_ty) >= 1;
        WP_TURBINE_POPOUT_VIEWPORT.Cursor = _zoom > 1.001 ? (_isDragging ? Cursors.ScrollAll : Cursors.SizeAll) : Cursors.Arrow;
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
        => SetZoomAt(_zoom * 1.25, WP_TURBINE_POPOUT_VIEWPORT.ActualWidth * 0.5, WP_TURBINE_POPOUT_VIEWPORT.ActualHeight * 0.5);

    private void ZoomOut_Click(object sender, RoutedEventArgs e)
        => SetZoomAt(_zoom / 1.25, WP_TURBINE_POPOUT_VIEWPORT.ActualWidth * 0.5, WP_TURBINE_POPOUT_VIEWPORT.ActualHeight * 0.5);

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
        if (_kind == TurbinePopoutKind.PowerCurve) return;
        var pos = e.GetPosition(WP_TURBINE_POPOUT_VIEWPORT);
        SetZoomAt(_zoom * (e.Delta > 0 ? 1.15 : 1.0 / 1.15), pos.X, pos.Y);
        e.Handled = true;
    }

    private void Viewport_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_kind == TurbinePopoutKind.PowerCurve || _zoom <= 1.001) return;
        _isDragging = true;
        _dragStart = e.GetPosition(WP_TURBINE_POPOUT_VIEWPORT);
        _origTx = _tx;
        _origTy = _ty;
        WP_TURBINE_POPOUT_VIEWPORT.CaptureMouse();
    }

    private void Viewport_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDragging) return;
        var pos = e.GetPosition(WP_TURBINE_POPOUT_VIEWPORT);
        _tx = _origTx + (pos.X - _dragStart.X);
        _ty = _origTy + (pos.Y - _dragStart.Y);
        ApplyTransform();
    }

    private void Viewport_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging) return;
        _isDragging = false;
        WP_TURBINE_POPOUT_VIEWPORT.ReleaseMouseCapture();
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
        WP_TURBINE_POPOUT_FULLSCREEN_BTN.Content = "Exit Fullscreen (Esc)";
    }

    private void ExitFullscreen()
    {
        if (!_isFullscreen) return;
        WindowStyle = _savedWindowStyle;
        ResizeMode = _savedResizeMode;
        WindowState = _savedWindowState;
        _isFullscreen = false;
        WP_TURBINE_POPOUT_FULLSCREEN_BTN.Content = "Fullscreen (F11)";
    }
}
