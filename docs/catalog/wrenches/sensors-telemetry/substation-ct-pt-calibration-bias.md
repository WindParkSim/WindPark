---
specType: WRENCH
wrenchId: "substation-ct-pt-calibration-bias"
displayName: "Substation Metering CT/PT Revenue Calibration Bias"
category: "SENSORS_TELEMETRY"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
stressWeight: 1.0
cooldownGameDays: 14
trigger:
  triggerKind: "RANDOM_AMBIENT"
  baseDailyProbability: 0.03
  mapModifierKey: "legacyAgingWearRisk"
  conditionSummary: "Substation revenue current/potential transformer drifts -4% to -8% low, quietly under-billing exported MWh."
targetSelection: "BESS_OR_SUBSTATION"
otHierarchyMapping:
  tier2HostTarget: "substation-main"
  tier3Controller: "SUB-001-IED-POI"
  tier4SensorsAffected: ["SUB-001-POI-SYNC"]
  nonSensorSignals: []
remoteResetClears: false
requiresPhysicalDispatch: true
escalationChainsTo: []
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-040"
---

# Wrench: Substation Metering CT/PT Revenue Calibration Bias

## 1. Summary & Operational Realism
An instrumentation drift in the 138 kV Point of Interconnection (POI) Current/Potential Transformer metering circuit quietly under-reports net exported MW by `-4%` to `-8%` relative to the sum of individual feeder/turbine generation. Observant operators spot the discrepancy between total turbine MW and metered POI export (or notice the `SUB-208` Metering Imbalance advisory) and recalibrate before bleeding thousands in unbilled revenue!

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** `Facility → substation-main → sub-ied-poi → sub-poi-sync` (POI revenue metering channel).
- **Map Modifiers:** Scaled by `legacyAgingWearRisk`.

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** Sum of feeder MW exceeds metered POI export MW by `4–8%` beyond normal ~1.5% transformer losses; Financial Ledger shows lower realized revenue per MWh.
- **Alarms Emitted:** `SUB-208` (POI Revenue Metering Sum-Check Deviation, `WARNING`).

## 4. Operator Remediation Path
- **Quick / Remote Action:** Remote reboot does NOT clear physical CT/PT ratio drift.
- **Physical Dispatch:** During a low-wind window, apply Electrical LOTO to `SUB-001` and dispatch `pw-sensor-service` (`\$3.2k`) to recalibrate the metering transducer.

## 5. Escalation & Event Chaining
Zero safety hazard—pure silent financial bleed (`-4%` to `-8%` of total park revenue) every hour it remains uncalibrated!

## 6. Determinism & Verification Checklist
- Deterministic bias factor applied strictly to revenue metering calculation in `PlantBessGridEngine`; restored to `0.0` on `pw-sensor-service` completion.
