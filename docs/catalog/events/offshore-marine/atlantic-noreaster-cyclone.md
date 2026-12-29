---
specType: EVENT
eventId: "atlantic-noreaster-cyclone"
displayName: "Atlantic Nor'easter / Tropical Cyclone Offshore Storm"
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
stressWeight: 6.5
zoneScope: "site-wide"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 45
triggers:
  - triggerKind: "TIME_SEASONAL"
    sourceTag: "ATLANTIC_CYCLONE_OR_NOREASTER"
    baseDailyProbability: 0.024
    mapModifierKey: "hurricaneNoreasterRisk"
    conditionSummary: "Late summer hurricane season (Day 215..305) or winter Atlantic nor'easter season (Day 325..80)."
mapWeightOverrides:
  virginia-atlantic-offshore: 2.40
chainsFrom:
  - "marine-fog-swell-spike"
chainsTo:
  - "regional-grid-blackout"
  - "pitch-backup-overspeed-crisis"
  - "rain-nacelle-seal-ground-fault"
otHierarchyMapping:
  tier2HostTargets: ["metocean-buoy-01", "offshore-platform", "t-XXX"]
  tier3Controllers: ["MET-001-RTU", "SUB-001-IED-POI", "{uid}-PLC-PTCH", "{uid}-IO-NENV"]
  tier4Sensors: ["MET-001-ANEM-90", "{uid}-MOIST-PRB", "{uid}-LPS-CNT"]
  nonSensorOperationalSignals: ["WX-305 NOAA Offshore Gale / Cyclone Warning: Marine Access Suspended", "NOAA/NDBC Marine Buoy Swell Advisory"]
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-008"
  - "BL-011"
  - "BL-031"
---

# Event: Atlantic Nor'easter / Tropical Cyclone Offshore Storm

## 1. Operational Summary & Gameplay Purpose
Virginia Offshore's signature multi-day marine crisis (`virginia-atlantic-offshore`): a deep Atlantic coastal cyclone builds 4–7 meter swells and `26–38 m/s` storm-force winds over 36–60 hours. Operators receive a 12-hour NOAA marine forecast to recall all Crew Transfer Vessels (CTVs) and helicopters to shore, secure any mobilized Jack-Up Vessel, switch turbines into `STORM_DEFENSIVE` / high-wind feathering, and ride out salt-spray barrage completely remotely until seas drop below safe transfer height!

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** Strictly `virginia-atlantic-offshore` (`OFFSHORE_ONLY`, `hurricaneNoreasterRisk: 2.40×`).
- **Triggers:** Seasonal Atlantic hurricane/nor'easter window or escalation from `marine-fog-swell-spike`.
- **Cooldown:** 45 simulated days.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | NOAA Marine Gale Watch | 8–12 hr | `WX-305` issued; swell rises `1.8 → 2.8 m` (CTV boat transfers close first; helicopters remain open briefly to evacuate offshore crews!). | Seas exceed `3.5 m` and storm core arrives. |
| 2 | Storm Core & Total Offshore Isolation | 18–36 hr | Winds surge `26–38 m/s` (all units cut out); waves reach `4.5–7.0 m` (CTVs, helicopters, and Jack-Up Vessels 100% locked out; Jack-Up accrues heavy daily standby fees); intense salt-spray tests every nacelle seal (`rain-nacelle-seal-ground-fault`). | Un-evacuated offshore crew risks Coast Guard emergency hoist; ignored `PITCH-201` chains into `pitch-backup-overspeed-crisis`; onshore coastal power lines may chain into `regional-grid-blackout`. |
| 3 | Post-Storm Swell Decay | 8–16 hr | Winds drop `< 18 m/s` (turbines auto/manual re-cut-in remotely while seas stay rough at `2.2–3.5 m`); helicopter access reopens first (`Hs <= 3.0 m`), followed by CTVs (`Hs <= 1.8 m`). | Clears cleanly once seas fall below `1.8 m`. |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** `site-wave-hs-01` climbs `1.8 → 6.5 m` (`MAR-301` Marine Access Suspended), `site-wind-anem-01` exceeds cut-out (`WX-301`), `{uid}-mois-01` & salt-leak alarms on weak seals.
- **Non-Sensor Signals:** `WX-305` NOAA Marine Cyclone Bulletin & USCG Notice to Mariners.
- **Qualitative Crew Clues:** *"Marine Ops Coordinator confirmed all CTVs berthed safely at Virginia Beach port ahead of 6-meter seas; remote SCADA control active from onshore HQ."*

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Immediately recall/cancel outdoor offshore work orders during Phase 1 before helicopters ground; set `STORM_DEFENSIVE` posture; charge onshore BESS (`BES-001`) ahead of possible coastal grid outage; defer any Jack-Up Vessel bookings until Phase 3 clears.
- **Resolution Criteria:** Storm exits, seas drop `<= 1.8 m`, and offshore marine transit corridor reopens.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Zero crew marine rescues, zero overspeeds, and immediate remote restart into brisk post-storm winds.
- **Neglected Consequences:** Stranded offshore crew emergency (USCG SAR + OSHA fine), massive Jack-Up standby bills, salt-moisture ground faults, and overspeed damage on neglected pitch backups.

## 7. Determinism & Verification Checklist
- Seeded wave-height (`significantWaveHeightM`) & storm-track curve in `WeatherSiteEngine`; gated on `siteAccessMode == OFFSHORE`.
