using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using Xunit;

namespace WindPark.Tests.Integration;

/// <summary>
/// BL-173 Gate 5: Live Emission Audit Gate.
/// Steps multi-map headless simulations while triggering representative weather, turbine,
/// BESS/switchyard, diesel, security, and OT controller actions, asserting that every emitted
/// PLAYER_SCADA EventEnvelope carrying controllerModuleId or sensorId resolves to a live
/// controller in SystemHealth and a live sensor in ScadaSensorStatusBuilder (with matching
/// ControllerModuleId when both keys are present).
/// </summary>
public sealed class OtLiveEmissionAuditTests
{
    [Theory]
    [InlineData("nebraska-great-plains")]
    [InlineData("virginia-atlantic-offshore")]
    [InlineData("nevada-mojave-desert")]
    public async Task LiveEmittedPlayerScadaEvents_ResolveToLiveControllersAndSensors(string mapId)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.5);

        await using var orch = new SimulationOrchestrator(
            94173UL, 1, world,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
                new PlantBessGridEngine(
                    economyProfile: bundle.Map.EconomyProfile,
                    marketProfile: bundle.Map.SafeMarketProfile,
                    mapMaxPads: bundle.Map.MaxPads)
            ],
            enforceWallClockWatchdog: false);

        var warmup = await orch.StepTickAsync();
        string? firstTur = orch.CurrentState.TurbineFleet.Turbines.Count > 0
            ? orch.CurrentState.TurbineFleet.Turbines[0].TurbineId
            : null;
        var firstTurCtrls = firstTur is not null ? TurbineControllerIds.For(firstTur) : null;

        // Trigger representative cross-engine faults and controller actions
        orch.EnqueueCommand(new CommandEnvelope(
            CommandId: "audit-wx-rain",
            IssuedAtTick: warmup.Tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.WEATHER_SITE,
            TargetEntityId: "SITE",
            CommandType: CommandType.DEBUG_SET_WEATHER,
            Payload: new Dictionary<string, string>
            {
                ["preset"] = "SEVERE_RAIN"
            }));

        if (firstTur is not null && firstTurCtrls is not null)
        {
            orch.EnqueueCommand(new CommandEnvelope(
                CommandId: "audit-tur-fault",
                IssuedAtTick: warmup.Tick,
                Issuer: CommandIssuer.DEBUG_TOOLS,
                TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: firstTur,
                CommandType: CommandType.DEBUG_INJECT_TURBINE_FAULT,
                Payload: new Dictionary<string, string> { ["fault"] = "CONVERTER_TEMP" }));

            orch.EnqueueCommand(new CommandEnvelope(
                CommandId: "audit-tur-reboot",
                IssuedAtTick: warmup.Tick,
                Issuer: CommandIssuer.PLAYER_OPERATOR,
                TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: firstTurCtrls.PlcConv,
                CommandType: CommandType.REBOOT_OT_CONTROLLER,
                Payload: new Dictionary<string, string> { ["controllerModuleId"] = firstTurCtrls.PlcConv }));
        }

        if (orch.CurrentState.PlantBessGrid.SubstationTier >= 1)
        {
            orch.EnqueueCommand(new CommandEnvelope(
                CommandId: "audit-ctrl-reboot-sub",
                IssuedAtTick: warmup.Tick,
                Issuer: CommandIssuer.PLAYER_OPERATOR,
                TargetEngine: EngineId.PLANT_BESS_GRID,
                TargetEntityId: PlantControllerIds.SubRtuAux,
                CommandType: CommandType.REBOOT_OT_CONTROLLER,
                Payload: new Dictionary<string, string> { ["controllerModuleId"] = PlantControllerIds.SubRtuAux }));
        }

        orch.EnqueueCommand(new CommandEnvelope(
            CommandId: "audit-wx-ctrl-fault",
            IssuedAtTick: warmup.Tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.WEATHER_SITE,
            TargetEntityId: WeatherControllerIds.Met1Rtu,
            CommandType: CommandType.DEBUG_SET_CONTROLLER_STATE,
            Payload: new Dictionary<string, string>
            {
                ["controllerModuleId"] = WeatherControllerIds.Met1Rtu,
                ["action"] = "SOFT_FAULT"
            }));

        orch.EnqueueCommand(new CommandEnvelope(
            CommandId: "audit-pids-bypass",
            IssuedAtTick: warmup.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WEATHER_SITE,
            TargetEntityId: WeatherControllerIds.Fnc1PidsPnl,
            CommandType: CommandType.SET_PIDS_ZONE_BYPASS,
            Payload: new Dictionary<string, string>
            {
                ["controllerModuleId"] = WeatherControllerIds.Fnc1PidsPnl,
                ["bypassed"] = "true"
            }));

        orch.EnqueueCommand(new CommandEnvelope(
            CommandId: "audit-sec-trespass",
            IssuedAtTick: warmup.Tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.WEATHER_SITE,
            TargetEntityId: "FNC-001",
            CommandType: CommandType.DEBUG_SECURITY_OVERRIDE,
            Payload: new Dictionary<string, string>
            {
                ["action"] = "TRIGGER_TRESPASS",
                ["zoneId"] = "FNC-001"
            }));

        if (orch.CurrentState.PlantBessGrid.BessCapacityMwh > 0.0)
        {
            orch.EnqueueCommand(new CommandEnvelope(
                CommandId: "audit-bess-ctrl-diag",
                IssuedAtTick: warmup.Tick,
                Issuer: CommandIssuer.PLAYER_OPERATOR,
                TargetEngine: EngineId.PLANT_BESS_GRID,
                TargetEntityId: PlantControllerIds.BesPlcBms,
                CommandType: CommandType.RUN_CONTROLLER_DIAGNOSTIC,
                Payload: new Dictionary<string, string> { ["controllerModuleId"] = PlantControllerIds.BesPlcBms }));
        }

        var observedEvents = new Dictionary<string, EventEnvelope>(StringComparer.Ordinal);
        foreach (var ev in warmup.EmittedEvents)
        {
            if (ev.Visibility == EventVisibility.PLAYER_SCADA)
            {
                observedEvents.TryAdd(ev.EventId, ev);
            }
        }

        TickExecutionReport? lastReport = null;
        for (int step = 0; step < 12; step++)
        {
            lastReport = await orch.StepTickAsync();
            foreach (var ev in lastReport.EmittedEvents)
            {
                if (ev.Visibility == EventVisibility.PLAYER_SCADA)
                {
                    observedEvents.TryAdd(ev.EventId, ev);
                }
            }
        }

        Assert.NotEmpty(observedEvents);
        Assert.NotNull(lastReport);

        var snap = ScadaSnapshotProjector.Project(orch.CurrentState, lastReport!.EmittedEvents, lastReport.SupervisionRecords);
        var liveControllers = snap.SystemHealth
            .Select(static h => h.ModuleId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var liveSensors = ScadaSensorStatusBuilder.BuildAllSensors(snap)
            .ToDictionary(static s => s.SensorId, StringComparer.OrdinalIgnoreCase);

        var failures = new List<string>();
        int checkedWithOtMeta = 0;
        foreach (var ev in observedEvents.Values)
        {
            if (ev.Metadata is null) continue;

            string? ctrlId = ev.Metadata.TryGetValue("controllerModuleId", out var c) && !string.IsNullOrWhiteSpace(c)
                ? c.Trim()
                : null;
            string? sensId = ev.Metadata.TryGetValue("sensorId", out var s) && !string.IsNullOrWhiteSpace(s)
                ? s.Trim()
                : null;

            if (ctrlId is null && sensId is null) continue;
            checkedWithOtMeta++;

            if (ctrlId is not null && !liveControllers.Contains(ctrlId))
            {
                failures.Add($"[{mapId}] Event {ev.AlarmCode} ({ev.EventId}) cites controllerModuleId '{ctrlId}' missing from SystemHealth.");
            }

            if (sensId is not null)
            {
                if (!liveSensors.TryGetValue(sensId, out var sensorItem))
                {
                    failures.Add($"[{mapId}] Event {ev.AlarmCode} ({ev.EventId}) cites sensorId '{sensId}' missing from BuildAllSensors.");
                }
                else if (ctrlId is not null
                    && !string.Equals(sensorItem.ControllerModuleId, ctrlId, StringComparison.OrdinalIgnoreCase))
                {
                    failures.Add($"[{mapId}] Event {ev.AlarmCode} ({ev.EventId}) pairs sensorId '{sensId}' with controllerModuleId '{ctrlId}', expected '{sensorItem.ControllerModuleId}'.");
                }
            }
        }

        Assert.True(checkedWithOtMeta > 0, $"[{mapId}] Expected at least 1 emitted PLAYER_SCADA event with OT metadata.");
        Assert.True(
            failures.Count == 0,
            $"Live emission audit failures ({failures.Count}):\n" + string.Join("\n", failures));
    }
}
