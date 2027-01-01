using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Runtime;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public sealed record CatalogReadinessStatus(
    string Code,
    string Label,
    Brush BadgeFg,
    Brush BadgeBg,
    Brush BadgeBorder,
    bool CanOrder,
    string Reason);

public sealed record TurbineMatrixPinViewModel(
    string RetrofitId,
    string TurbineId,
    string Glyph,
    string ToolTipText,
    Brush Fg,
    Brush Bg,
    Brush Border,
    bool IsClickable,
    bool IsNa);

public sealed class TurbineMatrixRowViewModel : ObservableBase
{
    private string _modelName = string.Empty;
    private string _modelToolTip = string.Empty;
    private string _coverageCoveredText = string.Empty;
    private string _coverageTotalText = string.Empty;
    private bool _isHighlighted;
    private IReadOnlyList<TurbineMatrixPinViewModel> _pins = Array.Empty<TurbineMatrixPinViewModel>();

    public required string TurbineId { get; init; }
    public required string ModelName { get => _modelName; set => SetProperty(ref _modelName, value); }
    public required string ModelToolTip { get => _modelToolTip; set => SetProperty(ref _modelToolTip, value); }
    public required string CoverageCoveredText { get => _coverageCoveredText; set => SetProperty(ref _coverageCoveredText, value); }
    public required string CoverageTotalText { get => _coverageTotalText; set => SetProperty(ref _coverageTotalText, value); }
    public required bool IsHighlighted { get => _isHighlighted; set => SetProperty(ref _isHighlighted, value); }
    public required IReadOnlyList<TurbineMatrixPinViewModel> Pins { get => _pins; set => SetProperty(ref _pins, value); }

    public void UpdateFrom(TurbineMatrixRowViewModel next)
    {
        ModelName = next.ModelName;
        ModelToolTip = next.ModelToolTip;
        CoverageCoveredText = next.CoverageCoveredText;
        CoverageTotalText = next.CoverageTotalText;
        IsHighlighted = next.IsHighlighted;
        if (!_pins.SequenceEqual(next.Pins))
        {
            Pins = next.Pins;
        }
    }
}

public sealed record RetrofitColumnHeaderViewModel(
    string RetrofitId,
    string ShortCode,
    string ToolTipText,
    int EligibleCount);

public sealed class UpgradeCardViewModel : ObservableBase
{
    private string _code = string.Empty;
    private string _scope = string.Empty;
    private string _displayName = string.Empty;
    private string _effect = string.Empty;
    private IReadOnlyList<string> _perks = Array.Empty<string>();
    private string? _otSensorNote;
    private string _capexLabel = string.Empty;
    private string _capexDisplay = string.Empty;
    private string _durationDisplay = string.Empty;
    private string _statusBadge = string.Empty;
    private Brush _statusFg = Brushes.Gray;
    private Brush _statusBg = Brushes.Transparent;
    private Brush _statusBorder = Brushes.Gray;
    private Brush _cardBg = Brushes.Transparent;
    private Brush _cardBorder = Brushes.Gray;
    private string _buttonLabel = string.Empty;
    private bool _canOrder;
    private string _buttonToolTip = string.Empty;

    public required string UpgradeId { get; init; }
    public required string Code { get => _code; set => SetProperty(ref _code, value); }
    public required string Scope { get => _scope; set => SetProperty(ref _scope, value); }
    public required string DisplayName { get => _displayName; set => SetProperty(ref _displayName, value); }
    public required string Effect { get => _effect; set => SetProperty(ref _effect, value); }
    public required IReadOnlyList<string> Perks { get => _perks; set => SetProperty(ref _perks, value); }
    public required string? OtSensorNote
    {
        get => _otSensorNote;
        set
        {
            if (SetProperty(ref _otSensorNote, value))
            {
                OnPropertyChanged(nameof(OtSensorVisibility));
            }
        }
    }
    public Visibility OtSensorVisibility => string.IsNullOrWhiteSpace(OtSensorNote) ? Visibility.Collapsed : Visibility.Visible;
    public required string CapexLabel { get => _capexLabel; set => SetProperty(ref _capexLabel, value); }
    public required string CapexDisplay { get => _capexDisplay; set => SetProperty(ref _capexDisplay, value); }
    public required string DurationDisplay { get => _durationDisplay; set => SetProperty(ref _durationDisplay, value); }
    public required string StatusBadge { get => _statusBadge; set => SetProperty(ref _statusBadge, value); }
    public required Brush StatusFg { get => _statusFg; set => SetProperty(ref _statusFg, value); }
    public required Brush StatusBg { get => _statusBg; set => SetProperty(ref _statusBg, value); }
    public required Brush StatusBorder { get => _statusBorder; set => SetProperty(ref _statusBorder, value); }
    public required Brush CardBg { get => _cardBg; set => SetProperty(ref _cardBg, value); }
    public required Brush CardBorder { get => _cardBorder; set => SetProperty(ref _cardBorder, value); }
    public required string ButtonLabel { get => _buttonLabel; set => SetProperty(ref _buttonLabel, value); }
    public required bool CanOrder { get => _canOrder; set => SetProperty(ref _canOrder, value); }
    public required string ButtonToolTip { get => _buttonToolTip; set => SetProperty(ref _buttonToolTip, value); }

    public void UpdateFrom(UpgradeCardViewModel next)
    {
        Code = next.Code;
        Scope = next.Scope;
        DisplayName = next.DisplayName;
        Effect = next.Effect;
        if (!_perks.SequenceEqual(next.Perks, StringComparer.Ordinal))
        {
            Perks = next.Perks;
        }
        OtSensorNote = next.OtSensorNote;
        CapexLabel = next.CapexLabel;
        CapexDisplay = next.CapexDisplay;
        DurationDisplay = next.DurationDisplay;
        StatusBadge = next.StatusBadge;
        StatusFg = next.StatusFg;
        StatusBg = next.StatusBg;
        StatusBorder = next.StatusBorder;
        CardBg = next.CardBg;
        CardBorder = next.CardBorder;
        ButtonLabel = next.ButtonLabel;
        CanOrder = next.CanOrder;
        ButtonToolTip = next.ButtonToolTip;
    }
}

public sealed record BessRackRibbonChipViewModel(
    string RackId,
    string StateLabel,
    string SubText,
    Brush LabelFg,
    Brush SubFg,
    Brush Bg,
    Brush Border,
    double Opacity,
    bool IsClickable);

public sealed record SubGroupChipViewModel(
    string Key,
    string Label,
    bool IsSelected);

public sealed record ActiveConstructionRowViewModel(
    string WorkOrderId,
    string Title,
    string Target,
    string PhaseDisplay,
    double ProgressPct,
    string CapexDisplay,
    bool IsHeld,
    string GateBadge,
    string GateSubline,
    Brush GateFg,
    Brush GateBg,
    Brush ProgressBrush);

public sealed partial class FarmExpansionViewModel
{
    private static Brush InstalledCardBgBrush => ScadaThemeManager.CurrentPalette.BgPanel;
    private static Brush InstalledCardBorderBrush => ScadaThemeManager.CurrentPalette.BorderMajor;
    private static Brush StandardCardBgBrush => ScadaThemeManager.CurrentPalette.BgPanel;
    private static Brush TealBadgeBgBrush => ScadaThemeManager.CurrentPalette.AccentNomBg;
    private static Brush SkyBadgeBgBrush => ScadaThemeManager.CurrentPalette.AccentInfoBg;
    private static Brush AmberBadgeBgBrush => ScadaThemeManager.CurrentPalette.AccentWarnBg;
    private static Brush LotoBadgeFgBrush => ScadaThemeManager.CurrentPalette.AccentLoto;
    private static Brush LotoBadgeBgBrush => ScadaThemeManager.CurrentPalette.AccentLotoBg;
    private static Brush LotoBadgeBorderBrush => ScadaThemeManager.CurrentPalette.AccentLoto;
    private static Brush PinAvailBgBrush => ScadaThemeManager.CurrentPalette.BgPanel;
    private static Brush PinAvailBorderBrush => ScadaThemeManager.CurrentPalette.BorderMajor;
    private static Brush PinLockBgBrush => ScadaThemeManager.CurrentPalette.BgWell;
    private static Brush PinLockFgBrush => ScadaThemeManager.CurrentPalette.TextMuted;
    private static Brush PinOemBorderBrush => ScadaThemeManager.CurrentPalette.AccentInfo;
    private static Brush BayOnlineBgBrush => ScadaThemeManager.CurrentPalette.AccentNomBg;
    private static Brush BayBuildBgBrush => ScadaThemeManager.CurrentPalette.AccentWarnBg;

    private string _activeTabKey = "ACTIVE";
    private string _activeSubGroup = "ALL";
    private string? _highlightedTurbineId;
    private ScadaSnapshot? _latestSnap;
    private string? _lastTurbineMatrixFingerprint;
    private string? _lastBessRibbonFingerprint;

    // Terse non-redundant hero metrics under window header
    private string _heroNameplateDisplay = "0.0 MW";
    private string _heroRetrofitCoverageDisplay = "0%";
    private string _heroCrewsDisplay = "0/0";

    // 4-tile KPI ribbon
    private string _kpiSubstationTitle = "Tier 1 / 4";
    private Brush _kpiSubstationBrush = SkyBrush;
    private Brush _kpiSubstationBorder = NeutralBorderBrush;
    private string _kpiPadsBessValue = "0/12 Pads • 0/6 BESS";
    private string _kpiTierCapsSubline = "Tier Caps: 0 Units • 0 Racks • 0 Crews";
    private string _kpiActiveBuildsValue = "0 Active";
    private Brush _kpiActiveBuildsBrush = WhiteBrush;
    private Brush _kpiActiveBuildsBorder = NeutralBorderBrush;
    private string _kpiHqUpgradesSubline = "ADM-001 Offices: 0/6 • 0 Upgrades";

    // 7 Tab headers (stable widths in XAML)
    private string _turbinesTabHeader = "Turbines (0/12)";
    private string _substationTabHeader = "Substation & Grid (T1)";
    private string _bessTabHeader = "BESS (0/6)";
    private string _hqTabHeader = "Admin HQ (0/6)";
    private string _activeProjectsTabHeader = "Active Projects (0)";
    private bool _hasActiveProjectHolds;

