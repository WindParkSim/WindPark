---
specType: WRENCH
wrenchId: "incomplete-hatch-reseal"
displayName: "Fatigued Maintenance Incomplete Nacelle Hatch Reseal"
category: "CREW_OPERATIONS"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
stressWeight: 1.3
cooldownGameDays: 10
trigger:
  triggerKind: "CREW_FATIGUE_ROLL"
  baseDailyProbability: 0.0
  mapModifierKey: "NONE"
  conditionSummary: "Strictly 0% when crew stamina > 20%; follows BL-044 curve (2%..25%) on nacelle work order completion, pinching the roof hatch gasket."
targetSelection: "COMPLETING_WORK_ORDER"
otHierarchyMapping:
  tier2HostTarget: "t-XXX"
  tier3Controller: "{uid}-io-nacelle-env"
  tier4SensorsAffected: ["{uid}-mois-01"]
  nonSensorSignals: ["Qualitative Nacelle Inspection Clue (Pinched Gasket Lip)"]
remoteResetClears: false
requiresPhysicalDispatch: true
escalationChainsTo:
  - "rain-nacelle-seal-ground-fault"
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-006"
  - "BL-044"
---

# Wrench: Fatigued Maintenance Incomplete Nacelle Hatch Reseal

## 1. Summary & Operational Realism
Implements `LatentMaintenanceDefectType.INCOMPLETE_SEAL` (`BL-006`/`BL-044`): an exhausted crew (`<= 20%` stamina) finishing a nacelle job closes the fiberglass roof skylight/hatch crooked, pinching the neoprene weather gasket! Zero alarm fires on a sunny day—hidden `nacelleSealIntegrityPct` silently drops to `42%`, directly **chaining into `rain-nacelle-seal-ground-fault` the very next time heavy rain falls**!

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** `Facility → t-XXX → {uid}-io-nacelle-env → {uid}-mois-01` (and converter ground-fault when rain hits).
- **Map Modifiers:** Universal across all 7 maps (0% risk whenever crew stamina `> 20%`!).

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** **Completely invisible while dry** (stored strictly as `INTERNAL_ONLY` hidden seal degradation in `ChaosInternalState`); manifests as rain-correlated converter trips (`ELEC-401`) on the next storm!
- **Alarms Emitted:** None at seeding time; triggers `ELEC-401` / moisture alerts once rain falls via `rain-nacelle-seal-ground-fault`.

## 4. Operator Remediation Path
- **Quick / Remote Action:** None (physical pinched gasket).
- **Physical Dispatch:** Dispatch `pw-nacelle-inspection` (reveals pinched hatch gasket clue) followed by `pw-nacelle-seal-repair` (`\$11.5k`, Park + LOTO on `t-XXX`).

## 5. Escalation & Event Chaining
Directly chains (`75%` probability on next rainfall `>= 2 mm/h`) into **`rain-nacelle-seal-ground-fault`**—creating an unforgettable emergent story where pushing an exhausted crew on Tuesday causes a mysterious electrical ground fault during Saturday's thunderstorm!

## 6. Determinism & Verification Checklist
- Strictly enforces `0%` rate above `20%` stamina (`BL-044`) and strict Chaos Visibility Firewall (never reveals "crew left hatch pinched" in UI without physical inspection!).
