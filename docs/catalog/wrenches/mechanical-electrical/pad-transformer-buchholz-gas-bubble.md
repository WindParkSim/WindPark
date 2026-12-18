---
specType: WRENCH
wrenchId: "pad-transformer-buchholz-gas-bubble"
displayName: "Pad-Mount Step-Up Transformer Buchholz Gas Pre-Alarm"
category: "MECHANICAL_ELECTRICAL"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
stressWeight: 1.1
cooldownGameDays: 10
trigger:
  triggerKind: "RANDOM_AMBIENT"
  baseDailyProbability: 0.03
  mapModifierKey: "legacyAgingWearRisk"
  conditionSummary: "Trapped air pocket or minor internal winding hot-spot collects gas in a single turbine's pad-mount step-up transformer Buchholz relay."
targetSelection: "RANDOM_ACTIVE_TURBINE"
otHierarchyMapping:
  tier2HostTarget: "t-XXX"
  tier3Controller: "{uid}-plc-converter"
  tier4SensorsAffected: ["{uid}-xfmr-temp"]
  nonSensorSignals: ["Qualitative Pad-Mount Transformer Oil/Gas Bleed Finding"]
remoteResetClears: false
requiresPhysicalDispatch: true
escalationChainsTo: []
engineReadiness: "PARTIAL_SHIPPED"
backlogDependencies:
  - "BL-040"
---

# Wrench: Pad-Mount Step-Up Transformer Buchholz Gas Pre-Alarm

## 1. Summary & Operational Realism
Each turbine steps 690 V up to 34.5 kV via its own pad-mount transformer (`{uid}-xfmr-temp`, `BL-040` Phase 2). A Stage-1 Buchholz gas accumulation warning (`XFMR-205`) alerts the operator to trapped gas inside the oil tank—70% of the time it's a benign air bubble bled off cleanly by `pw-converter-electrical-repair` (`\$12k`), while 30% of the time ignoring it allows a genuine winding short to trip the unit offline permanently until repaired!

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** `Facility → t-XXX → {uid}-plc-converter → {uid}-xfmr-temp`.
- **Map Modifiers:** Scaled by `legacyAgingWearRisk` (elevated on California's aging 1.5 MW pad transformers).

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** `{uid}-xfmr-temp` runs `+6–10°C` warm (when real winding hot-spot) or totally normal (when benign air pocket!).
- **Alarms Emitted:** `XFMR-205` (Turbine Pad-Mount Transformer Buchholz Stage-1 Gas Alert, `WARNING`).

## 4. Operator Remediation Path
- **Quick / Remote Action:** None (physical oil/gas sample & bleed required); derating unit to `75%` buys safe time if oil temp is warm.
- **Physical Dispatch:** Park + LOTO on `t-XXX` and dispatch `pw-converter-electrical-repair` (`\$12k`).

## 5. Escalation & Event Chaining
Ignoring Stage-1 Buchholz on a real hot-spot (`30%` roll) trips Stage-2 Buchholz lockout (`XFMR-405`), forcing turbine offline until transformer service completes.

## 6. Determinism & Verification Checklist
- Seeded benign-air vs. hot-spot outcome (`70% / 30%`) stored cleanly in `ChaosInternalState` hidden properties (`BL-022`).
