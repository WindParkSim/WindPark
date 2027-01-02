using System.Runtime.CompilerServices;
using WindPark.Adapters.CommandRouter;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;

namespace WindPark.Adapters.Session;

/// <summary>
/// UI-facing session seam. WindPark.UI interacts exclusively with this interface,
/// receiving Chaos-firewalled ScadaSnapshots and submitting typed CommandEnvelopes.
/// </summary>
public interface ISimulationSessionHost : IAsyncDisposable
{
    bool IsStandbyMode => false;
    string MapTitle { get; }
    string MapId { get; }
    string? CustomPlantName => null;
    string EffectivePlantName => string.IsNullOrWhiteSpace(CustomPlantName) ? MapTitle : CustomPlantName!;
    bool AutosaveEnabled => true;
    int AutosaveIntervalHours => 6;
    bool AutosaveOnExit => true;
    string? ActiveSaveSlotId { get; }
    ulong? MasterSeed => null;
    bool DebugUiEnabled { get; }
    string ActiveLocale => "en-US";
    ScadaSnapshot CurrentSnapshot { get; }
    int SpeedMultiplier { get; }
    bool IsPaused { get; }
    ScadaActionButtonTracker ActionButtons => DefaultActionTrackers.GetOrCreateValue(this);
    private static readonly ConditionalWeakTable<ISimulationSessionHost, ScadaActionButtonTracker> DefaultActionTrackers = new();
    private static readonly IReadOnlyDictionary<string, int> EmptySensorAlertCounts =
        new Dictionary<string, int>(0, StringComparer.OrdinalIgnoreCase);

    event Action<ScadaSnapshot>? SnapshotUpdated;
    event Action<EventEnvelope>? SpeedAutoResetTo1x;
    event Action? WatchedSensorsChanged;
    event Action? UserAlarmRulesChanged;
    event Action? SilencedSensorAlertsChanged;
    event Action? SensorSampleIntervalChanged { add { } remove { } }
    event Action<string>? SensorHistoryReset { add { } remove { } }
    event Action? CustomInspectionTrackersChanged { add { } remove { } }
    event Action<string>? SessionSaved;
    event Action<string>? PlantNameChanged { add { } remove { } }
    event Action<bool>? DebugUiEnabledChanged { add { } remove { } }
    event Action<string>? ActiveLocaleChanged { add { } remove { } }
    event Action? PlaybackStateChanged { add { } remove { } }

    void SetCustomPlantName(string? customName) { }
    void ConfigureAutosave(bool enabled, int intervalHours, bool saveOnExit) { }
    void SetDebugUiEnabled(bool enabled) { }
    void SetActiveLocale(string locale) { }
    bool MarkEventRead(string eventId) => false;

