using WindPark.Contracts.Common;

namespace WindPark.UI.Helpers;

public sealed record UiWalkthroughStep(
    string TargetElementName,
    string Title,
    string Body,
    string? SecondaryTargetElementName = null,
    string? StepActionId = null);

public sealed record UiWalkthroughDefinition(
    string SurfaceId,
    string DisplayName,
    string TargetXamlFile,
    IReadOnlyList<UiWalkthroughStep> Steps);

/// <summary>
/// Canonical catalog of interactive spotlight UI walkthroughs for the main SCADA console (7 steps)
/// and all 8 operational sub-panels (2-3 steps each) (BL-077 / BL-082). Written strictly in
/// WindPark's Instructional voice (zero em-dashes, IEEE plant naming, zero Chaos internal leakage).
/// </summary>
public static class UiWalkthroughCatalog
{
    public const string MainConsoleSurfaceId = "main-console";
    public const string TurbineDetailSurfaceId = "turbine-detail";
    public const string BessSwitchyardSurfaceId = "bess-switchyard";
    public const string BessControlsSurfaceId = "bess-controls";
    public const string DispatchConsoleSurfaceId = "dispatch-console";
    public const string FarmExpansionSurfaceId = "farm-expansion";
    public const string FleetAutomationSurfaceId = "fleet-automation";
    public const string PlantPoliciesSurfaceId = "plant-policies";
    public const string FinancialReportSurfaceId = "financial-report";
    public const string AlertsManagementSurfaceId = "alerts-management";
    public const string CrewStatusSurfaceId = "crew-status";
    public const string SensorDetailSurfaceId = "sensor-detail";
    public const string OtControllerDetailSurfaceId = "ot-controller-detail";

    public const string ActionSelectWelcomeAlarm = "SELECT_WELCOME_ALARM";
    public const string ActionShowSiteOverviewTab = "SHOW_SITE_OVERVIEW_TAB";
    public const string ActionShowPlantMimicTab = "SHOW_PLANT_MIMIC_TAB";
    public const string ActionShowDispatchTab = "SHOW_DISPATCH_TAB";
    public const string ActionShowPlantPoliciesGridTab = "SHOW_PPOL_GRID_TAB";
    public const string ActionShowPlantPoliciesSiteTab = "SHOW_PPOL_SITE_TAB";
    public const string ActionShowBessChargeControlTab = "SHOW_BESS_CHARGE_CONTROL_TAB";
    public const string ActionShowBessThermalTab = "SHOW_BESS_THERMAL_TAB";
    public const string ActionShowBessControllersTab = "SHOW_BESS_CONTROLLERS_TAB";
    public const string ActionShowFleetAutoProgramsTab = "SHOW_FAUTO_PROGRAMS_TAB";
    public const string ActionShowFleetAutoAuxTab = "SHOW_FAUTO_AUX_TAB";
    public const string ActionShowFleetAutoStatusTab = "SHOW_FAUTO_STATUS_TAB";
    public const string ActionShowFleetAutoHistoryTab = "SHOW_FAUTO_HISTORY_TAB";

    public const string WelcomeAlarmEventId = "scada-welcome-online";
    public const string WelcomeAlarmCode = "SCADA-100";
    public const string WelcomeAlarmSummary = "Welcome to WindPark SCADA. All systems online.";

    /// <summary>
    /// Creates the special-case first-start / --clean-start informational SCADA alarm
    /// used as a live example during Step 1 of the Main Console walkthrough.
    /// </summary>
    public static EventEnvelope CreateStartupWelcomeAlarm(long tick = 0) => new(
        EventId: WelcomeAlarmEventId,
        Tick: Math.Max(0, tick),
        SourceEngine: EngineId.PLANT_BESS_GRID,
        TargetEntityId: null,
        EventType: "SCADA_SYSTEM_ONLINE",
        Severity: AlarmSeverity.INFO,
        Visibility: EventVisibility.PLAYER_SCADA,
        AlarmCode: WelcomeAlarmCode,
        Summary: WelcomeAlarmSummary,
        Metadata: new Dictionary<string, string>
        {
            ["sensorSource"] = "SCADA Control Room Console"
        });

