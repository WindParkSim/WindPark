using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public sealed record SevenDayBarItem(
    string DayLabel,
    double LoadPct,
    double BarHeightPx,
    Brush BarBrush,
    string ToolTipText);

public sealed record CrewResourceCardItem(
    string CrewId,
    string DisplayName,
    string ResourceGroupLabel,
    string StatusLabel,
    Brush StatusBrush,
    Brush StatusBadgeBg,
    Brush CardBackgroundBrush,
    Brush CardBorderBrush,
    double CardDetailsOpacity,
    string StationAndEtaDisplay,
    string TaskSummaryDisplay,
    string RestCountdownDisplay,
    Visibility RestCountdownVisibility,
    string FatigueAndCooldownDisplay,
    double FatiguePct,
    Brush StaminaBarBrush,
    Visibility FatigueBarVisibility,
    Visibility CrewRestButtonVisibility,
    bool CanOrderCrewRest,
    string CrewRestButtonLabel,
    Visibility FatigueAndCooldownVisibility = Visibility.Visible,
    // BL-087 Redesign Fields
    string UnitCode = "PLT-01",
    string DefaultDisplayName = "",
    string? CustomName = null,
    bool IsPlantWorkforce = false,
    bool IsRemoteMutualAid = false,
    string AgencyLabel = "",
    Brush? AgencyBrush = null,
    string HomeStation = "",
    string LiveEtaDisplay = "",
    string EtaOrRestDisplay = "",
    string WindLimitDisplay = "",
    string StaminaPctDisplay = "",
    string SevenDayLoadDisplay = "--",
    Brush? SevenDayLoadBrush = null,
    string? ActiveWorkOrderId = null,
    bool IsEmergencyWorkOrder = false,
    Visibility ActiveWorkOrderVisibility = Visibility.Collapsed,
    string AssignmentTextDisplay = "",
    Brush? AssignmentTextBrush = null,
    string CrewRestTooltip = "",
    bool IsPendingCrewRest = false,
    Brush? UnitCodeBrush = null,
    // BL-110 Tiered Experience Fields (Zero raw numeric XP)
    string JobTitleDisplay = "Wind Technician II",
    string ShortTitleDisplay = "Tech II",
    string HourlyPayrollDisplay = "$145/hr",
    string ReadinessDisplay = "Early in Grade",
    string ReadinessToolTip = "")
{
    public ActionButtonLifecycleState CrewRestActionState => IsPendingCrewRest
        ? ActionButtonLifecycleState.EXECUTING
        : ActionButtonLifecycleState.IDLE;
}

public sealed record OpenPositionCardItem(
    string PostingId,
    string ReservedUnitCode,
    string TargetTitleDisplay,
    double EscrowedOnboardingUsd,
    double RefundUsd,
    double ForfeitUsd,
    string EscrowDisplay,
    string PayrollDisplay,
    string EtaDisplay,
    bool IsPendingCancel,
    bool CanCancelPosting = true)
{
    public ActionButtonLifecycleState CancelPostingActionState => IsPendingCancel
        ? ActionButtonLifecycleState.EXECUTING
        : ActionButtonLifecycleState.IDLE;
}

public sealed class CrewResourceStatusViewModel : ObservableBase
{
    private static Brush NominalBrush => ScadaThemeManager.CurrentPalette.AccentNominal;
    private static Brush NominalBg => ScadaThemeManager.CurrentPalette.AccentNomBg;
    private static Brush WorkingBrush => ScadaThemeManager.CurrentPalette.AccentInfo;
    private static Brush WorkingBg => ScadaThemeManager.CurrentPalette.AccentInfoBg;
    private static Brush EmergencyBrush => ScadaThemeManager.CurrentPalette.AccentCrit;
    private static Brush EmergencyBg => ScadaThemeManager.CurrentPalette.AccentCritBg;
    private static Brush FatiguedBrush => ScadaThemeManager.CurrentPalette.AccentWarn;
    private static Brush FatiguedBg => ScadaThemeManager.CurrentPalette.AccentWarnBg;
    private static Brush UnavailableBrush => ScadaThemeManager.CurrentPalette.AccentLoto;
    private static Brush UnavailableBg => ScadaThemeManager.CurrentPalette.AccentLotoBg;
    private static Brush RestCardBg => ScadaThemeManager.CurrentPalette.AccentLotoBg;
    private static Brush RestCardBorder => ScadaThemeManager.CurrentPalette.BorderMajor;
    private static Brush DefaultCardBg => ScadaThemeManager.CurrentPalette.BgToolbar;
    private static Brush NeutralBorder => ScadaThemeManager.CurrentPalette.BorderMinor;
    private static Brush PrimaryTextBrush => ScadaThemeManager.CurrentPalette.TextPrimary;
    private static Brush MutedTextBrush => ScadaThemeManager.CurrentPalette.TextMuted;

    private readonly ISimulationSessionHost? _session;
    private readonly Dictionary<string, long> _pendingCrewRestOrders = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pendingCancelPostings = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<PendingOpenPosition> _pendingOpenPositions = new();

    private sealed record PendingOpenPosition(
        string ReservedUnitCode,
        CrewExperienceTier TargetTier,
        double EscrowedOnboardingUsd,
        double HourlyPayrollUsd,
        string LeadTimeDisplay,
        long SubmittedTick);

    private string _headerSummary = string.Empty;
    private string _plantCapacityNote = string.Empty;
    private string _emergencyFalseCallSummary = string.Empty;
    private bool _canHirePlantCrew;
    private bool _canOpenPostPositionDialog;
    private bool _canDismissPlantCrew;
    private string _hireButtonLabel = "Post Open Position...";
    private string _hireButtonToolTip = "Open recruitment dialog to post a Wind Technician I through Sr. Wind Technician position (100% upfront escrow).";
    private Visibility _openPositionsVisibility = Visibility.Collapsed;
    private string _openPositionsHeader = "OPEN POSITIONS (RECRUITING)";
    private string _actionStatusMessage = "Status Key: NOMINAL (Available) • WORKING (Assigned) • EMERGENCY (Active) • CREW REST (Plant 24h 5x / Contractor 12h 10x) • FATIGUED";

    // Variant A 4-Tile KPI Strip
    private string _plantReadyHeroDisplay = "0 / 0 READY";
    private string _plantReadySubDisplay = "0 Working • 0 Resting • 0 Fatigued";
    private string _avgStaminaBadgeText = "AVG 0%";
    private Brush _avgStaminaBadgeBrush = NominalBrush;
    private Brush _avgStaminaBadgeBg = NominalBg;
    private Brush _readinessCardBorderBrush = NeutralBorder;

    private string _load7DayHeroDisplay = "0%";
    private string _load7DayBadgeText = "UNDERUTILIZED";
    private Brush _load7DayBadgeBrush = WorkingBrush;
    private Brush _load7DayBadgeBg = WorkingBg;
    private Brush _load7DayCardBorderBrush = NeutralBorder;

    private string _activeDispatchesHeroDisplay = "0 ACTIVE";
    private string _activeDispatchesSubDisplay = "0 Plant • 0 Contractor • 0 911";
    private string _queuedBadgeText = "0 QUEUED";
    private Brush _queuedBadgeBrush = UnavailableBrush;
    private Brush _queuedBadgeBg = UnavailableBg;
    private Brush _dispatchesCardBorderBrush = NeutralBorder;

    private string _recordHeroDisplay = "0 CITATIONS";
    private string _recordSubDisplay = "0 False 911 • 0 OSHA LOTO";
    private string _recordBadgeText = "CLEAN";
    private Brush _recordBadgeBrush = NominalBrush;
    private Brush _recordBadgeBg = NominalBg;
    private Brush _recordCardBorderBrush = NeutralBorder;
    private string _finesTotalDisplay = "$0";
    private Brush _finesTotalBrush = MutedTextBrush;

