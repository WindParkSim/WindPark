---
specType: EVENT
eventId: "legacy-gearbox-fatigue-cluster"
displayName: "Legacy Fleet Gearbox Bearing Fatigue Cluster"
category: "MECHANICAL_STRUCTURAL"
structure: "MULTI_PHASED"
scope: "MAP_SPECIFIC"
eligibleMaps:
  - "california-coastal-basin"
excludedMaps:
  - "nebraska-great-plains"
  - "nevada-mojave-desert"
  - "colorado-front-range"
  - "utah-redrock-canyon"
  - "michigan-upper-peninsula"
  - "virginia-atlantic-offshore"
  - "texas-high-plains"
stressWeight: 5.0
zoneScope: "site-wide"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 90
triggers:
  - triggerKind: "EQUIPMENT_STATE"
    sourceTag: "HIGH_HOUR_LEGACY_FLEET"
    baseDailyProbability: 0.025
    mapModifierKey: "legacyAgingWearRisk"
    conditionSummary: "At least 3 active legacy-geared-1p5mw turbines exceed 85,000 operating hours under heavy load."
mapWeightOverrides:
  california-coastal-basin: 1.85
chainsFrom: []
chainsTo:
  - "brush-wildfire-front"
otHierarchyMapping:
  tier2HostTargets: ["t-XXX"]
  tier3Controllers: ["{uid}-io-drivetrain", "{uid}-rtu-cms"]
  tier4Sensors: ["{uid}-oil-debris", "{uid}-gbx-temp", "{uid}-vib-main", "{uid}-oil-lvl"]
  nonSensorOperationalSignals: ["OEM Fleet Technical Service Bulletin (TSB) Advisory"]
engineReadiness: "SHIPPED_READY"
backlogDependencies: []
---

# Event: Legacy Fleet Gearbox Bearing Fatigue Cluster

## 1. Operational Summary & Gameplay Purpose
Signature strategic dilemma of California's **Aged Legacy Farm** (`california-coastal-basin`): metallurgical fatigue hits a batch of 3–4 high-hour `legacy-geared-1p5mw` gearboxes simultaneously, driving rising inline oil-debris particle counts and bearing temperatures across multiple pads. With California's `1.40×` contractor rates and finite heavy-crane supply (`BL-011`), you **cannot afford to crane-swap all 4 at once**—forcing smart operational triage: immediately derate the worst units (`Conservative Low-Demand` / `60%` cap) to buy weeks of safe runtime, flush oil (`pw-gearbox-oil-service`), stagger heavy-crane swaps one by one, or permanently park/retire the worst lemon to fund a modern 6 MW repower infill pad!

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** Specifically designed for `california-coastal-basin` (`AGED_LEGACY_FARM`, `legacyAgingWearRisk: 1.85×`).
- **Triggers:** Evaluates once 3+ active `legacy-geared-1p5mw` turbines pass 85,000 operating hours.
- **Cooldown:** 90 simulated days.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | Metallic Debris Cluster Detection | 4–8 days | 3–4 legacy units show rising `{uid}-oil-debris` counts and `+8°C` bearing temps (`GEAR-202`); OEM TSB advisory logged recommending torque derating & inspection. | Running affected units at full `100%` or `Aggressive Over-Boost` rapidly accelerates wear into Phase 2. |
| 2 | Bearing Spalling & Torque Limit | 5–12 days | Affected units running un-derated trigger `GEAR-301` high-temp/vibration warnings; derating to `<= 70%` slows deterioration by `75%` so units can wait in queue for staggered overhauls. | Ignoring spalling alarms causes Phase 3 catastrophic seizure. |
| 3 | Catastrophic Gearbox Seizure / Nacelle Fire Risk | Upon Neglect | Seized high-speed shaft locks rotor (`GEAR-501`), destroys gearbox (mandatory `\$115k+` heavy-crane swap), and rolls `25%` nacelle fire risk (which can ignite `brush-wildfire-front` on CA!). | Escalates repair cost `2×` vs. planned staggered service. |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** `{uid}-oil-debris` particle rate climbs across 3–4 specific legacy units (`GEAR-202`), `{uid}-gbx-temp` & `{uid}-vib-main` elevate under high wind.
- **Non-Sensor Signals:** OEM Fleet Technical Service Bulletin (TSB) warning of high-hour planetary bearing spalling on legacy 1.5 MW batch.
- **Qualitative Crew Clues:** *"Magnetic drain plug pulled heavy steel spall flakes on TUR-004 and TUR-009; gearbox can limp at 60–70% derate for 2–3 weeks if oil stays topped off, otherwise seizure is imminent."*

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Immediately apply `Conservative Low-Demand` / `70%` thermal-torque derate to affected units; dispatch `pw-gearbox-oil-service` to extend safe margin; stagger `ec-major-drivetrain-overhaul` crane bookings (or retire a bad unit permanently and build a modern infill unit).
- **Resolution Criteria:** Every unit in the affected cluster is either overhauled (`ec-major-drivetrain-overhaul`), safely parked/decommissioned, or stabilized below critical wear.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Zero seizures or fires; smart derating preserves steady revenue while spreading heavy CapEx over weeks.
- **Neglected Consequences:** Simultaneous catastrophic seizures, massive emergency crane/expedite costs, and potential California brush wildfire ignition.

## 7. Determinism & Verification Checklist
- Deterministic cluster selection from active `legacy-geared-1p5mw` fleet in `ChaosEngine`; derate wear-reduction math verified in `TurbineSubsystemsEngine`.
