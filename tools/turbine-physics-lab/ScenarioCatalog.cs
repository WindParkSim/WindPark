namespace WindPark.TurbinePhysicsLab;

public static class ScenarioCatalog
{
    public static IReadOnlyList<LabScenario> All { get; } =
    [
        new(
            ScenarioId: "stop-nominal-11mps",
            DisplayName: "1. Normal Stop (11 m/s Steady)",
            Description: "Rated-speed normal park command in constant 11 m/s wind. Verifies feather-before-deceleration causality and low-energy brake latching.",
            DurationSec: 300.0,
            InitialMode: LabInitialMode.GeneratingSteady,
            InitialWindMps: 11.0,
            AmbientTempC: 18.0,
            AirDensityKgM3: 1.225,
            BladeIcePct: 0.0,
            BrakePadWearPct: 10.0,
            PitchReservePct: 100.0,
            PitchBearingWearPct: 5.0,
            YawErrorDeg: 0.0,
            WindTimeline: [new(0.0, 11.0)],
            Commands: [new(15.0, LabCommandKind.NormalPark, "Normal Park")],
            PrimaryMetricNote: "Pitch slews past zero-torque angle before RPM drops sharply; minimal brake heat/wear."),

        new(
            ScenarioId: "stop-highwind-22mps",
            DisplayName: "2. Normal Stop (22 m/s High Wind)",
            Description: "Full-power normal stop in 22 m/s gale wind. High aerodynamic load resists initial deceleration and demands sustained feathering.",
            DurationSec: 330.0,
            InitialMode: LabInitialMode.GeneratingSteady,
            InitialWindMps: 22.0,
            AmbientTempC: 14.0,
            AirDensityKgM3: 1.225,
            BladeIcePct: 0.0,
            BrakePadWearPct: 10.0,
            PitchReservePct: 100.0,
            PitchBearingWearPct: 5.0,
            YawErrorDeg: 0.0,
            WindTimeline: [new(0.0, 22.0)],
            Commands: [new(15.0, LabCommandKind.NormalPark, "Normal Park")],
            PrimaryMetricNote: "Starts already partially pitched for 22 m/s; strong wind prolongs coast-down vs. lull."),

        new(
            ScenarioId: "stop-lull-2mps",
            DisplayName: "3. Normal Stop (2 m/s Lull)",
            Description: "Low-RPM unit running into a 2 m/s wind lull, then commanded to park. Lull removes driving torque so rotor coasts quickly.",
            DurationSec: 210.0,
            InitialMode: LabInitialMode.LowWindRunning,
            InitialWindMps: 2.0,
            AmbientTempC: 18.0,
            AirDensityKgM3: 1.225,
            BladeIcePct: 0.0,
            BrakePadWearPct: 10.0,
            PitchReservePct: 100.0,
            PitchBearingWearPct: 5.0,
            YawErrorDeg: 0.0,
            WindTimeline: [new(0.0, 2.0)],
            Commands: [new(10.0, LabCommandKind.NormalPark, "Normal Park")],
            PrimaryMetricNote: "Much faster stop than rated/high wind because kinetic energy and wind torque are low."),

        new(
            ScenarioId: "stop-already-stopped-0rpm",
            DisplayName: "4. Park From 0 RPM / 88° Feathered",
            Description: "Stationary unit already feathered at 88° receives a park command. Must latch immediately in 1 tick without un-feathering.",
            DurationSec: 120.0,
            InitialMode: LabInitialMode.ParkedStopped,
            InitialWindMps: 6.0,
            AmbientTempC: 18.0,
            AirDensityKgM3: 1.225,
            BladeIcePct: 0.0,
            BrakePadWearPct: 10.0,
            PitchReservePct: 100.0,
            PitchBearingWearPct: 5.0,
            YawErrorDeg: 0.0,
            WindTimeline: [new(0.0, 6.0)],
            Commands: [new(10.0, LabCommandKind.NormalPark, "Normal Park")],
            PrimaryMetricNote: "Exposes BL-182 4-tick 0-RPM floor and 88°->76° un-feathering defect on live baseline."),

        new(
            ScenarioId: "stop-curtailed-idle",
            DisplayName: "5. Park From Curtailed Freewheel Idle",
            Description: "Curtailed turbine windmilling slowly (~0.6-1.1 RPM) with feathered blades receives a park command. Must stop dramatically faster than rated.",
            DurationSec: 180.0,
            InitialMode: LabInitialMode.CurtailedIdle,
            InitialWindMps: 9.0,
            AmbientTempC: 18.0,
            AirDensityKgM3: 1.225,
            BladeIcePct: 0.0,
            BrakePadWearPct: 10.0,
            PitchReservePct: 100.0,
            PitchBearingWearPct: 5.0,
            YawErrorDeg: 0.0,
            WindTimeline: [new(0.0, 9.0)],
            Commands: [new(10.0, LabCommandKind.NormalPark, "Normal Park")],
            PrimaryMetricNote: "Exposes BL-182 0.55 constant speedScale floor making curtailed stops take ~65% of rated."),

        new(
            ScenarioId: "stop-worn-brakes-85pct",
            DisplayName: "6. E-Stop With 85% Worn Brakes",
            Description: "Hard emergency stop with 85% worn brake pads at 15 m/s wind. Tests friction reduction, thermal fade, and extended stopping distance.",
            DurationSec: 210.0,
            InitialMode: LabInitialMode.GeneratingSteady,
            InitialWindMps: 15.0,
            AmbientTempC: 22.0,
            AirDensityKgM3: 1.225,
            BladeIcePct: 0.0,
            BrakePadWearPct: 85.0,
            PitchReservePct: 100.0,
            PitchBearingWearPct: 15.0,
            YawErrorDeg: 0.0,
            WindTimeline: [new(0.0, 15.0)],
            Commands: [new(15.0, LabCommandKind.EmergencyStop, "E-Stop (Worn Pads)")],
            PrimaryMetricNote: "Higher thermal fade + reduced mu_eff lengthens brake arrest and spikes disc temp."),

        new(
            ScenarioId: "estop-highwind-22mps",
            DisplayName: "7. Hard E-Stop (22 m/s High Wind)",
            Description: "Emergency fast feathering plus early dynamic mechanical braking from full speed at 22 m/s. Exercises 1/2 J*w^2 heating and pad wear.",
            DurationSec: 210.0,
            InitialMode: LabInitialMode.GeneratingSteady,
            InitialWindMps: 22.0,
            AmbientTempC: 16.0,
            AirDensityKgM3: 1.225,
            BladeIcePct: 0.0,
            BrakePadWearPct: 10.0,
            PitchReservePct: 100.0,
            PitchBearingWearPct: 5.0,
            YawErrorDeg: 0.0,
            WindTimeline: [new(0.0, 22.0)],
            Commands: [new(15.0, LabCommandKind.EmergencyStop, "Emergency Stop")],
            PrimaryMetricNote: "Fastest arrest; large rotors dissipate tens to hundreds of MJ causing severe disc heating."),

        new(
            ScenarioId: "estop-degraded-pitch-40pct",
            DisplayName: "8. Trip w/ 40% Pitch Reserve & 50% Ice",
            Description: "High-wind E-stop with depleted hydraulic pitch reserve (40%), worn pitch bearings (65%), and heavy blade icing (50%).",
            DurationSec: 260.0,
            InitialMode: LabInitialMode.GeneratingSteady,
            InitialWindMps: 20.0,
            AmbientTempC: -4.0,
            AirDensityKgM3: 1.31,
            BladeIcePct: 50.0,
            BrakePadWearPct: 25.0,
            PitchReservePct: 40.0,
            PitchBearingWearPct: 65.0,
            YawErrorDeg: 0.0,
            WindTimeline: [new(0.0, 20.0)],
            Commands: [new(15.0, LabCommandKind.EmergencyStop, "Degraded E-Stop")],
            PrimaryMetricNote: "Slower pitch slew + added ice inertia amplifies overspeed surge and braking heat."),

        new(
            ScenarioId: "load-rejection-18mps",
            DisplayName: "9. Load Rejection (Breaker Trip 18 m/s)",
            Description: "Sudden MV breaker trip under full load at 18 m/s. Generator torque drops to zero before blades finish feathering, causing a natural RPM surge.",
            DurationSec: 260.0,
            InitialMode: LabInitialMode.GeneratingSteady,
            InitialWindMps: 18.0,
            AmbientTempC: 18.0,
            AirDensityKgM3: 1.225,
            BladeIcePct: 0.0,
            BrakePadWearPct: 10.0,
            PitchReservePct: 100.0,
            PitchBearingWearPct: 5.0,
            YawErrorDeg: 0.0,
            WindTimeline: [new(0.0, 18.0)],
            Commands: [new(15.0, LabCommandKind.BreakerTripLoadRejection, "Breaker Open Trip")],
            PrimaryMetricNote: "RPM peaks above initial rated speed before pitch slew catches the accelerating rotor."),

        new(
            ScenarioId: "spinup-nominal-9mps",
            DisplayName: "10. Cold Spin-Up (9 m/s Steady)",
            Description: "Startup from parked 0 RPM / 88° feathered into steady 9 m/s wind. Releases brake, un-feathers smoothly, accelerates, syncs breaker.",
            DurationSec: 300.0,
            InitialMode: LabInitialMode.ParkedStopped,
            InitialWindMps: 9.0,
            AmbientTempC: 18.0,
            AirDensityKgM3: 1.225,
            BladeIcePct: 0.0,
            BrakePadWearPct: 10.0,
            PitchReservePct: 100.0,
            PitchBearingWearPct: 5.0,
            YawErrorDeg: 0.0,
            WindTimeline: [new(0.0, 9.0)],
            Commands: [new(10.0, LabCommandKind.Startup, "Startup / Run")],
            PrimaryMetricNote: "Larger rotor inertia takes noticeably longer to reach min operating/sync RPM."),

        new(
            ScenarioId: "spinup-lull-vs-strong",
            DisplayName: "11. Spin-Up: Weak (4.5 m/s) -> Strong (15 m/s)",
            Description: "Starts in weak near-cut-in 4.5 m/s wind, then wind strengthens to 15 m/s midway. Contrasts sluggish low-wind acceleration vs. rapid power capture.",
            DurationSec: 330.0,
            InitialMode: LabInitialMode.ParkedStopped,
            InitialWindMps: 4.5,
            AmbientTempC: 18.0,
            AirDensityKgM3: 1.225,
            BladeIcePct: 0.0,
            BrakePadWearPct: 10.0,
            PitchReservePct: 100.0,
            PitchBearingWearPct: 5.0,
            YawErrorDeg: 0.0,
            WindTimeline: [new(0.0, 4.5), new(120.0, 15.0)],
            Commands: [new(10.0, LabCommandKind.Startup, "Startup / Run")],
            PrimaryMetricNote: "Sluggish torque at 4.5 m/s transitions smoothly into rated power & active pitch at 15 m/s."),

        new(
            ScenarioId: "mode-transitions-gust-lull",
            DisplayName: "12. Composite Transitions (Gust -> Lull -> Curtail -> E-Stop)",
            Description: "Multi-phase stress test: nominal 11 m/s -> gust 21 m/s -> lull 2.5 m/s freewheel -> recovery 10 m/s -> curtailment -> mid-maneuver E-stop.",
            DurationSec: 420.0,
            InitialMode: LabInitialMode.GeneratingSteady,
            InitialWindMps: 11.0,
            AmbientTempC: 18.0,
            AirDensityKgM3: 1.225,
            BladeIcePct: 0.0,
            BrakePadWearPct: 10.0,
            PitchReservePct: 100.0,
            PitchBearingWearPct: 5.0,
            YawErrorDeg: 0.0,
            WindTimeline:
            [
                new(0.0, 11.0),
                new(60.0, 21.0),
                new(140.0, 2.5),
                new(240.0, 10.0),
                new(320.0, 14.0)
            ],
            Commands:
            [
                new(280.0, LabCommandKind.EnterCurtailment, "Curtail"),
                new(330.0, LabCommandKind.EmergencyStop, "Mid-Maneuver E-Stop")
            ],
            PrimaryMetricNote: "Validates smooth continuous mode handoffs with zero impossible RPM/pitch snaps.")
    ];

    public static IReadOnlyList<LabScenario> Select(string? filterCsv)
    {
        if (string.IsNullOrWhiteSpace(filterCsv) || string.Equals(filterCsv.Trim(), "all", StringComparison.OrdinalIgnoreCase))
        {
            return All;
        }

        var wanted = filterCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var selected = All
            .Where(s => wanted.Contains(s.ScenarioId, StringComparer.OrdinalIgnoreCase))
            .ToList();
        if (selected.Count == 0)
        {
            throw new ArgumentException($"No scenarios matched filter '{filterCsv}'. Available: {string.Join(", ", All.Select(s => s.ScenarioId))}");
        }
        return selected;
    }
}
