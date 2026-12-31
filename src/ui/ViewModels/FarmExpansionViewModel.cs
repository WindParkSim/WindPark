using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using WindPark.Adapters.Catalog;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Runtime;
using WindPark.UI.Helpers;

using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public sealed class ExpansionTurbineModelOptionViewModel : ObservableBase
{
    private readonly Action<ExpansionTurbineModelOptionViewModel> _orderAction;
    private bool _canOrder;
    private bool _pendingOrder;
    private string _disabledReason = string.Empty;

    public ExpansionTurbineModelOptionViewModel(
        TurbineModelPreset model,
        double mapAdjustedCapexUsd,
        Action<ExpansionTurbineModelOptionViewModel> orderAction)
    {
        Model = model;
        MapAdjustedCapexUsd = mapAdjustedCapexUsd;
        _orderAction = orderAction;
        OrderCommand = new RelayCommand(_ =>
        {
            if (!CanOrder || _pendingOrder) return;
            _pendingOrder = true;
            OnPropertyChanged(nameof(OrderButtonLabel));
            OnPropertyChanged(nameof(CanOrder));
            _orderAction(this);
        });
    }

    public TurbineModelPreset Model { get; }
    public double MapAdjustedCapexUsd { get; }
    public RelayCommand OrderCommand { get; }

    private static Brush MegaBadgeBrush => ScadaThemeManager.CurrentPalette.AccentWarn;
    private static Brush HeavyBadgeBrush => ScadaThemeManager.CurrentPalette.AccentInfo;
    private static Brush StandardBadgeBrush => ScadaThemeManager.CurrentPalette.AccentNominal;
    private static Brush CompactBadgeBrush => ScadaThemeManager.CurrentPalette.TextSecondary;

    public string ModelId => Model.ModelId;
    public string DisplayName => Model.DisplayName;
    public string SizeClassBadge => Model.FormatSizeClassLabel();
    public Brush SizeClassBrush => Model.SizeClass.ToUpperInvariant() switch
    {
        "MEGA_CLASS" => MegaBadgeBrush,
        "HEAVY_UTILITY" => HeavyBadgeBrush,
        "COMPACT_STARTER" => CompactBadgeBrush,
        _ => StandardBadgeBrush
    };
    public string SpecsSummary => $"{Model.RatedPowerMw:F2} MW  •  {Model.Archetype}  •  Rotor {Model.RotorDiameterM:F0}m / Hub {Model.HubHeightM:F0}m  •  {SensorCatalog.CountTurbineSensors(Model.Archetype, Model.EffectiveCapabilities)} OT Sensors";
    public IReadOnlyList<string> CapabilityBadges => Model.EffectiveCapabilities.BuildCapabilityBadges();
    public string CapexDisplay => $"${MapAdjustedCapexUsd:N0}";

    private static SolidColorBrush Freeze(Color c) => Theme.ScadaThemePalette.Freeze(c);

    public bool CanOrder
    {
        get => _canOrder && !_pendingOrder;
        set
        {
            if (SetProperty(ref _canOrder, value))
            {
                OnPropertyChanged(nameof(OrderButtonLabel));
            }
        }
    }

    public string DisabledReason
    {
        get => _disabledReason;
        set => SetProperty(ref _disabledReason, value);
    }

    public string OrderButtonLabel => _pendingOrder ? "Ordering..." : "Order Turbine";

    public void ClearPending()
    {
        if (_pendingOrder)
        {
            _pendingOrder = false;
            OnPropertyChanged(nameof(CanOrder));
            OnPropertyChanged(nameof(OrderButtonLabel));
        }
    }
}

public sealed class BessExpansionOptionViewModel : ObservableBase
{
    private readonly Action<BessExpansionOptionViewModel> _expandAction;
    private bool _canExpand;
    private string _buttonToolTip = string.Empty;

    public BessExpansionOptionViewModel(
        BessExpansionBlockSpec spec,
        double mapAdjustedCapexUsd,
        Action<BessExpansionOptionViewModel> expandAction)
    {
        Spec = spec;
        MapAdjustedCapexUsd = mapAdjustedCapexUsd;
        _expandAction = expandAction;
        ExpandCommand = new RelayCommand(_ =>
        {
            if (!CanExpand) return;
            _expandAction(this);
        });
    }

    public BessExpansionBlockSpec Spec { get; }
    public double MapAdjustedCapexUsd { get; }
    public RelayCommand ExpandCommand { get; }

    public string BlockType => Spec.BlockType;
    public string ButtonLabel => $"{Spec.DisplayName} ({FormatShortUsd(MapAdjustedCapexUsd)})";

    public bool CanExpand
    {
        get => _canExpand;
        set => SetProperty(ref _canExpand, value);
    }

    public string ButtonToolTip
    {
        get => _buttonToolTip;
        set => SetProperty(ref _buttonToolTip, value);
    }

    private static string FormatShortUsd(double usd) =>
        usd >= 1_000_000.0 ? $"${usd / 1_000_000.0:F2}M" : $"${usd / 1_000.0:F0}k";
}

public sealed partial class FarmExpansionViewModel : ObservableBase
{
    private const double PlantCrewHireCapexUsd = 35_000.0;

    private static Brush TealBrush => ScadaThemeManager.CurrentPalette.AccentNominal;
    private static Brush SkyBrush => ScadaThemeManager.CurrentPalette.AccentInfo;
    private static Brush AmberBrush => ScadaThemeManager.CurrentPalette.AccentWarn;
    private static Brush MutedBrush => ScadaThemeManager.CurrentPalette.TextMuted;
    private static Brush WhiteBrush => ScadaThemeManager.CurrentPalette.TextPrimary;
    private static Brush NeutralBorderBrush => ScadaThemeManager.CurrentPalette.BorderMajor;
    private static Brush ActiveTierBgBrush => ScadaThemeManager.CurrentPalette.AccentSteelBg;
    private static Brush InactiveTierBgBrush => ScadaThemeManager.CurrentPalette.BgWell;

