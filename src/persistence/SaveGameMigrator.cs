using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;

namespace WindPark.Persistence;

/// <summary>
/// Versioned normalizer for WindPark save slots (0.4.0 clean break under Map/Event/Wrench taxonomy, BL-046).
/// </summary>
public static class SaveGameMigrator
{
    public const string CurrentSchemaVersion = "0.4.0";

    public static SaveGameDocument MigrateToCurrent(SaveGameDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var wx = document.State.WeatherSite;
        var normalizedWeather = wx.SeasonStartDayOfYear is >= 1 and <= 365
            ? wx
            : wx with { SeasonStartDayOfYear = SeasonalClimateMath.DefaultSeasonStartDayOfYear };

        var current = document with
        {
            SchemaVersion = CurrentSchemaVersion,
            SimulatedMinutesPerTick = Math.Clamp(document.SimulatedMinutesPerTick <= 0 ? 1 : document.SimulatedMinutesPerTick, 1, 60),
            MapTitle = string.IsNullOrWhiteSpace(document.MapTitle) ? document.MapId : document.MapTitle,
            State = ReferenceEquals(normalizedWeather, wx)
                ? document.State
                : document.State with { WeatherSite = normalizedWeather },
            SessionBuffers = document.SessionBuffers ?? CreateEmptySessionBuffers()
        };

        return current;
    }

    public static SaveSessionBuffers CreateEmptySessionBuffers() =>
        new(
            Historian: Array.Empty<HistorianSample>(),
            ActiveAlarms: Array.Empty<EventEnvelope>(),
            AcknowledgedAlarms: Array.Empty<AcknowledgedAlarmRecord>(),
            OperationalLog: Array.Empty<OperationalLogEntry>(),
            UserAlarmNextSequence: 1,
            UserAlarmRules: Array.Empty<UserSensorAlarmRule>(),
            WatchlistEntries: Array.Empty<WatchlistEntry>(),
            SensorHistory: new Dictionary<string, List<SensorHistoryPoint>>(StringComparer.OrdinalIgnoreCase),
            SensorAlerts: new Dictionary<string, SensorAlertHistorySummary>(StringComparer.OrdinalIgnoreCase));
}
