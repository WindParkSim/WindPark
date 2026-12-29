---
specType: WRENCH
wrenchId: "brief-hail-squall"
displayName: "Brief Convective Hail Squall"
category: "WEATHER_PULSES"
scope: "ONSHORE_ONLY"
eligibleMaps:
  - "nebraska-great-plains"
  - "colorado-front-range"
  - "utah-redrock-canyon"
  - "michigan-upper-peninsula"
  - "texas-high-plains"
stressWeight: 1.2
cooldownGameDays: 12
trigger:
  triggerKind: "WEATHER_CONDITION"
  baseDailyProbability: 0.03
  mapModifierKey: "severeStormRisk"
  conditionSummary: "Spring/summer convective hail shower (10–25 min) hammering spinning blade tips."
targetSelection: "SITE_WIDE"
otHierarchyMapping:
  tier2HostTarget: "met-mast-01"
  tier3Controller: "MET-001-RTU"
  tier4SensorsAffected: ["site-precip-01", "{uid}-blade-strain"]
  nonSensorSignals: ["WX-202 Hail Squall Detected — Severe Leading-Edge Tip Abrasion Risk"]
remoteResetClears: false
requiresPhysicalDispatch: false
escalationChainsTo:
  - "blade-delamination-propagation"
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-027"
---

# Wrench: Brief Convective Hail Squall

## 1. Summary & Operational Realism
Because wind turbine blade tips travel at `70–90 m/s` (`160–200 mph`), even a 15-minute pea-to-marble hail squall acts like an industrial sandblaster against fiberglass leading edges (`BL-027`)! Operators who quickly slow tip speeds (switching to `Conservative Low-Demand` or briefly parking units for 15 minutes) cut hail leading-edge erosion by **`85%`**—whereas spinning full-blast at `Aggressive Over-Boost` strips gelcoat and can seed `blade-delamination-propagation`!

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** `Facility → met-mast-01 → met-rtu-01 → site-precip-01` (impacting blade hidden LEE on spinning turbines).
- **Map Modifiers:** Scaled by `severeStormRisk` (peak on Nebraska & Colorado Hail Alley!). Excluded offshore/desert/coastal CA.

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** Sharp precipitation burst accompanied by `WX-202` Hail Advisory; acoustic noise (`acousticNoiseDba`) rises slightly on units left spinning fast through the hail.
- **Alarms Emitted:** `WX-202` (Active Hail Squall — Reduce Tip Speed / Park Recommended, `WARNING`).

## 4. Operator Remediation Path
- **Quick / Remote Action:** Immediately toggle fleet to `Conservative Low-Demand` or `High-Wind Load Shed` (or temporarily Park) for 15–25 minutes until `WX-202` clears!
- **Physical Dispatch:** Consider scheduling a preventive `ec-blade-drone-inspect` on units that spun through heavy hail unprotected.

## 5. Escalation & Event Chaining
Spinning at high RPM through hail adds `+4%–8%` hidden `LeadingEdgeErosionPct` and rolls a `15%` chance on worn blades to initiate **`blade-delamination-propagation`**.

## 6. Determinism & Verification Checklist
- Tip-speed-squared (`tipSpeed^2`) hail erosion multiplier computed deterministically in `TurbineSubsystemsEngine` (`BL-027`).
