using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;
using WindPark.UI.Controls;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public sealed record DispatchPrepopulateRequest(
    DispatchResourceType? ResourceType = null,
    string? TemplateId = null,
    string? LocationId = null,
    DispatchPriority? Priority = null,
    int ScheduledLeadDays = DispatchPricingPolicy.MinScheduledLeadDays,
    string? OperatorNotes = null,
    string? TargetSensorId = null,
    DispatchTargetTier? TargetTier = null,
    string? TargetControllerModuleId = null,
    DispatchResponderGroup? ResponderGroup = null,
    string? SourceContextBadge = null,
    string? PrelinkedParentWorkOrderId = null);

public sealed record DispatchControllerChoice(
    string ControllerModuleId,
    string ComponentKey,
    string DisplayName,
    SupervisionHealthState HealthState,
    string DisplayLabel)
{
    public override string ToString() => DisplayLabel;
}

public sealed record DispatchSensorChoice(
    string SensorId,
    string ControllerModuleId,
    string ComponentKey,
    string SensorName,
    string StatusLabel,
    string DisplayLabel)
{
    public override string ToString() => DisplayLabel;
}

/// <summary>
/// BL-096 Unified Jira-Style CMMS Ticketing &amp; Dispatch Console ViewModel.
/// Drives WorkTicketView directly in Create Mode ("the ticket is the picker") across
/// PLANT -> LOC -> UNIT -> CTRLS -> SENSR scopes, consolidated action verbs &amp; 911 agencies,
/// specific Plant Crew pinning, Parent/Child ticket linking, and multi-ticket sweep previews.
/// </summary>
public sealed partial class DispatchOrderViewModel : ObservableBase, IWorkTicketContext
{
    private static Brush TealBrush => ScadaThemeManager.CurrentPalette.AccentSteel;
    private static Brush TealBgBrush => ScadaThemeManager.CurrentPalette.AccentNomBg;
    private static Brush BlueBrush => ScadaThemeManager.CurrentPalette.AccentInfo;
    private static Brush BlueBgBrush => ScadaThemeManager.CurrentPalette.AccentInfoBg;
    private static Brush AmberBrush => ScadaThemeManager.CurrentPalette.AccentWarn;
    private static Brush AmberBgBrush => ScadaThemeManager.CurrentPalette.AccentWarnBg;
    private static Brush RedBrush => ScadaThemeManager.CurrentPalette.AccentCrit;
    private static Brush RedBgBrush => ScadaThemeManager.CurrentPalette.AccentCritBg;
    private static Brush GreyBrush => ScadaThemeManager.CurrentPalette.AccentLoto;
    private static Brush GreyBgBrush => ScadaThemeManager.CurrentPalette.BgToolbar;
    private static Brush LotoBrush => ScadaThemeManager.CurrentPalette.LotoBadgeTxt;
    private static Brush LotoBgBrush => ScadaThemeManager.CurrentPalette.BgToolbar;
    private static Brush DefaultBorderBrush => ScadaThemeManager.CurrentPalette.BorderMajor;
    private static Brush NeutralCardBorderBrush => ScadaThemeManager.CurrentPalette.BorderMinor;

    private static readonly SiteLocationDefinition SiteWideLocation = new(
        LocationId: "SITE-WIDE",
        DisplayName: "Entire WindPark Facility (Master + Linked Child Tickets)",
        Category: SiteLocationCategory.GROUNDS_INFRASTRUCTURE,
        CompassSector: "All Site Sectors",
        RelativeOrientationNote: "Expands into a live Master Ticket plus individual child work orders for each target unit or zone.",
        RequiresLoto: false,
        LotoScope: LotoScope.NONE);

    public const string AllActionsFilterLabel = "All Actions";
    public const string AllAgenciesFilterLabel = "All Agencies";

    private readonly ISimulationSessionHost _session;
    private readonly DispatchCatalogPreset _catalog;
    private readonly IReadOnlyList<SiteLocationDefinition> _allLocations;
    private readonly IReadOnlyList<DispatchOrderTemplate> _siteTemplates;
    private readonly IReadOnlyList<ScadaSensorStatusItem> _allSensors;
    private readonly string _sourceContextBadge;

    private TicketProjectScopeChoice _selectedProjectScope = TicketProjectScopeChoice.StandardChoices[2]; // UNIT default
    private DispatchTargetTier _selectedTargetTier = DispatchTargetTier.ASSET_LOCATION;
    private bool _isLocationScope;
    private SiteLocationDefinition? _selectedLocation;
    private DispatchControllerChoice? _selectedController;
    private DispatchSensorChoice? _selectedSensor;
    private DispatchResponderGroup _selectedResponderGroup = DispatchResponderGroup.PLANT_WORKFORCE;
    private string _selectedJobActionFilter = AllActionsFilterLabel;
    private DispatchOrderTemplate? _selectedTemplate;
    private DispatchPriority _selectedPriority = DispatchPriority.SCHEDULE;
    private int _scheduledLeadDays = DispatchPricingPolicy.MinScheduledLeadDays;
    private TicketCrewAssigneeChoice? _selectedCrewAssignee = TicketCrewAssigneeChoice.AutoAssigned;
    private string? _contractorRoleFilterCrewId;
    private string _operatorNotes = string.Empty;
    private bool _expeditedFreight;
    private bool _suppressCascade;

    private string? _draftParentWorkOrderId;
    private readonly List<string> _draftChildWorkOrderIds = new();

    // Multi-ticket preview pages (Tier-1 PLANT sweep preview)
    private readonly List<PreviewPageEntry> _previewPages = new();
    private int _currentPageIndex;

    private string _previewLogisticsLine = string.Empty;
    private string _expediteCheckboxLabel = "Expedited Freight (-50% Parts ETA)";
    private Visibility _previewLogisticsVisibility = Visibility.Collapsed;
    private string _previewProviderBadge = "Plant Crew";
    private Brush _previewProviderBrush = TealBrush;
    private Brush _previewProviderBg = TealBgBrush;
    private string _previewTitle = string.Empty;
    private string _previewLocationLine = string.Empty;
    private string _previewOrientationLine = string.Empty;
    private string _previewLotoBadge = "TURBINE LOTO";
    private Brush _previewLotoBrush = LotoBrush;
    private Brush _previewLotoBg = LotoBgBrush;
    private string _safetyDetailText = string.Empty;
    private string _previewCrewAssignmentLine = "Auto Assigned";
    private Brush _previewCrewNoticeBrush = TealBrush;
    private string _previewEtaLine = string.Empty;
    private string _metricTimingDisplay = string.Empty;
    private string _metricTimingSubline = string.Empty;
    private string _previewCostLine = "$0";
    private string _metricCostDisplay = "$0";
    private string _metricCostSubline = string.Empty;
    private string _dueDateDisplay = string.Empty;
    private string _previewDescription = string.Empty;

