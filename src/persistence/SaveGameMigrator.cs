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

        var fleet = document.State.TurbineFleet;
        bool fleetChanged = false;
        var normalizedTurbines = new List<TurbineUnitState>(fleet.Turbines.Count);
        foreach (var t in fleet.Turbines)
        {
            string? sanitizedName = TurbineUnitState.SanitizeCustomName(t.CustomName);
            if (!string.Equals(t.CustomName, sanitizedName, StringComparison.Ordinal))
            {
                fleetChanged = true;
                normalizedTurbines.Add(t with { CustomName = sanitizedName });
            }
            else
            {
                normalizedTurbines.Add(t);
            }
        }

        var nextState = document.State;
        if (!ReferenceEquals(normalizedWeather, wx))
        {
            nextState = nextState with { WeatherSite = normalizedWeather };
        }
        if (fleetChanged)
        {
            nextState = nextState with { TurbineFleet = fleet with { Turbines = normalizedTurbines } };
        }
        // BL-056: Prevent migrated saves past Day 1 from retroactively firing a map's Day-1 opening trigger.
        if (normalizedWeather.DayNumber > 1 && !nextState.ChaosInternal.DayOneTriggerFired)
        {
            nextState = nextState with
            {
                ChaosInternal = nextState.ChaosInternal with { DayOneTriggerFired = true }
            };
        }

        var current = document with
        {
            SchemaVersion = CurrentSchemaVersion,
            SimulatedMinutesPerTick = Math.Clamp(document.SimulatedMinutesPerTick <= 0 ? 1 : document.SimulatedMinutesPerTick, 1, 60),
            MapTitle = string.IsNullOrWhiteSpace(document.MapTitle) ? document.MapId : document.MapTitle,
            State = nextState,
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
