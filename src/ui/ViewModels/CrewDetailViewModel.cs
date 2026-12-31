using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.UI.Helpers;
using WindPark.Contracts.Runtime;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public sealed record CrewJobHistoryRowItem(
    string CompletedDisplay,
    string WorkOrderId,
    string TargetEntityId,
    string Description,
    string PriorityDisplay,
    Brush PriorityBrush,
    string DurationDisplay,
    string CostDisplay,
    Brush CostBrush,
    string OutcomeDisplay,
    Brush OutcomeBrush,
    CrewJobOutcome RawOutcome);

public sealed class CrewDetailViewModel : ObservableBase
{
    private static Brush NominalBrush => ScadaThemeManager.CurrentPalette.AccentNominal;
    private static Brush NominalBg => ScadaThemeManager.CurrentPalette.AccentNomBg;
    private static Brush WorkingBrush => ScadaThemeManager.CurrentPalette.AccentInfo;
    private static Brush WorkingBg => ScadaThemeManager.CurrentPalette.AccentInfoBg;
    private static Brush EmergencyBrush => ScadaThemeManager.CurrentPalette.AccentCrit;
    private static Brush EmergencyBg => ScadaThemeManager.CurrentPalette.AccentCritBg;
    private static Brush WarningBrush => ScadaThemeManager.CurrentPalette.AccentWarn;
    private static Brush WarningBg => ScadaThemeManager.CurrentPalette.AccentWarnBg;
    private static Brush GreyBrush => ScadaThemeManager.CurrentPalette.AccentLoto;
    private static Brush GreyBg => ScadaThemeManager.CurrentPalette.AccentLotoBg;
    private static Brush NeutralBorder => ScadaThemeManager.CurrentPalette.BorderMinor;
    private static Brush PrimaryTextBrush => ScadaThemeManager.CurrentPalette.TextPrimary;
    private static Brush MutedTextBrush => ScadaThemeManager.CurrentPalette.TextMuted;

    private readonly ISimulationSessionHost _session;
    private readonly string _crewId;
    private readonly List<CrewJobHistoryRowItem> _allHistoryRows = new();

    private ScadaSnapshot _lastSnapshot;
    private bool _isEditingCustomName;
    private string _customNameDraft = string.Empty;
    private bool _hasPendingCustomName;
    private string? _pendingCustomName;
    private long _pendingRestTick = -1;

    private string _windowTitle = "WindPark SCADA - Crew Detail & Job History";
    private string _headerPrefix = "CREW PLT-01 // ";
    private string _customNameDisplay = "Plant Field Crew Alpha";
    private string _headerSubtitle = string.Empty;
    private Brush _headerBorderBrush = NeutralBorder;
    private string _typeBadgeText = "PLANT FIELD CREW";
    private Brush _typeBadgeBrush = NominalBrush;
    private Brush _typeBadgeBg = NominalBg;
    private string _statusBadgeText = "NOMINAL";
    private Brush _statusBadgeBrush = NominalBrush;
    private Brush _statusBadgeBg = NominalBg;
    private bool _canRenameCrew;

    private string _taskSummaryDisplay = "Standby: Available for dispatch";
    private string _restCountdownDisplay = string.Empty;
    private Visibility _restCountdownVisibility = Visibility.Collapsed;
    private string? _activeWorkOrderId;
    private bool _isEmergencyWorkOrder;
    private Visibility _activeWorkOrderVisibility = Visibility.Collapsed;
    private string _openWorkOrderButtonLabel = "Open Active Work Order...";

    private Visibility _orderRestButtonVisibility = Visibility.Collapsed;
    private bool _canOrderCrewRest;
    private bool _isPendingCrewRest;
    private string _orderRestButtonLabel = "Order 24h Crew Rest";
    private string _orderRestTooltip = string.Empty;

    private Visibility _staminaBlockVisibility = Visibility.Visible;
    private double _staminaPct = 100.0;
    private string _staminaPctDisplay = "100.0%";
    private Brush _staminaBarBrush = NominalBrush;
    private string _staminaRuleDisplay = string.Empty;

    private string _completedJobsDisplay = "0";
    private string _emergencyResponsesDisplay = "0";
    private string _totalFieldHoursDisplay = "0.0h";
    private string _fourthMetricLabel = "7-DAY INDIVIDUAL LOAD";
    private string _fourthMetricValue = "0%";
    private Brush _fourthMetricValueBrush = WorkingBrush;
    private Visibility _sevenDayBarsVisibility = Visibility.Visible;
    private Visibility _emergencyEtaNoteVisibility = Visibility.Collapsed;
    private string _emergencyEtaNote = string.Empty;

