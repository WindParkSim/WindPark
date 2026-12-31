using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using WindPark.Contracts.Common;

namespace WindPark.Core.Diagnostics;

public sealed record StressHostHardwareFingerprint(
    string OsDescription,
    string ProcessArchitecture,
    string DotNetRuntime,
    int LogicalProcessorCount,
    double TotalAvailableMemoryMb);

public sealed record LatencyPercentilesMs(
    double P50,
    double P95,
    double P99,
    double Max,
    double Mean);

public sealed record StressTickSample(
    long Tick,
    double TotalTickMs,
    double WeatherEngineMs,
    double ChaosEngineMs,
    double TurbineEngineMs,
    double WorkEngineMs,
    double PlantEngineMs,
    double ProjectionMs,
    double WorkingSetMb,
    double ManagedHeapMb,
    int Gen0Count,
    int Gen1Count,
    int Gen2Count,
    int TurbineCount,
    int SensorCount,
    int ControllerCount,
    int ActiveAlarmCount,
    int WorkOrderCount,
    int WrenchHistoryCount,
    double UiFrameMs = 0.0);

public sealed record StressPhaseMarker(
    int PhaseIndex,
    string PhaseId,
    string PhaseName,
    long StartTick,
    double ElapsedSeconds,
    string Detail);

public sealed record StressBenchmarkReport(
    string Mode,
    string MapId,
    ulong Seed,
    string GeneratedAtIso,
    int TotalTicksProfiled,
    double TotalElapsedSeconds,
    double EffectiveTicksPerSecond,
    int MaxTurbineCount,
    int MaxSensorCount,
    int MaxControllerCount,
    int MaxWrenchHistoryCount,
    int MaxActiveAlarmCount,
    bool AllRingBuffersBounded,
    double InitialWorkingSetMb,
    double FinalWorkingSetMb,
    double PeakWorkingSetMb,
    double WorkingSetDeltaMb,
    double InitialManagedHeapMb,
    double FinalManagedHeapMb,
    double ManagedHeapDeltaMb,
    int TotalGen0Collections,
    int TotalGen1Collections,
    int TotalGen2Collections,
    LatencyPercentilesMs TotalTickLatencyMs,
    LatencyPercentilesMs ProjectionLatencyMs,
    IReadOnlyDictionary<string, LatencyPercentilesMs> PerEngineLatencyMs,
    LatencyPercentilesMs? UiFrameLatencyMs,
    StressHostHardwareFingerprint HostHardware,
    string StressProfile = "steady",
    IReadOnlyList<StressPhaseMarker>? PhaseMarkers = null,
    int WatchedSensorCount = 0,
    int UserAlarmRuleCount = 0,
    int UiChurnActionsExecuted = 0,
    int SerializationStressRuns = 0,
    double MaxSerializationMs = 0.0,
    int FinalOpenChildWindowCount = 0);

/// <summary>
/// Lightweight, 100% offline performance telemetry &amp; memory-leak profiler for --stress-test (BL-057).
/// Records per-engine tick durations, snapshot projection latency, GC/working-set progression,
/// ring-buffer bounds, optional WPF frame delta, and host hardware specs into JSON/CSV reports.
/// </summary>
public sealed class StressTestProfiler
{
    public const int MaxAllowedWrenchHistory = 128;

    private readonly object _sync = new();
    private readonly string _mode;
    private readonly string _mapId;
    private readonly ulong _seed;
    private readonly List<StressTickSample> _samples = new();
    private readonly List<StressPhaseMarker> _phaseMarkers = new();
    private readonly Stopwatch _wallClock = Stopwatch.StartNew();
    private readonly int _initialGen0 = GC.CollectionCount(0);
    private readonly int _initialGen1 = GC.CollectionCount(1);
    private readonly int _initialGen2 = GC.CollectionCount(2);
    private string _stressProfile = "steady";
    private int _watchedSensorCount;
    private int _userAlarmRuleCount;
    private int _uiChurnActionsExecuted;
    private int _serializationStressRuns;
    private double _maxSerializationMs;
    private int _finalOpenChildWindowCount;