    public DispatchOrderViewModel(ISimulationSessionHost session, DispatchPrepopulateRequest? prepopulate = null)
    {
        _session = session;
        _catalog = DispatchCatalog.LoadDefault();
        var siteAccessMode = session.CurrentSnapshot.WeatherSite.SiteAccessMode;
        var plantGrid = session.CurrentSnapshot.PlantBessGrid;
        var bessRacks = plantGrid.SafeSubstationTelemetry.SafeRacks;
        _allLocations = DispatchCatalog.BuildAllLocations(session.CurrentSnapshot.TurbineFleet.Turbines, _catalog, siteAccessMode, bessRacks, plantGrid);
        _siteTemplates = DispatchCatalog.GetTemplatesForSiteMode(siteAccessMode, _catalog);
        _allSensors = ScadaSensorStatusBuilder.BuildAllSensors(session.CurrentSnapshot);
        _sourceContextBadge = prepopulate?.SourceContextBadge?.Trim() ?? string.Empty;

        RebuildCrewAssigneeChoicesForCurrentContext();

        SelectTargetTierCommand = new RelayCommand(p =>
        {
            if (p is string raw && Enum.TryParse<DispatchTargetTier>(raw, true, out var parsed))
            {
                SelectedTargetTier = parsed;
            }
        });

        SelectResponderGroupCommand = new RelayCommand(p =>
        {
            if (p is string raw && Enum.TryParse<DispatchResponderGroup>(raw, true, out var parsed))
            {
                var normalized = DispatchOrderTemplate.NormalizeResponderGroup(parsed, MapResponderToResourceType(parsed));
                if (IsResponderGroupEligible(normalized))
                {
                    SelectedResponderGroup = normalized;
                }
            }
        });

        SelectResourceCommand = new RelayCommand(p =>
        {
            if (p is string raw && Enum.TryParse<DispatchResourceType>(raw, true, out var parsed))
            {
                SelectedResourceType = parsed;
            }
        });

        SelectPriorityCommand = new RelayCommand(p =>
        {
            if (IsImmediatePriorityLocked)
            {
                SelectedPriority = DispatchPriority.EMERGENCY;
                return;
            }
            if (p is string raw && Enum.TryParse<DispatchPriority>(raw, true, out var parsed))
            {
                SelectedPriority = parsed;
            }
        });

        AdjustLeadDaysCommand = new RelayCommand(p =>
        {
            if (p is string raw && int.TryParse(raw, out int delta))
            {
                ScheduledLeadDays = Math.Clamp(
                    ScheduledLeadDays + delta,
                    DispatchPricingPolicy.MinScheduledLeadDays,
                    DispatchPricingPolicy.MaxScheduledLeadDays);
            }
        });

        SelectFilterChipCommand = new RelayCommand(p =>
        {
            if (p is string key && !string.IsNullOrWhiteSpace(key))
            {
                SelectedJobActionFilter = key;
            }
        });

        PrevPageCommand = new RelayCommand(_ =>
        {
            if (_currentPageIndex > 0)
            {
                _currentPageIndex--;
                ApplyActivePreviewPage();
            }
        });

        NextPageCommand = new RelayCommand(_ =>
        {
            if (_currentPageIndex + 1 < _previewPages.Count)
            {
                _currentPageIndex++;
                ApplyActivePreviewPage();
            }
        });

        RemoveLinkedTicketCommand = new RelayCommand(p =>
        {
            if (p is string woId && !string.IsNullOrWhiteSpace(woId))
            {
                RemoveDraftLink(woId);
            }
        });

        ExpediteShipmentCommand = new RelayCommand(_ => { });

        // Determine initial prepopulation across PLANT / LOC / UNIT / CTRLS / SENSR
        string? prefLocationId = prepopulate?.LocationId;
        string? prefControllerId = prepopulate?.TargetControllerModuleId;
        string? prefSensorId = prepopulate?.TargetSensorId;
        string? prefTemplateId = prepopulate?.TemplateId;
        DispatchResponderGroup? prefResponder = prepopulate?.ResponderGroup;

        var foundTemplate = !string.IsNullOrWhiteSpace(prefTemplateId)
            ? DispatchCatalog.FindTemplate(prefTemplateId, _catalog)
            : null;

        if (prepopulate?.TargetTier is DispatchTargetTier explicitTier)
        {
            _selectedTargetTier = explicitTier;
        }
        else if (!string.IsNullOrWhiteSpace(prefSensorId))
        {
            _selectedTargetTier = DispatchTargetTier.SENSOR;
            var sens = _allSensors.FirstOrDefault(s => string.Equals(s.SensorId, prefSensorId, StringComparison.OrdinalIgnoreCase));
            if (sens is not null)
            {
                if (string.IsNullOrWhiteSpace(prefLocationId)) prefLocationId = sens.HostEntityId;
                if (string.IsNullOrWhiteSpace(prefControllerId)) prefControllerId = sens.ControllerModuleId;
            }
        }
        else if (!string.IsNullOrWhiteSpace(prefControllerId))
        {
            _selectedTargetTier = DispatchTargetTier.CONTROLLER_SUBSYSTEM;
        }
        else if (foundTemplate is { PlantWideChildTemplateId: not null }
                 || string.Equals(prefLocationId, "SITE-WIDE", StringComparison.OrdinalIgnoreCase))
        {
            _selectedTargetTier = DispatchTargetTier.PLANT_WIDE;
        }
        else
        {
            _selectedTargetTier = DispatchTargetTier.ASSET_LOCATION;
        }

        // Determine LOC vs UNIT scope for Tier 2
        if (_selectedTargetTier == DispatchTargetTier.ASSET_LOCATION && !string.IsNullOrWhiteSpace(prefLocationId))
        {
            var matchedLoc = _allLocations.FirstOrDefault(l => string.Equals(l.LocationId, prefLocationId, StringComparison.OrdinalIgnoreCase));
            _isLocationScope = matchedLoc?.IsPhysicalLocation == true;
        }
        else
        {
            _isLocationScope = false;
        }
        _selectedProjectScope = ResolveScopeChoice(_selectedTargetTier, _isLocationScope);

        if (prefResponder.HasValue)
        {
            var fallbackRes = foundTemplate?.ResourceType ?? prepopulate?.ResourceType ?? MapResponderToResourceType(prefResponder.Value);
            prefResponder = DispatchOrderTemplate.NormalizeResponderGroup(prefResponder.Value, fallbackRes);
        }
        else if (foundTemplate is not null)
        {
            prefResponder = foundTemplate.EffectiveResponderGroup;
        }
        else if (prepopulate?.ResourceType is DispatchResourceType resType)
        {
            prefResponder = DispatchOrderTemplate.NormalizeResponderGroup(null, resType);
        }

        if (prepopulate is not null)
        {
            _scheduledLeadDays = Math.Clamp(
                prepopulate.ScheduledLeadDays,
                DispatchPricingPolicy.MinScheduledLeadDays,
                DispatchPricingPolicy.MaxScheduledLeadDays);
            _operatorNotes = prepopulate.OperatorNotes ?? string.Empty;
            _selectedPriority = prefResponder == DispatchResponderGroup.EMERGENCY_SERVICES
                ? DispatchPriority.EMERGENCY
                : (prepopulate.Priority ?? DispatchPriority.SCHEDULE);

            if (!string.IsNullOrWhiteSpace(prepopulate.PrelinkedParentWorkOrderId))
            {
                TryAddTicketLink(isParentLink: true, prepopulate.PrelinkedParentWorkOrderId, out _);
            }
        }

        RebuildFromTier(prefLocationId, prefControllerId, prefSensorId, prefResponder, prefTemplateId);
        RefreshPreview();
    }

    // Collections
    public IReadOnlyList<TicketProjectScopeChoice> ProjectScopeChoices => TicketProjectScopeChoice.StandardChoices;
    public ObservableCollection<SiteLocationDefinition> AvailableLocations { get; } = new();
    public ObservableCollection<DispatchControllerChoice> AvailableControllers { get; } = new();
    public ObservableCollection<DispatchSensorChoice> AvailableSensors { get; } = new();
    public ObservableCollection<string> AvailableJobActionFilters { get; } = new();
    public ObservableCollection<TicketFilterChipItem> FilterChips { get; } = new();
    public ObservableCollection<DispatchOrderTemplate> AvailableTemplates { get; } = new();
    public ObservableCollection<TicketCrewAssigneeChoice> AvailableCrewAssignees { get; } = new();
    public ObservableCollection<TicketLinkedOrderRow> LinkedTickets { get; } = new();
    public ObservableCollection<TicketLinkedOrderRow> ParentLinkedTickets { get; } = new();
    public ObservableCollection<TicketLinkedOrderRow> ChildLinkedTickets { get; } = new();

    public ObservableCollection<string> AvailableWorkOrderTypes => AvailableJobActionFilters;

    // Commands
    public RelayCommand SelectTargetTierCommand { get; }
    public RelayCommand SelectResponderGroupCommand { get; }
    public RelayCommand SelectResourceCommand { get; }
    public RelayCommand SelectPriorityCommand { get; }
    public RelayCommand AdjustLeadDaysCommand { get; }
    public RelayCommand SelectFilterChipCommand { get; }
    public RelayCommand PrevPageCommand { get; }
    public RelayCommand NextPageCommand { get; }
    public RelayCommand RemoveLinkedTicketCommand { get; }
    public RelayCommand ExpediteShipmentCommand { get; }

    // IWorkTicketContext mode metadata
    public bool IsCreateMode => true;
    public string? CurrentTicketIdForLinking => null;

    public Visibility CreateBreadcrumbVisibility => Visibility.Visible;
    public Visibility LiveBreadcrumbVisibility => Visibility.Collapsed;
    public string LiveBreadcrumbText => string.Empty;
    public Visibility SourceContextBadgeVisibility => string.IsNullOrWhiteSpace(_sourceContextBadge) ? Visibility.Collapsed : Visibility.Visible;
    public string SourceContextBadgeText => _sourceContextBadge;

    public Visibility MultiTicketPagerVisibility => _previewPages.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
    public string MultiTicketRoleBadge => _previewPages.Count > 1 && _currentPageIndex < _previewPages.Count
        ? _previewPages[_currentPageIndex].RoleBadge
        : string.Empty;
    public string MultiTicketPageCounter => _previewPages.Count > 1
        ? $"{_currentPageIndex + 1} / {_previewPages.Count}"
        : string.Empty;
    public bool CanNavigatePrevPage => _currentPageIndex > 0;
    public bool CanNavigateNextPage => _currentPageIndex + 1 < _previewPages.Count;
    public Visibility LiveWorkOrderIdVisibility => Visibility.Collapsed;
    public string LiveWorkOrderIdDisplay => string.Empty;

    public TicketProjectScopeChoice? SelectedProjectScope
    {
        get => _selectedProjectScope;
        set
        {
            if (value is null || value == _selectedProjectScope) return;
            _selectedProjectScope = value;
            OnPropertyChanged(nameof(SelectedProjectScope));
            if (!_suppressCascade)
            {
                _selectedTargetTier = value.TargetTier;
                _isLocationScope = value.IsLocationScope;
                OnPropertyChanged(nameof(SelectedTargetTier));
                RebuildFromTier(null, null, null, _selectedResponderGroup, null);
                NotifySelectionVisuals();
                RefreshPreview();
            }
        }
    }

    public DispatchTargetTier SelectedTargetTier
    {
        get => _selectedTargetTier;
        set
        {
            if (SetProperty(ref _selectedTargetTier, value) && !_suppressCascade)
            {
                if (value != DispatchTargetTier.ASSET_LOCATION)
                {
                    _isLocationScope = false;
                }
                _selectedProjectScope = ResolveScopeChoice(_selectedTargetTier, _isLocationScope);
                OnPropertyChanged(nameof(SelectedProjectScope));
                RebuildFromTier(_selectedLocation?.LocationId, null, null, _selectedResponderGroup, null);
                NotifySelectionVisuals();
                RefreshPreview();
            }
        }
    }

    public SiteLocationDefinition? SelectedLocation
    {
        get => _selectedLocation;
        set
        {
            if (SetProperty(ref _selectedLocation, value) && !_suppressCascade)
            {
                _contractorRoleFilterCrewId = null;
                RebuildControllersAndSensors(null, null);
                RebuildRespondersAndJobs(_selectedResponderGroup, _selectedTemplate?.TemplateId);
                NotifySelectionVisuals();
                RefreshPreview();
            }
        }
    }

    public DispatchControllerChoice? SelectedController
    {
        get => _selectedController;
        set
        {
            if (SetProperty(ref _selectedController, value) && !_suppressCascade)
            {
                _contractorRoleFilterCrewId = null;
                if (_selectedTargetTier == DispatchTargetTier.SENSOR)
                {
                    RebuildSensorsForCurrentController(null);
                }
                RebuildRespondersAndJobs(_selectedResponderGroup, _selectedTemplate?.TemplateId);
                NotifySelectionVisuals();
                RefreshPreview();
            }
        }
    }

    public DispatchSensorChoice? SelectedSensor
    {
        get => _selectedSensor;
        set
        {
            if (SetProperty(ref _selectedSensor, value) && !_suppressCascade)
            {
                _contractorRoleFilterCrewId = null;
                RebuildRespondersAndJobs(_selectedResponderGroup, _selectedTemplate?.TemplateId);
                NotifySelectionVisuals();
                RefreshPreview();
            }
        }
    }

    public DispatchResponderGroup SelectedResponderGroup
    {
        get => _selectedResponderGroup;
        set
        {
            if (SetProperty(ref _selectedResponderGroup, value) && !_suppressCascade)
            {
                string? priorTemplateId = _selectedTemplate?.TemplateId;
                _contractorRoleFilterCrewId = null;

                if (value == DispatchResponderGroup.EMERGENCY_SERVICES)
                {
                    _selectedPriority = DispatchPriority.EMERGENCY;
                    OnPropertyChanged(nameof(SelectedPriority));
                    RebuildCrewAssigneeChoicesForCurrentContext(resetSelectionToDefault: true);
                    RebuildJobActionsAndTemplates(null);
                }
                else if (value == DispatchResponderGroup.EXTERNAL_CONTRACTOR)
                {
                    RebuildCrewAssigneeChoicesForCurrentContext();
                    string? preferredId = CrewExperiencePolicy.MapToContractorCounterpartTemplateId(priorTemplateId);
                    RebuildJobActionsAndTemplates(preferredId);
                }
                else
                {
                    RebuildCrewAssigneeChoicesForCurrentContext(resetSelectionToDefault: true);
                    RebuildJobActionsAndTemplates(null);
                }

                NotifySelectionVisuals();
                RefreshPreview();
            }
        }
    }

