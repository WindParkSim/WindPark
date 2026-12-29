using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public sealed record PlannedProjectTicketDraft(
    string RoleBadge,
    string WorkOrderId,
    string ProjectKey,
    string TargetLabel,
    string CodePrefix,
    string TitleName,
    double CapexUsd,
    string CostSubline,
    string TimingDisplay,
    string TimingSubline,
    string Description,
    string TeamLabel,
    string AssigneeLabel,
    string SafetyBadge,
    string SafetyDetail,
    bool IsSafetyRequired,
    IReadOnlyList<(string Rel, string Id, string Title)> Links);

/// <summary>
/// Read-only Planned Window adapter binding verbatim controls:WorkTicketView inside Step 3 of
/// NewProjectWalkthroughWindow with ZERO modifications to WorkTicketView or DispatchOrderWindow (BL-100).
/// </summary>
public sealed class NewProjectTicketContext : ObservableBase, IWorkTicketContext
{
    private static Brush NeutralBorder => ScadaThemeManager.CurrentPalette.BorderMinor;
    private static Brush TealBrush => ScadaThemeManager.CurrentPalette.AccentNominal;
    private static Brush TealBg => ScadaThemeManager.CurrentPalette.AccentNomBg;
    private static Brush SkyBrush => ScadaThemeManager.CurrentPalette.AccentInfo;
    private static Brush SkyBg => ScadaThemeManager.CurrentPalette.AccentInfoBg;
    private static Brush AmberBrush => ScadaThemeManager.CurrentPalette.AccentWarn;
    private static Brush AmberBg => ScadaThemeManager.CurrentPalette.AccentWarnBg;
    private static Brush LotoBrush => ScadaThemeManager.CurrentPalette.AccentLoto;
    private static Brush LotoBg => ScadaThemeManager.CurrentPalette.AccentLotoBg;

    private IReadOnlyList<PlannedProjectTicketDraft> _tickets = Array.Empty<PlannedProjectTicketDraft>();
    private int _pageIndex;
    private string _operatorNotes = string.Empty;
    private string _siteAccessText = "ONSHORE";

    public NewProjectTicketContext()
    {
        PrevPageCommand = new RelayCommand(_ =>
        {
            if (_pageIndex > 0)
            {
                _pageIndex--;
                RefreshDisplayedTicket();
            }
        });
        NextPageCommand = new RelayCommand(_ =>
        {
            if (_pageIndex < _tickets.Count - 1)
            {
                _pageIndex++;
                RefreshDisplayedTicket();
            }
        });
        SelectFilterChipCommand = new RelayCommand(_ => { });
        RemoveLinkedTicketCommand = new RelayCommand(_ => { });
        ExpediteShipmentCommand = new RelayCommand(_ => { });
        SelectResponderGroupCommand = new RelayCommand(_ => { });
        SelectPriorityCommand = new RelayCommand(_ => { });
        AdjustLeadDaysCommand = new RelayCommand(_ => { });
    }

    public void LoadDrafts(IReadOnlyList<PlannedProjectTicketDraft> drafts, string siteAccessMode)
    {
        _tickets = drafts;
        _siteAccessText = siteAccessMode;
        _pageIndex = 0;
        RefreshDisplayedTicket();
    }

    private PlannedProjectTicketDraft Current =>
        _tickets.Count > 0 && _pageIndex >= 0 && _pageIndex < _tickets.Count
            ? _tickets[_pageIndex]
            : new PlannedProjectTicketDraft(
                "PROJECT", "DRAFT", "CONSTR", "SITE", "[PRJ]", " - Construction Project",
                0.0, "Planned Window", "Fixed Window", "Funded immediately on PROCEED",
                "Select a project to preview its work ticket.", "External Contractor", "Auto Assigned",
                "NO LOTO", "None", false, Array.Empty<(string, string, string)>());

    private void RefreshDisplayedTicket()
    {
        var tk = Current;
        LinkedTickets.Clear();
        ParentLinkedTickets.Clear();
        ChildLinkedTickets.Clear();
        foreach (var (rel, id, title) in tk.Links)
        {
            bool isParent = string.Equals(rel, "PARENT", StringComparison.OrdinalIgnoreCase);
            var row = new TicketLinkedOrderRow(
                WorkOrderId: id,
                RelationshipBadge: rel,
                DirectionText: isParent ? "Master Project" : "Linked Stage / Unit",
                TargetEntityId: tk.TargetLabel,
                TitleDisplay: title,
                StatusDisplay: "PLANNED",
                StatusBrush: isParent ? SkyBrush : TealBrush,
                StatusBg: isParent ? SkyBg : TealBg,
                CanRemove: false,
                IsNavigable: true);
            LinkedTickets.Add(row);
            if (isParent) ParentLinkedTickets.Add(row);
            else ChildLinkedTickets.Add(row);
        }

        OnPropertyChanged(string.Empty);
    }

