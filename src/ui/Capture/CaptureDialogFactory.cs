using System.Windows;
using System.Windows.Controls;
using WindPark.Adapters.Catalog;
using WindPark.Adapters.Demo;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Persistence;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.ViewModels;

namespace WindPark.UI.Capture;

/// <summary>
/// Instantiates operational WindPark WPF dialogs non-blockingly for automated BL-053 screenshot capture.
/// </summary>
public static class CaptureDialogFactory
{
    public static IReadOnlyList<string> SupportedDialogKeys { get; } =
    [
        "TURBINE_DETAIL",
        "BESS_GRID_CONTROL",
        "BESS_CONTROLS",
        "DISPATCH_ORDER",
        "FINANCIAL_REPORT",
        "CONTRACTS",
        "FARM_EXPANSION",
        "TURBINE_UPGRADE",
        "NEW_PROJECT_WALKTHROUGH",
        "PROJECT_CATALOG",
        "PLANT_DASHBOARDS",
        "PLANT_MIMIC_POPOUT",
        "CREW_DETAIL",
        "PLANT_POLICIES",
        "ALERTS_MANAGEMENT",
        "SENSOR_DETAIL",
        "WORK_ORDER_DETAIL",
        "CREW_RESOURCE_STATUS",
        "POST_OPEN_POSITION",
        "LOGISTICS_STATUS",
        "SETTINGS",
        "GAME_MENU",
        "MAP_SELECTOR",
        "CONTROL_ROOM_HELP",
        "CONFIRM_ACTION",
        "ADD_LOG_NOTE",
        "DEBUG_CONTROLS",
        "OT_CONTROLLERS",
        "FLEET_AUTOMATION",
        "OT_CONTROLLER_DETAIL",
        "INSPECTION_DETAIL",
        "REPORTS_DETAIL",
        "SITE_MAP_POPOUT",
        "SWITCHYARD_ONELINE_POPOUT",
        "TURBINE_VISUAL_POPOUT"
    ];

    public static Window CreateDialog(
        string dialogKey,
        ISimulationSessionHost session,
        MainWindow mainWindow,
        ScadaMainViewModel mainViewModel,
        ScadaAudioService audioService,
        SaveSlotRepository? saveRepo,
        string dataDir,
        ScreenshotWindowSetup? setup)
    {
        string key = (dialogKey ?? string.Empty).Trim().ToUpperInvariant();
        var snap = session.CurrentSnapshot;
        string defaultTurbineId = !string.IsNullOrWhiteSpace(setup?.DialogTargetId)
            ? setup.DialogTargetId!
            : (!string.IsNullOrWhiteSpace(setup?.SelectedTurbineId)
                ? setup.SelectedTurbineId!
                : snap.TurbineFleet.Turbines.FirstOrDefault()?.TurbineId ?? "TUR-001");

        Window dialog = key switch
        {
            "TURBINE_DETAIL" => new TurbineDetailWindow(session, defaultTurbineId),
            "BESS_GRID_CONTROL" => new BessGridControlWindow(session),
            "BESS_CONTROLS" => new BessControlsWindow(session),
            "DISPATCH_ORDER" => new DispatchOrderWindow(session, BuildDispatchPrepopulate(setup?.DialogTargetId, defaultTurbineId)),
            "FINANCIAL_REPORT" => new FinancialReportWindow(session),
            "CONTRACTS" => new ContractsWindow(session),
            "FARM_EXPANSION" => new FarmExpansionWindow(session),
            "TURBINE_UPGRADE" => new NewProjectWalkthroughWindow(session, initialUpgradeId: "TURB-REPOWER", preselectedUnitId: defaultTurbineId),
            "NEW_PROJECT_WALKTHROUGH" => new NewProjectWalkthroughWindow(session, initialUpgradeId: setup?.DialogTargetId),
            "PROJECT_CATALOG" => new ProjectCatalogBrowserWindow(session),
            "PLANT_DASHBOARDS" => new PlantDashboardsWindow(session),
            "PLANT_MIMIC_POPOUT" => new PlantMimicWindow(session),
            "CREW_DETAIL" => new CrewDetailWindow(session, ResolveCrewId(snap, setup?.DialogTargetId)),
            "PLANT_POLICIES" => new PlantPoliciesWindow(session),
            "ALERTS_MANAGEMENT" => new AlertsManagementWindow(session, debugUiEnabled: setup?.EnableDebugTags == true),
            "SENSOR_DETAIL" => new SensorDetailWindow(session, ResolveSensorId(snap, setup?.DialogTargetId), debugUiEnabled: setup?.EnableDebugTags == true),
            "WORK_ORDER_DETAIL" => new WorkOrderDetailWindow(session, ResolveWorkOrderId(snap, setup?.DialogTargetId)),
            "CREW_RESOURCE_STATUS" => new CrewResourceStatusWindow(session),
            "POST_OPEN_POSITION" => new PostOpenPositionDialog(session),
            "LOGISTICS_STATUS" => new LogisticsStatusWindow(session),
            "SETTINGS" => new SettingsWindow(audioService, initialSectionId: setup?.DialogSubTab ?? setup?.DialogTargetId, activeSession: session),
            "GAME_MENU" => new GameMenuWindow(saveRepo ?? new SaveSlotRepository(), activeSlotId: null, isStartupLaunch: true, audioService: audioService),
            "MAP_SELECTOR" => CreateMapSelectorForCapture(dataDir, setup?.DialogTargetId),
            "CONTROL_ROOM_HELP" => new ControlRoomHelpWindow(),
            "CONFIRM_ACTION" => new ConfirmActionDialog(
                title: "CONFIRM SUPERVISORY COMMAND",
                targetLine: $"ENGAGE LOTO ISOLATION  ->  {defaultTurbineId}",
                impactSummary: $"Engage mechanical & electrical Lock-Out / Tag-Out on {defaultTurbineId}. Turbine will remain parked and isolated until LOTO is cleared.",
                isHighRisk: true),
            "ADD_LOG_NOTE" => new AddLogNoteWindow(snap.TurbineFleet.Turbines, defaultTurbineId),
            "DEBUG_CONTROLS" => new DebugControlsWindow(session, mainViewModel),
            "OT_CONTROLLERS" => new OtControllersWindow(session),
            "OT_CONTROLLER_DETAIL" => new OtControllerDetailWindow(session, string.IsNullOrWhiteSpace(setup?.DialogTargetId) ? PlantControllerIds.SubIedPoi : setup.DialogTargetId.Trim()),
            "FLEET_AUTOMATION" => new FleetAutomationWindow(session),
            "INSPECTION_DETAIL" => CreateInspectionDetailForCapture(session, mainViewModel, snap, setup?.DialogTargetId),
            "REPORTS_DETAIL" => new ReportsDetailWindow(session),
            "SITE_MAP_POPOUT" => new SiteMapPopoutWindow(session, () => defaultTurbineId),
            "SWITCHYARD_ONELINE_POPOUT" => new SwitchyardOneLinePopoutWindow(session),
            "TURBINE_VISUAL_POPOUT" => new TurbineVisualPopoutWindow(session, defaultTurbineId, ParseTurbinePopoutKind(setup?.DialogSubTab)),
            _ => throw new ArgumentException($"Unsupported capture dialogKey '{dialogKey}'.")
        };

        dialog.Owner = mainWindow;
        dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        dialog.ShowActivated = false;
        return dialog;
    }

