using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using WindPark.Adapters.CommandRouter;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Diagnostics;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Persistence;

namespace WindPark.Adapters.Session;

/// <summary>
/// Manages the background real-time simulation loop over SimulationOrchestrator,
/// enforces bounded alarm, acknowledged-history &amp; historian buffers, and publishes Chaos-firewalled ScadaSnapshots.
/// Pacing at 1x speed: 1 simulated minute per 10 real seconds (1 game hour = 10 real minutes).
/// </summary>
public sealed class SimulationSessionHost : ISimulationSessionHost
{
    public const int BaseTickIntervalMsAt1x = 10_000;

    private const int MaxHistorianSamples = 120;         // 2 simulated hours at 1-min resolution
    private const int MaxHistorian15MinSamples = 96;     // 24 simulated hours at 15-min rollup
    private const int MaxHistorianHourlySamples = 168;   // 7 simulated days at 60-min rollup
    private const int MaxRetainedAlarms = 50;
    private const int MaxRetainedAcknowledgedAlarms = 200;
    private const int MaxOperationalLogEntries = 300;
    public const int DefaultAutosaveIntervalTicks = 360; // Every 6 simulated hours

    private readonly SimulationOrchestrator _orchestrator;
    private readonly SaveSlotRepository? _saveRepository;
    private readonly string? _activeSaveSlotId;
    private readonly bool _readOnlyDemoMode;
    private readonly bool _disableAutoSlowdownOnAlert;
    private volatile bool _autosaveEnabled = true;
    private volatile int _autosaveIntervalHours = 6;
    private volatile int _autosaveIntervalTicks;
    private volatile bool _autosaveOnExit = true;
    private string? _customPlantName;
    private long _lastAutosaveTick;
    private readonly SemaphoreSlim _stepLock = new(1, 1);
    private readonly object _bufferLock = new();
    private readonly List<HistorianSample> _historian = new();
    private readonly List<HistorianSample> _historian15Min = new();
    private readonly List<HistorianSample> _historianHourly = new();
    private double _lastLostMwhByCurtailment;
    private readonly List<EventEnvelope> _activeAlarms = new();
    private readonly List<AcknowledgedAlarmRecord> _acknowledgedAlarms = new();
    private readonly List<OperationalLogEntry> _operationalLog = new();
    private readonly SensorHistoryStore _sensorHistory = new();
    private readonly SensorAlertHistoryStore _sensorAlertHistory = new();
    private readonly UserSensorAlarmStore _userAlarms = new();
    private readonly FinancialLedgerStore _financialLedger = new();
    private readonly CrewAnalyticsStore _crewAnalytics = new();
    private readonly ScadaActionButtonTracker _actionButtons = new();
    private readonly HashSet<string> _watchedSensors = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<WatchlistEntry> _watchlistEntries = new();
    private readonly List<CustomInspectionTracker> _customInspectionTrackers = new();
    private int _customInspectionNextSequence = 1;
    private readonly HashSet<string> _processedCompletedMasterOrderIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _silencedSensorAlerts = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _loopCts = new();
    private readonly SemaphoreSlim _pacingSignal = new(0, 1);
    private long _logSequence;
    private bool _pendingImmediatePlantEmergencyAlarm;
    private string? _pendingImmediatePlantEmergencyEventId;
    private readonly HashSet<string> _pendingImmediateUnitEmergencyAlarms = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _pendingImmediateUnitEmergencyEventIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pendingImmediateOpenPositionUnitCodes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _pendingImmediateOpenPositionEventIds = new(StringComparer.OrdinalIgnoreCase);
    private Contracts.Presets.MapEconomyProfile? _cachedEconomyProfile;

    private Task? _backgroundLoopTask;
    private IDisposable? _perfGaugeRegistration;
    private volatile int _speedMultiplier = 1;
    private volatile bool _isPaused;
    private long _pauseEpoch;
    private int _disposed;
    private ScadaSnapshot _currentSnapshot;

    public SimulationSessionHost(
        string mapTitle,
        SimulationOrchestrator orchestrator,
        string mapId = "texas-high-plains",
        SaveSlotRepository? saveRepository = null,
        string? activeSaveSlotId = null,
        SaveSessionBuffers? restoredBuffers = null,
        int autosaveIntervalTicks = DefaultAutosaveIntervalTicks,
        bool debugUiEnabled = false,
        string? customPlantName = null,
        bool readOnlyDemoMode = false,
        bool disableAutoSlowdownOnAlert = false)
    {
        MapTitle = mapTitle;
        MapId = string.IsNullOrWhiteSpace(mapId) ? "texas-high-plains" : mapId;
        _customPlantName = string.IsNullOrWhiteSpace(customPlantName) ? null : customPlantName.Trim();
        _debugUiEnabled = debugUiEnabled;
        _orchestrator = orchestrator;
        _readOnlyDemoMode = readOnlyDemoMode;
        _disableAutoSlowdownOnAlert = disableAutoSlowdownOnAlert;
        _saveRepository = readOnlyDemoMode ? null : saveRepository;
        _activeSaveSlotId = readOnlyDemoMode || string.IsNullOrWhiteSpace(activeSaveSlotId) ? null : SaveSlotRepository.NormalizeSlotId(activeSaveSlotId);
        _autosaveIntervalTicks = readOnlyDemoMode ? 0 : Math.Max(0, autosaveIntervalTicks);
        _autosaveEnabled = !readOnlyDemoMode && _autosaveIntervalTicks > 0;
        _autosaveOnExit = !readOnlyDemoMode;
        _autosaveIntervalHours = _autosaveIntervalTicks > 0
            ? Math.Max(1, (int)Math.Round((_autosaveIntervalTicks * Math.Max(1, orchestrator.SimulatedMinutesPerTick)) / 60.0))
            : 6;
        _lastAutosaveTick = orchestrator.CurrentState.Tick;

        _lastLostMwhByCurtailment = orchestrator.CurrentState.PlantBessGrid.LostMwhByCurtailment;
        if (orchestrator.CurrentState.WorkEmergency.WorkOrders is not null)
        {
            foreach (var existingOrder in orchestrator.CurrentState.WorkEmergency.WorkOrders)
            {
                if (existingOrder.IsMasterWorkOrder && existingOrder.Status == WorkOrderStatus.COMPLETED)
                {
                    _processedCompletedMasterOrderIds.Add(existingOrder.WorkOrderId);
                }
            }
        }

        if (restoredBuffers is not null)
        {
            _historian.AddRange(restoredBuffers.Historian.TakeLast(MaxHistorianSamples));
            if (restoredBuffers.Historian15Min is not null)
            {
                _historian15Min.AddRange(restoredBuffers.Historian15Min.TakeLast(MaxHistorian15MinSamples));
            }
            if (restoredBuffers.HistorianHourly is not null)
            {
                _historianHourly.AddRange(restoredBuffers.HistorianHourly.TakeLast(MaxHistorianHourlySamples));
            }
            _activeAlarms.AddRange(restoredBuffers.ActiveAlarms.Take(MaxRetainedAlarms));
            _acknowledgedAlarms.AddRange(restoredBuffers.AcknowledgedAlarms.Take(MaxRetainedAcknowledgedAlarms));
            _operationalLog.AddRange(restoredBuffers.OperationalLog.Take(MaxOperationalLogEntries));
            _logSequence = _operationalLog.Count;
            _userAlarms.RestoreState(restoredBuffers.UserAlarmNextSequence, restoredBuffers.UserAlarmRules);
            foreach (var entry in restoredBuffers.WatchlistEntries)
            {
                _watchlistEntries.Add(entry);
                if (entry.Kind == WatchlistEntryKind.SENSOR)
                {
                    _watchedSensors.Add(entry.TargetId);
                }
            }
            _customInspectionNextSequence = Math.Max(1, restoredBuffers.CustomInspectionNextSequence);
            if (restoredBuffers.CustomInspectionTrackers is not null)
            {
                foreach (var tracker in restoredBuffers.CustomInspectionTrackers)
                {
                    if (!string.IsNullOrWhiteSpace(tracker.TrackerId)
                        && !string.IsNullOrWhiteSpace(tracker.LocationId)
                        && !string.IsNullOrWhiteSpace(tracker.Description))
                    {
                        _customInspectionTrackers.Add(tracker with
                        {
                            Description = CustomInspectionTracker.SanitizeDescription(tracker.Description),
                            IntervalDays = CustomInspectionTracker.ClampIntervalDays(tracker.IntervalDays),
                            Notes = CustomInspectionTracker.SanitizeNotes(tracker.Notes)
                        });
                    }
                }
            }
            _sensorHistory.RestoreState(
                restoredBuffers.SensorHistory,
                orchestrator.CurrentState.Tick,
                restoredBuffers.SensorSampleIntervals);
            _sensorAlertHistory.RestoreState(restoredBuffers.SensorAlerts);
            _financialLedger.Restore(
                restoredBuffers.DailyFinancials,
                orchestrator.CurrentState.PlantBessGrid,
                restoredBuffers.LedgerOpeningCashBalanceUsd);
            _crewAnalytics.Restore(
                restoredBuffers.CrewJobHistory,
                restoredBuffers.CrewDailyUtilization,
                restoredBuffers.CrewSpendTotals,
                restoredBuffers.AuthorityFinesTotalUsd);
            if (restoredBuffers.SilencedSensorAlerts is not null)
            {
                foreach (string key in restoredBuffers.SilencedSensorAlerts)
                {
                    if (SensorOemAlertCatalog.IsValidSilencedMonitorKey(key))
                    {
                        _silencedSensorAlerts.Add(key.Trim().ToLowerInvariant());
                    }
                }
            }

            AppendOperationalLogLocked(
                tick: orchestrator.CurrentState.Tick,
                dayNumber: orchestrator.CurrentState.WeatherSite.DayNumber,
                minuteOfDay: orchestrator.CurrentState.WeatherSite.MinuteOfDay,
                category: OperationalLogCategory.SYSTEM_MILESTONE,
                actor: "SCADA System",
                targetEntityId: "PLANT-WIDE",
                summary: $"Resumed saved session ({_activeSaveSlotId ?? "save"}) at Day {orchestrator.CurrentState.WeatherSite.DayNumber}.");
        }
        else
        {
            _operationalLog.Add(new OperationalLogEntry(
                EntryId: $"oplog-{Interlocked.Increment(ref _logSequence)}",
                Tick: orchestrator.CurrentState.Tick,
                DayNumber: orchestrator.CurrentState.WeatherSite.DayNumber,
                MinuteOfDay: orchestrator.CurrentState.WeatherSite.MinuteOfDay,
                Category: OperationalLogCategory.SYSTEM_MILESTONE,
                Actor: "SCADA System",
                TargetEntityId: "PLANT-WIDE",
                Summary: $"SCADA session initialized for map '{mapTitle}'."));
            _financialLedger.InitializeBaseline(orchestrator.CurrentState.PlantBessGrid);
            if (orchestrator.CurrentState.Tick == 0)
            {
                _crewAnalytics.InitializePreexistingCrewHistory(orchestrator.CurrentState, orchestrator.MasterSeed);
            }
        }

        if (_historian.Count == 0)
        {
            RecordHistorianSampleLocked(orchestrator.CurrentState, _financialLedger.CurrentCashBalanceUsd, isInitialBaseline: true);
        }

        _currentSnapshot = BindLedgerCashBalance(ScadaSnapshotProjector.Project(
            orchestrator.CurrentState,
            _activeAlarms.ToList(),
            Array.Empty<SubsystemSupervisionRecord>(),
            _historian.ToList(),
            _acknowledgedAlarms.ToList(),
            _operationalLog.ToList()));
        if (restoredBuffers is null || restoredBuffers.SensorHistory.Count == 0)
        {
            _sensorHistory.RecordSnapshot(_currentSnapshot);
        }

        _perfGaugeRegistration = WindParkPerfEventSource.Log.RegisterSessionGaugeProvider(CapturePerfGaugeSnapshot);
    }

    private SessionPerfGaugeSnapshot CapturePerfGaugeSnapshot()
    {
        var snap = _currentSnapshot;
        int histCount;
        int opLogCount;
        lock (_bufferLock)
        {
            histCount = _historian.Count;
            opLogCount = _operationalLog.Count;
        }

        int activeSensors = ScadaSensorStatusBuilder.BuildAllSensors(snap).Count;
        return new SessionPerfGaugeSnapshot(
            SpeedMultiplier: _speedMultiplier,
            IsPaused: _isPaused ? 1 : 0,
            Tick: snap.Tick,
            ActiveTurbines: snap.TurbineFleet.Turbines.Count,
            ActiveSensors: activeSensors,
            ActiveControllers: snap.SystemHealth.Count,
            ActiveAlarms: snap.ActiveAlarms.Count,
            OpenWorkOrders: snap.WorkEmergency.ActiveWorkOrderCount,
            HistorianSamples: histCount,
            OpLogEntries: opLogCount);
    }

    public EventEnvelope? TryInjectStartupWelcomeAlarm(EventEnvelope alarm)
    {
        if (_readOnlyDemoMode || alarm is null || string.IsNullOrWhiteSpace(alarm.EventId))
        {
            return null;
        }

        lock (_bufferLock)
        {
            bool alreadyPresent = _activeAlarms.Any(a => string.Equals(a.EventId, alarm.EventId, StringComparison.OrdinalIgnoreCase))
                || _acknowledgedAlarms.Any(a => string.Equals(a.Alarm.EventId, alarm.EventId, StringComparison.OrdinalIgnoreCase));
            if (alreadyPresent)
            {
                return null;
            }

            _activeAlarms.Insert(0, alarm);
            if (_activeAlarms.Count > MaxRetainedAlarms)
            {
                _activeAlarms.RemoveRange(MaxRetainedAlarms, _activeAlarms.Count - MaxRetainedAlarms);
            }

            _currentSnapshot = _currentSnapshot with
            {
                ActiveAlarms = _activeAlarms.ToList(),
                PlantKpis = _currentSnapshot.PlantKpis with
                {
                    ActiveAlarmCount = _activeAlarms.Count,
                    CriticalAlarmCount = _activeAlarms.Count(a => a.Severity is AlarmSeverity.CRITICAL or AlarmSeverity.EMERGENCY)
                }
            };
        }

        SnapshotUpdated?.Invoke(_currentSnapshot);
        return alarm;
    }

    public IReadOnlyList<SensorHistoryPoint> GetSensorHistory(string sensorId) =>
        _sensorHistory.GetHistory(sensorId, CurrentSnapshot);

    public int GetSensorSampleIntervalTicks(string sensorId, int defaultIntervalTicks = SensorHistoryStore.SampleIntervalTicks) =>
        _sensorHistory.GetSampleIntervalTicks(sensorId, defaultIntervalTicks);

    public bool SetSensorSampleIntervalTicks(string sensorId, int intervalTicks)
    {
        bool ok = _sensorHistory.SetSampleIntervalTicks(sensorId, intervalTicks, CurrentSnapshot);
        if (ok) SensorSampleIntervalChanged?.Invoke();
        return ok;
    }

