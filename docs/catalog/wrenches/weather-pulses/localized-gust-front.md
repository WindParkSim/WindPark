---
specType: WRENCH
wrenchId: "localized-gust-front"
displayName: "Brief High-Wind Gust Front & Crane Lift Pause"
category: "WEATHER_PULSES"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
stressWeight: 1.0
cooldownGameDays: 3
trigger:
  triggerKind: "RANDOM_AMBIENT"
  baseDailyProbability: 0.09
  mapModifierKey: "windShearTurbulenceRisk"
  conditionSummary: "Short 25–50 minute gust surge (+7 to +11 m/s above baseline) crossing crane safety limit (12 m/s) or turbine cut-out (25 m/s)."
targetSelection: "SITE_WIDE"
otHierarchyMapping:
  tier2HostTarget: "met-mast-01"
  tier3Controller: "MET-001-RTU"
  tier4SensorsAffected: ["site-wind-anem-01", "site-lidar-shear-01"]
  nonSensorSignals: ["WX-105 Localized Gust Front — Heavy Crane & Rope-Access Weather Hold"]
remoteResetClears: false
requiresPhysicalDispatch: false
escalationChainsTo:
  - "canyon-microburst-shear"
  - "haboob-dust-storm"
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-011"
---

# Wrench: Brief High-Wind Gust Front & Crane Lift Pause

## 1. Summary & Operational Realism
An unscheduled 25–50 minute gust front sweeps across the site, spiking winds `+7–11 m/s`. If wind pushes past `8–12 m/s`, active drone inspections, rope-access blade repairs, and heavy crane lifts pause briefly into weather standby; if wind crosses `25 m/s`, units enter `HIGH_WIND_WARN` / `HIGH_WIND_CUT_OUT` (giving BESS a quick frequency-smoothing workout!).

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** `Facility → met-mast-01 → met-rtu-01 → site-wind-anem-01`.
- **Map Modifiers:** Scaled by `windShearTurbulenceRisk` (frequent on Colorado & Utah; milder on steady Virginia Offshore).

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** Wind speed chart jumps sharply; export MW climbs to rated cap (or drops on `HIGH_WIND_CUT_OUT`); `CraneMobilizationAllowed` toggles `false` temporarily.
- **Alarms Emitted:** `WX-105` (Gust Front Advisory, `INFO`/`WARNING`) + `HIGH_WIND_WARN` on turbines if `> 22 m/s`.

## 4. Operator Remediation Path
- **Quick / Remote Action:** Switch units off *Aggressive Over-Boost* into `High-Wind Load Shed` if gusts approach cut-out; let BESS `AUTO_PLANT_BALANCE` absorb ramp swings.
- **Physical Dispatch:** None (paused outdoor lifts resume automatically when gusts subside).

## 5. Escalation & Event Chaining
On Utah/Colorado, carries a `10%` roll to intensify into **`canyon-microburst-shear`**; on Nevada/Utah dry afternoons, carries a `10%` roll to kick up **`haboob-dust-storm`**.

## 6. Determinism & Verification Checklist
- Seeded gust envelope in `WeatherSiteEngine`; deterministic weather-gate check in `WorkFleetEmergencyEngine`.
