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
using WindPark.Persistence;
using Xunit;

namespace WindPark.Tests;

/// <summary>
/// BL-059 Regression Suite:
/// Verifies West Texas (texas-high-plains) promotion as WindPark's beginner default map,
/// Nebraska repositioning to Intermediate, 8-map canonical sort order, purpose-built 210 deg S/SW
/// dual-feeder starter layout with teachable wake shadowing &amp; yaw-steering mitigation,
/// authentic 4-seasons temperature/market progression, NWS WFO AMA bulletins, Event/Wrench
/// alignment, 100% 4-tier OT/SCADA audit parity, and legacy Nebraska save compatibility.
/// </summary>
public sealed class TexasRealignmentAndFourSeasonsTests
{
    [Fact]
    public void TexasHighPlains_IsDefaultBeginnerMap_With48PadsAcross8Feeders_AndDualLiveStarterFeeders()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        Assert.Equal("texas-high-plains", MapPresetLoader.DefaultMapId);

        var allMaps = MapPresetLoader.DiscoverAllMaps(dataDir);
        Assert.Equal(8, allMaps.Count);
        Assert.Equal("texas-high-plains", allMaps[0].MapId);
        Assert.Equal("TUTORIAL", allMaps[0].Difficulty);
        Assert.Equal("nebraska-great-plains", allMaps[1].MapId);
        Assert.Equal("STANDARD", allMaps[1].Difficulty);

        // Verify monotonic canonical difficulty ordering: TUTORIAL -> STANDARD -> CHALLENGE -> EXTREME.
        int[] ranks = allMaps.Select(m => m.Difficulty switch
        {
            "TUTORIAL" => 0,
            "STANDARD" => 1,
            "CHALLENGE" => 2,
            "EXTREME" => 3,
            _ => 4
        }).ToArray();
        for (int i = 1; i < ranks.Length; i++)
        {
            Assert.True(ranks[i] >= ranks[i - 1], $"Expected canonical difficulty sort order at index {i}");
        }

        var txBundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var tx = txBundle.Map;
        Assert.Equal("Texas", tx.UsState);
        Assert.Equal(210.0, tx.EnvironmentProfile.PrevailingWindDeg);
        Assert.Equal(6, tx.StartingTurbineCount);
        Assert.Equal(48, tx.MaxPads);
        Assert.Equal(8, tx.MaxFeeders);
        Assert.Equal(42, tx.ExpansionPads.Count);
        Assert.Equal(15, tx.SafeBessExpansionSlots.Count);
        Assert.Equal(4, tx.SafeBessExpansionSlots.Count(s => s.IsStarterRack));

        // Verify starter 6 units split evenly across 2 live feeders (FDR-001 upwind & FDR-002 downwind),
        // and all 48 total pads balance cleanly at 6 pads per feeder across FDR-001..FDR-008.
        Assert.Equal(3, tx.TurbinePlacements.Count(p => p.FeederId == "FDR-001"));
        Assert.Equal(3, tx.TurbinePlacements.Count(p => p.FeederId == "FDR-002"));

