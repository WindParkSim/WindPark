---
specType: WRENCH
wrenchId: "wildlife-fence-pids-false-trigger"
displayName: "Wildlife / Deer Perimeter Fence PIDS Nuisance Trigger"
category: "SECURITY_ACCESS"
scope: "ONSHORE_ONLY"
eligibleMaps:
  - "nebraska-great-plains"
  - "nevada-mojave-desert"
  - "colorado-front-range"
  - "utah-redrock-canyon"
  - "michigan-upper-peninsula"
  - "california-coastal-basin"
  - "texas-high-plains"
stressWeight: 0.5
cooldownGameDays: 3
trigger:
  triggerKind: "RANDOM_AMBIENT"
  baseDailyProbability: 0.11
  mapModifierKey: "wildlifeActivityRisk"
  conditionSummary: "Deer, elk, coyote, or tumbleweed brushes against West or East fibre-optic fence PIDS without radar/camera corroboration."
targetSelection: "PERIMETER_ZONE"
otHierarchyMapping:
  tier2HostTarget: "fence-west"
  tier3Controller: "FNC-001-PIDS-PNL"
  tier4SensorsAffected: ["fence-west-pids"]
  nonSensorSignals: []
remoteResetClears: true
requiresPhysicalDispatch: false
surfaceAlarmText: "PERIMETER FENCE PIDS VIBRATION DETECTED"
escalationChainsTo: []
engineReadiness: "SHIPPED_READY"
backlogDependencies: []
---

# Wrench: Wildlife / Deer Perimeter Fence PIDS Nuisance Trigger

## 1. Summary & Operational Realism
Already an iconic part of shipped `BL-024`: a deer, coyote, or grazing animal bumps a perimeter fibre-optic fence cable at dusk, firing a single isolated `SEC-201` `WARNING` (with zero corroborating radar track or thermal camera intrusion!). Calling 911 Police blindly on an isolated nuisance alarm risks a **municipal false-dispatch fine (`AuthorityFineDialog`)**, whereas checking sibling sensors—or dispatching a free on-site `pw-security-patrol` when unsure—keeps security sharp without wasting police resources!

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** `Facility → fence-west` (or `fence-east`) → `pids-panel-west` (`pids-panel-east`) → `fence-west-pids` (`fence-east-pids`).
- **Map Modifiers:** Scaled by `wildlifeActivityRisk` (frequent in Michigan, California, Nebraska, Colorado; rarer in Nevada; disabled offshore).

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** Single isolated PIDS sensor spikes momentarily and returns to baseline; sibling Perimeter Radar and Thermal Cameras stay completely quiet.
- **Alarms Emitted:** `SEC-201` (Perimeter Fence PIDS Vibration Detected — Single-Sensor Warning, `WARNING`, triggers 1X slowdown; per-sensor silenciable if nuisance persists).

## 4. Operator Remediation Path
- **Quick / Remote Action:** Cross-check sibling radar/seismic/thermal sensors and **Acknowledge** (avoid leaving sensor permanently silenced, which opens a `SECURITY_GAP` for real thieves!).
- **Physical Dispatch (Optional Verification):** Dispatch free `pw-security-patrol` (No LOTO, `\$0`) if uncertain—**do NOT dispatch Police (`es-police-squad`)** on an uncorroborated wildlife bump!

## 5. Escalation & Event Chaining
Zero direct damage—purely a discipline test! Leaving the sensor permanently silenced raises `copper-theft-collector-raid` and `perimeter-intrusion-sabotage-chain` probability `3×`; repeatedly calling Police incurs false-dispatch fines.

## 6. Determinism & Verification Checklist
- Already implemented & verified in `SiteSecurityCoordinator.cs` & `SecuritySensorsAndPoliceDispatchTests`.
