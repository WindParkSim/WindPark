---
specType: WRENCH
wrenchId: "gearbox-lube-filter-bypass-clog"
displayName: "Gearbox Inline Lube Filter High-ΔP Bypass Warning"
category: "MECHANICAL_ELECTRICAL"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
stressWeight: 1.0
cooldownGameDays: 8
trigger:
  triggerKind: "RANDOM_AMBIENT"
  baseDailyProbability: 0.045
  mapModifierKey: "legacyAgingWearRisk"
  conditionSummary: "Fine metallic wear sludge plugs the primary gearbox lube filter on a geared turbine, tripping high differential pressure."
targetSelection: "RANDOM_ACTIVE_TURBINE"
otHierarchyMapping:
  tier2HostTarget: "t-XXX"
  tier3Controller: "{uid}-io-drivetrain"
  tier4SensorsAffected: ["{uid}-lube-filt-dp", "{uid}-gbx-temp"]
  nonSensorSignals: []
remoteResetClears: false
requiresPhysicalDispatch: true
escalationChainsTo: []
engineReadiness: "PARTIAL_SHIPPED"
backlogDependencies:
  - "BL-040"
---

# Wrench: Gearbox Inline Lube Filter High-ΔP Bypass Warning

## 1. Summary & Operational Realism
Before a gearbox ever fails catastrophically, its inline fine-micron oil filter loads up with varnish/sludge and trips the **High Filter ΔP Bypass Warning** (`GEAR-203`, `BL-040` Phase 3). The turbine keeps running on the unfiltered bypass valve—meaning an operator who schedules an affordable `pw-gearbox-oil-service` (`\$6.5k`) during the next lull keeps bearings pristine, while ignoring bypass mode accelerates gearbox wear `2.5×`!

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** `Facility → t-XXX → {uid}-io-drivetrain → {uid}-lube-filt-dp, {uid}-gbx-temp`.
- **Map Modifiers:** Scaled by `legacyAgingWearRisk` (geared turbines only; exempts `direct-drive-6mw` and `offshore-direct-drive-10mw`).

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** `{uid}-lube-filt-dp` climbs above `3.5 bar` (`DEGRADED`); `{uid}-gbx-temp` creeps `+3–5°C` warmer over days.
- **Alarms Emitted:** `GEAR-203` (Gearbox Lube Filter High ΔP — Running on Bypass, `WARNING`).

## 4. Operator Remediation Path
- **Quick / Remote Action:** None (physical clogged filter cartridge).
- **Physical Dispatch:** Schedule Plant Workforce `pw-gearbox-oil-service` (`\$6.5k`, Park + LOTO on `t-XXX`; take advantage of 3–7 day scheduled discounts if gearbox health is still high!).

## 5. Escalation & Event Chaining
Running indefinitely on unfiltered oil bypass accelerates gearbox wear `2.5×`, pushing the unit toward premature `ec-major-drivetrain-overhaul` (`\$85k+`).

## 6. Determinism & Verification Checklist
- Targets only geared turbine archetypes; deterministic wear multiplier cleared cleanly when `pw-gearbox-oil-service` completes.
