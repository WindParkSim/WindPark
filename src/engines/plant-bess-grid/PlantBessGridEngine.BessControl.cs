using System.Globalization;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;

namespace WindPark.Engines.PlantBessGrid;

public sealed partial class PlantBessGridEngine
{
    public const double BessColdChargeLockoutC = 5.0;
    public const double BessColdChargeResumeC = 8.0;
    public const double BessThermalPauseHysteresisC = 2.0;
    public const double BessSweetSpotMinC = 18.0;
    public const double BessSweetSpotMaxC = 25.0;

    public sealed record BessThermalLoopOutput(
        BessThermalLoopMode EffectiveMode,
        BessThermalLoopState State,
        double LoadKw,
        double TargetBaselineTempC,
        double CoolantFlowPct,
        double HvacWearMultiplier);

    /// <summary>
    /// Symmetric temperature-dependent BESS round-trip efficiency:
    /// 90.0% in 18-25 °C sweet spot (10% loss), dropping smoothly to 85.0% at &lt;= 0 °C or &gt;= 48 °C (15% loss).
    /// BESS_PCS_EFFICIENCY upgrade grants an additive +2.0% bonus (87.0%..92.0%).
    /// </summary>
    public static double ComputeBessRoundTripEfficiency(
        double avgRackTempC,
        IReadOnlyList<string> installedUpgrades)
    {
        double penalty;
        if (avgRackTempC >= BessSweetSpotMinC && avgRackTempC <= BessSweetSpotMaxC)
        {
            penalty = 0.0;
        }
        else if (avgRackTempC > BessSweetSpotMaxC)
        {
            double hotNorm = Math.Clamp((avgRackTempC - BessSweetSpotMaxC) / (48.0 - BessSweetSpotMaxC), 0.0, 1.0);
            penalty = 0.05 * hotNorm;
        }
        else
        {
            double coldNorm = Math.Clamp((BessSweetSpotMinC - avgRackTempC) / BessSweetSpotMinC, 0.0, 1.0);
            penalty = 0.05 * coldNorm;
        }

        double upgradeBonus = installedUpgrades.Contains("BESS_PCS_EFFICIENCY", StringComparer.OrdinalIgnoreCase)
            ? 0.02
            : 0.0;
        return Math.Round(Math.Clamp((0.90 - penalty) + upgradeBonus, 0.85, 0.92), 4);
    }

    public static double ComputeBessOneWayEfficiency(
        double avgRackTempC,
        IReadOnlyList<string> installedUpgrades) =>
        Math.Sqrt(ComputeBessRoundTripEfficiency(avgRackTempC, installedUpgrades));

