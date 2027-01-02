using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Diagnostics;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.Audio;
using WindPark.UI.Controls;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class SensorDetailWindow : Window
{
    private static readonly SolidColorBrush BandNomFillBrush = ScadaThemePalette.Freeze(30, 34, 197, 94);
    private static readonly SolidColorBrush BandWarnFillBrush = ScadaThemePalette.Freeze(38, 245, 158, 11);
    private static readonly SolidColorBrush BandCritFillBrush = ScadaThemePalette.Freeze(44, 244, 63, 94);
    private static readonly SolidColorBrush GapFillBrush = ScadaThemePalette.Freeze(28, 56, 189, 248);
    private static readonly SolidColorBrush GapStrokeBrush = ScadaThemePalette.Freeze(115, 56, 189, 248);
    private static readonly SolidColorBrush GapTextBrush = ScadaThemePalette.Freeze(165, 56, 189, 248);
    private static readonly DoubleCollection Dash22 = ScadaThemePalette.FreezeDash(2, 2);
    private static readonly DoubleCollection Dash23 = ScadaThemePalette.FreezeDash(2, 3);
    private static readonly DoubleCollection Dash33 = ScadaThemePalette.FreezeDash(3, 3);
    private static readonly DoubleCollection Dash34 = ScadaThemePalette.FreezeDash(3, 4);
    private static readonly DoubleCollection Dash64 = ScadaThemePalette.FreezeDash(6, 4);

    private readonly ISimulationSessionHost _session;
    private readonly SensorDetailViewModel _viewModel;
    private readonly UiSnapshotCoalescer _snapshotCoalescer;
    private readonly MenuItem _viewTelemetryItem;
    private readonly MenuItem _viewMonitorsItem;
    private readonly MenuItem _viewAlertsItem;

    // Cached plot transform for responsive dual-metric hover tooltips
    private double _plotPadL = 54;
    private double _plotPadR = 92;
    private double _plotPadT = 14;
    private double _plotPadB = 22;
    private double _plotW;
    private double _plotH;
    private double _plotMinY;
    private double _plotMaxY;
    private Line? _hoverLineV;
    private Line? _hoverLineH;
    private Ellipse? _hoverDot;
    private Point? _lastHoverPos;
    private bool _tooltipFlippedLeft;

    public SensorDetailWindow(ISimulationSessionHost session, string sensorId, bool debugUiEnabled = false)
    {
        InitializeComponent();
        DialogSizeMemory.Attach(this, "SensorDetailWindow");

        _session = session;
        _viewModel = new SensorDetailViewModel(session, sensorId, debugUiEnabled);
        DataContext = _viewModel;

        _snapshotCoalescer = new UiSnapshotCoalescer(
            Dispatcher,
            snapshot =>
            {
                _viewModel.RefreshFromSnapshot(snapshot);
                RenderHistoryGraph();
            },
            perfMetric: WindParkPerfMetric.UiRefreshSensorDetailMs,
            trackOpenConsoleWindow: true);

        // View menu matching BessControlsWindow convention (radio dots + Ctrl+1..3)
        _viewTelemetryItem = ScadaWindowMenuBar.CreateActionItem("Telemetry", () => SelectTab(0), "ScadaIconChart", "Ctrl+1", ScadaMenuSelectionKind.RadioDot, isChecked: true);
        _viewMonitorsItem = ScadaWindowMenuBar.CreateActionItem("Monitors & Thresholds", () => SelectTab(1), "ScadaIconAlertsMgmt", "Ctrl+2", ScadaMenuSelectionKind.RadioDot, isChecked: false);
        _viewAlertsItem = ScadaWindowMenuBar.CreateActionItem("Alerts History", () => SelectTab(2), "ScadaIconHistory", "Ctrl+3", ScadaMenuSelectionKind.RadioDot, isChecked: false);
        WP_SENSDET_MENUBAR.AddViewItem(_viewTelemetryItem);
        WP_SENSDET_MENUBAR.AddViewItem(_viewMonitorsItem);
        WP_SENSDET_MENUBAR.AddViewItem(_viewAlertsItem);
        WP_SENSDET_MENUBAR.ReplayWalkthroughRequested = StartWalkthrough;

        PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers == ModifierKeys.Control)
            {
                switch (e.Key)
                {
                    case Key.D1: SelectTab(0); e.Handled = true; break;
                    case Key.D2: SelectTab(1); e.Handled = true; break;
                    case Key.D3: SelectTab(2); e.Handled = true; break;
                }
            }
        };

        Loaded += (_, _) => RenderHistoryGraph();
        ScadaThemeManager.ThemeChanged += OnThemeChanged;
        _session.SnapshotUpdated += OnSnapshotUpdated;
        _session.DebugUiEnabledChanged += OnDebugUiEnabledChanged;
        _session.WatchedSensorsChanged += OnWatchedSensorsChanged;
        _session.UserAlarmRulesChanged += OnUserAlarmRulesChanged;
        _session.SilencedSensorAlertsChanged += OnSilencedSensorAlertsChanged;
        _session.SensorSampleIntervalChanged += OnSensorHistoryChanged;
        _session.SensorHistoryReset += OnSensorHistoryReset;
        _session.ActiveLocaleChanged += OnActiveLocaleChanged;
        Closed += (_, _) =>
        {
            _isClosed = true;
            _snapshotCoalescer.Cancel();
            ScadaThemeManager.ThemeChanged -= OnThemeChanged;
            _session.SnapshotUpdated -= OnSnapshotUpdated;
            _session.DebugUiEnabledChanged -= OnDebugUiEnabledChanged;
            _session.WatchedSensorsChanged -= OnWatchedSensorsChanged;
            _session.UserAlarmRulesChanged -= OnUserAlarmRulesChanged;
            _session.SilencedSensorAlertsChanged -= OnSilencedSensorAlertsChanged;
            _session.SensorSampleIntervalChanged -= OnSensorHistoryChanged;
            _session.SensorHistoryReset -= OnSensorHistoryReset;
            _session.ActiveLocaleChanged -= OnActiveLocaleChanged;
            DataContext = null;
        };
    }

    private volatile bool _isClosed;

    private void OnActiveLocaleChanged(string _) =>
        UiDispatcher.Marshal(Dispatcher, () =>
        {
            _viewModel.RefreshOemAlarmMonitors();
            _viewModel.RefreshFromSnapshot(_session.CurrentSnapshot);
            RenderHistoryGraph();
        }, () => _isClosed);

    private void OnDebugUiEnabledChanged(bool enabled) =>
        UiDispatcher.Marshal(Dispatcher, () => _viewModel.SetDebugModeEnabled(enabled), () => _isClosed);

    public string SensorId => _viewModel.SensorId;
    public Action<AlarmEntityLinkRequest>? OpenAlarmEntityRequested { get; set; }

    private void StartWalkthrough()
    {
        var def = UiWalkthroughCatalog.FindBySurfaceId(UiWalkthroughCatalog.SensorDetailSurfaceId);
        if (def is not null)
        {
            UiWalkthroughCoordinator.StartImmediate(this, def, _session);
        }
    }

    public void SelectTab(int index)
    {
        if (index >= 0 && index < WP_SENSDET_TABS.Items.Count)
        {
            WP_SENSDET_TABS.SelectedIndex = index;
            SyncViewMenuRadioDots(index);
            UpdateLayout();
            if (index == 0) RenderHistoryGraph();
        }
    }

    private void SyncViewMenuRadioDots(int selectedIndex)
    {
        _viewTelemetryItem.IsChecked = selectedIndex == 0;
        _viewMonitorsItem.IsChecked = selectedIndex == 1;
        _viewAlertsItem.IsChecked = selectedIndex == 2;
    }

    private void SensorTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source == WP_SENSDET_TABS)
        {
            SyncViewMenuRadioDots(WP_SENSDET_TABS.SelectedIndex);
            if (WP_SENSDET_TABS.SelectedIndex == 0)
            {
                UiDispatcher.Post(Dispatcher, RenderHistoryGraph, () => _isClosed);
            }
        }
    }

    private void OnThemeChanged(UiThemeMode _) =>
        UiDispatcher.Marshal(Dispatcher, () =>
        {
            _viewModel.RefreshFromSnapshot(_session.CurrentSnapshot);
            RenderHistoryGraph();
        }, () => _isClosed);

    private void Tier2Breadcrumb_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_viewModel.Tier2HostEntityId)) return;
        OpenAlarmEntityRequested?.Invoke(new AlarmEntityLinkRequest(
            AlarmEntityLinkKind.ASSET,
            _viewModel.Tier2HostEntityId,
            _viewModel.Tier2HostEntityId));
    }

    private void Tier3Breadcrumb_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_viewModel.Tier3ControllerId)) return;
        OpenAlarmEntityRequested?.Invoke(new AlarmEntityLinkRequest(
            AlarmEntityLinkKind.CONTROLLER,
            _viewModel.Tier3ControllerId,
            _viewModel.Tier2HostEntityId));
    }

    private void SensorAlertCard_EntityLinkClicked(object sender, RoutedEventArgs e)
    {
        if (e is not AlarmEntityLinkRoutedEventArgs args) return;
        var req = args.Request;
        if (req.Kind == AlarmEntityLinkKind.WORK_ORDER && !string.IsNullOrWhiteSpace(req.EntityId))
        {
            var dialog = new WorkOrderDetailWindow(_session, req.EntityId) { Owner = this };
            dialog.ShowDialog();
            e.Handled = true;
            return;
        }

        if (req.Kind is AlarmEntityLinkKind.ASSET or AlarmEntityLinkKind.CONTROLLER && OpenAlarmEntityRequested is not null)
        {
            OpenAlarmEntityRequested.Invoke(req);
            e.Handled = true;
        }
    }

    private void OnWatchedSensorsChanged() =>
        UiDispatcher.Marshal(Dispatcher, () => _viewModel.RefreshWatchedState(), () => _isClosed);

    private void OnUserAlarmRulesChanged() =>
        UiDispatcher.Marshal(Dispatcher, () =>
        {
            _viewModel.RefreshUserAlarmRules();
            RenderHistoryGraph();
        }, () => _isClosed);

    private void OnSilencedSensorAlertsChanged() =>
        UiDispatcher.Marshal(Dispatcher, () =>
        {
            _viewModel.RefreshOemAlarmMonitors();
            RenderHistoryGraph();
        }, () => _isClosed);

    private void OnSensorHistoryChanged() =>
        UiDispatcher.Marshal(Dispatcher, () =>
        {
            _viewModel.RefreshFromSnapshot(_session.CurrentSnapshot);
            RenderHistoryGraph();
        }, () => _isClosed);

    private void OnSensorHistoryReset(string resetSensorId)
    {
        if (!string.Equals(resetSensorId, _viewModel.SensorId, StringComparison.OrdinalIgnoreCase)) return;
        UiDispatcher.Marshal(Dispatcher, () =>
        {
            _viewModel.RefreshFromSnapshot(_session.CurrentSnapshot);
            RenderHistoryGraph();
        }, () => _isClosed);
    }

    private void CadenceButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: int ticks })
        {
            _viewModel.SetSampleInterval(ticks);
            RenderHistoryGraph();
        }
    }

    private void OverlayToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) RenderHistoryGraph();
    }

    private void YAxisModeButton_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.FitDataYAxis = !_viewModel.FitDataYAxis;
        RenderHistoryGraph();
    }

    private void ToggleOemAlertSilenceButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string alarmCode } || string.IsNullOrWhiteSpace(alarmCode))
        {
            return;
        }

        var row = _viewModel.FindOemAlertRow(alarmCode);
        if (row is null) return;

        if (!row.IsSilenced)
        {
            var confirm = new ConfirmActionDialog(
                title: "CONFIRM OEM SENSOR ALERT SILENCE",
                targetLine: $"{row.AlarmCode} ({row.SeverityDisplay}) on {_viewModel.SensorName}  ->  SILENCED",
                impactSummary: $"Silence {row.AlarmCode} ({row.AlertName}, {row.ConditionDisplay}) on {_viewModel.SensorName}. Suppresses future SCADA alarm entries and automatic 1X slowdown for this alert.",
                isHighRisk: true)
            {
                Owner = this
            };
            if (confirm.ShowDialog() != true) return;
        }

        if (_viewModel.SetOemAlertSilenced(row.AlarmCode, !row.IsSilenced))
        {
            RenderHistoryGraph();
        }
    }

    private void AddCustomRuleButton_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.TryAddCustomRule())
        {
            RenderHistoryGraph();
        }
    }

    private void ToggleCustomRuleButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string ruleId })
        {
            _viewModel.ToggleCustomRuleEnabled(ruleId);
            RenderHistoryGraph();
        }
    }

    private void CopyCustomRuleToAllButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string ruleId }) return;
        var (source, targets) = _viewModel.PreviewCopyRule(ruleId);
        if (source is null) return;

        string opStr = source.ComparisonOp == SensorAlarmComparisonOp.GREATER_OR_EQUAL ? ">=" : "<=";
        int dec = _viewModel.ResolveValueDecimals();
        string subtitle = $"{source.AlarmCode} ({source.Severity} when {opStr} {source.ThresholdValue.ToString($"F{dec}", System.Globalization.CultureInfo.InvariantCulture)} {_viewModel.SensorUnitDisplay}) from {_viewModel.SensorId}";

        var preview = new CopyUserRulePreviewDialog(subtitle, targets) { Owner = this };
        if (preview.ShowDialog() == true)
        {
            _viewModel.ConfirmCopyRuleToAll(ruleId);
        }
    }

    private void DeleteCustomRuleButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string ruleId })
        {
            _viewModel.DeleteCustomRule(ruleId);
            RenderHistoryGraph();
        }
    }

    private void WatchSensorButton_Click(object sender, RoutedEventArgs e) => _viewModel.ToggleWatched();
    private void OnSnapshotUpdated(ScadaSnapshot snapshot) => _snapshotCoalescer.Post(snapshot);
    private void HistoryCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!WP_SENSDET_HIST_CANVAS.IsMouseOver)
        {
            _lastHoverPos = null;
        }
        RenderHistoryGraph();
    }

    private void RenderHistoryGraph()
    {
        var canvas = WP_SENSDET_HIST_CANVAS;
        canvas.Children.Clear();
        _hoverLineV = null;
        _hoverLineH = null;
        _hoverDot = null;
        WP_SENSDET_TOOLTIP.Visibility = Visibility.Collapsed;

        double w = canvas.ActualWidth;
        double h = canvas.ActualHeight;
        if (w < 180 || h < 80) return;

        var points = _viewModel.HistoryPoints;
        var sensor = _viewModel.CurrentSensor;
        var pal = ScadaThemeManager.CurrentPalette;
        var mono = new FontFamily("Consolas");

        _plotPadL = 56;
        _plotPadR = 92;
        _plotPadT = 14;
        _plotPadB = 22;
        _plotW = Math.Max(40, w - _plotPadL - _plotPadR);
        _plotH = Math.Max(40, h - _plotPadT - _plotPadB);

        bool isDiscrete = sensor?.ThresholdMode == SensorThresholdMode.DISCRETE_STATUS;
        int dec = _viewModel.ResolveValueDecimals();

        // Determine Y-axis bounds across valid points & visible threshold overlays
        double minY = double.MaxValue;
        double maxY = double.MinValue;
        for (int i = 0; i < points.Count; i++)
        {
            if (points[i].HasValue)
            {
                double v = points[i].Value;
                if (v < minY) minY = v;
                if (v > maxY) maxY = v;
            }
        }
        bool hasValid = minY <= maxY;
        if (!hasValid)
        {
            minY = 0;
            maxY = 100;
        }

        if (isDiscrete)
        {
            minY = -0.2;
            maxY = 1.2;
        }
        else if (sensor is not null)
        {
            if (!_viewModel.FitDataYAxis || !hasValid)
            {
                if (sensor.ThresholdMode == SensorThresholdMode.LOWER_BOUND)
                {
                    minY = Math.Min(minY, Math.Min(0.0, sensor.CriticalThreshold));
                    maxY = Math.Max(maxY, Math.Max(75.0, sensor.WarningThreshold));
                }
                else if (sensor.ThresholdMode == SensorThresholdMode.UPPER_BOUND)
                {
                    minY = Math.Min(minY, sensor.WarningThreshold);
                    maxY = Math.Max(maxY, sensor.CriticalThreshold);
                }
                else if (sensor.ThresholdMode == SensorThresholdMode.TWO_SIDED_BAND)
                {
                    minY = Math.Min(minY, sensor.CriticalLowThreshold);
                    maxY = Math.Max(maxY, sensor.CriticalThreshold);
                }

                if (_viewModel.ShowOemOverlays)
                {
                    foreach (var oem in SensorOemAlertCatalog.GetPredefinedAlertsForSensor(_viewModel.SensorId))
                    {
                        if (_session.IsOemSensorAlertSilenced(_viewModel.SensorId, oem.AlarmCode)) continue;
                        if (TryParseConditionNumeric(oem.ConditionDisplay, out double ov))
                        {
                            minY = Math.Min(minY, ov);
                            maxY = Math.Max(maxY, ov);
                        }
                    }
                }
                if (_viewModel.ShowUsrOverlays)
                {
                    foreach (var usr in _viewModel.UserAlarmRules)
                    {
                        if (!usr.Enabled) continue;
                        minY = Math.Min(minY, usr.RawRule.ThresholdValue);
                        maxY = Math.Max(maxY, usr.RawRule.ThresholdValue);
                    }
                }
            }

            double spanPad = Math.Max((maxY - minY) * 0.12, dec == 3 ? 0.015 : (dec == 0 ? 45.0 : 3.0));
            minY -= spanPad;
            maxY += spanPad;
        }

        _plotMinY = minY;
        _plotMaxY = maxY;

        double MapX(int idx) => points.Count <= 1
            ? _plotPadL + _plotW
            : _plotPadL + ((idx / (double)(points.Count - 1)) * _plotW);

        double MapY(double v)
        {
            double ratio = Math.Clamp((v - minY) / Math.Max(1e-6, maxY - minY), 0.0, 1.0);
            return _plotPadT + ((1.0 - ratio) * _plotH);
        }

        // 1. Shaded Factory Status Bands
        if (_viewModel.ShowFactoryBands && sensor is not null && !isDiscrete)
        {
            if (sensor.ThresholdMode == SensorThresholdMode.LOWER_BOUND)
            {
                DrawBand(canvas, _plotPadL, MapY(maxY), _plotW, MapY(sensor.WarningThreshold), BandNomFillBrush);
                DrawBand(canvas, _plotPadL, MapY(sensor.WarningThreshold), _plotW, MapY(sensor.CriticalThreshold), BandWarnFillBrush);
                DrawBand(canvas, _plotPadL, MapY(sensor.CriticalThreshold), _plotW, MapY(minY), BandCritFillBrush);
            }
            else if (sensor.ThresholdMode == SensorThresholdMode.UPPER_BOUND)
            {
                DrawBand(canvas, _plotPadL, MapY(maxY), _plotW, MapY(sensor.CriticalThreshold), BandCritFillBrush);
                DrawBand(canvas, _plotPadL, MapY(sensor.CriticalThreshold), _plotW, MapY(sensor.WarningThreshold), BandWarnFillBrush);
                DrawBand(canvas, _plotPadL, MapY(sensor.WarningThreshold), _plotW, MapY(minY), BandNomFillBrush);
            }
            else if (sensor.ThresholdMode == SensorThresholdMode.TWO_SIDED_BAND)
            {
                DrawBand(canvas, _plotPadL, MapY(maxY), _plotW, MapY(sensor.CriticalThreshold), BandCritFillBrush);
                DrawBand(canvas, _plotPadL, MapY(sensor.CriticalThreshold), _plotW, MapY(sensor.WarningThreshold), BandWarnFillBrush);
                DrawBand(canvas, _plotPadL, MapY(sensor.WarningThreshold), _plotW, MapY(sensor.WarningLowThreshold), BandNomFillBrush);
                DrawBand(canvas, _plotPadL, MapY(sensor.WarningLowThreshold), _plotW, MapY(sensor.CriticalLowThreshold), BandWarnFillBrush);
                DrawBand(canvas, _plotPadL, MapY(sensor.CriticalLowThreshold), _plotW, MapY(minY), BandCritFillBrush);
            }
        }

        // 2. Horizontal Gridlines + Left Y-Axis Numeric Ticks
        if (isDiscrete)
        {
            foreach (var (val, lbl) in new[] { (1.0, "OPEN"), (0.0, "CLOSED") })
            {
                double gy = MapY(val);
                AddGridTick(canvas, gy, lbl, pal.BorderGrid, pal.TextSecondary, mono);
            }
        }
        else
        {
            for (int g = 0; g <= 4; g++)
            {
                double v = minY + (((maxY - minY) * g) / 4.0);
                double gy = MapY(v);
                AddGridTick(canvas, gy, v.ToString($"F{dec}", System.Globalization.CultureInfo.InvariantCulture), pal.BorderGrid, pal.TextSecondary, mono);
            }
        }

        // 3. Collect right-edge markers & anti-overlap pill positions
        var markers = new List<(double Value, Brush Color, string Label, DoubleCollection Dash)>();
        if (_viewModel.ShowFactoryBands && sensor is not null && !isDiscrete)
        {
            if (sensor.ThresholdMode is SensorThresholdMode.LOWER_BOUND or SensorThresholdMode.UPPER_BOUND)
            {
                markers.Add((sensor.WarningThreshold, pal.AccentWarn, $"WARN {sensor.WarningThreshold.ToString($"F{dec}", System.Globalization.CultureInfo.InvariantCulture)}", Dash23));
                markers.Add((sensor.CriticalThreshold, pal.AccentCrit, $"CRIT {sensor.CriticalThreshold.ToString($"F{dec}", System.Globalization.CultureInfo.InvariantCulture)}", Dash23));
            }
            else if (sensor.ThresholdMode == SensorThresholdMode.TWO_SIDED_BAND)
            {
                markers.Add((sensor.WarningLowThreshold, pal.AccentWarn, $"WARN {sensor.WarningLowThreshold.ToString($"F{dec}", System.Globalization.CultureInfo.InvariantCulture)}", Dash23));
                markers.Add((sensor.CriticalLowThreshold, pal.AccentCrit, $"CRIT {sensor.CriticalLowThreshold.ToString($"F{dec}", System.Globalization.CultureInfo.InvariantCulture)}", Dash23));
                markers.Add((sensor.WarningThreshold, pal.AccentWarn, $"WARN {sensor.WarningThreshold.ToString($"F{dec}", System.Globalization.CultureInfo.InvariantCulture)}", Dash23));
                markers.Add((sensor.CriticalThreshold, pal.AccentCrit, $"CRIT {sensor.CriticalThreshold.ToString($"F{dec}", System.Globalization.CultureInfo.InvariantCulture)}", Dash23));
            }
        }
        if (_viewModel.ShowOemOverlays && !isDiscrete)
        {
            foreach (var oem in SensorOemAlertCatalog.GetPredefinedAlertsForSensor(_viewModel.SensorId))
            {
                if (_session.IsOemSensorAlertSilenced(_viewModel.SensorId, oem.AlarmCode)) continue;
                if (TryParseConditionNumeric(oem.ConditionDisplay, out double ov))
                {
                    Brush col = oem.Severity == Contracts.Common.AlarmSeverity.CRITICAL ? pal.AccentCrit : pal.AccentWarn;
                    markers.Add((ov, col, oem.AlarmCode, Dash64));
                }
            }
        }
        if (_viewModel.ShowUsrOverlays && !isDiscrete)
        {
            foreach (var usr in _viewModel.UserAlarmRules)
            {
                if (!usr.Enabled) continue;
                markers.Add((usr.RawRule.ThresholdValue, pal.AccentInfo, $"{usr.AlarmCode} {usr.RawRule.ThresholdValue.ToString($"F{dec}", System.Globalization.CultureInfo.InvariantCulture)}", Dash22));
            }
        }

        var visibleMarkers = markers
            .Where(m => m.Value >= minY && m.Value <= maxY)
            .Select(m => (m.Value, m.Color, m.Label, m.Dash, LineY: MapY(m.Value), PillY: MapY(m.Value)))
            .OrderBy(static m => m.PillY)
            .ToList();
        for (int i = 1; i < visibleMarkers.Count; i++)
        {
            var cur = visibleMarkers[i];
            var prev = visibleMarkers[i - 1];
            if (cur.PillY - prev.PillY < 16)
            {
                cur.PillY = Math.Min(_plotPadT + _plotH - 7, prev.PillY + 16);
                visibleMarkers[i] = cur;
            }
        }
        foreach (var m in visibleMarkers)
        {
            canvas.Children.Add(new Line
            {
                X1 = _plotPadL,
                Y1 = m.LineY,
                X2 = _plotPadL + _plotW,
                Y2 = m.LineY,
                Stroke = m.Color,
                StrokeThickness = 1.2,
                StrokeDashArray = m.Dash,
                IsHitTestVisible = false
            });
            var pill = new Border
            {
                Width = 82,
                Height = 14,
                Background = pal.BgCanvas,
                BorderBrush = m.Color,
                BorderThickness = new Thickness(1),
                IsHitTestVisible = false,
                Child = new TextBlock
                {
                    Text = m.Label,
                    FontFamily = mono,
                    FontSize = 9,
                    FontWeight = FontWeights.Bold,
                    Foreground = m.Color,
                    Margin = new Thickness(3, 0, 2, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                }
            };
            Canvas.SetLeft(pill, _plotPadL + _plotW + 4);
            Canvas.SetTop(pill, m.PillY - 7);
            canvas.Children.Add(pill);
        }

        // 4. Shaded NO DATA gap spans for NaN (COMMS_LOSS / TIMEOUT / HW FAULT / REBOOTING) samples
        int gapStart = -1;
        for (int i = 0; i < points.Count; i++)
        {
            bool isGap = !points[i].HasValue;
            if (isGap && gapStart == -1) gapStart = i;
            else if (!isGap && gapStart != -1)
            {
                DrawNoDataGap(canvas, gapStart, i - 1, points.Count, MapX, mono);
                gapStart = -1;
            }
        }
        if (gapStart != -1)
        {
            DrawNoDataGap(canvas, gapStart, points.Count - 1, points.Count, MapX, mono);
        }

        // 5. Split telemetry polyline across gaps
        Brush lineBrush = sensor is not null && sensor.ParentAssetLotoLocked && sensor.HealthLevel == ScadaSensorHealthLevel.ONLINE
            ? pal.AccentLoto
            : (sensor?.HealthLevel switch
            {
                ScadaSensorHealthLevel.COMMS_LOSS => pal.AccentInfo,
                ScadaSensorHealthLevel.WARNING => pal.AccentWarn,
                ScadaSensorHealthLevel.CRITICAL => pal.AccentCrit,
                _ => pal.AccentNominal
            });

        int segStart = -1;
        for (int i = 0; i < points.Count; i++)
        {
            bool isValid = points[i].HasValue;
            if (isValid && segStart == -1) segStart = i;
            else if (!isValid && segStart != -1)
            {
                DrawValidSegment(canvas, points, segStart, i - 1, isDiscrete, MapX, MapY, lineBrush, pal.BgWell, hollowEnd: true);
                segStart = -1;
            }
        }
        if (segStart != -1)
        {
            DrawValidSegment(canvas, points, segStart, points.Count - 1, isDiscrete, MapX, MapY, lineBrush, pal.BgWell, hollowEnd: false);
        }

        // 5b. Subtle empty/single-sample watermarks inside the plot well
        if (points.Count == 0)
        {
            var wm = new TextBlock
            {
                Text = "AWAITING FIRST SAMPLE (0/64)",
                FontFamily = mono,
                FontSize = 10.5,
                FontWeight = FontWeights.Bold,
                Foreground = pal.TextSecondary,
                Opacity = 0.65,
                IsHitTestVisible = false
            };
            wm.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(wm, _plotPadL + Math.Max(0, (_plotW - wm.DesiredSize.Width) * 0.5));
            Canvas.SetTop(wm, _plotPadT + Math.Max(0, (_plotH - wm.DesiredSize.Height) * 0.5));
            canvas.Children.Add(wm);
        }
        else if (points.Count == 1 && points[0].HasValue)
        {
            var wm = new TextBlock
            {
                Text = "1/64 SAMPLE RECORDED (AT NOW)",
                FontFamily = mono,
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Foreground = pal.TextSecondary,
                Opacity = 0.65,
                IsHitTestVisible = false
            };
            wm.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(wm, _plotPadL + Math.Max(6, ((_plotW - 28) - wm.DesiredSize.Width) * 0.5));
            Canvas.SetTop(wm, _plotPadT + Math.Max(0, (_plotH - wm.DesiredSize.Height) * 0.5));
            canvas.Children.Add(wm);
        }

        // 6. X-axis labels
        string spanLabel = FormatElapsedSpanLabel(points.Count, _viewModel.ActiveSampleIntervalTicks);
        AddAxisText(canvas, _plotPadL, h - 16, spanLabel, pal.TextSecondary, mono);
        AddAxisText(canvas, _plotPadL + _plotW - 22, h - 16, "Now", pal.TextSecondary, mono);
        AddAxisText(canvas, _plotPadL + (_plotW * 0.5) - 56, h - 16, $"{points.Count}/64 points ({SensorDetailViewModel.FormatIntervalLabel(_viewModel.ActiveSampleIntervalTicks)})", pal.TextSecondary, mono);

        // 7. Dual-metric hover crosshair layer
        _hoverLineV = new Line { Y1 = _plotPadT, Y2 = _plotPadT + _plotH, Stroke = pal.TextSecondary, StrokeThickness = 1, StrokeDashArray = Dash22, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        _hoverLineH = new Line { X1 = _plotPadL, X2 = _plotPadL + _plotW, Stroke = pal.AccentInfo, StrokeThickness = 1, StrokeDashArray = Dash33, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        _hoverDot = new Ellipse { Width = 7, Height = 7, Fill = pal.TextPrimary, Stroke = lineBrush, StrokeThickness = 1.5, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        canvas.Children.Add(_hoverLineV);
        canvas.Children.Add(_hoverLineH);
        canvas.Children.Add(_hoverDot);

        if (_lastHoverPos is { } savedPos)
        {
            UpdateHistoryHoverAt(savedPos);
        }
    }

    private static string FormatElapsedSpanLabel(int pointCount, int intervalTicks)
    {
        if (pointCount <= 0) return "Waiting";
        if (pointCount == 1) return "Start";
        if (pointCount >= SensorHistoryStore.MaxSamplesPerSensor)
        {
            return SensorDetailViewModel.FormatIntervalSpan(intervalTicks);
        }

        int totalMinutes = (pointCount - 1) * intervalTicks;
        if (totalMinutes < 60) return $"-{totalMinutes}m";
        double hours = totalMinutes / 60.0;
        if (hours < 24.0) return $"-{hours:F1} hr";
        return $"-{hours / 24.0:F1} d";
    }

    private void DrawNoDataGap(Canvas canvas, int sIdx, int eIdx, int totalCount, Func<int, double> mapX, FontFamily mono)
    {
        double step = _plotW / Math.Max(1, totalCount - 1);
        double x1 = sIdx == 0 ? _plotPadL : mapX(sIdx) - (step * 0.35);
        double x2 = eIdx == totalCount - 1 ? _plotPadL + _plotW : mapX(eIdx) + (step * 0.35);
        double gw = Math.Max(3, x2 - x1);

        var rect = new Rectangle
        {
            Width = gw,
            Height = _plotH,
            Fill = GapFillBrush,
            Stroke = GapStrokeBrush,
            StrokeThickness = 0.8,
            StrokeDashArray = Dash23,
            IsHitTestVisible = false
        };
        Canvas.SetLeft(rect, x1);
        Canvas.SetTop(rect, _plotPadT);
        canvas.Children.Add(rect);

        if (gw >= 48)
        {
            var tb = new TextBlock
            {
                Text = "NO DATA",
                FontFamily = mono,
                FontSize = 9.5,
                FontWeight = FontWeights.Bold,
                Foreground = GapTextBrush,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(tb, x1 + (gw * 0.5) - 22);
            Canvas.SetTop(tb, _plotPadT + (_plotH * 0.5) - 6);
            canvas.Children.Add(tb);
        }
    }

    private static void DrawValidSegment(
        Canvas canvas,
        IReadOnlyList<SensorHistoryPoint> points,
        int sIdx,
        int eIdx,
        bool isDiscrete,
        Func<int, double> mapX,
        Func<double, double> mapY,
        Brush stroke,
        Brush bgWell,
        bool hollowEnd)
    {
        if (eIdx > sIdx)
        {
            var poly = new Polyline
            {
                Stroke = stroke,
                StrokeThickness = 2.0,
                StrokeLineJoin = PenLineJoin.Round,
                IsHitTestVisible = false
            };
            for (int i = sIdx; i <= eIdx; i++)
            {
                double x = mapX(i);
                double y = mapY(points[i].Value);
                if (isDiscrete && i > sIdx)
                {
                    poly.Points.Add(new Point(x, mapY(points[i - 1].Value)));
                }
                poly.Points.Add(new Point(x, y));
            }
            canvas.Children.Add(poly);
        }

        double ex = mapX(eIdx);
        double ey = mapY(points[eIdx].Value);
        var dot = new Ellipse
        {
            Width = hollowEnd ? 6.5 : 8,
            Height = hollowEnd ? 6.5 : 8,
            Fill = hollowEnd ? bgWell : stroke,
            Stroke = hollowEnd ? stroke : bgWell,
            StrokeThickness = 1.6,
            IsHitTestVisible = false
        };
        Canvas.SetLeft(dot, ex - (dot.Width * 0.5));
        Canvas.SetTop(dot, ey - (dot.Height * 0.5));
        canvas.Children.Add(dot);
    }

    private void HistoryCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        UpdateHistoryHoverAt(e.GetPosition(WP_SENSDET_HIST_CANVAS));
    }

    public void UpdateHistoryHoverAt(Point pos)
    {
        if (_hoverLineV is null || _hoverLineH is null || _hoverDot is null) return;

        if (pos.X < _plotPadL || pos.X > _plotPadL + _plotW || pos.Y < _plotPadT || pos.Y > _plotPadT + _plotH)
        {
            ClearHistoryHover();
            return;
        }

        _lastHoverPos = pos;
        var points = _viewModel.HistoryPoints;
        var pal = ScadaThemeManager.CurrentPalette;

        _hoverLineH.Y1 = pos.Y;
        _hoverLineH.Y2 = pos.Y;
        _hoverLineH.Visibility = Visibility.Visible;

        double ratio = 1.0 - Math.Clamp((pos.Y - _plotPadT) / Math.Max(1.0, _plotH), 0.0, 1.0);
        double cursorVal = _plotMinY + (ratio * (_plotMaxY - _plotMinY));

        if (points.Count == 0)
        {
            _hoverLineV.Visibility = Visibility.Collapsed;
            _hoverDot.Visibility = Visibility.Collapsed;
            WP_SENSDET_TOOLTIP_SAMPLE.Foreground = pal.TextSecondary;
            WP_SENSDET_TOOLTIP_SAMPLE.Text = "Sample: No samples recorded";
        }
        else if (points.Count == 1)
        {
            double cx = _plotPadL + _plotW;
            if (Math.Abs(pos.X - cx) <= 28.0)
            {
                _hoverLineV.X1 = cx;
                _hoverLineV.X2 = cx;
                _hoverLineV.Visibility = Visibility.Visible;

                var pt = points[0];
                WP_SENSDET_TOOLTIP_SAMPLE.Foreground = pal.TextPrimary;
                if (pt.HasValue)
                {
                    double cy = _plotPadT + ((1.0 - Math.Clamp((pt.Value - _plotMinY) / Math.Max(1e-6, _plotMaxY - _plotMinY), 0.0, 1.0)) * _plotH);
                    Canvas.SetLeft(_hoverDot, cx - 3.5);
                    Canvas.SetTop(_hoverDot, cy - 3.5);
                    _hoverDot.Visibility = Visibility.Visible;
                    WP_SENSDET_TOOLTIP_SAMPLE.Text = $"Sample (Now): {_viewModel.FormatNumericValue(pt.Value)}";
                }
                else
                {
                    _hoverDot.Visibility = Visibility.Collapsed;
                    WP_SENSDET_TOOLTIP_SAMPLE.Text = "Sample (Now): UNKN (No Data)";
                }
            }
            else
            {
                _hoverLineV.Visibility = Visibility.Collapsed;
                _hoverDot.Visibility = Visibility.Collapsed;
                WP_SENSDET_TOOLTIP_SAMPLE.Foreground = pal.TextSecondary;
                WP_SENSDET_TOOLTIP_SAMPLE.Text = "Sample: -- (1/64 at Now)";
            }
        }
        else
        {
            int idx = (int)Math.Round(((pos.X - _plotPadL) / _plotW) * (points.Count - 1));
            idx = Math.Clamp(idx, 0, points.Count - 1);
            double cx = _plotPadL + ((idx / (double)(points.Count - 1)) * _plotW);

            _hoverLineV.X1 = cx;
            _hoverLineV.X2 = cx;
            _hoverLineV.Visibility = Visibility.Visible;

            var pt = points[idx];
            int minsAgo = (points.Count - 1 - idx) * _viewModel.ActiveSampleIntervalTicks;
            string timeTag = minsAgo == 0 ? "Now" : $"-{minsAgo}m";

            WP_SENSDET_TOOLTIP_SAMPLE.Foreground = pal.TextPrimary;
            if (pt.HasValue)
            {
                double cy = _plotPadT + ((1.0 - Math.Clamp((pt.Value - _plotMinY) / Math.Max(1e-6, _plotMaxY - _plotMinY), 0.0, 1.0)) * _plotH);
                Canvas.SetLeft(_hoverDot, cx - 3.5);
                Canvas.SetTop(_hoverDot, cy - 3.5);
                _hoverDot.Visibility = Visibility.Visible;
                WP_SENSDET_TOOLTIP_SAMPLE.Text = $"Sample ({timeTag}): {_viewModel.FormatNumericValue(pt.Value)}";
            }
            else
            {
                _hoverDot.Visibility = Visibility.Collapsed;
                WP_SENSDET_TOOLTIP_SAMPLE.Text = $"Sample ({timeTag}): UNKN (No Data)";
            }
        }

        WP_SENSDET_TOOLTIP_CURSOR.Text = _viewModel.IsDiscreteSensor
            ? $"Cursor (Y): {(cursorVal >= 0.5 ? "OPEN (1)" : "CLOSED (0)")}"
            : $"Cursor (Y): {_viewModel.FormatNumericValue(cursorVal)}";

        WP_SENSDET_TOOLTIP.Visibility = Visibility.Visible;
        WP_SENSDET_TOOLTIP.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double tipW = Math.Max(140, WP_SENSDET_TOOLTIP.DesiredSize.Width);
        double tipH = Math.Max(26, WP_SENSDET_TOOLTIP.DesiredSize.Height);
        double canvasW = WP_SENSDET_HIST_CANVAS.ActualWidth;
        double canvasH = WP_SENSDET_HIST_CANVAS.ActualHeight;

        if (!_tooltipFlippedLeft && pos.X + 14 + tipW > canvasW - 8)
        {
            _tooltipFlippedLeft = true;
        }
        else if (_tooltipFlippedLeft && pos.X + 14 + tipW < canvasW - 32)
        {
            _tooltipFlippedLeft = false;
        }

        double tipLeft = _tooltipFlippedLeft ? pos.X - tipW - 14 : pos.X + 14;
        tipLeft = Math.Clamp(tipLeft, 8, Math.Max(8, canvasW - tipW - 8));

        double tipTop = (pos.Y - tipH - 10 >= 6) ? pos.Y - tipH - 10 : pos.Y + 12;
        tipTop = Math.Clamp(tipTop, 6, Math.Max(6, canvasH - tipH - 6));

        Canvas.SetLeft(WP_SENSDET_TOOLTIP, tipLeft);
        Canvas.SetTop(WP_SENSDET_TOOLTIP, tipTop);
    }

    private void HistoryCanvas_MouseLeave(object sender, MouseEventArgs e)
    {
        ClearHistoryHover();
    }

    private void ClearHistoryHover()
    {
        _lastHoverPos = null;
        _tooltipFlippedLeft = false;
        if (_hoverLineV is not null) _hoverLineV.Visibility = Visibility.Collapsed;
        if (_hoverLineH is not null) _hoverLineH.Visibility = Visibility.Collapsed;
        if (_hoverDot is not null) _hoverDot.Visibility = Visibility.Collapsed;
        WP_SENSDET_TOOLTIP.Visibility = Visibility.Collapsed;
    }

    private void AddGridTick(Canvas canvas, double gy, string label, Brush gridBrush, Brush textBrush, FontFamily mono)
    {
        canvas.Children.Add(new Line
        {
            X1 = _plotPadL,
            Y1 = gy,
            X2 = _plotPadL + _plotW,
            Y2 = gy,
            Stroke = gridBrush,
            StrokeThickness = 1,
            StrokeDashArray = Dash34,
            IsHitTestVisible = false
        });
        var tb = new TextBlock
        {
            Text = label,
            FontFamily = mono,
            FontSize = 9.5,
            Foreground = textBrush,
            TextAlignment = TextAlignment.Right,
            Width = _plotPadL - 8,
            IsHitTestVisible = false
        };
        Canvas.SetLeft(tb, 2);
        Canvas.SetTop(tb, gy - 6);
        canvas.Children.Add(tb);
    }

    private static void AddAxisText(Canvas canvas, double x, double y, string text, Brush brush, FontFamily mono)
    {
        var tb = new TextBlock { Text = text, FontFamily = mono, FontSize = 9.5, Foreground = brush, IsHitTestVisible = false };
        Canvas.SetLeft(tb, x);
        Canvas.SetTop(tb, y);
        canvas.Children.Add(tb);
    }

    private static void DrawBand(Canvas canvas, double x, double yTop, double width, double yBottom, Brush fillBrush)
    {
        double top = Math.Min(yTop, yBottom);
        double height = Math.Abs(yBottom - yTop);
        if (height <= 0.5) return;

        var rect = new Rectangle { Width = width, Height = height, Fill = fillBrush, IsHitTestVisible = false };
        Canvas.SetLeft(rect, x);
        Canvas.SetTop(rect, top);
        canvas.Children.Add(rect);
    }

    private static bool TryParseConditionNumeric(string conditionDisplay, out double value)
    {
        value = 0.0;
        if (string.IsNullOrWhiteSpace(conditionDisplay)) return false;
        int i = 0;
        while (i < conditionDisplay.Length && !char.IsDigit(conditionDisplay[i]) && conditionDisplay[i] != '-') i++;
        if (i >= conditionDisplay.Length) return false;
        int start = i;
        while (i < conditionDisplay.Length && (char.IsDigit(conditionDisplay[i]) || conditionDisplay[i] == '.' || conditionDisplay[i] == '-')) i++;
        return double.TryParse(conditionDisplay[start..i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value);
    }

    private void RebootSensorButton_Click(object sender, RoutedEventArgs e)
    {
        var cmd = _viewModel.BuildRebootCommand();
        if (cmd is null) return;
        var res = _session.SubmitCommand(cmd);
        if (res.IsValid)
        {
            _viewModel.MarkRebootOrdered();
        }
    }

    private void ResetHistoryButton_Click(object sender, RoutedEventArgs e)
    {
        var confirm = new ConfirmActionDialog(
            title: "CONFIRM TELEMETRY HISTORY RESET",
            targetLine: $"{_viewModel.SensorName} ({_viewModel.SensorId})  ->  CLEAR BUFFER",
            impactSummary: "Clears the 64-point telemetry ring buffer and resets Min, Avg, Max, Std Dev, and Trend statistics to start fresh from the next live reading.",
            isHighRisk: false)
        {
            Owner = this
        };
        if (confirm.ShowDialog() == true)
        {
            _viewModel.ResetHistory();
            RenderHistoryGraph();
        }
    }

    private void InspectSensorButton_Click(object sender, RoutedEventArgs e) => LaunchSensorDispatch(_viewModel.BuildInspectDispatchRequest());
    private void TestSensorButton_Click(object sender, RoutedEventArgs e) => LaunchSensorDispatch(_viewModel.BuildTestDispatchRequest());
    private void ServiceSensorButton_Click(object sender, RoutedEventArgs e) => LaunchSensorDispatch(_viewModel.BuildServiceDispatchRequest());

    private void LaunchSensorDispatch(DispatchPrepopulateRequest? req)
    {
        if (req is null) return;
        var dialog = new DispatchOrderWindow(_session, req) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.BuiltCommand is not null)
        {
            _session.SubmitCommand(dialog.BuiltCommand);
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
