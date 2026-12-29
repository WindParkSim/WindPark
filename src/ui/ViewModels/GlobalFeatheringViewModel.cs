using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using WindPark.Adapters.CommandRouter;
using WindPark.Adapters.Presets;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public sealed record YawOffsetOption(double OffsetDeg, string DisplayName, string ShortCaption);

public sealed class FleetFeatheringRow : ObservableBase
{
    public const string FleetMasterTurbineId = "TUR-000";

    private static Brush ActiveTealBrush => ScadaThemeManager.CurrentPalette.AccentNominal;
    private static Brush SlewingTealBrush => ActiveTealBrush;
    private static Brush MixedSkyBrush => ScadaThemeManager.CurrentPalette.AccentInfo;
    private static Brush LockedRedBrush => ScadaThemeManager.CurrentPalette.AccentCrit;
    private static Brush LotoGreyBrush => ScadaThemeManager.CurrentPalette.AccentLoto;
    private static Brush NormalRowBgBrush => ScadaThemeManager.CurrentPalette.BgToolbar;
    private static Brush NormalRowBorderBrush => ScadaThemeManager.CurrentPalette.BorderMinor;
    private static Brush MasterRowBgBrush => ScadaThemeManager.CurrentPalette.BgToolbar;
    private static Brush MasterRowBorderBrush => ScadaThemeManager.CurrentPalette.BorderMajor;

    private static readonly IReadOnlyList<double> YawOffsetChoices = [-15.0, -10.0, -5.0, 0.0, 5.0, 10.0, 15.0];
    private static readonly IReadOnlyList<YawOffsetOption> YawOptionCatalog =
    [
        new(-15.0, "-15° (Left)", "Yaw Steer: -15° Left"),
        new(-10.0, "-10° (Left)", "Yaw Steer: -10° Left"),
        new(-5.0, "-5° (Left)", "Yaw Steer: -5° Left"),
        new(0.0, "0° (Neutral)", "Yaw Steer: Neutral (0°)"),
        new(5.0, "+5° (Right)", "Yaw Steer: +5° Right"),
        new(10.0, "+10° (Right)", "Yaw Steer: +10° Right"),
        new(15.0, "+15° (Right)", "Yaw Steer: +15° Right")
    ];

    private readonly Action<string, PitchFeatherAlgorithm> _onAlgorithmChanged;
    private readonly Action<string, double> _onYawOffsetChanged;
    private PitchFeatherAlgorithm? _selectedAlgorithm;
    private PitchFeatherAlgorithm? _pendingTargetAlgorithm;
    private double? _selectedYawOffsetDeg;
    private double? _pendingYawOffsetDeg;
    private bool _suppressDispatch;

    private bool _isEditable = true;
    private bool _isYawEditable = true;
    private string _pitchDisabledToolTip = string.Empty;
    private string _yawDisabledToolTip = string.Empty;
    private bool _isTransitioning;
    private bool _isMixedState;
    private string _activeAlgoDisplayName = string.Empty;
    private string _activeAlgoStateSubtext = "ACTIVE";
    private Brush _activeAlgoBrush = ActiveTealBrush;

    public FleetFeatheringRow(
        TurbineUnitState unit,
        Action<string, PitchFeatherAlgorithm> onAlgorithmChanged,
        Action<string, double> onYawOffsetChanged)
    {
        TurbineId = unit.TurbineId;
        IsFleetMaster = false;
        _selectedAlgorithm = unit.TargetPitchAlgorithm ?? unit.PitchAlgorithm;
        _selectedYawOffsetDeg = SnapYawChoice(unit.TargetWakeSteeringOffsetDeg ?? unit.WakeSteeringOffsetDeg);
        _onAlgorithmChanged = onAlgorithmChanged;
        _onYawOffsetChanged = onYawOffsetChanged;
        SyncFromUnit(unit);
    }

    private FleetFeatheringRow(
        Action<string, PitchFeatherAlgorithm> onAlgorithmChanged,
        Action<string, double> onYawOffsetChanged)
    {
        TurbineId = FleetMasterTurbineId;
        IsFleetMaster = true;
        _selectedAlgorithm = PitchFeatherAlgorithm.BALANCED_NOMINAL;
        _selectedYawOffsetDeg = 0.0;
        _onAlgorithmChanged = onAlgorithmChanged;
        _onYawOffsetChanged = onYawOffsetChanged;
    }

    public static FleetFeatheringRow CreateFleetMaster(
        Action<PitchFeatherAlgorithm> onFleetAlgorithmChanged,
        Action<double> onFleetYawOffsetChanged) =>
        new((_, algo) => onFleetAlgorithmChanged(algo), (_, yaw) => onFleetYawOffsetChanged(yaw));

    public string TurbineId { get; }
    public bool IsFleetMaster { get; }
    public Visibility FleetMasterBadgeVisibility => IsFleetMaster ? Visibility.Visible : Visibility.Collapsed;
    public void RefreshTheme()
    {
        OnPropertyChanged(nameof(RowSurfaceBrush));
        OnPropertyChanged(nameof(RowBorderBrush));
        OnPropertyChanged(nameof(ActiveAlgoBrush));
    }

    public Brush RowSurfaceBrush => IsFleetMaster ? MasterRowBgBrush : NormalRowBgBrush;
    public Brush RowBorderBrush => IsFleetMaster ? MasterRowBorderBrush : NormalRowBorderBrush;
    public IReadOnlyList<PitchAlgorithmSpec> AvailableAlgorithms => PitchAlgorithmCatalog.All;
    public IReadOnlyList<double> AvailableYawOffsets => YawOffsetChoices;
    public IReadOnlyList<YawOffsetOption> AvailableYawOptions => YawOptionCatalog;

    public double CurrentIntendedYawOffsetDeg => _pendingYawOffsetDeg ?? _selectedYawOffsetDeg ?? 0.0;

    public YawOffsetOption? SelectedYawOption
    {
        get => _selectedYawOffsetDeg.HasValue ? ResolveYawOption(_selectedYawOffsetDeg.Value) : null;
        set
        {
            if (value is null) return;
            SelectedYawOffsetDeg = value.OffsetDeg;
        }
    }

