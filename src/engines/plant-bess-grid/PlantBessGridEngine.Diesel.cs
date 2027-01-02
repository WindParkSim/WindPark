using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.PlantBessGrid;

public sealed partial class PlantBessGridEngine
{
    /// <summary>
    /// Computes the continuous neglect-scaled fail-to-start probability for GEN-001 on crank.
    /// Returns 0.0 when maintained (tested within 90d, &lt; 360 service hrs, battery &gt;= 23.0 V, lifespan &gt;= 50%).
    /// </summary>
    public static double ComputeDieselFailToStartProbability(
        int daysSinceTest,
        double serviceHours,
        double starterBatteryV,
        double lifespanPct)
    {
        if (daysSinceTest < DispatchPricingPolicy.DieselTestIntervalDays
            && serviceHours < (DispatchPricingPolicy.DieselServiceIntervalHours * 0.5)
            && starterBatteryV >= 23.0
            && lifespanPct >= 50.0)
        {
            return 0.0;
        }

        double testRisk = daysSinceTest >= DispatchPricingPolicy.DieselTestIntervalDays
            ? 0.30 + (Math.Clamp((daysSinceTest - DispatchPricingPolicy.DieselTestIntervalDays) / 150.0, 0.0, 1.0) * 0.25)
            : 0.0;
        double serviceRisk = serviceHours >= (DispatchPricingPolicy.DieselServiceIntervalHours * 0.5)
            ? Math.Clamp((serviceHours - (DispatchPricingPolicy.DieselServiceIntervalHours * 0.5)) / (DispatchPricingPolicy.DieselServiceIntervalHours * 0.5), 0.0, 1.0) * 0.22
            : 0.0;
        double batteryRisk = starterBatteryV < 23.0
            ? Math.Clamp((23.0 - starterBatteryV) / 2.0, 0.0, 1.0) * 0.26
            : 0.0;
        double lifespanRisk = lifespanPct < 50.0
            ? Math.Clamp((50.0 - lifespanPct) / 50.0, 0.0, 1.0) * 0.10
            : 0.0;

        return Math.Clamp(testRisk + serviceRisk + batteryRisk + lifespanRisk, 0.0, 0.88);
    }

    private static bool TryStartDieselGeneratorCore(
        string contextLabel,
        long tick,
        List<ElectricalAssetState> assets,
        List<EventEnvelope> emitted,
        double nextDieselFuelPct,
        double nextDieselLifespanPct,
        double nextDieselServiceHours,
        int dieselCurrentDay,
        int nextDieselLastTestDay,
        Func<double> nextRoll01,
        ref bool nextDieselLocked,
        ref double nextDieselStarterBattV,
        bool requireBreakerClosed = true)
    {
        var genAsset = assets.FirstOrDefault(static a => string.Equals(a.AssetId, "GEN-001", StringComparison.OrdinalIgnoreCase));
        if (genAsset is not null && ((requireBreakerClosed && !genAsset.BreakerClosed) || genAsset.LotoLocked || genAsset.Faulted || genAsset.FireActive || genAsset.EmergencyLockout))
        {
            string reasonKey = genAsset.LotoLocked
                ? "plant_dsl_iso.loto"
                : (!genAsset.BreakerClosed
                    ? "plant_dsl_iso.breaker_open"
                    : "plant_dsl_iso.fault_fire");
            emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitAltPlantDieselStartBlockedIsolated(
                eventId: $"aux-dsl-iso-t{tick}",
                tick: tick,
                targetEntityId: "GEN-001",
                contextLabel: contextLabel,
                reasonKey: reasonKey,
                sensorId: PlantSensorIds.GenDslRun,
                controllerModuleId: PlantControllerIds.GenRtuAux,
                metadata: OtMetadata.ForSensor(PlantSensorIds.GenDslRun, PlantControllerIds.GenRtuAux)));
            return false;
        }

