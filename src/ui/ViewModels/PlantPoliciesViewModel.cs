using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

/// <summary>
/// ViewModel for the dedicated PlantPoliciesWindow (BL-160):
/// Tab 0 (Grid &amp; Export): Manual POI Export Cap and Economic Curtailment Floor (SUB-001).
/// Tab 1 (Site &amp; Wildlife): Ice-Throw Safety Exclusion, discrete Avian Radar &amp; Bat Corridor
/// curtailment, and read-only automatic onshore Shadow Flicker service status.
/// Implements the full 4-step ScadaActionButtonTracker contract with zero local bool shortcuts.
/// </summary>
public sealed class PlantPoliciesViewModel : ObservableBase, IDisposable
{
    public const double MinManualPoiCapMw = 0.0;
    public const double MaxManualPoiCapMw = 2000.0;
    public const double MinEconomicFloorUsdPerMwh = -100.0;
    public const double MaxEconomicFloorUsdPerMwh = 150.0;

    private readonly ISimulationSessionHost _session;
    private readonly Dispatcher? _ownerDispatcher;
    private volatile bool _isCleanedUp;
    private ScadaSnapshot _lastSnapshot;
    private long _cmdSeq;

    private int _selectedTabIndex;
    private string _subtitle = string.Empty;
    private string _statusBadgeText = "NOMINAL";
    private string _statusMessageText = string.Empty;
    private Brush _statusAccentBrush = Brushes.Gray;
    private Brush _statusBadgeBgBrush = Brushes.Transparent;

    // Tab 0: Grid & Export
    private string _manualPoiCapText = string.Empty;
    private string _poiWindGenDisplay = "0.0 MW";
    private string _poiNetExportDisplay = "0.0 MW";
    private string _poiGridDemandDisplay = "0.0 MW";
    private string _poiActiveCapDisplay = "0.0 MW";
    private string _poiCurtailmentCauseDisplay = "NONE";
    private string _poiBessHeadroomDisplay = "0.0 MW";
    private string _poiSpilledDisplay = "0.0 MWh";
    private string _poiManualCapBadgeText = "UNLIMITED";
    private Brush _poiManualCapBadgeBrush = Brushes.Gray;

    private string _econFloorText = "0";
    private string _econSpotPriceDisplay = "$0.00/MWh";
    private string _econPpaSplitDisplay = "0% PPA";
    private string _econBessCapturedDisplay = "0.0 MWh";
    private string _econLostMwhDisplay = "0.0 MWh";
    private string _econStatusBadgeText = "DISABLED";
    private Brush _econStatusBadgeBrush = Brushes.Gray;
    private bool _econCurtailEnabled;

    // Tab 1: Site & Wildlife
    private string _iceRiskDisplay = "0%";
    private string _iceAmbientDisplay = "0.0 C";
    private string _iceMaxBladeDisplay = "0%";
    private string _iceUnitsDisplay = "0 units";
    private string _iceCrewAccessDisplay = "OPEN";
    private string _iceStatusBadgeText = "OPEN";
    private Brush _iceStatusBadgeBrush = Brushes.Gray;

    private string _avianSensorStatusDisplay = "ONLINE";
    private string _avianActivityDisplay = "0%";
    private string _avianStatusBadgeText = "DISABLED";
    private Brush _avianStatusBadgeBrush = Brushes.Gray;
    private string _avianCurtailStateDisplay = "Standby";

    private string _batSensorStatusDisplay = "ONLINE";
    private string _batActivityDisplay = "0%";
    private string _batWindGateDisplay = "0.0 m/s";
    private string _batUltrasonicCountDisplay = "0 units";
    private string _batStatusBadgeText = "DISABLED";
    private Brush _batStatusBadgeBrush = Brushes.Gray;
    private string _batCurtailStateDisplay = "Standby";

    private string _shadowStatusBadgeText = "STANDBY";
    private Brush _shadowStatusBadgeBrush = Brushes.Gray;
    private string _shadowWindowsDisplay = "06:15-06:45, 18:00-18:30 (Clear Sky)";
    private string _shadowPerimeterDisplay = "None";
    private string _shadowDetailDisplay = "Automatic onshore sunrise/sunset service. Zero operator control or fines.";

    private bool _avianSiteApplicable = true;
    private bool _batSiteApplicable = true;
    private bool _shadowSiteApplicable = true;
    private string _batSeasonSummaryDisplay = string.Empty;
    private bool _isOffshore;

    public RelayCommand ApplyManualPoiCapCommand { get; }
    public RelayCommand ClearManualPoiCapCommand { get; }
    public RelayCommand SetEconomicCurtailmentEnabledCommand { get; }
    public RelayCommand ApplyEconomicFloorCommand { get; }
    public RelayCommand SetIceExclusionCommand { get; }
    public RelayCommand SetAvianCurtailmentCommand { get; }
    public RelayCommand SetBatCurtailmentCommand { get; }