    // Active tab banner copy
    private string _tabBannerTitle = "TURBINE FLEET & RETROFIT CAPABILITY MATRIX";
    private string _tabBannerHint = "Frozen left columns with ellipsis model truncation. Click any available pin or column header to configure and order.";
    private string _tabInstalledCountSummary = string.Empty;
    private string _turbinesDimensionsSummary = string.Empty;
    private string _primaryTabActionLabel = string.Empty;
    private bool _primaryTabActionEnabled;
    private string? _primaryTabActionUpgradeId;
    private string _secondaryTabActionLabel = string.Empty;
    private bool _secondaryTabActionEnabled;
    private string? _secondaryTabActionUpgradeId;
    private string _plantAccessBadgeText = "Site Access: ONSHORE";

    public LoadedMapBundle MapBundle => _bundle;
    public ScadaSnapshot LatestSnapshot => _latestSnap ?? _session.CurrentSnapshot;

    public void RefreshTheme()
    {
        _lastTurbineMatrixFingerprint = null;
        _lastBessRibbonFingerprint = null;
        RefreshFromSnapshot(LatestSnapshot);
    }

    public ObservableCollection<TurbineMatrixRowViewModel> TurbineMatrixRows { get; } = new();
    public ObservableCollection<RetrofitColumnHeaderViewModel> RetrofitColumns { get; } = new();
    public ObservableCollection<SubGroupChipViewModel> SubGroupChips { get; } = new();
    public ObservableCollection<BessRackRibbonChipViewModel> BessRackChips { get; } = new();
    public ObservableCollection<UpgradeCardViewModel> CurrentSystemCards { get; } = new();
    public ObservableCollection<ActiveConstructionRowViewModel> ActiveProjectRows { get; } = new();

    public RelayCommand SelectTabCommand { get; private set; } = null!;
    public RelayCommand SelectSubGroupCommand { get; private set; } = null!;

    public string? HighlightedTurbineId
    {
        get => _highlightedTurbineId;
        set
        {
            if (SetProperty(ref _highlightedTurbineId, value) && _latestSnap is not null)
            {
                RebuildActiveTabView(_latestSnap);
            }
        }
    }

    public string ActiveTabKey
    {
        get => _activeTabKey;
        private set
        {
            if (SetProperty(ref _activeTabKey, value))
            {
                _activeSubGroup = "ALL";
                NotifyTabVisibilities();
                if (_latestSnap is not null)
                {
                    RebuildActiveTabView(_latestSnap);
                }
            }
        }
    }

    public string HeroNameplateDisplay { get => _heroNameplateDisplay; private set => SetProperty(ref _heroNameplateDisplay, value); }
    public string HeroRetrofitCoverageDisplay { get => _heroRetrofitCoverageDisplay; private set => SetProperty(ref _heroRetrofitCoverageDisplay, value); }
    public string HeroCrewsDisplay { get => _heroCrewsDisplay; private set => SetProperty(ref _heroCrewsDisplay, value); }

    public string KpiSubstationTitle { get => _kpiSubstationTitle; private set => SetProperty(ref _kpiSubstationTitle, value); }
    public Brush KpiSubstationBrush { get => _kpiSubstationBrush; private set => SetProperty(ref _kpiSubstationBrush, value); }
    public Brush KpiSubstationBorder { get => _kpiSubstationBorder; private set => SetProperty(ref _kpiSubstationBorder, value); }
    public string KpiPadsBessValue { get => _kpiPadsBessValue; private set => SetProperty(ref _kpiPadsBessValue, value); }
    public string KpiTierCapsSubline { get => _kpiTierCapsSubline; private set => SetProperty(ref _kpiTierCapsSubline, value); }
    public string KpiActiveBuildsValue { get => _kpiActiveBuildsValue; private set => SetProperty(ref _kpiActiveBuildsValue, value); }
    public Brush KpiActiveBuildsBrush { get => _kpiActiveBuildsBrush; private set => SetProperty(ref _kpiActiveBuildsBrush, value); }
    public Brush KpiActiveBuildsBorder { get => _kpiActiveBuildsBorder; private set => SetProperty(ref _kpiActiveBuildsBorder, value); }
    public string KpiHqUpgradesSubline { get => _kpiHqUpgradesSubline; private set => SetProperty(ref _kpiHqUpgradesSubline, value); }

    public string TurbinesTabHeader { get => _turbinesTabHeader; private set => SetProperty(ref _turbinesTabHeader, value); }
    public string SubstationTabHeader { get => _substationTabHeader; private set => SetProperty(ref _substationTabHeader, value); }
    public string BessTabHeader { get => _bessTabHeader; private set => SetProperty(ref _bessTabHeader, value); }
    public string HqTabHeader { get => _hqTabHeader; private set => SetProperty(ref _hqTabHeader, value); }
    public string ActiveProjectsTabHeader { get => _activeProjectsTabHeader; private set => SetProperty(ref _activeProjectsTabHeader, value); }
    public bool HasActiveProjectHolds { get => _hasActiveProjectHolds; private set => SetProperty(ref _hasActiveProjectHolds, value); }

    public bool IsTurbinesTab => ActiveTabKey == "TURBINES";
    public bool IsSubstationTab => ActiveTabKey == "SUBSTATION";
    public bool IsBessTab => ActiveTabKey == "BESS";
    public bool IsWorkforceTab => ActiveTabKey == "WORKFORCE";
    public bool IsPlantTab => ActiveTabKey == "PLANT";
    public bool IsHqTab => ActiveTabKey == "HQ";
    public bool IsActiveTab => ActiveTabKey == "ACTIVE";

    public Visibility TurbinesMatrixVisibility => IsTurbinesTab ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SystemCardGridVisibility => (IsSubstationTab || IsBessTab || IsWorkforceTab || IsPlantTab || IsHqTab) ? Visibility.Visible : Visibility.Collapsed;
    public Visibility BessRibbonVisibility => IsBessTab ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ActiveProjectsVisibility => IsActiveTab ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SubGroupStripVisibility => SubGroupChips.Count > 1 && SystemCardGridVisibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
    public Visibility PrimaryTabActionVisibility => !string.IsNullOrWhiteSpace(PrimaryTabActionLabel) ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SecondaryTabActionVisibility => !string.IsNullOrWhiteSpace(SecondaryTabActionLabel) ? Visibility.Visible : Visibility.Collapsed;
    public Visibility PlantAccessBadgeVisibility => IsPlantTab ? Visibility.Visible : Visibility.Collapsed;
    public Visibility EmptyTurbinesNoticeVisibility => IsTurbinesTab && TurbineMatrixRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility EmptyActiveProjectsVisibility => IsActiveTab && ActiveProjectRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    public string TabBannerTitle { get => _tabBannerTitle; private set => SetProperty(ref _tabBannerTitle, value); }
    public string TabBannerHint { get => _tabBannerHint; private set => SetProperty(ref _tabBannerHint, value); }
    public string TabInstalledCountSummary { get => _tabInstalledCountSummary; private set => SetProperty(ref _tabInstalledCountSummary, value); }
    public string TurbinesDimensionsSummary { get => _turbinesDimensionsSummary; private set => SetProperty(ref _turbinesDimensionsSummary, value); }
    public string PrimaryTabActionLabel { get => _primaryTabActionLabel; private set { if (SetProperty(ref _primaryTabActionLabel, value)) OnPropertyChanged(nameof(PrimaryTabActionVisibility)); } }
    public bool PrimaryTabActionEnabled { get => _primaryTabActionEnabled; private set => SetProperty(ref _primaryTabActionEnabled, value); }
    public string? PrimaryTabActionUpgradeId => _primaryTabActionUpgradeId;
    public string SecondaryTabActionLabel { get => _secondaryTabActionLabel; private set { if (SetProperty(ref _secondaryTabActionLabel, value)) OnPropertyChanged(nameof(SecondaryTabActionVisibility)); } }
    public bool SecondaryTabActionEnabled { get => _secondaryTabActionEnabled; private set => SetProperty(ref _secondaryTabActionEnabled, value); }
    public string? SecondaryTabActionUpgradeId => _secondaryTabActionUpgradeId;
    public string PlantAccessBadgeText { get => _plantAccessBadgeText; private set => SetProperty(ref _plantAccessBadgeText, value); }

    private void InitializeUnifiedConsole()
    {
        SelectTabCommand = new RelayCommand(p =>
        {
            if (p is string key && !string.IsNullOrWhiteSpace(key))
            {
                ActiveTabKey = key.Trim().ToUpperInvariant();
            }
        });
        SelectSubGroupCommand = new RelayCommand(p =>
        {
            if (p is string sg && !string.IsNullOrWhiteSpace(sg))
            {
                _activeSubGroup = sg;
                if (_latestSnap is not null)
                {
                    RebuildActiveTabView(_latestSnap);
                }
            }
        });
    }

    private void NotifyTabVisibilities()
    {
        OnPropertyChanged(nameof(IsTurbinesTab));
        OnPropertyChanged(nameof(IsSubstationTab));
        OnPropertyChanged(nameof(IsBessTab));
        OnPropertyChanged(nameof(IsWorkforceTab));
        OnPropertyChanged(nameof(IsPlantTab));
        OnPropertyChanged(nameof(IsHqTab));
        OnPropertyChanged(nameof(IsActiveTab));
        OnPropertyChanged(nameof(TurbinesMatrixVisibility));
        OnPropertyChanged(nameof(SystemCardGridVisibility));
        OnPropertyChanged(nameof(BessRibbonVisibility));
        OnPropertyChanged(nameof(ActiveProjectsVisibility));
        OnPropertyChanged(nameof(SubGroupStripVisibility));
        OnPropertyChanged(nameof(PlantAccessBadgeVisibility));
        OnPropertyChanged(nameof(EmptyTurbinesNoticeVisibility));
        OnPropertyChanged(nameof(EmptyActiveProjectsVisibility));
    }

