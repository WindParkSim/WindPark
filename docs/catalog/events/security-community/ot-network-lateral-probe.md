---
specType: EVENT
eventId: "ot-network-lateral-probe"
displayName: "Lateral OT/SCADA Network Cyber Intrusion Probe"
category: "SECURITY_COMMUNITY"
structure: "MULTI_PHASED"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
excludedMaps: []
stressWeight: 5.0
zoneScope: "om-building"
retriggerPolicy: "COOLDOWN_RETRIGGER"
cooldownGameDays: 75
triggers:
  - triggerKind: "RANDOM_AMBIENT"
    sourceTag: "EXTERNAL_OT_NETWORK_PROBE"
    baseDailyProbability: 0.008
    mapModifierKey: "trespassSecurityRisk"
    conditionSummary: "External cyber/OT network reconnaissance probe targeting Admin OT Security Gateway."
  - triggerKind: "SECURITY_GAP"
    sourceTag: "OM_PHYSICAL_USB_BREACH"
    baseDailyProbability: 0.25
    mapModifierKey: "trespassSecurityRisk"
    conditionSummary: "Elevated if Admin HQ Biometric Access Reader (om-biometric) is faulted/offline or an unstopped intruder enters ADM-001."
mapWeightOverrides: {}
chainsFrom:
  - "perimeter-intrusion-sabotage-chain"
chainsTo: []
otHierarchyMapping:
  tier2HostTargets: ["om-building", "substation-main", "bess-01"]
  tier3Controllers: ["ADM-001-IDS-GW", "SUB-001-IDS-GW", "ADM-001-PACS-PNL"]
  tier4Sensors: ["ot-ids-admin-core", "ot-ids-substation-bus", "ot-ids-bess-bus", "om-biometric"]
  nonSensorOperationalSignals: ["SEC-220 OT-IDS Lateral Movement Alert", "POL-201 Cyber-Forensics Incident Report"]
engineReadiness: "SHIPPED_READY"
backlogDependencies:
  - "BL-006"
---

# Event: Lateral OT/SCADA Network Cyber Intrusion Probe

## 1. Operational Summary & Gameplay Purpose
Leveraging the shipped `BL-024` Lateral OT-IDS Cybersecurity Probes (`ot-ids-admin-core` on `ot-sec-gateway`, plus `ot-ids-substation-bus` & `ot-ids-bess-bus` on `sub-ot-ids`), an attacker probes the Admin O&M OT gateway and attempts to pivot laterally onto the 138 kV Substation and BESS SCADA buses. Catching the Phase 1 probe at Admin HQ and rebooting/servicing the OT gateway + dispatching `es-police-investigative` stops the attack cold—whereas ignoring lateral alerts lets the attacker send rogue open-breaker commands or lock out Tier-3 controllers!

## 2. Eligibility, Map Modifiers & Trigger Logic
- **Eligible Maps:** `ALL` (both onshore and Virginia Offshore control centers rely on OT SCADA networks).
- **Triggers:** Rare ambient external network probe (`0.008/day`) or elevated physical breach via unmonitored `ADM-001` (`om-biometric` offline).
- **Cooldown:** 75 simulated days.

## 3. Progression & Phases
| Phase | Name | Duration / Condition | Physical World Effect | Escalation Condition |
| :--- | :--- | :--- | :--- | :--- |
| 1 | Admin Gateway Reconnaissance | 20–45 min | `ot-ids-admin-core` fires `SEC-220` WARNING (Anomalous Modbus/IEC-61850 Scan on Admin OT Gateway). | Without gateway reboot (`REBOOT_CONTROLLER` on `ot-sec-gateway`) or `pw-sensor-service` / `es-police-investigative`, attacker pivots laterally. |
| 2 | Lateral Pivot to Substation & BESS Bus | 20–40 min | `ot-ids-substation-bus` & `ot-ids-bess-bus` fire `SEC-420` CRITICAL (Unauthorized Lateral Command Attempt on Switchyard/BESS Bus). | Unstopped pivot reaches Phase 3 rogue execution. |
| 3 | Rogue Breaker Trip & Controller Lockout | Until Remediated | Attacker trips `FDR-001` / `BES-001` breakers and forces `WATCHDOG_FAULT` on `sub-ied-poi` / `bess-plc-pcs` (`COMMS_LOSS` cascades to child sensors!), costing major lost MWh and requiring `ec-hv-electrical-contractor` + `es-police-investigative` forensic recovery. | Severe grid disruption + NERC-CIP compliance penalty (`\$35k`). |

## 4. SCADA Telemetry, Alarms & Non-Spoiling Clues (Firewall-Compliant)
- **Physical Telemetry & Alarms:** Sequential alerts across `ot-ids-admin-core` (`SEC-220`) → `ot-ids-substation-bus` & `ot-ids-bess-bus` (`SEC-420`); Phase 3 triggers Tier-3 `WATCHDOG_FAULT` `COMMS_LOSS` cascades.
- **Non-Sensor Signals:** NERC-CIP incident reporting notice if Phase 3 reached; `POL-201` cyber-investigative clearance on completion.
- **Qualitative Crew Clues:** *"OT technician audited firewall logs at ADM-001: unauthorized IEC-61850 write frames originated from compromised contractor VPN tunnel; credentials revoked and bus isolated."*

## 5. Operator Actions & Resolution Conditions
- **Recommended Response:** Immediately reboot `ot-sec-gateway` (or dispatch `pw-sensor-service` to `ADM-001` to harden/reset the OT gateway) AND dispatch `es-police-investigative` (qualified cyber-security emergency — zero false-alarm fine!). If Phase 3 trips breakers, verify no physical LOTO hazard, restore controllers, and reclose feeders.
- **Resolution Criteria:** OT gateway quarantined/serviced AND `es-police-investigative` completes cyber-incident clearance.

## 6. Outcomes & Cross-Event Chains
- **Clean Resolution:** Zero breaker trips, zero lost MWh, zero NERC-CIP fine.
- **Neglected Consequences:** Multi-feeder rogue blackout trip, Tier-3 controller lockouts, and `\$35k` NERC-CIP compliance fine.

## 7. Determinism & Verification Checklist
- Uses 100% shipped `BL-024` OT-IDS controllers/sensors (`ot-sec-gateway`, `sub-ot-ids`); verified for 4-tier `COMMS_LOSS` cascade compliance.
