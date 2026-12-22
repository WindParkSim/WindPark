namespace WindPark.UI.Helpers;

public sealed record UiWalkthroughStep(
    string TargetElementName,
    string Title,
    string Body);

public sealed record UiWalkthroughDefinition(
    string SurfaceId,
    string DisplayName,
    string TargetXamlFile,
    IReadOnlyList<UiWalkthroughStep> Steps);

/// <summary>
/// Canonical catalog of streamlined default "short" interactive spotlight UI walkthroughs
/// for the main SCADA console (5 steps) and all 8 operational sub-panels (2-3 steps each)
/// (BL-077 / BL-082). Written strictly in WindPark's Instructional voice (zero em-dashes,
/// IEEE plant naming, zero Chaos internal leakage).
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

    public static IReadOnlyList<UiWalkthroughDefinition> AllSurfaces { get; } =
    [
        new(
            SurfaceId: MainConsoleSurfaceId,
            DisplayName: "Main SCADA Control Console",
            TargetXamlFile: "MainWindow.xaml",
            Steps:
            [
                new(
                    "WP_TOP_BAR",
                    "Control Room Bar, Weather & Plant Status",
                    "Control speed with Pause (Spacebar) and 1X through 100X, which drops automatically to 1X on Warning or Critical alarms. Monitor live wind, weather, and the permanent plant-wide status bar here, or press ? for Help."),
                new(
                    "WP_ALARMS_PANEL",
                    "SCADA Alarms Annunciator",
                    "Live sensor faults, weather hazards, and dispatch updates appear here as they happen. Click any bold unread alarm to inspect details or acknowledge it."),
                new(
                    "WP_MAP_CARD",
                    "Site Map, One-Line & Market Forecast",
                    "Switch between the live Site Overview map, the electrical Plant One-Line diagram, and the 24-Hour Market Forecast. Click any turbine on the map to inspect it, or use the forecast to plan around wind and prices."),
                new(
                    "WP_TABS_CARD",
                    "Fleet Matrix, Sensors & Work Orders",
                    "Monitor every turbine, individual sensor, pinned Watchlist tag, and active crew Work Order across these tabs. Double-click any row to jump straight into its detail console."),
                new(
                    "WP_PLANT_STATS_CARD",
                    "Operations Overview, Cash & Storage",
                    "Compare live Generation, Grid Demand, Cash Balance, and wholesale prices here. Click Cash Balance for the Financial Ledger, or scroll this right rail for Turbine Details, Dispatch, and Switchyard controls.")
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
