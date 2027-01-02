using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;

namespace WindPark.Adapters.Session;

/// <summary>
/// Thread-safe, bounded per-sensor alert history index.
/// Maintains a running total count of alerts attributed to each canonical sensor plus up to
/// MaxAlertsPerSensor recent chronological records (newest-first) while strictly enforcing
/// the Chaos Visibility Firewall.
/// </summary>
public sealed class SensorAlertHistoryStore
{
    public const int MaxAlertsPerSensor = 50;
    private static readonly IReadOnlyDictionary<string, int> EmptyTotalCounts =
        new Dictionary<string, int>(0, StringComparer.OrdinalIgnoreCase);

    private readonly object _lock = new();
    private readonly Dictionary<string, SensorAlertBucket> _buckets = new(StringComparer.OrdinalIgnoreCase);

    private sealed class SensorAlertBucket
    {
        public int TotalCount;
        public readonly List<SensorAlertRecord> Recent = new();
    }

    public void RecordEvent(EventEnvelope ev, int dayNumber, int minuteOfDay)
    {
        // Strict Chaos Visibility Firewall — only player-visible non-Chaos SCADA events are indexed.
        if (ev.SourceEngine == EngineId.CHAOS_ENGINE || ev.Visibility != EventVisibility.PLAYER_SCADA)
        {
            return;
        }

        var sensorIds = ResolveSensorIdsForEvent(ev);
        if (sensorIds.Count == 0)
        {
            return;
        }

        string code = !string.IsNullOrWhiteSpace(ev.AlarmCode)
            ? ev.AlarmCode
            : (ev.Notice is not null ? ev.Notice.NoticeTag.ToString() : "EVT-000");
        string source = ev.Metadata is not null
            && ev.Metadata.TryGetValue("sensorSource", out var src)
            && !string.IsNullOrWhiteSpace(src)
                ? src
                : ev.SourceEngine.ToString();
        string? controllerId = !string.IsNullOrWhiteSpace(ev.Alert?.ControllerModuleId)
            ? ev.Alert!.ControllerModuleId!.Trim()
            : (ev.Metadata is not null && ev.Metadata.TryGetValue("controllerModuleId", out var ctrl) && !string.IsNullOrWhiteSpace(ctrl)
                ? ctrl.Trim()
                : null);
        string? workOrderId = ev.Metadata is not null && ev.Metadata.TryGetValue("workOrderId", out var wo) && !string.IsNullOrWhiteSpace(wo)
            ? wo.Trim()
            : null;
        string? readingDisplay = ev.Metadata is not null && ev.Metadata.TryGetValue("readingDisplay", out var rdg) && !string.IsNullOrWhiteSpace(rdg)
            ? rdg.Trim()
            : null;
        bool isLoto = (ev.Alert?.IsLoto ?? false)
            || (ev.Metadata is not null
                && ev.Metadata.TryGetValue("isLoto", out var lotoFlag)
                && string.Equals(lotoFlag, "true", StringComparison.OrdinalIgnoreCase));
        string renderedSummary = Catalog.MessageCatalog.Default.FormatSummary(ev);

        var record = new SensorAlertRecord(
            EventId: ev.EventId,
            Tick: ev.Tick,
            DayNumber: Math.Max(1, dayNumber),
            MinuteOfDay: Math.Clamp(minuteOfDay, 0, 1439),
            AlarmCode: code,
            Severity: ev.Severity,
            Summary: renderedSummary,
            SensorSource: source,
            HostEntityId: ev.TargetEntityId,
            ControllerModuleId: controllerId,
            WorkOrderId: workOrderId,
            ReadingDisplay: readingDisplay,
            IsLoto: isLoto);

        lock (_lock)
        {
            foreach (string sensorId in sensorIds)
            {
                if (!_buckets.TryGetValue(sensorId, out var bucket))
                {
                    bucket = new SensorAlertBucket();
                    _buckets[sensorId] = bucket;
                }

                // Prevent duplicate counting if the same EventId is ever replayed.
                if (bucket.Recent.Any(r => string.Equals(r.EventId, record.EventId, StringComparison.Ordinal)))
                {
                    continue;
                }

                bucket.TotalCount++;
                bucket.Recent.Insert(0, record);
                if (bucket.Recent.Count > MaxAlertsPerSensor)
                {
                    bucket.Recent.RemoveRange(MaxAlertsPerSensor, bucket.Recent.Count - MaxAlertsPerSensor);
                }
            }
        }
    }

    public SensorAlertHistorySummary GetHistory(string sensorId)
    {
        string canonical = ScadaSensorStatusBuilder.NormalizeSensorId(sensorId);
        lock (_lock)
        {
            if (!_buckets.TryGetValue(canonical, out var bucket))
            {
                return new SensorAlertHistorySummary(canonical, 0, Array.Empty<SensorAlertRecord>());
            }

            return new SensorAlertHistorySummary(canonical, bucket.TotalCount, bucket.Recent.ToList());
        }
    }

    public bool RemoveEventById(string? eventId)
    {
        if (string.IsNullOrWhiteSpace(eventId))
        {
            return false;
        }

        bool removedAny = false;
        lock (_lock)
        {
            foreach (var bucket in _buckets.Values)
            {
                int removed = bucket.Recent.RemoveAll(r => string.Equals(r.EventId, eventId, StringComparison.Ordinal));
                if (removed > 0)
                {
                    bucket.TotalCount = Math.Max(bucket.Recent.Count, bucket.TotalCount - removed);
                    removedAny = true;
                }
            }
        }

        return removedAny;
    }

