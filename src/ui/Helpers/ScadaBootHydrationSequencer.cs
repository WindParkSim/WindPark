using System.Windows.Threading;
using WindPark.Adapters.Session;

namespace WindPark.UI.Helpers;

public enum ScadaBootHydrationWave
{
    STANDBY = 0,
    STAGE_1_ALARMS = 1,
    STAGE_2_TURBINE_MATRIX = 2,
    STAGE_3_OVERVIEW_PANELS = 3,
    STAGE_4_TURBINE_DETAILS = 4,
    STAGE_5_SITE_MAP = 5,
    ONLINE = 6
}

public sealed record ScadaBootHydrationStep(
    ScadaBootHydrationWave Wave,
    int VisibleTurbineCount,
    int OverviewSubStep,
    bool DetailsOnline,
    bool MapOnline,
    int HoldMs,
    string StatusMessage);

/// <summary>
/// Purely UI-layer staged SCADA network reporting sequencer.
/// Brings the real main SCADA console alive section-by-section (zero modal overlay, zero simulation
/// state mutation, zero fake alarms) in strictly 2.4 s – 3.1 s total:
///   1. Alarms &amp; top bar live immediately at t = 0 ms (zero delay for active/saved alarms).
///   2. Turbine Matrix grid streams in progressively (auto-selecting the first built turbine).
///   3. Right-rail Overview panel groups light up sequentially (KPIs -> Switchyard/Global -> Dispatch -> BESS).
///   4. Selected Turbine Details panel comes alive.
///   5. 2D Site Map &amp; Historian render online.
/// </summary>
public sealed class ScadaBootHydrationSequencer : IDisposable
{
    public const int OverviewSubStepCount = 5;
    public const int MinTotalDurationMs = 2000;
    public const int MaxTotalDurationMs = 4000;

    private readonly ISimulationSessionHost _session;
    private readonly bool _resumeRunningOnComplete;
    private readonly DispatcherTimer? _timer;
    private readonly List<ScadaBootHydrationStep> _steps;
    private int _stepIndex = -1;
    private bool _disposed;

    public ScadaBootHydrationSequencer(
        ISimulationSessionHost session,
        bool resumeRunningOnComplete = true,
        bool useDispatcherTimer = true)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _resumeRunningOnComplete = resumeRunningOnComplete;
        TotalTurbineCount = session.CurrentSnapshot.TurbineFleet.Turbines.Count;
        _steps = BuildStepSchedule(TotalTurbineCount);
        TotalPlannedDurationMs = _steps.Sum(static s => s.HoldMs);
        CurrentWave = ScadaBootHydrationWave.STANDBY;

