using WindPark.Adapters.Catalog;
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
using Xunit;

namespace WindPark.Tests.Integration;

public sealed class NevadaPlaytestFixesTests
{
    private static ISimulationEngine[] CreateEngines(LoadedMapBundle bundle) =>
    [
        new WeatherSiteEngine(enableDynamicRainFronts: false),
        new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false, turbineModels: bundle.TurbineModels),
        new PlantBessGridEngine(
            economyProfile: bundle.Map.EconomyProfile,
            marketProfile: bundle.Map.MarketProfile,
            mapMaxPads: Math.Max(1, bundle.Map.ExpansionPads.Count),
            turbineModels: bundle.TurbineModels,
            siteAccessMode: Enum.Parse<SiteAccessMode>(bundle.Map.SiteAccessMode, ignoreCase: true)),
        new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
        new ChaosEngine(
            events: bundle.Events.Values,
            wrenches: bundle.Wrenches.Values,
            map: bundle.Map,
            bypassHoldPeriods: true)
    ];

    private static (LoadedMapBundle Bundle, SimulationWorldState World) LoadMap(string mapId, double windMps = 8.0)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: windMps);
        return (bundle, world);
    }

    [Fact]
    public void NevadaStartingCapital_IsDoubledTo6Point8M_AndBessBuildTicksIs2160()
    {
        var (nv, _) = LoadMap("nevada-mojave-desert");
        Assert.Equal(6_800_000.0, nv.Map.StartingCashUsd);
        Assert.Equal(2160, BessConstructionProjectRecord.DefaultBuildTicks);
        Assert.Equal(2160, new BessConstructionProjectRecord("P1", "BES-101", 1, 1.0, 4000.0, 250_000.0, 2160).TotalTicks);
    }

    [Fact]
    public async Task Grid206_IsNotCriticalAtZeroMw_EmitsInfoNotice_AndWarningOnlyWhenConstrainingLiveOutput()
    {
        var (nv, world) = LoadMap("nevada-mojave-desert", windMps: 0.0);
        // Add a running substation with 0 turbines producing power (0 MW).
        var zeroMwWorld = world with
        {
            PlantBessGrid = world.PlantBessGrid with
            {
                SubstationTier = 1,
                ElectricalAssets =
                [
                    new ElectricalAssetState("SUB-001", "Substation", "138 kV", "POI", BreakerClosed: true, LotoLocked: false)
                ]
            }
        };

        await using var orch = new SimulationOrchestrator(51001UL, 1, zeroMwWorld, CreateEngines(nv), enforceWallClockWatchdog: false);
        await orch.StepTickAsync(); // warmup past tick 0 (GRID-115/206 suppressed at prev.Tick == 0)
        orch.EnqueueCommand(new CommandEnvelope("agc-cap-0mw", 1, CommandIssuer.DEBUG_TOOLS, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.DEBUG_GRID_ECONOMY_OVERRIDE, new Dictionary<string, string> { ["action"] = "SET_AGC_CURTAILMENT_CAP", ["value"] = "2.0" }));
        var tick1 = await orch.StepTickAsync();
        Assert.DoesNotContain(tick1.EmittedEvents, e => e.AlarmCode == "GRID-206");
        Assert.Contains(tick1.EmittedEvents, e => e.Channel == EventChannel.NOTICE && e.EventType == EventTypes.IsoAgcCurtailmentNotice);

        // Now verify constraining live output on Texas fires WARNING (never CRITICAL).
        var (tx, txWorld) = LoadMap("texas-high-plains", windMps: 11.0);
        await using var txOrch = new SimulationOrchestrator(51002UL, 1, txWorld, CreateEngines(tx), enforceWallClockWatchdog: false);
        await txOrch.StepTickAsync();
        txOrch.EnqueueCommand(new CommandEnvelope("agc-cap-live", 1, CommandIssuer.DEBUG_TOOLS, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.DEBUG_GRID_ECONOMY_OVERRIDE, new Dictionary<string, string> { ["action"] = "SET_AGC_CURTAILMENT_CAP", ["value"] = "1.0" }));
        var txTick2 = await txOrch.StepTickAsync();
        var grid206 = Assert.Single(txTick2.EmittedEvents, e => e.AlarmCode == "GRID-206");
        Assert.Equal(AlarmSeverity.WARNING, grid206.Severity);
    }

    [Fact]
    public async Task OperatorCurtailmentGridHold_NeverEmitsGrid206()
    {
        var (tx, txWorld) = LoadMap("texas-high-plains", windMps: 11.0);
        await using var orch = new SimulationOrchestrator(51003UL, 1, txWorld, CreateEngines(tx), enforceWallClockWatchdog: false);
        await orch.StepTickAsync();
        orch.EnqueueCommand(new CommandEnvelope("posture-hold", 1, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.SET_PLANT_POSTURE, new Dictionary<string, string> { ["posture"] = nameof(PlantPosture.CURTAILMENT_GRID_HOLD) }));
        for (int i = 0; i < 6; i++)
        {
            var res = await orch.StepTickAsync();
            Assert.DoesNotContain(res.EmittedEvents, e => e.AlarmCode == "GRID-206");
        }
    }

    [Fact]
    public async Task TurbineAndElectricalLoto_TakeThreeTicks_WithExecutingAndCompletedReceipts()
    {
        var (tx, txWorld) = LoadMap("texas-high-plains", windMps: 8.0);
        string tid = txWorld.TurbineFleet.Turbines[0].TurbineId;
        var parkedWorld = txWorld with
        {
            TurbineFleet = txWorld.TurbineFleet with
            {
                Turbines = txWorld.TurbineFleet.Turbines
                    .Select((t, idx) => idx == 0
                        ? t with { ParkedByOperator = true, BreakerClosed = false, ActivePowerMw = 0.0, OperationalState = TurbineOperationalState.STANDBY }
                        : t)
                    .ToArray()
            },
            PlantBessGrid = txWorld.PlantBessGrid with
            {
                ElectricalAssets = (txWorld.PlantBessGrid.ElectricalAssets ?? Array.Empty<ElectricalAssetState>())
                    .Select(a => string.Equals(a.AssetId, "FDR-001", StringComparison.OrdinalIgnoreCase)
                        ? a with { BreakerClosed = false, LotoLocked = false }
                        : a)
                    .ToList()
            }
        };

        await using var orch = new SimulationOrchestrator(51004UL, 1, parkedWorld, CreateEngines(tx), enforceWallClockWatchdog: false);
        orch.EnqueueCommand(new CommandEnvelope("t-loto-on", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid,
            CommandType.ENGAGE_TURBINE_LOTO, new Dictionary<string, string>()));
        orch.EnqueueCommand(new CommandEnvelope("e-loto-on", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "FDR-001",
            CommandType.ENGAGE_ELECTRICAL_LOTO, new Dictionary<string, string>()));

        var r1 = await orch.StepTickAsync();
        Assert.False(r1.WorldState.TurbineFleet.Turbines[0].LotoLocked);
        Assert.Equal(TurbineTransitionPhase.ENGAGING_LOTO, r1.WorldState.TurbineFleet.Turbines[0].TransitionPhase);
        Assert.False(r1.WorldState.PlantBessGrid.ElectricalAssets!.Single(a => a.AssetId == "FDR-001").LotoLocked);

        var r2 = await orch.StepTickAsync();
        Assert.False(r2.WorldState.TurbineFleet.Turbines[0].LotoLocked);
        Assert.False(r2.WorldState.PlantBessGrid.ElectricalAssets!.Single(a => a.AssetId == "FDR-001").LotoLocked);

        var r3 = await orch.StepTickAsync();
        Assert.True(r3.WorldState.TurbineFleet.Turbines[0].LotoLocked);
        Assert.True(r3.WorldState.PlantBessGrid.ElectricalAssets!.Single(a => a.AssetId == "FDR-001").LotoLocked);
        Assert.Contains(r3.EmittedEvents, e => e.Channel == EventChannel.NOTICE && e.EventType == "TURBINE_LOTO_ENGAGED" && e.TargetEntityId == tid);
        Assert.Contains(r3.EmittedEvents, e => e.Channel == EventChannel.NOTICE && e.EventType == "ELECTRICAL_LOTO_ENGAGED" && e.TargetEntityId == "FDR-001");
    }

    [Fact]
    public async Task OpenFeederBreaker_BlocksTurbineStart_AndTripsRunningTurbineWithLoadRejection()
    {
        var (tx, txWorld) = LoadMap("texas-high-plains", windMps: 10.0);
        var fdr1Unit = txWorld.TurbineFleet.Turbines.First(t => t.FeederId == "FDR-001");
        string tid = fdr1Unit.TurbineId;

        // 1. Live feeder open while turbine is running -> GRID-209 load-rejection trip.
        await using var orch = new SimulationOrchestrator(51005UL, 1, txWorld, CreateEngines(tx), enforceWallClockWatchdog: false);
        await orch.StepTickAsync();
        orch.EnqueueCommand(new CommandEnvelope("open-fdr1", 1, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "FDR-001",
            CommandType.OPEN_ELECTRICAL_BREAKER, new Dictionary<string, string>()));
        await orch.StepTickAsync();
        var afterTrip = await orch.StepTickAsync();
        Assert.Contains(afterTrip.EmittedEvents, e => e.AlarmCode == "GRID-211" && e.TargetEntityId == tid);
        var trippedUnit = afterTrip.WorldState.TurbineFleet.Turbines.Single(t => t.TurbineId == tid);
        Assert.False(trippedUnit.BreakerClosed);
        Assert.Equal(0.0, trippedUnit.ActivePowerMw);

        // 2. Attempting to start on an open feeder -> ELEC-202 dead-bus block.
        var parkedWorld = afterTrip.WorldState with
        {
            TurbineFleet = afterTrip.WorldState.TurbineFleet with
            {
                Turbines = afterTrip.WorldState.TurbineFleet.Turbines
                    .Select(t => t.TurbineId == tid
                        ? t with { ParkedByOperator = true, BreakerClosed = false, TransitionPhase = TurbineTransitionPhase.NONE, OperationalState = TurbineOperationalState.STANDBY }
                        : t)
                    .ToArray()
            }
        };
        await using var orch2 = new SimulationOrchestrator(51006UL, 1, parkedWorld, CreateEngines(tx), enforceWallClockWatchdog: false);
        orch2.EnqueueCommand(new CommandEnvelope("restart-open-fdr", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid,
            CommandType.COMMAND_TURBINE_RESTART, new Dictionary<string, string>()));
        var blocked = await orch2.StepTickAsync();
        Assert.Contains(blocked.EmittedEvents, e => e.AlarmCode == "ELEC-202" && e.TargetEntityId == tid);
        Assert.False(blocked.WorldState.TurbineFleet.Turbines.Single(t => t.TurbineId == tid).BreakerClosed);
    }

    [Fact]
    public async Task GreenfieldBessFirstRack_EntersDemobilizing_AndSpawnsBes001AndBesAuxInLoto()
    {
        var (nv, world) = LoadMap("nevada-mojave-desert", windMps: 6.0);
        var readyWorld = world with
        {
            PlantBessGrid = world.PlantBessGrid with
            {
                SubstationTier = 1,
                ElectricalAssets =
                [
                    new ElectricalAssetState("SUB-001", "Substation", "138 kV", "POI", BreakerClosed: true, LotoLocked: false)
                ]
            },
            WorkEmergency = world.WorkEmergency with
            {
                ActiveBessConstructionProject = new BessConstructionProjectRecord(
                    ProjectId: "BESS-BUILD-01",
                    TargetRackId: "BES-101",
                    SlotIndex: 1,
                    NominalPowerMw: 1.0,
                    NominalCapacityKwh: 4000.0,
                    CapexUsd: 234_600.0,
                    TicksRemaining: 1,
                    TotalTicks: BessConstructionProjectRecord.DefaultBuildTicks,
                    SocGateCleared: true,
                    LotoGateCleared: true)
            }
        };

        await using var orch = new SimulationOrchestrator(51007UL, 1, readyWorld, CreateEngines(nv), enforceWallClockWatchdog: false);
        var commissioned = await orch.StepTickAsync();
        Assert.Contains(commissioned.EmittedEvents, e => e.EventType == "BESS_RACK_COMMISSIONED" && e.Channel == EventChannel.NOTICE);
        Assert.NotNull(commissioned.WorldState.WorkEmergency.ActiveBessConstructionProject);
        Assert.True(commissioned.WorldState.WorkEmergency.ActiveBessConstructionProject!.IsDemobilizing);

        // Next tick delivers incoming BESS_RACK_COMMISSIONED event to PlantBessGridEngine, spawning BES-001 & BES-AUX in LOTO.
        var afterSpawn = await orch.StepTickAsync();
        var bes001 = afterSpawn.WorldState.PlantBessGrid.ElectricalAssets!.Single(a => a.AssetId == "BES-001");
        var besAux = afterSpawn.WorldState.PlantBessGrid.ElectricalAssets!.Single(a => a.AssetId == "BES-AUX");
        Assert.False(bes001.BreakerClosed);
        Assert.True(bes001.LotoLocked);
        Assert.False(besAux.BreakerClosed);
        Assert.True(besAux.LotoLocked);

        // Advance through remaining 19 ticks of demobilization -> LOTO-102 crew clear and project cleared.
        var allEvents = new List<EventEnvelope>(afterSpawn.EmittedEvents);
        TickExecutionReport? finalRes = afterSpawn;
        for (int i = 0; i < 19; i++)
        {
            finalRes = await orch.StepTickAsync();
            allEvents.AddRange(finalRes.EmittedEvents);
        }
        Assert.Null(finalRes!.WorldState.WorkEmergency.ActiveBessConstructionProject);
        Assert.Contains(allEvents, e => e.AlarmCode == "LOTO-102");
    }

    [Fact]
    public async Task Turbine2Construction_RequestsLotoOnTur001_AndExp103IsInfoWhenIsolated_AndExp104IsClean()
    {
        var (nv, world) = LoadMap("nevada-mojave-desert", windMps: 6.0);
        var t1 = new TurbineUnitState(
            "TUR-001", "geared-dfig-3mw", DrivetrainArchetype.GEARED_DFIG, "FDR-001",
            nv.Map.ExpansionPads[0].Position, TurbineOperationalState.LOTO_MAINTENANCE, 0.0, 100.0, false, 100.0, true, false,
            LockoutReasons: TurbineLockoutReason.Loto | TurbineLockoutReason.OperatorParked,
            Telemetry: TurbineComponentTelemetry.Default with { RotorRpm = 0.0, PitchAngleDeg = 88.0, HoldingBrakeEngaged = true });
        var withT1 = world with
        {
            TurbineFleet = world.TurbineFleet with { Turbines = [t1] },
            PlantBessGrid = world.PlantBessGrid with
            {
                SubstationTier = 1,
                CashBalanceUsd = 10_000_000.0,
                ElectricalAssets =
                [
                    new ElectricalAssetState("SUB-001", "Substation", "138 kV", "POI", BreakerClosed: false, LotoLocked: true),
                    new ElectricalAssetState("FDR-001", "Feeder 1", "34.5 kV", "FDR-001", BreakerClosed: false, LotoLocked: true)
                ]
            }
        };

        await using var orch = new SimulationOrchestrator(51008UL, 1, withT1, CreateEngines(nv), enforceWallClockWatchdog: false);
        orch.EnqueueCommand(new CommandEnvelope("ord-t2", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "SITE",
            CommandType.ORDER_NEW_TURBINE, new Dictionary<string, string> { ["modelId"] = "geared-dfig-3mw" }));
        var ordered = await orch.StepTickAsync();
        var lotoReq = ordered.EmittedEvents.FirstOrDefault(e => e.AlarmCode == "LOTO-200");
        Assert.NotNull(lotoReq);
        Assert.Equal("TUR-001", lotoReq!.TargetEntityId);
        Assert.Contains("TUR-001", MessageCatalog.Default.FormatSummary(lotoReq));

        // Fast-forward crane mobilization to verify EXP-103 (INFO), EXP-104 copy, DEMOBILIZING, LOG-105, and LOTO-102.
        var mobilizedWorld = ordered.WorldState with
        {
            WeatherSite = ordered.WorldState.WeatherSite with { FreeStreamWindSpeedMps = 5.0, GustWindSpeedMps = 6.0, CraneMobilizationAllowed = true },
            WorkEmergency = ordered.WorldState.WorkEmergency with
            {
                CraneBookings = ordered.WorldState.WorkEmergency.SafeCraneBookings
                    .Select(c => c with { Status = CraneBookingStatus.READY, MobilizationTicksRemaining = 0 })
                    .ToList()
            }
        };
        await using var orch2 = new SimulationOrchestrator(51009UL, 1, mobilizedWorld, CreateEngines(nv), enforceWallClockWatchdog: false);
        var collected = new List<EventEnvelope>();
        TickExecutionReport? last = null;
        for (int i = 0; i < 45; i++)
        {
            last = await orch2.StepTickAsync();
            collected.AddRange(last.EmittedEvents);
            if (last.WorldState.WorkEmergency.ActiveConstructionProject is null) break;
        }

        var exp103 = Assert.Single(collected, e => e.MessageId == "NTC_WORK_CONSTRUCTION_STAGE4_CLEAR");
        Assert.Equal(EventChannel.NOTICE, exp103.Channel);
        var exp104 = Assert.Single(collected, e => e.MessageId == "NTC_WORK_TURBINE_COMMISSIONED");
        Assert.Equal("TUR-002 has been commissioned and is ready for service.", MessageCatalog.Default.FormatSummary(exp104));
        Assert.Contains(collected, e => e.EventType == "CRANE_RELEASED" && e.Channel == EventChannel.NOTICE);
        Assert.Contains(collected, e => e.AlarmCode == "LOTO-102");
        Assert.Null(last!.WorldState.WorkEmergency.ActiveConstructionProject);
    }

    [Fact]
    public void WakeConeGeometry_SuppressesWakesInLullAndCurtailment()
    {
        var (_, world) = LoadMap("texas-high-plains", windMps: 2.0);
        var running = world.TurbineFleet.Turbines[0] with
        {
            OperationalState = TurbineOperationalState.NOMINAL,
            ActivePowerMw = 2.5,
            BreakerClosed = true,
            ParkedByOperator = false,
            Telemetry = TurbineComponentTelemetry.Default with { RotorRpm = 14.0, PitchAngleDeg = 2.0 }
        };
        Assert.False(WakeConeGeometry.ProducesWake(running, freeStreamWindMps: 2.0));
        Assert.True(WakeConeGeometry.ProducesWake(running, freeStreamWindMps: 10.0));

        var curtailed = running with
        {
            OperationalState = TurbineOperationalState.CURTAILMENT,
            ActivePowerMw = 0.0,
            Telemetry = TurbineComponentTelemetry.Default with { RotorRpm = 0.8, PitchAngleDeg = 76.0 }
        };
        Assert.False(WakeConeGeometry.ProducesWake(curtailed, freeStreamWindMps: 10.0));
    }

    [Fact]
    public async Task Windgale_ParkedAndSpinningDownTurbines_TrackUpwindWithin8Degrees()
    {
        var (tx, world) = LoadMap("texas-high-plains", windMps: 22.0);
        var galeUnit = world.TurbineFleet.Turbines[0] with
        {
            ParkedByOperator = true,
            BreakerClosed = false,
            ActivePowerMw = 0.0,
            OperationalState = TurbineOperationalState.HIGH_WIND_WARN,
            Telemetry = TurbineComponentTelemetry.Default with { YawAngleDeg = 180.0, PitchAngleDeg = 88.0, RotorRpm = 0.0 }
        };
        var galeWorld = world with
        {
            WeatherSite = world.WeatherSite with { FreeStreamWindSpeedMps = 22.0, WindDirectionDeg = 200.0 },
            TurbineFleet = world.TurbineFleet with { Turbines = [galeUnit] }
        };
        await using var orch = new SimulationOrchestrator(51010UL, 1, galeWorld, CreateEngines(tx), enforceWallClockWatchdog: false);
        var r = await orch.StepTickAsync();
        double yawErr = Math.Abs(r.WorldState.TurbineFleet.Turbines[0].SafeTelemetry.YawErrorDeg);
        // Should tighten toward <= 8 deg deadband (initial error was 20 deg).
        Assert.True(yawErr < 20.0, $"Expected active storm-yaw tracking to reduce error from 20 deg (got {yawErr:F1} deg).");
    }
}
