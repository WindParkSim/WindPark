using System.Globalization;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.PlantBessGrid;

public sealed partial class PlantBessGridEngine
{
    private static bool TryHandleEmergencyPostureOrCapCommand(
        CommandEnvelope cmd,
         EngineTickInput input,
        List<ElectricalAssetState> assets,
        List<EventEnvelope> emitted,
        bool nextUtilityBlackout,
        ref bool plantEmergencyActive,
        ref long? plantEmergencyInitiatedTick,
        ref int plantEmergencyHoldMinutesRemaining,
        ref bool plantSafetyInspectionPassed,
        ref PlantEmergencyPhase plantEmergencyPhase,
        ref bool plantEmergencyJustInitiatedThisTick,
        ref bool plantSysArmJustInitiatedThisTick,
        ref int plantEmergencyArmingTicksRemaining,
        ref PlantPosture posture,
        ref PlantPosture? targetPosture,
        ref int postureTicksRemaining,
        ref bool nextRampInActive,
        ref int nextRampInTicks,
        ref int nextDieselSpoolUpTicks,
        ref int nextDieselTestTicks,
        ref int nextDieselAtsStartDelayTicks,
        ref AuxBusSource auxBusSource,
        ref AtsTransferMode nextAtsMode,
        ref BessPcsMode bessMode,
        ref bool nextEconCurtailEnabled,
        ref double nextEconCurtailFloor,
        ref double? nextManualPoiCap)
    {
        if (cmd.CommandType is not (CommandType.PLANT_EMERGENCY_STOP
            or CommandType.RESET_PLANT_EMERGENCY
            or CommandType.START_SEQUENTIAL_RAMP_IN
            or CommandType.SET_PLANT_POSTURE
            or CommandType.SET_ECONOMIC_CURTAILMENT_RULE
            or CommandType.SET_MANUAL_POI_CAP
            or CommandType.EXPAND_BESS_BLOCK))
        {
            return false;
        }

        if (cmd.CommandType == CommandType.PLANT_EMERGENCY_STOP)
        {
            if (!plantEmergencyActive)
            {
                plantEmergencyActive = true;
                plantEmergencyInitiatedTick = input.Tick;
                plantEmergencyHoldMinutesRemaining = 0;
                plantSafetyInspectionPassed = false;
                plantEmergencyPhase = PlantEmergencyPhase.STEP_1_GENERAL_ALARM_EVACUATION;
                plantEmergencyJustInitiatedThisTick = true;
                posture = PlantPosture.EMERGENCY_PLANT_TRIP;
                targetPosture = null;
                postureTicksRemaining = 0;

                // BL-081 Step 1: Immediate GENERAL ALARM EMERGENCY alert (triggers ANSI S3.41 klaxon) + crew evacuation broadcast.
                emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitAltPlantEmergencyShutdownInitiated(
                    eventId: $"plant-emerg-init-t{input.Tick}",
                    tick: input.Tick,
                    targetEntityId: "SUB-001",
                    controllerModuleId: PlantControllerIds.SubIedPoi,
                    metadata: new Dictionary<string, string>
                    {
                        ["commandSource"] = "PLANT EMERGENCY",
                        ["sensorSource"] = "CMD: PLANT EMERGENCY",
                        ["controllerModuleId"] = PlantControllerIds.SubIedPoi
                    }));

                emitted.Add(EventEnvelope.CreateInternal(
                    eventId: $"int-plant-emerg-evac-t{input.Tick}",
                    tick: input.Tick,
                    sourceEngine: EngineId.PLANT_BESS_GRID,
                    targetEntityId: "PLANT",
                    eventType: "INTERNAL_PLANT_EMERGENCY_EVACUATE",
                    metadata: new Dictionary<string, string>
                    {
                        ["initiatedTick"] = input.Tick.ToString(CultureInfo.InvariantCulture)
                    }));
            }
            return true;
        }