    public IReadOnlyDictionary<string, int> GetTotalAlertCounts()
    {
        lock (_lock)
        {
            if (_buckets.Count == 0)
            {
                return EmptyTotalCounts;
            }

            var counts = new Dictionary<string, int>(_buckets.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var kv in _buckets)
            {
                if (kv.Value.TotalCount > 0)
                {
                    counts[kv.Key] = kv.Value.TotalCount;
                }
            }

            return counts.Count == 0 ? EmptyTotalCounts : counts;
        }
    }

    public Dictionary<string, SensorAlertHistorySummary> ExportState()
    {
        lock (_lock)
        {
            var copy = new Dictionary<string, SensorAlertHistorySummary>(_buckets.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var kv in _buckets)
            {
                copy[kv.Key] = new SensorAlertHistorySummary(kv.Key, kv.Value.TotalCount, kv.Value.Recent.ToList());
            }
            return copy;
        }
    }

    public void RestoreState(IReadOnlyDictionary<string, SensorAlertHistorySummary>? data)
    {
        lock (_lock)
        {
            _buckets.Clear();
            if (data is null) return;
            foreach (var kv in data)
            {
                var bucket = new SensorAlertBucket { TotalCount = Math.Max(0, kv.Value.TotalAlertCount) };
                if (kv.Value.RecentAlerts is not null)
                {
                    foreach (var r in kv.Value.RecentAlerts.Take(MaxAlertsPerSensor))
                    {
                        bucket.Recent.Add(r);
                    }
                }
                _buckets[kv.Key] = bucket;
            }
        }
    }

    public static IReadOnlyList<string> ResolveSensorIdsForEvent(EventEnvelope ev)
    {
        var result = new List<string>(2);

        if (!string.IsNullOrWhiteSpace(ev.Alert?.SensorId))
        {
            result.Add(ScadaSensorStatusBuilder.NormalizeSensorId(ev.Alert!.SensorId!.Trim()));
            return result;
        }

        if (ev.Metadata is not null
            && ev.Metadata.TryGetValue(EventMetadataKeys.SensorId, out var explicitId)
            && !string.IsNullOrWhiteSpace(explicitId))
        {
            result.Add(ScadaSensorStatusBuilder.NormalizeSensorId(explicitId.Trim()));
            return result;
        }

        string code = ev.AlarmCode ?? string.Empty;
        string target = ev.TargetEntityId ?? string.Empty;

        // 1. Authoritative declarative lookup against 1:1 Tier-4 SensorDescriptor OemAlerts (single source of truth).
        if (SensorOemAlertCatalog.TryResolveSensorIdsByAlarmCode(code, target, out var oemSensorIds))
        {
            return oemSensorIds;
        }

        // 2. Prefix / multi-sensor operational fallbacks not bound to a single OEM alert code
        // (SEC-101, SEC-102, SEC-210, SEC-901, SEC-902, POL-* are intentionally excluded as Non-Sensor Operational Events).
        bool isTurbine = target.StartsWith("TUR-", StringComparison.OrdinalIgnoreCase);
        if (isTurbine)
        {
            if (code.StartsWith("GEAR-2", StringComparison.OrdinalIgnoreCase)
                || code.StartsWith("GEAR-4", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(TurbineSensorIds.For(target).OilLvl);
            }
            else if (code.Equals("ROTOR-501", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(TurbineSensorIds.For(target).GearSpd);
            }
            else if (code.Equals("THERM-203", StringComparison.OrdinalIgnoreCase)
                || code.Equals("YAW-201", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(TurbineSensorIds.For(target).NacEnv);
            }
            else if (code.StartsWith("THERM-", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(TurbineSensorIds.For(target).StatRtd);
            }
            else if (code.StartsWith("CONV-", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(TurbineSensorIds.For(target).ConvTmp);
            }
            else if (code.StartsWith("PITCH-", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(TurbineSensorIds.For(target).PitchResv);
            }
            else if (code.StartsWith("GEAR-5", StringComparison.OrdinalIgnoreCase)
                || code.StartsWith("VIB-", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(TurbineSensorIds.For(target).CmsVib);
            }
            else if (code.StartsWith("ELEC-", StringComparison.OrdinalIgnoreCase)
                || code.StartsWith("SYS-", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(TurbineSensorIds.For(target).GndIed);
            }
            else if (code.StartsWith("FIRE-", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(TurbineSensorIds.For(target).SmokeOpt);
            }
            else if (code.StartsWith("LOTO-", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(TurbineSensorIds.For(target).LotoSw);
            }
            else if (code.StartsWith("MOIST-", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(TurbineSensorIds.For(target).MoistPrb);
            }
            else if (code.StartsWith("YAW-", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(TurbineSensorIds.For(target).YawTwist);
            }
            else if (code.StartsWith("LPS-", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(TurbineSensorIds.For(target).LpsMon);
            }
            else if (code.StartsWith("ACOUST-", StringComparison.OrdinalIgnoreCase)
                || code.StartsWith("NOISE-", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(TurbineSensorIds.For(target).RotorAcoust);
            }
            else if (code.StartsWith("GEN-", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(TurbineSensorIds.For(target).StatRtd);
                result.Add(TurbineSensorIds.For(target).GenCool);
            }
        }
        else if (code.Equals("WX-101", StringComparison.OrdinalIgnoreCase)
            || code.Equals("WX-102", StringComparison.OrdinalIgnoreCase)
            || code.Equals("WX-201", StringComparison.OrdinalIgnoreCase)
            || code.Equals("WX-402", StringComparison.OrdinalIgnoreCase))
        {
            result.Add(WeatherSensorIds.Met1Rain);
        }
        else if (code.StartsWith("BESS-", StringComparison.OrdinalIgnoreCase))
        {
            result.Add(PlantSensorIds.BesSysSoc);
        }

        return result;
    }
}
