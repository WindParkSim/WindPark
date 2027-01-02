using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Presets;
using WindPark.Core.Rng;
using WindPark.Engines.TurbineSubsystems;
using Xunit;

namespace WindPark.Tests;

/// <summary>
/// BL-029 deterministic tests verifying visible lightning strike counts ({uid}-LPS-CNT),
/// hidden Blade LPS receptor integrity degradation, tiered strike outcomes (LPS-101 shunted ->
/// LPS-201 converter surge trip -> LPS-401 shattered blade tip), and automatic LPS continuity
/// refurbishment during 30-day Routine Compliance inspections (LPS-102).
/// </summary>
public sealed class Wave3LightningAndLpsTests
{
    [Fact]
    public async Task LightningStrikes_DegradeHiddenLpsThroughTiers_AndRoutineComplianceRefurbishesReceptors()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.0);
        var engine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);

        EventEnvelope MakeStrikeEvent(long tick) => TestEventFactory.Create(
            EventId: $"ev-lps-{tick}",
            Tick: tick,
            SourceEngine: EngineId.CHAOS_ENGINE,
            TargetEntityId: "TUR-001",
            EventType: "INTERNAL_EVENT_EFFECT",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: "Direct lightning strike",
            Metadata: new Dictionary<string, string> { ["eventId"] = "lightning-strike-lps-surge" });

        // 1. First strike hits intact 100% LPS -> shunted cleanly (LPS-101), unit stays online, hidden integrity drops!
        var out1 = await engine.ExecuteTickAsync(
            new EngineTickInput(1, 5, world, [], [MakeStrikeEvent(1)], new DeterministicRng(75029UL, "turbine-subsystems", 1)),
            CancellationToken.None);
        world = out1.StatePatch!(world);
        var t1 = world.TurbineFleet.Turbines[0];
        var t1Internal = world.SafeDomainInternal.GetTurbine("TUR-001");
        Assert.Equal(1, t1.SafeTelemetry.LightningStrikeCount);
        Assert.True(t1Internal.LpsReceptorIntegrityPct < 100.0 && t1Internal.LpsReceptorIntegrityPct >= 55.0);
        Assert.False(t1.GroundFaultAlarm);
        Assert.Contains(out1.EmittedEvents, e => e.AlarmCode == "LPS-101" && e.TargetEntityId == "TUR-001");

        // 2. Repeated uninspected strikes drop hidden LPS below 55% -> LPS-201 surge trip!
        world = world with
        {
            DomainInternal = world.SafeDomainInternal.WithTurbine(
                "TUR-001",
                t1Internal with { LpsReceptorIntegrityPct = 58.0 })
        };

        var out2 = await engine.ExecuteTickAsync(
            new EngineTickInput(2, 5, world, [], [MakeStrikeEvent(2)], new DeterministicRng(75029UL, "turbine-subsystems", 2)),
            CancellationToken.None);
        world = out2.StatePatch!(world);
        var t2 = world.TurbineFleet.Turbines[0];
        var t2Internal = world.SafeDomainInternal.GetTurbine("TUR-001");
        Assert.Equal(2, t2.SafeTelemetry.LightningStrikeCount);
        Assert.True(t2.GroundFaultAlarm);
        Assert.False(t2.SafeTelemetry.LpsIntact);
        Assert.Contains(out2.EmittedEvents, e => e.AlarmCode == "LPS-201" && e.TargetEntityId == "TUR-001");

        // 3. Compromised LPS (< 25%) suffers shattered blade tip (SubsurfaceDelaminationLatent + LEE jump + LPS-401/FIRE-901)!
        double leeBeforeCritical = t2.SafeTelemetry.LeadingEdgeErosionPct;
        var compromisedTurbines = world.TurbineFleet.Turbines.ToList();
        compromisedTurbines[0] = compromisedTurbines[0] with { GroundFaultAlarm = false, BreakerClosed = true };
        world = world with
        {
            TurbineFleet = world.TurbineFleet with { Turbines = compromisedTurbines },
            DomainInternal = world.SafeDomainInternal.WithTurbine(
                "TUR-001",
                t2Internal with { LpsReceptorIntegrityPct = 28.0 })
        };

        var out3 = await engine.ExecuteTickAsync(
            new EngineTickInput(3, 5, world, [], [MakeStrikeEvent(3)], new DeterministicRng(75029UL, "turbine-subsystems", 3)),
            CancellationToken.None);
        world = out3.StatePatch!(world);
        var t3 = world.TurbineFleet.Turbines[0];
        var t3Internal = world.SafeDomainInternal.GetTurbine("TUR-001");
        Assert.Equal(3, t3.SafeTelemetry.LightningStrikeCount);
        Assert.True(t3Internal.SubsurfaceDelaminationLatent);
        Assert.True(t3.SafeTelemetry.LeadingEdgeErosionPct >= leeBeforeCritical + 24.0);
        Assert.Contains(out3.EmittedEvents, e => e.AlarmCode is "LPS-401" or "FIRE-901" && e.TargetEntityId == "TUR-001");

        // 4. Standard 30-day Routine Compliance automatically checks & refurbishes LPS back to 100% (emits LPS-102)!
        var complianceDone = TestEventFactory.Create(
            EventId: "wo-comp-lps",
            Tick: 4,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "TUR-001",
            EventType: "WORK_ORDER_COMPLETED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: "30-day routine compliance completed",
            Metadata: new Dictionary<string, string>
            {
                ["templateId"] = "pw-routine-compliance",
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.YAW_TOWER_NACELLE),
                ["workType"] = nameof(WorkOrderType.ROUTINE_COMPLIANCE)
            });

        var out4 = await engine.ExecuteTickAsync(
            new EngineTickInput(4, 5, world, [], [complianceDone], new DeterministicRng(75029UL, "turbine-subsystems", 4)),
            CancellationToken.None);
        var refurbWorld = out4.StatePatch!(world);
        var tRefurb = refurbWorld.TurbineFleet.Turbines[0];
        Assert.Equal(100.0, refurbWorld.SafeDomainInternal.GetTurbine("TUR-001").LpsReceptorIntegrityPct);
        Assert.True(tRefurb.SafeTelemetry.LpsIntact);
        Assert.Contains(out4.EmittedEvents, e => e.AlarmCode == "LPS-102" && e.TargetEntityId == "TUR-001");
    }
}
