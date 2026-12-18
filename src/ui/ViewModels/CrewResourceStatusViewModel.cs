using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;

namespace WindPark.UI.ViewModels;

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
    Visibility FatigueAndCooldownVisibility = Visibility.Visible);

public sealed class CrewResourceStatusViewModel : ObservableBase
{
    private static readonly Brush NominalBrush = Freeze(Color.FromRgb(45, 212, 191));
    private static readonly Brush NominalBg = Freeze(Color.FromRgb(12, 42, 44));
    private static readonly Brush WorkingBrush = Freeze(Color.FromRgb(56, 189, 248));
    private static readonly Brush WorkingBg = Freeze(Color.FromRgb(15, 41, 66));
    private static readonly Brush EmergencyBrush = Freeze(Color.FromRgb(244, 63, 94));
    private static readonly Brush EmergencyBg = Freeze(Color.FromRgb(74, 17, 29));
    private static readonly Brush FatiguedBrush = Freeze(Color.FromRgb(250, 204, 21));
    private static readonly Brush FatiguedBg = Freeze(Color.FromRgb(54, 42, 12));
    private static readonly Brush UnavailableBrush = Freeze(Color.FromRgb(156, 163, 175));
    private static readonly Brush UnavailableBg = Freeze(Color.FromRgb(54, 62, 74));
    private static readonly Brush RestCardBg = Freeze(Color.FromRgb(20, 26, 34));
    private static readonly Brush RestCardBorder = Freeze(Color.FromRgb(75, 85, 99));
    private static readonly Brush DefaultCardBg = Freeze(Color.FromRgb(26, 36, 48));
    private static readonly Brush NeutralBorder = Freeze(Color.FromRgb(42, 57, 74));

    private readonly Dictionary<string, long> _pendingCrewRestOrders = new(StringComparer.OrdinalIgnoreCase);

    private string _headerSummary = string.Empty;
    private string _plantCapacityNote = string.Empty;
    private string _emergencyFalseCallSummary = string.Empty;
    private bool _canHirePlantCrew;
    private bool _canDismissPlantCrew;
    private string _hireButtonLabel = "+ Hire Plant Crew ($35,000)";
    private string _actionStatusMessage = "Status Key: NOMINAL (Ready) • WORKING (Assigned) • EMERGENCY (Active) • CREW REST (Plant 24h 5x / Contractor 12h 10x) • UNAVAILABLE";

    public CrewResourceStatusViewModel(ScadaSnapshot initial)
    {
        ApplySnapshot(initial);
    }

    public ObservableCollection<CrewResourceCardItem> PlantCrews { get; } = new();
    public ObservableCollection<CrewResourceCardItem> ExternalContractors { get; } = new();
    public ObservableCollection<CrewResourceCardItem> LocalEmergencyUnits { get; } = new();
    public ObservableCollection<CrewResourceCardItem> RemoteMutualAidUnits { get; } = new();

    public string HeaderSummary { get => _headerSummary; private set => SetProperty(ref _headerSummary, value); }
    public string PlantCapacityNote { get => _plantCapacityNote; private set => SetProperty(ref _plantCapacityNote, value); }
    public string EmergencyFalseCallSummary { get => _emergencyFalseCallSummary; private set => SetProperty(ref _emergencyFalseCallSummary, value); }
    public bool CanHirePlantCrew { get => _canHirePlantCrew; private set => SetProperty(ref _canHirePlantCrew, value); }
    public bool CanDismissPlantCrew { get => _canDismissPlantCrew; private set => SetProperty(ref _canDismissPlantCrew, value); }
    public string HireButtonLabel { get => _hireButtonLabel; private set => SetProperty(ref _hireButtonLabel, value); }
    public string ActionStatusMessage { get => _actionStatusMessage; set => SetProperty(ref _actionStatusMessage, value); }

    /// <summary>
    /// Immediately updates the target field crew card to greyed-out CREW REST pending state
    /// while the engine executes ORDER_CREW_REST on the next simulation tick.
    /// </summary>
    public void MarkCrewRestOrdered(string crewId, ScadaSnapshot currentSnapshot)
    {
        if (string.IsNullOrWhiteSpace(crewId)) return;
        _pendingCrewRestOrders[crewId] = currentSnapshot.Tick;
        ApplySnapshot(currentSnapshot);
    }

