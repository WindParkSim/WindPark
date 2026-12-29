using System.Globalization;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.PlantBessGrid;

/// <summary>
/// Engine 3: Plant, Balance of Plant, BESS &amp; Grid Engine.
/// Aggregates turbine feeder output, manages Electrical Asset Isolation &amp; LOTO (BESS, MV feeders, Substation),
/// applies PPC posture commands, tracks lost-MWh attribution, and settles POI revenue against OpEx,
/// work-order costs, aborted-work penalties, LOTO breach fines, and municipal false-dispatch fines.
/// </summary>

public sealed partial class PlantBessGridEngine
{
    private sealed record PlantTelemetryInputs(
        EngineTickInput Input,
        PlantBessGridState Prev,
        WeatherSiteState WeatherNow,
        List<ElectricalAssetState> Assets,
        List<EventEnvelope> Emitted,
        List<BessRackTelemetry> WorkingRacks,
        ElectricalAssetState? BessAsset,
        ElectricalAssetState? SubAsset,
        PlantPosture Posture,
        AuxBusSource AuxBusSource,
        BessPcsMode BessMode,
        bool InjectPlantSensorGlitch,
        bool SubstationOpen,
        bool SubstationCoolingServiced,
        bool XfmrDgaCreepTriggered,
        bool NextHvacFaulted,
        double? DebugBessSocOverridePct,
        double NextBessSocPct,
        double NextBessSohPct,
        double NextRackTempC,
        double BessCapacityMwh,
        double BessChargeMw,
        double BessDischargeMw,
        double BessGridImportMw,
        double ActiveTotalPowerMw,
        double TotalMw,
        double TickHours,
        double NextDieselHealthPct,
        double NextDieselLifespanPct,
        double DieselBessChargeLoadRatio,
        double DieselUsedForBessMw,
        double DieselTankCapGal,
        double DieselBurnScale,
        double DieselFuelLoadMultiplier,
        int NextDieselTestTicks,
        int NextDieselSpoolUpTicks,
        double NextUpsChargePct,
        double NextBessRatedPowerMw,
        double NextBessCapacityMwh,
        int NextBessContainers,
        bool PlantEmergencyActive,
        bool DieselManualRunLive = false,
        double BessAuxDrawMw = 0.0,
        double StationAuxLoadKw = DispatchPricingPolicy.StationAuxBaseLoadKw,
        double BessOneWayEff = 0.9487,
        BessThermalLoopState ThermalLoopState = BessThermalLoopState.STANDBY,
        double ThermalLoopBaselineTempC = 21.5,
        double ThermalLoopCoolantFlowPct = 88.0,
        bool HasSubTxOnafCooling = false,
        int NextSubstationTier = 1,
        bool NextOffGasDetected = false,
        bool BessFireExtinguishedThisTick = false,
        bool FaultBessEnclosureSensors = false,
        bool HealAllBessSensors = false,
        IReadOnlySet<string>? ClearSoftGlitchAssetIds = null,
        bool ZeroBessOffGas = false,
        List<OtControllerRuntimeState>? ControllerStates = null);

    private sealed record PlantTelemetryResult(
        List<SensorHealthRecord> PlantSensors,
        PlantBessSubstationTelemetry NextSubTelemetry,
        List<BessRackTelemetry> NextRacks,
        double EffectiveSoc,
        double NextBessRatedPowerMw,
        double NextBessCapacityMwh,
        int NextBessContainers,
        double NextBessSohPct,
        double NextRackTempC,
        double SysCapKwh,
        double SysStoredKwh,
        double SysChargeA,
        double SysDischargeA,
        double SysAvgVoltV);

