using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;

namespace WindPark.Adapters.SnapshotProjector;

public static partial class ScadaSensorStatusBuilder
{
    private static void AppendPlantAndSiteSensors(
        List<ScadaSensorStatusItem> list,
        ScadaSnapshot snapshot,
        IReadOnlyDictionary<string, SupervisionHealthState> systemHealthMap)
    {
        var wx = snapshot.WeatherSite;
        var plant = snapshot.PlantBessGrid;
        long tick = snapshot.Tick;
        int day = Math.Max(1, wx.DayNumber);

        var subTel = plant.SafeSubstationTelemetry;
        bool hasPoiDlr = plant.HasPlantUpgrade("INF_TX_LINE_UPRATE");
        var plantHealthMap = BuildHealthMapFast(plant.SensorHealth);
        var wxHealthMap = BuildHealthMapFast(wx.SensorHealth);

        ElectricalAssetState? feederAAsset = null;
        ElectricalAssetState? feederBAsset = null;
        bool isBesLotoLocked = false;
        var elecAssets = plant.ElectricalAssets;
        if (elecAssets is not null)
        {
            for (int i = 0; i < elecAssets.Count; i++)
            {
                var asset = elecAssets[i];
                if (string.Equals(asset.AssetId, "FDR-001", StringComparison.OrdinalIgnoreCase))
                {
                    feederAAsset = asset;
                }
                else if (string.Equals(asset.AssetId, "FDR-002", StringComparison.OrdinalIgnoreCase))
                {
                    feederBAsset = asset;
                }
                else if (string.Equals(asset.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase))
                {
                    isBesLotoLocked = asset.LotoLocked;
                }
            }
        }

        double feederAMw = 0.0;
        double feederBMw = 0.0;
        var turbines = snapshot.TurbineFleet.Turbines;
        for (int i = 0; i < turbines.Count; i++)
        {
            var t = turbines[i];
            if (string.Equals(t.FeederId, "FDR-001", StringComparison.OrdinalIgnoreCase))
            {
                feederAMw += t.ActivePowerMw;
            }
            else if (string.Equals(t.FeederId, "FDR-002", StringComparison.OrdinalIgnoreCase))
            {
                feederBMw += t.ActivePowerMw;
            }
        }

        double sysCapKwh = 0.0;
        double sysStoredKwh = 0.0;
        var racks = subTel.SafeRacks;
        for (int i = 0; i < racks.Count; i++)
        {
            var rack = racks[i];
            if (!rack.IsEolIsolated)
            {
                sysCapKwh += rack.EffectiveCapacityKwh;
                sysStoredKwh += rack.StoredEnergyKwh;
            }
        }

        // --- PLANT, SUBSTATION, FEEDERS, UPS, ATS, BACKUP DIESEL (GEN-001) & BESS SYSTEM SENSORS (BL-135 / BL-133 / BL-120) ---
        bool isSubstationBuilt = plant.SubstationTier >= 1;
        bool isBessBuilt = racks.Count > 0 || plant.BessCapacityMwh > 0.01;
        var plantContext = new PlantSensorContext(
            SubTel: subTel,
            Tick: tick,
            HasPoiDlr: hasPoiDlr,
            FeederAMw: feederAMw,
            FeederBMw: feederBMw,
            FeederAAsset: feederAAsset,
            FeederBAsset: feederBAsset,
            SysCapKwh: sysCapKwh,
            SysStoredKwh: sysStoredKwh,
            IsSubstationBuilt: isSubstationBuilt,
            IsBessBuilt: isBessBuilt,
            IsUpsBuilt: plant.IsUpsBuilt,
            IsAtsBuilt: plant.IsAtsBuilt,
            IsDieselBuilt: plant.IsDieselBuilt,
            IsFeederABuilt: feederAAsset is not null,
            IsFeederBBuilt: feederBAsset is not null);

        var installedDescriptors = PlantAndBessSensorDescriptors.PlantSingletonSensors
            .Where(d => PlantAndBessSensorDescriptors.IsInstalledForContext(d, plantContext))
            .ToArray();

        EvaluateDescriptors(
            list,
            installedDescriptors,
            plant,
            plantContext,
            tick,
            plantHealthMap,
            systemHealthMap,
            defaultLastServicedDay: day);

        // --- 12 STRICTLY SINGLE-VALUE SENSORS PER COMMISSIONED BESS RACK (BES-101..BES-1XX) ---
        for (int i = 0; i < racks.Count; i++)
        {
            var rack = racks[i];
            var rackCtx = BessRackSensorContext.Create(
                rack.RackId,
                thermalLoopState: plant.BessThermalLoopState,
                thermalLoopMode: plant.SafeEmsRules.ThermalLoopMode,
                isBesLotoLocked: isBesLotoLocked);
            EvaluateDescriptors(
                list,
                PlantAndBessSensorDescriptors.BessRackSensors,
                rack,
                rackCtx,
                tick,
                plantHealthMap,
                systemHealthMap,
                defaultLastServicedDay: day);
        }

        // --- SITE-WIDE WEATHER, METEOROLOGICAL, WILDLIFE & PERIMETER SECURITY (BL-135 WAVE 1B) ---
        var wxContext = new WeatherSensorContext(
            Security: wx.SafeSiteSecurity,
            IsOffshore: wx.SiteAccessMode == SiteAccessMode.OFFSHORE);

        EvaluateDescriptors(
            list,
            WeatherAndSecuritySensorDescriptors.All,
            wx,
            wxContext,
            tick,
            wxHealthMap,
            systemHealthMap,
            defaultLastServicedDay: day);
    }
}