    private string _spendCardLabel = "CUMULATIVE CREW FINANCIAL SPEND (CAREER)";
    private string _spendBreakdownDisplay = string.Empty;
    private string _spendTotalDisplay = "$0";
    private Brush _spendTotalBrush = PrimaryTextBrush;
    private string _spendSubDisplay = string.Empty;
    private Brush _spendCardBorderBrush = NeutralBorder;

    private int _selectedOutcomeFilterIndex; // 0 = All, 1 = Completed, 2 = Aborted / Failed
    private string _historyShowingDisplay = "Showing 0 / 0";
    private Visibility _historyEmptyVisibility = Visibility.Visible;
    private string _footerStatusMessage = string.Empty;
    private string _jobTitleDisplay = string.Empty;
    private string _hourlyPayrollDisplay = string.Empty;
    private string _readinessDisplay = string.Empty;
    private string _readinessToolTip = string.Empty;
    private Visibility _tierMetaVisibility = Visibility.Collapsed;

    public CrewDetailViewModel(ISimulationSessionHost session, string crewId)
    {
        _session = session;
        _crewId = crewId;
        _lastSnapshot = session.CurrentSnapshot;
        ApplySnapshot(_lastSnapshot);
    }

    public string CrewId => _crewId;
    public ObservableCollection<SevenDayBarItem> IndividualSevenDayBars { get; } = new();
    public ObservableCollection<CrewJobHistoryRowItem> FilteredJobHistory { get; } = new();

    public string WindowTitle { get => _windowTitle; private set => SetProperty(ref _windowTitle, value); }
    public string HeaderPrefix { get => _headerPrefix; private set => SetProperty(ref _headerPrefix, value); }
    public string CustomNameDisplay { get => _customNameDisplay; private set => SetProperty(ref _customNameDisplay, value); }
    public string HeaderSubtitle { get => _headerSubtitle; private set => SetProperty(ref _headerSubtitle, value); }
    public Brush HeaderBorderBrush { get => _headerBorderBrush; private set => SetProperty(ref _headerBorderBrush, value); }
    public string TypeBadgeText { get => _typeBadgeText; private set => SetProperty(ref _typeBadgeText, value); }
    public Brush TypeBadgeBrush { get => _typeBadgeBrush; private set => SetProperty(ref _typeBadgeBrush, value); }
    public Brush TypeBadgeBg { get => _typeBadgeBg; private set => SetProperty(ref _typeBadgeBg, value); }
    public string StatusBadgeText { get => _statusBadgeText; private set => SetProperty(ref _statusBadgeText, value); }
    public Brush StatusBadgeBrush { get => _statusBadgeBrush; private set => SetProperty(ref _statusBadgeBrush, value); }
    public Brush StatusBadgeBg { get => _statusBadgeBg; private set => SetProperty(ref _statusBadgeBg, value); }

    public bool IsEditingCustomName
    {
        get => _isEditingCustomName;
        private set
        {
            if (SetProperty(ref _isEditingCustomName, value))
            {
                OnPropertyChanged(nameof(RenameReadVisibility));
                OnPropertyChanged(nameof(RenameEditVisibility));
                OnPropertyChanged(nameof(RenameButtonVisibility));
            }
        }
    }

    public string CustomNameDraft { get => _customNameDraft; set => SetProperty(ref _customNameDraft, value); }
    public Visibility RenameReadVisibility => _isEditingCustomName ? Visibility.Collapsed : Visibility.Visible;
    public Visibility RenameEditVisibility => _isEditingCustomName && _canRenameCrew ? Visibility.Visible : Visibility.Collapsed;
    public Visibility RenameButtonVisibility => !_isEditingCustomName && _canRenameCrew ? Visibility.Visible : Visibility.Collapsed;

    public string TaskSummaryDisplay { get => _taskSummaryDisplay; private set => SetProperty(ref _taskSummaryDisplay, value); }
    public string RestCountdownDisplay { get => _restCountdownDisplay; private set => SetProperty(ref _restCountdownDisplay, value); }
    public Visibility RestCountdownVisibility { get => _restCountdownVisibility; private set => SetProperty(ref _restCountdownVisibility, value); }
    public string? ActiveWorkOrderId { get => _activeWorkOrderId; private set => SetProperty(ref _activeWorkOrderId, value); }
    public bool IsEmergencyWorkOrder { get => _isEmergencyWorkOrder; private set => SetProperty(ref _isEmergencyWorkOrder, value); }
    public Visibility ActiveWorkOrderVisibility { get => _activeWorkOrderVisibility; private set => SetProperty(ref _activeWorkOrderVisibility, value); }
    public string OpenWorkOrderButtonLabel { get => _openWorkOrderButtonLabel; private set => SetProperty(ref _openWorkOrderButtonLabel, value); }

