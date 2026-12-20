using WindPark.Adapters.CommandRouter;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;

namespace WindPark.Adapters.Session;

/// <summary>
/// Read-only UI-only Standby / Offline session host displayed behind the modal startup Game Menu (BL-054).
/// Guarantees $0 cash, 0 turbines, empty map canvas, PAUSED state, zero disk writes, and zero running ticks.
/// </summary>
public sealed class StandbySimulationSessionHost : ISimulationSessionHost
{
    private readonly ScadaSnapshot _standbySnapshot;
    private bool _debugUiEnabled;

    public StandbySimulationSessionHost(bool debugUiEnabled = false)
    {
        _debugUiEnabled = debugUiEnabled;
        _standbySnapshot = BuildEmptyStandbySnapshot();
    }

    public bool IsStandbyMode => true;
    public string MapTitle => "STANDBY — NO PLANT LOADED";
    public string MapId => "standby";
    public string? ActiveSaveSlotId => null;
    public bool DebugUiEnabled => _debugUiEnabled;
    public ScadaSnapshot CurrentSnapshot => _standbySnapshot;
    public int SpeedMultiplier => 0;
    public bool IsPaused => true;

    public event Action<ScadaSnapshot>? SnapshotUpdated { add { } remove { } }
    public event Action<EventEnvelope>? SpeedAutoResetTo1x { add { } remove { } }
    public event Action? WatchedSensorsChanged { add { } remove { } }
    public event Action? UserAlarmRulesChanged { add { } remove { } }
    public event Action? SilencedSensorAlertsChanged { add { } remove { } }
    public event Action<string>? SessionSaved { add { } remove { } }
    public event Action<bool>? DebugUiEnabledChanged;

    public void SetDebugUiEnabled(bool enabled)
    {
        if (_debugUiEnabled == enabled) return;
        _debugUiEnabled = enabled;
        DebugUiEnabledChanged?.Invoke(enabled);
    }

    public CommandValidationResult SubmitCommand(CommandEnvelope command) =>
        new(false, "Control console is in offline standby. Load or start a wind park career first.");

    public bool SaveNow(string? overrideSlotId = null) => false;

    public IReadOnlyList<SensorHistoryPoint> GetSensorHistory(string sensorId) => Array.Empty<SensorHistoryPoint>();
    public SensorAlertHistorySummary GetSensorAlertHistory(string sensorId) => new(sensorId, 0, Array.Empty<SensorAlertRecord>());
    public bool IsSensorWatched(string sensorId) => false;
    public void SetSensorWatched(string sensorId, bool watched) { }
    public IReadOnlySet<string> GetWatchedSensorIds() => new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public bool IsTurbineComponentWatched(string turbineId, string componentKey) => false;
    public void SetTurbineComponentWatched(string turbineId, string componentKey, string displayName, bool watched) { }
    public IReadOnlyList<WatchlistEntry> GetWatchlistEntries() => Array.Empty<WatchlistEntry>();
    public bool RemoveWatchlistEntry(string entryId) => false;
    public IReadOnlyList<UserSensorAlarmRule> GetUserAlarmRules(string? sensorId = null) => Array.Empty<UserSensorAlarmRule>();

    public UserSensorAlarmRule AddUserAlarmRule(
        string sensorId,
        SensorAlarmComparisonOp comparisonOp,
        double thresholdValue,
        AlarmSeverity severity,
        string? customLabel = null) =>
        throw new InvalidOperationException("Cannot add sensor alerts in offline standby mode.");

    public bool UpdateUserAlarmRule(
        string ruleId,
        SensorAlarmComparisonOp comparisonOp,
        double thresholdValue,
        AlarmSeverity severity,
        string? customLabel,
        bool enabled) => false;

    public bool DeleteUserAlarmRule(string ruleId) => false;

    public (int CopiedCount, int SkippedExistingCount, int TotalSimilarSensors, string AlarmCode) CopyUserAlarmRuleToSimilarSensors(string ruleId) =>
        (0, 0, 0, string.Empty);

