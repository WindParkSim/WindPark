using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using WindPark.Adapters.Session;
using WindPark.Contracts.Diagnostics;
using WindPark.Contracts.Runtime;
using WindPark.UI.Audio;
using WindPark.UI.Controls;
using WindPark.UI.Helpers;
using WindPark.UI.Rendering;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class TurbineDetailWindow : Window
{
    private sealed class ViewportPanZoomState
    {
        public double Scale { get; set; } = 1.0;
        public double Tx { get; set; }
        public double Ty { get; set; }
        public bool IsDragging { get; set; }
        public bool DragMoved { get; set; }
        public Point StartPoint { get; set; }
        public double OrigTx { get; set; }
        public double OrigTy { get; set; }
    }

    private readonly ISimulationSessionHost _session;
    private readonly TurbineDetailViewModel _viewModel;
    private readonly UiSnapshotCoalescer _snapshotCoalescer;
    private readonly MenuItem[] _viewTabItems;
    private readonly TurbineMimicRenderer _mimicRenderer = new();
    private readonly TurbineSwitchingRenderer _switchingRenderer = new();
    private readonly ViewportPanZoomState _mimicZoom = new();
    private readonly ViewportPanZoomState _switchingZoom = new();
    private bool _showMimicCallouts = true;

    public TurbineDetailWindow(ISimulationSessionHost session, string turbineId)
    {
        InitializeComponent();
        DialogSizeMemory.Attach(this, "TurbineDetailWindow");
        _session = session;
        _viewModel = new TurbineDetailViewModel(session, turbineId);
        _viewModel.ConfirmUnitEmergencyStop = ConfirmUnitEmergency;
        _viewModel.ConfirmRemoveLoto = ConfirmLotoRemoval;
        _viewModel.ConfirmYawUntwistOffline = ConfirmYawUntwistOffline;
        _viewModel.OpenDispatchDialogRequested = OpenPrepopulatedDispatch;
        _viewModel.OpenFilteredSensorsRequested = req => OpenFilteredSensorsRequested?.Invoke(req);
        _viewModel.OpenSensorDetailRequested = OpenSensorDetail;
        _viewModel.OpenWorkOrderDetailRequested = OpenWorkOrderDetail;
        _viewModel.OpenFleetAutomationRequested = () => OpenFleetAutomationRequested?.Invoke();
        _viewModel.ActiveTurbineChanged = id =>
        {
            ResetViewport(_mimicZoom, WP_TDET_MIMIC_VIEWPORT, WP_TDET_MIMIC_SCALE, WP_TDET_MIMIC_TRANSLATE, WP_TDET_MIMIC_ZOOM_TEXT, WP_TDET_MIMIC_ZOOM_RESET);
            ResetViewport(_switchingZoom, WP_TDET_SWITCHING_VIEWPORT, WP_TDET_SW_SCALE, WP_TDET_SW_TRANSLATE, WP_TDET_SW_ZOOM_TEXT, WP_TDET_SW_ZOOM_RESET);
            ActiveTurbineChanged?.Invoke(id);
        };
        _viewModel.MimicModelUpdated += OnMimicModelUpdated;
        DataContext = _viewModel;

        // Wire standardized ScadaWindowMenuBar (_File, _View, _Settings)
        WP_TDET_MENUBAR.AddFileItem(ScadaWindowMenuBar.CreateActionItem("Rename Turbine...", BeginRenameAndFocus, "ScadaIconSettings", "F2"));
        WP_TDET_MENUBAR.AddFileItem(ScadaWindowMenuBar.CreateActionItem("Copy Unit ID & Telemetry Summary", CopyUnitTelemetrySummary, "ScadaIconLog", "Ctrl+Shift+C"));
        WP_TDET_MENUBAR.AddFileItem(new Separator());
        WP_TDET_MENUBAR.AddFileItem(ScadaWindowMenuBar.CreateActionItem("Open Dispatch Console...", () => _viewModel.OpenUnitDispatchCommand.Execute(null), "ScadaIconDispatch", "Ctrl+D"));
        WP_TDET_MENUBAR.AddFileItem(ScadaWindowMenuBar.CreateActionItem("Repower / Upgrade Unit...", OpenRepowerDialog, "ScadaIconConstruct"));
        WP_TDET_MENUBAR.AddFileItem(ScadaWindowMenuBar.CreateActionItem("Open Filtered Sensors...", () => _viewModel.OpenAllUnitSensorsCommand.Execute(null), "ScadaIconSensor"));
        WP_TDET_MENUBAR.AddFileItem(ScadaWindowMenuBar.CreateActionItem("Fleet Automation & Programs...", () => OpenFleetAutomationRequested?.Invoke(), "ScadaIconPitch"));

        _viewTabItems =
        [
            ScadaWindowMenuBar.CreateActionItem("Overview", () => SelectTab(0), "ScadaIconTurbine", "Ctrl+1", ScadaMenuSelectionKind.RadioDot, isChecked: true),
            ScadaWindowMenuBar.CreateActionItem("Switching", () => SelectTab(1), "ScadaIconSwitchyard", "Ctrl+2", ScadaMenuSelectionKind.RadioDot),
            ScadaWindowMenuBar.CreateActionItem("Dynamics", () => SelectTab(2), "ScadaIconChart", "Ctrl+3", ScadaMenuSelectionKind.RadioDot),
            ScadaWindowMenuBar.CreateActionItem("Position", () => SelectTab(3), "ScadaIconWake", "Ctrl+4", ScadaMenuSelectionKind.RadioDot),
            ScadaWindowMenuBar.CreateActionItem("ECS", () => SelectTab(4), "ScadaIconSettings", "Ctrl+5", ScadaMenuSelectionKind.RadioDot),
            ScadaWindowMenuBar.CreateActionItem("Drivetrain & Bearings", () => SelectTab(5), "ScadaIconTurbine", "Ctrl+6", ScadaMenuSelectionKind.RadioDot),
            ScadaWindowMenuBar.CreateActionItem("Controllers", () => SelectTab(6), "ScadaIconController", "Ctrl+7", ScadaMenuSelectionKind.RadioDot),
            ScadaWindowMenuBar.CreateActionItem("Maintenance", () => SelectTab(7), "ScadaIconWorkOrder", "Ctrl+8", ScadaMenuSelectionKind.RadioDot),
            ScadaWindowMenuBar.CreateActionItem("Alarms", () => SelectTab(8), "ScadaIconAlertsMgmt", "Ctrl+9", ScadaMenuSelectionKind.RadioDot)
        ];
        foreach (var item in _viewTabItems)
        {
            WP_TDET_MENUBAR.AddViewItem(item);
        }
        WP_TDET_MENUBAR.AddViewItem(new Separator());
        WP_TDET_MENUBAR.AddViewItem(ScadaWindowMenuBar.CreateActionItem("Reset Window Size (1400x860)", ResetWindowSize, "ScadaIconMatrix"));

        WP_TDET_MENUBAR.AddMiddleMenu(BuildSettingsMenu());
        WP_TDET_MENUBAR.ReplayWalkthroughRequested = StartWalkthrough;
        SyncViewMenuRadioDots(_viewModel.SelectedTabIndex);

        _snapshotCoalescer = new UiSnapshotCoalescer(
            Dispatcher,
            _viewModel.ApplySnapshot,
            perfMetric: WindParkPerfMetric.UiRefreshTurbineDetailMs,
            trackOpenConsoleWindow: true);

        _session.SnapshotUpdated += OnSnapshotUpdated;
        ScadaThemeManager.ThemeChanged += OnThemeChanged;
        Loaded += (_, _) => RenderMimicCanvases(forceRebuild: false);
        RenderMimicCanvases(forceRebuild: false);
        Closed += (_, _) =>
        {
            _snapshotCoalescer.Cancel();
            _session.SnapshotUpdated -= OnSnapshotUpdated;
            ScadaThemeManager.ThemeChanged -= OnThemeChanged;
            _viewModel.MimicModelUpdated -= OnMimicModelUpdated;
            _viewModel.Cleanup();
        };
    }

    private void OnMimicModelUpdated(TurbineMimicModel model)
    {
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            {
                Dispatcher.BeginInvoke(() => RenderMimicCanvases(forceRebuild: false, model));
            }
            return;
        }
        RenderMimicCanvases(forceRebuild: false, model);
    }

    private void RenderMimicCanvases(bool forceRebuild, TurbineMimicModel? modelOverride = null)
    {
        if (_viewModel is null)
        {
            return;
        }
        var model = modelOverride ?? _viewModel.CurrentMimicModel;
        if (model is null || WP_TDET_MIMIC_CANVAS is null || WP_TDET_SWITCHING_CANVAS is null)
        {
            return;
        }

        _mimicRenderer.TryRender(
            WP_TDET_MIMIC_CANVAS,
            model,
            _showMimicCallouts,
            onDrillDownTab: tabName =>
            {
                if (_mimicZoom.DragMoved) return;
                if (_viewModel.SelectTabByName(tabName))
                {
                    SyncViewMenuRadioDots(_viewModel.SelectedTabIndex);
                }
            },
            forceRebuild: forceRebuild);

        _switchingRenderer.TryRender(WP_TDET_SWITCHING_CANVAS, model, forceRebuild: forceRebuild);
    }

    private void MimicCalloutsCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        _showMimicCallouts = WP_TDET_MIMIC_CALLOUTS_CHK?.IsChecked == true;
        RenderMimicCanvases(forceRebuild: false);
    }

    private static void ApplyViewportTransform(
        ViewportPanZoomState state,
        FrameworkElement? viewport,
        ScaleTransform? scaleTx,
        TranslateTransform? translateTx,
        TextBlock? pctText,
        Button? resetBtn)
    {
        if (viewport is null || scaleTx is null || translateTx is null) return;
        double w = viewport.ActualWidth > 1 ? viewport.ActualWidth : 940.0;
        double h = viewport.ActualHeight > 1 ? viewport.ActualHeight : 340.0;
        if (state.Scale <= 1.001)
        {
            state.Scale = 1.0;
            state.Tx = 0;
            state.Ty = 0;
        }
        else
        {
            state.Tx = Math.Min(40, Math.Max(w * (1 - state.Scale) - 40, state.Tx));
            state.Ty = Math.Min(40, Math.Max(h * (1 - state.Scale) - 40, state.Ty));
        }

        scaleTx.ScaleX = state.Scale;
        scaleTx.ScaleY = state.Scale;
        translateTx.X = state.Tx;
        translateTx.Y = state.Ty;
        if (pctText is not null) pctText.Text = $"{Math.Round(state.Scale * 100):F0}%";
        if (resetBtn is not null) resetBtn.IsEnabled = state.Scale > 1.001 || Math.Abs(state.Tx) >= 1 || Math.Abs(state.Ty) >= 1;
        viewport.Cursor = state.Scale > 1.001 ? (state.IsDragging ? Cursors.ScrollAll : Cursors.SizeAll) : Cursors.Arrow;
    }

    private static void SetViewportZoomAt(
        ViewportPanZoomState state,
        double newScale,
        double anchorX,
        double anchorY,
        FrameworkElement? viewport,
        ScaleTransform? scaleTx,
        TranslateTransform? translateTx,
        TextBlock? pctText,
        Button? resetBtn)
    {
        double clamped = Math.Clamp(newScale, 1.0, 3.0);
        double ratio = clamped / state.Scale;
        state.Tx = anchorX - (anchorX - state.Tx) * ratio;
        state.Ty = anchorY - (anchorY - state.Ty) * ratio;
        state.Scale = clamped;
        ApplyViewportTransform(state, viewport, scaleTx, translateTx, pctText, resetBtn);
    }

    private static void ResetViewport(
        ViewportPanZoomState state,
        FrameworkElement? viewport,
        ScaleTransform? scaleTx,
        TranslateTransform? translateTx,
        TextBlock? pctText,
        Button? resetBtn)
    {
        state.Scale = 1.0;
        state.Tx = 0;
        state.Ty = 0;
        state.IsDragging = false;
        state.DragMoved = false;
        ApplyViewportTransform(state, viewport, scaleTx, translateTx, pctText, resetBtn);
    }

    private void MimicZoomIn_Click(object sender, RoutedEventArgs e)
        => SetViewportZoomAt(_mimicZoom, _mimicZoom.Scale * 1.25, WP_TDET_MIMIC_VIEWPORT.ActualWidth * 0.5, WP_TDET_MIMIC_VIEWPORT.ActualHeight * 0.5, WP_TDET_MIMIC_VIEWPORT, WP_TDET_MIMIC_SCALE, WP_TDET_MIMIC_TRANSLATE, WP_TDET_MIMIC_ZOOM_TEXT, WP_TDET_MIMIC_ZOOM_RESET);

    private void MimicZoomOut_Click(object sender, RoutedEventArgs e)
        => SetViewportZoomAt(_mimicZoom, _mimicZoom.Scale / 1.25, WP_TDET_MIMIC_VIEWPORT.ActualWidth * 0.5, WP_TDET_MIMIC_VIEWPORT.ActualHeight * 0.5, WP_TDET_MIMIC_VIEWPORT, WP_TDET_MIMIC_SCALE, WP_TDET_MIMIC_TRANSLATE, WP_TDET_MIMIC_ZOOM_TEXT, WP_TDET_MIMIC_ZOOM_RESET);

    private void MimicZoomReset_Click(object sender, RoutedEventArgs e)
        => ResetViewport(_mimicZoom, WP_TDET_MIMIC_VIEWPORT, WP_TDET_MIMIC_SCALE, WP_TDET_MIMIC_TRANSLATE, WP_TDET_MIMIC_ZOOM_TEXT, WP_TDET_MIMIC_ZOOM_RESET);

    private void MimicPopout_Click(object sender, RoutedEventArgs e)
    {
        if (_session.IsStandbyMode) return;
        PopoutWindowRegistry.OpenOrFocusTurbine(_session, _viewModel.TurbineId, TurbinePopoutKind.OrthographicMimic);
    }

    private void SwitchingPopout_Click(object sender, RoutedEventArgs e)
    {
        if (_session.IsStandbyMode) return;
        PopoutWindowRegistry.OpenOrFocusTurbine(_session, _viewModel.TurbineId, TurbinePopoutKind.SwitchingOneLine);
    }

    private void PowerCurvePopout_Click(object sender, RoutedEventArgs e)
    {
        if (_session.IsStandbyMode) return;
        PopoutWindowRegistry.OpenOrFocusTurbine(_session, _viewModel.TurbineId, TurbinePopoutKind.PowerCurve);
    }

    private void SwitchingZoomIn_Click(object sender, RoutedEventArgs e)
        => SetViewportZoomAt(_switchingZoom, _switchingZoom.Scale * 1.25, WP_TDET_SWITCHING_VIEWPORT.ActualWidth * 0.5, WP_TDET_SWITCHING_VIEWPORT.ActualHeight * 0.5, WP_TDET_SWITCHING_VIEWPORT, WP_TDET_SW_SCALE, WP_TDET_SW_TRANSLATE, WP_TDET_SW_ZOOM_TEXT, WP_TDET_SW_ZOOM_RESET);

    private void SwitchingZoomOut_Click(object sender, RoutedEventArgs e)
        => SetViewportZoomAt(_switchingZoom, _switchingZoom.Scale / 1.25, WP_TDET_SWITCHING_VIEWPORT.ActualWidth * 0.5, WP_TDET_SWITCHING_VIEWPORT.ActualHeight * 0.5, WP_TDET_SWITCHING_VIEWPORT, WP_TDET_SW_SCALE, WP_TDET_SW_TRANSLATE, WP_TDET_SW_ZOOM_TEXT, WP_TDET_SW_ZOOM_RESET);

    private void SwitchingZoomReset_Click(object sender, RoutedEventArgs e)
        => ResetViewport(_switchingZoom, WP_TDET_SWITCHING_VIEWPORT, WP_TDET_SW_SCALE, WP_TDET_SW_TRANSLATE, WP_TDET_SW_ZOOM_TEXT, WP_TDET_SW_ZOOM_RESET);

    private void MimicViewport_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var pos = e.GetPosition(WP_TDET_MIMIC_VIEWPORT);
        SetViewportZoomAt(_mimicZoom, _mimicZoom.Scale * (e.Delta > 0 ? 1.15 : 1.0 / 1.15), pos.X, pos.Y, WP_TDET_MIMIC_VIEWPORT, WP_TDET_MIMIC_SCALE, WP_TDET_MIMIC_TRANSLATE, WP_TDET_MIMIC_ZOOM_TEXT, WP_TDET_MIMIC_ZOOM_RESET);
        e.Handled = true;
    }

    private void MimicViewport_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _mimicZoom.DragMoved = false;
        if (_mimicZoom.Scale <= 1.001) return;
        _mimicZoom.IsDragging = true;
        _mimicZoom.StartPoint = e.GetPosition(WP_TDET_MIMIC_VIEWPORT);
        _mimicZoom.OrigTx = _mimicZoom.Tx;
        _mimicZoom.OrigTy = _mimicZoom.Ty;
        WP_TDET_MIMIC_VIEWPORT.CaptureMouse();
    }

    private void MimicViewport_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_mimicZoom.IsDragging) return;
        var pos = e.GetPosition(WP_TDET_MIMIC_VIEWPORT);
        double dx = pos.X - _mimicZoom.StartPoint.X;
        double dy = pos.Y - _mimicZoom.StartPoint.Y;
        if (Math.Sqrt(dx * dx + dy * dy) > 4.0) _mimicZoom.DragMoved = true;
        _mimicZoom.Tx = _mimicZoom.OrigTx + dx;
        _mimicZoom.Ty = _mimicZoom.OrigTy + dy;
        ApplyViewportTransform(_mimicZoom, WP_TDET_MIMIC_VIEWPORT, WP_TDET_MIMIC_SCALE, WP_TDET_MIMIC_TRANSLATE, WP_TDET_MIMIC_ZOOM_TEXT, WP_TDET_MIMIC_ZOOM_RESET);
    }

    private void MimicViewport_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_mimicZoom.IsDragging) return;
        _mimicZoom.IsDragging = false;
        WP_TDET_MIMIC_VIEWPORT.ReleaseMouseCapture();
        ApplyViewportTransform(_mimicZoom, WP_TDET_MIMIC_VIEWPORT, WP_TDET_MIMIC_SCALE, WP_TDET_MIMIC_TRANSLATE, WP_TDET_MIMIC_ZOOM_TEXT, WP_TDET_MIMIC_ZOOM_RESET);
    }

    private void MimicViewport_LostMouseCapture(object sender, MouseEventArgs e) => _mimicZoom.IsDragging = false;

    private void SwitchingViewport_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var pos = e.GetPosition(WP_TDET_SWITCHING_VIEWPORT);
        SetViewportZoomAt(_switchingZoom, _switchingZoom.Scale * (e.Delta > 0 ? 1.15 : 1.0 / 1.15), pos.X, pos.Y, WP_TDET_SWITCHING_VIEWPORT, WP_TDET_SW_SCALE, WP_TDET_SW_TRANSLATE, WP_TDET_SW_ZOOM_TEXT, WP_TDET_SW_ZOOM_RESET);
        e.Handled = true;
    }

    private void SwitchingViewport_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _switchingZoom.DragMoved = false;
        if (_switchingZoom.Scale <= 1.001) return;
        _switchingZoom.IsDragging = true;
        _switchingZoom.StartPoint = e.GetPosition(WP_TDET_SWITCHING_VIEWPORT);
        _switchingZoom.OrigTx = _switchingZoom.Tx;
        _switchingZoom.OrigTy = _switchingZoom.Ty;
        WP_TDET_SWITCHING_VIEWPORT.CaptureMouse();
    }

    private void SwitchingViewport_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_switchingZoom.IsDragging) return;
        var pos = e.GetPosition(WP_TDET_SWITCHING_VIEWPORT);
        double dx = pos.X - _switchingZoom.StartPoint.X;
        double dy = pos.Y - _switchingZoom.StartPoint.Y;
        if (Math.Sqrt(dx * dx + dy * dy) > 4.0) _switchingZoom.DragMoved = true;
        _switchingZoom.Tx = _switchingZoom.OrigTx + dx;
        _switchingZoom.Ty = _switchingZoom.OrigTy + dy;
        ApplyViewportTransform(_switchingZoom, WP_TDET_SWITCHING_VIEWPORT, WP_TDET_SW_SCALE, WP_TDET_SW_TRANSLATE, WP_TDET_SW_ZOOM_TEXT, WP_TDET_SW_ZOOM_RESET);
    }

    private void SwitchingViewport_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_switchingZoom.IsDragging) return;
        _switchingZoom.IsDragging = false;
        WP_TDET_SWITCHING_VIEWPORT.ReleaseMouseCapture();
        ApplyViewportTransform(_switchingZoom, WP_TDET_SWITCHING_VIEWPORT, WP_TDET_SW_SCALE, WP_TDET_SW_TRANSLATE, WP_TDET_SW_ZOOM_TEXT, WP_TDET_SW_ZOOM_RESET);
    }

    private void SwitchingViewport_LostMouseCapture(object sender, MouseEventArgs e) => _switchingZoom.IsDragging = false;

    public void SelectTab(int index)
    {
        if (WP_TDET_TABS is not null && index >= 0 && index < WP_TDET_TABS.Items.Count)
        {
            WP_TDET_TABS.SelectedIndex = index;
            SyncViewMenuRadioDots(index);
        }
    }

    private void TurbineTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(e.Source, WP_TDET_TABS))
        {
            SyncViewMenuRadioDots(WP_TDET_TABS.SelectedIndex);
        }
    }

    private void SyncViewMenuRadioDots(int index)
    {
        if (_viewTabItems is null) return;
        for (int i = 0; i < _viewTabItems.Length; i++)
        {
            _viewTabItems[i].IsChecked = i == index;
        }
    }

    private void BeginRenameAndFocus()
    {
        _viewModel.BeginRenameCommand.Execute(null);
        UiDispatcher.Post(Dispatcher, () =>
        {
            WP_TDET_RENAME_BOX.Focus();
            WP_TDET_RENAME_BOX.SelectAll();
        });
    }

    private void CopyUnitTelemetrySummary()
    {
        string summary = _viewModel.BuildTelemetryClipboardSummary();
        try
        {
            Clipboard.SetText(summary);
            _viewModel.SetDispatchStatus($"Copied {_viewModel.TurbineId} telemetry summary to clipboard.");
        }
        catch
        {
            _viewModel.SetDispatchStatus($"Clipboard unavailable; could not copy {_viewModel.TurbineId} summary.");
        }
    }

    private void ResetWindowSize()
    {
        var wa = SystemParameters.WorkArea;
        Width = Math.Min(1400.0, wa.Width - 24.0);
        Height = Math.Min(860.0, wa.Height - 24.0);
    }

    private void OpenRepowerDialog()
    {
        var dialog = new NewProjectWalkthroughWindow(
            _session,
            initialUpgradeId: "TURB-REPOWER",
            preselectedUnitId: _viewModel.TurbineId)
        {
            Owner = this
        };
        dialog.ShowDialog();
    }

    private void StartWalkthrough()
    {
        var def = UiWalkthroughCatalog.FindBySurfaceId(UiWalkthroughCatalog.TurbineDetailSurfaceId);
        if (def is not null)
        {
            UiWalkthroughCoordinator.StartImmediate(this, def, _session);
        }
    }

    private MenuItem BuildSettingsMenu()
    {
        var settings = new MenuItem { Header = "_Settings" };

        var envMenu = CreateSubmenu("Environmental & Acoustic", "ScadaIconWake");
        envMenu.Items.Add(CreateBoundSettingItem("Inherit Plant Policy", "SetEnvInheritCommand", "true", "IsEnvInheritSelected", "CanChangeEnvOverrides", ScadaMenuSelectionKind.Check));
        envMenu.Items.Add(CreateBoundSettingItem("Night Low-Noise", "SetNightLowNoiseCommand", "true", "IsEnvNightLowNoiseSelected", "CanChangeEnvOverrides", ScadaMenuSelectionKind.Check));
        envMenu.Items.Add(CreateBoundSettingItem("Shadow Flicker Curtailment", "SetShadowOverrideCommand", "FORCE_ON", "IsEnvShadowSelected", "CanChangeEnvCustomOverrides", ScadaMenuSelectionKind.Check));
        envMenu.Items.Add(CreateBoundSettingItem("Bat Curtailment", "SetBatOverrideCommand", "FORCE_ON", "IsEnvBatSelected", "CanChangeEnvCustomOverrides", ScadaMenuSelectionKind.Check));
        settings.Items.Add(envMenu);

        var heaterMenu = CreateSubmenu("Blade Anti-Icing", "ScadaIconSettings");
        heaterMenu.Items.Add(CreateBoundSettingItem("Auto", "SetBladeHeaterModeCommand", "AUTO", "IsBladeHeaterAutoSelected", "CanControlBladeHeaters", ScadaMenuSelectionKind.RadioDot));
        heaterMenu.Items.Add(CreateBoundSettingItem("Force On", "SetBladeHeaterModeCommand", "MANUAL_ON", "IsBladeHeaterForceOnSelected", "CanControlBladeHeaters", ScadaMenuSelectionKind.RadioDot));
        heaterMenu.Items.Add(CreateBoundSettingItem("Off", "SetBladeHeaterModeCommand", "OFF", "IsBladeHeaterOffSelected", "CanControlBladeHeaters", ScadaMenuSelectionKind.RadioDot));
        settings.Items.Add(heaterMenu);

        var hvacMenu = CreateSubmenu("Nacelle Ventilation & HVAC", "ScadaIconSettings");
        hvacMenu.Items.Add(CreateBoundSettingItem("Intake Damper: Fresh Air", "SetHvacModeCommand", "FRESH_AIR", "IsHvacFreshSelected", "CanControlIntakeDamper", ScadaMenuSelectionKind.RadioDot));
        hvacMenu.Items.Add(CreateBoundSettingItem("Intake Damper: Smoke Recirculation", "SetHvacModeCommand", "SMOKE_RECIRC", "IsHvacRecircSelected", "CanControlIntakeDamper", ScadaMenuSelectionKind.RadioDot));
        hvacMenu.Items.Add(new Separator());
        hvacMenu.Items.Add(CreateBoundSettingItem("HVAC Chiller: Auto", "SetHvacCoolingModeCommand", "AUTO", "IsHvacCoolingAutoSelected", "CanControlActiveChiller", ScadaMenuSelectionKind.RadioDot));
        hvacMenu.Items.Add(CreateBoundSettingItem("HVAC Chiller: Eco-Off", "SetHvacCoolingModeCommand", "ECO_OFF", "IsHvacCoolingEcoSelected", "CanControlActiveChiller", ScadaMenuSelectionKind.RadioDot));
        settings.Items.Add(hvacMenu);

        var coolLoopsMenu = CreateSubmenu("Multi-Loop Cooling", "ScadaIconSettings");
        coolLoopsMenu.Items.Add(CreateBoundSettingItem("Gearbox Oil: Auto", "SetCoolingLoopModeCommand", "GEARBOX_OIL|AUTO", "IsGbxCoolingAutoSelected", "CanControlGearboxCoolingLoop", ScadaMenuSelectionKind.RadioDot));
        coolLoopsMenu.Items.Add(CreateBoundSettingItem("Gearbox Oil: Manual Boost", "SetCoolingLoopModeCommand", "GEARBOX_OIL|MANUAL_BOOST", "IsGbxCoolingBoostSelected", "CanControlGearboxCoolingLoop", ScadaMenuSelectionKind.RadioDot));
        coolLoopsMenu.Items.Add(CreateBoundSettingItem("Generator Loop: Auto", "SetCoolingLoopModeCommand", "GENERATOR|AUTO", "IsGenCoolingAutoSelected", "CanControlCoolingLoops", ScadaMenuSelectionKind.RadioDot));
        coolLoopsMenu.Items.Add(CreateBoundSettingItem("Generator Loop: Manual Boost", "SetCoolingLoopModeCommand", "GENERATOR|MANUAL_BOOST", "IsGenCoolingBoostSelected", "CanControlCoolingLoops", ScadaMenuSelectionKind.RadioDot));
        coolLoopsMenu.Items.Add(CreateBoundSettingItem("Converter Glycol: Auto", "SetCoolingLoopModeCommand", "CONVERTER_GLYCOL|AUTO", "IsConvCoolingAutoSelected", "CanControlCoolingLoops", ScadaMenuSelectionKind.RadioDot));
        coolLoopsMenu.Items.Add(CreateBoundSettingItem("Converter Glycol: Manual Boost", "SetCoolingLoopModeCommand", "CONVERTER_GLYCOL|MANUAL_BOOST", "IsConvCoolingBoostSelected", "CanControlCoolingLoops", ScadaMenuSelectionKind.RadioDot));
        settings.Items.Add(coolLoopsMenu);

        var reactiveMenu = CreateSubmenu("Reactive Power & STATCOM", "ScadaIconSwitchyard");
        reactiveMenu.Items.Add(CreateBoundSettingItem("Unity PF", "SetReactiveModeCommand", "UNITY_PF", "IsReactiveUnitySelected", "CanSetReactiveUnity", ScadaMenuSelectionKind.RadioDot));
        reactiveMenu.Items.Add(CreateBoundSettingItem("Auto Voltage Q", "SetReactiveModeCommand", "AUTO_VOLTAGE_Q", "IsReactiveAutoQSelected", "CanSetReactiveOnline", ScadaMenuSelectionKind.RadioDot));
        reactiveMenu.Items.Add(CreateBoundSettingItem("Manual MVAr", "SetReactiveModeCommand", "MANUAL_MVAR", "IsReactiveManualSelected", "CanSetReactiveOnline", ScadaMenuSelectionKind.RadioDot));
        reactiveMenu.Items.Add(CreateBoundSettingItem("Stopped-Rotor STATCOM", "SetReactiveModeCommand", "STOPPED_ROTOR_STATCOM", "IsReactiveStatcomSelected", "CanSetReactiveStatcom", ScadaMenuSelectionKind.RadioDot));
        settings.Items.Add(reactiveMenu);

        var hwMenu = CreateSubmenu("High-Wind Operation", "ScadaIconPitch");
        hwMenu.Items.Add(CreateBoundSettingItem("Standard Cut-Out", "SetHighWindModeCommand", "STANDARD_CUTOUT", "IsHighWindStdSelected", "CanSetHighWindStd", ScadaMenuSelectionKind.RadioDot));
        hwMenu.Items.Add(CreateBoundSettingItem("High-Wind Ride-Through (HWRT)", "SetHighWindModeCommand", "HIGH_WIND_RIDE_THROUGH", "IsHighWindHwrtSelected", "CanSetHighWindHwrt", ScadaMenuSelectionKind.RadioDot));
        settings.Items.Add(hwMenu);

        var wakeMenu = CreateSubmenu("Wake Steering Offset", "ScadaIconTurbine");
        wakeMenu.Items.Add(CreateBoundSettingItem("-15°", "SetYawOffsetCommand", "-15", "IsWakeSteerMinus15Selected", "CanChangeYawOffset", ScadaMenuSelectionKind.RadioDot));
        wakeMenu.Items.Add(CreateBoundSettingItem("-10°", "SetYawOffsetCommand", "-10", "IsWakeSteerMinus10Selected", "CanChangeYawOffset", ScadaMenuSelectionKind.RadioDot));
        wakeMenu.Items.Add(CreateBoundSettingItem("-5°", "SetYawOffsetCommand", "-5", "IsWakeSteerMinus5Selected", "CanChangeYawOffset", ScadaMenuSelectionKind.RadioDot));
        wakeMenu.Items.Add(CreateBoundSettingItem("0° (Aligned)", "SetYawOffsetCommand", "0", "IsWakeSteerZeroSelected", "CanChangeYawOffset", ScadaMenuSelectionKind.RadioDot));
        wakeMenu.Items.Add(CreateBoundSettingItem("+5°", "SetYawOffsetCommand", "5", "IsWakeSteerPlus5Selected", "CanChangeYawOffset", ScadaMenuSelectionKind.RadioDot));
        wakeMenu.Items.Add(CreateBoundSettingItem("+10°", "SetYawOffsetCommand", "10", "IsWakeSteerPlus10Selected", "CanChangeYawOffset", ScadaMenuSelectionKind.RadioDot));
        wakeMenu.Items.Add(CreateBoundSettingItem("+15°", "SetYawOffsetCommand", "15", "IsWakeSteerPlus15Selected", "CanChangeYawOffset", ScadaMenuSelectionKind.RadioDot));
        settings.Items.Add(wakeMenu);

        var pitchMenu = CreateSubmenu("Pitch Profile", "ScadaIconPitch");
        pitchMenu.Items.Add(CreateBoundSettingItem("Balanced Nominal (OEM Default)", "SetPitchProfileCommand", "BALANCED_NOMINAL", "IsPitchAlgoBalancedSelected", "CanChangePitchProfile", ScadaMenuSelectionKind.RadioDot));
        pitchMenu.Items.Add(CreateBoundSettingItem("Wake-Shadow Recovery", "SetPitchProfileCommand", "WAKE_SHADOW_RECOVERY", "IsPitchAlgoWakeRecoverySelected", "CanChangePitchProfile", ScadaMenuSelectionKind.RadioDot));
        pitchMenu.Items.Add(CreateBoundSettingItem("Leading-Edge Low-Wind Capture", "SetPitchProfileCommand", "LEADING_LOW_WIND_BOOST", "IsPitchAlgoLowWindBoostSelected", "CanChangePitchProfile", ScadaMenuSelectionKind.RadioDot));
        pitchMenu.Items.Add(CreateBoundSettingItem("High-Wind Load Shedding", "SetPitchProfileCommand", "HIGH_WIND_LOAD_SHED", "IsPitchAlgoHighWindShedSelected", "CanChangePitchProfile", ScadaMenuSelectionKind.RadioDot));
        pitchMenu.Items.Add(CreateBoundSettingItem("Aggressive Over-Boost (Max Yield)", "SetPitchProfileCommand", "AGGRESSIVE_MAX_OUTPUT", "IsPitchAlgoAggressiveSelected", "CanChangePitchProfile", ScadaMenuSelectionKind.RadioDot));
        pitchMenu.Items.Add(CreateBoundSettingItem("Conservative Low-Demand / Low-Wear", "SetPitchProfileCommand", "CONSERVATIVE_LOW_WEAR", "IsPitchAlgoConservativeSelected", "CanChangePitchProfile", ScadaMenuSelectionKind.RadioDot));
        pitchMenu.Items.Add(CreateBoundSettingItem("Noise Suppression / Reduce Tip Turbulence", "SetPitchProfileCommand", "NOISE_SUPPRESSION_TIP_TURBULENCE", "IsPitchAlgoNoiseSuppressSelected", "CanChangePitchProfile", ScadaMenuSelectionKind.RadioDot));
        settings.Items.Add(pitchMenu);

        settings.Items.Add(new Separator());
        settings.Items.Add(ScadaWindowMenuBar.CreateActionItem("Open Filtered Sensors...", () => _viewModel.OpenAllUnitSensorsCommand.Execute(null), "ScadaIconSensor"));
        return settings;
    }

    private MenuItem CreateSubmenu(string header, string iconKey)
    {
        var mi = new MenuItem { Header = header };
        if (TryFindResource(iconKey) is System.Windows.Media.Geometry geo)
        {
            ScadaMenu.SetIconData(mi, geo);
        }
        return mi;
    }

    private static MenuItem CreateBoundSettingItem(
        string header,
        string commandPath,
        string commandParameter,
        string isCheckedPath,
        string isEnabledPath,
        ScadaMenuSelectionKind selectionKind)
    {
        var mi = new MenuItem
        {
            Header = header,
            CommandParameter = commandParameter
        };
        ScadaMenu.SetSelectionKind(mi, selectionKind);
        mi.SetBinding(MenuItem.CommandProperty, new Binding(commandPath));
        mi.SetBinding(MenuItem.IsCheckedProperty, new Binding(isCheckedPath) { Mode = BindingMode.OneWay });
        mi.SetBinding(UIElement.IsEnabledProperty, new Binding(isEnabledPath) { Mode = BindingMode.OneWay });
        return mi;
    }

    private void OnThemeChanged(UiThemeMode _)
    {
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            {
                Dispatcher.BeginInvoke(() => _viewModel.ApplySnapshot(_session.CurrentSnapshot));
            }
            return;
        }
        _viewModel.ApplySnapshot(_session.CurrentSnapshot);
    }

    public Action<SensorFilterNavigationRequest>? OpenFilteredSensorsRequested { get; set; }
    public Action<string>? ActiveTurbineChanged { get; set; }
    public Action? OpenFleetAutomationRequested { get; set; }

    private void OpenPrepopulatedDispatch(DispatchPrepopulateRequest prepopulate)
    {
        var dialog = new DispatchOrderWindow(_session, prepopulate)
        {
            Owner = this
        };
        if (dialog.ShowDialog() == true && dialog.BuiltCommand is not null)
        {
            _session.SubmitCommand(dialog.BuiltCommand);
        }
    }

    private void OpenSensorDetail(string sensorId)
    {
        if (string.IsNullOrWhiteSpace(sensorId)) return;
        var win = new SensorDetailWindow(_session, sensorId, _session.DebugUiEnabled)
        {
            Owner = this,
            OpenAlarmEntityRequested = Owner is MainWindow main ? main.HandleAlarmEntityNavigation : null
        };
        win.Show();
    }

    private void OpenWorkOrderDetail(string workOrderId)
    {
        if (string.IsNullOrWhiteSpace(workOrderId)) return;
        var dialog = new WorkOrderDetailWindow(_session, workOrderId)
        {
            Owner = this
        };
        dialog.ShowDialog();
    }

    private bool ConfirmUnitEmergency(string turbineId, double currentWindMps)
    {
        string windRisk = currentWindMps >= 14.0
            ? $"Site wind: {currentWindMps:F1} m/s. High-wind brake fire risk active (>= 14.0 m/s)."
            : $"Site wind: {currentWindMps:F1} m/s.";

        var dialog = new ConfirmActionDialog(
            title: "CONFIRM UNIT EMERGENCY STOP",
            targetLine: $"UNIT EMERGENCY STOP  ->  {turbineId.ToUpperInvariant()}",
            impactSummary:
                $"Engage mechanical holding brake on {turbineId}. Open unit breaker. Lock out unit until safety inspection and mechanical repair complete. {windRisk}",
            isHighRisk: true)
        {
            Owner = this
        };

        return dialog.ShowDialog() == true;
    }

    private bool ConfirmLotoRemoval(string turbineId)
    {
        var dialog = new ConfirmActionDialog(
            title: "CONFIRM LOTO REMOVAL",
            targetLine: $"REMOVE LOTO  ->  {turbineId.ToUpperInvariant()}",
            impactSummary: $"Remove LOTO isolation on {turbineId}. Return unit to operational control.",
            isHighRisk: false)
        {
            Owner = this
        };

        return dialog.ShowDialog() == true;
    }

    private bool ConfirmYawUntwistOffline(string turbineId, double activePowerMw, double cableTwistTurns)
    {
        var dialog = new ConfirmActionDialog(
            title: "CONFIRM YAW CABLE UNTWIST",
            targetLine: $"YAW CABLE UNTWIST  ->  {turbineId.ToUpperInvariant()}",
            impactSummary:
                $"Initiating a down-tower cable untwist on {turbineId} will automatically spin down the rotor, open the unit breaker, and take the turbine offline (dropping current output of {activePowerMw:F2} MW to 0.00 MW) while unwinding {cableTwistTurns:+0.00;-0.00;0.00} turns to 0.00. Once unwound, the unit will remain parked until you command Spin-Up / Run.",
            isHighRisk: false)
        {
            Owner = this
        };

        return dialog.ShowDialog() == true;
    }

    public void FocusTurbine(string turbineId)
    {
        _viewModel.SwitchTurbine(turbineId, _session.CurrentSnapshot);
    }

    private void OnSnapshotUpdated(ScadaSnapshot snapshot) => _snapshotCoalescer.Post(snapshot);

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_viewModel.IsEditingCustomName) return;
        if (e.Key == Key.F2 && Keyboard.Modifiers == ModifierKeys.None)
        {
            BeginRenameAndFocus();
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.D)
        {
            _viewModel.OpenUnitDispatchCommand.Execute(null);
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.C)
        {
            CopyUnitTelemetrySummary();
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key >= Key.D1 && e.Key <= Key.D9)
        {
            SelectTab(e.Key - Key.D1);
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Alt && e.SystemKey == Key.Left && _viewModel.PreviousTurbineCommand.CanExecute(null))
        {
            _viewModel.PreviousTurbineCommand.Execute(null);
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Alt && e.SystemKey == Key.Right && _viewModel.NextTurbineCommand.CanExecute(null))
        {
            _viewModel.NextTurbineCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void RenameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _viewModel.SaveRenameCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _viewModel.CancelRenameCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void UnitAlarmCard_EntityLinkClicked(object sender, RoutedEventArgs e)
    {
        if (e is not AlarmEntityLinkRoutedEventArgs args) return;
        var req = args.Request;
        if (req.Kind == AlarmEntityLinkKind.SENSOR && !string.IsNullOrWhiteSpace(req.EntityId))
        {
            OpenSensorDetail(req.EntityId);
            e.Handled = true;
        }
        else if (req.Kind == AlarmEntityLinkKind.WORK_ORDER && !string.IsNullOrWhiteSpace(req.EntityId))
        {
            OpenWorkOrderDetail(req.EntityId);
            e.Handled = true;
        }
    }

    private void UnitWorkOrdersGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (WP_TDET_WOS_GRID.SelectedItem is WorkOrderRowItem row)
        {
            OpenWorkOrderDetail(row.WorkOrderId);
        }
    }

    private void UnitInspectionsGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (WP_TDET_INSPECTIONS_GRID.SelectedItem is not InspectionTrackerRowItem row) return;

        if (row.Data.IsCustom && row.Data.CustomTracker is not null)
        {
            var dialog = new InspectionTrackerDialog(
                snapshot: _session.CurrentSnapshot,
                defaultLocationId: _viewModel.TurbineId,
                editRow: row.Data,
                onMarkCompletedToday: trackerId => _viewModel.MarkUnitCustomInspectionCompletedToday(trackerId),
                onDispatchRequested: OpenPrepopulatedDispatch)
            {
                Owner = this
            };
            if (dialog.ShowDialog() == true && dialog.Result is { } res)
            {
                if (res.IsDeleted)
                {
                    _viewModel.DeleteUnitCustomInspectionTracker(row.Data.CustomTracker.TrackerId);
                }
                else
                {
                    _viewModel.UpdateUnitCustomInspectionTracker(
                        row.Data.CustomTracker.TrackerId,
                        res.LocationId,
                        res.Description,
                        res.Type,
                        res.IntervalDays,
                        res.LinkedTemplateId,
                        res.Notes);
                }
            }
            return;
        }

        var detailDialog = new InspectionDetailWindow(
            row: row.Data,
            onDispatchRequested: OpenPrepopulatedDispatch,
            onViewEquipmentRequested: null)
        {
            Owner = this
        };
        detailDialog.ShowDialog();
    }

    private void AddUnitInspectionButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new InspectionTrackerDialog(
            snapshot: _session.CurrentSnapshot,
            defaultLocationId: _viewModel.TurbineId)
        {
            Owner = this
        };
        if (dialog.ShowDialog() == true && dialog.Result is { IsDeleted: false } res)
        {
            _viewModel.AddUnitCustomInspectionTracker(
                res.LocationId,
                res.ApplyToAllTurbines,
                res.Description,
                res.Type,
                res.IntervalDays,
                res.LinkedTemplateId,
                res.Notes,
                res.InitialLastCompletedDay);
        }
    }

    private void ManageRetrofitsAndRepower_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new FarmExpansionWindow(_session, initialTurbineId: _viewModel.TurbineId)
        {
            Owner = this
        };
        dialog.ShowDialog();
    }

    private void RepowerUpgradeButton_Click(object sender, RoutedEventArgs e) => OpenRepowerDialog();

    private void LampTestButton_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _viewModel.IsLampTestActive = true;
        if (sender is UIElement el) el.CaptureMouse();
    }

    private void LampTestButton_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _viewModel.IsLampTestActive = false;
        if (sender is UIElement el && el.IsMouseCaptured) el.ReleaseMouseCapture();
    }

    private void LampTestButton_LostMouseCapture(object sender, MouseEventArgs e) => _viewModel.IsLampTestActive = false;

    private void LampTestButton_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Space or Key.Enter)
        {
            _viewModel.IsLampTestActive = true;
            e.Handled = true;
        }
    }

    private void LampTestButton_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Space or Key.Enter)
        {
            _viewModel.IsLampTestActive = false;
            e.Handled = true;
        }
    }

    private void LampTestButton_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => _viewModel.IsLampTestActive = false;

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
