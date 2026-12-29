---
specType: EVENT
eventId: "yaw-brake-drag-heat-cascade"
displayName: "Yaw Brake Caliper Drag & Nacelle Heat Cascade"
category: "MECHANICAL_STRUCTURAL"
structure: "MULTI_PHASED"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
excludedMaps: []
stressWeight: 5.0
zoneScope: "turbine-unit"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 50
triggers:
  - triggerKind: "RANDOM_AMBIENT"
    sourceTag: "YAW_CALIPER_STICK"
    baseDailyProbability: 0.014
    mapModifierKey: "windShearTurbulenceRisk"
    conditionSummary: "Frequent wind-direction slewing or yaw-offset wake steering sticks a hydraulic yaw brake caliper."
  - triggerKind: "EVENT_OR_WRENCH_CHAIN"
    sourceTag: "YAW_TWIST_OR_DIRECTION_VEER"
    baseDailyProbability: 0.12
    mapModifierKey: "legacyAgingWearRisk"
    conditionSummary: "Chained from sudden-wind-direction-veer or ignored yaw-cable-twist-limit-hang wrench."
mapWeightOverrides:
  utah-redrock-canyon: 1.50
  colorado-front-range: 1.65
  california-coastal-basin: 1.75
chainsFrom:
  - "sudden-wind-direction-veer"
  - "yaw-cable-twist-limit-hang"
chainsTo:
  - "brush-wildfire-front"
otHierarchyMapping:
  tier2HostTargets: ["t-XXX"]
  tier3Controllers: ["{uid}-plc-yaw", "{uid}-io-nacelle-env", "{uid}-io-brake"]
  tier4Sensors: ["{uid}-yaw-drive-curr", "{uid}-yaw-brake-press", "{uid}-nacelle-temp", "{uid}-smoke-01"]
  nonSensorOperationalSignals: ["Qualitative Nacelle/Yaw Inspection Clue"]
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-006"
  - "BL-030"
  - "BL-040"
playtestProcedures:
  - procedureId: "yaw-brake-drag-onset-and-loto"
    description: "Trigger yaw brake drag on TUR-001, verify drag flag latches, park turbine, and engage LOTO."
    setup:
      mapId: "texas-high-plains"
      seed: 14403
      minutesPerTick: 2
      initialWindMps: 10.0
    steps:
      - kind: "TRIGGER_SELF"
        targetEntityId: "TUR-001"
        immediate: true
      - kind: "RUN_TICKS"
        ticks: 3
      - kind: "ASSERT"
        path: "turbine[0].yawBrakeDragActive"
        op: "EQ"
        value: true
      - kind: "COMMAND"
        commandType: "COMMAND_TURBINE_SPIN_DOWN_PARK"
        targetEngine: "TURBINE_SUBSYSTEMS"
        targetEntityId: "TUR-001"
      - kind: "RUN_UNTIL"
        path: "turbine[0].transitionPhase"
        op: "EQ"
        value: "NONE"
        maxTicks: 25
      - kind: "COMMAND"
        commandType: "ENGAGE_TURBINE_LOTO"
        targetEngine: "TURBINE_SUBSYSTEMS"
        targetEntityId: "TUR-001"
      - kind: "RUN_TICKS"
        ticks: 3
      - kind: "ASSERT"
        path: "turbine[0].lotoLocked"
        op: "EQ"
        value: true
---

# Event: Yaw Brake Caliper Drag & Nacelle Heat Cascade

## 1. Operational Summary & Gameplay Purpose
Migrated from `BL-006` rule `yaw-brake-drag-heat-cascade`: a partially stuck hydraulic yaw brake caliper drags silently against the yaw ring whenever the nacelle slews to track wind shifts. Early symptoms appear as subtle yaw drive current spikes and gently rising nacelle ambient temperature—escalating to overheating trips and a **full nacelle fire** (which can ignite `brush-wildfire-front` on dry onshore maps!) if the operator repeatedly resets without diagnosing the dragging yaw brake.

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** `ALL` (higher weight in turbulent/shifting terrain `colorado-front-range` `1.65×`, `utah-redrock-canyon` `1.50×`, and aging fleet `california-coastal-basin` `1.75×`).
- **Triggers:** Ambient slewing caliper stick or chained from `sudden-wind-direction-veer` / `yaw-cable-twist-limit-hang`.
- **Cooldown:** 50 simulated days per turbine.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | Silent Caliper Drag | 1–3 days | Hidden yaw caliper drag flag active; each yaw slew draws `+35%` yaw motor current and adds `+4–8°C` nacelle heat; subtle yaw error lag. | Accumulating friction heat crosses warning threshold. |
| 2 | Yaw Drive Over-Current & Nacelle Heat Warning | 12–36 hr | `YAW-202` (Elevated Yaw Drive Current / Friction) and `THERM-201` (Elevated Nacelle Ambient Temp) fire during wind shifts; remote PLC reboot clears alarm temporarily without freeing the caliper. | Ignored through further slewing cycles ignites Phase 3. |
| 3 | Friction Ignition — Nacelle Fire | Until Suppressed | Glowing brake pads ignite hydraulic mist (`FIRE-401` EMERGENCY Nacelle Fire); requires `es-fire-aerial` (or Marine Fireboat offshore) + `ec-major-drivetrain-overhaul`; on dry onshore maps, rolls `65%` chance to chain into `brush-wildfire-front`! | Catastrophic turbine loss if unsuppressed. |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** `{uid}-yaw-drive-curr` spikes on wind shifts; `{uid}-yaw-brake-press` shows residual pressure during slew; `{uid}-nacelle-temp` creeps upward; Phase 3 trips `{uid}-smoke-01` (`FIRE-401`).
- **Non-Sensor Signals:** None.
- **Qualitative Crew Clues:** *"Acrid friction-pad odor noted below yaw deck; Caliper #3 piston corroded half-closed, scoring the yaw ring during slewing."*

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Spot the yaw current / nacelle temp correlation (or dispatch `pw-nacelle-inspection`), Park + LOTO the turbine, and dispatch `pw-yaw-nacelle-service` (`YAW_TOWER_NACELLE`).
- **Resolution Criteria:** `pw-yaw-nacelle-service` completes on the affected turbine, clearing the stuck caliper and restoring normal yaw current.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Affordable `\$9.2k` yaw service prevents nacelle fire and wildfire risk.
- **Neglected Consequences:** Full nacelle fire (`\$85k+` heavy-crane overhaul + aerial fire response) and high probability of igniting `brush-wildfire-front` on onshore fuel maps (especially California Red Flag!).

## 7. Determinism & Verification Checklist
- Verified by `BL-006` headless regression test covering Phase 1 subtle onset → inspection clue → `pw-yaw-nacelle-service` resolution vs. neglect → nacelle fire → wildfire chain.
