using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;

namespace WindPark.UI.Helpers;

public enum PowerBalanceZoneKind
{
    BALANCED,
    SURPLUS_PROFITABLE,
    SURPLUS_NEGATIVE_LOSS,
    DEFICIT_EXTERNAL,
    BLACKOUT_OFFLINE
}

public enum MarketPriceTier
{
    GRID_OFFLINE,
    NEGATIVE,
    LOW,
    NOMINAL,
    HIGH
}

public enum OverviewStatusSeverity
{
    NOMINAL,
    WARNING,
    CRITICAL
}

public sealed record PowerBalanceMetrics(
    double GenerationMw,
    double BessPowerMw,
    double EffectiveSupplyMw,
    double GridDemandMw,
    double ScaleMaxMw,
    double SupplyRatio,
    double DemandRatio,
    double MatchedRatio,
    double NetDeltaMw,
    PowerBalanceZoneKind ZoneKind,
    string BalanceBadgeText,
    string HeaderContextText,
    bool IsCurtailed,
    bool IsBlackout);

public sealed record MarketPriceMetrics(
    double SpotPriceUsdPerMwh,
    MarketPriceTier Tier,
    string TierLabel,
    string FormattedPrice,
    bool ShowRedCardBorder,
    bool ShowAmberCardBorder);

public sealed record OverviewStatusStripMetrics(
    string SummaryText,
    OverviewStatusSeverity Severity,
    string FleetBadgeText,
    OverviewStatusSeverity FleetBadgeSeverity);

public sealed record CashBalanceMetrics(
    double CashBalanceUsd,
    string FormattedBalance,
    double NetPerHourUsd,
    string FormattedNetPerHour,
    bool IsNegativeCashflow,
    OverviewStatusSeverity Severity,
    string StatusBadgeText);

/// <summary>
/// Pure, headless-testable computation engine for the redesigned Plant-Wide Operations Overview
/// (Hybrid 1 moving Supply/Demand pips with Red Zebra negative-LMP over-production, Blue Zebra
/// grid deficit, restrained Market-Price-only red border, and calm Status &amp; Exception Strip) (BL-068).
/// </summary>
public static class PlantOverviewMetricsCalculator
{
    public const double LowPriceThresholdUsdPerMwh = 15.0;
    public const double HighPriceThresholdUsdPerMwh = 85.0;
    public const double BalancedDeadbandMw = 0.4;
    public const double LowCashThresholdUsd = 250_000.0;