    public bool IsCreateMode => false;
    public string? CurrentTicketIdForLinking => Current.WorkOrderId;
    public Brush TicketCardBorderBrush => NeutralBorder;

    public Visibility CreateBreadcrumbVisibility => Visibility.Collapsed;
    public Visibility LiveBreadcrumbVisibility => Visibility.Visible;
    public string LiveBreadcrumbText => $"{Current.ProjectKey}  /  {Current.TargetLabel}";
    public Visibility SourceContextBadgeVisibility => Visibility.Visible;
    public string SourceContextBadgeText => "PLANNED WINDOW";

    public Visibility MultiTicketPagerVisibility => _tickets.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
    public string MultiTicketRoleBadge => Current.RoleBadge;
    public string MultiTicketPageCounter => $"{_pageIndex + 1} / {Math.Max(1, _tickets.Count)}";
    public bool CanNavigatePrevPage => _pageIndex > 0;
    public bool CanNavigateNextPage => _pageIndex < _tickets.Count - 1;
    public RelayCommand PrevPageCommand { get; }
    public RelayCommand NextPageCommand { get; }
    public Visibility LiveWorkOrderIdVisibility => _tickets.Count <= 1 ? Visibility.Visible : Visibility.Collapsed;
    public string LiveWorkOrderIdDisplay => Current.WorkOrderId;

    public string TicketTitleDisplay => $"{Current.CodePrefix}{Current.TitleName}";
    public string TicketTitleCodeDisplay => Current.CodePrefix;
    public string TicketTitleNameDisplay => Current.TitleName;
    public Visibility TicketSubtitleVisibility => Visibility.Collapsed;
    public string TicketSubtitleDisplay => string.Empty;

    public IReadOnlyList<TicketProjectScopeChoice> ProjectScopeChoices => TicketProjectScopeChoice.StandardChoices;
    public TicketProjectScopeChoice? SelectedProjectScope { get; set; }
    public Visibility BreadcrumbPlantWidePillVisibility => Visibility.Collapsed;
    public string BreadcrumbPlantWidePillText => string.Empty;
    public ObservableCollection<SiteLocationDefinition> AvailableLocations { get; } = new();
    public SiteLocationDefinition? SelectedLocation { get; set; }
    public Visibility BreadcrumbLocationVisibility => Visibility.Collapsed;
    public ObservableCollection<DispatchControllerChoice> AvailableControllers { get; } = new();
    public DispatchControllerChoice? SelectedController { get; set; }
    public Visibility BreadcrumbControllerVisibility => Visibility.Collapsed;
    public ObservableCollection<DispatchSensorChoice> AvailableSensors { get; } = new();
    public DispatchSensorChoice? SelectedSensor { get; set; }
    public Visibility BreadcrumbSensorVisibility => Visibility.Collapsed;

    public Visibility TemplateTriggerVisibility => Visibility.Collapsed;
    public string TemplateCountSummary => string.Empty;
    public ObservableCollection<TicketFilterChipItem> FilterChips { get; } = new();
    public RelayCommand SelectFilterChipCommand { get; }
    public ObservableCollection<DispatchOrderTemplate> AvailableTemplates { get; } = new();
    public DispatchOrderTemplate? SelectedTemplate { get; set; }

    public string MetricCostHeaderLabel => "ESTIMATED CAPEX";
    public string MetricCostDisplay => $"${Current.CapexUsd:N0}";
    public Brush MetricCostBrush => SkyBrush;
    public string MetricCostSubline => Current.CostSubline;
    public string MetricTimingDisplay => Current.TimingDisplay;
    public string MetricTimingSubline => Current.TimingSubline;

    public string TicketDescriptionDisplay => Current.Description;
    public string DescriptionLocationMeta => $"{Current.TargetLabel} • {_siteAccessText}";
    public string DescriptionSiteAccessText => string.Empty;
    public Visibility DescriptionSiteAccessVisibility => Visibility.Collapsed;
    public string DescriptionLiveStatusText => string.Empty;
    public Visibility DescriptionLiveStatusVisibility => Visibility.Collapsed;

    public ObservableCollection<TicketLinkedOrderRow> LinkedTickets { get; } = new();
    public ObservableCollection<TicketLinkedOrderRow> ParentLinkedTickets { get; } = new();
    public ObservableCollection<TicketLinkedOrderRow> ChildLinkedTickets { get; } = new();
    public Visibility ParentLinksGroupVisibility => ParentLinkedTickets.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ChildLinksGroupVisibility => ChildLinkedTickets.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public string ParentLinksGroupHeader => $"PARENT PROJECT ({ParentLinkedTickets.Count})";
    public string ChildLinksGroupHeader => $"LINKED STAGES / UNITS ({ChildLinkedTickets.Count})";
    public string LinkedTicketsCountLabel => $"({LinkedTickets.Count})";
    public Visibility LinkedTicketsEmptyVisibility => LinkedTickets.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility CanLinkTicketsVisibility => Visibility.Collapsed;
    public RelayCommand RemoveLinkedTicketCommand { get; }
    public IReadOnlyList<TicketLinkCandidateItem> BuildLinkCandidates() => Array.Empty<TicketLinkCandidateItem>();
    public bool TryAddTicketLink(bool isParentLink, string targetWorkOrderId, out string? errorMessage)
    {
        errorMessage = "Links are pre-configured by project staging.";
        return false;
    }

