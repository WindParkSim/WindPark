using WindPark.Contracts.Presets;

namespace WindPark.Contracts.Domains;

/// <summary>
/// Shared pricing &amp; map-scaled 4-tier Substation capacity rules for BL-041 / BL-108 / BL-177 Plant Construction &amp; Expansion.
/// Baselines match the Nebraska 48-pad map (1.00x) and scale proportionally with each map's MaxPads
/// and EconomyProfile CapEx multipliers (with Tier 0 greenfield support on FROM_SCRATCH maps).
/// </summary>
public static class ExpansionPricingPolicy
{
    public const int MaxSubstationTier = 4;
    public const double BaselineMaxPads = 48.0;
    public const double FederalPtcUsdPerMwh = 27.50;
    public const double FederalPtcEligibilityOperatingHours = 87_600.0;
    public const double BessCellRefreshMinCostUsd = 15_000.0;
    public const double BessCellRefreshCapexRatio = 0.50;

    public static double ComputeMapSizeScale(int mapMaxPads) =>
        Math.Clamp(Math.Max(1, mapMaxPads) / BaselineMaxPads, 0.25, 1.50);

    public static double ComputeBlendedTurbineCapexMultiplier(MapEconomyProfile economy) =>
        (0.70 * Math.Max(0.5, economy.TurbineBuildCapexMultiplier))
        + (0.30 * Math.Max(0.5, economy.FoundationCapexMultiplier));

    public static double ComputeTurbineCapexUsd(TurbineModelPreset model, MapPreset map) =>
        Math.Round(model.CapexUsd * ComputeBlendedTurbineCapexMultiplier(map.EconomyProfile), 0);

    /// <summary>
    /// Health-scaled salvage/trade-in credit when repowering an existing commissioned turbine (BL-060):
    /// 20% of retired unit baseline CAPEX at 0% health scaling linearly up to 40% at 100% health.
    /// </summary>
    public static double ComputeTurbineSalvageCreditUsd(
        TurbineModelPreset retiredModel,
        MapPreset map,
        double overallHealthPct)
    {
        double healthRatio = Math.Clamp(overallHealthPct / 100.0, 0.0, 1.0);
        double salvageRate = 0.20 + (0.20 * healthRatio);
        double baselineCapex = ComputeTurbineCapexUsd(retiredModel, map);
        return Math.Round(baselineCapex * salvageRate, 0);
    }

