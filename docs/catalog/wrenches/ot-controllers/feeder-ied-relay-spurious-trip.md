---
specType: WRENCH
wrenchId: "feeder-ied-relay-spurious-trip"
displayName: "MV Collector Feeder IED Spurious Protection Trip"
category: "OT_CONTROLLERS"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
stressWeight: 1.6
cooldownGameDays: 10
trigger:
  triggerKind: "RANDOM_AMBIENT"
  baseDailyProbability: 0.03
  mapModifierKey: "severeStormRisk"
  conditionSummary: "Transient switching surge or distant lightning induces a nuisance over-current trip on one 34.5 kV feeder IED."
targetSelection: "BESS_OR_SUBSTATION"
otHierarchyMapping:
  tier2HostTarget: "feeder-a..h"
  tier3Controller: "feeder-a-ied"
  tier4SensorsAffected: ["feeder-a-fault", "feeder-a-vi"]
  nonSensorSignals: ["FDR-301 MV Collector Feeder Tripped — Inspect Before Reclose"]
remoteResetClears: true
requiresPhysicalDispatch: false
escalationChainsTo: []
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-005"
---

# Wrench: MV Collector Feeder IED Spurious Protection Trip

## 1. Summary & Operational Realism
An external switching transient or bird/squirrel momentary arc on an overhead 34.5 kV collector span trips a single MV Feeder IED (`feeder-X-ied`), opening the breaker and taking all 3–6 turbines on that collector feeder offline at once (`LOSS_OF_GRID`). Checking feeder fault-passage telemetry (`feeder-X-fault` shows transient cleared, zero locked ground fault) lets the operator safely reset the relay and reclose the feeder breaker remotely—restoring 18+ MW in minutes!

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** `Facility → feeder-X → feeder-X-ied → feeder-X-fault, feeder-X-vi`.
- **Map Modifiers:** Elevated during stormy/lightning climates (`severeStormRisk`).

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** One MV collector feeder breaker snaps `OPEN` in `PlantGridDiagramRenderer` & `BessGridControlWindow`; all turbines on that feeder drop to `STANDBY`/`FAULTED (LOSS_OF_GRID)`; fault-passage indicator logs momentary transient (`CLEARED`).
- **Alarms Emitted:** `FDR-301` (MV Collector Feeder Protection Trip — Transient Over-Current, `CRITICAL`).

## 4. Operator Remediation Path
- **Quick / Remote Action:** Verify no permanent ground fault or active Electrical LOTO on `FDR-00X`, **Close Feeder Breaker** remotely (`85%` holds cleanly on first reclose!), and restart/resync the feeder's turbines.
- **Physical Dispatch (If Persistent):** If breaker immediately re-trips (`15%` real blown surge arrester / cable fault), apply Electrical LOTO to `FDR-00X` and dispatch `ec-hv-electrical-contractor` (`\$18.5k`).

## 5. Escalation & Event Chaining
Repeatedly slamming a genuinely faulted feeder closed without LOTO/contractor repair damages breaker contacts (`+\$12k` extra repair).

## 6. Determinism & Verification Checklist
- Seeded transient vs. hard-fault roll (`85% / 15%`) in `PlantBessGridEngine`; respects dynamic `feeder-a..h` roster (`BL-041`).