    public static BessThermalLoopOutput EvaluateBessThermalLoop(
        BessEmsRules emsRules,
        IReadOnlyList<BessRackTelemetry> racks,
        double fallbackRackTempC,
        double ambientTempC,
        double recentLoadMw,
        double bessCapacityMwh,
        bool hasInstalledBess,
        bool isBesLotoLocked,
        bool isAuxDeEnergized,
        bool hvacFaulted,
        IReadOnlyList<string> installedUpgrades)
    {
        if (!hasInstalledBess || isBesLotoLocked || isAuxDeEnergized || emsRules.ThermalLoopMode == BessThermalLoopMode.IDLE_OFF)
        {
            return new BessThermalLoopOutput(
                EffectiveMode: BessThermalLoopMode.IDLE_OFF,
                State: BessThermalLoopState.OFF,
                LoadKw: 0.0,
                TargetBaselineTempC: ambientTempC,
                CoolantFlowPct: 0.0,
                HvacWearMultiplier: 0.0);
        }

        if (hvacFaulted)
        {
            return new BessThermalLoopOutput(
                EffectiveMode: emsRules.ThermalLoopMode,
                State: BessThermalLoopState.FAULT,
                LoadKw: 12.0,
                TargetBaselineTempC: Math.Max(fallbackRackTempC, ambientTempC),
                CoolantFlowPct: 22.0,
                HvacWearMultiplier: 1.0);
        }

        double avgTempC = racks.Count > 0 ? racks.Average(static r => r.RackTempC) : fallbackRackTempC;
        double chillerOffsetC = ComputeBessChillerOffsetC(installedUpgrades);
        double recentCRate = Math.Abs(recentLoadMw) / Math.Max(1.0, bessCapacityMwh);
        bool isMax = emsRules.ThermalLoopMode == BessThermalLoopMode.MAXIMUM;
        double wearMult = isMax ? 1.6 : 1.0;

        // Bidirectional heating in cold climates (e.g., Michigan winter) to keep LFP cells near 20-22 °C.
        bool needsHeating = avgTempC < 19.5 || (ambientTempC < 12.0 && avgTempC <= 21.5);
        bool needsCooling = !needsHeating && (avgTempC > 23.0 || recentCRate > 0.05 || ambientTempC > 24.0);

        if (needsHeating)
        {
            double heatTargetC = isMax ? 22.0 : 20.5;
            double delta = Math.Clamp((heatTargetC - ambientTempC) / 36.0, 0.25, 1.0);
            double upgradeHeatBonus = chillerOffsetC < 0.0 ? 0.85 : 1.0;
            double loadKw = isMax
                ? Math.Round(75.0 * upgradeHeatBonus, 1)
                : Math.Round((22.0 + (34.0 * delta)) * upgradeHeatBonus, 1);
            double flowPct = isMax ? 100.0 : Math.Round(Math.Clamp(72.0 + (20.0 * delta), 65.0, 95.0), 1);
            return new BessThermalLoopOutput(
                EffectiveMode: emsRules.ThermalLoopMode,
                State: BessThermalLoopState.HEATING,
                LoadKw: loadKw,
                TargetBaselineTempC: heatTargetC,
                CoolantFlowPct: flowPct,
                HvacWearMultiplier: wearMult);
        }

        if (needsCooling)
        {
            double coolTargetC = isMax
                ? Math.Clamp(18.5 + (chillerOffsetC * 0.4) + Math.Max(0.0, (ambientTempC - 30.0) * 0.22), 16.0, 28.0)
                : Math.Clamp(21.5 + (chillerOffsetC * 0.5) + Math.Max(0.0, (ambientTempC - 22.0) * 0.22), 18.0, 34.0);
            double coolScale = Math.Clamp(((ambientTempC - 20.0) / 22.0) + (recentCRate * 0.7), 0.15, 1.0);
            double loadKw = isMax
                ? 78.0
                : Math.Round(18.0 + (30.0 * coolScale), 1);
            double flowPct = isMax ? 100.0 : Math.Round(Math.Clamp(85.0 + (15.0 * coolScale), 75.0, 100.0), 1);
            return new BessThermalLoopOutput(
                EffectiveMode: emsRules.ThermalLoopMode,
                State: BessThermalLoopState.COOLING,
                LoadKw: loadKw,
                TargetBaselineTempC: coolTargetC,
                CoolantFlowPct: flowPct,
                HvacWearMultiplier: wearMult);
        }

        double standbyLoadKw = isMax ? 42.0 : 10.0;
        double standbyFlowPct = isMax ? 100.0 : 60.0;
        return new BessThermalLoopOutput(
            EffectiveMode: emsRules.ThermalLoopMode,
            State: BessThermalLoopState.STANDBY,
            LoadKw: standbyLoadKw,
            TargetBaselineTempC: 21.5,
            CoolantFlowPct: standbyFlowPct,
            HvacWearMultiplier: isMax ? 1.3 : 0.8);
    }

