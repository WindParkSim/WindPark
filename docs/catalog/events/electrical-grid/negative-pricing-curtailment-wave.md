---
specType: EVENT
eventId: "negative-pricing-curtailment-wave"
displayName: "ISO Oversupply & Negative Wholesale Pricing Wave"
category: "ELECTRICAL_GRID"
structure: "ONE_SHOT"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
excludedMaps: []
stressWeight: 2.5
zoneScope: "site-wide"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 14
triggers:
  - triggerKind: "RANDOM_AMBIENT"
    sourceTag: "ISO_REGIONAL_OVERSUPPLY"
    baseDailyProbability: 0.045
    mapModifierKey: "NONE"
    conditionSummary: "High regional renewable generation / low midday or overnight grid load triggers negative LMP pricing."
mapWeightOverrides:
  nevada-mojave-desert: 1.90
  california-coastal-basin: 1.75
  nebraska-great-plains: 1.35
  virginia-atlantic-offshore: 0.70
  texas-high-plains: 1.25
chainsFrom: []
chainsTo: []
otHierarchyMapping:
  tier2HostTargets: ["substation-main", "bess-01"]
  tier3Controllers: ["SUB-001-IED-POI", "BES-001-PLC-PCS"]
  tier4Sensors: ["SUB-001-POI-SYNC", "BES-001-SYS-VOLT"]
  nonSensorOperationalSignals: ["MKT-201 ISO Negative LMP Alert (-$15 to -$40/MWh)", "ISO Economic Curtailment Advisory"]
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-005"
  - "BL-045"
---

# Event: ISO Oversupply & Negative Wholesale Pricing Wave

## 1. Operational Summary & Gameplay Purpose
Regional midday solar saturation (Nevada/California) or windy low-demand nights (Nebraska) drive wholesale Locational Marginal Pricing (LMP) sharply **negative (`-\$15` to `-\$42/MWh`)** for 4–8 simulated hours. Exporting raw wind into a negative-price grid *loses money every minute*—turning this event into a lucrative reward for attentive operators who absorb surplus MW into their BESS (at negative cost!) or curtail/schedule proactive maintenance & yaw untwist cycles during the free downtime window!

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** `ALL` (highest frequency on `nevada-mojave-desert` `1.90×` & `california-coastal-basin` `1.75×` midday solar duck curve, and `nebraska-great-plains` `1.35×` overnight wind surplus).
- **Triggers:** Random market-cycle roll aligned to map's `electricityPricePattern`.
- **Cooldown:** 14 simulated days.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | Negative LMP Window | 4–8 hr | Spot price drops to `-\$15` to `-\$42/MWh`; exporting to grid posts negative revenue on Financial Ledger; charging BESS from surplus generation captures essentially free energy to discharge during the evening peak! | None (economic one-shot window; ends automatically when regional load rises). |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** Live net export MW vs. BESS charge rate on `WP_SYS_GRID_BESS_CARD` and Financial Ledger.
- **Non-Sensor Signals:** `MKT-201` ISO Negative Wholesale Price Advisory in Operational Log & top-bar price readout.
- **Qualitative Crew Clues:** None (pure grid market feed).

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Switch BESS PCS to `CHARGE` (or configure `BL-005` EMS Auto-Arbitrage threshold `< \$0/MWh`); apply fleet curtailment (`Conservative Low-Demand` or `SET_CURTAILMENT_MODE`) once BESS reaches `95%` SoC; opportunistically run `COMMAND_YAW_UNTWIST` (`BL-030`) or park units due for 30-day compliance inspections with zero lost revenue!
- **Resolution Criteria:** Negative price window closes after 4–8 hours and LMP returns positive.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Operator avoids negative-revenue bleed, fills BESS cheaply, completes free maintenance/untwists, and cashes in on the subsequent evening price spike.
- **Neglected Consequences:** Running full-blast export into `-\$35/MWh` prices silently bleeds tens of thousands of dollars on the Financial Ledger (`BL-007`).

## 7. Determinism & Verification Checklist
- Deterministic market LMP modifier in `PlantBessGridEngine`; verified via `BL-005` arbitrage & `BL-007` ledger tests.
