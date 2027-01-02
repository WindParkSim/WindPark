using WindPark.Contracts.Common;

namespace WindPark.Contracts.Domains;

public sealed record SensorOemAlertDefinition(
    string MonitorKey,
    string SensorId,
    string AlarmCode,
    AlarmSeverity Severity,
    string ConditionDisplay,
    string MessageId);

/// <summary>
/// Canonical registry of pre-defined OEM SCADA alerts per sensor and strict allow-list gating
/// which sensor alarms may be silenced by operators.
/// All OEM alert definitions are owned 1:1 by the declarative Tier-4 sensor descriptors
/// (<see cref="WeatherAndSecuritySensorDescriptors"/>, <see cref="PlantAndBessSensorDescriptors"/>,
/// and <see cref="TurbineSensorDescriptors"/>) with O(1) dictionary dispatch.
/// </summary>
public static class SensorOemAlertCatalog
{
    /// <summary>
    /// Trims a sensor ID for dictionary lookups. Any future ID renames belong strictly
    /// in <c>SaveGameMigrator</c>, never as dual runtime aliases.
    /// </summary>
    public static string NormalizeSensorId(string sensorId) => sensorId.Trim();

    public static string BuildMonitorKey(string sensorId, string alarmCode) =>
        $"{NormalizeSensorId(sensorId).ToUpperInvariant()}::{alarmCode.Trim().ToUpperInvariant()}";

    public static bool TryParseMonitorKey(string monitorKey, out string sensorId, out string alarmCode)
    {
        sensorId = string.Empty;
        alarmCode = string.Empty;
        if (string.IsNullOrWhiteSpace(monitorKey)) return false;

        int sep = monitorKey.IndexOf("::", StringComparison.Ordinal);
        if (sep <= 0 || sep >= monitorKey.Length - 2) return false;

        sensorId = NormalizeSensorId(monitorKey[..sep]);
        alarmCode = monitorKey[(sep + 2)..].Trim().ToUpperInvariant();
        return !string.IsNullOrWhiteSpace(sensorId) && !string.IsNullOrWhiteSpace(alarmCode);
    }

