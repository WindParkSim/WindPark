---
specType: EVENT
eventId: "regional-grid-blackout"
displayName: "Unplanned Regional Transmission Blackout"
category: "ELECTRICAL_GRID"
structure: "MULTI_PHASED"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
excludedMaps: []
stressWeight: 6.0
zoneScope: "substation-main"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 60
triggers:
  - triggerKind: "RANDOM_AMBIENT"
    sourceTag: "EXTERNAL_TRANSMISSION_FAULT"
    baseDailyProbability: 0.006
    mapModifierKey: "severeStormRisk"
    conditionSummary: "Rare regional transmission line trip / ISO load-shedding blackout."
  - triggerKind: "EVENT_OR_WRENCH_CHAIN"
    sourceTag: "STORM_OR_ICE_LINE_FAULT"
    baseDailyProbability: 0.14
    mapModifierKey: "severeStormRisk"
    conditionSummary: "Chained from active derecho-squall-line, freezing-rain-ice-storm, or atlantic-noreaster-cyclone."
mapWeightOverrides: {}
chainsFrom:
  - "derecho-squall-line"
  - "freezing-rain-ice-storm"
  - "atlantic-noreaster-cyclone"
chainsTo:
  - "pitch-backup-overspeed-crisis"
otHierarchyMapping:
  tier2HostTargets: ["substation-main", "bess-01", "t-XXX"]
  tier3Controllers: ["SUB-001-IED-POI", "SUB-001-RTU-AUX", "BES-001-PLC-PCS", "{uid}-PLC-PTCH"]
  tier4Sensors: ["SUB-001-POI-SYNC", "SUB-001-DC-125V", "GEN-001-AUX-DSL", "{uid}-PITCH-RESV"]
  nonSensorOperationalSignals: ["GRID-402 Unplanned Regional Transmission Loss: POI Tripped"]
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-005"
  - "BL-031"
playtestProcedures:
  - procedureId: "regional-blackout-poi-trip-and-aux-hold"
    description: "Trigger regional transmission blackout, verify GRID-401 + POI trip, and confirm station aux bus stays energized."
    setup:
      mapId: "nebraska-great-plains"
      seed: 14402
      minutesPerTick: 1
      initialWindMps: 9.0
    steps:
      - kind: "TRIGGER_SELF"
        immediate: true
      - kind: "RUN_UNTIL"
        alarmCode: "GRID-401"
        alarmEverSeen: true
        maxTicks: 10
      - kind: "ASSERT"
        path: "substation.utilityBlackoutActive"
        op: "EQ"
        value: true
      - kind: "ASSERT"
        path: "substation.poiBreakerClosed"
        op: "EQ"
        value: false
      - kind: "RUN_TICKS"
        ticks: 10
      - kind: "ASSERT"
        path: "substation.auxBusSource"
        op: "NEQ"
        value: "DE_ENERGIZED"
---

# Event: Unplanned Regional Transmission Blackout

## 1. Operational Summary & Gameplay Purpose
With **zero advance warning**, the regional 138 kV transmission line suffers an external fault and drops dead while the wind farm is actively generating at full load. Every spinning turbine immediately executes an emergency loss-of-grid feathering trip (instantly exposing any unit whose `PITCH-201` emergency backup battery/accumulator warning was ignored!), while the operator must rapidly stabilize station auxiliary power on BESS/Diesel before the 125 V UPS drains.

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** `ALL` (onshore and offshore — on Virginia, represents an onshore landing grid trip).
- **Triggers:** Rare ambient transmission fault (`0.006/day`) or chained during major storms (`derecho-squall-line`, `freezing-rain-ice-storm`, `atlantic-noreaster-cyclone`).
- **Cooldown:** 60 simulated days.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | Instant Grid Loss & Load Rejection | Instant + 15 min UPS window | 138 kV POI breaker trips open (`GRID-402`); all generating turbines command emergency pitch-to-feather; station falls onto finite 125 V DC UPS. | Any turbine with ignored `PITCH-201` low backup reserve rolls high chance for `pitch-backup-overspeed-crisis`! |
| 2 | Islanded Aux Hold | 3–14 hr | Operator sustains station telemetry/heaters/cooling via `BESS_ISLANDED_PCS` or `BACKUP_DIESEL_GENERATOR`. | Failing to engage Aux Bus before UPS depletion causes total SCADA dark-station blackout. |
| 3 | Grid Restoration & Sequential Ramp-In | Until Operator Resyncs | External transmission voltage returns (`GRID-102`); operator syncs POI breaker and executes `START_SEQUENTIAL_RAMP_IN`. | Unstaged mass restarts trip over-current relays. |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** `sub-poi-sync` drops to `0 Hz / 0 kV` (`GRID-402`), `sub-dc-bus-125v` begins discharging (`AUX-301` Station On Battery UPS), simultaneous turbine `LOSS_OF_GRID` trips.
- **Non-Sensor Signals:** ISO Emergency Outage Bulletin & Restoration Clear notice.
- **Qualitative Crew Clues:** Control-room transfer switch click and emergency lighting kick-in logged in Operational Log.

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Immediately switch Aux Bus (`BESS_ISLANDED_PCS` or `BACKUP_DIESEL_GENERATOR`) in `BessGridControlWindow`; check for any turbine overspeed/pitch lockouts; once utility restores transmission, sync-close POI breaker and run `START_SEQUENTIAL_RAMP_IN`.
- **Resolution Criteria:** POI breaker synced and closed, utility aux power restored, Sequential Ramp-In completed.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Zero dark-station lapse, zero rotor overspeed, smooth staged fleet restoration.
- **Neglected Consequences:** Immediate `pitch-backup-overspeed-crisis` on neglected pitch backups; SCADA station blackout if UPS drains without Aux Bus transfer.

## 7. Determinism & Verification Checklist
- Verified via `BL-005` + `BL-031` compound deterministic integration test (seeded pitch-reserve failure under sudden grid trip).