    private readonly ISimulationSessionHost _session;
    private readonly LoadedMapBundle _bundle;
    private bool _pendingTurbineOrder;
    private bool _pendingSubstationUpgrade;
    private bool _pendingBessRackOrder;

    private string _mapHeaderDisplay = string.Empty;
    private string _fleetCountDisplay = string.Empty;
    private string _cashBalanceDisplay = string.Empty;
    private string _substationTierDisplay = string.Empty;

    // Card 1: Substation
    private string _currentTierTitle = string.Empty;
    private string _currentTierDetails = string.Empty;
    private string _nextTierTitle = string.Empty;
    private string _nextTierDetails = string.Empty;
    private string _substationUpgradeButtonLabel = "Upgrade Substation";
    private string _substationUpgradeToolTip = string.Empty;
    private bool _canOrderSubstationUpgrade;
    private Visibility _activeSubstationUpgradeVisibility = Visibility.Collapsed;
    private string _activeSubstationUpgradeDisplay = string.Empty;
    private Brush _substationCardBorderBrush = NeutralBorderBrush;
    private Brush _tier1BadgeBorder = NeutralBorderBrush;
    private Brush _tier2BadgeBorder = NeutralBorderBrush;
    private Brush _tier3BadgeBorder = NeutralBorderBrush;
    private Brush _tier4BadgeBorder = NeutralBorderBrush;
    private Brush _tier1BadgeBg = InactiveTierBgBrush;
    private Brush _tier2BadgeBg = InactiveTierBgBrush;
    private Brush _tier3BadgeBg = InactiveTierBgBrush;
    private Brush _tier4BadgeBg = InactiveTierBgBrush;
    private Brush _tier1BadgeFg = MutedBrush;
    private Brush _tier2BadgeFg = MutedBrush;
    private Brush _tier3BadgeFg = MutedBrush;
    private Brush _tier4BadgeFg = MutedBrush;

    // Card 2: BESS Rack Construction (Sequential Map-Specific Bays)
    private string _bessSizingSummary = string.Empty;
    private string _bessTierCapSummary = string.Empty;
    private string _nextBessRackSummary = string.Empty;
    private Brush _nextBessRackBrush = WhiteBrush;
    private string _orderBessRackButtonLabel = "Order Next BESS Rack";
    private string _orderBessRackToolTip = string.Empty;
    private bool _canOrderNextBessRack;
    private Visibility _activeBessConstructionVisibility = Visibility.Collapsed;
    private string _activeBessConstructionHeader = string.Empty;
    private string _activeBessConstructionProgressDisplay = string.Empty;
    private string _activeBessConstructionGateDisplay = string.Empty;
    private Brush _activeBessConstructionGateBrush = MutedBrush;
    private Brush _bessCardBorderBrush = NeutralBorderBrush;

    // Card 3: Turbines
    private string _nextPadSummary = string.Empty;
    private Brush _nextPadBrush = WhiteBrush;
    private string _activeProjectHeader = "No Active Construction Project";
    private string _activeProjectStageDisplay = string.Empty;
    private string _activeProjectGateDisplay = string.Empty;
    private Brush _activeProjectGateBrush = MutedBrush;
    private Visibility _activeProjectVisibility = Visibility.Collapsed;
    private Brush _turbineCardBorderBrush = NeutralBorderBrush;
    private bool _canOpenRepowerDialog;
    private string _repowerButtonToolTip = string.Empty;

    // Card 4: Plant Workforce
    private string _crewCapacitySummary = string.Empty;
    private string _crewSubstationNote = string.Empty;
    private string _hireCrewButtonLabel = "Hire Plant Field Crew ($35,000)";
    private string _hireCrewToolTip = string.Empty;
    private bool _canHirePlantCrew;

    private string _statusMessage = "Expand your Substation Tier first to unlock higher Crew, Turbine, and BESS capacity ceilings.";

    public FarmExpansionViewModel(ISimulationSessionHost session, LoadedMapBundle? bundleOverride = null)
    {
        _session = session;
        _bundle = bundleOverride ?? MapCatalogAdapter.LoadMapBundle(session.MapId);

        var orderedModels = _bundle.Map.AvailableTurbineModels
            .Select(id => _bundle.TurbineModels.TryGetValue(id, out var m) ? m : null)
            .Where(static m => m is not null)
            .Select(static m => m!)
            .OrderBy(static m => m.RatedPowerMw);

        foreach (var model in orderedModels)
        {
            double capex = ExpansionPricingPolicy.ComputeTurbineCapexUsd(model, _bundle.Map);
            ModelOptions.Add(new ExpansionTurbineModelOptionViewModel(model, capex, OrderNewTurbine));
        }

        OrderSubstationUpgradeCommand = new RelayCommand(_ => OrderSubstationUpgrade());
        OrderNextBessRackCommand = new RelayCommand(_ => OrderNextBessRack());
        HirePlantCrewCommand = new RelayCommand(_ => HirePlantCrew());
        InitializeUnifiedConsole();
        RefreshFromSnapshot(session.CurrentSnapshot);
    }

    public ObservableCollection<ExpansionTurbineModelOptionViewModel> ModelOptions { get; } = new();
    public RelayCommand OrderSubstationUpgradeCommand { get; }
    public RelayCommand OrderNextBessRackCommand { get; }
    public RelayCommand HirePlantCrewCommand { get; }

    public string MapHeaderDisplay { get => _mapHeaderDisplay; private set => SetProperty(ref _mapHeaderDisplay, value); }
    public string FleetCountDisplay { get => _fleetCountDisplay; private set => SetProperty(ref _fleetCountDisplay, value); }
    public string CashBalanceDisplay { get => _cashBalanceDisplay; private set => SetProperty(ref _cashBalanceDisplay, value); }
    public string SubstationTierDisplay { get => _substationTierDisplay; private set => SetProperty(ref _substationTierDisplay, value); }

