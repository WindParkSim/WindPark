using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;

namespace WindPark.Engines.PlantBessGrid;

public sealed partial class PlantBessGridEngine
{
    private static bool IsAssetAvailable(IReadOnlyList<ElectricalAssetState> assets, string assetId)
    {
        var asset = assets.FirstOrDefault(a => string.Equals(a.AssetId, assetId, StringComparison.OrdinalIgnoreCase));
        return asset is null || (asset.BreakerClosed && !asset.LotoLocked && !asset.Faulted && !asset.FireActive && !asset.EmergencyLockout);
    }

    private static bool IsUpsAvailableForAux(
        bool isUpsBuilt,
        IReadOnlyList<ElectricalAssetState> assets,
        AuxUnitOperatingMode upsMode,
        double upsSocPct) =>
        isUpsBuilt
        && upsMode != AuxUnitOperatingMode.IDLE_OFF
        && upsSocPct > 0.1
        && IsAssetAvailable(assets, "UPS-001");

    private static bool IsAtsOnline(
        bool isAtsBuilt,
        IReadOnlyList<ElectricalAssetState> assets,
        AtsTransferMode atsMode) =>
        isAtsBuilt
        && atsMode != AtsTransferMode.MANUAL_OFF
        && IsAssetAvailable(assets, "ATS-001");

    private static bool IsBessAuxTieClosed(IReadOnlyList<ElectricalAssetState> assets) =>
        IsAssetAvailable(assets, "BES-001") && IsAssetAvailable(assets, "BES-AUX");

