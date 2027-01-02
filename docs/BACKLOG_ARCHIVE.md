# WindPark — Archived Backlog Milestones & Historical Architecture Notes

This archive holds older completed and shipped milestones pruned from [`BACKLOG.md`](../BACKLOG.md) once `## ✅ Complete` exceeds 25 entries, along with historical cross-feature architecture notes retained for reference. Maintained automatically by `uv run tools/backlog/backlog.py prune`.

---

## ✅ Archived Completed Items

### ✅ `[BL-112]` Hidden Plant Crew Job Satisfaction (Burnout) Tracker, Offshore Isolation Penalty & Resignation

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Fine, I guess I <i>have</i> to treat my plant technicians like actual human beings instead of tireless wind-farm robots, <b>BUT</b> right now only short-term stamina exists so I can grind the same crew nonstop offshore forever without anybody snapping and walking out, <b>THEREFORE</b> add a strictly hidden <code>INTERNAL_ONLY</code> burnout tracker with offshore isolation penalties and actual resignations—so I'm forced to give them a breather before they ditch me!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Completed:** 2026-12-28
- **Details:** Add a **hidden** long-term plant crew job satisfaction tracker—internally termed **"burnout"** (`0–100`, strictly `INTERNAL_ONLY` with zero visible gauge or percentage in SCADA)—so operators must sustainably balance workload, rest, and crew welfare rather than running teams indefinitely at peak utilization:

  ### 1. Rolling Chronic-Overwork Model (Distinct From Short-Term Stamina)
  - **Burnout Accumulation (Lowering Job Satisfaction):**
    - Builds steadily during sustained high utilization (back-to-back dispatches without recovery).
    - Accelerates when crews are worked below `40%` stamina, pushed into `< 10%` auto-mandatory exhaustion, or preempted mid-job for emergencies.
    - **Offshore Isolation Drift (`SiteAccessMode.OFFSHORE_MARINE`):** On offshore maps (e.g., Virginia Atlantic Offshore), extended isolation from family/friends and limited recreational opportunities cause passive burnout drift and steeper accumulation, making worker satisfaction noticeably harder to maintain without deliberate rest rotations and crew-welfare upgrades.
  - **Burnout Recovery (Restoring Job Satisfaction):**
    - Recovers **slowly** during idle standby between dispatches.
    - Recovers **strongly** during operator-ordered 24-hour **Crew Rest** (`ORDER_CREW_REST`).
    - Completing workforce upgrades grants both a one-time morale/burnout relief pulse and permanent modifiers slowing burnout buildup and boosting rest recovery.

  ### 2. Workforce Upgrades & New Crew Recreation / Family Comms Upgrade
  - **Wire Existing `WORKFORCE_BAY` Upgrades:** Connect `BAY_BREAKROOM_BUNKS`, `CREW_PPE_REST_TRAILER`, `CREW_HYDRAULIC_TORQUE`, and `CREW_UTV_FLEET` to reduce burnout accumulation and/or enhance `CREW_REST` burnout recovery.
  - **Add 1 Dedicated Crew-Welfare Upgrade (`BAY_CREW_REC_WELLNESS`):** Add *"Crew Recreation Lounge, Satellite Comms & Family Connectivity"* under `WORKFORCE_BAY` in `data/upgrades/upgrade-catalog.json`—providing strong burnout relief onshore and substantially mitigating the offshore isolation penalty on `OFFSHORE_MARINE` sites.

  ### 3. Subtle Non-Numeric Time-Off Advisory & Resignation Dialog
  - **Subtle Advance Clue (Zero Burnout Meter):** Never display numeric burnout or satisfaction bars. When a crew crosses into the danger zone (`>= 80%` hidden burnout, with hysteresis reset once recovered below `55%`), emit a one-time low-key operational advisory in the event log (`CREW-208`, e.g., `"OPS: Crew <CREW_NAME> has requested time off due to sustained workload."`) giving attentive operators a window to order Crew Rest before resignation rolls escalate.
  - **Threshold Resignation & Pop-Up Dialog:**
    - Once a plant crew exceeds the resignation threshold (`>= 85–90%` burnout), deterministic seeded PRNG checks (evaluated periodically per day/shift, scaling upward toward `100%`) can trigger **resignation**.
    - On resignation:
      - Present a clear pop-up dialog informing the operator (polished per technical copy style while preserving exact intent):
        `"Crew <CREW_NAME> has resigned due to low work satisfaction. Ensure you balance work, rest, and crew needs."`
      - Emit a `CREW_RESIGNED` operational event (`CREW-209`).
      - Empty/remove the resigned crew's slot from the active plant roster so the operator must post a new open position (`BL-110`) to replace them.
  - **Clean Handoff & No Last-Crew Immunity:**
    - Any active or pinned work order assigned to the departing crew is cleanly unpinned and returned to `QUEUED` so zero work orders deadlock or orphan.
    - Even a player's **last remaining plant crew** can resign—External Contractors remain available while the operator recruits a replacement (matching Nevada's 0-crew capability in `BL-110`).
- **Technical Notes:** - **Prerequisite (`BL-135`):** Implement after `BL-135` Phase 2 so hidden per-crew `BurnoutPct` and `BurnoutWarningEmitted` adopt the compile-time `*InternalState` visibility firewall pattern on `CrewUnitState` / `WorkEmergencyState` instead of adding manual per-field stripping in `ScadaSnapshotProjector.cs`.
  - **Hidden-State Firewall & Separation:**
    - Store per-crew hidden `BurnoutPct` (`0.0..100.0`) and `BurnoutWarningEmitted` (`bool`) in canonical `WorkFleetEmergencyState` / `CrewUnitState` internal fields and **strip them in `ScadaSnapshotProjector.cs`** so zero raw burnout scores leak into `ScadaSnapshot` or player UI.
    - Project only player-observable operational events (`CREW-208` time-off request advisory and `CREW-209` `CREW_RESIGNED` event with `crewId` and `crewName` triggering the resignation dialog).
  - **Schemas, Upgrade Catalog & Persistence (Contract-First):**
    - Update `schemas/domains/work-emergency.schema.json` and `schemas/runtime/save-game.schema.json` (plus `src/persistence/SaveGameMigrator.cs` defaults of `BurnoutPct = 0.0`, `BurnoutWarningEmitted = false` for legacy saves).
    - Add `BAY_CREW_REC_WELLNESS` to `data/upgrades/upgrade-catalog.json` (validated via `uv run tools/schema-validator/validate.py`) and extend `WorkforceUpgradeModifiers` in `src/engines/work-fleet-emergency/WorkFleetEmergencyEngine.PlantUpgrades.cs` with `BurnoutBuildupScale`, `BurnoutRestRecoveryScale`, and `OffshoreIsolationScale` covering `BAY_BREAKROOM_BUNKS`, `CREW_PPE_REST_TRAILER`, `CREW_HYDRAULIC_TORQUE`, `CREW_UTV_FLEET`, and `BAY_CREW_REC_WELLNESS`.
  - **Engine Mechanics (`src/engines/work-fleet-emergency/`):**
    - Update `WorkFleetEmergencyEngine.cs` and `.FleetAndCrews.cs` alongside existing stamina (`FatiguePct`), `ORDER_CREW_REST`, auto-rest (`< 10%`), emergency preemption, and `weather.SiteAccessMode == SiteAccessMode.OFFSHORE_MARINE`.
    - Use `input.Rng.DeriveSubstream($"crew-burnout-{crew.CrewId}-d{day}")` for all resignation rolls—never wall-clock or unseeded RNG.
    - On resignation: remove crew from `roster`, clear `RequestedCrewId` / `AssignedCrewId` on any active/queued work order targeting them and requeue cleanly to `WorkOrderStatus.QUEUED` (releasing pad lock/state cleanly).
  - **UI Integration:**
    - Handle `CREW_RESIGNED` pop-up dialog cleanly in `src/ui/MainWindow.xaml.cs` / `ScadaMainViewModel.cs` (guarded so headless/automated CLI/screenshot/stress modes never block on modal dialogs).
    - Reflect the vacated crew slot immediately in `CrewResourceStatusWindow.xaml(.cs)` and `DispatchOrderWindow`.
  - **Cross-Feature Synergy:** Pairs directly with `BL-110` (Crew Experience & Recruitment Lead Times): losing a promoted `Wind Technician III` or `Sr. Wind Technician` to resignation is both expensive and slow to replace (`18–30` days to recruit externally). In particular, the **California (`california-coastal-basin`)** Day-1 crew crunch in `BL-110` starts `PLT-01` (`WIND_TECH_4` / `Sr. Wind Technician`) at `~85%` hidden burnout and `40%` stamina (with legacy `BAY_BREAKROOM_BUNKS` installed), so `MapPresetLoader.CreateInitialWorld` should accept optional per-starter-crew `initialBurnoutPct` overrides from map presets.
  - **Verification:** Add headless deterministic tests verifying: (1) burnout grows under chronic high utilization / `< 40%` stamina work / `< 10%` exhaustion / emergency preemption, (2) burnout recovers slowly on standby and strongly during `ORDER_CREW_REST`, (3) `BAY_BREAKROOM_BUNKS`, `CREW_PPE_REST_TRAILER`, `CREW_HYDRAULIC_TORQUE`, `CREW_UTV_FLEET`, and `BAY_CREW_REC_WELLNESS` reduce buildup and speed recovery, (4) offshore maps accumulate burnout measurably faster and benefit strongly from `BAY_CREW_REC_WELLNESS`, (5) `CREW-208` time-off advisory fires once at `>= 80%` with zero burnout numeric leakage in `ScadaSnapshot`, and (6) threshold resignation pops `CREW-209`, vacates the slot (even for the last plant crew), and cleanly requeues any active/pinned work orders with zero deadlocks.

### ✅ `[BL-114]` Turbine Bearing Components (Main Shaft, Gearbox, Generator, Pitch & Yaw), Work Orders vs. Construction & Health Tracking

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Listen closely—I want real drivetrain bearings that silently wear down and force painful crane-versus-crew calls without cheesy arcade HP bars, <b>BUT</b> right now turbines don't simulate all five major bearings progressing from hidden micro-pitting to full seizure, <b>THEREFORE</b> add Main Shaft, Gearbox, Generator, Pitch, and Yaw bearing assemblies with observable clues, a 3-stage failure ramp, and a crystal-clear split between up-tower Work Orders and heavy-crane Construction Projects—so I feel every penny of a seized main shaft!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** High
- **Completed:** 2026-12-28
- **Details:** Add five authentic turbine bearing assemblies to WindPark's turbine simulation model using a **hybrid observability architecture** (extending `BL-073`'s hidden `bearingMicroPittingStage` pattern), a lean `Inspections` footprint, a 3-stage protective-trip-to-seizure failure ramp, and a crystal-clear split between up-tower multi-day Work Orders and heavy-crane Construction Projects:

  ### 1. Hybrid Bearing Health Tracking (Hidden Wear + Observable Clues)
  - **Zero Arcade HP Bars:** True internal bearing fatigue, spalling, micropitting, false brinelling, and electrical fluting remain **`INTERNAL_ONLY`** (stripped from `ScadaSnapshot`), matching real-world wind power plant O&M (ISO 20816 / VDI 3834).
  - **Continuous Tier-4 Sensor Clues (Leading Indicators):**
    - **Main Shaft Bearing(s):** Existing `{uid}-MBRG-RTD` (Main Bearing Temp RTD, `°C`) + low-frequency `{uid}-CMS-VIB` (`{uid}-IO-DRVT`).
    - **Gearbox Bearings** *(geared archetypes only; excluded on `DIRECT_DRIVE_SYNCHRONOUS`)*: Existing `{uid}-OIL-DEBRIS` (`ppm`, `GEAR-205` via `BL-073`) + `{uid}-OIL-TEMP` + `{uid}-CMS-VIB` (`{uid}-IO-DRVT`).
    - **Generator Bearings (DE & NDE):** New single-value Tier-4 sensor **`{uid}-GBRG-RTD`** (`Generator Bearing Temp RTD`, `°C`, under `{uid}-IO-GENR`) + high-frequency `{uid}-CMS-VIB` contribution (accelerates if shaft grounding brushes degrade and electrical fluting begins).
    - **Pitch Bearings (Blade Root):** No direct wear sensor — surfaced via physical inspection findings (seal leakage, grease discoloration, blade-root bolt tension) and overdue Pitch Exercise intervals (false brinelling).
    - **Yaw Bearing (Nacelle-to-Tower):** No direct wear sensor — surfaced via physical yaw-deck inspection findings (grease distribution, seal integrity, pinion tooth wear) and rising **Yaw Motor Temperature** / slewing drag (`BL-111` synergy under `{uid}-PLC-YAWN`).
  - **Diagnostic Inspection Confirmation:** Physical inspections emit clear diagnostic findings identifying which specific bearing assembly is degrading so operators can act before lockout.

  ### 2. Lean `Inspections` Tab & Remote SCADA Pitch Exercise (Anti-Micromanagement)
  - **Folded Into Existing Routine Work:** Routine auto-greaser checks, visual seal/bolt checks, IR thermography, generator shaft grounding brush checks, and routine oil sampling are folded into existing **30-Day Routine Compliance** (`pw-routine-compliance`) and **Gearbox Oil Flush** (`pw-gearbox-oil-flush`) workflows rather than creating 5 separate per-bearing rows per turbine.
  - **Only Two New Dedicated Built-In `Inspections` Rows (Both Fleet-Groupable):**
    1. **Gearbox Full Oil Change** *(geared turbines only)*: Single unified 12-month (`360-day`) service cycle—automatically extended (e.g., to `18–24` months) on turbines equipped with continuous CMS oil debris filtration (`HasOilDebrisMonitor`), avoiding Mineral vs. Synthetic UI clutter.
    2. **Pitch Bearing Full-Stroke Exercise Cycle**: Periodic exercise interval to redistribute grease across raceways and prevent false brinelling during steady-wind operation.
       - **Remote SCADA `Pitch Exercise` Action:** Operators trigger a remote `ACTION_BTN` command (single turbine or fleet) that briefly curtails/feathers blades `0° -> 90° -> 0°` (~15–20 simulated min, small generation dip, zero crew dispatch) and automatically resets the Pitch Exercise timer in `Inspections`.
       - Physical hub seal, grease-leak, bolt-tension, and auto-greaser checks remain folded into 30-day Routine Compliance.

  ### 3. Three-Stage Failure Progression & Career Pacing
  - **Stage 1 — Early-Warning Ramp:** Gradual rise in oil debris `ppm`, bearing RTD temperatures, CMS vibration, yaw motor temp, or inspection findings (preventable/arrestable via timely service or planned replacement).
  - **Stage 2 — Protective Trip & Lockout:** Crossing critical wear/thermal/vibration thresholds triggers an automatic protective trip, taking the turbine safely offline into lockout until the failing bearing is replaced.
  - **Stage 3 — Catastrophic Seizure & Secondary Damage:** Occurs **only** if the operator repeatedly overrides/restarts a tripped unit instead of repairing the bearing—escalating into severe secondary damage (e.g., generator shaft/stator scoring, gearbox destruction, and steep repair cost spikes).
  - **Authentic-But-Compressed Career Pacing (`~3–4×` Real-World Rate):** Calibrated so heavy-crane bearing replacements remain genuinely rare (~1 event every `1.5–3` in-game years across a healthy, well-maintained mid-sized fleet), Gearbox Bearings require the most frequent active management, Generator Bearings swap occasionally when electrical isolation/alignment slips, Yaw Bearing failure is ultra-rare unless severely neglected or cascaded from botched yaw service (`BL-111`), and pre-aged legacy fleets (e.g., California's 65k–115k hr units) encounter bearing issues noticeably earlier.

  ### 4. Replacement Workflows (Fixed Split by Bearing Type)
  - **Construction Projects (Heavy Crane Onshore / Jack-Up Vessel Offshore):**
    1. **Main Shaft Bearing(s)** — *Extreme difficulty (`$150,000–$300,000+` onshore scale, strict wind-speed limits, full LOTO, rotor/hub removal & drivetrain uncoupling).* Located behind rotor hub carrying full rotor weight, axial thrust, and bending moments (~30% fleet risk over 20-year design life).
    2. **Pitch Bearings (Blade Root)** — *Very High difficulty (tall crane, strict low-wind window, unbolting and lowering 50–80+ m blade to ground, swapping slewing ring, re-torquing hub bolts).* Oscillatory small-angle loads (~12% 20-year fleet failure rate on heavily loaded sites; prone to false brinelling).
    3. **Yaw Bearing (Nacelle-to-Tower)** — *Extreme difficulty (largest crane class, decoupling and lifting blades, hub, and entire nacelle off tower).* Designed for full 20-year life; ultra-rare failure under normal O&M.
  - **Multi-Day Shift-Based Up-Tower Master/Child Work Orders:**
    4. **Gearbox Bearings (Geared Turbines Only)** — *3–5 sequential daily shift child tickets (most frequent bearing management; 7–15 yr real-world refurbishment window driven by spalling/micropitting across planetary, intermediate, and high-speed stages).*
    5. **Generator Bearings (Drive-End & Non-Drive-End)** — *2–3 sequential daily shift child tickets using nacelle internal service crane, bearing pullers, and induction heaters (vulnerable to stray electrical bearing currents / fluting and shaft misalignment).*
    - **Shift Rotation & Resource Choice:** Daily shift child tickets allow crews to rest or rotate between days without draining a single crew to `0%` stamina. Operators choose between **Plant Workforce** (lower cash cost, skill-sensitive under `BL-110` where `WIND_TECH_1`/`2` carry elevated mistake risk on complex nacelle work) OR **External Specialist Contractor** (higher cost, reliable specialist execution).
- **Technical Notes:** - **Prerequisite (`BL-135`):** Implement after `BL-135` so `{uid}-GBRG-RTD` and direct-drive gearbox exclusions use Phase 1 `SensorDescriptor` + `IsInstalled` predicates, all five hidden bearing wear states and the Stage-3 override counter live in Phase 2 `TurbineInternalState` (compile-time firewall), and `PITCH_BEARING_EXERCISE` + Stage-2 overridable protective trip lockouts plug cleanly into Phase 3's exclusive lifecycle state and `[Flags] TurbineLockoutReason`.
  - **4-Tier OT/SCADA Hierarchy & Chaos Firewall:**
    - Add `{uid}-GBRG-RTD` (`Generator Bearing Temp RTD`, `°C`, `ComponentKey: "generator"`, `ControllerModuleId: $"{turbineId}-IO-GENR"`) to `src/contracts/Domains/SensorCatalog.Turbine.cs` with a 1:1 OEM alert in `SensorOemAlertCatalog.cs` and projection in `ScadaSensorStatusBuilder.Turbine.cs`.
    - Store all five bearing assemblies' true fatigue/spalling/fluting/false-brinelling wear states as `INTERNAL_ONLY` fields on `TurbineUnitState` (extending `BearingMicroPittingStage` in `schemas/domains/turbine.schema.json`), strictly stripped by `ScadaSnapshotProjector.cs`.
    - Ensure all OT/SCADA audit tests pass (zero duplicate OEM alerts, `COMMS_LOSS` cascades from `${turbineId}-IO-GENR` and `${turbineId}-IO-DRVT`, onshore/offshore parity).
  - **Schemas & Persistence (Contract-First):**
    - Extend `schemas/domains/turbine.schema.json`, `schemas/domains/work-emergency.schema.json`, `schemas/runtime/scada-snapshot.schema.json`, and `schemas/runtime/save-game.schema.json` with bearing internal wear states, protective-trip override counter (for Stage 3 seizure escalation), `lastGearboxOilChangeDay`, `lastPitchExerciseDay`, and major bearing Construction Project kinds (`REPLACE_MAIN_BEARING`, `REPLACE_PITCH_BEARING`, `REPLACE_YAW_BEARING`).
    - Supply backward-compatible defaults in `src/persistence/SaveGameMigrator.cs` (and initialize realistic age-scaled starting bearing wear for California's `AGED_LEGACY_FARM` units in `MapPresetLoader.cs`).
  - **Engine Mechanics:**
    - `src/engines/turbine-subsystems/TurbineSubsystemsEngine.Operations.cs` & `.ThermalAndDiagnostics.cs`: Advance deterministic bearing wear via `DeterministicRng` modulated by load, turbulence, dust/heat, missed oil changes / pitch exercises / 30-day compliance, and improper-maintenance hooks (`BL-110` / `BL-111`). Implement remote `PITCH_BEARING_EXERCISE` SCADA command (`ACTION_BTN` lifecycle, ~15–20 min controlled feather stroke, updating `lastPitchExerciseDay`), Stage 2 protective trip/lockout, and Stage 3 catastrophic seizure on repeated operator restart overrides. Gate Gearbox Bearings strictly off for `DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS`.
    - `src/engines/work-fleet-emergency/WorkFleetEmergencyEngine.WorkOrders.cs` & `.WorkOrderLinks.cs`: Add Master/Child shift-based multi-day work order templates (`pw-gearbox-bearing-overhaul` / `ec-gearbox-bearing-overhaul`, `pw-generator-bearing-swap` / `ec-generator-bearing-swap`, `pw-gearbox-full-oil-change` + fleet sweep) in `data/dispatch/dispatch-catalog.json` / `DispatchCatalog.cs`. Fold bearing lube, seal/bolt, and shaft grounding brush inspection findings into `pw-routine-compliance` and `pw-gearbox-oil-flush`.
    - `src/engines/work-fleet-emergency/WorkFleetEmergencyEngine.ConstructionAndLogistics.cs`: Extend `ConstructionProjectKind` to support turbine major bearing crane replacements (reusing crane/jack-up vessel mobilization, wind/wave weather windows, and LOTO isolation).
  - **UI Touchpoints:**
    - `src/ui/Helpers/InspectionTrackerCatalog.cs`: Add built-in fleet-groupable rows for **Gearbox Full Oil Change** (geared only; interval auto-extended when `HasOilDebrisMonitor` is true) and **Pitch Bearing Full-Stroke Exercise Cycle**.
    - `src/ui/TurbineDetailWindow.xaml(.cs)` & `TurbineDetailViewModel`: Add remote `Pitch Exercise` `ACTION_BTN` (plus fleet-level action where appropriate) and surface `{uid}-GBRG-RTD` alongside existing CMS/RTD channels on `Components & CMS`.
    - `src/ui/FarmExpansionWindow.xaml(.cs)` / `NewProjectWalkthroughWindow.xaml(.cs)`: Expose Main Shaft, Pitch, and Yaw bearing replacement projects cleanly in the Construction hub (`BL-100`).
  - **Verification:** Add headless deterministic tests verifying: (1) all five bearing wear states stay stripped from `ScadaSnapshot`, (2) `{uid}-GBRG-RTD` passes 4-tier OT/SCADA audits and rises with generator bearing wear, (3) Gearbox Bearings & Oil Change tracker are absent on direct-drive models and interval auto-extends with continuous CMS filtration, (4) remote `Pitch Exercise` strokes blades and resets false-brinelling wear/inspection timer, (5) Stage 1 -> Stage 2 protective trip -> Stage 3 seizure only after repeated restart overrides, (6) multi-day Master/Child Work Orders allow shift rotation and Plant vs. Contractor choice, and (7) Main/Pitch/Yaw Construction Projects respect crane/jack-up wind gates and restore bearing health cleanly.
  - **DTU Metal Fatigue Synergy (Lecture 16):** Consider tying cyclic S-N metal fatigue on tower, foundation, and blade-root bolts (accelerated by high turbulence, corrosion/moisture, or improper torque during major bearing/hub servicing under `BL-110`) into routine compliance and bearing inspection findings so cracks can be caught prior to brittle fracture.

### ✅ `[BL-137]` Enhanced Multi-Loop Turbine Cooling Mechanics, Subcomponent SCADA Controls/Sensors/Jobs & Model-Authentic CoolerTops

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Don't tell me all 14 of my modeled turbines cool off with the exact same imaginary ceiling fan, <b>BUT</b> right now thermal management is way too generic and skips real multi-loop circuits, model-authentic external <code>CoolerTop</code> hardware, and SCADA subcomponent overrides, <b>THEREFORE</b> upgrade cooling into a model-authentic multi-loop architecture with real CoolerTop assemblies, 4-tier sensors, manual overrides, and targeted maintenance jobs—because when a nacelle cooks itself, I want to crank the cooling loops myself!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** High
- **Completed:** 2026-12-28
- **Details:** Upgrade WindPark's turbine thermal management (building on `BL-064`'s nacelle cooling classes and ambient derating) into a realistic, inspectable **multi-loop cooling architecture** grounded in the real-world engineering of WindPark's **14 modeled turbines**, complete with model-authentic external **CoolerTop®** hardware, SCADA subcomponent overrides, 4-tier OT/SCADA sensors, and targeted maintenance jobs:

  ### 1. Model-Authentic External CoolerTops (Verified Real-World Models Only)
  Strictly follow real-world OEM documentation — include external roof-mounted radiators **only** on modeled turbines whose real-life counterparts clearly use them, and exclude all unclear or internally cooled models:
  - **Verified Factory CoolerTop® / External Roof-Radiator Models (7 of 14):**
    - *Vestas CoolerTop® (passive free-flow wind-driven rear-nacelle radiator, zero fan draw):* `Vestas V110-2.2 MW` (`starter-low-wind-2p2mw`), `Vestas V136-3.6 Cold-Climate` (`cold-climate-dfig-3p6mw`), `Vestas V126-4.2 Class IA` (`high-wind-class1-4p2mw`), `Vestas V172-7.5 MW Mega` (`mega-onshore-7p5mw`, EnVentus).
    - *External Top-Mounted Closed-Loop Liquid-to-Air Radiator:* `GE Cypress 6.1-158` (`direct-drive-6mw`), `Siemens Gamesa SG 6.0-154 Offshore` (`offshore-starter-6mw`, `LiquidLink®` sealed roof radiator), `Siemens Gamesa SG 18-260 Offshore Mega` (`offshore-mega-18mw`, SG DD offshore closed-loop external radiator lineage).
  - **Explicitly Excluded — No External CoolerTop (7 of 14):**
    - `Vestas V52-850 kW` (legacy pre-CoolerTop), `GE 1.5sle` (legacy internal/rear fans), `GE 3.0-127` (integrated/unclear), `Siemens Gamesa SG 4.0-142 Desert` (integrated nacelle cooler/unclear), `GE 9.0-185 Plains Mega` (extrapolated/no OEM spec), `MHI Vestas V164-10.0 MW Offshore` (enclosed marine HVAC/heat-exchanger layout), `GE Haliade-X 15.0 MW Offshore` (internal Heatex closed-loop air-to-air crossflow plate heat exchangers).
  - **High-Temp Extended CoolerTop Upgrade (Evolving `HIGH_TEMP_COOLING` / `RTR-HTC`):**
    - On the 7 verified CoolerTop models, evolve the existing `HIGH_TEMP_COOLING` (`RTR-HTC`) Construction retrofit into the **High-Temp Extended CoolerTop Upgrade** (larger free-flow/external radiator surface area raising ambient thermal margin and providing a distinct visual silhouette hook for `BL-138`).
    - Eligible non-CoolerTop models retain internal/closed-loop high-temp cooling upgrades under `RTR-HTC` without adding an external roof radiator.
  - **CoolerTop Physics & Fouling:** Passive wind-driven CoolerTop rejection scales realistically with local hub wind speed (zero fan parasitic power on Vestas free-flow units), while fin fouling from dust storms, wildfire smoke, pollen, marine salt spray, or rime icing progressively degrades rejection efficiency until cleaned.

  ### 2. Capability-Gated Multi-Loop Cooling Subcomponents
  Differentiate each turbine's active cooling loops by drivetrain archetype and OEM platform (zero ghost loops or sensors on models that lack them):
  1. **Gearbox Oil Cooling Loop** *(geared models only; excluded on `DIRECT_DRIVE_SYNCHRONOUS`)*: Primary & Standby oil circulation pump, oil-to-air heat exchanger fan (or CoolerTop heat rejection), thermostatic bypass valve, and oil cooler fouling.
  2. **Generator Cooling Loop:** Model-appropriate architecture — forced-air blowers (legacy DFIG), sealed air-to-air crossflow plate heat exchangers (Haliade-X offshore), or closed-loop glycol/CoolerTop manifold (Cypress, EnVentus, SG DD offshore).
  3. **Power Converter / IGBT Liquid-Cooling Loop** *(full-converter & modern DFIG)*: Primary & Standby glycol circulation pumps, radiator/CoolerTop heat rejection, expansion pressure, and coolant seepage/degradation.
  4. **Nacelle Ambient HVAC & Intake Damper** *(extending `BL-064`)*: Intake louver damper (`FRESH AIR` / `SMOKE RECIRC`), active chiller (`AUTO` / `ECO-OFF`), and intake filter ΔP.

  ### 3. Standardized SCADA Subcomponent Inspection & Controls (`AUTO` / `MANUAL BOOST` / `STANDBY PUMP`)
  - **Industrial SCADA Control Depth (Anti-Micromanagement):** Each installed cooling loop operates automatically by default (`AUTO`) and exposes realistic, standardized `ACTION_BTN` supervisory overrides:
    - **`AUTO`:** Normal thermostatic/load-coupled pump and fan staging.
    - **`MANUAL BOOST`:** Forces high-speed fan/pump duty to build thermal headroom ahead of or during heat waves / high-load runs (increases parasitic kW draw and subcomponent wear).
    - **`STANDBY PUMP` Switchover** *(on dual-pump oil/glycol loops)*: Remotely transfers flow to the redundant standby pump when the primary pump degrades or trips so operators can keep the turbine generating while a repair crew is dispatched.
    - Preserves existing Nacelle Intake Damper (`FRESH AIR` / `SMOKE RECIRC`) and Active HVAC Chiller (`AUTO` / `ECO-OFF`) controls cleanly.
  - **Inspectable Subcomponent Status:** Operators can inspect per-loop pump state, fan/blower state, radiator/CoolerTop efficiency cues, and active thermal loads cleanly in `TurbineDetailWindow` (feeding directly into `BL-138`'s dedicated Cooling & Thermal sub-page).

  ### 4. 4-Tier OT/SCADA Sensors & Targeted CMMS Maintenance Jobs
  - **Declarative Single-Value Tier-4 Sensors (Capability-Gated):** Add targeted single-value sensors under existing Tier-3 controllers (`{uid}-IO-DRVT`, `{uid}-IO-GENR`, `{uid}-PLC-CONV`, `{uid}-IO-NENV`) with 1:1 OEM alerts and zero duplicates:
    - Gearbox oil cooler flow/pump status & fan contactor/status *(geared models only)*
    - Generator cooling fan/blower status *(existing `{uid}-GEN-COOL` flow enhanced)*
    - Converter glycol loop pressure (`bar`) & pump run status *(existing `{uid}-CONV-COOL` temp enhanced)*
    - External CoolerTop heat-rejection delta-T (`°C`) *(strictly on the 7 verified CoolerTop models)*
  - **Hidden Wear Firewall:** True pump bearing wear, fan motor/contactor wear, coolant seepage rate, and CoolerTop/radiator fin fouling % remain strictly **`INTERNAL_ONLY`** inside `TurbineInternalState` (`BL-135` Phase 2).
  - **Targeted Maintenance Work Orders:** Add realistic CMMS repair and preventive templates in `data/dispatch/dispatch-catalog.json` (integrating with existing `cooling-fan-contactor-chatter` wrench and heat/dust/smoke events):
    - Cooling circulation pump repair / overhaul (gearbox oil or converter glycol pump)
    - Cooling fan motor & contactor replacement
    - Glycol coolant loop pressure test, flush & top-off
    - External CoolerTop / radiator fin wash & thermal inspection
- **Technical Notes:** - **Prerequisite (`BL-135`):** Implement after `BL-135` so every capability-gated cooling sensor uses Phase 1 `SensorDescriptor` + `IsInstalled` predicates (zero 4-file boilerplate, zero ghost sensors on direct-drive or non-CoolerTop models), all hidden pump/fan/CoolerTop fouling wear states live inside Phase 2 `TurbineInternalState`, and thermal trip/derate lockouts align with Phase 3's canonical lockout bitmask.
  - **Schemas, Data Presets & Persistence (Contract-First):**
    - Update `schemas/presets/turbine-model.schema.json` and all 14 `data/turbines/*.json` presets with explicit `coolingArchitecture` capability metadata (`hasFactoryCoolerTop`, `supportsExtendedCoolerTopUpgrade`, `gearboxCoolingKind`, `generatorCoolingKind`, `converterCoolingKind`, `hasDualRedundantPumps`).
    - Update `schemas/domains/turbine.schema.json`, `schemas/common/command-envelope.schema.json` (new `SET_COOLING_LOOP_MODE` / `SWITCH_COOLING_STANDBY_PUMP` commands with `ACTION_BTN` receipts), `schemas/runtime/scada-snapshot.schema.json`, and `schemas/runtime/save-game.schema.json`.
    - Update `data/upgrades/upgrade-catalog.json` (`HIGH_TEMP_COOLING` / `RTR-HTC` copy and model-aware CoolerTop upgrade metadata) and `data/dispatch/dispatch-catalog.json` (new cooling subcomponent repair/wash templates).
    - Add backward-compatible defaults in `src/persistence/SaveGameMigrator.cs`, update paired schema skills, and validate via `uv run tools/schema-validator/validate.py`.
  - **Engine Mechanics (`src/engines/turbine-subsystems/` & `src/engines/work-fleet-emergency/`):**
    - Refactor thermal/cooling simulation in `TurbineSubsystemsEngine.Operations.cs`, `.ThermalAndDiagnostics.cs`, and `.Commands.cs` to compute loop-specific heat rejection, passive wind-coupled CoolerTop dissipation, dust/smoke/salt/ice fin fouling, pump/fan wear under `MANUAL BOOST`, and standby-pump failover.
    - Ensure `cooling-fan-contactor-chatter` wrench and extreme-heat/dust/smoke events couple organically into the real loop subcomponents rather than generic temperature offsets.
    - Wire new cooling Work Order completions in `WorkFleetEmergencyEngine.WorkOrders.cs` and `TurbineSubsystemsEngine.Commands.cs` to clear the targeted pump/fan/coolant/CoolerTop fault and restore hidden health.
  - **UI Touchpoints (Interim & `BL-138` Handoff):**
    - Expose per-loop status and `AUTO` / `MANUAL BOOST` / `STANDBY PUMP` `ACTION_BTN` controls in the existing `Thermal & Env` tab of `TurbineDetailWindow` (and fleet-level boost where appropriate), structured cleanly on `TurbineDetailViewModel` so `BL-138` can promote them into the redesigned Cooling & Thermal sub-page without ViewModel churn.
  - **Verification:** Add headless deterministic tests under `tests/integration/` verifying: (1) only the 7 verified models have factory CoolerTop sensors/hardware and zero ghost CoolerTop or gearbox-cooler sensors appear on excluded/direct-drive models, (2) all new sensors pass 4-tier OT/SCADA audits (`COMMS_LOSS` cascades, 1:1 OEM alerts, zero duplicates), (3) hidden pump/fan/fouling wear stays stripped from `ScadaSnapshot`, (4) `MANUAL BOOST` increases thermal margin + parasitic load, (5) `STANDBY PUMP` failover sustains generation while primary pump awaits repair, (6) CoolerTop fin fouling responds to dust/smoke/salt and clears after fin-wash dispatch, and (7) legacy save migration passes.

### ✅ `[BL-163]` Heated 3-Axis Ultrasonic Anemometer Retrofit & Icing Sensor Quality Degradation

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />I am SO sick of winter storms turning my starter turbines completely blind, <b>BUT</b> right now unheated cup anemometers freeze solid during rime icing, spit out <code>STALE</code> and <code>BAD</code> quality flags, and wreck my yaw and pitch tracking with no upgrade path, <b>THEREFORE</b> model cup anemometer icing degradation and add an installable <code>HEATED_SONIC_ANEMOMETER</code> OEM retrofit that laughs off ice and sharpens local Turbulence Intensity—because my turbines should actually know which way the wind is blowing!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Completed:** 2026-12-28
- **Details:** Model mechanical cup anemometer icing vulnerability on starter/legacy turbines (inspired by DTU Wind Energy Lectures 6-7): during rime/glaze icing events, unheated cup anemometers can freeze and report degraded sensor quality (`STALE` / `BAD` flags), causing sluggish yaw/pitch tracking, lower power capture, or nuisance trips.

  - Add an installable OEM turbine retrofit (**Heated 3-Axis Ultrasonic Anemometer**, `HEATED_SONIC_ANEMOMETER`) that eliminates icing anemometer lockups and sharpens local **Turbulence Intensity (`TI %`)** telemetry accuracy.
  - Surface clean 10-minute mean wind speed, local Turbulence Intensity (`%`), and SCADA sensor quality flags (`GOOD` / `STALE` / `BAD`) without exposing raw spectral or Fourier math.
- **Technical Notes:** Derived from `dist/concepts/windpark-dtu-video-analysis.docx` (Lectures 6-7).

  - **Contract & Catalog Files:** `schemas/domains/turbine.schema.json` (add `HEATED_SONIC_ANEMOMETER` to `installedRetrofits` enum and sensor quality/icing freeze state), `data/upgrades/upgrade-catalog.json`, `src/contracts/Presets/UpgradeCatalog.cs`, `src/contracts/Domains/SensorCatalog.Turbine.cs`, `SensorDescriptors.Turbine.cs`, and `SensorOemAlertCatalog.cs` (respecting 4-tier OT/SCADA hierarchy, single-value sensors, 1:1 OEM alerts, and `COMMS_LOSS` cascades). Update paired domain schema skills and run `uv run tools/schema-validator/validate.py`.
  - **Engine & UI Touchpoints:** `src/engines/turbine-subsystems/TurbineSubsystemsEngine.Operations.cs` and `.ThermalAndDiagnostics.cs` (icing cup-anemometer freeze logic + degraded control response + heated sonic immunity + `TI %` precision), `src/adapters/SnapshotProjector/ScadaSensorStatusBuilder.Turbine.cs` (`STALE`/`BAD` quality projection), and `TurbineDetailViewModel`.
  - **Verification:** Deterministic icing-event test comparing unheated cup vs. heated ultrasonic anemometer quality flags and control impact, plus 4-tier OT/SCADA audit tests.

### ✅ `[BL-162]` Nacelle / Spinner LiDAR Inflow-Preview Retrofit Upgrade (SPINNER_LIDAR_PACK)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Hold everything—I want my turbines to <i>see</i> nasty gusts coming before they slam straight into my expensive blades, <b>BUT</b> right now the Pitch/Yaw PLC only reacts <i>after</i> violent wind gusts and upstream wakes already hammer my bearings and gearboxes, <b>THEREFORE</b> add the installable <code>SPINNER_LIDAR_PACK</code> OEM retrofit so equipped turbines scan inflow ahead of the rotor plane and pre-pitch against gusts—basically giving my fleet laser eyes so they stop breaking!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Completed:** 2026-12-28
- **Details:** Add an installable OEM turbine retrofit (**Nacelle / Spinner-Mounted LiDAR**, `SPINNER_LIDAR_PACK`) inspired by DTU Wind Energy Lecture 8 ('wind speed camera' scanning inflow ahead of the rotor plane).

  - Give equipped turbines a short inflow-preview window ahead of the rotor so the Turbine Pitch/Yaw PLC can pre-pitch against severe wind gusts and upstream wake turbulence, visibly reducing cyclic blade-root strain, gearbox/bearing wear (`BL-114`), and gust-induced nuisance or high-wind trips.
  - Expose a compliant single-value Tier-4 inflow/gust-preview telemetry sensor under the turbine's supervised Tier-3 controller (`ot-scada-hierarchy`) and include `SPINNER_LIDAR_PACK` in `BL-161` Control Group capability signatures where relevant.
  - Keep Doppler optics math completely hidden under the hood; surface clear operational benefits in SCADA telemetry, fault logs, and maintenance wear rates.
- **Technical Notes:** Derived from `dist/concepts/windpark-dtu-video-analysis.docx` (Lecture 8).

  - **Contract & Catalog Files:** `schemas/domains/turbine.schema.json` (add `SPINNER_LIDAR_PACK` to `installedRetrofits` enum), `data/upgrades/upgrade-catalog.json`, `src/contracts/Presets/UpgradeCatalog.cs`, `src/contracts/Domains/SensorCatalog.Turbine.cs`, `SensorDescriptors.Turbine.cs`, and `SensorOemAlertCatalog.cs` (single-value Tier-4 inflow sensor + 1:1 OEM alert + `COMMS_LOSS` cascade). Update paired domain schema skills and run `uv run tools/schema-validator/validate.py`.
  - **Engine & UI Touchpoints:** `src/engines/turbine-subsystems/TurbineSubsystemsEngine.Operations.cs` (gust/turbulence pre-pitch damping multiplier on blade-root strain, wear, and gust trips), `src/engines/work-fleet-emergency/WorkFleetEmergencyEngine.WorkOrders.cs` (retrofit work-order installation), `src/ui/ViewModels/TurbineDetailViewModel.Controls.cs` (retrofit badge/card), and `src/ui/Helpers/TurbineModelVisualCatalog.cs` (optional visual cue).
  - **Verification:** Headless deterministic comparison test (equipped vs. unequipped turbine in gust/wake conditions), 4-tier OT/SCADA audit tests, and schema/save migration round-trip tests.

### ✅ `[BL-168]` Rebalance Blade Pitch Feathering, Spin-Down & Spin-Up Aerodynamic Physics

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />A 300-ton rotor is supposed to spin up and feather like real steel in real air, not a plastic desk fan on a kitchen timer, <b>BUT</b> right now blade feathering, spin-up, and spin-down follow stiff linear ramps that ignore inertia, hub wind speed, icing mass, and actuator slew limits, <b>THEREFORE</b> rebalance pitch feathering around coupled aerodynamic braking, rotational inertia, air density, yaw misalignment, and mechanical braking—so shutting down in a gale actually <i>feels</i> like taming a monster!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Completed:** 2026-12-28
- **Details:** Rebalance the turbine blade pitch feathering program so spin-down, spin-up, and active pitch regulation respond realistically to live physical conditions rather than fixed linear ramps. Explore coupling rotor RPM and rotational inertia, hub-height wind speed, air density/icing mass, drivetrain archetype (geared vs. direct-drive), yaw misalignment, hydraulic/electric pitch actuator slew limits, and mechanical brake engagement so aerodynamic braking during feathering and aerodynamic acceleration during un-feathering behave authentically across operating envelopes.
- **Technical Notes:** Primary engine touchpoints: src/engines/turbine-subsystems/TurbineSubsystemsEngine.Operations.cs (SPINNING_DOWN_PITCH, SPINNING_DOWN_BREAKER, SPINNING_DOWN_BRAKE, STARTING_BRAKE_RELEASE, STARTING_GRID_SYNC, normal pitch control), src/engines/turbine-subsystems/TurbineSubsystemsEngine.ThermalAndDiagnostics.cs (ComputeSpinDownStageTicks, ResolveNominalInertiaTicks, ComputeSpinDownBrakeTicks), and src/contracts/Domains/DomainStates.cs (PitchAlgorithmCatalog). Keep UI pitch gauges (TurbineStatusGaugesControl.cs, TurbinePositionDialsControl.cs, GaugeVisualSmoother.cs) cleanly decoupled so they reflect true engine pitch curves without hardcoded ramps. Coordinate with BL-151 (sub-tick actuation timing) and BL-136 (wind dynamics) if scheduled together. Add deterministic headless regression tests covering low/high wind, low/high initial RPM, direct-drive vs. geared inertia, and emergency vs. normal spin-down/spin-up.

### ✅ `[BL-136]` Realistic Wind Dynamics Subsystem, Wind-Style Boundary Transitions, Weather/Chaos Messaging Refactor & Debug Wind Controls

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Come on, this is a <i>wind</i> power plant sim—the wind needs to behave like real weather instead of a twitchy random-number generator, <b>BUT</b> right now wind just crawls along linear ramps with noisy direction jitter while Chaos events awkwardly shove numbers around, <b>THEREFORE</b> build a low-overhead Wind Dynamics subsystem inside <code>WeatherSiteEngine</code> with natural wind-style boundary transitions, cleaner event requests, and debug wind controls—because I demand believable gusts, not TV static!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** High
- **Completed:** 2026-12-28
- **Details:** Evolve WindPark's wind simulation beyond uniform linear ramps and noisy direction jitter into a realistic, low-overhead **Wind Dynamics subsystem** housed inside Engine 1 (`WeatherSiteEngine`), while preserving the master Weather Engine's ownership of all broader environmental hazards and refactoring how Chaos Events and Wrenches request weather or wind shifts:

  ### 1. Lightweight Wind-Style State Machine & Natural Boundary Transitions
  - **Low CPU / Memory Footprint by Design:** Do not simulate micro-scale turbulent breezes or CFD fields. Model a compact catalog of realistic **Wind Styles** (e.g., *Smooth Prevailing Corridor*, *Gentle Thermal/Desert Lull*, *Diurnal Coastal Sea-Breeze Reversal*, *Synoptic Frontal Passage*, *Pre-Frontal Gusty Outflow*, *Thunderstorm / Squall-Line Gust Front*, *Sustained Marine / Lakes Gale*, *Downslope / Santa Ana Foehn*), driven by a small deterministic state machine and bounded wind-shift queue.
  - **Authentic Boundary Shifts Between Wind Styles:** Model explicit transition state (`currentStyle -> targetStyle`, transition duration, easing profile, and directional shift rate) so transitions feel physically grounded:
    - *Prevailing Wind -> Wind Lull:* Gradual S-curve deceleration, subsiding gust spread, and gentle directional drift.
    - *Strong Southerly Wind -> Pre-Thunderstorm Gust Front:* Sharper ramp in gust spread and turbulence intensity, abrupt directional veer/backing ahead of the convective line, and convective downdraft pulses.
    - *Frontal Passage / Sea-Breeze Reversal:* Coherent multi-hour directional rotation paired with smooth speed re-anchoring rather than instant jumps or random walk jitter.
  - **Deterministic Wind Queue & Forecast Integration:** Maintain a compact, bounded internal wind-shift queue coordinated with the 7-day rolling synoptic weather queue so upcoming wind transitions feed seamlessly into NWS 72-hour forecast briefings and the 24-hour Market/Wind Forecast chart.
  - **Design Consideration: Diurnal Atmospheric Stability & Nocturnal Low-Level Jets (DTU Lecture 4):** Consider modeling clear-night boundary-layer cooling that produces nocturnal low-level jets (elevated hub-height wind speeds combined with steeper vertical wind shear and directional veer overnight just as wholesale spot prices dip), creating natural gameplay synergy with overnight BESS charging and `BL-161` Night Control Group programs.

  ### 2. Master Weather Engine Coordination & Event/Wrench Messaging Refactor
  - **Preserve 5-Engine Architecture:** Keep Wind Dynamics as a clean, dedicated subsystem/module inside `src/engines/weather-site/` (splitting the 2,109-line `WeatherSiteEngine.cs` into coarse cohesive modules) rather than adding a 6th top-level engine.
  - **Master Weather Engine Scope Retained:** `WeatherSiteEngine` continues to own all environmental phenomena — rain, snow/icing, thunderstorms, lightning, tornadoes, hurricanes/nor'easters, rough offshore seas, wildfire smoke, heat waves, dust storms, NWS Watches/Advisories/Warnings, road/crane gates, and weather forecasting.
  - **Unified Event & Wrench Weather/Wind Shift Contract:** Consolidate the legacy `_activeEvent` (`WeatherEventMode`) state machine and `InternalWeatherQueue` into one coherent weather/wind pipeline. Refactor how Chaos Events and Wrenches call for weather or wind changes so they emit a single structured internal message (`INTERNAL_WEATHER_SHIFT_REQUEST` / unified `INTERNAL_WEATHER_QUEUE_PUSH`) specifying target wind style, transition profile, and environmental hazard overlays — letting the Wind Dynamics and Master Weather subsystems execute realistic ramp-in, peak, and ramp-out curves automatically.

  ### 3. Strict SCADA Visibility Firewall & Expanded Debug Wind Controls
  - **Internal-Only Wind State Machine:** Wind style identifiers, active boundary-transition state, easing parameters, and the wind-shift queue remain strictly **`INTERNAL_ONLY`** inside `WeatherInternalState` (`BL-135` Phase 2). Players experience wind behavior organically through live Met Mast / LiDAR / nacelle anemometers, wind vanes, turbulence readings, wake cones, NWS bulletins, and Market wind forecasts.
  - **Expanded Debug Menu Controls:** Expand the SCADA Debug Weather menu (`DEBUG_SET_WEATHER` / `DEBUG_SET_WIND_STYLE`) so developers and testers can switch active wind styles (including gentle lull, prevailing, pre-storm gust front, frontal veer, gale, etc.) and observe realistic boundary transitions on demand without breaking determinism.
- **Technical Notes:** - **Prerequisite & Build-Order Sequencing:**
    - **`dependsOn: ["BL-135"]`:** Implement after `BL-135` Phase 2 so all internal wind-style, transition-curve, and wind-shift queue fields live directly inside `WeatherInternalState` (compile-time firewall with zero manual projector stripping).
    - **Sequenced Ahead of `BL-088`:** Complete before `BL-088` (Full Event & Wrench Catalog Parity Audit) so all 41 Events and 34 Wrenches are audited and aligned against the unified weather/wind shift messaging contract in one pass.
    - **Downstream Synergy:** Realistic directional veers, gust fronts, and lulls directly enrich `BL-134` (Realistic Turbine Yaw Slew & Alignment) and `BL-111` (Yaw Brake & Motor wear).
  - **Coarse Module Split Under `src/engines/weather-site/`:**
    - `WeatherSiteEngine.cs` is currently 2,109 lines (past the ~2,000-line split threshold). Refactor cleanly into coarse partial/internal modules: e.g., `WeatherSiteEngine.cs` (master environmental loop, hazards, NWS alerts, sensors), `WindDynamicsSubsystem.cs` (wind styles, easing/boundary transition math, bounded wind-shift queue), and `WeatherSiteEngine.QueueAndForecast.cs` (7-day rolling synoptic queue & Chaos handoff ingestion).
    - Zero cross-engine imports; all randomness MUST use dedicated substreams (`input.Rng.DeriveSubstream("wx-wind-dynamics")`). Avoid per-tick heap allocations or LINQ inside the wind transition evaluator (verify against `BL-122` / `tools/Profile-WindPark.ps1` budgets).
  - **Schemas & Persistence (Contract-First):**
    - Update `schemas/domains/weather-site.schema.json` (add `WindStyleKind`, `WindTransitionProfile`, `WindDynamicsInternalState` inside `WeatherInternalState`), `schemas/common/command-envelope.schema.json` (extend `DEBUG_SET_WEATHER` payload or add `DEBUG_SET_WIND_STYLE` for `DEBUG_TOOLS` issuer), and `schemas/runtime/save-game.schema.json`.
    - Add backward-compatible defaults in `src/persistence/SaveGameMigrator.cs` and update paired schema skill documentation; run `uv run tools/schema-validator/validate.py`.
  - **Chaos Engine & Event/Wrench Refactor:**
    - Audit and unify `src/engines/chaos-engine/ChaosEngine.cs` weather/wind triggers (e.g., `localized-gust-front`, `sudden-wind-direction-veer`, `derecho-squall-line`, `canyon-microburst-shear`, `dry-santa-ana-wind-event`, `atlantic-noreaster-cyclone`, `passing-convective-thunderstorm`) to dispatch structured wind-style & weather-shift envelopes into `WeatherSiteEngine` instead of one-off immediate overrides.
  - **UI Touchpoints:**
    - Expand the Debug Weather menu in `src/ui/MainWindow.xaml(.cs)` / `ScadaMainViewModel.Commands.cs` with explicit Wind Style selection actions (immediate test transition vs. scheduled shift).
    - Ensure `NwsWeatherBulletinFormatter.cs` and the Market/Wind Forecast chart reflect queued wind-style regimes naturally without leaking internal enum names.
  - **Verification:** Add deterministic headless tests under `tests/integration/` verifying: (1) smooth S-curve deceleration from Prevailing -> Lull vs. sharp gust-spread & directional veer ramp from Prevailing -> Pre-Thunderstorm Gust Front, (2) identical seeded replay determinism across fast-forward multi-day runs, (3) Chaos weather/wind shift messages transition cleanly and return to biome baseline without abrupt wind-speed teleports, (4) `WeatherInternalState` wind-style fields remain 100% stripped from `ScadaSnapshot` (Chaos Firewall green), (5) legacy save migration round-trip passes, and (6) 48-turbine fast-forward CPU/allocation profile shows zero regression.

### ✅ `[BL-155]` Dynamic ATS / Station Auxiliary Bus Load Aggregation (HVAC, Heaters, Cooling & Float Charge)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Running nacelle heaters, BESS chillers, transformer fans, and UPS float chargers definitely isn't free electricity, <b>BUT</b> right now my black-start BESS, backup diesel headroom, and station UPS don't dynamically feel every real auxiliary consumer pulling power across the plant, <b>THEREFORE</b> aggregate every live station auxiliary load into <code>StationAuxLoadKw</code> so the ATS, diesel generator, and UPS discharge actually sweat when the whole plant is drawing juice!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** ⚪ Low
- **Approximate Effort:** Medium
- **Completed:** 2026-12-28
- **Details:** Sum real dynamic station auxiliary consumers into PlantBessGridState.StationAuxLoadKw (turbine nacelle/yaw/pitch heaters, BESS container HVAC/chiller draw, main transformer ONAF cooling fans, SCADA/lighting/security baseline, and UPS float-charging demand) so Grid, BESS Black-Start, Diesel (and its remaining BESS-charging headroom), and UPS discharge all respond dynamically to real plant aux usage.
- **Technical Notes:** Build on the centralized StationAuxLoadKw + UpsFloatChargeLoadKw pipeline in PlantBessGridEngine.cs, DispatchPricingPolicy (src/contracts/Domains/DispatchContracts.cs), and schemas/domains/plant-bess-grid.schema.json (auxiliaryBus.stationLoadKw).

### ✅ `[BL-144]` On-Demand Deterministic Automated Playtester Script (Debug Functions & Save-Fixture Multi-System Integration Runner)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Hand-testing every single storm, blackout, and LOTO edge case after every code edit is way beneath my pay grade, <b>BUT</b> right now we lack a repeatable zero-token runner that hammers all coupled engines automatically end-to-end, <b>THEREFORE</b> build an on-demand deterministic automated playtester supporting debug-driven scenarios and save fixtures—so a script can break my wind plant for me before anything ships!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Completed:** 2026-12-28
- **Details:** - Build a repeatable, **zero-token**, on-demand automated playtester script/harness that exercises WindPark end-to-end across all coupled systems (Weather, Turbines, BESS/Switchyard/Grid, Work Orders/LOTO/Crews, Alarms/Sensors, and Emergency flows) to verify that impactful code changes have not introduced unintended play behavior.
  - Support three scenario starting modes:
    1. **Debug-Driven Scenarios:** Boot from a map preset and use canonical debug commands (`CommandIssuer.DEBUG_TOOLS` — weather shifts, faults, security/grid events) alongside scripted operator commands (`CommandIssuer.PLAYER_OPERATOR`).
    2. **Pre-Created Save-File Scenarios:** Load frozen pre-created save fixtures (building on `BL-119`'s save fixtures) representing mid-game/crisis plant states and execute scripted operator response plans.
    3. **Catalog-Embedded Event & Wrench Playtest Procedures:** Allow any Event or Wrench spec under `docs/catalog/{events,wrenches}/**/*.md` to declare an optional `playtestProcedures:` frontmatter list so an automated runner automatically discovers and executes every spec that defines a procedure, verifying expected outputs end-to-end.
  - **Minimal Declarative Step DSL (Avoid Brittle Tick Counts):** Define procedures with a compact set of primitives — `setup` (`mapId`, `seed`, `minutesPerTick`, `initialWindMps`), `triggerSelf` (injects the owning Event/Wrench via `INTERNAL_DEBUG_CHAOS_TRIGGER`), `runUntil` (wait up to `maxTicks` for an alarm, state predicate, or `workOrderCompleted`), `runTicks` (e.g., hold 60 ticks post-suppression to prove zero re-ignition), `command` (`PLAYER_OPERATOR` actions such as `IDLE`, breaker open, LOTO, and Emergency/OEM dispatches), and `assert` (explicit expected outputs such as `alarmCount(...)`, `bess.*`, `substation.*`, `turbine[0].*`, plus automatic global checks for Chaos Visibility Firewall integrity, unexpected false-dispatch fines, and zero NaN/stuck states).
  - **Initial Representative Starter Set (Incremental Rollout):** Start with 3–4 representative specs rather than the entire catalog at once — `bess-thermal-runaway-cascade` (early `IDLE`+LOTO cooling, and `FIRE-402` → Fire quench → 60-tick zero re-ignition → `ec-bess-oem-service` recovery), `regional-grid-blackout` (UPS/ATS diesel ride-through → `GRID-112` auto-restoration), and 1 turbine Event/Wrench (e.g., `yaw-brake-drag-heat-cascade` or an `OT_CONTROLLERS` wrench testing LOTO escape/recovery) — expanding coverage later alongside `BL-088`.
  - Emit a concise, readable pass/fail summary and behavioral assertion report (expected vs. actual operational states, alarms raised/cleared, work order completions, power/financial sanity, Chaos firewall integrity, and zero stuck transitions) runnable on demand via CLI before/after risky changes.
  - Explicitly distinct from `BL-089` (`HOLD` — Autonomous *Agentic* LLM Playtester): this item is deterministic, fast, zero-token, and immediately runnable as a developer verification tool, while also establishing a reusable headless driver foundation for `BL-089` later.
- **Technical Notes:** - **Catalog Pipeline & Release Hygiene (`docs/catalog/{events,wrenches}/`, `tools/catalog-generator/generate_presets.py`, `tools/schema-validator/validate.py`):** Extend `generate_presets.py` to strip `playtestProcedures` from player-shipped `data/{events,wrenches}/*.json` (keeping release ZIPs free of dev scripts/spoilers per `tools/publish-release.ps1`) and emit a single dev-only generated manifest (e.g., `tests/fixtures/playtest-procedures.json`), validated against a dedicated schema by `validate.py`.
  - **Dual Auto-Discovery Execution (`src/headless/`, `tests/`, `tools/`):** Use an explicit, AOT-safe state-path evaluator (no reflection/dynamic scripting) shared between an xUnit `[Theory]` test class (auto-running every Event/Wrench procedure in CI with zero per-spec C# boilerplate) and an on-demand `WindPark.Headless --playtest [filter]` CLI mode (plus PowerShell/Python wrapper). Reuses `SimulationOrchestrator`, `SaveGameSerializer`, `MapPresetLoader`, and `CommandEnvelope` (`CommandIssuer.DEBUG_TOOLS` / `PLAYER_OPERATOR`).
  - **Invariants:** Enforce strict determinism (fixed `masterSeed`), zero writes to real player `%LOCALAPPDATA%` save slots, Chaos Visibility Firewall assertions on every sampled tick, and strict exclusion of playtester scripts/fixtures/manifests from player release packages.
  - **Docs & Verification:** Document on-demand usage in `docs/dev/PLAYTESTING.md` and `docs/dev/DEVELOPER_TOOLS_AND_FLAGS.md`; add regression tests verifying the runner catches injected behavioral regressions.

### ✅ `[BL-170]` Add Missing Weather/Moisture SCADA Alarms (Heat, Smoke, Nacelle Moisture) and Fix Ground-Fault Breaker & Plant Banner Parity

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Whoa, if California is roasting in a 45 C heatwave with choking smoke and soggy nacelles, my SCADA board better scream bloody murder, <b>BUT</b> right now that crisis scenario stays silent on site heat, smoke, and nacelle moisture while ground-fault breakers and the plant banner drift out of sync, <b>THEREFORE</b> wire up 1:1 OEM alerts like <code>WX-204</code> and <code>WX-404</code> on <code>MET-001-TEMP</code> plus smoke and moisture alarms and fix breaker and banner parity—because I refuse to learn my plant is burning from the evening news!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Completed:** 2026-12-28
- **Details:** Add the missing SCADA alarms discovered while reviewing the California crisis scenario (`california-crisis-cascade` on `california-coastal-basin`) and fix two related state/reporting bugs found in the same run.

  Issues and proposed solutions:
  1. **Site ambient temperature / heat-wave OEM alarms (`MET-001-TEMP`):** Add 1:1 OEM alerts to `MET-001-TEMP` (`WX-204` Warning at `>= 35.0 C`, `WX-404` Critical at `>= 45.0 C`, and optional cold-band parity `WX-205` Warning at `<= -15.0 C`) and add edge-triggered threshold checks in `WeatherSiteEngine` (respecting sensor health and `MET-001-RTU` `COMMS_LOSS`). This ensures site-level heat waves raise an alarm explaining fleet-wide ambient thermal derating instead of only raising individual `YAW-201` turbine warnings.
  2. **Wildfire smoke plume (`WX-209`) and dust storm (`WX-208`) threshold-driven emission:** Move `WX-209` and `WX-208` out of being exclusive to Chaos Event handlers in `WeatherSiteEngine` by adding continuous threshold-crossing checks on `SmokePlumeDensityRatio` and `DustStormIntensityRatio` (with deduplication so Chaos Events, NWS queue entries, and `SET_WEATHER` `SMOKE_PLUME` / `DUST_STORM` presets all emit once without duplicates). During planning, decide whether to add a dedicated single-value Tier-4 particulate/air-quality sensor on `MET-001` (`MET-001-RTU`) to back `WX-209` / `WX-208` 1:1 or keep them as non-sensor regional advisories.
  3. **Nacelle moisture ingress OEM alarm (`MOIST-201` on `TUR-XXX-MOIST-PRB`):** Define a 1:1 OEM alert `MOIST-201` (Warning, `>= 78% RH` / Wet Alert) on `MOIST-PRB` (wired to Tier-3 `{uid}-IO-NENV`) and emit `MOIST-201` whenever `NacelleMoistureAlert` transitions `false -> true` across both natural seal-degradation ground-fault triggers and `DEBUG_INJECT_TURBINE_FAULT`, while honoring `MOIST-PRB` sensor health and `IO-NENV` `COMMS_LOSS`.
  4. **Force MV unit breaker open on `GroundFaultTrip`:** Add `TurbineLockoutReason.GroundFaultTrip` to `TurbineLockoutPolicy.ForcedOpenBreakerMask` and open `BreakerClosed = false` immediately on `GROUND_FAULT` protective trips (including `DEBUG_INJECT_TURBINE_FAULT`) so unit telemetry no longer shows `BREAKER: BRK: CLOSED` alongside `Electrical ground-fault protection trip. Breaker open.`.
  5. **Plant-wide top status bar accuracy (`ALL PLANT SYSTEMS NOMINAL` contradiction):** Update `ScadaMainViewModel.UpdateOnlinePlantStatusBar` (coordinating with `BL-159`) so fault-tripped turbines, active critical/warning alarms, and severe heat/smoke conditions cannot fall through to `PLANT ONLINE ... ALL PLANT SYSTEMS NOMINAL`.
- **Technical Notes:** Target files:
  - `src/contracts/Domains/SensorDescriptors.WeatherAndSecurity.cs`: add `MET-001-TEMP` OEM alerts (`WX-204`, `WX-404`, optional `WX-205`).
  - `src/engines/weather-site/WeatherSiteEngine.cs`: add ambient temperature threshold checks (near lines 716-835) and threshold-driven `WX-209` / `WX-208` emission unifying Chaos handlers (lines 1093-1135) and `SET_WEATHER` presets (lines 385-398).
  - `src/contracts/Domains/SensorDescriptors.Turbine.cs`: add `MOIST-PRB` OEM alert `MOIST-201` (near lines 765-784; note `SEAL-201` is already used by Chaos latent seal defects, so use `MOIST-201`).
  - `src/engines/turbine-subsystems/TurbineSubsystemsEngine.cs` (lines 954-983) and `src/engines/turbine-subsystems/TurbineSubsystemsEngine.Commands.cs` (lines 2859-2875): emit `MOIST-201` on `NacelleMoistureAlert` transition and open `BreakerClosed = false` immediately on `GROUND_FAULT`.
  - `src/contracts/Domains/TurbineLockoutContracts.cs`: add `TurbineLockoutReason.GroundFaultTrip` to `TurbineLockoutPolicy.ForcedOpenBreakerMask` (lines 79-84).
  - `src/adapters/Session/SensorAlertHistoryStore.cs` and `src/ui/Audio/ScadaAlarmAudioClassifier.cs`: map `WX-204` / `WX-205` / `WX-404` and `MOIST-201`.
  - `src/ui/ViewModels/ScadaMainViewModel.cs`: update `UpdateOnlinePlantStatusBar` (lines 1756-1850).
  - `tools/demo-screenshots/scenarios/california-crisis-cascade.json` and `dist/demo-saves/california-crisis-cascade.save.json`: regenerate demo save after implementation to confirm all expected alarms and open breaker state appear.

  Cross-references:
  - `BL-159`: coordinate top-banner priority logic with `Review and Standardize SCADA Status Message Prioritization Across All Consoles` to avoid duplicate or conflicting status ladders.

  Verification plan:
  - Add deterministic unit/integration tests for `WX-204` / `WX-404`, `WX-209` / `WX-208` across both Chaos and `SET_WEATHER` paths, `MOIST-201` emission and `COMMS_LOSS` suppression, `GroundFaultTrip` forcing `BreakerClosed = false`, and `ScadaStatusBarTests`.
  - Run `uv run tools/schema-validator/validate.py` and 4-tier OT/SCADA audit tests (`GoldenSensorAndCommsLossParityTests`, `SingleValueSensorAuditTests`).

  **Completed & Verified:** Added `MET-001-SMOKE` (1:1 `WX-209`) and `MET-001-DUST` (1:1 `WX-208`) single-value Format A Tier-4 sensors under `MET-001-RTU`, added `WX-204`/`WX-404`/`WX-205` to `MET-001-TEMP`, added `MOIST-201` to `MOIST-PRB` (`{uid}-IO-NENV`), implemented edge-triggered threshold checks and unified Chaos/`SET_WEATHER` deduplication in `WeatherSiteEngine.cs`, added `GroundFaultTrip` to `TurbineLockoutPolicy.ForcedOpenBreakerMask` with immediate `BreakerClosed = false` and `MOIST-201` transition emission in `TurbineSubsystemsEngine(.Commands).cs`, updated `SensorAlertHistoryStore.cs`, `ScadaAlarmAudioClassifier.cs`, and `ScadaMainViewModel.UpdateOnlinePlantStatusBar`, added `tests/Integration/Bl170WeatherMoistureAndBreakerTests.cs`, and updated locked golden hashes (`Weather` 26→28 across all 4 maps). Demo save regeneration deferred (no generator script present in `tools/demo-screenshots/`).

### ✅ `[BL-167]` Audit All SCADA Annunciator Panels, Lamps & Indicators for IEC 60073 4-Color Parity

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Look at my control room, people—it's supposed to look like an IEC 60073 industrial SCADA desk, not a discount holiday display, <b>BUT</b> right now annunciator panels, lamp banks, breaker LEDs, and status dots across windows don't share one strict 4-color standard, <b>THEREFORE</b> audit every indicator across all WPF consoles and renderers so Red, Yellow, Green, and White carry identical meaning everywhere—because guessing what a blinking lamp means is how blackouts start!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Completed:** 2026-12-28
- **Details:** Audit every annunciator panel, lamp bank, breaker/switch LED, and status indicator dot across WindPark WPF windows and renderers so all color semantics match the IEC 60073 4-color standard established in BL-166 Rev 8 and documented in docs/ui/scada-design-system.md (Red = alert/emergency/fault/lockout, Yellow = warning/abnormal/isolated/backup active, Green = expected nominal/energized/healthy, White = benign ON / neutral mode).
- **Technical Notes:** Target surfaces to audit: MainWindow, BessGridControlWindow, BessControlsWindow, SwitchyardOneLineRenderer, TurbineMimicRenderer, TurbineSwitchingRenderer, TurbineDetailWindow, SensorDetailWindow, and DispatchOrderWindow. Enforce flat solid colors (zero gradients/glows), dimmed color-keyed off dots, constant regular-weight (400) label text in lamp lists, dark neutral annunciator faceplates in WinCC Light (#2E353E with #E5EBF1 text) so lit White lamps render pure #FFFFFF with identical cross-theme safety interpretation, and force all live lamps off during COMMS_LOSS. Add WPF visual regression checks across both Graphite Dark and WinCC Light themes.

  **Completed & Verified:** Audited all annunciator panels, lamp banks, and LED indicators across target windows and renderers (confirmed zero unintended gradients/glows on any annunciator/lamp surface and TurbineDetailWindow's 20-lamp UNIT ANNUNCIATOR already matches IEC 60073 + COMMS_LOSS force-off). Migrated `BessGridControlWindow.xaml` legend dots, `BessGridControlViewModel(.Switchyard).cs` control-power lamps (cached frozen brushes + Tier-3 `COMMS_LOSS` force-off), and `SwitchyardOneLineRenderer.cs` `AddLedDot` (plus cleared `BES-AUX` LED dot spacing) to flat IEC 60073 Green/Yellow/dimmed-off palette. Added `tests/WindPark.UI.Tests/Iec60073AnnunciatorParityTests.cs` with dual-theme 96-DPI visual capture inspection via `read_file`. Verified 5/5 tests pass.

### ✅ `[BL-158]` Align All Mimics, One-Lines & SCADA UI Thresholds to Tag-Driven Single Source of Truth

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />My mimic should NEVER sit there glowing green while my alarm table is having a total meltdown, <b>BUT</b> right now mimics, electrical one-lines, and SCADA cards still hide hardcoded magic thresholds instead of pulling from Tier-4 sensor tags and masking <code>COMMS_LOSS</code>, <b>THEREFORE</b> migrate every mimic, cutaway, wake map, and UI card to pure tag-driven evaluators with interpolated OEM metadata and a CI audit gate—so there is one single source of truth and zero lying gauges!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Completed:** 2026-12-28
- **Details:** Migrate all WindPark mimics, electrical one-lines, orthographic turbine cutaways, site wake map, and supporting SCADA UI cards to the WindPark Mimics & One-Lines engineering standard: tag-driven Tier-4 sensor severities, shared pure flow-state evaluators, full Tier-3 COMMS_LOSS masking, interpolated OEM alert condition metadata, and an automated CI audit test preventing future magic-threshold drift. Align closely with BL-121 when adding individual component breakers to the Plant & Grid Mimic.
- **Technical Notes:** Verified known issues to resolve (zero .agents/ or local-path references):

  1. TurbineMimicModel.cs / TurbineMimicRenderer.cs / TurbineSwitchingRenderer.cs:
     - Zero COMMS_LOSS / PlcHeartbeatOk masking: when {uid}-PLC-CONV, {uid}-IO-DRVT, {uid}-PLC-YAWN, etc. time out or watchdog-fault, the cutaway and switching one-line still display raw telemetry values instead of --- / COMMS LOSS and amber dashed styling.

  2. SwitchyardOneLineRenderer.cs:
     - Asset tiles (SUB-001, BES-001, UPS-001, ATS-001, GEN-001) do not mask live telemetry (SoC %, Fuel %, Batt V, ENERGIZED) on Tier-3 RTU/PLC COMMS_LOSS; only the control-power LED dots check BreakerControlPowerEvaluator.
     - Duplicates Aux/BESS/Grid flow-state logic (upsFeedLive, genFeedLive, bessFeedLive, auxBusLive, gridToAts, upsToAts, dieselToAts, bessToAts, atsToUps, atsToBess, standby flows, and hardcoded 100.0, 400.0, 8.0, 10.0, 99.9, 0.01) separately from PlantGridMimicModelBuilder.BuildAuxBusModel.
     - Rebuilds the full WPF visual tree on every Render() call with no dirty-check render key or static/animation layer split.

  3. PlantGridMimicModel.cs & PlantGridDiagramRenderer.cs:
     - Analog status checks still evaluate raw fields (MainXfmrTopOilTempC, MaxTempC, CellHealthPct, SocPct, UpsChargePct) rather than consuming evaluated Tier-4 sensor SensorThresholdSeverity (missing per-sensor fault/glitch/comms-loss propagation).
     - CommsLoss checks only cover SUB-001-RTU-XFMR, SUB-001-IED-POI, BES-001-PLC-BMS, and BES-001-PLC-PCS; missing UPS-001-PLC, ATS-001-PLC, GEN-001-RTU-AUX, and FDR-00X-IED COMMS_LOSS masking on Aux and Feeder tiles.
     - Extract a shared Aux/Switchyard flow-state evaluator into src/adapters/SnapshotProjector/ (parallel to BreakerControlPowerEvaluator) so PlantGridMimicModel and SwitchyardOneLineRenderer share one single source of truth.

  4. SiteWakeMapRenderer.cs:
     - Align turbine COMMS_LOSS, PlcHeartbeatOk, and state classification with shared projection helpers instead of independent raw-field checks.

  5. SensorDescriptors.PlantAndBess.cs, SensorDescriptors.Turbine.cs, SensorDescriptors.WeatherAndSecurity.cs:
     - Replace hand-typed OemAlerts condition string literals (>= 82.0 °C, >= 105.0 °C, >= 120 ppm H₂, >= 350 ppm H₂, >= 20 %, >= 45 %, >= 95.0 °C, >= 112.0 °C, >= 82.0 °C, >= 96.0 °C, >= 85.0 °C, >= 105.0 °C, <= 4.5 mm, <= 2.0 mm, <= 35.0 % SoC, etc.) with strings formatted from the canonical descriptor const values. Update golden sensor hashes intentionally if formatting changes.

  6. Remaining hardcoded numeric thresholds in src/ui/ViewModels/ & src/ui/Helpers/:
     - TurbineDetailViewModel.SnapshotAndDiagnostics.cs: replace hardcoded 15.0/30.0 (OilLevel), 120.0/65.0 (OilDebris), 2.4/1.6 (LubeFilterDp), 5.0/2.8 (GearboxVibration), 45.0 (NacelleAmbientTemp), 75.0 (PitchReserve), 95.0/105.0 (StatorWindingTemp), 65.0/80.0 (BrakePadWear), 35.0/15.0 (YawBackupBatterySoc), 2.2 (CableTwist) with TurbineSensorDescriptors.* constants.
     - ScadaMainViewModel.FiltersAndViews.cs, ScadaMainViewModel.SnapshotAndFleet.cs, ScadaMainViewModel.Commands.cs, PlantOverviewMetricsCalculator.cs, PlantDashboardsViewModel.cs: replace hardcoded 15.0/30.0 (Oil), 105.0 (Stator), 65.0 (BrakePad), 20.0/10.0 (BessSoc) with canonical descriptor constants.
     - BessGridControlViewModel.cs (L486) and BessGridControlViewModel.ThermalAndRacks.cs (L375): plant.BessSocPct <= 10.0 uses inclusive <= 10.0 Warning instead of BES-001-SYS-SOC (< 10.0 Critical / < 20.0 Warning).

  7. Tag-driven helper & automated CI guardrail test:
     - Add a lightweight zero-allocation ScadaSensorStatusBuilder helper (e.g., EvaluateSingleSensorSeverity) for tag-driven mimic/one-line severity lookup with automatic COMMS_LOSS propagation.
     - Add an automated audit test under tests/ scanning src/ui/Rendering/ and src/ui/ViewModels/ for bare numeric literal comparisons against sensor-backed telemetry properties so future mimics/one-lines (including BL-121) cannot reintroduce threshold drift.

  Test strategy: add targeted COMMS_LOSS masking, shared flow-state parity, OEM condition-string interpolation, and magic-threshold audit tests; verify dual-theme 96-DPI visual captures for any modified renderer visuals; run validate.py, backlog validate, Release build, and full test suite.

  **Completed & Verified:** Extracted shared `src/adapters/SnapshotProjector/AuxSwitchyardFlowEvaluator.cs`, added zero-allocation `ScadaSensorStatusBuilder.EvaluateSingleSensorSeverity(...)`, wired Tier-3 `COMMS_LOSS` masking across `TurbineMimicModel`, `TurbineMimicRenderer`, `TurbineSwitchingRenderer`, `SwitchyardOneLineRenderer` (with `_staticLayer`/`_animLayer` render-key caching), `PlantGridMimicModel` (`UPS-001-PLC`, `ATS-001-PLC`, `GEN-001-RTU-AUX`, `FDR-00X-IED`), and `SiteWakeMapRenderer`. Interpolated `OemAlerts` condition strings from canonical `*SensorDescriptors.*` constants (zero golden hash drift), added `LubeFilterDeltaPWarningBar`/`CriticalBar`, replaced hardcoded thresholds across `TurbineDetailViewModel*.cs`, `ScadaMainViewModel*.cs`, `PlantOverviewMetricsCalculator.cs`, `PlantDashboardsViewModel.cs`, and `BessGridControlViewModel*.cs` (keeping WPF hero tile borders neutral per UI style guide), updated `CODEBASE_MAP.md`, and added `tests/WindPark.UI.Tests/MagicThresholdAuditTests.cs`. Verified 21/21 core + 43/43 UI targeted tests pass.

### ✅ `[BL-156]` Standardize Existing Tier-4 Sensor Display Names to Format A

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />I want to scan my sensor directory in two seconds flat without getting an instant migraine, <b>BUT</b> right now ~115 Tier-4 sensors have sloppy labels cluttered with redundant <code>(TUR-001)</code> suffixes, duplicate units, and random dashes, <b>THEREFORE</b> standardize every sensor display name across turbines, BESS, substation, and weather to crisp Format A (<code>&lt;Component&gt; &lt;Measured Quantity&gt; &lt;Instrument&gt;</code>)—because my operators shouldn't need a decoder ring just to find an RTD!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Completed:** 2026-12-28
- **Details:** Normalize all ~115 existing Tier-4 sensor DisplayName/ResolveDisplayName strings across Turbine, Plant/BESS/Substation, and Weather/Security descriptors to canonical Format A (<Component> <Measured Quantity> <Instrument>), removing redundant unit-ID suffixes like (TUR-001) and redundant unit suffixes while keeping Location/Breadcrumb identity crisp and avoiding em-dashes.
- **Technical Notes:** Follow the Format A naming pattern (`<Component> <Measured Quantity> <Instrument>`) and approved instrument vocabulary (`RTD`, `Probe`, `Resolver`, `Encoder`, `Tachometer`, `CT`, `Meter`, `Sensor`, `Contact`, `Counter`, `Detector`, `Relay`, `Transmitter`, `Gauge`, `Monitor`, `Array`, `Switch`, `Interlock`, `Radar`, `Profiler`, `Vane`, `Anemometer`, `Hygrometer`). Touch `src/contracts/Domains/SensorDescriptors.Turbine.cs`, `src/contracts/Domains/SensorDescriptors.PlantAndBess.cs`, and `src/contracts/Domains/SensorDescriptors.WeatherAndSecurity.cs`; update `tests/Integration/GoldenSensorAndCommsLossParityTests.cs` baseline hashes and any display-name assertions in `tests/`.

  **Completed & Verified:** Normalized 117 `DisplayName`/`ResolveDisplayName` strings across `SensorDescriptors.Turbine.cs`, `SensorDescriptors.PlantAndBess.cs`, and `SensorDescriptors.WeatherAndSecurity.cs` to Format A (zero asset-ID suffixes, zero trailing unit suffixes, zero em-dashes, approved instrument vocabulary). Added Format A contract invariant checks to `tests/SingleValueSensorAuditTests.cs` and updated locked golden hashes in `tests/Integration/GoldenSensorAndCommsLossParityTests.cs`. Verified 29/29 targeted sensor tests pass.

### ✅ `[BL-166]` Complete TurbineDetailWindow Position Controls (Pitch & Rotor) and Status Readout Hero Metrics Cleanup

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />I refuse to stare at a giant <code>FUTURE PLACEHOLDER</code> sign in the middle of my turbine's <code>Position</code> tab, <b>BUT</b> right now blade feathering overrides, holding brake, rotor lock/pin, and indexing controls aren't finished and the Pitch Profile card is stranded in the wrong tab, <b>THEREFORE</b> build out the complete <code>Position</code> tab controls in <code>TurbineDetailWindow</code>, unify the Pitch Profile selector there, and clean up the Status Readout hero metrics—because I didn't pay for a half-wired console!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Medium
- **Completed:** 2026-12-27
- **Details:** Complete the **Position** tab (`WP_TDET_TAB_POSITION`) in `TurbineDetailWindow`:
  - Replace the `ROTOR, FEATHERING & INDEX CONTROLS` (`FUTURE PLACEHOLDER`) card with complete, functional pitch and rotor position controls and readouts (blade feathering/pitch actuator status & overrides, mechanical holding brake and rotor lock/pin status/controls, and rotor indexing details).
  - Move and unify the per-turbine **Pitch Profile** selector (`WP_TDET_FEATHER_CARD`) into the `Position` tab alongside the rest of the blade, rotor, and yaw position controls.
  - Add `-5 deg` and `+5 deg` wake-steering offset buttons alongside `-15 deg`, `-10 deg`, `0 deg`, `+10 deg`, `+15 deg` for full step parity with fleet yaw steering.

  Clean up the persistent right **`Status Readout`** rail (`WP_TDET_STATUS_RAIL`) hero metrics:
  - Streamline and declutter the hero telemetry tiles so operators see crisp, high-signal operational readouts without excessive vertical scrolling or duplicated subsystem minutiae.
  - Remove hardcoded threshold literals in XAML (such as `Warn <=4.5`, `New 18.0 mm`, `Warn >=85 C`) in favor of clean tag-driven / catalog-sourced bindings (`BL-158` parity) and uniform `COMMS_LOSS` masking.
  - Keep the rail layout cleanly ready for the upcoming `Local` vs. `Remote` Control Group indicator (`BL-161`).

  **Blocking Prerequisite Gate:** Blocks implementation of `BL-160` (Dedicated Plant Policies Console & Acoustic/Local-Mode Harmonization) and `BL-161` (Fleet Control Groups, Program Trigger Scheduler & Fleet Command Override, superseding archived `BL-146`) so the finalized `TurbineDetailWindow` controls serve as the canonical template for `BL-161`'s Group Program Editor.
- **Technical Notes:** - **Mock-Up Design Gate (Rev 13 — Locked Visual Layout):** Approved interactive HTML layout locked in `docs/ui/turbine-detail-mimic-mockup.html` prior to starting WPF/engine edits.
    - **Implementation Authority:** All behavior, interlocks, sensor masking, and command gating come from the simulation and live WPF codebase — **not** the HTML mock-up. WPF dropdown menus must follow the live `ScadaWindowMenuBar` / `CreateActionItem` conventions in `TurbineDetailWindow.xaml.cs` rather than the simplified mock-up menus. Ask the user to deconflict any unclear behavior or edge case during implementation.
    - **8-Tab Console & Footer Cleanup:** Removed the placeholder `Drivetrain & Bearings` tab (and its `PLACEHOLDER - BL-114` 5-bearing card) so players never see placeholder tabs; moved the **`DRIVETRAIN & CONDITION MONITORING`** 4-tile hero strip (`[UID-IO-DRVT]`) temporarily onto the **`ECS`** tab beneath `ACOUSTIC & ENVIRONMENTAL COMPLIANCE` (all 5 cards fit above the fold at `1400×860`). Removed the lower-left footer status/toast area completely (`Ready.` and all mock-up toast messages removed; footer shows only right-aligned action buttons).
    - **Full-Bleed Orthographic & Switching Tabs + Canonical `TUR-###` IDs:** Removed nested outer card borders/padding on `Overview` and `Switching` so both fill 100% of the tab interior edge-to-edge (`border: none; padding: 0`). `Overview` keeps the original fine SVG CAD grid pattern (`16px`/`64px` hairline strokes) extended across the full viewport with zero inner double-border. `Switching` electrical one-line removes all gridlines, the bottom-right key/legend box, and redundant `SWITCHING` / `EXPORTING` SVG text. Both views pin a minimal upper-left **`TURBINE TUR-### // <Turbine Name>`** label (no extra details) for multi-monitor pop-out clarity. All mock-up turbine asset IDs use canonical **`TUR-001`..`TUR-014`** (matching `data/maps/*.json` and `TurbineDetailViewModel.cs`), keeping `52-WTG` strictly as the ANSI circuit-breaker device designation.
    - **Status Readout Rail (Full-Square Zoomed Gauges, Stepped Power Meter & Locked 2-Col `UNIT ANNUNCIATOR`):** Zero-scroll pinned right rail (`268px`) verified at both `1400×860` and `1280×800`: (a) **Run Mode** (badge + `Output Cap` %), (b) paired full-bleed square radial dials (`84px` tall, zero grey sub-text lines, single centered `---` on `COMMS_LOSS`) for **Rotor RPM** and **Wind Speed** (cut-in/rated/cut-out rim ticks), (c) paired full-bleed square position gauges for **Nacelle Yaw** (yaw compass with `N` cleared below header) and **Blade Pitch** (counter-clockwise airfoil cross-section with `90°` clearance at feather), (d) full-width **Active Power** 20-segment LED bargraph (with 100% rated marker when boost-capable, Reactive Q, PF), and (e) **`UNIT ANNUNCIATOR`** — locked mirrored 2-column layout (`left lamps | left labels | 1px divider | right labels | right lamps`) with enlarged `12px` lamps, regular non-bold (`400`) `11px` constant-color labels (zero truncation, zero period abbreviations), momentary hold-to-test **`Lamp Test`** push-button directly underneath (no indicator dot; illuminates while held, restores live status on release), and **IEC 60073 flat 4-color palette** (zero gradients/glows; **White** benign ON `#FFFFFF`, **Green** expected nominal `#22C55E`, **Yellow** warning/isolated/backup `#FACC15`, **Red** alert/fault/lockout `#EF4444`) inside a dark neutral faceplate in **both** themes (`#0E1114` Dark; `#2E353E` with `#E5EBF1` labels on WinCC Light for identical cross-theme safety interpretation):
      - Row-major OT hierarchy: `Fire Alarm` / `Emgcy Lockout` · `Unit LOTO` / `89G Earthing` · `52-WTG Bkr` / `52-FDR Bkr` · `480V Aux Bus` / `Yaw Batt UPS` · `LPS Ground` / `Feathered` · `Rotor Pin` / `Rotor Brake` · `Yaw Brake` / `Intake Damper` · `Blade Anti-Ice` / `HWRT Mode` · `Low-Noise` / `FAA Strobe` · `Tower Door` / `Nacelle Hatch`.
      - Zero hardcoded thresholds; quiet neutral `COMMS_LOSS` masking (single `---` in each gauge, **all 20 lamps forced off** including `HWRT Mode`, no amber card/tile borders — only canonical `ScadaStatusBar` + alarm pill/dots).
    - **Mock-Up Cleanup:** Removed all `BL-161` Local/Remote Group preview UI from the mock-up, removed the `MULTI-LOOP COOLING SUBCOMPONENTS` placeholder card from `ECS`, and removed the `BL-166` migration note card from `Power & Aero`.
    - **Power & Aero & ECS Hero Parity:** Taller `220px` OEM Power Curve on `Power & Aero`; `Cooling & Thermal` renamed to **`ECS`** with 5-tile **`ENVIRONMENTAL CONTROL SYSTEM`** hero strip (`[UID-IO-NENV]`) above its control cards and the 4-tile **`DRIVETRAIN & CONDITION MONITORING`** hero strip (`[UID-IO-DRVT]`) styled identically beneath `ACOUSTIC & ENVIRONMENTAL COMPLIANCE` (both with quiet neutral `COMMS_LOSS` masking).
    - **Position Tab Left/Right Domain Split (Flush Columns, Right-Aligned Compass + Pinned Hero Stack & Zoomed Dials):** Two-column stretched layout so the bottom of `WAKE STEERING & CABLE UNTWIST` aligns flush with the bottom of `BLADE PITCH & FEATHERING CONTROLS`: **Left: Yaw** (`YAW COMPASS & ANEMOMETER` `[UID-PLC-YAWN]` with **4 stacked `18px` hero readouts** — `Wind Direction`, `Wind Speed`, `Commanded Yaw / Yaw Error` using fixed tabular `ch`-width slots so the `/` separator never shifts across 1–3 digits and any wake offset sits top-right, and `Nacelle Yaw` — beside the zoomed `248×242` right-aligned compass, plus a balanced 4×4 KV grid and 7-step `-15..+15 deg` `WAKE STEERING & CABLE UNTWIST`), **Right: Rotor & Blade Pitch** (`ROTOR ORIENTATION, BRAKE & LOCK PIN` `[UID-IO-BRAK]` with in-place zoomed rotor hub dial inside `204×172` and `BLADE PITCH & FEATHERING CONTROLS` `[UID-PLC-PTCH]` with matching `204×172` airfoil angle-of-incidence dial — bottom status boxes removed in favor of the annunciator panel, Pitch Profile yield/wake/wear subtext removed, and human-readable metric names unified across Status Readout, Position, ECS/Drivetrain CMS, and Controllers tabs with raw sensor IDs in tooltips).
    - **Blade Pitch Tracking Design Decision:** Adopt hybrid physics — keep single hub azimuth (`0°–359°`, blades bolted 120° apart on a rigid hub) and lean Option A sensors (`PITCH-RES`, `PITCH-ASYM`, `PITCH-RESV` under `{uid}-PLC-PTCH`), while simulating Option B mechanical consequences under the hood (elevated `BladePitchDeltaDeg` coupled to tower/drivetrain vibration and blade root strain ahead of `PITCH-402`, repaired as a faulted blade/pitch drive without per-blade sensor bloat).
  - **Primary Files:** `src/ui/TurbineDetailWindow.xaml`, `src/ui/TurbineDetailWindow.xaml.cs` (keep `Settings` dropdown menu synced with moved/added `Position` controls), `src/ui/ViewModels/TurbineDetailViewModel.cs`, `.SnapshotAndDiagnostics.cs`, `.Controls.cs`, `.Tabs.cs`, and `src/ui/Helpers/UiWalkthroughCatalog.cs` (walkthrough target parity).
  - **Schema / Engine Hook (If Needed for Rotor Lock / Pin / Indexing):** Update `schemas/domains/turbine.schema.json`, paired domain schema skills, `src/engines/turbine-subsystems/`, and `src/persistence/SaveGameMigrator.cs` contract-first and run `uv run tools/schema-validator/validate.py`.
  - **Constraints:** Follow the UI Style Guide (strictly neutral telemetry tiles in `Status Readout`, `ACTION_BTN` lifecycle states, zero hardcoded thresholds, dual-theme Graphite Dark & WinCC Light parity) and `BL-145` unified turbine control lockouts.
  - **Verification:** Add/update WPF UI tests in `tests/WindPark.UI.Tests/` covering the completed `Position` tab controls/lockouts (`-5/+5` wake steering, moved Pitch Profile, rotor/pitch controls), streamlined `Status Readout` rail bindings and `COMMS_LOSS` masking, `Settings` menu sync, and walkthrough target parity.
  - **Completed & Verified:** Delivered across schemas, Engine 2 (`TurbineSubsystemsEngine.Commands.cs` / `.Operations.cs` — rotor indexing, lock pin with auto-engage during untwist, full-stroke pitch exercise, manual feather, even per-tick spin-down pitch ramp), `TurbineStatusGaugesControl.cs`, `TurbinePositionDialsControl.cs`, `GaugeVisualSmoother.cs` (speed-aware zero-overshoot `LinearSlewChannel` across `1X`–`100X`), `TurbineYawCompassControl.cs`, `TurbineDetailWindow.xaml(.cs)`, `TurbineDetailViewModel*.cs` (including in-place zero-jitter `Controllers` updates), `ScadaTheme*.xaml` (including concentric `RadioDot` fix), `docs/ui/turbine-detail-mimic-mockup.html` (Rev 13), `docs/ui/scada-design-system.md` (IEC 60073 4-color standard), and follow-ups `BL-167` / `BL-168`. Verified with `dotnet build` (`0` warnings, `0` errors), `552/552` headless + `341/341` UI tests, schema/backlog/perf checks, and 96-DPI Graphite Dark & WinCC Light visual captures (zero-scroll rail at `1280×800`).

### ✅ `[BL-152]` Refactor Save Slot & Map Selection Menu (Unified Flow, 2.5D/State Iconography, Full-Buildout Field Preview & Save Management)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />First impressions matter, people—picking a wind plant shouldn't feel like filing taxes across two clunky screens, <b>BUT</b> right now save slots and map selection live in disjoint menus with plain visuals and weak briefings, <b>THEREFORE</b> unify them into one smooth, searchable browser with 2.5D turbine art, US state outline icons carried onto save cards, and a rich right-side scenario briefing panel—so choosing my next empire actually looks epic!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** High
- **Completed:** 2026-12-27
- **Details:** Refactor the Save Slot and Map Selection experience for stronger visual design parity and first-impression polish: (1) Unified flow moving cleanly between save slots and map selection without two disjoint screens; (2) 2.5D wind turbine / fleet hero graphics and US state outline icons for each map (transferring map iconography onto saved slot cards once saved); (3) Smooth-scrolling, filterable, and searchable map browser; (4) Right-side scenario briefing panel showing a well-written map narrative, unique operational challenges, core map stats (starting capital, starting/max turbines, access mode), and a miniature grid-map preview of the turbine field matching the exact layout of the main simulator screen at full buildout for that map; (5) Clean save-slot management actions (Rename, Copy, Delete); (6) Simplified, concise empty save-slot copy. Mock up interactive HTML examples and refine them with user review before implementation.
- **Technical Notes:** Key files: src/ui/GameMenuWindow.xaml(.cs), src/ui/MapSelectorDialog.xaml(.cs), src/ui/ViewModels/MapSelectorViewModel.cs, src/persistence/ (save-slot metadata plus safe Rename/Copy/Delete operations obeying path-containment rules), data/maps/*.json (pad coordinates for exact full-buildout field mini-map rendering). Synergy with BL-061 (50-state expansion). Follow WindPark UI style guide and copywriter style guide (zero em-dashes, Promotional/Technical voice hygiene, zero Chaos leakage).

  **Closure (2026-12-27):** Closed out with partial implementation shipped in commit `333890c`:
  - US state outline iconography (`src/ui/Helpers/UsStateOutlineCatalog.cs`)
  - Full-buildout field preview renderer (`src/ui/Rendering/MapFieldPreviewRenderer.cs`)
  - Redesigned `src/ui/MapSelectorDialog.xaml(.cs)` and `src/ui/ViewModels/MapSelectorViewModel.cs`
  - Updated `src/ui/GameMenuWindow.xaml(.cs)` and `src/ui/ViewModels/GameMenuViewModel.cs`
  - UI test coverage in `tests/WindPark.UI.Tests/FlatHmiStage4And5Tests.cs`

  Partial implementation is considered solid enough for now. Any future polish (such as save-slot rename/copy/delete or 2.5D hero visuals) can be opened as a separate focused backlog item if needed.

### ✅ `[BL-157]` Master Campaign: Stair-Step Rollout of Yaw Kinematics (BL-134), Yaw Brake/Motor (BL-111) & 2D Orthographic Mimic Console (BL-138)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Whoa, slow your roll—trying to slam yaw kinematics, yaw hardware sensors, and a full 9-tab console rewrite into one massive parallel pass proved way too chaotic to verify safely, <b>BUT</b> landing <code>BL-134</code>, <code>BL-111</code>, and <code>BL-138</code> without blowing up the repo takes strict isolation between physics, OT sensors, and WPF UI, <b>THEREFORE</b> run a disciplined 4-wave, 11-PR stair-step campaign with one concern per PR and hard green gates—because I like my merges clean and my sanity intact!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** High
- **Completed:** 2026-12-26
- **Details:** Master tracking campaign for executing [`BL-134`](BL-134.md), [`BL-111`](BL-111.md), and [`BL-138`](BL-138.md) through **4 controlled waves (11 small, independently verifiable PRs)** after an earlier parallel attempt proved too complex to validate safely in one pass.

  ### Campaign Rules & Guardrails
  - **One architectural concern per PR:** Never mix engine physics, 4-tier OT/SCADA sensors/CMMS, and WPF console rewrites in the same PR.
  - **Hard green gate before advancing:** Every step ends with `uv run tools/schema-validator/validate.py` (when schemas/data change), targeted regression tests, and a clean `dotnet test WindPark.sln` before merging and starting the next step.
  - **Deferred workforce coupling:** `BL-110` (Crew Experience & Recruitment) is added later; core `BL-111` ships cleanly ahead of it with the skill-tier botched-service hook explicitly deferred to `BL-110`.
  - **Early visual alignment with placeholders:** `BL-138` Phase 1 mock-ups run first (zero code risk) and include explicit `[PLACEHOLDER]` cards/data for unbuilt future systems (`BL-137` multi-loop cooling, `BL-114` bearings) so layout choices are locked upfront.
  - **Untwist completion contract (`BL-134`):** Unwind down-tower cable all the way to exact cable neutral (`0.00` turns), then automatically have the Yaw PLC re-align the nacelle back into the wind (updating `CableTwistTurns` slightly within `[-0.5, +0.5]`) before completing the untwist cycle and entering Parked.

  ---

  ### Wave 1 — Early Visual Alignment (`BL-138` Phase 1, Zero Code Risk)
  - [x] **Step 1 (`BL-138` / 3A): Interactive HTML/SVG Mock-Up & Human Sign-Off** — Locked `docs/ui/turbine-detail-mimic-mockup.html` (Rev 6 Final): `1280×800`, Right `Status Readout` rail, 8 horizontal tabs (`Overview`, `Power & Aero` [reuse existing power curve], `Position` [`N 0°`-only yaw compass, yellow outer wind pip, blue inner commanded pip, green nacelle, turn arrows strictly on `Untwist`/`Moving`, unified `Locked` state for LOTO & E-Stop, clean `—` commanded readout], `Cooling & Thermal`, `Drivetrain & Bearings`, BESS-matched `Controllers`, 2-card MainWindow-matched `Maintenance`, `Alarms`), single canonical `ScadaStatusBar` (`ScadaPanelBrush` outer bg), neutral non-highlighted panels/tiles, `File → Rename Turbine...`, non-LOTO `Settings` menu, and 2.5D artwork deferred to separate refinement.

  ### Wave 2 — Realistic Yaw Kinematics (`BL-134`, 3 Isolated PRs)
  - [x] **Step 2 (`BL-134` / 1A): Unified `YawErrorDeg` Geometry & Rate-Limited Slew** — Extract yaw stepping into cohesive `TurbineSubsystemsEngine.Yaw.cs`, unify `YawErrorDeg` across engine + `{uid}-YAW-ERR`, replace instant snapping with rate-limited slew (`~25–30 deg/min`) + deadbands + LOTO/fault/blackout freeze, and couple `CableTwistTurns += actualDeltaDeg / 360.0`. **Gate:** `BL-030`, `BL-074`, and new slew/deadband/freeze tests pass.
  - [x] **Step 3 (`BL-134` / 1B): Physical Cable Untwist to `0.00` + Automatic PLC Wind Re-Alignment Before Parking** — Replace `TODO(BL-134)` 15-min floor with slew-proportional physical unwind all the way to `0.00` turns, followed immediately by automatic Yaw PLC re-alignment back into the wind (updating `CableTwistTurns` slightly within `[-0.5, +0.5]`) before completing the untwist cycle and entering Parked. **Gate:** `BL-125` + new unwind-to-zero-then-realign tests pass.
  - [x] **Step 4 (`BL-134` / 1C): Pre-Start Wind-Envelope Gate (`STARTING_YAW_ALIGNMENT`) & `ACTION_BTN` ETA** — Contract-first schema + `TurbineTransitionPhase` update; hold blades feathered + rotor brake engaged when `|yawError| > 15 deg` until `|yawError| <= 10 deg`; wire `BL-145` lockouts and `ACTION_BTN:TURBINE:SPIN_UP_RUN` `EXECUTING` ETA. **Gate:** schema validator + `BL-145` + LOTO wind-shift restart test pass.

  ### Wave 3 — Yaw Brake & Yaw Motor Hardware (`BL-111`, 3 Core PRs; `BL-110` Deferred)
  - [x] **Step 5 (`BL-111` / 2A): Contracts, Save Migration & 4-Tier OT/SCADA Sensors/Alarms** — Schema + `SaveGameMigrator.cs` + California age-scaled pad depth + `TurbineInternalState` fields + `{uid}-YAW-BRK-DEP` (`mm`) & `{uid}-YAW-MOT-TMP` (`°C`) under `${turbineId}-PLC-YAWN` with 1:1 OEM alerts (`YAW-206`/`406`, `YAW-207`/`407`). **Gate:** schema validator, 4-tier OT/SCADA audits, Chaos Visibility Firewall, and legacy save migration pass.
  - [x] **Step 6 (`BL-111` / 2B): Yaw Brake/Motor Physics, Thermal Pause & Chaos Chain 1 Parity** — Drive pad wear from `BL-134` actual slewed degrees + start/stop clamp cycles; staged low-pad drift/vibration + `0.0 mm` high-wind trip (`TurbineLockoutReason`) + motor overheat yaw-tracking pause/recovery + critical failure lockout; unify `YawBrakeDragActive` cleanly with Chaos Chain 1 (`yaw-brake-drag-heat-cascade`). **Gate:** CO/CA vs. TX wear differentiation, spin-up/down wear, `0 mm` trip, overheat pause, and Chaos Chain 1 parity tests pass.
  - [x] **Step 7 (`BL-111` / 2C): Dispatch Work Orders, Routine Compliance & 180-Day Inspections Row** — Add `pw-yaw-brake-service`, `pw-fleet-yaw-brake-service`, `pw-yaw-motor-replacement`, `pw-routine-compliance` findings, and 180-day fleet-groupable `InspectionTrackerCatalog` row. **Gate:** schema validator + repair/sweep/inspection timer tests pass.
  - *(Deferred post-campaign hook tracked on [`BL-110`](BL-110.md): Step 2D wires `taskComplexityTier: COMPLEX` and botched-service `0 XP` + caliper drag once `BL-110` ships.)*

  ### Wave 4 — Turbine Detail Console, 2D Orthographic Mimic & Switching One-Line (`BL-138` Phase 2, 4 Isolated PRs)
  - [x] **Step 8 (`BL-138` / 3B): Isolated Static 2D Orthographic & Switching Renderers + 14-Model Visual Catalog** — Pivoted from 2.5D isometric to locked Option B (`docs/ui/turbine-mimic-explorer-mockup.html`, Rev 3 Final: 9 photo-traced shared OEM hull families / 14 models, 9 single-metric anchored callout cards, normal-CAD-ink retrofits, and dedicated `Switching` one-line with `480V INTERNAL AUX BUS` + conditional `YAW BACKUP BATT`). Built `TurbineModelVisualCatalog.cs`, `TurbineMimicModel.cs`, `TurbineMimicRenderer*.cs`, and `TurbineSwitchingRenderer.cs` (zero animations/timers, dirty-check cached) + `TurbineMimicRendererTests` 96-DPI PNG captures before editing `TurbineDetailWindow.xaml`.
  - [x] **Step 9 (`BL-138` / 3C): Persistent Right `Status Readout` Rail, Menu Bar & Window Chrome** — Dock the neutral Right `Status Readout` rail into `TurbineDetailWindow.xaml` (`1280×800` default) + `TurbineDetailViewModel`, remove upper-right state badge and inline `Rename` button (add `File → Rename Turbine...` + non-LOTO `Settings` menu), and update `DialogSizeMemory` and `UiWalkthroughCatalog.cs`.
  - [x] **Step 10 (`BL-138` / 3D): Locked 8-Tab Shell (With `[PLACEHOLDER]` Slots)** — Reorganize `WP_TDET_TABS` into the locked 8 horizontal tabs: `Overview`, `Power & Aero` (reuse existing power curve chart), `Position` (`N 0°` yaw compass + turn arrows strictly on `Untwist`/`Moving`), `Cooling & Thermal` (`[PLACEHOLDER]` for `BL-137` if unbuilt), `Drivetrain & Bearings` (`[PLACEHOLDER]` for `BL-114`), BESS-matched `Controllers` (replaces Components & Sensors), 2-card MainWindow-matched `Maintenance` (Work Orders + Inspections), and `Alarms`.
  - [x] **Step 11 (`BL-138` / 3E): Mount 2D Orthographic Mimic Landing Page, `Switching` Tab, Playtest Polish & 6 Pop-Outs** — Mounted zoomable/pannable `TurbineMimicRenderer` into `Overview` and `TurbineSwitchingRenderer` into `Switching`, then applied PR #54 playtest polish: bumped `TurbineDetailWindow` to `1400×860` with full-height `Grid Row="*"` `Overview`/`Switching` viewports (removed `DRILL-DOWN:` bar and redundant `WP_TDET_SWITCHING_CONTROLS_CARD`), relocated `WP_TDET_RETROFITS_CARD` to the bottom of `Controllers`, matched `Unit Details...` to `BESS Controls...` (`ScadaDispatchButtonStyle`), wrapped `Construction...` in the `V4 Chunky Hazard` zebra border (`ScadaConstructionZebraBrush`), and added shared `ScadaIconPopOut` buttons + standalone multi-monitor pop-outs across all 6 views (`PopoutWindowRegistry`, `SiteWakeMapRenderer`, `TurbineVisualPopoutWindow`, `SiteMapPopoutWindow`, `SwitchyardOneLinePopoutWindow`, `PlantMimicWindow`). Verified zero animations/timers on turbine visuals, 13 live 96-DPI WPF captures, schema validator OK, Release build `0 warnings / 0 errors`, `WindPark.Tests` **518/518**, and `WindPark.UI.Tests` **317/317** (**835/835 total**).
- **Technical Notes:** - **Dependency Graph (Acyclic):** `BL-157` has `dependsOn: ["BL-134", "BL-111", "BL-138"]`. Child specs never list `BL-157` in `dependsOn`. Child links: `BL-134` depends on `BL-135` (complete); `BL-111` depends on `BL-134` and `BL-135` (decoupled from `BL-110`); `BL-138` has `dependsOn: []` so Wave 1 mock-ups start immediately and Phase 2 proceeds with `[PLACEHOLDER]` slots for unbuilt `BL-137` / `BL-114`.
  - **Child Spec Checklist Sync:** Keep `BL-134.md`, `BL-111.md`, `BL-110.md`, and `BL-138.md` aligned as each PR merges; check off steps in `BL-157.md` after each verified merge on `main`.
  - **Hot-File Containment:** Extract `BL-134` and `BL-111` physics into `src/engines/turbine-subsystems/TurbineSubsystemsEngine.Yaw.cs` rather than growing `Operations.cs` (1,882 lines) or `Commands.cs` (2,777 lines).
  - **Completion Criteria:** Close `BL-157` only after all 11 checkboxes are complete, `BL-134`, `BL-111`, and `BL-138` are marked `Complete`, and full CI + Release test gates pass.

### ✅ `[BL-138]` Static 2D Orthographic Engineering Turbine Mimic, Switching One-Line, Status Readout Rail & 9-Tab Console (Mock-Ups First)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />My <code>TurbineDetailWindow</code> deserves to look like a real industrial engineering console instead of a cramped pop-up box, <b>BUT</b> right now it lacks a crisp 2D orthographic cutaway mimic, a dedicated <code>Switching</code> electrical one-line, and a persistent right <code>Status Readout</code> rail, <b>THEREFORE</b> lock visual mock-ups upfront and rebuild the window into a 9-tab console anchored by the Option B static orthographic cutaway—because I'm the boss and I want to see right inside my turbines!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** High
- **Completed:** 2026-12-26
- **Details:** Redesign `TurbineDetailWindow` into a high-clarity industrial SCADA turbine console anchored by a **static 2D orthographic engineering cutaway mimic (Option B — pivoted from 2.5D isometric)**, a **dedicated `Switching` electrical one-line tab**, a **persistent right `Status Readout` rail**, and **split drill-down subsystem tabs** — strictly gated by upfront visual mock-up review:

  ### 1. Phase 1 Console & Mimic Mock-Ups — LOCKED (Wave 1 of `BL-157`)
  - **Signed Off Console Chrome (`docs/ui/turbine-detail-mimic-mockup.html`, Rev 6 Final):** Default **`1280×800`**, **Right `Status Readout` rail**, **single canonical `48px` `ScadaStatusBar`** (`ScadaPanelBrush` outer bg; no secondary banners, no upper-right state badge), **strictly neutral telemetry panels/tiles** (alerts belong in `ScadaStatusBar` and SCADA Alarms), **`File → Rename Turbine... (F2)`** (inline `Rename` button removed), and comprehensive non-LOTO **`Settings`** dropdown menu synced with sub-page controls.
  - **Signed Off 2D Orthographic Mimic & `Switching` Tab (`docs/ui/turbine-mimic-explorer-mockup.html`, Rev 3 Final):** Pure flat CAD linework (zero perspective, zero gradients, zero animations), centered at `x = 470` in `940×370`, zoomable/pannable viewport (`100%–300%`), **9 photo-traced shared OEM hull families covering all 14 WindPark turbine models**, **9 clickable single-metric callout cards** with dashed leader lines (bottom-left nameplate removed), **all 7 retrofits rendered in normal integrated CAD ink** (never blue), subtle component-level fault/trip/fire indicators, and a dedicated **`Switching`** IEEE/IEC electrical one-line tab featuring **`480V INTERNAL AUX BUS`** (separate from plant `ATS-001`) and conditional **`YAW BACKUP BATT`** branch (`AC/DC` charger + IEC battery + live `SoC %`) shown strictly when `YAW_BACKUP_BATTERY` is installed.

  ### 2. Static 2D Orthographic Model-Unique Turbine Mimic (`Overview` Landing Page)
  - **Static Flat CAD Vector Rendering (Zero Animations):** Render crisp, engineering-grade 2D orthographic side-cutaway artwork in WPF with **strictly static visuals and zero continuous animations/timers** to guarantee minimal CPU/GPU usage and razor-sharp SCADA readability at any DPI.
  - **9 Shared OEM Hull Families Covering All 14 Modeled Turbines:**
    - `Vestas4Mw`: `V110-2.2 MW`, `V136-3.6 Cold-Climate`, `V126-4.2 Class IA`
    - `GeCypress`: `GE Cypress 6.1-158`, `GE 9.0-185 Plains Mega`
    - `GeHaliadeX`: `GE Haliade-X 15.0 MW Offshore Mega` (exposed ribbed external outer-rotor ring generator drum)
    - `GeOnshoreGeared`: `GE 1.5sle`, `GE 3.0-127`
    - `SgOffshoreDirectDrive`: `SG 6.0-154 Offshore`, `SG 18-260 Offshore Mega` (shrouded forward outer-rotor PMG + triangular dorsal fin + heli-hoist cage)
    - `SgOnshore4x`: `SG 4.0-142 Desert` (under-slung `AUX / CONV` belly pod + desert radiator / `HT V-RADIATOR`)
    - `VestasEnventus`: `V172-7.5 MW Mega` (ISO-container nacelle + tall upright CoolerTop truss)
    - `VestasV52`: `V52-850 kW` (compact humped-crown tapering hull + oval lightning-halo mast)
    - `VestasV164`: `MHI Vestas V164-10.0 MW Offshore` (deep whale hull + bullnose stern + overhanging rear hoist housing)
  - **Dynamic Hardware & Retrofit Visuals (Normal CAD Ink, Zero Blue Highlight):** Automatically reflect installed capabilities & Construction retrofits directly on the cutaway (`HIGH_TEMP_COOLING` / CoolerTop / HT Chiller / HT V-Radiator, `RADAR_AVIATION_STROBE`, `SERRATED_BLADES`, `PROBLADE_LEP`, blade anti-ice heating loop, `ULTRASONIC_BAT`, `OIL_DEBRIS_CMS`, `YAW_BACKUP_BATTERY` `UPS`), plus obvious brake/control states (`REL` open gap vs `BRAKE SET`/`E-BRAKE`/`LOCK`, feathered blade ribs, yaw arrow/calipers) and subtle component-level `WARN`/`TRIP`/`FIRE` indicators.

  ### 3. Persistent Right `Status Readout` Rail (Rethought Hero Metrics)
  - **Always-Visible Neutral Telemetry:** Replace the compact top 6-KPI strip with a dedicated **`Status Readout`** rail docked on the **right side** of `TurbineDetailWindow` (`~248px` wide at `1280×800`).
  - **Terse, Factual, Non-Highlighted Readouts:** Present key hero metrics (`Active Power`, `Reactive / PF`, `Breaker / PLC`, `Local Wind / Wake`, `Rotor Speed`, `Blade Pitch`, `Yaw Error / Azimuth / Twist`, `Yaw Brake Pad`, `Yaw Motor Temp`, `Drivetrain / Converter`, `CoolerTop ΔT [BL-137]`, and `Compliance`) in quiet neutral tiles using `Consolas` tabular numerals — zero warning/error outlining or coaching text.

  ### 4. Locked Tab Shell (`Overview`, `Switching`, + 7 Subsystem Tabs) & Standardized Controls
  - **Horizontal Tabs (Drill-Down Linked From `Overview` Callout Cards & Sub-Links):**
    1. **`Overview`** — Static 2D orthographic cutaway mimic (zoom/pan) + 9 clickable single-metric callout cards + subsystem drill-down + equipped hardware/retrofits strip.
    2. **`Switching`** — Dedicated IEEE/IEC electrical one-line per drivetrain topology (`GEARED_DFIG`, `GEARED_FULL_CONVERTER`, `DIRECT_DRIVE_SYNCHRONOUS`), `0.69 kV BUS`, `480V INTERNAL AUX BUS`, conditional `YAW BACKUP BATT` branch, `52-WTG` breaker, `GSU XFMR`, `89G` earth switch, `89-MV`/`89-GIS` isolator, and onshore `34.5 kV` feeder vs. offshore `66 kV GIS RING-MAIN BUS`.
    3. **`Power & Aero`** — Reuse existing live OEM power curve chart + Flex Power Rating, HWRT, Reactive/STATCOM.
    4. **`Position`** — Enlarged `N 0°`-only yaw compass (yellow outer wind pip, blue inner commanded pip when active, green nacelle; static curved turn-direction arrows strictly on `Untwist` or `Moving`), explicit `Yaw System State` (`Holding`, `Moving`, `Untwist`, `Thermal Hold`, `Parked`, unified `Locked` for LOTO & E-Stop), clean `—` commanded yaw readout, `BL-111` brake/motor readouts (no inline service buttons), wake steering/manual untwist, and future feathering/rotor placeholder.
    5. **`Cooling & Thermal`** — Live Blade Anti-Icing, Nacelle HVAC/Damper, Acoustic/Env + `[PLACEHOLDER — BL-137]` multi-loop cards.
    6. **`Drivetrain & Bearings`** — `[PLACEHOLDER — BL-114]` 5-bearing hybrid health cards.
    7. **`Controllers`** — Replaces `Components` and `Sensors`; exact `BessControlsWindow.xaml` layout with status-colored `[ID • STATUS]`, muted controller IDs (zero purple), and neutral **`Sensors`** buttons (`OpenFilteredSensors`).
    8. **`Maintenance`** — Combines `Work Orders` + `Inspections` into two `MainWindow.xaml`-matched cards (`Work Orders & Modular Dispatch Queue` + `Equipment Inspections, Safety Compliance & Maintenance Tracker`).
    9. **`Alarms`** — Active Unit Alarms list & `Hide Info / History` toggle.
  - **Standardized Controls Across Models:** Keep shared supervisory controls (`Spin-Down / Park`, `Spin-Up / Run`, `LOTO ON/OFF`, `Reboot PLC`, `UNIT EMERGENCY` / `SYS ARM`) following exact `ACTION_BTN` states (`CONFIRMED_SELECTED` stays enabled in Steel Blue; locked E-Stop in Dimmed Red) across all 14 models.
- **Technical Notes:** - **Sequencing & Stair-Step Rollout (`BL-157`, Waves 1 & 4):**
    - **Phase 1 — Wave 1 (`3A`, Complete & Locked):** Signed off `docs/ui/turbine-detail-mimic-mockup.html` (Rev 6 Final) and `docs/ui/turbine-mimic-explorer-mockup.html` (Rev 3 Final, 9 photo-traced shared OEM hull families / 14 models + `Switching` tab).
    - **Phase 2 — Wave 4 (4 Isolated Local Steps after `BL-134` & `BL-111`, forward-compatible with `BL-137` & `BL-114`):** Delivered sequentially as **3C** (persistent right `Status Readout` rail + menus + chrome) → **3D** (locked tab shell) → **3B** (isolated static 2D orthographic mimic + `Switching` one-line renderers + 14-model visual catalog + `WpfVisualCaptureHelper` tests before editing `TurbineDetailWindow.xaml`) → **3E** (mounted zoomable/pannable mimic on `Overview` + dedicated `Switching` tab + callout drill-down + single-row 9-tab fit at `880px`+ + `UiWalkthroughCatalog.cs` / `CODEBASE_MAP.md` parity).
    - **PR #54 Playtest Polish (Shipped on Branch):** Bumped `TurbineDetailWindow` default size to **`1400×860`** with maximized full-height (`Grid Row="*"`) `Overview` and `Switching` viewports (removed `DRILL-DOWN:` bar and redundant `WP_TDET_SWITCHING_CONTROLS_CARD`); relocated `Equipped Hardware & Retrofits` (`WP_TDET_RETROFITS_CARD`) to the bottom of `Controllers`; matched `Unit Details...` (`WP_DETAIL_VIEW_DETAILS_BTN`) to `BESS Controls...` (`ScadaDispatchButtonStyle`); wrapped `Construction...` (`WP_ACT_FARM_EXPANSION`) in the `V4 Chunky Hazard` zebra border (`ScadaConstructionZebraBrush`, `32×32` 50/50 tile, `2.5px` frame); added shared `ScadaPopOutIconButtonStyle` (`ScadaIconPopOut`) and multi-monitor pop-outs across all 6 views via `PopoutWindowRegistry`, extracted `SiteWakeMapRenderer`, `TurbineVisualPopoutWindow` (pinned per `(kind, turbineId)`), `SiteMapPopoutWindow`, `SwitchyardOneLinePopoutWindow` (auto-pauses 66 ms flow timer when paused/standby/minimized), and `PlantMimicWindow`. Verified `validate.py`, `backlog.py validate`, Release build (`0 warnings / 0 errors`), 13 live 96-DPI WPF captures, and **`835 / 835`** tests (`518` core + `317` UI).
  - **Rendering & Performance Guardrails:**
    - Dedicated static vector renderers under `src/ui/Rendering/` (`TurbineModelVisualCatalog.cs`, `TurbineMimicModel.cs`, `TurbineMimicRenderer*.cs`, `TurbineSwitchingRenderer.cs`) projecting purely from read-only `ScadaSnapshot` + `TurbineModelPreset` (zero simulation state mutation, zero `CompositionTarget.Rendering` loops, zero animation timers).
    - Dirty-check cached rebuilds only when selected turbine ID, telemetry display strings, installed retrofit/capability set, fault/brake/switching overlays, theme mode, or callout visibility actually changes (preserving `BL-122` idle-CPU discipline).
  - **UI Style Guide, Layout & Walkthrough Parity:**
    - Follow WindPark's WPF SCADA UI style guide (semantic color tokens, `ACTION_BTN` lifecycle, exception-only card borders, anti-jitter fixed heights, `DialogSizeMemory` compatibility for the updated default/minimum window dimensions).
    - Update `src/ui/TurbineDetailWindow.xaml(.cs)`, `src/ui/ViewModels/TurbineDetailViewModel*.cs`, and `src/ui/Helpers/UiWalkthroughCatalog.cs` so every `x:Name` walkthrough target and tooltip remains valid for held `BL-083` (Help Hub & Walkthroughs).
  - **Verification:**
    - Phase 1: Human review & sign-off of HTML/SVG mock-ups covering all 14 turbine models, hardware overlays, Wall of Gauges rail, and sub-page navigation.
    - Phase 2: Automated WPF UI & visual regression tests (`tests/WindPark.UI.Tests/` using `WpfVisualCaptureHelper.cs`) verifying unique vector geometry per model, CoolerTop/beacon/retrofit overlay toggles, static zero-animation render behavior, Wall of Gauges telemetry binding, mimic hotspot -> sub-page navigation, `WP_TDET_ALARM_PILL` & Prev/Next fleet switching, and full Release `dotnet test WindPark.sln`.

### ✅ `[BL-111]` Turbine Yaw Brake & Yaw Motor Mechanics, Sensors, SCADA Alarms & 6-Month Inspection Cycle

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Newsflash, guys—swiveling a 100-ton nacelle into shifting winds all day actually grinds down real brakes and motors, <b>BUT</b> right now WindPark only models the rotor holding brake while totally ignoring Yaw Brake and Yaw Motor wear across slews and start/stop cycles, <b>THEREFORE</b> simulate dynamic yaw brake and motor wear tied to real wind tracking and maintenance quality, wire up their SCADA sensors and alarms, and enforce a 6-month inspection cycle—so my nacelles can't spin forever for free!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Completed:** 2026-12-26
- **Details:** Expand turbine yaw mechanics to explicitly simulate the **Yaw Brake** and **Yaw Motor**—distinct from the existing Rotor Holding Brake (`{uid}-BRK-WEAR`)—tying physical wear to real wind dynamics, turbine start/stop transitions, and maintenance quality:

  ### 1. Internal Yaw Brake & Yaw Motor Physics (Dynamic Wind + Spin-Up/Spin-Down)
  - **Active Spin-Up / Spin-Down & Wind-Tracking Wear:** Simulate Yaw Brake engagement/release internally during every:
    - **Wind-direction yaw slew** (proportional to actual slewed degrees and wind load),
    - **Spin-down (shutdown)** (clamping to stabilize tower-top chatter during feather/stop), and
    - **Spin-up (startup)** (releasing to align into the wind, then re-clamping).
  - **Organic Map Wind-Regime Differentiation:** Because wear is driven by actual slewed degrees and start/stop cycles, maps with dynamic wind regimes (e.g., Colorado's `46°` spread / `38°` diurnal swing / `2.5d` frontal flips, California's `135°` daily coastal breeze swing, and Nevada's gusty lulls/restarts) naturally wear Yaw Brakes and Yaw Motors significantly faster than steady-wind maps (such as Texas's `10°` spread / `6°` diurnal swing)—with zero artificial per-map wear hacks.
  - **Minimal UI Clutter:** Keep Yaw Brake clamp/release states internal; surface condition cleanly through the two new Tier-4 SCADA sensors, SCADA alarms, inspection findings, and the 6-month `Inspections` tracker row (no extra state badges cluttering `TurbineDetailWindow`).

  ### 2. Staged Degradation & Operational Consequences
  - **Worn Yaw Brake (Low Pad Depth):**
    - Dropping below warning/critical depth raises SCADA alarms, degrades nacelle holding torque (increasing yaw drift/oscillation and tower-top vibration), and increases mechanical strain on the **Yaw Motor** and **Yaw Bearing** (`BL-114` synergy).
    - Reaching `0.0 mm` causes loss of yaw holding capability and forces a protective safety trip during high-wind conditions.
  - **Overheated / Worn Yaw Motor:**
    - High motor temperature triggers a SCADA alarm and temporarily **pauses active yaw tracking** until the motor cools down—resulting in growing yaw misalignment and real generation loss without immediately forcing an offline trip.
    - Sustained thermal overload or critical motor wear (especially following botched yaw brake service!) locks the yaw drive completely until a **Yaw Motor Replacement** work order is completed.

  ### 3. 6-Month Maintenance, Inspection Parity & Deferred `BL-110` Skill-Tier Coupling
  - **Built-In 6-Month `Inspections` Tracker Row:** Add **Yaw Brake & Caliper Maintenance** (`180-day` cycle, fleet-groupable) to the in-game `Inspections` tab (`InspectionTrackerCatalog`).
  - **Dedicated Work Orders (Stair-Stepped Ahead of `BL-110`):**
    - **`Yaw Brake & Caliper Service`** (plus fleet-sweep equivalent; future `BL-110` hook sets hidden `taskComplexityTier: COMPLEX`): Restores Yaw Brake pad thickness to `18.0 mm`, clears caliper drag, and resets the 180-day inspection timer.
    - **Deferred Botched-Maintenance Caliper Drag (`BL-110` Follow-Up Hook):** Core `BL-111` (3 PRs tracked in `BL-157`, Wave 3) ships **before** `BL-110` with `YawBrakeDragActive` unified cleanly with Chaos Chain 1 (`yaw-brake-drag-heat-cascade`). Once `BL-110` is implemented, performing Yaw Brake service improperly (e.g., assigning a `WIND_TECH_1` junior crew or fatigued crew who botches caliper clearance/pad seating) awards **0 XP** and leaves a **hidden caliper drag/binding defect** (`YawBrakeDragActive` / elevated drag multiplier) that causes **dramatically faster Yaw Motor wear and overheating** (observable via climbing Yaw Motor Temperature!).
    - **`Yaw Motor Replacement`** (future `BL-110` hook sets hidden `taskComplexityTier: COMPLEX`): Repairs/replaces a burned-out or failed yaw drive motor and restores full slewing capability.
  - **Included in All Inspections & Tests:** Include Yaw Brake pad/caliper condition and Yaw Motor thermal/drive checks inside routine turbine compliance inspections (`pw-routine-compliance`) and yaw functional tests.

  ### 4. Two New Single-Value 4-Tier OT/SCADA Sensors & OEM Alarms
  Both sensors register under existing supervised Tier-3 controller **`${turbineId}-PLC-YAWN`** (`ComponentKey: "yaw"`):
  1. **Yaw Brake Depth Gauge (`${turbineId}-YAW-BRK-DEP`):** Physical pad thickness in **`mm`** (`18.0 mm` fresh pad, Warning `<= 4.5 mm`, Critical `<= 2.0 mm` — authentic to industrial caliper depth gauges and clearly distinct from Rotor Holding Brake `%` wear), with 1:1 SCADA OEM alarms when worn low.
  2. **Yaw Motor Temperature (`${turbineId}-YAW-MOT-TMP`):** Continuous winding/housing temperature in **`°C`** (ambient-anchored baseline rising with slewing duty, high wind load, caliper drag, and Yaw Bearing drag from `BL-114`), with 1:1 SCADA OEM high-temp alarms.
- **Technical Notes:** - **Prerequisites (`BL-134`, `BL-135`) & Stair-Step Rollout (`BL-157`, Wave 3):** Implement after `BL-135` and `BL-134` (rate-limited yaw slew degrees directly drive yaw brake/motor wear). Deliver sequentially across 3 core PRs: **2A** (schemas, save migration, `TurbineInternalState` fields, `${turbineId}-YAW-BRK-DEP` & `${turbineId}-YAW-MOT-TMP` sensors/OEM alerts) → **2B** (brake/motor physics, thermal pause, `0.0 mm` high-wind trip, Chaos Chain 1 `yaw-brake-drag-heat-cascade` parity) → **2C** (`pw-yaw-brake-service`, `pw-fleet-yaw-brake-service`, `pw-yaw-motor-replacement`, `pw-routine-compliance` findings, and 180-day `InspectionTrackerCatalog` row). Step **2D** (`BL-110` skill-tier botched-service `0 XP` + caliper drag hook) is deferred to `BL-110`.
  - **4-Tier OT/SCADA Hierarchy & Canonical Units:**
    - Register `${turbineId}-YAW-BRK-DEP` (`mm`, low-threshold warning `<= 4.5 mm`, critical `<= 2.0 mm`) and `${turbineId}-YAW-MOT-TMP` (`°C`, high-threshold warning/critical, e.g., `>= 85.0 °C` / `>= 105.0 °C`) in `src/contracts/Domains/SensorCatalog.Turbine.cs` under `ComponentKey: "yaw"` and `ControllerModuleId: $"{turbineId}-PLC-YAWN"`.
    - Add 1:1 OEM alert definitions (e.g., `YAW-206` / `YAW-406` low pad depth, `YAW-207` / `YAW-407` yaw motor high temp) in `src/contracts/Domains/SensorOemAlertCatalog.cs` and project live readings in `src/adapters/SnapshotProjector/ScadaSensorStatusBuilder.Turbine.cs`.
    - Verify `COMMS_LOSS` cascades from `${turbineId}-PLC-YAWN`, onshore/offshore parity, and zero duplicate OEM alerts via OT/SCADA audit tests.
  - **Schemas & Domain State (Contract-First):**
    - Update `schemas/domains/turbine.schema.json`, `schemas/runtime/scada-snapshot.schema.json`, and `schemas/runtime/save-game.schema.json` with `yawBrakePadDepthMm` (`0.0..18.0`), `yawMotorTempC`, internal `yawMotorWearPct` / `yawBrakeDragMultiplier` (`INTERNAL_ONLY`, unifying with existing `YawBrakeDragActive` from Chaos Chain 1 `yaw-brake-drag-heat-cascade` without breaking existing Chaos tests!), `yawBrakeLastServicedDay`, and `yawMotorThermalLockout` / `yawMotorFailed` state.
    - Supply backward-compatible defaults in `src/persistence/SaveGameMigrator.cs` (e.g., `yawBrakePadDepthMm = 18.0`, `yawMotorTempC = ambient + 6`, `yawBrakeLastServicedDay = currentDay`, age-scaled initial pad depth for California's legacy fleet).
  - **Engine Physics (`src/engines/turbine-subsystems/`):**
    - Update `TurbineSubsystemsEngine.Operations.cs` to simulate yaw brake wear accumulation on every yaw slew angle delta AND during `SPINNING_DOWN` / `STARTING_*` transitions, plus staged consequences (low-depth drift/vibration + high-wind trip at `0 mm`; motor thermal pause causing yaw error power loss; critical wear locking yaw drive).
    - Update `TurbineSubsystemsEngine.ThermalAndDiagnostics.cs` to drive `yawMotorTempC` from slewing load, ambient temp, caliper drag (`YawBrakeDragActive` / botched-maintenance drag), and Yaw Bearing resistance (`BL-114`).
  - **Dispatch Catalog, Work Orders & Inspections:**
    - Add `pw-yaw-brake-service` (plus fleet sweep `pw-fleet-yaw-brake-service`) and `pw-yaw-motor-replacement` in `data/dispatch/dispatch-catalog.json` & `src/contracts/Domains/DispatchCatalog.cs` (validated by `tools/schema-validator/validate.py`; classify as `taskComplexityTier: "COMPLEX"` when `BL-110` lands).
    - Wire completion & botched-maintenance outcomes in `WorkFleetEmergencyEngine.WorkOrders.cs` and `TurbineSubsystemsEngine.Commands.cs` (including Yaw Brake & Yaw Motor findings inside `pw-routine-compliance`).
    - Add the 180-day built-in Yaw Brake Maintenance row (and `SingleToFleetSweepMap` mapping) in `src/ui/Helpers/InspectionTrackerCatalog.cs`.
  - **Verification:** Add headless deterministic regression tests under `tests/integration/` verifying: (1) Colorado/California dynamic-wind maps wear `yawBrakePadDepthMm` measurably faster than steady Texas, (2) spin-up and spin-down transitions accrue yaw brake wear, (3) botched `pw-yaw-brake-service` by an underqualified crew (`BL-110`) induces hidden caliper drag that accelerates yaw motor wear and triggers `YAW-207`/`YAW-407` high-temp yaw-tracking pause, (4) worn brake depth triggers `YAW-206`/`YAW-406` and high-wind protective trip at `0 mm`, and (5) existing `yaw-brake-drag-heat-cascade` Chaos Chain 1 tests stay green.

### ✅ `[BL-134]` Realistic Turbine Yaw Slew, Active Untwist Rotation & Pre-Start Wind-Envelope Alignment

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />My massive utility nacelles are supposed to track the wind with real mechanical authority instead of whipping around in one tick like possessed weathervanes, <b>BUT</b> right now yaw snaps instantaneously without rate limits, deadbands, physical cable-untwist motion, or pre-start alignment checks, <b>THEREFORE</b> enforce <code>~25-30 deg/min</code> yaw slew limits, running and parked deadbands, active untwist rotation, and a pre-start wind-envelope alignment gate—because physics is <i>not</i> optional on my plant!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Completed:** 2026-12-26
- **Details:** Replace WindPark's instantaneous single-tick nacelle yaw snapping with realistic utility-scale wind turbine yaw kinematics, physically rotating cable-untwist motion, and a pre-start wind-envelope alignment gate:

  1. **Rate-Limited Yaw Slew & Deadband (Zero Instant Snapping):**
     - Replace single-tick snapping to `WindDirectionDeg + WakeSteeringOffsetDeg` with realistic multi-MW yaw slew (`~25-30 deg/min`, ~0.45 deg/s) and a yaw deadband (`~6-8 deg` while running, `~15-20 deg` while parked/feathered with yaw power) to avoid motor chatter.
     - Always derive `CableTwistTurns` directly from the actual slewed angular delta (`actualDeltaDeg / 360.0`) so `YawAngleDeg`, `YawErrorDeg`, and `CableTwistTurns` remain strictly coupled and never drift out of sync.

  2. **Physical Rotation & Proportional Duration During Down-Tower Cable Untwist (`YAW_CABLE_UNTWIST`):**
     - Physically rotate `YawAngleDeg` across each untwist tick in the unwind direction at realistic slew speed instead of locking `YawAngleDeg` onto the wind direction while `CableTwistTurns` counts down.
     - Replace the temporary hardcoded 15-minute minimum untwist timer (`Math.Max(15, Math.Ceiling(|CableTwistTurns| * 5.0))`, marked with `TODO(BL-134)` in `TurbineSubsystemsEngine.Commands.cs` and `TurbineSubsystemsEngine.Operations.cs`) with physics-driven duration proportional to remaining twist angle divided by yaw slew speed (`|CableTwistTurns| * 360 deg / yawSlewDegPerMin`), so light twists unwind quickly and heavy twists take proportionally longer.
     - Unwind down-tower cable all the way to exact cable neutral (`0.00` turns, physically rotating `YawAngleDeg` at slew speed), then automatically have the Yaw PLC re-align the nacelle back into the wind (updating `CableTwistTurns` slightly within `[-0.5, +0.5]` from `0.00`) before completing the untwist cycle and entering Parked.

  3. **Pre-Start Wind-Envelope Yaw Alignment Gate (`STARTING_YAW_ALIGNMENT`):**
     - Before releasing the rotor holding brake (`STARTING_BRAKE_RELEASE`) and pitching blades out of feather (`88 deg`), check whether static yaw misalignment exceeds the startup envelope (`|yawError| > 15 deg`, e.g., after a wind shift during LOTO, maintenance, or cable untwist).
     - If misaligned, enter a `STARTING_YAW_ALIGNMENT` transition phase that holds blades feathered and the holding brake engaged while slewing the nacelle into the wind (choosing the shortest direction that respects cable-twist limits), transitioning to `STARTING_BRAKE_RELEASE` -> `STARTING_GRID_SYNC` only once `|yawError| <= 10 deg`.

  4. **Parked/Curtailed vs. LOTO/Blackout Tracking & Unified `YawErrorDeg` Geometry:**
     - Turbines in normal standby, curtailment, or high-wind cut-out with yaw power (grid aux or active Yaw Backup Battery) continue tracking wind direction within a wider deadband (`~15-20 deg`) to avoid broadside storm loads.
     - Turbines under LOTO, yaw fault lockout, or utility blackout without a yaw backup battery remain genuinely frozen at their last `YawAngleDeg`, so wind shifts organically build real `YawErrorDeg` and trigger broadside protection (`YAW-405`) without diverging from the `{uid}-YAW-ERR` sensor calculation.
- **Technical Notes:** - **Prerequisite (`BL-135`):** Implement after `BL-135` so unified `{uid}-YAW-ERR` projection builds on Phase 1 `SensorDescriptor` and `STARTING_YAW_ALIGNMENT` plugs cleanly into Phase 3's exclusive lifecycle/transition state and `[Flags] TurbineLockoutReason`.
  - **Stair-Step Rollout (`BL-157`, Wave 2 — 3 Isolated PRs):** Deliver sequentially as **1A** (unified `YawErrorDeg` + rate-limited slew + LOTO freeze, extracting yaw stepping into a cohesive `src/engines/turbine-subsystems/TurbineSubsystemsEngine.Yaw.cs`) → **1B** (physical untwist to `0.00` turns + automatic Yaw PLC wind re-alignment before entering Parked) → **1C** (`STARTING_YAW_ALIGNMENT` pre-start gate + `BL-145` lockouts + `ACTION_BTN` ETA).
  - **Schemas (Contract-First):** Update `schemas/domains/turbine.schema.json` (add `STARTING_YAW_ALIGNMENT` to `TurbineTransitionPhase`, update paired schema documentation), `schemas/runtime/scada-snapshot.schema.json`, and `schemas/runtime/save-game.schema.json` if needed; run `uv run tools/schema-validator/validate.py`.
  - **Engine Physics (`src/engines/turbine-subsystems/`):**
    - `TurbineSubsystemsEngine.Operations.cs`: Replace instant snapping (`L1566-L1568`, `L1813`) and wind-locked untwist azimuth (`L603`, `L618`, `L633`) with unified rate-limited yaw stepping (`~25-30 deg/min`, deadband hysteresis) and `CableTwistTurns += actualDeltaDeg / 360.0`. Gate `STARTING_BRAKE_RELEASE` behind `STARTING_YAW_ALIGNMENT` when `|yawError| > 15 deg`.
    - `TurbineSubsystemsEngine.ThermalAndDiagnostics.cs`: Align `UpdateStoppedTelemetry` (`L608-L624`) and storm broadside logic (`L1015`, `L1053`) so `YawErrorDeg` is consistently derived from true `(YawAngleDeg - WindDirectionDeg)` geometry (preserving BL-074 Yaw Backup Battery `YAW-205`/`YAW-405` behavior and tests).
  - **Snapshot, Sensors & `ACTION_BTN`:**
    - `src/adapters/SnapshotProjector/ScadaSnapshotProjector.cs`: Map `STARTING_YAW_ALIGNMENT` into `ProjectActiveActuators` (`ACTION_BTN:TURBINE:SPIN_UP_RUN` `EXECUTING` state) with estimated ticks remaining based on angular error / slew rate.
    - `src/adapters/SnapshotProjector/ScadaSensorStatusBuilder.Turbine.cs`: Unify `{uid}-YAW-ERR` (`L821`) with canonical engine `YawErrorDeg` so SCADA displays match engine protection state.
  - **Synergy with `BL-111`:** Rate-limited actual slewed degrees and pre-start alignment directly feed `BL-111` (Yaw Brake & Yaw Motor wear/temperature mechanics) without requiring artificial slew approximations.
  - **Tests:** Add deterministic headless regression tests under `tests/integration/` verifying: (1) parked LOTO turbine freezes `YawAngleDeg` across a 120 deg wind shift and enters `STARTING_YAW_ALIGNMENT` before brake release on restart, (2) active untwist visibly rotates `YawAngleDeg` in sync with `CableTwistTurns` without snapping, (3) normal running slew rate respects `deg/min` bounds and deadband, and (4) existing BL-030, BL-074, and BL-125 yaw/untwist/blackout tests pass.

### ✅ `[BL-094]` `SensorDetailWindow` Tabbed Redesign & Configurable Per-Sensor Telemetry Sampling (`Max 64 Points`)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Ugh, I want to inspect a single sensor's diagnostics without scrolling down a mile-long page or blowing up memory, <b>BUT</b> right now <code>SensorDetailWindow</code> feels cramped and locks telemetry history into one rigid span instead of letting me choose tight bursts or multi-day trends, <b>THEREFORE</b> redesign it into a tabbed <code>1020 x 720</code> console with zero scroll on Tab 1 and configurable <code>Max 64 Points</code> per-sensor telemetry sampling—so I get razor-sharp charts without torching my RAM!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Completed:** 2026-12-26
- **Details:** Mock-up and refine `SensorDetailWindow` into a cleaner tabbed diagnostics console and upgrade compact sensor telemetry history so operators can capture shorter high-detail or longer multi-day trend windows while keeping memory tightly bounded:
  - **Tabbed `SensorDetailWindow` Layout (`1020 × 720`, Zero Scroll on Tab 1):** Modeless console matching `BessControlsWindow` chrome (`File` / `View` with radio dots + `Ctrl+1..3` / `Help` menu bar) with a compact pinned header (live status badge, Format A sensor name with no format badge, clickable 4-tier OT breadcrumb (`Tier 2 Asset/Location › Tier 3 Controller › Sensor ID`, omitting redundant facility root), live reading pill, and `Watch` toggle), a 4-card Hero Strip inside Tab 1 (**`Telemetry`**), **`Monitors & Thresholds`**, and **`Alerts History`** (using `BL-093`'s unified `Long` alarm card). Sized at **`1020 × 720`** so all Tab 1 content fits immediately without vertical scrolling.
  - **Clean Footer & Dual-Metric Chart Tooltip:** Zero bottom-row status text messages (actions reflected directly in the UI). Chart hover shows both a vertical sample guide and a horizontal cursor line with dual-metric tooltip (`Sample (<time>): <value>` + `Cursor: <Y-axis value at mouse pointer>`) to help pick exact `USR-*` thresholds.
  - **Reset Telemetry History (`Reset History`):** Button immediately right of `Reboot Sensor` opening a `CANCEL` / Purple `PROCEED` confirmation dialog; clears the sensor's 64-point buffer and resets `Min`/`Avg`/`Max`/`Std Dev`/`Trend` statistics via `SensorHistoryStore.ClearHistory(sensorId)` / `ISimulationSessionHost.ClearSensorHistory(sensorId)`.
  - **Nullable `NO DATA` Ring-Buffer Gaps (`UNKN` on `COMMS_LOSS`):** Record `float.NaN` in `SensorHistoryPoint.Value` (`public bool HasValue => float.IsFinite(Value);` — zero struct bloat) when a sensor is `COMMS_LOSS`, `TIMEOUT`, `HW FAULT`, or `REBOOTING`. Serialize `NaN` as JSON `null` in `SaveGameSerializer`'s compact `"v"` parallel array (backward-compatible with legacy numeric arrays). Display live reading as `UNKN` during outages, break the chart polyline across `null` gaps with shaded `NO DATA` bands, and exclude `null` entries from `Min`/`Avg`/`Max`/`Std Dev`/`Trend` (showing `valid/total` counts).
  - **Parent-Asset `LOTO` Visual Parity:** When a sensor's parent asset is isolated under LOTO while the sensor itself remains online (e.g., `BES-001` LOTO), display LOTO Grey (`#9CA3AF`) status badge, Tier-2 breadcrumb `[LOTO]` badge, and Hero Card 1 border while continuing to plot valid live readings (e.g., `0.0%` coolant flow).
  - **Scrollable `Copy to All` Confirmation Preview:** Clicking `Copy to All` on a `USR-*` rule opens a 3-row SCADA confirmation dialog (`CANCEL` / Purple `PROCEED`) with a summary strip (`Targets`, `Will copy`, `Already configured`) and a scrollable fleet-scale list showing `WILL COPY` vs `SKIP (EXISTS)` badges.
  - **Fact-Only SCADA (No Prescriptive Diagnostic Banner):** Remove the bottom diagnostic/report banner from `SensorDetailWindow` entirely; all status, threshold, install/service provenance, trend/spread, and controller facts live in the Hero Strip, Chart, and 6-Stat Strip (`Min`, `Avg`, `Max`, `Std Dev σ`, `Trend Δ/hr`, `Margin to Warn`) with zero prescriptive guidance or interpretations telling operators what to do or think.
  - **Three Distinct Single-Sensor Work Orders (`Inspect`, `Test`, `Service`):** Replace the legacy `"SCADA Sensor Diagnostics, Calibration & Replacement"` job with three precise templates in `data/dispatch/dispatch-catalog.json` and matching pinned-footer launchers:
    - **`Inspect Sensor...`** (`pw-sensor-inspect`, No LOTO, `$0`, `25 min`, `SEN / INSP`) — visual & wiring inspection.
    - **`Test Sensor...`** (`pw-sensor-test`, No LOTO, `$250`, `40 min`, `SEN / TEST`) — signal & loop verification test.
    - **`Service Sensor...`** (`pw-sensor-service`, LOTO required, `$800`, `60 min`, `SEN / SERV`) — calibration & hardware replacement.
  - **Configurable Per-Sensor Sampling Intervals (`Max 64 Points` Cap):** Replace the hardcoded global `15`-tick sampling interval in `SensorHistoryStore` with quick-select interval buttons per sensor so operators can trade window length vs. granularity while strictly capping every sensor at **64 data points** (`MaxSamplesPerSensor = 64`):
    - Align the selectable interval ladder cleanly to WindPark's deterministic **`1 tick = 1 simulated minute`** clock (e.g., `1m`, `5m`, `15m`, `30m`, `1h`, and/or longer multi-hour buckets for multi-day trends — finalize exact preset buttons during `/plan` so every option maps cleanly to real simulation ticks with zero synthetic sub-tick noise).
    - Assign smart default cadences by sensor class so fast/safety-critical sensors (e.g., generator tachometer, fire/smoke detectors, breaker contacts) record finer short-horizon snapshots while slow environmental sensors (e.g., site air density, ambient temperature probe) capture longer horizons automatically.
  - **Read-Only Factory Status Bands & Overlay Clarity:**
    - Surface each sensor's declarative factory status thresholds (`WarningThreshold` / `CriticalThreshold`, upper/lower/band direction, or discrete contact indicator) directly in `SensorDetailWindow` — including labeled numeric threshold markers and a Y-axis scale on the chart plus an explicit **`FACTORY STATUS BANDS (READ-ONLY)`** card in `Monitors & Thresholds` — so operators can always see why a sensor reads `ONLINE`, `WARNING`, or `CRITICAL` even when it has no pre-defined OEM SCADA alarms.
    - Keep factory status bands **read-only** (matching real OEM PLC/BMS firmware); clearly distinguish them from **Pre-Defined OEM SCADA Monitors** (1:1 factory alarms) and editable custom **`USR-*`** operator rules (all three independently toggleable as chart overlays, plus `Y-Axis: Fit Data` vs `Show All Thresholds`).
  - **Scale & Performance Guardrails (Thousands of Sensors at `100X`):** Benchmark per-tick CPU, memory, and save-file impact for fine sampling intervals (`1m`), and enforce clean safeguards (e.g., bounded per-sensor cadence defaults, ring-buffer array reuse without list shifting, and/or fast-cadence throttling/caps) so scaling to large multi-turbine plants never degrades `100X` fast-forward performance.
    - **Eliminate Per-Tick Full-Fleet `BuildAllSensors()` Materialization:** `SensorHistoryStore.RecordSnapshot` currently calls `ScadaSensorStatusBuilder.BuildAllSensors(snapshot)` on every tick (building ~2,800+ `ScadaSensorStatusItem` display records and formatted strings even on non-sample ticks). Refactor sampling to read numeric values directly from `SensorDescriptor`s and sample only sensors whose per-sensor interval elapsed on the current tick; append the single live reading on demand inside `GetSensorHistory(sensorId)` when a sensor chart is open.
    - **Targeted Single-Sensor Evaluation for `USR-*` Rules (& Watchlist):** Pair that refactor with a targeted single-sensor evaluation helper in `ScadaSensorStatusBuilder` so `UserSensorAlarmStore.Evaluate` (and `Watchlist` refreshes where applicable) stop allocating a full-fleet `.ToDictionary(...)` over all sensors every tick — eliminating the primary ~63 MB/s GC allocation driver in one pass ahead of `BL-137` (additional cooling sensors) and under `BL-141` stress load.
- **Technical Notes:** - **Prerequisite (`BL-135` & `BL-141`):** Wait for `BL-135` Phase 1 (`SensorDescriptor` registry in `src/contracts/Domains/`) so smart per-sensor-class default sampling cadences (`DefaultSampleIntervalTicks` / sensor-class metadata) attach directly to declarative descriptors instead of adding a parallel sensor switch-table. Sequence after `BL-141` so this work is re-analyzed with a higher reasoning model against a fresh `tools/Profile-WindPark.ps1 -Mode Stress` baseline (and verified afterward via `-Mode Compare`).
  - **Sensor Projection & `USR-*` Rule Hot-Path Files (`src/adapters/SnapshotProjector/ScadaSensorStatusBuilder.cs`, `src/adapters/Session/UserSensorAlarmStore.cs`):** Add a targeted single-sensor descriptor evaluation helper so `SensorHistoryStore`, `UserSensorAlarmStore.Evaluate`, and `Watchlist` refreshes avoid per-tick full-fleet `BuildAllSensors()` materialization and dictionary allocation.
    - **BL-141 Baseline Evidence:** `BuildAllSensors` averaged `2.08 ms/tick` (`31.1 ms/s` BG CPU) and drove `28.9 ms/s` of `ConditionalWeakTable.Container.Finalize` churn via `AllSensorsCache`. Also optimize internal `ScadaSensorStatusBuilder` paths when the `Sensors` tab is open: cache `ControllerModuleCatalog.ResolveByModuleId` by `(moduleId, archetype)` (`2.6 ms/s`) and skip `BuildHealthMapFast` dictionary allocations (`1.3 ms/s`) when a turbine has zero faulted/glitched/rebooting sensors.
    - **Compact Persistence Coordination:** Coordinate compact `SensorHistory` storage (e.g., parallel arrays instead of ~180k JSON objects) with `BL-149`'s streaming compact `SaveGameSerializer` pass.
  - **Ring-Buffer & Persistence (`src/contracts/Domains/SensorHealthContracts.cs`, `src/persistence/SaveGameSerializer.cs`, `src/adapters/Session/SensorHistoryStore.cs`, `src/adapters/Session/ISimulationSessionHost.cs`, `src/adapters/Session/SimulationSessionHost.cs`, `src/persistence/SaveGameModels.cs`, `src/persistence/SaveGameMigrator.cs`, `schemas/runtime/save-game.schema.json`):** Add `public bool HasValue => float.IsFinite(Value);` to `SensorHistoryPoint`, serialize non-finite values as JSON `null` in `SaveGameSerializer`'s compact `"v"` array (reading both JSON `null` and legacy numbers safely), support per-sensor `SampleIntervalTicks` overrides (persisted backward-compatibly in `SaveSessionBuffers` with sensor-class defaults), replace `List.RemoveAt(0)` with O(1) circular buffers where beneficial, and preserve deterministic snapshot recording.
  - **Tabbed UI & Mock-up (`docs/ui/sensor-detail-mockup.html`, `src/ui/SensorDetailWindow.xaml(.cs)`, `src/ui/ViewModels/SensorDetailViewModel.cs`):** Lock `docs/ui/sensor-detail-mockup.html` Rev 4 (`1020 × 720`, zero vertical scroll on Tab 1, `File / View / Help` menu bar matching `BessControlsWindow`, no `"Format A"` badge, zero bottom-row status text, dual-metric chart tooltip, `Reset History` right of `Reboot Sensor`, scrollable `Copy to All` preview modal, parent-asset `LOTO` state, `COMMS_LOSS` `UNKN` + `null` gap bands, fact-only SCADA with bottom diagnostic banner removed, `FACTORY STATUS BANDS (READ-ONLY)`, and `Inspect` / `Test` / `Service` footer launchers) as the visual source of truth before C#/XAML edits. Preserve `[WP-SENSDET-*]` tags, `DialogSizeMemory`, and `BL-083` Help/Walkthrough parity, and add performance/determinism tests under `tests/`.
    - **Dispatch Template Split:** Update `data/dispatch/dispatch-catalog.json`, `src/contracts/Domains/DispatchContracts.cs`, and any engine/test references for `pw-sensor-inspect`, `pw-sensor-test`, and `pw-sensor-service` (removing the old `"SCADA Sensor Diagnostics, Calibration & Replacement"` description/role).
    - **Built-In Threshold Visualization Gaps (from BESS `COOL-FLW` Investigation):** `RenderHistoryGraph` in `src/ui/SensorDetailWindow.xaml.cs` currently draws unlabeled translucent green/yellow/red `DrawBand` rectangles with no Y-axis ticks or numeric labels; `TWO_SIDED_BAND` sensors also only expose upper thresholds on `ScadaSensorStatusItem` and will need lower-band metadata or descriptor lookup for complete band rendering. `NewRuleThresholdText` silently seeds from `WarningThreshold` without surfacing it to the user.
  - **Deferred Walkthrough Surface (`src/ui/Helpers/UiWalkthroughCatalog.cs`):** `sensor-detail` walkthrough added (`3` fact-only steps covering breadcrumb, cadence/overlays, and `Reset History`/field dispatch) and wired to `WP_SENSDET_MENUBAR`.
  - **Completed & Verified (`feat/bl-094-sensor-detail`):**
    - Mock-up Rev 4 Final approved and implemented (`1020 × 720`, zero vertical scroll on Tab 1, `File / View / Help` radio-dot menu bar + `Ctrl+1..3`, clickable `Tier 2 > Tier 3 > Sensor` breadcrumb, `COMMS_LOSS` Sky Blue `UNKN` + `NaN`/JSON `null` `NO DATA` gap bands, parent-asset `LOTO` Grey parity, dual-metric chart tooltip, `Reset History`, scrollable `CopyUserRulePreviewDialog`, 3 sensor work orders `pw-sensor-inspect`/`pw-sensor-test`/`pw-sensor-service`, `InstalledDay`/`LastServiceType`/`LastServiceAction` provenance, O(1) 64-pt circular `SensorHistoryStore`, and `TryBuildSingleSensor`/`SampleNumericReadings` hot-path refactor).
    - **Tooltip Polish & 0/1-Point States (`d79fda9`, `dec794b`):** Fixed `WP_SENSDET_TOOLTIP_CURSOR` Sky Blue brush (`ScadaInfoAccentBrush`), moved `WP_SENSDET_TOOLTIP` into a dedicated non-hit-testable overlay `Canvas` with 24px horizontal flip hysteresis and live-tick hover persistence (eliminating `Margin`/`DesiredSize` jitter), and added fact-only `0`-point (`AWAITING FIRST SAMPLE (0/64)`) and `1`-point (`1/64 SAMPLE RECORDED (AT NOW)`) chart watermarks, elapsed X-axis labels, and hover states.
    - **Verified & Playtested:** Live playtests passed cleanly. `validate.py` PASS (`174` `CODEBASE_MAP` paths), `backlog.py validate` PASS, `tests/backlog` `10/10`, `tests/perf` `5/5`, `dotnet build -c Release` `0 warnings, 0 errors`, `WindPark.Tests` `492/492`, `WindPark.UI.Tests` `302/302`, and 11/11 96-DPI PNG visual captures audited cleanly (Dark + Light themes, including dual-metric hover tooltip, 0-point, and 1-point states).

### ✅ `[BL-133]` Buildable Auxiliary Power Assets (UPS-001, ATS-001, GEN-001): Greenfield Construction, Sensor-Verified Breaker Control Power, 3-Mode Unit Controls & Switchyard Lamps

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Listen up—if I'm building a greenfield wind plant from raw dirt, my <code>UPS-001</code>, <code>ATS-001</code>, and <code>GEN-001</code> shouldn't just materialize out of thin air, <b>BUT</b> right now those vital auxiliary power units aren't first-class buildable assets with a sensor-verified remote breaker control-power chain and symmetric 3-mode controls, <b>THEREFORE</b> promote all three into constructible, SCADA-monitored assets with Switchyard control-power lamps, 4-tier sensors, and zero-crew contractor recovery—because no control power means no clicking breakers!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** High
- **Completed:** 2026-12-24
- **Details:** Promote the emergency station UPS (`UPS-001`), Automatic Transfer Switch (`ATS-001`), and Backup Diesel Generator (`GEN-001`) into first-class buildable, manageable plant assets alongside the Initial Substation (`SUB-001`), with an explicit **sensor-verified remote breaker control-power chain**, symmetric 3-mode unit controls, Switchyard control-power lamps, 4-tier OT/SCADA sensors and OEM alerts, and zero-crew contractor recovery:

  - **Separate Greenfield Construction Orders (Soft Physical Realism):**
    - On greenfield (`FROM_SCRATCH`) maps such as Nevada, create separate capital construction orders buildable concurrently in any order for:
      1. `GEN-001` — Backup Diesel Generator
      2. `ATS-001` — Automatic Transfer Switch
      3. `UPS-001` — Station Emergency UPS (125 V DC Bank & Charger)
      4. `SUB-001` — Initial Substation (Tier 1)
    - Established (non-greenfield) maps start with `SUB-001`, `ATS-001`, `UPS-001`, and `GEN-001` already commissioned, breakers **CLOSED**, LOTO **OFF**, `UPS-001` and `GEN-001` in **`Auto / Standby`**, `ATS-001` in **`AUTO` (`GRID`)**, and all breaker control-power lamps **LIT**.
  - **Pre-Commissioning & Contractor Handover States (Greenfield):**
    - While greenfield assets are unbuilt, the plant operates in a clean pre-commissioning site-prep state with zero false `AUX-403` blackout alarm spam, zero orphan sensors/controllers across **all** unbuilt plant equipment (`SUB-001-*`, `BES-001-*`, `FDR-001-*`, `FDR-002-*`, `GEN-001-*`, `UPS-001-*`, `ATS-001-*` gated via `BL-135` `SensorDescriptor.IsInstalled` predicates rather than only BESS racks and turbines), and starter-battery idle decay paused while `!IsDieselBuilt`.
    - Newly constructed units (`UPS-001`, `ATS-001`, `GEN-001`, `SUB-001`, `BES-001`, feeders, turbines) are handed over **breaker OPEN**, **LOTO ON**, and in **`Idle / Off`**:
      - **`UPS-001`:** Installed at **42% battery charge** (`Idle / Off`, `0 V` output). Cannot float-charge until switched to `Auto / Standby` with breaker closed and `ATS-001` powered by Grid, Diesel, or BESS.
      - **`GEN-001`:** Installed with **0% fuel** and **26.4 V nominal (100%) 24 V DC starting battery** (`Idle / Off`, `0 V` output). Preserves `BL-116`'s `0.09 V/day` idle starter-battery decay once built (no automatic ATS trickle-charger).
  - **Symmetric 3-Mode Unit Controls (`Auto / Standby`, `Start / Run`, `Idle / Off`) on `UPS-001` & `GEN-001`:**
    - Operators can actuate these controls on any healthy (non-destroyed, non-faulted, non-fire) unit in Switchyard Details:
      - **`Idle / Off`:** Completely offline (`0 V` output, no battery charging, no automatic blackout pickup).
      - **`Auto / Standby`:** Normal online posture (`GEN-001` waits for ATS auto-start when breaker CLOSED & LOTO OFF and auto-stops after grid return; `UPS-001` float-charges from `ATS-001` when AC is present and auto-bridges if AC drops).
      - **`Start / Run`:** Manual forced active run/energize (`GEN-001` cranks off its 24 V battery if fueled, spools up over 3 ticks, stabilizes at `480 V AC`; `UPS-001` energizes `125 V DC` output in 1 tick while SoC > 0%). Allowed with **breaker OPEN** for no-load warm-up/voltage stabilization (updating `BL-117` so open breaker allows manual warm-up while active **LOTO still blocks `Start / Run`**). Both units remain in `Start / Run` until switched back to `Auto / Standby` or `Idle / Off`.
  - **Virtual SCADA LOTO & Sensor-Verified Breaker Control-Power Chain (Zero Hidden Magic):**
    - **Virtual Control-Panel LOTO:** Electrical LOTO is a virtual SCADA lockout tag and can be set or removed at `0 V` control power (unless blocked by a closed breaker or a faulted/destroyed/emergency lockout). Closing any breaker requires **`!LotoLocked` AND control-power lamp LIT**.
    - **Self-Powered Black-Start Breakers:**
      - `UPS-001` breaker checks `UPS-001-OUT-V` (`125 V DC` output voltage sensor).
      - `GEN-001` breaker checks `GEN-001-OUT-V` (`480 V AC` output voltage sensor).
      - `BES-001` breaker checks `BES-001` DC bank voltage sensor (whenever built, healthy, and `SoC > 10%` — black-start parity).
    - **`ATS-001` Breaker & Downstream Chain:**
      - `ATS-001` breaker lamp lights when any upstream source (`UPS-001`, `GEN-001`, or live `SUB-001`/`BES-001`) feeds its input terminals.
      - Closing `ATS-001` (when not set to `MANUAL: OFF`) energizes the station auxiliary bus so `ATS-001-BUS-V` reads energized, lighting the control-power lamps on `SUB-001`, `FDR-*`, and non-blackstart circuits.
      - Remove the temporary stopgap that allowed closing `SUB-001` at `0 V` on a live 138 kV grid so greenfield energization genuinely flows through `UPS-001`/`GEN-001` -> `ATS-001` -> `SUB-001`.
    - **True SCADA Fail-Safe Sensor Interlock:** If a backing voltage sensor (`UPS-001-OUT-V`, `GEN-001-OUT-V`, `ATS-001-BUS-V`, or `BES-001` DC voltage) or its Tier-3 controller enters `COMMS_LOSS` or hardware fault, its control-power lamp turns **Amber (Fault)** and remote Breaker **CLOSE** is fail-safe blocked with an explicit sensor-fault message until the controller is rebooted or the sensor is repaired (Breaker **OPEN** stays spring-trip/fail-safe allowed).
  - **4-Tier Single-Value OT/SCADA Sensors, Controllers & Switchyard Lamps:**
    - Model `UPS-001` (`UPS-001-PLC`), `ATS-001` (`ATS-001-PLC`), and `GEN-001` (`GEN-001-RTU-AUX`) as distinct Tier-2 host entities with supervised Tier-3 controllers and strictly single-value Tier-4 sensors (zero multi-value sensors):
      - `ATS-001`: lean pair `ATS-001-BUS-V` (output bus voltage) + `ATS-001-STATE` (active source/position).
      - `UPS-001`: `UPS-001-OUT-V` (125 V DC output voltage) + SoC / mode / charger current / inverter temp sensors.
      - `GEN-001`: `GEN-001-OUT-V` (480 V AC output voltage) + existing `BL-116` diesel sensor suite.
    - **Switchyard Control-Power Lamp (`BessGridControlWindow`):** Compact recessed LED/lamp dot on every breaker row — **Teal (`#2DD4BF`)** = verified control power, **Dark Slate (`#33465C`)** = `0 V` / unpowered, **Amber (`#F59E0B`)** = backing voltage sensor fault / `COMMS_LOSS`, with tooltip naming the exact backing sensor/controller.
  - **Zero-Crew External Contractor Fuel & OEM Diesel Recovery (All Maps):**
    - Ensure external fuel tanker delivery (`ec-diesel-fuel-delivery`) works with **0 Plant Crews** across all maps.
    - Add an **External Contractor OEM Diesel Field Service / Jump-Start** dispatch template (`ec-diesel-gen-service`, higher cost `~$4,200` vs. `$1,450` Plant Workforce, **0 Plant Crews required**) so a 0-crew site can always recover even if both `UPS-001` (0%) and `GEN-001`'s 24 V starter battery (< `21.0 V`) are depleted without breaking `BL-116`'s idle-decay gameplay.
  - **Backlog Alignment:** Directly aligns with and shares implementation surface with `BL-120` (`UPS-001` breaker & 2-step LOTO) and delivers the core zero-crew dark-blackout recovery mechanism for `BL-127` (unpowered virtual LOTO removal + local healthy `Start / Run` + self-powered breaker lamps + 0-crew OEM diesel service).
- **Technical Notes:** - **Prerequisite (`BL-135`):** Implement after `BL-135` so `UPS-001`/`ATS-001`/`GEN-001` sensors (including discrete `ATS-001-STATE` and dynamic `IsUpsBuilt`/`IsAtsBuilt`/`IsDieselBuilt` filtering) register through Phase 1 `SensorDescriptor` in `src/contracts/Domains/`—which `PlantBessGridEngine` can directly query for sensor-verified breaker control power—and auxiliary/diesel fields build cleanly on Phase 3's canonical `PlantBessGridState` sub-records.
  - **No Legacy Save Migration Required:** Early playtesting phase; do not add legacy save-file backfill or migration shims for newly added `IsBuilt`/commissioned flags or unit mode fields on `UPS-001`, `ATS-001`, or `GEN-001` (new saves initialize cleanly from map presets).
  - **Schemas & Catalogs (Contract-First):**
    - Update `schemas/domains/plant-bess-grid.schema.json`, `schemas/domains/work-emergency.schema.json`, `schemas/common/command-envelope.schema.json`, `schemas/presets/upgrade-catalog.schema.json`, and `schemas/runtime/scada-snapshot.schema.json` (plus paired schema skills) to add `IsUpsBuilt`, `IsAtsBuilt`, `IsDieselBuilt`, symmetric `AuxUnitOperatingMode` (`IDLE_OFF`, `AUTO_STANDBY`, `START_RUN`) for `UPS-001` & `GEN-001`, `ATS-001` transfer mode & manual source enums, `ATS_LOTO` gate kind, and new construction/mode commands.
    - Add greenfield build projects for `GEN-001`, `ATS-001`, and `UPS-001` in `data/upgrades/upgrade-catalog.json` (gate existing retrofits `INF_BLACKSTART_DIESEL_UPG` and `INF_STATION_UPS_UPGRADE` on the base unit being built first).
    - Add `ec-diesel-gen-service` (External Contractor OEM Diesel Field Service / Jump-Start, `~$4,200`, 0 Plant Crews) and ensure `ec-diesel-fuel-delivery` works with 0 Plant Crews across all maps in `data/dispatch/dispatch-catalog.json`.
  - **4-Tier OT/SCADA Hierarchy & Sensor-Driven Control Power:**
    - Register supervised Tier-3 controllers (`UPS-001-PLC`, `ATS-001-PLC`, `GEN-001-RTU-AUX`) in `src/contracts/Domains/SensorHealthContracts.cs` (`ControllerModuleCatalog`), strictly single-value Tier-4 sensors (`UPS-001-OUT-V`, `GEN-001-OUT-V`, `ATS-001-BUS-V`, `ATS-001-STATE`, etc.) in `src/contracts/Domains/SensorCatalog.PlantAndSite.cs`, 1:1 OEM alerts in `src/contracts/Domains/SensorOemAlertCatalog.cs`, and live status projection in `src/adapters/SnapshotProjector/ScadaSensorStatusBuilder.PlantAndSite.cs` — dynamically filtered by each unit's built flag so unbuilt assets expose zero orphan sensors/controllers.
    - Add an explicit internal control-power resolver in `PlantBessGridEngine` evaluating each breaker's backing Tier-4 voltage sensor (checking live voltage + sensor/controller health for fail-safe `COMMS_LOSS`/fault blocking) and projecting lamp state (`ENERGIZED`, `UNPOWERED`, `SENSOR_FAULT`) + backing sensor ID for `BessGridControlViewModel`.
  - **Simulation Engines (`PlantBessGridEngine` & `WorkFleetEmergencyEngine`):**
    - `src/engines/plant-bess-grid/PlantBessGridEngine.cs` & `.Diesel.cs`: Remove the temporary live-138kV `SUB-001` `0 V` close stopgap; allow virtual LOTO set/remove at `0 V` (unless closed or faulted/destroyed); update `TryStartDieselGeneratorCore` so manual `Start / Run` succeeds with `GEN-001` breaker OPEN (still blocked while `LotoLocked`, and ATS Auto-Start still requires breaker CLOSED + LOTO OFF); pause `GEN-001` starter-battery decay only while `!IsDieselBuilt` (preserve `0.09 V/day` decay once built); gate `UPS-001` charging on `Auto / Standby` + closed breaker + energized `ATS-001` AC feed; implement `BES-001` DC bank voltage self-powered breaker check (`SoC > 10%`, healthy); handle `ec-diesel-gen-service` completion identically to battery/lockout recovery.
    - `src/engines/work-fleet-emergency/WorkFleetEmergencyEngine.ConstructionAndLogistics.cs` & `.WorkOrders.cs`: Support concurrent contractor construction orders for `GEN-001`, `ATS-001`, `UPS-001`, and `SUB-001` (all routed through unified `RegisterWorkOrder` `WO-100`), handing over newly installed units OPEN, LOTO ON, and `Idle / Off`.
    - `src/core/Presets/MapPresetLoader.cs`: Initialize greenfield (`FROM_SCRATCH`) maps with `UPS-001`, `ATS-001`, `GEN-001`, and `SUB-001` unbuilt; established maps with all four commissioned, closed, LOTO OFF, `Auto / Standby`, and `ATS-001` in `AUTO` (`GRID`).
  - **UI & Mimic (`BessGridControlWindow` & `PlantGridDiagramRenderer`):**
    - `src/ui/BessGridControlWindow.xaml(.cs)` & `src/ui/ViewModels/BessGridControlViewModel.cs`: Render per-breaker Control Power LED/lamp (Teal `#2DD4BF` lit, Slate `#33465C` off, Amber `#F59E0B` sensor fault + backing sensor tooltip), 3-mode selectors (`Auto / Standby`, `Start / Run`, `Idle / Off`) for built `UPS-001` and `GEN-001`, `ATS-001` transfer mode + breaker/LOTO controls, and 4-tier `Sensors` drill-down.
    - `src/ui/Rendering/PlantGridMimicModel.cs` & `PlantGridDiagramRenderer.cs`: Align `MimicAtsPowerState` with built/unbuilt asset states, `ATS-001` isolation, and live voltage-backed energizing/charging flows.
  - **Synergy & Verification:** Coordinates directly with `BL-120` (`UPS-001` breaker/LOTO) and `BL-127` (zero-crew `AUX-403` dark-blackout recovery). Verify via `uv run tools/schema-validator/validate.py`, deterministic headless integration tests covering Nevada commissioning permutations (UPS-first 42% -> LOTO off -> `Start / Run` -> close `UPS-001` -> close `ATS-001` -> `ATS-001-BUS-V` lights `SUB-001` -> close `SUB-001` -> switch `UPS-001` to `Auto / Standby` to recharge; Diesel-first 0% fuel -> 0-crew fuel tanker -> LOTO off -> `Start / Run` -> 3-tick spool-up -> close `GEN-001` -> close `ATS-001`; sensor `COMMS_LOSS` fail-safe close block; 0-crew `ec-diesel-gen-service` recovery after UPS 0% + battery < 21 V), 4-tier OT/SCADA audit tests, and Switchyard/Mimic UI + 96-DPI visual verification tests.

### ✅ `[BL-120]` Emergency Station UPS (UPS-001) Breaker & 2-Step Electrical LOTO Control for Repairs and Upgrades

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />I want my electricians to overhaul station batteries without getting turned into human toast, <b>BUT</b> right now <code>UPS-001</code> is missing its own circuit breaker and 2-step Electrical LOTO control while <code>SUB-001</code>, <code>BES-001</code>, and <code>GEN-001</code> all have them, <b>THEREFORE</b> add a dedicated <code>UPS-001</code> breaker and 2-step Electrical LOTO workflow with <code>ACTION_BTN</code> confirmation feedback—so I can safely isolate the emergency UPS for repairs and upgrades without OSHA breathing down my neck!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Completed:** 2026-12-24
- **Details:** Add a dedicated **circuit breaker** and **2-step Electrical LOTO** control for the emergency station UPS (`UPS-001`) so operators can safely take the UPS offline and lock it out for repairs, battery bank overhauls, and construction upgrades:
  - **Breaker & 2-Step LOTO Control (`UPS-001`):** Expose `UPS-001` alongside `SUB-001`, `BES-001`, `GEN-001`, and MV feeders (`FDR-*`) with explicit Breaker Open/Close and Electrical LOTO Apply/Release controls, `ACTION_BTN` confirmation feedback, and live status rendering on the Plant & Grid Mimic.
  - **Upgrade & Repair Work-Order Gating (`UPS_LOTO`):** Require `UPS-001` breaker open + Electrical LOTO applied before crews or contractors can execute work on the station UPS, including:
    - Upgrading `INF_STATION_UPS_UPGRADE` (N+1 Dual-Conversion Station UPS & 24h DC Bank) from an un-gated `NONE` prerequisite to enforced `UPS_LOTO`.
    - Supporting LOTO-gated `UPS-001` repair and battery-bank overhaul work orders so operators must isolate and lock out `UPS-001` to restore degraded UPS hardware or battery capacity.
  - **Auxiliary Bus & Safety Interlocks:**
    - Prevent `UPS-001` from supplying (`UPS_BATTERY`) or charging from the station auxiliary bus while its breaker is open or Electrical LOTO is applied — if grid, BESS black-start, and `GEN-001` diesel are lost while `UPS-001` is isolated, the plant drops straight to `DARK_BLACKOUT` with zero UPS ride-through.
    - Block applying Electrical LOTO while `UPS-001` is closed or actively carrying the auxiliary bus load, reject unsafe breaker/LOTO actions with clear SCADA feedback, and preserve `UPS-001` online during Plant Emergency Shutdown Step 6 unless manually isolated by the operator.
- **Technical Notes:** Mirror the `BL-117` (`GEN-001`) implementation pattern across schemas, contracts, engines, persistence, and WPF consoles:
  - **Prerequisite (`BL-135`):** Implement after `BL-135` (especially Phase 1 `SensorDescriptor` and Phase 3 `PlantBessGridState` canonical sub-record cleanup) to avoid merge churn across `PlantBessGridState` and sensor catalogs when adding `UPS-001` breaker/LOTO controls alongside `BL-133`.
  - **Schemas & Catalogs (Contract-First):** Add `UPS_LOTO` to `UpgradeLotoGateKind` in `schemas/presets/upgrade-catalog.schema.json`, `schemas/domains/work-emergency.schema.json`, and `src/contracts/Presets/UpgradeCatalog.cs`, update paired schema skills, and run `uv run tools/schema-validator/validate.py`. Update `INF_STATION_UPS_UPGRADE` in `data/upgrades/upgrade-catalog.json` (`lotoGateKind: UPS_LOTO`) and add `UPS-001` location + LOTO-gated UPS repair/overhaul template(s) in `data/dispatch/dispatch-catalog.json`.
  - **Plant/BESS/Grid Engine & Save Migration:** Add `UPS-001` to default `ElectricalAssets` in `src/engines/plant-bess-grid/PlantBessGridEngine.cs` with legacy save backfill in `PlantBessGridEngine` and `src/persistence/SaveGameMigrator.cs`. Update `AuxiliaryBusSource` fallback logic and `UpsChargePct` charging/discharging to treat open/LOTO'd `UPS-001` as isolated, enforce LOTO interlocks (block LOTO if closed or carrying aux load), and preserve `UPS-001` during Plant Emergency Step 6.
  - **Work/Emergency Engine:** Enforce `UPS_LOTO` gate checks in `src/engines/work-fleet-emergency/WorkFleetEmergencyEngine.ConstructionAndLogistics.cs`, `.EmergencyAndGates.cs`, and `.WorkOrders.cs` for both `INF_STATION_UPS_UPGRADE` and `UPS-001` repair/overhaul work orders.
  - **UI & Mimic:** Add `UPS-001` breaker + 2-step LOTO controls in `src/ui/BessGridControlWindow.xaml(.cs)` / `src/ui/ViewModels/BessGridControlViewModel.cs` with `ACTION_BTN` feedback, and render `UPS-001` open/LOTO state in `src/ui/Rendering/PlantGridDiagramRenderer.cs` / `PlantGridMimicModel.cs`.
  - **Verification:** `uv run tools/schema-validator/validate.py`, dedicated integration tests under `tests/Integration/` (mirroring `DieselGenBreakerAndLotoTests.cs` for UPS breaker/LOTO interlocks, blackout behavior while isolated, `INF_STATION_UPS_UPGRADE` gating, and legacy save backfill), plus Switchyard and Mimic UI tests in `tests/WindPark.UI.Tests/`.
  - **Alignment (`BL-133` & `BL-127`):** Coordinate `UPS-001` breaker control-power lamp (`UPS-001-OUT-V`), virtual LOTO removal at `0 V`, and symmetric 3-mode controls (`Auto / Standby`, `Start / Run`, `Idle / Off`) directly with `BL-133` (and `BL-127` dark-blackout recovery).

### ✅ `[BL-173]` Canonical OT Identifier Registry, Shared Naming/Metadata Helpers & Automated Enforcement Gates

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />If one more typo in a SCADA sensor string silently breaks half my plant, I am going to lose my mind, <b>BUT</b> right now OT controller and sensor IDs sit scattered as fragile magic strings across engines and catalogs with zero compile-time protection, <b>THEREFORE</b> establish a canonical compile-time <code>OtIdentifiers</code> registry with shared naming helpers, full catalog alignment, and 5 automated CI enforcement gates—so typos get squashed at compile time instead of in my control room!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Shipped a lean, high-ROI canonical OT/SCADA identifier, naming, and metadata architecture in `src/contracts/Domains/`, backed by 5 automated CI enforcement gates and 100% canonical catalog preset alignment.

  ### Shipped Scope

  1. **Compile-Time Identifier Registry (`src/contracts/Domains/OtIdentifiers.cs`):**
     - Static constants: `PlantControllerIds` (12), `WeatherControllerIds` (8), `PlantSensorIds` (57), `WeatherSensorIds` (28), `TurbineSensorSuffix` (64), `BessRackSensorSuffix` (12), and `OtCatalogSentinels` (`NONE`, `ALL_CHILD_SENSORS_COMMS_LOSS`, `ALL_CHILD_SENSORS_DEGRADED`).
     - Cached zero-allocation builders: `PlantControllerIds.FeederIed(...)`, `PlantControllerIds.BessRackCellIo(...)`, `TurbineSensorIds.For(uid)` / `ForSuffix(...)`, and `BessRackSensorIds.For(rackId)` alongside existing `TurbineControllerIds.For(uid)`.
  2. **Pure-Domain Naming & Classification Formatters (`src/contracts/Domains/OtDisplayNaming.cs`):**
     - Consolidated `FormatControllerKind`, `ClassifyControllerDomain` (retiring stale `LIDAR`/`CULVERT` checks in favor of canonical `CLV-`/`MET-`), `FormatSupervisionStatus`, and `IsOfflineOrFaulted`.
     - Removed duplicated `FormatKind` / `ClassifyDomain` helpers from `OtControllersViewModel` and `OtControllerDetailViewModel`.
  3. **Single-Source Alarm Metadata Builders (`src/contracts/Domains/OtMetadata.cs`):**
     - `OtMetadata.ForController(...)` emits `controllerModuleId` + `"{ControllerDisplayName} ({ControllerModuleId})"`.
     - `OtMetadata.ForSensor(...)` emits `sensorId` + `controllerModuleId` + `"{SensorDisplayName} ({SensorId})"` via `TryResolveSensorDisplayName(...)` directly over live descriptor tables (zero duplicated display names).
     - Fixed live bugs surfaced during migration: `CaptureDialogFactory.cs` `"MET-001-WSPD"` -> `WeatherSensorIds.Met1Anem90`, `StressTestScenarioBuilder.cs` bogus turbine sensor IDs, `PlantBessGridEngine.AuxAndControlPower.cs` bogus `"BES-AUX"` parenthetical, 10 `GEN-001-*` diesel sensors wrongly paired with `SUB-001-RTU-AUX` instead of `GEN-001-RTU-AUX`, `OtControllerDetailViewModel.cs` `pacsKey`, `ScadaAlarmPresentation.cs` private field shadowing (`KnownPlantControllerIds` + `FDR-003..008` + `UpsPlc`/`AtsPlc`), and greenfield `AUX-403` citing unbuilt `SUB-001-RTU-AUX`.
  4. **Catalog `tier4Sensors` Alignment (`docs/catalog/{events,wrenches}/**/*.md` -> `data/`):**
     - Aligned 69 catalog Markdown specs (182 previously unresolved `tier4Sensors` / `tier4SensorsAffected` entries) to canonical `SensorDescriptors` IDs or `OtCatalogSentinels`, regenerating all presets via `generate_presets.py`.
     - Remapped the 6 unmodeled slugs to shipped canonical sensors or `nonSensorOperationalSignals` (`site-wave-hs-01`, `osp-marine-radar-01`, `osp-ais-rx-01`, `sub-cable-dts-temp`, `sub-intake-dp`, `{uid}-shaft-gnd-curr`).
  5. **5 Automated CI Enforcement Gates:**
     - Gate 1 (Uniqueness & 1:1 Bijection): `OtControllerAndSensorIdHygieneTests`.
     - Gate 2 (Descriptor Copy-Style): `OtControllerAndSensorIdHygieneTests` + `SingleValueSensorAuditTests`.
     - Gate 3 (Full Catalog Resolution Tier-3 + Tier-4): `OtControllerAndSensorIdHygieneTests`.
     - Gate 4 (Source-Code Literal & Duplicate Formatter Ban): `OtControllerAndSensorIdHygieneTests`.
     - Gate 5 (Live Emission Audit across onshore, offshore, and greenfield maps): `tests/Integration/OtLiveEmissionAuditTests.cs`.

  ### Deliberately Omitted (Low ROI / Speculative)

  - `ShortLabel` (`<= 22` chars) on all ~140+ descriptors (no active mimic/UI consumer today).
  - Checked-in `schemas/common/ot-id-registry.json` mirror (redundant with direct C# catalog validation in Gate 3).
  - Empty `LegacyIdAliases` dictionary in `SaveGameMigrator.cs` (no active renames; vestigial `MET-001-ANEM-90` no-op branch removed from `NormalizeSensorId`).
- **Technical Notes:** - **Contracts:** `src/contracts/Domains/OtIdentifiers.cs`, `OtDisplayNaming.cs`, `OtMetadata.cs`, `SensorHealthContracts.cs`, `SensorDescriptors.{Turbine,PlantAndBess,WeatherAndSecurity}.cs`, `OtControllerStateContracts.cs`, `SensorOemAlertCatalog.cs`.
  - **Tests:** `tests/OtControllerAndSensorIdHygieneTests.cs`, `tests/SingleValueSensorAuditTests.cs`, `tests/Integration/OtLiveEmissionAuditTests.cs`.
  - **Docs:** Updated `docs/dev/CODEBASE_MAP.md` and `docs/dev/ARCHITECTURE.md`.

### ✅ `[BL-127]` Total Dark-Blackout Recovery (AUX-403) When GEN-001 Is in LOTO & UPS Exhausted (Zero-Crew Path)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Okay, hypothetically—and I'm NOT admitting <i>I</i> did this—even if somebody locks out every breaker including <code>GEN-001</code>, drains the UPS to 0%, and has zero crews on payroll, the save shouldn't brick forever, <b>BUT</b> right now that <code>AUX-403</code> total dark blackout causes an unrecoverable soft-lock with no way to restore power, <b>THEREFORE</b> implement a zero-crew dark-blackout recovery path so even a totally dead switchyard can claw its way back online—not that <i>I</i> would ever need it, obviously!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Medium
- **Completed:** 2026-12-24
- **Details:** Eliminate the permanent unrecoverable soft-lock during total dark blackout (`AUX-403`) when all switchyard breakers—including the backup diesel generator (`GEN-001`)—are open and in Electrical LOTO, the station UPS drains to 0%, and no field crews or external services are available:
  - **Reproduced Deadlock (General / Not Just Nevada):** Once a substation is built, opening all breakers and applying LOTO to every asset (including `GEN-001`) causes the station UPS to drain when backup diesel auto-start is blocked by `GEN-001` LOTO (`AUX-204`). When the UPS shuts off, `AUX-403` fires (`AuxBusSource.DE_ENERGIZED`) and disables remote SCADA switching—permanently locking the player out of releasing LOTO on `GEN-001` or closing any breaker, especially on maps like Nevada with zero plant crews and no services available to assist.
  - **Zero-Crew Total Blackout Recovery Path:** Design and implement a complete, realistic dark-blackout recovery workflow that works even with 0% UPS, `AUX-403` active, all breakers in LOTO, and zero plant crews. For example, allow a direct local/manual diesel generator recovery path (local manual LOTO clearance + local manual start of `GEN-001`, allowing the running generator to directly power its own tie breaker and LOTO/ATS controls to re-energize the station auxiliary bus and restore SCADA switching).
  - **Clear Operator Guidance & Regression Tests:** Surface clear dark-blackout recovery cues in the Switchyard/Aux UI and add deterministic integration tests verifying full recovery from total blackout with all assets LOTO'd, UPS at 0%, and zero crews.
- **Technical Notes:** - **Prerequisite (`BL-135`):** Implement after `BL-135` Phase 3 (`PlantBessGridState` duplicate `Diesel*`/aux field consolidation) so `BL-127` and `BL-133` build dark-blackout recovery on the canonical single-owner state structure without merge churn.
  - **Engine Lockout Path (`src/engines/plant-bess-grid/PlantBessGridEngine.cs`, `PlantBessGridEngine.Diesel.cs`):** `TriggerStationBlackoutLockout` sets `AuxBusSource.DE_ENERGIZED` and fires `AUX-403`, blocking remote SCADA breaker/LOTO commands; `TryStartDieselGeneratorCore` blocks diesel start with `AUX-204` while `GEN-001` is open or `LotoLocked`.
  - **Recovery Architecture & Synergy (`BL-117`, `BL-109`, `BL-120`):** Keep aligned with `BL-117` (`GEN-001` breaker/LOTO), `BL-109` (black-start sequential ramp-in), and `BL-120` (`UPS-001` breaker/LOTO). Design local-panel / manual-override semantics (contract-first in `schemas/common/command-envelope.schema.json` and `schemas/domains/plant-bess-grid.schema.json` if new local commands or command metadata are needed, keeping `ACTION_BTN` parity and safety interlocks intact—e.g. requiring local manual LOTO release before closing `GEN-001` breaker, and still respecting active mechanical/fuel/fire lockouts with clear guidance).
  - **UI & Verification (`src/ui/BessGridControlWindow.xaml(.cs)`, `BessGridControlViewModel.cs`, `tests/Integration/`):** Ensure `BessGridControlViewModel` exposes the dark-blackout local recovery controls cleanly when `AuxBusSource == DE_ENERGIZED` (not greyed out permanently). Add deterministic integration tests covering Nevada (0 crews) and standard maps recovering from 0% UPS + `AUX-403` + all breakers open & LOTO'd.
  - **Alignment With `BL-133`:** `BL-133`'s agreed architecture (virtual SCADA LOTO removal at `0 V`, manual open-breaker `Start / Run` on healthy `GEN-001`/`UPS-001`, self-powered breaker control-power lamps backed by `GEN-001-OUT-V`/`UPS-001-OUT-V`/`BES-001` DC voltage, and zero-crew External Contractor OEM diesel service `ec-diesel-gen-service`) directly supplies the core dark-blackout recovery mechanism; execute `BL-127` in lockstep with `BL-133` to verify end-to-end total blackout recovery and eliminate any remaining lockout edge cases.
  - **Implemented & Verified:**
    - `src/engines/plant-bess-grid/PlantBessGridEngine.cs`: Permitted virtual SCADA Electrical LOTO commands (`REMOVE_ELECTRICAL_LOTO` / `ENGAGE_ELECTRICAL_LOTO`) at `0 V` (`AuxBusSource.DE_ENERGIZED`) while preserving closed-breaker, running-diesel, fault/fire, and non-blackstart `AUX-403` switching interlocks; excluded `ec-diesel-gen-service` from `substationCoolingServiced`.
    - `src/engines/plant-bess-grid/PlantBessGridEngine.Diesel.cs`: Handled `ec-diesel-gen-service` completion alongside `pw-diesel-gen-service` (restores battery to `26.4 V`, clears start lockout, resets service hours/health, auto-re-energizes aux bus when `DE_ENERGIZED` with fuel and `GEN-001` breaker closed).
    - `data/dispatch/dispatch-catalog.json`: Added zero-crew `EXTERNAL_CONTRACTOR` template `ec-diesel-gen-service` (`$4,200`, 0 plant crews) and added `"diesel-gen"` to `ec-diesel-fuel-delivery` `allowedControllerKeys`.
    - `src/ui/ViewModels/BessGridControlViewModel.cs`, `src/ui/BessGridControlWindow.xaml`, `src/ui/ViewModels/ScadaMainViewModel.SnapshotAndFleet.cs`: Added contextual `WP_BESS_BLACKOUT_RECOVERY_BANNER` guidance during `AUX-403` (zero em-dashes) and aligned pending LOTO / local black-start breaker reconciliation to permit `0 V` virtual LOTO removal and `GEN-001` / live-grid `SUB-001` close.
    - Tests: Added `TotalDarkBlackout_AllAssetsLoto_ZeroUps_ZeroCrews_RecoversViaLocalGen001AndOemContractorService` (`tests/Integration/DieselGenBreakerAndLotoTests.cs`) and `DarkBlackoutAux403_AllAssetsLoto_ShowsRecoveryGuidance_AndKeepsGen001LotoAndBreakerControlsActionable` (`tests/WindPark.UI.Tests/BessGridControlViewModelTests.cs`). Verified via schema validator, backlog validator, Python unit tests, Release build, and full `dotnet test WindPark.sln -c Release`.

### ✅ `[BL-139]` Fix Plant Emergency Shutdown Steps 1-5 Premature Power Loss & UPS/ATS Handover Sequencing

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />When I smash the Plant Emergency Shutdown button, my switchyard buses and backup power should transfer cleanly instead of faking a total blackout while breakers are still shut, <b>BUT</b> right now Steps 1–5 de-energize the plant prematurely and scramble the UPS-to-ATS-to-diesel handover order, <b>THEREFORE</b> fix the emergency isolation and aux-bus handover sequencing across the engine and mimic so buses stay truthfully energized and transfer in order—because an emergency shutdown should look controlled, not glitched!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Medium
- **Completed:** 2026-12-24
- **Details:** Playtesting revealed that initiating a Plant Emergency Shutdown causes the entire plant to appear de-energized immediately during Steps 1-5 (Evacuation & Sequential Isolation) while switchyard breakers are still closed, with the UPS not feeding the ATS until after that stage completes, followed by delayed breaker isolations and diesel handover. Audit and tune PlantBessGridEngine.Emergency.cs, PlantBessGridEngine.cs (aux bus / UPS / ATS / diesel transfer), and PlantGridMimicModel.cs so plant buses, UPS-to-ATS seamless ride-through, breaker openings, and backup diesel pickup stay physically accurate and visually synchronized from Step 1 through Step 8.
- **Technical Notes:** - **Root Causes:**
    1. `PlantGridMimicModelBuilder` applied a blanket `!plantEmergency` override starting on Step 1, forcing `SUB-001` / `FDR-*` open, `BESS` into `BLACKOUT_FAULT`, and `AuxBus` into `[DEAD BUS]` / `UPS: NO FEED` during Steps 1-5 while breakers were still closed and `AuxBusSource` remained `GRID_STATION_SERVICE`. The same blanket `|| plantEmergency` flag also hid Step 8 BESS black-start / diesel-charging reconnect flows.
    2. Supporting premature-trip overrides existed in `PlantGridDiagramRenderer.cs` (`windToSubActive`), `ConsumerGridPowerEvaluator.cs`, `SensorDescriptors.PlantAndBess.cs` (`SUB-001-POI-MW`), and `PlantBessGridEngine.TelemetryAndMarket.cs` (`poiSyncDeltaHz`).
    3. In `PlantBessGridEngine.cs`, ATS waited until `UpsChargePct <= 96.5%` (~12 min standard / ~51 min with `INF_STATION_UPS_UPGRADE`, or 0 ticks if pre-discharged) and jumped straight to `BACKUP_DIESEL_GENERATOR` without crank/sync spool-up; `FORCE_GRID_BLACKOUT` and `RESTORE_GRID` also needed timer/spool-up synchronization.
  - **Fix Applied (Option A — Instant 0-Tick UPS + 1-Min ATS Confirm + 3-Min Diesel Spool-Up):**
    - Contract-first: added `dieselAtsStartDelayTicksRemaining` to `schemas/domains/plant-bess-grid.schema.json`, `PlantBessGridState.DieselAtsStartDelayTicksRemaining` (`src/contracts/Domains/DomainStates.cs`), and `DispatchPricingPolicy.DieselAtsStartDelayMinutes = 1` (`src/contracts/Domains/DispatchContracts.cs`).
    - Engine (`src/engines/plant-bess-grid/PlantBessGridEngine.cs`, `.TelemetryAndMarket.cs`, `src/contracts/Domains/SensorDescriptors.PlantAndBess.cs`): instant `UPS_BATTERY` pickup on switchyard isolation / utility blackout (including `FORCE_GRID_BLACKOUT` and `GEN-001` open), 1-min ATS confirmation window (`justEnteredUpsThisTick` guard), 3-min `DieselSpoolUpTicksRemaining` crank/sync while UPS bridges the ATS, ATS-only spool-up cancellation on grid restore (`RESTORE_GRID` also resets spool-up), and pre-isolation `poiSyncDeltaHz` / `SUB-001-POI-MW` staying `0.01 Hz` / `ONLINE` during Steps 1-5.
    - UI & Snapshot Evaluators (`src/ui/Rendering/PlantGridMimicModel.cs`, `PlantGridDiagramRenderer.cs`, `src/adapters/SnapshotProjector/ConsumerGridPowerEvaluator.cs`): phase-aware `plantEmergencyPreIsolation` + `legacyEmergencyTrip` flags so Steps 1-5 remain energized (`EMERGENCY SHUTDOWN (ISOLATING)`, `GRID / NORMAL`, `UPS: FLOAT`), Step 6 opens breakers with instant `UPS: BRIDGING` -> `DIESEL: SPOOLING` -> `DIESEL`, Step 8 BESS reconnect renders `ISLANDED` / `CHARGING` cleanly, and `HasStructuralOrStateChange` tracks banner/footer/spool-up transitions.
  - **Verification:** Added deterministic tests in `tests/PlantEmergencyShutdownTests.cs` (Steps 1-5 energized, Step 6 instant UPS + Option A timing, upgraded/pre-discharged UPS consistency, manual start non-duplication, grid-restore spool-up cancel) and `tests/WindPark.UI.Tests/PlantGridMimicTests.cs` (Steps 1-5, Step 6, spool-up, Step 8 BESS reconnect). Verified via schema validator, backlog validator, Python unit tests, Release build, and full `dotnet test WindPark.sln -c Release`.

### ✅ `[BL-148]` Surgical Simulation & UI Hot-Path Optimizations (Turbine Sync Fast-Path, Mimic Health Map & Wake-Map Frozen Brushes)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />When I scale up to a glorious 916-turbine mega-farm, I expect buttery-smooth ticks without changing a single bit of simulation physics, <b>BUT</b> right now the turbine sync path, mimic health map, and unfrozen wake-map brushes burn needless CPU under heavy load, <b>THEREFORE</b> apply those three surgical hot-path optimizations validated against a fresh <code>BL-141</code> stress baseline while preserving bit-for-bit RNG determinism—because lag is strictly for amateurs!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Low
- **Completed:** 2026-12-24
- **Details:** Apply three low-risk, surgical hot-path optimizations identified during the mega-scale (916-turbine) architecture audit. **Prior to implementation, switch to a higher reasoning model and re-analyze these hotspots against a fresh `BL-141` ultra-hard stress-test baseline** so actual bottlenecks under saturated load guide the edits. All changes must preserve bit-for-bit simulation physics, RNG determinism, schemas, and gameplay dynamics.

  - **1. `TurbineSubsystemsEngine` Synchronous Fast-Path & Command Pre-Bucketing:** Pre-bucket `engineInput.Commands` by `TargetEntityId` once per tick before looping over turbines, and add a `task.IsCompleted` fast-path inside `RunSubsystemIsolatedAsync` so synchronous in-process modules avoid allocating timer-backed `CancellationTokenSource`s and `Task.WaitAsync` registrations every tick. Preserve identical `try/catch` bulkhead fault isolation, `SubsystemSupervisionRecord` output, and derived RNG substreams.
  - **2. `PlantGridMimicModelBuilder` Single-Pass Faulted-Controller Lookup:** Replace the per-turbine `O(N * C)` linear `StartsWith` scan in `HasTurbineControllerTimeout` with a single upfront pass over `SystemHealth` that collects faulted controller/turbine IDs (zero allocations when the plant is healthy).
  - **3. `DrawSiteWakeMap` Frozen Brushes & High-Speed Redraw Throttling:** Hoist frozen `static readonly` brushes and fonts inside `MainWindow.DrawSiteWakeMap` and apply `minNumericRebuildIntervalMs` throttling at `50x`-`100x` for numeric-only updates (matching `PlantGridDiagramRenderer`), while preserving immediate redraws on selection, zoom/pan, wake-mode toggle, or turbine state transitions.
  - **4. Additional BL-141 Phased Stress Quick Wins:**
    - **`PlantOverviewVisualRenderer.RenderSplitPriceChart` / `DrawPriceSegment` (`8.5 ms/s` UI):** Batch ~238 per-sample `Polygon`/`Line` `UIElement`s on `WP_MARKET_PRICE_CANVAS` down to 2–4 frozen `StreamGeometry`/`Polyline` elements.
    - **`FarmExpansionViewModel.RebuildTurbinesMatrix` & `RebuildBessRackRibbon` (`8.7 ms/s` UI):** Guard rebuilds with a structural dirty fingerprint (turbine count, substation tier, installed retrofits, active construction WO IDs, highlighted turbine) so steady-state ticks skip full row/pin recreation.
    - **`WorkFleetEmergencyEngine.SyncPlantWideMasterWorkOrders` (`1.6 ms/s` BG):** Fast-path skip when no plant-wide master work orders exist.
  - **Explicit Scope Boundary (Deferred / Out of Scope):**
    - Eliminating per-tick `ScadaSensorStatusBuilder.BuildAllSensors()` materialization in `SensorHistoryStore` and `UserSensorAlarmStore` is folded into `BL-094` (where those stores are already being refactored for configurable sampling).
    - UI `SyncCollectionInPlace` / hidden-tab gating and compact streaming `SaveGameSerializer` are tracked separately in `BL-149`.
    - Precomputing upstream wake cones in `WeatherSiteEngine` is deferred as an optional polish during `BL-136`.
    - Mega-scale (>100-turbine) refactors (spatial wake grids, `Parallel.For` turbine batching, `DrawingVisual`/SkiaSharp map rewrites, compressed binary saves) remain out of scope unless plant caps expand beyond 64 turbines.
- **Technical Notes:** - **Target Files:**
    - `src/engines/turbine-subsystems/TurbineSubsystemsEngine.cs` (`ExecuteTickAsync`, `RunSubsystemIsolatedAsync`)
    - `src/ui/Rendering/PlantGridMimicModel.cs` (`Build`, `HasTurbineControllerTimeout`)
    - `src/ui/MainWindow.xaml.cs` (`DrawSiteWakeMap`)
    - `src/ui/Rendering/PlantOverviewVisualRenderer.cs` (`RenderSplitPriceChart`, `DrawPriceSegment`)
    - `src/ui/ViewModels/FarmExpansionViewModel.MatrixAndCatalog.cs` (`RebuildTurbinesMatrix`, `RebuildBessRackRibbon`)
    - `src/engines/work-fleet-emergency/WorkFleetEmergencyEngine.WorkOrders.cs` (`SyncPlantWideMasterWorkOrders`)
  - **Prerequisite & Workflow:** Complete `BL-141` first, capture a fresh `tools/Profile-WindPark.ps1 -Mode Stress` baseline (`dist/perf-reports/v2-stresstest-baseline`), re-analyze hotspots with a higher reasoning model, implement these surgical fixes, and verify improvements via `tools/Profile-WindPark.ps1 -Mode Compare -Before dist/perf-reports/v2-stresstest-baseline -After <newDir>`.
  - **`v2-stresstest-baseline` Reference (`9f758025a04f`, 25s @ 100x, 48 turbines / 2,805 sensors / 2,707 watched / 72 `USR-*` rules):** `tick-total-ms` avg `2.288 ms` (`p95 4.465 ms`), `engine-turbine-ms` avg `1.468 ms` (`p95 3.765 ms`), `sensor-builder-ms` avg `2.118 ms`, `ui-refresh-main-ms` avg `12.476 ms`, UI Frame `p50 8.8 / p95 23.3 / max 99.0 ms`, Alloc `125.1 MB/s` avg (`221.7 MB/s` peak), GC pause `59.8 ms/s` avg (`161.4 ms/s` peak), `FarmExpansionViewModel.RebuildTurbinesMatrix` `8.28 ms/s`, `DrawSiteWakeMap` `3.48 ms/s`, Child Window Leak Check `PASS`.
  - **Backlog Impact:** Zero conflict with `BL-134`, `BL-137`, and `BL-114` (which modify `.Operations.cs`, `.ThermalAndDiagnostics.cs`, and `.Commands.cs`, not `RunSubsystemIsolatedAsync`) or `BL-121`.
  - **Verification:** `dotnet build WindPark.sln -c Release` (`0 warnings, 0 errors`), `dotnet test WindPark.sln --no-build -c Release` (`WindPark.Tests` `461/461`, `WindPark.UI.Tests` `268/268`, including new `Bl148HotPathDeterminismAndIsolationTests` and `Bl148UiHotPathTests`), schema/backlog validators, and live phased stress profiling (`dist/perf-reports/bl148-after`, 25s @ 100x, Child Window Leak Check `PASS`).

### ✅ `[BL-149]` UI Collection Sync, Hidden-Tab Gating & Streaming Compact Save Serialization Optimization

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />I want to crank simulation speed up to <code>100x</code> with 2,707 watched sensors without my SCADA UI panting like it just ran a marathon, <b>BUT</b> right now hidden tabs keep churning, <code>RefreshWatchlist</code> grabs locks 2,707 times per snapshot, newest-first lists thrash, and save serialization spikes the LOH, <b>THEREFORE</b> gate hidden-tab refreshes, batch alert-count lookups, make <code>SyncCollectionInPlace</code> prepend-aware, and stream compact saves—so I can fast-forward my empire without freezing the screen!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Medium
- **Completed:** 2026-12-24
- **Details:** Address the #1 UI CPU and GC/LOH bottlenecks surfaced exclusively by the BL-141 ultra-hard 6-phase stress baseline (48 turbines, 2,707 watched sensors, 100x): (1) Gate Watchlist, Inspections, OperationalLog, WorkOrders, and Alarms History refreshes on tab visibility (matching _isSensorsTabVisible) and batch alert-count lookups in RefreshWatchlist instead of acquiring SensorAlertHistoryStore locks 2,707 times per snapshot; (2) Make SyncCollectionInPlace prepend-aware for newest-first collections (OperationalLog, AcknowledgedAlarms) so 1 new entry performs 1 Insert(0) + RemoveAt(last) instead of 200-300 Replace events; (3) Eliminate per-item ObservableCollection.Replace floods on 2,700+ row ScadaSensors and Watchlist grids via mutable INotifyPropertyChanged row ViewModels or high-speed numeric refresh throttling; (4) Switch SaveGameSerializer to compact JSON (WriteIndented = false) and stream directly to FileStream (Utf8JsonWriter / JsonSerializer.Serialize(stream, ...)) to eliminate the ~16.8 MB LOH byte[] spike and 171-208 ms autosave hitch.
- **Technical Notes:** - **Files:** `src/ui/ViewModels/ScadaMainViewModel.FiltersAndViews.cs`, `src/ui/ViewModels/ScadaMainViewModel.SnapshotAndFleet.cs`, `src/ui/MainWindow.xaml.cs`, `src/adapters/Session/SensorAlertHistoryStore.cs`, `src/persistence/SaveGameSerializer.cs`, `src/persistence/SaveSlotRepository.cs`.
  - **Baseline Target:** `dist/perf-reports/v2-stresstest-baseline` via `tools/Profile-WindPark.ps1 -Mode Compare -Before dist/perf-reports/v2-stresstest-baseline -After <newDir>`. Coordinate compact `SensorHistory` JSON shape with `BL-094`.
  - **`v2-stresstest-baseline` Reference (`9f758025a04f`, 25s @ 100x, 48 turbines / 2,707 watched / 72 `USR-*` rules):** UI Managed CPU `306.9 ms/s` (`SyncCollectionInPlace` `75.94 ms/s`, `RefreshScadaSensors` `43.68 ms/s`, `RefreshWatchlist` `20.14 ms/s`, `RefreshInspections` `9.11 ms/s`), `ui-refresh-main-ms` avg `12.476 ms` (`p95 18.168 ms`, `max 26.375 ms`), `Monitor.Enter_Slowpath` `94.27 ms/s`, Alloc `125.1 MB/s` avg (`221.7 MB/s` peak), GC pause `59.8 ms/s` avg (`161.4 ms/s` peak), Heap delta `+54.18 MB` (`+16.78 MB` LOH `byte[]`), Save Serialization max `236.2 ms`, Child Window Leak Check `PASS`.
  - **Shipped & Verified (`perf/bl-149-ui-sync-gating-streaming-saves`, `bl149-after` vs. `v2-stresstest-baseline`):**
    - **Batched Alert-Count Lookup:** Added single-lock `SensorAlertHistoryStore.GetTotalAlertCounts()` and default-implemented `ISimulationSessionHost.GetSensorAlertCounts()` (zero-alloc empty dictionary when healthy, counts-only copy otherwise).
    - **6-Tab Visibility Gating:** Extended tab gating to `Sensors`, `Watchlist` (decoupled from `Sensors`), `OperationalLog`, `WorkOrders`, `Inspections`, and `AlarmsHistory` via `SetOperationalTabsVisibility(...)` with synchronous catch-up on selection, default-true for headless ViewModel tests, and `MainWindow.AttachSession` / constructor / tab-switch sync.
    - **Mutable Row VMs & Prepend-Aware Sync:** Converted `ScadaSensorRowItem` and `WatchlistRowItem` to mutable `ObservableBase` classes updated in place via `UpdateLiveState(...)` with reusable lookup caches, reactive filter-aware view refreshes, and `EnableRowVirtualization="True"` on `WP_WATCHLIST_GRID`; added `SyncNewestFirstInPlace` for `OperationalLog`, `AcknowledgedAlarms` (keyed by `EventId@AcknowledgedAtTick`), and `ActiveAlarms` (`1 RemoveAt(last) + 1 Insert(0)` at capacity, preserving object identity and `SelectedAlarm`).
    - **Compact Streaming Saves (`BL-094` Coordinated):** Set `SaveGameSerializer.JsonOptions.WriteIndented = false`, added `SerializeToStream` / `Deserialize(Stream)` / `MeasureSerializedUtf8Bytes`, registered dual-format `SensorHistoryDictionaryJsonConverter` (writes compact parallel arrays `{"t","d","m","v"}`, reads legacy object arrays and ignores unknown future keys like `BL-094`'s `"i"`), and updated `SaveSlotRepository` (atomic temp-file `FileStream` with cleanup), `SimulationSessionHost`, `DemoSaveGenerator`, and `WindPark.Headless`.
    - **Tests:** Added `tests/WindPark.UI.Tests/Bl149UiSyncAndGatingTests.cs` (4 tests), compact/legacy/streaming persistence round-trip test in `SaveLoadResumeParityAndFirewallTests.cs`, and `FsCheck` UTF-8 stream fuzz test in `PropertyBasedFuzzTests.cs`. Full gate PASSED: `WindPark.Tests` 458/458, `WindPark.UI.Tests` 265/265, `validate.py`, `backlog.py validate`, `tests/backlog` 7/7, `tests/perf` 5/5, Release build `0 warnings, 0 errors`.
    - **Profiler Delta (`v2-stresstest-baseline` -> `bl149-after`, 25s @ 100x):** `ui-refresh-main-ms` avg `12.48 -> 5.19 ms` (`-58.4%`), `ApplySnapshot` `96.22 -> 29.89 ms/s` (`-68.9%`), `SyncCollectionInPlace` `75.94 -> 18.56 ms/s` (`-75.6%`), `RefreshScadaSensors` `43.68 -> 0.00 ms/s`, `RefreshWatchlist` `20.14 -> 0.00 ms/s`, `RefreshInspections` `9.11 -> 0.00 ms/s`, UI Managed CPU `306.85 -> 224.89 ms/s` (`-26.7%`), `Monitor.Enter_Slowpath` `94.27 -> 72.25 ms/s` (`-23.4%`), Alloc Rate avg `125.14 -> 95.40 MB/s` (`-23.8%`), GC Pause avg `59.75 -> 46.86 ms/s` (`-21.6%`), `gcdump` heap delta `+54.18 -> +13.39 MB` (`+16.78 MB` LOH `System.Byte[] > 10M` eliminated), app-reported heap delta `+67.99 -> +1.37 MB`, Peak Working Set `466.05 -> 373.06 MB`, `ui-render-frame-ms` avg `14.78 -> 13.48 ms` (`-8.7%`), Save Serialization max `236.2 -> 182.3 ms` (`-22.8%`; CPU time `4.31 ms/s`, peak reflects first-call `System.Text.Json` reflection metadata emit), `uiFrameLatencyMs` `p50 8.79 -> 8.84 ms` / `p95 23.31 -> 28.10 ms` / single max spike `99.0 -> 238.2 ms`, Child Window Leak Check `PASS`.

### ✅ `[BL-141]` Ultra-Hard Phased Stress-Test Mode (Fleet Feathering, All-Sensor Watchlist, UI Churn & Plant Emergency) & Performance Profiler Integration

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Gentle little smoke tests don't prove anything when an actual operator decides to torture-test 48 turbines at once, <b>BUT</b> right now <code>--stress-test</code> doesn't slam simultaneous fleet feathering, massive custom <code>USR-*</code> alert rules, all-sensor watchlist churn, and a full Plant Emergency together under the profiler, <b>THEREFORE</b> upgrade it into an ultra-hard phased stress harness driven automatically in Stress profiler mode—because if my plant survives <i>that</i>, it can survive anything!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Completed:** 2026-12-24
- **Details:** Upgrade WindPark's `--stress-test` mode (`BL-057` / `BL-123`) into a multi-phase **ultra-hard stress harness** and make `tools/Profile-WindPark.ps1 -Mode Stress` (`BL-118`) drive it automatically:
  - **Fleet-Wide Simultaneous Actions:** Change blade feathering profile and fleet policies across all 48 turbines at once (plus coordinated derate / policy waves).
  - **Heavy User Alert Monitoring:** Seed many active custom `USR-*` alert rules (including thresholds calibrated near live telemetry so alerts actively trigger, escalate, and clear under load).
  - **Full-Plant Watchlist Pressure:** Add **all** ~2,600+ active sensors to the Watchlist simultaneously so watchlist filtering, sorting, and live value refreshes run at maximum cardinality.
  - **Continuous UI Display & Console Churn:** While the simulation runs at speed, programmatically open, switch tabs in, and close displays continuously — switching Main Console tabs (Site Overview, Plant & Grid Mimic, Market Forecast, Fleet Matrix, Sensors, Watchlist, Work Orders, Alarms History) and cycling child consoles (`PlantMimicWindow`, `TurbineDetailWindow` stepping across units, `SensorDetailWindow`, `BessGridControlWindow`, `DispatchOrderWindow`, `AlertsManagementWindow`, `CrewResourceStatusWindow`, `FarmExpansionWindow`, `FinancialReportWindow`, `PlantDashboardsWindow`).
  - **End-of-Run Plant-Wide Emergency Finale:** Initiate a full `PLANT_EMERGENCY_SHUTDOWN` near the end of the run to exercise simultaneous fleet-wide park, switchyard breaker cascades, UPS/diesel auxiliary handover, klaxon/alarm bursts, and post-emergency safety workflows.
  - **Additional High-Value Stressors (Suggested Enhancements):**
    - Live cascading filter & search-box churn on the 2,600+ row `Sensors` and `Watchlist` grids while ticking at 100X.
    - Tier-3 OT controller `COMMS_LOSS` burst + remote PLC reboot recovery cascade to stress `ScadaSensorStatusBuilder` and OEM alarm churn.
    - Multi-system saturation wave: 16 plant crews saturated with concurrent corrective/preventive/construction/LOTO work orders, BESS PCS mode switching (`AUTO_PLANT_BALANCE` / charge / discharge), and severe weather transitions (ice storm -> high-wind cut-out).
    - Mid-storm `SaveNow()` snapshot serialization & full-plant `SensorHistoryStore` ring-buffer sampling to expose JSON serialization or Gen2 GC pauses.
    - Automatic before/after `dotnet-gcdump` window-leak check and phase markers in `tools/Profile-WindPark.ps1 -Mode Stress` + `tools/perf/analyze_perf.py`.
- **Technical Notes:** - **Files:** `src/adapters/Demo/StressTestScenarioBuilder.cs`, `src/app/App.xaml.cs` (`StartInteractiveStressTest`), `src/adapters/Session/LaunchOptions.cs`, `src/ui/MainWindow.xaml.cs` (tab/window cycling hooks), `src/core/Diagnostics/StressTestProfiler.cs`, `tools/Profile-WindPark.ps1`, `tools/perf/analyze_perf.py`, `docs/dev/performance-profiling.md`.
  - **Invariants:** Keep `--stress-test` strictly deterministic (seeded PRNG), read-only (never touch player save slots; use temp/in-memory buffer for serialization stress), speed-locked (`disableAutoSlowdownOnAlert: true`), and muted when `--start-muted` is passed.
  - **Verification:** C# tests for scenario builder + phase scheduling, Python analyzer tests under `tests/perf/`, and a live `tools/Profile-WindPark.ps1 -Mode Stress` baseline verifying all phases execute cleanly with zero leaked child windows.
  - **Shipped & Verified:**
    - **Engine & Session Hooks:** Added `PLC_COMMS_LOSS` debug fault injection (`ConverterElectricalSubsystemModule` in `src/engines/turbine-subsystems/TurbineSubsystemsEngine.cs`) plus `SetSensorsWatchedBatch`, `SampleAllSensorHistoryNow`, and in-memory `RunInMemorySerializationStressPass` (`src/adapters/Session/ISimulationSessionHost.cs`, `SimulationSessionHost.cs`).
    - **CLI & Profiler Markers:** Added `--stress-profile`, `--stress-duration`, `--stress-warmup` (`LaunchOptions.cs`), `StressPhaseMarker` + metadata fields (`StressTestProfiler.cs`), and 6-phase execution in `WindPark.Headless` (`src/headless/Program.cs`).
    - **Scenario & UI Churn Harness:** Added `SeedUltraHardAlertsAndWatchlist` (all active sensors watched + 72 calibrated `USR-*` rules in `StressTestScenarioBuilder.cs`), shared 6-phase deterministic plan (`StressTestPhasePlan.cs`), `MainWindow` `SuppressModalDialogs` + non-modal stress tab/filter/11-console churn helpers (`MainWindow.xaml.cs`), `StressTestUiChurnDriver.cs`, and `App.xaml.cs` wiring.
    - **Profiler & Analyzer Integration:** Added `-StressProfile` and `-NoMemoryDiff` (auto before/after `dotnet-gcdump` in `-Mode Stress`) in `tools/Profile-WindPark.ps1`; added `phaseMarkers` timeline, `retainedChildWindows` GC heap leak check, and `CHILD_WINDOW_LEAK` / `OPEN_CHILD_WINDOW_LEAK` / `SLOW_SAVE_SERIALIZATION` triage signals in `tools/perf/analyze_perf.py`.
    - **Docs & Tests:** Updated `docs/dev/CODEBASE_MAP.md`, `docs/dev/performance-profiling.md`, and `docs/dev/DEVELOPER_TOOLS_AND_FLAGS.md`; added tests in `tests/LaunchOptionsTests.cs`, `tests/Integration/StressTestScaleAndBoundsTests.cs`, `tests/WindPark.UI.Tests/StressTestUiChurnTests.cs`, and `tests/perf/test_analyze_perf.py`.
    - **Results:** `WindPark.Tests` 456/456, `WindPark.UI.Tests` 261/261, `validate.py`, `backlog.py validate`, `tests/backlog` 7/7, `tests/perf` 4/4 all PASSED. Headless phased run: 120 ticks in 0.62s (193.9 ticks/s, 2,805 sensors, 6 phases, max save ser 170.9 ms, bounded buffers). Live `Profile-WindPark.ps1 -Mode Stress -Speed 100 -DurationSeconds 25`: all 6 phases + `P7_CLEANUP_VERIFY` (`openConsoleWindows=0`), 2,707 watched sensors, 72 `USR-*` rules, 135 UI churn actions, max save ser 208.2 ms, `mem-after.gcdump` Child Window Leak Check **PASS** (0 retained child windows). Notable profiling findings surfaced for follow-up (`BL-148`): `SyncCollectionInPlace` (66 ms/s UI), `Monitor.Enter_Slowpath` (95 ms/s), `ScadaSensorStatusBuilder` allocations (126 MB/s avg alloc rate), and ~171–208 ms save serialization peak.

### ✅ `[BL-145]` Enforce Unified Turbine Control Lockouts During Spin-Down, Incomplete Spin-Up & LOTO (Keep Parked Derate Settable)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />I need strict guardrails stopping fat-fingered operators from firing conflicting commands at turbines during Spin-Down, incomplete Spin-Up, or LOTO, <b>BUT</b> right now UI and engine validation still let invalid controls slip through—and blindly locking <i>everything</i> while Parked would break pre-staging output limits, <b>THEREFORE</b> enforce unified UI and engine lockouts across Spin-Down, incomplete Spin-Up, and LOTO while keeping Parked derate caps (<code>70%</code> / <code>100%</code>) settable—so nobody wrecks a turbine mid-transition!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Completed:** 2026-12-24
- **Details:** - Audit and lock out all relevant turbine supervisory and subsystem controls whenever a turbine is in **Spin-Down**, **Spin-Up (not yet complete / synced)**, or **LOTO**, enforced consistently in both the WPF UI and engine command validation so no conflicting or physically invalid commands can slip through.
  - **Explicit Invariant:** **Derate** (`70%` / `100%` / derate cap) MUST remain **settable while the turbine is Parked** so operators can pre-stage output limits before commanding Spin-Up.
  - Detailed per-control lockout truth table across all supervisory and subsystem controls will be finalized during `/plan`.
- **Technical Notes:** - **Implemented & Verified:**
    - Added canonical transition and control-lockout helpers in `src/contracts/Domains/TurbineLockoutContracts.cs` (`TurbineLockoutPolicy`: `IsSpinningDown`, `IsStarting`, `IsInActiveTransition`, `TryGetTransitionBlocker`, `TryGetStandardSubsystemControlBlocker`, `TryGetPolicyOverrideBlocker`, `TryGetPlcRebootBlocker`).
    - Enforced unified lockouts across `src/engines/turbine-subsystems/TurbineSubsystemsEngine.Commands.cs`, `src/ui/Helpers/TurbineSupervisoryEligibility.cs`, `src/ui/ViewModels/TurbineDetailViewModel(.cs/.SnapshotAndDiagnostics.cs/.Controls.cs)`, `src/ui/TurbineDetailWindow.xaml`, `src/ui/ViewModels/GlobalFeatheringViewModel.cs`, and `src/ui/GlobalFeatheringWindow.xaml`:
      - **Parked:** Derate/Boost, Reactive/STATCOM, Pitch Profile, Yaw Untwist, Blade Heaters, Intake Damper, Active Chiller, High-Wind Mode, Env Overrides, and Reboot PLC remain enabled; Yaw Wake-Steering Offset is locked (yaw brake engaged).
      - **Spin-Down / Incomplete Spin-Up / Yaw Untwist:** All PLC/actuator controls and Reboot PLC are locked; Unit Emergency Stop stays enabled; Environmental Overrides stay editable.
      - **PLC Comms Loss (`!PlcHeartbeatOk`):** Reboot PLC stays enabled for recovery; all other controls are locked.
      - **LOTO / Hard Safety Lockouts:** Hardware/actuator controls locked (LOTO OFF / SYS ARM preserved as required); Environmental Overrides stay editable (locked only on Blackout, Construction, or PLC offline/reboot).
      - **Pending LOTO Transitions (`LOTO ON -> LOTO OFF` / `LOTO OFF -> LOTO ON`):** `TurbineSupervisoryEligibility.Evaluate` locks out Spin-Up/Run and all supervisory/hardware controls (keeping only Env Overrides editable) with `"LOTO transitioning"` skip bucket until the engine snapshot confirms the new LOTO state, propagated across `TurbineDetailViewModel`, `ScadaMainViewModel`, and `GlobalFeatheringViewModel` via the `{TID}:LOTO` `ActionButtons` mutex.
      - **Fleet Policies (`GlobalFeatheringViewModel`):** Evaluates eligibility per unit, skips ineligible units cleanly with skipped-reason summaries, and tracks pending heater/HVAC/chiller targets by eligible unit ID so skipped units never hold `PENDING`.
    - Fixed misplaced `SaveRename` guard in `TurbineDetailViewModel.cs` (guard moved to `SelectedPitchAlgorithmSpec` setter) so Rename remains enabled.
    - Updated `tests/ActionButtonLifecycleAndOfflineTests.cs` (explicitly asserts player-issued PLC reboot is blocked mid-spin-down while `DEBUG_TOOLS` exercises forced abort) and `tests/WindPark.UI.Tests/ConsoleViewModelCommandsAndControlsTests.cs` (verifies LOTO lockout before switching to a Parked `direct-drive-6mw` unit equipped with active chiller/heater/STATCOM).
    - Extended `tests/Integration/TurbineLockoutAndSequenceInterruptionTests.cs` and `tests/WindPark.UI.Tests/TurbineSupervisoryEngineParityTests.cs` with the full state-vs-control truth table and Fleet Policies skip verification.

### ✅ `[BL-143]` Autopause Simulation When Game Menu or Settings Window Is Open & Auto-Resume on Return

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Okay, seriously—I should be able to open the <b>Game Menu</b> or <b>Settings</b> without my wind plant melting down behind my back, <b>BUT</b> right now the simulation keeps chugging along unattended while I tweak options or check saves, <b>THEREFORE</b> auto-pause whenever <code>MENU</code> or Settings opens and auto-resume when I return—only if it was actually running before, because if <i>I</i> paused it on purpose, it stays paused!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Low
- **Completed:** 2026-12-24
- **Details:** - Automatically pause the active simulation whenever the player opens the **Game Menu** (`MENU`) or **Settings** window so the plant never drifts or trips alarms unattended while adjusting settings or managing save slots.
  - Automatically resume the simulation when the player selects **Resume / Return** and closes the menu/settings dialog — **only if the simulation was running before the dialog opened**. If the player had manually paused beforehand, returning from Menu or Settings must keep the simulation paused.
  - Ensure switching save slots, starting a new game, or exiting from the Game Menu still transitions cleanly without resuming the outgoing session.
- **Technical Notes:** - **Implemented & Verified:**
    - Added ref-counted `IsMenuHornSuspended` / `SetMenuHornSuspended` and simulation-pause tracking (`IsSimulationPaused` / `SetSimulationPaused`) to `src/ui/Audio/ScadaAudioService.cs` to suppress Channel A repeating alarm horns while paused (manual pause or modal Game Menu / Settings) without modifying `IsIncidentMuted`, Settings `PREVIEW` audio, or the frame-0 `PLANT EMERGENCY` evacuation klaxon; unsilenced horns resume only when returning to a running session.
    - Added `src/ui/Helpers/MenuAutoPauseCoordinator.cs` encapsulating pause-state preservation (`wasPausedBeforeMenu`), playback UI sync callbacks, horn suspension, and safe resume gating (never resumes on manual pause, slot switch, new game, or app exit).
    - Synced `ScadaMainViewModel` (`SetSpeedCommand`, `SyncPlaybackState`, constructor) with `SetSimulationPaused`.
    - Wired `OpenGameMenuButton_Click` in `src/ui/MainWindow.xaml.cs` through `MenuAutoPauseCoordinator.ExecuteWithAutoPause` (which also covers `SettingsWindow`, whose sole entry point is `GameMenuWindow`).
    - Verified with `tests/WindPark.UI.Tests/MenuAutoPauseTests.cs` (including `EMERG-401` manual-pause stop/resume and already-paused menu-return regressions) and `tests/WindPark.UI.Tests/ScadaAudioTests.cs`.

### ✅ `[BL-142]` Fix Spacebar Pause Shortcut Focus Lockout & Add Automated Keyboard Shortcut Verification Suite

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Hey, pay attention—I expect <code>Spacebar</code> to freeze time on my plant the exact millisecond I smack it, <b>BUT</b> clicking any toolbar button leaves WPF keyboard focus stuck on that control so <code>Spacebar</code> just re-clicks some random button instead, <b>THEREFORE</b> make <code>Spacebar</code> reliably pause and resume from anywhere outside text inputs and lock it down with an automated keyboard shortcut test suite—nobody overrides <i>my</i> pause button!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Low
- **Completed:** 2026-12-24
- **Details:** - **Fix Spacebar Pause Bug:** `Spacebar` frequently fails to pause/resume because clicking any toolbar or console button leaves WPF keyboard focus on that `Button` (or `CheckBox`/`ComboBox`), causing `MainWindow_PreviewKeyDown` to skip `TogglePauseResume()` and instead let WPF re-activate the focused button. Ensure `Spacebar` reliably pauses/resumes the simulation from anywhere in the control room unless the player is actively typing in a text input (`TextBoxBase`, `PasswordBox`, editable `ComboBox`).
  - **Audit & Verify All Control-Room Shortcuts:** Audit every documented shortcut (`Space`, `1`–`4`, `NumPad1`–`NumPad4`, `F1`, `F9`, `Ctrl+D`, `Ctrl+S`, `Ctrl+M`, `Escape`) against `MainWindow_PreviewKeyDown` and `ControlRoomHelpWindow` / `UiWalkthroughCatalog` for 1:1 parity, prevent Spacebar from accidentally re-triggering the last-clicked button (e.g., E-Stop/Dispatch/Speed), and evaluate whether core playback/alarm shortcuts (`Space`, `1`–`4`, `F9`, `F1`) should also work when non-modal child consoles (`TurbineDetailWindow`, `PlantMimicWindow`, `BessGridControlWindow`, etc.) have focus.
  - **Automated Shortcut Verification Suite:** Add deterministic WPF STA tests exercising every shortcut across multiple focused control types (`MainWindow`, `Button`, `CheckBox`, `ComboBox`, `DataGrid`, `TabItem`, `TextBox`) so regressions are caught automatically.
- **Technical Notes:** - **Implemented & Verified:**
    - Added `src/ui/Helpers/ControlRoomKeyboardShortcuts.cs` as the single source of truth for global control-room shortcuts (`Space`, `1`-`4`/`NumPad1`-`4`, `F1`, `F9`, `Ctrl+D`, `Ctrl+S`, `Ctrl+M`, and `MainWindow`-only `Escape` boot-hydration skip).
    - Removed the `Button`/`CheckBox`/`ComboBox` focus exclusion so `Spacebar` always toggles pause/resume and sets `e.Handled = true` (preventing re-activation of focused buttons/checkboxes/dropdowns), while preserving normal typing inside `TextBoxBase`, `PasswordBox`, and editable `ComboBox` controls (including visual/logical child elements).
    - Refactored `MainWindow_PreviewKeyDown` and attached `ControlRoomKeyboardShortcuts.AttachToChildWindow` to all 12 non-modal `.Show()` child consoles in `src/ui/MainWindow.xaml.cs` (auto-unsubscribing on `Closed`, keeping `TrySkipBootHydration = null` so `Escape` closes dialogs).
    - Updated `src/ui/ControlRoomHelpWindow.xaml` Section 1 for 1:1 parity (Instructional voice, zero em-dashes).
    - Verified with new WPF STA suite `tests/WindPark.UI.Tests/MainWindowKeyboardShortcutsTests.cs`.

### ✅ `[BL-140]` Raise Persistent Critical SCADA Alarm Card on Unit Emergency Stop (EMERGENCY_STOP_TURBINE)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Look, guys—when I slam <code>EMERGENCY_STOP_TURBINE</code> on a unit, I want the whole control room to know that turbine is locked down, <b>BUT</b> if it doesn't happen to catch fire with <code>FIRE-902</code>, Active Alarms stays totally silent after the horn stops, <b>THEREFORE</b> raise a persistent <code>CRITICAL</code> SCADA alarm card on the affected turbine until inspection, repair, and <code>SYS ARM</code> clear the lockout—I don't smash big red E-Stop buttons to be ignored!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Low
- **Completed:** 2026-12-24
- **Details:** When an operator triggers Unit Emergency Stop (EMERGENCY_STOP_TURBINE) on a turbine without igniting a FIRE-902 nacelle fire, raise a persistent CRITICAL non-sensor SCADA alarm card on the affected turbine alongside the audible E-Stop alarm so Active Alarms clearly reflects the active E-Stop safety lockout until inspection, repair, and ARM_TURBINE_EMERGENCY (SYS ARM) clear the lockout.
- **Technical Notes:** Root cause found during BL-135 Wave 3B playtesting: in `src/engines/turbine-subsystems/TurbineSubsystemsEngine.Commands.cs` (`case CommandType.EMERGENCY_STOP_TURBINE`), non-fire emergency stops emit `BRAKE-201` (`TURBINE_EMERGENCY_STOP`).

  **Implemented & Verified:**
  - Preserved `BRAKE-201` as-is and emitted a separate persistent non-sensor, non-silenciable `CRITICAL` alarm card (`AlarmCode = "EMERG-401"`, `EventType = "TURBINE_EMERGENCY_STOP_LOCKOUT"`, zero `sensorId`/`controllerModuleId` metadata) in `src/engines/turbine-subsystems/TurbineSubsystemsEngine.Commands.cs`.
  - Never auto-clears on `ARM_TURBINE_EMERGENCY` (`SYS ARM`); always requires explicit operator acknowledgment (`ACK` / `ACK ALARMS`) to move to Alarm History.
  - Classified `EMERG-401` / `TURBINE_EMERGENCY_STOP_LOCKOUT` as P9 `EMS_LIFE_SAFETY` repeating horn in `src/ui/Audio/ScadaAlarmAudioClassifier.cs`.
  - Verified via `tests/PropFeatheringAndEmergencyLockoutTests.cs` (`UnitEmergencyStop_NonFire_EmitsPersistentCriticalEmerg401Alarm_UntilExplicitlyAcknowledged`) and `tests/Integration/GoldenSensorAndCommsLossParityTests.cs` (`EMERG-401` non-silenciable on all sensors).
  - **Immediate Frame-0 Parity:** `SimulationSessionHost.SubmitCommand` raises `EMERG-401` synchronously at `t = 0 ms` on eligible `EMERGENCY_STOP_TURBINE` confirmation (matching `PLANT EMERGENCY` / `EMERG-400`), deduplicates the engine-emitted `EMERG-401` on the next tick (clearing pending state on `FIRE-902` or rejected receipt), and allows a single frame-0 horn cue while paused without repeating cadence while paused.

### ✅ `[BL-119]` Test Coverage Audit & Cross-Component Integration Test Suite Refinement

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Alright, listen close—I want to tear into our huge <code>BL-135</code> architecture refactor without breaking a single sensor or alert, <b>BUT</b> without black-box behavior locks, one sloppy edit could silently wreck Tier-3 <code>COMMS_LOSS</code> cascades or state transitions, <b>THEREFORE</b> audit our automated test coverage and build targeted characterization, soak, and golden sensor-parity integration suites around the refactor—because <i>my</i> simulation does not regress on my watch!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** High
- **Completed:** 2026-12-24
- **Details:** Conduct a structured audit of WindPark's automated test coverage and execute targeted, high-ROI test expansion across two coordinated waves around the `BL-135` foundational architecture refactor:

  ### Wave 1 — Pre-`BL-135` Refactor Safety Net (Complete on Branch)
  Implemented black-box, behavior-locking characterization, sequence, soak, and boundary guardrail tests protecting `BL-135` Phases 1–3 from silent regressions:
  - **Suite 1 — Golden Sensor, OEM Alert & Full Tier-3 `COMMS_LOSS` Parity Harness (`tests/Integration/GoldenSensorAndCommsLossParityTests.cs`):** Deterministic parity checks across 4 representative maps (`nebraska-great-plains`, `virginia-atlantic-offshore`, `nevada-mojave-desert`, `california-coastal-basin`) under nominal, warning/critical, and faulted states, plus an exhaustive Tier-3 controller-down `COMMS_LOSS` / `WATCHDOG_FAULT` cascade matrix across all controller families and non-sensor alarm silencing guardrails.
  - **Suite 2 — Turbine Lockout Truth-Table, Mid-Transition Interruption & Engine-to-UI Supervisory Parity Matrix (`tests/Integration/TurbineLockoutAndSequenceInterruptionTests.cs` + `tests/WindPark.UI.Tests/TurbineSupervisoryEngineParityTests.cs`):** Hard-lockout truth-table matrix, 14 mid-transition sequence interruption collisions, coverage of the 6 live previously-untested `CommandType`s (`SET_TURBINE_HVAC_COOLING_MODE`, `SET_TURBINE_REACTIVE_MODE`, `SET_TURBINE_ENV_OVERRIDES`, `OPEN_ELECTRICAL_BREAKER`, `CLOSE_ELECTRICAL_BREAKER`, `EXPAND_BESS_BLOCK`), and real-session `TurbineSupervisoryEligibility` / `TurbineDetailViewModel` parity tests.
  - **Suite 3 — Frozen `0.4.0` Save Fixtures, Mid-Crisis Save/Load Resume Parity & Sentinel JSON Visibility Firewall (`tests/Persistence/SaveLoadResumeParityAndFirewallTests.cs`):** Active-crisis save/reload into fresh 5-engine orchestrators (5 crisis scenarios), minimal legacy `0.4.0` migration resilience, continuous-vs-reloaded trajectory parity guard, and sentinel-value JSON visibility firewall checks.
  - **Suite 4 — Multi-Map Fast-Forward Soak & Universal Invariant Harness (`tests/Integration/MultiMapSoakInvariantTests.cs`):** Seeded 500-tick runs across all 8 maps (`4,000` soak ticks total) with active Chaos and scripted cross-engine commands asserting finite telemetry, physical/workforce bounds, shadow-field consistency (`PlantBessGridState` vs. `PlantBessSubstationTelemetry`), zero stuck transitions, 4-tier OT parity, and Chaos firewall integrity.
  - **Suite 5 — Automated Architectural Boundary & Command Wiring Guardrails (`tests/Security/ArchitecturalBoundaryGuardrailTests.cs`):** Assembly/reflection tests enforcing zero cross-engine imports (`WindPark.Engines.*` references `WindPark.Contracts` only), zero Engine→UI/Adapters/Persistence leakage, `CommandRouter` validation across all 71 `CommandType`s, and explicit `CommandType` catalog accounting.

  **Immediate Bugs Uncovered & Fixed During Wave 1:**
  1. `CommandRouter.Validate` (`src/adapters/CommandRouter/CommandRouter.cs`) previously accepted negative `IssuedAtTick` values contrary to `command-envelope.schema.json`; added explicit non-negative tick rejection.
  2. `ScadaSensorStatusBuilder.Turbine.cs` leaked `{uid}-PLC-CONV` (`converterCommsLost`) onto `{uid}-NAC-ANEM`, which belongs to `{uid}-PLC-PTCH`, causing false cross-controller `COMMS_LOSS` cascades; fixed so `ApplyLiveControllerMetadata` governs each sensor strictly by its own Tier-3 controller.
  3. Quantified save/reload drift (`~0.10 m/s` over 10 ticks) from `WeatherSiteEngine`'s 10 unpersisted private fields—documented in `SaveLoadResumeParityAndFirewallTests` so `BL-135` Phase 2 / `BL-136` can tighten the guard to exact equality once persisted in `WeatherInternalState`.

  ### Wave 2 — Post-`BL-135` Refinement & Monolithic Test Cleanup (Complete)
  Executed after `BL-135` Phases 1–3 landed:
  - **Clarify & Narrow Monolithic Tests:** Refactored `tests/WindPark.UI.Tests/TurbineDetailTabsTests.cs` (1 monolithic 225-line test → 4 focused, independently filterable tests) and `tests/ActionButtonLifecycleAndOfflineTests.cs` (4 oversized multi-phase tests → 8 surgical unit/integration tests aligned with `BL-135` Phase 3 `TransitionTicksRemaining`).
  - **Targeted Post-Refactor Coverage Expansion:**
    - `tests/Integration/WorkOrderCancelReprioritizeAndLinksTests.cs` — `WorkFleetEmergencyEngine.WorkOrders` priority transitions (`SCHEDULE`/`NORMAL`/`EMERGENCY`, lead-day clamping), cancellation fees/rejections/cascades (master cascade, staging fee, 911 stand-down + false-dispatch tracking, non-recallable security sentry, capital expansion pre-tie-in vs. tie-in lockout), and `WorkOrderLinks` notes clamping + self/missing/terminal/cycle rejections (`WO-204`).
    - `tests/Integration/SiteSecurityEscalationAndOutcomesTests.cs` — `SiteSecurityCoordinator` escalation breach alarms across `FNC-001/002` PIDS & radar fallback, `GAT-001/002`, `ADM-001`, seismic tunneling (`SEC-415`/`SEC-416`), offshore gating, cyber lateral attempt (`CYB-401`), and all 9 unaddressed intrusion outcome paths.
    - `tests/Integration/ScenarioActionExecutorTests.cs` — Full scripted action matrix, weather preset inference thresholds, sensor state mappings, user alerts, watchlist pins, and cancellation token handling.
    - `tests/WindPark.UI.Tests/ConsoleViewModelCommandsAndControlsTests.cs` — Real-session command/control tests for `WorkOrderDetailViewModel` (multi-page master/child navigation, priority/lead-day/notes edits, expedite shipment, ticket linking), `TurbineDetailViewModel.Controls` (LOTO cancel/confirm guards, heater/HVAC/cooling/reactive/env-override/compliance dispatches), and `ScadaMainViewModel.Commands` (Plant Emergency confirm/cancel & `SYS ARM` readiness gate).

  *(Note: Full runtime parity for the remaining Chaos Events and Wrenches stays scoped to `BL-088` after `BL-136`.)*
- **Technical Notes:** ### Baseline Audit Metrics (Pre-Wave 1)
  - **Suite Size & Speed:** `512` passing automated tests (`333` in `WindPark.Tests`, `169` in `WindPark.UI.Tests`, `7` in `tests/backlog`, `3` in `tests/perf`) executing in ~8s (Release).
  - **Merged Cobertura Coverage (Instrumented Assemblies):**
    - Non-UI Sim + Adapters + Persistence: **87.8% lines** (`28,919 / 32,922`), **75.5% branches** (`12,314 / 16,308`).
    - `WindPark.UI`: **73.7% lines** (`19,605 / 26,598`), **58.1% branches** (`9,048 / 15,578`).
    - Combined: **81.5% lines** (`48,524 / 59,520`), **67.0% branches** (`21,362 / 31,886`).
    - Per-assembly line/branch: `WindPark.Core` 96.3%/84.6%, `WindPark.Engines.Chaos` 95.4%/83.7%, `WindPark.Contracts` 94.8%/69.1%, `WindPark.Adapters` (incl. `src/persistence/`) 87.9%/72.4%, `WindPark.Engines.PlantBessGrid` 86.1%/81.4%, `WindPark.Engines.TurbineSubsystems` 85.1%/77.3%, `WindPark.Engines.WorkFleetEmergency` 84.7%/76.1%, `WindPark.Engines.WeatherSite` 78.1%/72.7%, `WindPark.UI` 73.7%/58.1%.
  - **Key Pre-Wave 1 Findings:**
    - `WeatherSiteEngine.cs` holds 10 unpersisted private mutable fields (`_activeEvent`, `_pendingArrivalEvent`, `_eventTicksRemaining`, `_cooldownTicksRemaining`, `_forecastAnnounced`, `_synopticWindOffsetMps`, `_gustPerturbationMps`, `_diurnalPhaseShiftHours`, `_diurnalAmplitudeScale`, `_cycleModifiersInitialized`) and `PlantBessGridEngine.cs` holds `_demandNoiseOffset` outside `SimulationWorldState`—creating a save/reload drift risk verified by Suite 3.
    - 10 of 71 `CommandType` values had zero test coverage (6 live, 4 unimplemented/orphaned: `ACTIVATE_FIRE_SUPPRESSION`, `SCHEDULE_OFFLINE_WINDOW`, `HIRE_EXTERNAL_SPECIALIST`, `SHELVE_ALARM`).
    - `src/app/` and `src/headless/` are uninstrumented entrypoints (`0%` automated coverage).
  ### Final Post-Wave-2 Audit Metrics
  - **Suite Size & Speed:** `648` passing automated tests (`442` in `WindPark.Tests`, `196` in `WindPark.UI.Tests`, `7` in `tests/backlog`, `3` in `tests/perf`) executing in ~11s (Release).
  - **Merged Cobertura Coverage (Instrumented Assemblies):**
    - Non-UI Sim + Adapters + Persistence: **90.0% lines** (`30,242 / 33,601`, up from `87.8%`), **78.0% branches** (`12,722 / 16,319`, up from `75.5%`).
    - `WindPark.UI`: **74.6% lines** (`19,989 / 26,800`, up from `73.7%`), **59.3% branches** (`9,297 / 15,691`, up from `58.1%`).
    - Combined: **83.2% lines** (`50,231 / 60,401`, up from `81.5%`), **68.8% branches** (`22,019 / 32,010`, up from `67.0%`).
    - Key Wave 2 file lifts: `ScenarioActionExecutor.cs` `21.6% → 98.9%`, `WorkOrderDetailViewModel.cs` `59.1% → 77.7%`, `TurbineDetailViewModel.Controls.cs` `46.6% → 65.6%`, `SiteSecurityCoordinator.cs` `71.7% → 82.5%`, `WorkFleetEmergencyEngine.WorkOrders.cs` `80.7% → 84.4%`, `WorkFleetEmergencyEngine.WorkOrderLinks.cs` `82.3% → 86.7%`.
  - **Invariants Preserved:** Seeded deterministic PRNG only, bounded ring buffers, Chaos Visibility Firewall, 4-tier OT/SCADA hierarchy (`SingleValueSensorAuditTests`), fast targeted `dotnet test --filter` runs, and full Release `dotnet test WindPark.sln` pass.

### ✅ `[BL-135]` Sensor Descriptor Unification, Compile-Time Visibility Split & Canonical State-Machine Consolidation

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Come on, people—I want one rock-solid source of truth for every sensor, alarm, and unit state in my SCADA system, <b>BUT</b> right now 4,500+ lines of four-way duplicated sensor projections, manual firewall stripping, and tangled boolean flags are begging for split-brain bugs, <b>THEREFORE</b> unify everything into declarative single-source sensor descriptors, enforce the visibility firewall at compile time, and consolidate the state machines—I run a clean control room, not a spaghetti factory!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔴 Critical
- **Approximate Effort:** High
- **Completed:** 2026-12-24
- **Details:** Eliminate split-brain sensor/state bugs, ~4,500+ lines of duplicated sensor projection code, manual firewall stripping, and interacting boolean flag modes through three strictly isolated, independently shippable refactor phases:

  ### Phase 1 — Single-Source Declarative Sensor & OEM Alarm Descriptors (Highest ROI, Zero Save-Format Change)
  - Replace the 4-way duplication across `SensorCatalog.Turbine.cs`, `SensorCatalog.PlantAndSite.cs`, `SensorOemAlertCatalog.cs`, `ScadaSensorStatusBuilder.Turbine.cs`, `ScadaSensorStatusBuilder.PlantAndSite.cs`, and inline engine threshold checks with a single declarative typed descriptor registry (`SensorDescriptor<TEntity, TContext>`).
  - Each descriptor owns one authoritative definition per Tier-4 sensor type: suffix, category, display name template, component key, Tier-3 controller binding, canonical unit, display formatter, warning/critical thresholds and comparison direction, 1:1 OEM alert specs, and a single typed value extractor (`Func<TEntity, TContext, double>`).
  - Replace procedural per-sensor projection blocks in `ScadaSensorStatusBuilder` with a compact generic evaluator that derives both numeric readings and health levels directly from the descriptor—permanently fixing split-brain formulas such as `{uid}-YAW-ERR` (`ScadaSensorStatusBuilder.Turbine.cs` vs. `TurbineSubsystemsEngine.ThermalAndDiagnostics.cs`).
  - Expose canonical threshold constants (and where practical, a shared threshold-crossing alarm helper) for engines so engine alarm triggers, SCADA health badges, and OEM alert strings cannot drift apart.

  ### Phase 2 — Compile-Time Visibility Firewall (`Public` vs. `Internal` Sub-Records)
  - Isolate all engine-local hidden fields currently mixed inside player-projected state records into dedicated nested internal sub-records (`TurbineInternalState`, `PlantBessGridInternalState`, `WeatherInternalState`), mirroring how `ChaosInternalState` is already isolated at the world level.
  - Move both currently stripped `INTERNAL_ONLY` fields (`BladeHeaterHoursSinceService`, `HvacHoursSinceLastService`, `BearingMicroPittingStage`, `YawBackupBatteryHealthPct`, `InternalWeatherQueue`) and currently unstripped latent/internal fields (`SubsurfaceDelaminationLatent`, `PitchSealSeepageRate`, `LpsReceptorIntegrityPct`, `DieselHoursSinceLastService`, `DieselHealthPct`, `DieselLifespanPct`) into these internal sub-records.
  - Replace the hand-maintained per-field zeroing block in `ScadaSnapshotProjector.cs` with structural omission of the internal sub-record so the C# compiler and JSON Schema guarantee zero hidden-field leakage.

  ### Phase 3 — One-Home-Per-Fact Sub-Records, Exclusive Lifecycle Phase & Unified Lockout Bitmask
  - Eliminate duplicate shadow fields between parent domain state and nested telemetry records (such as `DieselFuelReservePct`, `DieselTotalRuntimeHours`, and `DieselStarterBatteryVoltageV` duplicated across `PlantBessGridState` and `PlantBessSubstationTelemetry`, plus overlapping BESS temperature fields) so every physical fact has exactly one canonical owner.
  - Consolidate the ~12 interacting turbine operational/lockout flags (`ParkedByOperator`, `LotoLocked`, `EmergencyStopLockout`, `PitchLockoutActive`, `StormBroadsideDamageActive`, `YawTwistHangFault`, `CatastrophicFailure`, `HighWindCutOutLatched`, `TransitionPhase`, `YawUntwistTicksRemaining`, `EmergencySysArmTicksRemaining`, `BreakerClosed`) into:
    1. One mutually exclusive lifecycle/transition state so impossible overlapping modes cannot be represented, and
    2. One explicit `[Flags] TurbineLockoutReason` bitmask checked via a single canonical `CanStart()` / `GetBlockingLockouts()` policy across all commands and auto-restart paths.

  ### Out of Scope (Optional Future Follow-On)
  - A formal Ground-Truth -> Sensor Measurement Bus -> PLC/SCADA feedback layer (so sensor drift/faults organically feed closed-loop PLC control instead of ad-hoc `Sensors.Any(...)` lookups) should be evaluated separately only after Phases 1-3 are verified and stable.
- **Technical Notes:** - **Strict Phased Risk-Mitigation Strategy:**
    - Treat Phases 1, 2, and 3 as **separate, independently verifiable milestones/PRs**—do NOT combine all three into one monolithic rewrite.
    - **Phase 1 First (Zero Save-Schema Breakage):** Before refactoring any sensor projection code, add a **Golden Snapshot Parity Test** that snapshots every emitted `ScadaSensorStatusItem` (SensorId, HostEntityId, ComponentKey, ControllerModuleId, Category, DisplayName, Unit, HealthLevel, StatusLabel, CurrentNumericValue, CurrentValueDisplay, thresholds) and every `SensorOemAlertDefinition` across all turbine archetypes/capabilities, onshore/offshore maps, BESS racks, feeders, substation, diesel, weather, and security assets. Migrate one asset family at a time (Weather/Security -> Plant/BESS/Diesel -> Turbines) while keeping the parity test, OT/SCADA 4-tier audit tests, and Chaos Firewall tests 100% green at every commit.
    - **Performance Guardrail (Phase 1):** Benchmark 48-turbine fast-forward ticks before and after descriptor migration (`tools/Profile-WindPark.ps1` / `WindPark.Headless` stress run) to verify zero per-tick allocation or GC regression vs. the `BL-122` optimizations.
  - **Pitfalls to Avoid (Performance, Memory & Extensibility):**
    - **No Closures, LINQ, or Boxing in Descriptor Loops (Phase 1):** Use `static` typed value-extractor delegates (`Func<TEntity, TContext, double>`) on pre-allocated descriptor arrays/tables (zero closure captures, zero LINQ enumerators, zero `object` boxing of primitives) so descriptor evaluation beats today's procedural builder and cuts duplicate static metadata memory across 48-turbine fleets.
    - **Place `SensorDescriptor` in `src/contracts/Domains/` (Not `src/adapters/`):** Keeping descriptors in `src/contracts/` preserves strict unidirectional dependencies (`src/engines/* -> src/contracts/` only) while allowing engines to query live sensor metadata/health directly (required by `BL-133`'s sensor-verified breaker control-power interlocks).
    - **Support Full Threshold, Discrete & Dynamic-Install Shapes Upfront (Phase 1):** Descriptors MUST natively support (a) `IsInstalled` predicates (`BL-069` capability gating, `BL-114` direct-drive gearbox exclusion, and `BL-133` greenfield `IsUpsBuilt`/`IsAtsBuilt`/`IsDieselBuilt` zero-orphan filtering), (b) upper-bound, lower-bound (`BL-111` `{uid}-YAW-BRK-DEP <= 4.5 mm`), two-sided band (`SUB-001-POI-KV`), and discrete/enum sensors (`BL-133` `ATS-001-STATE`), (c) an optional extensible `DefaultSampleIntervalTicks` / sensor-class slot for `BL-094` & `BL-099`, and (d) API compatibility on `ScadaSensorStatusItem`.
    - **Avoid Heap-Allocation Churn When Splitting Records (Phase 3):** Do NOT shatter `TurbineUnitState` or `PlantBessGridState` into many tiny heap-allocated reference `record`s that all mutate every tick (each `with { ... }` allocates a copy). Group sub-records coarsely by **mutation frequency** (cold config/maintenance shared by reference across ticks, hot per-tick physics/telemetry, internal-only state) or use `readonly record struct` for small value-grouped sub-records so they live inline with zero extra heap allocations.
    - **Do Not Over-Constrain Lockouts or Lifecycle Phases (Phase 3):** `[Flags] TurbineLockoutReason` MUST distinguish hard non-overridable safety lockouts (`Loto`, `EmergencyStop`, `Catastrophic`, `Intrusion`) from fault/overridable lockouts so `BL-114` (Stage-2 bearing protective trip with repeated operator restart override escalating to Stage-3 seizure) and `BL-111` (0 mm yaw-brake high-wind trip vs. non-trip yaw-motor thermal pause) fit naturally without undoing the refactor. Keep the exclusive lifecycle/transition state open to new multi-tick sequences (`BL-134` `STARTING_YAW_ALIGNMENT`, `BL-114` `PITCH_BEARING_EXERCISE`).
  - **Cross-Backlog Compatibility & Recommended Execution Order:**
    - **Zero Blocking Conflicts:** Verified against all active Planned items (`BL-088`, `BL-094`, `BL-099`, `BL-107`, `BL-110`, `BL-111`, `BL-112`, `BL-114`, `BL-119`, `BL-120`, `BL-127`, `BL-133`, `BL-134`). None require undoing `BL-135` when the guardrails above are honored.
    - **Recommended Execution Order (Foundational Prerequisite Wave):**
      1. **Wave 1 — `BL-135` Phase 1 (Declarative `SensorDescriptor` Registry):** Land first on its own branch. Immediately unlocks and accelerates sensor additions and cadence metadata for `BL-094` (-> `BL-099`), `BL-133`, `BL-111`, `BL-114`, and `BL-134` (every new sensor becomes a single declarative descriptor instead of 4-file boilerplate).
      2. **Wave 2 — `BL-135` Phase 2 (Compile-Time `*InternalState` Visibility Split):** Land second on its own branch. Gives upcoming hidden mechanics in `BL-111` (yaw wear/drag), `BL-114` (5 hidden bearing wear states & override counter), and `BL-112` (hidden crew burnout) a compile-time firewalled home with zero manual projector stripping.
      3. **Wave 3 — `BL-135` Phase 3 (`One-Home-Per-Fact` Sub-Records, Exclusive Lifecycle & Lockout Bitmask):** Land third on its own branch before any downstream work modifies `PlantBessGridState` (`BL-120`, `BL-127`, `BL-133`) or turbine transition/lockout states (`BL-134`, `BL-111`, `BL-114`), eliminating duplicate fields and merge churn.
      4. **Wave 4 — Downstream Feature Waves (Now Declared `dependsOn: BL-135`):**
         - *Sensors & Dashboards:* `BL-094` -> `BL-099`
         - *Auxiliary Power & Dark Blackout:* `BL-133` + `BL-120` + `BL-127` (coordinated cluster)
         - *Turbine Yaw, Bearings & Workforce:* `BL-134` -> `BL-111` (after `BL-110`) & `BL-114`; `BL-112` (pairs with `BL-110`)
  - **Recommended Execution & Agent Model Strategy:**
    - **Upfront Design & Risk Review (All Phases):** Start with `/plan` (or `/boost`) on **Gemini 4 Carbon (High)** (or **Gemini 4 Neon (Extra High)**) to lock down the zero-allocation `SensorDescriptor` contract, Golden Snapshot Parity Test spec, `SaveGameMigrator` mappings, and Phase 3 lockout/transition algebra before editing production code.
    - **Phase 1 Execution (High-Volume Mechanical Sensor Migration):** **Gemini 4 Neon (High)** or **Orchestrator (Neon)** is well-suited once the descriptor design and Golden Parity Test are in place—Neon handles repo-level migration fast with leaner token usage while keeping parity and OT/SCADA audit tests green per asset family.
    - **Phase 2 & Phase 3 Execution (Schemas, Firewall, State Machine & Save Migrations):** Step up to **Gemini 4 Carbon (High)** (or **Orchestrator (Carbon)**) on separate branches/PRs so subtle cross-engine, LOTO/E-Stop/untwist, and legacy save round-trip edge cases get deep reasoning coverage.
  - **Affected Files & Schemas:**
    - Phase 1: `src/contracts/Domains/SensorHealthContracts.cs`, `SensorCatalog.Turbine.cs`, `SensorCatalog.PlantAndSite.cs`, `SensorOemAlertCatalog.cs`, `src/adapters/SnapshotProjector/ScadaSensorStatusBuilder.cs`, `.Turbine.cs`, `.PlantAndSite.cs`, and threshold constants shared with `src/engines/`.
    - Phase 2: `schemas/domains/{turbine,plant-bess-grid,weather-site}.schema.json`, `schemas/runtime/{scada-snapshot,save-game}.schema.json`, `src/contracts/Domains/DomainStates.cs`, `src/adapters/SnapshotProjector/ScadaSnapshotProjector.cs`, `src/persistence/SaveGameMigrator.cs`, and Chaos/Firewall contract tests.
    - Phase 3: `schemas/domains/{turbine,plant-bess-grid}.schema.json`, `schemas/runtime/save-game.schema.json`, `src/contracts/Domains/DomainStates.cs`, `src/engines/turbine-subsystems/TurbineSubsystemsEngine.*.cs`, `src/engines/plant-bess-grid/PlantBessGridEngine.*.cs`, `src/persistence/SaveGameMigrator.cs`, and ViewModel bindings under `src/ui/ViewModels/`.
  - **Invariants to Preserve Across All Phases:**
    - Strict unidirectional dependency flow (`src/engines/*` -> `src/contracts/` only; zero cross-engine imports).
    - Rigid 4-tier OT/SCADA hierarchy, single-value sensor invariant, controller `COMMS_LOSS` cascading, and zero silenciable non-sensor alarms.
    - Full backward-compatible forward save migration in `SaveGameMigrator.cs` with round-trip regression tests for Phases 2 and 3.
    - Pre-commit full verification gate (`validate.py`, `backlog.py validate`, Python unit tests, Release build, full `WindPark.sln` test suite).
  - **Completion & Verification Summary (Phases 1-3 Shipped):**
    - **Phase 1 (PR #25):** Unified all Tier-4 sensors and 1:1 OEM alerts into single-source declarative descriptors (`src/contracts/Domains/SensorDescriptors*.cs` + `ScadaSensorStatusBuilder.DescriptorEvaluator.cs`), eliminating `{uid}-YAW-ERR` formula drift and `EnsureAllTurbineSensors` ghost sensors.
    - **Phase 2 (PR #26):** Isolated all hidden simulation fields and 11 unpersisted engine generator fields into compile-time firewalled `DomainInternalState` (`schemas/domains/domain-internal.schema.json`), achieving zero-clone `ScadaSnapshotProjector` projection, exact 6-decimal save/reload trajectory parity, and restored public CMMS runtime hour-meters (`0.4.0` -> `0.5.0`).
    - **Phase 3 (Waves 3A-3C):** Consolidated `PlantBessGridState` duplicate diesel shadow fields and computed `[JsonIgnore] SystemAvgTempC` rollup; unified all 10 top-level turbine lockout booleans into `[Flags] TurbineLockoutReason` (`lockoutReasons[]`) + `TurbineLockoutPolicy` (`src/contracts/Domains/TurbineLockoutContracts.cs`, fixing `StormBroadsideLockout` `YAW-405` restart/breaker interlocks and reserving `BL-111`/`BL-114` slots); folded `YawUntwistTicksRemaining` and `EmergencySysArmTicksRemaining` into exclusive `TurbineTransitionPhase.YAW_UNTWISTING` + `TransitionTicksRemaining` (`0.4.0` -> `0.5.0` -> `0.6.0`).
    - **Performance & Test Verification:** `602/602` C# tests (`412` core + `190` UI), `10/10` Python tests, and `21` schemas / `99` presets green (`0` warnings). 48-turbine `100x` Stress + Mimic benchmark vs. baseline: `sensor-builder-ms` `-61.9%` (`3.59 -> 1.36 ms`), `AppendTurbineSensors` `-75.7%` (`55.00 -> 13.38 ms/s`), `BG/Sim Managed CPU` `-51.0%` (`84.28 -> 41.31 ms/s`), `GC Heap Avg` `-29.1%` (`8.02 -> 5.69 MB`), `GC Pause Avg` `-19.8%` (`14.25 -> 11.43 ms/s`).

### ✅ `[BL-118]` On-Demand CPU & Memory Performance Profiling Workflow for Live WindPark Instances

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Excuse me, everyone—when my plant stutters, I demand hard CPU, GC, and memory numbers instead of wild guesses, <b>BUT</b> we don't have a repeatable way to profile a live running instance without bloating the UI, <b>THEREFORE</b> wire up an on-demand developer profiling workflow using official <code>.NET</code> diagnostics CLIs and targeted <code>WindPark-Perf</code> counters that spits out compact reports—if something is hogging my RAM, I want receipts!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** ⚪ Low
- **Approximate Effort:** Medium
- **Completed:** 2026-12-23
- **Details:** Build a repeatable, developer-only, on-demand profiling workflow to capture and analyze CPU utilization, WPF UI responsiveness, GC/allocation pressure, and memory retention from any live running WindPark instance, producing compact agent-ready reports so optimization work is grounded in real measurements:

  - **Architecture — Microsoft Official Diagnostics CLIs + Targeted `WindPark-Perf` Counters (Zero UI Changes):**
    - **Collection Engine (Official `.NET` CLI Tools):** Pin `dotnet-trace`, `dotnet-counters`, and `dotnet-gcdump` in a repo-local `.config/dotnet-tools.json` manifest (restored on demand, zero global machine pollution, zero custom C# collector/`TraceEvent` project to maintain). Keeps raw captures natively compatible with **PerfView**, **Visual Studio**, and **Speedscope**.
    - **Targeted In-App `WindPark-Perf` `EventSource` (Zero Overhead When Inactive):** Add an internal `.NET` `EventSource` exposing numeric `EventCounter` and `PollingCounter` metrics across a small set of top-level runtime boundaries (**0 files touched in `src/engines/*`, `schemas/`, `data/`, or `.xaml`**; zero UI changes, zero background disk writes, and zero custom IPC/named-pipe attack surface). When unattached, `EventSource.IsEnabled()` is a single `false` check with zero allocations; when `dotnet-counters` attaches over EventPipe, it dynamically activates for the capture window (no restart required) to report:
      - All 5 engine tick timings + total tick + `ScadaSnapshotProjector` + `ScadaSensorStatusBuilder` durations.
      - Active session & ring-buffer gauges (speed multiplier, paused state, tick, turbine/sensor/controller/alarm/work-order counts, open console window count, historian & operational-log counts).
      - Continuous WPF timers (`MainWindow._diagramAnimationTimer`, `PlantMimicWindow._animationTimer`, `ScadaAudioService._cadenceTimer`), dynamic `CompositionTarget.Rendering` / `Dispatcher` lag (attached only while profiling is active), and 1-line `OnSnapshotUpdated` UI-refresh timing on `MainWindow` and open operational consoles.
    - **Orchestrator & Agent-Ready Summarizer (`tools/`):** `tools/Profile-WindPark.ps1` coordinates live attach/launch captures and feeds the outputs into a zero-dependency Python analyzer (`tools/perf/analyze_perf.py`, run via `uv run`) that produces compact, agent-readable summaries and before/after diffs.
  - **Three On-Demand Capture Modes (+ Optional `-Note` Context Tag):**
    1. **Live CPU & UI Hotspot Attach (`-Mode Cpu`, default ~25s):** Attaches `dotnet-trace` (CPU sampling) and `dotnet-counters` (`System.Runtime` + `WindPark-Perf`) simultaneously to any running `WindPark.App` PID without restarting. Collects `--format NetTrace` and runs `dotnet-trace convert --format Speedscope` (~1s extra) so both `trace.speedscope.json` (parsed by Python / viewable in Speedscope) and `trace.nettrace` (viewable in PerfView / Visual Studio) are available.
    2. **Memory & Leak Diff Mode (`-Mode Memory`):** Supports both **timed** (`-DurationSeconds`) and **interactive** (`-Interactive`: captures `before.gcdump`, lets the developer exercise windows/consoles/fast-forward, and prompts Enter to capture `after.gcdump`) two-point `dotnet-gcdump collect` + `dotnet-gcdump report` snapshots alongside continuous `dotnet-counters` Working Set, Managed Heap, Gen0/1/2 GC, and ring-buffer progression.
    3. **Reproducible Launch-and-Profile Mode (`-Mode Launch`):** Launches `WindPark.App.exe` hands-free using existing `--demo` / `--stress-test` flags **or** a new dev-only `--load-slot=<slotId>` (+ optional `--speed=<N>`) CLI flag (hidden from player UI), waits for startup hydration to settle, executes a deterministic CPU or Memory capture window, and exits cleanly for apples-to-apples before-vs-after benchmarks against real save slots.
  - **Agent-Ready Outputs, Comparison & Runbook:**
    - Writes timestamped bundles under gitignored `dist/perf-reports/<timestamp>/`:
      - `summary.md` (~3–8 KB compact Markdown report: session metadata + optional `-Note`, headline CPU/memory/GC metrics, `WindPark-Perf` domain bucket breakdown, Top 25 inclusive & exclusive `WindPark.*` and WPF `Presentation*`/`WindowsBase` CPU stacks, and before/after retained-type heap growth deltas in Memory mode).
      - `report.json` (structured machine-readable snapshot for automated diffing).
      - Raw `.nettrace`, `.speedscope.json`, `.counters.json`, and `.gcdump` / `.gcdump.txt` files retained alongside by default (with `-DiscardRaw` flag to prune raw traces after parsing).
    - Includes `-Compare <beforeDir> <afterDir>` to generate side-by-side Markdown/JSON delta reports verifying optimization impact.
    - Includes a reusable developer runbook at `docs/dev/performance-profiling.md`.
  - **Scope & Packaging Guardrails:**
    - `BL-118` builds and verifies the reusable profiling workflow, runs an **initial live baseline capture** on WindPark to prove end-to-end usefulness, and files concrete discovered bottlenecks as targeted follow-up backlog items rather than mixing fixes into this item.
    - Strictly developer/local troubleshooting tooling: offline zero-telemetry, PII/path-sanitized outputs, Chaos Visibility Firewall preserved, and completely excluded from player release ZIPs.
  - **Trial Profiling Findings & Backburner Rationale (Live Manual Check):**
    - A manual 25-second `dotnet-trace` + `dotnet-gcdump` trial against Release `WindPark.exe` on both normal gameplay and the 48-turbine 50x `--stress-test` scenario (2,600+ sensors, 420+ controllers, 5 consoles opened) confirmed **no sustained CPU emergency or memory leak**:
      - Managed GC heap stayed lean at **28.7 MB** (normal) and **25.5 MB** (`293K` objects, 48-turbine stress test).
      - Active non-wait CPU on the 48-turbine 50x run totaled only **~1.44s over 25s (~5.8% of one CPU core)**, with all 5 simulation engines (`StepOnceAsync`) using only **~34 ms total**.
    - Perceived sluggishness came from three localized latency/idle-polling hotspots — redundant `ScadaSensorStatusBuilder.BuildAllSensors` rebuilds, synchronous disk/catalog loading (`UpgradeCatalog`/`MapPresetLoader`) on dialog open (45–125 ms UI hitches), and 20 Hz `Task.Delay(50)` idle polling in `SimulationSessionHost.RunLoopAsync` — which have been split out into **`BL-122`** for targeted remediation.
    - Because manual `dotnet-trace` / `dotnet-counters` / `dotnet-gcdump` captures already work cleanly on demand and baseline performance is healthy, automating the full `BL-118` tooling workflow is placed on the backburner (`Low` priority) until deeper recurring performance analysis is needed.
    - **Completed & Verified:** All phases of `BL-118` are now implemented and verified end-to-end:
      - Repo-local `.config/dotnet-tools.json` pinning `dotnet-trace`, `dotnet-counters`, and `dotnet-gcdump` (`11.0.756701`), restored lazily by `tools/Profile-WindPark.ps1`.
      - Zero-overhead-when-inactive `WindParkPerfEventSource` (`src/contracts/Diagnostics/WindParkPerfEventSource.cs`) emitting all 18 `EventCounter` timing buckets (`tick-total-ms`, 5 engine buckets, `snapshot-project-ms`, `sensor-builder-ms`, 3 continuous WPF timers, dynamic `ui-render-frame-ms` / `ui-dispatcher-lag-ms`, and 5 per-window UI refresh buckets via `UiSnapshotCoalescer`) plus all 11 `PollingCounter` session/ring-buffer gauges.
      - Dev-only `--load-slot=<slotId>` + `--speed=<N>` CLI flags in `LaunchOptions.cs` / `App.xaml.cs` (read-only benchmark mode, sanitized via `SaveSlotRepository.NormalizeSlotId` & `IsSafeSlotId`, rejecting path traversal) and `-LoadSlot` support in `tools/Profile-WindPark.ps1`.
      - Extended `tools/perf/analyze_perf.py` with structured `WindPark-Perf` timing/gauge tables, before/after `WindPark-Perf` timing deltas, and Chaos internal field redaction, backed by C# (`tests/WindParkPerfEventSourceTests.cs`, `tests/LaunchOptionsTests.cs`) and Python (`tests/perf/test_analyze_perf.py`) tests plus a clean pre-`BL-135` 48-turbine 100x live baseline capture.
- **Technical Notes:** ### Phase 1 — Targeted In-App `WindPark-Perf` `EventSource` & Dev `--load-slot` Flag
  - Create `src/contracts/Diagnostics/WindParkPerfEventSource.cs` (`[EventSource(Name = "WindPark-Perf")]`) in `WindPark.Contracts` (zero external dependencies) so `src/core/`, `src/adapters/`, and `src/ui/` can emit metrics while strictly preserving `architecture-boundaries.md` (zero cross-engine imports, zero `src/ui -> src/core` imports):
    - `EventCounter` buckets (mean/min/max/count per interval): `tick-total-ms`, `engine-weather-ms`, `engine-chaos-ms`, `engine-turbine-ms`, `engine-work-ms`, `engine-plant-ms`, `snapshot-project-ms`, `sensor-builder-ms`, `timer-main-diagram-ms`, `timer-mimic-anim-ms`, `timer-audio-cadence-ms`, `ui-render-frame-ms`, `ui-dispatcher-lag-ms`, `ui-refresh-main-ms`, `ui-refresh-mimic-ms`, `ui-refresh-turbine-detail-ms`, `ui-refresh-sensor-detail-ms`, `ui-refresh-other-consoles-ms`.
    - `PollingCounter` gauges: `sim-speed-multiplier`, `sim-paused`, `sim-tick`, `active-turbines`, `active-sensors`, `active-controllers`, `active-alarms`, `open-work-orders`, `open-console-windows`, `historian-samples`, `oplog-entries`.
    - Zero-allocation `readonly struct PerfScope : IDisposable` guarded by `EventSource.IsEnabled()` so steady-state overhead when unattached is a single branch.
    - Expose an internal `ProfilingStateChanged` hook driven by `EventSource.OnEventCommand` so `MainWindow` dynamically attaches `CompositionTarget.Rendering` / `Dispatcher` lag sampling *only* while a profiling session is active and detaches immediately on disconnect.
  - Exact targeted touch points (zero edits in `src/engines/*`, `schemas/`, `data/`, or `.xaml`):
    - `src/core/Orchestrator/SimulationOrchestrator.cs`: forward existing per-engine `Stopwatch` timings when `WindParkPerfEventSource.Log.IsEnabled()` (harmonized with `BL-057` `enableTickProfiling` / `StressTestProfiler`).
    - `src/adapters/Session/SimulationSessionHost.cs`: register session/ring-buffer polling gauges and emit `ScadaSnapshotProjector` timing.
    - `src/adapters/SnapshotProjector/ScadaSnapshotProjector.cs`: wrap `ScadaSensorStatusBuilder` call in a `PerfScope`.
    - `src/ui/`: wrap the 3 continuous timers (`MainWindow._diagramAnimationTimer`, `PlantMimicWindow._animationTimer`, `ScadaAudioService._cadenceTimer`), hook dynamic render/Dispatcher lag in `MainWindow.xaml.cs`, and add 1-line `OnSnapshotUpdated` `PerfScope` + open-window counter tracking on `MainWindow` and the ~10 operational console windows.
  - Add dev-only `--load-slot=<slotId>` (harmonized with existing `--speed=<N>`) in `src/adapters/Session/LaunchOptions.cs` and `src/app/App.xaml.cs` so `-Mode Launch` can bypass `GameMenuWindow` and open a real save slot hands-free; sanitize slot IDs through `SaveSlotRepository.NormalizeSlotId` to prevent path traversal and keep it hidden from player UI.

  ### Phase 2 — Local Tool Manifest, Python Analyzer & PowerShell Runner (`tools/`)
  - Add `.config/dotnet-tools.json` pinning exact versions of `dotnet-trace`, `dotnet-counters`, and `dotnet-gcdump` (restored lazily via `dotnet tool restore` by `tools/Profile-WindPark.ps1`).
  - Add `tools/perf/analyze_perf.py` (zero-dependency Python 3, invoked via `uv run`):
    - Parses `trace.speedscope.json` (**verified trial note:** `dotnet-trace --format speedscope` emits Speedscope `"type": "evented"` `O`/`C` timestamp events, not `"sampled"`, and includes blocked wait stacks under `UNMANAGED_CODE_TIME` such as `GetMessageW`, `WaitForSignal`, `WaitOneNoCheck`, `LowLevelLifoSemaphore`, and `TimerThread` — the parser MUST filter idle wait frames and separate `CPU_TIME` vs. active non-wait WPF/WindPark frames): aggregates inclusive and exclusive CPU time across threads, classifies frames (`WindPark.*` vs. WPF `Presentation*`/`WindowsBase`/`MilCore`/`DirectWrite` vs. `.NET Runtime/GC`), and ranks Top 25 inclusive and exclusive hotspots.
    - Parses `counters.json`: summarizes `System.Runtime` (`cpu-usage`, `working-set`, `gc-heap-size`, `alloc-rate`, `time-in-gc`, `gen-0/1/2-gc-count`, `threadpool-queue-length`) and all `WindPark-Perf` domain buckets (mean/max/total-ms and gauge snapshots).
    - Parses and diffs `before.gcdump.txt` vs. `after.gcdump.txt` (from `dotnet-gcdump report`) into Top 25 retained-type growth deltas (`+DeltaBytes`, `+DeltaCount`).
    - Implements `compare <before_report.json> <after_report.json>` to compute side-by-side percentage/ms/MB deltas and flag regressions vs. improvements.
    - Scrubs local profile paths (`%USERPROFILE%`) and host/user identifiers before writing `summary.md` and `report.json`, and never emits `chaosInternal*` or `trueRootCause`.
  - Add `tools/Profile-WindPark.ps1` supporting `-Mode Cpu|Memory|Launch`, `-Pid` (auto-discovers running `WindPark` process — note `<AssemblyName>WindPark</AssemblyName>`, not `WindPark.App` — if omitted), `-DurationSeconds` (default `25`, formatted as `dd:hh:mm:ss` for `dotnet-trace`), `-Interactive` (for `-Mode Memory`), `-LoadSlot`, `-Speed`, `-Demo`, `-StressTest`, `-Note`, `-OutDir` (default `dist/perf-reports/<yyyyMMdd-HHmmss>`), `-DiscardRaw`, and `-Compare <beforeDir> <afterDir>`.

  ### Phase 3 — Runbook, Release Exclusion & Initial Live Baseline Capture
  - Author `docs/dev/performance-profiling.md` documenting commands, how to feed `summary.md` to an AI agent, how to open raw `.nettrace` / `.speedscope.json` / `.gcdump` in PerfView or Speedscope when needed, and the standard baseline -> optimize -> `-Compare` verification loop.
  - Verify `tools/publish-release.ps1` strictly excludes `.config/`, `tools/perf/`, `tools/Profile-WindPark.ps1`, and `dist/perf-reports/` from player release archives (`security-release-hygiene`).
  - Execute an initial live baseline capture against a running WindPark instance (normal gameplay + active operational console(s)), confirm `summary.md` surfaces concrete CPU/memory hotspots, and file targeted follow-up backlog items for top confirmed findings.

  ### Verification
  - C# unit tests for `WindParkPerfEventSource` (zero-throw disabled fast-path, enabled counter recording, `OnEventCommand` attach/detach lifecycle) and `--load-slot` `LaunchOptions` parsing / path-traversal rejection.
  - Python unit tests under `tests/perf/test_analyze_perf.py` covering Speedscope stack aggregation, `dotnet-counters` JSON parsing, `dotnet-gcdump report` diffing, `compare` deltas, and PII/path sanitization.
  - Live end-to-end smoke capture against a running `WindPark.App.exe` confirming zero restart required, clean detach back to disabled state, and complete `summary.md` + `report.json`.
  - Full Release `dotnet build WindPark.sln -c Release`, `dotnet test WindPark.sln --no-build -c Release`, `uv run tools/schema-validator/validate.py`, `uv run tools/backlog/backlog.py validate`, and `uv run python -m unittest discover -s tests/perf -v`.

### ✅ `[BL-098]` Move `Active Unit Alarms` & `Open Work Orders` Into Dedicated `Alarms` and `Work Orders` Tabs in `WP_TDET_TABS`

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Hold everything—I want the <code>Overview &amp; Curve</code> tab in <code>TurbineDetailWindow</code> to be sleek and readable at a glance, <b>BUT</b> stuffing <code>ACTIVE UNIT ALARMS</code> and <code>OPEN UNIT WORK ORDERS</code> onto Tab 1 turns my favorite screen into a cluttered wall of cards, <b>THEREFORE</b> move both sections into their own dedicated <b><code>Alarms</code></b> and <b><code>Work Orders</code></b> tabs with crisp active counts in the headers—a visionary operator needs breathing room!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Low
- **Completed:** 2026-12-23
- **Details:** Declutter Tab 1 (`Overview & Curve`) of `TurbineDetailWindow` by moving the `ACTIVE UNIT ALARMS` and `OPEN UNIT WORK ORDERS` sections out of the Overview tab and into **two dedicated tabs** on `WP_TDET_TABS`:
  - **Dedicated `Alarms` Tab & `Work Orders` Tab (8 Tabs Total):** Relocate `WP_TDET_UNIT_ALARMS_CARD` into a dedicated **`Alarms`** tab and `WP_TDET_UNIT_WOS_CARD` into a dedicated **`Work Orders`** tab in `WP_TDET_TABS` (displaying crisp active counts in tab headers when non-zero, e.g., `Alarms (2)`, `Work Orders (1)`, while ensuring all 8 tab headers fit cleanly at `MinWidth="880"` without wrapping or clipping).
  - **Header Pill Redirect & Card Parity:** Update the header `WP_TDET_ALARM_PILL` click action (`JumpToAlarmsOverviewCommand`) to switch directly to the new `Alarms` tab, align unit alarm rows with `BL-093`'s unified alarm cards (`Long` / `Short`), and preserve double-click work-order inspection into `WorkOrderDetailWindow`.
- **Technical Notes:** - **XAML & ViewModel (`src/ui/TurbineDetailWindow.xaml`, `src/ui/ViewModels/TurbineDetailViewModel.cs`, `src/ui/ViewModels/TurbineDetailViewModel.SnapshotAndDiagnostics.cs`):** Removed the 2-column alarm/WO grid from `WP_TDET_TAB_OVERVIEW`, added dedicated `WP_TDET_TAB_ALARMS` (Tab 7, index `6`, preserving `BL-093` `ScadaAlarmLongCard`) and `WP_TDET_TAB_WORK_ORDERS` (Tab 8, index `7`, preserving double-click `WorkOrderDetailWindow` inspection), added named tab index constants (`OverviewTabIndex`..`WorkOrdersTabIndex`) and live `AlarmsTabHeader`/`WorkOrdersTabHeader` count badges, redirected `WP_TDET_ALARM_PILL` (`JumpToAlarmsOverviewCommand`) to `AlarmsTabIndex`, and tightened tab header labels & `TabItem` padding (`8,5`, `11px`) so all 8 tabs fit cleanly on a single row at `MinWidth="880"`.
  - **Walkthrough & Tests (`src/ui/Helpers/UiWalkthroughCatalog.cs`, `tests/WindPark.UI.Tests/TurbineDetailTabsTests.cs`, `tests/WindPark.UI.Tests/ScadaAlarmCardsVisualTests.cs`):** Updated `[WP-TDET-TABS]` copy and walkthrough text to 8 tabs, added UI + visual regression test verifying `WP_TDET_ALARM_PILL` navigation, count badges, empty states, single-row zero-clipping tab geometry at `Width="880"`, and visually inspected 96-DPI PNG captures. Verified via Release build (`0 warnings, 0 errors`), `WindPark.UI.Tests` (`166/166`), `WindPark.Tests` (`331/331`), and `validate.py`.

### ✅ `[BL-125]` Fix Automatic Yaw Cable Untwist (YAW-401 / YAW-103) Instantaneous Spin-Down Bug

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Seriously, guys—when a turbine runs an automatic <code>YAW-401</code> or manual <code>YAW-103</code> cable untwist, it needs to look like real industrial physics, <b>BUT</b> right now <code>ActivePowerMw</code> slams to <code>0.0 MW</code> and the unit breaker snaps open in one single tick like it hit a brick wall, <b>THEREFORE</b> fix the untwist state machine to execute a staged aerodynamic pitch-to-feather spin-down, park the rotor, and open the breaker cleanly before unwinding three full turns—my turbines obey the laws of motion!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Low
- **Completed:** 2026-12-23
- **Details:** Bug fix: when a turbine enters YAW_CABLE_UNTWIST (automatic at +/-3.0 turns via YAW-401 or operator-commanded via YAW-103), TurbineSubsystemsEngine.Operations.cs currently drops ActivePowerMw to 0.0 MW and opens the unit breaker instantaneously in a single tick without executing a staged aerodynamic pitch-to-feather spin-down and rotor park before unwinding the nacelle 3 turns. Fix the untwist state machine so the turbine executes a realistic staged spin-down to parked/feathered rotor state, opens the unit breaker cleanly, unwinds CableTwistTurns to 0.00 turns, and then performs a staged spin-up and grid resynchronization with paired INFO completion alerts.
- **Technical Notes:** Implemented in `src/engines/turbine-subsystems/TurbineSubsystemsEngine.Operations.cs` and `src/engines/turbine-subsystems/TurbineSubsystemsEngine.Commands.cs` reusing the existing `TurbineTransitionPhase` state machine (zero schema changes required): both automatic untwist (`YAW-401` / `YAW-103`) and operator-commanded `COMMAND_YAW_UNTWIST` (`YAW-103`) on a spinning/connected unit now initiate `SPINNING_DOWN_PITCH` -> `SPINNING_DOWN_BREAKER` -> `SPINNING_DOWN_BRAKE` (preserving `ParkedByOperator`), unwind `CableTwistTurns` to `0.00` while parked/feathered with holding brake engaged, emit `YAW-104` INFO, and automatically execute `STARTING_BRAKE_RELEASE` -> `STARTING_GRID_SYNC` (`TURBINE_STARTUP_COMPLETED` INFO) when not operator-parked/locked. Added deterministic multi-tick tests in `tests/integration/YawUntwistStagedSequenceTests.cs`. Verified via Release build (`0 warnings, 0 errors`), `WindPark.Tests` (`331/331`), `WindPark.UI.Tests` (`166/166`), and `validate.py`.

### ✅ `[BL-132]` Add --start-muted CLI Flag & Suppress Audio Playback Across Build/UI Tests

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Oh my gosh, make it stop—I want to run local builds, profiling, and UI tests in peace and quiet, <b>BUT</b> every single test run blasts SCADA alarm horns and startup chimes out of my speakers like the whole room is on fire, <b>THEREFORE</b> add a <code>--start-muted</code> CLI flag and <code>WINDPARK_START_MUTED=1</code> env var that mutes the session without overwriting saved user volume and wire automated tests to stay quiet—my eardrums deserve respect!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Low
- **Completed:** 2026-12-23
- **Details:** Add a --start-muted CLI startup flag (with -start-muted alias and WINDPARK_START_MUTED=1 environment variable support) that starts WindPark with master sound volume set to 0 for the active session without overwriting the user's persisted volume in user-settings.json. Update the build and UI test suite (plus automated developer profiling/stress launches) to run muted so SCADA alarm horns, startup chimes, and tactile audio cues never emit on developer workstations during local builds or test runs.
- **Technical Notes:** Implemented across `src/adapters/Session/LaunchOptions.cs` (`StartMuted` property parsing `--start-muted`/`-start-muted`, `--no-start-muted`/`-no-start-muted`, and `WINDPARK_START_MUTED=1|true`), `src/ui/Audio/ScadaAudioService.cs` (session-only `startMuted` sets in-memory `MasterVolumePct = 0` without overwriting `user-settings.json`, plus hardened `_suppressAllPlayback` guards on Channel B and preview slots), `src/app/App.xaml.cs` (wired `_launchOptions.StartMuted`), `tools/Profile-WindPark.ps1` (passes `--start-muted` by default in `Stress`/`Launch` runs before `$AppArgs`), `docs/dev/DEVELOPER_TOOLS_AND_FLAGS.md`, and silenced all real-backend UI tests (`Bl100ConstructionUiTests.cs`, `ScadaAlarmCardsVisualTests.cs`, `ScadaStatusBarTests.cs`, `SettingsConsoleViewModelTests.cs`). Added unit tests in `tests/LaunchOptionsTests.cs` and `tests/WindPark.UI.Tests/ScadaAudioTests.cs`. Verified via Release build (`0 warnings, 0 errors`), `WindPark.Tests` (`329/329`), `WindPark.UI.Tests` (`165/165`), and Python validators.

### ✅ `[BL-124]` Sensor Matrix (WP-TAB-SENSORS): Show Full Sensor ID Column & Enable Search by Sensor ID

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Wait a second—when a SCADA alarm screams about <code>TUR-004-OIL-LVL</code>, I should be able to find that exact sensor in two seconds flat, <b>BUT</b> the Sensors Matrix hides the canonical Sensor ID behind a generic Location column and won't even let me search by ID, <b>THEREFORE</b> swap in the full canonical Sensor ID column while keeping the Location filter dropdown and let the search bar match full or partial Sensor IDs—don't make me play hide-and-seek in my own control room!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔴 Critical
- **Approximate Effort:** Low
- **Completed:** 2026-12-23
- **Details:** Update the plant-wide Sensors Matrix tab (WP_TAB_SENSORS) so operators can locate any specific sensor referenced in SCADA alarms directly by its canonical Sensor ID: replace the Location column in WP_SENSORS_GRID with the full canonical Sensor ID (e.g., TUR-004-OIL-LVL, GEN-001-DSL-HRS, SUB-001-XFMR-OIL) while retaining the existing Location cascading filter dropdown, and extend the Sensor Matrix search filter so operators can search directly by full or partial Sensor ID in addition to sensor name and category.
- **Technical Notes:** Files: `src/ui/MainWindow.xaml` (`WP_SCADA_SENSORS_GRID` column replaced `Location` with full canonical `Sensor ID` bound to `SensorId`, `Width="165"`, updated `[WP-TAB-SENSORS]` & `[WP-SENSOR-COL-ID]` debug tags while retaining `WP_SENSORS_LOC_FILTER`), `src/ui/ViewModels/ScadaMainViewModel.FiltersAndViews.cs` (existing `SensorId` row binding and case-insensitive search predicate verified), and `tests/WindPark.UI.Tests/SensorMatrixCascadingFiltersTests.cs` (added full/partial `SensorId` search + `MainWindow` column/filter regression tests). Verified via Release build (`0 warnings, 0 errors`), `WindPark.UI.Tests` (`165/165`), `WindPark.Tests` (`329/329`), and `validate.py`.

### ✅ `[BL-131]` Rename Construction 'Ready Only' Filter to Buildable Label, Default Checked, Align Catalog Row Layout & Update Help Mock-Up

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />You guys have got to be kidding me—I want the Construction catalog filter to tell me straight up which projects I can actually afford and build right now, <b>BUT</b> labeling the checkbox <code>Ready Only</code> looks way too much like <code>Read Only</code> and leaves the catalog cluttered with stuff I can't even touch, <b>THEREFORE</b> rename it to an unmistakable buildable label, check it by default, align the catalog row layouts, and sync the help mock-up—clarity is non-negotiable!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Low
- **Completed:** 2026-12-23
- **Details:** Improve the clarity, default state, and layout parity of the construction catalog buildable-project filter across the Construction screens and help documentation:
  - **Rename Filter Checkbox:** Both `NewProjectWalkthroughWindow` and `ProjectCatalogBrowserWindow` currently label the filter checkbox `Ready Only`, which is easily misread as `Read Only` and does not clearly express its purpose. Rename it to a clear, unambiguous label meaning projects the player can currently build (sufficient funds, available slot/tier, prerequisites met; e.g., `Buildable Only`).
  - **Default Checked (`true`):** Ensure the buildable filter checkbox defaults to **checked** on both the New Project Walkthrough and Browse Project Catalog screens (while still handling deep-link openings for a specific unavailable/locked upgrade cleanly so the target item remains inspectable).
  - **Single-Row Filter & Tab Layout on Browse Project Screen:** On `ProjectCatalogBrowserWindow`, move the search box (with clear button) and the renamed buildable filter checkbox onto the same horizontal row as the category filter chips/tabs, matching the compact layout on `NewProjectWalkthroughWindow`.
  - **Update Help Mock-Up:** Update the interactive construction help guide mock-up (`docs/help/construction-projects-guide.html`) to reflect the renamed checkbox, default-checked behavior, and single-row catalog browser header layout.
- **Technical Notes:** Renamed Ready Only checkbox to Build Ready and defaulted BuildReadyOnly=true in NewProjectWalkthroughViewModel (auto-unchecking on deep-link to unavailable items), aligned ProjectCatalogBrowserWindow.xaml so Build Ready + search + clear button share the category-chip row matching NewProjectWalkthroughWindow.xaml, and updated docs/help/construction-projects-guide.html mock-up to match. Verified via Bl100ConstructionUiTests and 96-DPI PNG visual inspection.

### ✅ `[BL-146]` Refactor Fleet Policies & Blade Pitch Manager Console (GlobalFeatheringWindow UX, Layout & Walkthrough Parity)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Look at this mess—I want to boss around my fleet's blade pitch, yaw steer profiles, and operating policies like a true executive, <b>BUT</b> <code>GlobalFeatheringWindow</code> stacks four huge sections into one endless scrolling sheet that makes my wrist hurt just looking at it, <b>THEREFORE</b> refactor the console into a clean, logically grouped operator layout with full walkthrough parity—I am a plant director, not a scroll-wheel intern!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Completed:** 2026-12-27
- **Details:** - Refactor the **Fleet Policies & Blade Pitch Manager** (`GlobalFeatheringWindow`) from its current single long scrolling sheet — which stacks Consolidated Operating/Environmental Policies, Saved Blade Pitch & Yaw Steer Profiles, Fleet Supervisory Commands, and the Per-Turbine Matrix vertically — into a cleaner, more intuitive layout and operator workflow (e.g., organized tabs or clearly grouped panels with coherent top-to-bottom hierarchy; exact layout and scope to be mocked up and finalized during `/plan`).
  - Review and streamline policy controls (blade heaters, ice-throw exclusion, nacelle HVAC/active cooling, wildlife curtailment, shadow flicker), saved pitch/yaw profile management, fleet supervisory commands, and per-turbine override rows so operators can scan fleet posture and issue coordinated changes cleanly at up to 48-turbine scale.
  - Align the `fleet-policies` interactive walkthrough (`UiWalkthroughCatalog.cs`) with the refactored layout and visual top-to-bottom order (fixing the current mismatched order where `UiWalkthroughCatalog.cs` spotlights `WP_GFEATH_SUPERVISORY_CARD` -> `WP_GFEATH_POLICIES_CARD` -> `WP_GFEATH_PROFILES_CARD` while XAML orders them `POLICIES` -> `PROFILES` -> `SUPERVISORY`), coordinated with `BL-083` and `BL-145` (unified control lockouts).
- **Technical Notes:** - **Files:** `src/ui/GlobalFeatheringWindow.xaml`, `src/ui/GlobalFeatheringWindow.xaml.cs`, `src/ui/ViewModels/GlobalFeatheringViewModel.cs` (~1,600 lines — candidate for clean `partial class` split if needed), `src/ui/Helpers/UiWalkthroughCatalog.cs` (`FleetPoliciesSurfaceId`), `src/ui/Helpers/TurbineSupervisoryEligibility.cs`, and `src/adapters/Presets/FeatheringProfileStore.cs`.
  - **Coordination & Constraints:** Preserve `[WP-GFEATH-*]` debug/walkthrough naming (or update `UiWalkthroughCatalog.cs` and UI tests in lockstep), follow WPF SCADA UI style standards (exception-only borders, unified DataGrid/table standards, `ACTION_BTN` states, `DialogSizeMemory`), and keep supervisory lockout parity with `BL-145` and `TurbineDetailViewModel`.
  - **Verification:** Add/update WPF UI tests in `tests/WindPark.UI.Tests/` covering refactored layout bindings, saved profile recall/save/delete, fleet supervisory preview & dispatch, and `fleet-policies` walkthrough target parity.
  - **Performance Note (BL-141 Baseline):** Ensure the 48-turbine row matrix uses virtualized rendering (`VirtualizingStackPanel` / `DataGrid`) to eliminate the `7.1 ms/s` unvirtualized window-open spike observed under stress churn.

  **Superseded (2026-12-27):** Superseded by `BL-160` (Dedicated Plant Policies Console, Economic Curtailment Retirement & Acoustic/Local-Mode Harmonization) and `BL-161` (Fleet Control Groups, Program Trigger Scheduler & Fleet Command Override). Archived without implementation to avoid refactoring `GlobalFeatheringWindow` twice.

### ✅ `[BL-130]` Nevada Greenfield First Substation (Tier 1) Build-Out Audit, Bug Fixes & Regression Tests

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Alright, desert ops—when I start a greenfield empire in Nevada from <code>SubstationTier = 0</code>, building my very first Tier 1 substation (<code>SUB-001</code>) should feel smooth and triumphant, <b>BUT</b> players run straight into confusing dead-ends, silent completions, and switchyard <code>Unknown Asset</code> errors before commissioning, <b>THEREFORE</b> audit and fix every step of the Tier 0-to-Tier 1 build-out and lock it down with automated regression tests—nobody embarrasses my Mojave launch!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Medium
- **Completed:** 2026-12-23
- **Details:** Walk through, fix, playtest, and lock down with automated regression tests every step of the greenfield first substation (`Tier 0 -> Tier 1`) build-out on Nevada (`nevada-mojave-desert`):
  - **End-to-End First Substation Workflow Review:** Trace every step a player must follow from fresh Nevada start (`SubstationTier = 0`) to commissioning the Tier 1 substation (`SUB-001`), eliminating confusing dead-ends and silent/sudden completions.
  - **Fix Switchyard `Unknown Asset` Error Before Commissioning:** When attempting to operate or open a substation breaker before Tier 1 is built, the console currently reports an unknown asset error because `ElectricalAssets` is empty at `SubstationTier <= 0`. Gate/hide or clearly message pre-commissioning switchyard controls so players are never led into invalid breaker commands.
  - **Work Order Visibility, Progress & Crew/Contractor Clarity:** Investigate why initiating the first substation construction project does not clearly appear as an actionable work order, why nothing visibly seems to happen (with no clear crew/contractor assignment feedback), and why Tier 1 then completes unexpectedly/suddenly (currently a 5-tick stub with `RequiresFullSubstationLoto = false`). Ensure the construction project shows up cleanly in both Work Orders and Active Construction with clear status, contractor/crew role messaging, realistic build duration, and unambiguous commissioning completion feedback.
  - **Live Playtest & Regression Test Suite:** Playtest the full greenfield Nevada Tier 0 -> Tier 1 flow end-to-end and add deterministic headless integration tests plus UI tests to keep greenfield build-out working permanently.
- **Technical Notes:** Implemented realistic tier-scaled substation durations via ExpansionPricingPolicy.GetSubstationUpgradeDurationTicks (360/480/600/720 min) stepped by stepMinutes; fixed greenfield Tier 0->1 work orders and SyncCapitalExpansionWorkOrders to progress cleanly across 2 no-LOTO contractor phases (EXT-HV, no false Awaiting SUB-001 LOTO text) with accurate progress/ETA in FarmExpansionViewModel and Step 3 ticket preview in NewProjectWalkthroughViewModel; removed phantom CreateDefaultElectricalAssets() fallback at Tier 0 in BessGridControlViewModel and added empty-state guidance + aux-control gating in BessGridControlWindow.xaml; updated Nevada map narrative in docs/catalog/maps/nevada-mojave-desert.md and regenerated data/maps/nevada-mojave-desert.json. Verified via headless integration and UI visual tests.

### ✅ `[BL-129]` Unify Card & Panel Header Title Styling Across SCADA Consoles (Grey vs. Teal Consistency)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Do my eyes deceive me—my SCADA consoles are supposed to look like a million-dollar industrial control room, <b>BUT</b> half the card titles are grey (<code>OPERATIONAL LOG</code>, <code>SCADA ALARMS</code>) while the other half are teal (<code>WORK ORDERS</code>, <code>SWITCHYARD</code>) like nobody could pick a paint color, <b>THEREFORE</b> unify card and panel header title styling across every console into one consistent standard—respect my aesthetic authority!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Low
- **Completed:** 2026-12-23
- **Details:** Standardize section/card header title styling across all WindPark SCADA consoles so card headers have one unified visual appearance instead of mixing grey and teal text:
  - **Observed Inconsistency:** Card and panel titles currently alternate inconsistently between grey (`ScadaMutedBrush`) and teal (`ScadaNominalBrush`)—for example, `OPERATIONAL LOG` and `SCADA ALARMS` (and Dispatch cards) use grey text while `OPERATOR WATCHLIST`, `WORK ORDERS`, `PLANT-WIDE OPERATIONS`, and `SWITCHYARD` use teal text.
  - **Unified Convention:** Select one canonical card/panel header appearance (color token, font size, weight, and casing) while keeping small KPI metric micro-labels visually distinct, document the rule in the UI style guide, and apply it consistently across all main-console tabs, side cards, and modal operational consoles.
- **Technical Notes:** Added shared ScadaCardHeaderTextStyle (Teal #2DD4BF, Bold, ALL CAPS) in src/ui/Theme/ScadaTheme.xaml, documented the canonical rule in the UI style guide, and standardized primary card/panel titles across MainWindow.xaml, BessGridControlWindow.xaml, WorkTicketView.xaml, GlobalFeatheringWindow.xaml, PlantDashboardsWindow.xaml, SensorDetailWindow.xaml, TurbineDetailWindow.xaml, LinkWorkOrderDialog.xaml, NewProjectWalkthroughWindow.xaml, and ProjectCatalogBrowserWindow.xaml while preserving muted grey KPI/field micro-labels. Visually verified with 96-DPI PNG captures and automated tests.

### ✅ `[BL-128]` Fix NewProjectWalkthroughWindow 'Next Step' Button Stuck Disabled on Substation Tier Expansion & Filter Toggle

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Are you serious right now—I have the cash and I'm trying to build a <b>Substation Sequential Tier Expansion</b> in <code>NewProjectWalkthroughWindow</code>, <b>BUT</b> <code>Next Step →</code> stays stubbornly greyed out even if I uncheck the filter, forcing me to click another row and click back like some cheesy cheat code, <b>THEREFORE</b> fix the Step 1 selection and filter-refresh state so <code>Next Step →</code> enables properly the very first time—let me spend my money!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Low
- **Completed:** 2026-12-23
- **Details:** Fix the `NewProjectWalkthroughWindow` Step 1 selection and filter-refresh bug where the `Next Step ->` button stays incorrectly disabled (greyed out) on **Substation Sequential Tier Expansion**:
  - **Observed Repro:** On the New Project screen, selecting Substation Sequential Tier Expansion while the buildable/ready filter checkbox is enabled leaves `Next Step ->` disabled. Unchecking the filter checkbox still does not re-enable `Next Step ->`. Only clicking a different project row and then clicking Substation Sequential Tier Expansion again causes `Next Step ->` to become enabled.
  - **Expected Behavior:** Selecting any orderable project—and toggling the buildable filter checkbox, category chips, or search text—immediately re-evaluates `CanAdvance`, Step 2 options, and footer status without requiring the player to click away and back.
- **Technical Notes:** Fixed NewProjectWalkthroughViewModel.RebuildStep1Rows() with a _rebuildingRows guard so clearing Step1Rows no longer thrashes SelectedRow=null without re-evaluating CanAdvance; always clears stale selection when filtered out and calls RebuildStep2Options() + EvaluateStepAndRefreshTicket() + NotifySelectedItemBindings(). Verified via Bl128_Bl131_NevadaWalkthrough_BuildReadyDefaultChecked_NextStepUpdatesOnFilterToggle_AndCatalogParity in tests/WindPark.UI.Tests/Bl100ConstructionUiTests.cs.

### ✅ `[BL-126]` Missing Physical Tier-4 Sensors Audit & 1:1 Alarm Hardware Parity (HVAC, Damper, Ice, Yaw, POI Voltage & Diesel OEM)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Hey, no cutting corners—every single equipment alarm in my plant needs a real, dedicated Tier-4 physical sensor behind it, <b>BUT</b> our audit caught alarms like <code>HVAC-401</code> and <code>HVAC-402</code> freeloading on unrelated runtime-hour or filter-dP counters instead of real hardware contacts, <b>THEREFORE</b> add the missing single-value physical sensors (<code>TUR-XXX-HVAC-RUN</code>, <code>TUR-XXX-DAMP-POS</code>, plus ice, yaw, POI voltage, and diesel OEM parity) so every alarm maps 1:1 to observable hardware—zero fake telemetry in <i>my</i> plant!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** High
- **Completed:** 2026-12-23
- **Details:** Add missing real single-value Tier-4 physical sensors uncovered during the BL-093 alarm audit so every equipment-triggered SCADA alarm is backed 1:1 by an actual observable sensor in SensorCatalog (zero alerts piggybacking on unrelated runtime-hour or filter-dP counters): (1) TUR-XXX-HVAC-RUN (Nacelle HVAC Chiller Run/Status Contact on active-HVAC turbines) backing HVAC-401; (2) TUR-XXX-DAMP-POS (Nacelle Intake Louver Damper Position Feedback Switch) backing HVAC-402 instead of TUR-XXX-AIR-FILT; (3) Wire HTR-401 strictly to existing TUR-XXX-HEAT-RLY (Blade Heater Relay) in SensorOemAlertCatalog instead of runtime hours TUR-XXX-HTR-HRS; (4) TUR-XXX-ICE-DET (Turbine Blade Ice Accretion Detector) backing ICE-201/ICE-401; (5) TUR-XXX-YAW-ERR (Nacelle Yaw Heading Error Sensor) backing YAW-405 instead of tower vibration TUR-XXX-TWR-VIB, plus verify precursor YAW-205 low yaw backup battery alert fires before YAW-405; (6) Wire OEM catalog 1:1 mappings for single-sensor splits uncovered in BL-093 (TUR-XXX-STAT-RTD vs TUR-XXX-CONV-TMP for THERM-201/401 vs CONV-201/401, TUR-XXX-PITCH-RESV vs TUR-XXX-PITCH-ASYM for PITCH-401, TUR-XXX-OIL-TEMP for GBX-204, GEN-001-AUX-DSL / GEN-001-BATT-V / GEN-001-DSL-HRS for AUX-401/402/404); (7) SUB-001-POI-KV (138 kV POI Bus Voltage p.u. Sensor) backing reactive voltage alert GRID-210; (8) SUB-001-AUX-BUSV (Station Auxiliary Bus Voltage Sensor) backing AUX-403 station blackout.
- **Technical Notes:** Implemented alongside BL-093 Phase 3 under the strict 4-tier OT/SCADA single-value sensor invariant (preserving the BL-116 invariant that `GEN-001-BATT-V` carries 0 predefined OEM alerts so idle starter-battery decay stays silent until `USR-*` or failed crank `AUX-402`). Added 6 new Tier-4 physical sensors (`{uid}-HVAC-RUN`, `{uid}-DAMP-POS`, `{uid}-ICE-DET`, `{uid}-YAW-ERR`, `SUB-001-POI-KV`, `SUB-001-AUX-BUSV`), wired `HTR-401` to existing `{uid}-HEAT-RLY`, and completed 1:1 single-sensor OEM splits (`GBX-204`, `THERM-201/401`, `CONV-201/401`, `PITCH-201/401/402`, `ROTOR-501`, `ICE-201/401`, `XFMR-401/402`, `GRID-210`, `AUX-401/403/404`). Touched: `src/contracts/Domains/SensorCatalog.Turbine.cs`, `src/contracts/Domains/SensorCatalog.PlantAndSite.cs`, `src/contracts/Domains/SensorOemAlertCatalog.cs`, `src/adapters/SnapshotProjector/ScadaSensorStatusBuilder.Turbine.cs`, `src/adapters/SnapshotProjector/ScadaSensorStatusBuilder.PlantAndSite.cs`, `src/adapters/Session/SensorAlertHistoryStore.cs`, `src/engines/turbine-subsystems/*`, `src/engines/plant-bess-grid/*`, and verified via `tests/ScadaAlarmGovernanceAndCompletionTests.cs` + full OT/SCADA audit suite.

### ✅ `[BL-093]` Sensor-Triggered SCADA Alarms Mock-up, Contextual Audit & Unified Alarm Card Taxonomy (`Short` / `Long` / `Info`)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Time to get organized, guys—I want every SCADA alarm in WindPark to look sharp, read like crisp factual telemetry, and follow one rock-solid severity hierarchy, <b>BUT</b> alarms across our screens are scattered across mismatched styles and inconsistent wording, <b>THEREFORE</b> lock in the unified severity palette, audit every player-facing alarm for strict technical copy, and consolidate every alarm surface onto three canonical reusable <code>Short</code> / <code>Long</code> / <code>Info</code> cards—if an alarm goes off, it better look professional!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Completed:** 2026-12-23
- **Details:** Establish a durable, locked SCADA alarm card design specification, audit every player-facing SCADA alarm across WindPark for strictly factual Technical copy, and unify **every** alarm display surface in-place around three canonical reusable cards:

  - **Phase 1 (LOCKED): Durable Page 1 Design Reference (`docs/ui/scada-alarm-cards-mockup.html`, Rev 3 Final Locked Spec):**
    - **Severity Palette (`1A: Unified Red`):** Five visual tiers (`EMERGENCY`/`CRITICAL` Red, `WARNING` Amber, `ADVISORY` Teal, `INFO` Sky Blue, `LOTO` Grey) with unread 2px bold outline to dimmed 1px read transitions, driven cleanly by `(Severity, IsLoto)` in a single canonical `ScadaAlarmPalette` (zero legacy prefix overrides).
    - **`Short` Card (`S2: 1-Line + Asset`, `WP_ALARMS_LIST`, `264px` rail):** 3-column tabular `Consolas 10.5px` row (`D## HH:MM` | Tier-2 Asset ID centered | Alarm Code).
    - **Timestamp Format (`T2`):** `D01 02:22` on `Short` cards; `Day 01 02:22` on `Long` and `Info` cards.
    - **`Long` Card (`L2 + H1: Slim Accent, Compact 4-Field Header`, All History & Unit Feeds):** `4px` solid severity left stripe on `#1A2430` card, inline code pill + severity + Tier-2 Asset + **Source** (real Tier-4 Sensor ID, Work Order ID `WO-XXXX`, `CMD: <COMMAND>`, or non-sensor source) + `Day ## HH:MM` above the concise factual summary (Tier-3 Controller lives in `Info` and `SensorDetail` so `Long` stays single-line at `640px` min width).
    - **Host Action-Slot Policy (`Option A: Read-Only` on `TurbineDetail`):** `MainWindow` Alarms History = `Set Active` button; `SensorDetailWindow` Alerts History = Read-Only; `TurbineDetailWindow` Active Unit Alarms = Read-Only.
    - **`Info` Card (`I2: 4-Tier Grid`, `WP_ALARM_DETAIL_CARD`, `246px` drawer):** Severity-tinted header band (`Code` + `Severity` + `✕`), aligned 2-column recessed spec grid (`TIME`, `ASSET`, `TIER-3`, `SOURCE`, `READING`), factual summary box, and full-width `Acknowledge This Alarm` button.
    - **Power-User Entity Shortcuts (`Option P1`, Zero Extra Buttons):** Any real SCADA entity token rendered in `Long (L2 + H1)` or `Info (I2)` that has a matching standard WPF console is quietly clickable (hand cursor + subtle hover underline, matching clickable `WO-*` tags in `CrewResourceStatusWindow`):
      - **Tier-2 Asset (`ASSET`):** `TUR-XXX` opens `TurbineDetailWindow`; `SUB-001` / `BES-001` / `BES-1XX` / `FDR-XXX` / `GEN-001` opens `BessGridControlWindow`. Non-console locations (`SITE`, `PLANT`, `OPS`, `FNC-*`, `GAT-*`, `ADM-*`, `MET-*`, `CLV-*`) remain plain text.
      - **Tier-3 Controller (`TIER-3` in `Info I2`):** Any tracked controller (`TUR-XXX-IO-DRVT`, `SUB-001-RTU-XFMR`, `FNC-001-PIDS-PNL`, etc.) opens `MainWindow` Sensors Matrix (`WP_TAB_SENSORS`) filtered to that controller's child sensors.
      - **Tier-4 Sensor (`SOURCE` in `Long` & `Info`):** Any verified real Sensor ID opens the standard `SensorDetailWindow` directly.
      - **Work Order (`SOURCE` in `Long` & `Info`):** Any field-crew test, inspection, maintenance, security patrol, safety sweep, logistics, upgrade, or dispatch alarm uses its canonical Work Order ID (`WO-XXXX`) in the `SOURCE` slot (replacing generic labels like `"Field Crew Test"`, `"Field Crew Maintenance"`, or `"Site Security Patrol"`), and clicking `WO-XXXX` opens the standard `WorkOrderDetailWindow` directly. Phase 3 MUST populate `workOrderId` metadata on every work-order-backed `EventEnvelope`. Non-console/command sources (`CMD: UNIT EMERGENCY`, `Plant Power Controller`) remain plain non-clickable text.
  - **Locked Copy, Immersion & `Info` Card Invariants:**
    - **Strictly Factual Technical Voice, Single-Sensor Honesty, Zero Self-Redundancy & Concrete Objects:** Alarms state only the observed condition, measured reading, threshold, or system state from the actual triggering sensor, work order, or command. Strip redundant target Asset IDs, self-referencing Sensor IDs, redundant `(WO-XXXX)` tags, and `(command ...)` tags from description bodies because `Asset` and `Source` already live in their structured metadata slots on `Long (L2 + H1)` and `Info (I2)` (keep secondary Asset IDs and Sensor IDs in the body *only* when referring to a different object, e.g., `GEAR-105` from `WO-0018` clearing `TUR-004-OIL-DEBRIS`). Never direct the operator, never suggest outcomes/consequences, never attribute unverified causes on sensor alarms, and never bundle two distinct physical sensors into one alarm (`GEAR-501`, `GBX-204`, `PITCH-201/401`, `THERM-201/401`, `XFMR-401`, `SEC-406`). Every service/reset action MUST explicitly name the real Tier-4 sensor or fault object being reset (`TUR-004-OIL-DEBRIS`, `BES-101-CELL-HLTH`, `TUR-004-HTR-HRS`, `GEN-001-DSL-HRS`) with zero synthetic post-reset readings. Zero em-dashes; consistent `yaw cable twist` (no hyphen); zero Chaos or engine-internal leaks.
    - **Unintended Power-Output Change = `CRITICAL` Rule:** Any unintentional (non-operator-initiated) turbine shutdown or event that alters power output to the grid MUST be `CRITICAL` (promoted `YAW-301`, `TUR-205`, `LPS-201`, `PWR-206`, `WIND-105`, `GRID-206`, `GRID-207`, `GRID-208`).
    - **Explicit Breaker Isolation, Interlock Wording & Paired In-Progress Completion Alerts:** Never use vague `"Unit locked out"`, `"locked offline"`, or ambiguous `"latched"`, and never mix `"breaker trip"` + `"breaker opened"` in one phrase. Standardize on **`"Breaker automatically opened to isolate unit."`** (`"POI breaker automatically opened to isolate substation."` / `"Feeder breaker automatically opened to isolate feeder."`) and **`"<Name> interlock engaged; remote restart disabled."`**. Every `"in progress"` / `"initiated"` alert MUST have a paired completion `INFO` alert (Phase 3 adds `TUR-104` for automated protective shutdown complete and `TUR-105` for grid resync complete).
    - **Companion Backlog Items Spawned by Audit:** `BL-124` (**Critical**, Sensor Matrix full Sensor ID column & ID search), `BL-125` (**High**, fix `YAW-401`/`YAW-103` instantaneous 1-tick untwist spin-down bug), and `BL-126` (**High**, add missing physical Tier-4 sensors `TUR-XXX-HVAC-RUN`, `TUR-XXX-DAMP-POS`, `TUR-XXX-ICE-DET`, `TUR-XXX-YAW-ERR`, `SUB-001-POI-KV`, `SUB-001-AUX-BUSV`, wire `HTR-401` to existing `TUR-XXX-HEAT-RLY`, and verify precursor `YAW-205` fires prior to `YAW-405`).
    - **Exhaustive Approved Imperative Exceptions:** Only `FIRE-901`/`FIRE-902`/substation/BESS fire (Fire/911), `BESS-401` H2 off-gas (Fire/911), `EMS-901`/`SAR-901` (EMS/USCG 911), `EMERG-400`/`PLANT EMERGENCY` (30-min hold, 7-area inspection, `SYS ARM`), and `UNIT EMERGENCY` (`"SYS ARM required."`) may use imperative phrasing. **Physical intrusions (`SEC-401..418`) MUST remain strictly factual** (the operator decides whether an intrusion is a threat or benign).
    - **Zero Navigation Buttons on `Info` Card:** Remove `Inspect Impacted Unit` and add no navigation buttons (trust the operator knows the console; subtle Option P1 clickable Asset, Tier-3 Controller, Tier-4 Sensor, and Work Order `WO-XXXX` tokens are the sole power-user shortcuts).
    - **Debug-Gated Engine Internals:** Hide raw engine/event-bus fields (`SourceEngine / EventType`, raw `MetadataDisplay`) during normal gameplay; render them only when `-debug-ui` is active.
  - **Phase 2 (COMPLETE — Rev 7 Final Implemented): Linked Exhaustive Long-Form Audit (`docs/ui/scada-alarm-audit.html`):** Synced to the live shipped codebase with **307 alarm entries** (all original codes plus live `TUR-104`, `TUR-105`, `CONV-201`, `CONV-401`, `PITCH-402`, `XFMR-402`, collision renumberings `GRID-210`, `SEC-309`, `SEC-429`, `EMERG-400`/`SEC-902` `EMERGENCY` promotions, and 8 unintended power-output `CRITICAL` promotions), 100% verified real `SensorCatalog` / `ControllerModuleCatalog` IDs (0 `[BL-126]` placeholders remaining), unified Sky Blue (`#93C5FD`) Option P1 links for Sensors and Work Orders, and zero em-dashes.
  - **Phase 3 (COMPLETE): Zero-Divergence In-Place Surface Unification:** Unified all 6 WPF alarm surfaces (`MainWindow` `Short S2` rail, `Info I2` drawer with Option P1 navigation & `-debug-ui`-gated internals, `MainWindow` Alarms History `Long L2 + H1`, `SensorDetailWindow` Alerts History Read-Only `Long L2 + H1`, `TurbineDetailWindow` Active Unit Alarms Read-Only `Long L2 + H1`, `AlertsManagementWindow` `USR-*`, and unit alarm pills), aligned engine copy/severities/metadata/completion pairs (`TUR-104`, `TUR-105`), and verified all 7 visual captures with `WpfVisualCaptureHelper` + `AssertDarkScadaSurface`.
- **Technical Notes:** - **Durable Design Reference & Companion Audit:**
    - Page 1 (LOCKED durable reference): `docs/ui/scada-alarm-cards-mockup.html` (linked from `docs/ui/scada-design-system.md` and `CODEBASE_MAP.md`, reusable in operator help docs).
    - Page 2 (Rev 7 Final Implemented): `docs/ui/scada-alarm-audit.html` (exhaustive 307-entry Long-form audit synced to shipped engines and catalogs, linked bidirectionally with Page 1).
  - **Shipped UI & Engine Files:** `src/ui/Theme/ScadaAlarmPalette.cs`, `src/ui/ViewModels/ScadaAlarmPresentation.cs`, `src/ui/Controls/ScadaAlarmLongCard.xaml(.cs)`, `src/ui/MainWindow.xaml(.cs)`, `src/ui/SensorDetailWindow.xaml(.cs)`, `src/ui/TurbineDetailWindow.xaml(.cs)`, `src/ui/AlertsManagementWindow.xaml(.cs)`, `src/adapters/Session/SensorAlertHistoryStore.cs`, `src/adapters/Session/UserSensorAlarmStore.cs`, `src/engines/turbine-subsystems/*`, `src/engines/plant-bess-grid/*`, `src/engines/weather-site/*`, `src/core/Supervision/SubsystemSupervisor.cs`.
  - **Verification:** `tests/ScadaAlarmGovernanceAndCompletionTests.cs`, `tests/WindPark.UI.Tests/ScadaAlarmCardsVisualTests.cs` (7 dark-SCADA visual captures verified), full `WindPark.Tests` + `WindPark.UI.Tests` Release pass, and `uv run tools/schema-validator/validate.py`.

### ✅ `[BL-123]` Plant & Grid Mimic 30 FPS Animation Engine Optimization & True Sustained-Speed Stress-Test Mode

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Unbelievable, people—my Plant &amp; Grid Mimic should glide at a buttery 30 FPS and let me benchmark true high-speed load without excuses, <b>BUT</b> the animation feels sluggish even at 1x speed and <code>--stress-test</code> chickens out by auto-slowing back to 1x whenever an alarm pops, <b>THEREFORE</b> optimize the 30 FPS mimic animation engine and add an opt-in stress-test flag that holds full speed through alerts so our benchmarks measure real sustained load—no slow-motion cop-outs!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Medium
- **Completed:** 2026-12-22
- **Details:** Eliminate 30 FPS Mimic animation sluggishness observed even at 1x speed and make `--stress-test` hold its requested speed without auto-slowing to 1x on warning/critical alarms so before-vs-after benchmarks measure true sustained load:
  - **True Sustained-Speed Stress Testing (Measurement First):** Add an opt-in `disableAutoSlowdownOnAlert` flag to `SimulationSessionHost` enabled only in `--stress-test` mode (normal gameplay safety auto-slowdown unchanged), plus an optional dev-only `--stress-mimic` flag to launch `--stress-test` directly onto the Plant & Grid Mimic tab for reproducible 1x and sustained 100x Mimic before/after profiling.
  - **Zero-Layout 30 FPS Mimic Animation Engine (`PlantGridDiagramRenderer`):**
    - Replace `Canvas.SetLeft`/`Canvas.SetTop` on moving energy pips with zero-layout `TranslateTransform` updates so 30 FPS animation ticks trigger zero `Canvas.ArrangeOverride` / `ContextLayoutManager` layout passes across the 600+ mimic children.
    - Split `_logicalRoot` into a cached `staticLayer` (`BitmapCache` for cards, borders, DirectWrite text labels, towers, hubs, switches, inactive tracks) and a lean `animLayer` (only moving rotors, pips, dashes, and halos).
    - Replace each turbine's 4-element rotor (`Canvas` + 3 `Line`s = 192 visuals on 48 turbines) with a single frozen `StreamGeometry` `Path` + `RotateTransform` (48 visuals total).
    - Evaluate `StrokeDashOffset` (`Pen.UpdateResource`) overhead on the before/after 1x & 100x Mimic profiles and optimize if still measurable.
- **Technical Notes:** Sequenced measurement-first delivery:
  1. **Stress-Test Speed Lock:** `src/adapters/Session/SimulationSessionHost.cs` (`disableAutoSlowdownOnAlert: false` default parameter, guarding `slowedTo1x` in `StepOnceAsync` & `SubmitCommand`), `src/adapters/Session/LaunchOptions.cs` (`StressTestOpenMimic` via `--stress-mimic`), `src/app/App.xaml.cs` (`StartInteractiveStressTest`), and `src/ui/MainWindow.xaml.cs` (public helper to select Plant & Grid Mimic tab).
  2. **BEFORE Baseline Capture:** Capture live 1x Mimic-open AND true sustained 100x Mimic-open profiles (`dotnet-counters` + `dotnet-trace` + `StressTestProfiler` `uiFrameMs` p50/p95/p99) prior to editing `PlantGridDiagramRenderer.cs`.
  3. **Mimic Animation Optimization:** `src/ui/Rendering/PlantGridDiagramRenderer.cs` (`TranslateTransform` pips, `staticLayer` `BitmapCache` + `animLayer` separation, single-`Path` frozen `StreamGeometry` rotors, plus dash-offset optimization if needed).
  4. **AFTER Verification & Regression Tests (Completed):**
     - **1x Mimic-Open (48 turbines, 15s):** Alloc dropped from `3.97 MB/s` to `1.85 MB/s` (**-53%**), GC pause from `1.60 ms/s (22.4 ms max)` to **`0.00 ms/s`**, UI frame latency locked at `14.9–16.1 ms` (60 FPS vsync).
     - **True Sustained 100x Mimic-Open (48 turbines, ~8.7–8.9 ticks/sec sustained with `disableAutoSlowdownOnAlert: true`):**
       - Process CPU dropped from `0.46 avg / 1.02 max` cores to **`0.34 avg / 0.88 max` cores (-26%)**.
       - Allocation rate dropped from `138.3 MB/s avg (152.4 max)` to **`80.7 MB/s avg (103.2 max)` (-42%)**.
       - GC pause dropped from `37.3 ms/s avg (43.5 max)` to **`19.4 ms/s avg (26.5 max)` (-48%)**.
       - UI-thread managed CPU dropped from `340.0 ms/s` to **`205.3 ms/s` (-40%)** (`DrawPlantDiagram` `44.0 → 19.2 ms/s` **-56%**, `ApplySnapshot` `113.7 → 54.7 ms/s` **-52%**).
     - Also eliminated duplicate `DrawPlantDiagram()` firing inside `MainWindow.OnViewModelPropertyChanged`, deferred hidden `Sensors` tab 2,638-row refreshes in `ScadaMainViewModel` when `WP_TAB_SENSORS` is inactive, and cached capability-specific turbine sensor templates in `SensorCatalog.Turbine.cs`.
     - Added unit/UI regression tests in `PerfOptimizationQuickWinsTests.cs` (`disableAutoSlowdownOnAlert` & `--stress-mimic`) and `UiSnapshotCoalescerAndMimicPerfTests.cs` (`BitmapCache` static layer, zero-layout `TranslateTransform` pips, and 250 ms high-speed numeric rebuild coalescing with immediate structural/blackout rebuilds).

### ✅ `[BL-122]` UI Responsiveness & Idle CPU Quick Wins: Snapshot Coalescing, Mimic Redraws, Sensor/Catalog Caching & Event-Driven Pacing

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Whoa, hold on—I want to command a 48-turbine fleet at 100x speed without turning my workstation into a space heater, <b>BUT</b> live profiling caught uncoalesced <code>SnapshotUpdated</code> storms causing 48x fleet-action freezes, sloppy idle polling, and an insane 1.57 GB/s GC allocation spike, <b>THEREFORE</b> coalesce UI snapshot refreshes, trim mimic redraws, cache sensor/catalog lookups, and switch to event-driven pacing—my CPU works for <i>me</i>, not the garbage collector!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Low
- **Completed:** 2026-12-22
- **Details:** Address the profiling-verified UI responsiveness, Mimic animation stutter, 1.57 GB/s GC allocation spike, and idle CPU polling hotspots identified by live `dotnet-trace`, `dotnet-counters`, and `dotnet-gcdump` testing on both normal gameplay and the 48-turbine 100x Mimic stress-test scenario:

  - **Coalesce `SnapshotUpdated` UI Refreshes Across All Windows (Eliminates 48x Fleet-Action Freeze):**
    - Replace uncoalesced `Dispatcher.BeginInvoke` / synchronous `SnapshotUpdated` fan-out in `MainWindow`, `PlantMimicWindow`, and open operational consoles with a shared race-free UI snapshot coalescer so rapid bursts (such as 48 per-turbine commands in `GlobalFeatheringViewModel.ExecuteFleetSupervisoryAction` or 100x ticks) collapse cleanly into a single UI refresh per frame using the latest `ScadaSnapshot`.
  - **Skip Hidden Map Tab Redraws & Redundant Mimic Visual-Tree Rebuilds:**
    - Guard `DrawSiteWakeMap()` and `DrawHistorianSparkline()` in `MainWindow.RedrawVisuals()` behind `WP_MAP_TAB_OVERVIEW.IsSelected` so the hidden 2D Site Wake Map and Historian canvases are never torn down and rebuilt while the Plant & Grid Mimic or Market Forecast tab is active.
    - Skip rebuilding the WPF visual tree in `PlantGridDiagramRenderer.Render(...)` when the projected `PlantGridMimicModel` and fluid logical width are unchanged, and ensure `DebugTag.ApplyToElement` has a fast no-op path when debug UI mode is disabled.
  - **Cache `ScadaSensorStatusBuilder.BuildAllSensors` Per Snapshot + O(1) Controller & Sensor Lookups:**
    - Cache `BuildAllSensors(snapshot)` per immutable `ScadaSnapshot` via `ConditionalWeakTable` so `SensorHistoryStore`, `UserSensorAlarmStore`, `ScadaMainViewModel.RefreshScadaSensors`, `ScadaMainViewModel.RefreshWatchlist`, `SensorDetailViewModel`, and helper queries share one built inventory per tick instead of rebuilding 2,600+ sensors repeatedly.
    - Index `snapshot.SystemHealth` into an O(1) dictionary once per build and cache/direct-resolve `ControllerModuleCatalog.ResolveByModuleId` (eliminating millions of linear `EqualsIgnoreCase` scans and ~125K temporary object allocations per build), plus avoid rebuilding default turbine sensor lists when `unit.Sensors` is already complete.
  - **Eliminate Synchronous Disk & Catalog Loading on UI Dialog Open:**
    - Cache `MapCatalogAdapter.LoadMapBundle` and `MapCatalogAdapter.DiscoverAvailableMaps` in memory (and index `UpgradeCatalog.Find` + warm-load catalogs during background session start) so opening `TurbineDetailWindow`, `FarmExpansionWindow`, `PlantMimicWindow`, and other consoles never re-reads JSON or scans all Chaos events/wrenches from disk on the UI thread.
  - **Replace 20 Hz Idle Polling in `SimulationSessionHost.RunLoopAsync` With an Event-Driven Wake Signal:**
    - Replace the continuous `await Task.Delay(50)` (`SleepSliceMs`) polling loop with a `SemaphoreSlim` wake signal triggered by `SetPaused`, `SetSpeedMultiplier`, and disposal so paused and 1x idle intervals generate zero ThreadPool/TimerQueue wakeups per second while preserving instantaneous speed/pause responsiveness.
- **Technical Notes:** Targeted, localized optimization pass (zero schema changes, zero engine physics changes, zero cross-engine imports):
  - **UI Snapshot Coalescing & Hidden Map Guards:** Add reusable `src/ui/Helpers/UiSnapshotCoalescer.cs`; wire into `MainWindow.xaml.cs`, `PlantMimicWindow.xaml.cs`, and secondary live consoles (`AlertsManagementWindow`, `BessGridControlWindow`, `CrewDetailWindow`, `CrewResourceStatusWindow`, `FarmExpansionWindow`, `FinancialReportWindow`, `GlobalFeatheringWindow`, `LogisticsStatusWindow`, `PlantDashboardsWindow`, `SensorDetailWindow`, `TurbineDetailWindow`, `WorkOrderDetailWindow`). Guard `DrawSiteWakeMap`/`DrawHistorianSparkline` on `WP_MAP_TAB_OVERVIEW.IsSelected`, add structural change detection in `PlantGridDiagramRenderer.Render`, and fast-path `DebugTag.ApplyToElement`.
  - **Sensor & Controller Indexing:** `src/adapters/SnapshotProjector/ScadaSensorStatusBuilder.cs` (core, `.Turbine.cs`, `.PlantAndSite.cs`), `src/contracts/Domains/SensorHealthContracts.cs` (`ControllerModuleCatalog`), and `src/contracts/Domains/SensorCatalog.PlantAndSite.cs` / `.Turbine.cs`.
  - **Catalog Caching:** `src/adapters/Catalog/MapCatalogAdapter.cs`, `src/contracts/Presets/UpgradeCatalog.cs`, and warm-up inside `src/app/App.xaml.cs` background session init.
  - **Event-Driven Pacing:** `src/adapters/Session/SimulationSessionHost.cs` (`_pacingSignal`, `RunLoopAsync`, `SetPaused`, `SetSpeedMultiplier`, `DisposeAsync`).
  - **Verification (Completed):**
    - Added `tests/Integration/PerfOptimizationQuickWinsTests.cs` (`BuildAllSensors` caching + O(1) controller `COMMS_LOSS` cascade, `MapCatalogAdapter`/`UpgradeCatalog` caching, `SimulationSessionHost` event-driven pacing wake-up) and `tests/WindPark.UI.Tests/UiSnapshotCoalescerAndMimicPerfTests.cs` (48-snapshot burst coalescing, cancel-on-close, and live 48-turbine `MainWindow` Mimic + Pop-Out `PlantMimicWindow` + 2,600-sensor 48-command fleet burst benchmark).
    - Live automated 48-turbine 100x before-vs-after profiling (`dotnet-counters` + `dotnet-trace`): allocation rate dropped from `78.4 MB/s avg (1,501 MB/s peak)` to `1.28 MB/s avg (10.8 MB/s peak)`, GC collections/sec from `0.56 avg (23/s peak)` to `0.02 avg (1/s peak)`, GC pause from `153.7 ms/s peak` to `21.3 ms/s peak`, Working Set from `309 MB avg` to `240 MB avg`, `BuildAllSensors` from `25.30 ms/s` to `1.30 ms/s`, `ApplyLiveControllerMetadata` from `11.80 ms/s` to `0.20 ms/s`, `RunLoopAsync` from `1.73 ms/s` to `0.06 ms/s`, and `DebugTag.ApplyToElement` (fixed O(N^2) dead-weakref scan) from `2.52 ms/s` to `0.00 ms/s`.
    - Automated 48-turbine Mimic + Pop-Out Mimic + 2,600-sensor 48-command fleet burst test completed in **30 ms** with **4.69 MB** total UI-thread allocation while confirming hidden `SiteWakeCanvas` stayed skipped.
    - Full Release `dotnet build WindPark.sln -c Release` (`0w/0e`), `dotnet test WindPark.sln --no-build -c Release` (`314/314` `WindPark.Tests` + `153/153` `WindPark.UI.Tests`), `validate.py`, `backlog.py validate`, and `7/7` backlog tests all passed.

### ✅ `[BL-117]` Backup Diesel Generator (GEN-001) Breaker & 2-Step Electrical LOTO Control for Upgrades and Major Overhauls

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Listen up, safety crew—I need to isolate and lock out my backup diesel generator (<code>GEN-001</code>) just like the substation and BESS before techs tear into major overhauls or upgrades, <b>BUT</b> right now <code>GEN-001</code> doesn't have its own explicit circuit breaker or 2-step Electrical LOTO controls in the switchyard flow, <b>THEREFORE</b> give <code>GEN-001</code> dedicated breaker Open/Close and Electrical LOTO Apply/Release controls with full <code>ACTION_BTN</code> feedback—I am <i>not</i> letting anyone get zapped on my backup generator!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Completed:** 2026-12-22
- **Details:** Add a dedicated **circuit breaker** and **2-step Electrical LOTO** control for the backup diesel generator (`GEN-001`) so operators can safely isolate and lock out the generator for construction projects and heavy repairs:
  - **Breaker & 2-Step LOTO Control:** Expose `GEN-001` alongside `SUB-001`, `BES-001`, and MV feeders (`FDR-001`/`FDR-002`) with explicit breaker Open/Close and Electrical LOTO Apply/Release controls and `ACTION_BTN` confirmation feedback.
  - **Construction Upgrade & Major Overhaul Work-Order Gating:** Enable work jobs targeting `GEN-001` to require `GEN-001` breaker open + Electrical LOTO, including:
    - **Construction Projects** such as `INF_BLACKSTART_DIESEL_UPG` (Prime-Rated Black-Start Diesel & 72h Bulk Fuel Tank), upgrading it from an un-gated stub to an enforced `GEN_LOTO` prerequisite.
    - **Major Overhaul / Heavy Repair Work Orders** when the diesel generator becomes damaged or exhausts its cumulative `DieselLifespanPct` (`BL-104`), restoring full generator lifespan and health once safely locked out and completed.
  - **Safety & Operational Interlocks:** Prevent the diesel generator from energizing the station auxiliary bus (manual start or blackout ATS transfer) while its breaker is open or LOTO is applied, and prevent applying Electrical LOTO while the diesel generator is actively running/energized.
- **Technical Notes:** Implemented dedicated GEN-001 Backup Diesel Generator tie breaker and 2-step Electrical LOTO control: added GEN_LOTO to UpgradeLotoGateKind (schemas/presets/upgrade-catalog.schema.json, schemas/domains/work-emergency.schema.json, UpgradeCatalog.cs) and upgraded INF_BLACKSTART_DIESEL_UPG to enforce GEN_LOTO; added GEN-001 location and LOTO-gated pw-diesel-gen-overhaul template to dispatch-catalog.json; added GEN-001 to default ElectricalAssets with legacy save backfill in PlantBessGridEngine and SaveGameMigrator; implemented safety interlocks blocking manual/ATS diesel start while GEN-001 open or LOTO'd (AUX-204), shutting down running diesel on GEN-001 breaker open, blocking LOTO while running (LOTO-202), and preserving GEN-001 during Plant Emergency Step 6; handled pw-diesel-gen-overhaul completion to restore DieselLifespanPct/Health/Battery and clear lockouts; updated Switchyard Console ordering/controls and Plant Mimic GEN-001 open/LOTO rendering. Verified: validate.py PASSED, 17/17 core integration/emergency tests + 19/19 UI mimic/switchyard tests PASSED.

### ✅ `[BL-116]` Backup Diesel Generator (GEN-001) Expanded Load-Coupled Sensors & Starting Battery Voltage Mechanics

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Check this out—when my backup diesel generator (<code>GEN-001</code>) is hauling heavy electrical load during a blackout, I want real telemetry showing how hard it's working, <b>BUT</b> it's missing load-coupled operating readings and starting battery voltage mechanics, <b>THEREFORE</b> add seven new single-value Tier-4 sensors—Watts Generated, Stator Winding Temp, Pad Vibration, Lube Oil Temp, Fuel Flow Rate, and starting battery voltage tracking—so I can actually see <code>GEN-001</code> sweat when it recharges my BESS!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Completed:** 2026-12-22
- **Details:** Expand the backup diesel generator (`GEN-001`) with **7 new single-value Tier-4 SCADA sensors** and realistic load-coupled telemetry plus starting battery voltage mechanics:
  - **Load-Coupled Operating Sensors:** Add **Watts Generated** (electrical power output), **Stator Winding Temperature**, **Pad Vibration**, **Lubricating Oil Temperature**, and **Fuel Flow Rate**. When the generator carries higher electrical load (such as recharging the BESS during a blackout), these sensors must update realistically with load and cool/return to baseline when unloaded or stopped.
  - **Engine RPM Sensor:** Add a dedicated **RPM** sensor that ramps during spool-up, holds stable rated synchronous speed when running normally, and reads zero when stopped.
  - **Starting Battery Voltage Sensor & Start-Failure Mechanic:** Add a **Starting Battery Voltage** sensor with realistic electrical lifecycle behavior:
    - Voltage **drops during cranking** whenever a generator start is attempted.
    - Voltage **climbs/recharges** via alternator/charger while the generator is running.
    - Voltage **slowly declines over time** while the generator sits idle.
    - **Low-Voltage Failure to Start:** Once starting battery voltage reaches low voltage (below the minimum cranking threshold), subsequent generator start attempts must fail to start.
    - **No SCADA Alarm for Battery Voltage:** Do **NOT** create any automatic OEM/SCADA alarm for starting battery voltage. Operators must proactively check the sensor (or set their own custom user sensor monitor / routine inspection) before a blackout.
- **Technical Notes:** Implemented 7 single-value Tier-4 GEN-001 sensors (GEN-001-PWR-KW, GEN-001-STAT-TEMP, GEN-001-PAD-VIB, GEN-001-OIL-TEMP, GEN-001-FUEL-FLOW, GEN-001-ENG-RPM, GEN-001-BATT-V) with load-coupled physics, starting battery crank/alternator/silent-idle-decay/fail-to-start lifecycle (zero OEM alarm on GEN-001-BATT-V), live diesel MW on PlantGridMimicModel (0.35 MW aux-only scaling to 1.50 MW when charging BESS), and Substation ATS 3-minute auto-retransfer/shutoff on stable grid restore while preserving manual operator diesel runs. Touched: schemas/domains/plant-bess-grid.schema.json, src/contracts/Domains/{DispatchContracts,DomainStates,SensorCatalog.PlantAndSite}.cs, src/adapters/SnapshotProjector/ScadaSensorStatusBuilder.PlantAndSite.cs, src/engines/plant-bess-grid/PlantBessGridEngine{.cs,.Diesel.cs,.TelemetryAndMarket.cs}, src/persistence/SaveGameMigrator.cs, src/ui/Rendering/PlantGridMimicModel.cs, src/ui/ViewModels/BessGridControlViewModel.cs, CODEBASE_MAP.md, tests/Integration/DieselExpandedSensorsAndAtsTests.cs, tests/WindPark.UI.Tests/PlantGridMimicTests.cs. Verified: validate.py PASSED, 63/63 sensor/diesel/audit/firewall tests + 12/12 UI mimic/filter tests PASSED.

### ✅ `[BL-115]` Refresh Sensor Matrix Tab (WP-TAB-SENSORS) Cascading Filters, Construction Refactor Parity & Clean Unit/Location Representation

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Come on now—filtering hundreds of sensors in <code>WP-TAB-SENSORS</code> should snap cleanly down to the exact component I care about, <b>BUT</b> static dropdowns keep showing irrelevant components and stale locations that don't match my selected Category or newly constructed gear, <b>THEREFORE</b> wire dynamic cascading filter dropdowns that narrow Locations and Components live, auto-reset invalid selections, and stay in lockstep with the 4-tier OT/SCADA schema—make these filters earn their keep!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Completed:** 2026-12-22
- **Details:** Refresh the sensor filtering functionality in the **Sensors** matrix tab (`WP-TAB-SENSORS`) so filter controls stay accurate, dynamic, and aligned with the core 4-tier OT/SCADA sensor schema:
  - **Dynamic Cascading Filter Dropdowns:** Update the available **Components** list dynamically based on the currently selected **Category** and **Location / Unit** (and narrow **Location / Unit** based on **Category**), automatically resetting invalid child selections back to `"All ..."` when a parent filter changes.
  - **Post-Construction Refactor Parity (`BL-100`):** Verify that all sensors added or modified by the `Construction...` UI refactor and plant/turbine upgrades (e.g., `SUB-001-POI-DLR`, newly commissioned turbines, expanded BESS racks `BES-101..`, and turbine retrofits) populate, refresh, and deep-link cleanly without stale or missing filter options.
  - **Clean Unit / Location Representation:** Ensure every physical unit or location that owns sensors is cleanly and distinctly represented in the filter dropdowns (for example, operators must be able to filter the sensor matrix directly to the backup diesel generator `GEN-001` rather than having diesel sensors bundled inside `SUB-001` / `Station Aux & Sync`).
  - **Core Sensor Schema Alignment:** Ensure filter grouping, lookup keys, and display resolvers match the canonical 4-tier OT/SCADA sensor schema layout (`Category`, Tier-2 `HostEntityId` / Location, `ComponentKey`, and Tier-3 `ControllerModuleId`).
- **Technical Notes:** Completed: Separated backup diesel generator into Tier-2 GEN-001 (GEN-001 Backup Diesel Generator) + supervised Tier-3 GEN-001-RTU-AUX (diesel-gen) across SensorHealthContracts.cs, SensorCatalog.PlantAndSite.cs, SensorCatalog.Turbine.cs, ScadaSensorStatusBuilder.cs/.PlantAndSite.cs, BessGridControlViewModel.cs, SaveGameMigrator.cs, plant-bess-grid.schema.json, and ot-scada-hierarchy skill; implemented Category -> Location -> Component cascading WP-TAB-SENSORS dropdown filtering with automatic invalid-child reset and BL-100 post-construction parity in ScadaMainViewModel.FiltersAndViews.cs. Verified with schema-validator, 46/46 OT/SCADA & diesel tests, and 15/15 UI tests including SensorMatrixCascadingFiltersTests.

### ✅ `[BL-106]` 7-Area Post-Emergency Safety Inspection Per-Location PACS Alarms & Realistic Crew Workflow

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Oh, please—when my crews run a mandatory 7-area post-emergency safety inspection, I want realistic badge-swipe and perimeter tracking across every gated zone, <b>BUT</b> right now the whole sweep just burps out one lazy <code>[SITE-WIDE]</code> authorized badge alarm at the main gate like nobody ever walked the yard, <b>THEREFORE</b> map proper per-location PACS alarms across gated zones (<code>GAT-001</code>, <code>ADM-001</code>, <code>SUB-001</code>, <code>BES-001</code>, auxiliary gates) vs. open-field areas with full onshore/offshore parity—my security logs don't cut corners!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Completed:** 2026-12-22
- **Details:** Upgrade the mandatory 7-area post-emergency safety inspection so SCADA alarms and crew progression reflect realistic site security and field workflow instead of emitting a single generic `[SITE-WIDE]` authorized badge alarm at the main gate:
  - **Gated vs. Open-Field Location PACS Mapping (Onshore & Offshore Parity):**
    - **Gated Zones** (`Main Access Gate` / `MAIN-GATE` (`GAT-001`), `Administrative Building` (`ADM-001`), `Central Switchyard` (`SUB-001`), `BESS Yard` (`BES-001`), `Auxiliary Access Gate` / `AUX-GATE` (`GAT-002`), plus Offshore gated equivalents): emit location-accurate PACS badge or entry-code access events (`ADM-001` entry code, gate/yard badge access).
    - **Open Field Zones** (`Collector Feeders`, `Wind Turbine Field`, plus Offshore subsea/turbine field): log open drive-through/vessel patrol reports with no PACS badge event.
  - **Balanced Alarm Cadence (2 per Gated Zone, ~12 INFO Entries Total):** Emit location-specific PACS Entry/Code on arrival at each gated zone, followed by a combined "Exited & Verified Secure" report when inspection of that zone finishes (and single field-clear patrol reports for open zones).
  - **Full Realistic Crew Lifecycle & `SYS ARM` Unlock Timing:** Model traveling to each location -> entering via PACS where required -> inspecting -> reporting results -> moving to the next location -> reporting overall inspection complete after Zone 7 -> physically returning to the maintenance bay (`BAY-001`). Unlock Plant Emergency `SYS ARM` immediately when Zone 7 clears and the crew radios "Inspection Complete" while the crew drives back to `BAY-001`.
- **Technical Notes:** Completed: Replaced generic single PACS arrival alarm on 7-area post-emergency safety inspections with per-location gated vs. open-field PACS mapping across onshore and offshore routes in WorkFleetEmergencyEngine.cs, .FleetAndCrews.cs, and .EmergencyAndGates.cs (5 gated zones emit location-accurate SEC-101 arrival badge/entry-code + combined exited-and-verified SAFE-10X; 2 open zones emit single open drive-through/vessel patrol SAFE-10X with zero PACS; all non-silenciable Non-Sensor Operational Events); Zone 7 clear immediately unlocks Plant SYS ARM (SAFE-100 / STEP_8_READY_FOR_RESET) while transitioning the work order to WorkOrderStatus.RETURNING until crew physically arrives at BAY-001. Verified with expanded onshore + offshore PlantEmergencyShutdownTests and OtScada audit tests (5/5).

### ✅ `[BL-104]` Blackout Backup Diesel Strain, Lifespan Impact & 3x Fuel Burn When Charging BESS

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Reality check, guys—running a backup diesel generator flat-out to recharge the BESS during a blackout should carry real fuel and wear consequences, <b>BUT</b> right now charging the BESS barely stresses the diesel beyond idle station-aux burn, <b>THEREFORE</b> scale fuel consumption smoothly up to <code>3x</code> proportional to BESS charge draw (<code>0.0</code> to <code>1.15 MW</code>) and accelerate service and lifespan wear under heavy load—free energy is a myth, and my diesel tank should feel it!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Low
- **Completed:** 2026-12-22
- **Details:** Whenever the backup diesel generator actively supplies charge power to the BESS (during a utility blackout or manual diesel operation), the heavy electrical load must place significant additional strain on the generator:
  - **Load-Scaled Up to 3x Fuel Burn Rate:** Base `1x` station-aux fuel burn scales smoothly up to `3x` total (`+2x` extra) proportional to active BESS charge draw (`0.0` to `1.15 MW`).
  - **Dual Generator Lifespan Impact:**
    - **Accelerated Service Wear:** Advance `DieselHoursSinceLastService` and `DieselHealthPct` drop at up to `4x` rate under full diesel-to-BESS charging load (shortening time to the 720-hour service lockout).
    - **Permanent Cumulative Lifespan Wear:** Track long-term cumulative engine lifespan degradation (hidden/internal and/or inspection-revealed) requiring major overhaul once exhausted.
  - **Prime-Rated Upgrade Mitigation:** Installing `INF_BLACKSTART_DIESEL_UPG` (Prime-Rated Black-Start Diesel) cuts the extra BESS-charging strain and wear penalty by ~40%.
- **Technical Notes:** Completed: Added load-scaled 1x..3x diesel fuel burn, 1x..4x service wear, and permanent cumulative DieselLifespanPct (1x..6x wear, revealed in AUX-105, survives routine service, locks out at 0% until major overhaul) proportional to dieselUsedForBessMw (0..1.15 MW) in PlantBessGridEngine.cs/.Upgrades.cs/.TelemetryAndMarket.cs, with 40% extra-penalty mitigation for INF_BLACKSTART_DIESEL_UPG; added dieselLifespanPct to plant-bess-grid.schema.json, schema-plant-bess-grid skill, DomainStates.cs, DispatchContracts.cs, and backward-compatible SaveGameMigrator.cs. Verified with schema-validator and BlackoutDieselBessStrainTests + BackupDieselGeneratorTests + AuxBusDieselTransferTests (11/11).

### ✅ `[BL-113]` Advance Simulation 1 Tick on First Start / --clean-start for Populated UI Walkthrough & SCADA-100

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />First impressions matter, people—when a brand-new career launches into the interactive UI walkthrough, my plant should look alive and humming with real telemetry, <b>BUT</b> pausing at <code>Tick == 0</code> leaves <code>ActivePowerMw</code>, <code>PoiExportMw</code>, wind samples, and controller health completely zeroed out like a ghost town, <b>THEREFORE</b> execute a clean 1-tick warm-up right before the first-start and <code>--clean-start</code> walkthrough begins so every gauge and mimic starts populated—nobody tours a dark, zeroed-out plant under <i>my</i> name!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Low
- **Completed:** 2026-12-22
- **Details:** On a brand-new career at `Tick == 0`, initial world state leaves `ActivePowerMw`, `PoiExportMw`, feeder power flows, `TurbineWindSamples`, `WeatherSensors`, and `SystemHealth` (Tier-3 controllers) empty/zeroed until the first tick executes—causing the interactive UI walkthrough (which pauses during boot hydration) to showcase an empty mimic and zeroed stats.

  Use the **minimal-code, zero-duplication** approach right before the first-start / `--clean-start` UI walkthrough runs:

  - **1-Tick Warm-Up Before Walkthrough Only:** On first start (`!HasShownInitialScadaAlarm`) or `--clean-start` / `--start-clean` when starting a fresh career (`loadedDoc is null`) and walkthroughs are enabled, step the simulation forward by **1 real tick** (`Tick 0 -> Tick 1`, `06:00 -> 06:01`) before injecting `SCADA-100` and opening the walkthrough. This populates the Plant & Grid Mimic, Plant-Wide Operations KPIs, turbine MW output, Tier-3 controllers, weather sensors, and historian using the real simulation loop with zero duplicated startup math.
  - **Zero Impact on Resumed Saves or Headless/Demo Runs:** Never advance an extra tick when resuming an existing save (`loadedDoc is not null`) or in `--demo-mode` / `--capture-screenshots` / headless tests.
  - **Preserved `SCADA-100` Welcome Alarm & Selection:** If a real simulation alarm happens to fire during tick 1, keep it visible alongside `SCADA-100`, while guaranteeing that `SCADA-100` is injected **after** tick 1 and explicitly selected during the UI walkthrough (`ActionSelectWelcomeAlarm`).
- **Technical Notes:** Completed: Added UiWalkthroughCoordinator.ShouldRunFirstStartWarmUpTick gating helper in src/ui/Helpers/UiWalkthroughOverlay.cs, stepped fresh first-start / --clean-start / --start-clean careers 1 tick via session.StepOnceAsync() before initial save and SCADA-100 injection in src/app/App.xaml.cs, and added --start-clean / -start-clean CLI aliases in src/adapters/Session/LaunchOptions.cs. Verified with LaunchOptionsTests + FirstStartWarmUpTickTests (15/15), UiWalkthroughTests (11/11), and WindPark.App Release build (0 warnings, 0 errors).

### ✅ `[BL-105]` Fix Switchyard Breaker Action Button Rejected/Failed Animation During Plant Emergency

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Hey, wake up over there—when the engine rightfully blocks me from slamming a switchyard breaker shut during a Plant Emergency (<code>EMERG-203</code>), the button needs to flash a clear rejection cue, <b>BUT</b> right now the action button just keeps pulsing like it's still thinking about obeying me, <b>THEREFORE</b> trigger the canonical rejected/failed button animation on every engine-rejected breaker or LOTO command—if you're gonna tell me no, at least animate it properly!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Low
- **Completed:** 2026-12-22
- **Details:** During a Plant Emergency (including while the mandatory 7-area post-emergency safety inspection work order is active), attempting to close any switchyard breaker currently emits a failure/rejection message (`EMERG-203`), but the action button continues pulsing instead of playing the canonical rejected/failed animation.
  - **Canonical Rejected/Failed Animation on All Engine-Rejected Switchyard Actions:** Whenever the engine legitimately rejects a breaker or LOTO action (e.g., closing any breaker during Plant Emergency, closing a LOTO-locked/faulted/fire breaker, or engaging LOTO while closed), emit an explicit `ActuatorProgressState.REJECTED` receipt and drive `ScadaActionButtonTracker` across `BessGridControlWindow` and `PlantMimicWindow` so the button plays the rejected/failed animation and exits pulsing cleanly.
  - **Keep Emergency-Capable Controls Working:** Do **not** block Blackout Management (Aux Bus / Diesel / BESS Islanded) or valid LOTO actions (e.g., engaging LOTO on isolated damaged equipment for repair) during a Plant Emergency.
  - **Clickable Close Buttons for Clear Feedback:** Keep switchyard breaker Close buttons clickable during Plant Emergency so pressing them reliably triggers the `REJECTED` animation and `EMERG-203` alarm feedback (both with and without an active 7-area safety inspection work order running).
- **Technical Notes:** Completed: Added explicit ActuatorProgressState.REJECTED/COMPLETED receipts for all switchyard breaker and electrical LOTO command paths in PlantBessGridEngine.cs; wired BessGridControlViewModel.cs and ScadaMainViewModel (.Commands.cs / .SnapshotAndFleet.cs) to reconcile pending breaker/LOTO targets via ScadaActionButtonTracker, ActiveActuators REJECTED receipts, and PlantEmergencyActive while keeping Close buttons clickable during Plant Emergency. Verified with ActionButtonLifecycleAndOfflineTests (4/4) and BessGridControlViewModelTests + ActionButtonAuditTests (12/12).

### ✅ `[BL-100]` Unified `Construction...` Project Hub & Expanded Real-World Retrofit / Upgrade Catalog (BESS, Substation, Workforce & Plant Equipment)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Listen closely, investors—I want one streamlined <b><code>Construction...</code></b> command hub packed with affordable, real-world plant retrofits and capacity upgrades I can actually buy, <b>BUT</b> expansion, repowering, and equipment upgrades are scattered and too bare-bones to feel like growing a true wind empire, <b>THEREFORE</b> redesign <code>FarmExpansionWindow</code> into a unified category-organized project hub and expand the catalog with practical BESS, substation, workforce, and plant-equipment upgrades—now <i>that's</i> how you scale a business!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** High
- **Completed:** 2026-12-22
- **Details:** Unify all plant construction, capacity expansion, turbine repowering, and equipment retrofit/upgrade workflows into a redesigned, straightforward **`Construction...`** dialog (`FarmExpansionWindow`) and expand the project catalog with affordable, real-world-validated upgrades that deliver tangible operational perks across the entire wind plant:
  - **Single Unified Project Experience (Mock-up First):** Design and mock-up a clean, category-organized **`Construction...`** console that consolidates substation tier upgrades, BESS rack expansion, new turbine builds, turbine repowering (`RepowerUpgradeWindow`), turbine OEM hardware retrofits (currently split under `TurbineDetailWindow` Tab 6 `WP_TDET_RETROFITS_CARD`), and all new plant/workforce upgrade projects into one streamlined workflow showing clear prerequisites, LOTO/safety gates, cost, build duration, active project progress, and measurable operational benefits (retaining pre-filtered deep-link shortcuts from asset detail dialogs where helpful).
  - **Expanded Real-World-Validated Retrofits & Affordable Perk Projects:** Introduce practical, affordable, industry-authentic upgrades alongside major CapEx builds:
    1. **Turbine Retrofits (Expanded):** Consolidate existing `BL-075` OEM retrofits (blade anti-ice heaters, HVAC upgrade, storm yaw backup battery, Oil Debris CMS, HWRT, `WindFREE™` STATCOM) and add affordable mechanical/reliability retrofits (e.g., leading-edge erosion tape / vortex generators, enhanced nacelle weather seals, upgraded lightning brush kits).
    2. **BESS & Substation Upgrades (`BES-001` / `SUB-001`):** Practical balance-of-plant enhancements such as transformer forced-air cooling (`ONAF`), online dissolved-gas analysis (`DGA`) sensors, upgraded BESS chiller/HVAC thermal loops, early off-gas thermal-runaway detection, and improved switchgear/PCS efficiency kits.
    3. **Workforce & Field Crew Equipment:** Affordable crew gear investments with clear field-ops perks—e.g., faster utility service trucks / all-terrain site UTVs (shorter transit times and better rough-weather mobility), thermal/vibration diagnostic toolkits (faster troubleshooting & repair completion), hydraulic torque kits, and upgraded weather-rated PPE & field rest trailers (slower stamina drain / faster crew recovery).
    4. **Plant & Site Equipment (Environmental & Security):** Affordable site-level retrofits validated by real utility wind operations—e.g., radar/acoustic wildlife & avian deterrent systems (reducing wildlife curtailment losses and strike fines), perimeter anti-trespass signage, reinforced gates/fencing & security lighting (lowering trespass/vandalism incident risk), road drainage/gravel stabilization (fewer mud/washout crane & crew delays), and site grounding/lightning-protection upgrades.
  - **Offline Interactive Mock-up & Help Reference:** Archive the approved interactive HTML mock-up under `docs/help/` for direct reuse in the `?` Help Hub (`BL-083`) and Training Program (`BL-055`).
- **Technical Notes:** - **Data-Driven Project Catalog & Schemas (`schemas/presets/`, `schemas/common/command-envelope.schema.json`, `schemas/domains/`, `data/`):** Define all retrofit/upgrade projects (category, target scope, prerequisites/map/platform gates, CapEx cost, duration, LOTO/contractor requirements, and real-world validated effect modifiers) in schema-validated preset JSON under `data/` rather than hardcoding perks in engine code; add canonical `ACTION_BTN` / command contracts and persist installed/active projects backward-compatibly in `SaveGameModels.cs` and `SaveGameMigrator.cs` (`schemas/runtime/save-game.schema.json`).
  - **Decoupled Engine Modifier Hooks (`src/engines/turbine-subsystems/`, `src/engines/plant-bess-grid/`, `src/engines/work-emergency/`, `src/engines/weather-site/`, `src/engines/chaos-engine/`):** Consume installed project modifiers solely via read-only `State Store` slices (zero cross-engine imports, deterministic PRNG, strict Hidden Chaos Visibility Firewall so security/wildlife risk reductions never expose hidden Chaos probabilities to the UI).
  - **Unified UI & Parity (`src/ui/FarmExpansionWindow.xaml(.cs)`, `src/ui/ViewModels/FarmExpansionViewModel.cs`, `src/ui/TurbineDetailWindow.xaml(.cs)`, `src/ui/Helpers/UiWalkthroughCatalog.cs`, `tests/`):** Redesign `FarmExpansionWindow` around category tabs/sidebar + clear project detail/confirmation preview (`ScadaTheme.xaml` + `BL-092` reusable status bar), replace inline `WP_TDET_RETROFITS_CARD` duplication with a clean jump to `Construction...` pre-filtered to that turbine (or synced view), and add headless deterministic effect tests plus UI workflow tests.

### ✅ `[BL-096]` `DispatchOrderWindow` Live Ticket Details Preview Sidebar (Mock-up, Implementation & Offline Help Reference)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Think about this for two seconds—before I click <code>PROCEED</code> on a crew work order, I want to verify the exact target asset, responder, SLA, and LOTO/weather gates in one glance, <b>BUT</b> <code>DispatchOrderWindow</code> makes me juggle my dropdown picks in my head until the ticket is already fired off, <b>THEREFORE</b> add a live right-hand <b>Ticket Details Preview Sidebar</b> showing the full assembled 4-tier CMMS summary in real time—real executives double-check the paperwork before signing!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Completed:** 2026-12-21
- **Details:** Mock-up and add a real-time **Ticket Details Preview Sidebar** to `DispatchOrderWindow` so operators immediately see how every selection updates the work order before clicking `PROCEED`:
  - **Live Ticket Preview Sidebar:** Add a dedicated right-hand preview pane to `DispatchOrderWindow` displaying the live-assembled CMMS work order summary—Target Scope & Asset/Controller/Sensor path (4-tier hierarchy), Responder Team & availability, Job Action, Priority & SLA/response timing, LOTO/weather/access prerequisites, and itemized cost/billing impact—updating instantaneously as any form control changes.
  - **Dual-Purpose Interactive Mock-up & Help Reference:** Build a 100% offline interactive HTML mock-up first for design review, then archive it under `docs/help/dispatch-ticketing-guide.html` (with numbered UX Element Key matching `operations-overview-guide.html`, `turbine-summary-card-guide.html`, and `crew-status-report-guide.html`) as both a living design reference and an embeddable guide for the `?` Help Hub (`BL-083`) and Training Program (`BL-055`).
- **Technical Notes:** - **Dialog Layout & ViewModel (`src/ui/DispatchOrderWindow.xaml(.cs)`, `src/ui/ViewModels/DispatchOrderViewModel.cs`):** Refactor body into a clean 2-column layout (left configuration controls + right live ticket preview card) inside the standard 3-row pinned-footer `Grid` (`CANCEL` + Purple `PROCEED`, `DialogSizeMemory.Attach`, first-open fit-to-contents at `>= 1280×720`), adopting `BL-092`'s unified status bar if completed.
  - **Offline Guide & Tests (`docs/help/dispatch-ticketing-guide.html`, `src/ui/Helpers/UiWalkthroughCatalog.cs`, `tests/WindPark.UI.Tests/`):** Keep preview copy in Technical/Instructional voice with zero em-dashes and zero Chaos leakage, update walkthrough targets if needed, and add ViewModel tests verifying live preview updates across all 4 tiers, teams, and priorities.

### ✅ `[BL-085]` Plant & Grid Mimic Redesign: Map-Adaptive Topology, Feeder-Grouped Turbines, Interactive Navigation & Seamless Directional Flow Animations

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Okay, big vision time—the <b>Plant &amp; Grid Mimic</b> is supposed to be the crown jewel one-line diagram of my entire electrical operation, <b>BUT</b> a rigid static layout can't cleanly showcase feeder-grouped turbines or adapt between onshore collector topologies and offshore arrays, <b>THEREFORE</b> redesign the mimic from the ground up with map-adaptive topology, feeder-grouped units, interactive navigation, and seamless directional power-flow animations—<i>finally</i>, a wallboard worthy of my genius!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** High
- **Completed:** 2026-12-21
- **Details:** Redesign the **Plant & Grid Mimic** tab (`WP_MAP_TAB_PLANT_DIAGRAM`) from the ground up so it delivers an intuitive, authentic SCADA one-line mental model of the entire wind power plant and how every major electrical and balance-of-plant component interconnects:
  - **Map-Concept-Adaptive Topology:** Adapt the mimic layout cleanly across every playable map archetype, including onshore collector topologies, offshore maps (e.g., Virginia offshore array, offshore collector/subsea export cable, and onshore substation), and zero-infrastructure `FROM_SCRATCH` maps (e.g., Nevada) where feeders, BESS racks, and substation tiers visually populate as construction progresses.
  - **Scalable Feeder-Grouped Turbine Display:** Fix the UX clutter of drawing individual wind turbines on the mimic by grouping turbines onto their **MV Collector Feeder bus blocks** (`FDR-001`, `FDR-002`, etc.), displaying crisp online/fault/LOTO unit counts, aggregate feeder MW, and breaker/LOTO status that scale cleanly from `0` to `48` turbines.
  - **Complete Plant Architecture & Clear Live Status:** Represent the full electrical and auxiliary hierarchy cleanly: MV Collector Feeders → Main 138 kV Substation & Step-Up Transformer (`SUB-001`) → BESS Storage Yard & PCS/Racks (`BES-001`) → Station Auxiliary Bus (125 V DC UPS + ATS + Backup Diesel Generator) → Point of Interconnection (POI) Breaker → External Utility Grid & Connected Load, with unmistakable live energization, isolation/LOTO, fault, islanded, and blackout states.
  - **Interactive Mimic Elements (Interaction Depth TBD During `/plan`):** Make mimic elements interactive so clicking or double-clicking a component opens its corresponding control/detail console (`BessGridControlWindow`, filtered `Turbine Matrix` / `Sensors`, etc.), while deciding during `/plan` whether select breaker/mode actions should also be operable directly from the mimic.
  - **Clean Header Subtext:** Replace the current `"Steady Lights = Nominal • Flickering = Brownout / Fault • Dark = Outage"` subtitle in `WP_PLANT_DIAG_HEADER` so consumer lighting behavior is visually self-explanatory and the subtext concisely explains how to read/interact with the mimic.
  - **Accurate, Seamless Animations:** Fix directional power-flow animations so flow direction accurately reflects real-time energy movement (turbine export, BESS charging vs. discharging, POI export vs. grid import, aux bus feeding from grid vs. backup diesel/BESS) and loops continuously with zero visual jumps or dash-offset snaps.
- **Technical Notes:** - **Wallboard A3 Pure Projection Model & In-Place Renderer (`src/ui/Rendering/PlantGridMimicModel.cs`, `src/ui/Rendering/PlantGridDiagramRenderer.cs`, `src/ui/MainWindow.xaml`, `src/ui/MainWindow.xaml.cs`):** Built a deterministic `PlantGridMimicModelBuilder` projecting `ScadaSnapshot` + `MapPreset` blueprints into a passive Wallboard A3 SCADA one-line with a wide `~2.5:1` fluid logical coordinate space (`960..1280 x 392`) tuned for 1080p edge-to-edge readability (`IsHitTestVisible="False"` on the diagram canvas with zero hover/click quirks and single-row `WP_PLANT_DIAG_HEADER`). Hides zero-turbine feeders while showing fixed empty growth slots on active feeders, draws individual spinning turbines per feeder strip (`0..48` scale with independent per-rotor angle accumulation), adds Offshore OSS + Shoreline Subsea Cable, routes Station Aux cleanly down a dedicated right-hand gutter, separates BESS flows into 3 explicit paths (34.5 kV wind charge, Substation bidirectional grid import/discharge, Aux/Diesel blackout charge & islanded black-start) with zero idle pips, renders shape-coded breaker indicators (`FLOW` arrow, `IDLE_CLOSED` diamond, `OPEN` hollow square, `FAULT` red slash, `LOTO` grey `[L]`), supports yellow/black diagonal hazard construction overlays (LOTO Grey fill when LOTO required, dark fill when non-LOTO), and shows a single Hero Grid Demand readout + simplified KPI Push/Pull power balance bar above the animated consumers.
  - **1080p Viewport Fit, Horizontal GridSplitter, Viewport-Only Zoom/Pan & Multi-Monitor Pop-Out (`src/ui/PlantMimicWindow.xaml(.cs)`, `src/ui/MainWindow.xaml(.cs)`):** Added a non-persistent horizontal `GridSplitter` (`WP_LEFT_COL_SPLITTER`, double-click resets to `1.15* / 1*`, resets on every game load) between the top overview/mimic card and bottom operational tables, O(1) cursor-anchored viewport zoom (`100%..300%`) and clamped drag-pan on `WP_PLANT_DIAG_VIEWPORT` (with conditional `Reset (XXX%)` button only when zoomed/panned), and a standalone multi-monitor `PlantMimicWindow` wallboard (`Pop Out` / `Focus Pop-Out`) featuring independent monitor maximize, `F11`/`Esc` fullscreen toggle, live clock & wind header readout, and zero-overhead concurrent rendering alongside the embedded tab.
  - **N+1 Dual-Bus Balanced Feeder Buildout (`tools/catalog-generator/generate_presets.py`, `data/maps/*.json`):** Updated map generation across all 8 maps so `FDR-001` and `FDR-002` balance/alternate until both buses are built out (preserving Texas starter grazing-wake geometry and clean non-crossing 2D collector rows) before expanding sequentially onto `FDR-003+`.
  - **Seamless Modulo-Aligned Animation & Tests (`tests/WindPark.UI.Tests/PlantGridMimicTests.cs`):** Fixed dash-offset wrap modulo the exact `HybridDashPeriod` (`7.0`), upgraded animation to 30 FPS in-place updates (zero visual tree rebuilds per frame), and added unit + STA WPF render smoke tests covering N+1 presets, active-only feeders + empty growth slots, 3-path BESS flows, zero-export faults/fires, comms timeouts, LOTO vs non-LOTO construction overlays, and seamless dash wrapping.

### ✅ `[BL-091]` Playtester Debug Logging, Crash Capture & Offline Diagnostic Report Bundler

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Let's be real here—when a playtester hits a weird glitch or crash, I want clean, reproducible logs without ever breaking WindPark's zero-telemetry offline promise, <b>BUT</b> chasing vague bug descriptions without crash dumps or rolling session logs is a total nightmare, <b>THEREFORE</b> add bounded local rolling debug logs, unhandled-exception crash capture, and a strictly offline diagnostic report bundler—zero sneaky uploads, 100% reproducible proof!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Completed:** 2026-12-21
- **Details:** Make it clean and effortless for playtesters experiencing bugs, UI glitches, or crashes to capture and share reproducible troubleshooting artifacts **strictly offline (zero automatic uploads or network connections)** so WindPark's offline zero-telemetry promise remains unbroken:
  - **Bounded Local Debug & Crash Logging:** Capture structured unhandled-exception crash logs (`AppDomain.UnhandledException`, `DispatcherUnhandledException`, `TaskScheduler.UnobservedTaskException`) and bounded rolling local session logs (app version/build, active map/seed, recent command/event diagnostics, and non-PII display/DPI/OS metadata) under WindPark's contained local app-data directory.
  - **Dual Offline Report Bundler (In-App + Standalone Fallback Script):**
    1. **In-App `Export Diagnostic Bundle...` Action:** Accessible from `MENU -> Settings` and the `?` Help menu, letting playtesters generate a single clean `.zip` archive on demand (with optional toggle to include the active/selected save slot) and open its folder in Explorer so they can send it manually.
    2. **Standalone Fallback Bundler Script:** Ship a small, auditable offline PowerShell script alongside the release package so playtesters can still collect crash logs, settings, and saves even if WindPark fails to launch or crashes before the UI opens.
  - **Automatic PII & Path Sanitization:** Scrub local Windows profile paths (`C:\Users\<username>` → `%USERPROFILE%`) and machine/user identifiers from bundled logs and system metadata before zipping so playtesters can share bundles safely without leaking personal info.
- **Technical Notes:** Implemented bounded rolling offline logger (5 x 1 MB), unhandled-exception crash capture in App.xaml.cs, PII/path/Chaos sanitizer, offline DiagnosticBundleExporter ZIP builder, in-app Export Diagnostic Bundle UI in Settings and Help (opt-in save slot default unchecked), standalone Collect-WindParkDiagnostics.ps1 whitelisted in publish-release.ps1, bug-reporting docs across README.md, release.yml, Playtest-QuickStart.txt, SECURITY.md, RELEASE_PLAYBOOK.md, and GitHub Issue template (GitHub Issues primary + maintainers@windparksim.com email alternative), plus unit, fuzz, and UI tests.

### ✅ `[BL-097]` Unified `WP_TOP_BAR` Redesign: Remove `WP_TOP_KPI_POI` & Add Permanent Plant-Wide Status Bar (Zero Startup/Emergency Jitter)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Stop making my screen jump—<code>WP_TOP_BAR</code> is prime real estate that should give me rock-steady plant-wide status in every operating mode, <b>BUT</b> the redundant <code>WP_TOP_KPI_POI</code> pill wastes space and temporary banners cause annoying vertical layout jitter during startup and emergencies, <b>THEREFORE</b> retire <code>WP_TOP_KPI_POI</code> and redesign <code>WP_TOP_BAR</code> with a permanent plant-wide status bar that stays locked at zero vertical jitter—my UI does <i>not</i> flinch under pressure!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Completed:** 2026-12-21
- **Details:** Revisit and optimize the entire `WP_TOP_BAR` control strip in a single cohesive mock-up and implementation so this prime screen real estate delivers maximum plant-wide situational awareness with **zero vertical layout jitter** across every operating state:
  - **Remove Redundant `WP_TOP_KPI_POI`:** Retire the `WP_TOP_KPI_POI` pill now that `WP_PLANT_STATS_CARD` (`BL-068` / `BL-086`) provides a superior live Generation vs. Demand, Moving-Pip Power Balance, and Cash Balance overview.
  - **Audit & Maximize Top-Bar Data Density:** Re-evaluate every remaining item in `WP_TOP_BAR` (`MENU`, `SAVE`, brand, clock, Pause + separator + `1X`–`100X`, Wind, Weather Summary, Rain, `?` Help) at both `1260 px` minimum width and ultrawide displays so every pixel earns its place cleanly.
  - **Permanent Plant-Wide Status Bar (Zero Startup & Emergency Jitter):** Add a dedicated, fixed-height **Plant-Wide Status Bar** inside `WP_TOP_BAR` (using `BL-092`'s reusable status bar component) that exclusively displays plant-wide status—relocating **both** the **Offline Standby / SCADA Link-Up** startup banner (`WP_STANDBY_STATUS_BANNER`) **and** the **Plant Emergency `GENERAL ALARM`** banner (`WP_EMERGENCY_BANNER`) into this permanent slot so the console never jumps vertically during startup hydration, nominal ops, or emergency shutdown.
- **Technical Notes:** Removed WP_TOP_KPI_POI and collapsible startup/emergency banner stack from MainWindow.xaml; added permanent fixed-height (30 px) WP_TOP_PLANT_STATUS_BAR inside WP_TOP_BAR using ScadaStatusBar with strict priority resolution (GENERAL ALARM -> Standby/Link-Up -> Plant Condition -> Nominal), updated UiWalkthroughCatalog, and verified 0 px height delta in ScadaStatusBarTests and ImmediateUiFeedbackTests.

### ✅ `[BL-092]` Unified Reusable Status Bar Component & Cross-Console Visual Audit

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Seriously, who designed these footers—every SCADA window should deliver command feedback and status cues with one crisp, unmistakable look, <b>BUT</b> right now <code>MainWindow</code>, <code>TurbineDetailWindow</code>, <code>DispatchOrderWindow</code>, and half the other consoles each hand-rolled their own inconsistent status banner, <b>THEREFORE</b> audit every screen and consolidate them onto one unified reusable SCADA status bar component—consistency is how you know a pro is in charge!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Completed:** 2026-12-21
- **Details:** Audit, mock-up, and consolidate WindPark's inconsistent operational status bars, command-feedback banners, and footer status messages across all consoles into one clean, reusable SCADA status bar component:
  - **Cross-Console Visual Audit & Mock-up:** Inventory every status bar and message cue across the app (including `WP_DETAIL_STATUS_BAR`, `WP_TDET_STATUS_BAR`, `DispatchOrderWindow` footer status, `BessGridControlWindow`, `CrewDetailWindow`, `FarmExpansionWindow`, `GlobalFeatheringWindow`, and the future `WP_TOP_BAR` plant-wide status bar in `BL-097`) and design a unified mock-up covering nominal, informational, executing/in-progress text, warning, critical/emergency, and offline/standby states.
  - **Single Reusable WPF Control:** Collapse ad-hoc status `<Border>` / `<TextBlock>` markup into a single reusable WPF `UserControl` (or styled control template in `ScadaTheme.xaml`) with semantic severity/state bindings, consistent typography, badge/icon chrome, and fixed anti-jitter geometry so every console stays visually synchronized automatically.
  - **Strict `ACTION_BTN` & Anti-Jitter Compliance:** Preserve fixed height (`Height="48"` for 2-line operational status bars and a compact 1-line variant for toolbars/footers) for `0 px` layout shift and enforce the frozen **button-only motion** rule (`docs/ui/action-btn-reference.html` — status bars update text/badge statically and never pulse).
- **Technical Notes:** Created reusable ScadaStatusBar WPF UserControl (CompactInline 30 px / TwoLineBanner 48 px, 6 semantic severities, zero pulsing) and migrated 10 consoles (MainWindow, TurbineDetailWindow, BessGridControlWindow, CrewDetailWindow, CrewResourceStatusWindow, FarmExpansionWindow, TurbineUpgradeWindow, GlobalFeatheringWindow, AlertsManagementWindow, DebugControlsWindow) with ScadaStatusBarTests.

### ✅ `[BL-095]` Disable Accidental Double-Click Launch on Save Slot & Map Selection Dialogs

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Hey, chill out with the trigger finger—I should be able to click around save slots and maps to inspect my options without accidentally launching a whole career, <b>BUT</b> an unintended double-click in <code>GameMenuWindow</code> or <code>MapSelectorDialog</code> immediately blasts me into a map before I'm even ready, <b>THEREFORE</b> disable double-click launch so clicking only selects the card and requires an explicit commit click on <b><code>Start New Map</code></b>, <b><code>Load Map</code></b>, or <b><code>PROCEED</code></b>—<i>I</i> decide when this career starts!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Low
- **Completed:** 2026-12-21
- **Details:** Prevent players from accidentally launching a career or advancing into a map via unintended double-clicks during save slot and map selection:
  - **Explicit Commit Button Required on Mouse:** Remove immediate double-click launch/confirmation from both `GameMenuWindow` (save slot list) and `MapSelectorDialog` (map list) so clicking a card only selects/highlights it (activating the linked Purple commit button: **`Start New Map`** / **`Load Map`** / **`Return to Current`** in `GameMenuWindow`, and **`PROCEED`** in `MapSelectorDialog`), requiring an intentional click on the Purple button to proceed.
  - **Preserve Keyboard `Enter` Confirmation:** Keep `Enter` key submission working cleanly once a save slot or map card is intentionally selected so keyboard-driven navigation remains smooth.
- **Technical Notes:** Removed MouseDoubleClick launch handlers from GameMenuWindow and MapSelectorDialog, enabled IsDefault=True and Enter-key submission on both Purple commit buttons, removed double-click launch copy, and added regression tests in MapSelectorViewModelTests.

### ✅ `[BL-102]` Monolithic Source File Decomposition (Engines, Contracts, Adapters & WPF UI)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Enough is enough, guys—working inside our simulation engines, contracts, adapters, and ViewModels shouldn't feel like scrolling down a CVS receipt, <b>BUT</b> seven giant C# files have ballooned into massive monoliths that slow down every edit and review, <b>THEREFORE</b> split them into cohesive <code>partial class</code> files of ~800–1,500 lines with zero new abstractions and 100% tick-for-tick deterministic parity—respect my scroll wheel!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔴 Critical
- **Approximate Effort:** High
- **Completed:** 2026-12-21
- **Details:** Decompose the 7 largest monolithic simulation engine, contract, adapter, and WPF ViewModel C# files into coarse, cohesive `partial class` files (**~800–1,500 lines each**, 3–5 files per giant class — zero new abstractions, zero new DI wiring, zero API/namespace changes, and 100% deterministic tick-by-tick parity). `MainWindow.xaml` / `MainWindow.xaml.cs` `UserControl` extraction is intentionally deferred to Wave 10 (`BL-092`, `BL-093`, `BL-097`) to avoid premature XAML/walkthrough churn:
  - **Phase 2A — Simulation Engines (Zero Cross-Engine Imports, Deterministic Parity):**
    - `WorkFleetEmergencyEngine.cs` (7,366 lines / 374 KB) → 4–5 cohesive `partial class` files (Core, WorkOrders, GatesAndLogistics, Emergency, FleetAndCrews).
    - `TurbineSubsystemsEngine.cs` (5,747 lines / 314 KB) → 4 cohesive `partial class` files (Core/Modules, Commands, AerodynamicsAndPower, ThermalWearAndSensors).
    - `PlantBessGridEngine.cs` (3,856 lines / 216 KB) → 3 cohesive `partial class` files (Core, BessAndAux, GridAndSettlement).
  - **Phase 2B — Contracts & Snapshot Adapter:**
    - `SensorHealthContracts.cs` (3,449 lines / 152 KB) → split into `SensorHealthContracts.cs`, `SensorOemAlertCatalog.cs`, `SensorCatalog.Turbine.cs`, and `SensorCatalog.PlantAndSite.cs` (preserving namespace and API signatures).
    - `ScadaSensorStatusBuilder.cs` (2,216 lines / 105 KB) → 3 cohesive `partial class` files (Core, Turbine, PlantAndSite).
  - **Phase 2C — Top 2 WPF ViewModels:**
    - `ScadaMainViewModel.cs` (3,874 lines / 201 KB) → 4 cohesive `partial class` files (Core, Commands, AlarmsAndSensors, FleetAndOps).
    - `TurbineDetailViewModel.cs` (2,868 lines / 175 KB) → 3 cohesive `partial class` files (Core, Controls, Diagnostics).
- **Technical Notes:** - **Pure Structural Refactor Invariants:** Use strictly coarse `partial class` splits (`~800–1,500` lines per file) so compiler output, namespace/API surface, deterministic stage ordering, PRNG substream call order, and Chaos Visibility Firewall boundaries remain 100% unchanged—every existing headless determinism, Chaos, OT/SCADA audit, and UI test MUST pass unmodified after each phase.
  - **Deferred XAML Extraction:** `MainWindow.xaml` (2,273 lines) and `MainWindow.xaml.cs` (1,867 lines) stay untouched during `BL-102`; reusable `UserControl` extraction happens organically in Wave 10 (`BL-092` `ScadaStatusBar`, `BL-093` `ScadaAlarmCard`, `BL-097` `WP_TOP_BAR`).
  - **Incremental Delivery With User Verification Stop Gates:** Execute in three verified checkpoints (Phase 2A Engines → Phase 2B Contracts/Adapter → Phase 2C ViewModels), running `dotnet build WindPark.sln -c Release`, full `dotnet test`, and `uv run tools/schema-validator/validate.py`, creating a DCO-signed local checkpoint commit, and pausing after each checkpoint for manual application testing and rollback readiness.
  - **Delivered & Verified:** Split all 7 targeted C# monoliths into 25 cohesive coarse `partial class` / domain files with zero new abstractions, zero API/namespace changes, and 100% deterministic parity: Phase 2A (`WorkFleetEmergencyEngine` 5 files, `TurbineSubsystemsEngine` 4 files, `PlantBessGridEngine` 2 files), Phase 2B (`SensorHealthContracts`/`SensorOemAlertCatalog`/`SensorCatalog.{Turbine,PlantAndSite}` 4 files, `ScadaSensorStatusBuilder` 3 files), and Phase 2C (`ScadaMainViewModel` 4 files, `TurbineDetailViewModel` 3 files); refreshed `CODEBASE_MAP.md`. Also fixed a pre-existing UI bug caught during Stop Gate 3 (`TurbineComponentDetailRow` in-place property updates + incremental `SyncFilterOptions` preventing dropped `Sensors` button clicks at `1X`–`100X`). Verified with Release build (`0w/0e`), `386/386` `.NET` tests (`277/277` `WindPark.Tests` + `109/109` `WindPark.UI.Tests`), `validate.py`, and `7/7` `tests/backlog` unit tests.

### ✅ `[BL-101]` Developer Context & Documentation Modularization (Token Efficiency & Fast Navigation)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Time is money, people—finding where LOTO gates, BESS logic, or <code>ACTION_BTN</code> states live in this repo should take seconds instead of burning half our context budget, <b>BUT</b> sprawling developer docs force way too much file-hunting and token bloat every single session, <b>THEREFORE</b> modularize developer navigation around a crisp <code>CODEBASE_MAP.md</code> index so every major subsystem is one hop away—efficiency is what separates bosses from amateurs!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔴 Critical
- **Approximate Effort:** Low
- **Completed:** 2026-12-21
- **Details:** Restructure project navigation docs and local developer agent instructions to sharply reduce per-session token spend and speed up everyday development without losing architectural rigor *(backlog modularization & skill tooling broken out into `BL-103`)*:
  - **Root `CODEBASE_MAP.md` (1–2 KB):** Add a concise architectural map at the repository root mapping major feature areas (LOTO gates, BESS/Grid, Alarms rail, Save/Load & migrations, `ACTION_BTN` state machine, 4-tier OT/SCADA sensors, UI walkthroughs, Chaos Engine) to their exact 3–4 source files to eliminate repeated exploratory searches.
  - **Eliminate Duplicate & Bloated Local Agent Context:**
    - Keep only the primary `WindPark` repository open in normal multi-root workspaces (syncing private config on demand) so always-on rules are never injected twice per turn (~18 KB saved every turn).
    - Trim top-level local rule instructions to a ~3 KB core invariant + pointer sheet, moving detailed `ACTION_BTN` state transitions and release/security checklists strictly into their dedicated on-demand skill docs (and trimming the always-on backlog rule to a ~5-line pointer once `BL-103` ships).
    - Remove historical Change Logs from schema skill docs (currently 52–71% of each file, already tracked in Git history).
    - Split the 42 KB UI style guide skill into a concise ~5–8 KB core cheat sheet plus on-demand topic reference files (buttons/toggles, DataGrids, dialogs, alarms), and scope mandatory reads of `docs/ui/action-btn-reference.html` (62 KB) strictly to edits touching interactive `ACTION_BTN` / `SYS ARM` styling or state transitions.
  - **Lean Build/Test Iteration Conventions:** Document filtered test/build iteration commands (`dotnet test --no-restore --nologo -v minimal --filter ...`, reserving full-suite runs for pre-commit verification) and clean single-feature session / compaction habits.
- **Technical Notes:** - **Sibling Coordination (`BL-103`):** Backlog storage modularization, CLI tooling, and the global reusable `backlog-manager` skill are tracked independently under `BL-103` so `BL-101` remains narrowly focused on `CODEBASE_MAP.md`, local agent context trimming, and test-iteration hygiene.
  - **Validator Skill Checks (`tools/schema-validator/validate.py`):** Verify `validate_skills` continues passing after removing historical Change Log sections and splitting the UI style guide into a compact `SKILL.md` + `references/` sub-docs.
  - **Public Privacy Boundary:** Keep `CODEBASE_MAP.md` free of personal identifiers, local machine paths, or broken links to local-only excluded configuration files.
  - **Delivered & Verified:** Created root `CODEBASE_MAP.md` (6.3 KB mapping all 5 engines, 4-tier OT/SCADA sensors, session/`ACTION_BTN`, persistence, WPF UI consoles, and lean filtered test commands); slimmed always-on local rules from `33.8 KB` → `15.4 KB` (-54.5% per turn) by deduplicating `AGENTS.md` (11.9 → 5.1 KB), converting `ot-scada-hierarchy` to a 1.2 KB pointer + on-demand skill, and condensing `ui-layout-readability` (5.2 → 1.7 KB); stripped historical Change Logs from all 7 schema skills (`65.6 KB` → `24.7 KB`, -62.3%) and `security-release-hygiene`; split `ui-style-guide` (`43.0 KB` → `6.6 KB` core + 3 topic `references/`, -84.6%) and `copywriter-style-guide` (`31.9 KB` → `4.5 KB` core + 3 voice `references/`, -86.0%). Verified with `validate.py` (`19` schemas, `7` schema skills, `98` presets, modular backlog OK) and `7/7` backlog CLI unit tests.

### ✅ `[BL-103]` Modular Backlog Architecture, Deterministic CLI & Global Reusable Antigravity `backlog-manager` Skill

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Whoa, look at the size of that file—managing our roadmap should be fast, structured, and mechanically consistent, <b>BUT</b> hand-editing a bloated 86 KB monolithic <code>BACKLOG.md</code> burns tokens and invites sloppy formatting drift, <b>THEREFORE</b> replace it with a compact machine-generated <code>BACKLOG.md</code> index, per-item spec files, and a zero-dependency deterministic CLI—even my to-do list runs like industrial SCADA!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔴 Critical
- **Approximate Effort:** Medium
- **Completed:** 2026-12-21
- **Details:** Replace manual monolithic `BACKLOG.md` (~86 KB) editing with a mechanically enforced, multi-repo-ready backlog workflow powered by a global reusable Antigravity skill and a zero-dependency deterministic CLI:
  - **Compact Generated `BACKLOG.md` Index (~3–5 KB) + Per-Item Specs (`docs/backlog/BL-XXX.md`):** Refactor `BACKLOG.md` into a lightweight, machine-generated root index (Active Cross-Feature Synergies, Recommended Build Order, compact Status/Priority tables linking to each item, and up to 25 recent completed items) paired with standalone Markdown spec files under `docs/backlog/BL-XXX.md` using structured YAML frontmatter (`id`, `title`, `status`, `priority`, `effort`, `wave`, `hold`, `holdReason`, `dependsOn`, `completedDate`) plus `Details` and `Technical Notes` sections so sessions only read the specific item(s) being worked on.
  - **Global Reusable Antigravity Skill (`~/.gemini/config/skills/backlog-manager/`):** Author a repo-agnostic global user skill (`SKILL.md`, templates, and portable helper scripts) usable directly by both the user and any agent across multiple projects—covering interactive backlog triage, rough-entry auto-enrichment, status transitions, `HOLD` guardrails, dependency inspection, and archiving—while auto-detecting repo-local CLI/config overrides when present (e.g., WindPark's conventions).
  - **Deterministic Repo Backlog CLI (`tools/backlog/backlog.py`):** Provide a stdlib-only Python CLI (unifying and superseding `tools/backlog-pruner/prune_backlog.py`) supporting `list`, `show`, `add`, `update`, `status`, `render`, `prune`, and `validate`—mechanically guaranteeing collision-proof sequential `BL-XXX` IDs across active specs and `docs/BACKLOG_ARCHIVE.md`, strict canonical sorting (`In-progress → Planned → Complete`, `MVP → Critical → High → Medium → Low`, ID tie-breaker), hard `HOLD` protection (`BL-055`, `BL-061`, `BL-089`), automatic overflow archiving past 25 completed items, and reproducible `BACKLOG.md` generation.
  - **Lightweight Local Pointer Rule:** Shrink the always-on local backlog governance rule down to a concise ~5-line pointer directing sessions to scan the compact `BACKLOG.md` index and activate the `backlog-manager` skill for any backlog mutations.
- **Technical Notes:** - **CI & Validator Parity (`tools/schema-validator/validate.py`, `tools/backlog/backlog.py`, `.github/workflows/`):** Extend `tools/schema-validator/validate.py` (`validate_backlog_pruning` / `validate_backlog_integrity`) to verify 1:1 `BACKLOG.md` index ↔ `docs/backlog/BL-XXX.md` parity, valid frontmatter schema/enums, unique `BL-XXX` IDs across active items and `docs/BACKLOG_ARCHIVE.md`, canonical sorting, `--check` generated-index drift detection, and `<= 25` completed items—running 100% standalone in CI without depending on the user's global skill directory.
  - **Zero-Loss Migration & Archive Continuity (`docs/backlog/`, `docs/BACKLOG_ARCHIVE.md`):** Migrate every active item from `BACKLOG.md` into `docs/backlog/BL-XXX.md` with zero loss of Details, Technical Notes, or `⛔ HOLD` notices, while preserving `docs/BACKLOG_ARCHIVE.md` and automated overflow archiving seamlessly.
  - **Global Skill Portability & Public Privacy Boundary:** Keep the global skill (`~/.gemini/config/skills/backlog-manager/`) strictly outside tracked WindPark repository files; keep all public tracked files (`BACKLOG.md`, `docs/backlog/*.md`, `tools/backlog/`) free of personal identifiers, local machine paths, or broken links to excluded local/global configuration directories.
  - **Automated Verification (`tests/` / Python unittest):** Add unit tests validating sequential ID collision prevention (active + archive), canonical sort ordering, `HOLD` transition blocks unless explicitly forced, deterministic index rendering, `--check` drift failure, and `> 25` completed-item archiving.
  - **Delivered & Verified:** Shipped `tools/backlog/backlog.py` (stdlib-only CLI with `init`, `migrate`, `list`, `show`, `search`, `add`, `update`, `status`, `render`, `prune`, `validate`, plus strict ID path-containment and privacy validation), migrated all 27 active specs into `docs/backlog/BL-*.md` + `docs/backlog/_meta.md` (reducing `BACKLOG.md` from 86.5 KB to ~10 KB), preserved 76 archived milestones plus automated overflow & explicit `--ids` archiving in `docs/BACKLOG_ARCHIVE.md`, updated `tools/backlog-pruner/prune_backlog.py` as a compatibility wrapper, wired `tools/schema-validator/validate.py` and `.github/workflows/validate-schemas.yml`, installed the global reusable skill under `~/.gemini/config/skills/backlog-manager/`, and trimmed the local always-on backlog rule to a concise pointer. Verified by `7/7` tests in `tests/backlog/test_backlog_cli.py`, `validate.py`, and `prune_backlog.py --check`.

### ✅ `[BL-087]` Crew & Emergency Resource Status Report Redesign: Variant A KPI Strip, 3-Tab DataGrids, Plant Crew Renaming, Clickable WO Tags & Crew Detail History

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Listen up, HR—I want to inspect my crews' stamina, rolling 7-day workload, active queue, and 911/OSHA fines in one sharp workforce command console, <b>BUT</b> <code>CrewResourceStatusWindow</code> used to dump everything into an awkward vertical stack of cards, <b>THEREFORE</b> overhaul it into the approved <b>Variant A</b> layout with a 4-tile KPI strip, 7-day load sparkline, 3-tab DataGrids, crew renaming, clickable WO tags, and crew detail history—now I can track every slacker and every fine to the penny!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Overhauled the **Crew & Emergency Resource Status Report** (`CrewResourceStatusWindow`) from a long vertical card stack into the approved **Variant A** SCADA workforce console: (1) **4-Tile Balanced KPI Strip:** displays Plant Readiness & Avg Stamina, Rolling **7-Day Crew Load** (`<40%` Underutilized, `40–74%` Balanced, `75–84%` High Load, `>=85%` Overworked) with a 7-day mini bar sparkline, Active Dispatches & Queue, and 30-Day 911 & OSHA Record with accrued **Fines Total (911 + OSHA)** alongside `+ Hire Plant Crew ($35,000)` / `Dismiss Idle Crew`; (2) **3-Tab Unified DataGrids & Single-Click `WO` Jump Tags:** `Plant Field Crews`, `External Contractors`, and `Emergency Services (911 / USCG)` (with a pinned `MA-01` Regional Mutual Aid strip, removing `"Capacity: UNLIMITED"`), locked canonical unit ID prefixes (`PLT-01..PLT-25`, `EXT-01..03`, `PD-01..04`, `FD-01..04`, `EMS-01..02`, `SAR-01..02`, `MA-01`), clear **`Available Only`** filters, inline `Crew Rest` buttons, and single-click **`WO-XXXX`** tag buttons jumping directly into `WorkOrderDetailWindow`; (3) **Schema-Backed Plant Crew Renaming & `CrewDetailWindow`:** double-clicking any row across all 3 tabs (or the `MA-01` Mutual Aid strip) opens `CrewDetailWindow` with a `TurbineDetailWindow`-matched locked prefix + inline `Rename` / `Save` / `Cancel` strictly for Plant Field Crews (`RENAME_PLANT_CREW`, max 40 chars, blank reverts to default), **`Open Active Work Order...`**, **`Order 24h Crew Rest`**, cumulative **Financial Spend** breakdown (onboarding + `$145/hr` shift payroll + work orders / contractor invoices / agency fines), and a filterable persisted **Completed Job History (Last 50)** DataGrid; and (4) archived the 100% offline interactive operator guide with numbered **UX Element Key** at `docs/help/crew-status-report-guide.html` for `BL-083` & `BL-055`.
- **Technical Notes:** Extended `schemas/common/command-envelope.schema.json` (`RENAME_PLANT_CREW`), `schemas/domains/work-emergency.schema.json` + `schemas/presets/dispatch-catalog.schema.json` (`unitCode`, `customName`), `schemas/runtime/save-game.schema.json`, and `data/dispatch/dispatch-catalog.json`; added `src/contracts/Runtime/CrewHistoryModels.cs`, `src/adapters/Session/CrewAnalyticsStore.cs`, `src/ui/ViewModels/CrewDetailViewModel.cs`, `src/ui/CrewDetailWindow.xaml(.cs)`, `docs/help/crew-status-report-guide.html`, `tests/CrewStatusAnalyticsAndRenameTests.cs`, and `tests/WindPark.UI.Tests/CrewStatusRedesignTests.cs`; updated `WorkFleetEmergencyEngine.cs`, `SaveGameModels.cs`, `SaveGameMigrator.cs`, `ISimulationSessionHost.cs`, `SimulationSessionHost.cs`, `CrewResourceStatusViewModel.cs`, `CrewResourceStatusWindow.xaml(.cs)`, and `UiWalkthroughCatalog.cs`. Verified with `validate.py`, Release build (`0w/0e`), and `372/372` tests passing (`274/274` `WindPark.Tests` + `98/98` `WindPark.UI.Tests`).

### ✅ `[BL-086]` Relocate Cash Balance KPI (`WP_TOP_KPI_CASH`) Into Plant-Wide Operations (`WP_PLANT_STATS_CARD`)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Follow the money, guys—I want my live Cash Balance and hourly cashflow sitting right beside Generation and Demand where real financial decisions happen, <b>BUT</b> the standalone <code>WP_TOP_KPI_CASH</code> button was hogging <code>WP_TOP_BAR</code> space away from the rest of my plant stats, <b>THEREFORE</b> relocate Cash Balance into a sleek 3-column hero grid (<code>GEN</code> | <code>DEMAND</code> | <code>CASH BALANCE</code>) inside <code>WP_PLANT_STATS_CARD</code> with auto-scaled tabular digits and zero added vertical height—my nine-figure balance deserves front-row seating!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Low
- **Details:** Decluttered `WP_TOP_BAR` by removing the standalone `WP_TOP_KPI_CASH` button and relocated live **Cash Balance (USD)** into Row 1 of `WP_PLANT_STATS_CARD` as an approved **3-column hero grid** (`GEN` | `DEMAND` | `CASH BALANCE`, `1* : 1* : 1.28*`) with zero added vertical height: (1) displays `Consolas` tabular `CashDisplay` (auto-scaled via `Viewbox StretchDirection="DownOnly"` for 8–9 figure late-game balances at `1260px`) paired with live net hourly cashflow (`+$X/hr` / `-$X/hr`); (2) enforces exception-only dark-board highlighting (quiet slate when `>= $250,000` or offline standby, Amber under `$250,000`, Red when overdrawn `< $0`, neutral hover lift) and opens `FinancialReportWindow` on click; (3) wired into the SCADA boot-hydration reveal sequence alongside `WP_PLANT_STAT_GEN` and `WP_PLANT_STAT_DEMAND`; and (4) upgraded the offline Help Guide mockup (`docs/help/operations-overview-guide.html`) to match the 3-column hero row with live Cash presets/slider and an interactive numbered **UX Element Key** (matching `docs/help/turbine-summary-card-guide.html`), plus synced `UiWalkthroughCatalog.cs`, `ControlRoomHelpWindow.xaml`, `tools/demo-screenshots/manifests/tutorial-ready.json`, `README.md`, and `site/features.html`.
- **Technical Notes:** Added `CashBalanceMetrics` and `PlantOverviewMetricsCalculator.ComputeCashBalance(snapshot, isStandby)` in `src/ui/Helpers/PlantOverviewMetricsCalculator.cs`; wired ViewModel properties in `src/ui/ViewModels/ScadaMainViewModel.cs`; updated `src/ui/MainWindow.xaml(.cs)`, `src/ui/Helpers/UiWalkthroughCatalog.cs`, `src/ui/ControlRoomHelpWindow.xaml`, `docs/help/operations-overview-guide.html`, `tools/demo-screenshots/manifests/tutorial-ready.json`, `README.md`, `site/features.html`, and added `CashBalanceHeroTile_ComputesFormattingRateAndExceptionSeverity_AndRelocatesOutOfTopBar` in `tests/WindPark.UI.Tests/PlantOverviewAndDashboardsTests.cs`. Verified with `validate.py`, Release build (`0w/0e`), and `364/364` tests passing (`269/269` `WindPark.Tests` + `95/95` `WindPark.UI.Tests`).

### ✅ `[BL-065]` Equipment Inspections, Safety Compliance & Maintenance Tracker (`Inspections` Tab)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Don't even start with the alarm horns—I want one calm, organized place to track 30-day turbine compliance, 90-day anti-ice/HVAC/yaw/diesel tests, and 720-hour service windows without getting nagged, <b>BUT</b> operators had no dedicated compliance schedule view free of noisy SCADA pop-ups, <b>THEREFORE</b> add a pure-operator <b><code>Inspections</code></b> tab (<code>WP_TAB_INSPECTIONS</code>) with capability-gated cycles, zero ghost hardware, and zero alarms—let me run preventive maintenance like a civilized genius!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** ⚪ Low
- **Approximate Effort:** Medium
- **Details:** Added a calm, pure-operator **`Inspections`** tab (`WP_TAB_INSPECTIONS`) on `WP_TABS_CARD` immediately after `Work Orders` that generates zero SCADA alarms and zero calls to action: (1) **Core Engineered Cycles (Capability-Gated, Zero Ghost Hardware):** automatically projects per-turbine 30-day routine compliance, 90-day blade anti-ice heater / nacelle HVAC / storm yaw backup battery tests (and 720 hr runtime service windows where installed or retrofitted), plus `SUB-001` 90-day backup diesel load test and 720 hr service; (2) **Unified 5-Column DataGrid (`WP_INSPECTIONS_GRID`):** `Location`, `Description`, `Type` (`Safety`, `Maintenance`, `Other`), `Last Test` (elapsed days or metered runtime hours), and `Due` (remaining days/hours or overdue status), sorted soonest-due first with numeric column sorting and Type / `Group Fleet Sweeps` / `Due Soon Only` / Search filters; (3) **Double-Click Detail & Pre-Filtered Dispatch:** double-clicking any built-in or grouped `FLEET (N)` row opens `InspectionDetailWindow` (showing full cycle metrics, active open work order info, fleet unit breakdown when grouped, neutral **`Dispatch & Ticketing...`** launcher opening `DispatchOrderWindow` pre-filtered to that asset/fleet sweep, and **`View Turbine Details...`** / **`BESS & Switchyard...`** jump); double-clicking any custom row opens `InspectionTrackerDialog` in Edit mode with **`Log Completed Today`**, **`Dispatch & Ticketing...`**, full schedule editing, and confirmed Tier-1 Red **`Delete`**; and (4) **Floating Lower-Right `+` Button (`WP_INSP_ADD_BTN`):** matches `Operational Log`, letting operators add custom trackers for any plant location, `SITE-WIDE`, or all commissioned turbines at once, with automatic `Last Test` reset upon matching `WORK_ORDER_COMPLETED` (and completed `SITE-WIDE` master sweeps) persisted backward-compatibly in `SaveSessionBuffers`.
- **Technical Notes:** Updated `schemas/runtime/save-game.schema.json`, `src/persistence/SaveGameModels.cs`, `src/adapters/Session/ISimulationSessionHost.cs`, `src/adapters/Session/SimulationSessionHost.cs`, `src/ui/MainWindow.xaml(.cs)`, and `src/ui/ViewModels/ScadaMainViewModel.cs`; added `src/contracts/Runtime/InspectionTrackerModels.cs`, `src/ui/Helpers/InspectionTrackerCatalog.cs`, `src/ui/InspectionDetailWindow.xaml(.cs)`, `src/ui/InspectionTrackerDialog.xaml(.cs)`, `tests/InspectionTrackerSessionTests.cs`, and `tests/WindPark.UI.Tests/InspectionTrackerTests.cs`. Verified with `validate.py`, Release build (`0w/0e`), and `361/361` tests passing (`269/269` `WindPark.Tests` + `92/92` `WindPark.UI.Tests`).

### ✅ `[BL-084]` Selected Turbine Summary Card (`WP-DETAIL-CARD`) Cleanup & Authentic Telemetry Alignment

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Get that arcade junk off my console—the Selected Turbine Summary card should read like an authentic industrial SCADA panel matching <code>BL-068</code>, <b>BUT</b> it was cluttered with confusing video-game metrics like <code>Plant Avail</code> and awkward header alignment, <b>THEREFORE</b> clean up <code>WP-DETAIL-CARD</code> with a crisp <code>TURBINE // {ID} - {NAME}</code> header, strip non-realistic metrics, and align the Operational State badge with an exception-only alarm pill—this is a serious wind plant, not a pinball machine!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Low
- **Details:** Decluttered the right-rail Selected Turbine Summary card (`WP_DETAIL_HEADER_BLOCK` / `WP_DETAIL_TELEMETRY_BOX`) in `MainWindow.xaml` to match `BL-068`'s crisp visual language and removed non-realistic video-game metrics across both the summary card and `TurbineDetailWindow`: (1) updated header identity to **`TURBINE // {ID} - {NAME}`** (with clean ellipsis truncation for long custom/OEM names), removed confusing `WP_DETAIL_AVAILABILITY` (`Plant Avail`), and aligned the Operational State badge + exception-only active alarm pill (`⚠ N`) on the right; (2) upgraded **Active Output vs. Rated Capacity** (`2.84 / 3.5 MW`) to a clean clickable hero bar (`WP_DETAIL_OUTPUT_CARD`) with zero artificial `Health %` or `Wear 1.22x` spoilers; (3) retained prominent **Live Status & Active Command Transition** bar (with gentle teal pulse while executing transitions) and **Exception-Only Hazard Banner** (now also surfacing PLC Comms Loss, Nacelle Moisture alerts, and compromised weather seals); (4) replaced dense component-temp/seal/exposure/last-service lines with a compact 3-tile **Basic Live Telemetry** row (`LOCAL WIND`, `ROTOR SPEED`, `BLADE PITCH` switching to `---` on PLC loss) plus quiet-slate **Safety Interlock Pills** (`BRK`, `LOTO`, `PLC`) next to `View Details...`; (5) replaced `UNIT HEALTH` in `TurbineDetailWindow`'s top 6-KPI strip with **`BREAKER / PLC`** and scrubbed explicit wear-multiplier wording from `WindExposureNote`; and (6) archived a 100% offline interactive Help Guide with numbered UX Element Key at `docs/help/turbine-summary-card-guide.html` for `BL-083`.
- **Technical Notes:** Updated `src/ui/MainWindow.xaml`, `src/ui/MainWindow.xaml.cs`, `src/ui/ViewModels/ScadaMainViewModel.cs`, `src/ui/TurbineDetailWindow.xaml`, `src/ui/ViewModels/TurbineDetailViewModel.cs`, and `src/ui/Helpers/UiWalkthroughCatalog.cs`; added `docs/help/turbine-summary-card-guide.html` and tests in `tests/WindPark.UI.Tests/PlantOverviewAndDashboardsTests.cs`. Verified with `validate.py`, Release build (`0w/0e`), and full test suite.

### ✅ `[BL-068]` Plant-Wide Operations Overview Hero KPI Redesign, Live Moving-Pip Power Balance & Unified 4-Tab Plant Dashboards

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Look, I want to glance at my right-rail <code>PLANT-WIDE OPERATIONS</code> card and immediately bask in how much power my empire is cranking out, <b>BUT</b> right now <code>WP_PLANT_STATS_CARD</code> is buried under cryptic abbreviations and duplicated <code>Site &amp; Ops</code> clutter with nowhere decent to check historical trends, <b>THEREFORE</b> blow up <code>WP_PLANT_STAT_GEN</code> and <code>WP_PLANT_STAT_DEMAND</code> into crisp <code>23px</code> hero numbers with a live moving-pip power balance and give me a unified 4-tab <code>PlantDashboardsWindow</code> so I can admire my genius in plain English!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Overhauled the right-rail **`PLANT-WIDE OPERATIONS`** card (`WP_PLANT_STATS_CARD`) into a clean, high-readability Hybrid 1 + Layout 1B telemetry surface and introduced a unified 4-tab **`PlantDashboardsWindow`** for historical trends and plain-English metric breakdowns: (1) **Decluttered Hero KPIs:** elevated **Generation** (`WP_PLANT_STAT_GEN`) and **Grid Demand** (`WP_PLANT_STAT_DEMAND`) to crisp `23px` tabular numerals with zero cryptic abbreviated subtext, retiring the duplicated `Site & Ops`, `Fleet Status`, and `BESS & Aux` tiles; (2) **Live Moving-Pip Power Balance (`WP_PLANT_STAT_BALANCE`):** dynamic `▼ GEN` and `▲ DEM` pips moving across the megawatt scale with **Teal** profitable surplus, **Red Zebra Stripes** + `OVER-PROD (LOSS)` badge when exporting surplus into negative spot pricing, and **Sky-Blue Zebra Stripes** during grid demand deficits; (3) **Full-Width Split-Color Market Price Card (`WP_PLANT_STAT_MARKET`):** compact header + edge-to-edge 2-hour price chart that smoothly splits color across the `$0` break-even axis with zero jump, keeping restrained exception borders (only the Market Price card border turns red during negative-LMP troughs, while `12/12 ONLINE`, Power Balance, and the bottom Status Strip stay calm unless actual equipment/grid/BESS exceptions occur); (4) **Slim Clickable Status & Exception Strip (`WP_PLANT_STAT_SWITCHYARD_BAR`):** summarizes Switchyard, BESS, Aux Bus, and real operational exceptions in one line and opens `BessGridControlWindow` on click; (5) **Unified 4-Tab `PlantDashboardsWindow`:** clicking any hero card, the balance bar, or **`Dashboards...`** opens `Generation & Fleet`, `Grid Demand & BESS`, `Market & Prices`, or `Financials & P&L` with `2H / 24H / 7D / 30D` ranges backed by bounded multi-resolution session historians (`1m` / `15m` / `60m`) and bi-directional cross-links to the standalone `FinancialReportWindow` ledger; and (6) archived an offline interactive operator guide at `docs/help/operations-overview-guide.html` for future `BL-083` Help Hub integration.
- **Technical Notes:** Extended `schemas/runtime/scada-snapshot.schema.json`, `HistorianSample` (`ScadaSnapshot.cs`), `SaveSessionBuffers` (`SaveGameModels.cs`), `ISimulationSessionHost`, and `SimulationSessionHost` (bounded `120 × 1m`, `96 × 15m`, `168 × 60m` rollups); added `PlantOverviewMetricsCalculator.cs`, `PlantOverviewVisualRenderer.cs`, `PlantDashboardChartRenderer.cs`, `PlantDashboardsViewModel.cs`, and `PlantDashboardsWindow.xaml(.cs)`; updated `MainWindow.xaml(.cs)`, `ScadaMainViewModel.cs`, and `FinancialReportWindow.xaml(.cs)`. Verified by `PlantOverviewAndDashboardsTests`, `validate.py`, Release build (`0w/0e`), and full test suite.

### ✅ `[BL-082]` Streamlined Default "Short" Interactive UI Walkthrough Flows & "Disable All Tours" Confirmation

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Alright, I want new operators to learn my glorious SCADA console without falling asleep at the keyboard, <b>BUT</b> forcing them through 35 bloated walkthrough steps across every single screen feels like a hostage situation with no quick exit, <b>THEREFORE</b> trim the default tours down to 26 snappy steps—just 5 on <code>main-console</code> and 2 to 3 per sub-panel—and add a <code>Disable All Tours</code> confirmation so experienced geniuses like me don't have to click <code>NEXT</code> all afternoon!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Low
- **Details:** Streamlined the default first-time interactive spotlight walkthroughs across all 9 UI surfaces from 35 steps down to **26 crisp, scannable steps** so initial onboarding is fast and non-tedious (while deeper opt-in walkthroughs and targeted element spotlights are planned under `BL-083`): (1) **Main Console (`main-console`):** condensed from 8 steps to **5 steps** (`WP_TOP_BAR`, `WP_ALARMS_PANEL`, `WP_MAP_CARD`, `WP_TABS_CARD`, `WP_PLANT_STATS_CARD`); (2) **All 8 Operational Sub-Panels:** condensed to **2–3 focused steps** each (`TurbineDetailWindow`, `BessGridControlWindow`, `DispatchOrderWindow`, `FarmExpansionWindow`, `GlobalFeatheringWindow` = 3 steps each; `FinancialReportWindow`, `AlertsManagementWindow`, `CrewResourceStatusWindow` = 2 steps each) with tight 1–2 sentence Instructional copy; and (3) added a **"Disable All Tours"** button in the walkthrough callout card footer alongside `SKIP` and `NEXT`/`FINISH` that opens a styled `ConfirmActionDialog` (standard Purple `PROCEED` / neutral `CANCEL` chrome) explicitly pointing players to **MENU → Settings → Plant & Simulation → UI Walkthroughs** (and **Reset Walkthroughs**) to re-enable or replay walkthroughs later, persisting `Walkthrough.Enabled = false` only upon confirmation.
- **Technical Notes:** Updated `src/ui/Helpers/UiWalkthroughCatalog.cs`, `src/ui/Helpers/UiWalkthroughOverlay.cs` (`UiWalkthroughSession.TryDisableAllTours`, `UiWalkthroughCoordinator` confirmation copy constants, `ScadaButtonStyle` footer styling, widened `396px` crisp card), and `tests/WindPark.UI.Tests/UiWalkthroughTests.cs` (enforcing `4–5` main / `2–3` sub-panel step counts, concise body bounds, static XAML `x:Name` parity, Instructional voice checks, and cancel/accept confirmation coverage). Verified with `validate.py`, `dotnet build WindPark.sln -c Release` (`0w/0e`), and `347/347` tests passing.

### ✅ `[BL-079]` Monitor-Aware Maximized Startup, Auto Window State Persistence & `--fixed-screen-size=WxH` CLI Override

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Excuse me, when I fire up my control room I expect <code>MainWindow</code> to fill my glorious monitor like a proper command center, <b>BUT</b> right now it stubbornly opens in a tiny fixed <code>1540x880</code> box and immediately forgets where I put it every time I close the app, <b>THEREFORE</b> launch maximized on standard displays, neatly centered at 90% height on ultrawides, automatically remember my <code>IsMaximized</code> and <code>RestoreBounds</code> window state, and throw in <code>--fixed-screen-size=WxH</code> for whenever QA needs to boss the resolution around!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Low
- **Details:** Replaced the fixed `1540×880` windowed startup with monitor-aware smart defaults, automatic window-state persistence (with zero extra Settings menu clutter), and a CLI troubleshooting override: (1) on first launch or after `--clean-start`, `MainWindow` launches **Maximized** on standard/laptop displays (`<= 2560` DIPs wide) and centered at ~90% height windowed on ultrawide monitors (`> 2560` DIPs wide); (2) on close, interactive launches automatically persist `IsMaximized` and `RestoreBounds` (`Width`, `Height`, `Left`, `Top`) in `user-settings.json` (v1.5.0) and restore them on subsequent launches with multi-monitor off-screen clamping; (3) added `--fixed-screen-size=WxH` (standard Width × Height, e.g., `--fixed-screen-size=1600x900`) so players troubleshooting large/multi-monitor setups can force an exact centered windowed size (clamped >= `1260×720`) without overwriting saved window preferences; and (4) kept `--capture-screenshots` deterministic dimensions completely untouched.
- **Technical Notes:** Updated `src/adapters/Session/LaunchOptions.cs`, `src/ui/Audio/UserSettingsModels.cs`, `src/ui/MainWindow.xaml.cs`, and `src/app/App.xaml.cs`; added `src/ui/Helpers/MainWindowPlacementHelper.cs`. Verified by `LaunchOptionsTests` and `MainWindowPlacementTests` (`345/345` tests passing, `validate.py` clean, Release build `0w/0e`).

### ✅ `[BL-081]` Plant Emergency Shutdown V2: Top Red Status Banner, ANSI S3.41 Klaxon, Ordered 8-Step Sequence, Global Interlocks & 7-Area Safety Inspection

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Seriously, guys—when I slam the emergency shutdown button, everybody in this facility needs to <i>know</i> I mean business, <b>BUT</b> right now a plant emergency feels way too polite and doesn't force a proper lockout-and-inspection drill before people try flipping switches again, <b>THEREFORE</b> slap a massive full-width red <code>WP_EMERGENCY_BANNER</code> across the top of the screen, blast a Priority <code>P11</code> <code>GENERAL_EVACUATION_ALARM</code> klaxon in exact ANSI S3.41 temporal-3 cadence, and enforce an ordered 8-step shutdown with global interlocks and a 7-area safety inspection before anyone dares touch <code>RESET EMERGENCY SYSTEM</code>!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** High
- **Details:** Upgraded Plant Emergency Shutdown into an unmistakable, strictly sequenced utility emergency workflow: (1) immediate full-width red top-of-window status banner (`WP_EMERGENCY_BANNER`, Row 0 above `WP_TOP_BAR`) showing live emergency/isolation/inspection phase until `RESET EMERGENCY SYSTEM` clears it; (2) new Priority `P11` `GENERAL_EVACUATION_ALARM` two-tone discordant electronic klaxon (`520 Hz + 735 Hz`) synthesized in exact **ANSI S3.41** temporal-3 cadence (`0.5 s ON, 0.5 s OFF, 0.5 s ON, 0.5 s OFF, 0.5 s ON, 1.5 s OFF = 4.0 s`), triggering immediately upon confirmation even when paused and repeating until silenced or acknowledged; (3) strictly ordered, step-gated 8-step `PlantEmergencyPhase` state machine emitting chronological SCADA alarms (`CRITICAL EMERG-400` → evacuation/shelter → `INFO EMERG-102` BESS IDLE wait → `WARNING EMERG-101` turbines Spin-Down / Park wait → `WARNING EMERG-103` isolate electrical stations wait → `INFO EMERG-104` normalize turbine controls → `INFO EMERG-105` plant-wide safety inspection required); (4) immediate Plant Crew evacuation (projects fail with abandonment equipment-damage risk on `IN_PROGRESS` work, dispatched field crews immediately show `RETURNING` to bay), External Contractors shelter in place (`CONTRACTOR_SHELTER_IN_PLACE`), and 911 responses continue uninterrupted; (5) natural 125 V DC UPS -> ATS backup diesel auto-start (zero forced start, honoring normal fuel/service/test rules); (6) global emergency interlocks rejecting turbine starts (`INFO EMERG-202`) and breaker closes / BESS energize / ramp-in (`INFO EMERG-203`); (7) manual-dispatch 7-area sequential **Plant-Wide Safety Inspection** (`pw-plant-emergency-safety-inspection`) adapted for onshore vs. offshore Virginia maps (5-10 min random visual inspection per area + realistic travel time, auto-failing with `SAFE-301` if active 911 responses or major safety hazards exist in any inspected area, unlocking `RESET EMERGENCY SYSTEM` only after all 7 areas pass with `SAFE-100`); and (8) complete removal of `FLEET EMERGENCY` (`WP_GFEATH_SUP_EMERGENCY`) from `GlobalFeatheringWindow` so only `PLANT EMERGENCY` initiates plant-wide emergency operations.
- **Technical Notes:** Updated `schemas/domains/plant-bess-grid.schema.json`, `schemas/domains/work-emergency.schema.json`, `data/dispatch/dispatch-catalog.json`, `src/contracts/Domains/DomainStates.cs`, `src/persistence/SaveGameMigrator.cs`, `src/engines/plant-bess-grid/PlantBessGridEngine.cs`, `src/engines/turbine-subsystems/TurbineSubsystemsEngine.cs`, `src/engines/weather-site/WeatherSiteEngine.cs`, `src/engines/work-fleet-emergency/WorkFleetEmergencyEngine.cs`, `src/adapters/Session/SimulationSessionHost.cs`, `src/ui/Audio/ScadaAudioSoundId.cs`, `src/ui/Audio/ScadaPcmToneSynthesizer.cs`, `src/ui/Audio/ScadaAlarmAudioClassifier.cs`, `src/ui/Audio/ScadaAudioService.cs`, `src/ui/MainWindow.xaml`, `src/ui/ViewModels/ScadaMainViewModel.cs`, `src/ui/GlobalFeatheringWindow.xaml`, `src/ui/ViewModels/GlobalFeatheringViewModel.cs`, and `src/ui/Helpers/WorkOrderStatusFormatter.cs`. Verified by `PlantEmergencyShutdownTests` (onshore 8-step chronology, global interlocks, natural UPS->ATS diesel start & blackout, 7-area failure & clean pass, offshore 7-area route), `ScadaAudioTests` (exact 4.000 s ANSI S3.41 PCM envelope & immediate paused trigger), `ImmediateUiFeedbackTests`, `TurbineSupervisoryInterlocksAndFleetTests`, and `WorkOrderStatusFormatterTests` (`337/337` tests passing, `validate.py` clean, Release build `0w/0e`).

### ✅ `[BL-077]` Interactive Spotlight UI Walkthrough & First-Time Sub-Panel Orientation System

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Hey, not everybody was born a natural SCADA prodigy like me and they need an actual guided tour of the console, <b>BUT</b> waiting around on a massive held training academy leaves first-time players staring blankly at buttons and sub-panels wondering what anything does, <b>THEREFORE</b> build a lightweight <code>UiWalkthroughAdorner</code> spotlight overlay with dimmed cutout veils, <code>#2DD4BF</code> highlight frames, and viewport-clamped callouts that auto-launches an 8-step Main Console Quick Start and greets players the first time they open each operational sub-panel!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** High
- **Details:** Built a lightweight, reusable interactive spotlight UI walkthrough overlay (`UiWalkthroughAdorner` + `UiWalkthroughSession` + `UiWalkthroughCoordinator` + `UiWalkthroughCatalog`) standalone from the held `BL-055` Operator Training Program: (1) dimmed cutout veil + thick `#2DD4BF` spotlight outline with adjacent viewport-clamped framed callout cards (`NEXT` / `FINISH` / `SKIP` + `Enter`/`Esc` shortcuts); (2) 8-step Main Console Quick Start walkthrough auto-launching after first career SCADA link-up hydration; (3) dedicated first-time walkthroughs across all 8 major sub-panels (`TurbineDetailWindow`, `BessGridControlWindow`, `DispatchOrderWindow`, `FarmExpansionWindow`, `GlobalFeatheringWindow`, `FinancialReportWindow`, `AlertsManagementWindow`, `CrewResourceStatusWindow`, 35 total steps) with automatic ancestor `ScrollViewer` scrolling before highlighting off-screen controls; (4) automatic simulation pause on walkthrough start with exact prior pause-state restoration on finish, skip, or window close; (5) persisted `WalkthroughPreferences` (`Enabled`, `CompletedSurfaceIds[]`) in `user-settings.json` (v1.4.0, reset by `--clean-start`), Settings toggle + **"Reset Walkthroughs"** control in `PlantSettingsSection`, and automatic suppression in `--demo-mode` / `--capture-screenshots` / `--stress-test`.
- **Technical Notes:** Added `src/ui/Helpers/UiWalkthroughCatalog.cs` and `src/ui/Helpers/UiWalkthroughOverlay.cs`; updated `src/ui/Audio/UserSettingsModels.cs`, `src/ui/ViewModels/PlantSettingsViewModel.cs`, `src/ui/Settings/PlantSettingsSection.xaml`, `src/ui/MainWindow.xaml.cs`, and `src/app/App.xaml.cs`. Verified by `UiWalkthroughTests` (including static verification that all 35 target `x:Name` elements exist across all 9 XAML files, copywriter Instructional voice checks, auto-pause/restore, and Settings reset), `264/264` `WindPark.Tests`, `70/70` `WindPark.UI.Tests` (`334/334` total), `validate.py`, and Release build `0w/0e`.

### ✅ `[BL-067]` Remove Legacy Top-Bar Global Posture Dropdown (`WP-TOP-POSTURE-COMBO`) & Decouple Stuck-Loop Paths

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Okay, hold everything—I want a clean, dead-simple top bar that doesn't trap my entire plant in some bogus stuck state, <b>BUT</b> that pointless legacy <code>GLOBAL POSTURE:</code> dropdown (<code>WP_TOP_POSTURE_COMBO</code>) is still taking up precious space while <code>FORCE_GRID_BLACKOUT</code> keeps latching a sticky <code>EMERGENCY_PLANT_TRIP</code> that jams real utility blackouts, <b>THEREFORE</b> rip out the posture dropdown completely, decouple grid blackouts onto clean <code>UtilityBlackoutActive</code> and open <code>SUB-001</code> logic, and auto-normalize old saves so my control room stops gaslighting itself!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Low
- **Details:** Removed the redundant top-bar **`GLOBAL POSTURE:`** dropdown (`WP_TOP_POSTURE_LABEL` and `WP_TOP_POSTURE_COMBO`) and retired player-selected `PlantPosture` switching across `MainWindow`, `ScadaMainViewModel`, and `DebugControlsWindow`, while eliminating both stuck-loop risks: decoupled `FORCE_GRID_BLACKOUT` in `PlantBessGridEngine` from setting a sticky `EMERGENCY_PLANT_TRIP` (matching real utility blackouts via `UtilityBlackoutActive` + open `SUB-001`), and added automatic normalization in `SaveGameMigrator.cs` so legacy saves in `STORM_HIGH_WIND_SAFE_MODE`, `CURTAILMENT_GRID_HOLD`, or orphaned `EMERGENCY_PLANT_TRIP` upgrade cleanly to `NORMAL_AUTO_DISPATCH` (while preserving active `BL-076` `PlantEmergencyActive` holds).
- **Technical Notes:** Updated `src/engines/plant-bess-grid/PlantBessGridEngine.cs`, `src/persistence/SaveGameMigrator.cs`, `src/ui/MainWindow.xaml(.cs)`, `src/ui/ViewModels/ScadaMainViewModel.cs`, `src/ui/DebugControlsWindow.xaml`, `src/ui/Rendering/PlantGridDiagramRenderer.cs`, `tools/demo-screenshots/manifests/tutorial-ready.json`, `tests/WindPark.UI.Tests/ImmediateUiFeedbackTests.cs`, and added `tests/LegacyPostureMigrationTests.cs`. Verified by `264/264` `WindPark.Tests`, `68/68` `WindPark.UI.Tests` (`332/332` total), `validate.py`, and `0w/0e` build.

### ✅ `[BL-080]` Plain-English Work Order Status Messages & Stuck-Job Blocker Diagnostics

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Do I look like a robot who speaks <code>SCREAMING_SNAKE_CASE</code>—I want to know <i>why</i> my crews are sitting around doing nothing, <b>BUT</b> right now <code>WP_WORKORDERS_GRID</code> dumps seven completely different blockers including active plant faults and spinning rotors into one useless <code>WAITING_WEATHER_GATE</code> label while six other stalls sit there silently, <b>THEREFORE</b> replace every raw status string with a plain-English <code>WorkOrderStatusReason</code> catalog that calls out exact blockers like <code>Held: Active Plant Fault</code>, <code>Waiting: Rotor Stopped</code>, and <code>Security Lockdown Hold</code> so I know <i>exactly</i> who to yell at!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Medium
- **Details:** Replaced all raw internal `SCREAMING_SNAKE_CASE` work-order status strings across `WP_WORKORDERS_GRID`, `WorkOrderDetailWindow`, and `TurbineDetailWindow` with a unified plain-English, fact-based SCADA status catalog backed by deterministic engine classification (`WorkOrderStatusReason`): separates all 7 formerly collapsed `WAITING_WEATHER_GATE` causes (including non-weather `Held: Active Plant Fault` and `Waiting: Rotor Stopped` for blade drone surveys), all 6 silent `QUEUED` / `IN_PROGRESS` / `LOTO_ISOLATION` stalls (`Security Lockdown Hold`, `Weather Hold: Wind Gusts`, `Queued: Crews Busy`, `Queued: Crews Resting`, `Waiting: Phase X/Y`), `BL-076` `Mandatory Safety Hold` / `Emergency Hold`, parts/crane logistics, and terminal cancel/abort reasons. Strictly enforces operator-competency rules (zero ETA/countdown text in tooltips/status strings, zero specific LOTO target IDs or LOTO action clues on held states, and scrubbed legacy `GateBlockedReason` strings on Capital Expansion & Plant-Wide Masters).
- **Technical Notes:** Updated `schemas/domains/work-emergency.schema.json`, `.agents/skills/schema-work-emergency/SKILL.md` (`0.23.0`), `DomainStates.cs` (`WorkOrderStatusReason`), `WorkFleetEmergencyEngine.cs` (`ClassifyActiveWorkOrderStatusReasons` + scrubbed capital/master blockers), created `src/ui/Helpers/WorkOrderStatusFormatter.cs`, and wired `MainWindow.xaml` (`Segoe UI` SemiBold `Status` cell + `RowToolTip`), `ScadaMainViewModel.cs`, `WorkOrderDetailViewModel.cs`, and `TurbineDetailViewModel.cs`. Verified by `WorkOrderStatusDiagnosticsTests`, `WorkOrderStatusFormatterTests`, `259/259` `WindPark.Tests`, `68/68` `WindPark.UI.Tests` (`327/327` total), `validate.py`, and `0w/0e` build.

### ✅ `[BL-076]` Plant Emergency Shutdown Overhaul, 30-Minute Safety Hold & Reset Workflow

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Listen closely—when I hit <code>PLANT EMERGENCY</code>, I want an authentic, controlled utility shutdown with a real paper trail, <b>BUT</b> right now hitting emergency stop either feels half-baked or risks trashing my own turbines with violent brake fires and messy per-unit lockouts, <b>THEREFORE</b> rebuild plant emergency shutdown across all four engines with a <code>CRITICAL</code> <code>EMERG-400</code> annunciator alarm, a mandatory 30-minute safety hold, controlled turbine spin-down that preserves existing LOTO, and a clean <code>EMERG-100</code> through <code>EMERG-401</code> audit trail all the way to reset!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** High
- **Details:** Rebuilt operator-initiated **`PLANT EMERGENCY`** shutdown and recovery across all 4 operational engines with full SCADA audit trail alarms (`EMERG-400`, `EMERG-101..107`, `EMERG-201`, `EMERG-401`, `EMERG-100`): (1) immediate `CRITICAL` `EMERG-400` annunciator alarm documenting the mandatory 30-minute safety hold and reset instructions (codified as explicit carve-out in `.agents/skills/copywriter-style-guide/SKILL.md` `0.1.9`); (2) controlled turbine Spin-Down / Park without mechanical brake-fire or per-unit `EmergencyStopLockout` (strictly preserving existing LOTO locks, adding zero new LOTO locks, and taking zero yaw/wake-steering actions); (3) BESS placed into `IDLE`, all electrical isolation breakers opened, and automatic Emergency Backup Diesel Generator start (falling into `DE_ENERGIZED` station aux blackout + `EMERG-401` if unfueled or unserviced); (4) active Plant Crew work orders cancelled, External Contractor & Capital jobs placed on `EMERGENCY_HOLD` (resuming cleanly upon reset), 911 Emergency Services dispatches kept untouched, and newly queued orders held until reset; (5) fleet normalization (blade heaters `OFF`, nacelle vents `SMOKE_RECIRC`, active cooling `ECO_OFF`, OEM feathering `BALANCED_NOMINAL`, ice-throw off, wildlife `MANUAL`, shadow flicker off); and (6) mandatory 30-minute safety hold locking reset until `WP_ACT_PLANT_EMERGENCY` transitions from `SAFETY HOLD (Xm)` to **`RESET EMERGENCY SYSTEM`**.
- **Technical Notes:** Updated `schemas/common/command-envelope.schema.json`, `schemas/domains/plant-bess-grid.schema.json`, `schemas/domains/work-emergency.schema.json`, paired skills (`schema-common` `0.29.0`, `schema-plant-bess-grid` `0.20.0`, `schema-work-emergency` `0.22.0`), `UnitsAndIds.cs`, `DomainStates.cs`, `DispatchContracts.cs`, `SimulationSessionHost.cs`, `PlantBessGridEngine.cs`, `TurbineSubsystemsEngine.cs`, `WeatherSiteEngine.cs`, `WorkFleetEmergencyEngine.cs`, `MainWindow.xaml`, `ScadaMainViewModel.cs`, and `WorkOrderDetailViewModel.cs`. Verified by `PlantEmergencyShutdownTests`, `254/254` `WindPark.Tests`, `65/65` `WindPark.UI.Tests` (`319/319` total), `validate.py`, and `0w/0e` build.

### ✅ `[BL-078]` Map Selector Clear Selection State & Purple-to-Proceed Visual Linking

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Whoa, back up—nobody picks my wind plant's state for me before I've even looked at the map, <b>BUT</b> right now <code>MapSelectorDialog</code> pre-selects a location by default and leaves the <code>PROCEED</code> button awkwardly decoupled from whichever state card I actually clicked, <b>THEREFORE</b> open with <code>SelectedMap = null</code> and <code>PROCEED</code> disabled with a clear tooltip, then light up whichever US-state card I choose with a bold <code>#A855F7</code> purple border linked straight to the purple-outlined <code>PROCEED</code> button—and yeah, keep Texas at the top where beginners can find it!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Low
- **Details:** Updated `MapSelectorDialog` and `MapSelectorViewModel` to open with no map pre-selected (`SelectedMap = null`) and `PROCEED` disabled/greyed out with a clear disabled tooltip (`"Select a US-state wind power plant location to proceed."`). Selecting any US-state map card now highlights it with a `2.2px` Purple (`#A855F7`) border and subtle `#231836` fill directly linked to activating the Purple-outlined **`PROCEED`** button, while preserving Texas (`BEGINNER`) at the top of canonical difficulty order.
- **Technical Notes:** Updated `src/ui/ViewModels/MapSelectorViewModel.cs`, `src/ui/MapSelectorDialog.xaml`, `.agents/skills/ui-style-guide/SKILL.md` (`0.2.4`), and `tests/WindPark.UI.Tests/MapSelectorViewModelTests.cs`. Verified by `65/65` `WindPark.UI.Tests`, `validate.py`, and `0w/0e` build.

### ✅ `[BL-057]` At-Scale Stress-Test Mode, Performance Telemetry Profiler & System-Requirements Benchmark

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />I refuse to ship a wind empire simulator that chokes the second I build a glorious 48-turbine mega-plant, <b>BUT</b> right now I have no repeatable way to hammer all 8 feeders, 420 controllers, and 2,638 physical sensors at full speed to see if my frame rate melts, <b>THEREFORE</b> wire up a hidden developer-only <code>--stress-test</code> mode in both <code>WindPark.Headless</code> and <code>WindPark.App.exe</code> using <code>FULL_48_SCALE</code> on Nebraska with 16 crews and a <code>$1T</code> war chest so I can benchmark peak performance without cluttering the normal player UI!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** ⚪ Low
- **Approximate Effort:** Medium
- **Details:** Built hidden developer-only `--stress-test` execution across both `WindPark.Headless` (`--stress-test [--ticks N] [--seed S] [--out <dir>]`) and `WindPark.App.exe` (`--stress-test [--seed S] [--speed 100] [--out <dir>]`, bypassing startup menus/autosave and never exposed in normal player UI). Reuses `ScenarioBuildoutHelper.CreateScaledWorld` (`FULL_48_SCALE` on `nebraska-great-plains`: 48 turbines across 8 MV feeders, 420 supervised OT controllers, 2,638 single-value physical sensors, Tier-4 substation, full BESS racks, 16 plant crews, `$1T` cash), bypasses `chaosHoldDays`, enqueues concurrent non-LOTO work orders + perimeter responder dispatch + convective weather + BESS `AUTO_PLANT_BALANCE` + 25 seeded `USR-*` alerts/watchlist entries, and profiles per-engine `p50/p95/p99/max` tick latency, `ScadaSnapshotProjector` latency, WPF `CompositionTarget.Rendering` frame delta, working-set/heap/GC progression, ring-buffer ceilings, and host hardware specs into JSON/CSV reports under gitignored `dist/stress-reports/`.
- **Technical Notes:** Added `src/core/Diagnostics/StressTestProfiler.cs` and `src/adapters/Demo/StressTestScenarioBuilder.cs`; updated `LaunchOptions.cs`, `SimulationOrchestrator.cs` (zero-overhead-when-disabled `enableTickProfiling`), `src/headless/Program.cs`, `src/app/App.xaml.cs`, and `tests/Security/PropertyBasedFuzzTests.cs`. Verified by `StressTestScaleAndBoundsTests`, live headless 48-turbine benchmark (`351.9 ticks/s`, `p50=1.902 ms/tick`, 420 controllers / 2,638 sensors, `RingBuffersBounded=True`), `251/251` `WindPark.Tests`, `64/64` `WindPark.UI.Tests` (`315/315` total), `validate.py`, and Release build `0w/0e`.

### ✅ `[BL-054]` Polished Startup Experience: Single-Instance Guard, Opening Title Audio, Standby SCADA Backdrop & Staggered "Plant Coming Online" Sequence

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Come on, guys—launching my SCADA control room should feel like booting up a billion-dollar power utility, <b>BUT</b> right now clicking the icon twice spawns duplicate windows and drops you cold into the app with zero dramatic buildup, <b>THEREFORE</b> lock it down with a <code>SingleInstanceGuard</code> mutex that focuses the existing window, play our opening <code>STARTUP_TITLE</code> chime, render a live read-only standby SCADA backdrop, and roll out a staggered plant-coming-online sequence that gives my entrance the drama it deserves!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Upgraded WindPark's cold launch and slot-switching flow into a cohesive SCADA control-room startup: (1) OS-level per-user named-mutex `SingleInstanceGuard` that brings an existing control room window to foreground and notifies on duplicate launch; (2) bundled opening title `.wav` (`data/audio/startup_chime.wav`) on a dedicated `STARTUP_TITLE` playback slot honoring mute/master volume and finishing cleanly into the control room; (3) read-only `StandbySimulationSessionHost` & standby SCADA backdrop (`$0` cash, 0 turbines, `STANDBY // OFFLINE`, paused, zero disk writes); (4) modal `GameMenuWindow` owned by standby `MainWindow`; (5) flicker-free `MainWindow.AttachSession(...)` window reuse across Standby → Career Load → Slot Switch; (6) purely UI-layer 4-wave `ScadaBootHydrationSequencer` holding the simulation paused until online with `Click`/`Esc` instant skip and persisted `EnableStartupOnlineSequence` Settings preference; and (7) first-run framed `ScadaMessageDialog` welcome message (`--clean-start` resettable). *(Splash screen retired after playtesting.)*
- **Technical Notes:** Added `src/app/SingleInstanceGuard.cs`, `src/adapters/Session/StandbySimulationSessionHost.cs`, `src/ui/Helpers/ScadaBootHydrationSequencer.cs`, `src/ui/ScadaMessageDialog.xaml(.cs)`, and `data/audio/startup_chime.wav`; updated `ISimulationSessionHost.cs`, `ScadaAudioSoundId.cs`, `ScadaPcmToneSynthesizer.cs`, `ScadaAudioService.cs`, `UserSettingsModels.cs`, `PlantSettingsViewModel.cs`, `PlantSettingsSection.xaml`, `ScadaMainViewModel.cs`, `MainWindow.xaml(.cs)`, `App.xaml.cs`, and `tools/publish-release.ps1` (`PublishReadyToRun=true`). Verified by `StartupExperienceTests`, `251/251` `WindPark.Tests`, `65/65` `WindPark.UI.Tests` (`316/316` total), `validate.py`, and Release build `0w/0e`.

### ✅ `[BL-056]` Map-Specific Chaos Event & Wrench Hold Periods and California Day-1 Opening Challenge

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />New operators on beginner maps need a minute to breathe while coastal pros deserve a proper wake-up call, <b>BUT</b> right now every US-state map runs the same flat opening chaos pacing with no clean debug bypass for testing specific events, <b>THEREFORE</b> give Texas a 7-day hold, Virginia offshore a 3-day hold, zero hold everywhere else, smack California players with a deterministic Day-1 Opening Challenge between 08:00 and 14:00, and add <code>DEBUG_TRIGGER_EVENT</code> and <code>DEBUG_TRIGGER_WRENCH</code> so I can drop disaster on demand!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Low
- **Details:** Added data-driven map-level opening pacing rules to the Hidden Chaos Engine across all 8 US-state maps: **Texas (`texas-high-plains`) 7-day hold**, **Virginia (`virginia-atlantic-offshore`) 3-day hold**, **0-day hold** on all other maps, and a deterministic **California (`california-coastal-basin`) Day-1 Opening Challenge** firing one eligible non-catastrophic Event or Wrench between 08:00 and 14:00 on Day 1. Added `DEBUG_TRIGGER_EVENT` and `DEBUG_TRIGGER_WRENCH` bypass commands (routed via `INTERNAL_BUS_ONLY` handoff to preserve `CHAOS_ENGINE` exclusion from `targetEngine`), `bypassHoldPeriods` constructor hook for `--stress-test`, `SaveGameMigrator` backward compatibility for saves past Day 1, and strict Chaos Visibility Firewall isolation.
- **Technical Notes:** Updated `schemas/presets/map.schema.json`, `schemas/domains/chaos-engine.schema.json`, `schemas/common/command-envelope.schema.json`, paired skills (`schema-tick-save` `0.17.0`, `schema-chaos-engine` `0.6.0`, `schema-common` `0.28.0`), `tools/catalog-generator/generate_presets.py`, all 8 `docs/catalog/maps/*.md` and `data/maps/*.json`, `UnitsAndIds.cs`, `PresetModels.cs`, `DomainStates.cs`, `WeatherSiteEngine.cs`, `ChaosEngine.cs`, and `SaveGameMigrator.cs`. Verified by `MapChaosHoldAndDayOneTests`, `248/248` `WindPark.Tests`, `60/60` `WindPark.UI.Tests` (`308/308` total), `validate.py`, and Release build `0w/0e`.

### ✅ `[BL-052]` Map-Specific Realistic Wind Regimes & Directional Patterns (8 Maps)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Let's get one thing straight—the wind in a Utah canyon does <i>not</i> blow the exact same way as offshore Virginia, <b>BUT</b> right now all eight US-state maps share generic wind dynamics instead of authentic regional weather personality, <b>THEREFORE</b> build eight distinct data-driven <code>windRegimeProfile</code> patterns—from Texas's <code>PERSISTENT_CORRIDOR</code> and California's <code>DIURNAL_COASTAL_BREEZE</code> to Nevada's <code>GUSTY_DESERT_LULLS</code> and Michigan's <code>SUSTAINED_LAKES_GALES</code>—so every map actually forces me to respect the local atmosphere!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Replaced generic wind dynamics with 8 distinct, data-driven `windRegimeProfile` specifications across all 8 US-state maps (`PERSISTENT_CORRIDOR` on Texas High Plains `210° ± 10°`, `SYNOPTIC_FRONTAL_BIMODAL` on Nebraska with 3–7 day NW cold-front flips, `DIURNAL_COASTAL_BREEZE` on California with onshore/offshore day-night reversals, `GUSTY_DESERT_LULLS` on Nevada with dead-air calms & `1.68x` gust variance, `SUSTAINED_LAKES_GALES` on Michigan with `30 hr` gales, `MARINE_HIGH_CAPACITY` on Virginia offshore with smooth `0.68x` gusts, `CANYON_MONSOON_REVERSAL` on Utah with up-canyon monsoon reversals, and `FRONT_RANGE_VARIABLE` on Colorado with `±46°` directional shifts), authored Markdown-first in `docs/catalog/maps/*.md`, regenerated into `data/maps/*.json`, and driven strictly by seeded `WEATHER_SITE` PRNG substreams.
- **Technical Notes:** Updated `schemas/presets/map.schema.json`, `schemas/domains/weather-site.schema.json`, paired skills (`schema-tick-save` `0.16.0`, `schema-weather-site` `0.14.0`), `tools/catalog-generator/generate_presets.py`, all 8 `docs/catalog/maps/*.md` and `data/maps/*.json`, `PresetModels.cs`, `DomainStates.cs`, `MapPresetLoader.cs`, and `WeatherSiteEngine.cs`. Verified by `MapWindRegimesTests`, `239/239` `WindPark.Tests`, `60/60` `WindPark.UI.Tests` (`299/299` total), `validate.py`, and Release build `0w/0e`.

### ✅ `[BL-075]` Per-Turbine Environmental/Acoustic Compliance Overrides & Installable OEM Hardware Retrofits

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Ugh, one cranky neighbor near a single edge turbine shouldn't force me to neuter my entire fleet's output, <b>BUT</b> right now acoustic and wildlife curtailment is all-or-nothing across the plant and I can't even bolt OEM upgrade hardware onto my units to fix chronic headaches, <b>THEREFORE</b> add per-turbine <code>Inherit Fleet</code> versus <code>Unit Override</code> controls backed by <code>NOISE-201</code> nighttime residential monitoring, plus seven installable OEM retrofit packages like <code>SERRATED_BLADES</code>, <code>ULTRASONIC_BAT</code>, and <code>YAW_BACKUP_BATTERY</code> so I can buy my way out of compliance drama!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** High
- **Details:** Added granular per-turbine environmental/acoustic compliance overrides (`Inherit Fleet` vs. `Unit Override` for Nighttime Low-Noise `-8 dBA` mode, Shadow Flicker, and Bat Curtailment) paired with onshore nighttime residential acoustic permit monitoring (`NOISE-201` on `{uid}-ROTOR-ACOUST` eroding `ChaosEngine.PublicSentimentScore`), plus 7 platform-gated **Installable OEM Hardware Retrofit Packages** (`SERRATED_BLADES`, `PROBLADE_LEP`, `ULTRASONIC_BAT`, `HIGH_TEMP_COOLING`, `RADAR_AVIATION_STROBE`, `YAW_BACKUP_BATTERY`, `OIL_DEBRIS_CMS`) ordered as real External Contractor LOTO work orders (`ec-turbine-oem-retrofit`), dynamically registering newly equipped sensors (`-YAW-BATT` / `-OIL-DEBRIS`) on completion (`TURBINE_RETROFIT_INSTALLED`), and surfaced in `TurbineDetailWindow` (`Thermal & Env` and `Maintenance & Retrofits` tabs).
- **Technical Notes:** Updated `schemas/domains/turbine.schema.json`, `schemas/common/command-envelope.schema.json`, paired skills (`schema-turbine` `0.32.0`, `schema-common` `0.27.0`), `UnitsAndIds.cs`, `DomainStates.cs`, `PresetModels.cs` (`TurbineRetrofitCatalog`), `SensorHealthContracts.cs` (`NOISE-201` 1:1 on `-ROTOR-ACOUST`), `data/dispatch/dispatch-catalog.json`, `WorkFleetEmergencyEngine.cs`, `TurbineSubsystemsEngine.cs`, `ChaosEngine.cs`, `TurbineDetailWindow.xaml`, and `TurbineDetailViewModel.cs`. Verified by `UnitComplianceAndRetrofitsTests`, `237/237` `WindPark.Tests`, `60/60` `WindPark.UI.Tests` (`297/297` total), `validate.py`, and Release build `0w/0e`.

### ✅ `[BL-074]` Battery-Backed Storm Yaw Survival (`Yaw Control Power Backup`) & Blackout Structural Protection

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Hello—if the grid dies in the middle of an <code>18 m/s</code> gale, my nacelles <i>cannot</i> just sit there broadside getting shredded by shifting gusts, <b>BUT</b> right now a de-energized auxiliary bus leaves every turbine equally helpless until station power comes back, <b>THEREFORE</b> add <code>Yaw Control Power Backup</code> batteries that drain during high-wind blackouts to keep equipped nacelles pointed safely into the storm and auto-recharge off BESS or diesel, while unequipped units stall past <code>35°</code> and trip a <code>YAW-405</code> structural lockout!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Implemented external **Yaw Control Power Backup** during high-wind blackouts (`AuxBusSource == DE_ENERGIZED` & wind `>= 18 m/s`): equipped turbines drain their yaw backup battery to keep nacelles actively yawed into shifting storm gusts (recharging automatically once BESS black-start or Backup Diesel restores the station aux bus), while unequipped compact models or depleted batteries stall broadside (`> 35°`), spiking tower vibration/blade strain/yaw wear and latching a `YAW-405` structural lockout until `pw-yaw-nacelle-service` completes. Added single-value `{uid}-YAW-BATT` (`%`, under `{uid}-PLC-YAWN` with 1:1 `YAW-205` low-reserve warning and 1:1 `YAW-405` on `{uid}-TWR-VIB`), 90-day calendar battery degradation (stripped by `ScadaSnapshotProjector`), per-unit & fleet `pw-yaw-battery-test` templates, and live SoC/ledger surfacing in `TurbineDetailWindow`.
- **Technical Notes:** Updated `schemas/domains/turbine.schema.json`, `.agents/skills/schema-turbine/SKILL.md` (`0.31.0`), `DomainStates.cs`, `SensorHealthContracts.cs`, `ScadaSnapshotProjector.cs`, `ScadaSensorStatusBuilder.cs`, `TurbineSubsystemsEngine.cs`, `data/dispatch/dispatch-catalog.json`, `TurbineDetailWindow.xaml`, and `TurbineDetailViewModel.cs`. Verified by `StormYawBackupBatteryTests`, `235/235` `WindPark.Tests`, `60/60` `WindPark.UI.Tests` (`295/295` total), `validate.py`, and Release build `0w/0e`.

### ✅ `[BL-072]` Stopped-Rotor Reactive Power (`WindFREE™` / STATCOM) & POI Voltage Support Economics

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Just because the wind died doesn't mean my multi-million-dollar turbines get to sit there earning zero bucks, <b>BUT</b> right now calm lulls and storm cut-outs turn every unit into dead weight while POI bus voltage drifts straight toward <code>GRID-209</code> penalties, <b>THEREFORE</b> implement tiered converter reactive power up to <code>STOPPED_ROTOR_STATCOM</code> (<code>WindFREE™</code>) with a single-value <code>{uid}-CONV-MVAR</code> sensor so full-converter and mega-class units still stabilize the 138 kV bus and rake in <code>$6.50/MVArh</code> ancillary revenue—even when the blades aren't spinning!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Implemented model-tiered converter reactive power regulation (`NONE`, `DYNAMIC_ONLINE_ONLY`, and `STOPPED_ROTOR_STATCOM` / `WindFREE™`) with zero cross-engine imports: capable full-converter & mega-class models supply reactive `MVAr` even during calm wind lulls (`< cut-in`) and storm cut-outs, trading mild converter IGBT heating for live **Ancillary Grid-Support Revenue (`$6.50/MVArh`)** and 138 kV POI bus voltage stabilization (`0.95–1.05 p.u.`) avoiding `GRID-209` voltage-deviation penalties. Registered single-value `{uid}-CONV-MVAR` (`MVAr`, under `{uid}-PLC-CONV`) on reactive-capable models and surfaced live `Q` header KPI + reactive/STATCOM controls in `TurbineDetailWindow` (`Power, Pitch & Grid`).
- **Technical Notes:** Updated `schemas/domains/turbine.schema.json`, `schemas/domains/plant-bess-grid.schema.json`, `schemas/common/command-envelope.schema.json`, paired skills (`schema-turbine` `0.30.0`, `schema-plant-bess-grid` `0.19.0`, `schema-common` `0.26.0`), `UnitsAndIds.cs`, `DomainStates.cs`, `SensorHealthContracts.cs`, `ScadaSensorStatusBuilder.cs`, `TurbineSubsystemsEngine.cs`, `PlantBessGridEngine.cs`, `TurbineDetailWindow.xaml`, and `TurbineDetailViewModel.cs`. Verified by `ReactivePowerWindFreeTests`, `234/234` `WindPark.Tests`, `60/60` `WindPark.UI.Tests` (`294/294` total), `validate.py`, and Release build `0w/0e`.

### ✅ `[BL-073]` Predictive Drivetrain CMS: Leading-Indicator Oil Debris Particle Monitoring & Vibration Diagnostics

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />I am <i>sick</i> of finding out a gearbox is toast only after the whole nacelle starts shaking itself apart, <b>BUT</b> right now drivetrain wear gives you zero early chemical warning before bearing spalling slams straight into <code>VIB-201</code> vibration alarms, <b>THEREFORE</b> wire a hidden <code>bearingMicroPittingStage</code> into <code>{uid}-OIL-DEBRIS</code> so ferrous particles trip <code>GEAR-205</code> at <code>65 ppm</code> well ahead of failure, and give me a cheap <code>$750</code> <code>pw-gearbox-oil-flush</code> service so smart operators can save their gearboxes <i>before</i> they explode!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Low
- **Details:** Upgraded drivetrain condition monitoring into a predictive early-warning workflow: added internal `bearingMicroPittingStage` (`INTERNAL_ONLY`, stripped by `ScadaSnapshotProjector`) that drives ferrous `OilDebrisPpm` across the `>= 65 ppm` `GEAR-205` threshold (wired 1:1 to `{uid}-OIL-DEBRIS` / `{uid}-IO-DRVT`) well ahead of bearing spalling and `VIB-201` (`>= 2.8 mm/s`) vibration spikes. Added affordable preventive **Gearbox Oil Flush & Bearing Filtration Service** (`pw-gearbox-oil-flush`, `$750`, Plant Workforce + LOTO) to arrest micro-pitting early, plus a side-by-side **Predictive Drivetrain CMS Strip** (Oil Debris `ppm`, Lube Filter `ΔP`, CMS Vibration `mm/s`, and early-warning badge) at the top of `TurbineDetailWindow`'s `Components & CMS` tab.
- **Technical Notes:** Updated `schemas/domains/turbine.schema.json`, `.agents/skills/schema-turbine/SKILL.md` (`0.29.0`), `DomainStates.cs`, `SensorHealthContracts.cs` (`GEAR-205` 1:1 on `-OIL-DEBRIS`), `ScadaSnapshotProjector.cs`, `TurbineSubsystemsEngine.cs`, `data/dispatch/dispatch-catalog.json` (`pw-gearbox-oil-flush`), `TurbineDetailWindow.xaml`, and `TurbineDetailViewModel.cs`. Verified by `PredictiveOilDebrisCmsTests`, `233/233` `WindPark.Tests`, `60/60` `WindPark.UI.Tests` (`293/293` total), `validate.py`, and Release build `0w/0e`.

### ✅ `[BL-064]` OEM Ambient Thermal Envelopes (> 30°C Derating), Nacelle Cooling Classes (Passive / Fans / Active HVAC) & Damper Reliability Rework

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Newsflash—a cheap passive-vent starter turbine should <i>not</i> survive a blistering desert heat wave like a luxury chiller-cooled powerhouse, <b>BUT</b> right now nacelle cooling is way too uniform and doesn't punish lazy <code>AUTO</code> chiller habits or fouled filters, <b>THEREFORE</b> enforce OEM <code>ambientDerateStartC</code> to <code>ambientTempMaxC</code> thermal envelopes across <code>PASSIVE_VENT</code>, <code>FORCED_AIR_FANS</code>, and <code>ACTIVE_HVAC_CHILLER</code> classes, add the mild-weather <code>AUTO</code> parasitic trap and <code>1.75x</code> fouled-filter wear, and wire <code>{uid}-HVAC-HRS</code> with <code>HVAC-401</code> and <code>HVAC-402</code> alerts exclusively on chiller-equipped models!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Consolidated OEM ambient high-temperature power curve derating (`ambientDerateStartC`..`ambientTempMaxC`) with differentiated nacelle cooling hardware (`PASSIVE_VENT`, `FORCED_AIR_FANS`, `ACTIVE_HVAC_CHILLER`), mild-weather `AUTO` chiller parasitic trap (`>= 22 °C` / `SMOKE_RECIRC` vs. `ECO-OFF`), `1.75x` fouled-filter chiller wear acceleration, dedicated single-value `{uid}-HVAC-HRS` (`hr`, under `{uid}-IO-NENV`, strictly on `ACTIVE_HVAC_CHILLER` models), 1:1 OEM alerts `HVAC-401` / `HVAC-402`, strict `ScadaSnapshotProjector` firewall stripping of `hvacHoursSinceLastService`, per-unit & fleet-wide `pw-hvac-damper-test` dispatch templates, and two-button `AUTO` / `ECO-OFF` Active Cooling controls in `TurbineDetailWindow` and `GlobalFeatheringWindow`.
- **Technical Notes:** Updated `schemas/domains/turbine.schema.json`, `schemas/common/command-envelope.schema.json`, paired skills (`schema-turbine` `0.28.0`, `schema-common` `0.25.0`), `UnitsAndIds.cs`, `DomainStates.cs`, `SensorHealthContracts.cs`, `ScadaSnapshotProjector.cs`, `ScadaSensorStatusBuilder.cs`, `TurbineSubsystemsEngine.cs`, `data/dispatch/dispatch-catalog.json`, `TurbineDetailWindow.xaml` / `TurbineDetailViewModel.cs`, and `GlobalFeatheringWindow.xaml` / `GlobalFeatheringViewModel.cs`. Verified by `AmbientThermalAndHvacReliabilityTests`, `232/232` `WindPark.Tests`, `60/60` `WindPark.UI.Tests` (`292/292` total), `validate.py`, and Release build `0w/0e`.

### ✅ `[BL-063]` Blade Heater Reliability, Dry-Cold AUTO False-Activation, Runtime Hours Sensor & Service Lifecycle

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Oh, real cute—leaving blade heaters on <code>AUTO</code> in bone-dry freezing weather should actually cost me electricity and wear, <b>BUT</b> right now blade heaters lack realistic runtime wear, cold-soak engagement failures, or even a proper sensor to track how badly you're abusing them, <b>THEREFORE</b> make dry-cold <code>AUTO</code> falsely fire below <code>2.0 °C</code>, add a dedicated <code>{uid}-HTR-HRS</code> runtime sensor on heater-equipped models only, and scale failure risk from a 90-day calendar fail-to-engage chance up to 75% burnout at <code>2,160 hr</code> with <code>HTR-401</code> lockouts!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Reworked electro-thermal blade heaters on heater-equipped models (`capabilities.hasBladeHeaterSystem`) into a full cold-climate reliability and energy-management subsystem: dry-cold `AUTO` false-activation at `<= 2.0 °C` drawing model-scaled `bladeHeaterDrawKw`, dedicated single-value `{uid}-HTR-HRS` (`hr`, under `{uid}-RTU-CMS` / `cms`, omitted on non-heater compact/legacy models), 90-day calendar 30% fail-to-engage risk, 30-day (`720 hr`) safe runtime floor climbing linearly to 75% failure at 90 days (`2,160 hr`) with `HTR-401` lockout (`0 kW` draw), strict `ScadaSnapshotProjector` stripping of internal `bladeHeaterHoursSinceService`, per-unit & fleet-wide Blade Heater Test/Service dispatch templates, and live runtime/fault readouts + ledger tracking in `TurbineDetailWindow`.
- **Technical Notes:** Updated `schemas/domains/turbine.schema.json`, `.agents/skills/schema-turbine/SKILL.md` (`0.27.0`), `DomainStates.cs`, `SensorHealthContracts.cs` (`-HTR-HRS` + 1:1 `HTR-401`), `ScadaSnapshotProjector.cs`, `ScadaSensorStatusBuilder.cs`, `TurbineSubsystemsEngine.cs`, `data/dispatch/dispatch-catalog.json` (`pw-blade-heater-test`, `pw-blade-heater-service`, `pw-fleet-blade-heater-test`, `pw-fleet-blade-heater-service`), and `TurbineDetailViewModel.cs`. Verified by `BladeHeaterReliabilityTests`, `229/229` `WindPark.Tests`, `60/60` `WindPark.UI.Tests` (`289/289` total), `validate.py`, and Release build `0w/0e`.

### ✅ `[BL-071]` High-Wind Ride-Through (HWRT), Gradual Pitch Taper & Re-Cut-In Hysteresis

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Are you kidding me—watching my whole fleet slam on and off at <code>25 m/s</code> like a broken light switch is driving me insane, <b>BUT</b> right now wind gusts trigger instant cut-out oscillation with zero hysteresis and no way for modern turbines to safely ride through storm peaks, <b>THEREFORE</b> add real <code>reCutInWindSpeedMps</code> hysteresis across all 14 OEM models and give capable units <code>High-Wind Ride-Through</code> progressive pitch tapering (<code>WIND-105</code>) so I can squeeze out extra storm megawatt-hours in exchange for <code>1.35x</code> storm fatigue!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Medium
- **Details:** Implemented true `reCutInWindSpeedMps` re-cut-in hysteresis (`highWindCutOutLatched`) across all 14 OEM models—eliminating abrupt `25 m/s` on/off storm oscillation—paired with model-gated **High-Wind Ride-Through (HWRT)** progressive pitch feathering and linear power tapering (`hwrtRampStartMps` → `hwrtFinalCutOutMps`, emitting `WIND-105` advisory and trading storm MWh capture against `1.35x` storm fatigue and elevated tower sway). Surfaced two-button `Standard Cut-Out` / `High-Wind Ride-Through` controls in `TurbineDetailWindow` (`Power, Pitch & Grid`) and live HWRT taper + hysteresis shading on `TurbinePowerCurveControl`.
- **Technical Notes:** Updated `schemas/domains/turbine.schema.json`, `schemas/common/command-envelope.schema.json`, paired skills (`schema-turbine` `0.26.0`, `schema-common` `0.24.0`), `UnitsAndIds.cs`, `DomainStates.cs`, `TurbineSubsystemsEngine.cs`, `TurbineDetailViewModel.cs`, and `TurbineDetailWindow.xaml`. Verified by `HighWindRideThroughAndHysteresisTests`, `226/226` `WindPark.Tests`, `60/60` `WindPark.UI.Tests` (`286/286` total), `validate.py`, and Release build `0w/0e`.

### ✅ `[BL-070]` Flexible Power Rating, Load-Optimised Curves & Health-Gated Power Boost Mode

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />When electricity prices spike through the roof, I want to crank my healthy turbines past 100% and print money like a utility kingpin, <b>BUT</b> right now I'm stuck with boring binary <code>70%</code> and <code>100%</code> limits that give me zero fine-grained rating control or overdrive risk-reward, <b>THEREFORE</b> roll out capability-bounded Flexible Power Rating from <code>50%</code> all the way to <code>105% Boost</code> and <code>110% Max Boost</code>—complete with <code>1.35x</code> to <code>1.75x</code> thermal wear acceleration and <code>&gt;= 75%</code> health gates enforced by <code>PWR-205</code> and <code>PWR-206</code>!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Medium
- **Details:** Replaced binary `70% / 100%` power limits with capability-bounded Flexible Power Rating & Health-Gated Power Boost (`50%`, `70%`, `85%`, `100% Rated`, `105% Boost`, `110% Max Boost`) across `TurbineSubsystemsEngine` and `TurbineDetailWindow` (`Power, Pitch & Grid` tab + live Power Curve ceiling line). Boost trades higher MWh capture during high-LMP spikes for nonlinear thermal/bearing wear acceleration (`1.35x` at `105%`, `1.75x` at `110%`), gated by `>= 75%` unit health and nominal thermal/oil/vibration thresholds (`PWR-205` block / `PWR-206` automatic PLC backoff to `100% Rated`).
- **Technical Notes:** Updated `schemas/domains/turbine.schema.json` (`derateCapPct` `0..115`, `boostAutoBackoffActive`), `.agents/skills/schema-turbine/SKILL.md` (`0.25.0`), `DomainStates.cs`, `TurbineSubsystemsEngine.cs`, `TurbineDetailViewModel.cs`, and `TurbineDetailWindow.xaml`. Verified by `FlexiblePowerRatingAndBoostTests`, `224/224` `WindPark.Tests`, `60/60` `WindPark.UI.Tests` (`284/284` total), `validate.py`, and Release build `0w/0e`.

### ✅ `[BL-069]` Capability-Driven Turbine Model Schema, Model-Specific 4-Tier Sensor Suites & Construction / Repower Discovery

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />A bare-bones vintage starter turbine should <i>never</i> have the exact same fancy sensor suite as an 18-megawatt offshore monster, <b>BUT</b> right now turbine hardware differences aren't driven by a declarative model contract, making every unit's sensor suite look weirdly identical, <b>THEREFORE</b> add a declarative <code>capabilities</code> block to all 14 real-world OEM turbine presets covering cooling, heaters, boost, HWRT, <code>WindFREE™</code> STATCOM, yaw backup batteries, and oil debris CMS, and make 4-tier sensor generation strictly capability-driven!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Medium
- **Details:** Expanded `schemas/presets/turbine-model.schema.json` and all 14 real-world OEM presets under `data/turbines/*.json` with a declarative `capabilities` contract differentiating `PASSIVE_VENT` / `FORCED_AIR_FANS` / `ACTIVE_HVAC_CHILLER` cooling, blade heaters, flexible rating/boost limits (`50%..110%`), High-Wind Ride-Through envelopes, reactive power / `WindFREE™` STATCOM tiers, yaw storm backup batteries, oil debris CMS, OEM temperature envelopes, and eligible retrofits. Made 4-tier OT/SCADA sensor generation & projection capability-driven (eliminating ghost `-AIR-FILT` / `-OIL-DEBRIS` sensors on passive/legacy/direct-drive units), added capability-aware control gating & equipped hardware badges in `TurbineDetailWindow`, and surfaced **Hardware Capability Badges** + live **"+ Unlocks" upgrade deltas** with OT sensor counts in `FarmExpansionWindow` and `TurbineUpgradeWindow`.
- **Technical Notes:** Updated `schemas/presets/turbine-model.schema.json`, `.agents/skills/schema-turbine/SKILL.md` (`0.24.0`), `tools/schema-validator/validate.py`, all 14 `data/turbines/*.json`, `PresetModels.cs`, `SensorHealthContracts.cs`, `ScadaSensorStatusBuilder.cs`, `MapPresetLoader.cs`, `TurbineSubsystemsEngine.cs`, `FarmExpansionWindow.xaml` / `FarmExpansionViewModel.cs`, `TurbineUpgradeWindow.xaml` / `TurbineUpgradeViewModel.cs`, and `TurbineDetailWindow.xaml` / `TurbineDetailViewModel.cs`. Verified by `TurbineModelCapabilitiesTests`, `222/222` `WindPark.Tests`, `60/60` `WindPark.UI.Tests` (`282/282` total), `validate.py`, and Release build `0w/0e`.

### ✅ `[BL-066]` Turbine Detail Console Overhaul: 6-Tab SCADA Architecture, Live Power Curve, Dedicated Sensors Tab, Custom Naming & Prev/Next Navigation

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Nobody is making me click back to the main map twenty times just to inspect my own turbines like some kind of peasant, <b>BUT</b> right now <code>TurbineDetailWindow</code> is way too cramped, lacks a live power curve or dedicated sensor view, and doesn't even let me give my favorite units custom nicknames, <b>THEREFORE</b> overhaul it into a spacious 6-tab SCADA console with <code>[←]</code> and <code>[→]</code> fleet navigation, a persistent supervisory command strip, a 6-metric live KPI header, and inline <code>RENAME_TURBINE</code> naming right next to the locked <code>TURBINE TUR-XXX //</code> prefix!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Medium
- **Details:** Rebuilt `TurbineDetailWindow` into a spacious 4-zone, **6-tab utility SCADA Turbine Console** (`1080×720`, `MinWidth="900"`): compact persistent header with `[←]`/`[→]` Prev/Next fleet browsing (`Alt+Left`/`Alt+Right`), permanently locked `TURBINE TUR-XXX //` prefix + inline editable custom unit name (`RENAME_TURBINE`), always-visible OEM model/archetype/feeder identity, 6-metric `Consolas` tabular live KPI strip, clickable unit alarm count pill, persistent 1-row Supervisory Command Strip (`Park / Run / LOTO ON / LOTO OFF / Reboot PLC / UNIT EMERGENCY`), live vector **OEM Power Curve Canvas** (`TurbinePowerCurveControl`), full-height 4-tier `COMPONENTS DETAIL, PLCs, RTUs` tab, dedicated filter-free per-turbine **`Sensors`** tab matching `WP-TAB-SENSORS` styling with inline **`Watched`** toggle shortcut & double-click → `SensorDetailWindow`, factual unit inspection/service ledger, tab-level exception indicator dots, and `Open Dispatch...` + `Repower / Upgrade...` + `CLOSE` footer.
- **Technical Notes:** Updated `schemas/domains/turbine.schema.json`, `schemas/common/command-envelope.schema.json`, paired skills (`0.23.0`), `UnitsAndIds.cs`, `DomainStates.cs`, `TurbineSubsystemsEngine.cs`, `SaveGameMigrator.cs`, `src/ui/Controls/TurbinePowerCurveControl.cs`, `TurbineDetailViewModel.cs`, `TurbineDetailWindow.xaml(.cs)`, and `MainWindow.xaml.cs`. Verified by `TurbineDetailConsoleOverhaulTests`, `TurbineCustomNameAndRenameTests`, `220/220` `WindPark.Tests`, `60/60` `WindPark.UI.Tests` (`280/280` total), `validate.py`, and Release build `0w/0e`.

### ✅ `[BL-053]` Automated Demo Mode, Shared Deterministic Scenario Builder & High-DPI Promotional/Tutorial Screenshot Pipeline

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />I am <i>not</i> hand-building a 48-turbine showcase plant every single time we need clean promotional and tutorial screenshots, <b>BUT</b> right now we have no deterministic scenario builder or automated high-DPI capture pipeline, leaving docs and demos stuck with stale manual saves, <b>THEREFORE</b> create <code>ScenarioBuildoutHelper</code> (<code>STARTER</code>, <code>MID_EXPANSION</code>, <code>FULL_48_SCALE</code>), a headless <code>--generate-demo-saves</code> generator, and an in-process WPF screenshot pipeline with zero release leakage so fresh visuals practically render themselves!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Delivered an end-to-end, schema-validated, zero-release-leak demo-save generator and in-process WPF screenshot pipeline powering promotional visuals, `README.md` refreshes (`docs/images/`), `BL-057` 48-turbine peak-scale world generation, and `BL-055` tutorial-ready element crops and callouts:
  - **Shared Deterministic World Builder & Headless Demo-Save Generator (`WindPark.Headless --generate-demo-saves`):** Built `ScenarioBuildoutHelper` (`STARTER`, `MID_EXPANSION`, and `FULL_48_SCALE` 48-turbine / 8-feeder / ~2,450-sensor Nebraska peak-scale world shared directly with `BL-057`) + `ScenarioActionExecutor` driving `SimulationSessionHost` headlessly so every demo save ships with populated Historian curves, Sensor History, multi-day Financial P&L, Operational Log, Active Alarms, custom `USR-*` alerts, and Watchlist pins. Authored 6 reusable hero scenarios under `tools/demo-screenshots/scenarios/` (strictly outside `data/` and explicitly blocked from releases in `tools/publish-release.ps1` and `tools/schema-validator/validate.py`).
  - **Read-Only Interactive `--demo-mode` & In-App WPF Capture Harness (`--capture-screenshots`):** Extended `LaunchOptions` and `App.xaml.cs` with `--demo-mode`, `--save`, `--capture-screenshots`, `--manifest`, `--saves-dir`, `--out`, `--scale <1|2>` / `--dpi <96|192>`, `--only <filter>`, and `--list-targets` (19 supported dialogs + 121 discoverable `MainWindow` `WP_*` elements). Enforced strict read-only session isolation (`readOnlyDemoMode: true`, `DialogSizeMemory.IsSuspended`, and silenced `ScadaAudioService` playback/cache suppression during automated capture).
  - **Full-Window, Dialog, Cropped `WP_*` Element & Auto-Tracked Tutorial Callouts (`BL-055` Ready):** Built `ScreenshotCaptureHarness`, `CaptureDialogFactory`, `ScreenshotCalloutOverlay` (live `TransformToAncestor` highlight boxes, rings, spotlight veils, numbered badges, and label pills that never drift when UI layout shifts), and `ScreenshotOutputManager` (paired `.txt` sidecars, root `INDEX.txt`, path-contained stale-asset pruning). Authored 4 modular shot manifests (`readme.json`, `promo-overview.json`, `promo-dialogs.json`, `tutorial-ready.json` — 19 shots total) and one-command `tools/capture-screenshots.ps1` (including `-Only`, `-Scale 2`, `-ListTargets`, and `-SyncReadme` refreshing `docs/images/`).
- **Technical Notes:** Added `schemas/presets/demo-scenario.schema.json` and `schemas/presets/screenshot-manifest.schema.json` (plus paired `.agents/skills/schema-tick-save/SKILL.md` and `tools/schema-validator/validate.py` cross-checks + release-boundary audit), hardened `tools/publish-release.ps1` prohibited-file audit, added `src/core/Presets/ScenarioBuildoutHelper.cs`, `src/adapters/Demo/*`, `src/headless/DemoSaveGenerator.cs`, and `src/ui/Capture/*`. Verified by `DemoScenarioBuilderTests`, `LaunchOptionsTests`, `PropertyBasedFuzzTests`, `ScreenshotCaptureTests`, full `WindPark.Tests` + `WindPark.UI.Tests`, `validate.py`, `publish-release.ps1 -DryRun`, live 19-shot capture + visual PNG inspection, and `-SyncReadme` refresh.

### ✅ `[BL-060]` Expanded Real-World Utility Turbine Catalog, Phased Turbine Repowering / Upgrade Dialog & Map-Specific Size / Mega-Class Gates

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Seven turbine models is <i>not</i> enough for a serious wind tycoon, and I'm definitely not bulldozing my old pads just to upgrade hardware, <b>BUT</b> right now the catalog feels cramped, maps don't enforce realistic rotor or offshore mega-class limits, and there's no way to repower aging units in place, <b>THEREFORE</b> double the catalog to 14 real-world OEM models from <code>0.85 MW</code> to <code>18.0 MW</code>, enforce map-specific rotor and Tier-4 substation mega-class gates, and build a phased in-place Turbine Repowering workflow!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** High
- **Details:** Expanded the buildable utility turbine catalog from 7 to **14 real-world OEM models** (`0.85 MW` to `18.0 MW`), enforced map-specific offshore/rotor/Tier-4 substation mega-class build gates across all 8 US-state maps, and added phased in-place **Turbine Repowering / Upgrading**:
  - **14 Real-World Utility OEM Models:** Preserved all 7 existing `modelId`s for backward save compatibility while adding compact onshore starters (`Vestas V52-850 kW`, `Vestas V110-2.2 MW`), refreshed mid-utility models (`GE 1.5sle`, `GE 3.0-127`, `Vestas V136-3.6 Cold-Climate`, `Siemens Gamesa SG 4.0-142 Desert`, `Vestas V126-4.2 Class IA`, `GE Cypress 6.1-158`), Tier-4 Onshore Mega-Class (`Vestas V172-7.5 MW Mega`, `GE 9.0-185 Plains Mega`), and an exclusive Virginia Offshore ladder (`Siemens Gamesa SG 6.0-154 Offshore`, `MHI Vestas V164-10.0 MW Offshore`, `GE Haliade-X 15.0 MW Offshore Mega`, `Siemens Gamesa SG 18-260 Offshore Mega`).
  - **Map Terrain, Access & Tier-4 Mega Gates:** Enforced Utah (`<= 135m` max rotor), Colorado (`<= 140m` max rotor), Virginia (`OFFSHORE`-only models + Tier-4 mega offshore), Texas & Nebraska (full onshore + Tier-4 mega onshore), and California/Michigan/Nevada (`<= 160m`, non-mega onshore) at schema-validation, engine, and UI layers.
  - **Dedicated `Repower / Upgrade Turbine...` Dialog (`TurbineUpgradeWindow`) & Phased Repowering Engine:** Accessible from Card 3 of `FarmExpansionWindow` and pre-selected directly from `TurbineDetailWindow`'s footer. Displays every commissioned unit with health-scaled salvage credit (`20%–40%` of retired baseline CAPEX), gross/salvage/net CAPEX breakdown, `ConfirmActionDialog` commitment, and executes a real multi-stage `CONSTR-REPOWER-{TUR-XXX}` CMMS construction project reusing the existing pad/feeder with faster foundation reinforcement, target-unit + adjacent Park/LOTO gates, and clean in-place archetype & 4-tier OT/SCADA sensor migration upon `TURBINE_REPOWERED` commissioning.
- **Technical Notes:** Extended `schemas/presets/turbine-model.schema.json`, `schemas/presets/map.schema.json`, and `schemas/domains/work-emergency.schema.json`; regenerated all 8 `data/maps/*.json` via `tools/catalog-generator/generate_presets.py` with map-to-turbine cross-checks in `tools/schema-validator/validate.py`; implemented `CommandType.ORDER_TURBINE_REPOWER`, `ExpansionPricingPolicy` repower/eligibility rules, `WorkFleetEmergencyEngine.HandleOrderTurbineRepower`, `TurbineSubsystemsEngine` `TURBINE_REPOWERED` handler, and `TurbineUpgradeWindow` / `TurbineUpgradeViewModel`. Verified by `TurbineCatalogAndRepoweringTests`, `ComprehensiveDialogViewModelTests`, `202/202` `WindPark.Tests`, `49/49` `WindPark.UI.Tests` (`251/251` total), `validate.py`, and `0w/0e` build.

### ✅ `[BL-062]` Developer `--clean-start` CLI Flag (Fresh Local User-Data Reset for Testing)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Pay attention—I am <i>done</i> hunting down local app data folders by hand every single time I want to test a fresh first-run launch, <b>BUT</b> right now QA and devs have no safe, automatic way to wipe local player data before repositories and UI windows initialize, <b>THEREFORE</b> add the <code>--clean-start</code> CLI flag and <code>WINDPARK_CLEAN_START</code> env var backed by a strictly contained <code>LocalUserDataCleaner</code> so testing a spotless first run takes one switch—and still stacks cleanly with <code>--debug-ui</code>!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Low
- **Details:** Added the developer `--clean-start` / `-clean-start` CLI flag (plus `WINDPARK_CLEAN_START=1|true` env var and `--no-clean-start` override) to wipe all locally persisted player-created files under `%LOCALAPPDATA%\WindPark\` before repositories, audio caches, or UI windows initialize—guaranteeing a clean first-run environment for QA and regression testing while remaining composable with `--debug-ui`.
- **Technical Notes:** Extended `src/adapters/Session/LaunchOptions.cs`, created `src/persistence/LocalUserDataCleaner.cs` with strict directory containment (rejecting root paths, non-`WindPark` folders, and repository roots), and wired immediate pre-init execution in `src/app/App.xaml.cs` before constructing `SaveSlotRepository` or `ScadaAudioService`. Verified by `LaunchOptionsTests` and `LocalUserDataCleanerTests` (`13/13` passing).

### ✅ `[BL-058]` Fleet Supervisory Commands Card & Unified Turbine Control Interlock Audit

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />When a monster storm is bearing down on my whole plant, I should <i>not</i> have to click through thirty individual turbines to park or LOTO them, <b>BUT</b> right now fleet-wide supervisory commands are missing from <code>GlobalFeatheringWindow</code> and interlock rules aren't unified across every console, <b>THEREFORE</b> add a dedicated <code>FLEET SUPERVISORY COMMANDS</code> card (<code>WP_GFEATH_SUPERVISORY_CARD</code>) with 8 fleet controls—including <code>Derate 70%</code>, <code>Spin-Down / Park</code>, and safe parked-only <code>Engage Fleet LOTO</code> and <code>Remove Fleet LOTO</code>—backed by one unified interlock audit!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Added a dedicated **`FLEET SUPERVISORY COMMANDS`** card (`WP_GFEATH_SUPERVISORY_CARD`) directly above `WP_GFEATH_FLEET_CARD` in `GlobalFeatheringWindow` (inside a vertically scrollable 3-row shell preserving the pinned `CLOSE` footer at `1280x720`) and unified supervisory command interlocks across fleet, detail, main SCADA, and engine layers:
  - **8 Fleet Supervisory Controls:** `Derate 70%`, `Full 100%`, `Spin-Down / Park`, explicit **`Engage Fleet LOTO`** (strictly parked units only, never auto-parking spinning rotors) and **`Remove Fleet LOTO`** (neutral crew-safety confirmation targeting all LOTO-locked units), `Restart Fleet`, `Reboot Fleet PLC`, and right-aligned high-risk **`FLEET EMERGENCY`**. Every command opens `ConfirmActionDialog` with exact **Affected vs. Skipped** unit counts and reasons, dispatches strictly to eligible turbine IDs, and provides immediate ViewModel pending/executing visual feedback.
  - **Centralized Supervisory Eligibility & Engine Safety Guards:** Unified `TurbineDetailViewModel`, `ScadaMainViewModel` (including `PLANT EMERGENCY` parity with `FLEET EMERGENCY`), and `GlobalFeatheringViewModel` on one shared `TurbineSupervisoryEligibility` evaluator covering LOTO-only removal, pre-staged derate caps on parked units, proactive `Reboot PLC` on healthy or fault-tripped non-LOTO units (disabled under LOTO/E-Stop/catastrophic/fire), pitch-safety lockout, and under-construction exclusion, paired with defense-in-depth engine-side LOTO guards in `TurbineSubsystemsEngine` for `COMMAND_TURBINE_SPIN_DOWN_PARK`, `EMERGENCY_STOP_TURBINE`, and `PLANT_EMERGENCY_STOP`.
- **Technical Notes:** Added `src/ui/Helpers/TurbineSupervisoryEligibility.cs` and updated `src/engines/turbine-subsystems/TurbineSubsystemsEngine.cs`, `src/ui/GlobalFeatheringWindow.xaml(.cs)`, `src/ui/ViewModels/GlobalFeatheringViewModel.cs`, `src/ui/TurbineDetailWindow.xaml`, `src/ui/ViewModels/TurbineDetailViewModel.cs`, `src/ui/MainWindow.xaml(.cs)`, and `src/ui/ViewModels/ScadaMainViewModel.cs`. Verified by `TurbineSupervisoryInterlocksAndFleetTests` (`43/43` `WindPark.UI.Tests`), `LotoSafetyAndBreachConsequencesTests` (`187/187` `WindPark.Tests`, `230/230` total), `validate.py`, and build `0w/0e`.

### ✅ `[BL-059]` 8-Map Realignment: West Texas (Southern High Plains) Beginner Default Map, Nebraska Intermediate Repositioning & Real 4-Seasons Climate Engine

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Wait a second—tossing brand-new rookies straight into brutal Nebraska Plains storms on Day 1 is hilarious, sure, <b>BUT</b> our beginner map needs a steady wind corridor while Nebraska belongs in Intermediate alongside a proper four-season climate cycle, <b>THEREFORE</b> expand to 8 playable US-state maps by promoting West Texas (<code>texas-high-plains</code>) as the new <code>TUTORIAL</code> default with its steady <code>210°</code> corridor, move Nebraska to <code>STANDARD</code> without breaking legacy saves, and turn on a real 4-seasons climate engine!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Medium
- **Details:** Realigned WindPark from 7 to **8 playable US-state maps**, promoting **West Texas (`texas-high-plains`, Southern High Plains / Amarillo–Lubbock Corridor)** to the new default beginner map (`difficulty: "TUTORIAL"`, `MapPresetLoader.DefaultMapId = "texas-high-plains"`, NWS WFO `AMA`) and repositioning **Nebraska (`nebraska-great-plains`)** as the Intermediate (`STANDARD`) Central Plains storm-track career while keeping legacy Nebraska saves 100% compatible:
  - **Purpose-Built `210°` S/SW Dual-Feeder Starter & 48-Pad Layout:** 6 starter turbines (`4 × geared-dfig-3mw`, `2 × direct-drive-6mw`) split across **2 live MV feeders (`FDR-001` & `FDR-002`)** so both `FDR-001-IED` and `FDR-002-IED` report live power/current on Shift 1; upwind `TUR-001..003` and staggered `TUR-006` sit in clean freestream while `TUR-004` & `TUR-005` exhibit teachable `~9.5%` grazing wakes steerable cleanly to `0%` via `-15°` Yaw Wake Steering, expanding to 48 pads (6 per feeder across `FDR-001..FDR-008`) and 15 modular BESS rack slots (`4.0 MW / 16.0 MWh` starter).
  - **Real 4-Seasons Annual Temperature & Market Progression (`SeasonalClimateMath`):** Wired `baselineAmbientTempC`, `seasonalTempAmplitudeC`, and `seasonStartDayOfYear` (`91` = April 1 Spring start) into `WeatherSiteEngine`, `PlantBessGridEngine`, `MapPresetLoader`, `SaveGameMigrator`, and `ScadaMainViewModel` (`SPRING` → `SUMMER PEAK` → `AUTUMN` → `WINTER`) so every map experiences authentic 365-day seasonal temperature swings synchronized with market curves and wildlife migrations.
  - **Full Event, Wrench & UI Parity:** Audited and aligned all 41 Events and 34 Wrenches (balanced 4-season High Plains mix including heat domes, haboob dust, derechos, brush fire, hail, and low-weight winter icing; excluding offshore, seismic, PSPS, blizzard, canyon, Santa Ana, mountain hiker, and hunter hazards), added friendly `BEGINNER` (emerald) / `INTERMEDIATE` (teal) badges and canonical `TUTORIAL → STANDARD → CHALLENGE → EXTREME` sorting in `MapSelectorViewModel` / `MapPresetLoader`, and fixed `LostMwhByCurtailment` sub-bucket rounding drift in `PlantBessGridEngine`.
- **Technical Notes:** Updated `schemas/domains/weather-site.schema.json` + `.agents/skills/schema-weather-site/SKILL.md` (`0.13.0`), `docs/catalog/maps/texas-high-plains.md`, `docs/catalog/maps/nebraska-great-plains.md`, 35 Event/Wrench markdown specs, `docs/catalog/TAXONOMY.md`, `tools/catalog-generator/generate_presets.py`, `data/**`, `DomainStates.cs`, `NwsWeatherBulletinFormatter.cs`, `WeatherSiteEngine.cs`, `PlantBessGridEngine.cs`, `ChaosEngine.cs`, `MapPresetLoader.cs`, `SimulationSessionHost.cs`, `SaveGameMigrator.cs`, `MapSelectorViewModel.cs`, `MapSelectorDialog.xaml(.cs)`, `GameMenuViewModel.cs`, `ScadaMainViewModel.cs`, and `README.md`. Verified by `validate.py` (`16 schemas, 7 schema skills, 91 data presets`), `TexasRealignmentAndFourSeasonsTests` (`186/186` `WindPark.Tests`), `40/40` `WindPark.UI.Tests`, headless Texas runner (`73/73` modules OK), and build `0w/0e`.

### ✅ `[BL-051]` 4-Tier Hierarchy-First CMMS Ticketing & Dispatch Console Redesign

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />If a single sensor dies on one controller, I want to dispatch the exact qualified crew right to that component like a real utility boss, <b>BUT</b> right now the Dispatch Console doesn't mirror our 4-tier OT/SCADA hierarchy or surface live controller and sensor health badges during ticket creation, <b>THEREFORE</b> rebuild <code>DispatchOrderWindow</code> and the dispatch catalog around a hierarchy-first CMMS flow (<code>Plant-Wide</code> → <code>Asset</code> → <code>Tracked OT Controller</code> → <code>Physical Sensor</code>) paired with live health badges and qualified responder routing!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** High
- **Details:** Rebuilt the Dispatch Console (`DispatchOrderWindow` / `DispatchOrderViewModel`) and `data/dispatch/dispatch-catalog.json` around an authentic 4-tier hierarchy-first utility CMMS ticketing flow aligned 1:1 with WindPark's **Rigid 4-Tier OT/SCADA Asset-to-Sensor Hierarchy**: (1) **Target Scope & Asset Hierarchy** (`Tier 1: Plant-Wide` → `Tier 2: Asset / Unit` → `Tier 3: Tracked OT Controller` with live `ControllerModuleCatalog` health badges → `Tier 4: Physical Sensor` with live status badges), (2) **Qualified Responder Team** (`On-Site Plant Field Crew`, `Specialist Contractor`, `Survey & Diagnostics Team`, `Compliance & Safety Audit Team`, `Emergency Services (911 / USCG)` mapped cleanly onto the existing 3 underlying crew pools), (3) **Standardized CMMS Job Action** (`INSP`, `ANLZ`, `COMP`, `TEST`, `CALB`, `SERV`, `REPR`, `OVHL`, `PTRL`, `EMRG`), and (4) **Tier-1 Plant-Wide Master + Child Expansion** (`pw-site-security-sweep`, `pw-site-grounds-wildlife-survey`, `pw-fleet-compliance-sweep`, `pw-fleet-faa-beacon-audit`, `ec-fleet-drone-blade-survey`) expanding automatically into 1 live-updating Master ticket plus linked per-unit / per-zone child tickets with cascading cancellation.
- **Technical Notes:** Extended `schemas/domains/work-emergency.schema.json`, `schemas/presets/dispatch-catalog.schema.json`, `.agents/skills/schema-work-emergency/SKILL.md` (`0.13.0`), `DispatchContracts.cs`, `DomainStates.cs`, `WorkFleetEmergencyEngine.cs`, `DispatchOrderViewModel.cs`, and `DispatchOrderWindow.xaml`. Verified by `validate.py`, `ExpansionWorkOrdersTests` (`153/153` core tests), `CmmsDispatchConsoleViewModelTests` (`31/31` UI tests), and Release build `0w/0e`.

### ✅ `[BL-050]` Capital Expansion Master & Per-Phase Work Orders in SCADA Work Orders List

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />I just dropped millions ordering a new turbine and a substation upgrade so I expect to track every phase of construction right in my main Work Orders queue, <b>BUT</b> right now <code>ORDER_NEW_TURBINE</code> and <code>ORDER_SUBSTATION_UPGRADE</code> hide their construction stages and exact LOTO, crane, and weather blockers away from regular maintenance, <b>THEREFORE</b> auto-spawn a locked-priority <code>★ [MASTER]</code> Capital Work Order with linked <code>↳</code> per-phase child tickets (<code>P1..P4</code> for turbines, <code>P1..P2</code> for <code>SUB-001</code>) and live <code>GATE:</code> blocker callouts right in the SCADA Work Orders list!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Medium
- **Details:** Wired **Turbine Construction** (`ORDER_NEW_TURBINE`) and **Substation Tier Upgrades** (`ORDER_SUBSTATION_UPGRADE`) in `WorkFleetEmergencyEngine` to automatically spawn a live-updating **Master Capital Work Order** plus linked **per-phase child Work Orders** (4 construction phases `P1..P4` for turbine builds; 2 phases `P1..P2` for `SUB-001` Substation Upgrades) directly in the main SCADA Work Orders list (`★ [MASTER]` / `↳` hierarchy with live `GATE:` blocker callouts). Enforced locked capital priority, surfaced exact LOTO/crane/weather gate blockers in `WorkOrderDetailWindow`, and added pre-Electrical-Tie-In project cancellation with 10% demobilization fee, child cascade, and heavy-crane release.
- **Technical Notes:** Implemented on the shared `0.13.0` CMMS Work Order schema across `WorkFleetEmergencyEngine.cs`, `ScadaMainViewModel.cs`, and `WorkOrderDetailViewModel.cs`. Verified by `ExpansionWorkOrdersTests` (`153/153` core tests), `31/31` UI tests, `validate.py`, and Release build `0w/0e`.

### ✅ `[BL-003]` Packaged Standalone Windows 11 Playtest & Steam-Ready Release Tooling

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Telling playtesters to install a .NET SDK and compile from source is a <i>fantastic</i> way to have zero playtesters, <b>BUT</b> right now we don't have a clean, repeatable Windows 11 release package or SteamPipe-ready build pipeline, <b>THEREFORE</b> build a one-command release packaging toolchain stamped at <code>0.5.0-playtest</code> that runs schema validation and both xUnit suites, publishes a self-contained <code>win-x64</code> bundle with zero <code>.pdb</code> clutter, includes debug launch helpers, and drops ready-to-roll SteamPipe <code>.vdf</code> configs!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟣 **MVP**
- **Approximate Effort:** Medium
- **Details:** Delivered the SteamPipe-aligned Windows 11 release packaging toolchain stamped at default version `0.5.0-playtest` (`src/app/WindPark.App.csproj`, `tools/publish-release.ps1`, `.gitignore` `dist/` exclusion, `docs/release/steampipe-app-build.vdf`, `docs/release/steampipe-depot-win64.vdf`, and `docs/release/RELEASE_PLAYBOOK.md`). `tools/publish-release.ps1` runs schema/preset validation, both xUnit test suites, self-contained multi-file `win-x64` publish (`PublishSingleFile=false`, zero `.pdb`), recursive `data/` bundling, `Launch-Debug-UI.cmd` & `Playtest-QuickStart.txt` generation, optional Authenticode code signing (`-CertThumbprint` / `-PfxPath`), portable `.zip` + SHA-256 packaging, and optional `-SmokeTest` / `-DryRun` verification.
- **Technical Notes:** Per operator preference, `tools/publish-release.ps1` and `docs/release/` SteamPipe templates were authored and dry-run verified (`-Version "0.5.0-playtest" -DryRun`) without publishing into `dist/` yet; run `.\tools\publish-release.ps1` whenever ready to cut `dist/WindPark-win-x64/` and `dist/WindPark-v0.5.0-playtest-win-x64.zip`. Verified by dry-run execution, `validate.py`, 149/149 `WindPark.Tests`, 28/28 `WindPark.UI.Tests`, and Release build 0w/0e.

### ✅ `[BL-013]` Automated UI ViewModel & Dialog State Unit Tests

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Trust me, I am <i>not</i> clicking through every single SCADA dialog by hand after every tweak just to pray we didn't break a button or LOTO gate, <b>BUT</b> right now our WPF dialogs and ViewModels lack headless automated test coverage to catch regressions before players do, <b>THEREFORE</b> expand <code>WindPark.UI.Tests</code> to 28 headless xUnit tests across 9 files covering <code>GlobalFeatheringViewModel</code>, <code>TurbineDetailViewModel</code>, <code>GameMenuViewModel</code>, and <code>CrewResourceStatusViewModel</code> so broken dialog logic gets busted without even opening a window!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** ⚪ Low
- **Approximate Effort:** Medium
- **Details:** Expanded headless xUnit UI ViewModel coverage (`tests/WindPark.UI.Tests/` — 28 tests across 9 test files) to cover every major shipped and Wave 1–4 SCADA dialog without requiring an interactive desktop session: `GlobalFeatheringViewModel` (consolidated fleet policies, profiles, offshore shadow-flicker disable), `TurbineDetailViewModel` (direct heater/HVAC/yaw/untwist/derate controls, LOTO gating & immediate pending feedback), `GameMenuViewModel` (5-slot save management, custom plant names & deletion), `CrewResourceStatusViewModel` (hire/dismiss gating & immediate pending 24h Crew Rest feedback), `SensorDetailViewModel` & `AlertsManagementViewModel` (watch, reboot guard, OEM silence allow-list & `USR-*` CRUD), `WorkOrderDetailViewModel` (priority pricing, lead-days clamping, freight expedite & cancel commands), alongside `DispatchOrderViewModel`, `BessGridControlViewModel`, `FarmExpansionViewModel`, `FinancialReportViewModel`, `LogisticsStatusViewModel`, `MapSelectorViewModel`, `SettingsViewModel`, and `ScadaAudioService`.
- **Technical Notes:** Added `tests/WindPark.UI.Tests/ComprehensiveDialogViewModelTests.cs` (strictly honoring `src/ui/` architectural separation with zero cross-engine imports). Verified by 28/28 `WindPark.UI.Tests`, 149/149 `WindPark.Tests`, `validate.py`, and Release build 0w/0e.

### ✅ `[BL-043]` Expanded Settings Console (Rename Plant, Configurable Autosave & Operator Preferences)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Hold on—if I'm running this wind empire, I should get to name my own plant and decide how often it autosaves, <b>BUT</b> right now <code>SettingsWindow</code> only handles audio and alerts with zero career naming or persistence preferences, <b>THEREFORE</b> expand <code>SettingsWindow</code> with modular <code>Plant &amp; Career</code> and <code>Autosave &amp; Persistence</code> sections so <code>CustomPlantName</code> propagates everywhere from the console header to save-slot cards and I can set <code>3h / 6h / 12h / 24h</code> autosave intervals, save-on-exit, or smash <code>Save Now</code> whenever I want!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Low
- **Details:** Expanded the modular `SettingsWindow` console with two new sections alongside Audio & Alerts: **Plant & Career** (`PlantSettingsSection` / `PlantSettingsViewModel` — live plant renaming propagating into the SCADA console header, Operational Log, and `GameMenuWindow` save-slot cards, persisted as `CustomPlantName` in `SaveGameDocument`) and **Autosave & Persistence** (`AutosaveSettingsSection` / `AutosaveSettingsViewModel` — periodic autosave toggle, `3h / 6h / 12h / 24h` interval selector, save-on-exit toggle, and Save Now trigger persisted in `user-settings.json` and wired live into `SimulationSessionHost.ConfigureAutosave`).
- **Technical Notes:** Updated `schemas/runtime/save-game.schema.json` + `.agents/skills/schema-tick-save/SKILL.md` (`0.10.0`), `SaveGameModels.cs`, `SaveSlotRepository.cs`, `ISimulationSessionHost.cs`, `SimulationSessionHost.cs`, `UserSettingsModels.cs`, `SettingsViewModel.cs`, `SettingsWindow.xaml(.cs)`, `GameMenuWindow.xaml.cs`, `ScadaMainViewModel.cs`, `MainWindow.xaml.cs`, and `App.xaml.cs`. Verified by `SettingsConsoleViewModelTests` (22/22 UI tests), 149/149 core tests, `validate.py`, and Release build 0w/0e.

### ✅ `[BL-044]` Low-Stamina Crew Task Failure & Equipment Damage Risk Curve

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Believe me, I'd love to work my field crews at <code>0%</code> stamina forever like tireless robots, <b>BUT</b> right now exhausted plant crews and external contractors finish jobs with zero fatigue failure penalty or risk of wrecking my expensive gear, <b>THEREFORE</b> wire a deterministic seeded risk curve for both plant crews and contractors—climbing from <code>2%</code> at <code>20%</code> stamina all the way to <code>25%</code> at <code>0%</code>—that aborts exhausted dispatches with <code>WO-301</code> incomplete work or <code>WO-302</code> accidental equipment damage!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Low
- **Details:** Implemented the exact canonical low-stamina task failure & accidental equipment damage risk curve identically for both **Plant Field Crews** and **External Contractors** (`0%` above `20%` stamina; `2%` at `20%` → `4%` at `10%` → `10%` at `5%` → `12%` at `4%` → `15%` at `3%` → `18%` at `2%` → `20%` at `1%` → `25%` at `0%`) evaluated deterministically via `WORK_FLEET_EMERGENCY` seeded PRNG substreams: failed rolls abort work orders (`ABORTED_FAILED`) as either an incomplete dispatch (`WO-301`, `WORK_ORDER_FAILED_FATIGUE`) or accidental equipment damage (`WO-302`, `CREW_FATIGUE_EQUIPMENT_DAMAGE` → `-10%` turbine health & `+12%` wear in `TurbineSubsystemsEngine`), paired seamlessly with `BL-006`'s fatigued latent maintenance defects.
- **Technical Notes:** Added `WorkFleetEmergencyEngine.ComputeLowStaminaFailureProbability`, wired `INTERNAL_FATIGUE_EQUIPMENT_DAMAGE` into `TurbineSubsystemsEngine.cs`, and verified via `Wave4LowStaminaFailureCurveTests` (149/149 core tests), 21/21 UI tests, `validate.py`, and Release build 0w/0e.

### ✅ `[BL-033]` Shadow Flicker Envelopes & Synchronized FAA Aviation Obstruction Lighting Compliance

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Oh, great, just great—I want realistic onshore compliance stakes for both spinning blade shadows and blinking FAA beacons, <b>BUT</b> right now neither shadow flicker permits nor aviation obstruction lighting exist in the simulation, <b>THEREFORE</b> add onshore sunrise/sunset shadow flicker envelopes with optional auto-curtailment and <code>FLICK-301</code> <code>$12,000</code> permit fines, plus tracked <code>{uid}-AVIA-LGT</code> beacons with <code>AVIA-201</code> burnout warnings and a 48-hour grace window before <code>AVIA-401</code> slaps me with a <code>$20,000</code> FAA fine!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** ⚪ Low
- **Approximate Effort:** Low
- **Details:** Implemented onshore clear-sky sunrise/sunset shadow flicker envelopes (strictly disabled on `OFFSHORE` maps), optional **Auto Shadow-Flicker Curtailment** inside the consolidated `GlobalFeatheringWindow`, annual 30-hour residential permit allowance with `FLICK-301` (`\$12,000` fine + `PublicSentimentScore` erosion), 4-tier tracked FAA/ICAO Aviation Obstruction Beacon sensors (`{uid}-AVIA-LGT` under `{uid}-RTU-CMS`, 31 sensors/turbine) with `AVIA-201` burnout warning and **48-hour FAA repair grace window** (`AVIA-401` `\$20,000` fine if overdue), and promoted `aviation-beacon-strobe-burnout.md` & `faa-compliance-audit-sweep.md` to `SHIPPED_READY` achieving **100% live catalog readiness (41/41 Events & 34/34 Wrenches)**!
- **Technical Notes:** Updated `schemas/domains/weather-site.schema.json`, `schemas/domains/turbine.schema.json` + paired skills, `DomainStates.cs`, `SensorHealthContracts.cs`, `ScadaSensorStatusBuilder.cs`, `WeatherSiteEngine.cs`, `TurbineSubsystemsEngine.cs`, `ChaosEngine.cs`, `PlantBessGridEngine.cs`, and `GlobalFeatheringWindow.xaml` / `GlobalFeatheringViewModel.cs`. Verified by `Wave4ShadowFlickerAndFaaBeaconsTests` (146/146 core tests), 21/21 UI tests, `validate.py`, and Release build 0w/0e.

### ✅ `[BL-006]` Expanded Chaos Engine Multi-Layered Diagnostic Scenarios (Wave 1 Chains & Catalog Promotion)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Single-alarm faults are for babies—I want nasty, multi-layered mystery crises that actually make operators sweat, <b>BUT</b> right now the hidden Chaos Engine doesn't have enough slow-burn cascading diagnostic chains across yaw, transformers, wildfires, and site security, <b>THEREFORE</b> ship all six Wave-1 multi-layered scenarios—including <code>yaw-brake-drag-heat-cascade</code>, <code>substation-xfmr-cooling-dga-creep</code>, and the 730-day-regrowth <code>brush-wildfire-front</code> (<code>FIRE-405</code>)—strictly behind the Chaos Visibility Firewall so nobody gets handed the root cause on a silver platter!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** High
- **Details:** Completed all 6 Wave-1 multi-layered hidden diagnostic chains and site crises integrated with the deterministic Chaos Engine & strict Chaos Visibility Firewall: (1) Yaw Brake Drag & Heat Cascade (`yaw-brake-drag-heat-cascade`), (2) Substation Transformer Cooling & DGA Creep (`substation-xfmr-cooling-dga-creep` via `BL-032`), (3) Multi-Trigger Wildfire Front (`brush-wildfire-front`, `FIRE-405`, 730-day regrowth cooldown, and Fire/SAR `HasQualifyingEmergency` qualification cleanly separated from off-site smoke plumes), (4) Perimeter Intrusion & Sabotage (`BL-024` + `community-protest-escalation`), (5) Cold-Mist Asymmetric Rime-Icing Rotor Imbalance (`rime-icing-rotor-imbalance`, deceptive `VIB-401` with nominal oil debris), and (6) Fatigued-Crew Latent Maintenance Defects (`0%` risk for rested crews `> 20%` stamina; exact `2%..25%` curve for `<= 20%` stamina seeding `IMPROPER_TORQUE_ALIGNMENT` / `INCOMPLETE_SEAL` manifesting at `>= 75%` load via `VIB-302`) plus non-spoiling qualitative field crew diagnostic observations (`INSP-105`), utility blackout / PSPS event wiring (`GRID-401`/`PSPS-401`), and catalog promotion bringing **41/41 Events** and **33/34 Wrenches** live (`SHIPPED_READY` / active; leaving only `aviation-beacon-strobe-burnout` for Wave 4 `BL-033`).
- **Technical Notes:** Updated `DomainStates.cs`, `WeatherSiteEngine.cs`, `WorkFleetEmergencyEngine.cs`, `TurbineSubsystemsEngine.cs`, `PlantBessGridEngine.cs`, `ChaosEngine.cs`, and promoted 6 remaining Phase-C2 catalog Markdowns/JSON presets. Verified by `Wave3ChaosMultiLayeredChainsTests` (144/144 core tests), 21/21 UI tests, `validate.py`, and Release build 0w/0e.

### ✅ `[BL-028]` Wildlife & Avian/Bat Smart Curtailment (Raptor Radar, Raised Cut-In Speed & Hidden Public Sentiment)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Listen up—I love money, okay, I <i>really</i> love money, and I want real wildlife trade-offs where protecting raptors and bats actually clashes with my megawatt output, <b>BUT</b> right now there's zero avian or bat activity to manage and public sentiment never reacts, <b>THEREFORE</b> hook <code>MET-001-AVIAN-RDR</code> (<code>WILD-201</code>) and <code>MET-001-BAT-DET</code> (<code>WILD-202</code>) into <code>MET-001-RTU</code> with seasonal migration windows, add <code>MANUAL</code> vs. <code>AUTO_SMART</code> curtailment in <code>GlobalFeatheringWindow</code>, and make faulted detectors realistically fail open so lazy maintenance still comes back to bite you!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Implemented Avian/Raptor Surveillance Radar (`MET-001-AVIAN-RDR`, `WILD-201`) and Ultrasonic Acoustic Bat Detector (`MET-001-BAT-DET`, `WILD-202`) linked to `MET-001-RTU` with 100% 4-tier OT/SCADA parity, seasonal/diurnal migration & warm-evening bat activity windows, Manual vs. Automated Wildlife Smart Curtailment (`SET_CURTAILMENT_MODE`: `MANUAL | AUTO_SMART`) inside the consolidated `GlobalFeatheringWindow`, realistic fail-open curtailment whenever the avian radar or bat detector is faulted, strictly `INTERNAL_ONLY` latent wildlife strike accumulation & delayed grounds carcass discovery (`WILD-301` USFWS fine settled in `PlantBessGridEngine` + sharp `PublicSentimentScore` erosion chaining into community protests), and promoted `migratory-raptor-peak-window.md` to `SHIPPED_READY`.
- **Technical Notes:** Updated `schemas/domains/weather-site.schema.json` + `.agents/skills/schema-weather-site/SKILL.md` (`0.10.0`), `DomainStates.cs`, `SensorHealthContracts.cs`, `ScadaSensorStatusBuilder.cs`, `WeatherSiteEngine.cs`, `TurbineSubsystemsEngine.cs`, `ChaosEngine.cs`, `PlantBessGridEngine.cs`, and `GlobalFeatheringWindow.xaml` / `GlobalFeatheringViewModel.cs`. Verified by `Wave3WildlifeCurtailmentAndSentimentTests` (139/139 core tests), 21/21 UI tests, `validate.py`, and Release build 0w/0e.

### ✅ `[BL-030]` Yaw System Mechanics: Down-Tower Cable-Twist Untwist Cycles & Yaw-Offset Wake Steering

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Honestly, I want real yaw physics where nacelles can't spin in circles forever without twisting up their cables and where I can actually steer wakes away from downstream turbines, <b>BUT</b> right now yaw lacks cable-twist limits and intentional wake-steering offsets, <b>THEREFORE</b> add automatic and proactive <code>YAW_CABLE_UNTWIST</code> cycles (plus the <code>yaw-cable-twist-limit-hang</code> <code>YAW-301</code> wrench) and per-turbine <code>-15°</code> to <code>+15°</code> wake steering (<code>SET_WAKE_STEERING_OFFSET</code>) using shared Jimenez wake-cone math so both the physics engine and 2D SCADA map deflect wakes in lockstep!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Implemented automatic & proactive down-tower cable untwist cycles (`YAW_CABLE_UNTWIST`, `COMMAND_YAW_UNTWIST`, `YAW-103`/`YAW-104`, plus `yaw-cable-twist-limit-hang` wrench `YAW-301` recovery), per-turbine intentional yaw-offset wake steering (`-15°..+15°`, `SET_WAKE_STEERING_OFFSET`) with realistic nacelle slewing, $\cos^2\theta$ upstream output trade-off & cyclic wear scaling, shared Jimenez lateral wake-cone deflection (`WakeConeGeometry.ComputeSteeredWakeBasis`) used 1:1 by both `WeatherSiteEngine` wake physics and 2D SCADA map wake rendering (`MainWindow.xaml.cs`), per-turbine yaw steering + `Untwist Now` controls in `TurbineDetailWindow`, per-turbine yaw offset selectors & custom profile persistence (`TurbineYawOffsetsDeg`) in `GlobalFeatheringWindow` / `FeatheringProfileStore`, and promoted `yaw-cable-twist-limit-hang.md` to `SHIPPED_READY`.
- **Technical Notes:** Updated `schemas/domains/turbine.schema.json` + `.agents/skills/schema-turbine/SKILL.md` (`0.20.0`), `WakeConeGeometry.cs`, `FeatheringProfileStore.cs`, `DomainStates.cs`, `TurbineSubsystemsEngine.cs`, `MainWindow.xaml.cs`, `GlobalFeatheringWindow.xaml`, and `TurbineDetailWindow.xaml`. Verified by `Wave3YawUntwistAndWakeSteeringTests` (138/138 core tests), 21/21 UI tests, `validate.py`, and Release build 0w/0e.

### ✅ `[BL-029]` Lightning Strike Events, Blade LPS Receptor Health & Grounding Resistance Inspections

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />When a million-volt bolt of lightning smacks my turbine blades, something <i>way</i> more dramatic than nothing should happen, <b>BUT</b> right now thunderstorms don't track direct strikes or punish neglected lightning protection receptors, <b>THEREFORE</b> wire deterministic strikes into <code>{uid}-LPS-CNT</code> against hidden <code>LpsReceptorIntegrityPct</code>—escalating from clean <code>LPS-101</code> shunts to <code>LPS-201</code> converter surge trips and catastrophic <code>LPS-401</code> / <code>FIRE-901</code> shattered blades with 20% fire risk unless you keep up with <code>LPS-102</code> grounding inspections!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Implemented deterministic convective thunderstorm & lightning-wrench direct strike mechanics: visible strike counting on `{uid}-LPS-CNT` (`{uid}-RTU-CMS`), hidden Blade LPS receptor/down-conductor integrity (`LpsReceptorIntegrityPct`), tiered strike outcomes (`LPS-101` intact shunt → `LPS-201` degraded converter surge trip → `LPS-401` / `FIRE-901` compromised shattered composite blade tip with subsurface delamination & 20% fire risk), automatic LPS continuity verification & refurbishment (`LPS-102`) during 30-day Routine Compliance & `pw-cms-sensor-calibration`, and promoted `atlantic-noreaster-cyclone.md` to `SHIPPED_READY`.
- **Technical Notes:** Updated `schemas/domains/turbine.schema.json` + `.agents/skills/schema-turbine/SKILL.md` (`0.19.0`), `DomainStates.cs`, and `TurbineSubsystemsEngine.cs`. Verified by `Wave3LightningAndLpsTests` (136/136 core tests), 21/21 UI tests, `validate.py`, and Release build 0w/0e.

### ✅ `[BL-032]` Thermal & Cooling Loop Management (Heat-Wave Derating, Smoke-Clogged Intakes & Transformer Oil Alerts)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Sure, I love watching my wind plant tough out a blazing heat wave and wildfire smoke at the exact same time, <b>BUT</b> right now hot thin air doesn't derate aerodynamics and choking smoke plumes or haboob dust storms don't clog nacelle filters or overheat cooling loops, <b>THEREFORE</b> scale aerodynamic output by <code>AirDensityKgM3</code>, clog intakes during <code>WX-209</code> smoke and <code>WX-208</code> dust storms (<code>COOL-201</code>), add <code>FRESH_AIR</code> vs. <code>SMOKE_RECIRC</code> HVAC switching (<code>-80%</code> clogging at <code>+6.5°C</code> internal heat), and cascade progressive <code>THERM-201</code> soft derating straight into <code>THERM-401</code> trips if you ignore it!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Implemented air-density aerodynamic scaling under heat waves (`AirDensityKgM3 / 1.225`), wildfire smoke plume (`WX-209`) & haboob dust storm (`WX-208`) intake filter fouling (`IntakeFilterFoulingPct`, `IntakeFilterDeltaPPa`, `COOL-201`), per-turbine & fleet-wide **HVAC Smoke/Dust Recirculation** (`SET_TURBINE_HVAC_MODE`: `FRESH_AIR` vs. `SMOKE_RECIRC` cutting particulate clogging by `-80%` at `+6.5°C` internal offset), progressive turbine cooling protection (`THERM-201` warning → automatic PLC soft thermal derating → `THERM-401` over-temp trip & winding wear), main 138 kV substation transformer radiator fouling / DGA H₂ escalation (`XFMR-201`/`XFMR-202` → thermal derate → `XFMR-401` trip), dispatchable `pw-cooling-filter-service` & `pw-substation-cooling`, UI controls inside the consolidated `GlobalFeatheringWindow` and `TurbineDetailWindow`, and promoted `wildfire-regional-smoke-plume.md` & `haboob-dust-storm.md` to `SHIPPED_READY`.
- **Technical Notes:** Updated `schemas/common/command-envelope.schema.json`, `schemas/domains/turbine.schema.json`, `schemas/domains/weather-site.schema.json`, `schemas/domains/plant-bess-grid.schema.json` + all 4 paired skills, `data/dispatch/dispatch-catalog.json`, `WeatherSiteEngine.cs`, `TurbineSubsystemsEngine.cs`, `PlantBessGridEngine.cs`, `GlobalFeatheringWindow.xaml`, and `TurbineDetailWindow.xaml`. Verified by `Wave3ThermalCoolingAndSmokeTests` (135/135 core tests), 21/21 UI tests, `validate.py`, and Release build 0w/0e.

### ✅ `[BL-031]` Pitch Hydraulic & Electric Actuator Reliability (High-Frequency Faults, Accumulator Pre-Charge & Asymmetry)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Respect my operational authority—I want realistic blade pitch reliability that actually punishes lazy remote-reset spamming, <b>BUT</b> right now a hydraulic pressure dip feels like a harmless blip I can click away forever without wrecking the accumulator, <b>THEREFORE</b> wire <code>hydraulic-pitch-pressure-dip</code> trips (<code>PITCH-201</code>) to steadily bleed accumulator reserve, worsen seal seepage, and skew blade asymmetry until three trips, <code>&lt;= 50–55%</code> reserve, or <code>&gt;= 3.0°</code> skew slams down a hard <code>PITCH-401</code> safety lockout that forces a real physical repair—because I am <i>not</i> letting sloppy button-mashing turn my rotor into a flying lawnmower!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Implemented realistic blade pitch hydraulic/electric actuator reliability and overspeed safety mechanics: early `hydraulic-pitch-pressure-dip` faults trip units (`FAULT_TRIP`, `PITCH-201` on `{uid}-PLC-PTCH` / `{uid}-PITCH-RESV`) and allow remote restart while degrading accumulator reserve, blade pitch asymmetry, and seal seepage; repeated trips (`>= 3`), critically low reserve (`<= 50–55%`), or blade asymmetry (`>= 3.0°`) escalate into a hard `PITCH-401` safety lockout blocking remote restart/breaker close until physical `pw-rotor-blade-service` (Park + LOTO) restores `100%` reserve and resets lockout; ignored low pitch backup reserve (`<= 60%`) during a utility blackout or high-wind cut-out (`>= 25 m/s`) triggers **`ROTOR-501`** uncontrolled rotor overspeed emergency (`CatastrophicFailure`, heavy gearbox wear jump), while healthy units ride through cleanly. Promoted `pitch-backup-overspeed-crisis.md`, `hydraulic-pitch-pressure-dip.md`, and `blade-pitch-encoder-noise.md` to `SHIPPED_READY`.
- **Technical Notes:** Updated `schemas/domains/turbine.schema.json` + `.agents/skills/schema-turbine/SKILL.md` (`0.17.0`), `DomainStates.cs`, `TurbineSubsystemsEngine.cs`, and 3 catalog presets. Verified by `Wave3PitchReliabilityAndOverspeedTests` (133/133 core tests), 21/21 UI tests, `validate.py`, and Release build 0w/0e.

### ✅ `[BL-027]` Blade Longevity: Leading-Edge Erosion (LEE), Composite Delamination & Drone/Rope-Access Repairs

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Seriously, guys, I want blade leading-edge erosion and composite delamination to feel like real industrial diagnostics instead of psychic telemetry, <b>BUT</b> right now SCADA magically hands me exact erosion percentages from thin air without anyone ever looking at a blade, <b>THEREFORE</b> hide true <code>LeadingEdgeErosionPct</code> and subsurface delamination behind an external <b>Drone Optical/Thermal Blade Inspection</b> (<code>ec-blade-drone-inspect</code>) in dry, <code>&lt; 10 m/s</code> parked conditions that uncovers <code>BLD-105</code>/<code>BLD-205</code> defects while severe erosion (<code>&gt; 35%</code>) quietly steals up to <code>-12%</code> AEP and spikes blade-root strain—so I actually have to fly the drones before my megawatts quietly evaporate!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Medium
- **Details:** Moved exact live `LeadingEdgeErosionPct` and subsurface composite delamination behind `InspectedLeadingEdgeErosionPct` + `LastBladeDroneInspectionDay` in SCADA/UI readouts (`TurbineDetailViewModel`, `ScadaSensorStatusBuilder`) until an External Contractor **Drone Optical/Thermal Blade Inspection** (`ec-blade-drone-inspect`, dry & `< 10 m/s`, Parked, No LOTO) reveals measured LEE % and thermal delamination (`BLD-105`/`BLD-205`). Coupled severe erosion (`> 35%`) to aerodynamic AEP drag (`-2%` to `-12%`) and blade-root strain (`+420 µε` under delamination), added **Rope-Access Blade Composite & LEP Tape Repair** (`ec-blade-rope-access-repair`, dry & `< 8 m/s`, Park + LOTO, `-45%` future erosion via LEP coating) and **Heavy-Crane / WTIV Blade Swap** (`ec-heavy-crane-blade-swap`), cleanly partitioned Plant Workforce `pw-rotor-blade-service` to Pitch Hydraulics/Accumulators/Hub Actuators ONLY, and promoted `blade-delamination-propagation.md` & `brief-hail-squall.md` to `SHIPPED_READY`.
- **Technical Notes:** Updated `schemas/domains/turbine.schema.json` + `.agents/skills/schema-turbine/SKILL.md` (`0.16.0`), `data/dispatch/dispatch-catalog.json`, `TurbineSubsystemsEngine.cs`, `WorkFleetEmergencyEngine.cs`, `TurbineDetailViewModel.cs`, and `ScadaSensorStatusBuilder.cs`. Verified by `Wave3BladeErosionAndDroneRepairTests` (131/131 core tests), 21/21 UI tests, `validate.py`, and Release build 0w/0e.

### ✅ `[BL-026]` Blade Icing, Electro-Thermal Anti-Icing/De-Icing & Ice-Throw Safety Exclusion Zones

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Hey, winter weather is supposed to scare me a little on this wind plant, <b>BUT</b> right now freezing precipitation doesn't cake my blades in ice, shake the rotor out of balance, or turn the yard into an ice-throw hazard zone, <b>THEREFORE</b> simulate <code>BladeIceAccumulationPct</code> drag, vibration, and <code>ICE-201</code>/<code>ICE-401</code> alarms alongside <code>120 kW</code> electro-thermal blade heaters (<code>AUTO</code>/<code>MANUAL_ON</code>/<code>OFF</code>) and site-wide <code>ENFORCE_EXCLUSION_LOCKOUT</code> safety zones triggered off <code>ICE-102</code>—because paying a little auxiliary power beats explaining why a frozen chunk of ice flattened a service truck!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Medium
- **Details:** Implemented freezing-precipitation blade ice accretion (`BladeIceAccumulationPct`), aerodynamic drag loss, rotor mass-imbalance vibration & blade-root strain spikes, `ICE-201`/`ICE-401` alarms (`{uid}-PLC-PTCH`), per-turbine & fleet-wide electro-thermal blade heater controls (`AUTO` / `MANUAL_ON` / `OFF`, `120 kW` aux draw, in-flight melt for light ice `<= 35%`, rapid parked de-icing for heavy ice `> 35%`), and operator-enforced site-wide Ice-Throw Safety Exclusion Zones (`ENFORCE_EXCLUSION_LOCKOUT`, `ICE-102` from `MET-001-RTU`, holding non-emergency crews clear of spinning/iced rotors). Exposed per-turbine Blade Heater controls inside `TurbineDetailWindow` and unified fleet-wide Blade Heaters + Ice-Throw Exclusion + Prop Feathering inside `GlobalFeatheringWindow` (`"Fleet Policies & Feathering..."`), and promoted `freezing-rain-ice-storm.md` & `lake-effect-blizzard-lockdown.md` to `SHIPPED_READY`.
- **Technical Notes:** Updated `schemas/common/command-envelope.schema.json`, `schemas/domains/turbine.schema.json` + paired skills (`schema-common` `0.21.0`, `schema-turbine` `0.15.0`), `WeatherSiteEngine.cs`, `TurbineSubsystemsEngine.cs`, `WorkFleetEmergencyEngine.cs`, `GlobalFeatheringWindow.xaml` / `GlobalFeatheringViewModel.cs`, and `TurbineDetailWindow.xaml` / `TurbineDetailViewModel.cs`. Verified by `Wave3BladeIcingTests` (130/130 core tests), 21/21 UI tests, `validate.py`, and Release build 0w/0e.

### ✅ `[BL-040]` Expanded Real-World Utility SCADA Sensor Suite (Phases 1–3 Complete)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />If I'm running a serious utility-grade SCADA desk, I want real IEC 61400-25 telemetry down to the rack and bearing level, <b>BUT</b> right now my BESS, substation, and turbines are missing half the real-world instruments an actual control room depends on, <b>THEREFORE</b> add 20 BESS 4-rack and substation sensors plus 12 new per-turbine points—bringing every unit to 30 tracked sensors like <code>-CONV-DC</code>, <code>-OIL-DEBRIS</code>, <code>-BLD-STRAIN</code>, and <code>-LPS-CNT</code> wired cleanly to the 8 Tier-3 controllers with legacy save backfilling and a scalable <code>WP-TAB-SENSORS</code> filter bar—so nothing on <i>my</i> plant breaks without leaving a proper sensor trail!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** High
- **Details:** Completed all 3 phases of WindPark's IEC 61400-25 utility SCADA sensor suite: Phase 1 (`ad3b7a4`, 20 BESS Bank/4-Rack & Substation sensors + scalable `WP-TAB-SENSORS` filter bar) plus Phases 2 & 3 (12 new per-turbine sensors raising each unit to 30 tracked sensors: `-CONV-DC`, `-CONV-AC`, `-CONV-COOL`, `-PAD-XFMR`, `-GEN-PHASES`, `-GEN-BRG-DE`, `-OIL-DEBRIS`, `-PITCH-ASYM`, `-PITCH-RESV`, `-BLD-STRAIN`, `-LPS-CNT`, `-AIR-FILT`), all 100% linked to the 8 tracked Tier-3 turbine controllers with automatic legacy save backfilling via `EnsureAllTurbineSensors`.
- **Technical Notes:** Updated `schemas/domains/turbine.schema.json` + `.agents/skills/schema-turbine/SKILL.md` (`0.14.0`), `TurbineComponentTelemetry`, `SensorCatalog`, `TurbineSubsystemsEngine.cs`, and `ScadaSensorStatusBuilder.cs`. Verified by `Wave3ExpandedTurbineSensorsTests` (128/128 core tests), 21/21 UI tests, `validate.py`, and Release build 0w/0e.

### ✅ `[BL-042]` BESS PCS Automatic Plant-Demand Mode (`AUTO_PLANT_BALANCE`)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />I am a busy plant director, not a full-time battery babysitter, <b>BUT</b> right now I have to manually flip my BESS between charging and discharging every time wind output crosses grid demand, <b>THEREFORE</b> add <code>AUTO_PLANT_BALANCE</code> PCS mode (<code>CHARGING</code>, <code>IDLE</code>, <code>DISCHARGING</code>, <code>INHIBITED</code>) so the battery automatically soaks up surplus power below <code>95%</code> SoC, covers deficits when the <code>BES-001</code> to <code>SUB-001</code> path is healthy, and instantly inhibits on any breaker, LOTO, thermal lockout, or controller fault—finally letting my battery earn its keep without me hovering over the switch!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** ⚪ Low
- **Approximate Effort:** Low
- **Details:** Added `AUTO_PLANT_BALANCE` PCS mode with live `AutoBalanceSubState` (`CHARGING`, `IDLE`, `DISCHARGING`, `INHIBITED`): automatically charges on excess generation (`< 95%` SoC), holds `IDLE` standby at `>= 95%` SoC, discharges into demand deficits when the full `BES-001` → `SUB-001` electrical path and tracked BMS/PCS/POI controllers are healthy, and immediately inhibits cycling if any breaker, LOTO, fault, thermal lockout, blackout, or controller fault interrupts continuity. Exposed via `[WP-SYS-BESS-AUTO]` in `MainWindow.xaml` (with immediate UI feedback and dynamic rated-MW labels) and `[WP-BESS-AUTO-BALANCE-BTN]` in `BessGridControlWindow`.
- **Technical Notes:** Updated `PlantBessGridEngine.cs`, `MainWindow.xaml`, `ScadaMainViewModel.cs`, `BessGridControlWindow.xaml`, and `BessGridControlViewModel.cs`. Verified by `Wave3AutoPlantBalanceBessTests` (127/127 core tests), `BessGridControlViewModelTests` (21/21 UI tests), `validate.py`, and Release build 0w/0e.

### ✅ `[BL-045]` Realistic Wind-Paired BESS Rebalance & Modular Containerized Capacity Scaling

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Look, if my wind plant grows from a starter site into a massive regional powerhouse, my battery yard needs to scale right alongside it, <b>BUT</b> right now I'm stuck with a fixed one-size-fits-all BESS that can't grow modularly with my substation tier, <b>THEREFORE</b> ship containerized LFP expansion via <code>EXPAND_BESS_BLOCK</code> (<code>+2 MW PCS Skid</code>, <code>+4 MWh LFP Container</code>, or <code>+4 MW / 16 MWh Turnkey 4-Hr Block</code>) bounded by Substation Tier yard ceilings up to <code>80 MW / 320 MWh</code>, complete with acreage tracking, use-case badges, stored-MWh preservation, and capacity-weighted SoH refreshes—so I can build a real utility storage empire one container at a time!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Added modular containerized LFP BESS expansion (`EXPAND_BESS_BLOCK`: `+2 MW PCS Skid`, `+4 MWh LFP Container`, `+4 MW / 16 MWh Turnkey 4-Hr Block`), Substation Tier yard ceilings (`Tier 1: 10 MW/40 MWh`, `Tier 2: 25 MW/100 MWh`, `Tier 3: 80 MW/320 MWh`), live acreage footprint & use-case classification (`RAMP_STABILIZATION`, `CURTAILMENT_CAPTURE`, `DIURNAL_ARBITRAGE`, `HYBRID_FULL_FIRM`), stored-MWh preservation & capacity-weighted SoH refresh on commissioning (`BESS-108` / `BESS-203` from `BES-001-PLC-BMS`), and the **`WP_BESS_EXPANSION_CARD`** modular expansion controls inside `BessGridControlWindow`.
- **Technical Notes:** Updated `schemas/domains/plant-bess-grid.schema.json`, `schemas/common/command-envelope.schema.json` + paired skills (`schema-plant-bess-grid` `0.12.0`, `schema-common` `0.20.0`), `BessSizingCatalog` in `DomainStates.cs`, `MapPresetLoader.cs`, `PlantBessGridEngine.cs`, and `BessGridControlWindow.xaml` / `BessGridControlViewModel.cs`. Verified by `Wave3ModularBessTests` (126/126 core tests), `BessGridControlViewModelTests` (21/21 UI tests), `validate.py`, and Release build 0w/0e.

### ✅ `[BL-049]` 24-Hour Grid Demand, Price & Export Forecast Dashboard, Curtailment Controls & Maintenance Window Hinting

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />How am I supposed to schedule maintenance or dodge negative wholesale pricing like a genius when I'm flying totally blind, <b>BUT</b> right now I have zero 24-hour look-ahead for demand, wind availability, spot <code>$/MWh</code>, or projected BESS <code>SoC %</code>, <b>THEREFORE</b> build the central <b>Grid Market &amp; Forecast</b> tab with a 24-hour vector forecast chart highlighting negative-price danger bands in red and prime off-peak maintenance windows in green alongside one-click Economic Curtailment floors and Manual POI Caps—because I refuse to pay the grid to take <i>my</i> electricity!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Added the 3rd central tab **`Grid Market & Forecast`** (`WP_MAP_TAB_MARKET_FORECAST`) inside `MainWindow` with vector `GridForecastChartRenderer` plotting 24-hour Demand MW, Wind Available MW, dashed POI `maxExportMW` ceiling, Wholesale Spot `$/MWh` (shading negative-price bands red and optimal off-peak maintenance windows green), live POI export marker, and projected BESS `SoC %` strip—without adding right-drawer clutter. Added `WP_BESS_CURTAILMENT_CARD` (Economic Curtailment toggle + Floor `$/MWh` + Manual POI Cap MW + Clear Cap with immediate ViewModel pending feedback) inside `BessGridControlWindow`, inline Maintenance Window Hinting (`WP_DISP_MAINT_HINT_BOX`) inside `DispatchOrderWindow`, and the expanded 6-bucket Lost-MWh + BESS Captured vs. Spilled excess breakdown inside `FinancialReportWindow`.
- **Technical Notes:** Implemented `GridForecastChartRenderer.cs`, `MainWindow.xaml(.cs)`, `ScadaMainViewModel.cs`, `BessGridControlWindow.xaml` / `BessGridControlViewModel.cs`, `DispatchOrderWindow.xaml` / `DispatchOrderViewModel.cs`, and `FinancialReportWindow.xaml` / `FinancialReportViewModel.cs`. Verified by `MarketForecastAndCurtailmentViewModelTests` (21/21 UI tests), 124/124 core tests, `validate.py`, and Release build 0w/0e.

### ✅ `[BL-048]` Grid Controller Demand-Cycle SCADA Alarms & Baseload Plant Outage Capacity-Request Events

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />I want the regional power grid to feel alive and desperate for my megawatts when some neighboring plant trips offline, <b>BUT</b> right now the external grid sits on a predictable loop without realistic regional nuclear, hydro, or peaker emergencies shaking up demand, <b>THEREFORE</b> add state-weighted baseload outage capacity-request events (nuclear scram, hydro spillway maintenance, thermal peaker surge) plus the negative-pricing curtailment wave, piping demand and spot LMP spikes into <code>PlantBessGridEngine</code> with <code>GRID-209</code> advisories—because someone else's outage is <i>my</i> payday!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Medium
- **Details:** Authored 3 durable regional baseload outage capacity-request Event Markdowns (`nuclear-baseload-scram-capacity-call.md`, `hydro-spillway-maintenance-capacity-call.md`, `thermal-peaker-forced-outage-surge.md`) + promoted `negative-pricing-curtailment-wave.md` to `SHIPPED_READY` (41 Events total, 90 validated data presets with 1:1 `docs/catalog/` parity) weighted by US-state nuclear/hydro/coal-gas generation mixes. Wired `ChaosEngine` → `INTERNAL_EVENT_EFFECT` → `PlantBessGridEngine` to lift grid demand & spot LMP and emit `GRID-209` (`ADVISORY`) / `GRID-113` (`INFO`) from `SUB-001-IED-POI`, plus edge-triggered Grid Controller transition alarms (`GRID-110` trough/negative-price entry, `GRID-111` peak ramp, `GRID-206`/`GRID-112` AGC engaged/cleared, `GRID-207` transmission congestion) strictly adhering to the 4-tier OT/SCADA hierarchy with zero per-tick alarm spam.
- **Technical Notes:** Updated `docs/catalog/events/electrical-grid/`, regenerated `data/events/electrical-grid/`, updated `PlantBessGridEngine.cs`, and verified via `validate.py`, `Wave3GridAlarmsAndBaseloadEventsTests` (124/124 core tests), 19/19 UI tests, and Release build 0w/0e.

### ✅ `[BL-047]` Realistic Diurnal/Seasonal Power Demand, External Grid Feed, POI Curtailment, PPC Ramp Control & Expanded Settlement

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Stop pretending the grid magically buys infinite megawatts at a flat rate while town lights die every time the breeze stops, <b>BUT</b> right now demand is an unrealistic bottomless sink with no seasonal spot curves, no external utility feed, and no real POI curtailment physics, <b>THEREFORE</b> replace it with regional RTO/ISO 24-hour seasonal demand and spot-price curves (including overnight negative pricing), an External Utility Grid Feed keeping consumers <code>NOMINAL_STEADY</code> in calm wind while settling strictly plant-only PPA and spot revenue, and 3-cause POI <code>maxExportMW</code> curtailment with PPC ramp control—so my P&amp;L actually respects real market physics!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** High
- **Details:** Replaced unlimited green-energy demand with regional RTO/ISO 24-hour seasonal demand & wholesale spot price curves (Spring/Fall, Summer, Winter; including overnight negative pricing) persisted durably in all 7 `docs/catalog/maps/*.md` files, multi-month secular demand growth, an External Utility Grid Feed keeping consumers `NOMINAL_STEADY` on the Plant & Grid mimic diagram during calm wind while strictly settling farm-only PPA + Spot revenue (including negative-price exposure), 3-cause POI `maxExportMW` curtailment (`AGC_GRID_ORDER`, `TRANSMISSION_CONGESTION`, `ECONOMIC_FLOOR`, plus `MANUAL_POI_CAP`), PPC smooth pitch-to-feather spinning derating, POI ramp-rate clamping & `GRID-208` penalties, BESS curtailment capture & DoD/C-rate/thermal SoH degradation, 24-hour `Forecast24h` projection, and zero-double-count 6-bucket Lost-MWh attribution (`Wind Deficit`, `Grid Curtailment (AGC)`, `Transmission Congestion`, `Economic Curtailment`, `Faults/Derates`, `Maintenance/LOTO`).
- **Technical Notes:** Updated `schemas/presets/map.schema.json`, `schemas/domains/plant-bess-grid.schema.json`, `schemas/common/command-envelope.schema.json` + paired skills (`schema-tick-save`, `schema-plant-bess-grid`, `schema-common`), all 7 `docs/catalog/maps/*.md`, `tools/catalog-generator/generate_presets.py`, `PlantBessGridEngine.cs`, `TurbineSubsystemsEngine.cs`, `ConsumerGridPowerEvaluator.cs`, `PlantGridDiagramRenderer.cs`, and `FinancialLedgerStore.cs`. Verified by `validate.py`, `Wave3MarketDemandCurtailmentTests` (122/122 core tests), 19/19 UI tests, and Release build 0w/0e.

### ✅ `[BL-014]` Core 5-Engine Deterministic Kernel, 4-Stage Loop & Chaos Visibility Firewall

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />If we're going to build a legit industrial wind plant simulator, the foundation better be bulletproof and completely deterministic, <b>BUT</b> without formal contracts, isolated PRNG substreams, and a firewall, the five engines would dissolve into spaghetti and leak hidden faults straight to the UI, <b>THEREFORE</b> stand up the contract-first JSON Schema suite, the 4-stage deterministic <code>SimulationOrchestrator</code>, per-engine seeded RNG streams, supervised <code>ISubsystemModule</code> watchdogs, and a hard Chaos Visibility Firewall—so nobody can peek behind <i>my</i> curtain or blame flaky randomness!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟣 MVP
- **Approximate Effort:** High
- **Details:** Built the contract-first JSON Schema suite (`15` schemas, `7` domain skills, zero-dependency `validate.py`), 4-stage deterministic `SimulationOrchestrator`, isolated per-engine seeded PRNG substreams, supervised multi-threaded `ISubsystemModule` watchdogs, and strict Chaos Visibility Firewall.
- **Technical Notes:** Implemented across `schemas/`, `src/contracts/`, `src/core/`, `src/engines/`, `src/adapters/`, and verified by `ChaosFirewallContractTests`, `SimulatedLatencyAndDeterminismTests`, and `SubsystemFaultIsolationTests`.

### ✅ `[BL-015]` Industrial Windows 11 WPF SCADA Console, 2D Site Map, Wake Cones & Consumer Grid Mimic

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />I didn't sign up to play a spreadsheet in a terminal—I want a legit dark-theme Windows 11 SCADA control room that makes me feel like I own the grid, <b>BUT</b> right now there's no live visual console showing where my wakes are hitting, what the wind is doing, or whether town lights are flickering out, <b>THEREFORE</b> build the full WPF SCADA console with an interactive 2D site map, wind compass, wake cones, color-banded historian chart, Weather Sensors tab, and a live Plant &amp; Consumer Grid Mimic Diagram—complete with <code>--debug-tags</code> for when I'm inspecting every last pixel!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟣 MVP
- **Approximate Effort:** High
- **Details:** Delivered the dark-theme Windows 11 SCADA console with 2D interactive turbine site map, wind compass, wake cones, color-banded wind/export historian chart, Weather Sensors tab, Plant & Consumer Grid Mimic Diagram (steady lights / flickering brownouts / dark outages), and optional `--debug-tags` mode.
- **Technical Notes:** Implemented in `src/ui/` (`MainWindow.xaml`, `SiteMapRenderer.cs`, `PlantGridDiagramRenderer.cs`, `Theme/ScadaTheme.xaml`) and `src/app/`.

### ✅ `[BL-016]` Realistic Physical Delays, Operational Log, Tiered Alarms & Alarms History

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Multi-megawatt turbines do <i>not</i> teleport from full spin to dead stop in a single frame, <b>BUT</b> right now commands snap instantaneously and alarms flash by with no proper rail, history trail, or slowdown protection while I'm running at high speed, <b>THEREFORE</b> enforce multi-stage spin-down, breaker, brake, resync, and PLC reboot delays alongside a severity-coded SCADA Alarms rail, reactivating Alarms History cards, automatic <code>1X</code> slowdown on <code>WARNING+</code>, and a chronological Operational Log with manual <code>+</code> operator notes—so I actually have time to react like a civilized operator!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟣 MVP
- **Approximate Effort:** Medium
- **Details:** Added realistic multi-stage physical spin-down, breaker trip, brake engagement, grid resync, PLC reboot, and posture transitions; vertical left-hand severity-coded SCADA Alarms rail with sensor attribution; two-line Alarms History cards with reactivation; 1X auto-slowdown on WARNING+; and chronological Operational Log with manual `+` operator notes.
- **Technical Notes:** Implemented in `TurbineSubsystemsEngine.cs`, `PlantBessGridEngine.cs`, `SimulationSessionHost.cs`, and `MainWindow.xaml` (`PhysicalDelaysAndOperationalLogTests`, `WeatherAlarmsAndHistoryTests`).

### ✅ `[BL-017]` Operator-Controlled Turbine & Electrical Asset LOTO With Realistic Breach Emergencies

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Safety first, people—I want real two-step Lock-Out / Tag-Out discipline across my turbines and high-voltage switchyard, <b>BUT</b> right now there's nothing stopping a careless operator from re-energizing live gear while a crew is literally inside the cabinet, <b>THEREFORE</b> implement operator-controlled LOTO across turbines, <code>bess-01</code>, feeders, and <code>substation-main</code> with grey <code>[LOTO]</code> lockouts, neutral removal confirmations, and brutal breach consequences (<code>FIRE-903</code>, <code>FIRE-904</code>, <code>EMS-902</code>–<code>911</code>, injuries, and fines) if you yank a lock mid-repair—because ignoring LOTO <i>should</i> ruin your whole week!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟣 MVP
- **Approximate Effort:** High
- **Details:** Implemented two-step isolation & Lock-Out / Tag-Out (LOTO) for both turbines and electrical assets (`bess-01`, `feeder-a`, `feeder-b`, `substation-main`) with grey `[LOTO]` styling, neutral removal confirmations, and realistic subsystem-specific emergencies (`FIRE-903`, `FIRE-904`, `EMS-902`–`911`, injuries, fines, auto-rescue) when LOTO is carelessly removed during active work.
- **Technical Notes:** Implemented in `TurbineSubsystemsEngine.cs`, `PlantBessGridEngine.cs`, `WorkFleetEmergencyEngine.cs`, `PlantGridDiagramRenderer.cs`, and `MainWindow.xaml` (`WP_TAB_PLANT_ISOLATION`, verified in `LotoSafetyAndBreachConsequencesTests`).

### ✅ `[BL-018]` Modular Workforce, Contractor & Emergency Services (911) Dispatch With Fatigue & Authority Fines

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Whenever something catches fire or breaks on my plant, I want real dispatch logistics with actual consequences instead of magic invisible repair elves, <b>BUT</b> right now I can't juggle plant crews, outside contractors, or 911 agencies with fatigue rules and false-alarm penalties, <b>THEREFORE</b> build a data-driven modular dispatch system spanning plant techs, contractors, 12 local Police/Fire/EMS/SAR units, and remote mutual aid with Schedule/Normal/Emergency tiers, fatigue lockouts, emergency preemption, and rolling 30-day municipal false-dispatch fines—so prank-calling the fire department hits me right in the wallet!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟣 MVP
- **Approximate Effort:** High
- **Details:** Delivered data-driven modular dispatch (`data/dispatch/dispatch-catalog.json`) across Plant Workforce, External Contractors, 12 local Police/Fire/EMS/SAR station units, and infinite scaling Remote Emergency Services; Schedule/Normal/Emergency tiers; crew fatigue lockouts & emergency preemption; Crew Resource Status Report; and rolling 30-day municipal false-dispatch fines with blocking `AuthorityFineDialog`.
- **Technical Notes:** Implemented in `DispatchContracts.cs`, `DispatchCatalog.cs`, `WorkFleetEmergencyEngine.cs`, `DispatchOrderWindow.xaml`, `CrewResourceStatusWindow.xaml`, and `AuthorityFineDialog.xaml` (`ModularDispatchSystemTests`).

### ✅ `[BL-001]` Versioned Save/Load & Automatic Autosave System

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />You have <i>got</i> to be kidding me if you think I'm rebuilding a 40-day wind empire from scratch every time I close the app, <b>BUT</b> right now there's no durable save/load pipeline to preserve all five simulation engines, my Watchlist, my <code>USR-*</code> alarms, and hidden Chaos state across sessions, <b>THEREFORE</b> engineer versioned save slots (<code>slot-1</code> through <code>slot-5</code>) with atomic temp-file writes, forward schema migrations, full 5-engine and session-buffer persistence, 6-hour automatic autosaves, and clean-exit flushes—so my brilliant management record stays locked in forever!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟣 MVP
- **Approximate Effort:** High
- **Details:** Implemented versioned local save slots (`slot-1`..`slot-5`) under `%LOCALAPPDATA%\WindPark\saves\` using atomic temp-file writes, forward schema migration (`0.1.0` → `0.2.0`), full 5-engine world persistence (including firewalled `ChaosInternalState` & `HiddenProperties`), bounded session buffers (historian, active/acknowledged alarms, operational log, custom `USR-*` rules, Watchlist, 64-point sensor histories, per-sensor alert counts), automatic periodic autosave (every 6 simulated hours), and automatic exit flush on clean shutdown.
- **Technical Notes:** Updated `schemas/runtime/save-game.schema.json` & `.agents/skills/schema-tick-save/SKILL.md`; implemented `src/persistence/` (`SaveGameModels.cs`, `SaveGameMigrator.cs`, `SaveGameSerializer.cs`, `SaveSlotRepository.cs`) and wired into `SimulationSessionHost.cs` (`AutonomousRoadmapTests`).

### ✅ `[BL-002]` Main Game Menu & 5-Slot Save Manager

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Having save files on disk is totally useless if I have to mess around with folders just to switch careers, <b>BUT</b> right now the app drops me straight into one session with no launcher screen, slot browser, or quick save button, <b>THEREFORE</b> build the 5-slot <b>Main Game Menu</b> (<code>MENU</code> plus instant <code>SAVE</code> in the top bar) displaying each slot's scenario, Day/Time, cash, fleet availability, and timestamp with mid-session hot-switching and confirmed deletion—so I can juggle five separate energy empires like a total boss!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟣 MVP
- **Approximate Effort:** Medium
- **Details:** Built the dedicated 5-slot **Main Game Menu** (`GameMenuWindow`) shown at application launch and accessible anytime via the top-bar `MENU` button (plus instant `SAVE` button). Displays scenario title, Day/Time, cash balance, fleet availability, and last-saved timestamp for all 5 slots, supports resuming existing slots, starting new careers in blank slots, hot-switching slots mid-session, and confirmed deletion via `ConfirmActionDialog`.
- **Technical Notes:** Implemented `GameMenuWindow.xaml`, `GameMenuWindow.xaml.cs`, `GameMenuViewModel.cs` (with `DialogSizeMemory` and `[WP-MENU-...]` debug tags), and wired startup/slot-switching lifecycle into `src/app/App.xaml.cs` and `MainWindow.xaml`.

### ✅ `[BL-023]` Expanded Scenario Library, Reorganized `data/scenarios/` Folder & Living Chaos Integration

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />One starter plains map gets old <i>real</i> fast when I'm ready to prove my brilliance across every biome on Earth, <b>BUT</b> right now the scenario and Chaos catalogs are flat and lack structured climate, offshore, and pacing profiles, <b>THEREFORE</b> organize scenarios and Chaos presets into clean recursive categories with <code>CURATED</code>, <code>ENDLESS_RANDOM</code>, and <code>CHAOS_GUIDED</code> modes, <code>ONSHORE</code>/<code>OFFSHORE</code> access, and full biome <code>environmentProfile</code> metadata covering marine salt, wildfire fuel, and seasonal temperature swings—so every site tries to break my plant in its own special way!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟣 MVP
- **Approximate Effort:** High
- **Details:** Reorganized `data/scenarios/` (`starter/`, `regional/`, `challenges/`, `events/`) and `data/chaos-catalog/` (`electrical/`, `mechanical/`, `environmental/`, `security/`) with recursive discovery preserving backward compatibility for `plains-baseline-starter`; added `scenarioMode` (`CURATED | ENDLESS_RANDOM | CHAOS_GUIDED`), `siteAccessMode` (`ONSHORE | OFFSHORE`), and full site biome `environmentProfile` (`climateZone`, `latitudeDeg`, `vegetationFuelDensity`, `marineSaltExposure`, `coastalTsunamiRisk`, `seasonalTempAmplitudeC`, `baselineAmbientTempC`); added `INTERNAL_ONLY` `publicSentimentScore` and `ScenarioRuntimeTracker` cooldowns (including multi-trigger `sector-north-wildfire-front` with 730-day vegetation regrowth lockout) and organic fleet-scaled Chaos tempo (6→48 turbines).
- **Technical Notes:** Updated `schemas/presets/scenario.schema.json`, `schemas/presets/chaos-rule.schema.json`, `schemas/domains/chaos-engine.schema.json`, paired skills, and `tools/schema-validator/validate.py` (`15` presets validated + extended Chaos Firewall tokens); implemented recursive `ScenarioPresetLoader.DiscoverAllScenarios`, upgraded `ChaosEngine.cs`, and verified via `Wave1LivingChaosTests` (`f023e61`).

### ✅ `[BL-019]` Prop Feathering Algorithms, Custom Fleet Profiles & Unified Wake Geometry

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Why am I cranking my front row to max power if I don't have real aerodynamic control over how hard they batter the turbines behind them, <b>BUT</b> right now blade pitch lacks selectable strategies, saveable fleet presets, wake-cone geometry scaling, and risky high-wind E-Stop stakes, <b>THEREFORE</b> add six per-turbine feathering algorithms with dynamic wake cones (including 2-turbine depth on Aggressive Over-Boost), custom fleet profiles, cleaner operational states (<code>POWER_MAX</code>, <code>HIGH_WIND_WARN</code>), and Emergency Stops carrying a <code>5%</code> high-wind nacelle fire risk—because pushing for extra megawatts should actually make me sweat!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Medium
- **Details:** Added six per-turbine blade pitch/feathering algorithms with live wake-cone depth/width scaling (including 2-turbine depth for Aggressive Over-Boost), saveable custom fleet profiles (`GlobalFeatheringWindow`), renamed states (`NOMINAL`, `POWER_MAX`, `STANDBY`, `HIGH_WIND_WARN`), and Unit/Plant Emergency Stops with 5% high-wind nacelle fire risk and dual inspection+repair lockout.
- **Technical Notes:** Implemented in `WakeConeGeometry.cs`, `PitchAlgorithmCatalog`, `FeatheringProfileStore.cs`, `TurbineSubsystemsEngine.cs`, and `GlobalFeatheringWindow.xaml` (`PropFeatheringAndEmergencyLockoutTests`, `WakeGeometryAndTurbineStatesTests`).

### ✅ `[BL-020]` Progressive Turbine Wear, Gearbox Oil Neglect & 30-Day Routine Compliance

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Okay, running a wind plant isn't supposed to be a set-it-and-forget-it screensaver where gearboxes stay mint forever, <b>BUT</b> right now turbines don't accumulate wake-driven wear, burn through gearbox oil into fires, or punish me for blowing off 30-day inspections, <b>THEREFORE</b> model leading-edge versus trailing-wake wear, multi-week oil depletion escalating from Low to Catastrophic Fire, component service controls in Turbine Details, and 30-day clear-weather routine compliance inspections with <code>+20%</code> early-order, <code>+50%</code> emergency, and overdue fine rules—so neglecting basic maintenance actually blows up in my face!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Medium
- **Details:** Added leading-edge vs. trailing-wake wear rates, multi-week gearbox/bearing oil depletion escalating to Low/Critical/Catastrophic/Fire, Turbine Details window with component service buttons, and 30-day clear-weather routine compliance inspections with early-order (+20%), emergency-safety (+50%), and overdue fine mechanics.
- **Technical Notes:** Implemented in `TurbineSubsystemsEngine.cs`, `WorkFleetEmergencyEngine.cs`, and `TurbineDetailWindow.xaml` (`TurbineWearAndGearboxOilTests`, `RoutineMaintenanceComplianceTests`).

### ✅ `[BL-021]` Work Order Management, 3–10d Sliding Discounts, Persistent Sensor Health/History & Universal 4-Grid Double-Click

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Do you have any idea how annoying it is to schedule maintenance and chase flaky sensors when the control room fights me at every click, <b>BUT</b> right now I can't edit or cancel work orders, score advance-booking discounts, inspect persistent sensor glitches with real trend history, or even double-click table rows to open details, <b>THEREFORE</b> ship <code>WorkOrderDetailWindow</code> with <code>3–10</code> day sliding discounts (up to <code>-10%</code>) and free 911 stand-downs, engine-owned persistent sensor lifespans with 64-point <code>SensorHistoryStore</code> trends in <code>SensorDetailWindow</code>, dialog size memory, and universal double-click across all four grids—finally giving me a console worthy of my click speed!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** High
- **Details:** Added 3–10 day sliding scheduled discounts (up to -10% extra at 7+ days), session dialog size memory, full `[WP-...]` debug tag audit, `WorkOrderDetailWindow` (details, priority changes, free/10%-fee cancellation & free 911 stand-down), engine-owned persistent SCADA sensor health/lifespans/glitches/reboots/replacements, compact 64-point `SensorHistoryStore`, `SensorDetailWindow`, and mandatory double-click across all four DataGrids.
- **Technical Notes:** Implemented in `SensorHealthContracts.cs`, `SensorHistoryStore.cs`, `DialogSizeMemory.cs`, `WorkOrderDetailWindow.xaml`, `SensorDetailWindow.xaml`, and all 4 engines (`WorkOrderManagementAndSensorHealthTests`, 66/66 tests passing).

### ✅ `[BL-004]` Workforce Expansion, Crew Hiring & Shift Scaling

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />One measly field crew cannot possibly LOTO three turbines, change gearbox oil, and stay awake across a growing wind plant, <b>BUT</b> right now my headcount is frozen with no way to hire extra techs or trim payroll when things calm down, <b>THEREFORE</b> let me recruit up to six on-site crews (Alpha through Foxtrot) in <code>CrewResourceStatusWindow</code> for <code>$35,000</code> onboarding plus <code>+$145/hr</code> payroll to run parallel jobs and rotate fatigue, and dismiss idle extra crews down to my starter team whenever OpEx gets too spicy—because <i>I</i> decide who's on my payroll!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Medium
- **Details:** Operators can now hire additional on-site plant field crews (Alpha through Foxtrot up to `MaxHireablePlantCrews = 6`) from `CrewResourceStatusWindow` (`\$35,000` onboarding + `+\$145/hr` recurring shift payroll) to run concurrent maintenance/LOTO jobs and rotate fatigue, as well as dismiss idle extra crews to trim OpEx (preserving at least 1 starter crew).
- **Technical Notes:** Added `HIRE_PLANT_CREW` & `DISMISS_PLANT_CREW` to `command-envelope.schema.json`, `.agents/skills/schema-common/SKILL.md`, `UnitsAndIds.cs`, `WorkFleetEmergencyEngine.cs`, payroll settlement in `PlantBessGridEngine.cs`, and confirmed hire/dismiss controls in `CrewResourceStatusWindow.xaml` (`AutonomousRoadmapTests`).

### ✅ `[BL-007]` Financial Ledger, P&L Statements & Lost-MWh Attribution Report

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />My cash balance keeps bouncing up and down and nobody around here can tell me where my money is actually going, <b>BUT</b> right now the top bar only flashes a single naked number with zero P&amp;L breakdown or lost-generation accounting, <b>THEREFORE</b> turn the live Cash Balance KPI into a clickable <b>Financial Ledger &amp; P&amp;L Report</b> tracking 60 days of revenue, OpEx, fines, net P&amp;L, and visual Lost-MWh attribution bars across Curtailment, Fault/Derate, and Maintenance/LOTO—so I know <i>exactly</i> what to yell about at the next board meeting!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Medium
- **Details:** Clicking the live Cash Balance KPI in the SCADA top bar opens the **Financial Ledger & P&L Report** (`FinancialReportWindow`) showing 60-day cumulative revenue, OpEx & maintenance spend, penalties & fines, net P&L, visual Lost-MWh attribution bars (Curtailment, Fault/Derate, Maintenance/LOTO) with opportunity-cost estimate, and a 60-day daily ledger grid persisted cleanly across save/load.
- **Technical Notes:** Added `DailyFinancialSummary` in `DomainStates.cs`, bounded `FinancialLedgerStore.cs` wired into `SimulationSessionHost` & `SaveSessionBuffers`, and `FinancialReportWindow.xaml` + `FinancialReportViewModel.cs` with `DialogSizeMemory` and `[WP-FIN-...]` debug tags (`AutonomousRoadmapTests`).

### ✅ `[BL-039]` Expanded Debug Controls & Simulation Diagnostics Toolbox (`-debug-ui` Only)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />When I'm stress-testing a 7-day storm or hunting down a weird Chaos edge case, I am <i>not</i> sitting here waiting in real time like a chump, <b>BUT</b> right now <code>-debug-ui</code> barely gives me enough levers to jump time, inject sensor faults, trigger 138 kV blackouts, or peek at hidden engine state, <b>THEREFORE</b> upgrade <code>DebugControlsWindow</code> into a 5-tab diagnostics toolbox with deterministic <code>+1h/+1d/+7d</code> Time Jumps, per-sensor fault injection, instant work-order and crew resets, grid/cash overrides, a read-only Hidden Chaos Inspector, and one-click JSON diagnostic dumps—strictly locked behind <code>-debug-ui</code> so regular players stay honest!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** Medium
- **Details:** Upgraded `DebugControlsWindow` (strictly gated behind `-debug-ui`) into a 5-tab diagnostics & playtest toolbox (`Weather & Time`, `Turbines & Sensors`, `Workforce & Dispatch`, `Grid, BESS & Economy`, `Hidden Chaos Inspector`) featuring deterministic Time Jump (`+1h / +1d / +7d`), per-sensor glitch/degrade/fail/heal injection, instant work-order completion & crew fatigue/injury resets, cash/BESS/138kV blackout overrides, read-only hidden Chaos/property/sensor/tracker inspection, and one-click `Export Diagnostic Dump (.json)` to `%LOCALAPPDATA%\WindPark\diagnostics\`.
- **Technical Notes:** Added `CommandIssuer.DEBUG_TOOLS` and `DEBUG_SET_SENSOR_STATE` / `DEBUG_WORKFORCE_OVERRIDE` / `DEBUG_GRID_ECONOMY_OVERRIDE` to `schemas/common/command-envelope.schema.json` + `schema-common`; implemented `-debug-ui`-gated host diagnostics in `DebugDiagnosticsModels.cs` / `SimulationSessionHost.cs`, `DebugControlsViewModel.cs`, and `DebugControlsWindow.xaml` while keeping `ScadaSnapshot` 100% Chaos-firewalled (`Wave1DiagnosticsAndSensorsTests`, `c0f08f5`).

### ✅ `[BL-046]` Map / Event / Wrench Taxonomy, Markdown Spec Catalog (7 Maps · 38 Events · 34 Wrenches) & Clean-Break Refactor

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Nobody can keep track of scenarios, challenges, and random chaos failures when everything is dumped under five overlapping names, <b>BUT</b> right now world presets, major disruptions, and ambient gremlins are tangled together in hand-edited JSON blobs, <b>THEREFORE</b> unify the entire content architecture into three crystal-clear pillars—<b>Map</b>, <b>Event</b>, and <b>Wrench</b>—authored in a human-readable Markdown catalog (7 Maps, 38 Events, 34 Wrenches) with a deterministic JSON generator, 5 new OEM turbine models, and a clean <code>0.4.0</code> schema refactor—so this project finally has some actual order around here!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** High
- **Details:** Unified WindPark's world, challenge, and Chaos disruption architecture under three unambiguous pillars—**Map**, **Event**, and **Wrench**—with a complete human-editable Markdown specification catalog under `docs/catalog/` (YAML frontmatter + standardized sections), deterministic JSON generator (`tools/catalog-generator/generate_presets.py`), 5 new OEM turbine models (`data/turbines/`), and a clean-break refactor of `schemas/`, `.agents/skills/`, `data/`, `src/`, `tests/`, and save format `0.4.0`:
  - **7 US-State Maps (`data/maps/`):** Nebraska (Great Plains, Rectangular Grid, 6 Starter → 48 Pads), Nevada (Mojave Desert, Rectangular Grid, **0-Unit From Scratch** → 42 Pads), Colorado (Front Range Mountain, Tiered Switchback Ridge, 4 Starter → 30 Pads), Utah (Redrock Canyon, Trapezoidal/Triangular Funnel, 4 Starter → 24 Pads), Michigan (Upper Peninsula, Lakeshore Peninsula, 6 Starter → 36 Pads), California (Coastal Basin, **18-Unit Aged Legacy Farm** → 24 Max), and Virginia (Atlantic Offshore, Marine Lease Block, 4 Offshore Starter → 32 Pads).
  - **38 Events (`data/events/**`) & 34 Wrenches (`data/wrenches/**`):** Spanning Weather & Climate, Electrical & Grid, Mechanical & Structural, Environmental Hazards, Security & Community (including NE/UT/CA urban explorer trespass, CO lost mountain hiker, MI hunter mistaken-identity scare, VA wayward sailboat exclusion breach, and universal low-sentiment community protest escalation), Operations & Logistics, Offshore Marine, Sensors & Telemetry, Tier-3 OT Controllers, Mechanical/Electrical Glitches, Weather Pulses, Security/Access Nuisances, and Crew/Ops Friction.
- **Technical Notes:** Replaced `scenario.schema.json` & `chaos-rule.schema.json` with `map.schema.json`, `event.schema.json`, and `wrench.schema.json`; updated `chaos-engine.schema.json` (`eventTrackers`, `wrenchHistory`), `save-game.schema.json` (`0.4.0` `mapId`/`mapTitle`), paired skills, and `validate.py` (enforcing 1:1 `docs/catalog/` ↔ `data/` parity & Chaos Visibility Firewall); refactored C# contracts, `MapPresetLoader`, `ChaosEngine`, `Persistence`, `SessionHost`, `Headless`, `App`, and `UI`. Verified with `16 schemas, 7 skills, 87 presets` + `119/119` xUnit tests green (`WindPark.Tests` 104/104 + `WindPark.UI.Tests` 15/15).

### ✅ `[BL-024]` Industrial Security Sensor Class (PIDS, PACS, Radar, Buried Seismic, Thermal Cameras, Biometric/Glass Break, Lateral OT-IDS & Field Security Reports)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Just because my wind plant sits out in the middle of nowhere doesn't mean trespassers, copper thieves, or cyber snoopers get a free pass onto <i>my</i> turf, <b>BUT</b> right now SCADA only watches turbines and weather while the perimeter fence, gates, and OT network are wide open, <b>THEREFORE</b> deploy a full <code>Security</code> sensor class wired to tracked OT controllers—spanning fence fibre PIDS, perimeter radar, buried seismic arrays, gate PACS, biometric/glass-break alarms, and lateral OT-IDS scaling up to 64 points at 48-unit size—so nobody even sneezes near my substation without tripping an alarm!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Delivered the full `"Security"` sensor class strictly obeying `.agents/rules/ot-scada-hierarchy.md` (Facility → Asset/Location → Tracked OT Controller → Sensor) with 22 physical security/OT-IDS sensors on the 6-turbine starter park (64 at 48-unit scale): terrain-obscured West/East fence fibre **PIDS + Perimeter Surveillance Radar + Buried Seismic Tunneling Arrays** (`pids-panel-west`, `pids-panel-east`), high foot-traffic South/North Entry Gate PACS (`pacs-panel-gates`), Admin HQ Door/Motion PACS + **Biometric Access Reader** (~95% unauthorized entry block while online) + **Acoustic Glass-Break Array** (`pacs-panel-om`), dual-purpose **HV Switchyard & BESS Motion + Radiometric Thermal Cameras** (`sub-thermal-cam` / `bess-thermal-cam`, firing both `SEC-211/411`/`SEC-212/412` and independent backup `THRM-201/401`/`THRM-202/402`), **Lateral OT-IDS Cybersecurity Probes** (`ot-ids-admin-core` on `ot-sec-gateway`; `ot-ids-substation-bus` & `ot-ids-bess-bus` on `sub-ot-ids`), and 1 combined 4-input turbine PACS (`{uid}-door-pacs` on `{uid}-io-nacelle-env`). Implemented benign wind/wildlife `WARNING` nuisances (1X slowdown, per-sensor silence, Police false-dispatch stakes), the 9-outcome weighted intrusion spectrum (*Simple Trespass, Public Sentiment Leak, Defacement/Graffiti, Theft, Vandalism, Sabotage/Subterfuge, Intruder Injury [EMS+Police], Arson [Fire+Police], Armed Assault [Shelter-In-Place+Police]*), distinct `POLICE_SQUAD`/`POLICE_K9`/`POLICE_INVESTIGATIVE` (~50% forensic recovery + `POL-201`) roles, authorized crew `SEC-101/102`, fatigued `DOOR_HELD_OPEN`, non-sensor `SEC-210` Field Personnel Security Observations, `OFFSHORE` mode gating, and `-debug-ui` Security Injection controls.
- **Technical Notes:** Updated `weather-site.schema.json`, `turbine.schema.json`, `plant-bess-grid.schema.json`, `command-envelope.schema.json`, `dispatch-catalog.schema.json` + paired skills, `dispatch-catalog.json` (adding `workOrderGroup` + Plant Workforce `pw-security-patrol`, non-recallable 3-hour `pw-security-sentry`, and `pw-security-test-inspection`), `SensorHealthContracts.cs`, `ScadaSensorStatusBuilder.cs` (with Tier-3 controller-down `COMMS_LOSS` cascading), `SensorAlertHistoryStore.cs`, `SiteSecurityCoordinator.cs`, all 5 engines (zero cross-engine imports), `TurbineDetailViewModel.cs`, `DispatchOrderWindow.xaml` / `DispatchOrderViewModel.cs` (`Work Order Type` grouping in `WP-DISP-ORDER-CARD`), `WorkOrderDetailViewModel.cs`, and `DebugControlsWindow.xaml` / `DebugControlsViewModel.cs`. Verified by `SecuritySensorsAndPoliceDispatchTests` and `Wave1DiagnosticsAndSensorsTests` (93/93 xUnit tests green).

### ✅ `[BL-041]` Expandable Wind Farm Build-Out (0/6 Starter → Up to 48 Pre-Engineered Pads & Phased Construction)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Six starter turbines is cute and all, but I didn't take this job to stay small-time—I want to build out a 48-unit megafarm from scratch, <b>BUT</b> right now my fleet count is stuck at whatever the map starts with and construction doesn't exist, <b>THEREFORE</b> unlock <code>ORDER_NEW_TURBINE</code> across every map's pre-engineered <code>expansionPads[]</code> (even Nevada's 0-unit desert lot) with realistic 4-stage phased construction—<code>FOUNDATION_STAGING</code> LOTO, <code>CRANE_TRANSIT</code> haul shutdowns, wind-gated <code>TOWER_ERECTION</code> lifts, and full-plant <code>ELECTRICAL_TIE_IN</code> outages—so expanding my empire actually feels earned!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** High
- **Details:** Delivered full multi-year wind farm expansion consuming every US-state Map's pre-engineered `expansionPads[]` (including **Nevada 0-Unit From Scratch** commissioning Turbine #1 cleanly): single-unit OEM model ordering with Map-adjusted CapEx (`ORDER_NEW_TURBINE`), 4-stage Phased Construction (`FOUNDATION_STAGING` adjacent LOTO gate → `CRANE_TRANSIT` haul-corridor shutdown gate → `TOWER_ERECTION` shared `BL-011` Heavy Crane / Offshore Jack-Up wind-gated lift → `ELECTRICAL_TIE_IN` full-farm electrical outage gate → `TURBINE_COMMISSIONED` dynamic turbine + full `SensorCatalog` registration + automatic dynamic `FDR-003..FDR-008` provisioning), **Substation Tier Upgrades** (`ORDER_SUBSTATION_UPGRADE` Tier 1→2→3 scaling `MaxHireablePlantCrews` **6 → 10 → 16** with Alpha–Papa crew designations), resizable `FarmExpansionWindow` (`"Farm Expansion..."` in Global Commands), scalable 2D `WP-MAP-CANVAS` navigation (auto-fit on new units, mouse-wheel zoom `50%–400%`, drag-to-pan, `Reset View`, and **Wake Cones toggle `All / Selected / Off`**), and dynamic multi-feeder / multi-column `PlantGridDiagramRenderer`.
- **Technical Notes:** Extended `command-envelope.schema.json` (`ORDER_NEW_TURBINE`, `ORDER_SUBSTATION_UPGRADE`), `work-emergency.schema.json` (`activeConstructionProject`, `activeSubstationUpgrade`), paired skills (`schema-common` `0.18.0`, `schema-work-emergency` `0.12.0`), `ExpansionPricingPolicy`, `WorkFleetEmergencyEngine.cs`, `TurbineSubsystemsEngine.cs`, `PlantBessGridEngine.cs`, `App.xaml.cs`, `FarmExpansionWindow.xaml(.cs)`, `FarmExpansionViewModel.cs`, `MainWindow.xaml(.cs)`, and `PlantGridDiagramRenderer.cs`. Verified via `Wave2FarmExpansionTests` & `FarmExpansionViewModelTests` (133/133 xUnit tests green, `WindPark.App` Release 0 warnings/0 errors).

### ✅ `[BL-005]` Hands-On BESS Energy Arbitrage, Thermal/SoH Safety, Black-Start Recovery & Dynamic Feeder Switchyard

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />A giant grid-scale lithium battery is supposed to be a profit machine <i>and</i> a ticking thermal liability, not a decorative grey box, <b>BUT</b> right now I can't run real arbitrage thresholds, manage HVAC thermal runaway, or execute black-start Aux Bus recovery when the 138 kV line drops dead, <b>THEREFORE</b> ship <code>BessGridControlWindow</code> with <code>89%</code> round-trip efficiency, configurable EMS auto-arbitrage rules, C-rate SoH aging and <code>BESS-301</code> → <code>BESS-401</code> → <code>FIRE-402</code> thermal escalation, dynamic feeder switching, and <code>UPS_BATTERY</code>/diesel black-start recovery—giving me full hands-on mastery over the switchyard!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🟠 High
- **Approximate Effort:** High
- **Details:** Delivered the full utility BESS & Switchyard operational console (`BessGridControlWindow`, launched via `"BESS & Switchyard..."` in `WP_SYS_GRID_BESS_CARD`): Map-sized BESS capacity & 89% round-trip PCS efficiency, configurable EMS Auto-Arbitrage (`chargeBelowUsdPerMwh`, `dischargeAboveUsdPerMwh`, `reserveSocFloorPct`), rack thermal / C-rate SoH aging & HVAC-fault escalation (`BESS-301` thermal lockout → `BESS-401` off-gas → `FIRE-402` fire), 138 kV utility blackout Aux Bus switching (`UPS_BATTERY` with ATS auto-diesel start, `BACKUP_DIESEL_GENERATOR` fuel burn, `BESS_ISLANDED_PCS` black-start), 10-tick Sequential Ramp-In (`START_SEQUENTIAL_RAMP_IN`), dynamic multi-feeder (`FDR-001..FDR-008`) breaker/LOTO management, and full 4-tier OT/SCADA `COMPONENTS DETAIL, PLCs, RTUs` rows with filtered `Sensors` navigation.
- **Technical Notes:** Extended `schemas/domains/plant-bess-grid.schema.json`, `schemas/common/command-envelope.schema.json` (`SET_BESS_EMS_RULES`), paired skills (`schema-plant-bess-grid` `0.10.0`, `schema-common` `0.17.0`), `PlantBessGridState` / `BessEmsRules`, `MapPresetLoader.cs`, `PlantBessGridEngine.cs`, `BessGridControlWindow.xaml(.cs)`, and `BessGridControlViewModel.cs` (with `DialogSizeMemory`, `[WP-BESS-...]` debug tags, and immediate UI pending feedback). Verified via `Wave2BessBlackStartTests` & `BessGridControlViewModelTests` (127/127 xUnit tests green, `WindPark.App` Release 0 warnings/0 errors).

### ✅ `[BL-011]` Major-Component Supply-Chain Lead Times & Heavy Crane / Offshore Jack-Up Vessel Logistics

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Oh sure, because every local hardware store just keeps a spare 40-ton <code>Main Gearbox</code> and a <code>600-Ton Heavy Crawler Crane</code> sitting in aisle four, <b>BUT</b> right now major capital swaps finish instantaneously with zero supply-chain lead time or wind-gated crane logistics, <b>THEREFORE</b> put major component swaps into <code>WAITING_PARTS_OR_CRANE</code> while tracking freight delivery and shared onshore crawler crane or offshore <code>WTIV Jack-Up Vessel</code> mobilization in safe wind windows, plus an <code>EXPEDITE_WORK_ORDER</code> button to slash ETA by <code>50%</code>—when I'm willing to throw cash at the problem!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Delivered on-demand supply-chain tracking for major capital components (`Main Gearbox`, `Composite Blade`, `Generator Stator`, `138kV Transformer Bushing`, `BESS PCS Power Module`) and shared heavy-lift mobilization (`600-Ton Heavy Crawler Crane` onshore / `Offshore WTIV Jack-Up Vessel` offshore): major swaps automatically enter `WAITING_PARTS_OR_CRANE` until parts arrive and the crane is mobilized in a safe wind window, support upfront or in-transit **Expedited Freight** (`EXPEDITE_WORK_ORDER`, cutting ETA 50% and settling expedite fees via `PlantBessGridEngine` & `FinancialLedgerStore`), and accrue daily **weather-standby fees** (`$9,500/day` onshore, `$38,000/day` offshore) with `LOG-101/102/103/104/201` advisories whenever high winds pause lifting. Built resizable `LogisticsStatusWindow` (`"Logistics & Cranes..."` button in `MainWindow.xaml`) plus inline ETA & Expedite controls in `DispatchOrderWindow` and `WorkOrderDetailWindow`.
- **Technical Notes:** Extended `schemas/domains/work-emergency.schema.json` + `.agents/skills/schema-work-emergency/SKILL.md` (`0.11.0`), added `PartsShipmentRecord` / `CraneBookingRecord` / `MajorComponentLogisticsCatalog`, wired `WorkFleetEmergencyEngine.cs`, `PlantBessGridEngine.cs`, `FinancialLedgerStore.cs`, `LogisticsStatusWindow.xaml(.cs)`, `LogisticsStatusViewModel.cs`, `DispatchOrderViewModel.cs`, and `WorkOrderDetailViewModel.cs`. Verified via `Wave2LogisticsAndCraneTests` & `LogisticsStatusViewModelTests` (130/130 xUnit tests green, `WindPark.App` Release 0 warnings/0 errors).

### ✅ `[BL-008]` 7 US-State Map Selector Menu, `ONSHORE`/`OFFSHORE` Site Modes, Map Economy & 0-Unit / Aged Farm UX

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />I want to pick my own battleground—building a Nevada desert plant from zero, babysitting 18 creaky California turbines, or conquering the Atlantic offshore, <b>BUT</b> right now starting a new career doesn't give me a proper map selector or swap onshore fire trucks for real marine agencies offshore, <b>THEREFORE</b> wire <code>MapSelectorDialog</code> into blank save slots across all 7 US-state maps with fresh world seeds and full <code>ONSHORE</code>/<code>OFFSHORE</code> agency substitution (US Coast Guard, Marine Fireboat, Metocean Buoy, and Offshore Jack-Up Vessel)—because calling a local squad car to the middle of the ocean is just embarrassing!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Built the resizable `MapSelectorDialog` (`DialogSizeMemory`, `[WP-MAPSEL-...]` debug tags) wired into `GameMenuWindow` blank-slot career creation, discovering all 7 US-state Maps via `MapCatalogAdapter` (Starter Careers, 0-Unit Nevada From Scratch, 18-Unit California Aged Legacy Farm, and Virginia Atlantic Offshore) with fresh random world seeds; added `ONSHORE`/`OFFSHORE` dispatch location & agency substitution (Offshore Substation Platform, Metocean Buoy, Onshore O&M Port, US Coast Guard, Marine Fireboat, Offshore Jack-Up Vessel), Map economy wholesale pricing patterns (`SOLAR_DUCK_CURVE`, `COASTAL_CONGESTION`, `WINTER_PEAK`, `OFFSHORE_CAPACITY`, `BALANCED_DIURNAL`) & `CrewPayrollMultiplier`, 0-turbine starter payroll waiver, and the clean `"No Turbines Commissioned Yet"` placeholder card in `WP_DETAIL_CARD`.
- **Technical Notes:** Implemented `MapCatalogAdapter.cs`, `DispatchCatalog` `SiteAccessMode` helpers, `PlantBessGridEngine.ComputeMapSpotPriceUsdPerMwh` + 0-unit payroll waiver, `MapSelectorDialog.xaml` + `MapSelectorViewModel.cs`, and `MainWindow.xaml` / `ScadaMainViewModel.cs` empty-fleet handling; verified via `Wave2MapSelectorAndModesTests` & `MapSelectorViewModelTests` (123/123 xUnit tests green).

### ✅ `[BL-037]` Dedicated Plant-Wide Sensors Tab, Hidden Sensor Health/Strain, Service Intervals & Per-Sensor Alert History

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Quit burying my plant-wide sensors inside another tab and stop spoiling hidden hardware health bars like this is an arcade shooter, <b>BUT</b> right now sensors lack a dedicated home, leak raw health and strain numbers to regular operators, and don't show per-sensor alert history, <b>THEREFORE</b> give them their own <code>Sensors</code> tab (<code>WP-TAB-SENSORS</code>) with <code>Watched</code> toggles, replace raw health/strain with realistic <code>Last Service Date</code> and <code>Recommended Next Service</code> intervals (keeping strain badges <code>-debug-ui</code> only), and add a scrollable per-sensor alerts history inside <code>SensorDetailWindow</code>—so diagnostics look like a real utility desk!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Low
- **Details:** Moved `WP-SCADA-SENSORS-GRID` into a dedicated `Sensors` tab (`WP-TAB-SENSORS`) in `WP-TABS-CARD` with `Category`, `Location`, `Sensor`, `Status`, and interactive `Watched` columns; confined polling latency strictly to `SensorDetailWindow`; hid raw sensor health % and mechanical strain (`WP-SENSOR-STRAIN-BADGE` visible only with `-debug-ui`) in favor of `Last Service Date` and `Recommended Next Service` intervals; and added a cumulative counter + scrollable per-sensor SCADA Alerts History panel inside `SensorDetailWindow`.
- **Technical Notes:** Updated domain schemas (`turbine.schema.json`, `plant-bess-grid.schema.json`, `weather-site.schema.json`) and paired skills; implemented `SensorAlertHistoryStore.cs` (Chaos-firewalled, bounded at 50 recent alerts + running total), `Watched` tracking on `SimulationSessionHost`, and updated `MainWindow.xaml`, `SensorDetailWindow.xaml`, and `SensorDetailViewModel.cs` (`WorkOrderManagementAndSensorHealthTests`).

### ✅ `[BL-025]` Per-Turbine Acoustic Noise Property (`acousticNoiseDba`)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Neighbors love complaining about wind turbine noise, and honestly I want real acoustic telemetry before someone calls the county on me, <b>BUT</b> right now my turbines spin in total silence regardless of RPM, blade erosion, drivetrain rattle, or how hard I'm over-boosting them, <b>THEREFORE</b> model live per-turbine <code>acousticNoiseDba</code> scaling deterministically with RPM, wind speed, erosion, vibration, direct-drive versus geared hardware, and active feathering mode—loudest on <i>Aggressive Over-Boost</i> and quietest on <i>Conservative Low-Demand</i>—and surface it live in <code>TurbineDetailWindow</code> so I know exactly which unit is roaring!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Low
- **Details:** Added live per-turbine A-weighted acoustic noise emission (dBA) scaling deterministically with rotor RPM, local wind speed, blade leading-edge erosion, drivetrain vibration, direct-drive vs. geared architecture, and active prop feathering algorithm (*Aggressive Over-Boost* loudest, *Conservative Low-Demand* & *High-Wind Load Shed* quietest, parked units dropping to ambient floor), surfaced live in `TurbineDetailWindow`.
- **Technical Notes:** Added `DecibelsA` (`_dba`) to `units-and-ids.schema.json`, `acousticNoiseDba` to `turbine.schema.json` + paired skills, `TurbineComponentTelemetry.AcousticNoiseDba`, `TurbineSubsystemsEngine.ComputeAcousticNoiseDba`, and `TurbineDetailViewModel` (`AutonomousRoadmapTests`).

### ✅ `[BL-022]` Hidden Equipment & Sensor Scenario Properties + Nacelle Structure Refactor

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Where's the suspense if SCADA magically tells me a rubber weather seal is rotting before a single tech has even climbed the tower, <b>BUT</b> right now there's no extensible hidden-property layer inside <code>ChaosInternalState</code> and the UI blabs about weather-seal integrity right on the main screen, <b>THEREFORE</b> build typed <code>INTERNAL_ONLY</code> hidden properties (<code>BOOL_FLAG</code>, <code>HEALTH_PCT</code>, <code>COUNTDOWN_TIMER</code>, <code>RATE_MODIFIER</code>) for every asset and sensor and rename the visible readout to <i>Nacelle Structure</i> until an actual crew inspection uncovers seal damage—keeping my SCADA firewall totally airtight!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** High
- **Details:** Implemented extensible typed `INTERNAL_ONLY` hidden scenario properties (`BOOL_FLAG`, `HEALTH_PCT`, `COUNTDOWN_TIMER`, `RATE_MODIFIER`) inside `ChaosInternalState` covering all plant assets and sensors, ticking countdowns deterministically and syncing hidden nacelle weather-seal integrity without ever exposing them in `ScadaSnapshot`. Refactored Turbine Details and Main SCADA telemetry from *"Nacelle Housing & Weather Seal"* to *"Nacelle Structure"*, hiding seal integrity until uncovered by crew inspection.
- **Technical Notes:** Updated `schemas/domains/chaos-engine.schema.json` and `.agents/skills/schema-chaos-engine/SKILL.md`; added `HiddenPropertyKind` & `HiddenPropertyRecord` in `DomainStates.cs`, advancement & helper APIs in `ChaosEngine.cs`, UI refactor in `TurbineDetailViewModel.cs` / `ScadaMainViewModel.cs` / `MainWindow.xaml`, and Chaos Firewall test in `AutonomousRoadmapTests`.

### ✅ `[BL-035]` User-Customized Per-Sensor SCADA Alarms (`USR-1`, `USR-2`, ...)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Factory OEM alarm setpoints are way too late when <i>I</i> already know a sketchy bearing is warming up, <b>BUT</b> right now I'm stuck waiting for stock faults instead of setting my own early-warning tripwires on specific sensors, <b>THEREFORE</b> let operators define custom <code>&gt;=</code> or <code>&lt;=</code> rules (<code>INFO</code>, <code>WARNING</code>, <code>CRITICAL</code>) inside <code>SensorDetailWindow</code> that fire sequentially as <code>USR-1</code>, <code>USR-2</code>, and beyond with hysteresis anti-spam latching and <code>1X</code> auto-slowdown on <code>WARNING+</code>—so I catch trouble on <i>my</i> terms!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Operators can create custom threshold alarms (`>=` / `<=`, `INFO` / `WARNING` / `CRITICAL`, optional label) directly inside `SensorDetailWindow` for any tracked SCADA sensor. Triggered rules fire sequentially as `USR-1`, `USR-2`, ... into the SCADA Alarms rail, Per-Sensor Alert History, and Operational Log, honor hysteresis latching to prevent spam, and trigger 1X auto-slowdown on `WARNING+`.
- **Technical Notes:** Added `SensorAlarmComparisonOp` & `UserSensorAlarmRule` in `SensorHealthContracts.cs`, `UserSensorAlarmStore.cs` evaluated inside `SimulationSessionHost.StepOnceAsync`, and `WP_SENSDET_USRALM_CARD` in `SensorDetailWindow.xaml` (`AutonomousRoadmapTests`).

### ✅ `[BL-036]` Central Alerts Management Screen (`AlertsManagementWindow`)

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Okay, setting twenty custom <code>USR-*</code> alarms across my plant was genius until I needed to tweak or mute half of them, <b>BUT</b> right now I'd have to hunt down every individual sensor window one by one just to edit my own rules, <b>THEREFORE</b> add the central <b>ALERTS MGT...</b> console (<code>AlertsManagementWindow</code>) right on the Alarms rail with inline threshold, severity, label, toggle, and delete controls plus double-click jumps straight to each sensor—because clicking through thirty dialogs is way beneath me!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Low
- **Details:** Added an **ALERTS MGT...** console accessible from the SCADA Alarms rail showing every user-defined `USR-*` alarm across the plant in a DataGrid, with inline threshold/severity/label editing, enable/disable toggling, deletion, `DialogSizeMemory`, and double-click navigation straight to the target sensor's diagnostics dialog.
- **Technical Notes:** Implemented `AlertsManagementWindow.xaml`, `AlertsManagementWindow.xaml.cs`, and `AlertsManagementViewModel.cs` with full `[WP-ALRMGMT-...]` debug tags.

### ✅ `[BL-038]` Operator Sensor & Component Watchlist Tab (`WP-TAB-WATCHLIST`) With Pinning From Sensor & Turbine Details

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />When Turbine 3's gearbox is acting shady and a BESS rack is running hot, I want both of them pinned right under my nose, <b>BUT</b> right now I have to bounce between the full Sensors list and individual Turbine Details windows just to keep tabs on my trouble spots, <b>THEREFORE</b> add the dedicated <b>Watchlist</b> tab (<code>WP-TAB-WATCHLIST</code>) synced with <code>☆</code>/<code>★</code> pin toggles across <code>WP-TAB-SENSORS</code>, <code>SensorDetailWindow</code>, and <code>TurbineDetailWindow</code> showing live values, status colors, alert counts, and double-click jump-to-detail—so my problem children never leave my sight!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Added the dedicated **Watchlist** tab (`WP-TAB-WATCHLIST`) inside `WP-TABS-CARD` displaying all operator-pinned sensors and turbine components with live readings, status colors, alert counts, inline removal, and double-click navigation to `SensorDetailWindow` or `TurbineDetailWindow`. Added `☆`/`★` pin toggles on every component row in `TurbineDetailWindow`, unified with `WP-TAB-SENSORS` and `SensorDetailWindow`.
- **Technical Notes:** Added `WatchlistEntryKind` & `WatchlistEntry` in `SensorHealthContracts.cs`, unified watchlist tracking in `SimulationSessionHost.cs`, `WP_WATCHLIST_GRID` in `MainWindow.xaml` / `ScadaMainViewModel.cs`, and `WP-TDET-COMP-WATCH-BTN` in `TurbineDetailWindow.xaml` (`AutonomousRoadmapTests`).

### ✅ `[BL-009]` In-Game Control-Room Quick Reference & Operator Handbook

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />I should <i>not</i> have to alt-tab out of my own control room just to double-check a hotkey, LOTO rule, or 911 false-dispatch fine, <b>BUT</b> right now there's zero in-game quick reference built into the console when I need an answer fast, <b>THEREFORE</b> add a clean <code>?</code> button bound to <code>F1</code> opening <code>ControlRoomHelpWindow</code> with crisp reference sections for shortcuts, LOTO procedures, wake feathering, sliding dispatch discounts, custom <code>USR-*</code> alerts, Watchlist, and municipal fines—so every operator rule is one keypress away!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Low
- **Details:** Added a subtle `?` button (`WP_TOP_HELP_BTN`, also bound to `F1`) in the top bar opening `ControlRoomHelpWindow`, a structured Control-Room Quick Reference summarizing keyboard shortcuts, LOTO safety procedures, wake cones & feathering tradeoffs, 3–10d sliding dispatch discounts & crew hiring, SCADA sensors / custom `USR-*` alerts / Watchlist, and 911 municipal fine rules.
- **Technical Notes:** Implemented `ControlRoomHelpWindow.xaml` & `ControlRoomHelpWindow.xaml.cs` with `DialogSizeMemory`, thin dark vertical scrollbar, and `[WP-HELP-...]` debug tags.

### ✅ `[BL-010]` Optional SCADA Audio Cues, Alarm Annunciator & Extensible Settings Console

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />A silent control room is spooky as heck—how am I supposed to know a transformer just caught fire while I'm looking at my P&amp;L chart, <b>BUT</b> right now SCADA has no audible alarm annunciator, no breaker feedback, and no way to silence a howling siren without muting Windows, <b>THEREFORE</b> build a 2-channel ISA-18.2 procedural <code>44.1 kHz</code> PCM annunciator with 11 distinct industrial tones (from the NFPA 72 Temporal-3 Fire Horn and EMS Rescue Yelp down to mechanical breaker clunks), a strict-priority non-overlapping siren channel, an <code>F9</code> <code>SILENCE</code> button, and an extensible Settings console—so my control room actually <i>sounds</i> like serious business!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** 🔵 Medium
- **Approximate Effort:** Medium
- **Details:** Shipped a 2-channel ISA-18.2 SCADA Alarm Annunciator (monophonic strict-priority Channel A preventing overlapping sirens + independent Channel B mechanical breaker/ACK cues) with **11 distinct procedural 44.1 kHz PCM tones** (Plant Lockdown Klaxon, NFPA 72 Temporal-3 Fire Horn, EMS/LOTO Rescue Yelp, HV Breaker Trip + Relay Buzz, Security/OT-IDS Electronic Growl, Severe Weather Dual-Tone Swell, Critical Equipment Hi/Lo, Warning Long Tone, Info Simple Electronic Bell, Breaker Switch Clunk, and ACK Click). Added Alarms-rail `SILENCE` (`F9`, silences current horns while re-ringing on new alarms) and `MUTE ALARMS` / `AUDIO: MUTED` (`Ctrl+M`, holds Channel A alarms during severe incidents while keeping tactile clicks and resuming active horns when re-established), save-load horn-silenced startup, and an extensible **`SettingsWindow`** launched from **`Settings...`** in `GameMenuWindow` with per-sound **Preview**, **Volume**, **Enable/Disable**, **`Upload WAV...` / `Revert`**, **`Export Built-In WAVs`**, and **`Open Custom Audio Folder`** backed by a distribution-safe 3-tier `.wav` layout (`%LOCALAPPDATA%\WindPark\audio\` → `data/audio/` + `README.txt` → synthesized cache).
- **Technical Notes:** Implemented strictly inside `src/ui/` (`src/ui/Audio/*`, `src/ui/Settings/AudioSettingsSection.xaml(.cs)`, `src/ui/SettingsWindow.xaml(.cs)`, `SettingsViewModel.cs`, `AudioSettingsViewModel.cs`, `GameMenuWindow`, `MainWindow`, `ScadaMainViewModel`, `ControlRoomHelpWindow`) and `src/app/App.xaml.cs` with zero engine/core audio coupling; persisted in multi-section `%LOCALAPPDATA%\WindPark\user-settings.json` ready for `BL-043`. Verified by 6 new unit tests in `tests/WindPark.UI.Tests/ScadaAudioTests.cs` + 99/99 `WindPark.Tests` (105/105 total green, 0 warnings/0 errors).

### ✅ `[BL-012]` Keyboard Shortcuts, Grid Search & Alarm/Log Filtering

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Clicking tiny buttons to pause, change sim speed, or scroll through 200 log rows is slowing down my legendary response times, <b>BUT</b> right now the console lacks power-user hotkeys and live search boxes across its main operational tables, <b>THEREFORE</b> wire safe keyboard shortcuts (<code>Space</code>, <code>1</code>–<code>4</code> speed keys, <code>Ctrl+D</code>, <code>Ctrl+S</code>, <code>F1</code>, safely ignored inside text boxes) plus live <code>ICollectionView</code> filter bars across Sensors, Operational Log, Work Orders, and Alarms History—so I can command the entire wind plant without my hands ever leaving the keyboard!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** ⚪ Low
- **Approximate Effort:** Low
- **Details:** Added safe power-user shortcuts (`Space` pause/resume, `1`–`4` for `1X`/`10X`/`50X`/`100X`, `Ctrl+D` Dispatch Console, `Ctrl+S` Save Now, `F1` Handbook — safely ignored while typing in text inputs) plus live `ICollectionView` search/filter bars across the Sensors, Operational Log, Work Orders, and Alarms History tabs.
- **Technical Notes:** Implemented `MainWindow_PreviewKeyDown` in `MainWindow.xaml.cs` and `ICollectionView` filters (`ScadaSensorsView`, `OperationalLogView`, `WorkOrdersView`, `AcknowledgedAlarmsView`) in `ScadaMainViewModel.cs` with `[WP-...-FILTER-BOX]` debug tags.

### ✅ `[BL-034]` Polish `README.md` Feature Highlights With Action-Oriented Player Tone

<blockquote>
<table width="100%">
<tr>
<td width="88" align="center" valign="middle"><img src="images/cartman-turbine-icon.png" alt="Cartman Turbine" width="76" /></td>
<td valign="middle"><picture><source media="(prefers-color-scheme: dark)" srcset="images/cartman-says-badge-dark.svg" /><img src="images/cartman-says-badge-light.svg" alt="CARTMAN SAYS..." height="28" /></picture><br />Listen up—if someone lands on our GitHub page, they should immediately realize how ridiculously cool running a utility wind plant is, <b>BUT</b> right now <code>README.md</code> reads like a dry feature checklist instead of putting players right in the operator chair, <b>THEREFORE</b> rewrite the feature highlights into punchy <i>What You Do in WindPark</i> copy spotlighting SCADA control, wake aerodynamics, LOTO emergencies, crew scaling, custom alarms, financials, and career saves while keeping the screenshot, <code>-debug-ui</code> playtest notes, and issue links intact—because this sim deserves a front page with some actual swagger!</td>
</tr>
</table>
</blockquote>

- **Status:** Complete
- **Priority:** ⚪ Low
- **Approximate Effort:** Low
- **Details:** Rewrote `README.md` feature highlights into an action-oriented *"What You Do in WindPark"* player tone emphasizing player agency across SCADA control, aerodynamics, LOTO safety, workforce scaling, sensors/Watchlist, financials, and career saves, while preserving the SCADA screenshot, playtest instructions (`-debug-ui`), GitHub Issues CTA, and `ARCHITECTURE.md` link.
- **Technical Notes:** Documentation update in `README.md` reflecting all shipped features through `BL-001`, `BL-002`, `BL-004`, `BL-007`, `BL-009`, `BL-012`, `BL-022`, `BL-025`, `BL-035`, `BL-036`, `BL-037`, and `BL-038`.

---

## 📜 Historical Architecture Notes & Resolved Decisions (Shipped Waves 1–7)

These cross-feature synergies and resolved design decisions governed the Waves 1–7 roadmap buildout (all referenced milestones are shipped and verified). Retained here for architectural context and future reference.

### Historical Core Architectural Synergies (Waves 1–7)
1. **Shared Climate, Biome & 365-Day Seasonal Backbone (`BL-023` → `BL-008`, `BL-026`, `BL-028`, `BL-032`, `BL-033`):** `BL-023` Phase 2 established the canonical site environment contract (`climateZone`, `latitudeDeg`, `vegetationFuelDensity`, `marineSaltExposure`, `coastalTsunamiRisk`, `seasonalTempAmplitudeC`, `siteAccessMode`), directly powering winter icing (`BL-026`), seasonal bird/bat windows (`BL-028`), heat-wave air density (`BL-032`), sunrise/sunset shadow flicker (`BL-033`), and the regional maps (`BL-008`).
2. **Unified Hidden Community Relations (`BL-025` + `BL-028` + `BL-033` → `BL-023` → `BL-024` + `BL-006`):** Shipped acoustic noise (`BL-025`), uncurtailed wildlife strikes (`BL-028`), and excess shadow flicker (`BL-033`) all erode one `INTERNAL_ONLY` global `publicSentimentScore` inside `ChaosInternalState` (`BL-023`), organically increasing protest, gate-interference, trespass, and sabotage risk detected via `BL-024` PIDS/PACS sensors and resolved by `BL-018`/`BL-006` Police/K9/Investigative dispatches.
3. **Sensor Instrumentation Backbone (`BL-040` → 7 Domain Features + `BL-041` Scale):** `BL-040` Phase 1's multi-criteria `WP-TAB-SENSORS` filter bar enabled `BL-041`'s 48-turbine scale (~1,600+ sensors), while `BL-040` Phases 1–3 delivered the live sensors consumed by `BL-005` (BESS racks/off-gas), `BL-006`/`BL-032` (substation DGA & intake ΔP), `BL-027` (blade root strain), `BL-029` (LPS counter), `BL-030` (yaw twist/drive), and `BL-031` (per-blade pitch & backup reserve).
4. **Heavy-Lift, Blade Failure & Blackout Compound Chains (`BL-027`, `BL-029`, `BL-011`, `BL-041`, `BL-005`, `BL-031`):** Neglected blade erosion (`BL-027`) and uninspected lightning-compromised LPS (`BL-029`) both funnel into `BL-011` heavy-crane blade swaps; `BL-041` construction cranes share `BL-011`'s `CraneBookingRecord` & `LogisticsStatusWindow`; `BL-041` full-farm electrical tie-in shutdowns synergize with `BL-005` BESS Islanded Aux Bus & Sequential Ramp-In; and `BL-005` utility blackouts trigger real rotor overspeed risk on ignored `BL-031` low pitch-backup warnings.
5. **Realistic Diurnal/Seasonal Power Markets, External Grid Feed & Curtailment (`BL-047` → `BL-048` → `BL-049` + `BL-005`/`BL-042`/`BL-045`):** Replaced unlimited green-energy demand with map-specific 24-hour seasonal demand & wholesale price curves (including negative overnight pricing), multi-month demand growth, an external utility grid feed serving unmet consumer load, 3-cause POI `maxExportMW` curtailment (AGC, Transmission Congestion, Economic Floor), PPC pitch-to-feather smooth derating & ramp-rate caps, grid-controller demand-cycle SCADA alarms & conventional baseload outage Events, and a 24-hour Forecast & Maintenance Window Hinting dashboard.
6. **Turbine Detail Console, Model Capabilities & Utility Turbine Depth (`BL-066` + `BL-069` → `BL-070`, `BL-071`, `BL-064`, `BL-063`, `BL-072`, `BL-073`, `BL-074`, `BL-075`):** Established the 6-tab `TurbineDetailWindow` architecture (`BL-066`) and declarative per-model `capabilities` schema (`BL-069`) before layering Flexible Power Rating/Boost (`BL-070`), High-Wind Ride-Through (`BL-071`), OEM ambient thermal & cooling classes (`BL-064`), blade heater lifecycle (`BL-063`), `WindFREE™` STATCOM reactive power (`BL-072`), Oil Debris CMS (`BL-073`), storm yaw backup battery (`BL-074`), and per-unit overrides / OEM retrofits (`BL-075`).
7. **Map-Level Wind Regimes, Chaos Hold Periods & At-Scale Stress Profiling (`BL-052`, `BL-056`, `BL-053`, `BL-054`, `BL-057`):** Stabilized `windRegimeProfile` (`BL-052`) and `chaosHoldDays` / California Day-1 trigger (`BL-056`) across all 8 core maps; built `ScenarioBuildoutHelper` + `--demo-mode` / `--capture-screenshots` (`BL-053`) cleanly bypassing `BL-054`'s startup shell and shared directly with `--stress-test` (`BL-057`) on the 48-pad Nebraska map.

### Historical Resolved Cross-Feature Architecture Decisions (Waves 1–7)
- **Onshore vs. Offshore Site Modes (`BL-008`, `BL-011`, `BL-018`, `BL-024`, `BL-033`, `BL-060`):** Parameterized `dispatch-catalog.json`, map specs, and turbine presets with `siteAccessMode` (`ONSHORE` | `OFFSHORE`). Offshore maps swap onshore roads/fences/trucks/cranes for Offshore Substation Platform, CTV/Helicopter wave-height access gates, Jack-Up Vessel, offshore-only turbine models, and Coast Guard / Marine SAR / Fireboat, while disabling onshore-only hazards (wildfire, perimeter fence trespass, shadow flicker).
- **Clean Pitch vs. Blade-Surface Service Split (`BL-018`, `BL-027`, `BL-031`):** Plant Workforce `pw-rotor-blade-service` handles **Pitch Hydraulics, Accumulators, Backup Batteries & Hub Actuators (`BL-031`) ONLY**; external blade-surface erosion/delamination belongs exclusively to External Contractor **Drone Inspection** + **Rope-Access Composite/LEP Repair (`BL-027`)** (and Heavy-Crane/Jack-Up Blade Swap via `BL-011`).
- **48-Turbine / 8-Feeder Scale & Crew Caps (`BL-004`, `BL-005`, `BL-041`):** Scaled `MaxHireablePlantCrews` with Substation Upgrade Tiers (**6 → 10 → 16** crews at Tier 1 / Tier 2 [16+ units] / Tier 3 [32+ units], later expanded to sequential 4-tier ladder). Kept only **POI + BESS** quick breakers inside `WP_DETAIL_CARD` while placing all dynamic MV Feeders (`feeder-a`..`feeder-h`) inside `BessGridControlWindow` (`BL-005`) and `WP_TAB_PLANT_ISOLATION`.
- **Consolidated Fleet Policies Dialog (`BL-026`, `BL-028`, `BL-032`, `BL-033`, `BL-058`):** Consolidated all fleet-wide operating, supervisory, and environmental policies—Prop Feathering profiles, Blade Heaters, Ice-Throw Exclusion, HVAC Smoke/Dust Recirculation, Wildlife Smart Curtailment, Shadow Flicker, and Fleet Supervisory Commands—inside **`GlobalFeatheringWindow`**, with per-turbine controls in `TurbineDetailWindow`, keeping the right drawer uncluttered.
- **0-Turbine "From Scratch" UX (`BL-008`, `BL-041`, `BL-046`):** When a Map starts with 0 turbines (such as **Nevada — Mojave High Desert**), `WP_DETAIL_CARD` displays a clean *"No Turbines Commissioned Yet — Open Farm Expansion..."* placeholder card and waives fixed starter crew payroll until Turbine #1 is ordered.
- **Farm-Only Settlement & External Grid Feed (`BL-047`, `BL-048`, `BL-049`):** Consumers receive supplemental power from an external utility grid feed when wind + BESS output falls short; wind-farm earnings settle strictly on MWh delivered and consumed from the wind farm + BESS (PPA vs. spot LMP, including negative-price charges when generating uncurtailed into negative prices), while excess generation above demand/POI ceiling charges BESS or spills for zero revenue while still accruing wear.
- **Capability-Driven Turbine Models & Zero-Ghost 4-Tier Sensors (`BL-069` → `BL-063`, `BL-064`, `BL-070`–`BL-075`):** Every turbine model preset under `data/turbines/*.json` declares an explicit `capabilities` block; `SensorCatalog` and `EnsureAllTurbineSensors` instantiate only single-value sensors for installed hardware, `TurbineDetailWindow` gates unsupported controls transparently, and `FarmExpansionWindow` / `TurbineUpgradeWindow` surface capability badges and **"+ Unlocks"** upgrade deltas.
- **Non-Destructive Automated CLI Modes (`BL-053`, `BL-054`, `BL-057`):** `--demo-mode`, `--capture-screenshots`, and `--stress-test` remain hidden from player menus, bypass startup dialogs, and disable autosave writes to player save slots.

### Historical Implementation Waves (Shipped & Verified)
- **Wave 1 (Foundations & Diagnostics) — ✅ COMPLETE:** `BL-039` (Debug Toolbox) → `BL-040` Phase 1 (Scalable Sensors Filter Bar + BESS/Substation Sensors) → `BL-023` (Biome/Seasonal Engine & Recursive Scenario/Chaos Director).
- **Wave 2 (Core Grid, Logistics & Expansion) — ✅ COMPLETE:** `BL-046` (Map/Event/Wrench Markdown Catalog & Clean-Break Refactor) → `BL-008` (US-State Maps, ONSHORE/OFFSHORE Mode & Map Selector) → `BL-005` (BESS Arbitrage, Black-Start & Dynamic Feeder Switchyard) → `BL-011` (Major-Parts & Heavy Crane Logistics) → `BL-041` (Phased Construction Expansion).
- **Wave 3A (Dynamic Power Markets, Curtailment & Grid Capacity Events) — ✅ COMPLETE:** `BL-047` (Diurnal/Seasonal Demand & Price Curves, External Grid Feed, Curtailment & Settlement) → `BL-048` (Grid Controller Alarms & Baseload Outage Events) → `BL-049` (24-Hour Forecast Chart & Maintenance Window Hinting) → `BL-045` (Modular BESS Capacity Scaling) & `BL-042` (`AUTO_PLANT_BALANCE` BESS Mode).
- **Wave 3B (Instrumentation & Mechanical/Environmental Depth) — ✅ COMPLETE:** `BL-040` Phases 2–3 (Converter/Generator/CMS Sensors) → `BL-026` (Blade Icing + Fleet Policies) → `BL-027` (Blade LEE/Drone/Rope-Access) → `BL-031` (Pitch Actuator Reliability) → `BL-032` (Thermal/Cooling/Smoke) → `BL-029` (Lightning/LPS) → `BL-030` (Yaw Untwist & Wake Steering) → `BL-028` (Wildlife & `publicSentimentScore`) → `BL-006` (Multi-Layered Chaos Chains).
- **Wave 4 (Polish, Verification, Fleet Controls & Catalog Expansion) — ✅ COMPLETE:** `BL-033` (Shadow Flicker & FAA Beacons) → `BL-044` (Low-Stamina Failure Curve) → `BL-043` (Settings Console) → `BL-013` (Automated UI ViewModel Tests) → `BL-003` (SteamPipe-Ready Packaged Release Tooling) → `BL-059` (Texas Beginner Default & 8-Map Realignment) → `BL-058` (Fleet Supervisory Commands & Unified Interlocks) → `BL-062` (`--clean-start` Dev Flag) → `BL-060` (14-Model Real-World OEM Turbine Catalog, Map Gates & Phased Repowering).
- **Wave 5 (Turbine Detail Console Overhaul, Model Capabilities & Utility Turbine Depth) — ✅ COMPLETE:** `BL-066`, `BL-069`, `BL-070`, `BL-071`, `BL-063`, `BL-064`, `BL-073`, `BL-072`, `BL-074`, and `BL-075`.
- **Wave 6 (Regional Simulation Depth & Onboarding Pacing) — ✅ COMPLETE:** `BL-052` (Map-Specific Realistic Wind Regimes across 8 Maps) → `BL-056` (Map-Specific Chaos Hold Periods & California Day-1 Opening Challenge) → `BL-068` (Plant-Wide Hero KPI Redesign, Live Moving-Pip Power Balance & Unified 4-Tab Plant Dashboards).
- **Wave 7 (Startup Polish, Media Automation, Scale Profiling & Inspections) — ✅ COMPLETE:** `BL-053` (Automated Demo Mode, Shared Scenario Builder & High-DPI Screenshot Pipeline) → `BL-054` (Startup Experience: Single-Instance Guard, Opening Title Audio & Standby Shell) → `BL-057` (At-Scale Stress-Test Mode & Performance Telemetry Profiler) → `BL-065` (Equipment Inspections, Safety Compliance & Maintenance Tracker).
