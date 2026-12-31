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
public sealed partial class SimulationSessionHost : ISimulationSessionHost
{
    public const int BaseTickIntervalMsAt1x = 10_000;

    private const int MaxHistorianSamples = 120;         // 2 simulated hours at 1-min resolution
    private const int MaxHistorian15MinSamples = 96;     // 24 simulated hours at 15-min rollup
    private const int MaxHistorianHourlySamples = 720;   // 30 simulated days at 60-min rollup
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
    private readonly List<HistorianSample> _preStudyWind1Min = new();
    private readonly List<HistorianSample> _preStudyWind15Min = new();
    private readonly List<HistorianSample> _preStudyWindHourly = new();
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

        BuildDeterministicPreStudyWindBuffersLocked(orchestrator.CurrentState, orchestrator.MasterSeed);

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

            IReadOnlyList<HistorianSample> primary;
            if (horizonHours <= 24)
            {
                primary = _historian15Min.Count >= 2 ? _historian15Min : _historian;
            }
            else if (horizonHours <= 168)
            {
                primary = _historianHourly.Count >= 2
                    ? (_historianHourly.Count > 168 ? _historianHourly.GetRange(_historianHourly.Count - 168, 168) : _historianHourly)
                    : (_historian15Min.Count >= 2 ? _historian15Min : _historian);
            }
            else
            {
                primary = _historianHourly.Count >= 2
                    ? _historianHourly
                    : (_historian15Min.Count >= 2 ? _historian15Min : _historian);
            }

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

    public IReadOnlyList<HistorianSample> GetWindHistorian(int horizonHours)
    {
        lock (_bufferLock)
        {
            int targetCount;
            IReadOnlyList<HistorianSample> preStudy;
            IReadOnlyList<HistorianSample> liveBase;
            bool appendLatest = false;

            if (horizonHours <= 2)
            {
                targetCount = MaxHistorianSamples;
                preStudy = _preStudyWind1Min;
                liveBase = _historian;
            }
            else if (horizonHours <= 24)
            {
                targetCount = MaxHistorian15MinSamples;
                preStudy = _preStudyWind15Min;
                liveBase = _historian15Min;
                appendLatest = true;
            }
            else if (horizonHours <= 168)
            {
                targetCount = 168;
                preStudy = _preStudyWindHourly;
                liveBase = _historianHourly.Count > 168
                    ? _historianHourly.GetRange(_historianHourly.Count - 168, 168)
                    : _historianHourly;
                appendLatest = true;
            }
            else
            {
                targetCount = MaxHistorianHourlySamples;
                preStudy = _preStudyWindHourly;
                liveBase = _historianHourly;
                appendLatest = true;
            }

            var result = new List<HistorianSample>(targetCount + 1);
            int liveCount = liveBase.Count;
            if (liveCount < targetCount && preStudy.Count > 0)
            {
                int need = Math.Min(targetCount - liveCount, preStudy.Count);
                int start = preStudy.Count - need;
                for (int i = start; i < preStudy.Count; i++)
                {
                    result.Add(preStudy[i]);
                }
            }

            result.AddRange(liveBase);
            if (appendLatest && _historian.Count > 0)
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
}
