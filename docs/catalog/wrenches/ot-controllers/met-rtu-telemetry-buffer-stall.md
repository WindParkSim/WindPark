---
specType: WRENCH
wrenchId: "met-rtu-telemetry-buffer-stall"
displayName: "Met Mast RTU Telemetry Buffer Stall"
category: "OT_CONTROLLERS"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
stressWeight: 0.9
cooldownGameDays: 8
trigger:
  triggerKind: "RANDOM_AMBIENT"
  baseDailyProbability: 0.045
  mapModifierKey: "severeStormRisk"
  conditionSummary: "Transient polling contention stalls the Met Mast RTU telemetry buffer, queuing frames until flushed or rebooted."
targetSelection: "SITE_WIDE"
otHierarchyMapping:
  tier2HostTarget: "MET-001"
  tier3Controller: "MET-001-RTU"
  tier4SensorsAffected: ["ALL_CHILD_SENSORS_DEGRADED"]
  nonSensorSignals: ["SYS-214 Met Mast RTU Telemetry Buffer Stalled"]
remoteResetClears: true
requiresPhysicalDispatch: false
escalationChainsTo: []
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-153"
---

# Wrench: Met Mast RTU Telemetry Buffer Stall

## 1. Summary & Operational Realism
Storm static or serial/IP polling contention stalls the Met Mast RTU (`MET-001-RTU`) transmit buffer. Frames accumulate in the local queue and polling success drops sharply, placing the RTU into `DEGRADED` status until an operator executes **Force Poll / Flush Buffer** or a remote **Watchdog Reset** from `OtControllerDetailWindow`.

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** `Facility -> MET-001 -> MET-001-RTU -> ALL_CHILD_SENSORS_DEGRADED` (wind speed, direction, ambient temperature, precipitation, and icing telemetry).
- **Map Modifiers:** Scaled by `severeStormRisk`.

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** `MET-001-RTU` switches to `DEGRADED` in `OtControllersWindow` and `OtControllerDetailWindow`, showing elevated buffered frame count and reduced poll success percentage.
- **Alarms Emitted:** `SYS-214` (Met Mast RTU telemetry buffer stalled, `WARNING`, non-silenciable).

## 4. Operator Remediation Path
- **Quick / Remote Action:** Open `MET-001-RTU` in `OtControllerDetailWindow` and run **Force Poll / Flush Buffer** (recovers immediately with zero blind window) or **Watchdog Reset / Reboot**.
- **Physical Dispatch (If Persistent):** Dispatch `pw-ot-controller-test` (`\$450`, no LOTO required on `MET-001-RTU`) or `pw-ot-controller-service` if hardware damage is suspected.

## 5. Escalation & Event Chaining
Non-tripping telemetry degradation. Wind generation continues uninterrupted, but delayed meteorological updates degrade operator situational awareness during incoming fronts.

## 6. Determinism & Verification Checklist
- Seeded PRNG ownership in `ChaosEngine`; handled by `WeatherSiteEngine` on `INTERNAL_WRENCH_EFFECT` with `e.Tick == input.Tick - 1`; zero Chaos Visibility Firewall leakage.
