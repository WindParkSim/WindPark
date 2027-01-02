using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Presets;
using WindPark.Core.Rng;
using WindPark.Engines.WeatherSite;
using Xunit;

namespace WindPark.Tests.Integration;

/// <summary>
/// BL-119 Wave 2: Direct deterministic tests for SiteSecurityCoordinator escalation breach alarms
/// (FNC-001/002 PIDS &amp; radar fallback, GAT-001/002, ADM-001, seismic tunneling, offshore gating)
/// and all 9 unaddressed intrusion outcome paths.
/// </summary>
public sealed class SiteSecurityEscalationAndOutcomesTests
{
    private static SimulationWorldState SeedIncidentWorld(
        string mapId,
        ActiveSecurityIncident incident,
        string? offlineSensorId = null)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 8.0);

        var wxSensors = SensorCatalog.EnsureAllWeatherSensors(world.WeatherSite.SensorHealth, 1)
            .Select(s => string.Equals(s.SensorId, offlineSensorId, StringComparison.OrdinalIgnoreCase)
                ? s with { HardwareFaultActive = true }
                : s)
            .ToList();

        return world with
        {
            WeatherSite = world.WeatherSite with
            {
                SensorHealth = wxSensors,
                SiteSecurity = world.WeatherSite.SafeSiteSecurity with
                {
                    ActiveIncidents = [incident]
                }
            }
        };
    }

    [Theory]
    [InlineData("nebraska-great-plains", "FNC-001", false, null, "SEC-401")]
    [InlineData("nebraska-great-plains", "FNC-001", false, "FNC-001-PIDS", "SEC-413")]
    [InlineData("nebraska-great-plains", "FNC-002", false, null, "SEC-402")]
    [InlineData("nebraska-great-plains", "FNC-002", false, "FNC-002-PIDS", "SEC-414")]
    [InlineData("nebraska-great-plains", "FNC-001", true, null, "SEC-415")]
    [InlineData("nebraska-great-plains", "FNC-002", true, null, "SEC-416")]
    [InlineData("nebraska-great-plains", "GAT-001", false, null, "SEC-403")]
    [InlineData("nebraska-great-plains", "GAT-002", false, null, "SEC-404")]
    [InlineData("nebraska-great-plains", "ADM-001", false, null, "SEC-405")]
    public async Task ProbeToTrespassEscalation_EmitsExactZoneBreachOrFallbackRadarOrTunnelingAlarm(
        string mapId,
        string zoneId,
        bool tunneling,
        string? offlineSensorId,
        string expectedAlarmCode)
    {
        // Stage PROBE with ElapsedTicks = 7 -> stepping tick transitions to ElapsedTicks = 8 (TRESPASS) and fires EmitEscalationBreachAlarm!
        var inc = new ActiveSecurityIncident(
            IncidentId: $"inc-{zoneId}",
            ZoneId: zoneId,
            TargetEntityId: "TUR-001",
            Stage: SecurityIncidentStage.PROBE,
            StartedAtTick: 0,
            ElapsedTicks: 7,
            Unresolved: true,
            TunnelingAttempt: tunneling);

        var world = SeedIncidentWorld(mapId, inc, offlineSensorId);
        var engine = new WeatherSiteEngine(enableDynamicRainFronts: false);
        var output = await engine.ExecuteTickAsync(
            new EngineTickInput(8, 1, world, [], [], new DeterministicRng(119601UL, "weather-site", 8)),
            CancellationToken.None);

        Assert.Contains(output.EmittedEvents, e => e.AlarmCode == expectedAlarmCode && e.Severity == AlarmSeverity.CRITICAL);
        var nextWorld = output.StatePatch!(world);
        var updatedInc = Assert.Single(nextWorld.WeatherSite.SafeSiteSecurity.ActiveIncidents);
        Assert.Equal(SecurityIncidentStage.TRESPASS, updatedInc.Stage);
    }

    [Fact]
    public async Task OffshoreMap_SuppressesOnshoreFenceAndGateEscalationAlarms()
    {
        var inc = new ActiveSecurityIncident(
            IncidentId: "inc-offshore-fnc",
            ZoneId: "FNC-001",
            TargetEntityId: "TUR-001",
            Stage: SecurityIncidentStage.PROBE,
            StartedAtTick: 0,
            ElapsedTicks: 7,
            Unresolved: true);

        var world = SeedIncidentWorld("virginia-atlantic-offshore", inc);
        var engine = new WeatherSiteEngine(enableDynamicRainFronts: false);
        var output = await engine.ExecuteTickAsync(
            new EngineTickInput(8, 1, world, [], [], new DeterministicRng(119602UL, "weather-site", 8)),
            CancellationToken.None);

        Assert.DoesNotContain(output.EmittedEvents, static e => e.AlarmCode is "SEC-401" or "SEC-413");
    }

    [Theory]
    [InlineData(SecurityIncidentOutcome.SIMPLE_TRESPASS, "SEC-103", false, false, false, false)]
    [InlineData(SecurityIncidentOutcome.PUBLIC_SENTIMENT_LEAK, "SEC-309", false, false, false, false)]
    [InlineData(SecurityIncidentOutcome.DEFACEMENT_GRAFFITI, "SEC-309", false, false, false, false)]
    [InlineData(SecurityIncidentOutcome.THEFT, "SEC-429", false, false, false, false)]
    [InlineData(SecurityIncidentOutcome.VANDALISM, "SEC-429", false, false, false, false)]
    [InlineData(SecurityIncidentOutcome.SABOTAGE_SUBTERFUGE, "CYB-401", false, false, false, false)]
    [InlineData(SecurityIncidentOutcome.INTRUDER_INJURY, "SEC-901", true, true, false, false)]
    [InlineData(SecurityIncidentOutcome.ARSON, "SEC-901", true, false, true, false)]
    [InlineData(SecurityIncidentOutcome.ARMED_ASSAULT, "SEC-902", true, false, false, true)]
    public async Task UnaddressedTrespassAtTick12_ResolvesAllNineOutcomesWithExpectedAlarmsAndFlags(
        SecurityIncidentOutcome seededOutcome,
        string expectedAlarmCode,
        bool expectedRemainsUnresolved,
        bool expectedRequiresEms,
        bool expectedRequiresFire,
        bool expectedShelterInPlace)
    {
        // Stage TRESPASS with ElapsedTicks = 23 -> next tick reaches ElapsedTicks = 24 and invokes ResolveUnaddressedIntrusionOutcome!
        var inc = new ActiveSecurityIncident(
            IncidentId: $"inc-{seededOutcome}",
            ZoneId: "FNC-001",
            TargetEntityId: "TUR-001",
            Stage: SecurityIncidentStage.TRESPASS,
            StartedAtTick: 0,
            ElapsedTicks: 23,
            Unresolved: true,
            ResolvedOutcome: seededOutcome);

        var world = SeedIncidentWorld("nebraska-great-plains", inc);
        var engine = new WeatherSiteEngine(enableDynamicRainFronts: false);
        var output = await engine.ExecuteTickAsync(
            new EngineTickInput(24, 1, world, [], [], new DeterministicRng(119603UL, "weather-site", 24)),
            CancellationToken.None);

        if (seededOutcome == SecurityIncidentOutcome.SIMPLE_TRESPASS)
        {
            Assert.Contains(output.EmittedEvents, e =>
                e.Channel == EventChannel.NOTICE
                && e.MessageId == ScadaEventEmitter.WeatherSite.NtcWxSimpleTrespassCleared);
        }
        else
        {
            Assert.Contains(output.EmittedEvents, e => e.AlarmCode == expectedAlarmCode);
        }
        var nextWorld = output.StatePatch!(world);
        var updatedInc = Assert.Single(nextWorld.WeatherSite.SafeSiteSecurity.ActiveIncidents);

        Assert.Equal(expectedRemainsUnresolved, updatedInc.Unresolved);
        Assert.Equal(expectedRequiresEms, updatedInc.RequiresEms);
        Assert.Equal(expectedRequiresFire, updatedInc.RequiresFire);
        Assert.Equal(expectedShelterInPlace, updatedInc.ShelterInPlaceActive);

        if (seededOutcome is SecurityIncidentOutcome.DEFACEMENT_GRAFFITI or SecurityIncidentOutcome.THEFT or SecurityIncidentOutcome.VANDALISM or SecurityIncidentOutcome.SABOTAGE_SUBTERFUGE or SecurityIncidentOutcome.ARSON)
        {
            Assert.True(updatedInc.EstimatedLossUsd > 0.0);
            Assert.Contains(output.EmittedEvents, static e => e.EventType == "SECURITY_FINANCIAL_LOSS");
        }
        if (seededOutcome is SecurityIncidentOutcome.PUBLIC_SENTIMENT_LEAK or SecurityIncidentOutcome.DEFACEMENT_GRAFFITI)
        {
            Assert.Contains(output.EmittedEvents, static e => e.EventType == "INTERNAL_PUBLIC_SENTIMENT_DELTA");
        }
    }

    [Fact]
    public async Task CyberLateralAttemptAtTick12_AlwaysResolvesToSabotageSubterfugeAndCyb401()
    {
        var inc = new ActiveSecurityIncident(
            IncidentId: "inc-cyber-1",
            ZoneId: "ADM-001",
            TargetEntityId: "TUR-001",
            Stage: SecurityIncidentStage.TRESPASS,
            StartedAtTick: 0,
            ElapsedTicks: 23,
            Unresolved: true,
            CyberLateralAttempt: true);

        var world = SeedIncidentWorld("nebraska-great-plains", inc);
        var engine = new WeatherSiteEngine(enableDynamicRainFronts: false);
        var output = await engine.ExecuteTickAsync(
            new EngineTickInput(24, 1, world, [], [], new DeterministicRng(119604UL, "weather-site", 24)),
            CancellationToken.None);

        var nextWorld = output.StatePatch!(world);
        var updatedInc = Assert.Single(nextWorld.WeatherSite.SafeSiteSecurity.ActiveIncidents);
        Assert.Equal(SecurityIncidentOutcome.SABOTAGE_SUBTERFUGE, updatedInc.ResolvedOutcome);
        Assert.Contains(output.EmittedEvents, static e => e.AlarmCode == "CYB-401");
    }
}