    public static void ApplyDialogSubTab(Window dialog, string? subTabKey)
    {
        if (string.IsNullOrWhiteSpace(subTabKey))
        {
            return;
        }

        string trimmed = subTabKey.Trim();
        if (dialog is PlantDashboardsWindow dashWin)
        {
            string[] parts = trimmed.Split(':', 2, StringSplitOptions.TrimEntries);
            if (Enum.TryParse<PlantDashboardTab>(parts[0], ignoreCase: true, out var dashTab))
            {
                dashWin.SelectTab(dashTab);
                if (parts.Length == 2 && int.TryParse(parts[1], out int hours) && hours > 0)
                {
                    dashWin.SelectHorizonHours(hours);
                }
                return;
            }
        }

        var namedTab = ScreenshotCalloutOverlay.FindNamedElement(dialog, trimmed);
        if (namedTab is TabItem tabItem)
        {
            tabItem.IsSelected = true;
            return;
        }

        if (int.TryParse(trimmed, out int idx) && idx >= 0)
        {
            var tabControl = FindFirstTabControl(dialog);
            if (tabControl is not null && idx < tabControl.Items.Count)
            {
                tabControl.SelectedIndex = idx;
            }
        }
    }

    private static MapSelectorDialog CreateMapSelectorForCapture(string dataDir, string? mapId)
    {
        var dialog = new MapSelectorDialog(MapCatalogAdapter.DiscoverAvailableMaps(dataDir));
        dialog.SelectMapForCapture(mapId ?? "texas-high-plains");
        return dialog;
    }

    private static InspectionDetailWindow CreateInspectionDetailForCapture(
        ISimulationSessionHost session,
        ScadaMainViewModel mainViewModel,
        ScadaSnapshot snap,
        string? targetId)
    {
        InspectionTrackerRowData? row = null;
        if (!string.IsNullOrWhiteSpace(targetId))
        {
            row = mainViewModel.Inspections
                .FirstOrDefault(r => r.Data.LocationDisplay.Contains(targetId.Trim(), StringComparison.OrdinalIgnoreCase))?.Data;
        }
        row ??= mainViewModel.Inspections.FirstOrDefault(r => r.Data.IsFleetGrouped)?.Data
            ?? mainViewModel.Inspections.FirstOrDefault()?.Data;
        if (row is null)
        {
            var models = MapCatalogAdapter.LoadMapBundle(session.MapId).TurbineModels;
            row = InspectionTrackerCatalog.BuildRows(
                snap,
                Array.Empty<CustomInspectionTracker>(),
                models,
                groupFleetSweeps: true).First();
        }
        return new InspectionDetailWindow(row);
    }