    public Visibility OrderRestButtonVisibility { get => _orderRestButtonVisibility; private set => SetProperty(ref _orderRestButtonVisibility, value); }
    public bool CanOrderCrewRest { get => _canOrderCrewRest; private set => SetProperty(ref _canOrderCrewRest, value); }
    public bool IsPendingCrewRest
    {
        get => _isPendingCrewRest;
        private set
        {
            if (SetProperty(ref _isPendingCrewRest, value))
            {
                OnPropertyChanged(nameof(OrderRestActionState));
            }
        }
    }
    public ActionButtonLifecycleState OrderRestActionState => _isPendingCrewRest
        ? ActionButtonLifecycleState.EXECUTING
        : ActionButtonLifecycleState.IDLE;
    public string OrderRestButtonLabel { get => _orderRestButtonLabel; private set => SetProperty(ref _orderRestButtonLabel, value); }
    public string OrderRestTooltip { get => _orderRestTooltip; private set => SetProperty(ref _orderRestTooltip, value); }

    public Visibility StaminaBlockVisibility { get => _staminaBlockVisibility; private set => SetProperty(ref _staminaBlockVisibility, value); }
    public double StaminaPct { get => _staminaPct; private set => SetProperty(ref _staminaPct, value); }
    public string StaminaPctDisplay { get => _staminaPctDisplay; private set => SetProperty(ref _staminaPctDisplay, value); }
    public Brush StaminaBarBrush { get => _staminaBarBrush; private set => SetProperty(ref _staminaBarBrush, value); }
    public string StaminaRuleDisplay { get => _staminaRuleDisplay; private set => SetProperty(ref _staminaRuleDisplay, value); }

    public string CompletedJobsDisplay { get => _completedJobsDisplay; private set => SetProperty(ref _completedJobsDisplay, value); }
    public string EmergencyResponsesDisplay { get => _emergencyResponsesDisplay; private set => SetProperty(ref _emergencyResponsesDisplay, value); }
    public string TotalFieldHoursDisplay { get => _totalFieldHoursDisplay; private set => SetProperty(ref _totalFieldHoursDisplay, value); }
    public string FourthMetricLabel { get => _fourthMetricLabel; private set => SetProperty(ref _fourthMetricLabel, value); }
    public string FourthMetricValue { get => _fourthMetricValue; private set => SetProperty(ref _fourthMetricValue, value); }
    public Brush FourthMetricValueBrush { get => _fourthMetricValueBrush; private set => SetProperty(ref _fourthMetricValueBrush, value); }
    public Visibility SevenDayBarsVisibility { get => _sevenDayBarsVisibility; private set => SetProperty(ref _sevenDayBarsVisibility, value); }
    public Visibility EmergencyEtaNoteVisibility { get => _emergencyEtaNoteVisibility; private set => SetProperty(ref _emergencyEtaNoteVisibility, value); }
    public string EmergencyEtaNote { get => _emergencyEtaNote; private set => SetProperty(ref _emergencyEtaNote, value); }

    public string SpendCardLabel { get => _spendCardLabel; private set => SetProperty(ref _spendCardLabel, value); }
    public string SpendBreakdownDisplay { get => _spendBreakdownDisplay; private set => SetProperty(ref _spendBreakdownDisplay, value); }
    public string SpendTotalDisplay { get => _spendTotalDisplay; private set => SetProperty(ref _spendTotalDisplay, value); }
    public Brush SpendTotalBrush { get => _spendTotalBrush; private set => SetProperty(ref _spendTotalBrush, value); }
    public string SpendSubDisplay { get => _spendSubDisplay; private set => SetProperty(ref _spendSubDisplay, value); }
    public Brush SpendCardBorderBrush { get => _spendCardBorderBrush; private set => SetProperty(ref _spendCardBorderBrush, value); }

    public int SelectedOutcomeFilterIndex
    {
        get => _selectedOutcomeFilterIndex;
        set { if (SetProperty(ref _selectedOutcomeFilterIndex, value)) RefreshFilteredHistory(); }
    }

    public string HistoryShowingDisplay { get => _historyShowingDisplay; private set => SetProperty(ref _historyShowingDisplay, value); }
    public Visibility HistoryEmptyVisibility { get => _historyEmptyVisibility; private set => SetProperty(ref _historyEmptyVisibility, value); }
    public string FooterStatusMessage { get => _footerStatusMessage; set => SetProperty(ref _footerStatusMessage, value); }
    public string JobTitleDisplay { get => _jobTitleDisplay; private set => SetProperty(ref _jobTitleDisplay, value); }
    public string HourlyPayrollDisplay { get => _hourlyPayrollDisplay; private set => SetProperty(ref _hourlyPayrollDisplay, value); }
    public string ReadinessDisplay { get => _readinessDisplay; private set => SetProperty(ref _readinessDisplay, value); }
    public string ReadinessToolTip { get => _readinessToolTip; private set => SetProperty(ref _readinessToolTip, value); }
    public Visibility TierMetaVisibility { get => _tierMetaVisibility; private set => SetProperty(ref _tierMetaVisibility, value); }