    public void ClearSensorHistory(string sensorId)
    {
        _sensorHistory.ClearHistory(sensorId, CurrentSnapshot);
        SensorHistoryReset?.Invoke(ScadaSensorStatusBuilder.NormalizeSensorId(sensorId));
    }

    public IReadOnlyList<HistorianSample> GetPlantHistorian(int horizonHours)
    {
        lock (_bufferLock)
        {
            if (horizonHours <= 2)
            {
                return _historian.ToList();
            }

            IReadOnlyList<HistorianSample> primary = horizonHours <= 24
                ? (_historian15Min.Count >= 2 ? _historian15Min : _historian)
                : (_historianHourly.Count >= 2
                    ? _historianHourly
                    : (_historian15Min.Count >= 2 ? _historian15Min : _historian));

            var result = new List<HistorianSample>(primary.Count + 1);
            result.AddRange(primary);
            if (_historian.Count > 0)
            {
                var latest = _historian[^1];
                if (result.Count == 0 || result[^1].Tick < latest.Tick)
                {
                    result.Add(latest);
                }
            }
            return result;
        }
    }

    public SensorAlertHistorySummary GetSensorAlertHistory(string sensorId) =>
        _sensorAlertHistory.GetHistory(sensorId);

    public IReadOnlyDictionary<string, int> GetSensorAlertCounts() =>
        _sensorAlertHistory.GetTotalAlertCounts();

    public bool IsSensorWatched(string sensorId)
    {
        string canonical = ScadaSensorStatusBuilder.NormalizeSensorId(sensorId);
        lock (_bufferLock)
        {
            return _watchedSensors.Contains(canonical);
        }
    }

    public void SetSensorWatched(string sensorId, bool watched)
    {
        string canonical = ScadaSensorStatusBuilder.NormalizeSensorId(sensorId);
        string entryId = $"sensor:{canonical}";
        bool changed;
        lock (_bufferLock)
        {
            changed = watched ? _watchedSensors.Add(canonical) : _watchedSensors.Remove(canonical);
            if (watched)
            {
                if (_watchlistEntries.All(e => !string.Equals(e.EntryId, entryId, StringComparison.OrdinalIgnoreCase)))
                {
                    var found = ScadaSensorStatusBuilder.FindSensorById(_currentSnapshot, canonical);
                    _watchlistEntries.Add(new WatchlistEntry(
                        EntryId: entryId,
                        Kind: WatchlistEntryKind.SENSOR,
                        TargetId: canonical,
                        HostEntityId: found?.HostEntityId ?? "site",
                        DisplayName: found?.SensorName ?? canonical));
                }
            }
            else
            {
                _watchlistEntries.RemoveAll(e => string.Equals(e.EntryId, entryId, StringComparison.OrdinalIgnoreCase));
            }
        }

        if (changed)
        {
            WatchedSensorsChanged?.Invoke();
        }
    }

    public int SetSensorsWatchedBatch(IEnumerable<string> sensorIds, bool watched)
    {
        ArgumentNullException.ThrowIfNull(sensorIds);
        int changedCount = 0;
        Dictionary<string, ScadaSensorStatusItem>? sensorLookup = null;

        if (watched)
        {
            var allSensors = ScadaSensorStatusBuilder.BuildAllSensors(_currentSnapshot);
            sensorLookup = new Dictionary<string, ScadaSensorStatusItem>(allSensors.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var s in allSensors)
            {
                sensorLookup.TryAdd(s.SensorId, s);
            }
        }

        lock (_bufferLock)
        {
            if (watched)
            {
                var existingEntryIds = _watchlistEntries
                    .Select(static e => e.EntryId)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                foreach (string rawId in sensorIds)
                {
                    if (string.IsNullOrWhiteSpace(rawId)) continue;
                    string canonical = ScadaSensorStatusBuilder.NormalizeSensorId(rawId);
                    string entryId = $"sensor:{canonical}";
                    if (_watchedSensors.Add(canonical))
                    {
                        changedCount++;
                    }
                    if (existingEntryIds.Add(entryId))
                    {
                        sensorLookup!.TryGetValue(canonical, out var found);
                        _watchlistEntries.Add(new WatchlistEntry(
                            EntryId: entryId,
                            Kind: WatchlistEntryKind.SENSOR,
                            TargetId: canonical,
                            HostEntityId: found?.HostEntityId ?? "site",
                            DisplayName: found?.SensorName ?? canonical));
                    }
                }
            }
            else
            {
                var toRemove = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string rawId in sensorIds)
                {
                    if (string.IsNullOrWhiteSpace(rawId)) continue;
                    string canonical = ScadaSensorStatusBuilder.NormalizeSensorId(rawId);
                    if (_watchedSensors.Remove(canonical))
                    {
                        changedCount++;
                        toRemove.Add($"sensor:{canonical}");
                    }
                }
                if (toRemove.Count > 0)
                {
                    _watchlistEntries.RemoveAll(e => toRemove.Contains(e.EntryId));
                }
            }
        }

        if (changedCount > 0)
        {
            WatchedSensorsChanged?.Invoke();
        }

