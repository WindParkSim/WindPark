using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;
using WindPark.UI.Controls;
using WindPark.UI.Helpers;
using WindPark.UI.Rendering;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public sealed class TurbineMasterPlcViewItem : ObservableBase
{
    private string _displayName;
    private string _badgeText;
    private Brush _badgeBrush;
    private bool _chipGridSyncLit;
    private bool _chipAuxPowerLit;
    private bool _chipYawBackupLit;
    private bool _chipSafetyChainLit;
    private string _metricsSummary;

    public TurbineMasterPlcViewItem(
        string displayName,
        string badgeText,
        Brush badgeBrush,
        bool chipGridSyncLit,
        bool chipAuxPowerLit,
        bool chipYawBackupLit,
        bool chipSafetyChainLit,
        string metricsSummary,
        RelayCommand openSensorsCommand)
    {
        _displayName = displayName;
        _badgeText = badgeText;
        _badgeBrush = badgeBrush;
        _chipGridSyncLit = chipGridSyncLit;
        _chipAuxPowerLit = chipAuxPowerLit;
        _chipYawBackupLit = chipYawBackupLit;
        _chipSafetyChainLit = chipSafetyChainLit;
        _metricsSummary = metricsSummary;
        OpenSensorsCommand = openSensorsCommand;
    }

    public string DisplayName { get => _displayName; private set => SetProperty(ref _displayName, value); }
    public string BadgeText { get => _badgeText; private set => SetProperty(ref _badgeText, value); }
    public Brush BadgeBrush { get => _badgeBrush; private set => SetProperty(ref _badgeBrush, value); }
    public bool ChipGridSyncLit { get => _chipGridSyncLit; private set => SetProperty(ref _chipGridSyncLit, value); }
    public bool ChipAuxPowerLit { get => _chipAuxPowerLit; private set => SetProperty(ref _chipAuxPowerLit, value); }
    public bool ChipYawBackupLit { get => _chipYawBackupLit; private set => SetProperty(ref _chipYawBackupLit, value); }
    public bool ChipSafetyChainLit { get => _chipSafetyChainLit; private set => SetProperty(ref _chipSafetyChainLit, value); }
    public string MetricsSummary { get => _metricsSummary; private set => SetProperty(ref _metricsSummary, value); }
    public RelayCommand OpenSensorsCommand { get; }

    public void Update(
        string displayName,
        string badgeText,
        Brush badgeBrush,
        bool chipGridSyncLit,
        bool chipAuxPowerLit,
        bool chipYawBackupLit,
        bool chipSafetyChainLit,
        string metricsSummary)
    {
        DisplayName = displayName;
        BadgeText = badgeText;
        BadgeBrush = badgeBrush;
        ChipGridSyncLit = chipGridSyncLit;
        ChipAuxPowerLit = chipAuxPowerLit;
        ChipYawBackupLit = chipYawBackupLit;
        ChipSafetyChainLit = chipSafetyChainLit;
        MetricsSummary = metricsSummary;
    }
}

public sealed class TurbineSecondaryControllerItem : ObservableBase
{
    private string _displayName;
    private string _badgeText;
    private Brush _badgeBrush;
    private string _detailLine;
    private string _componentKey;

    public TurbineSecondaryControllerItem(
        string displayName,
        string badgeText,
        Brush badgeBrush,
        string detailLine,
        string componentKey,
        RelayCommand viewSensorsCommand)
    {
        _displayName = displayName;
        _badgeText = badgeText;
        _badgeBrush = badgeBrush;
        _detailLine = detailLine;
        _componentKey = componentKey;
        ViewSensorsCommand = viewSensorsCommand;
    }

    public string DisplayName { get => _displayName; private set => SetProperty(ref _displayName, value); }
    public string BadgeText { get => _badgeText; private set => SetProperty(ref _badgeText, value); }
    public Brush BadgeBrush { get => _badgeBrush; private set => SetProperty(ref _badgeBrush, value); }
    public string DetailLine { get => _detailLine; private set => SetProperty(ref _detailLine, value); }
    public string ComponentKey { get => _componentKey; private set => SetProperty(ref _componentKey, value); }
    public RelayCommand ViewSensorsCommand { get; }

    public void Update(string displayName, string badgeText, Brush badgeBrush, string detailLine, string componentKey)
    {
        DisplayName = displayName;
        BadgeText = badgeText;
        BadgeBrush = badgeBrush;
        DetailLine = detailLine;
        ComponentKey = componentKey;
    }
}

public sealed class TurbineControllerMetricLine : ObservableBase
{
    private string _text;
    private Brush _foreground;
    private FontWeight _weight;

    public TurbineControllerMetricLine(string text, Brush foreground, FontWeight weight)
    {
        _text = text;
        _foreground = foreground;
        _weight = weight;
    }

    public string Text { get => _text; private set => SetProperty(ref _text, value); }
    public Brush Foreground { get => _foreground; private set => SetProperty(ref _foreground, value); }
    public FontWeight Weight { get => _weight; private set => SetProperty(ref _weight, value); }

    public void Update(string text, Brush foreground, FontWeight weight)
    {
        Text = text;
        Foreground = foreground;
        Weight = weight;
    }
}

public sealed class TurbineSubsystemControllerItem : ObservableBase
{
    private string _code;
    private string _statusLabel;
    private Brush _statusBrush;
    private string _controllerModuleId;
    private string _componentKey;

    public TurbineSubsystemControllerItem(
        string code,
        string statusLabel,
        Brush statusBrush,
        string controllerModuleId,
        IReadOnlyList<(string Text, Brush Foreground, FontWeight Weight)> lines,
        string componentKey,
        RelayCommand viewSensorsCommand)
    {
        _code = code;
        _statusLabel = statusLabel;
        _statusBrush = statusBrush;
        _controllerModuleId = controllerModuleId;
        _componentKey = componentKey;
        ViewSensorsCommand = viewSensorsCommand;
        Lines = new ObservableCollection<TurbineControllerMetricLine>(
            lines.Select(l => new TurbineControllerMetricLine(l.Text, l.Foreground, l.Weight)));
    }

    public string Code { get => _code; private set => SetProperty(ref _code, value); }
    public string StatusLabel { get => _statusLabel; private set => SetProperty(ref _statusLabel, value); }
    public Brush StatusBrush { get => _statusBrush; private set => SetProperty(ref _statusBrush, value); }
    public string ControllerModuleId { get => _controllerModuleId; private set => SetProperty(ref _controllerModuleId, value); }
    public ObservableCollection<TurbineControllerMetricLine> Lines { get; }
    public string ComponentKey { get => _componentKey; private set => SetProperty(ref _componentKey, value); }
    public RelayCommand ViewSensorsCommand { get; }