    private static PlantTelemetryResult EvaluatePlantTelemetryAndSecurity(PlantTelemetryInputs p)
    {
        var input = p.Input;
        var prev = p.Prev;
        var weatherNow = p.WeatherNow;
        var assets = p.Assets;
        var emitted = p.Emitted;
        var workingRacks = p.WorkingRacks;
        var bessAsset = p.BessAsset;
        var subAsset = p.SubAsset;
        var posture = p.Posture;
        var auxBusSource = p.AuxBusSource;
        var bessMode = p.BessMode;
        bool injectPlantSensorGlitch = p.InjectPlantSensorGlitch;
        bool substationOpen = p.SubstationOpen;
        bool substationCoolingServiced = p.SubstationCoolingServiced;
        bool xfmrDgaCreepTriggered = p.XfmrDgaCreepTriggered;
        bool nextHvacFaulted = p.NextHvacFaulted;
        double? debugBessSocOverridePct = p.DebugBessSocOverridePct;
        double nextBessSocPct = p.NextBessSocPct;
        double nextBessSohPct = p.NextBessSohPct;
        double nextRackTempC = p.NextRackTempC;
        double bessCapacityMwh = p.BessCapacityMwh;
        double bessChargeMw = p.BessChargeMw;
        double bessDischargeMw = p.BessDischargeMw;
        double bessGridImportMw = p.BessGridImportMw;
        double activeTotalPowerMw = p.ActiveTotalPowerMw;
        double totalMw = p.TotalMw;
        double tickHours = p.TickHours;
        double nextDieselHealthPct = p.NextDieselHealthPct;
        double nextDieselLifespanPct = p.NextDieselLifespanPct;
        double dieselBessChargeLoadRatio = p.DieselBessChargeLoadRatio;
        double dieselUsedForBessMw = p.DieselUsedForBessMw;
        double dieselTankCapGal = p.DieselTankCapGal;
        double dieselBurnScale = p.DieselBurnScale;
        double dieselFuelLoadMultiplier = p.DieselFuelLoadMultiplier;
        int nextDieselTestTicks = p.NextDieselTestTicks;
        int nextDieselSpoolUpTicks = p.NextDieselSpoolUpTicks;
        double nextUpsChargePct = p.NextUpsChargePct;
        double nextBessRatedPowerMw = p.NextBessRatedPowerMw;
        double nextBessCapacityMwh = p.NextBessCapacityMwh;
        int nextBessContainers = p.NextBessContainers;

        // Advance persistent health & reboots for plant POI / BESS / Substation sensors (including dynamic per-rack sensors).
        int currentDay = Math.Max(1, input.ReadOnlyWorld.WeatherSite.DayNumber);
        int stepMinutes = Math.Max(1, input.SimulatedMinutesPerTick);
        bool hasPoiDlr = prev.HasPlantUpgrade("INF_TX_LINE_UPRATE");
        var plantSensors = SensorCatalog.EnsureAllPlantSensors(prev.SensorHealth, currentDay, workingRacks, includePoiDlr: hasPoiDlr);
        if (injectPlantSensorGlitch && plantSensors.Count > 0)
        {
            int gIdx = plantSensors.FindIndex(static s => !s.SoftGlitchActive && !s.HardwareFaultActive);
            if (gIdx >= 0)
            {
                plantSensors[gIdx] = plantSensors[gIdx] with { SoftGlitchActive = true };
                emitted.Add(new EventEnvelope(
                    EventId: $"plt-sens-glitch-{plantSensors[gIdx].SensorId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: plantSensors[gIdx].HostEntityId,
                    EventType: "PLANT_SENSOR_SOFT_GLITCH",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "SENS-202",
                    Summary: $"{plantSensors[gIdx].HostEntityId}: {plantSensors[gIdx].DisplayName} telemetry glitch or polling timeout detected.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorId"] = plantSensors[gIdx].SensorId,
                        ["controllerModuleId"] = plantSensors[gIdx].ControllerModuleId,
                        ["sensorSource"] = $"{plantSensors[gIdx].DisplayName} ({plantSensors[gIdx].ControllerModuleId})"
                    }));
            }
        }

        var rebootSensorIds = input.Commands
            .Where(static c => c.CommandType == CommandType.REBOOT_SENSOR)
            .Select(static c => c.Payload.TryGetValue("sensorId", out var sid) && !string.IsNullOrWhiteSpace(sid) ? sid : c.TargetEntityId)
            .Where(static s => !string.IsNullOrWhiteSpace(s))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var completedSensorWork = SensorCatalog.ExtractSensorWorkCompletions(input.IncomingEvents);

        var debugSensorActions = input.Commands
            .Where(static c => c.CommandType == CommandType.DEBUG_SET_SENSOR_STATE
                && c.Payload.ContainsKey("sensorId")
                && c.Payload.ContainsKey("action"))
            .ToDictionary(
                static c => c.Payload["sensorId"],
                static c => c.Payload["action"],
                StringComparer.OrdinalIgnoreCase);

        var sensorRng = input.Rng.DeriveSubstream("plant-sensors");
        for (int s = 0; s < plantSensors.Count; s++)
        {
            var rec = plantSensors[s];
            bool isBessSensor = string.Equals(rec.HostEntityId, "BES-001", StringComparison.OrdinalIgnoreCase)
                || rec.HostEntityId.StartsWith("BES-1", StringComparison.OrdinalIgnoreCase);
            if (p.HealAllBessSensors && isBessSensor)
            {
                plantSensors[s] = rec with
                {
                    HardwareFaultActive = false,
                    SoftGlitchActive = false,
                    RebootTicksRemaining = 0,
                    HealthPct = 100.0,
                    LastServicedDay = currentDay,
                    LastServiceAction = SensorServiceAction.SERVICED,
                    LastServiceType = SensorServiceType.CONTRACTOR
                };
                continue;
            }
            if (p.FaultBessEnclosureSensors
                && (string.Equals(rec.SensorId, "BES-001-HVAC-TMP", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(rec.SensorId, "BES-001-OFFGAS-H2", StringComparison.OrdinalIgnoreCase)))
            {
                plantSensors[s] = rec with
                {
                    HardwareFaultActive = true,
                    HealthPct = 0.0
                };
                continue;
            }
            if (p.ClearSoftGlitchAssetIds is { Count: > 0 }
                && rec.SoftGlitchActive
                && !rec.HardwareFaultActive
                && p.ClearSoftGlitchAssetIds.Contains(ElectricalAssetTargetNormalizer.NormalizeToElectricalAssetId(rec.HostEntityId)))
            {
                rec = rec with { SoftGlitchActive = false };
                plantSensors[s] = rec;
            }
            if (debugSensorActions.TryGetValue(rec.SensorId, out string? dbgAction))
            {
                plantSensors[s] = SensorCatalog.ApplyDebugSensorAction(
                    rec, dbgAction, EngineId.PLANT_BESS_GRID, input.Tick, currentDay, emitted);
                continue;
            }

            double stress = posture == PlantPosture.EMERGENCY_PLANT_TRIP ? 1.5 : 1.0;
            bool hasWork = completedSensorWork.TryGetValue(rec.SensorId, out var workInfo);
            plantSensors[s] = SensorCatalog.AdvanceSensor(
                rec,
                EngineId.PLANT_BESS_GRID,
                input.Tick,
                currentDay,
                stepMinutes,
                stress,
                rebootRequested: rebootSensorIds.Contains(rec.SensorId),
                servicedCompleted: hasWork,
                glitchRoll01: sensorRng.NextUnitDouble(),
                emitted,
                completedAction: hasWork ? workInfo.Action : SensorServiceAction.SERVICED,
                completedTeamType: hasWork ? workInfo.TeamType : SensorServiceType.PLANT_CREW);
        }

        // Compute live physical BESS Bank/4-Rack, PCS, Substation XFMR/DGA/SF6 & Aux telemetry (BL-040 Phase 1).
        var prevSubTel = prev.SafeSubstationTelemetry;
        double ambTempC = input.ReadOnlyWorld.WeatherSite.AmbientTempC;
        double effectiveSoc = debugBessSocOverridePct ?? nextBessSocPct;
        double bessPowerMw = bessMode switch
        {
            BessPcsMode.CHARGE_ARBITRAGE or BessPcsMode.CHARGE_CURTAILMENT => -Math.Round(bessChargeMw, 3),
            BessPcsMode.DISCHARGE_FIRM or BessPcsMode.DISCHARGE_ARBITRAGE => Math.Round(bessDischargeMw, 3),
            BessPcsMode.AUTO_PLANT_BALANCE => Math.Round(bessDischargeMw - bessChargeMw, 3),
            BessPcsMode.ISLANDED_BLACK_START => Math.Round(p.BessAuxDrawMw, 3),
            _ => bessChargeMw > 0.0 ? -Math.Round(bessChargeMw, 3) : 0.0
        };
        double bankVoltageV = Math.Round(1215.0 + (effectiveSoc * 2.15), 1);
        double bankCurrentA = bankVoltageV > 100.0 ? Math.Round((bessPowerMw * 1_000_000.0) / bankVoltageV, 1) : 0.0;
        double cRateAbs = Math.Abs(bessPowerMw) / Math.Max(1.0, bessCapacityMwh);
        double pcsIgbtTargetC = Math.Clamp(ambTempC + 18.0 + (cRateAbs * 36.0), 22.0, 96.0);
        double nextIgbtTempC = Math.Round(prevSubTel.BessPcsIgbtTempC + ((pcsIgbtTargetC - prevSubTel.BessPcsIgbtTempC) * 0.25), 1);
        double nextHvacTempC = Math.Round(Math.Clamp(21.5 + Math.Max(0.0, (ambTempC - 22.0) * 0.18) + (cRateAbs * 3.5), 18.0, 44.0), 1);
        double nextOffGasPpm = (bessAsset?.FireActive == true)
            ? 185.0
            : (p.ZeroBessOffGas
                ? 0.0
                : (p.BessFireExtinguishedThisTick
                    ? Math.Min(8.0, Math.Round(prevSubTel.BessOffGasPpm * 0.25, 1))
                    : (p.NextOffGasDetected
                        ? Math.Max(48.0, Math.Round(prevSubTel.BessOffGasPpm * 0.85, 1))
                        : Math.Max(0.0, Math.Round(prevSubTel.BessOffGasPpm * 0.85, 1)))));
        double nextOffGasCoPpm = (bessAsset?.FireActive == true)
            ? 210.0
            : (p.ZeroBessOffGas
                ? 0.0
                : (p.BessFireExtinguishedThisTick
                    ? Math.Min(10.0, Math.Round(prevSubTel.BessOffGasCoPpm * 0.25, 1))
                    : (p.NextOffGasDetected
                        ? Math.Max(65.0, Math.Round(prevSubTel.BessOffGasCoPpm * 0.85, 1))
                        : Math.Max(0.0, Math.Round(prevSubTel.BessOffGasCoPpm * 0.85, 1)))));
        double nextImdMohm = (bessAsset?.Faulted == true) ? 14.0 : Math.Round(Math.Clamp(485.0 - (input.ReadOnlyWorld.WeatherSite.PrecipitationMmph * 2.5), 220.0, 500.0), 1);

        // Dynamic per-rack LFP electrical, thermal-inrush cycle aging, 20% capacity fade & auto-EOL isolation physics.
        var nextRacks = new List<BessRackTelemetry>(workingRacks.Count);
        bool loopActive = p.ThermalLoopState is BessThermalLoopState.COOLING or BessThermalLoopState.HEATING or BessThermalLoopState.STANDBY;
        double restingBaselineC = loopActive
            ? Math.Round(Math.Clamp(p.ThermalLoopBaselineTempC, -30.0, 38.0), 1)
            : Math.Round(Math.Clamp(ambTempC, -30.0, 50.0), 1);
        double thermalAlpha = Math.Clamp(1.0 - Math.Pow(1.0 - 0.12, stepMinutes), 0.12, 0.85);
        double convAlpha = Math.Min(0.45, thermalAlpha * 1.8);
        double totalActiveDischargeMw = bessDischargeMw + p.BessAuxDrawMw;

        for (int ri = 0; ri < workingRacks.Count; ri++)
        {
            var r = workingRacks[ri];
            if (r.IsEolIsolated)
            {
                double coolRackT = Math.Round(r.RackTempC + ((restingBaselineC - r.RackTempC) * thermalAlpha), 2);
                double coolConvT = Math.Round(r.DcAcInverterTempC + ((restingBaselineC - r.DcAcInverterTempC) * convAlpha), 1);
                double coolChgrT = Math.Round(r.AcDcChargerTempC + ((restingBaselineC - r.AcDcChargerTempC) * convAlpha), 1);
                double isoSoc = debugBessSocOverridePct ?? r.RackSocPct;
                double isoVoltV = Math.Round(1215.0 + (isoSoc * 2.15), 1);
                double isoEffCap = BessRackTelemetry.ComputeEffectiveCapacityKwh(r.NominalCapacityKwh, r.CellHealthPct);
                nextRacks.Add(r with
                {
                    RackVoltageV = isoVoltV,
                    RackTempC = coolRackT,
                    RestingBaselineTempC = restingBaselineC,
                    MinTempC = Math.Round(coolRackT - 1.0, 1),
                    MaxTempC = Math.Round(coolRackT + 1.0, 1),
                    EffectiveCapacityKwh = isoEffCap,
                    StoredEnergyKwh = Math.Round(isoEffCap * (isoSoc / 100.0), 1),
                    RackSocPct = Math.Round(isoSoc, 2),
                    ChargeCurrentA = 0.0,
                    DischargeCurrentA = 0.0,
                    DcAcInverterTempC = coolConvT,
                    AcDcChargerTempC = coolChgrT,
                    CoolantFlowPct = 0.0
                });
                continue;
            }

            double powerShare = activeTotalPowerMw > 1e-6 ? r.NominalPowerMw / activeTotalPowerMw : 0.0;
            double rackChargeMw = bessChargeMw * powerShare;
            double rackDischargeMw = totalActiveDischargeMw * powerShare;
            double rackEffCapMwh = Math.Max(0.05, r.EffectiveCapacityKwh / 1000.0);

            double rackSocPct;
            if (debugBessSocOverridePct.HasValue)
            {
                rackSocPct = Math.Clamp(debugBessSocOverridePct.Value, 0.0, 100.0);
            }
            else
            {
                double eff = Math.Clamp(p.BessOneWayEff, 0.90, 0.97);
                double dSoc = (((rackChargeMw * tickHours * eff) - (rackDischargeMw * tickHours / eff)) / rackEffCapMwh) * 100.0;
                rackSocPct = Math.Clamp(r.RackSocPct + dSoc, 0.0, 100.0);
            }

            double rackVoltageV = Math.Round(1215.0 + (rackSocPct * 2.15) + (((ri % 3) - 1) * 1.4), 1);
            double chargeCurrentA = rackChargeMw > 1e-5 && rackVoltageV > 100.0
                ? Math.Round((rackChargeMw * 1_000_000.0) / rackVoltageV, 1)
                : 0.0;
            double dischargeCurrentA = rackDischargeMw > 1e-5 && rackVoltageV > 100.0
                ? Math.Round((rackDischargeMw * 1_000_000.0) / rackVoltageV, 1)
                : 0.0;

            double rackCRate = Math.Max(rackChargeMw, rackDischargeMw) / rackEffCapMwh;
            double coolantFlowPct = p.ThermalLoopState == BessThermalLoopState.OFF
                ? 0.0
                : (nextHvacFaulted
                    ? 22.0
                    : Math.Round(Math.Clamp(p.ThermalLoopCoolantFlowPct - ((ri % 4) * 0.6), 0.0, 100.0), 1));
            double coolingFactor = Math.Clamp(coolantFlowPct / 100.0, 0.15, 1.0);

            double heatLoadC = (rackCRate * 18.0) / coolingFactor;
            double rackTempTargetC = Math.Clamp(
                restingBaselineC + heatLoadC + (bessAsset?.FireActive == true ? 52.0 : 0.0),
                -30.0,
                95.0);
            double nextRackSingleTempC = Math.Round(r.RackTempC + ((rackTempTargetC - r.RackTempC) * thermalAlpha), 2);
            if (nextHvacFaulted
                && nextRackTempC > restingBaselineC + 2.0
                && (bessAsset?.FireActive == true
                    || bessMode is not (BessPcsMode.IDLE or BessPcsMode.FAULT_ISOLATED)
                    || nextRackTempC >= 55.0))
            {
                // Keep individual rack temperature tracking active container HVAC thermal runaway.
                nextRackSingleTempC = Math.Round(Math.Max(nextRackSingleTempC, nextRackTempC - 1.0), 2);
            }
            else if (nextHvacFaulted
                && bessMode is BessPcsMode.IDLE or BessPcsMode.FAULT_ISOLATED
                && nextRackSingleTempC > nextRackTempC + 1.0)
            {
                // When idled/isolated/quenched and cooling, let individual rack temps track downward smoothly.
                nextRackSingleTempC = Math.Round(Math.Min(nextRackSingleTempC, Math.Max(restingBaselineC, nextRackTempC)), 2);
            }

            double invTargetC = Math.Clamp(
                restingBaselineC + 3.5 + ((rackDischargeMw / Math.Max(0.25, r.NominalPowerMw)) * 34.0 / coolingFactor),
                -30.0,
                96.0);
            double nextInvTempC = Math.Round(r.DcAcInverterTempC + ((invTargetC - r.DcAcInverterTempC) * convAlpha), 1);

            double chgrTargetC = Math.Clamp(
                restingBaselineC + 3.5 + ((rackChargeMw / Math.Max(0.25, r.NominalPowerMw)) * 32.0 / coolingFactor),
                -30.0,
                94.0);
            double nextChgrTempC = Math.Round(r.AcDcChargerTempC + ((chgrTargetC - r.AcDcChargerTempC) * convAlpha), 1);

            // Thermal-inrush charge-cycle aging:
            // Short/shallow charge pulses that do NOT raise rack temperature >= +3.5°C above resting baseline
            // incur ZERO cycle increment and ZERO cell health loss.
            double tempRiseC = nextRackSingleTempC - restingBaselineC;
            double cycleDelta = 0.0;
            if (chargeCurrentA > 1.0 && tempRiseC >= BessRackTelemetry.ThermalWearDeltaThresholdC)
            {
                double thermalMultiplier = tempRiseC >= 14.0 ? 3.0 : (tempRiseC >= 8.0 ? 1.75 : 1.0);
                double chargedKwh = rackChargeMw * 1000.0 * tickHours * Math.Clamp(p.BessOneWayEff, 0.90, 0.97);
                double rawCycleFraction = chargedKwh / Math.Max(1.0, r.EffectiveCapacityKwh);
                cycleDelta += rawCycleFraction * thermalMultiplier;
            }

            // Extreme thermal runaway (> 48°C, e.g. HVAC chiller failure) directly degrades LFP cells even without charging.
            if (nextRackSingleTempC > 48.0)
            {
                cycleDelta += (nextRackSingleTempC - 48.0) * 0.12 * tickHours;
            }

            double nextCycles = Math.Round(r.EquivalentChargeCycles + cycleDelta, 4);
            double nextCellHealthPct = Math.Round(
                Math.Clamp(100.0 - ((nextCycles / BessRackTelemetry.FullLifeThermalCycles) * 100.0), 0.0, 100.0),
                4);
            double nextEffCapKwh = BessRackTelemetry.ComputeEffectiveCapacityKwh(r.NominalCapacityKwh, nextCellHealthPct);
            double nextStoredKwh = Math.Round(nextEffCapKwh * (rackSocPct / 100.0), 1);

            bool warnRaised = r.CellHealthWarnRaised;
            if (!warnRaised && nextCellHealthPct <= BessRackTelemetry.CellHealthWarningThresholdPct)
            {
                warnRaised = true;
                emitted.Add(new EventEnvelope(
                    EventId: $"bess-208-{r.RackId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: r.RackId,
                    EventType: "BESS_RACK_CELL_HEALTH_LOW",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "BESS-208",
                    Summary: $"{r.RackId}: LFP cell health degraded to {nextCellHealthPct:F1}% ({nextCycles:F0} eq. cycles, usable capacity {nextEffCapKwh:N0}/{r.NominalCapacityKwh:N0} kWh). Approaching End-of-Life isolation threshold.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorId"] = $"{r.RackId}-CELL-HLTH",
                        ["controllerModuleId"] = $"{r.RackId}-IO-CELL",
                        ["sensorSource"] = $"BESS Rack {r.RackId} Cell Health ({r.RackId}-IO-CELL)"
                    }));
            }

            bool eolRaised = r.CellHealthEolRaised;
            bool nextEolIsolated = r.IsEolIsolated;
            if (!nextEolIsolated && nextCellHealthPct <= 0.001)
            {
                nextEolIsolated = true;
                eolRaised = true;
                emitted.Add(new EventEnvelope(
                    EventId: $"bess-408-{r.RackId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: r.RackId,
                    EventType: "BESS_RACK_EOL_ISOLATED",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "BESS-408",
                    Summary: $"{r.RackId}: LFP cells reached 0% End-of-Life ({nextCycles:F0} eq. cycles). Rack automatically isolated offline until BESS Rack Cell Refresh (50% CapEx) completes.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorId"] = $"{r.RackId}-CELL-HLTH",
                        ["controllerModuleId"] = $"{r.RackId}-IO-CELL",
                        ["sensorSource"] = $"BESS Rack {r.RackId} Cell Health ({r.RackId}-IO-CELL)"
                    }));
            }

            double baseCellMv = 3160.0 + (rackSocPct * 2.4);
            double deltaMv = Math.Round(8.0 + (rackCRate * 14.0) + ((100.0 - nextCellHealthPct) * 0.45), 1);
            double minMv = Math.Round(baseCellMv - (deltaMv * 0.5), 1);
            double maxMv = Math.Round(minMv + deltaMv, 1);
            double minT = Math.Round(nextRackSingleTempC - 1.4, 1);
            double maxT = Math.Round(nextRackSingleTempC + 1.4, 1);

            nextRacks.Add(r with
            {
                MinCellMv = minMv,
                MaxCellMv = maxMv,
                DeltaCellMv = deltaMv,
                MinTempC = minT,
                MaxTempC = maxT,
                RackVoltageV = rackVoltageV,
                RackTempC = nextRackSingleTempC,
                RestingBaselineTempC = restingBaselineC,
                EffectiveCapacityKwh = nextEffCapKwh,
                StoredEnergyKwh = nextStoredKwh,
                RackSocPct = Math.Round(rackSocPct, 2),
                ChargeCurrentA = chargeCurrentA,
                DischargeCurrentA = dischargeCurrentA,
                DcAcInverterTempC = nextInvTempC,
                AcDcChargerTempC = nextChgrTempC,
                CellHealthPct = nextCellHealthPct,
                EquivalentChargeCycles = nextCycles,
                CoolantFlowPct = coolantFlowPct,
                IsEolIsolated = nextEolIsolated,
                CellHealthWarnRaised = warnRaised,
                CellHealthEolRaised = eolRaised
            });
        }

        // Compute BESS system-wide single-value aggregates across active racks (0-safe for greenfield Tier 0 maps).
        var activeNextRacks = nextRacks.Where(static r => !r.IsEolIsolated).ToList();
        double sysCapKwh = Math.Round(activeNextRacks.Sum(static r => r.EffectiveCapacityKwh), 1);
        double sysStoredKwh = Math.Round(activeNextRacks.Sum(static r => r.StoredEnergyKwh), 1);
        double sysChargeA = Math.Round(nextRacks.Sum(static r => r.ChargeCurrentA), 1);
        double sysDischargeA = Math.Round(nextRacks.Sum(static r => r.DischargeCurrentA), 1);
        double sysAvgVoltV = nextRacks.Count > 0 ? Math.Round(nextRacks.Average(static r => r.RackVoltageV), 1) : 0.0;
        nextBessRatedPowerMw = Math.Round(activeNextRacks.Sum(static r => r.NominalPowerMw), 3);
        nextBessCapacityMwh = Math.Round(sysCapKwh / 1000.0, 3);
        nextBessContainers = nextRacks.Count;
        if (nextRacks.Count > 0)
        {
            nextBessSohPct = Math.Round(nextRacks.Average(static r => r.CellHealthPct), 4);
            effectiveSoc = sysCapKwh > 1.0
                ? Math.Clamp((sysStoredKwh / sysCapKwh) * 100.0, 0.0, 100.0)
                : Math.Clamp(nextRacks.Average(static r => r.RackSocPct), 0.0, 100.0);
        }
        else
        {
            effectiveSoc = 0.0;
        }
        if (nextRacks.Count > 0 && !nextHvacFaulted)
        {
            nextRackTempC = Math.Round(nextRacks.Max(static r => r.MaxTempC), 1);
        }

        double nextXfmrFoulingPct;
        double nextXfmrOilC;
        double nextDgaPpm;
        bool nextXfmrThermalDerate;
        if (p.NextSubstationTier <= 0)
        {
            nextXfmrFoulingPct = 0.0;
            nextXfmrOilC = Math.Round(ambTempC, 1);
            nextDgaPpm = 18.0;
            nextXfmrThermalDerate = false;
        }
        else
        {
            bool subDeEnergized = substationOpen
                || subAsset is null
                || !subAsset.BreakerClosed
                || subAsset.LotoLocked;
            double loadRatio = subDeEnergized ? 0.0 : Math.Clamp(Math.Max(totalMw, bessGridImportMw) / 24.0, 0.0, 1.4);
            double xfmrFoulingRatePerMin = (weatherNow.DustStormIntensityRatio * 0.24) + (weatherNow.SmokePlumeDensityRatio * 0.10);
            nextXfmrFoulingPct = substationCoolingServiced
                ? 0.0
                : Math.Round(Math.Clamp(
                    Math.Max(prevSubTel.MainXfmrCoolingFoulingPct, (!subDeEnergized && xfmrDgaCreepTriggered) ? 58.0 : 0.0) + (xfmrFoulingRatePerMin * stepMinutes),
                    0.0,
                    100.0), 2);
            double onafCoolingOffsetC = p.HasSubTxOnafCooling ? 8.0 : 0.0;
            double xfmrOilTargetC = subDeEnergized
                ? Math.Clamp(ambTempC + 2.0, -20.0, 55.0)
                : Math.Clamp(
                    ambTempC + 24.0 + (loadRatio * 34.0) + (nextXfmrFoulingPct * 0.40) - onafCoolingOffsetC,
                    p.HasSubTxOnafCooling ? 22.0 : 25.0,
                    122.0);
            nextXfmrOilC = substationCoolingServiced
                ? Math.Round(Math.Min(prevSubTel.MainXfmrTopOilTempC, Math.Max(22.0, ambTempC + 28.0 - onafCoolingOffsetC)), 1)
                : Math.Round(prevSubTel.MainXfmrTopOilTempC + ((xfmrOilTargetC - prevSubTel.MainXfmrTopOilTempC) * 0.22), 1);
            double dgaDelta = subDeEnergized
                ? 0.0
                : ((nextXfmrOilC > PlantAndBessSensorDescriptors.MainXfmrTopOilWarningC ? 0.55 * stepMinutes : 0.002) + (xfmrDgaCreepTriggered ? 32.0 : 0.0));
            nextDgaPpm = substationCoolingServiced
                ? 22.0
                : Math.Round(Math.Clamp(prevSubTel.MainXfmrDgaH2Ppm + dgaDelta, 18.0, 500.0), 1);
            nextXfmrThermalDerate = !subDeEnergized && !substationCoolingServiced && nextXfmrOilC >= PlantAndBessSensorDescriptors.MainXfmrThermalDerateC;

            if (!subDeEnergized
                && prevSubTel.MainXfmrTopOilTempC < PlantAndBessSensorDescriptors.MainXfmrTopOilWarningC
                && nextXfmrOilC >= PlantAndBessSensorDescriptors.MainXfmrTopOilWarningC)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"xfmr-201-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: "SUBSTATION_XFMR_OIL_TEMP_HIGH",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "XFMR-201",
                    Summary: $"SUB-001: Main 138 kV XFMR top-oil temperature exceeded threshold ({nextXfmrOilC:F1} °C, limit: 82.0 °C; radiator fouling {nextXfmrFoulingPct:F0}%).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Main 138kV XFMR Top-Oil & Winding RTD (SUB-001-RTU-XFMR)",
                        ["sensorId"] = "SUB-001-XFMR-OIL",
                        ["controllerModuleId"] = "SUB-001-RTU-XFMR"
                    }));
            }

            if (!subDeEnergized
                && prevSubTel.MainXfmrDgaH2Ppm < PlantAndBessSensorDescriptors.MainXfmrDgaWarningPpm
                && nextDgaPpm >= PlantAndBessSensorDescriptors.MainXfmrDgaWarningPpm)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"xfmr-202-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: "SUBSTATION_XFMR_DGA_HIGH",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "XFMR-202",
                    Summary: $"SUB-001: Main 138 kV XFMR dissolved H₂ gas exceeded threshold ({nextDgaPpm:F1} ppm, limit: 120 ppm).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Main 138kV XFMR Online DGA (SUB-001-RTU-XFMR)",
                        ["sensorId"] = "SUB-001-XFMR-DGA",
                        ["controllerModuleId"] = "SUB-001-RTU-XFMR"
                    }));
            }

            bool xfmrOilTripped = !subDeEnergized
                && prevSubTel.MainXfmrTopOilTempC < PlantAndBessSensorDescriptors.MainXfmrTopOilTripC
                && nextXfmrOilC >= PlantAndBessSensorDescriptors.MainXfmrTopOilTripC;
            bool xfmrDgaTripped = !subDeEnergized
                && prevSubTel.MainXfmrDgaH2Ppm < PlantAndBessSensorDescriptors.MainXfmrDgaTripPpm
                && nextDgaPpm >= PlantAndBessSensorDescriptors.MainXfmrDgaTripPpm;
            if (xfmrOilTripped || xfmrDgaTripped)
            {
                int subIdx = assets.FindIndex(a => string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase));
                if (subIdx >= 0)
                {
                    assets[subIdx] = assets[subIdx] with { Faulted = true, BreakerClosed = false };
                    subAsset = assets[subIdx];
                }
                if (xfmrOilTripped)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"xfmr-401-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "SUB-001",
                        EventType: "SUBSTATION_XFMR_THERMAL_TRIP",
                        Severity: AlarmSeverity.CRITICAL,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "XFMR-401",
                        Summary: $"Main 138 kV transformer top-oil temperature at {nextXfmrOilC:F1} C (critical limit >= 105.0 C). POI breaker automatically opened to isolate substation.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "Main 138 kV XFMR Top-Oil RTD (SUB-001-RTU-XFMR)",
                            ["sensorId"] = "SUB-001-XFMR-OIL",
                            ["readingDisplay"] = $"{nextXfmrOilC:F1} C (crit >= 105.0 C)",
                            ["controllerModuleId"] = "SUB-001-RTU-XFMR"
                        }));
                }
                if (xfmrDgaTripped)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"xfmr-402-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "SUB-001",
                        EventType: "SUBSTATION_XFMR_DGA_TRIP",
                        Severity: AlarmSeverity.CRITICAL,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "XFMR-402",
                        Summary: $"Main 138 kV transformer dissolved gas (H2) at {nextDgaPpm:F0} ppm (critical limit >= 350 ppm). POI breaker automatically opened to isolate substation.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "Main 138 kV XFMR DGA H2 Monitor (SUB-001-RTU-XFMR)",
                            ["sensorId"] = "SUB-001-XFMR-DGA",
                            ["readingDisplay"] = $"{nextDgaPpm:F0} ppm H2 (crit >= 350)",
                            ["controllerModuleId"] = "SUB-001-RTU-XFMR"
                        }));
                }
            }
        }
        bool buchholzOk = !(subAsset?.Faulted == true || subAsset?.FireActive == true);
        double nextSf6Bar = (subAsset?.Faulted == true) ? 4.85 : 6.20;
        double nextSyncDeltaHz = (substationOpen || (posture == PlantPosture.EMERGENCY_PLANT_TRIP && !p.PlantEmergencyActive)) ? 0.38 : 0.01;
        double nextPoiPf = totalMw > 0.1 ? 0.985 : 1.000;
        double nextStationDcV = auxBusSource == AuxBusSource.DE_ENERGIZED
            ? 0.0
            : (auxBusSource == AuxBusSource.UPS_BATTERY
                ? Math.Round(116.0 + (nextUpsChargePct * 0.10), 1)
                : 128.4);
        double nextPtpNs = Math.Round(34.0 + ((input.Tick % 17) * 1.4), 1);

        bool dieselActivelyRunning = auxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR
            || nextDieselTestTicks > 0
            || nextDieselSpoolUpTicks > 0
            || p.DieselManualRunLive;
        int nextDieselRunState = dieselActivelyRunning ? 1 : 0;
        double nextDieselActivePowerKw = auxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR
            ? Math.Round(Math.Clamp(p.StationAuxLoadKw + (Math.Max(0.0, dieselUsedForBessMw) * 1000.0), 0.0, DispatchPricingPolicy.DieselRatedPowerKw), 1)
            : (nextDieselTestTicks > 0 ? 750.0 : (p.DieselManualRunLive ? DispatchPricingPolicy.DieselStandbyNoLoadKw : 0.0));
        double dieselLoadFrac = Math.Clamp(nextDieselActivePowerKw / 1500.0, 0.0, 1.0);
        double nextDieselRpm = auxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR || nextDieselTestTicks > 0 || p.DieselManualRunLive
            ? DispatchPricingPolicy.DieselRatedSynchronousRpm
            : (nextDieselSpoolUpTicks > 0
                ? (nextDieselSpoolUpTicks >= 3 ? 450.0 : (nextDieselSpoolUpTicks == 2 ? 1150.0 : 1650.0))
                : 0.0);
        double baseFuelFlowGph = (DispatchPricingPolicy.DieselFuelBurnPctPerHour / 100.0) * Math.Max(1.0, dieselTankCapGal) * dieselBurnScale;
        double nextDieselFuelFlowGph = auxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR
            ? Math.Round(baseFuelFlowGph * Math.Max(1.0, dieselFuelLoadMultiplier), 2)
            : (nextDieselTestTicks > 0
                ? Math.Round(baseFuelFlowGph * 1.4, 2)
                : (nextDieselSpoolUpTicks > 0
                    ? Math.Round(baseFuelFlowGph * 0.5, 2)
                    : (p.DieselManualRunLive ? Math.Round(baseFuelFlowGph * 0.25, 2) : 0.0)));
        double targetDieselTempC = dieselActivelyRunning
            ? Math.Round(82.0 + (dieselBessChargeLoadRatio * 10.5) + ((100.0 - nextDieselHealthPct) * 0.24) + ((100.0 - nextDieselLifespanPct) * 0.12) + Math.Max(0.0, (ambTempC - 20.0) * 0.15), 1)
            : Math.Round(Math.Max(18.0, ambTempC + 4.0), 1);
        double nextDieselTempC = Math.Round(
            prevSubTel.DieselTempC + ((targetDieselTempC - prevSubTel.DieselTempC) * (dieselActivelyRunning ? 0.35 : 0.20)),
            1);
        double targetStatorTempC = auxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR || nextDieselTestTicks > 0 || p.DieselManualRunLive
            ? Math.Clamp(ambTempC + 32.0 + (dieselLoadFrac * 52.0) + ((100.0 - nextDieselHealthPct) * 0.18) + ((100.0 - nextDieselLifespanPct) * 0.10), 20.0, 155.0)
            : (nextDieselSpoolUpTicks > 0 ? Math.Max(22.0, ambTempC + 20.0) : Math.Max(18.0, ambTempC + 2.0));
        double prevStatorTempC = prevSubTel.DieselStatorWindingTempC > 0.1 ? prevSubTel.DieselStatorWindingTempC : Math.Max(18.0, ambTempC + 2.0);
        double nextDieselStatorTempC = Math.Round(
            prevStatorTempC + ((targetStatorTempC - prevStatorTempC) * (dieselActivelyRunning ? 0.30 : 0.18)),
            1);
        double targetLubeOilTempC = auxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR || nextDieselTestTicks > 0 || p.DieselManualRunLive
            ? Math.Clamp(74.0 + (dieselLoadFrac * 24.0) + ((100.0 - nextDieselHealthPct) * 0.22) + ((100.0 - nextDieselLifespanPct) * 0.12) + Math.Max(0.0, (ambTempC - 20.0) * 0.12), 20.0, 135.0)
            : (nextDieselSpoolUpTicks > 0 ? Math.Max(46.0, ambTempC + 18.0) : Math.Max(18.0, ambTempC + 3.0));
        double prevLubeOilTempC = prevSubTel.DieselLubeOilTempC > 0.1 ? prevSubTel.DieselLubeOilTempC : Math.Max(18.0, ambTempC + 3.0);
        double nextDieselLubeOilTempC = Math.Round(
            prevLubeOilTempC + ((targetLubeOilTempC - prevLubeOilTempC) * (dieselActivelyRunning ? 0.32 : 0.18)),
            1);
        double nextDieselPadVibMms = auxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR || nextDieselTestTicks > 0 || p.DieselManualRunLive
            ? Math.Round(Math.Clamp(1.6 + (dieselLoadFrac * 2.1) + ((100.0 - nextDieselHealthPct) * 0.032) + ((100.0 - nextDieselLifespanPct) * 0.025), 0.5, 11.0), 2)
            : (nextDieselSpoolUpTicks > 0 ? 1.35 : 0.0);
        double nextDieselOilPressureBar = dieselActivelyRunning
            ? Math.Round(Math.Clamp(4.5 - (dieselBessChargeLoadRatio * 0.25) - ((100.0 - nextDieselHealthPct) * 0.025) - ((100.0 - nextDieselLifespanPct) * 0.008), 1.4, 4.8), 2)
            : 0.0;

        // Dual-purpose HV Switchyard & BESS Thermal Cameras + PACS + Lateral OT-IDS (BL-024)
        var plantSensorMap = plantSensors.ToDictionary(static s => s.SensorId, StringComparer.OrdinalIgnoreCase);
        bool IsPlantSensorOnline(string sid) =>
            !plantSensorMap.TryGetValue(sid, out var hr)
            || (!hr.HardwareFaultActive && !hr.SoftGlitchActive && hr.RebootTicksRemaining == 0);

        double maxRackTempC = nextRacks.Count > 0 ? nextRacks.Max(static r => r.MaxTempC) : ambTempC;
        double nextSubCamTempC = Math.Round(Math.Clamp(
            (nextXfmrOilC * 0.94) + (subAsset?.FireActive == true ? 58.0 : (subAsset?.Faulted == true ? 18.0 : 0.0)),
            ambTempC, 160.0), 1);
        double nextBessCamTempC = Math.Round(Math.Clamp(
            Math.Max(maxRackTempC + 2.5, nextIgbtTempC * 0.85) + (bessAsset?.FireActive == true ? 55.0 : (bessAsset?.Faulted == true ? 14.0 : 0.0)),
            ambTempC, 150.0), 1);

        // Independent radiometric thermal excursion alerts (acts as visual backup even if internal RTDs fail!)
        if (IsPlantSensorOnline("SUB-001-THRM-CAM"))
        {
            if (prevSubTel.SubstationThermalCamMaxTempC < 78.0 && nextSubCamTempC >= 78.0 && nextSubCamTempC < 95.0)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"thrm-201-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: "SUBSTATION_THERMAL_CAM_HOTSPOT",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "THRM-201",
                    Summary: $"SUB-001: HV switchyard thermal camera hot-spot detected ({nextSubCamTempC:F1} °C, limit: 78.0 °C).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "HV Switchyard Motion & Thermal Camera (SUB-001-RTU-AUX)",
                        ["sensorId"] = "SUB-001-THRM-CAM",
                        ["controllerModuleId"] = "SUB-001-RTU-AUX"
                    }));
            }
            else if (prevSubTel.SubstationThermalCamMaxTempC < 95.0 && nextSubCamTempC >= 95.0)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"thrm-401-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: "SUBSTATION_THERMAL_CAM_CRITICAL",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "THRM-401",
                    Summary: $"SUB-001: HV switchyard thermal camera severe thermal excursion ({nextSubCamTempC:F1} °C, limit: 95.0 °C).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "HV Switchyard Motion & Thermal Camera (SUB-001-RTU-AUX)",
                        ["sensorId"] = "SUB-001-THRM-CAM",
                        ["controllerModuleId"] = "SUB-001-RTU-AUX"
                    }));
            }
        }

        if (IsPlantSensorOnline("BES-001-THRM-CAM"))
        {
            if (prevSubTel.BessThermalCamMaxTempC < 50.0 && nextBessCamTempC >= 50.0 && nextBessCamTempC < 68.0)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"thrm-202-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "BES-001",
                    EventType: "BESS_THERMAL_CAM_HOTSPOT",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "THRM-202",
                    Summary: $"BES-001: BESS yard thermal camera enclosure/PCS hot-spot detected ({nextBessCamTempC:F1} °C, limit: 50.0 °C).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "BESS Yard Motion & Thermal Camera (BES-001-RTU-SAFE)",
                        ["sensorId"] = "BES-001-THRM-CAM",
                        ["controllerModuleId"] = "BES-001-RTU-SAFE"
                    }));
            }
            else if (prevSubTel.BessThermalCamMaxTempC < 68.0 && nextBessCamTempC >= 68.0)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"thrm-402-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "BES-001",
                    EventType: "BESS_THERMAL_CAM_CRITICAL",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "THRM-402",
                    Summary: $"BES-001: BESS yard thermal camera thermal runaway signature ({nextBessCamTempC:F1} °C, limit: 68.0 °C).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "BESS Yard Motion & Thermal Camera (BES-001-RTU-SAFE)",
                        ["sensorId"] = "BES-001-THRM-CAM",
                        ["controllerModuleId"] = "BES-001-RTU-SAFE"
                    }));
            }
        }

        SecuritySensorStatus nextSubSec = prevSubTel.SubstationSecurityStatus;
        SecuritySensorStatus nextBessSec = prevSubTel.BessSecurityStatus;
        SecuritySensorStatus nextSubCamSec = prevSubTel.SubstationThermalCamStatus;
        SecuritySensorStatus nextBessCamSec = prevSubTel.BessThermalCamStatus;
        SecuritySensorStatus nextSubIds = prevSubTel.SubstationOtIdsStatus;
        SecuritySensorStatus nextBessIds = prevSubTel.BessOtIdsStatus;

        // Clear elevated plant security statuses on Police clearance or Debug Clear
        bool clearPlantSecurity = input.IncomingEvents.Any(e => e.EventType == "POLICE_SECURITY_CLEARED" && e.Tick == input.Tick)
            || input.Commands.Any(static c =>
                c.CommandType == CommandType.DEBUG_SECURITY_OVERRIDE
                && c.Payload.TryGetValue("action", out var a)
                && string.Equals(a, "CLEAR_ALL", StringComparison.OrdinalIgnoreCase));
        if (clearPlantSecurity)
        {
            nextSubSec = SecuritySensorStatus.ARMED;
            nextBessSec = SecuritySensorStatus.ARMED;
            nextSubCamSec = SecuritySensorStatus.ARMED;
            nextBessCamSec = SecuritySensorStatus.ARMED;
            nextSubIds = SecuritySensorStatus.SECURE;
            nextBessIds = SecuritySensorStatus.SECURE;
        }

        // Authorized crew PACS access & fatigued DOOR_HELD_OPEN on Substation / BESS
        foreach (var ev in input.IncomingEvents.Where(static e => e.EventType == "CREW_PACS_ACCESS"))
        {
            bool heldOpen = ev.Metadata is not null
                && ev.Metadata.TryGetValue("doorHeldOpen", out var ho)
                && string.Equals(ho, "true", StringComparison.OrdinalIgnoreCase);
            bool crewExit = ev.Metadata is not null
                && ev.Metadata.TryGetValue("phase", out var ph)
                && string.Equals(ph, "EXIT", StringComparison.OrdinalIgnoreCase);

            if (string.Equals(ev.TargetEntityId, "SUB-001", StringComparison.OrdinalIgnoreCase))
            {
                nextSubSec = heldOpen ? SecuritySensorStatus.DOOR_HELD_OPEN : (crewExit ? SecuritySensorStatus.ARMED : SecuritySensorStatus.ACCESS_GRANTED);
                if (heldOpen && IsPlantSensorOnline("SUB-001-DOOR-PACS"))
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"sec-206-held-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "SUB-001",
                        EventType: "SUBSTATION_DOOR_HELD_OPEN",
                        Severity: AlarmSeverity.WARNING,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "SEC-206",
                        Summary: "SUB-001: Control house door unlatched / held open.",
                        Metadata: new Dictionary<string, string> { ["sensorSource"] = "Substation Control House Door PACS (SUB-001-RTU-AUX)", ["sensorId"] = "SUB-001-DOOR-PACS" }));
                }
            }
            else if (string.Equals(ev.TargetEntityId, "BES-001", StringComparison.OrdinalIgnoreCase))
            {
                nextBessSec = heldOpen ? SecuritySensorStatus.DOOR_HELD_OPEN : (crewExit ? SecuritySensorStatus.ARMED : SecuritySensorStatus.ACCESS_GRANTED);
                if (heldOpen && IsPlantSensorOnline("BES-001-CAB-TMPR"))
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"sec-207-held-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "BES-001",
                        EventType: "BESS_CABINET_HELD_OPEN",
                        Severity: AlarmSeverity.WARNING,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "SEC-207",
                        Summary: "BES-001: Container / inverter cabinet door unlatched / held open.",
                        Metadata: new Dictionary<string, string> { ["sensorSource"] = "BESS Enclosure Tamper PACS (BES-001-RTU-SAFE)", ["sensorId"] = "BES-001-CAB-TMPR" }));
                }
            }
        }

        // Handle security impacts from WeatherSiteEngine (intrusion, cyber lateral scan, vandalism, theft, sabotage, arson, lockout)
        foreach (var ev in input.IncomingEvents.Where(e => e.EventType == "INTERNAL_SECURITY_TARGET_IMPACT" && e.Tick == input.Tick))
        {
            string kind = ev.Metadata is not null && ev.Metadata.TryGetValue("impactKind", out var k) ? k : string.Empty;
            string tgt = ev.TargetEntityId ?? string.Empty;

            bool subIdsIsolated = p.ControllerStates is not null
                && OtControllerPolicy.FindState(p.ControllerStates, "SUB-001-IDS-GW")?.OtIdsSegmentIsolated == true;
            if (subIdsIsolated)
            {
                nextSubIds = SecuritySensorStatus.COMMS_LOSS;
                nextBessIds = SecuritySensorStatus.COMMS_LOSS;
            }
            if (string.Equals(kind, "CYBER_LATERAL_SCAN", StringComparison.OrdinalIgnoreCase))
            {
                if (subIdsIsolated)
                {
                    int gwIdx = FindPlantCtrlIndex(p.ControllerStates!, "SUB-001-IDS-GW");
                    if (gwIdx >= 0)
                    {
                        var gw = p.ControllerStates![gwIdx];
                        p.ControllerStates[gwIdx] = (gw with { OtIdsBlockedProbeCount = gw.OtIdsBlockedProbeCount + 1 })
                            .WithAppendedEvent(new OtControllerEventRecord(input.Tick, "CYB-BLOCK", "CYBER_ISOLATION", "Blocked lateral Modbus/IEC-61850 scan at isolated segment."));
                    }
                    continue;
                }
                nextSubIds = SecuritySensorStatus.MOTION_ALERT;
                nextBessIds = SecuritySensorStatus.MOTION_ALERT;
                if (IsPlantSensorOnline("SUB-001-OT-IDS"))
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"cyb-202-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "SUB-001",
                        EventType: "SUBSTATION_OT_LATERAL_SCAN",
                        Severity: AlarmSeverity.WARNING,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "CYB-202",
                        Summary: "SUB-001: OT-IDS TAP detected unauthorized lateral Modbus/IEC-61850 scan on collector fiber ring.",
                        Metadata: new Dictionary<string, string> { ["sensorSource"] = "Substation & Collector Ring OT-IDS TAP (SUB-001-IDS-GW)", ["sensorId"] = "SUB-001-OT-IDS" }));
                }
                if (IsPlantSensorOnline("BES-001-OT-IDS"))
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"cyb-203-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "BES-001",
                        EventType: "BESS_OT_LATERAL_SCAN",
                        Severity: AlarmSeverity.WARNING,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "CYB-203",
                        Summary: "BES-001: OT-IDS TAP detected anomalous lateral network probe targeting BMS/PCS VLAN.",
                        Metadata: new Dictionary<string, string> { ["sensorSource"] = "BESS PCS/BMS VLAN OT-IDS TAP (SUB-001-IDS-GW)", ["sensorId"] = "BES-001-OT-IDS" }));
                }
            }
            else if (string.Equals(tgt, "SUB-001", StringComparison.OrdinalIgnoreCase)
                || string.Equals(tgt, "FDR-001", StringComparison.OrdinalIgnoreCase)
                || string.Equals(tgt, "FDR-002", StringComparison.OrdinalIgnoreCase))
            {
                nextSubSec = SecuritySensorStatus.DOOR_FORCED;
                nextSubCamSec = SecuritySensorStatus.TAMPER;
                if (string.Equals(kind, "SABOTAGE_SUBTERFUGE", StringComparison.OrdinalIgnoreCase))
                {
                    if (subIdsIsolated)
                    {
                        int gwIdx = FindPlantCtrlIndex(p.ControllerStates!, "SUB-001-IDS-GW");
                        if (gwIdx >= 0)
                        {
                            var gw = p.ControllerStates![gwIdx];
                            p.ControllerStates[gwIdx] = (gw with { OtIdsBlockedProbeCount = gw.OtIdsBlockedProbeCount + 1 })
                                .WithAppendedEvent(new OtControllerEventRecord(input.Tick, "CYB-BLOCK", "CYBER_ISOLATION", "Blocked unauthorized relay/breaker injection at isolated segment."));
                        }
                    }
                    else
                    {
                        nextSubIds = SecuritySensorStatus.TAMPER;
                        if (IsPlantSensorOnline("SUB-001-OT-IDS"))
                        {
                            emitted.Add(new EventEnvelope(
                                EventId: $"cyb-402-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.PLANT_BESS_GRID,
                                TargetEntityId: "SUB-001",
                                EventType: "SUBSTATION_OT_CYBER_INTRUSION",
                                Severity: AlarmSeverity.CRITICAL,
                                Visibility: EventVisibility.PLAYER_SCADA,
                                AlarmCode: "CYB-402",
                                Summary: "SUB-001: OT-IDS blocked unauthorized lateral breaker/relay injection targeting 138 kV substation.",
                                Metadata: new Dictionary<string, string> { ["sensorSource"] = "Substation & Collector Ring OT-IDS TAP (SUB-001-IDS-GW)", ["sensorId"] = "SUB-001-OT-IDS" }));
                        }
                    }
                }
                if (IsPlantSensorOnline("SUB-001-MOT-CAM"))
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"sec-411-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "SUB-001",
                        EventType: "SUBSTATION_MOTION_CAM_INTRUSION",
                        Severity: AlarmSeverity.CRITICAL,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "SEC-411",
                        Summary: "SUB-001: HV switchyard perimeter motion detector confirmed unauthorized intruder inside switchyard.",
                        Metadata: new Dictionary<string, string> { ["sensorSource"] = "HV Switchyard Perimeter Motion Detector (SUB-001-RTU-AUX)", ["sensorId"] = "SUB-001-MOT-CAM" }));
                }

                int idx = assets.FindIndex(a => string.Equals(a.AssetId, tgt, StringComparison.OrdinalIgnoreCase));
                if (idx >= 0)
                {
                    if (kind is "VANDALISM_TRIP" or "THEFT_TRIP" or "SABOTAGE_SUBTERFUGE")
                    {
                        assets[idx] = assets[idx] with { Faulted = true, BreakerClosed = false };
                    }
                    else if (kind == "ARSON_FIRE")
                    {
                        assets[idx] = assets[idx] with { FireActive = true, Faulted = true, BreakerClosed = false };
                    }
                    else if (kind == "SAFETY_LOCKOUT")
                    {
                        assets[idx] = assets[idx] with { EmergencyLockout = true, BreakerClosed = false };
                    }
                }
            }
            else if (string.Equals(tgt, "BES-001", StringComparison.OrdinalIgnoreCase))
            {
                nextBessSec = SecuritySensorStatus.TAMPER;
                nextBessCamSec = SecuritySensorStatus.TAMPER;
                if (string.Equals(kind, "SABOTAGE_SUBTERFUGE", StringComparison.OrdinalIgnoreCase))
                {
                    if (subIdsIsolated)
                    {
                        int gwIdx = FindPlantCtrlIndex(p.ControllerStates!, "SUB-001-IDS-GW");
                        if (gwIdx >= 0)
                        {
                            var gw = p.ControllerStates![gwIdx];
                            p.ControllerStates[gwIdx] = (gw with { OtIdsBlockedProbeCount = gw.OtIdsBlockedProbeCount + 1 })
                                .WithAppendedEvent(new OtControllerEventRecord(input.Tick, "CYB-BLOCK", "CYBER_ISOLATION", "Blocked unauthorized PCS/BMS command injection at isolated segment."));
                        }
                    }
                    else
                    {
                        nextBessIds = SecuritySensorStatus.TAMPER;
                        if (IsPlantSensorOnline("BES-001-OT-IDS"))
                        {
                            emitted.Add(new EventEnvelope(
                                EventId: $"cyb-403-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.PLANT_BESS_GRID,
                                TargetEntityId: "BES-001",
                                EventType: "BESS_OT_CYBER_INTRUSION",
                                Severity: AlarmSeverity.CRITICAL,
                                Visibility: EventVisibility.PLAYER_SCADA,
                                AlarmCode: "CYB-403",
                                Summary: "BES-001: OT-IDS detected unauthorized lateral PCS/BMS command injection on BESS VLAN.",
                                Metadata: new Dictionary<string, string> { ["sensorSource"] = "BESS PCS/BMS VLAN OT-IDS TAP (SUB-001-IDS-GW)", ["sensorId"] = "BES-001-OT-IDS" }));
                        }
                    }
                }
                if (IsPlantSensorOnline("BES-001-MOT-CAM"))
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"sec-412-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "BES-001",
                        EventType: "BESS_MOTION_CAM_INTRUSION",
                        Severity: AlarmSeverity.CRITICAL,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "SEC-412",
                        Summary: "BES-001: BESS yard perimeter motion detector confirmed unauthorized person at battery containers.",
                        Metadata: new Dictionary<string, string> { ["sensorSource"] = "BESS Yard Perimeter Motion Detector (BES-001-RTU-SAFE)", ["sensorId"] = "BES-001-MOT-CAM" }));
                }

                int idx = assets.FindIndex(a => string.Equals(a.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase));
                if (idx >= 0)
                {
                    if (kind is "VANDALISM_TRIP" or "THEFT_TRIP" or "SABOTAGE_SUBTERFUGE")
                    {
                        assets[idx] = assets[idx] with { Faulted = true, BreakerClosed = false };
                    }
                    else if (kind == "ARSON_FIRE")
                    {
                        assets[idx] = assets[idx] with { FireActive = true, Faulted = true, BreakerClosed = false };
                    }
                    else if (kind == "SAFETY_LOCKOUT")
                    {
                        assets[idx] = assets[idx] with { EmergencyLockout = true, BreakerClosed = false };
                    }
                }
            }
        }

        var nextSubTelemetry = new PlantBessSubstationTelemetry(
            BessBankDcVoltageV: bankVoltageV,
            BessBankDcCurrentA: bankCurrentA,
            BessPcsIgbtTempC: nextIgbtTempC,
            BessPcsPowerFactor: bessPowerMw != 0.0 ? 0.992 : 1.000,
            BessOffGasPpm: nextOffGasPpm,
            BessHvacTempC: nextHvacTempC,
            BessInsulationMohm: nextImdMohm,
            BessRacks: nextRacks,
            MainXfmrTopOilTempC: nextXfmrOilC,
            MainXfmrDgaH2Ppm: nextDgaPpm,
            MainXfmrBuchholzNormal: buchholzOk,
            MainXfmrCoolingFoulingPct: nextXfmrFoulingPct,
            MainXfmrThermalDerateActive: nextXfmrThermalDerate,
            PoiBreakerSf6PressureBar: nextSf6Bar,
            PoiSyncDeltaHz: nextSyncDeltaHz,
            PoiPowerFactor: nextPoiPf,
            StationDcBusVoltageV: nextStationDcV,
            PtpSyncOffsetNs: nextPtpNs,
            SubstationSecurityStatus: nextSubSec,
            BessSecurityStatus: nextBessSec,
            SubstationThermalCamStatus: nextSubCamSec,
            SubstationThermalCamMaxTempC: nextSubCamTempC,
            BessThermalCamStatus: nextBessCamSec,
            BessThermalCamMaxTempC: nextBessCamTempC,
            SubstationOtIdsStatus: nextSubIds,
            BessOtIdsStatus: nextBessIds,
            BessOffGasCoPpm: nextOffGasCoPpm,
            DieselTempC: nextDieselTempC,
            DieselOilPressureBar: nextDieselOilPressureBar,
            DieselRunState: nextDieselRunState,
            DieselActivePowerKw: nextDieselActivePowerKw,
            DieselStatorWindingTempC: nextDieselStatorTempC,
            DieselPadVibrationMms: nextDieselPadVibMms,
            DieselLubeOilTempC: nextDieselLubeOilTempC,
            DieselFuelFlowRateGph: nextDieselFuelFlowGph,
            DieselRpm: nextDieselRpm);

        return new PlantTelemetryResult(
            PlantSensors: plantSensors,
            NextSubTelemetry: nextSubTelemetry,
            NextRacks: nextRacks,
            EffectiveSoc: effectiveSoc,
            NextBessRatedPowerMw: nextBessRatedPowerMw,
            NextBessCapacityMwh: nextBessCapacityMwh,
            NextBessContainers: nextBessContainers,
            NextBessSohPct: nextBessSohPct,
            NextRackTempC: nextRackTempC,
            SysCapKwh: sysCapKwh,
            SysStoredKwh: sysStoredKwh,
            SysChargeA: sysChargeA,
            SysDischargeA: sysDischargeA,
            SysAvgVoltV: sysAvgVoltV);
    }

    private static List<SubsystemSupervisionRecord> BuildPlantControllerSupervision(
        EngineTickInput input,
        IReadOnlyList<BessRackTelemetry> nextRacks,
        IReadOnlyList<SensorHealthRecord> plantSensors,
        IReadOnlyList<ElectricalAssetState> assets,
        ElectricalAssetState? bessAsset,
        bool isSubstationBuilt = true,
        bool isBessBuilt = true,
        bool isUpsBuilt = true,
        bool isAtsBuilt = true,
        bool isDieselBuilt = true,
        IReadOnlyList<OtControllerRuntimeState>? controllerStates = null)
    {
        var activeFeederIds = assets
            .Where(static a => a.AssetId.StartsWith("FDR-", StringComparison.OrdinalIgnoreCase))
            .Select(static a => a.AssetId)
            .ToList();
        var activePlantControllers = ControllerModuleCatalog.BuildPlantModules(
            nextRacks,
            isSubstationBuilt: isSubstationBuilt,
            isBessBuilt: isBessBuilt,
            isUpsBuilt: isUpsBuilt,
            isAtsBuilt: isAtsBuilt,
            isDieselBuilt: isDieselBuilt,
            activeFeederIds: activeFeederIds);
        var plantControllerRecords = new List<SubsystemSupervisionRecord>(activePlantControllers.Count);
        foreach (var mod in activePlantControllers)
        {
            var hostedSensors = plantSensors.Where(s => string.Equals(s.ControllerModuleId, mod.ControllerModuleId, StringComparison.OrdinalIgnoreCase)).ToList();
            bool anySensorFault = hostedSensors.Any(s => s.HardwareFaultActive || s.SoftGlitchActive);
            bool isBessRackMod = mod.HostEntityId.StartsWith("BES-1", StringComparison.OrdinalIgnoreCase);
            bool isBessEnclosureMod = string.Equals(mod.HostEntityId, "BES-001", StringComparison.OrdinalIgnoreCase);
            SupervisionHealthState modState;
            if (isBessRackMod)
            {
                var matchingRack = nextRacks.FirstOrDefault(r => string.Equals(r.RackId, mod.HostEntityId, StringComparison.OrdinalIgnoreCase));
                bool rackDestroyed = matchingRack is not null && matchingRack.IsEolIsolated && matchingRack.CellHealthPct <= 0.0;
                modState = (bessAsset?.FireActive == true || rackDestroyed)
                    ? SupervisionHealthState.WATCHDOG_FAULT
                    : (anySensorFault ? SupervisionHealthState.DEGRADED : SupervisionHealthState.ONLINE);
            }
            else if (isBessEnclosureMod)
            {
                modState = (bessAsset?.FireActive == true)
                    ? SupervisionHealthState.WATCHDOG_FAULT
                    : (anySensorFault ? SupervisionHealthState.DEGRADED : SupervisionHealthState.ONLINE);
            }
            else
            {
                var assetForMod = assets.FirstOrDefault(a => string.Equals(a.AssetId, mod.HostEntityId, StringComparison.OrdinalIgnoreCase));
                modState = assetForMod is not null && (assetForMod.Faulted || assetForMod.FireActive)
                    ? SupervisionHealthState.WATCHDOG_FAULT
                    : (anySensorFault ? SupervisionHealthState.DEGRADED : SupervisionHealthState.ONLINE);
            }
            var ctrlState = OtControllerPolicy.FindState(controllerStates, mod.ControllerModuleId);
            modState = OtControllerPolicy.ResolveSupervisionOverride(ctrlState, modState);
            plantControllerRecords.Add(new SubsystemSupervisionRecord(
                ModuleId: mod.SupervisionModuleId,
                OwnerEngine: EngineId.PLANT_BESS_GRID,
                CriticalityTier: CriticalityTier.TIER_2_SUBSYSTEM_SUPERVISED,
                HealthState: modState,
                SimulatedLatencyTicks: 0,
                LastHeartbeatTick: input.Tick,
                ConsecutiveFaultCount: modState == SupervisionHealthState.ONLINE ? 0 : 1,
                LastFaultSummary: modState == SupervisionHealthState.ONLINE ? null : $"{mod.DisplayName} reporting {modState}"));
        }
        return plantControllerRecords;
    }

    public static double ComputeDiurnalDemandRatio(double hourOfDay)
    {
        double h = ((hourOfDay % 24.0) + 24.0) % 24.0;
        double eveningPeak = Math.Cos((h - 18.0) * (2.0 * Math.PI / 24.0));
        double morningBump = Math.Cos((h - 9.0) * (4.0 * Math.PI / 24.0));
        return Math.Clamp(0.56 + (0.20 * eveningPeak) + (0.06 * morningBump), 0.28, 0.88);
    }

    /// <summary>
    /// Computes realistic wholesale spot price ($/MWh) driven by the active US-state Map's economy profile
    /// and electricity price pattern (BL-008 / BL-005 BESS arbitrage synergy).
    /// </summary>
    public static double ComputeMapSpotPriceUsdPerMwh(double hourOfDay, double demandRatio, MapEconomyProfile economy)
    {
        double h = ((hourOfDay % 24.0) + 24.0) % 24.0;
        double basePrice = Math.Max(10.0, economy.BaseWholesalePriceUsdPerMwh);
        double eveningBoost = h is >= 17.0 and <= 21.0
            ? economy.PeakEveningPriceMultiplier
            : (h is >= 15.0 and < 17.0 or > 21.0 and <= 22.5 ? 1.0 + ((economy.PeakEveningPriceMultiplier - 1.0) * 0.45) : 1.0);

        double patternMultiplier = (economy.ElectricityPricePattern ?? "BALANCED_DIURNAL").ToUpperInvariant() switch
        {
            // Nevada / Utah: regional midday solar floods the grid (cheap BESS charge!), followed by sharp sunset ramp.
            "SOLAR_DUCK_CURVE" => h is >= 10.5 and <= 15.0 ? 0.42 : eveningBoost,
            // California: midday coastal solar dip + steep evening congestion peaks.
            "COASTAL_CONGESTION" => h is >= 11.0 and <= 14.5 ? 0.58 : eveningBoost,
            // Colorado / Michigan: strong morning & evening heating load peaks.
            "WINTER_PEAK" => h is >= 6.0 and <= 9.5 ? Math.Max(1.22, eveningBoost * 0.85) : eveningBoost,
            // Virginia Offshore: steady high East Coast capacity value with strong evening peak.
            "OFFSHORE_CAPACITY" => h is >= 1.0 and <= 5.0 ? 0.85 : eveningBoost,
            _ => eveningBoost
        };

        double demandScale = 0.65 + (demandRatio * 0.65);
        return Math.Round(Math.Max(5.0, basePrice * demandScale * patternMultiplier), 2);
    }

    public static SeasonPreset ResolveSeasonPreset(int dayNumber, int seasonStartDayOfYear = 1)
    {
        int doy = SeasonalClimateMath.ResolveCalendarDayOfYear(dayNumber, seasonStartDayOfYear);
        if (doy is >= 152 and <= 243) return SeasonPreset.SUMMER;
        if (doy >= 335 || doy <= 59) return SeasonPreset.WINTER;
        return SeasonPreset.SPRING_FALL;
    }

    public static double EstimateWindPotentialMw(double ratedPowerMw, double windSpeedMps)
    {
        if (ratedPowerMw <= 0.0 || windSpeedMps < 3.0 || windSpeedMps >= 25.0) return 0.0;
        if (windSpeedMps >= 11.5) return ratedPowerMw;
        double ratio = Math.Clamp((windSpeedMps - 3.0) / 8.5, 0.0, 1.0);
        return Math.Round(ratedPowerMw * Math.Pow(ratio, 2.2), 3);
    }

    public static (double DemandMw, double SpotPriceUsdPerMwh, double DemandWeight) ComputeDiurnalMarketPoint(
        int dayNumber,
        double hourOfDay,
        MapEconomyProfile economy,
        MapMarketProfile market,
        double totalRatedMw,
        double noiseOffset = 0.0,
        double baseloadBoostMw = 0.0,
        double baseloadPriceMult = 1.0,
        int seasonStartDayOfYear = 1)
    {
        double h = ((hourOfDay % 24.0) + 24.0) % 24.0;
        int h0 = (int)Math.Floor(h) % 24;
        int h1 = (h0 + 1) % 24;
        double frac = h - Math.Floor(h);

        var weights = market.SafeDemandWeights;
        var offsets = market.SafePriceOffsets;
        double wInterp = weights[h0] + ((weights[h1] - weights[h0]) * frac);
        double pInterp = offsets[h0] + ((offsets[h1] - offsets[h0]) * frac);

        var season = ResolveSeasonPreset(dayNumber, seasonStartDayOfYear);
        double seasonMult = season switch
        {
            SeasonPreset.SUMMER => market.SafeSeasonal.Summer,
            SeasonPreset.WINTER => market.SafeSeasonal.Winter,
            _ => market.SafeSeasonal.SpringFall
        };

        double monthsElapsed = Math.Max(0.0, (dayNumber - 1) / 30.0);
        double growthScale = 1.0 + (monthsElapsed * (market.MonthlyDemandGrowthPct / 100.0));
        double fleetScale = Math.Max(1.0, totalRatedMw / Math.Max(18.0, market.BasePeakDemandMw));

        double demandMw = Math.Round(Math.Max(2.0, (market.BasePeakDemandMw * fleetScale * Math.Max(0.2, wInterp + noiseOffset) * seasonMult * growthScale) + baseloadBoostMw), 2);
        double rawSpot = (economy.BaseWholesalePriceUsdPerMwh + pInterp) * Math.Max(1.0, baseloadPriceMult);
        double spotPrice = Math.Round(Math.Clamp(rawSpot, -60.0, 350.0), 2);
        return (demandMw, spotPrice, wInterp);
    }

    public static IReadOnlyList<MarketForecastSlot> BuildForecast24h(
        int dayNumber,
        double hourOfDay,
        double currentWindMps,
        double totalRatedMw,
        double currentSocPct,
        double bessRatedMw,
        double bessCapacityMwh,
        BessEmsRules emsRules,
        bool econCurtailEnabled,
        double econCurtailFloor,
        double txCapMw,
        double? agcCapMw,
        double? manualCapMw,
        double baseloadBoostMw,
        double baseloadPriceMult,
        MapEconomyProfile economy,
        MapMarketProfile market,
        int seasonStartDayOfYear = 1)
    {
        var slots = new List<MarketForecastSlot>(24);
        double simSoc = Math.Clamp(currentSocPct, 0.0, 100.0);
        int startHour = (int)Math.Floor(((hourOfDay % 24.0) + 24.0) % 24.0);

        for (int offset = 0; offset < 24; offset++)
        {
            int h = (startHour + offset) % 24;
            int simDay = dayNumber + ((startHour + offset) / 24);
            double diurnalWindFactor = 0.85 + (0.20 * Math.Cos((h - 3.0) * (2.0 * Math.PI / 24.0)));
            double projWindMps = Math.Clamp(currentWindMps * diurnalWindFactor, 2.5, 22.0);
            double availMw = EstimateWindPotentialMw(totalRatedMw, projWindMps);

            var (demMw, price, _) = ComputeDiurnalMarketPoint(
                simDay, h, economy, market, totalRatedMw, 0.0,
                offset < 6 ? baseloadBoostMw : 0.0,
                offset < 6 ? baseloadPriceMult : 1.0,
                seasonStartDayOfYear);

            double capMw = txCapMw;
            CurtailmentCause cause = txCapMw < availMw ? CurtailmentCause.TRANSMISSION_CONGESTION : CurtailmentCause.NONE;
            if (agcCapMw.HasValue && agcCapMw.Value <= capMw) { capMw = agcCapMw.Value; cause = CurtailmentCause.AGC_GRID_ORDER; }
            if (econCurtailEnabled && price < econCurtailFloor && 0.0 <= capMw) { capMw = 0.0; cause = CurtailmentCause.ECONOMIC_FLOOR; }
            if (manualCapMw.HasValue && manualCapMw.Value <= capMw) { capMw = manualCapMw.Value; cause = CurtailmentCause.MANUAL_POI_CAP; }

            if (emsRules.AutoArbitrageEnabled && bessCapacityMwh > 0.0)
            {
                if ((availMw > capMw || price <= emsRules.ChargeBelowUsdPerMwh) && simSoc < 99.5)
                {
                    double chg = Math.Min(bessRatedMw, availMw);
                    simSoc = Math.Clamp(simSoc + ((chg * 0.943 / bessCapacityMwh) * 100.0), 0.0, 100.0);
                }
                else if (price >= emsRules.DischargeAboveUsdPerMwh && simSoc > emsRules.ReserveSocFloorPct)
                {
                    simSoc = Math.Clamp(simSoc - ((bessRatedMw / 0.943 / bessCapacityMwh) * 100.0), emsRules.ReserveSocFloorPct, 100.0);
                }
            }

            bool goodMaint = price <= 15.0 || cause != CurtailmentCause.NONE;
            slots.Add(new MarketForecastSlot(
                HourOffset: offset,
                HourOfDay: h,
                ForecastWindAvailableMw: Math.Round(availMw, 2),
                ForecastDemandMw: demMw,
                ForecastMaxExportMw: Math.Round(capMw, 2),
                ForecastSpotPriceUsdPerMwh: price,
                ProjectedBessSocPct: Math.Round(simSoc, 1),
                IsGoodMaintenanceWindow: goodMaint,
                ExpectedCurtailmentCause: cause));
        }

        return slots;
    }

    private static void EmitBessFullChargeAutoIdleAlarm(List<EventEnvelope> emitted, long tick, BessPcsMode previousMode)
    {
        emitted.Add(new EventEnvelope(
            EventId: $"bess-full-idle-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "BES-001",
            EventType: "BESS_CHARGE_COMPLETE_AUTO_IDLE",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "BESS-104",
            Summary: $"BES-001: Fully charged (100.0% SoC). PCS mode switched from {previousMode} to IDLE.",
            Metadata: new Dictionary<string, string>
            {
                ["controllerModuleId"] = "BES-001-PLC-PCS",
                ["sensorSource"] = "BESS PCS & Isolation PLC (BES-001-PLC-PCS)",
                ["previousMode"] = previousMode.ToString(),
                ["newMode"] = nameof(BessPcsMode.IDLE)
            }));
    }
}
