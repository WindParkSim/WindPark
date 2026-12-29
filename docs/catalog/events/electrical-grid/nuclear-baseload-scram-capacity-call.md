---
specType: EVENT
eventId: "nuclear-baseload-scram-capacity-call"
displayName: "Regional Nuclear Unit Scram / Refueling Capacity Call"
category: "ELECTRICAL_GRID"
structure: "ONE_SHOT"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
excludedMaps: []
stressWeight: 2.0
zoneScope: "site-wide"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 30
triggers:
  - triggerKind: "RANDOM_AMBIENT"
    sourceTag: "BASELOAD_NUCLEAR_OUTAGE"
    baseDailyProbability: 0.025
    mapModifierKey: "NONE"
    conditionSummary: "Unplanned reactor scram or extended nuclear refueling outage on the regional RTO/ISO forces emergency replacement capacity dispatch."
mapWeightOverrides:
  virginia-atlantic-offshore: 1.80
  michigan-upper-peninsula: 1.50
  california-coastal-basin: 1.10
  nebraska-great-plains: 0.90
  nevada-mojave-desert: 0.30
  colorado-front-range: 0.25
  utah-redrock-canyon: 0.25
  texas-high-plains: 0.85
chainsFrom: []
chainsTo: []
otHierarchyMapping:
  tier2HostTargets: ["substation-main", "bess-01"]
  tier3Controllers: ["SUB-001-IED-POI", "BES-001-PLC-PCS"]
  tier4Sensors: ["SUB-001-POI-SYNC", "BES-001-SYS-VOLT"]
  nonSensorOperationalSignals: ["GRID-209 ISO Capacity Call: Nuclear Baseload Outage (+18 MW demand, 1.45x LMP)"]
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-047"
  - "BL-048"
---

# Event: Regional Nuclear Unit Scram / Refueling Capacity Call

## 1. Operational Summary & Gameplay Purpose
An unplanned turbine-trip scram or extended refueling outage at a regional nuclear baseload generating station suddenly removes hundreds of megawatts of steady 24/7 capacity from the RTO/ISO balancing area. The regional grid operator issues a **Capacity Request (`GRID-209`)** through the 138 kV POI controller (`SUB-001-IED-POI`), lifting local demand by **+18.0 MW** and elevating wholesale LMP spot prices by **1.45×** for **24 simulated hours**—heavily rewarding operators who keep turbines healthy, clear LOTO work early, and discharge BESS reserve into peak windows.

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** `ALL`, weighted strongly by each state's real regional nuclear generation mix (`virginia-atlantic-offshore` `1.80×` PJM North Anna/Surry, `michigan-upper-peninsula` `1.50×` MISO Cook/Fermi, `california-coastal-basin` `1.10×` Diablo Canyon, `nebraska-great-plains` `0.90×` Cooper).
- **Cooldown:** 30 simulated days.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | Emergency Baseload Replacement Window | 24 sim hours | Regional grid demand surges `+18.0 MW` and wholesale spot price climbs `1.45×`; external utility grid feed bridges any shortfall while WindPark captures premium farm-only revenue on every delivered MWh. | None (clears automatically once backup generation synchronizes). |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** `GRID-209` (`ADVISORY`) attributed to `POI 138kV Protection & PPC Controller (SUB-001-IED-POI)`; elevated Demand MW & Spot Price on top bar and 24-hour Grid Market & Forecast chart (`BL-049`).
- **Non-Sensor Signals:** ISO Emergency Capacity Call notice in Operational Log.
- **Qualitative Crew Clues:** None (regional grid dispatch signal).

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Restore any voluntarily parked/derated turbines, defer optional non-urgent maintenance until after the capacity call clears, clear any manual POI cap, and schedule BESS discharge during peak-price hours.
- **Resolution Criteria:** Capacity window concludes cleanly after 24 simulated hours.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Strong windfall profit captured via full fleet availability and well-timed BESS peak discharge.
- **Neglected Consequences:** Offline or faulted turbines leave significant peak revenue on the table while the external utility grid supplies unmet consumer demand.

## 7. Determinism & Verification Checklist
- Wired via `ChaosEngine` → `INTERNAL_EVENT_EFFECT` → `PlantBessGridEngine`; verified in `Wave3GridAlarmsAndBaseloadEventsTests`.
