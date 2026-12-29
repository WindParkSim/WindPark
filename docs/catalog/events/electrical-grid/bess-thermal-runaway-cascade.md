---
specType: EVENT
eventId: "bess-thermal-runaway-cascade"
displayName: "BESS Rack HVAC Failure & Thermal Runaway Cascade"
category: "ELECTRICAL_GRID"
structure: "MULTI_PHASED"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
excludedMaps: []
stressWeight: 6.0
zoneScope: "bess-01"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 75
triggers:
  - triggerKind: "EQUIPMENT_STATE"
    sourceTag: "HIGH_CRATE_THERMAL_STRESS"
    baseDailyProbability: 0.015
    mapModifierKey: "heatWaveRisk"
    conditionSummary: "BESS actively cycling at high C-rate during elevated ambient temp (>= 30 C) or fouled chiller."
  - triggerKind: "EVENT_OR_WRENCH_CHAIN"
    sourceTag: "HEAT_DOME_OR_RACK_THERMISTOR"
    baseDailyProbability: 0.16
    mapModifierKey: "heatWaveRisk"
    conditionSummary: "Chained from extreme-heat-dome, haboob-dust-storm, or ignored bess-rack-thermistor-dropout."
mapWeightOverrides:
  nevada-mojave-desert: 2.00
  california-coastal-basin: 1.70
chainsFrom:
  - "extreme-heat-dome"
  - "haboob-dust-storm"
  - "bess-rack-thermistor-dropout"
chainsTo: []
otHierarchyMapping:
  tier2HostTargets: ["bess-01"]
  tier3Controllers: ["BES-001-PLC-BMS", "BES-101-IO-CELL", "BES-001-PLC-PCS", "BES-001-RTU-SAFE"]
  tier4Sensors: ["BES-001-HVAC-TMP", "{rackId}-TEMP", "BES-001-OFFGAS-H2", "BES-001-OFFGAS-CO", "BES-001-THRM-CAM"]
  nonSensorOperationalSignals: ["Qualitative BESS OEM Technician Finding"]
engineReadiness: "SHIPPED_READY"
backlogDependencies: []
playtestProcedures:
  - procedureId: "bess-hvac-early-idle-loto"
    description: "Trigger BESS HVAC fault, verify BESS-201, command IDLE + isolate + LOTO, and prove no FIRE-402 ignition."
    setup:
      mapId: "texas-high-plains"
      seed: 14401
      minutesPerTick: 5
      initialWindMps: 9.5
    steps:
      - kind: "TRIGGER_SELF"
        immediate: true
      - kind: "RUN_UNTIL"
        alarmCode: "BESS-201"
        alarmEverSeen: true
        maxTicks: 10
      - kind: "ASSERT"
        path: "bess.hvacFaulted"
        op: "EQ"
        value: true
      - kind: "COMMAND"
        commandType: "SET_BESS_PCS_MODE"
        targetEngine: "PLANT_BESS_GRID"
        targetEntityId: "BES-001"
        payload:
          mode: "IDLE"
      - kind: "COMMAND"
        commandType: "ISOLATE_ELECTRICAL_ASSET"
        targetEngine: "PLANT_BESS_GRID"
        targetEntityId: "BES-001"
      - kind: "COMMAND"
        commandType: "ENGAGE_ELECTRICAL_LOTO"
        targetEngine: "PLANT_BESS_GRID"
        targetEntityId: "BES-001"
      - kind: "RUN_TICKS"
        ticks: 5
      - kind: "ASSERT"
        path: "bess.pcsMode"
        op: "EQ"
        value: "FAULT_ISOLATED"
      - kind: "ASSERT"
        path: "substation.bessLotoLocked"
        op: "EQ"
        value: true
      - kind: "ASSERT"
        path: "bess.fireDamageActive"
        op: "EQ"
        value: false
      - kind: "ASSERT"
        op: "ALARM_NOT_SEEN"
        alarmCode: "FIRE-402"
---

# Event: BESS Rack HVAC Failure & Thermal Runaway Cascade

## 1. Operational Summary & Gameplay Purpose
One of the LFP BESS container's liquid-chiller / HVAC cooling loops degrades during heavy charge/discharge arbitrage cycling (`BL-005`). If the operator catches the early cell temperature delta on `bess-rack-1..4` and commands the PCS to `IDLE`, opens the BESS breaker, and dispatches OEM service, the container cools safely. Pushing through thermal warnings escalates into BMS thermal lockout, H₂/CO off-gas venting, and a full **BESS Container Fire** requiring Fire Pumper dispatch (`es-fire-pumper`) and costly container replacement.

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** `ALL` (highest risk on `nevada-mojave-desert` `2.00×` and `california-coastal-basin` `1.70×` due to ambient heat and older `81.5% SoH` cells).
- **Triggers:** Heavy cycling in hot weather or chained from heat dome / dust storm / ignored rack thermistor fault.
- **Cooldown:** 75 simulated days on `bess-01`.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | Chiller Degradation & Rack Temp Divergence | 4–12 hr | `bess-hvac-temp` rises; one rack (`bess-rack-X`) diverges `+8–14°C` above sibling racks; `BESS-201` warning fires. | Continuing high-C charge/discharge pushes cell temp `> 52°C`. |
| 2 | BMS Thermal Lockout & Off-Gas Pre-Alarm | 1–4 hr | BMS forces PCS trip (`BESS-301`); `SoH %` suffers accelerated degradation; `bess-offgas-h2` & `bess-offgas-co` detect trace electrolyte vapor (`BESS-401`). | Failing to isolate BESS breaker (`LOTO`) and dispatch cooling/OEM check—or attempting forced restart—ignites Phase 3. |
| 3 | LFP Container Thermal Runaway Fire | Until Fire Suppressed | `bess-offgas-h2` & `bess-thermal-cam` (`THRM-402`) trigger `FIRE-402` EMERGENCY; BESS offline, severe container damage (`\$180k+` repair) and permanent `-12% SoH` penalty until OEM rebuild. | Requires `es-fire-pumper` (or Marine Fireboat offshore) + Electrical LOTO + `ec-bess-oem-service`. |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** `bess-rack-1..4-temp` rises (`BESS-201`), `bess-hvac-tmp` high, `bess-offgas-h2` & `bess-offgas-co` spike (`BESS-401`), backup `bess-thermal-cam` (`THRM-202`/`THRM-402`), Phase 3 `FIRE-402`.
- **Non-Sensor Signals:** None.
- **Qualitative Crew Clues:** *"BESS enclosure glycol circulation pump tripped on seized bearing; Rack 3 cell modules hot to IR gun—shut down in time before venting."*

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Immediately set BESS PCS to `IDLE` in `WP_SYS_GRID_BESS_CARD` / `BessGridControlWindow`, open BESS breaker + apply Electrical LOTO (`BES-001`), and dispatch `ec-bess-oem-service`. If Phase 3 fire erupts, dispatch `es-fire-pumper` immediately before repair!
- **Resolution Criteria:** Fire extinguished (if Phase 3) and `ec-bess-oem-service` completes HVAC/rack remediation on `BES-001`.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Quick idle + `\$16k` OEM service saves the container and preserves BESS State-of-Health (`SoH`).
- **Neglected Consequences:** Full BESS container fire, Fire Department emergency response, multi-day loss of storage/black-start capability, and massive rebuild cost.

## 7. Determinism & Verification Checklist
- Thermal differential equations run deterministically in `PlantBessGridEngine`; verified by `BL-005` headless thermal lockout & fire regression tests.
