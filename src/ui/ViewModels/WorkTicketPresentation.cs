using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public sealed record TicketProjectScopeChoice(
    string ProjectKey,
    string DisplayLabel,
    DispatchTargetTier TargetTier,
    bool IsLocationScope)
{
    public static IReadOnlyList<TicketProjectScopeChoice> StandardChoices { get; } =
    [
        new("PLANT", "PLANT (Plant-Wide)", DispatchTargetTier.PLANT_WIDE, false),
        new("LOC", "LOC (Site Location)", DispatchTargetTier.ASSET_LOCATION, true),
        new("UNIT", "UNIT (Equipment)", DispatchTargetTier.ASSET_LOCATION, false),
        new("CTRLS", "CTRLS (Controllers)", DispatchTargetTier.CONTROLLER_SUBSYSTEM, false),
        new("SENSR", "SENSR (Sensors)", DispatchTargetTier.SENSOR, false)
    ];
    public override string ToString() => DisplayLabel;
}

public sealed class TicketCrewAssigneeChoice : ObservableBase
{
    private string _displayLabel;

    public TicketCrewAssigneeChoice(string crewId, string displayLabel, bool isAutoAssigned)
    {
        CrewId = crewId;
        _displayLabel = displayLabel;
        IsAutoAssigned = isAutoAssigned;
    }

    public string CrewId { get; }
    public string DisplayLabel
    {
        get => _displayLabel;
        private set => SetProperty(ref _displayLabel, value);
    }
    public bool IsAutoAssigned { get; }

    public void UpdateLabel(string displayLabel) => DisplayLabel = displayLabel;

    public static TicketCrewAssigneeChoice AutoAssigned { get; } = new("AUTO", "Auto Assigned", true);
    public override string ToString() => DisplayLabel;
}

public sealed record TicketFilterChipItem(
    string Key,
    string Label,
    bool IsSelected);

public sealed record TicketLinkedOrderRow(
    string WorkOrderId,
    string RelationshipBadge,
    string DirectionText,
    string TargetEntityId,
    string TitleDisplay,
    string StatusDisplay,
    Brush StatusBrush,
    Brush StatusBg,
    bool CanRemove,
    bool IsNavigable);

public sealed record TicketLinkCandidateItem(
    string WorkOrderId,
    string TargetEntityId,
    string TitleDisplay,
    string StatusDisplay,
    string DisplayLabel,
    bool CanBeParent,
    bool CanBeChild)
{
    public override string ToString() => DisplayLabel;
}

/// <summary>
/// Unified presentation contract bound directly by WorkTicketView in both Create Mode (DispatchOrderWindow)
/// and Live Record Mode (WorkOrderDetailWindow), keeping all work-order surfaces locked in sync.
/// </summary>
public interface IWorkTicketContext
{
    bool IsCreateMode { get; }
    string? CurrentTicketIdForLinking { get; }

    // Outer border (exception-only: neutral unless Emergency or Aborted)
    Brush TicketCardBorderBrush { get; }

    // Breadcrumb & header
    Visibility CreateBreadcrumbVisibility { get; }
    Visibility LiveBreadcrumbVisibility { get; }
    string LiveBreadcrumbText { get; }
    Visibility SourceContextBadgeVisibility { get; }
    string SourceContextBadgeText { get; }

    // Multi-ticket pager (upper-right) & Live ID
    Visibility MultiTicketPagerVisibility { get; }
    string MultiTicketRoleBadge { get; }
    string MultiTicketPageCounter { get; }
    bool CanNavigatePrevPage { get; }
    bool CanNavigateNextPage { get; }
    RelayCommand PrevPageCommand { get; }
    RelayCommand NextPageCommand { get; }
    Visibility LiveWorkOrderIdVisibility { get; }
    string LiveWorkOrderIdDisplay { get; }

    // Title & optional lock/policy note
    string TicketTitleDisplay { get; }
    string TicketTitleCodeDisplay { get; }
    string TicketTitleNameDisplay { get; }
    Visibility TicketSubtitleVisibility { get; }
    string TicketSubtitleDisplay { get; }

    // Create-mode breadcrumb pickers
    IReadOnlyList<TicketProjectScopeChoice> ProjectScopeChoices { get; }
    TicketProjectScopeChoice? SelectedProjectScope { get; set; }
    Visibility BreadcrumbPlantWidePillVisibility { get; }
    string BreadcrumbPlantWidePillText { get; }
    ObservableCollection<SiteLocationDefinition> AvailableLocations { get; }
    SiteLocationDefinition? SelectedLocation { get; set; }
    Visibility BreadcrumbLocationVisibility { get; }
    ObservableCollection<DispatchControllerChoice> AvailableControllers { get; }
    DispatchControllerChoice? SelectedController { get; set; }
    Visibility BreadcrumbControllerVisibility { get; }
    ObservableCollection<DispatchSensorChoice> AvailableSensors { get; }
    DispatchSensorChoice? SelectedSensor { get; set; }
    Visibility BreadcrumbSensorVisibility { get; }

    // Create-mode always-open Work Order Template selector
    Visibility TemplateTriggerVisibility { get; }
    string TemplateCountSummary { get; }
    ObservableCollection<TicketFilterChipItem> FilterChips { get; }
    RelayCommand SelectFilterChipCommand { get; }
    ObservableCollection<DispatchOrderTemplate> AvailableTemplates { get; }
    DispatchOrderTemplate? SelectedTemplate { get; set; }

