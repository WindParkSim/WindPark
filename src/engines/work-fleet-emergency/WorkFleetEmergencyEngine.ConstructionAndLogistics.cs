using System.Globalization;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.WorkFleetEmergency;

public sealed partial class WorkFleetEmergencyEngine
{
    private static void AdvanceLogisticsAndCranes(
        List<PartsShipmentRecord> shipments,
        List<CraneBookingRecord> cranes,
        IReadOnlyList<WorkOrderRecord> orders,
        WeatherSiteState weather,
        int stepMinutes,
        long tick,
        List<EventEnvelope> emitted,
        double craneStandbyScale = 1.0)
    {
        for (int i = 0; i < shipments.Count; i++)
        {
            var s = shipments[i];
            if (s.Arrived) continue;

            var wo = orders.FirstOrDefault(o => string.Equals(o.WorkOrderId, s.WorkOrderId, StringComparison.OrdinalIgnoreCase));
            if (wo is not null && wo.Status is WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED)
            {
                shipments[i] = s with { DeliveryTicksRemaining = 0, Arrived = true };
                continue;
            }

            int nextTicks = Math.Max(0, s.DeliveryTicksRemaining - stepMinutes);
            bool arrivedNow = nextTicks <= 0;
            shipments[i] = s with { DeliveryTicksRemaining = nextTicks, Arrived = arrivedNow };

            if (arrivedNow)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"log-arr-{s.ShipmentId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: s.TargetEntityId,
                    EventType: "PARTS_SHIPMENT_ARRIVED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "LOG-101",
                    Summary: $"{s.TargetEntityId}: Major component delivered on site: {s.ComponentName} ({s.WorkOrderId}).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Supply-Chain & Crane Logistics Desk",
                        ["workOrderId"] = s.WorkOrderId,
                        ["shipmentId"] = s.ShipmentId
                    }));
            }
        }

        for (int i = 0; i < cranes.Count; i++)
        {
            var c = cranes[i];
            if (c.Status == CraneBookingStatus.RELEASED) continue;

            bool isConstructionBooking = c.WorkOrderId.StartsWith("CONSTR-", StringComparison.OrdinalIgnoreCase);
            var wo = isConstructionBooking
                ? null
                : orders.FirstOrDefault(o => string.Equals(o.WorkOrderId, c.WorkOrderId, StringComparison.OrdinalIgnoreCase));

            if (!isConstructionBooking
                && (wo is null || wo.Status is WorkOrderStatus.DEMOBILIZING or WorkOrderStatus.RETURNING or WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED))
            {
                cranes[i] = c with { Status = CraneBookingStatus.RELEASED, MobilizationTicksRemaining = 0 };
                continue;
            }

            if (c.Status == CraneBookingStatus.MOBILIZING)
            {
                int nextMob = Math.Max(0, c.MobilizationTicksRemaining - stepMinutes);
                if (nextMob > 0)
                {
                    cranes[i] = c with { MobilizationTicksRemaining = nextMob };
                    continue;
                }

                var arrivedStatus = weather.CraneMobilizationAllowed
                    ? CraneBookingStatus.READY
                    : CraneBookingStatus.WEATHER_STANDBY;
                cranes[i] = c with { MobilizationTicksRemaining = 0, Status = arrivedStatus };

                emitted.Add(new EventEnvelope(
                    EventId: $"log-crn-mob-{c.BookingId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: c.TargetEntityId,
                    EventType: "CRANE_MOBILIZED_ON_SITE",
                    Severity: arrivedStatus == CraneBookingStatus.WEATHER_STANDBY ? AlarmSeverity.ADVISORY : AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: arrivedStatus == CraneBookingStatus.WEATHER_STANDBY ? "LOG-201" : "LOG-102",
                    Summary: arrivedStatus == CraneBookingStatus.WEATHER_STANDBY
                        ? $"{c.TargetEntityId}: {c.AssetLabel} mobilized ({c.WorkOrderId}). Held on WEATHER STANDBY (${c.DailyStandbyRateUsd:N0}/day) due to wind/wave limit."
                        : $"[{c.TargetEntityId}] {c.AssetLabel} mobilized and READY for lift ({c.WorkOrderId}).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Supply-Chain & Crane Logistics Desk",
                        ["workOrderId"] = c.WorkOrderId,
                        ["bookingId"] = c.BookingId
                    }));
                continue;
            }

            // Mobilized on site: check wind/wave crane gate!
            if (!weather.CraneMobilizationAllowed)
            {
                bool enteringStandby = c.Status != CraneBookingStatus.WEATHER_STANDBY;
                double tickStandbyFee = Math.Round(c.DailyStandbyRateUsd * Math.Clamp(craneStandbyScale, 0.5, 1.0) * (stepMinutes / 1440.0), 2);
                double nextAccrued = Math.Round(c.AccruedStandbyFeesUsd + tickStandbyFee, 2);
                cranes[i] = c with
                {
                    Status = CraneBookingStatus.WEATHER_STANDBY,
                    AccruedStandbyFeesUsd = nextAccrued
                };

                if (tickStandbyFee > 0.0)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"log-crn-fee-{c.BookingId}-t{tick}",
                        Tick: tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: c.TargetEntityId,
                        EventType: "CRANE_STANDBY_FEE",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                        AlarmCode: null,
                        Summary: $"{c.TargetEntityId}: {c.AssetLabel} weather-standby fee accrued (${tickStandbyFee:N2}).",
                        Metadata: new Dictionary<string, string>
                        {
                            ["bookingId"] = c.BookingId,
                            ["workOrderId"] = c.WorkOrderId,
                            ["costUsd"] = tickStandbyFee.ToString(CultureInfo.InvariantCulture)
                        }));
                }

                if (enteringStandby)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"log-crn-stby-{c.BookingId}-t{tick}",
                        Tick: tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: c.TargetEntityId,
                        EventType: "CRANE_WEATHER_STANDBY",
                        Severity: AlarmSeverity.ADVISORY,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "LOG-201",
                        Summary: $"{c.TargetEntityId}: {c.AssetLabel} placed on WEATHER STANDBY (${c.DailyStandbyRateUsd:N0}/day). Wind {weather.FreeStreamWindSpeedMps:F1} m/s exceeds lift limit.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "Supply-Chain & Crane Logistics Desk",
                            ["workOrderId"] = c.WorkOrderId,
                            ["bookingId"] = c.BookingId
                        }));
                }
            }
            else
            {
                bool wasStandby = c.Status == CraneBookingStatus.WEATHER_STANDBY;
                var nextStatus = wo is not null && wo.Status is WorkOrderStatus.IN_PROGRESS or WorkOrderStatus.LOTO_ISOLATION
                    ? CraneBookingStatus.LIFTING
                    : CraneBookingStatus.READY;
                cranes[i] = c with { Status = nextStatus };

                if (wasStandby)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"log-crn-clr-{c.BookingId}-t{tick}",
                        Tick: tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: c.TargetEntityId,
                        EventType: "CRANE_WEATHER_CLEAR",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "LOG-104",
                        Summary: $"{c.TargetEntityId}: Wind window clear. {c.AssetLabel} off weather standby and ready for lift (accrued standby: ${c.AccruedStandbyFeesUsd:N0}).",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "Supply-Chain & Crane Logistics Desk",
                            ["workOrderId"] = c.WorkOrderId,
                            ["bookingId"] = c.BookingId
                        }));
                }
            }
        }

        // Keep completed/released logistics history bounded to 20 entries so memory stays flat on multi-year runs.
        TrimLogisticsHistory(shipments, static s => s.Arrived, 20);
        TrimLogisticsHistory(cranes, static c => c.Status == CraneBookingStatus.RELEASED, 20);
    }

    private static void TrimLogisticsHistory<T>(List<T> items, Func<T, bool> isClosed, int maxClosed)
    {
        int closedCount = items.Count(isClosed);
        if (closedCount <= maxClosed) return;
        int toRemove = closedCount - maxClosed;
        for (int i = 0; i < items.Count && toRemove > 0; i++)
        {
            if (isClosed(items[i]))
            {
                items.RemoveAt(i);
                i--;
                toRemove--;
            }
        }
    }

    private void HandleOrderTurbineBearingReplacement(
        CommandEnvelope cmd,
        EngineTickInput input,
        SimulationWorldState world,
        WeatherSiteState weather,
        IReadOnlyList<TurbineUnitState> turbines,
        List<CraneBookingRecord> cranes,
        List<WorkOrderRecord> orders,
        List<EventEnvelope> emitted,
        ref ConstructionProjectRecord? activeConstruction)
    {
        if (activeConstruction is not null)
        {
            string busyMsg = "Major bearing crane project rejected: another turbine crane/construction project is already active.";
            emitted.Add(new EventEnvelope(
                EventId: $"exp-brg-busy-{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: cmd.TargetEntityId ?? "SITE",
                EventType: "CONSTRUCTION_PROJECT_REJECTED",
                Severity: AlarmSeverity.ADVISORY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-201",
                Summary: busyMsg));
            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.WORK_FLEET_EMERGENCY, cmd, ActuatorProgressState.REJECTED, busyMsg));
            return;
        }

        string targetId = (cmd.TargetEntityId ?? string.Empty).Trim().ToUpperInvariant();
        var unit = turbines.FirstOrDefault(t => string.Equals(t.TurbineId, targetId, StringComparison.OrdinalIgnoreCase));
        if (unit is null)
        {
            string missingMsg = $"Major bearing crane project rejected: target turbine '{targetId}' is not commissioned on site.";
            emitted.Add(new EventEnvelope(
                EventId: $"exp-brg-missing-{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: string.IsNullOrWhiteSpace(targetId) ? "SITE" : targetId,
                EventType: "CONSTRUCTION_PROJECT_REJECTED",
                Severity: AlarmSeverity.ADVISORY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-201",
                Summary: missingMsg));
            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.WORK_FLEET_EMERGENCY, cmd, ActuatorProgressState.REJECTED, missingMsg));
            return;
        }

        cmd.Payload.TryGetValue("bearingKind", out string? rawKind);
        string normalizedKind = (rawKind ?? string.Empty).Trim().ToUpperInvariant();
        ConstructionProjectKind kind;
        string catalogId;
        switch (normalizedKind)
        {
            case "REPLACE_PITCH_BEARING" or "TURB-BRG-PITCH" or "PITCH":
                kind = ConstructionProjectKind.REPLACE_PITCH_BEARING;
                catalogId = "TURB-BRG-PITCH";
                break;
            case "REPLACE_YAW_BEARING" or "TURB-BRG-YAW" or "YAW":
                kind = ConstructionProjectKind.REPLACE_YAW_BEARING;
                catalogId = "TURB-BRG-YAW";
                break;
            case "" or "REPLACE_MAIN_BEARING" or "TURB-BRG-MAIN" or "MAIN" or "MAIN_SHAFT":
                kind = ConstructionProjectKind.REPLACE_MAIN_BEARING;
                catalogId = "TURB-BRG-MAIN";
                break;
            default:
                string badKindMsg = $"{unit.TurbineId}: Major bearing crane project rejected: unrecognized bearing kind '{rawKind}'.";
                emitted.Add(new EventEnvelope(
                    EventId: $"exp-brg-kind-{unit.TurbineId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: unit.TurbineId,
                    EventType: "CONSTRUCTION_PROJECT_REJECTED",
                    Severity: AlarmSeverity.ADVISORY,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "EXP-201",
                    Summary: badKindMsg));
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.WORK_FLEET_EMERGENCY, cmd, ActuatorProgressState.REJECTED, badKindMsg));
                return;
        }

        var catalogItem = UpgradeCatalog.Find(catalogId);
        double capex = catalogItem is { CapexUsd: > 0.0 }
            ? catalogItem.CapexUsd
            : kind switch
            {
                ConstructionProjectKind.REPLACE_PITCH_BEARING => 185_000.0,
                ConstructionProjectKind.REPLACE_YAW_BEARING => 295_000.0,
                _ => 225_000.0
            };

        if (world.PlantBessGrid.CashBalanceUsd < capex)
        {
            string cashMsg = $"{unit.TurbineId}: {kind} rejected. Insufficient cash (${world.PlantBessGrid.CashBalanceUsd:N0} available; ${capex:N0} required).";
            emitted.Add(new EventEnvelope(
                EventId: $"exp-brg-nocash-{unit.TurbineId}-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: unit.TurbineId,
                EventType: "CONSTRUCTION_PROJECT_REJECTED",
                Severity: AlarmSeverity.ADVISORY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-201",
                Summary: cashMsg));
            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.WORK_FLEET_EMERGENCY, cmd, ActuatorProgressState.REJECTED, cashMsg));
            return;
        }

        bool isOffshore = weather.SiteAccessMode == SiteAccessMode.OFFSHORE;
        string projId = $"CONSTR-BRG-{unit.TurbineId}-T{input.Tick}";
        activeConstruction = new ConstructionProjectRecord(
            ProjectId: projId,
            PadIndex: 1,
            TurbineId: unit.TurbineId,
            ModelId: unit.ModelId,
            FeederId: unit.FeederId,
            Position: unit.Position,
            Stage: ConstructionStage.TOWER_ERECTION,
            StageTicksRemaining: 4,
            RequiredAdjacentLotoUnitIds: [unit.TurbineId],
            RequiredCorridorShutdownUnitIds: [],
            RequiresFullFarmOutage: false,
            CapexUsd: capex,
            GateBlockedReason: unit.LotoLocked ? null : "Target unit park + LOTO required before lift.",
            ProjectKind: kind);
        cranes.Add(new CraneBookingRecord(
            BookingId: $"CRN-BRG-{input.Tick}",
            WorkOrderId: projId,
            TargetEntityId: unit.TurbineId,
            AssetLabel: isOffshore ? "Jack-Up Vessel" : "Heavy Lift Crane",
            Status: CraneBookingStatus.MOBILIZING,
            MobilizationTicksRemaining: isOffshore ? 4 : 2,
            DailyStandbyRateUsd: isOffshore ? 95_000.0 : 28_000.0,
            AccruedStandbyFeesUsd: 0.0,
            IsOffshoreJackUp: isOffshore));

        string startSummary = $"{unit.TurbineId}: {kind} scheduled (${capex:N0}). {(isOffshore ? "Jack-up vessel" : "Heavy lift crane")} mobilizing; maintain park + LOTO clearance.";
        emitted.Add(new EventEnvelope(
            EventId: $"exp-brg-start-{unit.TurbineId}-t{input.Tick}",
            Tick: input.Tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: unit.TurbineId,
            EventType: "BEARING_REPLACEMENT_PROJECT_STARTED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "EXP-100",
            Summary: startSummary,
            Metadata: new Dictionary<string, string>
            {
                ["projectId"] = projId,
                ["bearingKind"] = kind.ToString(),
                ["costUsd"] = capex.ToString(CultureInfo.InvariantCulture)
            }));
        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.WORK_FLEET_EMERGENCY, cmd, ActuatorProgressState.COMPLETED, startSummary));
    }

    private void HandleOrderNewTurbine(
        CommandEnvelope cmd,
        EngineTickInput input,
        SimulationWorldState world,
        WeatherSiteState weather,
        IReadOnlyList<TurbineUnitState> turbines,
        List<CraneBookingRecord> cranes,
        List<WorkOrderRecord> orders,
        List<EventEnvelope> emitted,
        ref ConstructionProjectRecord? activeConstruction)
    {
        if (activeConstruction is not null)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-busy-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: activeConstruction.TurbineId,
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-201",
                Summary: $"SITE: Construction order rejected. Build active for {activeConstruction.TurbineId} ({activeConstruction.Stage})."));
            return;
        }

        if (_activeMap is null || _activeMap.ExpansionPads.Count == 0)
        {
            return;
        }

        var existingIds = turbines.Select(static t => t.TurbineId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var nextPad = _activeMap.ExpansionPads
            .OrderBy(static p => p.PadIndex)
            .FirstOrDefault(p => !existingIds.Contains(p.TurbineId));

        if (nextPad is null)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-full-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: "SITE",
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.ADVISORY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-202",
                Summary: $"SITE: Construction order rejected. All {_activeMap.MaxPads} engineered pads commissioned."));
            return;
        }

        int currentTier = world.PlantBessGrid.SubstationTier;
        int tierTurbineCap = ExpansionPricingPolicy.GetMaxTurbinesForTier(currentTier, _activeMap.MaxPads, _activeMap.StartingTurbineCount);
        int requiredTier = Math.Max(1, Math.Max(nextPad.SubstationTierRequired,
            ExpansionPricingPolicy.ResolveRequiredSubstationTierForPad(nextPad.PadIndex, _activeMap.MaxPads, _activeMap.StartingTurbineCount)));
        if (currentTier <= 0 || requiredTier > currentTier || turbines.Count >= tierTurbineCap)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-tier-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: "SUB-001",
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-203",
                Summary: currentTier <= 0
                    ? $"SITE: Construction order rejected. Substation Tier 1 not present for Pad #{nextPad.PadIndex} ({nextPad.TurbineId})."
                    : $"SITE: Construction order rejected. Pad #{nextPad.PadIndex} ({nextPad.TurbineId}) requires Substation Tier {Math.Max(requiredTier, currentTier + 1)} (current: Tier {currentTier}, cap {tierTurbineCap} turbines)."));
            return;
        }

        bool explicitModelRequested = cmd.Payload.TryGetValue("modelId", out string? rawMid) && !string.IsNullOrWhiteSpace(rawMid);
        string requestedModelId = explicitModelRequested
            ? rawMid!.Trim()
            : (_activeMap.AvailableTurbineModels.FirstOrDefault() ?? "geared-dfig-3mw");

        TurbineModelPreset? model = _turbineModels is not null && _turbineModels.TryGetValue(requestedModelId, out var foundModel)
            ? foundModel
            : (!explicitModelRequested ? _turbineModels?.Values.FirstOrDefault() : null);

        if (model is null)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-badmodel-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: nextPad.TurbineId,
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-203",
                Summary: $"SITE: Construction order rejected. Unknown turbine model '{requestedModelId}'."));
            return;
        }

        // BL-060: Enforce map siteAccessMode, rotor diameter cap, allowMegaTurbines, and Substation Tier (Tier 4 for Mega-Class).
        var (eligible, eligibilityBlock) = ExpansionPricingPolicy.CheckTurbineModelEligibility(model, _activeMap, currentTier);
        bool inMapCatalog = _activeMap.AvailableTurbineModels.Count == 0
            || _activeMap.AvailableTurbineModels.Any(m => string.Equals(m, model.ModelId, StringComparison.OrdinalIgnoreCase));
        if (!eligible || !inMapCatalog)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-modelgate-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: nextPad.TurbineId,
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-203",
                Summary: $"SITE: Construction order rejected for {model.DisplayName}. {eligibilityBlock ?? $"Model is not permitted on {_activeMap.DisplayName}."}"));
            return;
        }

        double capexUsd = ExpansionPricingPolicy.ComputeTurbineCapexUsd(model, _activeMap);

        if (world.PlantBessGrid.CashBalanceUsd < capexUsd)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-cash-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: nextPad.TurbineId,
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-204",
                Summary: $"SITE: Construction order rejected for {nextPad.TurbineId} ({requestedModelId}). Insufficient funds (Required: ${capexUsd:N0}. Available: ${world.PlantBessGrid.CashBalanceUsd:N0})."));
            return;
        }

        // Only require LOTO / corridor shutdown on turbines that already exist on the farm!
        var reqAdj = nextPad.AdjacentLotoUnitIds.Where(id => existingIds.Contains(id)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var reqCorr = nextPad.CraneCorridorUnitIds.Where(id => existingIds.Contains(id)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        string projectId = $"CONSTR-{nextPad.TurbineId}";

        var craneSpec = MajorComponentLogisticsCatalog.CreateConstructionCraneSpec(weather.SiteAccessMode, _activeMap.EconomyProfile.HeavyLiftCostMultiplier);
        cranes.Add(new CraneBookingRecord(
            BookingId: $"CRN-{projectId}",
            WorkOrderId: projectId,
            TargetEntityId: nextPad.TurbineId,
            AssetLabel: craneSpec.CraneAssetLabel,
            Status: CraneBookingStatus.MOBILIZING,
            MobilizationTicksRemaining: craneSpec.CraneMobilizationMinutes,
            DailyStandbyRateUsd: craneSpec.DailyStandbyRateUsd,
            AccruedStandbyFeesUsd: 0.0,
            IsOffshoreJackUp: weather.SiteAccessMode == SiteAccessMode.OFFSHORE));

        activeConstruction = new ConstructionProjectRecord(
            ProjectId: projectId,
            PadIndex: nextPad.PadIndex,
            TurbineId: nextPad.TurbineId,
            ModelId: model?.ModelId ?? requestedModelId,
            FeederId: nextPad.FeederId,
            Position: nextPad.Position,
            Stage: ConstructionStage.FOUNDATION_STAGING,
            StageTicksRemaining: 4,
            RequiredAdjacentLotoUnitIds: reqAdj,
            RequiredCorridorShutdownUnitIds: reqCorr,
            RequiresFullFarmOutage: existingIds.Count > 0,
            CapexUsd: capexUsd,
            GateBlockedReason: reqAdj.Count > 0 ? $"Awaiting Park + LOTO on adjacent units: {string.Join(", ", reqAdj)}" : null);

        // BL-050: Spawn live-updating Master Capital Work Order + 4 linked per-phase child Work Orders!
        string modelLabel = model?.DisplayName ?? requestedModelId;
        var padMeta = new Dictionary<string, string> { ["projectId"] = projectId };
        RegisterWorkOrder(
            orders,
            emitted,
            input.Tick,
            new WorkOrderRecord(
                WorkOrderId: projectId,
                TargetEntityId: nextPad.TurbineId,
                TargetSubsystem: WorkOrderSubsystem.CIVIL_ROAD_PAD,
                WorkType: WorkOrderType.MAJOR_COMPONENT_SWAP,
                SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
                Status: reqAdj.Count > 0 ? WorkOrderStatus.WAITING_OFFLINE_WINDOW : WorkOrderStatus.IN_PROGRESS,
                RequiresLoto: reqAdj.Count > 0 || existingIds.Count > 0,
                RemainingWorkTicks: 17,
                EstimatedCostUsd: capexUsd,
                ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
                Priority: DispatchPriority.NORMAL,
                DisplayTitle: $"Build {nextPad.TurbineId} ({modelLabel}, Pad #{nextPad.PadIndex}) | Stage 1/4",
                AssignedCrewName: "Capital Construction Contractor",
                BaseCostUsd: capexUsd,
                RequiresHeavyCrane: true,
                MajorComponentName: $"{modelLabel} Tower, Nacelle & Rotor Kit",
                TargetTier: DispatchTargetTier.ASSET_LOCATION,
                ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
                JobActionType: DispatchJobActionType.OVHL,
                IsMasterWorkOrder: true,
                IsCapitalExpansion: true,
                ExpansionProjectId: projectId,
                PhaseIndex: 1,
                PhaseTotalCount: 4,
                GateBlockedReason: activeConstruction.GateBlockedReason),
            sourceLabel: "Capital Expansion & Construction Desk",
            extraMetadata: padMeta);

        RegisterWorkOrder(
            orders,
            emitted,
            input.Tick,
            new WorkOrderRecord(
                WorkOrderId: $"{projectId}-P1",
                TargetEntityId: nextPad.TurbineId,
                TargetSubsystem: WorkOrderSubsystem.CIVIL_ROAD_PAD,
                WorkType: WorkOrderType.CIVIL_REPAIR,
                SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
                Status: reqAdj.Count > 0 ? WorkOrderStatus.WAITING_OFFLINE_WINDOW : WorkOrderStatus.IN_PROGRESS,
                RequiresLoto: reqAdj.Count > 0,
                RemainingWorkTicks: 4,
                EstimatedCostUsd: 0.0,
                ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
                Priority: DispatchPriority.NORMAL,
                DisplayTitle: $"Phase 1/4: Foundation Staging & Civil Prep (Pad #{nextPad.PadIndex})",
                AssignedCrewName: "Civil & Foundation Crew",
                TargetTier: DispatchTargetTier.ASSET_LOCATION,
                ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
                JobActionType: DispatchJobActionType.OVHL,
                IsCapitalExpansion: true,
                ParentWorkOrderId: projectId,
                ExpansionProjectId: projectId,
                PhaseIndex: 1,
                PhaseTotalCount: 4,
                GateBlockedReason: activeConstruction.GateBlockedReason),
            sourceLabel: "Capital Expansion & Construction Desk",
            extraMetadata: padMeta);

        RegisterWorkOrder(
            orders,
            emitted,
            input.Tick,
            new WorkOrderRecord(
                WorkOrderId: $"{projectId}-P2",
                TargetEntityId: nextPad.TurbineId,
                TargetSubsystem: WorkOrderSubsystem.CIVIL_ROAD_PAD,
                WorkType: WorkOrderType.CIVIL_REPAIR,
                SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
                Status: WorkOrderStatus.QUEUED,
                RequiresLoto: false,
                RemainingWorkTicks: 4,
                EstimatedCostUsd: 0.0,
                ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
                Priority: DispatchPriority.NORMAL,
                DisplayTitle: $"Phase 2/4: Heavy Crane / Blade Corridor Transit",
                AssignedCrewName: craneSpec.CraneAssetLabel,
                RequiresHeavyCrane: true,
                TargetTier: DispatchTargetTier.ASSET_LOCATION,
                ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
                JobActionType: DispatchJobActionType.OVHL,
                IsCapitalExpansion: true,
                ParentWorkOrderId: projectId,
                ExpansionProjectId: projectId,
                PhaseIndex: 2,
                PhaseTotalCount: 4,
                GateBlockedReason: "Queued: waiting for Phase 1/4 Foundation Staging."),
            sourceLabel: "Capital Expansion & Construction Desk",
            extraMetadata: padMeta);

        RegisterWorkOrder(
            orders,
            emitted,
            input.Tick,
            new WorkOrderRecord(
                WorkOrderId: $"{projectId}-P3",
                TargetEntityId: nextPad.TurbineId,
                TargetSubsystem: WorkOrderSubsystem.ROTOR_BLADES_PITCH,
                WorkType: WorkOrderType.MAJOR_COMPONENT_SWAP,
                SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
                Status: WorkOrderStatus.QUEUED,
                RequiresLoto: reqAdj.Count > 0,
                RemainingWorkTicks: 6,
                EstimatedCostUsd: 0.0,
                ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
                Priority: DispatchPriority.NORMAL,
                DisplayTitle: $"Phase 3/4: Tower, Nacelle & Rotor Erection",
                AssignedCrewName: craneSpec.CraneAssetLabel,
                RequiresHeavyCrane: true,
                TargetTier: DispatchTargetTier.ASSET_LOCATION,
                ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
                JobActionType: DispatchJobActionType.OVHL,
                IsCapitalExpansion: true,
                ParentWorkOrderId: projectId,
                ExpansionProjectId: projectId,
                PhaseIndex: 3,
                PhaseTotalCount: 4,
                GateBlockedReason: "Queued: waiting for Phase 2/4 Crane Transit."),
            sourceLabel: "Capital Expansion & Construction Desk",
            extraMetadata: padMeta);

        RegisterWorkOrder(
            orders,
            emitted,
            input.Tick,
            new WorkOrderRecord(
                WorkOrderId: $"{projectId}-P4",
                TargetEntityId: nextPad.TurbineId,
                TargetSubsystem: WorkOrderSubsystem.MV_FEEDER_SUBSTATION,
                WorkType: WorkOrderType.CORRECTIVE,
                SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
                Status: WorkOrderStatus.QUEUED,
                RequiresLoto: existingIds.Count > 0,
                RemainingWorkTicks: 3,
                EstimatedCostUsd: 0.0,
                ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
                Priority: DispatchPriority.NORMAL,
                DisplayTitle: $"Phase 4/4: Electrical Tie-In & Commissioning ({nextPad.FeederId})",
                AssignedCrewName: "HV Commissioning Crew",
                LotoScope: LotoScope.ELECTRICAL_ASSET,
                TargetTier: DispatchTargetTier.ASSET_LOCATION,
                ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
                JobActionType: DispatchJobActionType.OVHL,
                IsCapitalExpansion: true,
                ParentWorkOrderId: projectId,
                ExpansionProjectId: projectId,
                PhaseIndex: 4,
                PhaseTotalCount: 4,
                GateBlockedReason: "Queued: waiting for Phase 3/4 Tower Erection."),
            sourceLabel: "Capital Expansion & Construction Desk",
            extraMetadata: padMeta);

        if (reqAdj.Count > 0)
        {
            EmitCrewLotoRequestWarning(
                emitted,
                input.Tick,
                projectId,
                nextPad.TurbineId,
                WorkOrderType.MAJOR_COMPONENT_SWAP,
                WorkOrderSubsystem.CIVIL_ROAD_PAD,
                LotoScope.TURBINE);
        }

        // Internal bus CapEx ledger event (player notifications already emitted via unified WO-100 above).
        emitted.Add(new EventEnvelope(
            EventId: $"exp-start-{nextPad.TurbineId}-t{input.Tick}",
            Tick: input.Tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: nextPad.TurbineId,
            EventType: "CONSTRUCTION_CAPEX",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: $"{nextPad.TurbineId}: CapEx funded for {modelLabel} on Pad #{nextPad.PadIndex} (${capexUsd:N0}).",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Capital Expansion & Construction Desk",
                ["projectId"] = projectId,
                ["costUsd"] = capexUsd.ToString(CultureInfo.InvariantCulture)
            }));
    }

    private void HandleOrderTurbineRepower(
        CommandEnvelope cmd,
        EngineTickInput input,
        SimulationWorldState world,
        WeatherSiteState weather,
        IReadOnlyList<TurbineUnitState> turbines,
        List<CraneBookingRecord> cranes,
        List<WorkOrderRecord> orders,
        List<EventEnvelope> emitted,
        ref ConstructionProjectRecord? activeConstruction)
    {
        if (_activeMap is null) return;

        if (activeConstruction is not null)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-repower-busy-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: activeConstruction.TurbineId,
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-201",
                Summary: $"SITE: Repower order rejected. Active turbine construction project '{activeConstruction.ProjectId}' is already in progress."));
            return;
        }

        string targetTurbineId = !string.IsNullOrWhiteSpace(cmd.TargetEntityId)
            ? cmd.TargetEntityId.Trim()
            : (cmd.Payload.TryGetValue("turbineId", out var rawTid) ? rawTid.Trim() : string.Empty);

        var targetUnit = turbines.FirstOrDefault(t => string.Equals(t.TurbineId, targetTurbineId, StringComparison.OrdinalIgnoreCase));
        if (targetUnit is null)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-repower-notfound-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: string.IsNullOrWhiteSpace(targetTurbineId) ? "SITE" : targetTurbineId,
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-203",
                Summary: $"SITE: Repower order rejected. Commissioned turbine '{targetTurbineId}' was not found."));
            return;
        }

        string requestedModelId = cmd.Payload.TryGetValue("modelId", out string? rawMid) && !string.IsNullOrWhiteSpace(rawMid)
            ? rawMid.Trim()
            : string.Empty;

        TurbineModelPreset? targetModel = _turbineModels is not null && !string.IsNullOrWhiteSpace(requestedModelId) && _turbineModels.TryGetValue(requestedModelId, out var tm)
            ? tm
            : null;
        if (targetModel is null)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-repower-badmodel-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: targetUnit.TurbineId,
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-203",
                Summary: $"{targetUnit.TurbineId}: Repower order rejected. Unknown target turbine model '{requestedModelId}'."));
            return;
        }

        if (string.Equals(targetModel.ModelId, targetUnit.ModelId, StringComparison.OrdinalIgnoreCase))
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-repower-same-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: targetUnit.TurbineId,
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-203",
                Summary: $"{targetUnit.TurbineId}: Repower order rejected. Unit is already running {targetModel.DisplayName}."));
            return;
        }

        int currentTier = world.PlantBessGrid.SubstationTier;
        var (eligible, eligibilityBlock) = ExpansionPricingPolicy.CheckTurbineModelEligibility(targetModel, _activeMap, currentTier);
        bool inMapCatalog = _activeMap.AvailableTurbineModels.Count == 0
            || _activeMap.AvailableTurbineModels.Any(m => string.Equals(m, targetModel.ModelId, StringComparison.OrdinalIgnoreCase));
        if (!eligible || !inMapCatalog)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-repower-gate-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: targetUnit.TurbineId,
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-203",
                Summary: $"{targetUnit.TurbineId}: Repower order rejected for {targetModel.DisplayName}. {eligibilityBlock ?? $"Model is not permitted on {_activeMap.DisplayName}."}"));
            return;
        }

        TurbineModelPreset? retiredModel = _turbineModels is not null && _turbineModels.TryGetValue(targetUnit.ModelId, out var rm)
            ? rm
            : null;
        var (grossCapex, salvageCredit, netCapex) = ExpansionPricingPolicy.ComputeTurbineRepowerPricing(
            targetModel,
            retiredModel,
            _activeMap,
            targetUnit.OverallHealthPct);

        if (world.PlantBessGrid.CashBalanceUsd < netCapex)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-repower-cash-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: targetUnit.TurbineId,
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-204",
                Summary: $"{targetUnit.TurbineId}: Repower order rejected ({targetModel.DisplayName}). Insufficient funds (Net CAPEX: ${netCapex:N0} after ${salvageCredit:N0} salvage credit. Available: ${world.PlantBessGrid.CashBalanceUsd:N0})."));
            return;
        }

        int padIndex = 1;
        if (targetUnit.TurbineId.StartsWith("TUR-", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(targetUnit.TurbineId[4..], out int parsedPad)
            && parsedPad > 0)
        {
            padIndex = parsedPad;
        }

        // Target unit itself MUST be parked + LOTO-locked for decommissioning/foundation reinforcement & erection!
        var reqAdj = new List<string> { targetUnit.TurbineId };
        var nearbyNeighbors = turbines
            .Where(t => !string.Equals(t.TurbineId, targetUnit.TurbineId, StringComparison.OrdinalIgnoreCase))
            .Select(t => (Unit: t, Dist: double.Hypot(t.Position.XM - targetUnit.Position.XM, t.Position.YM - targetUnit.Position.YM)))
            .Where(static x => x.Dist <= 650.0)
            .OrderBy(static x => x.Dist)
            .Take(1)
            .Select(static x => x.Unit.TurbineId)
            .ToList();
        reqAdj.AddRange(nearbyNeighbors);

        var reqCorr = nearbyNeighbors.ToList();
        string projectId = $"CONSTR-REPOWER-{targetUnit.TurbineId}";
        int foundationTicks = Math.Max(2, (int)Math.Round(4.0 * Math.Clamp(targetModel.RepowerFoundationSpeedMultiplier, 0.25, 1.0)));

        var craneSpec = MajorComponentLogisticsCatalog.CreateConstructionCraneSpec(weather.SiteAccessMode, _activeMap.EconomyProfile.HeavyLiftCostMultiplier);
        cranes.Add(new CraneBookingRecord(
            BookingId: $"CRN-{projectId}",
            WorkOrderId: projectId,
            TargetEntityId: targetUnit.TurbineId,
            AssetLabel: craneSpec.CraneAssetLabel,
            Status: CraneBookingStatus.MOBILIZING,
            MobilizationTicksRemaining: craneSpec.CraneMobilizationMinutes,
            DailyStandbyRateUsd: craneSpec.DailyStandbyRateUsd,
            AccruedStandbyFeesUsd: 0.0,
            IsOffshoreJackUp: weather.SiteAccessMode == SiteAccessMode.OFFSHORE));

        string initialGate = $"Awaiting Park + LOTO on repower target & adjacent units: {string.Join(", ", reqAdj)}";
        activeConstruction = new ConstructionProjectRecord(
            ProjectId: projectId,
            PadIndex: padIndex,
            TurbineId: targetUnit.TurbineId,
            ModelId: targetModel.ModelId,
            FeederId: targetUnit.FeederId,
            Position: targetUnit.Position,
            Stage: ConstructionStage.FOUNDATION_STAGING,
            StageTicksRemaining: foundationTicks,
            RequiredAdjacentLotoUnitIds: reqAdj,
            RequiredCorridorShutdownUnitIds: reqCorr,
            RequiresFullFarmOutage: turbines.Count > 1,
            CapexUsd: netCapex,
            GateBlockedReason: initialGate,
            ProjectKind: ConstructionProjectKind.REPOWER_EXISTING,
            SalvageCreditUsd: salvageCredit,
            PreviousModelId: targetUnit.ModelId);

        string retiredLabel = retiredModel?.DisplayName ?? targetUnit.ModelId;
        int totalTicks = foundationTicks + 13;
        var repowerMeta = new Dictionary<string, string> { ["projectId"] = projectId };
        RegisterWorkOrder(
            orders,
            emitted,
            input.Tick,
            new WorkOrderRecord(
                WorkOrderId: projectId,
                TargetEntityId: targetUnit.TurbineId,
                TargetSubsystem: WorkOrderSubsystem.CIVIL_ROAD_PAD,
                WorkType: WorkOrderType.MAJOR_COMPONENT_SWAP,
                SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
                Status: WorkOrderStatus.WAITING_OFFLINE_WINDOW,
                RequiresLoto: true,
                RemainingWorkTicks: totalTicks,
                EstimatedCostUsd: netCapex,
                ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
                Priority: DispatchPriority.NORMAL,
                DisplayTitle: $"Repower {targetUnit.TurbineId} ({retiredLabel} -> {targetModel.DisplayName}) | Stage 1/4",
                AssignedCrewName: "Capital Repowering Contractor",
                BaseCostUsd: grossCapex,
                RequiresHeavyCrane: true,
                MajorComponentName: $"{targetModel.DisplayName} Repower Kit (Salvage Credit: ${salvageCredit:N0})",
                TargetTier: DispatchTargetTier.ASSET_LOCATION,
                ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
                JobActionType: DispatchJobActionType.OVHL,
                IsMasterWorkOrder: true,
                IsCapitalExpansion: true,
                ExpansionProjectId: projectId,
                PhaseIndex: 1,
                PhaseTotalCount: 4,
                GateBlockedReason: initialGate),
            sourceLabel: "Capital Expansion & Repowering Desk",
            extraMetadata: repowerMeta);

        RegisterWorkOrder(
            orders,
            emitted,
            input.Tick,
            new WorkOrderRecord(
                WorkOrderId: $"{projectId}-P1",
                TargetEntityId: targetUnit.TurbineId,
                TargetSubsystem: WorkOrderSubsystem.CIVIL_ROAD_PAD,
                WorkType: WorkOrderType.CIVIL_REPAIR,
                SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
                Status: WorkOrderStatus.WAITING_OFFLINE_WINDOW,
                RequiresLoto: true,
                RemainingWorkTicks: foundationTicks,
                EstimatedCostUsd: 0.0,
                ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
                Priority: DispatchPriority.NORMAL,
                DisplayTitle: $"Phase 1/4: Decommission & Pad Reinforcement ({targetUnit.TurbineId})",
                AssignedCrewName: "Civil & Repowering Crew",
                TargetTier: DispatchTargetTier.ASSET_LOCATION,
                ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
                JobActionType: DispatchJobActionType.OVHL,
                IsCapitalExpansion: true,
                ParentWorkOrderId: projectId,
                ExpansionProjectId: projectId,
                PhaseIndex: 1,
                PhaseTotalCount: 4,
                GateBlockedReason: initialGate),
            sourceLabel: "Capital Expansion & Repowering Desk",
            extraMetadata: repowerMeta);

        RegisterWorkOrder(
            orders,
            emitted,
            input.Tick,
            new WorkOrderRecord(
                WorkOrderId: $"{projectId}-P2",
                TargetEntityId: targetUnit.TurbineId,
                TargetSubsystem: WorkOrderSubsystem.CIVIL_ROAD_PAD,
                WorkType: WorkOrderType.CIVIL_REPAIR,
                SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
                Status: WorkOrderStatus.QUEUED,
                RequiresLoto: false,
                RemainingWorkTicks: 4,
                EstimatedCostUsd: 0.0,
                ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
                Priority: DispatchPriority.NORMAL,
                DisplayTitle: "Phase 2/4: Heavy Crane / Blade Corridor Transit",
                AssignedCrewName: craneSpec.CraneAssetLabel,
                RequiresHeavyCrane: true,
                TargetTier: DispatchTargetTier.ASSET_LOCATION,
                ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
                JobActionType: DispatchJobActionType.OVHL,
                IsCapitalExpansion: true,
                ParentWorkOrderId: projectId,
                ExpansionProjectId: projectId,
                PhaseIndex: 2,
                PhaseTotalCount: 4,
                GateBlockedReason: "Queued: waiting for Phase 1/4 Decommission & Pad Reinforcement."),
            sourceLabel: "Capital Expansion & Repowering Desk",
            extraMetadata: repowerMeta);

        RegisterWorkOrder(
            orders,
            emitted,
            input.Tick,
            new WorkOrderRecord(
                WorkOrderId: $"{projectId}-P3",
                TargetEntityId: targetUnit.TurbineId,
                TargetSubsystem: WorkOrderSubsystem.ROTOR_BLADES_PITCH,
                WorkType: WorkOrderType.MAJOR_COMPONENT_SWAP,
                SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
                Status: WorkOrderStatus.QUEUED,
                RequiresLoto: true,
                RemainingWorkTicks: 6,
                EstimatedCostUsd: 0.0,
                ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
                Priority: DispatchPriority.NORMAL,
                DisplayTitle: "Phase 3/4: Repowered Tower, Nacelle & Rotor Erection",
                AssignedCrewName: craneSpec.CraneAssetLabel,
                RequiresHeavyCrane: true,
                TargetTier: DispatchTargetTier.ASSET_LOCATION,
                ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
                JobActionType: DispatchJobActionType.OVHL,
                IsCapitalExpansion: true,
                ParentWorkOrderId: projectId,
                ExpansionProjectId: projectId,
                PhaseIndex: 3,
                PhaseTotalCount: 4,
                GateBlockedReason: "Queued: waiting for Phase 2/4 Crane Transit."),
            sourceLabel: "Capital Expansion & Repowering Desk",
            extraMetadata: repowerMeta);

        RegisterWorkOrder(
            orders,
            emitted,
            input.Tick,
            new WorkOrderRecord(
                WorkOrderId: $"{projectId}-P4",
                TargetEntityId: targetUnit.TurbineId,
                TargetSubsystem: WorkOrderSubsystem.MV_FEEDER_SUBSTATION,
                WorkType: WorkOrderType.CORRECTIVE,
                SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
                Status: WorkOrderStatus.QUEUED,
                RequiresLoto: true,
                RemainingWorkTicks: 3,
                EstimatedCostUsd: 0.0,
                ResourceType: DispatchResourceType.EXTERNAL_CONTRACTOR,
                Priority: DispatchPriority.NORMAL,
                DisplayTitle: $"Phase 4/4: Electrical Tie-In & Re-Commissioning ({targetUnit.FeederId})",
                AssignedCrewName: "HV Commissioning Crew",
                LotoScope: LotoScope.ELECTRICAL_ASSET,
                TargetTier: DispatchTargetTier.ASSET_LOCATION,
                ResponderGroup: DispatchResponderGroup.EXTERNAL_CONTRACTOR,
                JobActionType: DispatchJobActionType.OVHL,
                IsCapitalExpansion: true,
                ParentWorkOrderId: projectId,
                ExpansionProjectId: projectId,
                PhaseIndex: 4,
                PhaseTotalCount: 4,
                GateBlockedReason: "Queued: waiting for Phase 3/4 Tower Erection."),
            sourceLabel: "Capital Expansion & Repowering Desk",
            extraMetadata: repowerMeta);

        EmitCrewLotoRequestWarning(
            emitted,
            input.Tick,
            projectId,
            targetUnit.TurbineId,
            WorkOrderType.MAJOR_COMPONENT_SWAP,
            WorkOrderSubsystem.CIVIL_ROAD_PAD,
            LotoScope.TURBINE);

        // Internal bus CapEx ledger event (player notifications already emitted via unified WO-100 above).
        emitted.Add(new EventEnvelope(
            EventId: $"exp-repower-start-{targetUnit.TurbineId}-t{input.Tick}",
            Tick: input.Tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: targetUnit.TurbineId,
            EventType: "CONSTRUCTION_CAPEX",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: $"{targetUnit.TurbineId}: CapEx funded for repowering to {targetModel.DisplayName} (Net ${netCapex:N0}).",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Capital Expansion & Repowering Desk",
                ["projectId"] = projectId,
                ["costUsd"] = netCapex.ToString(CultureInfo.InvariantCulture),
                ["salvageCreditUsd"] = salvageCredit.ToString(CultureInfo.InvariantCulture),
                ["previousModelId"] = targetUnit.ModelId,
                ["targetModelId"] = targetModel.ModelId
            }));
    }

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
                Severity: AlarmSeverity.ADVISORY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "EXP-211",
                Summary: "BES-001: All pre-engineered BESS rack bays on this map are already commissioned."));
            return;
        }

        int currentTier = world.PlantBessGrid.SubstationTier;
        if (currentTier <= 0 || currentTier < nextSlot.RequiredSubstationTier)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"exp-bess-tier-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: "BES-001",
                EventType: "EXPANSION_ORDER_REJECTED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "BESS-203",
                Summary: currentTier <= 0
                    ? $"BES-001: Rack {nextSlot.RackId} construction rejected. Substation Tier 1 not present."
                    : $"BES-001: Rack {nextSlot.RackId} construction rejected. Requires Substation Tier {nextSlot.RequiredSubstationTier} (current: Tier {currentTier})."));
            return;
        }

        double capexUsd = ExpansionPricingPolicy.ComputeBessRackCapexUsd(nextSlot, _activeMap);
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

        int totalTicks = BessConstructionProjectRecord.DefaultBuildTicks;
        var (socGateCleared, lotoGateCleared, gateBlockedReason) = EvaluateBessConstructionGates(world.PlantBessGrid, electricalAssets);
        bool gatesCleared = socGateCleared && lotoGateCleared;
        string projectId = $"BESS-BUILD-{nextSlot.SlotIndex:00}";

        activeBessConstruction = new BessConstructionProjectRecord(
            ProjectId: projectId,
            TargetRackId: nextSlot.RackId,
            SlotIndex: nextSlot.SlotIndex,
            NominalPowerMw: nextSlot.NominalPowerMw,
            NominalCapacityKwh: nextSlot.NominalCapacityKwh,
            CapexUsd: capexUsd,
            TicksRemaining: totalTicks,
            TotalTicks: totalTicks,
            RackSpecLabel: nextSlot.RackSpecLabel,
            SocGateCleared: socGateCleared,
            LotoGateCleared: lotoGateCleared,
            GateBlockedReason: gateBlockedReason);

        // Spawn Master Capital Work Order + 2 linked Phase Children for 3-day External BESS Specialist installation.
        var bessMeta = new Dictionary<string, string> { ["projectId"] = projectId, ["rackId"] = nextSlot.RackId };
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
                    ? $"Build BESS Rack {nextSlot.RackId} ({nextSlot.NominalCapacityKwh:N0} kWh / {nextSlot.NominalPowerMw:F2} MW) | Stage 2/2 (In Progress)"
                    : $"Build BESS Rack {nextSlot.RackId} ({nextSlot.NominalCapacityKwh:N0} kWh / {nextSlot.NominalPowerMw:F2} MW) | Stage 1/2 (Awaiting Storage SoC & LOTO)",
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
                DisplayTitle: $"Phase 2/2: 3-Day BESS Rack {nextSlot.RackId} Install, Integrated DC/AC & AC/DC Wiring & Commissioning",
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

    private static void AdvanceBessConstructionProject(
        ref BessConstructionProjectRecord? project,
        PlantBessGridState plant,
        IReadOnlyList<ElectricalAssetState> electricalAssets,
        int stepMinutes,
        long tick,
        List<EventEnvelope> emitted)
    {
        if (project is null) return;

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
        project = null;

        emitted.Add(new EventEnvelope(
            EventId: $"exp-bess-done-{finished.TargetRackId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: finished.TargetRackId,
            EventType: "BESS_RACK_COMMISSIONED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "EXP-121",
            Summary: $"{finished.TargetRackId}: BESS rack installed by contractor ({finished.NominalCapacityKwh:N0} kWh / {finished.NominalPowerMw:F2} MW, 45% storage SoC). BES-001 remains open and in LOTO; remove LOTO and close breaker in BESS & Switchyard to bring online.",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "External BESS Specialist Commissioning Team",
                ["projectId"] = finished.ProjectId,
                ["rackId"] = finished.TargetRackId,
                ["slotIndex"] = finished.SlotIndex.ToString(CultureInfo.InvariantCulture),
                ["nominalPowerMw"] = finished.NominalPowerMw.ToString(CultureInfo.InvariantCulture),
                ["nominalCapacityKwh"] = finished.NominalCapacityKwh.ToString(CultureInfo.InvariantCulture),
                ["capexUsd"] = finished.CapexUsd.ToString(CultureInfo.InvariantCulture),
                ["rackSpecLabel"] = finished.RackSpecLabel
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
                    project = project with { GateBlockedReason = "Adjacent work-zone LOTO clearance is not verified." };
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
                emitted.Add(new EventEnvelope(
                    EventId: $"exp-s2-{project.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: project.TurbineId,
                    EventType: "CONSTRUCTION_STAGE_ADVANCED",
                    Severity: AlarmSeverity.ADVISORY,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "EXP-101",
                    Summary: $"{project.TurbineId}: Stage 2/4: Heavy Crane & Blade Corridor Transit ready." +
                        (project.RequiredCorridorShutdownUnitIds.Count > 0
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
                    Severity: AlarmSeverity.ADVISORY,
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

                project = project with
                {
                    Stage = ConstructionStage.ELECTRICAL_TIE_IN,
                    StageTicksRemaining = 3,
                    GateBlockedReason = project.RequiresFullFarmOutage
                        ? "Full-plant electrical isolation not active (SUB-001 POI breaker closed and turbines energized)."
                        : null
                };
                emitted.Add(new EventEnvelope(
                    EventId: $"exp-s4-{project.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: project.TurbineId,
                    EventType: "CONSTRUCTION_STAGE_ADVANCED",
                    Severity: project.RequiresFullFarmOutage ? AlarmSeverity.WARNING : AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "EXP-103",
                    Summary: $"{project.TurbineId}: Stage 4/4: Electrical Tie-In & Commissioning ready on {project.FeederId}." +
                        (project.RequiresFullFarmOutage
                            ? " Awaiting SUB-001 POI isolation or parked fleet."
                            : " Site tie-in clear; commissioning initiated.")));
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

                // Release construction crane!
                for (int ci = 0; ci < cranes.Count; ci++)
                {
                    if (string.Equals(cranes[ci].WorkOrderId, project.ProjectId, StringComparison.OrdinalIgnoreCase))
                    {
                        cranes[ci] = cranes[ci] with { Status = CraneBookingStatus.RELEASED, MobilizationTicksRemaining = 0 };
                    }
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
                        Summary: $"{project.TurbineId}: Major bearing replacement complete ({project.ProjectKind}). Unit parked and in LOTO; remove LOTO and spin up to return to service.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "Capital Crane & Bearing Replacement Team",
                            ["turbineId"] = project.TurbineId,
                            ["bearingKind"] = project.ProjectKind.ToString()
                        }));
                    project = null;
                    return;
                }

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
                        ? $"{project.TurbineId}: Repowering installed by contractor ({project.PreviousModelId ?? "legacy"} -> {project.ModelId} on {project.FeederId}). Unit parked, breaker open, and in LOTO; remove LOTO and spin up to bring online."
                        : $"{project.TurbineId}: Installed by contractor ({project.ModelId} on {project.FeederId}, Pad #{project.PadIndex}). Unit parked, breaker open, and in LOTO; remove LOTO and spin up to bring online.",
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
                ? $"SUB-001: Tier 1 Substation installed by contractor (SUB-001, GEN-001, FDR-001, FDR-002 open and in LOTO). Remove LOTO and close breakers in BESS & Switchyard to energize. Capacity: {newMaxTurbines} turbines, {newMaxCrews} plant crews, {newMaxBessMwh:F0} MWh BESS."
                : $"SUB-001: Substation upgraded to Tier {newTier} (SUB-001 remains open and in LOTO; remove LOTO and close breaker to re-energize). Capacity: {newMaxTurbines} turbines, {newMaxCrews} plant crews, {newMaxBessMwh:F0} MWh BESS.",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Capital Expansion & HV Switchyard Engineering",
                ["newTier"] = newTier.ToString(CultureInfo.InvariantCulture),
                ["maxPlantCrews"] = newMaxCrews.ToString(CultureInfo.InvariantCulture)
            }));

        upgrade = null;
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
