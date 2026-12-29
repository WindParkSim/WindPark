using WindPark.Adapters.CommandRouter;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Runtime;
using WindPark.UI.Helpers;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class InspectionTrackerTests
{
    [Fact]
    public void BuiltInCatalog_StrictlyCapabilityGated_ZeroGhostRows_AndUnlocksRetrofit()
    {
        var basicCaps = new TurbineModelCapabilities(
            NacelleCoolingType: NacelleCoolingType.PASSIVE_VENT,
            HasBladeHeaterSystem: false,
            HasYawBackupBattery: false);
        var loadedCaps = new TurbineModelCapabilities(
            NacelleCoolingType: NacelleCoolingType.ACTIVE_HVAC_CHILLER,
            HasBladeHeaterSystem: true,
            HasYawBackupBattery: false);

        var models = new Dictionary<string, TurbineModelPreset>(StringComparer.OrdinalIgnoreCase)
        {
            ["basic-2mw"] = BuildModelPreset("basic-2mw", basicCaps),
            ["loaded-4mw"] = BuildModelPreset("loaded-4mw", loadedCaps)
        };

        var t1 = BuildTurbine("TUR-001", "basic-2mw", lastCompDay: 1, nextCompDue: 30);
        var t2 = BuildTurbine("TUR-002", "loaded-4mw", lastCompDay: 5, nextCompDue: 35,
            installedRetrofits: ["YAW_BACKUP_BATTERY"]);

        var snap = BuildSnapshot(dayNumber: 20, turbines: [t1, t2]);
        var rows = InspectionTrackerCatalog.BuildRows(snap, Array.Empty<CustomInspectionTracker>(), models);

        // TUR-001 (no heaters, no active HVAC, no yaw battery): compliance + yaw brake + geared oil change + pitch exercise (BL-114)
        var t1Rows = rows.Where(r => r.RawLocationId == "TUR-001").ToList();
        Assert.Equal(4, t1Rows.Count);
        Assert.Contains(t1Rows, r => r.LinkedTemplateId == "pw-routine-compliance");
        var yawBrakeRow = Assert.Single(t1Rows, r => r.LinkedTemplateId == "pw-yaw-brake-service");
        Assert.Equal("180-Day Maintenance Cycle", yawBrakeRow.CycleWindowDisplay);
        Assert.Contains(t1Rows, r => r.LinkedTemplateId == "pw-gearbox-full-oil-change");
        var pitchExRow = Assert.Single(t1Rows, r => r.RowKey == "builtin:TUR-001:pitch-bearing-exercise");
        Assert.Null(pitchExRow.LinkedTemplateId);
        Assert.Equal(DispatchTargetTier.CONTROLLER_SUBSYSTEM, yawBrakeRow.DispatchRequest.TargetTier);
        Assert.Equal("TUR-001-PLC-YAWN", yawBrakeRow.DispatchRequest.TargetControllerModuleId);

        // TUR-002 (heaters + active HVAC + retrofitted yaw battery): all 9 per-turbine built-in rows (incl. BL-114)
        var t2Rows = rows.Where(r => r.RawLocationId == "TUR-002").ToList();
        Assert.Equal(9, t2Rows.Count);
        Assert.Contains(t2Rows, r => r.LinkedTemplateId == "pw-routine-compliance");
        Assert.Contains(t2Rows, r => r.LinkedTemplateId == "pw-blade-heater-test");
        Assert.Contains(t2Rows, r => r.LinkedTemplateId == "pw-blade-heater-service");
        Assert.Contains(t2Rows, r => r.LinkedTemplateId == "pw-hvac-damper-test");
        Assert.Contains(t2Rows, r => r.LinkedTemplateId == "pw-cooling-filter-service");
        Assert.Contains(t2Rows, r => r.LinkedTemplateId == "pw-yaw-battery-test");
        Assert.Contains(t2Rows, r => r.LinkedTemplateId == "pw-yaw-brake-service");

        // GEN-001 includes Backup Diesel Load Test + Backup Diesel Service when built
        var genRows = rows.Where(r => r.RawLocationId == "GEN-001").ToList();
        Assert.Equal(2, genRows.Count);
        var dieselTest = genRows.Single(r => r.LinkedTemplateId == "pw-diesel-gen-test");
        Assert.Equal(DispatchTargetTier.CONTROLLER_SUBSYSTEM, dieselTest.DispatchRequest.TargetTier);
        Assert.Equal("GEN-001-RTU-AUX", dieselTest.DispatchRequest.TargetControllerModuleId);
        Assert.Equal(DispatchPriority.SCHEDULE, dieselTest.DispatchRequest.Priority);
    }

    [Fact]
    public void CalendarAndRuntimeFormatting_UrgencySorting_AndActiveWorkOrderDetection()
    {
        var loadedCaps = new TurbineModelCapabilities(
            NacelleCoolingType: NacelleCoolingType.ACTIVE_HVAC_CHILLER,
            HasBladeHeaterSystem: true,
            HasYawBackupBattery: true);
        var models = new Dictionary<string, TurbineModelPreset>(StringComparer.OrdinalIgnoreCase)
        {
            ["loaded-4mw"] = BuildModelPreset("loaded-4mw", loadedCaps)
        };

        // Day 40: TUR-001 compliance overdue by 5d, blade heater checked today, heater runtime 730h (Service Due)
        var t1 = BuildTurbine(
            "TUR-001", "loaded-4mw",
            lastCompDay: 5, nextCompDue: 35,
            bladeHeaterLastCheckedDay: 40,
            bladeHeaterHoursSinceService: 730.0,
            hvacLastCheckedDay: 10,
            hvacHoursSinceLastService: 650.0, // 70 hr left -> DUE_SOON
            yawBatteryLastTestedDay: 1);

        var openWo = new WorkOrderRecord(
            WorkOrderId: "WO-INS-COMP-TUR-001-001",
            TargetEntityId: "TUR-001",
            TargetSubsystem: WorkOrderSubsystem.YAW_TOWER_NACELLE,
            WorkType: WorkOrderType.ROUTINE_COMPLIANCE,
            SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
            Status: WorkOrderStatus.SCHEDULED,
            RequiresLoto: true,
            RemainingWorkTicks: 120,
            EstimatedCostUsd: 450,
            TemplateId: "pw-routine-compliance");

        var customNever = new CustomInspectionTracker(
            TrackerId: "INSP-001",
            LocationId: "GAT-001",
            Description: "South Gate Lock & Latch Check",
            Type: InspectionTrackerType.OTHER,
            IntervalDays: 30,
            LastCompletedDay: null,
            LinkedTemplateId: null,
            Notes: "Verify padlock seal");

        var snap = BuildSnapshot(dayNumber: 40, turbines: [t1], workOrders: [openWo], dieselLastTestDay: 1, dieselHoursSinceService: 100.0);
        var rows = InspectionTrackerCatalog.BuildRows(snap, [customNever], models);

        var compRow = rows.Single(r => r.RowKey == "builtin:TUR-001:compliance");
        Assert.Equal("35d ago", compRow.LastTestDisplay);
        Assert.Equal("Overdue 5d", compRow.DueDisplay);
        Assert.Equal(InspectionDueUrgency.OVERDUE, compRow.Urgency);
        Assert.Contains("WO-INS-COMP-TUR-001-001", compRow.ActiveWorkOrderSummary);

        var htrTestRow = rows.Single(r => r.RowKey == "builtin:TUR-001:blade-heater-test");
        Assert.Equal("Today", htrTestRow.LastTestDisplay);
        Assert.Equal("90d", htrTestRow.DueDisplay);
        Assert.Equal(InspectionDueUrgency.NOMINAL, htrTestRow.Urgency);

        var htrSvcRow = rows.Single(r => r.RowKey == "builtin:TUR-001:blade-heater-service");
        Assert.Equal("730 hr run", htrSvcRow.LastTestDisplay);
        Assert.Equal("Service Due", htrSvcRow.DueDisplay);
        Assert.Equal(InspectionDueUrgency.OVERDUE, htrSvcRow.Urgency);

        var hvacSvcRow = rows.Single(r => r.RowKey == "builtin:TUR-001:hvac-service");
        Assert.Equal("650 hr run", hvacSvcRow.LastTestDisplay);
        Assert.Equal("70 hr left", hvacSvcRow.DueDisplay);
        Assert.Equal(InspectionDueUrgency.DUE_SOON, hvacSvcRow.Urgency);

        var customRow = rows.Single(r => r.RowKey == "custom:INSP-001");
        Assert.Equal("Never", customRow.LastTestDisplay);
        Assert.Equal("Due Today", customRow.DueDisplay);
        Assert.Equal(InspectionDueUrgency.DUE_SOON, customRow.Urgency);
        Assert.Equal("GAT-001", customRow.DispatchRequest.LocationId);
        Assert.Null(customRow.DispatchRequest.TemplateId);
        Assert.Equal("Verify padlock seal", customRow.DispatchRequest.OperatorNotes);

        // Overdue items MUST sort ahead of Due Today and Nominal items
        Assert.True(rows.ToList().IndexOf(compRow) < rows.ToList().IndexOf(customRow));
        Assert.True(rows.ToList().IndexOf(customRow) < rows.ToList().IndexOf(htrTestRow));

        // Copywriter invariant: zero em-dashes in any generated text
        foreach (var r in rows)
        {
            Assert.DoesNotContain("\u2014", r.Description);
            Assert.DoesNotContain("\u2014", r.CycleWindowDisplay);
            Assert.DoesNotContain("\u2014", r.OperatorNotes ?? string.Empty);
        }
    }

    [Fact]
    public void GroupFleetSweeps_CollapsesPerTurbineCycles_IntoEarliestDueFleetRowWithSweepDispatch()
    {
        var basicCaps = new TurbineModelCapabilities(
            NacelleCoolingType: NacelleCoolingType.PASSIVE_VENT,
            HasBladeHeaterSystem: false,
            HasYawBackupBattery: false);
        var models = new Dictionary<string, TurbineModelPreset>(StringComparer.OrdinalIgnoreCase)
        {
            ["basic-2mw"] = BuildModelPreset("basic-2mw", basicCaps)
        };

        var t1 = BuildTurbine("TUR-001", "basic-2mw", lastCompDay: 15, nextCompDue: 45);
        var t2 = BuildTurbine("TUR-002", "basic-2mw", lastCompDay: 1, nextCompDue: 28); // Overdue 2d at Day 30
        var t3 = BuildTurbine("TUR-003", "basic-2mw", lastCompDay: 10, nextCompDue: 40);

        var snap = BuildSnapshot(dayNumber: 30, turbines: [t1, t2, t3]);
        var grouped = InspectionTrackerCatalog.BuildRows(snap, Array.Empty<CustomInspectionTracker>(), models, groupFleetSweeps: true);

        var fleetComp = grouped.Single(r => r.RowKey == "fleet:pw-routine-compliance");
        Assert.True(fleetComp.IsFleetGrouped);
        Assert.Equal("FLEET (3)", fleetComp.LocationDisplay);
        Assert.Equal("Overdue 2d", fleetComp.DueDisplay);
        Assert.Equal(InspectionDueUrgency.OVERDUE, fleetComp.Urgency);
        Assert.Equal(3, fleetComp.FleetBreakdown.Count);
        Assert.Equal("TUR-002", fleetComp.FleetBreakdown[0].LocationId);
        Assert.Equal(DispatchTargetTier.PLANT_WIDE, fleetComp.DispatchRequest.TargetTier);
        Assert.Equal("SITE-WIDE", fleetComp.DispatchRequest.LocationId);
        Assert.Equal("pw-fleet-compliance-sweep", fleetComp.DispatchRequest.TemplateId);

        var fleetYawBrake = grouped.Single(r => r.RowKey == "fleet:pw-yaw-brake-service");
        Assert.True(fleetYawBrake.IsFleetGrouped);
        Assert.Equal("FLEET (3)", fleetYawBrake.LocationDisplay);
        Assert.Equal(DispatchTargetTier.PLANT_WIDE, fleetYawBrake.DispatchRequest.TargetTier);
        Assert.Equal("SITE-WIDE", fleetYawBrake.DispatchRequest.LocationId);
        Assert.Equal("pw-fleet-yaw-brake-service", fleetYawBrake.DispatchRequest.TemplateId);

        var yawBrakeTpl = DispatchCatalog.FindTemplate("pw-yaw-brake-service")!;
        Assert.Equal((InspectionTrackerType.MAINTENANCE, 180), InspectionTrackerCatalog.SuggestDefaultsForTemplate(yawBrakeTpl));
    }

    [Fact]
    public void ScadaMainViewModel_FiltersAndBulkAddsCustomInspectionTrackers()
    {
        var snap = BuildSnapshot(
            dayNumber: 25,
            turbines:
            [
                BuildTurbine("TUR-001", "vestas-v126-345", lastCompDay: 1, nextCompDue: 30),
                BuildTurbine("TUR-002", "vestas-v126-345", lastCompDay: 20, nextCompDue: 50)
            ]);

        var host = new FakeInspectionSessionHost(snap);
        using var vm = new ScadaMainViewModel(host);

        Assert.NotEmpty(vm.Inspections);

        // Bulk add custom tracker to all commissioned turbines
        int added = vm.AddCustomInspectionTracker(
            locationId: "TUR-001",
            applyToAllTurbines: true,
            description: "Quarterly Blade Drone Scan",
            type: InspectionTrackerType.OTHER,
            intervalDays: 90,
            linkedTemplateId: "ec-blade-drone-inspect",
            notes: "Dry calm weather only",
            initialLastCompletedDay: null);

        Assert.Equal(2, added);
        Assert.Equal(2, host.GetCustomInspectionTrackers().Count);

        // Filter to Other -> sees only the 2 newly added trackers
        vm.InspectionsTypeFilter = "Other";
        var visibleOther = vm.InspectionsView.Cast<InspectionTrackerRowItem>().ToList();
        Assert.Equal(2, visibleOther.Count);
        Assert.All(visibleOther, r => Assert.Equal("Other", r.TypeDisplay));

        // Reset type filter and toggle Due Soon Only
        vm.InspectionsTypeFilter = "All Types";
        vm.InspectionsDueSoonOnly = true;
        var dueSoon = vm.InspectionsView.Cast<InspectionTrackerRowItem>().ToList();
        Assert.All(dueSoon, r => Assert.NotEqual(InspectionDueUrgency.NOMINAL, r.Data.Urgency));

        // Search filter + clear command
        vm.InspectionsDueSoonOnly = false;
        vm.InspectionsFilterText = "Diesel";
        var dieselMatches = vm.InspectionsView.Cast<InspectionTrackerRowItem>().ToList();
        Assert.Equal(2, dieselMatches.Count);
        Assert.True(vm.ClearInspectionsFilterCommand.CanExecute(null));
        vm.ClearInspectionsFilterCommand.Execute(null);
        Assert.Equal(string.Empty, vm.InspectionsFilterText);

        // Group Fleet Sweeps collapses per-turbine compliance rows
        vm.InspectionsGroupFleetSweeps = true;
        Assert.Contains(vm.Inspections, r => r.LocationDisplay == "FLEET (2)");
    }

    [Fact]
    public void DialogConstruction_AddEditAndDetailWindows_ConstructAndMeasureCleanlyInSta()
    {
        var snap = BuildSnapshot(
            dayNumber: 25,
            turbines:
            [
                BuildTurbine("TUR-001", "vestas-v126-345", lastCompDay: 1, nextCompDue: 30),
                BuildTurbine("TUR-002", "vestas-v126-345", lastCompDay: 10, nextCompDue: 40)
            ]);

        var custom = new CustomInspectionTracker(
            TrackerId: "INSP-001",
            LocationId: "GAT-001",
            Description: "South Gate Lock Inspection",
            Type: InspectionTrackerType.SAFETY,
            IntervalDays: 30,
            LastCompletedDay: 10,
            LinkedTemplateId: "pw-security-patrol",
            Notes: "Check hinges and badge reader.");

        var allRows = InspectionTrackerCatalog.BuildRows(
            snap,
            [custom],
            new Dictionary<string, TurbineModelPreset>(StringComparer.OrdinalIgnoreCase),
            groupFleetSweeps: false);
        var fleetRows = InspectionTrackerCatalog.BuildRows(
            snap,
            [custom],
            new Dictionary<string, TurbineModelPreset>(StringComparer.OrdinalIgnoreCase),
            groupFleetSweeps: true);

        WpfTestStaRunner.Run(() =>
        {
            // 1. Add mode (WP_INSP_ADD_BTN click path)
            var addDlg = new InspectionTrackerDialog(snap, defaultLocationId: "TUR-001");
            Assert.Equal(System.Windows.SizeToContent.Height, addDlg.SizeToContent);
            var addRoot = Assert.IsAssignableFrom<System.Windows.FrameworkElement>(addDlg.Content);
            addRoot.Measure(new System.Windows.Size(addDlg.Width - 16.0, addDlg.MaxHeight));
            addRoot.Arrange(new System.Windows.Rect(0, 0, addDlg.Width - 16.0, addRoot.DesiredSize.Height));
            Assert.True(addRoot.DesiredSize.Height > 200.0);

            // 2. Edit mode (double-clicking custom row)
            var customRow = allRows.Single(r => r.RowKey == "custom:INSP-001");
            var editDlg = new InspectionTrackerDialog(snap, defaultLocationId: customRow.RawLocationId, editRow: customRow);
            var editRoot = Assert.IsAssignableFrom<System.Windows.FrameworkElement>(editDlg.Content);
            editRoot.Measure(new System.Windows.Size(editDlg.Width - 16.0, editDlg.MaxHeight));
            editRoot.Arrange(new System.Windows.Rect(0, 0, editDlg.Width - 16.0, editRoot.DesiredSize.Height));
            Assert.True(editRoot.DesiredSize.Height > 200.0);

            // 3. Built-in single-unit & fleet-grouped InspectionDetailWindow
            var singleRow = allRows.Single(r => r.RowKey == "builtin:TUR-001:compliance");
            var singleDetail = new InspectionDetailWindow(singleRow, _ => { }, _ => { });
            var singleRoot = Assert.IsAssignableFrom<System.Windows.FrameworkElement>(singleDetail.Content);
            singleRoot.Measure(new System.Windows.Size(singleDetail.Width - 16.0, singleDetail.MaxHeight));
            Assert.True(singleRoot.DesiredSize.Height > 150.0);

            var fleetRow = fleetRows.Single(r => r.RowKey == "fleet:pw-routine-compliance");
            var fleetDetail = new InspectionDetailWindow(fleetRow, _ => { }, _ => { });
            var fleetRoot = Assert.IsAssignableFrom<System.Windows.FrameworkElement>(fleetDetail.Content);
            fleetRoot.Measure(new System.Windows.Size(fleetDetail.Width - 16.0, fleetDetail.MaxHeight));
            Assert.True(fleetRoot.DesiredSize.Height > 200.0);
        });
    }

    [Fact]
    public void ProjectedLiveWorld_PreservesHeaterHvacAndDieselCmmsRuntimeHourMeters_InInspectionTrackerCatalog()
    {
        string dataDir = WindPark.Core.Presets.MapPresetLoader.LocateDataDirectory();
        var bundle = WindPark.Core.Presets.MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var baseWorld = WindPark.Core.Presets.MapPresetLoader.CreateInitialWorld(bundle);
        var megaModel = bundle.TurbineModels["mega-onshore-7p5mw"]; // HasBladeHeaterSystem + ACTIVE_HVAC_CHILLER

        var t0 = baseWorld.TurbineFleet.Turbines[0] with
        {
            ModelId = megaModel.ModelId,
            BladeHeaterHoursSinceService = 142.0,
            HvacHoursSinceLastService = 318.0
        };
        var world = baseWorld with
        {
            TurbineFleet = baseWorld.TurbineFleet with
            {
                Turbines = baseWorld.TurbineFleet.Turbines.Select((t, i) => i == 0 ? t0 : t).ToList()
            },
            PlantBessGrid = baseWorld.PlantBessGrid with
            {
                DieselHoursSinceLastService = 85.0
            }
        };

        var projected = WindPark.Adapters.SnapshotProjector.ScadaSnapshotProjector.Project(world, [], []);
        var rows = InspectionTrackerCatalog.BuildRows(
            projected,
            Array.Empty<CustomInspectionTracker>(),
            bundle.TurbineModels,
            groupFleetSweeps: false);

        var htrSvc = Assert.Single(rows, r => r.RowKey == $"builtin:{t0.TurbineId}:blade-heater-service");
        var hvacSvc = Assert.Single(rows, r => r.RowKey == $"builtin:{t0.TurbineId}:hvac-service");
        var dieselSvc = Assert.Single(rows, r => r.RowKey == "builtin:GEN-001:diesel-service");

        Assert.Equal("142 hr run", htrSvc.LastTestDisplay);
        Assert.Equal("318 hr run", hvacSvc.LastTestDisplay);
        Assert.Equal("85 hr run", dieselSvc.LastTestDisplay);
    }

    private static TurbineModelPreset BuildModelPreset(string modelId, TurbineModelCapabilities caps) =>
        new(
            SchemaVersion: "0.1.0",
            ModelId: modelId,
            DisplayName: modelId,
            OemReferenceClass: "TestOEM",
            Archetype: DrivetrainArchetype.GEARED_DFIG,
            RatedPowerMw: 3.45,
            RotorDiameterM: 126.0,
            HubHeightM: 87.0,
            CutInWindSpeedMps: 3.0,
            RatedWindSpeedMps: 12.0,
            CutOutWindSpeedMps: 25.0,
            ReCutInWindSpeedMps: 21.0,
            CapexUsd: 3_500_000,
            BaseAnnualOpexUsd: 90_000,
            EnabledSubsystems: Array.Empty<string>(),
            PowerCurvePoints: [new PowerCurvePoint(3.0, 0.0), new PowerCurvePoint(12.0, 3.45)],
            Capabilities: caps);

    private static TurbineUnitState BuildTurbine(
        string id,
        string modelId,
        int lastCompDay,
        int nextCompDue,
        int bladeHeaterLastCheckedDay = 1,
        double bladeHeaterHoursSinceService = 0.0,
        int hvacLastCheckedDay = 1,
        double hvacHoursSinceLastService = 0.0,
        int yawBatteryLastTestedDay = 1,
        IReadOnlyList<string>? installedRetrofits = null) =>
        new(
            TurbineId: id,
            ModelId: modelId,
            Archetype: DrivetrainArchetype.GEARED_DFIG,
            FeederId: "FDR-001",
            Position: new Point2D(100, 100),
            OperationalState: TurbineOperationalState.NOMINAL,
            ActivePowerMw: 2.5,
            DerateCapPct: 100.0,
            BreakerClosed: true,
            HousingSealIntegrityPct: 98.0,
            PlcHeartbeatOk: true,
            NacelleMoistureAlert: false,
            LastComplianceInspectionDay: lastCompDay,
            NextComplianceDueDay: nextCompDue,
            BladeHeaterLastCheckedDay: bladeHeaterLastCheckedDay,
            BladeHeaterHoursSinceService: bladeHeaterHoursSinceService,
            HvacLastCheckedDay: hvacLastCheckedDay,
            HvacHoursSinceLastService: hvacHoursSinceLastService,
            YawBackupBatteryLastTestedDay: yawBatteryLastTestedDay,
            InstalledRetrofits: installedRetrofits);

    private static ScadaSnapshot BuildSnapshot(
        int dayNumber,
        IReadOnlyList<TurbineUnitState> turbines,
        IReadOnlyList<WorkOrderRecord>? workOrders = null,
        int dieselLastTestDay = 1,
        double dieselHoursSinceService = 0.0)
    {
        var baseSnap = StandbySimulationSessionHost.BuildEmptyStandbySnapshot();
        long tick = dayNumber * 1440L;
        return baseSnap with
        {
            Tick = tick,
            WeatherSite = baseSnap.WeatherSite with { Tick = tick, DayNumber = dayNumber, MinuteOfDay = 600 },
            TurbineFleet = new TurbineFleetState("0.1.0", tick, turbines),
            PlantBessGrid = baseSnap.PlantBessGrid with
            {
                Tick = tick,
                DieselLastTestDay = dieselLastTestDay,
                DieselHoursSinceLastService = dieselHoursSinceService
            },
            WorkEmergency = baseSnap.WorkEmergency with
            {
                Tick = tick,
                WorkOrders = workOrders ?? Array.Empty<WorkOrderRecord>()
            }
        };
    }

    private sealed class FakeInspectionSessionHost : ISimulationSessionHost
    {
        private readonly List<CustomInspectionTracker> _custom = new();
        private int _seq = 1;

        public FakeInspectionSessionHost(ScadaSnapshot snapshot) => CurrentSnapshot = snapshot;

        public string MapTitle => "Texas Test";
        public string MapId => "texas-high-plains";
        public string? ActiveSaveSlotId => "slot-1";
        public bool DebugUiEnabled => false;
        public ScadaSnapshot CurrentSnapshot { get; }
        public int SpeedMultiplier => 1;
        public bool IsPaused => true;

        public event Action<ScadaSnapshot>? SnapshotUpdated { add { } remove { } }
        public event Action<EventEnvelope>? SpeedAutoResetTo1x { add { } remove { } }
        public event Action? WatchedSensorsChanged { add { } remove { } }
        public event Action? UserAlarmRulesChanged { add { } remove { } }
        public event Action? SilencedSensorAlertsChanged { add { } remove { } }
        public event Action? CustomInspectionTrackersChanged;
        public event Action<string>? SessionSaved { add { } remove { } }

        public CommandValidationResult SubmitCommand(CommandEnvelope command) => new(true);
        public bool SaveNow(string? overrideSlotId = null) => true;
        public IReadOnlyList<SensorHistoryPoint> GetSensorHistory(string sensorId) => Array.Empty<SensorHistoryPoint>();
        public SensorAlertHistorySummary GetSensorAlertHistory(string sensorId) => new(sensorId, 0, Array.Empty<SensorAlertRecord>());
        public bool IsSensorWatched(string sensorId) => false;
        public void SetSensorWatched(string sensorId, bool watched) { }
        public IReadOnlySet<string> GetWatchedSensorIds() => new HashSet<string>();
        public bool IsTurbineComponentWatched(string turbineId, string componentKey) => false;
        public void SetTurbineComponentWatched(string turbineId, string componentKey, string displayName, bool watched) { }
        public IReadOnlyList<WatchlistEntry> GetWatchlistEntries() => Array.Empty<WatchlistEntry>();
        public bool RemoveWatchlistEntry(string entryId) => false;
        public IReadOnlyList<UserSensorAlarmRule> GetUserAlarmRules(string? sensorId = null) => Array.Empty<UserSensorAlarmRule>();
        public UserSensorAlarmRule AddUserAlarmRule(string sensorId, SensorAlarmComparisonOp comparisonOp, double thresholdValue, AlarmSeverity severity, string? customLabel = null) => throw new NotSupportedException();
        public bool UpdateUserAlarmRule(string ruleId, SensorAlarmComparisonOp comparisonOp, double thresholdValue, AlarmSeverity severity, string? customLabel, bool enabled) => false;
        public bool DeleteUserAlarmRule(string ruleId) => false;
        public (int CopiedCount, int SkippedExistingCount, int TotalSimilarSensors, string AlarmCode) CopyUserAlarmRuleToSimilarSensors(string ruleId) => (0, 0, 0, string.Empty);
        public bool IsOemSensorAlertSilenced(string sensorId, string alarmCode) => false;
        public bool SetOemSensorAlertSilenced(string sensorId, string alarmCode, bool silenced) => false;
        public IReadOnlySet<string> GetSilencedOemSensorAlertKeys() => new HashSet<string>();
        public IReadOnlyList<DailyFinancialSummary> GetDailyFinancialLedger() => Array.Empty<DailyFinancialSummary>();
        public void SetSpeedMultiplier(int multiplier) { }
        public void SetPaused(bool paused) { }
        public void Start() { }
        public Task<ScadaSnapshot> StepOnceAsync(CancellationToken cancellationToken = default) => Task.FromResult(CurrentSnapshot);
        public Task<ScadaSnapshot> DebugJumpTicksAsync(int tickCount, CancellationToken cancellationToken = default) => Task.FromResult(CurrentSnapshot);
        public DebugHiddenDiagnosticsSnapshot? GetDebugHiddenDiagnostics() => null;
        public string? ExportDebugDiagnosticDump(string? outputDirectory = null) => null;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public IReadOnlyList<CustomInspectionTracker> GetCustomInspectionTrackers() => _custom.ToList();

        public CustomInspectionTracker? AddCustomInspectionTracker(
            string locationId,
            string description,
            InspectionTrackerType type,
            int intervalDays,
            string? linkedTemplateId = null,
            string? notes = null,
            int? initialLastCompletedDay = null)
        {
            var created = new CustomInspectionTracker($"INSP-{_seq++:D3}", locationId, description, type, intervalDays, initialLastCompletedDay, linkedTemplateId, notes);
            _custom.Add(created);
            CustomInspectionTrackersChanged?.Invoke();
            return created;
        }

        public bool UpdateCustomInspectionTracker(
            string trackerId,
            string locationId,
            string description,
            InspectionTrackerType type,
            int intervalDays,
            string? linkedTemplateId = null,
            string? notes = null) => true;

        public bool MarkCustomInspectionCompleted(string trackerId, int completedDay) => true;
        public bool DeleteCustomInspectionTracker(string trackerId) => _custom.RemoveAll(t => t.TrackerId == trackerId) > 0;
    }
}
