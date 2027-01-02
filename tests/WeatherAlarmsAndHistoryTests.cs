using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using Xunit;

namespace WindPark.Tests;

public sealed class WeatherAlarmsAndHistoryTests
{
    [Fact]
    public async Task DebugWeatherCommands_TriggerYellowRainAndRedFlooding_AndArchiveOnAcknowledge()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        ISimulationEngine[] engines = [new WeatherSiteEngine(enableDynamicRainFronts: false)];

        await using var orchestrator = new SimulationOrchestrator(42019UL, 10, initial, engines, enforceWallClockWatchdog: false);
        await using var session = new SimulationSessionHost("Weather Severity Test", orchestrator);

        // Trigger caution rain front -> yellow WARNING WX-201 + sensorSource
        session.SubmitCommand(new CommandEnvelope(
            "dbg-rain", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WEATHER_SITE, null,
            CommandType.DEBUG_SET_WEATHER, new Dictionary<string, string> { ["preset"] = "RAIN" }));
        var sRain = await session.StepOnceAsync();
        Assert.Contains(sRain.ActiveAlerts, a => a.AlarmCode == "WX-201" && a.Severity == AlarmSeverity.WARNING && a.Metadata?.ContainsKey("sensorSource") == true);

        // Trigger severe rain -> red CRITICAL WX-402 + sensorSource
        session.SubmitCommand(new CommandEnvelope(
            "dbg-sev-rain", sRain.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WEATHER_SITE, null,
            CommandType.DEBUG_SET_WEATHER, new Dictionary<string, string> { ["preset"] = "SEVERE_RAIN" }));
        var sSevRain = await session.StepOnceAsync();
        Assert.Contains(sSevRain.ActiveAlerts, a => a.AlarmCode == "WX-402" && a.Severity == AlarmSeverity.CRITICAL && a.Metadata?.ContainsKey("sensorSource") == true);

        // Trigger extreme flooding -> red CRITICAL WX-403 + sensorSource
        session.SubmitCommand(new CommandEnvelope(
            "dbg-flood", sSevRain.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WEATHER_SITE, null,
            CommandType.DEBUG_SET_WEATHER, new Dictionary<string, string> { ["preset"] = "FLOOD" }));
        var sFlood = await session.StepOnceAsync();
        Assert.Contains(sFlood.ActiveAlerts, a => a.AlarmCode == "WX-403" && a.Severity == AlarmSeverity.CRITICAL && a.Metadata?.ContainsKey("sensorSource") == true);

        // Clear weather -> returns to calm dry baseline
        session.SubmitCommand(new CommandEnvelope(
            "dbg-clear", sFlood.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WEATHER_SITE, null,
            CommandType.DEBUG_SET_WEATHER, new Dictionary<string, string> { ["preset"] = "CLEAR" }));
        var sClear = await session.StepOnceAsync();
        Assert.Equal(0.0, sClear.WeatherSite.PrecipitationMmph);
        Assert.Equal(9.5, sClear.WeatherSite.FreeStreamWindSpeedMps);

        // Acknowledge all alarms -> active queue clears and moves to AcknowledgedAlarms history!
        int beforeCount = session.CurrentSnapshot.ActiveAlerts.Count;
        Assert.True(beforeCount >= 2);

        session.SubmitCommand(new CommandEnvelope(
            "ack-all-wx",
            session.CurrentSnapshot.Tick,
            CommandIssuer.PLAYER_OPERATOR,
            EngineId.PLANT_BESS_GRID,
            null,
            CommandType.ACKNOWLEDGE_ALARM,
            new Dictionary<string, string>()));

