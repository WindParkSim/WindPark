/* WindPark Guide Inline Glossary Popups (Auto-synced from Glossary dataset)
 * Scans .guide-article prose per <h2> section, wraps the first occurrence of
 * matching utility/SCADA terms in a keyboard- and hover-accessible trigger,
 * and opens a Graphite-Dark popover linking straight to ../glossary.html#term-<slug>.
 */
(function () {
  "use strict";

  const ARTICLE = document.querySelector(".guide-article");
  if (!ARTICLE) {
    return;
  }

  const DEFS = {"term-ac-dc-ac-converter":{"id":"term-ac-dc-ac-converter","term":"AC-DC-AC Converter","cat":"Electrical & Switchyard","def":"Variable-speed power electronics stage rectifying variable-frequency generator AC into DC and inverting it cleanly into grid-synchronized 60 Hz AC."},"term-agc-automatic-generation-control":{"id":"term-agc-automatic-generation-control","term":"AGC (Automatic Generation Control)","cat":"Grid & Market","def":"Utility-issued active power control or curtailment signal enforcing an export megawatt limit at the Point of Interconnection during congestion or low load."},"term-alarm-fatigue-alarm-flood":{"id":"term-alarm-fatigue-alarm-flood","term":"Alarm Fatigue & Alarm Flood","cat":"SCADA / OT","def":"An alarm flood happens when many alerts arrive faster than an operator can triage. Alarm fatigue sets in when frequent low-value alerts desensitize operators to real trips."},"term-annunciator":{"id":"term-annunciator","term":"Annunciator","cat":"SCADA / OT","def":"Severity-coded alarm rail and horn panel alerting operators immediately to abnormal sensor readings, trips, controller faults, or safety interlocks."},"term-arbitrage-energy-arbitrage":{"id":"term-arbitrage-energy-arbitrage","term":"Arbitrage (Energy Arbitrage)","cat":"Grid & Market","def":"Charging battery storage during cheap or negative-price periods and discharging that stored energy later during higher-price peak demand windows."},"term-arc-flash":{"id":"term-arc-flash","term":"Arc-Flash","cat":"Safety & Ops","def":"Explosive release of heat, light, and pressure caused by an electrical fault arcing through air inside energized switchgear or panels."},"term-ats-automatic-transfer-switch":{"id":"term-ats-automatic-transfer-switch","term":"ATS (Automatic Transfer Switch)","cat":"Electrical & Switchyard","def":"Switches the plant's 480 V Station Auxiliary Bus between utility grid power, backup diesel generator, or station UPS during power disturbances."},"term-availability":{"id":"term-availability","term":"Availability","cat":"Safety & Ops","def":"Percentage of time a wind turbine or plant is mechanically and electrically ready to generate power when suitable wind is present."},"term-azimuth-rotor-azimuth":{"id":"term-azimuth-rotor-azimuth","term":"Azimuth (Rotor Azimuth)","cat":"Turbine & Aero","def":"Angular rotational position (0 to 360 degrees) of the wind turbine rotor around its main horizontal shaft."},"term-bearing-spalling-micropitting":{"id":"term-bearing-spalling-micropitting","term":"Bearing Spalling & Micropitting","cat":"Turbine & Aero","def":"Surface fatigue damage on rolling-element bearings and gear teeth caused by cyclic loads, contaminated oil, or inadequate lubrication."},"term-bess-battery-energy-storage-system":{"id":"term-bess-battery-energy-storage-system","term":"BESS (Battery Energy Storage System)","cat":"BESS & Storage","def":"Co-located modular battery racks, thermal cooling, fire suppression, BMS, and PCS used to store surplus wind, shift peak delivery, and support black-start."},"term-betz-limit":{"id":"term-betz-limit","term":"Betz Limit","cat":"Turbine & Aero","def":"Theoretical maximum aerodynamic efficiency (~59.3%) any open-flow wind turbine can extract from moving air due to conservation of momentum."},"term-black-start":{"id":"term-black-start","term":"Black-Start","cat":"Electrical & Switchyard","def":"Restoring station auxiliary power, protection relays, SCADA communications, and equipment energization after a blackout using on-site diesel or BESS without external grid power."},"term-blade-anti-icing-de-icing":{"id":"term-blade-anti-icing-de-icing","term":"Blade Anti-Icing & De-Icing","cat":"Weather & Siting","def":"Electric heating elements or thermal airflow keeping rotor blades clear of rime ice and freezing rain to prevent aerodynamic loss and ice-throw hazards. Raises 480 V auxiliary load."},"term-bms-battery-management-system":{"id":"term-bms-battery-management-system","term":"BMS (Battery Management System)","cat":"BESS & Storage","def":"Dedicated controller supervising individual battery cell voltages, temperatures, State of Charge, State of Health, and thermal fault isolation."},"term-bop-balance-of-plant":{"id":"term-bop-balance-of-plant","term":"BoP (Balance of Plant)","cat":"Electrical & Switchyard","def":"All supporting infrastructure beyond the wind turbines themselves, including roads, collector cables, substations, BESS, switchgear, and control buildings."},"term-breaker-control-power":{"id":"term-breaker-control-power","term":"Breaker Control Power","cat":"Electrical & Switchyard","def":"Low-voltage DC or auxiliary power supplying trip and close coils inside circuit breakers. Loss of control power blocks remote SCADA switching."},"term-c-rate":{"id":"term-c-rate","term":"C-Rate","cat":"BESS & Storage","def":"Normalized charge or discharge speed relative to a battery's rated energy capacity. Higher C-rates increase heat generation and accelerate SoH wear."},"term-capacitor-bank":{"id":"term-capacitor-bank","term":"Capacitor Bank","cat":"Electrical & Switchyard","def":"Switched static capacitors connected to medium-voltage buses to inject reactive power and support local voltage profile."},"term-capacity-factor":{"id":"term-capacity-factor","term":"Capacity Factor","cat":"Grid & Market","def":"Ratio of actual energy generated over a period compared with the theoretical maximum output running continuously at 100% nameplate capacity."},"term-capex-opex":{"id":"term-capex-opex","term":"CapEx & OpEx","cat":"Grid & Market","def":"Capital Expenditure (one-time construction, repowering, or upgrade investments) versus Operating Expenditure (recurring payroll, maintenance, fuel, and spare-parts costs)."},"term-circuit-breaker":{"id":"term-circuit-breaker","term":"Circuit Breaker","cat":"Electrical & Switchyard","def":"Heavy-duty remotely or automatically operated electrical switch engineered to interrupt fault current safely and isolate feeders, transformers, or substations."},"term-cmms-computerized-maintenance-management-system":{"id":"term-cmms-computerized-maintenance-management-system","term":"CMMS (Computerized Maintenance Management System)","cat":"Safety & Ops","def":"Work-order dispatch and maintenance tracking system recording preventive and corrective tickets, assigned crews, LOTO clearance, cranes, and spare parts."},"term-cms-condition-monitoring-system":{"id":"term-cms-condition-monitoring-system","term":"CMS (Condition Monitoring System)","cat":"SCADA / OT","def":"High-frequency vibration accelerometers, oil-debris counters, and temperature monitors providing months of advance warning on bearing and gearbox wear."},"term-comms-loss":{"id":"term-comms-loss","term":"COMMS_LOSS","cat":"SCADA / OT","def":"Communication loss state indicating a Tier-3 OT controller or Tier-4 sensor stopped answering polling heartbeats. Cascades automatically to all child sensors under an offline controller."},"term-curtailment":{"id":"term-curtailment","term":"Curtailment","cat":"Grid & Market","def":"Intentionally lowering turbine or plant output below available wind power because of utility AGC directives, transmission congestion, environmental rules, or negative spot prices."},"term-cut-in-wind-speed":{"id":"term-cut-in-wind-speed","term":"Cut-In Wind Speed","cat":"Turbine & Aero","def":"Minimum wind speed (typically around 3 m/s) at which aerodynamic lift overcomes drivetrain friction and a turbine begins generating net electricity."},"term-cut-out-wind-speed":{"id":"term-cut-out-wind-speed","term":"Cut-Out Wind Speed","cat":"Turbine & Aero","def":"Upper high-wind safety threshold (typically 20 to 25 m/s) where a turbine pitches blades to feather and parks to avoid structural overload."},"term-derate":{"id":"term-derate","term":"Derate","cat":"Turbine & Aero","def":"Temporarily capping a turbine below 100% rated power to manage overheating, acoustic noise limits, transmission constraints, or mechanical wear."},"term-dfig-doubly-fed-induction-generator":{"id":"term-dfig-doubly-fed-induction-generator","term":"DFIG (Doubly-Fed Induction Generator)","cat":"Turbine & Aero","def":"Geared turbine generator using a wound-rotor induction machine paired with a partial-scale power converter on the rotor circuit."},"term-direct-drive-generator":{"id":"term-direct-drive-generator","term":"Direct-Drive Generator","cat":"Turbine & Aero","def":"Gearless turbine architecture coupling the slow rotor hub directly to a large-diameter multi-pole synchronous generator with a full-scale converter."},"term-dnp3-distributed-network-protocol-3":{"id":"term-dnp3-distributed-network-protocol-3","term":"DNP3 (Distributed Network Protocol 3)","cat":"SCADA / OT","def":"Widely deployed North American utility SCADA protocol linking substations, RTUs, IEDs, and remote dispatch control centers."},"term-e-stop-unit-emergency-stop":{"id":"term-e-stop-unit-emergency-stop","term":"E-STOP (Unit Emergency Stop)","cat":"Safety & Ops","def":"Immediate emergency stop command for a single turbine triggering rapid blade feathering, mechanical brake arrest, and a latched safety lockout."},"term-emerg-400-plant-wide-esd":{"id":"term-emerg-400-plant-wide-esd","term":"EMERG-400 (Plant-Wide ESD)","cat":"Safety & Ops","def":"Plant-wide Emergency Shutdown sequence: idles BESS (EMERG-102), parks the turbine fleet (EMERG-101), isolates switchyard breakers while preserving aux assets (EMERG-103), and enforces a 30-minute safety hold."},"term-ems-energy-management-system":{"id":"term-ems-energy-management-system","term":"EMS (Energy Management System)","cat":"BESS & Storage","def":"Supervisory optimization layer forecasting generation, demand, and market prices to schedule BESS charging, discharging, and reserve targets."},"term-feeder-mv-collector-feeder":{"id":"term-feeder-mv-collector-feeder","term":"Feeder (MV Collector Feeder)","cat":"Electrical & Switchyard","def":"Medium-voltage underground or overhead circuit (commonly 34.5 kV) bundling a group of wind turbines back to the plant substation switchgear."},"term-gearbox":{"id":"term-gearbox","term":"Gearbox","cat":"Turbine & Aero","def":"Multi-stage planetary and helical gear assembly stepping slow rotor rotation (~8 to 20 RPM) up to high-speed generator rotation."},"term-gen-001-backup-diesel-generator":{"id":"term-gen-001-backup-diesel-generator","term":"GEN-001 (Backup Diesel Generator)","cat":"Electrical & Switchyard","def":"On-site standby diesel generator supplying emergency 480 V station auxiliary power during extended grid outages when utility feed is lost."},"term-grid-forming-vs-grid-following":{"id":"term-grid-forming-vs-grid-following","term":"Grid-Forming vs. Grid-Following","cat":"BESS & Storage","def":"Inverter modes where grid-following units synchronize to existing grid voltage/frequency, while grid-forming units actively establish voltage/frequency for black-start."},"term-ground-fault":{"id":"term-ground-fault","term":"Ground Fault","cat":"Electrical & Switchyard","def":"Unintended electrical path connecting an energized conductor to earth or grounded equipment steel, triggering protective relay trips."},"term-harmonic-filter":{"id":"term-harmonic-filter","term":"Harmonic Filter","cat":"Electrical & Switchyard","def":"Inductive/capacitive filtering bank smoothing high-frequency switching distortion created by AC-DC-AC converters before power enters collector feeders."},"term-haul-corridor":{"id":"term-haul-corridor","term":"Haul Corridor","cat":"Safety & Ops","def":"Cleared plant road path wide enough for trucks carrying 50 to 80+ meter blades and heavy cranes. Bordering turbines must be parked before cranes mobilize."},"term-hmi-human-machine-interface":{"id":"term-hmi-human-machine-interface","term":"HMI (Human-Machine Interface)","cat":"SCADA / OT","def":"Operator-facing control-room screens, mimics, status bars, annunciators, and dialogs used to supervise machinery and dispatch commands."},"term-holding-brake-mechanical-disc-brake":{"id":"term-holding-brake-mechanical-disc-brake","term":"Holding Brake (Mechanical Disc Brake)","cat":"Turbine & Aero","def":"Fail-safe disc brake on the drivetrain used primarily to hold a stopped rotor stationary after aerodynamic feathering, or during emergency arrests."},"term-hvac-heating-ventilation-air-conditioning":{"id":"term-hvac-heating-ventilation-air-conditioning","term":"HVAC (Heating, Ventilation & Air Conditioning)","cat":"Electrical & Switchyard","def":"Climate-control and filtration loops protecting BESS racks, substation switchgear, and control rooms from overheating, condensation, or wildfire smoke."},"term-hvrt-lvrt-high-low-voltage-ride-through":{"id":"term-hvrt-lvrt-high-low-voltage-ride-through","term":"HVRT / LVRT (High/Low Voltage Ride-Through)","cat":"Grid & Market","def":"Grid-code requirement that turbines and converters stay connected and support stability during brief transmission voltage surges or sags."},"term-ice-throw-exclusion-zone":{"id":"term-ice-throw-exclusion-zone","term":"Ice-Throw Exclusion Zone","cat":"Weather & Siting","def":"Safety perimeter around towers and roads enforced during freezing weather to protect personnel and vehicles from falling or thrown rotor ice."},"term-iec-61850":{"id":"term-iec-61850","term":"IEC 61850","cat":"SCADA / OT","def":"International Ethernet-based substation automation standard enabling high-speed protection relay messaging, control, and telemetry integration."},"term-ied-intelligent-electronic-device":{"id":"term-ied-intelligent-electronic-device","term":"IED (Intelligent Electronic Device)","cat":"SCADA / OT","def":"Microprocessor-based protection relay and telemetry device monitoring medium- and high-voltage feeders and tripping circuit breakers in milliseconds."},"term-igbt-sic-inverter":{"id":"term-igbt-sic-inverter","term":"IGBT / SiC Inverter","cat":"Electrical & Switchyard","def":"Solid-state semiconductor power switches (Insulated-Gate Bipolar Transistors or Silicon Carbide) synthesizing clean AC waveforms inside converters."},"term-inrush-current":{"id":"term-inrush-current","term":"Inrush Current","cat":"Electrical & Switchyard","def":"Brief high surge of electrical current drawn when transformers, motors, or feeders energize simultaneously after an outage or blackout."},"term-isa-101-high-performance-hmi":{"id":"term-isa-101-high-performance-hmi","term":"ISA-101 (High-Performance HMI)","cat":"SCADA / OT","def":"Industrial control-room design standard emphasizing calm neutral backgrounds, low-glare contrast, and color reserved strictly for abnormal conditions."},"term-islanded-mode":{"id":"term-islanded-mode","term":"Islanded Mode","cat":"Electrical & Switchyard","def":"Operating critical station auxiliary buses or local storage independently from the external utility transmission grid during an outage."},"term-jack-up-vessel":{"id":"term-jack-up-vessel","term":"Jack-Up Vessel","cat":"Safety & Ops","def":"Specialized offshore marine vessel equipped with extendable legs that anchor onto the seabed to lift cranes stably for offshore turbine repairs."},"term-leading-edge-erosion":{"id":"term-leading-edge-erosion","term":"Leading-Edge Erosion","cat":"Turbine & Aero","def":"Pitting and abrasion along the front edge of composite blades caused by rain, hail, and dust, cutting aerodynamic lift and raising acoustic noise."},"term-lfp-lithium-iron-phosphate":{"id":"term-lfp-lithium-iron-phosphate","term":"LFP (Lithium Iron Phosphate)","cat":"BESS & Storage","def":"Thermally stable lithium-ion battery chemistry widely deployed in utility-scale stationary BESS containers."},"term-lidar-light-detection-and-ranging":{"id":"term-lidar-light-detection-and-ranging","term":"LiDAR (Light Detection and Ranging)","cat":"Weather & Siting","def":"Laser-based remote sensing instrument measuring wind speed, direction, shear, and gusts across distances upstream of towers or met masts."},"term-lmp-locational-marginal-price":{"id":"term-lmp-locational-marginal-price","term":"LMP (Locational Marginal Price)","cat":"Grid & Market","def":"Real-time wholesale electricity price (in $/MWh) at a specific grid node reflecting demand, generation, and local transmission congestion. Can drop below zero."},"term-lost-mwh":{"id":"term-lost-mwh","term":"Lost-MWh","cat":"Grid & Market","def":"Energy not generated or sold during a period, attributed across wind deficit, utility curtailment, equipment faults, negative-price feathering, and LOTO outages."},"term-loto-lock-out-tag-out":{"id":"term-loto-lock-out-tag-out","term":"LOTO (Lock-Out / Tag-Out)","cat":"Safety & Ops","def":"Mandatory physical and logical isolation procedure locking breakers, hydraulics, and stopped rotors out of service before technicians enter hazard zones."},"term-lps-lightning-protection-system":{"id":"term-lps-lightning-protection-system","term":"LPS (Lightning Protection System)","cat":"Weather & Siting","def":"Blade tip receptors, copper down-conductors, surge arresters, and grounding grids channeling lightning strikes safely into earth."},"term-main-bearing":{"id":"term-main-bearing","term":"Main Bearing","cat":"Turbine & Aero","def":"Large slow-speed bearing supporting the rotor hub and main shaft while transferring axial thrust and bending loads into the nacelle bedplate."},"term-mandatory-crew-rest-stamina":{"id":"term-mandatory-crew-rest-stamina","term":"Mandatory Crew Rest & Stamina","cat":"Safety & Ops","def":"Fatigue management discipline tracking crew readiness. Pushing teams to exhaustion raises human-error risk; proactive scheduled rest restores readiness faster than involuntary fatigue stand-downs."},"term-met-mast-meteorological-mast":{"id":"term-met-mast-meteorological-mast","term":"Met Mast (Meteorological Mast)","cat":"Weather & Siting","def":"Instrumented tower carrying anemometers, wind vanes, and temperature/pressure sensors to measure undisturbed incoming site weather."},"term-modbus-opc":{"id":"term-modbus-opc","term":"Modbus & OPC","cat":"SCADA / OT","def":"Standard industrial automation protocols widely used for polling turbine controllers, meteorological stations, and auxiliary plant hardware."},"term-mppt-maximum-power-point-tracking":{"id":"term-mppt-maximum-power-point-tracking","term":"MPPT (Maximum Power Point Tracking)","cat":"Turbine & Aero","def":"Below-rated wind control strategy varying rotor speed and torque to stay on the peak of the aerodynamic power-coefficient curve."},"term-mtbf-mttr":{"id":"term-mtbf-mttr","term":"MTBF / MTTR","cat":"Safety & Ops","def":"Mean Time Between Failures (reliability interval) and Mean Time To Repair (average downtime duration required to return equipment to service)."},"term-nacelle":{"id":"term-nacelle","term":"Nacelle","cat":"Turbine & Aero","def":"Structural housing atop a wind turbine tower containing the main shaft, drivetrain, generator, yaw assembly, power electronics, and cooling equipment."},"term-nameplate-capacity":{"id":"term-nameplate-capacity","term":"Nameplate Capacity","cat":"Turbine & Aero","def":"Maximum continuous rated power output of a wind turbine or plant under standard rated wind conditions (for example, 3.0 MW per turbine)."},"term-off-gas-electrolyte-h2-off-gas":{"id":"term-off-gas-electrolyte-h2-off-gas","term":"Off-Gas (Electrolyte H2 Off-Gas)","cat":"BESS & Storage","def":"Hydrogen and volatile gases vented during battery cell overheating or thermal runaway inside a BESS enclosure, triggering automated rack isolation and exhaust purge."},"term-osha-occupational-safety-and-health-administration":{"id":"term-osha-occupational-safety-and-health-administration","term":"OSHA (Occupational Safety and Health Administration)","cat":"Safety & Ops","def":"United States federal agency setting mandatory workplace safety rules covering LOTO energy isolation, fall protection, arc-flash, and confined nacelle spaces."},"term-ot-ids-ot-intrusion-detection-system":{"id":"term-ot-ids-ot-intrusion-detection-system","term":"OT-IDS (OT Intrusion Detection System)","cat":"SCADA / OT","def":"Network monitoring gateway watching industrial control traffic between substation and control room for unauthorized anomalies or tampering."},"term-over-boost":{"id":"term-over-boost","term":"Over-Boost","cat":"Turbine & Aero","def":"Aggressive fleet operating profile pushing output slightly higher during peak demand at the cost of accelerated wear, louder noise, and deeper downwind wake turbulence."},"term-pacs-physical-access-control-system":{"id":"term-pacs-physical-access-control-system","term":"PACS (Physical Access Control System)","cat":"Safety & Ops","def":"Badge readers, gate latches, and door-contact panels controlling and logging physical entry to plant gates, admin buildings, and enclosures."},"term-pad-mount-step-up-transformer":{"id":"term-pad-mount-step-up-transformer","term":"Pad-Mount Step-Up Transformer","cat":"Electrical & Switchyard","def":"Enclosure-mounted transformer at or near each turbine base stepping generator voltage (~690 V to 1 kV) up to medium collector voltage (~20 to 34.5 kV)."},"term-pcs-power-conversion-system":{"id":"term-pcs-power-conversion-system","term":"PCS (Power Conversion System)","cat":"BESS & Storage","def":"Bidirectional AC-DC inverter/rectifier connecting battery racks to the plant electrical bus, supporting charge, discharge, auto balance, and islanded black-start."},"term-pids-perimeter-intrusion-detection-system":{"id":"term-pids-perimeter-intrusion-detection-system","term":"PIDS (Perimeter Intrusion Detection System)","cat":"Safety & Ops","def":"Fence vibration sensors, perimeter contacts, and zone panels detecting unauthorized climbing, cutting, or trespass around unmanned sites."},"term-pitch-bearing":{"id":"term-pitch-bearing","term":"Pitch Bearing","cat":"Turbine & Aero","def":"Large slewing bearing joining each blade root to the rotor hub so electric or hydraulic actuators can adjust pitch angle continuously."},"term-pitch-to-feather":{"id":"term-pitch-to-feather","term":"Pitch-to-Feather","cat":"Turbine & Aero","def":"Rotating turbine blades along their lengthwise axis toward 85 to 90 degrees (edge-on to the wind) to shed aerodynamic lift and slow or park the rotor."},"term-plc-programmable-logic-controller":{"id":"term-plc-programmable-logic-controller","term":"PLC (Programmable Logic Controller)","cat":"SCADA / OT","def":"Rugged industrial computer executing real-time equipment logic for turbine pitch, yaw, converter, BMS, UPS, and ATS control loops."},"term-poi-point-of-interconnection":{"id":"term-poi-point-of-interconnection","term":"POI (Point of Interconnection)","cat":"Grid & Market","def":"High-voltage physical and contractual boundary where the wind power plant connects to the utility transmission grid and exported power is metered."},"term-ppa-power-purchase-agreement":{"id":"term-ppa-power-purchase-agreement","term":"PPA (Power Purchase Agreement)","cat":"Grid & Market","def":"Long-term fixed-price contract covering a share of plant output to stabilize cashflow against volatile wholesale spot market swings."},"term-ppc-power-plant-controller":{"id":"term-ppc-power-plant-controller","term":"PPC (Power Plant Controller)","cat":"SCADA / OT","def":"Deterministic closed-loop plant controller regulating active MW, reactive MVAr, voltage, and ramp-rate caps at the POI using turbine and BESS feedback."},"term-preemption-emergency-dispatch-preemption":{"id":"term-preemption-emergency-dispatch-preemption","term":"Preemption (Emergency Dispatch Preemption)","cat":"Safety & Ops","def":"Pulling an active maintenance crew off a lower-priority task to handle an urgent Emergency ticket immediately, incurring an abort penalty and extra stamina burn."},"term-psps-public-safety-power-shutoff":{"id":"term-psps-public-safety-power-shutoff","term":"PSPS (Public Safety Power Shutoff)","cat":"Weather & Siting","def":"Utility-initiated de-energization of regional transmission lines during extreme wildfire risk, forcing connected wind plants to park and isolate."},"term-ptc-production-tax-credit":{"id":"term-ptc-production-tax-credit","term":"PTC (Production Tax Credit)","cat":"Grid & Market","def":"Federal per-MWh clean-energy incentive earned on exported wind power during a turbine's first 10 years (87,600 operating hours) of service. Repowering resets operating hours and restores eligibility."},"term-radar-activated-aviation-lighting":{"id":"term-radar-activated-aviation-lighting","term":"Radar-Activated Aviation Lighting","cat":"Weather & Siting","def":"Obstruction lighting that stays off at night until local radar detects approaching aircraft, reducing visual impact on nearby communities."},"term-ramp-rate-limit":{"id":"term-ramp-rate-limit","term":"Ramp-Rate Limit","cat":"Grid & Market","def":"Grid-enforced maximum rate (MW per minute) at which a plant may raise or lower active power export at the Point of Interconnection."},"term-reactive-power-mvar":{"id":"term-reactive-power-mvar","term":"Reactive Power (MVAr)","cat":"Electrical & Switchyard","def":"Non-working AC power component oscillating between magnetic and electric fields that utilities require generating plants to supply or absorb for voltage regulation."},"term-rec-renewable-energy-certificate":{"id":"term-rec-renewable-energy-certificate","term":"REC (Renewable Energy Certificate)","cat":"Grid & Market","def":"State-level market attribute representing one megawatt-hour of clean renewable electricity delivered to the grid, adding regional revenue on exported wind energy."},"term-repowering":{"id":"term-repowering","term":"Repowering","cat":"Turbine & Aero","def":"Replacing an existing turbine on an already-permitted pad with a newer higher-capacity or refreshed OEM model, applying salvage value toward net capital cost."},"term-rotor-hub":{"id":"term-rotor-hub","term":"Rotor & Hub","cat":"Turbine & Aero","def":"Rotating assembly formed by the three aerodynamic blades bolted into the central steel hub and enclosed by the aerodynamic spinner."},"term-rtu-remote-terminal-unit":{"id":"term-rtu-remote-terminal-unit","term":"RTU (Remote Terminal Unit)","cat":"SCADA / OT","def":"Field telemetry aggregation controller collecting analog and discrete sensor signals from substations, diesel generators, met masts, and culverts."},"term-salvage-value":{"id":"term-salvage-value","term":"Salvage Value","cat":"Grid & Market","def":"Residual credit recovered from retiring existing turbine hardware during a repowering project, lowering net replacement capital cost."},"term-sar-search-and-rescue":{"id":"term-sar-search-and-rescue","term":"SAR (Search and Rescue)","cat":"Safety & Ops","def":"Specialized emergency rescue teams (including high-angle rope extraction units and USCG maritime teams offshore) dispatched for stranded or injured personnel."},"term-scada":{"id":"term-scada","term":"SCADA","cat":"SCADA / OT","def":"Supervisory Control and Data Acquisition. Central industrial platform polling field sensors, displaying live mimics, logging alarms, and sending operator commands."},"term-sequential-ramp-in":{"id":"term-sequential-ramp-in","term":"Sequential Ramp-In","cat":"Grid & Market","def":"Staged restoration procedure bringing tripped turbines online in small groups after a storm or blackout to avoid inrush surges and ramp-rate violations."},"term-shadow-flicker":{"id":"term-shadow-flicker","term":"Shadow Flicker","cat":"Weather & Siting","def":"Periodic shadow pulsing cast by spinning rotor blades across nearby residences during low sun angles, mitigated with automated temporary pauses."},"term-shelter-in-place":{"id":"term-shelter-in-place","term":"Shelter-in-Place","cat":"Safety & Ops","def":"Immediate life-safety posture instructing site personnel to stay inside locked, secure structures away from danger during armed intruder or severe external hazards."},"term-soc-state-of-charge":{"id":"term-soc-state-of-charge","term":"SoC (State of Charge)","cat":"BESS & Storage","def":"Current usable energy stored in a BESS expressed as a percentage from 0% (empty) to 100% (full)."},"term-soh-state-of-health":{"id":"term-soh-state-of-health","term":"SoH (State of Health)","cat":"BESS & Storage","def":"Long-term degradation metric comparing a battery's remaining usable energy capacity against its original factory-new rating."},"term-spinner-lidar":{"id":"term-spinner-lidar","term":"Spinner LiDAR","cat":"Weather & Siting","def":"Hub-mounted forward-looking laser sensor measuring approaching wind gusts and shear upstream of the blades before they strike the rotor."},"term-statcom":{"id":"term-statcom","term":"STATCOM","cat":"Electrical & Switchyard","def":"Static Synchronous Compensator. Fast power-electronics device dynamically injecting or absorbing reactive power to stabilize substation voltage."},"term-station-auxiliary-bus":{"id":"term-station-auxiliary-bus","term":"Station Auxiliary Bus","cat":"Electrical & Switchyard","def":"Low-voltage 480 V distribution bus powering substation HVAC, relays, heaters, lighting, battery chargers, and control-room infrastructure."},"term-stator":{"id":"term-stator","term":"Stator","cat":"Turbine & Aero","def":"Stationary copper-winding outer ring inside a wind turbine generator that outputs electrical power as the magnetic rotor spins within it."},"term-switchgear":{"id":"term-switchgear","term":"Switchgear","cat":"Electrical & Switchyard","def":"Metal-clad assemblies of circuit breakers, disconnect switches, busbars, and protective relays used to switch and isolate medium- or high-voltage circuits."},"term-sys-arm":{"id":"term-sys-arm","term":"SYS ARM","cat":"Safety & Ops","def":"Amber-keyline safety reset control used to re-arm plant supervisory operation after the EMERG-400 mandatory 30-minute hold and safety checks clear."},"term-telemetry":{"id":"term-telemetry","term":"Telemetry","cat":"SCADA / OT","def":"Continuous stream of measured sensor values, equipment states, and health heartbeats transmitted from field controllers back to the central control room."},"term-thermal-runaway":{"id":"term-thermal-runaway","term":"Thermal Runaway","cat":"BESS & Storage","def":"Self-reinforcing battery overheating chain reaction where failing cells release heat and flammable gases faster than cooling loops can remove them."},"term-tip-speed-ratio":{"id":"term-tip-speed-ratio","term":"Tip Speed Ratio","cat":"Turbine & Aero","def":"Ratio of blade-tip tangential speed to incoming wind speed, governing aerodynamic rotor efficiency and acoustic noise."},"term-transmission-congestion":{"id":"term-transmission-congestion","term":"Transmission Congestion","cat":"Grid & Market","def":"Local power-line thermal or stability bottleneck capping plant export even when distant population centers want additional electricity."},"term-ultrasonic-anemometer":{"id":"term-ultrasonic-anemometer","term":"Ultrasonic Anemometer","cat":"Weather & Siting","def":"Solid-state heated wind sensor with zero moving cups, preserving wind speed and direction accuracy during rime icing and freezing rain."},"term-ups-uninterruptible-power-supply":{"id":"term-ups-uninterruptible-power-supply","term":"UPS (Uninterruptible Power Supply)","cat":"Electrical & Switchyard","def":"Station battery bank keeping SCADA servers, relays, communications, and DC breaker control power energized instantaneously during utility outages."},"term-uscg-united-states-coast-guard":{"id":"term-uscg-united-states-coast-guard","term":"USCG (United States Coast Guard)","cat":"Safety & Ops","def":"Maritime emergency agency coordinating offshore search, rescue, vessel extraction, and marine hazard response for offshore wind arrays."},"term-wake-effect":{"id":"term-wake-effect","term":"Wake Effect","cat":"Weather & Siting","def":"Lower-speed, higher-turbulence airflow trailing behind an operating turbine that reduces power output and increases cyclic fatigue on downwind units."},"term-wake-steering":{"id":"term-wake-steering","term":"Wake Steering","cat":"Weather & Siting","def":"Deliberately yawing an upstream wind turbine slightly off the wind axis to deflect its turbulent wake away from downstream neighbors."},"term-watchdog-fault":{"id":"term-watchdog-fault","term":"Watchdog Fault","cat":"SCADA / OT","def":"Controller health fault indicating a Tier-3 PLC, RTU, or IED internal execution timer stopped cycling normally, triggering downstream sensor COMMS_LOSS."},"term-wind-shear":{"id":"term-wind-shear","term":"Wind Shear","cat":"Weather & Siting","def":"Increase in wind speed with height above ground, creating differing aerodynamic loads across the top and bottom halves of a rotating blade sweep."},"term-yaw-bearing":{"id":"term-yaw-bearing","term":"Yaw Bearing","cat":"Turbine & Aero","def":"Large geared slewing ring mounted between tower top and nacelle allowing the entire upper turbine assembly to rotate into changing wind."},"term-yaw-brake":{"id":"term-yaw-brake","term":"Yaw Brake","cat":"Turbine & Aero","def":"Hydraulic or electric clamping disc/caliper system holding the nacelle steady against yawing wind gusts between active steering adjustments."},"term-yaw-cable-untwist":{"id":"term-yaw-cable-untwist","term":"Yaw & Cable Untwist","cat":"Turbine & Aero","def":"Turning the nacelle on its slewing ring to track wind direction, plus periodic automated reverse spins that unwind down-tower power cables."}};
  const RULES = [["Lock-Out / Tag-Out","term-loto-lock-out-tag-out",false],["Point of Interconnection","term-poi-point-of-interconnection",false],["Locational Marginal Price","term-lmp-locational-marginal-price",false],["Locational Marginal Prices","term-lmp-locational-marginal-price",false],["Locational Marginal Pricing","term-lmp-locational-marginal-price",false],["Power Purchase Agreement","term-ppa-power-purchase-agreement",false],["Power Purchase Agreements","term-ppa-power-purchase-agreement",false],["Automatic Transfer Switch","term-ats-automatic-transfer-switch",false],["Automatic Generation Control","term-agc-automatic-generation-control",false],["Battery Energy Storage System","term-bess-battery-energy-storage-system",false],["Battery Management System","term-bms-battery-management-system",false],["Power Conversion System","term-pcs-power-conversion-system",false],["Energy Management System","term-ems-energy-management-system",false],["Station Auxiliary Bus","term-station-auxiliary-bus",false],["breaker control power","term-breaker-control-power",false],["MV Collector Feeders","term-feeder-mv-collector-feeder",false],["MV Collector Feeder","term-feeder-mv-collector-feeder",false],["collector feeders","term-feeder-mv-collector-feeder",false],["collector feeder","term-feeder-mv-collector-feeder",false],["Ultrasonic Anemometer","term-ultrasonic-anemometer",false],["ultrasonic anemometers","term-ultrasonic-anemometer",false],["Spinner LiDAR","term-spinner-lidar",false],["Mandatory Crew Rest","term-mandatory-crew-rest-stamina",false],["jack-up vessel","term-jack-up-vessel",false],["jack-up vessels","term-jack-up-vessel",false],["haul corridor","term-haul-corridor",false],["haul-corridor","term-haul-corridor",false],["holding brake","term-holding-brake-mechanical-disc-brake",false],["thermal runaway","term-thermal-runaway",false],["shelter-in-place","term-shelter-in-place",false],["alarm fatigue","term-alarm-fatigue-alarm-flood",false],["alarm flood","term-alarm-fatigue-alarm-flood",false],["shadow flicker","term-shadow-flicker",false],["shadow-flicker","term-shadow-flicker",false],["cable untwist","term-yaw-cable-untwist",false],["sequential ramp-in","term-sequential-ramp-in",false],["islanded black-start","term-black-start",false],["black-start","term-black-start",false],["State of Charge","term-soc-state-of-charge",false],["State of Health","term-soh-state-of-health",false],["off-gas","term-off-gas-electrolyte-h2-off-gas",false],["arc-flash","term-arc-flash",false],["inrush","term-inrush-current",false],["ground fault","term-ground-fault",false],["ground faults","term-ground-fault",false],["circuit breaker","term-circuit-breaker",false],["circuit breakers","term-circuit-breaker",false],["blade heaters","term-blade-anti-icing-de-icing",false],["anti-icing","term-blade-anti-icing-de-icing",false],["de-icing","term-blade-anti-icing-de-icing",false],["wake cones","term-wake-effect",false],["wake cone","term-wake-effect",false],["Over-Boost","term-over-boost",false],["Repowering","term-repowering",false],["repowering","term-repowering",false],["salvage value","term-salvage-value",false],["arbitrage","term-arbitrage-energy-arbitrage",false],["preemption","term-preemption-emergency-dispatch-preemption",false],["curtailment","term-curtailment",false],["cut-out","term-cut-out-wind-speed",false],["cut-in","term-cut-in-wind-speed",false],["derate","term-derate",false],["derating","term-derate",false],["nameplate","term-nameplate-capacity",false],["nacelle","term-nacelle",false],["gearbox","term-gearbox",false],["stator","term-stator",false],["switchgear","term-switchgear",false],["annunciator","term-annunciator",false],["telemetry","term-telemetry",false],["COMMS_LOSS","term-comms-loss",true],["WATCHDOG_FAULT","term-watchdog-fault",true],["EMERG-400","term-emerg-400-plant-wide-esd",true],["SYS ARM","term-sys-arm",true],["E-STOP","term-e-stop-unit-emergency-stop",true],["Lost-MWh","term-lost-mwh",true],["CapEx","term-capex-opex",true],["OpEx","term-capex-opex",true],["LOTO","term-loto-lock-out-tag-out",true],["SCADA","term-scada",true],["BESS","term-bess-battery-energy-storage-system",true],["CMMS","term-cmms-computerized-maintenance-management-system",true],["OT-IDS","term-ot-ids-ot-intrusion-detection-system",true],["PIDS","term-pids-perimeter-intrusion-detection-system",true],["PACS","term-pacs-physical-access-control-system",true],["USCG","term-uscg-united-states-coast-guard",true],["OSHA","term-osha-occupational-safety-and-health-administration",true],["HVAC","term-hvac-heating-ventilation-air-conditioning",true],["LMP","term-lmp-locational-marginal-price",true],["POI","term-poi-point-of-interconnection",true],["AGC","term-agc-automatic-generation-control",true],["PPA","term-ppa-power-purchase-agreement",true],["PTC","term-ptc-production-tax-credit",true],["Production Tax Credit","term-ptc-production-tax-credit",false],["REC","term-rec-renewable-energy-certificate",true],["RECs","term-rec-renewable-energy-certificate",true],["Renewable Energy Certificate","term-rec-renewable-energy-certificate",false],["Renewable Energy Certificates","term-rec-renewable-energy-certificate",false],["ATS","term-ats-automatic-transfer-switch",true],["UPS","term-ups-uninterruptible-power-supply",true],["PCS","term-pcs-power-conversion-system",true],["BMS","term-bms-battery-management-system",true],["EMS","term-ems-energy-management-system",true],["HMI","term-hmi-human-machine-interface",true],["PLC","term-plc-programmable-logic-controller",true],["RTU","term-rtu-remote-terminal-unit",true],["IED","term-ied-intelligent-electronic-device",true],["SAR","term-sar-search-and-rescue",true],["SoC","term-soc-state-of-charge",true],["SoH","term-soh-state-of-health",true],["ramp-rate","term-ramp-rate-limit",false],["yaw brake","term-yaw-brake",false],["yaw bearing","term-yaw-bearing",false],["main bearing","term-main-bearing",false],["pitch bearing","term-pitch-bearing",false],["Pitch-to-Feather","term-pitch-to-feather",false],["pitch-to-feather","term-pitch-to-feather",false],["feathering","term-pitch-to-feather",false],["Azimuth","term-azimuth-rotor-azimuth",false],["Rotor & Hub","term-rotor-hub",false],["rotor","term-rotor-hub",false],["Betz Limit","term-betz-limit",false],["Capacity Factor","term-capacity-factor",false],["capacity factor","term-capacity-factor",false],["Wind Shear","term-wind-shear",false],["wind shear","term-wind-shear",false],["Wake Steering","term-wake-steering",false],["wake steering","term-wake-steering",false],["wake deficit","term-wake-effect",false],["wake turbulence","term-wake-effect",false],["wake effect","term-wake-effect",false],["wake shadow","term-wake-effect",false],["Met Mast","term-met-mast-meteorological-mast",false],["met masts","term-met-mast-meteorological-mast",false],["met mast","term-met-mast-meteorological-mast",false],["meteorological masts","term-met-mast-meteorological-mast",false],["LiDAR","term-lidar-light-detection-and-ranging",true],["DFIG","term-dfig-doubly-fed-induction-generator",true],["Direct-Drive","term-direct-drive-generator",false],["direct-drive","term-direct-drive-generator",false],["AC-DC-AC","term-ac-dc-ac-converter",true],["power converter","term-ac-dc-ac-converter",false],["power converters","term-ac-dc-ac-converter",false],["Harmonic Filter","term-harmonic-filter",false],["harmonic filters","term-harmonic-filter",false],["harmonic filter","term-harmonic-filter",false],["IGBT","term-igbt-sic-inverter",true],["Balance of Plant","term-bop-balance-of-plant",false],["BoP","term-bop-balance-of-plant",true],["pad-mount step-up transformer","term-pad-mount-step-up-transformer",false],["step-up transformer","term-pad-mount-step-up-transformer",false],["pad-mount transformer","term-pad-mount-step-up-transformer",false],["STATCOM","term-statcom",true],["Capacitor Bank","term-capacitor-bank",false],["capacitor banks","term-capacitor-bank",false],["Reactive Power","term-reactive-power-mvar",false],["reactive power","term-reactive-power-mvar",false],["MVAr","term-reactive-power-mvar",true],["Transmission Congestion","term-transmission-congestion",false],["transmission congestion","term-transmission-congestion",false],["LVRT","term-hvrt-lvrt-high-low-voltage-ride-through",true],["HVRT","term-hvrt-lvrt-high-low-voltage-ride-through",true],["LFP","term-lfp-lithium-iron-phosphate",true],["Lithium Iron Phosphate","term-lfp-lithium-iron-phosphate",false],["C-Rate","term-c-rate",false],["C-rates","term-c-rate",false],["grid-forming","term-grid-forming-vs-grid-following",false],["grid-following","term-grid-forming-vs-grid-following",false],["Power Plant Controller","term-ppc-power-plant-controller",false],["PPC","term-ppc-power-plant-controller",true],["IEC 61850","term-iec-61850",true],["DNP3","term-dnp3-distributed-network-protocol-3",true],["Modbus","term-modbus-opc",true],["ISA-101","term-isa-101-high-performance-hmi",true],["Condition Monitoring Systems","term-cms-condition-monitoring-system",false],["Condition Monitoring System","term-cms-condition-monitoring-system",false],["CMS","term-cms-condition-monitoring-system",true],["MTBF","term-mtbf-mttr",true],["MTTR","term-mtbf-mttr",true],["Availability","term-availability",false],["bearing spalling","term-bearing-spalling-micropitting",false],["micropitting","term-bearing-spalling-micropitting",false],["ice-throw","term-ice-throw-exclusion-zone",false],["Public Safety Power Shutoff","term-psps-public-safety-power-shutoff",false],["PSPS","term-psps-public-safety-power-shutoff",true],["Lightning Protection Systems","term-lps-lightning-protection-system",false],["Lightning Protection System","term-lps-lightning-protection-system",false],["LPS","term-lps-lightning-protection-system",true],["MPPT","term-mppt-maximum-power-point-tracking",true],["leading-edge erosion","term-leading-edge-erosion",false],["radar-activated aviation lighting","term-radar-activated-aviation-lighting",false],["islanded mode","term-islanded-mode",false],["GEN-001","term-gen-001-backup-diesel-generator",true],["Tip Speed Ratio","term-tip-speed-ratio",false],["tip speed ratio","term-tip-speed-ratio",false]];

  // Sort longest pattern first so multi-word phrases win over short acronyms
  RULES.sort(function (a, b) { return b[0].length - a[0].length; });

  const SKIP_TAGS = new Set(["A", "BUTTON", "CODE", "PRE", "SCRIPT", "STYLE", "SVG", "H1", "H2", "H3", "H4", "H5", "H6", "FIGCAPTION", "TEXTAREA", "INPUT", "SELECT"]);
  const SKIP_CLASSES = ["scada-widget", "concept-widget", "guide-concept-box", "guide-index-grid", "guide-svg-frame", "guide-figure"];

  function shouldSkip(node) {
    let el = node.parentElement;
    while (el && el !== ARTICLE) {
      if (SKIP_TAGS.has(el.tagName)) {
        return true;
      }
      for (let i = 0; i < SKIP_CLASSES.length; i += 1) {
        if (el.classList && el.classList.contains(SKIP_CLASSES[i])) {
          return true;
        }
      }
      el = el.parentElement;
    }
    return false;
  }

  function escRegex(s) {
    return s.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
  }

  function getSectionKey(node) {
    let el = node.parentElement;
    while (el && el.parentElement !== ARTICLE) {
      el = el.parentElement;
    }
    let prev = el;
    while (prev) {
      if (prev.tagName === "H2") {
        return prev.id || prev.textContent.trim();
      }
      prev = prev.previousElementSibling;
    }
    return "__intro__";
  }

  // Collect eligible text nodes before mutating DOM
  const walker = document.createTreeWalker(ARTICLE, NodeFilter.SHOW_TEXT, {
    acceptNode: function (node) {
      if (!node.nodeValue || node.nodeValue.trim().length < 2) {
        return NodeFilter.FILTER_REJECT;
      }
      return shouldSkip(node) ? NodeFilter.FILTER_REJECT : NodeFilter.FILTER_ACCEPT;
    }
  });

  const textNodes = [];
  let cur;
  while ((cur = walker.nextNode())) {
    textNodes.push(cur);
  }

  // Precompile rule regexes with strict non-word boundaries
  const compiled = RULES.map(function (r) {
    const flags = r[2] ? "g" : "gi";
    return {
      re: new RegExp("(^|[^A-Za-z0-9_])(" + escRegex(r[0]) + ")(?![A-Za-z0-9_])", flags),
      slug: r[1]
    };
  });

  const seenPerSection = new Map();

  textNodes.forEach(function (node) {
    const secKey = getSectionKey(node);
    if (!seenPerSection.has(secKey)) {
      seenPerSection.set(secKey, new Set());
    }
    const seen = seenPerSection.get(secKey);
    const text = node.nodeValue;
    const matches = [];

    compiled.forEach(function (rule) {
      if (seen.has(rule.slug)) {
        return;
      }
      rule.re.lastIndex = 0;
      const m = rule.re.exec(text);
      if (m) {
        const start = m.index + m[1].length;
        const end = start + m[2].length;
        // Skip overlaps with already accepted matches
        const overlaps = matches.some(function (x) { return !(end <= x.start || start >= x.end); });
        if (!overlaps) {
          matches.push({ start: start, end: end, slug: rule.slug, text: m[2] });
          seen.add(rule.slug);
        }
      }
    });

    if (matches.length === 0) {
      return;
    }
    matches.sort(function (a, b) { return a.start - b.start; });

    const frag = document.createDocumentFragment();
    let cursor = 0;
    matches.forEach(function (hit) {
      if (hit.start > cursor) {
        frag.appendChild(document.createTextNode(text.slice(cursor, hit.start)));
      }
      const btn = document.createElement("button");
      btn.type = "button";
      btn.className = "gloss-trigger";
      btn.setAttribute("data-gloss-id", hit.slug);
      btn.textContent = hit.text;
      frag.appendChild(btn);
      cursor = hit.end;
    });
    if (cursor < text.length) {
      frag.appendChild(document.createTextNode(text.slice(cursor)));
    }
    node.parentNode.replaceChild(frag, node);
  });

  // Single floating Graphite-Dark popover
  const pop = document.createElement("div");
  pop.className = "gloss-popover";
  pop.setAttribute("role", "dialog");
  pop.setAttribute("aria-label", "Glossary definition");
  pop.hidden = true;
  pop.innerHTML =
    '<div class="gloss-pop-head">' +
      '<div><span class="gloss-pop-cat"></span><div class="gloss-pop-title"></div></div>' +
      '<button type="button" class="gloss-pop-close" aria-label="Close definition">&times;</button>' +
    '</div>' +
    '<p class="gloss-pop-def"></p>' +
    '<a class="gloss-pop-link" href="../glossary.html">View in Glossary &rarr;</a>';
  document.body.appendChild(pop);

  const catEl = pop.querySelector(".gloss-pop-cat");
  const titleEl = pop.querySelector(".gloss-pop-title");
  const defEl = pop.querySelector(".gloss-pop-def");
  const linkEl = pop.querySelector(".gloss-pop-link");
  const closeEl = pop.querySelector(".gloss-pop-close");

  let activeBtn = null;
  let hideTimer = null;
  let pinned = false;

  function cancelHide() {
    if (hideTimer) {
      clearTimeout(hideTimer);
      hideTimer = null;
    }
  }

  function scheduleHide() {
    if (pinned) {
      return;
    }
    cancelHide();
    hideTimer = setTimeout(closePopover, 220);
  }

  function closePopover() {
    cancelHide();
    pop.hidden = true;
    activeBtn = null;
    pinned = false;
  }

  function positionPopover(btn) {
    const rect = btn.getBoundingClientRect();
    const popW = pop.offsetWidth || 340;
    const popH = pop.offsetHeight || 160;
    let left = rect.left + (rect.width / 2) - (popW / 2);
    left = Math.max(12, Math.min(window.innerWidth - popW - 12, left));
    let top = rect.bottom + 8;
    if (top + popH > window.innerHeight - 12) {
      top = Math.max(12, rect.top - popH - 8);
    }
    pop.style.left = Math.round(left) + "px";
    pop.style.top = Math.round(top) + "px";
  }

  function openPopover(btn, shouldPin) {
    const id = btn.getAttribute("data-gloss-id");
    const entry = DEFS[id];
    if (!entry) {
      return;
    }
    cancelHide();
    activeBtn = btn;
    if (shouldPin) {
      pinned = true;
    }
    catEl.textContent = entry.cat;
    titleEl.textContent = entry.term;
    defEl.textContent = entry.def;
    linkEl.href = "../glossary.html#" + entry.id;
    pop.hidden = false;
    positionPopover(btn);
  }

  ARTICLE.addEventListener("click", function (event) {
    const btn = event.target.closest(".gloss-trigger");
    if (btn) {
      event.preventDefault();
      if (activeBtn === btn && !pop.hidden && pinned) {
        closePopover();
      } else {
        openPopover(btn, true);
      }
    }
  });

  ARTICLE.addEventListener("mouseover", function (event) {
    const btn = event.target.closest(".gloss-trigger");
    if (btn && !pinned) {
      openPopover(btn, false);
    }
  });

  ARTICLE.addEventListener("mouseout", function (event) {
    const btn = event.target.closest(".gloss-trigger");
    if (btn) {
      scheduleHide();
    }
  });

  ARTICLE.addEventListener("focusin", function (event) {
    const btn = event.target.closest(".gloss-trigger");
    if (btn && !pinned) {
      openPopover(btn, false);
    }
  });

  pop.addEventListener("mouseenter", cancelHide);
  pop.addEventListener("mouseleave", scheduleHide);
  closeEl.addEventListener("click", closePopover);

  document.addEventListener("click", function (event) {
    if (!pop.hidden && !event.target.closest(".gloss-popover") && !event.target.closest(".gloss-trigger")) {
      closePopover();
    }
  });

  document.addEventListener("keydown", function (event) {
    if (event.key === "Escape" && !pop.hidden) {
      closePopover();
    }
  });

  window.addEventListener("scroll", function () {
    if (!pop.hidden && activeBtn) {
      positionPopover(activeBtn);
    }
  }, { passive: true });
})();
