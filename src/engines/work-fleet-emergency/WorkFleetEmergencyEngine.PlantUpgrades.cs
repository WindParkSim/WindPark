using System.Globalization;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.WorkFleetEmergency;

public sealed partial class WorkFleetEmergencyEngine
{
    public readonly record struct WorkforceUpgradeModifiers(
        double TravelTimeScale,
        double InspectionWorkScale,
        double ServiceWorkScale,
        double OverhaulWorkScale,
        double SensorWorkScale,
        double StaminaDrainScale,
        double RestRecoveryScale,
        double PartsDeliveryScale,
        double MaintenanceCostScale,
        double CraneMobScale,
        double CraneStandbyScale,
        double EmergencyEtaScale,
        double BurnoutBuildupScale = 1.0,
        double BurnoutRestRecoveryScale = 1.0,
        double OffshoreIsolationScale = 1.0,
        bool HasTrainingCenter = false,
        bool HasChiefEngineer = false,
        bool HasDiagToolkit = false,
        bool HasCalibrationBench = false,
        bool HasHydraulicTorque = false,
        bool HasPpeRestTrailer = false,
        double XpGainScale = 1.0,
        double RecruitmentLeadTimeScale = 1.0)
    {
        public static readonly WorkforceUpgradeModifiers Default = new(
            1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0,
            false, false, false, false, false, false, 1.0, 1.0);
    }

    public static WorkforceUpgradeModifiers ComputeWorkforceUpgradeModifiers(
        PlantBessGridState plant,
        WeatherSiteState weather)
    {
        double travel = 1.0;
        if (plant.HasPlantUpgrade("CREW_UTV_FLEET")) travel *= 0.75;
        bool lowVisOrNight = weather.MinuteOfDay < 360 || weather.MinuteOfDay >= 1320 || weather.PrecipitationMmph >= 2.0;
        if (lowVisOrNight && plant.HasPlantUpgrade("ACC_WATERWAY_WAYFINDING")) travel *= 0.65;

        double insp = plant.HasPlantUpgrade("CREW_DIAG_TOOLKIT") ? 0.80 : 1.0;
        double serv = plant.HasPlantUpgrade("CREW_HYDRAULIC_TORQUE") ? 0.82 : 1.0;
        double ovhl = (plant.HasPlantUpgrade("CREW_HYDRAULIC_TORQUE") ? 0.82 : 1.0)
            * (plant.HasPlantUpgrade("BAY_VEHICLE_LIFTS_CRANE") ? 0.80 : 1.0);
        double sens = plant.HasPlantUpgrade("BAY_CALIBRATION_BENCH") ? 0.75 : 1.0;

        double staminaDrain = 1.0;
        if (plant.HasPlantUpgrade("CREW_HYDRAULIC_TORQUE")) staminaDrain *= 0.85;
        bool extremeTemp = weather.AmbientTempC <= -5.0 || weather.AmbientTempC >= 35.0;
        if (extremeTemp && plant.HasPlantUpgrade("CREW_PPE_REST_TRAILER")) staminaDrain *= 0.75;
        if (weather.FreeStreamWindSpeedMps >= 14.0 && plant.HasPlantUpgrade("BAY_BREAKROOM_BUNKS")) staminaDrain *= 0.85;

        double restRecovery = 1.0;
        if (plant.HasPlantUpgrade("CREW_PPE_REST_TRAILER")) restRecovery *= 1.30;
        if (plant.HasPlantUpgrade("BAY_BREAKROOM_BUNKS")) restRecovery *= 1.40;

        double partsDelivery = plant.HasPlantUpgrade("CREW_SPARES_CRIB") ? 0.65 : 1.0;

        double maintCost = 1.0;
        if (plant.HasPlantUpgrade("CREW_SPARES_CRIB")) maintCost *= 0.88;
        if (plant.HasPlantUpgrade("HQ_CHIEF_ENGINEER")) maintCost *= 0.85;

        double craneMob = plant.HasPlantUpgrade("ACC_PAVED_CRANE_ROADS") ? 0.70 : 1.0;
        double craneStandby = plant.HasPlantUpgrade("HQ_CFO_OFFICE") ? 0.88 : 1.0;
        double emergEta = plant.HasPlantUpgrade("HQ_SECURITY_CENTER") ? 0.65 : 1.0;

        // BL-112: Workforce upgrades reduce chronic-overwork burnout buildup, boost rest recovery, and mitigate offshore isolation drift.
        var (burnoutBuildup, burnoutRestRecovery, offshoreIsolation) =
            CrewWorkloadModel.ComputeWorkforceBurnoutUpgradeScales(plant.SafeInstalledPlantUpgrades);

        bool hasTrainingCenter = plant.HasPlantUpgrade(CrewExperiencePolicy.TrainingCenterUpgradeId);
        bool hasChiefEngineer = plant.HasPlantUpgrade("HQ_CHIEF_ENGINEER");
        bool hasDiagToolkit = plant.HasPlantUpgrade("CREW_DIAG_TOOLKIT");
        bool hasCalibrationBench = plant.HasPlantUpgrade("BAY_CALIBRATION_BENCH");
        bool hasHydraulicTorque = plant.HasPlantUpgrade("CREW_HYDRAULIC_TORQUE");
        bool hasPpeRestTrailer = plant.HasPlantUpgrade("CREW_PPE_REST_TRAILER");

        return new WorkforceUpgradeModifiers(
            TravelTimeScale: travel,
            InspectionWorkScale: insp,
            ServiceWorkScale: serv,
            OverhaulWorkScale: ovhl,
            SensorWorkScale: sens,
            StaminaDrainScale: staminaDrain,
            RestRecoveryScale: restRecovery,
            PartsDeliveryScale: partsDelivery,
            MaintenanceCostScale: maintCost,
            CraneMobScale: craneMob,
            CraneStandbyScale: craneStandby,
            EmergencyEtaScale: emergEta,
            BurnoutBuildupScale: burnoutBuildup,
            BurnoutRestRecoveryScale: burnoutRestRecovery,
            OffshoreIsolationScale: offshoreIsolation,
            HasTrainingCenter: hasTrainingCenter,
            HasChiefEngineer: hasChiefEngineer,
            HasDiagToolkit: hasDiagToolkit,
            HasCalibrationBench: hasCalibrationBench,
            HasHydraulicTorque: hasHydraulicTorque,
            HasPpeRestTrailer: hasPpeRestTrailer,
            XpGainScale: hasTrainingCenter ? CrewExperiencePolicy.TrainingCenterXpBonusMultiplier : 1.0,
            RecruitmentLeadTimeScale: hasTrainingCenter ? CrewExperiencePolicy.TrainingCenterLeadTimeMultiplier : 1.0);
    }

