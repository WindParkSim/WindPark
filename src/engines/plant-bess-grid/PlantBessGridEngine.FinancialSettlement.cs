using System.Globalization;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.PlantBessGrid;

public sealed partial class PlantBessGridEngine
{
    private readonly record struct PlantFinancialSettlementResult(
        double PpaShare,
        double PpaPrice,
        double GridImportChargeUsd,
        double PoiReactiveTargetMvar,
        double PoiReactiveSupportMvar,
        double PoiVoltagePu,
        double AncillaryReactiveRevenueUsd,
        double SettledRevenueUsd,
        double SettledPtcRevenueUsd,
        double SettledRecRevenueUsd,
        double PaidExportMwh,
        double ArbitrageNetProfitUsd,
        double SettledBaseAndPayrollOpexUsd,
        double SettledMaintenanceUsd,
        double SettledCapexUsd,
        double SettledPenaltyUsd,
        double SettledOperatingOpexUsd,
        double SettledCashAdjustmentUsd,
        double SettledCashBalanceUsd);

    private static void ApplyIncomingPlantChaosEffects(
        EngineTickInput input,
        List<ElectricalAssetState> assets,
        List<EventEnvelope> emitted,
        double nextBessCapacityMwh,
        int nextSubstationTier,
        ref bool nextHvacFaulted,
        ref double nextRackTempC,
        ref double nextBaseloadBoostMw,
        ref double nextBaseloadPriceMult,
        ref int nextBaseloadTicks,
        ref string? nextBaseloadLabel,
        ref double? nextAgcCap,
        ref int nextAgcCurtailmentTicks,
        ref bool xfmrDgaCreepTriggered,
        ref bool nextUtilityBlackout,
        ref int nextUtilityBlackoutTicks,
        out bool injectPlantSensorGlitch,
        out HashSet<string>? requestedPlantSensorGlitchIds)
    {
        // Apply ChaosEngine INTERNAL_EVENT_EFFECT & INTERNAL_WRENCH_EFFECT targeting BESS / Substation / MV Feeders.
        injectPlantSensorGlitch = false;
        requestedPlantSensorGlitchIds = null;
        var gridEventRng = input.Rng.DeriveSubstream("grid-event-duration");
        foreach (var ev in input.IncomingEvents.Where(static e =>
            e.Metadata is not null
            && e.EventType is "INTERNAL_EVENT_EFFECT" or "INTERNAL_WRENCH_EFFECT"))
        {
            if (ev.EventType == "INTERNAL_EVENT_EFFECT" && ev.Metadata!.TryGetValue("eventId", out var eid))
            {
                if (string.Equals(eid, "bess-thermal-runaway-cascade", StringComparison.OrdinalIgnoreCase))
                {
                    if (nextBessCapacityMwh > 0.01)
                    {
                        nextHvacFaulted = true;
                        nextRackTempC = Math.Max(nextRackTempC, 42.0);
                        emitted.Add(new EventEnvelope(
                            EventId: $"bess-ev-hvac-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.PLANT_BESS_GRID,
                            TargetEntityId: "BES-001",
                            EventType: "BESS_HVAC_DEGRADATION",
                            Severity: AlarmSeverity.WARNING,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "BESS-201",
                            Summary: "BES-001: Container HVAC chiller loop fault detected. Rack cell temperatures rising.",
                            Metadata: OtMetadata.ForController(PlantControllerIds.BesPlcBms)));
                    }
                }
                else if (string.Equals(eid, "subsea-export-cable-anchor-drag", StringComparison.OrdinalIgnoreCase))
                {
                    int fdrIdx = assets.FindIndex(a => string.Equals(a.AssetId, "FDR-001", StringComparison.OrdinalIgnoreCase));
                    if (fdrIdx >= 0)
                    {
                        assets[fdrIdx] = assets[fdrIdx] with { Faulted = true, BreakerClosed = false };
                        emitted.Add(new EventEnvelope(
                            EventId: $"subsea-fdr-trip-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.PLANT_BESS_GRID,
                            TargetEntityId: "FDR-001",
                            EventType: "SUBSEA_CABLE_ANCHOR_FAULT",
                            Severity: AlarmSeverity.CRITICAL,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "MAR-401",
                            Summary: "Subsea 66 kV collector cable ground fault detected. Feeder breaker automatically opened to isolate feeder; remote reclose disabled.",
                            Metadata: new Dictionary<string, string>
                            {
                                ["controllerModuleId"] = PlantControllerIds.Fdr1Ied,
                                ["sensorSource"] = "Subsea Feeder Relay"
                            }));
                    }
                }
                else if (string.Equals(eid, "nuclear-baseload-scram-capacity-call", StringComparison.OrdinalIgnoreCase))
                {
                    nextBaseloadBoostMw = 18.0;
                    nextBaseloadPriceMult = 1.45;
                    nextBaseloadTicks = 1440;
                    nextBaseloadLabel = "Nuclear Baseload Outage Capacity Request";
                    emitted.Add(new EventEnvelope(
                        EventId: $"grid-209-nuc-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "SUB-001",
                        EventType: "ISO_BASELOAD_CAPACITY_REQUEST",
                        Severity: AlarmSeverity.ADVISORY,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "GRID-209",
                        Summary: "SYSOP: ISO capacity call active. Regional nuclear unit outage (+18.0 MW demand, 1.45x spot LMP for 24h).",
                        Metadata: OtMetadata.ForController(PlantControllerIds.SubIedPoi, extra: [new("eventId", eid)])));
                }
                else if (string.Equals(eid, "hydro-spillway-maintenance-capacity-call", StringComparison.OrdinalIgnoreCase))
                {
                    nextBaseloadBoostMw = 12.0;
                    nextBaseloadPriceMult = 1.35;
                    nextBaseloadTicks = 1080;
                    nextBaseloadLabel = "Hydro Spillway Maintenance Capacity Request";
                    emitted.Add(new EventEnvelope(
                        EventId: $"grid-209-hyd-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "SUB-001",
                        EventType: "ISO_BASELOAD_CAPACITY_REQUEST",
                        Severity: AlarmSeverity.ADVISORY,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "GRID-209",
                        Summary: "SYSOP: ISO capacity call active. Regional hydroelectric spillway maintenance (+12.0 MW demand, 1.35x spot LMP for 18h).",
                        Metadata: OtMetadata.ForController(PlantControllerIds.SubIedPoi, extra: [new("eventId", eid)])));
                }
                else if (string.Equals(eid, "thermal-peaker-forced-outage-surge", StringComparison.OrdinalIgnoreCase))
                {
                    nextBaseloadBoostMw = 15.0;
                    nextBaseloadPriceMult = 1.55;
                    nextBaseloadTicks = 720;
                    nextBaseloadLabel = "Thermal Peaker Forced Outage Surge";
                    emitted.Add(new EventEnvelope(
                        EventId: $"grid-209-thm-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "SUB-001",
                        EventType: "ISO_BASELOAD_CAPACITY_REQUEST",
                        Severity: AlarmSeverity.ADVISORY,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "GRID-209",
                        Summary: "SYSOP: ISO capacity call active. Coal/gas peaker forced trip (+15.0 MW demand, 1.55x spot LMP for 12h).",
                        Metadata: OtMetadata.ForController(PlantControllerIds.SubIedPoi, extra: [new("eventId", eid)])));
                }
                else if (string.Equals(eid, "negative-pricing-curtailment-wave", StringComparison.OrdinalIgnoreCase))
                {
                    double fleetRated = input.ReadOnlyWorld.TurbineFleet.Turbines.Sum(static t => t.RatedPowerMw);
                    nextAgcCap = Math.Round(Math.Max(2.0, fleetRated * 0.40), 2);
                    nextAgcCurtailmentTicks = (int)gridEventRng.NextRange(240, 481);
                }
                else if (string.Equals(eid, "substation-xfmr-cooling-dga-creep", StringComparison.OrdinalIgnoreCase))
                {
                    if (nextSubstationTier >= 1)
                    {
                        xfmrDgaCreepTriggered = true;
                    }
                }
                else if (string.Equals(eid, "substation-sf6-breaker-leak", StringComparison.OrdinalIgnoreCase))
                {
                    if (nextSubstationTier >= 1)
                    {
                        emitted.Add(new EventEnvelope(
                            EventId: $"sub-sf6-leak-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.PLANT_BESS_GRID,
                            TargetEntityId: "SUB-001",
                            EventType: "SUBSTATION_SF6_GAS_LEAK",
                            Severity: AlarmSeverity.WARNING,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "SUB-205",
                            Summary: "SUB-001: 138 kV main breaker SF6 dielectric gas pressure trending low (5.3 bar).",
                            Metadata: OtMetadata.ForSensor(PlantSensorIds.SubBrkSf6, PlantControllerIds.SubIedPoi)));
                    }
                }
                else if (string.Equals(eid, "regional-grid-blackout", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(eid, "utility-psps-blackout", StringComparison.OrdinalIgnoreCase))
                {
                    bool isPsps = string.Equals(eid, "utility-psps-blackout", StringComparison.OrdinalIgnoreCase);
                    nextUtilityBlackout = true;
                    nextUtilityBlackoutTicks = isPsps
                        ? (int)gridEventRng.NextRange(480, 1441)
                        : (int)gridEventRng.NextRange(180, 841);
                    int subBlkIdx = assets.FindIndex(a => string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase));
                    if (subBlkIdx >= 0)
                    {
                        assets[subBlkIdx] = assets[subBlkIdx] with { BreakerClosed = false };
                    }
                    emitted.Add(new EventEnvelope(
                        EventId: $"grid-blk-{eid}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "SUB-001",
                        EventType: isPsps ? "UTILITY_PSPS_BLACKOUT" : "REGIONAL_GRID_BLACKOUT",
                        Severity: AlarmSeverity.CRITICAL,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: isPsps ? "PSPS-401" : "GRID-401",
                        Summary: isPsps
                            ? "Utility Public Safety Power Shutoff (PSPS) active on 138 kV transmission line. Line de-energized; POI breaker automatically opened to isolate substation."
                            : "138 kV utility transmission voltage lost (0.0 kV). POI breaker automatically opened to isolate substation.",
                        Metadata: isPsps
                            ? new Dictionary<string, string>
                            {
                                ["controllerModuleId"] = PlantControllerIds.SubIedPoi,
                                ["sensorSource"] = "Utility Dispatch PSPS"
                            }
                            : OtMetadata.ForSensor(PlantSensorIds.SubPoiSync, PlantControllerIds.SubIedPoi, readingDisplay: "0.0 kV (Grid Loss)")));
                }
            }
            else if (ev.EventType == "INTERNAL_WRENCH_EFFECT" && ev.Metadata!.TryGetValue("targetEntityId", out var wTarget))
            {
                bool isBessTarget = wTarget.Contains("bess", StringComparison.OrdinalIgnoreCase)
                    || wTarget.Contains("BES-", StringComparison.OrdinalIgnoreCase);
                bool isSubTarget = wTarget.Contains("sub", StringComparison.OrdinalIgnoreCase)
                    || wTarget.Contains("SUB-", StringComparison.OrdinalIgnoreCase);
                bool isFeederTarget = wTarget.Contains("feeder", StringComparison.OrdinalIgnoreCase)
                    || wTarget.Contains("FDR-", StringComparison.OrdinalIgnoreCase);
                bool isTargetCommissioned = (isBessTarget && nextBessCapacityMwh > 0.01)
                    || (isSubTarget && nextSubstationTier >= 1)
                    || (isFeederTarget && assets.Any(a => a.AssetId.StartsWith("FDR-", StringComparison.OrdinalIgnoreCase)));
                if (isTargetCommissioned)
                {
                    ev.Metadata.TryGetValue("category", out var wCat);
                    ev.Metadata.TryGetValue("wrenchId", out var wId);
                    if (string.Equals(wCat, "SENSORS_TELEMETRY", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(wId, "gps-ptp-time-sync-drift", StringComparison.OrdinalIgnoreCase))
                    {
                        injectPlantSensorGlitch = true;
                        if (ev.Metadata.TryGetValue("sensorIds", out var rawSids) && !string.IsNullOrWhiteSpace(rawSids))
                        {
                            requestedPlantSensorGlitchIds ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            foreach (string sid in rawSids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                            {
                                requestedPlantSensorGlitchIds.Add(sid);
                            }
                        }
                        else if (string.Equals(wId, "gps-ptp-time-sync-drift", StringComparison.OrdinalIgnoreCase))
                        {
                            requestedPlantSensorGlitchIds ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            requestedPlantSensorGlitchIds.Add(PlantSensorIds.SubPtpClk);
                        }
                    }
                    else if ((string.Equals(wCat, "MECHANICAL_ELECTRICAL", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(wCat, "MECHANICAL_ELECTRICAL_GLITCHES", StringComparison.OrdinalIgnoreCase))
                        && isBessTarget
                        && nextBessCapacityMwh > 0.01)
                    {
                        nextHvacFaulted = true;
                    }
                }
            }
        }
    }

    private static void EvaluateBessPowerFlowAndIslandedAux(
        EngineTickInput input,
        PlantBessGridState prev,
        List<ElectricalAssetState> assets,
        ElectricalAssetState? bessAsset,
        ElectricalAssetState? subAsset,
        List<EventEnvelope> emitted,
        BessEmsRules emsRules,
        bool substationOpen,
        bool nextUtilityBlackout,
        bool nextThermalLockout,
        bool nextThermalAutoPaused,
        bool nextColdChargeLockout,
        int nextSubstationTier,
        bool nextIsUpsBuilt,
        AuxUnitOperatingMode nextUpsMode,
        AtsTransferMode nextAtsMode,
        double nextUpsChargePct,
        double nextUpsOutputV,
        double nextDemandMw,
        double maxExportMw,
        double preBessFarmMw,
        double surplusAboveCapMw,
        double nextBessCapacityMwh,
        double bessCapacityMwh,
        double bessOneWayEff,
        double tickHours,
        double effectiveMaxChargeMw,
        double effectiveMaxDischargeMw,
        double minDischargeSoc,
        double maxAutoChargeSoc,
        double nextSpotPrice,
        bool substationChargePathAvailable,
        double dieselBessChargeSupplyMw,
        CurtailmentCause activeCurtailmentCause,
        Func<string, bool> tryStartDieselGenerator,
        Action<string> triggerStationBlackoutLockout,
        ref BessPcsMode bessMode,
        ref AuxBusSource auxBusSource,
        ref double nextBessSocPct,
        ref double atsBaseLoadKw,
        ref int nextDieselAtsStartDelayTicks,
        ref bool nextDieselAtsAutoStarted,
        ref int nextDieselAtsRetransferTicks,
        ref bool justEnteredUpsThisTick,
        ref double activeBessCycledMw,
        ref double bessChargeMw,
        ref double farmUsedForBessMw,
        ref double dieselUsedForBessMw,
        ref double bessGridImportMw,
        ref double bessDischargeMw,
        ref double bessCapturedCurtailMwh,
        ref BessAutoBalanceSubState autoBalanceSubState,
        out double bessAuxDrawMw)
    {
        if (bessMode == BessPcsMode.AUTO_PLANT_BALANCE)
        {
            // Unified Auto mode: runs Arbitrage rules when enabled, or simple wind-surplus capture when disabled.
            // Never draws from GEN-001 diesel automatically.
            bool criticalControllerFaulted = (prev.SensorHealth ?? Array.Empty<SensorHealthRecord>()).Any(static s =>
                s.HardwareFaultActive
                && s.ControllerModuleId is PlantControllerIds.BesPlcBms or PlantControllerIds.BesPlcPcs or PlantControllerIds.SubIedPoi);
            bool bessToGridPathHealthy = bessAsset is not null
                && subAsset is not null
                && bessAsset.BreakerClosed && !bessAsset.LotoLocked && !bessAsset.Faulted && !bessAsset.FireActive && !bessAsset.EmergencyLockout
                && subAsset.BreakerClosed && !subAsset.LotoLocked && !subAsset.Faulted && !subAsset.FireActive && !subAsset.EmergencyLockout
                && !nextUtilityBlackout
                && !nextThermalLockout
                && !nextThermalAutoPaused
                && !criticalControllerFaulted;

            if (!bessToGridPathHealthy)
            {
                autoBalanceSubState = BessAutoBalanceSubState.INHIBITED;
            }
            else
            {
                if (nextAtsMode == AtsTransferMode.AUTO && auxBusSource is AuxBusSource.DE_ENERGIZED or AuxBusSource.UPS_BATTERY)
                {
                    auxBusSource = AuxBusSource.GRID_STATION_SERVICE;
                    nextDieselAtsStartDelayTicks = 0;
                }
                double deliverableDemandMw = Math.Min(nextDemandMw, maxExportMw);
                double excessWindMw = Math.Max(0.0, preBessFarmMw - deliverableDemandMw);
                double deficitDemandMw = Math.Max(0.0, deliverableDemandMw - preBessFarmMw);
                double maxChargeToCeilMw = nextBessSocPct < maxAutoChargeSoc
                    ? ((maxAutoChargeSoc - nextBessSocPct) / 100.0) * bessCapacityMwh / Math.Max(1e-6, tickHours * bessOneWayEff)
                    : 0.0;
                double chargeCeilingMw = Math.Min(effectiveMaxChargeMw, Math.Max(0.0, maxChargeToCeilMw));

                if (emsRules.AutoArbitrageEnabled)
                {
                    bool gridPriceMet = nextSpotPrice <= emsRules.ChargeBelowUsdPerMwh;
                    bool dischargePriceMet = nextSpotPrice >= emsRules.DischargeAboveUsdPerMwh;
                    bool canChargeNow = !nextColdChargeLockout && nextBessSocPct < maxAutoChargeSoc && chargeCeilingMw > 0.0;

                    var (plannedWindMw, plannedGridMw) = ComputeAutoArbitrageChargePlan(
                        emsRules.ChargeSourcePriority,
                        canChargeNow,
                        gridPriceMet,
                        chargeCeilingMw,
                        preBessFarmMw,
                        excessWindMw);

                    double totalPlannedChargeMw = plannedWindMw + plannedGridMw;
                    if (totalPlannedChargeMw > 0.05)
                    {
                        bessChargeMw = totalPlannedChargeMw;
                        farmUsedForBessMw = plannedWindMw;
                        bessGridImportMw = plannedGridMw;
                        activeBessCycledMw = totalPlannedChargeMw;
                        double deltaSoc = ((totalPlannedChargeMw * tickHours * bessOneWayEff) / bessCapacityMwh) * 100.0;
                        nextBessSocPct = Math.Clamp(nextBessSocPct + deltaSoc, 0.0, maxAutoChargeSoc);
                        bessCapturedCurtailMwh = Math.Min(surplusAboveCapMw, farmUsedForBessMw) * tickHours;
                        autoBalanceSubState = BessAutoBalanceSubState.CHARGING;
                    }
                    else if (dischargePriceMet && nextBessSocPct > minDischargeSoc && maxExportMw > 0.05)
                    {
                        double exportHeadroomMw = Math.Max(0.0, maxExportMw - preBessFarmMw);
                        double maxDischargeToFloorMw = ((nextBessSocPct - minDischargeSoc) / 100.0) * bessCapacityMwh * bessOneWayEff / Math.Max(1e-6, tickHours);
                        double dischargeMw = Math.Min(effectiveMaxDischargeMw, Math.Min(exportHeadroomMw, Math.Max(0.0, maxDischargeToFloorMw)));
                        if (dischargeMw > 0.0)
                        {
                            bessDischargeMw = dischargeMw;
                            activeBessCycledMw = dischargeMw;
                            double deltaSoc = ((dischargeMw * tickHours / bessOneWayEff) / bessCapacityMwh) * 100.0;
                            nextBessSocPct = Math.Clamp(nextBessSocPct - deltaSoc, minDischargeSoc, 100.0);
                            autoBalanceSubState = BessAutoBalanceSubState.DISCHARGING;
                        }
                        else
                        {
                            autoBalanceSubState = BessAutoBalanceSubState.IDLE;
                        }
                    }
                    else
                    {
                        autoBalanceSubState = BessAutoBalanceSubState.IDLE;
                    }
                }
                else
                {
                    if (!nextColdChargeLockout && excessWindMw > 0.05 && nextBessSocPct < maxAutoChargeSoc)
                    {
                        double chargeMw = Math.Min(chargeCeilingMw, excessWindMw);
                        if (chargeMw > 0.0)
                        {
                            bessChargeMw = chargeMw;
                            farmUsedForBessMw = chargeMw;
                            activeBessCycledMw = chargeMw;
                            double deltaSoc = ((chargeMw * tickHours * bessOneWayEff) / bessCapacityMwh) * 100.0;
                            nextBessSocPct = Math.Clamp(nextBessSocPct + deltaSoc, 0.0, maxAutoChargeSoc);
                            bessCapturedCurtailMwh = Math.Min(surplusAboveCapMw, chargeMw) * tickHours;
                            autoBalanceSubState = BessAutoBalanceSubState.CHARGING;
                        }
                        else
                        {
                            autoBalanceSubState = BessAutoBalanceSubState.IDLE;
                        }
                    }
                    else if (deficitDemandMw > 0.05 && nextBessSocPct > minDischargeSoc)
                    {
                        double maxDischargeToFloorMw = ((nextBessSocPct - minDischargeSoc) / 100.0) * bessCapacityMwh * bessOneWayEff / Math.Max(1e-6, tickHours);
                        double dischargeMw = Math.Min(effectiveMaxDischargeMw, Math.Min(deficitDemandMw, Math.Max(0.0, maxDischargeToFloorMw)));
                        if (dischargeMw > 0.0)
                        {
                            bessDischargeMw = dischargeMw;
                            activeBessCycledMw = dischargeMw;
                            double deltaSoc = ((dischargeMw * tickHours / bessOneWayEff) / bessCapacityMwh) * 100.0;
                            nextBessSocPct = Math.Clamp(nextBessSocPct - deltaSoc, minDischargeSoc, 100.0);
                            autoBalanceSubState = BessAutoBalanceSubState.DISCHARGING;
                        }
                        else
                        {
                            autoBalanceSubState = BessAutoBalanceSubState.IDLE;
                        }
                    }
                    else
                    {
                        autoBalanceSubState = BessAutoBalanceSubState.IDLE;
                    }
                }
            }
        }
        else if (bessMode is BessPcsMode.CHARGE_ARBITRAGE or BessPcsMode.CHARGE_CURTAILMENT
            && auxBusSource != AuxBusSource.BESS_ISLANDED_PCS)
        {
            if (nextColdChargeLockout || nextThermalAutoPaused)
            {
                // Keep manual mode selected while safety/thermal inhibit blocks active charging power flow.
            }
            else if (nextBessSocPct >= 99.999)
            {
                var previousChargeMode = bessMode;
                nextBessSocPct = 100.0;
                bessMode = BessPcsMode.IDLE;
                EmitBessFullChargeAutoIdleAlarm(emitted, input.Tick, previousChargeMode);
            }
            else
            {
                var previousChargeMode = bessMode;
                bool bessPathHealthy = bessAsset is not null
                    && bessAsset.BreakerClosed && !bessAsset.LotoLocked && !bessAsset.Faulted && !bessAsset.FireActive && !bessAsset.EmergencyLockout;
                bool canImportFromGrid = bessMode == BessPcsMode.CHARGE_ARBITRAGE
                    && bessPathHealthy
                    && substationChargePathAvailable;
                double maxChargeToFullMw = ((100.0 - nextBessSocPct) / 100.0) * bessCapacityMwh / Math.Max(1e-6, tickHours * bessOneWayEff);
                double availableSupplyMw = substationChargePathAvailable
                    ? (canImportFromGrid ? effectiveMaxChargeMw : Math.Max(0.0, preBessFarmMw))
                    : (bessPathHealthy ? dieselBessChargeSupplyMw : 0.0);
                double chargeMw = Math.Min(effectiveMaxChargeMw, Math.Min(availableSupplyMw, Math.Max(0.0, maxChargeToFullMw)));
                if (chargeMw > 0.0)
                {
                    bessChargeMw = chargeMw;
                    if (substationChargePathAvailable)
                    {
                        farmUsedForBessMw = Math.Min(Math.Max(0.0, preBessFarmMw), chargeMw);
                        dieselUsedForBessMw = 0.0;
                        bessGridImportMw = canImportFromGrid ? Math.Max(0.0, chargeMw - farmUsedForBessMw) : 0.0;
                    }
                    else
                    {
                        farmUsedForBessMw = 0.0;
                        bessGridImportMw = 0.0;
                        dieselUsedForBessMw = bessPathHealthy ? Math.Min(dieselBessChargeSupplyMw, chargeMw) : 0.0;
                    }
                    activeBessCycledMw = chargeMw;
                    double deltaSoc = ((chargeMw * tickHours * bessOneWayEff) / bessCapacityMwh) * 100.0;
                    nextBessSocPct = Math.Clamp(nextBessSocPct + deltaSoc, 0.0, 100.0);
                    bessCapturedCurtailMwh = Math.Min(surplusAboveCapMw, farmUsedForBessMw) * tickHours;
                    if (nextBessSocPct >= 99.999)
                    {
                        nextBessSocPct = 100.0;
                        bessMode = BessPcsMode.IDLE;
                        EmitBessFullChargeAutoIdleAlarm(emitted, input.Tick, previousChargeMode);
                    }
                }
            }
        }
        else if (bessMode is BessPcsMode.DISCHARGE_FIRM or BessPcsMode.DISCHARGE_ARBITRAGE)
        {
            if (nextThermalAutoPaused)
            {
                // Keep manual mode selected while soft Thermal Auto-Pause inhibits discharging.
            }
            else if (nextBessSocPct <= minDischargeSoc)
            {
                bessMode = BessPcsMode.IDLE;
            }
            else if (!substationOpen && !nextUtilityBlackout)
            {
                double headroomMw = Math.Max(0.0, maxExportMw - preBessFarmMw);
                double maxDischargeToFloorMw = ((nextBessSocPct - minDischargeSoc) / 100.0) * bessCapacityMwh * bessOneWayEff / Math.Max(1e-6, tickHours);
                double dischargeMw = Math.Min(effectiveMaxDischargeMw, Math.Min(headroomMw > 0.0 || activeCurtailmentCause == CurtailmentCause.NONE ? Math.Max(0.0, maxExportMw - Math.Min(preBessFarmMw, maxExportMw)) : 0.0, Math.Max(0.0, maxDischargeToFloorMw)));
                if (dischargeMw > 0.0)
                {
                    bessDischargeMw = dischargeMw;
                    activeBessCycledMw = dischargeMw;
                    double deltaSoc = ((dischargeMw * tickHours / bessOneWayEff) / bessCapacityMwh) * 100.0;
                    nextBessSocPct = Math.Clamp(nextBessSocPct - deltaSoc, minDischargeSoc, 100.0);
                }
            }
        }
        // BESS Black-Start draw uses centralized ATS load when actively feeding ATS; unit standby trickle when unused.
        bessAuxDrawMw = 0.0;
        if (bessMode == BessPcsMode.ISLANDED_BLACK_START
            && nextBessCapacityMwh > 0.01
            && !nextThermalLockout
            && IsAssetAvailable(assets, "BES-001")
            && IsBessAuxTieClosed(assets))
        {
            bessAuxDrawMw = auxBusSource == AuxBusSource.BESS_ISLANDED_PCS
                ? (atsBaseLoadKw / 1000.0)
                : (DispatchPricingPolicy.BessBlackStartStandbyKw / 1000.0);
            activeBessCycledMw = bessAuxDrawMw;
            double deltaSoc = ((bessAuxDrawMw * tickHours) / bessCapacityMwh) * 100.0;
            nextBessSocPct = Math.Clamp(nextBessSocPct - deltaSoc, 0.0, 100.0);
            if (nextBessSocPct <= 8.0)
            {
                bessMode = BessPcsMode.IDLE;
                bessAuxDrawMw = 0.0;
                if (auxBusSource == AuxBusSource.BESS_ISLANDED_PCS)
                {
                    bool gridAvailOnDrop = nextSubstationTier >= 1 && !nextUtilityBlackout && !substationOpen;
                    bool upsAvailOnDrop = IsUpsAvailableForAux(nextIsUpsBuilt, assets, nextUpsMode, nextUpsChargePct) && nextUpsOutputV >= 100.0;
                    if (gridAvailOnDrop && nextAtsMode != AtsTransferMode.MANUAL_BESS)
                    {
                        auxBusSource = AuxBusSource.GRID_STATION_SERVICE;
                    }
                    else if (nextAtsMode != AtsTransferMode.MANUAL_BESS && tryStartDieselGenerator("BESS depletion ATS transfer"))
                    {
                        auxBusSource = AuxBusSource.BACKUP_DIESEL_GENERATOR;
                        nextDieselAtsAutoStarted = true;
                        nextDieselAtsRetransferTicks = 0;
                    }
                    else if (nextAtsMode != AtsTransferMode.MANUAL_BESS && upsAvailOnDrop)
                    {
                        auxBusSource = AuxBusSource.UPS_BATTERY;
                        nextDieselAtsStartDelayTicks = DispatchPricingPolicy.DieselAtsStartDelayMinutes;
                        justEnteredUpsThisTick = true;
                    }
                    else
                    {
                        triggerStationBlackoutLockout("BESS depleted and backup sources unavailable");
                        atsBaseLoadKw = 0.0;
                    }
                }
            }
        }
    }

    private static void AdvanceAuxBusRuntimeAndStarterBattery(
        EngineTickInput input,
        List<ElectricalAssetState> assets,
        IReadOnlyList<string> currentUpgrades,
        List<EventEnvelope> emitted,
        bool nextIsDieselBuilt,
        bool nextIsUpsBuilt,
        AuxUnitOperatingMode nextUpsMode,
        int nextUpsEnergizeTicks,
        AtsTransferMode nextAtsMode,
        bool nextUtilityBlackout,
        bool substationOpen,
        bool justEnteredUpsThisTick,
        double tickHours,
        double dieselBurnScale,
        double dieselUsedForBessMw,
        double dieselBessChargeHeadroomMw,
        double atsBaseLoadKw,
        int nextDieselTestTicks,
        Func<string, bool> tryStartDieselGenerator,
        Action<string> triggerStationBlackoutLockout,
        ref AuxBusSource auxBusSource,
        ref AuxUnitOperatingMode nextDieselMode,
        ref double nextDieselOutputV,
        ref double nextUpsChargePct,
        ref double nextDieselFuelPct,
        ref double nextDieselTotalHours,
        ref double nextDieselServiceHours,
        ref double nextDieselHealthPct,
        ref double nextDieselLifespanPct,
        ref bool nextDieselLocked,
        ref bool nextDieselAtsAutoStarted,
        ref int nextDieselAtsRetransferTicks,
        ref int nextDieselAtsStartDelayTicks,
        ref int nextDieselSpoolUpTicks,
        ref bool dieselSpoolUpJustStartedThisTick,
        ref double nextDieselStarterBattV,
        out bool genManualRunLive,
        out double dieselBessChargeLoadRatio,
        out double dieselFuelLoadMultiplier)
    {
        // Advance Aux Bus fuel / runtime / service interval / UPS charge & BESS thermal / SoH / off-gas escalation loop (BL-005 / BL-104 / BL-116).
        genManualRunLive = nextIsDieselBuilt
            && nextDieselMode == AuxUnitOperatingMode.START_RUN
            && nextDieselSpoolUpTicks == 0
            && nextDieselFuelPct > 0.5
            && !nextDieselLocked
            && !assets.Any(static a => string.Equals(a.AssetId, "GEN-001", StringComparison.OrdinalIgnoreCase) && (a.LotoLocked || a.Faulted || a.FireActive || a.EmergencyLockout));
        dieselBessChargeLoadRatio = 0.0;
        dieselFuelLoadMultiplier = 1.0;
        if (auxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR)
        {
            dieselBessChargeLoadRatio = dieselUsedForBessMw > 0.0
                ? Math.Clamp(dieselUsedForBessMw / Math.Max(0.01, dieselBessChargeHeadroomMw), 0.0, 1.0)
                : 0.0;
            double dieselStrainPenaltyScale = ComputeDieselBessStrainPenaltyScale(currentUpgrades);
            dieselFuelLoadMultiplier = 1.0 + (DispatchPricingPolicy.DieselBessChargeMaxExtraFuelMultiplier * dieselBessChargeLoadRatio * dieselStrainPenaltyScale);
            double dieselServiceWearMultiplier = 1.0 + (DispatchPricingPolicy.DieselBessChargeMaxExtraServiceWearMultiplier * dieselBessChargeLoadRatio * dieselStrainPenaltyScale);
            double dieselLifespanWearMultiplier = 1.0 + (DispatchPricingPolicy.DieselBessChargeMaxExtraLifespanWearMultiplier * dieselBessChargeLoadRatio * dieselStrainPenaltyScale);

            if (nextIsUpsBuilt && nextUpsMode == AuxUnitOperatingMode.AUTO_STANDBY && IsAssetAvailable(assets, "UPS-001"))
            {
                nextUpsChargePct = Math.Min(100.0, Math.Round(nextUpsChargePct + (25.0 * tickHours), 2));
            }
            nextDieselFuelPct = Math.Max(0.0, Math.Round(nextDieselFuelPct - (DispatchPricingPolicy.DieselFuelBurnPctPerHour * tickHours * dieselBurnScale * dieselFuelLoadMultiplier), 4));
            nextDieselTotalHours = Math.Round(nextDieselTotalHours + tickHours, 4);
            nextDieselServiceHours = Math.Round(nextDieselServiceHours + (tickHours * dieselServiceWearMultiplier), 4);
            nextDieselHealthPct = Math.Max(0.0, Math.Round(100.0 * (1.0 - (nextDieselServiceHours / DispatchPricingPolicy.DieselServiceIntervalHours)), 2));
            double lifespanDropPct = (tickHours / DispatchPricingPolicy.DieselLifespanHours) * 100.0 * dieselLifespanWearMultiplier;
            nextDieselLifespanPct = Math.Max(0.0, Math.Round(nextDieselLifespanPct - lifespanDropPct, 4));

            if (nextDieselLifespanPct <= 0.0)
            {
                nextDieselLocked = true;
                emitted.Add(new EventEnvelope(
                    EventId: $"dsl-life-trip-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: "DIESEL_GEN_OVERHAUL_REQUIRED",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "AUX-404",
                    Summary: "SUB-001: Backup diesel generator shut down. Cumulative engine lifespan exhausted (0.0%); major overhaul required.",
                    Metadata: OtMetadata.ForSensor(PlantSensorIds.GenDslHrs, PlantControllerIds.GenRtuAux)));
                if (nextUtilityBlackout || substationOpen)
                {
                    triggerStationBlackoutLockout("backup diesel cumulative engine lifespan exhausted");
                }
                else
                {
                    auxBusSource = AuxBusSource.GRID_STATION_SERVICE;
                    nextDieselAtsAutoStarted = false;
                    nextDieselAtsRetransferTicks = 0;
                }
            }
            else if (nextDieselServiceHours >= DispatchPricingPolicy.DieselServiceIntervalHours)
            {
                nextDieselLocked = true;
                emitted.Add(new EventEnvelope(
                    EventId: $"dsl-svc-trip-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: "DIESEL_GEN_SERVICE_LOCKOUT",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "AUX-404",
                    Summary: "SUB-001: Backup diesel generator shut down after exceeding 720-hour (30-day) continuous service limit.",
                    Metadata: OtMetadata.ForSensor(PlantSensorIds.GenDslHrs, PlantControllerIds.GenRtuAux)));
                if (nextUtilityBlackout || substationOpen)
                {
                    triggerStationBlackoutLockout("backup diesel 30-day service limit exceeded");
                }
                else
                {
                    auxBusSource = AuxBusSource.GRID_STATION_SERVICE;
                    nextDieselAtsAutoStarted = false;
                    nextDieselAtsRetransferTicks = 0;
                }
            }
            else if (nextDieselFuelPct <= 0.0)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"dsl-fuel-empty-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: "DIESEL_GEN_FUEL_DEPLETED",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "AUX-401",
                    Summary: "SUB-001: Backup diesel generator shut down. Fuel tank depleted (0.0%).",
                    Metadata: OtMetadata.ForSensor(PlantSensorIds.GenAuxDsl, PlantControllerIds.GenRtuAux)));
                if (nextUtilityBlackout || substationOpen)
                {
                    triggerStationBlackoutLockout("backup diesel fuel depleted");
                }
                else
                {
                    auxBusSource = AuxBusSource.GRID_STATION_SERVICE;
                    nextDieselAtsAutoStarted = false;
                    nextDieselAtsRetransferTicks = 0;
                }
            }
        }
        else if (auxBusSource == AuxBusSource.UPS_BATTERY)
        {
            nextUpsChargePct = Math.Max(0.0, Math.Round(nextUpsChargePct - (ComputeUpsDischargeRatePctPerHour(currentUpgrades, atsBaseLoadKw) * tickHours), 2));
            if (nextUpsChargePct <= 0.0 || !IsUpsAvailableForAux(nextIsUpsBuilt, assets, nextUpsMode, nextUpsChargePct))
            {
                triggerStationBlackoutLockout("station 125 V UPS battery depleted or isolated before backup power synchronized");
            }
            else if (!justEnteredUpsThisTick
                && nextDieselSpoolUpTicks == 0
                && nextDieselAtsStartDelayTicks > 0
                && nextAtsMode == AtsTransferMode.AUTO
                && nextIsDieselBuilt
                && nextDieselMode != AuxUnitOperatingMode.IDLE_OFF)
            {
                nextDieselAtsStartDelayTicks = Math.Max(0, nextDieselAtsStartDelayTicks - Math.Max(1, input.SimulatedMinutesPerTick));
                if (nextDieselAtsStartDelayTicks <= 0)
                {
                    if (tryStartDieselGenerator("ATS transfer"))
                    {
                        nextDieselSpoolUpTicks = 3;
                        dieselSpoolUpJustStartedThisTick = true;
                        nextDieselAtsAutoStarted = true;
                        nextDieselAtsRetransferTicks = 0;
                        emitted.Add(new EventEnvelope(
                            EventId: $"ats-auto-diesel-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.PLANT_BESS_GRID,
                            TargetEntityId: "SUB-001",
                            EventType: "AUX_BUS_ATS_AUTO_DIESEL",
                            Severity: AlarmSeverity.ADVISORY,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "GRID-205",
                            Summary: "SUB-001: Substation ATS auto-started backup diesel generator after 125 V UPS confirmation window; engine cranking and synchronizing.",
                            Metadata: OtMetadata.ForSensor(PlantSensorIds.GenDslRun, PlantControllerIds.GenRtuAux)));
                    }
                }
            }
        }
        else if (auxBusSource is AuxBusSource.GRID_STATION_SERVICE or AuxBusSource.BESS_ISLANDED_PCS
            && nextIsUpsBuilt
            && nextUpsMode == AuxUnitOperatingMode.AUTO_STANDBY
            && IsAssetAvailable(assets, "UPS-001"))
        {
            nextUpsChargePct = Math.Min(100.0, Math.Round(nextUpsChargePct + (25.0 * tickHours), 2));
        }

        // UPS manual START_RUN inverter parasitic trickle draw (1.0%/hr) when energized but not selected by ATS.
        if (auxBusSource != AuxBusSource.UPS_BATTERY
            && nextIsUpsBuilt
            && nextUpsMode == AuxUnitOperatingMode.START_RUN
            && nextUpsEnergizeTicks == 0
            && nextUpsChargePct > 0.0
            && IsAssetAvailable(assets, "UPS-001"))
        {
            nextUpsChargePct = Math.Max(0.0, Math.Round(nextUpsChargePct - (DispatchPricingPolicy.UpsStandbyTricklePctPerHour * tickHours), 2));
        }

        // Unloaded manual START_RUN burns light idle fuel and advances runtime/service hours while keeping ATS untouched.
        if (auxBusSource != AuxBusSource.BACKUP_DIESEL_GENERATOR && genManualRunLive)
        {
            AdvanceDieselUnloadedManualRun(
                input.Tick, tickHours, dieselBurnScale, emitted,
                ref nextDieselMode, ref nextDieselOutputV,
                ref nextDieselFuelPct, ref nextDieselTotalHours,
                ref nextDieselServiceHours, ref nextDieselHealthPct, ref nextDieselLifespanPct,
                ref nextDieselLocked);
        }

        // BL-116 / BL-133: Starting battery lifecycle — paused only while GEN-001 is unbuilt.
        if (nextIsDieselBuilt)
        {
            bool dieselChargingStarterBattery = auxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR
                || nextDieselTestTicks > 0
                || nextDieselSpoolUpTicks > 0
                || (genManualRunLive && nextDieselFuelPct > 0.5 && !nextDieselLocked);
            if (dieselChargingStarterBattery)
            {
                nextDieselStarterBattV = Math.Min(
                    DispatchPricingPolicy.DieselStarterBatteryFullChargeV,
                    Math.Round(nextDieselStarterBattV + (DispatchPricingPolicy.DieselStarterBatteryAlternatorChargeVPerHour * tickHours), 6));
            }
            else
            {
                nextDieselStarterBattV = Math.Max(
                    16.0,
                    Math.Round(nextDieselStarterBattV - ((DispatchPricingPolicy.DieselStarterBatteryIdleDecayVPerDay / 24.0) * tickHours), 6));
            }
        }
    }