    public static bool CanSilence(string sensorId, string? alarmCode)
    {
        if (string.IsNullOrWhiteSpace(sensorId) || string.IsNullOrWhiteSpace(alarmCode))
        {
            return false;
        }

        string normalizedCode = alarmCode.Trim().ToUpperInvariant();
        var alerts = GetPredefinedAlertsForSensor(sensorId);
        for (int i = 0; i < alerts.Count; i++)
        {
            if (string.Equals(alerts[i].AlarmCode, normalizedCode, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsValidSilencedMonitorKey(string monitorKey) =>
        TryParseMonitorKey(monitorKey, out string sid, out string code) && CanSilence(sid, code);

    public static IReadOnlyList<SensorOemAlertDefinition> GetPredefinedAlertsForSensor(string sensorId)
    {
        if (string.IsNullOrWhiteSpace(sensorId))
        {
            return Array.Empty<SensorOemAlertDefinition>();
        }

        string canonical = NormalizeSensorId(sensorId);

        if (TurbineSensorDescriptors.TryGetBySensorId(canonical, out var turbineDesc) && turbineDesc is not null)
        {
            return turbineDesc.BuildOemAlertDefinitions(canonical);
        }

        if (PlantAndBessSensorDescriptors.TryGetBySensorId(canonical, out var plantDesc) && plantDesc is not null)
        {
            return plantDesc.BuildOemAlertDefinitions(canonical);
        }

        if (WeatherAndSecuritySensorDescriptors.TryGetBySensorId(canonical, out var wxDesc) && wxDesc is not null)
        {
            return wxDesc.BuildOemAlertDefinitions(canonical);
        }

        return Array.Empty<SensorOemAlertDefinition>();
    }

    private sealed record AlarmSensorBinding(bool IsTurbineSuffix, bool IsBessRackSuffix, string KeyOrSensorId);

    private static readonly Lazy<IReadOnlyDictionary<string, IReadOnlyList<AlarmSensorBinding>>> ReverseAlarmIndex =
        new(BuildReverseAlarmIndex, isThreadSafe: true);

    private static IReadOnlyDictionary<string, IReadOnlyList<AlarmSensorBinding>> BuildReverseAlarmIndex()
    {
        var map = new Dictionary<string, List<AlarmSensorBinding>>(StringComparer.OrdinalIgnoreCase);

        void Add(string alarmCode, AlarmSensorBinding binding)
        {
            if (string.IsNullOrWhiteSpace(alarmCode)) return;
            if (!map.TryGetValue(alarmCode, out var list))
            {
                list = new List<AlarmSensorBinding>(2);
                map[alarmCode] = list;
            }
            if (!list.Contains(binding))
            {
                list.Add(binding);
            }
        }

        foreach (var d in TurbineSensorDescriptors.All)
        {
            if (d.OemAlerts is null) continue;
            foreach (var a in d.OemAlerts)
            {
                Add(a.AlarmCode, new AlarmSensorBinding(IsTurbineSuffix: true, IsBessRackSuffix: false, d.Key));
            }
        }

        foreach (var d in PlantAndBessSensorDescriptors.PlantSingletonSensors)
        {
            if (d.OemAlerts is null) continue;
            foreach (var a in d.OemAlerts)
            {
                Add(a.AlarmCode, new AlarmSensorBinding(IsTurbineSuffix: false, IsBessRackSuffix: false, d.Key));
            }
        }

        foreach (var d in PlantAndBessSensorDescriptors.BessRackSensors)
        {
            if (d.OemAlerts is null) continue;
            foreach (var a in d.OemAlerts)
            {
                Add(a.AlarmCode, new AlarmSensorBinding(IsTurbineSuffix: false, IsBessRackSuffix: true, d.Key));
            }
        }

        foreach (var d in WeatherAndSecuritySensorDescriptors.All)
        {
            if (d.OemAlerts is null) continue;
            foreach (var a in d.OemAlerts)
            {
                Add(a.AlarmCode, new AlarmSensorBinding(IsTurbineSuffix: false, IsBessRackSuffix: false, d.Key));
            }
        }

        return map.ToDictionary(
            static kv => kv.Key,
            static kv => (IReadOnlyList<AlarmSensorBinding>)kv.Value.AsReadOnly(),
            StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Resolves canonical Tier-4 sensor ID(s) directly from declarative descriptor OEM alerts for a given alarm code
    /// and target entity ID, eliminating parallel manual alarm->sensor lookup chains where OEM alerts are defined.
    /// </summary>
    public static bool TryResolveSensorIdsByAlarmCode(
        string? alarmCode,
        string? targetEntityId,
        out IReadOnlyList<string> sensorIds)
    {
        sensorIds = Array.Empty<string>();
        if (string.IsNullOrWhiteSpace(alarmCode)
            || !ReverseAlarmIndex.Value.TryGetValue(alarmCode.Trim(), out var bindings)
            || bindings.Count == 0)
        {
            return false;
        }

        string target = (targetEntityId ?? string.Empty).Trim().ToUpperInvariant();
        bool isTurbineTarget = target.StartsWith("TUR-", StringComparison.Ordinal);
        bool isBessRackTarget = target.StartsWith("BES-1", StringComparison.Ordinal);

        var resolved = new List<string>(bindings.Count);
        for (int i = 0; i < bindings.Count; i++)
        {
            var b = bindings[i];
            if (b.IsTurbineSuffix)
            {
                if (isTurbineTarget)
                {
                    resolved.Add($"{target}-{b.KeyOrSensorId}");
                }
            }
            else if (b.IsBessRackSuffix)
            {
                string rackHost = isBessRackTarget ? target : "BES-101";
                resolved.Add($"{rackHost}-{b.KeyOrSensorId}");
            }
            else if (!isTurbineTarget)
            {
                resolved.Add(b.KeyOrSensorId);
            }
        }

        if (resolved.Count == 0)
        {
            return false;
        }

        sensorIds = resolved;
        return true;
    }

    /// <summary>
    /// Emits a genuine Tier-4 OEM sensor alert during a live security sensor test
    /// (<c>SECURITY_SENSOR_LIVE_TEST_TRIGGERED</c>) using the declarative OEM <see cref="SensorOemAlertDefinition.MessageId"/>.
    /// </summary>
    public static EventEnvelope CreateLiveSecurityTestOemAlert(
        EngineId sourceEngine,
        string eventId,
        long tick,
        string targetEntityId,
        SensorOemAlertDefinition oemAlert,
        string readingDisplay = "[TEST] LIVE VERIFIED",
        IReadOnlyDictionary<string, string>? metadata = null)
    {
        ArgumentNullException.ThrowIfNull(oemAlert);
        bool isTurbineOem = targetEntityId.StartsWith("TUR-", StringComparison.OrdinalIgnoreCase)
            || TurbineSensorDescriptors.TryGetBySensorId(oemAlert.SensorId, out _);
        string shard = isTurbineOem ? "sensor-oem-turbine" : "sensor-oem-plant-site";
        var args = new[]
        {
            MessageArg.EntityId("hostId", targetEntityId),
            MessageArg.EntityId("sensorId", oemAlert.SensorId),
            MessageArg.String("readingDisplay", readingDisplay)
        };
        return ScadaEventEmitter.EmitFromDirective(
            domainShard: shard,
            sourceEngine: sourceEngine,
            eventId: eventId,
            tick: tick,
            targetEntityId: targetEntityId,
            messageId: oemAlert.MessageId,
            args: args,
            eventTypeOverride: "SECURITY_SENSOR_LIVE_TEST_TRIGGERED",
            metadata: metadata);
    }
}
