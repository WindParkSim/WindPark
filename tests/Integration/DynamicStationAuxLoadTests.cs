using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;
using WindPark.Core.Presets;
using WindPark.Core.Rng;
using WindPark.Engines.PlantBessGrid;
using Xunit;

namespace WindPark.Tests.Integration;

public sealed class DynamicStationAuxLoadTests
{
    private static async Task<(SimulationWorldState State, IReadOnlyList<EventEnvelope> Events)> ExecutePlantTickAsync(
        SimulationWorldState world,
        LoadedMapBundle bundle,
        IReadOnlyList<CommandEnvelope>? commands = null)
    {
        var engine = new PlantBessGridEngine(
            economyProfile: bundle.Map.EconomyProfile,
            marketProfile: bundle.Map.SafeMarketProfile,
            mapMaxPads: bundle.Map.MaxPads);
        long nextTick = world.Tick + 1;
        var output = await engine.ExecuteTickAsync(
            new EngineTickInput(
                Tick: nextTick,
                SimulatedMinutesPerTick: 1,
                ReadOnlyWorld: world,
                Commands: commands ?? Array.Empty<CommandEnvelope>(),
                IncomingEvents: Array.Empty<EventEnvelope>(),
                Rng: new DeterministicRng(15501UL, "PLANT_BESS_GRID", nextTick)),
            CancellationToken.None);
        return (output.StatePatch!.Invoke(world), output.EmittedEvents);
    }