    public bool TryHandleLinkedTicketClick(string workOrderId)
    {
        for (int i = 0; i < _tickets.Count; i++)
        {
            if (string.Equals(_tickets[i].WorkOrderId, workOrderId, StringComparison.OrdinalIgnoreCase))
            {
                _pageIndex = i;
                RefreshDisplayedTicket();
                return true;
            }
        }
        return false;
    }

    public Visibility LogisticsSectionVisibility => Visibility.Collapsed;
    public string LogisticsSummaryText => string.Empty;
    public Visibility CreateExpediteCheckVisibility => Visibility.Collapsed;
    public bool ExpeditedFreight { get; set; }
    public string ExpediteCheckboxLabel => string.Empty;
    public Visibility LiveExpediteButtonVisibility => Visibility.Collapsed;
    public bool CanExpediteShipment => false;
    public string ExpediteShipmentButtonLabel => string.Empty;
    public RelayCommand ExpediteShipmentCommand { get; }

    public string DetailProjectKey => Current.ProjectKey;
    public Brush DetailProjectKeyBrush => SkyBrush;
    public Brush DetailProjectKeyBg => SkyBg;
    public Brush DetailProjectKeyBorder => SkyBrush;
    public string DetailProjectTarget => Current.TargetLabel;
    public string DetailStatusBadge => "DRAFT (UNFUNDED)";
    public Brush DetailStatusBrush => LotoBrush;
    public Brush DetailStatusBg => LotoBg;

    public Visibility TeamPickerVisibility => Visibility.Collapsed;
    public Visibility TeamReadOnlyVisibility => Visibility.Visible;
    public string TeamReadOnlyBadge => Current.TeamLabel;
    public Brush TeamReadOnlyBrush => SkyBrush;
    public Brush TeamReadOnlyBg => SkyBg;
    public bool CanSelectPlantCrew => false;
    public bool CanSelectContractor => false;
    public bool CanSelectEmergency => false;
    public ActionButtonLifecycleState PlantResourceActionState => ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState ContractorResourceActionState => ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState EmergencyResourceActionState => ActionButtonLifecycleState.IDLE;
    public RelayCommand SelectResponderGroupCommand { get; }

    public Visibility AssigneePickerVisibility => Visibility.Collapsed;
    public Visibility AssigneeReadOnlyVisibility => Visibility.Visible;
    public ObservableCollection<TicketCrewAssigneeChoice> AvailableCrewAssignees { get; } = new();
    public TicketCrewAssigneeChoice? SelectedCrewAssignee { get; set; }
    public string AssigneeReadOnlyText => Current.AssigneeLabel;

    public Visibility PriorityPickerVisibility => Visibility.Collapsed;
    public Visibility PriorityReadOnlyVisibility => Visibility.Visible;
    public string PriorityReadOnlyBadge => "PLANNED WINDOW";
    public Brush PriorityReadOnlyBrush => TealBrush;
    public Brush PriorityReadOnlyBg => TealBg;
    public bool CanSelectNonEmergencyPriority => false;
    public ActionButtonLifecycleState SchedulePriorityActionState => ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState NormalPriorityActionState => ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState EmergencyPriorityActionState => ActionButtonLifecycleState.IDLE;
    public RelayCommand SelectPriorityCommand { get; }

    public string SafetyBadge => Current.SafetyBadge;
    public Brush SafetyBrush => Current.IsSafetyRequired ? AmberBrush : TealBrush;
    public Brush SafetyBg => Current.IsSafetyRequired ? AmberBg : TealBg;
    public string SafetyDetailText => Current.SafetyDetail;

    public string DueDateDisplay => "Upon Funding (Fixed Build Window)";
    public Visibility DueDateStepperVisibility => Visibility.Collapsed;
    public bool CanDecrementLeadDays => false;
    public bool CanIncrementLeadDays => false;
    public RelayCommand AdjustLeadDaysCommand { get; }
    public string DueDateLeadSubline => "Immediate mobilization upon PROCEED";
    public Visibility MaintenanceWindowHintVisibility => Visibility.Collapsed;
    public string MaintenanceWindowHintText => string.Empty;

    public string OperatorNotes
    {
        get => _operatorNotes;
        set => SetProperty(ref _operatorNotes, value ?? string.Empty);
    }
    public string OperatorNotesStatusTag => "Saved on ticket";
    public Brush OperatorNotesStatusBrush => TealBrush;

    private static SolidColorBrush Freeze(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
}