    public ActionButtonLifecycleState SetPoiCapActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState ClearPoiCapActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState EconEnableActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState EconDisableActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState EconApplyFloorActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState IceEnableActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState IceDisableActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState AvianEnableActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState AvianDisableActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState BatEnableActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState BatDisableActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;

    public PlantPoliciesViewModel(ISimulationSessionHost session, int initialTabIndex = 0)
    {
        _session = session;
        _lastSnapshot = session.CurrentSnapshot;
        _selectedTabIndex = Math.Clamp(initialTabIndex, 0, 1);

        var plant = _lastSnapshot.PlantBessGrid;
        _manualPoiCapText = plant.ManualPoiCapMw.HasValue
            ? plant.ManualPoiCapMw.Value.ToString("F1", CultureInfo.InvariantCulture)
            : string.Empty;
        _econFloorText = plant.EconomicCurtailmentFloorUsdPerMwh.ToString("F0", CultureInfo.InvariantCulture);
        _econCurtailEnabled = plant.EconomicCurtailmentEnabled;

        ApplyManualPoiCapCommand = new RelayCommand(_ => ApplyManualPoiCap(clear: false));
        ClearManualPoiCapCommand = new RelayCommand(_ => ApplyManualPoiCap(clear: true));
        SetEconomicCurtailmentEnabledCommand = new RelayCommand(p => SetEconomicCurtailmentEnabled(ParseBool(p)));
        ApplyEconomicFloorCommand = new RelayCommand(_ => ApplyEconomicFloor());
        SetIceExclusionCommand = new RelayCommand(p => SetIceExclusion(ParseBool(p)));
        SetAvianCurtailmentCommand = new RelayCommand(p => SetAvianCurtailment(ParseBool(p)));
        SetBatCurtailmentCommand = new RelayCommand(p => SetBatCurtailment(ParseBool(p)));

        _ownerDispatcher = UiDispatcher.CaptureOwner();
        _session.ActionButtons.StatesChanged += OnActionButtonStatesChanged;
        ApplySnapshot(_lastSnapshot);
    }

    public void Dispose() => Cleanup();

    public void Cleanup()
    {
        _isCleanedUp = true;
        _session.ActionButtons.StatesChanged -= OnActionButtonStatesChanged;
    }

    public void RefreshTheme() => ApplySnapshot(_lastSnapshot);

    private void OnActionButtonStatesChanged() =>
        UiDispatcher.Marshal(_ownerDispatcher, () =>
        {
            if (!_isCleanedUp)
            {
                RefreshActionButtonStates();
            }
        }, () => _isCleanedUp);

    public int SelectedTabIndex { get => _selectedTabIndex; set => SetProperty(ref _selectedTabIndex, value); }
    public string Subtitle { get => _subtitle; private set => SetProperty(ref _subtitle, value); }
    public string StatusBadgeText { get => _statusBadgeText; private set => SetProperty(ref _statusBadgeText, value); }
    public string StatusMessageText { get => _statusMessageText; private set => SetProperty(ref _statusMessageText, value); }
    public Brush StatusAccentBrush { get => _statusAccentBrush; private set => SetProperty(ref _statusAccentBrush, value); }
    public Brush StatusBadgeBgBrush { get => _statusBadgeBgBrush; private set => SetProperty(ref _statusBadgeBgBrush, value); }

    public string ManualPoiCapText { get => _manualPoiCapText; set => SetProperty(ref _manualPoiCapText, value); }
    public string PoiWindGenDisplay { get => _poiWindGenDisplay; private set => SetProperty(ref _poiWindGenDisplay, value); }
    public string PoiNetExportDisplay { get => _poiNetExportDisplay; private set => SetProperty(ref _poiNetExportDisplay, value); }
    public string PoiGridDemandDisplay { get => _poiGridDemandDisplay; private set => SetProperty(ref _poiGridDemandDisplay, value); }
    public string PoiActiveCapDisplay { get => _poiActiveCapDisplay; private set => SetProperty(ref _poiActiveCapDisplay, value); }
    public string PoiCurtailmentCauseDisplay { get => _poiCurtailmentCauseDisplay; private set => SetProperty(ref _poiCurtailmentCauseDisplay, value); }
    public string PoiBessHeadroomDisplay { get => _poiBessHeadroomDisplay; private set => SetProperty(ref _poiBessHeadroomDisplay, value); }
    public string PoiSpilledDisplay { get => _poiSpilledDisplay; private set => SetProperty(ref _poiSpilledDisplay, value); }
    public string PoiManualCapBadgeText { get => _poiManualCapBadgeText; private set => SetProperty(ref _poiManualCapBadgeText, value); }
    public Brush PoiManualCapBadgeBrush { get => _poiManualCapBadgeBrush; private set => SetProperty(ref _poiManualCapBadgeBrush, value); }

