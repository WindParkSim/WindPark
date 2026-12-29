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

        string code = string.IsNullOrWhiteSpace(ev.AlarmCode) ? "EVT-000" : ev.AlarmCode;
        string source = ev.Metadata is not null
            && ev.Metadata.TryGetValue("sensorSource", out var src)
            && !string.IsNullOrWhiteSpace(src)
                ? src
                : ev.SourceEngine.ToString();
        string? controllerId = ev.Metadata is not null && ev.Metadata.TryGetValue("controllerModuleId", out var ctrl) && !string.IsNullOrWhiteSpace(ctrl)
            ? ctrl.Trim()
            : null;
        string? workOrderId = ev.Metadata is not null && ev.Metadata.TryGetValue("workOrderId", out var wo) && !string.IsNullOrWhiteSpace(wo)
            ? wo.Trim()
            : null;
        string? readingDisplay = ev.Metadata is not null && ev.Metadata.TryGetValue("readingDisplay", out var rdg) && !string.IsNullOrWhiteSpace(rdg)
            ? rdg.Trim()
            : null;
        bool isLoto = ev.Metadata is not null
            && ev.Metadata.TryGetValue("isLoto", out var lotoFlag)
            && string.Equals(lotoFlag, "true", StringComparison.OrdinalIgnoreCase);

        var record = new SensorAlertRecord(
            EventId: ev.EventId,
            Tick: ev.Tick,
            DayNumber: Math.Max(1, dayNumber),
            MinuteOfDay: Math.Clamp(minuteOfDay, 0, 1439),
            AlarmCode: code,
            Severity: ev.Severity,
            Summary: ev.Summary,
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

        if (ev.Metadata is not null
            && ev.Metadata.TryGetValue("sensorId", out var explicitId)
            && !string.IsNullOrWhiteSpace(explicitId))
        {
            result.Add(ScadaSensorStatusBuilder.NormalizeSensorId(explicitId.Trim()));
            return result;
        }

        string code = ev.AlarmCode ?? string.Empty;
        string target = ev.TargetEntityId ?? string.Empty;
        bool isTurbine = target.StartsWith("TUR-", StringComparison.OrdinalIgnoreCase);

        if (isTurbine)
        {
            if (code.Equals("GEAR-205", StringComparison.OrdinalIgnoreCase))
            {
                result.Add($"{target}-OIL-DEBRIS");
            }
            else if (code.Equals("GBX-204", StringComparison.OrdinalIgnoreCase))
            {
                result.Add($"{target}-OIL-TEMP");
            }
            else if (code.StartsWith("GEAR-2", StringComparison.OrdinalIgnoreCase)
                || code.StartsWith("GEAR-4", StringComparison.OrdinalIgnoreCase))
            {
                result.Add($"{target}-OIL-LVL");
            }
            else if (code.Equals("ROTOR-501", StringComparison.OrdinalIgnoreCase))
            {
                result.Add($"{target}-GEAR-SPD");
            }
            else if (code.StartsWith("THERM-", StringComparison.OrdinalIgnoreCase))
            {
                result.Add($"{target}-STAT-RTD");
            }
            else if (code.StartsWith("CONV-", StringComparison.OrdinalIgnoreCase))
            {
                result.Add($"{target}-CONV-TMP");
            }
            else if (code.Equals("PITCH-402", StringComparison.OrdinalIgnoreCase))
            {
                result.Add($"{target}-PITCH-ASYM");
            }
            else if (code.StartsWith("PITCH-", StringComparison.OrdinalIgnoreCase))
            {
                result.Add($"{target}-PITCH-RESV");
            }
            else if (code.Equals("ICE-201", StringComparison.OrdinalIgnoreCase)
                || code.Equals("ICE-401", StringComparison.OrdinalIgnoreCase))
            {
                result.Add($"{target}-ICE-DET");
            }
            else if (code.Equals("HTR-401", StringComparison.OrdinalIgnoreCase))
            {
                result.Add($"{target}-HEAT-RLY");
            }
            else if (code.Equals("HVAC-401", StringComparison.OrdinalIgnoreCase))
            {
                result.Add($"{target}-HVAC-RUN");
            }
            else if (code.Equals("HVAC-402", StringComparison.OrdinalIgnoreCase))
            {
                result.Add($"{target}-DAMP-POS");
            }
            else if (code.Equals("COOL-201", StringComparison.OrdinalIgnoreCase))
            {
                result.Add($"{target}-AIR-FILT");
            }
            else if (code.Equals("YAW-205", StringComparison.OrdinalIgnoreCase))
            {
                result.Add($"{target}-YAW-BATT");
            }
            else if (code.Equals("YAW-405", StringComparison.OrdinalIgnoreCase))
            {
                result.Add($"{target}-YAW-ERR");
            }
            else if (code.StartsWith("GEAR-5", StringComparison.OrdinalIgnoreCase)
                || code.StartsWith("VIB-", StringComparison.OrdinalIgnoreCase))
            {
                result.Add($"{target}-CMS-VIB");
            }
            else if (code.StartsWith("ELEC-", StringComparison.OrdinalIgnoreCase)
                || code.StartsWith("SYS-", StringComparison.OrdinalIgnoreCase))
            {
                result.Add($"{target}-GND-IED");
            }
            else if (code.StartsWith("FIRE-", StringComparison.OrdinalIgnoreCase))
            {
                result.Add($"{target}-SMOKE-OPT");
            }
            else if (code.StartsWith("LOTO-", StringComparison.OrdinalIgnoreCase))
            {
                result.Add($"{target}-LOTO-SW");
            }
            else if (code.StartsWith("MOIST-", StringComparison.OrdinalIgnoreCase))
            {
                result.Add($"{target}-MOIST-PRB");
            }
            else if (code.Equals("YAW-201", StringComparison.OrdinalIgnoreCase))
            {
                result.Add($"{target}-NAC-ENV");
            }
            else if (code.StartsWith("YAW-", StringComparison.OrdinalIgnoreCase))
            {
                result.Add($"{target}-YAW-TWIST");
            }
            else if (code.Equals("BRAKE-202", StringComparison.OrdinalIgnoreCase))
            {
                result.Add($"{target}-BRK-WEAR");
            }
            else if (code.StartsWith("LPS-", StringComparison.OrdinalIgnoreCase))
            {
                result.Add($"{target}-LPS-MON");
            }
            else if (code.StartsWith("ACOUST-", StringComparison.OrdinalIgnoreCase)
                || code.StartsWith("NOISE-", StringComparison.OrdinalIgnoreCase))
            {
                result.Add($"{target}-ROTOR-ACOUST");
            }
            else if (code.StartsWith("GEN-", StringComparison.OrdinalIgnoreCase))
            {
                result.Add($"{target}-STAT-RTD");
                result.Add($"{target}-GEN-COOL");
            }
            else if (code.Equals("SEC-208", StringComparison.OrdinalIgnoreCase)
                || code.Equals("SEC-408", StringComparison.OrdinalIgnoreCase))
            {
                result.Add($"{target}-BASE-DOOR");
            }
        }
        else
        {
            if (code.Equals("WX-101", StringComparison.OrdinalIgnoreCase)
                || code.Equals("WX-102", StringComparison.OrdinalIgnoreCase)
                || code.Equals("WX-201", StringComparison.OrdinalIgnoreCase)
                || code.Equals("WX-402", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("MET-001-RAIN");
            }
            else if (code.Equals("WX-202", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("MET-001-ANEM-90");
            }
            else if (code.Equals("WX-401", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("MET-002-LIDAR");
            }
            else if (code.Equals("WX-403", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("CLV-001-FLOOD");
            }
            else if (code.Equals("WX-204", StringComparison.OrdinalIgnoreCase)
                || code.Equals("WX-205", StringComparison.OrdinalIgnoreCase)
                || code.Equals("WX-404", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("MET-001-TEMP");
            }
            else if (code.Equals("WX-209", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("MET-001-SMOKE");
            }
            else if (code.Equals("WX-208", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("MET-001-DUST");
            }
            else if (code.Equals("BESS-201", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("BES-001-HVAC-TMP");
            }
            else if (code.Equals("BESS-401", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("BES-001-OFFGAS-H2");
            }
            else if (code.Equals("BESS-208", StringComparison.OrdinalIgnoreCase)
                || code.Equals("BESS-408", StringComparison.OrdinalIgnoreCase))
            {
                string rackHost = !string.IsNullOrWhiteSpace(ev.TargetEntityId) && ev.TargetEntityId.StartsWith("BES-1", StringComparison.OrdinalIgnoreCase)
                    ? ev.TargetEntityId.ToUpperInvariant()
                    : "BES-101";
                result.Add($"{rackHost}-CELL-HLTH");
            }
            else if (code.StartsWith("BESS-", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("BES-001-SYS-SOC");
            }
            else if (code.Equals("XFMR-201", StringComparison.OrdinalIgnoreCase)
                || code.Equals("XFMR-401", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("SUB-001-XFMR-OIL");
            }
            else if (code.Equals("XFMR-202", StringComparison.OrdinalIgnoreCase)
                || code.Equals("XFMR-402", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("SUB-001-XFMR-DGA");
            }
            else if (code.Equals("GRID-210", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("SUB-001-POI-KV");
            }
            else if (code.Equals("AUX-403", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("SUB-001-AUX-BUSV");
            }
            else if (code.Equals("AUX-401", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("GEN-001-AUX-DSL");
            }
            else if (code.Equals("AUX-402", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("GEN-001-BATT-V");
            }
            else if (code.Equals("AUX-404", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("GEN-001-DSL-HRS");
            }
            else if (code.Equals("GRID-401", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("SUB-001-POI-SYNC");
            }
            else if (code.Equals("GRID-215", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("SUB-001-POI-DLR");
            }
            // Strict 1:1 BL-024 Physical Security, Thermal Cam & Lateral OT-IDS OEM monitor attribution
            // (SEC-101, SEC-102, SEC-210, SEC-901, SEC-902, POL-* are intentionally excluded — Non-Sensor Operational Events!)
            else if (code.Equals("SEC-201", StringComparison.OrdinalIgnoreCase) || code.Equals("SEC-401", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("FNC-001-PIDS");
            }
            else if (code.Equals("SEC-202", StringComparison.OrdinalIgnoreCase) || code.Equals("SEC-402", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("FNC-002-PIDS");
            }
            else if (code.Equals("SEC-213", StringComparison.OrdinalIgnoreCase) || code.Equals("SEC-413", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("FNC-001-RADAR");
            }
            else if (code.Equals("SEC-214", StringComparison.OrdinalIgnoreCase) || code.Equals("SEC-414", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("FNC-002-RADAR");
            }
            else if (code.Equals("SEC-215", StringComparison.OrdinalIgnoreCase) || code.Equals("SEC-415", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("FNC-001-SEISMIC");
            }
            else if (code.Equals("SEC-216", StringComparison.OrdinalIgnoreCase) || code.Equals("SEC-416", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("FNC-002-SEISMIC");
            }
            else if (code.Equals("SEC-203", StringComparison.OrdinalIgnoreCase) || code.Equals("SEC-403", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("GAT-001-PACS");
            }
            else if (code.Equals("SEC-204", StringComparison.OrdinalIgnoreCase) || code.Equals("SEC-404", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("GAT-002-PACS");
            }
            else if (code.Equals("SEC-205", StringComparison.OrdinalIgnoreCase) || code.Equals("SEC-405", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("ADM-001-PACS");
            }
            else if (code.Equals("SEC-217", StringComparison.OrdinalIgnoreCase) || code.Equals("SEC-417", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("ADM-001-BIOM");
            }
            else if (code.Equals("SEC-418", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("ADM-001-GLASS");
            }
            else if (code.Equals("SEC-206", StringComparison.OrdinalIgnoreCase) || code.Equals("SEC-406", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("SUB-001-DOOR-PACS");
            }
            else if (code.Equals("SEC-211", StringComparison.OrdinalIgnoreCase) || code.Equals("SEC-411", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("SUB-001-MOT-CAM");
            }
            else if (code.Equals("THRM-201", StringComparison.OrdinalIgnoreCase) || code.Equals("THRM-401", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("SUB-001-THRM-CAM");
            }
            else if (code.Equals("SEC-207", StringComparison.OrdinalIgnoreCase) || code.Equals("SEC-407", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("BES-001-CAB-TMPR");
            }
            else if (code.Equals("SEC-212", StringComparison.OrdinalIgnoreCase) || code.Equals("SEC-412", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("BES-001-MOT-CAM");
            }
            else if (code.Equals("THRM-202", StringComparison.OrdinalIgnoreCase) || code.Equals("THRM-402", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("BES-001-THRM-CAM");
            }
            else if (code.Equals("CYB-201", StringComparison.OrdinalIgnoreCase) || code.Equals("CYB-401", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("ADM-001-OT-IDS");
            }
            else if (code.Equals("CYB-202", StringComparison.OrdinalIgnoreCase) || code.Equals("CYB-402", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("SUB-001-OT-IDS");
            }
            else if (code.Equals("CYB-203", StringComparison.OrdinalIgnoreCase) || code.Equals("CYB-403", StringComparison.OrdinalIgnoreCase))
            {
                result.Add("BES-001-OT-IDS");
            }
        }

        return result;
    }
}