    public DispatchResourceType SelectedResourceType
    {
        get => SelectedTemplate?.ResourceType ?? MapResponderToResourceType(_selectedResponderGroup);
        set
        {
            var mapped = value switch
            {
                DispatchResourceType.EMERGENCY_SERVICES => DispatchResponderGroup.EMERGENCY_SERVICES,
                DispatchResourceType.EXTERNAL_CONTRACTOR => DispatchResponderGroup.EXTERNAL_CONTRACTOR,
                _ => DispatchResponderGroup.PLANT_WORKFORCE
            };
            SelectedResponderGroup = mapped;
        }
    }

    public string SelectedJobActionFilter
    {
        get => _selectedJobActionFilter;
        set
        {
            string defaultAll = CurrentAllFilterLabel;
            string normalized = string.IsNullOrWhiteSpace(value) ? defaultAll : value;
            if (SetProperty(ref _selectedJobActionFilter, normalized))
            {
                SyncFilterChipSelection();
                if (!_suppressCascade)
                {
                    RebuildTemplatesForAction(_selectedTemplate?.TemplateId);
                    RefreshPreview();
                }
            }
            else if (value is null || !string.Equals(value, normalized, StringComparison.Ordinal))
            {
                OnPropertyChanged(nameof(SelectedJobActionFilter));
            }
        }
    }

    public string SelectedWorkOrderType
    {
        get => SelectedJobActionFilter;
        set => SelectedJobActionFilter = value;
    }

    public DispatchOrderTemplate? SelectedTemplate
    {
        get => _selectedTemplate;
        set
        {
            if (SetProperty(ref _selectedTemplate, value) && !_suppressCascade)
            {
                if (_selectedResponderGroup == DispatchResponderGroup.EXTERNAL_CONTRACTOR)
                {
                    SyncBestContractorAssigneeForSelectedTemplate();
                }
                EnforceImmediatePriorityLockIfNeeded();
                OnPropertyChanged(nameof(CanDispatch));
                OnPropertyChanged(nameof(SelectedResourceType));
                OnPropertyChanged(nameof(CanSelectNonEmergencyPriority));
                NotifySelectionVisuals();
                RefreshPreview();
            }
        }
    }

    private void EnforceImmediatePriorityLockIfNeeded()
    {
        if (IsImmediatePriorityLocked && _selectedPriority != DispatchPriority.EMERGENCY)
        {
            _selectedPriority = DispatchPriority.EMERGENCY;
            OnPropertyChanged(nameof(SelectedPriority));
        }
        OnPropertyChanged(nameof(CanSelectNonEmergencyPriority));
        OnPropertyChanged(nameof(SchedulePriorityActionState));
        OnPropertyChanged(nameof(NormalPriorityActionState));
        OnPropertyChanged(nameof(EmergencyPriorityActionState));
        OnPropertyChanged(nameof(SchedulePriorityBorder));
        OnPropertyChanged(nameof(NormalPriorityBorder));
        OnPropertyChanged(nameof(EmergencyPriorityBorder));
        OnPropertyChanged(nameof(SchedulePanelVisibility));
        OnPropertyChanged(nameof(DueDateStepperVisibility));
        OnPropertyChanged(nameof(MaintenanceWindowHintVisibility));
    }

    public DispatchPriority SelectedPriority
    {
        get => _selectedPriority;
        set
        {
            var effective = IsImmediatePriorityLocked
                ? DispatchPriority.EMERGENCY
                : value;
            if (SetProperty(ref _selectedPriority, effective))
            {
                NotifySelectionVisuals();
                RefreshPreview();
            }
        }
    }

    public TicketCrewAssigneeChoice? SelectedCrewAssignee
    {
        get => _selectedCrewAssignee;
        set
        {
            if (_suppressCascade)
            {
                // Allow WPF ComboBox to clear SelectedItem to null while AvailableCrewAssignees is mid-rebuild
                // without prematurely coercing back to AutoAssigned before target items exist in the collection.
                SetProperty(ref _selectedCrewAssignee, value);
                return;
            }

            var effective = value ?? (_selectedResponderGroup == DispatchResponderGroup.EXTERNAL_CONTRACTOR
                ? AvailableCrewAssignees.FirstOrDefault() ?? TicketCrewAssigneeChoice.AutoAssigned
                : TicketCrewAssigneeChoice.AutoAssigned);
            if (SetProperty(ref _selectedCrewAssignee, effective))
            {
                if (_selectedResponderGroup == DispatchResponderGroup.EXTERNAL_CONTRACTOR
                    && effective is { IsAutoAssigned: false })
                {
                    _contractorRoleFilterCrewId = effective.CrewId;
                    RebuildJobActionsAndTemplates(_selectedTemplate?.TemplateId);
                }
                RefreshPreview();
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
                OnPropertyChanged(nameof(ScheduledLeadDaysDisplay));
                OnPropertyChanged(nameof(ScheduledLeadDiscountDisplay));
                OnPropertyChanged(nameof(DueDateLeadSubline));
                OnPropertyChanged(nameof(CanDecrementLeadDays));
                OnPropertyChanged(nameof(CanIncrementLeadDays));
                RefreshPreview();
            }
        }
    }

    public bool CanDecrementLeadDays => ScheduledLeadDays > DispatchPricingPolicy.MinScheduledLeadDays;
    public bool CanIncrementLeadDays => ScheduledLeadDays < DispatchPricingPolicy.MaxScheduledLeadDays;

    public string ScheduledLeadDaysDisplay =>
        $"{ScheduledLeadDays} Days (Range {DispatchPricingPolicy.MinScheduledLeadDays} to {DispatchPricingPolicy.MaxScheduledLeadDays}d)";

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

    public string DueDateLeadSubline => ScheduledLeadDiscountDisplay;

    public string OperatorNotes
    {
        get => _operatorNotes;
        set => SetProperty(ref _operatorNotes, value);
    }

    // Breadcrumb & picker visibilities
    public Visibility PlantWideBannerVisibility => SelectedTargetTier == DispatchTargetTier.PLANT_WIDE ? Visibility.Visible : Visibility.Collapsed;
    public Visibility LocationPickerVisibility => SelectedTargetTier != DispatchTargetTier.PLANT_WIDE ? Visibility.Visible : Visibility.Collapsed;
    // Window header top-right badge (NEW TICKET or PRE-FILLED: ...)
    public string WindowHeaderBadgeText => string.IsNullOrWhiteSpace(_sourceContextBadge)
        ? "NEW TICKET"
        : $"PRE-FILLED: {_sourceContextBadge.ToUpperInvariant()}";
    public Brush WindowHeaderBadgeBrush => string.IsNullOrWhiteSpace(_sourceContextBadge) ? GreyBrush : BlueBrush;
    public Brush WindowHeaderBadgeBg => string.IsNullOrWhiteSpace(_sourceContextBadge) ? GreyBgBrush : BlueBgBrush;
    public Brush WindowHeaderBadgeBorder => string.IsNullOrWhiteSpace(_sourceContextBadge) ? DefaultBorderBrush : BlueBrush;

    public Visibility BreadcrumbPlantWidePillVisibility => SelectedTargetTier == DispatchTargetTier.PLANT_WIDE ? Visibility.Visible : Visibility.Collapsed;
    public string BreadcrumbPlantWidePillText => $"SITE-WIDE ({_session.CurrentSnapshot.TurbineFleet.Turbines.Count} Units)";
    public Visibility BreadcrumbLocationVisibility => LocationPickerVisibility;
    public Visibility ControllerPickerVisibility => SelectedTargetTier is DispatchTargetTier.CONTROLLER_SUBSYSTEM or DispatchTargetTier.SENSOR
        ? Visibility.Visible
        : Visibility.Collapsed;
    public Visibility BreadcrumbControllerVisibility => ControllerPickerVisibility;
    public Visibility SensorPickerVisibility => SelectedTargetTier == DispatchTargetTier.SENSOR ? Visibility.Visible : Visibility.Collapsed;
    public Visibility BreadcrumbSensorVisibility => SensorPickerVisibility;

    public Visibility TemplateTriggerVisibility => _currentPageIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
    public string TemplateCountSummary =>
        $"{DispatchPriorityFormatter.FormatTeamLabel(SelectedResponderGroup)} • {AvailableTemplates.Count} matching template{(AvailableTemplates.Count == 1 ? "" : "s")}";

    public Brush TierPlantBorder => SelectedTargetTier == DispatchTargetTier.PLANT_WIDE ? TealBrush : DefaultBorderBrush;
    public Brush TierAssetBorder => SelectedTargetTier == DispatchTargetTier.ASSET_LOCATION ? TealBrush : DefaultBorderBrush;
    public Brush TierControllerBorder => SelectedTargetTier == DispatchTargetTier.CONTROLLER_SUBSYSTEM ? TealBrush : DefaultBorderBrush;
    public Brush TierSensorBorder => SelectedTargetTier == DispatchTargetTier.SENSOR ? TealBrush : DefaultBorderBrush;

    public ActionButtonLifecycleState TierPlantActionState => ActionButtonDispatch.ResolveInstantToggle(SelectedTargetTier == DispatchTargetTier.PLANT_WIDE);
    public ActionButtonLifecycleState TierAssetActionState => ActionButtonDispatch.ResolveInstantToggle(SelectedTargetTier == DispatchTargetTier.ASSET_LOCATION);
    public ActionButtonLifecycleState TierControllerActionState => ActionButtonDispatch.ResolveInstantToggle(SelectedTargetTier == DispatchTargetTier.CONTROLLER_SUBSYSTEM);
    public ActionButtonLifecycleState TierSensorActionState => ActionButtonDispatch.ResolveInstantToggle(SelectedTargetTier == DispatchTargetTier.SENSOR);

    // Responder enablement & states
    public bool CanSelectPlantCrew => IsResponderGroupEligible(DispatchResponderGroup.PLANT_WORKFORCE);
    public bool CanSelectContractor => IsResponderGroupEligible(DispatchResponderGroup.EXTERNAL_CONTRACTOR);
    public bool CanSelectEmergency => IsResponderGroupEligible(DispatchResponderGroup.EMERGENCY_SERVICES);