    public string EconFloorText { get => _econFloorText; set => SetProperty(ref _econFloorText, value); }
    public string EconSpotPriceDisplay { get => _econSpotPriceDisplay; private set => SetProperty(ref _econSpotPriceDisplay, value); }
    public string EconPpaSplitDisplay { get => _econPpaSplitDisplay; private set => SetProperty(ref _econPpaSplitDisplay, value); }
    public string EconBessCapturedDisplay { get => _econBessCapturedDisplay; private set => SetProperty(ref _econBessCapturedDisplay, value); }
    public string EconLostMwhDisplay { get => _econLostMwhDisplay; private set => SetProperty(ref _econLostMwhDisplay, value); }
    public string EconStatusBadgeText { get => _econStatusBadgeText; private set => SetProperty(ref _econStatusBadgeText, value); }
    public Brush EconStatusBadgeBrush { get => _econStatusBadgeBrush; private set => SetProperty(ref _econStatusBadgeBrush, value); }

    public string IceRiskDisplay { get => _iceRiskDisplay; private set => SetProperty(ref _iceRiskDisplay, value); }
    public string IceAmbientDisplay { get => _iceAmbientDisplay; private set => SetProperty(ref _iceAmbientDisplay, value); }
    public string IceMaxBladeDisplay { get => _iceMaxBladeDisplay; private set => SetProperty(ref _iceMaxBladeDisplay, value); }
    public string IceUnitsDisplay { get => _iceUnitsDisplay; private set => SetProperty(ref _iceUnitsDisplay, value); }
    public string IceCrewAccessDisplay { get => _iceCrewAccessDisplay; private set => SetProperty(ref _iceCrewAccessDisplay, value); }
    public string IceStatusBadgeText { get => _iceStatusBadgeText; private set => SetProperty(ref _iceStatusBadgeText, value); }
    public Brush IceStatusBadgeBrush { get => _iceStatusBadgeBrush; private set => SetProperty(ref _iceStatusBadgeBrush, value); }

    public string AvianSensorStatusDisplay { get => _avianSensorStatusDisplay; private set => SetProperty(ref _avianSensorStatusDisplay, value); }
    public string AvianActivityDisplay { get => _avianActivityDisplay; private set => SetProperty(ref _avianActivityDisplay, value); }
    public string AvianStatusBadgeText { get => _avianStatusBadgeText; private set => SetProperty(ref _avianStatusBadgeText, value); }
    public Brush AvianStatusBadgeBrush { get => _avianStatusBadgeBrush; private set => SetProperty(ref _avianStatusBadgeBrush, value); }
    public string AvianCurtailStateDisplay { get => _avianCurtailStateDisplay; private set => SetProperty(ref _avianCurtailStateDisplay, value); }

    public string BatSensorStatusDisplay { get => _batSensorStatusDisplay; private set => SetProperty(ref _batSensorStatusDisplay, value); }
    public string BatActivityDisplay { get => _batActivityDisplay; private set => SetProperty(ref _batActivityDisplay, value); }
    public string BatWindGateDisplay { get => _batWindGateDisplay; private set => SetProperty(ref _batWindGateDisplay, value); }
    public string BatUltrasonicCountDisplay { get => _batUltrasonicCountDisplay; private set => SetProperty(ref _batUltrasonicCountDisplay, value); }
    public string BatStatusBadgeText { get => _batStatusBadgeText; private set => SetProperty(ref _batStatusBadgeText, value); }
    public Brush BatStatusBadgeBrush { get => _batStatusBadgeBrush; private set => SetProperty(ref _batStatusBadgeBrush, value); }
    public string BatCurtailStateDisplay { get => _batCurtailStateDisplay; private set => SetProperty(ref _batCurtailStateDisplay, value); }

    public bool AvianSiteApplicable { get => _avianSiteApplicable; private set => SetProperty(ref _avianSiteApplicable, value); }
    public bool BatSiteApplicable { get => _batSiteApplicable; private set => SetProperty(ref _batSiteApplicable, value); }
    public string BatSeasonSummaryDisplay { get => _batSeasonSummaryDisplay; private set => SetProperty(ref _batSeasonSummaryDisplay, value); }

    public string ShadowStatusBadgeText { get => _shadowStatusBadgeText; private set => SetProperty(ref _shadowStatusBadgeText, value); }
    public Brush ShadowStatusBadgeBrush { get => _shadowStatusBadgeBrush; private set => SetProperty(ref _shadowStatusBadgeBrush, value); }
    public string ShadowWindowsDisplay { get => _shadowWindowsDisplay; private set => SetProperty(ref _shadowWindowsDisplay, value); }
    public string ShadowPerimeterDisplay { get => _shadowPerimeterDisplay; private set => SetProperty(ref _shadowPerimeterDisplay, value); }
    public string ShadowDetailDisplay { get => _shadowDetailDisplay; private set => SetProperty(ref _shadowDetailDisplay, value); }

