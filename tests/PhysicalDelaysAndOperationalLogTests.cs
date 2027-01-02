using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using Xunit;

namespace WindPark.Tests;

public sealed class PhysicalDelaysAndOperationalLogTests
{
    [Fact]
    public async Task SafeSpinDownAndStartup_ProgressThroughRealisticPhysicalStagesWithRpmAndBreakerDelays()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new PlantBessGridEngine()
        ];

        await using var orch = new SimulationOrchestrator(42019UL, 1, initial, engines, enforceWallClockWatchdog: false);
        await using var session = new SimulationSessionHost("Physical Delay Test", orch);

        // Baseline running state
        var sRun = await session.StepOnceAsync();
        var tRun = sRun.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
        Assert.True(tRun.ActivePowerMw > 1.0);
        Assert.True(tRun.SafeTelemetry.RotorRpm > 5.0);
        Assert.True(tRun.BreakerClosed);

        // Issue Safe Spin-Down & Park -> MUST ramp down over multiple ticks instead of snapping instantly!
        session.SubmitCommand(new CommandEnvelope(
            "park-staged", sRun.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, new Dictionary<string, string>()));

        // Tick 1 of park: blades pitching to feather, RPM dropping smoothly via RK2 aero-thermal dynamics (BL-182).
        var sP1 = await session.StepOnceAsync();
        var tP1 = sP1.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
        Assert.True(tP1.TransitionPhase is TurbineTransitionPhase.SPINNING_DOWN_PITCH or TurbineTransitionPhase.SPINNING_DOWN_BREAKER);
        Assert.True(tP1.SafeTelemetry.RotorRpm > 0.0 && tP1.SafeTelemetry.RotorRpm < tRun.SafeTelemetry.RotorRpm);
        Assert.True(tP1.SafeTelemetry.PitchAngleDeg > tRun.SafeTelemetry.PitchAngleDeg + 15.0 && tP1.SafeTelemetry.PitchAngleDeg <= 88.0);
        Assert.False(tP1.ParkedByOperator);

        // Step remaining spin-down ticks until safely parked with breaker open & holding brake engaged.
        for (int i = 0; i < 4; i++) await session.StepOnceAsync();
        var tParked = session.CurrentSnapshot.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
        Assert.Equal(TurbineTransitionPhase.NONE, tParked.TransitionPhase);
        Assert.True(tParked.ParkedByOperator);
        Assert.False(tParked.BreakerClosed);
        Assert.True(tParked.SafeTelemetry.HoldingBrakeEngaged);
        Assert.Equal(0.0, tParked.SafeTelemetry.RotorRpm);
        Assert.Equal(0.0, tParked.ActivePowerMw);

        // Now issue Restart -> releases brake & synchronizes over multiple ticks before full power!
        session.SubmitCommand(new CommandEnvelope(
            "start-staged", session.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.COMMAND_TURBINE_RESTART, new Dictionary<string, string>()));

        var sS1 = await session.StepOnceAsync();
        var tS1 = sS1.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
        Assert.Equal(TurbineTransitionPhase.STARTING_GRID_SYNC, tS1.TransitionPhase);
        Assert.False(tS1.SafeTelemetry.HoldingBrakeEngaged);
        Assert.True(tS1.SafeTelemetry.PitchAngleDeg < 88.0);

        for (int i = 0; i < 7; i++) await session.StepOnceAsync();
        var tOnline = session.CurrentSnapshot.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
        Assert.Equal(TurbineTransitionPhase.NONE, tOnline.TransitionPhase);
        Assert.True(tOnline.BreakerClosed);
        Assert.True(tOnline.SafeTelemetry.RotorRpm > 0.0);
        Assert.True(tOnline.ActivePowerMw > 1.0);
    }

    [Fact]
    public async Task OperationalLog_RecordsAllCommandsAdjustmentsMilestonesAndManualOperatorNotes()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(),
            new PlantBessGridEngine()
        ];

        await using var orch = new SimulationOrchestrator(42019UL, 1, initial, engines, enforceWallClockWatchdog: false);
        await using var session = new SimulationSessionHost("Operational Log Test", orch);
        await session.StepOnceAsync();

        // 1. Dispatch derate adjustment, feathering adjustment, work order, and manual operator note!
        session.SubmitCommand(new CommandEnvelope(
            "adj-derate", session.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.SET_TURBINE_DERATE_CAP, new Dictionary<string, string> { ["derateCapPct"] = "70" }));

        session.SubmitCommand(new CommandEnvelope(
            "adj-algo", session.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.SET_TURBINE_PITCH_ALGORITHM, new Dictionary<string, string> { ["algorithm"] = nameof(PitchFeatherAlgorithm.CONSERVATIVE_LOW_WEAR) }));

        var noteRes = session.SubmitCommand(new CommandEnvelope(
            "op-note-1", session.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "TUR-001",
            CommandType.ADD_OPERATIONAL_LOG_NOTE, new Dictionary<string, string> { ["note"] = "Shift handoff: Monitoring TUR-001 bearing vibration overnight." }));
        Assert.True(noteRes.IsValid);

        // Step 3 ticks so gradual derate ramp (2 ticks) & feathering slew (2 ticks) both finish and emit completion milestones.
        for (int i = 0; i < 3; i++) await session.StepOnceAsync();

        var history = session.CurrentSnapshot.MasterHistory;
        var catalog = WindPark.Adapters.Catalog.MessageCatalog.Default;
        Assert.Contains(history, e => e.Notice?.NoticeTag == NoticeTag.OPERATOR_NOTE && catalog.FormatSummary(e).Contains("Shift handoff: Monitoring TUR-001"));
        Assert.Contains(history, e => e.Notice?.NoticeTag == NoticeTag.ADJUSTMENT && catalog.FormatSummary(e).Contains("Output derate ceiling set to 70%"));
        Assert.Contains(history, e => e.Notice?.NoticeTag == NoticeTag.ADJUSTMENT && catalog.FormatSummary(e).Contains("CONSERVATIVE_LOW_WEAR"));
        Assert.Contains(history, e => e.Channel == EventChannel.NOTICE && catalog.FormatSummary(e).Contains("derate cap ramp complete"));
        Assert.Contains(history, e => e.Channel == EventChannel.NOTICE && catalog.FormatSummary(e).Contains("Blade pitch profile applied"));
    }

    [Fact]
    public async Task OperationalLog_SupportsAllDispatchLocationsAndPreservesPlantWideForNotesAndMilestones()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        var dispatchLocations = DispatchCatalog.BuildAllLocations(initial.TurbineFleet.Turbines);

        // Dispatch location list must include turbines and non-turbine site locations, and must never list PLANT-WIDE as a location.
        Assert.Contains(dispatchLocations, l => l.LocationId == "TUR-001");
        Assert.Contains(dispatchLocations, l => l.LocationId == "SUB-001");
        Assert.Contains(dispatchLocations, l => l.LocationId == "BES-001");
        Assert.Contains(dispatchLocations, l => l.LocationId == "ADM-001");
        Assert.DoesNotContain(dispatchLocations, l => string.Equals(l.LocationId, "PLANT-WIDE", StringComparison.OrdinalIgnoreCase));

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new PlantBessGridEngine()
        ];

        await using var orch = new SimulationOrchestrator(42019UL, 1, initial, engines, enforceWallClockWatchdog: false);
        await using var session = new SimulationSessionHost("Operational Log Locations Test", orch);

        // Initial session milestone must still record PLANT-WIDE.
        Assert.Contains(
            session.CurrentSnapshot.MasterHistory,
            e => e.Notice?.NoticeTag == NoticeTag.SYSTEM && e.TargetEntityId == "PLANT-WIDE");

        // Plant-wide operator note (checked Plant-Wide checkbox -> null TargetEntityId -> recorded as PLANT-WIDE).
        var plantWideRes = session.SubmitCommand(new CommandEnvelope(
            "op-note-pw", session.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, null,
            CommandType.ADD_OPERATIONAL_LOG_NOTE, new Dictionary<string, string> { ["note"] = "Shift handoff: All site gates secured." }));
        Assert.True(plantWideRes.IsValid);

        // Non-turbine dispatch catalog location operator note (e.g., SUB-001 from DispatchCatalog.BuildAllLocations).
        var substationRes = session.SubmitCommand(new CommandEnvelope(
            "op-note-sub", session.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.ADD_OPERATIONAL_LOG_NOTE, new Dictionary<string, string> { ["note"] = "Visual oil gauge check nominal at main transformer." }));
        Assert.True(substationRes.IsValid);

        var history = session.CurrentSnapshot.MasterHistory;
        var catalog = WindPark.Adapters.Catalog.MessageCatalog.Default;
        Assert.Contains(history, e => e.Notice?.NoticeTag == NoticeTag.OPERATOR_NOTE && e.TargetEntityId == "PLANT-WIDE" && catalog.FormatSummary(e).Contains("All site gates secured"));
        Assert.Contains(history, e => e.Notice?.NoticeTag == NoticeTag.OPERATOR_NOTE && e.TargetEntityId == "SUB-001" && catalog.FormatSummary(e).Contains("Visual oil gauge check nominal"));
    }
}