    public double SelectedYawOffsetDeg
    {
        get => _selectedYawOffsetDeg ?? 0.0;
        set
        {
            double snapped = SnapYawChoice(value);
            if (_selectedYawOffsetDeg.HasValue && Math.Abs(snapped - _selectedYawOffsetDeg.Value) < 0.01) return;
            _selectedYawOffsetDeg = snapped;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedYawOption));
            OnPropertyChanged(nameof(YawSteerSummary));
            if (!_suppressDispatch)
            {
                if (!IsFleetMaster)
                {
                    _pendingYawOffsetDeg = snapped;
                }
                _onYawOffsetChanged(TurbineId, snapped);
            }
        }
    }

    public string YawSteerSummary
    {
        get
        {
            if (!IsEditable)
            {
                return IsFleetMaster ? "Yaw Steer: Unavailable" : "Yaw Steer: Locked";
            }

            if (!_selectedYawOffsetDeg.HasValue)
            {
                return "Yaw Steer: Mixed (All)";
            }

            string caption = ResolveYawOption(_selectedYawOffsetDeg.Value).ShortCaption;
            return IsFleetMaster ? $"{caption} (All)" : caption;
        }
    }

    public void BeginOptimisticYawOffset(double targetYawDeg)
    {
        double snapped = SnapYawChoice(targetYawDeg);
        _pendingYawOffsetDeg = snapped;
        _suppressDispatch = true;
        if (!_selectedYawOffsetDeg.HasValue || Math.Abs(_selectedYawOffsetDeg.Value - snapped) >= 0.01)
        {
            _selectedYawOffsetDeg = snapped;
            OnPropertyChanged(nameof(SelectedYawOffsetDeg));
            OnPropertyChanged(nameof(SelectedYawOption));
            OnPropertyChanged(nameof(YawSteerSummary));
        }
        _suppressDispatch = false;
    }

    private static double SnapYawChoice(double deg)
    {
        double clamped = Math.Clamp(deg, -15.0, 15.0);
        return Math.Round(clamped / 5.0) * 5.0;
    }

    private static YawOffsetOption ResolveYawOption(double deg)
    {
        double snapped = SnapYawChoice(deg);
        return YawOptionCatalog.FirstOrDefault(o => Math.Abs(o.OffsetDeg - snapped) < 0.01)
            ?? YawOptionCatalog[3];
    }

    public bool IsEditable
    {
        get => _isEditable;
        private set
        {
            if (SetProperty(ref _isEditable, value))
            {
                OnPropertyChanged(nameof(HasUniformActiveFill));
                OnPropertyChanged(nameof(AlgorithmSummary));
                OnPropertyChanged(nameof(YawSteerSummary));
            }
        }
    }

    public bool IsYawEditable
    {
        get => _isYawEditable;
        private set
        {
            if (SetProperty(ref _isYawEditable, value))
            {
                OnPropertyChanged(nameof(YawSteerSummary));
            }
        }
    }

    public string PitchDisabledToolTip
    {
        get => _pitchDisabledToolTip;
        private set => SetProperty(ref _pitchDisabledToolTip, value);
    }

    public string YawDisabledToolTip
    {
        get => _yawDisabledToolTip;
        private set => SetProperty(ref _yawDisabledToolTip, value);
    }

    public string PitchSkipBucket { get; private set; } = string.Empty;
    public string YawSkipBucket { get; private set; } = string.Empty;

    public bool IsTransitioning
    {
        get => _isTransitioning;
        private set
        {
            if (SetProperty(ref _isTransitioning, value))
            {
                OnPropertyChanged(nameof(HasUniformActiveFill));
            }
        }
    }

    public bool HasUniformActiveFill => IsEditable && !_isMixedState;
    public string ActiveAlgoDisplayName { get => _activeAlgoDisplayName; private set => SetProperty(ref _activeAlgoDisplayName, value); }
    public string ActiveAlgoStateSubtext { get => _activeAlgoStateSubtext; private set => SetProperty(ref _activeAlgoStateSubtext, value); }
    public Brush ActiveAlgoBrush { get => _activeAlgoBrush; private set => SetProperty(ref _activeAlgoBrush, value); }

    public PitchFeatherAlgorithm CurrentIntendedAlgorithm =>
        _pendingTargetAlgorithm ?? _selectedAlgorithm ?? PitchFeatherAlgorithm.BALANCED_NOMINAL;

    public PitchAlgorithmSpec? SelectedAlgorithmSpec
    {
        get => _selectedAlgorithm.HasValue ? PitchAlgorithmCatalog.Get(_selectedAlgorithm.Value) : null;
        set
        {
            if (value is null || (_selectedAlgorithm.HasValue && value.Algorithm == _selectedAlgorithm.Value)) return;
            _selectedAlgorithm = value.Algorithm;
            OnPropertyChanged();
            OnPropertyChanged(nameof(AlgorithmSummary));
            if (!_suppressDispatch)
            {
                if (!IsFleetMaster)
                {
                    BeginOptimisticTransition(value.Algorithm);
                }
                _onAlgorithmChanged(TurbineId, value.Algorithm);
            }
        }
    }

    public string AlgorithmSummary
    {
        get
        {
            if (IsFleetMaster)
            {
                if (!IsEditable)
                {
                    return "No active turbines available for fleet-wide feathering.";
                }
                return _selectedAlgorithm.HasValue
                    ? $"All active turbines: {PitchAlgorithmCatalog.Get(_selectedAlgorithm.Value).OperationalSummary}"
                    : "Mixed fleet profiles. Select a profile to apply across all active turbines.";
            }

            return PitchAlgorithmCatalog.Get(_selectedAlgorithm ?? PitchFeatherAlgorithm.BALANCED_NOMINAL).OperationalSummary;
        }
    }

    public void BeginOptimisticTransition(PitchFeatherAlgorithm targetAlgo)
    {
        _pendingTargetAlgorithm = targetAlgo;
        _suppressDispatch = true;
        if (_selectedAlgorithm != targetAlgo)
        {
            _selectedAlgorithm = targetAlgo;
            OnPropertyChanged(nameof(SelectedAlgorithmSpec));
            OnPropertyChanged(nameof(AlgorithmSummary));
        }
        _suppressDispatch = false;

        var spec = PitchAlgorithmCatalog.Get(targetAlgo);
        SetMixedState(false);
        IsTransitioning = true;
        ActiveAlgoDisplayName = spec.DisplayName;
        ActiveAlgoStateSubtext = "SLEWING HYDRAULICS • IMPLEMENTING...";
        ActiveAlgoBrush = SlewingTealBrush;
    }

    public void SyncFromFleet(IReadOnlyList<FleetFeatheringRow> memberRows)
    {
        var editable = memberRows.Where(static r => r.IsEditable).ToList();
        if (memberRows.Count == 0)
        {
            UpdateMasterSelections(null, null);
            SetMixedState(true);
            IsEditable = false;
            IsYawEditable = false;
            PitchDisabledToolTip = "No turbines commissioned.";
            YawDisabledToolTip = "No turbines commissioned.";
            IsTransitioning = false;
            ActiveAlgoDisplayName = "NO TURBINES";
            ActiveAlgoStateSubtext = "Build units via Construction...";
            ActiveAlgoBrush = LotoGreyBrush;
            return;
        }

        if (editable.Count == 0)
        {
            UpdateMasterSelections(null, null);
            SetMixedState(true);
            IsEditable = false;
            IsYawEditable = false;
            PitchDisabledToolTip = "All turbines are currently locked or in transition.";
            YawDisabledToolTip = "All turbines are currently locked, parked, or in transition.";
            IsTransitioning = false;
            ActiveAlgoDisplayName = "ALL UNITS LOCKED";
            ActiveAlgoStateSubtext = "LOTO, Hard Lock, or transition active";
            ActiveAlgoBrush = LotoGreyBrush;
            return;
        }

        IsEditable = true;
        int yawEditableCount = memberRows.Count(static r => r.IsYawEditable);
        IsYawEditable = yawEditableCount > 0;
        PitchDisabledToolTip = "Select target blade pitch program for all eligible turbines.";
        YawDisabledToolTip = IsYawEditable
            ? "Select target yaw wake-steering offset for all eligible running turbines."
            : "All turbines are currently parked, locked, or in transition.";
        var distinctAlgos = editable.Select(static r => r.CurrentIntendedAlgorithm).Distinct().ToList();
        var distinctYaws = editable.Select(static r => SnapYawChoice(r.CurrentIntendedYawOffsetDeg)).Distinct().ToList();
        int slewingCount = editable.Count(static r => r.IsTransitioning);

        PitchFeatherAlgorithm? uniformAlgo = distinctAlgos.Count == 1 ? distinctAlgos[0] : null;
        double? uniformYaw = distinctYaws.Count == 1 ? distinctYaws[0] : null;
        UpdateMasterSelections(uniformAlgo, uniformYaw);

        if (uniformAlgo.HasValue)
        {
            var spec = PitchAlgorithmCatalog.Get(uniformAlgo.Value);
            SetMixedState(false);
            ActiveAlgoDisplayName = spec.DisplayName;
            if (slewingCount > 0)
            {
                IsTransitioning = true;
                ActiveAlgoStateSubtext = $"FLEET SLEWING HYDRAULICS ({slewingCount}/{editable.Count})...";
                ActiveAlgoBrush = SlewingTealBrush;
            }
            else
            {
                IsTransitioning = false;
                ActiveAlgoStateSubtext = editable.Count == memberRows.Count
                    ? $"ALL {editable.Count} UNITS • ACTIVE & IMPLEMENTED"
                    : $"{editable.Count}/{memberRows.Count} ACTIVE • IMPLEMENTED";
                ActiveAlgoBrush = ActiveTealBrush;
            }
        }
        else
        {
            SetMixedState(slewingCount == 0);
            IsTransitioning = slewingCount > 0;
            ActiveAlgoDisplayName = "MIXED FLEET PROGRAMS";
            ActiveAlgoStateSubtext = slewingCount > 0
                ? $"SLEWING ({slewingCount}/{editable.Count}) • {distinctAlgos.Count} PROGRAMS"
                : $"{distinctAlgos.Count} programs across {editable.Count} active units";
            ActiveAlgoBrush = slewingCount > 0 ? SlewingTealBrush : MixedSkyBrush;
        }
    }

    private void UpdateMasterSelections(PitchFeatherAlgorithm? algo, double? yawDeg)
    {
        _suppressDispatch = true;
        if (_selectedAlgorithm != algo)
        {
            _selectedAlgorithm = algo;
            OnPropertyChanged(nameof(SelectedAlgorithmSpec));
            OnPropertyChanged(nameof(AlgorithmSummary));
        }
        bool yawChanged = _selectedYawOffsetDeg.HasValue != yawDeg.HasValue
            || (_selectedYawOffsetDeg.HasValue && yawDeg.HasValue && Math.Abs(_selectedYawOffsetDeg.Value - yawDeg.Value) >= 0.01);
        if (yawChanged)
        {
            _selectedYawOffsetDeg = yawDeg;
            OnPropertyChanged(nameof(SelectedYawOffsetDeg));
            OnPropertyChanged(nameof(SelectedYawOption));
            OnPropertyChanged(nameof(YawSteerSummary));
        }
        _suppressDispatch = false;
    }

    private void SetMixedState(bool mixed)
    {
        if (_isMixedState != mixed)
        {
            _isMixedState = mixed;
            OnPropertyChanged(nameof(HasUniformActiveFill));
        }
    }

    public void SyncFromUnit(
        TurbineUnitState unit,
        ConstructionProjectRecord? activeConstruction = null,
        bool stationAuxDeEnergized = false,
        bool? pendingLotoLocked = null)
    {
        var eval = TurbineSupervisoryEligibility.Evaluate(
            unit,
            activeConstruction,
            pendingLotoLocked: pendingLotoLocked,
            stationAuxDeEnergized: stationAuxDeEnergized);
        bool isLoto = eval.IsLotoLocked;
        IsEditable = eval.CanChangePitchProfile;
        IsYawEditable = eval.CanChangeYawOffset;
        PitchDisabledToolTip = eval.CanChangePitchProfile
            ? "Select target blade pitch program (updates immediately; slews physically over time)."
            : eval.PitchProfileDisabledReason;
        YawDisabledToolTip = eval.CanChangeYawOffset
            ? "Select target yaw wake-steering offset (-15 to +15 degrees)."
            : eval.YawOffsetDisabledReason;
        PitchSkipBucket = eval.PitchProfileSkipBucket;
        YawSkipBucket = eval.YawOffsetSkipBucket;
        SetMixedState(false);

        if (_pendingTargetAlgorithm.HasValue
            && unit.PitchAlgorithm == _pendingTargetAlgorithm.Value
            && !unit.TargetPitchAlgorithm.HasValue)
        {
            _pendingTargetAlgorithm = null;
        }
        else if (unit.TargetPitchAlgorithm.HasValue)
        {
            _pendingTargetAlgorithm = unit.TargetPitchAlgorithm.Value;
        }

        PitchFeatherAlgorithm displayedAlgo = unit.TargetPitchAlgorithm
            ?? _pendingTargetAlgorithm
            ?? unit.PitchAlgorithm;

        bool actuating = IsEditable
            && (unit.TargetPitchAlgorithm.HasValue
                || (_pendingTargetAlgorithm.HasValue && _pendingTargetAlgorithm.Value != unit.PitchAlgorithm));

        if (_pendingYawOffsetDeg.HasValue
            && Math.Abs(unit.WakeSteeringOffsetDeg - _pendingYawOffsetDeg.Value) < 0.2
            && !unit.TargetWakeSteeringOffsetDeg.HasValue)
        {
            _pendingYawOffsetDeg = null;
        }
        else if (unit.TargetWakeSteeringOffsetDeg.HasValue)
        {
            _pendingYawOffsetDeg = SnapYawChoice(unit.TargetWakeSteeringOffsetDeg.Value);
        }

        double displayedYaw = SnapYawChoice(unit.TargetWakeSteeringOffsetDeg ?? _pendingYawOffsetDeg ?? unit.WakeSteeringOffsetDeg);

        _suppressDispatch = true;
        if (_selectedAlgorithm != displayedAlgo)
        {
            _selectedAlgorithm = displayedAlgo;
            OnPropertyChanged(nameof(SelectedAlgorithmSpec));
            OnPropertyChanged(nameof(AlgorithmSummary));
        }
        if (!_selectedYawOffsetDeg.HasValue || Math.Abs(_selectedYawOffsetDeg.Value - displayedYaw) >= 0.01)
        {
            _selectedYawOffsetDeg = displayedYaw;
            OnPropertyChanged(nameof(SelectedYawOffsetDeg));
            OnPropertyChanged(nameof(SelectedYawOption));
            OnPropertyChanged(nameof(YawSteerSummary));
        }
        _suppressDispatch = false;

        var spec = PitchAlgorithmCatalog.Get(displayedAlgo);
        if (eval.IsUnderConstruction)
        {
            IsTransitioning = false;
            ActiveAlgoDisplayName = "UNDER CONSTRUCTION";
            ActiveAlgoStateSubtext = "Not yet commissioned";
            ActiveAlgoBrush = LotoGreyBrush;
        }
        else if (unit.EmergencyStopLockout || eval.IsHardLocked)
        {
            IsTransitioning = false;
            ActiveAlgoDisplayName = "EMERGENCY LOCKOUT";
            ActiveAlgoStateSubtext = "Inspection & repair required";
            ActiveAlgoBrush = LockedRedBrush;
        }
        else if (isLoto)
        {
            IsTransitioning = false;
            ActiveAlgoDisplayName = "LOTO (LOCKED OUT)";
            ActiveAlgoStateSubtext = $"Stored: {spec.ShortBadge}";
            ActiveAlgoBrush = LotoGreyBrush;
        }
        else if (!eval.CanChangePitchProfile && !string.IsNullOrWhiteSpace(eval.PitchProfileSkipBucket))
        {
            IsTransitioning = TurbineLockoutPolicy.IsInActiveTransition(unit);
            ActiveAlgoDisplayName = spec.DisplayName;
            ActiveAlgoStateSubtext = $"LOCKED ({eval.PitchProfileSkipBucket.ToUpperInvariant()})";
            ActiveAlgoBrush = LotoGreyBrush;
        }
        else if (actuating)
        {
            IsTransitioning = true;
            ActiveAlgoDisplayName = spec.DisplayName;
            string eta = unit.PitchAlgorithmTransitionTicks > 0
                ? $" (~{unit.PitchAlgorithmTransitionTicks} min remaining)"
                : string.Empty;
            ActiveAlgoStateSubtext = $"SLEWING HYDRAULICS{eta}";
            ActiveAlgoBrush = SlewingTealBrush;
        }
        else
        {
            IsTransitioning = false;
            ActiveAlgoDisplayName = spec.DisplayName;
            ActiveAlgoStateSubtext = "ACTIVE & IMPLEMENTED";
            ActiveAlgoBrush = ActiveTealBrush;
        }
    }

    private static SolidColorBrush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}

/// <summary>
/// Live SCADA ViewModel for Global Prop Feathering Management — tune each turbine's
/// aerodynamic pitch algorithm with immediate selection responsiveness, blinking-blue hydraulic
/// actuation feedback, solid-green active confirmation, and save/recall fleet profiles.
/// </summary>
public sealed partial class GlobalFeatheringViewModel : ObservableBase
{
    private readonly ISimulationSessionHost _session;
    private readonly FeatheringProfileStore _store;
    private int _cmdSeq;
    private string _newProfileName = string.Empty;
    private SavedFeatheringProfile? _selectedProfile;
    private string _statusMessage = "Adjust individual turbine algorithms or recall a saved fleet profile.";
    private string _demandAndWindSummary = string.Empty;

