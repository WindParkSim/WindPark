using System.Text.Json;
using System.Text.Json.Serialization;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;
using WindPark.Core.Rng;

namespace WindPark.Core.Presets;

/// <summary>
/// Loads declarative JSON presets from data/turbines/, data/maps/, data/events/**, and data/wrenches/**
/// into strongly typed contracts and builds an initial SimulationWorldState (BL-046).
/// </summary>
public static class MapPresetLoader
{
    public const string DefaultMapId = "texas-high-plains";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static (
        IReadOnlyDictionary<string, TurbineModelPreset> Turbines,
        IReadOnlyDictionary<string, EventDefinition> Events,
        IReadOnlyDictionary<string, WrenchDefinition> Wrenches) LoadSharedCatalogs(string dataRootPath)
    {
        if (!Directory.Exists(dataRootPath))
        {
            throw new DirectoryNotFoundException($"WindPark data directory not found: '{dataRootPath}'.");
        }

        var turbines = new Dictionary<string, TurbineModelPreset>(StringComparer.Ordinal);
        string turbinesDir = Path.Combine(dataRootPath, "turbines");
        foreach (string file in Directory.GetFiles(turbinesDir, "*.json").OrderBy(static f => f, StringComparer.Ordinal))
        {
            var preset = Deserialize<TurbineModelPreset>(file);
            turbines[preset.ModelId] = preset;
        }

        var events = DiscoverAllEvents(dataRootPath)
            .ToDictionary(static e => e.EventId, StringComparer.Ordinal);
        var wrenches = DiscoverAllWrenches(dataRootPath)
            .ToDictionary(static w => w.WrenchId, StringComparer.Ordinal);

        return (turbines, events, wrenches);
    }

    public static IReadOnlyDictionary<string, BessModelPreset> LoadBessModelsMap(string dataRootPath)
    {
        var bessModels = new Dictionary<string, BessModelPreset>(StringComparer.OrdinalIgnoreCase);
        string bessDir = Path.Combine(dataRootPath, "bess");
        if (!Directory.Exists(bessDir))
        {
            return bessModels;
        }

        foreach (string file in Directory.GetFiles(bessDir, "*.json").OrderBy(static f => f, StringComparer.Ordinal))
        {
            var preset = Deserialize<BessModelPreset>(file);
            bessModels[preset.ModelId] = preset;
        }

        return bessModels;
    }

    public static IReadOnlyDictionary<string, BessModelPreset> DiscoverAllBessModels(string dataRootPath) =>
        LoadBessModelsMap(dataRootPath);

    public static LoadedMapBundle CreateBundleWithSharedCatalogs(
        MapPreset map,
        IReadOnlyDictionary<string, TurbineModelPreset> turbines,
        IReadOnlyDictionary<string, EventDefinition> events,
        IReadOnlyDictionary<string, WrenchDefinition> wrenches,
        IReadOnlyDictionary<string, BessModelPreset>? bessModels = null)
    {
        foreach (var placement in map.TurbinePlacements)
        {
            if (!turbines.ContainsKey(placement.ModelId))
            {
                throw new InvalidOperationException($"Map '{map.MapId}' references unknown turbine model '{placement.ModelId}'.");
            }
        }

        return new LoadedMapBundle(map, turbines, events, wrenches, bessModels);
    }

    public static LoadedMapBundle LoadMap(string dataRootPath, string mapId)
    {
        var (turbines, events, wrenches) = LoadSharedCatalogs(dataRootPath);
        var bessModels = LoadBessModelsMap(dataRootPath);
        var map = FindMapById(dataRootPath, mapId);
        return CreateBundleWithSharedCatalogs(map, turbines, events, wrenches, bessModels);
    }

