---
specType: EVENT
eventId: "utility-psps-blackout"
displayName: "Utility Public Safety Power Shutoff (PSPS) Blackout"
category: "ELECTRICAL_GRID"
structure: "MULTI_PHASED"
scope: "ONSHORE_ONLY"
eligibleMaps:
  - "california-coastal-basin"
  - "colorado-front-range"
  - "nevada-mojave-desert"
  - "utah-redrock-canyon"
excludedMaps:
  - "virginia-atlantic-offshore"
  - "texas-high-plains"
stressWeight: 5.5
zoneScope: "substation-main"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 30
triggers:
  - triggerKind: "EVENT_OR_WRENCH_CHAIN"
    sourceTag: "RED_FLAG_PSPS_ORDER"
    baseDailyProbability: 0.55
    mapModifierKey: "utilityPspsRisk"
    conditionSummary: "Active dry-santa-ana-wind-event or extreme wildfire weather triggers utility 138 kV de-energization."
  - triggerKind: "WEATHER_CONDITION"
    sourceTag: "HIGH_WIND_FIRE_CORRIDOR"
    baseDailyProbability: 0.015
    mapModifierKey: "utilityPspsRisk"
    conditionSummary: "Dry high-wind fire-weather corridor (ambientTempC >= 24, windSpeedMps >= 14, dry fuel)."
mapWeightOverrides:
  california-coastal-basin: 2.60
  colorado-front-range: 0.85
  nevada-mojave-desert: 0.70
  utah-redrock-canyon: 0.45
chainsFrom:
  - "dry-santa-ana-wind-event"
  - "extreme-heat-dome"
chainsTo:
  - "pitch-backup-overspeed-crisis"
otHierarchyMapping:
  tier2HostTargets: ["substation-main", "bess-01", "t-XXX"]
  tier3Controllers: ["SUB-001-IED-POI", "SUB-001-RTU-AUX", "BES-001-PLC-PCS", "BES-001-PLC-BMS"]
  tier4Sensors: ["SUB-001-POI-SYNC", "SUB-001-DC-125V", "GEN-001-AUX-DSL", "BES-001-SYS-VOLT"]
  nonSensorOperationalSignals: ["GRID-201 Utility PSPS Advance Notice", "GRID-401 138 kV Utility Transmission De-Energized"]
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-005"
  - "BL-031"
---

# Event: Utility Public Safety Power Shutoff (PSPS) Blackout

## 1. Operational Summary & Gameplay Purpose
To prevent wildfire ignition along regional 138 kV transmission corridors, the utility issues an advance PSPS warning and subsequently de-energizes the external transmission tie for 8–24 simulated hours (`BL-005`). Unlike a sudden blackout, operators get a 2–6 hour warning window to pre-charge the BESS, verify diesel fuel, park turbines gracefully (protecting any units with weak pitch backups), and then survive islanded station auxiliary power before syncing back onto the grid via **Sequential Ramp-In**.

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** Dominant on `california-coastal-basin` (`2.60×`), secondary on `colorado-front-range` (`0.85×`), `nevada-mojave-desert` (`0.70×`), and `utah-redrock-canyon` (`0.45×`).
- **Triggers:** Chained from `dry-santa-ana-wind-event` (`55%` probability on CA) or independent dry high-wind weather roll.
- **Cooldown:** 30 simulated days.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | Utility PSPS Advance Notice | 2–6 hr | `GRID-201` notice warns of impending 138 kV shutoff; operator can charge BESS and park turbines cleanly. | Transitions automatically to Transmission De-Energized at scheduled shutoff tick. |
| 2 | Islanded Blackout Survival | 8–24 hr | 138 kV POI opens (`GRID-401`); export = `0 MW`; station aux loads fall back to 125 V UPS → Operator switches Aux Bus (`SET_AUX_BLACK_START_SOURCE`) to `BESS_ISLANDED_PCS` or `BACKUP_DIESEL_GENERATOR` (burning finite diesel fuel). | If turbines were still spinning with ignored `PITCH-201`, sudden grid loss risks `pitch-backup-overspeed-crisis`; if UPS, BESS, AND diesel all exhaust, total dark-station telemetry blackout occurs! |
| 3 | Utility Grid Clear & Sequential Ramp-In | Until Operator Resyncs | Utility restores 138 kV line voltage (`GRID-102`); ANSI 25 synchroscope aligns; operator closes POI breaker and executes `START_SEQUENTIAL_RAMP_IN`. | Closing POI out of sync or slamming all turbines online simultaneously re-trips the 138 kV feeder! |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** `sub-poi-sync` drops to `0 kV` (`GRID-401`); `sub-dc-bus-125v` discharges if Aux Bus isn't switched; `sub-diesel-fuel` ticks down when diesel runs; `bess-pcs-ac-v` tracks islanded aux supply.
- **Non-Sensor Signals:** Utility PSPS Advance Warning (`GRID-201`) and All-Clear Restoration Notice (`GRID-102`).
- **Qualitative Crew Clues:** Substation checks confirm dead incoming 138 kV line and steady backup generator exhaust/BESS islanding hum.

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Pre-charge BESS & park units during Phase 1; select `BESS_ISLANDED_PCS` or `BACKUP_DIESEL_GENERATOR` in `BessGridControlWindow` (`BL-005`) during Phase 2; once utility restores 138 kV, close POI breaker under sync-check and trigger `START_SEQUENTIAL_RAMP_IN`.
- **Resolution Criteria:** 138 kV POI breaker closed and synced, Aux Bus back on utility station service, and Sequential Ramp-In completed.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Zero dark-station downtime, zero overspeed damage, rapid return to peak post-PSPS pricing.
- **Neglected Consequences:** Dark-station control loss (heavy restart penalties & missed alarms), diesel exhaustion, or chaining into `pitch-backup-overspeed-crisis`.

## 7. Determinism & Verification Checklist
- Owned by `PlantBessGridEngine` (aux bus, diesel burn, POI sync, ramp-in) and `ChaosEngine` (PSPS scheduling), verified via headless `BL-005` black-start tests.