    private static Dictionary<string, SupervisionHealthState> BuildControllerHealthLookup(
        IReadOnlyList<SensorHealthRecord> sensors,
        IReadOnlyList<ElectricalAssetState> assets)
    {
        var map = new Dictionary<string, SupervisionHealthState>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < sensors.Count; i++)
        {
            var s = sensors[i];
            if (string.IsNullOrWhiteSpace(s.ControllerModuleId)) continue;
            if (!map.ContainsKey(s.ControllerModuleId))
            {
                map[s.ControllerModuleId] = SupervisionHealthState.ONLINE;
            }
        }
        for (int i = 0; i < assets.Count; i++)
        {
            var a = assets[i];
            bool isBess = string.Equals(a.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase);
            if (isBess ? !a.FireActive : (!a.Faulted && !a.FireActive)) continue;
            string? ctrlId = a.AssetId.ToUpperInvariant() switch
            {
                "UPS-001" => PlantControllerIds.UpsPlc,
                "ATS-001" => PlantControllerIds.AtsPlc,
                "GEN-001" => PlantControllerIds.GenRtuAux,
                "BES-001" => PlantControllerIds.BesPlcBms,
                _ => null
            };
            if (ctrlId is not null)
            {
                map[ctrlId] = SupervisionHealthState.WATCHDOG_FAULT;
            }
        }
        return map;
    }

    private static void ApplyGreenfieldAuxBuildCommissioning(
        IReadOnlyList<EventEnvelope> incomingEvents,
        List<ElectricalAssetState> assets,
        ref bool isUpsBuilt,
        ref bool isAtsBuilt,
        ref bool isDieselBuilt,
        ref AuxUnitOperatingMode upsMode,
        ref AuxUnitOperatingMode dieselMode,
        ref AtsTransferMode atsMode,
        ref double upsChargePct,
        ref double upsOutputV,
        ref double dieselFuelPct,
        ref double dieselBattV,
        ref double dieselOutputV,
        ref double atsBusV)
    {
        foreach (var ev in incomingEvents)
        {
            if (!string.Equals(ev.EventType, "PLANT_UPGRADE_COMMISSIONED", StringComparison.Ordinal)
                || ev.Metadata is null
                || !ev.Metadata.TryGetValue("upgradeId", out string? rawId)
                || string.IsNullOrWhiteSpace(rawId))
            {
                continue;
            }

            if (string.Equals(rawId, "BUILD_UPS_001", StringComparison.OrdinalIgnoreCase))
            {
                isUpsBuilt = true;
                upsChargePct = 42.0;
                upsMode = AuxUnitOperatingMode.IDLE_OFF;
                upsOutputV = 0.0;
                if (!assets.Any(static a => string.Equals(a.AssetId, "UPS-001", StringComparison.OrdinalIgnoreCase)))
                {
                    assets.Add(new ElectricalAssetState("UPS-001", "Station Emergency UPS", "125 V DC", "DC Bank & Charger", BreakerClosed: false, LotoLocked: true));
                }
            }
            else if (string.Equals(rawId, "BUILD_ATS_001", StringComparison.OrdinalIgnoreCase))
            {
                isAtsBuilt = true;
                atsMode = AtsTransferMode.AUTO;
                atsBusV = 0.0;
                if (!assets.Any(static a => string.Equals(a.AssetId, "ATS-001", StringComparison.OrdinalIgnoreCase)))
                {
                    assets.Add(new ElectricalAssetState("ATS-001", "Automatic Transfer Switch", "480 V AC / 125 V DC", "Station Aux Bus Tie", BreakerClosed: false, LotoLocked: true));
                }
            }
            else if (string.Equals(rawId, "BUILD_GEN_001", StringComparison.OrdinalIgnoreCase))
            {
                isDieselBuilt = true;
                dieselFuelPct = 0.0;
                dieselBattV = DispatchPricingPolicy.DieselStarterBatteryNominalV;
                dieselMode = AuxUnitOperatingMode.IDLE_OFF;
                dieselOutputV = 0.0;
                if (!assets.Any(static a => string.Equals(a.AssetId, "GEN-001", StringComparison.OrdinalIgnoreCase)))
                {
                    assets.Add(new ElectricalAssetState("GEN-001", "Backup Diesel Generator Tie Breaker", "480 V / 34.5 kV Aux", "1.5 MW Black-Start Genset", BreakerClosed: false, LotoLocked: true));
                }
            }
        }
    }

    private static void ApplyUpsWorkOrderCompletions(
        IReadOnlyList<EventEnvelope> incomingEvents,
        List<ElectricalAssetState> assets,
        List<EventEnvelope> emitted,
        long tick,
        bool isUpsBuilt,
        ref double upsChargePct,
        ref double upsOutputV,
        AuxUnitOperatingMode upsMode)
    {
        if (!isUpsBuilt) return;
        foreach (var ev in incomingEvents.Where(static e => e.EventType == "WORK_ORDER_COMPLETED" && e.Metadata is not null))
        {
            if (!ev.Metadata!.TryGetValue("templateId", out var tpl) || string.IsNullOrWhiteSpace(tpl)) continue;
            if (!string.Equals(tpl, "pw-ups-battery-service", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(tpl, "ec-ups-overhaul", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            bool isOverhaul = string.Equals(tpl, "ec-ups-overhaul", StringComparison.OrdinalIgnoreCase);
            int idx = assets.FindIndex(static a => string.Equals(a.AssetId, "UPS-001", StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                assets[idx] = assets[idx] with { Faulted = false, FireActive = false, EmergencyLockout = false };
            }
            if (isOverhaul)
            {
                upsChargePct = 100.0;
            }
            else
            {
                upsChargePct = Math.Max(upsChargePct, 60.0);
            }
            if (upsMode != AuxUnitOperatingMode.IDLE_OFF && upsChargePct > 0.1)
            {
                upsOutputV = 125.0;
            }

            emitted.Add(new EventEnvelope(
                EventId: $"ups-svc-done-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.PLANT_BESS_GRID,
                TargetEntityId: "UPS-001",
                EventType: isOverhaul ? "UPS_OVERHAUL_COMPLETED" : "UPS_SERVICE_COMPLETED",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "UPS-106",
                Summary: isOverhaul
                    ? "UPS-001: Station UPS inverter and 125 V DC bank overhaul complete. Battery restored to 100.0%."
                    : "UPS-001: Station UPS battery bank service complete. Charger and inverter faults cleared.",
                Metadata: OtMetadata.ForController(PlantControllerIds.UpsPlc)));
        }
    }

    private static void HandleAuxUnitModeCommand(
        CommandEnvelope cmd,
        long tick,
        List<ElectricalAssetState> assets,
        List<EventEnvelope> emitted,
        bool nextIsUpsBuilt,
        bool nextIsDieselBuilt,
        double nextUpsChargePct,
        double nextDieselFuelPct,
        double nextDieselLifespanPct,
        double nextDieselServiceHours,
        int dieselCurrentDay,
        int nextDieselLastTestDay,
        Func<double> nextRoll01,
        ref AuxUnitOperatingMode nextUpsMode,
        ref AuxUnitOperatingMode nextDieselMode,
        ref int nextUpsEnergizeTicks,
        ref double nextUpsOutputV,
        ref double nextDieselOutputV,
        ref int nextDieselSpoolUpTicks,
        ref bool dieselSpoolUpJustStartedThisTick,
        ref bool nextDieselAtsAutoStarted,
        ref bool nextDieselLocked,
        ref double nextDieselStarterBattV,
        ref AuxBusSource auxBusSource,
        ref double nextAtsBusV)
    {
        if (string.IsNullOrWhiteSpace(cmd.TargetEntityId)
            || !cmd.Payload.TryGetValue("mode", out string? rawUnitMode)
            || !Enum.TryParse<AuxUnitOperatingMode>(rawUnitMode, true, out var parsedUnitMode))
        {
            return;
        }

        string unitId = cmd.TargetEntityId.Trim().ToUpperInvariant();
        var unitAsset = assets.FirstOrDefault(a => string.Equals(a.AssetId, unitId, StringComparison.OrdinalIgnoreCase));
        if (unitId == "UPS-001")
        {
            if (!nextIsUpsBuilt || unitAsset is null)
            {
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, "UPS-001 is not built."));
            }
            else if (unitAsset.Faulted || unitAsset.FireActive || unitAsset.EmergencyLockout)
            {
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, "UPS-001 has an active fault/fire lockout."));
            }
            else if (parsedUnitMode == AuxUnitOperatingMode.START_RUN && unitAsset.LotoLocked)
            {
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, "UPS-001: Start / Run blocked while Electrical LOTO is engaged."));
            }
            else
            {
                nextUpsMode = parsedUnitMode;
                if (parsedUnitMode == AuxUnitOperatingMode.IDLE_OFF)
                {
                    nextUpsEnergizeTicks = 0;
                    nextUpsOutputV = 0.0;
                    if (auxBusSource == AuxBusSource.UPS_BATTERY)
                    {
                        auxBusSource = AuxBusSource.DE_ENERGIZED;
                        nextAtsBusV = 0.0;
                    }
                }
                else if (parsedUnitMode == AuxUnitOperatingMode.START_RUN)
                {
                    if (nextUpsChargePct > 0.1)
                    {
                        nextUpsEnergizeTicks = 1;
                    }
                    else
                    {
                        nextUpsOutputV = 0.0;
                    }
                }
                else if (nextUpsChargePct > 0.1)
                {
                    nextUpsEnergizeTicks = 0;
                    nextUpsOutputV = 125.0;
                }
                string upsReceipt = $"UPS-001 mode set to {parsedUnitMode}.";
                if (parsedUnitMode == AuxUnitOperatingMode.AUTO_STANDBY)
                {
                    var upsUnready = new List<string>(3);
                    if (nextUpsChargePct <= 0.1) upsUnready.Add($"battery depleted ({nextUpsChargePct:F1}%)");
                    if (!unitAsset.BreakerClosed) upsUnready.Add("tie breaker open");
                    if (unitAsset.LotoLocked) upsUnready.Add("Electrical LOTO active");
                    if (upsUnready.Count > 0)
                    {
                        string unreadyText = string.Join(", ", upsUnready);
                        emitted.Add(new EventEnvelope(
                            EventId: $"aux-205-ups-{tick}",
                            Tick: tick,
                            SourceEngine: EngineId.PLANT_BESS_GRID,
                            TargetEntityId: "UPS-001",
                            EventType: "AUX_STANDBY_PREREQUISITES_UNREADY",
                            Severity: AlarmSeverity.ADVISORY,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "AUX-205",
                            Summary: $"UPS-001: Auto-Standby selected with unready prerequisites ({unreadyText}). Auto-start unavailable until prerequisites clear.",
                            Metadata: OtMetadata.ForController(PlantControllerIds.UpsPlc)));
                        upsReceipt = $"UPS-001 mode set to AUTO_STANDBY (unready: {unreadyText}).";
                    }
                }
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.COMPLETED, upsReceipt));
            }
        }
        else if (unitId == "GEN-001")
        {
            if (!nextIsDieselBuilt || unitAsset is null)
            {
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, "GEN-001 is not built."));
            }
            else if (unitAsset.Faulted || unitAsset.FireActive || unitAsset.EmergencyLockout)
            {
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, "GEN-001 has an active fault/fire lockout."));
            }
            else if (parsedUnitMode == AuxUnitOperatingMode.START_RUN && unitAsset.LotoLocked)
            {
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, "GEN-001: Start / Run blocked while Electrical LOTO is engaged."));
            }
            else if (parsedUnitMode == AuxUnitOperatingMode.START_RUN)
            {
                if (TryStartDieselGeneratorCore(
                    "manual Start / Run",
                    tick,
                    assets,
                    emitted,
                    nextDieselFuelPct,
                    nextDieselLifespanPct,
                    nextDieselServiceHours,
                    dieselCurrentDay,
                    nextDieselLastTestDay,
                    nextRoll01,
                    ref nextDieselLocked,
                    ref nextDieselStarterBattV,
                    requireBreakerClosed: false))
                {
                    nextDieselMode = AuxUnitOperatingMode.START_RUN;
                    nextDieselSpoolUpTicks = 3;
                    dieselSpoolUpJustStartedThisTick = true;
                    nextDieselAtsAutoStarted = false;
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.COMPLETED, "GEN-001 Start / Run initiated (open-breaker warm-up allowed)."));
                }
                else
                {
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, "GEN-001 failed to start."));
                }
            }
            else
            {
                nextDieselMode = parsedUnitMode;
                if (parsedUnitMode == AuxUnitOperatingMode.IDLE_OFF)
                {
                    nextDieselSpoolUpTicks = 0;
                    nextDieselOutputV = 0.0;
                    nextDieselAtsAutoStarted = false;
                }
                string genReceipt = $"GEN-001 mode set to {parsedUnitMode}.";
                if (parsedUnitMode == AuxUnitOperatingMode.AUTO_STANDBY)
                {
                    var genUnready = new List<string>(4);
                    if (nextDieselFuelPct <= 0.5) genUnready.Add($"fuel tank empty ({nextDieselFuelPct:F1}%)");
                    if (!unitAsset.BreakerClosed) genUnready.Add("tie breaker open");
                    if (unitAsset.LotoLocked) genUnready.Add("Electrical LOTO active");
                    if (nextDieselLocked) genUnready.Add("start lockout active");
                    if (genUnready.Count > 0)
                    {
                        string unreadyText = string.Join(", ", genUnready);
                        emitted.Add(new EventEnvelope(
                            EventId: $"aux-205-gen-{tick}",
                            Tick: tick,
                            SourceEngine: EngineId.PLANT_BESS_GRID,
                            TargetEntityId: "GEN-001",
                            EventType: "AUX_STANDBY_PREREQUISITES_UNREADY",
                            Severity: AlarmSeverity.ADVISORY,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "AUX-205",
                            Summary: $"GEN-001: Auto-Standby selected with unready prerequisites ({unreadyText}). Auto-start unavailable until prerequisites clear.",
                            Metadata: OtMetadata.ForController(PlantControllerIds.GenRtuAux)));
                        genReceipt = $"GEN-001 mode set to AUTO_STANDBY (unready: {unreadyText}).";
                    }
                }
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.COMPLETED, genReceipt));
            }
        }
    }

    private static void HandleSwitchyardBreakerOrLotoCommand(
        CommandEnvelope cmd,
        PlantBessGridState prev,
        long tick,
        List<ElectricalAssetState> assets,
        List<EventEnvelope> emitted,
        bool plantEmergencyActive,
        PlantEmergencyPhase plantEmergencyPhase,
        bool nextUtilityBlackout,
        int nextSubstationTier,
        double nextBessCapacityMwh,
        double nextBessSocPct,
        bool nextThermalLockout,
        bool nextIsUpsBuilt,
        bool nextIsAtsBuilt,
        bool nextIsDieselBuilt,
        AuxUnitOperatingMode nextUpsMode,
        AuxUnitOperatingMode nextDieselMode,
        AtsTransferMode nextAtsMode,
        double nextUpsChargePct,
        int nextUpsEnergizeTicks,
        double nextUpsOutputV,
        ref double nextDieselOutputV,
        Action<string> triggerBlackout,
        ref AuxBusSource auxBusSource,
        ref BessPcsMode bessMode,
        ref int nextDieselSpoolUpTicks,
        ref int nextDieselTestTicks,
        ref bool nextDieselAtsAutoStarted,
        ref int nextDieselAtsRetransferTicks,
        ref int nextDieselAtsStartDelayTicks,
        ref bool justEnteredUpsThisTick,
        ref double nextAtsBusV,
        IReadOnlyList<OtControllerRuntimeState>? controllerStates = null)
    {
        int idx = assets.FindIndex(a => string.Equals(a.AssetId, cmd.TargetEntityId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0)
        {
            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                tick,
                EngineId.PLANT_BESS_GRID,
                cmd,
                ActuatorProgressState.REJECTED,
                $"{cmd.TargetEntityId}: Unknown switchyard asset."));
            return;
        }
        var asset = assets[idx];

        switch (cmd.CommandType)
        {
            case CommandType.ISOLATE_ELECTRICAL_ASSET:
            case CommandType.OPEN_ELECTRICAL_BREAKER:
                if (asset.BreakerClosed)
                {
                    assets[idx] = asset with { BreakerClosed = false };
                    if (string.Equals(asset.AssetId, "GEN-001", StringComparison.OrdinalIgnoreCase)
                        && (auxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR || nextDieselSpoolUpTicks > 0 || nextDieselTestTicks > 0))
                    {
                        if (nextDieselMode != AuxUnitOperatingMode.START_RUN)
                        {
                            nextDieselSpoolUpTicks = 0;
                            nextDieselTestTicks = 0;
                            nextDieselOutputV = 0.0;
                        }
                        nextDieselAtsAutoStarted = false;
                        nextDieselAtsRetransferTicks = 0;
                        if (auxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR)
                        {
                            var subCur = assets.FirstOrDefault(static a => string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase));
                            bool subClosedHealthy = subCur is not null && subCur.BreakerClosed && !subCur.LotoLocked && !subCur.Faulted && !subCur.FireActive && !subCur.EmergencyLockout;
                            if (!nextUtilityBlackout && subClosedHealthy)
                            {
                                auxBusSource = AuxBusSource.GRID_STATION_SERVICE;
                            }
                            else if (IsUpsAvailableForAux(nextIsUpsBuilt, assets, nextUpsMode, nextUpsChargePct))
                            {
                                auxBusSource = AuxBusSource.UPS_BATTERY;
                                nextDieselAtsStartDelayTicks = DispatchPricingPolicy.DieselAtsStartDelayMinutes;
                                justEnteredUpsThisTick = true;
                            }
                            else
                            {
                                triggerBlackout("GEN-001 tie breaker opened while energizing station aux bus");
                            }
                        }
                    }
                    else if (string.Equals(asset.AssetId, "UPS-001", StringComparison.OrdinalIgnoreCase)
                        && auxBusSource == AuxBusSource.UPS_BATTERY)
                    {
                        triggerBlackout("UPS-001 breaker opened while carrying station aux bus");
                    }
                    else if (string.Equals(asset.AssetId, "ATS-001", StringComparison.OrdinalIgnoreCase))
                    {
                        auxBusSource = AuxBusSource.DE_ENERGIZED;
                        nextAtsBusV = 0.0;
                    }
                    else if (string.Equals(asset.AssetId, "BES-AUX", StringComparison.OrdinalIgnoreCase)
                        && auxBusSource == AuxBusSource.BESS_ISLANDED_PCS)
                    {
                        bessMode = BessPcsMode.IDLE;
                        if (nextAtsMode == AtsTransferMode.MANUAL_BESS)
                        {
                            triggerBlackout("BES-AUX isolator opened while manual BESS carried station aux bus");
                        }
                        else if (IsUpsAvailableForAux(nextIsUpsBuilt, assets, nextUpsMode, nextUpsChargePct))
                        {
                            auxBusSource = AuxBusSource.UPS_BATTERY;
                            nextDieselAtsStartDelayTicks = DispatchPricingPolicy.DieselAtsStartDelayMinutes;
                            justEnteredUpsThisTick = true;
                        }
                        else
                        {
                            triggerBlackout("BES-AUX isolator opened while BESS carried station aux bus");
                        }
                    }
                    emitted.Add(new EventEnvelope(
                        EventId: $"elec-iso-{asset.AssetId}-t{tick}",
                        Tick: tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: asset.AssetId,
                        EventType: "ELECTRICAL_ASSET_ISOLATED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "ELEC-101",
                        Summary: $"{asset.AssetId}: {asset.DisplayName} breaker opened and isolated.",
                        Metadata: new Dictionary<string, string> { ["sensorSource"] = $"Substation Switchgear PLC ({asset.AssetId})" }));
                }
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                    tick,
                    EngineId.PLANT_BESS_GRID,
                    cmd,
                    ActuatorProgressState.COMPLETED,
                    $"{asset.AssetId}: Breaker opened and isolated."));
                break;

            case CommandType.ENGAGE_ELECTRICAL_LOTO:
                if (asset.LotoLocked)
                {
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                        tick,
                        EngineId.PLANT_BESS_GRID,
                        cmd,
                        ActuatorProgressState.COMPLETED,
                        $"{asset.AssetId}: Electrical LOTO already active."));
                    break;
                }
                if (asset.LotoTransitionTicksRemaining > 0)
                {
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                        tick,
                        EngineId.PLANT_BESS_GRID,
                        cmd,
                        ActuatorProgressState.EXECUTING,
                        $"{asset.AssetId}: Electrical LOTO verification in progress ({asset.LotoTransitionTicksRemaining} min remaining)."));
                    break;
                }
                if (asset.BreakerClosed)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"elec-loto-need-iso-{asset.AssetId}-t{tick}",
                        Tick: tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: asset.AssetId,
                        EventType: "ELECTRICAL_LOTO_REQUIRES_ISOLATION",
                        Severity: AlarmSeverity.ADVISORY,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "LOTO-202",
                        Summary: $"{asset.AssetId}: Electrical LOTO rejected. {asset.DisplayName} breaker closed.",
                        Metadata: new Dictionary<string, string> { ["sensorSource"] = $"Switchyard Safety Interlock ({asset.AssetId})" }));
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                        tick,
                        EngineId.PLANT_BESS_GRID,
                        cmd,
                        ActuatorProgressState.REJECTED,
                        $"{asset.AssetId}: Electrical LOTO rejected. Breaker closed."));
                    break;
                }
                if (string.Equals(asset.AssetId, "GEN-001", StringComparison.OrdinalIgnoreCase)
                    && (auxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR || nextDieselSpoolUpTicks > 0 || nextDieselTestTicks > 0 || nextDieselMode == AuxUnitOperatingMode.START_RUN))
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"elec-loto-gen-run-{asset.AssetId}-t{tick}",
                        Tick: tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: asset.AssetId,
                        EventType: "ELECTRICAL_LOTO_REQUIRES_ISOLATION",
                        Severity: AlarmSeverity.ADVISORY,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "LOTO-202",
                        Summary: "GEN-001: Electrical LOTO rejected. Backup diesel generator is currently running/energized.",
                        Metadata: OtMetadata.ForController(PlantControllerIds.GenRtuAux)));
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                        tick,
                        EngineId.PLANT_BESS_GRID,
                        cmd,
                        ActuatorProgressState.REJECTED,
                        "GEN-001: Electrical LOTO rejected while diesel generator is running."));
                    break;
                }
                if (string.Equals(asset.AssetId, "UPS-001", StringComparison.OrdinalIgnoreCase)
                    && (auxBusSource == AuxBusSource.UPS_BATTERY || nextUpsMode == AuxUnitOperatingMode.START_RUN))
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"elec-loto-ups-run-{asset.AssetId}-t{tick}",
                        Tick: tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: asset.AssetId,
                        EventType: "ELECTRICAL_LOTO_REQUIRES_ISOLATION",
                        Severity: AlarmSeverity.ADVISORY,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "LOTO-202",
                        Summary: "UPS-001: Electrical LOTO rejected. Station UPS is energized or carrying the auxiliary bus.",
                        Metadata: OtMetadata.ForController(PlantControllerIds.UpsPlc)));
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                        tick,
                        EngineId.PLANT_BESS_GRID,
                        cmd,
                        ActuatorProgressState.REJECTED,
                        "UPS-001: Electrical LOTO rejected while UPS is energized or carrying aux load."));
                    break;
                }

                // 3-tick physical LOTO verification & padlock application transition (Playtest #9 / #21).
                assets[idx] = asset with { BreakerClosed = false, LotoTransitionTicksRemaining = 3, PendingLotoTarget = true };
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                    tick,
                    EngineId.PLANT_BESS_GRID,
                    cmd,
                    ActuatorProgressState.EXECUTING,
                    $"{asset.AssetId}: Engaging electrical LOTO (3 min verification)...",
                    estimatedTicksRemaining: 3));
                break;

            case CommandType.REMOVE_ELECTRICAL_LOTO:
                if (asset.LotoTransitionTicksRemaining > 0)
                {
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                        tick,
                        EngineId.PLANT_BESS_GRID,
                        cmd,
                        ActuatorProgressState.EXECUTING,
                        $"{asset.AssetId}: Electrical LOTO transition in progress ({asset.LotoTransitionTicksRemaining} min remaining)."));
                    break;
                }
                if (asset.LotoLocked)
                {
                    // 3-tick physical LOTO tag removal & zero-energy verification transition (Playtest #9 / #21).
                    assets[idx] = asset with { BreakerClosed = false, LotoTransitionTicksRemaining = 3, PendingLotoTarget = false };
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                        tick,
                        EngineId.PLANT_BESS_GRID,
                        cmd,
                        ActuatorProgressState.EXECUTING,
                        $"{asset.AssetId}: Removing electrical LOTO (3 min verification)...",
                        estimatedTicksRemaining: 3));
                    break;
                }
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                    tick,
                    EngineId.PLANT_BESS_GRID,
                    cmd,
                    ActuatorProgressState.COMPLETED,
                    $"{asset.AssetId}: Electrical LOTO already clear."));
                break;

            case CommandType.RESTORE_ELECTRICAL_ASSET:
            case CommandType.CLOSE_ELECTRICAL_BREAKER:
                bool isBlackStartEmergencyReconnect = (string.Equals(asset.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(asset.AssetId, "BES-AUX", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(asset.AssetId, "GEN-001", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(asset.AssetId, "UPS-001", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(asset.AssetId, "ATS-001", StringComparison.OrdinalIgnoreCase))
                    && plantEmergencyPhase is PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION
                        or PlantEmergencyPhase.STEP_8_READY_FOR_RESET
                        or PlantEmergencyPhase.STEP_9_SYS_ARMING;
                if (plantEmergencyActive && !isBlackStartEmergencyReconnect)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"emerg-brk-blk-{asset.AssetId}-t{tick}",
                        Tick: tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: asset.AssetId,
                        EventType: "PLANT_EMERGENCY_COMMAND_BLOCKED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "EMERG-203",
                        Summary: $"{asset.AssetId}: Breaker close command failed. Plant Emergency isolation is active.",
                        Metadata: new Dictionary<string, string> { ["sensorSource"] = "Plant Emergency Shutdown Controller" }));
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                        tick,
                        EngineId.PLANT_BESS_GRID,
                        cmd,
                        ActuatorProgressState.REJECTED,
                        $"{asset.AssetId}: Breaker close failed. Plant Emergency isolation is active."));
                    break;
                }
                if (asset.LotoLocked)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"elec-loto-blk-{asset.AssetId}-t{tick}",
                        Tick: tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: asset.AssetId,
                        EventType: "LOTO_COMMAND_BLOCKED",
                        Severity: AlarmSeverity.ADVISORY,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "LOTO-203",
                        Summary: $"{asset.AssetId}: Breaker close rejected. Electrical LOTO active on {asset.DisplayName}.",
                        Metadata: new Dictionary<string, string> { ["sensorSource"] = $"Switchyard Safety Interlock ({asset.AssetId})" }));
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                        tick,
                        EngineId.PLANT_BESS_GRID,
                        cmd,
                        ActuatorProgressState.REJECTED,
                        $"{asset.AssetId}: Breaker close rejected. Electrical LOTO active."));
                    break;
                }
                if (asset.EmergencyLockout || asset.FireActive || asset.Faulted)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"elec-fault-blk-{asset.AssetId}-t{tick}",
                        Tick: tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: asset.AssetId,
                        EventType: "ELECTRICAL_RESTORE_BLOCKED",
                        Severity: AlarmSeverity.WARNING,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "ELEC-204",
                        Summary: $"{asset.AssetId}: Breaker close rejected. Fault/fire lockout active on {asset.DisplayName}.",
                        Metadata: new Dictionary<string, string> { ["sensorSource"] = $"Switchyard Protection Relay ({asset.AssetId})" }));
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                        tick,
                        EngineId.PLANT_BESS_GRID,
                        cmd,
                        ActuatorProgressState.REJECTED,
                        $"{asset.AssetId}: Breaker close rejected. Fault/fire lockout active."));
                    break;
                }

                // BL-153: Gate breaker close on latched IED ANSI 86 lockout (except DEBUG_TOOLS).
                string? iedIdForAsset = OtControllerPolicy.ResolveIedModuleIdForAsset(asset.AssetId);
                var iedStateForAsset = iedIdForAsset is not null ? OtControllerPolicy.FindState(controllerStates, iedIdForAsset) : null;
                if (cmd.Issuer != CommandIssuer.DEBUG_TOOLS && iedStateForAsset?.Ansi86LockoutLatched == true)
                {
                    string tripCode = string.IsNullOrWhiteSpace(iedStateForAsset.Ansi86TripCode) ? "86" : iedStateForAsset.Ansi86TripCode;
                    string msg = $"{asset.AssetId}: Breaker close rejected. ANSI 86 lockout latched on {iedIdForAsset} ({tripCode}). Reset 86 relay first.";
                    emitted.Add(new EventEnvelope(
                        EventId: $"elec-86-blk-{asset.AssetId}-t{tick}",
                        Tick: tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: asset.AssetId,
                        EventType: "ELECTRICAL_RESTORE_BLOCKED_ANSI86",
                        Severity: AlarmSeverity.WARNING,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "ELEC-208",
                        Summary: msg,
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = $"Protective Relay ({iedIdForAsset})",
                            ["controllerModuleId"] = iedIdForAsset!
                        }));
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                        tick,
                        EngineId.PLANT_BESS_GRID,
                        cmd,
                        ActuatorProgressState.REJECTED,
                        msg));
                    break;
                }

                // Dedicated BES-AUX back-feed safety interlock (zero back-feed while BES-001 is in LOTO).
                if (string.Equals(asset.AssetId, "BES-AUX", StringComparison.OrdinalIgnoreCase)
                    && assets.Any(static a => string.Equals(a.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase) && a.LotoLocked))
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"elec-besaux-backfeed-{tick}",
                        Tick: tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "BES-AUX",
                        EventType: "LOTO_COMMAND_BLOCKED",
                        Severity: AlarmSeverity.ADVISORY,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "LOTO-203",
                        Summary: "BES-AUX: Breaker close blocked while BES-001 is in Electrical LOTO (prevents ATS back-feed).",
                        Metadata: OtMetadata.ForController(PlantControllerIds.BesPlcPcs)));
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                        tick,
                        EngineId.PLANT_BESS_GRID,
                        cmd,
                        ActuatorProgressState.REJECTED,
                        "BES-AUX: Blocked while BES-001 is in Electrical LOTO (prevents ATS back-feed)."));
                    break;
                }

                var cpEvalState = prev with
                {
                    SubstationTier = nextSubstationTier,
                    UtilityBlackoutActive = nextUtilityBlackout,
                    AuxBusSource = auxBusSource,
                    ElectricalAssets = assets,
                    BessCapacityMwh = nextBessCapacityMwh,
                    BessSocPct = nextBessSocPct,
                    BessThermalLockoutActive = nextThermalLockout,
                    IsUpsBuilt = nextIsUpsBuilt,
                    IsAtsBuilt = nextIsAtsBuilt,
                    IsDieselBuilt = nextIsDieselBuilt,
                    UpsOperatingMode = nextUpsMode,
                    DieselOperatingMode = nextDieselMode,
                    AtsTransferMode = nextAtsMode,
                    UpsChargePct = nextUpsChargePct,
                    UpsEnergizeTicksRemaining = nextUpsEnergizeTicks,
                    UpsOutputVoltageV = nextUpsOutputV,
                    DieselOutputVoltageV = nextDieselOutputV,
                    DieselSpoolUpTicksRemaining = nextDieselSpoolUpTicks,
                    AtsBusVoltageV = nextAtsBusV
                };
                var cpCtrlHealth = BuildControllerHealthLookup(prev.SensorHealth ?? Array.Empty<SensorHealthRecord>(), assets);
                var cpResult = BreakerControlPowerEvaluator.Evaluate(asset.AssetId, cpEvalState, cpCtrlHealth);
                if (cmd.Issuer != CommandIssuer.DEBUG_TOOLS && cpResult.State != BreakerControlPowerState.ENERGIZED)
                {
                    bool sensorFault = cpResult.State == BreakerControlPowerState.SENSOR_FAULT;
                    emitted.Add(new EventEnvelope(
                        EventId: $"elec-cp-blk-{asset.AssetId}-t{tick}",
                        Tick: tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: asset.AssetId,
                        EventType: sensorFault ? "BREAKER_CONTROL_SENSOR_FAULT" : "STATION_BLACKOUT_CONTROL_LOCKED",
                        Severity: sensorFault ? AlarmSeverity.CRITICAL : AlarmSeverity.WARNING,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: sensorFault ? "SENS-401" : "AUX-208",
                        Summary: $"{asset.AssetId}: Breaker close blocked. {cpResult.Reason}",
                        Metadata: new Dictionary<string, string>
                        {
                            ["controllerModuleId"] = cpResult.ControllerModuleId,
                            ["sensorId"] = cpResult.BackingSensorId,
                            ["sensorSource"] = $"{cpResult.BackingSensorId} ({cpResult.ControllerModuleId})"
                        }));
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                        tick,
                        EngineId.PLANT_BESS_GRID,
                        cmd,
                        ActuatorProgressState.REJECTED,
                        $"{asset.AssetId}: {cpResult.Reason}"));
                    break;
                }

                assets[idx] = asset with { BreakerClosed = true };
                if (string.Equals(asset.AssetId, "ATS-001", StringComparison.OrdinalIgnoreCase) && auxBusSource == AuxBusSource.DE_ENERGIZED && nextAtsMode != AtsTransferMode.MANUAL_OFF)
                {
                    var subNow = assets.FirstOrDefault(static a => string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase));
                    bool gridIn = nextSubstationTier >= 1 && !nextUtilityBlackout && subNow is { BreakerClosed: true, LotoLocked: false, Faulted: false, FireActive: false };
                    bool bessIn = nextBessCapacityMwh > 0.01 && nextBessSocPct > 10.0 && !nextThermalLockout
                        && bessMode == BessPcsMode.ISLANDED_BLACK_START && IsAssetAvailable(assets, "BES-001") && IsBessAuxTieClosed(assets);
                    bool genIn = nextIsDieselBuilt && nextDieselOutputV >= 400.0 && IsAssetAvailable(assets, "GEN-001");
                    bool upsIn = IsUpsAvailableForAux(nextIsUpsBuilt, assets, nextUpsMode, nextUpsChargePct) && nextUpsOutputV >= 100.0;
                    if (gridIn) { auxBusSource = AuxBusSource.GRID_STATION_SERVICE; nextAtsBusV = 480.0; }
                    else if (bessIn) { auxBusSource = AuxBusSource.BESS_ISLANDED_PCS; nextAtsBusV = 480.0; }
                    else if (genIn) { auxBusSource = AuxBusSource.BACKUP_DIESEL_GENERATOR; nextAtsBusV = 480.0; }
                    else if (upsIn)
                    {
                        auxBusSource = AuxBusSource.UPS_BATTERY;
                        nextAtsBusV = 125.0;
                        nextDieselAtsStartDelayTicks = DispatchPricingPolicy.DieselAtsStartDelayMinutes;
                        justEnteredUpsThisTick = true;
                    }
                }
                emitted.Add(new EventEnvelope(
                    EventId: $"elec-restored-{asset.AssetId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: asset.AssetId,
                    EventType: "ELECTRICAL_ASSET_RESTORED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "ELEC-102",
                    Summary: $"{asset.AssetId}: {asset.DisplayName} breaker closed and re-energized.",
                    Metadata: new Dictionary<string, string> { ["sensorSource"] = $"Substation Switchgear PLC ({asset.AssetId})" }));
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                    tick,
                    EngineId.PLANT_BESS_GRID,
                    cmd,
                    ActuatorProgressState.COMPLETED,
                    $"{asset.AssetId}: Breaker closed and re-energized."));
                break;
        }
    }

    /// <summary>
    /// Reconciles ATS-001 source selection across all healthy, voltage-feeding sources with strict AUTO priority:
    /// 1. Grid -> 2. BESS (ISLANDED_BLACK_START) -> 3. Diesel (>= 400 V) -> 4. UPS (125 V).
    /// </summary>
    private static void ReconcileAtsAuxBus(
        long tick,
        int simulatedMinutesPerTick,
        List<ElectricalAssetState> assets,
        List<EventEnvelope> emitted,
        int nextSubstationTier,
        bool nextUtilityBlackout,
        bool substationOpen,
        bool nextIsAtsBuilt,
        bool nextIsDieselBuilt,
        bool nextIsUpsBuilt,
        double nextBessCapacityMwh,
        double nextBessSocPct,
        bool nextThermalLockout,
        BessPcsMode bessMode,
        AuxUnitOperatingMode nextUpsMode,
        AuxUnitOperatingMode nextDieselMode,
        AtsTransferMode nextAtsMode,
        double nextUpsChargePct,
        double nextUpsOutputV,
        double nextDieselOutputV,
        Action<string> triggerBlackout,
        ref AuxBusSource auxBusSource,
        ref double nextAtsBusV,
        ref bool nextDieselAtsAutoStarted,
        ref int nextDieselAtsRetransferTicks,
        ref int nextDieselAtsStartDelayTicks,
        ref int nextDieselSpoolUpTicks,
        ref bool justEnteredUpsThisTick)
    {
        bool gridFeedAvail = nextSubstationTier >= 1 && !nextUtilityBlackout && !substationOpen;
        double bessSocMin = BreakerControlPowerEvaluator.GetIslandedBessMinSocPct(auxBusSource);
        bool bessFeedAvail = nextBessCapacityMwh > 0.01 && nextBessSocPct > bessSocMin && !nextThermalLockout
            && bessMode == BessPcsMode.ISLANDED_BLACK_START
            && IsAssetAvailable(assets, "BES-001") && IsBessAuxTieClosed(assets);
        bool dieselFeedAvail = nextIsDieselBuilt && IsAssetAvailable(assets, "GEN-001")
            && nextDieselMode != AuxUnitOperatingMode.IDLE_OFF
            && (nextDieselOutputV >= 400.0 || auxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR);
        bool upsFeedAvail = IsUpsAvailableForAux(nextIsUpsBuilt, assets, nextUpsMode, nextUpsChargePct) && nextUpsOutputV >= 100.0;

        if (!IsAtsOnline(nextIsAtsBuilt, assets, nextAtsMode))
        {
            nextDieselAtsStartDelayTicks = 0;
            nextDieselAtsRetransferTicks = 0;
            auxBusSource = AuxBusSource.DE_ENERGIZED;
            nextAtsBusV = 0.0;
            return;
        }

        if (nextAtsMode == AtsTransferMode.MANUAL_UPS)
        {
            nextDieselAtsStartDelayTicks = 0;
            nextDieselAtsRetransferTicks = 0;
            if (upsFeedAvail) auxBusSource = AuxBusSource.UPS_BATTERY;
            else triggerBlackout("manual UPS feed lost or isolated");
            return;
        }
        if (nextAtsMode == AtsTransferMode.MANUAL_DIESEL)
        {
            nextDieselAtsStartDelayTicks = 0;
            nextDieselAtsRetransferTicks = 0;
            if (dieselFeedAvail) auxBusSource = AuxBusSource.BACKUP_DIESEL_GENERATOR;
            else triggerBlackout("manual diesel feed lost or isolated");
            return;
        }
        if (nextAtsMode == AtsTransferMode.MANUAL_BESS)
        {
            nextDieselAtsStartDelayTicks = 0;
            nextDieselAtsRetransferTicks = 0;
            if (bessFeedAvail) auxBusSource = AuxBusSource.BESS_ISLANDED_PCS;
            else triggerBlackout("manual BESS islanded PCS feed lost or isolated");
            return;
        }
        if (nextAtsMode == AtsTransferMode.MANUAL_GRID)
        {
            nextDieselAtsStartDelayTicks = 0;
            nextDieselAtsRetransferTicks = 0;
            if (gridFeedAvail) auxBusSource = AuxBusSource.GRID_STATION_SERVICE;
            else triggerBlackout("manual 138 kV grid station service lost");
            return;
        }

        // AUTO priority: 1. Grid -> 2. BESS (ISLANDED_BLACK_START) -> 3. Diesel (>= 400 V) -> 4. UPS (125 V).
        if (gridFeedAvail)
        {
            nextDieselAtsStartDelayTicks = 0;
            if (auxBusSource == AuxBusSource.DE_ENERGIZED)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"aux-grid-restored-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: "STATION_AUX_RESTORED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "AUX-102",
                    Summary: "SUB-001: Utility 138 kV station service restored. Station auxiliary bus re-energized.",
                    Metadata: OtMetadata.ForController(PlantControllerIds.SubRtuAux)));
                auxBusSource = AuxBusSource.GRID_STATION_SERVICE;
                nextDieselAtsAutoStarted = false;
                nextDieselAtsRetransferTicks = 0;
            }
            else if (auxBusSource is AuxBusSource.UPS_BATTERY or AuxBusSource.BESS_ISLANDED_PCS)
            {
                // BESS stays in ISLANDED_BLACK_START as a standby feed (yellow pips, trickle draw).
                auxBusSource = AuxBusSource.GRID_STATION_SERVICE;
                nextDieselAtsRetransferTicks = 0;
            }
            else if (auxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR && nextDieselAtsAutoStarted)
            {
                int holdStart = nextDieselAtsRetransferTicks > 0
                    ? nextDieselAtsRetransferTicks
                    : DispatchPricingPolicy.DieselAtsRetransferDelayMinutes;
                nextDieselAtsRetransferTicks = Math.Max(0, holdStart - Math.Max(1, simulatedMinutesPerTick));
                if (nextDieselAtsRetransferTicks == 0)
                {
                    auxBusSource = AuxBusSource.GRID_STATION_SERVICE;
                    nextDieselAtsAutoStarted = false;
                    emitted.Add(new EventEnvelope(
                        EventId: $"aux-ats-grid-restore-t{tick}",
                        Tick: tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "SUB-001",
                        EventType: "AUX_BUS_ATS_AUTO_GRID_RESTORE",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "AUX-101",
                        Summary: "SUB-001: Utility 138 kV station service stabilized. Substation ATS retransferred auxiliary bus to Utility Grid Station Service and shut down backup diesel generator.",
                        Metadata: OtMetadata.ForSensor(PlantSensorIds.GenDslRun, PlantControllerIds.GenRtuAux)));
                }
            }
            else if (auxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR && nextDieselMode == AuxUnitOperatingMode.START_RUN)
            {
                // Diesel stays in manual START_RUN as standby feed (yellow pips, unloaded idle).
                auxBusSource = AuxBusSource.GRID_STATION_SERVICE;
                nextDieselAtsRetransferTicks = 0;
            }
            else
            {
                nextDieselAtsRetransferTicks = 0;
            }
            return;
        }

        nextDieselAtsRetransferTicks = 0;
        if (bessFeedAvail)
        {
            if (auxBusSource != AuxBusSource.BESS_ISLANDED_PCS)
            {
                bool wasBlackout = auxBusSource == AuxBusSource.DE_ENERGIZED;
                auxBusSource = AuxBusSource.BESS_ISLANDED_PCS;
                nextDieselAtsStartDelayTicks = 0;
                if (nextDieselAtsAutoStarted)
                {
                    nextDieselAtsAutoStarted = false;
                    nextDieselSpoolUpTicks = 0;
                }
                emitted.Add(new EventEnvelope(
                    EventId: $"aux-bess-online-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "BES-001",
                    EventType: wasBlackout ? "STATION_AUX_RESTORED" : "AUX_BUS_SOURCE_CHANGED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: wasBlackout ? "AUX-102" : "AUX-101",
                    Summary: wasBlackout
                        ? "BES-001: BESS Islanded PCS energized station auxiliary bus (ATS AUTO priority #2)."
                        : "BES-001: ATS transferred auxiliary bus to BESS Islanded PCS (priority #2).",
                    Metadata: OtMetadata.ForController(PlantControllerIds.BesPlcPcs)));
            }
            return;
        }

        if (dieselFeedAvail)
        {
            if (auxBusSource != AuxBusSource.BACKUP_DIESEL_GENERATOR)
            {
                bool wasBlackout = auxBusSource == AuxBusSource.DE_ENERGIZED;
                auxBusSource = AuxBusSource.BACKUP_DIESEL_GENERATOR;
                nextDieselAtsStartDelayTicks = 0;
                if (wasBlackout)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"aux-dsl-online-t{tick}",
                        Tick: tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "SUB-001",
                        EventType: "STATION_AUX_RESTORED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "AUX-102",
                        Summary: "SUB-001: Backup diesel generator synchronized and online. Station auxiliary bus re-energized.",
                        Metadata: OtMetadata.ForSensor(PlantSensorIds.GenDslRun, PlantControllerIds.GenRtuAux)));
                }
            }
            return;
        }

        if (upsFeedAvail)
        {
            if (auxBusSource != AuxBusSource.UPS_BATTERY && auxBusSource != AuxBusSource.DE_ENERGIZED)
            {
                auxBusSource = AuxBusSource.UPS_BATTERY;
                nextDieselAtsStartDelayTicks = DispatchPricingPolicy.DieselAtsStartDelayMinutes;
                justEnteredUpsThisTick = true;
            }
            return;
        }

        if (auxBusSource != AuxBusSource.DE_ENERGIZED)
        {
            triggerBlackout("all auxiliary power feeds unavailable or isolated");
        }
    }
}
