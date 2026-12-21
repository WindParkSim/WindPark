using System.IO;
using System.Windows;
using System.Windows.Controls;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Runtime;
using WindPark.Core.Presets;
using WindPark.UI.Rendering;
using Xunit;

namespace WindPark.UI.Tests;

public sealed class PlantGridMimicTests
{
    private static string ResolveDataRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "data");
            if (Directory.Exists(Path.Combine(candidate, "maps")))
            {
                return candidate;
            }
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate WindPark data/maps directory.");
    }

    [Fact]
    public void MapPresets_EnforceNPlusOneBalancedDualBusBuildout_AcrossAllMaps()
    {
        string dataRoot = ResolveDataRoot();

        // 1. Nevada From-Scratch (0 starter, 42 pads, 7 feeders x 6): Pads 1..12 alternate FDR-001/002, then 13..18 -> FDR-003.
        var nv = MapPresetLoader.LoadMap(dataRoot, "nevada-mojave-desert").Map;
        Assert.Empty(nv.TurbinePlacements);
        for (int i = 0; i < 12; i++)
        {
            string expected = (i % 2 == 0) ? "FDR-001" : "FDR-002";
            Assert.Equal(expected, nv.ExpansionPads[i].FeederId);
        }
        for (int i = 12; i < 18; i++)
        {
            Assert.Equal("FDR-003", nv.ExpansionPads[i].FeederId);
        }

        // 2. Texas Starter (6 starter: 3 on FDR-001, 3 on FDR-002; Pads 7..12 alternate FDR-001/002; Pads 13..18 -> FDR-003).
        var tx = MapPresetLoader.LoadMap(dataRoot, "texas-high-plains").Map;
        Assert.Equal(3, tx.TurbinePlacements.Count(static p => p.FeederId == "FDR-001"));
        Assert.Equal(3, tx.TurbinePlacements.Count(static p => p.FeederId == "FDR-002"));
        for (int i = 0; i < 6; i++)
        {
            string expected = (i % 2 == 0) ? "FDR-001" : "FDR-002";
            Assert.Equal(expected, tx.ExpansionPads[i].FeederId);
        }
        for (int i = 6; i < 12; i++)
        {
            Assert.Equal("FDR-003", tx.ExpansionPads[i].FeederId);
        }

        // 3. Virginia Offshore (4 starter: 2 on FDR-001, 2 on FDR-002; Pads 5..16 alternate up to 8/8; Pads 17..24 -> FDR-003).
        var va = MapPresetLoader.LoadMap(dataRoot, "virginia-atlantic-offshore").Map;
        Assert.Equal(2, va.TurbinePlacements.Count(static p => p.FeederId == "FDR-001"));
        Assert.Equal(2, va.TurbinePlacements.Count(static p => p.FeederId == "FDR-002"));
        for (int i = 0; i < 12; i++)
        {
            string expected = (i % 2 == 0) ? "FDR-001" : "FDR-002";
            Assert.Equal(expected, va.ExpansionPads[i].FeederId);
        }
        for (int i = 12; i < 20; i++)
        {
            Assert.Equal("FDR-003", va.ExpansionPads[i].FeederId);
        }
    }

    [Fact]
    public void MimicModel_HidesZeroTurbineFeeders_AndShowsEmptyGrowthSlotsOnActiveFeeders()
    {
        string dataRoot = ResolveDataRoot();
        var nvBundle = MapPresetLoader.LoadMap(dataRoot, "nevada-mojave-desert");

        // 0 turbines (Nevada Scratch Tier 0) -> 0 visible feeders, unbuilt sub & BESS.
        var nv0World = MapPresetLoader.CreateInitialWorld(nvBundle);
        var nv0Model = PlantGridMimicModelBuilder.Build(ToSnapshot(nv0World), nvBundle.Map);
        Assert.Empty(nv0Model.VisibleFeeders);
        Assert.False(nv0Model.Substation.IsBuilt);
        Assert.False(nv0Model.Bess.IsBuilt);

        // 1 turbine -> only FDR-001 visible, 1 built + 5 empty growth slots!
        var nv1World = ScenarioBuildoutHelper.CreateScaledWorld(nvBundle, new ScenarioBuildoutOptions(TargetTurbineCount: 1, TargetSubstationTier: 1));
        var nv1Model = PlantGridMimicModelBuilder.Build(ToSnapshot(nv1World), nvBundle.Map);
        var f1 = Assert.Single(nv1Model.VisibleFeeders);
        Assert.Equal("FDR-001", f1.FeederId);
        Assert.Equal(1, f1.BuiltTurbineCount);
        Assert.Equal(6, f1.Slots.Count);
        Assert.Equal(5, f1.Slots.Count(static s => s.VisualState == MimicTurbineVisualState.EMPTY_SLOT));

        // 2 turbines (N+1) -> FDR-001 (1/6) and FDR-002 (1/6) visible; FDR-003..007 hidden!
        var nv2World = ScenarioBuildoutHelper.CreateScaledWorld(nvBundle, new ScenarioBuildoutOptions(TargetTurbineCount: 2, TargetSubstationTier: 1));
        var nv2Model = PlantGridMimicModelBuilder.Build(ToSnapshot(nv2World), nvBundle.Map);
        Assert.Equal(2, nv2Model.VisibleFeeders.Count);
        Assert.Equal(1, nv2Model.VisibleFeeders[0].BuiltTurbineCount);
        Assert.Equal(1, nv2Model.VisibleFeeders[1].BuiltTurbineCount);

        // Texas 48-Scale -> 8 visible feeders x 6 slots, zero empty slots!
        var txBundle = MapPresetLoader.LoadMap(dataRoot, "texas-high-plains");
        var tx48World = ScenarioBuildoutHelper.CreateScaledWorld(txBundle, new ScenarioBuildoutOptions(ScenarioBuildoutPreset.FULL_48_SCALE));
        var tx48Model = PlantGridMimicModelBuilder.Build(ToSnapshot(tx48World), txBundle.Map);
        Assert.Equal(8, tx48Model.VisibleFeeders.Count);
        Assert.Equal(48, tx48Model.BuiltTurbineCount);
        Assert.All(tx48Model.VisibleFeeders, f => Assert.Equal(6, f.BuiltTurbineCount));
    }

    [Fact]
    public void MimicModel_BessThreePathFlows_IdleZeroPips_WindCharge_GridImport_Discharge_AndDieselBlackoutCharge()
    {
        var baseSnap = CreateBaseSnapshot(turbineCount: 4);

        // 1. IDLE -> ALL 5 BESS flows strictly zero, TopSwitchKind = IDLE_CLOSED.
        var idleSnap = baseSnap with
        {
            PlantBessGrid = baseSnap.PlantBessGrid with
            {
                BessPcsMode = BessPcsMode.IDLE,
                SystemChargeCurrentA = 0.0,
                SystemDischargeCurrentA = 0.0,
                PoiImportMw = 0.0
            }
        };
        var idleModel = PlantGridMimicModelBuilder.Build(idleSnap);
        Assert.Equal(MimicBessVisualMode.IDLE, idleModel.Bess.VisualMode);
        Assert.Equal(0.0, idleModel.Bess.WindToBessMw);
        Assert.Equal(0.0, idleModel.Bess.GridToBessMw);
        Assert.Equal(0.0, idleModel.Bess.BessToSubMw);
        Assert.Equal(0.0, idleModel.Bess.DieselToBessMw);
        Assert.Equal(0.0, idleModel.Bess.BessToAuxMw);
        Assert.Equal(MimicSwitchKind.IDLE_CLOSED, idleModel.Bess.TopSwitchKind);

        // 2. AUTO_PLANT_BALANCE charging from Wind -> Path 1 (WindToBessMw > 0), Path 2 & 3 zero!
        var windChgSnap = baseSnap with
        {
            PlantBessGrid = baseSnap.PlantBessGrid with
            {
                BessPcsMode = BessPcsMode.AUTO_PLANT_BALANCE,
                AutoBalanceSubState = BessAutoBalanceSubState.CHARGING,
                SystemAvgVoltageV = 1320.0,
                SystemChargeCurrentA = 1515.15, // ~2.0 MW
                SystemDischargeCurrentA = 0.0,
                PoiImportMw = 0.0
            }
        };
        var windChgModel = PlantGridMimicModelBuilder.Build(windChgSnap);
        Assert.Equal(MimicBessVisualMode.AUTO, windChgModel.Bess.VisualMode);
        Assert.InRange(windChgModel.Bess.WindToBessMw, 1.9, 2.1);
        Assert.Equal(0.0, windChgModel.Bess.GridToBessMw);
        Assert.Equal(0.0, windChgModel.Bess.BessToSubMw);
        Assert.Equal(0.0, windChgModel.Bess.DieselToBessMw);

        // 3. Grid Import Arbitrage -> Path 2 downward (GridToBessMw == 4.0), Substation remains clean nominal (not thermal warn / not tripped)!
        var gridImpSnap = baseSnap with
        {
            PlantBessGrid = baseSnap.PlantBessGrid with
            {
                BessPcsMode = BessPcsMode.CHARGE_ARBITRAGE,
                SpotPriceUsdPerMwh = -12.5,
                SystemAvgVoltageV = 1320.0,
                SystemChargeCurrentA = 3030.3, // 4.0 MW
                SystemDischargeCurrentA = 0.0,
                PoiImportMw = 4.0,
                PoiExportMw = 0.0
            }
        };
        var gridImpModel = PlantGridMimicModelBuilder.Build(gridImpSnap);
        Assert.Equal(MimicBessVisualMode.CHARGE, gridImpModel.Bess.VisualMode);
        Assert.InRange(gridImpModel.Bess.GridToBessMw, 3.9, 4.1);
        Assert.Equal(0.0, gridImpModel.Bess.WindToBessMw);
        Assert.Equal(MimicSwitchKind.FLOW, gridImpModel.Bess.TopSwitchKind);
        Assert.False(gridImpModel.Substation.IsThermalWarning);
        Assert.False(gridImpModel.Substation.IsTrippedOrBlackout);

        // 4. Blackout + Backup Diesel Charging BESS -> Path 3 upward (DieselToBessMw ~1.15 MW), Path 1 & 2 zero!
        var dslChgSnap = baseSnap with
        {
            PlantBessGrid = baseSnap.PlantBessGrid with
            {
                UtilityBlackoutActive = true,
                AuxBusSource = AuxBusSource.BACKUP_DIESEL_GENERATOR,
                BessPcsMode = BessPcsMode.CHARGE_ARBITRAGE,
                SystemAvgVoltageV = 1320.0,
                SystemChargeCurrentA = 871.2, // ~1.15 MW
                SystemDischargeCurrentA = 0.0,
                PoiImportMw = 0.0,
                PoiExportMw = 0.0
            }
        };
        var dslChgModel = PlantGridMimicModelBuilder.Build(dslChgSnap);
        Assert.Equal(MimicBessVisualMode.CHARGE, dslChgModel.Bess.VisualMode);
        Assert.InRange(dslChgModel.Bess.DieselToBessMw, 1.1, 1.2);
        Assert.Equal(0.0, dslChgModel.Bess.WindToBessMw);
        Assert.Equal(0.0, dslChgModel.Bess.GridToBessMw);
        Assert.True(dslChgModel.AuxBus.DieselToAtsFlowActive);
        Assert.False(dslChgModel.AuxBus.GridAuxFeedActive);

        // 5. Blackout + BESS Islanded Black-Start -> Path 3 downward (BessToAuxMw == 0.35 MW), VisualMode == ISLANDED!
        var islSnap = baseSnap with
        {
            PlantBessGrid = baseSnap.PlantBessGrid with
            {
                UtilityBlackoutActive = true,
                AuxBusSource = AuxBusSource.BESS_ISLANDED_PCS,
                BessPcsMode = BessPcsMode.ISLANDED_BLACK_START,
                PoiExportMw = 0.0
            }
        };
        var islModel = PlantGridMimicModelBuilder.Build(islSnap);
        Assert.Equal(MimicBessVisualMode.ISLANDED, islModel.Bess.VisualMode);
        Assert.Equal(0.35, islModel.Bess.BessToAuxMw);
        Assert.Equal(0.0, islModel.Bess.BessToSubMw);
    }

    [Fact]
    public void MimicModel_VetsFaultFireZeroFlow_CommsTimeouts_ConstructionLotoVsNonLoto_AndBessRacks()
    {
        var baseSnap = CreateBaseSnapshot(turbineCount: 2);

        // 1. Both turbines faulted / on fire -> strictly 0.0 MW export and IsExporting == false!
        var faultedTurbines = new[]
        {
            baseSnap.TurbineFleet.Turbines[0] with { NacelleFireActive = true, ActivePowerMw = 2.5 },
            baseSnap.TurbineFleet.Turbines[1] with { CatastrophicFailure = true, ActivePowerMw = 2.5 }
        };
        var fireSnap = baseSnap with
        {
            TurbineFleet = baseSnap.TurbineFleet with { Turbines = faultedTurbines }
        };
        var fireModel = PlantGridMimicModelBuilder.Build(fireSnap);
        Assert.Equal(0.0, fireModel.TotalFeederGenerationMw);
        Assert.All(fireModel.VisibleFeeders, f =>
        {
            Assert.Equal(0.0, f.ExportMw);
            Assert.False(f.IsExporting);
        });
        Assert.Equal(MimicTurbineVisualState.ACTIVE_NACELLE_FIRE, fireModel.VisibleFeeders[0].Slots[0].VisualState);
        Assert.Equal(MimicTurbineVisualState.CATASTROPHIC_FAILURE, fireModel.VisibleFeeders[1].Slots[0].VisualState);

        // 2. Comms timeout on turbine PLC, Substation RTU, and BESS rack I/O -> zero rotor spin and COMMS_TIMEOUT states!
        var timeoutSnap = baseSnap with
        {
            TurbineFleet = baseSnap.TurbineFleet with
            {
                Turbines =
                [
                    baseSnap.TurbineFleet.Turbines[0] with { PlcHeartbeatOk = false, ActivePowerMw = 2.4 },
                    baseSnap.TurbineFleet.Turbines[1]
                ]
            },
            SystemHealth =
            [
                new PlayerSystemHealthRecord("SUB-001-RTU-XFMR", EngineId.PLANT_BESS_GRID, SupervisionHealthState.COMMS_LOSS, 0, 10, 3, "Timeout"),
                new PlayerSystemHealthRecord("BES-102-IO-CELL", EngineId.PLANT_BESS_GRID, SupervisionHealthState.COMMS_LOSS, 0, 10, 3, "Rack Timeout")
            ]
        };
        var timeoutModel = PlantGridMimicModelBuilder.Build(timeoutSnap);
        Assert.Equal(MimicTurbineVisualState.COMMS_TIMEOUT, timeoutModel.VisibleFeeders[0].Slots[0].VisualState);
        Assert.Equal(0.0, timeoutModel.VisibleFeeders[0].Slots[0].RotorSpeedMultiplier);
        Assert.True(timeoutModel.Substation.CommsLoss);
        Assert.Equal(MimicBessRackVisualState.COMMS_TIMEOUT, timeoutModel.Bess.Racks[1].VisualState);

        // 3. Construction LOTO vs Non-LOTO (Greenfield Tier 0->1 Sub = NO_LOTO; Upgrade Tier 1->2 Sub = LOTO_REQUIRED; BESS EOL rack + new rack build)!
        var racks = baseSnap.PlantBessGrid.SafeSubstationTelemetry.SafeRacks.ToList();
        racks[0] = racks[0] with { IsEolIsolated = true };
        var constructSnap = baseSnap with
        {
            PlantBessGrid = baseSnap.PlantBessGrid with
            {
                SubstationTier = 1,
                BessSubstationTelemetry = baseSnap.PlantBessGrid.SafeSubstationTelemetry with { BessRacks = racks }
            },
            WorkEmergency = baseSnap.WorkEmergency with
            {
                ActiveSubstationUpgrade = new SubstationUpgradeProjectRecord("SUB-UPG-T2", 2, 1_500_000, 4, RequiresFullSubstationLoto: true),
                ActiveBessConstructionProject = new BessConstructionProjectRecord("BESS-BUILD-05", "BES-105", 5, 1.0, 4000.0, 740_000, 100),
                ActiveConstructionProject = new ConstructionProjectRecord(
                    "EXP-003", 3, "TUR-003", "geared-dfig-3mw", "FDR-001", new Point2D(500, 100),
                    ConstructionStage.FOUNDATION_STAGING, 10, Array.Empty<string>(), Array.Empty<string>(), false, 2_000_000,
                    ProjectKind: ConstructionProjectKind.NEW_PAD)
            }
        };
        var constructModel = PlantGridMimicModelBuilder.Build(constructSnap);
        Assert.Equal(MimicConstructionOverlay.LOTO_REQUIRED, constructModel.Substation.ConstructionOverlay);
        Assert.Equal(MimicBessRackVisualState.FAILED_EOL, constructModel.Bess.Racks[0].VisualState);
        Assert.Equal(MimicBessRackVisualState.CONSTRUCTION_NO_LOTO, constructModel.Bess.Racks[^1].VisualState);
        Assert.Equal(MimicTurbineVisualState.CONSTRUCTION_NO_LOTO, constructModel.VisibleFeeders[0].Slots[1].VisualState);

        // Greenfield Tier 0->1 Substation Upgrade (RequiresFullSubstationLoto == false) -> NO_LOTO overlay!
        var greenfieldSubSnap = constructSnap with
        {
            PlantBessGrid = constructSnap.PlantBessGrid with { SubstationTier = 0 },
            WorkEmergency = constructSnap.WorkEmergency with
            {
                ActiveSubstationUpgrade = new SubstationUpgradeProjectRecord("SUB-UPG-T1", 1, 1_000_000, 4, RequiresFullSubstationLoto: false)
            }
        };
        var greenfieldModel = PlantGridMimicModelBuilder.Build(greenfieldSubSnap);
        Assert.Equal(MimicConstructionOverlay.NO_LOTO, greenfieldModel.Substation.ConstructionOverlay);
    }

    [Fact]
    public void SeamlessDashOffset_WrapsModuloExactPeriod_WithZeroDiscontinuity()
    {
        double p = PlantGridDiagramRenderer.HybridDashPeriod;

        // Forward direction: approaches 0 continuously and wraps back to p without step jump.
        double justBefore = PlantGridDiagramRenderer.ComputeSeamlessDashOffset(p - 0.001, p, reverse: false);
        double exactWrap = PlantGridDiagramRenderer.ComputeSeamlessDashOffset(p, p, reverse: false);
        double justAfter = PlantGridDiagramRenderer.ComputeSeamlessDashOffset(p + 0.001, p, reverse: false);
        Assert.InRange(justBefore, 0.0, 0.002);
        Assert.Equal(0.0, exactWrap, precision: 6);
        Assert.InRange(justAfter, p - 0.002, p);

        // Reverse direction: increases continuously from 0 -> p and wraps cleanly to 0.
        double revBefore = PlantGridDiagramRenderer.ComputeSeamlessDashOffset(p - 0.001, p, reverse: true);
        double revExact = PlantGridDiagramRenderer.ComputeSeamlessDashOffset(p, p, reverse: true);
        double revAfter = PlantGridDiagramRenderer.ComputeSeamlessDashOffset(p + 0.001, p, reverse: true);
        Assert.InRange(revBefore, p - 0.002, p);
        Assert.Equal(0.0, revExact, precision: 6);
        Assert.InRange(revAfter, 0.0, 0.002);
    }

    [Fact]
    public void WpfWallboardRenderer_RendersCleanlyAcrossOnshoreOffshoreAndScratch_WithInPlaceAnimation()
    {
        WpfTestStaRunner.Run(() =>
        {
            string dataRoot = ResolveDataRoot();
            var txBundle = MapPresetLoader.LoadMap(dataRoot, "texas-high-plains");
            var vaBundle = MapPresetLoader.LoadMap(dataRoot, "virginia-atlantic-offshore");
            var nvBundle = MapPresetLoader.LoadMap(dataRoot, "nevada-mojave-desert");

            var renderer = new PlantGridDiagramRenderer();
            var canvas = new Canvas { Width = 980, Height = 462 };
            canvas.Measure(new Size(980, 462));
            canvas.Arrange(new Rect(0, 0, 980, 462));

            // 1. Texas 48-Scale
            var tx48 = ScenarioBuildoutHelper.CreateScaledWorld(txBundle, new ScenarioBuildoutOptions(ScenarioBuildoutPreset.FULL_48_SCALE));
            var mTx = renderer.Render(canvas, ToSnapshot(tx48), txBundle.Map, "Texas High Plains");
            Assert.Equal(8, mTx.VisibleFeeders.Count);
            var rootEl = Assert.IsType<Canvas>(Assert.Single(canvas.Children));
            Assert.False(rootEl.IsHitTestVisible);

            // Advance 60 frames in-place without clearing visual tree!
            for (int i = 0; i < 60; i++)
            {
                renderer.AdvanceAnimationInPlace(0.033, isPaused: false);
            }
            Assert.Single(canvas.Children);

            // 2. Virginia Offshore 32-Scale
            var va32 = ScenarioBuildoutHelper.CreateScaledWorld(vaBundle, new ScenarioBuildoutOptions(ScenarioBuildoutPreset.FULL_48_SCALE));
            var mVa = renderer.Render(canvas, ToSnapshot(va32), vaBundle.Map, "Virginia Atlantic Offshore");
            Assert.True(mVa.IsOffshore);
            Assert.Equal(4, mVa.VisibleFeeders.Count);
            renderer.UpdateViewportFit(canvas);

            // 3. Nevada From-Scratch 0T
            var nv0 = MapPresetLoader.CreateInitialWorld(nvBundle);
            var mNv = renderer.Render(canvas, ToSnapshot(nv0), nvBundle.Map, "Nevada Mojave");
            Assert.Empty(mNv.VisibleFeeders);
            Assert.Single(canvas.Children);
        });
    }

    private static ScadaSnapshot CreateBaseSnapshot(int turbineCount)
    {
        var turbines = new List<TurbineUnitState>(turbineCount);
        for (int i = 0; i < turbineCount; i++)
        {
            string fdr = (i % 2 == 0) ? "FDR-001" : "FDR-002";
            turbines.Add(new TurbineUnitState(
                TurbineId: $"TUR-{i + 1:000}",
                ModelId: "geared-dfig-3mw",
                Archetype: DrivetrainArchetype.GEARED_DFIG,
                FeederId: fdr,
                Position: new Point2D(i * 400.0, (i % 2) * 500.0),
                OperationalState: TurbineOperationalState.NOMINAL,
                ActivePowerMw: 2.5,
                DerateCapPct: 100.0,
                LotoLocked: false,
                BreakerClosed: true,
                HousingSealIntegrityPct: 98.0,
                GroundFaultAlarm: false,
                PlcHeartbeatOk: true,
                NacelleMoistureAlert: false,
                RatedPowerMw: 3.0));
        }

        double totalMw = turbines.Sum(static t => t.ActivePowerMw);
        return new ScadaSnapshot(
            SchemaVersion: "0.3.0",
            Tick: 120,
            WeatherSite: new WeatherSiteState(
                SchemaVersion: "0.3.0",
                Tick: 120,
                FreeStreamWindSpeedMps: 9.2,
                GustWindSpeedMps: 11.4,
                WindDirectionDeg: 225.0,
                AirDensityKgM3: 1.225,
                AmbientTempC: 18.0,
                PrecipitationMmph: 0.0,
                CraneMobilizationAllowed: true,
                RoadTransitMultiplier: 1.0,
                TurbineWindSamples: new Dictionary<string, TurbineWindSample>(),
                SiteAccessMode: SiteAccessMode.ONSHORE,
                MapId: "texas-high-plains"),
            TurbineFleet: new TurbineFleetState("0.3.0", 120, turbines),
            PlantBessGrid: new PlantBessGridState(
                SchemaVersion: "0.3.0",
                Tick: 120,
                PlantPosture: PlantPosture.NORMAL_AUTO_DISPATCH,
                AuxBusSource: AuxBusSource.GRID_STATION_SERVICE,
                BessPcsMode: BessPcsMode.IDLE,
                BessSocPct: 68.0,
                BessSohPct: 99.1,
                PoiExportMw: totalMw,
                SpotPriceUsdPerMwh: 58.4,
                CashBalanceUsd: 5_000_000.0,
                TickRevenueUsd: 20.0,
                TickOpexUsd: 5.0,
                GridDemandMw: totalMw * 0.9,
                ElectricalAssets: DispatchPricingPolicy.CreateDefaultElectricalAssets(),
                BessSubstationTelemetry: PlantBessSubstationTelemetry.Default,
                BessRatedPowerMw: 4.0,
                BessCapacityMwh: 16.0,
                SubstationTier: 1,
                EffectivePoiCapMw: 145.0,
                MaxExportMw: 145.0),
            WorkEmergency: new WorkEmergencyState("0.3.0", 120, 10.0, 2, 0, 0),
            ActiveAlarms: Array.Empty<EventEnvelope>(),
            SystemHealth: Array.Empty<PlayerSystemHealthRecord>(),
            PlantKpis: new PlantKpis(totalMw, 100.0, 83.0, 0, 0));
    }

    private static ScadaSnapshot ToSnapshot(SimulationWorldState w) => new(
        SchemaVersion: "0.3.0",
        Tick: w.Tick,
        WeatherSite: w.WeatherSite,
        TurbineFleet: w.TurbineFleet,
        PlantBessGrid: w.PlantBessGrid,
        WorkEmergency: w.WorkEmergency,
        ActiveAlarms: Array.Empty<EventEnvelope>(),
        SystemHealth: Array.Empty<PlayerSystemHealthRecord>(),
        PlantKpis: new PlantKpis(w.PlantBessGrid.PoiExportMw, 100.0, 50.0, 0, 0));
}