        if (cmd.CommandType == CommandType.RESET_PLANT_EMERGENCY)
        {
            if (!plantEmergencyActive)
            {
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                    input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, "PLANT: No active emergency lockout."));
                return true;
            }
            if (plantEmergencyPhase == PlantEmergencyPhase.STEP_9_SYS_ARMING)
            {
                return true;
            }
            if (plantEmergencyPhase != PlantEmergencyPhase.STEP_8_READY_FOR_RESET || !plantSafetyInspectionPassed)
            {
                emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitAltPlantEmergencyResetBlocked(
                    eventId: $"plant-emerg-rst-blk-t{input.Tick}",
                    tick: input.Tick,
                    targetEntityId: "SUB-001",
                    metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Plant Emergency Shutdown Controller",
                        ["phase"] = plantEmergencyPhase.ToString()
                    }));
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                    input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, "PLANT: Safety inspection required before SYS ARM."));
                return true;
            }

            // Multi-tick pulsing-Red Plant SYS ARM arming sequence (6 ticks across switchyard, BESS, and fleet interlocks).
            plantEmergencyPhase = PlantEmergencyPhase.STEP_9_SYS_ARMING;
            plantEmergencyArmingTicksRemaining = 6;
            plantSysArmJustInitiatedThisTick = true;
            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                input.Tick,
                EngineId.PLANT_BESS_GRID,
                cmd,
                ActuatorProgressState.EXECUTING,
                "PLANT: SYS ARM interlock verification underway across switchyard, BESS, and turbines.",
                estimatedTicksRemaining: 6));
            return true;
        }

        if (cmd.CommandType == CommandType.START_SEQUENTIAL_RAMP_IN)
        {
            if (plantEmergencyActive)
            {
                emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitAltPlantEmergencyCmdBlocked(
                    eventId: $"emerg-ramp-blk-t{input.Tick}",
                    tick: input.Tick,
                    targetEntityId: "SUB-001",
                    assetId: "SUB-001",
                    actionKey: "plant_emerg_blk.ramp_in",
                    metadata: new Dictionary<string, string> { ["sensorSource"] = "Plant Emergency Shutdown Controller" }));
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                    input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, "SUB-001: Plant Emergency isolation active."));
                return true;
            }
            var subCur = assets.FirstOrDefault(a => string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase));
            bool subClosed = subCur is null || (subCur.BreakerClosed && !subCur.LotoLocked && !subCur.Faulted);
            if (nextUtilityBlackout || !subClosed)
            {
                emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitAltPlantSequentialRampInBlocked(
                    eventId: $"ramp-blk-t{input.Tick}",
                    tick: input.Tick,
                    targetEntityId: "SUB-001"));
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                    input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, "SUB-001: Utility 138 kV line or POI breaker open."));
            }
            else
            {
                nextRampInActive = true;
                nextRampInTicks = 10;
                posture = PlantPosture.NORMAL_AUTO_DISPATCH;
                targetPosture = null;
                postureTicksRemaining = 0;
                nextDieselSpoolUpTicks = 0;
                nextDieselTestTicks = 0;
                nextDieselAtsStartDelayTicks = 0;
                auxBusSource = AuxBusSource.GRID_STATION_SERVICE;
                nextAtsMode = AtsTransferMode.AUTO;
                if (bessMode == BessPcsMode.ISLANDED_BLACK_START)
                {
                    bessMode = BessPcsMode.IDLE;
                }
                emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitNtcPlantSequentialRampInStarted(
                    eventId: $"ramp-start-t{input.Tick}",
                    tick: input.Tick,
                    targetEntityId: "SUB-001"));
            }
        }
        else if (cmd.CommandType == CommandType.SET_PLANT_POSTURE
            && cmd.Payload.TryGetValue("posture", out string? rawPosture)
            && Enum.TryParse<PlantPosture>(rawPosture, out var parsed))
        {
            if (parsed == PlantPosture.EMERGENCY_PLANT_TRIP)
            {
                posture = parsed;
                targetPosture = null;
                postureTicksRemaining = 0;
            }
            else if (parsed != posture)
            {
                targetPosture = parsed;
                postureTicksRemaining = 2;
            }
        }
        if (cmd.CommandType == CommandType.SET_ECONOMIC_CURTAILMENT_RULE)
        {
            if (cmd.Payload.TryGetValue("enabled", out var rawEcEn) && bool.TryParse(rawEcEn, out bool parsedEcEn))
            {
                nextEconCurtailEnabled = parsedEcEn;
            }
            if (cmd.Payload.TryGetValue("floorUsdPerMwh", out var rawFl) && double.TryParse(rawFl, CultureInfo.InvariantCulture, out double parsedFl))
            {
                nextEconCurtailFloor = Math.Clamp(parsedFl, -100.0, 150.0);
            }
            string econSummary = nextEconCurtailEnabled
                ? $"SUB-001: PPC Economic Curtailment enabled (floor: ${nextEconCurtailFloor:F0}/MWh)."
                : "SUB-001: PPC Economic Curtailment disabled.";
            emitted.Add(nextEconCurtailEnabled
                ? ScadaEventEmitter.PlantBessGrid.EmitNtcPlantEconCurtailEnabled(
                    eventId: $"econ-curt-t{input.Tick}",
                    tick: input.Tick,
                    targetEntityId: "SUB-001",
                    floorUsd: nextEconCurtailFloor,
                    metadata: OtMetadata.ForController(PlantControllerIds.SubIedPoi))
                : ScadaEventEmitter.PlantBessGrid.EmitNtcPlantEconCurtailDisabled(
                    eventId: $"econ-curt-t{input.Tick}",
                    tick: input.Tick,
                    targetEntityId: "SUB-001",
                    metadata: OtMetadata.ForController(PlantControllerIds.SubIedPoi)));
            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.COMPLETED, econSummary));
        }
        else if (cmd.CommandType == CommandType.SET_MANUAL_POI_CAP)
        {
            if (cmd.Payload.TryGetValue("capMw", out var rawCap)
                && !string.IsNullOrWhiteSpace(rawCap)
                && !string.Equals(rawCap, "CLEAR", StringComparison.OrdinalIgnoreCase)
                && double.TryParse(rawCap, CultureInfo.InvariantCulture, out double parsedCap)
                && double.IsFinite(parsedCap)
                && parsedCap >= 0.0)
            {
                nextManualPoiCap = Math.Round(Math.Clamp(parsedCap, 0.0, 2000.0), 2);
            }
            else
            {
                nextManualPoiCap = null;
            }
            string poiSummary = nextManualPoiCap.HasValue
                ? $"SUB-001: Manual POI export ceiling set to {nextManualPoiCap.Value:F1} MW."
                : "SUB-001: Manual POI export ceiling cleared.";
            var poiMeta = new Dictionary<string, string>
            {
                ["commandSource"] = "SET_MANUAL_POI_CAP",
                ["sensorSource"] = "CMD: SET_MANUAL_POI_CAP"
            };
            emitted.Add(nextManualPoiCap.HasValue
                ? ScadaEventEmitter.PlantBessGrid.EmitNtcPlantManualPoiCapSet(
                    eventId: $"manual-poi-cap-t{input.Tick}",
                    tick: input.Tick,
                    targetEntityId: "SUB-001",
                    capMw: nextManualPoiCap.Value,
                    metadata: poiMeta)
                : ScadaEventEmitter.PlantBessGrid.EmitNtcPlantManualPoiCapCleared(
                    eventId: $"manual-poi-cap-t{input.Tick}",
                    tick: input.Tick,
                    targetEntityId: "SUB-001",
                    metadata: poiMeta));
            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.COMPLETED, poiSummary));
        }
        else if (cmd.CommandType == CommandType.EXPAND_BESS_BLOCK)
        {
            emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitAltPlantBessExpansionDeprecated(
                eventId: $"bess-exp-dep-t{input.Tick}",
                tick: input.Tick,
                targetEntityId: "BES-001",
                controllerModuleId: PlantControllerIds.BesPlcBms,
                metadata: OtMetadata.ForController(PlantControllerIds.BesPlcBms)));
        }
        return true;
    }

    private static bool TryHandleBessPcsOrEmsCommand(
        CommandEnvelope cmd,
        EngineTickInput input,
        ElectricalAssetState? bessAssetPre,
        bool plantEmergencyActive,
        PlantEmergencyPhase plantEmergencyPhase,
        bool nextThermalLockout,
        AuxBusSource auxBusSource,
        AtsTransferMode nextAtsMode,
        double nextBessSocPct,
        List<EventEnvelope> emitted,
        ref BessPcsMode bessMode,
        ref BessEmsRules emsRules)
    {
        if (cmd.CommandType is not (CommandType.SET_BESS_PCS_MODE or CommandType.SET_BESS_EMS_RULES))
        {
            return false;
        }

        if (cmd.CommandType == CommandType.SET_BESS_PCS_MODE
            && cmd.Payload.TryGetValue("mode", out string? rawBessMode)
            && Enum.TryParse<BessPcsMode>(rawBessMode, true, out var parsedBess))
        {
            bool postIsolationEmergencyPhase = plantEmergencyPhase is PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION
                or PlantEmergencyPhase.STEP_8_READY_FOR_RESET
                or PlantEmergencyPhase.STEP_9_SYS_ARMING;
            bool allowedDuringPlantEmergency = parsedBess == BessPcsMode.IDLE
                || (postIsolationEmergencyPhase
                    && parsedBess is BessPcsMode.ISLANDED_BLACK_START
                        or BessPcsMode.CHARGE_ARBITRAGE
                        or BessPcsMode.CHARGE_CURTAILMENT);
            if (plantEmergencyActive && !allowedDuringPlantEmergency)
            {
                emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitAltPlantEmergencyCmdBlocked(
                    eventId: $"emerg-bess-blk-t{input.Tick}",
                    tick: input.Tick,
                    targetEntityId: "BES-001",
                    assetId: "BES-001",
                    actionKey: "plant_emerg_blk.pcs_energize",
                    metadata: new Dictionary<string, string> { ["sensorSource"] = "Plant Emergency Shutdown Controller" }));
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, "BES-001: Plant Emergency active."));
                return true;
            }
            bool bessLockedOut = bessAssetPre is not null && (!bessAssetPre.BreakerClosed || bessAssetPre.LotoLocked || bessAssetPre.Faulted);
            if (bessLockedOut)
            {
                emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitAltPlantBessCommandBlocked(
                    eventId: $"bess-locked-t{input.Tick}",
                    tick: input.Tick,
                    targetEntityId: "BES-001",
                    reasonKey: "plant_bess_blk.breaker_or_loto",
                    metadata: new Dictionary<string, string> { ["sensorSource"] = "BESS Power Conversion System (PCS)" }));
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                    input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, "BES-001: BESS breaker open, faulted, or in LOTO."));
            }
            else if (nextThermalLockout && parsedBess != BessPcsMode.IDLE)
            {
                emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitAltPlantBessCommandBlocked(
                    eventId: $"bess-therm-blk-t{input.Tick}",
                    tick: input.Tick,
                    targetEntityId: "BES-001",
                    reasonKey: "plant_bess_blk.thermal_lockout",
                    controllerModuleId: PlantControllerIds.BesPlcBms,
                    metadata: OtMetadata.ForController(PlantControllerIds.BesPlcBms)));
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                    input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, "BES-001: BMS thermal lockout active."));
            }
            else if (auxBusSource == AuxBusSource.BESS_ISLANDED_PCS
                && nextAtsMode == AtsTransferMode.MANUAL_BESS
                && parsedBess != BessPcsMode.ISLANDED_BLACK_START)
            {
                emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitAltPlantBessCommandBlocked(
                    eventId: $"bess-isl-blk-t{input.Tick}",
                    tick: input.Tick,
                    targetEntityId: "BES-001",
                    reasonKey: "plant_bess_blk.ats_manual_bess",
                    metadata: new Dictionary<string, string> { ["sensorSource"] = "BESS Power Conversion System (PCS)" }));
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                    input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, "BES-001: ATS-001 is locked to Manual BESS."));
            }
            else if (parsedBess == BessPcsMode.ISLANDED_BLACK_START && nextBessSocPct <= 10.0)
            {
                emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitAltPlantAuxBessTransferBlocked(
                    eventId: $"bess-blk-lowsoc-t{input.Tick}",
                    tick: input.Tick,
                    targetEntityId: "BES-001",
                    reasonKey: "plant_aux_bess_blk.low_soc"));
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                    input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, "BES-001: BESS SoC too low for black-start."));
            }
            else
            {
                bessMode = parsedBess;
                emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitNtcPlantBessPcsModeChanged(
                    eventId: $"bess-mode-t{input.Tick}",
                    tick: input.Tick,
                    targetEntityId: "BES-001",
                    modeKey: ResolveBessPcsModeLocaleKey(bessMode),
                    socPct: nextBessSocPct,
                    metadata: new Dictionary<string, string> { ["sensorSource"] = "BESS Power Conversion System (PCS)" }));
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                    input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.COMPLETED, $"BES-001: PCS mode set to {FormatBessPcsModeLabel(bessMode)}."));
            }
        }
        else if (cmd.CommandType == CommandType.SET_BESS_EMS_RULES)
        {
            if (bessAssetPre is { LotoLocked: true })
            {
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                    input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED,
                    "BES-001 ISOLATED: Electrical LOTO engaged. Controls locked out."));
                return true;
            }

            emsRules = ParseBessEmsRulesCommand(cmd, emsRules);
            emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitNtcPlantBessEmsRulesUpdated(
                eventId: $"bess-ems-rules-t{input.Tick}",
                tick: input.Tick,
                targetEntityId: "BES-001",
                arbKey: emsRules.AutoArbitrageEnabled ? "plant_toggle.on" : "plant_toggle.off",
                prioKey: ResolveChargePriorityLocaleKey(emsRules.ChargeSourcePriority),
                minSoc: emsRules.ReserveSocFloorPct,
                maxSoc: emsRules.MaxAutoSocPct,
                chgUsd: emsRules.ChargeBelowUsdPerMwh,
                disUsd: emsRules.DischargeAboveUsdPerMwh,
                tmKey: emsRules.ThermalManagementEnabled ? "plant_toggle.on" : "plant_toggle.off",
                maxChgPct: emsRules.MaxChargePowerPct,
                maxDisPct: emsRules.MaxDischargePowerPct,
                pauseTempC: emsRules.ThermalAutoPauseTempC,
                loopKey: ResolveThermalLoopModeLocaleKey(emsRules.ThermalLoopMode),
                metadata: OtMetadata.ForController(PlantControllerIds.BesPlcBms)));
            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.COMPLETED,
                "BES-001: Rules updated."));
        }
        return true;
    }

    private static bool TryHandleAtsOrBlackStartCommand(
        CommandEnvelope cmd,
        EngineTickInput input,
        List<ElectricalAssetState> assets,
        ElectricalAssetState? bessAssetPre,
        List<EventEnvelope> emitted,
        bool nextIsAtsBuilt,
        bool nextIsDieselBuilt,
        bool nextIsUpsBuilt,
        int nextSubstationTier,
        bool nextUtilityBlackout,
        double nextBessCapacityMwh,
        double nextBessSocPct,
        bool nextThermalLockout,
        AuxUnitOperatingMode nextUpsMode,
        AuxUnitOperatingMode nextDieselMode,
        double nextUpsChargePct,
        double nextUpsOutputV,
        double nextDieselOutputV,
        Func<string, bool> tryStartDieselGenerator,
        Action<string> triggerStationBlackoutLockout,
        ref AtsTransferMode nextAtsMode,
        ref AuxBusSource auxBusSource,
        ref BessPcsMode bessMode,
        ref double nextAtsBusV,
        ref bool nextDieselAtsAutoStarted,
        ref int nextDieselAtsRetransferTicks,
        ref int nextDieselAtsStartDelayTicks,
        ref int nextDieselSpoolUpTicks,
        ref int nextDieselTestTicks,
        ref bool dieselSpoolUpJustStartedThisTick,
        ref bool justEnteredUpsThisTick)
    {
        if (cmd.CommandType is not (CommandType.SET_ATS_TRANSFER_MODE or CommandType.SET_AUX_BLACK_START_SOURCE))
        {
            return false;
        }

        if (cmd.CommandType == CommandType.SET_ATS_TRANSFER_MODE
            && cmd.Payload.TryGetValue("mode", out string? rawAtsMode)
            && Enum.TryParse<AtsTransferMode>(rawAtsMode, true, out var parsedAtsMode))
        {
            if (!nextIsAtsBuilt)
            {
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, "ATS-001 is not built."));
            }
            else
            {
                var subAtsPre = assets.FirstOrDefault(static a => string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase));
                bool subOpenAtsPre = subAtsPre is null || !subAtsPre.BreakerClosed || subAtsPre.Faulted || subAtsPre.FireActive || subAtsPre.LotoLocked || subAtsPre.EmergencyLockout;
                bool gridFeedAvail = nextSubstationTier >= 1 && !nextUtilityBlackout && !subOpenAtsPre;
                bool dieselFeedAvail = nextIsDieselBuilt && IsAssetAvailable(assets, "GEN-001")
                    && (nextDieselOutputV >= 400.0 || auxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR);
                bool bessFeedAvail = nextBessCapacityMwh > 0.01 && nextBessSocPct > 10.0 && !nextThermalLockout
                    && bessMode == BessPcsMode.ISLANDED_BLACK_START
                    && IsAssetAvailable(assets, "BES-001") && IsBessAuxTieClosed(assets);
                bool upsFeedAvail = IsUpsAvailableForAux(nextIsUpsBuilt, assets, nextUpsMode, nextUpsChargePct) && nextUpsOutputV >= 100.0;
                bool atsClosed = IsAtsOnline(nextIsAtsBuilt, assets, parsedAtsMode);

                if (parsedAtsMode == AtsTransferMode.MANUAL_OFF)
                {
                    nextAtsMode = AtsTransferMode.MANUAL_OFF;
                    auxBusSource = AuxBusSource.DE_ENERGIZED;
                    nextAtsBusV = 0.0;
                    nextDieselAtsAutoStarted = false;
                    nextDieselAtsRetransferTicks = 0;
                    nextDieselAtsStartDelayTicks = 0;
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.COMPLETED, "ATS-001 transfer mode set to Manual Off."));
                }
                else if (parsedAtsMode == AtsTransferMode.MANUAL_GRID)
                {
                    if (!gridFeedAvail)
                    {
                        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, "ATS-001: 138 kV grid station service is not available."));
                    }
                    else
                    {
                        nextAtsMode = AtsTransferMode.MANUAL_GRID;
                        if (atsClosed)
                        {
                            auxBusSource = AuxBusSource.GRID_STATION_SERVICE;
                            nextAtsBusV = 480.0;
                            nextDieselAtsAutoStarted = false;
                            nextDieselAtsRetransferTicks = 0;
                            nextDieselAtsStartDelayTicks = 0;
                        }
                        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.COMPLETED, "ATS-001 transfer mode set to Manual Grid."));
                    }
                }
                else if (parsedAtsMode == AtsTransferMode.MANUAL_DIESEL)
                {
                    if (!dieselFeedAvail)
                    {
                        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, "ATS-001: GEN-001 diesel feed is not live."));
                    }
                    else
                    {
                        nextAtsMode = AtsTransferMode.MANUAL_DIESEL;
                        if (atsClosed)
                        {
                            auxBusSource = AuxBusSource.BACKUP_DIESEL_GENERATOR;
                            nextAtsBusV = 480.0;
                            nextDieselAtsAutoStarted = false;
                            nextDieselAtsRetransferTicks = 0;
                            nextDieselAtsStartDelayTicks = 0;
                        }
                        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.COMPLETED, "ATS-001 transfer mode set to Manual Diesel."));
                    }
                }
                else if (parsedAtsMode == AtsTransferMode.MANUAL_BESS)
                {
                    if (!bessFeedAvail)
                    {
                        string bessRejectMsg = bessMode != BessPcsMode.ISLANDED_BLACK_START
                            ? "ATS-001: BES-001 is not in Islanded Black-Start mode."
                            : "ATS-001: BES-001 islanded PCS feed is not available.";
                        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, bessRejectMsg));
                    }
                    else
                    {
                        nextAtsMode = AtsTransferMode.MANUAL_BESS;
                        if (atsClosed)
                        {
                            auxBusSource = AuxBusSource.BESS_ISLANDED_PCS;
                            nextAtsBusV = 480.0;
                            nextDieselAtsAutoStarted = false;
                            nextDieselAtsRetransferTicks = 0;
                            nextDieselAtsStartDelayTicks = 0;
                        }
                        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.COMPLETED, "ATS-001 transfer mode set to Manual BESS."));
                    }
                }
                else if (parsedAtsMode == AtsTransferMode.MANUAL_UPS)
                {
                    if (!upsFeedAvail)
                    {
                        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, "ATS-001: UPS-001 125 V DC feed is not live."));
                    }
                    else
                    {
                        nextAtsMode = AtsTransferMode.MANUAL_UPS;
                        if (atsClosed)
                        {
                            auxBusSource = AuxBusSource.UPS_BATTERY;
                            nextAtsBusV = 125.0;
                            nextDieselAtsAutoStarted = false;
                            nextDieselAtsRetransferTicks = 0;
                            nextDieselAtsStartDelayTicks = 0;
                            justEnteredUpsThisTick = true;
                        }
                        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.COMPLETED, "ATS-001 transfer mode set to Manual UPS."));
                    }
                }
                else
                {
                    nextAtsMode = AtsTransferMode.AUTO;
                    if (atsClosed && auxBusSource == AuxBusSource.DE_ENERGIZED)
                    {
                        if (gridFeedAvail) { auxBusSource = AuxBusSource.GRID_STATION_SERVICE; nextAtsBusV = 480.0; }
                        else if (bessFeedAvail) { auxBusSource = AuxBusSource.BESS_ISLANDED_PCS; nextAtsBusV = 480.0; }
                        else if (dieselFeedAvail) { auxBusSource = AuxBusSource.BACKUP_DIESEL_GENERATOR; nextAtsBusV = 480.0; }
                        else if (upsFeedAvail)
                        {
                            auxBusSource = AuxBusSource.UPS_BATTERY;
                            nextAtsBusV = 125.0;
                            nextDieselAtsStartDelayTicks = DispatchPricingPolicy.DieselAtsStartDelayMinutes;
                            justEnteredUpsThisTick = true;
                        }
                    }
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.COMPLETED, "ATS-001 transfer mode set to AUTO."));
                }
            }
        }
        else if (cmd.CommandType == CommandType.SET_AUX_BLACK_START_SOURCE
            && cmd.Payload.TryGetValue("source", out string? rawAuxSource)
            && Enum.TryParse<AuxBusSource>(rawAuxSource, true, out var parsedAux))
        {
            bool bessAvailForBlackStart = (bessAssetPre is null || (bessAssetPre.BreakerClosed && !bessAssetPre.LotoLocked && !bessAssetPre.Faulted && !nextThermalLockout && nextBessSocPct > 10.0))
                && IsBessAuxTieClosed(assets);
            var subPre = assets.FirstOrDefault(a => string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase));
            bool subOpenPre = subPre is not null && (!subPre.BreakerClosed || subPre.Faulted || subPre.FireActive || subPre.LotoLocked || subPre.EmergencyLockout);

            if (parsedAux == AuxBusSource.BESS_ISLANDED_PCS && !bessAvailForBlackStart)
            {
                emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitAltPlantAuxBessTransferBlocked(
                    eventId: $"aux-bess-blk-t{input.Tick}",
                    tick: input.Tick,
                    targetEntityId: "BES-001",
                    reasonKey: "plant_aux_bess_blk.unavailable",
                    metadata: new Dictionary<string, string>
                    {
                        ["commandSource"] = "SET_AUX_BUS",
                        ["sensorSource"] = "CMD: SET_AUX_BUS"
                    }));
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                    input.Tick,
                    EngineId.PLANT_BESS_GRID,
                    cmd,
                    ActuatorProgressState.REJECTED,
                    "SUB-001: BESS Islanded PCS unavailable."));
            }
            else if (parsedAux == AuxBusSource.BACKUP_DIESEL_GENERATOR)
            {
                nextDieselAtsAutoStarted = false;
                nextDieselAtsRetransferTicks = 0;
                nextDieselAtsStartDelayTicks = 0;
                if (auxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR)
                {
                    nextDieselSpoolUpTicks = 0;
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                        input.Tick,
                        EngineId.PLANT_BESS_GRID,
                        cmd,
                        ActuatorProgressState.COMPLETED,
                        "SUB-001: Backup diesel generator already online."));
                }
                else if (nextDieselSpoolUpTicks > 0)
                {
                    // Already cranking/synchronizing — keep active spool-up running cleanly.
                }
                else if (nextDieselMode == AuxUnitOperatingMode.IDLE_OFF)
                {
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                        input.Tick,
                        EngineId.PLANT_BESS_GRID,
                        cmd,
                        ActuatorProgressState.REJECTED,
                        "GEN-001 is in Idle / Off mode; black-start blocked."));
                }
                else if (tryStartDieselGenerator("manual transfer"))
                {
                    nextDieselSpoolUpTicks = 3;
                    dieselSpoolUpJustStartedThisTick = true;
                    emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitNtcPlantDieselGenStarting(
                        eventId: $"aux-dsl-start-t{input.Tick}",
                        tick: input.Tick,
                        targetEntityId: "SUB-001",
                        metadata: OtMetadata.ForSensor(PlantSensorIds.GenDslRun, PlantControllerIds.GenRtuAux)));
                }
                else
                {
                    if (nextUtilityBlackout)
                    {
                        triggerStationBlackoutLockout("backup diesel start failed with utility grid offline");
                    }
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                        input.Tick,
                        EngineId.PLANT_BESS_GRID,
                        cmd,
                        ActuatorProgressState.REJECTED,
                        "SUB-001: Backup diesel generator failed to start."));
                }
            }
            else if (parsedAux == AuxBusSource.GRID_STATION_SERVICE && (nextUtilityBlackout || subOpenPre))
            {
                emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitAltPlantAuxGridTransferBlocked(
                    eventId: $"aux-grid-blk-t{input.Tick}",
                    tick: input.Tick,
                    targetEntityId: "SUB-001",
                    reasonKey: nextUtilityBlackout ? "plant_aux_grid_blk.line_deenergized" : "plant_aux_grid_blk.breaker_open"));
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                    input.Tick,
                    EngineId.PLANT_BESS_GRID,
                    cmd,
                    ActuatorProgressState.REJECTED,
                    "SUB-001: Grid station service unavailable."));
            }
            else
            {
                bool dieselWasActive = auxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR
                    || nextDieselSpoolUpTicks > 0
                    || nextDieselTestTicks > 0;
                nextDieselSpoolUpTicks = 0;
                nextDieselTestTicks = 0;
                nextDieselAtsAutoStarted = false;
                nextDieselAtsRetransferTicks = 0;
                nextDieselAtsStartDelayTicks = 0;
                auxBusSource = parsedAux;
                if (parsedAux == AuxBusSource.BESS_ISLANDED_PCS)
                {
                    bessMode = BessPcsMode.ISLANDED_BLACK_START;
                    nextAtsMode = AtsTransferMode.MANUAL_BESS;
                }
                else if (parsedAux == AuxBusSource.GRID_STATION_SERVICE)
                {
                    nextAtsMode = AtsTransferMode.AUTO;
                    if (bessMode == BessPcsMode.ISLANDED_BLACK_START)
                    {
                        bessMode = BessPcsMode.IDLE;
                    }
                }
                else if (bessMode == BessPcsMode.ISLANDED_BLACK_START)
                {
                    bessMode = BessPcsMode.IDLE;
                }
                var auxSwMeta = nextSubstationTier >= 1
                    ? OtMetadata.ForController(PlantControllerIds.SubRtuAux)
                    : new Dictionary<string, string> { ["sensorSource"] = "Plant Control Room Interlock" };
                string srcKey = ResolveAuxSourceLocaleKey(auxBusSource);
                emitted.Add(dieselWasActive
                    ? ScadaEventEmitter.PlantBessGrid.EmitNtcPlantAuxBusSwitchedDieselStop(
                        eventId: $"aux-bus-sw-t{input.Tick}",
                        tick: input.Tick,
                        targetEntityId: "SUB-001",
                        sourceKey: srcKey,
                        metadata: auxSwMeta)
                    : ScadaEventEmitter.PlantBessGrid.EmitNtcPlantAuxBusSwitched(
                        eventId: $"aux-bus-sw-t{input.Tick}",
                        tick: input.Tick,
                        targetEntityId: "SUB-001",
                        sourceKey: srcKey,
                        metadata: auxSwMeta));
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                    input.Tick,
                    EngineId.PLANT_BESS_GRID,
                    cmd,
                    ActuatorProgressState.COMPLETED,
                    $"SUB-001: Station auxiliary bus transferred to {FormatAuxSourceLabel(auxBusSource)}."));
            }
        }
        return true;
    }

    private bool TryHandleDebugGridEconomyOverrideCommand(
        CommandEnvelope cmd,
        EngineTickInput input,
        List<ElectricalAssetState> assets,
        List<EventEnvelope> emitted,
        bool nextIsUpsBuilt,
        AuxUnitOperatingMode nextUpsMode,
        double nextUpsChargePct,
        double nextBessCapacityMwh,
        Action<string> triggerStationBlackoutLockout,
        ref double debugCashDeltaUsd,
        ref double? debugCashOverrideUsd,
        ref double? debugBessSocOverridePct,
        ref double nextBessSocPct,
        ref bool nextUtilityBlackout,
        ref int nextUtilityBlackoutTicks,
        ref bool nextRampInActive,
        ref int nextRampInTicks,
        ref AuxBusSource auxBusSource,
        ref int nextDieselAtsStartDelayTicks,
        ref bool justEnteredUpsThisTick,
        ref bool nextHvacFaulted,
        ref int nextAgcCurtailmentTicks,
        ref bool nextFireDamageActive,
        ref bool healAllBessSensors,
        ref PlantPosture posture,
        ref PlantPosture? targetPosture,
        ref int postureTicksRemaining,
        ref bool nextDieselAtsAutoStarted,
        ref int nextDieselAtsRetransferTicks,
        ref int nextDieselSpoolUpTicks,
        ref BessPcsMode bessMode,
        ref double? nextAgcCap,
        ref double nextTransmissionCap,
        ref double nextBaseloadBoostMw,
        ref double nextBaseloadPriceMult,
        ref int nextBaseloadTicks,
        ref string? nextBaseloadLabel)
    {
        if (cmd.CommandType != CommandType.DEBUG_GRID_ECONOMY_OVERRIDE)
        {
            return false;
        }

        if (cmd.CommandType == CommandType.DEBUG_GRID_ECONOMY_OVERRIDE
            && cmd.Payload.TryGetValue("action", out string? dbgGridAction))
        {
            switch (dbgGridAction.Trim().ToUpperInvariant())
            {
                case "ADD_CASH":
                    if (cmd.Payload.TryGetValue("value", out string? rawAdd)
                        && double.TryParse(rawAdd, CultureInfo.InvariantCulture, out double addAmount))
                    {
                        debugCashDeltaUsd += addAmount;
                    }
                    break;
                case "SET_CASH":
                    if (cmd.Payload.TryGetValue("value", out string? rawSet)
                        && double.TryParse(rawSet, CultureInfo.InvariantCulture, out double setAmount))
                    {
                        debugCashOverrideUsd = setAmount;
                    }
                    break;
                case "SET_BESS_SOC":
                    if (cmd.Payload.TryGetValue("value", out string? rawSoc)
                        && double.TryParse(rawSoc, CultureInfo.InvariantCulture, out double setSoc))
                    {
                        debugBessSocOverridePct = Math.Clamp(setSoc, 0.0, 100.0);
                        nextBessSocPct = debugBessSocOverridePct.Value;
                    }
                    break;
                case "FORCE_GRID_BLACKOUT":
                    nextUtilityBlackout = true;
                    nextUtilityBlackoutTicks = 0;
                    nextRampInActive = false;
                    nextRampInTicks = 0;
                    // BL-067: Match real utility blackouts (UtilityBlackoutActive + open SUB-001) without setting sticky EMERGENCY_PLANT_TRIP.
                    if (auxBusSource != AuxBusSource.UPS_BATTERY)
                    {
                        if (IsUpsAvailableForAux(nextIsUpsBuilt, assets, nextUpsMode, nextUpsChargePct))
                        {
                            auxBusSource = AuxBusSource.UPS_BATTERY;
                            nextDieselAtsStartDelayTicks = DispatchPricingPolicy.DieselAtsStartDelayMinutes;
                            justEnteredUpsThisTick = true;
                        }
                        else
                        {
                            triggerStationBlackoutLockout("grid blackout injected while UPS-001 isolated or depleted");
                        }
                    }
                    int subIdx = assets.FindIndex(a => string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase));
                    if (subIdx >= 0)
                    {
                        assets[subIdx] = assets[subIdx] with { BreakerClosed = false };
                    }
                    emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitAltPlantDebugGridBlackout(
                        eventId: $"dbg-grid-blackout-t{input.Tick}",
                        tick: input.Tick,
                        targetEntityId: "SUB-001",
                        sensorId: PlantSensorIds.SubPoiSync,
                        controllerModuleId: PlantControllerIds.SubIedPoi,
                        metadata: OtMetadata.ForSensor(PlantSensorIds.SubPoiSync, PlantControllerIds.SubIedPoi)));
                    break;
                case "TOGGLE_BESS_HVAC_FAULT":
                    if (nextBessCapacityMwh <= 0.01)
                    {
                        break;
                    }
                    nextHvacFaulted = !nextHvacFaulted;
                    emitted.Add(nextHvacFaulted
                        ? ScadaEventEmitter.PlantBessGrid.EmitAltPlantBessHvacDegradation(
                            eventId: $"dbg-bess-hvac-t{input.Tick}",
                            tick: input.Tick,
                            targetEntityId: "BES-001",
                            eventTypeOverride: "BESS_HVAC_STATE_CHANGED")
                        : ScadaEventEmitter.PlantBessGrid.EmitNtcPlantBessHvacRestored(
                            eventId: $"dbg-bess-hvac-t{input.Tick}",
                            tick: input.Tick,
                            targetEntityId: "BES-001"));
                    break;
                case "RESTORE_GRID":
                    nextUtilityBlackout = false;
                    nextUtilityBlackoutTicks = 0;
                    nextAgcCurtailmentTicks = 0;
                    nextFireDamageActive = false;
                    healAllBessSensors = true;
                    posture = PlantPosture.NORMAL_AUTO_DISPATCH;
                    targetPosture = null;
                    postureTicksRemaining = 0;
                    auxBusSource = AuxBusSource.GRID_STATION_SERVICE;
                    nextDieselAtsAutoStarted = false;
                    nextDieselAtsRetransferTicks = 0;
                    nextDieselAtsStartDelayTicks = 0;
                    nextDieselSpoolUpTicks = 0;
                    for (int ai = 0; ai < assets.Count; ai++)
                    {
                        assets[ai] = assets[ai] with { BreakerClosed = true, LotoLocked = false, Faulted = false, FireActive = false, EmergencyLockout = false };
                    }
                    if (bessMode == BessPcsMode.FAULT_ISOLATED)
                    {
                        bessMode = BessPcsMode.IDLE;
                    }
                    break;
                case "SET_AGC_CURTAILMENT_CAP":
                    nextAgcCurtailmentTicks = 0;
                    if (cmd.Payload.TryGetValue("value", out var rawAgc)
                        && double.TryParse(rawAgc, CultureInfo.InvariantCulture, out double parsedAgc)
                        && parsedAgc >= 0.0)
                    {
                        nextAgcCap = parsedAgc;
                    }
                    else
                    {
                        nextAgcCap = null;
                    }
                    break;
                case "SET_TRANSMISSION_CONGESTION_CAP":
                    if (cmd.Payload.TryGetValue("value", out var rawTx)
                        && double.TryParse(rawTx, CultureInfo.InvariantCulture, out double parsedTx)
                        && parsedTx >= 0.0)
                    {
                        nextTransmissionCap = parsedTx;
                    }
                    else
                    {
                        nextTransmissionCap = _market.TransmissionLineCapMw;
                    }
                    break;
                case "TRIGGER_BASELOAD_OUTAGE":
                    nextBaseloadBoostMw = cmd.Payload.TryGetValue("boostMw", out var rawBm) && double.TryParse(rawBm, CultureInfo.InvariantCulture, out double bm) ? Math.Max(0.0, bm) : 14.0;
                    nextBaseloadPriceMult = cmd.Payload.TryGetValue("priceMultiplier", out var rawPm) && double.TryParse(rawPm, CultureInfo.InvariantCulture, out double pm) ? Math.Clamp(pm, 1.0, 3.0) : 1.45;
                    nextBaseloadTicks = cmd.Payload.TryGetValue("durationTicks", out var rawDt) && int.TryParse(rawDt, CultureInfo.InvariantCulture, out int dt) ? Math.Max(10, dt) : 720;
                    nextBaseloadLabel = cmd.Payload.TryGetValue("label", out var rawLbl) && !string.IsNullOrWhiteSpace(rawLbl) ? rawLbl : "Regional Baseload Outage Capacity Request";
                    emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitAltPlantIsoCapacityCallCustom(
                        eventId: $"grid-209-dbg-t{input.Tick}",
                        tick: input.Tick,
                        targetEntityId: "SUB-001",
                        callLabel: nextBaseloadLabel,
                        boostMw: nextBaseloadBoostMw,
                        priceMult: nextBaseloadPriceMult,
                        controllerModuleId: PlantControllerIds.SubIedPoi,
                        metadata: OtMetadata.ForController(PlantControllerIds.SubIedPoi)));
                    break;
            }
        }
        return true;
    }
}
