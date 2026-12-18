using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using WindPark.Adapters.CommandRouter;
using WindPark.Adapters.Presets;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public sealed record YawOffsetOption(double OffsetDeg, string DisplayName, string ShortCaption);

public sealed class FleetFeatheringRow : ObservableBase
{
    public const string FleetMasterTurbineId = "TUR-000";

    private static readonly Brush ActiveTealBrush = Freeze(Color.FromRgb(45, 212, 191));
    private static readonly Brush SlewingTealBrush = ActiveTealBrush;
    private static readonly Brush MixedSkyBrush = Freeze(Color.FromRgb(56, 189, 248));
    private static readonly Brush LockedRedBrush = Freeze(Color.FromRgb(244, 63, 94));
    private static readonly Brush LotoGreyBrush = Freeze(Color.FromRgb(156, 163, 175));
    private static readonly Brush NormalRowBgBrush = Freeze(Color.FromRgb(26, 36, 48));
    private static readonly Brush NormalRowBorderBrush = Freeze(Color.FromRgb(42, 57, 74));
    private static readonly Brush MasterRowBgBrush = Freeze(Color.FromRgb(22, 33, 46));
    private static readonly Brush MasterRowBorderBrush = Freeze(Color.FromRgb(51, 70, 92));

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
            IsTransitioning = false;
            ActiveAlgoDisplayName = "ALL UNITS LOCKED";
            ActiveAlgoStateSubtext = "LOTO or E-Stop active on all units";
            ActiveAlgoBrush = LotoGreyBrush;
            return;
        }

        IsEditable = true;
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

    public void SyncFromUnit(TurbineUnitState unit)
    {
        bool isLoto = unit.LotoLocked || unit.OperationalState == TurbineOperationalState.LOTO_MAINTENANCE;
        IsEditable = !unit.EmergencyStopLockout && !isLoto;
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
        if (unit.EmergencyStopLockout)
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
public sealed class GlobalFeatheringViewModel : ObservableBase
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
        SetWildlifePolicyCommand = new RelayCommand(p => SetWildlifePolicy(p?.ToString()));
        ToggleShadowFlickerCommand = new RelayCommand(_ => ToggleShadowFlicker(), _ => ShadowFlickerToggleEnabled);
        SetShadowFlickerCommand = new RelayCommand(p => SetShadowFlicker(string.Equals(p?.ToString(), "true", StringComparison.OrdinalIgnoreCase)), _ => ShadowFlickerToggleEnabled);

        RefreshProfiles();
        ApplySnapshot(session.CurrentSnapshot);
    }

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
    public RelayCommand SetWildlifePolicyCommand { get; }
    public RelayCommand ToggleShadowFlickerCommand { get; }
    public RelayCommand SetShadowFlickerCommand { get; }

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
    private HvacRecirculationMode? _pendingFleetHvacMode;
    private WildlifeCurtailmentPolicy? _pendingWildlifePolicy;
    private static readonly Brush PolicyNominalBrush = FreezePolicy(Color.FromRgb(45, 212, 191));
    private static readonly Brush PolicyWarningBrush = FreezePolicy(Color.FromRgb(250, 204, 21));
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
    public ScadaButtonVisualState FleetHeaterAutoVisualState { get; private set; } = ScadaButtonVisualState.Selected;
    public ScadaButtonVisualState FleetHeaterOnVisualState { get; private set; } = ScadaButtonVisualState.Normal;
    public ScadaButtonVisualState FleetHeaterOffVisualState { get; private set; } = ScadaButtonVisualState.Normal;
    public ScadaButtonVisualState IceExclusionEnableVisualState { get; private set; } = ScadaButtonVisualState.Normal;
    public ScadaButtonVisualState IceExclusionDisableVisualState { get; private set; } = ScadaButtonVisualState.Selected;
    public ScadaButtonVisualState FleetHvacFreshVisualState { get; private set; } = ScadaButtonVisualState.Selected;
    public ScadaButtonVisualState FleetHvacRecircVisualState { get; private set; } = ScadaButtonVisualState.Normal;
    public ScadaButtonVisualState WildlifeManualVisualState { get; private set; } = ScadaButtonVisualState.Selected;
    public ScadaButtonVisualState WildlifeAutoVisualState { get; private set; } = ScadaButtonVisualState.Normal;
    public ScadaButtonVisualState ShadowFlickerEnableVisualState { get; private set; } = ScadaButtonVisualState.Normal;
    public ScadaButtonVisualState ShadowFlickerDisableVisualState { get; private set; } = ScadaButtonVisualState.Selected;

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

    public void ApplySnapshot(ScadaSnapshot snapshot)
    {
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
        if (_pendingFleetHeaterMode.HasValue && turbines.All(t => t.BladeHeaterMode == _pendingFleetHeaterMode.Value))
        {
            _pendingFleetHeaterMode = null;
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

        if (_pendingFleetHvacMode.HasValue && turbines.All(t => t.HvacRecirculationMode == _pendingFleetHvacMode.Value))
        {
            _pendingFleetHvacMode = null;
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
        IceExclusionEnableVisualState = effExcl ? (iceExec ? ScadaButtonVisualState.Executing : ScadaButtonVisualState.Selected) : ScadaButtonVisualState.Normal;
        IceExclusionDisableVisualState = !effExcl ? (iceExec ? ScadaButtonVisualState.Executing : ScadaButtonVisualState.Selected) : ScadaButtonVisualState.Normal;

        bool heaterExec = _pendingFleetHeaterMode.HasValue;
        BladeHeaterMode? uniformHeater = turbines.Count > 0 && turbines.Select(static t => t.BladeHeaterMode).Distinct().Count() == 1
            ? turbines[0].BladeHeaterMode
            : null;
        BladeHeaterMode? shownHeater = _pendingFleetHeaterMode ?? uniformHeater;
        FleetHeaterAutoVisualState = shownHeater == BladeHeaterMode.AUTO ? (heaterExec ? ScadaButtonVisualState.Executing : ScadaButtonVisualState.Selected) : ScadaButtonVisualState.Normal;
        FleetHeaterOnVisualState = shownHeater == BladeHeaterMode.MANUAL_ON ? (heaterExec ? ScadaButtonVisualState.Executing : ScadaButtonVisualState.Selected) : ScadaButtonVisualState.Normal;
        FleetHeaterOffVisualState = shownHeater == BladeHeaterMode.OFF ? (heaterExec ? ScadaButtonVisualState.Executing : ScadaButtonVisualState.Selected) : ScadaButtonVisualState.Normal;

        bool hvacExec = _pendingFleetHvacMode.HasValue;
        HvacRecirculationMode? uniformHvac = turbines.Count > 0 && turbines.Select(static t => t.HvacRecirculationMode).Distinct().Count() == 1
            ? turbines[0].HvacRecirculationMode
            : null;
        HvacRecirculationMode? shownHvac = _pendingFleetHvacMode ?? uniformHvac;
        FleetHvacFreshVisualState = shownHvac == HvacRecirculationMode.FRESH_AIR ? (hvacExec ? ScadaButtonVisualState.Executing : ScadaButtonVisualState.Selected) : ScadaButtonVisualState.Normal;
        FleetHvacRecircVisualState = shownHvac == HvacRecirculationMode.SMOKE_RECIRC ? (hvacExec ? ScadaButtonVisualState.Executing : ScadaButtonVisualState.Selected) : ScadaButtonVisualState.Normal;

        bool wildExec = _pendingWildlifePolicy.HasValue && _pendingWildlifePolicy.Value != wx.WildlifeCurtailmentPolicy;
        WildlifeManualVisualState = shownWild == WildlifeCurtailmentPolicy.MANUAL ? (wildExec ? ScadaButtonVisualState.Executing : ScadaButtonVisualState.Selected) : ScadaButtonVisualState.Normal;
        WildlifeAutoVisualState = shownWild == WildlifeCurtailmentPolicy.AUTO_SMART ? (wildExec ? ScadaButtonVisualState.Executing : ScadaButtonVisualState.Selected) : ScadaButtonVisualState.Normal;

        bool flickExec = _pendingShadowFlicker.HasValue && _pendingShadowFlicker.Value != _shadowFlickerEnabled;
        ShadowFlickerEnableVisualState = !isOffshore && effFlicker ? (flickExec ? ScadaButtonVisualState.Executing : ScadaButtonVisualState.Selected) : ScadaButtonVisualState.Normal;
        ShadowFlickerDisableVisualState = !isOffshore && !effFlicker ? (flickExec ? ScadaButtonVisualState.Executing : ScadaButtonVisualState.Selected) : ScadaButtonVisualState.Normal;

        OnPropertyChanged(nameof(FleetHeaterAutoVisualState));
        OnPropertyChanged(nameof(FleetHeaterOnVisualState));
        OnPropertyChanged(nameof(FleetHeaterOffVisualState));
        OnPropertyChanged(nameof(IceExclusionEnableVisualState));
        OnPropertyChanged(nameof(IceExclusionDisableVisualState));
        OnPropertyChanged(nameof(FleetHvacFreshVisualState));
        OnPropertyChanged(nameof(FleetHvacRecircVisualState));
        OnPropertyChanged(nameof(WildlifeManualVisualState));
        OnPropertyChanged(nameof(WildlifeAutoVisualState));
        OnPropertyChanged(nameof(ShadowFlickerEnableVisualState));
        OnPropertyChanged(nameof(ShadowFlickerDisableVisualState));

        if (FleetRows.Count != turbines.Count)
        {
            FleetRows.Clear();
            foreach (var t in turbines)
            {
                FleetRows.Add(new FleetFeatheringRow(t, DispatchTurbineAlgorithm, DispatchTurbineYawOffset));
            }
            FleetMasterRow.SyncFromFleet(FleetRows);
            return;
        }

        // Update rows IN PLACE so open ComboBoxes and blinking animations never stutter or reset!
        for (int i = 0; i < turbines.Count; i++)
        {
            FleetRows[i].SyncFromUnit(turbines[i]);
        }
        FleetMasterRow.SyncFromFleet(FleetRows);
    }

    private void DispatchFleetAlgorithm(PitchFeatherAlgorithm algo)
    {
        int ordered = 0;
        int skipped = 0;
        foreach (var row in FleetRows)
        {
            if (!row.IsEditable)
            {
                skipped++;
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
        StatusMessage = skipped > 0
            ? $"Ordered TUR-000 (All Units) feathering → '{spec.DisplayName}' across {ordered} active turbine(s) ({skipped} locked/LOTO skipped)."
            : $"Ordered TUR-000 (All Units) feathering → '{spec.DisplayName}' across all {ordered} active turbine(s).";
    }

    private void DispatchFleetYawOffset(double offsetDeg)
    {
        int ordered = 0;
        int skipped = 0;
        foreach (var row in FleetRows)
        {
            if (!row.IsEditable)
            {
                skipped++;
                continue;
            }
            row.BeginOptimisticYawOffset(offsetDeg);
            SubmitTurbineYawOffsetCommand(row.TurbineId, offsetDeg);
            ordered++;
        }

        FleetMasterRow.SyncFromFleet(FleetRows);
        StatusMessage = skipped > 0
            ? $"Ordered TUR-000 (All Units) yaw steer → {offsetDeg:+0;-0;0}° across {ordered} active turbine(s) ({skipped} locked/LOTO skipped)."
            : $"Ordered TUR-000 (All Units) yaw steer → {offsetDeg:+0;-0;0}° across all {ordered} active turbine(s).";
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

        int applied = 0;
        foreach (var row in FleetRows)
        {
            if (!row.IsEditable) continue;

            if (isOemDefault)
            {
                if (row.CurrentIntendedAlgorithm != PitchFeatherAlgorithm.BALANCED_NOMINAL)
                {
                    row.BeginOptimisticTransition(PitchFeatherAlgorithm.BALANCED_NOMINAL);
                }
                SubmitTurbineAlgorithmCommand(row.TurbineId, PitchFeatherAlgorithm.BALANCED_NOMINAL);

                if (Math.Abs(row.CurrentIntendedYawOffsetDeg) >= 0.01)
                {
                    row.BeginOptimisticYawOffset(0.0);
                }
                SubmitTurbineYawOffsetCommand(row.TurbineId, 0.0);
                applied++;
                continue;
            }

            if (SelectedProfile.TurbineAlgorithms.TryGetValue(row.TurbineId, out var algo))
            {
                if (row.CurrentIntendedAlgorithm != algo)
                {
                    row.BeginOptimisticTransition(algo);
                }
                SubmitTurbineAlgorithmCommand(row.TurbineId, algo);
                applied++;
            }

            double targetYaw = SelectedProfile.TurbineYawOffsetsDeg is not null
                && SelectedProfile.TurbineYawOffsetsDeg.TryGetValue(row.TurbineId, out var savedYaw)
                ? savedYaw
                : 0.0;
            if (Math.Abs(row.CurrentIntendedYawOffsetDeg - targetYaw) >= 0.01)
            {
                row.BeginOptimisticYawOffset(targetYaw);
                SubmitTurbineYawOffsetCommand(row.TurbineId, targetYaw);
            }
        }

        FleetMasterRow.SyncFromFleet(FleetRows);
        StatusMessage = $"Command queued: Profile '{SelectedProfile.ProfileName}' applied to {applied} active turbine(s).";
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

        var res = _session.SubmitCommand(new CommandEnvelope(
            CommandId: $"gfeath-heat-{Interlocked.Increment(ref _cmdSeq)}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: null,
            CommandType: CommandType.SET_TURBINE_BLADE_HEATER_MODE,
            Payload: new Dictionary<string, string> { ["mode"] = parsed.ToString() }));

        if (res.IsValid)
        {
            _pendingFleetHeaterMode = parsed;
            StatusMessage = $"Ordered fleet-wide Blade Heater policy → {parsed} across all turbines.";
            ApplySnapshot(_session.CurrentSnapshot);
        }
        else
        {
            StatusMessage = res.RejectionReason ?? "Blade heater command rejected.";
        }
    }

    private void ToggleIceThrowExclusion()
    {
        bool target = !(_pendingIceExclusion ?? _iceExclusionActive);
        SetIceThrowExclusion(target);
    }

    private void SetIceThrowExclusion(bool target)
    {
        var res = _session.SubmitCommand(new CommandEnvelope(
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

        var res = _session.SubmitCommand(new CommandEnvelope(
            CommandId: $"gfeath-hvac-{Interlocked.Increment(ref _cmdSeq)}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: null,
            CommandType: CommandType.SET_TURBINE_HVAC_MODE,
            Payload: new Dictionary<string, string> { ["mode"] = parsed.ToString() }));

        if (res.IsValid)
        {
            _pendingFleetHvacMode = parsed;
            StatusMessage = parsed == HvacRecirculationMode.SMOKE_RECIRC
                ? "Ordered fleet-wide Nacelle HVAC → SMOKE_RECIRC (-80% particulate fouling, +6.5°C internal offset)."
                : "Ordered fleet-wide Nacelle HVAC → FRESH_AIR (nominal external cooling).";
            ApplySnapshot(_session.CurrentSnapshot);
        }
        else
        {
            StatusMessage = res.RejectionReason ?? "HVAC mode command rejected.";
        }
    }

    private void SetWildlifePolicy(string? rawMode)
    {
        if (string.IsNullOrWhiteSpace(rawMode) || !Enum.TryParse<WildlifeCurtailmentPolicy>(rawMode, true, out var parsed))
        {
            return;
        }

        var res = _session.SubmitCommand(new CommandEnvelope(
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
        var res = _session.SubmitCommand(new CommandEnvelope(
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

    private static SolidColorBrush FreezePolicy(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
