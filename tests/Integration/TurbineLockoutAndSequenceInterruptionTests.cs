using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using Xunit;

namespace WindPark.Tests.Integration;

/// <summary>
/// BL-119 Wave 1 (Suite 2 — Guards BL-135 Phase 3):
/// Exhaustive turbine lockout truth-table, mid-transition sequence interruption matrix,
/// and coverage of the 6 live previously-untested CommandTypes.
/// </summary>
public sealed class TurbineLockoutAndSequenceInterruptionTests
{
    private static SimulationOrchestrator CreateSim(
        Func<SimulationWorldState, SimulationWorldState>? mutator = null,
        double initialWindMps = 10.5,
        ulong seed = 119201UL)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: initialWindMps);
        if (mutator is not null)
        {
            world = mutator(world);
        }

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(events: [], wrenches: [], map: bundle.Map),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(
                economyProfile: bundle.Map.EconomyProfile,
                marketProfile: bundle.Map.SafeMarketProfile,
                mapMaxPads: bundle.Map.MaxPads)
        ];

        return new SimulationOrchestrator(
            masterSeed: seed,
            simulatedMinutesPerTick: 1,
            initialState: world,
            engines: engines,
            enforceWallClockWatchdog: false);
    }

    private static SimulationWorldState MutateFirstTurbine(
        SimulationWorldState world,
        Func<TurbineUnitState, TurbineUnitState> mutate) =>
        world with
        {
            TurbineFleet = world.TurbineFleet with
            {
                Turbines = world.TurbineFleet.Turbines
                    .Select((t, i) => i == 0 ? mutate(t) : t)
                    .ToList()
            }
        };

    [Theory]
    [InlineData("LOTO", true, false, false, false, false, false, "LOTO-203")]
    [InlineData("ESTOP", false, true, false, false, false, false, "LOCK-201")]
    [InlineData("PITCH_LOCKOUT", false, false, true, false, false, false, "PITCH-401")]
    [InlineData("LOTO_PLUS_ESTOP", true, true, false, false, false, false, "LOTO-203")]
    [InlineData("PLANT_EMERGENCY", false, false, false, true, false, false, "EMERG-202")]
    [InlineData("CATASTROPHIC", false, false, false, false, true, false, null)]
    [InlineData("NACELLE_FIRE", false, false, false, false, false, true, null)]
    public async Task TurbineRestartAndBreakerClose_AreBlockedByHardLockouts_NeverEnergizingTurbine(
        string scenarioName,
        bool lotoLocked,
        bool emergencyStopLockout,
        bool pitchLockout,
        bool plantEmergencyActive,
        bool catastrophicFailure,
        bool nacelleFireActive,
        string? expectedAlarmCode)
    {
        await using var orch = CreateSim(world =>
        {
            var next = MutateFirstTurbine(world, t => t with
            {
                OperationalState = lotoLocked ? TurbineOperationalState.LOTO_MAINTENANCE : TurbineOperationalState.FAULT_TRIP,
                ParkedByOperator = true,
                BreakerClosed = false,
                ActivePowerMw = 0.0,
                LotoLocked = lotoLocked,
                EmergencyStopLockout = emergencyStopLockout,
                PitchLockoutActive = pitchLockout,
                CatastrophicFailure = catastrophicFailure,
                NacelleFireActive = nacelleFireActive,
                Telemetry = t.SafeTelemetry with { RotorRpm = 0.0, PitchAngleDeg = 88.0, HoldingBrakeEngaged = true }
            });
            if (plantEmergencyActive)
            {
                next = next with
                {
                    PlantBessGrid = next.PlantBessGrid with
                    {
                        PlantEmergencyActive = true,
                        PlantEmergencyPhase = PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION
                    }
                };
            }
            return next;
        });

        string tid = orch.CurrentState.TurbineFleet.Turbines[0].TurbineId;

        // Attempt COMMAND_TURBINE_RESTART
        orch.EnqueueCommand(new CommandEnvelope(
            $"restart-{scenarioName}", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid,
            CommandType.COMMAND_TURBINE_RESTART, new Dictionary<string, string>()));
        var r1 = await orch.StepTickAsync();
        var u1 = r1.WorldState.TurbineFleet.Turbines[0];

        Assert.False(u1.BreakerClosed, $"[{scenarioName}] Restart MUST NOT close breaker under hard lockout.");
        Assert.Equal(0.0, u1.ActivePowerMw);
        Assert.Equal(TurbineTransitionPhase.NONE, u1.TransitionPhase);

        if (expectedAlarmCode is not null)
        {
            Assert.Contains(r1.EmittedEvents, e => e.AlarmCode == expectedAlarmCode && e.TargetEntityId == tid);
            Assert.Contains(r1.EmittedEvents, e => e.EventType == "ACTUATOR_RECEIPT"
                && e.EventId.Contains("COMMAND_TURBINE_RESTART-REJECTED", StringComparison.OrdinalIgnoreCase));
        }

        // Step 5 additional ticks -> must NEVER sneak into NOMINAL or energize
        for (int i = 0; i < 5; i++)
        {
            var rNext = await orch.StepTickAsync();
            var uNext = rNext.WorldState.TurbineFleet.Turbines[0];
            Assert.False(uNext.BreakerClosed, $"[{scenarioName}] Turbine breaker closed unexpectedly on tick {rNext.Tick}.");
            Assert.Equal(0.0, uNext.ActivePowerMw);
        }

        // Also attempt direct CLOSE_ELECTRICAL_BREAKER -> must remain open under all hard lockouts
        if (!plantEmergencyActive)
        {
            orch.EnqueueCommand(new CommandEnvelope(
                $"close-brk-{scenarioName}", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid,
                CommandType.CLOSE_ELECTRICAL_BREAKER, new Dictionary<string, string>()));
            var rBrk = await orch.StepTickAsync();
            Assert.False(rBrk.WorldState.TurbineFleet.Turbines[0].BreakerClosed,
                $"[{scenarioName}] CLOSE_ELECTRICAL_BREAKER MUST NOT close breaker under lockout.");
        }
    }

    [Theory]
    [InlineData("SPINNING_DOWN", "GRID_BLACKOUT")]
    [InlineData("SPINNING_DOWN", "FEEDER_OPEN")]
    [InlineData("SPINNING_DOWN", "PLANT_EMERGENCY")]
    [InlineData("SPINNING_DOWN", "PLC_REBOOT")]
    [InlineData("SPINNING_DOWN", "HIGH_WIND_CUTOUT")]
    [InlineData("STARTING_UP", "GRID_BLACKOUT")]
    [InlineData("STARTING_UP", "FEEDER_OPEN")]
    [InlineData("STARTING_UP", "PLANT_EMERGENCY")]
    [InlineData("STARTING_UP", "PLC_REBOOT")]
    [InlineData("STARTING_UP", "HIGH_WIND_CUTOUT")]
    [InlineData("YAW_UNTWIST", "GRID_BLACKOUT")]
    [InlineData("YAW_UNTWIST", "PLANT_EMERGENCY")]
    [InlineData("YAW_UNTWIST", "PLC_REBOOT")]
    [InlineData("EMERGENCY_SYS_ARM", "PLC_REBOOT")]
    public async Task MidTransitionSequenceInterruption_NeverLeavesStuckTransitionOrNaNTelemetry(
        string initialSequence,
        string disruption)
    {
        bool startParked = initialSequence is "STARTING_UP" or "YAW_UNTWIST" or "EMERGENCY_SYS_ARM";
        await using var orch = CreateSim(world => MutateFirstTurbine(world, t => t with
        {
            OperationalState = initialSequence == "EMERGENCY_SYS_ARM"
                ? TurbineOperationalState.LOTO_MAINTENANCE
                : (startParked ? TurbineOperationalState.PITCH_TO_FEATHER : TurbineOperationalState.NOMINAL),
            ParkedByOperator = startParked,
            BreakerClosed = !startParked,
            ActivePowerMw = startParked ? 0.0 : t.RatedPowerMw * 0.75,
            LotoLocked = initialSequence == "EMERGENCY_SYS_ARM",
            EmergencyStopLockout = initialSequence == "EMERGENCY_SYS_ARM",
            EmergencyInspectionCompleted = initialSequence == "EMERGENCY_SYS_ARM",
            EmergencyRepairCompleted = initialSequence == "EMERGENCY_SYS_ARM",
            Telemetry = t.SafeTelemetry with
            {
                CableTwistTurns = initialSequence == "YAW_UNTWIST" ? 2.50 : 0.25,
                RotorRpm = startParked ? 0.0 : 12.0,
                PitchAngleDeg = startParked ? 88.0 : 4.0,
                HoldingBrakeEngaged = startParked
            }
        }));

        string tid = orch.CurrentState.TurbineFleet.Turbines[0].TurbineId;

        // 1. Initiate the multi-tick sequence
        var initCmd = initialSequence switch
        {
            "SPINNING_DOWN" => CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK,
            "STARTING_UP" => CommandType.COMMAND_TURBINE_RESTART,
            "YAW_UNTWIST" => CommandType.COMMAND_YAW_UNTWIST,
            "EMERGENCY_SYS_ARM" => CommandType.ARM_TURBINE_EMERGENCY,
            _ => throw new ArgumentOutOfRangeException(nameof(initialSequence))
        };
        orch.EnqueueCommand(new CommandEnvelope(
            $"seq-init-{initialSequence}", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid,
            initCmd, new Dictionary<string, string>()));
        await orch.StepTickAsync();

        // 2. Inject the competing disruption mid-sequence on tick 1
        switch (disruption)
        {
            case "GRID_BLACKOUT":
                orch.EnqueueCommand(new CommandEnvelope(
                    "disrupt-blackout", orch.CurrentState.Tick, CommandIssuer.DEBUG_TOOLS, EngineId.PLANT_BESS_GRID, "SUB-001",
                    CommandType.DEBUG_GRID_ECONOMY_OVERRIDE, new Dictionary<string, string> { ["action"] = "FORCE_GRID_BLACKOUT" }));
                break;
            case "FEEDER_OPEN":
                orch.EnqueueCommand(new CommandEnvelope(
                    "disrupt-feeder", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "FDR-001",
                    CommandType.ISOLATE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
                break;
            case "PLANT_EMERGENCY":
                orch.EnqueueCommand(new CommandEnvelope(
                    "disrupt-p-emerg", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
                    CommandType.PLANT_EMERGENCY_STOP, new Dictionary<string, string>()));
                break;
            case "PLC_REBOOT":
                // For EMERGENCY_SYS_ARM, remove LOTO first is blocked while E-Stop is active, so reboot tests LOTO/E-Stop rejection safely
                orch.EnqueueCommand(new CommandEnvelope(
                    "disrupt-plc", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid,
                    CommandType.REBOOT_TURBINE_CONTROLLER, new Dictionary<string, string>()));
                break;
            case "HIGH_WIND_CUTOUT":
                orch.EnqueueCommand(new CommandEnvelope(
                    "disrupt-wind", orch.CurrentState.Tick, CommandIssuer.DEBUG_TOOLS, EngineId.WEATHER_SITE, null,
                    CommandType.DEBUG_SET_WEATHER, new Dictionary<string, string> { ["windSpeedMps"] = "28.5" }));
                break;
        }

        // 3. Advance 30 ticks and verify every tick stays finite, consistent, and never sticks in a finite TransitionPhase
        for (int i = 0; i < 30; i++)
        {
            var r = await orch.StepTickAsync();
            var u = r.WorldState.TurbineFleet.Turbines[0];

            Assert.True(double.IsFinite(u.ActivePowerMw), $"[{initialSequence}+{disruption}] NaN/Inf ActivePowerMw on tick {r.Tick}.");
            Assert.True(double.IsFinite(u.SafeTelemetry.RotorRpm), $"[{initialSequence}+{disruption}] NaN/Inf RotorRpm on tick {r.Tick}.");
            Assert.True(double.IsFinite(u.SafeTelemetry.PitchAngleDeg), $"[{initialSequence}+{disruption}] NaN/Inf PitchAngleDeg on tick {r.Tick}.");
            Assert.InRange(u.ActivePowerMw, 0.0, u.RatedPowerMw * 1.25);
            Assert.True(u.TransitionTicksRemaining >= 0, $"[{initialSequence}+{disruption}] Negative TransitionTicksRemaining.");

            // Snapshot projection must succeed cleanly on every tick during overlapping disruptions
            var snap = ScadaSnapshotProjector.Project(r.WorldState, r.EmittedEvents, r.SupervisionRecords, rawTickEvents: r.EmittedEvents);
            Assert.NotNull(snap.ActiveActuators);
        }

        var finalUnit = orch.CurrentState.TurbineFleet.Turbines[0];
        Assert.Equal(TurbineTransitionPhase.NONE, finalUnit.TransitionPhase);
        Assert.Equal(0, finalUnit.TransitionTicksRemaining);
        Assert.Equal(0, finalUnit.YawUntwistTicksRemaining);
    }

    [Fact]
    public async Task PreviouslyUntestedLiveCommands_ExecuteAndEnforceCapabilitiesCleanly()
    {
        await using var orch = CreateSim(initialWindMps: 10.5);
        string tid = orch.CurrentState.TurbineFleet.Turbines[0].TurbineId;

        // 1. SET_TURBINE_HVAC_COOLING_MODE
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-hvac-cool", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid,
            CommandType.SET_TURBINE_HVAC_COOLING_MODE, new Dictionary<string, string> { ["mode"] = nameof(HvacCoolingMode.ECO_OFF) }));

        // 2. SET_TURBINE_ENV_OVERRIDES
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-env-ov", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid,
            CommandType.SET_TURBINE_ENV_OVERRIDES, new Dictionary<string, string>
            {
                ["inheritFleet"] = "false",
                ["nightLowNoiseEnabled"] = "true"
            }));

        // 3. SET_TURBINE_REACTIVE_MODE
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-reactive", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid,
            CommandType.SET_TURBINE_REACTIVE_MODE, new Dictionary<string, string>
            {
                ["mode"] = nameof(ReactivePowerMode.AUTO_VOLTAGE_Q),
                ["targetMvar"] = "0.8"
            }));

        // 4. EXPAND_BESS_BLOCK (legacy instant command -> emits BESS-203 deprecation advisory without crashing)
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-bess-legacy", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001",
            CommandType.EXPAND_BESS_BLOCK, new Dictionary<string, string>()));

        var r1 = await orch.StepTickAsync();
        var u1 = r1.WorldState.TurbineFleet.Turbines[0];
        Assert.False(u1.SafeEnvironmentalOverrides.InheritFleet);
        Assert.True(u1.SafeEnvironmentalOverrides.NightLowNoiseEnabled);
        Assert.Contains(r1.EmittedEvents, e => e.AlarmCode == "BESS-203" && e.EventType == "BESS_EXPANSION_DEPRECATED");

        // 5. OPEN_ELECTRICAL_BREAKER -> opens breaker cleanly; CLOSE_ELECTRICAL_BREAKER -> recloses when unlocked
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-open-brk", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid,
            CommandType.OPEN_ELECTRICAL_BREAKER, new Dictionary<string, string>()));
        var rOpen = await orch.StepTickAsync();
        Assert.False(rOpen.WorldState.TurbineFleet.Turbines[0].BreakerClosed);

        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-close-brk", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid,
            CommandType.CLOSE_ELECTRICAL_BREAKER, new Dictionary<string, string>()));
        var rClose = await orch.StepTickAsync();
        Assert.True(rClose.WorldState.TurbineFleet.Turbines[0].BreakerClosed);
    }
}
