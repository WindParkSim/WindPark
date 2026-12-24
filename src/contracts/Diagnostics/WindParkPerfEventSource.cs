using System.Diagnostics;
using System.Diagnostics.Tracing;
using WindPark.Contracts.Common;

namespace WindPark.Contracts.Diagnostics;

/// <summary>
/// Bounded timing counter buckets emitted by <see cref="WindParkPerfEventSource"/>.
/// </summary>
public enum WindParkPerfMetric
{
    TickTotalMs = 0,
    EngineWeatherMs = 1,
    EngineChaosMs = 2,
    EngineTurbineMs = 3,
    EngineWorkMs = 4,
    EnginePlantMs = 5,
    SnapshotProjectMs = 6,
    SensorBuilderMs = 7,
    TimerMainDiagramMs = 8,
    TimerMimicAnimMs = 9,
    TimerAudioCadenceMs = 10,
    UiRenderFrameMs = 11,
    UiDispatcherLagMs = 12,
    UiRefreshMainMs = 13,
    UiRefreshMimicMs = 14,
    UiRefreshTurbineDetailMs = 15,
    UiRefreshSensorDetailMs = 16,
    UiRefreshOtherConsolesMs = 17
}

/// <summary>
/// Live session and ring-buffer gauge snapshot sampled only when an external EventPipe profiler
/// (such as <c>dotnet-counters</c>) is attached to <c>WindPark-Perf</c>.
/// </summary>
public readonly record struct SessionPerfGaugeSnapshot(
    int SpeedMultiplier,
    int IsPaused,
    long Tick,
    int ActiveTurbines,
    int ActiveSensors,
    int ActiveControllers,
    int ActiveAlarms,
    int OpenWorkOrders,
    int HistorianSamples,
    int OpLogEntries);

/// <summary>
/// Developer-only, zero-overhead-when-inactive <see cref="EventSource"/> exposing WindPark runtime
/// timing <see cref="EventCounter"/> buckets and session <see cref="PollingCounter"/> gauges over
/// standard .NET EventPipe (<c>WindPark-Perf</c>).
/// </summary>
[EventSource(Name = ProviderName)]
public sealed class WindParkPerfEventSource : EventSource
{
    public const string ProviderName = "WindPark-Perf";

    public static readonly WindParkPerfEventSource Log = new();

    private readonly EventCounter[] _metricCounters = new EventCounter[18];
    private readonly PollingCounter[] _pollingCounters = new PollingCounter[11];
    private readonly object _gaugeLock = new();

    private Func<SessionPerfGaugeSnapshot>? _sessionGaugeProvider;
    private SessionPerfGaugeSnapshot _cachedGauges;
    private long _cachedGaugeTimestamp;
    private volatile bool _isProfilingActive;
    private int _openConsoleWindows;

    private WindParkPerfEventSource()
        : base(ProviderName)
    {
        InitializeCounters();
    }

    private WindParkPerfEventSource(string uniqueEventSourceName)
        : base(uniqueEventSourceName)
    {
        InitializeCounters();
    }

    /// <summary>
    /// Creates an isolated EventSource instance with a unique provider name for deterministic unit tests.
    /// </summary>
    public static WindParkPerfEventSource CreateForTesting(string uniqueEventSourceName)
    {
        if (string.IsNullOrWhiteSpace(uniqueEventSourceName))
        {
            throw new ArgumentException("Provider name must be non-empty.", nameof(uniqueEventSourceName));
        }

        return new WindParkPerfEventSource(uniqueEventSourceName);
    }

    /// <summary>
    /// True only while an EventPipe listener (e.g., <c>dotnet-counters</c>) is actively subscribed.
    /// Steady-state cost when unattached is a single volatile boolean read with zero allocations.
    /// </summary>
    public bool IsProfilingActive => _isProfilingActive || IsEnabled();

    /// <summary>
    /// Current count of open secondary SCADA operational console windows.
    /// </summary>
    public int OpenConsoleWindowCount => Volatile.Read(ref _openConsoleWindows);

    /// <summary>
    /// Fired when an external EventPipe listener attaches (<c>true</c>) or detaches (<c>false</c>),
    /// enabling dynamic attach/detach of WPF render-frame and Dispatcher lag sampling.
    /// </summary>
    public event Action<bool>? ProfilingStateChanged;

    public static WindParkPerfMetric? MapEngineMetric(EngineId engineId) => engineId switch
    {
        EngineId.WEATHER_SITE => WindParkPerfMetric.EngineWeatherMs,
        EngineId.CHAOS_ENGINE => WindParkPerfMetric.EngineChaosMs,
        EngineId.TURBINE_SUBSYSTEMS => WindParkPerfMetric.EngineTurbineMs,
        EngineId.WORK_FLEET_EMERGENCY => WindParkPerfMetric.EngineWorkMs,
        EngineId.PLANT_BESS_GRID => WindParkPerfMetric.EnginePlantMs,
        _ => null
    };

