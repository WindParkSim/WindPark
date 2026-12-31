using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;

namespace WindPark.Engines.PlantBessGrid;

public sealed partial class PlantBessGridEngine
{
    private static List<string> ApplyPlantUpgradeCommissioningEvents(
        IReadOnlyList<string> existingUpgrades,
        IReadOnlyList<EventEnvelope> incomingEvents,
        List<SensorHealthRecord> plantSensors,
        int currentDay)
    {
        var list = existingUpgrades.ToList();
        foreach (var ev in incomingEvents)
        {
            if (!string.Equals(ev.EventType, "PLANT_UPGRADE_COMMISSIONED", StringComparison.Ordinal))
            {
                continue;
            }
            if (ev.Metadata is null || !ev.Metadata.TryGetValue("upgradeId", out string? rawId) || string.IsNullOrWhiteSpace(rawId))
            {
                continue;
            }

            string norm = rawId.Trim().ToUpperInvariant();
            if (!list.Contains(norm, StringComparer.OrdinalIgnoreCase))
            {
                list.Add(norm);
            }

            // Register / recalibrate paired Tier-4 OT sensors cleanly upon commissioning!
            if (string.Equals(norm, "INF_TX_LINE_UPRATE", StringComparison.OrdinalIgnoreCase)
                && !plantSensors.Any(static s => string.Equals(s.SensorId, PlantSensorIds.SubPoiDlr, StringComparison.OrdinalIgnoreCase)))
            {
                plantSensors.Add(SensorCatalog.CreatePoiDynamicLineRatingSensor(currentDay));
            }
            else if (string.Equals(norm, "SUB_ONLINE_DGA", StringComparison.OrdinalIgnoreCase))
            {
                RecalibrateSensorInPlace(plantSensors, PlantSensorIds.SubXfmrDga, currentDay);
            }
            else if (string.Equals(norm, "BESS_OFFGAS_DETECT", StringComparison.OrdinalIgnoreCase))
            {
                RecalibrateSensorInPlace(plantSensors, PlantSensorIds.BesOffgasH2, currentDay);
                RecalibrateSensorInPlace(plantSensors, PlantSensorIds.BesOffgasCo, currentDay);
            }
        }
        return list;
    }

    private static void RecalibrateSensorInPlace(List<SensorHealthRecord> sensors, string sensorId, int currentDay)
    {
        int idx = sensors.FindIndex(s => string.Equals(s.SensorId, sensorId, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
        {
            sensors[idx] = sensors[idx] with
            {
                HealthPct = 100.0,
                LastServicedDay = currentDay,
                SoftGlitchActive = false,
                HardwareFaultActive = false,
                RebootTicksRemaining = 0
            };
        }
    }

    private static double ComputePlantUpgradePoiExportScale(IReadOnlyList<string> installedUpgrades) =>
        installedUpgrades.Contains("INF_TX_LINE_UPRATE", StringComparer.OrdinalIgnoreCase) ? 1.15 : 1.0;

    private static double ComputePlantUpgradePoiRampScale(IReadOnlyList<string> installedUpgrades) =>
        installedUpgrades.Contains("INF_TX_LINE_UPRATE", StringComparer.OrdinalIgnoreCase) ? 1.25 : 1.0;

    private static double ComputeCollectorEfficiencyBonusFactor(IReadOnlyList<string> installedUpgrades)
    {
        double bonus = 1.0;
        if (installedUpgrades.Contains("INF_MV_FEEDER_RECONDUCTOR", StringComparer.OrdinalIgnoreCase)) bonus += 0.008;
        if (installedUpgrades.Contains("SUB_SWITCHGEAR_EFF", StringComparer.OrdinalIgnoreCase)) bonus += 0.006;
        return bonus;
    }

    private static double ComputeUpsCapacityKwh(IReadOnlyList<string> installedUpgrades) =>
        installedUpgrades.Contains("INF_STATION_UPS_UPGRADE", StringComparer.OrdinalIgnoreCase)
            ? DispatchPricingPolicy.UpsUpgradedCapacityKwh
            : DispatchPricingPolicy.UpsStandardCapacityKwh;

    private static double ComputeUpsDischargeRatePctPerHour(
        IReadOnlyList<string> installedUpgrades,
        double atsLoadKw = DispatchPricingPolicy.StationAuxBaseLoadKw) =>
        (Math.Max(0.0, atsLoadKw) / ComputeUpsCapacityKwh(installedUpgrades)) * 100.0;

    private static double ComputeRevenueCaptureMultiplier(IReadOnlyList<string> installedUpgrades) =>
        installedUpgrades.Contains("HQ_CMO_OFFICE", StringComparer.OrdinalIgnoreCase) ? 1.05 : 1.0;

    private static double ComputeBaseFixedOpexMultiplier(IReadOnlyList<string> installedUpgrades) =>
        installedUpgrades.Contains("HQ_CFO_OFFICE", StringComparer.OrdinalIgnoreCase) ? 0.90 : 1.0;

    public static double ComputeGovernmentGrantBonusMultiplier(IReadOnlyList<string> installedUpgrades) =>
        installedUpgrades.Contains("HQ_GRANTS_MANAGER", StringComparer.OrdinalIgnoreCase) ? 1.10 : 1.0;

    private static double ComputeBessChillerOffsetC(IReadOnlyList<string> installedUpgrades) =>
        installedUpgrades.Contains("BESS_CHILLER_LOOP", StringComparer.OrdinalIgnoreCase) ? -6.0 : 0.0;

    private static double ComputeDieselFuelBurnScale(IReadOnlyList<string> installedUpgrades) =>
        installedUpgrades.Contains("INF_DIESEL_GENSET_UPGRADE", StringComparer.OrdinalIgnoreCase) ? 0.75 : 1.0;

    private static double ComputeDieselBessStrainPenaltyScale(IReadOnlyList<string> installedUpgrades) =>
        installedUpgrades.Contains("INF_BLACKSTART_DIESEL_UPG", StringComparer.OrdinalIgnoreCase)
            ? (1.0 - DispatchPricingPolicy.PrimeRatedDieselStrainPenaltyReductionRatio)
            : 1.0;
}
