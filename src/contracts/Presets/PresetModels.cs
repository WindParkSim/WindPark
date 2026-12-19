using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;

namespace WindPark.Contracts.Presets;

public sealed record PowerCurvePoint(double WindSpeedMps, double PowerMw);

public sealed record TurbineModelPreset(
    string SchemaVersion,
    string ModelId,
    string DisplayName,
    string? OemReferenceClass,
    DrivetrainArchetype Archetype,
    double RatedPowerMw,
    double RotorDiameterM,
    double HubHeightM,
    double CutInWindSpeedMps,
    double RatedWindSpeedMps,
    double CutOutWindSpeedMps,
    double ReCutInWindSpeedMps,
    double CapexUsd,
    double BaseAnnualOpexUsd,
    IReadOnlyList<string> EnabledSubsystems,
    IReadOnlyList<PowerCurvePoint> PowerCurvePoints,
    string SiteAccessMode = "ONSHORE",
    string SizeClass = "STANDARD_UTILITY",
    int RequiredSubstationTier = 1,
    double RepowerFoundationSpeedMultiplier = 0.5)
{
    public bool IsMegaClass =>
        string.Equals(SizeClass, "MEGA_CLASS", StringComparison.OrdinalIgnoreCase)
        || RequiredSubstationTier >= 4;

    public string FormatSizeClassLabel() => SizeClass.ToUpperInvariant() switch
    {
        "COMPACT_STARTER" => "COMPACT STARTER",
        "HEAVY_UTILITY" => "HEAVY UTILITY",
        "MEGA_CLASS" => "MEGA-CLASS (TIER 4)",
        _ => "STANDARD UTILITY"
    };
    public double InterpolatePowerMw(double windSpeedMps)
    {
        if (windSpeedMps < CutInWindSpeedMps || windSpeedMps >= CutOutWindSpeedMps || PowerCurvePoints.Count == 0)
        {
            return 0.0;
        }

        if (windSpeedMps <= PowerCurvePoints[0].WindSpeedMps)
        {
            return PowerCurvePoints[0].PowerMw;
        }

        for (int i = 1; i < PowerCurvePoints.Count; i++)
        {
            var prev = PowerCurvePoints[i - 1];
            var next = PowerCurvePoints[i];
            if (windSpeedMps <= next.WindSpeedMps)
            {
                double span = next.WindSpeedMps - prev.WindSpeedMps;
                if (span <= 0.0)
                {
                    return next.PowerMw;
                }

                double ratio = (windSpeedMps - prev.WindSpeedMps) / span;
                return prev.PowerMw + (ratio * (next.PowerMw - prev.PowerMw));
            }
        }

        return 0.0;
    }
}

public sealed record EventTriggerConditions(
    double? MinPrecipitationMmph = null,
    double? MinWindSpeedMps = null,
    double? MinAmbientTempC = null,
    double? MaxAmbientTempC = null,
    double? MaxSealIntegrityPct = null,
    int? IngressDelayTicks = null,
    double? MoistureSensorThresholdMmph = null);

public sealed record EventHiddenRootCause(string Subsystem, string InternalSummary);

public sealed record EventSurfaceSymptom(
    string Subsystem,
    string AlarmCode,
    AlarmSeverity Severity,
    string ScadaAlarmText,
    bool ForcesTurbineTrip,
    bool ClearedByControllerReboot);

public sealed record EventResolutionCriteria(
    string RequiredWorkOrderSubsystem,
    string RequiredWorkType,
    bool InspectionRevealsRootCause);

public sealed record EventTriggerSpec(
    string TriggerKind,
    string SourceTag,
    double BaseDailyProbability,
    string MapModifierKey,
    string ConditionSummary);

public sealed record EventOtHierarchyMapping(
    IReadOnlyList<string> Tier2HostTargets,
    IReadOnlyList<string> Tier3Controllers,
    IReadOnlyList<string> Tier4Sensors,
    IReadOnlyList<string> NonSensorOperationalSignals);

