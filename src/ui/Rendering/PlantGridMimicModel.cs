using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Runtime;
using WindPark.UI.Helpers;

namespace WindPark.UI.Rendering;

public enum MimicTurbineVisualState
{
    EMPTY_SLOT,
    NOMINAL,
    CONSTRAINED_COMMAND,
    DERATED_CURTAILED,
    PARKED_OFFLINE,
    LOTO,
    FAULT_TRIP,
    CATASTROPHIC_FAILURE,
    ACTIVE_NACELLE_FIRE,
    COMMS_TIMEOUT,
    CONSTRUCTION_LOTO,
    CONSTRUCTION_NO_LOTO
}

public enum MimicSwitchKind
{
    UNBUILT,
    FLOW,
    IDLE_CLOSED,
    OPEN,
    FAULT,
    LOTO,
    COMMS_LOSS
}

public enum MimicConstructionOverlay
{
    NONE,
    LOTO_REQUIRED,
    NO_LOTO
}

public enum MimicBessVisualMode
{
    UNBUILT,
    IDLE,
    CHARGE,
    DISCHARGE,
    AUTO,
    ISLANDED,
    BLACKOUT_FAULT,
    LOTO
}

public enum MimicBessRackVisualState
{
    HEALTHY,
    WARNING,
    FAILED_EOL,
    COMMS_TIMEOUT,
    CONSTRUCTION_LOTO,
    CONSTRUCTION_NO_LOTO
}

public sealed record MimicTurbineSlot(
    string? TurbineId,
    MimicTurbineVisualState VisualState,
    double ActivePowerMw,
    double RotorSpeedMultiplier);

public sealed record MimicFeederModel(
    string FeederId,
    int PlannedSlotCount,
    int BuiltTurbineCount,
    int OnlineTurbineCount,
    int FaultTurbineCount,
    int TimeoutTurbineCount,
    double ExportMw,
    bool BreakerClosed,
    bool LotoLocked,
    bool BreakerFaulted,
    bool IsExporting,
    MimicConstructionOverlay ConstructionOverlay,
    MimicSwitchKind SwitchKind,
    string StatusBadgeText,
    IReadOnlyList<MimicTurbineSlot> Slots);

public sealed record MimicBessRackModel(
    string RackId,
    MimicBessRackVisualState VisualState);

public sealed record MimicBessModel(
    bool IsBuilt,
    MimicBessVisualMode VisualMode,
    MimicConstructionOverlay ConstructionOverlay,
    string ModeBadgeText,
    string ModeDetailText,
    double SocPct,
    double SohPct,
    double RatedPowerMw,
    double CapacityMwh,
    bool LotoLocked,
    bool CommsLoss,
    MimicSwitchKind TopSwitchKind,
    double WindToBessMw,
    double GridToBessMw,
    double BessToSubMw,
    double DieselToBessMw,
    double BessToAuxMw,
    IReadOnlyList<MimicBessRackModel> Racks,
    MimicSwitchKind AuxSwitchKind = MimicSwitchKind.UNBUILT);

public sealed record MimicSubstationModel(
    int Tier,
    bool IsBuilt,
    bool LotoLocked,
    bool CommsLoss,
    bool IsTrippedOrBlackout,
    bool IsThermalWarning,
    double TopOilTempC,
    double EffectivePoiCapMw,
    MimicConstructionOverlay ConstructionOverlay,
    string? BannerOverrideText,
    string StatusFooterText,
    MimicSwitchKind PoiSwitchKind,
    bool PoiBreakerClosed);

public enum MimicAtsInputFeed
{
    NONE,
    GRID_STATION_SERVICE,
    BACKUP_DIESEL_GENERATOR,
    BESS_ISLANDED_PCS,
    UPS_BATTERY
}

/// <summary>
/// Canonical internal ATS power-supply tracker: records whether the Station Aux ATS bus is
/// physically receiving power and from which verified incoming feed. Enforces flow conservation
/// so the mimic never renders outgoing ATS -> UPS power unless a live upstream feed is entering the ATS.
/// </summary>
public sealed record MimicAtsPowerState(
    bool IsReceivingPower,
    MimicAtsInputFeed ActiveInputFeed,
    bool GridFeedLive,
    bool DieselFeedLive,
    bool BessFeedLive,
    bool UpsFeedLive)
{
    public bool CanFeedUps => IsReceivingPower
        && ActiveInputFeed is MimicAtsInputFeed.GRID_STATION_SERVICE
            or MimicAtsInputFeed.BACKUP_DIESEL_GENERATOR
            or MimicAtsInputFeed.BESS_ISLANDED_PCS;
}

public sealed record MimicAuxBusModel(
    AuxBusSource Source,
    MimicAtsPowerState AtsPower,
    bool IsDeadBus,
    bool GridAuxFeedActive,
    bool DieselRunning,
    bool DieselStartFailed,
    bool DieselTestOrSpooling,
    double DieselFuelPct,
    double UpsChargePct,
    bool DieselToAtsFlowActive,
    bool AtsToUpsFlowActive,
    bool UpsToAtsFlowActive,
    string AtsLabel,
    string AtsSubLabel,
    string DieselValueLabel,
    string DieselSubLabel,
    string UpsSubLabel,
    bool DieselBreakerClosed = true,
    bool DieselLotoLocked = false,
    bool AnyAuxAssetBuilt = true,
    bool GridToAtsStandbyFlow = false,
    bool DieselToAtsStandbyFlow = false,
    bool UpsToAtsStandbyFlow = false,
    bool BessToAtsStandbyFlow = false,
    MimicSwitchKind AtsSwitchKind = MimicSwitchKind.UNBUILT,
    MimicSwitchKind UpsSwitchKind = MimicSwitchKind.UNBUILT,
    MimicSwitchKind DieselSwitchKind = MimicSwitchKind.UNBUILT,
    bool UpsBreakerClosed = true,
    bool UpsLotoLocked = false,
    bool UpsBuilt = true,
    bool AtsBuilt = true,
    bool DieselBuilt = true,
    MimicConstructionOverlay UpsConstructionOverlay = MimicConstructionOverlay.NONE,
    MimicConstructionOverlay AtsConstructionOverlay = MimicConstructionOverlay.NONE,
    MimicConstructionOverlay DieselConstructionOverlay = MimicConstructionOverlay.NONE);

public sealed record PlantGridMimicModel(
    string HeaderMapPillText,
    bool IsOffshore,
    int MaxFeederCount,
    int BuiltTurbineCount,
    int MaxPadCount,
    double TotalFeederGenerationMw,
    double WindToSubstationMw,
    double PoiExportMw,
    double PoiImportMw,
    double ExternalGridFeedMw,
    double GridDemandMw,
    double SpotPriceUsdPerMwh,
    bool UtilityBlackoutActive,
    bool PlantEmergencyActive,
    bool Bus34KvEnergized,
    ConsumerGridAssessment ConsumerAssessment,
    PowerBalanceMetrics PowerBalance,
    IReadOnlyList<MimicFeederModel> VisibleFeeders,
    MimicSubstationModel Substation,
    MimicBessModel Bess,
    MimicAuxBusModel AuxBus);

/// <summary>
/// Pure, deterministic projection mapping a player-safe ScadaSnapshot (and optional MapPreset blueprint)
/// into the Wallboard A3 Plant &amp; Grid One-Line Mimic state model.
/// </summary>
public static class PlantGridMimicModelBuilder
{
    public const double FlowActiveThresholdMw = 0.05;

