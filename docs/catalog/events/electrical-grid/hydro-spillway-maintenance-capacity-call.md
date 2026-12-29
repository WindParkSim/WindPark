---
specType: EVENT
eventId: "hydro-spillway-maintenance-capacity-call"
displayName: "Hydroelectric Dam & Spillway Maintenance Capacity Call"
category: "ELECTRICAL_GRID"
structure: "ONE_SHOT"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
excludedMaps: []
stressWeight: 1.8
zoneScope: "site-wide"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 24
triggers:
  - triggerKind: "RANDOM_AMBIENT"
    sourceTag: "BASELOAD_HYDRO_OUTAGE"
    baseDailyProbability: 0.030
    mapModifierKey: "NONE"
    conditionSummary: "Scheduled hydro turbine overhaul, drought head drop, or spillway maintenance reduces regional hydroelectric dispatch."
mapWeightOverrides:
  california-coastal-basin: 1.70
  colorado-front-range: 1.45
  utah-redrock-canyon: 1.40
  nevada-mojave-desert: 1.25
  virginia-atlantic-offshore: 0.70
  michigan-upper-peninsula: 0.65
  nebraska-great-plains: 0.50
  texas-high-plains: 0.25
chainsFrom: []
chainsTo: []
otHierarchyMapping:
  tier2HostTargets: ["substation-main", "bess-01"]
  tier3Controllers: ["SUB-001-IED-POI", "BES-001-PLC-PCS"]
  tier4Sensors: ["SUB-001-POI-SYNC", "BES-001-SYS-VOLT"]
  nonSensorOperationalSignals: ["GRID-209 ISO Capacity Call: Hydroelectric Maintenance Window (+12 MW demand, 1.35x LMP)"]
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-047"
  - "BL-048"
---

# Event: Hydroelectric Dam & Spillway Maintenance Capacity Call

## 1. Operational Summary & Gameplay Purpose
A major regional hydroelectric facility enters a planned spillway / penstock maintenance window or seasonal low-head derate, prompting the regional grid operator to request additional spinning wind + BESS capacity via **`GRID-209`**. Demand increases by **+12.0 MW** and wholesale spot prices rise **1.35×** for **18 simulated hours**.

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** `ALL`, weighted strongly on Western hydro-reliant balancing areas (`california-coastal-basin` `1.70×`, `colorado-front-range` `1.45×`, `utah-redrock-canyon` `1.40×`, `nevada-mojave-desert` `1.25×`).
- **Cooldown:** 24 simulated days.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | Hydro Maintenance Capacity Window | 18 sim hours | Regional grid demand increases `+12.0 MW` and spot price scales `1.35×`; WindPark earns elevated farm-only revenue on delivered MW. | None (ends when hydro units return to service). |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** `GRID-209` (`ADVISORY`) from `POI 138kV Protection & PPC Controller (SUB-001-IED-POI)`.
- **Non-Sensor Signals:** ISO Hydro Maintenance Capacity Request logged in Operational Log.
- **Qualitative Crew Clues:** None.

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Maximize wind turbine availability, verify BESS reserve for evening peak ramp, and hold non-critical LOTO jobs until the window closes.
- **Resolution Criteria:** Window completes automatically after 18 simulated hours.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Strong peak-demand revenue capture across the wind farm and BESS.
- **Neglected Consequences:** Missed peak opportunity while the external utility grid supplies unmet load.

## 7. Determinism & Verification Checklist
- Wired via `ChaosEngine` → `INTERNAL_EVENT_EFFECT` → `PlantBessGridEngine`; verified in `Wave3GridAlarmsAndBaseloadEventsTests`.
