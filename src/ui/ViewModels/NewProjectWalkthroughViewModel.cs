using System.Collections.ObjectModel;
using System.Globalization;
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

public sealed class CatalogRowViewModel
{
    public required UpgradeCatalogItem Item { get; init; }
    public required string Code { get; init; }
    public required string DisplayName { get; init; }
    public required string Scope { get; init; }
    public required string CapexDisplay { get; init; }
    public required string DurationLabel { get; init; }
    public required string StatusLabel { get; init; }
    public required Brush StatusFg { get; init; }
    public required Brush StatusBg { get; init; }
    public required Brush StatusBorder { get; init; }
    public required bool CanOrder { get; init; }
    public required string Reason { get; init; }
}

public sealed class WalkthroughModelOptionViewModel : ObservableBase
{
    private bool _isSelected;
    public TurbineModelPreset? Model { get; init; }
    public BessModelPreset? BessModel { get; init; }
    public required double GrossCapexUsd { get; init; }
    public required double NetCapexUsd { get; init; }
    public required bool IsLocked { get; init; }
    public bool IsSelectable => !IsLocked;
    public required string BadgeText { get; init; }
    public required IReadOnlyList<string> CapabilityBadges { get; init; }
    public string OptionId => BessModel?.ModelId ?? Model?.ModelId ?? string.Empty;
    public string DisplayName => BessModel?.DisplayName ?? Model?.DisplayName ?? string.Empty;
    public string SpecsLine => BessModel is not null
        ? $"{BessModel.NominalCapacityMwh:F0} MWh / {BessModel.NominalPowerMw:F2} MW • ${BessModel.CapexPerMwhUsd:N0}/MWh • {BessModel.RoundTripEfficiencyRatio * 100.0:F0}% RTE • {BessModel.CycleWearMultiplier:F2}x wear"
        : (Model is not null ? $"Rotor {Model.RotorDiameterM:F0}m / Hub {Model.HubHeightM:F0}m • {Model.Archetype}" : string.Empty);
    public string PriceDisplay => NetCapexUsd < GrossCapexUsd - 0.5
        ? $"Net ${NetCapexUsd:N0} (Gross ${GrossCapexUsd:N0})"
        : $"${GrossCapexUsd:N0}";
    public string? DisabledReason { get; init; }
    public bool IsSelected { get => _isSelected; set => SetProperty(ref _isSelected, value); }
}

public sealed class WalkthroughUnitChoiceViewModel : ObservableBase
{
    private bool _isSelected;
    public required string TurbineId { get; init; }
    public required string ModelName { get; init; }
    public required string Subline { get; init; }
    public required string TagText { get; init; }
    public required Brush TagFg { get; init; }
    public required Brush TagBg { get; init; }
    public required bool IsEligible { get; init; }
    public double SalvageCreditUsd { get; init; }
    public bool IsSelected { get => _isSelected; set => SetProperty(ref _isSelected, value); }
}

/// <summary>
/// ViewModel for the locked 1060x720 3-step New Project Walkthrough (BL-100).
/// Step 1: Compact B split table + inspector (all rows inspectable, Next Step disabled when unavailable).
/// Step 2: Target & Configuration (Model, Repower unit + salvage, Multi-unit Retrofit batch, or Plant/HQ spec).
/// Step 3: Verbatim WorkTicketView via NewProjectTicketContext (Planned Window) + Purple PROCEED.
/// </summary>
public sealed class NewProjectWalkthroughViewModel : ObservableBase
{
    private static Brush TealBrush => ScadaThemeManager.CurrentPalette.AccentNominal;
    private static Brush SkyBrush => ScadaThemeManager.CurrentPalette.AccentInfo;
    private static Brush AmberBrush => ScadaThemeManager.CurrentPalette.AccentWarn;
    private static Brush MutedBrush => ScadaThemeManager.CurrentPalette.TextMuted;
    private static Brush TealBg => ScadaThemeManager.CurrentPalette.AccentNomBg;
    private static Brush SkyBg => ScadaThemeManager.CurrentPalette.AccentInfoBg;
    private static Brush AmberBg => ScadaThemeManager.CurrentPalette.AccentWarnBg;
    private static Brush LotoFg => ScadaThemeManager.CurrentPalette.AccentLoto;
    private static Brush LotoBg => ScadaThemeManager.CurrentPalette.AccentLotoBg;

    private readonly ISimulationSessionHost _session;
    private readonly LoadedMapBundle _bundle;
    private ScadaSnapshot _snap => _session.CurrentSnapshot;

    private int _step = 1;
    private string _categoryFilter = "ALL";
    private string _searchText = string.Empty;
    private bool _buildReadyOnly = true;
    private bool _rebuildingRows;
    private CatalogRowViewModel? _selectedRow;
    private string? _selectedModelId;
    private string? _selectedRepowerUnitId;
    private string _footerStatusText = string.Empty;
    private Brush _footerStatusBrush = MutedBrush;
    private bool _canAdvance;
    private string _submitResultMessage = string.Empty;

    public NewProjectWalkthroughViewModel(
        ISimulationSessionHost session,
        LoadedMapBundle? bundleOverride = null,
        string? initialUpgradeId = null,
        string? preselectedUnitId = null,
        bool selectAllEligibleForRetrofit = false)
    {
        _session = session;
        _bundle = bundleOverride ?? MapCatalogAdapter.LoadMapBundle(session.MapId);

        TicketContext = new NewProjectTicketContext();
        BuildCategoryChips();
        RebuildStep1Rows();

        SelectCategoryCommand = new RelayCommand(p =>
        {
            if (p is string key)
            {
                _categoryFilter = key;
                BuildCategoryChips();
                RebuildStep1Rows();
            }
        });
        ClearSearchCommand = new RelayCommand(_ => SearchText = string.Empty);
        BackCommand = new RelayCommand(_ => { if (Step > 1) Step--; });
        NextCommand = new RelayCommand(_ => { if (CanAdvance && Step < 3) Step++; });
        JumpStepCommand = new RelayCommand(p =>
        {
            if (p is string raw && int.TryParse(raw, out int target))
            {
                if (target == 1 || (target > 1 && SelectedRow is not null && SelectedRow.CanOrder))
                {
                    Step = Math.Clamp(target, 1, 3);
                }
            }
        });
        SelectAllEligibleCommand = new RelayCommand(_ =>
        {
            foreach (var u in RetrofitUnits)
            {
                if (u.IsEligible) u.IsSelected = true;
            }
            EvaluateStepAndRefreshTicket();
        });
        ClearEligibleCommand = new RelayCommand(_ =>
        {
            foreach (var u in RetrofitUnits) u.IsSelected = false;
            EvaluateStepAndRefreshTicket();
        });
        ToggleRetrofitUnitCommand = new RelayCommand(p =>
        {
            if (p is WalkthroughUnitChoiceViewModel u && u.IsEligible)
            {
                u.IsSelected = !u.IsSelected;
                EvaluateStepAndRefreshTicket();
            }
        });
        SelectModelCommand = new RelayCommand(p =>
        {
            if (p is WalkthroughModelOptionViewModel m && !m.IsLocked)
            {
                _selectedModelId = m.OptionId;
                foreach (var opt in ModelChoices) opt.IsSelected = opt.OptionId == _selectedModelId;
                EvaluateStepAndRefreshTicket();
            }
        });
        SelectRepowerUnitCommand = new RelayCommand(p =>
        {
            if (p is WalkthroughUnitChoiceViewModel u)
            {
                _selectedRepowerUnitId = u.TurbineId;
                foreach (var opt in RepowerUnits) opt.IsSelected = opt.TurbineId == _selectedRepowerUnitId;
                RebuildStep2Options(preselectedUnitId: _selectedRepowerUnitId);
                EvaluateStepAndRefreshTicket();
            }
        });

        if (!string.IsNullOrWhiteSpace(initialUpgradeId))
        {
            var match = Step1Rows.FirstOrDefault(r => string.Equals(r.Item.Id, initialUpgradeId, StringComparison.OrdinalIgnoreCase));
            if (match is null && _buildReadyOnly)
            {
                // Deep-link targets an item that is currently installed/locked/unavailable: uncheck Build Ready so it remains inspectable.
                _buildReadyOnly = false;
                OnPropertyChanged(nameof(BuildReadyOnly));
                RebuildStep1Rows();
                match = Step1Rows.FirstOrDefault(r => string.Equals(r.Item.Id, initialUpgradeId, StringComparison.OrdinalIgnoreCase));
            }
            if (match is not null)
            {
                _selectedRow = match;
                OnPropertyChanged(nameof(SelectedRow));
                RebuildStep2Options(preselectedUnitId, selectAllEligibleForRetrofit);
                _step = match.CanOrder ? 2 : 1;
                NotifySelectedItemBindings();
            }
        }
        else
        {
            _selectedRow = Step1Rows.FirstOrDefault(static r => r.CanOrder) ?? Step1Rows.FirstOrDefault();
            OnPropertyChanged(nameof(SelectedRow));
            RebuildStep2Options();
            NotifySelectedItemBindings();
        }

        EvaluateStepAndRefreshTicket();
    }

