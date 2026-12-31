using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.Controls;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

/// <summary>
/// BL-096 Unified Live Work Order Detail ViewModel implementing IWorkTicketContext.
/// Drives the exact same WorkTicketView control used by DispatchOrderWindow so Create and Live views
/// stay 100% visually and behaviorally locked in sync.
/// Supports multi-ticket paging for Master/Phase projects, priority &amp; assignee edits on unstarted orders,
/// always-editable Operator Notes across ALL statuses, and bidirectional Parent/Child ticket linking.
/// </summary>
public sealed class WorkOrderDetailViewModel : ObservableBase, IWorkTicketContext
{
    private static Brush TealBrush => ScadaThemeManager.CurrentPalette.AccentNominal;
    private static Brush TealBgBrush => ScadaThemeManager.CurrentPalette.AccentNomBg;
    private static Brush BlueBrush => ScadaThemeManager.CurrentPalette.AccentInfo;
    private static Brush BlueBgBrush => ScadaThemeManager.CurrentPalette.AccentInfoBg;
    private static Brush AmberBrush => ScadaThemeManager.CurrentPalette.AccentWarn;
    private static Brush AmberBgBrush => ScadaThemeManager.CurrentPalette.AccentWarnBg;
    private static Brush RedBrush => ScadaThemeManager.CurrentPalette.AccentCrit;
    private static Brush RedBgBrush => ScadaThemeManager.CurrentPalette.AccentCritBg;
    private static Brush GreyBrush => ScadaThemeManager.CurrentPalette.AccentLoto;
    private static Brush GreyBgBrush => ScadaThemeManager.CurrentPalette.BgToolbar;
    private static Brush LotoBadgeForegroundBrush => ScadaThemeManager.CurrentPalette.LotoBadgeTxt;
    private static Brush LotoBadgeBackgroundBrush => ScadaThemeManager.CurrentPalette.BgToolbar;
    private static Brush DefaultBorderBrush => ScadaThemeManager.CurrentPalette.BorderMajor;
    private static Brush NeutralCardBorderBrush => ScadaThemeManager.CurrentPalette.BorderMinor;

    private readonly ISimulationSessionHost _session;
    private readonly DispatchCatalogPreset _catalog;
    private string _activeWorkOrderId;

    private readonly List<WorkOrderRecord> _groupPages = new();
    private int _currentPageIndex;

    private WorkOrderRecord? _order;
    private PartsShipmentRecord? _shipment;
    private CraneBookingRecord? _crane;
    private bool _pendingExpedite;
    private DispatchPriority _selectedPriority = DispatchPriority.NORMAL;
    private int _scheduledLeadDays = DispatchPricingPolicy.MinScheduledLeadDays;
    private TicketCrewAssigneeChoice? _selectedCrewAssignee = TicketCrewAssigneeChoice.AutoAssigned;
    private string _operatorNotes = string.Empty;
    private bool _editInputsInitialized;
    private string? _initializedForOrderId;

    public WorkOrderDetailViewModel(ISimulationSessionHost session, string workOrderId)
    {
        _session = session;
        _catalog = DispatchCatalog.LoadDefault();
        _activeWorkOrderId = workOrderId;

        SelectPriorityCommand = new RelayCommand(p =>
        {
            if (!CanEditPriority) return;
            if (p is string raw && Enum.TryParse<DispatchPriority>(raw, out var parsed))
            {
                SelectedPriority = parsed;
            }
        });

        AdjustLeadDaysCommand = new RelayCommand(p =>
        {
            if (!CanEditPriority) return;
            if (p is string raw && int.TryParse(raw, out int delta))
            {
                ScheduledLeadDays = Math.Clamp(
                    ScheduledLeadDays + delta,
                    DispatchPricingPolicy.MinScheduledLeadDays,
                    DispatchPricingPolicy.MaxScheduledLeadDays);
            }
        });

        ExpediteShipmentCommand = new RelayCommand(_ =>
        {
            if (!CanExpediteShipment || _order is null) return;
            _pendingExpedite = true;
            OnPropertyChanged(nameof(CanExpediteShipment));
            OnPropertyChanged(nameof(ExpediteShipmentButtonLabel));
            var snap = _session.CurrentSnapshot;
            _session.SubmitCommand(new CommandEnvelope(
                CommandId: $"woexp-{snap.Tick}-{Guid.NewGuid():N}"[..24],
                IssuedAtTick: snap.Tick,
                Issuer: CommandIssuer.PLAYER_OPERATOR,
                TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: _order.WorkOrderId,
                CommandType: CommandType.EXPEDITE_WORK_ORDER,
                Payload: new Dictionary<string, string> { ["workOrderId"] = _order.WorkOrderId }));
        });

        PrevPageCommand = new RelayCommand(_ =>
        {
            if (_currentPageIndex > 0)
            {
                SwitchActivePage(_currentPageIndex - 1);
            }
        });

        NextPageCommand = new RelayCommand(_ =>
        {
            if (_currentPageIndex + 1 < _groupPages.Count)
            {
                SwitchActivePage(_currentPageIndex + 1);
            }
        });

        RemoveLinkedTicketCommand = new RelayCommand(p =>
        {
            if (p is string linkedId && !string.IsNullOrWhiteSpace(linkedId))
            {
                SubmitUnlinkCommand(linkedId);
            }
        });

        SelectFilterChipCommand = new RelayCommand(_ => { });
        SelectResponderGroupCommand = new RelayCommand(_ => { });

        RefreshFromSnapshot(session.CurrentSnapshot);
    }

    // Commands
    public RelayCommand SelectPriorityCommand { get; }
    public RelayCommand AdjustLeadDaysCommand { get; }
    public RelayCommand ExpediteShipmentCommand { get; }
    public RelayCommand PrevPageCommand { get; }
    public RelayCommand NextPageCommand { get; }
    public RelayCommand RemoveLinkedTicketCommand { get; }
    public RelayCommand SelectFilterChipCommand { get; }
    public RelayCommand SelectResponderGroupCommand { get; }

    // Empty create-only collections required by IWorkTicketContext
    public IReadOnlyList<TicketProjectScopeChoice> ProjectScopeChoices => TicketProjectScopeChoice.StandardChoices;
    public TicketProjectScopeChoice? SelectedProjectScope { get; set; }
    public ObservableCollection<SiteLocationDefinition> AvailableLocations { get; } = new();
    public SiteLocationDefinition? SelectedLocation { get; set; }
    public ObservableCollection<DispatchControllerChoice> AvailableControllers { get; } = new();
    public DispatchControllerChoice? SelectedController { get; set; }
    public ObservableCollection<DispatchSensorChoice> AvailableSensors { get; } = new();
    public DispatchSensorChoice? SelectedSensor { get; set; }
    public ObservableCollection<TicketFilterChipItem> FilterChips { get; } = new();
    public ObservableCollection<DispatchOrderTemplate> AvailableTemplates { get; } = new();
    public DispatchOrderTemplate? SelectedTemplate { get; set; }

    public ObservableCollection<TicketCrewAssigneeChoice> AvailableCrewAssignees { get; } = new();
    public ObservableCollection<TicketLinkedOrderRow> LinkedTickets { get; } = new();
    public ObservableCollection<TicketLinkedOrderRow> ParentLinkedTickets { get; } = new();
    public ObservableCollection<TicketLinkedOrderRow> ChildLinkedTickets { get; } = new();

    // IWorkTicketContext mode flags
    public bool IsCreateMode => false;
    public string? CurrentTicketIdForLinking => _order?.WorkOrderId ?? _activeWorkOrderId;
    public string WorkOrderId => _activeWorkOrderId;
    public WorkOrderRecord? CurrentOrder => _order;

    public Visibility CreateBreadcrumbVisibility => Visibility.Collapsed;
    public Visibility LiveBreadcrumbVisibility => Visibility.Visible;
    public string LiveBreadcrumbText { get; private set; } = string.Empty;
    public Visibility SourceContextBadgeVisibility => Visibility.Collapsed;
    public string SourceContextBadgeText => string.Empty;
    public Visibility BreadcrumbPlantWidePillVisibility => Visibility.Collapsed;
    public string BreadcrumbPlantWidePillText => string.Empty;
    public Visibility BreadcrumbLocationVisibility => Visibility.Collapsed;
    public Visibility BreadcrumbControllerVisibility => Visibility.Collapsed;
    public Visibility BreadcrumbSensorVisibility => Visibility.Collapsed;
    public Visibility TemplateTriggerVisibility => Visibility.Collapsed;
    public string TemplateCountSummary => string.Empty;

    // Multi-ticket pager (Master + Phases/Children)
    public Visibility MultiTicketPagerVisibility => _groupPages.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
    public string MultiTicketRoleBadge
    {
        get
        {
            if (_order is null || _groupPages.Count <= 1) return string.Empty;
            if (_order.IsMasterWorkOrder) return "MASTER";
            if (_order.PhaseIndex.HasValue) return $"PHASE {_order.PhaseIndex.Value}";
            return $"CHILD {_currentPageIndex}";
        }
    }
    public string MultiTicketPageCounter => _groupPages.Count > 1
        ? $"{_currentPageIndex + 1} / {_groupPages.Count}"
        : string.Empty;
    public bool CanNavigatePrevPage => _currentPageIndex > 0;
    public bool CanNavigateNextPage => _currentPageIndex + 1 < _groupPages.Count;
    public Visibility LiveWorkOrderIdVisibility => Visibility.Visible;
    public string LiveWorkOrderIdDisplay => _activeWorkOrderId;