    // Tabs & Filter State
    private int _selectedTabIndex;
    private string _plantTabHeader = "Plant Field Crews (0)";
    private string _contractorTabHeader = "External Contractors (0)";
    private string _emergencyTabHeader = "Emergency Services (911) (0)";
    private string _emergencyBannerTitle = "LOCAL EMERGENCY SERVICES (POLICE / FIRE / EMS / SAR)";

    private bool _plantAvailableOnly;
    private bool _plantLowStaminaOnly;
    private string _plantSearchText = string.Empty;
    private string _plantShowingText = "Showing 0 / 0";
    private Visibility _plantEmptyVisibility = Visibility.Collapsed;

    private bool _contractorAvailableOnly;
    private string _contractorSearchText = string.Empty;
    private string _contractorShowingText = "Showing 0 / 0";
    private Visibility _contractorEmptyVisibility = Visibility.Collapsed;

    private bool _emergencyAvailableOnly;
    private string _emergencyAgencyFilter = "ALL";
    private string _emergencySearchText = string.Empty;
    private string _emergencyShowingText = "Showing 0 / 0";
    private Visibility _emergencyEmptyVisibility = Visibility.Collapsed;

    // Pinned Regional Mutual Aid Strip (Emergency Tab)
    private CrewResourceCardItem? _remoteMutualAidCard;
    private string _mutualAidUnitCode = "MA-01";
    private string _mutualAidDisplayName = "Remote Emergency Services";
    private string _mutualAidStation = "State / Neighboring County Mutual Aid Network";
    private string _mutualAidMetrics = "Next ETA: ~20 min • Active Deployed: 0";
    private string? _mutualAidActiveWorkOrderId;
    private Visibility _mutualAidActiveWoVisibility = Visibility.Collapsed;

    public CrewResourceStatusViewModel(ScadaSnapshot initial, ISimulationSessionHost? session = null)
    {
        _session = session;
        ApplySnapshot(initial);
    }

    public ObservableCollection<CrewResourceCardItem> PlantCrews { get; } = new();
    public ObservableCollection<CrewResourceCardItem> ExternalContractors { get; } = new();
    public ObservableCollection<CrewResourceCardItem> LocalEmergencyUnits { get; } = new();
    public ObservableCollection<CrewResourceCardItem> RemoteMutualAidUnits { get; } = new();

    public ObservableCollection<CrewResourceCardItem> FilteredPlantCrews { get; } = new();
    public ObservableCollection<CrewResourceCardItem> FilteredContractors { get; } = new();
    public ObservableCollection<CrewResourceCardItem> FilteredEmergencyUnits { get; } = new();
    public ObservableCollection<SevenDayBarItem> SevenDayLoadBars { get; } = new();
    public ObservableCollection<OpenPositionCardItem> OpenPositions { get; } = new();

    public string HeaderSummary { get => _headerSummary; private set => SetProperty(ref _headerSummary, value); }
    public string PlantCapacityNote { get => _plantCapacityNote; private set => SetProperty(ref _plantCapacityNote, value); }
    public string EmergencyFalseCallSummary { get => _emergencyFalseCallSummary; private set => SetProperty(ref _emergencyFalseCallSummary, value); }
    public bool CanHirePlantCrew { get => _canHirePlantCrew; private set => SetProperty(ref _canHirePlantCrew, value); }
    public bool CanOpenPostPositionDialog { get => _canOpenPostPositionDialog; private set => SetProperty(ref _canOpenPostPositionDialog, value); }
    public bool CanDismissPlantCrew { get => _canDismissPlantCrew; private set => SetProperty(ref _canDismissPlantCrew, value); }
    public string HireButtonLabel { get => _hireButtonLabel; private set => SetProperty(ref _hireButtonLabel, value); }
    public string HireButtonToolTip { get => _hireButtonToolTip; private set => SetProperty(ref _hireButtonToolTip, value); }
    public Visibility OpenPositionsVisibility { get => _openPositionsVisibility; private set => SetProperty(ref _openPositionsVisibility, value); }
    public string OpenPositionsHeader { get => _openPositionsHeader; private set => SetProperty(ref _openPositionsHeader, value); }
    public string ActionStatusMessage { get => _actionStatusMessage; set => SetProperty(ref _actionStatusMessage, value); }

    public void MarkPostingCancelled(string postingId)
    {
        if (!string.IsNullOrWhiteSpace(postingId))
        {
            _pendingCancelPostings.Add(postingId);
            if (_session is not null)
            {
                ApplySnapshot(_session.CurrentSnapshot);
            }
        }
    }

    public void MarkPositionPosted(
        CrewExperienceTier tier,
        double escrowUsd,
        double hourlyPayrollUsd,
        string leadTimeDisplay,
        ScadaSnapshot currentSnapshot)
    {
        var roster = currentSnapshot.WorkEmergency.CrewRoster ?? Array.Empty<CrewUnitState>();
        var postings = currentSnapshot.WorkEmergency.SafeOpenPositionPostings;
        var reservedPending = _pendingOpenPositions.Select(static p => p.ReservedUnitCode).ToList();
        string nextCode = CrewExperiencePolicy.PredictNextPlantUnitCode(roster, postings, reservedPending);
        _pendingOpenPositions.Add(new PendingOpenPosition(
            ReservedUnitCode: nextCode,
            TargetTier: tier,
            EscrowedOnboardingUsd: escrowUsd,
            HourlyPayrollUsd: hourlyPayrollUsd,
            LeadTimeDisplay: string.IsNullOrWhiteSpace(leadTimeDisplay) ? "pending" : leadTimeDisplay,
            SubmittedTick: currentSnapshot.Tick));
        ApplySnapshot(currentSnapshot);
    }

    public string PlantReadyHeroDisplay { get => _plantReadyHeroDisplay; private set => SetProperty(ref _plantReadyHeroDisplay, value); }
    public string PlantReadySubDisplay { get => _plantReadySubDisplay; private set => SetProperty(ref _plantReadySubDisplay, value); }
    public string AvgStaminaBadgeText { get => _avgStaminaBadgeText; private set => SetProperty(ref _avgStaminaBadgeText, value); }
    public Brush AvgStaminaBadgeBrush { get => _avgStaminaBadgeBrush; private set => SetProperty(ref _avgStaminaBadgeBrush, value); }
    public Brush AvgStaminaBadgeBg { get => _avgStaminaBadgeBg; private set => SetProperty(ref _avgStaminaBadgeBg, value); }
    public Brush ReadinessCardBorderBrush { get => _readinessCardBorderBrush; private set => SetProperty(ref _readinessCardBorderBrush, value); }

    public string Load7DayHeroDisplay { get => _load7DayHeroDisplay; private set => SetProperty(ref _load7DayHeroDisplay, value); }
    public string Load7DayBadgeText { get => _load7DayBadgeText; private set => SetProperty(ref _load7DayBadgeText, value); }
    public Brush Load7DayBadgeBrush { get => _load7DayBadgeBrush; private set => SetProperty(ref _load7DayBadgeBrush, value); }
    public Brush Load7DayBadgeBg { get => _load7DayBadgeBg; private set => SetProperty(ref _load7DayBadgeBg, value); }
    public Brush Load7DayCardBorderBrush { get => _load7DayCardBorderBrush; private set => SetProperty(ref _load7DayCardBorderBrush, value); }

