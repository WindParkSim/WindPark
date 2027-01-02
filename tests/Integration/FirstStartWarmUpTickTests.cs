using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Runtime;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using Xunit;

namespace WindPark.Tests.Integration;

public sealed class FirstStartWarmUpTickTests
{
    [Fact]
    public async Task SingleWarmUpTick_PopulatesActivePower_PoiExport_SystemHealth_WeatherAndHistorian_BeforeWelcomeAlarm()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle);

        var orchestrator = new SimulationOrchestrator(
            masterSeed: bundle.Map.DefaultSeed,
            simulatedMinutesPerTick: bundle.Map.SimulatedMinutesPerTick,
            initialState: world,
            engines:
            [
                new WeatherSiteEngine(),
                new TurbineSubsystemsEngine(),
                new PlantBessGridEngine(),
                new WorkFleetEmergencyEngine(),
                new ChaosEngine()
            ],
            enforceWallClockWatchdog: false);

        await using var session = new SimulationSessionHost(
            mapTitle: bundle.Map.DisplayName,
            orchestrator: orchestrator,
            mapId: bundle.Map.MapId);

        // Before warm-up (Tick 0): fresh world state has unhydrated outputs and empty SystemHealth
        var tick0 = session.CurrentSnapshot;
        Assert.Equal(0, tick0.Tick);
        Assert.Empty(tick0.SystemHealth);
        Assert.Equal(0.0, tick0.PlantBessGrid.PoiExportMw);

        // Execute the exact 1-tick warm-up used by App.xaml.cs on first start / --clean-start / --start-clean
        var tick1 = await session.StepOnceAsync();

        Assert.Equal(1, tick1.Tick);
        Assert.True(tick1.TurbineFleet.Turbines.Any(t => t.ActivePowerMw > 0.0), "Expected non-zero turbine ActivePowerMw after tick 1.");
        Assert.True(tick1.PlantBessGrid.PoiExportMw > 0.0, "Expected non-zero PoiExportMw after tick 1.");
        Assert.NotEmpty(tick1.SystemHealth);
        Assert.NotEmpty(tick1.WeatherSite.TurbineWindSamples);
        Assert.NotNull(tick1.WeatherSite.WeatherSensors);
        Assert.NotNull(tick1.RecentHistorian);
        Assert.True(tick1.RecentHistorian!.Count >= 2, "Expected baseline + tick-1 historian points after warm-up.");

        // Inject SCADA-100 after tick 1 -> sits at index 0 while preserving any tick-1 simulation alarms
        int preWelcomeCount = session.CurrentSnapshot.ActiveAlerts.Count;
        var welcome = TestEventFactory.Create(
            EventId: "evt-scada-welcome-001",
            Tick: session.CurrentSnapshot.Tick,
            SourceEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "PLANT-WIDE",
            EventType: "SCADA_SYSTEM_ONLINE",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "SCADA-100",
            Summary: "Welcome to WindPark SCADA. All systems online.");
        Assert.NotNull(session.TryInjectStartupWelcomeAlarm(welcome));

        Assert.Equal(preWelcomeCount + 1, session.CurrentSnapshot.ActiveAlerts.Count);
        Assert.Equal("SCADA-100", session.CurrentSnapshot.ActiveAlerts[0].AlarmCode);
        Assert.Equal(1, session.CurrentSnapshot.ActiveAlerts[0].Tick);
    }
}
