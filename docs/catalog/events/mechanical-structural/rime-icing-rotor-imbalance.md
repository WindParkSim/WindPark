---
specType: EVENT
eventId: "rime-icing-rotor-imbalance"
displayName: "Cold-Mist Asymmetric Rime Icing Rotor Imbalance"
category: "MECHANICAL_STRUCTURAL"
structure: "MULTI_PHASED"
scope: "ONSHORE_ONLY"
eligibleMaps:
  - "michigan-upper-peninsula"
  - "colorado-front-range"
  - "nebraska-great-plains"
  - "utah-redrock-canyon"
  - "texas-high-plains"
excludedMaps:
  - "nevada-mojave-desert"
  - "california-coastal-basin"
  - "virginia-atlantic-offshore"
stressWeight: 4.5
zoneScope: "turbine-unit"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 20
triggers:
  - triggerKind: "WEATHER_CONDITION"
    sourceTag: "SUBZERO_FOG_RIME"
    baseDailyProbability: 0.030
    mapModifierKey: "icingRisk"
    conditionSummary: "Cold mist / freezing fog (ambientTempC <= 0 C) on turbine with blade heaters OFF or faulted."
  - triggerKind: "EVENT_OR_WRENCH_CHAIN"
    sourceTag: "POST_GLAZE_ASYMMETRIC_SHED"
    baseDailyProbability: 0.35
    mapModifierKey: "icingRisk"
    conditionSummary: "Chained from freezing-rain-ice-storm or lake-effect-blizzard-lockdown when one blade sheds ice before the other two."
mapWeightOverrides:
  michigan-upper-peninsula: 2.50
  colorado-front-range: 1.75
  nebraska-great-plains: 0.85
  utah-redrock-canyon: 0.45
  texas-high-plains: 0.40
chainsFrom:
  - "freezing-rain-ice-storm"
  - "lake-effect-blizzard-lockdown"
chainsTo: []
otHierarchyMapping:
  tier2HostTargets: ["t-XXX", "met-mast-01"]
  tier3Controllers: ["{uid}-rtu-cms", "{uid}-io-drivetrain", "met-rtu-01"]
  tier4Sensors: ["{uid}-vib-main", "{uid}-tower-accel", "site-ice-det-01", "site-temp-01"]
  nonSensorOperationalSignals: ["Qualitative Inspection Clue (Zero Bearing Wear; Asymmetric Blade Rime)"]
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-006"
  - "BL-026"
---

# Event: Cold-Mist Asymmetric Rime Icing Rotor Imbalance

## 1. Operational Summary & Gameplay Purpose
Migrated from `BL-006` rule `rime-icing-rotor-imbalance`: freezing fog or partial ice shedding leaves one blade significantly heavier than its two siblings, triggering violent **drivetrain/tower vibration trips (`VIB-401`)** that look almost identical to a failing main bearing or gearbox! Operators who jump straight to dispatching an expensive `\$85k` heavy-crane drivetrain overhaul waste massive money—whereas checking `site-temp-01`, `site-ice-det-01`, and blade heater status (`BL-026`) reveals an aerodynamic mass imbalance solved by parking & de-icing!

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** Cold-climate onshore maps (`michigan-upper-peninsula` `2.50×`, `colorado-front-range` `1.75×`, `nebraska-great-plains` `0.85×`, `utah-redrock-canyon` `0.45×`).
- **Triggers:** Cold freezing mist (`<= 0°C`) on unheated blades, or chained from `freezing-rain-ice-storm` / `lake-effect-blizzard-lockdown`.
- **Cooldown:** 20 simulated days per turbine.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | Asymmetric Ice Load | 2–6 hr | One blade carries `+25–40%` extra rime ice mass; `{uid}-vib-main` and `{uid}-tower-accel` rise rapidly with RPM, mimicking mechanical bearing failure (`VIB-201`). | Continuing high-RPM operation triggers Phase 2 vibration trip. |
| 2 | High-Vibration Safety Trip (Deceptive Fault) | Until De-Iced or Melted | `VIB-401` (Excessive Rotor/Drivetrain Vibration) trips unit; gearbox oil temp & debris counter remain totally nominal (key clue!). | Repeatedly overriding/restarting without de-icing inflicts real main-bearing fatigue damage! |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** `{uid}-vib-main` & `{uid}-tower-accel` spike (`VIB-201` → `VIB-401`), while gearbox oil debris & bearing RTDs stay normal; `site-temp-01 <= 0°C` and `site-ice-det-01` elevated.
- **Non-Sensor Signals:** None.
- **Qualitative Crew Clues:** *"Main bearing grease and gearbox oil sight-glass crystal clear; visual binoculars from pad show heavy asymmetric white rime crust clinging to Blade 2 leading edge."*

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Correlate vibration against freezing weather & normal oil debris; keep unit **Parked**, engage **Blade Heaters (`MANUAL_ON`)** in `TurbineDetailWindow` / `SitePoliciesWindow` (`BL-026`)—or wait for ambient thaw above `+2°C` on unheated units—while enforcing Ice-Throw Exclusion Zone if crews are nearby.
- **Resolution Criteria:** Blade ice mass asymmetry melts below `5%` (via heaters or warm thaw) and unit restarts cleanly with nominal vibration.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Zero unnecessary `\$85k` drivetrain overhaul; rapid return to clean generation once de-iced.
- **Neglected Consequences:** Repeated forced restarts pound real damage into the main bearing; misdiagnosis wastes huge maintenance capital.

## 7. Determinism & Verification Checklist
- Verified by `BL-006` + `BL-026` deterministic headless test asserting normal gearbox oil debris alongside high vibration until blade heaters clear rime asymmetry.
