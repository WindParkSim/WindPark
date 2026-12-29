using WindPark.Contracts.Common;

namespace WindPark.Contracts.Domains;

public sealed record SensorOemAlertDefinition(
    string MonitorKey,
    string SensorId,
    string AlarmCode,
    AlarmSeverity Severity,
    string AlertName,
    string ConditionDisplay,
    string Description);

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
}
