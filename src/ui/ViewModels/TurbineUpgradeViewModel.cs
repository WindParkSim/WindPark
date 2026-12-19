using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using WindPark.Adapters.Catalog;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Runtime;

namespace WindPark.UI.ViewModels;

public sealed record RepowerConfirmationRequest(
    string TurbineId,
    string CurrentModelName,
    string TargetModelName,
    double GrossCapexUsd,
    double SalvageCreditUsd,
    double NetCapexUsd,
    bool ChangesArchetype,
    DrivetrainArchetype CurrentArchetype,
    DrivetrainArchetype TargetArchetype);

public sealed class RepowerUnitOptionViewModel : ObservableBase
{
    private bool _isSelected;
    private string _currentModelName = string.Empty;
    private string _specsLine = string.Empty;
    private string _salvageLine = string.Empty;
    private double _overallHealthPct;
    private double _salvageCreditUsd;

    public RepowerUnitOptionViewModel(
        string turbineId,
        string modelId,
        string feederId,
        DrivetrainArchetype archetype)
    {
        TurbineId = turbineId;
        ModelId = modelId;
        FeederId = feederId;
        Archetype = archetype;
    }

    public string TurbineId { get; }
    public string ModelId { get; private set; }
    public string FeederId { get; }
    public DrivetrainArchetype Archetype { get; private set; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value))
            {
                OnPropertyChanged(nameof(CardBorderBrush));
                OnPropertyChanged(nameof(CardBackgroundBrush));
            }
        }
    }

    public string CurrentModelName { get => _currentModelName; private set => SetProperty(ref _currentModelName, value); }
    public string SpecsLine { get => _specsLine; private set => SetProperty(ref _specsLine, value); }
    public string SalvageLine { get => _salvageLine; private set => SetProperty(ref _salvageLine, value); }
    public double OverallHealthPct { get => _overallHealthPct; private set => SetProperty(ref _overallHealthPct, value); }
    public double SalvageCreditUsd { get => _salvageCreditUsd; private set => SetProperty(ref _salvageCreditUsd, value); }

    private static readonly Brush SelectedBorder = Freeze(Color.FromRgb(45, 212, 191));
    private static readonly Brush DefaultBorder = Freeze(Color.FromRgb(38, 52, 69));
    private static readonly Brush SelectedBg = Freeze(Color.FromRgb(18, 44, 52));
    private static readonly Brush DefaultBg = Freeze(Color.FromRgb(14, 21, 30));

    public Brush CardBorderBrush => IsSelected ? SelectedBorder : DefaultBorder;
    public Brush CardBackgroundBrush => IsSelected ? SelectedBg : DefaultBg;

    public void UpdateFromUnit(TurbineUnitState unit, TurbineModelPreset? modelPreset, double salvageCreditUsd)
    {
        ModelId = unit.ModelId;
        Archetype = unit.Archetype;
        OverallHealthPct = unit.OverallHealthPct;
        SalvageCreditUsd = salvageCreditUsd;
        CurrentModelName = modelPreset?.DisplayName ?? unit.ModelId;
        SpecsLine = $"{unit.RatedPowerMw:F2} MW  •  Rotor {unit.RotorDiameterM:F0}m  •  {unit.FeederId}  •  Health {unit.OverallHealthPct:F0}%";
        SalvageLine = $"Estimated Salvage Credit (20%-40%): ${salvageCreditUsd:N0}";
    }

    private static SolidColorBrush Freeze(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
}

public sealed class RepowerTargetModelViewModel : ObservableBase
{
    private readonly Action<RepowerTargetModelViewModel> _repowerAction;
    private bool _canRepower;
    private bool _pendingRepower;
    private string _disabledReason = string.Empty;
    private double _grossCapexUsd;
    private double _salvageCreditUsd;
    private double _netCapexUsd;
    private string _archetypeNote = string.Empty;
    private string _capabilityDeltaNote = string.Empty;

    private static readonly Brush MegaBrush = Freeze(Color.FromRgb(250, 204, 21));
    private static readonly Brush HeavyBrush = Freeze(Color.FromRgb(56, 189, 248));
    private static readonly Brush StandardBrush = Freeze(Color.FromRgb(45, 212, 191));
    private static readonly Brush CompactBrush = Freeze(Color.FromRgb(148, 163, 184));

