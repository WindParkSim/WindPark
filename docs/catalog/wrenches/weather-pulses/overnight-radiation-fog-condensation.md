---
specType: WRENCH
wrenchId: "overnight-radiation-fog-condensation"
displayName: "Overnight Radiation Fog & Nacelle Condensation"
category: "WEATHER_PULSES"
scope: "ONSHORE_ONLY"
eligibleMaps:
  - "nebraska-great-plains"
  - "michigan-upper-peninsula"
  - "california-coastal-basin"
  - "colorado-front-range"
stressWeight: 0.7
cooldownGameDays: 6
trigger:
  triggerKind: "WEATHER_CONDITION"
  baseDailyProbability: 0.06
  mapModifierKey: "NONE"
  conditionSummary: "Calm overnight cooling (01:00..07:00, windSpeedMps < 6) creates dense radiation fog & nacelle dew condensation."
targetSelection: "SITE_WIDE"
otHierarchyMapping:
  tier2HostTarget: "met-mast-01"
  tier3Controller: "MET-001-RTU"
  tier4SensorsAffected: ["MET-001-TEMP", "{uid}-MOIST-PRB"]
  nonSensorSignals: ["WX-106 Dense Fog — Drone & Helicopter Visibility Hold"]
remoteResetClears: false
requiresPhysicalDispatch: false
escalationChainsTo:
  - "rime-icing-rotor-imbalance"
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-026"
  - "BL-027"
---

# Wrench: Overnight Radiation Fog & Nacelle Condensation

## 1. Summary & Operational Realism
Calm, clear nights cool below dew point, blanketing coastal valleys (California), lakeshores (Michigan), and plains (Nebraska) in thick morning fog for 3–6 hours. Visibility holds ground aerial drones (`ec-blade-drone-inspect`) and rescue helicopters briefly, cold fog below `0°C` seeds subtle rime frost on blades (`BL-026`), and warm electrical cabinets with dead anti-condensation heaters log brief moisture advisories!

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** `Facility → met-mast-01 → met-rtu-01 → site-temp-01` + `{uid}-mois-01` on damp nacelles.
- **Map Modifiers:** Highest on California coastal marine layer (`1.6×`) and Michigan lakeshore (`1.5×`); disabled in arid Nevada/Utah and offshore (uses `marine-fog-swell-spike`).

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** Low overnight wind; brief `WX-106` dense fog visibility hold; if ambient `<= 0°C`, light blade rime starts forming on unheated units.
- **Alarms Emitted:** `WX-106` (Dense Morning Fog — Drone/Helicopter Hold, `INFO`).

## 4. Operator Remediation Path
- **Quick / Remote Action:** Enable blade heaters (`AUTO`) if ambient `<= 0°C`; wait for morning sun to burn fog off before launching drone blade inspections.
- **Physical Dispatch:** None (unless an anti-condensation nacelle heater failed).

## 5. Escalation & Event Chaining
When overnight fog forms at `<= 0°C` on unheated blades (Michigan/Colorado/Nebraska), carries a `15%` chance to seed **`rime-icing-rotor-imbalance`**.

## 6. Determinism & Verification Checklist
- Seeded diurnal fog window in `WeatherSiteEngine`; deterministic drone/helicopter visibility gate in `WorkFleetEmergencyEngine`.
