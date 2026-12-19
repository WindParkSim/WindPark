using System.Windows.Threading;
using WindPark.Adapters.Session;

namespace WindPark.UI.Helpers;

public enum ScadaBootHydrationWave
{
    STANDBY = 0,
    WAVE_1_SCADA_MASTER = 1,
    WAVE_2_SUBSTATION_POI = 2,
    WAVE_3_FEEDERS_BESS = 3,
    WAVE_4_FLEET_SENSORS = 4,
    ONLINE = 5
}

/// <summary>
/// Purely UI-layer staged "Plant Coming Online" SCADA hydration sequencer (BL-054).
/// Progressively reveals plant layers across 4 deterministic waves (~2.6s total) while holding
/// the simulation paused until online (or instant Click/Esc skip), with zero simulation-state
/// mutation and zero fake alarms or historian entries.
/// </summary>
public sealed class ScadaBootHydrationSequencer : IDisposable
{
    public const int DefaultWaveIntervalMs = 650;

    private readonly ISimulationSessionHost _session;
    private readonly bool _resumeRunningOnComplete;
    private readonly DispatcherTimer? _timer;
    private bool _disposed;

    public ScadaBootHydrationSequencer(
        ISimulationSessionHost session,
        bool resumeRunningOnComplete = true,
        bool useDispatcherTimer = true,
        int waveIntervalMs = DefaultWaveIntervalMs)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _resumeRunningOnComplete = resumeRunningOnComplete;
        CurrentWave = ScadaBootHydrationWave.STANDBY;

        if (useDispatcherTimer)
        {
            _timer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(Math.Max(150, waveIntervalMs))
            };
            _timer.Tick += (_, _) => AdvanceWave();
        }
    }

    public event Action<ScadaBootHydrationWave>? WaveChanged;
    public event Action? Completed;

    public ScadaBootHydrationWave CurrentWave { get; private set; }
    public bool IsHydrating => CurrentWave is > ScadaBootHydrationWave.STANDBY and < ScadaBootHydrationWave.ONLINE;
    public bool IsOnline => CurrentWave == ScadaBootHydrationWave.ONLINE;
    public bool IsSubstationLayerVisible => CurrentWave >= ScadaBootHydrationWave.WAVE_2_SUBSTATION_POI;
    public bool IsFeedersBessLayerVisible => CurrentWave >= ScadaBootHydrationWave.WAVE_3_FEEDERS_BESS;
    public bool IsFleetSensorsLayerVisible => CurrentWave >= ScadaBootHydrationWave.WAVE_4_FLEET_SENSORS;

    public double ProgressPct => CurrentWave switch
    {
        ScadaBootHydrationWave.STANDBY => 0.0,
        ScadaBootHydrationWave.WAVE_1_SCADA_MASTER => 22.0,
        ScadaBootHydrationWave.WAVE_2_SUBSTATION_POI => 48.0,
        ScadaBootHydrationWave.WAVE_3_FEEDERS_BESS => 74.0,
        ScadaBootHydrationWave.WAVE_4_FLEET_SENSORS => 94.0,
        _ => 100.0
    };

    public string WaveTitle => CurrentWave switch
    {
        ScadaBootHydrationWave.WAVE_1_SCADA_MASTER => "WAVE 1/4 // SCADA MASTER & METEOROLOGICAL MAST",
        ScadaBootHydrationWave.WAVE_2_SUBSTATION_POI => "WAVE 2/4 // 138 KV POI SUBSTATION & SWITCHYARD",
        ScadaBootHydrationWave.WAVE_3_FEEDERS_BESS => "WAVE 3/4 // MV COLLECTOR FEEDERS & BESS BMS/PCS",
        ScadaBootHydrationWave.WAVE_4_FLEET_SENSORS => "WAVE 4/4 // TURBINE PLCS, CONTROLLERS & OT SENSORS",
        ScadaBootHydrationWave.ONLINE => "SCADA TELEMETRY LINK ONLINE",
        _ => "OFFLINE STANDBY"
    };

    public string WaveDetail => CurrentWave switch
    {
        ScadaBootHydrationWave.WAVE_1_SCADA_MASTER => "Establishing control-room historian handshake and MET-001 anemometer polling...",
        ScadaBootHydrationWave.WAVE_2_SUBSTATION_POI => "Syncing SUB-001 138 kV breaker status, transformer DGA, and regional LMP feed...",
        ScadaBootHydrationWave.WAVE_3_FEEDERS_BESS => "Verifying MV feeder protection IEDs, BESS state-of-charge, and aux black-start bus...",
        ScadaBootHydrationWave.WAVE_4_FLEET_SENSORS => "Bringing turbine nacelle PLCs, CMS monitors, and 4-tier OT sensor heartbeats online...",
        ScadaBootHydrationWave.ONLINE => "All plant telemetry channels synchronized.",
        _ => "Awaiting career selection."
    };

    public void Begin()
    {
        if (_disposed) return;

        // Hold simulation paused while the purely visual hydration sequence plays.
        _session.SetPaused(true);
        CurrentWave = ScadaBootHydrationWave.WAVE_1_SCADA_MASTER;
        WaveChanged?.Invoke(CurrentWave);
        _timer?.Start();
    }

    public void AdvanceWave()
    {
        if (_disposed || CurrentWave == ScadaBootHydrationWave.ONLINE)
        {
            return;
        }

        if (CurrentWave == ScadaBootHydrationWave.STANDBY)
        {
            Begin();
            return;
        }

        CurrentWave = (ScadaBootHydrationWave)((int)CurrentWave + 1);
        WaveChanged?.Invoke(CurrentWave);

        if (CurrentWave >= ScadaBootHydrationWave.ONLINE)
        {
            FinishOnline();
        }
    }

    public void Skip()
    {
        if (_disposed || CurrentWave == ScadaBootHydrationWave.ONLINE)
        {
            return;
        }

        CurrentWave = ScadaBootHydrationWave.ONLINE;
        WaveChanged?.Invoke(CurrentWave);
        FinishOnline();
    }

    private void FinishOnline()
    {
        _timer?.Stop();
        if (_resumeRunningOnComplete && !_session.IsStandbyMode)
        {
            _session.SetPaused(false);
        }
        Completed?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer?.Stop();
    }
}
