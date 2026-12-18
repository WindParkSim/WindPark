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
/// BL-042 deterministic tests verifying BESS PCS AUTO_PLANT_BALANCE mode:
/// (1) excess generation &amp; SoC &lt; 95% -> CHARGING,
/// (2) excess generation &amp; SoC &gt;= 95% -> IDLE standby,
/// (3) demand deficit &amp; healthy BESS-to-POI path -> DISCHARGING,
/// (4) interrupted BESS-to-POI path (breaker open / LOTO / fault / blackout) -> INHIBITED (0 MW discharge).
/// </summary>
public sealed class Wave3AutoPlantBalanceBessTests
{
    private static SimulationOrchestrator CreateAutoBalanceRun(
        double windMps,
        int minuteOfDay,
        double initialSocPct,
        bool openSubstationBreaker = false)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: windMps);
        var assets = world.PlantBessGrid.ElectricalAssets!.Select(a =>
            openSubstationBreaker && a.AssetId == "SUB-001"
                ? a with { BreakerClosed = false }
                : a).ToList();

        world = world with
        {
            WeatherSite = world.WeatherSite with { DayNumber = 100, MinuteOfDay = minuteOfDay },
            PlantBessGrid = world.PlantBessGrid with
            {
                BessSocPct = initialSocPct,
                BessPcsMode = BessPcsMode.AUTO_PLANT_BALANCE,
                ElectricalAssets = assets
            }
        };

        return new SimulationOrchestrator(
            72042UL, 10, world,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new ChaosEngine(events: [], map: bundle.Map),
                new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(),
                new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile)
            ],
            enforceWallClockWatchdog: false);
    }

    [Fact]
    public async Task AutoPlantBalance_ChargesOnExcessBelow95_HoldsIdleAt95_DischargesOnDeficit_AndInhibitsOnPathFault()
    {
        // 1. Excess wind at 03:00 AM (low demand ~9 MW, high wind 12.5 m/s -> ~18+ MW farm output) with 50% SoC -> CHARGING!
        await using (var orchCharge = CreateAutoBalanceRun(windMps: 12.5, minuteOfDay: 180, initialSocPct: 50.0))
        {
            for (int i = 0; i < 4; i++) await orchCharge.StepTickAsync();
            var p = orchCharge.CurrentState.PlantBessGrid;
            Assert.Equal(BessPcsMode.AUTO_PLANT_BALANCE, p.BessPcsMode);
            Assert.Equal(BessAutoBalanceSubState.CHARGING, p.AutoBalanceSubState);
            Assert.True(p.BessSocPct > 50.5, $"Expected AUTO_PLANT_BALANCE to charge on excess wind (SoC={p.BessSocPct:F2}%)");
        }

        // 2. Same excess wind, but battery already full at 96% SoC -> IDLE standby (never overcharges)!
        await using (var orchFull = CreateAutoBalanceRun(windMps: 12.5, minuteOfDay: 180, initialSocPct: 96.0))
        {
            for (int i = 0; i < 4; i++) await orchFull.StepTickAsync();
            var p = orchFull.CurrentState.PlantBessGrid;
            Assert.Equal(BessPcsMode.AUTO_PLANT_BALANCE, p.BessPcsMode);
            Assert.Equal(BessAutoBalanceSubState.IDLE, p.AutoBalanceSubState);
            Assert.Equal(96.0, p.BessSocPct, precision: 2);
        }

        // 3. Evening peak demand deficit (18:00 high demand, calm 4.5 m/s wind) with 70% SoC & healthy path -> DISCHARGING!
        await using (var orchDischarge = CreateAutoBalanceRun(windMps: 4.5, minuteOfDay: 1080, initialSocPct: 70.0))
        {
            for (int i = 0; i < 4; i++) await orchDischarge.StepTickAsync();
            var p = orchDischarge.CurrentState.PlantBessGrid;
            Assert.Equal(BessPcsMode.AUTO_PLANT_BALANCE, p.BessPcsMode);
            Assert.Equal(BessAutoBalanceSubState.DISCHARGING, p.AutoBalanceSubState);
            Assert.True(p.BessSocPct < 69.5, $"Expected AUTO_PLANT_BALANCE to discharge into demand deficit (SoC={p.BessSocPct:F2}%)");
            Assert.True(p.PoiExportMw > 3.0, "Expected BESS discharge to bolster POI export during low-wind peak");
        }

        // 4. Demand deficit with SUB-001 POI breaker OPEN -> INHIBITED (0 MW discharge, SoC preserved)!
        await using (var orchInhibited = CreateAutoBalanceRun(windMps: 4.5, minuteOfDay: 1080, initialSocPct: 70.0, openSubstationBreaker: true))
        {
            for (int i = 0; i < 4; i++) await orchInhibited.StepTickAsync();
            var p = orchInhibited.CurrentState.PlantBessGrid;
            Assert.Equal(BessPcsMode.AUTO_PLANT_BALANCE, p.BessPcsMode);
            Assert.Equal(BessAutoBalanceSubState.INHIBITED, p.AutoBalanceSubState);
            Assert.Equal(70.0, p.BessSocPct, precision: 2);
            Assert.Equal(0.0, p.PoiExportMw, precision: 2);
        }
    }
}