    public void Update(
        string code,
        string statusLabel,
        Brush statusBrush,
        string controllerModuleId,
        IReadOnlyList<(string Text, Brush Foreground, FontWeight Weight)> lines,
        string componentKey)
    {
        Code = code;
        StatusLabel = statusLabel;
        StatusBrush = statusBrush;
        ControllerModuleId = controllerModuleId;
        ComponentKey = componentKey;

        for (int i = 0; i < lines.Count; i++)
        {
            var next = lines[i];
            if (i < Lines.Count)
            {
                Lines[i].Update(next.Text, next.Foreground, next.Weight);
            }
            else
            {
                Lines.Add(new TurbineControllerMetricLine(next.Text, next.Foreground, next.Weight));
            }
        }
        while (Lines.Count > lines.Count)
        {
            Lines.RemoveAt(Lines.Count - 1);
        }
    }
}

public sealed partial class TurbineDetailViewModel
{
    private string _overviewTitleBannerText = "[ TUR-001 ]";
    private TurbineMimicModel? _currentMimicModel;
    public event Action<TurbineMimicModel>? MimicModelUpdated;
    private string _overviewOemModelText = "";
    private string _overviewSiteDimensionsText = "";
    private string _overviewDrivetrainText = "";
    private string _overviewCoolerTopText = "";
    private string _overviewActiveOutputText = "";
    private string _overviewYawAlignmentText = "";

    private double _compassYawAzimuthDeg;
    private double _compassWindDirectionDeg;
    private double? _compassCommandedYawDeg;
    private double _compassCableTwistTurns;
    private bool _compassIsUntwistRealigning;
    private string _compassTurnDirectionLegend = "";
    private Visibility _compassShowCommandedLegend = Visibility.Visible;
    private Visibility _compassShowTurnLegend = Visibility.Collapsed;
    private string _positionCurrentYawText = "0°";
    private string _positionCommandedYawText = "0°";
    private string _positionAnemometerText = "0° · 0.0 m/s";
    private string _positionYawErrorText = "0.0°";
    private string _positionCableTwistText = "0.00 turns";
    private string _positionPlcYawnIdText = "[TUR-001-PLC-YAWN]";
    private string _positionYawPadSensorId = "TUR-001-YAW-BRK-DEP";
    private string _positionYawPadReading = "18.0 / 18.0 mm";
    private string _positionYawMotorSensorId = "TUR-001-YAW-MOT-TMP";
    private string _positionYawMotorReading = "26.0 °C";
    private string _positionMaxSlewRateText = "27.0 deg/min";
    private string _positionYawBackupBatteryText = "NONE";

    private bool _isGearedDrivetrain = true;
    private string _drivetrainMainBearingSensorId = "TUR-001-MBRG-RTD";
    private string _drivetrainMainBearingTempText = "0.0 °C";
    private string _drivetrainOilDebrisSensorId = "TUR-001-OIL-DEBRIS";
    private string _drivetrainGenBearingSensorId = "TUR-001-GBRG-RTD";
    private string _drivetrainGenStatorTempText = "0.0 °C";
    private string _coolingArchitectureSummaryText = "";

    private TurbineMasterPlcViewItem? _masterPlcItem;
    private TurbineSecondaryControllerItem? _converterPlcItem;
    private TurbineSecondaryControllerItem? _nacelleEnvIoItem;

    private bool _unitWoHideCompleted = true;
    private string _unitWoFilterText = string.Empty;
    private string _unitWoMatchCountDisplay = "0 / 0";
    private Visibility _unitWoFilteredEmptyVisibility = Visibility.Visible;

    private string _unitInspTypeFilter = "All Types";
    private bool _unitInspDueSoonOnly;
    private string _unitInspFilterText = string.Empty;
    private string _unitInspMatchCountDisplay = "0 / 0";
    private Visibility _unitInspFilteredEmptyVisibility = Visibility.Visible;

    public RelayCommand SelectTabCommand { get; private set; } = null!;
    public RelayCommand ClearUnitWoFilterCommand { get; private set; } = null!;
    public RelayCommand ClearUnitInspFilterCommand { get; private set; } = null!;

    public ObservableCollection<TurbineSubsystemControllerItem> SubsystemControllers { get; } = new();
    public ObservableCollection<WorkOrderRowItem> UnitWorkOrders { get; } = new();
    public ICollectionView UnitWorkOrdersView { get; private set; } = null!;
    public ObservableCollection<InspectionTrackerRowItem> UnitInspections { get; } = new();
    public ICollectionView UnitInspectionsView { get; private set; } = null!;
    public IReadOnlyList<string> UnitInspTypeFilters { get; } = ["All Types", "Safety", "Maintenance", "Other"];

    public string OverviewTitleBannerText { get => _overviewTitleBannerText; private set => SetProperty(ref _overviewTitleBannerText, value); }
    public TurbineMimicModel? CurrentMimicModel => _currentMimicModel;
    public string OverviewOemModelText { get => _overviewOemModelText; private set => SetProperty(ref _overviewOemModelText, value); }
    public string OverviewSiteDimensionsText { get => _overviewSiteDimensionsText; private set => SetProperty(ref _overviewSiteDimensionsText, value); }
    public string OverviewDrivetrainText { get => _overviewDrivetrainText; private set => SetProperty(ref _overviewDrivetrainText, value); }
    public string OverviewCoolerTopText { get => _overviewCoolerTopText; private set => SetProperty(ref _overviewCoolerTopText, value); }
    public string OverviewActiveOutputText { get => _overviewActiveOutputText; private set => SetProperty(ref _overviewActiveOutputText, value); }
    public string OverviewYawAlignmentText { get => _overviewYawAlignmentText; private set => SetProperty(ref _overviewYawAlignmentText, value); }

    public double CompassYawAzimuthDeg { get => _compassYawAzimuthDeg; private set => SetProperty(ref _compassYawAzimuthDeg, value); }
    public double CompassWindDirectionDeg { get => _compassWindDirectionDeg; private set => SetProperty(ref _compassWindDirectionDeg, value); }
    public double? CompassCommandedYawDeg { get => _compassCommandedYawDeg; private set => SetProperty(ref _compassCommandedYawDeg, value); }
    public double CompassCableTwistTurns { get => _compassCableTwistTurns; private set => SetProperty(ref _compassCableTwistTurns, value); }
    public bool CompassIsUntwistRealigning { get => _compassIsUntwistRealigning; private set => SetProperty(ref _compassIsUntwistRealigning, value); }
    public string CompassTurnDirectionLegend { get => _compassTurnDirectionLegend; private set => SetProperty(ref _compassTurnDirectionLegend, value); }
    public Visibility CompassShowCommandedLegend { get => _compassShowCommandedLegend; private set => SetProperty(ref _compassShowCommandedLegend, value); }
    public Visibility CompassShowTurnLegend { get => _compassShowTurnLegend; private set => SetProperty(ref _compassShowTurnLegend, value); }
    public string PositionCurrentYawText { get => _positionCurrentYawText; private set => SetProperty(ref _positionCurrentYawText, value); }
    public string PositionCommandedYawText { get => _positionCommandedYawText; private set => SetProperty(ref _positionCommandedYawText, value); }
    public string PositionAnemometerText { get => _positionAnemometerText; private set => SetProperty(ref _positionAnemometerText, value); }
    public string PositionYawErrorText { get => _positionYawErrorText; private set => SetProperty(ref _positionYawErrorText, value); }
    public string PositionCableTwistText { get => _positionCableTwistText; private set => SetProperty(ref _positionCableTwistText, value); }
    public string PositionPlcYawnIdText { get => _positionPlcYawnIdText; private set => SetProperty(ref _positionPlcYawnIdText, value); }
    public string PositionYawPadSensorId { get => _positionYawPadSensorId; private set => SetProperty(ref _positionYawPadSensorId, value); }
    public string PositionYawPadReading { get => _positionYawPadReading; private set => SetProperty(ref _positionYawPadReading, value); }
    public string PositionYawMotorSensorId { get => _positionYawMotorSensorId; private set => SetProperty(ref _positionYawMotorSensorId, value); }
    public string PositionYawMotorReading { get => _positionYawMotorReading; private set => SetProperty(ref _positionYawMotorReading, value); }
    public string PositionMaxSlewRateText { get => _positionMaxSlewRateText; private set => SetProperty(ref _positionMaxSlewRateText, value); }
    public string PositionYawBackupBatteryText { get => _positionYawBackupBatteryText; private set => SetProperty(ref _positionYawBackupBatteryText, value); }