    public NewProjectTicketContext TicketContext { get; }
    public ObservableCollection<SubGroupChipViewModel> CategoryChips { get; } = new();
    public ObservableCollection<CatalogRowViewModel> Step1Rows { get; } = new();
    public ObservableCollection<WalkthroughModelOptionViewModel> ModelChoices { get; } = new();
    public ObservableCollection<WalkthroughUnitChoiceViewModel> RepowerUnits { get; } = new();
    public ObservableCollection<WalkthroughUnitChoiceViewModel> RetrofitUnits { get; } = new();

    public RelayCommand SelectCategoryCommand { get; }
    public RelayCommand ClearSearchCommand { get; }
    public RelayCommand BackCommand { get; }
    public RelayCommand NextCommand { get; }
    public RelayCommand JumpStepCommand { get; }
    public RelayCommand SelectAllEligibleCommand { get; }
    public RelayCommand ClearEligibleCommand { get; }
    public RelayCommand ToggleRetrofitUnitCommand { get; }
    public RelayCommand SelectModelCommand { get; }
    public RelayCommand SelectRepowerUnitCommand { get; }

    public int Step
    {
        get => _step;
        set
        {
            if (SetProperty(ref _step, Math.Clamp(value, 1, 3)))
            {
                EvaluateStepAndRefreshTicket();
                NotifyStepBindings();
            }
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                RebuildStep1Rows();
            }
        }
    }

    public bool BuildReadyOnly
    {
        get => _buildReadyOnly;
        set
        {
            if (SetProperty(ref _buildReadyOnly, value))
            {
                RebuildStep1Rows();
            }
        }
    }

    public CatalogRowViewModel? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (_rebuildingRows) return;
            if (SetProperty(ref _selectedRow, value))
            {
                RebuildStep2Options();
                EvaluateStepAndRefreshTicket();
                NotifySelectedItemBindings();
            }
        }
    }

    public bool IsStep1 => Step == 1;
    public bool IsStep2 => Step == 2;
    public bool IsStep3 => Step == 3;
    public Visibility Step1Visibility => IsStep1 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility Step2Visibility => IsStep2 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility Step3Visibility => IsStep3 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility Step2NewPadVisibility => IsStep2 && SelectedRow?.Item.ScopeKind is UpgradeScopeKind.NEW_PAD or UpgradeScopeKind.BESS_RACK ? Visibility.Visible : Visibility.Collapsed;
    public Visibility Step2RepowerVisibility => IsStep2 && SelectedRow?.Item.ScopeKind is UpgradeScopeKind.REPOWER or UpgradeScopeKind.BESS_REPOWER or UpgradeScopeKind.BEARING_REPLACEMENT ? Visibility.Visible : Visibility.Collapsed;
    public Visibility Step2RetrofitVisibility => IsStep2 && SelectedRow?.Item.ScopeKind == UpgradeScopeKind.TURBINE_RETROFIT ? Visibility.Visible : Visibility.Collapsed;
    public Visibility Step2PlantSpecVisibility => IsStep2 && SelectedRow is not null
        && SelectedRow.Item.ScopeKind is not (UpgradeScopeKind.NEW_PAD or UpgradeScopeKind.BESS_RACK or UpgradeScopeKind.REPOWER or UpgradeScopeKind.BESS_REPOWER or UpgradeScopeKind.BEARING_REPLACEMENT or UpgradeScopeKind.TURBINE_RETROFIT)
        ? Visibility.Visible
        : Visibility.Collapsed;

    public bool CanGoBack => Step > 1;
    public Visibility NextButtonVisibility => Step < 3 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ProceedButtonVisibility => Step == 3 ? Visibility.Visible : Visibility.Collapsed;
    public bool CanAdvance { get => _canAdvance; private set => SetProperty(ref _canAdvance, value); }
    public string FooterStatusText { get => _footerStatusText; private set => SetProperty(ref _footerStatusText, value); }
    public Brush FooterStatusBrush { get => _footerStatusBrush; private set => SetProperty(ref _footerStatusBrush, value); }
    public string SubmitResultMessage { get => _submitResultMessage; private set => SetProperty(ref _submitResultMessage, value); }

    public string Step1Subtitle => SelectedRow?.DisplayName ?? "Select project";
    public string AvailableCashDisplay => $"Available Cash: ${_snap.PlantBessGrid.CashBalanceUsd:N0}";
    public string Step2NewPadHeader
    {
        get
        {
            if (SelectedRow?.Item.ScopeKind == UpgradeScopeKind.BESS_RACK)
            {
                var racks = _snap.PlantBessGrid.SafeSubstationTelemetry.SafeRacks;
                var nextSlot = _bundle.Map.SafeBessExpansionSlots.OrderBy(static s => s.SlotIndex)
                    .FirstOrDefault(s => !racks.Any(r => string.Equals(r.RackId, s.RackId, StringComparison.OrdinalIgnoreCase)));
                return nextSlot is not null
                    ? $"Select BESS Container Model for {nextSlot.RackId} (Bay #{nextSlot.SlotIndex})"
                    : "Select BESS Container Model";
            }
            var nextPad = ResolveNextPad();
            return nextPad is not null
                ? $"Select OEM Wind Turbine Model for {nextPad.TurbineId} (Pad #{nextPad.PadIndex} on {nextPad.FeederId})"
                : "Select OEM Wind Turbine Model";
        }
    }
    public string Step2RetrofitHeader => SelectedRow is not null ? $"Select Target Turbine(s) for {SelectedRow.DisplayName}" : "Select Target Turbine(s)";
    public string Step2RetrofitEligibleCountLabel => $"Select All Eligible ({RetrofitUnits.Count(static u => u.IsEligible)})";
    public string Step2RetrofitBatchCapexLabel => $"Batch CapEx ({RetrofitUnits.Count(static u => u.IsSelected)} Units)";
    public string Step2RetrofitBatchCapexValue => SelectedRow is not null
        ? $"${SelectedRow.Item.CapexUsd * RetrofitUnits.Count(static u => u.IsSelected):N0}"
        : "$0";

    public string SelectedItemCodeAndScope => SelectedRow is not null ? $"{SelectedRow.Code} • {SelectedRow.Scope}" : string.Empty;
    public string SelectedItemTitle => SelectedRow?.DisplayName ?? string.Empty;
    public string SelectedItemCapex => SelectedRow?.CapexDisplay ?? "$0";
    public string SelectedItemTeam => SelectedRow?.Item.Team ?? string.Empty;
    public string SelectedItemDuration => SelectedRow?.DurationLabel ?? string.Empty;
    public string SelectedItemTierLine => SelectedRow is not null ? $"Min Substation Tier: T{SelectedRow.Item.MinSubstationTier}" : string.Empty;
    public string SelectedItemEffect => SelectedRow?.Item.Effect ?? string.Empty;
    public IReadOnlyList<string> SelectedItemPerks => SelectedRow?.Item.Perks ?? Array.Empty<string>();
    public string SelectedItemLoto => SelectedRow is null
        ? string.Empty
        : (SelectedRow.Item.ScopeKind == UpgradeScopeKind.SUB_TIER && _snap.PlantBessGrid.SubstationTier <= 0
            ? "No LOTO required (Greenfield Tier 1 build; Tiers 2-4 require SUB-001 Electrical LOTO)"
            : SelectedRow.Item.LotoSummary);
    public string SelectedItemOtNote => SelectedRow?.Item.OtSensorNote ?? "No new Tier-4 OT sensors required";
    public string SelectedItemStatusLabel => SelectedRow?.StatusLabel ?? string.Empty;
    public Brush SelectedItemStatusFg => SelectedRow?.StatusFg ?? MutedBrush;
    public Brush SelectedItemStatusBg => SelectedRow?.StatusBg ?? LotoBg;

    private ExpansionPadPreset? ResolveNextPad()
    {
        var existingIds = _snap.TurbineFleet.Turbines.Select(static t => t.TurbineId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return _bundle.Map.ExpansionPads.OrderBy(static p => p.PadIndex).FirstOrDefault(p => !existingIds.Contains(p.TurbineId));
    }

    public void RefreshTheme()
    {
        BuildCategoryChips();
        RebuildStep1Rows();
        RebuildStep2Options(_selectedRepowerUnitId);
        NotifySelectedItemBindings();
        EvaluateStepAndRefreshTicket();
    }

    private void BuildCategoryChips()
    {
        CategoryChips.Clear();
        (string Key, string Label)[] cats =
        [
            ("ALL", "All"),
            ("INFRASTRUCTURE", "Infrastructure"),
            ("TURBINE_RETROFIT", "Turbine Retrofits"),
            ("BESS_SUB", "Sub & BESS"),
            ("WORKFORCE_BAY", "Workforce & Bay"),
            ("PLANT_ACCESS", "Plant & Access"),
            ("ADMIN_HQ", "Admin HQ")
        ];
        foreach (var (key, label) in cats)
        {
            CategoryChips.Add(new SubGroupChipViewModel(key, label, string.Equals(_categoryFilter, key, StringComparison.OrdinalIgnoreCase)));
        }
    }

    private void RebuildStep1Rows()
    {
        var access = _snap.WeatherSite.SiteAccessMode;
        string? prevId = _selectedRow?.Item.Id;
        _rebuildingRows = true;
        try
        {
            Step1Rows.Clear();

            foreach (var item in UpgradeCatalog.All)
            {
                if (!item.IsApplicableToMap(access)) continue;
                if (_categoryFilter != "ALL" && !string.Equals(item.Category.ToString(), _categoryFilter, StringComparison.OrdinalIgnoreCase)) continue;
                var pending = _session.ActionButtons.GetActiveEntries();
                var st = FarmExpansionViewModel.EvaluateItemStatus(item, _snap, _bundle, pending);
                if (_buildReadyOnly && !st.CanOrder) continue;

                string displayName = item.GetDisplayName(access);
                if (!string.IsNullOrWhiteSpace(_searchText))
                {
                    string q = _searchText.Trim();
                    if (!displayName.Contains(q, StringComparison.OrdinalIgnoreCase)
                        && !item.Code.Contains(q, StringComparison.OrdinalIgnoreCase)
                        && !item.Effect.Contains(q, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                }

                double capex = FarmExpansionViewModel.ResolveDynamicCapex(item, _snap, _bundle);
                string durationLabel = item.ScopeKind == UpgradeScopeKind.SUB_TIER
                    ? $"{ExpansionPricingPolicy.GetSubstationUpgradeDurationTicks(Math.Min(ExpansionPricingPolicy.MaxSubstationTier, _snap.PlantBessGrid.SubstationTier + 1)) / 60} hr"
                    : item.DurationLabel;
                Step1Rows.Add(new CatalogRowViewModel
                {
                    Item = item,
                    Code = item.Code,
                    DisplayName = displayName,
                    Scope = item.Scope,
                    CapexDisplay = capex > 0.0 ? $"${capex:N0}" : "MAX",
                    DurationLabel = durationLabel,
                    StatusLabel = st.Label,
                    StatusFg = st.BadgeFg,
                    StatusBg = st.BadgeBg,
                    StatusBorder = st.BadgeBorder,
                    CanOrder = st.CanOrder,
                    Reason = st.Reason
                });
            }

            CatalogRowViewModel? nextSelected = prevId is not null
                ? Step1Rows.FirstOrDefault(r => string.Equals(r.Item.Id, prevId, StringComparison.OrdinalIgnoreCase))
                : null;
            nextSelected ??= Step1Rows.FirstOrDefault(static r => r.CanOrder) ?? Step1Rows.FirstOrDefault();
            _selectedRow = nextSelected;
        }
        finally
        {
            _rebuildingRows = false;
        }

        OnPropertyChanged(nameof(SelectedRow));
        RebuildStep2Options();
        EvaluateStepAndRefreshTicket();
        NotifySelectedItemBindings();
    }

    private void RebuildStep2Options(string? preselectedUnitId = null, bool selectAllEligible = false)
    {
        ModelChoices.Clear();
        RepowerUnits.Clear();
        RetrofitUnits.Clear();
        if (SelectedRow is null) return;

        var item = SelectedRow.Item;
        var map = _bundle.Map;
        int tier = _snap.PlantBessGrid.SubstationTier;
        var turbines = _snap.TurbineFleet.Turbines;

        var mapModels = map.AvailableTurbineModels
            .Select(id => _bundle.TurbineModels.TryGetValue(id, out var m) ? m : null)
            .Where(static m => m is not null)
            .Select(static m => m!)
            .OrderBy(static m => m.RatedPowerMw)
            .ToList();

        if (item.ScopeKind == UpgradeScopeKind.NEW_PAD)
        {
            foreach (var mod in mapModels)
            {
                var (elig, _) = ExpansionPricingPolicy.CheckTurbineModelEligibility(mod, map, tier);
                double cap = ExpansionPricingPolicy.ComputeTurbineCapexUsd(mod, map);
                ModelChoices.Add(new WalkthroughModelOptionViewModel
                {
                    Model = mod,
                    GrossCapexUsd = cap,
                    NetCapexUsd = cap,
                    IsLocked = !elig,
                    BadgeText = elig ? $"{mod.RatedPowerMw:F1} MW" : $"Tier {mod.RequiredSubstationTier}",
                    CapabilityBadges = mod.EffectiveCapabilities.BuildCapabilityBadges()
                });
            }
            var defModel = ModelChoices.FirstOrDefault(static m => !m.IsLocked) ?? ModelChoices.FirstOrDefault();
            _selectedModelId = defModel?.OptionId;
            if (defModel is not null) defModel.IsSelected = true;
        }
        else if (item.ScopeKind == UpgradeScopeKind.BESS_RACK)
        {
            var existingRacks = _snap.PlantBessGrid.SafeSubstationTelemetry.SafeRacks;
            double curMwh = existingRacks.Sum(static r => r.NominalCapacityKwh) / 1000.0;
            double curMw = existingRacks.Sum(static r => r.NominalPowerMw);
            var bessModels = _bundle.SafeBessModels.Values
                .OrderBy(static b => b.RequiredSubstationTier)
                .ThenBy(static b => b.NominalCapacityKwh)
                .ToList();
            foreach (var bm in bessModels)
            {
                var (elig, reason) = ExpansionPricingPolicy.CheckBessModelEligibility(
                    bm, map, tier, curMwh + bm.NominalCapacityMwh, curMw + bm.NominalPowerMw);
                double gross = ExpansionPricingPolicy.ComputeBessModelCapexUsd(bm, map);
                ModelChoices.Add(new WalkthroughModelOptionViewModel
                {
                    BessModel = bm,
                    GrossCapexUsd = gross,
                    NetCapexUsd = gross,
                    IsLocked = !elig,
                    BadgeText = elig ? $"{bm.NominalCapacityMwh:F0} MWh (T{bm.RequiredSubstationTier})" : $"Tier {bm.RequiredSubstationTier}",
                    CapabilityBadges = [bm.FormatSizeClassLabel(), bm.CoolingType.Replace('_', ' ')],
                    DisabledReason = reason
                });
            }
            var defBess = ModelChoices.FirstOrDefault(static m => !m.IsLocked) ?? ModelChoices.FirstOrDefault();
            _selectedModelId = defBess?.OptionId;
            if (defBess is not null) defBess.IsSelected = true;
        }
        else if (item.ScopeKind == UpgradeScopeKind.BESS_REPOWER)
        {
            var existingRacks = _snap.PlantBessGrid.SafeSubstationTelemetry.SafeRacks.OrderBy(static r => r.SlotIndex).ToList();
            foreach (var r in existingRacks)
            {
                double salvage = ExpansionPricingPolicy.ComputeBessRackSalvageCreditUsd(r.InitialCapexUsd, r.CellHealthPct);
                _bundle.SafeBessModels.TryGetValue(r.ModelId, out var curBm);
                RepowerUnits.Add(new WalkthroughUnitChoiceViewModel
                {
                    TurbineId = r.RackId,
                    ModelName = curBm?.DisplayName ?? $"{r.NominalCapacityKwh / 1000.0:F0} MWh LFP",
                    Subline = $"{r.NominalCapacityKwh / 1000.0:F0} MWh • Salvage: ${salvage:N0}",
                    TagText = $"{r.CellHealthPct:F0}% SOH",
                    TagFg = TealBrush,
                    TagBg = TealBg,
                    IsEligible = true,
                    SalvageCreditUsd = salvage
                });
            }
            var selBay = (!string.IsNullOrWhiteSpace(preselectedUnitId)
                ? RepowerUnits.FirstOrDefault(u => string.Equals(u.TurbineId, preselectedUnitId, StringComparison.OrdinalIgnoreCase))
                : null) ?? RepowerUnits.FirstOrDefault();
            _selectedRepowerUnitId = selBay?.TurbineId;
            if (selBay is not null) selBay.IsSelected = true;

            var curRack = existingRacks.FirstOrDefault(r => string.Equals(r.RackId, _selectedRepowerUnitId, StringComparison.OrdinalIgnoreCase));
            double curMwh = existingRacks.Sum(static r => r.NominalCapacityKwh) / 1000.0;
            double curMw = existingRacks.Sum(static r => r.NominalPowerMw);
            double retiredMwh = curRack is not null ? curRack.NominalCapacityKwh / 1000.0 : 0.0;
            double retiredMw = curRack?.NominalPowerMw ?? 0.0;
            double retiredCapex = curRack?.InitialCapexUsd ?? 0.0;
            double retiredHealth = curRack?.CellHealthPct ?? 0.0;

            foreach (var bm in _bundle.SafeBessModels.Values.OrderBy(static b => b.RequiredSubstationTier).ThenBy(static b => b.NominalCapacityKwh))
            {
                var (elig, reason) = ExpansionPricingPolicy.CheckBessModelEligibility(
                    bm, map, tier, curMwh - retiredMwh + bm.NominalCapacityMwh, curMw - retiredMw + bm.NominalPowerMw);
                var (gross, salvage, net) = ExpansionPricingPolicy.ComputeBessRackRepowerPricing(bm, retiredCapex, retiredHealth, map);
                ModelChoices.Add(new WalkthroughModelOptionViewModel
                {
                    BessModel = bm,
                    GrossCapexUsd = gross,
                    NetCapexUsd = net,
                    IsLocked = !elig,
                    BadgeText = elig ? $"{bm.NominalCapacityMwh:F0} MWh (T{bm.RequiredSubstationTier})" : $"Tier {bm.RequiredSubstationTier}",
                    CapabilityBadges = [bm.FormatSizeClassLabel(), $"Salvage -${salvage:N0}"],
                    DisabledReason = reason
                });
            }
            var defRep = ModelChoices.FirstOrDefault(m => !m.IsLocked && !string.Equals(m.OptionId, curRack?.ModelId, StringComparison.OrdinalIgnoreCase))
                ?? ModelChoices.FirstOrDefault(static m => !m.IsLocked)
                ?? ModelChoices.FirstOrDefault();
            _selectedModelId = defRep?.OptionId;
            if (defRep is not null) defRep.IsSelected = true;
        }
        else if (item.ScopeKind == UpgradeScopeKind.BEARING_REPLACEMENT)
        {
            foreach (var t in turbines)
            {
                _bundle.TurbineModels.TryGetValue(t.ModelId, out var curModel);
                RepowerUnits.Add(new WalkthroughUnitChoiceViewModel
                {
                    TurbineId = t.TurbineId,
                    ModelName = curModel?.DisplayName ?? t.ModelId,
                    Subline = $"Project Cost: ${item.CapexUsd:N0} • Requires LOTO + Lift Window",
                    TagText = t.LotoLocked ? "LOTO OK" : "PARK + LOTO",
                    TagFg = TealBrush,
                    TagBg = TealBg,
                    IsEligible = true,
                    SalvageCreditUsd = 0.0
                });
            }
            var selUnit = (!string.IsNullOrWhiteSpace(preselectedUnitId)
                ? RepowerUnits.FirstOrDefault(u => string.Equals(u.TurbineId, preselectedUnitId, StringComparison.OrdinalIgnoreCase))
                : null) ?? RepowerUnits.FirstOrDefault();
            _selectedRepowerUnitId = selUnit?.TurbineId;
            if (selUnit is not null) selUnit.IsSelected = true;
        }
        else if (item.ScopeKind == UpgradeScopeKind.REPOWER)
        {
            foreach (var t in turbines)
            {
                _bundle.TurbineModels.TryGetValue(t.ModelId, out var curModel);
                double salvage = curModel is not null
                    ? ExpansionPricingPolicy.ComputeTurbineSalvageCreditUsd(curModel, map, t.OverallHealthPct)
                    : 400_000.0;
                RepowerUnits.Add(new WalkthroughUnitChoiceViewModel
                {
                    TurbineId = t.TurbineId,
                    ModelName = curModel?.DisplayName ?? t.ModelId,
                    Subline = $"Salvage Credit: ${salvage:N0}",
                    TagText = $"Service D{t.LastServiceDay}",
                    TagFg = TealBrush,
                    TagBg = TealBg,
                    IsEligible = true,
                    SalvageCreditUsd = salvage
                });
            }

            var selUnit = (!string.IsNullOrWhiteSpace(preselectedUnitId)
                ? RepowerUnits.FirstOrDefault(u => string.Equals(u.TurbineId, preselectedUnitId, StringComparison.OrdinalIgnoreCase))
                : null) ?? RepowerUnits.FirstOrDefault();
            _selectedRepowerUnitId = selUnit?.TurbineId;
            if (selUnit is not null) selUnit.IsSelected = true;

            var curTurbine = turbines.FirstOrDefault(t => string.Equals(t.TurbineId, _selectedRepowerUnitId, StringComparison.OrdinalIgnoreCase));
            double salvageCredit = selUnit?.SalvageCreditUsd ?? 0.0;
            foreach (var mod in mapModels)
            {
                if (curTurbine is not null && string.Equals(mod.ModelId, curTurbine.ModelId, StringComparison.OrdinalIgnoreCase)) continue;
                var (elig, _) = ExpansionPricingPolicy.CheckTurbineModelEligibility(mod, map, tier);
                double gross = ExpansionPricingPolicy.ComputeTurbineCapexUsd(mod, map);
                double net = Math.Max(0.0, gross - salvageCredit);
                ModelChoices.Add(new WalkthroughModelOptionViewModel
                {
                    Model = mod,
                    GrossCapexUsd = gross,
                    NetCapexUsd = net,
                    IsLocked = !elig,
                    BadgeText = elig ? $"{mod.RatedPowerMw:F1} MW" : $"Tier {mod.RequiredSubstationTier}",
                    CapabilityBadges = mod.EffectiveCapabilities.BuildCapabilityBadges()
                });
            }
            var defModel = ModelChoices.FirstOrDefault(static m => !m.IsLocked) ?? ModelChoices.FirstOrDefault();
            _selectedModelId = defModel?.OptionId;
            if (defModel is not null) defModel.IsSelected = true;
        }
        else if (item.ScopeKind == UpgradeScopeKind.TURBINE_RETROFIT)
        {
            var access = _snap.WeatherSite.SiteAccessMode;
            var pending = _session.ActionButtons.GetActiveEntries();
            foreach (var t in turbines)
            {
                _bundle.TurbineModels.TryGetValue(t.ModelId, out var model);
                bool already = t.HasRetrofit(item.Id);
                bool oem = UpgradeCatalog.IsFactoryEquippedOnUnit(t, model, item);
                bool na = UpgradeCatalog.IsRetrofitNotApplicableToUnit(t, item, access);
                var orders = _snap.WorkEmergency.WorkOrders ?? Array.Empty<WorkOrderRecord>();
                bool busy = orders.Any(w =>
                    string.Equals(w.TargetEntityId, t.TurbineId, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(w.TemplateId, "ec-turbine-oem-retrofit", StringComparison.OrdinalIgnoreCase)
                    && !w.IsMasterWorkOrder
                    && w.Status is not WorkOrderStatus.COMPLETED and not WorkOrderStatus.CANCELLED and not WorkOrderStatus.ABORTED_FAILED);
                bool queued = FarmExpansionViewModel.HasPendingRetrofitForUnit(pending, t.TurbineId, item.Id);
                bool elig = !already && !oem && !na && !busy && !queued;

                string tag = already ? "Installed" : (oem ? "OEM Stock" : (queued ? "Queued" : (busy ? "Busy" : (elig ? $"${item.CapexUsd:N0}" : "N/A"))));
                Brush fg = already ? TealBrush : (oem || elig ? SkyBrush : ((busy || queued) ? AmberBrush : LotoFg));
                Brush bg = already ? TealBg : (oem || elig ? SkyBg : ((busy || queued) ? AmberBg : LotoBg));

                RetrofitUnits.Add(new WalkthroughUnitChoiceViewModel
                {
                    TurbineId = t.TurbineId,
                    ModelName = model?.DisplayName ?? t.ModelId,
                    Subline = model is not null ? $"{model.RatedPowerMw:F1} MW" : string.Empty,
                    TagText = tag,
                    TagFg = fg,
                    TagBg = bg,
                    IsEligible = elig,
                    IsSelected = elig && (selectAllEligible
                        || (!string.IsNullOrWhiteSpace(preselectedUnitId) && string.Equals(t.TurbineId, preselectedUnitId, StringComparison.OrdinalIgnoreCase)))
                });
            }
            if (!RetrofitUnits.Any(static u => u.IsSelected))
            {
                var firstElig = RetrofitUnits.FirstOrDefault(static u => u.IsEligible);
                if (firstElig is not null) firstElig.IsSelected = true;
            }
        }
    }

    private void EvaluateStepAndRefreshTicket()
    {
        if (SelectedRow is null)
        {
            CanAdvance = false;
            FooterStatusText = "Select a project to continue.";
            FooterStatusBrush = MutedBrush;
            return;
        }

        var item = SelectedRow.Item;
        string? block = null;
        double requiredCapex = FarmExpansionViewModel.ResolveDynamicCapex(item, _snap, _bundle);

        if (!SelectedRow.CanOrder)
        {
            block = string.IsNullOrWhiteSpace(SelectedRow.Reason)
                ? "Selected item cannot be ordered right now (view-only inspection)."
                : SelectedRow.Reason;
        }
        else if (Step == 1)
        {
            // SelectedRow.CanOrder already validated.
        }
        else if (item.ScopeKind == UpgradeScopeKind.NEW_PAD)
        {
            var selMod = ModelChoices.FirstOrDefault(m => m.IsSelected && !m.IsLocked);
            if (selMod is null) block = "Select an eligible OEM turbine model.";
            else if (selMod.GrossCapexUsd > _snap.PlantBessGrid.CashBalanceUsd) block = $"Insufficient cash (${selMod.GrossCapexUsd:N0} required).";
            else requiredCapex = selMod.GrossCapexUsd;
        }
        else if (item.ScopeKind == UpgradeScopeKind.BESS_RACK)
        {
            var selMod = ModelChoices.FirstOrDefault(m => m.IsSelected && !m.IsLocked);
            if (selMod is null) block = "Select an eligible BESS container model within your Substation Tier ceiling.";
            else if (selMod.GrossCapexUsd > _snap.PlantBessGrid.CashBalanceUsd) block = $"Insufficient cash (${selMod.GrossCapexUsd:N0} required).";
            else requiredCapex = selMod.GrossCapexUsd;
        }
        else if (item.ScopeKind == UpgradeScopeKind.BESS_REPOWER)
        {
            var selUnit = RepowerUnits.FirstOrDefault(static u => u.IsSelected);
            var selMod = ModelChoices.FirstOrDefault(m => m.IsSelected && !m.IsLocked);
            if (selUnit is null || selMod is null) block = "Select both a commissioned BESS bay and an eligible replacement model.";
            else if (selMod.NetCapexUsd > _snap.PlantBessGrid.CashBalanceUsd) block = $"Insufficient cash (Net ${selMod.NetCapexUsd:N0} required).";
            else requiredCapex = selMod.NetCapexUsd;
        }
        else if (item.ScopeKind == UpgradeScopeKind.BEARING_REPLACEMENT)
        {
            var selUnit = RepowerUnits.FirstOrDefault(static u => u.IsSelected);
            if (selUnit is null) block = "Select a commissioned turbine for major bearing replacement.";
            else if (item.CapexUsd > _snap.PlantBessGrid.CashBalanceUsd) block = $"Insufficient cash (${item.CapexUsd:N0} required).";
            else requiredCapex = item.CapexUsd;
        }
        else if (item.ScopeKind == UpgradeScopeKind.REPOWER)
        {
            var selUnit = RepowerUnits.FirstOrDefault(static u => u.IsSelected);
            var selMod = ModelChoices.FirstOrDefault(m => m.IsSelected && !m.IsLocked);
            if (selUnit is null || selMod is null) block = "Select both a commissioned turbine and an eligible replacement OEM model.";
            else if (selMod.NetCapexUsd > _snap.PlantBessGrid.CashBalanceUsd) block = $"Insufficient cash (Net ${selMod.NetCapexUsd:N0} required).";
            else requiredCapex = selMod.NetCapexUsd;
        }
        else if (item.ScopeKind == UpgradeScopeKind.TURBINE_RETROFIT)
        {
            int count = RetrofitUnits.Count(static u => u.IsSelected);
            double batchCost = item.CapexUsd * count;
            if (count == 0) block = "Select at least one eligible idle turbine.";
            else if (batchCost > _snap.PlantBessGrid.CashBalanceUsd) block = $"Batch CapEx (${batchCost:N0}) exceeds available cash.";
            else requiredCapex = batchCost;
        }
        else if (requiredCapex > _snap.PlantBessGrid.CashBalanceUsd)
        {
            block = $"Insufficient cash (${requiredCapex:N0} required).";
        }

        CanAdvance = block is null;
        if (block is not null)
        {
            FooterStatusText = block;
            FooterStatusBrush = AmberBrush;
        }
        else
        {
            FooterStatusText = Step switch
            {
                1 => "Step 1 of 3 • Select any project to inspect specifications and synergies",
                2 => "Step 2 of 3 • Configure target scope and verify safety prerequisites",
                _ => "Step 3 of 3 • Planned Window CapEx funds immediately on PROCEED"
            };
            FooterStatusBrush = MutedBrush;
        }

        RebuildTicketDrafts(item);
        OnPropertyChanged(nameof(Step2RetrofitBatchCapexLabel));
        OnPropertyChanged(nameof(Step2RetrofitBatchCapexValue));
        OnPropertyChanged(nameof(Step2RetrofitEligibleCountLabel));
    }

    private void RebuildTicketDrafts(UpgradeCatalogItem item)
    {
        var drafts = new List<PlannedProjectTicketDraft>();
        var access = _snap.WeatherSite.SiteAccessMode;
        string displayName = item.GetDisplayName(access);

        if (item.ScopeKind == UpgradeScopeKind.NEW_PAD)
        {
            var pad = ResolveNextPad();
            var mod = ModelChoices.FirstOrDefault(static m => m.IsSelected) ?? ModelChoices.FirstOrDefault();
            string tid = pad?.TurbineId ?? "TUR-NEW";
            string target = pad is not null ? $"{tid} (Pad #{pad.PadIndex})" : tid;
            double capex = mod?.GrossCapexUsd ?? item.CapexUsd;
            string masterName = $" - Build {tid} ({mod?.DisplayName ?? "OEM Turbine"})";
            var childLinks = item.Phases.Select((ph, i) => ("CHILD", $"CONSTR-{tid}-P{i + 1}", ph)).ToList();
            drafts.Add(new("MASTER", $"CONSTR-{tid}", "CONSTR", target, "[INF-PAD]", masterName, capex,
                "Map-adjusted installed CapEx", "4 Phased Stages", "Planned Window • Crane + lift clearance",
                item.Effect, item.Team, "Capital Construction Contractor", "LOTO + CORRIDOR", item.LotoSummary, true, childLinks));
            for (int i = 0; i < item.Phases.Count; i++)
            {
                drafts.Add(new($"PHASE {i + 1}/{item.Phases.Count}", $"CONSTR-{tid}-P{i + 1}", "CONSTR", target, $"[PHASE-{i + 1}]",
                    $" - {item.Phases[i]}", 0.0, "Funded under Master Project CapEx", $"Stage {i + 1} of {item.Phases.Count}",
                    "Auto-advances when prior phase completes", item.LotoSummary, item.Team, "Capital Construction Contractor",
                    "SAFETY GATE", item.LotoSummary, true, [("PARENT", $"CONSTR-{tid}", masterName.TrimStart(' ', '-'))]));
            }
        }
        else if (item.ScopeKind == UpgradeScopeKind.BESS_RACK)
        {
            var mod = ModelChoices.FirstOrDefault(static m => m.IsSelected) ?? ModelChoices.FirstOrDefault();
            double capex = mod?.GrossCapexUsd ?? FarmExpansionViewModel.ResolveDynamicCapex(item, _snap, _bundle);
            string modelName = mod?.DisplayName ?? "Utility LFP BESS Rack";
            string durationLabel = mod?.BessModel is { } bm
                ? $"Build ~{Math.Max(1, bm.BuildDurationTicks / 60)} hr (1.5 Days)"
                : $"Build ~{item.DurationLabel}";
            drafts.Add(new("PROJECT", "CONSTR-BES-NEXT", "CONSTR", "BES-001", $"[{item.Code}]",
                $" - New BESS Rack: {modelName}", capex, "Map-adjusted installed rack CapEx",
                durationLabel, "Requires <= 45% SoC + BES-001/BES-AUX LOTO",
                item.Effect, item.Team, "External BESS Specialist", "BES-001 + AUX LOTO", item.LotoSummary, true,
                Array.Empty<(string, string, string)>()));
        }
        else if (item.ScopeKind == UpgradeScopeKind.BESS_REPOWER)
        {
            var u = RepowerUnits.FirstOrDefault(static x => x.IsSelected);
            var mod = ModelChoices.FirstOrDefault(static m => m.IsSelected) ?? ModelChoices.FirstOrDefault();
            string rackId = u?.TurbineId ?? "BES-101";
            string modelName = mod?.DisplayName ?? "Replacement LFP BESS Rack";
            double net = mod?.NetCapexUsd ?? FarmExpansionViewModel.ResolveDynamicCapex(item, _snap, _bundle);
            double salvage = u?.SalvageCreditUsd ?? 0.0;
            string durationLabel = mod?.BessModel is { } bm
                ? $"Repower ~{Math.Max(1, bm.RepowerDurationTicks / 60)} hr (1.0 Day)"
                : "Repower ~24 hr (1.0 Day)";
            drafts.Add(new("PROJECT", $"REPW-{rackId}", "CONSTR", rackId, $"[{item.Code}]",
                $" - Repower {rackId} ({u?.ModelName ?? "Existing"} -> {modelName})", net,
                $"Net CapEx after ${salvage:N0} salvage credit",
                durationLabel, "Pad-reuse swap • Requires <= 45% SoC + BES-001/BES-AUX LOTO",
                item.Effect, item.Team, "External BESS Specialist", "BES-001 + AUX LOTO", item.LotoSummary, true,
                Array.Empty<(string, string, string)>()));
        }
        else if (item.ScopeKind == UpgradeScopeKind.BEARING_REPLACEMENT)
        {
            var u = RepowerUnits.FirstOrDefault(static x => x.IsSelected);
            string tid = u?.TurbineId ?? "TUR-001";
            drafts.Add(new("MASTER", $"CONSTR-BRG-{tid}", "CONSTR", tid, $"[{item.Code}]", $" - {displayName} ({tid})", item.CapexUsd,
                "Fixed crane/jack-up bearing replacement CapEx", item.DurationLabel,
                "Requires Park + LOTO + clear wind/wave window", item.Effect, item.Team, "Capital Crane Specialist",
                "UNIT LOTO + LIFT", item.LotoSummary, true, []));
        }
        else if (item.ScopeKind == UpgradeScopeKind.REPOWER)
        {
            var u = RepowerUnits.FirstOrDefault(static x => x.IsSelected);
            var mod = ModelChoices.FirstOrDefault(static m => m.IsSelected);
            string tid = u?.TurbineId ?? "TUR-001";
            double net = mod?.NetCapexUsd ?? item.CapexUsd;
            string masterName = $" - Repower {tid} ({u?.ModelName ?? "Legacy"} -> {mod?.DisplayName ?? "Replacement"})";
            var childLinks = item.Phases.Select((ph, i) => ("CHILD", $"REPW-{tid}-P{i + 1}", ph)).ToList();
            drafts.Add(new("MASTER", $"REPW-{tid}", "CONSTR", tid, "[INF-RPW]", masterName, net,
                $"Net CapEx after ${u?.SalvageCreditUsd ?? 0.0:N0} salvage credit", "4 Stages (Fast Fdn)",
                "Planned Window • Foundation reuse cuts Stage 1 by 50%", item.Effect, item.Team, "Capital Construction Contractor",
                "UNIT + CORRIDOR LOTO", $"Requires {tid} Park + LOTO before crane disassembly.", true, childLinks));
            for (int i = 0; i < item.Phases.Count; i++)
            {
                drafts.Add(new($"PHASE {i + 1}/{item.Phases.Count}", $"REPW-{tid}-P{i + 1}", "CONSTR", tid, $"[PHASE-{i + 1}]",
                    $" - {item.Phases[i]}", 0.0, "Included in Master Net CapEx", $"Stage {i + 1} of {item.Phases.Count}",
                    "Sequential construction phase", item.LotoSummary, item.Team, "Capital Construction Contractor",
                    "LOTO REQUIRED", item.LotoSummary, true, [("PARENT", $"REPW-{tid}", masterName.TrimStart(' ', '-'))]));
            }
        }
        else if (item.ScopeKind == UpgradeScopeKind.TURBINE_RETROFIT)
        {
            var units = RetrofitUnits.Where(static u => u.IsSelected).ToList();
            if (units.Count > 1)
            {
                string masterId = $"RTR-{item.ShortCode}-BATCH";
                var childLinks = units.Select((u, i) => ("CHILD", $"RTR-{u.TurbineId}-{i + 1}", $"{u.TurbineId}: {displayName}")).ToList();
                drafts.Add(new("MASTER", masterId, "UPGRD", $"{units.Count} TURBINES", $"[{item.Code}]",
                    $" - Batch Retrofit: {displayName}", item.CapexUsd * units.Count, $"{units.Count} units x ${item.CapexUsd:N0}",
                    $"{item.DurationLabel} / unit", "Planned Window • Parallel install (max 1 retrofit/unit)",
                    item.Effect, item.Team, "External Contractor", "PER-UNIT LOTO", item.LotoSummary, true, childLinks));
            }
            for (int i = 0; i < units.Count; i++)
            {
                var u = units[i];
                string woId = $"RTR-{u.TurbineId}-{i + 1}";
                var links = units.Count > 1
                    ? new List<(string, string, string)> { ("PARENT", $"RTR-{item.ShortCode}-BATCH", $"Batch Retrofit: {displayName}") }
                    : new List<(string, string, string)>();
                drafts.Add(new(units.Count > 1 ? $"UNIT {i + 1}/{units.Count}" : "TICKET", woId, "UNIT", u.TurbineId,
                    $"[{item.Code}]", $" - {displayName} ({u.TurbineId})", units.Count > 1 ? 0.0 : item.CapexUsd,
                    units.Count > 1 ? "Funded under Master Batch CapEx" : "Per-unit OEM retrofit CapEx",
                    $"Work ~{item.DurationLabel}", "Planned Window • External Contractor + LOTO",
                    item.Effect, item.Team, "External Contractor", "LOTO REQUIRED", item.LotoSummary, true, links));
            }
        }
        else if (item.ScopeKind == UpgradeScopeKind.SUB_TIER)
        {
            int currentTier = _snap.PlantBessGrid.SubstationTier;
            int nextTier = Math.Min(ExpansionPricingPolicy.MaxSubstationTier, currentTier + 1);
            bool isGreenfield = currentTier <= 0;
            double capex = FarmExpansionViewModel.ResolveDynamicCapex(item, _snap, _bundle);
            int totalTicks = ExpansionPricingPolicy.GetSubstationUpgradeDurationTicks(nextTier);
            int totalHours = Math.Max(1, totalTicks / 60);
            string masterId = $"SUB-UPG-T{nextTier}";
            string p1Title = isGreenfield
                ? "Greenfield Substation Pad, Civil Prep & Grounding Grid"
                : "Switchyard Isolation & SUB-001 Electrical LOTO Gate";
            string p2Title = isGreenfield
                ? $"138 kV Transformer, Switchgear & Tier {nextTier} Commissioning"
                : $"Busbar, 138 kV Transformer & Tier {nextTier} Re-Commissioning";
            string masterName = isGreenfield
                ? $" - Build Tier {nextTier} Substation (SUB-001)"
                : $" - Substation Tier {nextTier} Upgrade (SUB-001)";
            string lotoBadge = isGreenfield ? "NO LOTO" : "SUB-001 LOTO";
            string lotoBody = isGreenfield
                ? "Greenfield Tier 1 build: no existing switchyard to isolate. External HV contractor mobilizes immediately."
                : "Requires SUB-001 breaker open + Electrical LOTO before HV transformer tie-in.";

            var childLinks = new List<(string, string, string)>
            {
                ("CHILD", $"{masterId}-P1", $"Phase 1/2: {p1Title}"),
                ("CHILD", $"{masterId}-P2", $"Phase 2/2: {p2Title}")
            };

            drafts.Add(new("MASTER", masterId, "CONSTR", "SUB-001", "[INF-SUB]", masterName, capex,
                "Funded immediately on PROCEED (Planned Window)", $"Build ~{totalHours} hr (2 Phases)",
                isGreenfield ? "Immediate HV contractor mobilization (no LOTO)" : "Phase 1 awaits SUB-001 breaker open + LOTO",
                item.Effect, item.Team, "External HV Contractor", lotoBadge, lotoBody, !isGreenfield, childLinks));
            drafts.Add(new("PHASE 1/2", $"{masterId}-P1", "CONSTR", "SUB-001", "[PHASE-1]", $" - {p1Title}", 0.0,
                "Included in Master Project CapEx", isGreenfield ? $"~{totalHours / 2} hr (Phase 1 of 2)" : "Operator Safety Gate",
                isGreenfield ? "Starts immediately upon funding" : "Open SUB-001 breaker & engage Electrical LOTO",
                lotoBody, item.Team, isGreenfield ? "External HV Contractor" : "Operator Safety Gate", lotoBadge, lotoBody, !isGreenfield,
                [("PARENT", masterId, masterName.TrimStart(' ', '-'))]));
            drafts.Add(new("PHASE 2/2", $"{masterId}-P2", "CONSTR", "SUB-001", "[PHASE-2]", $" - {p2Title}", 0.0,
                "Included in Master Project CapEx", isGreenfield ? $"~{totalHours - (totalHours / 2)} hr (Phase 2 of 2)" : $"~{totalHours} hr",
                "Auto-starts when Phase 1/2 completes", item.Effect, item.Team, "External HV Contractor", lotoBadge, lotoBody, !isGreenfield,
                [("PARENT", masterId, masterName.TrimStart(' ', '-'))]));
        }
        else
        {
            double capex = FarmExpansionViewModel.ResolveDynamicCapex(item, _snap, _bundle);
            string projKey = item.Category == UpgradeCategory.INFRASTRUCTURE ? "CONSTR" : (item.Category == UpgradeCategory.ADMIN_HQ ? "HQ" : "UPGRD");
            bool needsLoto = item.LotoGateKind != UpgradeLotoGateKind.NONE;
            drafts.Add(new("PROJECT", $"{projKey}-{item.Code}", projKey, item.Scope, $"[{item.Code}]",
                $" - {displayName}", capex, "Funded immediately on PROCEED (Planned Window)",
                $"Build ~{item.DurationLabel}", "Immediate mobilization upon funding",
                item.Effect, item.Team, "Auto Assigned", needsLoto ? "SAFETY GATE" : "NO LOTO", item.LotoSummary, needsLoto,
                Array.Empty<(string, string, string)>()));
        }

        TicketContext.LoadDrafts(drafts, access.ToString());
    }

    public bool TrySubmitProject()
    {
        if (SelectedRow is null || !CanAdvance) return false;
        var item = SelectedRow.Item;
        var snap = _session.CurrentSnapshot;
        string notes = TicketContext.OperatorNotes.Trim();
        CommandEnvelope cmd;

        if (item.ScopeKind == UpgradeScopeKind.SUB_TIER)
        {
            int nextTier = Math.Min(ExpansionPricingPolicy.MaxSubstationTier, snap.PlantBessGrid.SubstationTier + 1);
            cmd = new CommandEnvelope(
                $"sub-upg-{snap.Tick}-{Guid.NewGuid():N}"[..24], snap.Tick, CommandIssuer.PLAYER_OPERATOR,
                EngineId.WORK_FLEET_EMERGENCY, "SUB-001", CommandType.ORDER_SUBSTATION_UPGRADE,
                new Dictionary<string, string> { ["targetTier"] = nextTier.ToString(CultureInfo.InvariantCulture) });
        }
        else if (item.ScopeKind == UpgradeScopeKind.BESS_RACK)
        {
            var payload = new Dictionary<string, string>();
            if (!string.IsNullOrWhiteSpace(_selectedModelId))
            {
                payload["modelId"] = _selectedModelId;
            }
            cmd = new CommandEnvelope(
                $"bess-ord-{snap.Tick}-{Guid.NewGuid():N}"[..24], snap.Tick, CommandIssuer.PLAYER_OPERATOR,
                EngineId.WORK_FLEET_EMERGENCY, "BES-001", CommandType.ORDER_NEW_BESS_RACK,
                payload);
        }
        else if (item.ScopeKind == UpgradeScopeKind.BESS_REPOWER)
        {
            if (string.IsNullOrWhiteSpace(_selectedRepowerUnitId) || string.IsNullOrWhiteSpace(_selectedModelId)) return false;
            cmd = new CommandEnvelope(
                $"bess-rep-{snap.Tick}-{Guid.NewGuid():N}"[..24], snap.Tick, CommandIssuer.PLAYER_OPERATOR,
                EngineId.WORK_FLEET_EMERGENCY, _selectedRepowerUnitId, CommandType.ORDER_BESS_RACK_REPOWER,
                new Dictionary<string, string>
                {
                    ["rackId"] = _selectedRepowerUnitId,
                    ["modelId"] = _selectedModelId
                });
        }
        else if (item.ScopeKind == UpgradeScopeKind.HIRE_CREW)
        {
            cmd = new CommandEnvelope(
                $"hire-crw-{snap.Tick}-{Guid.NewGuid():N}"[..24], snap.Tick, CommandIssuer.PLAYER_OPERATOR,
                EngineId.WORK_FLEET_EMERGENCY, "SITE", CommandType.HIRE_PLANT_CREW,
                new Dictionary<string, string>());
        }
        else if (item.ScopeKind == UpgradeScopeKind.NEW_PAD)
        {
            if (string.IsNullOrWhiteSpace(_selectedModelId)) return false;
            cmd = new CommandEnvelope(
                $"exp-ord-{snap.Tick}-{Guid.NewGuid():N}"[..24], snap.Tick, CommandIssuer.PLAYER_OPERATOR,
                EngineId.WORK_FLEET_EMERGENCY, "SITE", CommandType.ORDER_NEW_TURBINE,
                new Dictionary<string, string> { ["modelId"] = _selectedModelId });
        }
        else if (item.ScopeKind == UpgradeScopeKind.BEARING_REPLACEMENT)
        {
            if (string.IsNullOrWhiteSpace(_selectedRepowerUnitId)) return false;
            string bearingKind = item.Id.ToUpperInvariant() switch
            {
                "TURB-BRG-PITCH" => nameof(ConstructionProjectKind.REPLACE_PITCH_BEARING),
                "TURB-BRG-YAW" => nameof(ConstructionProjectKind.REPLACE_YAW_BEARING),
                _ => nameof(ConstructionProjectKind.REPLACE_MAIN_BEARING)
            };
            cmd = new CommandEnvelope(
                $"brg-ord-{snap.Tick}-{Guid.NewGuid():N}"[..24], snap.Tick, CommandIssuer.PLAYER_OPERATOR,
                EngineId.WORK_FLEET_EMERGENCY, _selectedRepowerUnitId, CommandType.ORDER_TURBINE_BEARING_REPLACEMENT,
                new Dictionary<string, string> { ["bearingKind"] = bearingKind });
        }
        else if (item.ScopeKind == UpgradeScopeKind.REPOWER)
        {
            if (string.IsNullOrWhiteSpace(_selectedRepowerUnitId) || string.IsNullOrWhiteSpace(_selectedModelId)) return false;
            cmd = new CommandEnvelope(
                $"repw-ord-{snap.Tick}-{Guid.NewGuid():N}"[..24], snap.Tick, CommandIssuer.PLAYER_OPERATOR,
                EngineId.WORK_FLEET_EMERGENCY, _selectedRepowerUnitId, CommandType.ORDER_TURBINE_REPOWER,
                new Dictionary<string, string> { ["modelId"] = _selectedModelId });
        }
        else if (item.ScopeKind == UpgradeScopeKind.TURBINE_RETROFIT)
        {
            var units = RetrofitUnits.Where(static u => u.IsSelected).Select(static u => u.TurbineId).ToList();
            if (units.Count == 0) return false;
            var payload = new Dictionary<string, string>
            {
                ["retrofitId"] = item.Id,
                ["targetUnitIds"] = string.Join(",", units)
            };
            if (!string.IsNullOrEmpty(notes)) payload["notes"] = notes;
            cmd = new CommandEnvelope(
                $"rtrf-ord-{snap.Tick}-{Guid.NewGuid():N}"[..24], snap.Tick, CommandIssuer.PLAYER_OPERATOR,
                EngineId.WORK_FLEET_EMERGENCY, units[0], CommandType.ORDER_TURBINE_RETROFIT,
                payload);
        }
        else
        {
            var payload = new Dictionary<string, string> { ["upgradeId"] = item.Id };
            if (!string.IsNullOrEmpty(notes)) payload["notes"] = notes;
            cmd = new CommandEnvelope(
                $"upgrd-{snap.Tick}-{Guid.NewGuid():N}"[..24], snap.Tick, CommandIssuer.PLAYER_OPERATOR,
                EngineId.WORK_FLEET_EMERGENCY, item.Scope, CommandType.ORDER_PLANT_UPGRADE,
                payload);
        }

        var res = _session.SubmitAction(cmd);
        SubmitResultMessage = res.IsValid
            ? $"Project funded: {SelectedRow.DisplayName}."
            : $"Project rejected: {res.RejectionReason}";
        if (res.IsValid)
        {
            var latestSnap = _session.CurrentSnapshot;
            var queuedStatus = FarmExpansionViewModel.EvaluateItemStatus(item, latestSnap, _bundle, _session.ActionButtons.GetActiveEntries());
            var refreshedRow = new CatalogRowViewModel
            {
                Item = SelectedRow.Item,
                Code = SelectedRow.Code,
                DisplayName = SelectedRow.DisplayName,
                Scope = SelectedRow.Scope,
                CapexDisplay = SelectedRow.CapexDisplay,
                DurationLabel = SelectedRow.DurationLabel,
                StatusLabel = queuedStatus.Label,
                StatusFg = queuedStatus.BadgeFg,
                StatusBg = queuedStatus.BadgeBg,
                StatusBorder = queuedStatus.BadgeBorder,
                CanOrder = queuedStatus.CanOrder,
                Reason = queuedStatus.Reason
            };
            _rebuildingRows = true;
            try
            {
                int idx = Step1Rows.IndexOf(SelectedRow);
                if (idx >= 0)
                {
                    if (_buildReadyOnly && !refreshedRow.CanOrder)
                    {
                        Step1Rows.RemoveAt(idx);
                    }
                    else
                    {
                        Step1Rows[idx] = refreshedRow;
                    }
                }
                _selectedRow = refreshedRow;
            }
            finally
            {
                _rebuildingRows = false;
            }
            OnPropertyChanged(nameof(SelectedRow));
            EvaluateStepAndRefreshTicket();
        }
        return res.IsValid;
    }

    private void NotifyStepBindings()
    {
        OnPropertyChanged(nameof(IsStep1));
        OnPropertyChanged(nameof(IsStep2));
        OnPropertyChanged(nameof(IsStep3));
        OnPropertyChanged(nameof(Step1Visibility));
        OnPropertyChanged(nameof(Step2Visibility));
        OnPropertyChanged(nameof(Step3Visibility));
        OnPropertyChanged(nameof(Step2NewPadVisibility));
        OnPropertyChanged(nameof(Step2RepowerVisibility));
        OnPropertyChanged(nameof(Step2RetrofitVisibility));
        OnPropertyChanged(nameof(Step2PlantSpecVisibility));
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(NextButtonVisibility));
        OnPropertyChanged(nameof(ProceedButtonVisibility));
    }

    private void NotifySelectedItemBindings()
    {
        OnPropertyChanged(nameof(Step1Subtitle));
        OnPropertyChanged(nameof(Step2NewPadHeader));
        OnPropertyChanged(nameof(Step2RetrofitHeader));
        OnPropertyChanged(nameof(SelectedItemCodeAndScope));
        OnPropertyChanged(nameof(SelectedItemTitle));
        OnPropertyChanged(nameof(SelectedItemCapex));
        OnPropertyChanged(nameof(SelectedItemTeam));
        OnPropertyChanged(nameof(SelectedItemDuration));
        OnPropertyChanged(nameof(SelectedItemTierLine));
        OnPropertyChanged(nameof(SelectedItemEffect));
        OnPropertyChanged(nameof(SelectedItemPerks));
        OnPropertyChanged(nameof(SelectedItemLoto));
        OnPropertyChanged(nameof(SelectedItemOtNote));
        OnPropertyChanged(nameof(SelectedItemStatusLabel));
        OnPropertyChanged(nameof(SelectedItemStatusFg));
        OnPropertyChanged(nameof(SelectedItemStatusBg));
        NotifyStepBindings();
    }

    private static SolidColorBrush Freeze(Color c) => Theme.ScadaThemePalette.Freeze(c);
}