        var allFeeders = tx.TurbinePlacements.Select(p => p.FeederId)
            .Concat(tx.ExpansionPads.Select(p => p.FeederId))
            .GroupBy(f => f)
            .ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(8, allFeeders.Count);
        Assert.All(allFeeders.Values, cnt => Assert.Equal(6, cnt));
    }

    [Fact]
    public async Task TexasStarterLayout_TeachesWakeShadowingAt210Deg_AndSteersCleanlyWithYawSteering()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var initial = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.5, initialPrecipitationMmph: 0.0);

        // Pin wind exactly to 210 deg S/SW prevailing flow.
        double rad = 210.0 * (Math.PI / 180.0);
        double downX = -Math.Sin(rad);
        double downY = -Math.Cos(rad);
        double perpX = -downY;
        double perpY = downX;

        var turbines = initial.TurbineFleet.Turbines.ToDictionary(t => t.TurbineId);

        // Upwind row (TUR-001..003) and staggered downwind TUR-006 sit in clean freestream (0% wake).
        foreach (string cleanId in new[] { "TUR-001", "TUR-002", "TUR-003", "TUR-006" })
        {
            double maxDeficit = initial.TurbineFleet.Turbines
                .Where(u => u.TurbineId != cleanId)
                .Max(u => WakeConeGeometry.EvaluateWakeDeficit(u, turbines[cleanId], downX, downY, perpX, perpY));
            Assert.Equal(0.0, maxDeficit);
        }

        // Downwind TUR-004 (3 MW) and TUR-005 (6 MW Direct-Drive) experience teachable grazing wakes from TUR-001 & TUR-002.
        double wake004 = WakeConeGeometry.EvaluateWakeDeficit(turbines["TUR-001"], turbines["TUR-004"], downX, downY, perpX, perpY);
        double wake005 = WakeConeGeometry.EvaluateWakeDeficit(turbines["TUR-002"], turbines["TUR-005"], downX, downY, perpX, perpY);
        Assert.InRange(wake004, 0.06, 0.16);
        Assert.InRange(wake005, 0.06, 0.16);

        // Applying -15 deg Yaw Wake Steering on upstream TUR-001 & TUR-002 steers wakes completely clear of TUR-004 & TUR-005!
        var steered001 = turbines["TUR-001"] with { WakeSteeringOffsetDeg = -15.0 };
        var steered002 = turbines["TUR-002"] with { WakeSteeringOffsetDeg = -15.0 };
        Assert.Equal(0.0, WakeConeGeometry.EvaluateWakeDeficit(steered001, turbines["TUR-004"], downX, downY, perpX, perpY));
        Assert.Equal(0.0, WakeConeGeometry.EvaluateWakeDeficit(steered002, turbines["TUR-005"], downX, downY, perpX, perpY));

        // Verify live orchestrator ticks deterministically on Texas with both FDR-001 & FDR-002 generating power.
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(events: bundle.Events.Values, wrenches: bundle.Wrenches.Values, map: bundle.Map),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile, mapMaxPads: bundle.Map.MaxPads)
        ];
        await using var orch = new SimulationOrchestrator(bundle.Map.DefaultSeed, 1, initial, engines, enforceWallClockWatchdog: false);
        for (int i = 0; i < 10; i++)
        {
            await orch.StepTickAsync();
        }

        var w = orch.CurrentState;
        Assert.True(w.PlantBessGrid.PoiExportMw > 1.0, "Expected live POI export on Texas starter fleet");
        Assert.True(w.WeatherSite.TurbineWindSamples["TUR-004"].WakeDeficitRatio > 0.03,
            "Expected live wake deficit on TUR-004 during Texas starter shift");
        Assert.Equal(0.0, w.WeatherSite.TurbineWindSamples["TUR-006"].WakeDeficitRatio);
    }

    [Fact]
    public async Task FourSeasonsTemperatureAndMarketCycle_ProgressesAuthenticallyAcrossAllFourSeasonsOnTexas()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");

        async Task<(double TempC, SeasonPreset Season, string Label)> SampleSeasonAsync(int careerDay, int minuteOfDay)
        {
            var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.0, initialPrecipitationMmph: 0.0);
            int doy = SeasonalClimateMath.ResolveCalendarDayOfYear(careerDay, baseWorld.WeatherSite.SeasonStartDayOfYear);
            double seedTemp = SeasonalClimateMath.ComputeSeasonalDiurnalTargetTempC(
                doy,
                minuteOfDay / 60.0,
                baseWorld.WeatherSite.BaselineAmbientTempC,
                baseWorld.WeatherSite.SeasonalTempAmplitudeC);
            var world = baseWorld with
            {
                WeatherSite = baseWorld.WeatherSite with
                {
                    DayNumber = careerDay,
                    MinuteOfDay = minuteOfDay,
                    AmbientTempC = seedTemp
                }
            };
            ISimulationEngine[] engines =
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new ChaosEngine(events: [], wrenches: [], map: bundle.Map),
                new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
                new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile, mapMaxPads: bundle.Map.MaxPads)
            ];
            await using var orch = new SimulationOrchestrator(59001UL, 1, world, engines, enforceWallClockWatchdog: false);
            for (int i = 0; i < 5; i++)
            {
                await orch.StepTickAsync();
            }

            var st = orch.CurrentState;
            int liveDoy = SeasonalClimateMath.ResolveCalendarDayOfYear(st.WeatherSite.DayNumber, st.WeatherSite.SeasonStartDayOfYear);
            return (st.WeatherSite.AmbientTempC, st.PlantBessGrid.SeasonPreset, SeasonalClimateMath.ResolveFourSeasonLabel(liveDoy));
        }

        // Day 1 (Apr 1 Spring), Day 105 (Jul 14 Peak Summer), Day 195 (Oct 12 Autumn), Day 290 (Jan 15 Peak Winter) at 15:00 afternoon.
        var spring = await SampleSeasonAsync(careerDay: 1, minuteOfDay: 900);
        var summer = await SampleSeasonAsync(careerDay: 105, minuteOfDay: 900);
        var autumn = await SampleSeasonAsync(careerDay: 195, minuteOfDay: 900);
        var winter = await SampleSeasonAsync(careerDay: 290, minuteOfDay: 900);

        Assert.Equal("SPRING", spring.Label);
        Assert.Equal(SeasonPreset.SPRING_FALL, spring.Season);
        Assert.Equal("SUMMER PEAK", summer.Label);
        Assert.Equal(SeasonPreset.SUMMER, summer.Season);
        Assert.Equal("AUTUMN", autumn.Label);
        Assert.Equal(SeasonPreset.SPRING_FALL, autumn.Season);
        Assert.Equal("WINTER", winter.Label);
        Assert.Equal(SeasonPreset.WINTER, winter.Season);

        // Verify authentic West Texas High Plains seasonal afternoon temperature separation:
        // Hot summer (>= 30 C) > mild spring/autumn (~15-21 C) > crisp winter (<= 10 C).
        Assert.True(summer.TempC >= 30.0, $"Expected hot Texas summer afternoon >= 30 C, got {summer.TempC:F1} C");
        Assert.InRange(spring.TempC, 12.0, 23.0);
        Assert.InRange(autumn.TempC, 14.0, 25.0);
        Assert.True(winter.TempC <= 10.0, $"Expected crisp Texas winter afternoon <= 10 C, got {winter.TempC:F1} C");
        Assert.True(summer.TempC - winter.TempC >= 24.0,
            $"Expected genuine 4-season temperature swing >= 24 C (summer={summer.TempC:F1}, winter={winter.TempC:F1})");

        // Verify winter pre-dawn (05:00) dips below freezing on West Texas High Plains!
        var winterDawn = await SampleSeasonAsync(careerDay: 290, minuteOfDay: 300);
        Assert.True(winterDawn.TempC < 0.0, $"Expected sub-freezing High Plains winter dawn, got {winterDawn.TempC:F1} C");
    }

    [Fact]
    public async Task TexasSensorsEventsWrenchesAndNwsWfo_PassFull4TierAuditAndEligibilityChecks()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var txBundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");

        // 1. NWS WFO resolves to Amarillo/Lubbock High Plains (AMA).
        var (wfo, cwa, agency) = NwsWeatherBulletinFormatter.ResolveWfo("texas-high-plains");
        Assert.Equal("AMA", wfo);
        Assert.Contains("Amarillo", cwa, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("NWS WFO AMA", agency);

        // 2. Balanced 4-season High Plains Events & Wrenches are eligible; coastal/alpine/seismic/blizzard excluded.
        Assert.True(ChaosEngine.IsEventEligible(txBundle.Events["extreme-heat-dome"], txBundle.Map));
        Assert.True(ChaosEngine.IsEventEligible(txBundle.Events["haboob-dust-storm"], txBundle.Map));
        Assert.True(ChaosEngine.IsEventEligible(txBundle.Events["derecho-squall-line"], txBundle.Map));
        Assert.True(ChaosEngine.IsEventEligible(txBundle.Events["brush-wildfire-front"], txBundle.Map));
        Assert.True(ChaosEngine.IsEventEligible(txBundle.Events["freezing-rain-ice-storm"], txBundle.Map));
        Assert.True(ChaosEngine.IsEventEligible(txBundle.Events["rime-icing-rotor-imbalance"], txBundle.Map));
        Assert.True(ChaosEngine.IsEventEligible(txBundle.Events["faa-compliance-audit-sweep"], txBundle.Map));
        Assert.True(ChaosEngine.IsEventEligible(txBundle.Events["copper-theft-collector-raid"], txBundle.Map));

        Assert.False(ChaosEngine.IsEventEligible(txBundle.Events["atlantic-noreaster-cyclone"], txBundle.Map));
        Assert.False(ChaosEngine.IsEventEligible(txBundle.Events["seismic-tremor-inspection-lockout"], txBundle.Map));
        Assert.False(ChaosEngine.IsEventEligible(txBundle.Events["utility-psps-blackout"], txBundle.Map));
        Assert.False(ChaosEngine.IsEventEligible(txBundle.Events["lake-effect-blizzard-lockdown"], txBundle.Map));
        Assert.False(ChaosEngine.IsEventEligible(txBundle.Events["canyon-microburst-shear"], txBundle.Map));
        Assert.False(ChaosEngine.IsEventEligible(txBundle.Events["dry-santa-ana-wind-event"], txBundle.Map));
        Assert.False(ChaosEngine.IsEventEligible(txBundle.Events["legacy-gearbox-fatigue-cluster"], txBundle.Map));
        Assert.False(ChaosEngine.IsEventEligible(txBundle.Events["lost-mountain-hiker"], txBundle.Map));
        Assert.False(ChaosEngine.IsEventEligible(txBundle.Events["wayward-hunter-false-alarm"], txBundle.Map));

        Assert.True(ChaosEngine.IsWrenchEligible(txBundle.Wrenches["brief-hail-squall"], txBundle.Map));
        Assert.True(ChaosEngine.IsWrenchEligible(txBundle.Wrenches["unauthorized-drone-flyover"], txBundle.Map));
        Assert.True(ChaosEngine.IsWrenchEligible(txBundle.Wrenches["wildlife-fence-pids-false-trigger"], txBundle.Map));
        Assert.True(ChaosEngine.IsWrenchEligible(txBundle.Wrenches["windblown-debris-radar-clutter"], txBundle.Map));
        Assert.False(ChaosEngine.IsWrenchEligible(txBundle.Wrenches["marine-fog-swell-spike"], txBundle.Map));

        // 3. Full 4-tier OT/SCADA audit parity on Texas (100% sensors linked to supervised Tier-3 controllers,
        //    both FDR-001-IED and FDR-002-IED active & reporting live MW/current).
        var initial = MapPresetLoader.CreateInitialWorld(txBundle, initialWindSpeedMps: 9.0, initialPrecipitationMmph: 0.0);
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(events: txBundle.Events.Values, wrenches: txBundle.Wrenches.Values, map: txBundle.Map),
            new TurbineSubsystemsEngine(turbineModels: txBundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(activeMap: txBundle.Map, turbineModels: txBundle.TurbineModels),
            new PlantBessGridEngine(economyProfile: txBundle.Map.EconomyProfile, marketProfile: txBundle.Map.SafeMarketProfile, mapMaxPads: txBundle.Map.MaxPads)
        ];
        await using var orch = new SimulationOrchestrator(txBundle.Map.DefaultSeed, 1, initial, engines, enforceWallClockWatchdog: false);
        var report = await orch.StepTickAsync();
        var snap = ScadaSnapshotProjector.Project(report.WorldState, report.EmittedEvents, report.SupervisionRecords);

        var sensors = ScadaSensorStatusBuilder.BuildAllSensors(snap);
        Assert.NotEmpty(sensors);
        var supervisedIds = snap.SystemHealth.Select(h => h.ModuleId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var archetypeByTurbine = snap.TurbineFleet.Turbines.ToDictionary(t => t.TurbineId, t => t.Archetype, StringComparer.OrdinalIgnoreCase);

        foreach (var s in sensors)
        {
            Assert.False(string.IsNullOrWhiteSpace(s.ControllerModuleId), $"Orphan sensor '{s.SensorId}' has no Tier-3 controller");
            Assert.False(string.IsNullOrWhiteSpace(s.ControllerDisplayName), $"Sensor '{s.SensorId}' missing controller display name");
            var archetype = archetypeByTurbine.TryGetValue(s.HostEntityId, out var a) ? a : DrivetrainArchetype.GEARED_DFIG;
            var def = ControllerModuleCatalog.ResolveByModuleId(s.ControllerModuleId, archetype);
            Assert.NotNull(def);
            bool tracked = supervisedIds.Contains(def!.SupervisionModuleId) || supervisedIds.Contains(def.ControllerModuleId);
            Assert.True(tracked, $"Controller '{def.ControllerModuleId}' (supervision '{def.SupervisionModuleId}') for sensor '{s.SensorId}' is not supervised in SystemHealth.");
        }

        // Verify both live starter MV feeders (FDR-001 & FDR-002) have live power sensors > 0 MW on Shift 1!
        var fdr1Pwr = Assert.Single(sensors, s => s.SensorId == "FDR-001-PWR");
        var fdr2Pwr = Assert.Single(sensors, s => s.SensorId == "FDR-002-PWR");
        Assert.True(fdr1Pwr.CurrentNumericValue > 0.1, $"Expected live FDR-001 power on Texas Shift 1, got {fdr1Pwr.CurrentNumericValue}");
        Assert.True(fdr2Pwr.CurrentNumericValue > 0.1, $"Expected live FDR-002 power on Texas Shift 1, got {fdr2Pwr.CurrentNumericValue}");
    }

    [Fact]
    public void LegacyNebraskaSaveDocument_MigratesCleanlyWithoutBreakingExistingCareers()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var neBundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var neWorld = MapPresetLoader.CreateInitialWorld(neBundle);

        // Simulate an older pre-BL-059 Nebraska save lacking SeasonStartDayOfYear (deserialized as 0).
        var legacyWorld = neWorld with
        {
            WeatherSite = neWorld.WeatherSite with { SeasonStartDayOfYear = 0 }
        };

        var legacyDoc = new SaveGameDocument(
            SchemaVersion: "0.4.0",
            SaveId: "slot-1",
            MapId: "nebraska-great-plains",
            SavedAtIso: "2026-12-17T12:00:00Z",
            MasterSeed: 42019UL,
            CurrentTick: 1440,
            State: legacyWorld,
            HistorianSummary: new SaveHistorianSummary(60, 0),
            MapTitle: "Nebraska - Great Plains Wind Station",
            SimulatedMinutesPerTick: 1);

        var migrated = SaveGameMigrator.MigrateToCurrent(legacyDoc);
        Assert.Equal("nebraska-great-plains", migrated.MapId);
        Assert.Equal(SeasonalClimateMath.DefaultSeasonStartDayOfYear, migrated.State.WeatherSite.SeasonStartDayOfYear);
    }
}