/// <summary>
/// Canonical Event definition validated by schemas/presets/event.schema.json (BL-046).
/// </summary>
public sealed record EventDefinition(
    string SchemaVersion,
    string EventId,
    string DisplayName,
    string Description,
    string Category,
    string Structure,
    string Scope,
    IReadOnlyList<string> EligibleMaps,
    IReadOnlyList<string> ExcludedMaps,
    double StressWeight,
    string ZoneScope,
    string RetriggerPolicy,
    int CooldownGameDays,
    IReadOnlyList<EventTriggerSpec> Triggers,
    IReadOnlyList<string> ChainsFrom,
    IReadOnlyList<string> ChainsTo,
    EventHiddenRootCause HiddenRootCause,
    EventSurfaceSymptom SurfaceSymptom,
    IReadOnlyList<string> CorroboratingClues,
    EventResolutionCriteria ResolutionCriteria,
    EventOtHierarchyMapping OtHierarchyMapping,
    string EngineReadiness = "SHIPPED_READY",
    IReadOnlyList<string>? BacklogDependencies = null,
    IReadOnlyDictionary<string, double>? MapWeightOverrides = null,
    EventTriggerConditions? TriggerConditions = null,
    IReadOnlyList<string>? InspectionClueTemplates = null);

public sealed record WrenchTriggerSpec(
    string TriggerKind,
    double BaseDailyProbability,
    string MapModifierKey,
    string ConditionSummary);

public sealed record WrenchOtHierarchyMapping(
    string Tier2HostTarget,
    string Tier3Controller,
    IReadOnlyList<string> Tier4SensorsAffected,
    IReadOnlyList<string> NonSensorSignals);

/// <summary>
/// Canonical ambient Chaos Wrench definition validated by schemas/presets/wrench.schema.json (BL-046).
/// </summary>
public sealed record WrenchDefinition(
    string SchemaVersion,
    string WrenchId,
    string DisplayName,
    string Description,
    string Category,
    string Scope,
    IReadOnlyList<string> EligibleMaps,
    double StressWeight,
    int CooldownGameDays,
    WrenchTriggerSpec Trigger,
    string TargetSelection,
    WrenchOtHierarchyMapping OtHierarchyMapping,
    bool RemoteResetClears,
    bool RequiresPhysicalDispatch,
    IReadOnlyList<string> EscalationChainsTo,
    string EngineReadiness = "SHIPPED_READY",
    IReadOnlyList<string>? BacklogDependencies = null,
    string? SurfaceAlarmCode = null,
    AlarmSeverity? SurfaceAlarmSeverity = null,
    string? SurfaceAlarmText = null);

public sealed record MapEnvironmentProfile(
    string ClimateZone = "TEMPERATE_PLAINS",
    double LatitudeDeg = 41.2,
    double ElevationM = 640.0,
    double PrevailingWindDeg = 240.0,
    double MeanWindSpeedMps = 8.6,
    double TurbulenceIntensityRatio = 0.13,
    double BaselineAmbientTempC = 12.5,
    double SeasonalTempAmplitudeC = 19.5,
    double VegetationFuelDensity = 0.62,
    double MarineSaltExposure = 0.0,
    double CoastalTsunamiRisk = 0.0)
{
    public static readonly MapEnvironmentProfile DefaultTemperatePlains = new();
}

public sealed record MapEconomyProfile(
    double TurbineBuildCapexMultiplier = 1.0,
    double FoundationCapexMultiplier = 1.0,
    double CrewHiringCostMultiplier = 1.0,
    double CrewPayrollMultiplier = 1.0,
    double ContractorDispatchMultiplier = 1.0,
    double HeavyLiftCostMultiplier = 1.0,
    double BaseWholesalePriceUsdPerMwh = 48.0,
    double PeakEveningPriceMultiplier = 1.4,
    string ElectricityPricePattern = "BALANCED_DIURNAL")
{
    public static readonly MapEconomyProfile Default = new();
}

public sealed record SeasonalDemandMultipliers(
    double SpringFall = 0.92,
    double Summer = 1.18,
    double Winter = 1.05)
{
    public static readonly SeasonalDemandMultipliers Default = new();
}

