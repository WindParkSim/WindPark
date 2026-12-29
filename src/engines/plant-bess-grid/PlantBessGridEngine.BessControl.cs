using System.Globalization;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;

namespace WindPark.Engines.PlantBessGrid;

public sealed partial class PlantBessGridEngine
{
    public const double BessColdChargeLockoutC = 5.0;
    public const double BessColdChargeResumeC = 8.0;
    public const double BessThermalPauseHysteresisC = 2.0;
    public const double BessSweetSpotMinC = 18.0;
    public const double BessSweetSpotMaxC = 25.0;

    public sealed record BessThermalLoopOutput(
        BessThermalLoopMode EffectiveMode,
        BessThermalLoopState State,
        double LoadKw,
        double TargetBaselineTempC,
        double CoolantFlowPct,
        double HvacWearMultiplier);

    /// <summary>
    /// Symmetric temperature-dependent BESS round-trip efficiency:
    /// 90.0% in 18-25 °C sweet spot (10% loss), dropping smoothly to 85.0% at &lt;= 0 °C or &gt;= 48 °C (15% loss).
    /// BESS_PCS_EFFICIENCY upgrade grants an additive +2.0% bonus (87.0%..92.0%).
    /// </summary>
    public static double ComputeBessRoundTripEfficiency(
        double avgRackTempC,
        IReadOnlyList<string> installedUpgrades)
    {
        double penalty;
        if (avgRackTempC >= BessSweetSpotMinC && avgRackTempC <= BessSweetSpotMaxC)
        {
            penalty = 0.0;
        }
        else if (avgRackTempC > BessSweetSpotMaxC)
        {
            double hotNorm = Math.Clamp((avgRackTempC - BessSweetSpotMaxC) / (48.0 - BessSweetSpotMaxC), 0.0, 1.0);
            penalty = 0.05 * hotNorm;
        }
        else
        {
            double coldNorm = Math.Clamp((BessSweetSpotMinC - avgRackTempC) / BessSweetSpotMinC, 0.0, 1.0);
            penalty = 0.05 * coldNorm;
        }

        double upgradeBonus = installedUpgrades.Contains("BESS_PCS_EFFICIENCY", StringComparer.OrdinalIgnoreCase)
            ? 0.02
            : 0.0;
        return Math.Round(Math.Clamp((0.90 - penalty) + upgradeBonus, 0.85, 0.92), 4);
    }

    public static double ComputeBessOneWayEfficiency(
        double avgRackTempC,
        IReadOnlyList<string> installedUpgrades) =>
        Math.Sqrt(ComputeBessRoundTripEfficiency(avgRackTempC, installedUpgrades));

    public static BessThermalLoopOutput EvaluateBessThermalLoop(
        BessEmsRules emsRules,
        IReadOnlyList<BessRackTelemetry> racks,
        double fallbackRackTempC,
        double ambientTempC,
        double recentLoadMw,
        double bessCapacityMwh,
        bool hasInstalledBess,
        bool isBesLotoLocked,
        bool isAuxDeEnergized,
        bool hvacFaulted,
        IReadOnlyList<string> installedUpgrades)
    {
        if (!hasInstalledBess || isBesLotoLocked || isAuxDeEnergized || emsRules.ThermalLoopMode == BessThermalLoopMode.IDLE_OFF)
        {
            return new BessThermalLoopOutput(
                EffectiveMode: BessThermalLoopMode.IDLE_OFF,
                State: BessThermalLoopState.OFF,
                LoadKw: 0.0,
                TargetBaselineTempC: ambientTempC,
                CoolantFlowPct: 0.0,
                HvacWearMultiplier: 0.0);
        }

        if (hvacFaulted)
        {
            return new BessThermalLoopOutput(
                EffectiveMode: emsRules.ThermalLoopMode,
                State: BessThermalLoopState.FAULT,
                LoadKw: 12.0,
                TargetBaselineTempC: Math.Max(fallbackRackTempC, ambientTempC),
                CoolantFlowPct: 22.0,
                HvacWearMultiplier: 1.0);
        }

        double avgTempC = racks.Count > 0 ? racks.Average(static r => r.RackTempC) : fallbackRackTempC;
        double chillerOffsetC = ComputeBessChillerOffsetC(installedUpgrades);
        double recentCRate = Math.Abs(recentLoadMw) / Math.Max(1.0, bessCapacityMwh);
        bool isMax = emsRules.ThermalLoopMode == BessThermalLoopMode.MAXIMUM;
        double wearMult = isMax ? 1.6 : 1.0;

        // Bidirectional heating in cold climates (e.g., Michigan winter) to keep LFP cells near 20-22 °C.
        bool needsHeating = avgTempC < 19.5 || (ambientTempC < 12.0 && avgTempC <= 21.5);
        bool needsCooling = !needsHeating && (avgTempC > 23.0 || recentCRate > 0.05 || ambientTempC > 24.0);

        if (needsHeating)
        {
            double heatTargetC = isMax ? 22.0 : 20.5;
            double delta = Math.Clamp((heatTargetC - ambientTempC) / 36.0, 0.25, 1.0);
            double upgradeHeatBonus = chillerOffsetC < 0.0 ? 0.85 : 1.0;
            double loadKw = isMax
                ? Math.Round(75.0 * upgradeHeatBonus, 1)
                : Math.Round((22.0 + (34.0 * delta)) * upgradeHeatBonus, 1);
            double flowPct = isMax ? 100.0 : Math.Round(Math.Clamp(72.0 + (20.0 * delta), 65.0, 95.0), 1);
            return new BessThermalLoopOutput(
                EffectiveMode: emsRules.ThermalLoopMode,
                State: BessThermalLoopState.HEATING,
                LoadKw: loadKw,
                TargetBaselineTempC: heatTargetC,
                CoolantFlowPct: flowPct,
                HvacWearMultiplier: wearMult);
        }

        if (needsCooling)
        {
            double coolTargetC = isMax
                ? Math.Clamp(18.5 + (chillerOffsetC * 0.4) + Math.Max(0.0, (ambientTempC - 30.0) * 0.22), 16.0, 28.0)
                : Math.Clamp(21.5 + (chillerOffsetC * 0.5) + Math.Max(0.0, (ambientTempC - 22.0) * 0.22), 18.0, 34.0);
            double coolScale = Math.Clamp(((ambientTempC - 20.0) / 22.0) + (recentCRate * 0.7), 0.15, 1.0);
            double loadKw = isMax
                ? 78.0
                : Math.Round(18.0 + (30.0 * coolScale), 1);
            double flowPct = isMax ? 100.0 : Math.Round(Math.Clamp(85.0 + (15.0 * coolScale), 75.0, 100.0), 1);
            return new BessThermalLoopOutput(
                EffectiveMode: emsRules.ThermalLoopMode,
                State: BessThermalLoopState.COOLING,
                LoadKw: loadKw,
                TargetBaselineTempC: coolTargetC,
                CoolantFlowPct: flowPct,
                HvacWearMultiplier: wearMult);
        }

        double standbyLoadKw = isMax ? 42.0 : 10.0;
        double standbyFlowPct = isMax ? 100.0 : 60.0;
        return new BessThermalLoopOutput(
            EffectiveMode: emsRules.ThermalLoopMode,
            State: BessThermalLoopState.STANDBY,
            LoadKw: standbyLoadKw,
            TargetBaselineTempC: 21.5,
            CoolantFlowPct: standbyFlowPct,
            HvacWearMultiplier: isMax ? 1.3 : 0.8);
    }