    public void ApplySnapshot(ScadaSnapshot snapshot)
    {
        _lastSnapshot = snapshot;
        _session.ActionButtons.ReconcileSnapshot(snapshot, suppressEvent: true);

        var wx = snapshot.WeatherSite;
        var plant = snapshot.PlantBessGrid;
        var turbines = snapshot.TurbineFleet.Turbines;
        var pal = ScadaThemeManager.CurrentPalette;
        _isOffshore = wx.SiteAccessMode == SiteAccessMode.OFFSHORE;

        double windGenMw = turbines.Sum(static t => t.ActivePowerMw);
        double bessChargeHeadroomMw = Math.Max(0.0, plant.BessRatedPowerMw * Math.Max(0.0, 1.0 - (plant.BessSocPct / 100.0)));
        double maxIcePct = turbines.Count > 0 ? turbines.Max(static t => t.BladeIceAccumulationPct) : 0.0;
        int icedUnitCount = turbines.Count(static t => t.BladeIceAccumulationPct >= TurbineSensorDescriptors.BladeIceWarningPct);
        int ultrasonicCount = turbines.Count(static t => t.HasRetrofit("ULTRASONIC_BAT"));

        Subtitle =
            $"Site: {(wx.SiteAccessMode == SiteAccessMode.OFFSHORE ? "Offshore" : "Onshore")}  |  " +
            $"Wind: {wx.FreeStreamWindSpeedMps:F1} m/s  |  " +
            $"Ambient: {wx.AmbientTempC:F1} C  |  " +
            $"Export: {snapshot.PlantKpis.TotalOutputMw:F1} MW  |  " +
            $"Demand: {plant.GridDemandMw:F1} MW  |  " +
            $"Spot LMP: ${plant.SpotPriceUsdPerMwh:F2}/MWh";

        // Tab 0: Grid & Export
        PoiWindGenDisplay = $"{windGenMw:F1} MW";
        PoiNetExportDisplay = $"{snapshot.PlantKpis.TotalOutputMw:F1} MW";
        PoiGridDemandDisplay = $"{plant.GridDemandMw:F1} MW";
        PoiActiveCapDisplay = $"{plant.MaxExportMw:F1} MW";
        PoiCurtailmentCauseDisplay = plant.ActiveCurtailmentCause.ToString();
        PoiBessHeadroomDisplay = $"{bessChargeHeadroomMw:F1} MW";
        PoiSpilledDisplay = $"{plant.SpilledExcessMwh:F1} MWh";
        PoiManualCapBadgeText = plant.ManualPoiCapMw.HasValue ? $"{plant.ManualPoiCapMw.Value:F1} MW CAP" : "UNLIMITED";
        PoiManualCapBadgeBrush = plant.ManualPoiCapMw.HasValue ? pal.AccentWarn : pal.AccentNominal;

        _econCurtailEnabled = plant.EconomicCurtailmentEnabled;
        EconSpotPriceDisplay = $"${plant.SpotPriceUsdPerMwh:F2}/MWh";
        EconPpaSplitDisplay = $"{plant.PpaShareRatio * 100.0:F0}% PPA / {(1.0 - plant.PpaShareRatio) * 100.0:F0}% Spot";
        EconBessCapturedDisplay = $"{plant.BessCapturedCurtailmentMwh:F1} MWh";
        EconLostMwhDisplay = $"{plant.LostMwhByEconomicCurtailment:F1} MWh";
        EconStatusBadgeText = plant.EconomicCurtailmentEnabled
            ? $"ON (<= ${plant.EconomicCurtailmentFloorUsdPerMwh:F0})"
            : "DISABLED";
        EconStatusBadgeBrush = plant.EconomicCurtailmentEnabled
            ? (plant.ActiveCurtailmentCause == CurtailmentCause.ECONOMIC_FLOOR ? pal.AccentWarn : pal.AccentSteel)
            : pal.TextMuted;

        // Tab 1: Site & Wildlife
        double icingRiskPct = wx.AmbientTempC <= 1.5 && wx.PrecipitationMmph >= 0.3
            ? Math.Clamp((1.5 - wx.AmbientTempC) * 10.0 + (wx.PrecipitationMmph * 20.0), 0.0, 100.0)
            : 0.0;
        IceRiskDisplay = $"{icingRiskPct:F0}%";
        IceAmbientDisplay = $"{wx.AmbientTempC:F1} C";
        IceMaxBladeDisplay = $"{maxIcePct:F0}%";
        IceUnitsDisplay = $"{icedUnitCount} / {turbines.Count}";
        IceCrewAccessDisplay = wx.IceThrowExclusionActive ? "LOCKED OUT" : "OPEN";
        IceStatusBadgeText = wx.IceThrowExclusionActive ? "ENGAGED" : "OPEN";
        IceStatusBadgeBrush = wx.IceThrowExclusionActive ? pal.AccentWarn : pal.AccentNominal;

        bool wildlifeEnabled = wx.EffectiveWildlifeCurtailmentSiteEnabled;
        bool batEnabledOnSite = wildlifeEnabled && wx.EffectiveBatActivityEnabled;
        bool shadowEnabledOnSite = wx.EffectiveShadowFlickerEnabled;
        AvianSiteApplicable = wildlifeEnabled;
        BatSiteApplicable = batEnabledOnSite;
        _shadowSiteApplicable = shadowEnabledOnSite;

        bool avianOnline = IsWeatherSensorOnline(wx, WeatherSensorIds.Met1AvianRdr);
        AvianSensorStatusDisplay = wildlifeEnabled ? (avianOnline ? "ONLINE" : "COMMS / FAULT") : "N/A";
        AvianActivityDisplay = wildlifeEnabled ? $"{wx.AvianFlockActivityRatio * 100.0:F0}% (trigger >= 55%)" : "Exempt";
        if (!wildlifeEnabled)
        {
            AvianStatusBadgeText = "N/A";
            AvianStatusBadgeBrush = pal.TextMuted;
            AvianCurtailStateDisplay = "Not applicable on this site";
        }
        else
        {
            AvianStatusBadgeText = wx.AvianCurtailmentActive ? "CURTAILING" : (wx.AvianCurtailmentEnabled ? "ARMED" : "DISABLED");
            AvianStatusBadgeBrush = wx.AvianCurtailmentActive ? pal.AccentWarn : (wx.AvianCurtailmentEnabled ? pal.AccentSteel : pal.TextMuted);
            AvianCurtailStateDisplay = wx.AvianCurtailmentActive ? "Active curtailment" : (wx.AvianCurtailmentEnabled ? "Monitoring flock radar" : "Manual (disabled)");
        }

        bool batOnline = IsWeatherSensorOnline(wx, WeatherSensorIds.Met1BatDet);
        BatSensorStatusDisplay = batEnabledOnSite ? (batOnline ? "ONLINE" : "COMMS / FAULT") : "N/A";
        BatActivityDisplay = batEnabledOnSite ? $"{wx.BatActivityRatio * 100.0:F0}% (>= 55%)" : "N/A";
        BatWindGateDisplay = $"{wx.FreeStreamWindSpeedMps:F1} m/s (< 6.5)";
        BatUltrasonicCountDisplay = $"{ultrasonicCount}/{turbines.Count} bypassed";
        if (!batEnabledOnSite)
        {
            BatStatusBadgeText = "N/A";
            BatStatusBadgeBrush = pal.TextMuted;
            BatSeasonSummaryDisplay = _isOffshore ? "Not applicable on offshore marine sites" : "Site exempt from bat curtailment";
            BatCurtailStateDisplay = _isOffshore ? "Pelagic seabirds only offshore" : "Not applicable on this site";
        }
        else
        {
            BatSeasonSummaryDisplay = wx.EffectiveBatActivityProfile.FormatSeasonSummary();
            BatStatusBadgeText = wx.BatCurtailmentActive ? "CURTAILING" : (wx.BatCurtailmentEnabled ? "ARMED" : "DISABLED");
            BatStatusBadgeBrush = wx.BatCurtailmentActive ? pal.AccentWarn : (wx.BatCurtailmentEnabled ? pal.AccentSteel : pal.TextMuted);
            BatCurtailStateDisplay = wx.BatCurtailmentActive
                ? (ultrasonicCount == turbines.Count && turbines.Count > 0 ? "Bypassed (all Ultrasonic)" : "Active curtailment")
                : (wx.BatCurtailmentEnabled ? "Monitoring bat detector" : "Manual (disabled)");
        }

        var perimeter = wx.SafeShadowFlickerAffectedTurbineIds;
        if (!shadowEnabledOnSite)
        {
            ShadowStatusBadgeText = _isOffshore ? "N/A (OFFSHORE)" : "N/A (EXEMPT)";
            ShadowStatusBadgeBrush = pal.TextMuted;
            ShadowWindowsDisplay = _isOffshore
                ? "Not applicable on offshore marine sites"
                : "Not applicable on this site (Remote / Unpopulated)";
            ShadowPerimeterDisplay = "None";
            ShadowDetailDisplay = _isOffshore
                ? "Automatic onshore shadow flicker service is inactive offshore."
                : "No residential shadow flicker permit applies on this site.";
        }
        else
        {
            ShadowStatusBadgeText = wx.ShadowFlickerWindowActive ? "ACTIVE" : "STANDBY";
            ShadowStatusBadgeBrush = wx.ShadowFlickerWindowActive ? pal.AccentSteel : pal.AccentNominal;
            ShadowWindowsDisplay = "06:15-06:45, 18:00-18:30 (clear sky, precip < 0.2 mm/h)";
            ShadowPerimeterDisplay = perimeter.Count == 0
                ? "None"
                : $"{perimeter.Count} / {turbines.Count}: {string.Join(", ", perimeter)}";
            ShadowDetailDisplay = wx.ShadowFlickerWindowActive
                ? $"Window active. {perimeter.Count} perimeter unit{(perimeter.Count == 1 ? string.Empty : "s")} held curtailed."
                : "Fixed automatic service. No operator toggle or permit penalties.";
        }

        // Single canonical status bar
        UpdateStatusBar(plant, wx, pal);
        RefreshActionButtonStates();
    }