    public bool IsOemSensorAlertSilenced(string sensorId, string alarmCode) => false;
    public bool SetOemSensorAlertSilenced(string sensorId, string alarmCode, bool silenced) => false;
    public IReadOnlySet<string> GetSilencedOemSensorAlertKeys() => new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyList<DailyFinancialSummary> GetDailyFinancialLedger() => Array.Empty<DailyFinancialSummary>();
    public void SetSpeedMultiplier(int multiplier) { }
    public void SetPaused(bool paused) { }
    public void Start() { }
    public Task<ScadaSnapshot> StepOnceAsync(CancellationToken cancellationToken = default) => Task.FromResult(_standbySnapshot);
    public Task<ScadaSnapshot> DebugJumpTicksAsync(int tickCount, CancellationToken cancellationToken = default) => Task.FromResult(_standbySnapshot);
    public DebugHiddenDiagnosticsSnapshot? GetDebugHiddenDiagnostics() => null;
    public string? ExportDebugDiagnosticDump(string? outputDirectory = null) => null;
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public static ScadaSnapshot BuildEmptyStandbySnapshot()
    {
        var weather = new WeatherSiteState(
            SchemaVersion: "0.1.0",
            Tick: 0,
            FreeStreamWindSpeedMps: 0.0,
            GustWindSpeedMps: 0.0,
            WindDirectionDeg: 0.0,
            AirDensityKgM3: 1.225,
            AmbientTempC: 15.0,
            PrecipitationMmph: 0.0,
            CraneMobilizationAllowed: true,
            RoadTransitMultiplier: 1.0,
            TurbineWindSamples: new Dictionary<string, TurbineWindSample>(),
            WeatherSensors: null,
            DayNumber: 0,
            MinuteOfDay: 0,
            PrevailingWindCorridorDeg: 0.0,
            SiteAccessMode: SiteAccessMode.ONSHORE,
            RelativeHumidityPct: 0.0,
            CloudCoverPct: 0.0,
            MapId: "standby");

        var fleet = new TurbineFleetState("0.1.0", 0, Array.Empty<TurbineUnitState>());

        var plant = new PlantBessGridState(
            SchemaVersion: "0.1.0",
            Tick: 0,
            PlantPosture: PlantPosture.NORMAL_AUTO_DISPATCH,
            AuxBusSource: AuxBusSource.DE_ENERGIZED,
            BessPcsMode: BessPcsMode.IDLE,
            BessSocPct: 0.0,
            BessSohPct: 100.0,
            PoiExportMw: 0.0,
            SpotPriceUsdPerMwh: 0.0,
            CashBalanceUsd: 0.0,
            TickRevenueUsd: 0.0,
            TickOpexUsd: 0.0,
            GridDemandMw: 0.0,
            ElectricalAssets: Array.Empty<ElectricalAssetState>(),
            SensorHealth: Array.Empty<SensorHealthRecord>(),
            SubstationTier: 0,
            BessRatedPowerMw: 0.0,
            BessCapacityMwh: 0.0);

        var work = new WorkEmergencyState(
            SchemaVersion: "0.1.0",
            Tick: 0,
            CrewFatiguePct: 100.0,
            AvailableCrewSlots: 0,
            ActiveWorkOrderCount: 0,
            ActiveEmergencyDispatchCount: 0,
            WorkOrders: Array.Empty<WorkOrderRecord>(),
            CrewRoster: Array.Empty<CrewUnitState>(),
            MaxHireablePlantCrews: 0);

        var chaos = new ChaosInternalState(
            SchemaVersion: "0.1.0",
            Tick: 0,
            VisibilityClassification: "INTERNAL_ONLY",
            CalmStreakTicks: 0,
            CurrentStressScore: 0.0,
            MaxAllowedStressScore: 10.0,
            CooldownTicksRemaining: 0,
            ActiveHiddenRootCauseIds: Array.Empty<string>());

        var world = new SimulationWorldState(0, weather, fleet, plant, work, chaos);
        return ScadaSnapshotProjector.Project(world, Array.Empty<EventEnvelope>(), Array.Empty<SubsystemSupervisionRecord>());
    }
}
