---
specType: EVENT
eventId: "thermal-peaker-forced-outage-surge"
displayName: "Coal / Natural Gas Peaker Forced Outage Surge"
category: "ELECTRICAL_GRID"
structure: "ONE_SHOT"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
excludedMaps: []
stressWeight: 2.2
zoneScope: "site-wide"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 20
triggers:
  - triggerKind: "RANDOM_AMBIENT"
    sourceTag: "BASELOAD_THERMAL_OUTAGE"
    baseDailyProbability: 0.035
    mapModifierKey: "NONE"
    conditionSummary: "Forced boiler tube leak or combined-cycle gas turbine trip triggers acute regional peak capacity demand surge."
mapWeightOverrides:
  nebraska-great-plains: 1.45
  utah-redrock-canyon: 1.45
  michigan-upper-peninsula: 1.35
  colorado-front-range: 1.30
  nevada-mojave-desert: 1.25
  virginia-atlantic-offshore: 1.15
  california-coastal-basin: 1.00
  texas-high-plains: 1.55
chainsFrom: []
chainsTo: []
otHierarchyMapping:
  tier2HostTargets: ["substation-main", "bess-01"]
  tier3Controllers: ["SUB-001-IED-POI", "BES-001-PLC-PCS"]
  tier4Sensors: ["SUB-001-POI-SYNC", "BES-001-SYS-VOLT"]
  nonSensorOperationalSignals: ["GRID-209 ISO Acute Capacity Call: Thermal Peaker Trip (+15 MW demand, 1.55x LMP)"]
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-047"
  - "BL-048"
---

# Event: Coal / Natural Gas Peaker Forced Outage Surge

## 1. Operational Summary & Gameplay Purpose
A regional coal unit suffers a forced boiler tube trip or a natural-gas combined-cycle peaker trips offline right before peak load, creating an acute 12-hour regional scarcity window (**+15.0 MW** local demand boost and **1.55×** wholesale LMP surge) announced via **`GRID-209`**.

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** `ALL` (universal across all 7 US-state RTO/ISO regions, weighted slightly higher on coal/gas-heavy SPP/WECC/MISO maps).
- **Cooldown:** 20 simulated days.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | Acute Scarcity Dispatch Window | 12 sim hours | Demand spikes `+15.0 MW` and spot LMP leaps `1.55×`; ideal window for full wind output + BESS peak discharge. | None (ends when spinning reserve stabilizes). |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** `GRID-209` (`ADVISORY`) attributed to `POI 138kV Protection & PPC Controller (SUB-001-IED-POI)`.
- **Non-Sensor Signals:** ISO Scarcity Dispatch notice in Operational Log.
- **Qualitative Crew Clues:** None.

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Uncap POI export, dispatch BESS `DISCHARGE_ARBITRAGE` / `DISCHARGE_FIRM`, and consider temporarily running healthy units on higher-output pitch settings if wind is steady.
- **Resolution Criteria:** Scarcity window clears automatically after 12 simulated hours.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Highest per-MWh revenue burst of the standard market cycle.
- **Neglected Consequences:** Unmet demand is served by the external utility grid for zero WindPark revenue.

## 7. Determinism & Verification Checklist
- Wired via `ChaosEngine` → `INTERNAL_EVENT_EFFECT` → `PlantBessGridEngine`; verified in `Wave3GridAlarmsAndBaseloadEventsTests`.
