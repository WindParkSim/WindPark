---
specType: EVENT
eventId: "community-protest-escalation"
displayName: "Community Backlash & Coordinated Protest Escalation"
category: "SECURITY_COMMUNITY"
structure: "MULTI_PHASED"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
excludedMaps: []
stressWeight: 5.5
zoneScope: "perimeter"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 30
triggers:
  - triggerKind: "PUBLIC_SENTIMENT_THRESHOLD"
    sourceTag: "LOW_PUBLIC_SENTIMENT"
    baseDailyProbability: 0.18
    mapModifierKey: "communityScrutinyRisk"
    conditionSummary: "INTERNAL_ONLY publicSentimentScore drops below 45 (from chronic BL-025 acoustic noise, uncurtailed BL-028 wildlife strikes, BL-033 shadow flicker, or uncontained site fires/neglect); probability surges 3x below 25."
  - triggerKind: "EVENT_OR_WRENCH_CHAIN"
    sourceTag: "WILDLIFE_OR_PUBLIC_LEAK_OUTRAGE"
    baseDailyProbability: 0.35
    mapModifierKey: "communityScrutinyRisk"
    conditionSummary: "Chained after severe migratory-raptor-peak-window fines or a BL-024 Public Sentiment Leak intrusion."
mapWeightOverrides:
  california-coastal-basin: 2.20
  michigan-upper-peninsula: 0.95
  colorado-front-range: 0.90
  virginia-atlantic-offshore: 0.85
  nebraska-great-plains: 0.75
  utah-redrock-canyon: 0.55
  nevada-mojave-desert: 0.45
  texas-high-plains: 0.55
chainsFrom:
  - "migratory-raptor-peak-window"
  - "faa-compliance-audit-sweep"
chainsTo:
  - "perimeter-intrusion-sabotage-chain"
  - "urban-explorer-trespass"
  - "copper-theft-collector-raid"
otHierarchyMapping:
  tier2HostTargets: ["gate-south", "om-building", "fence-west", "fence-east"]
  tier3Controllers: ["pacs-panel-gates", "pacs-panel-om", "pids-panel-west"]
  tier4Sensors: ["gate-south-pacs", "om-door-pacs", "fence-west-pids"]
  nonSensorOperationalSignals: ["SEC-210 Field Report: Demonstrators Gathering at Main Gate / Port Terminal", "OPS-301 Workforce & Contractor Access Disrupted", "Regional Press / Regulatory Scrutiny Notice"]
engineReadiness: "PARTIAL_SHIPPED"
backlogDependencies:
  - "BL-028"
  - "BL-033"
  - "BL-006"
---

# Event: Community Backlash & Coordinated Protest Escalation