    public GlobalFeatheringViewModel(ISimulationSessionHost session, FeatheringProfileStore store)
    {
        _session = session;
        _store = store;
        _store.EnsureDefaultProfiles(session.CurrentSnapshot.TurbineFleet.Turbines.Select(t => t.TurbineId));

        FleetMasterRow = FleetFeatheringRow.CreateFleetMaster(DispatchFleetAlgorithm, DispatchFleetYawOffset);

        SaveCurrentProfileCommand = new RelayCommand(_ => SaveCurrentMix());
        ApplySelectedProfileCommand = new RelayCommand(_ => ApplySelectedProfile());
        DeleteSelectedProfileCommand = new RelayCommand(_ => DeleteSelectedProfile(), _ => CanDeleteSelectedProfile);
        SetFleetBladeHeaterModeCommand = new RelayCommand(p => SetFleetBladeHeaterMode(p?.ToString()));
        ToggleIceExclusionCommand = new RelayCommand(_ => ToggleIceThrowExclusion());
        SetIceExclusionCommand = new RelayCommand(p => SetIceThrowExclusion(string.Equals(p?.ToString(), "true", StringComparison.OrdinalIgnoreCase)));
        SetFleetHvacModeCommand = new RelayCommand(p => SetFleetHvacMode(p?.ToString()));
        SetFleetHvacCoolingModeCommand = new RelayCommand(p => SetFleetHvacCoolingMode(p?.ToString()));
        SetWildlifePolicyCommand = new RelayCommand(p => SetWildlifePolicy(p?.ToString()));
        ToggleShadowFlickerCommand = new RelayCommand(_ => ToggleShadowFlicker(), _ => ShadowFlickerToggleEnabled);
        SetShadowFlickerCommand = new RelayCommand(p => SetShadowFlicker(string.Equals(p?.ToString(), "true", StringComparison.OrdinalIgnoreCase)), _ => ShadowFlickerToggleEnabled);

        FleetDerate70Command = new RelayCommand(_ => ExecuteFleetSupervisoryAction(FleetSupervisoryAction.DERATE_70), _ => CanFleetDerate70);
        FleetFull100Command = new RelayCommand(_ => ExecuteFleetSupervisoryAction(FleetSupervisoryAction.FULL_100), _ => CanFleetFull100);
        FleetParkCommand = new RelayCommand(_ => ExecuteFleetSupervisoryAction(FleetSupervisoryAction.PARK), _ => CanFleetPark);
        FleetEngageLotoCommand = new RelayCommand(_ => ExecuteFleetSupervisoryAction(FleetSupervisoryAction.ENGAGE_LOTO), _ => CanFleetEngageLoto);
        FleetRemoveLotoCommand = new RelayCommand(_ => ExecuteFleetSupervisoryAction(FleetSupervisoryAction.REMOVE_LOTO), _ => CanFleetRemoveLoto);
        FleetRestartCommand = new RelayCommand(_ => ExecuteFleetSupervisoryAction(FleetSupervisoryAction.RESTART), _ => CanFleetRestart);
        FleetRebootPlcCommand = new RelayCommand(_ => ExecuteFleetSupervisoryAction(FleetSupervisoryAction.REBOOT_PLC), _ => CanFleetRebootPlc);

        InitializeCurtailmentControls(session);
        RefreshProfiles();
        ApplySnapshot(session.CurrentSnapshot);
    }

    public Func<FleetSupervisoryConfirmRequest, bool>? ConfirmFleetSupervisoryAction { get; set; }

    public FleetFeatheringRow FleetMasterRow { get; }
    public ObservableCollection<FleetFeatheringRow> FleetRows { get; } = new();
    public ObservableCollection<SavedFeatheringProfile> SavedProfiles { get; } = new();

    public RelayCommand SaveCurrentProfileCommand { get; }
    public RelayCommand ApplySelectedProfileCommand { get; }
    public RelayCommand DeleteSelectedProfileCommand { get; }
    public RelayCommand SetFleetBladeHeaterModeCommand { get; }
    public RelayCommand ToggleIceExclusionCommand { get; }
    public RelayCommand SetIceExclusionCommand { get; }
    public RelayCommand SetFleetHvacModeCommand { get; }
    public RelayCommand SetFleetHvacCoolingModeCommand { get; }
    public RelayCommand SetWildlifePolicyCommand { get; }
    public RelayCommand ToggleShadowFlickerCommand { get; }
    public RelayCommand SetShadowFlickerCommand { get; }
    public RelayCommand FleetDerate70Command { get; }
    public RelayCommand FleetFull100Command { get; }
    public RelayCommand FleetParkCommand { get; }
    public RelayCommand FleetEngageLotoCommand { get; }
    public RelayCommand FleetRemoveLotoCommand { get; }
    public RelayCommand FleetRestartCommand { get; }
    public RelayCommand FleetRebootPlcCommand { get; }

    private sealed record PendingFleetAction(FleetSupervisoryAction Action, long IssuedTick, HashSet<string> TargetIds);
    private readonly Dictionary<string, double> _pendingFleetDerates = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _pendingFleetLoto = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<FleetSupervisoryAction, FleetSupervisoryPlan> _fleetPlans = new();
    private PendingFleetAction? _pendingFleetAction;

    private static Brush SupervisoryDefaultBorderBrush => ScadaThemeManager.CurrentPalette.BorderMajor;
    private static Brush SupervisoryNominalBgBrush => ScadaThemeManager.CurrentPalette.AccentNomBg;
    private static Brush SupervisoryWarningBgBrush => ScadaThemeManager.CurrentPalette.AccentWarnBg;
    private static Brush SupervisoryCriticalBrush => ScadaThemeManager.CurrentPalette.AccentCrit;
    private static Brush SupervisoryCriticalBgBrush => ScadaThemeManager.CurrentPalette.AccentCritBg;
    private static Brush SupervisoryInfoBrush => ScadaThemeManager.CurrentPalette.AccentInfo;
    private static Brush SupervisoryInfoBgBrush => ScadaThemeManager.CurrentPalette.AccentInfoBg;

    private string _fleetSupervisoryBadgeText = "READY";
    private Brush _fleetSupervisoryBadgeBrush = PolicyNominalBrush;
    private Brush _fleetSupervisoryBadgeBg = SupervisoryNominalBgBrush;
    private Brush _fleetSupervisoryCardBorderBrush = SupervisoryDefaultBorderBrush;
    private string _fleetSupervisorySummary = "Evaluating fleet supervisory readiness...";
    private bool _canFleetDerate70;
    private bool _canFleetFull100;
    private bool _canFleetPark;
    private bool _canFleetEngageLoto;
    private bool _canFleetRemoveLoto;
    private bool _canFleetRestart;
    private bool _canFleetRebootPlc;
    private string _fleetDerate70ToolTip = string.Empty;
    private string _fleetFull100ToolTip = string.Empty;
    private string _fleetParkToolTip = string.Empty;
    private string _fleetEngageLotoToolTip = string.Empty;
    private string _fleetRemoveLotoToolTip = string.Empty;
    private string _fleetRestartToolTip = string.Empty;
    private string _fleetRebootPlcToolTip = string.Empty;

    public string FleetSupervisoryBadgeText { get => _fleetSupervisoryBadgeText; private set => SetProperty(ref _fleetSupervisoryBadgeText, value); }
    public Brush FleetSupervisoryBadgeBrush { get => _fleetSupervisoryBadgeBrush; private set => SetProperty(ref _fleetSupervisoryBadgeBrush, value); }
    public Brush FleetSupervisoryBadgeBg { get => _fleetSupervisoryBadgeBg; private set => SetProperty(ref _fleetSupervisoryBadgeBg, value); }
    public Brush FleetSupervisoryCardBorderBrush { get => _fleetSupervisoryCardBorderBrush; private set => SetProperty(ref _fleetSupervisoryCardBorderBrush, value); }
    public string FleetSupervisorySummary { get => _fleetSupervisorySummary; private set => SetProperty(ref _fleetSupervisorySummary, value); }

    public bool CanFleetDerate70 { get => _canFleetDerate70; private set => SetProperty(ref _canFleetDerate70, value); }
    public bool CanFleetFull100 { get => _canFleetFull100; private set => SetProperty(ref _canFleetFull100, value); }
    public bool CanFleetPark { get => _canFleetPark; private set => SetProperty(ref _canFleetPark, value); }
    public bool CanFleetEngageLoto { get => _canFleetEngageLoto; private set => SetProperty(ref _canFleetEngageLoto, value); }
    public bool CanFleetRemoveLoto { get => _canFleetRemoveLoto; private set => SetProperty(ref _canFleetRemoveLoto, value); }
    public bool CanFleetRestart { get => _canFleetRestart; private set => SetProperty(ref _canFleetRestart, value); }
    public bool CanFleetRebootPlc { get => _canFleetRebootPlc; private set => SetProperty(ref _canFleetRebootPlc, value); }

    public string FleetDerate70ToolTip { get => _fleetDerate70ToolTip; private set => SetProperty(ref _fleetDerate70ToolTip, value); }
    public string FleetFull100ToolTip { get => _fleetFull100ToolTip; private set => SetProperty(ref _fleetFull100ToolTip, value); }
    public string FleetParkToolTip { get => _fleetParkToolTip; private set => SetProperty(ref _fleetParkToolTip, value); }
    public string FleetEngageLotoToolTip { get => _fleetEngageLotoToolTip; private set => SetProperty(ref _fleetEngageLotoToolTip, value); }
    public string FleetRemoveLotoToolTip { get => _fleetRemoveLotoToolTip; private set => SetProperty(ref _fleetRemoveLotoToolTip, value); }
    public string FleetRestartToolTip { get => _fleetRestartToolTip; private set => SetProperty(ref _fleetRestartToolTip, value); }
    public string FleetRebootPlcToolTip { get => _fleetRebootPlcToolTip; private set => SetProperty(ref _fleetRebootPlcToolTip, value); }

    public ActionButtonLifecycleState FleetDerate70ActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState FleetFull100ActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState FleetParkActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState FleetEngageLotoActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState FleetRemoveLotoActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState FleetRestartActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState FleetRebootPlcActionState { get; private set; } = ActionButtonLifecycleState.IDLE;

    public FleetSupervisoryPlan GetFleetPlan(FleetSupervisoryAction action) =>
        _fleetPlans.TryGetValue(action, out var plan)
            ? plan
            : TurbineSupervisoryEligibility.BuildFleetPlan(_session.CurrentSnapshot, action, _pendingFleetDerates, _pendingFleetLoto);

    private string _fleetHeaterSummary = "Fleet Blade Heaters: AUTO • 0 units actively de-icing";
    private string _fleetHvacSummary = "Fleet Nacelle HVAC: FRESH_AIR • Max Filter Fouling: 0% • Air Quality: Clear";
    private string _wildlifePolicySummary = "Wildlife Policy: MANUAL • Avian Radar: 0% • Bat Detector: 0%";
    private string _shadowFlickerSummary = "Shadow Flicker Permit: 0.0 / 30.0 hr annual allowance • Policy: OFF";
    private string _shadowFlickerButtonLabel = "Shadow Flicker Auto-Curtail: OFF";
    private bool _shadowFlickerEnabled;
    private bool? _pendingShadowFlicker;
    private bool _shadowFlickerToggleEnabled = true;
    private Brush _shadowFlickerBrush = PolicyNominalBrush;
    private string _iceExclusionButtonLabel = "Engage Ice-Throw Exclusion Zone";
    private bool _iceExclusionActive;
    private bool? _pendingIceExclusion;
    private BladeHeaterMode? _pendingFleetHeaterMode;
    private HashSet<string> _pendingFleetHeaterTargetIds = new(StringComparer.OrdinalIgnoreCase);
    private HvacRecirculationMode? _pendingFleetHvacMode;
    private HashSet<string> _pendingFleetHvacTargetIds = new(StringComparer.OrdinalIgnoreCase);
    private HvacCoolingMode? _pendingFleetHvacCoolingMode;
    private HashSet<string> _pendingFleetHvacCoolTargetIds = new(StringComparer.OrdinalIgnoreCase);
    private WildlifeCurtailmentPolicy? _pendingWildlifePolicy;
    private static Brush PolicyNominalBrush => ScadaThemeManager.CurrentPalette.AccentNominal;
    private static Brush PolicyWarningBrush => ScadaThemeManager.CurrentPalette.AccentWarn;
    private Brush _iceExclusionBrush = PolicyNominalBrush;
    private Brush _fleetHvacRecircBrush = PolicyNominalBrush;
    private Brush _wildlifePolicyBrush = PolicyNominalBrush;

    public string FleetHeaterSummary { get => _fleetHeaterSummary; private set => SetProperty(ref _fleetHeaterSummary, value); }
    public string FleetHvacSummary { get => _fleetHvacSummary; private set => SetProperty(ref _fleetHvacSummary, value); }
    public string WildlifePolicySummary { get => _wildlifePolicySummary; private set => SetProperty(ref _wildlifePolicySummary, value); }
    public string IceExclusionButtonLabel { get => _iceExclusionButtonLabel; private set => SetProperty(ref _iceExclusionButtonLabel, value); }
    public Brush IceExclusionBrush { get => _iceExclusionBrush; private set => SetProperty(ref _iceExclusionBrush, value); }
    public Brush FleetHvacRecircBrush { get => _fleetHvacRecircBrush; private set => SetProperty(ref _fleetHvacRecircBrush, value); }
    public Brush WildlifePolicyBrush { get => _wildlifePolicyBrush; private set => SetProperty(ref _wildlifePolicyBrush, value); }
    public string ShadowFlickerSummary { get => _shadowFlickerSummary; private set => SetProperty(ref _shadowFlickerSummary, value); }
    public string ShadowFlickerButtonLabel { get => _shadowFlickerButtonLabel; private set => SetProperty(ref _shadowFlickerButtonLabel, value); }
    public Brush ShadowFlickerBrush { get => _shadowFlickerBrush; private set => SetProperty(ref _shadowFlickerBrush, value); }
    public ActionButtonLifecycleState FleetHeaterAutoActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState FleetHeaterOnActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState FleetHeaterOffActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState IceExclusionEnableActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState IceExclusionDisableActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState FleetHvacFreshActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState FleetHvacRecircActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState FleetHvacCoolAutoActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState FleetHvacCoolEcoOffActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState WildlifeManualActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState WildlifeAutoActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState ShadowFlickerEnableActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState ShadowFlickerDisableActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;

