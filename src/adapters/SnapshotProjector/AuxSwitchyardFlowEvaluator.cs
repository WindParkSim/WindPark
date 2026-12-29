using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;

namespace WindPark.Adapters.SnapshotProjector;

/// <summary>
/// Immutable, pure read-only evaluation of all electrical source, bus, feeder, and ATS transfer
/// flow states shared by <c>PlantGridMimicModel</c> and <c>SwitchyardOneLineRenderer</c>.
/// Enforces strict flow conservation and single-source-of-truth Tier-3 <c>COMMS_LOSS</c> awareness.
/// </summary>
public readonly record struct AuxSwitchyardFlowState(
    bool AnyBuilt,
    bool SubBuilt,
    bool AtsBuilt,
    bool UpsBuilt,
    bool GenBuilt,
    bool BessBuilt,
    bool BesAuxBuilt,
    bool GridOnline,
    bool SubLive,
    bool AnyFeederLive,
    bool AuxBusLive,
    bool UpsOutputLive,
    bool UpsFeedLive,
    bool GenOutputLive,
    bool GenFeedLive,
    bool BessOutputLive,
    bool BessFeedLive,
    bool GridToSubFlow,
    bool SubToGridFlow,
    bool FeedersToSubFlow,
    bool GridToAtsFlow,
    bool UpsToAtsFlow,
    bool AtsToUpsFlow,
    bool DieselToAtsFlow,
    bool BessToAtsFlow,
    bool AtsToBessFlow,
    bool GridToAtsStandbyFlow,
    bool UpsToAtsStandbyFlow,
    bool DieselToAtsStandbyFlow,
    bool BessToAtsStandbyFlow,
    bool SubCommsLoss,
    bool BessCommsLoss,
    bool UpsCommsLoss,
    bool AtsCommsLoss,
    bool GenCommsLoss);

/// <summary>
/// Single canonical evaluator for switchyard, collector feeder, BESS, UPS, ATS, and backup diesel
/// energization and directional flow conservation (zero cross-engine imports, zero magic literals).
/// </summary>
public static class AuxSwitchyardFlowEvaluator
{
    public const double FlowActiveThresholdMw = 0.01;
    public const double AuxFlowActiveThresholdMw = 0.005;
    public const double BessBuiltCapacityThresholdMwh = 0.01;
    public const double UpsMinLiveOutputVoltageV = 100.0;
    public const double UpsMinLiveChargePct = 0.1;
    public const double DieselMinLiveOutputVoltageV = 400.0;
    public const double BessIslandedMinSocPct = 8.0;
    public const double BessStandbyMinSocPct = PlantAndBessSensorDescriptors.BessSysSocCriticalPct;
    public const double BessFullChargeCutoffSocPct = 99.9;

