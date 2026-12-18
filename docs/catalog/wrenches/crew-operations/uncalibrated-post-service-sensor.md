---
specType: WRENCH
wrenchId: "uncalibrated-post-service-sensor"
displayName: "Post-Service Uncalibrated Sensor Zero-Offset Slip"
category: "CREW_OPERATIONS"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
stressWeight: 0.9
cooldownGameDays: 6
trigger:
  triggerKind: "CREW_FATIGUE_ROLL"
  baseDailyProbability: 0.0
  mapModifierKey: "NONE"
  conditionSummary: "Strictly 0% when crew stamina > 20%; follows BL-044 curve (2%..25%) on pw-sensor-service or pw-cms-sensor-calibration completion."
targetSelection: "COMPLETING_WORK_ORDER"
otHierarchyMapping:
  tier2HostTarget: "t-XXX"
  tier3Controller: "{uid}-rtu-cms"
  tier4SensorsAffected: ["{uid}-vib-main"]
  nonSensorSignals: ["Qualitative Follow-Up Tech Note (Zero-Point Calibration Omitted)"]
remoteResetClears: true
requiresPhysicalDispatch: false
escalationChainsTo: []
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-006"
  - "BL-044"
---

# Wrench: Post-Service Uncalibrated Sensor Zero-Offset Slip

## 1. Summary & Operational Realism
Implements `LatentMaintenanceDefectType.UNCALIBRATED_SENSOR` (`BL-006`/`BL-044`): an exhausted technician finishing a sensor replacement (`<= 20%` stamina) skips the final software zero-offset verification step. Hours later when the turbine ramps up, the freshly serviced sensor throws a calibration drift warning (`SENS-206`)—sometimes recoverable via remote **Reboot Sensor** auto-zero (`50%`), otherwise requiring a quick rested follow-up `pw-sensor-service`.

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** Inherits exact Tier-2/Tier-3/Tier-4 chain of the recently serviced sensor.
- **Map Modifiers:** Universal across all 7 maps (0% risk whenever crew stamina `> 20%`).

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** Newly serviced sensor shows clean steady bias offset as soon as asset loads above `50%` rated output (`DEGRADED`).
- **Alarms Emitted:** `SENS-206` (Post-Maintenance Sensor Zero-Offset Calibration Deviation, `WARNING`).

## 4. Operator Remediation Path
- **Quick / Remote Action:** Click **Reboot Sensor** (`50%` auto-zero firmware recovery).
- **Physical Dispatch (If Persistent):** Dispatch a rested `pw-sensor-service` crew (`\$3.2k`) to run full calibration check.

## 5. Escalation & Event Chaining
Biased telemetry can mask real wear or trigger premature nuisance warnings until zeroed.

## 6. Determinism & Verification Checklist
- Seeded strictly via `WORK_FLEET_EMERGENCY` / `CHAOS_ENGINE` substreams following exact `BL-044` stamina curve (`0%` above `20%` stamina).
