using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;

namespace WindPark.Adapters.Session;

/// <summary>
/// Compact, bounded per-sensor telemetry history O(1) circular ring buffer kept in the adapter layer.
/// Supports configurable per-sensor deterministic sampling intervals (1m, 5m, 15m, 30m, 1h, 4h)
/// strictly capped at MaxSamplesPerSensor (64) points, storing <see cref="float.NaN"/> for unknown
/// readings during COMMS_LOSS / TIMEOUT / HW FAULT / REBOOTING.
/// </summary>
public sealed class SensorHistoryStore
{
    public const int MaxSamplesPerSensor = 64;
    public const int SampleIntervalTicks = 15;

    public static readonly int[] AllowedSampleIntervalsTicks = [1, 5, 15, 30, 60, 240];

    private sealed class RingBuffer
    {
        public readonly SensorHistoryPoint[] Items = new SensorHistoryPoint[MaxSamplesPerSensor];
        public int Head;
        public int Count;
        public long LastBucketTick = long.MinValue;

        public void AddOrReplaceTail(in SensorHistoryPoint point, bool appendNewBucket)
        {
            if (appendNewBucket || Count == 0)
            {
                if (Count < MaxSamplesPerSensor)
                {
                    int idx = (Head + Count) % MaxSamplesPerSensor;
                    Items[idx] = point;
                    Count++;
                }
                else
                {
                    Items[Head] = point;
                    Head = (Head + 1) % MaxSamplesPerSensor;
                }
                LastBucketTick = point.Tick;
            }
            else
            {
                int tailIdx = (Head + Count - 1) % MaxSamplesPerSensor;
                Items[tailIdx] = point;
            }
        }

        public void Clear()
        {
            Head = 0;
            Count = 0;
            LastBucketTick = long.MinValue;
        }

        public SensorHistoryPoint[] ToArray()
        {
            if (Count == 0) return Array.Empty<SensorHistoryPoint>();
            var arr = new SensorHistoryPoint[Count];
            for (int i = 0; i < Count; i++)
            {
                arr[i] = Items[(Head + i) % MaxSamplesPerSensor];
            }
            return arr;
        }

        public List<SensorHistoryPoint> ToList()
        {
            var list = new List<SensorHistoryPoint>(Count);
            for (int i = 0; i < Count; i++)
            {
                list.Add(Items[(Head + i) % MaxSamplesPerSensor]);
            }
            return list;
        }
    }

    private readonly object _lock = new();
    private readonly Dictionary<string, RingBuffer> _series = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _intervalOverrides = new(StringComparer.OrdinalIgnoreCase);

    public static int NormalizeSampleIntervalTicks(int intervalTicks)
    {
        for (int i = 0; i < AllowedSampleIntervalsTicks.Length; i++)
        {
            if (AllowedSampleIntervalsTicks[i] == intervalTicks)
            {
                return intervalTicks;
            }
        }
        return SampleIntervalTicks;
    }

    public int GetSampleIntervalTicks(string sensorId, int defaultIntervalTicks = SampleIntervalTicks)
    {
        if (string.IsNullOrWhiteSpace(sensorId))
        {
            return NormalizeSampleIntervalTicks(defaultIntervalTicks);
        }

        string canonical = ScadaSensorStatusBuilder.NormalizeSensorId(sensorId);
        lock (_lock)
        {
            if (_intervalOverrides.TryGetValue(canonical, out int custom))
            {
                return NormalizeSampleIntervalTicks(custom);
            }
        }
        return NormalizeSampleIntervalTicks(defaultIntervalTicks);
    }

