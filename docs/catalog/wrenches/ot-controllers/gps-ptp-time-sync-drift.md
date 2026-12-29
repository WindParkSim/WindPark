---
specType: WRENCH
wrenchId: "gps-ptp-time-sync-drift"
displayName: "GPS / PTP Grandmaster Clock Holdover Drift"
category: "OT_CONTROLLERS"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
stressWeight: 0.8
cooldownGameDays: 14
trigger:
  triggerKind: "RANDOM_AMBIENT"
  baseDailyProbability: 0.025
  mapModifierKey: "severeStormRisk"
  conditionSummary: "GPS antenna storm obstruction or oscillator drift drops plant PTP grandmaster clock into free-running holdover."
targetSelection: "BESS_OR_SUBSTATION"
otHierarchyMapping:
  tier2HostTarget: "substation-main"
  tier3Controller: "SUB-001-RTU-AUX"
  tier4SensorsAffected: ["sub-gps-ptp-sync"]
  nonSensorSignals: ["SYS-208 Plant PTP Grandmaster Time-Sync Holdover"]
remoteResetClears: true
requiresPhysicalDispatch: false
escalationChainsTo: []
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-040"
---

# Wrench: GPS / PTP Grandmaster Clock Holdover Drift

## 1. Summary & Operational Realism
Real utility wind farms rely on a GPS/IEEE-1588 PTP Grandmaster Clock (`sub-gps-ptp-sync`, shipped in `BL-040` Phase 1) to timestamp Sequence-of-Events (SOE) fault logs and synchronize ANSI 25 synchroscopes across feeders. When an antenna glaze, storm interference, or oscillator glitch drops the clock into holdover (`> 500 µs` drift), generation continues normally, but SOE alarm correlation degrades and POI synchroscope accuracy warns until resynced!

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** `Facility → substation-main → sub-rtu-aux → sub-gps-ptp-sync`.
- **Map Modifiers:** Slightly higher during severe storms/icing (`severeStormRisk` / `icingRisk`).

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** `sub-gps-ptp-sync` shifts from `LOCKED (< 1 µs)` to `HOLDOVER (> 1,200 µs)` (`DEGRADED`) in `WP-TAB-SENSORS`.
- **Alarms Emitted:** `SYS-208` (GPS/PTP Grandmaster Time-Sync Holdover Drift, `WARNING`).

## 4. Operator Remediation Path
- **Quick / Remote Action:** Click **Reboot Sensor** on `sub-gps-ptp-sync` (`70%` satellite re-acquisition recovery).
- **Physical Dispatch (If Persistent):** Dispatch `pw-sensor-service` (`\$3.2k`) to inspect/replace rooftop GPS antenna & coaxial surge arrestor.

## 5. Escalation & Event Chaining
If ignored during a blackout recovery (`BL-005`), drifted PTP timing widens synchroscope lock delay during POI re-closing.

## 6. Determinism & Verification Checklist
- Uses shipped `sub-gps-ptp-sync` sensor (`BL-040` Phase 1); zero Chaos leaks.