    private static BessEmsRules ParseBessEmsRulesCommand(
        CommandEnvelope cmd,
        BessEmsRules current)
    {
        bool autoEnabled = cmd.Payload.TryGetValue("autoArbitrageEnabled", out var rawAuto)
            ? string.Equals(rawAuto, "true", StringComparison.OrdinalIgnoreCase)
            : current.AutoArbitrageEnabled;
        double chargeBelow = cmd.Payload.TryGetValue("chargeBelowUsdPerMwh", out var rawCharge)
            && double.TryParse(rawCharge, CultureInfo.InvariantCulture, out var parsedCharge)
            ? Math.Clamp(parsedCharge, -100.0, 250.0)
            : current.ChargeBelowUsdPerMwh;
        double dischargeAbove = cmd.Payload.TryGetValue("dischargeAboveUsdPerMwh", out var rawDis)
            && double.TryParse(rawDis, CultureInfo.InvariantCulture, out var parsedDis)
            ? Math.Clamp(parsedDis, chargeBelow + 1.0, 400.0)
            : Math.Max(chargeBelow + 1.0, current.DischargeAboveUsdPerMwh);
        double reserveFloor = cmd.Payload.TryGetValue("reserveSocFloorPct", out var rawFloor)
            && double.TryParse(rawFloor, CultureInfo.InvariantCulture, out var parsedFloor)
            ? Math.Clamp(parsedFloor, 10.0, 90.0)
            : Math.Clamp(current.ReserveSocFloorPct, 10.0, 90.0);
        double maxAutoSoc = cmd.Payload.TryGetValue("maxAutoSocPct", out var rawMaxSoc)
            && double.TryParse(rawMaxSoc, CultureInfo.InvariantCulture, out var parsedMaxSoc)
            ? Math.Clamp(parsedMaxSoc, Math.Min(100.0, reserveFloor + 5.0), 100.0)
            : Math.Clamp(current.MaxAutoSocPct, Math.Min(100.0, reserveFloor + 5.0), 100.0);
        var priority = cmd.Payload.TryGetValue("chargeSourcePriority", out var rawPrio)
            && Enum.TryParse<BessAutoChargePriority>(rawPrio, true, out var parsedPrio)
            ? parsedPrio
            : current.ChargeSourcePriority;
        bool tmEnabled = cmd.Payload.TryGetValue("thermalManagementEnabled", out var rawTm)
            ? string.Equals(rawTm, "true", StringComparison.OrdinalIgnoreCase)
            : current.ThermalManagementEnabled;
        double maxChgPct = cmd.Payload.TryGetValue("maxChargePowerPct", out var rawChgPct)
            && double.TryParse(rawChgPct, CultureInfo.InvariantCulture, out var parsedChgPct)
            ? Math.Clamp(parsedChgPct, 25.0, 100.0)
            : current.MaxChargePowerPct;
        double maxDisPct = cmd.Payload.TryGetValue("maxDischargePowerPct", out var rawDisPct)
            && double.TryParse(rawDisPct, CultureInfo.InvariantCulture, out var parsedDisPct)
            ? Math.Clamp(parsedDisPct, 25.0, 100.0)
            : current.MaxDischargePowerPct;
        double pauseTempC = cmd.Payload.TryGetValue("thermalAutoPauseTempC", out var rawPause)
            && double.TryParse(rawPause, CultureInfo.InvariantCulture, out var parsedPause)
            ? Math.Clamp(parsedPause, 28.0, 50.0)
            : current.ThermalAutoPauseTempC;
        var loopMode = cmd.Payload.TryGetValue("thermalLoopMode", out var rawLoop)
            && Enum.TryParse<BessThermalLoopMode>(rawLoop, true, out var parsedLoop)
            ? parsedLoop
            : current.ThermalLoopMode;

        return new BessEmsRules(
            AutoArbitrageEnabled: autoEnabled,
            ChargeBelowUsdPerMwh: chargeBelow,
            DischargeAboveUsdPerMwh: dischargeAbove,
            ReserveSocFloorPct: reserveFloor,
            MaxAutoSocPct: maxAutoSoc,
            ChargeSourcePriority: priority,
            ThermalManagementEnabled: tmEnabled,
            MaxChargePowerPct: maxChgPct,
            MaxDischargePowerPct: maxDisPct,
            ThermalAutoPauseTempC: pauseTempC,
            ThermalLoopMode: loopMode);
    }