    public static PowerBalanceMetrics ComputePowerBalance(ScadaSnapshot snapshot)
    {
        var plant = snapshot.PlantBessGrid;
        var turbines = snapshot.TurbineFleet.Turbines;
        double genMw = Math.Max(0.0, snapshot.PlantKpis.TotalOutputMw);
        double ratedMw = turbines.Sum(static t => t.RatedPowerMw);
        double demandMw = Math.Max(0.0, plant.GridDemandMw);

        bool hasBess = plant.BessCapacityMwh > 0.01 && plant.BessRatedPowerMw > 0.01;
        double bessPowerMw = hasBess
            ? Math.Clamp((plant.PoiExportMw - plant.PoiImportMw) - genMw, -plant.BessRatedPowerMw, plant.BessRatedPowerMw)
            : 0.0;

        double effectiveSupplyMw = plant.UtilityBlackoutActive ? 0.0 : Math.Max(0.0, genMw + bessPowerMw);
        double scaleMaxMw = Math.Max(10.0, Math.Max(ratedMw, Math.Max(demandMw, effectiveSupplyMw)) * 1.05);

        double supplyRatio = Math.Clamp(effectiveSupplyMw / scaleMaxMw, 0.0, 1.0);
        double demandRatio = Math.Clamp(demandMw / scaleMaxMw, 0.0, 1.0);
        double matchedRatio = Math.Min(supplyRatio, demandRatio);
        double netDeltaMw = effectiveSupplyMw - demandMw;

        bool isBlackout = plant.UtilityBlackoutActive;
        bool isCurtailed = !isBlackout && (plant.ActiveCurtailmentCause != CurtailmentCause.NONE
            || snapshot.WeatherSite.AvianCurtailmentActive
            || snapshot.WeatherSite.BatCurtailmentActive
            || (snapshot.WeatherSite.ShadowFlickerWindowActive && snapshot.WeatherSite.SafeShadowFlickerAffectedTurbineIds.Count > 0));

        PowerBalanceZoneKind zoneKind;
        string badgeText;
        if (isBlackout)
        {
            zoneKind = PowerBalanceZoneKind.BLACKOUT_OFFLINE;
            badgeText = "ISLANDED / POI OPEN";
        }
        else if (Math.Abs(netDeltaMw) < BalancedDeadbandMw)
        {
            zoneKind = PowerBalanceZoneKind.BALANCED;
            badgeText = "BALANCED (±0.0 MW)";
        }
        else if (netDeltaMw > 0.0)
        {
            if (plant.SpotPriceUsdPerMwh < 0.0)
            {
                zoneKind = PowerBalanceZoneKind.SURPLUS_NEGATIVE_LOSS;
                badgeText = $"+{netDeltaMw:F1} MW OVER-PROD (LOSS)";
            }
            else
            {
                zoneKind = PowerBalanceZoneKind.SURPLUS_PROFITABLE;
                badgeText = $"+{netDeltaMw:F1} MW SURPLUS";
            }
        }
        else
        {
            zoneKind = PowerBalanceZoneKind.DEFICIT_EXTERNAL;
            badgeText = $"-{Math.Abs(netDeltaMw):F1} MW DEFICIT";
        }

        string bessNote = bessPowerMw > 0.15
            ? $" (+{bessPowerMw:F1} BESS)"
            : (bessPowerMw < -0.15 ? $" ({bessPowerMw:F1} BESS Chg)" : string.Empty);

        return new PowerBalanceMetrics(
            GenerationMw: genMw,
            BessPowerMw: bessPowerMw,
            EffectiveSupplyMw: effectiveSupplyMw,
            GridDemandMw: demandMw,
            ScaleMaxMw: scaleMaxMw,
            SupplyRatio: supplyRatio,
            DemandRatio: demandRatio,
            MatchedRatio: matchedRatio,
            NetDeltaMw: netDeltaMw,
            ZoneKind: zoneKind,
            BalanceBadgeText: badgeText,
            HeaderContextText: $"LIVE POWER BALANCE{bessNote}",
            IsCurtailed: isCurtailed,
            IsBlackout: isBlackout);
    }

    public static MarketPriceMetrics ComputeMarketPrice(ScadaSnapshot snapshot)
    {
        var plant = snapshot.PlantBessGrid;
        double price = plant.SpotPriceUsdPerMwh;
        string formatted = price < 0.0
            ? $"-${Math.Abs(price):F1}"
            : $"${price:F1}";

        if (plant.UtilityBlackoutActive)
        {
            return new MarketPriceMetrics(price, MarketPriceTier.GRID_OFFLINE, "GRID OFFLINE", formatted, false, false);
        }

        if (price < 0.0)
        {
            return new MarketPriceMetrics(price, MarketPriceTier.NEGATIVE, "NEGATIVE", formatted, ShowRedCardBorder: true, ShowAmberCardBorder: false);
        }

        if (price < LowPriceThresholdUsdPerMwh)
        {
            return new MarketPriceMetrics(price, MarketPriceTier.LOW, "LOW", formatted, ShowRedCardBorder: false, ShowAmberCardBorder: false);
        }

        if (price >= HighPriceThresholdUsdPerMwh)
        {
            return new MarketPriceMetrics(price, MarketPriceTier.HIGH, "HIGH", formatted, ShowRedCardBorder: false, ShowAmberCardBorder: true);
        }

        return new MarketPriceMetrics(price, MarketPriceTier.NOMINAL, "NOMINAL", formatted, ShowRedCardBorder: false, ShowAmberCardBorder: false);
    }