    public static (double GrossCapexUsd, double SalvageCreditUsd, double NetCapexUsd) ComputeTurbineRepowerPricing(
        TurbineModelPreset targetModel,
        TurbineModelPreset? retiredModel,
        MapPreset map,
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
        TurbineModelPreset model,
        MapPreset map,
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

    public static double ComputeBessRackCapexUsd(BessExpansionSlotPreset slot, MapPreset map) =>
        Math.Round(slot.BaseCapexUsd * Math.Clamp(map.EconomyProfile.TurbineBuildCapexMultiplier, 0.75, 2.25), 0);

    public static double ComputeBessModelCapexUsd(BessModelPreset model, MapPreset map) =>
        Math.Round(model.CapexUsd * Math.Clamp(map.EconomyProfile.TurbineBuildCapexMultiplier, 0.75, 2.25), 0);

    /// <summary>
    /// Health-scaled salvage/trade-in credit when repowering an existing commissioned BESS rack (BL-177):
    /// 20% of retired rack CapEx at 0% health scaling linearly up to 40% at 100% health.
    /// </summary>
    public static double ComputeBessRackSalvageCreditUsd(double retiredCapexUsd, double cellHealthPct)
    {
        double healthRatio = Math.Clamp(cellHealthPct / 100.0, 0.0, 1.0);
        double salvageRate = 0.20 + (0.20 * healthRatio);
        return Math.Round(Math.Max(0.0, retiredCapexUsd) * salvageRate, 0);
    }

    public static (double GrossCapexUsd, double SalvageCreditUsd, double NetCapexUsd) ComputeBessRackRepowerPricing(
        BessModelPreset targetModel,
        double retiredCapexUsd,
        double currentCellHealthPct,
        MapPreset map)
    {
        double gross = ComputeBessModelCapexUsd(targetModel, map);
        double salvage = ComputeBessRackSalvageCreditUsd(retiredCapexUsd, currentCellHealthPct);
        double net = Math.Max(0.0, gross - salvage);
        return (gross, salvage, net);
    }

    /// <summary>
    /// Proportional cell-refresh overhaul cost (BL-177): 50% of the rack's initial CapEx
    /// (floor $15k so legacy 1 MWh Generac racks cost ~$40k instead of an old flat $110k floor).
    /// </summary>
    public static double ComputeBessRackCellRefreshCostUsd(double initialRackCapexUsd, double templateBaseCostUsd = 0.0)
    {
        _ = templateBaseCostUsd;
        return Math.Round(Math.Max(BessCellRefreshMinCostUsd, Math.Max(0.0, initialRackCapexUsd) * BessCellRefreshCapexRatio), 0);
    }

    public static double ComputeSubstationUpgradeCapexUsd(int targetTier, MapPreset map)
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

    /// <summary>
    /// Calibrated BL-177 Substation Tier BESS MWh &amp; MW ceilings (48-pad baseline:
    /// T1 20 MWh / 6 MW, T2 36 MWh / 10 MW, T3 64 MWh / 16 MW, T4 96 MWh / 24 MW).
    /// Scales by mapMaxPads / 48 with a floor guaranteeing grandfathered starter yards never start above ceiling.
    /// </summary>
    public static (double MaxPowerMw, double MaxEnergyMwh, int MaxContainers) GetMaxBessCeilingsForTier(
        int substationTier,
        int mapMaxPads = 48,
        double starterFloorMwh = 0.0,
        double starterFloorMw = 0.0)
    {
        if (substationTier <= 0) return (0.0, 0.0, 0);
        double scale = ComputeMapSizeScale(mapMaxPads);
        var (basePower, baseEnergy) = Math.Clamp(substationTier, 1, MaxSubstationTier) switch
        {
            1 => (6.0, 20.0),
            2 => (10.0, 36.0),
            3 => (16.0, 64.0),
            _ => (24.0, 96.0)
        };

        double scaledPower = Math.Max(2.0, Math.Round(basePower * scale, MidpointRounding.AwayFromZero));
        double scaledEnergy = Math.Max(4.0, Math.Round((baseEnergy * scale) / 2.0, MidpointRounding.AwayFromZero) * 2.0);
        scaledPower = Math.Max(scaledPower, starterFloorMw);
        scaledEnergy = Math.Max(scaledEnergy, starterFloorMwh);
        int maxContainers = (int)Math.Ceiling(scaledEnergy / 2.0);
        return (scaledPower, scaledEnergy, maxContainers);
    }

    public static (bool Eligible, string? BlockedReason) CheckBessModelEligibility(
        BessModelPreset model,
        MapPreset map,
        int substationTier,
        double projectedTotalMwh,
        double projectedTotalMw,
        double starterFloorMwh = 0.0,
        double starterFloorMw = 0.0)
    {
        if (substationTier <= 0)
        {
            return (false, "Commission Substation Tier 1 before installing BESS storage.");
        }

        int reqTier = Math.Clamp(model.RequiredSubstationTier, 1, MaxSubstationTier);
        if (substationTier < reqTier)
        {
            return (false, $"{model.DisplayName} requires Substation Tier {reqTier} (current: Tier {substationTier}).");
        }

        var (maxMw, maxMwh, _) = GetMaxBessCeilingsForTier(
            substationTier,
            map.MaxPads,
            starterFloorMwh: starterFloorMwh > 0.0 ? starterFloorMwh : map.StartingBessConfig.CapacityMwh,
            starterFloorMw: starterFloorMw > 0.0 ? starterFloorMw : map.StartingBessConfig.RatedPowerMw);

        if (projectedTotalMwh > maxMwh + 0.01)
        {
            return (false, $"Exceeds Tier {substationTier} BESS energy ceiling ({projectedTotalMwh:F1} / {maxMwh:F0} MWh). Upgrade Substation to expand capacity.");
        }

        if (projectedTotalMw > maxMw + 0.01)
        {
            return (false, $"Exceeds Tier {substationTier} BESS power ceiling ({projectedTotalMw:F1} / {maxMw:F0} MW). Upgrade Substation to expand capacity.");
        }

        return (true, null);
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