    public RepowerTargetModelViewModel(TurbineModelPreset model, Action<RepowerTargetModelViewModel> repowerAction)
    {
        Model = model;
        _repowerAction = repowerAction;
        RepowerCommand = new RelayCommand(_ =>
        {
            if (!CanRepower || _pendingRepower) return;
            _repowerAction(this);
        });
    }

    public TurbineModelPreset Model { get; }
    public RelayCommand RepowerCommand { get; }

    public string ModelId => Model.ModelId;
    public string DisplayName => Model.DisplayName;
    public string SizeClassBadge => Model.FormatSizeClassLabel();
    public Brush SizeClassBrush => Model.SizeClass.ToUpperInvariant() switch
    {
        "MEGA_CLASS" => MegaBrush,
        "HEAVY_UTILITY" => HeavyBrush,
        "COMPACT_STARTER" => CompactBrush,
        _ => StandardBrush
    };
    public string SpecsSummary => $"{Model.RatedPowerMw:F2} MW  •  {Model.Archetype}  •  Rotor {Model.RotorDiameterM:F0}m / Hub {Model.HubHeightM:F0}m  •  {SensorCatalog.CountTurbineSensors(Model.Archetype, Model.EffectiveCapabilities)} OT Sensors";
    public IReadOnlyList<string> CapabilityBadges => Model.EffectiveCapabilities.BuildCapabilityBadges();
    public string GrossCapexDisplay => $"Gross: ${_grossCapexUsd:N0}";
    public string SalvageCreditDisplay => $"Salvage Credit: -${_salvageCreditUsd:N0}";
    public string NetCapexDisplay => $"${_netCapexUsd:N0}";
    public double GrossCapexUsd => _grossCapexUsd;
    public double SalvageCreditUsd => _salvageCreditUsd;
    public double NetCapexUsd => _netCapexUsd;

    public string ArchetypeNote
    {
        get => _archetypeNote;
        private set
        {
            if (SetProperty(ref _archetypeNote, value))
            {
                OnPropertyChanged(nameof(ArchetypeNoteVisibility));
            }
        }
    }

    public Visibility ArchetypeNoteVisibility => string.IsNullOrWhiteSpace(_archetypeNote) ? Visibility.Collapsed : Visibility.Visible;

    public string CapabilityDeltaNote
    {
        get => _capabilityDeltaNote;
        private set
        {
            if (SetProperty(ref _capabilityDeltaNote, value))
            {
                OnPropertyChanged(nameof(CapabilityDeltaVisibility));
            }
        }
    }

    public Visibility CapabilityDeltaVisibility => string.IsNullOrWhiteSpace(_capabilityDeltaNote) ? Visibility.Collapsed : Visibility.Visible;

    public bool CanRepower
    {
        get => _canRepower && !_pendingRepower;
        set
        {
            if (SetProperty(ref _canRepower, value))
            {
                OnPropertyChanged(nameof(ButtonLabel));
            }
        }
    }

    public string DisabledReason { get => _disabledReason; set => SetProperty(ref _disabledReason, value); }
    public string ButtonLabel => _pendingRepower ? "Funding Repower..." : "Repower Unit";

    public void SetPending(bool pending)
    {
        if (SetProperty(ref _pendingRepower, pending))
        {
            OnPropertyChanged(nameof(CanRepower));
            OnPropertyChanged(nameof(ButtonLabel));
        }
    }

    public void UpdatePricingAndEligibility(
        double grossCapex,
        double salvageCredit,
        double netCapex,
        DrivetrainArchetype currentArchetype,
        bool canRepower,
        string reason,
        TurbineModelPreset? currentModel = null)
    {
        _grossCapexUsd = grossCapex;
        _salvageCreditUsd = salvageCredit;
        _netCapexUsd = netCapex;
        OnPropertyChanged(nameof(GrossCapexDisplay));
        OnPropertyChanged(nameof(SalvageCreditDisplay));
        OnPropertyChanged(nameof(NetCapexDisplay));

        int curSensors = currentModel is not null
            ? SensorCatalog.CountTurbineSensors(currentModel.Archetype, currentModel.EffectiveCapabilities)
            : SensorCatalog.CountTurbineSensors(currentArchetype);
        int targetSensors = SensorCatalog.CountTurbineSensors(Model.Archetype, Model.EffectiveCapabilities);
        CapabilityDeltaNote = Model.EffectiveCapabilities.BuildUpgradeDeltaSummary(
            currentModel?.EffectiveCapabilities,
            curSensors,
            targetSensors);

        ArchetypeNote = currentArchetype != Model.Archetype
            ? $"Drivetrain change: migrates 4-tier OT controllers & sensors ({currentArchetype} -> {Model.Archetype})."
            : string.Empty;

        CanRepower = canRepower;
        DisabledReason = reason;
    }