        if (useDispatcherTimer)
        {
            _timer = new DispatcherTimer(DispatcherPriority.Normal);
            _timer.Tick += (_, _) => AdvanceStep();
        }
    }

    public event Action<ScadaBootHydrationStep>? StepChanged;
    public event Action? Completed;

    public int TotalTurbineCount { get; }
    public int TotalPlannedDurationMs { get; }
    public IReadOnlyList<ScadaBootHydrationStep> PlannedSteps => _steps;

    public ScadaBootHydrationWave CurrentWave { get; private set; }
    public ScadaBootHydrationStep? CurrentStep { get; private set; }
    public int VisibleTurbineCount => CurrentStep?.VisibleTurbineCount ?? (IsOnline ? TotalTurbineCount : 0);
    public int OverviewSubStep => CurrentStep?.OverviewSubStep ?? (IsOnline ? OverviewSubStepCount : 0);
    public bool IsAlarmsOnline => CurrentWave >= ScadaBootHydrationWave.STAGE_1_ALARMS;
    public bool IsTurbineMatrixOnline => CurrentWave >= ScadaBootHydrationWave.STAGE_2_TURBINE_MATRIX;
    public bool IsOverviewOnline => CurrentWave >= ScadaBootHydrationWave.STAGE_3_OVERVIEW_PANELS;
    public bool IsTurbineDetailsOnline => CurrentStep?.DetailsOnline == true || IsOnline;
    public bool IsSiteMapOnline => CurrentStep?.MapOnline == true || IsOnline;
    public bool IsHydrating => CurrentWave is > ScadaBootHydrationWave.STANDBY and < ScadaBootHydrationWave.ONLINE;
    public bool IsOnline => CurrentWave == ScadaBootHydrationWave.ONLINE;

    public string StatusMessage => CurrentStep?.StatusMessage ?? (IsOnline ? "All plant telemetry channels synchronized." : "SCADA offline standby.");

    public void Begin()
    {
        if (_disposed) return;

        // Hold simulation paused while the purely visual network hydration sequence plays.
        _session.SetPaused(true);
        _stepIndex = 0;
        ApplyCurrentStep();
    }

    public void AdvanceStep()
    {
        if (_disposed || CurrentWave == ScadaBootHydrationWave.ONLINE)
        {
            return;
        }

        if (_stepIndex < 0)
        {
            Begin();
            return;
        }

        _stepIndex++;
        if (_stepIndex >= _steps.Count)
        {
            TransitionToOnline();
            return;
        }

        ApplyCurrentStep();
    }

    public void Skip()
    {
        if (_disposed || CurrentWave == ScadaBootHydrationWave.ONLINE)
        {
            return;
        }

        TransitionToOnline();
    }

    private void ApplyCurrentStep()
    {
        _timer?.Stop();
        var step = _steps[_stepIndex];
        CurrentStep = step;
        CurrentWave = step.Wave;
        StepChanged?.Invoke(step);

        if (_timer is not null)
        {
            _timer.Interval = TimeSpan.FromMilliseconds(Math.Max(40, step.HoldMs));
            _timer.Start();
        }
    }

    private void TransitionToOnline()
    {
        _timer?.Stop();
        _stepIndex = _steps.Count;
        var onlineStep = new ScadaBootHydrationStep(
            Wave: ScadaBootHydrationWave.ONLINE,
            VisibleTurbineCount: TotalTurbineCount,
            OverviewSubStep: OverviewSubStepCount,
            DetailsOnline: true,
            MapOnline: true,
            HoldMs: 0,
            StatusMessage: "All plant telemetry channels synchronized.");
        CurrentStep = onlineStep;
        CurrentWave = ScadaBootHydrationWave.ONLINE;
        StepChanged?.Invoke(onlineStep);

        if (_resumeRunningOnComplete && !_session.IsStandbyMode)
        {
            _session.SetPaused(false);
        }
        Completed?.Invoke();
    }

    /// <summary>
    /// Builds a deterministic step schedule strictly bounded between 2.0 s and 4.0 s total
    /// regardless of whether the plant has 0, 6, 12, or 48 commissioned turbines.
    /// </summary>
    public static List<ScadaBootHydrationStep> BuildStepSchedule(int totalTurbines)
    {
        int count = Math.Max(0, totalTurbines);
        var steps = new List<ScadaBootHydrationStep>(24)
        {
            // Stage 1 (t = 0 ms): Alarms & top bar pop in immediately with ZERO delay!
            new(
                Wave: ScadaBootHydrationWave.STAGE_1_ALARMS,
                VisibleTurbineCount: 0,
                OverviewSubStep: 0,
                DetailsOnline: false,
                MapOnline: false,
                HoldMs: 220,
                StatusMessage: "SCADA network polling: alarm annunciator link active...")
        };

        // Stage 2: Turbine Matrix streams in slowly (~900-960 ms when built; 480 ms empty-fleet poll when 0 units).
        if (count == 0)
        {
            steps.Add(new(
                Wave: ScadaBootHydrationWave.STAGE_2_TURBINE_MATRIX,
                VisibleTurbineCount: 0,
                OverviewSubStep: 0,
                DetailsOnline: false,
                MapOnline: false,
                HoldMs: 480,
                StatusMessage: "SCADA network polling: fleet matrix synced (0 commissioned turbines)..."));
        }
        else
        {
            int matrixBeats = Math.Clamp(count, 1, 12);
            int targetMatrixMs = count <= 4 ? 720 : 940;
            int perBeatMs = Math.Max(70, targetMatrixMs / matrixBeats);

            for (int beat = 1; beat <= matrixBeats; beat++)
            {
                int visibleNow = beat == matrixBeats
                    ? count
                    : Math.Clamp((int)Math.Ceiling((beat / (double)matrixBeats) * count), 1, count);
                steps.Add(new(
                    Wave: ScadaBootHydrationWave.STAGE_2_TURBINE_MATRIX,
                    VisibleTurbineCount: visibleNow,
                    OverviewSubStep: 0,
                    DetailsOnline: false,
                    MapOnline: false,
                    HoldMs: perBeatMs,
                    StatusMessage: $"SCADA network polling: receiving turbine telemetry ({visibleNow}/{count})..."));
            }
        }

        // Stage 3: Overview panel sections report in sequentially (5 beats x 160 ms = 800 ms).
        string[] overviewLabels =
        [
            "SCADA network polling: POI generation, demand & market feeds online...",
            "SCADA network polling: fleet health, BESS & site weather telemetry online...",
            "SCADA network polling: switchyard bus & supervisory controls online...",
            "SCADA network polling: workforce & CMMS dispatch desk online...",
            "SCADA network polling: BESS PCS & auxiliary bus controls online..."
        ];
        for (int sub = 1; sub <= OverviewSubStepCount; sub++)
        {
            steps.Add(new(
                Wave: ScadaBootHydrationWave.STAGE_3_OVERVIEW_PANELS,
                VisibleTurbineCount: count,
                OverviewSubStep: sub,
                DetailsOnline: false,
                MapOnline: false,
                HoldMs: 160,
                StatusMessage: overviewLabels[sub - 1]));
        }

        // Stage 4: Selected Turbine Details telemetry panel comes alive (440 ms).
        steps.Add(new(
            Wave: ScadaBootHydrationWave.STAGE_4_TURBINE_DETAILS,
            VisibleTurbineCount: count,
            OverviewSubStep: OverviewSubStepCount,
            DetailsOnline: true,
            MapOnline: false,
            HoldMs: 440,
            StatusMessage: count > 0
                ? "SCADA network polling: selected turbine telemetry link active..."
                : "SCADA network polling: site development status online..."));

        // Stage 5: 2D Site Map & Historian render online (480 ms).
        steps.Add(new(
            Wave: ScadaBootHydrationWave.STAGE_5_SITE_MAP,
            VisibleTurbineCount: count,
            OverviewSubStep: OverviewSubStepCount,
            DetailsOnline: true,
            MapOnline: true,
            HoldMs: 480,
            StatusMessage: "SCADA network polling: rendering site wake map & historian..."));

        return steps;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer?.Stop();
    }
}