    public bool IsGearedDrivetrain
    {
        get => _isGearedDrivetrain;
        private set
        {
            if (SetProperty(ref _isGearedDrivetrain, value))
            {
                OnPropertyChanged(nameof(DrivetrainGearedVisibility));
                OnPropertyChanged(nameof(DrivetrainDirectDriveVisibility));
            }
        }
    }
    public Visibility DrivetrainGearedVisibility => IsGearedDrivetrain ? Visibility.Visible : Visibility.Collapsed;
    public Visibility DrivetrainDirectDriveVisibility => IsGearedDrivetrain ? Visibility.Collapsed : Visibility.Visible;
    public string DrivetrainMainBearingSensorId { get => _drivetrainMainBearingSensorId; private set => SetProperty(ref _drivetrainMainBearingSensorId, value); }
    public string DrivetrainMainBearingTempText { get => _drivetrainMainBearingTempText; private set => SetProperty(ref _drivetrainMainBearingTempText, value); }
    public string DrivetrainOilDebrisSensorId { get => _drivetrainOilDebrisSensorId; private set => SetProperty(ref _drivetrainOilDebrisSensorId, value); }
    public string DrivetrainGenBearingSensorId { get => _drivetrainGenBearingSensorId; private set => SetProperty(ref _drivetrainGenBearingSensorId, value); }
    public string DrivetrainGenStatorTempText { get => _drivetrainGenStatorTempText; private set => SetProperty(ref _drivetrainGenStatorTempText, value); }
    public string CoolingArchitectureSummaryText { get => _coolingArchitectureSummaryText; private set => SetProperty(ref _coolingArchitectureSummaryText, value); }

    public TurbineMasterPlcViewItem? MasterPlcItem { get => _masterPlcItem; private set => SetProperty(ref _masterPlcItem, value); }
    public TurbineSecondaryControllerItem? ConverterPlcItem { get => _converterPlcItem; private set => SetProperty(ref _converterPlcItem, value); }
    public TurbineSecondaryControllerItem? NacelleEnvIoItem { get => _nacelleEnvIoItem; private set => SetProperty(ref _nacelleEnvIoItem, value); }

    public bool UnitWoHideCompleted
    {
        get => _unitWoHideCompleted;
        set
        {
            if (SetProperty(ref _unitWoHideCompleted, value))
            {
                RefreshUnitWorkOrdersFilter();
            }
        }
    }
    public string UnitWoFilterText
    {
        get => _unitWoFilterText;
        set
        {
            if (SetProperty(ref _unitWoFilterText, value))
            {
                RefreshUnitWorkOrdersFilter();
            }
        }
    }
    public string UnitWoMatchCountDisplay { get => _unitWoMatchCountDisplay; private set => SetProperty(ref _unitWoMatchCountDisplay, value); }
    public Visibility UnitWoFilteredEmptyVisibility { get => _unitWoFilteredEmptyVisibility; private set => SetProperty(ref _unitWoFilteredEmptyVisibility, value); }

    public string UnitInspTypeFilter
    {
        get => _unitInspTypeFilter;
        set
        {
            if (SetProperty(ref _unitInspTypeFilter, value))
            {
                RefreshUnitInspectionsFilter();
            }
        }
    }
    public bool UnitInspDueSoonOnly
    {
        get => _unitInspDueSoonOnly;
        set
        {
            if (SetProperty(ref _unitInspDueSoonOnly, value))
            {
                RefreshUnitInspectionsFilter();
            }
        }
    }
    public string UnitInspFilterText
    {
        get => _unitInspFilterText;
        set
        {
            if (SetProperty(ref _unitInspFilterText, value))
            {
                RefreshUnitInspectionsFilter();
            }
        }
    }
    public string UnitInspMatchCountDisplay { get => _unitInspMatchCountDisplay; private set => SetProperty(ref _unitInspMatchCountDisplay, value); }
    public Visibility UnitInspFilteredEmptyVisibility { get => _unitInspFilteredEmptyVisibility; private set => SetProperty(ref _unitInspFilteredEmptyVisibility, value); }

    public bool SelectTabByName(string? tabName)
    {
        if (string.IsNullOrWhiteSpace(tabName))
        {
            return false;
        }

        int? target = tabName.Trim().ToUpperInvariant() switch
        {
            "OVERVIEW" => OverviewTabIndex,
            "SWITCHING" => SwitchingTabIndex,
            "DYNAMICS" or "POWER & AERO" or "POWER" => PowerTabIndex,
            "POSITION" or "YAW" => PositionTabIndex,
            "ECS" or "COOLING & THERMAL" or "COOLING" or "THERMAL" => EcsTabIndex,
            "DRIVETRAIN & BEARINGS" or "DRIVETRAIN" or "BEARINGS" or "CMS" => DrivetrainTabIndex,
            "CONTROLLERS" or "COMPONENTS" or "SENSORS" => ControllersTabIndex,
            "MAINTENANCE" or "WORK ORDERS" or "INSPECTIONS" => MaintenanceTabIndex,
            "ALARMS" => AlarmsTabIndex,
            _ => null
        };

        if (target.HasValue)
        {
            SelectedTabIndex = target.Value;
            return true;
        }

        return false;
    }

    private void InitializeTabViews()
    {
        SelectTabCommand = new RelayCommand(p =>
        {
            string? raw = p?.ToString();
            if (int.TryParse(raw, out int idx) && idx >= 0 && idx <= AlarmsTabIndex)
            {
                SelectedTabIndex = idx;
            }
            else
            {
                SelectTabByName(raw);
            }
        });
        ClearUnitWoFilterCommand = new RelayCommand(_ => UnitWoFilterText = string.Empty);
        ClearUnitInspFilterCommand = new RelayCommand(_ => UnitInspFilterText = string.Empty);

        BindingOperations.EnableCollectionSynchronization(UnitWorkOrders, _snapshotSync);
        UnitWorkOrdersView = CollectionViewSource.GetDefaultView(UnitWorkOrders);
        UnitWorkOrdersView.Filter = FilterUnitWorkOrder;

        BindingOperations.EnableCollectionSynchronization(UnitInspections, _snapshotSync);
        UnitInspectionsView = CollectionViewSource.GetDefaultView(UnitInspections);
        UnitInspectionsView.Filter = FilterUnitInspection;

        _session.CustomInspectionTrackersChanged += OnCustomInspectionTrackersChanged;
    }