    public PerfScope BeginScope(WindParkPerfMetric metric)
    {
        if (!IsProfilingActive)
        {
            return default;
        }

        return new PerfScope(this, metric, Stopwatch.GetTimestamp());
    }

    public void RecordMetric(WindParkPerfMetric metric, double elapsedMs)
    {
        if (!IsProfilingActive)
        {
            return;
        }

        int index = (int)metric;
        if ((uint)index < (uint)_metricCounters.Length)
        {
            _metricCounters[index]?.WriteMetric(elapsedMs);
        }
    }

    public void RecordEngineTickMs(EngineId engineId, double elapsedMs)
    {
        if (!IsProfilingActive)
        {
            return;
        }

        var mapped = MapEngineMetric(engineId);
        if (mapped.HasValue)
        {
            RecordMetric(mapped.Value, elapsedMs);
        }
    }

    public void TrackConsoleWindowOpen() => Interlocked.Increment(ref _openConsoleWindows);

    public void TrackConsoleWindowClosed()
    {
        while (true)
        {
            int current = Volatile.Read(ref _openConsoleWindows);
            if (current <= 0)
            {
                return;
            }

            if (Interlocked.CompareExchange(ref _openConsoleWindows, current - 1, current) == current)
            {
                return;
            }
        }
    }

    public IDisposable RegisterSessionGaugeProvider(Func<SessionPerfGaugeSnapshot> provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        lock (_gaugeLock)
        {
            _sessionGaugeProvider = provider;
            _cachedGaugeTimestamp = 0;
        }

        return new GaugeRegistration(this, provider);
    }

    protected override void OnEventCommand(EventCommandEventArgs command)
    {
        if (command.Command == EventCommand.Enable)
        {
            SetProfilingActive(true);
        }
        else if (command.Command == EventCommand.Disable)
        {
            SetProfilingActive(false);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            for (int i = 0; i < _metricCounters.Length; i++)
            {
                _metricCounters[i]?.Dispose();
            }

            for (int i = 0; i < _pollingCounters.Length; i++)
            {
                _pollingCounters[i]?.Dispose();
            }
        }

        base.Dispose(disposing);
    }

    private void SetProfilingActive(bool active)
    {
        bool previous = _isProfilingActive;
        _isProfilingActive = active;
        if (previous != active)
        {
            ProfilingStateChanged?.Invoke(active);
        }
    }

    private SessionPerfGaugeSnapshot SampleSessionGauges()
    {
        long now = Stopwatch.GetTimestamp();
        Func<SessionPerfGaugeSnapshot>? provider;
        lock (_gaugeLock)
        {
            provider = _sessionGaugeProvider;
            if (provider is null)
            {
                return default;
            }

            if (_cachedGaugeTimestamp != 0 && Stopwatch.GetElapsedTime(_cachedGaugeTimestamp, now).TotalMilliseconds < 200.0)
            {
                return _cachedGauges;
            }
        }

        SessionPerfGaugeSnapshot snapshot;
        try
        {
            snapshot = provider();
        }
        catch
        {
            return default;
        }

        lock (_gaugeLock)
        {
            if (ReferenceEquals(_sessionGaugeProvider, provider))
            {
                _cachedGauges = snapshot;
                _cachedGaugeTimestamp = now;
            }
        }

        return snapshot;
    }

    private void UnregisterSessionGaugeProvider(Func<SessionPerfGaugeSnapshot> provider)
    {
        lock (_gaugeLock)
        {
            if (ReferenceEquals(_sessionGaugeProvider, provider))
            {
                _sessionGaugeProvider = null;
                _cachedGauges = default;
                _cachedGaugeTimestamp = 0;
            }
        }
    }

