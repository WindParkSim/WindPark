---
specType: EVENT
eventId: "subsea-export-cable-anchor-drag"
displayName: "Subsea Collector / Export Cable Anchor Drag Fault"
category: "OFFSHORE_MARINE"
structure: "MULTI_PHASED"
scope: "OFFSHORE_ONLY"
eligibleMaps:
  - "virginia-atlantic-offshore"
excludedMaps:
  - "nebraska-great-plains"
  - "nevada-mojave-desert"
  - "colorado-front-range"
  - "utah-redrock-canyon"
  - "michigan-upper-peninsula"
  - "california-coastal-basin"
  - "texas-high-plains"
stressWeight: 6.0
zoneScope: "offshore-cable"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 120
triggers:
  - triggerKind: "RANDOM_AMBIENT"
    sourceTag: "COMMERCIAL_VESSEL_ANCHOR_DRAG"
    baseDailyProbability: 0.007
    mapModifierKey: "marineCorrosionRisk"
    conditionSummary: "Passing cargo vessel drags anchor across an offshore 66 kV subsea collector string or export cable corridor."
  - triggerKind: "EVENT_OR_WRENCH_CHAIN"
    sourceTag: "UNRESOLVED_VESSEL_INTRUSION"
    baseDailyProbability: 0.15
    mapModifierKey: "NONE"
    conditionSummary: "Rare escalation if wayward maritime traffic drops anchor inside the turbine array."
mapWeightOverrides:
  virginia-atlantic-offshore: 1.50
chainsFrom:
  - "wayward-sailboat-exclusion-breach"
chainsTo: []
otHierarchyMapping:
  tier2HostTargets: ["feeder-a..d", "offshore-platform"]
  tier3Controllers: ["FDR-001-IED", "SUB-001-IED-POI", "SUB-001-RTU-XFMR"]
  tier4Sensors: ["FDR-001-CURR", "SUB-001-POI-MW", "SUB-001-POI-KV", "SUB-001-POI-SYNC"]
  nonSensorOperationalSignals: ["MAR-401 Subsea Cable Insulation / Fault Passage Trip", "USCG Maritime Liability Investigation Report", "Subsea Export Cable DTS / Fault Locator"]
engineReadiness: "SHIPPED_READY"
backlogDependencies: []
---

# Event: Subsea Collector / Export Cable Anchor Drag Fault

## 1. Operational Summary & Gameplay Purpose
One of the highest-stakes real-world offshore wind failures: a commercial ship drifting off shipping lanes drags its anchor across a buried 66 kV subsea collector string (`FDR-00X`), damaging cable armoring and insulation. Distributed Temperature Sensing (`sub-cable-dts-temp`) and Feeder IED ground-fault relays detect the fault—requiring immediate **Electrical LOTO isolation of the affected subsea feeder**, **US Coast Guard maritime investigation** (which recovers `~50%` of the steep cable-repair vessel cost from the vessel's maritime insurer!), and scheduling a specialized **Subsea Cable Repair Vessel** during a calm sea window (`Hs <= 1.8 m`)!

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** Strictly `virginia-atlantic-offshore` (`OFFSHORE_ONLY`).
- **Triggers:** Rare maritime corridor hazard (`0.007/day`) or rare escalation from unresolved vessel exclusion breach.
- **Cooldown:** 120 simulated days.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | Armor Scrape & Insulation Warning | 2–6 hr | `sub-cable-dts-temp` hotspot + `feeder-X-fault` partial-discharge warning (`CABL-201`); operator can proactively isolate affected string cleanly before hard short! | Continuing full-load current through damaged wet armor escalates to Phase 2 hard subsea fault. |
| 2 | Subsea Ground-Fault Trip | Until Cable Vessel Completes Repair | Affected 66 kV collector string (`FDR-00X`) trips offline (`CABL-401`, all turbines on that string offline); trying to force-reclose breaker damages OSP switchgear (`\$35k`); requires Electrical LOTO on `FDR-00X` + specialized HV Offshore Cable Repair (`ec-hv-electrical-contractor` marine mode, `\$95k` base × offshore multiplier, wave-gated `Hs <= 1.8 m`). | Dispatching Coast Guard Investigative Patrol (`es-police-investigative` marine equivalent) identifies the responsible vessel via AIS logs for `~50%` maritime insurance reimbursement! |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** `sub-cable-dts-temp` localized fiber hotspot (`CABL-201`), `feeder-X-fault` ground-fault passage trip (`CABL-401`).
- **Non-Sensor Signals:** USCG AIS vessel-track notice & maritime insurance recovery credit upon Coast Guard investigation.
- **Qualitative Crew Clues:** *"Subsea ROV survey confirmed deep anchor-fluke gouge 1.8 km south of Offshore Substation Platform along Feeder A trench; jointing barge mobilized."*

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Open & apply Electrical LOTO to the affected `FDR-00X` immediately (do NOT force-reclose!); dispatch Coast Guard Investigative patrol to capture AIS evidence (`~50%` cost recovery); schedule `ec-hv-electrical-contractor` (Marine Cable Vessel) when wave forecast shows calm `Hs <= 1.8 m` window.
- **Resolution Criteria:** Marine HV Cable Repair completes on `FDR-00X`, LOTO removed, and string re-energized cleanly.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Swift isolation prevents switchgear damage, AIS Coast Guard claim cuts repair bill in half, and sibling feeders keep generating at 75% capacity throughout.
- **Neglected Consequences:** Force-reclosing fries OSP breaker switchgear (`+\$35k`), and delaying marine vessel booking into rough seas adds steep standby costs.

## 7. Determinism & Verification Checklist
- Gated on `siteAccessMode == OFFSHORE`; deterministic wave-gate check and AIS maritime reimbursement calculation in `WorkFleetEmergencyEngine` & `PlantBessGridEngine`.