    private static BessChargeSource ClassifyChargeSource(
        double farmUsedForBessMw,
        double gridImportMw,
        double dieselUsedForBessMw)
    {
        if (dieselUsedForBessMw > 0.01) return BessChargeSource.DIESEL_MANUAL;
        if (farmUsedForBessMw > 0.01 && gridImportMw > 0.01) return BessChargeSource.WIND_AND_GRID;
        if (farmUsedForBessMw > 0.01) return BessChargeSource.PLANT_WIND;
        if (gridImportMw > 0.01) return BessChargeSource.GRID_IMPORT;
        return BessChargeSource.NONE;
    }

    private static (double PlannedWindMw, double PlannedGridMw) ComputeAutoArbitrageChargePlan(
        BessAutoChargePriority priority,
        bool canChargeNow,
        bool gridPriceMet,
        double chargeCeilingMw,
        double preBessFarmMw,
        double excessWindMw)
    {
        if (!canChargeNow)
        {
            return (0.0, 0.0);
        }

        double plannedWindMw = 0.0;
        double plannedGridMw = 0.0;
        switch (priority)
        {
            case BessAutoChargePriority.PLANT_WIND_FIRST:
                plannedWindMw = gridPriceMet
                    ? Math.Min(chargeCeilingMw, Math.Max(0.0, preBessFarmMw))
                    : Math.Min(chargeCeilingMw, excessWindMw);
                if (gridPriceMet)
                {
                    plannedGridMw = Math.Max(0.0, chargeCeilingMw - plannedWindMw);
                }
                break;
            case BessAutoChargePriority.GRID_OVERRIDE:
                if (gridPriceMet)
                {
                    plannedGridMw = chargeCeilingMw;
                    plannedWindMw = 0.0;
                }
                else
                {
                    plannedWindMw = Math.Min(chargeCeilingMw, excessWindMw);
                }
                break;
            case BessAutoChargePriority.WIND_ONLY:
                plannedWindMw = gridPriceMet
                    ? Math.Min(chargeCeilingMw, Math.Max(0.0, preBessFarmMw))
                    : Math.Min(chargeCeilingMw, excessWindMw);
                plannedGridMw = 0.0;
                break;
        }

        return (plannedWindMw, plannedGridMw);
    }

