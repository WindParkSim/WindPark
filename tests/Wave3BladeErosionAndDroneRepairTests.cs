using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using Xunit;

namespace WindPark.Tests;

/// <summary>
/// BL-027 deterministic tests verifying hidden Leading-Edge Erosion &amp; subsurface delamination until
/// Drone Optical/Thermal Inspection, aerodynamic drag &amp; strain coupling, clean split between
/// Plant Workforce Pitch Service (pw-rotor-blade-service) and External Contractor Blade Rope-Access LEP Repair.
/// </summary>
public sealed class Wave3BladeErosionAndDroneRepairTests
{
    [Fact]
    public async Task BladeErosion_StaysHiddenUntilDroneInspection_IsNotClearedByPitchService_AndIsRepairedByRopeAccessWithLepTape()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 6.5);

        // Seed TUR-001 with heavy uninspected erosion (48%) + latent subsurface delamination, parked ready for drone/repair!
        var updatedTurbines = world.TurbineFleet.Turbines.Select(t =>
            t.TurbineId == "TUR-001"
                ? t with
                {
                    ParkedByOperator = true,
                    BreakerClosed = false,
                    OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
                    Telemetry = t.SafeTelemetry with { LeadingEdgeErosionPct = 48.0 }
                }
                : t).ToList();
        world = world with
        {
            TurbineFleet = world.TurbineFleet with { Turbines = updatedTurbines },
            DomainInternal = world.SafeDomainInternal.WithTurbine(
                "TUR-001",
                world.SafeDomainInternal.GetTurbine("TUR-001") with { SubsurfaceDelaminationLatent = true })
        };

        await using var orch = new SimulationOrchestrator(
            75027UL, 10, world,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new ChaosEngine(events: [], map: bundle.Map),
                new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(),
                new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile)
            ],
            enforceWallClockWatchdog: false);

        await orch.StepTickAsync();

        // 1. Verify raw LEE % is hidden from SCADA sensor readout before Drone Inspection (and pitch resolver stays single-value)!
        var snapPre = ScadaSnapshotProjector.Project(orch.CurrentState, [], [], []);
        var pitchSensorPre = ScadaSensorStatusBuilder.FindSensorById(snapPre, "TUR-001-PITCH-RES");
        Assert.NotNull(pitchSensorPre);
        Assert.EndsWith("°", pitchSensorPre!.CurrentValueDisplay);
        Assert.DoesNotContain("48", pitchSensorPre.CurrentValueDisplay);
        Assert.Null(orch.CurrentState.TurbineFleet.Turbines[0].InspectedLeadingEdgeErosionPct);
        Assert.False(orch.CurrentState.TurbineFleet.Turbines[0].BladeDelaminationDetected);

        // 2. Complete External Contractor Drone Optical/Thermal Blade Inspection -> reveals 48% LEE & delamination!
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-drone-t1", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER,
            new Dictionary<string, string>
            {
                ["templateId"] = "ec-blade-drone-inspect",
                ["priority"] = "EMERGENCY"
            }));

        var events = new List<EventEnvelope>();
        for (int i = 0; i < 200; i++)
        {
            var tickOut = await orch.StepTickAsync();
            events.AddRange(tickOut.EmittedEvents);
            if (orch.CurrentState.TurbineFleet.Turbines[0].InspectedLeadingEdgeErosionPct.HasValue) break;
        }

        var tAfterDrone = orch.CurrentState.TurbineFleet.Turbines[0];
        Assert.NotNull(tAfterDrone.InspectedLeadingEdgeErosionPct);
        Assert.InRange(tAfterDrone.InspectedLeadingEdgeErosionPct!.Value, 47.0, 50.0);
        Assert.True(tAfterDrone.BladeDelaminationDetected, "Drone thermal survey should reveal subsurface delamination");
        Assert.Contains(events, e => e.AlarmCode == "BLD-205" && e.TargetEntityId == "TUR-001");

        // 3. Engage LOTO and run Plant Workforce pw-rotor-blade-service (Pitch Hydraulics ONLY) -> LEE must stay ~48%!
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-loto-t1", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.ENGAGE_TURBINE_LOTO,
            new Dictionary<string, string>()));
        await orch.StepTickAsync();

        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-pw-pitch", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER,
            new Dictionary<string, string>
            {
                ["templateId"] = "pw-rotor-blade-service",
                ["priority"] = "EMERGENCY"
            }));

        for (int i = 0; i < 320; i++)
        {
            var tickOut = await orch.StepTickAsync();
            if (tickOut.EmittedEvents.Any(e => e.EventType == "WORK_ORDER_COMPLETED" && e.Metadata?["templateId"] == "pw-rotor-blade-service"))
            {
                await orch.StepTickAsync();
                break;
            }
        }

        var tAfterPitch = orch.CurrentState.TurbineFleet.Turbines[0];
        Assert.True(tAfterPitch.SafeTelemetry.LeadingEdgeErosionPct >= 45.0,
            "Plant Workforce pitch service must NOT resurface external blade leading-edge erosion");

        // 4. Run External Contractor Rope-Access Blade Composite & LEP Tape Repair (with rested contractor & calm dry wind < 8 m/s) -> clears erosion, delamination & applies LEP!
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-rest-clear", orch.CurrentState.Tick, CommandIssuer.DEBUG_TOOLS, EngineId.WORK_FLEET_EMERGENCY, null,
            CommandType.DEBUG_WORKFORCE_OVERRIDE,
            new Dictionary<string, string> { ["action"] = "RESTORE_ALL_CREWS" }));
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-wx-calm", orch.CurrentState.Tick, CommandIssuer.DEBUG_TOOLS, EngineId.WEATHER_SITE, null,
            CommandType.DEBUG_SET_WEATHER,
            new Dictionary<string, string> { ["preset"] = "CLEAR" }));
        await orch.StepTickAsync();

        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-ec-rope", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER,
            new Dictionary<string, string>
            {
                ["templateId"] = "ec-blade-rope-access-repair",
                ["priority"] = "EMERGENCY"
            }));

        for (int i = 0; i < 420; i++)
        {
            var tickOut = await orch.StepTickAsync();
            if (tickOut.EmittedEvents.Any(e => e.EventType == "WORK_ORDER_COMPLETED" && e.Metadata?["templateId"] == "ec-blade-rope-access-repair"))
            {
                await orch.StepTickAsync();
                break;
            }
        }

        var tAfterRope = orch.CurrentState.TurbineFleet.Turbines[0];
        Assert.True(tAfterRope.SafeTelemetry.LeadingEdgeErosionPct <= 2.0, $"Expected Rope-Access repair to resurface LEE (got {tAfterRope.SafeTelemetry.LeadingEdgeErosionPct:F1}%)");
        Assert.True(tAfterRope.LepCoatingActive, "Expected protective LEP tape coating active after rope-access repair");
        Assert.False(tAfterRope.BladeDelaminationDetected);
        Assert.False(orch.CurrentState.SafeDomainInternal.GetTurbine("TUR-001").SubsurfaceDelaminationLatent);
    }
}