        Assert.Empty(session.CurrentSnapshot.ActiveAlerts);
        var shelvedWx = session.CurrentSnapshot.MasterHistory.Where(static e => e.InboxState == EventInboxState.SHELVED).ToList();
        Assert.Equal(beforeCount, shelvedWx.Count);
        Assert.All(shelvedWx, r => Assert.Equal(session.CurrentSnapshot.Tick, r.Alert?.ShelvedAtTick));
    }

    [Fact]
    public async Task HighWindCaution_IncreasesTurbineWearWithoutTakingStationOffline()
    {
        var baseInitial = TestWorldFactory.Create(precipitationMmph: 0.0);
        // Pin to noon (outside 06:15-06:45 / 18:00-18:30 automatic onshore shadow flicker windows)
        var initial = baseInitial with { WeatherSite = baseInitial.WeatherSite with { MinuteOfDay = 720 } };
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false)
        ];

        await using var orchestrator = new SimulationOrchestrator(42019UL, 10, initial, engines, enforceWallClockWatchdog: false);

        // Tick 1 under normal wind (9.5 m/s) -> baseline leading-edge wear multiplier (~1.22x)
        var rNormal = await orchestrator.StepTickAsync();
        var tNormal = rNormal.WorldState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
        Assert.InRange(tNormal.WearRateMultiplier, 0.85, 1.30);

        // Trigger HIGH_WIND (16.5 m/s) -> yellow WARNING WX-202, turbine stays ONLINE generating power, but wear increases!
        orchestrator.EnqueueCommand(new CommandEnvelope(
            "dbg-hw", rNormal.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WEATHER_SITE, null,
            CommandType.DEBUG_SET_WEATHER, new Dictionary<string, string> { ["preset"] = "HIGH_WIND" }));
        var rHigh = await orchestrator.StepTickAsync();
        var tHigh = rHigh.WorldState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");

        Assert.Contains(rHigh.EmittedEvents, e => e.AlarmCode == "WX-202" && e.Severity == AlarmSeverity.WARNING);
        Assert.True(tHigh.ActivePowerMw > 0.0);
        Assert.True(tHigh.WearRateMultiplier > tNormal.WearRateMultiplier * 1.6, $"Expected elevated wear multiplier under high wind, got {tHigh.WearRateMultiplier} vs baseline {tNormal.WearRateMultiplier}.");
        Assert.True(tHigh.OverallHealthPct < tNormal.OverallHealthPct);
    }

    [Fact]
    public async Task RebalancedNaturalWeather_DoesNotSpamSevereStationOutages()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        await using var orchestrator = new SimulationOrchestrator(
            42019UL, 1, initial, [new WeatherSiteEngine(enableDynamicRainFronts: true)], enforceWallClockWatchdog: false);

        int severeWeatherAlerts = 0;
        int forecastAlerts = 0;
        for (int i = 0; i < 2880; i++) // 2 full simulated days (1 min/tick)
        {
            var r = await orchestrator.StepTickAsync();
            severeWeatherAlerts += r.EmittedEvents.Count(e => e.AlarmCode is "WX-401" or "WX-402" or "WX-403");
            foreach (var fcst in r.EmittedEvents.Where(e => e.Metadata?.ContainsKey("forecastLeadMinutes") == true))
            {
                forecastAlerts++;
                int leadMin = int.Parse(fcst.Metadata!["forecastLeadMinutes"]);
                Assert.InRange(leadMin, WeatherSiteEngine.MinForecastLeadTicks, WeatherSiteEngine.MaxForecastLeadTicks);
            }
        }

        // Severe storms and flooding must be very/extremely rare across 2 full simulated days.
        Assert.True(severeWeatherAlerts <= 1, $"Expected very rare severe weather, observed {severeWeatherAlerts} over 2 days.");
        Assert.True(forecastAlerts >= 1, "Expected at least one natural advance weather forecast over 2 simulated days.");
    }

    [Fact]
    public void SimulationPacing_1xMatchesOneGameHourPerTenRealMinutes()
    {
        // 1 tick = 1 simulated minute -> 60 ticks = 1 game hour.
        // At 1X speed: 10,000 ms/tick * 60 ticks = 600,000 ms = 10 real minutes.
        Assert.Equal(10_000, SimulationSessionHost.GetTickIntervalMs(1));
        Assert.Equal(600_000, SimulationSessionHost.GetTickIntervalMs(1) * 60);
        Assert.Equal(1_000, SimulationSessionHost.GetTickIntervalMs(10));
        Assert.Equal(200, SimulationSessionHost.GetTickIntervalMs(50));
        Assert.Equal(100, SimulationSessionHost.GetTickIntervalMs(100));
    }

    [Fact]
    public async Task SpeedAutoResetsTo1x_OnWarningOrHigherScadaAlerts_ButNotOnInfoAlerts()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        ISimulationEngine[] engines = [new WeatherSiteEngine(enableDynamicRainFronts: false)];

        await using var orchestrator = new SimulationOrchestrator(42019UL, 1, initial, engines, enforceWallClockWatchdog: false);
        await using var session = new SimulationSessionHost("Auto-1X Test", orchestrator);

        var autoResetTriggers = new List<EventEnvelope>();
        session.SpeedAutoResetTo1x += ev => autoResetTriggers.Add(ev);

        // 1. Set to 100X and trigger blue INFO alert (WX-101 Light Rain Forecast) -> speed MUST stay 100X!
        session.SetSpeedMultiplier(100);
        Assert.Equal(100, session.SpeedMultiplier);

        session.SubmitCommand(new CommandEnvelope(
            "wx-info-only", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WEATHER_SITE, null,
            CommandType.DEBUG_SET_WEATHER, new Dictionary<string, string> { ["preset"] = "LIGHT_RAIN_FORECAST" }));
        await session.StepOnceAsync();

        Assert.Equal(100, session.SpeedMultiplier);
        Assert.Empty(autoResetTriggers);

        // 2. Trigger yellow WARNING alert (WX-201 Moderate Rain) -> speed MUST auto-reset to 1X!
        session.SubmitCommand(new CommandEnvelope(
            "wx-warn-slow", session.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WEATHER_SITE, null,
            CommandType.DEBUG_SET_WEATHER, new Dictionary<string, string> { ["preset"] = "RAIN" }));
        await session.StepOnceAsync();

        Assert.Equal(1, session.SpeedMultiplier);
        Assert.Single(autoResetTriggers);
        Assert.Equal("WX-201", autoResetTriggers[0].AlarmCode);

        // 3. Set to 50X and trigger red CRITICAL alert (WX-403 Flooding) -> speed MUST auto-reset to 1X!
        session.SetSpeedMultiplier(50);
        Assert.Equal(50, session.SpeedMultiplier);

        session.SubmitCommand(new CommandEnvelope(
            "wx-crit-slow", session.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WEATHER_SITE, null,
            CommandType.DEBUG_SET_WEATHER, new Dictionary<string, string> { ["preset"] = "FLOOD" }));
        await session.StepOnceAsync();

        Assert.Equal(1, session.SpeedMultiplier);
        Assert.Equal(2, autoResetTriggers.Count);
        Assert.Equal("WX-403", autoResetTriggers[1].AlarmCode);

        // 4. When paused, stepping onto a WARNING/CRITICAL alert must remain paused (not unexpectedly unpause).
        session.SetPaused(true);
        session.SubmitCommand(new CommandEnvelope(
            "wx-gale-paused", session.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WEATHER_SITE, null,
            CommandType.DEBUG_SET_WEATHER, new Dictionary<string, string> { ["preset"] = "SEVERE_GALE" }));
        await session.StepOnceAsync();
        Assert.True(session.IsPaused);
    }

    [Fact]
    public async Task DiurnalCycle_MaintainsReliableWindCorridor_AndScalesWindAndGridDemandAcross24Hours()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new WindPark.Engines.PlantBessGrid.PlantBessGridEngine()
        ];

        await using var orchestrator = new SimulationOrchestrator(42019UL, 1, initial, engines, enforceWallClockWatchdog: false);

        double overnightWindSum = 0.0, eveningWindSum = 0.0;
        int overnightCount = 0, eveningCount = 0;
        double overnightDemandSum = 0.0, eveningDemandSum = 0.0;
        double minWind = double.MaxValue, maxWind = double.MinValue;
        double maxCorridorDeviation = 0.0;

        for (int i = 0; i < 1440; i++) // 24 simulated hours (1 full day/night cycle)
        {
            var r = await orchestrator.StepTickAsync();
            var wx = r.WorldState.WeatherSite;
            var plant = r.WorldState.PlantBessGrid;

            minWind = Math.Min(minWind, wx.FreeStreamWindSpeedMps);
            maxWind = Math.Max(maxWind, wx.FreeStreamWindSpeedMps);

            double dev = Math.Abs(((wx.WindDirectionDeg - wx.PrevailingWindCorridorDeg + 540.0) % 360.0) - 180.0);
            maxCorridorDeviation = Math.Max(maxCorridorDeviation, dev);

            int hour = wx.MinuteOfDay / 60;
            if (hour is >= 1 and <= 4)
            {
                overnightWindSum += wx.FreeStreamWindSpeedMps;
                overnightDemandSum += plant.GridDemandMw;
                overnightCount++;
            }
            else if (hour is >= 16 and <= 20)
            {
                eveningWindSum += wx.FreeStreamWindSpeedMps;
                eveningDemandSum += plant.GridDemandMw;
                eveningCount++;
            }
        }

        Assert.Equal(2, orchestrator.CurrentState.WeatherSite.DayNumber);
        Assert.Equal(360, orchestrator.CurrentState.WeatherSite.MinuteOfDay); // Returned to 06:00 on Day 2
        Assert.True(maxCorridorDeviation <= 18.0, $"Expected reliable wind corridor within +/-18 deg, saw {maxCorridorDeviation:F1} deg.");
        Assert.True((maxWind - minWind) >= 2.0, $"Expected dynamic wind variability across 24h, saw range {minWind:F2}..{maxWind:F2} m/s.");
        Assert.True((eveningWindSum / eveningCount) > (overnightWindSum / overnightCount), "Expected evening diurnal wind to exceed overnight trough.");
        Assert.True((eveningDemandSum / eveningCount) > (overnightDemandSum / overnightCount) * 1.4, "Expected evening consumer grid demand to peak significantly above overnight load.");
    }

    [Fact]
    public async Task WeatherEngine_PopulatesLiveWeatherSensorReadings_AndRespondsToDebugOverrides()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        await using var orchestrator = new SimulationOrchestrator(
            42019UL, 10, initial, [new WeatherSiteEngine(enableDynamicRainFronts: false)], enforceWallClockWatchdog: false);

        var r1 = await orchestrator.StepTickAsync();
        var sensors1 = r1.WorldState.WeatherSite.WeatherSensors;
        Assert.NotNull(sensors1);
        Assert.Equal(9, sensors1.Count);
        Assert.Contains(sensors1, s => s.SensorId == "MET-001-RAIN" && s.Status == WeatherSensorStatus.ONLINE);

        orchestrator.EnqueueCommand(new CommandEnvelope(
            "dbg-flood-sensor", r1.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WEATHER_SITE, null,
            CommandType.DEBUG_SET_WEATHER, new Dictionary<string, string> { ["preset"] = "FLOOD" }));
        var r2 = await orchestrator.StepTickAsync();
        var sensorsFlood = r2.WorldState.WeatherSite.WeatherSensors!;
        Assert.Contains(sensorsFlood, s => s.SensorId == "MET-001-RAIN" && s.Status == WeatherSensorStatus.CRITICAL);
        Assert.Contains(sensorsFlood, s => s.SensorId == "CLV-001-FLOOD" && s.Status == WeatherSensorStatus.CRITICAL);
    }

    [Fact]
    public async Task DebugWatchdogCrashInjection_IsolatesSubsystemFaultAndCanBeCleared()
    {
        var baseInitial = TestWorldFactory.Create();
        // Pin to noon (outside 06:15-06:45 / 18:00-18:30 automatic onshore shadow flicker windows)
        var initial = baseInitial with { WeatherSite = baseInitial.WeatherSite with { MinuteOfDay = 720 } };
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false)
        ];

        await using var orchestrator = new SimulationOrchestrator(42019UL, 10, initial, engines, enforceWallClockWatchdog: false);

        orchestrator.EnqueueCommand(new CommandEnvelope(
            "dbg-wd-crash", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.DEBUG_INJECT_TURBINE_FAULT, new Dictionary<string, string> { ["faultType"] = "WATCHDOG_CRASH" }));
        var rCrash = await orchestrator.StepTickAsync();

        // Simulation survived; TUR-001 tripped with SYS-901 WATCHDOG_FAULT while TUR-002 stayed healthy!
        Assert.Contains(rCrash.EmittedEvents, e => e.AlarmCode == "SYS-901" && e.TargetEntityId == "TUR-001");
        Assert.Contains(rCrash.SupervisionRecords, r => r.ModuleId == "TUR-001-PLC-CONV" && r.HealthState == SupervisionHealthState.WATCHDOG_FAULT);
        Assert.True(rCrash.WorldState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-002").ActivePowerMw > 0.0);

        // Next tick without crash injection + clear faults -> TUR-001 recovers cleanly!
        orchestrator.EnqueueCommand(new CommandEnvelope(
            "dbg-clear-t1", rCrash.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.DEBUG_CLEAR_TURBINE_FAULTS, new Dictionary<string, string>()));
        var rRecovered = await orchestrator.StepTickAsync();
        var t1Recovered = rRecovered.WorldState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
        Assert.True(t1Recovered.PlcHeartbeatOk);
        Assert.True(t1Recovered.ActivePowerMw > 0.0);
        Assert.True(t1Recovered.OverallHealthPct >= 99.9);
    }

    [Fact]
    public async Task ReactivateAlarmCommand_RestoresAcknowledgedAlarmBackToActiveAlarms()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        ISimulationEngine[] engines = [new WeatherSiteEngine(enableDynamicRainFronts: false)];

        await using var orchestrator = new SimulationOrchestrator(42019UL, 1, initial, engines, enforceWallClockWatchdog: false);
        await using var session = new SimulationSessionHost("Reactivate Test", orchestrator);

        session.SubmitCommand(new CommandEnvelope(
            "dbg-rain", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WEATHER_SITE, null,
            CommandType.DEBUG_SET_WEATHER, new Dictionary<string, string> { ["preset"] = "RAIN" }));
        var snap = await session.StepOnceAsync();
        var alarm = Assert.Single(snap.ActiveAlerts, a => a.AlarmCode == "WX-201");

        // Acknowledge alarm -> moves to MasterHistory as SHELVED
        session.SubmitCommand(new CommandEnvelope(
            "ack-one", snap.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, null,
            CommandType.ACKNOWLEDGE_ALARM, new Dictionary<string, string> { ["eventId"] = alarm.EventId }));
        Assert.DoesNotContain(session.CurrentSnapshot.ActiveAlerts, a => a.EventId == alarm.EventId);
        Assert.Contains(session.CurrentSnapshot.MasterHistory, r => r.EventId == alarm.EventId && r.InboxState == EventInboxState.SHELVED);

        // Re-activate alarm -> moves back to ActiveAlerts and clears SHELVED state!
        var res = session.SubmitCommand(new CommandEnvelope(
            "reactivate-one", snap.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, null,
            CommandType.REACTIVATE_ALARM, new Dictionary<string, string> { ["eventId"] = alarm.EventId }));
        Assert.True(res.IsValid);
        Assert.Contains(session.CurrentSnapshot.ActiveAlerts, a => a.EventId == alarm.EventId);
        Assert.DoesNotContain(session.CurrentSnapshot.MasterHistory, r => r.EventId == alarm.EventId && r.InboxState == EventInboxState.SHELVED);
    }

    [Fact]
    public async Task ScadaSensorStatusBuilder_TracksAllDomainsWithRealisticRealWorldLatencies()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false)
        ];

        await using var orchestrator = new SimulationOrchestrator(42019UL, 1, initial, engines, enforceWallClockWatchdog: false);
        await using var session = new SimulationSessionHost("Sensor Latency Test", orchestrator);
        var snap = await session.StepOnceAsync();

        var sensors = WindPark.Adapters.SnapshotProjector.ScadaSensorStatusBuilder.Build(snap, "TUR-001");

        Assert.Contains(sensors, s => s.Category == "Mechanical");
        Assert.Contains(sensors, s => s.Category == "Electrical");
        Assert.Contains(sensors, s => s.Category == "Safety");
        Assert.Contains(sensors, s => s.Category == "Grid / BESS");
        Assert.Contains(sensors, s => s.Category == "Weather");

        var allSensors = WindPark.Adapters.SnapshotProjector.ScadaSensorStatusBuilder.BuildAllSensors(snap);
        string[] expectedWeatherSensorIds =
        [
            "MET-001-ANEM-90",
            "MET-001-ANEM-40",
            "MET-002-LIDAR",
            "MET-001-TEMP",
            "MET-001-BARO",
            "MET-001-HUMID",
            "MET-001-DENS",
            "MET-002-ICE",
            "MET-001-RAIN",
            "CLV-001-FLOOD",
            "TUR-001-NAC-ANEM",
            "TUR-002-NAC-ANEM"
        ];
        foreach (string wxId in expectedWeatherSensorIds)
        {
            Assert.Contains(allSensors, s => s.SensorId == wxId && s.Category == "Weather");
        }

        // Verify forward-compatible backfill of MET-001-ANEM-40 on legacy save slots.
        var legacyWeatherHealth = SensorCatalog.CreateDefaultWeatherSensors(1)
            .Where(s => s.SensorId != "MET-001-ANEM-40")
            .ToList();
        var backfilledWeatherHealth = SensorCatalog.EnsureAllWeatherSensors(legacyWeatherHealth, 1);
        Assert.Contains(backfilledWeatherHealth, s => s.SensorId == "MET-001-ANEM-40" && s.Category == "Weather");

        var gearboxSpeed = sensors.Single(s => s.SensorId == "TUR-001-GEAR-SPD");
        var metAnemometer = sensors.Single(s => s.SensorId == "MET-001-ANEM-90");
        var rainGauge = sensors.Single(s => s.SensorId == "MET-001-RAIN");

        // Verify realistic real-world latency hierarchy: gearbox encoder (ms) << weather mast (~1s) << tipping-bucket rain gauge (>10s).
        Assert.InRange(gearboxSpeed.LatencyMs, 5, 30);
        Assert.True(gearboxSpeed.LatencyMs < metAnemometer.LatencyMs, $"Expected gearbox speed ({gearboxSpeed.LatencyMs}ms) < met mast ({metAnemometer.LatencyMs}ms).");
        Assert.True(metAnemometer.LatencyMs < rainGauge.LatencyMs, $"Expected met mast ({metAnemometer.LatencyMs}ms) < rain gauge ({rainGauge.LatencyMs}ms).");
        Assert.True(rainGauge.LatencyMs >= 10_000, $"Expected rain gauge latency >= 10s, got {rainGauge.LatencyMs}ms.");
    }
}