    private void HandleOrderPlantUpgrade(
        CommandEnvelope cmd,
        EngineTickInput input,
        SimulationWorldState world,
        WeatherSiteState weather,
        IReadOnlyList<ElectricalAssetState> electricalAssets,
        List<WorkOrderRecord> orders,
        List<PlantUpgradeProjectRecord> activePlantUpgrades,
        List<EventEnvelope> emitted,
        ref int orderIndex)
    {
        if (!cmd.Payload.TryGetValue("upgradeId", out string? rawUpgradeId) || string.IsNullOrWhiteSpace(rawUpgradeId))
        {
            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                input.Tick, EngineId.WORK_FLEET_EMERGENCY, cmd, ActuatorProgressState.REJECTED,
                "Upgrade order rejected: upgradeId is required."));
            return;
        }

        var spec = UpgradeCatalog.Find(rawUpgradeId);
        if (spec is null || spec.ScopeKind != UpgradeScopeKind.PLANT_UPGRADE)
        {
            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                input.Tick, EngineId.WORK_FLEET_EMERGENCY, cmd, ActuatorProgressState.REJECTED,
                $"Unknown or non-plant upgrade '{rawUpgradeId}'."));
            return;
        }

        string displayName = spec.GetDisplayName(weather.SiteAccessMode);
        if (!spec.IsApplicableToMap(weather.SiteAccessMode))
        {
            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                input.Tick, EngineId.WORK_FLEET_EMERGENCY, cmd, ActuatorProgressState.REJECTED,
                $"{displayName} is not applicable to {weather.SiteAccessMode} sites."));
            return;
        }

        if (world.PlantBessGrid.HasPlantUpgrade(spec.Id)
            || (string.Equals(spec.Id, "BUILD_UPS_001", StringComparison.OrdinalIgnoreCase) && world.PlantBessGrid.IsUpsBuilt)
            || (string.Equals(spec.Id, "BUILD_ATS_001", StringComparison.OrdinalIgnoreCase) && world.PlantBessGrid.IsAtsBuilt)
            || (string.Equals(spec.Id, "BUILD_GEN_001", StringComparison.OrdinalIgnoreCase) && world.PlantBessGrid.IsDieselBuilt))
        {
            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                input.Tick, EngineId.WORK_FLEET_EMERGENCY, cmd, ActuatorProgressState.REJECTED,
                $"{displayName} is already installed."));
            return;
        }

        if (activePlantUpgrades.Any(p => string.Equals(p.UpgradeId, spec.Id, StringComparison.OrdinalIgnoreCase)))
        {
            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                input.Tick, EngineId.WORK_FLEET_EMERGENCY, cmd, ActuatorProgressState.REJECTED,
                $"{displayName} is already under construction."));
            return;
        }

        if (world.PlantBessGrid.SubstationTier < spec.MinSubstationTier)
        {
            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                input.Tick, EngineId.WORK_FLEET_EMERGENCY, cmd, ActuatorProgressState.REJECTED,
                $"{displayName} requires Substation Tier {spec.MinSubstationTier}."));
            return;
        }

        if (spec.RequiresUps && !world.PlantBessGrid.IsUpsBuilt)
        {
            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                input.Tick, EngineId.WORK_FLEET_EMERGENCY, cmd, ActuatorProgressState.REJECTED,
                $"{displayName} requires UPS-001 to be built first."));
            return;
        }

        if (spec.RequiresAts && !world.PlantBessGrid.IsAtsBuilt)
        {
            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                input.Tick, EngineId.WORK_FLEET_EMERGENCY, cmd, ActuatorProgressState.REJECTED,
                $"{displayName} requires ATS-001 to be built first."));
            return;
        }

        if (spec.RequiresDiesel && !world.PlantBessGrid.IsDieselBuilt)
        {
            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                input.Tick, EngineId.WORK_FLEET_EMERGENCY, cmd, ActuatorProgressState.REJECTED,
                $"{displayName} requires GEN-001 to be built first."));
            return;
        }

        int bessRackCount = world.PlantBessGrid.SafeSubstationTelemetry.SafeRacks.Count;
        if (spec.RequiresBess && bessRackCount < 1)
        {
            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                input.Tick, EngineId.WORK_FLEET_EMERGENCY, cmd, ActuatorProgressState.REJECTED,
                $"{displayName} requires at least 1 commissioned BESS rack bay."));
            return;
        }

        double capexUsd = spec.CapexUsd;
        if (world.PlantBessGrid.CashBalanceUsd < capexUsd)
        {
            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                input.Tick, EngineId.WORK_FLEET_EMERGENCY, cmd, ActuatorProgressState.REJECTED,
                $"Insufficient capital for {displayName} (Required: ${capexUsd:N0})."));
            return;
        }

        int totalTicks = Math.Max(15, spec.DurationTicks);
        string prefix = spec.Category == UpgradeCategory.ADMIN_HQ ? "HQ" : "UPGRD";
        string projectId = $"{prefix}-{spec.Code}";
        string? gateBlockedReason = EvaluatePlantUpgradeGate(spec.LotoGateKind, electricalAssets);

        activePlantUpgrades.Add(new PlantUpgradeProjectRecord(
            ProjectId: projectId,
            UpgradeId: spec.Id,
            DisplayName: displayName,
            Category: spec.Category.ToString(),
            TargetScope: spec.Scope,
            CapexUsd: capexUsd,
            TicksRemaining: totalTicks,
            TotalTicks: totalTicks,
            LotoGateKind: spec.LotoGateKind,
            GateBlockedReason: gateBlockedReason));

        orderIndex++;
        string? operatorNotes = cmd.Payload.TryGetValue("notes", out var rawNotes) && !string.IsNullOrWhiteSpace(rawNotes)
            ? rawNotes.Trim()
            : null;
        string targetEntityId = ResolveUpgradeTargetEntityId(spec);
        bool requiresLoto = spec.LotoGateKind is UpgradeLotoGateKind.SUB_LOTO
            or UpgradeLotoGateKind.BESS_LOTO
            or UpgradeLotoGateKind.GEN_LOTO
            or UpgradeLotoGateKind.UPS_LOTO
            or UpgradeLotoGateKind.ATS_LOTO;

        RegisterWorkOrder(
            orders,
            emitted,
            input.Tick,
            new WorkOrderRecord(
                WorkOrderId: projectId,
                TargetEntityId: targetEntityId,
                TargetSubsystem: ResolveUpgradeWorkSubsystem(spec),
                WorkType: WorkOrderType.PREVENTIVE,
                SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
                Status: gateBlockedReason is null ? WorkOrderStatus.IN_PROGRESS : WorkOrderStatus.WAITING_OFFLINE_WINDOW,
                RequiresLoto: requiresLoto,
                RemainingWorkTicks: totalTicks,
                EstimatedCostUsd: capexUsd,
                ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
                Priority: DispatchPriority.NORMAL,
                TemplateId: "ec-plant-upgrade",
                DisplayTitle: $"[{spec.Code}] {displayName}",
                AssignedCrewName: spec.Team,
                LotoScope: requiresLoto ? LotoScope.ELECTRICAL_ASSET : LotoScope.NONE,
                BaseCostUsd: capexUsd,
                MajorComponentName: spec.Id,
                TargetTier: DispatchTargetTier.ASSET_LOCATION,
                ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
                JobActionType: DispatchJobActionType.SERV,
                IsCapitalExpansion: true,
                ExpansionProjectId: projectId,
                GateBlockedReason: gateBlockedReason,
                OperatorNotes: operatorNotes,
                CreatedAtTick: input.Tick,
                ArrivalSequence: orderIndex),
            sourceLabel: "Plant Construction & Upgrades Desk",
            detailSuffix: gateBlockedReason is null
                ? $" Duration {spec.DurationLabel}; mobilization started."
                : $" Held: {gateBlockedReason}",
            extraMetadata: new Dictionary<string, string>
            {
                ["projectId"] = projectId,
                ["upgradeId"] = spec.Id
            });

        if (gateBlockedReason is not null && requiresLoto)
        {
            EmitCrewLotoRequestWarning(
                emitted,
                input.Tick,
                projectId,
                targetEntityId,
                WorkOrderType.PREVENTIVE,
                ResolveUpgradeWorkSubsystem(spec),
                LotoScope.ELECTRICAL_ASSET);
        }

        // Internal bus CapEx ledger event (player notifications already emitted via unified WO-100 above).
        emitted.Add(new EventEnvelope(
            EventId: $"upgrd-capex-{spec.Id}-t{input.Tick}",
            Tick: input.Tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: targetEntityId,
            EventType: "PLANT_UPGRADE_CAPEX",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: $"{targetEntityId}: CapEx funded for [{displayName}] (${capexUsd:N0}, WO {projectId}).",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Plant Construction & Upgrades Desk",
                ["projectId"] = projectId,
                ["upgradeId"] = spec.Id,
                ["costUsd"] = capexUsd.ToString(CultureInfo.InvariantCulture)
            }));

        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
            input.Tick, EngineId.WORK_FLEET_EMERGENCY, cmd, ActuatorProgressState.COMPLETED,
            $"Ordered {displayName} (${capexUsd:N0})."));
    }

    private void HandleOrderTurbineRetrofit(
        CommandEnvelope cmd,
        EngineTickInput input,
        SimulationWorldState world,
        WeatherSiteState weather,
        IReadOnlyList<TurbineUnitState> turbines,
        List<WorkOrderRecord> orders,
        List<EventEnvelope> emitted,
        ref int orderIndex)
    {
        if (!cmd.Payload.TryGetValue("retrofitId", out string? rawRetrofitId) || string.IsNullOrWhiteSpace(rawRetrofitId))
        {
            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                input.Tick, EngineId.WORK_FLEET_EMERGENCY, cmd, ActuatorProgressState.REJECTED,
                "Retrofit order rejected: missing retrofitId."));
            return;
        }

        var spec = TurbineRetrofitCatalog.Find(rawRetrofitId);
        var catItem = UpgradeCatalog.Find(rawRetrofitId);
        if (spec is null)
        {
            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                input.Tick, EngineId.WORK_FLEET_EMERGENCY, cmd, ActuatorProgressState.REJECTED,
                $"Retrofit order rejected: unknown retrofit '{rawRetrofitId}'."));
            return;
        }

        if (catItem is not null)
        {
            if (!catItem.IsApplicableToMap(weather.SiteAccessMode))
            {
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                    input.Tick, EngineId.WORK_FLEET_EMERGENCY, cmd, ActuatorProgressState.REJECTED,
                    $"Retrofit '{spec.DisplayName}' is not applicable to {weather.SiteAccessMode} sites."));
                return;
            }
            if (world.PlantBessGrid.SubstationTier < catItem.MinSubstationTier)
            {
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                    input.Tick, EngineId.WORK_FLEET_EMERGENCY, cmd, ActuatorProgressState.REJECTED,
                    $"Retrofit '{spec.DisplayName}' requires Substation Tier {catItem.MinSubstationTier}."));
                return;
            }
        }

        // Collect target unit IDs (supports single TargetEntityId OR batch comma-separated targetUnitIds).
        var requestedIds = new List<string>();
        if (cmd.Payload.TryGetValue("targetUnitIds", out string? rawBatch) && !string.IsNullOrWhiteSpace(rawBatch))
        {
            foreach (string part in rawBatch.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!requestedIds.Contains(part, StringComparer.OrdinalIgnoreCase))
                {
                    requestedIds.Add(part);
                }
            }
        }
        else if (!string.IsNullOrWhiteSpace(cmd.TargetEntityId))
        {
            requestedIds.Add(cmd.TargetEntityId.Trim());
        }

        if (requestedIds.Count == 0)
        {
            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                input.Tick, EngineId.WORK_FLEET_EMERGENCY, cmd, ActuatorProgressState.REJECTED,
                "Retrofit order rejected: no target turbine IDs specified."));
            return;
        }

        // Filter strictly to eligible units: not installed, not factory OEM stock, not N/A, and MAX 1 active retrofit per turbine!
        var eligibleUnits = new List<TurbineUnitState>();
        foreach (string uid in requestedIds)
        {
            var unit = turbines.FirstOrDefault(t => string.Equals(t.TurbineId, uid, StringComparison.OrdinalIgnoreCase));
            if (unit is null) continue;
            if (unit.HasRetrofit(spec.RetrofitId)) continue;

            TurbineModelPreset? model = _turbineModels is not null && _turbineModels.TryGetValue(unit.ModelId, out var foundModel)
                ? foundModel
                : null;
            if (catItem is not null)
            {
                if (UpgradeCatalog.IsFactoryEquippedOnUnit(unit, model, catItem)) continue;
                if (UpgradeCatalog.IsRetrofitNotApplicableToUnit(unit, catItem, weather.SiteAccessMode)) continue;
            }

            bool unitBusyWithAnyRetrofit = orders.Any(w =>
                string.Equals(w.TargetEntityId, unit.TurbineId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(w.TemplateId, "ec-turbine-oem-retrofit", StringComparison.OrdinalIgnoreCase)
                && !w.IsMasterWorkOrder
                && w.Status is not WorkOrderStatus.COMPLETED and not WorkOrderStatus.CANCELLED and not WorkOrderStatus.ABORTED_FAILED);
            if (unitBusyWithAnyRetrofit) continue;

            eligibleUnits.Add(unit);
        }

        if (eligibleUnits.Count == 0)
        {
            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                input.Tick, EngineId.WORK_FLEET_EMERGENCY, cmd, ActuatorProgressState.REJECTED,
                $"No eligible turbines available for '{spec.DisplayName}' (already installed, OEM-equipped, or retrofit active)."));
            return;
        }

        double totalCapexUsd = spec.CapexUsd * eligibleUnits.Count;
        if (world.PlantBessGrid.CashBalanceUsd < totalCapexUsd)
        {
            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                input.Tick, EngineId.WORK_FLEET_EMERGENCY, cmd, ActuatorProgressState.REJECTED,
                $"Insufficient capital for {spec.DisplayName} x{eligibleUnits.Count} (Required: ${totalCapexUsd:N0})."));
            return;
        }

        string? operatorNotes = cmd.Payload.TryGetValue("notes", out var rawNotes) && !string.IsNullOrWhiteSpace(rawNotes)
            ? rawNotes.Trim()
            : null;
        string? masterWoId = null;
        var childIds = new List<string>(eligibleUnits.Count);

        if (eligibleUnits.Count > 1)
        {
            orderIndex++;
            string shortCode = catItem?.ShortCode ?? "RTR";
            masterWoId = $"RTR-{shortCode}-BATCH-{orderIndex:D3}";
        }

        // Pre-allocate child IDs so the Batch Master WO can be registered first with complete LinkedChildWorkOrderIds.
        var childSpecs = new List<(TurbineUnitState Unit, string WoId, int Seq)>(eligibleUnits.Count);
        foreach (var targetUnit in eligibleUnits)
        {
            orderIndex++;
            string woId = $"MNT-RTRF-{targetUnit.TurbineId}-{orderIndex:D3}";
            childIds.Add(woId);
            childSpecs.Add((targetUnit, woId, orderIndex));
        }

        if (masterWoId is not null)
        {
            RegisterWorkOrder(
                orders,
                emitted,
                input.Tick,
                new WorkOrderRecord(
                    WorkOrderId: masterWoId,
                    TargetEntityId: "SITE",
                    TargetSubsystem: WorkOrderSubsystem.CMS_ANCILLARY,
                    WorkType: WorkOrderType.PREVENTIVE,
                    SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
                    Status: WorkOrderStatus.IN_PROGRESS,
                    RequiresLoto: true,
                    RemainingWorkTicks: spec.WorkDurationTicks,
                    EstimatedCostUsd: totalCapexUsd,
                    ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
                    Priority: DispatchPriority.NORMAL,
                    TemplateId: "ec-turbine-oem-retrofit",
                    DisplayTitle: $"Batch OEM Retrofit: {spec.DisplayName} ({eligibleUnits.Count} Turbines)",
                    AssignedCrewName: "External Contractor",
                    BaseCostUsd: totalCapexUsd,
                    MajorComponentName: spec.RetrofitId,
                    TargetTier: DispatchTargetTier.PLANT_WIDE,
                    ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
                    JobActionType: DispatchJobActionType.SERV,
                    IsMasterWorkOrder: true,
                    LinkedChildWorkOrderIds: childIds,
                    OperatorNotes: operatorNotes,
                    CreatedAtTick: input.Tick,
                    ArrivalSequence: orderIndex),
                sourceLabel: "Plant Construction & Upgrades Desk",
                detailSuffix: $" Linked unit retrofits ({eligibleUnits.Count}): {string.Join(", ", eligibleUnits.Select(static u => u.TurbineId))}.",
                extraMetadata: new Dictionary<string, string> { ["retrofitId"] = spec.RetrofitId });
        }

        foreach (var (targetUnit, woId, seq) in childSpecs)
        {
            int leadTicks = Math.Max(1, (int)Math.Ceiling(30.0 / Math.Max(1, input.SimulatedMinutesPerTick)));
            RegisterWorkOrder(
                orders,
                emitted,
                input.Tick,
                new WorkOrderRecord(
                    WorkOrderId: woId,
                    TargetEntityId: targetUnit.TurbineId,
                    TargetSubsystem: WorkOrderSubsystem.CMS_ANCILLARY,
                    WorkType: WorkOrderType.PREVENTIVE,
                    SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
                    Status: WorkOrderStatus.SCHEDULED,
                    RequiresLoto: true,
                    RemainingWorkTicks: spec.WorkDurationTicks,
                    EstimatedCostUsd: spec.CapexUsd,
                    ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
                    Priority: DispatchPriority.NORMAL,
                    EmergencyAgency: EmergencyAgencyType.NONE,
                    EmergencyRole: EmergencyUnitRole.NONE,
                    TemplateId: "ec-turbine-oem-retrofit",
                    DisplayTitle: $"OEM Retrofit: {spec.DisplayName}",
                    ScheduledArrivalTick: input.Tick + leadTicks,
                    LotoScope: LotoScope.TURBINE,
                    BaseCostUsd: spec.CapexUsd,
                    MajorComponentName: spec.RetrofitId,
                    TargetTier: DispatchTargetTier.ASSET_LOCATION,
                    ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
                    JobActionType: DispatchJobActionType.SERV,
                    ParentWorkOrderId: masterWoId,
                    OperatorNotes: operatorNotes,
                    CreatedAtTick: input.Tick,
                    ArrivalSequence: seq),
                sourceLabel: "Plant Construction & Upgrades Desk",
                detailSuffix: " Turbine LOTO required prior to installation.",
                extraMetadata: new Dictionary<string, string> { ["retrofitId"] = spec.RetrofitId });
        }

        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
            input.Tick, EngineId.WORK_FLEET_EMERGENCY, cmd, ActuatorProgressState.COMPLETED,
            $"Ordered {spec.DisplayName} for {eligibleUnits.Count} unit(s)."));
    }

    private static string? EvaluatePlantUpgradeGate(
        UpgradeLotoGateKind gateKind,
        IReadOnlyList<ElectricalAssetState> electricalAssets)
    {
        if (gateKind == UpgradeLotoGateKind.SUB_LOTO)
        {
            var sub = electricalAssets.FirstOrDefault(static a => string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase));
            bool ready = sub is not null && !sub.BreakerClosed && sub.LotoLocked;
            return ready ? null : "Awaiting SUB-001 Breaker Open + Electrical LOTO.";
        }
        if (gateKind is UpgradeLotoGateKind.BESS_LOTO or UpgradeLotoGateKind.BESS_SOC_AND_LOTO)
        {
            var bes = electricalAssets.FirstOrDefault(static a => string.Equals(a.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase));
            var besAux = electricalAssets.FirstOrDefault(static a => string.Equals(a.AssetId, "BES-AUX", StringComparison.OrdinalIgnoreCase));
            bool besReady = bes is not null && !bes.BreakerClosed && bes.LotoLocked;
            bool auxReady = besAux is null || (!besAux.BreakerClosed && besAux.LotoLocked);
            return (besReady && auxReady)
                ? null
                : (!besReady
                    ? "Awaiting BES-001 Isolation + Electrical LOTO."
                    : "Awaiting BES-AUX 480 V Isolator Open + Electrical LOTO (zero ATS back-feed).");
        }
        if (gateKind == UpgradeLotoGateKind.GEN_LOTO)
        {
            var gen = electricalAssets.FirstOrDefault(static a => string.Equals(a.AssetId, "GEN-001", StringComparison.OrdinalIgnoreCase));
            bool ready = gen is not null && !gen.BreakerClosed && gen.LotoLocked;
            return ready ? null : "Awaiting GEN-001 Breaker Open + Electrical LOTO.";
        }
        if (gateKind == UpgradeLotoGateKind.UPS_LOTO)
        {
            var ups = electricalAssets.FirstOrDefault(static a => string.Equals(a.AssetId, "UPS-001", StringComparison.OrdinalIgnoreCase));
            bool ready = ups is not null && !ups.BreakerClosed && ups.LotoLocked;
            return ready ? null : "Awaiting UPS-001 Breaker Open + Electrical LOTO.";
        }
        if (gateKind == UpgradeLotoGateKind.ATS_LOTO)
        {
            var ats = electricalAssets.FirstOrDefault(static a => string.Equals(a.AssetId, "ATS-001", StringComparison.OrdinalIgnoreCase));
            bool ready = ats is not null && !ats.BreakerClosed && ats.LotoLocked;
            return ready ? null : "Awaiting ATS-001 Breaker Open + Electrical LOTO.";
        }
        return null;
    }

    private static void AdvanceActivePlantUpgrades(
        List<PlantUpgradeProjectRecord> activePlantUpgrades,
        List<WorkOrderRecord> orders,
        IReadOnlyList<ElectricalAssetState> electricalAssets,
        int stepMinutes,
        long tick,
        bool plantEmergencyActive,
        List<EventEnvelope> emitted,
        List<string>? commissionedUpgradeIds = null)
    {
        for (int i = activePlantUpgrades.Count - 1; i >= 0; i--)
        {
            var proj = activePlantUpgrades[i];
            if (plantEmergencyActive)
            {
                SyncPlantUpgradeWorkOrder(orders, proj, completed: false, plantEmergencyActive: true);
                continue;
            }

            string? gateReason = EvaluatePlantUpgradeGate(proj.LotoGateKind, electricalAssets);
            if (gateReason is not null)
            {
                proj = proj with { GateBlockedReason = gateReason };
                activePlantUpgrades[i] = proj;
                SyncPlantUpgradeWorkOrder(orders, proj, completed: false, plantEmergencyActive: false);
                continue;
            }

            int rem = Math.Max(0, proj.TicksRemaining - Math.Max(1, stepMinutes));
            if (rem > 0)
            {
                proj = proj with { TicksRemaining = rem, GateBlockedReason = null };
                activePlantUpgrades[i] = proj;
                SyncPlantUpgradeWorkOrder(orders, proj, completed: false, plantEmergencyActive: false);
                continue;
            }

            // Completed! Remove from active list, close linked WO, and emit commissioning event.
            activePlantUpgrades.RemoveAt(i);
            commissionedUpgradeIds?.Add(proj.UpgradeId);
            SyncPlantUpgradeWorkOrder(orders, proj with { TicksRemaining = 0, GateBlockedReason = null }, completed: true, plantEmergencyActive: false);

            emitted.Add(new EventEnvelope(
                EventId: $"upgrd-done-{proj.UpgradeId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: proj.TargetScope,
                EventType: "PLANT_UPGRADE_COMMISSIONED",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "UPGRD-101",
                Summary: $"{proj.TargetScope}: Project [{proj.DisplayName}] commissioned and active.",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = "Plant Construction & Upgrades Desk",
                    ["projectId"] = proj.ProjectId,
                    ["upgradeId"] = proj.UpgradeId,
                    ["category"] = proj.Category
                }));
        }
    }

    private static void SyncPlantUpgradeWorkOrder(
        List<WorkOrderRecord> orders,
        PlantUpgradeProjectRecord proj,
        bool completed,
        bool plantEmergencyActive)
    {
        for (int i = 0; i < orders.Count; i++)
        {
            var wo = orders[i];
            if (!string.Equals(wo.ExpansionProjectId, proj.ProjectId, StringComparison.OrdinalIgnoreCase)) continue;
            if (wo.Status is WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED) continue;

            if (completed)
            {
                orders[i] = wo with { Status = WorkOrderStatus.COMPLETED, RemainingWorkTicks = 0, GateBlockedReason = null };
            }
            else if (plantEmergencyActive)
            {
                orders[i] = wo with
                {
                    Status = WorkOrderStatus.EMERGENCY_HOLD,
                    StatusReasonCode = WorkOrderStatusReason.CONTRACTOR_SHELTER_IN_PLACE
                };
            }
            else
            {
                orders[i] = wo with
                {
                    Status = proj.GateBlockedReason is null ? WorkOrderStatus.IN_PROGRESS : WorkOrderStatus.WAITING_OFFLINE_WINDOW,
                    RemainingWorkTicks = proj.TicksRemaining,
                    GateBlockedReason = proj.GateBlockedReason
                };
            }
        }
    }

    private static string ResolveUpgradeTargetEntityId(UpgradeCatalogItem spec)
    {
        if (spec.Scope.StartsWith("GEN-", StringComparison.OrdinalIgnoreCase))
        {
            return "GEN-001";
        }
        if (spec.Scope.StartsWith("UPS-", StringComparison.OrdinalIgnoreCase))
        {
            return "UPS-001";
        }
        if (spec.Scope.StartsWith("ATS-", StringComparison.OrdinalIgnoreCase))
        {
            return "ATS-001";
        }
        return spec.SysTab switch
        {
            UpgradeSysTab.SUBSTATION => "SUB-001",
            UpgradeSysTab.BESS => "BES-001",
            UpgradeSysTab.WORKFORCE => "BAY-001",
            UpgradeSysTab.HQ => "ADM-001",
            UpgradeSysTab.PLANT => spec.Scope.StartsWith("MET-", StringComparison.OrdinalIgnoreCase)
                ? "MET-002"
                : (spec.Scope.StartsWith("FNC-", StringComparison.OrdinalIgnoreCase) ? "FNC-001" : "SITE"),
            _ => "SITE"
        };
    }

    private static WorkOrderSubsystem ResolveUpgradeWorkSubsystem(UpgradeCatalogItem spec) => spec.SysTab switch
    {
        UpgradeSysTab.SUBSTATION => WorkOrderSubsystem.MV_FEEDER_SUBSTATION,
        UpgradeSysTab.BESS => WorkOrderSubsystem.BESS_PCS,
        _ => WorkOrderSubsystem.CIVIL_ROAD_PAD
    };
}