    public static PlantGridMimicModel Build(
        ScadaSnapshot snapshot,
        MapPreset? mapPreset = null,
        string? displayPlantName = null)
    {
        var plant = snapshot.PlantBessGrid;
        var wx = snapshot.WeatherSite;
        var work = snapshot.WorkEmergency;
        var turbines = snapshot.TurbineFleet.Turbines;
        var elecAssets = plant.ElectricalAssets ?? Array.Empty<ElectricalAssetState>();
        var workOrders = work.WorkOrders ?? Array.Empty<WorkOrderRecord>();
        var systemHealth = snapshot.SystemHealth ?? Array.Empty<PlayerSystemHealthRecord>();

        // Single upfront pass collecting faulted controllers & turbine prefixes (zero allocations when plant is healthy).
        HashSet<string>? faultedModules = null;
        HashSet<string>? faultedTurbineIds = null;
        for (int hi = 0; hi < systemHealth.Count; hi++)
        {
            var entry = systemHealth[hi];
            if (entry.HealthState is not (SupervisionHealthState.COMMS_LOSS or SupervisionHealthState.WATCHDOG_FAULT))
            {
                continue;
            }

            string moduleId = entry.ModuleId;
            if (string.IsNullOrEmpty(moduleId))
            {
                continue;
            }

            faultedModules ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            faultedModules.Add(moduleId);

            if (moduleId.StartsWith("TUR-", StringComparison.OrdinalIgnoreCase))
            {
                int secondDash = moduleId.IndexOf('-', 4);
                if (secondDash > 4)
                {
                    faultedTurbineIds ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    faultedTurbineIds.Add(moduleId[..secondDash]);
                }
            }
        }

        bool isOffshore = wx.SiteAccessMode == SiteAccessMode.OFFSHORE;
        bool utilityBlackout = plant.UtilityBlackoutActive;
        bool plantEmergencyActive = plant.PlantEmergencyActive;
        bool plantEmergencyPreIsolation = plantEmergencyActive
            && plant.PlantEmergencyPhase is PlantEmergencyPhase.STEP_1_GENERAL_ALARM_EVACUATION
                or PlantEmergencyPhase.STEP_4_BESS_IDLE
                or PlantEmergencyPhase.STEP_5_TURBINE_SPIN_DOWN;
        bool legacyEmergencyTrip = !plantEmergencyActive && plant.PlantPosture == PlantPosture.EMERGENCY_PLANT_TRIP;
        bool plantEmergency = plantEmergencyActive || legacyEmergencyTrip;

        var subAsset = FindAsset(elecAssets, "SUB-001");
        var bessAsset = FindAsset(elecAssets, "BES-001");
        bool subBuilt = plant.SubstationTier > 0;
        bool subLoto = subAsset?.LotoLocked == true;
        bool subBreakerClosed = subBuilt && (subAsset?.BreakerClosed ?? true) && !legacyEmergencyTrip && !utilityBlackout;
        bool subAssetFault = subAsset is not null && (subAsset.Faulted || subAsset.FireActive || subAsset.EmergencyLockout);
        bool subCommsLoss = faultedModules is not null
            && (faultedModules.Contains(PlantControllerIds.SubRtuXfmr)
                || faultedModules.Contains(PlantControllerIds.SubIedPoi)
                || faultedModules.Contains(PlantControllerIds.SubRtuAux));
        var subTel = plant.SafeSubstationTelemetry;
        bool subBuchholzTrip = !subTel.MainXfmrBuchholzNormal;
        var xfmrOilSev = ScadaSensorStatusBuilder.EvaluateSingleSensorSeverity(snapshot, PlantSensorIds.SubXfmrOil, out bool xfmrOilCommsLoss);
        if (xfmrOilCommsLoss)
        {
            subCommsLoss = true;
        }
        bool subThermalWarn = subTel.MainXfmrThermalDerateActive
            || (!subCommsLoss && xfmrOilSev is SensorThresholdSeverity.WARNING or SensorThresholdSeverity.CRITICAL);

        // Determine per-feeder planned slot capacity from MapPreset (falling back gracefully when absent).
        var plannedSlotsByFeeder = ResolvePlannedSlotsByFeeder(mapPreset, turbines, work.ActiveConstructionProject, isOffshore, out int maxFeederCount, out int maxPadCount);

        // Identify active (open) work orders for construction/upgrade overlay detection.
        var openWorkOrders = workOrders
            .Where(static w => w.Status is not (WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED))
            .ToList();

        // Build visible (non-zero-turbine) feeders in canonical order (FDR-001..FDR-00N).
        bool plantExportBlocked = utilityBlackout || legacyEmergencyTrip || subLoto || !subBuilt || !subBreakerClosed || subAssetFault || subBuchholzTrip;
        var turbinesByFeeder = turbines
            .GroupBy(static t => t.FeederId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(static g => g.Key.ToUpperInvariant(), static g => g.OrderBy(static t => t.TurbineId, StringComparer.OrdinalIgnoreCase).ToList(), StringComparer.OrdinalIgnoreCase);

        var activeNewPad = work.ActiveConstructionProject is { ProjectKind: ConstructionProjectKind.NEW_PAD } np
            && !turbines.Any(t => string.Equals(t.TurbineId, np.TurbineId, StringComparison.OrdinalIgnoreCase))
            ? np
            : null;

        var candidateFeederIds = plannedSlotsByFeeder.Keys
            .Concat(turbinesByFeeder.Keys)
            .Concat(activeNewPad is not null ? [activeNewPad.FeederId.ToUpperInvariant()] : Array.Empty<string>())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static id => id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var visibleFeeders = new List<MimicFeederModel>();
        double totalFeederGenMw = 0.0;

        foreach (string feederId in candidateFeederIds)
        {
            turbinesByFeeder.TryGetValue(feederId, out var fdrTurbines);
            fdrTurbines ??= [];
            bool hasNewPadHere = activeNewPad is not null
                && string.Equals(activeNewPad.FeederId, feederId, StringComparison.OrdinalIgnoreCase);

            // Hide feeders with zero turbines (neither commissioned nor actively building).
            if (fdrTurbines.Count == 0 && !hasNewPadHere)
            {
                continue;
            }

            var fdrAsset = FindAsset(elecAssets, feederId);
            bool fdrLoto = fdrAsset?.LotoLocked == true;
            bool fdrFaulted = fdrAsset is not null && (fdrAsset.Faulted || fdrAsset.FireActive || fdrAsset.EmergencyLockout);
            bool fdrCommsLoss = faultedModules is not null && faultedModules.Contains(PlantControllerIds.FeederIed(feederId));
            bool fdrBreakerClosed = !fdrLoto && !fdrFaulted && (fdrAsset?.BreakerClosed ?? true) && !utilityBlackout && !legacyEmergencyTrip;
            bool fdrBlocked = plantExportBlocked || !fdrBreakerClosed || fdrLoto || fdrFaulted;

            var fdrConstruction = ResolveFeederConstructionOverlay(feederId, fdrLoto, openWorkOrders);

            int plannedSlots = plannedSlotsByFeeder.TryGetValue(feederId, out int ps)
                ? Math.Max(ps, fdrTurbines.Count + (hasNewPadHere ? 1 : 0))
                : Math.Max(isOffshore ? 8 : 6, fdrTurbines.Count + (hasNewPadHere ? 1 : 0));

            var slots = new List<MimicTurbineSlot>(plannedSlots);
            int onlineCount = 0;
            int faultCount = 0;
            int timeoutCount = 0;
            double feederMw = 0.0;

            foreach (var t in fdrTurbines)
            {
                var (tState, speedMult) = ClassifyTurbine(
                    t,
                    fdrBlocked,
                    faultedTurbineIds,
                    work.ActiveConstructionProject,
                    openWorkOrders);

                bool isGenerating = !fdrBlocked
                    && t.BreakerClosed
                    && tState is MimicTurbineVisualState.NOMINAL or MimicTurbineVisualState.CONSTRAINED_COMMAND or MimicTurbineVisualState.DERATED_CURTAILED
                    && t.ActivePowerMw > FlowActiveThresholdMw;
                double unitMw = isGenerating ? Math.Max(0.0, t.ActivePowerMw) : 0.0;
                feederMw += unitMw;

                if (tState is MimicTurbineVisualState.NOMINAL or MimicTurbineVisualState.CONSTRAINED_COMMAND or MimicTurbineVisualState.DERATED_CURTAILED)
                {
                    onlineCount++;
                }
                else if (tState is MimicTurbineVisualState.FAULT_TRIP or MimicTurbineVisualState.CATASTROPHIC_FAILURE or MimicTurbineVisualState.ACTIVE_NACELLE_FIRE)
                {
                    faultCount++;
                }
                else if (tState == MimicTurbineVisualState.COMMS_TIMEOUT)
                {
                    timeoutCount++;
                }

                slots.Add(new MimicTurbineSlot(
                    TurbineId: t.TurbineId,
                    VisualState: tState,
                    ActivePowerMw: unitMw,
                    RotorSpeedMultiplier: speedMult));
            }

            if (hasNewPadHere && activeNewPad is not null)
            {
                bool newPadRequiresLoto = DoesConstructionRequireLoto(activeNewPad, openWorkOrders, isTurbineLotoLocked: false);
                slots.Add(new MimicTurbineSlot(
                    TurbineId: activeNewPad.TurbineId,
                    VisualState: newPadRequiresLoto ? MimicTurbineVisualState.CONSTRUCTION_LOTO : MimicTurbineVisualState.CONSTRUCTION_NO_LOTO,
                    ActivePowerMw: 0.0,
                    RotorSpeedMultiplier: 0.0));
            }

            int builtCount = slots.Count;
            while (slots.Count < plannedSlots)
            {
                slots.Add(new MimicTurbineSlot(null, MimicTurbineVisualState.EMPTY_SLOT, 0.0, 0.0));
            }

            feederMw = Math.Round(feederMw, 1);
            bool feederExporting = !fdrBlocked && feederMw > FlowActiveThresholdMw;
            totalFeederGenMw += feederMw;

            MimicSwitchKind fdrSwitchKind = fdrCommsLoss
                ? MimicSwitchKind.COMMS_LOSS
                : fdrLoto
                    ? MimicSwitchKind.LOTO
                    : fdrFaulted
                        ? MimicSwitchKind.FAULT
                        : !fdrBreakerClosed
                            ? MimicSwitchKind.OPEN
                            : feederExporting
                                ? MimicSwitchKind.FLOW
                                : MimicSwitchKind.IDLE_CLOSED;

            string badgeText = fdrConstruction != MimicConstructionOverlay.NONE
                ? "WO"
                : fdrLoto
                    ? "LOTO"
                    : fdrFaulted
                        ? "TRIP"
                        : fdrCommsLoss
                            ? "COMMS"
                            : !fdrBreakerClosed
                                ? "OPEN"
                                : faultCount > 0
                                    ? $"{faultCount} FLT"
                                    : timeoutCount > 0
                                        ? "COMMS"
                                        : $"{onlineCount}/{builtCount}";

            visibleFeeders.Add(new MimicFeederModel(
                FeederId: feederId,
                PlannedSlotCount: plannedSlots,
                BuiltTurbineCount: builtCount,
                OnlineTurbineCount: onlineCount,
                FaultTurbineCount: faultCount,
                TimeoutTurbineCount: timeoutCount,
                ExportMw: feederMw,
                BreakerClosed: fdrBreakerClosed,
                LotoLocked: fdrLoto,
                BreakerFaulted: fdrFaulted,
                IsExporting: feederExporting,
                ConstructionOverlay: fdrConstruction,
                SwitchKind: fdrSwitchKind,
                StatusBadgeText: badgeText,
                Slots: slots));
        }

        totalFeederGenMw = Math.Round(totalFeederGenMw, 1);

        // =====================================================================
        // BESS 3-PATH FLOW DECOMPOSITION, RACK STATES & MODE GRAMMAR
        // =====================================================================
        var bessModel = BuildBessModel(
            snapshot,
            plant,
            bessAsset,
            work.ActiveBessConstructionProject,
            openWorkOrders,
            faultedModules,
            subBuilt,
            subBreakerClosed,
            subLoto,
            utilityBlackout,
            legacyEmergencyTrip,
            totalFeederGenMw);

        // Wind reaching Substation = total active feeder generation minus wind diverted straight into BESS!
        double windToSubMw = Math.Round(Math.Max(0.0, totalFeederGenMw - bessModel.WindToBessMw), 1);

        // =====================================================================
        // MAIN SUBSTATION & POI BREAKER MODEL
        // =====================================================================
        var subModel = BuildSubstationModel(
            plant,
            subTel,
            subBuilt,
            subLoto,
            subBreakerClosed,
            subAssetFault,
            subBuchholzTrip,
            subCommsLoss,
            subThermalWarn,
            utilityBlackout,
            plantEmergencyActive,
            plantEmergencyPreIsolation,
            legacyEmergencyTrip,
            work.ActiveSubstationUpgrade,
            bessModel.GridToBessMw);

        // =====================================================================
        // STATION AUXILIARY & BLACK-START BUS MODEL
        // =====================================================================
        var auxModel = BuildAuxBusModel(
            plant,
            subTel,
            faultedModules,
            totalFeederGenMw,
            bessModel.BessToAuxMw,
            bessModel.DieselToBessMw,
            work.SafeActivePlantUpgrades);

        // =====================================================================
        // HEADER PILL, BUS ENERGIZATION, CONSUMER LOAD & PUSH/PULL METRICS
        // =====================================================================
        bool bus34Energized = subBuilt && !utilityBlackout && !legacyEmergencyTrip && !subLoto && subBreakerClosed
            && (totalFeederGenMw > FlowActiveThresholdMw || bessModel.WindToBessMw > FlowActiveThresholdMw);

        var consumerAssessment = ConsumerGridPowerEvaluator.Evaluate(snapshot);
        var powerBalance = PlantOverviewMetricsCalculator.ComputePowerBalance(snapshot);

        string mapLabel = string.IsNullOrWhiteSpace(displayPlantName)
            ? (mapPreset?.DisplayName ?? wx.MapId.Replace('-', ' ').ToUpperInvariant())
            : displayPlantName.Trim();
        int dashIdx = mapLabel.IndexOf(" - ", StringComparison.Ordinal);
        if (dashIdx > 0)
        {
            mapLabel = mapLabel[..dashIdx];
        }

        string accessText = isOffshore ? "OFFSHORE" : "ONSHORE";
        string headerPill = $"{mapLabel.ToUpperInvariant()}  •  {accessText}  •  TIER {plant.SubstationTier}  •  {turbines.Count} / {maxPadCount} TURBINES";

        return new PlantGridMimicModel(
            HeaderMapPillText: headerPill,
            IsOffshore: isOffshore,
            MaxFeederCount: maxFeederCount,
            BuiltTurbineCount: turbines.Count,
            MaxPadCount: maxPadCount,
            TotalFeederGenerationMw: totalFeederGenMw,
            WindToSubstationMw: windToSubMw,
            PoiExportMw: Math.Round(Math.Max(0.0, plant.PoiExportMw), 1),
            PoiImportMw: Math.Round(Math.Max(0.0, plant.PoiImportMw), 1),
            ExternalGridFeedMw: Math.Round(Math.Max(0.0, plant.ExternalGridFeedMw), 1),
            GridDemandMw: Math.Round(Math.Max(0.0, plant.GridDemandMw), 1),
            SpotPriceUsdPerMwh: plant.SpotPriceUsdPerMwh,
            UtilityBlackoutActive: utilityBlackout,
            PlantEmergencyActive: plantEmergency,
            Bus34KvEnergized: bus34Energized,
            ConsumerAssessment: consumerAssessment,
            PowerBalance: powerBalance,
            VisibleFeeders: visibleFeeders,
            Substation: subModel,
            Bess: bessModel,
            AuxBus: auxModel);
    }

    private static (MimicTurbineVisualState State, double SpeedMult) ClassifyTurbine(
        TurbineUnitState t,
        bool feederBlocked,
        HashSet<string>? faultedTurbineIds,
        ConstructionProjectRecord? activeConstruction,
        IReadOnlyList<WorkOrderRecord> openWorkOrders)
    {
        if (t.NacelleFireActive)
        {
            return (MimicTurbineVisualState.ACTIVE_NACELLE_FIRE, 0.0);
        }

        if (t.CatastrophicFailure)
        {
            return (MimicTurbineVisualState.CATASTROPHIC_FAILURE, 0.0);
        }

        bool isLoto = t.LotoLocked || t.OperationalState == TurbineOperationalState.LOTO_MAINTENANCE;

        // Check active construction / repowering / capital expansion WO targeting this turbine.
        bool isActiveConstructionTarget = activeConstruction is not null
            && string.Equals(activeConstruction.TurbineId, t.TurbineId, StringComparison.OrdinalIgnoreCase);
        var matchingExpansionWo = openWorkOrders.FirstOrDefault(w =>
            string.Equals(w.TargetEntityId, t.TurbineId, StringComparison.OrdinalIgnoreCase)
            && (w.IsCapitalExpansion || w.WorkType == WorkOrderType.MAJOR_COMPONENT_SWAP));

        if (isActiveConstructionTarget || matchingExpansionWo is not null)
        {
            bool reqLoto = isLoto
                || (activeConstruction is not null && isActiveConstructionTarget && DoesConstructionRequireLoto(activeConstruction, openWorkOrders, isLoto))
                || (matchingExpansionWo?.RequiresLoto == true);
            return (reqLoto ? MimicTurbineVisualState.CONSTRUCTION_LOTO : MimicTurbineVisualState.CONSTRUCTION_NO_LOTO, 0.0);
        }

        if (isLoto)
        {
            return (MimicTurbineVisualState.LOTO, 0.0);
        }

        if (!t.PlcHeartbeatOk || (faultedTurbineIds is not null && faultedTurbineIds.Contains(t.TurbineId)))
        {
            return (MimicTurbineVisualState.COMMS_TIMEOUT, 0.0);
        }

        if (t.OperationalState == TurbineOperationalState.FAULT_TRIP
            || t.EmergencyStopLockout
            || t.StormBroadsideDamageActive
            || t.BladeDelaminationDetected
            || t.PitchLockoutActive)
        {
            double faultCoastSpeed = (t.EmergencyStopLockout && t.Telemetry is not null && t.Telemetry.RotorRpm > 0.05)
                ? ComputeRpmSpeedMultiplier(t, t.Telemetry.RotorRpm)
                : 0.0;
            return (MimicTurbineVisualState.FAULT_TRIP, faultCoastSpeed);
        }

        // Active physical spin-down or spin-up transitions: keep rotor visually rotating proportional to live RPM
        // instead of snapping straight to grey PARKED_OFFLINE on Tick 1!
        bool isRotationalTransition = t.TransitionPhase is TurbineTransitionPhase.SPINNING_DOWN_PITCH
            or TurbineTransitionPhase.SPINNING_DOWN_BREAKER
            or TurbineTransitionPhase.SPINNING_DOWN_BRAKE
            or TurbineTransitionPhase.STARTING_BRAKE_RELEASE
            or TurbineTransitionPhase.STARTING_GRID_SYNC;
        if (isRotationalTransition)
        {
            double liveRpm = t.SafeTelemetry.RotorRpm;
            double transSpeed = liveRpm > 0.05 ? ComputeRpmSpeedMultiplier(t, liveRpm) : 0.0;
            return (MimicTurbineVisualState.CONSTRAINED_COMMAND, transSpeed);
        }

        // High-wind cut-out, curtailment, or wind-lull aerodynamic coast-down when live telemetry reports residual RPM.
        if (!t.ParkedByOperator && t.Telemetry is not null && t.Telemetry.RotorRpm > 0.05)
        {
            if (t.OperationalState == TurbineOperationalState.HIGH_WIND_WARN || t.ThermalDerateActive)
            {
                return (MimicTurbineVisualState.DERATED_CURTAILED, ComputeRpmSpeedMultiplier(t, t.Telemetry.RotorRpm));
            }
            if (t.OperationalState is TurbineOperationalState.CURTAILMENT or TurbineOperationalState.DERATED)
            {
                return (MimicTurbineVisualState.CONSTRAINED_COMMAND, ComputeRpmSpeedMultiplier(t, t.Telemetry.RotorRpm));
            }
            if (t.OperationalState == TurbineOperationalState.STANDBY)
            {
                return (MimicTurbineVisualState.PARKED_OFFLINE, ComputeRpmSpeedMultiplier(t, t.Telemetry.RotorRpm));
            }
        }

        if (feederBlocked
            || !t.BreakerClosed
            || t.ParkedByOperator
            || t.OperationalState is TurbineOperationalState.STANDBY or TurbineOperationalState.PITCH_TO_FEATHER)
        {
            return (MimicTurbineVisualState.PARKED_OFFLINE, 0.0);
        }

        if (t.OperationalState == TurbineOperationalState.YAW_CABLE_UNTWIST)
        {
            return (MimicTurbineVisualState.CONSTRAINED_COMMAND, 0.0);
        }

        bool isThermalOrHighWindAlert = t.OperationalState == TurbineOperationalState.HIGH_WIND_WARN
            || t.ThermalDerateActive
            || t.AmbientThermalDeratePct >= 1.0;

        if (t.ActivePowerMw <= FlowActiveThresholdMw)
        {
            return (isThermalOrHighWindAlert ? MimicTurbineVisualState.DERATED_CURTAILED : MimicTurbineVisualState.PARKED_OFFLINE, 0.0);
        }

        double loadFrac = Math.Clamp(t.ActivePowerMw / Math.Max(0.5, t.RatedPowerMw), 0.25, 1.25);
        if (isThermalOrHighWindAlert)
        {
            return (MimicTurbineVisualState.DERATED_CURTAILED, Math.Clamp(0.45 * loadFrac, 0.28, 0.65));
        }

        if (t.OperationalState is TurbineOperationalState.CURTAILMENT or TurbineOperationalState.DERATED)
        {
            return (MimicTurbineVisualState.CONSTRAINED_COMMAND, Math.Clamp(0.65 + (0.35 * loadFrac), 0.35, 1.10));
        }

        double nominalSpeed = t.OperationalState == TurbineOperationalState.POWER_MAX ? 1.20 : 1.00;
        return (MimicTurbineVisualState.NOMINAL, Math.Clamp(nominalSpeed * (0.65 + (0.45 * loadFrac)), 0.35, 1.30));
    }

    private static double ComputeRpmSpeedMultiplier(TurbineUnitState t, double rotorRpm)
    {
        if (rotorRpm <= 0.05) return 0.0;
        double ratedRpm = t.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS ? 11.2 : 15.3;
        return Math.Round(Math.Clamp((rotorRpm / ratedRpm) * 1.05, 0.08, 1.25), 3);
    }

    private static MimicBessModel BuildBessModel(
        ScadaSnapshot snapshot,
        PlantBessGridState plant,
        ElectricalAssetState? bessAsset,
        BessConstructionProjectRecord? activeBessBuild,
        IReadOnlyList<WorkOrderRecord> openWorkOrders,
        HashSet<string>? faultedModules,
        bool subBuilt,
        bool subBreakerClosed,
        bool subLoto,
        bool utilityBlackout,
        bool plantEmergency,
        double totalFeederGenMw)
    {
        var racks = plant.SafeSubstationTelemetry.SafeRacks;
        bool hasBuiltCapacity = (plant.BessCapacityMwh > 0.01 && plant.BessRatedPowerMw > 0.01) || racks.Count > 0;
        bool isBuilt = hasBuiltCapacity || activeBessBuild is not null;

        bool bessLoto = bessAsset?.LotoLocked == true;
        bool bessAssetFault = bessAsset is not null && (bessAsset.Faulted || bessAsset.FireActive || bessAsset.EmergencyLockout);
        bool bessBreakerClosed = !bessLoto && !bessAssetFault && (bessAsset?.BreakerClosed ?? true);
        bool bessCommsLoss = faultedModules is not null
            && (faultedModules.Contains(PlantControllerIds.BesPlcBms)
                || faultedModules.Contains(PlantControllerIds.BesPlcPcs)
                || faultedModules.Contains(PlantControllerIds.BesRtuSafe));
        bool bessFaultedOrLocked = plant.BessPcsMode == BessPcsMode.FAULT_ISOLATED
            || plant.BessThermalLockoutActive
            || plant.BessOffGasDetected
            || bessAssetFault
            || bessCommsLoss
            || plantEmergency;

        // Exact 3-Path Flow Decomposition (strictly zero when IDLE, LOTO, or FAULT_ISOLATED!)
        double voltageV = plant.SystemAvgVoltageV > 100.0
            ? plant.SystemAvgVoltageV
            : Math.Max(100.0, plant.SafeSubstationTelemetry.BessBankDcVoltageV);
        double totalChargeMw = (Math.Max(0.0, plant.SystemChargeCurrentA) * voltageV) / 1_000_000.0;
        double totalDischargeMw = (Math.Max(0.0, plant.SystemDischargeCurrentA) * voltageV) / 1_000_000.0;

        // Fallback if snapshot came from a synthetic test fixture where only BankDcCurrentA was populated.
        if (totalChargeMw <= 0.001 && totalDischargeMw <= 0.001)
        {
            double bankMw = (plant.SafeSubstationTelemetry.BessBankDcCurrentA * plant.SafeSubstationTelemetry.BessBankDcVoltageV) / 1_000_000.0;
            if (bankMw < -FlowActiveThresholdMw) totalChargeMw = Math.Abs(bankMw);
            else if (bankMw > FlowActiveThresholdMw) totalDischargeMw = bankMw;
        }

        double windToBessMw = 0.0;
        double gridToBessMw = 0.0;
        double bessToSubMw = 0.0;
        double dieselToBessMw = 0.0;
        double bessToAuxMw = 0.0;

        var besAuxAsset = (plant.ElectricalAssets ?? Array.Empty<ElectricalAssetState>())
            .FirstOrDefault(static a => string.Equals(a.AssetId, "BES-AUX", StringComparison.OrdinalIgnoreCase));
        bool besAuxTieClosed = besAuxAsset is null || (besAuxAsset.BreakerClosed && !besAuxAsset.LotoLocked && !besAuxAsset.Faulted && !besAuxAsset.FireActive);
        bool canMovePower = hasBuiltCapacity && !bessLoto && !bessFaultedOrLocked && bessBreakerClosed;
        if (canMovePower)
        {
            if (besAuxTieClosed && (plant.AuxBusSource == AuxBusSource.BESS_ISLANDED_PCS || plant.BessPcsMode == BessPcsMode.ISLANDED_BLACK_START))
            {
                double minSoc = plant.AuxBusSource == AuxBusSource.BESS_ISLANDED_PCS ? 8.0 : 10.0;
                if (plant.BessSocPct > minSoc)
                {
                    double activeAuxKw = plant.StationAuxLoadKw > 0.01 ? plant.StationAuxLoadKw : DispatchPricingPolicy.StationAuxBaseLoadKw;
                    bessToAuxMw = plant.AuxBusSource == AuxBusSource.BESS_ISLANDED_PCS
                        ? Math.Round(activeAuxKw / 1000.0, 3)
                        : (DispatchPricingPolicy.BessBlackStartStandbyKw / 1000.0);
                }
            }
            else if (plant.BessPcsMode != BessPcsMode.IDLE)
            {
                if (totalChargeMw > FlowActiveThresholdMw)
                {
                    gridToBessMw = (!utilityBlackout && !subLoto && subBuilt)
                        ? Math.Min(totalChargeMw, Math.Max(0.0, plant.PoiImportMw))
                        : 0.0;
                    double nonGridCharge = Math.Max(0.0, totalChargeMw - gridToBessMw);

                    if (plant.AuxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR && (utilityBlackout || subLoto || !subBuilt || !subBreakerClosed))
                    {
                        dieselToBessMw = nonGridCharge;
                    }
                    else
                    {
                        windToBessMw = nonGridCharge;
                    }
                }
                else if (totalDischargeMw > FlowActiveThresholdMw && !utilityBlackout && !subLoto && subBuilt)
                {
                    bessToSubMw = totalDischargeMw;
                }
            }
        }

        windToBessMw = Math.Round(windToBessMw, 2);
        gridToBessMw = Math.Round(gridToBessMw, 2);
        bessToSubMw = Math.Round(bessToSubMw, 2);
        dieselToBessMw = Math.Round(dieselToBessMw, 2);
        bessToAuxMw = Math.Round(bessToAuxMw, 2);

        // Construction overlay (LOTO Required vs Non-LOTO Greenfield)
        var bessConstruction = MimicConstructionOverlay.NONE;
        if (activeBessBuild is not null)
        {
            bool greenfieldBess = !hasBuiltCapacity && bessAsset is null;
            bool woReqLoto = !greenfieldBess && (bessLoto || openWorkOrders.Any(w =>
                string.Equals(w.ExpansionProjectId, activeBessBuild.ProjectId, StringComparison.OrdinalIgnoreCase)
                && w.RequiresLoto));
            bessConstruction = woReqLoto ? MimicConstructionOverlay.LOTO_REQUIRED : MimicConstructionOverlay.NO_LOTO;
        }

        // Visual Mode & Border Grammar
        MimicBessVisualMode visualMode;
        if (!hasBuiltCapacity && activeBessBuild is null)
        {
            visualMode = MimicBessVisualMode.UNBUILT;
        }
        else if (bessLoto)
        {
            visualMode = MimicBessVisualMode.LOTO;
        }
        else if (bessFaultedOrLocked)
        {
            visualMode = MimicBessVisualMode.BLACKOUT_FAULT;
        }
        else if (bessToAuxMw > 0.005)
        {
            visualMode = MimicBessVisualMode.ISLANDED;
        }
        else if (plant.BessPcsMode == BessPcsMode.AUTO_PLANT_BALANCE)
        {
            visualMode = MimicBessVisualMode.AUTO;
        }
        else if (windToBessMw > FlowActiveThresholdMw || gridToBessMw > FlowActiveThresholdMw || dieselToBessMw > FlowActiveThresholdMw
                 || plant.BessPcsMode is BessPcsMode.CHARGE_ARBITRAGE or BessPcsMode.CHARGE_CURTAILMENT)
        {
            visualMode = MimicBessVisualMode.CHARGE;
        }
        else if (bessToSubMw > FlowActiveThresholdMw
                 || plant.BessPcsMode is BessPcsMode.DISCHARGE_FIRM or BessPcsMode.DISCHARGE_ARBITRAGE)
        {
            visualMode = MimicBessVisualMode.DISCHARGE;
        }
        else
        {
            visualMode = MimicBessVisualMode.IDLE;
        }

        string modeBadge = bessConstruction != MimicConstructionOverlay.NONE
            ? "CONSTRUCT"
            : visualMode switch
            {
                MimicBessVisualMode.UNBUILT => "UNBUILT",
                MimicBessVisualMode.LOTO => "LOTO",
                MimicBessVisualMode.CHARGE => "CHARGING",
                MimicBessVisualMode.DISCHARGE => "DISCHARGING",
                MimicBessVisualMode.AUTO => "AUTO",
                MimicBessVisualMode.ISLANDED => "ISLANDED",
                MimicBessVisualMode.BLACKOUT_FAULT => bessCommsLoss ? "COMMS LOSS" : (plant.BessOffGasDetected ? "OFF-GAS" : (plant.BessThermalLockoutActive ? "THERMAL" : "ISOLATED")),
                _ => "IDLE"
            };

        string modeDetail = BuildBessDetailText(
            plant,
            activeBessBuild,
            bessConstruction,
            visualMode,
            bessCommsLoss,
            bessBreakerClosed,
            windToBessMw,
            gridToBessMw,
            bessToSubMw,
            dieselToBessMw,
            bessToAuxMw);

        // Top Substation <-> BESS Breaker Indicator
        bool topFlowActive = gridToBessMw > FlowActiveThresholdMw || bessToSubMw > FlowActiveThresholdMw;
        MimicSwitchKind topSwitch = !hasBuiltCapacity
            ? MimicSwitchKind.UNBUILT
            : bessCommsLoss
                ? MimicSwitchKind.COMMS_LOSS
                : bessLoto
                    ? MimicSwitchKind.LOTO
                    : bessFaultedOrLocked
                        ? MimicSwitchKind.FAULT
                        : (!bessBreakerClosed || utilityBlackout || subLoto)
                            ? MimicSwitchKind.OPEN
                            : topFlowActive
                                ? MimicSwitchKind.FLOW
                                : MimicSwitchKind.IDLE_CLOSED;

        bool auxTieFlowActive = bessToAuxMw > 0.005 || dieselToBessMw > FlowActiveThresholdMw;
        MimicSwitchKind auxSwitch = (!hasBuiltCapacity || besAuxAsset is null)
            ? MimicSwitchKind.UNBUILT
            : bessCommsLoss
                ? MimicSwitchKind.COMMS_LOSS
                : besAuxAsset.LotoLocked
                    ? MimicSwitchKind.LOTO
                    : AuxSwitchyardFlowEvaluator.IsAssetFaulted(besAuxAsset)
                        ? MimicSwitchKind.FAULT
                        : !besAuxAsset.BreakerClosed
                            ? MimicSwitchKind.OPEN
                            : auxTieFlowActive
                                ? MimicSwitchKind.FLOW
                                : MimicSwitchKind.IDLE_CLOSED;

        // Per-Rack Cell Models (Healthy / Warning / Failed EOL / Comms Timeout / In-Construction)
        var rackModels = new List<MimicBessRackModel>(racks.Count + (activeBessBuild is not null ? 1 : 0));
        foreach (var r in racks)
        {
            var rTempSev = ScadaSensorStatusBuilder.EvaluateSingleSensorSeverity(snapshot, BessRackSensorIds.For(r.RackId).Temp, out bool rTempComms);
            var rHlthSev = ScadaSensorStatusBuilder.EvaluateSingleSensorSeverity(snapshot, BessRackSensorIds.For(r.RackId).CellHlth, out bool rHlthComms);
            MimicBessRackVisualState rState;
            if ((faultedModules is not null && faultedModules.Contains(PlantControllerIds.BessRackCellIo(r.RackId))) || rTempComms || rHlthComms)
            {
                rState = MimicBessRackVisualState.COMMS_TIMEOUT;
            }
            else if (r.IsEolIsolated || r.CellHealthEolRaised || rHlthSev == SensorThresholdSeverity.CRITICAL)
            {
                rState = MimicBessRackVisualState.FAILED_EOL;
            }
            else if (r.CellHealthWarnRaised
                     || rHlthSev == SensorThresholdSeverity.WARNING
                     || rTempSev is SensorThresholdSeverity.WARNING or SensorThresholdSeverity.CRITICAL)
            {
                rState = MimicBessRackVisualState.WARNING;
            }
            else
            {
                rState = MimicBessRackVisualState.HEALTHY;
            }

            rackModels.Add(new MimicBessRackModel(r.RackId, rState));
        }

        if (activeBessBuild is not null && !rackModels.Any(r => string.Equals(r.RackId, activeBessBuild.TargetRackId, StringComparison.OrdinalIgnoreCase)))
        {
            rackModels.Add(new MimicBessRackModel(
                activeBessBuild.TargetRackId,
                bessConstruction == MimicConstructionOverlay.LOTO_REQUIRED
                    ? MimicBessRackVisualState.CONSTRUCTION_LOTO
                    : MimicBessRackVisualState.CONSTRUCTION_NO_LOTO));
        }

        return new MimicBessModel(
            IsBuilt: isBuilt,
            VisualMode: visualMode,
            ConstructionOverlay: bessConstruction,
            ModeBadgeText: modeBadge,
            ModeDetailText: modeDetail,
            SocPct: plant.BessSocPct,
            SohPct: plant.BessSohPct,
            RatedPowerMw: plant.BessRatedPowerMw,
            CapacityMwh: plant.BessCapacityMwh,
            LotoLocked: bessLoto,
            CommsLoss: bessCommsLoss,
            TopSwitchKind: topSwitch,
            WindToBessMw: windToBessMw,
            GridToBessMw: gridToBessMw,
            BessToSubMw: bessToSubMw,
            DieselToBessMw: dieselToBessMw,
            BessToAuxMw: bessToAuxMw,
            Racks: rackModels,
            AuxSwitchKind: auxSwitch);
    }

    private static string BuildBessDetailText(
        PlantBessGridState plant,
        BessConstructionProjectRecord? activeBuild,
        MimicConstructionOverlay construction,
        MimicBessVisualMode mode,
        bool commsLoss,
        bool bessBreakerClosed,
        double windChg,
        double gridChg,
        double disMw,
        double dieselChg,
        double auxMw)
    {
        if (activeBuild is not null)
        {
            return construction == MimicConstructionOverlay.LOTO_REQUIRED
                ? $"WO: {activeBuild.TargetRackId} BUILD (LOTO)"
                : $"WO: {activeBuild.TargetRackId} BUILD (NO LOTO)";
        }

        return mode switch
        {
            MimicBessVisualMode.UNBUILT => "UNBUILT",
            MimicBessVisualMode.LOTO => "ELECTRICAL LOTO LOCKED",
            MimicBessVisualMode.BLACKOUT_FAULT => commsLoss
                ? "BMS / PCS COMMS TIMEOUT"
                : plant.BessOffGasDetected
                    ? "OFF-GAS SAFETY ISOLATION"
                    : plant.BessThermalLockoutActive
                        ? "THERMAL LOCKOUT ACTIVE"
                        : "FAULT / E-STOP ISOLATED",
            MimicBessVisualMode.ISLANDED => plant.AuxBusSource == AuxBusSource.BESS_ISLANDED_PCS
                ? $"ISLANDED BLACK-START ({auxMw:F2} MW)"
                : $"BLACK-START STBY ({auxMw:F2} MW)",
            MimicBessVisualMode.AUTO => windChg > FlowActiveThresholdMw
                ? $"AUTO BALANCE (WIND CHG {windChg:F1} MW)"
                : disMw > FlowActiveThresholdMw
                    ? $"AUTO BALANCE (DIS {disMw:F1} MW)"
                    : plant.AutoBalanceSubState == BessAutoBalanceSubState.INHIBITED
                        ? "AUTO BALANCE (INHIBITED)"
                        : "AUTO BALANCE (HOLD 0.0 MW)",
            MimicBessVisualMode.CHARGE => dieselChg > FlowActiveThresholdMw
                ? $"CHARGING FROM DIESEL ({dieselChg:F2} MW)"
                : gridChg > FlowActiveThresholdMw
                    ? $"CHARGE ARBITRAGE (IMP {gridChg:F1} MW)"
                    : windChg > FlowActiveThresholdMw
                        ? $"CHARGING FROM WIND ({windChg:F1} MW)"
                        : "CHARGE READY (0.0 MW)",
            MimicBessVisualMode.DISCHARGE => disMw > FlowActiveThresholdMw
                ? $"DISCHARGING ({disMw:F1} MW)"
                : "DISCHARGE READY (0.0 MW)",
            _ => !bessBreakerClosed ? "BREAKER OPEN  •  ISOLATED (0.0 MW)" : "IDLE  •  STANDBY (0.0 MW)"
        };
    }

    private static MimicSubstationModel BuildSubstationModel(
        PlantBessGridState plant,
        PlantBessSubstationTelemetry subTel,
        bool subBuilt,
        bool subLoto,
        bool subBreakerClosed,
        bool subAssetFault,
        bool subBuchholzTrip,
        bool subCommsLoss,
        bool subThermalWarn,
        bool utilityBlackout,
        bool plantEmergencyActive,
        bool plantEmergencyPreIsolation,
        bool legacyEmergencyTrip,
        SubstationUpgradeProjectRecord? activeUpgrade,
        double gridToBessMw)
    {
        var construction = MimicConstructionOverlay.NONE;
        string? bannerOverride = null;
        if (activeUpgrade is not null)
        {
            bool reqLoto = activeUpgrade.RequiresFullSubstationLoto || subLoto;
            construction = reqLoto ? MimicConstructionOverlay.LOTO_REQUIRED : MimicConstructionOverlay.NO_LOTO;
            bannerOverride = reqLoto
                ? $"WO: SUB UPGRADE → TIER {activeUpgrade.TargetTier} (LOTO)"
                : $"WO: BUILDING SUB TIER {activeUpgrade.TargetTier} (NO LOTO)";
        }
        else if (plantEmergencyPreIsolation && subBreakerClosed)
        {
            bannerOverride = "EMERGENCY SHUTDOWN (ISOLATING)";
        }
        else if (plantEmergencyActive || legacyEmergencyTrip)
        {
            bannerOverride = "EMERGENCY PLANT TRIP";
        }
        else if (subBuchholzTrip)
        {
            bannerOverride = "MAIN XFMR BUCHHOLZ TRIP";
        }
        else if (subCommsLoss)
        {
            bannerOverride = "RTU / IED COMMS TIMEOUT";
        }
        else if (subThermalWarn)
        {
            bannerOverride = subTel.MainXfmrThermalDerateActive
                ? "XFMR THERMAL DERATE ACTIVE"
                : "XFMR TOP-OIL TEMP HIGH";
        }

        bool hardFaultOrBlackout = utilityBlackout || legacyEmergencyTrip || subAssetFault || subBuchholzTrip;
        bool trippedOrBlackout = hardFaultOrBlackout || (plantEmergencyActive && !subBreakerClosed);
        bool poiFlowActive = subBuilt && subBreakerClosed && !subLoto && !trippedOrBlackout
            && (plant.PoiExportMw > FlowActiveThresholdMw || gridToBessMw > FlowActiveThresholdMw);

        MimicSwitchKind poiSwitch = !subBuilt
            ? MimicSwitchKind.UNBUILT
            : subCommsLoss
                ? MimicSwitchKind.COMMS_LOSS
                : subLoto
                    ? MimicSwitchKind.LOTO
                    : hardFaultOrBlackout
                        ? MimicSwitchKind.FAULT
                        : !subBreakerClosed
                            ? MimicSwitchKind.OPEN
                            : poiFlowActive
                                ? MimicSwitchKind.FLOW
                                : MimicSwitchKind.IDLE_CLOSED;

        string footer = subLoto
            ? "ISOLATED  •  LOTO"
            : trippedOrBlackout
                ? "BUS DE-ENERGIZED"
                : subCommsLoss
                    ? "TELEMETRY TIMEOUT"
                    : "ENERGIZED  •  60.00 Hz";

        return new MimicSubstationModel(
            Tier: plant.SubstationTier,
            IsBuilt: subBuilt || activeUpgrade is not null,
            LotoLocked: subLoto,
            CommsLoss: subCommsLoss,
            IsTrippedOrBlackout: trippedOrBlackout,
            IsThermalWarning: subThermalWarn,
            TopOilTempC: subTel.MainXfmrTopOilTempC,
            EffectivePoiCapMw: Math.Round(plant.EffectivePoiCapMw, 0),
            ConstructionOverlay: construction,
            BannerOverrideText: bannerOverride,
            StatusFooterText: footer,
            PoiSwitchKind: poiSwitch,
            PoiBreakerClosed: subBreakerClosed);
    }

    private static MimicAuxBusModel BuildAuxBusModel(
        PlantBessGridState plant,
        PlantBessSubstationTelemetry subTel,
        HashSet<string>? faultedModules,
        double totalFeederGenMw,
        double bessToAuxMw,
        double dieselToBessMw,
        IReadOnlyList<PlantUpgradeProjectRecord> activePlantUpgrades)
    {
        var src = plant.AuxBusSource;
        var elecAssets = plant.ElectricalAssets ?? Array.Empty<ElectricalAssetState>();
        var atsAsset = elecAssets.FirstOrDefault(static a => string.Equals(a.AssetId, "ATS-001", StringComparison.OrdinalIgnoreCase));
        var genAsset = elecAssets.FirstOrDefault(static a => string.Equals(a.AssetId, "GEN-001", StringComparison.OrdinalIgnoreCase));
        var upsAsset = elecAssets.FirstOrDefault(static a => string.Equals(a.AssetId, "UPS-001", StringComparison.OrdinalIgnoreCase));

        var flow = AuxSwitchyardFlowEvaluator.Evaluate(plant, totalFeederGenMw, faultedModules, bessToAuxMw);

        bool atsBuilt = flow.AtsBuilt;
        bool upsBuilt = flow.UpsBuilt;
        bool dieselBuilt = flow.GenBuilt;

        static PlantUpgradeProjectRecord? FindAuxBuild(
            IReadOnlyList<PlantUpgradeProjectRecord> upgrades,
            string buildUpgradeId,
            string assetId) =>
            upgrades.FirstOrDefault(p =>
                string.Equals(p.UpgradeId, buildUpgradeId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(p.TargetScope, assetId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(p.ProjectId, assetId, StringComparison.OrdinalIgnoreCase));

        static MimicConstructionOverlay ResolveAuxOverlay(PlantUpgradeProjectRecord? proj) =>
            proj is null
                ? MimicConstructionOverlay.NONE
                : (proj.LotoGateKind != UpgradeLotoGateKind.NONE
                    ? MimicConstructionOverlay.LOTO_REQUIRED
                    : MimicConstructionOverlay.NO_LOTO);

        var upsProj = FindAuxBuild(activePlantUpgrades, "BUILD_UPS_001", "UPS-001");
        var atsProj = FindAuxBuild(activePlantUpgrades, "BUILD_ATS_001", "ATS-001");
        var dslProj = FindAuxBuild(activePlantUpgrades, "BUILD_GEN_001", "GEN-001");
        var upsOverlay = ResolveAuxOverlay(upsProj);
        var atsOverlay = ResolveAuxOverlay(atsProj);
        var dslOverlay = ResolveAuxOverlay(dslProj);
        bool upsBreakerClosed = upsBuilt && (upsAsset?.BreakerClosed ?? true);
        bool upsLotoLocked = upsBuilt && (upsAsset?.LotoLocked == true);
        bool upsFaulted = upsAsset is not null && AuxSwitchyardFlowEvaluator.IsAssetFaulted(upsAsset);

        bool dieselBreakerClosed = dieselBuilt && (genAsset?.BreakerClosed ?? true);
        bool dieselLotoLocked = dieselBuilt && (genAsset?.LotoLocked ?? false);
        bool dieselFaulted = genAsset is not null && AuxSwitchyardFlowEvaluator.IsAssetFaulted(genAsset);
        bool dieselStartFailed = dieselBuilt && plant.DieselFailedToStartLocked;
        bool dieselTestOrSpool = dieselBuilt && (plant.DieselTestRunTicksRemaining > 0 || plant.DieselSpoolUpTicksRemaining > 0);
        bool dieselRunning = dieselBuilt
            && (flow.GenOutputLive || dieselTestOrSpool)
            && dieselBreakerClosed && !dieselLotoLocked && !dieselFaulted;

        bool gridFeedLive = flow.GridToAtsFlow;
        bool gridToAtsStandby = flow.GridToAtsStandbyFlow;
        bool dieselFeedLive = flow.DieselToAtsFlow;
        bool dieselToAtsStandby = flow.DieselToAtsStandbyFlow;
        bool bessFeedLive = flow.BessToAtsFlow;
        bool bessToAtsStandby = flow.BessToAtsStandbyFlow;
        bool upsFeedLive = flow.UpsToAtsFlow;
        bool upsToAtsStandby = flow.UpsToAtsStandbyFlow;

        MimicAtsInputFeed activeInputFeed = gridFeedLive
            ? MimicAtsInputFeed.GRID_STATION_SERVICE
            : dieselFeedLive
                ? MimicAtsInputFeed.BACKUP_DIESEL_GENERATOR
                : bessFeedLive
                    ? MimicAtsInputFeed.BESS_ISLANDED_PCS
                    : upsFeedLive
                        ? MimicAtsInputFeed.UPS_BATTERY
                        : MimicAtsInputFeed.NONE;

        var atsPower = new MimicAtsPowerState(
            IsReceivingPower: activeInputFeed != MimicAtsInputFeed.NONE,
            ActiveInputFeed: activeInputFeed,
            GridFeedLive: gridFeedLive,
            DieselFeedLive: dieselFeedLive,
            BessFeedLive: bessFeedLive,
            UpsFeedLive: upsFeedLive);

        bool deadBus = atsBuilt && (src == AuxBusSource.DE_ENERGIZED || !atsPower.IsReceivingPower);
        bool gridAuxActive = atsPower.GridFeedLive;
        bool dslToAts = atsPower.DieselFeedLive;
        bool upsToAts = atsPower.UpsFeedLive;
        bool atsToUps = flow.AtsToUpsFlow && atsPower.CanFeedUps;

        string atsLabel = (!atsBuilt && atsProj is not null)
            ? "BUILD"
            : !atsBuilt
                ? "UNBUILT"
                : flow.AtsCommsLoss
                    ? "COMMS"
                    : atsPower.ActiveInputFeed switch
                    {
                        MimicAtsInputFeed.GRID_STATION_SERVICE => "GRID",
                        MimicAtsInputFeed.BACKUP_DIESEL_GENERATOR => "DIESEL",
                        MimicAtsInputFeed.BESS_ISLANDED_PCS => "BESS",
                        MimicAtsInputFeed.UPS_BATTERY => "UPS",
                        _ => "DEAD"
                    };

        string atsSub = (!atsBuilt && atsProj is not null)
            ? (string.IsNullOrWhiteSpace(atsProj.GateBlockedReason) ? "BUILDING" : "LOTO HOLD")
            : !atsBuilt
                ? "BUILD ATS"
                : flow.AtsCommsLoss
                    ? "NO TELEM"
                    : deadBus
                        ? "NO POWER"
                        : (atsPower.DieselFeedLive && dieselToBessMw > FlowActiveThresholdMw)
                            ? "AUX+BESS"
                            : atsPower.GridFeedLive
                                ? "NORMAL"
                                : "BACKUP";

        double liveDieselMw = subTel.DieselActivePowerKw > AuxSwitchyardFlowEvaluator.FlowActiveThresholdMw
            ? subTel.DieselActivePowerKw / 1000.0
            : ((plant.StationAuxLoadKw > AuxSwitchyardFlowEvaluator.FlowActiveThresholdMw ? plant.StationAuxLoadKw : DispatchPricingPolicy.StationAuxBaseLoadKw) / 1000.0) + Math.Max(0.0, dieselToBessMw);
        string dieselVal = (!dieselBuilt && dslProj is not null)
            ? "BUILD"
            : !dieselBuilt
                ? "UNBUILT"
                : flow.GenCommsLoss
                    ? "---"
                    : dieselLotoLocked
                        ? "LOTO"
                        : (!dieselBreakerClosed
                            ? "OPEN"
                            : (dieselStartFailed ? "FAIL" : $"{plant.DieselFuelReservePct:F0}%"));
        string dieselSub = (!dieselBuilt && dslProj is not null)
            ? (string.IsNullOrWhiteSpace(dslProj.GateBlockedReason) ? "BUILDING" : "LOTO HOLD")
            : !dieselBuilt
                ? "BUILD GEN"
                : flow.GenCommsLoss
                    ? "COMMS LOSS"
                    : dieselLotoLocked
                        ? "LOCKED OUT"
                        : (!dieselBreakerClosed
                            ? "ISOLATED"
                            : (dieselStartFailed
                                ? "LOCKED"
                                : plant.DieselSpoolUpTicksRemaining > 0
                                    ? "SPOOLING"
                                    : plant.DieselTestRunTicksRemaining > 0
                                        ? "TEST RUN"
                                        : atsPower.DieselFeedLive
                                            ? $"{liveDieselMw:F2} MW"
                                            : (dieselToAtsStandby ? "480 V STBY" : "STANDBY")));

        string upsSub = (!upsBuilt && upsProj is not null)
            ? (string.IsNullOrWhiteSpace(upsProj.GateBlockedReason) ? "BUILDING" : "LOTO HOLD")
            : !upsBuilt
                ? "UNBUILT"
                : flow.UpsCommsLoss
                    ? "COMMS LOSS"
                    : upsLotoLocked
                        ? "LOTO"
                        : (!upsBreakerClosed
                            ? "OPEN"
                            : (upsToAts
                                ? "BRIDGING"
                                : (upsToAtsStandby
                                    ? "125 V STBY"
                                    : (deadBus
                                        ? (plant.UpsChargePct <= AuxSwitchyardFlowEvaluator.UpsMinLiveChargePct ? "DEPLETED" : "NO FEED")
                                        : "FLOAT"))));

        MimicSwitchKind atsSwitch = !atsBuilt
            ? MimicSwitchKind.UNBUILT
            : flow.AtsCommsLoss
                ? MimicSwitchKind.COMMS_LOSS
                : atsAsset?.LotoLocked == true
                    ? MimicSwitchKind.LOTO
                    : (atsAsset is not null && AuxSwitchyardFlowEvaluator.IsAssetFaulted(atsAsset))
                        ? MimicSwitchKind.FAULT
                        : (!(atsAsset?.BreakerClosed ?? true) || plant.AtsTransferMode == AtsTransferMode.MANUAL_OFF)
                            ? MimicSwitchKind.OPEN
                            : (gridFeedLive || gridToAtsStandby)
                                ? MimicSwitchKind.FLOW
                                : MimicSwitchKind.IDLE_CLOSED;

        MimicSwitchKind upsSwitch = !upsBuilt
            ? MimicSwitchKind.UNBUILT
            : flow.UpsCommsLoss
                ? MimicSwitchKind.COMMS_LOSS
                : upsLotoLocked
                    ? MimicSwitchKind.LOTO
                    : upsFaulted
                        ? MimicSwitchKind.FAULT
                        : !upsBreakerClosed
                            ? MimicSwitchKind.OPEN
                            : (upsToAts || upsToAtsStandby || atsToUps)
                                ? MimicSwitchKind.FLOW
                                : MimicSwitchKind.IDLE_CLOSED;

        MimicSwitchKind dieselSwitch = !dieselBuilt
            ? MimicSwitchKind.UNBUILT
            : flow.GenCommsLoss
                ? MimicSwitchKind.COMMS_LOSS
                : dieselLotoLocked
                    ? MimicSwitchKind.LOTO
                    : (dieselFaulted || dieselStartFailed)
                        ? MimicSwitchKind.FAULT
                        : !dieselBreakerClosed
                            ? MimicSwitchKind.OPEN
                            : (dslToAts || dieselToAtsStandby)
                                ? MimicSwitchKind.FLOW
                                : MimicSwitchKind.IDLE_CLOSED;

        return new MimicAuxBusModel(
            Source: src,
            AtsPower: atsPower,
            IsDeadBus: deadBus,
            GridAuxFeedActive: gridAuxActive,
            DieselRunning: dieselRunning,
            DieselStartFailed: dieselStartFailed,
            DieselTestOrSpooling: dieselTestOrSpool,
            DieselFuelPct: plant.DieselFuelReservePct,
            UpsChargePct: plant.UpsChargePct,
            DieselToAtsFlowActive: dslToAts,
            AtsToUpsFlowActive: atsToUps,
            UpsToAtsFlowActive: upsToAts,
            AtsLabel: atsLabel,
            AtsSubLabel: atsSub,
            DieselValueLabel: dieselVal,
            DieselSubLabel: dieselSub,
            UpsSubLabel: upsSub,
            DieselBreakerClosed: dieselBreakerClosed,
            DieselLotoLocked: dieselLotoLocked,
            AnyAuxAssetBuilt: atsBuilt || upsBuilt || dieselBuilt,
            GridToAtsStandbyFlow: gridToAtsStandby,
            DieselToAtsStandbyFlow: dieselToAtsStandby,
            UpsToAtsStandbyFlow: upsToAtsStandby,
            BessToAtsStandbyFlow: bessToAtsStandby,
            AtsSwitchKind: atsSwitch,
            UpsSwitchKind: upsSwitch,
            DieselSwitchKind: dieselSwitch,
            UpsBreakerClosed: upsBreakerClosed,
            UpsLotoLocked: upsLotoLocked,
            UpsBuilt: upsBuilt,
            AtsBuilt: atsBuilt,
            DieselBuilt: dieselBuilt,
            UpsConstructionOverlay: upsOverlay,
            AtsConstructionOverlay: atsOverlay,
            DieselConstructionOverlay: dslOverlay);
    }

    private static Dictionary<string, int> ResolvePlannedSlotsByFeeder(
        MapPreset? mapPreset,
        IReadOnlyList<TurbineUnitState> turbines,
        ConstructionProjectRecord? activeConstruction,
        bool isOffshore,
        out int maxFeederCount,
        out int maxPadCount)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        if (mapPreset is not null)
        {
            foreach (var p in mapPreset.TurbinePlacements)
            {
                string fid = p.FeederId.ToUpperInvariant();
                map[fid] = map.TryGetValue(fid, out int cur) ? cur + 1 : 1;
            }

            foreach (var pad in mapPreset.ExpansionPads)
            {
                string fid = pad.FeederId.ToUpperInvariant();
                map[fid] = map.TryGetValue(fid, out int cur) ? cur + 1 : 1;
            }

            maxFeederCount = Math.Max(1, Math.Max(mapPreset.MaxFeeders, map.Count));
            maxPadCount = Math.Max(mapPreset.MaxPads, turbines.Count);
            return map;
        }

        int fallbackSlotsPerFeeder = isOffshore ? 8 : 6;
        foreach (var g in turbines.GroupBy(static t => t.FeederId, StringComparer.OrdinalIgnoreCase))
        {
            map[g.Key.ToUpperInvariant()] = Math.Max(fallbackSlotsPerFeeder, g.Count());
        }

        if (activeConstruction is not null && !map.ContainsKey(activeConstruction.FeederId))
        {
            map[activeConstruction.FeederId.ToUpperInvariant()] = fallbackSlotsPerFeeder;
        }

        maxFeederCount = Math.Max(isOffshore ? 4 : 8, map.Count);
        maxPadCount = Math.Max(maxFeederCount * fallbackSlotsPerFeeder, turbines.Count);
        return map;
    }

    private static MimicConstructionOverlay ResolveFeederConstructionOverlay(
        string feederId,
        bool fdrLoto,
        IReadOnlyList<WorkOrderRecord> openWorkOrders)
    {
        var fdrWo = openWorkOrders.FirstOrDefault(w =>
            string.Equals(w.TargetEntityId, feederId, StringComparison.OrdinalIgnoreCase)
            && w.IsCapitalExpansion);
        if (fdrWo is null)
        {
            return MimicConstructionOverlay.NONE;
        }

        return (fdrLoto || fdrWo.RequiresLoto)
            ? MimicConstructionOverlay.LOTO_REQUIRED
            : MimicConstructionOverlay.NO_LOTO;
    }

    private static bool DoesConstructionRequireLoto(
        ConstructionProjectRecord project,
        IReadOnlyList<WorkOrderRecord> openWorkOrders,
        bool isTurbineLotoLocked)
    {
        if (isTurbineLotoLocked || project.ProjectKind == ConstructionProjectKind.REPOWER_EXISTING)
        {
            return true;
        }

        var activeWo = openWorkOrders.FirstOrDefault(w =>
            string.Equals(w.ExpansionProjectId, project.ProjectId, StringComparison.OrdinalIgnoreCase)
            && w.Status is WorkOrderStatus.IN_PROGRESS or WorkOrderStatus.LOTO_ISOLATION or WorkOrderStatus.WAITING_OFFLINE_WINDOW);
        if (activeWo is not null)
        {
            return activeWo.RequiresLoto;
        }

        return project.Stage == ConstructionStage.ELECTRICAL_TIE_IN && project.RequiresFullFarmOutage;
    }

    private static ElectricalAssetState? FindAsset(IReadOnlyList<ElectricalAssetState> assets, string assetId) =>
        assets.FirstOrDefault(a => string.Equals(a.AssetId, assetId, StringComparison.OrdinalIgnoreCase));
}