    public bool ShadowFlickerToggleEnabled
    {
        get => _shadowFlickerToggleEnabled;
        private set
        {
            if (SetProperty(ref _shadowFlickerToggleEnabled, value))
            {
                ToggleShadowFlickerCommand.RaiseCanExecuteChanged();
                SetShadowFlickerCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string NewProfileName { get => _newProfileName; set => SetProperty(ref _newProfileName, value); }

    public SavedFeatheringProfile? SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (SetProperty(ref _selectedProfile, value))
            {
                OnPropertyChanged(nameof(CanDeleteSelectedProfile));
                OnPropertyChanged(nameof(DeleteProfileToolTip));
                DeleteSelectedProfileCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool CanDeleteSelectedProfile =>
        SelectedProfile is not null
        && !SelectedProfile.IsBuiltIn
        && !FeatheringProfileStore.IsReservedBuiltInName(SelectedProfile.ProfileName);

    public string DeleteProfileToolTip =>
        CanDeleteSelectedProfile
            ? "Delete selected custom feathering profile"
            : $"Built-in '{FeatheringProfileStore.OemDefaultProfileName}' profile cannot be deleted.";

    public string StatusMessage { get => _statusMessage; private set => SetProperty(ref _statusMessage, value); }
    public string DemandAndWindSummary { get => _demandAndWindSummary; private set => SetProperty(ref _demandAndWindSummary, value); }

    public void RefreshTheme()
    {
        ApplySnapshot(_session.CurrentSnapshot);
        FleetMasterRow.RefreshTheme();
        foreach (var row in FleetRows)
        {
            row.RefreshTheme();
        }
    }

    public void ApplySnapshot(ScadaSnapshot snapshot)
    {
        _session.ActionButtons.ReconcileSnapshot(snapshot, suppressEvent: true);
        DemandAndWindSummary =
            $"Live Wind: {snapshot.WeatherSite.FreeStreamWindSpeedMps:F1} m/s @ {snapshot.WeatherSite.WindDirectionDeg:F0}°  •  " +
            $"Ambient: {snapshot.WeatherSite.AmbientTempC:F1}°C  •  POI Export: {snapshot.PlantKpis.TotalOutputMw:F1} MW  •  " +
            $"Grid Demand: {snapshot.PlantBessGrid.GridDemandMw:F1} MW  •  Spot: ${snapshot.PlantBessGrid.SpotPriceUsdPerMwh:F0}/MWh";

        var turbines = snapshot.TurbineFleet.Turbines;
        _iceExclusionActive = snapshot.WeatherSite.IceThrowExclusionActive;
        if (_pendingIceExclusion.HasValue && _pendingIceExclusion.Value == _iceExclusionActive)
        {
            _pendingIceExclusion = null;
        }
        bool effExcl = _pendingIceExclusion ?? _iceExclusionActive;
        IceExclusionButtonLabel = _pendingIceExclusion.HasValue
            ? (_pendingIceExclusion.Value ? "Engaging Ice-Throw Exclusion..." : "Clearing Ice-Throw Exclusion...")
            : (effExcl ? "Ice-Throw Exclusion: ACTIVE (Clear)" : "Ice-Throw Exclusion: CLEAR (Engage)");
        IceExclusionBrush = effExcl ? PolicyWarningBrush : PolicyNominalBrush;

        int heatersActiveCount = turbines.Count(static t => t.SafeTelemetry.HeatersActive);
        int icedCount = turbines.Count(static t => t.BladeIceAccumulationPct >= 5.0);
        double totalHeaterKw = turbines.Sum(static t => t.BladeHeaterDrawMw) * 1000.0;
        if (_pendingFleetHeaterMode.HasValue)
        {
            bool allDone = _pendingFleetHeaterTargetIds.Count == 0
                || _pendingFleetHeaterTargetIds.All(id =>
                {
                    var u = turbines.FirstOrDefault(t => string.Equals(t.TurbineId, id, StringComparison.OrdinalIgnoreCase));
                    return u is null
                        || u.BladeHeaterMode == _pendingFleetHeaterMode.Value
                        || !TurbineSupervisoryEligibility.Evaluate(u, snapshot.WorkEmergency.ActiveConstructionProject, stationAuxDeEnergized: snapshot.PlantBessGrid.AuxBusSource == AuxBusSource.DE_ENERGIZED).CanControlThermalAux;
                });
            if (allDone)
            {
                _pendingFleetHeaterMode = null;
                _pendingFleetHeaterTargetIds.Clear();
            }
        }
        string modeSummary = _pendingFleetHeaterMode.HasValue
            ? $"PENDING → {_pendingFleetHeaterMode.Value}"
            : (turbines.Count == 0 ? "NONE"
                : (turbines.Select(static t => t.BladeHeaterMode).Distinct().Count() == 1
                    ? turbines[0].BladeHeaterMode.ToString()
                    : "MIXED (Per-Turbine)"));
        FleetHeaterSummary =
            $"Fleet Blade Heaters: {modeSummary}  •  Active: {heatersActiveCount}/{turbines.Count} ({totalHeaterKw:F0} kW draw)  •  " +
            $"Iced Rotors (>=5%): {icedCount}  •  Ice-Throw Exclusion: {(effExcl ? "ENGAGED" : "CLEAR")}";

        if (_pendingFleetHvacMode.HasValue)
        {
            bool allDone = _pendingFleetHvacTargetIds.Count == 0
                || _pendingFleetHvacTargetIds.All(id =>
                {
                    var u = turbines.FirstOrDefault(t => string.Equals(t.TurbineId, id, StringComparison.OrdinalIgnoreCase));
                    return u is null
                        || u.HvacRecirculationMode == _pendingFleetHvacMode.Value
                        || !TurbineSupervisoryEligibility.Evaluate(u, snapshot.WorkEmergency.ActiveConstructionProject, stationAuxDeEnergized: snapshot.PlantBessGrid.AuxBusSource == AuxBusSource.DE_ENERGIZED).CanControlThermalAux;
                });
            if (allDone)
            {
                _pendingFleetHvacMode = null;
                _pendingFleetHvacTargetIds.Clear();
            }
        }
        if (_pendingFleetHvacCoolingMode.HasValue)
        {
            bool allDone = _pendingFleetHvacCoolTargetIds.Count == 0
                || _pendingFleetHvacCoolTargetIds.All(id =>
                {
                    var u = turbines.FirstOrDefault(t => string.Equals(t.TurbineId, id, StringComparison.OrdinalIgnoreCase));
                    return u is null
                        || u.HvacCoolingMode == _pendingFleetHvacCoolingMode.Value
                        || !TurbineSupervisoryEligibility.Evaluate(u, snapshot.WorkEmergency.ActiveConstructionProject, stationAuxDeEnergized: snapshot.PlantBessGrid.AuxBusSource == AuxBusSource.DE_ENERGIZED).CanControlThermalAux;
                });
            if (allDone)
            {
                _pendingFleetHvacCoolingMode = null;
                _pendingFleetHvacCoolTargetIds.Clear();
            }
        }
        string hvacModeSummary = _pendingFleetHvacMode.HasValue
            ? $"PENDING → {_pendingFleetHvacMode.Value}"
            : (turbines.Count == 0 ? "NONE"
                : (turbines.Select(static t => t.HvacRecirculationMode).Distinct().Count() == 1
                    ? turbines[0].HvacRecirculationMode.ToString()
                    : "MIXED (Per-Turbine)"));
        double maxFouling = turbines.Count > 0 ? turbines.Max(static t => t.IntakeFilterFoulingPct) : 0.0;
        int thermalDeratedCount = turbines.Count(static t => t.ThermalDerateActive);
        string airQualityNote = snapshot.WeatherSite.DustStormIntensityRatio >= 0.20
            ? $"DUST STORM ({snapshot.WeatherSite.DustStormIntensityRatio * 100.0:F0}%)"
            : (snapshot.WeatherSite.SmokePlumeDensityRatio >= 0.20
                ? $"SMOKE PLUME ({snapshot.WeatherSite.SmokePlumeDensityRatio * 100.0:F0}%)"
                : "Clear");
        FleetHvacSummary =
            $"Fleet Nacelle HVAC: {hvacModeSummary}  •  Air Quality: {airQualityNote}  •  " +
            $"Max Filter Fouling: {maxFouling:F0}%  •  Thermal Derates: {thermalDeratedCount}  •  " +
            $"138kV XFMR Oil: {snapshot.PlantBessGrid.SafeSubstationTelemetry.MainXfmrTopOilTempC:F1}°C";
        bool anyRecirc = _pendingFleetHvacMode == HvacRecirculationMode.SMOKE_RECIRC
            || (!_pendingFleetHvacMode.HasValue && turbines.Any(static t => t.HvacRecirculationMode == HvacRecirculationMode.SMOKE_RECIRC));
        FleetHvacRecircBrush = anyRecirc ? PolicyWarningBrush : PolicyNominalBrush;

        var wx = snapshot.WeatherSite;
        if (_pendingWildlifePolicy.HasValue && wx.WildlifeCurtailmentPolicy == _pendingWildlifePolicy.Value)
        {
            _pendingWildlifePolicy = null;
        }
        var shownWild = _pendingWildlifePolicy ?? wx.WildlifeCurtailmentPolicy;
        string wildModeTxt = _pendingWildlifePolicy.HasValue ? $"PENDING → {_pendingWildlifePolicy.Value}" : wx.WildlifeCurtailmentPolicy.ToString();
        WildlifePolicySummary =
            $"Wildlife Smart Curtailment: {wildModeTxt}  •  Avian Radar: {wx.AvianFlockActivityRatio * 100.0:F0}%  •  " +
            $"Bat Detector: {wx.BatActivityRatio * 100.0:F0}%  •  Status: {(wx.WildlifeCurtailmentActive ? "CURTAILING FOR WILDLIFE" : "Normal")}";
        WildlifePolicyBrush = wx.WildlifeCurtailmentActive || shownWild == WildlifeCurtailmentPolicy.AUTO_SMART
            ? PolicyWarningBrush
            : PolicyNominalBrush;

        bool isOffshore = wx.SiteAccessMode == SiteAccessMode.OFFSHORE;
        ShadowFlickerToggleEnabled = !isOffshore;
        _shadowFlickerEnabled = !isOffshore && wx.ShadowFlickerCurtailmentEnabled;
        if (_pendingShadowFlicker.HasValue && _pendingShadowFlicker.Value == _shadowFlickerEnabled)
        {
            _pendingShadowFlicker = null;
        }
        bool effFlicker = _pendingShadowFlicker ?? _shadowFlickerEnabled;
        if (isOffshore)
        {
            ShadowFlickerButtonLabel = "Shadow Flicker: N/A (Offshore)";
            ShadowFlickerSummary = "Offshore Marine Lease: Residential shadow flicker compliance disabled.";
            ShadowFlickerBrush = PolicyNominalBrush;
        }
        else
        {
            ShadowFlickerButtonLabel = _pendingShadowFlicker.HasValue
                ? (_pendingShadowFlicker.Value ? "Enabling Shadow Flicker..." : "Disabling Shadow Flicker...")
                : (effFlicker ? "Shadow Flicker Auto-Curtail: ON" : "Shadow Flicker Auto-Curtail: OFF");
            ShadowFlickerSummary =
                $"Shadow Flicker Permit: {wx.AnnualShadowFlickerHours:F1} / 30.0 hr annual allowance  •  " +
                $"Sun Envelope: {(wx.ShadowFlickerWindowActive ? "ACTIVE (Clear Sunrise/Sunset)" : "Clear")}";
            ShadowFlickerBrush = wx.ShadowFlickerWindowActive || effFlicker ? PolicyWarningBrush : PolicyNominalBrush;
        }
        bool iceExec = _pendingIceExclusion.HasValue && _pendingIceExclusion.Value != _iceExclusionActive;
        IceExclusionEnableActionState = effExcl ? (iceExec ? ActionButtonLifecycleState.EXECUTING : ActionButtonLifecycleState.CONFIRMED_SELECTED) : ActionButtonLifecycleState.IDLE;
        IceExclusionDisableActionState = !effExcl ? (iceExec ? ActionButtonLifecycleState.EXECUTING : ActionButtonLifecycleState.CONFIRMED_SELECTED) : ActionButtonLifecycleState.IDLE;

        bool heaterExec = _pendingFleetHeaterMode.HasValue;
        BladeHeaterMode? uniformHeater = turbines.Count > 0 && turbines.Select(static t => t.BladeHeaterMode).Distinct().Count() == 1
            ? turbines[0].BladeHeaterMode
            : null;
        BladeHeaterMode? shownHeater = _pendingFleetHeaterMode ?? uniformHeater;
        FleetHeaterAutoActionState = shownHeater == BladeHeaterMode.AUTO ? (heaterExec ? ActionButtonLifecycleState.EXECUTING : ActionButtonLifecycleState.CONFIRMED_SELECTED) : ActionButtonLifecycleState.IDLE;
        FleetHeaterOnActionState = shownHeater == BladeHeaterMode.MANUAL_ON ? (heaterExec ? ActionButtonLifecycleState.EXECUTING : ActionButtonLifecycleState.CONFIRMED_SELECTED) : ActionButtonLifecycleState.IDLE;
        FleetHeaterOffActionState = shownHeater == BladeHeaterMode.OFF ? (heaterExec ? ActionButtonLifecycleState.EXECUTING : ActionButtonLifecycleState.CONFIRMED_SELECTED) : ActionButtonLifecycleState.IDLE;

        bool hvacExec = _pendingFleetHvacMode.HasValue;
        HvacRecirculationMode? uniformHvac = turbines.Count > 0 && turbines.Select(static t => t.HvacRecirculationMode).Distinct().Count() == 1
            ? turbines[0].HvacRecirculationMode
            : null;
        HvacRecirculationMode? shownHvac = _pendingFleetHvacMode ?? uniformHvac;
        FleetHvacFreshActionState = shownHvac == HvacRecirculationMode.FRESH_AIR ? (hvacExec ? ActionButtonLifecycleState.EXECUTING : ActionButtonLifecycleState.CONFIRMED_SELECTED) : ActionButtonLifecycleState.IDLE;
        FleetHvacRecircActionState = shownHvac == HvacRecirculationMode.SMOKE_RECIRC ? (hvacExec ? ActionButtonLifecycleState.EXECUTING : ActionButtonLifecycleState.CONFIRMED_SELECTED) : ActionButtonLifecycleState.IDLE;

        bool wildExec = _pendingWildlifePolicy.HasValue && _pendingWildlifePolicy.Value != wx.WildlifeCurtailmentPolicy;
        WildlifeManualActionState = shownWild == WildlifeCurtailmentPolicy.MANUAL ? (wildExec ? ActionButtonLifecycleState.EXECUTING : ActionButtonLifecycleState.CONFIRMED_SELECTED) : ActionButtonLifecycleState.IDLE;
        WildlifeAutoActionState = shownWild == WildlifeCurtailmentPolicy.AUTO_SMART ? (wildExec ? ActionButtonLifecycleState.EXECUTING : ActionButtonLifecycleState.CONFIRMED_SELECTED) : ActionButtonLifecycleState.IDLE;

        bool flickExec = _pendingShadowFlicker.HasValue && _pendingShadowFlicker.Value != _shadowFlickerEnabled;
        ShadowFlickerEnableActionState = !isOffshore && effFlicker ? (flickExec ? ActionButtonLifecycleState.EXECUTING : ActionButtonLifecycleState.CONFIRMED_SELECTED) : ActionButtonLifecycleState.IDLE;
        ShadowFlickerDisableActionState = !isOffshore && !effFlicker ? (flickExec ? ActionButtonLifecycleState.EXECUTING : ActionButtonLifecycleState.CONFIRMED_SELECTED) : ActionButtonLifecycleState.IDLE;

        OnPropertyChanged(nameof(FleetHeaterAutoActionState));
        OnPropertyChanged(nameof(FleetHeaterOnActionState));
        OnPropertyChanged(nameof(FleetHeaterOffActionState));
        OnPropertyChanged(nameof(IceExclusionEnableActionState));
        OnPropertyChanged(nameof(IceExclusionDisableActionState));
        bool hvacCoolExec = _pendingFleetHvacCoolingMode.HasValue;
        HvacCoolingMode? uniformCool = turbines.Count > 0 && turbines.Select(static t => t.HvacCoolingMode).Distinct().Count() == 1
            ? turbines[0].HvacCoolingMode
            : null;
        HvacCoolingMode? shownCool = _pendingFleetHvacCoolingMode ?? uniformCool;
        FleetHvacCoolAutoActionState = shownCool == HvacCoolingMode.AUTO ? (hvacCoolExec ? ActionButtonLifecycleState.EXECUTING : ActionButtonLifecycleState.CONFIRMED_SELECTED) : ActionButtonLifecycleState.IDLE;
        FleetHvacCoolEcoOffActionState = shownCool == HvacCoolingMode.ECO_OFF ? (hvacCoolExec ? ActionButtonLifecycleState.EXECUTING : ActionButtonLifecycleState.CONFIRMED_SELECTED) : ActionButtonLifecycleState.IDLE;
        OnPropertyChanged(nameof(FleetHvacFreshActionState));
        OnPropertyChanged(nameof(FleetHvacRecircActionState));
        OnPropertyChanged(nameof(FleetHvacCoolAutoActionState));
        OnPropertyChanged(nameof(FleetHvacCoolEcoOffActionState));
        OnPropertyChanged(nameof(WildlifeManualActionState));
        OnPropertyChanged(nameof(WildlifeAutoActionState));
        OnPropertyChanged(nameof(ShadowFlickerEnableActionState));
        OnPropertyChanged(nameof(ShadowFlickerDisableActionState));

        RefreshFleetSupervisoryState(snapshot);
        RefreshCurtailmentFromSnapshot(snapshot);

        var activeProj = snapshot.WorkEmergency.ActiveConstructionProject;
        bool auxDead = snapshot.PlantBessGrid.AuxBusSource == AuxBusSource.DE_ENERGIZED;
        if (FleetRows.Count != turbines.Count)
        {
            FleetRows.Clear();
            foreach (var t in turbines)
            {
                var row = new FleetFeatheringRow(t, DispatchTurbineAlgorithm, DispatchTurbineYawOffset);
                row.SyncFromUnit(t, activeProj, auxDead, ResolvePendingLoto(t));
                FleetRows.Add(row);
            }
            FleetMasterRow.SyncFromFleet(FleetRows);
            return;
        }

        // Update rows IN PLACE so open ComboBoxes and blinking animations never stutter or reset!
        for (int i = 0; i < turbines.Count; i++)
        {
            FleetRows[i].SyncFromUnit(turbines[i], activeProj, auxDead, ResolvePendingLoto(turbines[i]));
        }
        FleetMasterRow.SyncFromFleet(FleetRows);
    }

    private bool? ResolvePendingLoto(TurbineUnitState unit)
    {
        if (_pendingFleetLoto.TryGetValue(unit.TurbineId, out bool pl))
        {
            return pl;
        }
        if (_session.ActionButtons.TryGetPendingByMutex($"{unit.TurbineId.ToUpperInvariant()}:LOTO", out var lotoAct)
            && lotoAct is not null)
        {
            return lotoAct.CommandType == CommandType.ENGAGE_TURBINE_LOTO;
        }
        return null;
    }

    private Dictionary<string, bool> BuildMergedPendingLoto(IReadOnlyList<TurbineUnitState> turbines)
    {
        var merged = new Dictionary<string, bool>(_pendingFleetLoto, StringComparer.OrdinalIgnoreCase);
        foreach (var unit in turbines)
        {
            if (!merged.ContainsKey(unit.TurbineId)
                && _session.ActionButtons.TryGetPendingByMutex($"{unit.TurbineId.ToUpperInvariant()}:LOTO", out var lotoAct)
                && lotoAct is not null)
            {
                merged[unit.TurbineId] = lotoAct.CommandType == CommandType.ENGAGE_TURBINE_LOTO;
            }
        }
        return merged;
    }

    private static string FormatSkipReasons(Dictionary<string, int> counts)
    {
        if (counts.Count == 0) return string.Empty;
        return string.Join(", ", counts
            .OrderByDescending(static kv => kv.Value)
            .ThenBy(static kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(static kv => $"{kv.Value} {kv.Key}"));
    }

    private void DispatchFleetAlgorithm(PitchFeatherAlgorithm algo)
    {
        int ordered = 0;
        var skippedCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in FleetRows)
        {
            if (!row.IsEditable)
            {
                string bucket = string.IsNullOrWhiteSpace(row.PitchSkipBucket) ? "locked" : row.PitchSkipBucket;
                skippedCounts[bucket] = skippedCounts.TryGetValue(bucket, out int c) ? c + 1 : 1;
                continue;
            }
            if (row.CurrentIntendedAlgorithm != algo)
            {
                row.BeginOptimisticTransition(algo);
            }
            SubmitTurbineAlgorithmCommand(row.TurbineId, algo);
            ordered++;
        }

        FleetMasterRow.SyncFromFleet(FleetRows);
        var spec = PitchAlgorithmCatalog.Get(algo);
        int skipped = skippedCounts.Values.Sum();
        StatusMessage = skipped > 0
            ? $"Ordered TUR-000 (All Units) feathering -> '{spec.DisplayName}' across {ordered} eligible turbine(s) ({skipped} skipped: {FormatSkipReasons(skippedCounts)})."
            : $"Ordered TUR-000 (All Units) feathering -> '{spec.DisplayName}' across all {ordered} eligible turbine(s).";
    }

    private void DispatchFleetYawOffset(double offsetDeg)
    {
        int ordered = 0;
        var skippedCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in FleetRows)
        {
            if (!row.IsYawEditable)
            {
                string bucket = string.IsNullOrWhiteSpace(row.YawSkipBucket) ? "locked" : row.YawSkipBucket;
                skippedCounts[bucket] = skippedCounts.TryGetValue(bucket, out int c) ? c + 1 : 1;
                continue;
            }
            row.BeginOptimisticYawOffset(offsetDeg);
            SubmitTurbineYawOffsetCommand(row.TurbineId, offsetDeg);
            ordered++;
        }

        FleetMasterRow.SyncFromFleet(FleetRows);
        int skipped = skippedCounts.Values.Sum();
        StatusMessage = skipped > 0
            ? $"Ordered TUR-000 (All Units) yaw steer -> {offsetDeg:+0;-0;0}° across {ordered} eligible turbine(s) ({skipped} skipped: {FormatSkipReasons(skippedCounts)})."
            : $"Ordered TUR-000 (All Units) yaw steer -> {offsetDeg:+0;-0;0}° across all {ordered} eligible turbine(s).";
    }

    private CommandValidationResult SubmitTurbineAlgorithmCommand(string turbineId, PitchFeatherAlgorithm algo) =>
        _session.SubmitCommand(new CommandEnvelope(
            CommandId: $"gfeath-{Interlocked.Increment(ref _cmdSeq)}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: turbineId,
            CommandType: CommandType.SET_TURBINE_PITCH_ALGORITHM,
            Payload: new Dictionary<string, string> { ["algorithm"] = algo.ToString() }));

    private CommandValidationResult SubmitTurbineYawOffsetCommand(string turbineId, double offsetDeg) =>
        _session.SubmitCommand(new CommandEnvelope(
            CommandId: $"gfeath-yaw-{Interlocked.Increment(ref _cmdSeq)}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: turbineId,
            CommandType: CommandType.SET_WAKE_STEERING_OFFSET,
            Payload: new Dictionary<string, string>
            {
                ["offsetDeg"] = offsetDeg.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)
            }));

    private void DispatchTurbineAlgorithm(string turbineId, PitchFeatherAlgorithm algo)
    {
        var res = SubmitTurbineAlgorithmCommand(turbineId, algo);
        FleetMasterRow.SyncFromFleet(FleetRows);

        var spec = PitchAlgorithmCatalog.Get(algo);
        StatusMessage = res.IsValid
            ? $"Ordered {turbineId} feathering change → '{spec.DisplayName}' (slewing hydraulics...)."
            : (res.RejectionReason ?? "Command rejected.");
    }

    private void DispatchTurbineYawOffset(string turbineId, double offsetDeg)
    {
        var res = SubmitTurbineYawOffsetCommand(turbineId, offsetDeg);
        FleetMasterRow.SyncFromFleet(FleetRows);

        StatusMessage = res.IsValid
            ? $"Ordered {turbineId} yaw wake-steering offset → {offsetDeg:+0;-0;0}° (slewing nacelle...)."
            : (res.RejectionReason ?? "Yaw steering command rejected.");
    }

    private void SaveCurrentMix()
    {
        if (string.IsNullOrWhiteSpace(NewProfileName))
        {
            StatusMessage = "Enter a profile name (e.g., 'High Wind Advisory' or 'Low Demand') before saving.";
            return;
        }

        if (FeatheringProfileStore.IsReservedBuiltInName(NewProfileName))
        {
            StatusMessage = $"'{FeatheringProfileStore.OemDefaultProfileName}' is a built-in profile and cannot be overwritten. Enter a custom profile name.";
            return;
        }

        var mix = FleetRows.Count > 0
            ? FleetRows.ToDictionary(r => r.TurbineId, r => r.CurrentIntendedAlgorithm, StringComparer.Ordinal)
            : _session.CurrentSnapshot.TurbineFleet.Turbines.ToDictionary(t => t.TurbineId, t => t.PitchAlgorithm, StringComparer.Ordinal);
        var yawMix = FleetRows.Count > 0
            ? FleetRows.ToDictionary(r => r.TurbineId, r => r.CurrentIntendedYawOffsetDeg, StringComparer.Ordinal)
            : _session.CurrentSnapshot.TurbineFleet.Turbines.ToDictionary(t => t.TurbineId, t => t.WakeSteeringOffsetDeg, StringComparer.Ordinal);

        var saved = _store.SaveProfile(NewProfileName, $"Saved on Day {_session.CurrentSnapshot.WeatherSite.DayNumber} ({mix.Count} units).", mix, yawMix);
        RefreshProfiles(saved.ProfileName);
        NewProfileName = string.Empty;
        StatusMessage = $"Saved global feathering & yaw profile '{saved.ProfileName}' ({mix.Count} turbines).";
    }

    private void ApplySelectedProfile()
    {
        if (SelectedProfile is null)
        {
            StatusMessage = "Select a saved feathering profile to recall.";
            return;
        }

        bool isOemDefault = SelectedProfile.IsBuiltIn
            || FeatheringProfileStore.IsReservedBuiltInName(SelectedProfile.ProfileName);

        int appliedPitch = 0;
        int appliedYaw = 0;
        int skippedPitch = 0;
        int skippedYaw = 0;
        foreach (var row in FleetRows)
        {
            if (isOemDefault)
            {
                if (row.IsEditable)
                {
                    if (row.CurrentIntendedAlgorithm != PitchFeatherAlgorithm.BALANCED_NOMINAL)
                    {
                        row.BeginOptimisticTransition(PitchFeatherAlgorithm.BALANCED_NOMINAL);
                    }
                    SubmitTurbineAlgorithmCommand(row.TurbineId, PitchFeatherAlgorithm.BALANCED_NOMINAL);
                    appliedPitch++;
                }
                else
                {
                    skippedPitch++;
                }

                if (row.IsYawEditable)
                {
                    if (Math.Abs(row.CurrentIntendedYawOffsetDeg) >= 0.01)
                    {
                        row.BeginOptimisticYawOffset(0.0);
                    }
                    SubmitTurbineYawOffsetCommand(row.TurbineId, 0.0);
                    appliedYaw++;
                }
                else
                {
                    skippedYaw++;
                }
                continue;
            }

            if (row.IsEditable && SelectedProfile.TurbineAlgorithms.TryGetValue(row.TurbineId, out var algo))
            {
                if (row.CurrentIntendedAlgorithm != algo)
                {
                    row.BeginOptimisticTransition(algo);
                }
                SubmitTurbineAlgorithmCommand(row.TurbineId, algo);
                appliedPitch++;
            }
            else if (!row.IsEditable)
            {
                skippedPitch++;
            }

            double targetYaw = SelectedProfile.TurbineYawOffsetsDeg is not null
                && SelectedProfile.TurbineYawOffsetsDeg.TryGetValue(row.TurbineId, out var savedYaw)
                ? savedYaw
                : 0.0;
            if (row.IsYawEditable)
            {
                if (Math.Abs(row.CurrentIntendedYawOffsetDeg - targetYaw) >= 0.01)
                {
                    row.BeginOptimisticYawOffset(targetYaw);
                    SubmitTurbineYawOffsetCommand(row.TurbineId, targetYaw);
                }
                appliedYaw++;
            }
            else
            {
                skippedYaw++;
            }
        }

        FleetMasterRow.SyncFromFleet(FleetRows);
        StatusMessage = (skippedPitch > 0 || skippedYaw > 0)
            ? $"Command queued: Profile '{SelectedProfile.ProfileName}' applied ({appliedPitch} pitch, {appliedYaw} yaw; skipped {skippedPitch} pitch / {skippedYaw} yaw ineligible)."
            : $"Command queued: Profile '{SelectedProfile.ProfileName}' applied to {appliedPitch} eligible turbine(s).";
    }

    private void DeleteSelectedProfile()
    {
        if (SelectedProfile is null) return;
        if (SelectedProfile.IsBuiltIn || FeatheringProfileStore.IsReservedBuiltInName(SelectedProfile.ProfileName))
        {
            StatusMessage = $"'{FeatheringProfileStore.OemDefaultProfileName}' is a built-in profile and cannot be deleted.";
            return;
        }
        string name = SelectedProfile.ProfileName;
        if (_store.DeleteProfile(name))
        {
            RefreshProfiles();
            StatusMessage = $"Deleted saved profile '{name}'.";
        }
    }

    private void RefreshProfiles(string? selectName = null)
    {
        SavedProfiles.Clear();
        foreach (var p in _store.Profiles)
        {
            SavedProfiles.Add(p);
        }

        SelectedProfile = selectName is not null
            ? SavedProfiles.FirstOrDefault(p => string.Equals(p.ProfileName, selectName, StringComparison.OrdinalIgnoreCase))
            : SavedProfiles.FirstOrDefault();
    }

    private void SetFleetBladeHeaterMode(string? rawMode)
    {
        if (string.IsNullOrWhiteSpace(rawMode) || !Enum.TryParse<BladeHeaterMode>(rawMode, true, out var parsed))
        {
            return;
        }

        var snap = _session.CurrentSnapshot;
        var activeProj = snap.WorkEmergency.ActiveConstructionProject;
        bool auxDead = snap.PlantBessGrid.AuxBusSource == AuxBusSource.DE_ENERGIZED;
        var targetIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var skippedCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        string? lastRejection = null;

        foreach (var unit in snap.TurbineFleet.Turbines)
        {
            var eval = TurbineSupervisoryEligibility.Evaluate(unit, activeProj, pendingLotoLocked: ResolvePendingLoto(unit), stationAuxDeEnergized: auxDead);
            if (!eval.CanControlThermalAux)
            {
                string bucket = string.IsNullOrWhiteSpace(eval.ThermalAuxSkipBucket) ? "locked" : eval.ThermalAuxSkipBucket;
                skippedCounts[bucket] = skippedCounts.TryGetValue(bucket, out int c) ? c + 1 : 1;
                continue;
            }

            var res = _session.SubmitAction(new CommandEnvelope(
                CommandId: $"gfeath-heat-{Interlocked.Increment(ref _cmdSeq)}",
                IssuedAtTick: snap.Tick,
                Issuer: CommandIssuer.PLAYER_OPERATOR,
                TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: unit.TurbineId,
                CommandType: CommandType.SET_TURBINE_BLADE_HEATER_MODE,
                Payload: new Dictionary<string, string> { ["mode"] = parsed.ToString() }));

            if (res.IsValid)
            {
                targetIds.Add(unit.TurbineId);
            }
            else
            {
                lastRejection = res.RejectionReason;
            }
        }

        int skipped = skippedCounts.Values.Sum();
        if (targetIds.Count > 0)
        {
            _pendingFleetHeaterMode = parsed;
            _pendingFleetHeaterTargetIds = targetIds;
            StatusMessage = skipped > 0
                ? $"Ordered Blade Heater policy -> {parsed} across {targetIds.Count} eligible turbine(s) ({skipped} skipped: {FormatSkipReasons(skippedCounts)})."
                : $"Ordered fleet-wide Blade Heater policy -> {parsed} across all {targetIds.Count} eligible turbine(s).";
            ApplySnapshot(_session.CurrentSnapshot);
        }
        else
        {
            StatusMessage = skipped > 0
                ? $"Blade Heater command skipped all {skipped} turbine(s) ({FormatSkipReasons(skippedCounts)})."
                : (lastRejection ?? "Blade heater command rejected.");
        }
    }

    private void ToggleIceThrowExclusion()
    {
        bool target = !(_pendingIceExclusion ?? _iceExclusionActive);
        SetIceThrowExclusion(target);
    }

    private void SetIceThrowExclusion(bool target)
    {
        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"gfeath-ice-excl-{Interlocked.Increment(ref _cmdSeq)}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WEATHER_SITE,
            TargetEntityId: "MET-001",
            CommandType: CommandType.ENFORCE_EXCLUSION_LOCKOUT,
            Payload: new Dictionary<string, string> { ["active"] = target ? "true" : "false" }));

        if (res.IsValid)
        {
            _pendingIceExclusion = target;
            StatusMessage = target
                ? "Engaging site-wide Ice-Throw Safety Exclusion Zone (crews held clear of spinning/iced rotors)."
                : "Clearing Ice-Throw Safety Exclusion Zone.";
            ApplySnapshot(_session.CurrentSnapshot);
        }
        else
        {
            StatusMessage = res.RejectionReason ?? "Exclusion zone command rejected.";
        }
    }

