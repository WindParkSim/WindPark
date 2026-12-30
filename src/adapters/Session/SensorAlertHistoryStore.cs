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
                result.Add(TurbineSensorIds.For(target).OilDebris);
            }
            else if (code.Equals("GBX-204", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(TurbineSensorIds.For(target).OilTemp);
            }
            else if (code.StartsWith("GEAR-2", StringComparison.OrdinalIgnoreCase)
                || code.StartsWith("GEAR-4", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(TurbineSensorIds.For(target).OilLvl);
            }
            else if (code.Equals("ROTOR-501", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(TurbineSensorIds.For(target).GearSpd);
            }
            else if (code.Equals("THERM-203", StringComparison.OrdinalIgnoreCase))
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
            else if (code.Equals("PITCH-402", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(TurbineSensorIds.For(target).PitchAsym);
            }
            else if (code.StartsWith("PITCH-", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(TurbineSensorIds.For(target).PitchResv);
            }
            else if (code.Equals("ICE-201", StringComparison.OrdinalIgnoreCase)
                || code.Equals("ICE-401", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(TurbineSensorIds.For(target).IceDet);
            }
            else if (code.Equals("HTR-401", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(TurbineSensorIds.For(target).HeatRly);
            }
            else if (code.Equals("HVAC-401", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(TurbineSensorIds.For(target).HvacRun);
            }
            else if (code.Equals("HVAC-402", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(TurbineSensorIds.For(target).DampPos);
            }
            else if (code.Equals("COOL-201", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(TurbineSensorIds.For(target).AirFilt);
            }
            else if (code.Equals("YAW-205", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(TurbineSensorIds.For(target).YawBatt);
            }
            else if (code.Equals("YAW-405", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(TurbineSensorIds.For(target).YawErr);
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
            else if (code.Equals("YAW-201", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(TurbineSensorIds.For(target).NacEnv);
            }
            else if (code.StartsWith("YAW-", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(TurbineSensorIds.For(target).YawTwist);
            }
            else if (code.Equals("BRAKE-202", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(TurbineSensorIds.For(target).BrkWear);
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
            else if (code.Equals("SEC-208", StringComparison.OrdinalIgnoreCase)
                || code.Equals("SEC-408", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(TurbineSensorIds.For(target).BaseDoor);
            }
        }
        else
        {
            if (code.Equals("WX-101", StringComparison.OrdinalIgnoreCase)
                || code.Equals("WX-102", StringComparison.OrdinalIgnoreCase)
                || code.Equals("WX-201", StringComparison.OrdinalIgnoreCase)
                || code.Equals("WX-402", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(WeatherSensorIds.Met1Rain);
            }
            else if (code.Equals("WX-202", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(WeatherSensorIds.Met1Anem90);
            }
            else if (code.Equals("WX-401", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(WeatherSensorIds.Met2Lidar);
            }
            else if (code.Equals("WX-403", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(WeatherSensorIds.Clv1Flood);
            }
            else if (code.Equals("WX-204", StringComparison.OrdinalIgnoreCase)
                || code.Equals("WX-205", StringComparison.OrdinalIgnoreCase)
                || code.Equals("WX-404", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(WeatherSensorIds.Met1Temp);
            }
            else if (code.Equals("WX-209", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(WeatherSensorIds.Met1Smoke);
            }
            else if (code.Equals("WX-208", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(WeatherSensorIds.Met1Dust);
            }
            else if (code.Equals("BESS-201", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(PlantSensorIds.BesHvacTmp);
            }
            else if (code.Equals("BESS-401", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(PlantSensorIds.BesOffgasH2);
            }
            else if (code.Equals("BESS-208", StringComparison.OrdinalIgnoreCase)
                || code.Equals("BESS-408", StringComparison.OrdinalIgnoreCase))
            {
                string rackHost = !string.IsNullOrWhiteSpace(ev.TargetEntityId) && ev.TargetEntityId.StartsWith("BES-1", StringComparison.OrdinalIgnoreCase)
                    ? ev.TargetEntityId.ToUpperInvariant()
                    : "BES-101";
                result.Add(BessRackSensorIds.For(rackHost).CellHlth);
            }
            else if (code.StartsWith("BESS-", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(PlantSensorIds.BesSysSoc);
            }
            else if (code.Equals("XFMR-201", StringComparison.OrdinalIgnoreCase)
                || code.Equals("XFMR-401", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(PlantSensorIds.SubXfmrOil);
            }
            else if (code.Equals("XFMR-202", StringComparison.OrdinalIgnoreCase)
                || code.Equals("XFMR-402", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(PlantSensorIds.SubXfmrDga);
            }
            else if (code.Equals("GRID-210", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(PlantSensorIds.SubPoiKv);
            }
            else if (code.Equals("AUX-403", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(PlantSensorIds.SubAuxBusV);
            }
            else if (code.Equals("AUX-401", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(PlantSensorIds.GenAuxDsl);
            }
            else if (code.Equals("AUX-402", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(PlantSensorIds.GenBattV);
            }
            else if (code.Equals("AUX-404", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(PlantSensorIds.GenDslHrs);
            }
            else if (code.Equals("GRID-401", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(PlantSensorIds.SubPoiSync);
            }
            else if (code.Equals("GRID-215", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(PlantSensorIds.SubPoiDlr);
            }
            // Strict 1:1 BL-024 Physical Security, Thermal Cam & Lateral OT-IDS OEM monitor attribution
            // (SEC-101, SEC-102, SEC-210, SEC-901, SEC-902, POL-* are intentionally excluded — Non-Sensor Operational Events!)
            else if (code.Equals("SEC-201", StringComparison.OrdinalIgnoreCase) || code.Equals("SEC-401", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(WeatherSensorIds.Fnc1Pids);
            }
            else if (code.Equals("SEC-202", StringComparison.OrdinalIgnoreCase) || code.Equals("SEC-402", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(WeatherSensorIds.Fnc2Pids);
            }
            else if (code.Equals("SEC-213", StringComparison.OrdinalIgnoreCase) || code.Equals("SEC-413", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(WeatherSensorIds.Fnc1Radar);
            }
            else if (code.Equals("SEC-214", StringComparison.OrdinalIgnoreCase) || code.Equals("SEC-414", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(WeatherSensorIds.Fnc2Radar);
            }
            else if (code.Equals("SEC-215", StringComparison.OrdinalIgnoreCase) || code.Equals("SEC-415", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(WeatherSensorIds.Fnc1Seismic);
            }
            else if (code.Equals("SEC-216", StringComparison.OrdinalIgnoreCase) || code.Equals("SEC-416", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(WeatherSensorIds.Fnc2Seismic);
            }
            else if (code.Equals("SEC-203", StringComparison.OrdinalIgnoreCase) || code.Equals("SEC-403", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(WeatherSensorIds.Gat1Pacs);
            }
            else if (code.Equals("SEC-204", StringComparison.OrdinalIgnoreCase) || code.Equals("SEC-404", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(WeatherSensorIds.Gat2Pacs);
            }
            else if (code.Equals("SEC-205", StringComparison.OrdinalIgnoreCase) || code.Equals("SEC-405", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(WeatherSensorIds.Adm1Pacs);
            }
            else if (code.Equals("SEC-217", StringComparison.OrdinalIgnoreCase) || code.Equals("SEC-417", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(WeatherSensorIds.Adm1Biom);
            }
            else if (code.Equals("SEC-418", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(WeatherSensorIds.Adm1Glass);
            }
            else if (code.Equals("SEC-206", StringComparison.OrdinalIgnoreCase) || code.Equals("SEC-406", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(PlantSensorIds.SubDoorPacs);
            }
            else if (code.Equals("SEC-211", StringComparison.OrdinalIgnoreCase) || code.Equals("SEC-411", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(PlantSensorIds.SubMotCam);
            }
            else if (code.Equals("THRM-201", StringComparison.OrdinalIgnoreCase) || code.Equals("THRM-401", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(PlantSensorIds.SubThrmCam);
            }
            else if (code.Equals("SEC-207", StringComparison.OrdinalIgnoreCase) || code.Equals("SEC-407", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(PlantSensorIds.BesCabTmpr);
            }
            else if (code.Equals("SEC-212", StringComparison.OrdinalIgnoreCase) || code.Equals("SEC-412", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(PlantSensorIds.BesMotCam);
            }
            else if (code.Equals("THRM-202", StringComparison.OrdinalIgnoreCase) || code.Equals("THRM-402", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(PlantSensorIds.BesThrmCam);
            }
            else if (code.Equals("CYB-201", StringComparison.OrdinalIgnoreCase) || code.Equals("CYB-401", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(WeatherSensorIds.Adm1OtIds);
            }
            else if (code.Equals("CYB-202", StringComparison.OrdinalIgnoreCase) || code.Equals("CYB-402", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(PlantSensorIds.SubOtIds);
            }
            else if (code.Equals("CYB-203", StringComparison.OrdinalIgnoreCase) || code.Equals("CYB-403", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(PlantSensorIds.BesOtIds);
            }
        }

        return result;
    }
}