    private void CleanupTabViews()
    {
        _session.CustomInspectionTrackersChanged -= OnCustomInspectionTrackersChanged;
        BindingOperations.DisableCollectionSynchronization(UnitWorkOrders);
        BindingOperations.DisableCollectionSynchronization(UnitInspections);
    }

    private void OnCustomInspectionTrackersChanged()
    {
        if (_cleanedUp) return;
        var disp = _ownerDispatcher;
        if (disp is not null && !disp.CheckAccess())
        {
            if (disp.HasShutdownStarted || disp.HasShutdownFinished) return;
            disp.BeginInvoke(() =>
            {
                if (_cleanedUp) return;
                lock (_snapshotSync)
                {
                    RefreshUnitInspections(_lastSnapshot);
                }
            });
            return;
        }
        lock (_snapshotSync)
        {
            RefreshUnitInspections(_lastSnapshot);
        }
    }

    public void AddUnitCustomInspectionTracker(
        string locationId,
        bool applyToAllTurbines,
        string description,
        InspectionTrackerType type,
        int intervalDays,
        string? linkedTemplateId,
        string? notes,
        int? initialLastCompletedDay)
    {
        if (applyToAllTurbines)
        {
            foreach (var t in _lastSnapshot.TurbineFleet.Turbines)
            {
                _session.AddCustomInspectionTracker(t.TurbineId, description, type, intervalDays, linkedTemplateId, notes, initialLastCompletedDay);
            }
        }
        else
        {
            _session.AddCustomInspectionTracker(locationId, description, type, intervalDays, linkedTemplateId, notes, initialLastCompletedDay);
        }
        RefreshUnitInspections(_lastSnapshot);
    }

    public void UpdateUnitCustomInspectionTracker(
        string trackerId,
        string locationId,
        string description,
        InspectionTrackerType type,
        int intervalDays,
        string? linkedTemplateId,
        string? notes)
    {
        _session.UpdateCustomInspectionTracker(trackerId, locationId, description, type, intervalDays, linkedTemplateId, notes);
        RefreshUnitInspections(_lastSnapshot);
    }

    public void MarkUnitCustomInspectionCompletedToday(string trackerId)
    {
        _session.MarkCustomInspectionCompleted(trackerId, Math.Max(1, _lastSnapshot.WeatherSite.DayNumber));
        RefreshUnitInspections(_lastSnapshot);
    }

    public void DeleteUnitCustomInspectionTracker(string trackerId)
    {
        _session.DeleteCustomInspectionTracker(trackerId);
        RefreshUnitInspections(_lastSnapshot);
    }

