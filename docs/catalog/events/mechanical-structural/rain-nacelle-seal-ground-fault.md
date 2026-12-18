---
specType: EVENT
eventId: "rain-nacelle-seal-ground-fault"
displayName: "Rain-Correlated Nacelle Seal Ground Fault"
category: "MECHANICAL_STRUCTURAL"
structure: "MULTI_PHASED"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
excludedMaps: []
stressWeight: 4.5
zoneScope: "turbine-unit"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 45
triggers:
  - triggerKind: "WEATHER_CONDITION"
    sourceTag: "RAIN_ON_DEGRADED_SEAL"
    baseDailyProbability: 0.020
    mapModifierKey: "marineCorrosionRisk"
    conditionSummary: "Target turbine has hidden nacelleSealIntegrityPct <= 55% and active precipitation >= 2.0 mm/h."
  - triggerKind: "EVENT_OR_WRENCH_CHAIN"
    sourceTag: "INCOMPLETE_HATCH_RESEAL"
    baseDailyProbability: 0.75
    mapModifierKey: "NONE"
    conditionSummary: "Chained when incomplete-hatch-reseal wrench leaves a latent seal defect and rain subsequently falls."
mapWeightOverrides:
  virginia-atlantic-offshore: 1.90
  california-coastal-basin: 1.65
  michigan-upper-peninsula: 1.20
  nevada-mojave-desert: 0.35
chainsFrom:
  - "incomplete-hatch-reseal"
  - "passing-convective-thunderstorm"
chainsTo: []
otHierarchyMapping:
  tier2HostTargets: ["t-XXX"]
  tier3Controllers: ["{uid}-plc-converter", "{uid}-io-nacelle-env"]
  tier4Sensors: ["{uid}-conv-gnd", "{uid}-mois-01"]
  nonSensorOperationalSignals: ["Qualitative Nacelle Inspection Clue (Water-Stain Trace)"]
engineReadiness: "SHIPPED_READY"
backlogDependencies: []
---

# Event: Rain-Correlated Nacelle Seal Ground Fault

## 1. Operational Summary & Gameplay Purpose
WindPark's iconic signature multi-layered Chaos diagnostic puzzle (migrated from `data/chaos-catalog/electrical/rain-nacelle-seal-ground-fault.json`). A degraded upper nacelle hatch gasket (`NACELLE_HOUSING_SEAL`, hidden until inspected) allows rain/salt-spray to drip onto power-converter busbars—causing recurring electrical ground-fault trips (`ELEC-401`) that **look** like a converter fault! Rebooting the PLC or even replacing converter parts *without* fixing the hatch seal causes the fault to recur on the very next rainstorm.

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** `ALL` (strongly amplified by salt-spray gasket decay on `virginia-atlantic-offshore` `1.90×` and aging seals on `california-coastal-basin` `1.65×`; rare on `nevada-mojave-desert` `0.35×` due to low rainfall).
- **Triggers:** Rain (`>= 2.0 mm/h`) falling on a unit with hidden `nacelleSealIntegrityPct <= 55%` (naturally aged or seeded by `incomplete-hatch-reseal`).
- **Cooldown:** 45 simulated days per turbine unit.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | Hidden Gasket Degradation | Until Rain Falls | Hidden `nacelleSealIntegrityPct` drops below `55%`; zero surface alarms while dry! | Rain `>= 2.0 mm/h` triggers moisture ingress countdown (`ingressDelayTicks`). |
| 2 | Deceptive Electrical Ground Fault | Each Rain Event | `ELEC-401` (Converter Ground Fault) trips turbine. Below heavy-rain threshold (`< 8 mm/h`), `{uid}-mois-01` stays dry, mimicking a pure electrical fault! Above `8 mm/h`, pooled water also trips `{uid}-mois-01`. | Rebooting PLC or dispatching only `pw-converter-electrical-repair` clears the trip temporarily, only to re-trip on the next rainstorm! |
| 3 | Permanent Seal Remediation | Upon `pw-nacelle-seal-repair` | `pw-nacelle-inspection` reveals mineral water-stain clues; `pw-nacelle-seal-repair` replaces hatch gaskets permanently. | Repeated unaddressed electrical arcs degrade converter health severely. |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** `{uid}-conv-gnd` triggers `ELEC-401` (CRITICAL, forces turbine trip); `{uid}-mois-01` triggers only under heavier rain (`>= 8 mm/h`).
- **Non-Sensor Signals:** Correlation between rain periods in Weather Historian and recurring `ELEC-401` timestamps in Alarms History.
- **Qualitative Crew Clues:** *"Converter tested nominal dry; faint mineral water-stain trace observed along upper nacelle skylight hatch lip and busbar drip tray."*

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Correlate trips against rainfall OR dispatch `pw-nacelle-inspection` (Park + LOTO) to receive the water-stain clue, then dispatch `pw-nacelle-seal-repair` (`NACELLE_HOUSING_SEAL`, Park + LOTO) to fix the root cause permanently.
- **Resolution Criteria:** `pw-nacelle-seal-repair` completes on the affected turbine, restoring `nacelleSealIntegrityPct` to `100%`.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Root cause eliminated permanently (`\$11.5k` seal repair), saving repeated converter service bills and storm downtime.
- **Neglected Consequences:** Wasted converter repair bills (`\$12k` each), recurring lost storm revenue, and eventual permanent converter burnout.

## 7. Determinism & Verification Checklist
- Already proven in `VerticalSliceIntegrationTests` & `Wave1LivingChaosTests`; retains strict Chaos Visibility Firewall parity under the new `Event` schema.
