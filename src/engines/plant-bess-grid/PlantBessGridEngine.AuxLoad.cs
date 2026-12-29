using WindPark.Contracts.Domains;

namespace WindPark.Engines.PlantBessGrid;

public sealed partial class PlantBessGridEngine
{
    /// <summary>
    /// Dynamically aggregates real station auxiliary bus consumers (control-house baseline,
    /// energized turbine cabinets, blade/cold trace heaters, nacelle HVAC chillers, main
    /// transformer ONAF cooling fans, BESS thermal loop, and UPS float charge) so Grid,
    /// BESS Black-Start, Diesel (and its remaining BESS-charging headroom), and UPS
    /// discharge all respond to actual plant auxiliary demand (BL-155).
    /// </summary>
    internal static double ComputeDynamicStationAuxLoadKw(
        AuxBusSource auxBusSource,
        IReadOnlyList<TurbineUnitState> turbines,
        IReadOnlyList<ElectricalAssetState> assets,
        double ambientTempC,
        double mainXfmrTopOilTempC,
        bool hasSubTxOnafCooling,
        bool upsActivelyFloatCharging,
        double bessThermalLoopLoadKw)
    {
        if (auxBusSource == AuxBusSource.DE_ENERGIZED)
        {
            return 0.0;
        }

        var feederMap = new Dictionary<string, ElectricalAssetState>(StringComparer.OrdinalIgnoreCase);
        ElectricalAssetState? subAsset = null;
        for (int i = 0; i < assets.Count; i++)
        {
            var a = assets[i];
            if (string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase))
            {
                subAsset = a;
            }
            else if (a.AssetId.StartsWith("FDR-", StringComparison.OrdinalIgnoreCase))
            {
                feederMap[a.AssetId] = a;
            }
        }

        int energizedTurbines = 0;
        double acTurbineLoadKw = 0.0;
        bool isAcBus = auxBusSource != AuxBusSource.UPS_BATTERY;

        for (int i = 0; i < turbines.Count; i++)
        {
            var unit = turbines[i];
            if (unit.LotoLocked)
            {
                continue;
            }

            if (feederMap.TryGetValue(unit.FeederId, out var feeder)
                && (!feeder.BreakerClosed || feeder.LotoLocked || feeder.Faulted))
            {
                continue;
            }

            energizedTurbines++;

            if (!isAcBus)
            {
                continue;
            }

            bool bladeHeaterActive = unit.BladeHeaterMode == BladeHeaterMode.MANUAL_ON
                || (unit.BladeHeaterMode == BladeHeaterMode.AUTO
                    && (unit.BladeIceAccumulationPct > 0.5 || ambientTempC <= 2.0));
            if (bladeHeaterActive)
            {
                acTurbineLoadKw += DispatchPricingPolicy.TurbineBladeHeaterActiveKw;
            }

            if (ambientTempC < 5.0)
            {
                acTurbineLoadKw += DispatchPricingPolicy.TurbineColdStandbyHeaterKw;
            }

            if (unit.HvacCoolingMode == HvacCoolingMode.AUTO
                && unit.SafeTelemetry.NacelleAmbientTempC >= 30.0)
            {
                acTurbineLoadKw += DispatchPricingPolicy.TurbineNacelleHvacActiveKw;
            }
        }

        double criticalBaseKw = DispatchPricingPolicy.StationAuxControlHouseBaseKw
            + (energizedTurbines * DispatchPricingPolicy.TurbineAuxStandbyCabinetKw);

        // On 125 V DC emergency UPS battery, shed heavy 480 V AC loads (heaters, HVAC chillers, ONAF fans, BESS chiller).
        if (!isAcBus)
        {
            return Math.Round(criticalBaseKw, 1);
        }

        double xfmrOnafKw = 0.0;
        bool subEnergized = subAsset is null || (!subAsset.LotoLocked && !subAsset.Faulted && subAsset.BreakerClosed);
        if (subEnergized)
        {
            if (mainXfmrTopOilTempC >= 68.0)
            {
                xfmrOnafKw = DispatchPricingPolicy.SubstationXfmrOnafStage2Kw;
            }
            else if (mainXfmrTopOilTempC >= 55.0)
            {
                xfmrOnafKw = DispatchPricingPolicy.SubstationXfmrOnafStage1Kw;
            }

            if (xfmrOnafKw > 0.0 && hasSubTxOnafCooling)
            {
                xfmrOnafKw += DispatchPricingPolicy.SubstationXfmrOnafUpgradeExtraKw;
            }
        }

        double upsFloatKw = upsActivelyFloatCharging ? DispatchPricingPolicy.UpsFloatChargeLoadKw : 0.0;
        double bessCoolingKw = Math.Max(0.0, bessThermalLoopLoadKw);
        return Math.Round(criticalBaseKw + acTurbineLoadKw + xfmrOnafKw + upsFloatKw + bessCoolingKw, 1);
    }
}