    public StressTestProfiler(string mode, string mapId, ulong seed)
    {
        _mode = mode;
        _mapId = mapId;
        _seed = seed;
    }

    public IReadOnlyList<StressTickSample> Samples
    {
        get
        {
            lock (_sync)
            {
                return _samples.ToArray();
            }
        }
    }

    public IReadOnlyList<StressPhaseMarker> PhaseMarkers
    {
        get
        {
            lock (_sync)
            {
                return _phaseMarkers.ToArray();
            }
        }
    }

    public void RecordPhaseMarker(int phaseIndex, string phaseId, string phaseName, long startTick, string detail)
    {
        lock (_sync)
        {
            _phaseMarkers.Add(new StressPhaseMarker(
                PhaseIndex: phaseIndex,
                PhaseId: phaseId,
                PhaseName: phaseName,
                StartTick: startTick,
                ElapsedSeconds: Math.Round(_wallClock.Elapsed.TotalSeconds, 3),
                Detail: detail));
        }
    }

    public void RecordStressMetadata(
        string stressProfile,
        int watchedSensorCount,
        int userAlarmRuleCount,
        int uiChurnActionsExecuted,
        int serializationStressRuns,
        double maxSerializationMs,
        int finalOpenChildWindowCount)
    {
        lock (_sync)
        {
            _stressProfile = string.IsNullOrWhiteSpace(stressProfile) ? "steady" : stressProfile.Trim().ToLowerInvariant();
            _watchedSensorCount = Math.Max(0, watchedSensorCount);
            _userAlarmRuleCount = Math.Max(0, userAlarmRuleCount);
            _uiChurnActionsExecuted = Math.Max(0, uiChurnActionsExecuted);
            _serializationStressRuns = Math.Max(0, serializationStressRuns);
            _maxSerializationMs = Math.Round(Math.Max(0.0, maxSerializationMs), 3);
            _finalOpenChildWindowCount = Math.Max(0, finalOpenChildWindowCount);
        }
    }

    public void RecordSample(
        long tick,
        double totalTickMs,
        IReadOnlyDictionary<EngineId, double>? engineTimingsMs,
        double projectionMs,
        int turbineCount,
        int sensorCount,
        int controllerCount,
        int activeAlarmCount,
        int workOrderCount,
        int wrenchHistoryCount,
        double uiFrameMs = 0.0)
    {
        double workingSetMb = Math.Round(Environment.WorkingSet / (1024.0 * 1024.0), 2);
        double managedHeapMb = Math.Round(GC.GetTotalMemory(forceFullCollection: false) / (1024.0 * 1024.0), 2);

        double GetEng(EngineId id) =>
            engineTimingsMs is not null && engineTimingsMs.TryGetValue(id, out double ms)
                ? Math.Round(ms, 4)
                : 0.0;

        var sample = new StressTickSample(
            Tick: tick,
            TotalTickMs: Math.Round(totalTickMs, 4),
            WeatherEngineMs: GetEng(EngineId.WEATHER_SITE),
            ChaosEngineMs: GetEng(EngineId.CHAOS_ENGINE),
            TurbineEngineMs: GetEng(EngineId.TURBINE_SUBSYSTEMS),
            WorkEngineMs: GetEng(EngineId.WORK_FLEET_EMERGENCY),
            PlantEngineMs: GetEng(EngineId.PLANT_BESS_GRID),
            ProjectionMs: Math.Round(projectionMs, 4),
            WorkingSetMb: workingSetMb,
            ManagedHeapMb: managedHeapMb,
            Gen0Count: GC.CollectionCount(0),
            Gen1Count: GC.CollectionCount(1),
            Gen2Count: GC.CollectionCount(2),
            TurbineCount: turbineCount,
            SensorCount: sensorCount,
            ControllerCount: controllerCount,
            ActiveAlarmCount: activeAlarmCount,
            WorkOrderCount: workOrderCount,
            WrenchHistoryCount: wrenchHistoryCount,
            UiFrameMs: Math.Round(uiFrameMs, 4));

        lock (_sync)
        {
            _samples.Add(sample);
        }
    }

