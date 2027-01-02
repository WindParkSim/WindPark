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

        // 3. Advance enough ticks (55 for physical 2.50-turn unwind + auto PLC re-alignment) and verify finite, non-stuck state.
        int settleTicks = initialSequence == "YAW_UNTWIST" ? 55 : 30;
        for (int i = 0; i < settleTicks; i++)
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
        Assert.False(finalUnit.IsYawUntwistSequenceActive);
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
                ["lowNoiseEnabled"] = "true"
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
        Assert.True(u1.SafeEnvironmentalOverrides.LowNoiseEnabled);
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

    [Theory]
    [InlineData(TurbineLockoutReason.StormBroadsideLockout, "YAW-405")]
    [InlineData(TurbineLockoutReason.YawBrakeDepletedLockout, "YAW-406")]
    public async Task HardwareFaultLockouts_BlockRestartAndBreakerClose_AndSurvivePlcReboot(
        TurbineLockoutReason hwLockout,
        string expectedAlarmCode)
    {
        await using var orch = CreateSim(world => MutateFirstTurbine(world, t => t with
        {
            OperationalState = TurbineOperationalState.FAULT_TRIP,
            BreakerClosed = false,
            ActivePowerMw = 0.0,
            LockoutReasons = TurbineLockoutReason.OperatorParked | hwLockout,
            Telemetry = t.SafeTelemetry with { RotorRpm = 0.0, PitchAngleDeg = 88.0, HoldingBrakeEngaged = true }
        }));

        string tid = orch.CurrentState.TurbineFleet.Turbines[0].TurbineId;

        // 1. Restart must be rejected with canonical hardware fault advisory code
        orch.EnqueueCommand(new CommandEnvelope(
            $"restart-{hwLockout}", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid,
            CommandType.COMMAND_TURBINE_RESTART, new Dictionary<string, string>()));
        var r1 = await orch.StepTickAsync();
        Assert.False(r1.WorldState.TurbineFleet.Turbines[0].BreakerClosed);
        Assert.Contains(r1.EmittedEvents, e => e.AlarmCode == expectedAlarmCode && e.TargetEntityId == tid);

        // 2. Direct CLOSE_ELECTRICAL_BREAKER must also be blocked
        orch.EnqueueCommand(new CommandEnvelope(
            $"close-brk-{hwLockout}", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid,
            CommandType.CLOSE_ELECTRICAL_BREAKER, new Dictionary<string, string>()));
        var r2 = await orch.StepTickAsync();
        Assert.False(r2.WorldState.TurbineFleet.Turbines[0].BreakerClosed);
        Assert.Contains(r2.EmittedEvents, e => e.AlarmCode == expectedAlarmCode && e.TargetEntityId == tid);

        // 3. Local PLC Reboot clears soft trips (GroundFaultTrip, YawTwistHang), NOT physical hardware fault lockouts
        Assert.True(TurbineLockoutPolicy.ClearPlcRebootResettableTrips(
            hwLockout | TurbineLockoutReason.GroundFaultTrip | TurbineLockoutReason.YawTwistHang).HasFlag(hwLockout));

        // 4. Reserved BL-114 BearingOverridableTrip allows explicit operator restart override when no hard/hardware lockout is set
        Assert.True(TurbineLockoutPolicy.AllowsRestartAsExplicitOverride(TurbineLockoutReason.BearingOverridableTrip));
        Assert.False(TurbineLockoutPolicy.AllowsRestartAsExplicitOverride(TurbineLockoutReason.BearingOverridableTrip | hwLockout));
    }

    [Fact]
    public void SaveMigrator_LiftsLegacyBooleanLockoutFields_IntoCanonicalJsonArrayWithZeroStandaloneBooleanKeys()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle);

        var doc = new WindPark.Persistence.SaveGameDocument(
            SchemaVersion: "0.5.0",
            SaveId: "wave3b-lockout-lift",
            MapId: bundle.Map.MapId,
            SavedAtIso: "2026-01-01T00:00:00Z",
            MasterSeed: bundle.Map.DefaultSeed,
            CurrentTick: 10,
            State: world,
            HistorianSummary: new WindPark.Persistence.SaveHistorianSummary(120, 0),
            MapTitle: bundle.Map.DisplayName,
            SimulatedMinutesPerTick: 1);

        string serialized = WindPark.Persistence.SaveGameSerializer.Serialize(doc);
        var root = System.Text.Json.Nodes.JsonNode.Parse(serialized)!.AsObject();
        var t0Obj = root["state"]!["turbineFleet"]!["turbines"]!.AsArray()[0]!.AsObject();

        // Simulate pre-Wave-3B save JSON carrying standalone boolean lockout properties instead of lockoutReasons[]
        t0Obj.Remove("lockoutReasons");
        t0Obj["lotoLocked"] = true;
        t0Obj["emergencyStopLockout"] = true;
        t0Obj["pitchLockoutActive"] = true;
        t0Obj["stormBroadsideDamageActive"] = true;
        t0Obj["groundFaultAlarm"] = true;
        t0Obj["parkedByOperator"] = true;
        t0Obj["highWindCutOutLatched"] = false;

        var migrated = WindPark.Persistence.SaveGameSerializer.Deserialize(root.ToJsonString());
        var mUnit = migrated.State.TurbineFleet.Turbines[0];

        Assert.True(mUnit.LotoLocked);
        Assert.True(mUnit.EmergencyStopLockout);
        Assert.True(mUnit.PitchLockoutActive);
        Assert.True(mUnit.StormBroadsideDamageActive);
        Assert.True(mUnit.GroundFaultAlarm);
        Assert.True(mUnit.ParkedByOperator);
        Assert.False(mUnit.HighWindCutOutLatched);

        var expectedMask = TurbineLockoutReason.Loto
            | TurbineLockoutReason.EmergencyStop
            | TurbineLockoutReason.PitchSafetyLockout
            | TurbineLockoutReason.StormBroadsideLockout
            | TurbineLockoutReason.GroundFaultTrip
            | TurbineLockoutReason.OperatorParked;
        Assert.Equal(expectedMask, mUnit.LockoutReasons);

        string reserialized = WindPark.Persistence.SaveGameSerializer.Serialize(migrated);
        var reserializedT0 = System.Text.Json.Nodes.JsonNode.Parse(reserialized)!["state"]!["turbineFleet"]!["turbines"]!.AsArray()[0]!.AsObject();
        Assert.True(reserializedT0.ContainsKey("lockoutReasons"));
        Assert.False(reserializedT0.ContainsKey("lotoLocked"));
        Assert.False(reserializedT0.ContainsKey("emergencyStopLockout"));
        Assert.False(reserializedT0.ContainsKey("pitchLockoutActive"));
        Assert.False(reserializedT0.ContainsKey("stormBroadsideDamageActive"));
        Assert.False(reserializedT0.ContainsKey("groundFaultAlarm"));
        Assert.False(reserializedT0.ContainsKey("parkedByOperator"));
        Assert.False(reserializedT0.ContainsKey("highWindCutOutLatched"));
    }

    [Fact]
    public async Task UnifiedControlLockouts_EnforceParkedDerateAndSubsystemTruthTableAcrossEngineStates()
    {
        // 1. Parked unit: Derate, Reactive/STATCOM, Pitch, Untwist, Heaters, HVAC, HWRT, Env Overrides, Reboot PLC allowed;
        //    Yaw Wake-Steering Offset rejected (yaw brake engaged).
        await using (var orch = CreateSim(world => MutateFirstTurbine(world, t => t with
        {
            OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
            ParkedByOperator = true,
            BreakerClosed = false,
            ActivePowerMw = 0.0,
            DerateCapPct = 100.0,
            Telemetry = t.SafeTelemetry with { RotorRpm = 0.0, PitchAngleDeg = 88.0, HoldingBrakeEngaged = true }
        })))
        {
            string tid = orch.CurrentState.TurbineFleet.Turbines[0].TurbineId;
            orch.EnqueueCommand(new CommandEnvelope("park-derate", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid,
                CommandType.SET_TURBINE_DERATE_CAP, new Dictionary<string, string> { ["derateCapPct"] = "70" }));
            orch.EnqueueCommand(new CommandEnvelope("park-pitch", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid,
                CommandType.SET_TURBINE_PITCH_ALGORITHM, new Dictionary<string, string> { ["algorithm"] = nameof(PitchFeatherAlgorithm.CONSERVATIVE_LOW_WEAR) }));
            orch.EnqueueCommand(new CommandEnvelope("park-yaw", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid,
                CommandType.SET_WAKE_STEERING_OFFSET, new Dictionary<string, string> { ["offsetDeg"] = "10" }));
            orch.EnqueueCommand(new CommandEnvelope("park-heat", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid,
                CommandType.SET_TURBINE_BLADE_HEATER_MODE, new Dictionary<string, string> { ["mode"] = nameof(BladeHeaterMode.MANUAL_ON) }));
            orch.EnqueueCommand(new CommandEnvelope("park-env", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid,
                CommandType.SET_TURBINE_ENV_OVERRIDES, new Dictionary<string, string> { ["lowNoiseEnabled"] = "true" }));

            var r = await orch.StepTickAsync();
            var u = r.WorldState.TurbineFleet.Turbines[0];
            Assert.Equal(70.0, u.TargetDerateCapPct ?? u.DerateCapPct, 1);
            Assert.Equal(PitchFeatherAlgorithm.CONSERVATIVE_LOW_WEAR, u.TargetPitchAlgorithm ?? u.PitchAlgorithm);
            Assert.Null(u.TargetWakeSteeringOffsetDeg);
            Assert.Equal(0.0, u.WakeSteeringOffsetDeg, 1);
            Assert.Contains(r.EmittedEvents, e => e.EventType == "ACTUATOR_RECEIPT"
                && e.EventId.Contains("SET_WAKE_STEERING_OFFSET-REJECTED", StringComparison.OrdinalIgnoreCase));
            Assert.True(u.SafeEnvironmentalOverrides.LowNoiseEnabled);
        }

        // 2. Spin-Down / Incomplete Spin-Up / Yaw Untwist: lock all PLC/actuator controls + Reboot PLC;
        //    keep Env Overrides accepted; keep Unit E-Stop accepted.
        TurbineTransitionPhase[] lockedPhases =
        [
            TurbineTransitionPhase.SPINNING_DOWN_PITCH,
            TurbineTransitionPhase.SPINNING_DOWN_BREAKER,
            TurbineTransitionPhase.SPINNING_DOWN_BRAKE,
            TurbineTransitionPhase.STARTING_BRAKE_RELEASE,
            TurbineTransitionPhase.STARTING_GRID_SYNC,
            TurbineTransitionPhase.YAW_UNTWISTING
        ];

        foreach (var phase in lockedPhases)
        {
            await using var orch = CreateSim(world => MutateFirstTurbine(world, t => t with
            {
                OperationalState = phase == TurbineTransitionPhase.YAW_UNTWISTING
                    ? TurbineOperationalState.YAW_CABLE_UNTWIST
                    : TurbineOperationalState.NOMINAL,
                ParkedByOperator = false,
                BreakerClosed = phase != TurbineTransitionPhase.YAW_UNTWISTING,
                PlcHeartbeatOk = true,
                TransitionPhase = phase,
                TransitionTicksRemaining = 4,
                TransitionTotalTicks = 4
            }));
            string tid = orch.CurrentState.TurbineFleet.Turbines[0].TurbineId;

            CommandType[] blockedCommands =
            [
                CommandType.SET_TURBINE_DERATE_CAP,
                CommandType.SET_TURBINE_REACTIVE_MODE,
                CommandType.SET_TURBINE_PITCH_ALGORITHM,
                CommandType.SET_WAKE_STEERING_OFFSET,
                CommandType.COMMAND_YAW_UNTWIST,
                CommandType.SET_TURBINE_BLADE_HEATER_MODE,
                CommandType.SET_TURBINE_HVAC_MODE,
                CommandType.SET_TURBINE_HVAC_COOLING_MODE,
                CommandType.SET_TURBINE_HIGH_WIND_MODE,
                CommandType.REBOOT_TURBINE_CONTROLLER,
                CommandType.OPEN_ELECTRICAL_BREAKER,
                CommandType.CLOSE_ELECTRICAL_BREAKER
            ];

            int seq = 0;
            foreach (var cmdType in blockedCommands)
            {
                var payload = cmdType switch
                {
                    CommandType.SET_TURBINE_DERATE_CAP => new Dictionary<string, string> { ["derateCapPct"] = "70" },
                    CommandType.SET_TURBINE_REACTIVE_MODE => new Dictionary<string, string> { ["mode"] = nameof(ReactivePowerMode.AUTO_VOLTAGE_Q) },
                    CommandType.SET_TURBINE_PITCH_ALGORITHM => new Dictionary<string, string> { ["algorithm"] = nameof(PitchFeatherAlgorithm.CONSERVATIVE_LOW_WEAR) },
                    CommandType.SET_WAKE_STEERING_OFFSET => new Dictionary<string, string> { ["offsetDeg"] = "10" },
                    CommandType.SET_TURBINE_BLADE_HEATER_MODE => new Dictionary<string, string> { ["mode"] = nameof(BladeHeaterMode.MANUAL_ON) },
                    CommandType.SET_TURBINE_HVAC_MODE => new Dictionary<string, string> { ["mode"] = nameof(HvacRecirculationMode.SMOKE_RECIRC) },
                    CommandType.SET_TURBINE_HVAC_COOLING_MODE => new Dictionary<string, string> { ["mode"] = nameof(HvacCoolingMode.ECO_OFF) },
                    CommandType.SET_TURBINE_HIGH_WIND_MODE => new Dictionary<string, string> { ["mode"] = nameof(HighWindOperationMode.STANDARD_CUTOUT) },
                    _ => new Dictionary<string, string>()
                };
                orch.EnqueueCommand(new CommandEnvelope($"blk-{phase}-{seq++}", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid, cmdType, payload));
            }
            orch.EnqueueCommand(new CommandEnvelope($"env-{phase}", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid,
                CommandType.SET_TURBINE_ENV_OVERRIDES, new Dictionary<string, string> { ["lowNoiseEnabled"] = "true" }));

            var r = await orch.StepTickAsync();
            foreach (var cmdType in blockedCommands)
            {
                Assert.Contains(r.EmittedEvents, e =>
                    e.EventType == "ACTUATOR_RECEIPT"
                    && e.EventId.Contains($"{cmdType}-REJECTED", StringComparison.OrdinalIgnoreCase));
            }
            Assert.True(r.WorldState.TurbineFleet.Turbines[0].SafeEnvironmentalOverrides.LowNoiseEnabled);
        }

        // 3. PLC Comms Loss (!PlcHeartbeatOk) during Spin-Down: Reboot PLC MUST remain allowed for recovery.
        await using (var orch = CreateSim(world => MutateFirstTurbine(world, t => t with
        {
            ParkedByOperator = false,
            BreakerClosed = true,
            PlcHeartbeatOk = false,
            TransitionPhase = TurbineTransitionPhase.SPINNING_DOWN_PITCH,
            TransitionTicksRemaining = 3,
            TransitionTotalTicks = 3
        })))
        {
            string tid = orch.CurrentState.TurbineFleet.Turbines[0].TurbineId;
            orch.EnqueueCommand(new CommandEnvelope("recover-plc", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid,
                CommandType.REBOOT_TURBINE_CONTROLLER, new Dictionary<string, string>()));
            var r = await orch.StepTickAsync();
            Assert.Equal(TurbineTransitionPhase.PLC_REBOOTING, r.WorldState.TurbineFleet.Turbines[0].TransitionPhase);
        }

        // 4. LOTO: lock all controls (except REMOVE_TURBINE_LOTO and SET_TURBINE_ENV_OVERRIDES).
        await using (var orch = CreateSim(world => MutateFirstTurbine(world, t => t with
        {
            OperationalState = TurbineOperationalState.LOTO_MAINTENANCE,
            LotoLocked = true,
            ParkedByOperator = true,
            BreakerClosed = false
        })))
        {
            string tid = orch.CurrentState.TurbineFleet.Turbines[0].TurbineId;
            orch.EnqueueCommand(new CommandEnvelope("loto-heat", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid,
                CommandType.SET_TURBINE_BLADE_HEATER_MODE, new Dictionary<string, string> { ["mode"] = nameof(BladeHeaterMode.MANUAL_ON) }));
            orch.EnqueueCommand(new CommandEnvelope("loto-hvac", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid,
                CommandType.SET_TURBINE_HVAC_MODE, new Dictionary<string, string> { ["mode"] = nameof(HvacRecirculationMode.SMOKE_RECIRC) }));
            orch.EnqueueCommand(new CommandEnvelope("loto-react", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid,
                CommandType.SET_TURBINE_REACTIVE_MODE, new Dictionary<string, string> { ["mode"] = nameof(ReactivePowerMode.AUTO_VOLTAGE_Q) }));
            orch.EnqueueCommand(new CommandEnvelope("loto-env", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid,
                CommandType.SET_TURBINE_ENV_OVERRIDES, new Dictionary<string, string> { ["lowNoiseEnabled"] = "true" }));

            var r = await orch.StepTickAsync();
            Assert.Contains(r.EmittedEvents, e => e.EventId.Contains("SET_TURBINE_BLADE_HEATER_MODE-REJECTED", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(r.EmittedEvents, e => e.EventId.Contains("SET_TURBINE_HVAC_MODE-REJECTED", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(r.EmittedEvents, e => e.EventId.Contains("SET_TURBINE_REACTIVE_MODE-REJECTED", StringComparison.OrdinalIgnoreCase));
            Assert.True(r.WorldState.TurbineFleet.Turbines[0].SafeEnvironmentalOverrides.LowNoiseEnabled);
        }
    }

    [Fact]
    public async Task GroundFaultAlarm_BlocksRestartAndBreakerClose_UntilPlcRebootClearsSoftTrip()
    {
        await using var orch = CreateSim(world => MutateFirstTurbine(world, t => t with
        {
            OperationalState = TurbineOperationalState.FAULT_TRIP,
            ParkedByOperator = true,
            BreakerClosed = false,
            ActivePowerMw = 0.0,
            GroundFaultAlarm = true,
            Telemetry = t.SafeTelemetry with { RotorRpm = 0.0, PitchAngleDeg = 88.0, HoldingBrakeEngaged = true }
        }));

        string tid = orch.CurrentState.TurbineFleet.Turbines[0].TurbineId;

        // 1. COMMAND_TURBINE_RESTART must be REJECTED with ELEC-402 instead of entering STARTING_BRAKE_RELEASE.
        orch.EnqueueCommand(new CommandEnvelope(
            "gf-restart", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid,
            CommandType.COMMAND_TURBINE_RESTART, new Dictionary<string, string>()));
        var rRestart = await orch.StepTickAsync();
        var uRestart = rRestart.WorldState.TurbineFleet.Turbines[0];

        Assert.False(uRestart.BreakerClosed);
        Assert.Equal(TurbineTransitionPhase.NONE, uRestart.TransitionPhase);
        Assert.True(uRestart.GroundFaultAlarm);
        Assert.Contains(rRestart.EmittedEvents, e => e.AlarmCode == "ELEC-402" && e.TargetEntityId == tid);
        Assert.Contains(rRestart.EmittedEvents, e => e.EventType == "ACTUATOR_RECEIPT"
            && e.EventId.Contains("COMMAND_TURBINE_RESTART-REJECTED", StringComparison.OrdinalIgnoreCase));

        // 2. Direct CLOSE_ELECTRICAL_BREAKER must also be REJECTED with ELEC-402.
        orch.EnqueueCommand(new CommandEnvelope(
            "gf-brk-close", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid,
            CommandType.CLOSE_ELECTRICAL_BREAKER, new Dictionary<string, string>()));
        var rBrk = await orch.StepTickAsync();
        var uBrk = rBrk.WorldState.TurbineFleet.Turbines[0];

        Assert.False(uBrk.BreakerClosed);
        Assert.True(uBrk.GroundFaultAlarm);
        Assert.Contains(rBrk.EmittedEvents, e => e.AlarmCode == "ELEC-402" && e.TargetEntityId == tid);
        Assert.Contains(rBrk.EmittedEvents, e => e.EventType == "ACTUATOR_RECEIPT"
            && e.EventId.Contains("CLOSE_ELECTRICAL_BREAKER-REJECTED", StringComparison.OrdinalIgnoreCase));

        // 3. Closed-loop recovery: local PLC reboot clears the soft GroundFaultTrip and allows restart.
        orch.EnqueueCommand(new CommandEnvelope(
            "gf-plc-reboot", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid,
            CommandType.REBOOT_TURBINE_CONTROLLER, new Dictionary<string, string>()));

        bool rebootCleared = false;
        for (int i = 0; i < 20; i++)
        {
            var rStep = await orch.StepTickAsync();
            var uStep = rStep.WorldState.TurbineFleet.Turbines[0];
            if (!uStep.GroundFaultAlarm && uStep.TransitionPhase != TurbineTransitionPhase.PLC_REBOOTING)
            {
                rebootCleared = true;
                break;
            }
        }
        Assert.True(rebootCleared, "Local PLC reboot must clear soft GroundFaultTrip lockout.");

        orch.EnqueueCommand(new CommandEnvelope(
            "gf-restart-after-reboot", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid,
            CommandType.COMMAND_TURBINE_RESTART, new Dictionary<string, string>()));
        var rAfter = await orch.StepTickAsync();
        var uAfter = rAfter.WorldState.TurbineFleet.Turbines[0];
        Assert.DoesNotContain(rAfter.EmittedEvents, e => e.EventType == "ACTUATOR_RECEIPT"
            && e.EventId.Contains("COMMAND_TURBINE_RESTART-REJECTED", StringComparison.OrdinalIgnoreCase));
        Assert.True(
            uAfter.BreakerClosed || TurbineLockoutPolicy.IsStarting(uAfter.TransitionPhase),
            $"Expected unit to start or close breaker after PLC reboot cleared GroundFaultTrip, got Phase={uAfter.TransitionPhase}, Breaker={uAfter.BreakerClosed}.");
    }

    [Fact]
    public async Task NwsWeatherBulletins_AndSys310MetPrefix_UseCleanPlayerFacingCopy()
    {
        var haboob = new ScheduledWeatherQueueEntry(
            "hab-1", NwsWeatherHazardKind.HABOOB_DUST_STORM, null, true, 1000, 1180, 18.0, 26.0, 0.0, 2.0, 12.0, 20.0);
        var smoke = new ScheduledWeatherQueueEntry(
            "smk-1", NwsWeatherHazardKind.WILDFIRE_SMOKE_RED_FLAG, null, true, 1000, 1180, 15.0, 22.0, 0.0, 4.0, 10.0, 35.0);

        string habMsg = NwsWeatherBulletinFormatter.FormatSevereBulletin("nevada-mojave-desert", haboob, NwsAlertTier.ADVISORY, 100, 1, 60, 28.0);
        string smkMsg = NwsWeatherBulletinFormatter.FormatSevereBulletin("california-coastal-basin", smoke, NwsAlertTier.ADVISORY, 100, 1, 60, 24.0);

        Assert.Contains("Smoke Recirculation", habMsg);
        Assert.DoesNotContain("SMOKE_RECIRC", habMsg, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Smoke Recirculation", smkMsg);
        Assert.DoesNotContain("SMOKE_RECIRC", smkMsg, StringComparison.OrdinalIgnoreCase);

        // SYS-310 on greenfield MET-001 must prefix with "MET-001:", not "MET-001-RTU:".
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nevada-mojave-desert");
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var brownoutEv = TestEventFactory.Create(
            "ev-sys310-met", 1, EngineId.CHAOS_ENGINE, "SUB-001", EventTypes.InternalEventEffect,
            AlarmSeverity.WARNING, EventVisibility.INTERNAL_BUS_ONLY, null, "DC bus brownout",
            new Dictionary<string, string> { ["eventId"] = "ot-controller-dc-bus-brownout" });
        var wxEngine = new WeatherSiteEngine(enableDynamicRainFronts: false);
        var res = await wxEngine.ExecuteTickAsync(
            new EngineTickInput(1, 1, world, [], [brownoutEv], new WindPark.Core.Rng.DeterministicRng(42UL, "wx", 1)),
            CancellationToken.None);
        var sys310 = Assert.Single(res.EmittedEvents, e => e.AlarmCode == "SYS-310");
        string rendered = WindPark.Adapters.Catalog.MessageCatalog.LoadFromDisk().FormatSummary(sys310);
        Assert.StartsWith("MET-001:", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("MET-001-RTU:", rendered, StringComparison.Ordinal);
    }
}