    // Editable fields
    public DispatchPriority SelectedPriority
    {
        get => _selectedPriority;
        set
        {
            if (SetProperty(ref _selectedPriority, value))
            {
                NotifyEditPreview();
            }
        }
    }

    public int ScheduledLeadDays
    {
        get => _scheduledLeadDays;
        set
        {
            int clamped = Math.Clamp(value, DispatchPricingPolicy.MinScheduledLeadDays, DispatchPricingPolicy.MaxScheduledLeadDays);
            if (SetProperty(ref _scheduledLeadDays, clamped))
            {
                NotifyEditPreview();
            }
        }
    }

    public TicketCrewAssigneeChoice? SelectedCrewAssignee
    {
        get => _selectedCrewAssignee;
        set
        {
            var effective = value ?? TicketCrewAssigneeChoice.AutoAssigned;
            if (SetProperty(ref _selectedCrewAssignee, effective))
            {
                OnPropertyChanged(nameof(HasPendingChanges));
            }
        }
    }

    public string OperatorNotes
    {
        get => _operatorNotes;
        set
        {
            if (SetProperty(ref _operatorNotes, value))
            {
                OnPropertyChanged(nameof(HasPendingChanges));
                OnPropertyChanged(nameof(OperatorNotesStatusTag));
                OnPropertyChanged(nameof(OperatorNotesStatusBrush));
            }
        }
    }

    public bool ExpeditedFreight { get; set; }
    public string ExpediteCheckboxLabel => string.Empty;

    // Header & display fields
    public string ProviderBadge { get; private set; } = "Plant Crew";
    public Brush ProviderBrush { get; private set; } = TealBrush;
    public Brush ProviderBg { get; private set; } = TealBgBrush;

    public string StatusBadge { get; private set; } = "UNKNOWN";
    public Brush StatusBrush { get; private set; } = GreyBrush;
    public Brush StatusBg { get; private set; } = GreyBgBrush;

    public string LotoBadge { get; private set; } = "NO LOTO";
    public Brush LotoBrush { get; private set; } = GreyBrush;
    public Brush LotoBg { get; private set; } = GreyBgBrush;
    public string SafetyDetailText { get; private set; } = string.Empty;

    public string TitleDisplay { get; private set; } = "Work Order Details";
    public string DescriptionDisplay { get; private set; } = string.Empty;
    public string LocationDisplay { get; private set; } = string.Empty;
    public string OrientationDisplay { get; private set; } = string.Empty;
    public string AssignedCrewDisplay { get; private set; } = "Auto Assigned";
    public string ScheduleAndEtaDisplay { get; private set; } = string.Empty;
    public string CurrentCostDisplay { get; private set; } = "$0";
    public string SensorTargetDisplay { get; private set; } = string.Empty;
    public Visibility SensorTargetVisibility => string.IsNullOrWhiteSpace(SensorTargetDisplay) ? Visibility.Collapsed : Visibility.Visible;

    public string DetailProjectKey { get; private set; } = "UNIT";
    public Brush DetailProjectKeyBrush => DispatchPriorityFormatter.GetProjectKeyVisuals(DetailProjectKey).Fg;
    public Brush DetailProjectKeyBg => DispatchPriorityFormatter.GetProjectKeyVisuals(DetailProjectKey).Bg;
    public Brush DetailProjectKeyBorder => DispatchPriorityFormatter.GetProjectKeyVisuals(DetailProjectKey).Border;
    public string DetailProjectTarget { get; private set; } = "--";
    public string MetricCostHeaderLabel => "CURRENT ESTIMATE";
    public string MetricCostDisplay { get; private set; } = "$0";
    public Brush MetricCostBrush => DispatchPriorityFormatter.EstimatedCostBrush; // ALWAYS Sky Blue #38BDF8!
    public string MetricCostSubline { get; private set; } = string.Empty;
    public string MetricTimingDisplay { get; private set; } = "--";
    public string MetricTimingSubline { get; private set; } = string.Empty;
    public string DueDateDisplay { get; private set; } = "--";

    // IWorkTicketContext aliases
    public Brush TicketCardBorderBrush => SummaryCardBorderBrush;
    public string TicketTitleDisplay => TitleDisplay;
    public string TicketTitleCodeDisplay => DispatchPriorityFormatter.SplitFormattedTitle(TitleDisplay).CodePart;
    public string TicketTitleNameDisplay => DispatchPriorityFormatter.SplitFormattedTitle(TitleDisplay).NamePart;
    public Visibility TicketSubtitleVisibility => Visibility.Collapsed;
    public string TicketSubtitleDisplay => LockReasonDisplay;
    public string TicketDescriptionDisplay => DescriptionDisplay;
    public string DescriptionLocationMeta { get; private set; } = string.Empty;
    public string DescriptionSiteAccessText => string.IsNullOrWhiteSpace(OrientationDisplay) ? string.Empty : $"Site access: {OrientationDisplay}";
    public Visibility DescriptionSiteAccessVisibility => string.IsNullOrWhiteSpace(OrientationDisplay) ? Visibility.Collapsed : Visibility.Visible;
    public string DescriptionLiveStatusText => string.Empty;
    public Visibility DescriptionLiveStatusVisibility => Visibility.Collapsed;

    public Visibility ParentLinksGroupVisibility => ParentLinkedTickets.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ChildLinksGroupVisibility => ChildLinkedTickets.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public string ParentLinksGroupHeader => "is child of (Parent Ticket)";
    public string ChildLinksGroupHeader => IsMasterOrder ? "is parent of (Child / Phase Tickets)" : "is parent of (Child Tickets)";
    public string OperatorNotesStatusTag => HasNotesChange ? "UNSAVED LOG EDIT" : "Editable log";
    public Brush OperatorNotesStatusBrush => HasNotesChange ? AmberBrush : GreyBrush;

    public string DetailStatusBadge => StatusBadge;
    public Brush DetailStatusBrush => StatusBrush;
    public Brush DetailStatusBg => StatusBg;

    public Visibility TeamPickerVisibility => Visibility.Collapsed;
    public Visibility TeamReadOnlyVisibility => Visibility.Visible;
    public string TeamReadOnlyBadge => ProviderBadge;
    public Brush TeamReadOnlyBrush => ProviderBrush;
    public Brush TeamReadOnlyBg => ProviderBg;
    public bool CanSelectPlantCrew => false;
    public bool CanSelectContractor => false;
    public bool CanSelectEmergency => false;
    public ActionButtonLifecycleState PlantResourceActionState => ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState ContractorResourceActionState => ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState EmergencyResourceActionState => ActionButtonLifecycleState.IDLE;

    public bool CanEditAssignee => CanEditPriority && _order?.ResourceType == DispatchResourceType.PLANT_WORKFORCE;
    public Visibility AssigneePickerVisibility => CanEditAssignee ? Visibility.Visible : Visibility.Collapsed;
    public Visibility AssigneeReadOnlyVisibility => CanEditAssignee ? Visibility.Collapsed : Visibility.Visible;
    public string AssigneeReadOnlyText => AssignedCrewDisplay;

    public Visibility PriorityPickerVisibility => CanEditPriority ? Visibility.Visible : Visibility.Collapsed;
    public Visibility PriorityReadOnlyVisibility => CanEditPriority ? Visibility.Collapsed : Visibility.Visible;
    public string PriorityReadOnlyBadge => _order is not null ? DispatchPriorityFormatter.FormatGridLabel(_order) : "Normal";
    public Brush PriorityReadOnlyBrush => _order is { IsCapitalExpansion: true }
        ? BlueBrush
        : DispatchPriorityFormatter.GetForegroundBrush(_order?.Priority ?? DispatchPriority.NORMAL);
    public Brush PriorityReadOnlyBg => _order is { IsCapitalExpansion: true }
        ? BlueBgBrush
        : DispatchPriorityFormatter.GetBackgroundBrush(_order?.Priority ?? DispatchPriority.NORMAL);
    public Brush TicketPriorityAccentBrush => ScadaMainViewModel.ResolveWorkOrderPriorityPipBrush(PriorityReadOnlyBadge);
    public bool CanSelectNonEmergencyPriority => CanEditPriority;

    public string SafetyBadge => LotoBadge;
    public Brush SafetyBrush => LotoBrush;
    public Brush SafetyBg => LotoBg;

    public Visibility DueDateStepperVisibility => CanEditPriority && SelectedPriority == DispatchPriority.SCHEDULE ? Visibility.Visible : Visibility.Collapsed;
    public string DueDateLeadSubline => ScheduledLeadDiscountDisplay;
    public Visibility MaintenanceWindowHintVisibility => Visibility.Collapsed;
    public string MaintenanceWindowHintText => string.Empty;