## 1. Operational Summary & Gameplay Purpose
**Universal on EVERY map (including Virginia Offshore's onshore O&M Port Terminal!)**: when hidden `publicSentimentScore` (`INTERNAL_ONLY` in `ChaosInternalState`) drops too low due to chronic high acoustic noise (`BL-025`), uncurtailed bird/bat/seabird strikes (`BL-028`), shadow flicker (`BL-033`), or preventable fires/incidents, organized local demonstrators gather outside `GAT-001` (or the Virginia Port Gate). Left unresolved, a peaceful disruptive picket **escalates progressively**—blocking crew/contractor access, spiking the likelihood of **additional trespass and sabotage events** (`perimeter-intrusion-sabotage-chain`), and culminating in severe operational disruption, regulatory compliance holds, and local press/permitting penalties!

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** **`ALL` 7 Maps** (onshore sites: demonstrators picket `GAT-001` Main Entry Gate; `virginia-atlantic-offshore`: demonstrators/fisheries coalition picket `GAT-001` Onshore Port Terminal, blocking CTV crew loading and supply trucks!).
- **Trigger Condition:** `publicSentimentScore < 45` (scaled by `communityScrutinyRisk` — fastest buildup on `california-coastal-basin` `2.20×`, moderate elsewhere, still fully capable of triggering on Nevada or Utah if the operator blatantly neglects compliance/noise/wildlife).
- **Cooldown:** 30 simulated days after full de-escalation.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | Organized Gate Picket & Access Friction | 12–24 hr | `SEC-210` field report logs demonstrators outside `GAT-001`; external contractor & routine dispatch ETAs slow `+50%`; crew staging delayed; gate PACS logs repeated badge/access retries. | If operator ignores the demonstration AND leaves offending high-noise/uncurtailed operations unchanged, escalates to Phase 2. |
| 2 | Gate Blockade & Splinter Trespass / Sabotage Risk | 24–48 hr | `OPS-301` Workforce Disruption: `GAT-001` heavy-haul & external contractor access **blocked** (only emergency services & light north-gate detours if map has `GAT-002`); every 6 simulated hours rolls `30%` chance to chain into **`perimeter-intrusion-sabotage-chain`** (splinter activists cutting perimeter fences / vandalizing pads or port equipment) or **`urban-explorer-trespass`**! | Remaining unresolved past 48 hr escalates to Phase 3 Severe Disruption. |
| 3 | Prolonged Operational Disruption & Regulatory Hold | Until Resolved | Local county/state board issues temporary **Operating Noise/Curtailment Order** (forcing `75%` fleet cap or `\$12k/day` permit noncompliance fines), contractors charge `+25%` security escort surcharge, and splinter sabotage/trespass rolls continue until Police clear the blockade AND operator corrects underlying operational grievances. | Continues inflicting escalating financial & security disruption until active de-escalation criteria are met. |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** `gate-south-pacs` repeated access-denial/hold warnings; if splinter trespass spawns, `fence-*-pids` / thermal cameras trigger live intrusion alarms.
- **Non-Sensor Signals:** `SEC-210` Field Personnel Security Observation (*"Roughly 30 demonstrators with banners blocking South Entry Gate driveway; service trucks unable to enter safely."*), `OPS-301` Access Disruption advisory, and press/regulatory notice in Operational Log. *(Never mentions `publicSentimentScore` or Chaos Engine!)*
- **Qualitative Crew Clues:** *"Local residents and wildlife advocates outside Gate 1 specifically citing persistent night turbine noise and recent raptor incidents; county sheriff recommends maintaining peaceful perimeter sentry and addressing curtailment complaints."*

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:**
  1. Station `pw-security-sentry` (3-hour non-recallable sentry) at `GAT-001` to deter splinter trespass & vandalism immediately.
  2. Dispatch `es-police-squad` to safely manage/clear an illegal gate blockade (qualified emergency during Phase 2–3 — zero false-alarm fine!).
  3. **Address the root grievance** to rebuild hidden `publicSentimentScore`: switch off *Aggressive Over-Boost* (lower acoustic dBA), enable **Wildlife Auto-Curtailment** (`BL-028`) / **Shadow-Flicker Auto-Curtailment** (`BL-033`), and clear overdue compliance inspections!
- **Resolution Criteria:** Gate blockade cleared by `es-police-squad` (or de-escalated via `pw-security-sentry` + corrective operational posture) AND sustained compliant posture stops further escalation cycles.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Blockade clears peacefully within 12–24 hr, zero sabotage, and adopting quieter/wildlife-safe policies restores community trust steadily over subsequent weeks.
- **Neglected Consequences:** Multi-day contractor blockade, chained `perimeter-intrusion-sabotage-chain` vandalism/sabotage, `\$12k/day` regulatory curtailment fines, and lingering security risk.

## 7. Determinism & Verification Checklist
- `publicSentimentScore` remains strictly `INTERNAL_ONLY` (verified by `ChaosFirewallContractTests`).
- Headless regression test verifies: chronic noise/wildlife strikes → sentiment drops `< 45` → Phase 1 picket → Phase 2 blockade & chained trespass/sabotage → Police + Sentry + quieter posture resolves cleanly on both Onshore and Offshore maps.
