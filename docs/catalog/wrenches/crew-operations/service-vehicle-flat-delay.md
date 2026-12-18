---
specType: WRENCH
wrenchId: "service-vehicle-flat-delay"
displayName: "Service Truck Flat Tire / Marine CTV Minor Transit Delay"
category: "CREW_OPERATIONS"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
stressWeight: 0.4
cooldownGameDays: 7
trigger:
  triggerKind: "RANDOM_AMBIENT"
  baseDailyProbability: 0.05
  mapModifierKey: "NONE"
  conditionSummary: "Random gravel-road tire puncture (onshore) or CTV mooring line snag (offshore) adds +25–45 min transit delay to a non-emergency dispatch."
targetSelection: "COMPLETING_WORK_ORDER"
otHierarchyMapping:
  tier2HostTarget: "culvert-south"
  tier3Controller: "NONE"
  tier4SensorsAffected: []
  nonSensorSignals: ["OPS-105 Field Crew Transit Delay (+30m — Tire/Vessel Snag)"]
remoteResetClears: false
requiresPhysicalDispatch: false
escalationChainsTo: []
engineReadiness: "SHIPPED_READY"
backlogDependencies: []
---

# Wrench: Service Truck Flat Tire / Marine CTV Minor Transit Delay

## 1. Summary & Operational Realism
A tiny slice of pure real-world industrial flavor: while heading out to a routine or normal maintenance job, a Plant Workforce pickup picks up a gravel puncture on the haul road (or a Virginia Offshore CTV hits a brief harbor traffic/mooring delay), adding `+25–45` simulated minutes to that single work order's arrival ETA (`OPS-105` in Operational Log). Never hits life-safety 911 Emergency Services dispatches—just enough everyday realism to keep schedules feeling authentic and alive!

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** Non-Sensor Operational Event (no Tier-3/Tier-4 sensor involved; purely `WorkOrderRecord` transit ETA adjustment).
- **Map Modifiers:** Flat across all maps (slightly higher on rugged gravel/rock switchbacks in Colorado `1.3×` & Utah `1.3×`; swaps flavor text to CTV harbor delay on Virginia Offshore).

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** Selected non-emergency `PLANT_WORKFORCE` or `EXTERNAL_CONTRACTOR` work order ETA extends by `25–45` simulated minutes in `WorkOrderDetailWindow`.
- **Alarms Emitted:** `OPS-105` (INFO Operational Log note: *"Crew Beta reports flat tire near Central Spine; changing spare — ETA delayed +32 min."* No 1X auto-slowdown, no alarm siren).

## 4. Operator Remediation Path
- **Quick / Remote Action:** None required—crew resolves the flat/delay automatically and proceeds to site (operator can optionally re-prioritize another rested crew if urgent!).
- **Physical Dispatch:** None.

## 5. Escalation & Event Chaining
Zero escalation; never targets `EMERGENCY_SERVICES` (`911` Police/Fire/EMS/SAR) dispatches so life-safety response stays fair and reliable.

## 6. Determinism & Verification Checklist
- Seeded via `WORK_FLEET_EMERGENCY` PRNG; strictly exempts `ResourceType.EMERGENCY_SERVICES`.
