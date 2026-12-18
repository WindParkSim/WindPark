using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using Xunit;

namespace WindPark.Tests;

public sealed class SubsystemFaultIsolationTests
{
    [Fact]
    public async Task Tier2TurbineSubsystemCrash_SurfacesInScadaWithoutCrashingSimulation()
    {
        var initial = TestWorldFactory.Create();
        ISubsystemModule[] customSubsystems =
        [
            new PassiveSubsystemModule("rotor-blades-pitch"),
            new ThrowingSubsystemModule("drivetrain-gearbox"),
            new ConverterElectricalSubsystemModule()
        ];

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(),
            new ChaosEngine(),
            new TurbineSubsystemsEngine(customSubsystems, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(),
            new PlantBessGridEngine()
        ];

        await using var orchestrator = new SimulationOrchestrator(42019UL, 10, initial, engines, enforceWallClockWatchdog: false);
        var report = await orchestrator.StepTickAsync();
        var snapshot = ScadaSnapshotProjector.Project(report.WorldState, report.EmittedEvents, report.SupervisionRecords);

        // Geared turbine TUR-001 tripped on subsystem WATCHDOG_FAULT; Direct-Drive TUR-002 (no gearbox) stayed healthy and producing power!
        var t1 = snapshot.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
        var t2 = snapshot.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-002");

        Assert.Equal(TurbineOperationalState.FAULT_TRIP, t1.OperationalState);
        Assert.False(t1.PlcHeartbeatOk);
        Assert.True(t2.ActivePowerMw > 0.0);
        Assert.True(t2.PlcHeartbeatOk);

        Assert.Contains(snapshot.SystemHealth, h => h.ModuleId == "TUR-001-drivetrain-gearbox" && h.HealthState == SupervisionHealthState.WATCHDOG_FAULT);
        Assert.Contains(snapshot.ActiveAlarms, a => a.AlarmCode == "SYS-901" && a.TargetEntityId == "TUR-001");
    }

    [Fact]
    public async Task Tier1EngineTimeout_SurfacesCommsLossInScadaWithoutCrashingPlant()
    {
        var initial = TestWorldFactory.Create();
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(),
            new ChaosEngine(),
            new TurbineSubsystemsEngine(),
            new HangingEngine(EngineId.WORK_FLEET_EMERGENCY, "engine-work-fleet-emergency", TimeSpan.FromMilliseconds(40)),
            new PlantBessGridEngine()
        ];

        await using var orchestrator = new SimulationOrchestrator(42019UL, 10, initial, engines, enforceWallClockWatchdog: true);
        var report = await orchestrator.StepTickAsync();
        var snapshot = ScadaSnapshotProjector.Project(report.WorldState, report.EmittedEvents, report.SupervisionRecords);

        Assert.Equal(1, snapshot.Tick);
        Assert.Contains(snapshot.SystemHealth, h => h.ModuleId == "engine-work-fleet-emergency" && h.HealthState == SupervisionHealthState.COMMS_LOSS);
        Assert.Contains(snapshot.ActiveAlarms, a => a.AlarmCode == "SYS-902" && a.SourceEngine == EngineId.WORK_FLEET_EMERGENCY);
    }

    [Fact]
    public async Task Tier0CriticalKernelFailure_ThrowsKernelCriticalException()
    {
        var initial = TestWorldFactory.Create();
        ISimulationEngine[] engines =
        [
            new ThrowingEngine(EngineId.WEATHER_SITE, "kernel-critical-clock", CriticalityTier.TIER_0_KERNEL_CRITICAL)
        ];

        await using var orchestrator = new SimulationOrchestrator(42019UL, 10, initial, engines, enforceWallClockWatchdog: false);
        await Assert.ThrowsAsync<KernelCriticalException>(() => orchestrator.StepTickAsync());
    }
}