    public void ApplySnapshot(ScadaSnapshot snapshot)
    {
        var work = snapshot.WorkEmergency;
        var roster = work.CrewRoster is { Count: > 0 }
            ? work.CrewRoster
            : DispatchCatalog.CreateInitialCrewRoster();
        double roadMult = snapshot.WeatherSite.RoadTransitMultiplier;

        // Reconcile pending CREW REST orders once confirmed by engine, rejected (busy), or timed out.
        foreach (var crew in roster)
        {
            if (_pendingCrewRestOrders.TryGetValue(crew.CrewId, out long issuedTick))
            {
                if (crew.Status == CrewOperationalStatus.CREW_REST
                    || crew.Status is CrewOperationalStatus.WORKING or CrewOperationalStatus.EMERGENCY
                    || snapshot.Tick >= issuedTick + 3)
                {
                    _pendingCrewRestOrders.Remove(crew.CrewId);
                }
            }
        }

        int plantTotal = roster.Count(c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE);
        int plantNominal = roster.Count(c =>
            c.ResourceType == DispatchResourceType.PLANT_WORKFORCE
            && c.Status == CrewOperationalStatus.NOMINAL
            && !_pendingCrewRestOrders.ContainsKey(c.CrewId));
        int localEmgNominal = roster.Count(c => c.ResourceType == DispatchResourceType.EMERGENCY_SERVICES && !c.IsRemoteMutualAid && c.Status == CrewOperationalStatus.NOMINAL);
        int localEmgTotal = roster.Count(c => c.ResourceType == DispatchResourceType.EMERGENCY_SERVICES && !c.IsRemoteMutualAid);

        HeaderSummary = $"Plant Crews Ready: {plantNominal}/{plantTotal}  •  Local Emergency Units Ready: {localEmgNominal}/{localEmgTotal}  •  Remote Mutual Aid Deployed: {work.RemoteEmergencyActiveCount}";
        int extraCrews = Math.Max(0, plantTotal - 1);
        PlantCapacityNote = $"Active Plant Workforce Slots: {plantTotal} / {work.MaxHireablePlantCrews} max  •  Extra Shift Payroll: +${extraCrews * 145:N0}/hr  •  Cash: ${snapshot.PlantBessGrid.CashBalanceUsd:N0}";
        CanHirePlantCrew = plantTotal < work.MaxHireablePlantCrews && snapshot.PlantBessGrid.CashBalanceUsd >= 35_000.0;
        CanDismissPlantCrew = plantTotal > 1 && roster.Any(c =>
            c.ResourceType == DispatchResourceType.PLANT_WORKFORCE
            && c.Status is CrewOperationalStatus.NOMINAL or CrewOperationalStatus.FATIGUED
            && !_pendingCrewRestOrders.ContainsKey(c.CrewId));
        HireButtonLabel = plantTotal >= work.MaxHireablePlantCrews
            ? $"Max Plant Crews ({plantTotal}/{work.MaxHireablePlantCrews})"
            : "+ Hire Plant Crew ($35,000)";

        int falseCalls = work.FalseEmergencyDispatchDays?.Count ?? 0;
        int oshaViolations = work.OshaProceduralViolationDays?.Count ?? 0;
        string oshaSuffix = oshaViolations > 0
            ? $"  •  OSHA Procedural LOTO Citations (30d): {oshaViolations}"
            : string.Empty;
        EmergencyFalseCallSummary = (falseCalls == 0
            ? "Public Emergency Services Record (30d): Clean (0 needless calls)"
            : $"Public Emergency Services Record (30d): {falseCalls} needless call(s) logged. Repeat false dispatches incur municipal fines.") + oshaSuffix;

        var nextPlant = new List<CrewResourceCardItem>();
        var nextContractors = new List<CrewResourceCardItem>();
        var nextLocalEmg = new List<CrewResourceCardItem>();
        var nextRemote = new List<CrewResourceCardItem>();

        foreach (var crew in roster)
        {
            bool isPendingRest = _pendingCrewRestOrders.ContainsKey(crew.CrewId);
            var card = BuildCard(crew, roadMult, work.RemoteEmergencyActiveCount, isPendingRest);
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
    }

    private static CrewResourceCardItem BuildCard(
        CrewUnitState crew,
        double roadMult,
        int remoteActiveCount,
        bool isPendingRest)
    {
        bool isCrewRest = crew.Status == CrewOperationalStatus.CREW_REST || isPendingRest;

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

        int effectiveEta = crew.IsRemoteMutualAid
            ? DispatchPricingPolicy.ComputeRemoteMutualAidEtaMin(remoteActiveCount, roadMult)
            : (crew.EmergencyRole == EmergencyUnitRole.SAR_AERIAL_HELICOPTER
                ? crew.BaseEtaMin
                : Math.Max(5, (int)Math.Round(crew.BaseEtaMin * Math.Max(1.0, roadMult))));

        // Station stays HomeStation (On-Site Maintenance Bay / Admin HQ) even during CREW REST.
        string stationLine = crew.IsRemoteMutualAid
            ? $"Station: {crew.HomeStation}  |  Capacity: UNLIMITED  |  Next Unit ETA: ~{effectiveEta} min (Active: {remoteActiveCount})"
            : $"Station: {crew.HomeStation}  |  Live ETA: ~{effectiveEta} min  |  Wind Limit: {crew.WeatherWindLimitMps:F0} m/s";

        bool isContractor = crew.ResourceType == DispatchResourceType.EXTERNAL_CONTRACTOR;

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
                ? (crew.Status == CrewOperationalStatus.NOMINAL ? "Standby: Ready for dispatch" : $"Status: {label}")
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

        bool isPlantCrew = crew.ResourceType == DispatchResourceType.PLANT_WORKFORCE;
        bool canOrderRest = isPlantCrew
            && !isCrewRest
            && crew.Status is CrewOperationalStatus.NOMINAL or CrewOperationalStatus.FATIGUED;
        string restBtnLabel = isCrewRest ? "RESTING" : "CREW REST";

        return new CrewResourceCardItem(
            CrewId: crew.CrewId,
            DisplayName: crew.IsRemoteMutualAid ? "Remote Emergency Services" : crew.DisplayName,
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
            FatigueAndCooldownVisibility: showFatigueLine);
    }

    private static string FormatHoursMinutes(int totalMinutes)
    {
        int clamped = Math.Max(0, totalMinutes);
        int hours = clamped / 60;
        int mins = clamped % 60;
        return $"{hours:D2}h {mins:D2}m";
    }

    private static void SyncInPlace<T>(ObservableCollection<T> target, IReadOnlyList<T> next)
    {
        for (int i = 0; i < next.Count; i++)
        {
            if (i < target.Count)
            {
                if (!EqualityComparer<T>.Default.Equals(target[i], next[i]))
                {
                    target[i] = next[i];
                }
            }
            else
            {
                target.Add(next[i]);
            }
        }

        while (target.Count > next.Count)
        {
            target.RemoveAt(target.Count - 1);
        }
    }

    private static SolidColorBrush Freeze(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }
}
