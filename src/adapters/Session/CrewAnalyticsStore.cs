using System.Globalization;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;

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
                        DayNumber = Math.Max(1, rec.DayNumber),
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
            int minDay = Math.Max(1, anchorDay - (RollingUtilizationDays - 1));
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
            if (targetDay < 1)
            {
                pcts.Add(0.0);
                continue;
            }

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
                && e.Summary.Contains(wo.WorkOrderId, StringComparison.OrdinalIgnoreCase));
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
            bool match = (ev.Metadata.TryGetValue("workOrderId", out var wid) && string.Equals(wid, workOrderId, StringComparison.OrdinalIgnoreCase))
                || ev.Summary.Contains(workOrderId, StringComparison.OrdinalIgnoreCase);
            if (match && ev.Metadata.TryGetValue("costUsd", out var raw) && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double val))
            {
                return Math.Max(0.0, val);
            }
        }
        return fallback;
    }

    private static double ParseMetaDouble(IReadOnlyDictionary<string, string>? metadata, string key, double fallback) =>
        metadata is not null
        && metadata.TryGetValue(key, out var raw)
        && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)
            ? parsed
            : fallback;
}
