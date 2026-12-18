---
specType: WRENCH
wrenchId: "fatigued-crew-door-held-open"
displayName: "Fatigued Crew Door / Gate Held Open (PACS Tamper)"
category: "SECURITY_ACCESS"
scope: "UNIVERSAL"
eligibleMaps:
  - "ALL"
stressWeight: 0.6
cooldownGameDays: 5
trigger:
  triggerKind: "CREW_FATIGUE_ROLL"
  baseDailyProbability: 0.14
  mapModifierKey: "NONE"
  conditionSummary: "Tired field crew (stamina <= 35%) completing a job forgets to latch a turbine tower door, gate, or ADM-001 door cleanly (BL-024)."
targetSelection: "COMPLETING_WORK_ORDER"
otHierarchyMapping:
  tier2HostTarget: "t-XXX"
  tier3Controller: "{uid}-io-nacelle-env"
  tier4SensorsAffected: ["{uid}-base-door"]
  nonSensorSignals: ["SEC-102 Authorized Crew Departure — Door Held Open Alert"]
remoteResetClears: false
requiresPhysicalDispatch: true
escalationChainsTo:
  - "copper-theft-collector-raid"
  - "urban-explorer-trespass"
engineReadiness: "SHIPPED_READY"
backlogDependencies: []
---

# Wrench: Fatigued Crew Door / Gate Held Open (PACS Tamper)

## 1. Summary & Operational Realism
Shipped in `BL-024`: when a tired Plant Field Crew finishes a job at `ADM-001`, `GAT-001`, or a turbine tower base (`t-XXX`), they accidentally leave the access door ajar (`DOOR_HELD_OPEN`). SCADA fires a clear `SEC-205` warning right after their `SEC-102` authorized departure timestamp—signaling that it's a tired-crew latch slip (requiring a quick free `pw-security-patrol` to re-latch, NOT a 911 Police call!), though leaving the door wide open overnight invites real trespassers or copper thieves!

## 2. Target, 4-Tier OT/SCADA Mapping & Map Modifiers
- **Target & 4-Tier Chain:** `Facility → t-XXX` (or `gate-south` / `om-building`) → `{uid}-io-nacelle-env` (`pacs-panel-gates` / `pacs-panel-om`) → `{uid}-base-door` (`gate-south-pacs` / `om-door-pacs`).
- **Map Modifiers:** Universal across all 7 maps (including Virginia's onshore port & offshore monopile doors); driven purely by crew stamina!

## 3. Observable Symptoms & SCADA Alarms
- **Telemetry / UI Behavior:** Immediately follows an authorized crew departure log (`SEC-102`); door contact stays stuck `OPEN`.
- **Alarms Emitted:** `SEC-205` (Access Door Held Open / Unlatched After Crew Exit, `WARNING`).

## 4. Operator Remediation Path
- **Quick / Remote Action:** None (physical door latch must be closed).
- **Physical Dispatch:** Dispatch free Plant Workforce `pw-security-patrol` (`\$0`, No LOTO) to latch the door cleanly—do NOT call Police (`HasQualifyingEmergency == false`)!

## 5. Escalation & Event Chaining
Leaving a turbine tower door or gate unlatched overnight doubles the probability of **`copper-theft-collector-raid`** or **`urban-explorer-trespass`** targeting that exact asset!

## 6. Determinism & Verification Checklist
- Already implemented in `SiteSecurityCoordinator.cs` (`DOOR_HELD_OPEN`); zero false-trigger when crew stamina `> 35%`.
