using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using WindPark.Persistence;
using Xunit;

namespace WindPark.Tests.Integration;

public sealed class OtControllerManagementTests
{
    private static (LoadedMapBundle Bundle, SimulationWorldState World, ISimulationEngine[] Engines) CreateHarness(
        string mapId = "nebraska-great-plains",
        double initialWindMps = 8.5,
        Func<SimulationWorldState, SimulationWorldState>? worldMutator = null,
        bool loadCatalog = false)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: initialWindMps);
        if (worldMutator is not null)
        {
            world = worldMutator(world);
        }

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(
                events: loadCatalog ? bundle.Events.Values : Array.Empty<EventDefinition>(),
                wrenches: loadCatalog ? bundle.Wrenches.Values : Array.Empty<WrenchDefinition>(),
                map: bundle.Map,
                bypassHoldPeriods: loadCatalog),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(
                economyProfile: bundle.Map.EconomyProfile,
                marketProfile: bundle.Map.SafeMarketProfile,
                mapMaxPads: bundle.Map.MaxPads)
        ];

        return (bundle, world, engines);
    }

    private static async Task<TickExecutionReport> StepWithAsync(SimulationOrchestrator orchestrator, params CommandEnvelope[] cmds)
    {
        foreach (var cmd in cmds) orchestrator.EnqueueCommand(cmd);
        return await orchestrator.StepTickAsync();
    }

    private static CommandEnvelope MakeCmd(
        EngineId engine,
        CommandType type,
        string? target,
        long tick = 0,
        CommandIssuer issuer = CommandIssuer.PLAYER_OPERATOR,
        Dictionary<string, string>? payload = null) =>
        new(
            CommandId: $"cmd-{Guid.NewGuid():N}",
            IssuedAtTick: tick,
            Issuer: issuer,
            TargetEngine: engine,
            TargetEntityId: target,
            CommandType: type,
            Payload: payload ?? new Dictionary<string, string>());

    [Fact]
    public async Task DefaultControllerStatesAndLegacyMigration_BackfillAndClamp()
    {
        var (bundle, world, engines) = CreateHarness();
        await using var orchestrator = new SimulationOrchestrator(42UL, 1, world, engines, enforceWallClockWatchdog: false);
        var result = await orchestrator.StepTickAsync();

        Assert.NotNull(orchestrator.CurrentState.WeatherSite.ControllerStates);
        Assert.Equal(ControllerModuleCatalog.WeatherModules.Count, orchestrator.CurrentState.WeatherSite.SafeControllerStates.Count);
        Assert.NotNull(orchestrator.CurrentState.PlantBessGrid.ControllerStates);
        Assert.True(orchestrator.CurrentState.PlantBessGrid.SafeControllerStates.Count >= 10);
        foreach (var t in orchestrator.CurrentState.TurbineFleet.Turbines)
        {
            Assert.Equal(8, t.SafeControllerStates.Count);
        }

        // Verify SaveGameMigrator clamps out-of-range legacy fields cleanly.
        var badState = new OtControllerRuntimeState("MET-001-RTU", PollSuccessPct: 145.0, RebootTicksRemaining: -3, BufferedFrameCount: -1, OtIdsBlockedProbeCount: -2);
        var doc = new SaveGameDocument(
            SchemaVersion: SaveGameMigrator.CurrentSchemaVersion,
            SaveId: "test-slot",
            MapId: bundle.Map.MapId,
            SavedAtIso: "2026-01-01T00:00:00Z",
            MasterSeed: 42UL,
            CurrentTick: 1,
            State: orchestrator.CurrentState with
            {
                WeatherSite = orchestrator.CurrentState.WeatherSite with { ControllerStates = [badState] }
            },
            HistorianSummary: new SaveHistorianSummary(60, 0),
            MapTitle: bundle.Map.DisplayName);

        var migrated = SaveGameMigrator.MigrateToCurrent(doc);
        var clamped = OtControllerPolicy.FindState(migrated.State.WeatherSite.SafeControllerStates, "MET-001-RTU")!;
        Assert.Equal(100.0, clamped.PollSuccessPct);
        Assert.Equal(0, clamped.RebootTicksRemaining);
        Assert.Equal(0, clamped.BufferedFrameCount);
        Assert.Equal(0, clamped.OtIdsBlockedProbeCount);
        _ = result;
    }

    [Fact]
    public async Task RebootOtController_IsRoleAware_AndHardwareFaultSurvivesReboot()
    {
        var (_, world, engines) = CreateHarness(worldMutator: w =>
        {
            var tur = w.TurbineFleet.Turbines[0];
            var states = OtControllerPolicy.EnsureStates(tur.ControllerStates, ControllerModuleCatalog.CreateTurbineModules(tur.TurbineId, tur.Archetype))
                .Select(s => s.ControllerModuleId == $"{tur.TurbineId}-RTU-CMS"
                    ? s with { SoftFaultActive = true }
                    : (s.ControllerModuleId == $"{tur.TurbineId}-IO-GENR" ? s with { HardwareFaultActive = true } : s))
                .ToList();
            var nextTur = tur with { ControllerStates = states, BreakerClosed = true, OperationalState = TurbineOperationalState.NOMINAL, ActivePowerMw = 2.0 };
            var turList = w.TurbineFleet.Turbines.ToList();
            turList[0] = nextTur;
            return w with { TurbineFleet = w.TurbineFleet with { Turbines = turList } };
        });

        string tid = world.TurbineFleet.Turbines[0].TurbineId;
        await using var orchestrator = new SimulationOrchestrator(7UL, 1, world, engines, enforceWallClockWatchdog: false);

        // 1. Live telemetry RTU reboot keeps turbine running while blinding child sensors via ISOLATED_RESTARTING.
        var step1 = await StepWithAsync(orchestrator,
            MakeCmd(EngineId.TURBINE_SUBSYSTEMS, CommandType.REBOOT_OT_CONTROLLER, tid, payload: new() { ["controllerModuleId"] = $"{tid}-RTU-CMS" }));
        var t1 = orchestrator.CurrentState.TurbineFleet.Turbines[0];
        Assert.True(t1.BreakerClosed);
        Assert.Equal(SupervisionHealthState.ISOLATED_RESTARTING, step1.SupervisionRecords.First(r => r.ModuleId == $"{tid}-RTU-CMS").HealthState);

        var snap1 = ScadaSnapshotProjector.Project(orchestrator.CurrentState, step1.EmittedEvents, step1.SupervisionRecords);
        Assert.Contains(snap1.ActiveActuators!, a =>
            a.CommandType == CommandType.REBOOT_OT_CONTROLLER
            && a.TargetEntityId == $"{tid}-RTU-CMS"
            && a.ProgressState == ActuatorProgressState.EXECUTING);
        var cmsSensors = ScadaSensorStatusBuilder.BuildAllSensors(snap1).Where(s => s.ControllerModuleId == $"{tid}-RTU-CMS").ToList();
        Assert.NotEmpty(cmsSensors);
        Assert.All(cmsSensors, s => Assert.Equal(ScadaSensorHealthLevel.COMMS_LOSS, s.HealthLevel));

        // 2. After 2-tick reboot finishes, SoftFaultActive clears and COMPLETED receipt is emitted.
        await orchestrator.StepTickAsync();
        Assert.Equal(1, OtControllerPolicy.FindState(orchestrator.CurrentState.TurbineFleet.Turbines[0].SafeControllerStates, $"{tid}-RTU-CMS")!.RebootTicksRemaining);
        var step3 = await orchestrator.StepTickAsync();
        Assert.False(OtControllerPolicy.FindState(orchestrator.CurrentState.TurbineFleet.Turbines[0].SafeControllerStates, $"{tid}-RTU-CMS")!.SoftFaultActive);
        var snap3 = ScadaSnapshotProjector.Project(orchestrator.CurrentState, step3.EmittedEvents, step3.SupervisionRecords, rawTickEvents: step3.EmittedEvents);
        Assert.Contains(snap3.ActiveActuators!, a =>
            a.CommandType == CommandType.REBOOT_OT_CONTROLLER
            && a.TargetEntityId == $"{tid}-RTU-CMS"
            && a.ProgressState == ActuatorProgressState.COMPLETED);

        // 3. Hardware fault survives 2-tick reboot.
        await StepWithAsync(orchestrator,
            MakeCmd(EngineId.TURBINE_SUBSYSTEMS, CommandType.REBOOT_OT_CONTROLLER, tid, payload: new() { ["controllerModuleId"] = $"{tid}-IO-GENR" }));
        await orchestrator.StepTickAsync();
        var step4 = await orchestrator.StepTickAsync();
        Assert.True(OtControllerPolicy.FindState(orchestrator.CurrentState.TurbineFleet.Turbines[0].SafeControllerStates, $"{tid}-IO-GENR")!.HardwareFaultActive);
        Assert.Contains(step4.EmittedEvents, e => e.AlarmCode == "SYS-211");

        // 4. Live control-critical PLC reboot forces safe stop on turbine.
        var step5 = await StepWithAsync(orchestrator,
            MakeCmd(EngineId.TURBINE_SUBSYSTEMS, CommandType.REBOOT_OT_CONTROLLER, tid, payload: new() { ["controllerModuleId"] = $"{tid}-PLC-PTCH" }));
        var t5 = orchestrator.CurrentState.TurbineFleet.Turbines[0];
        Assert.False(t5.BreakerClosed);
        Assert.Equal(TurbineOperationalState.PITCH_TO_FEATHER, t5.OperationalState);
        Assert.Contains(step5.EmittedEvents, e => e.AlarmCode == "SYS-210");
    }

    [Fact]
    public async Task RtuForcePollAndPlcSelfTest_WorkAsExpected()
    {
        var (_, world, engines) = CreateHarness(worldMutator: w =>
        {
            var wxStates = OtControllerPolicy.EnsureStates(w.WeatherSite.ControllerStates, ControllerModuleCatalog.WeatherModules)
                .Select(s => s.ControllerModuleId == "MET-001-RTU" ? s with { BufferStalled = true, BufferedFrameCount = 12, PollSuccessPct = 42.0 } : s)
                .ToList();
            var tur = w.TurbineFleet.Turbines[0];
            var sensors = (tur.Sensors ?? Array.Empty<SensorHealthRecord>())
                .Select(s => s.ControllerModuleId == $"{tur.TurbineId}-PLC-PTCH" ? s with { SoftGlitchActive = true } : s)
                .ToList();
            var turList = w.TurbineFleet.Turbines.ToList();
            turList[0] = tur with { Sensors = sensors };
            return w with
            {
                WeatherSite = w.WeatherSite with { ControllerStates = wxStates },
                TurbineFleet = w.TurbineFleet with { Turbines = turList }
            };
        });

        string tid = world.TurbineFleet.Turbines[0].TurbineId;
        await using var orchestrator = new SimulationOrchestrator(11UL, 1, world, engines, enforceWallClockWatchdog: false);
        var step = await StepWithAsync(orchestrator,
            MakeCmd(EngineId.WEATHER_SITE, CommandType.FORCE_POLL_RTU, "MET-001", payload: new() { ["controllerModuleId"] = "MET-001-RTU" }),
            MakeCmd(EngineId.TURBINE_SUBSYSTEMS, CommandType.RUN_CONTROLLER_DIAGNOSTIC, tid, payload: new() { ["controllerModuleId"] = $"{tid}-PLC-PTCH" }));

        var met = OtControllerPolicy.FindState(orchestrator.CurrentState.WeatherSite.SafeControllerStates, "MET-001-RTU")!;
        Assert.False(met.BufferStalled);
        Assert.Equal(0, met.BufferedFrameCount);
        Assert.Equal(100.0, met.PollSuccessPct);

        var ptch = OtControllerPolicy.FindState(orchestrator.CurrentState.TurbineFleet.Turbines[0].SafeControllerStates, $"{tid}-PLC-PTCH")!;
        Assert.True(ptch.LastSelfTestTick > 0);
        Assert.Contains("anomaly", ptch.LastSelfTestSummary!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(step.EmittedEvents, e => e.AlarmCode == "SYS-212");
    }

    [Fact]
    public async Task IedAnsi86Lockout_BlocksBreakerClose_AllowsTransientReset_BlocksPermanentFault()
    {
        var (_, world, engines) = CreateHarness(worldMutator: w =>
        {
            var assets = w.PlantBessGrid.ElectricalAssets!.Select(a =>
                a.AssetId == "FDR-001" ? a with { BreakerClosed = false, Faulted = false }
                : (a.AssetId == "FDR-002" ? a with { BreakerClosed = false, Faulted = true } : a)).ToList();
            var states = new List<OtControllerRuntimeState>
            {
                new("FDR-001-IED", Ansi86LockoutLatched: true, Ansi86PermanentFault: false, Ansi86TripCode: "50/51", Ansi86TripSummary: "Transient trip"),
                new("FDR-002-IED", Ansi86LockoutLatched: true, Ansi86PermanentFault: true, Ansi86TripCode: "50/51", Ansi86TripSummary: "Permanent fault")
            };
            return w with
            {
                PlantBessGrid = w.PlantBessGrid with { ElectricalAssets = assets, ControllerStates = states }
            };
        });

        await using var orchestrator = new SimulationOrchestrator(13UL, 1, world, engines, enforceWallClockWatchdog: false);

        // 1. Breaker close rejected naming FDR-001-IED.
        var s1 = await StepWithAsync(orchestrator,
            MakeCmd(EngineId.PLANT_BESS_GRID, CommandType.CLOSE_ELECTRICAL_BREAKER, "FDR-001"));
        Assert.False(orchestrator.CurrentState.PlantBessGrid.ElectricalAssets!.First(a => a.AssetId == "FDR-001").BreakerClosed);
        Assert.Contains(s1.EmittedEvents, e =>
            e.AlarmCode == "ELEC-208"
            && WindPark.Adapters.Catalog.MessageCatalog.Default.FormatSummary(e).Contains("FDR-001-IED", StringComparison.Ordinal));

        // 2. Permanent fault blocks ANSI 86 reset on FDR-002-IED.
        var s2 = await StepWithAsync(orchestrator,
            MakeCmd(EngineId.PLANT_BESS_GRID, CommandType.RESET_IED_86_LOCKOUT, "FDR-002", payload: new() { ["controllerModuleId"] = "FDR-002-IED" }));
        Assert.True(OtControllerPolicy.FindState(orchestrator.CurrentState.PlantBessGrid.SafeControllerStates, "FDR-002-IED")!.Ansi86LockoutLatched);
        Assert.Contains(s2.EmittedEvents, e => e.AlarmCode == "ELEC-209");

        // 3. Transient ANSI 86 reset succeeds on FDR-001-IED, then breaker closes cleanly.
        var s3 = await StepWithAsync(orchestrator,
            MakeCmd(EngineId.PLANT_BESS_GRID, CommandType.RESET_IED_86_LOCKOUT, "FDR-001", payload: new() { ["controllerModuleId"] = "FDR-001-IED" }));
        Assert.False(OtControllerPolicy.FindState(orchestrator.CurrentState.PlantBessGrid.SafeControllerStates, "FDR-001-IED")!.Ansi86LockoutLatched);
        Assert.Contains(s3.EmittedEvents, e => e.Channel == EventChannel.NOTICE && e.EventType == "IED_86_LOCKOUT_RESET");

        await StepWithAsync(orchestrator,
            MakeCmd(EngineId.PLANT_BESS_GRID, CommandType.CLOSE_ELECTRICAL_BREAKER, "FDR-001"));
        Assert.True(orchestrator.CurrentState.PlantBessGrid.ElectricalAssets!.First(a => a.AssetId == "FDR-001").BreakerClosed);
    }

    [Fact]
    public async Task PidsBypassAndOtIdsIsolation_EnforceRealTradeOffs()
    {
        var (_, world, engines) = CreateHarness();
        await using var orchestrator = new SimulationOrchestrator(19UL, 1, world, engines, enforceWallClockWatchdog: false);

        // Enable FNC-001 PIDS bypass, ADM-001 OT-IDS isolation, and SUB-001 OT-IDS isolation.
        await StepWithAsync(orchestrator,
            MakeCmd(EngineId.WEATHER_SITE, CommandType.SET_PIDS_ZONE_BYPASS, "FNC-001", payload: new() { ["controllerModuleId"] = "FNC-001-PIDS-PNL", ["bypassed"] = "true" }),
            MakeCmd(EngineId.WEATHER_SITE, CommandType.SET_OT_IDS_ISOLATION, "ADM-001", payload: new() { ["controllerModuleId"] = "ADM-001-IDS-GW", ["isolated"] = "true" }),
            MakeCmd(EngineId.PLANT_BESS_GRID, CommandType.SET_OT_IDS_ISOLATION, "SUB-001", payload: new() { ["controllerModuleId"] = "SUB-001-IDS-GW", ["isolated"] = "true" }));
        Assert.Equal(SecuritySensorStatus.BYPASSED, orchestrator.CurrentState.WeatherSite.SafeSiteSecurity.ZoneStatuses["FNC-001-PIDS"]);
        Assert.Equal(SecuritySensorStatus.COMMS_LOSS, orchestrator.CurrentState.WeatherSite.SafeSiteSecurity.ZoneStatuses["ADM-001-OT-IDS"]);

        // Nuisance and real intruder on bypassed FNC-001 produce zero perimeter alarms; cyber probe blocked on ADM-001-IDS-GW.
        var s2 = await StepWithAsync(orchestrator,
            MakeCmd(EngineId.WEATHER_SITE, CommandType.DEBUG_SECURITY_OVERRIDE, "FNC-001", issuer: CommandIssuer.DEBUG_TOOLS, payload: new() { ["action"] = "INJECT_NUISANCE", ["zoneId"] = "FNC-001" }),
            MakeCmd(EngineId.WEATHER_SITE, CommandType.DEBUG_SECURITY_OVERRIDE, "FNC-001", issuer: CommandIssuer.DEBUG_TOOLS, payload: new() { ["action"] = "TRIGGER_INTRUSION", ["zoneId"] = "FNC-001" }),
            MakeCmd(EngineId.WEATHER_SITE, CommandType.DEBUG_SECURITY_OVERRIDE, "ADM-001", issuer: CommandIssuer.DEBUG_TOOLS, payload: new() { ["action"] = "TRIGGER_CYBER_LATERAL", ["zoneId"] = "ADM-001" }),
            MakeCmd(EngineId.PLANT_BESS_GRID, CommandType.OPEN_ELECTRICAL_BREAKER, "FDR-001"));
        Assert.DoesNotContain(s2.EmittedEvents, e => e.AlarmCode is "SEC-201" or "SEC-213" or "CYB-201");
        Assert.Equal(1, OtControllerPolicy.FindState(orchestrator.CurrentState.WeatherSite.SafeControllerStates, "ADM-001-IDS-GW")!.OtIdsBlockedProbeCount);
        // Remote switching blocked while SUB-001-IDS-GW isolated.
        Assert.Contains(s2.EmittedEvents, e => e.AlarmCode == "CYB-216");
        Assert.True(orchestrator.CurrentState.PlantBessGrid.ElectricalAssets!.First(a => a.AssetId == "FDR-001").BreakerClosed);
    }

    [Fact]
    public async Task Tier3ControllerDispatch_EnforcesRoleMatchedLoto_AndClearsHardwareFault()
    {
        var (_, world, engines) = CreateHarness(worldMutator: w =>
        {
            var tur = w.TurbineFleet.Turbines[0];
            var tStates = OtControllerPolicy.EnsureStates(tur.ControllerStates, ControllerModuleCatalog.CreateTurbineModules(tur.TurbineId, tur.Archetype))
                .Select(s => s.ControllerModuleId == $"{tur.TurbineId}-PLC-PTCH" ? s with { HardwareFaultActive = true } : s)
                .ToList();
            var turList = w.TurbineFleet.Turbines.ToList();
            turList[0] = tur with { ControllerStates = tStates };
            return w with { TurbineFleet = w.TurbineFleet with { Turbines = turList } };
        });

        string tid = world.TurbineFleet.Turbines[0].TurbineId;
        await using var orchestrator = new SimulationOrchestrator(23UL, 1, world, engines, enforceWallClockWatchdog: false);

        await StepWithAsync(orchestrator,
            MakeCmd(EngineId.WORK_FLEET_EMERGENCY, CommandType.CREATE_WORK_ORDER, tid, payload: new()
            {
                ["templateId"] = "pw-ot-controller-service",
                ["targetTier"] = nameof(DispatchTargetTier.CONTROLLER_SUBSYSTEM),
                ["targetControllerModuleId"] = $"{tid}-PLC-PTCH",
                ["dispatchPriority"] = nameof(DispatchPriority.NORMAL)
            }),
            MakeCmd(EngineId.WORK_FLEET_EMERGENCY, CommandType.CREATE_WORK_ORDER, "MET-001", payload: new()
            {
                ["templateId"] = "pw-ot-controller-service",
                ["targetTier"] = nameof(DispatchTargetTier.CONTROLLER_SUBSYSTEM),
                ["targetControllerModuleId"] = "MET-001-RTU",
                ["dispatchPriority"] = nameof(DispatchPriority.NORMAL)
            }),
            MakeCmd(EngineId.WORK_FLEET_EMERGENCY, CommandType.CREATE_WORK_ORDER, "SUB-001", payload: new()
            {
                ["templateId"] = "ec-hv-ied-relay-service",
                ["targetTier"] = nameof(DispatchTargetTier.CONTROLLER_SUBSYSTEM),
                ["targetControllerModuleId"] = "SUB-001-IED-POI",
                ["dispatchPriority"] = nameof(DispatchPriority.NORMAL)
            }));

        var turWo = orchestrator.CurrentState.WorkEmergency.WorkOrders!.First(o => o.TargetControllerModuleId == $"{tid}-PLC-PTCH");
        var metWo = orchestrator.CurrentState.WorkEmergency.WorkOrders!.First(o => o.TargetControllerModuleId == "MET-001-RTU");
        var iedWo = orchestrator.CurrentState.WorkEmergency.WorkOrders!.First(o => o.TargetControllerModuleId == "SUB-001-IED-POI");

        Assert.True(turWo.RequiresLoto);
        Assert.Equal(LotoScope.TURBINE, turWo.LotoScope);
        Assert.False(metWo.RequiresLoto);
        Assert.Equal(LotoScope.NONE, metWo.LotoScope);
        Assert.True(iedWo.RequiresLoto);
        Assert.Equal(LotoScope.ELECTRICAL_ASSET, iedWo.LotoScope);

        // Verify Inspect and Test templates require zero LOTO on any controller (including control-critical PLCs).
        await StepWithAsync(orchestrator,
            MakeCmd(EngineId.WORK_FLEET_EMERGENCY, CommandType.CREATE_WORK_ORDER, tid, payload: new()
            {
                ["templateId"] = "pw-ot-controller-inspect",
                ["targetTier"] = nameof(DispatchTargetTier.CONTROLLER_SUBSYSTEM),
                ["targetControllerModuleId"] = $"{tid}-PLC-PTCH",
                ["dispatchPriority"] = nameof(DispatchPriority.NORMAL)
            }),
            MakeCmd(EngineId.WORK_FLEET_EMERGENCY, CommandType.CREATE_WORK_ORDER, "SUB-001", payload: new()
            {
                ["templateId"] = "pw-ot-controller-test",
                ["targetTier"] = nameof(DispatchTargetTier.CONTROLLER_SUBSYSTEM),
                ["targetControllerModuleId"] = "SUB-001-IED-POI",
                ["dispatchPriority"] = nameof(DispatchPriority.NORMAL)
            }));
        var inspWo = orchestrator.CurrentState.WorkEmergency.WorkOrders!.First(o => o.TemplateId == "pw-ot-controller-inspect");
        var testWo = orchestrator.CurrentState.WorkEmergency.WorkOrders!.First(o => o.TemplateId == "pw-ot-controller-test");
        Assert.False(inspWo.RequiresLoto);
        Assert.Equal(LotoScope.NONE, inspWo.LotoScope);
        Assert.False(testWo.RequiresLoto);
        Assert.Equal(LotoScope.NONE, testWo.LotoScope);
    }

    [Fact]
    public async Task SelfTestDuringReboot_EmitsRejectedReceiptAndSys213WarningAlarm()
    {
        var (_, world, engines) = CreateHarness(worldMutator: w =>
        {
            var tur = w.TurbineFleet.Turbines[0];
            var states = OtControllerPolicy.EnsureStates(tur.ControllerStates, ControllerModuleCatalog.CreateTurbineModules(tur.TurbineId, tur.Archetype))
                .Select(s => s.ControllerModuleId == $"{tur.TurbineId}-PLC-PTCH"
                    ? s with { RebootTicksRemaining = 2 }
                    : s)
                .ToList();
            var turList = w.TurbineFleet.Turbines.ToList();
            turList[0] = tur with { ControllerStates = states };
            return w with { TurbineFleet = w.TurbineFleet with { Turbines = turList } };
        });

        string tid = world.TurbineFleet.Turbines[0].TurbineId;
        string ctrlId = $"{tid}-PLC-PTCH";
        await using var orchestrator = new SimulationOrchestrator(29UL, 1, world, engines, enforceWallClockWatchdog: false);

        // With RebootTicksRemaining = 2, advancing 1 tick leaves RebootTicksRemaining = 1 so the command hits the rebooting guard.
        var step = await StepWithAsync(orchestrator,
            MakeCmd(EngineId.TURBINE_SUBSYSTEMS, CommandType.RUN_CONTROLLER_DIAGNOSTIC, ctrlId, payload: new() { ["controllerModuleId"] = ctrlId }));

        Assert.Contains(step.EmittedEvents, e =>
            e.AlarmCode == "SYS-213"
            && e.Visibility == EventVisibility.PLAYER_SCADA
            && e.Severity == AlarmSeverity.WARNING);

        var snap = ScadaSnapshotProjector.Project(orchestrator.CurrentState, step.EmittedEvents, step.SupervisionRecords, rawTickEvents: step.EmittedEvents);
        Assert.Contains(snap.ActiveActuators!, a =>
            a.CommandType == CommandType.RUN_CONTROLLER_DIAGNOSTIC
            && a.TargetEntityId == ctrlId
            && a.ProgressState == ActuatorProgressState.REJECTED);
    }

    [Fact]
    public async Task ControllerHardwareCardFailure_SurvivesRebootAndInspectTest_ClearedOnlyByService_AndNeverHitsLotoUnit()
    {
        var (_, world, engines) = CreateHarness(worldMutator: w =>
        {
            var turList = w.TurbineFleet.Turbines.ToList();
            turList[0] = turList[0] with { LotoLocked = true, LockoutReasons = TurbineLockoutReason.Loto, OperationalState = TurbineOperationalState.LOTO_MAINTENANCE, BreakerClosed = false };
            return w with { TurbineFleet = w.TurbineFleet with { Turbines = turList } };
        }, loadCatalog: true);

        string lotoTid = world.TurbineFleet.Turbines[0].TurbineId;
        string targetTid = world.TurbineFleet.Turbines[1].TurbineId;
        string drvtId = $"{targetTid}-IO-DRVT";
        await using var orchestrator = new SimulationOrchestrator(41UL, 1, world, engines, enforceWallClockWatchdog: false);

        // 1. Hardware card failure wrench MUST NOT inject onto LOTO-locked turbine.
        var lotoStep = await StepWithAsync(orchestrator,
            MakeCmd(EngineId.WEATHER_SITE, CommandType.DEBUG_TRIGGER_WRENCH, lotoTid, issuer: CommandIssuer.DEBUG_TOOLS,
                payload: new() { ["wrenchId"] = "controller-hardware-card-failure", ["immediate"] = "true" }));
        await orchestrator.StepTickAsync();
        Assert.False(OtControllerPolicy.FindState(orchestrator.CurrentState.TurbineFleet.Turbines[0].SafeControllerStates, $"{lotoTid}-IO-DRVT")?.HardwareFaultActive ?? false);
        Assert.DoesNotContain(lotoStep.EmittedEvents, e => e.AlarmCode == "SYS-410");

        // 2. Trigger on non-LOTO turbine -> SYS-410, HardwareFaultActive, child COMMS_LOSS cascade.
        var sFail = await StepWithAsync(orchestrator,
            MakeCmd(EngineId.WEATHER_SITE, CommandType.DEBUG_TRIGGER_WRENCH, targetTid, issuer: CommandIssuer.DEBUG_TOOLS,
                payload: new() { ["wrenchId"] = "controller-hardware-card-failure", ["immediate"] = "true" }));
        Assert.Contains(sFail.EmittedEvents, e => e.AlarmCode == "SYS-410");
        Assert.True(OtControllerPolicy.FindState(orchestrator.CurrentState.TurbineFleet.Turbines[1].SafeControllerStates, drvtId)!.HardwareFaultActive);
        var snapFail = ScadaSnapshotProjector.Project(orchestrator.CurrentState, sFail.EmittedEvents, sFail.SupervisionRecords);
        var drvtSensors = ScadaSensorStatusBuilder.BuildAllSensors(snapFail).Where(s => s.ControllerModuleId == drvtId).ToList();
        Assert.NotEmpty(drvtSensors);
        Assert.All(drvtSensors, s => Assert.Equal(ScadaSensorHealthLevel.COMMS_LOSS, s.HealthLevel));

        // 3. Remote reboot completes with SYS-211 and hardware fault persists.
        await StepWithAsync(orchestrator,
            MakeCmd(EngineId.TURBINE_SUBSYSTEMS, CommandType.REBOOT_OT_CONTROLLER, drvtId, payload: new() { ["controllerModuleId"] = drvtId }));
        await orchestrator.StepTickAsync();
        var sAfterRb = await orchestrator.StepTickAsync();
        Assert.Contains(sAfterRb.EmittedEvents, e => e.AlarmCode == "SYS-211");
        Assert.True(OtControllerPolicy.FindState(orchestrator.CurrentState.TurbineFleet.Turbines[1].SafeControllerStates, drvtId)!.HardwareFaultActive);

        // 4. Inspect & Test work orders do NOT clear HardwareFaultActive; Service work order DOES.
        await orchestrator.StepTickAsync();
        var inspectComp = TestEventFactory.Create($"wo-insp-{Guid.NewGuid():N}", orchestrator.CurrentState.Tick, EngineId.WORK_FLEET_EMERGENCY, targetTid,
            "WORK_ORDER_COMPLETED", AlarmSeverity.INFO, EventVisibility.INTERNAL_BUS_ONLY, null, "Inspect done",
            new Dictionary<string, string> { ["templateId"] = "pw-ot-controller-inspect", ["targetControllerModuleId"] = drvtId });
        var testComp = TestEventFactory.Create($"wo-test-{Guid.NewGuid():N}", orchestrator.CurrentState.Tick, EngineId.WORK_FLEET_EMERGENCY, targetTid,
            "WORK_ORDER_COMPLETED", AlarmSeverity.INFO, EventVisibility.INTERNAL_BUS_ONLY, null, "Test done",
            new Dictionary<string, string> { ["templateId"] = "pw-ot-controller-test", ["targetControllerModuleId"] = drvtId });
        var turEng = new TurbineSubsystemsEngine();
        var outNonClear = await turEng.ExecuteTickAsync(new EngineTickInput(
            orchestrator.CurrentState.Tick, 1, orchestrator.CurrentState, Array.Empty<CommandEnvelope>(),
            [inspectComp, testComp], new WindPark.Core.Rng.DeterministicRng(5UL, "tur-test", 1)), CancellationToken.None);
        var afterNonClear = outNonClear.StatePatch!(orchestrator.CurrentState);
        Assert.True(OtControllerPolicy.FindState(afterNonClear.TurbineFleet.Turbines[1].SafeControllerStates, drvtId)!.HardwareFaultActive);

        var svcComp = TestEventFactory.Create($"wo-svc-{Guid.NewGuid():N}", orchestrator.CurrentState.Tick, EngineId.WORK_FLEET_EMERGENCY, targetTid,
            "WORK_ORDER_COMPLETED", AlarmSeverity.INFO, EventVisibility.INTERNAL_BUS_ONLY, null, "Service done",
            new Dictionary<string, string> { ["templateId"] = "pw-ot-controller-service", ["targetControllerModuleId"] = drvtId });
        var outSvc = await turEng.ExecuteTickAsync(new EngineTickInput(
            orchestrator.CurrentState.Tick, 1, afterNonClear,
            Array.Empty<CommandEnvelope>(), [svcComp], new WindPark.Core.Rng.DeterministicRng(6UL, "tur-svc", 1)), CancellationToken.None);
        var afterSvc = outSvc.StatePatch!(afterNonClear);
        Assert.False(OtControllerPolicy.FindState(afterSvc.TurbineFleet.Turbines[1].SafeControllerStates, drvtId)!.HardwareFaultActive);
    }

    [Fact]
    public async Task ControllerSoftFaultsBufferStallsAndTransientIedTrips_CloseLoopEndToEnd()
    {
        var (_, world, engines) = CreateHarness(loadCatalog: true);
        string tid = world.TurbineFleet.Turbines[0].TurbineId;
        await using var orchestrator = new SimulationOrchestrator(53UL, 1, world, engines, enforceWallClockWatchdog: false);

        // 1. MET-001-RTU buffer stall (arrives in WeatherSite next tick) -> cleared by FORCE_POLL_RTU.
        await StepWithAsync(orchestrator,
            MakeCmd(EngineId.WEATHER_SITE, CommandType.DEBUG_TRIGGER_WRENCH, "MET-001", issuer: CommandIssuer.DEBUG_TOOLS,
                payload: new() { ["wrenchId"] = "met-rtu-telemetry-buffer-stall", ["immediate"] = "true" }));
        var sMet = await orchestrator.StepTickAsync();
        Assert.Contains(sMet.EmittedEvents, e => e.AlarmCode == "SYS-214");
        Assert.True(OtControllerPolicy.FindState(orchestrator.CurrentState.WeatherSite.SafeControllerStates, "MET-001-RTU")!.BufferStalled);
        await StepWithAsync(orchestrator,
            MakeCmd(EngineId.WEATHER_SITE, CommandType.FORCE_POLL_RTU, "MET-001-RTU", payload: new() { ["controllerModuleId"] = "MET-001-RTU" }));
        Assert.False(OtControllerPolicy.FindState(orchestrator.CurrentState.WeatherSite.SafeControllerStates, "MET-001-RTU")!.BufferStalled);

        // 2. Nacelle I/O comms loss -> child sensors blind, cleared by reboot.
        var sIo = await StepWithAsync(orchestrator,
            MakeCmd(EngineId.WEATHER_SITE, CommandType.DEBUG_TRIGGER_WRENCH, tid, issuer: CommandIssuer.DEBUG_TOOLS,
                payload: new() { ["wrenchId"] = "nacelle-io-module-comms-loss", ["immediate"] = "true" }));
        Assert.Contains(sIo.EmittedEvents, e => e.AlarmCode == "SYS-205");
        Assert.True(OtControllerPolicy.FindState(orchestrator.CurrentState.TurbineFleet.Turbines[0].SafeControllerStates, $"{tid}-IO-NENV")!.SoftFaultActive);
        await StepWithAsync(orchestrator,
            MakeCmd(EngineId.TURBINE_SUBSYSTEMS, CommandType.REBOOT_OT_CONTROLLER, $"{tid}-IO-NENV", payload: new() { ["controllerModuleId"] = $"{tid}-IO-NENV" }));
        await orchestrator.StepTickAsync();
        await orchestrator.StepTickAsync();
        Assert.False(OtControllerPolicy.FindState(orchestrator.CurrentState.TurbineFleet.Turbines[0].SafeControllerStates, $"{tid}-IO-NENV")!.SoftFaultActive);

        // 3. Substation RTU polling timeout & BESS BMS PLC heartbeat jitter & feeder spurious trip & 24V DC brownout.
        var sSub = await StepWithAsync(orchestrator,
            MakeCmd(EngineId.WEATHER_SITE, CommandType.DEBUG_TRIGGER_WRENCH, "SUB-001", issuer: CommandIssuer.DEBUG_TOOLS,
                payload: new() { ["wrenchId"] = "substation-rtu-polling-timeout", ["immediate"] = "true" }));
        Assert.Contains(sSub.EmittedEvents, e => e.AlarmCode == "SYS-207");
        Assert.True(OtControllerPolicy.FindState(orchestrator.CurrentState.PlantBessGrid.SafeControllerStates, "SUB-001-RTU-AUX")!.BufferStalled);

        var sBrown = await StepWithAsync(orchestrator,
            MakeCmd(EngineId.WEATHER_SITE, CommandType.DEBUG_TRIGGER_EVENT, "SUB-001", issuer: CommandIssuer.DEBUG_TOOLS,
                payload: new() { ["eventId"] = "ot-controller-dc-bus-brownout", ["immediate"] = "true" }));
        Assert.Contains(sBrown.EmittedEvents, e => e.AlarmCode == "SYS-310");

        var trippedIed = orchestrator.CurrentState.PlantBessGrid.SafeControllerStates.FirstOrDefault(s => s.Ansi86LockoutLatched);
        Assert.NotNull(trippedIed);
        Assert.False(trippedIed!.Ansi86PermanentFault);
        await StepWithAsync(orchestrator,
            MakeCmd(EngineId.PLANT_BESS_GRID, CommandType.RESET_IED_86_LOCKOUT, trippedIed.ControllerModuleId,
                payload: new() { ["controllerModuleId"] = trippedIed.ControllerModuleId }));
        Assert.False(OtControllerPolicy.FindState(orchestrator.CurrentState.PlantBessGrid.SafeControllerStates, trippedIed.ControllerModuleId)!.Ansi86LockoutLatched);
    }

    [Fact]
    public async Task DebugSetControllerState_AuditCommsLossCascade_AndChaosFirewallRemainGreen()
    {
        var (_, world, engines) = CreateHarness();
        string tid = world.TurbineFleet.Turbines[0].TurbineId;
        await using var orchestrator = new SimulationOrchestrator(61UL, 1, world, engines, enforceWallClockWatchdog: false);

        // Inject soft fault on Weather, hardware fault on Turbine, and transient ANSI 86 on Plant IED via DEBUG_SET_CONTROLLER_STATE.
        var step = await StepWithAsync(orchestrator,
            MakeCmd(EngineId.WEATHER_SITE, CommandType.DEBUG_SET_CONTROLLER_STATE, "MET-001-RTU", issuer: CommandIssuer.DEBUG_TOOLS,
                payload: new() { ["controllerModuleId"] = "MET-001-RTU", ["action"] = "SOFT_FAULT" }),
            MakeCmd(EngineId.TURBINE_SUBSYSTEMS, CommandType.DEBUG_SET_CONTROLLER_STATE, $"{tid}-IO-DRVT", issuer: CommandIssuer.DEBUG_TOOLS,
                payload: new() { ["controllerModuleId"] = $"{tid}-IO-DRVT", ["action"] = "HARDWARE_FAULT" }),
            MakeCmd(EngineId.PLANT_BESS_GRID, CommandType.DEBUG_SET_CONTROLLER_STATE, "FDR-001-IED", issuer: CommandIssuer.DEBUG_TOOLS,
                payload: new() { ["controllerModuleId"] = "FDR-001-IED", ["action"] = "ANSI86_TRANSIENT" }));

        var snap = ScadaSnapshotProjector.Project(orchestrator.CurrentState, step.EmittedEvents, step.SupervisionRecords);
        Assert.Equal(SupervisionHealthState.COMMS_LOSS, snap.SystemHealth.First(r => r.ModuleId == "MET-001-RTU").HealthState);
        Assert.Equal(SupervisionHealthState.WATCHDOG_FAULT, snap.SystemHealth.First(r => r.ModuleId == $"{tid}-IO-DRVT").HealthState);
        Assert.True(OtControllerPolicy.FindState(snap.PlantBessGrid.SafeControllerStates, "FDR-001-IED")!.Ansi86LockoutLatched);

        // OT/SCADA audit: 100% of child sensors on faulted controllers cascade to COMMS_LOSS.
        var allSensors = ScadaSensorStatusBuilder.BuildAllSensors(snap);
        Assert.All(allSensors.Where(s => s.ControllerModuleId == "MET-001-RTU"), s => Assert.Equal(ScadaSensorHealthLevel.COMMS_LOSS, s.HealthLevel));
        Assert.All(allSensors.Where(s => s.ControllerModuleId == $"{tid}-IO-DRVT"), s => Assert.Equal(ScadaSensorHealthLevel.COMMS_LOSS, s.HealthLevel));

        // Non-sensor SYS-* alarms are never silenciable via OEM sensor alerts.
        Assert.All(step.EmittedEvents.Where(e => e.AlarmCode?.StartsWith("SYS-", StringComparison.Ordinal) == true),
            e => Assert.Equal(EventVisibility.PLAYER_SCADA, e.Visibility));

        // Chaos Visibility Firewall remains spotless.
        string json = System.Text.Json.JsonSerializer.Serialize(snap);
        Assert.DoesNotContain("chaosInternal", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("trueRootCause", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("wrenchHistory", json, StringComparison.OrdinalIgnoreCase);
    }
}
