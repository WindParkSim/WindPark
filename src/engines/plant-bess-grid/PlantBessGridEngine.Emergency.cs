using System.Globalization;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.PlantBessGrid;

public sealed partial class PlantBessGridEngine
{
    private static void AdvancePlantEmergencyStateMachine(
        EngineTickInput input,
        List<ElectricalAssetState> assets,
        List<EventEnvelope> emitted,
        bool plantEmergencyJustInitiatedThisTick,
        bool plantSysArmJustInitiatedThisTick,
        ref bool plantEmergencyActive,
        ref long? plantEmergencyInitiatedTick,
        ref int plantEmergencyHoldMinutesRemaining,
        ref bool plantSafetyInspectionPassed,
        ref PlantEmergencyPhase plantEmergencyPhase,
        ref int plantEmergencyArmingTicksRemaining,
        ref PlantPosture posture,
        ref PlantPosture? targetPosture,
        ref int postureTicksRemaining,
        ref BessPcsMode bessMode,
        ref bool nextRampInActive,
        ref int nextRampInTicks)
    {
        if (!plantEmergencyActive || plantEmergencyJustInitiatedThisTick)
        {
            return;
        }

        switch (plantEmergencyPhase)
        {
            case PlantEmergencyPhase.STEP_1_GENERAL_ALARM_EVACUATION:
                plantEmergencyPhase = PlantEmergencyPhase.STEP_4_BESS_IDLE;
                bessMode = BessPcsMode.IDLE;
                nextRampInActive = false;
                nextRampInTicks = 0;
                emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitAltPlantEmergencyBessIdle(
                    eventId: $"plant-emerg-step4-bess-t{input.Tick}",
                    tick: input.Tick,
                    targetEntityId: "BES-001",
                    controllerModuleId: PlantControllerIds.BesPlcPcs,
                    metadata: OtMetadata.ForController(PlantControllerIds.BesPlcPcs)));
                break;

            case PlantEmergencyPhase.STEP_4_BESS_IDLE:
                if (bessMode is BessPcsMode.IDLE or BessPcsMode.FAULT_ISOLATED)
                {
                    plantEmergencyPhase = PlantEmergencyPhase.STEP_5_TURBINE_SPIN_DOWN;
                    emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitAltPlantEmergencyTurbinesParked(
                        eventId: $"plant-emerg-step5-tur-t{input.Tick}",
                        tick: input.Tick,
                        targetEntityId: "FLEET",
                        metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "Plant Emergency Shutdown Controller"
                        }));
                    emitted.Add(EventEnvelope.CreateInternal(
                        eventId: $"int-plant-emerg-park-t{input.Tick}",
                        tick: input.Tick,
                        sourceEngine: EngineId.PLANT_BESS_GRID,
                        targetEntityId: "FLEET",
                        eventType: "INTERNAL_PLANT_EMERGENCY_PARK_TURBINES"));
                }
                break;

            case PlantEmergencyPhase.STEP_5_TURBINE_SPIN_DOWN:
                bool allTurbinesStopped = input.ReadOnlyWorld.TurbineFleet.Turbines.All(static t =>
                    t.LotoLocked
                    || t.CatastrophicFailure
                    || t.NacelleFireActive
                    || t.EmergencyStopLockout
                    || (t.ParkedByOperator && t.TransitionPhase == TurbineTransitionPhase.NONE && t.SafeTelemetry.RotorRpm <= 0.5));
                if (allTurbinesStopped)
                {
                    plantEmergencyPhase = PlantEmergencyPhase.STEP_6_ISOLATE_SWITCHYARD;
                    int openedBreakers = 0;
                    for (int ai = 0; ai < assets.Count; ai++)
                    {
                        if (assets[ai].BreakerClosed
                            && !string.Equals(assets[ai].AssetId, "GEN-001", StringComparison.OrdinalIgnoreCase)
                            && !string.Equals(assets[ai].AssetId, "UPS-001", StringComparison.OrdinalIgnoreCase)
                            && !string.Equals(assets[ai].AssetId, "ATS-001", StringComparison.OrdinalIgnoreCase))
                        {
                            assets[ai] = assets[ai] with { BreakerClosed = false };
                            openedBreakers++;
                        }
                    }
                    emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitAltPlantEmergencyElectricalIsolated(
                        eventId: $"plant-emerg-step6-iso-t{input.Tick}",
                        tick: input.Tick,
                        targetEntityId: "SUB-001",
                        controllerModuleId: PlantControllerIds.SubRtuAux,
                        metadata: OtMetadata.ForController(PlantControllerIds.SubRtuAux, extra: [new("openedBreakers", openedBreakers.ToString(CultureInfo.InvariantCulture))])));
                }
                break;

            case PlantEmergencyPhase.STEP_6_ISOLATE_SWITCHYARD:
                if (assets.Where(static a =>
                        !string.Equals(a.AssetId, "GEN-001", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(a.AssetId, "UPS-001", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(a.AssetId, "ATS-001", StringComparison.OrdinalIgnoreCase))
                    .All(static a => !a.BreakerClosed))
                {
                    plantEmergencyPhase = PlantEmergencyPhase.STEP_7_NORMALIZE_CONTROLS;
                    emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitAltPlantEmergencyFleetNormalized(
                        eventId: $"plant-emerg-step7-norm-t{input.Tick}",
                        tick: input.Tick,
                        targetEntityId: "FLEET",
                        metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "Plant Emergency Shutdown Controller"
                        }));
                    emitted.Add(EventEnvelope.CreateInternal(
                        eventId: $"int-plant-emerg-norm-t{input.Tick}",
                        tick: input.Tick,
                        sourceEngine: EngineId.PLANT_BESS_GRID,
                        targetEntityId: "PLANT",
                        eventType: "INTERNAL_PLANT_EMERGENCY_NORMALIZE_CONTROLS"));
                }
                break;

            case PlantEmergencyPhase.STEP_7_NORMALIZE_CONTROLS:
                plantEmergencyPhase = PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION;
                emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitAltPlantEmergencySafetyInspRequired(
                    eventId: $"plant-emerg-step8-insp-t{input.Tick}",
                    tick: input.Tick,
                    targetEntityId: "SUB-001",
                    metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Plant Emergency Shutdown Controller"
                    }));
                break;

            case PlantEmergencyPhase.STEP_9_SYS_ARMING:
                if (!plantSysArmJustInitiatedThisTick)
                {
                    plantEmergencyArmingTicksRemaining = Math.Max(0, plantEmergencyArmingTicksRemaining - 1);
                    if (plantEmergencyArmingTicksRemaining <= 0)
                    {
                        plantEmergencyActive = false;
                        plantEmergencyInitiatedTick = null;
                        plantEmergencyHoldMinutesRemaining = 0;
                        plantSafetyInspectionPassed = false;
                        plantEmergencyPhase = PlantEmergencyPhase.NONE;
                        plantEmergencyArmingTicksRemaining = 0;
                        posture = PlantPosture.NORMAL_AUTO_DISPATCH;
                        targetPosture = null;
                        postureTicksRemaining = 0;

                        emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitAltPlantEmergencySystemReset(
                            eventId: $"plant-emerg-rst-t{input.Tick}",
                            tick: input.Tick,
                            targetEntityId: "SUB-001",
                            metadata: new Dictionary<string, string>
                            {
                                ["sensorSource"] = "Plant Emergency Shutdown Controller"
                            }));

                        emitted.Add(EventEnvelope.CreateInternal(
                            eventId: $"int-plant-emerg-rst-t{input.Tick}",
                            tick: input.Tick,
                            sourceEngine: EngineId.PLANT_BESS_GRID,
                            targetEntityId: "PLANT",
                            eventType: "INTERNAL_PLANT_EMERGENCY_RESET"));

                        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                            input.Tick,
                            EngineId.PLANT_BESS_GRID,
                            "ACTION_BTN:PLANT:SYS_ARM",
                            CommandType.RESET_PLANT_EMERGENCY,
                            ActionButtonKind.SYS_ARM_RED,
                            null,
                            "PLANT:EMERGENCY",
                            ActuatorProgressState.COMPLETED,
                            "PLANT: Emergency interlocks armed."));
                    }
                }
                break;
        }
    }
}