public sealed record BaseloadMixProfile(
    double Nuclear = 0.7,
    double Hydro = 0.6,
    double CoalGas = 1.3)
{
    public static readonly BaseloadMixProfile Default = new();
}

public sealed record MapMarketProfile(
    double PpaShareRatio = 0.60,
    double PpaPriceUsdPerMwh = 44.0,
    double MonthlyDemandGrowthPct = 1.8,
    double BasePeakDemandMw = 22.0,
    double TransmissionLineCapMw = 145.0,
    double PoiRampRateLimitMwPerMin = 8.0,
    SeasonalDemandMultipliers? SeasonalDemandMultipliers = null,
    IReadOnlyList<double>? HourlyDemandWeights = null,
    IReadOnlyList<double>? HourlyPriceOffsetsUsdPerMwh = null,
    BaseloadMixProfile? BaseloadMix = null)
{
    public static readonly double[] DefaultHourlyDemand =
        [0.46, 0.42, 0.40, 0.41, 0.45, 0.56, 0.70, 0.84, 0.92, 0.95, 0.96, 0.97, 0.96, 0.98, 1.00, 1.04, 1.10, 1.18, 1.22, 1.16, 1.04, 0.88, 0.70, 0.56];

    public static readonly double[] DefaultHourlyPriceOffsets =
        [-46.0, -56.0, -60.0, -58.0, -48.0, -24.0, -8.0, 2.0, 6.0, 4.0, 2.0, 4.0, 6.0, 8.0, 10.0, 14.0, 22.0, 30.0, 34.0, 26.0, 12.0, -2.0, -18.0, -32.0];

    public static readonly MapMarketProfile Default = new(
        SeasonalDemandMultipliers: SeasonalDemandMultipliers.Default,
        HourlyDemandWeights: DefaultHourlyDemand,
        HourlyPriceOffsetsUsdPerMwh: DefaultHourlyPriceOffsets,
        BaseloadMix: BaseloadMixProfile.Default);

    public SeasonalDemandMultipliers SafeSeasonal => SeasonalDemandMultipliers ?? SeasonalDemandMultipliers.Default;
    public IReadOnlyList<double> SafeDemandWeights => HourlyDemandWeights is { Count: 24 } ? HourlyDemandWeights : DefaultHourlyDemand;
    public IReadOnlyList<double> SafePriceOffsets => HourlyPriceOffsetsUsdPerMwh is { Count: 24 } ? HourlyPriceOffsetsUsdPerMwh : DefaultHourlyPriceOffsets;
    public BaseloadMixProfile SafeBaseloadMix => BaseloadMix ?? BaseloadMixProfile.Default;
}

public sealed record MapModifierProfile(
    double WildfireRisk = 1.0,
    double IcingRisk = 1.0,
    double HeatWaveRisk = 1.0,
    double DustFoulingRisk = 1.0,
    double SevereStormRisk = 1.0,
    double WindShearTurbulenceRisk = 1.0,
    double FlashFloodRisk = 1.0,
    double SeismicRisk = 0.2,
    double MarineCorrosionRisk = 0.0,
    double HurricaneNoreasterRisk = 0.0,
    double WildlifeActivityRisk = 1.0,
    double CommunityScrutinyRisk = 1.0,
    double TrespassSecurityRisk = 1.0,
    double UtilityPspsRisk = 0.3,
    double LegacyAgingWearRisk = 1.0)
{
    public static readonly MapModifierProfile Default = new();

    public double ResolveMultiplier(string? modifierKey) =>
        (modifierKey ?? "NONE").Trim() switch
        {
            "NONE" or "" => 1.0,
            "wildfireRisk" => WildfireRisk,
            "icingRisk" => IcingRisk,
            "heatWaveRisk" => HeatWaveRisk,
            "dustFoulingRisk" => DustFoulingRisk,
            "severeStormRisk" => SevereStormRisk,
            "windShearTurbulenceRisk" => WindShearTurbulenceRisk,
            "flashFloodRisk" => FlashFloodRisk,
            "seismicRisk" => SeismicRisk,
            "marineCorrosionRisk" => MarineCorrosionRisk,
            "hurricaneNoreasterRisk" => HurricaneNoreasterRisk,
            "wildlifeActivityRisk" => WildlifeActivityRisk,
            "communityScrutinyRisk" => CommunityScrutinyRisk,
            "trespassSecurityRisk" => TrespassSecurityRisk,
            "utilityPspsRisk" => UtilityPspsRisk,
            "legacyAgingWearRisk" => LegacyAgingWearRisk,
            _ => 1.0
        };
}