    public static IReadOnlyList<UiWalkthroughDefinition> AllSurfaces { get; } =
    [
        new(
            SurfaceId: MainConsoleSurfaceId,
            DisplayName: "Main SCADA Control Console",
            TargetXamlFile: "MainWindow.xaml",
            Steps:
            [
                new(
                    TargetElementName: "WP_ALARMS_PANEL",
                    Title: "Welcome to WindPark SCADA",
                    Body:
                        "Welcome to WindPark SCADA. This walkthrough introduces the key components of the console. You can skip or reset walkthroughs anytime in Settings.\n\n" +
                        "As a wind power plant operator, you keep power flowing and equipment safe. No one holds your hand here.\n\n" +
                        "It starts in the SCADA Alerts Browser. Use the CRIT, WARN, ADV, and LOTO chips to filter alerts, click any row to expand details and links (like SCADA-100 below), check MESSAGES for field updates, view shelved items in HISTORY, and use Silence Horn or Shelve Visible.",
                    StepActionId: ActionSelectWelcomeAlarm),
                new(
                    TargetElementName: "WP_TOP_HEADER_BAND",
                    Title: "Control Room Bar, Weather & Plant Status",
                    Body:
                        "Control speed with Pause (Spacebar) and 1X through 100X, which drops automatically to 1X on Warning or Critical alarms. Monitor live wind, weather, and the permanent plant-wide status bar here."),
                new(
                    TargetElementName: "WP_MAP_CARD",
                    Title: "Site Overview Map",
                    Body:
                        "The Site Overview shows each turbine's position, wake cones, blade yaw planes, and <LOTO> or fault markers. Toggle the translucent WIND 24H sparkline with Wind Spark, or click Historian... to open the 30-day Wind Historian. Click any turbine to inspect it.",
                    StepActionId: ActionShowSiteOverviewTab),
                new(
                    TargetElementName: "WP_MAP_CARD",
                    Title: "Plant & Grid Mimic",
                    Body:
                        "A \"mimic\" is a graphical industrial visualization that gives operators a human-friendly way to absorb mountains of information quickly. Use it alongside the Site Overview to build a mental picture of how the plant is operating.",
                    StepActionId: ActionShowPlantMimicTab),
                new(
                    TargetElementName: "WP_TABS_CARD",
                    Title: "Reports Summary & Details",
                    Body:
                        "Review compact live summaries across Turbine, Sensors, WOs, Insp, and Log tabs. Toggle Eye watch pins, open links directly, configure Sensors default view with the gear icon, or click Expand... for the full standalone 5-tab Reports Detail window."),
                new(
                    TargetElementName: "WP_TOP_HELP_MENU",
                    Title: "Help & Operator Handbook",
                    Body:
                        "Anytime you get lost, open the Help menu (or press F1) for guidance. Locate detailed subsystem guides, a utility SCADA glossary, and replay walkthroughs on demand."),
                new(
                    TargetElementName: "WP_DETAIL_CARD",
                    Title: "Plant Controls & Dispatch",
                    Body:
                        "The right rail tracks Plant-Wide Operations, your Selected Unit Summary, Switchyard & Auxiliary Power, and Buildings & Assets (Construction...). Below sits the pinned Dispatch & Crews deck to create work orders and call 911.\n\n" +
                        "Start by exploring these screens. Be cautious with PLANT EMERGENCY at the top right, as shutting down the plant is hard on equipment and operator nerves.",
                    SecondaryTargetElementName: "WP_WO_DISPATCH_BTN",
                    StepActionId: ActionShowDispatchTab)
            ]),

        new(
            SurfaceId: TurbineDetailSurfaceId,
            DisplayName: "Turbine Detail Console",
            TargetXamlFile: "TurbineDetailWindow.xaml",
            Steps:
            [
                new(
                    "WP_TDET_STATUS_RAIL",
                    "Status Readout & Unit Annunciator",
                    "Check live run mode, RPM, wind speed, yaw, pitch, active power, and the 22-lamp IEC 60073 Unit Annunciator in the pinned right rail. Hold Lamp Test to check all lamps; use Previous and Next in the header to step through turbines."),
                new(
                    "WP_TDET_UNIT_ACTIONS_CARD",
                    "Supervisory Controls, LOTO & Remote Control",
                    "Command Spin-Down / Park, Spin-Up / Run, LOTO ON / OFF, or PLC reboot here. Use REMOTE CONTROL for Remote / Fleet vs Local (blue REMOTE hatches lock program controls; Texas starts in Remote). Click Running Program to open Fleet Automation settings."),
                new(
                    "WP_TDET_TABS",
                    "Nine Subsystem & Diagnostic Tabs",
                    "Use Overview, Switching, Dynamics, Position, ECS, Drivetrain & Bearings, Controllers (with Sensors links), Maintenance, and Alarms to inspect the 2D mimic, one-line, power curve, yaw/pitch gauges, CMS health, and unit alerts.")
            ]),

        new(
            SurfaceId: BessSwitchyardSurfaceId,
            DisplayName: "Switchyard & Auxiliary Power Console",
            TargetXamlFile: "BessGridControlWindow.xaml",
            Steps:
            [
                new(
                    "WP_BESS_ONELINE_CARD",
                    "Switchyard & Auxiliary One-Line Diagram",
                    "Monitor energized grid, BESS, UPS, and backup diesel paths at a glance. Click any breaker node or the FEEDERS summary block to jump straight to its controls below."),
                new(
                    "WP_BESS_BLACKSTART_CARD",
                    "ATS Transfer Mode & Sequential Ramp-In",
                    "Leave ATS-001 in AUTO for automatic outage survival, or switch to a manual feed while recovering. Once grid power returns, use Sequential Ramp-In to restore plant export smoothly."),
                new(
                    "WP_BESS_SWITCHYARD_CARD",
                    "Breakers, Control-Power Lamps, 3-Mode Units & LOTO",
                    "Each LED lamp confirms sensor-verified closing coil power before a breaker can close. Use the 3-mode selector on UPS-001 and GEN-001, open breakers before engaging LOTO, and click Sensors on any row to inspect its controller readings.")
            ]),

        new(
            SurfaceId: BessControlsSurfaceId,
            DisplayName: "BESS Energy Storage Console",
            TargetXamlFile: "BessControlsWindow.xaml",
            Steps:
            [
                new(
                    "WP_BESS_EMS_CARD",
                    "PCS Mode & Arbitrage Rules",
                    "Choose Auto to run your arbitrage rules or wind-surplus capture. Set charge source priority, upper and lower SoC band, and spot price triggers ($6 charge / $70 discharge default), then click Update Rules.",
                    StepActionId: ActionShowBessChargeControlTab),
                new(
                    "WP_BESS_THERMAL_MGMT_CARD",
                    "Thermal Loop, Heating & Rate Limits",
                    "Thermal Management defaults enabled on Auto and Manual modes. Set Charge and Discharge caps, the pause ceiling, and Thermal Loop Mode (Maximum, Auto / Run, or Idle / Off) for active cooling and winter heating.",
                    StepActionId: ActionShowBessThermalTab),
                new(
                    "WP_BESS_RACKS_CARD",
                    "Master BMS, Charge ATS & LFP Racks",
                    "Check the Master BMS row to verify the active internal charge source and live round-trip efficiency. Review each commissioned rack below and click Sensors on any controller or rack to inspect its instrumentation.",
                    StepActionId: ActionShowBessControllersTab)
            ]),

        new(
            SurfaceId: DispatchConsoleSurfaceId,
            DisplayName: "Dispatch & CMMS Ticketing",
            TargetXamlFile: "Controls/WorkTicketView.xaml",
            Steps:
            [
                new(
                    "WP_DISP_TIER_CARD",
                    "Project Scope Breadcrumb",
                    "Pick PLANT, LOC (buildings, bays, gates), UNIT (turbines, substation, BESS), CTRLS, or SENSR directly in the header. Note that 911 / USCG requires a specific LOC or UNIT location."),
                new(
                    "WP_DISP_ORDER_CARD",
                    "Work Order Template & Action Filter",
                    "Filter work orders right inside the Work Order Template panel by action (Inspect, Test & Calibrate, Service, Overhaul, Security) or 911 agency (Police, Fire, EMS, SAR), then review cost, timing, and linked tickets."),
                new(
                    "WP_DISP_PRI_CARD",
                    "Details, Priority & Notes",
                    "Choose Team, pin a Plant Crew or leave Auto Assigned, set Scheduled, Normal, or Immediate priority, verify the Safety LOTO gate and Due Date, and log Operator Notes anytime.")
            ]),

        new(
            SurfaceId: FarmExpansionSurfaceId,
            DisplayName: "Construction & Expansion Console",
            TargetXamlFile: "FarmExpansionWindow.xaml",
            Steps:
            [
                new(
                    "WP_EXP_KPI_STRIP",
                    "Capital Budget & Expansion Readiness",
                    "Track available capital cash, Substation Tier and export ceiling, open expansion pads, and active parallel construction projects at a glance."),
                new(
                    "WP_EXP_TAB_BAR",
                    "Unified System Overview Tabs",
                    "Switch across Turbines Matrix, BESS, Substation, Workforce, Plant & Access, Admin HQ, and Active Projects without shifting window dimensions."),
                new(
                    "WP_EXP_NEW_PROJECT_BTN",
                    "New Project Walkthrough & Catalog",
                    "Launch the 3-step New Project Walkthrough or click any retrofit pin, column header, or upgrade card to configure targets and issue a Planned Window work ticket.")
            ]),

        new(
            SurfaceId: FleetAutomationSurfaceId,
            DisplayName: "Fleet Automation & Aux Systems",
            TargetXamlFile: "FleetAutomationWindow.xaml",
            Steps:
            [
                new(
                    "WP_FAUTO_PROGRAMS_LIST",
                    "Priority Programs: Wind, Schedule & Default",
                    "Configure fleet-wide automation in fixed priority order: Wind first, Schedule second with a midnight-centered draggable 24-hour bar (showing shaded automatic onshore shadow flicker bands), and Default last.",
                    StepActionId: ActionShowFleetAutoProgramsTab),
                new(
                    "WP_FAUTO_AUX_PANEL",
                    "Fleet Auxiliary Systems",
                    "Manage fleet-wide blade anti-ice heaters, nacelle HVAC intake dampers, and active chillers for all Remote / Fleet turbines using capability-gated Remote control.",
                    StepActionId: ActionShowFleetAutoAuxTab),
                new(
                    "WP_FAUTO_STATUS_GRID",
                    "Fleet Status & Commandability",
                    "Review which turbines follow Remote / Fleet or Local mode, filter Exceptions or Local units, and spot hardware or LOTO states that block remote commands. Double-click any row to open that unit or return eligible units to Remote.",
                    StepActionId: ActionShowFleetAutoStatusTab),
                new(
                    "WP_FAUTO_HISTORY_GRID",
                    "Program & Control Mode History",
                    "Audit program activations, enable or disable toggles, setpoint edits, auxiliary system changes, and unit Remote/Local transitions newest first.",
                    StepActionId: ActionShowFleetAutoHistoryTab)
            ]),

        new(
            SurfaceId: PlantPoliciesSurfaceId,
            DisplayName: "Plant Policies & Site Compliance",
            TargetXamlFile: "PlantPoliciesWindow.xaml",
            Steps:
            [
                new(
                    "WP_PPOL_GRID_PANEL",
                    "Grid & Export Policies",
                    "Configure the Manual POI Export Cap and Economic Curtailment price floor for the plant interconnection (SUB-001) while reviewing live wind generation, demand, BESS headroom, and curtailment impacts.",
                    StepActionId: ActionShowPlantPoliciesGridTab),
                new(
                    "WP_PPOL_SITE_PANEL",
                    "Site Safety & Wildlife Policies",
                    "Control the site-wide Ice-Throw Exclusion Zone, discrete Avian Radar Auto-Curtailment, and Bat Corridor Smart Curtailment. Automatic onshore Shadow Flicker service status is shown read-only below.",
                    StepActionId: ActionShowPlantPoliciesSiteTab)
            ]),

        new(
            SurfaceId: FinancialReportSurfaceId,
            DisplayName: "Financial Report & P&L Ledger",
            TargetXamlFile: "FinancialReportWindow.xaml",
            Steps:
            [
                new(
                    "WP_FIN_KPI_STRIP",
                    "Plant Profit & Loss Summary",
                    "Review cumulative electricity revenue, payroll, maintenance spend, capital outlays, penalties, and net profit at a glance, with day-by-day settlements listed in the ledger below."),
                new(
                    "WP_FIN_LOSTMWH_CARD",
                    "Lost Generation Attribution",
                    "See where missed megawatt-hours went across low wind, curtailment, faults, and maintenance downtime so you know which repairs and upgrades pay back fastest.")
            ]),

        new(
            SurfaceId: AlertsManagementSurfaceId,
            DisplayName: "Alerts Management Console",
            TargetXamlFile: "AlertsManagementWindow.xaml",
            Steps:
            [
                new(
                    "WP_ALRMGMT_GRID",
                    "OEM & Custom Sensor Alert Rules",
                    "Review manufacturer sensor alert thresholds alongside your custom USR-* rules. Eligible non-critical OEM alerts can be silenced here while core safety alarms stay protected."),
                new(
                    "WP_ALRMGMT_EDIT_CARD",
                    "Threshold & Watchlist Rule Editor",
                    "Customize thresholds, operators, severity, and Watchlist alerts to catch subtle temperature, vibration, or oil-debris trends early.")
            ]),

        new(
            SurfaceId: CrewStatusSurfaceId,
            DisplayName: "Crew Resource Status Report",
            TargetXamlFile: "CrewResourceStatusWindow.xaml",
            Steps:
            [
                new(
                    "WP_CREW_HEADER_CARD",
                    "Readiness, 7-Day Crew Load & Compliance",
                    "Track plant crew readiness, rolling 7-day active workload, active dispatches, and your 30-day 911 and OSHA citation and Fines Total record at a glance."),
                new(
                    "WP_CREW_HIRE_BTN",
                    "Hiring, Quick Work Orders & Crew Details",
                    "Hire or dismiss plant crews here, single-click any WO tag in the tabs below to open that work order, or double-click any row to rename plant crews, review spend, order 24-hour rest, and inspect job history.")
            ]),

        new(
            SurfaceId: SensorDetailSurfaceId,
            DisplayName: "Sensor Diagnostics & Telemetry",
            TargetXamlFile: "SensorDetailWindow.xaml",
            Steps:
            [
                new(
                    "WP_SENSDET_BREADCRUMB",
                    "OT Hierarchy Breadcrumb",
                    "Follow the sensor back to its parent asset/location or Tier-3 PLC/RTU/IED controller. Clicking opens the linked console side-by-side while keeping this sensor window open."),
                new(
                    "WP_SENSDET_CADENCE_STRIP",
                    "64-Point History & Overlays",
                    "Pick a sampling interval from 1m through 4h, toggle Factory Bands, OEM Alerts, and USR Rules, or switch Y-axis scaling. Hover across the chart to inspect both the sample value and exact cursor Y-value."),
                new(
                    "WP_SENSDET_RESET_HIST_BTN",
                    "Reset History & Field Dispatch",
                    "Use Reset History to clear the 64-point buffer and recalculate statistics from the next reading. Launch Inspect, Test, or Service work orders directly from the footer buttons.")
            ]),

        new(
            SurfaceId: OtControllerDetailSurfaceId,
            DisplayName: "OT Controller Diagnostics & Controls",
            TargetXamlFile: "OtControllerDetailWindow.xaml",
            Steps:
            [
                new(
                    "WP_OTCDET_BREADCRUMB",
                    "OT Hierarchy Breadcrumb",
                    "Navigate from this Tier-3 controller back to the OT Controllers overview or its Tier-2 host asset while keeping diagnostics open."),
                new(
                    "WP_OTCDET_CTRL_CARD",
                    "Device-Specific Controls",
                    "Run Watchdog Reset / Reboot or device-class controls such as PLC Self-Test, RTU Force Poll, IED ANSI 86 Reset, PIDS Zone Bypass, PACS Lockdown, or OT-IDS Segment Isolation."),
                new(
                    "WP_OTCDET_INSPECT_BTN",
                    "Tier-3 Field Work Orders",
                    "Dispatch visual Inspect, bench Test, or hardware Service work orders targeted directly at this controller module.")
            ])
    ];

    public static UiWalkthroughDefinition? FindBySurfaceId(string surfaceId) =>
        AllSurfaces.FirstOrDefault(s => string.Equals(s.SurfaceId, surfaceId, StringComparison.OrdinalIgnoreCase));
}