    private void RefreshLockedEightTabData(
        ScadaSnapshot snapshot,
        TurbineUnitState unit,
        TurbineComponentTelemetry tel,
        TurbineModelPreset? modelPreset,
        TurbineModelCapabilities modelCaps,
        double localWindMps,
        bool isLoto,
        int currentDay)
    {
        var p = ScadaThemeManager.CurrentPalette;
        bool isDirectDrive = unit.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS;
        IsGearedDrivetrain = !isDirectDrive;

        // 1. Overview metadata + live static 2D orthographic mimic & Switching one-line model
        OverviewTitleBannerText = $"[ {unit.TurbineId} · {CustomNameDisplay.ToUpperInvariant()} ]";
        var mimicModel = TurbineMimicModel.FromSnapshot(unit, modelPreset, snapshot);
        _currentMimicModel = mimicModel;
        MimicModelUpdated?.Invoke(mimicModel);
        OverviewOemModelText = $"{modelPreset?.DisplayName ?? unit.ModelId} · {unit.RatedPowerMw:F2} MW";
        string siteEnv = snapshot.WeatherSite.SiteAccessMode == SiteAccessMode.OFFSHORE ? "OFFSHORE" : "ONSHORE";
        double hubH = modelPreset?.HubHeightM ?? 90.0;
        OverviewSiteDimensionsText = $"{siteEnv} · H {hubH:F0} m / R {unit.RotorDiameterM:F0} m";
        OverviewDrivetrainText = unit.Archetype.ToString();
        OverviewCoolerTopText = modelCaps.NacelleCoolingType == NacelleCoolingType.ACTIVE_HVAC_CHILLER
            ? "Active HVAC / Chiller"
            : (modelCaps.NacelleCoolingType == NacelleCoolingType.FORCED_AIR_FANS ? "Forced-Air Fans" : "Passive Louver");
        OverviewActiveOutputText = $"{unit.ActivePowerMw:F2} MW · CB {(isLoto ? "LOTO" : (unit.BreakerClosed ? "CLOSED" : "OPEN"))}";
        OverviewYawAlignmentText = $"{tel.YawAngleDeg:F0}° (Err {tel.YawErrorDeg:+0.0;-0.0;0.0}°)";

        // 2. Position Tab (Yaw Compass + BL-111 Brake & Motor)
        double windDir = snapshot.WeatherSite.WindDirectionDeg;
        bool yawLockedOrAuto = RailYawSystemStateText is "Locked" or "Untwist" or "Thermal Hold" or "Parked";
        double? cmdYaw = yawLockedOrAuto
            ? null
            : (((windDir + unit.WakeSteeringOffsetDeg) % 360.0) + 360.0) % 360.0;
        CompassYawAzimuthDeg = tel.YawAngleDeg;
        CompassWindDirectionDeg = windDir;
        CompassCommandedYawDeg = cmdYaw;
        CompassCableTwistTurns = tel.CableTwistTurns;
        CompassIsUntwistRealigning = unit.YawUntwistRealigning;
        CompassShowCommandedLegend = cmdYaw.HasValue ? Visibility.Visible : Visibility.Collapsed;

        int turnDir = TurbineYawCompassControl.ResolveTurnDirection(
            RailYawSystemStateText,
            tel.YawAngleDeg,
            cmdYaw,
            tel.CableTwistTurns,
            unit.YawUntwistRealigning,
            windDir);
        CompassShowTurnLegend = turnDir != 0 ? Visibility.Visible : Visibility.Collapsed;
        CompassTurnDirectionLegend = turnDir > 0 ? "↻ Yaw Right (CW)" : (turnDir < 0 ? "↺ Yaw Left (CCW)" : string.Empty);

        PositionCurrentYawText = $"{tel.YawAngleDeg:F0}°";
        PositionCommandedYawText = cmdYaw.HasValue
            ? (Math.Abs(unit.WakeSteeringOffsetDeg) >= 1.0
                ? $"{cmdYaw.Value:F0}° ({unit.WakeSteeringOffsetDeg:+0;-0;0}° wake)"
                : $"{cmdYaw.Value:F0}°")
            : "—";
        PositionAnemometerText = $"{windDir:F0}° · {localWindMps:F1} m/s";
        PositionYawErrorText = $"{tel.YawErrorDeg:+0.0;-0.0;0.0}°";
        PositionCableTwistText = $"{tel.CableTwistTurns:+0.00;-0.00;0.00} turns";
        PositionPlcYawnIdText = $"[{unit.TurbineId}-PLC-YAWN]";
        PositionYawPadSensorId = $"{unit.TurbineId}-YAW-BRK-DEP";
        PositionYawPadReading = $"{tel.YawBrakePadDepthMm:F1} / {TurbineSensorDescriptors.YawBrakePadNominalDepthMm:F1} mm";
        PositionYawMotorSensorId = $"{unit.TurbineId}-YAW-MOT-TMP";
        PositionYawMotorReading = $"{tel.YawMotorTempC:F1} °C";
        PositionMaxSlewRateText = "27.0 deg/min";
        bool hasYawBatt = modelCaps.HasYawBackupBattery || unit.HasRetrofit("YAW_BACKUP_BATTERY");
        PositionYawBackupBatteryText = hasYawBatt ? $"INSTALLED ({unit.YawBackupBatterySocPct:F0}% SoC)" : "NONE";

        // 3. Cooling & Drivetrain placeholders
        DrivetrainMainBearingSensorId = $"{unit.TurbineId}-MBRG-RTD";
        DrivetrainMainBearingTempText = $"{tel.MainBearingTempC:F1} °C";
        DrivetrainOilDebrisSensorId = $"{unit.TurbineId}-OIL-DEBRIS";
        DrivetrainGenBearingSensorId = $"{unit.TurbineId}-GBRG-RTD";
        DrivetrainGenStatorTempText = $"{tel.StatorWindingTempC:F1} °C";
        CoolingArchitectureSummaryText = modelCaps.NacelleCoolingType.ToString();

        // 4. BESS-Matched Controllers Tab (in-place updates prevent layout/visual-tree jitter on ticks)
        Brush masterBrush = !unit.PlcHeartbeatOk ? CriticalBrush
            : (isLoto ? LotoBorderBrush : (unit.EmergencyStopLockout ? CriticalBrush : NominalBrush));
        string masterStatus = !unit.PlcHeartbeatOk ? "COMMS LOSS"
            : (isLoto ? "ISOLATED" : (unit.EmergencyStopLockout ? "LOCKED OUT" : "ONLINE"));
        string masterBadge = $"[{unit.TurbineId}-PLC-CONV • {masterStatus}]";
        bool chipGridSync = unit.BreakerClosed && !isLoto;
        bool chipAuxPower = snapshot.PlantBessGrid.AuxBusSource != AuxBusSource.DE_ENERGIZED;
        bool chipYawBatt = hasYawBatt && unit.YawBackupBatterySocPct > TurbineSensorDescriptors.YawBackupBatteryCriticalSocPct;
        bool chipSafety = !unit.EmergencyStopLockout && !unit.CatastrophicFailure && !unit.NacelleFireActive;
        string masterSummary = $"State: {StateLabel}  •  Output: {unit.ActivePowerMw:F2} MW  •  Wind: {localWindMps:F1} m/s  •  MV Breaker: {RailBreakerText}";
        if (MasterPlcItem is null)
        {
            MasterPlcItem = new TurbineMasterPlcViewItem(
                "Turbine Master Supervisory PLC", masterBadge, masterBrush,
                chipGridSync, chipAuxPower, chipYawBatt, chipSafety, masterSummary, OpenAllUnitSensorsCommand);
        }
        else
        {
            MasterPlcItem.Update(
                "Turbine Master Supervisory PLC", masterBadge, masterBrush,
                chipGridSync, chipAuxPower, chipYawBatt, chipSafety, masterSummary);
        }

        (string convSt, Brush convBr) = ResolveControllerStatus(snapshot, unit, "converter", unit.GroundFaultAlarm || !unit.PlcHeartbeatOk ? "FAULT" : (isLoto ? "ISOLATED" : "ONLINE"));
        string convBadge = $"[{unit.TurbineId}-PLC-CONV • {convSt}]";
        string convDetail = $"CB {RailBreakerText}  •  Coolant {tel.ConverterTempC:F1} °C  •  Xfmr {tel.TransformerTempC:F1} °C";
        if (ConverterPlcItem is null)
        {
            ConverterPlcItem = new TurbineSecondaryControllerItem(
                "Converter & MV Breaker PLC", convBadge, convBr, convDetail, "converter", MakeOpenComponentSensorsCommand("converter"));
        }
        else
        {
            ConverterPlcItem.Update("Converter & MV Breaker PLC", convBadge, convBr, convDetail, "converter");
        }

        (string nenvSt, Brush nenvBr) = ResolveControllerStatus(snapshot, unit, "seal", unit.NacelleMoistureAlert ? "MOISTURE" : "ONLINE");
        string nenvBadge = $"[{unit.TurbineId}-IO-NENV • {nenvSt}]";
        string nenvDetail = $"Amb {tel.NacelleAmbientTempC:F1} °C  •  Damper {unit.HvacRecirculationMode}  •  HVAC {unit.HvacCoolingMode}";
        if (NacelleEnvIoItem is null)
        {
            NacelleEnvIoItem = new TurbineSecondaryControllerItem(
                "Nacelle Env & Met I/O", nenvBadge, nenvBr, nenvDetail, "seal", MakeOpenComponentSensorsCommand("seal"));
        }
        else
        {
            NacelleEnvIoItem.Update("Nacelle Env & Met I/O", nenvBadge, nenvBr, nenvDetail, "seal");
        }

        var subSpecs = new List<(string Code, string StatusLabel, Brush StatusBrush, string ControllerModuleId, IReadOnlyList<(string Text, Brush Foreground, FontWeight Weight)> Lines, string ComponentKey)>(6);
        (string yawSt, Brush yawBr) = ResolveControllerStatus(snapshot, unit, "yaw",
            unit.NacelleFireActive || tel.SmokeDetected ? "FIRE / SMOKE"
            : (unit.YawMotorFailed || unit.YawBrakeDepletedLockout ? "FAULT"
            : (unit.YawMotorThermalLockout || tel.YawMotorTempC >= TurbineSensorDescriptors.YawMotorTempWarningC || tel.YawBrakePadDepthMm <= TurbineSensorDescriptors.YawBrakePadWarningDepthMm || Math.Abs(tel.CableTwistTurns) >= TurbineSensorDescriptors.YawTwistWarningTurns ? "WARNING"
            : (isLoto ? "LOCKED" : "ONLINE"))));
        subSpecs.Add((
            "YAW", yawSt, yawBr, $"{unit.TurbineId}-PLC-YAWN",
            [
                ($"Nacelle Yaw / Wind: {tel.YawAngleDeg:F0}° / {windDir:F0}°", p.TextPrimary, FontWeights.SemiBold),
                ($"Yaw Error: {tel.YawErrorDeg:+0.0;-0.0;0.0}°", Math.Abs(tel.YawErrorDeg) >= TurbineSensorDescriptors.YawErrorWarningDeg ? WarningBrush : p.TextPrimary, FontWeights.SemiBold),
                ($"Cable Twist: {tel.CableTwistTurns:+0.00;-0.00;0.00} turns", p.TextMuted, FontWeights.Normal),
                ($"Yaw Brake Pad Depth: {tel.YawBrakePadDepthMm:F1} mm", tel.YawBrakePadDepthMm <= TurbineSensorDescriptors.YawBrakePadWarningDepthMm ? WarningBrush : p.TextPrimary, FontWeights.SemiBold),
                ($"Yaw Motor Temp: {tel.YawMotorTempC:F1} °C", tel.YawMotorTempC >= TurbineSensorDescriptors.YawMotorTempWarningC ? WarningBrush : NominalBrush, FontWeights.Normal),
                ($"State: {RailYawSystemStateText}", p.TextMuted, FontWeights.Normal)
            ],
            "yaw"));

        (string ptchSt, Brush ptchBr) = ResolveControllerStatus(snapshot, unit, "rotor", unit.BladeDelaminationDetected ? "CRITICAL" : "ONLINE");
        subSpecs.Add((
            "PITCH", ptchSt, ptchBr, $"{unit.TurbineId}-PLC-PTCH",
            [
                ($"Blade Pitch: {tel.PitchAngleDeg:F1}°", p.TextPrimary, FontWeights.SemiBold),
                ($"Rotor RPM: {tel.RotorRpm:F1} RPM", p.TextPrimary, FontWeights.SemiBold),
                ($"HWRT Mode: {(modelCaps.HighWindRideThroughSupported ? unit.HighWindOperationMode.ToString() : "N/A")}", p.TextMuted, FontWeights.Normal),
                ($"Blade Anti-Ice: {(modelCaps.HasBladeHeaterSystem ? unit.BladeHeaterMode.ToString() : "NONE")}", p.TextPrimary, FontWeights.SemiBold),
                ($"Wake Offset: {unit.WakeSteeringOffsetDeg:+0;-0;0}°", NominalBrush, FontWeights.Normal),
                ($"Pitch Reserve: {tel.PitchReservePct:F0}%", p.TextMuted, FontWeights.Normal)
            ],
            "rotor"));

        (string drvtSt, Brush drvtBr) = ResolveControllerStatus(snapshot, unit, "drivetrain", OilStatusText);
        subSpecs.Add((
            isDirectDrive ? "MAIN HUB" : "DRIVETRAIN", drvtSt, drvtBr, $"{unit.TurbineId}-IO-DRVT",
            isDirectDrive
                ? [
                    ($"Main Bearing RTD: {tel.MainBearingTempC:F1} °C", p.TextPrimary, FontWeights.SemiBold),
                    ($"CMS Vibration: {tel.GearboxVibrationMmS:F2} mm/s", p.TextPrimary, FontWeights.SemiBold),
                    ("Gearbox Sensors: N/A (Direct-Drive)", p.TextMuted, FontWeights.Normal),
                    ($"Rotor Brake: {(tel.HoldingBrakeEngaged ? "ENGAGED" : "RELEASED")}", p.TextPrimary, FontWeights.SemiBold),
                    ("Archetype: DIRECT_DRIVE", NominalBrush, FontWeights.Normal),
                    ($"Last Service: D{tel.GearboxLastServiceDay}", p.TextMuted, FontWeights.Normal)
                ]
                : [
                    ($"Oil Level: {tel.GearboxOilLevelPct:F1}%", p.TextPrimary, FontWeights.SemiBold),
                    ($"Gearbox Oil Temp: {tel.GearboxOilTempC:F1} °C", p.TextPrimary, FontWeights.SemiBold),
                    ($"Oil Pressure: {tel.GearboxOilPressureBar:F2} bar", p.TextMuted, FontWeights.Normal),
                    ($"Oil Ferrous Debris: {tel.OilDebrisPpm:F1} ppm", p.TextPrimary, FontWeights.SemiBold),
                    ($"CMS Vibration: {tel.GearboxVibrationMmS:F2} mm/s", NominalBrush, FontWeights.Normal),
                    ($"Last Service: D{tel.GearboxLastServiceDay}", p.TextMuted, FontWeights.Normal)
                ],
            "drivetrain"));

        (string genSt, Brush genBr) = ResolveControllerStatus(snapshot, unit, "generator", tel.StatorWindingTempC >= TurbineSensorDescriptors.StatorTempCriticalC ? "OVER-TEMP" : "ONLINE");
        subSpecs.Add((
            "GENERATOR", genSt, genBr, $"{unit.TurbineId}-IO-GENR",
            [
                ($"Active Power: {unit.ActivePowerMw:F2} MW", p.TextPrimary, FontWeights.SemiBold),
                ($"Reactive / PF: {unit.ReactivePowerMvar:+0.00;-0.00;0.00} MVAr ({tel.PowerFactor:F3})", p.TextPrimary, FontWeights.SemiBold),
                ($"Stator Temp: {tel.StatorWindingTempC:F1} °C", p.TextMuted, FontWeights.Normal),
                ($"Main Bearing: {tel.MainBearingTempC:F1} °C", p.TextPrimary, FontWeights.SemiBold),
                ($"STATCOM Mode: {unit.ReactivePowerMode}", NominalBrush, FontWeights.Normal),
                ($"Cooling Flow: {tel.CoolingFlowPct:F0}%", p.TextMuted, FontWeights.Normal)
            ],
            "generator"));

        (string brkSt, Brush brkBr) = ResolveControllerStatus(snapshot, unit, "brake", tel.BrakePadWearPct >= TurbineSensorDescriptors.BrakePadWearWarningPct ? "PADS WORN" : "ONLINE");
        subSpecs.Add((
            "ROTOR BRAKE", brkSt, brkBr, $"{unit.TurbineId}-IO-BRAK",
            [
                ($"Rotor Brake: {(tel.HoldingBrakeEngaged ? "ENGAGED" : "RELEASED")}", p.TextPrimary, FontWeights.SemiBold),
                ($"Rotor Brake Wear: {tel.BrakePadWearPct:F1}%", tel.BrakePadWearPct >= TurbineSensorDescriptors.BrakePadWearWarningPct ? WarningBrush : p.TextPrimary, FontWeights.SemiBold),
                ($"Generator RPM: {tel.GeneratorRpm:F0} RPM", p.TextMuted, FontWeights.Normal),
                ($"Last Service: D{tel.BrakeLastServiceDay}", p.TextMuted, FontWeights.Normal),
                ($"E-Stop Lockout: {(unit.EmergencyStopLockout ? "ACTIVE" : "CLEAR")}", unit.EmergencyStopLockout ? CriticalBrush : NominalBrush, FontWeights.Normal),
                ($"LOTO Isolation: {(isLoto ? "LOCKED" : "OPEN")}", p.TextMuted, FontWeights.Normal)
            ],
            "brake"));

        (string cmsSt, Brush cmsBr) = ResolveControllerStatus(snapshot, unit, "cms", !tel.LpsIntact ? "LPS FAULT" : "ONLINE");
        subSpecs.Add((
            "CMS / AUX", cmsSt, cmsBr, $"{unit.TurbineId}-RTU-CMS",
            [
                ($"LPS Continuity: {(tel.LpsIntact ? "INTACT" : "CHECK")}", tel.LpsIntact ? p.TextPrimary : WarningBrush, FontWeights.SemiBold),
                ($"Overall Health: {unit.OverallHealthPct:F1}%", p.TextPrimary, FontWeights.SemiBold),
                ($"Blade Anti-Ice: {(tel.HeatersActive ? "ON" : "OFF")}", p.TextMuted, FontWeights.Normal),
                ($"30d Compliance: D{unit.NextComplianceDueDay}", p.TextPrimary, FontWeights.SemiBold),
                ($"Longevity Boost: {unit.InspectionBoostTicksRemaining} min", NominalBrush, FontWeights.Normal),
                ($"Last Service: D{tel.CmsLastServiceDay}", p.TextMuted, FontWeights.Normal)
            ],
            "cms"));

        for (int i = 0; i < subSpecs.Count; i++)
        {
            var spec = subSpecs[i];
            if (i < SubsystemControllers.Count)
            {
                SubsystemControllers[i].Update(spec.Code, spec.StatusLabel, spec.StatusBrush, spec.ControllerModuleId, spec.Lines, spec.ComponentKey);
            }
            else
            {
                SubsystemControllers.Add(new TurbineSubsystemControllerItem(
                    spec.Code, spec.StatusLabel, spec.StatusBrush, spec.ControllerModuleId, spec.Lines, spec.ComponentKey, MakeOpenComponentSensorsCommand(spec.ComponentKey)));
            }
        }
        while (SubsystemControllers.Count > subSpecs.Count)
        {
            SubsystemControllers.RemoveAt(SubsystemControllers.Count - 1);
        }

        // 5. Maintenance Tab — Card 1 (Work Orders) & Card 2 (Inspections)
        RefreshUnitWorkOrdersGrid(snapshot, unit);
        RefreshUnitInspections(snapshot);
    }