    private void UpdateStatusBar(PlantBessGridState plant, WeatherSiteState wx, ScadaThemePalette pal)
    {
        var activePolicies = new List<string>(5);
        if (plant.ManualPoiCapMw.HasValue) activePolicies.Add($"POI Cap {plant.ManualPoiCapMw.Value:F1} MW");
        if (plant.EconomicCurtailmentEnabled) activePolicies.Add($"Econ Floor <= ${plant.EconomicCurtailmentFloorUsdPerMwh:F0}/MWh");
        if (wx.IceThrowExclusionActive) activePolicies.Add("Ice-Throw Exclusion");
        if (wx.AvianCurtailmentActive) activePolicies.Add("Avian Curtailment");
        else if (wx.AvianCurtailmentEnabled) activePolicies.Add("Avian Armed");
        if (wx.BatCurtailmentActive) activePolicies.Add("Bat Curtailment");
        else if (wx.BatCurtailmentEnabled) activePolicies.Add("Bat Armed");
        if (_shadowSiteApplicable && wx.ShadowFlickerWindowActive) activePolicies.Add("Shadow Flicker Active");

        bool anyCurtailing = plant.ActiveCurtailmentCause != CurtailmentCause.NONE
            || wx.IceThrowExclusionActive
            || wx.AvianCurtailmentActive
            || wx.BatCurtailmentActive;

        if (anyCurtailing)
        {
            StatusBadgeText = "ACTIVE POLICY";
            StatusAccentBrush = pal.AccentWarn;
            StatusBadgeBgBrush = pal.AccentWarnBg;
        }
        else if (activePolicies.Count > 0)
        {
            StatusBadgeText = "ARMED";
            StatusAccentBrush = pal.AccentSteel;
            StatusBadgeBgBrush = pal.AccentSteelBg;
        }
        else
        {
            StatusBadgeText = "NOMINAL";
            StatusAccentBrush = pal.AccentNominal;
            StatusBadgeBgBrush = pal.AccentNomBg;
        }

        StatusMessageText = activePolicies.Count > 0
            ? string.Join("  |  ", activePolicies)
            : "No active plant-wide export cap, exclusion zone, or wildlife curtailment.";
    }