    public StressBenchmarkReport BuildReport()
    {
        List<StressTickSample> snapshotSamples;
        List<StressPhaseMarker> snapshotMarkers;
        string stressProfile;
        int watchedSensorCount;
        int userAlarmRuleCount;
        int uiChurnActionsExecuted;
        int serializationStressRuns;
        double maxSerializationMs;
        int finalOpenChildWindowCount;
        double elapsedSec;

        lock (_sync)
        {
            _wallClock.Stop();
            elapsedSec = Math.Max(0.001, _wallClock.Elapsed.TotalSeconds);
            snapshotSamples = _samples.ToList();
            snapshotMarkers = _phaseMarkers.ToList();
            stressProfile = _stressProfile;
            watchedSensorCount = _watchedSensorCount;
            userAlarmRuleCount = _userAlarmRuleCount;
            uiChurnActionsExecuted = _uiChurnActionsExecuted;
            serializationStressRuns = _serializationStressRuns;
            maxSerializationMs = _maxSerializationMs;
            finalOpenChildWindowCount = _finalOpenChildWindowCount;
        }

        int count = snapshotSamples.Count;
        var hw = CaptureHostHardware();
        double initWs = count > 0 ? snapshotSamples[0].WorkingSetMb : Math.Round(Environment.WorkingSet / (1024.0 * 1024.0), 2);
        double finalWs = count > 0 ? snapshotSamples[^1].WorkingSetMb : initWs;
        double peakWs = count > 0 ? snapshotSamples.Max(static s => s.WorkingSetMb) : initWs;
        double initHeap = count > 0 ? snapshotSamples[0].ManagedHeapMb : 0.0;
        double finalHeap = count > 0 ? snapshotSamples[^1].ManagedHeapMb : 0.0;
        int maxWrench = count > 0 ? snapshotSamples.Max(static s => s.WrenchHistoryCount) : 0;
        int maxAlarms = count > 0 ? snapshotSamples.Max(static s => s.ActiveAlarmCount) : 0;
        bool bounded = maxWrench <= MaxAllowedWrenchHistory && maxAlarms <= 500;

        var perEngine = new Dictionary<string, LatencyPercentilesMs>
        {
            [nameof(EngineId.WEATHER_SITE)] = ComputePercentiles(snapshotSamples.Select(static s => s.WeatherEngineMs)),
            [nameof(EngineId.CHAOS_ENGINE)] = ComputePercentiles(snapshotSamples.Select(static s => s.ChaosEngineMs)),
            [nameof(EngineId.TURBINE_SUBSYSTEMS)] = ComputePercentiles(snapshotSamples.Select(static s => s.TurbineEngineMs)),
            [nameof(EngineId.WORK_FLEET_EMERGENCY)] = ComputePercentiles(snapshotSamples.Select(static s => s.WorkEngineMs)),
            [nameof(EngineId.PLANT_BESS_GRID)] = ComputePercentiles(snapshotSamples.Select(static s => s.PlantEngineMs))
        };

        var uiFrames = snapshotSamples.Where(static s => s.UiFrameMs > 0.0).Select(static s => s.UiFrameMs).ToList();
        LatencyPercentilesMs? uiStats = uiFrames.Count > 0 ? ComputePercentiles(uiFrames) : null;

        return new StressBenchmarkReport(
            Mode: _mode,
            MapId: _mapId,
            Seed: _seed,
            GeneratedAtIso: DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            TotalTicksProfiled: count,
            TotalElapsedSeconds: Math.Round(elapsedSec, 3),
            EffectiveTicksPerSecond: Math.Round(count / elapsedSec, 1),
            MaxTurbineCount: count > 0 ? snapshotSamples.Max(static s => s.TurbineCount) : 0,
            MaxSensorCount: count > 0 ? snapshotSamples.Max(static s => s.SensorCount) : 0,
            MaxControllerCount: count > 0 ? snapshotSamples.Max(static s => s.ControllerCount) : 0,
            MaxWrenchHistoryCount: maxWrench,
            MaxActiveAlarmCount: maxAlarms,
            AllRingBuffersBounded: bounded,
            InitialWorkingSetMb: initWs,
            FinalWorkingSetMb: finalWs,
            PeakWorkingSetMb: peakWs,
            WorkingSetDeltaMb: Math.Round(finalWs - initWs, 2),
            InitialManagedHeapMb: initHeap,
            FinalManagedHeapMb: finalHeap,
            ManagedHeapDeltaMb: Math.Round(finalHeap - initHeap, 2),
            TotalGen0Collections: Math.Max(0, GC.CollectionCount(0) - _initialGen0),
            TotalGen1Collections: Math.Max(0, GC.CollectionCount(1) - _initialGen1),
            TotalGen2Collections: Math.Max(0, GC.CollectionCount(2) - _initialGen2),
            TotalTickLatencyMs: ComputePercentiles(snapshotSamples.Select(static s => s.TotalTickMs)),
            ProjectionLatencyMs: ComputePercentiles(snapshotSamples.Select(static s => s.ProjectionMs)),
            PerEngineLatencyMs: perEngine,
            UiFrameLatencyMs: uiStats,
            HostHardware: hw,
            StressProfile: stressProfile,
            PhaseMarkers: snapshotMarkers.Count > 0 ? snapshotMarkers : null,
            WatchedSensorCount: watchedSensorCount,
            UserAlarmRuleCount: userAlarmRuleCount,
            UiChurnActionsExecuted: uiChurnActionsExecuted,
            SerializationStressRuns: serializationStressRuns,
            MaxSerializationMs: maxSerializationMs,
            FinalOpenChildWindowCount: finalOpenChildWindowCount);
    }

