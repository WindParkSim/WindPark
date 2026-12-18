---
specType: EVENT
eventId: "heavy-crane-supply-crunch"
displayName: "Regional Heavy-Crane & Major-Component Supply Crunch"
category: "OPERATIONS_LOGISTICS"
structure: "MULTI_PHASED"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
excludedMaps: []
stressWeight: 3.5
zoneScope: "site-wide"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 120
triggers:
  - triggerKind: "RANDOM_AMBIENT"
    sourceTag: "REGIONAL_CONSTRUCTION_BOOM"
    baseDailyProbability: 0.008
    mapModifierKey: "NONE"
    conditionSummary: "Regional utility build-out or port bottleneck tightens heavy-crane / Jack-Up Vessel and major spare-part lead times."
mapWeightOverrides:
  virginia-atlantic-offshore: 1.40
  california-coastal-basin: 1.25
  nevada-mojave-desert: 1.15
chainsFrom: []
chainsTo: []
otHierarchyMapping:
  tier2HostTargets: ["om-building"]
  tier3Controllers: []
  tier4Sensors: []
  nonSensorOperationalSignals: ["LOG-201 Supply Chain Advisory: Regional Heavy Crane / Vessel Backlog Active", "LOG-102 Supply Lead Times Normalized"]
engineReadiness: "SHIPPED_READY"
backlogDependencies: []
---

# Event: Regional Heavy-Crane & Major-Component Supply Crunch

## 1. Operational Summary & Gameplay Purpose
For 10–18 simulated days, regional storm recovery or neighboring wind construction creates a tight **heavy-crane (or offshore Jack-Up Vessel) & major-component shortage** (`BL-011`). Routine consumables and Plant Workforce crews remain unaffected, but major component shipments (`Main Gearbox`, `Composite Blade`, `Generator Stator`, `Transformer Bushing`) and crane/vessel mobilizations experience **`1.8×` lead times** and **`+40%` expedite & standby rates**—rewarding operators who keep preventive maintenance tight, derate stressed units to avoid catastrophic failures, and hold non-urgent `BL-041` construction orders until rates normalize!

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** `ALL` (especially impactful on `virginia-atlantic-offshore` `1.40×` Jack-Up Vessels and `california-coastal-basin` `1.25×` aging fleet).
- **Triggers:** Rare market-cycle ambient roll (`0.008/day`).
- **Cooldown:** 120 simulated days.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | Supply-Chain Tightening Notice | 2–3 days | `LOG-201` advisory warns of upcoming regional crane/vessel & OEM spare backlog (gives operator time to complete pending preventive checks or postpone construction). | Enters Peak Backlog window. |
| 2 | Peak Crane & Spares Backlog | 8–15 days | New major-component lead times scale `1.8×`; Expedited Freight & heavy-crane/Jack-Up daily standby fees rise `+40%`; `LogisticsStatusWindow` displays live backlog multiplier badge. | Any catastrophic failure during this window forces tough choice between steep expedite fees or prolonged downtime. |
| 3 | Supply Normalization | Instant | `LOG-102` clears backlog; lead times and rates return to `1.0×`. | Event closes cleanly. |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** None (purely logistical/economic market state).
- **Non-Sensor Signals:** `LOG-201` Supply Chain Advisory & `LOG-102` Normalization Notice in Operational Log & `LogisticsStatusWindow` (`BL-011`).
- **Qualitative Crew Clues:** *"OEM regional depot reports 3-week backlog on 600-ton crawler cranes due to storm repowering across neighboring counties."*

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Avoid pushing worn gearboxes/blades into catastrophic failure (use `Conservative Low-Demand` derating & proactive `pw-gearbox-oil-service` / `ec-blade-rope-access-repair`); pause new `BL-041` turbine build orders until Phase 3; pay Expedited Freight selectively only on highest-MW downed units.
- **Resolution Criteria:** Backlog window expires naturally after 10–18 simulated days.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Zero inflated standby/expedite bills while preventive maintenance keeps fleet online.
- **Neglected Consequences:** Massive crane standby bills or multi-week downtime on major failed assets.

## 7. Determinism & Verification Checklist
- Seeded duration and multiplier state in `WorkFleetEmergencyEngine` (`BL-011`); reflected deterministically in `DispatchOrderWindow` & `LogisticsStatusWindow`.
