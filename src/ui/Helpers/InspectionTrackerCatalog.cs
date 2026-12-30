using System.Globalization;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Runtime;
using WindPark.UI.ViewModels;

namespace WindPark.UI.Helpers;

public enum InspectionDueUrgency
{
    NOMINAL,
    DUE_SOON,
    OVERDUE
}

public sealed record InspectionFleetUnitBreakdown(
    string LocationId,
    string LastTestDisplay,
    string DueDisplay,
    InspectionDueUrgency Urgency,
    double UrgencySortKey,
    string? ActiveWorkOrderSummary);

public sealed record InspectionTrackerRowData(
    string RowKey,
    string LocationDisplay,
    string RawLocationId,
    string Description,
    InspectionTrackerType TrackerType,
    string TypeDisplay,
    string LastTestDisplay,
    string DueDisplay,
    InspectionDueUrgency Urgency,
    double UrgencySortKey,
    double LastTestSortKey,
    bool IsCustom,
    bool IsFleetGrouped,
    bool IsRuntimeCycle,
    string? CustomTrackerId,
    CustomInspectionTracker? CustomTracker,
    string CycleWindowDisplay,
    string? LinkedTemplateId,
    string? LinkedTemplateDisplay,
    string? ActiveWorkOrderSummary,
    string? OperatorNotes,
    DispatchPrepopulateRequest DispatchRequest,
    string? EquipmentDetailTargetId,
    IReadOnlyList<InspectionFleetUnitBreakdown> FleetBreakdown)
{
    public bool Equals(InspectionTrackerRowData? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;
        return string.Equals(RowKey, other.RowKey, StringComparison.Ordinal)
            && string.Equals(LocationDisplay, other.LocationDisplay, StringComparison.Ordinal)
            && string.Equals(RawLocationId, other.RawLocationId, StringComparison.Ordinal)
            && string.Equals(Description, other.Description, StringComparison.Ordinal)
            && TrackerType == other.TrackerType
            && string.Equals(TypeDisplay, other.TypeDisplay, StringComparison.Ordinal)
            && string.Equals(LastTestDisplay, other.LastTestDisplay, StringComparison.Ordinal)
            && string.Equals(DueDisplay, other.DueDisplay, StringComparison.Ordinal)
            && Urgency == other.Urgency
            && UrgencySortKey.Equals(other.UrgencySortKey)
            && LastTestSortKey.Equals(other.LastTestSortKey)
            && IsCustom == other.IsCustom
            && IsFleetGrouped == other.IsFleetGrouped
            && IsRuntimeCycle == other.IsRuntimeCycle
            && string.Equals(CustomTrackerId, other.CustomTrackerId, StringComparison.Ordinal)
            && EqualityComparer<CustomInspectionTracker?>.Default.Equals(CustomTracker, other.CustomTracker)
            && string.Equals(CycleWindowDisplay, other.CycleWindowDisplay, StringComparison.Ordinal)
            && string.Equals(LinkedTemplateId, other.LinkedTemplateId, StringComparison.Ordinal)
            && string.Equals(LinkedTemplateDisplay, other.LinkedTemplateDisplay, StringComparison.Ordinal)
            && string.Equals(ActiveWorkOrderSummary, other.ActiveWorkOrderSummary, StringComparison.Ordinal)
            && string.Equals(OperatorNotes, other.OperatorNotes, StringComparison.Ordinal)
            && EqualityComparer<DispatchPrepopulateRequest>.Default.Equals(DispatchRequest, other.DispatchRequest)
            && string.Equals(EquipmentDetailTargetId, other.EquipmentDetailTargetId, StringComparison.Ordinal)
            && (ReferenceEquals(FleetBreakdown, other.FleetBreakdown)
                || (FleetBreakdown.Count == other.FleetBreakdown.Count && FleetBreakdown.SequenceEqual(other.FleetBreakdown)));
    }

    public override int GetHashCode()
    {
        var hc = new HashCode();
        hc.Add(RowKey, StringComparer.Ordinal);
        hc.Add(LocationDisplay, StringComparer.Ordinal);
        hc.Add(LastTestDisplay, StringComparer.Ordinal);
        hc.Add(DueDisplay, StringComparer.Ordinal);
        hc.Add(Urgency);
        hc.Add(ActiveWorkOrderSummary, StringComparer.Ordinal);
        hc.Add(FleetBreakdown.Count);
        return hc.ToHashCode();
    }
}

/// <summary>
/// Projects strictly player-observable, capability-gated plant inspection &amp; test cycles alongside
/// operator-authored custom trackers for the Inspections tab (BL-065).
/// Pure operator tool: never emits SCADA alarms, notifications, or Chaos-internal fields.
/// </summary>
public static class InspectionTrackerCatalog
{
    public const int DueSoonThresholdDays = 14;
    public const double RuntimeServiceIntervalHours = 720.0;
    public const double RuntimeDueSoonThresholdHours = 108.0; // 15% of 720 hr

