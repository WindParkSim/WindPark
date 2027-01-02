using WindPark.Adapters.SnapshotProjector;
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

namespace WindPark.Tests.Integration;

/// <summary>
/// BL-119 Wave 1 (Suite 4 — Guards All BL-135 Phases + Cross-Engine Regressions):
/// Seeded 500-tick multi-map soak harness across all 8 WindPark maps with active Chaos
/// and scripted cross-engine operator commands, enforcing universal physical, financial,
/// shadow-field, stuck-transition, 4-tier OT/SCADA, and Chaos Visibility Firewall invariants.
/// </summary>
public sealed class MultiMapSoakInvariantTests
{
    [Theory]
    [InlineData("texas-high-plains", 119401UL)]
    [InlineData("nebraska-great-plains", 119402UL)]
    [InlineData("virginia-atlantic-offshore", 119403UL)]
    [InlineData("michigan-upper-peninsula", 119404UL)]
    [InlineData("utah-redrock-canyon", 119405UL)]
    [InlineData("colorado-front-range", 119406UL)]
    [InlineData("california-coastal-basin", 119407UL)]
    [InlineData("nevada-mojave-desert", 119408UL)]
    public async Task AllEightMaps_500TickChaosAndCommandSoak_MaintainsUniversalInvariants(string mapId, ulong seed)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle);

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: true),
            new ChaosEngine(
                events: bundle.Events.Values,
                wrenches: bundle.Wrenches.Values,
                map: bundle.Map),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(
                economyProfile: bundle.Map.EconomyProfile,
                marketProfile: bundle.Map.SafeMarketProfile,
                mapMaxPads: bundle.Map.MaxPads)
        ];

        await using var orch = new SimulationOrchestrator(
            masterSeed: seed,
            simulatedMinutesPerTick: 5,
            initialState: world,
            engines: engines,
            enforceWallClockWatchdog: false);

        var consecutiveTransitionTicks = new Dictionary<string, (TurbineTransitionPhase Phase, int Count)>(StringComparer.OrdinalIgnoreCase);

        for (int step = 1; step <= 500; step++)
        {
            EnqueueScriptedSoakCommands(orch, step);

            var report = await orch.StepTickAsync();
            var s = report.WorldState;
            var wx = s.WeatherSite;
            var plant = s.PlantBessGrid;
            var subTel = plant.SafeSubstationTelemetry;

            // 1. Finite numeric invariants (zero NaN/Infinity)
            Assert.True(double.IsFinite(wx.FreeStreamWindSpeedMps), $"[{mapId}] t={step}: NaN wind");
            Assert.True(double.IsFinite(wx.GustWindSpeedMps), $"[{mapId}] t={step}: NaN gust");
            Assert.True(double.IsFinite(wx.AmbientTempC), $"[{mapId}] t={step}: NaN ambient temp");
            Assert.True(double.IsFinite(wx.AirDensityKgM3), $"[{mapId}] t={step}: NaN air density");
            Assert.True(double.IsFinite(wx.PrecipitationMmph), $"[{mapId}] t={step}: NaN precip");
            Assert.True(double.IsFinite(plant.PoiExportMw), $"[{mapId}] t={step}: NaN PoiExportMw");
            Assert.True(double.IsFinite(plant.CashBalanceUsd), $"[{mapId}] t={step}: NaN CashBalanceUsd");
            Assert.True(double.IsFinite(plant.SpotPriceUsdPerMwh), $"[{mapId}] t={step}: NaN SpotPrice");

            // 2. Bounded physical & workforce invariants
            Assert.InRange(plant.BessSocPct, 0.0, 100.0);
            Assert.InRange(plant.BessSohPct, 0.0, 100.0);
            Assert.InRange(plant.DieselFuelReservePct, 0.0, 100.0);
            Assert.InRange(s.SafeDomainInternal.SafePlantBessGrid.DieselLifespanPct, 0.0, 100.0);
            Assert.InRange(s.SafeDomainInternal.SafePlantBessGrid.DieselHealthPct, 0.0, 100.0);
            Assert.InRange(s.WorkEmergency.CrewFatiguePct, 0.0, 100.0);
            foreach (var crew in s.WorkEmergency.CrewRoster ?? Array.Empty<CrewUnitState>())
            {
                Assert.InRange(crew.FatiguePct, 0.0, 100.0);
            }

            // 3. One-home-per-fact diesel & BESS rollup invariants (BL-135 Wave 3A)
            Assert.InRange(plant.DieselStarterBatteryVoltageV, 0.0, 32.0);
            Assert.True(plant.DieselTotalRuntimeHours >= 0.0);
            if (subTel.SafeRacks.Count > 0)
            {
                Assert.Equal(Math.Round(subTel.SafeRacks.Average(static r => r.RackTempC), 1), plant.SystemAvgTempC);
            }
            else
            {
                Assert.Equal(Math.Round(plant.BessRackTempC, 1), plant.SystemAvgTempC);
            }

            // 4. Per-turbine telemetry bounds & stuck-transition detection
            foreach (var u in s.TurbineFleet.Turbines)
            {
                var tel = u.SafeTelemetry;
                Assert.True(double.IsFinite(u.ActivePowerMw), $"[{mapId}] {u.TurbineId} t={step}: NaN ActivePowerMw");
                Assert.True(double.IsFinite(u.ReactivePowerMvar), $"[{mapId}] {u.TurbineId} t={step}: NaN ReactivePowerMvar");
                Assert.True(double.IsFinite(tel.RotorRpm), $"[{mapId}] {u.TurbineId} t={step}: NaN RotorRpm");
                Assert.True(double.IsFinite(tel.PitchAngleDeg), $"[{mapId}] {u.TurbineId} t={step}: NaN PitchAngleDeg");
                Assert.True(double.IsFinite(tel.GearboxOilTempC), $"[{mapId}] {u.TurbineId} t={step}: NaN GearboxOilTempC");
                Assert.True(double.IsFinite(tel.NacelleAmbientTempC), $"[{mapId}] {u.TurbineId} t={step}: NaN NacelleAmbientTempC");
                Assert.True(double.IsFinite(tel.CableTwistTurns), $"[{mapId}] {u.TurbineId} t={step}: NaN CableTwistTurns");

                Assert.InRange(u.ActivePowerMw, 0.0, u.RatedPowerMw * 1.25);
                Assert.InRange(u.OverallHealthPct, 0.0, 100.0);
                Assert.True(u.TransitionTicksRemaining >= 0, $"[{mapId}] {u.TurbineId} t={step}: negative TransitionTicksRemaining");

                if (u.TransitionPhase == TurbineTransitionPhase.NONE)
                {
                    consecutiveTransitionTicks.Remove(u.TurbineId);
                }
                else
                {
                    if (consecutiveTransitionTicks.TryGetValue(u.TurbineId, out var prev) && prev.Phase == u.TransitionPhase)
                    {
                        int nextCount = prev.Count + 1;
                        consecutiveTransitionTicks[u.TurbineId] = (u.TransitionPhase, nextCount);
                        Assert.True(
                            nextCount <= 40,
                            $"[{mapId}] {u.TurbineId} appears stuck in TransitionPhase {u.TransitionPhase} for {nextCount} consecutive ticks (t={step}).");
                    }
                    else
                    {
                        consecutiveTransitionTicks[u.TurbineId] = (u.TransitionPhase, 1);
                    }
                }
            }

            // 5. Periodic 4-tier OT/SCADA & Chaos Visibility Firewall verification
            if (step is 1 or 250 or 500)
            {
                var snap = ScadaSnapshotProjector.Project(s, report.EmittedEvents, report.SupervisionRecords, rawTickEvents: report.EmittedEvents);
                Assert.DoesNotContain(snap.ActiveAlerts, static a => a.SourceEngine == EngineId.CHAOS_ENGINE);
                Assert.DoesNotContain(snap.SystemHealth, static h => h.OwnerEngine == EngineId.CHAOS_ENGINE);
                Assert.True((s.ChaosInternal.WrenchHistory?.Count ?? 0) <= 200, $"[{mapId}] Unbounded WrenchHistory.");

                var sensors = ScadaSensorStatusBuilder.BuildAllSensors(snap);
                var supervisedIds = snap.SystemHealth.Select(static h => h.ModuleId).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var archetypes = snap.TurbineFleet.Turbines.ToDictionary(static t => t.TurbineId, static t => t.Archetype, StringComparer.OrdinalIgnoreCase);

                foreach (var sensor in sensors)
                {
                    bool isUnavailable = sensor.HealthLevel == ScadaSensorHealthLevel.COMMS_LOSS
                        || sensor.HardwareFaultActive
                        || sensor.SoftGlitchActive
                        || sensor.RebootTicksRemaining > 0;
                    if (isUnavailable)
                    {
                        Assert.True(double.IsNaN(sensor.CurrentNumericValue), $"[{mapId}] t={step}: unavailable sensor {sensor.SensorId} should be NaN, got {sensor.CurrentNumericValue}");
                    }
                    else
                    {
                        Assert.True(double.IsFinite(sensor.CurrentNumericValue), $"[{mapId}] t={step}: NaN sensor {sensor.SensorId}");
                    }
                    var arch = archetypes.TryGetValue(sensor.HostEntityId, out var a) ? a : DrivetrainArchetype.GEARED_DFIG;
                    var ctrlDef = ControllerModuleCatalog.ResolveByModuleId(sensor.ControllerModuleId, arch);
                    Assert.NotNull(ctrlDef);
                    Assert.True(
                        supervisedIds.Contains(ctrlDef!.SupervisionModuleId) || supervisedIds.Contains(ctrlDef.ControllerModuleId),
                        $"[{mapId}] t={step}: Controller '{ctrlDef.ControllerModuleId}' for sensor '{sensor.SensorId}' missing from SystemHealth.");
                }
            }
        }
    }

    private static void EnqueueScriptedSoakCommands(SimulationOrchestrator orch, int step)
    {
        long tick = orch.CurrentState.Tick;
        var turbines = orch.CurrentState.TurbineFleet.Turbines;
        string? firstTid = turbines.Count > 0 ? turbines[0].TurbineId : null;

        switch (step)
        {
            case 20 when firstTid is not null:
                orch.EnqueueCommand(new CommandEnvelope($"soak-derate-{step}", tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, firstTid,
                    CommandType.SET_TURBINE_DERATE_CAP, new Dictionary<string, string> { ["derateCapPct"] = "70" }));
                break;

            case 40:
                orch.EnqueueCommand(new CommandEnvelope($"soak-bess-dis-{step}", tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001",
                    CommandType.SET_BESS_PCS_MODE, new Dictionary<string, string> { ["mode"] = nameof(BessPcsMode.DISCHARGE_FIRM) }));
                break;

            case 60 when firstTid is not null:
                orch.EnqueueCommand(new CommandEnvelope($"soak-full-{step}", tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, firstTid,
                    CommandType.SET_TURBINE_DERATE_CAP, new Dictionary<string, string> { ["derateCapPct"] = "100" }));
                break;

            case 80:
                orch.EnqueueCommand(new CommandEnvelope($"soak-bess-auto-{step}", tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001",
                    CommandType.SET_BESS_PCS_MODE, new Dictionary<string, string> { ["mode"] = nameof(BessPcsMode.AUTO_PLANT_BALANCE) }));
                break;

            case 100 when firstTid is not null:
                orch.EnqueueCommand(new CommandEnvelope($"soak-park-{step}", tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, firstTid,
                    CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, new Dictionary<string, string>()));
                break;

            case 120:
                orch.EnqueueCommand(new CommandEnvelope($"soak-bess-idle-{step}", tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001",
                    CommandType.SET_BESS_PCS_MODE, new Dictionary<string, string> { ["mode"] = nameof(BessPcsMode.IDLE) }));
                if (firstTid is not null)
                {
                    orch.EnqueueCommand(new CommandEnvelope($"soak-loto-on-{step}", tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, firstTid,
                        CommandType.ENGAGE_TURBINE_LOTO, new Dictionary<string, string>()));
                    orch.EnqueueCommand(new CommandEnvelope($"soak-wo-{step}", tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, firstTid,
                        CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
                        {
                            ["targetSubsystem"] = nameof(WorkOrderSubsystem.DRIVETRAIN_GEARBOX),
                            ["workType"] = nameof(WorkOrderType.PREVENTIVE),
                            ["schedulingMode"] = nameof(WorkSchedulingMode.PLANNED_WINDOW)
                        }));
                }
                break;

            case 150 when firstTid is not null:
                orch.EnqueueCommand(new CommandEnvelope($"soak-loto-off-{step}", tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, firstTid,
                    CommandType.REMOVE_TURBINE_LOTO, new Dictionary<string, string>()));
                break;

            case 155 when firstTid is not null:
                orch.EnqueueCommand(new CommandEnvelope($"soak-restart-{step}", tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, firstTid,
                    CommandType.COMMAND_TURBINE_RESTART, new Dictionary<string, string>()));
                break;

            case 250:
                orch.EnqueueCommand(new CommandEnvelope($"soak-blk-on-{step}", tick, CommandIssuer.DEBUG_TOOLS, EngineId.PLANT_BESS_GRID, "SUB-001",
                    CommandType.DEBUG_GRID_ECONOMY_OVERRIDE, new Dictionary<string, string> { ["action"] = "FORCE_GRID_BLACKOUT" }));
                break;

            case 252:
                orch.EnqueueCommand(new CommandEnvelope($"soak-dsl-{step}", tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
                    CommandType.SET_AUX_BLACK_START_SOURCE, new Dictionary<string, string> { ["source"] = nameof(AuxBusSource.BACKUP_DIESEL_GENERATOR) }));
                break;

            case 280:
                orch.EnqueueCommand(new CommandEnvelope($"soak-blk-off-{step}", tick, CommandIssuer.DEBUG_TOOLS, EngineId.PLANT_BESS_GRID, "SUB-001",
                    CommandType.DEBUG_GRID_ECONOMY_OVERRIDE, new Dictionary<string, string> { ["action"] = "RESTORE_GRID_POWER" }));
                break;
        }
    }
}