    private void RefreshUnifiedConsoleFromSnapshot(ScadaSnapshot snap)
    {
        _latestSnap = snap;
        var map = _bundle.Map;
        var plant = snap.PlantBessGrid;
        var work = snap.WorkEmergency;
        var turbines = snap.TurbineFleet.Turbines;
        var access = snap.WeatherSite.SiteAccessMode;
        var catalog = UpgradeCatalog.All;

        int tier = Math.Clamp(plant.SubstationTier, 0, ExpansionPricingPolicy.MaxSubstationTier);
        int maxPads = Math.Max(map.MaxPads, turbines.Count);
        int tierTurbineCap = ExpansionPricingPolicy.GetMaxTurbinesForTier(tier, map.MaxPads, map.StartingTurbineCount);
        int maxCrews = ExpansionPricingPolicy.GetMaxHireablePlantCrewsForTier(tier, map.MaxPads);
        int currentCrews = (work.CrewRoster ?? Array.Empty<CrewUnitState>())
            .Count(static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE && !c.IsRemoteMutualAid);

        var bessRacks = plant.SafeSubstationTelemetry.SafeRacks;
        var bessSpecs = map.SafeBessExpansionSlots.OrderBy(static s => s.SlotIndex).ToList();
        int bessBuilt = bessRacks.Count;
        int bessMax = Math.Max(bessSpecs.Count, bessBuilt);
        int bessTierCap = bessSpecs.Count(s => tier > 0 && s.RequiredSubstationTier <= tier);

        // Hero stats (terse, zero duplication with KPI row)
        double installedMw = turbines.Sum(t => _bundle.TurbineModels.TryGetValue(t.ModelId, out var m) ? m.RatedPowerMw : 3.0);
        HeroNameplateDisplay = $"{installedMw:F1} MW";
        HeroCrewsDisplay = $"{currentCrews}/{maxCrews}";

        var applicableRetrofits = catalog
            .Where(i => i.ScopeKind == UpgradeScopeKind.TURBINE_RETROFIT && i.IsApplicableToMap(access))
            .ToList();
        int totalSlots = 0;
        int coveredSlots = 0;
        foreach (var t in turbines)
        {
            _bundle.TurbineModels.TryGetValue(t.ModelId, out var model);
            foreach (var r in applicableRetrofits)
            {
                if (UpgradeCatalog.IsRetrofitNotApplicableToUnit(t, r, access)) continue;
                totalSlots++;
                if (t.HasRetrofit(r.Id) || UpgradeCatalog.IsFactoryEquippedOnUnit(t, model, r))
                {
                    coveredSlots++;
                }
            }
        }
        int retrofitPct = totalSlots > 0 ? (int)Math.Round((coveredSlots / (double)totalSlots) * 100.0) : 0;
        HeroRetrofitCoverageDisplay = $"{retrofitPct}%";

        // Active projects collection (unified across core builds, plant upgrades, and turbine retrofits)
        RebuildActiveProjectRows(snap);
        int holdCount = ActiveProjectRows.Count(static r => r.IsHeld);
        HasActiveProjectHolds = holdCount > 0;

        int hqTotal = catalog.Count(static i => i.Category == UpgradeCategory.ADMIN_HQ);
        int hqBuilt = catalog.Count(i => i.Category == UpgradeCategory.ADMIN_HQ && plant.HasPlantUpgrade(i.Id));
        int plantUpgradesCount = plant.SafeInstalledPlantUpgrades.Count;

        // 4-tile KPI ribbon
        KpiSubstationTitle = tier == 0 ? "Tier 0 (Greenfield)" : $"Tier {tier} / 4";
        KpiSubstationBrush = tier == 0 ? AmberBrush : SkyBrush;
        KpiSubstationBorder = tier == 0 ? AmberBrush : NeutralBorderBrush;
        KpiPadsBessValue = $"{turbines.Count}/{maxPads} Pads • {bessBuilt}/{bessMax} BESS";
        KpiTierCapsSubline = $"Tier Caps: {tierTurbineCap} Units • {bessTierCap} Racks • {maxCrews} Crews";
        KpiActiveBuildsValue = holdCount > 0 ? $"{ActiveProjectRows.Count} Active ({holdCount} Hold)" : $"{ActiveProjectRows.Count} Active";
        KpiActiveBuildsBrush = holdCount > 0 ? AmberBrush : WhiteBrush;
        KpiActiveBuildsBorder = holdCount > 0 ? AmberBrush : NeutralBorderBrush;
        KpiHqUpgradesSubline = $"ADM-001 Offices: {hqBuilt}/{hqTotal} • {plantUpgradesCount} Upgrades";

        // Tab headers
        TurbinesTabHeader = $"Turbines ({turbines.Count}/{maxPads})";
        SubstationTabHeader = $"Substation & Grid (T{tier})";
        BessTabHeader = $"BESS ({bessBuilt}/{bessMax})";
        HqTabHeader = $"Admin HQ ({hqBuilt}/{hqTotal})";
        ActiveProjectsTabHeader = $"Active Projects ({ActiveProjectRows.Count})";
        PlantAccessBadgeText = $"Site Access: {access}";

        RebuildActiveTabView(snap);
    }