    public string CurrentTierTitle { get => _currentTierTitle; private set => SetProperty(ref _currentTierTitle, value); }
    public string CurrentTierDetails { get => _currentTierDetails; private set => SetProperty(ref _currentTierDetails, value); }
    public string NextTierTitle { get => _nextTierTitle; private set => SetProperty(ref _nextTierTitle, value); }
    public string NextTierDetails { get => _nextTierDetails; private set => SetProperty(ref _nextTierDetails, value); }
    public string SubstationUpgradeButtonLabel { get => _substationUpgradeButtonLabel; private set => SetProperty(ref _substationUpgradeButtonLabel, value); }
    public string SubstationUpgradeToolTip { get => _substationUpgradeToolTip; private set => SetProperty(ref _substationUpgradeToolTip, value); }
    public bool CanOrderSubstationUpgrade { get => _canOrderSubstationUpgrade; private set => SetProperty(ref _canOrderSubstationUpgrade, value); }
    public Visibility ActiveSubstationUpgradeVisibility { get => _activeSubstationUpgradeVisibility; private set => SetProperty(ref _activeSubstationUpgradeVisibility, value); }
    public string ActiveSubstationUpgradeDisplay { get => _activeSubstationUpgradeDisplay; private set => SetProperty(ref _activeSubstationUpgradeDisplay, value); }
    public Brush SubstationCardBorderBrush { get => _substationCardBorderBrush; private set => SetProperty(ref _substationCardBorderBrush, value); }

    public Brush Tier1BadgeBorder { get => _tier1BadgeBorder; private set => SetProperty(ref _tier1BadgeBorder, value); }
    public Brush Tier2BadgeBorder { get => _tier2BadgeBorder; private set => SetProperty(ref _tier2BadgeBorder, value); }
    public Brush Tier3BadgeBorder { get => _tier3BadgeBorder; private set => SetProperty(ref _tier3BadgeBorder, value); }
    public Brush Tier4BadgeBorder { get => _tier4BadgeBorder; private set => SetProperty(ref _tier4BadgeBorder, value); }
    public Brush Tier1BadgeBg { get => _tier1BadgeBg; private set => SetProperty(ref _tier1BadgeBg, value); }
    public Brush Tier2BadgeBg { get => _tier2BadgeBg; private set => SetProperty(ref _tier2BadgeBg, value); }
    public Brush Tier3BadgeBg { get => _tier3BadgeBg; private set => SetProperty(ref _tier3BadgeBg, value); }
    public Brush Tier4BadgeBg { get => _tier4BadgeBg; private set => SetProperty(ref _tier4BadgeBg, value); }
    public Brush Tier1BadgeFg { get => _tier1BadgeFg; private set => SetProperty(ref _tier1BadgeFg, value); }
    public Brush Tier2BadgeFg { get => _tier2BadgeFg; private set => SetProperty(ref _tier2BadgeFg, value); }
    public Brush Tier3BadgeFg { get => _tier3BadgeFg; private set => SetProperty(ref _tier3BadgeFg, value); }
    public Brush Tier4BadgeFg { get => _tier4BadgeFg; private set => SetProperty(ref _tier4BadgeFg, value); }

    public string BessSizingSummary { get => _bessSizingSummary; private set => SetProperty(ref _bessSizingSummary, value); }
    public string BessTierCapSummary { get => _bessTierCapSummary; private set => SetProperty(ref _bessTierCapSummary, value); }
    public string NextBessRackSummary { get => _nextBessRackSummary; private set => SetProperty(ref _nextBessRackSummary, value); }
    public Brush NextBessRackBrush { get => _nextBessRackBrush; private set => SetProperty(ref _nextBessRackBrush, value); }
    public string OrderBessRackButtonLabel { get => _orderBessRackButtonLabel; private set => SetProperty(ref _orderBessRackButtonLabel, value); }
    public string OrderBessRackToolTip { get => _orderBessRackToolTip; private set => SetProperty(ref _orderBessRackToolTip, value); }
    public bool CanOrderNextBessRack { get => _canOrderNextBessRack; private set => SetProperty(ref _canOrderNextBessRack, value); }
    public Visibility ActiveBessConstructionVisibility { get => _activeBessConstructionVisibility; private set => SetProperty(ref _activeBessConstructionVisibility, value); }
    public string ActiveBessConstructionHeader { get => _activeBessConstructionHeader; private set => SetProperty(ref _activeBessConstructionHeader, value); }
    public string ActiveBessConstructionProgressDisplay { get => _activeBessConstructionProgressDisplay; private set => SetProperty(ref _activeBessConstructionProgressDisplay, value); }
    public string ActiveBessConstructionGateDisplay { get => _activeBessConstructionGateDisplay; private set => SetProperty(ref _activeBessConstructionGateDisplay, value); }
    public Brush ActiveBessConstructionGateBrush { get => _activeBessConstructionGateBrush; private set => SetProperty(ref _activeBessConstructionGateBrush, value); }
    public Brush BessCardBorderBrush { get => _bessCardBorderBrush; private set => SetProperty(ref _bessCardBorderBrush, value); }

    public string NextPadSummary { get => _nextPadSummary; private set => SetProperty(ref _nextPadSummary, value); }
    public Brush NextPadBrush { get => _nextPadBrush; private set => SetProperty(ref _nextPadBrush, value); }
    public string ActiveProjectHeader { get => _activeProjectHeader; private set => SetProperty(ref _activeProjectHeader, value); }
    public string ActiveProjectStageDisplay { get => _activeProjectStageDisplay; private set => SetProperty(ref _activeProjectStageDisplay, value); }
    public string ActiveProjectGateDisplay { get => _activeProjectGateDisplay; private set => SetProperty(ref _activeProjectGateDisplay, value); }
    public Brush ActiveProjectGateBrush { get => _activeProjectGateBrush; private set => SetProperty(ref _activeProjectGateBrush, value); }
    public Visibility ActiveProjectVisibility { get => _activeProjectVisibility; private set => SetProperty(ref _activeProjectVisibility, value); }
    public Brush TurbineCardBorderBrush { get => _turbineCardBorderBrush; private set => SetProperty(ref _turbineCardBorderBrush, value); }
    public bool CanOpenRepowerDialog { get => _canOpenRepowerDialog; private set => SetProperty(ref _canOpenRepowerDialog, value); }
    public string RepowerButtonToolTip { get => _repowerButtonToolTip; private set => SetProperty(ref _repowerButtonToolTip, value); }

