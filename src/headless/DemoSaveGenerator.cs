using WindPark.Adapters.Demo;
using WindPark.Adapters.Session;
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

namespace WindPark.Headless;

public sealed record GeneratedDemoSaveSummary(
    string ScenarioId,
    string MapId,
    string OutputPath,
    long FinalTick,
    int TurbineCount,
    int ActiveAlarmCount,
    int WorkOrderCount,
    double PoiExportMw);

/// <summary>
/// Deterministic headless demo-save generator powering BL-053 promotional/tutorial capture
/// and sharing ScenarioBuildoutHelper with BL-057 max-scale world generation.
/// </summary>
public static class DemoSaveGenerator
{
    public static async Task<GeneratedDemoSaveSummary> GenerateOneAsync(
        DemoScenarioRecipe recipe,
        string dataDir,
        string outputDir,
        CancellationToken cancellationToken = default)
    {
        var bundle = MapPresetLoader.LoadMap(dataDir, recipe.MapId);
        var buildoutOptions = new ScenarioBuildoutOptions(
            Preset: recipe.BuildoutPreset,
            TargetTurbineCount: recipe.TargetTurbineCount,
            TargetSubstationTier: recipe.TargetSubstationTier,
            TargetBessRackCount: recipe.TargetBessRackCount,
            TargetPlantCrewCount: recipe.HireTargetCrewCount,
            CashOverrideUsd: recipe.CashOverrideUsd);

        var initialWorld = ScenarioBuildoutHelper.CreateScaledWorld(bundle, buildoutOptions);

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: true),
            new ChaosEngine(
                events: bundle.Events.Values,
                wrenches: bundle.Wrenches.Values,
                map: bundle.Map),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(
                economyProfile: bundle.Map.EconomyProfile,
                marketProfile: bundle.Map.SafeMarketProfile,
                mapMaxPads: bundle.Map.MaxPads,
                turbineModels: bundle.TurbineModels,
                siteAccessMode: Enum.TryParse<SiteAccessMode>(bundle.Map.SiteAccessMode, true, out var accMode) ? accMode : SiteAccessMode.ONSHORE)
        ];

        await using var orchestrator = new SimulationOrchestrator(
            masterSeed: recipe.Seed,
            simulatedMinutesPerTick: bundle.Map.SimulatedMinutesPerTick,
            initialState: initialWorld,
            engines: engines,
            enforceWallClockWatchdog: false);

        await using var session = new SimulationSessionHost(
            mapTitle: bundle.Map.DisplayName,
            orchestrator: orchestrator,
            mapId: bundle.Map.MapId,
            saveRepository: null,
            activeSaveSlotId: null,
            restoredBuffers: null,
            autosaveIntervalTicks: 0,
            debugUiEnabled: false,
            customPlantName: recipe.CustomPlantName);

        await ScenarioActionExecutor.ExecuteAsync(session, recipe, cancellationToken).ConfigureAwait(false);

        Directory.CreateDirectory(outputDir);
        string outPath = Path.Combine(outputDir, $"{recipe.ScenarioId}.save.json");
        var saveDoc = session.BuildSaveDocument($"demo-{recipe.ScenarioId}") with
        {
            // Keep SavedAtIso deterministic across regenerations for identical seed + recipe.
            SavedAtIso = "2026-01-01T00:00:00.0000000+00:00"
        };

        if (recipe.StageOverdueInspections || recipe.StageDiverseCrewRoster)
        {
            saveDoc = ApplyDemoShowcaseStaging(saveDoc, recipe, bundle.Map);
        }

        using (var fs = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 65536))
        {
            SaveGameSerializer.SerializeToStream(fs, saveDoc);
        }

        var snap = session.CurrentSnapshot;
        return new GeneratedDemoSaveSummary(
            ScenarioId: recipe.ScenarioId,
            MapId: bundle.Map.MapId,
            OutputPath: outPath,
            FinalTick: snap.Tick,
            TurbineCount: snap.TurbineFleet.Turbines.Count,
            ActiveAlarmCount: snap.SafeActiveAlerts.Count,
            WorkOrderCount: snap.WorkEmergency.WorkOrders?.Count ?? 0,
            PoiExportMw: snap.PlantKpis.TotalOutputMw);
    }

    private static SaveGameDocument ApplyDemoShowcaseStaging(
        SaveGameDocument saveDoc,
        DemoScenarioRecipe recipe,
        MapPreset map)
    {
        var state = saveDoc.State;
        var buffers = saveDoc.SessionBuffers;
        int currentDay = Math.Max(1, state.WeatherSite.DayNumber);

        if (recipe.StageOverdueInspections)
        {
            var turbines = state.TurbineFleet.Turbines.ToList();
            for (int i = 0; i < turbines.Count; i++)
            {
                var t = turbines[i];
                turbines[i] = i switch
                {
                    0 => t with
                    {
                        NextComplianceDueDay = currentDay - 9,
                        LastComplianceInspectionDay = currentDay - 39,
                        LastPitchExerciseDay = currentDay - 38
                    },
                    1 => t with
                    {
                        NextComplianceDueDay = currentDay - 6,
                        LastComplianceInspectionDay = currentDay - 36,
                        LastGearboxOilChangeDay = currentDay - 378
                    },
                    2 => t with
                    {
                        NextComplianceDueDay = currentDay - 4,
                        LastComplianceInspectionDay = currentDay - 34,
                        Telemetry = t.Telemetry is not null
                            ? t.Telemetry with { YawBrakeLastServicedDay = currentDay - 194 }
                            : null
                    },
                    3 => t with
                    {
                        NextComplianceDueDay = currentDay - 2,
                        LastComplianceInspectionDay = currentDay - 32,
                        LastPitchExerciseDay = currentDay - 34
                    },
                    4 => t with
                    {
                        NextComplianceDueDay = currentDay + 3,
                        LastComplianceInspectionDay = currentDay - 27,
                        LastGearboxOilChangeDay = currentDay - 369
                    },
                    5 => t with
                    {
                        NextComplianceDueDay = currentDay + 6,
                        LastComplianceInspectionDay = currentDay - 24
                    },
                    6 => t with
                    {
                        NextComplianceDueDay = currentDay + 10,
                        LastComplianceInspectionDay = currentDay - 20
                    },
                    _ => t
                };
            }

            state = state with { TurbineFleet = state.TurbineFleet with { Turbines = turbines } };
        }

        if (recipe.StageDiverseCrewRoster)
        {
            var roster = (state.WorkEmergency.CrewRoster ?? Array.Empty<CrewUnitState>()).ToList();
            var internalWork = state.SafeDomainInternal.SafeWorkEmergency;
            var burnoutMap = new Dictionary<string, CrewBurnoutInternalState>(
                internalWork.SafeCrewBurnout,
                StringComparer.OrdinalIgnoreCase);
            var xpMap = new Dictionary<string, CrewExperienceInternalState>(
                internalWork.SafeCrewExperience,
                StringComparer.OrdinalIgnoreCase);

            // (DisplayName, Tier, Readiness, StaminaPct, BurnoutPct, TargetStatus, CooldownTicks, TaskSummary, LoadPct, Xp, Jobs)
            (string Name, CrewExperienceTier Tier, CrewReadinessStage Stage, double Stamina, double Burnout,
                CrewOperationalStatus Status, int CooldownTicks, string Task, double LoadPct, double Xp, int Jobs)[] profiles =
            [
                ("Plant Field Crew Alpha", CrewExperienceTier.WIND_TECH_4, CrewReadinessStage.MASTERED, 94.0, 10.0,
                    CrewOperationalStatus.NOMINAL, 0, "Standby: Available for dispatch", 42.0, 240.0, 68),
                ("Plant Field Crew Bravo", CrewExperienceTier.WIND_TECH_3, CrewReadinessStage.NEAR_PROMOTION, 68.0, 32.0,
                    CrewOperationalStatus.NOMINAL, 0, "Standby: Available for dispatch", 64.0, 165.0, 44),
                ("Plant Field Crew Charlie", CrewExperienceTier.WIND_TECH_2, CrewReadinessStage.DEVELOPING, 22.0, 78.0,
                    CrewOperationalStatus.FATIGUED, 0, "Fatigued: Mandatory rest recommended", 83.0, 58.0, 21),
                ("Plant Field Crew Delta", CrewExperienceTier.WIND_TECH_2, CrewReadinessStage.NEAR_PROMOTION, 38.0, 61.0,
                    CrewOperationalStatus.CREW_REST, 960, "Mandatory 24h Crew Rest (5x recovery)", 74.0, 112.0, 35),
                ("Plant Field Crew Echo", CrewExperienceTier.WIND_TECH_1, CrewReadinessStage.DEVELOPING, 88.0, 6.0,
                    CrewOperationalStatus.NOMINAL, 0, "Standby: Available for dispatch", 28.0, 18.0, 6),
                ("Plant Field Crew Foxtrot", CrewExperienceTier.WIND_TECH_3, CrewReadinessStage.PROFICIENT, 15.0, 86.0,
                    CrewOperationalStatus.FATIGUED, 0, "Fatigued: High burnout strain", 91.0, 104.0, 39)
            ];

            var plantLoadByCrewId = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            int plantIdx = 0;
            for (int i = 0; i < roster.Count; i++)
            {
                var c = roster[i];
                if (c.ResourceType != DispatchResourceType.PLANT_WORKFORCE || c.IsRemoteMutualAid)
                {
                    continue;
                }

                if (plantIdx >= profiles.Length)
                {
                    break;
                }

                var p = profiles[plantIdx++];
                bool hasAssignedWo = !string.IsNullOrWhiteSpace(c.AssignedWorkOrderId);
                double payrollUsd = CrewExperiencePolicy.ComputeScaledHourlyPayrollUsd(
                    p.Tier,
                    map.EconomyProfile.CrewPayrollMultiplier);

                roster[i] = c with
                {
                    DisplayName = p.Name,
                    ExperienceTier = p.Tier,
                    ReadinessStage = p.Stage,
                    HourlyPayrollUsd = payrollUsd,
                    FatiguePct = p.Stamina,
                    Status = hasAssignedWo ? CrewOperationalStatus.WORKING : p.Status,
                    CooldownTicksRemaining = hasAssignedWo ? 0 : p.CooldownTicks,
                    CurrentTaskSummary = hasAssignedWo ? c.CurrentTaskSummary : p.Task
                };

                burnoutMap[c.CrewId] = new CrewBurnoutInternalState(
                    BurnoutPct: p.Burnout,
                    BurnoutWarningEmitted: p.Burnout >= 75.0,
                    LastResignationRollDay: currentDay);
                xpMap[c.CrewId] = new CrewExperienceInternalState(
                    ExperienceXp: p.Xp,
                    CompletedQualifiedJobs: p.Jobs);
                plantLoadByCrewId[c.CrewId] = p.LoadPct;
            }

            state = state with
            {
                WorkEmergency = state.WorkEmergency with { CrewRoster = roster },
                DomainInternal = state.SafeDomainInternal with
                {
                    WorkEmergency = new WorkEmergencyInternalState(burnoutMap, xpMap)
                }
            };

            if (buffers is not null && plantLoadByCrewId.Count > 0)
            {
                var dailyRecords = new List<CrewDailyUtilizationRecord>(7);
                double[] dayWeights = [0.78, 0.96, 1.05, 0.88, 1.12, 1.02, 0.92];
                for (int offset = -6; offset <= 0; offset++)
                {
                    int dayNum = currentDay + offset;
                    double weight = dayWeights[offset + 6];
                    var activeByCrew = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    var trackedByCrew = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    int plantActive = 0;
                    int plantCap = 0;

                    foreach (var (cid, baseLoad) in plantLoadByCrewId)
                    {
                        const int trackedMins = 1440;
                        int activeMins = (int)Math.Clamp(Math.Round(trackedMins * (baseLoad / 100.0) * weight), 0, trackedMins);
                        activeByCrew[cid] = activeMins;
                        trackedByCrew[cid] = trackedMins;
                        plantActive += activeMins;
                        plantCap += trackedMins;
                    }

                    dailyRecords.Add(new CrewDailyUtilizationRecord(
                        DayNumber: dayNum,
                        PlantActiveMinutes: plantActive,
                        PlantCapacityMinutes: plantCap,
                        ActiveMinutesByCrewId: activeByCrew,
                        TrackedMinutesByCrewId: trackedByCrew));
                }

                buffers = buffers with { CrewDailyUtilization = dailyRecords };
            }
        }

        return saveDoc with
        {
            State = state,
            SessionBuffers = buffers
        };
    }

    public static async Task<IReadOnlyList<GeneratedDemoSaveSummary>> GenerateAllAsync(
        string scenariosPath,
        string dataDir,
        string outputDir,
        string? onlyScenarioId = null,
        CancellationToken cancellationToken = default)
    {
        var recipes = DemoScenarioLoader.LoadAll(scenariosPath, onlyScenarioId);
        var results = new List<GeneratedDemoSaveSummary>(recipes.Count);
        foreach (var recipe in recipes)
        {
            var summary = await GenerateOneAsync(recipe, dataDir, outputDir, cancellationToken).ConfigureAwait(false);
            results.Add(summary);
        }

        return results;
    }
}