    public Brush PlantResourceBorder => SelectedResponderGroup == DispatchResponderGroup.PLANT_WORKFORCE ? TealBrush : DefaultBorderBrush;
    public Brush ContractorResourceBorder => SelectedResponderGroup == DispatchResponderGroup.EXTERNAL_CONTRACTOR ? TealBrush : DefaultBorderBrush;
    public Brush EmergencyResourceBorder => SelectedResponderGroup == DispatchResponderGroup.EMERGENCY_SERVICES ? RedBrush : DefaultBorderBrush;

    public ActionButtonLifecycleState PlantResourceActionState => ActionButtonDispatch.ResolveInstantToggle(SelectedResponderGroup == DispatchResponderGroup.PLANT_WORKFORCE);
    public ActionButtonLifecycleState ContractorResourceActionState => ActionButtonDispatch.ResolveInstantToggle(SelectedResponderGroup == DispatchResponderGroup.EXTERNAL_CONTRACTOR);
    public ActionButtonLifecycleState EmergencyResourceActionState => ActionButtonDispatch.ResolveInstantToggle(SelectedResponderGroup == DispatchResponderGroup.EMERGENCY_SERVICES, isEmergencyChoice: true);

    private bool IsImmediatePriorityLocked =>
        SelectedResourceType == DispatchResourceType.EMERGENCY_SERVICES
        || string.Equals(SelectedTemplate?.TemplateId, "pw-emergency-safety-inspection", StringComparison.OrdinalIgnoreCase);

    public bool CanSelectNonEmergencyPriority => !IsImmediatePriorityLocked;
    public Visibility MaintenanceWindowHintVisibility => Visibility.Collapsed;
    public string MaintenanceWindowHintText =>
        ScadaMainViewModel.BuildMaintenanceWindowHint(_session.CurrentSnapshot.PlantBessGrid.SafeForecast24h);
    public Visibility SchedulePanelVisibility =>
        !IsImmediatePriorityLocked && SelectedPriority == DispatchPriority.SCHEDULE
            ? Visibility.Visible
            : Visibility.Collapsed;
    public Visibility DueDateStepperVisibility => SchedulePanelVisibility;

    public Brush SchedulePriorityBorder => SelectedPriority == DispatchPriority.SCHEDULE ? TealBrush : DefaultBorderBrush;
    public Brush NormalPriorityBorder => SelectedPriority == DispatchPriority.NORMAL ? TealBrush : DefaultBorderBrush;
    public Brush EmergencyPriorityBorder => SelectedPriority == DispatchPriority.EMERGENCY ? RedBrush : DefaultBorderBrush;

    public ActionButtonLifecycleState SchedulePriorityActionState => ActionButtonDispatch.ResolveInstantToggle(SelectedPriority == DispatchPriority.SCHEDULE);
    public ActionButtonLifecycleState NormalPriorityActionState => ActionButtonDispatch.ResolveInstantToggle(SelectedPriority == DispatchPriority.NORMAL);
    public ActionButtonLifecycleState EmergencyPriorityActionState => ActionButtonDispatch.ResolveInstantToggle(SelectedPriority == DispatchPriority.EMERGENCY);

    // Exception-only outer card border
    public Brush PreviewCardBorderBrush => SelectedResponderGroup == DispatchResponderGroup.EMERGENCY_SERVICES
        ? RedBrush
        : NeutralCardBorderBrush;
    public Brush TicketCardBorderBrush => PreviewCardBorderBrush;

    // Right sidebar DETAILS bindings
    public string DetailProjectKey => ActivePage?.ProjectKey ?? _selectedProjectScope.ProjectKey;
    public Brush DetailProjectKeyBrush => DispatchPriorityFormatter.GetProjectKeyVisuals(DetailProjectKey).Fg;
    public Brush DetailProjectKeyBg => DispatchPriorityFormatter.GetProjectKeyVisuals(DetailProjectKey).Bg;
    public Brush DetailProjectKeyBorder => DispatchPriorityFormatter.GetProjectKeyVisuals(DetailProjectKey).Border;
    public string DetailProjectTarget => ActivePage?.ProjectTarget ?? (SelectedTargetTier == DispatchTargetTier.PLANT_WIDE ? "SITE-WIDE" : (SelectedLocation?.LocationId ?? "--"));
    public string DetailStatusBadge => _currentPageIndex > 0 ? "DRAFT (CHILD)" : "DRAFT";
    public Brush DetailStatusBrush => GreyBrush;
    public Brush DetailStatusBg => GreyBgBrush;

    public Visibility TeamPickerVisibility => Visibility.Visible;
    public Visibility TeamReadOnlyVisibility => Visibility.Collapsed;
    public string TeamReadOnlyBadge => DispatchPriorityFormatter.FormatTeamLabel(SelectedResponderGroup);
    public Brush TeamReadOnlyBrush => PreviewProviderBrush;
    public Brush TeamReadOnlyBg => PreviewProviderBg;

    public Visibility AssigneePickerVisibility =>
        SelectedResponderGroup is DispatchResponderGroup.PLANT_WORKFORCE or DispatchResponderGroup.EXTERNAL_CONTRACTOR
            ? Visibility.Visible
            : Visibility.Collapsed;
    public Visibility AssigneeReadOnlyVisibility =>
        AssigneePickerVisibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
    public string AssigneeReadOnlyText => "Auto Assigned";

    public Visibility PriorityPickerVisibility => Visibility.Visible;
    public Visibility PriorityReadOnlyVisibility => Visibility.Collapsed;
    public string PriorityReadOnlyBadge => DispatchPriorityFormatter.FormatLabel(SelectedPriority);
    public Brush PriorityReadOnlyBrush => DispatchPriorityFormatter.GetForegroundBrush(SelectedPriority);
    public Brush PriorityReadOnlyBg => DispatchPriorityFormatter.GetBackgroundBrush(SelectedPriority);
    public Brush TicketPriorityAccentBrush => ScadaMainViewModel.ResolveWorkOrderPriorityPipBrush(PriorityReadOnlyBadge);

    public string SafetyBadge => ActivePage?.SafetyBadge ?? PreviewLotoBadge;
    public Brush SafetyBrush => ActivePage?.SafetyBrush ?? PreviewLotoBrush;
    public Brush SafetyBg => ActivePage?.SafetyBg ?? PreviewLotoBg;
    public string SafetyDetailText => ActivePage?.SafetyDetail ?? _safetyDetailText;

    public string DueDateDisplay { get => _dueDateDisplay; private set => SetProperty(ref _dueDateDisplay, value); }

    // Title, Description & Metrics (unified with WorkTicketView)
    public string TicketTitleDisplay => ActivePage?.TitleDisplay ?? PreviewTitle;
    public string TicketTitleCodeDisplay => DispatchPriorityFormatter.SplitFormattedTitle(TicketTitleDisplay).CodePart;
    public string TicketTitleNameDisplay => DispatchPriorityFormatter.SplitFormattedTitle(TicketTitleDisplay).NamePart;
    public Visibility TicketSubtitleVisibility => Visibility.Collapsed;
    public string TicketSubtitleDisplay => string.Empty;
    public string TicketDescriptionDisplay => ActivePage?.DescriptionDisplay ?? PreviewDescription;
    public string DescriptionLocationMeta
    {
        get
        {
            if (SelectedTargetTier == DispatchTargetTier.PLANT_WIDE && _currentPageIndex == 0)
            {
                return "SITE-WIDE • All Site Sectors";
            }
            string targetId = DetailProjectTarget;
            var loc = _allLocations.FirstOrDefault(l => string.Equals(l.LocationId, targetId, StringComparison.OrdinalIgnoreCase)) ?? SelectedLocation;
            return loc is not null ? $"{loc.LocationId} • {loc.CompassSector}" : targetId;
        }
    }
    public string DescriptionSiteAccessText => string.IsNullOrWhiteSpace(PreviewOrientationLine)
        ? string.Empty
        : $"Site access: {PreviewOrientationLine}";
    public Visibility DescriptionSiteAccessVisibility => string.IsNullOrWhiteSpace(PreviewOrientationLine) ? Visibility.Collapsed : Visibility.Visible;
    public string DescriptionLiveStatusText => string.Empty;
    public Visibility DescriptionLiveStatusVisibility => Visibility.Collapsed;

    public string MetricCostHeaderLabel => "ESTIMATED COST";
    public string MetricCostDisplay => ActivePage?.CostDisplay ?? _metricCostDisplay;
    public Brush MetricCostBrush => DispatchPriorityFormatter.EstimatedCostBrush; // ALWAYS Sky Blue #38BDF8!
    public string MetricCostSubline => ActivePage?.CostSubline ?? _metricCostSubline;
    public string MetricTimingDisplay => ActivePage?.TimingDisplay ?? _metricTimingDisplay;
    public string MetricTimingSubline => ActivePage?.TimingSubline ?? _metricTimingSubline;

    // Linked tickets (grouped Parent & Child)
    public Visibility ParentLinksGroupVisibility => ParentLinkedTickets.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ChildLinksGroupVisibility => ChildLinkedTickets.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public string ParentLinksGroupHeader => _currentPageIndex > 0 ? "is child of (Master Fleet Sweep)" : "is child of (Parent Ticket)";
    public string ChildLinksGroupHeader => _previewPages.Count > 1 && _currentPageIndex == 0
        ? $"is parent of ({ChildLinkedTickets.Count} linked tickets)"
        : "is parent of (Child Tickets)";
    public string LinkedTicketsCountLabel => $"({LinkedTickets.Count})";
    public Visibility LinkedTicketsEmptyVisibility => LinkedTickets.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility CanLinkTicketsVisibility => _currentPageIndex == 0 ? Visibility.Visible : Visibility.Collapsed;

    public string OperatorNotesStatusTag => "Optional";
    public Brush OperatorNotesStatusBrush => GreyBrush;

    // Logistics bindings
    public Visibility LogisticsSectionVisibility => PreviewLogisticsVisibility;
    public string LogisticsSummaryText => PreviewLogisticsLine;
    public Visibility CreateExpediteCheckVisibility => PreviewLogisticsVisibility;
    public Visibility LiveExpediteButtonVisibility => Visibility.Collapsed;
    public bool CanExpediteShipment => false;
    public string ExpediteShipmentButtonLabel => string.Empty;