        if (nextDieselFuelPct <= 0.5)
        {
            emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitAltPlantDieselStartFuelEmpty(
                eventId: $"aux-dsl-empty-t{tick}",
                tick: tick,
                targetEntityId: "SUB-001",
                sensorId: PlantSensorIds.GenAuxDsl,
                controllerModuleId: PlantControllerIds.GenRtuAux,
                metadata: OtMetadata.ForSensor(PlantSensorIds.GenAuxDsl, PlantControllerIds.GenRtuAux)));
            return false;
        }

        if (nextDieselLocked)
        {
            emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitAltPlantDieselStartLocked(
                eventId: $"aux-dsl-lock-t{tick}",
                tick: tick,
                targetEntityId: "SUB-001",
                sensorId: PlantSensorIds.GenDslRun,
                controllerModuleId: PlantControllerIds.GenRtuAux,
                metadata: OtMetadata.ForSensor(PlantSensorIds.GenDslRun, PlantControllerIds.GenRtuAux)));
            return false;
        }

        if (nextDieselLifespanPct <= 0.0)
        {
            nextDieselLocked = true;
            emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitAltPlantDieselStartLifespanExhausted(
                eventId: $"aux-dsl-life-lock-t{tick}",
                tick: tick,
                targetEntityId: "SUB-001",
                sensorId: PlantSensorIds.GenDslHrs,
                controllerModuleId: PlantControllerIds.GenRtuAux,
                metadata: OtMetadata.ForSensor(PlantSensorIds.GenDslHrs, PlantControllerIds.GenRtuAux)));
            return false;
        }

        if (nextDieselServiceHours >= DispatchPricingPolicy.DieselServiceIntervalHours)
        {
            nextDieselLocked = true;
            emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitAltPlantDieselStartServiceLimit(
                eventId: $"aux-dsl-svc-lock-t{tick}",
                tick: tick,
                targetEntityId: "SUB-001",
                sensorId: PlantSensorIds.GenDslHrs,
                controllerModuleId: PlantControllerIds.GenRtuAux,
                metadata: OtMetadata.ForSensor(PlantSensorIds.GenDslHrs, PlantControllerIds.GenRtuAux)));
            return false;
        }

        if (nextDieselStarterBattV < DispatchPricingPolicy.DieselStarterBatteryMinCrankV)
        {
            nextDieselStarterBattV = Math.Max(15.0, Math.Round(nextDieselStarterBattV - 0.8, 2));
            nextDieselLocked = true;
            emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitAltPlantDieselStartLowBattery(
                eventId: $"aux-dsl-lowbatt-t{tick}",
                tick: tick,
                targetEntityId: "GEN-001",
                battV: nextDieselStarterBattV,
                contextLabel: contextLabel,
                minCrankV: DispatchPricingPolicy.DieselStarterBatteryMinCrankV,
                sensorId: PlantSensorIds.GenBattV,
                controllerModuleId: PlantControllerIds.GenRtuAux,
                readingValue: nextDieselStarterBattV,
                metadata: OtMetadata.ForSensor(
                    PlantSensorIds.GenBattV,
                    PlantControllerIds.GenRtuAux,
                    readingDisplay: $"{nextDieselStarterBattV:F1} V DC (min {DispatchPricingPolicy.DieselStarterBatteryMinCrankV:F1} V)")));
            return false;
        }

        int daysSinceTest = Math.Max(0, dieselCurrentDay - nextDieselLastTestDay);
        double neglectFailProb = ComputeDieselFailToStartProbability(
            daysSinceTest,
            nextDieselServiceHours,
            nextDieselStarterBattV,
            nextDieselLifespanPct);
        if (neglectFailProb > 0.0 && nextRoll01() < neglectFailProb)
        {
            nextDieselStarterBattV = Math.Max(16.0, Math.Round(nextDieselStarterBattV - DispatchPricingPolicy.DieselStarterBatteryCrankDropV, 2));
            nextDieselLocked = true;
            emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitAltPlantDieselStartNeglectFail(
                eventId: $"aux-dsl-untested-fail-t{tick}",
                tick: tick,
                targetEntityId: "SUB-001",
                contextLabel: contextLabel,
                daysSinceTest: daysSinceTest,
                serviceHours: nextDieselServiceHours,
                battV: nextDieselStarterBattV,
                sensorId: PlantSensorIds.GenDslRun,
                controllerModuleId: PlantControllerIds.GenRtuAux,
                metadata: OtMetadata.ForSensor(PlantSensorIds.GenDslRun, PlantControllerIds.GenRtuAux, readingDisplay: "FAILED TO START")));
            return false;
        }

        // Cranking starter motor draws a real voltage drop that the engine alternator replenishes while running.
        nextDieselStarterBattV = Math.Max(16.0, Math.Round(nextDieselStarterBattV - DispatchPricingPolicy.DieselStarterBatteryCrankDropV, 2));
        return true;
    }

    private static void ProcessDieselWorkOrderCompletions(
        EngineTickInput input,
        List<ElectricalAssetState> assets,
        List<EventEnvelope> emitted,
        double dieselTankCapGal,
        int dieselCurrentDay,
        int dieselCurrentMin,
        bool nextIsUpsBuilt,
        bool nextIsAtsBuilt,
        AtsTransferMode nextAtsMode,
        AuxUnitOperatingMode nextDieselMode,
        Func<string, bool> tryStartDieselGenerator,
        ref AuxBusSource auxBusSource,
        ref double nextUpsChargePct,
        ref double nextDieselOutputV,
        ref double nextDieselFuelPct,
        ref double nextDieselTotalHours,
        ref double nextDieselServiceHours,
        ref double nextDieselHealthPct,
        ref double nextDieselLifespanPct,
        ref double nextDieselStarterBattV,
        ref int nextDieselLastTestDay,
        ref int nextDieselLastTestMin,
        ref bool nextDieselLocked,
        ref int nextDieselTestTicks,
        ref bool nextDieselAtsAutoStarted,
        ref int nextDieselAtsRetransferTicks)
    {
        foreach (var ev in input.IncomingEvents.Where(static e => e.EventType == "WORK_ORDER_COMPLETED" && e.Metadata is not null))
        {
            if (!ev.Metadata!.TryGetValue("templateId", out var dslTpl) || string.IsNullOrWhiteSpace(dslTpl))
            {
                continue;
            }

            if (string.Equals(dslTpl, "pw-diesel-gen-inspect", StringComparison.OrdinalIgnoreCase))
            {
                double gallonsRem = Math.Round((nextDieselFuelPct / 100.0) * dieselTankCapGal, 0);
                double daysFuelRem = Math.Round((nextDieselFuelPct / DispatchPricingPolicy.DieselFuelBurnPctPerHour) / 24.0, 1);
                double serviceRemHrs = Math.Max(0.0, Math.Round(DispatchPricingPolicy.DieselServiceIntervalHours - nextDieselServiceHours, 1));
                string testTimeStr = nextDieselLastTestDay <= 0
                    ? $"{Math.Max(1, dieselCurrentDay - nextDieselLastTestDay)}d ago (Pre-Takeover)"
                    : $"Day {nextDieselLastTestDay} {nextDieselLastTestMin / 60:D2}:{nextDieselLastTestMin % 60:D2}";
                string statusKey = nextDieselLocked
                    ? (nextDieselLifespanPct <= 0.0 ? "plant_dsl_status.locked_overhaul" : "plant_dsl_status.locked_service")
                    : "plant_dsl_status.ready";
                emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitMsgPlantDieselInspectionReport(
                    eventId: $"dsl-insp-t{input.Tick}",
                    tick: input.Tick,
                    targetEntityId: "SUB-001",
                    healthPct: nextDieselHealthPct,
                    lifespanPct: nextDieselLifespanPct,
                    battV: nextDieselStarterBattV,
                    serviceHours: nextDieselServiceHours,
                    serviceIntervalHrs: DispatchPricingPolicy.DieselServiceIntervalHours,
                    serviceRemHrs: serviceRemHrs,
                    totalHours: nextDieselTotalHours,
                    fuelPct: nextDieselFuelPct,
                    gallonsRem: gallonsRem,
                    daysFuelRem: daysFuelRem,
                    testTimeStr: testTimeStr,
                    statusKey: statusKey,
                    metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Field Crew Inspection Report (GEN-001 Backup Diesel)"
                    }));
            }
            else if (string.Equals(dslTpl, "pw-diesel-gen-service", StringComparison.OrdinalIgnoreCase)
                || string.Equals(dslTpl, "ec-diesel-gen-service", StringComparison.OrdinalIgnoreCase))
            {
                bool isExternalOem = string.Equals(dslTpl, "ec-diesel-gen-service", StringComparison.OrdinalIgnoreCase);
                bool majorOverhaulPerformed = nextDieselLifespanPct <= 10.0;
                nextDieselServiceHours = 0.0;
                nextDieselHealthPct = 100.0;
                nextDieselStarterBattV = DispatchPricingPolicy.DieselStarterBatteryNominalV;
                if (majorOverhaulPerformed)
                {
                    nextDieselLifespanPct = 100.0;
                }
                nextDieselLocked = false;
                var svcMeta = new Dictionary<string, string>
                {
                    ["sensorSource"] = isExternalOem
                        ? "OEM Diesel Contractor Service Sign-Off (GEN-001 Backup Diesel)"
                        : "Field Crew Service Sign-Off (GEN-001 Backup Diesel)"
                };
                emitted.Add(majorOverhaulPerformed
                    ? ScadaEventEmitter.PlantBessGrid.EmitMsgPlantDieselOverhaulCompleted(
                        eventId: $"dsl-svc-done-t{input.Tick}",
                        tick: input.Tick,
                        targetEntityId: "SUB-001",
                        unitId: "SUB-001",
                        battV: nextDieselStarterBattV,
                        eventTypeOverride: "DIESEL_GEN_SERVICED",
                        senderIdOverride: isExternalOem ? "OEM DIESEL CONTRACTOR" : null,
                        metadata: svcMeta)
                    : ScadaEventEmitter.PlantBessGrid.EmitMsgPlantDieselServiced(
                        eventId: $"dsl-svc-done-t{input.Tick}",
                        tick: input.Tick,
                        targetEntityId: "SUB-001",
                        battV: nextDieselStarterBattV,
                        lifespanPct: nextDieselLifespanPct,
                        senderIdOverride: isExternalOem ? "OEM DIESEL CONTRACTOR" : null,
                        metadata: svcMeta));

                if (isExternalOem)
                {
                    int genIdxOem = assets.FindIndex(static a => string.Equals(a.AssetId, "GEN-001", StringComparison.OrdinalIgnoreCase));
                    if (genIdxOem >= 0)
                    {
                        assets[genIdxOem] = assets[genIdxOem] with { Faulted = false, EmergencyLockout = false };
                    }
                }

                var genAssetForSvc = assets.FirstOrDefault(static a => string.Equals(a.AssetId, "GEN-001", StringComparison.OrdinalIgnoreCase));
                bool genTieReady = genAssetForSvc is null || (genAssetForSvc.BreakerClosed && !genAssetForSvc.LotoLocked && !genAssetForSvc.Faulted && !genAssetForSvc.FireActive && !genAssetForSvc.EmergencyLockout);
                if (auxBusSource == AuxBusSource.DE_ENERGIZED
                    && nextDieselFuelPct > 0.5
                    && genTieReady
                    && IsAtsOnline(nextIsAtsBuilt, assets, nextAtsMode)
                    && nextDieselMode != AuxUnitOperatingMode.IDLE_OFF)
                {
                    auxBusSource = AuxBusSource.BACKUP_DIESEL_GENERATOR;
                    nextDieselOutputV = 480.0;
                    nextDieselAtsAutoStarted = true;
                    nextDieselAtsRetransferTicks = 0;
                    if (nextIsUpsBuilt && IsAssetAvailable(assets, "UPS-001"))
                    {
                        nextUpsChargePct = Math.Max(nextUpsChargePct, 50.0);
                    }
                    emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitNtcPlantStationAuxRestored(
                        eventId: $"aux-restored-svc-t{input.Tick}",
                        tick: input.Tick,
                        targetEntityId: "SUB-001",
                        unitId: "SUB-001",
                        restoreReasonKey: "plant_aux_restore.diesel_post_service",
                        metadata: OtMetadata.ForController(PlantControllerIds.GenRtuAux)));
                }
            }
            else if (string.Equals(dslTpl, "pw-diesel-gen-overhaul", StringComparison.OrdinalIgnoreCase))
            {
                nextDieselServiceHours = 0.0;
                nextDieselHealthPct = 100.0;
                nextDieselLifespanPct = 100.0;
                nextDieselStarterBattV = DispatchPricingPolicy.DieselStarterBatteryNominalV;
                nextDieselLocked = false;
                int genIdx = assets.FindIndex(static a => string.Equals(a.AssetId, "GEN-001", StringComparison.OrdinalIgnoreCase));
                if (genIdx >= 0)
                {
                    assets[genIdx] = assets[genIdx] with { Faulted = false, FireActive = false, EmergencyLockout = false };
                }
                emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitMsgPlantDieselOverhaulCompleted(
                    eventId: $"dsl-ovhl-done-t{input.Tick}",
                    tick: input.Tick,
                    targetEntityId: "GEN-001",
                    unitId: "GEN-001",
                    battV: nextDieselStarterBattV,
                    metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = PlantControllerIds.GenRtuAux,
                        ["sensorSource"] = "Field Crew Overhaul Sign-Off (GEN-001 Backup Diesel)"
                    }));
            }
            else if (string.Equals(dslTpl, "pw-diesel-gen-test", StringComparison.OrdinalIgnoreCase))
            {
                if (tryStartDieselGenerator("load test"))
                {
                    double burnedPct = Math.Min(nextDieselFuelPct, DispatchPricingPolicy.DieselTestFuelBurnPct);
                    double burnedGal = Math.Round((burnedPct / 100.0) * dieselTankCapGal, 0);
                    nextDieselFuelPct = Math.Max(0.0, Math.Round(nextDieselFuelPct - burnedPct, 4));
                    nextDieselTotalHours = Math.Round(nextDieselTotalHours + DispatchPricingPolicy.DieselTestRuntimeHours, 4);
                    nextDieselServiceHours = Math.Round(nextDieselServiceHours + DispatchPricingPolicy.DieselTestRuntimeHours, 4);
                    nextDieselHealthPct = Math.Max(0.0, Math.Round(100.0 * (1.0 - (nextDieselServiceHours / DispatchPricingPolicy.DieselServiceIntervalHours)), 2));
                    nextDieselLifespanPct = Math.Max(0.0, Math.Round(nextDieselLifespanPct - ((DispatchPricingPolicy.DieselTestRuntimeHours / DispatchPricingPolicy.DieselLifespanHours) * 100.0), 4));
                    nextDieselStarterBattV = Math.Min(
                        DispatchPricingPolicy.DieselStarterBatteryFullChargeV,
                        Math.Round(nextDieselStarterBattV + DispatchPricingPolicy.DieselStarterBatteryAlternatorChargeVPerHour, 2));
                    nextDieselLastTestDay = dieselCurrentDay;
                    nextDieselLastTestMin = dieselCurrentMin;
                    nextDieselTestTicks = 15;
                    emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitMsgPlantDieselTestCompleted(
                        eventId: $"dsl-test-ok-t{input.Tick}",
                        tick: input.Tick,
                        targetEntityId: "SUB-001",
                        burnedGal: burnedGal,
                        fuelPct: nextDieselFuelPct,
                        totalHours: nextDieselTotalHours,
                        battV: nextDieselStarterBattV,
                        testDay: dieselCurrentDay,
                        clockText: $"{dieselCurrentMin / 60:D2}:{dieselCurrentMin % 60:D2}",
                        metadata: OtMetadata.ForSensor(PlantSensorIds.GenDslRun, PlantControllerIds.GenRtuAux)));
                }
            }
            else if (string.Equals(dslTpl, "ec-diesel-fuel-delivery", StringComparison.OrdinalIgnoreCase))
            {
                double gallonsAdded = Math.Round((Math.Max(0.0, 100.0 - nextDieselFuelPct) / 100.0) * dieselTankCapGal, 0);
                nextDieselFuelPct = 100.0;
                emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitMsgPlantDieselRefueled(
                    eventId: $"dsl-refuel-done-t{input.Tick}",
                    tick: input.Tick,
                    targetEntityId: "SUB-001",
                    gallonsAdded: gallonsAdded,
                    tankCapGal: dieselTankCapGal,
                    metadata: OtMetadata.ForSensor(PlantSensorIds.GenAuxDsl, PlantControllerIds.GenRtuAux)));

                if (auxBusSource == AuxBusSource.DE_ENERGIZED
                    && IsAtsOnline(nextIsAtsBuilt, assets, nextAtsMode)
                    && nextDieselMode != AuxUnitOperatingMode.IDLE_OFF
                    && tryStartDieselGenerator("post-refuel ATS start"))
                {
                    auxBusSource = AuxBusSource.BACKUP_DIESEL_GENERATOR;
                    nextDieselOutputV = 480.0;
                    nextDieselAtsAutoStarted = true;
                    nextDieselAtsRetransferTicks = 0;
                    if (nextIsUpsBuilt && IsAssetAvailable(assets, "UPS-001"))
                    {
                        nextUpsChargePct = Math.Max(nextUpsChargePct, 50.0);
                    }
                    emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitNtcPlantStationAuxRestored(
                        eventId: $"aux-restored-fuel-t{input.Tick}",
                        tick: input.Tick,
                        targetEntityId: "SUB-001",
                        unitId: "SUB-001",
                        restoreReasonKey: "plant_aux_restore.diesel_post_refuel",
                        metadata: OtMetadata.ForController(PlantControllerIds.GenRtuAux)));
                }
            }
        }
    }

    private static void CompleteDieselSpoolUp(
        long tick,
        List<ElectricalAssetState> assets,
        List<EventEnvelope> emitted,
        bool nextIsDieselBuilt,
        bool nextIsAtsBuilt,
        int nextSubstationTier,
        bool nextUtilityBlackout,
        bool substationOpen,
        bool bessFeedLiveNow,
        AuxUnitOperatingMode nextDieselMode,
        ref AtsTransferMode nextAtsMode,
        bool nextDieselAtsAutoStarted,
        ref AuxBusSource auxBusSource,
        ref BessPcsMode bessMode,
        ref double nextDieselOutputV,
        ref int nextDieselAtsStartDelayTicks)
    {
        nextDieselOutputV = 480.0;
        nextDieselAtsStartDelayTicks = 0;
        bool genBreakerClosedHealthy = nextIsDieselBuilt && IsAssetAvailable(assets, "GEN-001");
        bool atsOnlineForDiesel = IsAtsOnline(nextIsAtsBuilt, assets, nextAtsMode);
        bool gridFeedLiveNow = nextSubstationTier >= 1 && !nextUtilityBlackout && !substationOpen;
        bool shouldTransferAuxToDiesel = genBreakerClosedHealthy
            && atsOnlineForDiesel
            && (nextDieselMode != AuxUnitOperatingMode.START_RUN
                || nextDieselAtsAutoStarted
                || nextAtsMode == AtsTransferMode.MANUAL_DIESEL
                || (nextAtsMode == AtsTransferMode.AUTO && !gridFeedLiveNow && !bessFeedLiveNow));

        if (shouldTransferAuxToDiesel)
        {
            bool wasBlackout = auxBusSource == AuxBusSource.DE_ENERGIZED;
            if (bessMode == BessPcsMode.ISLANDED_BLACK_START)
            {
                bessMode = BessPcsMode.IDLE;
            }
            auxBusSource = AuxBusSource.BACKUP_DIESEL_GENERATOR;
            if (nextDieselMode != AuxUnitOperatingMode.START_RUN && !nextDieselAtsAutoStarted)
            {
                nextAtsMode = AtsTransferMode.MANUAL_DIESEL;
            }
            var dslSyncMeta = OtMetadata.ForSensor(PlantSensorIds.GenDslRun, PlantControllerIds.GenRtuAux);
            emitted.Add(wasBlackout
                ? ScadaEventEmitter.PlantBessGrid.EmitNtcPlantStationAuxRestored(
                    eventId: $"aux-dsl-online-t{tick}",
                    tick: tick,
                    targetEntityId: "SUB-001",
                    unitId: "SUB-001",
                    restoreReasonKey: "plant_aux_restore.diesel_sync",
                    metadata: dslSyncMeta)
                : ScadaEventEmitter.PlantBessGrid.EmitNtcPlantDieselSyncTransferred(
                    eventId: $"aux-dsl-online-t{tick}",
                    tick: tick,
                    targetEntityId: "SUB-001",
                    metadata: dslSyncMeta));
            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                tick: tick,
                sourceEngine: EngineId.PLANT_BESS_GRID,
                actionBtnTag: "ACTION_BTN:AUX:SOURCE:BACKUP_DIESEL_GENERATOR",
                commandType: CommandType.SET_AUX_BLACK_START_SOURCE,
                kind: ActionButtonKind.STATEFUL,
                targetEntityId: "SUB-001",
                mutexGroupKey: "PLANT:AUX_SOURCE",
                progressState: ActuatorProgressState.COMPLETED,
                statusMessage: "SUB-001: Backup diesel generator synchronized and online."));
            return;
        }

        emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitNtcPlantDieselOnlineStandby(
            eventId: $"aux-dsl-stby-t{tick}",
            tick: tick,
            targetEntityId: "GEN-001",
            metadata: OtMetadata.ForSensor(PlantSensorIds.GenDslRun, PlantControllerIds.GenRtuAux)));
    }

    private static void AdvanceDieselUnloadedManualRun(
        long tick,
        double tickHours,
        double dieselBurnScale,
        List<EventEnvelope> emitted,
        ref AuxUnitOperatingMode nextDieselMode,
        ref double nextDieselOutputV,
        ref double nextDieselFuelPct,
        ref double nextDieselTotalHours,
        ref double nextDieselServiceHours,
        ref double nextDieselHealthPct,
        ref double nextDieselLifespanPct,
        ref bool nextDieselLocked)
    {
        nextDieselFuelPct = Math.Max(0.0, Math.Round(nextDieselFuelPct - (0.25 * DispatchPricingPolicy.DieselFuelBurnPctPerHour * tickHours * dieselBurnScale), 4));
        nextDieselTotalHours = Math.Round(nextDieselTotalHours + tickHours, 4);
        nextDieselServiceHours = Math.Round(nextDieselServiceHours + tickHours, 4);
        nextDieselHealthPct = Math.Max(0.0, Math.Round(100.0 * (1.0 - (nextDieselServiceHours / DispatchPricingPolicy.DieselServiceIntervalHours)), 2));
        nextDieselLifespanPct = Math.Max(0.0, Math.Round(nextDieselLifespanPct - ((tickHours / DispatchPricingPolicy.DieselLifespanHours) * 100.0), 4));
        if (nextDieselFuelPct <= 0.0)
        {
            nextDieselMode = AuxUnitOperatingMode.IDLE_OFF;
            nextDieselOutputV = 0.0;
            emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitAltPlantDieselFuelDepleted(
                eventId: $"dsl-fuel-empty-t{tick}",
                tick: tick,
                targetEntityId: "GEN-001",
                unitId: "GEN-001",
                sensorId: PlantSensorIds.GenAuxDsl,
                controllerModuleId: PlantControllerIds.GenRtuAux,
                metadata: OtMetadata.ForSensor(PlantSensorIds.GenAuxDsl, PlantControllerIds.GenRtuAux)));
        }
        else if (nextDieselLifespanPct <= 0.0)
        {
            nextDieselLocked = true;
            nextDieselMode = AuxUnitOperatingMode.IDLE_OFF;
            nextDieselOutputV = 0.0;
            emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitAltPlantDieselShutdownLifespan(
                eventId: $"dsl-life-trip-unloaded-t{tick}",
                tick: tick,
                targetEntityId: "GEN-001",
                unitId: "GEN-001",
                sensorId: PlantSensorIds.GenDslHrs,
                controllerModuleId: PlantControllerIds.GenRtuAux,
                metadata: OtMetadata.ForSensor(PlantSensorIds.GenDslHrs, PlantControllerIds.GenRtuAux)));
        }
        else if (nextDieselServiceHours >= DispatchPricingPolicy.DieselServiceIntervalHours)
        {
            nextDieselLocked = true;
            nextDieselMode = AuxUnitOperatingMode.IDLE_OFF;
            nextDieselOutputV = 0.0;
            emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitAltPlantDieselShutdownServiceLimit(
                eventId: $"dsl-svc-trip-unloaded-t{tick}",
                tick: tick,
                targetEntityId: "GEN-001",
                unitId: "GEN-001",
                sensorId: PlantSensorIds.GenDslHrs,
                controllerModuleId: PlantControllerIds.GenRtuAux,
                metadata: OtMetadata.ForSensor(PlantSensorIds.GenDslHrs, PlantControllerIds.GenRtuAux)));
        }
    }
}