    private void RebuildActiveTabView(ScadaSnapshot snap)
    {
        var access = snap.WeatherSite.SiteAccessMode;
        var catalog = UpgradeCatalog.All;
        var pending = _session.ActionButtons.GetActiveEntries();

        if (IsTurbinesTab)
        {
            TabBannerTitle = "TURBINE FLEET & RETROFIT CAPABILITY MATRIX";
            TabBannerHint = "Frozen left columns with ellipsis model truncation (hover model for full name). Click any available pin or column code header to order.";
            var padSpec = UpgradeCatalog.Find("TURB-NEW-PAD");
            var repSpec = UpgradeCatalog.Find("TURB-REPOWER");
            var padSt = padSpec is not null ? EvaluateItemStatus(padSpec, snap, _bundle, pending) : null;
            var repSt = repSpec is not null ? EvaluateItemStatus(repSpec, snap, _bundle, pending) : null;
            PrimaryTabActionLabel = padSt is not null ? $"Order New Turbine ({padSt.Label})..." : "Order New Turbine...";
            PrimaryTabActionEnabled = padSt?.CanOrder ?? false;
            _primaryTabActionUpgradeId = "TURB-NEW-PAD";
            SecondaryTabActionLabel = "Repower Turbine...";
            SecondaryTabActionEnabled = repSt?.CanOrder ?? false;
            _secondaryTabActionUpgradeId = "TURB-REPOWER";

            RebuildTurbinesMatrix(snap, access);
            OnPropertyChanged(nameof(EmptyTurbinesNoticeVisibility));
            OnPropertyChanged(nameof(SubGroupStripVisibility));
            return;
        }

        if (IsActiveTab)
        {
            TabBannerTitle = "ACTIVE INFRASTRUCTURE BUILDS, RETROFITS & HQ CONSTRUCTION";
            TabBannerHint = "Single-click any WO-ID pill to open Work Order Details. Major Infrastructure runs 1 per track; Retrofits, Upgrades & HQ Offices run in parallel (max 1 retrofit per turbine).";
            PrimaryTabActionLabel = string.Empty;
            SecondaryTabActionLabel = string.Empty;
            TabInstalledCountSummary = $"Showing {ActiveProjectRows.Count} Active";
            OnPropertyChanged(nameof(EmptyActiveProjectsVisibility));
            OnPropertyChanged(nameof(SubGroupStripVisibility));
            return;
        }

        UpgradeSysTab sysTab = ActiveTabKey switch
        {
            "SUBSTATION" => UpgradeSysTab.SUBSTATION,
            "BESS" => UpgradeSysTab.BESS,
            "WORKFORCE" => UpgradeSysTab.WORKFORCE,
            "PLANT" => UpgradeSysTab.PLANT,
            _ => UpgradeSysTab.HQ
        };

        SecondaryTabActionLabel = string.Empty;
        _secondaryTabActionUpgradeId = null;

        if (sysTab == UpgradeSysTab.SUBSTATION)
        {
            TabBannerTitle = "SUBSTATION, FEEDERS, POWER BUS, TRANSMISSION, DIESEL & UPS";
            TabBannerHint = "Sequential substation tier expansion plus collector feeders, dual-ring HV bus, POI transmission DLR, black-start diesel, station UPS, and transformer cooling/DGA.";
            var subSt = EvaluateItemStatus(UpgradeCatalog.Find("SUB-TIER-UPG")!, snap, _bundle, pending);
            PrimaryTabActionLabel = snap.PlantBessGrid.SubstationTier <= 0
                ? $"Build Tier 1 Substation ({subSt.Label})..."
                : $"Upgrade Substation ({subSt.Label})...";
            PrimaryTabActionEnabled = subSt.CanOrder;
            _primaryTabActionUpgradeId = "SUB-TIER-UPG";
        }
        else if (sysTab == UpgradeSysTab.BESS)
        {
            TabBannerTitle = "BESS RACK BAYS & STORAGE SYSTEMS (BES-001)";
            var existingRacks = snap.PlantBessGrid.SafeSubstationTelemetry.SafeRacks;
            var (maxMw, maxMwh, _) = ExpansionPricingPolicy.GetMaxBessCeilingsForTier(
                snap.PlantBessGrid.SubstationTier,
                _bundle.Map.MaxPads,
                starterFloorMwh: _bundle.Map.StartingBessConfig.CapacityMwh,
                starterFloorMw: _bundle.Map.StartingBessConfig.RatedPowerMw);
            double curMwh = existingRacks.Sum(static r => r.NominalCapacityKwh) / 1000.0;
            double curMw = existingRacks.Sum(static r => r.NominalPowerMw);
            TabBannerHint = $"Yard Capacity: {curMwh:F1} / {maxMwh:F0} MWh  •  {curMw:F1} / {maxMw:F0} MW  •  {existingRacks.Count}/{_bundle.Map.SafeBessExpansionSlots.Count} Bays. Click a commissioned bay to repower or next empty bay to build.";
            var bessSt = EvaluateItemStatus(UpgradeCatalog.Find("BESS-RACK-NEXT")!, snap, _bundle, pending);
            PrimaryTabActionLabel = $"Order Next BESS Rack ({bessSt.Label})...";
            PrimaryTabActionEnabled = bessSt.CanOrder;
            _primaryTabActionUpgradeId = "BESS-RACK-NEXT";
            var repItem = UpgradeCatalog.Find("BESS-RACK-REPOWER");
            if (repItem is not null)
            {
                var repSt = EvaluateItemStatus(repItem, snap, _bundle, pending);
                SecondaryTabActionLabel = "Repower BESS Rack...";
                SecondaryTabActionEnabled = repSt.CanOrder;
                _secondaryTabActionUpgradeId = "BESS-RACK-REPOWER";
            }
            RebuildBessRackRibbon(snap);
        }
        else if (sysTab == UpgradeSysTab.WORKFORCE)
        {
            TabBannerTitle = "WORKFORCE FIELD GEAR & O&M MAINTENANCE BAY (BAY-001)";
            TabBannerHint = "Plant field crew capacity, mobility/tooling gear, plus BAY-001 spares crib, break room/bunks, heavy lifts/crane, and calibration bench.";
            var crwSt = EvaluateItemStatus(UpgradeCatalog.Find("WORK-HIRE-CREW")!, snap, _bundle, pending);
            PrimaryTabActionLabel = $"Hire Plant Field Crew ({crwSt.Label})...";
            PrimaryTabActionEnabled = crwSt.CanOrder;
            _primaryTabActionUpgradeId = "WORK-HIRE-CREW";
        }
        else if (sysTab == UpgradeSysTab.PLANT)
        {
            TabBannerTitle = "PLANT ENVIRONMENT, PERIMETER SECURITY & ACCESS SERVICES (ROADS / DOCKS)";
            TabBannerHint = $"Site-wide avian radar, grounding, backup met/ice telemetry, perimeter security, and civil/marine access infrastructure for {access} operations.";
            PrimaryTabActionLabel = string.Empty;
            _primaryTabActionUpgradeId = null;
        }
        else
        {
            TabBannerTitle = "ADMIN HQ (ADM-001) EXECUTIVE OFFICES, SOC & PUBLIC WINGS";
            TabBannerHint = "Construct dedicated offices and onboard permanent specialist staff delivering continuous plant-wide operational, financial, ecological, and emergency-response boosts.";
            PrimaryTabActionLabel = string.Empty;
            _primaryTabActionUpgradeId = null;
        }

        var tabItems = catalog
            .Where(i => i.SysTab == sysTab && i.IsApplicableToMap(access))
            .ToList();
        var subGroups = tabItems.Select(static i => i.SubGroup).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (!string.Equals(_activeSubGroup, "ALL", StringComparison.OrdinalIgnoreCase)
            && !subGroups.Contains(_activeSubGroup, StringComparer.OrdinalIgnoreCase))
        {
            _activeSubGroup = "ALL";
        }

        var nextChips = new List<SubGroupChipViewModel>();
        if (subGroups.Count > 1)
        {
            nextChips.Add(new SubGroupChipViewModel("ALL", $"All ({tabItems.Count})", _activeSubGroup == "ALL"));
            foreach (string g in subGroups)
            {
                int cnt = tabItems.Count(i => string.Equals(i.SubGroup, g, StringComparison.OrdinalIgnoreCase));
                nextChips.Add(new SubGroupChipViewModel(g, $"{g} ({cnt})", string.Equals(_activeSubGroup, g, StringComparison.OrdinalIgnoreCase)));
            }
        }
        ObservableCollectionSync.SyncInPlace(SubGroupChips, nextChips);
        OnPropertyChanged(nameof(SubGroupStripVisibility));

        int installedCount = tabItems.Count(i => EvaluateItemStatus(i, snap, _bundle, pending).Code == "INSTALLED");
        TabInstalledCountSummary = sysTab == UpgradeSysTab.HQ
            ? $"{installedCount} / {tabItems.Count} Offices Staffed"
            : $"{installedCount} / {tabItems.Count} Installed";

        var visibleItems = _activeSubGroup == "ALL"
            ? tabItems
            : tabItems.Where(i => string.Equals(i.SubGroup, _activeSubGroup, StringComparison.OrdinalIgnoreCase)).ToList();

        var nextCards = new List<UpgradeCardViewModel>(visibleItems.Count);
        foreach (var item in visibleItems)
        {
            var st = EvaluateItemStatus(item, snap, _bundle, pending);
            double capex = ResolveDynamicCapex(item, snap, _bundle);
            bool isInst = st.Code == "INSTALLED";
            bool isAct = st.Code == "ACTIVE";
            bool isQueued = st.Code == "QUEUED";
            string statusBadge = isInst
                ? (sysTab == UpgradeSysTab.HQ ? "● STAFFED & ACTIVE" : "● INSTALLED")
                : (isQueued ? "◐ QUEUED" : (isAct ? "◐ BUILDING" : st.Label));
            string btnLabel = isInst
                ? (sysTab == UpgradeSysTab.HQ ? "Commissioned" : "Installed")
                : (isQueued ? "Queued" : (isAct ? "In Progress" : (st.CanOrder ? (sysTab == UpgradeSysTab.HQ ? "Build Office..." : "Order...") : st.Label)));

            nextCards.Add(new UpgradeCardViewModel
            {
                UpgradeId = item.Id,
                Code = item.Code,
                Scope = item.Scope,
                DisplayName = item.GetDisplayName(access),
                Effect = item.Effect,
                Perks = item.Perks,
                OtSensorNote = item.OtSensorNote,
                CapexLabel = sysTab == UpgradeSysTab.HQ ? "OFFICE BUILD CAPEX" : "EST. CAPEX",
                CapexDisplay = capex > 0.0 ? $"${capex:N0}" : "MAX",
                DurationDisplay = $"• {item.DurationLabel}",
                StatusBadge = statusBadge,
                StatusFg = st.BadgeFg,
                StatusBg = st.BadgeBg,
                StatusBorder = st.BadgeBorder,
                CardBg = isInst ? InstalledCardBgBrush : StandardCardBgBrush,
                CardBorder = isInst ? InstalledCardBorderBrush : ((isAct || isQueued) ? AmberBrush : NeutralBorderBrush),
                ButtonLabel = btnLabel,
                CanOrder = st.CanOrder,
                ButtonToolTip = string.IsNullOrWhiteSpace(st.Reason) ? "Configure and order in New Project walkthrough" : st.Reason
            });
        }
        ObservableCollectionSync.SyncByKey(
            CurrentSystemCards,
            nextCards,
            sourceKey: static s => s.UpgradeId,
            rowKey: static r => r.UpgradeId,
            createRow: static s => s,
            updateRow: static (row, src) => row.UpdateFrom(src),
            keyComparer: StringComparer.OrdinalIgnoreCase);
    }

