using System.Globalization;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;
using WindPark.Core.Rng;

namespace WindPark.Adapters.Session;

/// <summary>
/// Thread-safe bounded session store tracking rolling 7-day crew utilization,
/// per-crew completed/aborted/preempted/failed job history (capped at 50 entries per crew),
/// cumulative per-crew financial spend (onboarding, extra-crew payroll, work orders, agency fines),
/// and cumulative 911 + OSHA authority fines (BL-087).
/// Strictly reads player-visible SCADA state and events; zero Chaos INTERNAL_ONLY leakage.
/// </summary>
public sealed class CrewAnalyticsStore
{
    public const int MaxJobHistoryPerCrew = 50;
    public const int RollingUtilizationDays = 7;
    public const double ExtraPlantCrewHourlyPayrollUsd = 145.0;
    public const double DefaultPlantCrewOnboardingUsd = 35_000.0;

    private readonly object _lock = new();
    private readonly Dictionary<string, List<CrewJobHistoryEntry>> _jobHistoryByCrewId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CrewSpendRecord> _spendByCrewId = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<MutableDayBucket> _dailyBuckets = new();
    private readonly Dictionary<string, TrackedActiveOrder> _trackedActiveOrders = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _recordedTerminalOrders = new(StringComparer.OrdinalIgnoreCase);
    private double _authorityFinesTotalUsd;