    private (string Label, Brush Brush) ResolveControllerStatus(ScadaSnapshot snapshot, TurbineUnitState unit, string key, string fallbackNominalLabel)
    {
        var def = ControllerModuleCatalog.ResolveForTurbineComponent(unit.TurbineId, key, unit.Archetype);
        var health = ScadaSensorStatusBuilder.ResolveControllerHealth(snapshot, def);
        return health switch
        {
            SupervisionHealthState.COMMS_LOSS => ("COMMS LOSS", CriticalBrush),
            SupervisionHealthState.WATCHDOG_FAULT => ("FAULT", CriticalBrush),
            SupervisionHealthState.DEGRADED => ("DEGRADED", WarningBrush),
            _ => (fallbackNominalLabel, fallbackNominalLabel is "ONLINE" or "NOMINAL" ? NominalBrush
                : (fallbackNominalLabel is "ISOLATED" or "LOCKED" ? LotoBorderBrush
                : (fallbackNominalLabel is "FAULT" or "CRITICAL" or "FIRE / SMOKE" or "OVER-TEMP" ? CriticalBrush : WarningBrush)))
        };
    }

    private RelayCommand MakeOpenComponentSensorsCommand(string componentKey) => new(_ =>
    {
        OpenFilteredSensorsRequested?.Invoke(new SensorFilterNavigationRequest(_turbineId, componentKey));
        DispatchStatus = $"Opened Sensors tab filtered to {_turbineId} ({componentKey}).";
    });

