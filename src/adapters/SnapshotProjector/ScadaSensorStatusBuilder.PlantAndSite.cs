using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;

namespace WindPark.Adapters.SnapshotProjector;

public static partial class ScadaSensorStatusBuilder
{
    private static (PlantSensorContext Context, bool IsBesLotoLocked, bool IsSubLotoLocked, bool IsFeederALotoLocked, bool IsFeederBLotoLocked, bool IsGenLotoLocked)
        BuildPlantSensorContext(ScadaSnapshot snapshot)
    {
        var plant = snapshot.PlantBessGrid;
        long tick = snapshot.Tick;
        var subTel = plant.SafeSubstationTelemetry;
        bool hasPoiDlr = plant.HasPlantUpgrade("INF_TX_LINE_UPRATE");

        ElectricalAssetState? feederAAsset = null;
        ElectricalAssetState? feederBAsset = null;
        bool isBesLotoLocked = false;
        bool isSubLotoLocked = false;
        bool isGenLotoLocked = false;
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
                else if (string.Equals(asset.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase))
                {
                    isSubLotoLocked = asset.LotoLocked;
                }
                else if (string.Equals(asset.AssetId, "GEN-001", StringComparison.OrdinalIgnoreCase))
                {
                    isGenLotoLocked = asset.LotoLocked;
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

        var context = new PlantSensorContext(
            SubTel: subTel,
            Tick: tick,
            HasPoiDlr: hasPoiDlr,
            FeederAMw: feederAMw,
            FeederBMw: feederBMw,
            FeederAAsset: feederAAsset,
            FeederBAsset: feederBAsset,
            SysCapKwh: sysCapKwh,
            SysStoredKwh: sysStoredKwh,
            IsSubstationBuilt: plant.SubstationTier >= 1,
            IsBessBuilt: racks.Count > 0 || plant.BessCapacityMwh > 0.01,
            IsUpsBuilt: plant.IsUpsBuilt,
            IsAtsBuilt: plant.IsAtsBuilt,
            IsDieselBuilt: plant.IsDieselBuilt,
            IsFeederABuilt: feederAAsset is not null,
            IsFeederBBuilt: feederBAsset is not null);

        return (context, isBesLotoLocked, isSubLotoLocked, feederAAsset?.LotoLocked == true, feederBAsset?.LotoLocked == true, isGenLotoLocked);
    }

    private static bool IsPlantSingletonParentLoto(
        string hostEntityId,
        bool isBesLoto,
        bool isSubLoto,
        bool isFdrALoto,
        bool isFdrBLoto,
        bool isGenLoto) => hostEntityId switch
    {
        "BES-001" => isBesLoto,
        "SUB-001" => isSubLoto,
        "FDR-001" => isFdrALoto,
        "FDR-002" => isFdrBLoto,
        "GEN-001" => isGenLoto,
        _ => false
    };

    private static void AppendPlantAndSiteSensors(
        List<ScadaSensorStatusItem> list,
        ScadaSnapshot snapshot,
        IReadOnlyDictionary<string, SupervisionHealthState> systemHealthMap)
    {
        var wx = snapshot.WeatherSite;
        var plant = snapshot.PlantBessGrid;
        long tick = snapshot.Tick;
        int day = Math.Max(1, wx.DayNumber);

        var plantHealthMap = BuildHealthMapFast(plant.SensorHealth);
        var wxHealthMap = BuildHealthMapFast(wx.SensorHealth);
        var (plantContext, isBesLoto, isSubLoto, isFdrALoto, isFdrBLoto, isGenLoto) = BuildPlantSensorContext(snapshot);

        var singletons = PlantAndBessSensorDescriptors.PlantSingletonSensors;
        for (int i = 0; i < singletons.Length; i++)
        {
            var d = singletons[i];
            if (!PlantAndBessSensorDescriptors.IsInstalledForContext(d, plantContext))
            {
                continue;
            }
            list.Add(EvaluateSingleDescriptor(
                d,
                plant,
                plantContext,
                tick,
                plantHealthMap,
                systemHealthMap,
                defaultLastServicedDay: day,
                parentAssetLotoLocked: IsPlantSingletonParentLoto(d.HostEntityId, isBesLoto, isSubLoto, isFdrALoto, isFdrBLoto, isGenLoto)));
        }

        // --- 12 STRICTLY SINGLE-VALUE SENSORS PER COMMISSIONED BESS RACK (BES-101..BES-1XX) ---
        var racks = plantContext.SubTel.SafeRacks;
        for (int i = 0; i < racks.Count; i++)
        {
            var rack = racks[i];
            var rackCtx = BessRackSensorContext.Create(
                rack.RackId,
                thermalLoopState: plant.BessThermalLoopState,
                thermalLoopMode: plant.SafeEmsRules.ThermalLoopMode,
                isBesLotoLocked: isBesLoto);
            EvaluateDescriptors(
                list,
                PlantAndBessSensorDescriptors.BessRackSensors,
                rack,
                rackCtx,
                tick,
                plantHealthMap,
                systemHealthMap,
                defaultLastServicedDay: day,
                parentAssetLotoLocked: isBesLoto);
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

    private static bool TryBuildSinglePlantOrSiteSensor(
        ScadaSnapshot snapshot,
        string canonicalSensorId,
        IReadOnlyDictionary<string, SupervisionHealthState> systemHealthMap,
        out ScadaSensorStatusItem? sensor)
    {
        sensor = null;
        var wx = snapshot.WeatherSite;
        var plant = snapshot.PlantBessGrid;
        long tick = snapshot.Tick;
        int day = Math.Max(1, wx.DayNumber);

        if (PlantAndBessSensorDescriptors.TryGetBySensorId(canonicalSensorId, out var rawPlantDesc) && rawPlantDesc is not null)
        {
            var plantHealthMap = BuildHealthMapFast(plant.SensorHealth);
            var (plantContext, isBesLoto, isSubLoto, isFdrALoto, isFdrBLoto, isGenLoto) = BuildPlantSensorContext(snapshot);

            if (rawPlantDesc is SensorDescriptor<PlantBessGridState, PlantSensorContext> singletonDesc)
            {
                if (!PlantAndBessSensorDescriptors.IsInstalledForContext(singletonDesc, plantContext))
                {
                    return false;
                }

                sensor = EvaluateSingleDescriptor(
                    singletonDesc,
                    plant,
                    plantContext,
                    tick,
                    plantHealthMap,
                    systemHealthMap,
                    defaultLastServicedDay: day,
                    parentAssetLotoLocked: IsPlantSingletonParentLoto(singletonDesc.HostEntityId, isBesLoto, isSubLoto, isFdrALoto, isFdrBLoto, isGenLoto));
                return true;
            }

            if (rawPlantDesc is SensorDescriptor<BessRackTelemetry, BessRackSensorContext> rackDesc
                && canonicalSensorId.StartsWith("BES-1", StringComparison.OrdinalIgnoreCase))
            {
                int dashIdx = canonicalSensorId.IndexOf('-', 4);
                if (dashIdx <= 4)
                {
                    return false;
                }
                string rackId = canonicalSensorId[..dashIdx];
                var racks = plantContext.SubTel.SafeRacks;
                BessRackTelemetry? rack = null;
                for (int i = 0; i < racks.Count; i++)
                {
                    if (string.Equals(racks[i].RackId, rackId, StringComparison.OrdinalIgnoreCase))
                    {
                        rack = racks[i];
                        break;
                    }
                }
                if (rack is null)
                {
                    return false;
                }

                var rackCtx = BessRackSensorContext.Create(
                    rack.RackId,
                    thermalLoopState: plant.BessThermalLoopState,
                    thermalLoopMode: plant.SafeEmsRules.ThermalLoopMode,
                    isBesLotoLocked: isBesLoto);
                sensor = EvaluateSingleDescriptor(
                    rackDesc,
                    rack,
                    rackCtx,
                    tick,
                    plantHealthMap,
                    systemHealthMap,
                    defaultLastServicedDay: day,
                    parentAssetLotoLocked: isBesLoto);
                return true;
            }
        }

        if (WeatherAndSecuritySensorDescriptors.TryGetBySensorId(canonicalSensorId, out var rawWxDesc)
            && rawWxDesc is SensorDescriptor<WeatherSiteState, WeatherSensorContext> wxDesc)
        {
            var wxHealthMap = BuildHealthMapFast(wx.SensorHealth);
            var wxContext = new WeatherSensorContext(
                Security: wx.SafeSiteSecurity,
                IsOffshore: wx.SiteAccessMode == SiteAccessMode.OFFSHORE);
            if (!wxDesc.CheckInstalled(wx, wxContext))
            {
                return false;
            }

            sensor = EvaluateSingleDescriptor(
                wxDesc,
                wx,
                wxContext,
                tick,
                wxHealthMap,
                systemHealthMap,
                defaultLastServicedDay: day);
            return true;
        }

        return false;
    }

    private static void SamplePlantAndSiteNumericReadings(
        ScadaSnapshot snapshot,
        IReadOnlyDictionary<string, SupervisionHealthState> systemHealthMap,
        Func<string, int, bool> shouldSample,
        Action<string, float> onSample)
    {
        var wx = snapshot.WeatherSite;
        var plant = snapshot.PlantBessGrid;
        IReadOnlyDictionary<string, SensorHealthRecord>? lazyPlantHealthMap = null;
        IReadOnlyDictionary<string, SensorHealthRecord>? lazyWxHealthMap = null;
        var (plantContext, isBesLoto, _, _, _, _) = BuildPlantSensorContext(snapshot);

        var singletons = PlantAndBessSensorDescriptors.PlantSingletonSensors;
        for (int i = 0; i < singletons.Length; i++)
        {
            var descriptor = singletons[i];
            if (!PlantAndBessSensorDescriptors.IsInstalledForContext(descriptor, plantContext))
            {
                continue;
            }

            string sensorId = descriptor.GetSensorId(plant, plantContext);
            if (!shouldSample(sensorId, descriptor.EffectiveDefaultSampleIntervalTicks))
            {
                continue;
            }

            lazyPlantHealthMap ??= BuildHealthMapFast(plant.SensorHealth);
            lazyPlantHealthMap.TryGetValue(sensorId, out var hr);
            bool unavailable = (hr?.RebootTicksRemaining ?? 0) > 0
                || (hr?.HardwareFaultActive ?? false)
                || (hr is not null && hr.HealthPct <= 0.0)
                || (hr?.SoftGlitchActive ?? false);
            if (!unavailable)
            {
                string ctrlId = !string.IsNullOrWhiteSpace(hr?.ControllerModuleId)
                    ? hr.ControllerModuleId
                    : descriptor.GetControllerModuleId(plant, plantContext);
                var ctrlDef = ControllerModuleCatalog.ResolveByModuleId(ctrlId);
                var ctrlHealth = ResolveControllerHealth(systemHealthMap, ctrlDef, ctrlId);
                unavailable = ctrlHealth is SupervisionHealthState.COMMS_LOSS
                    or SupervisionHealthState.WATCHDOG_FAULT
                    or SupervisionHealthState.ISOLATED_RESTARTING;
            }

            if (unavailable)
            {
                onSample(sensorId, float.NaN);
            }
            else
            {
                double val = descriptor.ReadValue(plant, plantContext);
                onSample(sensorId, double.IsFinite(val) ? (float)val : float.NaN);
            }
        }

        var racks = plantContext.SubTel.SafeRacks;
        for (int i = 0; i < racks.Count; i++)
        {
            var rack = racks[i];
            var rackCtx = BessRackSensorContext.Create(
                rack.RackId,
                thermalLoopState: plant.BessThermalLoopState,
                thermalLoopMode: plant.SafeEmsRules.ThermalLoopMode,
                isBesLotoLocked: isBesLoto);
            SampleDescriptors(
                PlantAndBessSensorDescriptors.BessRackSensors,
                rack,
                rackCtx,
                plant.SensorHealth,
                ref lazyPlantHealthMap,
                systemHealthMap,
                DrivetrainArchetype.GEARED_DFIG,
                shouldSample,
                onSample);
        }

        var wxContext = new WeatherSensorContext(
            Security: wx.SafeSiteSecurity,
            IsOffshore: wx.SiteAccessMode == SiteAccessMode.OFFSHORE);
        SampleDescriptors(
            WeatherAndSecuritySensorDescriptors.All,
            wx,
            wxContext,
            wx.SensorHealth,
            ref lazyWxHealthMap,
            systemHealthMap,
            DrivetrainArchetype.GEARED_DFIG,
            shouldSample,
            onSample);
    }
}