    private sealed class MutableDayBucket
    {
        public int DayNumber { get; init; }
        public int PlantActiveMinutes { get; set; }
        public int PlantCapacityMinutes { get; set; }
        public Dictionary<string, int> ActiveMinutesByCrewId { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, int> TrackedMinutesByCrewId { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class TrackedActiveOrder
    {
        public required string WorkOrderId { get; init; }
        public required string CrewId { get; set; }
        public required string TargetEntityId { get; set; }
        public required string Description { get; set; }
        public DispatchPriority Priority { get; set; }
        public double EstimatedCostUsd { get; set; }
        public bool IsEmergency { get; set; }
        public int WorkedMinutes { get; set; }
        public int InitialDurationMinutes { get; set; }
    }

    public void Restore(
        IReadOnlyDictionary<string, List<CrewJobHistoryEntry>>? jobHistory,
        IReadOnlyList<CrewDailyUtilizationRecord>? dailyUtilization,
        IReadOnlyDictionary<string, CrewSpendRecord>? spendTotals,
        double authorityFinesTotalUsd)
    {
        lock (_lock)
        {
            _jobHistoryByCrewId.Clear();
            _spendByCrewId.Clear();
            _dailyBuckets.Clear();
            _trackedActiveOrders.Clear();
            _recordedTerminalOrders.Clear();
            _authorityFinesTotalUsd = Math.Max(0.0, authorityFinesTotalUsd);

            if (jobHistory is not null)
            {
                foreach (var (crewId, entries) in jobHistory)
                {
                    if (string.IsNullOrWhiteSpace(crewId) || entries is null) continue;
                    var list = entries.Take(MaxJobHistoryPerCrew).ToList();
                    _jobHistoryByCrewId[crewId] = list;
                    foreach (var entry in list)
                    {
                        _recordedTerminalOrders.Add($"{entry.CrewId}::{entry.WorkOrderId}");
                    }
                }
            }

            if (dailyUtilization is not null)
            {
                foreach (var rec in dailyUtilization.OrderBy(static d => d.DayNumber).TakeLast(RollingUtilizationDays))
                {
                    var bucket = new MutableDayBucket
                    {
                        DayNumber = rec.DayNumber,
                        PlantActiveMinutes = Math.Max(0, rec.PlantActiveMinutes),
                        PlantCapacityMinutes = Math.Max(0, rec.PlantCapacityMinutes)
                    };
                    if (rec.ActiveMinutesByCrewId is not null)
                    {
                        foreach (var (k, v) in rec.ActiveMinutesByCrewId)
                        {
                            bucket.ActiveMinutesByCrewId[k] = Math.Max(0, v);
                        }
                    }
                    if (rec.TrackedMinutesByCrewId is not null)
                    {
                        foreach (var (k, v) in rec.TrackedMinutesByCrewId)
                        {
                            bucket.TrackedMinutesByCrewId[k] = Math.Max(0, v);
                        }
                    }
                    _dailyBuckets.Add(bucket);
                }
            }

            if (spendTotals is not null)
            {
                foreach (var (crewId, spend) in spendTotals)
                {
                    if (string.IsNullOrWhiteSpace(crewId) || spend is null) continue;
                    _spendByCrewId[crewId] = spend with { CrewId = crewId };
                }
            }
        }
    }

    public void RecordTick(
        int dayNumber,
        int minuteOfDay,
        int simulatedMinutesPerTick,
        WorkEmergencyState workState,
        IReadOnlyList<EventEnvelope> emittedEvents)
    {
        int dt = Math.Max(1, simulatedMinutesPerTick);
        int day = Math.Max(1, dayNumber);
        var roster = workState.CrewRoster ?? Array.Empty<CrewUnitState>();
        var orders = workState.WorkOrders ?? Array.Empty<WorkOrderRecord>();

        lock (_lock)
        {
            var bucket = GetOrCreateDayBucketLocked(day);

            // 1. Track per-crew active vs. tracked minutes + extra plant crew shift payroll.
            foreach (var crew in roster)
            {
                if (crew.IsRemoteMutualAid) continue;
                bool isBusy = crew.Status is CrewOperationalStatus.WORKING or CrewOperationalStatus.EMERGENCY;

                bucket.TrackedMinutesByCrewId[crew.CrewId] =
                    bucket.TrackedMinutesByCrewId.GetValueOrDefault(crew.CrewId) + dt;
                if (isBusy)
                {
                    bucket.ActiveMinutesByCrewId[crew.CrewId] =
                        bucket.ActiveMinutesByCrewId.GetValueOrDefault(crew.CrewId) + dt;
                }

                if (crew.ResourceType == DispatchResourceType.PLANT_WORKFORCE)
                {
                    bucket.PlantCapacityMinutes += dt;
                    if (isBusy)
                    {
                        bucket.PlantActiveMinutes += dt;
                    }

                    // BL-110: Accrue actual tier-scaled hourly payroll for ALL active plant field crews (including PLT-01).
                    double hourlyRate = crew.HourlyPayrollUsd > 0.0
                        ? crew.HourlyPayrollUsd
                        : CrewExperiencePolicy.GetBaseHourlyPayrollUsd(crew.ExperienceTier);
                    double payrollDelta = hourlyRate * (dt / 60.0);
                    AddSpendLocked(crew.CrewId, shiftPayrollUsd: payrollDelta);
                }
            }

            // 2. Track active assigned work orders & detect transitions into terminal states.
            var seenOrderIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var wo in orders)
            {
                if (wo.IsMasterWorkOrder) continue;
                seenOrderIds.Add(wo.WorkOrderId);

                bool isTerminal = wo.Status is WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED;
                if (!isTerminal)
                {
                    if (!string.IsNullOrWhiteSpace(wo.AssignedCrewId))
                    {
                        if (!_trackedActiveOrders.TryGetValue(wo.WorkOrderId, out var tracked))
                        {
                            tracked = new TrackedActiveOrder
                            {
                                WorkOrderId = wo.WorkOrderId,
                                CrewId = wo.AssignedCrewId,
                                TargetEntityId = wo.TargetEntityId,
                                Description = ResolveOrderDescription(wo),
                                Priority = wo.Priority,
                                EstimatedCostUsd = wo.EstimatedCostUsd,
                                IsEmergency = wo.Priority == DispatchPriority.EMERGENCY || wo.ResourceType == DispatchResourceType.EMERGENCY_SERVICES,
                                WorkedMinutes = 0,
                                InitialDurationMinutes = Math.Max(15, wo.RemainingWorkTicks)
                            };
                            _trackedActiveOrders[wo.WorkOrderId] = tracked;
                        }
                        else
                        {
                            tracked.CrewId = wo.AssignedCrewId;
                            tracked.Priority = wo.Priority;
                            tracked.EstimatedCostUsd = Math.Max(tracked.EstimatedCostUsd, wo.EstimatedCostUsd);
                            tracked.Description = ResolveOrderDescription(wo);
                        }

                        if (wo.Status is WorkOrderStatus.IN_PROGRESS or WorkOrderStatus.LOTO_ISOLATION or WorkOrderStatus.DEMOBILIZING or WorkOrderStatus.EN_ROUTE_STAGING)
                        {
                            tracked.WorkedMinutes += dt;
                        }
                    }
                }
                else
                {
                    string? crewId = !string.IsNullOrWhiteSpace(wo.AssignedCrewId)
                        ? wo.AssignedCrewId
                        : (_trackedActiveOrders.TryGetValue(wo.WorkOrderId, out var prior) ? prior.CrewId : null);

                    if (!string.IsNullOrWhiteSpace(crewId))
                    {
                        _trackedActiveOrders.TryGetValue(wo.WorkOrderId, out var priorTracked);
                        var outcome = ClassifyTerminalOutcome(wo, emittedEvents);
                        int durationMin = priorTracked is not null && priorTracked.WorkedMinutes > 0
                            ? priorTracked.WorkedMinutes
                            : Math.Max(15, priorTracked?.InitialDurationMinutes ?? 30);
                        double billedCost = wo.Status == WorkOrderStatus.CANCELLED
                            ? FindOrderEventCostUsd(wo.WorkOrderId, emittedEvents, 0.0)
                            : Math.Max(0.0, wo.EstimatedCostUsd);

                        RecordTerminalJobLocked(
                            crewId: crewId,
                            workOrderId: wo.WorkOrderId,
                            targetEntityId: wo.TargetEntityId,
                            description: ResolveOrderDescription(wo),
                            priority: wo.Priority,
                            completedDay: day,
                            completedMinuteOfDay: minuteOfDay,
                            durationMinutes: durationMin,
                            billedCostUsd: billedCost,
                            outcome: outcome,
                            isEmergency: wo.Priority == DispatchPriority.EMERGENCY || wo.ResourceType == DispatchResourceType.EMERGENCY_SERVICES);
                    }

                    _trackedActiveOrders.Remove(wo.WorkOrderId);
                }
            }

            // Clean up any tracked order pruned from WorkOrders list after completion.
            if (_trackedActiveOrders.Count > 0)
            {
                var vanished = _trackedActiveOrders.Keys.Where(id => !seenOrderIds.Contains(id)).ToList();
                foreach (string vanishedId in vanished)
                {
                    var tracked = _trackedActiveOrders[vanishedId];
                    bool hadCompletionEvent = emittedEvents.Any(e =>
                        e.EventType is "WORK_ORDER_COMPLETED" or "EMERGENCY_RESCUE_COMPLETED"
                        && (string.Equals(e.TargetEntityId, tracked.TargetEntityId, StringComparison.OrdinalIgnoreCase)
                            || (e.Metadata is not null && e.Metadata.TryGetValue("workOrderId", out var wid) && string.Equals(wid, vanishedId, StringComparison.OrdinalIgnoreCase))));
                    if (hadCompletionEvent)
                    {
                        RecordTerminalJobLocked(
                            crewId: tracked.CrewId,
                            workOrderId: tracked.WorkOrderId,
                            targetEntityId: tracked.TargetEntityId,
                            description: tracked.Description,
                            priority: tracked.Priority,
                            completedDay: day,
                            completedMinuteOfDay: minuteOfDay,
                            durationMinutes: Math.Max(15, tracked.WorkedMinutes > 0 ? tracked.WorkedMinutes : tracked.InitialDurationMinutes),
                            billedCostUsd: Math.Max(0.0, tracked.EstimatedCostUsd),
                            outcome: CrewJobOutcome.COMPLETED,
                            isEmergency: tracked.IsEmergency);
                    }
                    _trackedActiveOrders.Remove(vanishedId);
                }
            }

            // 3. Process emitted events for onboarding fees, preemption abort penalties, and 911/OSHA authority fines.
            foreach (var ev in emittedEvents)
            {
                if (ev.SourceEngine == EngineId.CHAOS_ENGINE) continue;

                if (string.Equals(ev.EventType, "PLANT_CREW_HIRED", StringComparison.Ordinal))
                {
                    string? hiredCrewId = ev.Metadata is not null && ev.Metadata.TryGetValue("crewId", out var cid)
                        ? cid
                        : ev.TargetEntityId;
                    double cost = ParseMetaDouble(ev.Metadata, "costUsd", DefaultPlantCrewOnboardingUsd);
                    if (!string.IsNullOrWhiteSpace(hiredCrewId) && cost > 0.0)
                    {
                        AddSpendLocked(hiredCrewId, onboardingUsd: cost);
                    }
                }
                else if (string.Equals(ev.EventType, "CREW_POSITION_POSTED", StringComparison.Ordinal))
                {
                    string? unitCode = ev.Metadata is not null && ev.Metadata.TryGetValue("unitCode", out var uc)
                        ? uc
                        : ev.TargetEntityId;
                    double escrow = ParseMetaDouble(ev.Metadata, "costUsd", 0.0);
                    if (!string.IsNullOrWhiteSpace(unitCode) && escrow > 0.0)
                    {
                        AddSpendLocked(unitCode, onboardingUsd: escrow);
                    }
                }
                else if (string.Equals(ev.EventType, "CREW_POSITION_CANCELLED", StringComparison.Ordinal))
                {
                    string? unitCode = ev.Metadata is not null && ev.Metadata.TryGetValue("unitCode", out var uc)
                        ? uc
                        : ev.TargetEntityId;
                    double refund = ParseMetaDouble(ev.Metadata, "refundUsd", 0.0);
                    if (!string.IsNullOrWhiteSpace(unitCode) && refund > 0.0)
                    {
                        AddSpendLocked(unitCode, onboardingUsd: -refund);
                    }
                }
                else if (string.Equals(ev.EventType, "AUTHORITY_FALSE_DISPATCH_FINE", StringComparison.Ordinal))
                {
                    double fine = ParseMetaDouble(ev.Metadata, "costUsd", 0.0);
                    if (fine > 0.0)
                    {
                        _authorityFinesTotalUsd += fine;
                        if (ev.Metadata is not null && ev.Metadata.TryGetValue("crewId", out var fineCrewId) && !string.IsNullOrWhiteSpace(fineCrewId))
                        {
                            AddSpendLocked(fineCrewId, finesUsd: fine);
                        }
                    }
                }
                else if (string.Equals(ev.EventType, "OSHA_LOTO_PROCEDURAL_VIOLATION", StringComparison.Ordinal)
                    || string.Equals(ev.EventType, "LOTO_BREACH_EMERGENCY", StringComparison.Ordinal))
                {
                    double fine = ParseMetaDouble(ev.Metadata, "costUsd", 0.0);
                    if (fine <= 0.0)
                    {
                        fine = ParseMetaDouble(ev.Metadata, "fineUsd", 0.0);
                    }
                    if (fine > 0.0)
                    {
                        _authorityFinesTotalUsd += fine;
                    }
                }
            }
        }
    }

    public PlantCrewLoadSummary GetPlantCrewLoadSummary(int currentDay)
    {
        lock (_lock)
        {
            int anchorDay = Math.Max(1, currentDay);
            var (dailyPct, labels, totalActive, totalCap) = BuildSevenDaySeriesLocked(anchorDay, crewId: null);
            double rollingPct = totalCap > 0 ? Math.Clamp(100.0 * totalActive / totalCap, 0.0, 100.0) : 0.0;
            return new PlantCrewLoadSummary(
                Rolling7DayLoadPct: Math.Round(rollingPct, 1),
                Daily7DayLoadPct: dailyPct,
                Daily7DayLabels: labels,
                AuthorityFinesTotalUsd: Math.Round(_authorityFinesTotalUsd, 2));
        }
    }

    public CrewPerformanceSummary GetCrewPerformanceSummary(string crewId, int currentDay)
    {
        lock (_lock)
        {
            int anchorDay = Math.Max(1, currentDay);
            var history = _jobHistoryByCrewId.TryGetValue(crewId, out var list)
                ? list.ToList()
                : new List<CrewJobHistoryEntry>();
            var spend = _spendByCrewId.TryGetValue(crewId, out var rec)
                ? rec
                : new CrewSpendRecord(crewId);

            int completedCount = history.Count(static h => h.Outcome == CrewJobOutcome.COMPLETED);
            int emergencyCount = history.Count(static h => h.IsEmergency);
            int totalMinutes = history.Sum(static h => Math.Max(0, h.DurationMinutes));

            var (dailyPct, labels, totalActive, totalCap) = BuildSevenDaySeriesLocked(anchorDay, crewId);
            double rollingPct = totalCap > 0 ? Math.Clamp(100.0 * totalActive / totalCap, 0.0, 100.0) : 0.0;

            return new CrewPerformanceSummary(
                CrewId: crewId,
                CompletedJobsCount: completedCount,
                EmergencyResponseCount: emergencyCount,
                TotalFieldMinutes: totalMinutes,
                Rolling7DayLoadPct: Math.Round(rollingPct, 1),
                Daily7DayLoadPct: dailyPct,
                Daily7DayLabels: labels,
                Spend: spend,
                JobHistory: history);
        }
    }

    public IReadOnlyDictionary<string, double> GetCrewSevenDayLoads(int currentDay)
    {
        lock (_lock)
        {
            int anchorDay = Math.Max(1, currentDay);
            int minDay = anchorDay - (RollingUtilizationDays - 1);
            var active = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var tracked = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (var bucket in _dailyBuckets)
            {
                if (bucket.DayNumber < minDay || bucket.DayNumber > anchorDay) continue;
                foreach (var (cid, mins) in bucket.TrackedMinutesByCrewId)
                {
                    tracked[cid] = tracked.GetValueOrDefault(cid) + mins;
                }
                foreach (var (cid, mins) in bucket.ActiveMinutesByCrewId)
                {
                    active[cid] = active.GetValueOrDefault(cid) + mins;
                }
            }

            var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var (cid, cap) in tracked)
            {
                result[cid] = cap > 0
                    ? Math.Round(Math.Clamp(100.0 * active.GetValueOrDefault(cid) / cap, 0.0, 100.0), 1)
                    : 0.0;
            }
            return result;
        }
    }

