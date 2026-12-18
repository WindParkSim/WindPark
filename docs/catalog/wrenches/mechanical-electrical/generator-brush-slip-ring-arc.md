---
specType: WRENCH
wrenchId: "generator-brush-slip-ring-arc"
displayName: "DFIG Generator Carbon-Brush & Slip-Ring Arc Warning"
category: "MECHANICAL_ELECTRICAL"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
stressWeight: 1.0
cooldownGameDays: 9
trigger:
  triggerKind: "RANDOM_AMBIENT"
  baseDailyProbability: 0.04
  mapModifierKey: "legacyAgingWearRisk"
  conditionSummary: "Worn rotor carbon brushes on a Geared DFIG generator raise electrical bearing-current / slip-ring arcing alerts."
targetSelection: "RANDOM_ACTIVE_TURBINE"
otHierarchyMapping:
  tier2HostTarget: "t-XXX"
  tier3Controller: "{uid}-io-generator"
  tier4SensorsAffected: ["{uid}-shaft-gnd-curr", "{uid}-gen-stator-temp"]
  nonSensorSignals: []
remoteResetClears: false
requiresPhysicalDispatch: true
escalationChainsTo: []
engineReadiness: "PARTIAL_SHIPPED"
backlogDependencies:
  - "BL-040"
---

# Wrench: DFIG Generator Carbon-Brush & Slip-Ring Arc Warning

## 1. Summary & Operational Realism
Doubly-Fed Induction Generators (`GEARED_DFIG` / `LEGACY_GEARED`) rely on carbon brushes riding copper rotor slip rings (a real-world operational difference versus brushless Permanent-Magnet Direct-Drive turbines!). When brushes wear thin or dust fouls the brush box, `{uid}-shaft-gnd-curr` (`BL-040` Phase 3) flags abnormal electrical bearing current—which quietly pits generator bearings (fluting) if ignored, or is solved cleanly by `pw-generator-service`!

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** `Facility → t-XXX → {uid}-io-generator → {uid}-shaft-gnd-curr, {uid}-gen-stator-temp`.
- **Map Modifiers:** Scaled by `legacyAgingWearRisk` & `dustFoulingRisk`; **only targets DFIG/geared models** (rewarding players who invest in brushless `direct-drive-6mw`!).

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** `{uid}-shaft-gnd-curr` spikes above nominal grounding baseline; mild generator NDE bearing temperature uptick.
- **Alarms Emitted:** `GEN-204` (Generator Slip-Ring Brush Wear / Shaft Grounding Current Elevated, `WARNING`).

## 4. Operator Remediation Path
- **Quick / Remote Action:** None (physical carbon brush wear).
- **Physical Dispatch:** Schedule Plant Workforce `pw-generator-service` (`\$7.8k`, Park + LOTO on `t-XXX`) to swap brush cartridge and clean slip rings.

## 5. Escalation & Event Chaining
Neglecting brush arcing pits the generator bearings (`2×` generator wear rate) and eventually forces an unplanned generator stator/bearing trip (`GEN-401`).

## 6. Determinism & Verification Checklist
- Strictly skips `DIRECT_DRIVE` models; reinforces real OEM architectural tradeoffs (`GEARED_DFIG` vs. `DIRECT_DRIVE`).