    public string ActiveDispatchesHeroDisplay { get => _activeDispatchesHeroDisplay; private set => SetProperty(ref _activeDispatchesHeroDisplay, value); }
    public string ActiveDispatchesSubDisplay { get => _activeDispatchesSubDisplay; private set => SetProperty(ref _activeDispatchesSubDisplay, value); }
    public string QueuedBadgeText { get => _queuedBadgeText; private set => SetProperty(ref _queuedBadgeText, value); }
    public Brush QueuedBadgeBrush { get => _queuedBadgeBrush; private set => SetProperty(ref _queuedBadgeBrush, value); }
    public Brush QueuedBadgeBg { get => _queuedBadgeBg; private set => SetProperty(ref _queuedBadgeBg, value); }
    public Brush DispatchesCardBorderBrush { get => _dispatchesCardBorderBrush; private set => SetProperty(ref _dispatchesCardBorderBrush, value); }

    public string RecordHeroDisplay { get => _recordHeroDisplay; private set => SetProperty(ref _recordHeroDisplay, value); }
    public string RecordSubDisplay { get => _recordSubDisplay; private set => SetProperty(ref _recordSubDisplay, value); }
    public string RecordBadgeText { get => _recordBadgeText; private set => SetProperty(ref _recordBadgeText, value); }
    public Brush RecordBadgeBrush { get => _recordBadgeBrush; private set => SetProperty(ref _recordBadgeBrush, value); }
    public Brush RecordBadgeBg { get => _recordBadgeBg; private set => SetProperty(ref _recordBadgeBg, value); }
    public Brush RecordCardBorderBrush { get => _recordCardBorderBrush; private set => SetProperty(ref _recordCardBorderBrush, value); }
    public string FinesTotalDisplay { get => _finesTotalDisplay; private set => SetProperty(ref _finesTotalDisplay, value); }
    public Brush FinesTotalBrush { get => _finesTotalBrush; private set => SetProperty(ref _finesTotalBrush, value); }

    public int SelectedTabIndex { get => _selectedTabIndex; set => SetProperty(ref _selectedTabIndex, value); }
    public string PlantTabHeader { get => _plantTabHeader; private set => SetProperty(ref _plantTabHeader, value); }
    public string ContractorTabHeader { get => _contractorTabHeader; private set => SetProperty(ref _contractorTabHeader, value); }
    public string EmergencyTabHeader { get => _emergencyTabHeader; private set => SetProperty(ref _emergencyTabHeader, value); }
    public string EmergencyBannerTitle { get => _emergencyBannerTitle; private set => SetProperty(ref _emergencyBannerTitle, value); }

    public bool PlantAvailableOnly
    {
        get => _plantAvailableOnly;
        set { if (SetProperty(ref _plantAvailableOnly, value)) RefreshPlantFilter(); }
    }
    public bool PlantLowStaminaOnly
    {
        get => _plantLowStaminaOnly;
        set { if (SetProperty(ref _plantLowStaminaOnly, value)) RefreshPlantFilter(); }
    }
    public string PlantSearchText
    {
        get => _plantSearchText;
        set { if (SetProperty(ref _plantSearchText, value ?? string.Empty)) RefreshPlantFilter(); }
    }
    public string PlantShowingText { get => _plantShowingText; private set => SetProperty(ref _plantShowingText, value); }
    public Visibility PlantEmptyVisibility { get => _plantEmptyVisibility; private set => SetProperty(ref _plantEmptyVisibility, value); }

    public bool ContractorAvailableOnly
    {
        get => _contractorAvailableOnly;
        set { if (SetProperty(ref _contractorAvailableOnly, value)) RefreshContractorFilter(); }
    }
    public string ContractorSearchText
    {
        get => _contractorSearchText;
        set { if (SetProperty(ref _contractorSearchText, value ?? string.Empty)) RefreshContractorFilter(); }
    }
    public string ContractorShowingText { get => _contractorShowingText; private set => SetProperty(ref _contractorShowingText, value); }
    public Visibility ContractorEmptyVisibility { get => _contractorEmptyVisibility; private set => SetProperty(ref _contractorEmptyVisibility, value); }

    public bool EmergencyAvailableOnly
    {
        get => _emergencyAvailableOnly;
        set { if (SetProperty(ref _emergencyAvailableOnly, value)) RefreshEmergencyFilter(); }
    }
    public string EmergencyAgencyFilter
    {
        get => _emergencyAgencyFilter;
        set
        {
            string normalized = string.IsNullOrWhiteSpace(value) ? "ALL" : value.Trim().ToUpperInvariant();
            if (SetProperty(ref _emergencyAgencyFilter, normalized))
            {
                OnPropertyChanged(nameof(AgencyAllState));
                OnPropertyChanged(nameof(AgencyPoliceState));
                OnPropertyChanged(nameof(AgencyFireState));
                OnPropertyChanged(nameof(AgencyEmsState));
                OnPropertyChanged(nameof(AgencySarState));
                RefreshEmergencyFilter();
            }
        }
    }
    public ActionButtonLifecycleState AgencyAllState => ActionButtonDispatch.ResolveInstantToggle(_emergencyAgencyFilter == "ALL");
    public ActionButtonLifecycleState AgencyPoliceState => ActionButtonDispatch.ResolveInstantToggle(_emergencyAgencyFilter == "POLICE");
    public ActionButtonLifecycleState AgencyFireState => ActionButtonDispatch.ResolveInstantToggle(_emergencyAgencyFilter == "FIRE");
    public ActionButtonLifecycleState AgencyEmsState => ActionButtonDispatch.ResolveInstantToggle(_emergencyAgencyFilter == "EMS");
    public ActionButtonLifecycleState AgencySarState => ActionButtonDispatch.ResolveInstantToggle(_emergencyAgencyFilter == "SAR");

    public string EmergencySearchText
    {
        get => _emergencySearchText;
        set { if (SetProperty(ref _emergencySearchText, value ?? string.Empty)) RefreshEmergencyFilter(); }
    }
    public string EmergencyShowingText { get => _emergencyShowingText; private set => SetProperty(ref _emergencyShowingText, value); }
    public Visibility EmergencyEmptyVisibility { get => _emergencyEmptyVisibility; private set => SetProperty(ref _emergencyEmptyVisibility, value); }

    public CrewResourceCardItem? RemoteMutualAidCard { get => _remoteMutualAidCard; private set => SetProperty(ref _remoteMutualAidCard, value); }
    public string MutualAidUnitCode { get => _mutualAidUnitCode; private set => SetProperty(ref _mutualAidUnitCode, value); }
    public string MutualAidDisplayName { get => _mutualAidDisplayName; private set => SetProperty(ref _mutualAidDisplayName, value); }
    public string MutualAidStation { get => _mutualAidStation; private set => SetProperty(ref _mutualAidStation, value); }
    public string MutualAidMetrics { get => _mutualAidMetrics; private set => SetProperty(ref _mutualAidMetrics, value); }
    public string? MutualAidActiveWorkOrderId { get => _mutualAidActiveWorkOrderId; private set => SetProperty(ref _mutualAidActiveWorkOrderId, value); }
    public Visibility MutualAidActiveWoVisibility { get => _mutualAidActiveWoVisibility; private set => SetProperty(ref _mutualAidActiveWoVisibility, value); }

    /// <summary>
    /// Immediately updates the target field crew row to pending CREW REST state
    /// while the engine executes ORDER_CREW_REST on the next simulation tick.
    /// </summary>
    public void MarkCrewRestOrdered(string crewId, ScadaSnapshot currentSnapshot)
    {
        if (string.IsNullOrWhiteSpace(crewId)) return;
        _pendingCrewRestOrders[crewId] = currentSnapshot.Tick;
        ApplySnapshot(currentSnapshot);
    }

