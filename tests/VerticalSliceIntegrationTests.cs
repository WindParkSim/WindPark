using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using Xunit;

namespace WindPark.Tests;

public sealed class VerticalSliceIntegrationTests
{
    [Fact]
    public void MapPresetLoader_LoadsNebraskaMapAndInterpolatesPowerCurves()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");

        Assert.Equal("nebraska-great-plains", bundle.Map.MapId);
        Assert.Equal(6, bundle.Map.TurbinePlacements.Count);
        Assert.Contains("geared-dfig-3mw", bundle.TurbineModels.Keys);
        Assert.Contains("direct-drive-6mw", bundle.TurbineModels.Keys);
        Assert.Contains("rain-nacelle-seal-ground-fault", bundle.Events.Keys);

        var dfig = bundle.TurbineModels["geared-dfig-3mw"];
        Assert.Equal(0.0, dfig.InterpolatePowerMw(2.0));
        Assert.InRange(dfig.InterpolatePowerMw(8.0), 1.5, 1.8);
        Assert.Equal(3.0, dfig.InterpolatePowerMw(12.0));
        Assert.Equal(0.0, dfig.InterpolatePowerMw(26.0));
    }

    [Fact]
    public async Task LightRainForecastToDelayedElectricalFault_TemporaryFixWhenDry_RecursInNextRain_ResolvesOnSealRepair()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var initialWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.5, initialPrecipitationMmph: 0.0);

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(events: [bundle.Events["rain-nacelle-seal-ground-fault"]], map: bundle.Map),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false, turbineModels: bundle.TurbineModels),
            new WorkFleetEmergencyEngine(),
            new PlantBessGridEngine()
        ];

        await using var orchestrator = new SimulationOrchestrator(
            masterSeed: bundle.Map.DefaultSeed,
            simulatedMinutesPerTick: bundle.Map.SimulatedMinutesPerTick,
            initialState: initialWorld,
            engines: engines,
            enforceWallClockWatchdog: false);

        await using var session = new SimulationSessionHost(bundle.Map.DisplayName, orchestrator, bundle.Map.MapId);

        // 1. Trigger Light Rain Forecast -> blue INFO alert WX-101 (still dry, no faults).
        session.SubmitCommand(new CommandEnvelope(
            "cmd-wx-fcst", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WEATHER_SITE, null,
            CommandType.DEBUG_SET_WEATHER, new Dictionary<string, string> { ["preset"] = "LIGHT_RAIN_FORECAST" }));
        var sFcst = await session.StepOnceAsync();
        Assert.Contains(sFcst.ActiveAlarms, a => a.AlarmCode == "WX-101" && a.Severity == AlarmSeverity.INFO);
        Assert.Equal(0.0, sFcst.WeatherSite.PrecipitationMmph);

        // 2. Step through 12h (720-min) forecast window until light rain arrives -> blue INFO alert WX-102, and TUR-001 does NOT trip immediately!
        bool sawLightRainInfo = false;
        int ticksToRainArrival = 0;
        for (int i = 0; i < 760; i++)
        {
            var s = await session.StepOnceAsync();
            ticksToRainArrival++;
            if (s.ActiveAlarms.Any(a => a.AlarmCode == "WX-102" && a.Severity == AlarmSeverity.INFO))
            {
                sawLightRainInfo = true;
                var t1OnFirstRain = s.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
                Assert.NotEqual(TurbineOperationalState.FAULT_TRIP, t1OnFirstRain.OperationalState);
                break;
            }
        }
        Assert.True(sawLightRainInfo, "Expected blue INFO WX-102 alert when light rain starts.");
        Assert.InRange(ticksToRainArrival, WeatherSiteEngine.MinForecastLeadTicks, WeatherSiteEngine.MaxForecastLeadTicks + 5);

        // 3. After sustained light rain (~40 ticks), ELEC-402 trips with NO moisture sensor alert (looks purely electrical!).
        bool trippedInLightRain = false;
        for (int i = 0; i < 55; i++)
        {
            var s = await session.StepOnceAsync();
            var t1 = s.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
            if (t1.OperationalState == TurbineOperationalState.FAULT_TRIP && t1.GroundFaultAlarm)
            {
                trippedInLightRain = true;
                Assert.False(t1.NacelleMoistureAlert, "Light rain should not trip the nacelle moisture sensor.");
                Assert.Contains(s.ActiveAlarms, a => a.AlarmCode == "ELEC-402" && a.TargetEntityId == "TUR-001");
                Assert.DoesNotContain(s.ActiveAlarms, a => a.SourceEngine == EngineId.CHAOS_ENGINE);
                break;
            }
        }
        Assert.True(trippedInLightRain, "Expected delayed ELEC-402 trip after sustained light rain.");

        // 4. Rain stops + operator spins down/parks, engages LOTO & dispatches CONVERTER_ELECTRICAL crew -> appears completely fixed while dry!
        session.SubmitCommand(new CommandEnvelope(
            "cmd-wx-clear", session.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WEATHER_SITE, null,
            CommandType.DEBUG_SET_WEATHER, new Dictionary<string, string> { ["preset"] = "CLEAR" }));
        session.SubmitCommand(new CommandEnvelope(
            "cmd-park-elec", session.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, new Dictionary<string, string>()));
        for (int i = 0; i < 4; i++) await session.StepOnceAsync();

        session.SubmitCommand(new CommandEnvelope(
            "cmd-loto-elec", session.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.ENGAGE_TURBINE_LOTO, new Dictionary<string, string>()));
        session.SubmitCommand(new CommandEnvelope(
            "cmd-elec-reset", session.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.CONVERTER_ELECTRICAL),
                ["workType"] = nameof(WorkOrderType.CORRECTIVE),
                ["schedulingMode"] = nameof(WorkSchedulingMode.EMERGENCY_EXPEDITED)
            }));

        for (int i = 0; i < 10; i++)
        {
            await session.StepOnceAsync();
        }

        // Remove LOTO & restart once electrical crew completes.
        session.SubmitCommand(new CommandEnvelope(
            "cmd-rm-loto-elec", session.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.REMOVE_TURBINE_LOTO, new Dictionary<string, string>()));
        await session.StepOnceAsync();
        await session.StepOnceAsync();
        await session.StepOnceAsync();
        session.SubmitCommand(new CommandEnvelope(
            "cmd-restart-elec", session.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.COMMAND_TURBINE_RESTART, new Dictionary<string, string>()));
        for (int i = 0; i < 5; i++) await session.StepOnceAsync();

        var t1WhileDry = session.CurrentSnapshot.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
        Assert.False(t1WhileDry.GroundFaultAlarm);
        Assert.True(t1WhileDry.ActivePowerMw > 0.0, "Turbine should appear fixed after electrical repair while weather is dry.");

        // 5. Next light rain storm arrives -> stays online initially, then ELEC-402 recurs after seepage delay!
        session.SubmitCommand(new CommandEnvelope(
            "cmd-wx-rain2", session.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WEATHER_SITE, null,
            CommandType.DEBUG_SET_WEATHER, new Dictionary<string, string> { ["preset"] = "LIGHT_RAIN" }));
        var sRain2Tick1 = await session.StepOnceAsync();
        Assert.False(sRain2Tick1.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001").GroundFaultAlarm);

        bool recurred = false;
        for (int i = 0; i < 55; i++)
        {
            var s = await session.StepOnceAsync();
            if (s.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001").GroundFaultAlarm)
            {
                recurred = true;
                break;
            }
        }
        Assert.True(recurred, "Expected ELEC-402 to recur after sustained exposure to the next light rain event.");

        // 6. Operator spins down/parks, engages LOTO, books Nacelle Inspection (discovers degraded seal), dispatches NACELLE_HOUSING_SEAL repair, then removes LOTO & restarts -> permanently fixed!
        session.SubmitCommand(new CommandEnvelope(
            "cmd-park-seal", session.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS,
            "TUR-001", CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, new Dictionary<string, string>()));
        for (int i = 0; i < 4; i++) await session.StepOnceAsync();

        session.SubmitCommand(new CommandEnvelope(
            "cmd-loto-seal", session.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS,
            "TUR-001", CommandType.ENGAGE_TURBINE_LOTO, new Dictionary<string, string>()));
        for (int i = 0; i < 3; i++) await session.StepOnceAsync();
        session.SubmitCommand(new CommandEnvelope(
            "cmd-inspect-1", session.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY,
            "TUR-001", CommandType.BOOK_INSPECTION_SERVICE, new Dictionary<string, string>()));
        for (int i = 0; i < 10; i++) await session.StepOnceAsync();

        var t1Inspected = session.CurrentSnapshot.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
        Assert.NotNull(t1Inspected.InspectedSealIntegrityPct);
        Assert.True(t1Inspected.InspectedSealIntegrityPct < 70.0);

        double cashBeforeRepair = session.CurrentSnapshot.PlantBessGrid.CashBalanceUsd;
        session.SubmitCommand(new CommandEnvelope(
            "cmd-repair-seal", session.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY,
            "TUR-001", CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.NACELLE_HOUSING_SEAL),
                ["workType"] = nameof(WorkOrderType.CORRECTIVE),
                ["schedulingMode"] = nameof(WorkSchedulingMode.EMERGENCY_EXPEDITED)
            }));

        bool observedLoto = false;
        for (int i = 0; i < 80; i++)
        {
            var snap = await session.StepOnceAsync();
            if (snap.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001").OperationalState == TurbineOperationalState.LOTO_MAINTENANCE)
            {
                observedLoto = true;
            }
            var ordersNow = snap.WorkEmergency.WorkOrders ?? Array.Empty<WorkOrderRecord>();
            if (ordersNow.Count >= 2 && ordersNow.All(o => o.Status is WorkOrderStatus.RETURNING or WorkOrderStatus.COMPLETED))
            {
                break;
            }
        }

        Assert.True(observedLoto);

        // Manually remove LOTO & restart once seal repair is complete!
        session.SubmitCommand(new CommandEnvelope(
            "cmd-rm-loto-seal", session.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS,
            "TUR-001", CommandType.REMOVE_TURBINE_LOTO, new Dictionary<string, string>()));
        for (int i = 0; i < 3; i++) await session.StepOnceAsync();
        session.SubmitCommand(new CommandEnvelope(
            "cmd-restart-seal", session.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS,
            "TUR-001", CommandType.COMMAND_TURBINE_RESTART, new Dictionary<string, string>()));
        for (int i = 0; i < 5; i++) await session.StepOnceAsync();

        var finalSnap = session.CurrentSnapshot;
        var t1Repaired = finalSnap.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
        Assert.Equal(100.0, t1Repaired.HousingSealIntegrityPct);
        Assert.False(t1Repaired.GroundFaultAlarm);
        Assert.True(t1Repaired.ActivePowerMw > 0.0);
        Assert.True(finalSnap.PlantBessGrid.CashBalanceUsd < cashBeforeRepair);
        Assert.Empty(orchestrator.CurrentState.ChaosInternal.ActiveHiddenRootCauses ?? Array.Empty<ActiveHiddenRootCause>());
    }
}