    private void InitializeCounters()
    {
        _metricCounters[(int)WindParkPerfMetric.TickTotalMs] = CreateMsCounter("tick-total-ms");
        _metricCounters[(int)WindParkPerfMetric.EngineWeatherMs] = CreateMsCounter("engine-weather-ms");
        _metricCounters[(int)WindParkPerfMetric.EngineChaosMs] = CreateMsCounter("engine-chaos-ms");
        _metricCounters[(int)WindParkPerfMetric.EngineTurbineMs] = CreateMsCounter("engine-turbine-ms");
        _metricCounters[(int)WindParkPerfMetric.EngineWorkMs] = CreateMsCounter("engine-work-ms");
        _metricCounters[(int)WindParkPerfMetric.EnginePlantMs] = CreateMsCounter("engine-plant-ms");
        _metricCounters[(int)WindParkPerfMetric.SnapshotProjectMs] = CreateMsCounter("snapshot-project-ms");
        _metricCounters[(int)WindParkPerfMetric.SensorBuilderMs] = CreateMsCounter("sensor-builder-ms");
        _metricCounters[(int)WindParkPerfMetric.TimerMainDiagramMs] = CreateMsCounter("timer-main-diagram-ms");
        _metricCounters[(int)WindParkPerfMetric.TimerMimicAnimMs] = CreateMsCounter("timer-mimic-anim-ms");
        _metricCounters[(int)WindParkPerfMetric.TimerAudioCadenceMs] = CreateMsCounter("timer-audio-cadence-ms");
        _metricCounters[(int)WindParkPerfMetric.UiRenderFrameMs] = CreateMsCounter("ui-render-frame-ms");
        _metricCounters[(int)WindParkPerfMetric.UiDispatcherLagMs] = CreateMsCounter("ui-dispatcher-lag-ms");
        _metricCounters[(int)WindParkPerfMetric.UiRefreshMainMs] = CreateMsCounter("ui-refresh-main-ms");
        _metricCounters[(int)WindParkPerfMetric.UiRefreshMimicMs] = CreateMsCounter("ui-refresh-mimic-ms");
        _metricCounters[(int)WindParkPerfMetric.UiRefreshTurbineDetailMs] = CreateMsCounter("ui-refresh-turbine-detail-ms");
        _metricCounters[(int)WindParkPerfMetric.UiRefreshSensorDetailMs] = CreateMsCounter("ui-refresh-sensor-detail-ms");
        _metricCounters[(int)WindParkPerfMetric.UiRefreshOtherConsolesMs] = CreateMsCounter("ui-refresh-other-consoles-ms");

        _pollingCounters[0] = CreateGauge("sim-speed-multiplier", () => SampleSessionGauges().SpeedMultiplier);
        _pollingCounters[1] = CreateGauge("sim-paused", () => SampleSessionGauges().IsPaused);
        _pollingCounters[2] = CreateGauge("sim-tick", () => SampleSessionGauges().Tick);
        _pollingCounters[3] = CreateGauge("active-turbines", () => SampleSessionGauges().ActiveTurbines);
        _pollingCounters[4] = CreateGauge("active-sensors", () => SampleSessionGauges().ActiveSensors);
        _pollingCounters[5] = CreateGauge("active-controllers", () => SampleSessionGauges().ActiveControllers);
        _pollingCounters[6] = CreateGauge("active-alarms", () => SampleSessionGauges().ActiveAlarms);
        _pollingCounters[7] = CreateGauge("open-work-orders", () => SampleSessionGauges().OpenWorkOrders);
        _pollingCounters[8] = CreateGauge("open-console-windows", () => Volatile.Read(ref _openConsoleWindows));
        _pollingCounters[9] = CreateGauge("historian-samples", () => SampleSessionGauges().HistorianSamples);
        _pollingCounters[10] = CreateGauge("oplog-entries", () => SampleSessionGauges().OpLogEntries);
    }

    private EventCounter CreateMsCounter(string name) =>
        new(name, this)
        {
            DisplayName = name,
            DisplayUnits = "ms"
        };

    private PollingCounter CreateGauge(string name, Func<double> metricProvider) =>
        new(name, this, metricProvider)
        {
            DisplayName = name
        };

    /// <summary>
    /// Zero-allocation timing scope returned by <see cref="BeginScope"/>.
    /// </summary>
    public readonly struct PerfScope : IDisposable
    {
        private readonly WindParkPerfEventSource? _source;
        private readonly WindParkPerfMetric _metric;
        private readonly long _startTimestamp;

        internal PerfScope(WindParkPerfEventSource source, WindParkPerfMetric metric, long startTimestamp)
        {
            _source = source;
            _metric = metric;
            _startTimestamp = startTimestamp;
        }

        public void Dispose()
        {
            if (_source is null)
            {
                return;
            }

            double elapsedMs = Stopwatch.GetElapsedTime(_startTimestamp).TotalMilliseconds;
            _source.RecordMetric(_metric, elapsedMs);
        }
    }

    private sealed class GaugeRegistration : IDisposable
    {
        private readonly WindParkPerfEventSource _owner;
        private readonly Func<SessionPerfGaugeSnapshot> _provider;
        private int _disposed;

        public GaugeRegistration(WindParkPerfEventSource owner, Func<SessionPerfGaugeSnapshot> provider)
        {
            _owner = owner;
            _provider = provider;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _owner.UnregisterSessionGaugeProvider(_provider);
            }
        }
    }
}