    public string CrewCapacitySummary { get => _crewCapacitySummary; private set => SetProperty(ref _crewCapacitySummary, value); }
    public string CrewSubstationNote { get => _crewSubstationNote; private set => SetProperty(ref _crewSubstationNote, value); }
    public string HireCrewButtonLabel { get => _hireCrewButtonLabel; private set => SetProperty(ref _hireCrewButtonLabel, value); }
    public string HireCrewToolTip { get => _hireCrewToolTip; private set => SetProperty(ref _hireCrewToolTip, value); }
    public bool CanHirePlantCrew { get => _canHirePlantCrew; private set => SetProperty(ref _canHirePlantCrew, value); }

    public string StatusMessage { get => _statusMessage; private set => SetProperty(ref _statusMessage, value); }

    public void RefreshFromSnapshot(ScadaSnapshot snap)
    {
        _session.ActionButtons.ReconcileSnapshot(snap, suppressEvent: true);
        var map = _bundle.Map;
        var turbines = snap.TurbineFleet.Turbines;
        var plant = snap.PlantBessGrid;
        var work = snap.WorkEmergency;
        int tier = Math.Clamp(plant.SubstationTier, 0, ExpansionPricingPolicy.MaxSubstationTier);
        int maxCrews = ExpansionPricingPolicy.GetMaxHireablePlantCrewsForTier(tier, map.MaxPads);
        int maxTierUnits = ExpansionPricingPolicy.GetMaxTurbinesForTier(tier, map.MaxPads, map.StartingTurbineCount);
        var (tierMaxP, tierMaxE, tierMaxC) = ExpansionPricingPolicy.GetMaxBessCeilingsForTier(tier, map.MaxPads);

        string rotorCapSuffix = map.MaxRotorDiameterM.HasValue ? $"  •  Max Rotor: {map.MaxRotorDiameterM.Value:F0}m" : string.Empty;
        string megaSuffix = map.AllowMegaTurbines ? "  •  Mega-Class at Tier 4" : string.Empty;
        MapHeaderDisplay = $"{map.DisplayName} ({map.UsState})  •  {map.GeometryType}  •  {map.SiteAccessMode}  •  Max: {map.MaxPads} Pads{rotorCapSuffix}{megaSuffix}";
        FleetCountDisplay = $"{turbines.Count} / {map.MaxPads} Pads Built";
        CashBalanceDisplay = $"${plant.CashBalanceUsd:N0}";
        SubstationTierDisplay = tier == 0
            ? "Tier 0 (Unbuilt Greenfield)"
            : $"Tier {tier} / {ExpansionPricingPolicy.MaxSubstationTier} ({maxCrews} Crews • {maxTierUnits} Units • {tierMaxE:F0} MWh)";

        // 1. SUBSTATION CARD (TOP)
        UpdateTierTrackBadges(tier);
        if (tier == 0)
        {
            CurrentTierTitle = "CURRENT: TIER 0 (NO SUBSTATION BUILT)";
            CurrentTierDetails = "0 Plant Crews  •  0 Turbines  •  0 MWh BESS  •  Build Tier 1 Substation first to unlock site construction.";
        }
        else
        {
            CurrentTierTitle = $"CURRENT: TIER {tier} SUBSTATION";
            CurrentTierDetails = $"{maxCrews} Plant Crews  •  {maxTierUnits} Turbines  •  {tierMaxE:F0} MWh BESS ({tierMaxP:F0} MW PCS)";
        }

        if (work.ActiveSubstationUpgrade is not null || tier >= ExpansionPricingPolicy.MaxSubstationTier)
        {
            _pendingSubstationUpgrade = false;
        }

        if (tier >= ExpansionPricingPolicy.MaxSubstationTier)
        {
            NextTierTitle = "NEXT TIER: MAXIMUM CAPACITY REACHED";
            NextTierDetails = $"All {map.MaxPads} scenario turbine pads, {maxCrews} plant crews, and {tierMaxE:F0} MWh BESS unlocked.";
            CanOrderSubstationUpgrade = false;
            SubstationUpgradeButtonLabel = $"Substation Tier {ExpansionPricingPolicy.MaxSubstationTier} (MAX)";
            SubstationUpgradeToolTip = "Substation is already at maximum Tier 4 capacity.";
        }
        else
        {
            int nextTier = tier + 1;
            int nextCrews = ExpansionPricingPolicy.GetMaxHireablePlantCrewsForTier(nextTier, map.MaxPads);
            int nextUnits = ExpansionPricingPolicy.GetMaxTurbinesForTier(nextTier, map.MaxPads, map.StartingTurbineCount);
            var (nextMaxP, nextMaxE, _) = ExpansionPricingPolicy.GetMaxBessCeilingsForTier(nextTier, map.MaxPads);
            double upgCost = ExpansionPricingPolicy.ComputeSubstationUpgradeCapexUsd(nextTier, map);

            NextTierTitle = nextTier == 1
                ? "NEXT: BUILD TIER 1 SUBSTATION (REQUIRED FIRST)"
                : $"NEXT: TIER {nextTier} SUBSTATION (SEQUENTIAL UPGRADE)";
            string unitLabel = nextTier == ExpansionPricingPolicy.MaxSubstationTier
                ? $"{nextUnits} Turbines (Scenario Max)"
                : $"{nextUnits} Turbines";
            NextTierDetails = $"{nextCrews} Plant Crews  •  {unitLabel}  •  {nextMaxE:F0} MWh BESS ({nextMaxP:F0} MW PCS)";

            bool hasCash = plant.CashBalanceUsd >= upgCost;
            CanOrderSubstationUpgrade = work.ActiveSubstationUpgrade is null && !_pendingSubstationUpgrade && hasCash;
            SubstationUpgradeButtonLabel = _pendingSubstationUpgrade
                ? $"Funding Tier {nextTier} Substation..."
                : (nextTier == 1
                    ? $"Build Tier 1 Substation (${upgCost:N0})"
                    : $"Upgrade Substation → Tier {nextTier} (${upgCost:N0})");
            SubstationUpgradeToolTip = work.ActiveSubstationUpgrade is not null
                ? "A substation construction project is already in progress."
                : (!hasCash
                    ? $"Requires ${upgCost:N0} available cash (current: ${plant.CashBalanceUsd:N0})."
                    : (nextTier == 1
                        ? "Construct initial greenfield Tier 1 Substation (no LOTO required)."
                        : $"Upgrade SUB-001 sequentially from Tier {tier} to Tier {nextTier} (requires SUB-001 breaker open + Electrical LOTO)."));
        }

        var subUpg = work.ActiveSubstationUpgrade;
        if (subUpg is not null)
        {
            ActiveSubstationUpgradeVisibility = Visibility.Visible;
            bool held = !string.IsNullOrWhiteSpace(subUpg.GateBlockedReason);
            ActiveSubstationUpgradeDisplay = held
                ? $"SUBSTATION TIER {subUpg.TargetTier} CONSTRUCTION (~{subUpg.TicksRemaining} min) | HOLD: {subUpg.GateBlockedReason}"
                : $"SUBSTATION TIER {subUpg.TargetTier} CONSTRUCTION IN PROGRESS | ~{subUpg.TicksRemaining} min remaining";
            SubstationCardBorderBrush = held ? AmberBrush : NeutralBorderBrush;
        }
        else
        {
            ActiveSubstationUpgradeVisibility = Visibility.Collapsed;
            SubstationCardBorderBrush = tier == 0 ? AmberBrush : NeutralBorderBrush;
        }

        // 2. BESS RACK CONSTRUCTION CARD (PRE-ENGINEERED MAP-SPECIFIC SEQUENTIAL RACK BAYS, 3-DAY BUILD)
        var commissionedRacks = plant.SafeSubstationTelemetry.SafeRacks;
        var allBessSlots = map.SafeBessExpansionSlots;
        var commissionedRackIds = commissionedRacks.Select(static r => r.RackId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var nextBessSlot = allBessSlots
            .OrderBy(static s => s.SlotIndex)
            .FirstOrDefault(s => !commissionedRackIds.Contains(s.RackId));

        if (work.ActiveBessConstructionProject is not null)
        {
            _pendingBessRackOrder = false;
        }

        if (commissionedRacks.Count == 0)
        {
            BessSizingSummary = tier == 0
                ? $"0 / {allBessSlots.Count} Rack Bays Built (0 kWh)  •  Build Tier 1 Substation first to unlock BESS installation."
                : $"0 / {allBessSlots.Count} Rack Bays Built (0 kWh)  •  Order the first BESS rack bay below to commission BES-001 (1.5-day external BESS specialist install).";
        }
        else
        {
            double totalUsableKwh = commissionedRacks.Where(static r => !r.IsEolIsolated).Sum(static r => r.EffectiveCapacityKwh);
            double totalNominalKwh = commissionedRacks.Sum(static r => r.NominalCapacityKwh);
            int eolCount = commissionedRacks.Count(static r => r.IsEolIsolated);
            string eolNote = eolCount > 0 ? $"  •  {eolCount} EOL Isolated" : string.Empty;
            BessSizingSummary =
                $"{commissionedRacks.Count} / {allBessSlots.Count} Rack Bays Built  •  {plant.BessRatedPowerMw:F2} MW / {totalUsableKwh:N0} kWh usable ({totalNominalKwh:N0} kWh nominal){eolNote}";
        }

        BessTierCapSummary = tier == 0
            ? "Substation Tier 0: 0 Rack Bays unlocked. Each rack includes LFP cells + integrated DC/AC inverter & AC/DC charge controller + 12 dedicated sensors."
            : $"Substation Tier {tier} Unlocked Bays: up to {allBessSlots.Count(s => s.RequiredSubstationTier <= tier)} / {allBessSlots.Count} Racks  •  Safety Gate: <= 45% storage SoC & BES-001 Isolation + LOTO during 1.5-day install.";

        if (nextBessSlot is null)
        {
            NextBessRackSummary = $"All {allBessSlots.Count} pre-engineered BESS rack bays on {map.DisplayName} are commissioned.";
            NextBessRackBrush = TealBrush;
            CanOrderNextBessRack = false;
            OrderBessRackButtonLabel = "All BESS Rack Bays Built";
            OrderBessRackToolTip = "All engineered BESS rack bays for this map are already installed.";
        }
        else
        {
            double rackCapex = ExpansionPricingPolicy.ComputeBessRackCapexUsd(nextBessSlot, map);
            bool tierMet = tier > 0 && tier >= nextBessSlot.RequiredSubstationTier;
            bool hasCash = plant.CashBalanceUsd >= rackCapex;
            bool busy = work.ActiveBessConstructionProject is not null || _pendingBessRackOrder;

            if (tier == 0)
            {
                NextBessRackSummary = $"LOCKED: Build Tier 1 Substation first. Next Bay: {nextBessSlot.RackId} ({nextBessSlot.NominalCapacityKwh:N0} kWh / {nextBessSlot.NominalPowerMw:F2} MW, integrated DC/AC & AC/DC).";
                NextBessRackBrush = AmberBrush;
            }
            else if (!tierMet)
            {
                NextBessRackSummary = $"TIER CAP REACHED: Next Bay {nextBessSlot.RackId} ({nextBessSlot.NominalCapacityKwh:N0} kWh / {nextBessSlot.NominalPowerMw:F2} MW) requires Substation Tier {nextBessSlot.RequiredSubstationTier}.";
                NextBessRackBrush = AmberBrush;
            }
            else
            {
                NextBessRackSummary = $"Next Bay #{nextBessSlot.SlotIndex}: {nextBessSlot.RackId} ({nextBessSlot.NominalCapacityKwh:N0} kWh / {nextBessSlot.NominalPowerMw:F2} MW • Integrated DC/AC + AC/DC • 1.5-Day (36h) BESS Specialist Build)";
                NextBessRackBrush = WhiteBrush;
            }

            CanOrderNextBessRack = tierMet && hasCash && !busy;
            OrderBessRackButtonLabel = _pendingBessRackOrder
                ? $"Funding {nextBessSlot.RackId}..."
                : $"Order BESS Rack {nextBessSlot.RackId} (${rackCapex:N0})";
            OrderBessRackToolTip = tier == 0
                ? "Build Tier 1 Substation before ordering BESS rack construction."
                : (!tierMet
                    ? $"Upgrade Substation to Tier {nextBessSlot.RequiredSubstationTier} to unlock bay {nextBessSlot.RackId}."
                    : (work.ActiveBessConstructionProject is not null
                        ? $"Wait for {work.ActiveBessConstructionProject.TargetRackId} construction to finish."
                        : (!hasCash
                            ? $"Insufficient funds (Requires ${rackCapex:N0}, Available: ${plant.CashBalanceUsd:N0})."
                            : $"Fund 1.5-day (36h) external BESS specialist installation of {nextBessSlot.RackId} ({nextBessSlot.NominalCapacityKwh:N0} kWh / {nextBessSlot.NominalPowerMw:F2} MW). Requires all existing racks <= 45% SoC & BES-001 isolated + LOTO.")));
        }

        var bessProj = work.ActiveBessConstructionProject;
        if (bessProj is not null)
        {
            ActiveBessConstructionVisibility = Visibility.Visible;
            int remDays = bessProj.TicksRemaining / 1440;
            int remHours = (bessProj.TicksRemaining % 1440) / 60;
            ActiveBessConstructionHeader = $"ACTIVE BESS RACK CONSTRUCTION: {bessProj.TargetRackId} ({bessProj.NominalCapacityKwh:N0} kWh / {bessProj.NominalPowerMw:F2} MW) • External BESS Specialist Crew";
            ActiveBessConstructionProgressDisplay = $"Remaining Build Time: ~{remDays}d {remHours}h ({bessProj.TicksRemaining} min)  •  CapEx Funded: ${bessProj.CapexUsd:N0}";
            if (!string.IsNullOrWhiteSpace(bessProj.GateBlockedReason))
            {
                ActiveBessConstructionGateDisplay = $"SAFETY GATE HOLD: {bessProj.GateBlockedReason}";
                ActiveBessConstructionGateBrush = AmberBrush;
                BessCardBorderBrush = AmberBrush;
            }
            else
            {
                ActiveBessConstructionGateDisplay = "Safety gates verified (<= 45% storage SoC & BES-001 LOTO). Installation advancing.";
                ActiveBessConstructionGateBrush = TealBrush;
                BessCardBorderBrush = NeutralBorderBrush;
            }
        }
        else
        {
            ActiveBessConstructionVisibility = Visibility.Collapsed;
            BessCardBorderBrush = NeutralBorderBrush;
        }

        // 3. TURBINE PAD CONSTRUCTION CARD
        var existingIds = turbines.Select(static t => t.TurbineId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var nextPad = map.ExpansionPads
            .OrderBy(static p => p.PadIndex)
            .FirstOrDefault(p => !existingIds.Contains(p.TurbineId));

        if (work.ActiveConstructionProject is not null)
        {
            _pendingTurbineOrder = false;
            foreach (var opt in ModelOptions) opt.ClearPending();
        }

        int nextPadReqTier = nextPad is null
            ? 0
            : Math.Max(nextPad.SubstationTierRequired,
                ExpansionPricingPolicy.ResolveRequiredSubstationTierForPad(nextPad.PadIndex, map.MaxPads, map.StartingTurbineCount));
        bool turbineAtTierCap = tier <= 0 || turbines.Count >= maxTierUnits || (nextPad is not null && nextPadReqTier > tier);

        if (nextPad is null)
        {
            NextPadSummary = $"All {map.MaxPads} pre-engineered turbine pads commissioned.";
            NextPadBrush = TealBrush;
        }
        else if (tier == 0)
        {
            NextPadSummary = $"LOCKED: Build Tier 1 Substation first. Next Pad: #{nextPad.PadIndex} ({nextPad.TurbineId} on {nextPad.FeederId}).";
            NextPadBrush = AmberBrush;
        }
        else if (turbineAtTierCap)
        {
            int neededTier = Math.Min(ExpansionPricingPolicy.MaxSubstationTier, Math.Max(nextPadReqTier, tier + 1));
            NextPadSummary = $"TIER CAP REACHED ({turbines.Count}/{maxTierUnits}): Pad #{nextPad.PadIndex} ({nextPad.TurbineId}) requires Substation Tier {neededTier}.";
            NextPadBrush = AmberBrush;
        }
        else
        {
            NextPadSummary = $"Ready ({turbines.Count}/{maxTierUnits} Tier Cap • {map.MaxPads} Max): Next Pad #{nextPad.PadIndex} ({nextPad.TurbineId} on {nextPad.FeederId})";
            NextPadBrush = WhiteBrush;
        }

        CanOpenRepowerDialog = turbines.Count > 0;
        RepowerButtonToolTip = turbines.Count == 0
            ? "Commission at least one turbine before opening the Repower / Upgrade dialog."
            : (work.ActiveConstructionProject is not null
                ? "Inspect salvage credits and upgrade targets (only 1 turbine construction/repower project may run at a time)."
                : "Repower an existing commissioned turbine to a newer OEM model with 20%-40% health-scaled salvage credit.");

        bool padAvailable = nextPad is not null && !turbineAtTierCap && work.ActiveConstructionProject is null && !_pendingTurbineOrder;
        foreach (var opt in ModelOptions)
        {
            var (modelEligible, modelBlock) = ExpansionPricingPolicy.CheckTurbineModelEligibility(opt.Model, map, tier);
            bool hasCash = plant.CashBalanceUsd >= opt.MapAdjustedCapexUsd;
            opt.CanOrder = padAvailable && modelEligible && hasCash;
            opt.DisabledReason = nextPad is null
                ? "All engineered pads on this map are commissioned. Use Repower / Upgrade Turbine... to upgrade existing pads."
                : (tier == 0
                    ? "Build Tier 1 Substation before constructing wind turbines."
                    : (!modelEligible
                        ? (modelBlock ?? $"Model is locked on {map.DisplayName}.")
                        : (turbineAtTierCap
                            ? $"Substation Tier {tier} turbine limit ({maxTierUnits}) reached. Upgrade Substation above."
                            : (work.ActiveConstructionProject is not null
                                ? "Wait for the active turbine construction/repowering project to complete."
                                : (!hasCash ? $"Insufficient funds (Requires {opt.CapexDisplay})." : $"Order {opt.DisplayName} on Pad #{nextPad.PadIndex}.")))));
        }

        var proj = work.ActiveConstructionProject;
        if (proj is not null)
        {
            ActiveProjectVisibility = Visibility.Visible;
            ActiveProjectHeader = proj.ProjectKind switch
            {
                ConstructionProjectKind.REPOWER_EXISTING => $"ACTIVE TURBINE REPOWERING: {proj.TurbineId} ({proj.PreviousModelId ?? "legacy"} -> {proj.ModelId}) • {proj.FeederId} (Salvage Credit: ${proj.SalvageCreditUsd:N0})",
                ConstructionProjectKind.REPLACE_MAIN_BEARING => $"ACTIVE MAIN SHAFT BEARING REPLACEMENT: {proj.TurbineId} • Crane/Jack-Up Lift",
                ConstructionProjectKind.REPLACE_PITCH_BEARING => $"ACTIVE PITCH BEARING REPLACEMENT: {proj.TurbineId} • Crane/Jack-Up Lift",
                ConstructionProjectKind.REPLACE_YAW_BEARING => $"ACTIVE YAW BEARING REPLACEMENT: {proj.TurbineId} • Heavy Crane/Jack-Up Lift",
                _ => $"ACTIVE TURBINE CONSTRUCTION: {proj.TurbineId} ({proj.ModelId}) on Pad #{proj.PadIndex} • {proj.FeederId}"
            };
            ActiveProjectStageDisplay = $"Stage: {FormatStage(proj.Stage)}  •  Estimated Stage Remaining: {proj.StageTicksRemaining} min";
            if (!string.IsNullOrWhiteSpace(proj.GateBlockedReason))
            {
                string craneEtaSuffix = string.Empty;
                var projCrane = work.SafeCraneBookings.FirstOrDefault(c =>
                    string.Equals(c.WorkOrderId, proj.ProjectId, StringComparison.OrdinalIgnoreCase)
                    && c.Status == CraneBookingStatus.MOBILIZING
                    && c.MobilizationTicksRemaining > 0);
                if (projCrane is not null)
                {
                    craneEtaSuffix = projCrane.MobilizationTicksRemaining >= 120
                        ? $" (ETA {projCrane.MobilizationTicksRemaining / 60.0:F1}h)"
                        : $" (ETA {projCrane.MobilizationTicksRemaining}m)";
                }
                ActiveProjectGateDisplay = $"SAFETY GATE HOLD: {proj.GateBlockedReason}{craneEtaSuffix}";
                ActiveProjectGateBrush = AmberBrush;
                TurbineCardBorderBrush = AmberBrush;
            }
            else
            {
                ActiveProjectGateDisplay = "Construction clearances verified. Work advancing.";
                ActiveProjectGateBrush = TealBrush;
                TurbineCardBorderBrush = NeutralBorderBrush;
            }
        }
        else
        {
            ActiveProjectVisibility = Visibility.Collapsed;
            TurbineCardBorderBrush = NeutralBorderBrush;
        }

        // 4. PLANT WORKFORCE EXPANSION CARD
        int currentPlantCrews = (work.CrewRoster ?? Array.Empty<CrewUnitState>())
            .Count(static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE && !c.IsRemoteMutualAid);
        int extraCrews = Math.Max(0, currentPlantCrews - 1);
        CrewCapacitySummary = tier == 0
            ? "Active Plant Crews: 0 / 0  •  Build Tier 1 Substation first to unlock crew hiring."
            : $"Active Plant Crews: {currentPlantCrews} / {maxCrews} (Tier {tier} Cap)  •  Extra Shift Payroll: +${extraCrews * 145:N0}/hr";

        if (tier == 0)
        {
            CrewSubstationNote = "External HV Contractors construct your Tier 1 Substation; plant field crews unlock at Tier 1.";
            CanHirePlantCrew = false;
            HireCrewButtonLabel = "Requires Tier 1 Substation";
            HireCrewToolTip = "Build Tier 1 Substation before hiring on-site plant crews.";
        }
        else if (currentPlantCrews >= maxCrews)
        {
            CrewSubstationNote = tier < ExpansionPricingPolicy.MaxSubstationTier
                ? $"Substation Tier {tier} crew cap reached ({maxCrews}). Upgrade to Tier {tier + 1} for up to {ExpansionPricingPolicy.GetMaxHireablePlantCrewsForTier(tier + 1, map.MaxPads)} crews."
                : $"Maximum Substation Tier {tier} crew capacity reached ({maxCrews} crews).";
            CanHirePlantCrew = false;
            HireCrewButtonLabel = $"At Tier {tier} Crew Cap ({currentPlantCrews}/{maxCrews})";
            HireCrewToolTip = CrewSubstationNote;
        }
        else
        {
            bool hasCash = plant.CashBalanceUsd >= PlantCrewHireCapexUsd;
            CrewSubstationNote = $"Onboarding CapEx: ${PlantCrewHireCapexUsd:N0} (+$145/hr shift payroll). Highest-stamina standby crew auto-dispatches first.";
            CanHirePlantCrew = hasCash;
            HireCrewButtonLabel = $"Hire Plant Field Crew (${PlantCrewHireCapexUsd:N0})";
            HireCrewToolTip = hasCash
                ? "Hire an additional on-site plant field maintenance crew."
                : $"Insufficient funds (Requires ${PlantCrewHireCapexUsd:N0}).";
        }

        RefreshUnifiedConsoleFromSnapshot(snap);
    }

    public void OrderNewTurbine(ExpansionTurbineModelOptionViewModel option)
    {
        _pendingTurbineOrder = true;
        foreach (var opt in ModelOptions) opt.CanOrder = false;

        var snap = _session.CurrentSnapshot;
        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"exp-ord-{snap.Tick}-{Guid.NewGuid():N}"[..24],
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "SITE",
            CommandType: CommandType.ORDER_NEW_TURBINE,
            Payload: new Dictionary<string, string> { ["modelId"] = option.ModelId }));

        StatusMessage = res.IsValid
            ? $"Command queued: {option.DisplayName} construction order ({option.CapexDisplay})."
            : $"Turbine order rejected: {res.RejectionReason}";
        if (res.IsValid) RefreshFromSnapshot(_session.CurrentSnapshot);
    }