    CommandValidationResult SubmitCommand(CommandEnvelope command);
    EventEnvelope? TryInjectStartupWelcomeAlarm(EventEnvelope alarm) => null;
    bool SaveNow(string? overrideSlotId = null);
    IReadOnlyList<SensorHistoryPoint> GetSensorHistory(string sensorId);
    int GetSensorSampleIntervalTicks(string sensorId, int defaultIntervalTicks = 15) => defaultIntervalTicks;
    bool SetSensorSampleIntervalTicks(string sensorId, int intervalTicks) => false;
    void ClearSensorHistory(string sensorId) { }
    SensorAlertHistorySummary GetSensorAlertHistory(string sensorId);
    IReadOnlyDictionary<string, int> GetSensorAlertCounts() => EmptySensorAlertCounts;
    bool IsSensorWatched(string sensorId);
    void SetSensorWatched(string sensorId, bool watched);
    int SetSensorsWatchedBatch(IEnumerable<string> sensorIds, bool watched)
    {
        int count = 0;
        foreach (string sensorId in sensorIds)
        {
            if (string.IsNullOrWhiteSpace(sensorId)) continue;
            SetSensorWatched(sensorId, watched);
            count++;
        }
        return count;
    }
    int SampleAllSensorHistoryNow() => 0;
    (int Utf8ByteCount, double ElapsedMs) RunInMemorySerializationStressPass() => (0, 0.0);
    IReadOnlySet<string> GetWatchedSensorIds();
    bool IsTurbineComponentWatched(string turbineId, string componentKey);
    void SetTurbineComponentWatched(string turbineId, string componentKey, string displayName, bool watched);
    IReadOnlyList<WatchlistEntry> GetWatchlistEntries();
    bool RemoveWatchlistEntry(string entryId);
    IReadOnlyList<UserSensorAlarmRule> GetUserAlarmRules(string? sensorId = null);
    UserSensorAlarmRule AddUserAlarmRule(string sensorId, SensorAlarmComparisonOp comparisonOp, double thresholdValue, AlarmSeverity severity, string? customLabel = null);
    bool UpdateUserAlarmRule(string ruleId, SensorAlarmComparisonOp comparisonOp, double thresholdValue, AlarmSeverity severity, string? customLabel, bool enabled);
    bool DeleteUserAlarmRule(string ruleId);
    (int CopiedCount, int SkippedExistingCount, int TotalSimilarSensors, string AlarmCode) CopyUserAlarmRuleToSimilarSensors(string ruleId);
    (UserSensorAlarmRule? SourceRule, IReadOnlyList<(string SensorId, string SensorName, bool AlreadyExists)> Targets) PreviewCopyUserAlarmRuleToSimilarSensors(string ruleId) =>
        (null, Array.Empty<(string, string, bool)>());
    bool IsOemSensorAlertSilenced(string sensorId, string alarmCode);
    bool SetOemSensorAlertSilenced(string sensorId, string alarmCode, bool silenced);
    IReadOnlySet<string> GetSilencedOemSensorAlertKeys();
    IReadOnlyList<CustomInspectionTracker> GetCustomInspectionTrackers() => Array.Empty<CustomInspectionTracker>();
    CustomInspectionTracker? AddCustomInspectionTracker(
        string locationId,
        string description,
        InspectionTrackerType type,
        int intervalDays,
        string? linkedTemplateId = null,
        string? notes = null,
        int? initialLastCompletedDay = null) => null;
    bool UpdateCustomInspectionTracker(
        string trackerId,
        string locationId,
        string description,
        InspectionTrackerType type,
        int intervalDays,
        string? linkedTemplateId = null,
        string? notes = null) => false;
    bool MarkCustomInspectionCompleted(string trackerId, int completedDay) => false;
    bool DeleteCustomInspectionTracker(string trackerId) => false;
    IReadOnlyList<DailyFinancialSummary> GetDailyFinancialLedger();
    IReadOnlyList<HistorianSample> GetPlantHistorian(int horizonHours) => CurrentSnapshot.RecentHistorian ?? Array.Empty<HistorianSample>();
    IReadOnlyList<HistorianSample> GetWindHistorian(int horizonHours) => GetPlantHistorian(horizonHours);
    PlantCrewLoadSummary GetPlantCrewLoadSummary() => new(0.0, [0, 0, 0, 0, 0, 0, 0], ["D-6", "D-5", "D-4", "D-3", "D-2", "D-1", "NOW"], 0.0);
    IReadOnlyDictionary<string, double> GetCrewSevenDayLoads() => new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
    CrewPerformanceSummary GetCrewPerformanceSummary(string crewId) => new(
        crewId, 0, 0, 0, 0.0, [0, 0, 0, 0, 0, 0, 0], ["D-6", "D-5", "D-4", "D-3", "D-2", "D-1", "NOW"],
        new CrewSpendRecord(crewId), Array.Empty<CrewJobHistoryEntry>());
    double GetLedgerCashBalanceUsd() => CurrentSnapshot.PlantBessGrid.CashBalanceUsd;
    double GetLedgerOpeningCashBalanceUsd() => CurrentSnapshot.PlantBessGrid.CashBalanceUsd;
    void SetSpeedMultiplier(int multiplier);
    void SetPaused(bool paused);
    void Start();
    Task<ScadaSnapshot> StepOnceAsync(CancellationToken cancellationToken = default);
    Task<ScadaSnapshot> DebugJumpTicksAsync(int tickCount, CancellationToken cancellationToken = default);
    DebugHiddenDiagnosticsSnapshot? GetDebugHiddenDiagnostics();
    string? ExportDebugDiagnosticDump(string? outputDirectory = null);
}