public sealed record MapSiteModifiers(
    double PrevailingWindDeg,
    string TerrainRoughnessClass,
    string FoundationType,
    double FoundationCapexMultiplier,
    string SoilResistivityRisk,
    bool WildlifeCurtailmentEnabled);

public sealed record MapBessConfig(
    double RatedPowerMw,
    double CapacityMwh,
    double InitialSocPct,
    double InitialSohPct,
    string UseCaseProfile = "CURTAILMENT_CAPTURE");

public sealed record TurbineInitialConditionOverrides(
    double? OperatingHours = null,
    double? GearboxOilLevelPct = null,
    double? GearboxWearPct = null,
    double? HousingSealIntegrityPct = null,
    double? LeadingEdgeErosionPct = null,
    double? OverallHealthPct = null);

public sealed record TurbinePlacementPreset(
    string TurbineId,
    string ModelId,
    string FeederId,
    Point2D Position,
    TurbineInitialConditionOverrides? InitialConditionOverrides = null);

public sealed record ExpansionPadPreset(
    int PadIndex,
    string TurbineId,
    string FeederId,
    Point2D Position,
    int SubstationTierRequired,
    IReadOnlyList<string> AdjacentLotoUnitIds,
    IReadOnlyList<string> CraneCorridorUnitIds);

public sealed record BessExpansionSlotPreset(
    int SlotIndex,
    string RackId,
    int RequiredSubstationTier,
    double NominalPowerMw,
    double NominalCapacityKwh,
    double BaseCapexUsd,
    string RackSpecLabel,
    bool IsStarterRack,
    double InitialCellHealthPct = 99.0);

/// <summary>
/// Canonical US-State Map preset validated by schemas/presets/map.schema.json (BL-046).
/// </summary>
public sealed record MapPreset(
    string SchemaVersion,
    string MapId,
    string DisplayName,
    string Description,
    string UsState,
    string RegionCode,
    string Biome,
    string SiteAccessMode,
    string Difficulty,
    string StartingArchetype,
    ulong DefaultSeed,
    int SimulatedMinutesPerTick,
    double StartingCashUsd,
    int StartingTurbineCount,
    int MaxPads,
    int MaxFeeders,
    string GeometryType,
    MapSiteModifiers SiteModifiers,
    MapEnvironmentProfile EnvironmentProfile,
    MapEconomyProfile EconomyProfile,
    IReadOnlyList<string> AvailableTurbineModels,
    MapBessConfig StartingBessConfig,
    MapModifierProfile ModifierProfile,
    IReadOnlyList<TurbinePlacementPreset> TurbinePlacements,
    IReadOnlyList<ExpansionPadPreset> ExpansionPads,
    string EngineReadiness = "SHIPPED_READY",
    IReadOnlyList<string>? BacklogDependencies = null,
    MapMarketProfile? MarketProfile = null,
    IReadOnlyList<BessExpansionSlotPreset>? BessExpansionSlots = null,
    double? MaxRotorDiameterM = null,
    bool AllowMegaTurbines = false,
    double StartingDieselFuelPct = 80.0)
{
    public MapMarketProfile SafeMarketProfile => MarketProfile ?? MapMarketProfile.Default;
    public IReadOnlyList<BessExpansionSlotPreset> SafeBessExpansionSlots => BessExpansionSlots ?? Array.Empty<BessExpansionSlotPreset>();
}

public sealed record LoadedMapBundle(
    MapPreset Map,
    IReadOnlyDictionary<string, TurbineModelPreset> TurbineModels,
    IReadOnlyDictionary<string, EventDefinition> Events,
    IReadOnlyDictionary<string, WrenchDefinition> Wrenches);