    private void RefreshActionButtonStates()
    {
        var wx = _lastSnapshot.WeatherSite;
        var plant = _lastSnapshot.PlantBessGrid;

        bool econPending = _session.ActionButtons.TryGetPendingByMutex("PLANT:ECON_CURTAIL", out _);
        bool icePending = _session.ActionButtons.TryGetPendingByMutex("PLANT:ICE_EXCLUSION", out _);
        bool avianPending = _session.ActionButtons.TryGetPendingByMutex("PLANT:AVIAN_CURTAIL", out _);
        bool batPending = _session.ActionButtons.TryGetPendingByMutex("PLANT:BAT_CURTAIL", out _);

        SetPoiCapActionState = _session.ResolveOneShot("ACTION_BTN:GRID:POI_CAP:SET", "SUB-001", false);
        ClearPoiCapActionState = _session.ResolveOneShot("ACTION_BTN:GRID:POI_CAP:CLEAR", "SUB-001", false);
        EconEnableActionState = _session.ResolveStateful("ACTION_BTN:GRID:ECON_CURTAIL:ENABLE", "SUB-001", !econPending && plant.EconomicCurtailmentEnabled);
        EconDisableActionState = _session.ResolveStateful("ACTION_BTN:GRID:ECON_CURTAIL:DISABLE", "SUB-001", !econPending && !plant.EconomicCurtailmentEnabled);
        EconApplyFloorActionState = _session.ResolveOneShot("ACTION_BTN:GRID:ECON_CURTAIL:APPLY", "SUB-001", false);

        IceEnableActionState = _session.ResolveStateful("ACTION_BTN:PLANT:ICE_EXCLUSION:ENABLE", "MET-001", !icePending && wx.IceThrowExclusionActive);
        IceDisableActionState = _session.ResolveStateful("ACTION_BTN:PLANT:ICE_EXCLUSION:DISABLE", "MET-001", !icePending && !wx.IceThrowExclusionActive);

        AvianEnableActionState = _session.ResolveStateful("ACTION_BTN:PLANT:AVIAN_CURTAIL:ENABLE", "MET-001", !avianPending && wx.AvianCurtailmentEnabled);
        AvianDisableActionState = _session.ResolveStateful("ACTION_BTN:PLANT:AVIAN_CURTAIL:DISABLE", "MET-001", !avianPending && !wx.AvianCurtailmentEnabled);

        BatEnableActionState = _session.ResolveStateful("ACTION_BTN:PLANT:BAT_CURTAIL:ENABLE", "MET-001", !batPending && wx.BatCurtailmentEnabled);
        BatDisableActionState = _session.ResolveStateful("ACTION_BTN:PLANT:BAT_CURTAIL:DISABLE", "MET-001", !batPending && !wx.BatCurtailmentEnabled);

        OnPropertyChanged(nameof(SetPoiCapActionState));
        OnPropertyChanged(nameof(ClearPoiCapActionState));
        OnPropertyChanged(nameof(EconEnableActionState));
        OnPropertyChanged(nameof(EconDisableActionState));
        OnPropertyChanged(nameof(EconApplyFloorActionState));
        OnPropertyChanged(nameof(IceEnableActionState));
        OnPropertyChanged(nameof(IceDisableActionState));
        OnPropertyChanged(nameof(AvianEnableActionState));
        OnPropertyChanged(nameof(AvianDisableActionState));
        OnPropertyChanged(nameof(BatEnableActionState));
        OnPropertyChanged(nameof(BatDisableActionState));
    }

