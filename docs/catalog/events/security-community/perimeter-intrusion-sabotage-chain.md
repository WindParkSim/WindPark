---
specType: EVENT
eventId: "perimeter-intrusion-sabotage-chain"
displayName: "Coordinated Perimeter Intrusion & Switchgear Sabotage"
category: "SECURITY_COMMUNITY"
structure: "MULTI_PHASED"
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
stressWeight: 5.5
zoneScope: "perimeter"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 45
triggers:
  - triggerKind: "SECURITY_GAP"
    sourceTag: "PERIMETER_INTRUSION_PROBE"
    baseDailyProbability: 0.010
    mapModifierKey: "trespassSecurityRisk"
    conditionSummary: "Nighttime intrusion probe (strongly elevated if PIDS/cameras are degraded/silenced or publicSentimentScore < 55)."
  - triggerKind: "EVENT_OR_WRENCH_CHAIN"
    sourceTag: "PROTEST_ESCALATION_SABOTAGE"
    baseDailyProbability: 0.30
    mapModifierKey: "communityScrutinyRisk"
    conditionSummary: "Chained from unresolved community-protest-escalation."
mapWeightOverrides:
  california-coastal-basin: 1.65
  utah-redrock-canyon: 1.10
  michigan-upper-peninsula: 0.90
  nebraska-great-plains: 0.85
  colorado-front-range: 0.80
  nevada-mojave-desert: 0.60
  texas-high-plains: 0.70
chainsFrom:
  - "community-protest-escalation"
chainsTo:
  - "brush-wildfire-front"
otHierarchyMapping:
  tier2HostTargets: ["fence-west", "fence-east", "gate-south", "substation-main", "bess-01", "t-XXX"]
  tier3Controllers: ["pids-panel-west", "pids-panel-east", "pacs-panel-gates", "sub-rtu-aux", "bess-rtu-safety", "{uid}-io-nacelle-env"]
  tier4Sensors: ["fence-west-pids", "fence-west-radar", "fence-west-seismic", "sub-mot-cam", "bess-mot-cam", "{uid}-base-door"]
  nonSensorOperationalSignals: ["SEC-210 Field Personnel Security Observation", "POL-201 Police Forensic Recovery Report"]
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-006"
---

# Event: Coordinated Perimeter Intrusion & Switchgear Sabotage

## 1. Operational Summary & Gameplay Purpose
Migrated from shipped `BL-024` / planned `BL-006` rule `perimeter-intrusion-sabotage-chain`: unlike benign wildlife fence nudges (`wildlife-fence-pids-false-trigger`), a coordinated human intruder cuts through perimeter fencing, avoids entry gates, and advances toward `SUB-001`, `BES-001`, or a turbine tower base to vandalize or sabotage critical switchgear. Early multi-sensor correlation (Fibre PIDS + Radar + Thermal Camera or `pw-security-patrol` sighting) lets operators dispatch `es-police-squad` / `es-police-k9` cleanly (zero false-alarm fine) before major asset damage occurs!

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** All `ONSHORE` maps scaled by `trespassSecurityRisk` (peak `california-coastal-basin` `1.65×`). Excluded on `virginia-atlantic-offshore`.
- **Triggers:** Ambient nighttime security probe (amplified if security sensors are faulted/silenced) or chained directly from unresolved `community-protest-escalation`.
- **Cooldown:** 45 simulated days.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | Perimeter Breach & Approach | 15–35 min | `fence-*-pids` + `fence-*-radar` trigger correlated `SEC-201`/`SEC-401`; intruder moves inward toward `SUB-001`, `BES-001`, or a tower base; active `pw-security-sentry` deters breach immediately! | Without Police dispatch (`es-police-squad` / `es-police-k9`) or Sentry deterrence, intruder reaches target asset. |
| 2 | Asset Tamper / Sabotage Attempt | 15–30 min | `sub-mot-cam` / `bess-mot-cam` (`SEC-411`/`SEC-412`) or `{uid}-base-door` fires CRITICAL breach; if unstopped, executes weighted `BL-024` hostile outcome (*Vandalism*, *Sabotage/Subterfuge*, *Theft*, or rare *Arson* chaining into `brush-wildfire-front`). | Unchecked sabotage trips feeder/substation or damages turbine controls (`\$45k–\$140k` damage). |
| 3 | Forensic Investigation & Repair | Post-Incident | Dispatching `es-police-investigative` recovers `~50%` of theft/vandalism damages via insurance/restitution (`POL-201`) and restores security posture; `pw-grounds-facility-check` repairs cut fence. | Unrepaired cut fence leaves elevated vulnerability until patched. |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** Correlated `fence-west-pids` + `fence-west-radar` (distinguishing real intruder from single-sensor wildlife clutter!), followed by `sub-mot-cam` (`SEC-411`) / `bess-mot-cam` (`SEC-412`) / `{uid}-base-door`.
- **Non-Sensor Signals:** `SEC-210` Field Personnel Security Observation if a patrol spots the cut fence or suspect; `POL-201` Police Investigative forensic recovery notice.
- **Qualitative Crew Clues:** *"Security patrol discovered clean bolt-cutter snips along West Fence section 4 and fresh boot prints heading directly toward the 138 kV Switchyard."*

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Verify multi-sensor correlation or send `pw-security-patrol` (fast, zero fine risk); dispatch `es-police-squad` or `es-police-k9` (qualified emergency — zero false-alarm fine); if sabotage/theft already occurred, follow up with `es-police-investigative` for `~50%` forensic cost recovery and repair damaged fence/equipment.
- **Resolution Criteria:** Intruder apprehended/deterred by Police or Sentry and any resulting cut fence / sabotaged equipment repaired.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Intruder intercepted at perimeter with zero equipment damage and `\$0` repair bills.
- **Neglected Consequences:** `\$45k–\$140k` switchgear/cable sabotage, forced substation/feeder outage, or rare arson chaining into `brush-wildfire-front`.

## 7. Determinism & Verification Checklist
- Wired into shipped `SiteSecurityCoordinator.cs` & `WorkFleetEmergencyEngine.HasQualifyingEmergency(...)`; verified by `SecuritySensorsAndPoliceDispatchTests`.
