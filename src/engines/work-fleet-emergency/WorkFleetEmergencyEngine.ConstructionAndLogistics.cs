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
        Dictionary<string, CraneStandbyAlertState> craneStandbyAlerts,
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
                emitted.Add(ScadaEventEmitter.WorkEmergency.EmitMsgWorkPartsShipmentArrived(
                    eventId: $"log-arr-{s.ShipmentId}-t{tick}",
                    tick: tick,
                    targetEntityId: s.TargetEntityId,
                    targetId: s.TargetEntityId,
                    componentName: s.ComponentName,
                    workOrderId: s.WorkOrderId,
                    metadata: new Dictionary<string, string>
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
                craneStandbyAlerts.Remove(c.BookingId);
                emitted.Add(ScadaEventEmitter.WorkEmergency.EmitNtcWorkCraneReleased(
                    eventId: $"log-crn-rel-{c.BookingId}-t{tick}",
                    tick: tick,
                    targetEntityId: c.TargetEntityId,
                    targetId: c.TargetEntityId,
                    assetLabel: c.AssetLabel,
                    workOrderId: c.WorkOrderId,
                    accruedStandbyUsd: c.AccruedStandbyFeesUsd,
                    metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Supply-Chain & Crane Logistics Desk",
                        ["workOrderId"] = c.WorkOrderId,
                        ["bookingId"] = c.BookingId
                    }));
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
                if (arrivedStatus == CraneBookingStatus.WEATHER_STANDBY)
                {
                    craneStandbyAlerts[c.BookingId] = new CraneStandbyAlertState(tick, StandbyAlertActive: true);
                }

                var craneMobMeta = new Dictionary<string, string>
                {
                    ["sensorSource"] = "Supply-Chain & Crane Logistics Desk",
                    ["workOrderId"] = c.WorkOrderId,
                    ["bookingId"] = c.BookingId
                };
                emitted.Add(arrivedStatus == CraneBookingStatus.WEATHER_STANDBY
                    ? ScadaEventEmitter.WorkEmergency.EmitAltWorkCraneMobilizedStandby(
                        eventId: $"log-crn-mob-{c.BookingId}-t{tick}",
                        tick: tick,
                        targetEntityId: c.TargetEntityId,
                        targetId: c.TargetEntityId,
                        assetLabel: c.AssetLabel,
                        workOrderId: c.WorkOrderId,
                        dailyRateUsd: c.DailyStandbyRateUsd,
                        metadata: craneMobMeta)
                    : ScadaEventEmitter.WorkEmergency.EmitMsgWorkCraneMobilizedReady(
                        eventId: $"log-crn-mob-{c.BookingId}-t{tick}",
                        tick: tick,
                        targetEntityId: c.TargetEntityId,
                        targetId: c.TargetEntityId,
                        assetLabel: c.AssetLabel,
                        workOrderId: c.WorkOrderId,
                        metadata: craneMobMeta));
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
                    emitted.Add(EventEnvelope.CreateInternal(
                        eventId: $"log-crn-fee-{c.BookingId}-t{tick}",
                        tick: tick,
                        sourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        targetEntityId: c.TargetEntityId,
                        eventType: "CRANE_STANDBY_FEE",
                        metadata: new Dictionary<string, string>
                        {
                            ["bookingId"] = c.BookingId,
                            ["workOrderId"] = c.WorkOrderId,
                            ["costUsd"] = tickStandbyFee.ToString(CultureInfo.InvariantCulture)
                        }));
                }

                if (enteringStandby)
                {
                    craneStandbyAlerts.TryGetValue(c.BookingId, out var alertState);
                    alertState ??= new CraneStandbyAlertState();
                    // Symmetric persisted LOG-201/LOG-104 debounce: suppress rapid re-alerts inside a 15-minute window (BL-183).
                    bool debounceActive = alertState.LastChangeTick > 0 && (tick - alertState.LastChangeTick) < 15;
                    if (!alertState.StandbyAlertActive && !debounceActive)
                    {
                        craneStandbyAlerts[c.BookingId] = new CraneStandbyAlertState(tick, StandbyAlertActive: true);
                        emitted.Add(ScadaEventEmitter.WorkEmergency.EmitAltWorkCraneWeatherStandby(
                            eventId: $"log-crn-stby-{c.BookingId}-t{tick}",
                            tick: tick,
                            targetEntityId: c.TargetEntityId,
                            targetId: c.TargetEntityId,
                            assetLabel: c.AssetLabel,
                            dailyRateUsd: c.DailyStandbyRateUsd,
                            gustMps: weather.GustWindSpeedMps,
                            meanWindMps: weather.FreeStreamWindSpeedMps,
                            metadata: new Dictionary<string, string>
                            {
                                ["sensorSource"] = "Supply-Chain & Crane Logistics Desk",
                                ["workOrderId"] = c.WorkOrderId,
                                ["bookingId"] = c.BookingId
                            }));
                    }
                }
            }
            else
            {
                bool wasStandby = c.Status == CraneBookingStatus.WEATHER_STANDBY;
                var nextStatus = wo is not null && wo.Status is WorkOrderStatus.IN_PROGRESS or WorkOrderStatus.LOTO_ISOLATION
                    ? CraneBookingStatus.LIFTING
                    : CraneBookingStatus.READY;
                cranes[i] = c with { Status = nextStatus };

                if (wasStandby
                    && craneStandbyAlerts.TryGetValue(c.BookingId, out var activeAlert)
                    && activeAlert.StandbyAlertActive)
                {
                    craneStandbyAlerts[c.BookingId] = new CraneStandbyAlertState(tick, StandbyAlertActive: false);
                    emitted.Add(ScadaEventEmitter.WorkEmergency.EmitMsgWorkCraneWeatherClear(
                        eventId: $"log-crn-clr-{c.BookingId}-t{tick}",
                        tick: tick,
                        targetEntityId: c.TargetEntityId,
                        targetId: c.TargetEntityId,
                        assetLabel: c.AssetLabel,
                        accruedStandbyUsd: c.AccruedStandbyFeesUsd,
                        metadata: new Dictionary<string, string>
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
            string busyTarget = string.IsNullOrWhiteSpace(cmd.TargetEntityId) ? "SITE" : cmd.TargetEntityId.Trim().ToUpperInvariant();
            const string busyMsg = "Major bearing crane project rejected: another turbine crane or construction project is already active.";
            emitted.Add(ScadaEventEmitter.WorkEmergency.EmitAltWorkBearingRejectedBusy(
                eventId: $"exp-brg-busy-{input.Tick}",
                tick: input.Tick,
                targetEntityId: busyTarget,
                targetId: busyTarget));
            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.WORK_FLEET_EMERGENCY, cmd, ActuatorProgressState.REJECTED, busyMsg));
            return;
        }

        string targetId = (cmd.TargetEntityId ?? string.Empty).Trim().ToUpperInvariant();
        var unit = turbines.FirstOrDefault(t => string.Equals(t.TurbineId, targetId, StringComparison.OrdinalIgnoreCase));
        if (unit is null)
        {
            string missingTarget = string.IsNullOrWhiteSpace(targetId) ? "SITE" : targetId;
            string missingMsg = $"Major bearing crane project rejected: target turbine '{targetId}' is not commissioned on site.";
            emitted.Add(ScadaEventEmitter.WorkEmergency.EmitAltWorkBearingRejectedMissing(
                eventId: $"exp-brg-missing-{input.Tick}",
                tick: input.Tick,
                targetEntityId: missingTarget,
                targetId: missingTarget,
                requestedUnitId: targetId));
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
                emitted.Add(ScadaEventEmitter.WorkEmergency.EmitAltWorkBearingRejectedKind(
                    eventId: $"exp-brg-kind-{unit.TurbineId}-t{input.Tick}",
                    tick: input.Tick,
                    targetEntityId: unit.TurbineId,
                    targetId: unit.TurbineId,
                    rawKind: rawKind ?? string.Empty));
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
            emitted.Add(ScadaEventEmitter.WorkEmergency.EmitAltWorkBearingRejectedFunds(
                eventId: $"exp-brg-nocash-{unit.TurbineId}-t{input.Tick}",
                tick: input.Tick,
                targetEntityId: unit.TurbineId,
                targetId: unit.TurbineId,
                bearingKindKey: ToBearingKindTermKey(kind),
                requiredUsd: capex,
                availableUsd: world.PlantBessGrid.CashBalanceUsd));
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
        emitted.Add(ScadaEventEmitter.WorkEmergency.EmitNtcWorkBearingProjectStarted(
            eventId: $"exp-brg-start-{unit.TurbineId}-t{input.Tick}",
            tick: input.Tick,
            targetEntityId: unit.TurbineId,
            targetId: unit.TurbineId,
            bearingKindKey: ToBearingKindTermKey(kind),
            capexUsd: capex,
            craneVesselKey: isOffshore ? "work.crane_vessel.offshore" : "work.crane_vessel.onshore",
            metadata: new Dictionary<string, string>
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
            emitted.Add(ScadaEventEmitter.WorkEmergency.EmitAltWorkTurbineBuildRejectedBusy(
                eventId: $"exp-busy-t{input.Tick}",
                tick: input.Tick,
                targetEntityId: activeConstruction.TurbineId,
                targetId: activeConstruction.TurbineId));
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
            emitted.Add(ScadaEventEmitter.WorkEmergency.EmitAltWorkTurbineBuildRejectedFull(
                eventId: $"exp-full-t{input.Tick}",
                tick: input.Tick,
                targetEntityId: "SITE",
                targetId: "SITE",
                maxPads: _activeMap.MaxPads));
            return;
        }

        int currentTier = world.PlantBessGrid.SubstationTier;
        int tierTurbineCap = ExpansionPricingPolicy.GetMaxTurbinesForTier(currentTier, _activeMap.MaxPads, _activeMap.StartingTurbineCount);
        int requiredTier = Math.Max(1, Math.Max(nextPad.SubstationTierRequired,
            ExpansionPricingPolicy.ResolveRequiredSubstationTierForPad(nextPad.PadIndex, _activeMap.MaxPads, _activeMap.StartingTurbineCount)));
        if (currentTier <= 0 || requiredTier > currentTier || turbines.Count >= tierTurbineCap)
        {
            emitted.Add(currentTier <= 0
                ? ScadaEventEmitter.WorkEmergency.EmitAltWorkTurbineBuildRejectedNoSub(
                    eventId: $"exp-tier-t{input.Tick}",
                    tick: input.Tick,
                    targetEntityId: "SUB-001",
                    targetId: "SUB-001",
                    padIndex: nextPad.PadIndex,
                    turbineId: nextPad.TurbineId)
                : ScadaEventEmitter.WorkEmergency.EmitAltWorkTurbineBuildRejectedTier(
                    eventId: $"exp-tier-t{input.Tick}",
                    tick: input.Tick,
                    targetEntityId: "SUB-001",
                    targetId: "SUB-001",
                    padIndex: nextPad.PadIndex,
                    turbineId: nextPad.TurbineId,
                    requiredTier: Math.Max(requiredTier, currentTier + 1),
                    currentTier: currentTier,
                    tierCap: tierTurbineCap));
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
            emitted.Add(ScadaEventEmitter.WorkEmergency.EmitAltWorkTurbineBuildRejectedUnknownModel(
                eventId: $"exp-badmodel-t{input.Tick}",
                tick: input.Tick,
                targetEntityId: nextPad.TurbineId,
                targetId: nextPad.TurbineId,
                modelId: requestedModelId));
            return;
        }

        // BL-060: Enforce map siteAccessMode, rotor diameter cap, allowMegaTurbines, and Substation Tier (Tier 4 for Mega-Class).
        var (eligible, eligibilityBlock) = ExpansionPricingPolicy.CheckTurbineModelEligibility(model, _activeMap, currentTier);
        bool inMapCatalog = _activeMap.AvailableTurbineModels.Count == 0
            || _activeMap.AvailableTurbineModels.Any(m => string.Equals(m, model.ModelId, StringComparison.OrdinalIgnoreCase));
        if (!eligible || !inMapCatalog)
        {
            emitted.Add(ScadaEventEmitter.WorkEmergency.EmitAltWorkTurbineBuildRejectedEligibility(
                eventId: $"exp-modelgate-t{input.Tick}",
                tick: input.Tick,
                targetEntityId: nextPad.TurbineId,
                targetId: nextPad.TurbineId,
                modelName: model.DisplayName,
                reasonText: eligibilityBlock ?? $"Model is not permitted on {_activeMap.DisplayName}."));
            return;
        }

        double capexUsd = ExpansionPricingPolicy.ComputeTurbineCapexUsd(model, _activeMap);

        if (world.PlantBessGrid.CashBalanceUsd < capexUsd)
        {
            emitted.Add(ScadaEventEmitter.WorkEmergency.EmitAltWorkTurbineBuildRejectedFunds(
                eventId: $"exp-cash-t{input.Tick}",
                tick: input.Tick,
                targetEntityId: nextPad.TurbineId,
                targetId: nextPad.TurbineId,
                modelId: requestedModelId,
                requiredUsd: capexUsd,
                availableUsd: world.PlantBessGrid.CashBalanceUsd));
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
            foreach (string adjId in reqAdj)
            {
                emitted.Add(ScadaEventEmitter.WorkEmergency.EmitMsgWorkConstructionAdjacentLotoRequested(
                    eventId: $"loto-req-{projectId}-{adjId}-t{input.Tick}",
                    tick: input.Tick,
                    targetEntityId: adjId,
                    adjacentUnitId: adjId,
                    buildTurbineId: nextPad.TurbineId,
                    metadata: new Dictionary<string, string>
                    {
                        ["workOrderId"] = projectId,
                        ["constructionTargetId"] = nextPad.TurbineId,
                        ["sensorSource"] = "Field Construction Crew Radio Request"
                    }));
            }
        }

        // Internal bus CapEx ledger event (player notifications already emitted via unified WO-100 above).
        emitted.Add(EventEnvelope.CreateInternal(
            eventId: $"exp-start-{nextPad.TurbineId}-t{input.Tick}",
            tick: input.Tick,
            sourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            targetEntityId: nextPad.TurbineId,
            eventType: "CONSTRUCTION_CAPEX",
            metadata: new Dictionary<string, string>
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
            emitted.Add(ScadaEventEmitter.WorkEmergency.EmitAltWorkTurbineRepowerRejectedBusy(
                eventId: $"exp-repower-busy-t{input.Tick}",
                tick: input.Tick,
                targetEntityId: activeConstruction.TurbineId,
                targetId: activeConstruction.TurbineId,
                projectId: activeConstruction.ProjectId));
            return;
        }

        string targetTurbineId = !string.IsNullOrWhiteSpace(cmd.TargetEntityId)
            ? cmd.TargetEntityId.Trim()
            : (cmd.Payload.TryGetValue("turbineId", out var rawTid) ? rawTid.Trim() : string.Empty);

        var targetUnit = turbines.FirstOrDefault(t => string.Equals(t.TurbineId, targetTurbineId, StringComparison.OrdinalIgnoreCase));
        if (targetUnit is null)
        {
            string missingTarget = string.IsNullOrWhiteSpace(targetTurbineId) ? "SITE" : targetTurbineId;
            emitted.Add(ScadaEventEmitter.WorkEmergency.EmitAltWorkTurbineRepowerRejectedNotFound(
                eventId: $"exp-repower-notfound-t{input.Tick}",
                tick: input.Tick,
                targetEntityId: missingTarget,
                targetId: missingTarget,
                requestedTurbineId: targetTurbineId));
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
            emitted.Add(ScadaEventEmitter.WorkEmergency.EmitAltWorkTurbineRepowerRejectedUnknownModel(
                eventId: $"exp-repower-badmodel-t{input.Tick}",
                tick: input.Tick,
                targetEntityId: targetUnit.TurbineId,
                targetId: targetUnit.TurbineId,
                modelId: requestedModelId));
            return;
        }

        if (string.Equals(targetModel.ModelId, targetUnit.ModelId, StringComparison.OrdinalIgnoreCase))
        {
            emitted.Add(ScadaEventEmitter.WorkEmergency.EmitAltWorkTurbineRepowerRejectedSameModel(
                eventId: $"exp-repower-same-t{input.Tick}",
                tick: input.Tick,
                targetEntityId: targetUnit.TurbineId,
                targetId: targetUnit.TurbineId,
                modelName: targetModel.DisplayName));
            return;
        }

        int currentTier = world.PlantBessGrid.SubstationTier;
        var (eligible, eligibilityBlock) = ExpansionPricingPolicy.CheckTurbineModelEligibility(targetModel, _activeMap, currentTier);
        bool inMapCatalog = _activeMap.AvailableTurbineModels.Count == 0
            || _activeMap.AvailableTurbineModels.Any(m => string.Equals(m, targetModel.ModelId, StringComparison.OrdinalIgnoreCase));
        if (!eligible || !inMapCatalog)
        {
            emitted.Add(ScadaEventEmitter.WorkEmergency.EmitAltWorkTurbineRepowerRejectedEligibility(
                eventId: $"exp-repower-gate-t{input.Tick}",
                tick: input.Tick,
                targetEntityId: targetUnit.TurbineId,
                targetId: targetUnit.TurbineId,
                modelName: targetModel.DisplayName,
                reasonText: eligibilityBlock ?? $"Model is not permitted on {_activeMap.DisplayName}."));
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
            emitted.Add(ScadaEventEmitter.WorkEmergency.EmitAltWorkTurbineRepowerRejectedFunds(
                eventId: $"exp-repower-cash-t{input.Tick}",
                tick: input.Tick,
                targetEntityId: targetUnit.TurbineId,
                targetId: targetUnit.TurbineId,
                modelName: targetModel.DisplayName,
                netCapexUsd: netCapex,
                salvageUsd: salvageCredit,
                availableUsd: world.PlantBessGrid.CashBalanceUsd));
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
        emitted.Add(EventEnvelope.CreateInternal(
            eventId: $"exp-repower-start-{targetUnit.TurbineId}-t{input.Tick}",
            tick: input.Tick,
            sourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            targetEntityId: targetUnit.TurbineId,
            eventType: "CONSTRUCTION_CAPEX",
            metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Capital Expansion & Repowering Desk",
                ["projectId"] = projectId,
                ["costUsd"] = netCapex.ToString(CultureInfo.InvariantCulture),
                ["salvageCreditUsd"] = salvageCredit.ToString(CultureInfo.InvariantCulture),
                ["previousModelId"] = targetUnit.ModelId,
                ["targetModelId"] = targetModel.ModelId
            }));
    }
}
