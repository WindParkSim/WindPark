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
    DispatchResponderGroup? ResponderGroup = null);

public sealed record DispatchControllerChoice(
    string ControllerModuleId,
    string ComponentKey,
    string DisplayName,
    SupervisionHealthState HealthState,
    string DisplayLabel);

public sealed record DispatchSensorChoice(
    string SensorId,
    string ControllerModuleId,
    string ComponentKey,
    string SensorName,
    string StatusLabel,
    string DisplayLabel);

/// <summary>
/// BL-051 4-Tier Hierarchy-First CMMS Ticketing &amp; Dispatch Console ViewModel.
/// Step 1: Select Target Scope Tier (Plant-Wide -> Asset/Unit -> OT Controller -> Sensor) &amp; Target.
/// Step 2: Select Qualified Responder Team (CMMS role grouping over existing 3 crew pools).
/// Step 3: Select Standardized Job Action Verb &amp; Matching Work Order Ticket.
/// Step 4: Select Priority / Timing &amp; Review Live Ticket Preview.
/// </summary>
public sealed class DispatchOrderViewModel : ObservableBase
{
    private static readonly Brush TealBrush = Freeze(Color.FromRgb(45, 212, 191));
    private static readonly Brush TealBgBrush = Freeze(Color.FromRgb(12, 42, 44));
    private static readonly Brush BlueBrush = Freeze(Color.FromRgb(56, 189, 248));
    private static readonly Brush BlueBgBrush = Freeze(Color.FromRgb(15, 41, 66));
    private static readonly Brush AmberBrush = Freeze(Color.FromRgb(250, 204, 21));
    private static readonly Brush AmberBgBrush = Freeze(Color.FromRgb(54, 42, 12));
    private static readonly Brush RedBrush = Freeze(Color.FromRgb(244, 63, 94));
    private static readonly Brush RedBgBrush = Freeze(Color.FromRgb(74, 17, 29));
    private static readonly Brush GreyBrush = Freeze(Color.FromRgb(156, 163, 175));
    private static readonly Brush GreyBgBrush = Freeze(Color.FromRgb(54, 62, 74));
    private static readonly Brush DefaultBorderBrush = Freeze(Color.FromRgb(51, 70, 92));

    private static readonly SiteLocationDefinition SiteWideLocation = new(
        LocationId: "SITE-WIDE",
        DisplayName: "Entire WindPark Facility (Master + Linked Child Tickets)",
        Category: SiteLocationCategory.GROUNDS_INFRASTRUCTURE,
        CompassSector: "All Site Sectors",
        RelativeOrientationNote: "Expands automatically into a live Master Ticket plus individual child work orders for each unit or zone.",
        RequiresLoto: false,
        LotoScope: LotoScope.NONE);

    private const string AllJobActionsLabel = "All Job Actions";

    private readonly ISimulationSessionHost _session;
    private readonly DispatchCatalogPreset _catalog;
    private readonly IReadOnlyList<SiteLocationDefinition> _allLocations;
    private readonly IReadOnlyList<DispatchOrderTemplate> _siteTemplates;
    private readonly IReadOnlyList<ScadaSensorStatusItem> _allSensors;

    private DispatchTargetTier _selectedTargetTier = DispatchTargetTier.ASSET_LOCATION;
    private SiteLocationDefinition? _selectedLocation;
    private DispatchControllerChoice? _selectedController;
    private DispatchSensorChoice? _selectedSensor;
    private DispatchResponderGroup _selectedResponderGroup = DispatchResponderGroup.PLANT_WORKFORCE;
    private string _selectedJobActionFilter = AllJobActionsLabel;
    private DispatchOrderTemplate? _selectedTemplate;
    private DispatchPriority _selectedPriority = DispatchPriority.SCHEDULE;
    private int _scheduledLeadDays = DispatchPricingPolicy.MinScheduledLeadDays;
    private string _operatorNotes = string.Empty;
    private bool _expeditedFreight;
    private bool _suppressCascade;

    private string _previewLogisticsLine = string.Empty;
    private string _expediteCheckboxLabel = "Expedited Freight (-50% Parts ETA)";
    private Visibility _previewLogisticsVisibility = Visibility.Collapsed;
    private string _previewProviderBadge = "ON-SITE PLANT CREW";
    private Brush _previewProviderBrush = TealBrush;
    private Brush _previewProviderBg = TealBgBrush;
    private string _previewTitle = string.Empty;
    private string _previewLocationLine = string.Empty;
    private string _previewOrientationLine = string.Empty;
    private string _previewLotoBadge = "REQUIRES TURBINE LOTO";
    private Brush _previewLotoBrush = AmberBrush;
    private Brush _previewLotoBg = AmberBgBrush;
    private string _previewCrewAssignmentLine = string.Empty;
    private Brush _previewCrewNoticeBrush = TealBrush;
    private string _previewEtaLine = string.Empty;
    private string _previewCostLine = string.Empty;
    private Brush _previewCostBrush = TealBrush;
    private string _previewDescription = string.Empty;