    private void RebuildTurbinesMatrix(ScadaSnapshot snap, SiteAccessMode access)
    {
        var retrofits = UpgradeCatalog.All
            .Where(i => i.ScopeKind == UpgradeScopeKind.TURBINE_RETROFIT && i.IsApplicableToMap(access))
            .ToList();
        var turbines = snap.TurbineFleet.Turbines;
        var orders = snap.WorkEmergency.WorkOrders ?? Array.Empty<WorkOrderRecord>();
        var pending = _session.ActionButtons.GetActiveEntries();
        int tier = snap.PlantBessGrid.SubstationTier;

        var fpBuilder = new System.Text.StringBuilder(256);
        fpBuilder.Append((int)access).Append('|').Append(tier).Append('|').Append(_highlightedTurbineId ?? string.Empty).Append('|').Append(turbines.Count).Append('|');
        for (int ti = 0; ti < turbines.Count; ti++)
        {
            var t = turbines[ti];
            fpBuilder.Append(t.TurbineId).Append(':').Append(t.ModelId).Append(':');
            var installed = t.SafeInstalledRetrofits;
            for (int ri = 0; ri < installed.Count; ri++)
            {
                fpBuilder.Append(installed[ri]).Append(',');
            }
            fpBuilder.Append(';');
        }
        for (int oi = 0; oi < orders.Count; oi++)
        {
            var w = orders[oi];
            if (string.Equals(w.TemplateId, "ec-turbine-oem-retrofit", StringComparison.OrdinalIgnoreCase)
                && !w.IsMasterWorkOrder
                && w.Status is not WorkOrderStatus.COMPLETED and not WorkOrderStatus.CANCELLED and not WorkOrderStatus.ABORTED_FAILED)
            {
                fpBuilder.Append('#').Append(w.WorkOrderId).Append(':').Append(w.TargetEntityId).Append(':').Append(w.MajorComponentName ?? string.Empty);
            }
        }
        for (int pi = 0; pi < pending.Count; pi++)
        {
            var p = pending[pi];
            if (p.CommandType == CommandType.ORDER_TURBINE_RETROFIT && IsPendingConstructionState(p.State))
            {
                fpBuilder.Append('~').Append(p.ActionBtnTag).Append(':').Append(p.TargetEntityId ?? string.Empty);
            }
        }
        string matrixFingerprint = fpBuilder.ToString();
        if (string.Equals(_lastTurbineMatrixFingerprint, matrixFingerprint, StringComparison.Ordinal)
            && TurbineMatrixRows.Count == turbines.Count
            && RetrofitColumns.Count == retrofits.Count)
        {
            return;
        }
        _lastTurbineMatrixFingerprint = matrixFingerprint;

        var nextColumns = new List<RetrofitColumnHeaderViewModel>(retrofits.Count);
        foreach (var r in retrofits)
        {
            int elig = turbines.Count(t => IsTurbineEligibleForRetrofit(t, r, snap, _bundle, pending));
            nextColumns.Add(new RetrofitColumnHeaderViewModel(
                r.Id,
                r.ShortCode,
                $"{r.GetDisplayName(access)} (${r.CapexUsd:N0}) - Click header to batch-equip {elig} eligible unit(s)",
                elig));
        }
        ObservableCollectionSync.SyncInPlace(RetrofitColumns, nextColumns);

        var nextMatrixRows = new List<TurbineMatrixRowViewModel>(turbines.Count);
        foreach (var t in turbines)
        {
            _bundle.TurbineModels.TryGetValue(t.ModelId, out var model);
            string modelName = model?.DisplayName ?? t.ModelId;
            double mw = model?.RatedPowerMw ?? 3.0;
            var activeRtrWo = orders.FirstOrDefault(w =>
                string.Equals(w.TargetEntityId, t.TurbineId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(w.TemplateId, "ec-turbine-oem-retrofit", StringComparison.OrdinalIgnoreCase)
                && !w.IsMasterWorkOrder
                && w.Status is not WorkOrderStatus.COMPLETED and not WorkOrderStatus.CANCELLED and not WorkOrderStatus.ABORTED_FAILED);

            int covered = 0;
            int applicable = 0;
            var pins = new List<TurbineMatrixPinViewModel>(retrofits.Count);
            foreach (var r in retrofits)
            {
                string rName = r.GetDisplayName(access);
                if (UpgradeCatalog.IsRetrofitNotApplicableToUnit(t, r, access))
                {
                    pins.Add(new(r.Id, t.TurbineId, "--", $"{t.TurbineId} / {rName}: Not applicable", MutedBrush, Brushes.Transparent, Brushes.Transparent, false, true));
                    continue;
                }

                applicable++;
                if (t.HasRetrofit(r.Id))
                {
                    covered++;
                    pins.Add(new(r.Id, t.TurbineId, "●", $"{t.TurbineId} / {rName}: Installed Retrofit", TealBrush, TealBadgeBgBrush, TealBrush, false, false));
                }
                else if (UpgradeCatalog.IsFactoryEquippedOnUnit(t, model, r))
                {
                    covered++;
                    pins.Add(new(r.Id, t.TurbineId, "◆", $"{t.TurbineId} / {rName}: Factory OEM Equipped", SkyBrush, SkyBadgeBgBrush, PinOemBorderBrush, false, false));
                }
                else if (activeRtrWo is not null && string.Equals(activeRtrWo.MajorComponentName, r.Id, StringComparison.OrdinalIgnoreCase))
                {
                    pins.Add(new(r.Id, t.TurbineId, "◐", $"{t.TurbineId} / {rName}: Installing Now ({activeRtrWo.WorkOrderId})", AmberBrush, AmberBadgeBgBrush, AmberBrush, false, false));
                }
                else if (HasPendingRetrofitForUnit(pending, t.TurbineId, r.Id))
                {
                    pins.Add(new(r.Id, t.TurbineId, "◐", $"{t.TurbineId} / {rName}: Job queued", AmberBrush, AmberBadgeBgBrush, AmberBrush, false, false));
                }
                else if (tier < r.MinSubstationTier)
                {
                    pins.Add(new(r.Id, t.TurbineId, $"T{r.MinSubstationTier}", $"{t.TurbineId} / {rName}: Requires Substation Tier {r.MinSubstationTier}", PinLockFgBrush, PinLockBgBrush, NeutralBorderBrush, false, false));
                }
                else
                {
                    bool busy = activeRtrWo is not null;
                    pins.Add(new(
                        r.Id,
                        t.TurbineId,
                        "·",
                        busy ? $"{t.TurbineId} / {rName}: Unit busy (max 1 active retrofit per turbine)" : $"{t.TurbineId} / {rName}: Available (${r.CapexUsd:N0}) - click to order",
                        busy ? PinLockFgBrush : MutedBrush,
                        busy ? PinLockBgBrush : PinAvailBgBrush,
                        busy ? NeutralBorderBrush : PinAvailBorderBrush,
                        !busy,
                        false));
                }
            }

            nextMatrixRows.Add(new TurbineMatrixRowViewModel
            {
                TurbineId = t.TurbineId,
                ModelName = modelName,
                ModelToolTip = $"{modelName} ({mw:F1} MW)",
                CoverageCoveredText = covered.ToString(),
                CoverageTotalText = $"/{applicable}",
                IsHighlighted = !string.IsNullOrWhiteSpace(_highlightedTurbineId) && string.Equals(t.TurbineId, _highlightedTurbineId, StringComparison.OrdinalIgnoreCase),
                Pins = pins
            });
        }
        ObservableCollectionSync.SyncByKey(
            TurbineMatrixRows,
            nextMatrixRows,
            sourceKey: static s => s.TurbineId,
            rowKey: static r => r.TurbineId,
            createRow: static s => s,
            updateRow: static (row, src) => row.UpdateFrom(src),
            keyComparer: StringComparer.OrdinalIgnoreCase);

        TurbinesDimensionsSummary = $"{turbines.Count}/{Math.Max(_bundle.Map.MaxPads, turbines.Count)} Pads × {retrofits.Count} Retrofit Columns";
        OnPropertyChanged(nameof(RetrofitColumns));
    }

    private void RebuildBessRackRibbon(ScadaSnapshot snap)
    {
        var specs = _bundle.Map.SafeBessExpansionSlots.OrderBy(static s => s.SlotIndex).ToList();
        var built = snap.PlantBessGrid.SafeSubstationTelemetry.SafeRacks;
        var active = snap.WorkEmergency.ActiveBessConstructionProject;
        int tier = snap.PlantBessGrid.SubstationTier;
        var pending = _session.ActionButtons.GetActiveEntries();
        var nextSt = EvaluateItemStatus(UpgradeCatalog.Find("BESS-RACK-NEXT")!, snap, _bundle, pending);
        string rackStateSig = string.Join(",", built.Select(static r => $"{r.RackId}:{r.NominalCapacityKwh:F0}:{r.CellHealthPct:F0}"));
        string ribbonFingerprint = $"{tier}|{built.Count}|{specs.Count}|{active?.ProjectId ?? string.Empty}|{active?.TicksRemaining ?? 0}|{nextSt.CanOrder}|{nextSt.Code}|{rackStateSig}";
        if (string.Equals(_lastBessRibbonFingerprint, ribbonFingerprint, StringComparison.Ordinal)
            && BessRackChips.Count == specs.Count)
        {
            return;
        }
        _lastBessRibbonFingerprint = ribbonFingerprint;

        var nextRackChips = new List<BessRackRibbonChipViewModel>(specs.Count);
        for (int i = 0; i < specs.Count; i++)
        {
            var s = specs[i];
            int num = i + 1;
            double capex = ExpansionPricingPolicy.ComputeBessRackCapexUsd(s, _bundle.Map);
            if (num <= built.Count)
            {
                var r = built[i];
                double mwh = r.NominalCapacityKwh / 1000.0;
                bool canRepower = active is null && tier >= 1;
                nextRackChips.Add(new(r.RackId, $"● ON • {mwh:F0} MWh", $"{r.CellHealthPct:F0}% SOH • Repower", TealBrush, MutedBrush, BayOnlineBgBrush, InstalledCardBorderBrush, 1.0, canRepower));
            }
            else if (num == built.Count + 1 && active is not null)
            {
                nextRackChips.Add(new(s.RackId, "◐ BUILD", $"{active.TicksRemaining} min left", AmberBrush, AmberBrush, BayBuildBgBrush, AmberBrush, 1.0, false));
            }
            else if (num == built.Count + 1 && nextSt.Code == "QUEUED")
            {
                nextRackChips.Add(new(s.RackId, "◐ QUEUED", "Job queued", AmberBrush, AmberBrush, BayBuildBgBrush, AmberBrush, 1.0, false));
            }
            else if (num == built.Count + 1 && nextSt.CanOrder)
            {
                nextRackChips.Add(new(s.RackId, "ORDER", $"${capex:N0}", SkyBrush, SkyBrush, StandardCardBgBrush, SkyBrush, 1.0, true));
            }
            else
            {
                bool locked = tier == 0 || s.RequiredSubstationTier > tier;
                nextRackChips.Add(new(s.RackId, locked ? "LOCK" : "NEXT", locked ? $"Requires T{s.RequiredSubstationTier}" : "Sequential", MutedBrush, MutedBrush, StandardCardBgBrush, NeutralBorderBrush, 0.50, false));
            }
        }
        ObservableCollectionSync.SyncInPlace(BessRackChips, nextRackChips);
    }

    private void RebuildActiveProjectRows(ScadaSnapshot snap)
    {
        var work = snap.WorkEmergency;
        var nextProjects = new List<ActiveConstructionRowViewModel>();

        if (work.ActiveConstructionProject is { } cp)
        {
            bool held = !string.IsNullOrWhiteSpace(cp.GateBlockedReason);
            int stageNum = cp.Stage switch
            {
                ConstructionStage.FOUNDATION_STAGING => 1,
                ConstructionStage.CRANE_TRANSIT => 2,
                ConstructionStage.TOWER_ERECTION => 3,
                ConstructionStage.ELECTRICAL_TIE_IN => 4,
                _ => 4
            };
            double pct = Math.Clamp(((stageNum - 1) * 25.0) + 12.0, 8.0, 95.0);
            string title = cp.ProjectKind switch
            {
                ConstructionProjectKind.REPOWER_EXISTING => $"Repower {cp.TurbineId} ({cp.PreviousModelId ?? "legacy"} -> {cp.ModelId})",
                ConstructionProjectKind.REPLACE_MAIN_BEARING => $"Replace Main Shaft Bearing ({cp.TurbineId})",
                ConstructionProjectKind.REPLACE_PITCH_BEARING => $"Replace Pitch Bearing ({cp.TurbineId})",
                ConstructionProjectKind.REPLACE_YAW_BEARING => $"Replace Yaw Bearing ({cp.TurbineId})",
                _ => $"Build {cp.TurbineId} ({cp.ModelId}, Pad #{cp.PadIndex})"
            };
            string gateDetail = held ? cp.GateBlockedReason! : $"~{cp.StageTicksRemaining} min in stage";
            if (held)
            {
                var cpCrane = work.SafeCraneBookings.FirstOrDefault(c =>
                    string.Equals(c.WorkOrderId, cp.ProjectId, StringComparison.OrdinalIgnoreCase)
                    && c.Status == CraneBookingStatus.MOBILIZING
                    && c.MobilizationTicksRemaining > 0);
                if (cpCrane is not null)
                {
                    gateDetail += cpCrane.MobilizationTicksRemaining >= 120
                        ? $" (ETA {cpCrane.MobilizationTicksRemaining / 60.0:F1}h)"
                        : $" (ETA {cpCrane.MobilizationTicksRemaining}m)";
                }
            }
            nextProjects.Add(new(
                cp.ProjectId, title, cp.TurbineId,
                cp.Stage == ConstructionStage.DEMOBILIZING ? "Demobilizing Crew & Crane" : $"Stage {stageNum}/4: {cp.Stage}", pct, $"${cp.CapexUsd:N0}",
                held, held ? "GATE HOLD" : "ADVANCING",
                gateDetail,
                held ? AmberBrush : TealBrush,
                held ? AmberBadgeBgBrush : TealBadgeBgBrush,
                held ? AmberBrush : SkyBrush));
        }

        if (work.ActiveSubstationUpgrade is { } sub)
        {
            bool held = !string.IsNullOrWhiteSpace(sub.GateBlockedReason);
            bool isGreenfield = !sub.RequiresFullSubstationLoto;
            int totalTicks = Math.Max(2, ExpansionPricingPolicy.GetSubstationUpgradeDurationTicks(sub.TargetTier));
            double pct = Math.Clamp(((totalTicks - sub.TicksRemaining) / (double)totalTicks) * 100.0, 5.0, 99.0);
            int p2Ticks = totalTicks - (totalTicks / 2);
            string phaseLabel = held
                ? "Awaiting SUB-001 LOTO"
                : (isGreenfield
                    ? (sub.TicksRemaining > p2Ticks ? "Phase 1/2: Site Prep & Grounding" : "Phase 2/2: Transformer & Commissioning")
                    : "Phase 2/2: Switchyard Expansion");
            string title = isGreenfield
                ? $"Build Tier {sub.TargetTier} Substation (SUB-001)"
                : $"Substation Tier {sub.TargetTier} Upgrade (SUB-001)";
            string eta = sub.TicksRemaining >= 60
                ? $"~{sub.TicksRemaining / 60.0:F1} hr remaining (Ext. HV Contractor)"
                : $"~{sub.TicksRemaining} min remaining (Ext. HV Contractor)";
            nextProjects.Add(new(
                sub.UpgradeId, title, "SUB-001",
                phaseLabel, pct, $"${sub.CapexUsd:N0}",
                held, held ? "GATE HOLD" : "ADVANCING",
                held ? sub.GateBlockedReason! : eta,
                held ? AmberBrush : TealBrush,
                held ? AmberBadgeBgBrush : TealBadgeBgBrush,
                held ? AmberBrush : SkyBrush));
        }

        if (work.ActiveBessConstructionProject is { } bes)
        {
            bool held = !string.IsNullOrWhiteSpace(bes.GateBlockedReason);
            double pct = bes.TotalTicks > 0 ? Math.Clamp((1.0 - (bes.TicksRemaining / (double)bes.TotalTicks)) * 100.0, 5.0, 98.0) : 25.0;
            string bessTitle = bes.IsRepower
                ? $"Repower BESS Rack {bes.TargetRackId} ({bes.NominalCapacityKwh:N0} kWh / {bes.NominalPowerMw:F1} MW)"
                : $"Commission BESS Rack {bes.TargetRackId} ({bes.NominalCapacityKwh:N0} kWh / {bes.NominalPowerMw:F1} MW)";
            string bessPhase = bes.IsRepower
                ? "1.0-Day (24h) Pad-Reuse Repower"
                : "1.5-Day (36h) External BESS Specialist Install";
            nextProjects.Add(new(
                bes.ProjectId, bessTitle, "BES-001",
                bessPhase, pct, $"${bes.CapexUsd:N0}",
                held, held ? "GATE HOLD" : "ADVANCING",
                held ? bes.GateBlockedReason! : $"~{bes.TicksRemaining / 60.0:F1} hr remaining",
                held ? AmberBrush : TealBrush,
                held ? AmberBadgeBgBrush : TealBadgeBgBrush,
                held ? AmberBrush : SkyBrush));
        }

        foreach (var up in work.SafeActivePlantUpgrades)
        {
            bool held = !string.IsNullOrWhiteSpace(up.GateBlockedReason);
            double pct = up.TotalTicks > 0 ? Math.Clamp((1.0 - (up.TicksRemaining / (double)up.TotalTicks)) * 100.0, 5.0, 98.0) : 25.0;
            nextProjects.Add(new(
                up.ProjectId, up.DisplayName, up.TargetScope,
                held ? "Awaiting Safety Gate" : "Construction / Commissioning", pct, $"${up.CapexUsd:N0}",
                held, held ? "GATE HOLD" : "ADVANCING",
                held ? up.GateBlockedReason! : $"~{Math.Max(1, up.TicksRemaining / 60.0):F1} hr remaining",
                held ? AmberBrush : TealBrush,
                held ? AmberBadgeBgBrush : TealBadgeBgBrush,
                held ? AmberBrush : SkyBrush));
        }

        foreach (var wo in (work.WorkOrders ?? Array.Empty<WorkOrderRecord>()))
        {
            if (!string.Equals(wo.TemplateId, "ec-turbine-oem-retrofit", StringComparison.OrdinalIgnoreCase)) continue;
            if (wo.IsMasterWorkOrder) continue;
            if (wo.Status is WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED) continue;

            bool held = wo.Status is WorkOrderStatus.WAITING_OFFLINE_WINDOW or WorkOrderStatus.WAITING_WEATHER_GATE or WorkOrderStatus.EMERGENCY_HOLD;
            nextProjects.Add(new(
                wo.WorkOrderId, wo.DisplayTitle ?? $"OEM Retrofit ({wo.MajorComponentName})", wo.TargetEntityId,
                wo.Status.ToString(), held ? 15.0 : 55.0, $"${wo.EstimatedCostUsd:N0}",
                held, held ? "GATE HOLD" : "ADVANCING",
                held ? (wo.GateBlockedReason ?? "Awaiting Turbine Park + LOTO") : $"~{wo.RemainingWorkTicks} min remaining",
                held ? AmberBrush : TealBrush,
                held ? AmberBadgeBgBrush : TealBadgeBgBrush,
                held ? AmberBrush : SkyBrush));
        }

        // Immediate t = 0 ms QUEUED placeholders for construction orders awaiting the next simulation tick.
        string queuedEta = _session.IsPaused
            ? "Job queued (paused)"
            : "Job queued";
        var pendingEntries = _session.ActionButtons.GetActiveEntries();
        for (int pi = 0; pi < pendingEntries.Count; pi++)
        {
            var entry = pendingEntries[pi];
            if (!IsPendingConstructionState(entry.State)) continue;

            switch (entry.CommandType)
            {
                case CommandType.ORDER_PLANT_UPGRADE:
                {
                    var matchItem = UpgradeCatalog.All.FirstOrDefault(i =>
                        string.Equals(ResolveUpgradeMutexKey(i), entry.MutexGroupKey, StringComparison.OrdinalIgnoreCase));
                    if (matchItem is null) break;
                    if (work.SafeActivePlantUpgrades.Any(u => string.Equals(u.UpgradeId, matchItem.Id, StringComparison.OrdinalIgnoreCase))) break;
                    nextProjects.Add(new(
                        "QUEUED", matchItem.GetDisplayName(snap.WeatherSite.SiteAccessMode), matchItem.Scope,
                        "Job queued", 2.0, $"${ResolveDynamicCapex(matchItem, snap, _bundle):N0}",
                        false, "QUEUED", queuedEta,
                        AmberBrush, AmberBadgeBgBrush, AmberBrush));
                    break;
                }
                case CommandType.ORDER_SUBSTATION_UPGRADE:
                {
                    if (work.ActiveSubstationUpgrade is not null) break;
                    int nextTier = Math.Min(ExpansionPricingPolicy.MaxSubstationTier, snap.PlantBessGrid.SubstationTier + 1);
                    double capex = ExpansionPricingPolicy.ComputeSubstationUpgradeCapexUsd(nextTier, _bundle.Map);
                    nextProjects.Add(new(
                        "QUEUED", $"Build Tier {nextTier} Substation (SUB-001)", "SUB-001",
                        "Job queued", 2.0, $"${capex:N0}",
                        false, "QUEUED", queuedEta,
                        AmberBrush, AmberBadgeBgBrush, AmberBrush));
                    break;
                }
                case CommandType.ORDER_NEW_BESS_RACK:
                case CommandType.EXPAND_BESS_BLOCK:
                {
                    if (work.ActiveBessConstructionProject is not null) break;
                    var bessItem = UpgradeCatalog.Find("BESS-RACK-NEXT");
                    double capex = bessItem is not null ? ResolveDynamicCapex(bessItem, snap, _bundle) : 0.0;
                    nextProjects.Add(new(
                        "QUEUED", "Commission Next BESS Rack Bay", "BES-001",
                        "Job queued", 2.0, $"${capex:N0}",
                        false, "QUEUED", queuedEta,
                        AmberBrush, AmberBadgeBgBrush, AmberBrush));
                    break;
                }
                case CommandType.ORDER_NEW_TURBINE:
                case CommandType.ORDER_TURBINE_REPOWER:
                {
                    if (work.ActiveConstructionProject is not null) break;
                    string label = entry.CommandType == CommandType.ORDER_TURBINE_REPOWER
                        ? $"Repower {entry.TargetEntityId ?? "Turbine"}"
                        : "Build New Wind Turbine Pad";
                    nextProjects.Add(new(
                        "QUEUED", label, entry.TargetEntityId ?? "SITE",
                        "Job queued", 2.0, "Pending",
                        false, "QUEUED", queuedEta,
                        AmberBrush, AmberBadgeBgBrush, AmberBrush));
                    break;
                }
                case CommandType.ORDER_TURBINE_RETROFIT:
                {
                    string target = entry.TargetEntityId ?? "TUR";
                    var matchRtr = UpgradeCatalog.All.FirstOrDefault(i =>
                        i.ScopeKind == UpgradeScopeKind.TURBINE_RETROFIT
                        && string.Equals(ResolveRetrofitActionTag(i.Id), entry.ActionBtnTag, StringComparison.OrdinalIgnoreCase));
                    string rtrName = matchRtr?.GetDisplayName(snap.WeatherSite.SiteAccessMode) ?? "Turbine Retrofit";
                    double capex = matchRtr?.CapexUsd ?? 0.0;
                    nextProjects.Add(new(
                        "QUEUED", rtrName, target,
                        "Job queued", 2.0, capex > 0.0 ? $"${capex:N0}" : "Pending",
                        false, "QUEUED", queuedEta,
                        AmberBrush, AmberBadgeBgBrush, AmberBrush));
                    break;
                }
            }
        }

        ObservableCollectionSync.SyncInPlace(ActiveProjectRows, nextProjects);
    }

    private static bool IsPendingConstructionState(ActionButtonLifecycleState state) =>
        state is ActionButtonLifecycleState.QUEUED_PAUSED or ActionButtonLifecycleState.EXECUTING;

    private static string ResolveUpgradeMutexKey(UpgradeCatalogItem item) =>
        ActionButtonCatalog.Resolve(
            CommandType.ORDER_PLANT_UPGRADE,
            item.Scope,
            new Dictionary<string, string> { ["upgradeId"] = item.Id }).MutexGroupKey;

    private static string ResolveRetrofitActionTag(string retrofitId) =>
        ActionButtonCatalog.Resolve(
            CommandType.ORDER_TURBINE_RETROFIT,
            "TUR-001",
            new Dictionary<string, string> { ["retrofitId"] = retrofitId }).ActionBtnTag;

    public static bool HasPendingUpgrade(IReadOnlyList<TrackedActionButtonEntry>? pendingActions, UpgradeCatalogItem item)
    {
        if (pendingActions is null || pendingActions.Count == 0) return false;
        string expectedMutex = ResolveUpgradeMutexKey(item);
        for (int i = 0; i < pendingActions.Count; i++)
        {
            var p = pendingActions[i];
            if (p.CommandType == CommandType.ORDER_PLANT_UPGRADE
                && IsPendingConstructionState(p.State)
                && string.Equals(p.MutexGroupKey, expectedMutex, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    public static bool HasPendingSubstation(IReadOnlyList<TrackedActionButtonEntry>? pendingActions) =>
        pendingActions is not null && pendingActions.Any(static p =>
            p.CommandType == CommandType.ORDER_SUBSTATION_UPGRADE && IsPendingConstructionState(p.State));

    public static bool HasPendingBess(IReadOnlyList<TrackedActionButtonEntry>? pendingActions) =>
        pendingActions is not null && pendingActions.Any(static p =>
            p.CommandType is CommandType.ORDER_NEW_BESS_RACK or CommandType.EXPAND_BESS_BLOCK && IsPendingConstructionState(p.State));

    public static bool HasPendingTurbineBuild(IReadOnlyList<TrackedActionButtonEntry>? pendingActions) =>
        pendingActions is not null && pendingActions.Any(static p =>
            p.CommandType is CommandType.ORDER_NEW_TURBINE or CommandType.ORDER_TURBINE_REPOWER && IsPendingConstructionState(p.State));

    public static bool HasPendingCrewHire(IReadOnlyList<TrackedActionButtonEntry>? pendingActions) =>
        pendingActions is not null && pendingActions.Any(static p =>
            p.CommandType == CommandType.HIRE_PLANT_CREW && IsPendingConstructionState(p.State));

    public static bool HasPendingRetrofit(IReadOnlyList<TrackedActionButtonEntry>? pendingActions, string retrofitId)
    {
        if (pendingActions is null || pendingActions.Count == 0) return false;
        string expectedTag = ResolveRetrofitActionTag(retrofitId);
        return pendingActions.Any(p =>
            p.CommandType == CommandType.ORDER_TURBINE_RETROFIT
            && IsPendingConstructionState(p.State)
            && string.Equals(p.ActionBtnTag, expectedTag, StringComparison.OrdinalIgnoreCase));
    }

    public static bool HasPendingRetrofitForUnit(IReadOnlyList<TrackedActionButtonEntry>? pendingActions, string turbineId, string retrofitId)
    {
        if (pendingActions is null || pendingActions.Count == 0) return false;
        string expectedTag = ResolveRetrofitActionTag(retrofitId);
        return pendingActions.Any(p =>
            p.CommandType == CommandType.ORDER_TURBINE_RETROFIT
            && IsPendingConstructionState(p.State)
            && string.Equals(p.ActionBtnTag, expectedTag, StringComparison.OrdinalIgnoreCase)
            && string.Equals(p.TargetEntityId, turbineId, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsTurbineEligibleForRetrofit(
        TurbineUnitState turbine,
        UpgradeCatalogItem item,
        ScadaSnapshot snap,
        LoadedMapBundle bundle,
        IReadOnlyList<TrackedActionButtonEntry>? pendingActions = null)
    {
        if (turbine.HasRetrofit(item.Id)) return false;
        bundle.TurbineModels.TryGetValue(turbine.ModelId, out var model);
        if (UpgradeCatalog.IsFactoryEquippedOnUnit(turbine, model, item)) return false;
        if (UpgradeCatalog.IsRetrofitNotApplicableToUnit(turbine, item, snap.WeatherSite.SiteAccessMode)) return false;
        if (HasPendingRetrofitForUnit(pendingActions, turbine.TurbineId, item.Id)) return false;
        var orders = snap.WorkEmergency.WorkOrders ?? Array.Empty<WorkOrderRecord>();
        bool busy = orders.Any(w =>
            string.Equals(w.TargetEntityId, turbine.TurbineId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(w.TemplateId, "ec-turbine-oem-retrofit", StringComparison.OrdinalIgnoreCase)
            && !w.IsMasterWorkOrder
            && w.Status is not WorkOrderStatus.COMPLETED and not WorkOrderStatus.CANCELLED and not WorkOrderStatus.ABORTED_FAILED);
        return !busy;
    }

    public static double ResolveDynamicCapex(UpgradeCatalogItem item, ScadaSnapshot snap, LoadedMapBundle bundle)
    {
        var map = bundle.Map;
        var plant = snap.PlantBessGrid;
        if (string.Equals(item.Id, "SUB-TIER-UPG", StringComparison.OrdinalIgnoreCase))
        {
            return plant.SubstationTier >= ExpansionPricingPolicy.MaxSubstationTier
                ? 0.0
                : ExpansionPricingPolicy.ComputeSubstationUpgradeCapexUsd(plant.SubstationTier + 1, map);
        }
        if (string.Equals(item.Id, "BESS-RACK-NEXT", StringComparison.OrdinalIgnoreCase))
        {
            var specs = map.SafeBessExpansionSlots.OrderBy(static s => s.SlotIndex).ToList();
            int built = plant.SafeSubstationTelemetry.SafeRacks.Count;
            if (built >= specs.Count) return 0.0;
            if (bundle.SafeBessModels.Count > 0)
            {
                var minElig = bundle.SafeBessModels.Values
                    .Where(b => b.RequiredSubstationTier <= Math.Max(1, plant.SubstationTier))
                    .Select(b => ExpansionPricingPolicy.ComputeBessModelCapexUsd(b, map))
                    .DefaultIfEmpty(ExpansionPricingPolicy.ComputeBessRackCapexUsd(specs[built], map))
                    .Min();
                return minElig;
            }
            return ExpansionPricingPolicy.ComputeBessRackCapexUsd(specs[built], map);
        }
        if (string.Equals(item.Id, "TURB-NEW-PAD", StringComparison.OrdinalIgnoreCase))
        {
            var first = map.AvailableTurbineModels
                .Select(id => bundle.TurbineModels.TryGetValue(id, out var m) ? m : null)
                .FirstOrDefault(static m => m is not null);
            return first is not null ? ExpansionPricingPolicy.ComputeTurbineCapexUsd(first, map) : item.CapexUsd;
        }
        return item.CapexUsd;
    }

    public static CatalogReadinessStatus EvaluateItemStatus(
        UpgradeCatalogItem item,
        ScadaSnapshot snap,
        LoadedMapBundle bundle,
        IReadOnlyList<TrackedActionButtonEntry>? pendingActions = null)
    {
        var plant = snap.PlantBessGrid;
        var work = snap.WorkEmergency;
        var turbines = snap.TurbineFleet.Turbines;
        var map = bundle.Map;
        var access = snap.WeatherSite.SiteAccessMode;
        int tier = plant.SubstationTier;

        if (!item.IsApplicableToMap(access))
        {
            return new("MAP_NA", "Onshore Only", LotoBadgeFgBrush, LotoBadgeBgBrush, LotoBadgeBorderBrush, false, "Not applicable to offshore sites.");
        }

        if (string.Equals(item.Id, "SUB-TIER-UPG", StringComparison.OrdinalIgnoreCase))
        {
            if (tier >= ExpansionPricingPolicy.MaxSubstationTier)
                return new("INSTALLED", "Tier 4 (MAX)", TealBrush, TealBadgeBgBrush, TealBrush, false, "Substation is already at maximum Tier 4.");
            if (work.ActiveSubstationUpgrade is not null)
                return new("ACTIVE", "In Progress", AmberBrush, AmberBadgeBgBrush, AmberBrush, false, "Substation construction already in progress.");
            if (HasPendingSubstation(pendingActions))
                return new("QUEUED", "Queued", AmberBrush, AmberBadgeBgBrush, AmberBrush, false, "Substation construction job queued.");
            double cost = ExpansionPricingPolicy.ComputeSubstationUpgradeCapexUsd(tier + 1, map);
            if (plant.CashBalanceUsd < cost)
                return new("LOW_CASH", $"Need ${cost:N0}", AmberBrush, AmberBadgeBgBrush, AmberBrush, false, "Insufficient capital.");
            return new("READY", tier == 0 ? "Build Tier 1" : $"Ready -> T{tier + 1}", SkyBrush, SkyBadgeBgBrush, SkyBrush, true, string.Empty);
        }

        if (string.Equals(item.Id, "BESS-RACK-REPOWER", StringComparison.OrdinalIgnoreCase))
        {
            var racks = plant.SafeSubstationTelemetry.SafeRacks;
            if (racks.Count == 0)
                return new("LOCKED", "No BESS Racks", AmberBrush, AmberBadgeBgBrush, AmberBrush, false, "Commission a BESS rack bay before repowering.");
            if (tier == 0)
                return new("LOCKED", "Requires T1", AmberBrush, AmberBadgeBgBrush, AmberBrush, false, "Commission Substation Tier 1 first.");
            if (work.ActiveBessConstructionProject is not null)
                return new("ACTIVE", "In Progress", AmberBrush, AmberBadgeBgBrush, AmberBrush, false, "1 BESS rack project runs at a time.");
            if (HasPendingBess(pendingActions))
                return new("QUEUED", "Queued", AmberBrush, AmberBadgeBgBrush, AmberBrush, false, "BESS rack construction job queued.");
            return new("READY", $"Repower ({racks.Count} bays)", SkyBrush, SkyBadgeBgBrush, SkyBrush, true, string.Empty);
        }

        if (string.Equals(item.Id, "BESS-RACK-NEXT", StringComparison.OrdinalIgnoreCase))
        {
            var specs = map.SafeBessExpansionSlots.OrderBy(static s => s.SlotIndex).ToList();
            int built = plant.SafeSubstationTelemetry.SafeRacks.Count;
            if (built >= specs.Count)
                return new("INSTALLED", "All Bays Built", TealBrush, TealBadgeBgBrush, TealBrush, false, "All engineered BESS rack bays are built.");
            var next = specs[built];
            double nextCapex = ExpansionPricingPolicy.ComputeBessRackCapexUsd(next, map);
            if (bundle.SafeBessModels.Count > 0)
            {
                var eligiblePrices = bundle.SafeBessModels.Values
                    .Where(b => b.RequiredSubstationTier <= tier)
                    .Select(b => ExpansionPricingPolicy.ComputeBessModelCapexUsd(b, map))
                    .ToList();
                if (eligiblePrices.Count > 0)
                {
                    nextCapex = eligiblePrices.Min();
                }
            }
            if (tier == 0 || tier < next.RequiredSubstationTier)
                return new("LOCKED", $"Requires T{next.RequiredSubstationTier}", AmberBrush, AmberBadgeBgBrush, AmberBrush, false, "Upgrade Substation Tier first.");
            if (work.ActiveBessConstructionProject is not null)
                return new("ACTIVE", "In Progress", AmberBrush, AmberBadgeBgBrush, AmberBrush, false, "1 BESS rack project runs at a time.");
            if (HasPendingBess(pendingActions))
                return new("QUEUED", "Queued", AmberBrush, AmberBadgeBgBrush, AmberBrush, false, "BESS rack construction job queued.");
            if (plant.CashBalanceUsd < nextCapex)
                return new("LOW_CASH", "Low Funds", AmberBrush, AmberBadgeBgBrush, AmberBrush, false, "Insufficient capital.");
            return new("READY", $"Ready ({next.RackId})", SkyBrush, SkyBadgeBgBrush, SkyBrush, true, string.Empty);
        }

        if (string.Equals(item.Id, "TURB-NEW-PAD", StringComparison.OrdinalIgnoreCase))
        {
            var existingIds = turbines.Select(static t => t.TurbineId).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var nextPad = map.ExpansionPads.OrderBy(static p => p.PadIndex).FirstOrDefault(p => !existingIds.Contains(p.TurbineId));
            if (nextPad is null || turbines.Count >= map.MaxPads)
                return new("INSTALLED", "All Pads Built", TealBrush, TealBadgeBgBrush, TealBrush, false, "All engineered pads are built.");
            int maxForTier = ExpansionPricingPolicy.GetMaxTurbinesForTier(tier, map.MaxPads, map.StartingTurbineCount);
            if (tier == 0 || turbines.Count >= maxForTier)
                return new("LOCKED", $"Requires T{Math.Max(1, tier + 1)}", AmberBrush, AmberBadgeBgBrush, AmberBrush, false, "Upgrade Substation Tier first.");
            if (work.ActiveConstructionProject is not null)
                return new("ACTIVE", "Pad Slot Busy", AmberBrush, AmberBadgeBgBrush, AmberBrush, false, "1 turbine build/repower runs at a time.");
            if (HasPendingTurbineBuild(pendingActions))
                return new("QUEUED", "Queued", AmberBrush, AmberBadgeBgBrush, AmberBrush, false, "Turbine construction job queued.");
            return new("READY", $"Ready (Pad #{nextPad.PadIndex})", SkyBrush, SkyBadgeBgBrush, SkyBrush, true, string.Empty);
        }

        if (string.Equals(item.Id, "TURB-REPOWER", StringComparison.OrdinalIgnoreCase))
        {
            if (turbines.Count == 0)
                return new("LOCKED", "No Turbines", LotoBadgeFgBrush, LotoBadgeBgBrush, LotoBadgeBorderBrush, false, "Commission at least one turbine first.");
            if (work.ActiveConstructionProject is not null)
                return new("ACTIVE", "Build Slot Busy", AmberBrush, AmberBadgeBgBrush, AmberBrush, false, "1 turbine build/repower runs at a time.");
            if (HasPendingTurbineBuild(pendingActions))
                return new("QUEUED", "Queued", AmberBrush, AmberBadgeBgBrush, AmberBrush, false, "Turbine construction job queued.");
            return new("READY", $"{turbines.Count} Eligible", SkyBrush, SkyBadgeBgBrush, SkyBrush, true, string.Empty);
        }

        if (string.Equals(item.Id, "WORK-HIRE-CREW", StringComparison.OrdinalIgnoreCase))
        {
            if (tier < 1)
                return new("LOCKED", "Requires T1", AmberBrush, AmberBadgeBgBrush, AmberBrush, false, "Build Tier 1 Substation first.");
            int maxCrews = ExpansionPricingPolicy.GetMaxHireablePlantCrewsForTier(tier, map.MaxPads);
            int activeCrews = (work.CrewRoster ?? Array.Empty<CrewUnitState>())
                .Count(static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE && !c.IsRemoteMutualAid);
            int openPostings = work.SafeOpenPositionPostings.Count;
            int occupied = activeCrews + openPostings;
            if (occupied >= maxCrews)
                return new("INSTALLED", $"Cap ({occupied}/{maxCrews})", TealBrush, TealBadgeBgBrush, TealBrush, false, "Tier crew cap reached.");
            double minEscrow = CrewExperiencePolicy.ComputeScaledOnboardingUsd(CrewExperienceTier.WIND_TECH_1, map.EconomyProfile.CrewHiringCostMultiplier);
            if (plant.CashBalanceUsd < minEscrow)
                return new("LOW_CASH", "Low Funds", AmberBrush, AmberBadgeBgBrush, AmberBrush, false, $"Requires ${minEscrow:N0} minimum escrow.");
            string label = openPostings > 0 ? $"Slots {occupied}/{maxCrews} (+{openPostings})" : $"Slots {activeCrews}/{maxCrews}";
            return new("READY", label, SkyBrush, SkyBadgeBgBrush, SkyBrush, true, string.Empty);
        }

        if (item.ScopeKind == UpgradeScopeKind.TURBINE_RETROFIT)
        {
            if (turbines.Count == 0)
                return new("LOCKED", "No Turbines", LotoBadgeFgBrush, LotoBadgeBgBrush, LotoBadgeBorderBrush, false, "Commission a turbine first.");
            if (tier < item.MinSubstationTier)
                return new("LOCKED", $"Requires T{item.MinSubstationTier}", AmberBrush, AmberBadgeBgBrush, AmberBrush, false, $"Requires Substation Tier {item.MinSubstationTier}.");
            int elig = turbines.Count(t => IsTurbineEligibleForRetrofit(t, item, snap, bundle, pendingActions));
            int cov = turbines.Count(t =>
            {
                bundle.TurbineModels.TryGetValue(t.ModelId, out var m);
                return t.HasRetrofit(item.Id) || UpgradeCatalog.IsFactoryEquippedOnUnit(t, m, item);
            });
            if (elig == 0)
            {
                if (HasPendingRetrofit(pendingActions, item.Id))
                    return new("QUEUED", "Queued", AmberBrush, AmberBadgeBgBrush, AmberBrush, false, "Retrofit job queued.");
                return cov > 0
                    ? new("INSTALLED", $"Covered ({cov}/{turbines.Count})", TealBrush, TealBadgeBgBrush, TealBrush, false, "All eligible idle turbines are already equipped.")
                    : new("LOCKED", "OEM / Busy", LotoBadgeFgBrush, LotoBadgeBgBrush, LotoBadgeBorderBrush, false, "No eligible idle units available.");
            }
            return new("READY", $"{cov}/{turbines.Count} ({elig} Open)", SkyBrush, SkyBadgeBgBrush, SkyBrush, true, string.Empty);
        }

        if (plant.HasPlantUpgrade(item.Id)
            || (string.Equals(item.Id, "BUILD_UPS_001", StringComparison.OrdinalIgnoreCase) && plant.IsUpsBuilt)
            || (string.Equals(item.Id, "BUILD_ATS_001", StringComparison.OrdinalIgnoreCase) && plant.IsAtsBuilt)
            || (string.Equals(item.Id, "BUILD_GEN_001", StringComparison.OrdinalIgnoreCase) && plant.IsDieselBuilt))
            return new("INSTALLED", "Installed", TealBrush, TealBadgeBgBrush, TealBrush, false, "Already installed and active.");
        if (work.SafeActivePlantUpgrades.Any(p => string.Equals(p.UpgradeId, item.Id, StringComparison.OrdinalIgnoreCase)))
            return new("ACTIVE", "In Progress", AmberBrush, AmberBadgeBgBrush, AmberBrush, false, "Construction currently in progress.");
        if (HasPendingUpgrade(pendingActions, item))
            return new("QUEUED", "Queued", AmberBrush, AmberBadgeBgBrush, AmberBrush, false, "Job queued.");
        if (tier < item.MinSubstationTier)
            return new("LOCKED", $"Requires T{item.MinSubstationTier}", AmberBrush, AmberBadgeBgBrush, AmberBrush, false, $"Requires Substation Tier {item.MinSubstationTier}.");
        if (item.RequiresBess && plant.SafeSubstationTelemetry.SafeRacks.Count < 1)
            return new("LOCKED", "Requires BESS", AmberBrush, AmberBadgeBgBrush, AmberBrush, false, "Commission at least 1 BESS rack bay first.");
        if (item.RequiresUps && !plant.IsUpsBuilt)
            return new("LOCKED", "Requires UPS", AmberBrush, AmberBadgeBgBrush, AmberBrush, false, "Commission Station Emergency UPS (UPS-001) first.");
        if (item.RequiresAts && !plant.IsAtsBuilt)
            return new("LOCKED", "Requires ATS", AmberBrush, AmberBadgeBgBrush, AmberBrush, false, "Commission Automatic Transfer Switch (ATS-001) first.");
        if (item.RequiresDiesel && !plant.IsDieselBuilt)
            return new("LOCKED", "Requires GEN-001", AmberBrush, AmberBadgeBgBrush, AmberBrush, false, "Commission Backup Diesel Generator (GEN-001) first.");
        if (plant.CashBalanceUsd < item.CapexUsd)
            return new("LOW_CASH", "Low Funds", AmberBrush, AmberBadgeBgBrush, AmberBrush, false, "Insufficient capital.");
        return new("READY", "Available", SkyBrush, SkyBadgeBgBrush, SkyBrush, true, string.Empty);
    }
}
