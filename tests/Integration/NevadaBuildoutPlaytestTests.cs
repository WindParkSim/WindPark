using WindPark.Core.Presets;
using WindPark.Headless.Playtester;
using Xunit;
using Xunit.Abstractions;

namespace WindPark.Tests.Integration;

public sealed class NevadaBuildoutPlaytestTests(ITestOutputHelper output)
{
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

        Assert.True(result.ChaosFirewallIntact, report);
        Assert.True(result.NoNaNOrInfinity, report);
        Assert.True(result.SaveReloadRoundTripPassed, report);
        Assert.True(result.CompletedAllPhases, report);
        Assert.Equal(0, result.RouterRejectedCommands);
    }
}