    private void SetFleetHvacMode(string? rawMode)
    {
        if (string.IsNullOrWhiteSpace(rawMode) || !Enum.TryParse<HvacRecirculationMode>(rawMode, true, out var parsed))
        {
            return;
        }

        var snap = _session.CurrentSnapshot;
        var activeProj = snap.WorkEmergency.ActiveConstructionProject;
        bool auxDead = snap.PlantBessGrid.AuxBusSource == AuxBusSource.DE_ENERGIZED;
        var targetIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var skippedCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        string? lastRejection = null;

        foreach (var unit in snap.TurbineFleet.Turbines)
        {
            var eval = TurbineSupervisoryEligibility.Evaluate(unit, activeProj, pendingLotoLocked: ResolvePendingLoto(unit), stationAuxDeEnergized: auxDead);
            if (!eval.CanControlThermalAux)
            {
                string bucket = string.IsNullOrWhiteSpace(eval.ThermalAuxSkipBucket) ? "locked" : eval.ThermalAuxSkipBucket;
                skippedCounts[bucket] = skippedCounts.TryGetValue(bucket, out int c) ? c + 1 : 1;
                continue;
            }

            var res = _session.SubmitAction(new CommandEnvelope(
                CommandId: $"gfeath-hvac-{Interlocked.Increment(ref _cmdSeq)}",
                IssuedAtTick: snap.Tick,
                Issuer: CommandIssuer.PLAYER_OPERATOR,
                TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: unit.TurbineId,
                CommandType: CommandType.SET_TURBINE_HVAC_MODE,
                Payload: new Dictionary<string, string> { ["mode"] = parsed.ToString() }));

            if (res.IsValid)
            {
                targetIds.Add(unit.TurbineId);
            }
            else
            {
                lastRejection = res.RejectionReason;
            }
        }

        int skipped = skippedCounts.Values.Sum();
        if (targetIds.Count > 0)
        {
            _pendingFleetHvacMode = parsed;
            _pendingFleetHvacTargetIds = targetIds;
            StatusMessage = skipped > 0
                ? $"Ordered Nacelle HVAC -> {parsed} across {targetIds.Count} eligible turbine(s) ({skipped} skipped: {FormatSkipReasons(skippedCounts)})."
                : $"Ordered fleet-wide Nacelle HVAC -> {parsed} across all {targetIds.Count} eligible turbine(s).";
            ApplySnapshot(_session.CurrentSnapshot);
        }
        else
        {
            StatusMessage = skipped > 0
                ? $"Nacelle HVAC command skipped all {skipped} turbine(s) ({FormatSkipReasons(skippedCounts)})."
                : (lastRejection ?? "HVAC mode command rejected.");
        }
    }

