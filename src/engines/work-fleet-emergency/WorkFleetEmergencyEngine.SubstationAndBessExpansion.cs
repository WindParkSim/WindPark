using System.Globalization;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.WorkFleetEmergency;

public sealed partial class WorkFleetEmergencyEngine
{
    private void HandleOrderSubstationUpgrade(
        CommandEnvelope cmd,
        EngineTickInput input,
        SimulationWorldState world,
        List<WorkOrderRecord> orders,
        List<EventEnvelope> emitted,
        ref SubstationUpgradeProjectRecord? activeUpgrade)
    {
        if (activeUpgrade is not null || _activeMap is null) return;

        int currentTier = world.PlantBessGrid.SubstationTier;
        if (currentTier >= ExpansionPricingPolicy.MaxSubstationTier)
        {
            return;
        }

        int targetTier = currentTier + 1;
        if (cmd.Payload.TryGetValue("targetTier", out var rawReqTier)
            && int.TryParse(rawReqTier, CultureInfo.InvariantCulture, out int requestedTier)
            && requestedTier != targetTier)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-sub-seq-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: "SUB-001",
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-204",
                Summary: $"SUB-001: Substation upgrade to Tier {requestedTier} rejected. Tiers must be built in order (next required: Tier {targetTier})."));
            return;
        }

        double capexUsd = ExpansionPricingPolicy.ComputeSubstationUpgradeCapexUsd(targetTier, _activeMap);
        if (world.PlantBessGrid.CashBalanceUsd < capexUsd)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-sub-cash-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: "SUB-001",
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-205",
                Summary: $"SUB-001: Substation Tier {targetTier} construction rejected. Insufficient funds (Required: ${capexUsd:N0}. Available: ${world.PlantBessGrid.CashBalanceUsd:N0})."));
            return;
        }

        bool isGreenfieldBuild = currentTier <= 0;
        int totalTicks = ExpansionPricingPolicy.GetSubstationUpgradeDurationTicks(targetTier);
        int greenfieldP1Ticks = totalTicks / 2;
        int greenfieldP2Ticks = totalTicks - greenfieldP1Ticks;
        string upgradeId = $"SUB-UPG-T{targetTier}";
        activeUpgrade = new SubstationUpgradeProjectRecord(
            UpgradeId: upgradeId,
            TargetTier: targetTier,
            CapexUsd: capexUsd,
            TicksRemaining: totalTicks,
            RequiresFullSubstationLoto: !isGreenfieldBuild,
            GateBlockedReason: isGreenfieldBuild
                ? null
                : "Awaiting SUB-001 breaker open + Electrical LOTO for transformer tie-in.");

        // BL-050 / BL-130: Spawn Master Capital Work Order + 2 linked per-phase child orders for Substation Tier Construction/Upgrade!
        var subMeta = new Dictionary<string, string> { ["upgradeId"] = upgradeId };
        RegisterWorkOrder(
            orders,
            emitted,
            input.Tick,
            new WorkOrderRecord(
                WorkOrderId: upgradeId,
                TargetEntityId: "SUB-001",
                TargetSubsystem: WorkOrderSubsystem.MV_FEEDER_SUBSTATION,
                WorkType: WorkOrderType.MAJOR_COMPONENT_SWAP,
                SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
                Status: isGreenfieldBuild ? WorkOrderStatus.IN_PROGRESS : WorkOrderStatus.WAITING_OFFLINE_WINDOW,
                RequiresLoto: !isGreenfieldBuild,
                RemainingWorkTicks: totalTicks,
                EstimatedCostUsd: capexUsd,
                ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
                Priority: DispatchPriority.NORMAL,
                DisplayTitle: isGreenfieldBuild
                    ? $"Build Tier {targetTier} Substation (SUB-001) | Phase 1/2 (Site Prep & Grounding)"
                    : $"Substation Tier {targetTier} Upgrade (SUB-001) | Stage 1/2 (Awaiting SUB-001 LOTO)",
                AssignedCrewName: "HV Switchyard Engineering Contractor",
                AssignedUnitCallsign: "EXT-HV",
                LotoScope: isGreenfieldBuild ? LotoScope.NONE : LotoScope.ELECTRICAL_ASSET,
                BaseCostUsd: capexUsd,
                TargetTier: DispatchTargetTier.ASSET_LOCATION,
                ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
                JobActionType: DispatchJobActionType.OVHL,
                IsMasterWorkOrder: true,
                IsCapitalExpansion: true,
                ExpansionProjectId: upgradeId,
                PhaseIndex: 1,
                PhaseTotalCount: 2,
                GateBlockedReason: activeUpgrade.GateBlockedReason),
            sourceLabel: "Capital Expansion & Construction Desk",
            detailSuffix: isGreenfieldBuild
                ? $" External HV contractor mobilized (~{totalTicks / 60} hr); no LOTO required."
                : $" Awaiting SUB-001 breaker open + Electrical LOTO (~{totalTicks / 60} hr).",
            extraMetadata: subMeta);

        RegisterWorkOrder(
            orders,
            emitted,
            input.Tick,
            new WorkOrderRecord(
                WorkOrderId: $"{upgradeId}-P1",
                TargetEntityId: "SUB-001",
                TargetSubsystem: WorkOrderSubsystem.MV_FEEDER_SUBSTATION,
                WorkType: isGreenfieldBuild ? WorkOrderType.MAJOR_COMPONENT_SWAP : WorkOrderType.CORRECTIVE,
                SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
                Status: isGreenfieldBuild ? WorkOrderStatus.IN_PROGRESS : WorkOrderStatus.WAITING_OFFLINE_WINDOW,
                RequiresLoto: !isGreenfieldBuild,
                RemainingWorkTicks: isGreenfieldBuild ? greenfieldP1Ticks : 1,
                EstimatedCostUsd: 0.0,
                ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
                Priority: DispatchPriority.NORMAL,
                DisplayTitle: isGreenfieldBuild
                    ? "Phase 1/2: Greenfield Substation Pad, Civil Prep & Grounding Grid"
                    : "Phase 1/2: Switchyard Isolation & SUB-001 Electrical LOTO Gate",
                AssignedCrewName: isGreenfieldBuild ? "HV Switchyard Engineering Contractor" : "Operator Isolation Required",
                AssignedUnitCallsign: isGreenfieldBuild ? "EXT-HV" : null,
                LotoScope: isGreenfieldBuild ? LotoScope.NONE : LotoScope.ELECTRICAL_ASSET,
                TargetTier: DispatchTargetTier.ASSET_LOCATION,
                ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
                JobActionType: DispatchJobActionType.OVHL,
                IsCapitalExpansion: true,
                ParentWorkOrderId: upgradeId,
                ExpansionProjectId: upgradeId,
                PhaseIndex: 1,
                PhaseTotalCount: 2,
                GateBlockedReason: isGreenfieldBuild ? null : "Required LOTO safety clearance is not verified."),
            sourceLabel: "Capital Expansion & Construction Desk",
            extraMetadata: subMeta);

        RegisterWorkOrder(
            orders,
            emitted,
            input.Tick,
            new WorkOrderRecord(
                WorkOrderId: $"{upgradeId}-P2",
                TargetEntityId: "SUB-001",
                TargetSubsystem: WorkOrderSubsystem.MV_FEEDER_SUBSTATION,
                WorkType: WorkOrderType.MAJOR_COMPONENT_SWAP,
                SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
                Status: WorkOrderStatus.QUEUED,
                RequiresLoto: !isGreenfieldBuild,
                RemainingWorkTicks: isGreenfieldBuild ? greenfieldP2Ticks : totalTicks,
                EstimatedCostUsd: 0.0,
                ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
                Priority: DispatchPriority.NORMAL,
                DisplayTitle: isGreenfieldBuild
                    ? $"Phase 2/2: 138 kV Transformer, Switchgear & Tier {targetTier} Commissioning"
                    : $"Phase 2/2: Busbar, 138kV Transformer & Tier {targetTier} Re-Commissioning",
                AssignedCrewName: "HV Switchyard Engineering Contractor",
                AssignedUnitCallsign: "EXT-HV",
                LotoScope: isGreenfieldBuild ? LotoScope.NONE : LotoScope.ELECTRICAL_ASSET,
                TargetTier: DispatchTargetTier.ASSET_LOCATION,
                ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
                JobActionType: DispatchJobActionType.OVHL,
                IsCapitalExpansion: true,
                ParentWorkOrderId: upgradeId,
                ExpansionProjectId: upgradeId,
                PhaseIndex: 2,
                PhaseTotalCount: 2,
                GateBlockedReason: isGreenfieldBuild
                    ? "Queued: waiting for Phase 1/2 site prep & grounding to complete."
                    : "Queued: waiting for Phase 1/2 LOTO safety clearance."),
            sourceLabel: "Capital Expansion & Construction Desk",
            extraMetadata: subMeta);

        if (!isGreenfieldBuild)
        {
            EmitCrewLotoRequestWarning(
                emitted,
                input.Tick,
                upgradeId,
                "SUB-001",
                WorkOrderType.MAJOR_COMPONENT_SWAP,
                WorkOrderSubsystem.MV_FEEDER_SUBSTATION,
                LotoScope.ELECTRICAL_ASSET);
        }

        // Internal bus CapEx ledger event (player notifications already emitted via unified WO-100 above).
        emitted.Add(new EventEnvelope(
            EventId: $"exp-sub-start-t{input.Tick}",
            Tick: input.Tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "SUB-001",
            EventType: "SUBSTATION_UPGRADE_CAPEX",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: $"SUB-001: CapEx funded for Substation Tier {targetTier} (${capexUsd:N0}).",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Capital Expansion & Construction Desk",
                ["upgradeId"] = upgradeId,
                ["costUsd"] = capexUsd.ToString(CultureInfo.InvariantCulture)
            }));
    }

    private void HandleOrderNewBessRack(
        CommandEnvelope cmd,
        EngineTickInput input,
        SimulationWorldState world,
        IReadOnlyList<ElectricalAssetState> electricalAssets,
        List<WorkOrderRecord> orders,
        List<EventEnvelope> emitted,
        ref BessConstructionProjectRecord? activeBessConstruction)
    {
        if (activeBessConstruction is not null)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-bess-busy-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: "BES-001",
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.ADVISORY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-210",
                Summary: $"BES-001: BESS rack construction order rejected. Rack {activeBessConstruction.TargetRackId} is already under construction."));
            return;
        }

        if (_activeMap is null) return;

        var existingRacks = world.PlantBessGrid.SafeSubstationTelemetry.SafeRacks;
        var existingIds = existingRacks.Select(static r => r.RackId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var nextSlot = _activeMap.SafeBessExpansionSlots
            .OrderBy(static s => s.SlotIndex)
            .FirstOrDefault(s => !existingIds.Contains(s.RackId));

        if (nextSlot is null)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-bess-max-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: "BES-001",
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-211",
                Summary: "BES-001: All pre-engineered BESS rack bays on this map are already commissioned."));
            return;
        }

        int currentTier = world.PlantBessGrid.SubstationTier;
        if (currentTier <= 0)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-bess-tier-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: "BES-001",
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-213",
                Summary: $"BES-001: Rack {nextSlot.RackId} construction rejected. Substation Tier 1 not present."));
            return;
        }

        // Resolve requested modelId (or default to slot's DefaultModelId if eligible, else highest tier-eligible model).
        BessModelPreset? selectedModel = null;
        if (cmd.Payload.TryGetValue("modelId", out var rawModelId) && !string.IsNullOrWhiteSpace(rawModelId))
        {
            if (!_bessModels.TryGetValue(rawModelId.Trim(), out selectedModel))
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"exp-bess-model-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: "BES-001",
                    EventType: "EXPANSION_ORDER_REJECTED",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "EXP-213",
                    Summary: $"BES-001: Unknown BESS rack model '{rawModelId.Trim()}'."));
                return;
            }
        }
        else if (!string.IsNullOrWhiteSpace(nextSlot.DefaultModelId)
            && _bessModels.TryGetValue(nextSlot.DefaultModelId, out var slotDefault)
            && slotDefault.RequiredSubstationTier <= currentTier)
        {
            selectedModel = slotDefault;
        }
        else
        {
            selectedModel = _bessModels.Values
                .Where(m => m.RequiredSubstationTier <= currentTier)
                .OrderByDescending(static m => m.NominalCapacityKwh)
                .FirstOrDefault();
        }

        double currentTotalMwh = existingRacks.Sum(static r => r.NominalCapacityKwh) / 1000.0;
        double currentTotalMw = existingRacks.Sum(static r => r.NominalPowerMw);
        double newRackMw = selectedModel?.NominalPowerMw ?? nextSlot.NominalPowerMw;
        double newRackKwh = selectedModel?.NominalCapacityKwh ?? nextSlot.NominalCapacityKwh;
        double projectedMwh = currentTotalMwh + (newRackKwh / 1000.0);
        double projectedMw = currentTotalMw + newRackMw;

        if (currentTier < nextSlot.RequiredSubstationTier)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-bess-tier-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: "BES-001",
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-213",
                Summary: $"BES-001: Rack {nextSlot.RackId} construction rejected. Requires Substation Tier {nextSlot.RequiredSubstationTier} (current: Tier {currentTier})."));
            return;
        }

        if (selectedModel is not null)
        {
            var (eligible, blockReason) = ExpansionPricingPolicy.CheckBessModelEligibility(
                selectedModel, _activeMap, currentTier, projectedMwh, projectedMw);
            if (!eligible)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"exp-bess-tier-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: "BES-001",
                    EventType: "EXPANSION_ORDER_REJECTED",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "EXP-213",
                    Summary: $"BES-001: Rack {nextSlot.RackId} construction rejected. {blockReason}"));
                return;
            }
        }

        double capexUsd = selectedModel is not null
            ? ExpansionPricingPolicy.ComputeBessModelCapexUsd(selectedModel, _activeMap)
            : ExpansionPricingPolicy.ComputeBessRackCapexUsd(nextSlot, _activeMap);
        if (world.PlantBessGrid.CashBalanceUsd < capexUsd)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-bess-cash-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: "BES-001",
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-212",
                Summary: $"BES-001: Rack {nextSlot.RackId} construction rejected. Insufficient funds (Required: ${capexUsd:N0}. Available: ${world.PlantBessGrid.CashBalanceUsd:N0})."));
            return;
        }

        var inferred = BessModelPreset.InferLegacySpecs(newRackKwh);
        string resolvedModelId = selectedModel?.ModelId ?? inferred.ModelId;
        double resolvedRte = selectedModel?.RoundTripEfficiencyRatio ?? inferred.Rte;
        double resolvedWear = selectedModel?.CycleWearMultiplier ?? inferred.CycleWear;
        string specLabel = selectedModel is not null
            ? $"{selectedModel.DisplayName} ({selectedModel.NominalCapacityKwh:N0} kWh / {selectedModel.NominalPowerMw:F2} MW LFP)"
            : nextSlot.RackSpecLabel;
        int totalTicks = selectedModel?.BuildDurationTicks ?? BessConstructionProjectRecord.DefaultBuildTicks;
        var (socGateCleared, lotoGateCleared, gateBlockedReason) = EvaluateBessConstructionGates(world.PlantBessGrid, electricalAssets);
        bool gatesCleared = socGateCleared && lotoGateCleared;
        string projectId = $"BESS-BUILD-{nextSlot.SlotIndex:00}";

        activeBessConstruction = new BessConstructionProjectRecord(
            ProjectId: projectId,
            TargetRackId: nextSlot.RackId,
            SlotIndex: nextSlot.SlotIndex,
            NominalPowerMw: newRackMw,
            NominalCapacityKwh: newRackKwh,
            CapexUsd: capexUsd,
            TicksRemaining: totalTicks,
            TotalTicks: totalTicks,
            RackSpecLabel: specLabel,
            SocGateCleared: socGateCleared,
            LotoGateCleared: lotoGateCleared,
            GateBlockedReason: gateBlockedReason,
            ModelId: resolvedModelId,
            RoundTripEfficiencyRatio: resolvedRte,
            CycleWearMultiplier: resolvedWear,
            IsRepower: false,
            GrossCapexUsd: capexUsd,
            SalvageCreditUsd: 0.0);

        // Spawn Master Capital Work Order + 2 linked Phase Children for 1.5-day External BESS Specialist installation.
        var bessMeta = new Dictionary<string, string> { ["projectId"] = projectId, ["rackId"] = nextSlot.RackId, ["modelId"] = resolvedModelId };
        RegisterWorkOrder(
            orders,
            emitted,
            input.Tick,
            new WorkOrderRecord(
                WorkOrderId: projectId,
                TargetEntityId: "BES-001",
                TargetSubsystem: WorkOrderSubsystem.BESS_PCS,
                WorkType: WorkOrderType.MAJOR_COMPONENT_SWAP,
                SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
                Status: gatesCleared ? WorkOrderStatus.IN_PROGRESS : WorkOrderStatus.WAITING_OFFLINE_WINDOW,
                RequiresLoto: existingRacks.Count > 0,
                RemainingWorkTicks: totalTicks,
                EstimatedCostUsd: capexUsd,
                ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
                Priority: DispatchPriority.NORMAL,
                DisplayTitle: gatesCleared
                    ? $"Build BESS Rack {nextSlot.RackId} ({newRackKwh:N0} kWh / {newRackMw:F2} MW) | Stage 2/2 (In Progress)"
                    : $"Build BESS Rack {nextSlot.RackId} ({newRackKwh:N0} kWh / {newRackMw:F2} MW) | Stage 1/2 (Awaiting Storage SoC & LOTO)",
                AssignedCrewName: "External BESS Specialist Contractor",
                LotoScope: existingRacks.Count > 0 ? LotoScope.ELECTRICAL_ASSET : LotoScope.NONE,
                BaseCostUsd: capexUsd,
                TargetTier: DispatchTargetTier.ASSET_LOCATION,
                ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
                JobActionType: DispatchJobActionType.OVHL,
                IsMasterWorkOrder: true,
                IsCapitalExpansion: true,
                ExpansionProjectId: projectId,
                PhaseIndex: gatesCleared ? 2 : 1,
                PhaseTotalCount: 2,
                GateBlockedReason: gateBlockedReason),
            sourceLabel: "Capital Expansion & Construction Desk",
            extraMetadata: bessMeta);

        RegisterWorkOrder(
            orders,
            emitted,
            input.Tick,
            new WorkOrderRecord(
                WorkOrderId: $"{projectId}-P1",
                TargetEntityId: "BES-001",
                TargetSubsystem: WorkOrderSubsystem.BESS_PCS,
                WorkType: WorkOrderType.CORRECTIVE,
                SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
                Status: gatesCleared ? WorkOrderStatus.COMPLETED : WorkOrderStatus.WAITING_OFFLINE_WINDOW,
                RequiresLoto: existingRacks.Count > 0,
                RemainingWorkTicks: gatesCleared ? 0 : 1,
                EstimatedCostUsd: 0.0,
                ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
                Priority: DispatchPriority.NORMAL,
                DisplayTitle: existingRacks.Count == 0
                    ? "Phase 1/2: Greenfield BESS Pad & Interconnect Clear"
                    : "Phase 1/2: Storage Charge (<= 45% SoC) & BES-001 Electrical LOTO Gate",
                AssignedCrewName: gatesCleared ? "External BESS Specialist Contractor" : "Operator Safety Gate Required",
                LotoScope: existingRacks.Count > 0 ? LotoScope.ELECTRICAL_ASSET : LotoScope.NONE,
                TargetTier: DispatchTargetTier.ASSET_LOCATION,
                ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
                JobActionType: DispatchJobActionType.OVHL,
                IsCapitalExpansion: true,
                ParentWorkOrderId: projectId,
                ExpansionProjectId: projectId,
                PhaseIndex: 1,
                PhaseTotalCount: 2,
                GateBlockedReason: gateBlockedReason),
            sourceLabel: "Capital Expansion & Construction Desk",
            extraMetadata: bessMeta);

        RegisterWorkOrder(
            orders,
            emitted,
            input.Tick,
            new WorkOrderRecord(
                WorkOrderId: $"{projectId}-P2",
                TargetEntityId: "BES-001",
                TargetSubsystem: WorkOrderSubsystem.BESS_PCS,
                WorkType: WorkOrderType.MAJOR_COMPONENT_SWAP,
                SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
                Status: gatesCleared ? WorkOrderStatus.IN_PROGRESS : WorkOrderStatus.QUEUED,
                RequiresLoto: existingRacks.Count > 0,
                RemainingWorkTicks: totalTicks,
                EstimatedCostUsd: 0.0,
                ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
                Priority: DispatchPriority.NORMAL,
                DisplayTitle: $"Phase 2/2: 1.5-Day (36h) BESS Rack {nextSlot.RackId} Install, Integrated DC/AC & AC/DC Wiring & Commissioning",
                AssignedCrewName: "External BESS Specialist Contractor",
                LotoScope: existingRacks.Count > 0 ? LotoScope.ELECTRICAL_ASSET : LotoScope.NONE,
                TargetTier: DispatchTargetTier.ASSET_LOCATION,
                ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
                JobActionType: DispatchJobActionType.OVHL,
                IsCapitalExpansion: true,
                ParentWorkOrderId: projectId,
                ExpansionProjectId: projectId,
                PhaseIndex: 2,
                PhaseTotalCount: 2,
                GateBlockedReason: gatesCleared ? null : "Queued: waiting for Phase 1/2 BESS <=45% SoC & LOTO safety clearance."),
            sourceLabel: "Capital Expansion & Construction Desk",
            extraMetadata: bessMeta);

        if (!gatesCleared)
        {
            EmitCrewLotoRequestWarning(
                emitted,
                input.Tick,
                projectId,
                "BES-001",
                WorkOrderType.MAJOR_COMPONENT_SWAP,
                WorkOrderSubsystem.BESS_PCS,
                LotoScope.ELECTRICAL_ASSET);
        }

        // Internal bus CapEx ledger event (player notifications already emitted via unified WO-100 above).
        emitted.Add(new EventEnvelope(
            EventId: $"exp-bess-start-{nextSlot.RackId}-t{input.Tick}",
            Tick: input.Tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "BES-001",
            EventType: "BESS_CONSTRUCTION_CAPEX",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: $"BES-001: CapEx funded for BESS Rack {nextSlot.RackId} (${capexUsd:N0}).",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Capital Expansion & Construction Desk",
                ["projectId"] = projectId,
                ["rackId"] = nextSlot.RackId,
                ["costUsd"] = capexUsd.ToString(CultureInfo.InvariantCulture)
            }));
    }

    private void HandleOrderBessRackRepower(
        CommandEnvelope cmd,
        EngineTickInput input,
        SimulationWorldState world,
        IReadOnlyList<ElectricalAssetState> electricalAssets,
        List<WorkOrderRecord> orders,
        List<EventEnvelope> emitted,
        ref BessConstructionProjectRecord? activeBessConstruction)
    {
        if (activeBessConstruction is not null)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-bess-rep-busy-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: "BES-001",
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.ADVISORY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-210",
                Summary: $"BES-001: BESS rack repower rejected. Rack {activeBessConstruction.TargetRackId} is already under construction."));
            return;
        }

        if (_activeMap is null) return;

        string targetRackId = cmd.Payload.TryGetValue("rackId", out var rRaw) && !string.IsNullOrWhiteSpace(rRaw)
            ? rRaw.Trim()
            : (cmd.TargetEntityId?.Trim() ?? string.Empty);
        var existingRacks = world.PlantBessGrid.SafeSubstationTelemetry.SafeRacks;
        var targetRack = existingRacks.FirstOrDefault(r => string.Equals(r.RackId, targetRackId, StringComparison.OrdinalIgnoreCase));
        if (targetRack is null)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-bess-rep-miss-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: "BES-001",
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-211",
                Summary: $"BES-001: BESS rack repower rejected. Bay '{targetRackId}' is not commissioned."));
            return;
        }

        string modelId = cmd.Payload.TryGetValue("modelId", out var mRaw) ? mRaw?.Trim() ?? string.Empty : string.Empty;
        if (!_bessModels.TryGetValue(modelId, out var targetModel))
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-bess-rep-model-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: targetRack.RackId,
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-213",
                Summary: $"{targetRack.RackId}: BESS repower rejected. Unknown model '{modelId}'."));
            return;
        }

        int currentTier = world.PlantBessGrid.SubstationTier;
        double currentTotalMwh = existingRacks.Sum(static r => r.NominalCapacityKwh) / 1000.0;
        double currentTotalMw = existingRacks.Sum(static r => r.NominalPowerMw);
        double projectedMwh = currentTotalMwh - (targetRack.NominalCapacityKwh / 1000.0) + targetModel.NominalCapacityMwh;
        double projectedMw = currentTotalMw - targetRack.NominalPowerMw + targetModel.NominalPowerMw;

        var (eligible, blockReason) = ExpansionPricingPolicy.CheckBessModelEligibility(
            targetModel, _activeMap, currentTier, projectedMwh, projectedMw);
        if (!eligible)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-bess-rep-tier-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: targetRack.RackId,
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-213",
                Summary: $"{targetRack.RackId}: BESS repower rejected. {blockReason}"));
            return;
        }

        var (grossCapex, salvageCredit, netCapex) = ExpansionPricingPolicy.ComputeBessRackRepowerPricing(
            targetModel, targetRack.InitialCapexUsd, targetRack.CellHealthPct, _activeMap);
        if (world.PlantBessGrid.CashBalanceUsd < netCapex)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-bess-rep-cash-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: targetRack.RackId,
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-212",
                Summary: $"{targetRack.RackId}: BESS repower rejected. Insufficient funds (Net: ${netCapex:N0}, Salvage: -${salvageCredit:N0}, Available: ${world.PlantBessGrid.CashBalanceUsd:N0})."));
            return;
        }

        int totalTicks = targetModel.RepowerDurationTicks;
        var (socGateCleared, lotoGateCleared, gateBlockedReason) = EvaluateBessConstructionGates(world.PlantBessGrid, electricalAssets);
        bool gatesCleared = socGateCleared && lotoGateCleared;
        string projectId = $"BESS-REP-{targetRack.SlotIndex:00}";
        string specLabel = $"{targetModel.DisplayName} ({targetModel.NominalCapacityKwh:N0} kWh / {targetModel.NominalPowerMw:F2} MW LFP)";

        activeBessConstruction = new BessConstructionProjectRecord(
            ProjectId: projectId,
            TargetRackId: targetRack.RackId,
            SlotIndex: targetRack.SlotIndex,
            NominalPowerMw: targetModel.NominalPowerMw,
            NominalCapacityKwh: targetModel.NominalCapacityKwh,
            CapexUsd: netCapex,
            TicksRemaining: totalTicks,
            TotalTicks: totalTicks,
            RackSpecLabel: specLabel,
            SocGateCleared: socGateCleared,
            LotoGateCleared: lotoGateCleared,
            GateBlockedReason: gateBlockedReason,
            ModelId: targetModel.ModelId,
            RoundTripEfficiencyRatio: targetModel.RoundTripEfficiencyRatio,
            CycleWearMultiplier: targetModel.CycleWearMultiplier,
            IsRepower: true,
            GrossCapexUsd: grossCapex,
            SalvageCreditUsd: salvageCredit);

        var bessMeta = new Dictionary<string, string>
        {
            ["projectId"] = projectId,
            ["rackId"] = targetRack.RackId,
            ["modelId"] = targetModel.ModelId,
            ["isRepower"] = "true"
        };
        RegisterWorkOrder(
            orders,
            emitted,
            input.Tick,
            new WorkOrderRecord(
                WorkOrderId: projectId,
                TargetEntityId: "BES-001",
                TargetSubsystem: WorkOrderSubsystem.BESS_PCS,
                WorkType: WorkOrderType.MAJOR_COMPONENT_SWAP,
                SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
                Status: gatesCleared ? WorkOrderStatus.IN_PROGRESS : WorkOrderStatus.WAITING_OFFLINE_WINDOW,
                RequiresLoto: true,
                RemainingWorkTicks: totalTicks,
                EstimatedCostUsd: netCapex,
                ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
                Priority: DispatchPriority.NORMAL,
                DisplayTitle: gatesCleared
                    ? $"Repower BESS Rack {targetRack.RackId} ({targetModel.NominalCapacityMwh:F0} MWh) | Stage 2/2 (In Progress)"
                    : $"Repower BESS Rack {targetRack.RackId} ({targetModel.NominalCapacityMwh:F0} MWh) | Stage 1/2 (Awaiting Storage SoC & LOTO)",
                AssignedCrewName: "External BESS Specialist Contractor",
                LotoScope: LotoScope.ELECTRICAL_ASSET,
                BaseCostUsd: netCapex,
                TargetTier: DispatchTargetTier.ASSET_LOCATION,
                ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
                JobActionType: DispatchJobActionType.OVHL,
                IsMasterWorkOrder: true,
                IsCapitalExpansion: true,
                ExpansionProjectId: projectId,
                PhaseIndex: gatesCleared ? 2 : 1,
                PhaseTotalCount: 2,
                GateBlockedReason: gateBlockedReason),
            sourceLabel: "Capital Expansion & Construction Desk",
            extraMetadata: bessMeta);

        RegisterWorkOrder(
            orders,
            emitted,
            input.Tick,
            new WorkOrderRecord(
                WorkOrderId: $"{projectId}-P1",
                TargetEntityId: "BES-001",
                TargetSubsystem: WorkOrderSubsystem.BESS_PCS,
                WorkType: WorkOrderType.CORRECTIVE,
                SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
                Status: gatesCleared ? WorkOrderStatus.COMPLETED : WorkOrderStatus.WAITING_OFFLINE_WINDOW,
                RequiresLoto: true,
                RemainingWorkTicks: gatesCleared ? 0 : 1,
                EstimatedCostUsd: 0.0,
                ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
                Priority: DispatchPriority.NORMAL,
                DisplayTitle: "Phase 1/2: Storage Charge (<= 45% SoC) & BES-001 Electrical LOTO Gate",
                AssignedCrewName: gatesCleared ? "External BESS Specialist Contractor" : "Operator Safety Gate Required",
                LotoScope: LotoScope.ELECTRICAL_ASSET,
                TargetTier: DispatchTargetTier.ASSET_LOCATION,
                ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
                JobActionType: DispatchJobActionType.OVHL,
                IsCapitalExpansion: true,
                ParentWorkOrderId: projectId,
                ExpansionProjectId: projectId,
                PhaseIndex: 1,
                PhaseTotalCount: 2,
                GateBlockedReason: gateBlockedReason),
            sourceLabel: "Capital Expansion & Construction Desk",
            extraMetadata: bessMeta);

        RegisterWorkOrder(
            orders,
            emitted,
            input.Tick,
            new WorkOrderRecord(
                WorkOrderId: $"{projectId}-P2",
                TargetEntityId: "BES-001",
                TargetSubsystem: WorkOrderSubsystem.BESS_PCS,
                WorkType: WorkOrderType.MAJOR_COMPONENT_SWAP,
                SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
                Status: gatesCleared ? WorkOrderStatus.IN_PROGRESS : WorkOrderStatus.QUEUED,
                RequiresLoto: true,
                RemainingWorkTicks: totalTicks,
                EstimatedCostUsd: 0.0,
                ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
                Priority: DispatchPriority.NORMAL,
                DisplayTitle: $"Phase 2/2: 1.0-Day (24h) Pad-Reuse Repower {targetRack.RackId} to {targetModel.DisplayName}",
                AssignedCrewName: "External BESS Specialist Contractor",
                LotoScope: LotoScope.ELECTRICAL_ASSET,
                TargetTier: DispatchTargetTier.ASSET_LOCATION,
                ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
                JobActionType: DispatchJobActionType.OVHL,
                IsCapitalExpansion: true,
                ParentWorkOrderId: projectId,
                ExpansionProjectId: projectId,
                PhaseIndex: 2,
                PhaseTotalCount: 2,
                GateBlockedReason: gatesCleared ? null : "Queued: waiting for Phase 1/2 BESS <=45% SoC & LOTO safety clearance."),
            sourceLabel: "Capital Expansion & Construction Desk",
            extraMetadata: bessMeta);

        if (!gatesCleared)
        {
            EmitCrewLotoRequestWarning(
                emitted, input.Tick, projectId, "BES-001",
                WorkOrderType.MAJOR_COMPONENT_SWAP, WorkOrderSubsystem.BESS_PCS, LotoScope.ELECTRICAL_ASSET);
        }

        emitted.Add(new EventEnvelope(
            EventId: $"exp-bess-rep-start-{targetRack.RackId}-t{input.Tick}",
            Tick: input.Tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "BES-001",
            EventType: "BESS_CONSTRUCTION_CAPEX",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: $"BES-001: Net CapEx funded for BESS Rack {targetRack.RackId} repower (${netCapex:N0}; gross ${grossCapex:N0} less ${salvageCredit:N0} salvage).",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Capital Expansion & Construction Desk",
                ["projectId"] = projectId,
                ["rackId"] = targetRack.RackId,
                ["costUsd"] = netCapex.ToString(CultureInfo.InvariantCulture)
            }));
    }

    private static (bool SocGateCleared, bool LotoGateCleared, string? BlockedReason) EvaluateBessConstructionGates(
        PlantBessGridState plant,
        IReadOnlyList<ElectricalAssetState> electricalAssets)
    {
        var racks = plant.SafeSubstationTelemetry.SafeRacks;
        bool hasExistingRacks = racks.Count > 0;
        var besAsset = electricalAssets.FirstOrDefault(static a => string.Equals(a.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase));

        // Greenfield first BESS rack (0 racks installed & BES-001 not yet built): no live BESS yard to discharge/lock out.
        if (!hasExistingRacks && besAsset is null)
        {
            return (true, true, null);
        }

        double maxSoc = hasExistingRacks ? racks.Max(static r => r.RackSocPct) : plant.BessSocPct;
        bool socCleared = !hasExistingRacks || racks.All(static r => r.RackSocPct <= BessRackTelemetry.ConstructionMaxSocPct + 0.01);
        var besAuxAsset = electricalAssets.FirstOrDefault(static a => string.Equals(a.AssetId, "BES-AUX", StringComparison.OrdinalIgnoreCase));
        bool besAuxCleared = besAuxAsset is null || (!besAuxAsset.BreakerClosed && besAuxAsset.LotoLocked);
        bool lotoCleared = besAsset is not null && !besAsset.BreakerClosed && besAsset.LotoLocked && besAuxCleared;

        if (socCleared && lotoCleared)
        {
            return (true, true, null);
        }

        var parts = new List<string>(2);
        if (!socCleared)
        {
            parts.Add($"BESS rack SoC exceeds {BessRackTelemetry.ConstructionMaxSocPct:F0}% limit (current max: {maxSoc:F1}%)");
        }
        if (!lotoCleared)
        {
            parts.Add("required LOTO safety clearance is not verified");
        }
        return (socCleared, lotoCleared, string.Join(" AND ", parts) + ".");
    }

    private const int ConstructionDemobTicks = 20;

    private static void AdvanceBessConstructionProject(
        ref BessConstructionProjectRecord? project,
        PlantBessGridState plant,
        IReadOnlyList<ElectricalAssetState> electricalAssets,
        int stepMinutes,
        long tick,
        List<EventEnvelope> emitted)
    {
        if (project is null) return;

        if (project.IsDemobilizing)
        {
            int demobRem = Math.Max(0, project.TicksRemaining - Math.Max(1, stepMinutes));
            if (demobRem > 0)
            {
                project = project with { TicksRemaining = demobRem, GateBlockedReason = null };
                return;
            }
            var demobDone = project;
            project = null;
            emitted.Add(new EventEnvelope(
                EventId: $"loto-clear-bess-{demobDone.ProjectId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: "BES-001",
                EventType: "WORK_ORDER_CREW_CLEAR",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "LOTO-102",
                Summary: $"BES-001: External BESS contractor crew clear of {demobDone.TargetRackId} after demobilization. Work order closed.",
                Metadata: new Dictionary<string, string>
                {
                    ["workOrderId"] = demobDone.ProjectId,
                    ["sensorSource"] = "External BESS Specialist Commissioning Team"
                }));
            return;
        }

        var (socCleared, lotoCleared, blockedReason) = EvaluateBessConstructionGates(plant, electricalAssets);
        if (!socCleared || !lotoCleared)
        {
            project = project with { SocGateCleared = socCleared, LotoGateCleared = lotoCleared, GateBlockedReason = blockedReason };
            return;
        }

        int rem = Math.Max(0, project.TicksRemaining - Math.Max(1, stepMinutes));
        if (rem > 0)
        {
            project = project with { TicksRemaining = rem, SocGateCleared = true, LotoGateCleared = true, GateBlockedReason = null };
            return;
        }

        var finished = project;
        project = finished with
        {
            IsDemobilizing = true,
            TicksRemaining = ConstructionDemobTicks,
            SocGateCleared = true,
            LotoGateCleared = true,
            GateBlockedReason = null
        };

        string completionEvent = finished.IsRepower ? EventTypes.BessRackRepowered : "BESS_RACK_COMMISSIONED";
        string completionCode = finished.IsRepower ? "EXP-122" : "EXP-121";
        string completionAction = finished.IsRepower ? "repowered" : "installed";
        double recordedRackCapex = finished.GrossCapexUsd > 0.0 ? finished.GrossCapexUsd : finished.CapexUsd;

        emitted.Add(new EventEnvelope(
            EventId: $"exp-bess-done-{finished.TargetRackId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: finished.TargetRackId,
            EventType: completionEvent,
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: completionCode,
            Summary: $"{finished.TargetRackId}: BESS rack {completionAction} by contractor ({finished.NominalCapacityKwh:N0} kWh / {finished.NominalPowerMw:F2} MW, 45% storage SoC). Crew demobilizing; BES-001 remains open and in LOTO.",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "External BESS Specialist Commissioning Team",
                ["projectId"] = finished.ProjectId,
                ["rackId"] = finished.TargetRackId,
                ["slotIndex"] = finished.SlotIndex.ToString(CultureInfo.InvariantCulture),
                ["nominalPowerMw"] = finished.NominalPowerMw.ToString(CultureInfo.InvariantCulture),
                ["nominalCapacityKwh"] = finished.NominalCapacityKwh.ToString(CultureInfo.InvariantCulture),
                ["capexUsd"] = recordedRackCapex.ToString(CultureInfo.InvariantCulture),
                ["rackSpecLabel"] = finished.RackSpecLabel,
                ["modelId"] = finished.ModelId,
                ["roundTripEfficiencyRatio"] = finished.RoundTripEfficiencyRatio.ToString(CultureInfo.InvariantCulture),
                ["cycleWearMultiplier"] = finished.CycleWearMultiplier.ToString(CultureInfo.InvariantCulture),
                ["isRepower"] = finished.IsRepower ? "true" : "false"
            }));
    }

    private static void AdvanceConstructionProject(
        ref ConstructionProjectRecord? project,
        IReadOnlyList<TurbineUnitState> turbines,
        IReadOnlyList<ElectricalAssetState> electricalAssets,
        WeatherSiteState weather,
        List<CraneBookingRecord> cranes,
        long tick,
        List<EventEnvelope> emitted)
    {
        if (project is null) return;

        var turbineLookup = turbines.ToDictionary(static t => t.TurbineId, StringComparer.OrdinalIgnoreCase);

        switch (project.Stage)
        {
            case ConstructionStage.FOUNDATION_STAGING:
            {
                var missingLoto = project.RequiredAdjacentLotoUnitIds
                    .Where(id => turbineLookup.TryGetValue(id, out var t) && !IsTurbineReadyForLotoCrew(t))
                    .ToList();
                if (missingLoto.Count > 0)
                {
                    project = project with { GateBlockedReason = $"Awaiting Park + LOTO on adjacent units: {string.Join(", ", missingLoto)}." };
                    return;
                }

                int rem = Math.Max(0, project.StageTicksRemaining - 1);
                if (rem > 0)
                {
                    project = project with { StageTicksRemaining = rem, GateBlockedReason = null };
                    return;
                }

                project = project with
                {
                    Stage = ConstructionStage.CRANE_TRANSIT,
                    StageTicksRemaining = 4,
                    GateBlockedReason = project.RequiredCorridorShutdownUnitIds.Count > 0
                        ? $"Awaiting corridor shutdown on units: {string.Join(", ", project.RequiredCorridorShutdownUnitIds)}"
                        : null
                };
                bool corridorBlocked = project.RequiredCorridorShutdownUnitIds.Any(id =>
                    turbineLookup.TryGetValue(id, out var ct) && !IsTurbineSafelyParked(ct));
                emitted.Add(new EventEnvelope(
                    EventId: $"exp-s2-{project.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: project.TurbineId,
                    EventType: "CONSTRUCTION_STAGE_ADVANCED",
                    Severity: corridorBlocked ? AlarmSeverity.ADVISORY : AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "EXP-101",
                    Summary: $"{project.TurbineId}: Stage 2/4: Heavy Crane & Blade Corridor Transit ready." +
                        (corridorBlocked
                            ? $" Haul-corridor units not parked: {string.Join(", ", project.RequiredCorridorShutdownUnitIds)}."
                            : " Haul corridor clear.")));
                return;
            }

            case ConstructionStage.CRANE_TRANSIT:
            {
                var spinningCorridor = project.RequiredCorridorShutdownUnitIds
                    .Where(id => turbineLookup.TryGetValue(id, out var t) && !IsTurbineSafelyParked(t))
                    .ToList();
                if (spinningCorridor.Count > 0)
                {
                    project = project with { GateBlockedReason = "Haul-corridor shutdown clearance is not verified." };
                    return;
                }

                int rem = Math.Max(0, project.StageTicksRemaining - 1);
                if (rem > 0)
                {
                    project = project with { StageTicksRemaining = rem, GateBlockedReason = null };
                    return;
                }

                project = project with
                {
                    Stage = ConstructionStage.TOWER_ERECTION,
                    StageTicksRemaining = 6,
                    GateBlockedReason = null
                };
                emitted.Add(new EventEnvelope(
                    EventId: $"exp-s3-{project.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: project.TurbineId,
                    EventType: "CONSTRUCTION_STAGE_ADVANCED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "EXP-102",
                    Summary: $"{project.TurbineId}: Stage 3/4: Tower Erection & Rotor Lift. Awaiting mobilized crane and safe wind window."));
                return;
            }

            case ConstructionStage.TOWER_ERECTION:
            {
                bool isBearingLift = project.ProjectKind is ConstructionProjectKind.REPLACE_MAIN_BEARING
                    or ConstructionProjectKind.REPLACE_PITCH_BEARING
                    or ConstructionProjectKind.REPLACE_YAW_BEARING;
                if (isBearingLift)
                {
                    string brgTid = project.TurbineId;
                    var brgUnit = turbines.FirstOrDefault(t => string.Equals(t.TurbineId, brgTid, StringComparison.OrdinalIgnoreCase));
                    if (brgUnit is null || !brgUnit.LotoLocked)
                    {
                        project = project with { GateBlockedReason = "Target unit park + LOTO required before lift." };
                        return;
                    }
                }
                else
                {
                    var missingLoto = project.RequiredAdjacentLotoUnitIds
                        .Where(id => turbineLookup.TryGetValue(id, out var t) && !IsTurbineReadyForLotoCrew(t))
                        .ToList();
                    if (missingLoto.Count > 0)
                    {
                        project = project with { GateBlockedReason = "Adjacent work-zone LOTO clearance is not verified during lift." };
                        return;
                    }
                }
                string projId = project.ProjectId;
                int craneIdx = cranes.FindIndex(c => string.Equals(c.WorkOrderId, projId, StringComparison.OrdinalIgnoreCase));
                if (craneIdx >= 0 && cranes[craneIdx].Status == CraneBookingStatus.MOBILIZING)
                {
                    project = project with { GateBlockedReason = $"Awaiting {cranes[craneIdx].AssetLabel} mobilization." };
                    return;
                }

                if (!weather.CraneMobilizationAllowed)
                {
                    project = project with { GateBlockedReason = $"Heavy lift wind hold ({weather.FreeStreamWindSpeedMps:F1} m/s). Crane on weather standby." };
                    return;
                }

                if (craneIdx >= 0)
                {
                    cranes[craneIdx] = cranes[craneIdx] with { Status = CraneBookingStatus.LIFTING };
                }

                int rem = Math.Max(0, project.StageTicksRemaining - 1);
                if (rem > 0)
                {
                    project = project with { StageTicksRemaining = rem, GateBlockedReason = null };
                    return;
                }

                // Evaluate actual isolation state BEFORE setting Stage 4 GateBlockedReason or emitting EXP-103 (Playtest #18).
                bool stage4OutageBlocked = false;
                if (project.RequiresFullFarmOutage && turbines.Count > 0)
                {
                    var subCheck = electricalAssets.FirstOrDefault(a => string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase));
                    bool subIsolatedNow = subCheck is not null && !subCheck.BreakerClosed;
                    bool allParkedNow = turbines.All(IsTurbineSafelyParked);
                    stage4OutageBlocked = !(subIsolatedNow || allParkedNow);
                }

                project = project with
                {
                    Stage = ConstructionStage.ELECTRICAL_TIE_IN,
                    StageTicksRemaining = 3,
                    GateBlockedReason = stage4OutageBlocked
                        ? "Full-plant electrical isolation not active (SUB-001 POI breaker closed and turbines energized)."
                        : null
                };
                emitted.Add(new EventEnvelope(
                    EventId: $"exp-s4-{project.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: project.TurbineId,
                    EventType: "CONSTRUCTION_STAGE_ADVANCED",
                    Severity: stage4OutageBlocked ? AlarmSeverity.WARNING : AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "EXP-103",
                    Summary: $"{project.TurbineId}: Stage 4/4: Electrical Tie-In & Commissioning ready on {project.FeederId}." +
                        (stage4OutageBlocked
                            ? " Awaiting SUB-001 POI isolation or parked fleet."
                            : " Site isolation verified; tie-in & commissioning initiated.")));
                return;
            }

            case ConstructionStage.ELECTRICAL_TIE_IN:
            {
                if (project.RequiresFullFarmOutage && turbines.Count > 0)
                {
                    var sub = electricalAssets.FirstOrDefault(a => string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase));
                    bool subIsolated = sub is not null && !sub.BreakerClosed;
                    bool allParked = turbines.All(IsTurbineSafelyParked);
                    if (!subIsolated && !allParked)
                    {
                        project = project with { GateBlockedReason = "Full-plant de-energization clearance is not verified." };
                        return;
                    }
                }

                int rem = Math.Max(0, project.StageTicksRemaining - 1);
                if (rem > 0)
                {
                    project = project with { StageTicksRemaining = rem, GateBlockedReason = null };
                    return;
                }

                bool isBearingProj = project.ProjectKind is ConstructionProjectKind.REPLACE_MAIN_BEARING
                    or ConstructionProjectKind.REPLACE_PITCH_BEARING
                    or ConstructionProjectKind.REPLACE_YAW_BEARING;
                if (isBearingProj)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"exp-brg-{project.TurbineId}-t{tick}",
                        Tick: tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: project.TurbineId,
                        EventType: "TURBINE_BEARING_REPLACED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "EXP-105",
                        Summary: $"{project.TurbineId}: Major bearing replacement complete ({project.ProjectKind}). Crew demobilizing.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "Capital Crane & Bearing Replacement Team",
                            ["turbineId"] = project.TurbineId,
                            ["bearingKind"] = project.ProjectKind.ToString()
                        }));
                }
                else
                {
                    bool isRepower = project.ProjectKind == ConstructionProjectKind.REPOWER_EXISTING;
                    emitted.Add(new EventEnvelope(
                        EventId: $"exp-comm-{project.TurbineId}-t{tick}",
                        Tick: tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: project.TurbineId,
                        EventType: isRepower ? "TURBINE_REPOWERED" : "TURBINE_COMMISSIONED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "EXP-104",
                        Summary: isRepower
                            ? $"{project.TurbineId} repowering ({project.ModelId}) has been commissioned and is ready for service."
                            : $"{project.TurbineId} has been commissioned and is ready for service.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "Capital Expansion & Commissioning Team",
                            ["turbineId"] = project.TurbineId,
                            ["modelId"] = project.ModelId,
                            ["previousModelId"] = project.PreviousModelId ?? string.Empty,
                            ["salvageCreditUsd"] = project.SalvageCreditUsd.ToString(CultureInfo.InvariantCulture),
                            ["feederId"] = project.FeederId,
                            ["posX"] = project.Position.XM.ToString(CultureInfo.InvariantCulture),
                            ["posY"] = project.Position.YM.ToString(CultureInfo.InvariantCulture)
                        }));
                }

                // Enter DEMOBILIZING phase so crew and heavy crane clear safely before releasing crane & allowing LOTO removal (Playtest #19).
                project = project with
                {
                    Stage = ConstructionStage.DEMOBILIZING,
                    StageTicksRemaining = ConstructionDemobTicks,
                    GateBlockedReason = null
                };
                return;
            }

            case ConstructionStage.DEMOBILIZING:
            {
                int rem = Math.Max(0, project.StageTicksRemaining - 1);
                if (rem > 0)
                {
                    project = project with { StageTicksRemaining = rem, GateBlockedReason = null };
                    return;
                }

                // Release construction crane with LOG-105 notice (Playtest #20).
                for (int ci = 0; ci < cranes.Count; ci++)
                {
                    if (string.Equals(cranes[ci].WorkOrderId, project.ProjectId, StringComparison.OrdinalIgnoreCase)
                        && cranes[ci].Status != CraneBookingStatus.RELEASED)
                    {
                        var rel = cranes[ci];
                        cranes[ci] = rel with { Status = CraneBookingStatus.RELEASED, MobilizationTicksRemaining = 0 };
                        emitted.Add(new EventEnvelope(
                            EventId: $"log-crn-rel-{rel.BookingId}-t{tick}",
                            Tick: tick,
                            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                            TargetEntityId: rel.TargetEntityId,
                            EventType: EventTypes.CraneReleased,
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "LOG-105",
                            Summary: $"{rel.TargetEntityId}: {rel.AssetLabel} released from {rel.WorkOrderId} (accrued standby: ${rel.AccruedStandbyFeesUsd:N0}).",
                            Metadata: new Dictionary<string, string>
                            {
                                ["sensorSource"] = "Supply-Chain & Crane Logistics Desk",
                                ["workOrderId"] = rel.WorkOrderId,
                                ["bookingId"] = rel.BookingId
                            }));
                    }
                }

                emitted.Add(new EventEnvelope(
                    EventId: $"loto-clear-const-{project.ProjectId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: project.TurbineId,
                    EventType: "WORK_ORDER_CREW_CLEAR",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "LOTO-102",
                    Summary: $"{project.TurbineId}: Construction crew and crane clear after demobilization. Work order closed.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["workOrderId"] = project.ProjectId,
                        ["sensorSource"] = "Capital Expansion & Commissioning Team"
                    }));

                project = null;
                return;
            }
        }
    }

    private static void AdvanceSubstationUpgrade(
        ref SubstationUpgradeProjectRecord? upgrade,
        IReadOnlyList<ElectricalAssetState> electricalAssets,
        int mapMaxPads,
        int? startingTurbineCount,
        int stepMinutes,
        long tick,
        List<EventEnvelope> emitted,
        ref int effectiveMaxPlantCrews)
    {
        if (upgrade is null) return;

        if (upgrade.IsDemobilizing)
        {
            int demobRem = Math.Max(0, upgrade.TicksRemaining - Math.Max(1, stepMinutes));
            if (demobRem > 0)
            {
                upgrade = upgrade with { TicksRemaining = demobRem, GateBlockedReason = null };
                return;
            }
            var demobDone = upgrade;
            upgrade = null;
            emitted.Add(new EventEnvelope(
                EventId: $"loto-clear-sub-{demobDone.UpgradeId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: "SUB-001",
                EventType: "WORK_ORDER_CREW_CLEAR",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "LOTO-102",
                Summary: $"SUB-001: HV substation contractor crew clear after demobilization (Tier {demobDone.TargetTier}). Work order closed.",
                Metadata: new Dictionary<string, string>
                {
                    ["workOrderId"] = demobDone.UpgradeId,
                    ["sensorSource"] = "Capital Expansion & HV Switchyard Engineering"
                }));
            return;
        }

        var sub = electricalAssets.FirstOrDefault(a => string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase));
        bool subLotoReady = sub is not null && !sub.BreakerClosed && sub.LotoLocked;
        if (upgrade.RequiresFullSubstationLoto && !subLotoReady)
        {
            upgrade = upgrade with { GateBlockedReason = "Required LOTO safety clearance is not verified." };
            return;
        }

        int rem = Math.Max(0, upgrade.TicksRemaining - Math.Max(1, stepMinutes));
        if (rem > 0)
        {
            upgrade = upgrade with { TicksRemaining = rem, GateBlockedReason = null };
            return;
        }

        int newTier = upgrade.TargetTier;
        int newMaxCrews = ExpansionPricingPolicy.GetMaxHireablePlantCrewsForTier(newTier, mapMaxPads);
        int newMaxTurbines = ExpansionPricingPolicy.GetMaxTurbinesForTier(newTier, mapMaxPads, startingTurbineCount);
        var (_, newMaxBessMwh, _) = ExpansionPricingPolicy.GetMaxBessCeilingsForTier(newTier, mapMaxPads);
        effectiveMaxPlantCrews = Math.Max(effectiveMaxPlantCrews, newMaxCrews);

        emitted.Add(new EventEnvelope(
            EventId: $"exp-sub-done-t{newTier}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "SUB-001",
            EventType: "SUBSTATION_UPGRADED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "EXP-111",
            Summary: newTier == 1
                ? $"SUB-001: Tier 1 Substation installed by contractor. Crew demobilizing. Capacity: {newMaxTurbines} turbines, {newMaxCrews} plant crews, {newMaxBessMwh:F0} MWh BESS."
                : $"SUB-001: Substation upgraded to Tier {newTier}. Crew demobilizing. Capacity: {newMaxTurbines} turbines, {newMaxCrews} plant crews, {newMaxBessMwh:F0} MWh BESS.",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Capital Expansion & HV Switchyard Engineering",
                ["newTier"] = newTier.ToString(CultureInfo.InvariantCulture),
                ["maxPlantCrews"] = newMaxCrews.ToString(CultureInfo.InvariantCulture)
            }));

        upgrade = upgrade with
        {
            IsDemobilizing = true,
            TicksRemaining = ConstructionDemobTicks,
            GateBlockedReason = null
        };
    }

    private static WorkOrderStatus ClassifyGateStatus(string? gateReason)
    {
        if (string.IsNullOrWhiteSpace(gateReason)) return WorkOrderStatus.IN_PROGRESS;
        if (gateReason.Contains("wind", StringComparison.OrdinalIgnoreCase) || gateReason.Contains("weather", StringComparison.OrdinalIgnoreCase))
        {
            return WorkOrderStatus.WAITING_WEATHER_GATE;
        }
        if (gateReason.Contains("mobiliz", StringComparison.OrdinalIgnoreCase) || gateReason.Contains("crane", StringComparison.OrdinalIgnoreCase))
        {
            return WorkOrderStatus.WAITING_PARTS_OR_CRANE;
        }
        return WorkOrderStatus.WAITING_OFFLINE_WINDOW;
    }

    private static void SyncCapitalExpansionWorkOrders(
        List<WorkOrderRecord> orders,
        ConstructionProjectRecord? activeConstruction,
        SubstationUpgradeProjectRecord? activeSubstationUpgrade,
        BessConstructionProjectRecord? activeBessConstruction,
        PlantBessGridState plant,
        IReadOnlyList<ElectricalAssetState> electricalAssets,
        bool plantEmergencyActive = false)
    {
        var sub = electricalAssets.FirstOrDefault(a => string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase));
        bool subLotoReady = sub is not null && !sub.BreakerClosed && sub.LotoLocked;
        var (bessSocReady, bessLotoReady, bessGateReason) = EvaluateBessConstructionGates(plant, electricalAssets);
        bool bessGatesReady = bessSocReady && bessLotoReady;

        for (int i = 0; i < orders.Count; i++)
        {
            var wo = orders[i];
            if (!wo.IsCapitalExpansion || wo.Status is WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED)
            {
                continue;
            }

            if (plantEmergencyActive)
            {
                if (wo.Status != WorkOrderStatus.EMERGENCY_HOLD)
                {
                    orders[i] = wo with
                    {
                        Status = WorkOrderStatus.EMERGENCY_HOLD,
                        StatusReasonCode = WorkOrderStatusReason.CONTRACTOR_SHELTER_IN_PLACE,
                        StatusReasonMetric = null
                    };
                }
                continue;
            }

            string projId = wo.ExpansionProjectId ?? wo.ParentWorkOrderId ?? wo.WorkOrderId;
            if (projId.StartsWith("CONSTR-", StringComparison.OrdinalIgnoreCase))
            {
                if (activeConstruction is null || !string.Equals(activeConstruction.ProjectId, projId, StringComparison.OrdinalIgnoreCase))
                {
                    orders[i] = wo with { Status = WorkOrderStatus.COMPLETED, RemainingWorkTicks = 0, GateBlockedReason = null };
                    continue;
                }

                if (activeConstruction.Stage == ConstructionStage.DEMOBILIZING)
                {
                    orders[i] = wo.IsMasterWorkOrder
                        ? wo with
                        {
                            Status = WorkOrderStatus.DEMOBILIZING,
                            StatusReasonCode = WorkOrderStatusReason.NONE,
                            RemainingWorkTicks = activeConstruction.StageTicksRemaining,
                            PhaseIndex = 4,
                            DisplayTitle = $"Commissioned {activeConstruction.TurbineId} | Demobilizing Crew & Crane",
                            GateBlockedReason = null
                        }
                        : wo with
                        {
                            Status = wo.PhaseIndex == 4 ? WorkOrderStatus.DEMOBILIZING : WorkOrderStatus.COMPLETED,
                            StatusReasonCode = WorkOrderStatusReason.NONE,
                            RemainingWorkTicks = wo.PhaseIndex == 4 ? activeConstruction.StageTicksRemaining : 0,
                            GateBlockedReason = null
                        };
                    continue;
                }

                int activePhase = activeConstruction.Stage switch
                {
                    ConstructionStage.FOUNDATION_STAGING => 1,
                    ConstructionStage.CRANE_TRANSIT => 2,
                    ConstructionStage.TOWER_ERECTION => 3,
                    ConstructionStage.ELECTRICAL_TIE_IN => 4,
                    _ => 5
                };
                int remainingTotal = activePhase switch
                {
                    1 => activeConstruction.StageTicksRemaining + 13,
                    2 => activeConstruction.StageTicksRemaining + 9,
                    3 => activeConstruction.StageTicksRemaining + 3,
                    4 => activeConstruction.StageTicksRemaining,
                    _ => 0
                };
                WorkOrderStatus activeStatus = ClassifyGateStatus(activeConstruction.GateBlockedReason);
                WorkOrderStatusReason activeReason = activeStatus == WorkOrderStatus.WAITING_OFFLINE_WINDOW
                    ? activeConstruction.Stage switch
                    {
                        ConstructionStage.FOUNDATION_STAGING => WorkOrderStatusReason.AWAITING_ADJACENT_LOTO,
                        ConstructionStage.CRANE_TRANSIT => WorkOrderStatusReason.AWAITING_CORRIDOR_CLEAR,
                        ConstructionStage.TOWER_ERECTION => activeConstruction.ProjectKind != ConstructionProjectKind.NEW_PAD
                            && activeConstruction.GateBlockedReason?.StartsWith("Target", StringComparison.Ordinal) == true
                            ? WorkOrderStatusReason.AWAITING_LOTO_CLEARANCE
                            : WorkOrderStatusReason.AWAITING_ADJACENT_LOTO,
                        ConstructionStage.ELECTRICAL_TIE_IN => activeConstruction.RequiresFullFarmOutage
                            ? WorkOrderStatusReason.AWAITING_PLANT_OUTAGE
                            : WorkOrderStatusReason.AWAITING_LOTO_CLEARANCE,
                        _ => WorkOrderStatusReason.AWAITING_LOTO_CLEARANCE
                    }
                    : WorkOrderStatusReason.NONE;

                if (wo.IsMasterWorkOrder)
                {
                    string masterVerb = activeConstruction.ProjectKind == ConstructionProjectKind.REPOWER_EXISTING
                        ? $"Repower {activeConstruction.TurbineId} ({activeConstruction.PreviousModelId ?? "unit"} -> {activeConstruction.ModelId})"
                        : $"Build {activeConstruction.TurbineId} ({activeConstruction.ModelId}, Pad #{activeConstruction.PadIndex})";
                    orders[i] = wo with
                    {
                        Status = activeStatus,
                        StatusReasonCode = activeReason,
                        RemainingWorkTicks = remainingTotal,
                        PhaseIndex = Math.Min(4, activePhase),
                        DisplayTitle = $"{masterVerb} | Stage {Math.Min(4, activePhase)}/4 ({activeConstruction.Stage})",
                        GateBlockedReason = activeConstruction.GateBlockedReason
                    };
                }
                else if (wo.PhaseIndex is int pIdx)
                {
                    if (pIdx < activePhase)
                    {
                        orders[i] = wo with { Status = WorkOrderStatus.COMPLETED, StatusReasonCode = WorkOrderStatusReason.NONE, RemainingWorkTicks = 0, GateBlockedReason = null };
                    }
                    else if (pIdx == activePhase)
                    {
                        orders[i] = wo with
                        {
                            Status = activeStatus,
                            StatusReasonCode = activeReason,
                            RemainingWorkTicks = activeConstruction.StageTicksRemaining,
                            GateBlockedReason = activeConstruction.GateBlockedReason
                        };
                    }
                    else
                    {
                        orders[i] = wo with
                        {
                            Status = WorkOrderStatus.QUEUED,
                            StatusReasonCode = WorkOrderStatusReason.WAITING_PRIOR_PHASE,
                            GateBlockedReason = $"Queued: waiting for Phase {pIdx - 1}/4 to complete."
                        };
                    }
                }
            }
            else if (projId.StartsWith("SUB-UPG-", StringComparison.OrdinalIgnoreCase))
            {
                if (activeSubstationUpgrade is null || !string.Equals(activeSubstationUpgrade.UpgradeId, projId, StringComparison.OrdinalIgnoreCase))
                {
                    orders[i] = wo with { Status = WorkOrderStatus.COMPLETED, StatusReasonCode = WorkOrderStatusReason.NONE, RemainingWorkTicks = 0, GateBlockedReason = null };
                    continue;
                }

                if (activeSubstationUpgrade.IsDemobilizing)
                {
                    orders[i] = wo.IsMasterWorkOrder
                        ? wo with
                        {
                            Status = WorkOrderStatus.DEMOBILIZING,
                            StatusReasonCode = WorkOrderStatusReason.NONE,
                            RemainingWorkTicks = activeSubstationUpgrade.TicksRemaining,
                            DisplayTitle = $"Substation Tier {activeSubstationUpgrade.TargetTier} (SUB-001) | Demobilizing",
                            GateBlockedReason = null
                        }
                        : wo with
                        {
                            Status = wo.PhaseIndex == 2 ? WorkOrderStatus.DEMOBILIZING : WorkOrderStatus.COMPLETED,
                            StatusReasonCode = WorkOrderStatusReason.NONE,
                            RemainingWorkTicks = wo.PhaseIndex == 2 ? activeSubstationUpgrade.TicksRemaining : 0,
                            GateBlockedReason = null
                        };
                    continue;
                }

                if (!activeSubstationUpgrade.RequiresFullSubstationLoto)
                {
                    // Greenfield Tier 1 build (no LOTO gate): Phase 1/2 Site Prep & Grounding -> Phase 2/2 Transformer & Commissioning.
                    int totalTicks = Math.Max(2, ExpansionPricingPolicy.GetSubstationUpgradeDurationTicks(activeSubstationUpgrade.TargetTier));
                    int p2Ticks = totalTicks - (totalTicks / 2);
                    bool inPhase1 = activeSubstationUpgrade.TicksRemaining > p2Ticks;
                    int gfPhase = inPhase1 ? 1 : 2;
                    int p1Rem = Math.Max(0, activeSubstationUpgrade.TicksRemaining - p2Ticks);
                    int p2Rem = Math.Min(p2Ticks, activeSubstationUpgrade.TicksRemaining);

                    if (wo.IsMasterWorkOrder)
                    {
                        orders[i] = wo with
                        {
                            Status = WorkOrderStatus.IN_PROGRESS,
                            StatusReasonCode = WorkOrderStatusReason.NONE,
                            RemainingWorkTicks = activeSubstationUpgrade.TicksRemaining,
                            PhaseIndex = gfPhase,
                            DisplayTitle = inPhase1
                                ? $"Build Tier {activeSubstationUpgrade.TargetTier} Substation (SUB-001) | Phase 1/2 (Site Prep & Grounding)"
                                : $"Build Tier {activeSubstationUpgrade.TargetTier} Substation (SUB-001) | Phase 2/2 (Transformer & Commissioning)",
                            GateBlockedReason = null
                        };
                    }
                    else if (wo.PhaseIndex == 1)
                    {
                        orders[i] = inPhase1
                            ? wo with { Status = WorkOrderStatus.IN_PROGRESS, StatusReasonCode = WorkOrderStatusReason.NONE, RemainingWorkTicks = p1Rem, GateBlockedReason = null }
                            : wo with { Status = WorkOrderStatus.COMPLETED, StatusReasonCode = WorkOrderStatusReason.NONE, RemainingWorkTicks = 0, GateBlockedReason = null };
                    }
                    else if (wo.PhaseIndex == 2)
                    {
                        orders[i] = inPhase1
                            ? wo with { Status = WorkOrderStatus.QUEUED, StatusReasonCode = WorkOrderStatusReason.WAITING_PRIOR_PHASE, RemainingWorkTicks = p2Ticks, GateBlockedReason = "Queued: waiting for Phase 1/2 site prep & grounding to complete." }
                            : wo with { Status = WorkOrderStatus.IN_PROGRESS, StatusReasonCode = WorkOrderStatusReason.NONE, RemainingWorkTicks = p2Rem, GateBlockedReason = null };
                    }
                    continue;
                }

                int activePhase = subLotoReady ? 2 : 1;
                WorkOrderStatus activeStatus = subLotoReady ? WorkOrderStatus.IN_PROGRESS : WorkOrderStatus.WAITING_OFFLINE_WINDOW;
                WorkOrderStatusReason subReason = subLotoReady ? WorkOrderStatusReason.NONE : WorkOrderStatusReason.AWAITING_LOTO_CLEARANCE;

                if (wo.IsMasterWorkOrder)
                {
                    orders[i] = wo with
                    {
                        Status = activeStatus,
                        StatusReasonCode = subReason,
                        RemainingWorkTicks = activeSubstationUpgrade.TicksRemaining,
                        PhaseIndex = activePhase,
                        DisplayTitle = subLotoReady
                            ? $"Substation Tier {activeSubstationUpgrade.TargetTier} Upgrade (SUB-001) | Stage 2/2 (In Progress)"
                            : $"Substation Tier {activeSubstationUpgrade.TargetTier} Upgrade (SUB-001) | Stage 1/2 (Awaiting SUB-001 LOTO)",
                        GateBlockedReason = activeSubstationUpgrade.GateBlockedReason
                    };
                }
                else if (wo.PhaseIndex == 1)
                {
                    orders[i] = subLotoReady
                        ? wo with { Status = WorkOrderStatus.COMPLETED, StatusReasonCode = WorkOrderStatusReason.NONE, RemainingWorkTicks = 0, GateBlockedReason = null }
                        : wo with { Status = WorkOrderStatus.WAITING_OFFLINE_WINDOW, StatusReasonCode = subReason, RemainingWorkTicks = 1, GateBlockedReason = activeSubstationUpgrade.GateBlockedReason };
                }
                else if (wo.PhaseIndex == 2)
                {
                    orders[i] = subLotoReady
                        ? wo with { Status = WorkOrderStatus.IN_PROGRESS, StatusReasonCode = WorkOrderStatusReason.NONE, RemainingWorkTicks = activeSubstationUpgrade.TicksRemaining, GateBlockedReason = null }
                        : wo with { Status = WorkOrderStatus.QUEUED, StatusReasonCode = WorkOrderStatusReason.WAITING_PRIOR_PHASE, RemainingWorkTicks = activeSubstationUpgrade.TicksRemaining, GateBlockedReason = "Queued: waiting for Phase 1/2 LOTO safety clearance." };
                }
            }
            else if (projId.StartsWith("BESS-BUILD-", StringComparison.OrdinalIgnoreCase))
            {
                if (activeBessConstruction is null || !string.Equals(activeBessConstruction.ProjectId, projId, StringComparison.OrdinalIgnoreCase))
                {
                    orders[i] = wo with { Status = WorkOrderStatus.COMPLETED, StatusReasonCode = WorkOrderStatusReason.NONE, RemainingWorkTicks = 0, GateBlockedReason = null };
                    continue;
                }

                if (activeBessConstruction.IsDemobilizing)
                {
                    orders[i] = wo.IsMasterWorkOrder
                        ? wo with
                        {
                            Status = WorkOrderStatus.DEMOBILIZING,
                            StatusReasonCode = WorkOrderStatusReason.NONE,
                            RemainingWorkTicks = activeBessConstruction.TicksRemaining,
                            DisplayTitle = $"Build BESS Rack {activeBessConstruction.TargetRackId} | Demobilizing",
                            GateBlockedReason = null
                        }
                        : wo with
                        {
                            Status = wo.PhaseIndex == 2 ? WorkOrderStatus.DEMOBILIZING : WorkOrderStatus.COMPLETED,
                            StatusReasonCode = WorkOrderStatusReason.NONE,
                            RemainingWorkTicks = wo.PhaseIndex == 2 ? activeBessConstruction.TicksRemaining : 0,
                            GateBlockedReason = null
                        };
                    continue;
                }

                int activePhase = bessGatesReady ? 2 : 1;
                WorkOrderStatus activeStatus = bessGatesReady ? WorkOrderStatus.IN_PROGRESS : WorkOrderStatus.WAITING_OFFLINE_WINDOW;
                WorkOrderStatusReason bessReason = bessGatesReady
                    ? WorkOrderStatusReason.NONE
                    : (!bessSocReady && !bessLotoReady
                        ? WorkOrderStatusReason.AWAITING_BESS_SAFETY_GATE
                        : (!bessSocReady ? WorkOrderStatusReason.AWAITING_BESS_SOC_LIMIT : WorkOrderStatusReason.AWAITING_LOTO_CLEARANCE));

                if (wo.IsMasterWorkOrder)
                {
                    orders[i] = wo with
                    {
                        Status = activeStatus,
                        StatusReasonCode = bessReason,
                        RemainingWorkTicks = activeBessConstruction.TicksRemaining,
                        PhaseIndex = activePhase,
                        DisplayTitle = bessGatesReady
                            ? $"Build BESS Rack {activeBessConstruction.TargetRackId} ({activeBessConstruction.NominalCapacityKwh:N0} kWh / {activeBessConstruction.NominalPowerMw:F2} MW) | Stage 2/2 (In Progress)"
                            : $"Build BESS Rack {activeBessConstruction.TargetRackId} ({activeBessConstruction.NominalCapacityKwh:N0} kWh / {activeBessConstruction.NominalPowerMw:F2} MW) | Stage 1/2 (Safety Gate Hold)",
                        GateBlockedReason = activeBessConstruction.GateBlockedReason ?? bessGateReason
                    };
                }
                else if (wo.PhaseIndex == 1)
                {
                    orders[i] = bessGatesReady
                        ? wo with { Status = WorkOrderStatus.COMPLETED, StatusReasonCode = WorkOrderStatusReason.NONE, RemainingWorkTicks = 0, GateBlockedReason = null }
                        : wo with { Status = WorkOrderStatus.WAITING_OFFLINE_WINDOW, StatusReasonCode = bessReason, RemainingWorkTicks = 1, GateBlockedReason = activeBessConstruction.GateBlockedReason ?? bessGateReason };
                }
                else if (wo.PhaseIndex == 2)
                {
                    orders[i] = bessGatesReady
                        ? wo with { Status = WorkOrderStatus.IN_PROGRESS, StatusReasonCode = WorkOrderStatusReason.NONE, RemainingWorkTicks = activeBessConstruction.TicksRemaining, GateBlockedReason = null }
                        : wo with { Status = WorkOrderStatus.QUEUED, StatusReasonCode = WorkOrderStatusReason.WAITING_PRIOR_PHASE, RemainingWorkTicks = activeBessConstruction.TicksRemaining, GateBlockedReason = "Queued: waiting for Phase 1/2 <=45% SoC & LOTO safety clearance." };
                }
            }
        }
    }
}