    public void OrderSubstationUpgrade()
    {
        if (!CanOrderSubstationUpgrade) return;
        var snap = _session.CurrentSnapshot;
        int nextTier = Math.Clamp(snap.PlantBessGrid.SubstationTier, 0, ExpansionPricingPolicy.MaxSubstationTier) + 1;
        if (nextTier > ExpansionPricingPolicy.MaxSubstationTier) return;

        _pendingSubstationUpgrade = true;
        CanOrderSubstationUpgrade = false;
        SubstationUpgradeButtonLabel = $"Funding Tier {nextTier} Substation...";

        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"exp-sub-{snap.Tick}-{Guid.NewGuid():N}"[..24],
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "SUB-001",
            CommandType: CommandType.ORDER_SUBSTATION_UPGRADE,
            Payload: new Dictionary<string, string> { ["targetTier"] = nextTier.ToString() }));

        StatusMessage = res.IsValid
            ? (nextTier == 1
                ? "Command queued: Greenfield Tier 1 Substation construction funded for SUB-001."
                : $"Command queued: Substation Tier {nextTier} upgrade funded for SUB-001.")
            : $"Substation construction rejected: {res.RejectionReason}";
        if (res.IsValid) RefreshFromSnapshot(_session.CurrentSnapshot);
    }

    public void OrderNextBessRack()
    {
        if (!CanOrderNextBessRack) return;

        _pendingBessRackOrder = true;
        CanOrderNextBessRack = false;
        OrderBessRackButtonLabel = "Funding BESS Rack...";

        var snap = _session.CurrentSnapshot;
        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"bess-ord-{snap.Tick}-{Guid.NewGuid():N}"[..24],
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "BES-001",
            CommandType: CommandType.ORDER_NEW_BESS_RACK,
            Payload: new Dictionary<string, string>()));

        StatusMessage = res.IsValid
            ? "Command queued: Sequential BESS rack construction funded (3-day external BESS specialist install; requires <= 45% SoC & BES-001 LOTO)."
            : $"BESS rack order rejected: {res.RejectionReason}";
        if (res.IsValid) RefreshFromSnapshot(_session.CurrentSnapshot);
    }

    public void HirePlantCrew()
    {
        if (!CanHirePlantCrew) return;
        var snap = _session.CurrentSnapshot;
        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"hire-crew-{snap.Tick}-{Guid.NewGuid():N}"[..24],
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "SITE",
            CommandType: CommandType.HIRE_PLANT_CREW,
            Payload: new Dictionary<string, string>()));

        StatusMessage = res.IsValid
            ? $"Command queued: Hire additional on-site plant field crew (${PlantCrewHireCapexUsd:N0})."
            : $"Crew hire rejected: {res.RejectionReason}";
        if (res.IsValid) RefreshFromSnapshot(_session.CurrentSnapshot);
    }

    private void UpdateTierTrackBadges(int currentTier)
    {
        (Tier1BadgeBorder, Tier1BadgeBg, Tier1BadgeFg) = StyleForTierStep(1, currentTier);
        (Tier2BadgeBorder, Tier2BadgeBg, Tier2BadgeFg) = StyleForTierStep(2, currentTier);
        (Tier3BadgeBorder, Tier3BadgeBg, Tier3BadgeFg) = StyleForTierStep(3, currentTier);
        (Tier4BadgeBorder, Tier4BadgeBg, Tier4BadgeFg) = StyleForTierStep(4, currentTier);
    }

    private static (Brush Border, Brush Bg, Brush Fg) StyleForTierStep(int step, int currentTier)
    {
        if (step == currentTier)
        {
            return (TealBrush, ActiveTierBgBrush, TealBrush);
        }
        if (step < currentTier)
        {
            return (NeutralBorderBrush, ActiveTierBgBrush, WhiteBrush);
        }
        if (step == currentTier + 1)
        {
            return (SkyBrush, InactiveTierBgBrush, SkyBrush);
        }
        return (NeutralBorderBrush, InactiveTierBgBrush, MutedBrush);
    }

    private static string FormatStage(ConstructionStage stage) => stage switch
    {
        ConstructionStage.FOUNDATION_STAGING => "1/4 Foundation & Staging (Adjacent LOTO)",
        ConstructionStage.CRANE_TRANSIT => "2/4 Heavy Machinery & Crane Corridor Transit",
        ConstructionStage.TOWER_ERECTION => "3/4 Tower Erection & Rotor Lift (Wind/Crane Gated)",
        ConstructionStage.ELECTRICAL_TIE_IN => "4/4 Electrical Tie-In & Commissioning (Full-Plant Outage)",
        _ => "Commissioned"
    };

    private static SolidColorBrush Freeze(Color c) => Theme.ScadaThemePalette.Freeze(c);
}