    private void RefreshUnitWorkOrdersGrid(ScadaSnapshot snapshot, TurbineUnitState unit)
    {
        var matching = (snapshot.WorkEmergency.WorkOrders ?? Array.Empty<WorkOrderRecord>())
            .Where(w => string.Equals(w.TargetEntityId, unit.TurbineId, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(static w => w.ScheduledArrivalTick ?? 0L)
            .ThenByDescending(static w => w.WorkOrderId, StringComparer.OrdinalIgnoreCase)
            .Select(w => BuildUnitWorkOrderRow(
                w,
                snapshot.Tick,
                snapshot.PlantBessGrid.PlantEmergencyActive,
                snapshot.PlantBessGrid.PlantEmergencyHoldMinutesRemaining))
            .ToList();

        SyncListInPlace(UnitWorkOrders, matching);
        RefreshUnitWorkOrdersFilter();
    }

    private WorkOrderRowItem BuildUnitWorkOrderRow(WorkOrderRecord wo, long currentTick, bool plantEmergencyActive, int plantEmergencyHoldMinutes)
    {
        string resPrefix = DispatchPricingPolicy.ResolveResourcePrefix(wo);
        Brush resBrush = wo.IsCapitalExpansion ? InfoBrush : wo.ResourceType switch
        {
            DispatchResourceType.EXTERNAL_CONTRACTOR => InfoBrush,
            DispatchResourceType.EMERGENCY_SERVICES => CriticalBrush,
            _ => NominalBrush
        };
        Brush priBrush = wo.Priority switch
        {
            DispatchPriority.EMERGENCY => CriticalBrush,
            DispatchPriority.NORMAL => WarningBrush,
            _ => NominalBrush
        };
        var statusPres = WorkOrderStatusFormatter.Format(wo, plantEmergencyActive, plantEmergencyHoldMinutes);
        int totalMob = wo.RemainingStagingTicks + wo.RemainingTravelTicks;
        string eta = wo.Status == WorkOrderStatus.PENDING_APPROVAL
            ? "Pending Approval"
            : (wo.Status == WorkOrderStatus.SCHEDULED && wo.ScheduledArrivalTick.HasValue
                ? FormatDurationTicks(Math.Max(0, wo.ScheduledArrivalTick.Value - currentTick))
                : (wo.Status == WorkOrderStatus.DEMOBILIZING ? FormatDurationTicks(wo.RemainingDemobTicks + wo.RemainingReturnTicks)
                : (wo.Status == WorkOrderStatus.RETURNING ? FormatDurationTicks(wo.RemainingReturnTicks)
                : (totalMob > 0 ? FormatDurationTicks(totalMob) : "--"))));
        string work = wo.Status switch
        {
            WorkOrderStatus.PENDING_APPROVAL => "Pending Approval",
            WorkOrderStatus.DEMOBILIZING => $"Demob {wo.RemainingDemobTicks}m",
            WorkOrderStatus.RETURNING => "To Bay",
            WorkOrderStatus.IN_PROGRESS when wo.EmergencyAgency == EmergencyAgencyType.FIRE && wo.FireSuppressionCompleted =>
                $"Overhaul {FormatDurationTicks(wo.FireOverhaulTicksRemaining)}",
            _ => wo.RemainingWorkTicks > 0 ? FormatDurationTicks(wo.RemainingWorkTicks) : "--"
        };
        string crew = !string.IsNullOrWhiteSpace(wo.AssignedUnitCallsign)
            ? wo.AssignedUnitCallsign!
            : (wo.IsCapitalExpansion && wo.ResourceType == DispatchResourceType.EXTERNAL_CONTRACTOR ? "Ext. Contractor" : "Pending");
        Brush crewBrush = !string.IsNullOrWhiteSpace(wo.AssignedUnitCallsign) || (wo.IsCapitalExpansion && wo.ResourceType == DispatchResourceType.EXTERNAL_CONTRACTOR)
            ? ScadaThemeManager.CurrentPalette.TextPrimary
            : ScadaThemeManager.CurrentPalette.TextMuted;
        bool isTerminal = wo.Status is WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED;
        string title = wo.DisplayTitle ?? $"{wo.WorkType} ({wo.TargetSubsystem})";
        string cost = wo.ResourceType == DispatchResourceType.EMERGENCY_SERVICES ? "$0 (911)" : $"${wo.EstimatedCostUsd:N0}";

        return new WorkOrderRowItem(
            WorkOrderId: wo.WorkOrderId,
            TitleDisplay: wo.IsMasterWorkOrder ? $"[MASTER] {title}" : title,
            TargetEntityId: wo.TargetEntityId,
            ResourceDisplay: resPrefix,
            ResourceBrush: resBrush,
            PriorityDisplay: DispatchPriorityFormatter.FormatGridLabel(wo),
            PriorityBrush: priBrush,
            CrewDisplay: crew,
            CrewBrush: crewBrush,
            StatusDisplay: statusPres.GridLabel,
            StatusBrush: statusPres.ForegroundBrush,
            EtaDisplay: eta,
            WorkDisplay: work,
            CostDisplay: cost,
            IsTerminal: isTerminal,
            StatusTooltip: statusPres.DetailTooltip);
    }

    private static string FormatDurationTicks(long ticks) =>
        ticks >= 1440 ? $"{ticks / 1440.0:F1}d" : (ticks >= 120 ? $"{ticks / 60.0:F1}h" : $"{ticks}m");

    private void RefreshUnitInspections(ScadaSnapshot snapshot)
    {
        var p = ScadaThemeManager.CurrentPalette;
        var built = InspectionTrackerCatalog.BuildRows(
            snapshot,
            _session.GetCustomInspectionTrackers(),
            _turbineModels,
            groupFleetSweeps: false)
            .Where(r => string.Equals(r.RawLocationId, _turbineId, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var next = new List<InspectionTrackerRowItem>(built.Count);
        foreach (var d in built)
        {
            Brush typeBrush = d.TrackerType switch
            {
                InspectionTrackerType.SAFETY => WarningBrush,
                InspectionTrackerType.MAINTENANCE => InfoBrush,
                _ => p.TextSecondary
            };
            Brush dueBrush = d.Urgency switch
            {
                InspectionDueUrgency.OVERDUE => CriticalBrush,
                InspectionDueUrgency.DUE_SOON => WarningBrush,
                _ => p.TextPrimary
            };
            FontWeight dueWeight = d.Urgency == InspectionDueUrgency.NOMINAL ? FontWeights.Normal : FontWeights.Bold;
            string tip = $"{d.LocationDisplay} | {d.Description}\nCycle: {d.CycleWindowDisplay}";
            if (!string.IsNullOrWhiteSpace(d.ActiveWorkOrderSummary)) tip += $"\nOpen Work Order: {d.ActiveWorkOrderSummary}";
            tip += d.IsCustom ? "\nDouble-click to edit, log completion, or dispatch crew." : "\nDouble-click to inspect details or dispatch crew.";

            next.Add(new InspectionTrackerRowItem(
                RowKey: d.RowKey,
                LocationDisplay: d.LocationDisplay,
                Description: d.Description,
                TypeDisplay: d.TypeDisplay,
                TypeBrush: typeBrush,
                LastTestDisplay: d.LastTestDisplay,
                DueDisplay: d.DueDisplay,
                DueBrush: dueBrush,
                DueFontWeight: dueWeight,
                UrgencySortKey: d.UrgencySortKey,
                LastTestSortKey: d.LastTestSortKey,
                RowToolTip: tip,
                Data: d));
        }

        SyncListInPlace(UnitInspections, next);
        RefreshUnitInspectionsFilter();
    }

    private bool FilterUnitWorkOrder(object obj)
    {
        if (obj is not WorkOrderRowItem row) return false;
        if (_unitWoHideCompleted && row.IsTerminal) return false;
        if (string.IsNullOrWhiteSpace(_unitWoFilterText)) return true;
        string q = _unitWoFilterText.Trim();
        return row.WorkOrderId.Contains(q, StringComparison.OrdinalIgnoreCase)
            || row.TitleDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
            || row.CrewDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
            || row.StatusDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
            || row.PriorityDisplay.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private bool FilterUnitInspection(object obj)
    {
        if (obj is not InspectionTrackerRowItem row) return false;
        if (!string.Equals(_unitInspTypeFilter, "All Types", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(row.TypeDisplay, _unitInspTypeFilter, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (_unitInspDueSoonOnly && row.Data.Urgency == InspectionDueUrgency.NOMINAL) return false;
        if (string.IsNullOrWhiteSpace(_unitInspFilterText)) return true;
        string q = _unitInspFilterText.Trim();
        return row.Description.Contains(q, StringComparison.OrdinalIgnoreCase)
            || row.DueDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
            || row.TypeDisplay.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private void RefreshUnitWorkOrdersFilter()
    {
        if (UnitWorkOrdersView is null || _cleanedUp) return;
        var disp = _ownerDispatcher;
        if (disp is not null && !disp.CheckAccess())
        {
            if (disp.HasShutdownStarted || disp.HasShutdownFinished) return;
            disp.BeginInvoke(() =>
            {
                if (_cleanedUp || UnitWorkOrdersView is null) return;
                lock (_snapshotSync)
                {
                    UnitWorkOrdersView.Refresh();
                    int visible = UnitWorkOrdersView.Cast<object>().Count();
                    UnitWoMatchCountDisplay = $"{visible} / {UnitWorkOrders.Count}";
                    UnitWoFilteredEmptyVisibility = visible == 0 ? Visibility.Visible : Visibility.Collapsed;
                }
            });
            return;
        }
        lock (_snapshotSync)
        {
            UnitWorkOrdersView.Refresh();
            int visible = UnitWorkOrdersView.Cast<object>().Count();
            UnitWoMatchCountDisplay = $"{visible} / {UnitWorkOrders.Count}";
            UnitWoFilteredEmptyVisibility = visible == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void RefreshUnitInspectionsFilter()
    {
        if (UnitInspectionsView is null || _cleanedUp) return;
        var disp = _ownerDispatcher;
        if (disp is not null && !disp.CheckAccess())
        {
            if (disp.HasShutdownStarted || disp.HasShutdownFinished) return;
            disp.BeginInvoke(() =>
            {
                if (_cleanedUp || UnitInspectionsView is null) return;
                lock (_snapshotSync)
                {
                    UnitInspectionsView.Refresh();
                    int visible = UnitInspectionsView.Cast<object>().Count();
                    UnitInspMatchCountDisplay = $"{visible} / {UnitInspections.Count}";
                    UnitInspFilteredEmptyVisibility = visible == 0 ? Visibility.Visible : Visibility.Collapsed;
                }
            });
            return;
        }
        lock (_snapshotSync)
        {
            UnitInspectionsView.Refresh();
            int visible = UnitInspectionsView.Cast<object>().Count();
            UnitInspMatchCountDisplay = $"{visible} / {UnitInspections.Count}";
            UnitInspFilteredEmptyVisibility = visible == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
