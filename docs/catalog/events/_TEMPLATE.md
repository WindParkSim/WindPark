---
specType: EVENT
eventId: "<kebab-case-id>"
displayName: "<Display Name>"
category: "<WEATHER_CLIMATE | ELECTRICAL_GRID | MECHANICAL_STRUCTURAL | ENVIRONMENTAL_HAZARDS | SECURITY_COMMUNITY | OPERATIONS_LOGISTICS | OFFSHORE_MARINE>"
structure: "<ONE_SHOT | MULTI_PHASED>"
scope: "<UNIVERSAL | ONSHORE_ONLY | OFFSHORE_ONLY | MAP_SPECIFIC>"
eligibleMaps:
  - "ALL" # or explicit list of mapIds
excludedMaps: []
stressWeight: 4.0
zoneScope: "<site-wide | turbine-unit | substation-main | bess-01 | sector-north | perimeter | main-haul-road | offshore-cable>"
retriggerPolicy: "<ONCE_PER_CAREER | COOLDOWN_RETRIGGER | ALWAYS_ELIGIBLE>"
cooldownGameDays: 30
triggers:
  - triggerKind: "<RANDOM_AMBIENT | TIME_SEASONAL | WEATHER_CONDITION | EQUIPMENT_STATE | EVENT_OR_WRENCH_CHAIN | PUBLIC_SENTIMENT_THRESHOLD | CREW_FATIGUE_ROLL | SECURITY_GAP>"
    sourceTag: "<e.g., LIGHTNING_STRIKE, BURNING_NACELLE, WINTER_SEASON, LOW_PUBLIC_SENTIMENT>"
    baseDailyProbability: 0.02
    mapModifierKey: "<modifierKey from TAXONOMY.md>"
    conditionSummary: "<Concise deterministic predicate>"
mapWeightOverrides: {}
chainsFrom: [] # eventIds or wrenchIds that can trigger this event
chainsTo: []   # eventIds that this event can escalate/chain into
otHierarchyMapping:
  tier2HostTargets: ["<e.g., t-XXX, substation-main, fence-west>"]
  tier3Controllers: ["<e.g., {uid}-io-nacelle-env, sub-rtu-xfmr, pids-panel-west>"]
  tier4Sensors: ["<e.g., {uid}-mois-01, sub-xfmr-dga>"]
  nonSensorOperationalSignals: ["<e.g., WX-203 Forecast, SEC-210 Field Report, Crew Inspection Clue>"]
engineReadiness: "<SHIPPED_READY | PARTIAL_SHIPPED | PLANNED_GATE>"
backlogDependencies: []
---

# Event: <Display Name>

## 1. Operational Summary & Gameplay Purpose
Explain what happens in the physical world, why it feels authentic to real utility wind operations, and what interesting decisions/tradeoffs it creates for the player.

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps & Exclusions:** Explain universal vs. map-specific rules and why.
- **Trigger Paths & Probabilities:** Detail every trigger path (random, time/seasonal, environmental/state reactive, or chained) and how map modifiers scale likelihood.
- **Retrigger & Cooldown Rules:** Explain career lockout or cooldown duration.

## 3. Progression & Phases
*(For `ONE_SHOT`, document the single operational window and immediate impact; for `MULTI_PHASED`, document Phase 1 → Phase N with deterministic tick/hour durations and escalation triggers.)*

| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | ... | ... | ... | ... |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Sensor Telemetry & OEM Alarms:** List exact alarm codes, severity levels, and 4-tier sensor attribution.
- **Non-Sensor Operational Signals:** Weather advisories, external notices, or field observations.
- **Qualitative Field Crew Inspection Clues:** Authentic non-spoiling crew notes surfaced when inspections complete (zero Chaos Engine leaks).

## 5. Operator Actions & Resolution Conditions
- **Recommended Response Path:** Dispatch templates (`pw-*`, `ec-*`, `es-*`), SCADA controls (Park, LOTO, Curtailment, BESS/Aux Bus, Site Policies), and weather/access gates.
- **Resolution Criteria:** Exact deterministic state condition that clears the Event cleanly.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Financial, operational, and sentiment outcomes when handled well.
- **Delayed / Neglected Consequences:** Component damage, fires, injuries, regulatory fines, `publicSentimentScore` erosion, or chained follow-on Events (`chainsTo`).

## 7. Determinism & Verification Checklist
- Seeded PRNG substream ownership, firewall test assertions, and headless regression scenario outline.
