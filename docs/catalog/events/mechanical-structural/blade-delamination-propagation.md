---
specType: EVENT
eventId: "blade-delamination-propagation"
displayName: "Subsurface Blade Composite Delamination"
category: "MECHANICAL_STRUCTURAL"
structure: "MULTI_PHASED"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
excludedMaps: []
stressWeight: 4.5
zoneScope: "turbine-unit"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 60
triggers:
  - triggerKind: "EQUIPMENT_STATE"
    sourceTag: "SEVERE_BLADE_LEE_NEGLECT"
    baseDailyProbability: 0.020
    mapModifierKey: "legacyAgingWearRisk"
    conditionSummary: "Hidden leadingEdgeErosionPct >= 60% or uninspected post-lightning blade tip damage."
  - triggerKind: "EVENT_OR_WRENCH_CHAIN"
    sourceTag: "HAIL_OR_LIGHTNING_BLADE_STRIKE"
    baseDailyProbability: 0.15
    mapModifierKey: "severeStormRisk"
    conditionSummary: "Chained from brief-hail-squall, derecho-squall-line, or lightning hit on degraded LPS."
mapWeightOverrides:
  virginia-atlantic-offshore: 1.55
  california-coastal-basin: 1.60
  utah-redrock-canyon: 1.35
chainsFrom:
  - "derecho-squall-line"
  - "brief-hail-squall"
  - "passing-convective-thunderstorm"
chainsTo: []
otHierarchyMapping:
  tier2HostTargets: ["t-XXX"]
  tier3Controllers: ["{uid}-rtu-cms", "{uid}-plc-pitch"]
  tier4Sensors: ["{uid}-blade-strain", "{uid}-vib-main", "{uid}-lps-cnt"]
  nonSensorOperationalSignals: ["Drone Optical/Thermal Inspection Qualitative Report", "Acoustic Noise (dBA) Drift"]
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-027"
  - "BL-029"
  - "BL-011"
---

# Event: Subsurface Blade Composite Delamination

## 1. Operational Summary & Gameplay Purpose
Hidden beneath a turbine's fiberglass gelcoat (`BL-022`/`BL-027`), rain/hail/sand leading-edge erosion or a compromised lightning strike initiates subsurface composite delamination. Exact delamination severity is **invisible on raw SCADA**—operators notice `-4%` to `-8%` power-curve drag, rising `BL-025` acoustic noise (`+3–6 dBA`), and subtle blade-root strain asymmetry. Ordering an affordable **Drone Optical/Thermal Inspection (`ec-blade-drone-inspect`)** followed by **Rope-Access Composite & LEP Repair (`ec-blade-rope-access-repair`, ~\$14k)** stops the crack cleanly—whereas neglecting it leads to catastrophic blade cracking requiring a `\$180k+` heavy-crane / Jack-Up blade swap (`BL-011`)!

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** `ALL` (elevated on high tip-speed marine rain `virginia-atlantic-offshore` `1.55×`, pre-eroded `california-coastal-basin` `1.60×`, and sand-abrasive `utah-redrock-canyon` `1.35×`).
- **Triggers:** Neglected severe LEE (`>= 60%`) or chained from hail/lightning strikes (`BL-029`).
- **Cooldown:** 60 simulated days per turbine.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | Hidden Subsurface Void | 7–21 days | Hidden delamination flag active; aerodynamic power output lags sibling units by `-3%` to `-7%`; `acousticNoiseDba` rises `+3–5 dBA`; zero direct delamination alarm. | Running at high wind/RPM expands crack length daily. |
| 2 | Blade-Root Strain & Imbalance Warning | 3–7 days | `{uid}-blade-strain` raises `ROTR-205` (Asymmetric Blade Root Load); Drone Inspection now reveals severe composite separation. | Continuing full-power operation past structural threshold triggers Phase 3. |
| 3 | Catastrophic Composite Crack — Crane Blade Swap | Upon Neglect | `ROTR-502` (CRITICAL: Structural Blade Failure Lockout); unit hard-locked out; Rope-Access can no longer fix it—mandatory `ec-heavy-crane-blade-swap` (`\$180k+`, Jack-Up Vessel offshore, multi-day crane lead time). | Massive financial & downtime hit. |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** Subtle power-curve underperformance & rising `acousticNoiseDba` in `TurbineDetailWindow`; Phase 2 `{uid}-blade-strain` (`ROTR-205`); Phase 3 `ROTR-502`.
- **Non-Sensor Signals:** Drone thermal/optical inspection report logged on completion of `ec-blade-drone-inspect`.
- **Qualitative Crew Clues:** *"Drone IR thermography confirms a 1.4-meter subsurface spar-cap delamination near Blade 1 outer third alongside heavy leading-edge pitting—eligible for preventive rope-access composite repair if parked before storm loads."*

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Dispatch `ec-blade-drone-inspect` (dry, wind `< 10 m/s`, Parked, no LOTO) to inspect suspicious power-drag/noisy/lightning-struck units; then dispatch `ec-blade-rope-access-repair` (dry, wind `< 8 m/s`, Park + LOTO) to resurface and apply LEP tape. (If Phase 3 reached, book `ec-heavy-crane-blade-swap`.)
- **Resolution Criteria:** `ec-blade-rope-access-repair` (Phase 1–2) or `ec-heavy-crane-blade-swap` (Phase 3) completes on the turbine.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** `~\$14k` preventive rope-access repair restores full power curve, cuts acoustic noise (helping `publicSentimentScore`), and applies protective LEP coating.
- **Neglected Consequences:** `\$180k+` (or `\$390k+` offshore Jack-Up) blade swap, heavy-crane weather-standby risk, and multi-day lost MWh.

## 7. Determinism & Verification Checklist
- Enforces the clean `BL-027`/`BL-031` dispatch split (External Contractor drone/rope-access/crane only; never `pw-rotor-blade-service`).
