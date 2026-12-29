---
specType: WRENCH
wrenchId: "turbine-plc-watchdog-freeze"
displayName: "Turbine Main PLC Watchdog Freeze"
category: "OT_CONTROLLERS"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
stressWeight: 1.4
cooldownGameDays: 6
trigger:
  triggerKind: "RANDOM_AMBIENT"
  baseDailyProbability: 0.045
  mapModifierKey: "legacyAgingWearRisk"
  conditionSummary: "Firmware memory leak or transient EMI halts a turbine's Pitch or Converter PLC watchdog timer."
targetSelection: "RANDOM_ACTIVE_TURBINE"
otHierarchyMapping:
  tier2HostTarget: "t-XXX"
  tier3Controller: "{uid}-plc-converter"
  tier4SensorsAffected: ["ALL_CHILD_SENSORS_COMMS_LOSS"]
  nonSensorSignals: ["SYS-301 Tier-3 PLC Watchdog Fault"]
remoteResetClears: true
requiresPhysicalDispatch: false
escalationChainsTo: []
engineReadiness: "SHIPPED_READY"
backlogDependencies: []
playtestProcedures:
  - procedureId: "turbine-plc-freeze-comms-loss-and-reboot"
    description: "Trigger turbine PLC watchdog freeze on TUR-001, verify controller fault and COMMS_LOSS cascade, and issue controller reboot."
    setup:
      mapId: "nebraska-great-plains"
      seed: 14404
      minutesPerTick: 1
      initialWindMps: 9.5
    steps:
      - kind: "TRIGGER_SELF"
        targetEntityId: "TUR-001"
        immediate: true
      - kind: "RUN_TICKS"
        ticks: 2
      - kind: "ASSERT"
        path: "turbine[0].plcHeartbeatOk"
        op: "EQ"
        value: false
      - kind: "ASSERT"
        path: "turbine[0].commsLossSensorCount"
        op: "GTE"
        value: 1
      - kind: "COMMAND"
        commandType: "REBOOT_TURBINE_CONTROLLER"
        targetEngine: "TURBINE_SUBSYSTEMS"
        targetEntityId: "TUR-001"
      - kind: "RUN_UNTIL"
        alarmCode: "PLC-101"
        alarmEverSeen: true
        maxTicks: 15
      - kind: "ASSERT"
        path: "turbine[0].plcHeartbeatOk"
        op: "EQ"
        value: true
      - kind: "ASSERT"
        path: "work.hasPendingFine"
        op: "EQ"
        value: false
---

# Wrench: Turbine Main PLC Watchdog Freeze

## 1. Summary & Operational Realism
An industrial PLC inside a wind turbine freezes its real-time scan cycle and trips its hardware watchdog (`SupervisionHealthState.WATCHDOG_FAULT`). The turbine safely coasts to a fail-safe `FAULTED` stop and every Tier-4 sensor wired to that PLC immediately cascades to `COMMS_LOSS` in SCADA. Usually a remote **Reboot PLC** clears the hang cleanly—unless a failing power-supply board requires physical `pw-converter-electrical-repair`!

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** `Facility → t-XXX → {uid}-plc-converter` (or `{uid}-plc-pitch`) → **all child Tier-4 sensors cascade to `COMMS_LOSS`** per `.agents/rules/ot-scada-hierarchy.md`.
- **Map Modifiers:** Scaled by `legacyAgingWearRisk` (elevated on California's older PLCs).

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** In `TurbineDetailWindow`, the inline controller badge flips red `[t-XXX-plc-converter • WATCHDOG_FAULT]`; turbine halts generation; all child sensors show `COMMS LOSS` in `WP-TAB-SENSORS`.
- **Alarms Emitted:** `SYS-301` (Turbine PLC Watchdog Fault — Unit Safe-Stopped, `CRITICAL`, non-silenciable core OT alarm).

## 4. Operator Remediation Path
- **Quick / Remote Action:** Click **Reboot PLC** (`REBOOT_CONTROLLER`) in `TurbineDetailWindow` — realistic multi-tick reboot sequence recovers cleanly **`80%`** of the time, followed by **Restart Unit**.
- **Physical Dispatch (If Persistent):** If PLC fails to hold healthy after remote reboot (`20%` bad power rail/CPU card), Park + LOTO and dispatch `pw-converter-electrical-repair` (`\$12k`).

## 5. Escalation & Event Chaining
Zero fire/mechanical cascade (fail-safe stop), but turbine generates `0 MW` until rebooted or repaired.

## 6. Determinism & Verification Checklist
- Strictly enforces `.agents/rules/ot-scada-hierarchy.md` controller-down `COMMS_LOSS` cascade & non-silenciable `SYS-*` alarm boundary.