    /// <summary>
    /// Deterministically synthesizes realistic pre-start career job history, payroll, work order spend,
    /// and rolling 7-day utilization (Days -5..0 = D-6..D-1, plus Day 1 00:00..06:00) for preexisting
    /// plant field crews on new games using the live CrewWorkloadModel and DispatchPricingPolicy equations.
    /// </summary>
    public void InitializePreexistingCrewHistory(SimulationWorldState world, ulong masterSeed)
    {
        var roster = world.WorkEmergency.CrewRoster ?? Array.Empty<CrewUnitState>();
        var plantCrews = roster
            .Where(static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE && !c.IsRemoteMutualAid)
            .OrderBy(static c => c.EffectiveUnitCode, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (plantCrews.Count == 0)
        {
            return;
        }

        var catalog = DispatchCatalog.LoadDefault();
        bool isOffshore = world.WeatherSite.SiteAccessMode == SiteAccessMode.OFFSHORE;
        double roadMult = Math.Max(1.0, world.WeatherSite.RoadTransitMultiplier);
        var (buildupScale, restRecoveryScale, isoScale) =
            CrewWorkloadModel.ComputeWorkforceBurnoutUpgradeScales(world.PlantBessGrid.SafeInstalledPlantUpgrades);

        var turbines = world.TurbineFleet.Turbines;
        var allLocations = DispatchCatalog.BuildAllLocations(
            turbines,
            catalog,
            world.WeatherSite.SiteAccessMode,
            world.PlantBessGrid.SafeSubstationTelemetry.SafeRacks,
            world.PlantBessGrid);

        var eligibleTemplates = DispatchCatalog.GetTemplatesForSiteMode(world.WeatherSite.SiteAccessMode, catalog)
            .Where(static t => t.ResourceType == DispatchResourceType.PLANT_WORKFORCE
                && string.IsNullOrWhiteSpace(t.PlantWideChildTemplateId)
                && !t.EffectiveAllowedTiers.All(static tier => tier == DispatchTargetTier.PLANT_WIDE)
                && t.MappedWorkType != WorkOrderType.EMERGENCY_SAFETY_INSPECTION
                && !string.Equals(t.TemplateId, "pw-nws-weather-forecast-briefing", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(t.TemplateId, "pw-emergency-safety-inspection", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(t.TemplateId, "pw-plant-emergency-safety-inspection", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(t.TemplateId, "pw-gearbox-bearing-overhaul", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(t.TemplateId, "pw-generator-bearing-swap", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (eligibleTemplates.Count == 0 || allLocations.Count == 0)
        {
            return;
        }

        var validPairsByComplexity = new Dictionary<TaskComplexityTier, List<(DispatchOrderTemplate Template, SiteLocationDefinition Location)>>
        {
            [TaskComplexityTier.ROUTINE] = new(),
            [TaskComplexityTier.INTERMEDIATE] = new(),
            [TaskComplexityTier.COMPLEX] = new()
        };
        foreach (var tpl in eligibleTemplates)
        {
            foreach (var loc in allLocations)
            {
                if (!tpl.AllowedLocationCategories.Contains(loc.Category)) continue;
                if (!tpl.MatchesLocationId(loc.LocationId)) continue;
                if (tpl.MappedSubsystem == WorkOrderSubsystem.DRIVETRAIN_GEARBOX)
                {
                    var turb = turbines.FirstOrDefault(t => string.Equals(t.TurbineId, loc.LocationId, StringComparison.OrdinalIgnoreCase));
                    if (turb is { Archetype: DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS }) continue;
                }
                validPairsByComplexity[tpl.TaskComplexityTier].Add((tpl, loc));
            }
        }

        var allValidPairs = validPairsByComplexity.Values.SelectMany(static l => l).ToList();
        if (allValidPairs.Count == 0)
        {
            return;
        }

        string mapScope = string.IsNullOrWhiteSpace(world.WeatherSite.MapId) ? "default" : world.WeatherSite.MapId;
        var baseRng = new DeterministicRng(masterSeed, $"prestart-crew-history/{mapScope}", 0);

        lock (_lock)
        {
            for (int day = -5; day <= 1; day++)
            {
                GetOrCreateDayBucketLocked(day);
            }

            foreach (var crew in plantCrews)
            {
                double targetStamina = Math.Clamp(crew.FatiguePct, 0.0, 100.0);
                double targetBurnout = Math.Clamp(world.SafeDomainInternal.SafeWorkEmergency.GetCrewBurnout(crew.CrewId).BurnoutPct, 0.0, 100.0);
                if (crew.ExperienceTier < CrewExperienceTier.WIND_TECH_2 && targetStamina >= 99.5 && targetBurnout <= 0.5)
                {
                    continue;
                }

                var rng = baseRng.DeriveSubstream(crew.CrewId);
                double hourlyPayroll = crew.HourlyPayrollUsd > 0.0
                    ? crew.HourlyPayrollUsd
                    : CrewExperiencePolicy.GetBaseHourlyPayrollUsd(crew.ExperienceTier);

                var entries = new List<CrewJobHistoryEntry>();
                int seq = 1;
                double totalWoSpendUsd = 0.0;

                // Phase 1: Prior career progression jobs (Day -35 .. Day -6) using real XP thresholds.
                var careerSpanDays = crew.ExperienceTier switch
                {
                    CrewExperienceTier.WIND_TECH_4 => 28,
                    CrewExperienceTier.WIND_TECH_3 => 22,
                    _ => 14
                };
                var simTier = CrewExperienceTier.WIND_TECH_1;
                double simXp = 0.0;
                int priorDay = -34;
                int phase1Count = 0;
                int maxPhase1Jobs = crew.ExperienceTier switch
                {
                    CrewExperienceTier.WIND_TECH_4 => 34,
                    CrewExperienceTier.WIND_TECH_3 => 24,
                    _ => 10
                };
                while ((simTier < crew.ExperienceTier || phase1Count < (crew.ExperienceTier >= CrewExperienceTier.WIND_TECH_4 ? 30 : 8))
                       && phase1Count < maxPhase1Jobs)
                {
                    var complexity = PickCareerComplexity(simTier, rng);
                    var (tpl, loc) = PickJobPair(validPairsByComplexity, allValidPairs, complexity, rng);
                    var pri = PickPriorityForCareer(simTier, targetBurnout, isPreDawn: false, rng);
                    bool keepFixed = tpl.MappedWorkType is WorkOrderType.ROUTINE_COMPLIANCE or WorkOrderType.EMERGENCY_SAFETY_INSPECTION
                        || string.Equals(tpl.TemplateId, "pw-security-sentry", StringComparison.OrdinalIgnoreCase);
                    int workMin = CrewWorkloadModel.ComputeEffectiveWorkDurationMinutes(tpl.WorkDurationTicks, pri, simTier, keepFixed);
                    double cost = DispatchPricingPolicy.ComputeEstimatedCostUsd(tpl, pri, scheduledLeadDays: 3);
                    int compDay = Math.Min(-6, priorDay + (int)Math.Floor((phase1Count / (double)Math.Max(1, maxPhase1Jobs)) * 28.0));
                    int compMin = (int)Math.Clamp(rng.NextRange(450, 1180), 360, 1380);
                    string woId = $"{tpl.EffectiveWorkOrderTypeCode}-{tpl.EffectiveWorkOrderRoleCode}-{loc.LocationId}-H{seq++:D2}";

                    entries.Add(new CrewJobHistoryEntry(
                        WorkOrderId: woId,
                        CrewId: crew.CrewId,
                        TargetEntityId: loc.LocationId,
                        Description: tpl.DisplayName,
                        Priority: pri,
                        CompletedDay: compDay,
                        CompletedMinuteOfDay: compMin,
                        DurationMinutes: workMin,
                        BilledCostUsd: Math.Round(cost, 2),
                        Outcome: CrewJobOutcome.COMPLETED,
                        IsEmergency: pri == DispatchPriority.EMERGENCY));
                    totalWoSpendUsd += cost;
                    phase1Count++;

                    double xpGain = CrewExperiencePolicy.GetBaseXpForComplexity(tpl.TaskComplexityTier)
                        * CrewExperiencePolicy.ComputeOverqualifiedXpMultiplier(simTier, tpl.TaskComplexityTier);
                    simXp += xpGain;
                    while (simTier < crew.ExperienceTier)
                    {
                        double threshold = CrewExperiencePolicy.GetPromotionXpThreshold(simTier);
                        if (threshold <= 0.0 || simXp < threshold) break;
                        simXp -= threshold;
                        simTier = (CrewExperienceTier)((int)simTier + 1);
                    }
                }

                // Accrue realistic prior-career payroll (capped span before the 7-day window).
                AddSpendLocked(crew.CrewId, shiftPayrollUsd: Math.Round(careerSpanDays * 24.0 * hourlyPayroll, 2));

                // Phase 2: Formula-coupled 7-day pre-handover simulation (Day -5..0 = D-6..D-1, plus Day 1 00:00..06:00).
                bool isHeavyWorkload = targetBurnout >= 60.0 || targetStamina <= 50.0;
                bool isModerateWorkload = !isHeavyWorkload && (targetBurnout >= 20.0 || targetStamina <= 85.0);
                double simStamina = isHeavyWorkload
                    ? Math.Min(85.0, targetStamina + 28.0)
                    : (isModerateWorkload ? Math.Min(94.0, targetStamina + 13.0) : Math.Min(100.0, targetStamina + 4.0));
                double simBurnout = isHeavyWorkload
                    ? Math.Max(18.0, targetBurnout - 32.0)
                    : (isModerateWorkload ? Math.Max(6.0, targetBurnout - 17.0) : 3.0);

                for (int d = -5; d <= 0; d++)
                {
                    var bucket = GetOrCreateDayBucketLocked(d);
                    int targetJobsToday = isHeavyWorkload
                        ? 2 + (int)(rng.NextUnitDouble() * 3.0) // 2..4 jobs/day
                        : (isModerateWorkload
                            ? 1 + (int)(rng.NextUnitDouble() * 3.0) // 1..3 jobs/day
                            : (d == 0 ? (rng.NextUnitDouble() < 0.35 ? 1 : 0) : (rng.NextUnitDouble() < 0.7 ? 1 : 0)));

                    int dayActiveMin = 0;
                    int nextSlotMin = (int)rng.NextRange(375, 480);
                    for (int ji = 0; ji < targetJobsToday; ji++)
                    {
                        var complexity = PickCareerComplexity(crew.ExperienceTier, rng);
                        var (tpl, loc) = PickJobPair(validPairsByComplexity, allValidPairs, complexity, rng);
                        var pri = PickPriorityForCareer(crew.ExperienceTier, targetBurnout, isPreDawn: false, rng);
                        if (isHeavyWorkload && d >= -2 && ji == 0 && entries.Count(e => e.IsEmergency) < 4)
                        {
                            pri = DispatchPriority.EMERGENCY;
                        }

                        bool keepFixed = tpl.MappedWorkType is WorkOrderType.ROUTINE_COMPLIANCE or WorkOrderType.EMERGENCY_SAFETY_INSPECTION
                            || string.Equals(tpl.TemplateId, "pw-security-sentry", StringComparison.OrdinalIgnoreCase);
                        int workMin = CrewWorkloadModel.ComputeEffectiveWorkDurationMinutes(tpl.WorkDurationTicks, pri, crew.ExperienceTier, keepFixed);
                        int activeMin = CrewWorkloadModel.ComputeJobActiveMinutes(tpl, pri, crew.ExperienceTier, simStamina, roadMult);
                        if (dayActiveMin + activeMin > 1260)
                        {
                            break;
                        }

                        double bDelta = CrewWorkloadModel.ComputeWorkBurnoutDelta(activeMin, simStamina, pri, isOffshore, buildupScale, isoScale);
                        double sDrain = CrewWorkloadModel.ComputeCompletedJobStaminaDrain(pri, tpl.TemplateId);
                        if (simStamina - sDrain < Math.Max(12.0, targetStamina - 22.0) && !isHeavyWorkload)
                        {
                            break;
                        }

                        simBurnout = Math.Clamp(simBurnout + bDelta, 0.0, 100.0);
                        simStamina = Math.Clamp(simStamina - sDrain, 10.0, 100.0);
                        dayActiveMin += activeMin;

                        int compMin = Math.Clamp(nextSlotMin + activeMin, 420, 1410);
                        nextSlotMin = Math.Min(1350, compMin + (int)rng.NextRange(35, 110));
                        double cost = DispatchPricingPolicy.ComputeEstimatedCostUsd(tpl, pri, scheduledLeadDays: 3);
                        string woId = $"{tpl.EffectiveWorkOrderTypeCode}-{tpl.EffectiveWorkOrderRoleCode}-{loc.LocationId}-H{seq++:D2}";

                        entries.Add(new CrewJobHistoryEntry(
                            WorkOrderId: woId,
                            CrewId: crew.CrewId,
                            TargetEntityId: loc.LocationId,
                            Description: tpl.DisplayName,
                            Priority: pri,
                            CompletedDay: d,
                            CompletedMinuteOfDay: compMin,
                            DurationMinutes: workMin,
                            BilledCostUsd: Math.Round(cost, 2),
                            Outcome: CrewJobOutcome.COMPLETED,
                            IsEmergency: pri == DispatchPriority.EMERGENCY));
                        totalWoSpendUsd += cost;
                    }

                    int standbyMin = Math.Max(0, 1440 - dayActiveMin);
                    simStamina = Math.Clamp(simStamina + (CrewWorkloadModel.StandbyStaminaRecoveryPerMin * standbyMin), 0.0, 100.0);
                    simBurnout = Math.Clamp(simBurnout + CrewWorkloadModel.ComputeStandbyBurnoutDelta(standbyMin, isOffshore, restRecoveryScale, isoScale), 0.0, 100.0);

                    bucket.ActiveMinutesByCrewId[crew.CrewId] = bucket.ActiveMinutesByCrewId.GetValueOrDefault(crew.CrewId) + dayActiveMin;
                    bucket.TrackedMinutesByCrewId[crew.CrewId] = bucket.TrackedMinutesByCrewId.GetValueOrDefault(crew.CrewId) + 1440;
                    bucket.PlantActiveMinutes += dayActiveMin;
                    bucket.PlantCapacityMinutes += 1440;
                    AddSpendLocked(crew.CrewId, shiftPayrollUsd: Math.Round(24.0 * hourlyPayroll, 2));
                }

                // Day 1 pre-handover window (00:00..06:00 = 360 min).
                var day1Bucket = GetOrCreateDayBucketLocked(1);
                int preDawnActiveMin = 0;
                if (targetStamina < 65.0)
                {
                    int preDawnJobs = targetStamina < 48.0 ? 2 : 1;
                    int slotStart = 45;
                    for (int pi = 0; pi < preDawnJobs; pi++)
                    {
                        var complexity = pi == 0 ? TaskComplexityTier.COMPLEX : TaskComplexityTier.INTERMEDIATE;
                        var (tpl, loc) = PickJobPair(validPairsByComplexity, allValidPairs, complexity, rng);
                        var pri = pi == 0 ? DispatchPriority.EMERGENCY : DispatchPriority.NORMAL;
                        bool keepFixed = tpl.MappedWorkType is WorkOrderType.ROUTINE_COMPLIANCE or WorkOrderType.EMERGENCY_SAFETY_INSPECTION
                            || string.Equals(tpl.TemplateId, "pw-security-sentry", StringComparison.OrdinalIgnoreCase);
                        int workMin = CrewWorkloadModel.ComputeEffectiveWorkDurationMinutes(tpl.WorkDurationTicks, pri, crew.ExperienceTier, keepFixed);
                        int activeMin = Math.Min(150, CrewWorkloadModel.ComputeJobActiveMinutes(tpl, pri, crew.ExperienceTier, simStamina, roadMult));
                        if (preDawnActiveMin + activeMin > 315) break;

                        simBurnout = Math.Clamp(simBurnout + CrewWorkloadModel.ComputeWorkBurnoutDelta(activeMin, simStamina, pri, isOffshore, buildupScale, isoScale), 0.0, 100.0);
                        simStamina = Math.Clamp(simStamina - CrewWorkloadModel.ComputeCompletedJobStaminaDrain(pri, tpl.TemplateId), 10.0, 100.0);
                        preDawnActiveMin += activeMin;

                        int compMin = Math.Clamp(slotStart + activeMin, 60, 340);
                        slotStart = compMin + 25;
                        double cost = DispatchPricingPolicy.ComputeEstimatedCostUsd(tpl, pri, scheduledLeadDays: 2);
                        string woId = $"{tpl.EffectiveWorkOrderTypeCode}-{tpl.EffectiveWorkOrderRoleCode}-{loc.LocationId}-H{seq++:D2}";

                        entries.Add(new CrewJobHistoryEntry(
                            WorkOrderId: woId,
                            CrewId: crew.CrewId,
                            TargetEntityId: loc.LocationId,
                            Description: tpl.DisplayName,
                            Priority: pri,
                            CompletedDay: 1,
                            CompletedMinuteOfDay: compMin,
                            DurationMinutes: workMin,
                            BilledCostUsd: Math.Round(cost, 2),
                            Outcome: CrewJobOutcome.COMPLETED,
                            IsEmergency: pri == DispatchPriority.EMERGENCY));
                        totalWoSpendUsd += cost;
                    }
                }

                day1Bucket.ActiveMinutesByCrewId[crew.CrewId] = day1Bucket.ActiveMinutesByCrewId.GetValueOrDefault(crew.CrewId) + preDawnActiveMin;
                day1Bucket.TrackedMinutesByCrewId[crew.CrewId] = day1Bucket.TrackedMinutesByCrewId.GetValueOrDefault(crew.CrewId) + 360;
                day1Bucket.PlantActiveMinutes += preDawnActiveMin;
                day1Bucket.PlantCapacityMinutes += 360;
                AddSpendLocked(crew.CrewId, shiftPayrollUsd: Math.Round(6.0 * hourlyPayroll, 2), workOrderSpendUsd: Math.Round(totalWoSpendUsd, 2));

                var ordered = entries
                    .OrderByDescending(static e => e.CompletedDay)
                    .ThenByDescending(static e => e.CompletedMinuteOfDay)
                    .Take(MaxJobHistoryPerCrew)
                    .ToList();

                _jobHistoryByCrewId[crew.CrewId] = ordered;
                foreach (var entry in ordered)
                {
                    _recordedTerminalOrders.Add($"{entry.CrewId}::{entry.WorkOrderId}");
                }
            }
        }
    }

    private static TaskComplexityTier PickCareerComplexity(CrewExperienceTier tier, ISeededRng rng)
    {
        double r = rng.NextUnitDouble();
        return tier switch
        {
            CrewExperienceTier.WIND_TECH_1 => r < 0.70 ? TaskComplexityTier.ROUTINE : TaskComplexityTier.INTERMEDIATE,
            CrewExperienceTier.WIND_TECH_2 => r < 0.35 ? TaskComplexityTier.ROUTINE : (r < 0.85 ? TaskComplexityTier.INTERMEDIATE : TaskComplexityTier.COMPLEX),
            CrewExperienceTier.WIND_TECH_3 => r < 0.20 ? TaskComplexityTier.ROUTINE : (r < 0.55 ? TaskComplexityTier.INTERMEDIATE : TaskComplexityTier.COMPLEX),
            _ => r < 0.10 ? TaskComplexityTier.ROUTINE : (r < 0.40 ? TaskComplexityTier.INTERMEDIATE : TaskComplexityTier.COMPLEX)
        };
    }

    private static DispatchPriority PickPriorityForCareer(CrewExperienceTier tier, double targetBurnout, bool isPreDawn, ISeededRng rng)
    {
        double r = rng.NextUnitDouble();
        if (isPreDawn)
        {
            return r < 0.55 ? DispatchPriority.EMERGENCY : DispatchPriority.NORMAL;
        }
        double emgChance = tier >= CrewExperienceTier.WIND_TECH_4 ? (targetBurnout >= 60.0 ? 0.28 : 0.18)
            : (tier >= CrewExperienceTier.WIND_TECH_3 ? 0.15 : 0.08);
        double normChance = targetBurnout >= 60.0 ? 0.52 : (targetBurnout >= 20.0 ? 0.40 : 0.25);
        if (r < emgChance) return DispatchPriority.EMERGENCY;
        if (r < emgChance + normChance) return DispatchPriority.NORMAL;
        return DispatchPriority.SCHEDULE;
    }

    private static (DispatchOrderTemplate Template, SiteLocationDefinition Location) PickJobPair(
        IReadOnlyDictionary<TaskComplexityTier, List<(DispatchOrderTemplate Template, SiteLocationDefinition Location)>> byComplexity,
        IReadOnlyList<(DispatchOrderTemplate Template, SiteLocationDefinition Location)> fallback,
        TaskComplexityTier preferred,
        ISeededRng rng)
    {
        var list = byComplexity.TryGetValue(preferred, out var matched) && matched.Count > 0 ? matched : fallback;
        int idx = Math.Min(list.Count - 1, (int)(rng.NextUnitDouble() * list.Count));
        return list[idx];
    }

    public (
        Dictionary<string, List<CrewJobHistoryEntry>> JobHistory,
        List<CrewDailyUtilizationRecord> DailyUtilization,
        Dictionary<string, CrewSpendRecord> SpendTotals,
        double AuthorityFinesTotalUsd) ExportState()
    {
        lock (_lock)
        {
            var histCopy = _jobHistoryByCrewId.ToDictionary(
                static kv => kv.Key,
                static kv => kv.Value.Take(MaxJobHistoryPerCrew).ToList(),
                StringComparer.OrdinalIgnoreCase);

            var dailyCopy = _dailyBuckets
                .OrderBy(static b => b.DayNumber)
                .TakeLast(RollingUtilizationDays)
                .Select(static b => new CrewDailyUtilizationRecord(
                    DayNumber: b.DayNumber,
                    PlantActiveMinutes: b.PlantActiveMinutes,
                    PlantCapacityMinutes: b.PlantCapacityMinutes,
                    ActiveMinutesByCrewId: new Dictionary<string, int>(b.ActiveMinutesByCrewId, StringComparer.OrdinalIgnoreCase),
                    TrackedMinutesByCrewId: new Dictionary<string, int>(b.TrackedMinutesByCrewId, StringComparer.OrdinalIgnoreCase)))
                .ToList();

            var spendCopy = new Dictionary<string, CrewSpendRecord>(_spendByCrewId, StringComparer.OrdinalIgnoreCase);
            return (histCopy, dailyCopy, spendCopy, Math.Round(_authorityFinesTotalUsd, 2));
        }
    }

    private (List<double> DailyPct, List<string> Labels, int TotalActive, int TotalCap) BuildSevenDaySeriesLocked(int anchorDay, string? crewId)
    {
        var pcts = new List<double>(RollingUtilizationDays);
        var labels = new List<string>(RollingUtilizationDays);
        int totalActive = 0;
        int totalCap = 0;

        for (int offset = RollingUtilizationDays - 1; offset >= 0; offset--)
        {
            int targetDay = anchorDay - offset;
            labels.Add(offset == 0 ? "NOW" : $"D-{offset}");

            var bucket = _dailyBuckets.FirstOrDefault(b => b.DayNumber == targetDay);
            if (bucket is null)
            {
                pcts.Add(0.0);
                continue;
            }

            int active = crewId is null
                ? bucket.PlantActiveMinutes
                : bucket.ActiveMinutesByCrewId.GetValueOrDefault(crewId);
            int cap = crewId is null
                ? bucket.PlantCapacityMinutes
                : bucket.TrackedMinutesByCrewId.GetValueOrDefault(crewId);

            totalActive += active;
            totalCap += cap;
            double dayPct = cap > 0 ? Math.Clamp(100.0 * active / cap, 0.0, 100.0) : 0.0;
            pcts.Add(Math.Round(dayPct, 1));
        }

        return (pcts, labels, totalActive, totalCap);
    }

    private MutableDayBucket GetOrCreateDayBucketLocked(int day)
    {
        var existing = _dailyBuckets.FirstOrDefault(b => b.DayNumber == day);
        if (existing is not null) return existing;

        var created = new MutableDayBucket { DayNumber = day };
        _dailyBuckets.Add(created);
        _dailyBuckets.Sort(static (a, b) => a.DayNumber.CompareTo(b.DayNumber));
        while (_dailyBuckets.Count > RollingUtilizationDays)
        {
            _dailyBuckets.RemoveAt(0);
        }
        return created;
    }

    private void RecordTerminalJobLocked(
        string crewId,
        string workOrderId,
        string targetEntityId,
        string description,
        DispatchPriority priority,
        int completedDay,
        int completedMinuteOfDay,
        int durationMinutes,
        double billedCostUsd,
        CrewJobOutcome outcome,
        bool isEmergency)
    {
        string dedupKey = $"{crewId}::{workOrderId}";
        if (!_recordedTerminalOrders.Add(dedupKey))
        {
            return;
        }

        if (!_jobHistoryByCrewId.TryGetValue(crewId, out var list))
        {
            list = new List<CrewJobHistoryEntry>();
            _jobHistoryByCrewId[crewId] = list;
        }

        list.Insert(0, new CrewJobHistoryEntry(
            WorkOrderId: workOrderId,
            CrewId: crewId,
            TargetEntityId: targetEntityId,
            Description: description,
            Priority: priority,
            CompletedDay: completedDay,
            CompletedMinuteOfDay: Math.Clamp(completedMinuteOfDay, 0, 1439),
            DurationMinutes: Math.Max(1, durationMinutes),
            BilledCostUsd: Math.Round(Math.Max(0.0, billedCostUsd), 2),
            Outcome: outcome,
            IsEmergency: isEmergency));

        if (list.Count > MaxJobHistoryPerCrew)
        {
            list.RemoveRange(MaxJobHistoryPerCrew, list.Count - MaxJobHistoryPerCrew);
        }

        if (billedCostUsd > 0.0)
        {
            AddSpendLocked(crewId, workOrderSpendUsd: billedCostUsd);
        }
    }

    private void AddSpendLocked(
        string crewId,
        double onboardingUsd = 0.0,
        double shiftPayrollUsd = 0.0,
        double workOrderSpendUsd = 0.0,
        double finesUsd = 0.0)
    {
        var current = _spendByCrewId.TryGetValue(crewId, out var existing)
            ? existing
            : new CrewSpendRecord(crewId);
        _spendByCrewId[crewId] = current with
        {
            OnboardingUsd = Math.Round(current.OnboardingUsd + onboardingUsd, 2),
            ShiftPayrollUsd = Math.Round(current.ShiftPayrollUsd + shiftPayrollUsd, 2),
            WorkOrderSpendUsd = Math.Round(current.WorkOrderSpendUsd + workOrderSpendUsd, 2),
            FinesUsd = Math.Round(current.FinesUsd + finesUsd, 2)
        };
    }

    private static CrewJobOutcome ClassifyTerminalOutcome(WorkOrderRecord wo, IReadOnlyList<EventEnvelope> emittedEvents)
    {
        if (wo.Status == WorkOrderStatus.COMPLETED) return CrewJobOutcome.COMPLETED;
        if (wo.Status == WorkOrderStatus.ABORTED_FAILED)
        {
            bool preempted = emittedEvents.Any(e =>
                string.Equals(e.EventType, "WORK_ORDER_ABORTED_PENALTY", StringComparison.Ordinal)
                && EventReferencesWorkOrder(e, wo.WorkOrderId));
            if (preempted) return CrewJobOutcome.PREEMPTED;
            return wo.StatusReasonCode is WorkOrderStatusReason.FAILED_CREW_FATIGUE
                or WorkOrderStatusReason.FAILED_SAFETY_INSPECTION_HAZARD
                or WorkOrderStatusReason.ABORTED_FATIGUE_DAMAGE
                ? CrewJobOutcome.FAILED
                : CrewJobOutcome.ABORTED;
        }
        return CrewJobOutcome.ABORTED;
    }

    private static string ResolveOrderDescription(WorkOrderRecord wo) =>
        !string.IsNullOrWhiteSpace(wo.DisplayTitle)
            ? wo.DisplayTitle!
            : $"{wo.WorkType} ({wo.TargetSubsystem})";

    private static double FindOrderEventCostUsd(string workOrderId, IReadOnlyList<EventEnvelope> emittedEvents, double fallback)
    {
        foreach (var ev in emittedEvents)
        {
            if (ev.Metadata is null) continue;
            if (EventReferencesWorkOrder(ev, workOrderId)
                && ev.Metadata.TryGetValue("costUsd", out var raw)
                && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double val))
            {
                return Math.Max(0.0, val);
            }
        }
        return fallback;
    }

    private static bool EventReferencesWorkOrder(EventEnvelope ev, string workOrderId)
    {
        if (string.IsNullOrWhiteSpace(workOrderId))
        {
            return false;
        }

        if (ev.Metadata is not null
            && ev.Metadata.TryGetValue("workOrderId", out var wid)
            && string.Equals(wid, workOrderId, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        for (int i = 0; i < ev.Links.Length; i++)
        {
            if (ev.Links[i].Kind == EventEntityLinkKind.WORK_ORDER
                && string.Equals(ev.Links[i].EntityId, workOrderId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        for (int i = 0; i < ev.Args.Length; i++)
        {
            var s = ev.Args[i].StringValue;
            if (!string.IsNullOrEmpty(s) && s.Contains(workOrderId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return Catalog.MessageCatalog.Default.FormatSummary(ev).Contains(workOrderId, StringComparison.OrdinalIgnoreCase);
    }

    private static double ParseMetaDouble(IReadOnlyDictionary<string, string>? metadata, string key, double fallback) =>
        metadata is not null
        && metadata.TryGetValue(key, out var raw)
        && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)
            ? parsed
            : fallback;
}
