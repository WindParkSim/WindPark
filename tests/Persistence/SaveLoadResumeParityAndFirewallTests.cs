using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Runtime;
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

namespace WindPark.Tests.Persistence;

/// <summary>
/// BL-119 Wave 1 (Suite 3 — Guards BL-135 Phases 2 &amp; 3):
/// Frozen 0.4.0 save fixtures across active crises, fresh-orchestrator save/load resume parity,
/// legacy minimal-JSON migration resilience, and sentinel-value JSON Visibility Firewall tests.
/// </summary>
public sealed class SaveLoadResumeParityAndFirewallTests
{
    private static SimulationOrchestrator CreateFiveEngineOrchestrator(
        LoadedMapBundle bundle,
        SimulationWorldState world,
        ulong seed = 119301UL,
        bool enableDynamicRainFronts = false)
    {
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: enableDynamicRainFronts),
            new ChaosEngine(events: bundle.Events.Values, wrenches: [], map: bundle.Map),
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

    [Theory]
    [InlineData("NOMINAL_STEADY_STATE")]
    [InlineData("ACTIVE_LOTO_AND_WORK_ORDER")]
    [InlineData("ACTIVE_PLANT_EMERGENCY")]
    [InlineData("BLACKOUT_DIESEL_BLACK_START")]
    [InlineData("ACTIVE_YAW_UNTWIST_AND_CHAOS")]
    public async Task MidCrisisSaveAndFreshOrchestratorReload_PreservesCriticalState_AndResumesCleanlyFor25Ticks(string scenario)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.5);

        // Seed scenario-specific state prior to stepping into the active crisis
        if (scenario == "ACTIVE_YAW_UNTWIST_AND_CHAOS")
        {
            var t0 = world.TurbineFleet.Turbines[0] with
            {
                ParkedByOperator = true,
                BreakerClosed = false,
                OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
                ActivePowerMw = 0.0,
                Telemetry = world.TurbineFleet.Turbines[0].SafeTelemetry with
                {
                    CableTwistTurns = 2.65,
                    RotorRpm = 0.0,
                    PitchAngleDeg = 88.0,
                    HoldingBrakeEngaged = true
                }
            };
            world = world with
            {
                TurbineFleet = world.TurbineFleet with
                {
                    Turbines = world.TurbineFleet.Turbines.Select((t, i) => i == 0 ? t0 : t).ToList()
                },
                ChaosInternal = world.ChaosInternal with
                {
                    ActiveHiddenRootCauseIds = ["rain-nacelle-seal-ground-fault"],
                    ActiveHiddenRootCauses =
                    [
                        new ActiveHiddenRootCause(
                            InstanceId: "rc-rain-1",
                            RuleId: "rain-nacelle-seal-ground-fault",
                            TargetEntityId: t0.TurbineId,
                            RequiredWorkOrderSubsystem: nameof(WorkOrderSubsystem.NACELLE_HOUSING_SEAL),
                            SurfaceAlarmCode: "ELEC-402",
                            SurfaceAlarmText: "Converter ground fault detected",
                            ClearedByControllerReboot: false,
                            IngressProgress: 0.45)
                    ]
                }
            };
        }

        string tempRoot = Path.Combine(Path.GetTempPath(), $"windpark-bl119-save-{Guid.NewGuid():N}");
        try
        {
            var repo = new SaveSlotRepository(tempRoot);
            string savedJson;
            SimulationWorldState preSaveState;

            await using (var orch = CreateFiveEngineOrchestrator(bundle, world, seed: 119301UL))
            await using (var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId, saveRepository: repo, activeSaveSlotId: "slot-1", autosaveIntervalTicks: 0))
            {
                string tid = orch.CurrentState.TurbineFleet.Turbines[0].TurbineId;

                switch (scenario)
                {
                    case "ACTIVE_LOTO_AND_WORK_ORDER":
                        session.SubmitCommand(new CommandEnvelope("park", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid, CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, new Dictionary<string, string>()));
                        for (int i = 0; i < 12; i++) await session.StepOnceAsync();
                        session.SubmitCommand(new CommandEnvelope("loto", session.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid, CommandType.ENGAGE_TURBINE_LOTO, new Dictionary<string, string>()));
                        session.SubmitCommand(new CommandEnvelope("wo", session.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, tid, CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
                        {
                            ["targetSubsystem"] = nameof(WorkOrderSubsystem.DRIVETRAIN_GEARBOX),
                            ["workType"] = nameof(WorkOrderType.CORRECTIVE),
                            ["schedulingMode"] = nameof(WorkSchedulingMode.EMERGENCY_EXPEDITED)
                        }));
                        for (int i = 0; i < 3; i++) await session.StepOnceAsync();
                        break;

                    case "ACTIVE_PLANT_EMERGENCY":
                        session.SubmitCommand(new CommandEnvelope("pemerg", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001", CommandType.PLANT_EMERGENCY_STOP, new Dictionary<string, string>()));
                        for (int i = 0; i < 4; i++) await session.StepOnceAsync();
                        break;

                    case "BLACKOUT_DIESEL_BLACK_START":
                        session.SubmitCommand(new CommandEnvelope("blk", 0, CommandIssuer.DEBUG_TOOLS, EngineId.PLANT_BESS_GRID, "SUB-001", CommandType.DEBUG_GRID_ECONOMY_OVERRIDE, new Dictionary<string, string> { ["action"] = "FORCE_GRID_BLACKOUT" }));
                        session.SubmitCommand(new CommandEnvelope("dsl", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001", CommandType.SET_AUX_BLACK_START_SOURCE, new Dictionary<string, string> { ["source"] = nameof(AuxBusSource.BACKUP_DIESEL_GENERATOR) }));
                        for (int i = 0; i < 4; i++) await session.StepOnceAsync();
                        break;

                    case "ACTIVE_YAW_UNTWIST_AND_CHAOS":
                        session.SubmitCommand(new CommandEnvelope("untwist", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid, CommandType.COMMAND_YAW_UNTWIST, new Dictionary<string, string>()));
                        for (int i = 0; i < 3; i++) await session.StepOnceAsync();
                        break;

                    default:
                        for (int i = 0; i < 5; i++) await session.StepOnceAsync();
                        break;
                }

                preSaveState = orch.CurrentState;
                Assert.True(session.SaveNow("slot-1"));
                savedJson = await File.ReadAllTextAsync(repo.GetSlotFilePath("slot-1"));
            }

            // Reload from raw JSON -> Deserialize -> Migrate -> Brand-new Orchestrator + 5 fresh engines
            var deserialized = SaveGameSerializer.Deserialize(savedJson);
            Assert.NotNull(deserialized);
            var migrated = SaveGameMigrator.MigrateToCurrent(deserialized!);

            Assert.Equal(preSaveState.Tick, migrated.CurrentTick);
            Assert.Equal(preSaveState.Tick, migrated.State.Tick);
            Assert.Equal(preSaveState.PlantBessGrid.CashBalanceUsd, migrated.State.PlantBessGrid.CashBalanceUsd, 4);
            Assert.Equal(preSaveState.PlantBessGrid.PlantEmergencyActive, migrated.State.PlantBessGrid.PlantEmergencyActive);
            Assert.Equal(preSaveState.PlantBessGrid.UtilityBlackoutActive, migrated.State.PlantBessGrid.UtilityBlackoutActive);
            Assert.Equal(preSaveState.TurbineFleet.Turbines[0].LotoLocked, migrated.State.TurbineFleet.Turbines[0].LotoLocked);
            Assert.Equal(preSaveState.TurbineFleet.Turbines[0].TransitionPhase, migrated.State.TurbineFleet.Turbines[0].TransitionPhase);
            Assert.Equal(preSaveState.TurbineFleet.Turbines[0].YawUntwistAfterSpinDown, migrated.State.TurbineFleet.Turbines[0].YawUntwistAfterSpinDown);
            Assert.Equal(preSaveState.TurbineFleet.Turbines[0].ActiveYawUntwistTicksRemaining, migrated.State.TurbineFleet.Turbines[0].ActiveYawUntwistTicksRemaining);
            Assert.Equal(preSaveState.WorkEmergency.ActiveWorkOrderCount, migrated.State.WorkEmergency.ActiveWorkOrderCount);
            Assert.Equal(preSaveState.ChaosInternal.ActiveHiddenRootCauseIds, migrated.State.ChaosInternal.ActiveHiddenRootCauseIds);

            await using var resumedOrch = CreateFiveEngineOrchestrator(bundle, migrated.State, seed: migrated.MasterSeed);
            await using var resumedSession = new SimulationSessionHost(bundle.Map.DisplayName, resumedOrch, migrated.MapId);

            int resumeSteps = scenario == "ACTIVE_YAW_UNTWIST_AND_CHAOS" ? 55 : 25;
            for (int i = 0; i < resumeSteps; i++)
            {
                var snap = await resumedSession.StepOnceAsync();
                Assert.True(double.IsFinite(snap.PlantBessGrid.CashBalanceUsd), $"[{scenario}] Non-finite CashBalanceUsd after reload.");
                Assert.True(double.IsFinite(snap.PlantBessGrid.PoiExportMw), $"[{scenario}] Non-finite PoiExportMw after reload.");
                Assert.InRange(snap.PlantBessGrid.BessSocPct, 0.0, 100.0);
                Assert.DoesNotContain(snap.ActiveAlerts, static a => a.SourceEngine == EngineId.CHAOS_ENGINE);
                Assert.DoesNotContain(snap.SystemHealth, static h => h.OwnerEngine == EngineId.CHAOS_ENGINE);
            }

            // In yaw-untwist scenario, resumed unit must finish physical unwind to 0.00 and wind re-alignment (within [-0.50, +0.50])
            if (scenario == "ACTIVE_YAW_UNTWIST_AND_CHAOS")
            {
                var uFinal = resumedOrch.CurrentState.TurbineFleet.Turbines[0];
                Assert.False(uFinal.IsYawUntwistSequenceActive);
                Assert.False(uFinal.YawUntwistRealigning);
                Assert.Equal(0, uFinal.TransitionTicksRemaining);
                Assert.True(Math.Abs(uFinal.SafeTelemetry.CableTwistTurns) <= 0.50, $"Expected unwound + re-aligned twist within [-0.50, +0.50], got {uFinal.SafeTelemetry.CableTwistTurns}.");
                Assert.Equal(TurbineTransitionPhase.NONE, uFinal.TransitionPhase);
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task LegacyMinimal040SavePayload_MigratesCleanly_AndBootsIntoLiveOrchestrator()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.0);

        // Simulate an older 0.4.0 save missing newer optional fields & carrying legacy stuck posture/zero diesel lifespan
        var legacyWorld = world with
        {
            Tick = 120,
            WeatherSite = world.WeatherSite with { DayNumber = 2, SeasonStartDayOfYear = 0 },
            PlantBessGrid = world.PlantBessGrid with
            {
                PlantPosture = PlantPosture.CURTAILMENT_GRID_HOLD,
                TargetPlantPosture = PlantPosture.CURTAILMENT_GRID_HOLD,
                PlantEmergencyActive = false,
                InstalledPlantUpgrades = null,
                DieselTotalRuntimeHours = 0.0,
                DieselStarterBatteryVoltageV = 0.0
            },
            WorkEmergency = world.WorkEmergency with
            {
                ActivePlantUpgrades = null
            },
            ChaosInternal = world.ChaosInternal with
            {
                DayOneTriggerFired = false
            },
            DomainInternal = world.SafeDomainInternal with
            {
                PlantBessGrid = world.SafeDomainInternal.SafePlantBessGrid with { DieselLifespanPct = 0.0 }
            }
        };

        var legacyDoc = new SaveGameDocument(
            SchemaVersion: "0.4.0",
            SaveId: "legacy-slot",
            MapId: bundle.Map.MapId,
            SavedAtIso: "2026-01-15T12:00:00Z",
            MasterSeed: 119302UL,
            CurrentTick: 120,
            State: legacyWorld,
            HistorianSummary: new SaveHistorianSummary(60, 0),
            MapTitle: bundle.Map.DisplayName,
            SimulatedMinutesPerTick: 1,
            SessionBuffers: null);

        string json = SaveGameSerializer.Serialize(legacyDoc);
        var loaded = SaveGameSerializer.Deserialize(json);
        Assert.NotNull(loaded);
        var migrated = SaveGameMigrator.MigrateToCurrent(loaded!);

        Assert.Equal(PlantPosture.NORMAL_AUTO_DISPATCH, migrated.State.PlantBessGrid.PlantPosture);
        Assert.Null(migrated.State.PlantBessGrid.TargetPlantPosture);
        Assert.InRange(migrated.State.WeatherSite.SeasonStartDayOfYear, 1, 365);
        Assert.True(migrated.State.ChaosInternal.DayOneTriggerFired, "Day > 1 migrated saves must not re-fire Day-1 challenge.");
        Assert.NotNull(migrated.State.PlantBessGrid.InstalledPlantUpgrades);
        Assert.NotNull(migrated.State.WorkEmergency.ActivePlantUpgrades);
        Assert.Equal(SaveGameMigrator.CurrentSchemaVersion, migrated.SchemaVersion);
        Assert.True(migrated.State.SafeDomainInternal.SafePlantBessGrid.DieselLifespanPct > 0.0);
        Assert.True(migrated.State.PlantBessGrid.DieselStarterBatteryVoltageV >= 20.0);

        await using var orch = CreateFiveEngineOrchestrator(bundle, migrated.State, seed: migrated.MasterSeed);
        for (int i = 0; i < 10; i++)
        {
            var r = await orch.StepTickAsync();
            Assert.True(double.IsFinite(r.WorldState.PlantBessGrid.CashBalanceUsd));
        }
    }

    [Fact]
    public void SentinelVisibilityFirewall_StripsAllInternalFieldsAndChaosTokens_WithoutMutatingLiveWorld()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.0);

        var t0 = baseWorld.TurbineFleet.Turbines[0] with
        {
            BladeHeaterHoursSinceService = 77.777,
            HvacHoursSinceLastService = 88.888
        };

        var worldWithSentinels = baseWorld with
        {
            TurbineFleet = baseWorld.TurbineFleet with
            {
                Turbines = baseWorld.TurbineFleet.Turbines.Select((t, i) => i == 0 ? t0 : t).ToList()
            },
            ChaosInternal = baseWorld.ChaosInternal with
            {
                CurrentStressScore = 999.123,
                ActiveHiddenRootCauseIds = ["SENTINEL_TRUE_ROOT_CAUSE"],
                ActiveHiddenRootCauses =
                [
                    new ActiveHiddenRootCause(
                        "rc-sentinel",
                        "SENTINEL_TRUE_ROOT_CAUSE",
                        t0.TurbineId,
                        nameof(WorkOrderSubsystem.NACELLE_HOUSING_SEAL),
                        "ELEC-402",
                        "SENTINEL_SURFACE_TEXT",
                        false)
                ]
            },
            DomainInternal = new DomainInternalState(
                SchemaVersion: "0.5.0",
                Tick: 1,
                VisibilityClassification: "INTERNAL_ONLY",
                Weather: new WeatherInternalState(
                    InternalWeatherQueue:
                    [
                        new ScheduledWeatherQueueEntry(
                            EntryId: "SENTINEL_DOMAIN_WX_QUEUE",
                            HazardKind: NwsWeatherHazardKind.TORNADO,
                            SourceEventOrWrenchId: "SENTINEL_DOMAIN_SECRET_FRONT",
                            IsMajorStorm: true,
                            StartTick: 600,
                            EndTick: 660,
                            PeakWindMps: 30.0,
                            PeakGustMps: 38.0,
                            PeakPrecipMmph: 22.0,
                            TempDeltaC: -8.0,
                            HumidityPct: 95.0,
                            CloudCoverPct: 100.0)
                    ],
                    SynopticWindOffsetMps: 1.234567),
                PlantBessGrid: new PlantBessGridInternalState(
                    DieselHealthPct: 33.333,
                    DieselLifespanPct: 22.222,
                    DemandNoiseOffsetRatio: 0.03987),
                Turbines: new Dictionary<string, TurbineInternalState>(StringComparer.OrdinalIgnoreCase)
                {
                    [t0.TurbineId] = new TurbineInternalState(
                        BearingMicroPittingStage: 0.666,
                        YawBackupBatteryHealthPct: 44.444,
                        SubsurfaceDelaminationLatent: true,
                        PitchSealSeepageRate: 0.1919,
                        LpsReceptorIntegrityPct: 51.515)
                })
        };

        var chaosEvent = TestEventFactory.Create(
            "ev-chaos-sentinel", 1, EngineId.CHAOS_ENGINE, t0.TurbineId, "INTERNAL_CHAOS",
            AlarmSeverity.CRITICAL, EventVisibility.PLAYER_SCADA, "CHAOS-999", "SENTINEL_CHAOS_ALARM_TEXT");
        var chaosSupervision = new SubsystemSupervisionRecord(
            "engine-chaos-sentinel", EngineId.CHAOS_ENGINE, CriticalityTier.TIER_1_ENGINE_SUPERVISED,
            SupervisionHealthState.DEGRADED, 0, 1, 1, "SENTINEL_TRUE_ROOT_CAUSE");

        var snapshot = ScadaSnapshotProjector.Project(worldWithSentinels, [chaosEvent], [chaosSupervision]);
        string snapJson = JsonSerializer.Serialize(snapshot);

        // Zero sentinel leakage into player-facing SCADA JSON
        Assert.DoesNotContain("SENTINEL_INTERNAL_WX_QUEUE", snapJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SENTINEL_SECRET_FRONT", snapJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SENTINEL_DOMAIN_WX_QUEUE", snapJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SENTINEL_DOMAIN_SECRET_FRONT", snapJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SENTINEL_TRUE_ROOT_CAUSE", snapJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SENTINEL_CHAOS_ALARM_TEXT", snapJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("domainInternal", snapJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("1.234567", snapJson, StringComparison.Ordinal);
        Assert.DoesNotContain("33.333", snapJson, StringComparison.Ordinal);
        Assert.DoesNotContain("22.222", snapJson, StringComparison.Ordinal);
        Assert.DoesNotContain("0.03987", snapJson, StringComparison.Ordinal);
        Assert.DoesNotContain("0.666", snapJson, StringComparison.Ordinal);
        Assert.DoesNotContain("44.444", snapJson, StringComparison.Ordinal);
        Assert.DoesNotContain("0.1919", snapJson, StringComparison.Ordinal);
        Assert.DoesNotContain("51.515", snapJson, StringComparison.Ordinal);
        Assert.DoesNotContain("999.123", snapJson, StringComparison.Ordinal);

        // Public CMMS runtime hour-meters remain intact for InspectionTrackerCatalog (fixing live 0 hr run bug),
        // while hidden wear/health fields are strictly omitted at compile time!
        var projT0 = snapshot.TurbineFleet.Turbines[0];
        Assert.Equal(77.777, projT0.BladeHeaterHoursSinceService, 3);
        Assert.Equal(88.888, projT0.HvacHoursSinceLastService, 3);
        Assert.Same(worldWithSentinels.WeatherSite, snapshot.WeatherSite);
        Assert.Same(worldWithSentinels.TurbineFleet, snapshot.TurbineFleet);

        // Live world state MUST remain untouched by projection
        Assert.Equal(77.777, worldWithSentinels.TurbineFleet.Turbines[0].BladeHeaterHoursSinceService);
        Assert.NotEmpty(worldWithSentinels.SafeDomainInternal.SafeWeather.SafeInternalWeatherQueue);
    }

    [Fact]
    public void ReflectionTypeGraphFirewall_ScadaSnapshotNeverReachablyReferencesChaosOrDomainInternalTypesOrHiddenProperties()
    {
        Type[] forbiddenTypes =
        [
            typeof(ChaosInternalState),
            typeof(DomainInternalState),
            typeof(WeatherInternalState),
            typeof(PlantBessGridInternalState),
            typeof(TurbineInternalState),
            typeof(ScheduledWeatherQueueEntry),
            typeof(ActiveHiddenRootCause),
            typeof(HiddenPropertyRecord),
            typeof(EventRuntimeTracker),
            typeof(WrenchHistoryRecord)
        ];

        string[] forbiddenPropertyNames =
        [
            "ChaosInternal",
            "DomainInternal",
            "SafeDomainInternal",
            "InternalWeatherQueue",
            "SafeInternalWeatherQueue",
            "DieselHealthPct",
            "DieselLifespanPct",
            "DemandNoiseOffsetRatio",
            "BearingMicroPittingStage",
            "YawBackupBatteryHealthPct",
            "SubsurfaceDelaminationLatent",
            "PitchSealSeepageRate",
            "LpsReceptorIntegrityPct"
        ];

        var forbiddenTypeSet = forbiddenTypes.ToHashSet();
        var forbiddenPropSet = forbiddenPropertyNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<Type>();
        var queue = new Queue<(Type Type, string Path)>();
        queue.Enqueue((typeof(ScadaSnapshot), nameof(ScadaSnapshot)));

        while (queue.Count > 0)
        {
            var (current, path) = queue.Dequeue();
            if (!visited.Add(current))
            {
                continue;
            }

            Assert.False(forbiddenTypeSet.Contains(current), $"Forbidden internal type '{current.Name}' is reachable from ScadaSnapshot at '{path}'.");

            if (current.IsArray && current.GetElementType() is { } elemType)
            {
                queue.Enqueue((elemType, $"{path}[]"));
            }

            if (current.IsGenericType)
            {
                foreach (var arg in current.GetGenericArguments())
                {
                    queue.Enqueue((arg, $"{path}<{arg.Name}>"));
                }
            }

            // Only traverse WindPark contract/domain/runtime types (skip BCL primitives like string/DateTime)
            if (current.Namespace is null || !current.Namespace.StartsWith("WindPark.", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var prop in current.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                Assert.False(
                    forbiddenPropSet.Contains(prop.Name),
                    $"Forbidden internal property '{prop.Name}' found on '{current.Name}' reachable from ScadaSnapshot at '{path}.{prop.Name}'.");
                queue.Enqueue((prop.PropertyType, $"{path}.{prop.Name}"));
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveReloadMidRun_PreservesExactZeroDriftSimulationDeterminismParity(bool enableDynamicRainFronts)
    {
        // Compares 20 continuous ticks vs. 10 ticks -> Save -> Reload into brand-new Orchestrator + fresh engines -> 10 ticks.
        // Guards against unpersisted mutable engine fields breaking save/load determinism (even with dynamic rain fronts enabled!).
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var initial = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.0);

        SimulationWorldState continuousFinal;
        await using (var refOrch = CreateFiveEngineOrchestrator(bundle, initial, seed: 119305UL, enableDynamicRainFronts: enableDynamicRainFronts))
        {
            for (int i = 0; i < 20; i++)
            {
                await refOrch.StepTickAsync();
            }
            continuousFinal = refOrch.CurrentState;
        }

        string savedJson;
        await using (var part1Orch = CreateFiveEngineOrchestrator(bundle, initial, seed: 119305UL, enableDynamicRainFronts: enableDynamicRainFronts))
        {
            for (int i = 0; i < 10; i++)
            {
                await part1Orch.StepTickAsync();
            }
            var doc = new SaveGameDocument(
                SaveGameMigrator.CurrentSchemaVersion,
                "parity-slot",
                bundle.Map.MapId,
                "2026-01-15T12:00:00Z",
                119305UL,
                part1Orch.CurrentState.Tick,
                part1Orch.CurrentState,
                new SaveHistorianSummary(60, 0),
                bundle.Map.DisplayName,
                1,
                SaveGameMigrator.CreateEmptySessionBuffers());
            savedJson = SaveGameSerializer.Serialize(doc);
        }

        var reloaded = SaveGameMigrator.MigrateToCurrent(SaveGameSerializer.Deserialize(savedJson)!);
        SimulationWorldState resumedFinal;
        await using (var part2Orch = CreateFiveEngineOrchestrator(bundle, reloaded.State, seed: reloaded.MasterSeed, enableDynamicRainFronts: enableDynamicRainFronts))
        {
            for (int i = 0; i < 10; i++)
            {
                await part2Orch.StepTickAsync();
            }
            resumedFinal = part2Orch.CurrentState;
        }

        Assert.Equal(continuousFinal.Tick, resumedFinal.Tick);
        Assert.Equal(continuousFinal.TurbineFleet.Turbines.Count, resumedFinal.TurbineFleet.Turbines.Count);

        // Exact zero-drift trajectory parity (BL-135 Phase 2): all 10 WeatherSiteEngine synoptic/gust/diurnal/front
        // fields and PlantBessGridEngine demand noise are persisted in DomainInternalState!
        Assert.Equal(continuousFinal.WeatherSite.FreeStreamWindSpeedMps, resumedFinal.WeatherSite.FreeStreamWindSpeedMps, 6);
        Assert.Equal(continuousFinal.WeatherSite.GustWindSpeedMps, resumedFinal.WeatherSite.GustWindSpeedMps, 6);
        Assert.Equal(continuousFinal.WeatherSite.WindDirectionDeg, resumedFinal.WeatherSite.WindDirectionDeg, 6);
        Assert.Equal(continuousFinal.PlantBessGrid.SpotPriceUsdPerMwh, resumedFinal.PlantBessGrid.SpotPriceUsdPerMwh, 6);
        Assert.Equal(continuousFinal.PlantBessGrid.PoiExportMw, resumedFinal.PlantBessGrid.PoiExportMw, 6);
        Assert.Equal(continuousFinal.PlantBessGrid.CashBalanceUsd, resumedFinal.PlantBessGrid.CashBalanceUsd, 6);
        for (int i = 0; i < continuousFinal.TurbineFleet.Turbines.Count; i++)
        {
            Assert.Equal(continuousFinal.TurbineFleet.Turbines[i].OperationalState, resumedFinal.TurbineFleet.Turbines[i].OperationalState);
            Assert.Equal(continuousFinal.TurbineFleet.Turbines[i].BreakerClosed, resumedFinal.TurbineFleet.Turbines[i].BreakerClosed);
            Assert.Equal(continuousFinal.TurbineFleet.Turbines[i].ActivePowerMw, resumedFinal.TurbineFleet.Turbines[i].ActivePowerMw, 6);
        }
    }

    [Fact]
    public void Raw040SaveWithoutDomainInternal_PreMigratesAllHiddenFieldsIntoDomainInternalState()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.0) with { Tick = 240 };
        string tid = world.TurbineFleet.Turbines[0].TurbineId;

        var docBase = new SaveGameDocument(
            SchemaVersion: "0.4.0",
            SaveId: "slot-040-migration",
            MapId: bundle.Map.MapId,
            SavedAtIso: "2026-02-01T00:00:00Z",
            MasterSeed: 135201UL,
            CurrentTick: 240,
            State: world,
            HistorianSummary: new SaveHistorianSummary(60, 0),
            MapTitle: bundle.Map.DisplayName);

        // Build an authentic on-disk 0.4.0 JSON payload: remove domainInternal and place the 8 legacy hidden properties
        // in their original 0.4.0 JSON locations (which no longer exist on the 0.5.0 public C# records!).
        var jsonObj = JsonNode.Parse(SaveGameSerializer.Serialize(docBase))!.AsObject();
        var stateObj = jsonObj["state"]!.AsObject();
        stateObj.Remove("domainInternal");

        stateObj["weatherSite"]!.AsObject()["internalWeatherQueue"] = new JsonArray
        {
            new JsonObject
            {
                ["entryId"] = "wx-front-040",
                ["hazardKind"] = nameof(NwsWeatherHazardKind.HIGH_WIND_GALE),
                ["sourceEventOrWrenchId"] = "ev-gale-1",
                ["isMajorStorm"] = true,
                ["startTick"] = 300,
                ["endTick"] = 420,
                ["peakWindMps"] = 23.5,
                ["peakGustMps"] = 29.0,
                ["peakPrecipMmph"] = 6.5,
                ["tempDeltaC"] = -5.0,
                ["humidityPct"] = 82.0,
                ["cloudCoverPct"] = 88.0
            }
        };

        var plantObj = stateObj["plantBessGrid"]!.AsObject();
        plantObj["dieselHealthPct"] = 73.25;
        plantObj["dieselLifespanPct"] = 61.5;
        plantObj["dieselTotalRuntimeHours"] = 148.0;

        var t0Obj = stateObj["turbineFleet"]!["turbines"]!.AsArray()[0]!.AsObject();
        t0Obj["bearingMicroPittingStage"] = 38.4;
        t0Obj["yawBackupBatteryHealthPct"] = 79.5;
        t0Obj["subsurfaceDelaminationLatent"] = true;
        t0Obj["pitchSealSeepageRate"] = 0.045;
        t0Obj["lpsReceptorIntegrityPct"] = 64.0;

        string raw040Json = jsonObj.ToJsonString();
        Assert.DoesNotContain("domainInternal", raw040Json, StringComparison.OrdinalIgnoreCase);

        var loaded = SaveGameSerializer.Deserialize(raw040Json);
        Assert.Equal(SaveGameMigrator.CurrentSchemaVersion, loaded.SchemaVersion);
        var dom = loaded.State.DomainInternal;
        Assert.NotNull(dom);
        Assert.Equal("INTERNAL_ONLY", dom!.VisibilityClassification);
        Assert.Equal(240, dom.Tick);

        // 1. Weather internal queue lifted
        var liftedQueue = dom.SafeWeather.SafeInternalWeatherQueue;
        Assert.Single(liftedQueue);
        Assert.Equal("wx-front-040", liftedQueue[0].EntryId);
        Assert.Equal(23.5, liftedQueue[0].PeakWindMps, 4);

        // 2. Plant diesel health & lifespan lifted
        Assert.Equal(73.25, dom.SafePlantBessGrid.DieselHealthPct, 4);
        Assert.Equal(61.5, dom.SafePlantBessGrid.DieselLifespanPct, 4);

        // 3. Per-turbine hidden fields lifted with case-insensitive lookup
        var tInt = dom.GetTurbine(tid.ToLowerInvariant());
        Assert.Equal(38.4, tInt.BearingMicroPittingStage, 4);
        Assert.Equal(79.5, tInt.YawBackupBatteryHealthPct, 4);
        Assert.True(tInt.SubsurfaceDelaminationLatent);
        Assert.Equal(0.045, tInt.PitchSealSeepageRate, 5);
        Assert.Equal(64.0, tInt.LpsReceptorIntegrityPct, 4);

        // 4. ScadaSnapshot JSON must NEVER expose domainInternal
        var snapshot = ScadaSnapshotProjector.Project(loaded.State, [], []);
        string snapJson = JsonSerializer.Serialize(snapshot);
        Assert.DoesNotContain("domainInternal", snapJson, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ChainedLegacy040And050Saves_MigrateAllPhase2AndPhase3Fields_To060Cleanly()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.5);

        var baseDoc = new SaveGameDocument(
            SchemaVersion: "0.4.0",
            SaveId: "chained-040-to-060",
            MapId: bundle.Map.MapId,
            SavedAtIso: "2026-01-01T00:00:00Z",
            MasterSeed: bundle.Map.DefaultSeed,
            CurrentTick: 180,
            State: world,
            HistorianSummary: new SaveHistorianSummary(120, 0),
            MapTitle: bundle.Map.DisplayName,
            SimulatedMinutesPerTick: 1);

        string json = SaveGameSerializer.Serialize(baseDoc);
        var root = System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
        root["schemaVersion"] = "0.4.0";
        var stateObj = root["state"]!.AsObject();

        // Strip domainInternal -> simulate raw 0.4.0 world
        stateObj.Remove("domainInternal");
        var plantObj = stateObj["plantBessGrid"]!.AsObject();
        plantObj["dieselHealthPct"] = 84.0;
        plantObj["dieselLifespanPct"] = 77.5;
        plantObj["systemAvgTempC"] = 99.0;
        plantObj.Remove("dieselFuelReservePct");
        var subTelObj = plantObj["bessSubstationTelemetry"]!.AsObject();
        subTelObj["dieselFuelReservePct"] = 68.5;

        var turbinesArr = stateObj["turbineFleet"]!["turbines"]!.AsArray();
        // TUR-001: legacy parked active yaw untwist + legacy booleans + 0.4.0 hidden wear
        var t0 = turbinesArr[0]!.AsObject();
        t0.Remove("lockoutReasons");
        t0["parkedByOperator"] = true;
        t0["pitchLockoutActive"] = false;
        t0["transitionPhase"] = "NONE";
        t0["transitionTicksRemaining"] = 0;
        t0["yawUntwistTicksRemaining"] = 11;
        t0["bearingMicroPittingStage"] = 41.2;

        // TUR-002: legacy spinning-down for yaw untwist
        var t1 = turbinesArr[1]!.AsObject();
        t1.Remove("lockoutReasons");
        t1["transitionPhase"] = "SPINNING_DOWN_PITCH";
        t1["transitionTicksRemaining"] = 3;
        t1["yawUntwistTicksRemaining"] = 15;

        // TUR-003: legacy Unit SYS ARM countdown
        var t2 = turbinesArr[2]!.AsObject();
        t2.Remove("lockoutReasons");
        t2["lotoLocked"] = true;
        t2["emergencyStopLockout"] = true;
        t2["transitionPhase"] = "EMERGENCY_SYS_ARMING";
        t2["transitionTicksRemaining"] = 0;
        t2["emergencySysArmTicksRemaining"] = 4;

        var migrated = SaveGameSerializer.Deserialize(root.ToJsonString());
        Assert.Equal(SaveGameMigrator.CurrentSchemaVersion, migrated.SchemaVersion);
        Assert.Equal(68.5, migrated.State.PlantBessGrid.DieselFuelReservePct);
        Assert.Equal(84.0, migrated.State.SafeDomainInternal.SafePlantBessGrid.DieselHealthPct);
        Assert.Equal(77.5, migrated.State.SafeDomainInternal.SafePlantBessGrid.DieselLifespanPct);

        var m0 = migrated.State.TurbineFleet.Turbines[0];
        Assert.Equal(TurbineTransitionPhase.YAW_UNTWISTING, m0.TransitionPhase);
        Assert.Equal(11, m0.TransitionTicksRemaining);
        Assert.True(m0.ParkedByOperator);
        Assert.Equal(41.2, migrated.State.SafeDomainInternal.GetTurbine(m0.TurbineId).BearingMicroPittingStage, 3);

        var m1 = migrated.State.TurbineFleet.Turbines[1];
        Assert.Equal(TurbineTransitionPhase.SPINNING_DOWN_PITCH, m1.TransitionPhase);
        Assert.Equal(3, m1.TransitionTicksRemaining);
        Assert.True(m1.YawUntwistAfterSpinDown);

        var m2 = migrated.State.TurbineFleet.Turbines[2];
        Assert.Equal(TurbineTransitionPhase.EMERGENCY_SYS_ARMING, m2.TransitionPhase);
        Assert.Equal(4, m2.TransitionTicksRemaining);
        Assert.True(m2.LotoLocked);
        Assert.True(m2.EmergencyStopLockout);
    }

    [Fact]
    public void SaveGameSerializer_WritesCompactParallelSensorHistory_AndReadsLegacyAndFutureBl094Keys()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle);

        var points = Enumerable.Range(0, 64)
            .Select(i => new SensorHistoryPoint(Tick: i * 15, DayNumber: 1, MinuteOfDay: (i * 15) % 1440, Value: 12.5f + i * 0.25f))
            .ToList();

        var buffers = SaveGameMigrator.CreateEmptySessionBuffers() with
        {
            SensorHistory = new Dictionary<string, List<SensorHistoryPoint>>(StringComparer.OrdinalIgnoreCase)
            {
                ["TUR-001-OIL-TEMP"] = points,
                ["MET-001-ANEM-90"] = points.Take(5).ToList()
            }
        };

        var doc = new SaveGameDocument(
            SchemaVersion: SaveGameMigrator.CurrentSchemaVersion,
            SaveId: "slot-1",
            MapId: bundle.Map.MapId,
            SavedAtIso: "2026-12-24T12:00:00Z",
            MasterSeed: 149042UL,
            CurrentTick: 960,
            State: world,
            HistorianSummary: new SaveHistorianSummary(120, 0),
            MapTitle: bundle.Map.DisplayName,
            SimulatedMinutesPerTick: 1,
            SessionBuffers: buffers);

        // 1. Streaming compact JSON output has no indentation and uses {"t","d","m","v"} parallel arrays.
        using var ms = new MemoryStream();
        SaveGameSerializer.SerializeToStream(ms, doc);
        Assert.Equal(ms.Length, SaveGameSerializer.MeasureSerializedUtf8Bytes(doc));
        ms.Position = 0;

        string compactJson = System.Text.Encoding.UTF8.GetString(ms.ToArray());
        Assert.DoesNotContain("\n  ", compactJson, StringComparison.Ordinal);

        var parsedRoot = JsonNode.Parse(compactJson)!.AsObject();
        var compactEntry = parsedRoot["sessionBuffers"]!["sensorHistory"]!["TUR-001-OIL-TEMP"]!.AsObject();
        Assert.Equal(64, compactEntry["t"]!.AsArray().Count);
        Assert.Equal(64, compactEntry["d"]!.AsArray().Count);
        Assert.Equal(64, compactEntry["m"]!.AsArray().Count);
        Assert.Equal(64, compactEntry["v"]!.AsArray().Count);

        // 2. Round-trip Deserialize(Stream) preserves all points accurately.
        ms.Position = 0;
        var roundTripped = SaveGameSerializer.Deserialize(ms);
        Assert.Equal(64, roundTripped.SessionBuffers!.SensorHistory["TUR-001-OIL-TEMP"].Count);
        Assert.Equal(points[0], roundTripped.SessionBuffers.SensorHistory["TUR-001-OIL-TEMP"][0]);
        Assert.Equal(points[63], roundTripped.SessionBuffers.SensorHistory["TUR-001-OIL-TEMP"][63]);
        Assert.Equal(5, roundTripped.SessionBuffers.SensorHistory["MET-001-ANEM-90"].Count);

        // 3. Inject an unknown future BL-094 metadata key ("i": 5) on compact entry + replace second entry with legacy object array.
        compactEntry["i"] = 5;
        var legacyArr = new JsonArray
        {
            new JsonObject { ["tick"] = 10, ["dayNumber"] = 2, ["minuteOfDay"] = 120, ["value"] = 8.25f },
            new JsonObject { ["tick"] = 25, ["dayNumber"] = 2, ["minuteOfDay"] = 135, ["value"] = 9.5f }
        };
        parsedRoot["sessionBuffers"]!["sensorHistory"]!["MET-001-ANEM-90"] = legacyArr;

        var mixedDoc = SaveGameSerializer.Deserialize(parsedRoot.ToJsonString());
        Assert.Equal(64, mixedDoc.SessionBuffers!.SensorHistory["TUR-001-OIL-TEMP"].Count);
        Assert.Equal(
            [new SensorHistoryPoint(10, 2, 120, 8.25f), new SensorHistoryPoint(25, 2, 135, 9.5f)],
            mixedDoc.SessionBuffers.SensorHistory["MET-001-ANEM-90"]);

        // 4. SaveSlotRepository atomic streaming SaveSlot / LoadSlot / ListAllSlots round-trip.
        string tempRoot = Path.Combine(Path.GetTempPath(), $"windpark-bl149-save-{Guid.NewGuid():N}");
        try
        {
            var repo = new SaveSlotRepository(tempRoot);
            repo.SaveSlot("slot-1", doc);
            var loaded = repo.LoadSlot("slot-1");
            Assert.NotNull(loaded);
            Assert.Equal(64, loaded!.SessionBuffers!.SensorHistory["TUR-001-OIL-TEMP"].Count);
            var slots = repo.ListAllSlots();
            Assert.Contains(slots, s => s.SlotId == "slot-1" && s.IsOccupied);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }
}