    public static AuxSwitchyardFlowState Evaluate(
        ScadaSnapshot snapshot,
        IReadOnlySet<string>? faultedModules = null,
        double bessToAuxMw = -1.0)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var plant = snapshot.PlantBessGrid;
        double totalOutputMw = snapshot.PlantKpis.TotalOutputMw;
        if (faultedModules is null && snapshot.SystemHealth is { Count: > 0 })
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < snapshot.SystemHealth.Count; i++)
            {
                var h = snapshot.SystemHealth[i];
                if (h.HealthState is SupervisionHealthState.COMMS_LOSS or SupervisionHealthState.WATCHDOG_FAULT
                    && !string.IsNullOrWhiteSpace(h.ModuleId))
                {
                    set.Add(h.ModuleId);
                }
            }
            faultedModules = set;
        }

        return Evaluate(plant, totalOutputMw, faultedModules, bessToAuxMw);
    }

    public static AuxSwitchyardFlowState Evaluate(
        PlantBessGridState plant,
        double totalOutputMw,
        IReadOnlySet<string>? faultedModules = null,
        double bessToAuxMw = -1.0)
    {
        ArgumentNullException.ThrowIfNull(plant);
        var tel = plant.SafeSubstationTelemetry;
        var assets = plant.ElectricalAssets ?? Array.Empty<ElectricalAssetState>();

        ElectricalAssetState? Find(string id)
        {
            for (int i = 0; i < assets.Count; i++)
            {
                if (string.Equals(assets[i].AssetId, id, StringComparison.OrdinalIgnoreCase))
                {
                    return assets[i];
                }
            }
            return null;
        }

        bool IsModuleFaulted(string moduleId) =>
            faultedModules is not null && faultedModules.Contains(moduleId);

        var sub = Find("SUB-001");
        var ats = Find("ATS-001");
        var ups = Find("UPS-001");
        var gen = Find("GEN-001");
        var bes = Find("BES-001");
        var besAux = Find("BES-AUX");

        bool subBuilt = plant.SubstationTier >= 1;
        bool atsBuilt = plant.IsAtsBuilt;
        bool upsBuilt = plant.IsUpsBuilt;
        bool genBuilt = plant.IsDieselBuilt;
        bool besBuilt = plant.BessCapacityMwh > BessBuiltCapacityThresholdMwh;
        bool besAuxBuilt = besBuilt && besAux is not null;

        bool anyFeederBuilt = false;
        bool closedFeederExists = false;
        for (int i = 0; i < assets.Count; i++)
        {
            var a = assets[i];
            if (!a.AssetId.StartsWith("FDR-", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            anyFeederBuilt = true;
            if (a.BreakerClosed && !a.LotoLocked && !IsAssetFaulted(a))
            {
                closedFeederExists = true;
            }
        }

        bool anyBuilt = (subBuilt && sub is not null)
            || (atsBuilt && ats is not null)
            || (upsBuilt && ups is not null)
            || (genBuilt && gen is not null)
            || (besBuilt && bes is not null)
            || anyFeederBuilt;

        bool subCommsLoss = IsModuleFaulted(PlantControllerIds.SubRtuXfmr)
            || IsModuleFaulted(PlantControllerIds.SubIedPoi)
            || IsModuleFaulted(PlantControllerIds.SubRtuAux);
        bool bessCommsLoss = IsModuleFaulted(PlantControllerIds.BesPlcBms)
            || IsModuleFaulted(PlantControllerIds.BesPlcPcs)
            || IsModuleFaulted(PlantControllerIds.BesRtuSafe);
        bool upsCommsLoss = IsModuleFaulted(PlantControllerIds.UpsPlc) || IsModuleFaulted(PlantControllerIds.SubRtuAux);
        bool atsCommsLoss = IsModuleFaulted(PlantControllerIds.AtsPlc) || IsModuleFaulted(PlantControllerIds.SubRtuAux);
        bool genCommsLoss = IsModuleFaulted(PlantControllerIds.GenRtuAux);

        bool gridOnline = !plant.UtilityBlackoutActive;
        bool legacyEmergencyTrip = !plant.PlantEmergencyActive && plant.PlantPosture == PlantPosture.EMERGENCY_PLANT_TRIP;

        bool subBreakerClosed = sub?.BreakerClosed ?? true;
        bool subLoto = sub?.LotoLocked == true;
        bool subFaulted = sub is not null && IsAssetFaulted(sub);
        bool subLive = subBuilt && (sub is null || (!subFaulted && !subLoto && subBreakerClosed)) && gridOnline && !legacyEmergencyTrip;
        bool anyFeederLive = subLive && closedFeederExists;

        bool atsClosedAndOnline = atsBuilt
            && plant.AtsTransferMode != AtsTransferMode.MANUAL_OFF
            && (ats?.BreakerClosed ?? true)
            && ats?.LotoLocked != true
            && ats?.Faulted != true
            && ats?.FireActive != true
            && ats?.EmergencyLockout != true;

        bool upsBreakerClosed = upsBuilt && (ups?.BreakerClosed ?? true);
        bool upsLoto = upsBuilt && (ups?.LotoLocked == true);
        bool upsFaulted = ups is not null && IsAssetFaulted(ups);
        bool upsOutputLive = upsBuilt
            && upsBreakerClosed
            && !upsLoto
            && !upsFaulted
            && plant.UpsOperatingMode != AuxUnitOperatingMode.IDLE_OFF
            && plant.UpsChargePct > UpsMinLiveChargePct
            && plant.UpsEnergizeTicksRemaining == 0;
        bool upsFeedVoltageOk = plant.UpsOutputVoltageV >= UpsMinLiveOutputVoltageV;
        bool upsFeedLive = atsClosedAndOnline
            && upsOutputLive
            && upsFeedVoltageOk
            && plant.AuxBusSource == AuxBusSource.UPS_BATTERY;

        bool genBreakerClosed = genBuilt && (gen?.BreakerClosed ?? true);
        bool genLoto = genBuilt && (gen?.LotoLocked == true);
        bool genFaulted = gen is not null && IsAssetFaulted(gen);
        bool genOutputLive = genBuilt
            && genBreakerClosed
            && !genLoto
            && !genFaulted
            && !plant.DieselFailedToStartLocked
            && (plant.DieselOutputVoltageV >= DieselMinLiveOutputVoltageV
                || plant.AuxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR
                || (tel.DieselRunState == 1 && plant.DieselSpoolUpTicksRemaining == 0));
        bool genFeedLive = atsClosedAndOnline
            && genOutputLive
            && plant.AuxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR;

        bool besTieLive = besBuilt
            && bes is not null
            && !IsAssetFaulted(bes)
            && !bes.LotoLocked
            && bes.BreakerClosed
            && (!besAuxBuilt || (!IsAssetFaulted(besAux!) && !besAux!.LotoLocked && besAux.BreakerClosed));
        bool bessInBlackStart = plant.BessPcsMode == BessPcsMode.ISLANDED_BLACK_START
            || plant.AuxBusSource == AuxBusSource.BESS_ISLANDED_PCS;
        double bessMinSoc = plant.AuxBusSource == AuxBusSource.BESS_ISLANDED_PCS
            ? BessIslandedMinSocPct
            : BessStandbyMinSocPct;
        bool bessAuxFlowOk = bessToAuxMw < 0.0 || bessToAuxMw > AuxFlowActiveThresholdMw;
        bool bessOutputLive = besTieLive
            && !plant.BessThermalLockoutActive
            && plant.BessSocPct > bessMinSoc
            && bessInBlackStart
            && bessAuxFlowOk;
        bool bessFeedLive = atsClosedAndOnline
            && bessOutputLive
            && plant.AuxBusSource == AuxBusSource.BESS_ISLANDED_PCS;

        bool auxBusLive = atsClosedAndOnline && plant.AuxBusSource != AuxBusSource.DE_ENERGIZED;
        bool gridToAts = auxBusLive && subLive && plant.AuxBusSource == AuxBusSource.GRID_STATION_SERVICE;
        bool gridToAtsStandby = atsBuilt && subLive && !gridToAts;
        bool upsToAtsStandby = atsBuilt
            && upsOutputLive
            && upsFeedVoltageOk
            && plant.UpsOperatingMode == AuxUnitOperatingMode.START_RUN
            && !upsFeedLive;
        bool dieselToAtsStandby = atsBuilt && genOutputLive && !genFeedLive;
        bool bessToAtsStandby = atsBuilt && bessOutputLive && !bessFeedLive;

        bool atsToUps = auxBusLive
            && (gridToAts || genFeedLive || bessFeedLive)
            && upsBuilt && upsBreakerClosed && !upsLoto && !upsFaulted
            && plant.UpsOperatingMode == AuxUnitOperatingMode.AUTO_STANDBY;

        bool bessChargingMode = plant.BessPcsMode is BessPcsMode.CHARGE_CURTAILMENT or BessPcsMode.CHARGE_ARBITRAGE;
        bool atsToBess = genFeedLive
            && !subLive
            && besTieLive
            && bessChargingMode
            && plant.BessSocPct < BessFullChargeCutoffSocPct;

        bool subToGrid = subLive && plant.PoiExportMw > FlowActiveThresholdMw;
        bool gridToSub = subLive
            && !subToGrid
            && (plant.PoiExportMw < -FlowActiveThresholdMw
                || gridToAts
                || (besBuilt && bessChargingMode && plant.BessSocPct < BessFullChargeCutoffSocPct));
        bool feedersToSub = anyFeederLive && totalOutputMw > FlowActiveThresholdMw;

        return new AuxSwitchyardFlowState(
            AnyBuilt: anyBuilt,
            SubBuilt: subBuilt,
            AtsBuilt: atsBuilt,
            UpsBuilt: upsBuilt,
            GenBuilt: genBuilt,
            BessBuilt: besBuilt,
            BesAuxBuilt: besAuxBuilt,
            GridOnline: gridOnline,
            SubLive: subLive,
            AnyFeederLive: anyFeederLive,
            AuxBusLive: auxBusLive,
            UpsOutputLive: upsOutputLive && upsFeedVoltageOk,
            UpsFeedLive: upsFeedLive,
            GenOutputLive: genOutputLive,
            GenFeedLive: genFeedLive,
            BessOutputLive: bessOutputLive,
            BessFeedLive: bessFeedLive,
            GridToSubFlow: gridToSub,
            SubToGridFlow: subToGrid,
            FeedersToSubFlow: feedersToSub,
            GridToAtsFlow: gridToAts,
            UpsToAtsFlow: upsFeedLive,
            AtsToUpsFlow: atsToUps,
            DieselToAtsFlow: genFeedLive,
            BessToAtsFlow: bessFeedLive,
            AtsToBessFlow: atsToBess,
            GridToAtsStandbyFlow: gridToAtsStandby,
            UpsToAtsStandbyFlow: upsToAtsStandby,
            DieselToAtsStandbyFlow: dieselToAtsStandby,
            BessToAtsStandbyFlow: bessToAtsStandby,
            SubCommsLoss: subCommsLoss,
            BessCommsLoss: bessCommsLoss,
            UpsCommsLoss: upsCommsLoss,
            AtsCommsLoss: atsCommsLoss,
            GenCommsLoss: genCommsLoss);
    }

    public static bool IsAssetFaulted(ElectricalAssetState asset) =>
        asset.Faulted || asset.FireActive || asset.EmergencyLockout;
}