    private static BessEmsRules ParseBessEmsRulesCommand(
        CommandEnvelope cmd,
        BessEmsRules current)
    {
        bool autoEnabled = cmd.Payload.TryGetValue("autoArbitrageEnabled", out var rawAuto)
            ? string.Equals(rawAuto, "true", StringComparison.OrdinalIgnoreCase)
            : current.AutoArbitrageEnabled;
        double chargeBelow = cmd.Payload.TryGetValue("chargeBelowUsdPerMwh", out var rawCharge)
            && double.TryParse(rawCharge, CultureInfo.InvariantCulture, out var parsedCharge)
            ? Math.Clamp(parsedCharge, -100.0, 250.0)
            : current.ChargeBelowUsdPerMwh;
        double dischargeAbove = cmd.Payload.TryGetValue("dischargeAboveUsdPerMwh", out var rawDis)
            && double.TryParse(rawDis, CultureInfo.InvariantCulture, out var parsedDis)
            ? Math.Clamp(parsedDis, chargeBelow + 1.0, 400.0)
            : Math.Max(chargeBelow + 1.0, current.DischargeAboveUsdPerMwh);
        double reserveFloor = cmd.Payload.TryGetValue("reserveSocFloorPct", out var rawFloor)
            && double.TryParse(rawFloor, CultureInfo.InvariantCulture, out var parsedFloor)
            ? Math.Clamp(parsedFloor, 10.0, 90.0)
            : Math.Clamp(current.ReserveSocFloorPct, 10.0, 90.0);
        double maxAutoSoc = cmd.Payload.TryGetValue("maxAutoSocPct", out var rawMaxSoc)
            && double.TryParse(rawMaxSoc, CultureInfo.InvariantCulture, out var parsedMaxSoc)
            ? Math.Clamp(parsedMaxSoc, Math.Min(100.0, reserveFloor + 5.0), 100.0)
            : Math.Clamp(current.MaxAutoSocPct, Math.Min(100.0, reserveFloor + 5.0), 100.0);
        var priority = cmd.Payload.TryGetValue("chargeSourcePriority", out var rawPrio)
            && Enum.TryParse<BessAutoChargePriority>(rawPrio, true, out var parsedPrio)
            ? parsedPrio
            : current.ChargeSourcePriority;
        bool tmEnabled = cmd.Payload.TryGetValue("thermalManagementEnabled", out var rawTm)
            ? string.Equals(rawTm, "true", StringComparison.OrdinalIgnoreCase)
            : current.ThermalManagementEnabled;
        double maxChgPct = cmd.Payload.TryGetValue("maxChargePowerPct", out var rawChgPct)
            && double.TryParse(rawChgPct, CultureInfo.InvariantCulture, out var parsedChgPct)
            ? Math.Clamp(parsedChgPct, 25.0, 100.0)
            : current.MaxChargePowerPct;
        double maxDisPct = cmd.Payload.TryGetValue("maxDischargePowerPct", out var rawDisPct)
            && double.TryParse(rawDisPct, CultureInfo.InvariantCulture, out var parsedDisPct)
            ? Math.Clamp(parsedDisPct, 25.0, 100.0)
            : current.MaxDischargePowerPct;
        double pauseTempC = cmd.Payload.TryGetValue("thermalAutoPauseTempC", out var rawPause)
            && double.TryParse(rawPause, CultureInfo.InvariantCulture, out var parsedPause)
            ? Math.Clamp(parsedPause, 28.0, 50.0)
            : current.ThermalAutoPauseTempC;
        var loopMode = cmd.Payload.TryGetValue("thermalLoopMode", out var rawLoop)
            && Enum.TryParse<BessThermalLoopMode>(rawLoop, true, out var parsedLoop)
            ? parsedLoop
            : current.ThermalLoopMode;

        return new BessEmsRules(
            AutoArbitrageEnabled: autoEnabled,
            ChargeBelowUsdPerMwh: chargeBelow,
            DischargeAboveUsdPerMwh: dischargeAbove,
            ReserveSocFloorPct: reserveFloor,
            MaxAutoSocPct: maxAutoSoc,
            ChargeSourcePriority: priority,
            ThermalManagementEnabled: tmEnabled,
            MaxChargePowerPct: maxChgPct,
            MaxDischargePowerPct: maxDisPct,
            ThermalAutoPauseTempC: pauseTempC,
            ThermalLoopMode: loopMode);
    }

    private static BessChargeSource ClassifyChargeSource(
        double farmUsedForBessMw,
        double gridImportMw,
        double dieselUsedForBessMw)
    {
        if (dieselUsedForBessMw > 0.01) return BessChargeSource.DIESEL_MANUAL;
        if (farmUsedForBessMw > 0.01 && gridImportMw > 0.01) return BessChargeSource.WIND_AND_GRID;
        if (farmUsedForBessMw > 0.01) return BessChargeSource.PLANT_WIND;
        if (gridImportMw > 0.01) return BessChargeSource.GRID_IMPORT;
        return BessChargeSource.NONE;
    }

    private static (double PlannedWindMw, double PlannedGridMw) ComputeAutoArbitrageChargePlan(
        BessAutoChargePriority priority,
        bool canChargeNow,
        bool gridPriceMet,
        double chargeCeilingMw,
        double preBessFarmMw,
        double excessWindMw)
    {
        if (!canChargeNow)
        {
            return (0.0, 0.0);
        }

        double plannedWindMw = 0.0;
        double plannedGridMw = 0.0;
        switch (priority)
        {
            case BessAutoChargePriority.PLANT_WIND_FIRST:
                plannedWindMw = gridPriceMet
                    ? Math.Min(chargeCeilingMw, Math.Max(0.0, preBessFarmMw))
                    : Math.Min(chargeCeilingMw, excessWindMw);
                if (gridPriceMet)
                {
                    plannedGridMw = Math.Max(0.0, chargeCeilingMw - plannedWindMw);
                }
                break;
            case BessAutoChargePriority.GRID_OVERRIDE:
                if (gridPriceMet)
                {
                    plannedGridMw = chargeCeilingMw;
                    plannedWindMw = 0.0;
                }
                else
                {
                    plannedWindMw = Math.Min(chargeCeilingMw, excessWindMw);
                }
                break;
            case BessAutoChargePriority.WIND_ONLY:
                plannedWindMw = gridPriceMet
                    ? Math.Min(chargeCeilingMw, Math.Max(0.0, preBessFarmMw))
                    : Math.Min(chargeCeilingMw, excessWindMw);
                plannedGridMw = 0.0;
                break;
        }

        return (plannedWindMw, plannedGridMw);
    }
}
