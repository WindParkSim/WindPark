---
specType: WRENCH
wrenchId: "unauthorized-drone-flyover"
displayName: "Unauthorized Hobbyist Drone Flyover Near Rotor Plane"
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
stressWeight: 0.8
cooldownGameDays: 12
trigger:
  triggerKind: "RANDOM_AMBIENT"
  baseDailyProbability: 0.03
  mapModifierKey: "trespassSecurityRisk"
  conditionSummary: "Clear daylight weekend/afternoon weather (windSpeedMps < 10); hobbyist flies consumer drone over perimeter near spinning blades."
targetSelection: "PERIMETER_ZONE"
otHierarchyMapping:
  tier2HostTarget: "fence-west"
  tier3Controller: "FNC-001-PIDS-PNL"
  tier4SensorsAffected: ["fence-west-radar", "site-avian-radar-01"]
  nonSensorSignals: ["SEC-210 Field Sighting: Unauthorized Consumer Drone Circling Outer Turbine"]
remoteResetClears: true
requiresPhysicalDispatch: false
escalationChainsTo: []
engineReadiness: "SHIPPED_READY"
backlogDependencies: []
---

# Wrench: Unauthorized Hobbyist Drone Flyover Near Rotor Plane

## 1. Summary & Operational Realism
An increasingly common real-world utility wind annoyance: a hobbyist parked outside the highway fence flies a consumer quadcopter over the wind farm for aerial video—tripping perimeter radar (`fence-*-radar`) and avian radar (`site-avian-radar-01`) without ever crossing the fence on foot! Usually the drone leaves after 15 minutes with zero harm (a quick `pw-security-patrol` sends them packing), though there's a rare `10%` chance a reckless pilot clips a spinning blade tip (minor `+\$4k` drone inspection check & `SEC-210` police incident log!).

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** `Facility → fence-west` (or `avian-radar-pad`) → `pids-panel-west` (`site-wildlife-rtu`) → `fence-west-radar`, `site-avian-radar-01`.
- **Map Modifiers:** Scaled by `trespassSecurityRisk` (most frequent on California, Utah scenic overlooks, and Colorado). Disabled offshore.

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** Fast aerial return on perimeter radar + avian radar while fence PIDS and ground seismic sensors remain completely quiet.
- **Alarms Emitted:** `SEC-204` (Low-Altitude Aerial Radar Target — Possible Unauthorized Drone, `WARNING`) + optional `SEC-210` crew visual confirmation.

## 4. Operator Remediation Path
- **Quick / Remote Action:** Optional brief park of nearest turbine if operator wants zero blade-clip risk; otherwise acknowledge and monitor.
- **Physical Dispatch:** Dispatch free `pw-security-patrol` to locate pilot along boundary road and deter flyover (cleanly ends wrench early).

## 5. Escalation & Event Chaining
`90%` departs harmlessly after 15–25 minutes; `10%` reckless blade-strike causes minor leading-edge gelcoat scuff (`+3%` hidden LEE) and logs FAA airspace intrusion notice.

## 6. Determinism & Verification Checklist
- Seeded duration & blade-clip roll via `CHAOS_ENGINE` PRNG; zero false-alarm penalty if `pw-security-patrol` used.