    private static bool IsNonRepairPlantTemplate(string? templateId, string? workType)
    {
        if (!string.IsNullOrWhiteSpace(templateId))
        {
            if (templateId.StartsWith("pw-security-", StringComparison.OrdinalIgnoreCase)
                || templateId.StartsWith("pw-sensor-", StringComparison.OrdinalIgnoreCase)
                || string.Equals(templateId, "pw-ot-controller-inspect", StringComparison.OrdinalIgnoreCase)
                || string.Equals(templateId, "pw-ot-controller-test", StringComparison.OrdinalIgnoreCase)
                || string.Equals(templateId, "pw-ot-controller-service", StringComparison.OrdinalIgnoreCase)
                || string.Equals(templateId, "ec-hv-ied-relay-service", StringComparison.OrdinalIgnoreCase)
                || string.Equals(templateId, "pw-electrical-yard-inspection", StringComparison.OrdinalIgnoreCase)
                || string.Equals(templateId, "pw-routine-compliance", StringComparison.OrdinalIgnoreCase)
                || string.Equals(templateId, "pw-emergency-safety-inspection", StringComparison.OrdinalIgnoreCase)
                || string.Equals(templateId, "pw-plant-emergency-safety-inspection", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return string.Equals(workType, nameof(WorkOrderType.LONGEVITY_INSPECTION), StringComparison.OrdinalIgnoreCase)
            || string.Equals(workType, nameof(WorkOrderType.ROUTINE_COMPLIANCE), StringComparison.OrdinalIgnoreCase);
    }

    private static void ApplyBessFireSuppressionQuench(
        double ambientTempC,
        List<BessRackTelemetry> workingRacks,
        ref bool nextOffGasDetected,
        ref bool nextThermalLockout,
        ref double nextRackTempC)
    {
        double quenchTempC = Math.Round(Math.Clamp(Math.Max(34.0, ambientTempC + 8.0), 22.0, 44.0), 1);
        nextOffGasDetected = false;
        nextThermalLockout = true;
        nextRackTempC = Math.Min(nextRackTempC, quenchTempC);
        for (int ri = 0; ri < workingRacks.Count; ri++)
        {
            var rk = workingRacks[ri];
            if (rk.RackTempC > quenchTempC || rk.MaxTempC > quenchTempC)
            {
                workingRacks[ri] = rk with
                {
                    RackTempC = Math.Min(rk.RackTempC, quenchTempC),
                    MinTempC = Math.Min(rk.MinTempC, Math.Round(quenchTempC - 1.4, 1)),
                    MaxTempC = Math.Min(rk.MaxTempC, quenchTempC)
                };
            }
        }
    }

    private static void ApplyIncomingElectricalSafetyAndRepairEvents(
        IReadOnlyList<EventEnvelope> incomingEvents,
        bool prevBessOffGasDetected,
        bool plantEmergencyActive,
        List<ElectricalAssetState> assets,
        HashSet<string> clearSoftGlitchAssetIds,
        ref bool plantSafetyInspectionPassed,
        ref PlantEmergencyPhase plantEmergencyPhase,
        ref bool bessFireExtinguishedThisTick,
        ref bool nextFireDamageActive,
        ref bool faultBessEnclosureSensors,
        ref bool healAllBessSensors,
        ref bool bessOffGasClearedThisTick)
    {
        foreach (var ev in incomingEvents)
        {
            if (ev.EventType is "FIRE_OVERHAUL_COMPLETE" or "FIRE_SCENE_RELEASED"
                && ElectricalAssetTargetNormalizer.IsBessPowerTarget(ev.TargetEntityId))
            {
                bessOffGasClearedThisTick = true;
                continue;
            }
            if (ev.EventType == "INTERNAL_PLANT_SAFETY_INSPECTION_PASSED"
                && plantEmergencyActive
                && plantEmergencyPhase == PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION)
            {
                plantSafetyInspectionPassed = true;
                plantEmergencyPhase = PlantEmergencyPhase.STEP_8_READY_FOR_RESET;
                continue;
            }
            if (ev.EventType == "INTERNAL_POST_INCIDENT_INSPECTION_CLEAR")
            {
                string normClearTarget = ElectricalAssetTargetNormalizer.NormalizeToElectricalAssetId(ev.TargetEntityId);
                clearSoftGlitchAssetIds.Add(normClearTarget);
                int cIdx = assets.FindIndex(a => string.Equals(a.AssetId, normClearTarget, StringComparison.OrdinalIgnoreCase));
                if (cIdx >= 0 && !assets[cIdx].FireActive && !assets[cIdx].Faulted)
                {
                    assets[cIdx] = assets[cIdx] with { EmergencyLockout = false };
                }
                continue;
            }
            if (ev.EventType == "LOTO_BREACH_EMERGENCY"
                && ev.Metadata is not null
                && ev.Metadata.TryGetValue("lotoScope", out var scope)
                && string.Equals(scope, nameof(LotoScope.ELECTRICAL_ASSET), StringComparison.OrdinalIgnoreCase))
            {
                string normBreachTarget = ElectricalAssetTargetNormalizer.NormalizeToElectricalAssetId(ev.TargetEntityId);
                int idx = assets.FindIndex(a => string.Equals(a.AssetId, normBreachTarget, StringComparison.OrdinalIgnoreCase));
                if (idx >= 0)
                {
                    bool causeFire = ev.Metadata.TryGetValue("causeFire", out var cf) && string.Equals(cf, "true", StringComparison.OrdinalIgnoreCase);
                    assets[idx] = assets[idx] with
                    {
                        BreakerClosed = false,
                        LotoLocked = false,
                        Faulted = true,
                        FireActive = causeFire || assets[idx].FireActive,
                        EmergencyLockout = true
                    };
                    if (causeFire && string.Equals(normBreachTarget, "BES-001", StringComparison.OrdinalIgnoreCase))
                    {
                        nextFireDamageActive = true;
                        faultBessEnclosureSensors = true;
                    }
                }
            }
            else if (ev.EventType == "WORK_ORDER_COMPLETED"
                && ev.Metadata is not null)
            {
                ev.Metadata.TryGetValue("templateId", out var compTpl);
                ev.Metadata.TryGetValue("workType", out var compWorkType);
                if (!IsNonRepairPlantTemplate(compTpl, compWorkType)
                    && ev.Metadata.TryGetValue("lotoScope", out var compScope)
                    && string.Equals(compScope, nameof(LotoScope.ELECTRICAL_ASSET), StringComparison.OrdinalIgnoreCase))
                {
                    string normCompTarget = ElectricalAssetTargetNormalizer.NormalizeToElectricalAssetId(ev.TargetEntityId);
                    int idx = assets.FindIndex(a => string.Equals(a.AssetId, normCompTarget, StringComparison.OrdinalIgnoreCase));
                    if (idx >= 0)
                    {
                        bool isBessTarget = string.Equals(normCompTarget, "BES-001", StringComparison.OrdinalIgnoreCase);
                        bool isMajorOverhaul = string.Equals(compTpl, "ec-bess-rack-cell-refresh", StringComparison.OrdinalIgnoreCase);
                        if (isBessTarget && nextFireDamageActive && !isMajorOverhaul)
                        {
                            // Routine OEM service cannot clear post-fire severe damage lockout.
                            assets[idx] = assets[idx] with { FireActive = false };
                        }
                        else
                        {
                            assets[idx] = assets[idx] with
                            {
                                Faulted = false,
                                FireActive = false,
                                EmergencyLockout = false
                            };
                            if (isBessTarget && isMajorOverhaul)
                            {
                                nextFireDamageActive = false;
                                healAllBessSensors = true;
                            }
                        }
                    }
                }
            }
            else if (ev.EventType == "EMERGENCY_RESCUE_COMPLETED"
                && ev.Metadata is not null
                && ev.Metadata.TryGetValue("emergencyAgency", out var ag)
                && string.Equals(ag, nameof(EmergencyAgencyType.FIRE), StringComparison.OrdinalIgnoreCase))
            {
                string normRescueTarget = ElectricalAssetTargetNormalizer.NormalizeToElectricalAssetId(ev.TargetEntityId);
                int idx = assets.FindIndex(a => string.Equals(a.AssetId, normRescueTarget, StringComparison.OrdinalIgnoreCase));
                if (idx >= 0)
                {
                    bool isBessTarget = string.Equals(normRescueTarget, "BES-001", StringComparison.OrdinalIgnoreCase);
                    if (assets[idx].FireActive)
                    {
                        assets[idx] = assets[idx] with
                        {
                            FireActive = false,
                            Faulted = isBessTarget ? true : assets[idx].Faulted,
                            EmergencyLockout = isBessTarget ? true : assets[idx].EmergencyLockout,
                            BreakerClosed = isBessTarget ? false : assets[idx].BreakerClosed
                        };
                        if (isBessTarget)
                        {
                            bessFireExtinguishedThisTick = true;
                            nextFireDamageActive = true;
                            faultBessEnclosureSensors = true;
                        }
                    }
                    else if (isBessTarget && prevBessOffGasDetected)
                    {
                        assets[idx] = assets[idx] with
                        {
                            Faulted = true,
                            EmergencyLockout = true,
                            BreakerClosed = false
                        };
                        bessFireExtinguishedThisTick = true;
                    }
                }
            }
        }
    }

    private static void ClearBessAssetLockoutFlags(List<ElectricalAssetState> assets)
    {
        int bIdx = assets.FindIndex(static a => string.Equals(a.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase));
        if (bIdx >= 0)
        {
            assets[bIdx] = assets[bIdx] with { Faulted = false, FireActive = false, EmergencyLockout = false };
        }
    }

    private static bool ApplyBessRackCellRefreshedEvents(
        long tick,
        IReadOnlyList<EventEnvelope> incomingEvents,
        List<ElectricalAssetState> assets,
        List<BessRackTelemetry> workingRacks,
        List<EventEnvelope> emitted,
        ref bool nextFireDamageActive,
        ref bool healAllBessSensors)
    {
        bool anyRefreshed = false;
        foreach (var ev in incomingEvents.Where(static e => e.EventType == "BESS_RACK_CELLS_REFRESHED"))
        {
            anyRefreshed = true;
            string? targetRackId = ev.Metadata is not null && ev.Metadata.TryGetValue("rackId", out var rId) ? rId : ev.TargetEntityId;
            int rIdx = !string.IsNullOrWhiteSpace(targetRackId) && targetRackId.StartsWith("BES-1", StringComparison.OrdinalIgnoreCase)
                ? workingRacks.FindIndex(r => string.Equals(r.RackId, targetRackId, StringComparison.OrdinalIgnoreCase))
                : (workingRacks.Count > 0
                    ? workingRacks.Select((r, idx) => (r, idx)).OrderBy(static x => x.r.CellHealthPct).First().idx
                    : -1);
            var refreshedIndices = new HashSet<int>();
            if (rIdx >= 0)
            {
                refreshedIndices.Add(rIdx);
            }
            for (int di = 0; di < workingRacks.Count; di++)
            {
                if (workingRacks[di].IsEolIsolated && workingRacks[di].CellHealthPct <= 0.0)
                {
                    refreshedIndices.Add(di);
                }
            }
            nextFireDamageActive = false;
            healAllBessSensors = true;
            ClearBessAssetLockoutFlags(assets);

            for (int ri = 0; ri < workingRacks.Count; ri++)
            {
                var oldRack = workingRacks[ri];
                if (refreshedIndices.Contains(ri))
                {
                    var rebuilt = BessRackTelemetry.CreateCommissionedRack(
                        oldRack.RackId,
                        oldRack.SlotIndex,
                        oldRack.NominalPowerMw,
                        oldRack.NominalCapacityKwh,
                        oldRack.InitialCapexUsd);
                    workingRacks[ri] = rebuilt;
                    emitted.Add(new EventEnvelope(
                        EventId: $"bess-refresh-ok-{oldRack.RackId}-t{tick}",
                        Tick: tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: oldRack.RackId,
                        EventType: "BESS_RACK_CELLS_RESTORED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "BESS-108",
                        Summary: $"{oldRack.RackId}: Replacement rack commissioned via standard storage profile (100.0% health, 0 cycles, {BessRackTelemetry.ConstructionMaxSocPct:F0}% SoC, {rebuilt.EffectiveCapacityKwh:N0} kWh). Entire bank equalized to {BessRackTelemetry.ConstructionMaxSocPct:F0}% SoC.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["controllerModuleId"] = $"{oldRack.RackId}-IO-CELL",
                            ["sensorId"] = $"{oldRack.RackId}-CELL-HLTH",
                            ["sensorSource"] = $"BESS Rack {oldRack.RackId} Cell Health ({oldRack.RackId}-IO-CELL)"
                        }));
                }
                else
                {
                    workingRacks[ri] = BessRackTelemetry.EqualizeToStorageSoc(oldRack);
                }
            }
        }
        return anyRefreshed;
    }

    private static void ApplyBessWorkOrderFaultClearing(
        long tick,
        IReadOnlyList<EventEnvelope> incomingEvents,
        List<BessRackTelemetry> workingRacks,
        List<EventEnvelope> emitted,
        ref bool nextHvacFaulted,
        ref bool nextThermalLockout,
        ref bool nextOffGasDetected,
        ref bool nextFireDamageActive,
        ref double nextRackTempC,
        out bool majorOverhaulCompleted)
    {
        majorOverhaulCompleted = false;
        bool hasMajorOverhaul = false;
        bool hasRoutineOemService = false;

        foreach (var ev in incomingEvents)
        {
            if (ev.EventType != "WORK_ORDER_COMPLETED"
                || !ElectricalAssetTargetNormalizer.IsBessPowerTarget(ev.TargetEntityId))
            {
                continue;
            }

            string? tpl = null;
            string? wt = null;
            string? sub = null;
            if (ev.Metadata is not null)
            {
                ev.Metadata.TryGetValue("templateId", out tpl);
                ev.Metadata.TryGetValue("workType", out wt);
                ev.Metadata.TryGetValue("repairedSubsystem", out sub);
            }

            if (IsNonRepairPlantTemplate(tpl, wt))
            {
                continue;
            }

            if (string.Equals(tpl, "ec-bess-rack-cell-refresh", StringComparison.OrdinalIgnoreCase))
            {
                hasMajorOverhaul = true;
            }
            else if (string.IsNullOrWhiteSpace(tpl)
                || string.Equals(tpl, "ec-bess-oem-service", StringComparison.OrdinalIgnoreCase)
                || string.Equals(tpl, "pw-electrical-preventive-service", StringComparison.OrdinalIgnoreCase)
                || string.Equals(sub, nameof(WorkOrderSubsystem.BESS_PCS), StringComparison.OrdinalIgnoreCase))
            {
                hasRoutineOemService = true;
            }
        }

        if (!hasMajorOverhaul && !hasRoutineOemService)
        {
            return;
        }

        nextHvacFaulted = false;
        nextOffGasDetected = false;
        nextRackTempC = Math.Min(nextRackTempC, 26.0);
        for (int ri = 0; ri < workingRacks.Count; ri++)
        {
            var rk = workingRacks[ri];
            if (rk.RackTempC > 28.0 || rk.MaxTempC > 28.0)
            {
                workingRacks[ri] = rk with
                {
                    RackTempC = Math.Min(rk.RackTempC, 26.0),
                    MinTempC = Math.Min(rk.MinTempC, 24.6),
                    MaxTempC = Math.Min(rk.MaxTempC, 27.4)
                };
            }
        }

        if (hasMajorOverhaul)
        {
            majorOverhaulCompleted = true;
            nextFireDamageActive = false;
            nextThermalLockout = false;
            return;
        }

        if (!nextFireDamageActive)
        {
            nextThermalLockout = false;
        }
        else
        {
            // Post-fire severe damage requires Major Overhaul (ec-bess-rack-cell-refresh); routine OEM service cannot clear lockout.
            nextThermalLockout = true;
            emitted.Add(new EventEnvelope(
                EventId: $"bess-206-postfire-req-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.PLANT_BESS_GRID,
                TargetEntityId: "BES-001",
                EventType: "BESS_POST_FIRE_OVERHAUL_REQUIRED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "BESS-206",
                Summary: "BES-001: Routine OEM service completed HVAC and cooling checks, but severe post-fire cell and enclosure damage remains. Major Overhaul (ec-bess-rack-cell-refresh) required to restore BES-001.",
                Metadata: new Dictionary<string, string>
                {
                    ["controllerModuleId"] = "BES-001-PLC-BMS",
                    ["sensorSource"] = "BESS Master BMS PLC (BES-001-PLC-BMS)"
                }));
        }
    }

    private static void AdvanceTimedGridAndAgcEvents(
        long tick,
        int simulatedMinutesPerTick,
        List<EventEnvelope> emitted,
        ref bool nextUtilityBlackout,
        ref int nextUtilityBlackoutTicks,
        ref double? nextAgcCap,
        ref int nextAgcCurtailmentTicks)
    {
        int stepMinutes = Math.Max(1, simulatedMinutesPerTick);
        if (nextUtilityBlackout && nextUtilityBlackoutTicks > 0)
        {
            nextUtilityBlackoutTicks = Math.Max(0, nextUtilityBlackoutTicks - stepMinutes);
            if (nextUtilityBlackoutTicks == 0)
            {
                nextUtilityBlackout = false;
                emitted.Add(new EventEnvelope(
                    EventId: $"grid-restored-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: "UTILITY_GRID_RESTORED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "GRID-112",
                    Summary: "138 kV utility transmission voltage restored. Substation POI breaker ready for synchronization and reclose.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = "SUB-001-IED-POI",
                        ["sensorId"] = "SUB-001-POI-SYNC",
                        ["sensorSource"] = "POI ANSI 25 Synchroscope (SUB-001-IED-POI)"
                    }));
            }
        }

        if (nextAgcCap.HasValue && nextAgcCurtailmentTicks > 0)
        {
            nextAgcCurtailmentTicks = Math.Max(0, nextAgcCurtailmentTicks - stepMinutes);
            if (nextAgcCurtailmentTicks == 0)
            {
                nextAgcCap = null;
                emitted.Add(new EventEnvelope(
                    EventId: $"grid-agc-ended-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: "ISO_AGC_CURTAILMENT_ENDED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "GRID-114",
                    Summary: "SYSOP: Utility ISO curtailment order lifted. Full 138 kV export capacity restored.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = "SUB-001-IED-POI",
                        ["sensorSource"] = "POI 138kV Protection & PPC Controller (SUB-001-IED-POI)"
                    }));
            }
        }
    }

