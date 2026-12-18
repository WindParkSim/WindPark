---
specType: WRENCH
wrenchId: "converter-igbt-gate-transient"
displayName: "Power Converter IGBT Gate-Driver Transient Trip"
category: "MECHANICAL_ELECTRICAL"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
stressWeight: 1.1
cooldownGameDays: 5
trigger:
  triggerKind: "RANDOM_AMBIENT"
  baseDailyProbability: 0.06
  mapModifierKey: "heatWaveRisk"
  conditionSummary: "Grid harmonic blip or high converter cabinet temp trips IGBT gate-driver over-current protection."
targetSelection: "RANDOM_ACTIVE_TURBINE"
otHierarchyMapping:
  tier2HostTarget: "t-XXX"
  tier3Controller: "{uid}-plc-converter"
  tier4SensorsAffected: ["{uid}-conv-temp", "{uid}-dc-link-v"]
  nonSensorSignals: []
remoteResetClears: true
requiresPhysicalDispatch: false
escalationChainsTo: []
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-040"
---

# Wrench: Power Converter IGBT Gate-Driver Transient Trip

## 1. Summary & Operational Realism
Insulated-Gate Bipolar Transistors (IGBTs) inside the turbine's back-to-back AC/DC–DC/AC power converter are among the most sensitive high-power electronics on site. A passing grid voltage dip or hot afternoon cabinet temperature can trigger a fast protective IGBT gate-driver trip (`CONV-301`)—usually cleared cleanly with a remote **Reboot PLC + Restart Unit**, though ~25% of trips indicate a genuinely degraded IGBT module needing `pw-converter-electrical-repair`!

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** `Facility → t-XXX → {uid}-plc-converter → {uid}-conv-temp, {uid}-dc-link-v`.
- **Map Modifiers:** Scaled by `heatWaveRisk` (higher on Nevada & California afternoons).

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** Turbine instantaneously disconnects from feeder (`FAULTED`), DC-link voltage spikes briefly then discharges; converter temp elevated if cooling-related.
- **Alarms Emitted:** `CONV-301` (Power Converter IGBT Gate-Driver Fault, `CRITICAL`).

## 4. Operator Remediation Path
- **Quick / Remote Action:** Trigger **Restart Unit / Reboot PLC** — holds cleanly **`75%`** of the time on transient grid blips.
- **Physical Dispatch (If Persistent):** If unit re-trips within 30 minutes (`25%` failing IGBT pack), Park + LOTO and dispatch `pw-converter-electrical-repair` (`\$12k`).

## 5. Escalation & Event Chaining
No fire risk (fast electronic crowbar protection), purely lost MWh until reset or repaired.

## 6. Determinism & Verification Checklist
- Seeded transient vs. failed-IGBT roll in `TurbineSubsystemsEngine` (`converter-electrical` submodule).
