using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using WindPark.Adapters.Session;
using WindPark.Contracts.Diagnostics;
using WindPark.Contracts.Runtime;
using WindPark.UI.Audio;
using WindPark.UI.Controls;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

public partial class TurbineDetailWindow : Window
{
    private readonly ISimulationSessionHost _session;
    private readonly TurbineDetailViewModel _viewModel;
    private readonly UiSnapshotCoalescer _snapshotCoalescer;
    private readonly MenuItem[] _viewTabItems;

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
        _viewModel.ActiveTurbineChanged = id => ActiveTurbineChanged?.Invoke(id);
        DataContext = _viewModel;

        // Wire standardized ScadaWindowMenuBar (_File, _View, _Settings)
        WP_TDET_MENUBAR.AddFileItem(ScadaWindowMenuBar.CreateActionItem("Rename Turbine...", BeginRenameAndFocus, "ScadaIconSettings", "F2"));
        WP_TDET_MENUBAR.AddFileItem(ScadaWindowMenuBar.CreateActionItem("Copy Unit ID & Telemetry Summary", CopyUnitTelemetrySummary, "ScadaIconLog", "Ctrl+Shift+C"));
        WP_TDET_MENUBAR.AddFileItem(new Separator());
        WP_TDET_MENUBAR.AddFileItem(ScadaWindowMenuBar.CreateActionItem("Open Dispatch Console...", () => _viewModel.OpenUnitDispatchCommand.Execute(null), "ScadaIconDispatch", "Ctrl+D"));
        WP_TDET_MENUBAR.AddFileItem(ScadaWindowMenuBar.CreateActionItem("Repower / Upgrade Unit...", OpenRepowerDialog, "ScadaIconConstruct"));
        WP_TDET_MENUBAR.AddFileItem(ScadaWindowMenuBar.CreateActionItem("Open Filtered Sensors...", () => _viewModel.OpenAllUnitSensorsCommand.Execute(null), "ScadaIconSensor"));

        _viewTabItems =
        [
            ScadaWindowMenuBar.CreateActionItem("Overview", () => SelectTab(0), "ScadaIconTurbine", "Ctrl+1", ScadaMenuSelectionKind.RadioDot, isChecked: true),
            ScadaWindowMenuBar.CreateActionItem("Power & Aero", () => SelectTab(1), "ScadaIconChart", "Ctrl+2", ScadaMenuSelectionKind.RadioDot),
            ScadaWindowMenuBar.CreateActionItem("Position", () => SelectTab(2), "ScadaIconWake", "Ctrl+3", ScadaMenuSelectionKind.RadioDot),
            ScadaWindowMenuBar.CreateActionItem("Cooling & Thermal", () => SelectTab(3), "ScadaIconSettings", "Ctrl+4", ScadaMenuSelectionKind.RadioDot),
            ScadaWindowMenuBar.CreateActionItem("Drivetrain & Bearings", () => SelectTab(4), "ScadaIconPitch", "Ctrl+5", ScadaMenuSelectionKind.RadioDot),
            ScadaWindowMenuBar.CreateActionItem("Controllers", () => SelectTab(5), "ScadaIconController", "Ctrl+6", ScadaMenuSelectionKind.RadioDot),
            ScadaWindowMenuBar.CreateActionItem("Maintenance", () => SelectTab(6), "ScadaIconWorkOrder", "Ctrl+7", ScadaMenuSelectionKind.RadioDot),
            ScadaWindowMenuBar.CreateActionItem("Alarms", () => SelectTab(7), "ScadaIconAlertsMgmt", "Ctrl+8", ScadaMenuSelectionKind.RadioDot)
        ];
        foreach (var item in _viewTabItems)
        {
            WP_TDET_MENUBAR.AddViewItem(item);
        }
        WP_TDET_MENUBAR.AddViewItem(new Separator());
        WP_TDET_MENUBAR.AddViewItem(ScadaWindowMenuBar.CreateActionItem("Reset Window Size (1280x800)", ResetWindowSize, "ScadaIconMatrix"));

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
        Closed += (_, _) =>
        {
            _snapshotCoalescer.Cancel();
            _session.SnapshotUpdated -= OnSnapshotUpdated;
            ScadaThemeManager.ThemeChanged -= OnThemeChanged;
            _viewModel.Cleanup();
        };
    }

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
        Dispatcher.BeginInvoke(() =>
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
        Width = Math.Min(1280.0, wa.Width - 24.0);
        Height = Math.Min(800.0, wa.Height - 24.0);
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
        wakeMenu.Items.Add(CreateBoundSettingItem("-10°", "SetYawOffsetCommand", "-10", "IsWakeSteerMinus10Selected", "CanChangeYawOffset", ScadaMenuSelectionKind.RadioDot));
        wakeMenu.Items.Add(CreateBoundSettingItem("0° (Aligned)", "SetYawOffsetCommand", "0", "IsWakeSteerZeroSelected", "CanChangeYawOffset", ScadaMenuSelectionKind.RadioDot));
        wakeMenu.Items.Add(CreateBoundSettingItem("+10°", "SetYawOffsetCommand", "10", "IsWakeSteerPlus10Selected", "CanChangeYawOffset", ScadaMenuSelectionKind.RadioDot));
        settings.Items.Add(wakeMenu);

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
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key >= Key.D1 && e.Key <= Key.D8)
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

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
