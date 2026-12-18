using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;

namespace WindPark.Adapters.Session;

/// <summary>
/// Compact, bounded per-sensor telemetry history ring buffer kept in the adapter layer.
/// Stores at most MaxSamplesPerSensor (64) downsampled float readings per sensor
/// (1 sample every SampleIntervalTicks = 15 simulated minutes -> ~16 game hours)
/// so memory footprint stays under ~60 KB even across multi-month fast-forward runs.
/// </summary>
public sealed class SensorHistoryStore
{
    public const int MaxSamplesPerSensor = 64;
    public const int SampleIntervalTicks = 15;

    private readonly object _lock = new();
    private readonly Dictionary<string, List<SensorHistoryPoint>> _series = new(StringComparer.OrdinalIgnoreCase);
    private long _lastRecordedSampleTick = -SampleIntervalTicks;

    public void RecordSnapshot(ScadaSnapshot snapshot)
    {
        bool shouldAppendNewBucket = snapshot.Tick == 0 || (snapshot.Tick - _lastRecordedSampleTick) >= SampleIntervalTicks;
        var allSensors = ScadaSensorStatusBuilder.BuildAllSensors(snapshot);
        int day = Math.Max(1, snapshot.WeatherSite.DayNumber);
        int min = Math.Clamp(snapshot.WeatherSite.MinuteOfDay, 0, 1439);

        lock (_lock)
        {
            if (shouldAppendNewBucket)
            {
                _lastRecordedSampleTick = snapshot.Tick;
            }

            foreach (var sensor in allSensors)
            {
                if (!_series.TryGetValue(sensor.SensorId, out var list))
                {
                    list = new List<SensorHistoryPoint>(MaxSamplesPerSensor);
                    _series[sensor.SensorId] = list;
                }

                var point = new SensorHistoryPoint(
                    Tick: snapshot.Tick,
                    DayNumber: day,
                    MinuteOfDay: min,
                    Value: (float)sensor.CurrentNumericValue);

                if (shouldAppendNewBucket || list.Count == 0)
                {
                    list.Add(point);
                    if (list.Count > MaxSamplesPerSensor)
                    {
                        list.RemoveAt(0);
                    }
                }
                else
                {
                    // Keep the most recent bucket live between 15-minute intervals without growing memory!
                    list[^1] = point;
                }
            }
        }
    }

    public IReadOnlyList<SensorHistoryPoint> GetHistory(string sensorId)
    {
        if (string.IsNullOrWhiteSpace(sensorId))
        {
            return Array.Empty<SensorHistoryPoint>();
        }

        string canonical = ScadaSensorStatusBuilder.NormalizeSensorId(sensorId);
        lock (_lock)
        {
            return _series.TryGetValue(canonical, out var list)
                ? list.ToArray()
                : Array.Empty<SensorHistoryPoint>();
        }
    }

    public Dictionary<string, List<SensorHistoryPoint>> ExportState()
    {
        lock (_lock)
        {
            var copy = new Dictionary<string, List<SensorHistoryPoint>>(_series.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var kv in _series)
            {
                copy[kv.Key] = new List<SensorHistoryPoint>(kv.Value);
            }
            return copy;
        }
    }

    public void RestoreState(IReadOnlyDictionary<string, List<SensorHistoryPoint>>? data, long currentTick)
    {
        lock (_lock)
        {
            _series.Clear();
            _lastRecordedSampleTick = currentTick;
            if (data is null) return;
            foreach (var kv in data)
            {
                var trimmed = kv.Value.Count > MaxSamplesPerSensor
                    ? kv.Value.GetRange(kv.Value.Count - MaxSamplesPerSensor, MaxSamplesPerSensor)
                    : new List<SensorHistoryPoint>(kv.Value);
                _series[kv.Key] = trimmed;
            }
        }
    }
}
