using WindPark.Core.Presets;
using WindPark.Headless.Playtester;
using Xunit;
using Xunit.Abstractions;

namespace WindPark.Tests.Integration;

public sealed class NevadaBuildoutPlaytestTests(ITestOutputHelper output)
{
    private static readonly HashSet<string> ExemptRepeatCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "CONT-101", "CONT-102", "CONT-201", "GRID-101", "GRID-102", "GRID-103", "GRID-104",
        "FIN-101", "FIN-102", "WO-100", "WO-101", "WO-102", "WO-103", "WO-104", "WO-105", "WO-106",
        "LOTO-104", "EXP-101", "EXP-102", "EXP-103", "HR-101", "HR-102", "LOG-101", "LOG-102", "LOG-105",
        "AUX-101", "CREW-101", "CREW-102"
    };

    [Fact]
    public async Task NevadaFourTurbineBuildout_CleanMode_CompletesWithFirewallAndSaveReload()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var options = new NevadaBuildoutOptions(
            Seed: 58411UL,
            TargetTurbineCount: 4,
            EnableLiveChaos: false,
            IncludeMidBuildoutSaveReload: true,
            PostBuildoutRunTicks: 1440,
            MaxTotalTicks: 25000);

        var result = await NevadaBuildoutPlaytestRunner.RunAsync(options, dataDir);
        string report = NevadaBuildoutPlaytestRunner.FormatAuditReport(result);
        output.WriteLine(report);

        AssertPlaytestInvariants(result, report);
    }

    [Fact]
    public async Task NevadaFourTurbineBuildout_LiveChaosMode_CompletesWithoutAlarmSpamOrOrphanCraneClears()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var options = new NevadaBuildoutOptions(
            Seed: 58411UL,
            TargetTurbineCount: 4,
            EnableLiveChaos: true,
            IncludeMidBuildoutSaveReload: true,
            PostBuildoutRunTicks: 1440,
            MaxTotalTicks: 25000);

        var result = await NevadaBuildoutPlaytestRunner.RunAsync(options, dataDir);
        string report = NevadaBuildoutPlaytestRunner.FormatAuditReport(result);
        output.WriteLine(report);

        AssertPlaytestInvariants(result, report);
    }

    [Fact]
    public async Task NevadaFourTurbineBuildout_BypassHoldsLiveChaos_CompletesWithoutDuplicateAgcClearOrCopyLeaks()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var options = new NevadaBuildoutOptions(
            Seed: 419053UL,
            TargetTurbineCount: 4,
            EnableLiveChaos: true,
            BypassChaosHoldPeriods: true,
            IncludeMidBuildoutSaveReload: true,
            PostBuildoutRunTicks: 1440,
            MaxTotalTicks: 25000);

        var result = await NevadaBuildoutPlaytestRunner.RunAsync(options, dataDir);
        string report = NevadaBuildoutPlaytestRunner.FormatAuditReport(result);
        output.WriteLine(report);

        AssertPlaytestInvariants(result, report);
        Assert.Contains(result.AlarmSummaries, a => string.Equals(a.AlarmCode, "GRID-114", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(result.AlarmSummaries, a => string.Equals(a.AlarmCode, "GRID-117", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(result.AlarmSummaries, a => a.SampleSummary.Contains("SMOKE_RECIRC", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(result.AlarmSummaries, a => a.SampleSummary.Contains("wind or wave limit", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(result.AlarmSummaries, a => a.SampleSummary.StartsWith("MET-001-RTU:", StringComparison.OrdinalIgnoreCase));
    }

    private static void AssertPlaytestInvariants(NevadaBuildoutAuditResult result, string report)
    {
        Assert.True(result.ChaosFirewallIntact, report);
        Assert.True(result.NoNaNOrInfinity, report);
        Assert.True(result.SaveReloadRoundTripPassed, report);
        Assert.True(result.CompletedAllPhases, report);
        Assert.Equal(0, result.RouterRejectedCommands);

        foreach (var alarm in result.AlarmSummaries)
        {
            if (ExemptRepeatCodes.Contains(alarm.AlarmCode)) continue;
            Assert.True(
                alarm.Count <= 15,
                $"Alarm spam detected for {alarm.AlarmCode}: count={alarm.Count} (sample: {alarm.SampleSummary})\n{report}");
        }

        int log201 = result.AlarmSummaries.FirstOrDefault(a => string.Equals(a.AlarmCode, "LOG-201", StringComparison.OrdinalIgnoreCase))?.Count ?? 0;
        int log104 = result.AlarmSummaries.FirstOrDefault(a => string.Equals(a.AlarmCode, "LOG-104", StringComparison.OrdinalIgnoreCase))?.Count ?? 0;
        Assert.True(
            log104 <= log201,
            $"Orphan LOG-104 crane clear detected (LOG-104={log104} > LOG-201={log201}).\n{report}");
    }
}
