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

/// <summary>
/// Closed-loop deterministic lifecycle invariant tests guarding Issue #53 and the 6 simulation
/// lifecycle invariants across all 5 decoupled engines and SimulationOrchestrator.
/// </summary>
public sealed class SimulationLifecycleInvariantTests
{
    private static (LoadedMapBundle Bundle, SimulationWorldState World, ISimulationEngine[] Engines) CreateHarness(
        string mapId = "nebraska-great-plains",
        double initialWindMps = 8.5,
        Func<SimulationWorldState, SimulationWorldState>? worldMutator = null)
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
            new ChaosEngine(events: Array.Empty<EventDefinition>(), wrenches: Array.Empty<WrenchDefinition>(), map: bundle.Map),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(
                economyProfile: bundle.Map.EconomyProfile,
                marketProfile: bundle.Map.SafeMarketProfile,
                mapMaxPads: bundle.Map.MaxPads)
        ];

        return (bundle, world, engines);
    }

    private static List<ElectricalAssetState> ReplaceAsset(
        IReadOnlyList<ElectricalAssetState> assets,
        string assetId,
        Func<ElectricalAssetState, ElectricalAssetState> updater)
    {
        var list = assets.ToList();
        int idx = list.FindIndex(a => string.Equals(a.AssetId, assetId, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
        {
            list[idx] = updater(list[idx]);
        }
        return list;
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
    public async Task Issue53_BessEarlyIdleAndLoto_HaltsEscalationAndCoolsSafely()
    {
        var (_, world, engines) = CreateHarness(worldMutator: w => w with
        {
            WeatherSite = w.WeatherSite with { AmbientTempC = 25.0 },
            PlantBessGrid = w.PlantBessGrid with
            {
                BessHvacFaulted = true,
                BessRackTempC = 42.0,
                BessPcsMode = BessPcsMode.IDLE,
                ElectricalAssets = ReplaceAsset(
                    ReplaceAsset(w.PlantBessGrid.ElectricalAssets!, "BES-001", a => a with { BreakerClosed = false, LotoLocked = true }),
                    "BES-AUX",
                    a => a with { BreakerClosed = false, LotoLocked = true })
            }
        });

        await using var orch = new SimulationOrchestrator(53001UL, 5, world, engines, enforceWallClockWatchdog: false);
        var events = new List<EventEnvelope>();

        // Run 360 simulated minutes (72 ticks x 5 min) while awaiting OEM contractor.
        for (int i = 0; i < 72; i++)
        {
            var r = await orch.StepTickAsync();
            events.AddRange(r.EmittedEvents);
        }

        Assert.True(orch.CurrentState.PlantBessGrid.BessRackTempC < 42.0,
            $"Expected isolated+IDLE BESS to cool below 42.0 C, got {orch.CurrentState.PlantBessGrid.BessRackTempC:F2} C");
        Assert.False(orch.CurrentState.PlantBessGrid.BessThermalLockoutActive);
        Assert.False(orch.CurrentState.PlantBessGrid.BessOffGasDetected);
        Assert.DoesNotContain(events, e => e.AlarmCode is "BESS-301" or "BESS-401" or "FIRE-402");
    }

    [Theory]
    [InlineData("BES-001")]
    [InlineData("BES-101")]
    public async Task Issue53_BessFireSuppression_QuenchesWithoutReIgnition_RejectsPatrol_AndRecoversOnOemRepair(string dispatchTarget)
    {
        var (_, world, engines) = CreateHarness(worldMutator: w => w with
        {
            WeatherSite = w.WeatherSite with { AmbientTempC = 25.0 },
            PlantBessGrid = w.PlantBessGrid with
            {
                BessHvacFaulted = true,
                BessThermalLockoutActive = true,
                BessOffGasDetected = true,
                BessRackTempC = 79.0,
                BessPcsMode = BessPcsMode.IDLE,
                ElectricalAssets = ReplaceAsset(
                    w.PlantBessGrid.ElectricalAssets!,
                    "BES-001",
                    a => a with { FireActive = true, Faulted = true, BreakerClosed = false })
            }
        });

        await using var orch = new SimulationOrchestrator(53002UL, 1, world, engines, enforceWallClockWatchdog: false);
        var events = new List<EventEnvelope>();

        // 1. Dispatch Fire pumper to BES-001 or BES-101.
        orch.EnqueueCommand(MakeCmd(
            EngineId.WORK_FLEET_EMERGENCY,
            CommandType.CREATE_WORK_ORDER,
            dispatchTarget,
            payload: new Dictionary<string, string>
            {
                ["templateId"] = "es-fire-pumper",
                ["priority"] = nameof(DispatchPriority.EMERGENCY)
            }));

        bool fireCleared = false;
        for (int i = 0; i < 110; i++)
        {
            var r = await orch.StepTickAsync();
            events.AddRange(r.EmittedEvents);
            var bes = r.WorldState.PlantBessGrid.ElectricalAssets!.First(a => a.AssetId == "BES-001");
            if (!bes.FireActive)
            {
                fireCleared = true;
                break;
            }
        }

        Assert.True(fireCleared, $"Expected Fire suppression dispatched to {dispatchTarget} to extinguish BES-001.");
        Assert.DoesNotContain(events, e => e.EventType == "AUTHORITY_FALSE_DISPATCH_FINE");
        Assert.True(orch.CurrentState.PlantBessGrid.BessRackTempC < 55.0);
        Assert.False(orch.CurrentState.PlantBessGrid.BessOffGasDetected);
        Assert.True(orch.CurrentState.PlantBessGrid.BessHvacFaulted);
        Assert.True(orch.CurrentState.PlantBessGrid.BessThermalLockoutActive);
        Assert.True(orch.CurrentState.PlantBessGrid.BessFireDamageActive);

        // 2. Advance 60 ticks and assert ZERO re-ignition loop!
        int fireEventsBefore = events.Count(e => e.AlarmCode == "FIRE-402");
        for (int i = 0; i < 60; i++)
        {
            var r = await orch.StepTickAsync();
            events.AddRange(r.EmittedEvents);
            var bes = r.WorldState.PlantBessGrid.ElectricalAssets!.First(a => a.AssetId == "BES-001");
            Assert.False(bes.FireActive);
        }
        Assert.Equal(fireEventsBefore, events.Count(e => e.AlarmCode == "FIRE-402"));

        // 3. $0 security patrol on BES-001 must NOT clear BESS HVAC fault or thermal lockout.
        orch.EnqueueCommand(MakeCmd(
            EngineId.WORK_FLEET_EMERGENCY,
            CommandType.CREATE_WORK_ORDER,
            "BES-001",
            orch.CurrentState.Tick,
            payload: new Dictionary<string, string>
            {
                ["templateId"] = "pw-security-patrol",
                ["priority"] = nameof(DispatchPriority.EMERGENCY)
            }));
        for (int i = 0; i < 60; i++)
        {
            await orch.StepTickAsync();
        }
        Assert.True(orch.CurrentState.PlantBessGrid.BessHvacFaulted);
        Assert.True(orch.CurrentState.PlantBessGrid.BessThermalLockoutActive);

        // 4A. Pre-fire BESS damage (BessFireDamageActive == false): routine OEM service ($4,000) clears all faults cleanly.
        var (bundle2, world2, _) = CreateHarness(worldMutator: w => w with
        {
            PlantBessGrid = w.PlantBessGrid with
            {
                BessHvacFaulted = true,
                BessThermalLockoutActive = true,
                BessOffGasDetected = false,
                BessFireDamageActive = false,
                BessRackTempC = 36.0,
                ElectricalAssets = ReplaceAsset(
                    ReplaceAsset(w.PlantBessGrid.ElectricalAssets!, "BES-001", a => a with { Faulted = true, EmergencyLockout = true, BreakerClosed = false, LotoLocked = true }),
                    "BES-AUX",
                    a => a with { BreakerClosed = false, LotoLocked = true })
            }
        });
        var plantEngine = new PlantBessGridEngine(economyProfile: bundle2.Map.EconomyProfile);
        var woDone = TestEventFactory.Create(
            EventId: "wo-bess-oem-done",
            Tick: 1,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: dispatchTarget,
            EventType: "WORK_ORDER_COMPLETED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: "OEM BESS service complete",
            Metadata: new Dictionary<string, string>
            {
                ["templateId"] = "ec-bess-oem-service",
                ["workType"] = nameof(WorkOrderType.CORRECTIVE),
                ["repairedSubsystem"] = nameof(WorkOrderSubsystem.BESS_PCS),
                ["lotoScope"] = nameof(LotoScope.ELECTRICAL_ASSET)
            });
        var outTick = await plantEngine.ExecuteTickAsync(
            new EngineTickInput(1, 1, world2, Array.Empty<CommandEnvelope>(), [woDone], new WindPark.Core.Rng.DeterministicRng(1UL, "test", 1)),
            CancellationToken.None);
        var afterRepair = outTick.StatePatch!(world2).PlantBessGrid;
        var besAfter = afterRepair.ElectricalAssets!.First(a => a.AssetId == "BES-001");
        Assert.False(afterRepair.BessHvacFaulted);
        Assert.False(afterRepair.BessThermalLockoutActive);
        Assert.False(besAfter.Faulted);
        Assert.False(besAfter.EmergencyLockout);
        Assert.True(afterRepair.BessRackTempC <= 26.0);

        // 4B. Post-fire severe damage (BessFireDamageActive == true): routine $4,000 service CANNOT clear lockout; major overhaul required.
        var postFireWorld = world2 with
        {
            PlantBessGrid = world2.PlantBessGrid with { BessFireDamageActive = true }
        };
        var outOemPostFire = await plantEngine.ExecuteTickAsync(
            new EngineTickInput(2, 1, postFireWorld, Array.Empty<CommandEnvelope>(), [woDone with { Tick = 2 }], new WindPark.Core.Rng.DeterministicRng(2UL, "test", 2)),
            CancellationToken.None);
        var afterOemPostFire = outOemPostFire.StatePatch!(postFireWorld).PlantBessGrid;
        var besPostOem = afterOemPostFire.ElectricalAssets!.First(a => a.AssetId == "BES-001");
        Assert.True(afterOemPostFire.BessFireDamageActive);
        Assert.True(afterOemPostFire.BessThermalLockoutActive);
        Assert.True(besPostOem.Faulted);
        Assert.True(besPostOem.EmergencyLockout);
        Assert.Contains(outOemPostFire.EmittedEvents, e => e.AlarmCode == "BESS-206");

        var woOverhaulDone = TestEventFactory.Create(
            EventId: "wo-bess-overhaul-done",
            Tick: 3,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: dispatchTarget,
            EventType: "WORK_ORDER_COMPLETED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: "Major BESS overhaul complete",
            Metadata: new Dictionary<string, string>
            {
                ["templateId"] = "ec-bess-rack-cell-refresh",
                ["workType"] = nameof(WorkOrderType.MAJOR_COMPONENT_SWAP),
                ["repairedSubsystem"] = nameof(WorkOrderSubsystem.BESS_PCS),
                ["lotoScope"] = nameof(LotoScope.ELECTRICAL_ASSET)
            });
        var outOverhaul = await plantEngine.ExecuteTickAsync(
            new EngineTickInput(3, 1, outOemPostFire.StatePatch!(postFireWorld), Array.Empty<CommandEnvelope>(), [woOverhaulDone], new WindPark.Core.Rng.DeterministicRng(3UL, "test", 3)),
            CancellationToken.None);
        var afterOverhaul = outOverhaul.StatePatch!(outOemPostFire.StatePatch!(postFireWorld)).PlantBessGrid;
        var besAfterOverhaul = afterOverhaul.ElectricalAssets!.First(a => a.AssetId == "BES-001");
        Assert.False(afterOverhaul.BessFireDamageActive);
        Assert.False(afterOverhaul.BessThermalLockoutActive);
        Assert.False(besAfterOverhaul.Faulted);
        Assert.False(besAfterOverhaul.EmergencyLockout);
    }

    [Fact]
    public async Task Bess401_OffGasEmergency_QualifiesForFireDispatchWithoutFalseFine()
    {
        var (_, world, engines) = CreateHarness(worldMutator: w => w with
        {
            PlantBessGrid = w.PlantBessGrid with
            {
                BessHvacFaulted = true,
                BessThermalLockoutActive = true,
                BessOffGasDetected = true,
                BessRackTempC = 67.0,
                BessPcsMode = BessPcsMode.IDLE,
                ElectricalAssets = ReplaceAsset(w.PlantBessGrid.ElectricalAssets!, "BES-001", a => a with { BreakerClosed = false, LotoLocked = true })
            }
        });

        await using var orch = new SimulationOrchestrator(53003UL, 1, world, engines, enforceWallClockWatchdog: false);
        orch.EnqueueCommand(MakeCmd(
            EngineId.WORK_FLEET_EMERGENCY,
            CommandType.CREATE_WORK_ORDER,
            "BES-001",
            payload: new Dictionary<string, string>
            {
                ["templateId"] = "es-fire-pumper",
                ["priority"] = nameof(DispatchPriority.EMERGENCY)
            }));

        var events = new List<EventEnvelope>();
        for (int i = 0; i < 110; i++)
        {
            var r = await orch.StepTickAsync();
            events.AddRange(r.EmittedEvents);
        }

        Assert.DoesNotContain(events, e => e.EventType == "AUTHORITY_FALSE_DISPATCH_FINE");
        Assert.False(orch.CurrentState.PlantBessGrid.BessOffGasDetected);
        Assert.False(orch.CurrentState.PlantBessGrid.BessFireDamageActive);
    }

    [Fact]
    public async Task PlantEmergencyShutdown_DoesNotDeadlockOnContainedBessOrTurbineLockouts()
    {
        var (_, world, engines) = CreateHarness(worldMutator: w => w with
        {
            PlantBessGrid = w.PlantBessGrid with
            {
                PlantEmergencyActive = true,
                PlantEmergencyPhase = PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION,
                PlantSafetyInspectionPassed = false,
                BessHvacFaulted = true,
                BessThermalLockoutActive = true,
                BessOffGasDetected = false,
                ElectricalAssets = ReplaceAsset(
                    ReplaceAsset(w.PlantBessGrid.ElectricalAssets!, "BES-001", a => a with { FireActive = false, Faulted = true, EmergencyLockout = true, BreakerClosed = false }),
                    "SUB-001",
                    a => a with { FireActive = false, Faulted = true, EmergencyLockout = true, BreakerClosed = false })
            },
            TurbineFleet = w.TurbineFleet with
            {
                Turbines = w.TurbineFleet.Turbines
                    .Select((t, idx) => idx == 0 ? t with { CatastrophicFailure = true, NacelleFireActive = false, BreakerClosed = false, ParkedByOperator = true } : t)
                    .ToList()
            }
        });

        await using var orch = new SimulationOrchestrator(53004UL, 5, world, engines, enforceWallClockWatchdog: false);
        orch.EnqueueCommand(MakeCmd(
            EngineId.WORK_FLEET_EMERGENCY,
            CommandType.CREATE_WORK_ORDER,
            "PLANT",
            payload: new Dictionary<string, string>
            {
                ["templateId"] = "pw-plant-emergency-safety-inspection",
                ["priority"] = nameof(DispatchPriority.EMERGENCY)
            }));

        bool readyForReset = false;
        for (int i = 0; i < 80; i++)
        {
            var r = await orch.StepTickAsync();
            if (r.WorldState.PlantBessGrid.PlantEmergencyPhase == PlantEmergencyPhase.STEP_8_READY_FOR_RESET)
            {
                readyForReset = true;
                break;
            }
        }

        Assert.True(readyForReset, "Step 8 safety inspection should pass when only contained post-trip lockouts remain.");
    }

    [Fact]
    public async Task Orchestrator_DeliversEventsStrictlyOncePerEngine_NoDoubleDieselTestOrDoubleRackRefresh()
    {
        var (_, world, engines) = CreateHarness(worldMutator: w => w with
        {
            PlantBessGrid = w.PlantBessGrid with
            {
                DieselTotalRuntimeHours = 0.0,
                DieselHoursSinceLastService = 0.0,
                DieselFuelReservePct = 90.0
            }
        });

        await using var orch = new SimulationOrchestrator(53005UL, 1, world, engines, enforceWallClockWatchdog: false);
        orch.EnqueueCommand(MakeCmd(
            EngineId.WORK_FLEET_EMERGENCY,
            CommandType.CREATE_WORK_ORDER,
            "GEN-001",
            payload: new Dictionary<string, string>
            {
                ["templateId"] = "pw-diesel-gen-test",
                ["priority"] = nameof(DispatchPriority.EMERGENCY)
            }));

        var events = new List<EventEnvelope>();
        for (int i = 0; i < 120; i++)
        {
            var r = await orch.StepTickAsync();
            events.AddRange(r.EmittedEvents);
        }

        int testCompletedCount = events.Count(e => e.AlarmCode == "AUX-107");
        Assert.Equal(1, testCompletedCount);
        Assert.Equal(DispatchPricingPolicy.DieselTestRuntimeHours, orch.CurrentState.PlantBessGrid.DieselTotalRuntimeHours, 3);
    }

    [Fact]
    public async Task MainTransformer_IsolatedInLoto_DoesNotHeatOrGenerateDga()
    {
        var (bundle, world, _) = CreateHarness(worldMutator: w => w with
        {
            WeatherSite = w.WeatherSite with { AmbientTempC = 40.0 },
            PlantBessGrid = w.PlantBessGrid with
            {
                ElectricalAssets = ReplaceAsset(w.PlantBessGrid.ElectricalAssets!, "SUB-001", a => a with { BreakerClosed = false, LotoLocked = true }),
                BessSubstationTelemetry = w.PlantBessGrid.SafeSubstationTelemetry with
                {
                    MainXfmrCoolingFoulingPct = 65.0,
                    MainXfmrTopOilTempC = 92.0,
                    MainXfmrDgaH2Ppm = 200.0
                }
            }
        });

        var plantEngine = new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile);
        var cur = world;
        var events = new List<EventEnvelope>();
        for (long t = 1; t <= 20; t++)
        {
            var res = await plantEngine.ExecuteTickAsync(
                new EngineTickInput(t, 1, cur, Array.Empty<CommandEnvelope>(), Array.Empty<EventEnvelope>(), new WindPark.Core.Rng.DeterministicRng(53006UL, "plant", t)),
                CancellationToken.None);
            cur = res.StatePatch!(cur);
            events.AddRange(res.EmittedEvents);
        }

        Assert.True(cur.PlantBessGrid.SafeSubstationTelemetry.MainXfmrTopOilTempC < 70.0);
        Assert.Equal(200.0, cur.PlantBessGrid.SafeSubstationTelemetry.MainXfmrDgaH2Ppm);
        Assert.DoesNotContain(events, e => e.AlarmCode is "XFMR-401" or "XFMR-402");
    }

    [Fact]
    public async Task DieselAtsAuto_WhenGenIdleOff_DoesNotCrankOrDrainStarterBattery()
    {
        var (_, world, engines) = CreateHarness(worldMutator: w => w with
        {
            PlantBessGrid = w.PlantBessGrid with
            {
                UtilityBlackoutActive = true,
                AuxBusSource = AuxBusSource.UPS_BATTERY,
                AtsTransferMode = AtsTransferMode.AUTO,
                DieselOperatingMode = AuxUnitOperatingMode.IDLE_OFF,
                DieselAtsStartDelayTicksRemaining = 1,
                DieselStarterBatteryVoltageV = 25.0,
                ElectricalAssets = ReplaceAsset(w.PlantBessGrid.ElectricalAssets!, "SUB-001", a => a with { BreakerClosed = false })
            }
        });

        await using var orch = new SimulationOrchestrator(53007UL, 1, world, engines, enforceWallClockWatchdog: false);
        var events = new List<EventEnvelope>();
        for (int i = 0; i < 20; i++)
        {
            var r = await orch.StepTickAsync();
            events.AddRange(r.EmittedEvents);
        }

        Assert.DoesNotContain(events, e => e.AlarmCode is "GRID-205" or "AUX-402");
        Assert.Equal(0, orch.CurrentState.PlantBessGrid.DieselSpoolUpTicksRemaining);
        Assert.True(orch.CurrentState.PlantBessGrid.DieselStarterBatteryVoltageV >= 24.9);
    }

    [Fact]
    public async Task Turbine_YawNacelleService_CoolsMotorAndPreventsSameTickRelatch()
    {
        var (bundle, world, _) = CreateHarness(worldMutator: w =>
        {
            var t0 = w.TurbineFleet.Turbines[0];
            return w with
            {
                WeatherSite = w.WeatherSite with { AmbientTempC = 22.0 },
                TurbineFleet = w.TurbineFleet with
                {
                    Turbines = new[]
                    {
                        t0 with
                        {
                            LotoLocked = true,
                            ParkedByOperator = true,
                            BreakerClosed = false,
                            YawMotorThermalLockout = true,
                            Telemetry = t0.SafeTelemetry with { YawMotorTempC = 125.0 }
                        }
                    }.Concat(w.TurbineFleet.Turbines.Skip(1)).ToList()
                }
            };
        });

        string tid = world.TurbineFleet.Turbines[0].TurbineId;
        var turEngine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);
        var woDone = TestEventFactory.Create(
            EventId: "wo-yaw-svc",
            Tick: 1,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: tid,
            EventType: "WORK_ORDER_COMPLETED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: "Yaw nacelle service complete",
            Metadata: new Dictionary<string, string>
            {
                ["templateId"] = "pw-yaw-nacelle-service",
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.YAW_TOWER_NACELLE),
                ["workType"] = nameof(WorkOrderType.CORRECTIVE)
            });

        var res = await turEngine.ExecuteTickAsync(
            new EngineTickInput(1, 1, world, Array.Empty<CommandEnvelope>(), [woDone], new WindPark.Core.Rng.DeterministicRng(53008UL, "tur", 1)),
            CancellationToken.None);
        var after = res.StatePatch!(world).TurbineFleet.Turbines[0];
        Assert.False(after.YawMotorThermalLockout);
        Assert.True(after.SafeTelemetry.YawMotorTempC < 50.0);
    }

    [Fact]
    public async Task Turbine_LotoPlusPlcOffline_AllowsLotoRemovalAndRebootEscape()
    {
        var (_, world, engines) = CreateHarness(worldMutator: w =>
        {
            var t0 = w.TurbineFleet.Turbines[0];
            return w with
            {
                TurbineFleet = w.TurbineFleet with
                {
                    Turbines = new[]
                    {
                        t0 with
                        {
                            LotoLocked = true,
                            ParkedByOperator = true,
                            BreakerClosed = false,
                            PlcHeartbeatOk = false
                        }
                    }.Concat(w.TurbineFleet.Turbines.Skip(1)).ToList()
                }
            };
        });

        string tid = world.TurbineFleet.Turbines[0].TurbineId;
        await using var orch = new SimulationOrchestrator(53009UL, 1, world, engines, enforceWallClockWatchdog: false);

        orch.EnqueueCommand(MakeCmd(EngineId.TURBINE_SUBSYSTEMS, CommandType.REMOVE_TURBINE_LOTO, tid));
        await orch.StepTickAsync();
        await orch.StepTickAsync();
        await orch.StepTickAsync();
        Assert.False(orch.CurrentState.TurbineFleet.Turbines[0].LotoLocked);

        orch.EnqueueCommand(MakeCmd(EngineId.TURBINE_SUBSYSTEMS, CommandType.REBOOT_TURBINE_CONTROLLER, tid, orch.CurrentState.Tick));
        for (int i = 0; i < 12; i++)
        {
            await orch.StepTickAsync();
        }

        Assert.True(orch.CurrentState.TurbineFleet.Turbines[0].PlcHeartbeatOk);
    }

    [Fact]
    public async Task Turbine_YawMotorFailedDuringUntwist_AbortsToStandbyForRepair()
    {
        var (_, world, engines) = CreateHarness(worldMutator: w =>
        {
            var t0 = w.TurbineFleet.Turbines[0];
            return w with
            {
                TurbineFleet = w.TurbineFleet with
                {
                    Turbines = new[]
                    {
                        t0 with
                        {
                            BreakerClosed = false,
                            ParkedByOperator = false,
                            ActivePowerMw = 0.0,
                            TransitionPhase = TurbineTransitionPhase.YAW_UNTWISTING,
                            TransitionTicksRemaining = 20,
                            YawMotorFailed = true,
                            Telemetry = t0.SafeTelemetry with { RotorRpm = 0.0 }
                        }
                    }.Concat(w.TurbineFleet.Turbines.Skip(1)).ToList()
                }
            };
        });

        await using var orch = new SimulationOrchestrator(53010UL, 1, world, engines, enforceWallClockWatchdog: false);
        var r = await orch.StepTickAsync();
        var after = r.WorldState.TurbineFleet.Turbines[0];
        Assert.Equal(TurbineTransitionPhase.NONE, after.TransitionPhase);
        Assert.True(after.ParkedByOperator);
        Assert.Contains(r.EmittedEvents, e => e.AlarmCode == "YAW-304");
    }

    [Fact]
    public async Task Turbine_TemplateStrictness_NonDrivetrainLotoClearsCatastrophic_OilServiceDoesNot_AndSensorTestDoesNot()
    {
        var (bundle, world, _) = CreateHarness(worldMutator: w =>
        {
            var t0 = w.TurbineFleet.Turbines[0];
            return w with
            {
                TurbineFleet = w.TurbineFleet with
                {
                    Turbines = new[]
                    {
                        t0 with
                        {
                            LotoLocked = true,
                            ParkedByOperator = true,
                            BreakerClosed = false,
                            CatastrophicFailure = true,
                            NacelleFireActive = false,
                            BladeHeaterFaulted = true,
                            Telemetry = t0.SafeTelemetry with { LpsIntact = false, GearboxOilLevelPct = 40.0 }
                        }
                    }.Concat(w.TurbineFleet.Turbines.Skip(1)).ToList()
                }
            };
        });

        string tid = world.TurbineFleet.Turbines[0].TurbineId;
        var turEngine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);

        // 1. Sensor test must NOT clear LPS/blade heater faults or CatastrophicFailure.
        var sensorTestDone = TestEventFactory.Create(
            "wo-sens-test", 1, EngineId.WORK_FLEET_EMERGENCY, tid, "WORK_ORDER_COMPLETED",
            AlarmSeverity.INFO, EventVisibility.INTERNAL_BUS_ONLY, null, "Sensor test",
            new Dictionary<string, string>
            {
                ["templateId"] = "pw-sensor-test",
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.CMS_ANCILLARY),
                ["workType"] = nameof(WorkOrderType.PREVENTIVE)
            });
        var r1 = await turEngine.ExecuteTickAsync(
            new EngineTickInput(1, 1, world, Array.Empty<CommandEnvelope>(), [sensorTestDone], new WindPark.Core.Rng.DeterministicRng(53011UL, "tur", 1)),
            CancellationToken.None);
        var w1 = r1.StatePatch!(world);
        Assert.True(w1.TurbineFleet.Turbines[0].BladeHeaterFaulted);
        Assert.False(w1.TurbineFleet.Turbines[0].SafeTelemetry.LpsIntact);
        Assert.True(w1.TurbineFleet.Turbines[0].CatastrophicFailure);

        // 2. Gearbox oil service restores oil level without clearing CatastrophicFailure.
        var oilDone = TestEventFactory.Create(
            "wo-oil-svc", 2, EngineId.WORK_FLEET_EMERGENCY, tid, "WORK_ORDER_COMPLETED",
            AlarmSeverity.INFO, EventVisibility.INTERNAL_BUS_ONLY, null, "Oil service",
            new Dictionary<string, string>
            {
                ["templateId"] = "pw-gearbox-oil-service",
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.DRIVETRAIN_GEARBOX),
                ["workType"] = nameof(WorkOrderType.PREVENTIVE)
            });
        var r2 = await turEngine.ExecuteTickAsync(
            new EngineTickInput(2, 1, w1, Array.Empty<CommandEnvelope>(), [oilDone], new WindPark.Core.Rng.DeterministicRng(53011UL, "tur", 2)),
            CancellationToken.None);
        var w2 = r2.StatePatch!(w1);
        Assert.Equal(100.0, w2.TurbineFleet.Turbines[0].SafeTelemetry.GearboxOilLevelPct);
        Assert.True(w2.TurbineFleet.Turbines[0].CatastrophicFailure);

        // 3. Converter corrective repair clears non-drivetrain LOTO breach CatastrophicFailure.
        var convDone = TestEventFactory.Create(
            "wo-conv-rep", 3, EngineId.WORK_FLEET_EMERGENCY, tid, "WORK_ORDER_COMPLETED",
            AlarmSeverity.INFO, EventVisibility.INTERNAL_BUS_ONLY, null, "Converter repair",
            new Dictionary<string, string>
            {
                ["templateId"] = "pw-converter-electrical-repair",
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.CONVERTER_ELECTRICAL),
                ["workType"] = nameof(WorkOrderType.CORRECTIVE)
            });
        var r3 = await turEngine.ExecuteTickAsync(
            new EngineTickInput(3, 1, w2, Array.Empty<CommandEnvelope>(), [convDone], new WindPark.Core.Rng.DeterministicRng(53011UL, "tur", 3)),
            CancellationToken.None);
        var w3 = r3.StatePatch!(w2);
        Assert.False(w3.TurbineFleet.Turbines[0].CatastrophicFailure);
    }

    [Fact]
    public async Task PlantBessGrid_GridBlackoutAndAgcWave_AutoRestoreAfterCountdown_DebugRemainsIndefinite()
    {
        var (bundle, world, _) = CreateHarness();
        var plantEngine = new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile);

        var blackoutEv = TestEventFactory.Create(
            "ev-grid-blk", 1, EngineId.CHAOS_ENGINE, "SUB-001", "INTERNAL_EVENT_EFFECT",
            AlarmSeverity.CRITICAL, EventVisibility.INTERNAL_BUS_ONLY, null, "Regional grid blackout",
            new Dictionary<string, string> { ["eventId"] = "regional-grid-blackout" });
        var agcEv = TestEventFactory.Create(
            "ev-agc", 1, EngineId.CHAOS_ENGINE, "SUB-001", "INTERNAL_EVENT_EFFECT",
            AlarmSeverity.WARNING, EventVisibility.INTERNAL_BUS_ONLY, null, "Negative pricing wave",
            new Dictionary<string, string> { ["eventId"] = "negative-pricing-curtailment-wave" });

        var r1 = await plantEngine.ExecuteTickAsync(
            new EngineTickInput(1, 60, world, Array.Empty<CommandEnvelope>(), [blackoutEv, agcEv], new WindPark.Core.Rng.DeterministicRng(53012UL, "plant", 1)),
            CancellationToken.None);
        var cur = r1.StatePatch!(world);
        Assert.True(cur.PlantBessGrid.UtilityBlackoutActive);
        Assert.True(cur.PlantBessGrid.UtilityBlackoutTicksRemaining > 0);
        Assert.False(cur.PlantBessGrid.ElectricalAssets!.First(a => a.AssetId == "SUB-001").BreakerClosed);
        Assert.NotNull(cur.PlantBessGrid.AgcCurtailmentCapMw);
        Assert.True(cur.PlantBessGrid.AgcCurtailmentEventTicksRemaining > 0);

        var events = new List<EventEnvelope>();
        for (long t = 2; t <= 20; t++)
        {
            var rt = await plantEngine.ExecuteTickAsync(
                new EngineTickInput(t, 60, cur, Array.Empty<CommandEnvelope>(), Array.Empty<EventEnvelope>(), new WindPark.Core.Rng.DeterministicRng(53012UL, "plant", t)),
                CancellationToken.None);
            cur = rt.StatePatch!(cur);
            events.AddRange(rt.EmittedEvents);
        }

        Assert.False(cur.PlantBessGrid.UtilityBlackoutActive);
        Assert.Null(cur.PlantBessGrid.AgcCurtailmentCapMw);
        Assert.Contains(events, e => e.Channel == EventChannel.NOTICE && e.EventType == "UTILITY_GRID_RESTORED");
        Assert.Contains(events, e => e.AlarmCode == "GRID-114");
        Assert.DoesNotContain(events, e => e.AlarmCode == "GRID-117");

        // Debug FORCE_GRID_BLACKOUT stays indefinite (timer = 0).
        var dbgCmd = MakeCmd(
            EngineId.PLANT_BESS_GRID,
            CommandType.DEBUG_GRID_ECONOMY_OVERRIDE,
            "SUB-001",
            21,
            CommandIssuer.DEBUG_TOOLS,
            new Dictionary<string, string> { ["action"] = "FORCE_GRID_BLACKOUT" });
        var rd = await plantEngine.ExecuteTickAsync(
            new EngineTickInput(21, 60, cur, [dbgCmd], Array.Empty<EventEnvelope>(), new WindPark.Core.Rng.DeterministicRng(53012UL, "plant", 21)),
            CancellationToken.None);
        var dbgState = rd.StatePatch!(cur).PlantBessGrid;
        Assert.True(dbgState.UtilityBlackoutActive);
        Assert.Equal(0, dbgState.UtilityBlackoutTicksRemaining);
    }

    [Fact]
    public async Task Security_PoliceSweepClearsLingeringTamperAndTurbineIntrusionLockout()
    {
        var (_, world, engines) = CreateHarness(worldMutator: w =>
        {
            var t0 = w.TurbineFleet.Turbines[0];
            return w with
            {
                PlantBessGrid = w.PlantBessGrid with
                {
                    BessSubstationTelemetry = w.PlantBessGrid.SafeSubstationTelemetry with
                    {
                        SubstationSecurityStatus = SecuritySensorStatus.TAMPER,
                        SubstationOtIdsStatus = SecuritySensorStatus.TAMPER
                    }
                },
                TurbineFleet = w.TurbineFleet with
                {
                    Turbines = new[]
                    {
                        t0 with
                        {
                            SecurityIntrusionLockout = true,
                            SecurityPacs = new TurbineSecurityPacsState(SecuritySensorStatus.TAMPER, true, true, true, true, true)
                        }
                    }.Concat(w.TurbineFleet.Turbines.Skip(1)).ToList()
                }
            };
        });

        await using var orch = new SimulationOrchestrator(53013UL, 1, world, engines, enforceWallClockWatchdog: false);
        orch.EnqueueCommand(MakeCmd(
            EngineId.WORK_FLEET_EMERGENCY,
            CommandType.CREATE_WORK_ORDER,
            "SUB-001",
            payload: new Dictionary<string, string>
            {
                ["templateId"] = "es-police-squad",
                ["priority"] = nameof(DispatchPriority.EMERGENCY)
            }));

        for (int i = 0; i < 30; i++)
        {
            await orch.StepTickAsync();
        }

        Assert.Equal(SecuritySensorStatus.ARMED, orch.CurrentState.PlantBessGrid.SafeSubstationTelemetry.SubstationSecurityStatus);
        Assert.Equal(SecuritySensorStatus.SECURE, orch.CurrentState.PlantBessGrid.SafeSubstationTelemetry.SubstationOtIdsStatus);
        Assert.False(orch.CurrentState.TurbineFleet.Turbines[0].SecurityIntrusionLockout);
        Assert.False(orch.CurrentState.TurbineFleet.Turbines[0].SafeSecurityPacs.IntrusionLockoutActive);
    }

    [Fact]
    public async Task Turbine_StoppedAfterFire_CoolsBrakeStatorConverterAndGearboxBelowCritical()
    {
        var (bundle, world, _) = CreateHarness(worldMutator: w =>
        {
            var t0 = w.TurbineFleet.Turbines[0];
            return w with
            {
                WeatherSite = w.WeatherSite with { AmbientTempC = 20.0 },
                TurbineFleet = w.TurbineFleet with
                {
                    Turbines = new[]
                    {
                        t0 with
                        {
                            ParkedByOperator = true,
                            BreakerClosed = false,
                            NacelleFireActive = true,
                            Telemetry = t0.SafeTelemetry with
                            {
                                BrakeDiscTempC = 245.0,
                                GearboxOilTempC = 192.0,
                                StatorWindingTempC = 130.0,
                                ConverterTempC = 105.0,
                                SmokeDetected = true
                            }
                        }
                    }.Concat(w.TurbineFleet.Turbines.Skip(1)).ToList()
                }
            };
        });

        string tid = world.TurbineFleet.Turbines[0].TurbineId;
        var turEngine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);
        var fireDone = TestEventFactory.Create(
            "fire-done", 1, EngineId.WORK_FLEET_EMERGENCY, tid, "EMERGENCY_RESCUE_COMPLETED",
            AlarmSeverity.INFO, EventVisibility.INTERNAL_BUS_ONLY, null, "Fire extinguished",
            new Dictionary<string, string> { ["emergencyAgency"] = nameof(EmergencyAgencyType.FIRE) });

        var r1 = await turEngine.ExecuteTickAsync(
            new EngineTickInput(1, 1, world, Array.Empty<CommandEnvelope>(), [fireDone], new WindPark.Core.Rng.DeterministicRng(53014UL, "tur", 1)),
            CancellationToken.None);
        var after = r1.StatePatch!(world).TurbineFleet.Turbines[0];
        Assert.False(after.NacelleFireActive);
        Assert.False(after.SafeTelemetry.SmokeDetected);
        Assert.True(after.SafeTelemetry.BrakeDiscTempC < 100.0);
        Assert.True(after.SafeTelemetry.GearboxOilTempC < 80.0);
        Assert.True(after.SafeTelemetry.StatorWindingTempC < 100.0);
        Assert.True(after.SafeTelemetry.ConverterTempC < 80.0);
    }

    [Fact]
    public async Task Turbine_YawBrakeDrag_HaltsHeatingOnThermalLockoutOrFaultTrip_AndCools()
    {
        var (bundle, world, _) = CreateHarness(worldMutator: w =>
        {
            var t0 = w.TurbineFleet.Turbines[0];
            return w with
            {
                WeatherSite = w.WeatherSite with { AmbientTempC = 32.0, FreeStreamWindSpeedMps = 20.0 },
                TurbineFleet = w.TurbineFleet with
                {
                    Turbines = new[]
                    {
                        t0 with
                        {
                            ParkedByOperator = false,
                            LotoLocked = false,
                            BreakerClosed = false,
                            GroundFaultAlarm = true,
                            OperationalState = TurbineOperationalState.FAULT_TRIP,
                            YawBrakeDragActive = true,
                            YawMotorThermalLockout = true,
                            Telemetry = t0.SafeTelemetry with { YawMotorTempC = 112.0 }
                        }
                    }.Concat(w.TurbineFleet.Turbines.Skip(1)).ToList()
                },
                DomainInternal = w.SafeDomainInternal with
                {
                    Turbines = new Dictionary<string, TurbineInternalState>(StringComparer.OrdinalIgnoreCase)
                    {
                        [t0.TurbineId] = w.SafeDomainInternal.GetTurbine(t0.TurbineId) with { YawBrakeDragMultiplier = 2.5 }
                    }
                }
            };
        });

        var turEngine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);
        var cur = world;
        for (long t = 1; t <= 20; t++)
        {
            var r = await turEngine.ExecuteTickAsync(
                new EngineTickInput(t, 1, cur, Array.Empty<CommandEnvelope>(), Array.Empty<EventEnvelope>(), new WindPark.Core.Rng.DeterministicRng(53015UL, "tur", t)),
                CancellationToken.None);
            cur = r.StatePatch!(cur);
        }

        var after = cur.TurbineFleet.Turbines[0];
        Assert.True(after.SafeTelemetry.YawMotorTempC < 75.0, $"Expected locked-out yaw motor to cool, got {after.SafeTelemetry.YawMotorTempC:F1} C");
        Assert.False(after.YawMotorFailed);
    }

    [Fact]
    public async Task Turbine_YawBatteryTest_ExecutesOnRetrofittedTurbine()
    {
        var (bundle, world, _) = CreateHarness(worldMutator: w =>
        {
            var t0 = w.TurbineFleet.Turbines[0];
            return w with
            {
                WeatherSite = w.WeatherSite with { DayNumber = 120 },
                TurbineFleet = w.TurbineFleet with
                {
                    Turbines = new[]
                    {
                        t0 with
                        {
                            InstalledRetrofits = ["YAW_BACKUP_BATTERY"],
                            YawBackupBatteryLastTestedDay = 1
                        }
                    }.Concat(w.TurbineFleet.Turbines.Skip(1)).ToList()
                }
            };
        });

        string tid = world.TurbineFleet.Turbines[0].TurbineId;
        var turEngine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);
        var woDone = TestEventFactory.Create(
            "wo-yaw-batt", 1, EngineId.WORK_FLEET_EMERGENCY, tid, "WORK_ORDER_COMPLETED",
            AlarmSeverity.INFO, EventVisibility.INTERNAL_BUS_ONLY, null, "Yaw battery test",
            new Dictionary<string, string>
            {
                ["templateId"] = "pw-yaw-battery-test",
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.YAW_TOWER_NACELLE),
                ["workType"] = nameof(WorkOrderType.PREVENTIVE)
            });

        var r = await turEngine.ExecuteTickAsync(
            new EngineTickInput(1, 1, world, Array.Empty<CommandEnvelope>(), [woDone], new WindPark.Core.Rng.DeterministicRng(53016UL, "tur", 1)),
            CancellationToken.None);
        var after = r.StatePatch!(world).TurbineFleet.Turbines[0];
        Assert.Equal(120, after.YawBackupBatteryLastTestedDay);
        Assert.DoesNotContain(r.EmittedEvents, e => e.Summary.Contains("skipped", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Orchestrator_BessRackRefreshAndGroundFaultAndClue_DeliverStrictlyOnce()
    {
        var (_, world, engines) = CreateHarness(worldMutator: w =>
        {
            var racks = w.PlantBessGrid.SafeSubstationTelemetry.SafeRacks
                .Select((rk, i) => rk with { CellHealthPct = i < 2 ? 40.0 : 95.0 })
                .ToList();
            return w with
            {
                PlantBessGrid = w.PlantBessGrid with
                {
                    BessSubstationTelemetry = w.PlantBessGrid.SafeSubstationTelemetry with { BessRacks = racks }
                }
            };
        });

        await using var orch = new SimulationOrchestrator(53017UL, 1, world, engines, enforceWallClockWatchdog: false);
        string tid = world.TurbineFleet.Turbines[0].TurbineId;

        // 1. Trigger a one-shot ground fault and qualitative clue via a custom Chaos-free orchestrator?
        // Instead verify BESS_RACK_CELLS_REFRESHED via orchestrator? Use WorkFleetEmergencyEngine -> PlantBessGrid via real direct test
        // + direct 2-tick test of ConverterElectricalSubsystemModule ground fault & WorkFleetEmergency clue.
        var (bundle, w2, _) = CreateHarness(worldMutator: w =>
        {
            var t0 = w.TurbineFleet.Turbines[0];
            var racks = w.PlantBessGrid.SafeSubstationTelemetry.SafeRacks
                .Select((rk, i) => rk with { CellHealthPct = i < 2 ? 40.0 : 95.0 })
                .ToList();
            return w with
            {
                TurbineFleet = w.TurbineFleet with
                {
                    Turbines = new[] { t0 with { GroundFaultAlarm = false } }.Concat(w.TurbineFleet.Turbines.Skip(1)).ToList()
                },
                PlantBessGrid = w.PlantBessGrid with
                {
                    BessSubstationTelemetry = w.PlantBessGrid.SafeSubstationTelemetry with { BessRacks = racks }
                }
            };
        });

        var turEngine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);
        var gfTrigger = TestEventFactory.Create(
            "gf-1", 1, EngineId.CHAOS_ENGINE, tid, "INTERNAL_GROUND_FAULT_TRIGGER",
            AlarmSeverity.CRITICAL, EventVisibility.INTERNAL_BUS_ONLY, null, "Ground fault");
        var gfRepair = TestEventFactory.Create(
            "gf-rep", 2, EngineId.WORK_FLEET_EMERGENCY, tid, "WORK_ORDER_COMPLETED",
            AlarmSeverity.INFO, EventVisibility.INTERNAL_BUS_ONLY, null, "Converter repaired",
            new Dictionary<string, string>
            {
                ["templateId"] = "pw-converter-electrical-repair",
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.CONVERTER_ELECTRICAL),
                ["workType"] = nameof(WorkOrderType.CORRECTIVE)
            });

        // Tick 1 trips turbine; Tick 2 repairs turbine even if stale Tick-1 event were passed in (defense-in-depth).
        var rt1 = await turEngine.ExecuteTickAsync(
            new EngineTickInput(1, 1, w2, Array.Empty<CommandEnvelope>(), [gfTrigger], new WindPark.Core.Rng.DeterministicRng(53017UL, "tur", 1)),
            CancellationToken.None);
        var wt1 = rt1.StatePatch!(w2);
        Assert.True(wt1.TurbineFleet.Turbines[0].GroundFaultAlarm);

        var rt2 = await turEngine.ExecuteTickAsync(
            new EngineTickInput(2, 1, wt1, Array.Empty<CommandEnvelope>(), [gfTrigger, gfRepair], new WindPark.Core.Rng.DeterministicRng(53017UL, "tur", 2)),
            CancellationToken.None);
        var wt2 = rt2.StatePatch!(wt1);
        Assert.False(wt2.TurbineFleet.Turbines[0].GroundFaultAlarm);
        Assert.DoesNotContain(rt2.EmittedEvents, e => e.AlarmCode == "ELEC-402");

        // Verify INTERNAL_QUALITATIVE_CLUE emits INSP-105 strictly once across the full orchestrator (WorkFleet only, not Turbine).
        var clueEv = TestEventFactory.Create(
            "clue-1", 1, EngineId.CHAOS_ENGINE, tid, "INTERNAL_QUALITATIVE_CLUE",
            AlarmSeverity.INFO, EventVisibility.INTERNAL_BUS_ONLY, null, "Clue",
            new Dictionary<string, string> { ["clueText"] = "Faint moisture trace on bulkhead." });
        var rc = await turEngine.ExecuteTickAsync(
            new EngineTickInput(1, 1, w2, Array.Empty<CommandEnvelope>(), [clueEv], new WindPark.Core.Rng.DeterministicRng(53017UL, "tur", 1)),
            CancellationToken.None);
        Assert.DoesNotContain(rc.EmittedEvents, e => e.AlarmCode == "INSP-105");
        var wfEngine = new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels);
        var rwf = await wfEngine.ExecuteTickAsync(
            new EngineTickInput(1, 1, w2, Array.Empty<CommandEnvelope>(), [clueEv], new WindPark.Core.Rng.DeterministicRng(53017UL, "wf", 1)),
            CancellationToken.None);
        Assert.Single(rwf.EmittedEvents, e => e.AlarmCode == "INSP-105");

        // Verify BESS_RACK_CELLS_REFRESHED targeting BES-001 refreshes strictly 1 rack (not 2) across a 2-tick orchestrator step
        // by passing a custom emitter engine into SimulationOrchestrator.
        var emitter = new SingleShotTestEmitterEngine(
            EngineId.WORK_FLEET_EMERGENCY,
            triggerTick: 1,
            eventToEmit: TestEventFactory.Create(
                "refresh-1", 1, EngineId.WORK_FLEET_EMERGENCY, "BES-001", "BESS_RACK_CELLS_REFRESHED",
                AlarmSeverity.INFO, EventVisibility.INTERNAL_BUS_ONLY, null, "Rack cell refresh"));
        await using var orchRefresh = new SimulationOrchestrator(
            53018UL,
            1,
            w2,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
                emitter,
                new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile)
            ],
            enforceWallClockWatchdog: false);
        var refreshEvents = new List<EventEnvelope>();
        for (int i = 0; i < 3; i++)
        {
            var step = await orchRefresh.StepTickAsync();
            refreshEvents.AddRange(step.EmittedEvents);
        }
        Assert.Equal(1, refreshEvents.Count(e => e.Channel == EventChannel.NOTICE && e.EventType == "BESS_RACK_CELLS_RESTORED"));
        var finalRacks = orchRefresh.CurrentState.PlantBessGrid.SafeSubstationTelemetry.SafeRacks;
        Assert.Equal(1, finalRacks.Count(rk => rk.CellHealthPct >= 99.9));
    }

    [Fact]
    public async Task Security_AdminHqIntrusion_IsInterceptableByPoliceDispatchedThreeTicksLater()
    {
        var (_, world, engines) = CreateHarness(worldMutator: w => w with
        {
            WeatherSite = w.WeatherSite with
            {
                SiteSecurity = w.WeatherSite.SafeSiteSecurity with
                {
                    ActiveIncidents =
                    [
                        new ActiveSecurityIncident(
                            IncidentId: "sec-admin-breach-t0",
                            ZoneId: "ADM-001",
                            TargetEntityId: "ADM-001",
                            Stage: SecurityIncidentStage.TRESPASS,
                            StartedAtTick: 0,
                            ElapsedTicks: 6,
                            Unresolved: true)
                    ]
                }
            }
        });

        await using var orch = new SimulationOrchestrator(53019UL, 1, world, engines, enforceWallClockWatchdog: false);
        var events = new List<EventEnvelope>();
        for (int i = 0; i < 3; i++)
        {
            var r = await orch.StepTickAsync();
            events.AddRange(r.EmittedEvents);
        }

        orch.EnqueueCommand(MakeCmd(
            EngineId.WORK_FLEET_EMERGENCY,
            CommandType.CREATE_WORK_ORDER,
            "ADM-001",
            orch.CurrentState.Tick,
            payload: new Dictionary<string, string>
            {
                ["templateId"] = "es-police-squad",
                ["priority"] = nameof(DispatchPriority.EMERGENCY)
            }));

        for (int i = 0; i < 20; i++)
        {
            var r = await orch.StepTickAsync();
            events.AddRange(r.EmittedEvents);
        }

        Assert.Contains(events, e => e.EventType == "POLICE_INCIDENT_RESOLVED");
        Assert.DoesNotContain(events, e => e.EventType == "INTERNAL_SECURITY_TARGET_IMPACT");
        Assert.DoesNotContain(orch.CurrentState.WeatherSite.SafeSiteSecurity.ActiveIncidents, i => i.Unresolved);
    }

    [Fact]
    public async Task TurbineCatastrophicFire_DropsNacelleControllersToCommsLoss_FreezesMechanicalTelemetry_KeepsPlcConvOnline_AndRestoresOnRepair()
    {
        var (bundle, world, _) = CreateHarness();
        var t0 = world.TurbineFleet.Turbines[0];
        string tid = t0.TurbineId;
        var ctrlIds = TurbineControllerIds.For(tid);

        double frozenRpm = 11.4;
        double frozenPitch = 14.2;
        double frozenYaw = 195.0;

        var burningWorld = world with
        {
            TurbineFleet = world.TurbineFleet with
            {
                Turbines = world.TurbineFleet.Turbines
                    .Select((t, idx) => idx == 0
                        ? t with
                        {
                            BreakerClosed = false,
                            ActivePowerMw = 0.0,
                            CatastrophicFailure = true,
                            NacelleFireActive = true,
                            Telemetry = t.SafeTelemetry with
                            {
                                RotorRpm = frozenRpm,
                                PitchAngleDeg = frozenPitch,
                                YawAngleDeg = frozenYaw,
                                BrakeDiscTempC = 240.0,
                                SmokeDetected = true
                            }
                        }
                        : t)
                    .ToList()
            }
        };

        var turEngine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);
        var r1 = await turEngine.ExecuteTickAsync(
            new EngineTickInput(1, 1, burningWorld, Array.Empty<CommandEnvelope>(), Array.Empty<EventEnvelope>(), new WindPark.Core.Rng.DeterministicRng(53182UL, "tur", 1)),
            CancellationToken.None);
        var w1 = r1.StatePatch!(burningWorld);
        var u1 = w1.TurbineFleet.Turbines[0];

        // 1. Nacelle mechanical telemetry stays frozen (never snapped to 0.0 RPM / 88 deg).
        Assert.Equal(frozenRpm, u1.SafeTelemetry.RotorRpm);
        Assert.Equal(frozenPitch, u1.SafeTelemetry.PitchAngleDeg);
        Assert.Equal(frozenYaw, u1.SafeTelemetry.YawAngleDeg);
        Assert.False(u1.BreakerClosed);
        Assert.Equal(0.0, u1.ActivePowerMw);

        // 2. Nacelle Tier-3 controllers immediately drop to COMMS_LOSS while tower-base PLC-CONV stays ONLINE.
        Assert.True(u1.PlcHeartbeatOk);
        var sup = r1.ChildSupervisionRecords!;
        Assert.Equal(SupervisionHealthState.ONLINE, sup.Single(r => r.ModuleId == ctrlIds.PlcConv).HealthState);
        foreach (string nacelleId in new[] { ctrlIds.IoDrvt, ctrlIds.PlcPtch, ctrlIds.IoGenr, ctrlIds.IoBrak, ctrlIds.IoNenv, ctrlIds.RtuCms, ctrlIds.PlcYawn })
        {
            Assert.Equal(SupervisionHealthState.COMMS_LOSS, sup.Single(r => r.ModuleId == nacelleId).HealthState);
        }

        // 3. Fire suppression quenches NacelleFireActive; corrective drivetrain overhaul clears CatastrophicFailure & restores nacelle controllers.
        var fireClearedEv = TestEventFactory.Create(
            "fire-out", 2, EngineId.WORK_FLEET_EMERGENCY, tid, "EMERGENCY_RESCUE_COMPLETED",
            AlarmSeverity.INFO, EventVisibility.INTERNAL_BUS_ONLY, null, "Fire extinguished",
            new Dictionary<string, string> { ["emergencyAgency"] = nameof(EmergencyAgencyType.FIRE) });
        var r2 = await turEngine.ExecuteTickAsync(
            new EngineTickInput(2, 1, w1, Array.Empty<CommandEnvelope>(), [fireClearedEv], new WindPark.Core.Rng.DeterministicRng(53182UL, "tur", 2)),
            CancellationToken.None);
        var w2 = r2.StatePatch!(w1);
        Assert.False(w2.TurbineFleet.Turbines[0].NacelleFireActive);
        Assert.True(w2.TurbineFleet.Turbines[0].CatastrophicFailure);

        var overhaulEv = TestEventFactory.Create(
            "overhaul-done", 3, EngineId.WORK_FLEET_EMERGENCY, tid, "WORK_ORDER_COMPLETED",
            AlarmSeverity.INFO, EventVisibility.INTERNAL_BUS_ONLY, null, "Drivetrain overhaul complete",
            new Dictionary<string, string>
            {
                ["templateId"] = "ec-gearbox-swap",
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.DRIVETRAIN_GEARBOX),
                ["workType"] = nameof(WorkOrderType.MAJOR_COMPONENT_SWAP)
            });
        var r3 = await turEngine.ExecuteTickAsync(
            new EngineTickInput(3, 1, w2, Array.Empty<CommandEnvelope>(), [overhaulEv], new WindPark.Core.Rng.DeterministicRng(53182UL, "tur", 3)),
            CancellationToken.None);
        var w3 = r3.StatePatch!(w2);
        var u3 = w3.TurbineFleet.Turbines[0];
        Assert.False(u3.CatastrophicFailure);
        Assert.False(u3.NacelleFireActive);
        Assert.All(u3.SafeControllerStates, c =>
        {
            Assert.False(c.HardwareFaultActive);
            Assert.False(c.CatastropheFaultActive);
        });

        // 4. Unrelated later HARDWARE_FAULT on a previously catastrophe-recovered controller MUST NOT auto-clear!
        var dbgHwFault = new CommandEnvelope(
            "dbg-hw-after-cat",
            4,
            CommandIssuer.DEBUG_TOOLS,
            EngineId.TURBINE_SUBSYSTEMS,
            tid,
            CommandType.DEBUG_SET_CONTROLLER_STATE,
            new Dictionary<string, string>
            {
                [CommandPayloadKeys.ControllerModuleId] = ctrlIds.IoDrvt,
                [CommandPayloadKeys.Action] = "HARDWARE_FAULT"
            });
        var r4 = await turEngine.ExecuteTickAsync(
            new EngineTickInput(4, 1, w3, [dbgHwFault], Array.Empty<EventEnvelope>(), new WindPark.Core.Rng.DeterministicRng(53182UL, "tur", 4)),
            CancellationToken.None);
        var w4 = r4.StatePatch!(w3);
        var r5 = await turEngine.ExecuteTickAsync(
            new EngineTickInput(5, 1, w4, Array.Empty<CommandEnvelope>(), Array.Empty<EventEnvelope>(), new WindPark.Core.Rng.DeterministicRng(53182UL, "tur", 5)),
            CancellationToken.None);
        var w5 = r5.StatePatch!(w4);
        var drvtAfter = w5.TurbineFleet.Turbines[0].SafeControllerStates.Single(c => c.ControllerModuleId == ctrlIds.IoDrvt);
        Assert.True(drvtAfter.HardwareFaultActive);
        Assert.False(drvtAfter.CatastropheFaultActive);

        // 5. Evicted CAT-COMMS ring buffer still restores cleanly when CatastropheFaultActive is true,
        //    and legacy saves with CatastropheFaultActive == false still restore if latest fault/recovery entry is CAT-COMMS.
        var evictedLog = Enumerable.Range(1, 20)
            .Select(n => new OtControllerEventRecord(n, "POLL-OK", "RTU_POLL", $"Frame batch {n}"))
            .ToList();
        var evictedState = new OtControllerRuntimeState(
            ctrlIds.IoGenr,
            HardwareFaultActive: true,
            EventLog: evictedLog,
            CatastropheFaultActive: true);
        var legacyState = new OtControllerRuntimeState(
            ctrlIds.IoBrak,
            HardwareFaultActive: true,
            EventLog: [new OtControllerEventRecord(10, TurbineSubsystemsEngine.CatastrophicCommsEventCode, "CATASTROPHE", "Legacy catastrophe fault.")],
            CatastropheFaultActive: false);
        var edgeUnit = u3 with { ControllerStates = [evictedState, legacyState] };
        var restoredEdge = TurbineSubsystemsEngine.RestoreCatastropheFaultedNacelleControllers(edgeUnit, 99);
        Assert.All(restoredEdge.SafeControllerStates, c =>
        {
            Assert.False(c.HardwareFaultActive);
            Assert.False(c.CatastropheFaultActive);
            Assert.Equal("CAT-RESTORE", c.SafeEventLog[^1].Code);
        });
    }

    private sealed class SingleShotTestEmitterEngine(EngineId owner, long triggerTick, EventEnvelope eventToEmit) : ISimulationEngine
    {
        public string ModuleId => "test-single-shot-emitter";
        public EngineId EngineId => owner;
        public CriticalityTier CriticalityTier => CriticalityTier.TIER_1_ENGINE_SUPERVISED;
        public int SimulatedLatencyTicks => 0;
        public TimeSpan WatchdogTimeout => TimeSpan.FromSeconds(2);

        public Task<EngineTickOutput> ExecuteTickAsync(EngineTickInput input, CancellationToken cancellationToken)
        {
            IReadOnlyList<EventEnvelope> outEvents = input.Tick == triggerTick
                ? [eventToEmit with { Tick = input.Tick }]
                : Array.Empty<EventEnvelope>();
            return Task.FromResult(new EngineTickOutput(ModuleId, owner, input.Tick, input.Tick, null, outEvents));
        }
    }
}
