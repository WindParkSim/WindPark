---
specType: WRENCH
wrenchId: "cooling-fan-contactor-chatter"
displayName: "Generator / Converter Cooling Fan Contactor Chatter"
category: "MECHANICAL_ELECTRICAL"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
stressWeight: 0.9
cooldownGameDays: 6
trigger:
  triggerKind: "RANDOM_AMBIENT"
  baseDailyProbability: 0.05
  mapModifierKey: "heatWaveRisk"
  conditionSummary: "Worn auxiliary fan starter relay drops one of two redundant nacelle cooling fans."
targetSelection: "RANDOM_ACTIVE_TURBINE"
otHierarchyMapping:
  tier2HostTarget: "t-XXX"
  tier3Controller: "{uid}-io-generator"
  tier4SensorsAffected: ["{uid}-cool-flow", "{uid}-gen-stator-temp"]
  nonSensorSignals: []
remoteResetClears: true
requiresPhysicalDispatch: false
escalationChainsTo: []
engineReadiness: "PARTIAL_SHIPPED"
backlogDependencies:
  - "BL-032"
  - "BL-040"
---

# Wrench: Generator / Converter Cooling Fan Contactor Chatter

## 1. Summary & Operational Realism
One of a turbine's redundant cooling blowers drops out due to a chattering starter contactor, cutting cooling loop flow from `100%` to `55%` (`BL-032`/`BL-040`). In cool weather the unit barely notices—but during a hot afternoon or high-wind full output, stator and converter temps climb steadily toward soft thermal derating unless the operator resets the relay or schedules `pw-generator-service`!

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** `Facility → t-XXX → {uid}-io-generator → {uid}-cool-flow, {uid}-gen-stator-temp`.
- **Map Modifiers:** Scaled by `heatWaveRisk` (highest on Nevada and California).

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** `{uid}-cool-flow` drops from `100%` to `~55%`; stator/converter temps run `+10–16°C` hotter under full load.
- **Alarms Emitted:** `COOL-202` (Generator/Converter Cooling Fan Stage-1 Fault — Reduced Cooling Margin, `WARNING`).

## 4. Operator Remediation Path
- **Quick / Remote Action:** **Reboot PLC** resets tripped overload relay `50%` of the time; proactively capping unit at `80%` derate prevents over-temp trip until serviced.
- **Physical Dispatch (If Persistent):** Park + LOTO and dispatch `pw-generator-service` (`\$7.8k`).

## 5. Escalation & Event Chaining
Ignoring reduced cooling during an `extreme-heat-dome` triggers `THERM-401` forced over-temperature trip and accelerates stator winding insulation aging.

## 6. Determinism & Verification Checklist
- Deterministic cooling capacity reduction in `TurbineSubsystemsEngine`; restored to `100%` on `pw-generator-service` completion.