    public DispatchOrderViewModel(ISimulationSessionHost session, DispatchPrepopulateRequest? prepopulate = null)
    {
        _session = session;
        _catalog = DispatchCatalog.LoadDefault();
        var siteAccessMode = session.CurrentSnapshot.WeatherSite.SiteAccessMode;
        var bessRacks = session.CurrentSnapshot.PlantBessGrid.SafeSubstationTelemetry.SafeRacks;
        _allLocations = DispatchCatalog.BuildAllLocations(session.CurrentSnapshot.TurbineFleet.Turbines, _catalog, siteAccessMode, bessRacks);
        _siteTemplates = DispatchCatalog.GetTemplatesForSiteMode(siteAccessMode, _catalog);
        _allSensors = ScadaSensorStatusBuilder.BuildAllSensors(session.CurrentSnapshot);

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

        // Legacy compatibility command mapping onto the 3 primary Crew Status Report groups
        SelectResourceCommand = new RelayCommand(p =>
        {
            if (p is string raw && Enum.TryParse<DispatchResourceType>(raw, true, out var parsed))
            {
                SelectedResourceType = parsed;
            }
        });

        SelectPriorityCommand = new RelayCommand(p =>
        {
            if (SelectedResourceType == DispatchResourceType.EMERGENCY_SERVICES)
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

        // Determine initial prepopulation across the 4-tier hierarchy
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
            if (sens is not null && string.IsNullOrWhiteSpace(prefLocationId))
            {
                prefLocationId = sens.HostEntityId;
            }
        }
        else if (!string.IsNullOrWhiteSpace(prefControllerId))
        {
            _selectedTargetTier = DispatchTargetTier.CONTROLLER_SUBSYSTEM;
        }
        else if (foundTemplate is { PlantWideChildTemplateId: not null })
        {
            _selectedTargetTier = DispatchTargetTier.PLANT_WIDE;
        }
        else
        {
            _selectedTargetTier = DispatchTargetTier.ASSET_LOCATION;
        }

        if (prefResponder.HasValue)
        {
            var fallbackRes = foundTemplate?.ResourceType ?? prepopulate?.ResourceType ?? MapResponderToResourceType(prefResponder.Value);
            prefResponder = DispatchOrderTemplate.NormalizeResponderGroup(prefResponder.Value, fallbackRes);
        }
        else
        {
            if (foundTemplate is not null)
            {
                prefResponder = foundTemplate.EffectiveResponderGroup;
            }
            else if (prepopulate?.ResourceType is DispatchResourceType resType)
            {
                prefResponder = DispatchOrderTemplate.NormalizeResponderGroup(null, resType);
            }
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
        }

        RebuildFromTier(prefLocationId, prefControllerId, prefSensorId, prefResponder, prefTemplateId);
        RefreshPreview();
    }

    public ObservableCollection<SiteLocationDefinition> AvailableLocations { get; } = new();
    public ObservableCollection<DispatchControllerChoice> AvailableControllers { get; } = new();
    public ObservableCollection<DispatchSensorChoice> AvailableSensors { get; } = new();
    public ObservableCollection<string> AvailableJobActionFilters { get; } = new();
    public ObservableCollection<DispatchOrderTemplate> AvailableTemplates { get; } = new();

    // Legacy alias kept for compatibility with callers expecting AvailableWorkOrderTypes
    public ObservableCollection<string> AvailableWorkOrderTypes => AvailableJobActionFilters;

    public RelayCommand SelectTargetTierCommand { get; }
    public RelayCommand SelectResponderGroupCommand { get; }
    public RelayCommand SelectResourceCommand { get; }
    public RelayCommand SelectPriorityCommand { get; }
    public RelayCommand AdjustLeadDaysCommand { get; }

    public DispatchTargetTier SelectedTargetTier
    {
        get => _selectedTargetTier;
        set
        {
            if (SetProperty(ref _selectedTargetTier, value) && !_suppressCascade)
            {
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
                if (value == DispatchResponderGroup.EMERGENCY_SERVICES)
                {
                    _selectedPriority = DispatchPriority.EMERGENCY;
                    OnPropertyChanged(nameof(SelectedPriority));
                }
                RebuildJobActionsAndTemplates(null);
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
            string normalized = string.IsNullOrWhiteSpace(value) ? AllJobActionsLabel : value;
            if (SetProperty(ref _selectedJobActionFilter, normalized))
            {
                if (!_suppressCascade)
                {
                    RebuildTemplatesForAction(_selectedTemplate?.TemplateId);
                    RefreshPreview();
                }
            }
            else if (value is null || !string.Equals(value, normalized, StringComparison.Ordinal))
            {
                // If WPF's TwoWay ComboBox binding pushed null/empty while ItemsSource refreshed,
                // re-assert the canonical filter value so the dropdown never stays visually blank.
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
                OnPropertyChanged(nameof(CanDispatch));
                OnPropertyChanged(nameof(SelectedResourceType));
                NotifySelectionVisuals();
                RefreshPreview();
            }
        }
    }

    public DispatchPriority SelectedPriority
    {
        get => _selectedPriority;
        set
        {
            var effective = SelectedResourceType == DispatchResourceType.EMERGENCY_SERVICES
                ? DispatchPriority.EMERGENCY
                : value;
            if (SetProperty(ref _selectedPriority, effective))
            {
                NotifySelectionVisuals();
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
                OnPropertyChanged(nameof(CanDecrementLeadDays));
                OnPropertyChanged(nameof(CanIncrementLeadDays));
                RefreshPreview();
            }
        }
    }

    public bool CanDecrementLeadDays => ScheduledLeadDays > DispatchPricingPolicy.MinScheduledLeadDays;
    public bool CanIncrementLeadDays => ScheduledLeadDays < DispatchPricingPolicy.MaxScheduledLeadDays;

    public string ScheduledLeadDaysDisplay =>
        $"{ScheduledLeadDays} Days (Range {DispatchPricingPolicy.MinScheduledLeadDays}–{DispatchPricingPolicy.MaxScheduledLeadDays}d)";

    public string ScheduledLeadDiscountDisplay
    {
        get
        {
            double extraPct = DispatchPricingPolicy.ComputeLeadTimeAdditionalDiscountPct(ScheduledLeadDays) * 100.0;
            double totalOffPct = (1.0 - (DispatchPricingPolicy.ScheduleCostMultiplier * (1.0 - (extraPct / 100.0)))) * 100.0;
            return extraPct > 0.0
                ? $"Extra -{extraPct:F1}% Lead Discount (-{totalOffPct:F1}% Total Off Base • Max -10% Extra at 7d)"
                : "Base Scheduled Rate (-20.0% Off Base • Add lead days for up to -10% extra off at 7d)";
        }
    }

    public string OperatorNotes
    {
        get => _operatorNotes;
        set => SetProperty(ref _operatorNotes, value);
    }

    // Tier visibility & highlight borders
    public Visibility PlantWideBannerVisibility => SelectedTargetTier == DispatchTargetTier.PLANT_WIDE ? Visibility.Visible : Visibility.Collapsed;
    public Visibility LocationPickerVisibility => SelectedTargetTier != DispatchTargetTier.PLANT_WIDE ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ControllerPickerVisibility => SelectedTargetTier == DispatchTargetTier.CONTROLLER_SUBSYSTEM ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SensorPickerVisibility => SelectedTargetTier == DispatchTargetTier.SENSOR ? Visibility.Visible : Visibility.Collapsed;

    public Brush TierPlantBorder => SelectedTargetTier == DispatchTargetTier.PLANT_WIDE ? TealBrush : DefaultBorderBrush;
    public Brush TierAssetBorder => SelectedTargetTier == DispatchTargetTier.ASSET_LOCATION ? TealBrush : DefaultBorderBrush;
    public Brush TierControllerBorder => SelectedTargetTier == DispatchTargetTier.CONTROLLER_SUBSYSTEM ? TealBrush : DefaultBorderBrush;
    public Brush TierSensorBorder => SelectedTargetTier == DispatchTargetTier.SENSOR ? TealBrush : DefaultBorderBrush;

    public ScadaButtonVisualState TierPlantVisualState => SelectedTargetTier == DispatchTargetTier.PLANT_WIDE ? ScadaButtonVisualState.Selected : ScadaButtonVisualState.Normal;
    public ScadaButtonVisualState TierAssetVisualState => SelectedTargetTier == DispatchTargetTier.ASSET_LOCATION ? ScadaButtonVisualState.Selected : ScadaButtonVisualState.Normal;
    public ScadaButtonVisualState TierControllerVisualState => SelectedTargetTier == DispatchTargetTier.CONTROLLER_SUBSYSTEM ? ScadaButtonVisualState.Selected : ScadaButtonVisualState.Normal;
    public ScadaButtonVisualState TierSensorVisualState => SelectedTargetTier == DispatchTargetTier.SENSOR ? ScadaButtonVisualState.Selected : ScadaButtonVisualState.Normal;

    // Responder enablement & highlight borders (filtered live by Target Scope across the 3 primary Crew Status Report groups)
    public bool CanSelectPlantCrew => IsResponderGroupEligible(DispatchResponderGroup.PLANT_WORKFORCE);
    public bool CanSelectContractor => IsResponderGroupEligible(DispatchResponderGroup.EXTERNAL_CONTRACTOR);
    public bool CanSelectEmergency => IsResponderGroupEligible(DispatchResponderGroup.EMERGENCY_SERVICES);

    public Brush PlantResourceBorder => SelectedResponderGroup == DispatchResponderGroup.PLANT_WORKFORCE ? TealBrush : DefaultBorderBrush;
    public Brush ContractorResourceBorder => SelectedResponderGroup == DispatchResponderGroup.EXTERNAL_CONTRACTOR ? TealBrush : DefaultBorderBrush;
    public Brush EmergencyResourceBorder => SelectedResponderGroup == DispatchResponderGroup.EMERGENCY_SERVICES ? RedBrush : DefaultBorderBrush;

    public ScadaButtonVisualState PlantResourceVisualState => SelectedResponderGroup == DispatchResponderGroup.PLANT_WORKFORCE ? ScadaButtonVisualState.Selected : ScadaButtonVisualState.Normal;
    public ScadaButtonVisualState ContractorResourceVisualState => SelectedResponderGroup == DispatchResponderGroup.EXTERNAL_CONTRACTOR ? ScadaButtonVisualState.Selected : ScadaButtonVisualState.Normal;
    public ScadaButtonVisualState EmergencyResourceVisualState => SelectedResponderGroup == DispatchResponderGroup.EMERGENCY_SERVICES ? ScadaButtonVisualState.EmergencySelected : ScadaButtonVisualState.Normal;

    public bool CanSelectNonEmergencyPriority => SelectedResourceType != DispatchResourceType.EMERGENCY_SERVICES;
    public Visibility MaintenanceWindowHintVisibility =>
        SelectedResourceType != DispatchResourceType.EMERGENCY_SERVICES ? Visibility.Visible : Visibility.Collapsed;
    public string MaintenanceWindowHintText =>
        ScadaMainViewModel.BuildMaintenanceWindowHint(_session.CurrentSnapshot.PlantBessGrid.SafeForecast24h);
    public Visibility SchedulePanelVisibility =>
        SelectedResourceType != DispatchResourceType.EMERGENCY_SERVICES && SelectedPriority == DispatchPriority.SCHEDULE
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Brush SchedulePriorityBorder => SelectedPriority == DispatchPriority.SCHEDULE ? TealBrush : DefaultBorderBrush;
    public Brush NormalPriorityBorder => SelectedPriority == DispatchPriority.NORMAL ? TealBrush : DefaultBorderBrush;
    public Brush EmergencyPriorityBorder => SelectedPriority == DispatchPriority.EMERGENCY ? TealBrush : DefaultBorderBrush;

    public ScadaButtonVisualState SchedulePriorityVisualState => SelectedPriority == DispatchPriority.SCHEDULE ? ScadaButtonVisualState.Selected : ScadaButtonVisualState.Normal;
    public ScadaButtonVisualState NormalPriorityVisualState => SelectedPriority == DispatchPriority.NORMAL ? ScadaButtonVisualState.Selected : ScadaButtonVisualState.Normal;
    public ScadaButtonVisualState EmergencyPriorityVisualState => SelectedPriority == DispatchPriority.EMERGENCY ? ScadaButtonVisualState.Selected : ScadaButtonVisualState.Normal;

    // Exception-only outer card border for Preview: neutral slate unless active Emergency dispatch
    private static readonly Brush NeutralCardBorderBrush = Freeze(Color.FromRgb(38, 52, 69));
    public Brush PreviewCardBorderBrush => SelectedResponderGroup == DispatchResponderGroup.EMERGENCY_SERVICES
        ? RedBrush
        : NeutralCardBorderBrush;

    // Preview bindings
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
    public Brush PreviewCostBrush { get => _previewCostBrush; private set => SetProperty(ref _previewCostBrush, value); }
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
                foreach (var loc in _allLocations.OrderBy(static l => l.LocationId, StringComparer.OrdinalIgnoreCase))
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
                var healthMap = _session.CurrentSnapshot.SystemHealth
                    .ToDictionary(static h => h.ModuleId, StringComparer.OrdinalIgnoreCase);

                foreach (var mod in GetControllersForHost(_selectedLocation.LocationId))
                {
                    var state = healthMap.TryGetValue(mod.SupervisionModuleId, out var rec)
                        ? rec.HealthState
                        : SupervisionHealthState.ONLINE;
                    AvailableControllers.Add(new DispatchControllerChoice(
                        ControllerModuleId: mod.ControllerModuleId,
                        ComponentKey: mod.ComponentKey,
                        DisplayName: mod.DisplayName,
                        HealthState: state,
                        DisplayLabel: $"[{mod.ControllerModuleId} • {state}] {mod.DisplayName}"));
                }

                _selectedController = (!string.IsNullOrWhiteSpace(preferredControllerId)
                    ? AvailableControllers.FirstOrDefault(c => string.Equals(c.ControllerModuleId, preferredControllerId, StringComparison.OrdinalIgnoreCase))
                    : null) ?? AvailableControllers.FirstOrDefault();
            }
            else if (_selectedLocation is not null && _selectedTargetTier == DispatchTargetTier.SENSOR)
            {
                foreach (var sens in _allSensors
                    .Where(s => string.Equals(s.HostEntityId, _selectedLocation.LocationId, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(static s => s.SensorId, StringComparer.OrdinalIgnoreCase))
                {
                    AvailableSensors.Add(new DispatchSensorChoice(
                        SensorId: sens.SensorId,
                        ControllerModuleId: sens.ControllerModuleId,
                        ComponentKey: sens.ComponentKey,
                        SensorName: sens.SensorName,
                        StatusLabel: sens.StatusLabel,
                        DisplayLabel: $"[{sens.SensorId} • {sens.StatusLabel}] {sens.SensorName}"));
                }

                _selectedSensor = (!string.IsNullOrWhiteSpace(preferredSensorId)
                    ? AvailableSensors.FirstOrDefault(s => string.Equals(s.SensorId, preferredSensorId, StringComparison.OrdinalIgnoreCase))
                    : null) ?? AvailableSensors.FirstOrDefault();
            }

            OnPropertyChanged(nameof(SelectedController));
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
            var eligibleForScope = GetTemplatesEligibleForCurrentTarget();
            var eligibleGroups = eligibleForScope
                .Select(static t => t.EffectiveResponderGroup)
                .Distinct()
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
            var forResponder = GetTemplatesEligibleForCurrentTarget()
                .Where(t => t.EffectiveResponderGroup == _selectedResponderGroup)
                .ToList();

            var prefMatch = narrowFilterToPreferredTemplate && !string.IsNullOrWhiteSpace(preferredTemplateId)
                ? forResponder.FirstOrDefault(t => string.Equals(t.TemplateId, preferredTemplateId, StringComparison.OrdinalIgnoreCase))
                : null;
            string nextFilter = prefMatch is not null
                ? FormatJobActionFilterLabel(prefMatch.EffectiveJobActionType)
                : AllJobActionsLabel;

            // Keep "All Job Actions" permanently pinned at index 0 so switching responder teams
            // never clears index 0 (which would cause WPF ComboBox.SelectedItem to drop to blank).
            if (AvailableJobActionFilters.Count == 0)
            {
                AvailableJobActionFilters.Add(AllJobActionsLabel);
            }
            else if (!string.Equals(AvailableJobActionFilters[0], AllJobActionsLabel, StringComparison.Ordinal))
            {
                AvailableJobActionFilters.Insert(0, AllJobActionsLabel);
            }

            // Move selection onto pinned index 0 BEFORE removing previous responder actions at index >= 1
            // so WPF never removes the currently selected item from under the ComboBox.
            if (!string.Equals(_selectedJobActionFilter, AllJobActionsLabel, StringComparison.Ordinal))
            {
                _selectedJobActionFilter = AllJobActionsLabel;
                OnPropertyChanged(nameof(SelectedJobActionFilter));
            }

            for (int i = AvailableJobActionFilters.Count - 1; i >= 1; i--)
            {
                AvailableJobActionFilters.RemoveAt(i);
            }

            foreach (var act in forResponder
                .Select(static t => t.EffectiveJobActionType)
                .Distinct()
                .OrderBy(static a => a.ToString(), StringComparer.Ordinal))
            {
                AvailableJobActionFilters.Add(FormatJobActionFilterLabel(act));
            }

            _selectedJobActionFilter = nextFilter;
            OnPropertyChanged(nameof(SelectedJobActionFilter));
            OnPropertyChanged(nameof(SelectedWorkOrderType));

            RebuildTemplatesForAction(preferredTemplateId);
        }
        finally
        {
            _suppressCascade = prevSuppress;
        }
    }

    private void RebuildTemplatesForAction(string? preferredTemplateId)
    {
        bool prevSuppress = _suppressCascade;
        _suppressCascade = true;
        try
        {
            var forResponder = GetTemplatesEligibleForCurrentTarget()
                .Where(t => t.EffectiveResponderGroup == _selectedResponderGroup)
                .Where(t => string.Equals(_selectedJobActionFilter, AllJobActionsLabel, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(FormatJobActionFilterLabel(t.EffectiveJobActionType), _selectedJobActionFilter, StringComparison.OrdinalIgnoreCase))
                .OrderBy(static t => t.EffectiveJobActionType.ToString(), StringComparer.Ordinal)
                .ThenBy(static t => t.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            // Clear SelectedTemplate before resetting AvailableTemplates so WPF ComboBox cleanly re-selects
            // even when the same DispatchOrderTemplate reference remains selected after a filter change.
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
                && t.AllowedLocationCategories.Contains(_selectedLocation.Category))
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

    private bool IsResponderGroupEligible(DispatchResponderGroup group) =>
        GetTemplatesEligibleForCurrentTarget().Any(t => t.EffectiveResponderGroup == group);

    private IEnumerable<ControllerModuleDefinition> BuildControllersForAllHosts()
    {
        foreach (var t in _session.CurrentSnapshot.TurbineFleet.Turbines)
        {
            foreach (var m in ControllerModuleCatalog.CreateTurbineModules(t.TurbineId, t.Archetype))
            {
                yield return m;
            }
        }
        foreach (var m in ControllerModuleCatalog.PlantModules)
        {
            yield return m;
        }
        foreach (var m in ControllerModuleCatalog.WeatherModules)
        {
            yield return m;
        }
    }

    private IEnumerable<ControllerModuleDefinition> GetControllersForHost(string hostEntityId)
    {
        var turbine = _session.CurrentSnapshot.TurbineFleet.Turbines
            .FirstOrDefault(t => string.Equals(t.TurbineId, hostEntityId, StringComparison.OrdinalIgnoreCase));
        if (turbine is not null)
        {
            return ControllerModuleCatalog.CreateTurbineModules(turbine.TurbineId, turbine.Archetype);
        }

        // Multi-Unit Equipment Grouping Rule: BESS rack cell I/O modules (BES-101..104) roll up under BES-001!
        bool isBessYard = string.Equals(hostEntityId, "BES-001", StringComparison.OrdinalIgnoreCase);
        return ControllerModuleCatalog.PlantModules
            .Concat(ControllerModuleCatalog.WeatherModules)
            .Where(m => string.Equals(m.HostEntityId, hostEntityId, StringComparison.OrdinalIgnoreCase)
                || (isBessYard && m.HostEntityId.StartsWith("BES-", StringComparison.OrdinalIgnoreCase)));
    }

    private static string FormatJobActionFilterLabel(DispatchJobActionType action) =>
        $"[{action}] {DispatchOrderTemplate.FormatActionLabel(action)}";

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
        OnPropertyChanged(nameof(ControllerPickerVisibility));
        OnPropertyChanged(nameof(SensorPickerVisibility));
        OnPropertyChanged(nameof(TierPlantBorder));
        OnPropertyChanged(nameof(TierAssetBorder));
        OnPropertyChanged(nameof(TierControllerBorder));
        OnPropertyChanged(nameof(TierSensorBorder));
        OnPropertyChanged(nameof(TierPlantVisualState));
        OnPropertyChanged(nameof(TierAssetVisualState));
        OnPropertyChanged(nameof(TierControllerVisualState));
        OnPropertyChanged(nameof(TierSensorVisualState));
        OnPropertyChanged(nameof(CanSelectPlantCrew));
        OnPropertyChanged(nameof(CanSelectContractor));
        OnPropertyChanged(nameof(CanSelectEmergency));
        OnPropertyChanged(nameof(PlantResourceBorder));
        OnPropertyChanged(nameof(ContractorResourceBorder));
        OnPropertyChanged(nameof(EmergencyResourceBorder));
        OnPropertyChanged(nameof(PlantResourceVisualState));
        OnPropertyChanged(nameof(ContractorResourceVisualState));
        OnPropertyChanged(nameof(EmergencyResourceVisualState));
        OnPropertyChanged(nameof(CanSelectNonEmergencyPriority));
        OnPropertyChanged(nameof(MaintenanceWindowHintVisibility));
        OnPropertyChanged(nameof(MaintenanceWindowHintText));
        OnPropertyChanged(nameof(SchedulePanelVisibility));
        OnPropertyChanged(nameof(SchedulePriorityBorder));
        OnPropertyChanged(nameof(NormalPriorityBorder));
        OnPropertyChanged(nameof(EmergencyPriorityBorder));
        OnPropertyChanged(nameof(SchedulePriorityVisualState));
        OnPropertyChanged(nameof(NormalPriorityVisualState));
        OnPropertyChanged(nameof(EmergencyPriorityVisualState));
        OnPropertyChanged(nameof(PreviewCardBorderBrush));
        OnPropertyChanged(nameof(CanDispatch));
    }

    private void RefreshPreview()
    {
        var snap = _session.CurrentSnapshot;
        var roster = snap.WorkEmergency.CrewRoster ?? DispatchCatalog.CreateInitialCrewRoster(_catalog);
        var weather = snap.WeatherSite;

        (PreviewProviderBadge, PreviewProviderBrush, PreviewProviderBg) = SelectedResponderGroup switch
        {
            DispatchResponderGroup.EXTERNAL_CONTRACTOR => ("SPECIALIST CONTRACTOR", BlueBrush, BlueBgBrush),
            DispatchResponderGroup.EMERGENCY_SERVICES => ("EMERGENCY SERVICES (911)", RedBrush, RedBgBrush),
            _ => ("ON-SITE PLANT CREW", TealBrush, TealBgBrush)
        };

        if (!CanDispatch || SelectedTemplate is null)
        {
            PreviewTitle = "Select a target scope, responder team, and job action";
            PreviewDescription = "Select Tier 1 to 4 above to filter eligible responder teams and job actions.";
            PreviewLocationLine = "--";
            PreviewOrientationLine = string.Empty;
            return;
        }

        string locId = SelectedTargetTier == DispatchTargetTier.PLANT_WIDE ? "SITE-WIDE" : SelectedLocation!.LocationId;
        PreviewTitle = $"[{SelectedTemplate.EffectiveJobActionType}-{SelectedTemplate.EffectiveWorkOrderRoleCode}-{locId}] {SelectedTemplate.DisplayName}  [{SelectedPriority}]";
        PreviewDescription = SelectedTemplate.Description;

        bool expandsPlantWideChildren = SelectedTargetTier == DispatchTargetTier.PLANT_WIDE
            && !string.IsNullOrWhiteSpace(SelectedTemplate.PlantWideChildTemplateId);

        PreviewLocationLine = SelectedTargetTier switch
        {
            DispatchTargetTier.PLANT_WIDE when expandsPlantWideChildren => "Tier 1 (Plant-Wide)  →  [SITE-WIDE] Expands into Master + linked child tickets",
            DispatchTargetTier.PLANT_WIDE => "Tier 1 (Plant-Wide)  →  [SITE-WIDE] Single plant-wide briefing / control-room order",
            DispatchTargetTier.CONTROLLER_SUBSYSTEM when SelectedController is not null => $"Tier 3 (Controller)  →  {SelectedLocation!.LocationId} → {SelectedController.DisplayLabel}",
            DispatchTargetTier.SENSOR when SelectedSensor is not null => $"Tier 4 (Sensor)  →  {SelectedLocation!.LocationId} → {SelectedSensor.DisplayLabel}",
            _ => $"Tier 2 (Asset/Location)  →  {SelectedLocation!.CodedDisplayName} ({SelectedLocation.CompassSector})"
        };
        PreviewOrientationLine = SelectedTargetTier == DispatchTargetTier.PLANT_WIDE
            ? SiteWideLocation.RelativeOrientationNote
            : SelectedLocation!.RelativeOrientationNote;

        // LOTO badge
        if (SelectedResourceType == DispatchResourceType.EMERGENCY_SERVICES)
        {
            PreviewLotoBadge = "EMERGENCY ACCESS";
            PreviewLotoBrush = RedBrush;
            PreviewLotoBg = RedBgBrush;
        }
        else if (SelectedTargetTier == DispatchTargetTier.PLANT_WIDE && SelectedTemplate.RequiresLoto)
        {
            PreviewLotoBadge = "PER-UNIT TURBINE LOTO";
            PreviewLotoBrush = AmberBrush;
            PreviewLotoBg = AmberBgBrush;
        }
        else if (SelectedLocation?.LotoScope == LotoScope.TURBINE && SelectedTemplate.RequiresLoto)
        {
            PreviewLotoBadge = "REQUIRES TURBINE LOTO";
            PreviewLotoBrush = AmberBrush;
            PreviewLotoBg = AmberBgBrush;
        }
        else if (SelectedLocation?.LotoScope == LotoScope.ELECTRICAL_ASSET && SelectedTemplate.RequiresLoto)
        {
            PreviewLotoBadge = "REQUIRES ELECTRICAL LOTO";
            PreviewLotoBrush = AmberBrush;
            PreviewLotoBg = AmberBgBrush;
        }
        else if (SelectedTemplate.NonRecallable)
        {
            PreviewLotoBadge = "NO LOTO • NON-RECALLABLE (3h)";
            PreviewLotoBrush = AmberBrush;
            PreviewLotoBg = AmberBgBrush;
        }
        else
        {
            PreviewLotoBadge = "NO LOTO REQUIRED";
            PreviewLotoBrush = GreyBrush;
            PreviewLotoBg = GreyBgBrush;
        }

        // Cost preview
        int multiplier = expandsPlantWideChildren
            ? Math.Max(1, SelectedTemplate.PlantWideChildScope == PlantWideChildScope.ALL_TURBINES
                ? snap.TurbineFleet.Turbines.Count
                : (weather.SiteAccessMode == SiteAccessMode.OFFSHORE ? 3 : 4))
            : 1;
        double estCost;
        if (string.Equals(SelectedTemplate.TemplateId, "ec-bess-rack-cell-refresh", StringComparison.OrdinalIgnoreCase))
        {
            var racks = snap.PlantBessGrid.SafeSubstationTelemetry.SafeRacks;
            var targetRack = SelectedLocation is not null
                ? racks.FirstOrDefault(r => string.Equals(r.RackId, SelectedLocation.LocationId, StringComparison.OrdinalIgnoreCase))
                : null;
            targetRack ??= racks.OrderBy(static r => r.CellHealthPct).FirstOrDefault();
            double initialRackCapex = targetRack is not null && targetRack.InitialCapexUsd > 0.0
                ? targetRack.InitialCapexUsd
                : 1_300_000.0;
            estCost = ExpansionPricingPolicy.ComputeBessRackCellRefreshCostUsd(initialRackCapex);
        }
        else if (string.Equals(SelectedTemplate.TemplateId, "ec-diesel-fuel-delivery", StringComparison.OrdinalIgnoreCase))
        {
            var (_, bulkTotalUsd) = DispatchPricingPolicy.ComputeDieselRefuelPricing(
                snap.PlantBessGrid.DieselFuelReservePct,
                snap.PlantBessGrid.DieselTankCapacityGal,
                SelectedPriority,
                ScheduledLeadDays);
            estCost = bulkTotalUsd;
        }
        else
        {
            estCost = DispatchPricingPolicy.ComputeEstimatedCostUsd(SelectedTemplate, SelectedPriority, ScheduledLeadDays) * multiplier;
        }
        string scaleSuffix = expandsPlantWideChildren ? $" (across {multiplier} child tickets)" : string.Empty;
        if (string.Equals(SelectedTemplate.TemplateId, "ec-diesel-fuel-delivery", StringComparison.OrdinalIgnoreCase))
        {
            var (gallonsNeeded, _) = DispatchPricingPolicy.ComputeDieselRefuelPricing(
                snap.PlantBessGrid.DieselFuelReservePct,
                snap.PlantBessGrid.DieselTankCapacityGal,
                SelectedPriority,
                ScheduledLeadDays);
            scaleSuffix = $" ({gallonsNeeded:N0} gal @ ${DispatchPricingPolicy.DieselBulkPricePerGallonUsd:F2}/gal bulk + delivery)";
        }

        if (SelectedResourceType == DispatchResourceType.EMERGENCY_SERVICES)
        {
            PreviewCostLine = "$0 (Public Emergency Service; repeated needless dispatches incur municipal fines)";
            PreviewCostBrush = TealBrush;
        }
        else if (estCost <= 0.0 && SelectedResourceType == DispatchResourceType.PLANT_WORKFORCE)
        {
            PreviewCostLine = SelectedTemplate.NonRecallable
                ? "$0 (On-Site Plant Workforce Payroll • 3h Sentry • Slight fatigue + 90m recovery)"
                : $"$0 (Included in On-Site Plant Workforce Payroll{scaleSuffix})";
            PreviewCostBrush = TealBrush;
        }
        else
        {
            double extraPct = DispatchPricingPolicy.ComputeLeadTimeAdditionalDiscountPct(ScheduledLeadDays) * 100.0;
            string tierDesc = SelectedPriority switch
            {
                DispatchPriority.SCHEDULE => extraPct > 0.0
                    ? $"Lowest Cost (-20% Scheduled + Extra -{extraPct:F1}% Lead Discount)"
                    : "Lowest Cost (-20% Scheduled Discount)",
                DispatchPriority.EMERGENCY => "Highest Cost (+85% Emergency Premium)",
                _ => "Standard Response (+15%)"
            };
            PreviewCostLine = $"${estCost:N0}{scaleSuffix}  •  {tierDesc}";
            PreviewCostBrush = SelectedPriority == DispatchPriority.EMERGENCY ? RedBrush : (SelectedPriority == DispatchPriority.SCHEDULE ? TealBrush : AmberBrush);
        }

        // BL-011 Major-Component Parts & Heavy Crane / Jack-Up Vessel preview
        var logiSpec = MajorComponentLogisticsCatalog.ResolveForOrder(
            SelectedTemplate.TemplateId,
            SelectedTemplate.MappedWorkType,
            SelectedTemplate.MappedSubsystem,
            weather.SiteAccessMode);
        if (logiSpec is not null)
        {
            int etaMin = _expeditedFreight ? logiSpec.ExpeditedDeliveryMinutes : logiSpec.NormalDeliveryMinutes;
            string craneInfo = logiSpec.RequiresHeavyCrane
                ? $" • {logiSpec.CraneAssetLabel} ({logiSpec.CraneMobilizationMinutes / 60.0:F0}h mob, ${logiSpec.DailyStandbyRateUsd:N0}/day wind standby)"
                : string.Empty;
            PreviewLogisticsLine = $"Major Logistics: {logiSpec.ComponentName} | ETA {etaMin / 60.0:F0}h{craneInfo}";
            ExpediteCheckboxLabel = $"Expedited Freight (+${logiSpec.ExpediteFeeUsd:N0}: cuts parts ETA from {logiSpec.NormalDeliveryMinutes / 60.0:F0}h to {logiSpec.ExpeditedDeliveryMinutes / 60.0:F0}h)";
            PreviewLogisticsVisibility = Visibility.Visible;
        }
        else
        {
            PreviewLogisticsLine = string.Empty;
            PreviewLogisticsVisibility = Visibility.Collapsed;
        }

        // Arrival & Crew availability preview (mapped onto underlying 3 crew pools)
        int currentDay = Math.Max(1, weather.DayNumber);
        int currentMin = Math.Clamp(weather.MinuteOfDay, 0, 1439);

        if (SelectedResourceType == DispatchResourceType.EMERGENCY_SERVICES)
        {
            var localMatch = roster
                .Where(c => c.ResourceType == DispatchResourceType.EMERGENCY_SERVICES
                    && !c.IsRemoteMutualAid
                    && c.Status == CrewOperationalStatus.NOMINAL
                    && weather.FreeStreamWindSpeedMps <= c.WeatherWindLimitMps
                    && (SelectedTemplate.EmergencyRole != EmergencyUnitRole.NONE
                        ? c.EmergencyRole == SelectedTemplate.EmergencyRole
                        : c.EmergencyAgency == SelectedTemplate.EmergencyAgency))
                .OrderBy(c => c.BaseEtaMin)
                .FirstOrDefault();

            if (localMatch is not null)
            {
                int eta = localMatch.EmergencyRole == EmergencyUnitRole.SAR_AERIAL_HELICOPTER
                    ? localMatch.BaseEtaMin
                    : Math.Max(5, (int)Math.Round(localMatch.BaseEtaMin * Math.Max(1.0, weather.RoadTransitMultiplier)));
                PreviewCrewAssignmentLine = $"Assigned Local Unit: {localMatch.DisplayName} ({localMatch.HomeStation})";
                PreviewCrewNoticeBrush = TealBrush;
                PreviewEtaLine = $"Immediate EMERGENCY Response • ETA ~{eta} min (Road x{weather.RoadTransitMultiplier:F2})";
            }
            else
            {
                int remoteEta = DispatchPricingPolicy.ComputeRemoteMutualAidEtaMin(snap.WorkEmergency.RemoteEmergencyActiveCount, weather.RoadTransitMultiplier);
                PreviewCrewAssignmentLine = $"All Local Matching Units Busy/Grounded → Overflowing to Regional Mutual Aid Pool (Active Remote: {snap.WorkEmergency.RemoteEmergencyActiveCount})";
                PreviewCrewNoticeBrush = AmberBrush;
                PreviewEtaLine = $"Regional Mutual Aid Pool • Next ETA ~{remoteEta} min";
            }
            return;
        }

        var underlyingPool = SelectedTemplate.ResourceType;
        var matchingCrews = roster.Where(c => c.ResourceType == underlyingPool && !c.IsRemoteMutualAid).ToList();
        var nominalCrew = underlyingPool == DispatchResourceType.PLANT_WORKFORCE
            ? matchingCrews.Where(c => c.Status == CrewOperationalStatus.NOMINAL).OrderByDescending(c => c.FatiguePct).FirstOrDefault()
            : matchingCrews.FirstOrDefault(c => c.Status == CrewOperationalStatus.NOMINAL);
        var workingCrew = matchingCrews.FirstOrDefault(c => c.Status == CrewOperationalStatus.WORKING);
        bool allFatiguedOrUnavailable = matchingCrews.Count > 0 && matchingCrews.All(c =>
            c.Status is CrewOperationalStatus.FATIGUED or CrewOperationalStatus.UNAVAILABLE or CrewOperationalStatus.CREW_REST);

        static string FormatDur(int mins) => mins >= 120 ? $"{mins / 60.0:F1} hr" : $"{mins} min";
        bool isDeskCall = string.Equals(SelectedTemplate.TemplateId, "pw-nws-weather-forecast-briefing", StringComparison.OrdinalIgnoreCase);
        bool keepFixedDur = SelectedTemplate.MappedWorkType is WorkOrderType.ROUTINE_COMPLIANCE or WorkOrderType.EMERGENCY_SAFETY_INSPECTION
            || string.Equals(SelectedTemplate.TemplateId, "pw-security-sentry", StringComparison.OrdinalIgnoreCase);
        int estWorkMin = keepFixedDur
            ? SelectedTemplate.WorkDurationTicks
            : DispatchPricingPolicy.ComputeEffectiveWorkDurationTicks(SelectedTemplate.WorkDurationTicks, SelectedPriority);
        string modeTag = isDeskCall
            ? "Desk Call"
            : (SelectedTemplate.RequiresVehicleExit ? "Field Entry + Pack-Up" : "Vehicle-Only (No PACS)");

        if (SelectedPriority == DispatchPriority.SCHEDULE)
        {
            int targetDay = currentDay + ScheduledLeadDays;
            PreviewEtaLine = $"Scheduled Arrival: Day {targetDay} {currentMin / 60:D2}:{currentMin % 60:D2} ({ScheduledLeadDays}d lead; 2-hr INFO heads-up) • Work ~{FormatDur(estWorkMin)} ({modeTag})";
            PreviewCrewAssignmentLine = nominalCrew is not null
                ? $"Eligible Resource ({underlyingPool}): {nominalCrew.DisplayName} (NOMINAL, Stamina {nominalCrew.FatiguePct:F0}%)"
                : "Queued for SCHEDULED assignment once a compatible crew is NOMINAL on arrival day.";
            PreviewCrewNoticeBrush = TealBrush;
        }
        else if (SelectedPriority == DispatchPriority.NORMAL)
        {
            if (isDeskCall)
            {
                PreviewEtaLine = "Control-Room NWS WFO Briefing Call: ~5 min (all-weather)";
            }
            else
            {
                bool isRapidSecurity = SelectedTemplate.NormalPlanningHoursMin == 0 && SelectedTemplate.NormalPlanningHoursMax <= 2;
                double refStamina = underlyingPool == DispatchResourceType.PLANT_WORKFORCE
                    ? (nominalCrew?.FatiguePct ?? snap.WorkEmergency.CrewFatiguePct)
                    : 80.0;
                double boost = underlyingPool == DispatchResourceType.PLANT_WORKFORCE
                    ? DispatchPricingPolicy.ComputePlantCrewNormalSpeedBoost(refStamina)
                    : 0.0;
                var bounds = DispatchPricingPolicy.ComputeMobilizationBounds(
                    underlyingPool,
                    DispatchPriority.NORMAL,
                    refStamina,
                    weather.RoadTransitMultiplier,
                    isRapidSecurity,
                    SelectedTemplate.EffectiveStagingDelayMultiplier);
                string stageStr = bounds.MaxStagingMin >= 120 ? $"<={bounds.MaxStagingMin / 60.0:F1} hr" : $"<={bounds.MaxStagingMin} min";
                string onSiteStr = bounds.MaxTotalOnSiteMin >= 120 ? $"<={bounds.MaxTotalOnSiteMin / 60.0:F1} hr" : $"<={bounds.MaxTotalOnSiteMin} min";
                PreviewEtaLine = boost > 0.0
                    ? $"Normal Mobilization: Stage {stageStr} • On-Site {onSiteStr} • Work ~{FormatDur(estWorkMin)} ({modeTag}, +{boost:F1}x stamina boost)"
                    : $"Normal Mobilization: Stage {stageStr} • On-Site {onSiteStr} • Work ~{FormatDur(estWorkMin)} ({modeTag})";
            }
            if (nominalCrew is not null)
            {
                PreviewCrewAssignmentLine = $"Ready Resource ({underlyingPool}): {nominalCrew.DisplayName} (NOMINAL, Stamina {nominalCrew.FatiguePct:F0}%)";
                PreviewCrewNoticeBrush = TealBrush;
            }
            else if (allFatiguedOrUnavailable)
            {
                PreviewCrewAssignmentLine = "LOCKOUT: All matching crews on CREW REST, FATIGUED, or UNAVAILABLE. Ticket queued until a crew returns to NOMINAL.";
                PreviewCrewNoticeBrush = AmberBrush;
            }
            else
            {
                PreviewCrewAssignmentLine = "BUSY: Matching crew currently WORKING. Ticket queued until active task completes.";
                PreviewCrewNoticeBrush = AmberBrush;
            }
        }
        else
        {
            var bounds = DispatchPricingPolicy.ComputeMobilizationBounds(
                underlyingPool,
                DispatchPriority.EMERGENCY,
                plantStaminaPct: 80.0,
                weather.RoadTransitMultiplier,
                isRapidSecurity: false,
                SelectedTemplate.EffectiveStagingDelayMultiplier);
            PreviewEtaLine = $"Emergency Mobilization: Stage <={FormatDur(bounds.MaxStagingMin)} • On-Site <={FormatDur(bounds.MaxTotalOnSiteMin)} • Work ~{FormatDur(estWorkMin)} ({modeTag})";
            if (nominalCrew is not null)
            {
                PreviewCrewAssignmentLine = $"Immediate Assignment ({underlyingPool}): {nominalCrew.DisplayName} (NOMINAL, Stamina {nominalCrew.FatiguePct:F0}%, high stamina drain)";
                PreviewCrewNoticeBrush = TealBrush;
            }
            else if (workingCrew is not null)
            {
                PreviewCrewAssignmentLine = $"EMERGENCY REASSIGNMENT: Reassigns {workingCrew.DisplayName} from active work ({workingCrew.AssignedLocationId}). Active job aborts with penalty.";
                PreviewCrewNoticeBrush = RedBrush;
            }
            else
            {
                PreviewCrewAssignmentLine = "LOCKED OUT / RESTING: All matching crews on CREW REST, FATIGUED, or UNAVAILABLE. Ticket queued until a crew clears.";
                PreviewCrewNoticeBrush = RedBrush;
            }
        }
    }

    private static SolidColorBrush Freeze(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }
}