    public string LinkedTicketsCountLabel => $"({LinkedTickets.Count})";
    public Visibility LinkedTicketsEmptyVisibility => LinkedTickets.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility CanLinkTicketsVisibility => _order is not null && !IsTerminalOrder && !IsCapitalExpansionOrder ? Visibility.Visible : Visibility.Collapsed;

    // Logistics
    public bool CanExpediteShipment => _shipment is not null && !_shipment.Arrived && !_shipment.Expedited && !_pendingExpedite && _shipment.ExpediteFeeUsd > 0.0;
    public Visibility LogisticsBannerVisibility => (_shipment is not null || _crane is not null) ? Visibility.Visible : Visibility.Collapsed;
    public Visibility LogisticsSectionVisibility => LogisticsBannerVisibility;
    public Visibility CreateExpediteCheckVisibility => Visibility.Collapsed;
    public Visibility LiveExpediteButtonVisibility => _shipment is not null ? Visibility.Visible : Visibility.Collapsed;
    public string LogisticsSummaryText => LogisticsBannerText;
    public string LogisticsBannerText
    {
        get
        {
            var parts = new List<string>();
            if (_shipment is not null)
            {
                parts.Add(_shipment.Arrived
                    ? $"Parts: {_shipment.ComponentName} DELIVERED"
                    : $"Parts: {_shipment.ComponentName} ({(_shipment.Expedited ? "EXPEDITED" : "IN TRANSIT")}, {_shipment.DeliveryTicksRemaining / 60.0:F1}h ETA)");
            }
            if (_crane is not null)
            {
                string craneStateText = _crane.Status == CraneBookingStatus.MOBILIZING && _crane.MobilizationTicksRemaining > 0
                    ? $"MOBILIZING, ETA {(_crane.MobilizationTicksRemaining >= 120 ? $"{_crane.MobilizationTicksRemaining / 60.0:F1}h" : $"{_crane.MobilizationTicksRemaining}m")}"
                    : _crane.Status.ToString();
                parts.Add($"Lift: {_crane.AssetLabel} [{craneStateText}] (Standby Accrued: ${_crane.AccruedStandbyFeesUsd:N0})");
            }
            return string.Join("  •  ", parts);
        }
    }
    public string ExpediteShipmentButtonLabel => _pendingExpedite
        ? "EXPEDITING..."
        : (_shipment is { Expedited: true }
            ? "EXPEDITED"
            : $"EXPEDITE FREIGHT (+${(_shipment?.ExpediteFeeUsd ?? 0):N0})");

    // Edit & Cancel gates
    public bool IsEmergencyServiceOrder => _order?.ResourceType == DispatchResourceType.EMERGENCY_SERVICES;
    public bool IsImmediateLockedInspection => _order is not null
        && (string.Equals(_order.TemplateId, "pw-emergency-safety-inspection", StringComparison.OrdinalIgnoreCase)
            || _order.WorkType == WorkOrderType.EMERGENCY_SAFETY_INSPECTION);
    public bool IsPendingApproval => _order?.Status == WorkOrderStatus.PENDING_APPROVAL;
    public Visibility ApproveButtonVisibility => IsPendingApproval ? Visibility.Visible : Visibility.Collapsed;
    public bool IsNonRecallableSentry => _order is not null
        && string.Equals(_order.TemplateId, "pw-security-sentry", StringComparison.OrdinalIgnoreCase)
        && _order.Status is WorkOrderStatus.STAGING or WorkOrderStatus.EN_ROUTE_STAGING or WorkOrderStatus.QUEUED or WorkOrderStatus.LOTO_ISOLATION or WorkOrderStatus.IN_PROGRESS;
    public bool IsTerminalOrder => _order is null
        || _order.Status is WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED;
    public bool IsNotYetStarted => _order is not null && DispatchPricingPolicy.IsWorkOrderNotYetStarted(_order.Status);
    public bool IsCapitalExpansionOrder => _order?.IsCapitalExpansion == true;
    public bool IsMasterOrder => _order?.IsMasterWorkOrder == true;

    public bool IsCapitalFinalTieInLocked
    {
        get
        {
            if (_order is null || !_order.IsCapitalExpansion) return false;
            var snap = _session.CurrentSnapshot.WorkEmergency;
            string projId = _order.ExpansionProjectId ?? _order.ParentWorkOrderId ?? _order.WorkOrderId;
            if (snap.ActiveConstructionProject is { } con && string.Equals(con.ProjectId, projId, StringComparison.OrdinalIgnoreCase))
            {
                return con.Stage == ConstructionStage.ELECTRICAL_TIE_IN;
            }
            if (snap.ActiveSubstationUpgrade is { } upg && string.Equals(upg.UpgradeId, projId, StringComparison.OrdinalIgnoreCase))
            {
                return upg.TicksRemaining < 5;
            }
            return false;
        }
    }

    public bool CanEditPriority => _order is not null && !IsEmergencyServiceOrder && !IsImmediateLockedInspection && !IsNonRecallableSentry && !IsCapitalExpansionOrder && !IsMasterOrder && IsNotYetStarted;
    public bool CanCancelOrder => _order is not null
        && !IsTerminalOrder
        && !IsNonRecallableSentry
        && (IsEmergencyServiceOrder
            || (IsCapitalExpansionOrder && !IsCapitalFinalTieInLocked)
            || IsMasterOrder
            || IsNotYetStarted);

    public bool HasPriorityOrAssigneeChange
    {
        get
        {
            if (!CanEditPriority || _order is null) return false;
            bool priChanged = SelectedPriority != _order.Priority;
            bool leadChanged = SelectedPriority == DispatchPriority.SCHEDULE && ScheduledLeadDays != _order.ScheduledLeadDays;
            string? desiredCrewId = CanEditAssignee && SelectedCrewAssignee is { IsAutoAssigned: false } pinned ? pinned.CrewId : null;
            bool crewChanged = CanEditAssignee && !string.Equals(desiredCrewId, _order.RequestedCrewId, StringComparison.OrdinalIgnoreCase);
            return priChanged || leadChanged || crewChanged;
        }
    }

    public bool HasNotesChange => _order is not null
        && !string.Equals((_order.OperatorNotes ?? string.Empty).Trim(), (OperatorNotes ?? string.Empty).Trim(), StringComparison.Ordinal);

    public bool HasPendingChanges => HasPriorityOrAssigneeChange || HasNotesChange;

    public string LockReasonDisplay
    {
        get
        {
            if (_order is null) return "Work order is no longer present in the active queue.";
            if (IsTerminalOrder) return $"Order is {_order.Status}. Priority is locked; operator log notes remain editable.";
            if (IsNonRecallableSentry) return "Active Security Sentry holds post through completion (up to 3 hours).";
            if (IsCapitalExpansionOrder)
            {
                return IsCapitalFinalTieInLocked
                    ? "Capital expansion priority is locked and cancellation is disabled once Electrical Tie-In has begun."
                    : "Capital expansion contract (priority locked). Cancel prior to Electrical Tie-In for a 10% demobilization fee.";
            }
            if (IsMasterOrder) return "Plant-Wide Master ticket rolls up live status from its linked child tickets.";
            if (IsEmergencyServiceOrder) return "Emergency Services (911 / USCG) orders stay on Immediate priority. Stand down anytime ($0).";
            if (IsImmediateLockedInspection) return "Post-Incident Safety & Service Inspection stays on Immediate priority ($0).";
            if (IsPendingApproval) return "Inspection follow-up order. Pending operator approval. Adjust priority, lead days, crew, or notes before approving, or dismiss ($0).";
            if (!IsNotYetStarted) return $"Order is {_order.Status}. Priority is locked during active work; operator notes and ticket links remain editable.";
            return "Unstarted work order. Priority, scheduled lead time (2 to 7 days), plant crew assignee, notes, and links are editable.";
        }
    }

    public Visibility PriorityEditSectionVisibility => CanEditPriority ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SchedulePanelVisibility => DueDateStepperVisibility;

    public bool CanDecrementLeadDays => ScheduledLeadDays > DispatchPricingPolicy.MinScheduledLeadDays;
    public bool CanIncrementLeadDays => ScheduledLeadDays < DispatchPricingPolicy.MaxScheduledLeadDays;
    public string ScheduledLeadDaysDisplay => $"{ScheduledLeadDays} Days (Range {DispatchPricingPolicy.MinScheduledLeadDays} to {DispatchPricingPolicy.MaxScheduledLeadDays}d)";

    public string ScheduledLeadDiscountDisplay
    {
        get
        {
            double extraPct = DispatchPricingPolicy.ComputeLeadTimeAdditionalDiscountPct(ScheduledLeadDays) * 100.0;
            double totalOffPct = (1.0 - (DispatchPricingPolicy.ScheduleCostMultiplier * (1.0 - (extraPct / 100.0)))) * 100.0;
            return extraPct > 0.0
                ? $"-{totalOffPct:F0}% Scheduled Rate (incl. -{extraPct:F0}% lead)"
                : "-20% Scheduled Rate";
        }
    }