    public void BeginRename()
    {
        var crew = FindCrew(_lastSnapshot);
        if (crew is null || !crew.CanRename) return;
        CustomNameDraft = (_hasPendingCustomName ? _pendingCustomName : crew.CustomName) ?? string.Empty;
        IsEditingCustomName = true;
    }

    public void CancelRename() => IsEditingCustomName = false;

    public bool SaveRename()
    {
        var crew = FindCrew(_lastSnapshot);
        if (crew is null || !crew.CanRename)
        {
            IsEditingCustomName = false;
            return false;
        }

        string? sanitized = CrewUnitState.SanitizeCustomName(CustomNameDraft);
        IsEditingCustomName = false;

        long liveTick = _session.CurrentSnapshot.Tick;
        var res = _session.SubmitCommand(new CommandEnvelope(
            CommandId: $"rename-crew-{liveTick}-{Guid.NewGuid():N}"[..24],
            IssuedAtTick: liveTick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: crew.CrewId,
            CommandType: CommandType.RENAME_PLANT_CREW,
            Payload: new Dictionary<string, string>
            {
                ["crewId"] = crew.CrewId,
                ["customName"] = sanitized ?? string.Empty
            }));

        if (!res.IsValid)
        {
            FooterStatusMessage = res.RejectionReason ?? "Crew rename command rejected.";
            return false;
        }

        _hasPendingCustomName = true;
        _pendingCustomName = sanitized;
        FooterStatusMessage = sanitized is null
            ? $"Command queued: Reverted {crew.EffectiveUnitCode} to default designation ({crew.DisplayName})."
            : $"Command queued: Updated {crew.EffectiveUnitCode} display name to \"{sanitized}\".";
        ApplySnapshot(_lastSnapshot);
        return true;
    }

    public void MarkCrewRestOrdered()
    {
        _pendingRestTick = _lastSnapshot.Tick;
        ApplySnapshot(_lastSnapshot);
    }

    public bool TryOrderCrewRest()
    {
        if (!CanOrderCrewRest)
        {
            return false;
        }

        var snap = _session.CurrentSnapshot;
        var res = _session.SubmitCommand(new CommandEnvelope(
            CommandId: $"rest-crew-{snap.Tick}-{Guid.NewGuid():N}"[..24],
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: _crewId,
            CommandType: CommandType.ORDER_CREW_REST,
            Payload: new Dictionary<string, string> { ["crewId"] = _crewId }));

        if (res.IsValid)
        {
            MarkCrewRestOrdered();
            FooterStatusMessage = $"Command queued: Mandatory 24-hour rest ordered for {CustomNameDisplay}.";
            return true;
        }

        FooterStatusMessage = res.RejectionReason ?? "Crew rest command rejected.";
        return false;
    }

