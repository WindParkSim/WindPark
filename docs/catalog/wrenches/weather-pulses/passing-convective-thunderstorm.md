---
specType: WRENCH
wrenchId: "passing-convective-thunderstorm"
displayName: "Passing Convective Thunderstorm Cell"
category: "WEATHER_PULSES"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
stressWeight: 1.5
cooldownGameDays: 4
trigger:
  triggerKind: "WEATHER_CONDITION"
  baseDailyProbability: 0.08
  mapModifierKey: "severeStormRisk"
  conditionSummary: "Warm-season afternoon/evening convective cell sweeps across the site for 35–75 minutes."
targetSelection: "SITE_WIDE"
otHierarchyMapping:
  tier2HostTarget: "met-mast-01"
  tier3Controller: "MET-001-RTU"
  tier4SensorsAffected: ["site-precip-01", "site-wind-anem-01", "{uid}-lps-cnt"]
  nonSensorSignals: ["WX-201 Passing Thunderstorm Cell — Lightning & Crane Standby Active"]
remoteResetClears: false
requiresPhysicalDispatch: false
escalationChainsTo:
  - "brush-wildfire-front"
  - "derecho-squall-line"
  - "canyon-flash-flood-washout"
  - "rain-nacelle-seal-ground-fault"
  - "blade-delamination-propagation"
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-029"
---

# Wrench: Passing Convective Thunderstorm Cell

## 1. Summary & Operational Realism
A classic 35–75 minute summer thunderstorm rolls over the wind farm with heavy rain (`10–22 mm/h`), gusty outflow winds (`16–23 m/s`), and **1–3 direct turbine lightning strike rolls (`BL-029`)**. Most of the time turbines ride right through while cranes pause briefly—but this everyday weather wrench is one of WindPark's most organic **Event Catalysts**, capable of triggering wet-seal ground faults, dry-lightning wildfires, canyon flash floods, or blade LPS degradation!

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** `Facility → met-mast-01 → met-rtu-01 → site-precip-01, site-wind-anem-01` plus turbine `{uid}-lps-cnt` lightning counters.
- **Map Modifiers:** Scaled by `severeStormRisk` (highest on Colorado `1.50×`, Virginia `1.45×`, Nebraska `1.35×`; rarest on Nevada `0.65×` and California `0.70×`).

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** Precipitation jumps `10–22 mm/h`; gusts surge; any direct turbine strike increments `{uid}-lps-cnt` (`LPS-101` / `LPS-201`); crane lifts pause temporarily.
- **Alarms Emitted:** `WX-201` (Active Thunderstorm Cell & Lightning Proximity, `WARNING`); `LPS-101` on struck turbines.

## 4. Operator Remediation Path
- **Quick / Remote Action:** Hold outdoor work orders / crane lifts during lightning proximity; reboot any converter that takes a transient lightning surge trip; consider an early routine inspection (`+20%`) on any turbine that absorbs repeated strikes mid-cycle (`BL-029`).
- **Physical Dispatch:** None unless lightning hits a compromised LPS or rain trips a weak nacelle seal!

## 5. Escalation & Event Chaining
Organic catalyst feeding five major Events via seeded rolls:
- `rain-nacelle-seal-ground-fault` (if any unit has weak hatch seal)
- `brush-wildfire-front` (`0.015 × wildfireRisk` lightning ignition on onshore fuel maps)
- `canyon-flash-flood-washout` (`0.22 × flashFloodRisk` in Utah/Colorado/Nevada)
- `derecho-squall-line` (`0.08 × severeStormRisk` bow-echo intensification)
- `blade-delamination-propagation` (if lightning strikes a degraded LPS receptor!)

## 6. Determinism & Verification Checklist
- Seeded cell duration, rain intensity, and per-turbine lightning hit rolls in `WeatherSiteEngine` & `TurbineSubsystemsEngine`.