    private const int ComplianceCycleDays = 30;
    private const int StandardTestCycleDays = 90;
    private const int YawBrakeServiceCycleDays = 180;

    private static readonly IReadOnlyDictionary<string, string> SingleToFleetSweepMap =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["pw-routine-compliance"] = "pw-fleet-compliance-sweep",
            ["pw-blade-heater-test"] = "pw-fleet-blade-heater-test",
            ["pw-blade-heater-service"] = "pw-fleet-blade-heater-service",
            ["pw-hvac-damper-test"] = "pw-fleet-hvac-damper-test",
            ["pw-yaw-battery-test"] = "pw-fleet-yaw-battery-test",
            ["pw-yaw-brake-service"] = "pw-fleet-yaw-brake-service",
            ["pw-gearbox-full-oil-change"] = "pw-fleet-gearbox-oil-change",
            ["pw-cms-sensor-calibration"] = "pw-fleet-faa-beacon-audit",
            ["ec-blade-drone-inspect"] = "ec-fleet-drone-blade-survey"
        };

    public static string FormatTypeLabel(InspectionTrackerType type) => type switch
    {
        InspectionTrackerType.SAFETY => "Safety",
        InspectionTrackerType.MAINTENANCE => "Maintenance",
        _ => "Other"
    };

    public static IReadOnlyList<InspectionTrackerRowData> BuildRows(
        ScadaSnapshot snapshot,
        IReadOnlyList<CustomInspectionTracker> customTrackers,
        IReadOnlyDictionary<string, TurbineModelPreset> turbineModels,
        bool groupFleetSweeps = false,
        DispatchCatalogPreset? catalog = null)
    {
        var effectiveCatalog = catalog ?? DispatchCatalog.LoadDefault();
        var templatesById = effectiveCatalog.DispatchTypes
            .ToDictionary(static t => t.TemplateId, StringComparer.OrdinalIgnoreCase);

        int currentDay = Math.Max(1, snapshot.WeatherSite.DayNumber);
        var openOrders = (snapshot.WorkEmergency.WorkOrders ?? Array.Empty<WorkOrderRecord>())
            .Where(static w => w.Status is not WorkOrderStatus.COMPLETED
                and not WorkOrderStatus.CANCELLED
                and not WorkOrderStatus.ABORTED_FAILED)
            .ToList();

        var individualRows = new List<InspectionTrackerRowData>();

        // 1. Per-turbine built-in engineered test & compliance cycles (strictly capability-gated; zero ghost rows).
        var orderedTurbines = snapshot.TurbineFleet.Turbines
            .OrderBy(static t => t.TurbineId, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var unit in orderedTurbines)
        {
            turbineModels.TryGetValue(unit.ModelId, out var preset);
            var caps = preset?.EffectiveCapabilities ?? TurbineModelCapabilities.DefaultFor(unit.Archetype);

            // 1a. 30-Day Routine Compliance & Safety Inspection
            int? lastCompDay = unit.LastComplianceInspectionDay != 0 ? unit.LastComplianceInspectionDay : null;
            int compDueRemaining = unit.NextComplianceDueDay - currentDay;
            individualRows.Add(BuildCalendarRow(
                rowKey: $"builtin:{unit.TurbineId}:compliance",
                locationId: unit.TurbineId,
                description: "30-Day Routine Compliance & Safety Inspection",
                type: InspectionTrackerType.SAFETY,
                cycleDays: ComplianceCycleDays,
                cycleWindowDisplay: "30-Day Regulatory Cycle",
                lastCompletedDay: lastCompDay,
                daysUntilDueOverride: compDueRemaining,
                currentDay: currentDay,
                isCustom: false,
                customTracker: null,
                templateId: "pw-routine-compliance",
                controllerModuleId: null,
                notes: $"Routine 30-day compliance inspection for {unit.TurbineId}.",
                equipmentDetailTargetId: unit.TurbineId,
                templatesById: templatesById,
                openOrders: openOrders));

            // 1b. Blade Anti-Ice Heaters (only when hardware is installed)
            if (caps.HasBladeHeaterSystem)
            {
                individualRows.Add(BuildCalendarRow(
                    rowKey: $"builtin:{unit.TurbineId}:blade-heater-test",
                    locationId: unit.TurbineId,
                    description: "Blade Anti-Ice Heater Load Test",
                    type: InspectionTrackerType.MAINTENANCE,
                    cycleDays: StandardTestCycleDays,
                    cycleWindowDisplay: "90-Day Load Test Cycle",
                    lastCompletedDay: unit.BladeHeaterLastCheckedDay,
                    daysUntilDueOverride: null,
                    currentDay: currentDay,
                    isCustom: false,
                    customTracker: null,
                    templateId: "pw-blade-heater-test",
                    controllerModuleId: null,
                    notes: $"Scheduled 90-day blade anti-ice heater load test for {unit.TurbineId}.",
                    equipmentDetailTargetId: unit.TurbineId,
                    templatesById: templatesById,
                    openOrders: openOrders));

                individualRows.Add(BuildRuntimeRow(
                    rowKey: $"builtin:{unit.TurbineId}:blade-heater-service",
                    locationId: unit.TurbineId,
                    description: "Blade Anti-Ice Heater Contactor Service",
                    type: InspectionTrackerType.MAINTENANCE,
                    hoursSinceService: unit.BladeHeaterHoursSinceService,
                    intervalHours: RuntimeServiceIntervalHours,
                    templateId: "pw-blade-heater-service",
                    controllerModuleId: null,
                    notes: $"Blade anti-ice heater 720 hr contactor and element service for {unit.TurbineId}.",
                    equipmentDetailTargetId: unit.TurbineId,
                    templatesById: templatesById,
                    openOrders: openOrders));
            }

            // 1c. Nacelle Active HVAC Chiller & Dampers (only when active HVAC hardware is installed)
            if (caps.NacelleCoolingType == NacelleCoolingType.ACTIVE_HVAC_CHILLER)
            {
                individualRows.Add(BuildCalendarRow(
                    rowKey: $"builtin:{unit.TurbineId}:hvac-test",
                    locationId: unit.TurbineId,
                    description: "Nacelle HVAC Chiller & Damper Test",
                    type: InspectionTrackerType.MAINTENANCE,
                    cycleDays: StandardTestCycleDays,
                    cycleWindowDisplay: "90-Day Functional Test Cycle",
                    lastCompletedDay: unit.HvacLastCheckedDay,
                    daysUntilDueOverride: null,
                    currentDay: currentDay,
                    isCustom: false,
                    customTracker: null,
                    templateId: "pw-hvac-damper-test",
                    controllerModuleId: null,
                    notes: $"Scheduled 90-day nacelle HVAC chiller and damper test for {unit.TurbineId}.",
                    equipmentDetailTargetId: unit.TurbineId,
                    templatesById: templatesById,
                    openOrders: openOrders));

                individualRows.Add(BuildRuntimeRow(
                    rowKey: $"builtin:{unit.TurbineId}:hvac-service",
                    locationId: unit.TurbineId,
                    description: "Nacelle HVAC & Intake Filter Service",
                    type: InspectionTrackerType.MAINTENANCE,
                    hoursSinceService: unit.HvacHoursSinceLastService,
                    intervalHours: RuntimeServiceIntervalHours,
                    templateId: "pw-cooling-filter-service",
                    controllerModuleId: null,
                    notes: $"Nacelle HVAC cooling loop and intake filter service for {unit.TurbineId}.",
                    equipmentDetailTargetId: unit.TurbineId,
                    templatesById: templatesById,
                    openOrders: openOrders));
            }

            // 1d. Storm Yaw Backup Battery (only when model has battery or YAW_BACKUP_BATTERY retrofit installed)
            if (caps.HasYawBackupBattery || unit.HasRetrofit("YAW_BACKUP_BATTERY"))
            {
                individualRows.Add(BuildCalendarRow(
                    rowKey: $"builtin:{unit.TurbineId}:yaw-battery-test",
                    locationId: unit.TurbineId,
                    description: "Storm Yaw Backup Battery Load Test",
                    type: InspectionTrackerType.SAFETY,
                    cycleDays: StandardTestCycleDays,
                    cycleWindowDisplay: "90-Day Load Test Cycle",
                    lastCompletedDay: unit.YawBackupBatteryLastTestedDay,
                    daysUntilDueOverride: null,
                    currentDay: currentDay,
                    isCustom: false,
                    customTracker: null,
                    templateId: "pw-yaw-battery-test",
                    controllerModuleId: null,
                    notes: $"Scheduled 90-day storm yaw backup battery discharge test for {unit.TurbineId}.",
                    equipmentDetailTargetId: unit.TurbineId,
                    templatesById: templatesById,
                    openOrders: openOrders));
            }

            // 1e. 180-Day Yaw Brake & Caliper Maintenance (universal across all turbines; BL-111)
            individualRows.Add(BuildCalendarRow(
                rowKey: $"builtin:{unit.TurbineId}:yaw-brake-service",
                locationId: unit.TurbineId,
                description: "Yaw Brake & Caliper Maintenance",
                type: InspectionTrackerType.MAINTENANCE,
                cycleDays: YawBrakeServiceCycleDays,
                cycleWindowDisplay: "180-Day Maintenance Cycle",
                lastCompletedDay: unit.SafeTelemetry.YawBrakeLastServicedDay,
                daysUntilDueOverride: null,
                currentDay: currentDay,
                isCustom: false,
                customTracker: null,
                templateId: "pw-yaw-brake-service",
                controllerModuleId: TurbineControllerIds.For(unit.TurbineId).PlcYawn,
                notes: $"Scheduled 180-day yaw brake caliper pad and clearance service for {unit.TurbineId}.",
                equipmentDetailTargetId: unit.TurbineId,
                templatesById: templatesById,
                openOrders: openOrders));

            // 1f. BL-114: Gearbox Full Oil Change (geared models only; 360d auto-extended to 540d with CMS oil debris filtration)
            if (unit.Archetype != DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS)
            {
                bool hasOilCms = caps.HasOilDebrisMonitor || unit.HasRetrofit("OIL_DEBRIS_CMS");
                int oilCycleDays = hasOilCms ? 540 : 360;
                individualRows.Add(BuildCalendarRow(
                    rowKey: $"builtin:{unit.TurbineId}:gearbox-full-oil-change",
                    locationId: unit.TurbineId,
                    description: "Gearbox Full Oil Change",
                    type: InspectionTrackerType.MAINTENANCE,
                    cycleDays: oilCycleDays,
                    cycleWindowDisplay: hasOilCms ? "18-Month Cycle (CMS Extended)" : "12-Month Service Cycle",
                    lastCompletedDay: unit.LastGearboxOilChangeDay,
                    daysUntilDueOverride: null,
                    currentDay: currentDay,
                    isCustom: false,
                    customTracker: null,
                    templateId: "pw-gearbox-full-oil-change",
                    controllerModuleId: TurbineControllerIds.For(unit.TurbineId).IoDrvt,
                    notes: $"Full synthetic gearbox oil change for {unit.TurbineId} ({(hasOilCms ? "540-day CMS-extended" : "360-day")} interval).",
                    equipmentDetailTargetId: unit.TurbineId,
                    templatesById: templatesById,
                    openOrders: openOrders));
            }

            // 1g. BL-114: Pitch Bearing Full-Stroke Exercise Cycle (remote SCADA Pitch Exercise resets timer)
            individualRows.Add(BuildCalendarRow(
                rowKey: $"builtin:{unit.TurbineId}:pitch-bearing-exercise",
                locationId: unit.TurbineId,
                description: "Pitch Bearing Full-Stroke Exercise Cycle",
                type: InspectionTrackerType.MAINTENANCE,
                cycleDays: 30,
                cycleWindowDisplay: "30-Day Exercise Cycle (Remote SCADA)",
                lastCompletedDay: unit.LastPitchExerciseDay,
                daysUntilDueOverride: null,
                currentDay: currentDay,
                isCustom: false,
                customTracker: null,
                templateId: null,
                controllerModuleId: TurbineControllerIds.For(unit.TurbineId).PlcPtch,
                notes: $"Trigger remote SCADA Pitch Exercise on {unit.TurbineId} (Drivetrain & Bearings tab) to redistribute grease and reset timer.",
                equipmentDetailTargetId: unit.TurbineId,
                templatesById: templatesById,
                openOrders: openOrders));
        }

        // 2. Balance-of-Plant Backup Diesel Generator (GEN-001) — capability-gated on IsDieselBuilt
        var plant = snapshot.PlantBessGrid;
        if (plant.IsDieselBuilt)
        {
            individualRows.Add(BuildCalendarRow(
                rowKey: "builtin:GEN-001:diesel-load-test",
                locationId: "GEN-001",
                description: "Backup Diesel Generator Load Test",
                type: InspectionTrackerType.SAFETY,
                cycleDays: StandardTestCycleDays,
                cycleWindowDisplay: "90-Day Exercise & Load Test Cycle",
                lastCompletedDay: plant.DieselLastTestDay,
                daysUntilDueOverride: null,
                currentDay: currentDay,
                isCustom: false,
                customTracker: null,
                templateId: "pw-diesel-gen-test",
                controllerModuleId: PlantControllerIds.GenRtuAux,
                notes: "Scheduled 90-day backup diesel generator exercise load test.",
                equipmentDetailTargetId: "GEN-001",
                templatesById: templatesById,
                openOrders: openOrders));

            individualRows.Add(BuildRuntimeRow(
                rowKey: "builtin:GEN-001:diesel-service",
                locationId: "GEN-001",
                description: "Backup Diesel Generator Service & Oil Change",
                type: InspectionTrackerType.MAINTENANCE,
                hoursSinceService: plant.DieselHoursSinceLastService,
                intervalHours: DispatchPricingPolicy.DieselServiceIntervalHours,
                templateId: "pw-diesel-gen-service",
                controllerModuleId: PlantControllerIds.GenRtuAux,
                notes: "Backup diesel 720 hr continuous runtime service and oil/filter change.",
                equipmentDetailTargetId: "GEN-001",
                templatesById: templatesById,
                openOrders: openOrders));
        }

        // 3. Operator-authored custom trackers
        foreach (var custom in customTrackers)
        {
            individualRows.Add(BuildCalendarRow(
                rowKey: $"custom:{custom.TrackerId}",
                locationId: custom.LocationId,
                description: custom.Description,
                type: custom.Type,
                cycleDays: custom.IntervalDays,
                cycleWindowDisplay: $"{custom.IntervalDays}-Day Operator Cycle",
                lastCompletedDay: custom.LastCompletedDay,
                daysUntilDueOverride: null,
                currentDay: currentDay,
                isCustom: true,
                customTracker: custom,
                templateId: custom.LinkedTemplateId,
                controllerModuleId: null,
                notes: custom.Notes ?? $"Operator inspection tracker ({custom.TrackerId}): {custom.Description}",
                equipmentDetailTargetId: custom.LocationId.StartsWith("TUR-", StringComparison.OrdinalIgnoreCase)
                    ? custom.LocationId
                    : (string.Equals(custom.LocationId, "SUB-001", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(custom.LocationId, "BES-001", StringComparison.OrdinalIgnoreCase)
                            ? custom.LocationId
                            : null),
                templatesById: templatesById,
                openOrders: openOrders));
        }

        List<InspectionTrackerRowData> finalRows = groupFleetSweeps
            ? CollapseFleetSweepGroups(individualRows, templatesById, openOrders)
            : individualRows;

        return finalRows
            .OrderBy(static r => r.UrgencySortKey)
            .ThenBy(static r => r.LocationDisplay, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static r => r.Description, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static IReadOnlyList<DispatchOrderTemplate> GetEligibleTemplatesForLocation(
        string? locationId,
        SiteAccessMode siteAccessMode,
        DispatchCatalogPreset? catalog = null)
    {
        var effectiveCatalog = catalog ?? DispatchCatalog.LoadDefault();
        var siteTemplates = DispatchCatalog.GetTemplatesForSiteMode(siteAccessMode, effectiveCatalog);

        bool isSiteWide = string.IsNullOrWhiteSpace(locationId)
            || string.Equals(locationId, "SITE-WIDE", StringComparison.OrdinalIgnoreCase)
            || string.Equals(locationId, "PLANT-WIDE", StringComparison.OrdinalIgnoreCase);

        if (isSiteWide)
        {
            return siteTemplates
                .Where(static t => t.ResourceType != DispatchResourceType.EMERGENCY_SERVICES
                    && t.EffectiveAllowedTiers.Contains(DispatchTargetTier.PLANT_WIDE)
                    && !string.Equals(t.TemplateId, "pw-plant-emergency-safety-inspection", StringComparison.OrdinalIgnoreCase))
                .OrderBy(static t => t.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        SiteLocationCategory category = ResolveLocationCategory(locationId!, effectiveCatalog);
        return siteTemplates
            .Where(t => t.ResourceType != DispatchResourceType.EMERGENCY_SERVICES
                && (t.EffectiveAllowedTiers.Contains(DispatchTargetTier.ASSET_LOCATION)
                    || t.EffectiveAllowedTiers.Contains(DispatchTargetTier.CONTROLLER_SUBSYSTEM))
                && t.AllowedLocationCategories.Contains(category)
                && !string.Equals(t.TemplateId, "ec-turbine-oem-retrofit", StringComparison.OrdinalIgnoreCase))
            .OrderBy(static t => t.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static (InspectionTrackerType Type, int IntervalDays) SuggestDefaultsForTemplate(DispatchOrderTemplate template)
    {
        string id = template.TemplateId;
        if (id.Contains("compliance", StringComparison.OrdinalIgnoreCase)
            || id.Contains("safety", StringComparison.OrdinalIgnoreCase)
            || id.Contains("security", StringComparison.OrdinalIgnoreCase)
            || id.Contains("beacon", StringComparison.OrdinalIgnoreCase)
            || id.Contains("cms", StringComparison.OrdinalIgnoreCase))
        {
            return (InspectionTrackerType.SAFETY, 30);
        }

        if (id.Contains("diesel-gen-test", StringComparison.OrdinalIgnoreCase)
            || id.Contains("yaw-battery", StringComparison.OrdinalIgnoreCase))
        {
            return (InspectionTrackerType.SAFETY, 90);
        }

        if (id.Contains("oil", StringComparison.OrdinalIgnoreCase)
            || id.Contains("gearbox", StringComparison.OrdinalIgnoreCase))
        {
            return (InspectionTrackerType.MAINTENANCE, 60);
        }

        if (id.Contains("yaw-brake", StringComparison.OrdinalIgnoreCase))
        {
            return (InspectionTrackerType.MAINTENANCE, YawBrakeServiceCycleDays);
        }

        if (id.Contains("drone", StringComparison.OrdinalIgnoreCase)
            || id.Contains("heater", StringComparison.OrdinalIgnoreCase)
            || id.Contains("hvac", StringComparison.OrdinalIgnoreCase)
            || id.Contains("service", StringComparison.OrdinalIgnoreCase)
            || id.Contains("grounds", StringComparison.OrdinalIgnoreCase)
            || id.Contains("patrol", StringComparison.OrdinalIgnoreCase))
        {
            return (InspectionTrackerType.MAINTENANCE, 90);
        }

        return (InspectionTrackerType.MAINTENANCE, 60);
    }

    private static SiteLocationCategory ResolveLocationCategory(string locationId, DispatchCatalogPreset catalog)
    {
        if (locationId.StartsWith("TUR-", StringComparison.OrdinalIgnoreCase))
        {
            return SiteLocationCategory.TURBINE;
        }

        if (locationId.StartsWith("BES-", StringComparison.OrdinalIgnoreCase))
        {
            return SiteLocationCategory.ELECTRICAL_SYSTEM;
        }

        var match = catalog.Locations.FirstOrDefault(l =>
            string.Equals(l.LocationId, locationId, StringComparison.OrdinalIgnoreCase));
        return match?.Category ?? SiteLocationCategory.GROUNDS_INFRASTRUCTURE;
    }

    private static InspectionTrackerRowData BuildCalendarRow(
        string rowKey,
        string locationId,
        string description,
        InspectionTrackerType type,
        int cycleDays,
        string cycleWindowDisplay,
        int? lastCompletedDay,
        int? daysUntilDueOverride,
        int currentDay,
        bool isCustom,
        CustomInspectionTracker? customTracker,
        string? templateId,
        string? controllerModuleId,
        string? notes,
        string? equipmentDetailTargetId,
        IReadOnlyDictionary<string, DispatchOrderTemplate> templatesById,
        IReadOnlyList<WorkOrderRecord> openOrders)
    {
        int clampedCycle = Math.Max(1, cycleDays);
        string lastTestDisplay;
        double lastTestSortKey;
        int daysUntilDue;

        if (!lastCompletedDay.HasValue)
        {
            lastTestDisplay = "Never";
            lastTestSortKey = 999_999.0;
            daysUntilDue = daysUntilDueOverride ?? 0;
        }
        else
        {
            int elapsed = Math.Max(0, currentDay - lastCompletedDay.Value);
            lastTestDisplay = elapsed == 0 ? "Today" : $"{elapsed}d ago";
            lastTestSortKey = elapsed;
            daysUntilDue = daysUntilDueOverride ?? (clampedCycle - elapsed);
        }

        string dueDisplay;
        InspectionDueUrgency urgency;
        if (daysUntilDue < 0)
        {
            dueDisplay = $"Overdue {-daysUntilDue}d";
            urgency = InspectionDueUrgency.OVERDUE;
        }
        else if (daysUntilDue == 0)
        {
            dueDisplay = "Due Today";
            urgency = InspectionDueUrgency.DUE_SOON;
        }
        else if (daysUntilDue <= DueSoonThresholdDays)
        {
            dueDisplay = $"{daysUntilDue}d";
            urgency = InspectionDueUrgency.DUE_SOON;
        }
        else
        {
            dueDisplay = $"{daysUntilDue}d";
            urgency = InspectionDueUrgency.NOMINAL;
        }

        templatesById.TryGetValue(templateId ?? string.Empty, out var template);
        var activeWo = FindMatchingOpenWorkOrder(locationId, templateId, openOrders);
        var dispatchReq = BuildDispatchRequest(locationId, template, controllerModuleId, notes);

        return new InspectionTrackerRowData(
            RowKey: rowKey,
            LocationDisplay: locationId,
            RawLocationId: locationId,
            Description: description,
            TrackerType: type,
            TypeDisplay: FormatTypeLabel(type),
            LastTestDisplay: lastTestDisplay,
            DueDisplay: dueDisplay,
            Urgency: urgency,
            UrgencySortKey: daysUntilDue,
            LastTestSortKey: lastTestSortKey,
            IsCustom: isCustom,
            IsFleetGrouped: false,
            IsRuntimeCycle: false,
            CustomTrackerId: customTracker?.TrackerId,
            CustomTracker: customTracker,
            CycleWindowDisplay: cycleWindowDisplay,
            LinkedTemplateId: template?.TemplateId ?? templateId,
            LinkedTemplateDisplay: template?.DisplayName,
            ActiveWorkOrderSummary: activeWo is not null ? $"{activeWo.WorkOrderId} ({FormatShortOrderStatus(activeWo.Status)})" : null,
            OperatorNotes: notes,
            DispatchRequest: dispatchReq,
            EquipmentDetailTargetId: equipmentDetailTargetId,
            FleetBreakdown: Array.Empty<InspectionFleetUnitBreakdown>());
    }

    private static InspectionTrackerRowData BuildRuntimeRow(
        string rowKey,
        string locationId,
        string description,
        InspectionTrackerType type,
        double hoursSinceService,
        double intervalHours,
        string templateId,
        string? controllerModuleId,
        string? notes,
        string? equipmentDetailTargetId,
        IReadOnlyDictionary<string, DispatchOrderTemplate> templatesById,
        IReadOnlyList<WorkOrderRecord> openOrders)
    {
        double safeInterval = Math.Max(1.0, intervalHours);
        double safeRun = Math.Max(0.0, hoursSinceService);
        double remaining = safeInterval - safeRun;

        string lastTestDisplay = safeRun < 0.05
            ? "0 hr run"
            : string.Create(CultureInfo.InvariantCulture, $"{safeRun:F0} hr run");

        string dueDisplay;
        InspectionDueUrgency urgency;
        if (remaining <= 0.0)
        {
            dueDisplay = "Service Due";
            urgency = InspectionDueUrgency.OVERDUE;
        }
        else if (remaining <= RuntimeDueSoonThresholdHours)
        {
            dueDisplay = string.Create(CultureInfo.InvariantCulture, $"{remaining:F0} hr left");
            urgency = InspectionDueUrgency.DUE_SOON;
        }
        else
        {
            dueDisplay = string.Create(CultureInfo.InvariantCulture, $"{remaining:F0} hr left");
            urgency = InspectionDueUrgency.NOMINAL;
        }

        // Normalize remaining runtime onto a ~90-day scale so service-due / near-due runtime items
        // sort naturally alongside 30d/90d calendar items without overshadowing truly urgent calendar dates.
        double normalizedUrgencyKey = remaining <= 0.0
            ? -Math.Max(1.0, Math.Abs(remaining) / 24.0)
            : (remaining / safeInterval) * 90.0;

        templatesById.TryGetValue(templateId, out var template);
        var activeWo = FindMatchingOpenWorkOrder(locationId, templateId, openOrders);
        var dispatchReq = BuildDispatchRequest(locationId, template, controllerModuleId, notes);

        return new InspectionTrackerRowData(
            RowKey: rowKey,
            LocationDisplay: locationId,
            RawLocationId: locationId,
            Description: description,
            TrackerType: type,
            TypeDisplay: FormatTypeLabel(type),
            LastTestDisplay: lastTestDisplay,
            DueDisplay: dueDisplay,
            Urgency: urgency,
            UrgencySortKey: normalizedUrgencyKey,
            LastTestSortKey: safeRun,
            IsCustom: false,
            IsFleetGrouped: false,
            IsRuntimeCycle: true,
            CustomTrackerId: null,
            CustomTracker: null,
            CycleWindowDisplay: $"{safeInterval:F0} hr Runtime Service Window",
            LinkedTemplateId: template?.TemplateId ?? templateId,
            LinkedTemplateDisplay: template?.DisplayName,
            ActiveWorkOrderSummary: activeWo is not null ? $"{activeWo.WorkOrderId} ({FormatShortOrderStatus(activeWo.Status)})" : null,
            OperatorNotes: notes,
            DispatchRequest: dispatchReq,
            EquipmentDetailTargetId: equipmentDetailTargetId,
            FleetBreakdown: Array.Empty<InspectionFleetUnitBreakdown>());
    }

    private static List<InspectionTrackerRowData> CollapseFleetSweepGroups(
        List<InspectionTrackerRowData> rows,
        IReadOnlyDictionary<string, DispatchOrderTemplate> templatesById,
        IReadOnlyList<WorkOrderRecord> openOrders)
    {
        var result = new List<InspectionTrackerRowData>();
        var groupable = new List<InspectionTrackerRowData>();

        foreach (var row in rows)
        {
            // Only built-in per-turbine rows with a matching fleet-sweep template collapse into FLEET groups.
            // Custom rows remain individually inspectable/editable.
            if (!row.IsCustom
                && row.RawLocationId.StartsWith("TUR-", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(row.LinkedTemplateId)
                && SingleToFleetSweepMap.ContainsKey(row.LinkedTemplateId))
            {
                groupable.Add(row);
            }
            else
            {
                result.Add(row);
            }
        }

        foreach (var grp in groupable.GroupBy(static r => r.LinkedTemplateId!, StringComparer.OrdinalIgnoreCase))
        {
            var members = grp
                .OrderBy(static r => r.UrgencySortKey)
                .ThenBy(static r => r.RawLocationId, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (members.Count <= 1)
            {
                result.AddRange(members);
                continue;
            }

            var mostUrgent = members[0];
            string fleetTemplateId = SingleToFleetSweepMap[grp.Key];
            templatesById.TryGetValue(fleetTemplateId, out var fleetTemplate);

            var activeFleetWo = FindMatchingOpenWorkOrder("SITE-WIDE", fleetTemplateId, openOrders);
            int activeUnitCount = members.Count(static m => !string.IsNullOrWhiteSpace(m.ActiveWorkOrderSummary));
            string? activeSummary = activeFleetWo is not null
                ? $"{activeFleetWo.WorkOrderId} ({FormatShortOrderStatus(activeFleetWo.Status)})"
                : (activeUnitCount > 0 ? $"{activeUnitCount} unit order(s) active" : null);

            var breakdown = members
                .Select(static m => new InspectionFleetUnitBreakdown(
                    LocationId: m.RawLocationId,
                    LastTestDisplay: m.LastTestDisplay,
                    DueDisplay: m.DueDisplay,
                    Urgency: m.Urgency,
                    UrgencySortKey: m.UrgencySortKey,
                    ActiveWorkOrderSummary: m.ActiveWorkOrderSummary))
                .ToList();

            var fleetDispatch = BuildDispatchRequest(
                locationId: "SITE-WIDE",
                template: fleetTemplate,
                controllerModuleId: null,
                notes: $"Fleet-wide sweep covering {members.Count} turbine(s): {mostUrgent.Description}.");

            result.Add(new InspectionTrackerRowData(
                RowKey: $"fleet:{grp.Key}",
                LocationDisplay: $"FLEET ({members.Count})",
                RawLocationId: "SITE-WIDE",
                Description: mostUrgent.Description,
                TrackerType: mostUrgent.TrackerType,
                TypeDisplay: mostUrgent.TypeDisplay,
                LastTestDisplay: mostUrgent.LastTestDisplay,
                DueDisplay: mostUrgent.DueDisplay,
                Urgency: mostUrgent.Urgency,
                UrgencySortKey: mostUrgent.UrgencySortKey,
                LastTestSortKey: mostUrgent.LastTestSortKey,
                IsCustom: false,
                IsFleetGrouped: true,
                IsRuntimeCycle: mostUrgent.IsRuntimeCycle,
                CustomTrackerId: null,
                CustomTracker: null,
                CycleWindowDisplay: $"{mostUrgent.CycleWindowDisplay} ({members.Count} eligible turbines)",
                LinkedTemplateId: fleetTemplate?.TemplateId ?? fleetTemplateId,
                LinkedTemplateDisplay: fleetTemplate?.DisplayName ?? mostUrgent.LinkedTemplateDisplay,
                ActiveWorkOrderSummary: activeSummary,
                OperatorNotes: $"Earliest due unit: {mostUrgent.RawLocationId} ({mostUrgent.DueDisplay}).",
                DispatchRequest: fleetDispatch,
                EquipmentDetailTargetId: null,
                FleetBreakdown: breakdown));
        }

        return result;
    }

    private static DispatchPrepopulateRequest BuildDispatchRequest(
        string locationId,
        DispatchOrderTemplate? template,
        string? controllerModuleId,
        string? notes)
    {
        bool isSiteWide = string.Equals(locationId, "SITE-WIDE", StringComparison.OrdinalIgnoreCase)
            || string.Equals(locationId, "PLANT-WIDE", StringComparison.OrdinalIgnoreCase);

        DispatchTargetTier tier = isSiteWide
            ? DispatchTargetTier.PLANT_WIDE
            : (!string.IsNullOrWhiteSpace(controllerModuleId)
                ? DispatchTargetTier.CONTROLLER_SUBSYSTEM
                : DispatchTargetTier.ASSET_LOCATION);

        DispatchResponderGroup? responder = template?.EffectiveResponderGroup;

        return new DispatchPrepopulateRequest(
            ResourceType: template?.ResourceType,
            TemplateId: template?.TemplateId,
            LocationId: isSiteWide ? "SITE-WIDE" : locationId,
            Priority: DispatchPriority.SCHEDULE,
            ScheduledLeadDays: DispatchPricingPolicy.MinScheduledLeadDays,
            OperatorNotes: notes,
            TargetSensorId: null,
            TargetTier: tier,
            TargetControllerModuleId: controllerModuleId,
            ResponderGroup: responder,
            SourceContextBadge: "From Inspection & Test Tracker");
    }

    private static WorkOrderRecord? FindMatchingOpenWorkOrder(
        string locationId,
        string? templateId,
        IReadOnlyList<WorkOrderRecord> openOrders)
    {
        if (string.IsNullOrWhiteSpace(templateId))
        {
            return null;
        }

        bool isSiteWide = string.Equals(locationId, "SITE-WIDE", StringComparison.OrdinalIgnoreCase)
            || string.Equals(locationId, "PLANT-WIDE", StringComparison.OrdinalIgnoreCase);

        return openOrders.FirstOrDefault(w =>
            string.Equals(w.TemplateId, templateId, StringComparison.OrdinalIgnoreCase)
            && (isSiteWide
                ? (w.IsMasterWorkOrder || string.Equals(w.TargetEntityId, "SITE-WIDE", StringComparison.OrdinalIgnoreCase))
                : string.Equals(w.TargetEntityId, locationId, StringComparison.OrdinalIgnoreCase)));
    }

    private static string FormatShortOrderStatus(WorkOrderStatus status) => status switch
    {
        WorkOrderStatus.SCHEDULED => "Scheduled",
        WorkOrderStatus.QUEUED => "Queued",
        WorkOrderStatus.STAGING => "Staging",
        WorkOrderStatus.EN_ROUTE_STAGING => "En Route",
        WorkOrderStatus.LOTO_ISOLATION => "Awaiting LOTO",
        WorkOrderStatus.WAITING_OFFLINE_WINDOW => "Awaiting LOTO",
        WorkOrderStatus.WAITING_WEATHER_GATE => "Weather Hold",
        WorkOrderStatus.IN_PROGRESS => "In Progress",
        WorkOrderStatus.DEMOBILIZING => "Demobilizing",
        WorkOrderStatus.RETURNING => "Returning",
        WorkOrderStatus.EMERGENCY_HOLD => "Emergency Hold",
        _ => status.ToString()
    };
}