    private void SetFleetHvacCoolingMode(string? rawMode)
    {
        if (string.IsNullOrWhiteSpace(rawMode) || !Enum.TryParse<HvacCoolingMode>(rawMode, true, out var parsed))
        {
            return;
        }

        var snap = _session.CurrentSnapshot;
        var activeProj = snap.WorkEmergency.ActiveConstructionProject;
        bool auxDead = snap.PlantBessGrid.AuxBusSource == AuxBusSource.DE_ENERGIZED;
        var targetIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var skippedCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        string? lastRejection = null;

        foreach (var unit in snap.TurbineFleet.Turbines)
        {
            var eval = TurbineSupervisoryEligibility.Evaluate(unit, activeProj, pendingLotoLocked: ResolvePendingLoto(unit), stationAuxDeEnergized: auxDead);
            if (!eval.CanControlThermalAux)
            {
                string bucket = string.IsNullOrWhiteSpace(eval.ThermalAuxSkipBucket) ? "locked" : eval.ThermalAuxSkipBucket;
                skippedCounts[bucket] = skippedCounts.TryGetValue(bucket, out int c) ? c + 1 : 1;
                continue;
            }

            var res = _session.SubmitAction(new CommandEnvelope(
                CommandId: $"gfeath-hvac-cool-{Interlocked.Increment(ref _cmdSeq)}",
                IssuedAtTick: snap.Tick,
                Issuer: CommandIssuer.PLAYER_OPERATOR,
                TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: unit.TurbineId,
                CommandType: CommandType.SET_TURBINE_HVAC_COOLING_MODE,
                Payload: new Dictionary<string, string> { ["mode"] = parsed.ToString() }));

            if (res.IsValid)
            {
                targetIds.Add(unit.TurbineId);
            }
            else
            {
                lastRejection = res.RejectionReason;
            }
        }

        int skipped = skippedCounts.Values.Sum();
        if (targetIds.Count > 0)
        {
            _pendingFleetHvacCoolingMode = parsed;
            _pendingFleetHvacCoolTargetIds = targetIds;
            StatusMessage = skipped > 0
                ? $"Ordered Active HVAC Chillers -> {parsed} across {targetIds.Count} eligible turbine(s) ({skipped} skipped: {FormatSkipReasons(skippedCounts)})."
                : $"Ordered fleet-wide Active HVAC Chillers -> {parsed} across all {targetIds.Count} eligible turbine(s).";
            ApplySnapshot(_session.CurrentSnapshot);
        }
        else
        {
            StatusMessage = skipped > 0
                ? $"Active cooling command skipped all {skipped} turbine(s) ({FormatSkipReasons(skippedCounts)})."
                : (lastRejection ?? "Fleet active cooling command rejected.");
        }
    }