    // Legacy compatibility preview properties
    public string PreviewProviderBadge { get => _previewProviderBadge; private set => SetProperty(ref _previewProviderBadge, value); }
    public Brush PreviewProviderBrush { get => _previewProviderBrush; private set => SetProperty(ref _previewProviderBrush, value); }
    public Brush PreviewProviderBg { get => _previewProviderBg; private set => SetProperty(ref _previewProviderBg, value); }
    public string PreviewTitle { get => _previewTitle; private set => SetProperty(ref _previewTitle, value); }
    public string PreviewLocationLine { get => _previewLocationLine; private set => SetProperty(ref _previewLocationLine, value); }
    public string PreviewOrientationLine { get => _previewOrientationLine; private set => SetProperty(ref _previewOrientationLine, value); }
    public string PreviewLotoBadge { get => _previewLotoBadge; private set => SetProperty(ref _previewLotoBadge, value); }
    public Brush PreviewLotoBrush { get => _previewLotoBrush; private set => SetProperty(ref _previewLotoBrush, value); }
    public Brush PreviewLotoBg { get => _previewLotoBg; private set => SetProperty(ref _previewLotoBg, value); }
    public string PreviewCrewAssignmentLine { get => _previewCrewAssignmentLine; private set => SetProperty(ref _previewCrewAssignmentLine, value); }
    public Brush PreviewCrewNoticeBrush { get => _previewCrewNoticeBrush; private set => SetProperty(ref _previewCrewNoticeBrush, value); }
    public string PreviewEtaLine { get => _previewEtaLine; private set => SetProperty(ref _previewEtaLine, value); }
    public string PreviewCostLine { get => _previewCostLine; private set => SetProperty(ref _previewCostLine, value); }
    public Brush PreviewCostBrush => DispatchPriorityFormatter.EstimatedCostBrush;
    public string PreviewDescription { get => _previewDescription; private set => SetProperty(ref _previewDescription, value); }

    public bool ExpeditedFreight
    {
        get => _expeditedFreight;
        set
        {
            if (SetProperty(ref _expeditedFreight, value))
            {
                RefreshPreview();
            }
        }
    }

    public string PreviewLogisticsLine { get => _previewLogisticsLine; private set => SetProperty(ref _previewLogisticsLine, value); }
    public string ExpediteCheckboxLabel { get => _expediteCheckboxLabel; private set => SetProperty(ref _expediteCheckboxLabel, value); }
    public Visibility PreviewLogisticsVisibility { get => _previewLogisticsVisibility; private set => SetProperty(ref _previewLogisticsVisibility, value); }

    public bool CanDispatch =>
        SelectedTemplate is not null
        && (SelectedTargetTier == DispatchTargetTier.PLANT_WIDE
            || (SelectedLocation is not null
                && (SelectedTargetTier != DispatchTargetTier.CONTROLLER_SUBSYSTEM || SelectedController is not null)
                && (SelectedTargetTier != DispatchTargetTier.SENSOR || SelectedSensor is not null)));

    public string? DraftParentWorkOrderId => _draftParentWorkOrderId;
    public IReadOnlyList<string> DraftChildWorkOrderIds => _draftChildWorkOrderIds;

