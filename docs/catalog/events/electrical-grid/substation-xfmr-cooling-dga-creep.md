---
specType: EVENT
eventId: "substation-xfmr-cooling-dga-creep"
displayName: "Substation Transformer Cooling Fouling & DGA Creep"
category: "ELECTRICAL_GRID"
structure: "MULTI_PHASED"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
excludedMaps: []
stressWeight: 5.0
zoneScope: "substation-main"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 60
triggers:
  - triggerKind: "RANDOM_AMBIENT"
    sourceTag: "RADIATOR_FAN_FOULING"
    baseDailyProbability: 0.012
    mapModifierKey: "heatWaveRisk"
    conditionSummary: "Sustained high export load (>= 70% rated substation capacity) with gradual radiator/fan degradation."
  - triggerKind: "EVENT_OR_WRENCH_CHAIN"
    sourceTag: "POST_DUST_OR_HEAT_CREEP"
    baseDailyProbability: 0.18
    mapModifierKey: "dustFoulingRisk"
    conditionSummary: "Triggered following haboob-dust-storm, extreme-heat-dome, or unserviced wildfire-regional-smoke-plume."
mapWeightOverrides:
  nevada-mojave-desert: 1.80
  california-coastal-basin: 1.55
chainsFrom:
  - "haboob-dust-storm"
  - "extreme-heat-dome"
  - "wildfire-regional-smoke-plume"
chainsTo: []
otHierarchyMapping:
  tier2HostTargets: ["substation-main"]
  tier3Controllers: ["SUB-001-RTU-XFMR", "SUB-001-IED-POI"]
  tier4Sensors: ["sub-xfmr-oil-temp", "sub-xfmr-winding-temp", "sub-xfmr-dga", "sub-xfmr-buchholz"]
  nonSensorOperationalSignals: ["Qualitative HV Contractor Inspection Clue"]
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-006"
  - "BL-032"
---

# Event: Substation Transformer Cooling Fouling & DGA Creep

## 1. Operational Summary & Gameplay Purpose
Migrated and upgraded from existing `BL-006` rule `substation-xfmr-cooling-dga-creep`: silent radiator fin fouling or a stalled cooling fan stage on the main 138 kV step-up transformer causes afternoon top-oil temperature and online Dissolved Gas Analysis (DGA H₂/C₂H₂ ppm) to creep higher during peak wind export. Watchful operators catch the subtle thermal trend early via `Sensors` sparklines, derate export or charge BESS during afternoon peaks, and dispatch service before a forced 138 kV plant-wide blackout trip!

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** `ALL` (amplified by `heatWaveRisk` and `dustFoulingRisk`, especially Nevada and California).
- **Triggers:** Gradual load/fouling accumulation or chained from dust/heat/smoke events.
- **Cooldown:** 60 simulated days on `substation-main`.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | Silent Cooling Margin Erosion | 2–4 days | Hidden radiator cooling efficiency drops (`100% → 62%`); top-oil climbs `+6–12°C` during peak export only; DGA ppm ticks slowly upward. | Reaches Phase 2 when top-oil crosses `82°C` or DGA exceeds `150 ppm`. |
| 2 | High Oil Temp & DGA Warning | 1–3 days | `XFMR-201` (High Top-Oil / Elevated DGA) fires under heavy afternoon export; clears temporarily overnight if wind/temp drops (deceiving hasty operators!). | Ignored under continued full export escalates to Phase 3. |
| 3 | Buchholz Relay & 138 kV Protection Trip | Until Repaired | `XFMR-401` / Buchholz gas trip opens the 138 kV POI breaker, shutting down the entire farm's export and damaging transformer winding insulation (`\$65k+` emergency overhaul). | Requires Electrical LOTO on `SUB-001` + `ec-hv-electrical-contractor` to clear. |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** `sub-xfmr-oil-temp` & `sub-xfmr-winding-temp` trend upward on 64-point sparklines; `sub-xfmr-dga` shows elevated dissolved hydrogen/acetylene (`XFMR-201`); Phase 3 trips `sub-xfmr-buchholz` (`XFMR-401`).
- **Non-Sensor Signals:** None (purely authentic sensor & field-crew deduction).
- **Qualitative Crew Clues:** *"Substation inspection found Bank-2 cooling fan contactor seized and radiator fins packed with airborne debris; oil sample confirms thermal hot-spot stress."*

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Temporarily cap plant export or absorb excess MW in BESS during hot afternoons to keep oil `< 85°C`; apply Electrical LOTO to `SUB-001` during a low-wind window and dispatch `ec-hv-electrical-contractor` (or `pw-substation-cooling` in `BL-032`).
- **Resolution Criteria:** Matching corrective maintenance work order completes on `SUB-001` (`MV_FEEDER_SUBSTATION`), restoring radiator cooling efficiency to `100%` and flushing/degassing oil.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Scheduled maintenance during low wind (`~\$14k–\$18.5k`, zero transformer damage, minimal lost MWh).
- **Neglected Consequences:** Forced plant-wide 138 kV trip at peak wind, severe lost revenue, accelerated transformer aging, and costly emergency overhaul.

## 7. Determinism & Verification Checklist
- Verified by existing `BL-006` / `Wave1LivingChaosTests` patterns; strictly zero `chaosInternal*` leaks in `ScadaSnapshot`.
