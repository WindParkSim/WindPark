using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using WindPark.Adapters.Session;
using WindPark.Contracts.Diagnostics;
using WindPark.Contracts.Runtime;
using WindPark.UI.Audio;
using WindPark.UI.Controls;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class SensorDetailWindow : Window
{
    private readonly ISimulationSessionHost _session;
    private readonly SensorDetailViewModel _viewModel;
    private readonly UiSnapshotCoalescer _snapshotCoalescer;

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

        var tabsMenu = new MenuItem { Header = "_Tabs" };
        tabsMenu.Items.Add(ScadaWindowMenuBar.CreateActionItem("Telemetry & Service", () => SelectTab(0), "ScadaIconChart"));
        tabsMenu.Items.Add(ScadaWindowMenuBar.CreateActionItem("Monitors & Thresholds", () => SelectTab(1), "ScadaIconAlertsMgmt"));
        tabsMenu.Items.Add(ScadaWindowMenuBar.CreateActionItem("Alerts History", () => SelectTab(2), "ScadaIconHistory"));
        WP_SENSDET_MENUBAR.AddMiddleMenu(tabsMenu);

        Loaded += (_, _) => RenderHistoryGraph();
        ScadaThemeManager.ThemeChanged += OnThemeChanged;
        _session.SnapshotUpdated += OnSnapshotUpdated;
        _session.WatchedSensorsChanged += OnWatchedSensorsChanged;
        _session.UserAlarmRulesChanged += OnUserAlarmRulesChanged;
        _session.SilencedSensorAlertsChanged += OnSilencedSensorAlertsChanged;
        Closed += (_, _) =>
        {
            _snapshotCoalescer.Cancel();
            ScadaThemeManager.ThemeChanged -= OnThemeChanged;
            _session.SnapshotUpdated -= OnSnapshotUpdated;
            _session.WatchedSensorsChanged -= OnWatchedSensorsChanged;
            _session.UserAlarmRulesChanged -= OnUserAlarmRulesChanged;
            _session.SilencedSensorAlertsChanged -= OnSilencedSensorAlertsChanged;
        };
    }

    public void SelectTab(int index)
    {
        if (index >= 0 && index < WP_SENSDET_TABS.Items.Count)
        {
            WP_SENSDET_TABS.SelectedIndex = index;
            UpdateLayout();
            if (index == 0) RenderHistoryGraph();
        }
    }

    private void SensorTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source == WP_SENSDET_TABS && WP_SENSDET_TABS.SelectedIndex == 0)
        {
            Dispatcher.BeginInvoke(RenderHistoryGraph);
        }
    }

    private void OnThemeChanged(UiThemeMode _)
    {
        if (Dispatcher.CheckAccess())
        {
            _viewModel.RefreshFromSnapshot(_session.CurrentSnapshot);
            RenderHistoryGraph();
        }
        else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
        {
            Dispatcher.BeginInvoke(() =>
            {
                _viewModel.RefreshFromSnapshot(_session.CurrentSnapshot);
                RenderHistoryGraph();
            });
        }
    }

    public string? LastActionStatus { get; private set; }
    public Action<AlarmEntityLinkRequest>? OpenAlarmEntityRequested { get; set; }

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

        if (req.Kind == AlarmEntityLinkKind.ASSET && OpenAlarmEntityRequested is not null)
        {
            OpenAlarmEntityRequested.Invoke(req);
            e.Handled = true;
        }
    }

    private void OnWatchedSensorsChanged()
    {
        Dispatcher.BeginInvoke(() => _viewModel.RefreshWatchedState());
    }

    private void OnUserAlarmRulesChanged()
    {
        Dispatcher.BeginInvoke(() => _viewModel.RefreshUserAlarmRules());
    }

    private void OnSilencedSensorAlertsChanged()
    {
        Dispatcher.BeginInvoke(() => _viewModel.RefreshOemAlarmMonitors());
    }

    private void ToggleOemAlertSilenceButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string alarmCode } || string.IsNullOrWhiteSpace(alarmCode))
        {
            return;
        }

        var row = _viewModel.FindOemAlertRow(alarmCode);
        if (row is null)
        {
            return;
        }

        if (!row.IsSilenced)
        {
            var confirm = new ConfirmActionDialog(
                title: "CONFIRM OEM SENSOR ALERT SILENCE",
                targetLine: $"{row.AlarmCode} ({row.SeverityDisplay}) on {_viewModel.SensorName}  ->  SILENCED",
                impactSummary: $"Silence {row.AlarmCode} ({row.ConditionDisplay}) on {_viewModel.SensorName}. Suppress future SCADA alarm entries and automatic 1X slowdown for this alert. Underlying equipment faults remain active.",
                isHighRisk: true)
            {
                Owner = this
            };

            if (confirm.ShowDialog() != true)
            {
                return;
            }
        }

        if (_viewModel.SetOemAlertSilenced(row.AlarmCode, !row.IsSilenced, out string msg))
        {
            LastActionStatus = msg;
        }
    }

    private void AddCustomRuleButton_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.TryAddCustomRule(out string msg))
        {
            LastActionStatus = msg;
        }
    }

    private void ToggleCustomRuleButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string ruleId })
        {
            _viewModel.ToggleCustomRuleEnabled(ruleId);
        }
    }

    private void CopyCustomRuleToAllButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string ruleId })
        {
            _viewModel.CopyCustomRuleToAllSimilar(ruleId, out string msg);
            LastActionStatus = msg;
        }
    }

    private void DeleteCustomRuleButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string ruleId })
        {
            _viewModel.DeleteCustomRule(ruleId);
        }
    }

    private void WatchSensorButton_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.ToggleWatched();
        LastActionStatus = _viewModel.IsWatched
            ? $"Marked sensor {_viewModel.SensorId} as Watched."
            : $"Removed sensor {_viewModel.SensorId} from Watched sensors.";
    }

    private void OnSnapshotUpdated(ScadaSnapshot snapshot) => _snapshotCoalescer.Post(snapshot);

    private void HistoryCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        RenderHistoryGraph();
    }

    private void RenderHistoryGraph()
    {
        var canvas = WP_SENSDET_HIST_CANVAS;
        canvas.Children.Clear();

        double w = canvas.ActualWidth;
        double h = canvas.ActualHeight;
        if (w < 40 || h < 30) return;

        var points = _viewModel.HistoryPoints;
        var sensor = _viewModel.CurrentSensor;

        double padL = 8;
        double padR = 8;
        double padT = 10;
        double padB = 10;
        double plotW = Math.Max(10, w - padL - padR);
        double plotH = Math.Max(10, h - padT - padB);

        if (points.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = "Waiting for initial telemetry samples...",
                Foreground = new SolidColorBrush(Color.FromRgb(138, 155, 173)),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11
            };
            Canvas.SetLeft(empty, 16);
            Canvas.SetTop(empty, (h / 2) - 8);
            canvas.Children.Add(empty);
            return;
        }

        double dataMin = points.Min(static p => (double)p.Value);
        double dataMax = points.Max(static p => (double)p.Value);

        double minY = Math.Min(0.0, dataMin);
        double maxY = Math.Max(dataMax, 1.0);
        if (sensor is not null && sensor.CriticalThreshold > 0.0)
        {
            maxY = Math.Max(maxY, sensor.CriticalThreshold * 1.15);
            if (sensor.ThresholdIsLowerBound)
            {
                maxY = Math.Max(maxY, 100.0);
            }
        }
        if (Math.Abs(maxY - minY) < 0.5)
        {
            maxY = minY + 10.0;
        }

        double MapY(double v)
        {
            double ratio = Math.Clamp((v - minY) / (maxY - minY), 0.0, 1.0);
            return padT + ((1.0 - ratio) * plotH);
        }

        // Draw muted threshold bands if sensor defines thresholds.
        if (sensor is not null && sensor.CriticalThreshold > 0.0 && sensor.WarningThreshold > 0.0)
        {
            if (sensor.ThresholdIsLowerBound)
            {
                DrawBand(canvas, padL, MapY(maxY), plotW, MapY(sensor.WarningThreshold), Color.FromArgb(32, 34, 197, 94));
                DrawBand(canvas, padL, MapY(sensor.WarningThreshold), plotW, MapY(sensor.CriticalThreshold), Color.FromArgb(34, 250, 204, 21));
                DrawBand(canvas, padL, MapY(sensor.CriticalThreshold), plotW, MapY(minY), Color.FromArgb(38, 244, 63, 94));
            }
            else
            {
                DrawBand(canvas, padL, MapY(maxY), plotW, MapY(sensor.CriticalThreshold), Color.FromArgb(38, 244, 63, 94));
                DrawBand(canvas, padL, MapY(sensor.CriticalThreshold), plotW, MapY(sensor.WarningThreshold), Color.FromArgb(34, 250, 204, 21));
                DrawBand(canvas, padL, MapY(sensor.WarningThreshold), plotW, MapY(minY), Color.FromArgb(28, 34, 197, 94));
            }
        }

        var pal = ScadaThemeManager.CurrentPalette;
        // Subtle horizontal reference gridlines (25%, 50%, 75%)
        var gridBrush = pal.BorderGrid;
        for (int g = 1; g <= 3; g++)
        {
            double gy = padT + (plotH * (g / 4.0));
            canvas.Children.Add(new Line
            {
                X1 = padL,
                Y1 = gy,
                X2 = padL + plotW,
                Y2 = gy,
                Stroke = gridBrush,
                StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection { 3, 4 }
            });
        }

        // Sparkline polyline
        var poly = new Polyline
        {
            Stroke = pal.AccentNominal,
            StrokeThickness = 2.0,
            StrokeLineJoin = PenLineJoin.Round
        };

        int count = points.Count;
        for (int i = 0; i < count; i++)
        {
            double x = count == 1
                ? padL + (plotW * 0.5)
                : padL + ((i / (double)(count - 1)) * plotW);
            double y = MapY(points[i].Value);
            poly.Points.Add(new Point(x, y));
        }

        canvas.Children.Add(poly);

        // Highlight latest point
        if (poly.Points.Count > 0)
        {
            var last = poly.Points[^1];
            var dot = new Ellipse
            {
                Width = 7,
                Height = 7,
                Fill = pal.AccentInfo,
                Stroke = pal.BgWell,
                StrokeThickness = 1.5
            };
            Canvas.SetLeft(dot, last.X - 3.5);
            Canvas.SetTop(dot, last.Y - 3.5);
            canvas.Children.Add(dot);
        }
    }

    private static void DrawBand(Canvas canvas, double x, double yTop, double width, double yBottom, Color color)
    {
        double top = Math.Min(yTop, yBottom);
        double height = Math.Abs(yBottom - yTop);
        if (height <= 0.5) return;

        var rect = new Rectangle
        {
            Width = width,
            Height = height,
            Fill = new SolidColorBrush(color)
        };
        Canvas.SetLeft(rect, x);
        Canvas.SetTop(rect, top);
        canvas.Children.Add(rect);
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
        LastActionStatus = res.IsValid
            ? $"Remote reboot command dispatched to sensor {_viewModel.SensorId}."
            : $"Sensor reboot rejected: {res.RejectionReason}";
    }

    private void InspectSensorButton_Click(object sender, RoutedEventArgs e)
    {
        var req = _viewModel.BuildInspectDispatchRequest();
        if (req is null) return;

        var dialog = new DispatchOrderWindow(_session, req) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.BuiltCommand is not null)
        {
            var res = _session.SubmitCommand(dialog.BuiltCommand);
            LastActionStatus = res.IsValid
                ? $"Dispatched sensor inspection/replacement for {_viewModel.SensorId}."
                : $"Sensor dispatch rejected: {res.RejectionReason}";
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