    public void ApplySnapshot(ScadaSnapshot snapshot)
    {
        _lastSnapshot = snapshot;
        var crew = FindCrew(snapshot);
        if (crew is null)
        {
            FooterStatusMessage = "Resource is no longer present in the active plant roster.";
            return;
        }

        if (_hasPendingCustomName && string.Equals(crew.CustomName, _pendingCustomName, StringComparison.Ordinal))
        {
            _hasPendingCustomName = false;
        }

        bool isPendingRest = _pendingRestTick >= 0
            && crew.Status != CrewOperationalStatus.CREW_REST
            && crew.Status is not (CrewOperationalStatus.WORKING or CrewOperationalStatus.EMERGENCY)
            && snapshot.Tick < _pendingRestTick + 3;
        if (!isPendingRest) _pendingRestTick = -1;

        bool isPlant = crew.ResourceType == DispatchResourceType.PLANT_WORKFORCE;
        bool isContractor = crew.ResourceType == DispatchResourceType.EXTERNAL_CONTRACTOR;
        bool isCrewRest = crew.Status == CrewOperationalStatus.CREW_REST || isPendingRest;

        _canRenameCrew = crew.CanRename;
        OnPropertyChanged(nameof(RenameButtonVisibility));
        OnPropertyChanged(nameof(RenameEditVisibility));

        string? effectiveCustomName = _hasPendingCustomName ? _pendingCustomName : crew.CustomName;
        string displayName = isPlant && !string.IsNullOrWhiteSpace(effectiveCustomName)
            ? effectiveCustomName!
            : (crew.IsRemoteMutualAid ? "Remote Emergency Services" : crew.DisplayName);

        string unitCode = crew.EffectiveUnitCode;
        HeaderPrefix = crew.HeaderPrefix;
        CustomNameDisplay = displayName;
        WindowTitle = $"WindPark SCADA - {unitCode} ({displayName}) Detail & Job History";

        double roadMult = snapshot.WeatherSite.RoadTransitMultiplier;
        int effectiveEta = crew.IsRemoteMutualAid
            ? DispatchPricingPolicy.ComputeRemoteMutualAidEtaMin(snapshot.WorkEmergency.RemoteEmergencyActiveCount, roadMult)
            : (crew.EmergencyRole == EmergencyUnitRole.SAR_AERIAL_HELICOPTER
                ? crew.BaseEtaMin
                : Math.Max(5, (int)Math.Round(crew.BaseEtaMin * Math.Max(1.0, roadMult))));

        bool isContractWindTech = CrewExperiencePolicy.IsContractWindTech(crew.CrewId);
        if (isPlant)
        {
            double rate = crew.HourlyPayrollUsd > 0.0
                ? crew.HourlyPayrollUsd
                : CrewExperiencePolicy.GetBaseHourlyPayrollUsd(crew.ExperienceTier);
            JobTitleDisplay = CrewExperiencePolicy.GetDisplayTitle(crew.ExperienceTier);
            HourlyPayrollDisplay = $"${rate:N0}/hr";
            ReadinessDisplay = CrewExperiencePolicy.GetReadinessLabel(crew.ReadinessStage);
            ReadinessToolTip = CrewExperiencePolicy.GetReadinessToolTip(crew.ExperienceTier, crew.ReadinessStage);
            TierMetaVisibility = Visibility.Visible;
        }
        else if (isContractWindTech)
        {
            JobTitleDisplay = "Contract Wind Technician (Tier III)";
            HourlyPayrollDisplay = "Per-Job Billing (2.25x, $1,250 min)";
            ReadinessDisplay = "Fixed Specialist";
            ReadinessToolTip = "External Tier III wind technician contractor. Fixed skill grade; does not promote.";
            TierMetaVisibility = Visibility.Visible;
        }
        else
        {
            JobTitleDisplay = string.Empty;
            HourlyPayrollDisplay = string.Empty;
            ReadinessDisplay = string.Empty;
            ReadinessToolTip = string.Empty;
            TierMetaVisibility = Visibility.Collapsed;
        }

        string defaultPrefix = isPlant && !string.IsNullOrWhiteSpace(effectiveCustomName)
            ? $"Default: {crew.DisplayName}  •  "
            : string.Empty;
        HeaderSubtitle = crew.IsRemoteMutualAid
            ? $"Station: {crew.HomeStation}  •  Next Unit ETA: ~{effectiveEta} min  •  Active Deployed: {snapshot.WorkEmergency.RemoteEmergencyActiveCount}"
            : $"{defaultPrefix}Station: {crew.HomeStation}  •  Live ETA: ~{effectiveEta} min  •  Wind Limit: {crew.WeatherWindLimitMps:F1} m/s";

        (TypeBadgeText, TypeBadgeBrush, TypeBadgeBg) = crew.ResourceType switch
        {
            DispatchResourceType.PLANT_WORKFORCE => ("PLANT FIELD CREW", NominalBrush, NominalBg),
            DispatchResourceType.EXTERNAL_CONTRACTOR => ("CONTRACTOR", WorkingBrush, WorkingBg),
            _ => crew.IsRemoteMutualAid
                ? ("MUTUAL AID", WarningBrush, WarningBg)
                : (crew.EmergencyAgency.ToString(), EmergencyBrush, EmergencyBg)
        };

        (StatusBadgeText, StatusBadgeBrush, StatusBadgeBg, HeaderBorderBrush) = isCrewRest
            ? (isPendingRest ? "RESTING..." : "CREW REST", isPendingRest ? NominalBrush : GreyBrush, isPendingRest ? NominalBg : GreyBg, GreyBrush)
            : crew.Status switch
            {
                CrewOperationalStatus.WORKING => ("WORKING", WorkingBrush, WorkingBg, NeutralBorder),
                CrewOperationalStatus.EMERGENCY => ("EMERGENCY", EmergencyBrush, EmergencyBg, EmergencyBrush),
                CrewOperationalStatus.FATIGUED => ("FATIGUED", WarningBrush, WarningBg, WarningBrush),
                CrewOperationalStatus.UNAVAILABLE => ("UNAVAILABLE", GreyBrush, GreyBg, GreyBrush),
                _ => ("NOMINAL", NominalBrush, NominalBg, NeutralBorder)
            };

        // Active work order lookup
        var activeWo = (snapshot.WorkEmergency.WorkOrders ?? Array.Empty<WorkOrderRecord>())
            .FirstOrDefault(w =>
                !w.IsMasterWorkOrder
                && w.Status is not (WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED)
                && string.Equals(w.AssignedCrewId, crew.CrewId, StringComparison.OrdinalIgnoreCase));

        ActiveWorkOrderId = !isCrewRest ? (activeWo?.WorkOrderId ?? crew.AssignedWorkOrderId) : null;
        IsEmergencyWorkOrder = crew.Status == CrewOperationalStatus.EMERGENCY
            || (activeWo is not null && (activeWo.Priority == DispatchPriority.EMERGENCY || activeWo.ResourceType == DispatchResourceType.EMERGENCY_SERVICES));
        ActiveWorkOrderVisibility = !string.IsNullOrWhiteSpace(ActiveWorkOrderId) ? Visibility.Visible : Visibility.Collapsed;
        OpenWorkOrderButtonLabel = !string.IsNullOrWhiteSpace(ActiveWorkOrderId)
            ? $"Open Active Work Order ({ActiveWorkOrderId})..."
            : "Open Active Work Order...";

        int restRemMin = crew.Status == CrewOperationalStatus.CREW_REST
            ? Math.Max(0, crew.CooldownTicksRemaining)
            : (isPendingRest ? 1440 : 0);

        if (isCrewRest)
        {
            TaskSummaryDisplay = isPendingRest && crew.Status != CrewOperationalStatus.CREW_REST
                ? "Crew Rest Ordered: Mandatory 24h off-duty rest starting..."
                : (isContractor
                    ? "Automatic 12-Hour Contractor Crew Rest (10x recovery)"
                    : "Mandatory 24-Hour Plant Crew Rest (5x recovery)");
            RestCountdownDisplay = $"Rest Countdown: {FormatHoursMinutes(restRemMin)} remaining  •  Unavailable for all dispatches (including emergencies)";
            RestCountdownVisibility = Visibility.Visible;
        }
        else
        {
            TaskSummaryDisplay = string.IsNullOrWhiteSpace(crew.CurrentTaskSummary)
                ? (crew.IsRemoteMutualAid
                    ? "Standby: Regional backup network available"
                    : (crew.Status == CrewOperationalStatus.NOMINAL ? "Standby: Available for dispatch" : $"Status: {StatusBadgeText}"))
                : crew.CurrentTaskSummary!;
            if (crew.ResourceType == DispatchResourceType.EMERGENCY_SERVICES && crew.CooldownTicksRemaining > 0)
            {
                RestCountdownDisplay = $"Station Turnaround / Restock: ~{crew.CooldownTicksRemaining} min remaining";
                RestCountdownVisibility = Visibility.Visible;
            }
            else
            {
                RestCountdownDisplay = string.Empty;
                RestCountdownVisibility = Visibility.Collapsed;
            }
        }

        // Plant Crew Rest button
        OrderRestButtonVisibility = isPlant ? Visibility.Visible : Visibility.Collapsed;
        IsPendingCrewRest = isPendingRest;
        CanOrderCrewRest = isPlant && !isCrewRest && crew.Status is CrewOperationalStatus.NOMINAL or CrewOperationalStatus.FATIGUED;
        OrderRestButtonLabel = isPendingRest
            ? "Ordering 24h Rest..."
            : (crew.Status == CrewOperationalStatus.CREW_REST ? "Crew Resting (24h)" : "Order 24h Crew Rest");
        OrderRestTooltip = CanOrderCrewRest
            ? "Order mandatory 24-hour crew rest (5x stamina recovery; unavailable for all dispatches)."
            : (isCrewRest
                ? "Crew rest disabled while crew is already on mandatory 24-hour rest."
                : "Crew rest disabled while crew is assigned to an active work order.");

        // Stamina block (Plant & Contractors only)
        if (crew.ResourceType == DispatchResourceType.EMERGENCY_SERVICES)
        {
            StaminaBlockVisibility = Visibility.Collapsed;
        }
        else
        {
            StaminaBlockVisibility = Visibility.Visible;
            double stam = Math.Clamp(crew.FatiguePct, 0.0, 100.0);
            StaminaPct = stam;
            StaminaPctDisplay = $"{stam:F1}%";
            StaminaBarBrush = isCrewRest
                ? GreyBrush
                : (stam < 20.0 ? EmergencyBrush : (stam < 50.0 ? WarningBrush : NominalBrush));
            StaminaRuleDisplay = isPlant
                ? (crew.ExperienceTier == CrewExperienceTier.WIND_TECH_4
                    ? "Sr. Wind Technician low-stamina zone: <= 10%  •  Auto 24h Rest < 10%  •  Standby: +50% / 5 days  •  Rest: 5x"
                    : "Low-stamina zone: <= 20%  •  Auto 24h Rest < 10%  •  Standby: +50% / 5 days  •  Rest: 5x")
                : "Low-stamina zone: <= 20%  •  Auto 12h Rest <= 10%  •  Standby: +50% / 2 days (2.5x)  •  Contractor Rest: 10x";
        }

        // Performance summary, 7-day bars, financial spend, and 50-job history
        var perf = _session.GetCrewPerformanceSummary(crew.CrewId);
        CompletedJobsDisplay = perf.CompletedJobsCount.ToString();
        EmergencyResponsesDisplay = perf.EmergencyResponseCount.ToString();
        TotalFieldHoursDisplay = $"{perf.TotalFieldMinutes / 60.0:F1}h";

        if (crew.ResourceType == DispatchResourceType.EMERGENCY_SERVICES)
        {
            FourthMetricLabel = "LIVE STATION ETA";
            FourthMetricValue = $"~{effectiveEta}m";
            FourthMetricValueBrush = WorkingBrush;
            SevenDayBarsVisibility = Visibility.Collapsed;
            EmergencyEtaNoteVisibility = Visibility.Visible;
            EmergencyEtaNote = $"Wind Limit: {crew.WeatherWindLimitMps:F0} m/s  •  Public Response Unit";
        }
        else
        {
            FourthMetricLabel = "7-DAY INDIVIDUAL LOAD";
            FourthMetricValue = $"{Math.Round(perf.Rolling7DayLoadPct):F0}%";
            FourthMetricValueBrush = CrewResourceStatusViewModel.ClassifyLoad(perf.Rolling7DayLoadPct).TextBrush;
            SevenDayBarsVisibility = Visibility.Visible;
            EmergencyEtaNoteVisibility = Visibility.Collapsed;

            var bars = new List<SevenDayBarItem>(7);
            for (int i = 0; i < perf.Daily7DayLoadPct.Count; i++)
            {
                double pct = perf.Daily7DayLoadPct[i];
                string lbl = i < perf.Daily7DayLabels.Count ? perf.Daily7DayLabels[i] : $"D-{6 - i}";
                string shortLbl = lbl.StartsWith("D-", StringComparison.Ordinal) ? lbl[2..] : lbl;
                var (_, barBrush, _, _) = CrewResourceStatusViewModel.ClassifyLoad(pct);
                bars.Add(new SevenDayBarItem(shortLbl, pct, Math.Max(3.0, Math.Round(pct * 0.22, 1)), barBrush, $"{lbl}: {pct:F0}% active utilization"));
            }
            SyncInPlace(IndividualSevenDayBars, bars);
        }

        // Financial Spend Strip
        var sp = perf.Spend;
        SpendCardBorderBrush = NeutralBorder;
        if (isPlant)
        {
            double hourlyRate = crew.HourlyPayrollUsd > 0.0
                ? crew.HourlyPayrollUsd
                : CrewExperiencePolicy.GetBaseHourlyPayrollUsd(crew.ExperienceTier);
            SpendCardLabel = "CUMULATIVE CREW FINANCIAL SPEND (CAREER)";
            SpendTotalDisplay = $"${sp.TotalSpendUsd:N0}";
            SpendTotalBrush = PrimaryTextBrush;
            SpendSubDisplay = $"Onboarding + ${hourlyRate:N0}/hr shift payroll + work orders";
            SpendBreakdownDisplay = $"Onboarding: ${sp.OnboardingUsd:N0}  •  Shift Payroll (${hourlyRate:N0}/hr): ${sp.ShiftPayrollUsd:N0}  •  Work Orders: ${sp.WorkOrderSpendUsd:N0}";
        }
        else if (isContractor)
        {
            SpendCardLabel = "CUMULATIVE CONTRACTOR SPEND (CAREER)";
            SpendTotalDisplay = $"${sp.TotalSpendUsd:N0}";
            SpendTotalBrush = PrimaryTextBrush;
            int totalDispatches = perf.JobHistory.Count;
            SpendSubDisplay = totalDispatches > 0
                ? $"Avg ~${Math.Round(sp.TotalSpendUsd / totalDispatches):N0} / dispatch"
                : "No billed dispatches recorded yet";
            SpendBreakdownDisplay = $"Invoiced Work Orders: ${sp.WorkOrderSpendUsd:N0} across {totalDispatches} recorded dispatch(es)";
        }
        else
        {
            SpendCardLabel = "PUBLIC AGENCY RECORD & FALSE-DISPATCH FINES (CAREER)";
            SpendTotalDisplay = sp.FinesUsd > 0.0 ? $"${sp.FinesUsd:N0}" : "$0";
            SpendTotalBrush = sp.FinesUsd > 0.0 ? WarningBrush : NominalBrush;
            SpendSubDisplay = sp.FinesUsd > 0.0
                ? "Municipal false-dispatch fines accrued"
                : "Public emergency service (municipal / regional response)";
            SpendBreakdownDisplay = sp.FinesUsd > 0.0
                ? $"False-Dispatch Municipal Fines: ${sp.FinesUsd:N0} across {perf.JobHistory.Count} recorded response(s)"
                : $"Clean municipal response record across {perf.JobHistory.Count} recorded response(s)  •  0 fines";
        }

        // Job History Table
        _allHistoryRows.Clear();
        foreach (var h in perf.JobHistory)
        {
            string dayLabel = h.CompletedDay <= 0 ? $"Day {h.CompletedDay - 1}" : $"Day {h.CompletedDay}";
            string timeText = $"{dayLabel} {h.CompletedMinuteOfDay / 60:D2}:{h.CompletedMinuteOfDay % 60:D2}";
            var prioBrush = h.Priority switch
            {
                DispatchPriority.EMERGENCY => EmergencyBrush,
                DispatchPriority.NORMAL => WorkingBrush,
                _ => MutedTextBrush
            };
            var outBrush = h.Outcome switch
            {
                CrewJobOutcome.COMPLETED => NominalBrush,
                CrewJobOutcome.FAILED => EmergencyBrush,
                _ => WarningBrush
            };
            string durText = h.DurationMinutes >= 60
                ? $"{h.DurationMinutes / 60}h {h.DurationMinutes % 60:D2}m"
                : $"{h.DurationMinutes}m";

            _allHistoryRows.Add(new CrewJobHistoryRowItem(
                CompletedDisplay: timeText,
                WorkOrderId: h.WorkOrderId,
                TargetEntityId: h.TargetEntityId,
                Description: h.Description,
                PriorityDisplay: DispatchPriorityFormatter.FormatLabel(h.Priority),
                PriorityBrush: prioBrush,
                DurationDisplay: durText,
                CostDisplay: $"${h.BilledCostUsd:N0}",
                CostBrush: h.BilledCostUsd > 0.0 ? PrimaryTextBrush : MutedTextBrush,
                OutcomeDisplay: h.Outcome.ToString(),
                OutcomeBrush: outBrush,
                RawOutcome: h.Outcome));
        }

        RefreshFilteredHistory();

        if (string.IsNullOrWhiteSpace(FooterStatusMessage))
        {
            FooterStatusMessage = !string.IsNullOrWhiteSpace(ActiveWorkOrderId)
                ? $"Active Work Order {ActiveWorkOrderId} assigned. Open Active Work Order to cancel or change priority."
                : (isPlant
                    ? $"Click Rename in the header to assign a custom display name to {unitCode}."
                    : "Resource has no active work order assigned.");
        }
    }