    public IReadOnlyList<TicketLinkCandidateItem> BuildLinkCandidates()
    {
        var snap = _session.CurrentSnapshot;
        var orders = snap.WorkEmergency.WorkOrders ?? Array.Empty<WorkOrderRecord>();
        var list = new List<TicketLinkCandidateItem>();
        foreach (var o in orders)
        {
            if (o.Status is WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED)
            {
                continue;
            }

            bool isCurrentlyParent = string.Equals(_draftParentWorkOrderId, o.WorkOrderId, StringComparison.OrdinalIgnoreCase);
            bool isCurrentlyChild = _draftChildWorkOrderIds.Contains(o.WorkOrderId, StringComparer.OrdinalIgnoreCase);
            bool canBeParent = !isCurrentlyParent && !isCurrentlyChild;
            bool canBeChild = !isCurrentlyParent && !isCurrentlyChild;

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
        if (string.IsNullOrWhiteSpace(targetWorkOrderId))
        {
            errorMessage = "Select a valid active work order.";
            return false;
        }

        string id = targetWorkOrderId.Trim();
        var orders = _session.CurrentSnapshot.WorkEmergency.WorkOrders ?? Array.Empty<WorkOrderRecord>();
        var target = orders.FirstOrDefault(o => string.Equals(o.WorkOrderId, id, StringComparison.OrdinalIgnoreCase));
        if (target is null)
        {
            errorMessage = $"Work order '{id}' was not found.";
            return false;
        }

        if (target.Status is WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED)
        {
            errorMessage = $"Closed or failed work order '{target.WorkOrderId}' cannot be linked.";
            return false;
        }

        if (isParentLink)
        {
            if (_draftChildWorkOrderIds.Contains(target.WorkOrderId, StringComparer.OrdinalIgnoreCase))
            {
                errorMessage = $"Ticket '{target.WorkOrderId}' is already linked as a child.";
                return false;
            }
            _draftParentWorkOrderId = target.WorkOrderId;
        }
        else
        {
            if (string.Equals(_draftParentWorkOrderId, target.WorkOrderId, StringComparison.OrdinalIgnoreCase))
            {
                errorMessage = $"Ticket '{target.WorkOrderId}' is already linked as the parent.";
                return false;
            }
            if (!_draftChildWorkOrderIds.Contains(target.WorkOrderId, StringComparer.OrdinalIgnoreCase))
            {
                _draftChildWorkOrderIds.Add(target.WorkOrderId);
            }
        }

        RebuildLinkedTicketRows();
        return true;
    }

    public bool TryHandleLinkedTicketClick(string workOrderId)
    {
        int pageIdx = _previewPages.FindIndex(p => string.Equals(p.PreviewId, workOrderId, StringComparison.OrdinalIgnoreCase));
        if (pageIdx >= 0)
        {
            _currentPageIndex = pageIdx;
            ApplyActivePreviewPage();
            return true;
        }
        return false;
    }

    private void RemoveDraftLink(string workOrderId)
    {
        if (string.Equals(_draftParentWorkOrderId, workOrderId, StringComparison.OrdinalIgnoreCase))
        {
            _draftParentWorkOrderId = null;
        }
        else
        {
            _draftChildWorkOrderIds.RemoveAll(id => string.Equals(id, workOrderId, StringComparison.OrdinalIgnoreCase));
        }

        RebuildLinkedTicketRows();
    }

    public CommandEnvelope? BuildDispatchCommand()
    {
        if (!CanDispatch || SelectedTemplate is null) return null;

        var snap = _session.CurrentSnapshot;
        string targetEntityId = SelectedTargetTier == DispatchTargetTier.PLANT_WIDE
            ? "SITE-WIDE"
            : SelectedLocation!.LocationId;

        var payload = new Dictionary<string, string>
        {
            ["templateId"] = SelectedTemplate.TemplateId,
            ["resourceType"] = SelectedTemplate.ResourceType.ToString(),
            ["dispatchPriority"] = SelectedPriority.ToString(),
            ["targetSubsystem"] = SelectedTemplate.MappedSubsystem.ToString(),
            ["workType"] = SelectedTemplate.MappedWorkType.ToString(),
            ["emergencyAgency"] = SelectedTemplate.EmergencyAgency.ToString(),
            ["emergencyRole"] = SelectedTemplate.EmergencyRole.ToString(),
            ["scheduledLeadDays"] = ScheduledLeadDays.ToString(CultureInfo.InvariantCulture),
            ["targetTier"] = SelectedTargetTier.ToString(),
            ["responderGroup"] = SelectedResponderGroup.ToString(),
            ["jobActionType"] = SelectedTemplate.EffectiveJobActionType.ToString()
        };

        if (!string.IsNullOrWhiteSpace(OperatorNotes))
        {
            payload["operatorNotes"] = OperatorNotes.Trim();
        }

        bool isExt05Job = SelectedResponderGroup == DispatchResponderGroup.EXTERNAL_CONTRACTOR
            && SelectedCrewAssignee is { IsAutoAssigned: false } selCrew
            && CrewExperiencePolicy.IsSecurityContractor(selCrew.CrewId)
            && CrewExperiencePolicy.CanSecurityContractorHandleTemplate(SelectedTemplate);
        bool isExt04Job = !isExt05Job
            && SelectedResponderGroup == DispatchResponderGroup.EXTERNAL_CONTRACTOR
            && CrewExperiencePolicy.CanContractWindTechHandleTemplate(SelectedTemplate);
        if (isExt05Job)
        {
            payload["requestedCrewId"] = CrewExperiencePolicy.SecurityContractorCrewId;
            payload["resourceType"] = DispatchResourceType.EXTERNAL_CONTRACTOR.ToString();
            payload["responderGroup"] = DispatchResponderGroup.EXTERNAL_CONTRACTOR.ToString();
        }
        else if (isExt04Job)
        {
            payload["requestedCrewId"] = CrewExperiencePolicy.ContractWindTechCrewId;
            payload["resourceType"] = DispatchResourceType.EXTERNAL_CONTRACTOR.ToString();
            payload["responderGroup"] = DispatchResponderGroup.EXTERNAL_CONTRACTOR.ToString();
        }
        else if (SelectedResponderGroup == DispatchResponderGroup.PLANT_WORKFORCE
            && SelectedCrewAssignee is { IsAutoAssigned: false } pinnedCrew)
        {
            payload["requestedCrewId"] = pinnedCrew.CrewId;
        }

        if (!string.IsNullOrWhiteSpace(_draftParentWorkOrderId))
        {
            payload["parentWorkOrderId"] = _draftParentWorkOrderId;
        }

        if (_draftChildWorkOrderIds.Count > 0)
        {
            payload["linkedChildWorkOrderIds"] = string.Join(",", _draftChildWorkOrderIds);
        }

        if (SelectedTargetTier == DispatchTargetTier.CONTROLLER_SUBSYSTEM && SelectedController is not null)
        {
            payload["targetControllerModuleId"] = SelectedController.ControllerModuleId;
        }
        else if (SelectedTargetTier == DispatchTargetTier.SENSOR && SelectedSensor is not null)
        {
            payload["targetSensorId"] = SelectedSensor.SensorId;
            if (!string.IsNullOrWhiteSpace(SelectedSensor.ControllerModuleId))
            {
                payload["targetControllerModuleId"] = SelectedSensor.ControllerModuleId;
            }
        }

        if (_expeditedFreight)
        {
            payload["expeditedFreight"] = "true";
        }

        CommandType cmdType = SelectedTemplate.ResourceType == DispatchResourceType.EMERGENCY_SERVICES
            ? CommandType.DISPATCH_EMERGENCY_SERVICE
            : (SelectedTemplate.MappedWorkType == WorkOrderType.LONGEVITY_INSPECTION
                ? CommandType.BOOK_INSPECTION_SERVICE
                : CommandType.CREATE_WORK_ORDER);

        return new CommandEnvelope(
            CommandId: $"disp-{snap.Tick}-{Guid.NewGuid():N}"[..24],
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: targetEntityId,
            CommandType: cmdType,
            Payload: payload);
    }

    private string CurrentAllFilterLabel =>
        _selectedResponderGroup == DispatchResponderGroup.EMERGENCY_SERVICES
            ? AllAgenciesFilterLabel
            : AllActionsFilterLabel;

    private PreviewPageEntry? ActivePage =>
        _previewPages.Count > 0 && _currentPageIndex >= 0 && _currentPageIndex < _previewPages.Count
            ? _previewPages[_currentPageIndex]
            : null;

    private void RebuildCrewAssigneeChoicesForCurrentContext(bool resetSelectionToDefault = false)
    {
        bool prevSuppress = _suppressCascade;
        _suppressCascade = true;
        try
        {
            string? previousCrewId = !resetSelectionToDefault && _selectedCrewAssignee is { IsAutoAssigned: false } prev ? prev.CrewId : null;
            var roster = _session.CurrentSnapshot.WorkEmergency.CrewRoster
                ?? DispatchCatalog.CreateInitialCrewRoster(_catalog);
            var desired = new List<(string CrewId, string DisplayLabel, bool IsAuto)>();

            if (_selectedResponderGroup == DispatchResponderGroup.PLANT_WORKFORCE)
            {
                desired.Add((TicketCrewAssigneeChoice.AutoAssigned.CrewId, TicketCrewAssigneeChoice.AutoAssigned.DisplayLabel, true));
                foreach (var c in roster
                    .Where(static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE && !c.IsRemoteMutualAid)
                    .OrderBy(static c => c.EffectiveUnitCode, StringComparer.OrdinalIgnoreCase))
                {
                    string shortTitle = CrewExperiencePolicy.GetShortTitle(c.ExperienceTier);
                    desired.Add((
                        c.CrewId,
                        $"{c.EffectiveUnitCode} - {c.EffectiveDisplayName} [{shortTitle}] ({c.Status}, {c.FatiguePct:F0}%)",
                        false));
                }
            }
            else if (_selectedResponderGroup == DispatchResponderGroup.EXTERNAL_CONTRACTOR)
            {
                var contractorTemplates = GetTemplatesEligibleForResponder(DispatchResponderGroup.EXTERNAL_CONTRACTOR);
                var siteMode = _session.CurrentSnapshot.WeatherSite.SiteAccessMode;
                string? targetLocId = SelectedLocation?.LocationId;
                foreach (var c in roster
                    .Where(static c => c.ResourceType == DispatchResourceType.EXTERNAL_CONTRACTOR && !c.IsRemoteMutualAid)
                    .OrderBy(static c => c.EffectiveUnitCode, StringComparer.OrdinalIgnoreCase))
                {
                    if (!contractorTemplates.Any(t => CrewExperiencePolicy.MatchesContractorForTemplate(c.CrewId, t)))
                    {
                        continue;
                    }

                    if (CrewExperiencePolicy.IsSecurityContractor(c.CrewId)
                        && !string.IsNullOrWhiteSpace(targetLocId)
                        && !CrewExperiencePolicy.IsLocationAllowedForSecurityContractor(targetLocId, siteMode))
                    {
                        continue;
                    }

                    string label = CrewExperiencePolicy.IsContractWindTech(c.CrewId)
                        ? $"{c.EffectiveUnitCode} - Wind Tech Contractor [Tier III] ({c.Status}, {c.FatiguePct:F0}%)"
                        : $"{c.EffectiveUnitCode} - {c.EffectiveDisplayName} ({c.Status}, {c.FatiguePct:F0}%)";
                    desired.Add((c.CrewId, label, false));
                }
            }
            else
            {
                desired.Add((TicketCrewAssigneeChoice.AutoAssigned.CrewId, TicketCrewAssigneeChoice.AutoAssigned.DisplayLabel, true));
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

            if (_selectedResponderGroup == DispatchResponderGroup.PLANT_WORKFORCE)
            {
                _selectedCrewAssignee = !string.IsNullOrWhiteSpace(previousCrewId)
                    ? AvailableCrewAssignees.FirstOrDefault(c => string.Equals(c.CrewId, previousCrewId, StringComparison.OrdinalIgnoreCase))
                        ?? TicketCrewAssigneeChoice.AutoAssigned
                    : TicketCrewAssigneeChoice.AutoAssigned;
            }
            else if (_selectedResponderGroup == DispatchResponderGroup.EXTERNAL_CONTRACTOR)
            {
                _selectedCrewAssignee = !string.IsNullOrWhiteSpace(previousCrewId)
                    ? AvailableCrewAssignees.FirstOrDefault(c => string.Equals(c.CrewId, previousCrewId, StringComparison.OrdinalIgnoreCase))
                        ?? AvailableCrewAssignees.FirstOrDefault()
                        ?? TicketCrewAssigneeChoice.AutoAssigned
                    : AvailableCrewAssignees.FirstOrDefault() ?? TicketCrewAssigneeChoice.AutoAssigned;
            }
            else
            {
                _selectedCrewAssignee = TicketCrewAssigneeChoice.AutoAssigned;
            }

            OnPropertyChanged(nameof(SelectedCrewAssignee));
        }
        finally
        {
            _suppressCascade = prevSuppress;
        }
    }

    private void SyncBestContractorAssigneeForSelectedTemplate()
    {
        if (_selectedResponderGroup != DispatchResponderGroup.EXTERNAL_CONTRACTOR || _selectedTemplate is null)
        {
            return;
        }

        string? bestCrewId = CrewExperiencePolicy.ResolveBestContractorCrewIdForTemplate(_selectedTemplate);
        var match = !string.IsNullOrWhiteSpace(bestCrewId)
            ? AvailableCrewAssignees.FirstOrDefault(c => string.Equals(c.CrewId, bestCrewId, StringComparison.OrdinalIgnoreCase))
            : null;
        match ??= AvailableCrewAssignees.FirstOrDefault();
        if (match is null || ReferenceEquals(match, _selectedCrewAssignee))
        {
            return;
        }

        bool prevSuppress = _suppressCascade;
        _suppressCascade = true;
        try
        {
            _selectedCrewAssignee = match;
            OnPropertyChanged(nameof(SelectedCrewAssignee));
        }
        finally
        {
            _suppressCascade = prevSuppress;
        }
    }

    private static TicketProjectScopeChoice ResolveScopeChoice(DispatchTargetTier tier, bool isLocationScope) => tier switch
    {
        DispatchTargetTier.PLANT_WIDE => TicketProjectScopeChoice.StandardChoices[0],
        DispatchTargetTier.ASSET_LOCATION => isLocationScope
            ? TicketProjectScopeChoice.StandardChoices[1]
            : TicketProjectScopeChoice.StandardChoices[2],
        DispatchTargetTier.CONTROLLER_SUBSYSTEM => TicketProjectScopeChoice.StandardChoices[3],
        DispatchTargetTier.SENSOR => TicketProjectScopeChoice.StandardChoices[4],
        _ => TicketProjectScopeChoice.StandardChoices[2]
    };

    private void RebuildFromTier(
        string? preferredLocationId,
        string? preferredControllerId,
        string? preferredSensorId,
        DispatchResponderGroup? preferredResponder,
        string? preferredTemplateId)
    {
        _suppressCascade = true;
        try
        {
            AvailableLocations.Clear();
            if (_selectedTargetTier == DispatchTargetTier.PLANT_WIDE)
            {
                AvailableLocations.Add(SiteWideLocation);
                _selectedLocation = SiteWideLocation;
            }
            else if (_selectedTargetTier == DispatchTargetTier.CONTROLLER_SUBSYSTEM)
            {
                var ctrlHosts = BuildControllersForAllHosts().Select(static c => c.HostEntityId).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var loc in _allLocations.Where(l => ctrlHosts.Contains(l.LocationId)).OrderBy(static l => l.LocationId, StringComparer.OrdinalIgnoreCase))
                {
                    AvailableLocations.Add(loc);
                }
                _selectedLocation = (!string.IsNullOrWhiteSpace(preferredLocationId)
                    ? AvailableLocations.FirstOrDefault(l => string.Equals(l.LocationId, preferredLocationId, StringComparison.OrdinalIgnoreCase))
                    : null) ?? AvailableLocations.FirstOrDefault();
            }
            else if (_selectedTargetTier == DispatchTargetTier.SENSOR)
            {
                var sensorHosts = _allSensors.Select(static s => s.HostEntityId).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var loc in _allLocations.Where(l => sensorHosts.Contains(l.LocationId)).OrderBy(static l => l.LocationId, StringComparer.OrdinalIgnoreCase))
                {
                    AvailableLocations.Add(loc);
                }
                _selectedLocation = (!string.IsNullOrWhiteSpace(preferredLocationId)
                    ? AvailableLocations.FirstOrDefault(l => string.Equals(l.LocationId, preferredLocationId, StringComparison.OrdinalIgnoreCase))
                    : null) ?? AvailableLocations.FirstOrDefault();
            }
            else
            {
                var scoped = _allLocations
                    .Where(l => l.IsPhysicalLocation == _isLocationScope)
                    .OrderBy(static l => l.LocationId, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (scoped.Count == 0)
                {
                    scoped = _allLocations.OrderBy(static l => l.LocationId, StringComparer.OrdinalIgnoreCase).ToList();
                }

                foreach (var loc in scoped)
                {
                    AvailableLocations.Add(loc);
                }

                _selectedLocation = (!string.IsNullOrWhiteSpace(preferredLocationId)
                    ? AvailableLocations.FirstOrDefault(l => string.Equals(l.LocationId, preferredLocationId, StringComparison.OrdinalIgnoreCase))
                    : null) ?? AvailableLocations.FirstOrDefault();
            }

            OnPropertyChanged(nameof(SelectedLocation));
            RebuildControllersAndSensors(preferredControllerId, preferredSensorId);
            RebuildRespondersAndJobs(preferredResponder, preferredTemplateId, narrowFilterToPreferredTemplate: !string.IsNullOrWhiteSpace(preferredTemplateId));
            NotifySelectionVisuals();
        }
        finally
        {
            _suppressCascade = false;
        }
    }

    private void RebuildControllersAndSensors(string? preferredControllerId, string? preferredSensorId)
    {
        bool prevSuppress = _suppressCascade;
        _suppressCascade = true;
        try
        {
            AvailableControllers.Clear();
            AvailableSensors.Clear();
            _selectedController = null;
            _selectedSensor = null;

            if (_selectedLocation is not null && _selectedTargetTier == DispatchTargetTier.CONTROLLER_SUBSYSTEM)
            {
                PopulateControllersForLocation(_selectedLocation.LocationId, filterToSensorOwners: false, preferredControllerId);
            }
            else if (_selectedLocation is not null && _selectedTargetTier == DispatchTargetTier.SENSOR)
            {
                // If a specific sensor was requested, infer its controller so the Tier-3 breadcrumb matches!
                if (string.IsNullOrWhiteSpace(preferredControllerId) && !string.IsNullOrWhiteSpace(preferredSensorId))
                {
                    preferredControllerId = _allSensors
                        .FirstOrDefault(s => string.Equals(s.SensorId, preferredSensorId, StringComparison.OrdinalIgnoreCase))
                        ?.ControllerModuleId;
                }

                PopulateControllersForLocation(_selectedLocation.LocationId, filterToSensorOwners: true, preferredControllerId);
                RebuildSensorsForCurrentController(preferredSensorId);
            }

            OnPropertyChanged(nameof(SelectedController));
            OnPropertyChanged(nameof(SelectedSensor));
        }
        finally
        {
            _suppressCascade = prevSuppress;
        }
    }

    private void PopulateControllersForLocation(string locationId, bool filterToSensorOwners, string? preferredControllerId)
    {
        var healthMap = _session.CurrentSnapshot.SystemHealth
            .ToDictionary(static h => h.ModuleId, StringComparer.OrdinalIgnoreCase);

        HashSet<string>? sensorControllerIds = filterToSensorOwners
            ? _allSensors
                .Where(s => string.Equals(s.HostEntityId, locationId, StringComparison.OrdinalIgnoreCase))
                .Select(static s => s.ControllerModuleId)
                .Where(static id => !string.IsNullOrWhiteSpace(id))
                .ToHashSet(StringComparer.OrdinalIgnoreCase)
            : null;

        var hostControllers = GetControllersForHost(locationId).ToList();
        foreach (var mod in hostControllers)
        {
            if (sensorControllerIds is not null && !sensorControllerIds.Contains(mod.ControllerModuleId))
            {
                continue;
            }
            var state = healthMap.TryGetValue(mod.SupervisionModuleId, out var rec)
                ? rec.HealthState
                : SupervisionHealthState.ONLINE;
            AvailableControllers.Add(new DispatchControllerChoice(
                ControllerModuleId: mod.ControllerModuleId,
                ComponentKey: mod.ComponentKey,
                DisplayName: mod.DisplayName,
                HealthState: state,
                DisplayLabel: $"{mod.ControllerModuleId} [{state}]"));
        }

        // Fallback if a host has sensors referencing a controller ID not returned above
        if (sensorControllerIds is not null && AvailableControllers.Count == 0)
        {
            foreach (var cid in sensorControllerIds.OrderBy(static x => x, StringComparer.OrdinalIgnoreCase))
            {
                var firstSens = _allSensors.First(s => string.Equals(s.ControllerModuleId, cid, StringComparison.OrdinalIgnoreCase));
                AvailableControllers.Add(new DispatchControllerChoice(
                    ControllerModuleId: cid,
                    ComponentKey: firstSens.ComponentKey,
                    DisplayName: cid,
                    HealthState: SupervisionHealthState.ONLINE,
                    DisplayLabel: $"[{cid}] {firstSens.ComponentKey}"));
            }
        }

        _selectedController = (!string.IsNullOrWhiteSpace(preferredControllerId)
            ? AvailableControllers.FirstOrDefault(c => string.Equals(c.ControllerModuleId, preferredControllerId, StringComparison.OrdinalIgnoreCase))
            : null) ?? AvailableControllers.FirstOrDefault();
    }

    private void RebuildSensorsForCurrentController(string? preferredSensorId)
    {
        bool prevSuppress = _suppressCascade;
        _suppressCascade = true;
        try
        {
            AvailableSensors.Clear();
            _selectedSensor = null;

            if (_selectedLocation is not null)
            {
                var hostSensors = _allSensors
                    .Where(s => string.Equals(s.HostEntityId, _selectedLocation.LocationId, StringComparison.OrdinalIgnoreCase));

                if (_selectedController is not null)
                {
                    var byCtrl = hostSensors
                        .Where(s => string.Equals(s.ControllerModuleId, _selectedController.ControllerModuleId, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    if (byCtrl.Count > 0)
                    {
                        hostSensors = byCtrl;
                    }
                }

                foreach (var sens in hostSensors.OrderBy(static s => s.SensorId, StringComparer.OrdinalIgnoreCase))
                {
                    AvailableSensors.Add(new DispatchSensorChoice(
                        SensorId: sens.SensorId,
                        ControllerModuleId: sens.ControllerModuleId,
                        ComponentKey: sens.ComponentKey,
                        SensorName: sens.SensorName,
                        StatusLabel: sens.StatusLabel,
                        DisplayLabel: $"{sens.SensorId} [{sens.StatusLabel}]"));
                }

                _selectedSensor = (!string.IsNullOrWhiteSpace(preferredSensorId)
                    ? AvailableSensors.FirstOrDefault(s => string.Equals(s.SensorId, preferredSensorId, StringComparison.OrdinalIgnoreCase))
                    : null) ?? AvailableSensors.FirstOrDefault();
            }

            OnPropertyChanged(nameof(SelectedSensor));
        }
        finally
        {
            _suppressCascade = prevSuppress;
        }
    }

    private void RebuildRespondersAndJobs(
        DispatchResponderGroup? preferredResponder,
        string? preferredTemplateId,
        bool narrowFilterToPreferredTemplate = false)
    {
        bool prevSuppress = _suppressCascade;
        _suppressCascade = true;
        try
        {
            var eligibleGroups = Enum.GetValues<DispatchResponderGroup>()
                .Where(IsResponderGroupEligible)
                .ToHashSet();

            if (preferredResponder.HasValue && eligibleGroups.Contains(preferredResponder.Value))
            {
                _selectedResponderGroup = preferredResponder.Value;
            }
            else if (!eligibleGroups.Contains(_selectedResponderGroup))
            {
                _selectedResponderGroup = eligibleGroups.FirstOrDefault();
            }

            if (_selectedResponderGroup == DispatchResponderGroup.EMERGENCY_SERVICES)
            {
                _selectedPriority = DispatchPriority.EMERGENCY;
                OnPropertyChanged(nameof(SelectedPriority));
            }

            OnPropertyChanged(nameof(SelectedResponderGroup));
            OnPropertyChanged(nameof(SelectedResourceType));
            _contractorRoleFilterCrewId = null;
            RebuildCrewAssigneeChoicesForCurrentContext(resetSelectionToDefault: _selectedResponderGroup == DispatchResponderGroup.EMERGENCY_SERVICES);
            RebuildJobActionsAndTemplates(preferredTemplateId, narrowFilterToPreferredTemplate);
        }
        finally
        {
            _suppressCascade = prevSuppress;
        }
    }

    private void RebuildJobActionsAndTemplates(string? preferredTemplateId, bool narrowFilterToPreferredTemplate = false)
    {
        bool prevSuppress = _suppressCascade;
        _suppressCascade = true;
        try
        {
            var forResponder = GetTemplatesEligibleForResponder(_selectedResponderGroup).ToList();
            if (_selectedResponderGroup == DispatchResponderGroup.EXTERNAL_CONTRACTOR
                && !string.IsNullOrWhiteSpace(_contractorRoleFilterCrewId))
            {
                forResponder = forResponder
                    .Where(t => CrewExperiencePolicy.MatchesContractorForTemplate(_contractorRoleFilterCrewId, t))
                    .ToList();
            }

            bool is911 = _selectedResponderGroup == DispatchResponderGroup.EMERGENCY_SERVICES;
            string allLabel = is911 ? AllAgenciesFilterLabel : AllActionsFilterLabel;

            var prefMatch = narrowFilterToPreferredTemplate && !string.IsNullOrWhiteSpace(preferredTemplateId)
                ? forResponder.FirstOrDefault(t => string.Equals(t.TemplateId, preferredTemplateId, StringComparison.OrdinalIgnoreCase))
                : null;
            string nextFilter = prefMatch is not null
                ? (is911
                    ? DispatchOrderTemplate.FormatAgencyLabel(prefMatch.EmergencyAgency)
                    : DispatchOrderTemplate.FormatActionLabel(prefMatch.EffectiveJobActionType))
                : allLabel;

            // Keep index 0 pinned without issuing CollectionChanged Reset or dropping WPF SelectedIndex to -1
            if (AvailableJobActionFilters.Count == 0)
            {
                AvailableJobActionFilters.Add(allLabel);
            }
            else if (!string.Equals(AvailableJobActionFilters[0], allLabel, StringComparison.Ordinal))
            {
                AvailableJobActionFilters.Insert(0, allLabel);
            }

            if (!string.Equals(_selectedJobActionFilter, allLabel, StringComparison.Ordinal))
            {
                _selectedJobActionFilter = allLabel;
                OnPropertyChanged(nameof(SelectedJobActionFilter));
            }

            for (int i = AvailableJobActionFilters.Count - 1; i >= 1; i--)
            {
                AvailableJobActionFilters.RemoveAt(i);
            }

            if (is911)
            {
                EmergencyAgencyType[] agencyOrder =
                [
                    EmergencyAgencyType.POLICE,
                    EmergencyAgencyType.FIRE,
                    EmergencyAgencyType.EMS,
                    EmergencyAgencyType.SAR
                ];
                foreach (var agency in agencyOrder)
                {
                    if (forResponder.Any(t => t.EmergencyAgency == agency))
                    {
                        AvailableJobActionFilters.Add(DispatchOrderTemplate.FormatAgencyLabel(agency));
                    }
                }
            }
            else
            {
                DispatchJobActionType[] actionOrder =
                [
                    DispatchJobActionType.INSP,
                    DispatchJobActionType.TEST,
                    DispatchJobActionType.SERV,
                    DispatchJobActionType.OVHL,
                    DispatchJobActionType.PTRL
                ];
                foreach (var act in actionOrder)
                {
                    if (forResponder.Any(t => t.EffectiveJobActionType == act))
                    {
                        AvailableJobActionFilters.Add(DispatchOrderTemplate.FormatActionLabel(act));
                    }
                }
            }

            _selectedJobActionFilter = AvailableJobActionFilters.Contains(nextFilter) ? nextFilter : allLabel;
            OnPropertyChanged(nameof(SelectedJobActionFilter));
            OnPropertyChanged(nameof(SelectedWorkOrderType));
            SyncFilterChipSelection();

            RebuildTemplatesForAction(preferredTemplateId);
        }
        finally
        {
            _suppressCascade = prevSuppress;
        }
    }

    private void SyncFilterChipSelection()
    {
        FilterChips.Clear();
        foreach (var label in AvailableJobActionFilters)
        {
            FilterChips.Add(new TicketFilterChipItem(
                Key: label,
                Label: label,
                IsSelected: string.Equals(label, _selectedJobActionFilter, StringComparison.OrdinalIgnoreCase)));
        }
    }

    private void RebuildTemplatesForAction(string? preferredTemplateId)
    {
        bool prevSuppress = _suppressCascade;
        _suppressCascade = true;
        try
        {
            bool is911 = _selectedResponderGroup == DispatchResponderGroup.EMERGENCY_SERVICES;
            string allLabel = is911 ? AllAgenciesFilterLabel : AllActionsFilterLabel;

            var baseForResponder = GetTemplatesEligibleForResponder(_selectedResponderGroup);
            if (_selectedResponderGroup == DispatchResponderGroup.EXTERNAL_CONTRACTOR
                && !string.IsNullOrWhiteSpace(_contractorRoleFilterCrewId))
            {
                baseForResponder = baseForResponder
                    .Where(t => CrewExperiencePolicy.MatchesContractorForTemplate(_contractorRoleFilterCrewId, t))
                    .ToList();
            }

            var forResponder = baseForResponder
                .Where(t => string.Equals(_selectedJobActionFilter, allLabel, StringComparison.OrdinalIgnoreCase)
                    || (is911
                        ? string.Equals(DispatchOrderTemplate.FormatAgencyLabel(t.EmergencyAgency), _selectedJobActionFilter, StringComparison.OrdinalIgnoreCase)
                        : string.Equals(DispatchOrderTemplate.FormatActionLabel(t.EffectiveJobActionType), _selectedJobActionFilter, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(static t => t.EffectiveJobActionType.ToString(), StringComparer.Ordinal)
                .ThenBy(static t => t.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (_selectedTemplate is not null)
            {
                _selectedTemplate = null;
                OnPropertyChanged(nameof(SelectedTemplate));
            }

            AvailableTemplates.Clear();
            foreach (var t in forResponder)
            {
                AvailableTemplates.Add(t);
            }

            _selectedTemplate = (!string.IsNullOrWhiteSpace(preferredTemplateId)
                ? AvailableTemplates.FirstOrDefault(t => string.Equals(t.TemplateId, preferredTemplateId, StringComparison.OrdinalIgnoreCase))
                : null) ?? AvailableTemplates.FirstOrDefault();

            if (_selectedResponderGroup == DispatchResponderGroup.EXTERNAL_CONTRACTOR)
            {
                SyncBestContractorAssigneeForSelectedTemplate();
            }

            EnforceImmediatePriorityLockIfNeeded();
            OnPropertyChanged(nameof(SelectedTemplate));
            OnPropertyChanged(nameof(SelectedResourceType));
            OnPropertyChanged(nameof(CanDispatch));
        }
        finally
        {
            _suppressCascade = prevSuppress;
        }
    }

    private IReadOnlyList<DispatchOrderTemplate> GetTemplatesEligibleForCurrentTarget()
    {
        if (_selectedTargetTier == DispatchTargetTier.PLANT_WIDE)
        {
            return _siteTemplates
                .Where(static t => t.EffectiveAllowedTiers.Contains(DispatchTargetTier.PLANT_WIDE))
                .ToList();
        }

        if (_selectedLocation is null)
        {
            return Array.Empty<DispatchOrderTemplate>();
        }

        var byLocation = _siteTemplates
            .Where(t => t.EffectiveAllowedTiers.Contains(_selectedTargetTier)
                && t.AllowedLocationCategories.Contains(_selectedLocation.Category)
                && t.MatchesLocationId(_selectedLocation.LocationId))
            .ToList();

        if (_selectedTargetTier == DispatchTargetTier.CONTROLLER_SUBSYSTEM && _selectedController is not null)
        {
            string compKey = _selectedController.ComponentKey;
            var exactCtrlMatches = byLocation
                .Where(t => t.EffectiveAllowedControllerKeys.Count == 0
                    || t.EffectiveAllowedControllerKeys.Contains(compKey, StringComparer.OrdinalIgnoreCase))
                .ToList();
            if (exactCtrlMatches.Count > 0)
            {
                return exactCtrlMatches;
            }
        }

        return byLocation;
    }

    private IReadOnlyList<DispatchOrderTemplate> GetTemplatesEligibleForResponder(DispatchResponderGroup group)
    {
        var eligible = GetTemplatesEligibleForCurrentTarget();
        if (group == DispatchResponderGroup.EXTERNAL_CONTRACTOR)
        {
            return eligible
                .Where(static t => t.EffectiveResponderGroup == DispatchResponderGroup.EXTERNAL_CONTRACTOR
                    || CrewExperiencePolicy.CanContractWindTechHandleTemplate(t))
                .ToList();
        }

        return eligible
            .Where(t => t.EffectiveResponderGroup == group)
            .ToList();
    }

    private bool IsResponderGroupEligible(DispatchResponderGroup group) =>
        GetTemplatesEligibleForResponder(group).Count > 0;

    private IEnumerable<ControllerModuleDefinition> BuildControllersForAllHosts()
    {
        var plantGrid = _session.CurrentSnapshot.PlantBessGrid;
        foreach (var t in _session.CurrentSnapshot.TurbineFleet.Turbines)
        {
            foreach (var m in ControllerModuleCatalog.CreateTurbineModules(t.TurbineId, t.Archetype))
            {
                yield return m;
            }
        }
        foreach (var m in ControllerModuleCatalog.PlantModules)
        {
            if (DispatchCatalog.IsElectricalLocationCommissioned(m.HostEntityId, plantGrid))
            {
                yield return m;
            }
        }
        foreach (var m in ControllerModuleCatalog.WeatherModules)
        {
            yield return m;
        }
    }

    private IEnumerable<ControllerModuleDefinition> GetControllersForHost(string hostEntityId)
    {
        var plantGrid = _session.CurrentSnapshot.PlantBessGrid;
        var turbine = _session.CurrentSnapshot.TurbineFleet.Turbines
            .FirstOrDefault(t => string.Equals(t.TurbineId, hostEntityId, StringComparison.OrdinalIgnoreCase));
        if (turbine is not null)
        {
            return ControllerModuleCatalog.CreateTurbineModules(turbine.TurbineId, turbine.Archetype);
        }

        if (!DispatchCatalog.IsElectricalLocationCommissioned(hostEntityId, plantGrid))
        {
            return Array.Empty<ControllerModuleDefinition>();
        }

        bool isBessYard = string.Equals(hostEntityId, "BES-001", StringComparison.OrdinalIgnoreCase);
        return ControllerModuleCatalog.PlantModules
            .Concat(ControllerModuleCatalog.WeatherModules)
            .Where(m => DispatchCatalog.IsElectricalLocationCommissioned(m.HostEntityId, plantGrid)
                && (string.Equals(m.HostEntityId, hostEntityId, StringComparison.OrdinalIgnoreCase)
                    || (isBessYard && m.HostEntityId.StartsWith("BES-", StringComparison.OrdinalIgnoreCase))));
    }

    private static DispatchResourceType MapResponderToResourceType(DispatchResponderGroup group) => group switch
    {
        DispatchResponderGroup.EMERGENCY_SERVICES => DispatchResourceType.EMERGENCY_SERVICES,
        DispatchResponderGroup.EXTERNAL_CONTRACTOR => DispatchResourceType.EXTERNAL_CONTRACTOR,
        _ => DispatchResourceType.PLANT_WORKFORCE
    };

    private void NotifySelectionVisuals()
    {
        OnPropertyChanged(nameof(PlantWideBannerVisibility));
        OnPropertyChanged(nameof(LocationPickerVisibility));
        OnPropertyChanged(nameof(BreadcrumbLocationVisibility));
        OnPropertyChanged(nameof(ControllerPickerVisibility));
        OnPropertyChanged(nameof(BreadcrumbControllerVisibility));
        OnPropertyChanged(nameof(SensorPickerVisibility));
        OnPropertyChanged(nameof(BreadcrumbSensorVisibility));
        OnPropertyChanged(nameof(TierPlantBorder));
        OnPropertyChanged(nameof(TierAssetBorder));
        OnPropertyChanged(nameof(TierControllerBorder));
        OnPropertyChanged(nameof(TierSensorBorder));
        OnPropertyChanged(nameof(TierPlantActionState));
        OnPropertyChanged(nameof(TierAssetActionState));
        OnPropertyChanged(nameof(TierControllerActionState));
        OnPropertyChanged(nameof(TierSensorActionState));
        OnPropertyChanged(nameof(CanSelectPlantCrew));
        OnPropertyChanged(nameof(CanSelectContractor));
        OnPropertyChanged(nameof(CanSelectEmergency));
        OnPropertyChanged(nameof(PlantResourceBorder));
        OnPropertyChanged(nameof(ContractorResourceBorder));
        OnPropertyChanged(nameof(EmergencyResourceBorder));
        OnPropertyChanged(nameof(PlantResourceActionState));
        OnPropertyChanged(nameof(ContractorResourceActionState));
        OnPropertyChanged(nameof(EmergencyResourceActionState));
        OnPropertyChanged(nameof(AssigneePickerVisibility));
        OnPropertyChanged(nameof(AssigneeReadOnlyVisibility));
        OnPropertyChanged(nameof(CanSelectNonEmergencyPriority));
        OnPropertyChanged(nameof(MaintenanceWindowHintVisibility));
        OnPropertyChanged(nameof(MaintenanceWindowHintText));
        OnPropertyChanged(nameof(SchedulePanelVisibility));
        OnPropertyChanged(nameof(DueDateStepperVisibility));
        OnPropertyChanged(nameof(SchedulePriorityBorder));
        OnPropertyChanged(nameof(NormalPriorityBorder));
        OnPropertyChanged(nameof(EmergencyPriorityBorder));
        OnPropertyChanged(nameof(SchedulePriorityActionState));
        OnPropertyChanged(nameof(NormalPriorityActionState));
        OnPropertyChanged(nameof(EmergencyPriorityActionState));
        OnPropertyChanged(nameof(PreviewCardBorderBrush));
        OnPropertyChanged(nameof(TicketCardBorderBrush));
        OnPropertyChanged(nameof(CanDispatch));
    }

    public void RefreshTheme()
    {
        NotifySelectionVisuals();
        RefreshPreview();
    }

    private static SolidColorBrush Freeze(Color color) => ScadaThemePalette.Freeze(color);
}