    private static SolidColorBrush Freeze(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
}

public sealed class TurbineUpgradeViewModel : ObservableBase
{
    private readonly ISimulationSessionHost _session;
    private readonly LoadedMapBundle _bundle;
    private ScadaSnapshot _lastSnapshot;
    private RepowerUnitOptionViewModel? _selectedUnit;
    private bool _pendingSubmission;
    private string _headerSubtitle = string.Empty;
    private string _cashAndTierSummary = string.Empty;
    private string _activeProjectBanner = string.Empty;
    private Visibility _activeProjectBannerVisibility = Visibility.Collapsed;
    private string _selectedUnitHeader = "Select a commissioned turbine on the left";
    private string _statusMessage = "Select a commissioned turbine and an eligible target OEM model to fund a phased pad repowering project.";

    public TurbineUpgradeViewModel(
        ISimulationSessionHost session,
        string? initialTurbineId = null,
        LoadedMapBundle? bundleOverride = null)
    {
        _session = session;
        _bundle = bundleOverride ?? MapCatalogAdapter.LoadMapBundle(session.MapId);
        _lastSnapshot = session.CurrentSnapshot;

        SelectUnitCommand = new RelayCommand(p =>
        {
            if (p is RepowerUnitOptionViewModel unit)
            {
                SelectUnit(unit);
            }
        });

        RefreshFromSnapshot(session.CurrentSnapshot, initialTurbineId);
    }

    public ObservableCollection<RepowerUnitOptionViewModel> CommissionedUnits { get; } = new();
    public ObservableCollection<RepowerTargetModelViewModel> UpgradeTargetOptions { get; } = new();
    public RelayCommand SelectUnitCommand { get; }

    public Func<RepowerConfirmationRequest, bool>? ConfirmRepowerRequested { get; set; }

    public RepowerUnitOptionViewModel? SelectedUnit
    {
        get => _selectedUnit;
        private set
        {
            if (_selectedUnit is not null) _selectedUnit.IsSelected = false;
            SetProperty(ref _selectedUnit, value);
            if (_selectedUnit is not null) _selectedUnit.IsSelected = true;
        }
    }

    public string HeaderSubtitle { get => _headerSubtitle; private set => SetProperty(ref _headerSubtitle, value); }
    public string CashAndTierSummary { get => _cashAndTierSummary; private set => SetProperty(ref _cashAndTierSummary, value); }
    public string ActiveProjectBanner { get => _activeProjectBanner; private set => SetProperty(ref _activeProjectBanner, value); }
    public Visibility ActiveProjectBannerVisibility { get => _activeProjectBannerVisibility; private set => SetProperty(ref _activeProjectBannerVisibility, value); }
    public string SelectedUnitHeader { get => _selectedUnitHeader; private set => SetProperty(ref _selectedUnitHeader, value); }
    public string StatusMessage { get => _statusMessage; private set => SetProperty(ref _statusMessage, value); }

    public void SelectUnit(RepowerUnitOptionViewModel unit)
    {
        SelectedUnit = unit;
        RebuildTargetModelsForSelectedUnit(_lastSnapshot);
    }

