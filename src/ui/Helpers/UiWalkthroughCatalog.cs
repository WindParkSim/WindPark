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
/// Canonical catalog of interactive spotlight UI walkthroughs for the main SCADA console
/// and all 8 major operational sub-panels (BL-077).
/// Written strictly in WindPark's Instructional voice (zero em-dashes, IEEE plant naming,
/// zero Chaos internal leakage).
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
                    "WP_TOP_CONTROLS",
                    "Control Room Clock & Speed",
                    "Use Pause (Spacebar) and the 1X through 100X buttons to control simulation speed. High speeds automatically drop back to 1X whenever a Warning or Critical alarm arrives, giving you time to inspect the situation."),
                new(
                    "WP_TOP_KPI_CASH",
                    "Plant Cash Balance & Financial Ledger",
                    "Track your live operating funds here. Click the cash badge at any time to open the Financial Report, review electricity revenue against maintenance and capital costs, and spot lost generation."),
                new(
                    "WP_ALARMS_PANEL",
                    "SCADA Alarms Annunciator",
                    "Supervisory Control and Data Acquisition (SCADA) alarms appear here as sensors detect faults, weather hazards, or dispatch updates. Unread alarms stay bold until you click them to inspect details or acknowledge them."),
                new(
                    "WP_MAP_CARD",
                    "Site Overview, One-Line & Market Forecast",
                    "Switch between the live Site Overview map (wind vectors and wake cones), the electrical Plant One-Line mimic diagram, and the 24-Hour Grid Market Forecast to time maintenance around low wholesale prices."),
                new(
                    "WP_TABS_CARD",
                    "Fleet Matrix, Sensors, Watchlist & Work Orders",
                    "Inspect every turbine in the Fleet Matrix, monitor thousands of individual sensors, pin key readings to your Watchlist, and track active crew Work Orders. Double-click any row to open its full detail console."),
                new(
                    "WP_PLANT_STATS_CARD",
                    "Plant-Wide Operations Overview",
                    "Compare live plant Generation against Grid Demand and wholesale Locational Marginal Pricing (LMP). This summary card also tracks fleet availability, storage charge, weather conditions, and main switchyard breakers."),
                new(
                    "WP_WO_DISPATCH_CARD",
                    "Crew Dispatch, LOTO & Emergency Response",
                    "Open the Dispatch Console to assign plant field crews, specialist contractors, or 911 emergency responders. Hazardous electrical and mechanical repairs require Lock-Out / Tag-Out (LOTO) safety isolation before crews enter the work zone."),
                new(
                    "WP_SYS_GRID_BESS_CARD",
                    "BESS Storage & Quick-Start Next Steps",
                    "Control your Battery Energy Storage System (BESS) modes or open BESS & Switchyard for breakers and arbitrage rules. To get comfortable on your first shift, try clicking any turbine on the map, opening the 24-hour Market Forecast, or exploring Fleet Policies & Pitch.")
            ]),

        new(
            SurfaceId: TurbineDetailSurfaceId,
            DisplayName: "Turbine Detail Console",
            TargetXamlFile: "TurbineDetailWindow.xaml",
            Steps:
            [
                new(
                    "WP_TDET_KPI_STRIP",
                    "Live Unit Telemetry & Fleet Navigation",
                    "Review live active power, reactive power, wind speed, rotor speed, and unit health in one strip. Use the Previous and Next arrows in the header to step across your turbine fleet without closing this console."),
                new(
                    "WP_TDET_UNIT_ACTIONS_CARD",
                    "Supervisory Controls & LOTO Interlocks",
                    "Command Spin-Down / Park, Spin-Up / Run, LOTO ON / LOTO OFF, or a remote Programmable Logic Controller (PLC) reboot here. Always bring a turbine to a safe stop before applying LOTO, and wait until crews clear the zone before removing it."),
                new(
                    "WP_TDET_CURVE_CARD",
                    "Live OEM Power Curve & Capabilities",
                    "Compare this turbine's actual output against its manufacturer power curve and installed hardware capabilities. Different turbine models support different features such as Power Boost, High-Wind Ride-Through, or active cooling."),
                new(
                    "WP_TDET_TABS",
                    "Six-Tab Turbine Subsystems & Sensors",
                    "Use these six tabs to tune flexible power ratings and pitch modes, manage thermal and yaw controls, inspect Condition Monitoring System (CMS) drivetrain diagnostics, browse this unit's dedicated Sensors tab, or order OEM retrofits.")
            ]),

        new(
            SurfaceId: BessSwitchyardSurfaceId,
            DisplayName: "BESS & Switchyard Console",
            TargetXamlFile: "BessGridControlWindow.xaml",
            Steps:
            [
                new(
                    "WP_BESS_EMS_CARD",
                    "BESS Arbitrage & Energy Management",
                    "Configure automatic Energy Management System (EMS) rules to charge your Battery Energy Storage System when wholesale prices are low or negative, and discharge during high-price peak demand while preserving a reserve charge floor."),
                new(
                    "WP_BESS_CURTAILMENT_CARD",
                    "Economic Curtailment & POI Export Cap",
                    "Set an automatic price floor to curtail generation during negative wholesale pricing, or apply a manual megawatt export cap at the 138 kV Point of Interconnection (POI)."),
                new(
                    "WP_BESS_BLACKSTART_CARD",
                    "Station Auxiliary Bus & Black-Start",
                    "If the utility grid suffers a blackout, keep station controls alive using the Emergency Backup Diesel Generator or BESS Islanded mode. Once grid power returns and the main breaker closes, use Sequential Ramp-In to restore export smoothly."),
                new(
                    "WP_BESS_SWITCHYARD_CARD",
                    "Dynamic Switchyard & Electrical LOTO",
                    "Open or close the 138 kV POI breaker, medium-voltage collector feeders, and BESS yard breakers here. Electrical LOTO locks must be engaged on isolated switchyard assets before crews perform high-voltage maintenance."),
                new(
                    "WP_BESS_CONTROLLERS_CARD",
                    "Balance-of-Plant Controllers & Sensors",
                    "Inspect the tracked PLCs, Remote Terminal Units (RTUs), and Intelligent Electronic Devices (IEDs) supervising your substation, feeders, and battery racks. Click Sensors on any row to jump directly to its live telemetry.")
            ]),

        new(
            SurfaceId: DispatchConsoleSurfaceId,
            DisplayName: "Dispatch & CMMS Ticketing",
            TargetXamlFile: "DispatchOrderWindow.xaml",
            Steps:
            [
                new(
                    "WP_DISP_TIER_CARD",
                    "Step 1: Four-Tier Target Scope",
                    "Choose the exact scope for your Computerized Maintenance Management System (CMMS) ticket: Plant-Wide sweep, Asset or Location, a specific Tracked OT Controller, or an individual Physical Sensor."),
                new(
                    "WP_DISP_RES_CARD",
                    "Step 2: Qualified Responder Team",
                    "Select On-Site Plant Field Crews for routine and mechanical maintenance, Specialist Contractors for heavy or specialized jobs, or Emergency Services (911) when an active fire, medical, or security emergency occurs."),
                new(
                    "WP_DISP_ORDER_CARD",
                    "Step 3: Job Action & Work Template",
                    "Filter by standardized CMMS job action (Inspect, Test, Calibrate, Service, Repair, Overhaul) and choose the matching work template. Check whether the job requires LOTO isolation or heavy lift equipment before dispatching."),
                new(
                    "WP_DISP_PRI_CARD",
                    "Step 4: Response Priority & Scheduling",
                    "Balance cost against response speed. Scheduled future windows reduce cost for non-urgent maintenance, Normal dispatches roll out promptly, and Emergency priority mobilizes immediately when downtime is expensive.")
            ]),

        new(
            SurfaceId: FarmExpansionSurfaceId,
            DisplayName: "Construction & Expansion Console",
            TargetXamlFile: "FarmExpansionWindow.xaml",
            Steps:
            [
                new(
                    "WP_EXP_SUBSTATION_CARD",
                    "Substation Capacity & Tier Upgrades",
                    "Upgrade your main 138 kV substation to raise maximum grid export limits, support larger collector feeder layouts, and unlock Tier-4 mega-class wind turbines."),
                new(
                    "WP_BESS_EXPANSION_CARD",
                    "Modular BESS Rack Expansion",
                    "Add new containerized battery storage blocks to expand plant energy arbitrage capacity and back-up duration. Multi-rack additions require safe discharge and electrical isolation before tie-in."),
                new(
                    "WP_EXP_MODELS_CARD",
                    "Turbine Construction & Repowering",
                    "Compare utility turbine models by rated megawatts, hardware capability badges, and sensor counts before ordering a new pad build, or click Repower / Upgrade to replace an aging turbine in place."),
                new(
                    "WP_EXP_CREW_CARD",
                    "Plant Workforce Expansion",
                    "Hire additional full-time plant field crews as your wind power plant grows so concurrent inspections and repairs do not back up in the dispatch queue.")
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
                    "Issue coordinated fleet-wide commands such as Derate 70%, Full 100%, Spin-Down / Park, Restart, or PLC Reboot. Every bulk command previews exact affected and skipped units before you confirm."),
                new(
                    "WP_GFEATH_POLICIES_CARD",
                    "Thermal, Icing & Compliance Policies",
                    "Manage fleet-wide blade heaters, ice-throw exclusion zones, nacelle ventilation (Fresh Air vs. Smoke/Dust Recirculation), active cooling modes, wildlife smart curtailment, and shadow flicker curtailment from one panel."),
                new(
                    "WP_GFEATH_PROFILES_CARD",
                    "Custom Blade Feathering Profiles",
                    "Select, save, and apply fleet blade-pitch profiles to balance peak energy yield against drivetrain wear, acoustic noise, and storm loading.")
            ]),

        new(
            SurfaceId: FinancialReportSurfaceId,
            DisplayName: "Financial Report & P&L Ledger",
            TargetXamlFile: "FinancialReportWindow.xaml",
            Steps:
            [
                new(
                    "WP_FIN_KPI_STRIP",
                    "Cumulative Financial Summary",
                    "Review total electricity revenue, operating payroll, maintenance spend, capital outlays, regulatory penalties, and overall net profit at a glance."),
                new(
                    "WP_FIN_LOSTMWH_CARD",
                    "Lost Generation Attribution",
                    "See exactly where missed megawatt-hours went: low wind, grid or economic curtailment, equipment faults, or maintenance LOTO downtime. Use this breakdown to prioritize repairs and upgrades."),
                new(
                    "WP_FIN_LEDGER_GRID",
                    "Daily Settlement Ledger",
                    "Inspect day-by-day energy exports, grid imports, revenue, and expenses to evaluate how weather shifts and market prices affect plant profitability.")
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
                    "Review every built-in manufacturer alert threshold alongside your own custom USR-* alert rules. Eligible non-critical OEM alerts can be silenced here while keeping core safety alarms active."),
                new(
                    "WP_ALRMGMT_EDIT_CARD",
                    "Alert Threshold & Rule Editor",
                    "Customize operator thresholds, comparison operators, alarm severity, and Watchlist alerts to catch subtle temperature, vibration, or oil-debris trends early.")
            ]),

        new(
            SurfaceId: CrewStatusSurfaceId,
            DisplayName: "Crew Resource Status Report",
            TargetXamlFile: "CrewResourceStatusWindow.xaml",
            Steps:
            [
                new(
                    "WP_CREW_HEADER_CARD",
                    "Crew Stamina, Shifts & Assignments",
                    "Monitor live stamina, operational readiness, and active assignments across plant crews, specialist contractors, and mutual-aid emergency responders. Exhausted crews face rising task-failure and equipment-damage risk."),
                new(
                    "WP_CREW_HIRE_BTN",
                    "Workforce Hiring & Rest Management",
                    "Hire or dismiss plant field crews and order mandatory 24-hour crew rest periods so technicians stay well-rested ahead of major maintenance campaigns or incoming storms.")
            ])
    ];

    public static UiWalkthroughDefinition? FindBySurfaceId(string surfaceId) =>
        AllSurfaces.FirstOrDefault(s => string.Equals(s.SurfaceId, surfaceId, StringComparison.OrdinalIgnoreCase));
}
