---
specType: EVENT
eventId: "copper-theft-collector-raid"
displayName: "Nighttime Copper Theft Collector Raid"
category: "SECURITY_COMMUNITY"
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
stressWeight: 3.5
zoneScope: "perimeter"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 50
triggers:
  - triggerKind: "SECURITY_GAP"
    sourceTag: "UNMONITORED_PERIMETER_THEFT"
    baseDailyProbability: 0.015
    mapModifierKey: "trespassSecurityRisk"
    conditionSummary: "Nighttime hours (22:00..04:30); probability triples if perimeter PIDS/cameras are degraded, comms-lost, or silenced."
  - triggerKind: "EVENT_OR_WRENCH_CHAIN"
    sourceTag: "PROTEST_DISTRACTION_THEFT"
    baseDailyProbability: 0.12
    mapModifierKey: "trespassSecurityRisk"
    conditionSummary: "Opportunistic theft while crews are distracted by community-protest-escalation."
mapWeightOverrides:
  california-coastal-basin: 1.65
  utah-redrock-canyon: 1.15
  nebraska-great-plains: 0.90
  texas-high-plains: 0.80
chainsFrom:
  - "community-protest-escalation"
chainsTo: []
otHierarchyMapping:
  tier2HostTargets: ["fence-east", "fence-west", "t-XXX", "feeder-a..h"]
  tier3Controllers: ["pids-panel-west", "pids-panel-east", "{uid}-io-nacelle-env", "feeder-a-ied"]
  tier4Sensors: ["fence-east-pids", "fence-west-pids", "{uid}-base-door", "feeder-a-fault"]
  nonSensorOperationalSignals: ["SEC-210 Morning Crew Discovery of Stripped Grounding Copper", "POL-201 Forensic Restitution Recovery"]
engineReadiness: "SHIPPED_READY"
backlogDependencies: []
---

# Event: Nighttime Copper Theft Collector Raid

## 1. Operational Summary & Gameplay Purpose
Real-world wind farms frequently battle opportunistic nighttime copper thieves targeting tower-base grounding grids and pad-mount transformer junction boxes—especially when perimeter PIDS/radar sensors are left faulted or silenced! If perimeter security is healthy and the operator dispatches `es-police-squad` swiftly, thieves flee empty-handed; if they strip energized collector cables, the affected turbine trips offline (`\$18k–\$32k` repair) and **also carries a `15%` chance of intruder electrocution** requiring simultaneous `es-ems-ambulance` + `es-police-squad`!

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** All `ONSHORE` maps (excluded offshore).
- **Triggers:** Nighttime opportunistic roll (`22:00..04:30`), `3×` more likely if perimeter PIDS sensors are offline/silenced, or chained during `community-protest-escalation`.
- **Cooldown:** 50 simulated days.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | One-Shot Night Raid Window | 20–35 min | `fence-*-pids` triggers breach followed by a parked/outer turbine `{uid}-base-door` door/cabinet tamper alert. If `es-police-squad` or `pw-security-sentry` responds within window, suspects flee with zero damage. Otherwise: stripped grounding/collector cables trip the turbine (`ELEC-405`, `\$22k` repair via `pw-converter-electrical-repair` + `pw-grounds-facility-check`), with `15%` chance a thief arcs a live 34.5 kV bushing (`EMS-910` Intruder Injury requiring `es-ems-ambulance` + `es-police-squad`!). | Follow-up `es-police-investigative` recovers `~50%` of theft replacement cost (`POL-201`). |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** `fence-*-pids` (`SEC-401`) + `{uid}-base-door` (`SEC-405`) + optional `feeder-*-fault` / `ELEC-405` trip if stripping succeeds.
- **Non-Sensor Signals:** `SEC-210` crew discovery note if sensors were offline; `POL-201` restitution credit on investigation completion.
- **Qualitative Crew Clues:** *"Tower base grounding busbar and spare copper spool stripped overnight near TUR-003; bolt-cut fence panel flagged along East perimeter."*

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Keep perimeter PIDS healthy (don't leave sensors silenced!); dispatch `es-police-squad` immediately on correlated fence + tower-door alarms; if electrocution occurs, add `es-ems-ambulance`; if copper was stolen, dispatch `es-police-investigative` (`50%` cost recovery) + `pw-converter-electrical-repair` (Park + LOTO).
- **Resolution Criteria:** Suspects cleared/arrested and any stripped cables/fences repaired.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Immediate Police interception = zero theft damage and zero turbine downtime.
- **Neglected Consequences:** `\$22k` cable replacement, lost generation, possible intruder arc-flash emergency, and repeat raids if fence/sensors stay broken.

## 7. Determinism & Verification Checklist
- Builds cleanly on shipped `BL-024` *Theft* and *Intruder Injury* intrusion spectrum outcomes.
