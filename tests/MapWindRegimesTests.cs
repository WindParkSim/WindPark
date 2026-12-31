using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;
using WindPark.Core.Presets;
using WindPark.Core.Rng;
using WindPark.Engines.WeatherSite;
using Xunit;

namespace WindPark.Tests;

/// <summary>
/// Deterministic tests for BL-052: Map-specific realistic wind regimes across all 8 US-state maps
/// (Texas steady S/SW corridor, Nebraska bimodal synoptic frontal flips, California diurnal
/// onshore/offshore breeze reversal, Nevada desert lulls &amp; high gust variance vs. Virginia smooth
/// marine flows, Michigan sustained gales, Utah canyon monsoon reversals, and Colorado high variance).
/// </summary>
public sealed class MapWindRegimesTests
{
    private static readonly string[] AllEightMapIds =
    [
        "texas-high-plains",
        "nebraska-great-plains",
        "california-coastal-basin",
        "nevada-mojave-desert",
        "michigan-upper-peninsula",
        "virginia-atlantic-offshore",
        "utah-redrock-canyon",
        "colorado-front-range"
    ];

    [Fact]
    public void AllEightMaps_DeclareUniqueRealisticWindRegimeProfiles()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var seenTypes = new HashSet<WindRegimeType>();
        foreach (string mapId in AllEightMapIds)
        {
            var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
            Assert.NotNull(bundle.Map.WindRegimeProfile);
            var regime = bundle.Map.SafeWindRegimeProfile;
            Assert.True(seenTypes.Add(regime.RegimeType), $"Expected distinct WindRegimeType for {mapId}");
            Assert.InRange(regime.DirectionalSpreadDeg, 5.0, 75.0);
            Assert.InRange(regime.GustVariabilityScale, 0.4, 2.5);
        }
        Assert.Equal(8, seenTypes.Count);
    }

    [Fact]
    public async Task TexasRemainsSteadyCorridor_WhileCaliforniaSwingsDiurnally_AndColoradoVariesWidely()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();

        async Task<(List<double> dirs, List<double> winds, List<double> gusts)> RunHours(string mapId, int hours, ulong seed)
        {
            var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
            var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: bundle.Map.EnvironmentProfile.MeanWindSpeedMps);
            var engine = new WeatherSiteEngine(enableDynamicRainFronts: false);
            var dirs = new List<double>();
            var winds = new List<double>();
            var gusts = new List<double>();
            for (int t = 1; t <= hours; t++)
            {
                var outTick = await engine.ExecuteTickAsync(
                    new EngineTickInput(t, 60, world, [], [], new DeterministicRng(seed, "engine-weather-site", t)),
                    CancellationToken.None);
                world = outTick.StatePatch!(world);
                dirs.Add(world.WeatherSite.WindDirectionDeg);
                winds.Add(world.WeatherSite.FreeStreamWindSpeedMps);
                gusts.Add(world.WeatherSite.GustWindSpeedMps - world.WeatherSite.FreeStreamWindSpeedMps);
            }
            return (dirs, winds, gusts);
        }

        static double SignedAngle(double a, double b)
        {
            double d = (a - b + 540.0) % 360.0 - 180.0;
            return Math.Abs(d);
        }

        // 1. Texas stays tightly anchored around 210 deg S/SW corridor!
        var (txDirs, _, _) = await RunHours("texas-high-plains", 72, 52001UL);
        double txMaxDrift = txDirs.Max(d => SignedAngle(d, 210.0));
        Assert.True(txMaxDrift <= 14.0, $"Expected Texas to stay tightly within 210° ± 14°, got max drift {txMaxDrift:F1}°");

        // 2. California performs large diurnal onshore/offshore directional reversal (> 70° swing over 24h)
        var (caDirs, _, _) = await RunHours("california-coastal-basin", 48, 52002UL);
        double caMaxSwing = caDirs.Max(d => SignedAngle(d, 280.0));
        Assert.True(caMaxSwing >= 70.0, $"Expected California diurnal offshore swing >= 70°, got {caMaxSwing:F1}°");

        // 3. Nevada desert has higher gust spread and dead-air lulls compared to smooth Virginia offshore
        var (_, nvWinds, nvGusts) = await RunHours("nevada-mojave-desert", 240, 52003UL);
        var (_, vaWinds, vaGusts) = await RunHours("virginia-atlantic-offshore", 240, 52003UL);
        Assert.True(nvGusts.Average() > vaGusts.Average() * 1.5,
            $"Expected Nevada gust spread ({nvGusts.Average():F2}) > 1.5x Virginia marine ({vaGusts.Average():F2})");
        Assert.True(nvWinds.Min() < 3.5, $"Expected Nevada desert lull below 3.5 m/s, got min {nvWinds.Min():F2} m/s");
        Assert.True(vaWinds.Average() > nvWinds.Average(), $"Expected Virginia offshore mean wind ({vaWinds.Average():F2}) > Nevada ({nvWinds.Average():F2})");

        // 4. Nebraska undergoes >= 60 deg bimodal synoptic frontal shift (190° S/SSW <-> 335° NNW) over 12 days
        var (neDirs, _, _) = await RunHours("nebraska-great-plains", 288, 52004UL);
        double neMaxShift = neDirs.Max(d => SignedAngle(d, 190.0));
        Assert.True(neMaxShift >= 60.0, $"Expected Nebraska bimodal frontal shift >= 60°, got {neMaxShift:F1}°");

        // 5. Colorado shows wider directional drift than Texas
        var (coDirs, _, _) = await RunHours("colorado-front-range", 96, 52005UL);
        double coMaxDrift = coDirs.Max(d => SignedAngle(d, 275.0));
        Assert.True(coMaxDrift > txMaxDrift * 1.8, $"Expected Colorado variability ({coMaxDrift:F1}°) >> Texas ({txMaxDrift:F1}°)");
    }

    [Fact]
    public void AllEightMaps_MaintainNonOverlappingPads_AndRealisticWakeOrientation()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();

        static int CountCoreWakeHits(
            IReadOnlyList<(string TurbineId, string FeederId, Point2D Position)> pads,
            double windDirDeg,
            double rotorDiameterM,
            HashSet<string>? targetFeeders = null)
        {
            var (downX, downY, perpX, perpY) = WakeConeGeometry.ComputeWorldWakeBasis(windDirDeg);
            double wakeLen = WakeConeGeometry.BaseWakeRangeDiameters * rotorDiameterM;
            int coreHits = 0;

            for (int i = 0; i < pads.Count; i++)
            {
                for (int j = 0; j < pads.Count; j++)
                {
                    if (i == j) continue;
                    if (targetFeeders is not null && !targetFeeders.Contains(pads[j].FeederId)) continue;

                    double rx = pads[j].Position.XM - pads[i].Position.XM;
                    double ry = pads[j].Position.YM - pads[i].Position.YM;
                    double along = (rx * downX) + (ry * downY);
                    if (along <= 0.0 || along > wakeLen) continue;

                    double cross = Math.Abs((rx * perpX) + (ry * perpY));
                    double halfWidth = (WakeConeGeometry.BaseStartHalfWidthDiameters * rotorDiameterM)
                        + (WakeConeGeometry.BaseExpansionSlope * along);
                    if (cross <= halfWidth)
                    {
                        coreHits++;
                    }
                }
            }

            return coreHits;
        }

        foreach (string mapId in AllEightMapIds)
        {
            var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
            var map = bundle.Map;
            double maxRotorD = map.MaxRotorDiameterM ?? 140.0;

            var allPads = map.TurbinePlacements
                .Select(static t => (t.TurbineId, t.FeederId, t.Position))
                .Concat(map.ExpansionPads.Select(static e => (e.TurbineId, e.FeederId, e.Position)))
                .ToList();

            // 1. All pad pairs maintain safe physical separation (> max rotor diameter and >= 240 m).
            double minRequiredM = Math.Max(240.0, maxRotorD * 1.1);
            for (int i = 0; i < allPads.Count; i++)
            {
                for (int j = i + 1; j < allPads.Count; j++)
                {
                    double dist = Math.Sqrt(
                        Math.Pow(allPads[i].Position.XM - allPads[j].Position.XM, 2)
                        + Math.Pow(allPads[i].Position.YM - allPads[j].Position.YM, 2));
                    Assert.True(
                        dist >= minRequiredM,
                        $"{mapId}: pads {allPads[i].TurbineId} and {allPads[j].TurbineId} are only {dist:F1} m apart (min {minRequiredM:F1} m).");
                }
            }

            // 2. Re-oriented maps exhibit 0 core wake hits under both prevailing and secondary winds
            //    at representative rotor diameter (and 0 at maxRotorDiameterM where spacing permits).
            double prevDeg = map.EnvironmentProfile.PrevailingWindDeg;
            double secDeg = map.SafeWindRegimeProfile.SecondaryWindDeg;
            double repRotorD = mapId == "virginia-atlantic-offshore" ? 220.0 : 120.0;

            if (mapId is "california-coastal-basin" or "virginia-atlantic-offshore" or "nebraska-great-plains" or "nevada-mojave-desert")
            {
                Assert.Equal(0, CountCoreWakeHits(allPads, prevDeg, repRotorD));
                Assert.Equal(0, CountCoreWakeHits(allPads, secDeg, repRotorD));
                if (mapId != "california-coastal-basin")
                {
                    Assert.Equal(0, CountCoreWakeHits(allPads, prevDeg, maxRotorD));
                    Assert.Equal(0, CountCoreWakeHits(allPads, secDeg, maxRotorD));
                }
            }
            else if (mapId == "michigan-upper-peninsula")
            {
                var inlandFeeders = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "FDR-004", "FDR-005", "FDR-006" };
                Assert.Equal(0, CountCoreWakeHits(allPads, prevDeg, repRotorD, inlandFeeders));
                Assert.Equal(0, CountCoreWakeHits(allPads, secDeg, repRotorD, inlandFeeders));
                Assert.Equal(0, CountCoreWakeHits(allPads, prevDeg, maxRotorD, inlandFeeders));
                Assert.Equal(0, CountCoreWakeHits(allPads, secDeg, maxRotorD, inlandFeeders));
            }
        }
    }
}
