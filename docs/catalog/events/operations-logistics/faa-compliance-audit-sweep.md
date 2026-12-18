---
specType: EVENT
eventId: "faa-compliance-audit-sweep"
displayName: "Surprise FAA / State Regulatory Compliance Audit"
category: "OPERATIONS_LOGISTICS"
structure: "ONE_SHOT"
scope: "ONSHORE_ONLY"
eligibleMaps:
  - "nebraska-great-plains"
  - "nevada-mojave-desert"
  - "colorado-front-range"
  - "utah-redrock-canyon"
  - "michigan-upper-peninsula"
  - "california-coastal-basin"
  - "texas-high-plains"
excludedMaps:
  - "virginia-atlantic-offshore"
stressWeight: 2.5
zoneScope: "site-wide"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 90
triggers:
  - triggerKind: "RANDOM_AMBIENT"
    sourceTag: "UNANNOUNCED_REGULATORY_INSPECTION"
    baseDailyProbability: 0.012
    mapModifierKey: "communityScrutinyRisk"
    conditionSummary: "Unannounced FAA / State utility compliance audit checking 30-day inspections, aviation obstruction strobes, and shadow-flicker/noise logs."
mapWeightOverrides:
  california-coastal-basin: 2.20
  michigan-upper-peninsula: 1.00
  colorado-front-range: 0.90
  nebraska-great-plains: 0.80
  utah-redrock-canyon: 0.60
  nevada-mojave-desert: 0.50
  texas-high-plains: 0.70
chainsFrom: []
chainsTo:
  - "community-protest-escalation"
otHierarchyMapping:
  tier2HostTargets: ["t-XXX", "om-building"]
  tier3Controllers: ["{uid}-io-nacelle-env"]
  tier4Sensors: ["{uid}-avia-lgt"]
  nonSensorOperationalSignals: ["COMP-201 FAA & State Compliance Audit Active (24h Cure Window)", "COMP-102 Audit Passed Cleanly", "COMP-401 Regulatory Non-Compliance Citation"]
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-033"
---

# Event: Surprise FAA / State Regulatory Compliance Audit

## 1. Operational Summary & Gameplay Purpose
FAA aviation safety officers and state environmental inspectors conduct a 24-hour spot audit across the wind park (`BL-020`/`BL-033`). They inspect three concrete operational records: (1) overdue 30-day routine safety inspections (`BL-020`), (2) unlit FAA nacelle obstruction beacons (`{uid}-avia-lgt` past 48-hr grace window), and (3) annual shadow-flicker / acoustic compliance logs (`BL-033`/`BL-025`). Passing cleanly earns a small positive community sentiment boost, whereas caught violations levy immediate fines and erode `publicSentimentScore`!

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** All `ONSHORE` maps (highest scrutiny on `california-coastal-basin` `2.20×`). Offshore falls under USCG/BOEM marine jurisdiction instead.
- **Triggers:** Random regulatory audit cycle (`0.012/day` × `communityScrutinyRisk`).
- **Cooldown:** 90 simulated days.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | One-Shot 24-Hour Audit & Cure Window | 24 hr | `COMP-201` notifies operator of active FAA/State audit; gives a 24-hour window to immediately resolve any overdue `pw-routine-compliance` inspection or burned-out `{uid}-avia-lgt` strobe (`pw-sensor-service`). At hour 24, inspector grades the park deterministically against live compliance state. | Each unresolved overdue compliance turbine or expired unlit FAA strobe incurs `\$12k` citation (`COMP-401`) and `-6` `publicSentimentScore` (which can chain into `community-protest-escalation`!). |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** `{uid}-avia-lgt` (`AVIA-201`) status across all turbines; 30-day compliance countdowns in `TurbineDetailWindow`.
- **Non-Sensor Signals:** `COMP-201` Audit Start, `COMP-102` Clean Pass Commendation, or `COMP-401` Regulatory Fine Notice.
- **Qualitative Crew Clues:** *"State auditor reviewed 30-day turbine inspection binders and night aviation strobe logs at ADM-001."*

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Immediately check `Sensors` tab (`Alerts/Faults Only`) for any failed `{uid}-avia-lgt` beacon and dispatch `pw-sensor-service`; clear any overdue `pw-routine-compliance` inspections before the 24-hour clock expires; ensure shadow-flicker auto-curtailment (`BL-033`) is active on sensitive maps.
- **Resolution Criteria:** 24-hour audit concludes and inspector posts final grade (`COMP-102` or `COMP-401`).

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Zero fines + `+4` hidden `publicSentimentScore` boost (publicly posted clean safety compliance record).
- **Neglected Consequences:** `\$12k–\$48k` stacked citations + negative press eroding `publicSentimentScore` (can chain into `community-protest-escalation`).

## 7. Determinism & Verification Checklist
- Evaluates purely against live deterministic state (`RoutineComplianceOverdue`, `{uid}-avia-lgt` fault ticks, annual flicker hours); zero Chaos leaks.