    public bool TryOrderCrewRest(CrewResourceCardItem card)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (_session is null || !card.CanOrderCrewRest)
        {
            return false;
        }

        var snap = _session.CurrentSnapshot;
        var res = _session.SubmitCommand(new CommandEnvelope(
            CommandId: $"rest-crew-{snap.Tick}-{Guid.NewGuid():N}"[..24],
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: card.CrewId,
            CommandType: CommandType.ORDER_CREW_REST,
            Payload: new Dictionary<string, string> { ["crewId"] = card.CrewId }));

        if (res.IsValid)
        {
            MarkCrewRestOrdered(card.CrewId, snap);
            ActionStatusMessage = $"Command queued: Mandatory 24-hour rest ordered for {card.UnitCode} ({card.DisplayName}).";
            return true;
        }

        ActionStatusMessage = res.RejectionReason ?? "Crew rest command rejected.";
        return false;
    }

    public void ApplySnapshot(ScadaSnapshot snapshot)
    {
        var work = snapshot.WorkEmergency;
        var roster = work.CrewRoster is { Count: > 0 }
            ? work.CrewRoster
            : DispatchCatalog.CreateInitialCrewRoster();
        var orders = work.WorkOrders ?? Array.Empty<WorkOrderRecord>();
        double roadMult = snapshot.WeatherSite.RoadTransitMultiplier;
        bool isOffshore = snapshot.WeatherSite.SiteAccessMode == SiteAccessMode.OFFSHORE;

        // Reconcile pending CREW REST orders once confirmed by engine or crew becomes busy/dispatched.
        foreach (var crew in roster)
        {
            if (_pendingCrewRestOrders.TryGetValue(crew.CrewId, out _))
            {
                if (crew.Status == CrewOperationalStatus.CREW_REST
                    || crew.Status is CrewOperationalStatus.WORKING or CrewOperationalStatus.EMERGENCY)
                {
                    _pendingCrewRestOrders.Remove(crew.CrewId);
                }
            }
        }

        // Map active non-terminal work orders by assigned CrewId (plus Remote Mutual Aid).
        var activeWoByCrewId = new Dictionary<string, WorkOrderRecord>(StringComparer.OrdinalIgnoreCase);
        WorkOrderRecord? activeRemoteWo = null;
        int queuedCount = 0;
        foreach (var wo in orders)
        {
            if (wo.IsMasterWorkOrder) continue;
            if (wo.Status is WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED) continue;

            if (wo.Status == WorkOrderStatus.QUEUED)
            {
                queuedCount++;
            }

            if (!string.IsNullOrWhiteSpace(wo.AssignedCrewId))
            {
                activeWoByCrewId.TryAdd(wo.AssignedCrewId, wo);
                if (string.Equals(wo.AssignedCrewId, "remote-ems-pool", StringComparison.OrdinalIgnoreCase))
                {
                    activeRemoteWo ??= wo;
                }
            }
        }

        var plantSummary = _session?.GetPlantCrewLoadSummary()
            ?? new PlantCrewLoadSummary(0.0, [0, 0, 0, 0, 0, 0, 0], ["D-6", "D-5", "D-4", "D-3", "D-2", "D-1", "NOW"], 0.0);
        var perCrewLoads = _session?.GetCrewSevenDayLoads()
            ?? new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        var plantUnits = roster.Where(static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE).ToList();
        int plantTotal = plantUnits.Count;
        int plantNominal = plantUnits.Count(c =>
            c.Status == CrewOperationalStatus.NOMINAL
            && !_pendingCrewRestOrders.ContainsKey(c.CrewId));
        int plantWorking = plantUnits.Count(static c => c.Status is CrewOperationalStatus.WORKING or CrewOperationalStatus.EMERGENCY);
        int plantResting = plantUnits.Count(c =>
            c.Status == CrewOperationalStatus.CREW_REST
            || _pendingCrewRestOrders.ContainsKey(c.CrewId));
        int plantFatigued = plantUnits.Count(static c => c.Status == CrewOperationalStatus.FATIGUED);
        double avgStamina = plantTotal > 0 ? plantUnits.Average(static c => Math.Clamp(c.FatiguePct, 0.0, 100.0)) : 0.0;

        int activeContractors = roster.Count(static c =>
            c.ResourceType == DispatchResourceType.EXTERNAL_CONTRACTOR
            && c.Status is CrewOperationalStatus.WORKING or CrewOperationalStatus.EMERGENCY);
        int localEmgNominal = roster.Count(static c =>
            c.ResourceType == DispatchResourceType.EMERGENCY_SERVICES
            && !c.IsRemoteMutualAid
            && c.Status == CrewOperationalStatus.NOMINAL);
        int localEmgTotal = roster.Count(static c =>
            c.ResourceType == DispatchResourceType.EMERGENCY_SERVICES
            && !c.IsRemoteMutualAid);
        int activeEmergency = roster.Count(static c =>
            c.ResourceType == DispatchResourceType.EMERGENCY_SERVICES
            && !c.IsRemoteMutualAid
            && c.Status == CrewOperationalStatus.EMERGENCY) + work.RemoteEmergencyActiveCount;

        // Legacy summary properties preserved for existing ViewModel tests + tiered universal payroll line
        HeaderSummary = $"Plant Crews Ready: {plantNominal}/{plantTotal}  •  Local Emergency Units Ready: {localEmgNominal}/{localEmgTotal}  •  Remote Mutual Aid Deployed: {work.RemoteEmergencyActiveCount}";
        var postings = work.SafeOpenPositionPostings;
        int postingCount = postings.Count;
        int occupiedSlots = plantTotal + postingCount;
        double totalHourlyPayroll = plantUnits.Sum(static c => c.HourlyPayrollUsd > 0.0 ? c.HourlyPayrollUsd : CrewExperiencePolicy.GetBaseHourlyPayrollUsd(c.ExperienceTier));
        string recruitingSuffix = postingCount > 0 ? $" (+{postingCount} recruiting)" : string.Empty;
        PlantCapacityNote = $"Slots: {plantTotal}{recruitingSuffix}/{work.MaxHireablePlantCrews}  •  Payroll: ${totalHourlyPayroll:N0}/hr  •  Cash: ${snapshot.PlantBessGrid.CashBalanceUsd:N0}";
        CanHirePlantCrew = occupiedSlots < work.MaxHireablePlantCrews && work.MaxHireablePlantCrews > 0 && snapshot.PlantBessGrid.CashBalanceUsd >= 20_000.0;
        CanOpenPostPositionDialog = work.MaxHireablePlantCrews > 0 && occupiedSlots < work.MaxHireablePlantCrews;
        HireButtonToolTip = work.MaxHireablePlantCrews <= 0
            ? "Substation Tier 1 must be built before posting plant crew positions."
            : (occupiedSlots >= work.MaxHireablePlantCrews
                ? $"Workforce capacity reached ({plantTotal} active, {postingCount} recruiting / {work.MaxHireablePlantCrews} max)."
                : "Post an open position for Wind Technician I through Sr. Wind Technician (100% upfront escrow; 80% refund if cancelled before arrival).");
        CanDismissPlantCrew = plantTotal > 1 && plantUnits.Any(c =>
            c.Status is CrewOperationalStatus.NOMINAL or CrewOperationalStatus.FATIGUED
            && !_pendingCrewRestOrders.ContainsKey(c.CrewId));
        HireButtonLabel = occupiedSlots >= work.MaxHireablePlantCrews && work.MaxHireablePlantCrews > 0
            ? $"Slots Full ({occupiedSlots}/{work.MaxHireablePlantCrews})"
            : "Post Open Position...";

        // Reconcile pending post/cancel flags & build active Open Positions strip
        var activePostingIds = postings.Select(static p => p.PostingId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var activePostingUnitCodes = postings.Select(static p => p.ReservedUnitCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _pendingCancelPostings.RemoveWhere(id => !activePostingIds.Contains(id));
        _pendingOpenPositions.RemoveAll(p =>
            activePostingUnitCodes.Contains(p.ReservedUnitCode)
            || snapshot.Tick >= p.SubmittedTick + 3);

        var nextPostings = new List<OpenPositionCardItem>(postings.Count + _pendingOpenPositions.Count);
        foreach (var p in postings)
        {
            long remTicks = Math.Max(0, p.ArrivalTick - snapshot.Tick);
            int remDays = (int)(remTicks / 1440);
            int remHours = (int)((remTicks % 1440) / 60);
            string etaText = remDays > 0 ? $"{remDays}d {remHours}h" : $"{Math.Max(1, remHours)}h";
            double refund = CrewExperiencePolicy.ComputeCancelRefundUsd(p.EscrowedOnboardingUsd);
            double forfeit = Math.Round(p.EscrowedOnboardingUsd - refund, 2);
            bool pendingCancel = _pendingCancelPostings.Contains(p.PostingId);
            nextPostings.Add(new OpenPositionCardItem(
                PostingId: p.PostingId,
                ReservedUnitCode: p.ReservedUnitCode,
                TargetTitleDisplay: CrewExperiencePolicy.GetDisplayTitle(p.TargetTier),
                EscrowedOnboardingUsd: p.EscrowedOnboardingUsd,
                RefundUsd: refund,
                ForfeitUsd: forfeit,
                EscrowDisplay: $"Escrow: ${p.EscrowedOnboardingUsd:N0}",
                PayrollDisplay: $"${p.HourlyPayrollUsd:N0}/hr on arrival",
                EtaDisplay: $"ETA: {etaText}",
                IsPendingCancel: pendingCancel,
                CanCancelPosting: !pendingCancel));
        }
        foreach (var pending in _pendingOpenPositions)
        {
            double refund = CrewExperiencePolicy.ComputeCancelRefundUsd(pending.EscrowedOnboardingUsd);
            double forfeit = Math.Round(pending.EscrowedOnboardingUsd - refund, 2);
            nextPostings.Add(new OpenPositionCardItem(
                PostingId: $"PENDING-{pending.ReservedUnitCode}",
                ReservedUnitCode: pending.ReservedUnitCode,
                TargetTitleDisplay: CrewExperiencePolicy.GetDisplayTitle(pending.TargetTier),
                EscrowedOnboardingUsd: pending.EscrowedOnboardingUsd,
                RefundUsd: refund,
                ForfeitUsd: forfeit,
                EscrowDisplay: $"Escrow: ${pending.EscrowedOnboardingUsd:N0}",
                PayrollDisplay: $"${pending.HourlyPayrollUsd:N0}/hr on arrival",
                EtaDisplay: $"ETA: {pending.LeadTimeDisplay} (Posting...)",
                IsPendingCancel: false,
                CanCancelPosting: false));
        }
        SyncInPlace(OpenPositions, nextPostings);
        OpenPositionsVisibility = OpenPositions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        OpenPositionsHeader = $"OPEN POSITIONS RECRUITING ({OpenPositions.Count})";

        int falseCalls = work.FalseEmergencyDispatchDays?.Count ?? 0;
        int oshaViolations = work.OshaProceduralViolationDays?.Count ?? 0;
        string oshaSuffix = oshaViolations > 0
            ? $"  •  OSHA Procedural LOTO Citations (30d): {oshaViolations}"
            : string.Empty;
        EmergencyFalseCallSummary = (falseCalls == 0
            ? "Public Emergency Services Record (30d): Clean (0 unfounded dispatches)"
            : $"Public Emergency Services Record (30d): {falseCalls} unfounded dispatch(es) logged. Repeat unfounded dispatches incur municipal fines.") + oshaSuffix;

        // Variant A Tile 1: Plant Readiness & Avg Stamina (ui-style-guide §4.2: neutral outer card borders)
        PlantReadyHeroDisplay = $"{plantNominal} / {plantTotal} READY";
        PlantReadySubDisplay = $"{plantWorking} Working • {plantResting} Resting • {plantFatigued} Fatigued";
        AvgStaminaBadgeText = $"AVG {Math.Round(avgStamina):F0}%";
        (AvgStaminaBadgeBrush, AvgStaminaBadgeBg) = avgStamina < 35.0
            ? (EmergencyBrush, EmergencyBg)
            : (avgStamina < 60.0 ? (FatiguedBrush, FatiguedBg) : (NominalBrush, NominalBg));
        ReadinessCardBorderBrush = NeutralBorder;

        // Variant A Tile 2: Rolling 7-Day Crew Load
        double rollingLoad = plantSummary.Rolling7DayLoadPct;
        var (loadLabel, loadBrush, loadBg, _) = ClassifyLoad(rollingLoad);
        Load7DayHeroDisplay = $"{Math.Round(rollingLoad):F0}%";
        Load7DayBadgeText = loadLabel;
        Load7DayBadgeBrush = loadBrush;
        Load7DayBadgeBg = loadBg;
        Load7DayCardBorderBrush = NeutralBorder;

        var nextBars = new List<SevenDayBarItem>(7);
        for (int i = 0; i < plantSummary.Daily7DayLoadPct.Count; i++)
        {
            double dayPct = plantSummary.Daily7DayLoadPct[i];
            string dayLbl = i < plantSummary.Daily7DayLabels.Count ? plantSummary.Daily7DayLabels[i] : $"D-{6 - i}";
            string shortLbl = dayLbl.StartsWith("D-", StringComparison.Ordinal) ? dayLbl[2..] : dayLbl;
            var (_, barBrush, _, _) = ClassifyLoad(dayPct);
            double barHeight = Math.Max(3.0, Math.Round(dayPct * 0.24, 1));
            nextBars.Add(new SevenDayBarItem(shortLbl, dayPct, barHeight, barBrush, $"{dayLbl}: {dayPct:F0}% active utilization"));
        }
        SyncInPlace(SevenDayLoadBars, nextBars);

        // Variant A Tile 3: Active Dispatches & Queue
        int totalActive = plantWorking + activeContractors + activeEmergency;
        ActiveDispatchesHeroDisplay = $"{totalActive} ACTIVE";
        ActiveDispatchesSubDisplay = $"{plantWorking} Plant • {activeContractors} Contractor • {activeEmergency} 911";
        QueuedBadgeText = $"{queuedCount} QUEUED";
        (QueuedBadgeBrush, QueuedBadgeBg) = queuedCount > 0
            ? (FatiguedBrush, FatiguedBg)
            : (UnavailableBrush, UnavailableBg);
        DispatchesCardBorderBrush = NeutralBorder;

        // Variant A Tile 4: 30-Day 911, OSHA & Fines Total
        int totalCitations = falseCalls + oshaViolations;
        RecordHeroDisplay = totalCitations == 0 ? "0 CITATIONS" : $"{totalCitations} LOGGED";
        RecordSubDisplay = $"{falseCalls} False 911 • {oshaViolations} OSHA LOTO";
        RecordCardBorderBrush = NeutralBorder;
        if (oshaViolations > 0)
        {
            RecordBadgeText = "OSHA ALERT";
            RecordBadgeBrush = EmergencyBrush;
            RecordBadgeBg = EmergencyBg;
        }
        else if (falseCalls > 0)
        {
            RecordBadgeText = "WARNING";
            RecordBadgeBrush = FatiguedBrush;
            RecordBadgeBg = FatiguedBg;
        }
        else
        {
            RecordBadgeText = "CLEAN";
            RecordBadgeBrush = NominalBrush;
            RecordBadgeBg = NominalBg;
        }

        double finesUsd = plantSummary.AuthorityFinesTotalUsd;
        FinesTotalDisplay = $"${finesUsd:N0}";
        FinesTotalBrush = finesUsd > 0.0
            ? (oshaViolations > 0 ? EmergencyBrush : FatiguedBrush)
            : MutedTextBrush;

        // Build row items across all 4 collections
        var nextPlant = new List<CrewResourceCardItem>();
        var nextContractors = new List<CrewResourceCardItem>();
        var nextLocalEmg = new List<CrewResourceCardItem>();
        var nextRemote = new List<CrewResourceCardItem>();

        foreach (var crew in roster)
        {
            bool isPendingRest = _pendingCrewRestOrders.ContainsKey(crew.CrewId);
            activeWoByCrewId.TryGetValue(crew.CrewId, out var activeWo);
            if (crew.IsRemoteMutualAid && activeWo is null) activeWo = activeRemoteWo;
            double? crewLoad = perCrewLoads.TryGetValue(crew.CrewId, out double loadVal) ? loadVal : null;

            var card = BuildCard(crew, roadMult, work.RemoteEmergencyActiveCount, isPendingRest, activeWo, crewLoad);
            if (crew.ResourceType == DispatchResourceType.PLANT_WORKFORCE)
            {
                nextPlant.Add(card);
            }
            else if (crew.ResourceType == DispatchResourceType.EXTERNAL_CONTRACTOR)
            {
                nextContractors.Add(card);
            }
            else if (crew.IsRemoteMutualAid)
            {
                nextRemote.Add(card);
            }
            else
            {
                nextLocalEmg.Add(card);
            }
        }

        SyncInPlace(PlantCrews, nextPlant);
        SyncInPlace(ExternalContractors, nextContractors);
        SyncInPlace(LocalEmergencyUnits, nextLocalEmg);
        SyncInPlace(RemoteMutualAidUnits, nextRemote);

        PlantTabHeader = $"Plant Field Crews ({PlantCrews.Count})";
        ContractorTabHeader = $"External Contractors ({ExternalContractors.Count})";
        EmergencyTabHeader = isOffshore
            ? $"Emergency Services (911 / USCG) ({LocalEmergencyUnits.Count})"
            : $"Emergency Services (911) ({LocalEmergencyUnits.Count})";
        EmergencyBannerTitle = isOffshore
            ? "LOCAL & COASTAL EMERGENCY SERVICES (911 / USCG)"
            : "LOCAL EMERGENCY SERVICES (POLICE / FIRE / EMS / SAR)";

        // Update pinned Regional Mutual Aid strip (no "Capacity: UNLIMITED")
        var ma = RemoteMutualAidUnits.FirstOrDefault();
        RemoteMutualAidCard = ma;
        if (ma is not null)
        {
            MutualAidUnitCode = ma.UnitCode;
            MutualAidDisplayName = ma.DisplayName;
            MutualAidStation = ma.HomeStation;
            MutualAidMetrics = $"Next ETA: {ma.LiveEtaDisplay}  •  Active Deployed: {work.RemoteEmergencyActiveCount}";
            MutualAidActiveWorkOrderId = ma.ActiveWorkOrderId;
            MutualAidActiveWoVisibility = ma.ActiveWorkOrderVisibility;
        }

        RefreshPlantFilter();
        RefreshContractorFilter();
        RefreshEmergencyFilter();
    }

    public static (string Label, Brush TextBrush, Brush BgBrush, Brush CardBorderBrush) ClassifyLoad(double pct)
    {
        if (pct >= 85.0) return ("OVERWORKED", EmergencyBrush, EmergencyBg, EmergencyBrush);
        if (pct >= 75.0) return ("HIGH LOAD", FatiguedBrush, FatiguedBg, FatiguedBrush);
        if (pct >= 40.0) return ("BALANCED", NominalBrush, NominalBg, NeutralBorder);
        return ("UNDERUTILIZED", WorkingBrush, WorkingBg, NeutralBorder);
    }

    private void RefreshPlantFilter()
    {
        string q = _plantSearchText.Trim();
        var matches = PlantCrews.Where(c =>
        {
            if (_plantAvailableOnly && c.StatusLabel != "NOMINAL") return false;
            if (_plantLowStaminaOnly && c.FatiguePct >= 50.0) return false;
            if (q.Length > 0 && !MatchesSearch(c, q)) return false;
            return true;
        }).ToList();

        SyncInPlace(FilteredPlantCrews, matches);
        PlantShowingText = $"Showing {matches.Count} / {PlantCrews.Count}";
        PlantEmptyVisibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshContractorFilter()
    {
        string q = _contractorSearchText.Trim();
        var matches = ExternalContractors.Where(c =>
        {
            if (_contractorAvailableOnly && c.StatusLabel != "NOMINAL") return false;
            if (q.Length > 0 && !MatchesSearch(c, q)) return false;
            return true;
        }).ToList();

        SyncInPlace(FilteredContractors, matches);
        ContractorShowingText = $"Showing {matches.Count} / {ExternalContractors.Count}";
        ContractorEmptyVisibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshEmergencyFilter()
    {
        string q = _emergencySearchText.Trim();
        var matches = LocalEmergencyUnits.Where(c =>
        {
            if (_emergencyAvailableOnly && c.StatusLabel != "NOMINAL") return false;
            if (_emergencyAgencyFilter != "ALL" && !string.Equals(c.AgencyLabel, _emergencyAgencyFilter, StringComparison.OrdinalIgnoreCase)) return false;
            if (q.Length > 0 && !MatchesSearch(c, q)) return false;
            return true;
        }).ToList();

        SyncInPlace(FilteredEmergencyUnits, matches);
        EmergencyShowingText = $"Showing {matches.Count} / {LocalEmergencyUnits.Count}";
        EmergencyEmptyVisibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static bool MatchesSearch(CrewResourceCardItem c, string q) =>
        c.UnitCode.Contains(q, StringComparison.OrdinalIgnoreCase)
        || c.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)
        || c.DefaultDisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)
        || c.StatusLabel.Contains(q, StringComparison.OrdinalIgnoreCase)
        || c.HomeStation.Contains(q, StringComparison.OrdinalIgnoreCase)
        || c.AssignmentTextDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
        || c.AgencyLabel.Contains(q, StringComparison.OrdinalIgnoreCase)
        || (!string.IsNullOrWhiteSpace(c.ActiveWorkOrderId) && c.ActiveWorkOrderId.Contains(q, StringComparison.OrdinalIgnoreCase));

    private static CrewResourceCardItem BuildCard(
        CrewUnitState crew,
        double roadMult,
        int remoteActiveCount,
        bool isPendingRest,
        WorkOrderRecord? activeWo,
        double? sevenDayLoad)
    {
        bool isCrewRest = crew.Status == CrewOperationalStatus.CREW_REST || isPendingRest;
        bool isPlantCrew = crew.ResourceType == DispatchResourceType.PLANT_WORKFORCE;
        bool isContractor = crew.ResourceType == DispatchResourceType.EXTERNAL_CONTRACTOR;

        var (label, brush, bg, cardBg, border, detailsOpacity) = isCrewRest
            ? ("CREW REST", UnavailableBrush, UnavailableBg, RestCardBg, RestCardBorder, 0.78)
            : crew.Status switch
            {
                CrewOperationalStatus.WORKING => ("WORKING", WorkingBrush, WorkingBg, DefaultCardBg, WorkingBrush, 1.0),
                CrewOperationalStatus.EMERGENCY => ("EMERGENCY", EmergencyBrush, EmergencyBg, DefaultCardBg, EmergencyBrush, 1.0),
                CrewOperationalStatus.FATIGUED => ("FATIGUED", FatiguedBrush, FatiguedBg, DefaultCardBg, FatiguedBrush, 1.0),
                CrewOperationalStatus.UNAVAILABLE => ("UNAVAILABLE", UnavailableBrush, UnavailableBg, DefaultCardBg, UnavailableBrush, 0.85),
                _ => ("NOMINAL", NominalBrush, NominalBg, DefaultCardBg, NeutralBorder, 1.0)
            };

        string groupLabel = crew.ResourceType switch
        {
            DispatchResourceType.PLANT_WORKFORCE => "PLANT WORKFORCE",
            DispatchResourceType.EXTERNAL_CONTRACTOR => "EXTERNAL CONTRACTOR",
            _ => crew.IsRemoteMutualAid ? "REMOTE MUTUAL AID" : $"{crew.EmergencyAgency} (LOCAL)"
        };

        string agencyLabel = crew.ResourceType == DispatchResourceType.EMERGENCY_SERVICES
            ? (crew.IsRemoteMutualAid ? "MUTUAL AID" : crew.EmergencyAgency.ToString())
            : string.Empty;

        Brush agencyBrush = crew.EmergencyAgency switch
        {
            EmergencyAgencyType.FIRE => EmergencyBrush,
            EmergencyAgencyType.POLICE => WorkingBrush,
            EmergencyAgencyType.EMS => NominalBrush,
            EmergencyAgencyType.SAR => FatiguedBrush,
            _ => FatiguedBrush
        };

        Brush unitCodeBrush = crew.ResourceType switch
        {
            DispatchResourceType.PLANT_WORKFORCE => NominalBrush,
            DispatchResourceType.EXTERNAL_CONTRACTOR => WorkingBrush,
            _ => agencyBrush
        };

        int effectiveEta = crew.IsRemoteMutualAid
            ? DispatchPricingPolicy.ComputeRemoteMutualAidEtaMin(remoteActiveCount, roadMult)
            : (crew.EmergencyRole == EmergencyUnitRole.SAR_AERIAL_HELICOPTER
                ? crew.BaseEtaMin
                : Math.Max(5, (int)Math.Round(crew.BaseEtaMin * Math.Max(1.0, roadMult))));

        // Removed "Capacity: UNLIMITED" from Remote Mutual Aid per BL-087 design lock-in.
        string stationLine = crew.IsRemoteMutualAid
            ? $"Station: {crew.HomeStation}  |  Next Unit ETA: ~{effectiveEta} min (Active: {remoteActiveCount})"
            : $"Station: {crew.HomeStation}  |  Live ETA: ~{effectiveEta} min  |  Wind Limit: {crew.WeatherWindLimitMps:F0} m/s";

        int restRemainingMin = crew.Status == CrewOperationalStatus.CREW_REST
            ? Math.Max(0, crew.CooldownTicksRemaining)
            : (isPendingRest ? 1440 : 0);

        string taskLine;
        string restCountdownLine = string.Empty;
        Visibility restCountdownVisibility = Visibility.Collapsed;

        if (isCrewRest)
        {
            string hhmm = FormatHoursMinutes(restRemainingMin);
            if (isContractor)
            {
                taskLine = crew.FatiguePct >= 99.95
                    ? "Automatic Contractor Crew Rest: 100% Rested (holding until 12h rest expires)"
                    : "Automatic Contractor Crew Rest: Unavailable for all tasks and emergencies";
            }
            else
            {
                taskLine = isPendingRest && crew.Status != CrewOperationalStatus.CREW_REST
                    ? "Crew Rest Ordered: Mandatory 24h off-duty rest starting..."
                    : (crew.FatiguePct >= 99.95
                        ? "Mandatory Crew Rest: 100% Rested (holding until 24h rest expires)"
                        : "Mandatory Crew Rest: Unavailable for all tasks and emergencies");
            }
            restCountdownLine = $"REST COUNTDOWN: {hhmm} remaining  •  Unavailable for all dispatches (even emergencies)";
            restCountdownVisibility = Visibility.Visible;
        }
        else
        {
            taskLine = string.IsNullOrWhiteSpace(crew.CurrentTaskSummary)
                ? (crew.Status == CrewOperationalStatus.NOMINAL ? "Standby: Available for dispatch" : $"Status: {label}")
                : crew.CurrentTaskSummary;
        }

        double staminaPct = Math.Clamp(crew.FatiguePct, 0.0, 100.0);
        Brush staminaBarBrush = isCrewRest
            ? UnavailableBrush
            : (staminaPct < 20.0 ? EmergencyBrush : (staminaPct < 50.0 ? FatiguedBrush : NominalBrush));

        string fatigueLine;
        Visibility showFatigueBar;
        Visibility showFatigueLine = Visibility.Visible;
        if (crew.ResourceType == DispatchResourceType.EMERGENCY_SERVICES)
        {
            showFatigueBar = Visibility.Collapsed;
            if (crew.CooldownTicksRemaining > 0)
            {
                fatigueLine = $"Station Turnaround / Restock: ~{crew.CooldownTicksRemaining} min remaining";
            }
            else if (crew.IsRemoteMutualAid)
            {
                fatigueLine = string.Empty;
                showFatigueLine = Visibility.Collapsed;
            }
            else
            {
                fatigueLine = "Public Emergency Unit (Municipal / Regional Response)";
            }
        }
        else if (isCrewRest)
        {
            showFatigueBar = Visibility.Visible;
            if (isContractor)
            {
                fatigueLine = staminaPct >= 99.95
                    ? "Crew Stamina / Rest: 100% (Fully Rested)  •  10x Recovery (+50% / 12h)  •  Holding full 12h"
                    : $"Crew Stamina / Rest: {staminaPct:F1}%  •  10x Contractor Rest Recovery (+50% / 12h)";
            }
            else
            {
                fatigueLine = staminaPct >= 99.95
                    ? "Crew Stamina / Rest: 100% (Fully Rested)  •  5x Recovery (+50% / 24h)  •  Holding full 24h"
                    : $"Crew Stamina / Rest: {staminaPct:F1}%  •  5x Mandatory Rest Recovery (+50% / 24h)";
            }
        }
        else
        {
            showFatigueBar = Visibility.Visible;
            string thresholdHint = isContractor
                ? "Auto 12h Rest <= 10%"
                : "Auto 24h Rest < 10%";
            string standbyRateHint = isContractor
                ? "+50% / 2 days (2.5x)"
                : "+50% / 5 days";
            fatigueLine = crew.CooldownTicksRemaining > 0
                ? $"Crew Stamina / Rest: {staminaPct:F1}%  •  Cool-Down Remaining: {FormatHoursMinutes(crew.CooldownTicksRemaining)} ({crew.CooldownTicksRemaining} min)"
                : $"Crew Stamina / Rest: {staminaPct:F1}% ({thresholdHint})  •  Standby Recovery: {standbyRateHint}";
        }

        bool canOrderRest = isPlantCrew
            && !isCrewRest
            && crew.Status is CrewOperationalStatus.NOMINAL or CrewOperationalStatus.FATIGUED;
        string restBtnLabel = isCrewRest ? "RESTING" : "CREW REST";
        string restTooltip = canOrderRest
            ? "Order mandatory 24-hour crew rest (5x stamina recovery; unavailable for all dispatches)."
            : (isCrewRest
                ? "Crew rest disabled while crew is already on mandatory 24-hour rest."
                : "Crew rest disabled while crew is assigned to an active work order.");

        string? activeWoId = !isCrewRest
            ? (activeWo?.WorkOrderId ?? crew.AssignedWorkOrderId)
            : null;
        bool isEmergencyWo = crew.Status == CrewOperationalStatus.EMERGENCY
            || (activeWo is not null && (activeWo.Priority == DispatchPriority.EMERGENCY || activeWo.ResourceType == DispatchResourceType.EMERGENCY_SERVICES));
        Visibility woVisibility = !string.IsNullOrWhiteSpace(activeWoId) ? Visibility.Visible : Visibility.Collapsed;

        string assignmentText;
        Brush assignmentBrush;
        if (crew.ResourceType == DispatchResourceType.EMERGENCY_SERVICES && !crew.IsRemoteMutualAid)
        {
            if (crew.Status == CrewOperationalStatus.NOMINAL)
            {
                assignmentText = crew.HomeStation;
                assignmentBrush = MutedTextBrush;
            }
            else if (crew.CooldownTicksRemaining > 0 && string.IsNullOrWhiteSpace(activeWoId))
            {
                assignmentText = $"Turnaround: ~{crew.CooldownTicksRemaining} min • {crew.HomeStation}";
                assignmentBrush = PrimaryTextBrush;
            }
            else
            {
                assignmentText = StripWoPrefix(taskLine, activeWoId);
                assignmentBrush = PrimaryTextBrush;
            }
        }
        else if (isCrewRest)
        {
            assignmentText = isPendingRest && crew.Status != CrewOperationalStatus.CREW_REST
                ? "Crew Rest Ordered: Starting 24h rest..."
                : (isContractor
                    ? $"Auto 12h Rest: {FormatHoursMinutes(restRemainingMin)} remaining"
                    : "Mandatory 24h Crew Rest (5x recovery)");
            assignmentBrush = MutedTextBrush;
        }
        else if (crew.Status == CrewOperationalStatus.NOMINAL)
        {
            assignmentText = "Standby: Available for dispatch";
            assignmentBrush = MutedTextBrush;
        }
        else
        {
            assignmentText = StripWoPrefix(taskLine, activeWoId);
            assignmentBrush = PrimaryTextBrush;
        }

        string liveEtaDisplay = $"~{effectiveEta} min";
        string etaOrRestDisplay = isCrewRest ? FormatHoursMinutes(restRemainingMin) : liveEtaDisplay;
        string loadDisplay = sevenDayLoad.HasValue ? $"{Math.Round(sevenDayLoad.Value):F0}%" : "--";
        Brush loadBrush = sevenDayLoad.HasValue ? ClassifyLoad(sevenDayLoad.Value).TextBrush : MutedTextBrush;

        string jobTitleDisplay = isPlantCrew
            ? CrewExperiencePolicy.GetDisplayTitle(crew.ExperienceTier)
            : (CrewExperiencePolicy.IsContractWindTech(crew.CrewId) ? "Tier III Contractor" : string.Empty);
        string shortTitleDisplay = isPlantCrew
            ? CrewExperiencePolicy.GetShortTitle(crew.ExperienceTier)
            : (CrewExperiencePolicy.IsContractWindTech(crew.CrewId) ? "Tech III" : string.Empty);
        string hourlyPayrollDisplay = isPlantCrew
            ? $"${(crew.HourlyPayrollUsd > 0.0 ? crew.HourlyPayrollUsd : CrewExperiencePolicy.GetBaseHourlyPayrollUsd(crew.ExperienceTier)):N0}/hr"
            : string.Empty;
        string readinessDisplay = isPlantCrew
            ? CrewExperiencePolicy.GetReadinessLabel(crew.ReadinessStage)
            : string.Empty;
        string readinessToolTip = isPlantCrew
            ? CrewExperiencePolicy.GetReadinessToolTip(crew.ExperienceTier, crew.ReadinessStage)
            : string.Empty;

        return new CrewResourceCardItem(
            CrewId: crew.CrewId,
            DisplayName: crew.EffectiveDisplayName,
            ResourceGroupLabel: groupLabel,
            StatusLabel: label,
            StatusBrush: brush,
            StatusBadgeBg: bg,
            CardBackgroundBrush: cardBg,
            CardBorderBrush: border,
            CardDetailsOpacity: detailsOpacity,
            StationAndEtaDisplay: stationLine,
            TaskSummaryDisplay: taskLine,
            RestCountdownDisplay: restCountdownLine,
            RestCountdownVisibility: restCountdownVisibility,
            FatigueAndCooldownDisplay: fatigueLine,
            FatiguePct: staminaPct,
            StaminaBarBrush: staminaBarBrush,
            FatigueBarVisibility: showFatigueBar,
            CrewRestButtonVisibility: isPlantCrew ? Visibility.Visible : Visibility.Collapsed,
            CanOrderCrewRest: canOrderRest,
            CrewRestButtonLabel: restBtnLabel,
            FatigueAndCooldownVisibility: showFatigueLine,
            UnitCode: crew.EffectiveUnitCode,
            DefaultDisplayName: crew.DisplayName,
            CustomName: crew.CustomName,
            IsPlantWorkforce: isPlantCrew,
            IsRemoteMutualAid: crew.IsRemoteMutualAid,
            AgencyLabel: agencyLabel,
            AgencyBrush: agencyBrush,
            HomeStation: crew.HomeStation,
            LiveEtaDisplay: liveEtaDisplay,
            EtaOrRestDisplay: etaOrRestDisplay,
            WindLimitDisplay: $"{crew.WeatherWindLimitMps:F1} m/s",
            StaminaPctDisplay: $"{staminaPct:F0}%",
            SevenDayLoadDisplay: loadDisplay,
            SevenDayLoadBrush: loadBrush,
            ActiveWorkOrderId: activeWoId,
            IsEmergencyWorkOrder: isEmergencyWo,
            ActiveWorkOrderVisibility: woVisibility,
            AssignmentTextDisplay: assignmentText,
            AssignmentTextBrush: assignmentBrush,
            CrewRestTooltip: restTooltip,
            IsPendingCrewRest: isPendingRest,
            UnitCodeBrush: unitCodeBrush,
            JobTitleDisplay: jobTitleDisplay,
            ShortTitleDisplay: shortTitleDisplay,
            HourlyPayrollDisplay: hourlyPayrollDisplay,
            ReadinessDisplay: readinessDisplay,
            ReadinessToolTip: readinessToolTip);
    }

    private static string StripWoPrefix(string summary, string? woId)
    {
        if (string.IsNullOrWhiteSpace(summary) || string.IsNullOrWhiteSpace(woId)) return summary;
        string trimmed = summary.Trim();
        if (trimmed.StartsWith(woId, StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[woId.Length..].TrimStart(' ', '-', ':', '•', '|');
        }
        return string.IsNullOrWhiteSpace(trimmed) ? summary : trimmed;
    }

    private static string FormatHoursMinutes(int totalMinutes)
    {
        int clamped = Math.Max(0, totalMinutes);
        int hours = clamped / 60;
        int mins = clamped % 60;
        return $"{hours:D2}h {mins:D2}m";
    }

    private static void SyncInPlace<T>(ObservableCollection<T> target, IReadOnlyList<T> next) =>
        Helpers.ObservableCollectionSync.SyncInPlace(target, next);

    private static SolidColorBrush Freeze(Color color) => ScadaThemePalette.Freeze(color);
}