    public void RefreshFromSnapshot(ScadaSnapshot snap, string? preferredTurbineId = null)
    {
        _lastSnapshot = snap;
        var map = _bundle.Map;
        var plant = snap.PlantBessGrid;
        var work = snap.WorkEmergency;
        int tier = Math.Clamp(plant.SubstationTier, 0, ExpansionPricingPolicy.MaxSubstationTier);

        string rotorNote = map.MaxRotorDiameterM.HasValue ? $"Max Rotor: {map.MaxRotorDiameterM.Value:F0}m" : "Standard Rotor Envelope";
        string megaNote = map.AllowMegaTurbines ? "Mega-Class Unlocked at Tier 4" : "Mega-Class Not Permitted on Map";
        HeaderSubtitle = $"{map.DisplayName} ({map.SiteAccessMode})  •  {rotorNote}  •  {megaNote}";
        CashAndTierSummary = $"Available Cash: ${plant.CashBalanceUsd:N0}  •  Substation Tier {tier} / {ExpansionPricingPolicy.MaxSubstationTier}";

        if (work.ActiveConstructionProject is { } proj)
        {
            _pendingSubmission = false;
            ActiveProjectBannerVisibility = Visibility.Visible;
            ActiveProjectBanner = proj.ProjectKind == ConstructionProjectKind.REPOWER_EXISTING
                ? $"ACTIVE REPOWERING: {proj.TurbineId} ({proj.PreviousModelId} -> {proj.ModelId}) • Stage: {proj.Stage} ({proj.GateBlockedReason ?? "Advancing"})"
                : $"ACTIVE PAD CONSTRUCTION: {proj.TurbineId} ({proj.ModelId}) • Only 1 turbine construction/repower project may run at a time.";
        }
        else
        {
            ActiveProjectBannerVisibility = Visibility.Collapsed;
            ActiveProjectBanner = string.Empty;
        }

        string? keepSelectedId = preferredTurbineId ?? _selectedUnit?.TurbineId;
        var existingById = CommissionedUnits.ToDictionary(static u => u.TurbineId, StringComparer.OrdinalIgnoreCase);
        var currentIds = snap.TurbineFleet.Turbines.Select(static t => t.TurbineId).ToHashSet(StringComparer.OrdinalIgnoreCase);

        for (int i = CommissionedUnits.Count - 1; i >= 0; i--)
        {
            if (!currentIds.Contains(CommissionedUnits[i].TurbineId))
            {
                CommissionedUnits.RemoveAt(i);
            }
        }

        foreach (var unit in snap.TurbineFleet.Turbines.OrderBy(static t => t.TurbineId, StringComparer.OrdinalIgnoreCase))
        {
            _bundle.TurbineModels.TryGetValue(unit.ModelId, out var currentPreset);
            double salvage = currentPreset is not null
                ? ExpansionPricingPolicy.ComputeTurbineSalvageCreditUsd(currentPreset, map, unit.OverallHealthPct)
                : 0.0;

            if (existingById.TryGetValue(unit.TurbineId, out var vm))
            {
                vm.UpdateFromUnit(unit, currentPreset, salvage);
            }
            else
            {
                var created = new RepowerUnitOptionViewModel(unit.TurbineId, unit.ModelId, unit.FeederId, unit.Archetype);
                created.UpdateFromUnit(unit, currentPreset, salvage);
                CommissionedUnits.Add(created);
            }
        }

        var nextSelected = (!string.IsNullOrWhiteSpace(keepSelectedId)
            ? CommissionedUnits.FirstOrDefault(u => string.Equals(u.TurbineId, keepSelectedId, StringComparison.OrdinalIgnoreCase))
            : null) ?? CommissionedUnits.FirstOrDefault();

        if (!ReferenceEquals(nextSelected, _selectedUnit))
        {
            SelectedUnit = nextSelected;
        }

        RebuildTargetModelsForSelectedUnit(snap);
    }