    private static void AdvanceBessContainerThermalAndSafety(
        long tick,
        int simulatedMinutesPerTick,
        double nextBessCapacityMwh,
        double cRate,
        double ambientC,
        IReadOnlyList<string> currentUpgrades,
        List<ElectricalAssetState> assets,
        List<BessRackTelemetry> workingRacks,
        List<EventEnvelope> emitted,
        ref BessPcsMode bessMode,
        ref double nextRackTempC,
        ref bool nextHvacFaulted,
        ref bool nextThermalLockout,
        ref bool nextOffGasDetected,
        ref bool nextFireDamageActive,
        out bool fireIgnitedNow)
    {
        fireIgnitedNow = false;
        if (nextBessCapacityMwh <= 0.01)
        {
            nextHvacFaulted = false;
            nextThermalLockout = false;
            nextOffGasDetected = false;
            nextRackTempC = Math.Clamp(ambientC, 15.0, 30.0);
            return;
        }

        var bessAssetNow = assets.FirstOrDefault(static a => string.Equals(a.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase));
        bool bessIsolatedNow = bessAssetNow is null || !bessAssetNow.BreakerClosed || bessAssetNow.LotoLocked || bessAssetNow.Faulted || bessAssetNow.EmergencyLockout;
        bool bessFireActiveNow = bessAssetNow?.FireActive == true;
        bool bessNotCycling = bessMode is BessPcsMode.IDLE or BessPcsMode.FAULT_ISOLATED;
        if (nextHvacFaulted)
        {
            double coolAlpha = Math.Clamp(1.0 - Math.Pow(1.0 - 0.05, Math.Max(1, simulatedMinutesPerTick)), 0.05, 0.50);
            if (bessIsolatedNow && bessNotCycling && !bessFireActiveNow)
            {
                double coolTargetC = Math.Clamp(ambientC + 4.0, 18.0, 42.0);
                nextRackTempC = Math.Round(nextRackTempC + ((coolTargetC - nextRackTempC) * coolAlpha), 2);
            }
            else if (bessNotCycling && !bessFireActiveNow)
            {
                if (nextRackTempC < 55.0)
                {
                    double holdTargetC = Math.Clamp(Math.Max(ambientC + 8.0, 38.0), 24.0, 46.0);
                    nextRackTempC = Math.Round(nextRackTempC + ((holdTargetC - nextRackTempC) * coolAlpha), 2);
                }
                else
                {
                    double slowRisePerTick = (0.25 + Math.Max(0.0, (ambientC - 25.0) * 0.02)) * simulatedMinutesPerTick;
                    nextRackTempC = Math.Min(82.0, Math.Round(nextRackTempC + slowRisePerTick, 2));
                }
            }
            else
            {
                double heatRisePerTick = (0.35 + (cRate * 1.4) + Math.Max(0.0, (ambientC - 25.0) * 0.03)) * simulatedMinutesPerTick;
                nextRackTempC = Math.Min(82.0, Math.Round(nextRackTempC + heatRisePerTick, 2));
            }
        }
        else
        {
            double targetRackC = Math.Clamp(23.5 + ComputeBessChillerOffsetC(currentUpgrades) + (cRate * 8.0) + Math.Max(0.0, (ambientC - 32.0) * 0.25), 16.0, 42.0);
            nextRackTempC = Math.Round(nextRackTempC + ((targetRackC - nextRackTempC) * 0.15), 2);
            if (nextRackTempC < 44.0 && !nextFireDamageActive)
            {
                nextThermalLockout = false;
            }
        }

        if (nextRackTempC >= 55.0 && !nextThermalLockout)
        {
            nextThermalLockout = true;
            bessMode = BessPcsMode.IDLE;
            emitted.Add(new EventEnvelope(
                EventId: $"bess-therm-lock-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.PLANT_BESS_GRID,
                TargetEntityId: "BES-001",
                EventType: "BESS_THERMAL_LOCKOUT",
                Severity: AlarmSeverity.CRITICAL,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "BESS-301",
                Summary: $"BES-001: BMS thermal lockout engaged at {nextRackTempC:F1} °C. PCS forced IDLE.",
                Metadata: new Dictionary<string, string> { ["sensorSource"] = "BESS Master BMS PLC (BES-001-PLC-BMS)" }));
        }

        if (nextRackTempC >= 65.0 && !nextOffGasDetected)
        {
            nextOffGasDetected = true;
            emitted.Add(new EventEnvelope(
                EventId: $"bess-offgas-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.PLANT_BESS_GRID,
                TargetEntityId: "BES-001",
                EventType: "BESS_OFFGAS_DETECTED",
                Severity: AlarmSeverity.EMERGENCY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "BESS-401",
                Summary: $"BES-001: LFP battery off-gas (H2/CO) detected at {nextRackTempC:F1} °C.",
                Metadata: new Dictionary<string, string> { ["sensorSource"] = "BESS Off-Gas Detector (BES-001-RTU-SAFE)" }));
        }

        if (nextRackTempC >= 74.0)
        {
            int bessIdx = assets.FindIndex(static a => string.Equals(a.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase));
            if (bessIdx >= 0 && !assets[bessIdx].FireActive)
            {
                assets[bessIdx] = assets[bessIdx] with { FireActive = true, Faulted = true, EmergencyLockout = true, BreakerClosed = false };
                bessMode = BessPcsMode.FAULT_ISOLATED;
                nextFireDamageActive = true;
                fireIgnitedNow = true;

                // Apply severe fire damage to the BESS rack bank: destroy the hottest active rack and degrade remaining racks.
                if (workingRacks.Count > 0)
                {
                    int hottestIdx = -1;
                    for (int ri = 0; ri < workingRacks.Count; ri++)
                    {
                        if (workingRacks[ri].IsEolIsolated && workingRacks[ri].CellHealthPct <= 0.0)
                        {
                            continue;
                        }
                        if (hottestIdx < 0
                            || workingRacks[ri].RackTempC > workingRacks[hottestIdx].RackTempC
                            || (Math.Abs(workingRacks[ri].RackTempC - workingRacks[hottestIdx].RackTempC) < 0.01
                                && workingRacks[ri].CellHealthPct < workingRacks[hottestIdx].CellHealthPct))
                        {
                            hottestIdx = ri;
                        }
                    }

                    if (hottestIdx >= 0)
                    {
                        for (int ri = 0; ri < workingRacks.Count; ri++)
                        {
                            var rk = workingRacks[ri];
                            if (ri == hottestIdx)
                            {
                                workingRacks[ri] = rk with
                                {
                                    CellHealthPct = 0.0,
                                    EffectiveCapacityKwh = 0.0,
                                    StoredEnergyKwh = 0.0,
                                    RackSocPct = 0.0,
                                    IsEolIsolated = true,
                                    CellHealthEolRaised = true
                                };
                            }
                            else if (!rk.IsEolIsolated)
                            {
                                double nextHealth = Math.Max(20.0, Math.Round(rk.CellHealthPct - 15.0, 2));
                                double nextEffCap = BessRackTelemetry.ComputeEffectiveCapacityKwh(rk.NominalCapacityKwh, nextHealth);
                                workingRacks[ri] = rk with
                                {
                                    CellHealthPct = nextHealth,
                                    EffectiveCapacityKwh = nextEffCap,
                                    StoredEnergyKwh = Math.Min(rk.StoredEnergyKwh, Math.Round(nextEffCap, 1))
                                };
                            }
                        }
                    }
                }

                emitted.Add(new EventEnvelope(
                    EventId: $"bess-fire-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "BES-001",
                    EventType: "BESS_THERMAL_FIRE",
                    Severity: AlarmSeverity.EMERGENCY,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "FIRE-402",
                    Summary: "BES-001: Fire detected. Call 911 and dispatch fire response teams.",
                    Metadata: new Dictionary<string, string> { ["sensorSource"] = "BESS Safety RTU (BES-001-RTU-SAFE)" }));
            }
        }
    }
}