    private PlantFinancialSettlementResult SettleTickFinancials(
        EngineTickInput input,
        PlantBessGridState prev,
        WeatherSiteState weatherNow,
        IReadOnlyList<string> currentUpgrades,
        double preBessFarmMw,
        double farmUsedForBessMw,
        double paidExportMw,
        double bessGridImportMw,
        double nextSpotPrice,
        double tickHours,
        bool nextUtilityBlackout,
        double bessExpansionCapexUsd,
        double rampViolationPenaltyUsd,
        double debugCashDeltaUsd,
        double? debugCashOverrideUsd,
        List<EventEnvelope> emitted)
    {
        // Settle all work-order maintenance costs, construction CapEx, staging cancellation fees, compliance/regulatory fines,
        // LOTO breach fines, aborted-work penalties, municipal authority fines, and BL-024 security losses/forensic recoveries
        // into mutually exclusive accounting buckets so every settled dollar reconciles 1:1 with the financial ledger.
        double maintenanceEventCostUsd = 0.0;
        double capexEventCostUsd = 0.0;
        double penaltyEventCostUsd = 0.0;
        double securityForensicRecoveryUsd = 0.0;
        foreach (var ev in input.IncomingEvents)
        {
            if (ev.Metadata is null
                || !ev.Metadata.TryGetValue("costUsd", out string? rawCost)
                || !double.TryParse(rawCost, CultureInfo.InvariantCulture, out double cost)
                || cost <= 0.0)
            {
                continue;
            }

            if (ev.EventType is "WORK_ORDER_COMPLETED"
                or "WORK_ORDER_UPFRONT_COST"
                or "WORK_ORDER_CANCELLED"
                or "PARTS_EXPEDITE_FEE"
                or "CRANE_STANDBY_FEE")
            {
                maintenanceEventCostUsd += cost;
            }
            else if (ev.EventType is "CONSTRUCTION_CAPEX"
                or "BEARING_REPLACEMENT_PROJECT_STARTED"
                or "SUBSTATION_UPGRADE_CAPEX"
                or "BESS_CONSTRUCTION_CAPEX"
                or "PLANT_UPGRADE_CAPEX"
                or "PLANT_CREW_HIRED"
                or "CREW_POSITION_POSTED")
            {
                capexEventCostUsd += cost;
            }
            else if (ev.EventType is "COMPLIANCE_FINE_LEVIED"
                or "LOTO_BREACH_EMERGENCY"
                or "OSHA_LOTO_PROCEDURAL_VIOLATION"
                or "WORK_ORDER_ABORTED_PENALTY"
                or "AUTHORITY_FALSE_DISPATCH_FINE"
                or "SECURITY_FINANCIAL_LOSS"
                or "PROTEST_REGULATORY_FINE"
                or "WILDLIFE_PROTECTED_SPECIES_FINE"
                or "SHADOW_FLICKER_PERMIT_FINE"
                or "FAA_AVIATION_BEACON_FINE")
            {
                penaltyEventCostUsd += cost;
            }
        }

        foreach (var ev in input.IncomingEvents.Where(static e => e.EventType is "SECURITY_FORENSIC_RECOVERY" or "WORK_ORDER_UPFRONT_REFUND" or "CREW_POSITION_CANCELLED"))
        {
            if (ev.Metadata is not null)
            {
                string key = ev.EventType is "WORK_ORDER_UPFRONT_REFUND" or "CREW_POSITION_CANCELLED" ? "refundUsd" : "recoveryUsd";
                if (ev.Metadata.TryGetValue(key, out string? rawRec)
                    && double.TryParse(rawRec, CultureInfo.InvariantCulture, out double rec))
                {
                    securityForensicRecoveryUsd += rec;
                }
            }
        }

        int commissionedTurbines = input.ReadOnlyWorld.TurbineFleet.Turbines.Count;
        // BL-047 + Grid Arbitrage: Wind export settles by PPA vs. Spot split; BESS discharge settles at 100% Spot price;
        // Grid-to-BESS import settles at 100% Spot price (positive = OpEx cost; negative = revenue earned absorbing oversupply).
        double ppaShare = Math.Clamp(_market.PpaShareRatio, 0.0, 1.0);
        double ppaPrice = Math.Max(0.0, _market.PpaPriceUsdPerMwh);
        double windNetExportMw = Math.Max(0.0, preBessFarmMw - farmUsedForBessMw);
        double paidWindMw = Math.Min(paidExportMw, windNetExportMw);
        double paidBessDischargeMw = Math.Max(0.0, paidExportMw - paidWindMw);
        double paidWindMwh = paidWindMw * tickHours;
        double paidBessDischargeMwh = paidBessDischargeMw * tickHours;
        double gridImportMwh = bessGridImportMw * tickHours;
        double gridImportChargeUsd = gridImportMwh * nextSpotPrice;
        double gridImportOpexUsd = Math.Max(0.0, gridImportChargeUsd);
        double gridImportCreditUsd = gridImportChargeUsd < 0.0 ? -gridImportChargeUsd : 0.0;
        // BL-072: 138 kV POI Reactive Power / Voltage Support & Ancillary Revenue (WindFREE™ / STATCOM)
        double poiReactiveTargetMvar = 0.0;
        double poiReactiveSupportMvar = 0.0;
        double poiVoltagePu = 1.0;
        double ancillaryReactiveRevenueUsd = 0.0;
        double voltageDeviationPenaltyUsd = 0.0;
        if (!nextUtilityBlackout && commissionedTurbines > 0)
        {
            bool calmLull = weatherNow.FreeStreamWindSpeedMps is > 0.1 and < 3.5;
            bool stormHighWind = weatherNow.FreeStreamWindSpeedMps >= 22.0;
            poiReactiveTargetMvar = (calmLull || stormHighWind)
                ? Math.Round(Math.Clamp(commissionedTurbines * 0.95, 2.5, 10.0), 2)
                : Math.Round(Math.Clamp(commissionedTurbines * 0.25, 0.8, 3.0), 2);
            poiReactiveSupportMvar = Math.Round(
                input.ReadOnlyWorld.TurbineFleet.Turbines.Sum(static t => t.ReactivePowerMvar), 2);
            double unmetMvar = poiReactiveTargetMvar - poiReactiveSupportMvar;
            poiVoltagePu = Math.Round(Math.Clamp(1.0 - (unmetMvar * 0.011), 0.90, 1.10), 4);

            // Ancillary grid-support revenue ($6.50 / MVArh) for aligned reactive power support
            double alignedMvar = Math.Sign(poiReactiveTargetMvar) == Math.Sign(poiReactiveSupportMvar)
                ? Math.Min(Math.Abs(poiReactiveTargetMvar) * 1.25, Math.Abs(poiReactiveSupportMvar))
                : 0.0;
            if (alignedMvar >= 0.05)
            {
                ancillaryReactiveRevenueUsd = Math.Round(alignedMvar * 6.50 * tickHours, 2);
            }

            // Utility POI voltage deviation penalty (GRID-210, resolved collision with ISO Capacity Call GRID-209)
            if ((calmLull || stormHighWind) && Math.Abs(poiVoltagePu - 1.0) >= 0.05)
            {
                voltageDeviationPenaltyUsd = Math.Round(120.0 * tickHours, 2);
                if (Math.Abs(prev.PoiVoltagePu - 1.0) < 0.05)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"grid-210-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "SUB-001",
                        EventType: "POI_VOLTAGE_DEVIATION_PENALTY",
                        Severity: AlarmSeverity.WARNING,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "GRID-210",
                        Summary: $"138 kV POI bus voltage at {poiVoltagePu:F3} p.u. (nominal band 0.950 to 1.050 p.u.; reactive deficit {unmetMvar:F1} MVAr).",
                        Metadata: OtMetadata.ForSensor(
                            PlantSensorIds.SubPoiKv,
                            PlantControllerIds.SubIedPoi,
                            readingDisplay: $"{poiVoltagePu:F3} p.u. (band 0.950..1.050)")));
                }
            }
        }

        double collectorEffBonus = ComputeCollectorEfficiencyBonusFactor(currentUpgrades);
        double revCaptureMult = ComputeRevenueCaptureMultiplier(currentUpgrades);
        double hqDailyTourRevUsd = UpgradeCatalog.ComputeTotalDailyTourRevenueUsd(currentUpgrades) * (tickHours / 24.0);
        double hqHourlyStaffOpexUsd = UpgradeCatalog.ComputeTotalHqHourlyOverheadUsd(currentUpgrades) * tickHours;
        double totalActiveMwForPtc = 0.0;
        double ptcEligibleMw = 0.0;
        foreach (var t in input.ReadOnlyWorld.TurbineFleet.Turbines)
        {
            double activeMw = Math.Max(0.0, t.ActivePowerMw);
            totalActiveMwForPtc += activeMw;
            if (t.OperatingHours < ExpansionPricingPolicy.FederalPtcEligibilityOperatingHours)
            {
                ptcEligibleMw += activeMw;
            }
        }
        double ptcEligibleShare = totalActiveMwForPtc > 0.001
            ? Math.Clamp(ptcEligibleMw / totalActiveMwForPtc, 0.0, 1.0)
            : 1.0;
        double tickPtcRevenueUsd = paidWindMwh * collectorEffBonus * ptcEligibleShare * ExpansionPricingPolicy.FederalPtcUsdPerMwh;
        double tickRecRevenueUsd = paidWindMwh * collectorEffBonus * Math.Max(0.0, _market.StateRecUsdPerMwh);
        double bessDischargeSpotRevenueUsd = paidBessDischargeMwh * nextSpotPrice * revCaptureMult;
        double arbitrageNetProfitUsd = bessDischargeSpotRevenueUsd - gridImportChargeUsd;
        double tickRevenueUsd = ((((paidWindMwh * collectorEffBonus * ppaShare * ppaPrice)
            + (paidWindMwh * collectorEffBonus * (1.0 - ppaShare) * nextSpotPrice)
            + (paidBessDischargeMwh * nextSpotPrice)) * revCaptureMult)
            + tickPtcRevenueUsd
            + tickRecRevenueUsd
            + gridImportCreditUsd
            + ancillaryReactiveRevenueUsd
            + hqDailyTourRevUsd);
        double fixedOpexHqMult = ComputeBaseFixedOpexMultiplier(currentUpgrades);
        double turbineFixedOmUsd = 0.0;
        if (_economy.CrewPayrollMultiplier > 0.0)
        {
            foreach (var t in input.ReadOnlyWorld.TurbineFleet.Turbines)
            {
                double annualOpexUsd = (_turbineModels is not null
                        && _turbineModels.TryGetValue(t.ModelId, out var modelPreset)
                        && modelPreset.BaseAnnualOpexUsd > 0.0)
                    ? modelPreset.BaseAnnualOpexUsd
                    : (t.RatedPowerMw * 40_000.0);
                turbineFixedOmUsd += (annualOpexUsd / 8_760.0) * (0.75 + (0.25 * _economy.CrewPayrollMultiplier)) * tickHours;
            }
        }
        double baseOpexUsd = (turbineFixedOmUsd * fixedOpexHqMult) + hqHourlyStaffOpexUsd;
        // BL-110 / BL-108: Universal tiered hourly payroll for ALL active plant field crews (CFO Office discount applies to both base O&M and payroll).
        double extraCrewPayrollUsd = _economy.CrewPayrollMultiplier <= 0.0
            ? 0.0
            : (input.ReadOnlyWorld.WorkEmergency.CrewRoster ?? Array.Empty<CrewUnitState>())
                .Where(static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE && !c.IsRemoteMutualAid)
                .Sum(c => (c.HourlyPayrollUsd > 0.0
                    ? c.HourlyPayrollUsd
                    : CrewExperiencePolicy.ComputeScaledHourlyPayrollUsd(c.ExperienceTier, _economy.CrewPayrollMultiplier)) * tickHours)
                * fixedOpexHqMult;
        double settledRevenueUsd = Math.Round(tickRevenueUsd, 2);
        double settledPtcRevenueUsd = Math.Round(tickPtcRevenueUsd, 2);
        double settledRecRevenueUsd = Math.Round(tickRecRevenueUsd, 2);
        double settledBaseAndPayrollOpexUsd = Math.Round(baseOpexUsd + extraCrewPayrollUsd + gridImportOpexUsd, 2);
        double settledMaintenanceUsd = Math.Round(maintenanceEventCostUsd, 2);
        double settledCapexUsd = Math.Round(capexEventCostUsd + bessExpansionCapexUsd, 2);
        double settledPenaltyUsd = Math.Round(penaltyEventCostUsd + rampViolationPenaltyUsd + voltageDeviationPenaltyUsd, 2);
        double settledOperatingOpexUsd = Math.Round(settledBaseAndPayrollOpexUsd + settledMaintenanceUsd + settledPenaltyUsd, 2);
        double settledCashAdjustmentUsd = Math.Round(securityForensicRecoveryUsd + debugCashDeltaUsd, 2);
        double settledCashBalanceUsd = Math.Round(
            prev.CashBalanceUsd
            + settledRevenueUsd
            + settledCashAdjustmentUsd
            - settledBaseAndPayrollOpexUsd
            - settledMaintenanceUsd
            - settledCapexUsd
            - settledPenaltyUsd, 2);
        if (debugCashOverrideUsd.HasValue)
        {
            double targetCash = Math.Round(debugCashOverrideUsd.Value, 2);
            settledCashAdjustmentUsd = Math.Round(settledCashAdjustmentUsd + (targetCash - settledCashBalanceUsd), 2);
            settledCashBalanceUsd = targetCash;
        }
        return new PlantFinancialSettlementResult(
            PpaShare: ppaShare,
            PpaPrice: ppaPrice,
            GridImportChargeUsd: gridImportChargeUsd,
            PoiReactiveTargetMvar: poiReactiveTargetMvar,
            PoiReactiveSupportMvar: poiReactiveSupportMvar,
            PoiVoltagePu: poiVoltagePu,
            AncillaryReactiveRevenueUsd: ancillaryReactiveRevenueUsd,
            SettledRevenueUsd: settledRevenueUsd,
            SettledPtcRevenueUsd: settledPtcRevenueUsd,
            SettledRecRevenueUsd: settledRecRevenueUsd,
            PaidExportMwh: paidExportMw * tickHours,
            ArbitrageNetProfitUsd: arbitrageNetProfitUsd,
            SettledBaseAndPayrollOpexUsd: settledBaseAndPayrollOpexUsd,
            SettledMaintenanceUsd: settledMaintenanceUsd,
            SettledCapexUsd: settledCapexUsd,
            SettledPenaltyUsd: settledPenaltyUsd,
            SettledOperatingOpexUsd: settledOperatingOpexUsd,
            SettledCashAdjustmentUsd: settledCashAdjustmentUsd,
            SettledCashBalanceUsd: settledCashBalanceUsd);
    }
}
