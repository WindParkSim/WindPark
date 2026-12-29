using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Persistence;
using Xunit;

namespace WindPark.Tests.Integration;

public sealed class LidarAndSonicAnemometerRetrofitTests
{
    private static async Task<SimulationWorldState> RunTurbineTicksAsync(
        bool installSpinnerLidar,
        bool installHeatedSonic,
        double ambientTempC,
        double precipitationMmph,
        double bladeIcePct,
        double windMps,
        double gustMps,
        double localTurbulenceRatio,
        int ticks)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: windMps);
        var retrofits = new List<string>();
        if (installSpinnerLidar) retrofits.Add("SPINNER_LIDAR_PACK");
        if (installHeatedSonic) retrofits.Add("HEATED_SONIC_ANEMOMETER");

        var t0 = baseWorld.TurbineFleet.Turbines[0];
        var caps = bundle.TurbineModels[t0.ModelId].EffectiveCapabilities.WithInstalledRetrofits(retrofits);
        var sensors = SensorCatalog.EnsureAllTurbineSensors(t0.Sensors, t0.TurbineId, t0.Archetype, 1, caps);

        var world = baseWorld with
        {
            WeatherSite = baseWorld.WeatherSite with
            {
                AmbientTempC = ambientTempC,
                PrecipitationMmph = precipitationMmph,
                FreeStreamWindSpeedMps = windMps,
                GustWindSpeedMps = gustMps,
                TurbineWindSamples = new Dictionary<string, TurbineWindSample>(StringComparer.OrdinalIgnoreCase)
                {
                    [t0.TurbineId] = new TurbineWindSample(
                        EffectiveWindSpeedMps: windMps,
                        WakeDeficitRatio: 0.0,
                        LocalTurbulenceRatio: localTurbulenceRatio,
                        BladeIceAccumulationPct: bladeIcePct)
                }
            },
            TurbineFleet = baseWorld.TurbineFleet with
            {
                Turbines = baseWorld.TurbineFleet.Turbines
                    .Select((t, i) => i == 0
                        ? t with
                        {
                            InstalledRetrofits = retrofits,
                            Sensors = sensors,
                            BladeIceAccumulationPct = bladeIcePct
                        }
                        : t)
                    .ToList()
            }
        };

        var engine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);
        for (int i = 0; i < ticks; i++)
        {
            long nextTick = world.Tick + 1;
            var outp = await engine.ExecuteTickAsync(
                new EngineTickInput(
                    Tick: nextTick,
                    SimulatedMinutesPerTick: 60,
                    ReadOnlyWorld: world,
                    Commands: [],
                    IncomingEvents: [],
                    Rng: new WindPark.Core.Rng.DeterministicRng(16201UL, "TURBINE_SUBSYSTEMS", nextTick)),
                CancellationToken.None);
            world = outp.StatePatch!(world);
            // Keep synthetic icing/weather stable across ticks for isolated comparison.
            world = world with
            {
                Tick = nextTick,
                TurbineFleet = world.TurbineFleet with
                {
                    Turbines = world.TurbineFleet.Turbines
                        .Select((t, idx) => idx == 0 ? t with { BladeIceAccumulationPct = bladeIcePct } : t)
                        .ToList()
                }
            };
        }

        return world;
    }

    [Fact]
    public async Task SpinnerLidarPack_ReducesCyclicWearInTurbulentGusts_AndRegistersSensorWithCommsLossCascade()
    {
        var unequipped = await RunTurbineTicksAsync(
            installSpinnerLidar: false, installHeatedSonic: false,
            ambientTempC: 18.0, precipitationMmph: 0.0, bladeIcePct: 0.0,
            windMps: 12.5, gustMps: 17.0, localTurbulenceRatio: 0.22, ticks: 24);
        var equipped = await RunTurbineTicksAsync(
            installSpinnerLidar: true, installHeatedSonic: false,
            ambientTempC: 18.0, precipitationMmph: 0.0, bladeIcePct: 0.0,
            windMps: 12.5, gustMps: 17.0, localTurbulenceRatio: 0.22, ticks: 24);

        var tOff = unequipped.TurbineFleet.Turbines[0];
        var tOn = equipped.TurbineFleet.Turbines[0];

        Assert.True(tOn.SafeTelemetry.LeadingEdgeErosionPct < tOff.SafeTelemetry.LeadingEdgeErosionPct);
        Assert.True(tOn.SafeTelemetry.GearboxWearPct < tOff.SafeTelemetry.GearboxWearPct);
        Assert.True(tOn.SafeTelemetry.LidarPreviewWindSpeedMps > 12.5);
        Assert.DoesNotContain(tOff.Sensors!, s => s.SensorId.EndsWith("-LIDAR-INFL", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(tOn.Sensors!, s => s.SensorId == $"{tOn.TurbineId}-LIDAR-INFL");

        // Verify COMMS_LOSS cascade when PLC-PTCH is down.
        var supRecords = new[]
        {
            new SubsystemSupervisionRecord(
                ModuleId: $"{tOn.TurbineId}-rotor-blades-pitch",
                OwnerEngine: EngineId.TURBINE_SUBSYSTEMS,
                CriticalityTier: CriticalityTier.TIER_2_SUBSYSTEM_SUPERVISED,
                HealthState: SupervisionHealthState.COMMS_LOSS,
                SimulatedLatencyTicks: 0,
                LastHeartbeatTick: equipped.Tick,
                ConsecutiveFaultCount: 1,
                LastFaultSummary: "Pitch PLC offline")
        };
        var snap = ScadaSnapshotProjector.Project(equipped, [], supRecords);
        var lidarItem = ScadaSensorStatusBuilder.FindSensorById(snap, $"{tOn.TurbineId}-LIDAR-INFL");
        Assert.NotNull(lidarItem);
        Assert.Equal(ScadaSensorHealthLevel.COMMS_LOSS, lidarItem!.HealthLevel);
    }

    [Fact]
    public async Task HeatedSonicAnemometer_PreventsIcingQualityDegradationAndCapturePenalty_AndRegistersTiSensor()
    {
        var unheated = await RunTurbineTicksAsync(
            installSpinnerLidar: false, installHeatedSonic: false,
            ambientTempC: -3.0, precipitationMmph: 2.5, bladeIcePct: 50.0,
            windMps: 10.5, gustMps: 12.0, localTurbulenceRatio: 0.16, ticks: 2);
        var heated = await RunTurbineTicksAsync(
            installSpinnerLidar: false, installHeatedSonic: true,
            ambientTempC: -3.0, precipitationMmph: 2.5, bladeIcePct: 50.0,
            windMps: 10.5, gustMps: 12.0, localTurbulenceRatio: 0.16, ticks: 2);

        var tOff = unheated.TurbineFleet.Turbines[0];
        var tOn = heated.TurbineFleet.Turbines[0];

        Assert.Equal(SensorQualityFlag.BAD, tOff.SafeTelemetry.AnemometerQuality);
        Assert.Equal(SensorQualityFlag.GOOD, tOn.SafeTelemetry.AnemometerQuality);
        Assert.True(tOn.ActivePowerMw > tOff.ActivePowerMw, $"Expected heated sonic ({tOn.ActivePowerMw:F3} MW) > iced cup ({tOff.ActivePowerMw:F3} MW).");

        var snapOff = ScadaSnapshotProjector.Project(unheated, [], []);
        var anemOff = ScadaSensorStatusBuilder.FindSensorById(snapOff, $"{tOff.TurbineId}-NAC-ANEM");
        Assert.NotNull(anemOff);
        Assert.Equal(SensorQualityFlag.BAD, anemOff!.QualityFlag);
        Assert.Equal("BAD QUALITY", anemOff.StatusLabel);

        var snapOn = ScadaSnapshotProjector.Project(heated, [], []);
        var anemOn = ScadaSensorStatusBuilder.FindSensorById(snapOn, $"{tOn.TurbineId}-NAC-ANEM");
        Assert.NotNull(anemOn);
        Assert.Equal(SensorQualityFlag.GOOD, anemOn!.QualityFlag);
        var tiOn = ScadaSensorStatusBuilder.FindSensorById(snapOn, $"{tOn.TurbineId}-ANEM-TI");
        Assert.NotNull(tiOn);
        Assert.Equal(16.0, tiOn!.CurrentNumericValue, 1);
    }

    [Fact]
    public async Task RetrofitSensorsAndQualityFlag_RoundTripThroughSaveSerializer()
    {
        var world = await RunTurbineTicksAsync(
            installSpinnerLidar: true, installHeatedSonic: true,
            ambientTempC: 12.0, precipitationMmph: 0.0, bladeIcePct: 0.0,
            windMps: 10.0, gustMps: 11.5, localTurbulenceRatio: 0.13, ticks: 2);
        var doc = new SaveGameDocument(
            SchemaVersion: SaveGameMigrator.CurrentSchemaVersion,
            SaveId: "retrofit-test",
            MapId: "texas-high-plains",
            SavedAtIso: DateTimeOffset.UtcNow.ToString("O"),
            MasterSeed: 16301UL,
            CurrentTick: world.Tick,
            State: world,
            HistorianSummary: new SaveHistorianSummary(0, 0),
            MapTitle: "Texas High Plains",
            SimulatedMinutesPerTick: 10);

        var roundTrip = SaveGameSerializer.Deserialize(SaveGameSerializer.Serialize(doc));
        var t0 = roundTrip.State.TurbineFleet.Turbines[0];
        Assert.Contains("SPINNER_LIDAR_PACK", t0.SafeInstalledRetrofits);
        Assert.Contains("HEATED_SONIC_ANEMOMETER", t0.SafeInstalledRetrofits);
        Assert.Contains(t0.Sensors!, s => s.SensorId == $"{t0.TurbineId}-LIDAR-INFL");
        Assert.Contains(t0.Sensors!, s => s.SensorId == $"{t0.TurbineId}-ANEM-TI");
        Assert.Equal(SensorQualityFlag.GOOD, t0.SafeTelemetry.AnemometerQuality);
    }
}
