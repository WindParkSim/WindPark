---
specType: EVENT
eventId: "pitch-backup-overspeed-crisis"
displayName: "Emergency Pitch Backup Failure & Rotor Overspeed Crisis"
category: "MECHANICAL_STRUCTURAL"
structure: "ONE_SHOT"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
excludedMaps: []
stressWeight: 6.5
zoneScope: "turbine-unit"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 45
triggers:
  - triggerKind: "EVENT_OR_WRENCH_CHAIN"
    sourceTag: "BLACKOUT_OR_GUST_WITH_LOW_PITCH_RESERVE"
    baseDailyProbability: 0.65
    mapModifierKey: "NONE"
    conditionSummary: "Fires ONLY when a turbine has an unaddressed PITCH-201 low backup reserve (< 40%) AND experiences sudden grid blackout (regional-grid-blackout / utility-psps-blackout) or high-wind cut-out (derecho-squall-line / canyon-microburst-shear)."
mapWeightOverrides: {}
chainsFrom:
  - "regional-grid-blackout"
  - "utility-psps-blackout"
  - "derecho-squall-line"
  - "canyon-microburst-shear"
  - "hydraulic-pitch-pressure-dip"
chainsTo:
  - "brush-wildfire-front"
otHierarchyMapping:
  tier2HostTargets: ["t-XXX"]
  tier3Controllers: ["{uid}-plc-pitch", "{uid}-io-brake", "{uid}-io-drivetrain"]
  tier4Sensors: ["{uid}-pitch-backup-v", "{uid}-pitch-enc", "{uid}-rpm-01", "{uid}-brake-temp"]
  nonSensorOperationalSignals: ["Qualitative Post-Overspeed Forensic Mechanical Report"]
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-031"
  - "BL-005"
  - "BL-011"
---

# Event: Emergency Pitch Backup Failure & Rotor Overspeed Crisis

## 1. Operational Summary & Gameplay Purpose
The ultimate high-stakes payoff for `BL-031` (Pitch Actuator Reliability): a turbine's nitrogen pitch accumulators or hub emergency backup batteries degrade over time and raise a `PITCH-201` (*Low Emergency Pitch Reserve*) warning. As long as the grid stays up and wind stays calm, nothing looks broken. The moment a **grid blackout** or **sudden high-wind cut-out** hits, all 3 blades try to feather on emergency backup power—one blade stalls halfway, causing a terrifying **rotor overspeed event (`ROTOR-501`)** that slams the high-speed mechanical brake, shreds the drivetrain, and carries a rare runaway/fire risk!

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** `ALL` (100% avoidable on every map if operators service `PITCH-201` warnings promptly via `pw-rotor-blade-service`!).
- **Triggers:** Pure conditional compound trigger: requires unserviced `pitchReservePct < 40%` on a spinning turbine when a sudden grid trip or violent gust cut-out occurs (`65%` probability on qualifying unit).
- **Cooldown:** 45 simulated days per turbine.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | One-Shot Overspeed Event | 2–5 min | Blade 2/3 fails to reach `90°` feather; rotor RPM spikes `140–185%` rated (`ROTOR-501` EMERGENCY); mechanical emergency brake slams shut overheating brake disc (`BRAKE-401`); heavy drivetrain/gearbox damage (`-45%` to `-75%` health) requiring `ec-major-drivetrain-overhaul` + `pw-rotor-blade-service` + `pw-brake-service`; `12%` chance hot brake sparks ignite a nacelle fire (which can chain into `brush-wildfire-front` on dry onshore sites). | Instant severe physical consequence; safety lockout until full overhaul & `pw-emergency-safety-inspection`. |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** Prior warning `{uid}-pitch-backup-v` (`PITCH-201`); during crisis: `{uid}-pitch-enc` blade asymmetry spike, `{uid}-rpm-01` overspeed (`ROTOR-501` EMERGENCY), `{uid}-brake-temp` spike (`BRAKE-401`).
- **Non-Sensor Signals:** Emergency Safety Lockout notice requiring inspection + major repair.
- **Qualitative Crew Clues:** *"Hub inspection confirms Blade 3 pitch accumulator nitrogen pre-charge had bled below 35 bar; blade hung at 28 degrees during loss-of-grid, forcing emergency mechanical disc arrest."*

## 5. Operator Actions & Resolution Conditions
- **Prevention (Best Practice):** Service `PITCH-201` warnings proactively via Plant Workforce `pw-rotor-blade-service` (Park + LOTO, `\$7.2k`), or proactively park units with low pitch reserve ahead of forecasted storms/PSPS!
- **Post-Incident Resolution:** Suppress fire if ignited (`es-fire-aerial`), complete `pw-emergency-safety-inspection`, `pw-rotor-blade-service`, `pw-brake-service`, and `ec-major-drivetrain-overhaul` (heavy crane).

## 6. Outcomes & Cross-Event Chains
- **Clean Prevention:** `\$7.2k` routine pitch accumulator service prevents a `\$100k+` disaster.
- **Neglected Consequences:** Destroyed drivetrain/brake, mandatory heavy-crane overhaul, multi-day outage, and `12%` nacelle fire / wildfire ignition risk.

## 7. Determinism & Verification Checklist
- 0% probability when `pitchReservePct >= 40%` or turbine is already parked; deterministic overspeed/fire roll via `TURBINE_SUBSYSTEMS` PRNG substream.