    public bool SetSampleIntervalTicks(string sensorId, int intervalTicks, ScadaSnapshot? liveSnapshot = null)
    {
        if (string.IsNullOrWhiteSpace(sensorId)) return false;
        int normalized = NormalizeSampleIntervalTicks(intervalTicks);
        string canonical = ScadaSensorStatusBuilder.NormalizeSensorId(sensorId);

        lock (_lock)
        {
            _intervalOverrides[canonical] = normalized;
            if (_series.TryGetValue(canonical, out var buf))
            {
                buf.Clear();
            }
            else
            {
                _series[canonical] = new RingBuffer();
            }
        }

        if (liveSnapshot is not null)
        {
            SeedLiveSample(canonical, liveSnapshot);
        }
        return true;
    }

    public void ClearHistory(string sensorId, ScadaSnapshot? liveSnapshot = null)
    {
        if (string.IsNullOrWhiteSpace(sensorId)) return;
        string canonical = ScadaSensorStatusBuilder.NormalizeSensorId(sensorId);

        lock (_lock)
        {
            if (_series.TryGetValue(canonical, out var buf))
            {
                buf.Clear();
            }
        }

        if (liveSnapshot is not null)
        {
            SeedLiveSample(canonical, liveSnapshot);
        }
    }

    private void SeedLiveSample(string canonicalSensorId, ScadaSnapshot snapshot)
    {
        if (!ScadaSensorStatusBuilder.TryBuildSingleSensor(snapshot, canonicalSensorId, out var sensor) || sensor is null)
        {
            return;
        }

        float val = IsSensorReadingUnavailable(sensor) ? float.NaN : (float)sensor.CurrentNumericValue;
        var point = new SensorHistoryPoint(
            Tick: snapshot.Tick,
            DayNumber: Math.Max(1, snapshot.WeatherSite.DayNumber),
            MinuteOfDay: Math.Clamp(snapshot.WeatherSite.MinuteOfDay, 0, 1439),
            Value: val);

        lock (_lock)
        {
            if (!_series.TryGetValue(canonicalSensorId, out var buf))
            {
                buf = new RingBuffer();
                _series[canonicalSensorId] = buf;
            }
            buf.AddOrReplaceTail(in point, appendNewBucket: true);
        }
    }

    public static bool IsSensorReadingUnavailable(ScadaSensorStatusItem sensor) =>
        sensor.HealthLevel == ScadaSensorHealthLevel.COMMS_LOSS
        || sensor.RebootTicksRemaining > 0
        || sensor.HardwareFaultActive
        || sensor.SoftGlitchActive
        || !double.IsFinite(sensor.CurrentNumericValue);

    public void RecordSnapshot(ScadaSnapshot snapshot)
    {
        if (snapshot is null) return;
        long tick = snapshot.Tick;
        int day = Math.Max(1, snapshot.WeatherSite.DayNumber);
        int min = Math.Clamp(snapshot.WeatherSite.MinuteOfDay, 0, 1439);

        lock (_lock)
        {
            ScadaSensorStatusBuilder.SampleNumericReadings(
                snapshot,
                shouldSample: (sensorId, defaultIntervalTicks) =>
                {
                    if (!_series.TryGetValue(sensorId, out var buf) || buf.Count == 0)
                    {
                        return true;
                    }
                    int interval = _intervalOverrides.TryGetValue(sensorId, out int custom)
                        ? NormalizeSampleIntervalTicks(custom)
                        : NormalizeSampleIntervalTicks(defaultIntervalTicks);
                    return tick == 0 || (tick - buf.LastBucketTick) >= interval;
                },
                onSample: (sensorId, value) =>
                {
                    if (!_series.TryGetValue(sensorId, out var buf))
                    {
                        buf = new RingBuffer();
                        _series[sensorId] = buf;
                    }
                    var point = new SensorHistoryPoint(tick, day, min, float.IsFinite(value) ? value : float.NaN);
                    buf.AddOrReplaceTail(in point, appendNewBucket: true);
                });
        }
    }

