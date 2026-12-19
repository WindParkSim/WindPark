using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;

namespace WindPark.Adapters.SnapshotProjector;

/// <summary>
/// Presentation boundary enforcing the Hidden Chaos Visibility Firewall.
/// Strips ChaosInternalState, non-PLAYER_SCADA events, and any CHAOS_ENGINE supervision status.
/// </summary>
public static class ScadaSnapshotProjector
{
    public static ScadaSnapshot Project(
        SimulationWorldState world,
        IReadOnlyList<EventEnvelope> tickEvents,
        IReadOnlyList<SubsystemSupervisionRecord> supervisionRecords,
        IReadOnlyList<HistorianSample>? recentHistorian = null,
        IReadOnlyList<AcknowledgedAlarmRecord>? acknowledgedAlarms = null,
        IReadOnlyList<OperationalLogEntry>? operationalLog = null)
    {
        var playerAlarms = tickEvents
            .Where(static e => e.Visibility == EventVisibility.PLAYER_SCADA && e.SourceEngine != EngineId.CHAOS_ENGINE)
            .ToList();

        var playerSystemHealth = supervisionRecords
            .Where(static r => r.OwnerEngine != EngineId.CHAOS_ENGINE)
            .Select(static r => new PlayerSystemHealthRecord(
                ModuleId: r.ModuleId,
                OwnerEngine: r.OwnerEngine,
                HealthState: r.HealthState,
                SimulatedLatencyTicks: r.SimulatedLatencyTicks,
                LastHeartbeatTick: r.LastHeartbeatTick,
                ConsecutiveFaultCount: r.ConsecutiveFaultCount,
                LastFaultSummary: r.LastFaultSummary))
            .ToList();

        int totalTurbines = world.TurbineFleet.Turbines.Count;
        int availableTurbines = world.TurbineFleet.Turbines.Count(static t =>
            t.OperationalState is not TurbineOperationalState.FAULT_TRIP
            and not TurbineOperationalState.LOTO_MAINTENANCE);

        double totalRatedMw = world.TurbineFleet.Turbines.Sum(static t => t.RatedPowerMw);
        double totalOutputMw = world.TurbineFleet.Turbines.Sum(static t => t.ActivePowerMw);

        var kpis = new PlantKpis(
            TotalOutputMw: Math.Round(totalOutputMw, 3),
            PlantAvailabilityPct: totalTurbines > 0 ? Math.Round((availableTurbines / (double)totalTurbines) * 100.0, 2) : 0.0,
            CapacityFactorPct: totalRatedMw > 0.0 ? Math.Round((totalOutputMw / totalRatedMw) * 100.0, 2) : 0.0,
            ActiveAlarmCount: playerAlarms.Count,
            CriticalAlarmCount: playerAlarms.Count(static a => a.Severity is AlarmSeverity.CRITICAL or AlarmSeverity.EMERGENCY));

        // Strip INTERNAL_ONLY 7-day weather queue before projecting to player-visible SCADA snapshot!
        var projectedWeather = world.WeatherSite.InternalWeatherQueue is null
            ? world.WeatherSite
            : world.WeatherSite with { InternalWeatherQueue = null };

        // Strip INTERNAL_ONLY hidden subsystem wear counters before projecting to player-visible SCADA snapshot!
        var projectedFleet = world.TurbineFleet with
        {
            Turbines = world.TurbineFleet.Turbines
                .Select(static t => t.BladeHeaterHoursSinceService > 0.0 || t.HvacHoursSinceLastService > 0.0 || t.BearingMicroPittingStage > 0.0 || t.YawBackupBatteryHealthPct < 100.0
                    ? t with { BladeHeaterHoursSinceService = 0.0, HvacHoursSinceLastService = 0.0, BearingMicroPittingStage = 0.0, YawBackupBatteryHealthPct = 100.0 }
                    : t)
                .ToList()
        };

        return new ScadaSnapshot(
            SchemaVersion: "0.2.0",
            Tick: world.Tick,
            WeatherSite: projectedWeather,
            TurbineFleet: projectedFleet,
            PlantBessGrid: world.PlantBessGrid,
            WorkEmergency: world.WorkEmergency,
            ActiveAlarms: playerAlarms,
            SystemHealth: playerSystemHealth,
            PlantKpis: kpis,
            RecentHistorian: recentHistorian ?? Array.Empty<HistorianSample>(),
            AcknowledgedAlarms: acknowledgedAlarms ?? Array.Empty<AcknowledgedAlarmRecord>(),
            OperationalLog: operationalLog ?? Array.Empty<OperationalLogEntry>());
    }
}