    private void RebuildTargetModelsForSelectedUnit(ScadaSnapshot snap)
    {
        if (SelectedUnit is null)
        {
            SelectedUnitHeader = "No commissioned turbines available to repower.";
            UpgradeTargetOptions.Clear();
            return;
        }

        var map = _bundle.Map;
        var plant = snap.PlantBessGrid;
        var work = snap.WorkEmergency;
        int tier = Math.Clamp(plant.SubstationTier, 0, ExpansionPricingPolicy.MaxSubstationTier);
        bool busy = work.ActiveConstructionProject is not null || _pendingSubmission;

        SelectedUnitHeader = $"REPOWER TARGET: {SelectedUnit.TurbineId} ({SelectedUnit.CurrentModelName})  •  Salvage Credit: ${SelectedUnit.SalvageCreditUsd:N0}";
        _bundle.TurbineModels.TryGetValue(SelectedUnit.ModelId, out var retiredPreset);

        var eligibleModels = map.AvailableTurbineModels
            .Where(id => !string.Equals(id, SelectedUnit.ModelId, StringComparison.OrdinalIgnoreCase))
            .Select(id => _bundle.TurbineModels.TryGetValue(id, out var m) ? m : null)
            .Where(static m => m is not null)
            .Select(static m => m!)
            .OrderBy(static m => m.RatedPowerMw)
            .ToList();

        // Synchronize collection in place when model set matches to avoid scroll flicker.
        bool sameModelList = UpgradeTargetOptions.Count == eligibleModels.Count
            && UpgradeTargetOptions.Zip(eligibleModels).All(static pair => string.Equals(pair.First.ModelId, pair.Second.ModelId, StringComparison.OrdinalIgnoreCase));

        if (!sameModelList)
        {
            UpgradeTargetOptions.Clear();
            foreach (var model in eligibleModels)
            {
                UpgradeTargetOptions.Add(new RepowerTargetModelViewModel(model, RequestRepower));
            }
        }

        for (int i = 0; i < eligibleModels.Count; i++)
        {
            var model = eligibleModels[i];
            var opt = UpgradeTargetOptions[i];
            var (gross, salvage, net) = ExpansionPricingPolicy.ComputeTurbineRepowerPricing(model, retiredPreset, map, SelectedUnit.OverallHealthPct);
            var (eligible, blockReason) = ExpansionPricingPolicy.CheckTurbineModelEligibility(model, map, tier);
            bool hasCash = plant.CashBalanceUsd >= net;
            bool canRun = eligible && !busy && hasCash;

            string reason = !eligible
                ? (blockReason ?? $"Not permitted on {map.DisplayName}.")
                : (work.ActiveConstructionProject is not null
                    ? $"Wait for active construction project ({work.ActiveConstructionProject.ProjectId}) to complete."
                    : (!hasCash
                        ? $"Insufficient funds (Net CAPEX: ${net:N0} after ${salvage:N0} salvage credit; Available: ${plant.CashBalanceUsd:N0})."
                        : $"Fund phased repowering of {SelectedUnit.TurbineId} to {model.DisplayName} (Net CAPEX: ${net:N0}). Requires Park + LOTO on {SelectedUnit.TurbineId}."));

            if (work.ActiveConstructionProject is not null)
            {
                opt.SetPending(false);
            }

            opt.UpdatePricingAndEligibility(gross, salvage, net, SelectedUnit.Archetype, canRun, reason, retiredPreset);
        }
    }

    private void RequestRepower(RepowerTargetModelViewModel option)
    {
        if (SelectedUnit is null) return;

        var confirmReq = new RepowerConfirmationRequest(
            TurbineId: SelectedUnit.TurbineId,
            CurrentModelName: SelectedUnit.CurrentModelName,
            TargetModelName: option.DisplayName,
            GrossCapexUsd: option.GrossCapexUsd,
            SalvageCreditUsd: option.SalvageCreditUsd,
            NetCapexUsd: option.NetCapexUsd,
            ChangesArchetype: SelectedUnit.Archetype != option.Model.Archetype,
            CurrentArchetype: SelectedUnit.Archetype,
            TargetArchetype: option.Model.Archetype);

        if (ConfirmRepowerRequested is not null && !ConfirmRepowerRequested(confirmReq))
        {
            return;
        }

        _pendingSubmission = true;
        option.SetPending(true);
        foreach (var opt in UpgradeTargetOptions)
        {
            opt.CanRepower = false;
        }

        var snap = _session.CurrentSnapshot;
        var res = _session.SubmitCommand(new CommandEnvelope(
            CommandId: $"exp-rep-{snap.Tick}-{Guid.NewGuid():N}"[..24],
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: SelectedUnit.TurbineId,
            CommandType: CommandType.ORDER_TURBINE_REPOWER,
            Payload: new Dictionary<string, string>
            {
                ["turbineId"] = SelectedUnit.TurbineId,
                ["modelId"] = option.ModelId
            }));

        StatusMessage = res.IsValid
            ? $"Command queued: Repower {SelectedUnit.TurbineId} to {option.DisplayName} (Net CAPEX: ${option.NetCapexUsd:N0} after ${option.SalvageCreditUsd:N0} salvage credit)."
            : $"Repower order rejected: {res.RejectionReason}";
    }
}
