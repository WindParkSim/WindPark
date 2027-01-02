using WindPark.Adapters.Catalog;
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
using WindPark.Engines.WorkFleetEmergency;
using Xunit;

namespace WindPark.Tests.Integration;

/// <summary>
/// BL-183 closed-loop regression suite covering thermal inertia & hot-restart interlock,
/// hysteresis anti-chatter, Mojave dust/gearbox/brake balance, biome-aware rain,
/// greenfield Chaos hold/crew/burn-in gates, stateless crane debounce, AUX-205 standby advisory,
/// and alarm code/prefix disambiguation.
/// </summary>
public sealed class Bl183PlaytestBugRegressionTests
{
    private static readonly string DataDir = MapPresetLoader.LocateDataDirectory();

    [Fact]
    public async Task ThermalInertiaAndHotRestartInterlock_SingleFireTripAndBlocksHotRestart()
    {
        var bundle = MapPresetLoader.LoadMap(DataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 11.5);
        var engine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);

        var t0 = world.TurbineFleet.Turbines[0];
        t0 = t0 with
        {
            OperationalState = TurbineOperationalState.NOMINAL,
            IntakeFilterFoulingPct = 88.0,
            Telemetry = t0.SafeTelemetry with
            {
                StatorWindingTempC = 82.0,
                ConverterTempC = 64.0
            }
        };
        var turbines = world.TurbineFleet.Turbines.ToList();
        turbines[0] = t0;
        world = world with
        {
            WeatherSite = world.WeatherSite with
            {
                AmbientTempC = 44.0,
                AirDensityKgM3 = Math.Round(1.225 * (288.15 / (273.15 + 44.0)), 4),
                DustStormIntensityRatio = 0.8
            },
            TurbineFleet = world.TurbineFleet with { Turbines = turbines }
        };

        var events = new List<EventEnvelope>();
        double maxSingleTickJump = 0.0;
        double prevTemp = world.TurbineFleet.Turbines[0].SafeTelemetry.StatorWindingTempC;

        for (int tick = 1; tick <= 80; tick++)
        {
            var output = await engine.ExecuteTickAsync(
                new EngineTickInput(tick, 1, world, [], [], new DeterministicRng(183001UL, "turbine-subsystems", tick)),
                CancellationToken.None);
            world = output.StatePatch!(world);
            events.AddRange(output.EmittedEvents);

            var cur = world.TurbineFleet.Turbines[0];
            double jump = Math.Abs(cur.SafeTelemetry.StatorWindingTempC - prevTemp);
            if (jump > maxSingleTickJump) maxSingleTickJump = jump;
            prevTemp = cur.SafeTelemetry.StatorWindingTempC;

            if (cur.OperationalState == TurbineOperationalState.FAULT_TRIP)
                break;
        }

        var tripped = world.TurbineFleet.Turbines[0];
        Assert.Equal(TurbineOperationalState.FAULT_TRIP, tripped.OperationalState);
        Assert.True(maxSingleTickJump < 12.0, $"Thermal inertia violated: max 1-min stator temp jump was {maxSingleTickJump:F2} C.");
        Assert.True(events.Count(e => e.AlarmCode == "TUR-104" && e.TargetEntityId == "TUR-001") <= 1);
        Assert.Equal(1, events.Count(e => e.AlarmCode is "THERM-401" or "CONV-401" && e.TargetEntityId == "TUR-001"));

        // Hot restart while stator/converter remain above cooldown thresholds must be rejected.
        var hotUnit = tripped with
        {
            OperationalState = TurbineOperationalState.FAULT_TRIP,
            Telemetry = tripped.SafeTelemetry with
            {
                StatorWindingTempC = 104.0,
                ConverterTempC = 90.0
            }
        };
        var hotList = world.TurbineFleet.Turbines.ToList();
        hotList[0] = hotUnit;
        var hotWorld = world with { TurbineFleet = world.TurbineFleet with { Turbines = hotList } };

        var restartCmd = new CommandEnvelope(
            "cmd-hot-restart", 99, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.COMMAND_TURBINE_RESTART, new Dictionary<string, string>());
        var outHot = await engine.ExecuteTickAsync(
            new EngineTickInput(99, 1, hotWorld, [restartCmd], [], new DeterministicRng(183002UL, "turbine-subsystems", 99)),
            CancellationToken.None);