    public static IReadOnlyList<MapPreset> DiscoverAllMaps(string dataRootPath)
    {
        string mapsDir = Path.Combine(dataRootPath, "maps");
        if (!Directory.Exists(mapsDir))
        {
            return Array.Empty<MapPreset>();
        }

        var discovered = new List<MapPreset>();
        foreach (string file in Directory.GetFiles(mapsDir, "*.json", SearchOption.AllDirectories).OrderBy(static f => f, StringComparer.Ordinal))
        {
            discovered.Add(Deserialize<MapPreset>(file));
        }

        return discovered
            .OrderBy(static m => ResolveDifficultySortOrder(m.Difficulty))
            .ThenBy(static m => string.Equals(m.MapId, DefaultMapId, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(static m => m.DisplayName, StringComparer.Ordinal)
            .ToList();
    }

    private static int ResolveDifficultySortOrder(string? difficulty) =>
        (difficulty ?? string.Empty).ToUpperInvariant() switch
        {
            "TUTORIAL" => 0,
            "STANDARD" => 1,
            "CHALLENGE" => 2,
            "EXTREME" => 3,
            _ => 4
        };

    public static IReadOnlyList<EventDefinition> DiscoverAllEvents(string dataRootPath)
    {
        string eventsDir = Path.Combine(dataRootPath, "events");
        if (!Directory.Exists(eventsDir))
        {
            return Array.Empty<EventDefinition>();
        }

        var discovered = new List<EventDefinition>();
        foreach (string file in Directory.GetFiles(eventsDir, "*.json", SearchOption.AllDirectories).OrderBy(static f => f, StringComparer.Ordinal))
        {
            discovered.Add(Deserialize<EventDefinition>(file));
        }

        return discovered;
    }

    public static IReadOnlyList<WrenchDefinition> DiscoverAllWrenches(string dataRootPath)
    {
        string wrenchesDir = Path.Combine(dataRootPath, "wrenches");
        if (!Directory.Exists(wrenchesDir))
        {
            return Array.Empty<WrenchDefinition>();
        }

        var discovered = new List<WrenchDefinition>();
        foreach (string file in Directory.GetFiles(wrenchesDir, "*.json", SearchOption.AllDirectories).OrderBy(static f => f, StringComparer.Ordinal))
        {
            discovered.Add(Deserialize<WrenchDefinition>(file));
        }

        return discovered;
    }

    private static MapPreset FindMapById(string dataRootPath, string mapId)
    {
        string mapsDir = Path.Combine(dataRootPath, "maps");
        if (!Directory.Exists(mapsDir))
        {
            throw new DirectoryNotFoundException($"WindPark maps directory not found: '{mapsDir}'.");
        }

        string directPath = Path.Combine(mapsDir, $"{mapId}.json");
        if (File.Exists(directPath))
        {
            return Deserialize<MapPreset>(directPath);
        }

        foreach (string file in Directory.GetFiles(mapsDir, "*.json", SearchOption.AllDirectories).OrderBy(static f => f, StringComparer.Ordinal))
        {
            var candidate = Deserialize<MapPreset>(file);
            if (string.Equals(candidate.MapId, mapId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(Path.GetFileNameWithoutExtension(file), mapId, StringComparison.OrdinalIgnoreCase))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException($"Map preset '{mapId}' not found anywhere under '{mapsDir}'.");
    }

    public static SimulationWorldState CreateInitialWorld(
        LoadedMapBundle bundle,
        double? initialWindSpeedMps = null,
        double initialPrecipitationMmph = 0.0,
        IReadOnlyDictionary<string, double>? initialCrewBurnoutOverrides = null,
        ulong? startupSeed = null)
    {
        var map = bundle.Map;
        double startWind = initialWindSpeedMps ?? Math.Max(6.5, map.EnvironmentProfile.MeanWindSpeedMps);
        bool hasRainSealEvent = bundle.Events.ContainsKey("rain-nacelle-seal-ground-fault");
        double initialWindDirDeg = WindRegimeMath.ComputeStartupWindDirectionDeg(
            map.SiteModifiers.PrevailingWindDeg,
            map.SafeWindRegimeProfile,
            hourOfDay: 6.0);
        var startupRng = new DeterministicRng(startupSeed ?? map.DefaultSeed, "map-startup", tick: 0);
        var startupProfile = map.StartupConditionProfile;
        bool isFromScratch = string.Equals(map.StartingArchetype, "FROM_SCRATCH", StringComparison.OrdinalIgnoreCase);
        bool isAgedLegacy = string.Equals(map.StartingArchetype, "AGED_LEGACY_FARM", StringComparison.OrdinalIgnoreCase);

        bool useOverdueBudget = startupProfile?.TotalOverdueInspectionsRange is not null;
        InitialDieselStartupState? preSampledDiesel = useOverdueBudget
            ? SampleInitialDieselState(isFromScratch, isAgedLegacy, startupProfile?.DieselGenerator, startupRng)
            : null;
        HashSet<(int TurbineIndex, string SlotKey)>? budgetedOverdueSlots = null;
        if (startupProfile?.TotalOverdueInspectionsRange is { } totalOverdueRange)
        {
            int plantOverdueCount = 0;
            if (!isFromScratch && preSampledDiesel is { } pd)
            {
                if (pd.TestAgeDays > 90) plantOverdueCount++;
                if (pd.ServiceHours >= DispatchPricingPolicy.DieselServiceIntervalHours) plantOverdueCount++;
            }

            int targetTotalOverdue = SampleIntRange(totalOverdueRange, startupRng);
            int fleetOverdueBudget = Math.Max(0, targetTotalOverdue - plantOverdueCount);
            budgetedOverdueSlots = BuildBudgetedOverdueSlots(bundle, fleetOverdueBudget, startupRng);
        }

        int unitCount = map.TurbinePlacements.Count;
        double[] initialCableTwists = ComputeInitialCableTwistsForFleet(map, startupProfile?.CableTwist, startupRng);
        (int LastDay, int NextDueDay)[] initialCompliance = ComputeInitialComplianceForFleet(
            map,
            startupProfile?.ComplianceWindows,
            startupRng,
            budgetedOverdueSlots);

        bool isTexasStarterFleet = string.Equals(map.MapId, DefaultMapId, StringComparison.OrdinalIgnoreCase);
        var turbines = new List<TurbineUnitState>(unitCount);
        for (int i = 0; i < unitCount; i++)
        {
            var placement = map.TurbinePlacements[i];
            var model = bundle.TurbineModels[placement.ModelId];
            var ov = placement.InitialConditionOverrides;
            var suOv = placement.StartupConditionOverrides;

            double initialSealPct = ov?.HousingSealIntegrityPct
                ?? ((i == 0 && hasRainSealEvent) ? 64.0 : 96.0);
            double initialOilPct = ov?.GearboxOilLevelPct ?? (i switch
            {
                0 => 84.0,
                1 => 91.0,
                2 => 76.0,
                3 => 95.0,
                4 => 92.0,
                _ => 96.0
            });
            double initialGearWear = ov?.GearboxWearPct
                ?? Math.Round((100.0 - initialOilPct) * 0.45 + 4.0, 1);
            double initialLeePct = ov?.LeadingEdgeErosionPct ?? (4.0 + (i * 1.4));
            double overallHealth = ov?.OverallHealthPct
                ?? Math.Round(100.0 - (initialGearWear * 0.25), 2);

            double yawJitterDeg = startupRng.NextRange(-2.0, 2.0);
            double initialYawDeg = NormalizeRoundedCompassDeg(initialWindDirDeg + yawJitterDeg);
            double initialYawErrDeg = Math.Round(WindRegimeMath.NormalizeSignedAngle(initialYawDeg - initialWindDirDeg), 2);

            var inspProfile = startupProfile?.EquipmentInspections;
            double ageMult = suOv?.InspectionAgeRatioMultiplier ?? 1.0;
            int yawBrakeLastDay = SamplePreTakeoverLastDay(
                180,
                inspProfile?.YawBrakeAgeRatioRange,
                inspProfile,
                ageMult,
                startupRng,
                fallbackDaysAgo: 0,
                budgetMode: useOverdueBudget,
                isBudgetedOverdue: budgetedOverdueSlots?.Contains((i, "yawBrake")) ?? false);
            int gearboxOilLastDay = SamplePreTakeoverLastDay(
                (model.EffectiveCapabilities.HasOilDebrisMonitor ? 540 : 360),
                inspProfile?.GearboxOilAgeRatioRange,
                inspProfile,
                ageMult,
                startupRng,
                fallbackDaysAgo: 0,
                budgetMode: useOverdueBudget,
                isBudgetedOverdue: budgetedOverdueSlots?.Contains((i, "gearboxOil")) ?? false);
            int bladeHeaterLastDay = SamplePreTakeoverLastDay(
                90,
                inspProfile?.BladeHeaterAgeRatioRange,
                inspProfile,
                ageMult,
                startupRng,
                fallbackDaysAgo: 0,
                budgetMode: useOverdueBudget,
                isBudgetedOverdue: budgetedOverdueSlots?.Contains((i, "bladeHeater")) ?? false);
            int hvacLastDay = SamplePreTakeoverLastDay(
                90,
                inspProfile?.HvacAgeRatioRange,
                inspProfile,
                ageMult,
                startupRng,
                fallbackDaysAgo: 0,
                budgetMode: useOverdueBudget,
                isBudgetedOverdue: budgetedOverdueSlots?.Contains((i, "hvac")) ?? false);
            int yawBattLastDay = SamplePreTakeoverLastDay(
                90,
                inspProfile?.YawBatteryAgeRatioRange,
                inspProfile,
                ageMult,
                startupRng,
                fallbackDaysAgo: 0,
                budgetMode: useOverdueBudget,
                isBudgetedOverdue: budgetedOverdueSlots?.Contains((i, "yawBattery")) ?? false);
            int pitchExerciseLastDay = SamplePreTakeoverLastDay(
                30,
                inspProfile?.PitchExerciseAgeRatioRange,
                inspProfile,
                ageMult,
                startupRng,
                fallbackDaysAgo: 0,
                budgetMode: useOverdueBudget,
                isBudgetedOverdue: budgetedOverdueSlots?.Contains((i, "pitchExercise")) ?? false);

            var initialTelemetry = new TurbineComponentTelemetry(
                RotorRpm: model.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS ? 9.8 : 12.1,
                PitchAngleDeg: 2.0,
                LeadingEdgeErosionPct: initialLeePct,
                RotorLastServiceDay: 1,
                GearboxOilLevelPct: initialOilPct,
                GearboxOilTempC: 56.0 + (i % 6 * 0.8),
                GearboxOilPressureBar: 3.2,
                GearboxVibrationMmS: 1.2 + (i % 6 * 0.08),
                GearboxWearPct: initialGearWear,
                GearboxLastServiceDay: 1,
                GeneratorRpm: model.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS ? 9.8 : 1490.0,
                StatorWindingTempC: 66.0 + (i % 6 * 0.7),
                MainBearingTempC: 50.0 + (i % 6 * 0.6),
                CoolingFlowPct: 97.0,
                GeneratorWearPct: 5.5 + (i % 6 * 0.9),
                GeneratorLastServiceDay: 1,
                HoldingBrakeEngaged: false,
                BrakePadWearPct: 8.5 + (i % 6 * 1.1),
                BrakeDiscTempC: 32.0,
                BrakeLastServiceDay: 1,
                YawAngleDeg: initialYawDeg,
                YawErrorDeg: initialYawErrDeg,
                CableTwistTurns: initialCableTwists[i],
                TowerVibrationMmS: 0.85,
                YawWearPct: 5.0 + (i % 6 * 0.6),
                YawLastServiceDay: 1,
                SealLastServiceDay: 1,
                SmokeDetected: false,
                FireSuppressionArmed: true,
                ConverterTempC: 47.0 + (i % 6 * 0.5),
                TransformerTempC: 53.0 + (i % 6 * 0.6),
                ConverterWearPct: 4.5 + (i % 6 * 0.7),
                ConverterLastServiceDay: 1,
                NacelleAmbientTempC: Math.Max(15.0, map.EnvironmentProfile.BaselineAmbientTempC + 8.0),
                NacelleHumidityPct: 46.0,
                HeatersActive: false,
                LpsIntact: true,
                CmsLastServiceDay: 1,
                YawBrakePadDepthMm: isAgedLegacy
                    ? Math.Round(Math.Clamp(11.5 - ((i % 7) * 0.9), 5.5, 11.5), 1)
                    : Math.Round(18.0 - ((i % 5) * 0.4), 1),
                YawMotorTempC: Math.Round(Math.Max(18.0, map.EnvironmentProfile.BaselineAmbientTempC + 6.0), 1),
                YawBrakeLastServicedDay: yawBrakeLastDay);

            turbines.Add(new TurbineUnitState(
                TurbineId: placement.TurbineId,
                ModelId: placement.ModelId,
                Archetype: model.Archetype,
                FeederId: placement.FeederId,
                Position: placement.Position,
                OperationalState: TurbineOperationalState.NOMINAL,
                ActivePowerMw: 0.0,
                DerateCapPct: 100.0,
                BreakerClosed: true,
                HousingSealIntegrityPct: initialSealPct,
                PlcHeartbeatOk: true,
                NacelleMoistureAlert: false,
                InspectedSealIntegrityPct: null,
                InspectionBoostTicksRemaining: 0,
                RotorDiameterM: model.RotorDiameterM,
                RatedPowerMw: model.RatedPowerMw,
                OverallHealthPct: overallHealth,
                WearRateMultiplier: map.ModifierProfile.LegacyAgingWearRisk,
                WindExposureTier: WindExposureTier.LEADING_EDGE,
                LastServiceDay: 1,
                LastServiceMinuteOfDay: 360,
                Telemetry: initialTelemetry,
                OperatingHours: ov?.OperatingHours ?? 0.0,
                LastComplianceInspectionDay: initialCompliance[i].LastDay,
                NextComplianceDueDay: initialCompliance[i].NextDueDay,
                Sensors: SensorCatalog.CreateDefaultTurbineSensors(
                    placement.TurbineId,
                    model.Archetype,
                    startDay: 1,
                    capabilities: model.EffectiveCapabilities),
                BladeHeaterMode: model.EffectiveCapabilities.HasBladeHeaterSystem ? BladeHeaterMode.AUTO : BladeHeaterMode.OFF,
                BladeHeaterLastCheckedDay: bladeHeaterLastDay,
                HvacLastCheckedDay: hvacLastDay,
                YawBackupBatteryLastTestedDay: yawBattLastDay,
                LastGearboxOilChangeDay: gearboxOilLastDay,
                LastPitchExerciseDay: pitchExerciseLastDay,
                RemoteFleetControl: isTexasStarterFleet));
        }

        var siteAccessMode = Enum.TryParse<SiteAccessMode>(map.SiteAccessMode, ignoreCase: true, out var parsedAccessMode)
            ? parsedAccessMode
            : SiteAccessMode.ONSHORE;

        // Compute elevation-adjusted standard air density (e.g., ~0.94 kg/m^3 at 2,650 m Colorado ridge).
        double elevationAirDensity = Math.Round(
            Math.Clamp(1.225 * Math.Exp(-Math.Max(0.0, map.EnvironmentProfile.ElevationM) / 8500.0), 0.85, 1.35),
            3);

        var (initHumidityPct, initCloudPct) = string.Equals(map.MapId, "texas-high-plains", StringComparison.OrdinalIgnoreCase)
            ? (38.0, 20.0)
            : map.Biome.ToUpperInvariant() switch
            {
                "ARID_DESERT" => (22.0, 12.0),
                "WIND_CANYON" => (30.0, 18.0),
                "ALPINE_MOUNTAIN" => (42.0, 32.0),
                "COASTAL_BASIN" => (66.0, 36.0),
                "OFFSHORE_MARINE" => (76.0, 42.0),
                "NORTHERN_SUBARCTIC" => (64.0, 48.0),
                _ => (50.0, 26.0)
            };

        int seasonStartDoy = SeasonalClimateMath.DefaultSeasonStartDayOfYear;
        double initialAmbientTempC = SeasonalClimateMath.ComputeSeasonalDiurnalTargetTempC(
            dayOfYear: seasonStartDoy,
            hourOfDay: 6.0,
            baselineAmbientTempC: map.EnvironmentProfile.BaselineAmbientTempC,
            seasonalTempAmplitudeC: map.EnvironmentProfile.SeasonalTempAmplitudeC);

        var batProfile = map.SiteModifiers.EffectiveBatActivityProfile(siteAccessMode);
        var weather = new WeatherSiteState(
            SchemaVersion: "0.1.0",
            Tick: 0,
            FreeStreamWindSpeedMps: startWind,
            GustWindSpeedMps: startWind + 1.5,
            WindDirectionDeg: initialWindDirDeg,
            AirDensityKgM3: elevationAirDensity,
            AmbientTempC: initialAmbientTempC,
            PrecipitationMmph: initialPrecipitationMmph,
            CraneMobilizationAllowed: true,
            RoadTransitMultiplier: 1.0,
            TurbineWindSamples: new Dictionary<string, TurbineWindSample>(),
            WeatherSensors: null,
            DayNumber: 1,
            MinuteOfDay: 360,
            PrevailingWindCorridorDeg: map.SiteModifiers.PrevailingWindDeg,
            SiteAccessMode: siteAccessMode,
            RelativeHumidityPct: initHumidityPct,
            CloudCoverPct: initCloudPct,
            MapId: map.MapId,
            BaselineAmbientTempC: map.EnvironmentProfile.BaselineAmbientTempC,
            SeasonalTempAmplitudeC: map.EnvironmentProfile.SeasonalTempAmplitudeC,
            SeasonStartDayOfYear: seasonStartDoy,
            WindRegimeProfile: map.SafeWindRegimeProfile,
            ActiveSynopticBearingDeg: map.SiteModifiers.PrevailingWindDeg,
            ShadowFlickerEnabled: map.SiteModifiers.EffectiveShadowFlickerEnabled(siteAccessMode),
            ResidentialNoisePermitEnabled: map.SiteModifiers.EffectiveResidentialNoisePermitEnabled(siteAccessMode),
            WildlifeCurtailmentSiteEnabled: map.SiteModifiers.WildlifeCurtailmentEnabled,
            BatActivityEnabled: batProfile.Enabled,
            BatSeasonActiveStartDay: batProfile.ActiveStartDay,
            BatSeasonActiveEndDay: batProfile.ActiveEndDay,
            BatSeasonPeakStartDay: batProfile.PeakStartDay,
            BatSeasonPeakEndDay: batProfile.PeakEndDay,
            BatMinTempC: batProfile.MinTempC,
            BatPeakIntensityScale: batProfile.PeakIntensityScale);

        var fleet = new TurbineFleetState(
            "0.1.0",
            0,
            turbines,
            FleetAutomation: FleetAutomationState.CreateDefault(preconfigureTexasBaseline: isTexasStarterFleet));

        int initialSubstationTier = isFromScratch ? 0 : (isAgedLegacy ? 3 : 1);
        int initialMaxPlantCrews = ExpansionPricingPolicy.GetMaxHireablePlantCrewsForTier(initialSubstationTier, map.MaxPads);

        var dispatchCatalog = DispatchCatalog.LoadDefault();
        var rawRoster = DispatchCatalog.CreateInitialCrewRoster(dispatchCatalog);
        var nonPlantRoster = rawRoster
            .Where(static c => c.ResourceType != DispatchResourceType.PLANT_WORKFORCE)
            .ToList();
        if (!nonPlantRoster.Any(static c => CrewExperiencePolicy.IsContractWindTech(c.CrewId)))
        {
            nonPlantRoster.Add(new CrewUnitState(
                CrewId: CrewExperiencePolicy.ContractWindTechCrewId,
                DisplayName: "Wind Technician Contractor (Tier III)",
                ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
                EmergencyAgency: EmergencyAgencyType.NONE,
                EmergencyRole: EmergencyUnitRole.NONE,
                HomeStation: "Regional Wind O&M Services Depot (36 km)",
                BaseEtaMin: 35,
                IsRemoteMutualAid: false,
                WeatherWindLimitMps: 24.0,
                Status: CrewOperationalStatus.NOMINAL,
                FatiguePct: 100.0,
                CooldownTicksRemaining: 0,
                UnitCode: CrewExperiencePolicy.ContractWindTechUnitCode,
                ExperienceTier: CrewExperienceTier.WIND_TECH_3,
                ReadinessStage: CrewExperiencePolicy.ComputeReadinessStage(CrewExperienceTier.WIND_TECH_3, 0.0),
                HourlyPayrollUsd: 0.0));
        }

        string[] phoneticNames = ["Alpha", "Bravo", "Charlie", "Delta", "Echo", "Foxtrot", "Golf", "Hotel"];
        var initialPlantCrews = new List<CrewUnitState>();
        if (map.StartingPlantCrews is not null)
        {
            for (int ci = 0; ci < map.StartingPlantCrews.Count; ci++)
            {
                var spec = map.StartingPlantCrews[ci];
                string unitCode = string.IsNullOrWhiteSpace(spec.UnitCode) ? $"PLT-{ci + 1:D2}" : spec.UnitCode.Trim().ToUpperInvariant();
                string crewId = ci == 0 && string.Equals(unitCode, "PLT-01", StringComparison.OrdinalIgnoreCase)
                    ? "plant-crew-alpha"
                    : $"plant-crew-{ci + 1}";
                string label = ci < phoneticNames.Length ? phoneticNames[ci] : $"Unit {ci + 1}";
                initialPlantCrews.Add(new CrewUnitState(
                    CrewId: crewId,
                    DisplayName: $"Plant Field Crew {label}",
                    ResourceType: DispatchResourceType.PLANT_WORKFORCE,
                    EmergencyAgency: EmergencyAgencyType.NONE,
                    EmergencyRole: EmergencyUnitRole.NONE,
                    HomeStation: "On-Site Maintenance Bay (Admin HQ)",
                    BaseEtaMin: 10,
                    IsRemoteMutualAid: false,
                    WeatherWindLimitMps: 24.0,
                    Status: CrewOperationalStatus.NOMINAL,
                    FatiguePct: Math.Clamp(spec.InitialStaminaPct, 0.0, 100.0),
                    CooldownTicksRemaining: 0,
                    UnitCode: unitCode,
                    ExperienceTier: spec.Tier,
                    ReadinessStage: CrewExperiencePolicy.ComputeReadinessStage(spec.Tier, 0.0),
                    HourlyPayrollUsd: CrewExperiencePolicy.ComputeScaledHourlyPayrollUsd(spec.Tier, map.EconomyProfile.CrewPayrollMultiplier)));
            }
        }
        else if (!isFromScratch)
        {
            foreach (var c in rawRoster.Where(static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE))
            {
                initialPlantCrews.Add(c with
                {
                    ExperienceTier = CrewExperienceTier.WIND_TECH_2,
                    ReadinessStage = CrewExperiencePolicy.ComputeReadinessStage(CrewExperienceTier.WIND_TECH_2, 0.0),
                    HourlyPayrollUsd = CrewExperiencePolicy.ComputeScaledHourlyPayrollUsd(CrewExperienceTier.WIND_TECH_2, map.EconomyProfile.CrewPayrollMultiplier)
                });
            }
        }

        IReadOnlyList<CrewUnitState> initialRoster = initialPlantCrews.Concat(nonPlantRoster).ToList();
        int starterPlantCrews = initialPlantCrews.Count;

        var initialAssets = isFromScratch
            ? new List<ElectricalAssetState>()
            : DispatchPricingPolicy.CreateDefaultElectricalAssets()
                .Where(a => !string.Equals(a.AssetId, "FDR-001", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(a.AssetId, "FDR-002", StringComparison.OrdinalIgnoreCase))
                .ToList();
        if (!isFromScratch)
        {
            foreach (string feederId in turbines.Select(static t => t.FeederId).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(static f => f, StringComparer.OrdinalIgnoreCase))
            {
                if (!initialAssets.Any(a => string.Equals(a.AssetId, feederId, StringComparison.OrdinalIgnoreCase)))
                {
                    string display = string.Equals(feederId, "FDR-001", StringComparison.OrdinalIgnoreCase)
                        ? "MV Collector Feeder A (South Line)"
                        : (string.Equals(feederId, "FDR-002", StringComparison.OrdinalIgnoreCase)
                            ? "MV Collector Feeder B (North Line)"
                            : $"MV Collector Feeder {feederId} (34.5 kV)");
                    initialAssets.Add(new ElectricalAssetState(
                        AssetId: feederId,
                        DisplayName: display,
                        VoltageClass: "34.5 kV AC",
                        LinkedFeederOrScope: feederId));
                }
            }
        }

        var market = map.SafeMarketProfile;

        double startBessPowerMw;
        double startBessCapMwh;
        double startBessSocPct;
        double startBessSohPct;
        List<BessRackTelemetry> initialRacks;

        var starterSlots = isFromScratch
            ? new List<BessExpansionSlotPreset>()
            : map.SafeBessExpansionSlots.Where(static s => s.IsStarterRack).OrderBy(static s => s.SlotIndex).ToList();

        if (isFromScratch)
        {
            initialRacks = new List<BessRackTelemetry>();
            startBessPowerMw = 0.0;
            startBessCapMwh = 0.0;
            startBessSocPct = 0.0;
            startBessSohPct = 100.0;
        }
        else if (starterSlots.Count > 0)
        {
            double initSoc = Math.Clamp(map.StartingBessConfig.InitialSocPct, 0.0, 100.0);
            double baseTemp = Math.Clamp(map.EnvironmentProfile.BaselineAmbientTempC + 10.5, 19.0, 29.0);
            initialRacks = new List<BessRackTelemetry>(starterSlots.Count);
            foreach (var slot in starterSlots)
            {
                var inferred = BessModelPreset.InferLegacySpecs(slot.NominalCapacityKwh);
                BessModelPreset? slotModel = null;
                if (!string.IsNullOrWhiteSpace(slot.DefaultModelId) && bundle.SafeBessModels.TryGetValue(slot.DefaultModelId, out var foundModel))
                {
                    slotModel = foundModel;
                }
                string modelId = slotModel?.ModelId ?? slot.DefaultModelId ?? inferred.ModelId;
                double rte = slotModel?.RoundTripEfficiencyRatio ?? inferred.Rte;
                double cycleWear = slotModel?.CycleWearMultiplier ?? inferred.CycleWear;
                double effKwh = BessRackTelemetry.ComputeEffectiveCapacityKwh(slot.NominalCapacityKwh, slot.InitialCellHealthPct);
                double storedKwh = Math.Round(effKwh * (initSoc / 100.0), 1);
                double eqCycles = Math.Round((100.0 - Math.Clamp(slot.InitialCellHealthPct, 0.0, 100.0)) / 100.0 * BessRackTelemetry.FullLifeThermalCycles, 1);
                double capex = slotModel is not null
                    ? ExpansionPricingPolicy.ComputeBessModelCapexUsd(slotModel, map)
                    : ExpansionPricingPolicy.ComputeBessRackCapexUsd(slot, map);
                double rackTemp = Math.Round(baseTemp + ((slot.SlotIndex % 3) * 0.4), 1);
                double rackVolt = Math.Round(1260.0 + (initSoc * 1.15), 1);
                initialRacks.Add(new BessRackTelemetry(
                    RackId: slot.RackId,
                    MinCellMv: Math.Round(3240.0 + (initSoc * 0.9), 1),
                    MaxCellMv: Math.Round(3250.0 + (initSoc * 0.9) + ((100.0 - slot.InitialCellHealthPct) * 0.25), 1),
                    DeltaCellMv: Math.Round(10.0 + ((100.0 - slot.InitialCellHealthPct) * 0.25), 1),
                    MinTempC: Math.Round(rackTemp - 1.2, 1),
                    MaxTempC: Math.Round(rackTemp + 1.2, 1),
                    SlotIndex: slot.SlotIndex,
                    NominalPowerMw: slot.NominalPowerMw,
                    NominalCapacityKwh: slot.NominalCapacityKwh,
                    EffectiveCapacityKwh: effKwh,
                    StoredEnergyKwh: storedKwh,
                    RackSocPct: initSoc,
                    RackVoltageV: rackVolt,
                    RackTempC: rackTemp,
                    RestingBaselineTempC: Math.Round(baseTemp, 1),
                    ChargeCurrentA: 0.0,
                    DischargeCurrentA: 0.0,
                    DcAcInverterTempC: Math.Round(baseTemp + 8.0, 1),
                    AcDcChargerTempC: Math.Round(baseTemp + 7.0, 1),
                    CellHealthPct: slot.InitialCellHealthPct,
                    EquivalentChargeCycles: eqCycles,
                    CoolantFlowPct: 100.0,
                    IsEolIsolated: slot.InitialCellHealthPct <= 0.0,
                    InitialCapexUsd: capex,
                    CellHealthWarnRaised: slot.InitialCellHealthPct <= BessRackTelemetry.CellHealthWarningThresholdPct,
                    CellHealthEolRaised: slot.InitialCellHealthPct <= 0.0,
                    ModelId: modelId,
                    RoundTripEfficiencyRatio: rte,
                    CycleWearMultiplier: cycleWear));
            }

            startBessPowerMw = Math.Round(initialRacks.Sum(static r => r.NominalPowerMw), 2);
            double totalEffKwh = initialRacks.Sum(static r => r.EffectiveCapacityKwh);
            startBessCapMwh = Math.Round(totalEffKwh / 1000.0, 2);
            startBessSocPct = initSoc;
            startBessSohPct = Math.Round(initialRacks.Average(static r => r.CellHealthPct), 2);
        }
        else
        {
            initialRacks = PlantBessSubstationTelemetry.DefaultRacks.ToList();
            startBessPowerMw = Math.Max(0.0, map.StartingBessConfig.RatedPowerMw);
            startBessCapMwh = Math.Max(0.0, map.StartingBessConfig.CapacityMwh);
            startBessSocPct = startBessCapMwh <= 0.01 ? 0.0 : map.StartingBessConfig.InitialSocPct;
            startBessSohPct = map.StartingBessConfig.InitialSohPct;
        }

        if (!isFromScratch && startBessCapMwh <= 0.01)
        {
            initialAssets.RemoveAll(static a =>
                string.Equals(a.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase)
                || string.Equals(a.AssetId, "BES-AUX", StringComparison.OrdinalIgnoreCase));
        }

        double initSysCapKwh = Math.Round(initialRacks.Sum(static r => r.EffectiveCapacityKwh), 1);
        double initSysStoredKwh = Math.Round(initialRacks.Sum(static r => r.StoredEnergyKwh), 1);
        double initSysAvgVoltV = initialRacks.Count > 0 ? Math.Round(initialRacks.Average(static r => r.RackVoltageV), 1) : 0.0;
        double initDieselFuelPct = isFromScratch ? 0.0 : Math.Clamp(map.StartingDieselFuelPct, 0.0, 100.0);
        var dieselInit = preSampledDiesel
            ?? SampleInitialDieselState(isFromScratch, isAgedLegacy, startupProfile?.DieselGenerator, startupRng);
        double initDieselServiceHours = dieselInit.ServiceHours;
        double initDieselHours = dieselInit.TotalHours;
        int initDieselLastTestDay = dieselInit.LastTestDay;
        double initDieselStarterBattV = dieselInit.StarterBatteryVoltageV;
        double initDieselLifespanPct = dieselInit.LifespanPct;
        double initDieselHealthPct = dieselInit.HealthPct;
        double initDieselTempC = Math.Round(Math.Max(18.0, initialAmbientTempC + 4.0), 1);
        var initialSubTel = PlantBessSubstationTelemetry.Default with
        {
            BessRacks = initialRacks,
            BessBankDcVoltageV = initSysAvgVoltV,
            BessBankDcCurrentA = 0.0,
            DieselTempC = initDieselTempC,
            DieselOilPressureBar = 0.0,
            DieselRunState = 0
        };

        bool isTexasStarter = string.Equals(map.MapId, DefaultMapId, StringComparison.OrdinalIgnoreCase)
            && !isFromScratch
            && startBessCapMwh > 0.01;
        var initialBessMode = isTexasStarter ? BessPcsMode.AUTO_PLANT_BALANCE : BessPcsMode.IDLE;
        var initialEmsRules = isTexasStarter
            ? BessEmsRules.Default with { AutoArbitrageEnabled = true }
            : BessEmsRules.Default;

        var plant = new PlantBessGridState(
            SchemaVersion: "0.1.0",
            Tick: 0,
            PlantPosture: PlantPosture.NORMAL_AUTO_DISPATCH,
            AuxBusSource: isFromScratch ? AuxBusSource.DE_ENERGIZED : AuxBusSource.GRID_STATION_SERVICE,
            BessPcsMode: initialBessMode,
            BessSocPct: startBessSocPct,
            BessSohPct: startBessSohPct,
            PoiExportMw: 0.0,
            SpotPriceUsdPerMwh: map.EconomyProfile.BaseWholesalePriceUsdPerMwh,
            CashBalanceUsd: map.StartingCashUsd,
            TickRevenueUsd: 0.0,
            TickOpexUsd: 0.0,
            UpsChargePct: isFromScratch ? 0.0 : 100.0,
            IsUpsBuilt: !isFromScratch,
            IsAtsBuilt: !isFromScratch,
            IsDieselBuilt: !isFromScratch,
            UpsOperatingMode: isFromScratch ? AuxUnitOperatingMode.IDLE_OFF : AuxUnitOperatingMode.AUTO_STANDBY,
            DieselOperatingMode: isFromScratch ? AuxUnitOperatingMode.IDLE_OFF : AuxUnitOperatingMode.AUTO_STANDBY,
            AtsTransferMode: AtsTransferMode.AUTO,
            UpsOutputVoltageV: isFromScratch ? 0.0 : 125.0,
            DieselOutputVoltageV: 0.0,
            AtsBusVoltageV: isFromScratch ? 0.0 : 480.0,
            InstalledPlantUpgrades: (isFromScratch
                ? Array.Empty<string>()
                : ["BUILD_UPS_001", "BUILD_ATS_001", "BUILD_GEN_001"])
                .Concat(map.SafeStartingInstalledUpgrades.Where(static u => !string.IsNullOrWhiteSpace(u)).Select(static u => u.Trim().ToUpperInvariant()))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList(),
            ElectricalAssets: initialAssets,
            BessSubstationTelemetry: initialSubTel,
            BessRatedPowerMw: startBessPowerMw,
            BessCapacityMwh: startBessCapMwh,
            EmsArbitrageRules: initialEmsRules,
            DieselFuelReservePct: initDieselFuelPct,
            SubstationTier: initialSubstationTier,
            MaxExportMw: market.TransmissionLineCapMw,
            EffectivePoiCapMw: market.TransmissionLineCapMw,
            BessContainerCount: initialRacks.Count,
            BessUnitEnergyMwh: initialRacks.Count > 0 ? Math.Round(initialRacks[0].NominalCapacityKwh / 1000.0, 2) : BessSizingCatalog.DefaultUnitEnergyMwh,
            BessFootprintAcres: BessSizingCatalog.ComputeFootprintAcres(startBessPowerMw, startBessCapMwh),
            BessUseCaseProfile: BessSizingCatalog.ClassifyUseCase(startBessPowerMw, startBessCapMwh),
            TransmissionCongestionCapMw: market.TransmissionLineCapMw,
            PpaShareRatio: market.PpaShareRatio,
            PpaPriceUsdPerMwh: market.PpaPriceUsdPerMwh,
            PoiRampRateLimitMwPerMin: market.PoiRampRateLimitMwPerMin,
            SystemCapacityKwh: initSysCapKwh,
            SystemStoredEnergyKwh: initSysStoredKwh,
            SystemChargeCurrentA: 0.0,
            SystemDischargeCurrentA: 0.0,
            SystemAvgVoltageV: initSysAvgVoltV,
            DieselTankCapacityGal: DispatchPricingPolicy.DieselTankCapacityGal,
            DieselTotalRuntimeHours: initDieselHours,
            DieselHoursSinceLastService: initDieselServiceHours,
            DieselLastTestDay: initDieselLastTestDay,
            DieselLastTestMinuteOfDay: 360,
            DieselFailedToStartLocked: false,
            DieselTestRunTicksRemaining: 0,
            DieselStarterBatteryVoltageV: initDieselStarterBattV,
            ContractsState: ContractsState.Empty);

        double initAvgStamina = initialPlantCrews.Count > 0
            ? Math.Round(initialPlantCrews.Average(static c => c.FatiguePct), 1)
            : 100.0;
        var work = new WorkEmergencyState(
            SchemaVersion: "0.2.0",
            Tick: 0,
            CrewFatiguePct: initAvgStamina,
            AvailableCrewSlots: starterPlantCrews,
            ActiveWorkOrderCount: 0,
            ActiveEmergencyDispatchCount: 0,
            WorkOrders: Array.Empty<WorkOrderRecord>(),
            CrewRoster: initialRoster,
            MaxHireablePlantCrews: initialMaxPlantCrews,
            OpenPositionPostings: Array.Empty<OpenPositionPosting>());

        var chaos = new ChaosInternalState(
            SchemaVersion: "0.3.0",
            Tick: 0,
            VisibilityClassification: "INTERNAL_ONLY",
            CalmStreakTicks: 0,
            CurrentStressScore: 0.0,
            MaxAllowedStressScore: 10.0,
            CooldownTicksRemaining: 0,
            ActiveHiddenRootCauseIds: Array.Empty<string>(),
            ActiveHiddenRootCauses: Array.Empty<ActiveHiddenRootCause>(),
            HiddenProperties: Array.Empty<HiddenPropertyRecord>(),
            PublicSentimentScore: 100.0,
            EventTrackers: Array.Empty<EventRuntimeTracker>(),
            WrenchHistory: Array.Empty<WrenchHistoryRecord>());

        var initialTurbinesInternal = new Dictionary<string, TurbineInternalState>(turbines.Count, StringComparer.OrdinalIgnoreCase);
        for (int ti = 0; ti < turbines.Count; ti++)
        {
            var t = turbines[ti];
            if (isAgedLegacy)
            {
                bool isDD = t.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS;
                double offset = ((ti * 7) % 19);
                initialTurbinesInternal[t.TurbineId] = new TurbineInternalState(
                    MainBearingWearPct: Math.Round(22.0 + offset, 1),
                    GearboxBearingWearPct: isDD ? 0.0 : Math.Round(26.0 + offset, 1),
                    GeneratorBearingWearPct: Math.Round(20.0 + (offset * 0.85), 1),
                    PitchBearingWearPct: Math.Round(18.0 + (offset * 0.75), 1),
                    YawBearingWearPct: Math.Round(14.0 + (offset * 0.6), 1));
            }
            else
            {
                initialTurbinesInternal[t.TurbineId] = TurbineInternalState.Default;
            }
        }

        var initialCrewBurnout = new Dictionary<string, CrewBurnoutInternalState>(StringComparer.OrdinalIgnoreCase);
        var initialCrewExperience = new Dictionary<string, CrewExperienceInternalState>(StringComparer.OrdinalIgnoreCase);
        foreach (var crew in initialRoster)
        {
            if (crew.ResourceType != DispatchResourceType.PLANT_WORKFORCE || crew.IsRemoteMutualAid)
            {
                continue;
            }

            double burnoutPct = 0.0;
            if (map.StartingPlantCrews is not null)
            {
                var presetMatch = map.StartingPlantCrews.FirstOrDefault(p =>
                    string.Equals(p.UnitCode, crew.EffectiveUnitCode, StringComparison.OrdinalIgnoreCase));
                if (presetMatch is not null)
                {
                    burnoutPct = presetMatch.InitialBurnoutPct;
                }
            }
            if (initialCrewBurnoutOverrides is not null)
            {
                if (initialCrewBurnoutOverrides.TryGetValue(crew.CrewId, out double direct))
                {
                    burnoutPct = direct;
                }
                else
                {
                    foreach (var kv in initialCrewBurnoutOverrides)
                    {
                        if (string.Equals(kv.Key, crew.CrewId, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(kv.Key, crew.EffectiveUnitCode, StringComparison.OrdinalIgnoreCase))
                        {
                            burnoutPct = kv.Value;
                            break;
                        }
                    }
                }
            }

            initialCrewBurnout[crew.CrewId] = new CrewBurnoutInternalState(
                BurnoutPct: Math.Clamp(burnoutPct, 0.0, 100.0),
                BurnoutWarningEmitted: false,
                LastResignationRollDay: 1);
            initialCrewExperience[crew.CrewId] = CrewExperienceInternalState.Default;
        }

        var domainInternal = new DomainInternalState(
            SchemaVersion: "0.6.0",
            Tick: 0,
            VisibilityClassification: "INTERNAL_ONLY",
            Weather: WeatherInternalState.Default,
            PlantBessGrid: new PlantBessGridInternalState(
                DieselHealthPct: initDieselHealthPct,
                DieselLifespanPct: initDieselLifespanPct),
            Turbines: initialTurbinesInternal,
            WorkEmergency: new WorkEmergencyInternalState(initialCrewBurnout, initialCrewExperience));

        return new SimulationWorldState(0, weather, fleet, plant, work, chaos, domainInternal);
    }

    public static string LocateDataDirectory(string? startDirectory = null)
    {
        var dir = new DirectoryInfo(startDirectory ?? AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "data");
            if (Directory.Exists(candidate) && Directory.Exists(Path.Combine(candidate, "maps")))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Unable to locate WindPark 'data/maps' directory from application base path.");
    }

    private static double NormalizeRoundedCompassDeg(double deg)
    {
        double m = deg % 360.0;
        if (m < 0.0) m += 360.0;
        double rounded = Math.Round(m, 1);
        return rounded >= 360.0 ? 0.0 : rounded;
    }

    private static double SampleRange(StartupNumericRange range, ISeededRng rng)
    {
        double lo = Math.Min(range.Min, range.Max);
        double hi = Math.Max(range.Min, range.Max);
        return hi <= lo ? lo : rng.NextRange(lo, hi);
    }

    private static int SampleIntRange(StartupIntRange range, ISeededRng rng)
    {
        int lo = Math.Min(range.Min, range.Max);
        int hi = Math.Max(range.Min, range.Max);
        if (hi <= lo) return lo;
        return lo + (int)Math.Floor(rng.NextUnitDouble() * ((hi - lo) + 1));
    }

    private readonly record struct InitialDieselStartupState(
        double ServiceHours,
        double TotalHours,
        int TestAgeDays,
        int LastTestDay,
        double StarterBatteryVoltageV,
        double LifespanPct,
        double HealthPct);

    private static InitialDieselStartupState SampleInitialDieselState(
        bool isFromScratch,
        bool isAgedLegacy,
        StartupDieselConditionProfile? dieselProfile,
        ISeededRng startupRng)
    {
        double serviceHours = isFromScratch
            ? 0.0
            : (dieselProfile?.HoursSinceServiceRange is { } svcR
                ? Math.Round(SampleRange(svcR, startupRng), 1)
                : 0.0);
        double totalHours = isFromScratch
            ? 0.0
            : Math.Max(
                serviceHours,
                dieselProfile?.TotalRuntimeHoursRange is { } totR
                    ? Math.Round(SampleRange(totR, startupRng), 1)
                    : (isAgedLegacy ? 142.0 : 12.0));
        int testAgeDays = isFromScratch
            ? 0
            : (dieselProfile?.LastTestAgeDaysRange is { } testR
                ? Math.Max(0, SampleIntRange(testR, startupRng))
                : 0);
        int lastTestDay = 1 - testAgeDays;
        double starterBattV = isFromScratch
            ? DispatchPricingPolicy.DieselStarterBatteryNominalV
            : (dieselProfile?.StarterBatteryVoltageRange is { } battR
                ? Math.Round(Math.Clamp(SampleRange(battR, startupRng), 18.0, DispatchPricingPolicy.DieselStarterBatteryFullChargeV), 2)
                : DispatchPricingPolicy.DieselStarterBatteryNominalV);
        double lifespanPct = isFromScratch
            ? 100.0
            : (dieselProfile?.LifespanPctRange is { } lifeR
                ? Math.Round(Math.Clamp(SampleRange(lifeR, startupRng), 5.0, 100.0), 1)
                : 100.0);
        double healthPct = isFromScratch
            ? 100.0
            : Math.Max(0.0, Math.Round(100.0 * (1.0 - (serviceHours / DispatchPricingPolicy.DieselServiceIntervalHours)), 2));

        return new InitialDieselStartupState(serviceHours, totalHours, testAgeDays, lastTestDay, starterBattV, lifespanPct, healthPct);
    }

    private static HashSet<(int TurbineIndex, string SlotKey)> BuildBudgetedOverdueSlots(
        LoadedMapBundle bundle,
        int fleetOverdueBudget,
        ISeededRng rng)
    {
        var selected = new HashSet<(int TurbineIndex, string SlotKey)>();
        if (fleetOverdueBudget <= 0 || bundle.Map.TurbinePlacements.Count == 0)
        {
            return selected;
        }

        var candidates = new List<(int TurbineIndex, string SlotKey, double Score)>();
        for (int i = 0; i < bundle.Map.TurbinePlacements.Count; i++)
        {
            var placement = bundle.Map.TurbinePlacements[i];
            var model = bundle.TurbineModels[placement.ModelId];
            var caps = model.EffectiveCapabilities;
            var suOv = placement.StartupConditionOverrides;

            double compWeight = suOv?.ComplianceOverdueProbability is { } cp
                ? (cp <= 0.0 ? 0.0 : Math.Max(0.1, cp))
                : 1.0;
            double equipWeight = suOv?.InspectionAgeRatioMultiplier ?? 1.0;

            void AddSlot(string slotKey, double weight)
            {
                if (weight <= 0.0) return;
                candidates.Add((i, slotKey, rng.NextUnitDouble() * weight));
            }

            AddSlot("compliance", compWeight);
            AddSlot("yawBrake", equipWeight);
            AddSlot("pitchExercise", equipWeight);
            if (model.Archetype != DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS)
            {
                AddSlot("gearboxOil", equipWeight);
            }
            if (caps.HasBladeHeaterSystem)
            {
                AddSlot("bladeHeater", equipWeight);
            }
            if (caps.NacelleCoolingType == NacelleCoolingType.ACTIVE_HVAC_CHILLER)
            {
                AddSlot("hvac", equipWeight);
            }
            if (caps.HasYawBackupBattery)
            {
                AddSlot("yawBattery", equipWeight);
            }
        }

        var ordered = candidates.OrderByDescending(static c => c.Score).ToList();
        var usedTurbines = new HashSet<int>();

        // Pass 1: spread overdue items across distinct turbines first for realistic fleet diversity.
        foreach (var c in ordered)
        {
            if (selected.Count >= fleetOverdueBudget) break;
            if (usedTurbines.Add(c.TurbineIndex))
            {
                selected.Add((c.TurbineIndex, c.SlotKey));
            }
        }

        // Pass 2: if budget exceeds distinct eligible turbines, fill remaining slots.
        if (selected.Count < fleetOverdueBudget)
        {
            foreach (var c in ordered)
            {
                if (selected.Count >= fleetOverdueBudget) break;
                selected.Add((c.TurbineIndex, c.SlotKey));
            }
        }

        return selected;
    }

    private static int SamplePreTakeoverLastDay(
        int cycleDays,
        StartupNumericRange? ratioRange,
        StartupEquipmentInspectionsProfile? profile,
        double unitMultiplier,
        ISeededRng rng,
        int fallbackDaysAgo,
        bool budgetMode = false,
        bool isBudgetedOverdue = false)
    {
        if (budgetMode && isBudgetedOverdue)
        {
            double maxExtra = Math.Max(0.08, profile?.OverdueMaxExtraRatio ?? 0.25);
            double extraRatio = rng.NextRange(0.04, maxExtra);
            int overdueDaysAgo = cycleDays + Math.Max(1, (int)Math.Round(cycleDays * extraRatio));
            return 1 - overdueDaysAgo;
        }

        if (ratioRange is null)
        {
            return 1 - fallbackDaysAgo;
        }

        double ratio = SampleRange(ratioRange, rng) * Math.Clamp(unitMultiplier, 0.1, 2.0);
        if (budgetMode)
        {
            double clamped = Math.Clamp(ratio, 0.0, 0.94);
            int maxNonOverdueDaysAgo = Math.Max(0, cycleDays - 2);
            int daysAgoNonOverdue = Math.Clamp((int)Math.Round(cycleDays * clamped), 0, maxNonOverdueDaysAgo);
            return 1 - daysAgoNonOverdue;
        }

        if (profile is not null && profile.OverdueProbability > 0.0 && profile.OverdueMaxExtraRatio > 0.0 && rng.NextUnitDouble() < profile.OverdueProbability)
        {
            ratio = Math.Max(ratio, 1.0 + (rng.NextUnitDouble() * profile.OverdueMaxExtraRatio));
        }

        int daysAgo = Math.Max(0, (int)Math.Round(cycleDays * Math.Clamp(ratio, 0.0, 2.2)));
        if ((profile is null || profile.OverdueProbability <= 0.0) && daysAgo > Math.Max(0, cycleDays - 2))
        {
            daysAgo = Math.Max(0, cycleDays - 2);
        }

        return 1 - daysAgo;
    }

    private static double[] ComputeInitialCableTwistsForFleet(
        MapPreset map,
        StartupCableTwistProfile? profile,
        ISeededRng rng)
    {
        int count = map.TurbinePlacements.Count;
        var result = new double[count];
        if (count == 0)
        {
            return result;
        }

        if (profile is null)
        {
            for (int i = 0; i < count; i++)
            {
                result[i] = ComputeInitialCableTwistTurns(map.MapId, i);
            }
            return result;
        }

        var normalRange = profile.NormalAbsTurnsRange ?? new StartupNumericRange(0.25, 1.85);
        var urgentRange = profile.UrgentAbsTurnsRange ?? new StartupNumericRange(2.25, 2.65);

        int urgentCount = 0;
        if (profile.UrgentCountRange is { } uCountRange)
        {
            urgentCount = Math.Clamp(SampleIntRange(uCountRange, rng), 0, count);
        }

        // Order eligible units randomly, biasing toward units with higher per-unit urgent probability overrides.
        var weighted = new List<(int Index, double Score)>(count);
        for (int i = 0; i < count; i++)
        {
            double weight = map.TurbinePlacements[i].StartupConditionOverrides?.CableTwistUrgentProbability
                ?? profile.UrgentProbabilityPerUnit
                ?? 1.0;
            double score = weight <= 0.0 ? -1.0 : rng.NextUnitDouble() * weight;
            weighted.Add((i, score));
        }

        var urgentIndices = new HashSet<int>();
        foreach (var candidate in weighted.Where(static w => w.Score >= 0.0).OrderByDescending(static w => w.Score))
        {
            if (urgentIndices.Count >= urgentCount) break;
            urgentIndices.Add(candidate.Index);
        }

        for (int i = 0; i < count; i++)
        {
            var suOv = map.TurbinePlacements[i].StartupConditionOverrides;
            double mag;
            if (urgentIndices.Contains(i))
            {
                mag = SampleRange(urgentRange, rng);
            }
            else if (suOv?.CableTwistAbsRange is { } unitRange)
            {
                mag = SampleRange(unitRange, rng);
            }
            else
            {
                mag = SampleRange(normalRange, rng);
            }

            double sign = rng.NextUnitDouble() < 0.5 ? -1.0 : 1.0;
            result[i] = Math.Round(Math.Clamp(mag * sign, -2.75, 2.75), 2);
        }

        // Guarantee mixed CW/CCW cable twist directions across multi-unit fleets so fields feel natural.
        if (count >= 2 && (result.All(static t => t >= 0.0) || result.All(static t => t <= 0.0)))
        {
            int flipIdx = Enumerable.Range(0, count).FirstOrDefault(i => !urgentIndices.Contains(i), count - 1);
            result[flipIdx] = -result[flipIdx];
            if (Math.Abs(result[flipIdx]) < 0.05)
            {
                result[flipIdx] = result.Any(static t => t > 0.0) ? -0.35 : 0.35;
            }
        }

        return result;
    }

    private static (int LastDay, int NextDueDay)[] ComputeInitialComplianceForFleet(
        MapPreset map,
        StartupComplianceProfile? profile,
        ISeededRng rng,
        HashSet<(int TurbineIndex, string SlotKey)>? budgetedOverdueSlots = null)
    {
        int count = map.TurbinePlacements.Count;
        var result = new (int LastDay, int NextDueDay)[count];
        if (count == 0)
        {
            return result;
        }

        if (profile is null)
        {
            for (int i = 0; i < count; i++)
            {
                result[i] = ((i % 6) == 5 ? 1 : 0, Math.Min(31, 5 + ((i % 6) * 5)));
            }
            return result;
        }

        var dueRange = profile.DueDayRange ?? new StartupIntRange(10, 30);
        var overdueDaysRange = profile.OverdueDaysRange ?? new StartupIntRange(1, 5);
        var dueSoonRange = profile.ScriptedDueSoonDayRange ?? new StartupIntRange(4, 6);
        int dueSoonCount = Math.Clamp(profile.ScriptedDueSoonCount, 0, count);
        bool budgetMode = budgetedOverdueSlots is not null;

        var shuffled = Enumerable.Range(0, count).ToList();
        for (int i = shuffled.Count - 1; i > 0; i--)
        {
            int j = (int)Math.Floor(rng.NextUnitDouble() * (i + 1));
            (shuffled[i], shuffled[j]) = (shuffled[j], shuffled[i]);
        }

        var dueSoonIndices = new HashSet<int>(shuffled.Take(dueSoonCount));
        for (int i = 0; i < count; i++)
        {
            var suOv = map.TurbinePlacements[i].StartupConditionOverrides;
            int nextDue;
            if (budgetMode && budgetedOverdueSlots!.Contains((i, "compliance")))
            {
                int overdueDays = Math.Max(1, SampleIntRange(overdueDaysRange, rng));
                nextDue = 1 - overdueDays;
            }
            else if (dueSoonIndices.Contains(i))
            {
                nextDue = Math.Max(budgetMode ? 2 : 1, SampleIntRange(dueSoonRange, rng));
            }
            else if (budgetMode)
            {
                var effectiveRange = suOv?.ComplianceDueDayRange ?? dueRange;
                nextDue = Math.Max(2, SampleIntRange(effectiveRange, rng));
            }
            else
            {
                double overdueProb = suOv?.ComplianceOverdueProbability ?? profile.OverdueProbability;
                if (overdueProb > 0.0 && rng.NextUnitDouble() < overdueProb)
                {
                    int overdueDays = Math.Max(1, SampleIntRange(overdueDaysRange, rng));
                    nextDue = 1 - overdueDays;
                }
                else
                {
                    var effectiveRange = suOv?.ComplianceDueDayRange ?? dueRange;
                    nextDue = SampleIntRange(effectiveRange, rng);
                }
            }

            // Encode pre-takeover date directly (avoiding sentinel 0 which means "Never").
            int lastDay = nextDue - 30;
            if (lastDay == 0) lastDay = -1;
            result[i] = (lastDay, nextDue);
        }

        return result;
    }

    private static double ComputeInitialCableTwistTurns(string mapId, int turbineIndex)
    {
        // Physically grounded per-map initial cable twist profiles scaled to local wind dynamics,
        // turbulence intensity, and difficulty. California Legacy (Extreme, 18 units) includes 3 aging
        // units already in YAW-202 warning range (+/-2.30..2.40); all other pre-built maps stay safely
        // below +/-2.20 at tick 0. Newly constructed/repowered turbines always hand over at 0.00 turns.
        ReadOnlySpan<double> profile = mapId.ToLowerInvariant() switch
        {
            "texas-high-plains" => [1.45, -1.10, 0.85, 1.75, -0.70, 1.25],
            "nebraska-great-plains" => [0.95, -1.35, 1.60, -0.55, 1.15, -1.70],
            "virginia-atlantic-offshore" => [0.75, -1.05, 1.30, -0.60],
            "michigan-upper-peninsula" => [1.55, -1.85, 1.20, -1.40, 1.95, -0.90],
            "utah-redrock-canyon" => [1.90, -1.65, 2.05, -1.30],
            "colorado-front-range" => [2.05, -1.95, 1.60, -2.10],
            "california-coastal-basin" => [1.35, -1.70, 2.35, -0.95, 1.85, -1.25, 0.85, -2.40, 1.60, -1.95, 2.10, -1.10, 1.45, -1.80, 2.30, -0.90, 1.75, -2.05],
            "nevada-mojave-desert" => [0.0],
            _ => [0.90, -0.75, 1.15, -0.60, 1.30, -1.05]
        };

        return profile[turbineIndex % profile.Length];
    }

    private static T Deserialize<T>(string filePath)
    {
        string json = File.ReadAllText(filePath);
        return JsonSerializer.Deserialize<T>(json, JsonOptions)
            ?? throw new InvalidOperationException($"Failed to deserialize preset file '{filePath}'.");
    }
}