    private static readonly JsonSerializerOptions ReportJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public (string JsonPath, string CsvPath) ExportReports(string outputDirectory, string filePrefix = "stress")
    {
        Directory.CreateDirectory(outputDirectory);
        var report = BuildReport();

        string jsonPath = Path.Combine(outputDirectory, $"{filePrefix}-report.json");
        string csvPath = Path.Combine(outputDirectory, $"{filePrefix}-samples.csv");

        File.WriteAllText(jsonPath, JsonSerializer.Serialize(report, ReportJsonOptions), Encoding.UTF8);

        List<StressTickSample> snapshotSamples;
        lock (_sync)
        {
            snapshotSamples = _samples.ToList();
        }

        var sb = new StringBuilder();
        sb.AppendLine("tick,totalTickMs,weatherMs,chaosMs,turbineMs,workMs,plantMs,projectionMs,uiFrameMs,workingSetMb,managedHeapMb,gen0,gen1,gen2,turbines,sensors,controllers,alarms,workOrders,wrenchHistory");
        foreach (var s in snapshotSamples)
        {
            sb.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"{s.Tick},{s.TotalTickMs:F4},{s.WeatherEngineMs:F4},{s.ChaosEngineMs:F4},{s.TurbineEngineMs:F4},{s.WorkEngineMs:F4},{s.PlantEngineMs:F4},{s.ProjectionMs:F4},{s.UiFrameMs:F4},{s.WorkingSetMb:F2},{s.ManagedHeapMb:F2},{s.Gen0Count},{s.Gen1Count},{s.Gen2Count},{s.TurbineCount},{s.SensorCount},{s.ControllerCount},{s.ActiveAlarmCount},{s.WorkOrderCount},{s.WrenchHistoryCount}"));
        }
        File.WriteAllText(csvPath, sb.ToString(), Encoding.UTF8);

        return (jsonPath, csvPath);
    }

    public static string FormatConsoleSummary(StressBenchmarkReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"=== WindPark Stress-Test Benchmark ({r.Mode}) ===");
        sb.AppendLine($"Map={r.MapId} | Seed={r.Seed} | Ticks={r.TotalTicksProfiled} in {r.TotalElapsedSeconds:F2}s ({r.EffectiveTicksPerSecond:F1} ticks/s)");
        sb.AppendLine($"Scale: {r.MaxTurbineCount} turbines | {r.MaxControllerCount} OT controllers | {r.MaxSensorCount} single-value sensors | RingBuffersBounded={r.AllRingBuffersBounded}");
        if (!string.Equals(r.StressProfile, "steady", StringComparison.OrdinalIgnoreCase) || (r.PhaseMarkers is { Count: > 0 }))
        {
            sb.AppendLine($"Profile={r.StressProfile} | Phases={r.PhaseMarkers?.Count ?? 0} | WatchedSensors={r.WatchedSensorCount} | UserRules={r.UserAlarmRuleCount} | UiChurn={r.UiChurnActionsExecuted} | SaveSerRuns={r.SerializationStressRuns} (max {r.MaxSerializationMs:F1} ms) | FinalOpenChildWindows={r.FinalOpenChildWindowCount}");
        }
        sb.AppendLine($"Tick Latency (ms): p50={r.TotalTickLatencyMs.P50:F3} | p95={r.TotalTickLatencyMs.P95:F3} | p99={r.TotalTickLatencyMs.P99:F3} | max={r.TotalTickLatencyMs.Max:F3}");
        sb.AppendLine($"Projection   (ms): p50={r.ProjectionLatencyMs.P50:F3} | p95={r.ProjectionLatencyMs.P95:F3} | p99={r.ProjectionLatencyMs.P99:F3} | max={r.ProjectionLatencyMs.Max:F3}");
        foreach (var kv in r.PerEngineLatencyMs)
        {
            sb.AppendLine($"  {kv.Key,-22}: p50={kv.Value.P50:F3} ms | p95={kv.Value.P95:F3} ms | p99={kv.Value.P99:F3} ms | max={kv.Value.Max:F3} ms");
        }
        sb.AppendLine($"Memory: WS {r.InitialWorkingSetMb:F1} -> {r.FinalWorkingSetMb:F1} MB (peak {r.PeakWorkingSetMb:F1} MB, delta {r.WorkingSetDeltaMb:+0.0;-0.0;0.0} MB) | Heap delta {r.ManagedHeapDeltaMb:+0.0;-0.0;0.0} MB | GC Gen0/1/2={r.TotalGen0Collections}/{r.TotalGen1Collections}/{r.TotalGen2Collections}");
        sb.AppendLine($"Host: {r.HostHardware.OsDescription} ({r.HostHardware.ProcessArchitecture}) | {r.HostHardware.LogicalProcessorCount} logical cores | {r.HostHardware.TotalAvailableMemoryMb:N0} MB RAM | {r.HostHardware.DotNetRuntime}");
        return sb.ToString();
    }

    public static StressHostHardwareFingerprint CaptureHostHardware()
    {
        var memInfo = GC.GetGCMemoryInfo();
        double totalRamMb = Math.Round(memInfo.TotalAvailableMemoryBytes / (1024.0 * 1024.0), 0);
        return new StressHostHardwareFingerprint(
            OsDescription: RuntimeInformation.OSDescription.Trim(),
            ProcessArchitecture: RuntimeInformation.ProcessArchitecture.ToString(),
            DotNetRuntime: RuntimeInformation.FrameworkDescription.Trim(),
            LogicalProcessorCount: Environment.ProcessorCount,
            TotalAvailableMemoryMb: totalRamMb);
    }

    public static LatencyPercentilesMs ComputePercentiles(IEnumerable<double> values)
    {
        var sorted = values.OrderBy(static v => v).ToArray();
        if (sorted.Length == 0)
        {
            return new LatencyPercentilesMs(0, 0, 0, 0, 0);
        }

        double At(double p)
        {
            int idx = (int)Math.Clamp(Math.Ceiling(p * sorted.Length) - 1, 0, sorted.Length - 1);
            return Math.Round(sorted[idx], 4);
        }

        return new LatencyPercentilesMs(
            P50: At(0.50),
            P95: At(0.95),
            P99: At(0.99),
            Max: Math.Round(sorted[^1], 4),
            Mean: Math.Round(sorted.Average(), 4));
    }
}