        return changedCount;
    }

    public int SampleAllSensorHistoryNow()
    {
        var snap = _currentSnapshot;
        _sensorHistory.RecordSnapshot(snap);
        return ScadaSensorStatusBuilder.BuildAllSensors(snap).Count;
    }

    public (int Utf8ByteCount, double ElapsedMs) RunInMemorySerializationStressPass()
    {
        var sw = Stopwatch.StartNew();
        var doc = BuildSaveDocument("stress-inmemory");
        long bytes = SaveGameSerializer.MeasureSerializedUtf8Bytes(doc);
        sw.Stop();
        return ((int)Math.Min(int.MaxValue, bytes), sw.Elapsed.TotalMilliseconds);
    }

    public IReadOnlySet<string> GetWatchedSensorIds()
    {
        lock (_bufferLock)
        {
            return new HashSet<string>(_watchedSensors, StringComparer.OrdinalIgnoreCase);
        }
    }

    public bool IsTurbineComponentWatched(string turbineId, string componentKey)
    {
        string entryId = $"comp:{turbineId}:{componentKey}";
        lock (_bufferLock)
        {
            return _watchlistEntries.Any(e => string.Equals(e.EntryId, entryId, StringComparison.OrdinalIgnoreCase));
        }
    }

    public void SetTurbineComponentWatched(string turbineId, string componentKey, string displayName, bool watched)
    {
        string entryId = $"comp:{turbineId}:{componentKey}";
        bool changed = false;
        lock (_bufferLock)
        {
            int idx = _watchlistEntries.FindIndex(e => string.Equals(e.EntryId, entryId, StringComparison.OrdinalIgnoreCase));
            if (watched && idx < 0)
            {
                _watchlistEntries.Add(new WatchlistEntry(
                    EntryId: entryId,
                    Kind: WatchlistEntryKind.TURBINE_COMPONENT,
                    TargetId: componentKey,
                    HostEntityId: turbineId,
                    DisplayName: displayName));
                changed = true;
            }
            else if (!watched && idx >= 0)
            {
                _watchlistEntries.RemoveAt(idx);
                changed = true;
            }
        }

        if (changed)
        {
            WatchedSensorsChanged?.Invoke();
        }
    }

    public IReadOnlyList<WatchlistEntry> GetWatchlistEntries()
    {
        lock (_bufferLock)
        {
            return _watchlistEntries.ToList();
        }
    }

    public bool RemoveWatchlistEntry(string entryId)
    {
        bool changed = false;
        lock (_bufferLock)
        {
            var match = _watchlistEntries.FirstOrDefault(e => string.Equals(e.EntryId, entryId, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                _watchlistEntries.Remove(match);
                if (match.Kind == WatchlistEntryKind.SENSOR)
                {
                    _watchedSensors.Remove(match.TargetId);
                }
                changed = true;
            }
        }

        if (changed)
        {
            WatchedSensorsChanged?.Invoke();
        }
        return changed;
    }

    public IReadOnlyList<UserSensorAlarmRule> GetUserAlarmRules(string? sensorId = null) =>
        _userAlarms.GetRules(sensorId);

    public UserSensorAlarmRule AddUserAlarmRule(
        string sensorId,
        SensorAlarmComparisonOp comparisonOp,
        double thresholdValue,
        AlarmSeverity severity,
        string? customLabel = null)
    {
        var rule = _userAlarms.AddRule(sensorId, comparisonOp, thresholdValue, severity, customLabel);
        UserAlarmRulesChanged?.Invoke();
        return rule;
    }

    public bool UpdateUserAlarmRule(
        string ruleId,
        SensorAlarmComparisonOp comparisonOp,
        double thresholdValue,
        AlarmSeverity severity,
        string? customLabel,
        bool enabled)
    {
        bool ok = _userAlarms.UpdateRule(ruleId, comparisonOp, thresholdValue, severity, customLabel, enabled);
        if (ok) UserAlarmRulesChanged?.Invoke();
        return ok;
    }

    public bool DeleteUserAlarmRule(string ruleId)
    {
        bool ok = _userAlarms.DeleteRule(ruleId);
        if (ok) UserAlarmRulesChanged?.Invoke();
        return ok;
    }

    public (UserSensorAlarmRule? SourceRule, IReadOnlyList<(string SensorId, string SensorName, bool AlreadyExists)> Targets) PreviewCopyUserAlarmRuleToSimilarSensors(string ruleId)
    {
        var source = _userAlarms.GetRules().FirstOrDefault(r => string.Equals(r.RuleId, ruleId, StringComparison.OrdinalIgnoreCase));
        if (source is null)
        {
            return (null, Array.Empty<(string, string, bool)>());
        }

        var snap = CurrentSnapshot;
        var similarIds = ScadaSensorStatusBuilder.FindSimilarSensorIds(snap, source.SensorId);
        var (previewSource, rawTargets) = _userAlarms.PreviewCopyRuleToSensors(ruleId, similarIds);
        if (previewSource is null || rawTargets.Count == 0)
        {
            return (previewSource, Array.Empty<(string, string, bool)>());
        }

        var results = new List<(string SensorId, string SensorName, bool AlreadyExists)>(rawTargets.Count);
        for (int i = 0; i < rawTargets.Count; i++)
        {
            var (sid, exists) = rawTargets[i];
            string name = ScadaSensorStatusBuilder.TryBuildSingleSensor(snap, sid, out var info) && info is not null
                ? info.SensorName
                : sid;
            results.Add((sid, name, exists));
        }

        return (previewSource, results);
    }

    public (int CopiedCount, int SkippedExistingCount, int TotalSimilarSensors, string AlarmCode) CopyUserAlarmRuleToSimilarSensors(string ruleId)
    {
        var source = _userAlarms.GetRules().FirstOrDefault(r => string.Equals(r.RuleId, ruleId, StringComparison.OrdinalIgnoreCase));
        if (source is null)
        {
            return (0, 0, 0, string.Empty);
        }

        var similarIds = ScadaSensorStatusBuilder.FindSimilarSensorIds(CurrentSnapshot, source.SensorId);
        if (similarIds.Count == 0)
        {
            return (0, 0, 0, source.AlarmCode);
        }

        var (copied, skipped, _) = _userAlarms.CopyRuleToSensors(ruleId, similarIds);
        if (copied > 0)
        {
            UserAlarmRulesChanged?.Invoke();
        }

        return (copied, skipped, similarIds.Count, source.AlarmCode);
    }

    public bool IsOemSensorAlertSilenced(string sensorId, string alarmCode)
    {
        if (!SensorOemAlertCatalog.CanSilence(sensorId, alarmCode))
        {
            return false;
        }

        string key = SensorOemAlertCatalog.BuildMonitorKey(sensorId, alarmCode);
        lock (_bufferLock)
        {
            return _silencedSensorAlerts.Contains(key);
        }
    }

    public bool SetOemSensorAlertSilenced(string sensorId, string alarmCode, bool silenced)
    {
        if (!SensorOemAlertCatalog.CanSilence(sensorId, alarmCode))
        {
            return false;
        }

        string canonicalSensor = SensorOemAlertCatalog.NormalizeSensorId(sensorId);
        string normalizedCode = alarmCode.Trim().ToUpperInvariant();
        string key = SensorOemAlertCatalog.BuildMonitorKey(canonicalSensor, normalizedCode);

        bool changed;
        ScadaSnapshot? updatedSnapshot = null;

        lock (_bufferLock)
        {
            changed = silenced
                ? _silencedSensorAlerts.Add(key)
                : _silencedSensorAlerts.Remove(key);

            if (changed)
            {
                if (silenced)
                {
                    _activeAlarms.RemoveAll(IsOemSensorEventSilencedLocked);
                }

                var snap = _currentSnapshot;
                AppendOperationalLogLocked(
                    tick: snap.Tick,
                    dayNumber: snap.WeatherSite.DayNumber,
                    minuteOfDay: snap.WeatherSite.MinuteOfDay,
                    category: OperationalLogCategory.ADJUSTMENT,
                    actor: "Operator",
                    targetEntityId: canonicalSensor,
                    summary: silenced
                        ? $"Permanently silenced OEM sensor alert [{normalizedCode}] on '{canonicalSensor}'."
                        : $"Re-enabled OEM sensor alert [{normalizedCode}] on '{canonicalSensor}'.");

                var alarmsCopy = _activeAlarms.ToList();
                var opLogCopy = _operationalLog.ToList();
                updatedSnapshot = snap with
                {
                    ActiveAlarms = alarmsCopy,
                    OperationalLog = opLogCopy,
                    PlantKpis = snap.PlantKpis with
                    {
                        ActiveAlarmCount = alarmsCopy.Count,
                        CriticalAlarmCount = alarmsCopy.Count(a => a.Severity is AlarmSeverity.CRITICAL or AlarmSeverity.EMERGENCY)
                    }
                };
                _currentSnapshot = updatedSnapshot;
            }
        }

        if (changed)
        {
            SilencedSensorAlertsChanged?.Invoke();
            if (updatedSnapshot is not null)
            {
                SnapshotUpdated?.Invoke(updatedSnapshot);
            }
        }

        return true;
    }

    public IReadOnlySet<string> GetSilencedOemSensorAlertKeys()
    {
        lock (_bufferLock)
        {
            return new HashSet<string>(_silencedSensorAlerts, StringComparer.OrdinalIgnoreCase);
        }
    }

    public IReadOnlyList<CustomInspectionTracker> GetCustomInspectionTrackers()
    {
        lock (_bufferLock)
        {
            return _customInspectionTrackers.ToList();
        }
    }

    public CustomInspectionTracker? AddCustomInspectionTracker(
        string locationId,
        string description,
        InspectionTrackerType type,
        int intervalDays,
        string? linkedTemplateId = null,
        string? notes = null,
        int? initialLastCompletedDay = null)
    {
        string normalizedLoc = string.IsNullOrWhiteSpace(locationId) ? "SITE-WIDE" : locationId.Trim().ToUpperInvariant();
        string cleanDesc = CustomInspectionTracker.SanitizeDescription(description);
        if (cleanDesc.Length == 0)
        {
            return null;
        }

        string? cleanTpl = string.IsNullOrWhiteSpace(linkedTemplateId) ? null : linkedTemplateId.Trim();
        string? cleanNotes = CustomInspectionTracker.SanitizeNotes(notes);
        int clampedDays = CustomInspectionTracker.ClampIntervalDays(intervalDays);
        int? cleanLastDay = initialLastCompletedDay is > 0 ? initialLastCompletedDay : null;

        CustomInspectionTracker created;
        lock (_bufferLock)
        {
            string id = $"INSP-{_customInspectionNextSequence:D3}";
            _customInspectionNextSequence++;
            created = new CustomInspectionTracker(
                TrackerId: id,
                LocationId: normalizedLoc,
                Description: cleanDesc,
                Type: type,
                IntervalDays: clampedDays,
                LastCompletedDay: cleanLastDay,
                LinkedTemplateId: cleanTpl,
                Notes: cleanNotes);
            _customInspectionTrackers.Add(created);
        }

        CustomInspectionTrackersChanged?.Invoke();
        return created;
    }

    public bool UpdateCustomInspectionTracker(
        string trackerId,
        string locationId,
        string description,
        InspectionTrackerType type,
        int intervalDays,
        string? linkedTemplateId = null,
        string? notes = null)
    {
        if (string.IsNullOrWhiteSpace(trackerId)) return false;
        string normalizedLoc = string.IsNullOrWhiteSpace(locationId) ? "SITE-WIDE" : locationId.Trim().ToUpperInvariant();
        string cleanDesc = CustomInspectionTracker.SanitizeDescription(description);
        if (cleanDesc.Length == 0) return false;

        string? cleanTpl = string.IsNullOrWhiteSpace(linkedTemplateId) ? null : linkedTemplateId.Trim();
        string? cleanNotes = CustomInspectionTracker.SanitizeNotes(notes);
        int clampedDays = CustomInspectionTracker.ClampIntervalDays(intervalDays);

        bool updated = false;
        lock (_bufferLock)
        {
            int idx = _customInspectionTrackers.FindIndex(t =>
                string.Equals(t.TrackerId, trackerId, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                _customInspectionTrackers[idx] = _customInspectionTrackers[idx] with
                {
                    LocationId = normalizedLoc,
                    Description = cleanDesc,
                    Type = type,
                    IntervalDays = clampedDays,
                    LinkedTemplateId = cleanTpl,
                    Notes = cleanNotes
                };
                updated = true;
            }
        }

        if (updated)
        {
            CustomInspectionTrackersChanged?.Invoke();
        }
        return updated;
    }

    public bool MarkCustomInspectionCompleted(string trackerId, int completedDay)
    {
        if (string.IsNullOrWhiteSpace(trackerId)) return false;
        int day = Math.Max(1, completedDay);
        bool updated = false;
        lock (_bufferLock)
        {
            int idx = _customInspectionTrackers.FindIndex(t =>
                string.Equals(t.TrackerId, trackerId, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                _customInspectionTrackers[idx] = _customInspectionTrackers[idx] with { LastCompletedDay = day };
                updated = true;
            }
        }

        if (updated)
        {
            CustomInspectionTrackersChanged?.Invoke();
        }
        return updated;
    }

    public bool DeleteCustomInspectionTracker(string trackerId)
    {
        if (string.IsNullOrWhiteSpace(trackerId)) return false;
        bool removed;
        lock (_bufferLock)
        {
            removed = _customInspectionTrackers.RemoveAll(t =>
                string.Equals(t.TrackerId, trackerId, StringComparison.OrdinalIgnoreCase)) > 0;
        }

        if (removed)
        {
            CustomInspectionTrackersChanged?.Invoke();
        }
        return removed;
    }

    private bool IsOemSensorEventSilencedLocked(EventEnvelope ev)
    {
        if (_silencedSensorAlerts.Count == 0
            || ev.Visibility != EventVisibility.PLAYER_SCADA
            || ev.SourceEngine is EngineId.WORK_FLEET_EMERGENCY or EngineId.CHAOS_ENGINE
            || string.IsNullOrWhiteSpace(ev.AlarmCode))
        {
            return false;
        }

        var sensorIds = SensorAlertHistoryStore.ResolveSensorIdsForEvent(ev);
        if (sensorIds.Count == 0)
        {
            return false;
        }

        foreach (string sid in sensorIds)
        {
            if (SensorOemAlertCatalog.CanSilence(sid, ev.AlarmCode)
                && _silencedSensorAlerts.Contains(SensorOemAlertCatalog.BuildMonitorKey(sid, ev.AlarmCode)))
            {
                return true;
            }
        }

        return false;
    }

    public IReadOnlyList<DailyFinancialSummary> GetDailyFinancialLedger() =>
        _financialLedger.GetLedger();

    public PlantCrewLoadSummary GetPlantCrewLoadSummary() =>
        _crewAnalytics.GetPlantCrewLoadSummary(_currentSnapshot.WeatherSite.DayNumber);

    public IReadOnlyDictionary<string, double> GetCrewSevenDayLoads() =>
        _crewAnalytics.GetCrewSevenDayLoads(_currentSnapshot.WeatherSite.DayNumber);

    public CrewPerformanceSummary GetCrewPerformanceSummary(string crewId) =>
        _crewAnalytics.GetCrewPerformanceSummary(crewId, _currentSnapshot.WeatherSite.DayNumber);

    public double GetLedgerCashBalanceUsd() =>
        _financialLedger.CurrentCashBalanceUsd;

    public double GetLedgerOpeningCashBalanceUsd() =>
        _financialLedger.OpeningCashBalanceUsd;

    private ScadaSnapshot BindLedgerCashBalance(ScadaSnapshot snapshot)
    {
        double ledgerBalance = _financialLedger.CurrentCashBalanceUsd;
        return snapshot with
        {
            PlantBessGrid = snapshot.PlantBessGrid with { CashBalanceUsd = ledgerBalance }
        };
    }

    private volatile bool _debugUiEnabled;
    public string MapTitle { get; }
    public string MapId { get; }
    public string? ActiveSaveSlotId => _activeSaveSlotId;
    public ulong? MasterSeed => _orchestrator.MasterSeed;
    public bool DebugUiEnabled => _debugUiEnabled;
    public ScadaSnapshot CurrentSnapshot => _currentSnapshot;
    public int SpeedMultiplier => _speedMultiplier;
    public bool IsPaused => _isPaused;
    public ScadaActionButtonTracker ActionButtons => _actionButtons;

    public event Action<ScadaSnapshot>? SnapshotUpdated;
    public event Action<EventEnvelope>? SpeedAutoResetTo1x;
    public event Action? WatchedSensorsChanged;
    public event Action? UserAlarmRulesChanged;
    public event Action? SilencedSensorAlertsChanged;
    public event Action? SensorSampleIntervalChanged;
    public event Action<string>? SensorHistoryReset;
    public event Action? CustomInspectionTrackersChanged;
    public event Action<string>? SessionSaved;
    public event Action<bool>? DebugUiEnabledChanged;
    public event Action? PlaybackStateChanged;

    public void SetDebugUiEnabled(bool enabled)
    {
        if (_debugUiEnabled == enabled)
        {
            return;
        }

        _debugUiEnabled = enabled;
        DebugUiEnabledChanged?.Invoke(enabled);
    }

    public SaveGameDocument BuildSaveDocument(string? overrideSlotId = null)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return BuildSaveDocumentCore(overrideSlotId);
        }

        _stepLock.Wait();
        try
        {
            return BuildSaveDocumentCore(overrideSlotId);
        }
        finally
        {
            _stepLock.Release();
        }
    }

    private SaveGameDocument BuildSaveDocumentCore(string? overrideSlotId = null)
    {
        string slotId = SaveSlotRepository.NormalizeSlotId(overrideSlotId ?? _activeSaveSlotId ?? "slot-1");
        var world = _orchestrator.CurrentState;
        var (nextSeq, userRules) = _userAlarms.ExportState();
        var (crewHistory, crewDailyUtil, crewSpend, authFinesTotal) = _crewAnalytics.ExportState();
        SaveSessionBuffers buffers;
        int histCount;

        lock (_bufferLock)
        {
            histCount = _historian.Count;
            buffers = new SaveSessionBuffers(
                Historian: _historian.ToList(),
                ActiveAlarms: _activeAlarms.ToList(),
                AcknowledgedAlarms: _acknowledgedAlarms.ToList(),
                OperationalLog: _operationalLog.ToList(),
                UserAlarmNextSequence: nextSeq,
                UserAlarmRules: userRules,
                WatchlistEntries: _watchlistEntries.ToList(),
                SensorHistory: _sensorHistory.ExportState(),
                SensorAlerts: _sensorAlertHistory.ExportState(),
                DailyFinancials: _financialLedger.GetLedger(),
                SilencedSensorAlerts: _silencedSensorAlerts.OrderBy(static k => k, StringComparer.OrdinalIgnoreCase).ToList(),
                LedgerOpeningCashBalanceUsd: _financialLedger.OpeningCashBalanceUsd,
                Historian15Min: _historian15Min.ToList(),
                HistorianHourly: _historianHourly.ToList(),
                CustomInspectionNextSequence: _customInspectionNextSequence,
                CustomInspectionTrackers: _customInspectionTrackers.ToList(),
                CrewJobHistory: crewHistory,
                CrewDailyUtilization: crewDailyUtil,
                CrewSpendTotals: crewSpend,
                AuthorityFinesTotalUsd: authFinesTotal,
                SensorSampleIntervals: _sensorHistory.ExportSampleIntervals());
        }

        var syncedWorld = world with
        {
            PlantBessGrid = world.PlantBessGrid with { CashBalanceUsd = _financialLedger.CurrentCashBalanceUsd }
        };

        return new SaveGameDocument(
            SchemaVersion: SaveGameMigrator.CurrentSchemaVersion,
            SaveId: slotId,
            MapId: MapId,
            SavedAtIso: DateTimeOffset.UtcNow.ToString("O"),
            MasterSeed: _orchestrator.MasterSeed,
            CurrentTick: syncedWorld.Tick,
            State: syncedWorld,
            HistorianSummary: new SaveHistorianSummary(MaxHistorianSamples, histCount),
            MapTitle: MapTitle,
            SimulatedMinutesPerTick: _orchestrator.SimulatedMinutesPerTick,
            SessionBuffers: buffers,
            CustomPlantName: _customPlantName);
    }

    public string? CustomPlantName => _customPlantName;
    public string EffectivePlantName => string.IsNullOrWhiteSpace(_customPlantName) ? MapTitle : _customPlantName!;
    public bool AutosaveEnabled => _autosaveEnabled;
    public int AutosaveIntervalHours => _autosaveIntervalHours;
    public bool AutosaveOnExit => _autosaveOnExit;
    public event Action<string>? PlantNameChanged;

    public void SetCustomPlantName(string? customName)
    {
        string? trimmed = string.IsNullOrWhiteSpace(customName) ? null : customName.Trim();
        if (trimmed is not null && trimmed.Length > 80)
        {
            trimmed = trimmed[..80].Trim();
        }
        if (string.Equals(_customPlantName, trimmed, StringComparison.Ordinal))
        {
            return;
        }

        _customPlantName = trimmed;
        string effective = EffectivePlantName;
        lock (_bufferLock)
        {
            AppendOperationalLogLocked(
                tick: _currentSnapshot.Tick,
                dayNumber: _currentSnapshot.WeatherSite.DayNumber,
                minuteOfDay: _currentSnapshot.WeatherSite.MinuteOfDay,
                category: OperationalLogCategory.SYSTEM_MILESTONE,
                actor: "Plant Settings",
                targetEntityId: "PLANT-WIDE",
                summary: $"Wind park display name updated to '{effective}'.");
        }
        PlantNameChanged?.Invoke(effective);
    }

    public void ConfigureAutosave(bool enabled, int intervalHours, bool saveOnExit)
    {
        if (_readOnlyDemoMode)
        {
            _autosaveEnabled = false;
            _autosaveIntervalTicks = 0;
            _autosaveOnExit = false;
            return;
        }

        int clampedHours = Math.Clamp(intervalHours, 1, 48);
        int minsPerTick = Math.Max(1, _orchestrator.SimulatedMinutesPerTick);
        _autosaveEnabled = enabled;
        _autosaveIntervalHours = clampedHours;
        _autosaveIntervalTicks = enabled ? Math.Max(1, (clampedHours * 60) / minsPerTick) : 0;
        _autosaveOnExit = saveOnExit;
    }

    public bool SaveNow(string? overrideSlotId = null)
    {
        if (_readOnlyDemoMode || _saveRepository is null)
        {
            return false;
        }

        if (Volatile.Read(ref _disposed) != 0)
        {
            return SaveNowCore(overrideSlotId);
        }

        _stepLock.Wait();
        try
        {
            return SaveNowCore(overrideSlotId);
        }
        finally
        {
            _stepLock.Release();
        }
    }

    private bool SaveNowCore(string? overrideSlotId = null)
    {
        if (_readOnlyDemoMode || _saveRepository is null)
        {
            return false;
        }

        string slotId = SaveSlotRepository.NormalizeSlotId(overrideSlotId ?? _activeSaveSlotId ?? "slot-1");
        var doc = BuildSaveDocumentCore(slotId);
        _saveRepository.SaveSlot(slotId, doc);
        Interlocked.Exchange(ref _lastAutosaveTick, doc.CurrentTick);
        SessionSaved?.Invoke(slotId);
        return true;
    }

    public CommandValidationResult SubmitCommand(CommandEnvelope command)
    {
        var validation = CommandRouter.CommandRouter.Validate(command);
        if (!validation.IsValid)
        {
            _actionButtons.RecordImmediateRejection(command, validation.RejectionReason);
            return validation;
        }

        if (command.CommandType == CommandType.ADD_OPERATIONAL_LOG_NOTE)
        {
            if (!command.Payload.TryGetValue("note", out string? noteText) || string.IsNullOrWhiteSpace(noteText))
            {
                return new CommandValidationResult(false, "Log note text cannot be empty.");
            }

            lock (_bufferLock)
            {
                AppendOperationalLogLocked(
                    tick: _currentSnapshot.Tick,
                    dayNumber: _currentSnapshot.WeatherSite.DayNumber,
                    minuteOfDay: _currentSnapshot.WeatherSite.MinuteOfDay,
                    category: OperationalLogCategory.OPERATOR_NOTE,
                    actor: "Operator Note",
                    targetEntityId: string.IsNullOrWhiteSpace(command.TargetEntityId) ? "PLANT-WIDE" : command.TargetEntityId,
                    summary: noteText.Trim());

                _currentSnapshot = _currentSnapshot with
                {
                    OperationalLog = _operationalLog.ToList()
                };
            }

            SnapshotUpdated?.Invoke(_currentSnapshot);
            return new CommandValidationResult(true);
        }

        if (command.CommandType == CommandType.ACKNOWLEDGE_ALARM)
        {
            lock (_bufferLock)
            {
                long ackTick = _currentSnapshot.Tick;
                string opLogSummary;
                if (command.Payload.TryGetValue("eventId", out string? eventId) && !string.IsNullOrWhiteSpace(eventId))
                {
                    var match = _activeAlarms.FirstOrDefault(a => a.EventId == eventId);
                    if (match is not null)
                    {
                        _activeAlarms.Remove(match);
                        _acknowledgedAlarms.Insert(0, new AcknowledgedAlarmRecord(match, ackTick));
                    }
                    opLogSummary = $"Acknowledged SCADA alarm ({eventId}).";
                }
                else if (command.Payload.TryGetValue("eventIds", out string? rawEventIds) && !string.IsNullOrWhiteSpace(rawEventIds))
                {
                    var targetIds = rawEventIds
                        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .ToHashSet(StringComparer.Ordinal);
                    int ackedCount = 0;
                    for (int i = _activeAlarms.Count - 1; i >= 0; i--)
                    {
                        if (targetIds.Contains(_activeAlarms[i].EventId))
                        {
                            _acknowledgedAlarms.Insert(0, new AcknowledgedAlarmRecord(_activeAlarms[i], ackTick));
                            _activeAlarms.RemoveAt(i);
                            ackedCount++;
                        }
                    }
                    opLogSummary = $"Acknowledged {ackedCount} visible SCADA alarm(s).";
                }
                else if (_activeAlarms.Count > 0)
                {
                    // Move all active alarms to acknowledged history preserving newest-first order.
                    for (int i = _activeAlarms.Count - 1; i >= 0; i--)
                    {
                        _acknowledgedAlarms.Insert(0, new AcknowledgedAlarmRecord(_activeAlarms[i], ackTick));
                    }

                    _activeAlarms.Clear();
                    opLogSummary = "Acknowledged all active SCADA alarms.";
                }
                else
                {
                    opLogSummary = "Acknowledged all active SCADA alarms.";
                }

                if (_acknowledgedAlarms.Count > MaxRetainedAcknowledgedAlarms)
                {
                    _acknowledgedAlarms.RemoveRange(MaxRetainedAcknowledgedAlarms, _acknowledgedAlarms.Count - MaxRetainedAcknowledgedAlarms);
                }

                AppendOperationalLogLocked(
                    tick: _currentSnapshot.Tick,
                    dayNumber: _currentSnapshot.WeatherSite.DayNumber,
                    minuteOfDay: _currentSnapshot.WeatherSite.MinuteOfDay,
                    category: OperationalLogCategory.COMMAND,
                    actor: "Operator",
                    targetEntityId: "SCADA-ALARMS",
                    summary: opLogSummary);

                _currentSnapshot = _currentSnapshot with
                {
                    ActiveAlarms = _activeAlarms.ToList(),
                    AcknowledgedAlarms = _acknowledgedAlarms.ToList(),
                    OperationalLog = _operationalLog.ToList(),
                    PlantKpis = _currentSnapshot.PlantKpis with
                    {
                        ActiveAlarmCount = _activeAlarms.Count,
                        CriticalAlarmCount = _activeAlarms.Count(a => a.Severity is AlarmSeverity.CRITICAL or AlarmSeverity.EMERGENCY)
                    }
                };
            }

            SnapshotUpdated?.Invoke(_currentSnapshot);
            return new CommandValidationResult(true);
        }

        if (command.CommandType == CommandType.REACTIVATE_ALARM)
        {
            if (!command.Payload.TryGetValue("eventId", out string? eventId) || string.IsNullOrWhiteSpace(eventId))
            {
                return new CommandValidationResult(false, "eventId is required to reactivate an acknowledged alarm.");
            }

            lock (_bufferLock)
            {
                var match = _acknowledgedAlarms.FirstOrDefault(a => a.Alarm.EventId == eventId);
                if (match is not null)
                {
                    _acknowledgedAlarms.Remove(match);
                    if (_activeAlarms.All(a => a.EventId != match.Alarm.EventId))
                    {
                        _activeAlarms.Insert(0, match.Alarm);
                    }

                    if (_activeAlarms.Count > MaxRetainedAlarms)
                    {
                        _activeAlarms.RemoveRange(MaxRetainedAlarms, _activeAlarms.Count - MaxRetainedAlarms);
                    }

                    AppendOperationalLogLocked(
                        tick: _currentSnapshot.Tick,
                        dayNumber: _currentSnapshot.WeatherSite.DayNumber,
                        minuteOfDay: _currentSnapshot.WeatherSite.MinuteOfDay,
                        category: OperationalLogCategory.COMMAND,
                        actor: "Operator",
                        targetEntityId: string.IsNullOrWhiteSpace(match.Alarm.TargetEntityId) ? "PLANT-WIDE" : match.Alarm.TargetEntityId,
                        summary: $"Restored acknowledged alarm [{match.Alarm.AlarmCode ?? "EVT"}] back to Active SCADA Alarms.");

                    _currentSnapshot = _currentSnapshot with
                    {
                        ActiveAlarms = _activeAlarms.ToList(),
                        AcknowledgedAlarms = _acknowledgedAlarms.ToList(),
                        OperationalLog = _operationalLog.ToList(),
                        PlantKpis = _currentSnapshot.PlantKpis with
                        {
                            ActiveAlarmCount = _activeAlarms.Count,
                            CriticalAlarmCount = _activeAlarms.Count(a => a.Severity is AlarmSeverity.CRITICAL or AlarmSeverity.EMERGENCY)
                        }
                    };
                }
            }

            SnapshotUpdated?.Invoke(_currentSnapshot);
            return new CommandValidationResult(true);
        }

        // Record every operator/automation command in the Operational Log immediately when dispatched!
        // For PLANT_EMERGENCY_STOP and EMERGENCY_STOP_TURBINE, also raise the canonical EMERG-400 / EMERG-401
        // alarm immediately at t = 0 ms so SCADA Alarms and audible alert cues fire simultaneously (even while paused),
        // and deduplicate the engine's matching event on the next tick.
        EventEnvelope? immediateEmergencyAlarm = null;
        bool slowedTo1xImmediate = false;
        lock (_bufferLock)
        {
            var (cat, summary) = DescribeDispatchedCommand(command);
            AppendOperationalLogLocked(
                tick: _currentSnapshot.Tick,
                dayNumber: _currentSnapshot.WeatherSite.DayNumber,
                minuteOfDay: _currentSnapshot.WeatherSite.MinuteOfDay,
                category: cat,
                actor: command.Issuer == CommandIssuer.PLAYER_OPERATOR ? "Operator" : command.Issuer.ToString(),
                targetEntityId: string.IsNullOrWhiteSpace(command.TargetEntityId) ? "PLANT-WIDE" : command.TargetEntityId,
                summary: summary);

            if (command.CommandType == CommandType.PLANT_EMERGENCY_STOP
                && !_currentSnapshot.PlantBessGrid.PlantEmergencyActive
                && !_pendingImmediatePlantEmergencyAlarm)
            {
                immediateEmergencyAlarm = new EventEnvelope(
                    EventId: $"plant-emerg-init-t{_currentSnapshot.Tick}",
                    Tick: _currentSnapshot.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: "PLANT_EMERGENCY_SHUTDOWN_INITIATED",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "EMERG-400",
                    Summary: "GENERAL ALARM: ALL CREWS EVACUATE TO SAFETY ZONES. IMMEDIATE PLANT ISOLATION AND SHUTDOWN.",
                    Metadata: OtMetadata.ForController(PlantControllerIds.SubIedPoi));
                _activeAlarms.Insert(0, immediateEmergencyAlarm);
                if (_activeAlarms.Count > MaxRetainedAlarms)
                {
                    _activeAlarms.RemoveRange(MaxRetainedAlarms, _activeAlarms.Count - MaxRetainedAlarms);
                }
                _sensorAlertHistory.RecordEvent(
                    immediateEmergencyAlarm,
                    _currentSnapshot.WeatherSite.DayNumber,
                    _currentSnapshot.WeatherSite.MinuteOfDay);
                _pendingImmediatePlantEmergencyAlarm = true;
                _pendingImmediatePlantEmergencyEventId = immediateEmergencyAlarm.EventId;

                if (!_disableAutoSlowdownOnAlert && !_isPaused && _speedMultiplier > 1)
                {
                    _speedMultiplier = 1;
                    slowedTo1xImmediate = true;
                }
            }
            else if (command.CommandType == CommandType.EMERGENCY_STOP_TURBINE
                && !string.IsNullOrWhiteSpace(command.TargetEntityId))
            {
                var targetUnit = _currentSnapshot.TurbineFleet.Turbines.FirstOrDefault(t =>
                    string.Equals(t.TurbineId, command.TargetEntityId, StringComparison.OrdinalIgnoreCase));
                bool stationAuxBlocked = _currentSnapshot.PlantBessGrid.AuxBusSource == AuxBusSource.DE_ENERGIZED
                    && command.Issuer != CommandIssuer.DEBUG_TOOLS;
                if (targetUnit is not null
                    && !stationAuxBlocked
                    && !targetUnit.LotoLocked
                    && !targetUnit.EmergencyStopLockout
                    && !targetUnit.CatastrophicFailure
                    && !targetUnit.NacelleFireActive
                    && !_pendingImmediateUnitEmergencyAlarms.Contains(targetUnit.TurbineId))
                {
                    immediateEmergencyAlarm = new EventEnvelope(
                        EventId: $"emerg-401-init-{targetUnit.TurbineId}-t{_currentSnapshot.Tick}",
                        Tick: _currentSnapshot.Tick,
                        SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                        TargetEntityId: targetUnit.TurbineId,
                        EventType: "TURBINE_EMERGENCY_STOP_LOCKOUT",
                        Severity: AlarmSeverity.CRITICAL,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "EMERG-401",
                        Summary: "Unit Emergency Stop safety lockout active. Complete mandatory safety inspection, brake/drivetrain repair, and SYS ARM before returning unit to service.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["commandSource"] = "UNIT EMERGENCY",
                            ["sensorSource"] = $"Safety Interlock & E-Stop Panel ({targetUnit.TurbineId})"
                        });
                    _activeAlarms.Insert(0, immediateEmergencyAlarm);
                    if (_activeAlarms.Count > MaxRetainedAlarms)
                    {
                        _activeAlarms.RemoveRange(MaxRetainedAlarms, _activeAlarms.Count - MaxRetainedAlarms);
                    }
                    _sensorAlertHistory.RecordEvent(
                        immediateEmergencyAlarm,
                        _currentSnapshot.WeatherSite.DayNumber,
                        _currentSnapshot.WeatherSite.MinuteOfDay);
                    _pendingImmediateUnitEmergencyAlarms.Add(targetUnit.TurbineId);
                    _pendingImmediateUnitEmergencyEventIds[targetUnit.TurbineId] = immediateEmergencyAlarm.EventId;

                    if (!_disableAutoSlowdownOnAlert && !_isPaused && _speedMultiplier > 1)
                    {
                        _speedMultiplier = 1;
                        slowedTo1xImmediate = true;
                    }
                }
            }
            else if (command.CommandType == CommandType.POST_OPEN_POSITION)
            {
                var snap = _currentSnapshot;
                var work = snap.WorkEmergency;
                var plant = snap.PlantBessGrid;
                var roster = work.CrewRoster ?? Array.Empty<CrewUnitState>();
                var postings = work.SafeOpenPositionPostings;
                int maxHireable = work.MaxHireablePlantCrews;
                int activePlantCrews = roster.Count(static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE && !c.IsRemoteMutualAid);
                int occupied = activePlantCrews + postings.Count + _pendingImmediateOpenPositionUnitCodes.Count;

                command.Payload.TryGetValue("targetTier", out string? rawTier);
                var targetTier = CrewExperiencePolicy.TryParseTier(rawTier, out var parsedTier)
                    ? parsedTier
                    : CrewExperienceTier.WIND_TECH_2;
                var economy = ResolveMapEconomyProfile();
                double escrowedUsd = CrewExperiencePolicy.ComputeScaledOnboardingUsd(targetTier, economy.CrewHiringCostMultiplier);
                double hourlyPayrollUsd = CrewExperiencePolicy.ComputeScaledHourlyPayrollUsd(targetTier, economy.CrewPayrollMultiplier);

                if (maxHireable > 0 && occupied < maxHireable && plant.CashBalanceUsd >= escrowedUsd)
                {
                    string unitCode = CrewExperiencePolicy.PredictNextPlantUnitCode(roster, postings, _pendingImmediateOpenPositionUnitCodes);
                    string tierTitle = CrewExperiencePolicy.GetDisplayTitle(targetTier);
                    bool hasTrainingBay = plant.HasPlantUpgrade(CrewExperiencePolicy.TrainingCenterUpgradeId);
                    var (minD, maxD) = CrewExperiencePolicy.GetLeadTimeDayBounds(targetTier);
                    double leadScale = hasTrainingBay ? CrewExperiencePolicy.TrainingCenterLeadTimeMultiplier : 1.0;
                    string leadText = hasTrainingBay
                        ? $"{Math.Max(1.0, minD * leadScale):F1}-{Math.Max(Math.Max(1.0, minD * leadScale), maxD * leadScale):F1}"
                        : $"{minD}-{maxD}";

                    immediateEmergencyAlarm = new EventEnvelope(
                        EventId: $"crew-posted-init-{unitCode}-t{snap.Tick}",
                        Tick: snap.Tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: unitCode,
                        EventType: "CREW_POSITION_POSTED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "CREW-107",
                        Summary: $"OPS: Open position posted for {tierTitle} ({unitCode}). Escrow: ${escrowedUsd:N0}. Estimated arrival: {leadText} days. Payroll on arrival: ${hourlyPayrollUsd:F0}/hr.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "Site Operations HR & Shift Desk",
                            ["unitCode"] = unitCode,
                            ["targetTier"] = targetTier.ToString(),
                            ["costUsd"] = escrowedUsd.ToString(System.Globalization.CultureInfo.InvariantCulture)
                        });
                    _activeAlarms.Insert(0, immediateEmergencyAlarm);
                    if (_activeAlarms.Count > MaxRetainedAlarms)
                    {
                        _activeAlarms.RemoveRange(MaxRetainedAlarms, _activeAlarms.Count - MaxRetainedAlarms);
                    }
                    _sensorAlertHistory.RecordEvent(
                        immediateEmergencyAlarm,
                        snap.WeatherSite.DayNumber,
                        snap.WeatherSite.MinuteOfDay);
                    _pendingImmediateOpenPositionUnitCodes.Add(unitCode);
                    _pendingImmediateOpenPositionEventIds[unitCode] = immediateEmergencyAlarm.EventId;
                }
            }

            _currentSnapshot = immediateEmergencyAlarm is not null
                ? _currentSnapshot with
                {
                    ActiveAlarms = _activeAlarms.ToList(),
                    OperationalLog = _operationalLog.ToList(),
                    PlantKpis = _currentSnapshot.PlantKpis with
                    {
                        ActiveAlarmCount = _activeAlarms.Count,
                        CriticalAlarmCount = _activeAlarms.Count(a => a.Severity is AlarmSeverity.CRITICAL or AlarmSeverity.EMERGENCY)
                    }
                }
                : _currentSnapshot with
                {
                    OperationalLog = _operationalLog.ToList()
                };
        }

        var effectiveCommand = _orchestrator.EnqueueCommandForNextTick(command);
        if (_currentSnapshot.Tick <= effectiveCommand.IssuedAtTick)
        {
            _actionButtons.RecordSubmission(effectiveCommand, _isPaused);
        }
        if (slowedTo1xImmediate && immediateEmergencyAlarm is not null)
        {
            PlaybackStateChanged?.Invoke();
            SpeedAutoResetTo1x?.Invoke(immediateEmergencyAlarm);
        }
        SnapshotUpdated?.Invoke(_currentSnapshot);
        return new CommandValidationResult(true);
    }

    public void SetSpeedMultiplier(int multiplier)
    {
        int prevSpeed = _speedMultiplier;
        bool prevPaused = _isPaused;
        _speedMultiplier = multiplier switch
        {
            <= 0 => 0,
            1 or 10 or 50 or 100 => multiplier,
            _ => Math.Clamp(multiplier, 1, 100)
        };

        if (_speedMultiplier == 0)
        {
            _isPaused = true;
            if (!prevPaused)
            {
                Interlocked.Increment(ref _pauseEpoch);
            }
        }
        else if (_isPaused)
        {
            _isPaused = false;
        }

        _actionButtons.SetPaused(_isPaused);
        if (_speedMultiplier != prevSpeed || _isPaused != prevPaused)
        {
            SignalPacingChange();
            PlaybackStateChanged?.Invoke();
        }
    }

    public void SetPaused(bool paused)
    {
        bool changed = _isPaused != paused;
        _isPaused = paused;
        if (paused && changed)
        {
            Interlocked.Increment(ref _pauseEpoch);
        }
        _actionButtons.SetPaused(paused);
        if (changed)
        {
            SignalPacingChange();
            PlaybackStateChanged?.Invoke();
        }
    }

    private void SignalPacingChange()
    {
        if (_pacingSignal.CurrentCount == 0 && Volatile.Read(ref _disposed) == 0)
        {
            try
            {
                _pacingSignal.Release();
            }
            catch (SemaphoreFullException)
            {
                // Already signaled; another thread woke the pacing loop concurrently.
            }
            catch (ObjectDisposedException)
            {
                // Session is shutting down.
            }
        }
    }

    public void Start()
    {
        if (_backgroundLoopTask is not null)
        {
            return;
        }

        _backgroundLoopTask = Task.Run(() => RunLoopAsync(_loopCts.Token));
    }

    public async Task<ScadaSnapshot> StepOnceAsync(CancellationToken cancellationToken = default) =>
        (await StepOnceCoreAsync(requireRunEpoch: null, cancellationToken).ConfigureAwait(false))!;

    private async Task<ScadaSnapshot?> StepOnceCoreAsync(long? requireRunEpoch, CancellationToken cancellationToken)
    {
        await _stepLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (requireRunEpoch.HasValue
                && (_isPaused || _speedMultiplier <= 0 || Volatile.Read(ref _pauseEpoch) != requireRunEpoch.Value))
            {
                return null;
            }

            var report = await _orchestrator.StepTickAsync(cancellationToken).ConfigureAwait(false);
            _financialLedger.RecordTick(
                report.WorldState.WeatherSite.DayNumber,
                _orchestrator.SimulatedMinutesPerTick,
                report.WorldState.PlantBessGrid,
                report.EmittedEvents);
            _crewAnalytics.RecordTick(
                report.WorldState.WeatherSite.DayNumber,
                report.WorldState.WeatherSite.MinuteOfDay,
                _orchestrator.SimulatedMinutesPerTick,
                report.WorldState.WorkEmergency,
                report.EmittedEvents);
            double ledgerCashBalance = _financialLedger.CurrentCashBalanceUsd;

            IReadOnlyList<HistorianSample> historianCopy;
            IReadOnlyList<EventEnvelope> alarmsCopy;
            IReadOnlyList<AcknowledgedAlarmRecord> ackCopy;
            IReadOnlyList<OperationalLogEntry> opLogCopy;
            EventEnvelope? autoSlowTrigger = null;
            bool customInspectionsReset = false;

            lock (_bufferLock)
            {
                RecordHistorianSampleLocked(report.WorldState, ledgerCashBalance);

                foreach (var ev in report.EmittedEvents)
                {
                    if (ev.SourceEngine == EngineId.CHAOS_ENGINE)
                    {
                        continue; // Enforce strict Chaos Visibility Firewall.
                    }

                    if (ActionButtonCatalog.TryParseReceiptEvent(ev, out var receipt)
                        && receipt is not null
                        && receipt.ProgressState == ActuatorProgressState.REJECTED)
                    {
                        RollbackRejectedOptimisticAlarmLocked(receipt);
                    }

                    if (ev.Visibility == EventVisibility.PLAYER_SCADA)
                    {
                        if (_pendingImmediatePlantEmergencyAlarm
                            && string.Equals(ev.EventType, "PLANT_EMERGENCY_SHUTDOWN_INITIATED", StringComparison.Ordinal)
                            && string.Equals(ev.AlarmCode, "EMERG-400", StringComparison.OrdinalIgnoreCase))
                        {
                            _pendingImmediatePlantEmergencyAlarm = false;
                            _pendingImmediatePlantEmergencyEventId = null;
                            continue; // Already raised instantaneously at t = 0 ms when operator confirmed PLANT EMERGENCY.
                        }
                        if (!string.IsNullOrWhiteSpace(ev.TargetEntityId)
                            && string.Equals(ev.EventType, "TURBINE_EMERGENCY_STOP_LOCKOUT", StringComparison.Ordinal)
                            && string.Equals(ev.AlarmCode, "EMERG-401", StringComparison.OrdinalIgnoreCase)
                            && _pendingImmediateUnitEmergencyAlarms.Remove(ev.TargetEntityId))
                        {
                            _pendingImmediateUnitEmergencyEventIds.Remove(ev.TargetEntityId);
                            continue; // Already raised instantaneously at t = 0 ms when operator confirmed UNIT EMERGENCY.
                        }
                        if (!string.IsNullOrWhiteSpace(ev.TargetEntityId)
                            && string.Equals(ev.EventType, "CREW_POSITION_POSTED", StringComparison.Ordinal)
                            && string.Equals(ev.AlarmCode, "CREW-107", StringComparison.OrdinalIgnoreCase)
                            && _pendingImmediateOpenPositionUnitCodes.Remove(ev.TargetEntityId))
                        {
                            _pendingImmediateOpenPositionEventIds.Remove(ev.TargetEntityId);
                            int existingIdx = _activeAlarms.FindIndex(a =>
                                string.Equals(a.AlarmCode, "CREW-107", StringComparison.OrdinalIgnoreCase)
                                && string.Equals(a.TargetEntityId, ev.TargetEntityId, StringComparison.OrdinalIgnoreCase));
                            if (existingIdx >= 0)
                            {
                                _activeAlarms[existingIdx] = _activeAlarms[existingIdx] with
                                {
                                    Summary = ev.Summary,
                                    Metadata = ev.Metadata
                                };
                            }
                            continue; // Already raised instantaneously at t = 0 ms; updated in place with exact rolled arrival days.
                        }
                        if (!string.IsNullOrWhiteSpace(ev.TargetEntityId)
                            && string.Equals(ev.EventType, "EMERGENCY_STOP_NACELLE_FIRE", StringComparison.Ordinal))
                        {
                            _pendingImmediateUnitEmergencyAlarms.Remove(ev.TargetEntityId);
                            _pendingImmediateUnitEmergencyEventIds.Remove(ev.TargetEntityId);
                        }
                        if (!IsOemSensorEventSilencedLocked(ev))
                        {
                            _activeAlarms.Insert(0, ev);
                            _sensorAlertHistory.RecordEvent(
                                ev,
                                report.WorldState.WeatherSite.DayNumber,
                                report.WorldState.WeatherSite.MinuteOfDay);
                            if (ev.Severity >= AlarmSeverity.WARNING && autoSlowTrigger is null)
                            {
                                autoSlowTrigger = ev;
                            }
                        }
                    }

                    if (ShouldRecordEventInOperationalLog(ev))
                    {
                        AppendOperationalLogLocked(
                            tick: ev.Tick,
                            dayNumber: report.WorldState.WeatherSite.DayNumber,
                            minuteOfDay: report.WorldState.WeatherSite.MinuteOfDay,
                            category: ev.EventType.StartsWith("WORK_ORDER", StringComparison.Ordinal) || ev.EventType.StartsWith("ROUTINE_", StringComparison.Ordinal)
                                ? OperationalLogCategory.WORK_ORDER
                                : (ev.Severity == AlarmSeverity.EMERGENCY ? OperationalLogCategory.EMERGENCY : OperationalLogCategory.SYSTEM_MILESTONE),
                            actor: ev.SourceEngine == EngineId.WORK_FLEET_EMERGENCY ? "Field Crew" : "SCADA System",
                            targetEntityId: string.IsNullOrWhiteSpace(ev.TargetEntityId) ? "PLANT-WIDE" : ev.TargetEntityId,
                            summary: ev.Summary);
                    }
                }

                customInspectionsReset = TryAutoResetCustomInspectionTrackersLocked(
                    report.EmittedEvents,
                    report.WorldState.WorkEmergency.WorkOrders,
                    report.WorldState.WeatherSite.DayNumber);

                if (_activeAlarms.Count > MaxRetainedAlarms)
                {
                    _activeAlarms.RemoveRange(MaxRetainedAlarms, _activeAlarms.Count - MaxRetainedAlarms);
                }

                historianCopy = _historian.ToList();
                alarmsCopy = _activeAlarms.ToList();
                ackCopy = _acknowledgedAlarms.ToList();
                opLogCopy = _operationalLog.ToList();
            }

            // Safety auto-slowdown: any player-visible SCADA alert at WARNING or above automatically returns speed to 1X
            // (suppressed only in developer --stress-test sessions so sustained high-speed benchmarks hold requested speed).
            bool slowedTo1x = false;
            if (!_disableAutoSlowdownOnAlert && autoSlowTrigger is not null && !_isPaused && _speedMultiplier > 1)
            {
                _speedMultiplier = 1;
                slowedTo1x = true;
            }

            ScadaSnapshot projected;
            using (WindParkPerfEventSource.Log.BeginScope(WindParkPerfMetric.SnapshotProjectMs))
            {
                projected = ScadaSnapshotProjector.Project(
                    report.WorldState,
                    alarmsCopy,
                    report.SupervisionRecords,
                    historianCopy,
                    ackCopy,
                    opLogCopy,
                    report.EmittedEvents);
            }

            // Evaluate operator-configured custom SCADA sensor alarms (USR-1, USR-2, ...).
            var customAlarmEvents = _userAlarms.Evaluate(projected);
            if (customAlarmEvents.Count > 0)
            {
                lock (_bufferLock)
                {
                    foreach (var customEv in customAlarmEvents)
                    {
                        _activeAlarms.Insert(0, customEv);
                        _sensorAlertHistory.RecordEvent(
                            customEv,
                            report.WorldState.WeatherSite.DayNumber,
                            report.WorldState.WeatherSite.MinuteOfDay);
                        AppendOperationalLogLocked(
                            tick: customEv.Tick,
                            dayNumber: report.WorldState.WeatherSite.DayNumber,
                            minuteOfDay: report.WorldState.WeatherSite.MinuteOfDay,
                            category: OperationalLogCategory.SYSTEM_MILESTONE,
                            actor: customEv.AlarmCode ?? "USR-ALARM",
                            targetEntityId: string.IsNullOrWhiteSpace(customEv.TargetEntityId) ? "PLANT-WIDE" : customEv.TargetEntityId,
                            summary: customEv.Summary);

                        if (customEv.Severity >= AlarmSeverity.WARNING && autoSlowTrigger is null)
                        {
                            autoSlowTrigger = customEv;
                        }
                    }

                    if (_activeAlarms.Count > MaxRetainedAlarms)
                    {
                        _activeAlarms.RemoveRange(MaxRetainedAlarms, _activeAlarms.Count - MaxRetainedAlarms);
                    }

                    alarmsCopy = _activeAlarms.ToList();
                    opLogCopy = _operationalLog.ToList();
                }

                if (!_disableAutoSlowdownOnAlert && autoSlowTrigger is not null && !slowedTo1x && !_isPaused && _speedMultiplier > 1)
                {
                    _speedMultiplier = 1;
                    slowedTo1x = true;
                }

                projected = projected with
                {
                    ActiveAlarms = alarmsCopy,
                    OperationalLog = opLogCopy,
                    PlantKpis = projected.PlantKpis with
                    {
                        ActiveAlarmCount = alarmsCopy.Count,
                        CriticalAlarmCount = alarmsCopy.Count(a => a.Severity is AlarmSeverity.CRITICAL or AlarmSeverity.EMERGENCY)
                    }
                };
                UserAlarmRulesChanged?.Invoke();
            }

            projected = BindLedgerCashBalance(projected);
            lock (_bufferLock)
            {
                var latestAlarms = _activeAlarms.ToList();
                var latestAck = _acknowledgedAlarms.ToList();
                var latestOpLog = _operationalLog.ToList();
                projected = projected with
                {
                    ActiveAlarms = latestAlarms,
                    AcknowledgedAlarms = latestAck,
                    OperationalLog = latestOpLog,
                    PlantKpis = projected.PlantKpis with
                    {
                        ActiveAlarmCount = latestAlarms.Count,
                        CriticalAlarmCount = latestAlarms.Count(static a => a.Severity is AlarmSeverity.CRITICAL or AlarmSeverity.EMERGENCY)
                    }
                };
                _currentSnapshot = projected;
            }
            _actionButtons.ReconcileSnapshot(projected);
            _sensorHistory.RecordSnapshot(projected);
            if (_saveRepository is not null
                && _activeSaveSlotId is not null
                && _autosaveEnabled
                && _autosaveIntervalTicks > 0
                && (projected.Tick - Interlocked.Read(ref _lastAutosaveTick)) >= _autosaveIntervalTicks)
            {
                try
                {
                    SaveNowCore(_activeSaveSlotId);
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Default.LogWarning("AUTOSAVE", $"Periodic autosave to '{_activeSaveSlotId}' failed: {ex.Message}");
                }
            }
            if (customInspectionsReset)
            {
                CustomInspectionTrackersChanged?.Invoke();
            }
            if (slowedTo1x && autoSlowTrigger is not null)
            {
                SpeedAutoResetTo1x?.Invoke(autoSlowTrigger);
            }
            SnapshotUpdated?.Invoke(projected);
            return projected;
        }
        finally
        {
            _stepLock.Release();
        }
    }

    /// <summary>
    /// Strictly -debug-ui-only deterministic fast-forward jump (+1h = 60, +1d = 1440, +7d = 10080 ticks).
    /// Returns CurrentSnapshot unchanged when DebugUiEnabled is false.
    /// </summary>
    public async Task<ScadaSnapshot> DebugJumpTicksAsync(int tickCount, CancellationToken cancellationToken = default)
    {
        if (!DebugUiEnabled || tickCount <= 0)
        {
            return _currentSnapshot;
        }

        int clamped = Math.Clamp(tickCount, 1, 20_160);
        await _stepLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ScadaSnapshot projected = _currentSnapshot;
            bool anyCustomInspectionsReset = false;
            for (int step = 0; step < clamped; step++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var report = await _orchestrator.StepTickAsync(cancellationToken).ConfigureAwait(false);
                IReadOnlyList<HistorianSample> historianCopy;
                IReadOnlyList<EventEnvelope> alarmsCopy;
                IReadOnlyList<AcknowledgedAlarmRecord> ackCopy;
                IReadOnlyList<OperationalLogEntry> opLogCopy;

                _financialLedger.RecordTick(
                    report.WorldState.WeatherSite.DayNumber,
                    _orchestrator.SimulatedMinutesPerTick,
                    report.WorldState.PlantBessGrid,
                    report.EmittedEvents);
                _crewAnalytics.RecordTick(
                    report.WorldState.WeatherSite.DayNumber,
                    report.WorldState.WeatherSite.MinuteOfDay,
                    _orchestrator.SimulatedMinutesPerTick,
                    report.WorldState.WorkEmergency,
                    report.EmittedEvents);
                double ledgerCashBalance = _financialLedger.CurrentCashBalanceUsd;

                lock (_bufferLock)
                {
                    RecordHistorianSampleLocked(report.WorldState, ledgerCashBalance);

                    foreach (var ev in report.EmittedEvents)
                    {
                        if (ev.SourceEngine == EngineId.CHAOS_ENGINE)
                        {
                            continue;
                        }

                        if (ActionButtonCatalog.TryParseReceiptEvent(ev, out var receipt)
                            && receipt is not null
                            && receipt.ProgressState == ActuatorProgressState.REJECTED)
                        {
                            RollbackRejectedOptimisticAlarmLocked(receipt);
                        }

                        if (ev.Visibility == EventVisibility.PLAYER_SCADA)
                        {
                            if (_pendingImmediatePlantEmergencyAlarm
                                && string.Equals(ev.EventType, "PLANT_EMERGENCY_SHUTDOWN_INITIATED", StringComparison.Ordinal)
                                && string.Equals(ev.AlarmCode, "EMERG-400", StringComparison.OrdinalIgnoreCase))
                            {
                                _pendingImmediatePlantEmergencyAlarm = false;
                                continue; // Already raised instantaneously at t = 0 ms when operator confirmed PLANT EMERGENCY.
                            }
                            if (!string.IsNullOrWhiteSpace(ev.TargetEntityId)
                                && string.Equals(ev.EventType, "TURBINE_EMERGENCY_STOP_LOCKOUT", StringComparison.Ordinal)
                                && string.Equals(ev.AlarmCode, "EMERG-401", StringComparison.OrdinalIgnoreCase)
                                && _pendingImmediateUnitEmergencyAlarms.Remove(ev.TargetEntityId))
                            {
                                continue; // Already raised instantaneously at t = 0 ms when operator confirmed UNIT EMERGENCY.
                            }
                            if (!string.IsNullOrWhiteSpace(ev.TargetEntityId)
                                && string.Equals(ev.EventType, "CREW_POSITION_POSTED", StringComparison.Ordinal)
                                && string.Equals(ev.AlarmCode, "CREW-107", StringComparison.OrdinalIgnoreCase)
                                && _pendingImmediateOpenPositionUnitCodes.Remove(ev.TargetEntityId))
                            {
                                int existingIdx = _activeAlarms.FindIndex(a =>
                                    string.Equals(a.AlarmCode, "CREW-107", StringComparison.OrdinalIgnoreCase)
                                    && string.Equals(a.TargetEntityId, ev.TargetEntityId, StringComparison.OrdinalIgnoreCase));
                                if (existingIdx >= 0)
                                {
                                    _activeAlarms[existingIdx] = _activeAlarms[existingIdx] with
                                    {
                                        Summary = ev.Summary,
                                        Metadata = ev.Metadata
                                    };
                                }
                                continue; // Already raised instantaneously at t = 0 ms; updated in place with exact rolled arrival days.
                            }
                            if (!string.IsNullOrWhiteSpace(ev.TargetEntityId)
                                && string.Equals(ev.EventType, "EMERGENCY_STOP_NACELLE_FIRE", StringComparison.Ordinal))
                            {
                                _pendingImmediateUnitEmergencyAlarms.Remove(ev.TargetEntityId);
                            }
                            if (!IsOemSensorEventSilencedLocked(ev))
                            {
                                _activeAlarms.Insert(0, ev);
                                _sensorAlertHistory.RecordEvent(
                                    ev,
                                    report.WorldState.WeatherSite.DayNumber,
                                    report.WorldState.WeatherSite.MinuteOfDay);
                            }
                        }

                        if (ShouldRecordEventInOperationalLog(ev))
                        {
                            AppendOperationalLogLocked(
                                tick: ev.Tick,
                                dayNumber: report.WorldState.WeatherSite.DayNumber,
                                minuteOfDay: report.WorldState.WeatherSite.MinuteOfDay,
                                category: ev.EventType.StartsWith("WORK_ORDER", StringComparison.Ordinal) || ev.EventType.StartsWith("ROUTINE_", StringComparison.Ordinal)
                                    ? OperationalLogCategory.WORK_ORDER
                                    : (ev.Severity == AlarmSeverity.EMERGENCY ? OperationalLogCategory.EMERGENCY : OperationalLogCategory.SYSTEM_MILESTONE),
                                actor: ev.SourceEngine == EngineId.WORK_FLEET_EMERGENCY ? "Field Crew" : "SCADA System",
                                targetEntityId: string.IsNullOrWhiteSpace(ev.TargetEntityId) ? "PLANT-WIDE" : ev.TargetEntityId,
                                summary: ev.Summary);
                        }
                    }

                    if (TryAutoResetCustomInspectionTrackersLocked(
                            report.EmittedEvents,
                            report.WorldState.WorkEmergency.WorkOrders,
                            report.WorldState.WeatherSite.DayNumber))
                    {
                        anyCustomInspectionsReset = true;
                    }

                    if (_activeAlarms.Count > MaxRetainedAlarms)
                    {
                        _activeAlarms.RemoveRange(MaxRetainedAlarms, _activeAlarms.Count - MaxRetainedAlarms);
                    }

                    historianCopy = _historian.ToList();
                    alarmsCopy = _activeAlarms.ToList();
                    ackCopy = _acknowledgedAlarms.ToList();
                    opLogCopy = _operationalLog.ToList();
                }

                // Project full snapshot on final tick and every 60 ticks so compact sensor history keeps sampling cleanly.
                if (step == clamped - 1 || (step % 60) == 59)
                {
                    projected = BindLedgerCashBalance(ScadaSnapshotProjector.Project(
                        report.WorldState,
                        alarmsCopy,
                        report.SupervisionRecords,
                        historianCopy,
                        ackCopy,
                        opLogCopy,
                        report.EmittedEvents));
                    _sensorHistory.RecordSnapshot(projected);
                }
            }

            lock (_bufferLock)
            {
                AppendOperationalLogLocked(
                    tick: projected.Tick,
                    dayNumber: projected.WeatherSite.DayNumber,
                    minuteOfDay: projected.WeatherSite.MinuteOfDay,
                    category: OperationalLogCategory.ADJUSTMENT,
                    actor: "DEBUG_TOOLS",
                    targetEntityId: "SIM-CLOCK",
                    summary: $"[DEBUG] Fast-forwarded simulation clock by +{clamped} ticks ({clamped / 60.0:F1} game hours) to Day {projected.WeatherSite.DayNumber}.");
                projected = projected with { OperationalLog = _operationalLog.ToList() };
            }

            _currentSnapshot = projected;
            _actionButtons.ReconcileSnapshot(projected);
            if (anyCustomInspectionsReset)
            {
                CustomInspectionTrackersChanged?.Invoke();
            }
            SnapshotUpdated?.Invoke(projected);
            return projected;
        }
        finally
        {
            _stepLock.Release();
        }
    }

    /// <summary>
    /// Strictly -debug-ui-only read-only inspector for hidden Chaos, equipment properties, and raw sensor health.
    /// Always returns null in production (when DebugUiEnabled is false).
    /// </summary>
    public DebugHiddenDiagnosticsSnapshot? GetDebugHiddenDiagnostics()
    {
        if (!DebugUiEnabled)
        {
            return null;
        }

        var world = _orchestrator.CurrentState;
        var chaos = world.ChaosInternal;

        var rootCauses = (chaos.ActiveHiddenRootCauses ?? Array.Empty<ActiveHiddenRootCause>())
            .Select(static r => new DebugHiddenRootCauseRow(
                r.InstanceId,
                r.RuleId,
                r.TargetEntityId,
                r.RequiredWorkOrderSubsystem,
                r.SurfaceAlarmCode,
                Math.Round(r.IngressProgress, 3)))
            .ToList();

        var hiddenProps = (chaos.HiddenProperties ?? Array.Empty<HiddenPropertyRecord>())
            .Select(static p => new DebugHiddenPropertyRow(
                p.EntityId,
                p.PropertyKey,
                p.Kind.ToString(),
                p.Kind switch
                {
                    HiddenPropertyKind.BOOL_FLAG => p.BoolValue ? "TRUE" : "FALSE",
                    HiddenPropertyKind.HEALTH_PCT => $"{p.NumericValue:F1}%",
                    HiddenPropertyKind.COUNTDOWN_TIMER => $"{p.TicksRemaining} ticks",
                    HiddenPropertyKind.RATE_MODIFIER => $"{p.NumericValue:F2}x",
                    _ => $"{p.NumericValue:F2}"
                }))
            .ToList();

        var sensors = new List<DebugHiddenSensorRow>();
        foreach (var t in world.TurbineFleet.Turbines)
        {
            foreach (var s in t.Sensors ?? Array.Empty<SensorHealthRecord>())
            {
                sensors.Add(ToDebugSensorRow(s));
            }
        }
        foreach (var s in world.WeatherSite.SensorHealth ?? Array.Empty<SensorHealthRecord>())
        {
            sensors.Add(ToDebugSensorRow(s));
        }
        foreach (var s in world.PlantBessGrid.SensorHealth ?? Array.Empty<SensorHealthRecord>())
        {
            sensors.Add(ToDebugSensorRow(s));
        }

        var trackers = (chaos.EventTrackers ?? Array.Empty<EventRuntimeTracker>())
            .Select(static t => new DebugEventTrackerRow(
                t.EventId,
                t.ZoneScope,
                t.TriggerCount,
                (int)Math.Ceiling(t.CooldownTicksRemaining / 1440.0),
                t.LastTriggerSource ?? "-",
                t.Active))
            .ToList();

        var wrenchHistory = (chaos.WrenchHistory ?? Array.Empty<WrenchHistoryRecord>())
            .Select(static w => new DebugWrenchHistoryRow(
                w.WrenchId,
                w.TargetEntityId,
                w.TriggerCount,
                (int)Math.Ceiling(w.CooldownTicksRemaining / 1440.0),
                w.LastTriggeredTick))
            .ToList();

        return new DebugHiddenDiagnosticsSnapshot(
            Tick: world.Tick,
            DayNumber: world.WeatherSite.DayNumber,
            MinuteOfDay: world.WeatherSite.MinuteOfDay,
            CalmStreakTicks: chaos.CalmStreakTicks,
            CurrentStressScore: chaos.CurrentStressScore,
            MaxAllowedStressScore: chaos.MaxAllowedStressScore,
            CooldownTicksRemaining: chaos.CooldownTicksRemaining,
            PublicSentimentScore: Math.Round(chaos.PublicSentimentScore, 1),
            ActiveRootCauses: rootCauses,
            HiddenProperties: hiddenProps,
            HiddenSensors: sensors,
            EventTrackers: trackers,
            WrenchHistory: wrenchHistory);
    }

    /// <summary>
    /// Strictly -debug-ui-only one-click diagnostic dump export (.json) for bug reports &amp; troubleshooting.
    /// Always returns null when DebugUiEnabled is false.
    /// </summary>
    public string? ExportDebugDiagnosticDump(string? outputDirectory = null)
    {
        if (!DebugUiEnabled)
        {
            return null;
        }

        string dir = string.IsNullOrWhiteSpace(outputDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WindPark",
                "diagnostics")
            : outputDirectory;
        Directory.CreateDirectory(dir);

        var world = _orchestrator.CurrentState;
        string stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss");
        string filePath = Path.Combine(dir, $"windpark-diag-Day{world.WeatherSite.DayNumber}-T{world.Tick}-{stamp}.json");

        object dumpPayload;
        lock (_bufferLock)
        {
            dumpPayload = new
            {
                exportedAtUtc = DateTimeOffset.UtcNow.ToString("O"),
                mapId = MapId,
                mapTitle = MapTitle,
                masterSeed = _orchestrator.MasterSeed,
                tick = world.Tick,
                hiddenDiagnostics = GetDebugHiddenDiagnostics(),
                worldState = world,
                activeAlarms = _activeAlarms.ToList(),
                acknowledgedAlarms = _acknowledgedAlarms.Take(50).ToList(),
                operationalLog = _operationalLog.Take(100).ToList(),
                userAlarmRules = _userAlarms.GetRules()
            };
        }

        var jsonOpts = new JsonSerializerOptions
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() }
        };
        File.WriteAllText(filePath, JsonSerializer.Serialize(dumpPayload, jsonOpts));
        return filePath;
    }

    private static DebugHiddenSensorRow ToDebugSensorRow(SensorHealthRecord s)
    {
        string fault = s.HardwareFaultActive
            ? "HARD FAULT"
            : (s.SoftGlitchActive
                ? "COMMS TIMEOUT"
                : (s.RebootTicksRemaining > 0
                    ? $"REBOOT ({s.RebootTicksRemaining}t)"
                    : (s.HealthPct <= SensorCatalog.DegradedHealthWarningPct ? "DEGRADED" : "NOMINAL")));

        return new DebugHiddenSensorRow(
            s.SensorId,
            s.HostEntityId,
            s.Category,
            s.DisplayName,
            Math.Round(s.HealthPct, 1),
            s.ExpectedLifespanDays,
            s.HighMechanicalStrain,
            fault);
    }

    /// <summary>
    /// Computes the real-time wall-clock delay between 1-minute simulation ticks.
    /// At 1x speed: 10,000 ms/tick -> 60 ticks (1 game hour) = 600,000 ms (10 real minutes).
    /// </summary>
    private Contracts.Presets.MapEconomyProfile ResolveMapEconomyProfile()
    {
        if (_cachedEconomyProfile is not null)
        {
            return _cachedEconomyProfile;
        }

        if (string.IsNullOrWhiteSpace(MapId))
        {
            return _cachedEconomyProfile = Contracts.Presets.MapEconomyProfile.Default;
        }

        try
        {
            string dataDir = Core.Presets.MapPresetLoader.LocateDataDirectory();
            _cachedEconomyProfile = Core.Presets.MapPresetLoader.LoadMap(dataDir, MapId).Map.EconomyProfile;
        }
        catch
        {
            _cachedEconomyProfile = Contracts.Presets.MapEconomyProfile.Default;
        }

        return _cachedEconomyProfile;
    }

    public static int GetTickIntervalMs(int speedMultiplier) =>
        speedMultiplier <= 0 ? 0 : Math.Max(50, BaseTickIntervalMsAt1x / speedMultiplier);

    private async Task RunLoopAsync(CancellationToken cancellationToken)
    {
        var tickIntervalWatch = new Stopwatch();
        bool waitingForNextTick = false;

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                int speed = _speedMultiplier;
                if (_isPaused || speed <= 0)
                {
                    if (tickIntervalWatch.IsRunning)
                    {
                        tickIntervalWatch.Stop();
                    }
                    // Event-driven wait: zero ThreadPool/TimerQueue wakeups while paused,
                    // waking instantaneously when SetPaused(false) or SetSpeedMultiplier(>0) signals.
                    await _pacingSignal.WaitAsync(cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if (waitingForNextTick)
                {
                    if (!tickIntervalWatch.IsRunning)
                    {
                        tickIntervalWatch.Start();
                    }

                    int targetDelayMs = GetTickIntervalMs(speed);
                    long remainingMs = targetDelayMs - tickIntervalWatch.ElapsedMilliseconds;
                    if (remainingMs > 0)
                    {
                        int waitMs = (int)Math.Min(int.MaxValue, remainingMs);
                        await _pacingSignal.WaitAsync(waitMs, cancellationToken).ConfigureAwait(false);
                        continue;
                    }
                }

                long runEpoch = Volatile.Read(ref _pauseEpoch);
                var stepped = await StepOnceCoreAsync(runEpoch, cancellationToken).ConfigureAwait(false);
                if (stepped is null)
                {
                    continue;
                }

                waitingForNextTick = true;
                if (_isPaused || _speedMultiplier <= 0)
                {
                    tickIntervalWatch.Reset();
                }
                else
                {
                    tickIntervalWatch.Restart();
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private void AppendOperationalLogLocked(
        long tick,
        int dayNumber,
        int minuteOfDay,
        OperationalLogCategory category,
        string actor,
        string targetEntityId,
        string summary)
    {
        _operationalLog.Insert(0, new OperationalLogEntry(
            EntryId: $"oplog-{Interlocked.Increment(ref _logSequence)}",
            Tick: tick,
            DayNumber: Math.Max(1, dayNumber),
            MinuteOfDay: Math.Clamp(minuteOfDay, 0, 1439),
            Category: category,
            Actor: actor,
            TargetEntityId: targetEntityId,
            Summary: summary));

        if (_operationalLog.Count > MaxOperationalLogEntries)
        {
            _operationalLog.RemoveRange(MaxOperationalLogEntries, _operationalLog.Count - MaxOperationalLogEntries);
        }
    }

    private static (OperationalLogCategory Category, string Summary) DescribeDispatchedCommand(CommandEnvelope cmd)
    {
        string target = string.IsNullOrWhiteSpace(cmd.TargetEntityId) ? "ALL UNITS" : cmd.TargetEntityId;
        return cmd.CommandType switch
        {
            CommandType.SET_PLANT_POSTURE => (
                OperationalLogCategory.PLANT_POSTURE,
                $"Global posture ordered: {(cmd.Payload.TryGetValue("posture", out var p) ? p : "UNKNOWN")}."),
            CommandType.SET_BESS_PCS_MODE => (
                OperationalLogCategory.COMMAND,
                $"BESS PCS operating mode ordered: {(cmd.Payload.TryGetValue("mode", out var bm) ? bm : "UNKNOWN")}."),
            CommandType.SET_TURBINE_DERATE_CAP => (
                OperationalLogCategory.ADJUSTMENT,
                $"Ordered output derate cap {(cmd.Payload.TryGetValue("derateCapPct", out var cap) ? cap : "?")}% on {target} (ramping)."),
            CommandType.SET_TURBINE_PITCH_ALGORITHM => (
                OperationalLogCategory.ADJUSTMENT,
                $"Ordered prop feathering algorithm '{(cmd.Payload.TryGetValue("algorithm", out var alg) ? alg : "?")}' on {target} (slewing)."),
            CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK => (
                OperationalLogCategory.COMMAND,
                $"Ordered safe spin-down & park on {target} (pitching blades, unloading breaker, engaging brake)."),
            CommandType.ENGAGE_TURBINE_LOTO => (
                OperationalLogCategory.COMMAND,
                $"Engaged Lock-Out / Tag-Out (LOTO) on {target}."),
            CommandType.REMOVE_TURBINE_LOTO => (
                OperationalLogCategory.COMMAND,
                $"Removed Lock-Out / Tag-Out (LOTO) on {target}."),
            CommandType.ISOLATE_ELECTRICAL_ASSET => (
                OperationalLogCategory.COMMAND,
                $"Opened breaker & electrically isolated {target}."),
            CommandType.RESTORE_ELECTRICAL_ASSET => (
                OperationalLogCategory.COMMAND,
                $"Closed breaker & re-energized {target}."),
            CommandType.ENGAGE_ELECTRICAL_LOTO => (
                OperationalLogCategory.COMMAND,
                $"Engaged Electrical Lock-Out / Tag-Out (LOTO) on {target}."),
            CommandType.REMOVE_ELECTRICAL_LOTO => (
                OperationalLogCategory.COMMAND,
                $"Removed Electrical Lock-Out / Tag-Out (LOTO) on {target}."),
            CommandType.DISPATCH_EMERGENCY_SERVICE => (
                OperationalLogCategory.EMERGENCY,
                $"Dispatched Emergency Services ({(cmd.Payload.TryGetValue("emergencyAgency", out var ag) ? ag : "911")} / {(cmd.Payload.TryGetValue("emergencyRole", out var rl) ? rl : "UNIT")}) to {target}."),
            CommandType.COMMAND_TURBINE_RESTART => (
                OperationalLogCategory.COMMAND,
                $"Ordered staged startup & grid sync on {target}."),
            CommandType.REBOOT_TURBINE_CONTROLLER => (
                OperationalLogCategory.COMMAND,
                $"Ordered local PLC controller reboot on {target}."),
            CommandType.REBOOT_OT_CONTROLLER => (
                OperationalLogCategory.COMMAND,
                $"Ordered Tier-3 controller reboot on {(cmd.Payload.TryGetValue("controllerModuleId", out var rbc) ? rbc : target)}."),
            CommandType.RUN_CONTROLLER_DIAGNOSTIC => (
                OperationalLogCategory.COMMAND,
                $"Ran PLC logic/calibration self-test on {(cmd.Payload.TryGetValue("controllerModuleId", out var dgc) ? dgc : target)}."),
            CommandType.FORCE_POLL_RTU => (
                OperationalLogCategory.COMMAND,
                $"Ordered force poll & buffer flush on RTU {(cmd.Payload.TryGetValue("controllerModuleId", out var prc) ? prc : target)}."),
            CommandType.RESET_IED_86_LOCKOUT => (
                OperationalLogCategory.COMMAND,
                $"Ordered ANSI 86 lockout reset on IED {(cmd.Payload.TryGetValue("controllerModuleId", out var r86) ? r86 : target)}."),
            CommandType.SET_PIDS_ZONE_BYPASS => (
                OperationalLogCategory.COMMAND,
                $"Set PIDS zone bypass={(cmd.Payload.TryGetValue("bypassed", out var pbp) ? pbp : "?")} on {(cmd.Payload.TryGetValue("controllerModuleId", out var pidsc) ? pidsc : target)}."),
            CommandType.SET_PACS_ACCESS_CONTROL => (
                OperationalLogCategory.COMMAND,
                $"Issued PACS access control '{(cmd.Payload.TryGetValue("action", out var pact) ? pact : "UPDATE")}' on {(cmd.Payload.TryGetValue("controllerModuleId", out var pacsc) ? pacsc : target)}."),
            CommandType.SET_OT_IDS_ISOLATION => (
                OperationalLogCategory.COMMAND,
                $"Set OT-IDS segment isolation={(cmd.Payload.TryGetValue("isolated", out var idsi) ? idsi : "?")} on {(cmd.Payload.TryGetValue("controllerModuleId", out var idsc) ? idsc : target)}."),
            CommandType.EMERGENCY_STOP_TURBINE => (
                OperationalLogCategory.EMERGENCY,
                $"Unit Emergency Stop triggered on {target}. Mechanical brake engaged and unit locked out."),
            CommandType.ARM_TURBINE_EMERGENCY => (
                OperationalLogCategory.EMERGENCY,
                $"Unit Emergency SYS ARM ordered on {target}."),
            CommandType.PLANT_EMERGENCY_STOP => (
                OperationalLogCategory.EMERGENCY,
                "GENERAL ALARM: Plant Emergency Shutdown initiated by operator. Sequential isolation and safety inspection required."),
            CommandType.RESET_PLANT_EMERGENCY => (
                OperationalLogCategory.EMERGENCY,
                "Plant Emergency SYS ARM ordered by operator."),
            CommandType.CREATE_WORK_ORDER => (
                OperationalLogCategory.WORK_ORDER,
                $"Dispatched {(cmd.Payload.TryGetValue("workType", out var wt) ? wt : "WORK")} crew on {target} ({(cmd.Payload.TryGetValue("targetSubsystem", out var sub) ? sub : "UNIT")}, {(cmd.Payload.TryGetValue("schedulingMode", out var sm) ? sm : "PLANNED")})."),
            CommandType.BOOK_INSPECTION_SERVICE => (
                OperationalLogCategory.WORK_ORDER,
                $"Booked field inspection crew on {target} ({(cmd.Payload.TryGetValue("targetSubsystem", out var isub) ? isub : "NACELLE")})."),
            CommandType.UPDATE_WORK_ORDER_PRIORITY => (
                OperationalLogCategory.WORK_ORDER,
                $"Updated work order {(cmd.Payload.TryGetValue("workOrderId", out var uwo) ? uwo : target)} priority to {(cmd.Payload.TryGetValue("dispatchPriority", out var upri) ? upri : "?")}"),
            CommandType.APPROVE_WORK_ORDER => (
                OperationalLogCategory.WORK_ORDER,
                $"Approved and dispatched work order {(cmd.Payload.TryGetValue("workOrderId", out var awo) ? awo : target)}."),
            CommandType.CANCEL_WORK_ORDER => (
                OperationalLogCategory.WORK_ORDER,
                $"Cancelled / stood down work order {(cmd.Payload.TryGetValue("workOrderId", out var cwo) ? cwo : target)}."),
            CommandType.REBOOT_SENSOR => (
                OperationalLogCategory.COMMAND,
                $"Sent remote SCADA reboot command to sensor {(cmd.Payload.TryGetValue("sensorId", out var rsid) ? rsid : target)}."),
            CommandType.HIRE_PLANT_CREW => (
                OperationalLogCategory.WORK_ORDER,
                "Ordered hiring of an additional on-site Plant Field Crew."),
            CommandType.POST_OPEN_POSITION => (
                OperationalLogCategory.WORK_ORDER,
                $"Posted open position for {(cmd.Payload.TryGetValue("targetTier", out var pt) && CrewExperiencePolicy.TryParseTier(pt, out var parsedTier) ? CrewExperiencePolicy.GetDisplayTitle(parsedTier) : "Plant Field Crew")} (100% onboarding escrow)."),
            CommandType.CANCEL_OPEN_POSITION => (
                OperationalLogCategory.WORK_ORDER,
                $"Cancelled open position posting {(cmd.Payload.TryGetValue("postingId", out var pid) ? pid : target)} (80% escrow refund)."),
            CommandType.DISMISS_PLANT_CREW => (
                OperationalLogCategory.WORK_ORDER,
                $"Ordered dismissal of idle on-site Plant Field Crew ({target})."),
            CommandType.ORDER_CREW_REST => (
                OperationalLogCategory.WORK_ORDER,
                $"Ordered mandatory 24-hour CREW REST for {target} (unavailable for 24h; 5x fatigue recovery)."),
            CommandType.DEBUG_SET_WEATHER => (
                OperationalLogCategory.ADJUSTMENT,
                $"[DEBUG] Weather preset '{(cmd.Payload.TryGetValue("preset", out var wx) ? wx : "?")}' triggered."),
            CommandType.DEBUG_INJECT_TURBINE_FAULT => (
                OperationalLogCategory.ADJUSTMENT,
                $"[DEBUG] Injected '{(cmd.Payload.TryGetValue("faultType", out var ft) ? ft : "?")}' on {target}."),
            CommandType.DEBUG_CLEAR_TURBINE_FAULTS => (
                OperationalLogCategory.ADJUSTMENT,
                $"[DEBUG] Cleared faults & restored nominal state on {target}."),
            CommandType.DEBUG_SET_SENSOR_STATE => (
                OperationalLogCategory.ADJUSTMENT,
                $"[DEBUG] Sensor '{(cmd.Payload.TryGetValue("sensorId", out var dsid) ? dsid : target)}' override: {(cmd.Payload.TryGetValue("action", out var dsact) ? dsact : "?")}"),
            CommandType.DEBUG_SET_CONTROLLER_STATE => (
                OperationalLogCategory.ADJUSTMENT,
                $"[DEBUG] Controller '{(cmd.Payload.TryGetValue("controllerModuleId", out var dcid) ? dcid : target)}' override: {(cmd.Payload.TryGetValue("action", out var dcact) ? dcact : "?")}"),
            CommandType.DEBUG_WORKFORCE_OVERRIDE => (
                OperationalLogCategory.ADJUSTMENT,
                $"[DEBUG] Workforce override: {(cmd.Payload.TryGetValue("action", out var wfAct) ? wfAct : "?")}"),
            CommandType.DEBUG_GRID_ECONOMY_OVERRIDE => (
                OperationalLogCategory.ADJUSTMENT,
                $"[DEBUG] Grid/Economy override: {(cmd.Payload.TryGetValue("action", out var geAct) ? geAct : "?")}"),
            CommandType.DEBUG_TRIGGER_EVENT => (
                OperationalLogCategory.ADJUSTMENT,
                $"[DEBUG] Triggered scenario '{(cmd.Payload.TryGetValue("eventId", out var dbgEvId) ? dbgEvId : "?")}' targeting {target}."),
            CommandType.DEBUG_TRIGGER_WRENCH => (
                OperationalLogCategory.ADJUSTMENT,
                $"[DEBUG] Triggered wrench '{(cmd.Payload.TryGetValue("wrenchId", out var dbgWrId) ? dbgWrId : "?")}' targeting {target}."),
            _ => (
                OperationalLogCategory.COMMAND,
                $"Dispatched {cmd.CommandType} targeting {target}.")
        };
    }

    private static bool ShouldRecordEventInOperationalLog(EventEnvelope ev) => ev.EventType is
        "TURBINE_PARK_INITIATED" or
        "TURBINE_BREAKER_OPENED_PARK" or
        "TURBINE_PARK_COMPLETED" or
        "TURBINE_LOTO_ENGAGED" or
        "TURBINE_LOTO_REMOVED" or
        "CREW_LOTO_REQUESTED" or
        "WORK_ORDER_CREW_ENTERED" or
        "WORK_ORDER_CREW_CLEAR" or
        "LOTO_BREACH_EMERGENCY" or
        "OSHA_LOTO_PROCEDURAL_VIOLATION" or
        "EMERGENCY_RESCUE_COMPLETED" or
        "EMERGENCY_UNIT_ON_SCENE" or
        "SCHEDULED_DISPATCH_HEADS_UP" or
        "WORK_ORDER_ABORTED_PENALTY" or
        "CREW_FATIGUED_LOCKOUT" or
        "CREW_COOLDOWN_COMPLETE" or
        "PLANT_CREW_HIRED" or
        "CREW_POSITION_POSTED" or
        "CREW_POSITION_CANCELLED" or
        "CREW_PROMOTED" or
        "PLANT_CREW_DISMISSED" or
        "PLANT_CREW_RENAMED" or
        "AUTHORITY_FALSE_DISPATCH_WARNING" or
        "AUTHORITY_FALSE_DISPATCH_FINE" or
        "ELECTRICAL_ASSET_ISOLATED" or
        "ELECTRICAL_ASSET_RESTORED" or
        "ELECTRICAL_LOTO_ENGAGED" or
        "ELECTRICAL_LOTO_REMOVED" or
        "BESS_PCS_MODE_CHANGED" or
        "TURBINE_STARTUP_INITIATED" or
        "TURBINE_STARTUP_COMPLETED" or
        "TURBINE_DERATE_APPLIED" or
        "TURBINE_PITCH_ALGORITHM_APPLIED" or
        "TURBINE_CONTROLLER_REBOOTED" or
        "PLANT_POSTURE_APPLIED" or
        "WORK_ORDER_CREATED" or
        "WORK_ORDER_APPROVED" or
        "WORK_ORDER_PENDING_APPROVAL" or
        "POST_INCIDENT_INSPECTION_REPORT" or
        "FIRE_OVERHAUL_COMPLETE" or
        "FIRE_SCENE_RELEASED" or
        "WORK_ORDER_COMPLETED" or
        "TURBINE_COMMISSIONED" or
        "TURBINE_REPOWERED" or
        "WORK_ORDER_PRIORITY_UPDATED" or
        "WORK_ORDER_CANCELLED" or
        "SENSOR_REBOOT_INITIATED" or
        "SENSOR_REBOOT_COMPLETED" or
        "SENSOR_REBOOT_HARDWARE_FAULT_PERSISTS" or
        "SENSOR_HEALTH_DEGRADED" or
        "SENSOR_SOFT_GLITCH" or
        "SENSOR_HARDWARE_FAILED" or
        "SENSOR_SERVICED_REPLACED" or
        "ROUTINE_INSPECTION_STARTED" or
        "ROUTINE_INSPECTION_CANCELLED_WEATHER" or
        "ROUTINE_COMPLIANCE_PASSED" or
        "EMERGENCY_LOCKOUT_CLEARED" or
        "EMERGENCY_STOP_NACELLE_FIRE" or
        "TURBINE_NACELLE_FIRE" or
        "TURBINE_CATASTROPHIC_FAILURE" or
        "COMPLIANCE_FINE_LEVIED";

    private bool TryAutoResetCustomInspectionTrackersLocked(
        IReadOnlyList<EventEnvelope> emittedEvents,
        IReadOnlyList<WorkOrderRecord>? currentOrders,
        int currentDay)
    {
        var orders = currentOrders ?? Array.Empty<WorkOrderRecord>();
        if (_customInspectionTrackers.Count == 0)
        {
            // Still record completed master order IDs so they won't trigger if a tracker is added later.
            foreach (var order in orders)
            {
                if (order.IsMasterWorkOrder && order.Status == WorkOrderStatus.COMPLETED)
                {
                    _processedCompletedMasterOrderIds.Add(order.WorkOrderId);
                }
            }
            return false;
        }

        bool anyReset = false;
        int day = Math.Max(1, currentDay);

        foreach (var ev in emittedEvents)
        {
            if (!string.Equals(ev.EventType, "WORK_ORDER_COMPLETED", StringComparison.Ordinal))
            {
                continue;
            }

            if (ev.Metadata is null || !ev.Metadata.TryGetValue("templateId", out var completedTpl) || string.IsNullOrWhiteSpace(completedTpl))
            {
                continue;
            }

            string targetLoc = string.IsNullOrWhiteSpace(ev.TargetEntityId) ? "SITE-WIDE" : ev.TargetEntityId.Trim();
            for (int i = 0; i < _customInspectionTrackers.Count; i++)
            {
                var tracker = _customInspectionTrackers[i];
                if (string.IsNullOrWhiteSpace(tracker.LinkedTemplateId))
                {
                    continue;
                }

                if (!string.Equals(tracker.LinkedTemplateId, completedTpl, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                bool locMatch = string.Equals(tracker.LocationId, targetLoc, StringComparison.OrdinalIgnoreCase)
                    || (string.Equals(tracker.LocationId, "SITE-WIDE", StringComparison.OrdinalIgnoreCase)
                        && (string.Equals(targetLoc, "SITE-WIDE", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(targetLoc, "PLANT-WIDE", StringComparison.OrdinalIgnoreCase)));
                if (locMatch && tracker.LastCompletedDay != day)
                {
                    _customInspectionTrackers[i] = tracker with { LastCompletedDay = day };
                    anyReset = true;
                }
            }
        }

        foreach (var order in orders)
        {
            if (!order.IsMasterWorkOrder || order.Status != WorkOrderStatus.COMPLETED)
            {
                continue;
            }

            if (!_processedCompletedMasterOrderIds.Add(order.WorkOrderId))
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(order.TemplateId))
            {
                continue;
            }

            for (int i = 0; i < _customInspectionTrackers.Count; i++)
            {
                var tracker = _customInspectionTrackers[i];
                if (string.IsNullOrWhiteSpace(tracker.LinkedTemplateId))
                {
                    continue;
                }

                if (string.Equals(tracker.LocationId, "SITE-WIDE", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(tracker.LinkedTemplateId, order.TemplateId, StringComparison.OrdinalIgnoreCase)
                    && tracker.LastCompletedDay != day)
                {
                    _customInspectionTrackers[i] = tracker with { LastCompletedDay = day };
                    anyReset = true;
                }
            }
        }

        return anyReset;
    }

    private void RecordHistorianSampleLocked(
        SimulationWorldState world,
        double ledgerCashBalance,
        bool isInitialBaseline = false)
    {
        var wx = world.WeatherSite;
        var plant = world.PlantBessGrid;
        double totalGenMw = world.TurbineFleet.Turbines.Sum(static t => t.ActivePowerMw);
        bool hasBess = plant.BessCapacityMwh > 0.01 && plant.BessRatedPowerMw > 0.01;
        double bessPowerMw = hasBess
            ? Math.Clamp((plant.PoiExportMw - plant.PoiImportMw) - totalGenMw, -plant.BessRatedPowerMw, plant.BessRatedPowerMw)
            : 0.0;

        double deltaCurtMwh = isInitialBaseline
            ? 0.0
            : Math.Max(0.0, plant.LostMwhByCurtailment - _lastLostMwhByCurtailment);
        _lastLostMwhByCurtailment = plant.LostMwhByCurtailment;
        double minsPerTick = Math.Max(1.0, _orchestrator.SimulatedMinutesPerTick);
        double curtailedMw = Math.Round(deltaCurtMwh * (60.0 / minsPerTick), 2);
        double netHourlyCashflowUsd = Math.Round((plant.TickRevenueUsd - plant.TickOpexUsd) * (60.0 / minsPerTick), 2);

        var sample = new HistorianSample(
            Tick: world.Tick,
            FreeStreamWindSpeedMps: Math.Round(wx.FreeStreamWindSpeedMps, 2),
            PrecipitationMmph: Math.Round(wx.PrecipitationMmph, 2),
            PoiExportMw: Math.Round(plant.PoiExportMw, 2),
            CashBalanceUsd: Math.Round(ledgerCashBalance, 2),
            TotalGenerationMw: Math.Round(totalGenMw, 2),
            GridDemandMw: Math.Round(plant.GridDemandMw, 2),
            SpotPriceUsdPerMwh: Math.Round(plant.SpotPriceUsdPerMwh, 2),
            BessPowerMw: Math.Round(bessPowerMw, 2),
            BessSocPct: Math.Round(plant.BessSocPct, 1),
            CurtailedMw: curtailedMw,
            EffectivePoiCeilingMw: Math.Round(plant.EffectivePoiCapMw, 2),
            NetHourlyCashflowUsd: netHourlyCashflowUsd);

        _historian.Add(sample);
        if (_historian.Count > MaxHistorianSamples)
        {
            _historian.RemoveAt(0);
        }

        if (!isInitialBaseline && world.Tick > 0)
        {
            if (world.Tick % 15 == 0)
            {
                _historian15Min.Add(AverageTailSamples(_historian, 15));
                if (_historian15Min.Count > MaxHistorian15MinSamples)
                {
                    _historian15Min.RemoveAt(0);
                }
            }

            if (world.Tick % 60 == 0)
            {
                _historianHourly.Add(AverageTailSamples(_historian, 60));
                if (_historianHourly.Count > MaxHistorianHourlySamples)
                {
                    _historianHourly.RemoveAt(0);
                }
            }
        }
    }

    private static HistorianSample AverageTailSamples(IReadOnlyList<HistorianSample> source, int windowSize)
    {
        int count = Math.Min(windowSize, source.Count);
        int start = source.Count - count;
        var latest = source[^1];
        double wind = 0, precip = 0, poi = 0, gen = 0, dem = 0, price = 0, bessP = 0, soc = 0, curt = 0, cap = 0, net = 0;
        for (int i = start; i < source.Count; i++)
        {
            var s = source[i];
            wind += s.FreeStreamWindSpeedMps;
            precip += s.PrecipitationMmph;
            poi += s.PoiExportMw;
            gen += s.TotalGenerationMw;
            dem += s.GridDemandMw;
            price += s.SpotPriceUsdPerMwh;
            bessP += s.BessPowerMw;
            soc += s.BessSocPct;
            curt += s.CurtailedMw;
            cap += s.EffectivePoiCeilingMw;
            net += s.NetHourlyCashflowUsd;
        }

        double inv = 1.0 / Math.Max(1, count);
        return new HistorianSample(
            Tick: latest.Tick,
            FreeStreamWindSpeedMps: Math.Round(wind * inv, 2),
            PrecipitationMmph: Math.Round(precip * inv, 2),
            PoiExportMw: Math.Round(poi * inv, 2),
            CashBalanceUsd: latest.CashBalanceUsd,
            TotalGenerationMw: Math.Round(gen * inv, 2),
            GridDemandMw: Math.Round(dem * inv, 2),
            SpotPriceUsdPerMwh: Math.Round(price * inv, 2),
            BessPowerMw: Math.Round(bessP * inv, 2),
            BessSocPct: Math.Round(soc * inv, 1),
            CurtailedMw: Math.Round(curt * inv, 2),
            EffectivePoiCeilingMw: Math.Round(cap * inv, 2),
            NetHourlyCashflowUsd: Math.Round(net * inv, 2));
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _perfGaugeRegistration?.Dispose();
        _perfGaugeRegistration = null;
        _actionButtons.Dispose();
        await _loopCts.CancelAsync().ConfigureAwait(false);
        if (_backgroundLoopTask is not null)
        {
            try
            {
                await _backgroundLoopTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Clean shutdown.
            }
        }

        // Automatic save on clean session exit when Autosave-on-Exit is enabled!
        if (_autosaveOnExit && _saveRepository is not null && _activeSaveSlotId is not null)
        {
            await _stepLock.WaitAsync().ConfigureAwait(false);
            try
            {
                SaveNowCore(_activeSaveSlotId);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Default.LogWarning("AUTOSAVE", $"Autosave-on-exit to '{_activeSaveSlotId}' failed: {ex.Message}");
            }
            finally
            {
                _stepLock.Release();
            }
        }

        _loopCts.Dispose();
        _pacingSignal.Dispose();
        _stepLock.Dispose();
        await _orchestrator.DisposeAsync().ConfigureAwait(false);
    }

    private void RollbackRejectedOptimisticAlarmLocked(ActiveActuatorRecord receipt)
    {
        if (receipt.CommandType == CommandType.PLANT_EMERGENCY_STOP)
        {
            _pendingImmediatePlantEmergencyAlarm = false;
            PurgeOptimisticAlarmEventIdLocked(_pendingImmediatePlantEmergencyEventId);
            _pendingImmediatePlantEmergencyEventId = null;
        }
        else if (receipt.CommandType == CommandType.EMERGENCY_STOP_TURBINE
            && !string.IsNullOrWhiteSpace(receipt.TargetEntityId))
        {
            _pendingImmediateUnitEmergencyAlarms.Remove(receipt.TargetEntityId);
            if (_pendingImmediateUnitEmergencyEventIds.Remove(receipt.TargetEntityId, out string? evId))
            {
                PurgeOptimisticAlarmEventIdLocked(evId);
            }
        }
        else if (receipt.CommandType == CommandType.POST_OPEN_POSITION)
        {
            foreach (string evId in _pendingImmediateOpenPositionEventIds.Values)
            {
                PurgeOptimisticAlarmEventIdLocked(evId);
            }
            _pendingImmediateOpenPositionEventIds.Clear();
            _pendingImmediateOpenPositionUnitCodes.Clear();
        }
    }

    private void PurgeOptimisticAlarmEventIdLocked(string? eventId)
    {
        if (string.IsNullOrWhiteSpace(eventId))
        {
            return;
        }

        _activeAlarms.RemoveAll(a => string.Equals(a.EventId, eventId, StringComparison.Ordinal));
        _sensorAlertHistory.RemoveEventById(eventId);
    }
}