        var receipt = outHot.EmittedEvents.FirstOrDefault(e => e.EventType == ActionButtonCatalog.ActuatorReceiptEventType);
        Assert.NotNull(receipt);
        Assert.Equal("REJECTED", receipt.Metadata!["progressState"]);
    }

    [Fact]
    public void AlarmHysteresis_PreventsChatterInsideDeadband()
    {
        uint mask = 0u;

        // Rising hysteresis: trips at >= 115, stays latched at 110, clears only at <= 105.
        bool trip1 = AlarmHysteresis.EvaluateRising(ref mask, (uint)TurbineAlarmHysteresisFlags.StatorWarn, 115.0, 115.0, 105.0);
        bool trip2 = AlarmHysteresis.EvaluateRising(ref mask, (uint)TurbineAlarmHysteresisFlags.StatorWarn, 110.0, 115.0, 105.0);
        bool trip3 = AlarmHysteresis.EvaluateRising(ref mask, (uint)TurbineAlarmHysteresisFlags.StatorWarn, 116.0, 115.0, 105.0);
        Assert.True(trip1);
        Assert.False(trip2);
        Assert.False(trip3);

        AlarmHysteresis.ClearIfAtOrBelow(ref mask, (uint)TurbineAlarmHysteresisFlags.StatorWarn, 104.5, 105.0);
        bool tripAfterClear = AlarmHysteresis.EvaluateRising(ref mask, (uint)TurbineAlarmHysteresisFlags.StatorWarn, 115.2, 115.0, 105.0);
        Assert.True(tripAfterClear);

        // Falling hysteresis: triggers at <= 5.0, clears only at >= 6.5.
        bool fall1 = AlarmHysteresis.EvaluateFalling(ref mask, (uint)TurbineAlarmHysteresisFlags.CoolerTopDeltaT, 4.8, 5.0, 6.5);
        bool fall2 = AlarmHysteresis.EvaluateFalling(ref mask, (uint)TurbineAlarmHysteresisFlags.CoolerTopDeltaT, 5.8, 5.0, 6.5);
        bool fall3 = AlarmHysteresis.EvaluateFalling(ref mask, (uint)TurbineAlarmHysteresisFlags.CoolerTopDeltaT, 4.5, 5.0, 6.5);
        Assert.True(fall1);
        Assert.False(fall2);
        Assert.False(fall3);
    }

    [Fact]
    public async Task SixHourMojaveDustStormAndGearboxAndYawBrake_StayWithinRealisticBounds()
    {
        var bundle = MapPresetLoader.LoadMap(DataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 8.5);

        // 1) 6-hour heavy Mojave dust storm (360 min) on fresh substation + turbine must not trigger XFMR-402 or COOL-201.
        var turbineEngine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);
        var plantEngine = new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile);

        var t0 = world.TurbineFleet.Turbines[0];
        t0 = t0 with
        {
            IntakeFilterFoulingPct = 0.0,
            YawBrakeDragActive = true,
            Telemetry = t0.SafeTelemetry with
            {
                GearboxOilTempC = 72.0,
                BrakePadWearPct = 10.0
            }
        };
        var turbines = world.TurbineFleet.Turbines.ToList();
        turbines[0] = t0;
        var dustWorld = world with
        {
            WeatherSite = world.WeatherSite with
            {
                AmbientTempC = 38.0,
                DustStormIntensityRatio = 0.90,
                SmokePlumeDensityRatio = 0.0
            },
            TurbineFleet = world.TurbineFleet with { Turbines = turbines }
        };

        var allEvents = new List<EventEnvelope>();
        double startBrakeWear = t0.SafeTelemetry.BrakePadWearPct;
        double startGearWear = t0.SafeTelemetry.GearboxWearPct;

        for (int t = 1; t <= 36; t++) // 36 x 10 min = 6 hours
        {
            var tOut = await turbineEngine.ExecuteTickAsync(
                new EngineTickInput(t, 10, dustWorld, [], [], new DeterministicRng(183003UL, "turbine-subsystems", t)),
                CancellationToken.None);
            dustWorld = tOut.StatePatch!(dustWorld);
            allEvents.AddRange(tOut.EmittedEvents);

            var pOut = await plantEngine.ExecuteTickAsync(
                new EngineTickInput(t, 10, dustWorld, [], [], new DeterministicRng(183003UL, "plant-bess-grid", t)),
                CancellationToken.None);
            dustWorld = pOut.StatePatch!(dustWorld);
            allEvents.AddRange(pOut.EmittedEvents);
        }

        Assert.DoesNotContain(allEvents, e => e.AlarmCode == "XFMR-402");
        Assert.DoesNotContain(allEvents, e => e.AlarmCode == "COOL-201" && e.TargetEntityId == "TUR-001");

        var afterTurbine = dustWorld.TurbineFleet.Turbines[0];
        Assert.Equal(startBrakeWear, afterTurbine.SafeTelemetry.BrakePadWearPct, precision: 4);
        Assert.True(afterTurbine.SafeTelemetry.GearboxOilTempC < 84.0,
            $"Expected gearbox oil temp < 84 C during 6h dust storm, got {afterTurbine.SafeTelemetry.GearboxOilTempC:F1} C.");
        double pittingStage = dustWorld.SafeDomainInternal.SafeTurbines.GetValueOrDefault("TUR-001")?.BearingMicroPittingStage ?? 0.0;
        Assert.True(pittingStage < 0.05,
            $"Unexpected gearbox micro-pitting progression at ~72 C oil temp: stage={pittingStage:F3}");
        double gearWearDelta = afterTurbine.SafeTelemetry.GearboxWearPct - startGearWear;
        Assert.True(gearWearDelta < 0.80,
            $"Unexpected gearbox wear jump over 6h: delta={gearWearDelta:F4}%");
    }

    [Fact]
    public async Task BiomeRainSanity_ThirtyDayMojaveProducesFarLessRainThanMichigan()
    {
        var nvBundle = MapPresetLoader.LoadMap(DataDir, "nevada-mojave-desert");
        var miBundle = MapPresetLoader.LoadMap(DataDir, "michigan-upper-peninsula");
        var nvWorld = MapPresetLoader.CreateInitialWorld(nvBundle);
        var miWorld = MapPresetLoader.CreateInitialWorld(miBundle);

        var nvEngine = new WeatherSiteEngine(enableDynamicRainFronts: true, siteModifiers: nvBundle.Map.SiteModifiers);
        var miEngine = new WeatherSiteEngine(enableDynamicRainFronts: true, siteModifiers: miBundle.Map.SiteModifiers);

        int nvRainHours = 0;
        int miRainHours = 0;
        for (int h = 1; h <= 720; h++) // 30 simulated days at 60 min/tick
        {
            var nvOut = await nvEngine.ExecuteTickAsync(
                new EngineTickInput(h, 60, nvWorld, [], [], new DeterministicRng(183004UL, "weather-site", h)),
                CancellationToken.None);
            nvWorld = nvOut.StatePatch!(nvWorld);
            if (nvWorld.WeatherSite.PrecipitationMmph >= 0.5) nvRainHours++;

            var miOut = await miEngine.ExecuteTickAsync(
                new EngineTickInput(h, 60, miWorld, [], [], new DeterministicRng(183004UL, "weather-site", h)),
                CancellationToken.None);
            miWorld = miOut.StatePatch!(miWorld);
            if (miWorld.WeatherSite.PrecipitationMmph >= 0.5) miRainHours++;
        }

        Assert.True(nvRainHours <= 96, $"Expected Mojave 30-day rain hours <= 96, got {nvRainHours}.");
        Assert.True(miRainHours >= nvRainHours, $"Expected Michigan ({miRainHours}h) >= Mojave ({nvRainHours}h) rain hours.");
    }

    [Fact]
    public async Task GreenfieldNevadaChaosPacing_RespectsHoldDaysAndDebugBypass()
    {
        var nvBundle = MapPresetLoader.LoadMap(DataDir, "nevada-mojave-desert");
        Assert.Equal(10, nvBundle.Map.ChaosHoldDays);

        var world = MapPresetLoader.CreateInitialWorld(nvBundle);
        world = world with { WeatherSite = world.WeatherSite with { DayNumber = 5 } };

        var chaosNormal = new ChaosEngine(
            map: nvBundle.Map,
            events: nvBundle.Events.Values,
            wrenches: nvBundle.Wrenches.Values,
            bypassHoldPeriods: false);
        var normalEvents = new List<EventEnvelope>();
        for (int t = 1; t <= 120; t++)
        {
            var outp = await chaosNormal.ExecuteTickAsync(
                new EngineTickInput(t, 1, world, [], [], new DeterministicRng(183005UL, "chaos-engine", t)),
                CancellationToken.None);
            world = outp.StatePatch!(world);
            normalEvents.AddRange(outp.EmittedEvents);
        }

        Assert.DoesNotContain(normalEvents, e => e.EventType == "INTERNAL_EVENT_EFFECT");

        // Debug trigger bypasses hold period even on Day 5.
        var debugCmd = new CommandEnvelope(
            "cmd-dbg-ev", 121, CommandIssuer.DEBUG_TOOLS, EngineId.CHAOS_ENGINE, "SUB-001",
            CommandType.DEBUG_TRIGGER_EVENT, new Dictionary<string, string> { ["eventId"] = "substation-xfmr-cooling-dga-creep" });
        var outDbg = await chaosNormal.ExecuteTickAsync(
            new EngineTickInput(121, 1, world, [debugCmd], [], new DeterministicRng(183005UL, "chaos-engine", 121)),
            CancellationToken.None);
        Assert.Contains(outDbg.EmittedEvents, e =>
            e.EventType == "INTERNAL_EVENT_EFFECT" || e.EventType == ActionButtonCatalog.ActuatorReceiptEventType);
    }

    [Fact]
    public async Task CraneStandbyDebounce_IsStatelessAcrossReloadAndSymmetric()
    {
        var bundle = MapPresetLoader.LoadMap(DataDir, "nevada-mojave-desert");
        var world = MapPresetLoader.CreateInitialWorld(bundle);

        var booking = new CraneBookingRecord(
            BookingId: "CRN-TEST-1",
            WorkOrderId: "CONSTR-TEST-1",
            TargetEntityId: "TUR-001",
            AssetLabel: "600t Crawler Crane",
            Status: CraneBookingStatus.WEATHER_STANDBY,
            MobilizationTicksRemaining: 0,
            DailyStandbyRateUsd: 12000.0,
            AccruedStandbyFeesUsd: 0.0,
            IsOffshoreJackUp: false);

        // Pre-seed persisted standby alert active state as if loaded from a save file mid-standby.
        world = world with
        {
            WeatherSite = world.WeatherSite with
            {
                FreeStreamWindSpeedMps = 6.0,
                GustWindSpeedMps = 8.0,
                CraneMobilizationAllowed = true
            },
            WorkEmergency = world.WorkEmergency with
            {
                CraneBookings = [booking]
            },
            DomainInternal = world.SafeDomainInternal with
            {
                WorkEmergency = new WorkEmergencyInternalState(
                    CraneStandbyAlerts: new Dictionary<string, CraneStandbyAlertState>
                    {
                        [booking.BookingId] = new CraneStandbyAlertState(10, StandbyAlertActive: true)
                    })
            }
        };

        // Construct a brand-new engine instance to prove zero hidden in-memory state is needed.
        var freshEngine = new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels);
        var outClear = await freshEngine.ExecuteTickAsync(
            new EngineTickInput(11, 1, world, [], [], new DeterministicRng(183006UL, "work-fleet-emergency", 11)),
            CancellationToken.None);
        Assert.Contains(outClear.EmittedEvents, e => e.AlarmCode == "LOG-104");

        // Second clear without an intervening LOG-201 must not emit another orphan LOG-104.
        var nextWorld = outClear.StatePatch!(world);
        var resetStandbyBooking = (nextWorld.WorkEmergency.CraneBookings ?? []).ToList();
        resetStandbyBooking[0] = resetStandbyBooking[0] with { Status = CraneBookingStatus.WEATHER_STANDBY };
        nextWorld = nextWorld with
        {
            WorkEmergency = nextWorld.WorkEmergency with { CraneBookings = resetStandbyBooking },
            WeatherSite = nextWorld.WeatherSite with { CraneMobilizationAllowed = true }
        };
        var freshEngine2 = new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels);
        var outNoOrphan = await freshEngine2.ExecuteTickAsync(
            new EngineTickInput(12, 1, nextWorld, [], [], new DeterministicRng(183006UL, "work-fleet-emergency", 12)),
            CancellationToken.None);
        Assert.DoesNotContain(outNoOrphan.EmittedEvents, e => e.AlarmCode == "LOG-104");
    }

    [Fact]
    public async Task AuxStandbyPrerequisitesUnready_EmitsAux205ForBothGen001AndUps001()
    {
        var bundle = MapPresetLoader.LoadMap(DataDir, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var assets = world.PlantBessGrid.ElectricalAssets!.Select(a =>
            a.AssetId is "GEN-001" or "UPS-001" ? a with { BreakerClosed = false } : a).ToList();

        world = world with
        {
            PlantBessGrid = world.PlantBessGrid with
            {
                IsDieselBuilt = true,
                IsUpsBuilt = true,
                DieselFuelReservePct = 0.0,
                UpsChargePct = 0.0,
                DieselOperatingMode = AuxUnitOperatingMode.IDLE_OFF,
                UpsOperatingMode = AuxUnitOperatingMode.IDLE_OFF,
                ElectricalAssets = assets
            }
        };

        var engine = new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile);
        var genCmd = new CommandEnvelope(
            "cmd-gen-stby", 1, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "GEN-001",
            CommandType.SET_AUX_UNIT_MODE, new Dictionary<string, string> { ["mode"] = "AUTO_STANDBY" });
        var upsCmd = new CommandEnvelope(
            "cmd-ups-stby", 1, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "UPS-001",
            CommandType.SET_AUX_UNIT_MODE, new Dictionary<string, string> { ["mode"] = "AUTO_STANDBY" });

        var outp = await engine.ExecuteTickAsync(
            new EngineTickInput(1, 1, world, [genCmd, upsCmd], [], new DeterministicRng(183007UL, "plant-bess-grid", 1)),
            CancellationToken.None);

        var aux205 = outp.EmittedEvents.Where(e => e.AlarmCode == "AUX-205").ToList();
        Assert.Equal(2, aux205.Count);
        Assert.Contains(aux205, e => e.TargetEntityId == "GEN-001" && e.Severity == AlarmSeverity.ADVISORY);
        Assert.Contains(aux205, e => e.TargetEntityId == "UPS-001" && e.Severity == AlarmSeverity.ADVISORY);
        Assert.All(outp.EmittedEvents.Where(e => e.EventType == ActionButtonCatalog.ActuatorReceiptEventType),
            r => Assert.Equal("COMPLETED", r.Metadata!["progressState"]));
    }

    [Fact]
    public async Task DisambiguatedAlarmCodesAndCopy_Ops105BranchesOnshoreVsOffshore()
    {
        var onshoreBundle = MapPresetLoader.LoadMap(DataDir, "nevada-mojave-desert");
        var offshoreBundle = MapPresetLoader.LoadMap(DataDir, "virginia-atlantic-offshore");

        var onshoreWorld = MapPresetLoader.CreateInitialWorld(onshoreBundle);
        var offshoreWorld = MapPresetLoader.CreateInitialWorld(offshoreBundle);

        var frictionEvent = TestEventFactory.Create(
            EventId: "ev-crew-friction-1",
            Tick: 1,
            SourceEngine: EngineId.CHAOS_ENGINE,
            TargetEntityId: "ADM-001",
            EventType: "INTERNAL_WRENCH_EFFECT",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: "Crew transit friction test",
            Metadata: new Dictionary<string, string>
            {
                ["category"] = "CREW_OPS_FRICTION"
            });

        var onEngine = new WorkFleetEmergencyEngine(activeMap: onshoreBundle.Map, turbineModels: onshoreBundle.TurbineModels);
        var offEngine = new WorkFleetEmergencyEngine(activeMap: offshoreBundle.Map, turbineModels: offshoreBundle.TurbineModels);

        var onOut = await onEngine.ExecuteTickAsync(
            new EngineTickInput(1, 1, onshoreWorld, [], [frictionEvent], new DeterministicRng(183008UL, "work-fleet-emergency", 1)),
            CancellationToken.None);
        var offOut = await offEngine.ExecuteTickAsync(
            new EngineTickInput(1, 1, offshoreWorld, [], [frictionEvent], new DeterministicRng(183008UL, "work-fleet-emergency", 1)),
            CancellationToken.None);

        var onOps = onOut.EmittedEvents.FirstOrDefault(e => e.AlarmCode == "OPS-105");
        var offOps = offOut.EmittedEvents.FirstOrDefault(e => e.AlarmCode == "OPS-105");

        Assert.NotNull(onOps);
        Assert.Equal(EventChannel.MESSAGE, onOps.Channel);
        string onSummary = MessageCatalog.Default.FormatSummary(onOps);
        Assert.Contains("haul road", onSummary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("marine", onSummary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CTV", onSummary, StringComparison.OrdinalIgnoreCase);

        Assert.NotNull(offOps);
        Assert.Equal(EventChannel.MESSAGE, offOps.Channel);
        string offSummary = MessageCatalog.Default.FormatSummary(offOps);
        Assert.Contains("marine CTV", offSummary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("haul road", offSummary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("tire puncture", offSummary, StringComparison.OrdinalIgnoreCase);

        Assert.DoesNotContain(onOut.EmittedEvents, e => e.AlarmCode == "OPS-201");
        Assert.DoesNotContain(offOut.EmittedEvents, e => e.AlarmCode == "OPS-201");
    }
}
