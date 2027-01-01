using System.Text.Json.Serialization;

namespace WindPark.Contracts.Domains;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DispatchResourceType
{
    PLANT_WORKFORCE,
    EXTERNAL_CONTRACTOR,
    EMERGENCY_SERVICES
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DispatchTargetTier
{
    PLANT_WIDE,
    ASSET_LOCATION,
    CONTROLLER_SUBSYSTEM,
    SENSOR
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DispatchResponderGroup
{
    PLANT_WORKFORCE,
    EXTERNAL_CONTRACTOR,
    [Obsolete("Legacy responder group retained for save compatibility; normalized to PLANT_WORKFORCE or EXTERNAL_CONTRACTOR.")]
    SURVEY_DIAGNOSTICS,
    [Obsolete("Legacy responder group retained for save compatibility; normalized to PLANT_WORKFORCE.")]
    COMPLIANCE_SAFETY,
    EMERGENCY_SERVICES
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DispatchJobActionType
{
    SURV,
    INSP,
    ANLZ,
    COMP,
    TEST,
    CALB,
    SERV,
    REPR,
    OVHL,
    PTRL,
    EMRG
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PlantWideChildScope
{
    ALL_TURBINES,
    PERIMETER_ZONES,
    ALL_ASSETS
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DispatchPriority
{
    SCHEDULE,
    NORMAL,
    EMERGENCY
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CrewOperationalStatus
{
    NOMINAL,
    WORKING,
    EMERGENCY,
    UNAVAILABLE,
    FATIGUED,
    CREW_REST
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum EmergencyAgencyType
{
    NONE,
    POLICE,
    FIRE,
    EMS,
    SAR
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum EmergencyUnitRole
{
    NONE,
    POLICE_SQUAD,
    POLICE_K9,
    POLICE_INVESTIGATIVE,
    FIRE_WILDFIRE_TRUCK,
    FIRE_PUMPER_TRUCK,
    FIRE_LADDER_COMPANY,
    FIRE_HIGH_RISE_AERIAL,
    EMS_AMBULANCE,
    SAR_HIGH_ANGLE_HARNESS,
    SAR_AERIAL_HELICOPTER
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SiteLocationCategory
{
    TURBINE,
    ELECTRICAL_SYSTEM,
    GROUNDS_INFRASTRUCTURE,
    PERIMETER_SECURITY,
    MONITORING_STATION,
    ADMIN_BUILDING
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum LotoScope
{
    NONE,
    TURBINE,
    ELECTRICAL_ASSET
}

public sealed record SiteLocationDefinition(
    string LocationId,
    string DisplayName,
    SiteLocationCategory Category,
    string CompassSector,
    string RelativeOrientationNote,
    bool RequiresLoto,
    LotoScope LotoScope)
{
    /// <summary>
    /// Standardized dropdown label prefixed with [{XXX-000}] for natural alphabetical grouping.
    /// </summary>
    public string CodedDisplayName => $"[{LocationId}] {DisplayName}";

    /// <summary>
    /// True for Tier-2 physical site locations (LOC: buildings, bays, gates, fences, culverts, roads);
    /// false for Tier-2 operational equipment assets (UNIT: turbines, BESS, substation, feeders, met masts).
    /// </summary>
    public bool IsPhysicalLocation => Category is SiteLocationCategory.PERIMETER_SECURITY
        or SiteLocationCategory.GROUNDS_INFRASTRUCTURE
        or SiteLocationCategory.ADMIN_BUILDING;

    /// <summary>
    /// Jira-style Tier-2 project key: LOC for physical site locations, UNIT for equipment assets.
    /// </summary>
    public string ProjectKey => IsPhysicalLocation ? "LOC" : "UNIT";
    public override string ToString() => CodedDisplayName;
}

public enum TaskComplexityTier
{
    ROUTINE,
    INTERMEDIATE,
    COMPLEX
}

public enum CrewExperienceTier
{
    WIND_TECH_1,
    WIND_TECH_2,
    WIND_TECH_3,
    WIND_TECH_4
}

public enum CrewReadinessStage
{
    DEVELOPING,
    PROFICIENT,
    NEAR_PROMOTION,
    MASTERED
}

public sealed record OpenPositionPosting(
    string PostingId,
    CrewExperienceTier TargetTier,
    string ReservedUnitCode,
    long PostedTick,
    long ArrivalTick,
    double EscrowedOnboardingUsd,
    double HourlyPayrollUsd);

/// <summary>
/// Canonical BL-110 crew experience, tiered job titles, universal payroll,
/// 100%-escrow recruitment pipeline, and global EXT-04 Wind Technician Contractor policy.
/// </summary>
public static class CrewExperiencePolicy
{
    public const string ContractWindTechCrewId = "contractor-wind-tech-1";
    public const string ContractWindTechUnitCode = "EXT-04";
    public const string SecurityContractorCrewId = "contractor-security-1";
    public const string SecurityContractorUnitCode = "EXT-05";
    public const int SecurityContractorCooldownTicks = 30;
    public const double SecurityContractorTestInspectionBaseCostUsd = 1_100.0;
    public const double ContractWindTechCostMultiplier = 2.25;
    public const double ContractWindTechMinCalloutUsd = 1_250.0;
    public const string TrainingCenterUpgradeId = "BAY_TECH_TRAINING_CENTER";
    public const double TrainingCenterXpBonusMultiplier = 1.20;
    public const double TrainingCenterLeadTimeMultiplier = 0.85;
    public const double CancelRefundRatio = 0.80;
    public const double CancelForfeitRatio = 0.20;

    public static string GetDisplayTitle(CrewExperienceTier tier) => tier switch
    {
        CrewExperienceTier.WIND_TECH_1 => "Wind Technician I",
        CrewExperienceTier.WIND_TECH_2 => "Wind Technician II",
        CrewExperienceTier.WIND_TECH_3 => "Wind Technician III",
        CrewExperienceTier.WIND_TECH_4 => "Sr. Wind Technician",
        _ => "Wind Technician II"
    };

    public static string GetShortTitle(CrewExperienceTier tier) => tier switch
    {
        CrewExperienceTier.WIND_TECH_1 => "Tech I",
        CrewExperienceTier.WIND_TECH_2 => "Tech II",
        CrewExperienceTier.WIND_TECH_3 => "Tech III",
        CrewExperienceTier.WIND_TECH_4 => "Sr. Tech",
        _ => "Tech II"
    };

    public static string GetReadinessLabel(CrewReadinessStage stage) => stage switch
    {
        CrewReadinessStage.DEVELOPING => "Early in Grade",
        CrewReadinessStage.PROFICIENT => "Experienced",
        CrewReadinessStage.NEAR_PROMOTION => "Near Promotion",
        CrewReadinessStage.MASTERED => "Max Grade",
        _ => "Early in Grade"
    };

    public static string GetReadinessToolTip(CrewExperienceTier tier, CrewReadinessStage stage)
    {
        if (tier >= CrewExperienceTier.WIND_TECH_4 || stage == CrewReadinessStage.MASTERED)
        {
            return "Highest technician grade (Sr. Wind Technician). 1.30x work speed and <= 10% low-stamina zone.";
        }

        string currentTitle = GetDisplayTitle(tier);
        string nextTitle = GetDisplayTitle((CrewExperienceTier)((int)tier + 1));
        return stage switch
        {
            CrewReadinessStage.NEAR_PROMOTION => $"Near promotion from {currentTitle} to {nextTitle}. Complete additional field work orders to advance.",
            CrewReadinessStage.PROFICIENT => $"Experienced {currentTitle}. Steadily advancing toward promotion to {nextTitle}.",
            _ => $"Early in {currentTitle} grade. Complete field work orders to build experience toward {nextTitle}."
        };
    }

    public static double GetWorkSpeedMultiplier(CrewExperienceTier tier) => tier switch
    {
        CrewExperienceTier.WIND_TECH_1 => 0.85,
        CrewExperienceTier.WIND_TECH_2 => 1.00,
        CrewExperienceTier.WIND_TECH_3 => 1.15,
        CrewExperienceTier.WIND_TECH_4 => 1.30,
        _ => 1.00
    };

    public static double GetBaseOnboardingUsd(CrewExperienceTier tier) => tier switch
    {
        CrewExperienceTier.WIND_TECH_1 => 15_000.0,
        CrewExperienceTier.WIND_TECH_2 => 25_000.0,
        CrewExperienceTier.WIND_TECH_3 => 42_000.0,
        CrewExperienceTier.WIND_TECH_4 => 68_000.0,
        _ => 25_000.0
    };

    public static double GetBaseHourlyPayrollUsd(CrewExperienceTier tier) => tier switch
    {
        CrewExperienceTier.WIND_TECH_1 => 45.0,
        CrewExperienceTier.WIND_TECH_2 => 65.0,
        CrewExperienceTier.WIND_TECH_3 => 90.0,
        CrewExperienceTier.WIND_TECH_4 => 120.0,
        _ => 65.0
    };

    public static double GetLegacyBaseHourlyPayrollUsd(CrewExperienceTier tier) => tier switch
    {
        CrewExperienceTier.WIND_TECH_1 => 105.0,
        CrewExperienceTier.WIND_TECH_2 => 145.0,
        CrewExperienceTier.WIND_TECH_3 => 205.0,
        CrewExperienceTier.WIND_TECH_4 => 285.0,
        _ => 145.0
    };

    public static (int MinDays, int MaxDays) GetLeadTimeDayBounds(CrewExperienceTier tier) => tier switch
    {
        CrewExperienceTier.WIND_TECH_1 => (3, 5),
        CrewExperienceTier.WIND_TECH_2 => (10, 14),
        CrewExperienceTier.WIND_TECH_3 => (18, 22),
        CrewExperienceTier.WIND_TECH_4 => (25, 30),
        _ => (10, 14)
    };

    public static double GetLowStaminaDangerThresholdPct(CrewExperienceTier tier) =>
        tier == CrewExperienceTier.WIND_TECH_4 ? 10.0 : 20.0;

    /// <summary>
    /// Canonical BL-006 / BL-044 / BL-110 Low-Stamina Failure &amp; Latent-Defect Risk Curve:
    /// strictly 0% above 20% stamina (or above 10% for Sr. Wind Technicians);
    /// 2% at 20%, 4% at 10%, 10% at 5%, 12% at 4%, 15% at 3%, 18% at 2%, 20% at 1%, 25% at 0%.
    /// </summary>
    public static double ComputeLowStaminaFailureProbability(
        double staminaPct,
        CrewExperienceTier tier = CrewExperienceTier.WIND_TECH_2)
    {
        double threshold = GetLowStaminaDangerThresholdPct(tier);
        if (staminaPct > threshold)
        {
            return 0.0;
        }

        double s = Math.Clamp(staminaPct, 0.0, threshold);
        if (s >= 10.0) return 0.04 - ((s - 10.0) / 10.0) * 0.02;
        if (s >= 5.0) return 0.10 - ((s - 5.0) / 5.0) * 0.06;
        if (s >= 4.0) return 0.12 - (s - 4.0) * 0.02;
        if (s >= 3.0) return 0.15 - (s - 3.0) * 0.03;
        if (s >= 2.0) return 0.18 - (s - 2.0) * 0.03;
        if (s >= 1.0) return 0.20 - (s - 1.0) * 0.02;
        return 0.25 - s * 0.05;
    }

    public static CrewExperienceTier GetRequiredTierForComplexity(TaskComplexityTier complexity) => complexity switch
    {
        TaskComplexityTier.ROUTINE => CrewExperienceTier.WIND_TECH_1,
        TaskComplexityTier.INTERMEDIATE => CrewExperienceTier.WIND_TECH_2,
        TaskComplexityTier.COMPLEX => CrewExperienceTier.WIND_TECH_3,
        _ => CrewExperienceTier.WIND_TECH_2
    };

    public static double GetBaseXpForComplexity(TaskComplexityTier complexity) => complexity switch
    {
        TaskComplexityTier.ROUTINE => 10.0,
        TaskComplexityTier.INTERMEDIATE => 25.0,
        TaskComplexityTier.COMPLEX => 45.0,
        _ => 25.0
    };

    public static double GetPromotionXpThreshold(CrewExperienceTier tier) => tier switch
    {
        CrewExperienceTier.WIND_TECH_1 => 150.0,
        CrewExperienceTier.WIND_TECH_2 => 350.0,
        CrewExperienceTier.WIND_TECH_3 => 650.0,
        CrewExperienceTier.WIND_TECH_4 => 0.0,
        _ => 350.0
    };

    public static double ComputeOverqualifiedXpMultiplier(CrewExperienceTier crewTier, TaskComplexityTier complexity)
    {
        int over = (int)crewTier - (int)GetRequiredTierForComplexity(complexity);
        return over <= 0 ? 1.0 : (over == 1 ? 0.50 : 0.20);
    }

    public static CrewReadinessStage ComputeReadinessStage(CrewExperienceTier tier, double xp)
    {
        if (tier >= CrewExperienceTier.WIND_TECH_4)
        {
            return CrewReadinessStage.MASTERED;
        }

        double threshold = GetPromotionXpThreshold(tier);
        if (threshold <= 0.0) return CrewReadinessStage.MASTERED;
        double ratio = Math.Clamp(xp, 0.0, threshold) / threshold;
        return ratio >= 0.75
            ? CrewReadinessStage.NEAR_PROMOTION
            : (ratio >= 0.35 ? CrewReadinessStage.PROFICIENT : CrewReadinessStage.DEVELOPING);
    }

    public static double ComputeScaledOnboardingUsd(CrewExperienceTier tier, double crewHiringCostMultiplier) =>
        Math.Round(GetBaseOnboardingUsd(tier) * Math.Max(0.5, crewHiringCostMultiplier), 0);

    public static double ComputeScaledHourlyPayrollUsd(CrewExperienceTier tier, double crewPayrollMultiplier) =>
        Math.Round(GetBaseHourlyPayrollUsd(tier) * Math.Max(0.5, crewPayrollMultiplier), 2);

    public static double ComputeCancelRefundUsd(double escrowedOnboardingUsd) =>
        Math.Round(Math.Max(0.0, escrowedOnboardingUsd) * CancelRefundRatio, 2);

    public static double ComputeContractWindTechJobCostUsd(double baseCostUsd, double contractorDispatchMultiplier) =>
        Math.Round(
            Math.Max(Math.Max(0.0, baseCostUsd) * ContractWindTechCostMultiplier, ContractWindTechMinCalloutUsd)
            * Math.Max(0.5, contractorDispatchMultiplier),
            2);

    public static bool IsContractWindTech(string? crewId) =>
        string.Equals(crewId, ContractWindTechCrewId, StringComparison.OrdinalIgnoreCase);

    public static bool IsSecurityContractor(string? crewId) =>
        string.Equals(crewId, SecurityContractorCrewId, StringComparison.OrdinalIgnoreCase);

    public static bool IsSecurityPatrolTemplate(string? templateId) =>
        string.Equals(templateId, "pw-security-patrol", StringComparison.OrdinalIgnoreCase)
        || string.Equals(templateId, "ec-security-patrol", StringComparison.OrdinalIgnoreCase);

    public static bool IsSecuritySentryTemplate(string? templateId) =>
        string.Equals(templateId, "pw-security-sentry", StringComparison.OrdinalIgnoreCase)
        || string.Equals(templateId, "ec-security-sentry", StringComparison.OrdinalIgnoreCase);

    public static bool IsSecurityTestInspectionTemplate(string? templateId) =>
        string.Equals(templateId, "pw-security-test-inspection", StringComparison.OrdinalIgnoreCase);

    public static bool IsAnySecurityDispatchTemplate(string? templateId) =>
        !string.IsNullOrWhiteSpace(templateId)
        && (templateId.StartsWith("pw-security-", StringComparison.OrdinalIgnoreCase)
            || templateId.StartsWith("ec-security-", StringComparison.OrdinalIgnoreCase));

    public static bool CanSecurityContractorHandleTemplate(DispatchOrderTemplate? template) =>
        template is not null
        && (string.Equals(template.TemplateId, "ec-security-patrol", StringComparison.OrdinalIgnoreCase)
            || string.Equals(template.TemplateId, "ec-security-sentry", StringComparison.OrdinalIgnoreCase)
            || IsSecurityTestInspectionTemplate(template.TemplateId));

    public static bool IsLocationAllowedForSecurityContractor(string? locationId, SiteAccessMode siteAccessMode)
    {
        if (siteAccessMode != SiteAccessMode.OFFSHORE)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(locationId))
        {
            return false;
        }

        return locationId.Trim().ToUpperInvariant() is "ADM-001" or "BAY-001" or "GAT-001" or "BES-001";
    }

    public static double ComputeSecurityContractorTestInspectionCostUsd(
        DispatchPriority priority,
        double contractorDispatchMultiplier,
        int scheduledLeadDays = DispatchPricingPolicy.MinScheduledLeadDays)
    {
        double mult = priority switch
        {
            DispatchPriority.SCHEDULE => DispatchPricingPolicy.ScheduleCostMultiplier * (1.0 - DispatchPricingPolicy.ComputeLeadTimeAdditionalDiscountPct(scheduledLeadDays)),
            DispatchPriority.EMERGENCY => DispatchPricingPolicy.EmergencyCostMultiplier,
            _ => DispatchPricingPolicy.NormalCostMultiplier
        };
        return Math.Round(SecurityContractorTestInspectionBaseCostUsd * Math.Max(0.5, contractorDispatchMultiplier) * mult, 2);
    }

    public static string PredictNextPlantUnitCode(
        IReadOnlyList<CrewUnitState> roster,
        IReadOnlyList<OpenPositionPosting> postings,
        IReadOnlyCollection<string>? extraReservedUnitCodes = null)
    {
        int nextSlot = 1;
        while (true)
        {
            string unitCode = $"PLT-{nextSlot:D2}";
            string primaryId = nextSlot == 1 ? "plant-crew-alpha" : $"plant-crew-{nextSlot}";
            string altId = $"plant-crew-{nextSlot}";
            bool occupied = roster.Any(c =>
                    string.Equals(c.CrewId, primaryId, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(c.CrewId, altId, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(c.EffectiveUnitCode, unitCode, StringComparison.OrdinalIgnoreCase))
                || postings.Any(p => string.Equals(p.ReservedUnitCode, unitCode, StringComparison.OrdinalIgnoreCase))
                || (extraReservedUnitCodes is not null && extraReservedUnitCodes.Any(u => string.Equals(u, unitCode, StringComparison.OrdinalIgnoreCase)));
            if (!occupied)
            {
                return unitCode;
            }
            nextSlot++;
        }
    }

    public static bool CanContractWindTechHandleTemplate(DispatchOrderTemplate? template)
    {
        if (template is null)
        {
            return false;
        }

        if (template.ResourceType != DispatchResourceType.PLANT_WORKFORCE)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(template.PlantWideChildTemplateId))
        {
            return false;
        }

        if (template.EffectiveAllowedTiers.All(static t => t == DispatchTargetTier.PLANT_WIDE))
        {
            return false;
        }

        if (string.Equals(template.TemplateId, "pw-nws-weather-forecast-briefing", StringComparison.OrdinalIgnoreCase)
            || string.Equals(template.TemplateId, "pw-emergency-safety-inspection", StringComparison.OrdinalIgnoreCase)
            || string.Equals(template.TemplateId, "pw-plant-emergency-safety-inspection", StringComparison.OrdinalIgnoreCase)
            || string.Equals(template.TemplateId, "pw-gearbox-bearing-overhaul", StringComparison.OrdinalIgnoreCase)
            || string.Equals(template.TemplateId, "pw-generator-bearing-swap", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (template.MappedWorkType == WorkOrderType.EMERGENCY_SAFETY_INSPECTION)
        {
            return false;
        }

        if (template.EffectiveJobActionType == DispatchJobActionType.PTRL)
        {
            return false;
        }

        return true;
    }

    public static bool MatchesContractorForTemplate(string contractorCrewId, DispatchOrderTemplate template)
    {
        if (IsSecurityContractor(contractorCrewId))
        {
            return CanSecurityContractorHandleTemplate(template);
        }

        if (IsContractWindTech(contractorCrewId))
        {
            return CanContractWindTechHandleTemplate(template);
        }

        if (template.ResourceType != DispatchResourceType.EXTERNAL_CONTRACTOR)
        {
            return false;
        }

        if (IsAnySecurityDispatchTemplate(template.TemplateId))
        {
            return false;
        }

        return contractorCrewId switch
        {
            "contractor-crane-1" => template.MappedSubsystem is WorkOrderSubsystem.DRIVETRAIN_GEARBOX
                or WorkOrderSubsystem.ROTOR_BLADES_PITCH
                or WorkOrderSubsystem.GENERATOR_STATOR
                or WorkOrderSubsystem.CMS_ANCILLARY,
            "contractor-hv-1" => template.MappedSubsystem is WorkOrderSubsystem.MV_FEEDER_SUBSTATION
                or WorkOrderSubsystem.BESS_PCS
                or WorkOrderSubsystem.CONVERTER_ELECTRICAL,
            "contractor-civil-1" => template.MappedSubsystem == WorkOrderSubsystem.CIVIL_ROAD_PAD,
            _ => true
        };
    }

    public static bool TryParseTier(string? raw, out CrewExperienceTier tier)
    {
        if (!string.IsNullOrWhiteSpace(raw) && Enum.TryParse(raw.Trim(), ignoreCase: true, out tier))
        {
            return true;
        }

        tier = CrewExperienceTier.WIND_TECH_2;
        return false;
    }

    public static string? ResolveBestContractorCrewIdForTemplate(DispatchOrderTemplate? template)
    {
        if (template is null)
        {
            return null;
        }

        if (CanContractWindTechHandleTemplate(template))
        {
            return ContractWindTechCrewId;
        }

        if (template.ResourceType != DispatchResourceType.EXTERNAL_CONTRACTOR)
        {
            return null;
        }

        if (IsAnySecurityDispatchTemplate(template.TemplateId))
        {
            return SecurityContractorCrewId;
        }

        return template.MappedSubsystem switch
        {
            WorkOrderSubsystem.MV_FEEDER_SUBSTATION
                or WorkOrderSubsystem.BESS_PCS
                or WorkOrderSubsystem.CONVERTER_ELECTRICAL => "contractor-hv-1",
            WorkOrderSubsystem.CIVIL_ROAD_PAD => "contractor-civil-1",
            _ => "contractor-crane-1"
        };
    }

    public static string? MapToContractorCounterpartTemplateId(string? templateId)
    {
        if (string.IsNullOrWhiteSpace(templateId))
        {
            return null;
        }

        return templateId.Trim().ToLowerInvariant() switch
        {
            "pw-gearbox-bearing-overhaul" => "ec-gearbox-bearing-overhaul",
            "pw-generator-bearing-swap" => "ec-generator-bearing-swap",
            "pw-diesel-gen-service" => "ec-diesel-gen-service",
            "pw-ups-battery-service" => "ec-ups-overhaul",
            _ => templateId
        };
    }
}

/// <summary>
/// Single-source-of-truth workload, stamina, burnout, and duration equations shared by
/// WorkFleetEmergencyEngine (runtime ticks) and CrewAnalyticsStore (pre-start career history synthesis).
/// </summary>
public static class CrewWorkloadModel
{
    public const double StandbyStaminaRecoveryPerMin = 50.0 / (5.0 * 1440.0);
    public const double CrewRestStaminaRecoveryPerMin = StandbyStaminaRecoveryPerMin * 5.0;
    public const double BurnoutWorkRatePerMin = 0.012;
    public const double BurnoutStandbyRecoveryPerMin = 0.0040;
    public const double BurnoutCrewRestRecoveryPerMin = 0.025;
    public const double OffshorePassiveIsolationDriftPerMin = 0.0045;

    public static double ComputeCompletedJobStaminaDrain(DispatchPriority priority, string? templateId)
    {
        if (CrewExperiencePolicy.IsSecuritySentryTemplate(templateId))
        {
            return 14.0;
        }

        return priority switch
        {
            DispatchPriority.EMERGENCY => 34.0,
            DispatchPriority.NORMAL => 18.0,
            _ => 10.0
        };
    }

    public static int ComputeEffectiveWorkDurationMinutes(
        int baseWorkTicks,
        DispatchPriority priority,
        CrewExperienceTier tier,
        bool keepFixedDuration = false)
    {
        int scaledTicks = keepFixedDuration
            ? Math.Max(1, baseWorkTicks)
            : DispatchPricingPolicy.ComputeEffectiveWorkDurationTicks(baseWorkTicks, priority);
        double speedMult = CrewExperiencePolicy.GetWorkSpeedMultiplier(tier);
        return Math.Max(1, (int)Math.Round(scaledTicks / Math.Max(0.5, speedMult)));
    }

    public static int ComputeJobActiveMinutes(
        DispatchOrderTemplate template,
        DispatchPriority priority,
        CrewExperienceTier tier,
        double staminaPct = 80.0,
        double roadMultiplier = 1.0)
    {
        bool keepFixed = template.MappedWorkType is WorkOrderType.ROUTINE_COMPLIANCE or WorkOrderType.EMERGENCY_SAFETY_INSPECTION
            || CrewExperiencePolicy.IsSecuritySentryTemplate(template.TemplateId);
        int workMin = ComputeEffectiveWorkDurationMinutes(template.WorkDurationTicks, priority, tier, keepFixed);
        var mob = DispatchPricingPolicy.ComputeMobilizationBounds(
            DispatchResourceType.PLANT_WORKFORCE,
            priority,
            staminaPct,
            roadMultiplier,
            isRapidSecurity: template.NormalPlanningHoursMin == 0 && template.NormalPlanningHoursMax <= 2,
            stagingDelayMultiplier: template.EffectiveStagingDelayMultiplier);
        int mobMid = (int)Math.Round((mob.MinStagingMin + mob.MaxStagingMin) * 0.5)
            + (int)Math.Round((mob.MinTravelMin + mob.MaxTravelMin) * 0.5);
        var demob = DispatchPricingPolicy.ComputeDemobAndReturnBounds(
            DispatchResourceType.PLANT_WORKFORCE,
            template.RequiresVehicleExit,
            template.EffectiveStagingDelayMultiplier,
            template.EffectiveDemobilizationBaseMinutes,
            roadMultiplier,
            skipReturnTransit: string.Equals(template.TemplateId, "pw-nws-weather-forecast-briefing", StringComparison.OrdinalIgnoreCase));
        int demobMid = (int)Math.Round((demob.MinDemobMin + demob.MaxDemobMin) * 0.5)
            + (int)Math.Round((demob.MinReturnMin + demob.MaxReturnMin) * 0.5);
        return Math.Max(15, mobMid + workMin + demobMid);
    }

    public static double ComputeWorkBurnoutDelta(
        int activeMinutes,
        double staminaPct,
        DispatchPriority priority,
        bool isOffshore,
        double burnoutBuildupScale = 1.0,
        double offshoreIsolationScale = 1.0)
    {
        double lowStaminaMult = staminaPct < 20.0
            ? 2.25
            : (staminaPct < 40.0 ? 1.75 : 1.0);
        double emergencyMult = priority == DispatchPriority.EMERGENCY ? 1.35 : 1.0;
        double offshoreWorkMult = isOffshore
            ? 1.0 + (0.25 * offshoreIsolationScale)
            : 1.0;
        return BurnoutWorkRatePerMin
            * Math.Max(0, activeMinutes)
            * burnoutBuildupScale
            * lowStaminaMult
            * emergencyMult
            * offshoreWorkMult;
    }

    public static double ComputeStandbyBurnoutDelta(
        int standbyMinutes,
        bool isOffshore,
        double burnoutRestRecoveryScale = 1.0,
        double offshoreIsolationScale = 1.0)
    {
        double delta = -BurnoutStandbyRecoveryPerMin
            * Math.Max(0, standbyMinutes)
            * Math.Sqrt(Math.Max(0.1, burnoutRestRecoveryScale));
        if (isOffshore)
        {
            delta += OffshorePassiveIsolationDriftPerMin * Math.Max(0, standbyMinutes) * offshoreIsolationScale;
        }
        return delta;
    }

    public static double ComputeCrewRestBurnoutDelta(
        int restMinutes,
        double burnoutRestRecoveryScale = 1.0) =>
        -BurnoutCrewRestRecoveryPerMin * Math.Max(0, restMinutes) * burnoutRestRecoveryScale;

    public static (double BurnoutBuildupScale, double BurnoutRestRecoveryScale, double OffshoreIsolationScale)
        ComputeWorkforceBurnoutUpgradeScales(IReadOnlyList<string>? installedUpgrades)
    {
        double burnoutBuildup = 1.0;
        double burnoutRestRecovery = 1.0;
        double offshoreIsolation = 1.0;
        if (installedUpgrades is null || installedUpgrades.Count == 0)
        {
            return (burnoutBuildup, burnoutRestRecovery, offshoreIsolation);
        }

        bool Has(string id) => installedUpgrades.Any(u => string.Equals(u, id, StringComparison.OrdinalIgnoreCase));
        if (Has("CREW_UTV_FLEET")) burnoutBuildup *= 0.92;
        if (Has("CREW_HYDRAULIC_TORQUE")) burnoutBuildup *= 0.90;
        if (Has("CREW_PPE_REST_TRAILER"))
        {
            burnoutBuildup *= 0.88;
            burnoutRestRecovery *= 1.20;
        }
        if (Has("BAY_BREAKROOM_BUNKS"))
        {
            burnoutBuildup *= 0.85;
            burnoutRestRecovery *= 1.35;
            offshoreIsolation *= 0.85;
        }
        if (Has("BAY_CREW_REC_WELLNESS"))
        {
            burnoutBuildup *= 0.72;
            burnoutRestRecovery *= 1.60;
            offshoreIsolation *= 0.35;
        }

        return (burnoutBuildup, burnoutRestRecovery, offshoreIsolation);
    }
}

public sealed record DispatchOrderTemplate(
    string TemplateId,
    string DisplayName,
    DispatchResourceType ResourceType,
    EmergencyAgencyType EmergencyAgency,
    EmergencyUnitRole EmergencyRole,
    WorkOrderType MappedWorkType,
    WorkOrderSubsystem MappedSubsystem,
    IReadOnlyList<SiteLocationCategory> AllowedLocationCategories,
    bool RequiresLoto,
    double BaseCostUsd,
    int NormalPlanningHoursMin,
    int NormalPlanningHoursMax,
    int EmergencyStagingMin,
    int WorkDurationTicks,
    string Description,
    string? WorkOrderGroup = null,
    bool NonRecallable = false,
    string? WorkOrderTypeCode = null,
    string? WorkOrderRoleCode = null,
    IReadOnlyList<DispatchTargetTier>? AllowedTiers = null,
    DispatchResponderGroup? ResponderGroup = null,
    DispatchJobActionType? JobActionType = null,
    IReadOnlyList<string>? AllowedControllerKeys = null,
    string? PlantWideChildTemplateId = null,
    PlantWideChildScope? PlantWideChildScope = null,
    bool RequiresVehicleExit = true,
    double StagingDelayMultiplier = 1.0,
    int? DemobilizationBaseMinutes = null,
    IReadOnlyList<string>? AllowedLocationIds = null,
    TaskComplexityTier TaskComplexityTier = TaskComplexityTier.INTERMEDIATE)
{
    public double EffectiveStagingDelayMultiplier =>
        Math.Clamp(StagingDelayMultiplier <= 0.0 ? 1.0 : StagingDelayMultiplier, 0.5, 4.0);

    public int EffectiveDemobilizationBaseMinutes =>
        DemobilizationBaseMinutes ?? (RequiresVehicleExit ? 12 : 0);
    public IReadOnlyList<DispatchTargetTier> EffectiveAllowedTiers
    {
        get
        {
            if (AllowedTiers is { Count: > 0 }) return AllowedTiers;
            if (TemplateId.Equals("pw-sensor-inspect", StringComparison.OrdinalIgnoreCase)
                || TemplateId.Equals("pw-sensor-test", StringComparison.OrdinalIgnoreCase)
                || TemplateId.Equals("pw-sensor-service", StringComparison.OrdinalIgnoreCase)
                || TemplateId.Equals("pw-security-test-inspection", StringComparison.OrdinalIgnoreCase))
            {
                return [DispatchTargetTier.ASSET_LOCATION, DispatchTargetTier.CONTROLLER_SUBSYSTEM, DispatchTargetTier.SENSOR];
            }
            if (TemplateId.Equals("pw-cms-sensor-calibration", StringComparison.OrdinalIgnoreCase))
            {
                return [DispatchTargetTier.ASSET_LOCATION, DispatchTargetTier.CONTROLLER_SUBSYSTEM, DispatchTargetTier.SENSOR];
            }
            if (MappedSubsystem is WorkOrderSubsystem.ROTOR_BLADES_PITCH
                or WorkOrderSubsystem.DRIVETRAIN_GEARBOX
                or WorkOrderSubsystem.GENERATOR_STATOR
                or WorkOrderSubsystem.BRAKING_SPEED
                or WorkOrderSubsystem.YAW_TOWER_NACELLE
                or WorkOrderSubsystem.NACELLE_HOUSING_SEAL
                or WorkOrderSubsystem.CONVERTER_ELECTRICAL
                or WorkOrderSubsystem.MV_FEEDER_SUBSTATION
                or WorkOrderSubsystem.BESS_PCS)
            {
                return ResourceType == DispatchResourceType.EMERGENCY_SERVICES
                    ? [DispatchTargetTier.ASSET_LOCATION]
                    : [DispatchTargetTier.ASSET_LOCATION, DispatchTargetTier.CONTROLLER_SUBSYSTEM];
            }
            return [DispatchTargetTier.ASSET_LOCATION];
        }
    }

    public static DispatchResponderGroup NormalizeResponderGroup(
        DispatchResponderGroup? group,
        DispatchResourceType resourceType)
    {
        if (group is DispatchResponderGroup.PLANT_WORKFORCE
            or DispatchResponderGroup.EXTERNAL_CONTRACTOR
            or DispatchResponderGroup.EMERGENCY_SERVICES)
        {
            return group.Value;
        }

        return resourceType switch
        {
            DispatchResourceType.EMERGENCY_SERVICES => DispatchResponderGroup.EMERGENCY_SERVICES,
            DispatchResourceType.EXTERNAL_CONTRACTOR => DispatchResponderGroup.EXTERNAL_CONTRACTOR,
            _ => DispatchResponderGroup.PLANT_WORKFORCE
        };
    }

    public DispatchResponderGroup EffectiveResponderGroup =>
        NormalizeResponderGroup(ResponderGroup, ResourceType);

    public static DispatchJobActionType NormalizeJobAction(DispatchJobActionType action) => action switch
    {
        DispatchJobActionType.SURV or DispatchJobActionType.INSP or DispatchJobActionType.ANLZ or DispatchJobActionType.COMP => DispatchJobActionType.INSP,
        DispatchJobActionType.TEST or DispatchJobActionType.CALB => DispatchJobActionType.TEST,
        DispatchJobActionType.SERV or DispatchJobActionType.REPR => DispatchJobActionType.SERV,
        DispatchJobActionType.OVHL => DispatchJobActionType.OVHL,
        DispatchJobActionType.PTRL => DispatchJobActionType.PTRL,
        DispatchJobActionType.EMRG => DispatchJobActionType.EMRG,
        _ => DispatchJobActionType.SERV
    };

    public DispatchJobActionType EffectiveJobActionType
    {
        get
        {
            if (JobActionType.HasValue)
            {
                return NormalizeJobAction(JobActionType.Value);
            }
            if (ResourceType == DispatchResourceType.EMERGENCY_SERVICES) return DispatchJobActionType.EMRG;
            if (TemplateId.StartsWith("pw-security-patrol", StringComparison.OrdinalIgnoreCase)
                || TemplateId.StartsWith("pw-security-sentry", StringComparison.OrdinalIgnoreCase))
            {
                return DispatchJobActionType.PTRL;
            }
            if (TemplateId.Equals("pw-security-test-inspection", StringComparison.OrdinalIgnoreCase)
                || TemplateId.Equals("pw-cms-sensor-calibration", StringComparison.OrdinalIgnoreCase))
            {
                return DispatchJobActionType.TEST;
            }
            if (TemplateId.Equals("ec-blade-drone-inspect", StringComparison.OrdinalIgnoreCase)
                || TemplateId.Equals("pw-nacelle-inspection", StringComparison.OrdinalIgnoreCase)
                || TemplateId.Equals("pw-nws-weather-forecast-briefing", StringComparison.OrdinalIgnoreCase))
            {
                return DispatchJobActionType.INSP;
            }
            return MappedWorkType switch
            {
                WorkOrderType.ROUTINE_COMPLIANCE or WorkOrderType.EMERGENCY_SAFETY_INSPECTION or WorkOrderType.LONGEVITY_INSPECTION => DispatchJobActionType.INSP,
                WorkOrderType.MAJOR_COMPONENT_SWAP => DispatchJobActionType.OVHL,
                _ => DispatchJobActionType.SERV
            };
        }
    }

    public bool MatchesLocationId(string? locationId)
    {
        if (AllowedLocationIds is not { Count: > 0 } || string.IsNullOrWhiteSpace(locationId))
        {
            return true;
        }
        foreach (string pattern in AllowedLocationIds)
        {
            if (string.IsNullOrWhiteSpace(pattern)) continue;
            if (pattern.EndsWith('-'))
            {
                if (locationId.StartsWith(pattern, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            else if (string.Equals(locationId, pattern, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    public IReadOnlyList<string> EffectiveAllowedControllerKeys
    {
        get
        {
            if (AllowedControllerKeys is { Count: > 0 }) return AllowedControllerKeys;
            return MappedSubsystem switch
            {
                WorkOrderSubsystem.ROTOR_BLADES_PITCH => ["rotor", "pitch"],
                WorkOrderSubsystem.DRIVETRAIN_GEARBOX => ["drivetrain", "gearbox"],
                WorkOrderSubsystem.GENERATOR_STATOR => ["generator"],
                WorkOrderSubsystem.BRAKING_SPEED => ["braking"],
                WorkOrderSubsystem.YAW_TOWER_NACELLE => ["yaw"],
                WorkOrderSubsystem.NACELLE_HOUSING_SEAL => ["seal"],
                WorkOrderSubsystem.CONVERTER_ELECTRICAL => ["converter"],
                WorkOrderSubsystem.CMS_ANCILLARY => ["cms", "site-wind", "site-roads", "perimeter-pids", "site-gates", "admin-security", "ot-cybersecurity"],
                WorkOrderSubsystem.MV_FEEDER_SUBSTATION => ["substation-xfmr", "substation-poi", "station-aux", "mv-feeder", "ot-cybersecurity"],
                WorkOrderSubsystem.BESS_PCS => ["bess-bank", "bess-racks", "bess-pcs", "bess-safety"],
                _ => Array.Empty<string>()
            };
        }
    }

    public static string FormatActionLabel(DispatchJobActionType action) => NormalizeJobAction(action) switch
    {
        DispatchJobActionType.INSP => "Inspect",
        DispatchJobActionType.TEST => "Test & Calibrate",
        DispatchJobActionType.SERV => "Service",
        DispatchJobActionType.OVHL => "Overhaul",
        DispatchJobActionType.PTRL => "Security",
        DispatchJobActionType.EMRG => "Emergency",
        _ => action.ToString()
    };

    public static string FormatAgencyLabel(EmergencyAgencyType agency) => agency switch
    {
        EmergencyAgencyType.POLICE => "Police",
        EmergencyAgencyType.FIRE => "Fire",
        EmergencyAgencyType.EMS => "EMS",
        EmergencyAgencyType.SAR => "SAR",
        _ => "All Agencies"
    };

    public static string FormatResponderGroupLabel(DispatchResponderGroup group) => group switch
    {
        DispatchResponderGroup.PLANT_WORKFORCE => "On-Site Plant Field Crew",
        DispatchResponderGroup.EXTERNAL_CONTRACTOR => "Specialist Contractor",
        DispatchResponderGroup.EMERGENCY_SERVICES => "Emergency Services (911 / USCG)",
        _ => "On-Site Plant Field Crew"
    };

    public static string FormatTierLabel(DispatchTargetTier tier) => tier switch
    {
        DispatchTargetTier.PLANT_WIDE => "Tier 1: Plant-Wide (Facility)",
        DispatchTargetTier.ASSET_LOCATION => "Tier 2: Asset / Unit / Location",
        DispatchTargetTier.CONTROLLER_SUBSYSTEM => "Tier 3: Subsystem / OT Controller",
        DispatchTargetTier.SENSOR => "Tier 4: Physical Sensor",
        _ => tier.ToString()
    };
    public string EffectiveWorkOrderTypeCode
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(WorkOrderTypeCode)) return WorkOrderTypeCode.Trim().ToUpperInvariant();
            return EffectiveWorkOrderGroup.ToLowerInvariant() switch
            {
                "security & patrol" => "SEC",
                "inspections & compliance" => "INS",
                "sensors & diagnostics" => "SEN",
                "turbine maintenance & repair" => "MNT",
                "grounds & facilities" => "GRD",
                "heavy mechanical & crane" => "HMC",
                "electrical & bess specialists" => "ELC",
                "civil & grounds" => "CIV",
                "police" => "POL",
                "fire department" => "FIR",
                "ems / medical" => "EMS",
                "search & rescue" => "SAR",
                _ => "GEN"
            };
        }
    }

    public string EffectiveWorkOrderRoleCode
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(WorkOrderRoleCode)) return WorkOrderRoleCode.Trim().ToUpperInvariant();
            return TemplateId.ToLowerInvariant() switch
            {
                "pw-security-patrol" => "PTRL",
                "pw-security-sentry" => "SNTY",
                "pw-security-test-inspection" => "TEST",
                "pw-nacelle-inspection" => "NACL",
                "pw-routine-compliance" => "COMP",
                "pw-emergency-safety-inspection" => "SAFE",
                "pw-sensor-inspect" => "INSP",
                "pw-sensor-test" => "TEST",
                "pw-sensor-service" => "SERV",
                "pw-cms-sensor-calibration" => "CMSL",
                "pw-gearbox-oil-service" => "GEAR",
                "pw-rotor-blade-service" => "ROTR",
                "pw-generator-service" => "GENR",
                "pw-brake-service" => "BRAK",
                "pw-yaw-nacelle-service" => "YAWN",
                "pw-yaw-brake-service" => "YBRK",
                "pw-fleet-yaw-brake-service" => "FYBK",
                "pw-yaw-motor-replacement" => "YMOT",
                "pw-nacelle-seal-repair" => "SEAL",
                "pw-converter-electrical-repair" => "CONV",
                "pw-grounds-facility-check" => "FCLY",
                "pw-ot-controller-inspect" => "INSP",
                "pw-ot-controller-test" => "TEST",
                "pw-ot-controller-service" => "CTRL",
                "ec-hv-ied-relay-service" => "IEDR",
                "ec-major-drivetrain-overhaul" => "DRVT",
                "ec-hv-electrical-contractor" => "HVSW",
                "ec-bess-oem-service" => "BESS",
                "ec-bess-rack-cell-refresh" => "RFRH",
                "ec-civil-culvert-earthworks" => "ROAD",
                "es-police-squad" => "SQUD",
                "es-police-k9" => "KNIN",
                "es-police-investigative" => "INVS",
                "es-fire-wildfire" => "BRSH",
                "es-fire-pumper" => "PUMP",
                "es-fire-ladder" => "LADR",
                "es-fire-aerial" => "AERI",
                "es-ems-ambulance" => "AMBL",
                "es-sar-harness" => "HARN",
                "es-sar-helicopter" => "HELI",
                _ => "TASK"
            };
        }
    }

    /// <summary>
    /// Standardized dropdown label prefixed with [{TYPE}-{ROLE}] for natural alphabetical grouping.
    /// </summary>
    public string CodedDisplayName => $"[{EffectiveWorkOrderTypeCode}-{EffectiveWorkOrderRoleCode}] {DisplayName}";

    /// <summary>
    /// Full Jira-style ticket title formatted as "[SHORT-CODE] - Detailed Title".
    /// </summary>
    public string FormattedTicketTitle => $"[{EffectiveWorkOrderTypeCode}-{EffectiveWorkOrderRoleCode}] - {DisplayName}";
    public override string ToString() => FormattedTicketTitle;
    public string EffectiveWorkOrderGroup
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(WorkOrderGroup)) return WorkOrderGroup;
            if (ResourceType == DispatchResourceType.EMERGENCY_SERVICES)
            {
                return EmergencyAgency switch
                {
                    EmergencyAgencyType.POLICE => "Police",
                    EmergencyAgencyType.FIRE => "Fire Department",
                    EmergencyAgencyType.EMS => "EMS / Medical",
                    EmergencyAgencyType.SAR => "Search & Rescue",
                    _ => "Emergency Services"
                };
            }
            if (ResourceType == DispatchResourceType.EXTERNAL_CONTRACTOR)
            {
                return MappedSubsystem switch
                {
                    WorkOrderSubsystem.MV_FEEDER_SUBSTATION or WorkOrderSubsystem.BESS_PCS => "Electrical & BESS Specialists",
                    WorkOrderSubsystem.CIVIL_ROAD_PAD => "Civil & Grounds",
                    _ => "Heavy Mechanical & Crane"
                };
            }
            if (TemplateId.StartsWith("pw-security-", StringComparison.OrdinalIgnoreCase))
            {
                return "Security & Patrol";
            }
            return MappedWorkType switch
            {
                WorkOrderType.LONGEVITY_INSPECTION or WorkOrderType.ROUTINE_COMPLIANCE or WorkOrderType.EMERGENCY_SAFETY_INSPECTION => "Inspections & Compliance",
                WorkOrderType.CIVIL_REPAIR => "Grounds & Facilities",
                _ => MappedSubsystem == WorkOrderSubsystem.CMS_ANCILLARY ? "Sensors & Diagnostics" : "Turbine Maintenance & Repair"
            };
        }
    }
}

public sealed record CrewUnitDefinition(
    string CrewId,
    string DisplayName,
    DispatchResourceType ResourceType,
    EmergencyAgencyType EmergencyAgency,
    EmergencyUnitRole EmergencyRole,
    string HomeStation,
    int BaseEtaMin,
    bool IsRemoteMutualAid,
    double WeatherWindLimitMps,
    string? UnitCode = null,
    CrewExperienceTier? ExperienceTier = null);

public sealed record DispatchCatalogPreset(
    string SchemaVersion,
    string CatalogId,
    int MaxHireablePlantCrews,
    IReadOnlyList<SiteLocationDefinition> Locations,
    IReadOnlyList<DispatchOrderTemplate> DispatchTypes,
    IReadOnlyList<CrewUnitDefinition> InitialCrewRoster);

public sealed record CrewUnitState(
    string CrewId,
    string DisplayName,
    DispatchResourceType ResourceType,
    EmergencyAgencyType EmergencyAgency,
    EmergencyUnitRole EmergencyRole,
    string HomeStation,
    int BaseEtaMin,
    bool IsRemoteMutualAid,
    double WeatherWindLimitMps,
    CrewOperationalStatus Status = CrewOperationalStatus.NOMINAL,
    double FatiguePct = 0.0,
    int CooldownTicksRemaining = 0,
    string? AssignedWorkOrderId = null,
    string? AssignedLocationId = null,
    string? CurrentTaskSummary = null,
    int ActiveConcurrentRemoteCount = 0,
    string? UnitCode = null,
    string? CustomName = null,
    CrewExperienceTier ExperienceTier = CrewExperienceTier.WIND_TECH_2,
    CrewReadinessStage ReadinessStage = CrewReadinessStage.DEVELOPING,
    double HourlyPayrollUsd = 145.0)
{
    public const int MaxCustomNameLength = 40;

    public bool CanRename => ResourceType == DispatchResourceType.PLANT_WORKFORCE;

    public string EffectiveUnitCode => !string.IsNullOrWhiteSpace(UnitCode)
        ? UnitCode!.Trim().ToUpperInvariant()
        : InferDefaultUnitCode(CrewId, ResourceType, EmergencyAgency, IsRemoteMutualAid);

    public string EffectiveDisplayName =>
        CanRename && !string.IsNullOrWhiteSpace(CustomName)
            ? CustomName!.Trim()
            : (IsRemoteMutualAid ? "Remote Emergency Services" : DisplayName);

    public string HeaderPrefix => ResourceType switch
    {
        DispatchResourceType.PLANT_WORKFORCE => $"CREW {EffectiveUnitCode} // ",
        DispatchResourceType.EXTERNAL_CONTRACTOR => $"CONTRACTOR {EffectiveUnitCode} // ",
        _ => IsRemoteMutualAid
            ? $"MUTUAL AID {EffectiveUnitCode} // "
            : $"EMERGENCY {EffectiveUnitCode} // "
    };

    public static string? SanitizeCustomName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var filtered = new string(raw.Trim().Where(static c => !char.IsControl(c)).ToArray()).Trim();
        if (filtered.Length == 0) return null;
        return filtered.Length > MaxCustomNameLength ? filtered[..MaxCustomNameLength].TrimEnd() : filtered;
    }

    public static string InferDefaultUnitCode(
        string crewId,
        DispatchResourceType resourceType,
        EmergencyAgencyType emergencyAgency,
        bool isRemoteMutualAid)
    {
        if (isRemoteMutualAid || string.Equals(crewId, "remote-ems-pool", StringComparison.OrdinalIgnoreCase))
        {
            return "MA-01";
        }

        if (string.Equals(crewId, "plant-crew-alpha", StringComparison.OrdinalIgnoreCase)) return "PLT-01";
        if (string.Equals(crewId, "contractor-crane-1", StringComparison.OrdinalIgnoreCase)) return "EXT-01";
        if (string.Equals(crewId, "contractor-hv-1", StringComparison.OrdinalIgnoreCase)) return "EXT-02";
        if (string.Equals(crewId, "contractor-civil-1", StringComparison.OrdinalIgnoreCase)) return "EXT-03";
        if (string.Equals(crewId, "contractor-wind-tech-1", StringComparison.OrdinalIgnoreCase)) return "EXT-04";
        if (string.Equals(crewId, "pol-squad-1", StringComparison.OrdinalIgnoreCase)) return "PD-01";
        if (string.Equals(crewId, "pol-squad-2", StringComparison.OrdinalIgnoreCase)) return "PD-02";
        if (string.Equals(crewId, "pol-k9-1", StringComparison.OrdinalIgnoreCase)) return "PD-03";
        if (string.Equals(crewId, "pol-inv-1", StringComparison.OrdinalIgnoreCase)) return "PD-04";
        if (string.Equals(crewId, "fire-wildfire-1", StringComparison.OrdinalIgnoreCase)) return "FD-01";
        if (string.Equals(crewId, "fire-pumper-1", StringComparison.OrdinalIgnoreCase)) return "FD-02";
        if (string.Equals(crewId, "fire-ladder-1", StringComparison.OrdinalIgnoreCase)) return "FD-03";
        if (string.Equals(crewId, "fire-aerial-1", StringComparison.OrdinalIgnoreCase)) return "FD-04";
        if (string.Equals(crewId, "ems-amb-1", StringComparison.OrdinalIgnoreCase)) return "EMS-01";
        if (string.Equals(crewId, "ems-amb-2", StringComparison.OrdinalIgnoreCase)) return "EMS-02";
        if (string.Equals(crewId, "sar-harness-1", StringComparison.OrdinalIgnoreCase)) return "SAR-01";
        if (string.Equals(crewId, "sar-heli-1", StringComparison.OrdinalIgnoreCase)) return "SAR-02";

        if (resourceType == DispatchResourceType.PLANT_WORKFORCE)
        {
            int digits = ExtractTrailingDigits(crewId);
            return digits > 0 ? $"PLT-{digits:D2}" : "PLT-01";
        }

        if (resourceType == DispatchResourceType.EXTERNAL_CONTRACTOR)
        {
            int digits = ExtractTrailingDigits(crewId);
            return digits > 0 ? $"EXT-{digits:D2}" : "EXT-01";
        }

        string prefix = emergencyAgency switch
        {
            EmergencyAgencyType.POLICE => "PD",
            EmergencyAgencyType.FIRE => "FD",
            EmergencyAgencyType.EMS => "EMS",
            EmergencyAgencyType.SAR => "SAR",
            _ => "EMR"
        };
        int emgNum = ExtractTrailingDigits(crewId);
        return $"{prefix}-{(emgNum > 0 ? emgNum : 1):D2}";
    }

    private static int ExtractTrailingDigits(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return 0;
        int end = id.Length - 1;
        while (end >= 0 && !char.IsDigit(id[end])) end--;
        if (end < 0) return 0;
        int start = end;
        while (start > 0 && char.IsDigit(id[start - 1])) start--;
        return int.TryParse(id[start..(end + 1)], out int value) ? value : 0;
    }
}

public sealed record AuthorityFineNotice(
    string NoticeId,
    long Tick,
    int DayNumber,
    string AgencyName,
    string DispatchedLocationId,
    int OffenseNumberIn30Days,
    double FineAmountUsd,
    string Message);

public sealed record ElectricalAssetState(
    string AssetId,
    string DisplayName,
    string VoltageClass,
    string LinkedFeederOrScope,
    bool BreakerClosed = true,
    bool LotoLocked = false,
    bool Faulted = false,
    bool FireActive = false,
    bool EmergencyLockout = false,
    int LotoTransitionTicksRemaining = 0,
    bool? PendingLotoTarget = null);

public sealed record DispatchMobilizationBounds(
    int MinStagingMin,
    int MaxStagingMin,
    int MinTravelMin,
    int MaxTravelMin,
    int MaxTotalOnSiteMin);

public sealed record DispatchDemobReturnBounds(
    int MinDemobMin,
    int MaxDemobMin,
    int MinReturnMin,
    int MaxReturnMin);

/// <summary>
/// Pricing &amp; timing policy helpers shared between engine scheduling and the UI Dispatch preview.
/// </summary>
public static class DispatchPricingPolicy
{
    public const int MinScheduledLeadDays = 2;
    public const int MaxScheduledLeadDays = 7;
    public const int MaxExtraDiscountLeadDays = 7;
    public const double MaxExtraLeadDiscountPct = 0.10;
    public const double ScheduleCostMultiplier = 0.80;
    public const double NormalCostMultiplier = 1.15;
    public const double EmergencyCostMultiplier = 1.85;
    public const double EmergencyWorkDurationMultiplier = 0.75;
    public const double StagingCancellationFeeRatio = 0.10;
    public const double AbortedWorkPenaltyRatio = 0.40;
    public const double MinAbortedWorkPenaltyUsd = 875.0;

    public const int RemoteBaseEtaMin = 20;
    public const int RemoteEscalationPerUnitMin = 10;
    public const double ExternalContractorTimeMultiplier = 1.50;

    public const int PlantEmergencyStageMinMin = 5;
    public const int PlantEmergencyStageMaxMin = 15;
    public const int PlantEmergencyTravelMinMin = 10;
    public const int PlantEmergencyTravelMaxMin = 30;
    public const int PlantEmergencyTotalMaxMin = 45;

    public const int PlantNormalStageMinMin = 30;
    public const int PlantNormalStageMaxMin = 120;
    public const int PlantNormalTravelMinMin = 60;
    public const int PlantNormalTravelMaxMin = 120;
    public const int PlantNormalTotalMaxMin = 240;

    public const int PlantReturnTransitMinMin = 10;
    public const int PlantReturnTransitMaxMin = 20;
    public const int ContractorReturnTransitMinMin = 15;
    public const int ContractorReturnTransitMaxMin = 30;

    // Centralized ATS / station auxiliary bus load & per-source standby constants
    public const double StationAuxBaseLoadKw = 350.0;                  // 0.35 MW nominal station auxiliary bus reference
    public const double StationAuxControlHouseBaseKw = 300.0;          // Control-house SCADA, switchyard lighting & security/PIDS baseline
    public const double TurbineAuxStandbyCabinetKw = 8.0;              // Per energized non-LOTO turbine control cabinet & aviation lights
    public const double TurbineBladeHeaterActiveKw = 35.0;             // Per turbine actively heating blades (MANUAL_ON or cold/icing AUTO)
    public const double TurbineColdStandbyHeaterKw = 6.0;              // Per energized non-LOTO turbine cold trace heaters (< 5.0 C ambient)
    public const double TurbineNacelleHvacActiveKw = 14.0;             // Per energized non-LOTO turbine active nacelle HVAC cooling (>= 30.0 C)
    public const double SubstationXfmrOnafStage1Kw = 18.0;             // Main transformer ONAF cooling fans Stage 1 (>= 55.0 C top oil)
    public const double SubstationXfmrOnafStage2Kw = 36.0;             // Main transformer ONAF cooling fans Stage 2 (>= 68.0 C top oil)
    public const double SubstationXfmrOnafUpgradeExtraKw = 12.0;       // Extra cooling bank when SUB_TX_ONAF_COOLING is installed & active
    public const double UpsFloatChargeLoadKw = 25.0;                   // +25 kW ATS load while UPS-001 float-charges (< 99.5% SoC)
    public const double DieselRatedPowerKw = 1500.0;                   // 1.50 MW black-start diesel nameplate rating
    public const double DieselStandbyNoLoadKw = 20.0;                  // No-load standby draw during manual START_RUN
    public const double BessBlackStartStandbyKw = 20.0;                // PCS standby trickle draw in unused ISLANDED_BLACK_START
    public const double UpsStandbyTricklePctPerHour = 1.0;             // Inverter parasitic trickle draw in manual START_RUN
    public const double UpsStandardCapacityKwh = StationAuxBaseLoadKw / 0.18;    // ~1,944.44 kWh => 18.0%/hr at 350 kW
    public const double UpsUpgradedCapacityKwh = StationAuxBaseLoadKw / 0.0415;  // ~8,433.73 kWh => 4.15%/hr at 350 kW

    // Backup Diesel Generator sizing, consumption, service & reliability constants
    public const double DieselTankCapacityGal = 10_000.0;
    public const double DieselStationAuxLoadKw = StationAuxBaseLoadKw; // Alias retained for compatibility
    public const double DieselRatedSynchronousRpm = 1800.0;   // 60 Hz 4-pole synchronous standby diesel speed
    public const double DieselStarterBatteryNominalV = 26.4;  // 24 V DC starting battery float nominal voltage
    public const double DieselStarterBatteryFullChargeV = 27.2; // Alternator charging ceiling while diesel runs
    public const double DieselStarterBatteryMinCrankV = 21.0; // Below 21.0 V -> fails to start on crank
    public const double DieselStarterBatteryCrankDropV = 1.4; // Voltage sag on each crank attempt
    public const double DieselStarterBatteryAlternatorChargeVPerHour = 1.8; // Alternator recharge rate while running
    public const double DieselStarterBatteryIdleDecayVPerDay = 0.09; // Gradual idle self-discharge (~60d from 26.4 V -> 21.0 V)
    public const int DieselAtsRetransferDelayMinutes = 3;     // Stable grid + closed SUB-001 hold window before ATS auto-shutoff
    public const int DieselAtsStartDelayMinutes = 1;          // Confirmation hold on 125 V UPS before ATS cranks backup diesel
    public const double DieselFuelBurnPctPerHour = 0.28;      // ~28 gal/hr => ~14.88 days continuous runtime on 10,000 gal
    public const double DieselBessChargeMaxMw = (DieselRatedPowerKw - StationAuxBaseLoadKw) / 1000.0; // 1.15 MW baseline surplus
    public const double DieselBessChargeMaxExtraFuelMultiplier = 2.0;          // 1x base + up to +2x extra = 3x total fuel burn at 1.15 MW BESS charge
    public const double DieselBessChargeMaxExtraServiceWearMultiplier = 3.0;   // 1x base + up to +3x extra = 4x service wear at 1.15 MW BESS charge
    public const double DieselLifespanHours = 5_000.0;                         // Cumulative engine block overhaul life under normal station aux load
    public const double DieselBessChargeMaxExtraLifespanWearMultiplier = 5.0;  // 1x base + up to +5x extra = 6x permanent lifespan wear at 1.15 MW BESS charge
    public const double PrimeRatedDieselStrainPenaltyReductionRatio = 0.40;    // INF_BLACKSTART_DIESEL_UPG cuts extra BESS-charging strain & wear penalty by 40%
    public const double DieselTestFuelBurnPct = 0.70;         // ~70 gal consumed per load test
    public const double DieselTestRuntimeHours = 1.0;
    public const double DieselServiceIntervalHours = 720.0;   // 30 days continuous operation without service
    public const int DieselTestIntervalDays = 90;             // >90 days without test triggers 30% fail-to-start risk
    public const double DieselUntestedFailToStartProbability = 0.30;
    public const double DieselBulkPricePerGallonUsd = 3.25;   // Off-road dyed ULSD bulk pricing
    public const double DieselDeliveryBaseFeeUsd = 450.0;

    public static (double GallonsNeeded, double TotalCostUsd) ComputeDieselRefuelPricing(
        double currentFuelPct,
        double tankCapacityGal = DieselTankCapacityGal,
        DispatchPriority priority = DispatchPriority.NORMAL,
        int scheduledLeadDays = MinScheduledLeadDays)
    {
        double missingPct = Math.Clamp(100.0 - Math.Clamp(currentFuelPct, 0.0, 100.0), 0.0, 100.0);
        double capacity = Math.Max(1_000.0, tankCapacityGal);
        double gallons = Math.Round((missingPct / 100.0) * capacity, 0);
        double deliveryMult = priority switch
        {
            DispatchPriority.SCHEDULE => ScheduleCostMultiplier * (1.0 - ComputeLeadTimeAdditionalDiscountPct(scheduledLeadDays)),
            DispatchPriority.EMERGENCY => EmergencyCostMultiplier,
            _ => NormalCostMultiplier
        };
        double fuelCost = gallons * DieselBulkPricePerGallonUsd;
        double deliveryFee = DieselDeliveryBaseFeeUsd * deliveryMult;
        return (gallons, Math.Round(fuelCost + deliveryFee, 0));
    }

    public static int ComputeEffectiveWorkDurationTicks(int baseWorkDurationTicks, DispatchPriority priority)
    {
        int clampedBase = Math.Max(1, baseWorkDurationTicks);
        return priority == DispatchPriority.EMERGENCY
            ? Math.Max(1, (int)Math.Round(clampedBase * EmergencyWorkDurationMultiplier))
            : clampedBase;
    }

    public static double ComputeOshaProceduralFineUsd(int offenseNumberIn30Days) => offenseNumberIn30Days switch
    {
        <= 1 => 15_000.0,
        2 => 30_000.0,
        _ => 50_000.0
    };

    public static DispatchDemobReturnBounds ComputeDemobAndReturnBounds(
        DispatchResourceType resourceType,
        bool requiresVehicleExit,
        double stagingDelayMultiplier = 1.0,
        int? demobBaseMinutes = null,
        double roadMultiplier = 1.0,
        bool skipReturnTransit = false)
    {
        if (skipReturnTransit || resourceType == DispatchResourceType.EMERGENCY_SERVICES)
        {
            return new DispatchDemobReturnBounds(0, 0, 0, 0);
        }

        double road = Math.Max(1.0, roadMultiplier);
        bool isContractor = resourceType == DispatchResourceType.EXTERNAL_CONTRACTOR;
        int minReturn = Math.Max(5, (int)Math.Round((isContractor ? ContractorReturnTransitMinMin : PlantReturnTransitMinMin) * road));
        int maxReturn = Math.Max(minReturn, (int)Math.Round((isContractor ? ContractorReturnTransitMaxMin : PlantReturnTransitMaxMin) * road));

        if (!requiresVehicleExit || demobBaseMinutes == 0)
        {
            return new DispatchDemobReturnBounds(0, 0, minReturn, maxReturn);
        }

        double stageMult = Math.Clamp(stagingDelayMultiplier <= 0.0 ? 1.0 : stagingDelayMultiplier, 0.5, 4.0);
        int baseLo = demobBaseMinutes.HasValue ? Math.Clamp(demobBaseMinutes.Value - 2, 10, 15) : 10;
        int baseHi = demobBaseMinutes.HasValue ? Math.Clamp(demobBaseMinutes.Value + 3, baseLo, 15) : 15;
        int minDemob = Math.Max(5, (int)Math.Round(baseLo * stageMult));
        int maxDemob = Math.Max(minDemob, (int)Math.Round(baseHi * stageMult));
        return new DispatchDemobReturnBounds(minDemob, maxDemob, minReturn, maxReturn);
    }

    public static DispatchMobilizationBounds ComputeMobilizationBounds(
        DispatchResourceType resourceType,
        DispatchPriority priority,
        double plantStaminaPct = 80.0,
        double roadMultiplier = 1.0,
        bool isRapidSecurity = false,
        double stagingDelayMultiplier = 1.0)
    {
        double road = Math.Max(1.0, roadMultiplier);
        bool isContractor = resourceType == DispatchResourceType.EXTERNAL_CONTRACTOR;
        double contractorMult = isContractor ? ExternalContractorTimeMultiplier : 1.0;
        double stageMult = Math.Clamp(stagingDelayMultiplier <= 0.0 ? 1.0 : stagingDelayMultiplier, 0.5, 4.0);

        if (priority == DispatchPriority.EMERGENCY)
        {
            int baseMaxStage = Math.Max(5, (int)Math.Round(PlantEmergencyStageMaxMin * contractorMult));
            int minStage = Math.Max(5, (int)Math.Round(PlantEmergencyStageMinMin * contractorMult * stageMult));
            int maxStage = Math.Max(minStage, (int)Math.Round(PlantEmergencyStageMaxMin * contractorMult * stageMult));
            int minTravel = Math.Max(5, (int)Math.Round(PlantEmergencyTravelMinMin * contractorMult * road));
            int maxTravel = Math.Max(minTravel, (int)Math.Round(PlantEmergencyTravelMaxMin * contractorMult * road));
            int extraStage = Math.Max(0, maxStage - baseMaxStage);
            int maxTotal = (int)Math.Round(PlantEmergencyTotalMaxMin * contractorMult * road) + extraStage;
            return new DispatchMobilizationBounds(minStage, maxStage, minTravel, maxTravel, Math.Max(maxStage + minTravel, maxTotal));
        }

        double staminaMult = resourceType == DispatchResourceType.PLANT_WORKFORCE
            ? ComputePlantCrewNormalTimeMultiplier(plantStaminaPct)
            : 1.0;

        if (isRapidSecurity)
        {
            int minStage = Math.Max(5, (int)Math.Round(5 * contractorMult * staminaMult * stageMult));
            int maxStage = Math.Max(minStage, (int)Math.Round(15 * contractorMult * staminaMult * stageMult));
            int minTravel = Math.Max(5, (int)Math.Round(10 * contractorMult * staminaMult * road));
            int maxTravel = Math.Max(minTravel, (int)Math.Round(20 * contractorMult * staminaMult * road));
            return new DispatchMobilizationBounds(minStage, maxStage, minTravel, maxTravel, maxStage + maxTravel);
        }

        int baseNormMaxStage = Math.Max(10, (int)Math.Round(PlantNormalStageMaxMin * contractorMult * staminaMult));
        int normMinStage = Math.Max(10, (int)Math.Round(PlantNormalStageMinMin * contractorMult * staminaMult * stageMult));
        int normMaxStage = Math.Max(normMinStage, (int)Math.Round(PlantNormalStageMaxMin * contractorMult * staminaMult * stageMult));
        int normMinTravel = Math.Max(15, (int)Math.Round(PlantNormalTravelMinMin * contractorMult * staminaMult * road));
        int normMaxTravel = Math.Max(normMinTravel, (int)Math.Round(PlantNormalTravelMaxMin * contractorMult * staminaMult * road));
        int normExtraStage = Math.Max(0, normMaxStage - baseNormMaxStage);
        int normMaxTotal = (int)Math.Round(PlantNormalTotalMaxMin * contractorMult * staminaMult * road) + normExtraStage;
        return new DispatchMobilizationBounds(normMinStage, normMaxStage, normMinTravel, normMaxTravel, Math.Max(normMaxStage + normMinTravel, normMaxTotal));
    }

    /// <summary>
    /// On-site Plant Workforce NORMAL dispatch speed boost based on crew stamina:
    /// &gt; 98% stamina = +0.5x (50% faster / 0.50x response time),
    /// &gt; 90% stamina = +0.4x (40% faster / 0.60x response time),
    /// &gt; 80% stamina = +0.3x (30% faster / 0.70x response time),
    /// &lt;= 80% stamina = 0.0 (baseline response time).
    /// </summary>
    public static double ComputePlantCrewNormalSpeedBoost(double staminaPct)
    {
        if (staminaPct > 98.0) return 0.50;
        if (staminaPct > 90.0) return 0.40;
        if (staminaPct > 80.0) return 0.30;
        return 0.0;
    }

    /// <summary>
    /// Response-time multiplier corresponding to <see cref="ComputePlantCrewNormalSpeedBoost"/> (e.g. 0.70, 0.60, 0.50).
    /// </summary>
    public static double ComputePlantCrewNormalTimeMultiplier(double staminaPct) =>
        Math.Round(1.0 - ComputePlantCrewNormalSpeedBoost(staminaPct), 2);

    /// <summary>
    /// Additional lead-time discount stacked on top of the scheduled rate:
    /// 2 days = 0%, scaling linearly (+2%/day) up to 10% additional discount at 7 days.
    /// </summary>
    public static double ComputeLeadTimeAdditionalDiscountPct(int scheduledLeadDays)
    {
        int clamped = Math.Clamp(scheduledLeadDays, MinScheduledLeadDays, MaxScheduledLeadDays);
        if (clamped <= MinScheduledLeadDays) return 0.0;
        if (clamped >= MaxExtraDiscountLeadDays) return MaxExtraLeadDiscountPct;

        double span = MaxExtraDiscountLeadDays - MinScheduledLeadDays; // 5 days (2 -> 7)
        return Math.Round(((clamped - MinScheduledLeadDays) / span) * MaxExtraLeadDiscountPct, 4);
    }

    public static double ComputeEstimatedCostUsd(
        DispatchOrderTemplate template,
        DispatchPriority priority,
        int scheduledLeadDays = MinScheduledLeadDays)
    {
        if (template.ResourceType == DispatchResourceType.EMERGENCY_SERVICES)
        {
            return 0.0;
        }

        double mult = priority switch
        {
            DispatchPriority.SCHEDULE => ScheduleCostMultiplier * (1.0 - ComputeLeadTimeAdditionalDiscountPct(scheduledLeadDays)),
            DispatchPriority.EMERGENCY => EmergencyCostMultiplier,
            _ => NormalCostMultiplier
        };

        return Math.Round(template.BaseCostUsd * mult, 2);
    }

    public static double ComputeCancellationFeeUsd(WorkOrderRecord wo)
    {
        if (wo.ResourceType == DispatchResourceType.EMERGENCY_SERVICES)
        {
            return 0.0;
        }

        return wo.Status is WorkOrderStatus.STAGING or WorkOrderStatus.EN_ROUTE_STAGING
            ? Math.Round(wo.EstimatedCostUsd * StagingCancellationFeeRatio, 2)
            : 0.0;
    }

    public static bool IsWorkOrderNotYetStarted(WorkOrderStatus status) =>
        status is WorkOrderStatus.PENDING_APPROVAL
            or WorkOrderStatus.SCHEDULED
            or WorkOrderStatus.STAGING
            or WorkOrderStatus.EN_ROUTE_STAGING
            or WorkOrderStatus.QUEUED
            or WorkOrderStatus.WAITING_OFFLINE_WINDOW
            or WorkOrderStatus.WAITING_WEATHER_GATE
            or WorkOrderStatus.WAITING_PARTS_OR_CRANE
            or WorkOrderStatus.EMERGENCY_HOLD;

    public static double ComputeAbortedWorkPenaltyUsd(double interruptedOrderCostUsd) =>
        Math.Round(Math.Max(MinAbortedWorkPenaltyUsd, interruptedOrderCostUsd * AbortedWorkPenaltyRatio), 2);

    public static int ComputeRemoteMutualAidEtaMin(int activeRemoteCount, double roadMultiplier = 1.0) =>
        Math.Max(RemoteBaseEtaMin, (int)Math.Round((RemoteBaseEtaMin + (RemoteEscalationPerUnitMin * Math.Max(0, activeRemoteCount))) * Math.Max(1.0, roadMultiplier)));

    /// <summary>
    /// Resolves the standardized short 2–3 letter SCADA resource prefix for a work order:
    /// PLT (Plant Workforce), EXT (External Contractor), CPX (Capital Expansion),
    /// PD (Police), FD (Fire), EMS (Medical), SAR (Search &amp; Rescue).
    /// </summary>
    public static string ResolveResourcePrefix(WorkOrderRecord wo)
    {
        if (wo.IsCapitalExpansion)
        {
            return "CPX";
        }

        if (wo.ResourceType == DispatchResourceType.EMERGENCY_SERVICES)
        {
            return wo.EmergencyAgency switch
            {
                EmergencyAgencyType.POLICE => "PD",
                EmergencyAgencyType.FIRE => "FD",
                EmergencyAgencyType.EMS => "EMS",
                EmergencyAgencyType.SAR => "SAR",
                _ => "911"
            };
        }

        return wo.ResourceType == DispatchResourceType.EXTERNAL_CONTRACTOR ? "EXT" : "PLT";
    }

    /// <summary>
    /// Allocates the next sequential two-digit dispatched unit callsign (e.g., PD-01, PD-02, SAR-01, PLT-01, EXT-01)
    /// across currently active (non-terminal) work orders for that prefix so the first unit assigned to an incident
    /// is always -01 regardless of specific vehicle/squad subtype.
    /// </summary>
    public static string AllocateNextUnitCallsign(WorkOrderRecord wo, IReadOnlyList<WorkOrderRecord> existingOrders)
    {
        string prefix = ResolveResourcePrefix(wo);
        string tag = prefix + "-";
        int maxActive = 0;

        foreach (var existing in existingOrders)
        {
            if (existing.Status is WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED)
            {
                continue;
            }
            if (string.Equals(existing.WorkOrderId, wo.WorkOrderId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (string.IsNullOrWhiteSpace(existing.AssignedUnitCallsign)
                || !existing.AssignedUnitCallsign.StartsWith(tag, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (int.TryParse(existing.AssignedUnitCallsign[tag.Length..], out int num) && num > maxActive)
            {
                maxActive = num;
            }
        }

        return $"{prefix}-{maxActive + 1:D2}";
    }

    public static IReadOnlyList<ElectricalAssetState> CreateDefaultElectricalAssets() =>
    [
        new("SUB-001", "Central Switchyard & Main Substation", "34.5 kV → 138 kV", "POI Main HV Breaker"),
        new("ATS-001", "Automatic Transfer Switch", "480 V AC / 125 V DC", "Station Aux Bus Tie"),
        new("UPS-001", "Station Emergency UPS", "125 V DC", "DC Bank & Charger"),
        new("GEN-001", "Backup Diesel Generator Tie Breaker", "480 V / 34.5 kV Aux", "1.5 MW Black-Start Genset"),
        new("BES-001", "BESS Main Power Breaker", "34.5 kV AC", "LFP Yard Grid Tie"),
        new("BES-AUX", "BESS-to-ATS Aux Isolator", "480 V AC", "Prevents ATS Back-Feed During LOTO"),
        new("FDR-001", "MV Collector Feeder A (South Line)", "34.5 kV AC", "FDR-001"),
        new("FDR-002", "MV Collector Feeder B (North Line)", "34.5 kV AC", "FDR-002")
    ];
}

/// <summary>
/// Data-driven supply-chain lead time, expedite freight, and Heavy Crane / Offshore Jack-Up Vessel mobilization specs (BL-011 / BL-041).
/// Routine consumables and sensors remain seamlessly auto-stocked in the background.
/// </summary>
public sealed record MajorComponentLogisticsSpec(
    string ComponentName,
    int NormalDeliveryMinutes,
    double ExpediteFeeUsd,
    bool RequiresHeavyCrane,
    int CraneMobilizationMinutes,
    double DailyStandbyRateUsd,
    string CraneAssetLabel)
{
    public int ExpeditedDeliveryMinutes => Math.Max(60, NormalDeliveryMinutes / 2);
}

public static class MajorComponentLogisticsCatalog
{
    public const int OnshoreCraneMobilizationMin = 720;     // 12 hours
    public const int OffshoreJackUpMobilizationMin = 1440;  // 24 hours
    public const double OnshoreDailyStandbyUsd = 9_500.0;
    public const double OffshoreDailyStandbyUsd = 38_000.0;

    public static MajorComponentLogisticsSpec? ResolveForOrder(
        string? templateId,
        WorkOrderType workType,
        WorkOrderSubsystem subsystem,
        SiteAccessMode siteAccessMode,
        bool explicitHeavyCrane = false)
    {
        if (string.Equals(templateId, "ec-bess-rack-cell-refresh", StringComparison.OrdinalIgnoreCase))
        {
            // External BESS specialist crew brings replacement LFP cell modules directly on arrival.
            return null;
        }

        bool isMajorTemplate = string.Equals(templateId, "ec-major-drivetrain-overhaul", StringComparison.OrdinalIgnoreCase);
        bool isMajor = isMajorTemplate || workType == WorkOrderType.MAJOR_COMPONENT_SWAP || explicitHeavyCrane;
        if (!isMajor) return null;

        bool offshore = siteAccessMode == SiteAccessMode.OFFSHORE;
        int craneMobMin = offshore ? OffshoreJackUpMobilizationMin : OnshoreCraneMobilizationMin;
        double standbyRate = offshore ? OffshoreDailyStandbyUsd : OnshoreDailyStandbyUsd;
        string craneLabel = offshore ? "Offshore WTIV Jack-Up Vessel" : "600-Ton Heavy Crawler Crane";

        return subsystem switch
        {
            WorkOrderSubsystem.ROTOR_BLADES_PITCH => new MajorComponentLogisticsSpec(
                "Composite Rotor Blade Assembly", 2160, 14_000.0, true, craneMobMin, standbyRate, craneLabel),
            WorkOrderSubsystem.GENERATOR_STATOR => new MajorComponentLogisticsSpec(
                "Generator Stator Core", 2520, 16_000.0, true, craneMobMin, standbyRate, craneLabel),
            WorkOrderSubsystem.MV_FEEDER_SUBSTATION => new MajorComponentLogisticsSpec(
                "138kV Main Transformer Bushing", 1800, 12_000.0, true, craneMobMin, standbyRate, craneLabel),
            WorkOrderSubsystem.BESS_PCS => new MajorComponentLogisticsSpec(
                "BESS PCS Power Module", 1440, 9_500.0, false, 0, 0.0, string.Empty),
            _ => new MajorComponentLogisticsSpec(
                "Main Gearbox & Drivetrain Assembly", 2880, 18_500.0, true, craneMobMin, standbyRate, craneLabel)
        };
    }

    public static MajorComponentLogisticsSpec CreateConstructionCraneSpec(SiteAccessMode siteAccessMode, double craneRateMultiplier = 1.0)
    {
        bool offshore = siteAccessMode == SiteAccessMode.OFFSHORE;
        int craneMobMin = offshore ? OffshoreJackUpMobilizationMin : OnshoreCraneMobilizationMin;
        double standbyRate = Math.Round((offshore ? OffshoreDailyStandbyUsd : OnshoreDailyStandbyUsd) * Math.Max(0.5, craneRateMultiplier), 2);
        string craneLabel = offshore ? "Offshore WTIV Jack-Up Vessel" : "600-Ton Heavy Crawler Crane";
        return new MajorComponentLogisticsSpec(
            "Wind Turbine Tower, Nacelle & Rotor Kit",
            NormalDeliveryMinutes: 0,
            ExpediteFeeUsd: 0.0,
            RequiresHeavyCrane: true,
            CraneMobilizationMinutes: craneMobMin,
            DailyStandbyRateUsd: standbyRate,
            CraneAssetLabel: craneLabel);
    }
}

/// <summary>
/// Shared pricing &amp; map-scaled 4-tier Substation capacity rules for BL-041 Plant Construction &amp; Expansion.
/// Baselines match the Nebraska 48-pad map (1.00x) and scale proportionally with each map's MaxPads
/// and EconomyProfile CapEx multipliers (with Tier 0 greenfield support on FROM_SCRATCH maps).
/// </summary>
public static class ExpansionPricingPolicy
{
    public const int MaxSubstationTier = 4;
    public const double BaselineMaxPads = 48.0;
    public const double FederalPtcUsdPerMwh = 27.50;
    public const double FederalPtcEligibilityOperatingHours = 87_600.0;

    public static double ComputeMapSizeScale(int mapMaxPads) =>
        Math.Clamp(Math.Max(1, mapMaxPads) / BaselineMaxPads, 0.25, 1.50);

    public static double ComputeBlendedTurbineCapexMultiplier(WindPark.Contracts.Presets.MapEconomyProfile economy) =>
        (0.70 * Math.Max(0.5, economy.TurbineBuildCapexMultiplier))
        + (0.30 * Math.Max(0.5, economy.FoundationCapexMultiplier));

    public static double ComputeTurbineCapexUsd(WindPark.Contracts.Presets.TurbineModelPreset model, WindPark.Contracts.Presets.MapPreset map) =>
        Math.Round(model.CapexUsd * ComputeBlendedTurbineCapexMultiplier(map.EconomyProfile), 0);

    /// <summary>
    /// Health-scaled salvage/trade-in credit when repowering an existing commissioned turbine (BL-060):
    /// 20% of retired unit baseline CAPEX at 0% health scaling linearly up to 40% at 100% health.
    /// </summary>
    public static double ComputeTurbineSalvageCreditUsd(
        WindPark.Contracts.Presets.TurbineModelPreset retiredModel,
        WindPark.Contracts.Presets.MapPreset map,
        double overallHealthPct)
    {
        double healthRatio = Math.Clamp(overallHealthPct / 100.0, 0.0, 1.0);
        double salvageRate = 0.20 + (0.20 * healthRatio);
        double baselineCapex = ComputeTurbineCapexUsd(retiredModel, map);
        return Math.Round(baselineCapex * salvageRate, 0);
    }

    public static (double GrossCapexUsd, double SalvageCreditUsd, double NetCapexUsd) ComputeTurbineRepowerPricing(
        WindPark.Contracts.Presets.TurbineModelPreset targetModel,
        WindPark.Contracts.Presets.TurbineModelPreset? retiredModel,
        WindPark.Contracts.Presets.MapPreset map,
        double currentHealthPct)
    {
        double gross = ComputeTurbineCapexUsd(targetModel, map);
        double salvage = retiredModel is not null
            ? ComputeTurbineSalvageCreditUsd(retiredModel, map, currentHealthPct)
            : 0.0;
        double net = Math.Max(0.0, gross - salvage);
        return (gross, salvage, net);
    }

    public static (bool Eligible, string? BlockedReason) CheckTurbineModelEligibility(
        WindPark.Contracts.Presets.TurbineModelPreset model,
        WindPark.Contracts.Presets.MapPreset map,
        int substationTier)
    {
        string mapMode = string.IsNullOrWhiteSpace(map.SiteAccessMode) ? "ONSHORE" : map.SiteAccessMode;
        string modelMode = string.IsNullOrWhiteSpace(model.SiteAccessMode) ? "ONSHORE" : model.SiteAccessMode;
        if (!string.Equals(modelMode, mapMode, StringComparison.OrdinalIgnoreCase))
        {
            return (false, $"{model.DisplayName} is engineered for {modelMode} sites and cannot be installed on this {mapMode} map.");
        }

        if (map.MaxRotorDiameterM.HasValue && model.RotorDiameterM > map.MaxRotorDiameterM.Value + 0.01)
        {
            return (false, $"Rotor diameter ({model.RotorDiameterM:F0}m) exceeds {map.UsState} site corridor limit ({map.MaxRotorDiameterM.Value:F0}m max).");
        }

        if (model.IsMegaClass && !map.AllowMegaTurbines)
        {
            return (false, $"Mega-Class turbines are not permitted on {map.DisplayName}.");
        }

        int reqTier = Math.Clamp(model.RequiredSubstationTier, 1, MaxSubstationTier);
        if (substationTier < reqTier)
        {
            return (false, reqTier >= MaxSubstationTier
                ? $"Requires maximum Substation Tier {MaxSubstationTier} buildout first to support Mega-Class turbines."
                : $"Requires Substation Tier {reqTier} (current: Tier {substationTier}).");
        }

        return (true, null);
    }

    public static double ComputeBessBlockCapexUsd(BessExpansionBlockSpec spec, double turbineBuildCapexMultiplier = 1.0) =>
        Math.Round(spec.CapExUsd * Math.Clamp(turbineBuildCapexMultiplier, 0.75, 2.25), 0);

    public static double ComputeBessRackCapexUsd(WindPark.Contracts.Presets.BessExpansionSlotPreset slot, WindPark.Contracts.Presets.MapPreset map) =>
        Math.Round(slot.BaseCapexUsd * Math.Clamp(map.EconomyProfile.TurbineBuildCapexMultiplier, 0.75, 2.25), 0);

    public const double BessMajorOverhaulFloorUsd = 110_000.0;

    public static double ComputeBessRackCellRefreshCostUsd(double initialRackCapexUsd, double templateBaseCostUsd = BessMajorOverhaulFloorUsd) =>
        Math.Round(Math.Max(templateBaseCostUsd, initialRackCapexUsd * 0.50), 0);

    public static double ComputeSubstationUpgradeCapexUsd(int targetTier, WindPark.Contracts.Presets.MapPreset map)
    {
        double baseCost = targetTier switch
        {
            1 => 220_000.0,
            2 => 420_000.0,
            3 => 850_000.0,
            4 => 1_650_000.0,
            _ => 0.0
        };
        if (baseCost <= 0.0) return 0.0;
        double sizeScale = ComputeMapSizeScale(map.MaxPads);
        double scaled = baseCost * sizeScale * Math.Max(0.5, map.EconomyProfile.FoundationCapexMultiplier);
        return Math.Round(scaled / 5_000.0, MidpointRounding.AwayFromZero) * 5_000.0;
    }

    /// <summary>
    /// Canonical substation construction/upgrade duration in simulated minutes (matches upgrade-catalog.json "6 to 12 hr"):
    /// Tier 1 (greenfield): 360 min (6h), Tier 2: 480 min (8h), Tier 3: 600 min (10h), Tier 4: 720 min (12h).
    /// </summary>
    public static int GetSubstationUpgradeDurationTicks(int targetTier) => targetTier switch
    {
        1 => 360,
        2 => 480,
        3 => 600,
        4 => 720,
        _ => 360
    };

    public static int GetMaxHireablePlantCrewsForTier(int substationTier, int mapMaxPads = 48)
    {
        if (substationTier <= 0) return 0;
        double scale = ComputeMapSizeScale(mapMaxPads);
        return substationTier switch
        {
            1 => Math.Max(2, (int)Math.Round(5.0 * scale, MidpointRounding.AwayFromZero)),
            2 => Math.Max(3, (int)Math.Round(10.0 * scale, MidpointRounding.AwayFromZero)),
            3 => Math.Max(4, (int)Math.Round(15.0 * scale, MidpointRounding.AwayFromZero)),
            _ => Math.Max(6, (int)Math.Round(25.0 * scale, MidpointRounding.AwayFromZero))
        };
    }

    public static int GetMaxTurbinesForTier(int substationTier, int mapMaxPads = 48, int? startingTurbineCount = null)
    {
        if (substationTier <= 0) return 0;
        int maxPads = Math.Max(1, mapMaxPads);
        if (substationTier >= MaxSubstationTier) return maxPads;

        double scale = ComputeMapSizeScale(maxPads);
        int baseLimit = substationTier switch
        {
            1 => Math.Max(1, (int)Math.Round(10.0 * scale, MidpointRounding.AwayFromZero)),
            2 => Math.Max(2, (int)Math.Round(20.0 * scale, MidpointRounding.AwayFromZero)),
            _ => Math.Max(3, (int)Math.Round(30.0 * scale, MidpointRounding.AwayFromZero))
        };

        int capped = Math.Min(maxPads, baseLimit);
        // Aged legacy farms (e.g., California with 18 starter units on a 24-pad map) start at Tier 3 covering their existing fleet.
        if (substationTier == 3 && startingTurbineCount.HasValue && startingTurbineCount.Value > capped)
        {
            return Math.Min(maxPads, startingTurbineCount.Value);
        }

        return capped;
    }

    public static (double MaxPowerMw, double MaxEnergyMwh, int MaxContainers) GetMaxBessCeilingsForTier(int substationTier, int mapMaxPads = 48)
    {
        if (substationTier <= 0) return (0.0, 0.0, 0);
        double scale = ComputeMapSizeScale(mapMaxPads);
        var (basePower, baseEnergy) = Math.Clamp(substationTier, 1, MaxSubstationTier) switch
        {
            1 => (6.0, 20.0),
            2 => (10.0, 30.0),
            3 => (15.0, 40.0),
            _ => (25.0, 60.0)
        };

        double scaledPower = Math.Max(4.0, Math.Round(basePower * scale, MidpointRounding.AwayFromZero));
        double scaledEnergy = Math.Max(4.0, Math.Round((baseEnergy * scale) / 2.0, MidpointRounding.AwayFromZero) * 2.0);
        int maxContainers = (int)Math.Ceiling(scaledEnergy / 2.0);
        return (scaledPower, scaledEnergy, maxContainers);
    }

    public static int ResolveRequiredSubstationTierForPad(int padIndex, int mapMaxPads, int? startingTurbineCount = null)
    {
        for (int tier = 1; tier <= MaxSubstationTier; tier++)
        {
            if (padIndex <= GetMaxTurbinesForTier(tier, mapMaxPads, startingTurbineCount))
            {
                return tier;
            }
        }
        return MaxSubstationTier;
    }
}

/// <summary>
/// Canonical normalizer mapping subcomponent targets (e.g., individual BESS racks BES-101..BES-199)
/// to their owning electrical breaker/asset ID so Work/Fleet and Plant/BESS engines stay aligned
/// without cross-engine imports.
/// </summary>
public static class ElectricalAssetTargetNormalizer
{
    public static string NormalizeToElectricalAssetId(string? targetEntityId)
    {
        string trimmed = targetEntityId?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        if (string.Equals(trimmed, "BES-001", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("BES-1", StringComparison.OrdinalIgnoreCase))
        {
            return "BES-001";
        }

        return trimmed;
    }

    public static bool IsBessPowerTarget(string? targetEntityId) =>
        string.Equals(NormalizeToElectricalAssetId(targetEntityId), "BES-001", StringComparison.OrdinalIgnoreCase);
}