    // Left core body: Estimated Cost (ALWAYS Sky Blue #38BDF8) & Timing & Duration
    string MetricCostHeaderLabel { get; }
    string MetricCostDisplay { get; }
    Brush MetricCostBrush { get; }
    string MetricCostSubline { get; }
    string MetricTimingDisplay { get; }
    string MetricTimingSubline { get; }

    // Left core body: Description (with external Target • Sector header + Site access note)
    string TicketDescriptionDisplay { get; }
    string DescriptionLocationMeta { get; }
    string DescriptionSiteAccessText { get; }
    Visibility DescriptionSiteAccessVisibility { get; }
    string DescriptionLiveStatusText { get; }
    Visibility DescriptionLiveStatusVisibility { get; }

    // Left core body: Linked Tickets (grouped Parent & Child)
    ObservableCollection<TicketLinkedOrderRow> LinkedTickets { get; }
    ObservableCollection<TicketLinkedOrderRow> ParentLinkedTickets { get; }
    ObservableCollection<TicketLinkedOrderRow> ChildLinkedTickets { get; }
    Visibility ParentLinksGroupVisibility { get; }
    Visibility ChildLinksGroupVisibility { get; }
    string ParentLinksGroupHeader { get; }
    string ChildLinksGroupHeader { get; }
    string LinkedTicketsCountLabel { get; }
    Visibility LinkedTicketsEmptyVisibility { get; }
    Visibility CanLinkTicketsVisibility { get; }
    RelayCommand RemoveLinkedTicketCommand { get; }
    IReadOnlyList<TicketLinkCandidateItem> BuildLinkCandidates();
    bool TryAddTicketLink(bool isParentLink, string targetWorkOrderId, out string? errorMessage);
    bool TryHandleLinkedTicketClick(string workOrderId);

    // Left core body: Contextual Major Logistics
    Visibility LogisticsSectionVisibility { get; }
    string LogisticsSummaryText { get; }
    Visibility CreateExpediteCheckVisibility { get; }
    bool ExpeditedFreight { get; set; }
    string ExpediteCheckboxLabel { get; }
    Visibility LiveExpediteButtonVisibility { get; }
    bool CanExpediteShipment { get; }
    string ExpediteShipmentButtonLabel { get; }
    RelayCommand ExpediteShipmentCommand { get; }

    // Right sidebar: DETAILS (exact order: Project, Status, Team, Assignee, Priority, Safety, Due Date)
    string DetailProjectKey { get; }
    Brush DetailProjectKeyBrush { get; }
    Brush DetailProjectKeyBg { get; }
    Brush DetailProjectKeyBorder { get; }
    string DetailProjectTarget { get; }
    string DetailStatusBadge { get; }
    Brush DetailStatusBrush { get; }
    Brush DetailStatusBg { get; }

    // Team row
    Visibility TeamPickerVisibility { get; }
    Visibility TeamReadOnlyVisibility { get; }
    string TeamReadOnlyBadge { get; }
    Brush TeamReadOnlyBrush { get; }
    Brush TeamReadOnlyBg { get; }
    bool CanSelectPlantCrew { get; }
    bool CanSelectContractor { get; }
    bool CanSelectEmergency { get; }
    ActionButtonLifecycleState PlantResourceActionState { get; }
    ActionButtonLifecycleState ContractorResourceActionState { get; }
    ActionButtonLifecycleState EmergencyResourceActionState { get; }
    RelayCommand SelectResponderGroupCommand { get; }

    // Assignee row
    Visibility AssigneePickerVisibility { get; }
    Visibility AssigneeReadOnlyVisibility { get; }
    ObservableCollection<TicketCrewAssigneeChoice> AvailableCrewAssignees { get; }
    TicketCrewAssigneeChoice? SelectedCrewAssignee { get; set; }
    string AssigneeReadOnlyText { get; }

    // Priority row
    Visibility PriorityPickerVisibility { get; }
    Visibility PriorityReadOnlyVisibility { get; }
    string PriorityReadOnlyBadge { get; }
    Brush PriorityReadOnlyBrush { get; }
    Brush PriorityReadOnlyBg { get; }
    bool CanSelectNonEmergencyPriority { get; }
    ActionButtonLifecycleState SchedulePriorityActionState { get; }
    ActionButtonLifecycleState NormalPriorityActionState { get; }
    ActionButtonLifecycleState EmergencyPriorityActionState { get; }
    RelayCommand SelectPriorityCommand { get; }

    // Safety row
    string SafetyBadge { get; }
    Brush SafetyBrush { get; }
    Brush SafetyBg { get; }
    string SafetyDetailText { get; }

    // Due Date row (ALWAYS visible; stepper only when Priority == Scheduled and editable)
    string DueDateDisplay { get; }
    Visibility DueDateStepperVisibility { get; }
    bool CanDecrementLeadDays { get; }
    bool CanIncrementLeadDays { get; }
    RelayCommand AdjustLeadDaysCommand { get; }
    string DueDateLeadSubline { get; }
    Visibility MaintenanceWindowHintVisibility { get; }
    string MaintenanceWindowHintText { get; }

    // Compact always-editable Operator Notes below DETAILS
    string OperatorNotes { get; set; }
    string OperatorNotesStatusTag { get; }
    Brush OperatorNotesStatusBrush { get; }
}