    private void SetWildlifePolicy(string? rawMode)
    {
        if (string.IsNullOrWhiteSpace(rawMode) || !Enum.TryParse<WildlifeCurtailmentPolicy>(rawMode, true, out var parsed))
        {
            return;
        }

        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"gfeath-wild-{Interlocked.Increment(ref _cmdSeq)}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WEATHER_SITE,
            TargetEntityId: "MET-001",
            CommandType: CommandType.SET_CURTAILMENT_MODE,
            Payload: new Dictionary<string, string> { ["wildlifeMode"] = parsed.ToString() }));

        if (res.IsValid)
        {
            _pendingWildlifePolicy = parsed;
            StatusMessage = parsed == WildlifeCurtailmentPolicy.AUTO_SMART
                ? "Ordered Wildlife Smart Curtailment → AUTO_SMART (active while Avian Radar & Bat Detector remain healthy)."
                : "Ordered Wildlife Curtailment → MANUAL compliance.";
            ApplySnapshot(_session.CurrentSnapshot);
        }
        else
        {
            StatusMessage = res.RejectionReason ?? "Wildlife curtailment command rejected.";
        }
    }

    private void ToggleShadowFlicker()
    {
        if (!ShadowFlickerToggleEnabled) return;
        bool target = !(_pendingShadowFlicker ?? _shadowFlickerEnabled);
        SetShadowFlicker(target);
    }

    private void SetShadowFlicker(bool target)
    {
        if (!ShadowFlickerToggleEnabled) return;
        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"gfeath-flick-{Interlocked.Increment(ref _cmdSeq)}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WEATHER_SITE,
            TargetEntityId: "MET-001",
            CommandType: CommandType.SET_CURTAILMENT_MODE,
            Payload: new Dictionary<string, string> { ["shadowFlickerEnabled"] = target ? "true" : "false" }));

        if (res.IsValid)
        {
            _pendingShadowFlicker = target;
            StatusMessage = target
                ? "Enabled Auto Shadow-Flicker Curtailment during clear sunrise/sunset windows."
                : "Disabled Auto Shadow-Flicker Curtailment.";
            ApplySnapshot(_session.CurrentSnapshot);
        }
        else
        {
            StatusMessage = res.RejectionReason ?? "Shadow flicker command rejected.";
        }
    }

    private void RefreshFleetSupervisoryState(ScadaSnapshot snapshot)
    {
        var turbines = snapshot.TurbineFleet.Turbines;
        var unitById = turbines.ToDictionary(static t => t.TurbineId, StringComparer.OrdinalIgnoreCase);

        // Reconcile pending derate overrides once snapshot confirms or unit locks out.
        foreach (string id in _pendingFleetDerates.Keys.ToList())
        {
            if (!unitById.TryGetValue(id, out var unit)
                || unit.LotoLocked
                || unit.EmergencyStopLockout
                || unit.CatastrophicFailure
                || unit.NacelleFireActive
                || Math.Abs(unit.DerateCapPct - _pendingFleetDerates[id]) < 0.5)
            {
                _pendingFleetDerates.Remove(id);
            }
        }

        // Reconcile pending LOTO overrides once snapshot confirms.
        foreach (string id in _pendingFleetLoto.Keys.ToList())
        {
            if (!unitById.TryGetValue(id, out var unit)
                || (unit.LotoLocked || unit.OperationalState == TurbineOperationalState.LOTO_MAINTENANCE) == _pendingFleetLoto[id])
            {
                _pendingFleetLoto.Remove(id);
            }
        }

        if (_pendingFleetAction is not null)
        {
            bool stillInFlight = _pendingFleetAction.Action switch
            {
                FleetSupervisoryAction.DERATE_70 or FleetSupervisoryAction.FULL_100 => _pendingFleetDerates.Count > 0,
                FleetSupervisoryAction.ENGAGE_LOTO or FleetSupervisoryAction.REMOVE_LOTO => _pendingFleetLoto.Count > 0,
                _ => snapshot.Tick <= _pendingFleetAction.IssuedTick + 1
            };
            if (!stillInFlight)
            {
                _pendingFleetAction = null;
            }
        }

        var mergedPendingLoto = BuildMergedPendingLoto(turbines);
        var derate70Plan = TurbineSupervisoryEligibility.BuildFleetPlan(snapshot, FleetSupervisoryAction.DERATE_70, _pendingFleetDerates, mergedPendingLoto);
        var full100Plan = TurbineSupervisoryEligibility.BuildFleetPlan(snapshot, FleetSupervisoryAction.FULL_100, _pendingFleetDerates, mergedPendingLoto);
        var parkPlan = TurbineSupervisoryEligibility.BuildFleetPlan(snapshot, FleetSupervisoryAction.PARK, _pendingFleetDerates, mergedPendingLoto);
        var engageLotoPlan = TurbineSupervisoryEligibility.BuildFleetPlan(snapshot, FleetSupervisoryAction.ENGAGE_LOTO, _pendingFleetDerates, mergedPendingLoto);
        var removeLotoPlan = TurbineSupervisoryEligibility.BuildFleetPlan(snapshot, FleetSupervisoryAction.REMOVE_LOTO, _pendingFleetDerates, mergedPendingLoto);
        var restartPlan = TurbineSupervisoryEligibility.BuildFleetPlan(snapshot, FleetSupervisoryAction.RESTART, _pendingFleetDerates, mergedPendingLoto);
        var rebootPlcPlan = TurbineSupervisoryEligibility.BuildFleetPlan(snapshot, FleetSupervisoryAction.REBOOT_PLC, _pendingFleetDerates, mergedPendingLoto);

        _fleetPlans[FleetSupervisoryAction.DERATE_70] = derate70Plan;
        _fleetPlans[FleetSupervisoryAction.FULL_100] = full100Plan;
        _fleetPlans[FleetSupervisoryAction.PARK] = parkPlan;
        _fleetPlans[FleetSupervisoryAction.ENGAGE_LOTO] = engageLotoPlan;
        _fleetPlans[FleetSupervisoryAction.REMOVE_LOTO] = removeLotoPlan;
        _fleetPlans[FleetSupervisoryAction.RESTART] = restartPlan;
        _fleetPlans[FleetSupervisoryAction.REBOOT_PLC] = rebootPlcPlan;

        // Compute fleet summary counts and visual states
        int commissionedCount = 0;
        int activeCount = 0;
        int parkedCount = 0;
        int parkedSelectedCount = 0;
        int runningSelectedCount = 0;
        int lotoCount = 0;
        int hardLockedCount = 0;
        int faultedCount = 0;
        int spinningDownCount = 0;
        int startingCount = 0;
        int rebootingPlcCount = 0;
        int nonLockedCapable = 0;
        int at70Count = 0;
        int at100Count = 0;

        bool stationAuxDeEnergized = snapshot.PlantBessGrid.AuxBusSource == AuxBusSource.DE_ENERGIZED;
        foreach (var unit in turbines)
        {
            double? pendingDerate = _pendingFleetDerates.TryGetValue(unit.TurbineId, out double pd) ? pd : null;
            bool? pendingLoto = mergedPendingLoto.TryGetValue(unit.TurbineId, out bool pl) ? pl : null;
            var eval = TurbineSupervisoryEligibility.Evaluate(unit, snapshot.WorkEmergency.ActiveConstructionProject, pendingDerate, pendingLoto, stationAuxDeEnergized: stationAuxDeEnergized);
            if (eval.IsUnderConstruction)
            {
                continue;
            }

            commissionedCount++;
            if (eval.IsParkedSelected) parkedSelectedCount++;
            if (eval.IsRunningSelected) runningSelectedCount++;

            if (eval.IsLotoLocked)
            {
                lotoCount++;
            }
            else if (eval.IsHardLocked)
            {
                hardLockedCount++;
            }
            else
            {
                nonLockedCapable++;
                double effDerate = pendingDerate ?? unit.DerateCapPct;
                if (Math.Abs(effDerate - 70.0) < 0.5) at70Count++;
                else if (effDerate >= 99.5) at100Count++;

                if (unit.OperationalState == TurbineOperationalState.FAULT_TRIP) faultedCount++;
                else if (unit.TransitionPhase == TurbineTransitionPhase.NONE
                    && (unit.ParkedByOperator || unit.OperationalState == TurbineOperationalState.PITCH_TO_FEATHER)) parkedCount++;
                else activeCount++;
            }

            if (unit.TransitionPhase is TurbineTransitionPhase.SPINNING_DOWN_PITCH
                or TurbineTransitionPhase.SPINNING_DOWN_BREAKER
                or TurbineTransitionPhase.SPINNING_DOWN_BRAKE)
            {
                spinningDownCount++;
            }
            else if (unit.TransitionPhase is TurbineTransitionPhase.STARTING_YAW_ALIGNMENT
                or TurbineTransitionPhase.STARTING_BRAKE_RELEASE
                or TurbineTransitionPhase.STARTING_GRID_SYNC)
            {
                startingCount++;
            }
            else if (unit.TransitionPhase == TurbineTransitionPhase.PLC_REBOOTING)
            {
                rebootingPlcCount++;
            }
        }

        bool fleetDerate70Exec = _pendingFleetAction?.Action == FleetSupervisoryAction.DERATE_70;
        bool fleetFull100Exec = _pendingFleetAction?.Action == FleetSupervisoryAction.FULL_100;
        bool fleetParkExec = _pendingFleetAction?.Action == FleetSupervisoryAction.PARK || spinningDownCount > 0;
        bool fleetRunExec = _pendingFleetAction?.Action == FleetSupervisoryAction.RESTART || startingCount > 0;
        bool fleetLotoOnExec = _pendingFleetAction?.Action == FleetSupervisoryAction.ENGAGE_LOTO;
        bool fleetLotoOffExec = _pendingFleetAction?.Action == FleetSupervisoryAction.REMOVE_LOTO;
        bool fleetRebootExec = _pendingFleetAction?.Action == FleetSupervisoryAction.REBOOT_PLC || rebootingPlcCount > 0;

        // Uniform-only selection highlights across commissioned units (mixed fleets leave paired controls unselected so operators can align them).
        bool uniformAt70 = nonLockedCapable > 0 && at70Count == nonLockedCapable && !fleetFull100Exec;
        bool uniformAt100 = nonLockedCapable > 0 && at100Count == nonLockedCapable && !fleetDerate70Exec;
        bool uniformParked = commissionedCount > 0 && parkedSelectedCount == commissionedCount && !fleetRunExec && !fleetLotoOnExec;
        bool uniformRunning = commissionedCount > 0 && runningSelectedCount == commissionedCount && !fleetParkExec && !fleetLotoOnExec;
        bool uniformLotoOn = commissionedCount > 0 && lotoCount == commissionedCount && !fleetLotoOffExec;
        bool uniformLotoOff = commissionedCount > 0 && lotoCount == 0 && !fleetLotoOnExec;

        // Choice-selector behavior: keep uniformly active fleet choices enabled so Teal Selected borders render cleanly (repeat click is a clean no-op).
        CanFleetDerate70 = (!fleetDerate70Exec && derate70Plan.CanExecute) || (uniformAt70 && !fleetDerate70Exec);
        CanFleetFull100 = (!fleetFull100Exec && full100Plan.CanExecute) || (uniformAt100 && !fleetFull100Exec);
        CanFleetPark = (!fleetParkExec && parkPlan.CanExecute) || (uniformParked && !fleetParkExec);
        CanFleetRestart = (!fleetRunExec && restartPlan.CanExecute) || (uniformRunning && !fleetRunExec);
        CanFleetEngageLoto = (!fleetLotoOnExec && engageLotoPlan.CanExecute) || (uniformLotoOn && !fleetLotoOnExec);
        CanFleetRemoveLoto = (!fleetLotoOffExec && removeLotoPlan.CanExecute) || (uniformLotoOff && !fleetLotoOffExec);
        CanFleetRebootPlc = !fleetRebootExec && rebootPlcPlan.CanExecute;

        FleetDerate70ToolTip = uniformAt70 && !derate70Plan.CanExecute
            ? "Active setting: all eligible non-LOTO units are at 70% rated output."
            : TurbineSupervisoryEligibility.FormatFleetButtonToolTip(derate70Plan, "Cap eligible non-LOTO units at 70% rated output.");
        FleetFull100ToolTip = uniformAt100 && !full100Plan.CanExecute
            ? "Active setting: all eligible non-LOTO units are at 100% rated output."
            : TurbineSupervisoryEligibility.FormatFleetButtonToolTip(full100Plan, "Restore 100% rated output limit on eligible non-LOTO units.");
        FleetParkToolTip = uniformParked && !parkPlan.CanExecute
            ? "Active state: all commissioned units are spun down and parked."
            : TurbineSupervisoryEligibility.FormatFleetButtonToolTip(parkPlan, "Spin down and park eligible active units.");
        FleetRestartToolTip = uniformRunning && !restartPlan.CanExecute
            ? "Active state: all commissioned units are online and running."
            : TurbineSupervisoryEligibility.FormatFleetButtonToolTip(restartPlan, "Clear park state and resync eligible parked units.");
        FleetEngageLotoToolTip = uniformLotoOn && !engageLotoPlan.CanExecute
            ? "Active state: LOTO isolation is engaged across all commissioned units."
            : TurbineSupervisoryEligibility.FormatFleetButtonToolTip(engageLotoPlan, "Engage LOTO isolation on safely parked units.");
        FleetRemoveLotoToolTip = uniformLotoOff && !removeLotoPlan.CanExecute
            ? "Active state: LOTO isolation is off across all commissioned units."
            : TurbineSupervisoryEligibility.FormatFleetButtonToolTip(removeLotoPlan, "Remove LOTO isolation from locked-out units.");
        FleetRebootPlcToolTip = TurbineSupervisoryEligibility.FormatFleetButtonToolTip(rebootPlcPlan, "Reboot local PLCs on eligible non-LOTO units.");

        bool hasUncommissionedPad = snapshot.WorkEmergency.ActiveConstructionProject is { Stage: not ConstructionStage.COMMISSIONED };
        string constructionNote = hasUncommissionedPad ? "  •  1 Construction" : string.Empty;
        FleetSupervisorySummary =
            $"Fleet ({turbines.Count}): {activeCount} Online  •  {parkedCount} Parked  •  {lotoCount} LOTO  •  {faultedCount} Faulted  •  {hardLockedCount} Locked Out{constructionNote}";

        if (turbines.Count == 0)
        {
            FleetSupervisoryBadgeText = "NO UNITS";
            FleetSupervisoryBadgeBrush = PolicyWarningBrush;
            FleetSupervisoryBadgeBg = SupervisoryWarningBgBrush;
            FleetSupervisoryCardBorderBrush = SupervisoryDefaultBorderBrush;
        }
        else if (hardLockedCount > 0)
        {
            FleetSupervisoryBadgeText = $"{hardLockedCount} LOCKED OUT";
            FleetSupervisoryBadgeBrush = SupervisoryCriticalBrush;
            FleetSupervisoryBadgeBg = SupervisoryCriticalBgBrush;
            FleetSupervisoryCardBorderBrush = SupervisoryCriticalBrush;
        }
        else if (_pendingFleetAction is not null || spinningDownCount > 0 || startingCount > 0 || rebootingPlcCount > 0)
        {
            FleetSupervisoryBadgeText = "EXECUTING";
            FleetSupervisoryBadgeBrush = SupervisoryInfoBrush;
            FleetSupervisoryBadgeBg = SupervisoryInfoBgBrush;
            FleetSupervisoryCardBorderBrush = SupervisoryDefaultBorderBrush;
        }
        else if (lotoCount > 0 || faultedCount > 0)
        {
            FleetSupervisoryBadgeText = lotoCount > 0 ? $"{lotoCount} LOTO" : $"{faultedCount} FAULTED";
            FleetSupervisoryBadgeBrush = PolicyWarningBrush;
            FleetSupervisoryBadgeBg = SupervisoryWarningBgBrush;
            FleetSupervisoryCardBorderBrush = PolicyWarningBrush;
        }
        else
        {
            FleetSupervisoryBadgeText = "READY";
            FleetSupervisoryBadgeBrush = PolicyNominalBrush;
            FleetSupervisoryBadgeBg = SupervisoryNominalBgBrush;
            FleetSupervisoryCardBorderBrush = SupervisoryDefaultBorderBrush;
        }

        FleetDerate70ActionState = fleetDerate70Exec
            ? ActionButtonLifecycleState.EXECUTING
            : (uniformAt70 ? ActionButtonLifecycleState.CONFIRMED_SELECTED : ActionButtonLifecycleState.IDLE);
        FleetFull100ActionState = fleetFull100Exec
            ? ActionButtonLifecycleState.EXECUTING
            : (uniformAt100 ? ActionButtonLifecycleState.CONFIRMED_SELECTED : ActionButtonLifecycleState.IDLE);
        FleetParkActionState = fleetParkExec
            ? ActionButtonLifecycleState.EXECUTING
            : (uniformParked ? ActionButtonLifecycleState.CONFIRMED_SELECTED : ActionButtonLifecycleState.IDLE);
        FleetEngageLotoActionState = fleetLotoOnExec
            ? ActionButtonLifecycleState.EXECUTING
            : (uniformLotoOn ? ActionButtonLifecycleState.LOTO_SELECTED : ActionButtonLifecycleState.IDLE);
        FleetRemoveLotoActionState = fleetLotoOffExec
            ? ActionButtonLifecycleState.EXECUTING
            : (uniformLotoOff ? ActionButtonLifecycleState.CONFIRMED_SELECTED : ActionButtonLifecycleState.IDLE);
        FleetRestartActionState = fleetRunExec
            ? ActionButtonLifecycleState.EXECUTING
            : (uniformRunning ? ActionButtonLifecycleState.CONFIRMED_SELECTED : ActionButtonLifecycleState.IDLE);
        FleetRebootPlcActionState = fleetRebootExec
            ? ActionButtonLifecycleState.EXECUTING
            : ActionButtonLifecycleState.IDLE;

        OnPropertyChanged(nameof(FleetDerate70ActionState));
        OnPropertyChanged(nameof(FleetFull100ActionState));
        OnPropertyChanged(nameof(FleetParkActionState));
        OnPropertyChanged(nameof(FleetEngageLotoActionState));
        OnPropertyChanged(nameof(FleetRemoveLotoActionState));
        OnPropertyChanged(nameof(FleetRestartActionState));
        OnPropertyChanged(nameof(FleetRebootPlcActionState));

        FleetDerate70Command.RaiseCanExecuteChanged();
        FleetFull100Command.RaiseCanExecuteChanged();
        FleetParkCommand.RaiseCanExecuteChanged();
        FleetEngageLotoCommand.RaiseCanExecuteChanged();
        FleetRemoveLotoCommand.RaiseCanExecuteChanged();
        FleetRestartCommand.RaiseCanExecuteChanged();
        FleetRebootPlcCommand.RaiseCanExecuteChanged();
    }

    private void ExecuteFleetSupervisoryAction(FleetSupervisoryAction action)
    {
        var snap = _session.CurrentSnapshot;
        var plan = TurbineSupervisoryEligibility.BuildFleetPlan(snap, action, _pendingFleetDerates, _pendingFleetLoto);
        if (!plan.CanExecute)
        {
            StatusMessage = action switch
            {
                FleetSupervisoryAction.DERATE_70 => "All eligible non-LOTO units are already at 70% rated limit.",
                FleetSupervisoryAction.FULL_100 => "All eligible non-LOTO units are already at 100% rated limit.",
                FleetSupervisoryAction.PARK => $"Spin-Down / Park already active or unavailable. {plan.FormatSkippedSummary()}",
                FleetSupervisoryAction.RESTART => $"Spin-Up / Run already active or unavailable. {plan.FormatSkippedSummary()}",
                FleetSupervisoryAction.ENGAGE_LOTO => $"LOTO ON already active or unavailable. {plan.FormatSkippedSummary()}",
                FleetSupervisoryAction.REMOVE_LOTO => $"LOTO OFF already active or unavailable. {plan.FormatSkippedSummary()}",
                _ => $"Fleet command unavailable. {plan.FormatSkippedSummary()}"
            };
            RefreshFleetSupervisoryState(snap);
            return;
        }

        var confirmReq = TurbineSupervisoryEligibility.BuildConfirmationRequest(plan, snap.WeatherSite.FreeStreamWindSpeedMps);
        if (ConfirmFleetSupervisoryAction is not null && !ConfirmFleetSupervisoryAction(confirmReq))
        {
            StatusMessage = $"{confirmReq.DialogTitle} cancelled.";
            return;
        }

        (CommandType cmdType, string? derateCapValue, string label) = action switch
        {
            FleetSupervisoryAction.DERATE_70 => (CommandType.SET_TURBINE_DERATE_CAP, "70", "Derate 70%"),
            FleetSupervisoryAction.FULL_100 => (CommandType.SET_TURBINE_DERATE_CAP, "100", "Full 100%"),
            FleetSupervisoryAction.PARK => (CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, null, "Spin-Down / Park"),
            FleetSupervisoryAction.ENGAGE_LOTO => (CommandType.ENGAGE_TURBINE_LOTO, null, "LOTO ON"),
            FleetSupervisoryAction.REMOVE_LOTO => (CommandType.REMOVE_TURBINE_LOTO, null, "LOTO OFF"),
            FleetSupervisoryAction.RESTART => (CommandType.COMMAND_TURBINE_RESTART, null, "Spin-Up / Run"),
            FleetSupervisoryAction.REBOOT_PLC => (CommandType.REBOOT_TURBINE_CONTROLLER, null, "Reboot PLC"),
            FleetSupervisoryAction.EMERGENCY_STOP => (CommandType.EMERGENCY_STOP_TURBINE, null, "FLEET EMERGENCY"),
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, null)
        };

        int sent = 0;
        var sentIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string turbineId in plan.EligibleTurbineIds)
        {
            var payload = derateCapValue is not null
                ? new Dictionary<string, string> { ["derateCapPct"] = derateCapValue }
                : new Dictionary<string, string>();
            var res = _session.SubmitAction(new CommandEnvelope(
                CommandId: $"gfeath-sup-{action.ToString().ToLowerInvariant()}-{Interlocked.Increment(ref _cmdSeq)}",
                IssuedAtTick: snap.Tick,
                Issuer: CommandIssuer.PLAYER_OPERATOR,
                TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbineId,
                CommandType: cmdType,
                Payload: payload));

            if (res.IsValid)
            {
                sent++;
                sentIds.Add(turbineId);
                if (action == FleetSupervisoryAction.DERATE_70) _pendingFleetDerates[turbineId] = 70.0;
                else if (action == FleetSupervisoryAction.FULL_100) _pendingFleetDerates[turbineId] = 100.0;
                else if (action == FleetSupervisoryAction.ENGAGE_LOTO) _pendingFleetLoto[turbineId] = true;
                else if (action == FleetSupervisoryAction.REMOVE_LOTO) _pendingFleetLoto[turbineId] = false;
            }
        }

        if (sent > 0)
        {
            _pendingFleetAction = new PendingFleetAction(action, snap.Tick, sentIds);
            string unitWord = sent == 1 ? "unit" : "units";
            StatusMessage = plan.SkippedCount > 0
                ? $"Queued {label} on {sent} {unitWord}. {plan.FormatSkippedSummary()}"
                : $"Queued {label} across all {sent} eligible {unitWord}.";
            ApplySnapshot(_session.CurrentSnapshot);
        }
        else
        {
            StatusMessage = $"{label} rejected across eligible units.";
        }
    }

    private static SolidColorBrush FreezePolicy(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