    private static (LoadedMapBundle Bundle, SimulationWorldState World) CreateBaseWorld(double ambientTempC = 18.0)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.0);
        world = world with
        {
            WeatherSite = world.WeatherSite with { AmbientTempC = ambientTempC },
            TurbineFleet = world.TurbineFleet with
            {
                Turbines = world.TurbineFleet.Turbines
                    .Select(t => t with
                    {
                        BladeHeaterMode = BladeHeaterMode.AUTO,
                        BladeIceAccumulationPct = 0.0,
                        HvacCoolingMode = HvacCoolingMode.AUTO,
                        Telemetry = t.SafeTelemetry with { NacelleAmbientTempC = 22.0 }
                    })
                    .ToList()
            },
            PlantBessGrid = world.PlantBessGrid with
            {
                AuxBusSource = AuxBusSource.GRID_STATION_SERVICE,
                UpsChargePct = 100.0,
                BessSubstationTelemetry = world.PlantBessGrid.SafeSubstationTelemetry with
                {
                    MainXfmrTopOilTempC = 42.0
                }
            }
        };
        return (bundle, world);
    }

    [Fact]
    public async Task BladeHeatersManualOn_IncreaseStationAuxLoadBy35KwPerUnit_AndCapDieselOutputAt1500Kw()
    {
        var (bundle, baseWorld) = CreateBaseWorld(ambientTempC: 18.0);
        var (coolState, _) = await ExecutePlantTickAsync(baseWorld, bundle);
        double baseKw = coolState.PlantBessGrid.StationAuxLoadKw - coolState.PlantBessGrid.BessThermalLoopLoadKw;

        // Enable MANUAL_ON blade heaters on all 6 turbines -> +210 kW aux demand.
        var heatedWorld = baseWorld with
        {
            TurbineFleet = baseWorld.TurbineFleet with
            {
                Turbines = baseWorld.TurbineFleet.Turbines
                    .Select(t => t with { BladeHeaterMode = BladeHeaterMode.MANUAL_ON })
                    .ToList()
            }
        };
        var (heatedState, _) = await ExecutePlantTickAsync(heatedWorld, bundle);
        double heatedKw = heatedState.PlantBessGrid.StationAuxLoadKw - heatedState.PlantBessGrid.BessThermalLoopLoadKw;
        Assert.Equal(baseKw + (baseWorld.TurbineFleet.Turbines.Count * DispatchPricingPolicy.TurbineBladeHeaterActiveKw), heatedKw, 1);

        // Under diesel blackout + BESS CHARGE_ARBITRAGE, total diesel draw stays capped at 1,500 kW.
        var blackoutDieselWorld = heatedWorld with
        {
            PlantBessGrid = heatedWorld.PlantBessGrid with
            {
                AuxBusSource = AuxBusSource.BACKUP_DIESEL_GENERATOR,
                UtilityBlackoutActive = true,
                DieselOperatingMode = AuxUnitOperatingMode.START_RUN,
                DieselFuelReservePct = 80.0,
                BessPcsMode = BessPcsMode.CHARGE_ARBITRAGE,
                BessSocPct = 30.0
            }
        };
        var (dieselState, _) = await ExecutePlantTickAsync(blackoutDieselWorld, bundle);
        Assert.True(dieselState.PlantBessGrid.SafeSubstationTelemetry.DieselActivePowerKw <= DispatchPricingPolicy.DieselRatedPowerKw + 0.1);
        Assert.Equal(DispatchPricingPolicy.DieselRatedPowerKw, dieselState.PlantBessGrid.SafeSubstationTelemetry.DieselActivePowerKw, 1);
    }

    [Fact]
    public async Task HotXfmrOnafAndNacelleHvac_IncreaseStationAuxLoad_AndBessIslandedDraw()
    {
        var (bundle, baseWorld) = CreateBaseWorld(ambientTempC: 20.0);
        baseWorld = baseWorld with
        {
            PlantBessGrid = baseWorld.PlantBessGrid with
            {
                AtsTransferMode = AtsTransferMode.MANUAL_BESS,
                AuxBusSource = AuxBusSource.BESS_ISLANDED_PCS,
                BessPcsMode = BessPcsMode.ISLANDED_BLACK_START,
                BessSocPct = 70.0
            }
        };

        var (coolState, _) = await ExecutePlantTickAsync(baseWorld, bundle);
        double coolKw = coolState.PlantBessGrid.StationAuxLoadKw - coolState.PlantBessGrid.BessThermalLoopLoadKw;
        double coolBessDrawMw = coolState.PlantBessGrid.BessNetPowerMw;

        var hotWorld = baseWorld with
        {
            WeatherSite = baseWorld.WeatherSite with { AmbientTempC = 38.0 },
            TurbineFleet = baseWorld.TurbineFleet with
            {
                Turbines = baseWorld.TurbineFleet.Turbines
                    .Select(t => t with
                    {
                        HvacCoolingMode = HvacCoolingMode.AUTO,
                        Telemetry = t.SafeTelemetry with { NacelleAmbientTempC = 36.0 }
                    })
                    .ToList()
            },
            PlantBessGrid = baseWorld.PlantBessGrid with
            {
                BessSubstationTelemetry = baseWorld.PlantBessGrid.SafeSubstationTelemetry with
                {
                    MainXfmrTopOilTempC = 72.0
                }
            }
        };

        var (hotState, _) = await ExecutePlantTickAsync(hotWorld, bundle);
        double hotKw = hotState.PlantBessGrid.StationAuxLoadKw - hotState.PlantBessGrid.BessThermalLoopLoadKw;
        double expectedDelta = DispatchPricingPolicy.SubstationXfmrOnafStage2Kw
            + (baseWorld.TurbineFleet.Turbines.Count * DispatchPricingPolicy.TurbineNacelleHvacActiveKw);
        Assert.Equal(coolKw + expectedDelta, hotKw, 1);
        Assert.True(hotState.PlantBessGrid.BessNetPowerMw > coolBessDrawMw);
    }

    [Fact]
    public async Task DeEnergizedReturnsZero_UpsShedsHeavyAcLoads_AndUpsFloatAdds25Kw()
    {
        var (bundle, baseWorld) = CreateBaseWorld(ambientTempC: -8.0);
        var loadedWorld = baseWorld with
        {
            TurbineFleet = baseWorld.TurbineFleet with
            {
                Turbines = baseWorld.TurbineFleet.Turbines
                    .Select(t => t with { BladeHeaterMode = BladeHeaterMode.MANUAL_ON })
                    .ToList()
            },
            PlantBessGrid = baseWorld.PlantBessGrid with
            {
                BessSubstationTelemetry = baseWorld.PlantBessGrid.SafeSubstationTelemetry with
                {
                    MainXfmrTopOilTempC = 70.0
                }
            }
        };

        var (acFull, _) = await ExecutePlantTickAsync(loadedWorld, bundle);
        var (upsOnly, _) = await ExecutePlantTickAsync(
            loadedWorld with
            {
                PlantBessGrid = loadedWorld.PlantBessGrid with
                {
                    AtsTransferMode = AtsTransferMode.MANUAL_UPS,
                    AuxBusSource = AuxBusSource.UPS_BATTERY,
                    UpsChargePct = 90.0
                }
            },
            bundle);
        var (upsFloat, _) = await ExecutePlantTickAsync(
            baseWorld with
            {
                PlantBessGrid = baseWorld.PlantBessGrid with
                {
                    AuxBusSource = AuxBusSource.GRID_STATION_SERVICE,
                    UpsChargePct = 90.0
                }
            },
            bundle);
        var (gridFull, _) = await ExecutePlantTickAsync(baseWorld, bundle);
        var (deEnergized, _) = await ExecutePlantTickAsync(
            loadedWorld with
            {
                PlantBessGrid = loadedWorld.PlantBessGrid with
                {
                    AtsTransferMode = AtsTransferMode.MANUAL_OFF,
                    AuxBusSource = AuxBusSource.DE_ENERGIZED
                }
            },
            bundle);

        Assert.Equal(0.0, deEnergized.PlantBessGrid.StationAuxLoadKw, 1);
        Assert.True(upsOnly.PlantBessGrid.StationAuxLoadKw < acFull.PlantBessGrid.StationAuxLoadKw);
        double expectedUpsKw = DispatchPricingPolicy.StationAuxControlHouseBaseKw
            + (baseWorld.TurbineFleet.Turbines.Count * DispatchPricingPolicy.TurbineAuxStandbyCabinetKw);
        Assert.Equal(expectedUpsKw, upsOnly.PlantBessGrid.StationAuxLoadKw, 1);
        Assert.Equal(
            DispatchPricingPolicy.UpsFloatChargeLoadKw,
            (upsFloat.PlantBessGrid.StationAuxLoadKw - upsFloat.PlantBessGrid.BessThermalLoopLoadKw)
            - (gridFull.PlantBessGrid.StationAuxLoadKw - gridFull.PlantBessGrid.BessThermalLoopLoadKw),
            1);
    }

    [Fact]
    public async Task LotoIsolatedTurbines_ReduceStationAuxLoadComparedToEnergizedFleet()
    {
        var (bundle, baseWorld) = CreateBaseWorld(ambientTempC: 18.0);
        var (allEnergized, _) = await ExecutePlantTickAsync(baseWorld, bundle);

        var halfLotoWorld = baseWorld with
        {
            TurbineFleet = baseWorld.TurbineFleet with
            {
                Turbines = baseWorld.TurbineFleet.Turbines
                    .Select((t, idx) => idx < 3
                        ? t with { LockoutReasons = t.LockoutReasons | TurbineLockoutReason.Loto }
                        : t)
                    .ToList()
            }
        };
        var (halfLoto, _) = await ExecutePlantTickAsync(halfLotoWorld, bundle);

        double diff = (allEnergized.PlantBessGrid.StationAuxLoadKw - allEnergized.PlantBessGrid.BessThermalLoopLoadKw)
            - (halfLoto.PlantBessGrid.StationAuxLoadKw - halfLoto.PlantBessGrid.BessThermalLoopLoadKw);
        Assert.Equal(3 * DispatchPricingPolicy.TurbineAuxStandbyCabinetKw, diff, 1);
    }
}
