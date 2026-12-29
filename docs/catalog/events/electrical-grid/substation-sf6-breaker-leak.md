---
specType: EVENT
eventId: "substation-sf6-breaker-leak"
displayName: "138 kV Main Breaker SF₆ Dielectric Gas Leak"
category: "ELECTRICAL_GRID"
structure: "MULTI_PHASED"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
excludedMaps: []
stressWeight: 4.5
zoneScope: "substation-main"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 90
triggers:
  - triggerKind: "RANDOM_AMBIENT"
    sourceTag: "BREAKER_SEAL_MICRO_LEAK"
    baseDailyProbability: 0.008
    mapModifierKey: "legacyAgingWearRisk"
    conditionSummary: "Slow gasket/seal wear on 138 kV SF6 circuit breaker tank (amplified by age and cold contraction)."
mapWeightOverrides:
  california-coastal-basin: 1.85
  michigan-upper-peninsula: 1.35
  virginia-atlantic-offshore: 1.30
chainsFrom: []
chainsTo: []
otHierarchyMapping:
  tier2HostTargets: ["substation-main"]
  tier3Controllers: ["SUB-001-IED-POI", "SUB-001-RTU-XFMR"]
  tier4Sensors: ["sub-sf6-press-01"]
  nonSensorOperationalSignals: ["EPA Greenhouse Gas Leak Reporting Notice (if ignored into lockout)"]
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-005"
  - "BL-040"
---

# Event: 138 kV Main Breaker SF₆ Dielectric Gas Leak

## 1. Operational Summary & Gameplay Purpose
The main 138 kV POI circuit breaker uses pressurized Sulfur Hexafluoride (SF₆) gas to quench high-voltage arcs safely. A slow seal leak gradually bleeds tank pressure (`6.2 bar → 5.3 bar → 4.6 bar`). If the operator notices the steady downward trend on `sub-sf6-press-01` and schedules a planned low-wind HV service outage, it's a clean seal recharge. Ignoring it lets pressure drop below Stage-2 lockout—**locking the 138 kV breaker permanently in its current state** (refusing to trip or close!) and triggering an environmental EPA greenhouse-gas leak fine!

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** `ALL` (elevated on California's aging switchyard `1.85×`, Michigan's cold gasket contraction `1.35×`, and Virginia's salt-corrosive OSP `1.30×`).
- **Triggers:** Slow ambient seal degradation roll.
- **Cooldown:** 90 simulated days.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | Slow Pressure Bleed | 3–6 days | `sub-sf6-press-01` declines steadily (`-0.18 bar/day`); visible on 64-point sparkline before OEM alarm threshold. | Reaches Stage-1 alarm at `5.4 bar`. |
| 2 | Stage-1 Low SF₆ Pressure Alarm | 2–3 days | `SUB-205` (Low SF₆ Gas Pressure — Service Required) triggers; breaker still operates normally while warning is active. | Dropping below `4.8 bar` triggers Stage-2 Lockout. |
| 3 | Stage-2 Breaker Trip/Close Lockout & EPA Fine | Until Repaired | `SUB-405` (CRITICAL: 138 kV Breaker Locked Out — Low Dielectric Pressure); breaker cannot open/close electronically, protection relay forces upstream emergency isolation & regulatory environmental leak fine (`\$22,000`). | Requires Electrical LOTO on `SUB-001` + `ec-hv-electrical-contractor`. |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** `sub-sf6-press-01` (`bar`) trends steadily downward (`SUB-205` WARNING → `SUB-405` CRITICAL).
- **Non-Sensor Signals:** EPA/Environmental SF₆ fugitive-emission fine notice if allowed to reach Phase 3.
- **Qualitative Crew Clues:** *"HV technician traced a hairline O-ring seep on Phase-B breaker interrupter tank using ultrasonic sniffer; seal replaced and tank recharged to 6.2 bar."*

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Schedule a low-wind planned outage during Phase 1 or Phase 2, apply Electrical LOTO to `SUB-001`, and dispatch `ec-hv-electrical-contractor`.
- **Resolution Criteria:** `ec-hv-electrical-contractor` completes seal repair & SF₆ recharge on `SUB-001` (`sub-sf6-press-01` restored to `6.2 bar`).

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Clean scheduled maintenance (`\$18.5k` base) with zero forced blackout and zero environmental penalty.
- **Neglected Consequences:** Breaker protection lockout during a critical grid moment + `\$22,000` environmental fine + forced emergency outage.

## 7. Determinism & Verification Checklist
- Leverages shipped `sub-sf6-press-01` sensor (`BL-040` Phase 1) and deterministic leak rate in `PlantBessGridEngine` / `ChaosEngine`.