    public Brush SchedulePriorityBorder => SelectedPriority == DispatchPriority.SCHEDULE ? TealBrush : DefaultBorderBrush;
    public Brush NormalPriorityBorder => SelectedPriority == DispatchPriority.NORMAL ? TealBrush : DefaultBorderBrush;
    public Brush EmergencyPriorityBorder => SelectedPriority == DispatchPriority.EMERGENCY ? RedBrush : DefaultBorderBrush;

    public ActionButtonLifecycleState SchedulePriorityActionState => ActionButtonDispatch.ResolveInstantToggle(SelectedPriority == DispatchPriority.SCHEDULE);
    public ActionButtonLifecycleState NormalPriorityActionState => ActionButtonDispatch.ResolveInstantToggle(SelectedPriority == DispatchPriority.NORMAL);
    public ActionButtonLifecycleState EmergencyPriorityActionState => ActionButtonDispatch.ResolveInstantToggle(SelectedPriority == DispatchPriority.EMERGENCY);

    public Brush SummaryCardBorderBrush =>
        (IsEmergencyServiceOrder || _order?.Status == WorkOrderStatus.ABORTED_FAILED)
            ? RedBrush
            : NeutralCardBorderBrush;

    public string UpdatedCostPreviewDisplay
    {
        get
        {
            if (_order is null || IsEmergencyServiceOrder) return "$0 (Public Emergency Service)";
            double newCost = ComputePreviewUpdatedCost(_order, SelectedPriority, ScheduledLeadDays);
            double delta = newCost - _order.EstimatedCostUsd;
            string sign = delta >= 0 ? "+" : "-";
            return $"Updated Estimate: ${newCost:N0} ({sign}${Math.Abs(delta):N0})";
        }
    }

    public string CancelButtonLabel => IsEmergencyServiceOrder
        ? "STAND DOWN 911 ($0)"
        : (IsPendingApproval
            ? "DISMISS / CANCEL ($0)"
            : (IsCapitalExpansionOrder
                ? "CANCEL PROJECT (10% DEMOB FEE)"
                : (IsMasterOrder
                    ? "CANCEL MASTER & UNSTARTED CHILDREN"
                    : (ComputedCancellationFeeUsd > 0.0
                        ? $"CANCEL ORDER (10% FEE: ${ComputedCancellationFeeUsd:N0})"
                        : "CANCEL WORK ORDER ($0)"))));

    public string ApproveConfirmationSummary
    {
        get
        {
            if (_order is null) return string.Empty;
            double estCost = ComputePreviewUpdatedCost(_order, SelectedPriority, ScheduledLeadDays);
            return $"Approve and dispatch {_order.WorkOrderId} ({_order.DisplayTitle ?? _order.WorkType.ToString()}) at {_order.TargetEntityId}.\nPriority: {SelectedPriority} • Est. Cost: ${estCost:N0}";
        }
    }

    public double ComputedCancellationFeeUsd => _order is null ? 0.0 : DispatchPricingPolicy.ComputeCancellationFeeUsd(_order);

    public string CancelConfirmationSummary
    {
        get
        {
            if (_order is null) return string.Empty;
            if (IsEmergencyServiceOrder)
            {
                return $"Stand down {_order.AssignedCrewName ?? _order.EmergencyAgency.ToString()} ({_order.WorkOrderId}) at {_order.TargetEntityId}. Stand-down fee: $0. Rolling 30-day needless-dispatch tracking remains active.";
            }

            double fee = ComputedCancellationFeeUsd;
            if (fee > 0.0)
            {
                return $"Cancel work order {_order.WorkOrderId} ({_order.DisplayTitle ?? _order.WorkType.ToString()}) at {_order.TargetEntityId}. Incur 10% mobilization fee: ${fee:N0}.";
            }

            return $"Cancel unstarted work order {_order.WorkOrderId} ({_order.DisplayTitle ?? _order.WorkType.ToString()}) at {_order.TargetEntityId}. Cancellation fee: $0.";
        }
    }

    public IReadOnlyList<TicketLinkCandidateItem> BuildLinkCandidates()
    {
        var snap = _session.CurrentSnapshot;
        var orders = snap.WorkEmergency.WorkOrders ?? Array.Empty<WorkOrderRecord>();
        if (_order is null) return Array.Empty<TicketLinkCandidateItem>();

        var currentChildren = CollectDirectChildIds(orders, _order.WorkOrderId);
        var list = new List<TicketLinkCandidateItem>();
        foreach (var o in orders)
        {
            if (string.Equals(o.WorkOrderId, _order.WorkOrderId, StringComparison.OrdinalIgnoreCase)) continue;
            if (o.Status is WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED) continue;

            bool isAlreadyParent = string.Equals(_order.ParentWorkOrderId, o.WorkOrderId, StringComparison.OrdinalIgnoreCase);
            bool isAlreadyChild = currentChildren.Contains(o.WorkOrderId, StringComparer.OrdinalIgnoreCase);
            bool wouldCycleAsParent = IsAncestorOf(orders, potentialAncestorId: _order.WorkOrderId, nodeId: o.WorkOrderId);
            bool wouldCycleAsChild = IsAncestorOf(orders, potentialAncestorId: o.WorkOrderId, nodeId: _order.WorkOrderId);

            bool canBeParent = !isAlreadyParent && !isAlreadyChild && !wouldCycleAsParent;
            bool canBeChild = !isAlreadyParent && !isAlreadyChild && !wouldCycleAsChild;

            var status = WorkOrderStatusFormatter.Format(
                o,
                snap.PlantBessGrid.PlantEmergencyActive,
                snap.PlantBessGrid.PlantEmergencyHoldMinutesRemaining);
            string title = o.DisplayTitle ?? o.WorkType.ToString();
            list.Add(new TicketLinkCandidateItem(
                WorkOrderId: o.WorkOrderId,
                TargetEntityId: o.TargetEntityId,
                TitleDisplay: title,
                StatusDisplay: status.GridLabel,
                DisplayLabel: $"[{o.WorkOrderId}] {o.TargetEntityId} - {title} ({status.GridLabel})",
                CanBeParent: canBeParent,
                CanBeChild: canBeChild));
        }

        return list;
    }

    public bool TryAddTicketLink(bool isParentLink, string targetWorkOrderId, out string? errorMessage)
    {
        errorMessage = null;
        if (_order is null || string.IsNullOrWhiteSpace(targetWorkOrderId))
        {
            errorMessage = "Select a valid active work order.";
            return false;
        }

        var snap = _session.CurrentSnapshot;
        var payload = new Dictionary<string, string>
        {
            ["workOrderId"] = _order.WorkOrderId
        };
        if (isParentLink)
        {
            payload["parentWorkOrderId"] = targetWorkOrderId.Trim();
        }
        else
        {
            payload["addChildWorkOrderId"] = targetWorkOrderId.Trim();
        }

        var res = _session.SubmitCommand(new CommandEnvelope(
            CommandId: $"wolnk-{snap.Tick}-{Guid.NewGuid():N}"[..24],
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: _order.TargetEntityId,
            CommandType: CommandType.UPDATE_WORK_ORDER_METADATA,
            Payload: payload));

        if (!res.IsValid)
        {
            errorMessage = res.RejectionReason ?? "Link request rejected.";
            return false;
        }

        return true;
    }