    private static TurbinePopoutKind ParseTurbinePopoutKind(string? subTab) =>
        (subTab ?? string.Empty).Trim().ToUpperInvariant() switch
        {
            "SWITCHING" => TurbinePopoutKind.SwitchingOneLine,
            "POWER_CURVE" => TurbinePopoutKind.PowerCurve,
            _ => TurbinePopoutKind.OrthographicMimic
        };

    private static DispatchPrepopulateRequest? BuildDispatchPrepopulate(string? dialogTargetId, string defaultTurbineId)
    {
        if (string.IsNullOrWhiteSpace(dialogTargetId))
        {
            return new DispatchPrepopulateRequest(
                ResourceType: DispatchResourceType.PLANT_WORKFORCE,
                LocationId: defaultTurbineId);
        }

        string trimmed = dialogTargetId.Trim();
        if (trimmed.StartsWith("EMERGENCY:", StringComparison.OrdinalIgnoreCase))
        {
            string loc = trimmed["EMERGENCY:".Length..].Trim();
            return new DispatchPrepopulateRequest(
                ResourceType: DispatchResourceType.EMERGENCY_SERVICES,
                LocationId: string.IsNullOrWhiteSpace(loc) ? "SITE-WIDE" : loc);
        }

        if (trimmed.StartsWith("CONTRACTOR:", StringComparison.OrdinalIgnoreCase))
        {
            string loc = trimmed["CONTRACTOR:".Length..].Trim();
            return new DispatchPrepopulateRequest(
                ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
                LocationId: string.IsNullOrWhiteSpace(loc) ? defaultTurbineId : loc);
        }

        return new DispatchPrepopulateRequest(
            ResourceType: DispatchResourceType.PLANT_WORKFORCE,
            LocationId: trimmed);
    }

    private static string ResolveSensorId(Contracts.Runtime.ScadaSnapshot snap, string? requestedSensorId)
    {
        var all = ScadaSensorStatusBuilder.BuildAllSensors(snap);
        if (!string.IsNullOrWhiteSpace(requestedSensorId))
        {
            var exact = all.FirstOrDefault(s => string.Equals(s.SensorId, requestedSensorId.Trim(), StringComparison.OrdinalIgnoreCase));
            if (exact is not null)
            {
                return exact.SensorId;
            }

            var partial = all.FirstOrDefault(s => s.SensorId.Contains(requestedSensorId.Trim(), StringComparison.OrdinalIgnoreCase));
            if (partial is not null)
            {
                return partial.SensorId;
            }
        }

        return all.FirstOrDefault(static s => s.SensorId.Contains("OIL-TEMP", StringComparison.OrdinalIgnoreCase))?.SensorId
            ?? all.FirstOrDefault()?.SensorId
            ?? WeatherSensorIds.Met1Anem90;
    }

    private static string ResolveWorkOrderId(Contracts.Runtime.ScadaSnapshot snap, string? requestedWoId)
    {
        var orders = snap.WorkEmergency.WorkOrders ?? Array.Empty<WorkOrderRecord>();
        if (!string.IsNullOrWhiteSpace(requestedWoId))
        {
            var exact = orders.FirstOrDefault(w => string.Equals(w.WorkOrderId, requestedWoId.Trim(), StringComparison.OrdinalIgnoreCase));
            if (exact is not null)
            {
                return exact.WorkOrderId;
            }
        }

        return orders.FirstOrDefault()?.WorkOrderId ?? "WO-DEMO-001";
    }

    private static string ResolveCrewId(Contracts.Runtime.ScadaSnapshot snap, string? requestedCrewId)
    {
        var crews = snap.WorkEmergency.CrewRoster ?? Array.Empty<CrewUnitState>();
        if (!string.IsNullOrWhiteSpace(requestedCrewId))
        {
            var exact = crews.FirstOrDefault(c => string.Equals(c.CrewId, requestedCrewId.Trim(), StringComparison.OrdinalIgnoreCase));
            if (exact is not null)
            {
                return exact.CrewId;
            }
        }

        return crews.FirstOrDefault()?.CrewId ?? "PLT-01";
    }

    private static TabControl? FindFirstTabControl(DependencyObject root)
    {
        if (root is TabControl tc)
        {
            return tc;
        }

        int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var found = FindFirstTabControl(System.Windows.Media.VisualTreeHelper.GetChild(root, i));
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }
}
