using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;
using WindPark.Core.Presets;
using WindPark.Core.Rng;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using Xunit;

namespace WindPark.Tests;

public sealed class MapEnvironmentalComplianceTests
{
    private static string DataRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null)
            {
                string candidate = Path.Combine(dir.FullName, "data");
                if (Directory.Exists(Path.Combine(candidate, "maps"))) return candidate;
                dir = dir.Parent;
            }
            throw new DirectoryNotFoundException("Could not locate data directory.");
        }
    }

    [Fact]
    public void AllEightMaps_MatchLockedEnvironmentalComplianceMatrix()
    {
        var maps = MapPresetLoader.DiscoverAllMaps(DataRoot).ToDictionary(static m => m.MapId, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(8, maps.Count);

        string[] residentialEnabledMaps =
        [
            "california-coastal-basin",
            "colorado-front-range",
            "michigan-upper-peninsula",
            "nebraska-great-plains",
            "texas-high-plains"
        ];
        string[] residentialExemptMaps =
        [
            "nevada-mojave-desert",
            "utah-redrock-canyon",
            "virginia-atlantic-offshore"
        ];

        foreach (string id in residentialEnabledMaps)
        {
            var sm = maps[id].SiteModifiers;
            Assert.True(sm.WildlifeCurtailmentEnabled, $"{id} wildlife master gate should be true.");
            Assert.True(sm.EffectiveShadowFlickerEnabled(SiteAccessMode.ONSHORE), $"{id} shadow flicker should be enabled.");
            Assert.True(sm.EffectiveResidentialNoisePermitEnabled(SiteAccessMode.ONSHORE), $"{id} residential noise permit should be enabled.");
            Assert.True(sm.EffectiveBatActivityProfile(SiteAccessMode.ONSHORE).Enabled, $"{id} bat activity should be enabled.");
        }

        foreach (string id in residentialExemptMaps)
        {
            var mode = Enum.Parse<SiteAccessMode>(maps[id].SiteAccessMode, ignoreCase: true);
            var sm = maps[id].SiteModifiers;
            Assert.True(sm.WildlifeCurtailmentEnabled, $"{id} wildlife master gate should be true.");
            Assert.False(sm.EffectiveShadowFlickerEnabled(mode), $"{id} shadow flicker should be disabled.");
            Assert.False(sm.EffectiveResidentialNoisePermitEnabled(mode), $"{id} residential noise permit should be disabled.");
        }

        // Nevada & Utah keep regional seasonal bat activity; Virginia Offshore disables bats (pelagic seabirds only).
        Assert.True(maps["nevada-mojave-desert"].SiteModifiers.EffectiveBatActivityProfile(SiteAccessMode.ONSHORE).Enabled);
        Assert.True(maps["utah-redrock-canyon"].SiteModifiers.EffectiveBatActivityProfile(SiteAccessMode.ONSHORE).Enabled);
        Assert.False(maps["virginia-atlantic-offshore"].SiteModifiers.EffectiveBatActivityProfile(SiteAccessMode.OFFSHORE).Enabled);
    }

    [Fact]
    public void BatActivityProfile_IsStrictlySeasonalTemperatureAndWindGated()
    {
        var miBundle = MapPresetLoader.LoadMap(DataRoot, "michigan-upper-peninsula");
        var miBat = miBundle.Map.SiteModifiers.EffectiveBatActivityProfile(SiteAccessMode.ONSHORE);

        // Michigan winter night (Jan 15, -5 C, 3.0 m/s) -> ZERO bat activity
        Assert.Equal(0.0, miBat.EvaluateBaselineActivityRatio(dayOfYear: 15, hourOfDay: 22.0, ambientTempC: -5.0, windSpeedMps: 3.0));
        // Michigan summer night below 4.5 C USFWS floor -> ZERO bat activity
        Assert.Equal(0.0, miBat.EvaluateBaselineActivityRatio(dayOfYear: 230, hourOfDay: 22.0, ambientTempC: 3.0, windSpeedMps: 3.0));
        // Michigan peak summer daytime -> ZERO bat activity
        Assert.Equal(0.0, miBat.EvaluateBaselineActivityRatio(dayOfYear: 230, hourOfDay: 13.0, ambientTempC: 22.0, windSpeedMps: 3.0));
        // Michigan peak summer high wind (>= 6.0 m/s) -> ZERO bat activity
        Assert.Equal(0.0, miBat.EvaluateBaselineActivityRatio(dayOfYear: 230, hourOfDay: 22.0, ambientTempC: 22.0, windSpeedMps: 7.5));
        // Michigan peak summer calm warm night (Aug 18, 18 C, 3.5 m/s) -> Elevated bat activity >= 0.55!
        double miPeak = miBat.EvaluateBaselineActivityRatio(dayOfYear: 230, hourOfDay: 22.0, ambientTempC: 18.0, windSpeedMps: 3.5);
        Assert.True(miPeak >= 0.55, $"Expected MI peak warm calm night bat activity >= 0.55, got {miPeak:F3}");

        // Nevada warm Mojave desert night (Aug 8, 22 C, 3.5 m/s) -> Active desert bat activity!
        var nvBundle = MapPresetLoader.LoadMap(DataRoot, "nevada-mojave-desert");
        var nvBat = nvBundle.Map.SiteModifiers.EffectiveBatActivityProfile(SiteAccessMode.ONSHORE);
        double nvPeak = nvBat.EvaluateBaselineActivityRatio(dayOfYear: 220, hourOfDay: 22.0, ambientTempC: 22.0, windSpeedMps: 3.5);
        Assert.True(nvPeak >= 0.50, $"Expected NV warm calm desert night bat activity >= 0.50, got {nvPeak:F3}");

        // Virginia Offshore -> ZERO bat activity year-round
        var vaBundle = MapPresetLoader.LoadMap(DataRoot, "virginia-atlantic-offshore");
        var vaBat = vaBundle.Map.SiteModifiers.EffectiveBatActivityProfile(SiteAccessMode.OFFSHORE);
        Assert.Equal(0.0, vaBat.EvaluateBaselineActivityRatio(dayOfYear: 220, hourOfDay: 22.0, ambientTempC: 24.0, windSpeedMps: 3.5));
    }

    [Fact]
    public async Task WeatherSiteEngine_GatesShadowFlickerAndMasterWildlifeSwitch()
    {
        var nvBundle = MapPresetLoader.LoadMap(DataRoot, "nevada-mojave-desert");
        var nvWorld = MapPresetLoader.CreateInitialWorld(nvBundle);
        // Set clear-sky sunrise shadow flicker window (06:20 = minute 380)
        nvWorld = nvWorld with
        {
            WeatherSite = nvWorld.WeatherSite with { MinuteOfDay = 379, PrecipitationMmph = 0.0 }
        };
        var nvWxEngine = new WeatherSiteEngine(siteModifiers: nvBundle.Map.SiteModifiers);
        var nvRes = await nvWxEngine.ExecuteTickAsync(
            new EngineTickInput(1, 1, nvWorld, Array.Empty<CommandEnvelope>(), Array.Empty<EventEnvelope>(), new DeterministicRng(1001UL, "wx", 1), true),
            CancellationToken.None);
        var nvAfter = nvRes.StatePatch!(nvWorld).WeatherSite;
        Assert.False(nvAfter.ShadowFlickerWindowActive, "Nevada must disable shadow flicker curtailment.");
        Assert.Empty(nvAfter.SafeShadowFlickerAffectedTurbineIds);

        // Master wildlifeCurtailmentEnabled=false disables both avian & bat activity and WILD-201/202 alerts.
        var disabledMods = nvBundle.Map.SiteModifiers with { WildlifeCurtailmentEnabled = false };
        var wxDisabled = new WeatherSiteEngine(siteModifiers: disabledMods);
        var seededWildlife = nvWorld with
        {
            WeatherSite = nvWorld.WeatherSite with
            {
                AvianCurtailmentEnabled = true,
                BatCurtailmentEnabled = true,
                AvianFlockActivityRatio = 0.85,
                BatActivityRatio = 0.85
            }
        };
        var disRes = await wxDisabled.ExecuteTickAsync(
            new EngineTickInput(2, 1, seededWildlife, Array.Empty<CommandEnvelope>(), Array.Empty<EventEnvelope>(), new DeterministicRng(1002UL, "wx", 2), true),
            CancellationToken.None);
        var disAfter = disRes.StatePatch!(seededWildlife).WeatherSite;
        Assert.Equal(0.0, disAfter.AvianFlockActivityRatio);
        Assert.Equal(0.0, disAfter.BatActivityRatio);
        Assert.False(disAfter.AvianCurtailmentActive);
        Assert.False(disAfter.BatCurtailmentActive);
    }

    [Fact]
    public async Task ResidentialNoiseExemptMap_SuppressesNoise201AndNighttimeSentimentErosion()
    {
        var utBundle = MapPresetLoader.LoadMap(DataRoot, "utah-redrock-canyon");
        var utWorld = MapPresetLoader.CreateInitialWorld(utBundle);
        // Place fleet in nighttime (23:00 = 1380) with loud running turbines
        var loudTurbines = utWorld.TurbineFleet.Turbines
            .Select(t => t with
            {
                OperationalState = TurbineOperationalState.NOMINAL,
                ActivePowerMw = t.RatedPowerMw,
                Telemetry = t.SafeTelemetry with { AcousticNoiseDba = 98.0 }
            })
            .ToList();
        utWorld = utWorld with
        {
            WeatherSite = utWorld.WeatherSite with { MinuteOfDay = 1380, FreeStreamWindSpeedMps = 12.0 },
            TurbineFleet = utWorld.TurbineFleet with { Turbines = loudTurbines },
            ChaosInternal = utWorld.ChaosInternal with { PublicSentimentScore = 70.0 }
        };

        var turbEngine = new TurbineSubsystemsEngine(turbineModels: utBundle.TurbineModels);
        var turbRes = await turbEngine.ExecuteTickAsync(
            new EngineTickInput(1, 1, utWorld, Array.Empty<CommandEnvelope>(), Array.Empty<EventEnvelope>(), new DeterministicRng(2001UL, "turb", 1), true),
            CancellationToken.None);
        Assert.DoesNotContain(turbRes.EmittedEvents, static e => e.AlarmCode == "NOISE-201");

        var chaosEngine = new ChaosEngine(map: utBundle.Map);
        var chaosRes = await chaosEngine.ExecuteTickAsync(
            new EngineTickInput(1, 60, utWorld, Array.Empty<CommandEnvelope>(),
                [TestEventFactory.Create("evt-noise-test", 1, EngineId.TURBINE_SUBSYSTEMS, "TUR-001", "NIGHTTIME_ACOUSTIC_BREACH", AlarmSeverity.WARNING, EventVisibility.PLAYER_SCADA, "NOISE-201", "Test")],
                new DeterministicRng(2002UL, "chaos", 1), true),
            CancellationToken.None);
        var sentimentAfter = chaosRes.StatePatch!(utWorld).ChaosInternal.PublicSentimentScore;
        Assert.True(sentimentAfter >= 70.0, $"Expected Utah exempt map not to erode sentiment on residential acoustic events, got {sentimentAfter:F2}.");
    }

    [Fact]
    public async Task ContractsEligibility_RejectsResidentialAndBatContractsOnExemptMaps()
    {
        var epa = ContractCatalog.Find("GOV_EPA_ACOUSTIC_30D")!;
        var goodNeighbor = ContractCatalog.Find("MUN_GOOD_NEIGHBOR_30D")!;
        var bat = ContractCatalog.Find("GOV_USFWS_BAT_DETERRENT")!;

        Assert.True(epa.IsApplicableToSite(SiteAccessMode.ONSHORE, residentialNoisePermitEnabled: true, batActivityEnabled: true));
        Assert.False(epa.IsApplicableToSite(SiteAccessMode.ONSHORE, residentialNoisePermitEnabled: false, batActivityEnabled: true));
        Assert.False(goodNeighbor.IsApplicableToSite(SiteAccessMode.ONSHORE, residentialNoisePermitEnabled: false, batActivityEnabled: true));
        Assert.True(bat.IsApplicableToSite(SiteAccessMode.ONSHORE, residentialNoisePermitEnabled: false, batActivityEnabled: true));
        Assert.False(bat.IsApplicableToSite(SiteAccessMode.OFFSHORE, residentialNoisePermitEnabled: false, batActivityEnabled: false));

        // Server-side command gating in PlantBessGridEngine on Nevada (residentialNoisePermitEnabled=false)
        var nvBundle = MapPresetLoader.LoadMap(DataRoot, "nevada-mojave-desert");
        var nvWorld = MapPresetLoader.CreateInitialWorld(nvBundle);
        var plantEngine = new PlantBessGridEngine(
            economyProfile: nvBundle.Map.EconomyProfile,
            marketProfile: nvBundle.Map.SafeMarketProfile,
            mapMaxPads: nvBundle.Map.MaxPads,
            turbineModels: nvBundle.TurbineModels,
            siteAccessMode: SiteAccessMode.ONSHORE);

        var res = await plantEngine.ExecuteTickAsync(
            new EngineTickInput(1, 1, nvWorld,
                [
                    new CommandEnvelope("c-epa", 1, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "GOV_EPA_ACOUSTIC_30D", CommandType.ACCEPT_CONTRACT, new Dictionary<string, string> { ["contractId"] = "GOV_EPA_ACOUSTIC_30D" }),
                    new CommandEnvelope("c-bat", 1, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "GOV_USFWS_BAT_DETERRENT", CommandType.ACCEPT_CONTRACT, new Dictionary<string, string> { ["contractId"] = "GOV_USFWS_BAT_DETERRENT" })
                ],
                Array.Empty<EventEnvelope>(),
                new DeterministicRng(3001UL, "plant", 1),
                true),
            CancellationToken.None);
        var active = res.StatePatch!(nvWorld).PlantBessGrid.SafeContractsState.SafeActiveSlots;
        Assert.DoesNotContain(active, static s => s.ContractId == "GOV_EPA_ACOUSTIC_30D");
        Assert.Contains(active, static s => s.ContractId == "GOV_USFWS_BAT_DETERRENT");
    }
}
