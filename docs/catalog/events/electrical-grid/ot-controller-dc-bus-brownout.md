---
specType: EVENT
eventId: "ot-controller-dc-bus-brownout"
displayName: "OT Control Cabinet 24V DC Bus Brownout"
category: "ELECTRICAL_GRID"
structure: "ONE_SHOT"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
excludedMaps: []
stressWeight: 3.5
zoneScope: "substation-main"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 35
triggers:
  - triggerKind: "RANDOM_AMBIENT"
    sourceTag: "OT_DC_BUS_BROWNOUT"
    baseDailyProbability: 0.012
    mapModifierKey: "legacyAgingWearRisk"
    conditionSummary: "Brief 24V DC control-cabinet power supply sag stalls the substation auxiliary RTU and triggers a transient undervoltage protective relay trip."
mapWeightOverrides: {}
chainsFrom: []
chainsTo: []
otHierarchyMapping:
  tier2HostTargets: ["SUB-001", "FDR-001"]
  tier3Controllers: ["SUB-001-RTU-AUX", "FDR-001-IED"]
  tier4Sensors: ["SUB-001-DC-BUS-125V", "FDR-001-FAULT"]
  nonSensorOperationalSignals: ["SYS-310 OT Control Cabinet 24V DC Brownout"]
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-153"
---

# Event: OT Control Cabinet 24V DC Bus Brownout

## 1. Operational Summary & Gameplay Purpose
A brief voltage sag on the substation OT control cabinet 24V DC supply rail stalls `SUB-001-RTU-AUX` telemetry polling and triggers a transient ANSI `27` undervoltage lockout trip on the first live collector feeder protective relay (`FDR-*-IED`). Operators must recover the stalled RTU buffer, reset the latched ANSI 86 relay lockout in `OtControllerDetailWindow`, and reclose the feeder breaker.

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps & Exclusions:** `ALL` (universal across onshore and offshore plants). When `SUB-001` is not yet commissioned (from-scratch maps), the brownout degrades `MET-001-RTU` telemetry polling instead.
- **Trigger Paths & Probabilities:** Ambient `0.012/day`, scaled by `legacyAgingWearRisk`.
- **Retrigger & Cooldown Rules:** 35 simulated-day cooldown.

## 3. Progression & Phases

| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | Control Cabinet 24V DC Sag | Immediate (one-shot) | `SUB-001-RTU-AUX` buffer stalls (`24` frames, `28%` poll success); first non-LOTO closed feeder opens and latches transient ANSI `86` (`27`) on its IED. | Feeder remains offline until ANSI 86 reset and breaker reclose. |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Sensor Telemetry & OEM Alarms:** `SUB-001-RTU-AUX` reports `DEGRADED`; affected `FDR-*-IED` logs `ANSI-27` in its persistent SOE trip log and flags as abnormal.
- **Non-Sensor Operational Signals:** `SYS-310` (`WARNING`, non-silenciable) indicating an OT control cabinet 24V DC brownout.
- **Qualitative Field Crew Inspection Clues:** *"Control house 24V DC DIN-rail power supply logged a brief brownout dip; auxiliary RTU queue backed up and feeder relay latched undervoltage protection."*

## 5. Operator Actions & Resolution Conditions
- **Recommended Response Path:** Run **Force Poll / Flush Buffer** (or **Watchdog Reset**) on `SUB-001-RTU-AUX`, open the tripped `FDR-*-IED` in `OtControllerDetailWindow` to run **Reset ANSI 86 Lockout**, then close the feeder breaker.
- **Resolution Criteria:** Stalled RTU buffer flushed, ANSI 86 lockout cleared, and feeder breaker reclosed.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Minimal lost export MWh and zero equipment damage.
- **Delayed / Neglected Consequences:** Extended feeder outage until the operator resets the ANSI 86 lockout and recloses the breaker.

## 7. Determinism & Verification Checklist
- Seeded PRNG substream ownership in `ChaosEngine`; zero cross-engine imports; Chaos Visibility Firewall green.