    public IReadOnlyList<SensorHistoryPoint> GetHistory(string sensorId, ScadaSnapshot? liveSnapshot = null)
    {
        if (string.IsNullOrWhiteSpace(sensorId))
        {
            return Array.Empty<SensorHistoryPoint>();
        }

        string canonical = ScadaSensorStatusBuilder.NormalizeSensorId(sensorId);
        SensorHistoryPoint[] basePoints;
        int effectiveInterval = SampleIntervalTicks;
        long lastBucketTick = long.MinValue;
        bool hasOverride;
        lock (_lock)
        {
            basePoints = _series.TryGetValue(canonical, out var buf)
                ? buf.ToArray()
                : Array.Empty<SensorHistoryPoint>();
            if (buf is not null)
            {
                lastBucketTick = buf.LastBucketTick;
            }
            hasOverride = _intervalOverrides.TryGetValue(canonical, out int custom);
            if (hasOverride)
            {
                effectiveInterval = NormalizeSampleIntervalTicks(custom);
            }
        }

        if (liveSnapshot is not null
            && ScadaSensorStatusBuilder.TryBuildSingleSensor(liveSnapshot, canonical, out var liveSensor)
            && liveSensor is not null)
        {
            float liveVal = IsSensorReadingUnavailable(liveSensor) ? float.NaN : (float)liveSensor.CurrentNumericValue;
            var livePt = new SensorHistoryPoint(
                Tick: liveSnapshot.Tick,
                DayNumber: Math.Max(1, liveSnapshot.WeatherSite.DayNumber),
                MinuteOfDay: Math.Clamp(liveSnapshot.WeatherSite.MinuteOfDay, 0, 1439),
                Value: liveVal);

            if (basePoints.Length == 0)
            {
                return [livePt];
            }

            if (liveSnapshot.Tick > basePoints[^1].Tick)
            {
                int interval = Math.Max(1, hasOverride ? effectiveInterval : liveSensor.DefaultSampleIntervalTicks);
                if (liveSnapshot.Tick - lastBucketTick >= interval && basePoints.Length < MaxSamplesPerSensor)
                {
                    var expanded = new SensorHistoryPoint[basePoints.Length + 1];
                    Array.Copy(basePoints, expanded, basePoints.Length);
                    expanded[^1] = livePt;
                    return expanded;
                }
                basePoints[^1] = livePt;
            }
        }

        return basePoints;
    }

    public Dictionary<string, List<SensorHistoryPoint>> ExportState()
    {
        lock (_lock)
        {
            var copy = new Dictionary<string, List<SensorHistoryPoint>>(_series.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var kv in _series)
            {
                copy[kv.Key] = kv.Value.ToList();
            }
            return copy;
        }
    }

    public Dictionary<string, int> ExportSampleIntervals()
    {
        lock (_lock)
        {
            return new Dictionary<string, int>(_intervalOverrides, StringComparer.OrdinalIgnoreCase);
        }
    }

    public void RestoreState(
        IReadOnlyDictionary<string, List<SensorHistoryPoint>>? data,
        long currentTick,
        IReadOnlyDictionary<string, int>? sampleIntervals = null)
    {
        lock (_lock)
        {
            _series.Clear();
            _intervalOverrides.Clear();

            if (sampleIntervals is not null)
            {
                foreach (var kv in sampleIntervals)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Key))
                    {
                        _intervalOverrides[kv.Key] = NormalizeSampleIntervalTicks(kv.Value);
                    }
                }
            }

            if (data is null) return;
            foreach (var kv in data)
            {
                var buf = new RingBuffer();
                var list = kv.Value;
                if (list is { Count: > 0 })
                {
                    int start = Math.Max(0, list.Count - MaxSamplesPerSensor);
                    for (int i = start; i < list.Count; i++)
                    {
                        var pt = list[i];
                        buf.AddOrReplaceTail(in pt, appendNewBucket: true);
                    }
                    if (buf.LastBucketTick == long.MinValue)
                    {
                        buf.LastBucketTick = currentTick;
                    }
                }
                _series[kv.Key] = buf;
            }
        }
    }
}