    public static OverviewStatusStripMetrics ComputeStatusStrip(ScadaSnapshot snapshot)
    {
        var plant = snapshot.PlantBessGrid;
        var wx = snapshot.WeatherSite;
        var turbines = snapshot.TurbineFleet.Turbines;

        int totalUnits = turbines.Count;
        int onlineUnits = turbines.Count(static t => t.OperationalState is
            TurbineOperationalState.NOMINAL
            or TurbineOperationalState.POWER_MAX
            or TurbineOperationalState.HIGH_WIND_WARN
            or TurbineOperationalState.DERATED
            or TurbineOperationalState.CURTAILMENT);
        int thermalAlertUnits = turbines.Count(static t => t.ThermalDerateActive);
        int lotoUnits = turbines.Count(static t => t.LotoLocked || t.OperationalState == TurbineOperationalState.LOTO_MAINTENANCE);
        int faultUnits = turbines.Count(static t =>
            t.OperationalState == TurbineOperationalState.FAULT_TRIP
            || t.CatastrophicFailure
            || t.NacelleFireActive
            || t.EmergencyStopLockout);

        var unitEmergencyIds = turbines
            .Where(static t => (t.TransitionPhase != TurbineTransitionPhase.NONE && t.SpinDownEmergencyBraking) || t.EmergencyStopLockout)
            .Select(static t => t.TurbineId)
            .OrderBy(static id => id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var assets = plant.ElectricalAssets ?? Array.Empty<ElectricalAssetState>();
        var fireAssetIds = assets
            .Where(static a => a.FireActive)
            .Select(static a => a.AssetId)
            .Concat(turbines.Where(static t => t.NacelleFireActive).Select(static t => t.TurbineId))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static id => id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        string fleetBadgeText = $"{onlineUnits}/{totalUnits} ONLINE";
        // Fleet online badge reflects ONLY fleet/grid health (stays calm teal during negative market price!).
        OverviewStatusSeverity fleetSeverity = (plant.PlantEmergencyActive || plant.UtilityBlackoutActive || faultUnits > 0 || fireAssetIds.Count > 0)
            ? OverviewStatusSeverity.CRITICAL
            : ((lotoUnits > 0 || thermalAlertUnits > 0) ? OverviewStatusSeverity.WARNING : OverviewStatusSeverity.NOMINAL);

        string auxShort = plant.AuxBusSource switch
        {
            AuxBusSource.BESS_ISLANDED_PCS => "BESS ISLANDED",
            AuxBusSource.BACKUP_DIESEL_GENERATOR => "BACKUP DIESEL",
            AuxBusSource.UPS_BATTERY => "UPS BATTERY",
            AuxBusSource.DE_ENERGIZED => "DEAD BUS",
            _ => "GRID AUX"
        };

        var abnormalAssets = new List<string>();
        bool anyCriticalAsset = false;
        foreach (var a in assets)
        {
            if (a.FireActive) { continue; } // Promoted to top-priority FIRE ACTIVE exception above.
            if (a.Faulted || a.EmergencyLockout) { abnormalAssets.Add($"{a.AssetId}[FAULT]"); anyCriticalAsset = true; }
            else if (a.LotoLocked) { abnormalAssets.Add($"{a.AssetId}[LOTO]"); }
            else if (!a.BreakerClosed) { abnormalAssets.Add($"{a.AssetId}[OPEN]"); }
        }

        bool hasBess = plant.BessCapacityMwh > 0.01 && plant.BessRatedPowerMw > 0.01;
        bool bessCritical = hasBess && (plant.BessOffGasDetected || plant.BessThermalLockoutActive);
        bool bessLow = hasBess && plant.BessSocPct < PlantAndBessSensorDescriptors.BessSysSocWarningPct;
        bool isCurtailed = !plant.UtilityBlackoutActive && (plant.ActiveCurtailmentCause != CurtailmentCause.NONE
            || wx.AvianCurtailmentActive
            || wx.BatCurtailmentActive
            || (wx.ShadowFlickerWindowActive && wx.SafeShadowFlickerAffectedTurbineIds.Count > 0));

        var exceptions = new List<string>();
        OverviewStatusSeverity stripSeverity = OverviewStatusSeverity.NOMINAL;

        bool atsDeEnergized = (plant.IsAtsBuilt || plant.SubstationTier >= 1) && plant.AuxBusSource == AuxBusSource.DE_ENERGIZED;

        if (plant.PlantEmergencyActive)
        {
            exceptions.Add("PLANT EMERGENCY");
            stripSeverity = OverviewStatusSeverity.CRITICAL;
        }

        if (unitEmergencyIds.Count > 0)
        {
            exceptions.Add($"UNIT EMERGENCY ({string.Join(", ", unitEmergencyIds.Take(2))})");
            stripSeverity = OverviewStatusSeverity.CRITICAL;
        }

        if (fireAssetIds.Count > 0)
        {
            exceptions.Add($"FIRE ACTIVE ({string.Join(", ", fireAssetIds.Take(2))})");
            stripSeverity = OverviewStatusSeverity.CRITICAL;
        }

        if (atsDeEnergized)
        {
            exceptions.Add("PLANT BLACKOUT (AUX-403): ATS BUS 0 V");
            if (plant.UtilityBlackoutActive)
            {
                exceptions.Add("138 kV GRID OFFLINE");
            }
            stripSeverity = OverviewStatusSeverity.CRITICAL;
        }
        else if (plant.UtilityBlackoutActive)
        {
            exceptions.Add($"138 kV BLACKOUT ({auxShort})");
            stripSeverity = OverviewStatusSeverity.CRITICAL;
        }

        if (bessCritical)
        {
            exceptions.Add("BESS THERMAL LOCKOUT");
            stripSeverity = OverviewStatusSeverity.CRITICAL;
        }

        if (faultUnits > 0)
        {
            exceptions.Add($"{faultUnits} TURBINE FAULT{(faultUnits == 1 ? "" : "S")}");
            stripSeverity = OverviewStatusSeverity.CRITICAL;
        }

        if (abnormalAssets.Count > 0)
        {
            exceptions.Add(string.Join(", ", abnormalAssets.Take(3)));
            if (anyCriticalAsset) stripSeverity = OverviewStatusSeverity.CRITICAL;
            else if (stripSeverity == OverviewStatusSeverity.NOMINAL) stripSeverity = OverviewStatusSeverity.WARNING;
        }

        if (lotoUnits > 0)
        {
            exceptions.Add($"{lotoUnits} LOTO");
            if (stripSeverity == OverviewStatusSeverity.NOMINAL) stripSeverity = OverviewStatusSeverity.WARNING;
        }

        if (isCurtailed)
        {
            string curtTag = FormatCurtailmentShort(plant, wx);
            exceptions.Add($"CURTAILED ({curtTag})");
            if (stripSeverity == OverviewStatusSeverity.NOMINAL) stripSeverity = OverviewStatusSeverity.WARNING;
        }

        if (bessLow)
        {
            exceptions.Add($"BESS LOW {plant.BessSocPct:F0}%");
            if (stripSeverity == OverviewStatusSeverity.NOMINAL) stripSeverity = OverviewStatusSeverity.WARNING;
        }

        string summary;
        if (exceptions.Count > 0)
        {
            string bessTail = hasBess && !bessLow ? $"  •  BESS {plant.BessSocPct:F0}%" : string.Empty;
            summary = $"{string.Join("  •  ", exceptions)}{bessTail}";
        }
        else
        {
            double genMw = snapshot.PlantKpis.TotalOutputMw;
            double bessPowerMw = hasBess
                ? Math.Clamp((plant.PoiExportMw - plant.PoiImportMw) - genMw, -plant.BessRatedPowerMw, plant.BessRatedPowerMw)
                : 0.0;
            string bessText = hasBess
                ? (bessPowerMw > 0.15
                    ? $"BESS {plant.BessSocPct:F0}% (+{bessPowerMw:F1} MW Dis)"
                    : (bessPowerMw < -0.15
                        ? $"BESS {plant.BessSocPct:F0}% ({bessPowerMw:F1} MW Chg)"
                        : $"BESS {plant.BessSocPct:F0}% (Standby)"))
                : "BESS Not Built";
            summary = $"Switchyard Nominal  •  {bessText}  •  {auxShort}";
        }

        return new OverviewStatusStripMetrics(summary, stripSeverity, fleetBadgeText, fleetSeverity);
    }

    public static CashBalanceMetrics ComputeCashBalance(ScadaSnapshot snapshot, bool isStandby = false)
    {
        var plant = snapshot.PlantBessGrid;
        double cashUsd = plant.CashBalanceUsd;
        string formattedBalance = cashUsd < 0.0
            ? $"-${Math.Abs(cashUsd):N0}"
            : $"${cashUsd:N0}";

        double netPerHourUsd = isStandby
            ? 0.0
            : (plant.TickRevenueUsd - plant.TickOpexUsd) * 60.0;
        bool isNegativeCashflow = !isStandby && netPerHourUsd < -0.5;
        string formattedRate = netPerHourUsd >= 0.0
            ? $"+${Math.Abs(netPerHourUsd):N0}/hr"
            : $"-${Math.Abs(netPerHourUsd):N0}/hr";

        OverviewStatusSeverity severity;
        string badgeText;
        if (isStandby)
        {
            severity = OverviewStatusSeverity.NOMINAL;
            badgeText = string.Empty;
        }
        else if (cashUsd < 0.0)
        {
            severity = OverviewStatusSeverity.CRITICAL;
            badgeText = "OVERDRAWN";
        }
        else if (cashUsd < LowCashThresholdUsd)
        {
            severity = OverviewStatusSeverity.WARNING;
            badgeText = "LOW";
        }
        else
        {
            severity = OverviewStatusSeverity.NOMINAL;
            badgeText = string.Empty;
        }

        return new CashBalanceMetrics(
            CashBalanceUsd: cashUsd,
            FormattedBalance: formattedBalance,
            NetPerHourUsd: netPerHourUsd,
            FormattedNetPerHour: formattedRate,
            IsNegativeCashflow: isNegativeCashflow,
            Severity: severity,
            StatusBadgeText: badgeText);
    }

    public static string FormatCurtailmentShort(PlantBessGridState plant, WeatherSiteState wx) =>
        plant.ActiveCurtailmentCause switch
        {
            CurtailmentCause.AGC_GRID_ORDER => "AGC",
            CurtailmentCause.TRANSMISSION_CONGESTION => "CONGESTION",
            CurtailmentCause.ECONOMIC_FLOOR => "ECONOMIC",
            CurtailmentCause.MANUAL_POI_CAP => "MANUAL CAP",
            _ => (wx.AvianCurtailmentActive || wx.BatCurtailmentActive)
                ? "WILDLIFE"
                : (wx.ShadowFlickerWindowActive && wx.SafeShadowFlickerAffectedTurbineIds.Count > 0 ? "FLICKER" : "NONE")
        };

    /// <summary>
    /// Computes a smoothly padded Y-axis range for split-color Market Price charts so the $0 break-even
    /// line enters smoothly and never snaps/jumps when prices drift across zero (BL-068).
    /// </summary>
    public static (double MinY, double MaxY) ComputeSmoothPriceYRange(IReadOnlyList<double> prices, double? referencePrice = null)
    {
        if (prices.Count == 0)
        {
            return (-10.0, 60.0);
        }

        double rawMin = prices[0];
        double rawMax = prices[0];
        for (int i = 1; i < prices.Count; i++)
        {
            if (prices[i] < rawMin) rawMin = prices[i];
            if (prices[i] > rawMax) rawMax = prices[i];
        }

        if (referencePrice.HasValue)
        {
            if (referencePrice.Value < rawMin) rawMin = referencePrice.Value;
            if (referencePrice.Value > rawMax) rawMax = referencePrice.Value;
        }

        double minV = rawMin < 22.0 ? Math.Min(rawMin - 6.0, -4.0) : rawMin - 8.0;
        double maxV = rawMax > -22.0 ? Math.Max(rawMax + 6.0, 12.0) : rawMax + 8.0;

        if (maxV - minV < 30.0)
        {
            double mid = (maxV + minV) * 0.5;
            minV = mid - 15.0;
            maxV = mid + 15.0;
        }

        return (minV, maxV);
    }
}
