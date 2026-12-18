---
specType: WRENCH
wrenchId: "nacelle-io-module-comms-loss"
displayName: "Nacelle Environmental I/O Module Ethernet Drop"
category: "OT_CONTROLLERS"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
stressWeight: 1.1
cooldownGameDays: 5
trigger:
  triggerKind: "RANDOM_AMBIENT"
  baseDailyProbability: 0.055
  mapModifierKey: "marineCorrosionRisk"
  conditionSummary: "Corrosion or vibration loosens fiber/Ethernet transceiver on a turbine's nacelle environmental I/O module."
targetSelection: "RANDOM_ACTIVE_TURBINE"
otHierarchyMapping:
  tier2HostTarget: "t-XXX"
  tier3Controller: "{uid}-io-nacelle-env"
  tier4SensorsAffected: ["ALL_CHILD_SENSORS_COMMS_LOSS"]
  nonSensorSignals: ["SYS-205 Tier-3 I/O Module Comms Loss"]
remoteResetClears: true
requiresPhysicalDispatch: false
escalationChainsTo: []
engineReadiness: "SHIPPED_READY"
backlogDependencies: []
---

# Wrench: Nacelle Environmental I/O Module Ethernet Drop

## 1. Summary & Operational Realism
The local `{uid}-io-nacelle-env` I/O concentrator drops off the turbine Ethernet ring (`SupervisionHealthState.COMMS_LOSS`). **Crucial 4-tier OT lesson:** instead of 5 independent sensors magically failing at once, the turbine keeps spinning while its anemometer, nacelle temp, smoke detector, moisture sensor, aviation beacon, and tower door PACS all simultaneously show **`COMMS LOSS`**—telling an observant operator immediately to check the **Tier-3 I/O module** rather than dispatching 5 separate sensor jobs!

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** `Facility → t-XXX → {uid}-io-nacelle-env → ALL_CHILD_SENSORS_COMMS_LOSS` (`anem-01`, `nacelle-temp`, `smoke-01`, `mois-01`, `avia-lgt`, `door-pacs`).
- **Map Modifiers:** Amplified by salt-spray connector corrosion (`marineCorrosionRisk` on Virginia Offshore) and aging connectors on California.

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** Every sensor attached to `{uid}-io-nacelle-env` shows `COMMS LOSS` simultaneously in `WP-TAB-SENSORS`; `[t-XXX-io-nacelle-env • COMMS_LOSS]` badge glows amber/red in `TurbineDetailWindow`.
- **Alarms Emitted:** `SYS-205` (Nacelle I/O Module Communications Lost — Child Telemetry Blind, `WARNING`, non-silenciable).

## 4. Operator Remediation Path
- **Quick / Remote Action:** Trigger remote **Reboot Controller** (`REBOOT_CONTROLLER`) — recovers cleanly **`75%`** of the time.
- **Physical Dispatch (If Persistent):** Dispatch `pw-sensor-service` (`\$3.2k`, Park + LOTO on `t-XXX`) to reseat/replace the Ethernet SFP transceiver.

## 5. Escalation & Event Chaining
While `{uid}-io-nacelle-env` is blind, the turbine has no active smoke, moisture, or door-PACS telemetry—meaning an incipient nacelle fire, seal leak, or tower-door intrusion could go undetected until restored!

## 6. Determinism & Verification Checklist
- Directly verified by the 4-tier controller-down `COMMS_LOSS` cascade invariant test in `Wave1DiagnosticsAndSensorsTests`.