    private void RefreshFilteredHistory()
    {
        var matches = _allHistoryRows.Where(h => _selectedOutcomeFilterIndex switch
        {
            1 => h.RawOutcome == CrewJobOutcome.COMPLETED,
            2 => h.RawOutcome != CrewJobOutcome.COMPLETED,
            _ => true
        }).ToList();

        SyncInPlace(FilteredJobHistory, matches);
        HistoryShowingDisplay = $"Showing {matches.Count} / {_allHistoryRows.Count}";
        HistoryEmptyVisibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private CrewUnitState? FindCrew(ScadaSnapshot snapshot)
    {
        var roster = snapshot.WorkEmergency.CrewRoster is { Count: > 0 }
            ? snapshot.WorkEmergency.CrewRoster
            : DispatchCatalog.CreateInitialCrewRoster();
        return roster.FirstOrDefault(c => string.Equals(c.CrewId, _crewId, StringComparison.OrdinalIgnoreCase));
    }

    private static string FormatHoursMinutes(int totalMinutes)
    {
        int clamped = Math.Max(0, totalMinutes);
        return $"{clamped / 60:D2}h {clamped % 60:D2}m";
    }

    private static void SyncInPlace<T>(ObservableCollection<T> target, IReadOnlyList<T> next) =>
        Helpers.ObservableCollectionSync.SyncInPlace(target, next);

    private static SolidColorBrush Freeze(Color color) => ScadaThemePalette.Freeze(color);
}
