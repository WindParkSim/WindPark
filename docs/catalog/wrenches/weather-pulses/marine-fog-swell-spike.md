---
specType: WRENCH
wrenchId: "marine-fog-swell-spike"
displayName: "Atlantic Marine Sea-Fog & Groundswell Spike"
category: "WEATHER_PULSES"
scope: "OFFSHORE_ONLY"
eligibleMaps:
  - "virginia-atlantic-offshore"
stressWeight: 1.1
cooldownGameDays: 4
trigger:
  triggerKind: "RANDOM_AMBIENT"
  baseDailyProbability: 0.09
  mapModifierKey: "hurricaneNoreasterRisk"
  conditionSummary: "Distant offshore swell pushes wave height to 1.9–2.6 m alongside coastal sea fog for 6–14 hours while winds stay nominal."
targetSelection: "SITE_WIDE"
otHierarchyMapping:
  tier2HostTarget: "metocean-buoy-01"
  tier3Controller: "MET-001-RTU"
  tier4SensorsAffected: ["site-wave-hs-01", "site-wind-anem-01"]
  nonSensorSignals: ["MAR-201 Groundswell > 1.8m & Marine Fog — CTV Transfers Suspended"]
remoteResetClears: false
requiresPhysicalDispatch: false
escalationChainsTo:
  - "atlantic-noreaster-cyclone"
engineReadiness: "SHIPPED_READY"
backlogDependencies: []
---

# Wrench: Atlantic Marine Sea-Fog & Groundswell Spike

## 1. Summary & Operational Realism
The signature everyday marine wrinkle of `virginia-atlantic-offshore`: even on a sunny day with perfect `10 m/s` turbine winds, a distant Atlantic low sends `2.0–2.6 m` groundswells rolling through the lease block for 6–14 hours—**temporarily suspending Crew Transfer Vessel (CTV) boat landings and putting Jack-Up Vessels on weather standby** while turbines keep happily cranking out full 10 MW power!

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** `Facility → metocean-buoy-01 → met-rtu-01 → site-wave-hs-01`.
- **Map Modifiers:** Strictly `virginia-atlantic-offshore` (`OFFSHORE_ONLY`).

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** `site-wave-hs-01` climbs above `1.8 m` (`CTV_ACCESS_DENIED`); sea fog briefly restricts helicopter visual approaches; generation continues undisturbed.
- **Alarms Emitted:** `MAR-201` (Elevated Atlantic Swell / Marine Fog — CTV Access On Hold, `WARNING`).

## 4. Operator Remediation Path
- **Quick / Remote Action:** Use remote SCADA diagnostics & PLC reboots during the swell window; reschedule non-urgent CTV dispatches once `site-wave-hs-01` dips back `<= 1.8 m`.
- **Physical Dispatch:** None (paused vessel transfers resume automatically).

## 5. Escalation & Event Chaining
Carries a `12%` seasonal roll during late-summer/winter months to deepen into **`atlantic-noreaster-cyclone`**.

## 6. Determinism & Verification Checklist
- Seeded swell wave-height curve in `WeatherSiteEngine` gated strictly on `siteAccessMode == OFFSHORE`.
