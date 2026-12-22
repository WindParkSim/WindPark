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
    public const string DispatchConsoleSurfaceId = "dispatch-console";
    public const string FarmExpansionSurfaceId = "farm-expansion";
    public const string FleetPoliciesSurfaceId = "fleet-policies";
    public const string FinancialReportSurfaceId = "financial-report";
    public const string AlertsManagementSurfaceId = "alerts-management";
    public const string CrewStatusSurfaceId = "crew-status";

    public const string ActionSelectWelcomeAlarm = "SELECT_WELCOME_ALARM";
    public const string ActionShowSiteOverviewTab = "SHOW_SITE_OVERVIEW_TAB";
    public const string ActionShowPlantMimicTab = "SHOW_PLANT_MIMIC_TAB";
    public const string ActionShowDispatchTab = "SHOW_DISPATCH_TAB";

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
                        "Welcome to WindPark SCADA. This walkthrough introduces the key components of the console. You can skip or reset walkthroughs anytime in the Settings menu.\n\n" +
                        "As a wind power plant operator, it is your responsibility to keep the power flowing and the blades spinning. Do not expect anyone to hold your hand. You have full agency to take action.\n\n" +
                        "It starts here, in the SCADA ALARMS list. Click any alert to inspect its details, like the sample INFO message selected below. Use the controls beneath the list to acknowledge or silence alerts, and review cleared alerts anytime in the \"Alarms History\" tab.",
                    SecondaryTargetElementName: "WP_ALARMS_LIST",
                    StepActionId: ActionSelectWelcomeAlarm),
                new(
                    TargetElementName: "WP_TOP_BAR",
                    Title: "Control Room Bar, Weather & Plant Status",
                    Body:
                        "Control speed with Pause (Spacebar) and 1X through 100X, which drops automatically to 1X on Warning or Critical alarms. Monitor live wind, weather, and the permanent plant-wide status bar here."),
                new(
                    TargetElementName: "WP_MAP_CARD",
                    Title: "Site Overview Map",
                    Body:
                        "The Site Overview shows the relative position of each wind turbine at your plant. Shaded cones indicate wake patterns, and color-coded markers give you immediate situational awareness. Click any turbine to inspect it.",
                    StepActionId: ActionShowSiteOverviewTab),
                new(
                    TargetElementName: "WP_MAP_CARD",
                    Title: "Plant & Grid Mimic",
                    Body:
                        "A \"mimic\" is a graphical industrial visualization that gives operators a human-friendly way to absorb mountains of information quickly. Use it alongside the Site Overview to build a mental picture of how the plant is operating.",
                    StepActionId: ActionShowPlantMimicTab),
                new(
                    TargetElementName: "WP_TABS_CARD",
                    Title: "Operational Reports & Queues",
                    Body:
                        "Look here for live operational reports that help you gather important details quickly across your fleet, sensors, watchlist, work orders, and alarm history. Double-click any row in a grid to inspect or command individual elements and tasks."),
                new(
                    TargetElementName: "WP_TOP_HELP_BTN",
                    Title: "Help & Operator Handbook",
                    Body:
                        "Anytime you get lost, check the Help system (or press F1) for guidance. Locate detailed subsystem guides, a utility SCADA glossary, and much more."),
                new(
                    TargetElementName: "WP_DETAIL_CARD",
                    Title: "Plant Controls & Dispatch",
                    Body:
                        "Here you will find several important functions. The Dispatch system allows operators to create work orders and command technical teams to handle faults. \"Dispatch\" is every operator's best friend.\n\n" +
                        "Start by exploring some of the screens. Be cautious with that big red button, though. Shutting down the plant can be hard on equipment (and operator nerves).",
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
                    "WP_TDET_KPI_STRIP",
                    "Unit Telemetry & Fleet Navigation",
                    "Check live active power, wind speed, rotor speed, and breaker or PLC status here. Use the Previous and Next arrows in the header to step through your fleet without closing this window."),
                new(
                    "WP_TDET_UNIT_ACTIONS_CARD",
                    "Supervisory Controls & LOTO",
                    "Command Spin-Down / Park, Spin-Up / Run, LOTO ON / OFF, or a remote PLC reboot here. Always park a turbine before applying LOTO, and wait until crews clear the zone before removing it."),
                new(
                    "WP_TDET_TABS",
                    "Power Curve, Subsystems & Unit Sensors",
                    "Use these six tabs to inspect the live power curve, tune pitch and thermal settings, review drivetrain diagnostics, browse this turbine's dedicated Sensors tab, or order OEM upgrades.")
            ]),

        new(
            SurfaceId: BessSwitchyardSurfaceId,
            DisplayName: "BESS & Switchyard Console",
            TargetXamlFile: "BessGridControlWindow.xaml",
            Steps:
            [
                new(
                    "WP_BESS_EMS_CARD",
                    "BESS Arbitrage & Curtailment",
                    "Set Energy Management System (EMS) rules to charge your battery yard during low or negative prices and discharge at peak demand. Configure automatic economic curtailment and megawatt export caps right below."),
                new(
                    "WP_BESS_BLACKSTART_CARD",
                    "Station Auxiliary Bus & Black-Start",
                    "During a grid blackout, keep station controls online with the backup diesel generator or BESS Islanded mode. Once grid power returns and the main breaker closes, use Sequential Ramp-In to restore export smoothly."),
                new(
                    "WP_BESS_SWITCHYARD_CARD",
                    "Switchyard Breakers & Electrical LOTO",
                    "Open or close the 138 kV POI breaker, collector feeders, and BESS breakers here. Engage LOTO on isolated switchyard equipment before dispatching crews for high-voltage work.")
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
                    "WP_EXP_SUBSTATION_CARD",
                    "Substation & BESS Capacity Upgrades",
                    "Upgrade your 138 kV substation to raise grid export limits and unlock mega-class turbines, or expand modular BESS battery racks below for deeper energy arbitrage and backup duration."),
                new(
                    "WP_EXP_MODELS_CARD",
                    "Turbine Construction & Repowering",
                    "Compare turbine models by rated output, hardware capability badges, and sensor counts before building on open pads. Use Repower / Upgrade to replace aging turbines in place."),
                new(
                    "WP_EXP_CREW_CARD",
                    "Plant Workforce Expansion",
                    "Hire additional full-time plant crews as your facility grows so concurrent inspections and repairs stay moving without queuing up.")
            ]),

        new(
            SurfaceId: FleetPoliciesSurfaceId,
            DisplayName: "Fleet Policies & Pitch Manager",
            TargetXamlFile: "GlobalFeatheringWindow.xaml",
            Steps:
            [
                new(
                    "WP_GFEATH_SUPERVISORY_CARD",
                    "Fleet Supervisory Commands",
                    "Issue coordinated fleet actions like Derate 70%, Full 100%, Spin-Down / Park, Restart, or PLC Reboot. Every command previews affected and skipped units before you confirm."),
                new(
                    "WP_GFEATH_POLICIES_CARD",
                    "Thermal, Icing & Compliance Policies",
                    "Manage fleet blade heaters, ice-throw zones, nacelle ventilation, active cooling, wildlife curtailment, and shadow flicker rules from one place."),
                new(
                    "WP_GFEATH_PROFILES_CARD",
                    "Blade Feathering Profiles",
                    "Select, save, and apply fleet blade-pitch profiles to balance maximum energy yield against drivetrain wear, noise, and storm loads.")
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
            ])
    ];

    public static UiWalkthroughDefinition? FindBySurfaceId(string surfaceId) =>
        AllSurfaces.FirstOrDefault(s => string.Equals(s.SurfaceId, surfaceId, StringComparison.OrdinalIgnoreCase));
}