    private void ApplyManualPoiCap(bool clear)
    {
        string payloadValue = "CLEAR";
        if (!clear)
        {
            if (!double.TryParse(ManualPoiCapText?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedCap)
                || !double.IsFinite(parsedCap)
                || parsedCap < MinManualPoiCapMw
                || parsedCap > MaxManualPoiCapMw)
            {
                StatusMessageText = $"Enter a valid Manual POI Cap between {MinManualPoiCapMw:F0} and {MaxManualPoiCapMw:F0} MW.";
                return;
            }
            double rounded = Math.Round(parsedCap, 2);
            ManualPoiCapText = rounded.ToString("F1", CultureInfo.InvariantCulture);
            payloadValue = rounded.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            ManualPoiCapText = string.Empty;
        }

        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"ppol-poi-{Interlocked.Increment(ref _cmdSeq)}",
            IssuedAtTick: _lastSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "SUB-001",
            CommandType: CommandType.SET_MANUAL_POI_CAP,
            Payload: new Dictionary<string, string> { ["capMw"] = payloadValue },
            ActionBtnTag: clear ? "ACTION_BTN:GRID:POI_CAP:CLEAR" : "ACTION_BTN:GRID:POI_CAP:SET"));

        if (!res.IsValid)
        {
            StatusMessageText = res.RejectionReason ?? "Manual POI Cap command rejected.";
        }
        else
        {
            UpdateStatusBar(_lastSnapshot.PlantBessGrid, _lastSnapshot.WeatherSite, ScadaThemeManager.CurrentPalette);
        }
        RefreshActionButtonStates();
    }

    private void SetEconomicCurtailmentEnabled(bool enabled)
    {
        if (!_session.ActionButtons.TryGetPendingByMutex("PLANT:ECON_CURTAIL", out _)
            && _lastSnapshot.PlantBessGrid.EconomicCurtailmentEnabled == enabled)
        {
            return;
        }
        double floor = ParseEconFloor();
        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"ppol-econ-{Interlocked.Increment(ref _cmdSeq)}",
            IssuedAtTick: _lastSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "SUB-001",
            CommandType: CommandType.SET_ECONOMIC_CURTAILMENT_RULE,
            Payload: new Dictionary<string, string>
            {
                ["enabled"] = enabled ? "true" : "false",
                ["floorUsdPerMwh"] = floor.ToString(CultureInfo.InvariantCulture)
            },
            ActionBtnTag: enabled ? "ACTION_BTN:GRID:ECON_CURTAIL:ENABLE" : "ACTION_BTN:GRID:ECON_CURTAIL:DISABLE"));

        if (res.IsValid)
        {
            _econCurtailEnabled = enabled;
        }
        else
        {
            StatusMessageText = res.RejectionReason ?? "Economic curtailment command rejected.";
        }
        RefreshActionButtonStates();
    }

    private void ApplyEconomicFloor()
    {
        if (!double.TryParse(EconFloorText?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double floor)
            || !double.IsFinite(floor))
        {
            StatusMessageText = "Enter a valid numeric Economic Curtailment floor in $/MWh.";
            return;
        }
        double clamped = Math.Clamp(floor, MinEconomicFloorUsdPerMwh, MaxEconomicFloorUsdPerMwh);
        EconFloorText = clamped.ToString("F0", CultureInfo.InvariantCulture);

        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"ppol-econ-fl-{Interlocked.Increment(ref _cmdSeq)}",
            IssuedAtTick: _lastSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "SUB-001",
            CommandType: CommandType.SET_ECONOMIC_CURTAILMENT_RULE,
            Payload: new Dictionary<string, string>
            {
                ["enabled"] = _econCurtailEnabled ? "true" : "false",
                ["floorUsdPerMwh"] = clamped.ToString(CultureInfo.InvariantCulture),
                ["applyFloor"] = "true"
            },
            ActionBtnTag: "ACTION_BTN:GRID:ECON_CURTAIL:APPLY"));

        if (!res.IsValid)
        {
            StatusMessageText = res.RejectionReason ?? "Economic floor update rejected.";
        }
        RefreshActionButtonStates();
    }

    private void SetIceExclusion(bool active)
    {
        if (!_session.ActionButtons.TryGetPendingByMutex("PLANT:ICE_EXCLUSION", out _)
            && _lastSnapshot.WeatherSite.IceThrowExclusionActive == active)
        {
            return;
        }
        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"ppol-ice-{Interlocked.Increment(ref _cmdSeq)}",
            IssuedAtTick: _lastSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WEATHER_SITE,
            TargetEntityId: "MET-001",
            CommandType: CommandType.ENFORCE_EXCLUSION_LOCKOUT,
            Payload: new Dictionary<string, string> { ["active"] = active ? "true" : "false" },
            ActionBtnTag: active ? "ACTION_BTN:PLANT:ICE_EXCLUSION:ENABLE" : "ACTION_BTN:PLANT:ICE_EXCLUSION:DISABLE"));

        if (!res.IsValid)
        {
            StatusMessageText = res.RejectionReason ?? "Ice-throw exclusion command rejected.";
        }
        RefreshActionButtonStates();
    }

    private void SetAvianCurtailment(bool enabled)
    {
        if (!_session.ActionButtons.TryGetPendingByMutex("PLANT:AVIAN_CURTAIL", out _)
            && _lastSnapshot.WeatherSite.AvianCurtailmentEnabled == enabled)
        {
            return;
        }
        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"ppol-avian-{Interlocked.Increment(ref _cmdSeq)}",
            IssuedAtTick: _lastSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WEATHER_SITE,
            TargetEntityId: "MET-001",
            CommandType: CommandType.SET_CURTAILMENT_MODE,
            Payload: new Dictionary<string, string> { ["avianCurtailmentEnabled"] = enabled ? "true" : "false" },
            ActionBtnTag: enabled ? "ACTION_BTN:PLANT:AVIAN_CURTAIL:ENABLE" : "ACTION_BTN:PLANT:AVIAN_CURTAIL:DISABLE"));

        if (!res.IsValid)
        {
            StatusMessageText = res.RejectionReason ?? "Avian curtailment command rejected.";
        }
        RefreshActionButtonStates();
    }

    private void SetBatCurtailment(bool enabled)
    {
        if (!_session.ActionButtons.TryGetPendingByMutex("PLANT:BAT_CURTAIL", out _)
            && _lastSnapshot.WeatherSite.BatCurtailmentEnabled == enabled)
        {
            return;
        }
        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"ppol-bat-{Interlocked.Increment(ref _cmdSeq)}",
            IssuedAtTick: _lastSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WEATHER_SITE,
            TargetEntityId: "MET-001",
            CommandType: CommandType.SET_CURTAILMENT_MODE,
            Payload: new Dictionary<string, string> { ["batCurtailmentEnabled"] = enabled ? "true" : "false" },
            ActionBtnTag: enabled ? "ACTION_BTN:PLANT:BAT_CURTAIL:ENABLE" : "ACTION_BTN:PLANT:BAT_CURTAIL:DISABLE"));

        if (!res.IsValid)
        {
            StatusMessageText = res.RejectionReason ?? "Bat curtailment command rejected.";
        }
        RefreshActionButtonStates();
    }

    private double ParseEconFloor() =>
        double.TryParse(EconFloorText?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v)
            && double.IsFinite(v)
            ? Math.Clamp(v, MinEconomicFloorUsdPerMwh, MaxEconomicFloorUsdPerMwh)
            : _lastSnapshot.PlantBessGrid.EconomicCurtailmentFloorUsdPerMwh;

    private static bool ParseBool(object? p) =>
        string.Equals(p?.ToString(), "true", StringComparison.OrdinalIgnoreCase);

    private static bool IsWeatherSensorOnline(WeatherSiteState wx, string sensorId)
    {
        var health = wx.SensorHealth?.FirstOrDefault(s => string.Equals(s.SensorId, sensorId, StringComparison.OrdinalIgnoreCase));
        if (health is null) return true;
        return !health.HardwareFaultActive && !health.SoftGlitchActive && health.RebootTicksRemaining <= 0;
    }
}