    public bool TryHandleLinkedTicketClick(string workOrderId)
    {
        int idx = _groupPages.FindIndex(o => string.Equals(o.WorkOrderId, workOrderId, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
        {
            SwitchActivePage(idx);
            return true;
        }
        return false;
    }

    private void SubmitUnlinkCommand(string linkedId)
    {
        if (_order is null) return;
        var snap = _session.CurrentSnapshot;
        var payload = new Dictionary<string, string>
        {
            ["workOrderId"] = _order.WorkOrderId
        };

        if (string.Equals(_order.ParentWorkOrderId, linkedId, StringComparison.OrdinalIgnoreCase))
        {
            payload["parentWorkOrderId"] = string.Empty;
        }
        else
        {
            payload["removeChildWorkOrderId"] = linkedId;
        }

        _session.SubmitCommand(new CommandEnvelope(
            CommandId: $"wounl-{snap.Tick}-{Guid.NewGuid():N}"[..24],
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: _order.TargetEntityId,
            CommandType: CommandType.UPDATE_WORK_ORDER_METADATA,
            Payload: payload));
    }

    private void SwitchActivePage(int nextIndex)
    {
        if (nextIndex < 0 || nextIndex >= _groupPages.Count) return;
        _currentPageIndex = nextIndex;
        _activeWorkOrderId = _groupPages[nextIndex].WorkOrderId;
        _editInputsInitialized = false;
        _initializedForOrderId = null;
        RefreshFromSnapshot(_session.CurrentSnapshot);
    }

    public void RefreshFromSnapshot(ScadaSnapshot snapshot)
    {
        var allOrders = snapshot.WorkEmergency.WorkOrders ?? Array.Empty<WorkOrderRecord>();
        _order = allOrders.FirstOrDefault(o => string.Equals(o.WorkOrderId, _activeWorkOrderId, StringComparison.OrdinalIgnoreCase));

        RebuildGroupPages(allOrders);
        RebuildCrewAssigneeChoices(snapshot);

        if (_order is not null && (!_editInputsInitialized || !string.Equals(_initializedForOrderId, _order.WorkOrderId, StringComparison.OrdinalIgnoreCase)))
        {
            _selectedPriority = _order.Priority;
            _scheduledLeadDays = Math.Clamp(
                _order.ScheduledLeadDays,
                DispatchPricingPolicy.MinScheduledLeadDays,
                DispatchPricingPolicy.MaxScheduledLeadDays);
            _operatorNotes = _order.OperatorNotes ?? string.Empty;
            _selectedCrewAssignee = !string.IsNullOrWhiteSpace(_order.RequestedCrewId)
                ? AvailableCrewAssignees.FirstOrDefault(c => string.Equals(c.CrewId, _order.RequestedCrewId, StringComparison.OrdinalIgnoreCase))
                    ?? TicketCrewAssigneeChoice.AutoAssigned
                : TicketCrewAssigneeChoice.AutoAssigned;
            _editInputsInitialized = true;
            _initializedForOrderId = _order.WorkOrderId;
            OnPropertyChanged(nameof(OperatorNotes));
            OnPropertyChanged(nameof(SelectedCrewAssignee));
        }

        if (_order is not null)
        {
            var template = DispatchCatalog.FindTemplate(_order.TemplateId, _catalog);
            var location = DispatchCatalog.FindLocation(
                _order.TargetEntityId,
                snapshot.TurbineFleet.Turbines,
                _catalog,
                snapshot.WeatherSite.SiteAccessMode,
                snapshot.PlantBessGrid.SafeSubstationTelemetry.SafeRacks);

            DetailProjectKey = DispatchPriorityFormatter.ResolveProjectKey(_order.TargetTier, location, _order.IsCapitalExpansion);
            DetailProjectTarget = _order.TargetEntityId;

            var crumbParts = new List<string> { _order.TargetEntityId };
            if (!string.IsNullOrWhiteSpace(_order.TargetControllerModuleId))
            {
                crumbParts.Add(_order.TargetControllerModuleId);
            }
            if (!string.IsNullOrWhiteSpace(_order.TargetSensorId))
            {
                crumbParts.Add(_order.TargetSensorId);
            }
            LiveBreadcrumbText = string.Join("  /  ", crumbParts);
            DescriptionLocationMeta = location is not null
                ? $"{location.LocationId} • {location.CompassSector}"
                : _order.TargetEntityId;

            (ProviderBadge, ProviderBrush, ProviderBg) = _order.ResourceType switch
            {
                DispatchResourceType.EXTERNAL_CONTRACTOR => ("Contractor", BlueBrush, BlueBgBrush),
                DispatchResourceType.EMERGENCY_SERVICES => ("911 / USCG", RedBrush, RedBgBrush),
                _ => ("Plant Crew", TealBrush, TealBgBrush)
            };

            var statusPres = WorkOrderStatusFormatter.Format(
                _order,
                snapshot.PlantBessGrid.PlantEmergencyActive,
                snapshot.PlantBessGrid.PlantEmergencyHoldMinutesRemaining);
            (StatusBadge, StatusBrush, StatusBg) = (statusPres.GridLabel, statusPres.ForegroundBrush, statusPres.BackgroundBrush);

            if (_order.ResourceType == DispatchResourceType.EMERGENCY_SERVICES)
            {
                LotoBadge = "EMERGENCY ACCESS";
                LotoBrush = RedBrush;
                LotoBg = RedBgBrush;
                SafetyDetailText = "Public emergency response access";
            }
            else if (_order.RequiresLoto && _order.LotoScope == LotoScope.ELECTRICAL_ASSET)
            {
                LotoBadge = "ELECTRICAL LOTO";
                LotoBrush = LotoBadgeForegroundBrush;
                LotoBg = LotoBadgeBackgroundBrush;
                SafetyDetailText = "Requires electrical isolation & LOTO";
            }
            else if (_order.RequiresLoto)
            {
                LotoBadge = "TURBINE LOTO";
                LotoBrush = LotoBadgeForegroundBrush;
                LotoBg = LotoBadgeBackgroundBrush;
                SafetyDetailText = "Requires turbine spin-down, park & LOTO";
            }
            else
            {
                LotoBadge = "NO LOTO";
                LotoBrush = GreyBrush;
                LotoBg = GreyBgBrush;
                SafetyDetailText = "No isolation lockout gate";
            }

            TitleDisplay = DispatchPriorityFormatter.FormatTicketTitle(template, _order);

            string baseDesc = template?.Description ?? $"Subsystem: {_order.TargetSubsystem} • Type: {_order.WorkType}";
            var descParts = new List<string> { baseDesc };
            if (!string.IsNullOrWhiteSpace(_order.InspectionReportSummary))
            {
                descParts.Add($"Inspection Report: {_order.InspectionReportSummary}");
            }
            if (!string.IsNullOrWhiteSpace(_order.GateBlockedReason))
            {
                descParts.Add($"Gate Hold: {_order.GateBlockedReason}");
            }
            DescriptionDisplay = string.Join("\n", descParts);

            LocationDisplay = location is not null
                ? $"{location.DisplayName} ({location.LocationId} • {location.CompassSector})"
                : _order.TargetEntityId;
            OrientationDisplay = location?.RelativeOrientationNote ?? "Plant asset / operational area";

            // Single-line Assignee readout (no speculation!)
            if (!string.IsNullOrWhiteSpace(_order.AssignedUnitCallsign))
            {
                AssignedCrewDisplay = $"{_order.AssignedUnitCallsign} ({_order.AssignedCrewName ?? _order.AssignedCrewId})";
            }
            else if (!string.IsNullOrWhiteSpace(_order.AssignedCrewName))
            {
                AssignedCrewDisplay = _order.AssignedCrewName;
            }
            else if (!string.IsNullOrWhiteSpace(_order.RequestedCrewId))
            {
                var reqCrew = snapshot.WorkEmergency.CrewRoster?.FirstOrDefault(c => string.Equals(c.CrewId, _order.RequestedCrewId, StringComparison.OrdinalIgnoreCase));
                AssignedCrewDisplay = reqCrew?.DisplayName ?? _order.RequestedCrewId;
            }
            else
            {
                AssignedCrewDisplay = "Auto Assigned";
            }

            static string FormatMinutes(int mins) => mins >= 120 ? $"{mins / 60.0:F1} hr" : $"{mins} min";
            int currentDay = Math.Max(1, snapshot.WeatherSite.DayNumber);
            int currentMin = Math.Clamp(snapshot.WeatherSite.MinuteOfDay, 0, 1439);

            if (_order.Status == WorkOrderStatus.SCHEDULED && _order.ScheduledArrivalTick.HasValue)
            {
                long ticksLeft = Math.Max(0, _order.ScheduledArrivalTick.Value - snapshot.Tick);
                double hoursLeft = ticksLeft / 60.0;
                double daysLeft = hoursLeft / 24.0;
                MetricTimingDisplay = $"Work ~{FormatMinutes(_order.RemainingWorkTicks)}";
                MetricTimingSubline = $"Scheduled in ~{daysLeft:F1}d ({hoursLeft:F1}h)";
                DueDateDisplay = $"In ~{daysLeft:F1}d ({_order.ScheduledLeadDays}d lead)";
                ScheduleAndEtaDisplay = $"Scheduled Arrival: ~{daysLeft:F1} days ({hoursLeft:F1} hr remaining) • Work Duration: {FormatMinutes(_order.RemainingWorkTicks)}";
            }
            else if (_order.Status == WorkOrderStatus.STAGING && _order.RemainingStagingTicks > 0)
            {
                int totalEta = _order.RemainingStagingTicks + _order.RemainingTravelTicks;
                MetricTimingDisplay = $"ETA ~{FormatMinutes(totalEta)} • ~{FormatMinutes(_order.RemainingWorkTicks)}";
                MetricTimingSubline = $"Staging ~{FormatMinutes(_order.RemainingStagingTicks)}";
                DueDateDisplay = $"Today (On-Site ~{FormatMinutes(totalEta)})";
                ScheduleAndEtaDisplay = $"Staging: ~{FormatMinutes(_order.RemainingStagingTicks)} • On-Site ETA: ~{FormatMinutes(totalEta)} • Work Duration: {FormatMinutes(_order.RemainingWorkTicks)}";
            }
            else if (_order.Status == WorkOrderStatus.DEMOBILIZING)
            {
                string lotoStatus = _order.RequiresLoto
                    ? " • LOTO Zone Occupied: Equipment Pack-Up Active"
                    : string.Empty;
                MetricTimingDisplay = $"Demob ~{FormatMinutes(_order.RemainingDemobTicks)}";
                MetricTimingSubline = $"Return transit ~{FormatMinutes(_order.RemainingReturnTicks)}";
                DueDateDisplay = $"Wrapping up (~{FormatMinutes(_order.RemainingDemobTicks + _order.RemainingReturnTicks)})";
                ScheduleAndEtaDisplay = $"Demobilizing / Packing Up: ~{FormatMinutes(_order.RemainingDemobTicks)} • Return Transit: ~{FormatMinutes(_order.RemainingReturnTicks)}{lotoStatus}";
            }
            else if (_order.Status == WorkOrderStatus.RETURNING)
            {
                string lotoStatus = _order.RequiresLoto ? " • LOTO Zone Clear: Crew Departed Site" : string.Empty;
                MetricTimingDisplay = $"Return ~{FormatMinutes(_order.RemainingReturnTicks)}";
                MetricTimingSubline = "Crew returning to maintenance bay";
                DueDateDisplay = $"Returning (~{FormatMinutes(_order.RemainingReturnTicks)})";
                ScheduleAndEtaDisplay = $"En Route to Maintenance Bay: ~{FormatMinutes(_order.RemainingReturnTicks)}{lotoStatus}";
            }
            else if (_order.RemainingTravelTicks > 0)
            {
                MetricTimingDisplay = $"ETA ~{FormatMinutes(_order.RemainingTravelTicks)} • ~{FormatMinutes(_order.RemainingWorkTicks)}";
                MetricTimingSubline = "Crew en route to target";
                DueDateDisplay = $"Today (ETA ~{FormatMinutes(_order.RemainingTravelTicks)})";
                ScheduleAndEtaDisplay = $"En Route ETA: ~{FormatMinutes(_order.RemainingTravelTicks)} • Work Duration: {FormatMinutes(_order.RemainingWorkTicks)}";
            }
            else
            {
                string phaseLabel = !_order.RequiresVehicleExit && _order.Status == WorkOrderStatus.IN_PROGRESS
                    ? "Remaining On-Site Time"
                    : "Remaining Active Work";
                MetricTimingDisplay = _order.RemainingWorkTicks > 0 ? $"Left ~{FormatMinutes(_order.RemainingWorkTicks)}" : StatusBadge;
                MetricTimingSubline = $"Status: {StatusBadge}";
                DueDateDisplay = IsTerminalOrder
                    ? $"Closed ({StatusBadge})"
                    : $"Day {currentDay} {currentMin / 60:D2}:{currentMin % 60:D2} ({StatusBadge})";
                ScheduleAndEtaDisplay = $"{phaseLabel}: {FormatMinutes(_order.RemainingWorkTicks)} • Current Status: {StatusBadge}";
            }

            if (CanEditPriority && SelectedPriority == DispatchPriority.SCHEDULE && SelectedPriority != _order.Priority)
            {
                DueDateDisplay = $"Day {currentDay + ScheduledLeadDays} ({ScheduledLeadDays}d lead)";
            }

            double displayCost = CanEditPriority && HasPriorityOrAssigneeChange
                ? ComputePreviewUpdatedCost(_order, SelectedPriority, ScheduledLeadDays)
                : _order.EstimatedCostUsd;

            if (_order.ResourceType == DispatchResourceType.EMERGENCY_SERVICES)
            {
                CurrentCostDisplay = "$0 (Public Emergency Service)";
                MetricCostDisplay = "$0";
                MetricCostSubline = "Public Emergency Service";
            }
            else if (_order.IsCapitalExpansion && !_order.IsMasterWorkOrder)
            {
                CurrentCostDisplay = "Included in Master CapEx";
                MetricCostDisplay = "In Master";
                MetricCostSubline = "Capital Expansion Phase";
            }
            else
            {
                CurrentCostDisplay = $"${displayCost:N0}";
                MetricCostDisplay = $"${displayCost:N0}";
                MetricCostSubline = CanEditPriority && HasPriorityOrAssigneeChange
                    ? UpdatedCostPreviewDisplay
                    : $"{DispatchPriorityFormatter.FormatGridLabel(_order)} priority estimate";
            }

            SensorTargetDisplay = !string.IsNullOrWhiteSpace(_order.TargetSensorId)
                ? $"Target SCADA Sensor: {_order.TargetSensorId}"
                : string.Empty;

            _shipment = snapshot.WorkEmergency.SafePartsShipments.FirstOrDefault(s => string.Equals(s.WorkOrderId, _order.WorkOrderId, StringComparison.OrdinalIgnoreCase));
            string craneLookupId = !string.IsNullOrWhiteSpace(_order.ExpansionProjectId) ? _order.ExpansionProjectId : _order.WorkOrderId;
            _crane = snapshot.WorkEmergency.SafeCraneBookings.FirstOrDefault(c =>
                string.Equals(c.WorkOrderId, _order.WorkOrderId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(c.WorkOrderId, craneLookupId, StringComparison.OrdinalIgnoreCase));
            if (_shipment is null || _shipment.Expedited || _shipment.Arrived)
            {
                _pendingExpedite = false;
            }

            RebuildLinkedTicketRows(snapshot, allOrders);
        }

        NotifyAllDisplayProperties();
    }

    public CommandEnvelope? BuildUpdatePriorityCommand()
    {
        if (!CanEditPriority || _order is null) return null;
        var snap = _session.CurrentSnapshot;
        var payload = new Dictionary<string, string>
        {
            ["workOrderId"] = _order.WorkOrderId,
            ["dispatchPriority"] = SelectedPriority.ToString(),
            ["scheduledLeadDays"] = ScheduledLeadDays.ToString(CultureInfo.InvariantCulture),
            ["operatorNotes"] = OperatorNotes?.Trim() ?? string.Empty
        };

        if (CanEditAssignee)
        {
            payload["requestedCrewId"] = SelectedCrewAssignee is { IsAutoAssigned: false } pinned
                ? pinned.CrewId
                : "AUTO";
        }

        return new CommandEnvelope(
            CommandId: $"wopri-{snap.Tick}-{Guid.NewGuid():N}"[..24],
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: _order.TargetEntityId,
            CommandType: CommandType.UPDATE_WORK_ORDER_PRIORITY,
            Payload: payload);
    }

    public CommandEnvelope? BuildUpdateMetadataCommand()
    {
        if (_order is null) return null;
        var snap = _session.CurrentSnapshot;
        return new CommandEnvelope(
            CommandId: $"wometa-{snap.Tick}-{Guid.NewGuid():N}"[..24],
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: _order.TargetEntityId,
            CommandType: CommandType.UPDATE_WORK_ORDER_METADATA,
            Payload: new Dictionary<string, string>
            {
                ["workOrderId"] = _order.WorkOrderId,
                ["operatorNotes"] = OperatorNotes?.Trim() ?? string.Empty
            });
    }

    public CommandEnvelope? BuildApproveCommand()
    {
        if (!IsPendingApproval || _order is null) return null;
        var snap = _session.CurrentSnapshot;
        var payload = new Dictionary<string, string>
        {
            ["workOrderId"] = _order.WorkOrderId,
            ["dispatchPriority"] = SelectedPriority.ToString(),
            ["scheduledLeadDays"] = ScheduledLeadDays.ToString(),
            ["operatorNotes"] = OperatorNotes?.Trim() ?? string.Empty
        };
        if (CanEditAssignee && SelectedCrewAssignee is { IsAutoAssigned: false } pinned && !string.IsNullOrWhiteSpace(pinned.CrewId))
        {
            payload["requestedCrewId"] = pinned.CrewId;
        }
        return new CommandEnvelope(
            CommandId: $"woapp-{snap.Tick}-{Guid.NewGuid():N}"[..24],
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: _order.TargetEntityId,
            CommandType: CommandType.APPROVE_WORK_ORDER,
            Payload: payload);
    }

    public CommandEnvelope? BuildCancelCommand()
    {
        if (!CanCancelOrder || _order is null) return null;
        var snap = _session.CurrentSnapshot;
        return new CommandEnvelope(
            CommandId: $"wocxl-{snap.Tick}-{Guid.NewGuid():N}"[..24],
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: _order.TargetEntityId,
            CommandType: CommandType.CANCEL_WORK_ORDER,
            Payload: new Dictionary<string, string>
            {
                ["workOrderId"] = _order.WorkOrderId
            });
    }

    private void RebuildGroupPages(IReadOnlyList<WorkOrderRecord> allOrders)
    {
        _groupPages.Clear();
        _currentPageIndex = 0;
        if (_order is null) return;

        // If this order is a Master or has a Master/Expansion parent, assemble the pager (Master -> Children/Phases)
        WorkOrderRecord? master = _order.IsMasterWorkOrder
            ? _order
            : (!string.IsNullOrWhiteSpace(_order.ParentWorkOrderId)
                ? allOrders.FirstOrDefault(o => string.Equals(o.WorkOrderId, _order.ParentWorkOrderId, StringComparison.OrdinalIgnoreCase) && o.IsMasterWorkOrder)
                : null);

        if (master is not null)
        {
            var children = allOrders
                .Where(o => string.Equals(o.ParentWorkOrderId, master.WorkOrderId, StringComparison.OrdinalIgnoreCase))
                .OrderBy(static o => o.PhaseIndex ?? int.MaxValue)
                .ThenBy(static o => o.WorkOrderId, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (children.Count > 0)
            {
                _groupPages.Add(master);
                _groupPages.AddRange(children);
                _currentPageIndex = Math.Max(0, _groupPages.FindIndex(o => string.Equals(o.WorkOrderId, _order.WorkOrderId, StringComparison.OrdinalIgnoreCase)));
                return;
            }
        }

        _groupPages.Add(_order);
    }

    private void RebuildCrewAssigneeChoices(ScadaSnapshot snapshot)
    {
        string? prevSelectedId = _selectedCrewAssignee?.CrewId;
        var roster = snapshot.WorkEmergency.CrewRoster ?? DispatchCatalog.CreateInitialCrewRoster(_catalog);
        var desired = new List<(string CrewId, string DisplayLabel, bool IsAuto)>(roster.Count + 1)
        {
            (TicketCrewAssigneeChoice.AutoAssigned.CrewId, TicketCrewAssigneeChoice.AutoAssigned.DisplayLabel, true)
        };

        foreach (var c in roster
            .Where(static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE && !c.IsRemoteMutualAid)
            .OrderBy(static c => c.DisplayName, StringComparer.OrdinalIgnoreCase))
        {
            desired.Add((
                c.CrewId,
                $"{c.DisplayName} ({c.Status} • {c.FatiguePct:F0}%)",
                false));
        }

        ObservableCollectionSync.SyncByKey(
            AvailableCrewAssignees,
            desired,
            sourceKey: static s => s.CrewId,
            rowKey: static r => r.CrewId,
            createRow: static s => s.IsAuto
                ? TicketCrewAssigneeChoice.AutoAssigned
                : new TicketCrewAssigneeChoice(s.CrewId, s.DisplayLabel, isAutoAssigned: false),
            updateRow: static (row, src) =>
            {
                if (!row.IsAutoAssigned)
                {
                    row.UpdateLabel(src.DisplayLabel);
                }
            },
            keyComparer: StringComparer.OrdinalIgnoreCase);

        if (_editInputsInitialized)
        {
            var resolved = !string.IsNullOrWhiteSpace(prevSelectedId)
                ? AvailableCrewAssignees.FirstOrDefault(c => string.Equals(c.CrewId, prevSelectedId, StringComparison.OrdinalIgnoreCase))
                    ?? TicketCrewAssigneeChoice.AutoAssigned
                : TicketCrewAssigneeChoice.AutoAssigned;
            if (!ReferenceEquals(_selectedCrewAssignee, resolved))
            {
                _selectedCrewAssignee = resolved;
                OnPropertyChanged(nameof(SelectedCrewAssignee));
            }
        }
    }

    private void RebuildLinkedTicketRows(ScadaSnapshot snapshot, IReadOnlyList<WorkOrderRecord> allOrders)
    {
        if (_order is null)
        {
            ObservableCollectionSync.SyncInPlace(LinkedTickets, Array.Empty<TicketLinkedOrderRow>());
            ObservableCollectionSync.SyncInPlace(ParentLinkedTickets, Array.Empty<TicketLinkedOrderRow>());
            ObservableCollectionSync.SyncInPlace(ChildLinkedTickets, Array.Empty<TicketLinkedOrderRow>());
            return;
        }

        bool canUnlink = !IsTerminalOrder && !IsCapitalExpansionOrder;
        var nextLinked = new List<TicketLinkedOrderRow>();

        if (!string.IsNullOrWhiteSpace(_order.ParentWorkOrderId))
        {
            var parent = allOrders.FirstOrDefault(o => string.Equals(o.WorkOrderId, _order.ParentWorkOrderId, StringComparison.OrdinalIgnoreCase));
            var st = parent is not null
                ? WorkOrderStatusFormatter.Format(parent, snapshot.PlantBessGrid.PlantEmergencyActive, snapshot.PlantBessGrid.PlantEmergencyHoldMinutesRemaining)
                : null;
            bool lockMasterParent = parent?.IsMasterWorkOrder == true;
            nextLinked.Add(new TicketLinkedOrderRow(
                WorkOrderId: _order.ParentWorkOrderId,
                RelationshipBadge: parent?.IsMasterWorkOrder == true ? "MASTER" : "PARENT",
                DirectionText: "is child of",
                TargetEntityId: parent?.TargetEntityId ?? "--",
                TitleDisplay: parent?.DisplayTitle ?? _order.ParentWorkOrderId,
                StatusDisplay: st?.GridLabel ?? "UNKNOWN",
                StatusBrush: st?.ForegroundBrush ?? GreyBrush,
                StatusBg: st?.BackgroundBrush ?? GreyBgBrush,
                CanRemove: canUnlink && !lockMasterParent,
                IsNavigable: parent is not null));
        }

        var childIds = CollectDirectChildIds(allOrders, _order.WorkOrderId);
        foreach (var childId in childIds)
        {
            var child = allOrders.FirstOrDefault(o => string.Equals(o.WorkOrderId, childId, StringComparison.OrdinalIgnoreCase));
            var st = child is not null
                ? WorkOrderStatusFormatter.Format(child, snapshot.PlantBessGrid.PlantEmergencyActive, snapshot.PlantBessGrid.PlantEmergencyHoldMinutesRemaining)
                : null;
            string relBadge = child?.PhaseIndex.HasValue == true ? $"PHASE {child.PhaseIndex.Value}" : "CHILD";
            nextLinked.Add(new TicketLinkedOrderRow(
                WorkOrderId: childId,
                RelationshipBadge: relBadge,
                DirectionText: "is parent of",
                TargetEntityId: child?.TargetEntityId ?? "--",
                TitleDisplay: child?.DisplayTitle ?? childId,
                StatusDisplay: st?.GridLabel ?? "UNKNOWN",
                StatusBrush: st?.ForegroundBrush ?? GreyBrush,
                StatusBg: st?.BackgroundBrush ?? GreyBgBrush,
                CanRemove: canUnlink && !_order.IsMasterWorkOrder,
                IsNavigable: child is not null));
        }

        ObservableCollectionSync.SyncInPlace(LinkedTickets, nextLinked);
        OnPropertyChanged(nameof(LinkedTicketsCountLabel));
        OnPropertyChanged(nameof(LinkedTicketsEmptyVisibility));

        var nextParents = new List<TicketLinkedOrderRow>();
        var nextChildren = new List<TicketLinkedOrderRow>();
        foreach (var row in nextLinked)
        {
            if (string.Equals(row.DirectionText, "is child of", StringComparison.OrdinalIgnoreCase))
            {
                nextParents.Add(row);
            }
            else
            {
                nextChildren.Add(row);
            }
        }
        ObservableCollectionSync.SyncInPlace(ParentLinkedTickets, nextParents);
        ObservableCollectionSync.SyncInPlace(ChildLinkedTickets, nextChildren);
        OnPropertyChanged(nameof(ParentLinksGroupVisibility));
        OnPropertyChanged(nameof(ChildLinksGroupVisibility));
        OnPropertyChanged(nameof(ParentLinksGroupHeader));
        OnPropertyChanged(nameof(ChildLinksGroupHeader));
    }

    private static List<string> CollectDirectChildIds(IReadOnlyList<WorkOrderRecord> allOrders, string parentId)
    {
        var result = new List<string>();
        var parent = allOrders.FirstOrDefault(o => string.Equals(o.WorkOrderId, parentId, StringComparison.OrdinalIgnoreCase));
        if (parent?.LinkedChildWorkOrderIds is { Count: > 0 })
        {
            foreach (var id in parent.LinkedChildWorkOrderIds)
            {
                if (!string.IsNullOrWhiteSpace(id) && !result.Contains(id, StringComparer.OrdinalIgnoreCase))
                {
                    result.Add(id);
                }
            }
        }
        foreach (var o in allOrders)
        {
            if (string.Equals(o.ParentWorkOrderId, parentId, StringComparison.OrdinalIgnoreCase)
                && !result.Contains(o.WorkOrderId, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(o.WorkOrderId);
            }
        }
        return result;
    }

    private static bool IsAncestorOf(IReadOnlyList<WorkOrderRecord> allOrders, string potentialAncestorId, string nodeId)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? cursor = nodeId;
        while (!string.IsNullOrWhiteSpace(cursor) && visited.Add(cursor))
        {
            if (string.Equals(cursor, potentialAncestorId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            var node = allOrders.FirstOrDefault(o => string.Equals(o.WorkOrderId, cursor, StringComparison.OrdinalIgnoreCase));
            cursor = node?.ParentWorkOrderId;
        }
        return false;
    }

    private double ComputePreviewUpdatedCost(WorkOrderRecord order, DispatchPriority priority, int leadDays)
    {
        if (string.Equals(order.TemplateId, "ec-bess-rack-cell-refresh", StringComparison.OrdinalIgnoreCase))
        {
            return order.EstimatedCostUsd;
        }

        var template = DispatchCatalog.FindTemplate(order.TemplateId, _catalog);
        if (template is not null)
        {
            return DispatchPricingPolicy.ComputeEstimatedCostUsd(template, priority, leadDays);
        }

        double baseCost = order.BaseCostUsd > 0.0 ? order.BaseCostUsd : order.EstimatedCostUsd;
        double mult = priority switch
        {
            DispatchPriority.SCHEDULE => DispatchPricingPolicy.ScheduleCostMultiplier * (1.0 - DispatchPricingPolicy.ComputeLeadTimeAdditionalDiscountPct(leadDays)),
            DispatchPriority.EMERGENCY => DispatchPricingPolicy.EmergencyCostMultiplier,
            _ => DispatchPricingPolicy.NormalCostMultiplier
        };
        return Math.Round(baseCost * mult, 2);
    }

    private void NotifyEditPreview()
    {
        if (_order is not null && CanEditPriority)
        {
            double updated = ComputePreviewUpdatedCost(_order, SelectedPriority, ScheduledLeadDays);
            MetricCostDisplay = $"${updated:N0}";
            MetricCostSubline = HasPriorityOrAssigneeChange
                ? UpdatedCostPreviewDisplay
                : $"{DispatchPriorityFormatter.FormatGridLabel(_order)} priority estimate";

            int currentDay = Math.Max(1, _session.CurrentSnapshot.WeatherSite.DayNumber);
            DueDateDisplay = SelectedPriority switch
            {
                DispatchPriority.SCHEDULE => $"Day {currentDay + ScheduledLeadDays} ({ScheduledLeadDays}d lead)",
                DispatchPriority.EMERGENCY => "Immediate (Expedited)",
                _ => "Today (Normal Response)"
            };
        }

        OnPropertyChanged(nameof(SchedulePanelVisibility));
        OnPropertyChanged(nameof(DueDateStepperVisibility));
        OnPropertyChanged(nameof(DueDateDisplay));
        OnPropertyChanged(nameof(DueDateLeadSubline));
        OnPropertyChanged(nameof(CanDecrementLeadDays));
        OnPropertyChanged(nameof(CanIncrementLeadDays));
        OnPropertyChanged(nameof(ScheduledLeadDaysDisplay));
        OnPropertyChanged(nameof(ScheduledLeadDiscountDisplay));
        OnPropertyChanged(nameof(SchedulePriorityBorder));
        OnPropertyChanged(nameof(NormalPriorityBorder));
        OnPropertyChanged(nameof(EmergencyPriorityBorder));
        OnPropertyChanged(nameof(SchedulePriorityActionState));
        OnPropertyChanged(nameof(NormalPriorityActionState));
        OnPropertyChanged(nameof(EmergencyPriorityActionState));
        OnPropertyChanged(nameof(UpdatedCostPreviewDisplay));
        OnPropertyChanged(nameof(MetricCostDisplay));
        OnPropertyChanged(nameof(MetricCostSubline));
        OnPropertyChanged(nameof(HasPendingChanges));
    }

    private void NotifyAllDisplayProperties()
    {
        OnPropertyChanged(nameof(WorkOrderId));
        OnPropertyChanged(nameof(LiveWorkOrderIdDisplay));
        OnPropertyChanged(nameof(LiveBreadcrumbText));
        OnPropertyChanged(nameof(MultiTicketPagerVisibility));
        OnPropertyChanged(nameof(MultiTicketRoleBadge));
        OnPropertyChanged(nameof(MultiTicketPageCounter));
        OnPropertyChanged(nameof(CanNavigatePrevPage));
        OnPropertyChanged(nameof(CanNavigateNextPage));
        OnPropertyChanged(nameof(DetailProjectKey));
        OnPropertyChanged(nameof(DetailProjectKeyBrush));
        OnPropertyChanged(nameof(DetailProjectKeyBg));
        OnPropertyChanged(nameof(DetailProjectKeyBorder));
        OnPropertyChanged(nameof(DetailProjectTarget));
        OnPropertyChanged(nameof(ProviderBadge));
        OnPropertyChanged(nameof(ProviderBrush));
        OnPropertyChanged(nameof(ProviderBg));
        OnPropertyChanged(nameof(TeamReadOnlyBadge));
        OnPropertyChanged(nameof(TeamReadOnlyBrush));
        OnPropertyChanged(nameof(TeamReadOnlyBg));
        OnPropertyChanged(nameof(SummaryCardBorderBrush));
        OnPropertyChanged(nameof(TicketCardBorderBrush));
        OnPropertyChanged(nameof(StatusBadge));
        OnPropertyChanged(nameof(StatusBrush));
        OnPropertyChanged(nameof(StatusBg));
        OnPropertyChanged(nameof(DetailStatusBadge));
        OnPropertyChanged(nameof(DetailStatusBrush));
        OnPropertyChanged(nameof(DetailStatusBg));
        OnPropertyChanged(nameof(LotoBadge));
        OnPropertyChanged(nameof(LotoBrush));
        OnPropertyChanged(nameof(LotoBg));
        OnPropertyChanged(nameof(SafetyBadge));
        OnPropertyChanged(nameof(SafetyBrush));
        OnPropertyChanged(nameof(SafetyBg));
        OnPropertyChanged(nameof(SafetyDetailText));
        OnPropertyChanged(nameof(TitleDisplay));
        OnPropertyChanged(nameof(TicketTitleDisplay));
        OnPropertyChanged(nameof(TicketTitleCodeDisplay));
        OnPropertyChanged(nameof(TicketTitleNameDisplay));
        OnPropertyChanged(nameof(TicketSubtitleDisplay));
        OnPropertyChanged(nameof(TicketSubtitleVisibility));
        OnPropertyChanged(nameof(DescriptionDisplay));
        OnPropertyChanged(nameof(TicketDescriptionDisplay));
        OnPropertyChanged(nameof(DescriptionLocationMeta));
        OnPropertyChanged(nameof(DescriptionSiteAccessText));
        OnPropertyChanged(nameof(DescriptionSiteAccessVisibility));
        OnPropertyChanged(nameof(DescriptionLiveStatusText));
        OnPropertyChanged(nameof(DescriptionLiveStatusVisibility));
        OnPropertyChanged(nameof(OperatorNotesStatusTag));
        OnPropertyChanged(nameof(OperatorNotesStatusBrush));
        OnPropertyChanged(nameof(LocationDisplay));
        OnPropertyChanged(nameof(OrientationDisplay));
        OnPropertyChanged(nameof(AssignedCrewDisplay));
        OnPropertyChanged(nameof(AssigneeReadOnlyText));
        OnPropertyChanged(nameof(AssigneePickerVisibility));
        OnPropertyChanged(nameof(AssigneeReadOnlyVisibility));
        OnPropertyChanged(nameof(ScheduleAndEtaDisplay));
        OnPropertyChanged(nameof(CurrentCostDisplay));
        OnPropertyChanged(nameof(MetricCostDisplay));
        OnPropertyChanged(nameof(MetricCostBrush));
        OnPropertyChanged(nameof(MetricCostSubline));
        OnPropertyChanged(nameof(MetricTimingDisplay));
        OnPropertyChanged(nameof(MetricTimingSubline));
        OnPropertyChanged(nameof(DueDateDisplay));
        OnPropertyChanged(nameof(SensorTargetDisplay));
        OnPropertyChanged(nameof(SensorTargetVisibility));
        OnPropertyChanged(nameof(CanEditPriority));
        OnPropertyChanged(nameof(CanEditAssignee));
        OnPropertyChanged(nameof(CanSelectNonEmergencyPriority));
        OnPropertyChanged(nameof(PriorityPickerVisibility));
        OnPropertyChanged(nameof(PriorityReadOnlyVisibility));
        OnPropertyChanged(nameof(PriorityReadOnlyBadge));
        OnPropertyChanged(nameof(PriorityReadOnlyBrush));
        OnPropertyChanged(nameof(PriorityReadOnlyBg));
        OnPropertyChanged(nameof(TicketPriorityAccentBrush));
        OnPropertyChanged(nameof(CanCancelOrder));
        OnPropertyChanged(nameof(CanLinkTicketsVisibility));
        OnPropertyChanged(nameof(LockReasonDisplay));
        OnPropertyChanged(nameof(PriorityEditSectionVisibility));
        OnPropertyChanged(nameof(IsPendingApproval));
        OnPropertyChanged(nameof(ApproveButtonVisibility));
        OnPropertyChanged(nameof(CancelButtonLabel));
        OnPropertyChanged(nameof(LogisticsBannerVisibility));
        OnPropertyChanged(nameof(LogisticsSectionVisibility));
        OnPropertyChanged(nameof(LiveExpediteButtonVisibility));
        OnPropertyChanged(nameof(LogisticsBannerText));
        OnPropertyChanged(nameof(LogisticsSummaryText));
        OnPropertyChanged(nameof(CanExpediteShipment));
        OnPropertyChanged(nameof(ExpediteShipmentButtonLabel));
        OnPropertyChanged(nameof(HasPendingChanges));
        NotifyEditPreview();
    }

    private static SolidColorBrush Freeze(Color c) => Theme.ScadaThemePalette.Freeze(c);
}
