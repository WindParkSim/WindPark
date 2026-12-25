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
                emitted.Add(new EventEnvelope(
                    EventId: $"plant-emerg-step4-bess-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "BES-001",
                    EventType: "PLANT_EMERGENCY_BESS_IDLE",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "EMERG-102",
                    Summary: "BESS set to idle due to GENERAL ALARM.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "BESS Power Conversion System (BES-001-PLC-PCS)",
                        ["controllerModuleId"] = "BES-001-PLC-PCS"
                    }));
                break;

            case PlantEmergencyPhase.STEP_4_BESS_IDLE:
                if (bessMode is BessPcsMode.IDLE or BessPcsMode.FAULT_ISOLATED)
                {
                    plantEmergencyPhase = PlantEmergencyPhase.STEP_5_TURBINE_SPIN_DOWN;
                    emitted.Add(new EventEnvelope(
                        EventId: $"plant-emerg-step5-tur-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "FLEET",
                        EventType: "PLANT_EMERGENCY_TURBINES_PARKED",
                        Severity: AlarmSeverity.WARNING,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "EMERG-101",
                        Summary: "All turbines set to Spin-Down / Park due to GENERAL ALARM.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "Plant Emergency Shutdown Controller"
                        }));
                    emitted.Add(new EventEnvelope(
                        EventId: $"int-plant-emerg-park-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "FLEET",
                        EventType: "INTERNAL_PLANT_EMERGENCY_PARK_TURBINES",
                        Severity: AlarmSeverity.WARNING,
                        Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                        AlarmCode: null,
                        Summary: "Internal bus broadcast: Step 5 Spin-Down / Park all turbines."));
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
                    emitted.Add(new EventEnvelope(
                        EventId: $"plant-emerg-step6-iso-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "SUB-001",
                        EventType: "PLANT_EMERGENCY_ELECTRICAL_ISOLATED",
                        Severity: AlarmSeverity.WARNING,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "EMERG-103",
                        Summary: "Isolate all electrical stations due to GENERAL ALARM.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "Substation Switchgear & Aux RTU (SUB-001-RTU-AUX)",
                            ["controllerModuleId"] = "SUB-001-RTU-AUX",
                            ["openedBreakers"] = openedBreakers.ToString(CultureInfo.InvariantCulture)
                        }));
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
                    emitted.Add(new EventEnvelope(
                        EventId: $"plant-emerg-step7-norm-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "FLEET",
                        EventType: "PLANT_EMERGENCY_FLEET_NORMALIZED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "EMERG-104",
                        Summary: "Normalizing all turbine controls.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "Plant Emergency Shutdown Controller"
                        }));
                    emitted.Add(new EventEnvelope(
                        EventId: $"int-plant-emerg-norm-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "PLANT",
                        EventType: "INTERNAL_PLANT_EMERGENCY_NORMALIZE_CONTROLS",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                        AlarmCode: null,
                        Summary: "Internal bus broadcast: Step 7 normalize fleet and compliance controls."));
                }
                break;

            case PlantEmergencyPhase.STEP_7_NORMALIZE_CONTROLS:
                plantEmergencyPhase = PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION;
                emitted.Add(new EventEnvelope(
                    EventId: $"plant-emerg-step8-insp-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: "PLANT_EMERGENCY_SAFETY_INSPECTION_REQUIRED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "EMERG-105",
                    Summary: "Plant-wide safety inspection required.",
                    Metadata: new Dictionary<string, string>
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

                        emitted.Add(new EventEnvelope(
                            EventId: $"plant-emerg-rst-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.PLANT_BESS_GRID,
                            TargetEntityId: "SUB-001",
                            EventType: "PLANT_EMERGENCY_SYSTEM_RESET",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "EMERG-100",
                            Summary: "PLANT: Plant Emergency System armed and verified across substations, BESS, and fleet interlocks. Global emergency posture cleared; electrical breakers and turbines remain isolated/parked.",
                            Metadata: new Dictionary<string, string>
                            {
                                ["sensorSource"] = "Plant Emergency Shutdown Controller"
                            }));

                        emitted.Add(new EventEnvelope(
                            EventId: $"int-plant-emerg-rst-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.PLANT_BESS_GRID,
                            TargetEntityId: "PLANT",
                            EventType: "INTERNAL_PLANT_EMERGENCY_RESET",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                            AlarmCode: null,
                            Summary: "Internal bus broadcast: Plant Emergency System armed and cleared."));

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
