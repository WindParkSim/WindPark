using System.IO;
using System.Windows;
using System.Windows.Controls;
using WindPark.Adapters.CommandRouter;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Runtime;
using WindPark.Core.Presets;
using WindPark.UI;
using WindPark.UI.Rendering;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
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

        // 0 turbines (Nevada Scratch Tier 0) -> 0 visible feeders, unbuilt sub & BESS, and ZERO phantom ATS -> UPS power flow!
        var nv0World = MapPresetLoader.CreateInitialWorld(nvBundle);
        var nv0Model = PlantGridMimicModelBuilder.Build(ToSnapshot(nv0World), nvBundle.Map);
        Assert.Empty(nv0Model.VisibleFeeders);
        Assert.False(nv0Model.Substation.IsBuilt);
        Assert.False(nv0Model.Bess.IsBuilt);
        Assert.False(nv0Model.AuxBus.AtsPower.IsReceivingPower);
        Assert.Equal(MimicAtsInputFeed.NONE, nv0Model.AuxBus.AtsPower.ActiveInputFeed);
        Assert.False(nv0Model.AuxBus.AtsPower.CanFeedUps);
        Assert.False(nv0Model.AuxBus.GridAuxFeedActive);
        Assert.False(nv0Model.AuxBus.DieselToAtsFlowActive);
        Assert.False(nv0Model.AuxBus.AtsToUpsFlowActive);
        Assert.False(nv0Model.AuxBus.UpsToAtsFlowActive);
        Assert.Equal("UNBUILT", nv0Model.AuxBus.AtsLabel);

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

    [Fact]
    public void FluidLogicalWidth_AdaptsAcross1080pDpiUltrawideAndPopoutViewports()
    {
        // 1080p @ 125% DPI (~740x295 -> 2.51:1 -> ~983 logical width)
        double w125 = PlantGridDiagramRenderer.ComputeFluidLogicalWidth(740, 295);
        Assert.InRange(w125, 975.0, 995.0);

        // 1080p @ 100% DPI (~930x385 -> 2.42:1 -> clamped cleanly at 960)
        double w100 = PlantGridDiagramRenderer.ComputeFluidLogicalWidth(930, 385);
        Assert.Equal(PlantGridDiagramRenderer.MinLogicalWidth, w100);

        // Ultrawide (~1400x420 -> 3.33:1 -> clamped at MaxLogicalWidth 1280)
        double wUltra = PlantGridDiagramRenderer.ComputeFluidLogicalWidth(1400, 420);
        Assert.Equal(PlantGridDiagramRenderer.MaxLogicalWidth, wUltra);

        // 16:9 Pop-Out (~1920x1040 -> 1.85:1 -> clamped at MinLogicalWidth 960)
        double wPopout = PlantGridDiagramRenderer.ComputeFluidLogicalWidth(1920, 1040);
        Assert.Equal(PlantGridDiagramRenderer.MinLogicalWidth, wPopout);

        // Safe zero/invalid fallback
        Assert.Equal(PlantGridDiagramRenderer.MinLogicalWidth, PlantGridDiagramRenderer.ComputeFluidLogicalWidth(0, 0));

        // STA rendering across all 4 viewport aspect ratios preserves single passive root Canvas
        WpfTestStaRunner.Run(() =>
        {
            string dataRoot = ResolveDataRoot();
            var txBundle = MapPresetLoader.LoadMap(dataRoot, "texas-high-plains");
            var txSnap = ToSnapshot(ScenarioBuildoutHelper.CreateScaledWorld(
                txBundle,
                new ScenarioBuildoutOptions(ScenarioBuildoutPreset.FULL_48_SCALE)));

            var renderer = new PlantGridDiagramRenderer();
            var sizes = new[] { new Size(740, 295), new Size(930, 385), new Size(1400, 420), new Size(1920, 1040) };

            foreach (var sz in sizes)
            {
                var canvas = new Canvas { Width = sz.Width, Height = sz.Height };
                canvas.Measure(sz);
                canvas.Arrange(new Rect(0, 0, sz.Width, sz.Height));

                renderer.Render(canvas, txSnap, txBundle.Map, "Texas High Plains");
                var rootEl = Assert.IsType<Canvas>(Assert.Single(canvas.Children));
                Assert.False(rootEl.IsHitTestVisible);
                Assert.Equal(PlantGridDiagramRenderer.ComputeFluidLogicalWidth(sz.Width, sz.Height), renderer.CurrentLogicalWidth);
                Assert.Equal(PlantGridDiagramRenderer.LogicalHeight, rootEl.Height);
                Assert.False(renderer.NeedsFluidRelayout(canvas));
            }
        });
    }

    [Fact]
    public void ViewportZoomAndPan_ZoomsAroundCursor_ClampsPan_AndResetsCleanly()
    {
        WpfTestStaRunner.Run(() =>
        {
            var renderer = new PlantGridDiagramRenderer();
            var canvas = new Canvas { Width = 960, Height = 392 };
            canvas.Measure(new Size(960, 392));
            canvas.Arrange(new Rect(0, 0, 960, 392));
            renderer.Render(canvas, CreateBaseSnapshot(turbineCount: 6), null, "Texas High Plains");

            Assert.Equal(1.0, renderer.ZoomFactor, precision: 4);
            Assert.False(renderer.IsZoomedOrPanned);
            Assert.False(renderer.PanBy(canvas, 50.0, 30.0)); // No pan when at 100%

            // Zoom in around center-right
            Assert.True(renderer.ZoomAt(canvas, 1.5, new Point(620, 200)));
            Assert.InRange(renderer.ZoomFactor, 1.49, 1.51);
            Assert.True(renderer.IsZoomedOrPanned);

            // Attempt excessive zoom -> strictly clamped to MaxZoomFactor (3.0)
            Assert.True(renderer.ZoomAt(canvas, 5.0, new Point(480, 196)));
            Assert.Equal(PlantGridDiagramRenderer.MaxZoomFactor, renderer.ZoomFactor, precision: 4);

            // Excessive pan offset -> strictly clamped to viewport half-overflow bounds
            Assert.True(renderer.PanBy(canvas, 50_000.0, -50_000.0));
            Assert.True(Math.Abs(renderer.PanX) <= 1000.0);
            Assert.True(Math.Abs(renderer.PanY) <= 500.0);

            // Reset returns to 100% centered with zero pan
            renderer.ResetZoomAndPan(canvas);
            Assert.Equal(1.0, renderer.ZoomFactor, precision: 4);
            Assert.Equal(0.0, renderer.PanX, precision: 4);
            Assert.Equal(0.0, renderer.PanY, precision: 4);
            Assert.False(renderer.IsZoomedOrPanned);
        });
    }

    [Fact]
    public void PlantMimicWindow_RendersLiveSnapshot_AndUnsubscribesCleanlyOnClose()
    {
        WpfTestStaRunner.Run(() =>
        {
            var initialSnap = CreateBaseSnapshot(turbineCount: 6);
            var fakeSession = new FakeMimicSessionHost(initialSnap);

            var window = new PlantMimicWindow(fakeSession)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -32000,
                Top = -32000,
                ShowActivated = false,
                ShowInTaskbar = false
            };

            Assert.Equal(1, fakeSession.SnapshotSubscriberCount);

            try
            {
                window.Show();
                window.UpdateLayout();

                var popoutCanvas = Assert.IsType<Canvas>(window.FindName("PopoutDiagramCanvas"));
                var resetBtn = Assert.IsType<Button>(window.FindName("WP_MIMIC_POPOUT_RESET_BTN"));
                var mapPill = Assert.IsType<TextBlock>(window.FindName("WP_MIMIC_POPOUT_MAP_PILL"));
                var telemetryText = Assert.IsType<TextBlock>(window.FindName("WP_MIMIC_POPOUT_TELEMETRY"));

                var rootEl = Assert.IsType<Canvas>(Assert.Single(popoutCanvas.Children));
                Assert.False(rootEl.IsHitTestVisible);
                Assert.Equal(Visibility.Collapsed, resetBtn.Visibility);
                Assert.Contains("ONSHORE", mapPill.Text, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("m/s", telemetryText.Text, StringComparison.OrdinalIgnoreCase);

                // Push a live snapshot update and ensure telemetry header refreshes without error
                var updatedSnap = initialSnap with
                {
                    WeatherSite = initialSnap.WeatherSite with { FreeStreamWindSpeedMps = 13.7, DayNumber = 3, MinuteOfDay = 845 }
                };
                fakeSession.PublishSnapshot(updatedSnap);
                window.Dispatcher.Invoke(static () => { }, System.Windows.Threading.DispatcherPriority.Background);
                Assert.Contains("Day 3 14:05", telemetryText.Text, StringComparison.Ordinal);
                Assert.Contains("13.7 m/s", telemetryText.Text, StringComparison.Ordinal);
            }
            finally
            {
                window.Close();
            }

            Assert.Equal(0, fakeSession.SnapshotSubscriberCount);
        });
    }

    private sealed class FakeMimicSessionHost : ISimulationSessionHost
    {
        private Action<ScadaSnapshot>? _snapshotUpdated;

        public FakeMimicSessionHost(ScadaSnapshot initial)
        {
            CurrentSnapshot = initial;
        }

        public int SnapshotSubscriberCount => _snapshotUpdated?.GetInvocationList().Length ?? 0;
        public string MapTitle => "Texas High Plains";
        public string MapId => "texas-high-plains";
        public string? ActiveSaveSlotId => "slot-1";
        public bool DebugUiEnabled => false;
        public ScadaSnapshot CurrentSnapshot { get; private set; }
        public int SpeedMultiplier => 1;
        public bool IsPaused => true;

        public event Action<ScadaSnapshot>? SnapshotUpdated
        {
            add => _snapshotUpdated += value;
            remove => _snapshotUpdated -= value;
        }

        public event Action<EventEnvelope>? SpeedAutoResetTo1x { add { } remove { } }
        public event Action? WatchedSensorsChanged { add { } remove { } }
        public event Action? UserAlarmRulesChanged { add { } remove { } }
        public event Action? SilencedSensorAlertsChanged { add { } remove { } }
        public event Action<string>? SessionSaved { add { } remove { } }

        public void PublishSnapshot(ScadaSnapshot snapshot)
        {
            CurrentSnapshot = snapshot;
            _snapshotUpdated?.Invoke(snapshot);
        }

        public CommandValidationResult SubmitCommand(CommandEnvelope command) => new(true);
        public bool SaveNow(string? overrideSlotId = null) => true;
        public IReadOnlyList<SensorHistoryPoint> GetSensorHistory(string sensorId) => Array.Empty<SensorHistoryPoint>();
        public SensorAlertHistorySummary GetSensorAlertHistory(string sensorId) => new(sensorId, 0, Array.Empty<SensorAlertRecord>());
        public bool IsSensorWatched(string sensorId) => false;
        public void SetSensorWatched(string sensorId, bool watched) { }
        public IReadOnlySet<string> GetWatchedSensorIds() => new HashSet<string>();
        public bool IsTurbineComponentWatched(string turbineId, string componentKey) => false;
        public void SetTurbineComponentWatched(string turbineId, string componentKey, string displayName, bool watched) { }
        public IReadOnlyList<WatchlistEntry> GetWatchlistEntries() => Array.Empty<WatchlistEntry>();
        public bool RemoveWatchlistEntry(string entryId) => false;
        public IReadOnlyList<UserSensorAlarmRule> GetUserAlarmRules(string? sensorId = null) => Array.Empty<UserSensorAlarmRule>();
        public UserSensorAlarmRule AddUserAlarmRule(string sensorId, SensorAlarmComparisonOp comparisonOp, double thresholdValue, AlarmSeverity severity, string? customLabel = null) => throw new NotSupportedException();
        public bool UpdateUserAlarmRule(string ruleId, SensorAlarmComparisonOp comparisonOp, double thresholdValue, AlarmSeverity severity, string? customLabel, bool enabled) => false;
        public bool DeleteUserAlarmRule(string ruleId) => false;
        public (int CopiedCount, int SkippedExistingCount, int TotalSimilarSensors, string AlarmCode) CopyUserAlarmRuleToSimilarSensors(string ruleId) => (0, 0, 0, string.Empty);
        public bool IsOemSensorAlertSilenced(string sensorId, string alarmCode) => false;
        public bool SetOemSensorAlertSilenced(string sensorId, string alarmCode, bool silenced) => false;
        public IReadOnlySet<string> GetSilencedOemSensorAlertKeys() => new HashSet<string>();
        public IReadOnlyList<DailyFinancialSummary> GetDailyFinancialLedger() => Array.Empty<DailyFinancialSummary>();
        public void SetSpeedMultiplier(int multiplier) { }
        public void SetPaused(bool paused) { }
        public void Start() { }
        public Task<ScadaSnapshot> StepOnceAsync(CancellationToken cancellationToken = default) => Task.FromResult(CurrentSnapshot);
        public Task<ScadaSnapshot> DebugJumpTicksAsync(int tickCount, CancellationToken cancellationToken = default) => Task.FromResult(CurrentSnapshot);
        public DebugHiddenDiagnosticsSnapshot? GetDebugHiddenDiagnostics() => null;
        public string? ExportDebugDiagnosticDump(string? outputDirectory = null) => null;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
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
                BreakerClosed: true,
                HousingSealIntegrityPct: 98.0,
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
            ActiveAlerts: Array.Empty<EventEnvelope>(),
            ActiveMessages: Array.Empty<EventEnvelope>(),
            MasterHistory: Array.Empty<EventEnvelope>(),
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
        ActiveAlerts: Array.Empty<EventEnvelope>(),
        ActiveMessages: Array.Empty<EventEnvelope>(),
        MasterHistory: Array.Empty<EventEnvelope>(),
        SystemHealth: Array.Empty<PlayerSystemHealthRecord>(),
        PlantKpis: new PlantKpis(w.PlantBessGrid.PoiExportMw, 100.0, 50.0, 0, 0));

    [Fact]
    public void MimicModel_DisplaysLiveDieselMw_AuxOnlyVsBessCharging()
    {
        var baseSnap = CreateBaseSnapshot(6);

        var auxOnlySnap = baseSnap with
        {
            PlantBessGrid = baseSnap.PlantBessGrid with
            {
                UtilityBlackoutActive = true,
                AuxBusSource = AuxBusSource.BACKUP_DIESEL_GENERATOR,
                BessPcsMode = BessPcsMode.IDLE,
                BessSubstationTelemetry = baseSnap.PlantBessGrid.SafeSubstationTelemetry with
                {
                    DieselRunState = 1,
                    DieselActivePowerKw = 350.0
                }
            }
        };
        var auxModel = PlantGridMimicModelBuilder.Build(auxOnlySnap, null);
        Assert.Equal("0.35 MW", auxModel.AuxBus.DieselSubLabel);

        var chargingSnap = auxOnlySnap with
        {
            PlantBessGrid = auxOnlySnap.PlantBessGrid with
            {
                BessPcsMode = BessPcsMode.CHARGE_ARBITRAGE,
                BessSubstationTelemetry = auxOnlySnap.PlantBessGrid.SafeSubstationTelemetry with
                {
                    DieselRunState = 1,
                    DieselActivePowerKw = 1500.0
                }
            }
        };
        var chargingModel = PlantGridMimicModelBuilder.Build(chargingSnap, null);
        Assert.Equal("1.50 MW", chargingModel.AuxBus.DieselSubLabel);
    }

    [Fact]
    public void MimicModel_ReflectsGen001BreakerOpenAndLotoState()
    {
        var baseSnap = CreateBaseSnapshot(6);
        var baseAssets = baseSnap.PlantBessGrid.ElectricalAssets!;

        var openAssets = baseAssets
            .Select(a => a.AssetId == "GEN-001" ? a with { BreakerClosed = false, LotoLocked = false } : a)
            .ToList();
        var openModel = PlantGridMimicModelBuilder.Build(
            baseSnap with { PlantBessGrid = baseSnap.PlantBessGrid with { ElectricalAssets = openAssets } },
            null);
        Assert.False(openModel.AuxBus.DieselBreakerClosed);
        Assert.False(openModel.AuxBus.DieselLotoLocked);
        Assert.Equal("OPEN", openModel.AuxBus.DieselValueLabel);
        Assert.Equal("ISOLATED", openModel.AuxBus.DieselSubLabel);

        var lotoAssets = baseAssets
            .Select(a => a.AssetId == "GEN-001" ? a with { BreakerClosed = false, LotoLocked = true } : a)
            .ToList();
        var lotoModel = PlantGridMimicModelBuilder.Build(
            baseSnap with { PlantBessGrid = baseSnap.PlantBessGrid with { ElectricalAssets = lotoAssets } },
            null);
        Assert.False(lotoModel.AuxBus.DieselBreakerClosed);
        Assert.True(lotoModel.AuxBus.DieselLotoLocked);
        Assert.Equal("LOTO", lotoModel.AuxBus.DieselValueLabel);
        Assert.Equal("LOCKED OUT", lotoModel.AuxBus.DieselSubLabel);
    }

    [Fact]
    public void MimicModel_KeepsRotorDeceleratingDuringSpinDown_Coasting_AndEmergencyBraking_UntilZeroRpm()
    {
        var baseSnap = CreateBaseSnapshot(2);
        var u0 = baseSnap.TurbineFleet.Turbines[0];

        // 1. SPINNING_DOWN_PITCH: OperationalState is PITCH_TO_FEATHER, breaker still closed, MW ramping down, RPM > 0 ->
        // Mimic MUST keep rotor spinning (DERATED_CURTAILED, NOT PARKED_OFFLINE) and preserve live feeder MW!
        var pitchSnap = baseSnap with
        {
            TurbineFleet = baseSnap.TurbineFleet with
            {
                Turbines =
                [
                    u0 with
                    {
                        OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
                        TransitionPhase = TurbineTransitionPhase.SPINNING_DOWN_PITCH,
                        TransitionTicksRemaining = 2,
                        BreakerClosed = true,
                        ParkedByOperator = false,
                        ActivePowerMw = 1.4,
                        Telemetry = TurbineComponentTelemetry.Default with { RotorRpm = 8.4, PitchAngleDeg = 46.0 }
                    },
                    baseSnap.TurbineFleet.Turbines[1]
                ]
            }
        };
        var pitchModel = PlantGridMimicModelBuilder.Build(pitchSnap);
        var pitchSlot = pitchModel.VisibleFeeders[0].Slots[0];
        Assert.Equal(MimicTurbineVisualState.CONSTRAINED_COMMAND, pitchSlot.VisualState);
        Assert.True(pitchSlot.RotorSpeedMultiplier > 0.4, $"Expected positive decelerating rotor speed on Tick 1, got {pitchSlot.RotorSpeedMultiplier}");
        Assert.InRange(pitchSlot.ActivePowerMw, 1.35, 1.45);
        Assert.True(WakeConeGeometry.ProducesWake(pitchSnap.TurbineFleet.Turbines[0]));

        // 2. SPINNING_DOWN_BRAKE: breaker open, 0 MW, rotor coasting at 1.4 RPM -> still decelerating, NOT parked yet!
        var brakeSnap = baseSnap with
        {
            TurbineFleet = baseSnap.TurbineFleet with
            {
                Turbines =
                [
                    u0 with
                    {
                        OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
                        TransitionPhase = TurbineTransitionPhase.SPINNING_DOWN_BRAKE,
                        TransitionTicksRemaining = 2,
                        BreakerClosed = false,
                        ParkedByOperator = false,
                        ActivePowerMw = 0.0,
                        Telemetry = TurbineComponentTelemetry.Default with { RotorRpm = 1.4, PitchAngleDeg = 86.0, HoldingBrakeEngaged = true }
                    },
                    baseSnap.TurbineFleet.Turbines[1]
                ]
            }
        };
        var brakeModel = PlantGridMimicModelBuilder.Build(brakeSnap);
        var brakeSlot = brakeModel.VisibleFeeders[0].Slots[0];
        Assert.Equal(MimicTurbineVisualState.CONSTRAINED_COMMAND, brakeSlot.VisualState);
        Assert.True(brakeSlot.RotorSpeedMultiplier > 0.0 && brakeSlot.RotorSpeedMultiplier < pitchSlot.RotorSpeedMultiplier);
        Assert.Equal(0.0, brakeSlot.ActivePowerMw);

        // 3. Fully parked (TransitionPhase == NONE, ParkedByOperator == true, RotorRpm == 0.0) -> PARKED_OFFLINE + 0.0 speed!
        var parkedSnap = baseSnap with
        {
            TurbineFleet = baseSnap.TurbineFleet with
            {
                Turbines =
                [
                    u0 with
                    {
                        OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
                        TransitionPhase = TurbineTransitionPhase.NONE,
                        TransitionTicksRemaining = 0,
                        BreakerClosed = false,
                        ParkedByOperator = true,
                        ActivePowerMw = 0.0,
                        Telemetry = TurbineComponentTelemetry.Default with { RotorRpm = 0.0, PitchAngleDeg = 88.0, HoldingBrakeEngaged = true }
                    },
                    baseSnap.TurbineFleet.Turbines[1]
                ]
            }
        };
        var parkedModel = PlantGridMimicModelBuilder.Build(parkedSnap);
        var parkedSlot = parkedModel.VisibleFeeders[0].Slots[0];
        Assert.Equal(MimicTurbineVisualState.PARKED_OFFLINE, parkedSlot.VisualState);
        Assert.Equal(0.0, parkedSlot.RotorSpeedMultiplier);

        // 4. Unit E-Stop braking coast-down (EmergencyStopLockout == true, RotorRpm == 4.5) -> FAULT_TRIP with non-zero coasting speed!
        var estopCoastSnap = baseSnap with
        {
            TurbineFleet = baseSnap.TurbineFleet with
            {
                Turbines =
                [
                    u0 with
                    {
                        OperationalState = TurbineOperationalState.FAULT_TRIP,
                        EmergencyStopLockout = true,
                        BreakerClosed = false,
                        ParkedByOperator = true,
                        ActivePowerMw = 0.0,
                        Telemetry = TurbineComponentTelemetry.Default with { RotorRpm = 4.5, PitchAngleDeg = 82.0, HoldingBrakeEngaged = true }
                    },
                    baseSnap.TurbineFleet.Turbines[1]
                ]
            }
        };
        var estopCoastModel = PlantGridMimicModelBuilder.Build(estopCoastSnap);
        var estopSlot = estopCoastModel.VisibleFeeders[0].Slots[0];
        Assert.Equal(MimicTurbineVisualState.FAULT_TRIP, estopSlot.VisualState);
        Assert.True(estopSlot.RotorSpeedMultiplier > 0.2);
        Assert.Equal(0.0, estopSlot.ActivePowerMw);

        // 5. High-Wind Cut-Out coast-down (HIGH_WIND_WARN, RotorRpm == 5.0) -> decelerating amber rotor, 0 MW!
        var hwCoastSnap = baseSnap with
        {
            TurbineFleet = baseSnap.TurbineFleet with
            {
                Turbines =
                [
                    u0 with
                    {
                        OperationalState = TurbineOperationalState.HIGH_WIND_WARN,
                        BreakerClosed = true,
                        ParkedByOperator = false,
                        ActivePowerMw = 0.0,
                        Telemetry = TurbineComponentTelemetry.Default with { RotorRpm = 5.0, PitchAngleDeg = 80.0 }
                    },
                    baseSnap.TurbineFleet.Turbines[1]
                ]
            }
        };
        var hwModel = PlantGridMimicModelBuilder.Build(hwCoastSnap);
        var hwSlot = hwModel.VisibleFeeders[0].Slots[0];
        Assert.Equal(MimicTurbineVisualState.DERATED_CURTAILED, hwSlot.VisualState);
        Assert.True(hwSlot.RotorSpeedMultiplier > 0.25);
        Assert.Equal(0.0, hwSlot.ActivePowerMw);

        // 6. Manual DERATED & grid CURTAILMENT (no thermal alert) stay NOMINAL (green/teal) with scaled spinning speed;
        //    ThermalDerateActive escalates to DERATED_CURTAILED (amber).
        var manualDerateSnap = baseSnap with
        {
            TurbineFleet = baseSnap.TurbineFleet with
            {
                Turbines =
                [
                    u0 with
                    {
                        OperationalState = TurbineOperationalState.DERATED,
                        DerateCapPct = 70.0,
                        ThermalDerateActive = false,
                        BreakerClosed = true,
                        ParkedByOperator = false,
                        ActivePowerMw = 2.8,
                        RatedPowerMw = 4.0
                    },
                    u0 with
                    {
                        TurbineId = baseSnap.TurbineFleet.Turbines[1].TurbineId,
                        OperationalState = TurbineOperationalState.CURTAILMENT,
                        ThermalDerateActive = false,
                        BreakerClosed = true,
                        ParkedByOperator = false,
                        ActivePowerMw = 2.0,
                        RatedPowerMw = 4.0
                    }
                ]
            }
        };
        var mdModel = PlantGridMimicModelBuilder.Build(manualDerateSnap);
        Assert.Equal(MimicTurbineVisualState.CONSTRAINED_COMMAND, mdModel.VisibleFeeders[0].Slots[0].VisualState);
        Assert.True(mdModel.VisibleFeeders[0].Slots[0].RotorSpeedMultiplier > 0.35);
        Assert.Equal(MimicTurbineVisualState.CONSTRAINED_COMMAND, mdModel.VisibleFeeders[0].Slots[1].VisualState);

        var thermalMimicSnap = baseSnap with
        {
            TurbineFleet = baseSnap.TurbineFleet with
            {
                Turbines =
                [
                    u0 with
                    {
                        OperationalState = TurbineOperationalState.DERATED,
                        ThermalDerateActive = true,
                        BreakerClosed = true,
                        ParkedByOperator = false,
                        ActivePowerMw = 2.8,
                        RatedPowerMw = 4.0
                    },
                    baseSnap.TurbineFleet.Turbines[1]
                ]
            }
        };
        var thermModel = PlantGridMimicModelBuilder.Build(thermalMimicSnap);
        Assert.Equal(MimicTurbineVisualState.DERATED_CURTAILED, thermModel.VisibleFeeders[0].Slots[0].VisualState);
    }

    [Fact]
    public void MimicModel_AtsPowerState_EnforcesFlowConservationAcrossAllSupplyAndFaultModes()
    {
        var baseSnap = CreateBaseSnapshot(turbineCount: 2);

        // 1. Nominal Grid Station Service (SUB-001 closed) -> Grid feeds ATS, ATS feeds UPS.
        var gridModel = PlantGridMimicModelBuilder.Build(baseSnap);
        Assert.True(gridModel.AuxBus.AtsPower.IsReceivingPower);
        Assert.Equal(MimicAtsInputFeed.GRID_STATION_SERVICE, gridModel.AuxBus.AtsPower.ActiveInputFeed);
        Assert.True(gridModel.AuxBus.GridAuxFeedActive);
        Assert.True(gridModel.AuxBus.AtsToUpsFlowActive);
        Assert.False(gridModel.AuxBus.UpsToAtsFlowActive);
        Assert.Equal("GRID", gridModel.AuxBus.AtsLabel);

        // 2. SUB-001 breaker OPEN while AuxBusSource still reports GRID_STATION_SERVICE -> ZERO phantom ATS -> UPS flow!
        var subOpenAssets = baseSnap.PlantBessGrid.ElectricalAssets!
            .Select(a => a.AssetId == "SUB-001" ? a with { BreakerClosed = false } : a)
            .ToList();
        var subOpenSnap = baseSnap with
        {
            PlantBessGrid = baseSnap.PlantBessGrid with
            {
                AuxBusSource = AuxBusSource.GRID_STATION_SERVICE,
                ElectricalAssets = subOpenAssets
            }
        };
        var subOpenModel = PlantGridMimicModelBuilder.Build(subOpenSnap);
        Assert.False(subOpenModel.AuxBus.AtsPower.IsReceivingPower);
        Assert.Equal(MimicAtsInputFeed.NONE, subOpenModel.AuxBus.AtsPower.ActiveInputFeed);
        Assert.False(subOpenModel.AuxBus.GridAuxFeedActive);
        Assert.False(subOpenModel.AuxBus.AtsToUpsFlowActive);
        Assert.True(subOpenModel.AuxBus.IsDeadBus);
        Assert.Equal("DEAD", subOpenModel.AuxBus.AtsLabel);

        // 3. Utility blackout while AuxBusSource still reports GRID_STATION_SERVICE -> ZERO phantom ATS -> UPS flow!
        var blkNoXferSnap = baseSnap with
        {
            PlantBessGrid = baseSnap.PlantBessGrid with
            {
                UtilityBlackoutActive = true,
                AuxBusSource = AuxBusSource.GRID_STATION_SERVICE
            }
        };
        var blkNoXferModel = PlantGridMimicModelBuilder.Build(blkNoXferSnap);
        Assert.False(blkNoXferModel.AuxBus.AtsPower.IsReceivingPower);
        Assert.False(blkNoXferModel.AuxBus.AtsToUpsFlowActive);

        // 4. Backup Diesel running with GEN-001 closed -> Diesel feeds ATS, ATS feeds UPS.
        var dslRunSnap = baseSnap with
        {
            PlantBessGrid = baseSnap.PlantBessGrid with
            {
                UtilityBlackoutActive = true,
                AuxBusSource = AuxBusSource.BACKUP_DIESEL_GENERATOR
            }
        };
        var dslRunModel = PlantGridMimicModelBuilder.Build(dslRunSnap);
        Assert.True(dslRunModel.AuxBus.AtsPower.IsReceivingPower);
        Assert.Equal(MimicAtsInputFeed.BACKUP_DIESEL_GENERATOR, dslRunModel.AuxBus.AtsPower.ActiveInputFeed);
        Assert.True(dslRunModel.AuxBus.DieselToAtsFlowActive);
        Assert.True(dslRunModel.AuxBus.AtsToUpsFlowActive);

        // 5. Backup Diesel with GEN-001 breaker OPEN or LOTO -> ATS receives nothing, ZERO phantom ATS -> UPS flow!
        var genLotoAssets = baseSnap.PlantBessGrid.ElectricalAssets!
            .Where(a => !string.Equals(a.AssetId, "GEN-001", StringComparison.OrdinalIgnoreCase))
            .Concat([new ElectricalAssetState("GEN-001", "Backup Diesel Generator Tie Breaker", "480 V / 34.5 kV Aux", "1.5 MW", BreakerClosed: false, LotoLocked: true)])
            .ToList();
        var genLotoSnap = dslRunSnap with
        {
            PlantBessGrid = dslRunSnap.PlantBessGrid with { ElectricalAssets = genLotoAssets }
        };
        var genLotoModel = PlantGridMimicModelBuilder.Build(genLotoSnap);
        Assert.False(genLotoModel.AuxBus.AtsPower.IsReceivingPower);
        Assert.False(genLotoModel.AuxBus.DieselToAtsFlowActive);
        Assert.False(genLotoModel.AuxBus.AtsToUpsFlowActive);

        // 6. BESS Islanded PCS healthy -> BESS feeds ATS, ATS feeds UPS; BESS LOTO -> ZERO phantom ATS -> UPS flow!
        var bessIslSnap = baseSnap with
        {
            PlantBessGrid = baseSnap.PlantBessGrid with
            {
                UtilityBlackoutActive = true,
                AuxBusSource = AuxBusSource.BESS_ISLANDED_PCS,
                BessPcsMode = BessPcsMode.ISLANDED_BLACK_START
            }
        };
        var bessIslModel = PlantGridMimicModelBuilder.Build(bessIslSnap);
        Assert.True(bessIslModel.AuxBus.AtsPower.IsReceivingPower);
        Assert.Equal(MimicAtsInputFeed.BESS_ISLANDED_PCS, bessIslModel.AuxBus.AtsPower.ActiveInputFeed);
        Assert.True(bessIslModel.AuxBus.AtsPower.BessFeedLive);
        Assert.True(bessIslModel.AuxBus.AtsToUpsFlowActive);

        var bessLotoAssets = baseSnap.PlantBessGrid.ElectricalAssets!
            .Select(a => a.AssetId == "BES-001" ? a with { BreakerClosed = false, LotoLocked = true } : a)
            .ToList();
        var bessLotoModel = PlantGridMimicModelBuilder.Build(bessIslSnap with
        {
            PlantBessGrid = bessIslSnap.PlantBessGrid with { ElectricalAssets = bessLotoAssets }
        });
        Assert.False(bessLotoModel.AuxBus.AtsPower.IsReceivingPower);
        Assert.False(bessLotoModel.AuxBus.AtsToUpsFlowActive);

        // 7. UPS Battery bridging -> UPS feeds ATS (reverse flow), ATS MUST NOT feed UPS!
        var upsBridgeSnap = baseSnap with
        {
            PlantBessGrid = baseSnap.PlantBessGrid with
            {
                UtilityBlackoutActive = true,
                AuxBusSource = AuxBusSource.UPS_BATTERY,
                UpsChargePct = 75.0
            }
        };
        var upsBridgeModel = PlantGridMimicModelBuilder.Build(upsBridgeSnap);
        Assert.True(upsBridgeModel.AuxBus.AtsPower.IsReceivingPower);
        Assert.Equal(MimicAtsInputFeed.UPS_BATTERY, upsBridgeModel.AuxBus.AtsPower.ActiveInputFeed);
        Assert.True(upsBridgeModel.AuxBus.UpsToAtsFlowActive);
        Assert.False(upsBridgeModel.AuxBus.AtsToUpsFlowActive);
        Assert.Equal("UPS", upsBridgeModel.AuxBus.AtsLabel);

        // 8. DE_ENERGIZED dead bus -> all flows strictly false!
        var deadSnap = baseSnap with
        {
            PlantBessGrid = baseSnap.PlantBessGrid with
            {
                UtilityBlackoutActive = true,
                AuxBusSource = AuxBusSource.DE_ENERGIZED,
                UpsChargePct = 0.0
            }
        };
        var deadModel = PlantGridMimicModelBuilder.Build(deadSnap);
        Assert.False(deadModel.AuxBus.AtsPower.IsReceivingPower);
        Assert.True(deadModel.AuxBus.IsDeadBus);
        Assert.False(deadModel.AuxBus.GridAuxFeedActive);
        Assert.False(deadModel.AuxBus.DieselToAtsFlowActive);
        Assert.False(deadModel.AuxBus.AtsToUpsFlowActive);
        Assert.False(deadModel.AuxBus.UpsToAtsFlowActive);
    }

    [Fact]
    public void MimicModel_PlantEmergencyShutdown_StaysEnergizedSteps1To5_BridgesUpsAndDieselSpoolOnStep6_AndSupportsStep8BessReconnect()
    {
        var baseSnap = CreateBaseSnapshot(turbineCount: 2);

        // 1. Steps 1, 4, 5 (breakers still closed, engine on GRID_STATION_SERVICE): no premature dead bus or blackout!
        foreach (var phase in new[]
        {
            PlantEmergencyPhase.STEP_1_GENERAL_ALARM_EVACUATION,
            PlantEmergencyPhase.STEP_4_BESS_IDLE,
            PlantEmergencyPhase.STEP_5_TURBINE_SPIN_DOWN
        })
        {
            var preIsoSnap = baseSnap with
            {
                PlantBessGrid = baseSnap.PlantBessGrid with
                {
                    PlantPosture = PlantPosture.EMERGENCY_PLANT_TRIP,
                    PlantEmergencyActive = true,
                    PlantEmergencyPhase = phase,
                    AuxBusSource = AuxBusSource.GRID_STATION_SERVICE,
                    BessPcsMode = phase == PlantEmergencyPhase.STEP_1_GENERAL_ALARM_EVACUATION ? BessPcsMode.AUTO_PLANT_BALANCE : BessPcsMode.IDLE
                }
            };
            var m = PlantGridMimicModelBuilder.Build(preIsoSnap);
            Assert.True(m.Substation.PoiBreakerClosed);
            Assert.False(m.Substation.IsTrippedOrBlackout);
            Assert.Equal("EMERGENCY SHUTDOWN (ISOLATING)", m.Substation.BannerOverrideText);
            Assert.Equal("ENERGIZED  •  60.00 Hz", m.Substation.StatusFooterText);
            Assert.False(m.AuxBus.IsDeadBus);
            Assert.Equal("GRID", m.AuxBus.AtsLabel);
            Assert.True(m.AuxBus.AtsToUpsFlowActive);
            Assert.NotEqual(MimicBessVisualMode.BLACKOUT_FAULT, m.Bess.VisualMode);
        }

        // 2. Step 6 (breakers opened, instant UPS pickup): open POI/BESS/feeder switches while preserving GEN-001, UPS-001 & ATS-001 closed.
        var openAssets = baseSnap.PlantBessGrid.ElectricalAssets!
            .Select(a => string.Equals(a.AssetId, "GEN-001", StringComparison.OrdinalIgnoreCase)
                || string.Equals(a.AssetId, "UPS-001", StringComparison.OrdinalIgnoreCase)
                || string.Equals(a.AssetId, "ATS-001", StringComparison.OrdinalIgnoreCase)
                ? a
                : a with { BreakerClosed = false })
            .ToList();
        var step6Snap = baseSnap with
        {
            PlantBessGrid = baseSnap.PlantBessGrid with
            {
                PlantPosture = PlantPosture.EMERGENCY_PLANT_TRIP,
                PlantEmergencyActive = true,
                PlantEmergencyPhase = PlantEmergencyPhase.STEP_6_ISOLATE_SWITCHYARD,
                AuxBusSource = AuxBusSource.UPS_BATTERY,
                UpsChargePct = 99.0,
                PoiExportMw = 0.0,
                ElectricalAssets = openAssets
            }
        };
        var step6Model = PlantGridMimicModelBuilder.Build(step6Snap);
        Assert.False(step6Model.Substation.PoiBreakerClosed);
        Assert.Equal(MimicSwitchKind.OPEN, step6Model.Substation.PoiSwitchKind);
        Assert.True(step6Model.Substation.IsTrippedOrBlackout);
        Assert.Equal("EMERGENCY PLANT TRIP", step6Model.Substation.BannerOverrideText);
        Assert.Equal("BUS DE-ENERGIZED", step6Model.Substation.StatusFooterText);
        Assert.False(step6Model.AuxBus.IsDeadBus);
        Assert.Equal("UPS", step6Model.AuxBus.AtsLabel);
        Assert.True(step6Model.AuxBus.UpsToAtsFlowActive);
        Assert.Equal("BRIDGING", step6Model.AuxBus.UpsSubLabel);
        Assert.Equal("BREAKER OPEN  •  ISOLATED (0.0 MW)", step6Model.Bess.ModeDetailText);

        // 3. ATS cranking/spooling while UPS continues bridging ATS.
        var spoolSnap = step6Snap with
        {
            PlantBessGrid = step6Snap.PlantBessGrid with
            {
                DieselSpoolUpTicksRemaining = 2,
                DieselAtsAutoStarted = true
            }
        };
        var spoolModel = PlantGridMimicModelBuilder.Build(spoolSnap);
        Assert.False(spoolModel.AuxBus.IsDeadBus);
        Assert.True(spoolModel.AuxBus.UpsToAtsFlowActive);
        Assert.True(spoolModel.AuxBus.DieselRunning);
        Assert.Equal("SPOOLING", spoolModel.AuxBus.DieselSubLabel);

        // 4. Step 8 BESS reconnect: closing BES-001 and BES-AUX allows ISLANDED_BLACK_START and diesel-to-BESS charging to render cleanly.
        var step8BessClosedAssets = openAssets
            .Select(a => string.Equals(a.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase)
                || string.Equals(a.AssetId, "BES-AUX", StringComparison.OrdinalIgnoreCase)
                ? a with { BreakerClosed = true }
                : a)
            .ToList();
        var step8IslandedSnap = step6Snap with
        {
            PlantBessGrid = step6Snap.PlantBessGrid with
            {
                PlantEmergencyPhase = PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION,
                AuxBusSource = AuxBusSource.BESS_ISLANDED_PCS,
                BessPcsMode = BessPcsMode.ISLANDED_BLACK_START,
                ElectricalAssets = step8BessClosedAssets
            }
        };
        var step8IslModel = PlantGridMimicModelBuilder.Build(step8IslandedSnap);
        Assert.Equal(MimicBessVisualMode.ISLANDED, step8IslModel.Bess.VisualMode);
        Assert.Equal(0.35, step8IslModel.Bess.BessToAuxMw);
        Assert.Equal("BESS", step8IslModel.AuxBus.AtsLabel);

        var step8DslChgSnap = step6Snap with
        {
            PlantBessGrid = step6Snap.PlantBessGrid with
            {
                PlantEmergencyPhase = PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION,
                AuxBusSource = AuxBusSource.BACKUP_DIESEL_GENERATOR,
                BessPcsMode = BessPcsMode.CHARGE_ARBITRAGE,
                SystemAvgVoltageV = 1320.0,
                SystemChargeCurrentA = 871.2,
                ElectricalAssets = step8BessClosedAssets
            }
        };
        var step8ChgModel = PlantGridMimicModelBuilder.Build(step8DslChgSnap);
        Assert.Equal(MimicBessVisualMode.CHARGE, step8ChgModel.Bess.VisualMode);
        Assert.True(step8ChgModel.Bess.DieselToBessMw > 0.5);
    }

    [Fact]
    public void MimicModel_StandbyFeeds_MatchSwitchyardOneLineColorGrammar()
    {
        var baseSnap = CreateBaseSnapshot(turbineCount: 2);

        // 1. Grid active (Green), Diesel START_RUN closed (Yellow standby), UPS AUTO_STANDBY (Blue float charge).
        var dslStbySnap = baseSnap with
        {
            PlantBessGrid = baseSnap.PlantBessGrid with
            {
                AtsTransferMode = AtsTransferMode.AUTO,
                AuxBusSource = AuxBusSource.GRID_STATION_SERVICE,
                DieselOperatingMode = AuxUnitOperatingMode.START_RUN,
                DieselOutputVoltageV = 480.0,
                DieselSpoolUpTicksRemaining = 0,
                UpsOperatingMode = AuxUnitOperatingMode.AUTO_STANDBY,
                UpsOutputVoltageV = 125.0
            }
        };
        var dslStbyModel = PlantGridMimicModelBuilder.Build(dslStbySnap);
        Assert.True(dslStbyModel.AuxBus.GridAuxFeedActive);
        Assert.False(dslStbyModel.AuxBus.GridToAtsStandbyFlow);
        Assert.False(dslStbyModel.AuxBus.DieselToAtsFlowActive);
        Assert.True(dslStbyModel.AuxBus.DieselToAtsStandbyFlow);
        Assert.True(dslStbyModel.AuxBus.AtsToUpsFlowActive);
        Assert.False(dslStbyModel.AuxBus.UpsToAtsStandbyFlow);
        Assert.Equal("480 V STBY", dslStbyModel.AuxBus.DieselSubLabel);

        // 2. UPS manually set to START_RUN while Grid feeds ATS -> UPS shows standby feed (Yellow), no float charge.
        var upsStbySnap = dslStbySnap with
        {
            PlantBessGrid = dslStbySnap.PlantBessGrid with
            {
                UpsOperatingMode = AuxUnitOperatingMode.START_RUN,
                UpsEnergizeTicksRemaining = 0
            }
        };
        var upsStbyModel = PlantGridMimicModelBuilder.Build(upsStbySnap);
        Assert.True(upsStbyModel.AuxBus.GridAuxFeedActive);
        Assert.False(upsStbyModel.AuxBus.AtsToUpsFlowActive);
        Assert.False(upsStbyModel.AuxBus.UpsToAtsFlowActive);
        Assert.True(upsStbyModel.AuxBus.UpsToAtsStandbyFlow);
        Assert.Equal("125 V STBY", upsStbyModel.AuxBus.UpsSubLabel);

        // 3. ATS MANUAL_OFF -> active flows false, energized closed sources report standby!
        var offSnap = upsStbySnap with
        {
            PlantBessGrid = upsStbySnap.PlantBessGrid with
            {
                AtsTransferMode = AtsTransferMode.MANUAL_OFF,
                AuxBusSource = AuxBusSource.DE_ENERGIZED
            }
        };
        var offModel = PlantGridMimicModelBuilder.Build(offSnap);
        Assert.False(offModel.AuxBus.GridAuxFeedActive);
        Assert.True(offModel.AuxBus.GridToAtsStandbyFlow);
        Assert.False(offModel.AuxBus.DieselToAtsFlowActive);
        Assert.True(offModel.AuxBus.DieselToAtsStandbyFlow);
        Assert.False(offModel.AuxBus.UpsToAtsFlowActive);
        Assert.True(offModel.AuxBus.UpsToAtsStandbyFlow);
        Assert.False(offModel.AuxBus.AtsToUpsFlowActive);

        // 4. Render check: Grid active stroke = Teal, Diesel standby stroke = Amber, UPS float charge = Sky.
        WpfTestStaRunner.Run(() =>
        {
            var renderer = new PlantGridDiagramRenderer();
            var canvas = new Canvas { Width = 980, Height = 392 };
            canvas.Measure(new Size(980, 392));
            canvas.Arrange(new Rect(0, 0, 980, 392));
            renderer.Render(canvas, dslStbySnap, null, "Texas High Plains");
            var root = Assert.IsType<Canvas>(Assert.Single(canvas.Children));
            static IEnumerable<System.Windows.Shapes.Path> FindPaths(DependencyObject parent)
            {
                int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent);
                for (int i = 0; i < count; i++)
                {
                    var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
                    if (child is System.Windows.Shapes.Path path) yield return path;
                    foreach (var nested in FindPaths(child)) yield return nested;
                }
            }
            var strokeColors = FindPaths(root)
                .Select(p => (p.Stroke as System.Windows.Media.SolidColorBrush)?.Color)
                .Where(c => c.HasValue)
                .Select(c => c!.Value)
                .ToList();
            Assert.Contains(System.Windows.Media.Color.FromRgb(108, 122, 137), strokeColors);
            Assert.Contains(System.Windows.Media.Color.FromRgb(224, 154, 43), strokeColors);
            Assert.Contains(System.Windows.Media.Color.FromRgb(88, 164, 214), strokeColors);
        });
    }

    [Fact]
    public void StaticCacheRenderScale_MatchesNativeDpiAndZoom_WithTextureWidthCap()
    {
        // 100%, 125%, 150% DPI at 1.0x fit scale
        Assert.Equal(1.0, PlantGridDiagramRenderer.ComputeStaticCacheRenderScale(1.0, 1.0, 960.0));
        Assert.Equal(1.25, PlantGridDiagramRenderer.ComputeStaticCacheRenderScale(1.0, 1.25, 960.0));
        Assert.Equal(1.5, PlantGridDiagramRenderer.ComputeStaticCacheRenderScale(1.0, 1.5, 960.0));

        // 1280x580 pop-out scale (~1.33x) at 100% and 125% DPI
        Assert.Equal(1.33, PlantGridDiagramRenderer.ComputeStaticCacheRenderScale(1.333, 1.0, 960.0), precision: 2);
        Assert.Equal(1.67, PlantGridDiagramRenderer.ComputeStaticCacheRenderScale(1.333, 1.25, 960.0), precision: 2);

        // Zoomed-out center viewport (< 1.0) rasterizes natively to avoid blurry GPU downsampling
        Assert.Equal(0.7083, PlantGridDiagramRenderer.ComputeStaticCacheRenderScale(680.0 / 960.0, 1.0, 960.0), precision: 4);
        Assert.Equal(0.35, PlantGridDiagramRenderer.ComputeStaticCacheRenderScale(0.2, 1.0, 960.0), precision: 4);

        // Clamped so logicalWidth * scale <= 4096 and <= 4.0
        double cappedWide = PlantGridDiagramRenderer.ComputeStaticCacheRenderScale(3.0, 2.0, 1280.0);
        Assert.True(cappedWide * 1280.0 <= 4096.0 + 0.01);
        Assert.Equal(3.2, cappedWide);

        double cappedMin = PlantGridDiagramRenderer.ComputeStaticCacheRenderScale(3.5, 2.0, 960.0);
        Assert.Equal(4.0, cappedMin);

        // Verify live WPF static layer uses opaque background, ClearType, native scale, and keeps scale steady on pan.
        WpfTestStaRunner.Run(() =>
        {
            var renderer = new PlantGridDiagramRenderer();
            var canvas = new Canvas { Width = 1280, Height = 580 };
            canvas.Measure(new Size(1280, 580));
            canvas.Arrange(new Rect(0, 0, 1280, 580));
            renderer.Render(canvas, CreateBaseSnapshot(turbineCount: 2), null, "Texas High Plains");

            var root = Assert.IsType<Canvas>(Assert.Single(canvas.Children));
            var staticLayer = Assert.IsType<Canvas>(root.Children[0]);
            var bg = Assert.IsType<System.Windows.Media.SolidColorBrush>(staticLayer.Background);
            Assert.Equal(System.Windows.Media.Color.FromRgb(14, 17, 20), bg.Color);

            var cache = Assert.IsType<System.Windows.Media.BitmapCache>(staticLayer.CacheMode);
            Assert.True(cache.EnableClearType);
            double baseCacheScale = cache.RenderAtScale;
            Assert.True(baseCacheScale >= 1.3, $"Expected native-scale BitmapCache >= 1.3, got {baseCacheScale}");

            Assert.True(renderer.ZoomAt(canvas, 2.0, new Point(640, 290)));
            double zoomedCacheScale = cache.RenderAtScale;
            Assert.True(zoomedCacheScale > baseCacheScale, $"Expected cache scale to grow on zoom ({baseCacheScale} -> {zoomedCacheScale})");

            Assert.True(renderer.PanBy(canvas, 40.0, 20.0));
            Assert.Equal(zoomedCacheScale, cache.RenderAtScale);
            Assert.Equal(System.Windows.Media.TextFormattingMode.Ideal, System.Windows.Media.TextOptions.GetTextFormattingMode(staticLayer));

            renderer.ResetZoomAndPan(canvas);
            Assert.Equal(baseCacheScale, cache.RenderAtScale, precision: 4);

            // Zoomed-out smaller host canvas (< 1.0) matches exact scale and selects Display text formatting mode.
            var smallCanvas = new Canvas { Width = 680, Height = 320 };
            smallCanvas.Measure(new Size(680, 320));
            smallCanvas.Arrange(new Rect(0, 0, 680, 320));
            renderer.Render(smallCanvas, CreateBaseSnapshot(turbineCount: 2), null, "Texas High Plains");
            var smallRoot = Assert.IsType<Canvas>(Assert.Single(smallCanvas.Children));
            var smallStatic = Assert.IsType<Canvas>(smallRoot.Children[0]);
            var smallCache = Assert.IsType<System.Windows.Media.BitmapCache>(smallStatic.CacheMode);
            double expectedSmallScale = PlantGridDiagramRenderer.ComputeStaticCacheRenderScale(
                680.0 / 960.0,
                System.Windows.Media.VisualTreeHelper.GetDpi(smallCanvas).DpiScaleX,
                960.0);
            Assert.Equal(expectedSmallScale, smallCache.RenderAtScale, precision: 4);
            Assert.Equal(System.Windows.Media.TextFormattingMode.Display, System.Windows.Media.TextOptions.GetTextFormattingMode(smallStatic));
        });
    }

    [Fact]
    public void MimicModel_BessBlackStartStandby_ShowsYellowFlowAnd002MwTrickle()
    {
        var baseSnap = CreateBaseSnapshot(turbineCount: 2);
        var bessStbySnap = baseSnap with
        {
            PlantBessGrid = baseSnap.PlantBessGrid with
            {
                AtsTransferMode = AtsTransferMode.AUTO,
                AuxBusSource = AuxBusSource.GRID_STATION_SERVICE,
                BessPcsMode = BessPcsMode.ISLANDED_BLACK_START,
                BessSocPct = 68.0
            }
        };
        var m = PlantGridMimicModelBuilder.Build(bessStbySnap);
        Assert.Equal(MimicBessVisualMode.ISLANDED, m.Bess.VisualMode);
        Assert.Equal(0.02, m.Bess.BessToAuxMw, 3);
        Assert.Contains("BLACK-START STBY", m.Bess.ModeDetailText);
        Assert.True(m.AuxBus.GridAuxFeedActive);
        Assert.False(m.AuxBus.AtsPower.BessFeedLive);
        Assert.True(m.AuxBus.BessToAtsStandbyFlow);

        var bessActiveSnap = bessStbySnap with
        {
            PlantBessGrid = bessStbySnap.PlantBessGrid with
            {
                UtilityBlackoutActive = true,
                AuxBusSource = AuxBusSource.BESS_ISLANDED_PCS
            }
        };
        var ma = PlantGridMimicModelBuilder.Build(bessActiveSnap);
        Assert.Equal(0.35, ma.Bess.BessToAuxMw, 3);
        Assert.True(ma.AuxBus.AtsPower.BessFeedLive);
        Assert.False(ma.AuxBus.BessToAtsStandbyFlow);
        Assert.Contains("ISLANDED BLACK-START", ma.Bess.ModeDetailText);
    }

    [Fact]
    public void MimicModel_SubstationThermalWarning_AlignsWithSensorWarningAndDerateThresholds()
    {
        var baseSnap = CreateBaseSnapshot(turbineCount: 2);

        ScadaSnapshot WithOil(double tempC, bool derateActive) => baseSnap with
        {
            PlantBessGrid = baseSnap.PlantBessGrid with
            {
                BessSubstationTelemetry = baseSnap.PlantBessGrid.SafeSubstationTelemetry with
                {
                    MainXfmrTopOilTempC = tempC,
                    MainXfmrThermalDerateActive = derateActive
                }
            }
        };

        // Below 82.0 C warning limit -> no mimic thermal warning or banner override.
        foreach (double nominalOilC in new[] { 75.0, 81.9 })
        {
            var m = PlantGridMimicModelBuilder.Build(WithOil(nominalOilC, derateActive: false));
            Assert.False(m.Substation.IsThermalWarning);
            Assert.Null(m.Substation.BannerOverrideText);
        }

        // At 82.0 C warning threshold without active derate -> top-oil high warning banner.
        var warnModel = PlantGridMimicModelBuilder.Build(WithOil(82.0, derateActive: false));
        Assert.True(warnModel.Substation.IsThermalWarning);
        Assert.Equal("XFMR TOP-OIL TEMP HIGH", warnModel.Substation.BannerOverrideText);

        // At 95.0 C with thermal derate active -> active thermal derate banner.
        var derateModel = PlantGridMimicModelBuilder.Build(WithOil(95.0, derateActive: true));
        Assert.True(derateModel.Substation.IsThermalWarning);
        Assert.Equal("XFMR THERMAL DERATE ACTIVE", derateModel.Substation.BannerOverrideText);
    }

    [Fact]
    public void PlantGridDiagramRenderer_BessSocAndUpsSeverity_AlignsWithCanonicalSensors()
    {
        Assert.Equal(SensorThresholdSeverity.ONLINE, PlantGridDiagramRenderer.ClassifyBessSocSeverity(20.0));
        Assert.Equal(SensorThresholdSeverity.WARNING, PlantGridDiagramRenderer.ClassifyBessSocSeverity(19.9));
        Assert.Equal(SensorThresholdSeverity.WARNING, PlantGridDiagramRenderer.ClassifyBessSocSeverity(10.0));
        Assert.Equal(SensorThresholdSeverity.CRITICAL, PlantGridDiagramRenderer.ClassifyBessSocSeverity(9.9));

        Assert.Equal(SensorThresholdSeverity.ONLINE, PlantGridDiagramRenderer.ClassifyUpsChargeSeverity(35.1));
        Assert.Equal(SensorThresholdSeverity.WARNING, PlantGridDiagramRenderer.ClassifyUpsChargeSeverity(35.0));
        Assert.Equal(SensorThresholdSeverity.WARNING, PlantGridDiagramRenderer.ClassifyUpsChargeSeverity(15.1));
        Assert.Equal(SensorThresholdSeverity.CRITICAL, PlantGridDiagramRenderer.ClassifyUpsChargeSeverity(15.0));
    }

    [Fact]
    public void MimicModel_AllSevenPlantBreakers_ProjectEverySwitchKindAccurately()
    {
        var baseSnap = CreateBaseSnapshot(turbineCount: 4);

        // 1. Nominal Export: SUB-001/FDR-*/ATS-001/UPS-001 = FLOW, BES-001/BES-AUX/GEN-001 = IDLE_CLOSED.
        var nominal = PlantGridMimicModelBuilder.Build(baseSnap);
        Assert.Equal(MimicSwitchKind.FLOW, nominal.Substation.PoiSwitchKind);
        Assert.All(nominal.VisibleFeeders, f => Assert.Equal(MimicSwitchKind.FLOW, f.SwitchKind));
        Assert.Equal(MimicSwitchKind.IDLE_CLOSED, nominal.Bess.TopSwitchKind);
        Assert.Equal(MimicSwitchKind.IDLE_CLOSED, nominal.Bess.AuxSwitchKind);
        Assert.Equal(MimicSwitchKind.FLOW, nominal.AuxBus.AtsSwitchKind);
        Assert.Equal(MimicSwitchKind.FLOW, nominal.AuxBus.UpsSwitchKind);
        Assert.Equal(MimicSwitchKind.IDLE_CLOSED, nominal.AuxBus.DieselSwitchKind);

        // 2. Mixed OPEN, LOTO, FAULT across AUX/BESS/FDR assets.
        var mixedAssets = baseSnap.PlantBessGrid.ElectricalAssets!
            .Select(a => a.AssetId switch
            {
                "FDR-001" => a with { BreakerClosed = false },
                "FDR-002" => a with { BreakerClosed = false, LotoLocked = true },
                "BES-001" => a with { BreakerClosed = false, LotoLocked = true },
                "BES-AUX" => a with { BreakerClosed = false, LotoLocked = true },
                "ATS-001" => a with { BreakerClosed = false },
                "UPS-001" => a with { Faulted = true },
                "GEN-001" => a with { BreakerClosed = false, LotoLocked = true },
                _ => a
            })
            .ToList();
        var mixed = PlantGridMimicModelBuilder.Build(baseSnap with
        {
            PlantBessGrid = baseSnap.PlantBessGrid with { ElectricalAssets = mixedAssets }
        });
        Assert.Equal(MimicSwitchKind.OPEN, mixed.VisibleFeeders[0].SwitchKind);
        Assert.Equal(MimicSwitchKind.LOTO, mixed.VisibleFeeders[1].SwitchKind);
        Assert.Equal(MimicSwitchKind.LOTO, mixed.Bess.TopSwitchKind);
        Assert.Equal(MimicSwitchKind.LOTO, mixed.Bess.AuxSwitchKind);
        Assert.Equal(MimicSwitchKind.OPEN, mixed.AuxBus.AtsSwitchKind);
        Assert.Equal(MimicSwitchKind.FAULT, mixed.AuxBus.UpsSwitchKind);
        Assert.Equal(MimicSwitchKind.LOTO, mixed.AuxBus.DieselSwitchKind);

        var upsOpenAssets = baseSnap.PlantBessGrid.ElectricalAssets!
            .Select(a => a.AssetId == "UPS-001" ? a with { BreakerClosed = false, LotoLocked = false } : a)
            .ToList();
        var upsOpen = PlantGridMimicModelBuilder.Build(baseSnap with
        {
            PlantBessGrid = baseSnap.PlantBessGrid with { ElectricalAssets = upsOpenAssets }
        });
        Assert.Equal(MimicSwitchKind.OPEN, upsOpen.AuxBus.UpsSwitchKind);
        Assert.False(upsOpen.AuxBus.UpsBreakerClosed);
        Assert.False(upsOpen.AuxBus.UpsLotoLocked);

        // 3. COMMS_LOSS overrides every supervising controller's breaker symbol using canonical PlantControllerIds.
        var commsSnap = baseSnap with
        {
            SystemHealth =
            [
                new PlayerSystemHealthRecord(PlantControllerIds.SubIedPoi, EngineId.PLANT_BESS_GRID, SupervisionHealthState.COMMS_LOSS, 0, 10, 3, "Timeout"),
                new PlayerSystemHealthRecord(PlantControllerIds.FeederIed("FDR-001"), EngineId.PLANT_BESS_GRID, SupervisionHealthState.COMMS_LOSS, 0, 10, 3, "Timeout"),
                new PlayerSystemHealthRecord(PlantControllerIds.BesPlcPcs, EngineId.PLANT_BESS_GRID, SupervisionHealthState.COMMS_LOSS, 0, 10, 3, "Timeout"),
                new PlayerSystemHealthRecord(PlantControllerIds.AtsPlc, EngineId.PLANT_BESS_GRID, SupervisionHealthState.COMMS_LOSS, 0, 10, 3, "Timeout"),
                new PlayerSystemHealthRecord(PlantControllerIds.UpsPlc, EngineId.PLANT_BESS_GRID, SupervisionHealthState.COMMS_LOSS, 0, 10, 3, "Timeout"),
                new PlayerSystemHealthRecord(PlantControllerIds.GenRtuAux, EngineId.PLANT_BESS_GRID, SupervisionHealthState.COMMS_LOSS, 0, 10, 3, "Timeout")
            ]
        };
        var comms = PlantGridMimicModelBuilder.Build(commsSnap);
        Assert.Equal(MimicSwitchKind.COMMS_LOSS, comms.Substation.PoiSwitchKind);
        Assert.Equal(MimicSwitchKind.COMMS_LOSS, comms.VisibleFeeders[0].SwitchKind);
        Assert.Equal(MimicSwitchKind.COMMS_LOSS, comms.Bess.TopSwitchKind);
        Assert.Equal(MimicSwitchKind.COMMS_LOSS, comms.Bess.AuxSwitchKind);
        Assert.Equal(MimicSwitchKind.COMMS_LOSS, comms.AuxBus.AtsSwitchKind);
        Assert.Equal(MimicSwitchKind.COMMS_LOSS, comms.AuxBus.UpsSwitchKind);
        Assert.Equal(MimicSwitchKind.COMMS_LOSS, comms.AuxBus.DieselSwitchKind);

        // 4. Tier 0 Greenfield Unbuilt -> all switch kinds strictly UNBUILT (zero phantom breakers).
        string dataRoot = ResolveDataRoot();
        var nvBundle = MapPresetLoader.LoadMap(dataRoot, "nevada-mojave-desert");
        var nv0World = MapPresetLoader.CreateInitialWorld(nvBundle);
        var nv0 = PlantGridMimicModelBuilder.Build(ToSnapshot(nv0World), nvBundle.Map);
        Assert.Equal(MimicSwitchKind.UNBUILT, nv0.Substation.PoiSwitchKind);
        Assert.Equal(MimicSwitchKind.UNBUILT, nv0.Bess.TopSwitchKind);
        Assert.Equal(MimicSwitchKind.UNBUILT, nv0.Bess.AuxSwitchKind);
        Assert.Equal(MimicSwitchKind.UNBUILT, nv0.AuxBus.AtsSwitchKind);
        Assert.Equal(MimicSwitchKind.UNBUILT, nv0.AuxBus.UpsSwitchKind);
        Assert.Equal(MimicSwitchKind.UNBUILT, nv0.AuxBus.DieselSwitchKind);
    }

    [Fact]
    public void PlantGridDiagramRenderer_UsesThreePassiveLayers_RebuildsOnAuxBreakerChange_AndPassesVisualCaptures()
    {
        WpfTestStaRunner.Run(() =>
        {
            string? captureDir = Environment.GetEnvironmentVariable("WINDPARK_CAPTURE_BL121_DIR");
            var previousTheme = WindPark.UI.Theme.ScadaThemeManager.CurrentMode;
            try
            {
                WindPark.UI.Theme.ScadaThemeManager.ApplyTheme(WindPark.UI.Audio.UiThemeMode.GraphiteDark);

                string dataRoot = ResolveDataRoot();
                var txBundle = MapPresetLoader.LoadMap(dataRoot, "texas-high-plains");
                var vaBundle = MapPresetLoader.LoadMap(dataRoot, "virginia-atlantic-offshore");

                var tx48Base = ToSnapshot(ScenarioBuildoutHelper.CreateScaledWorld(
                    txBundle, new ScenarioBuildoutOptions(ScenarioBuildoutPreset.FULL_48_SCALE)));
                var va32Base = ToSnapshot(ScenarioBuildoutHelper.CreateScaledWorld(
                    vaBundle, new ScenarioBuildoutOptions(ScenarioBuildoutPreset.FULL_48_SCALE)));

                // Verify 3-layer stack (_staticLayer [0], _animLayer [1], _breakerLayer [2]) and immediate rebuild on aux breaker state change.
                var renderer = new PlantGridDiagramRenderer();
                var host = new Canvas { Width = 1160, Height = 392 };
                host.Measure(new Size(1160, 392));
                host.Arrange(new Rect(0, 0, 1160, 392));
                renderer.Render(host, tx48Base, txBundle.Map, "Texas High Plains", minNumericRebuildIntervalMs: 5000);

                var root = Assert.IsType<Canvas>(Assert.Single(host.Children));
                Assert.Equal(3, root.Children.Count);
                var staticLayer = Assert.IsType<Canvas>(root.Children[0]);
                var animLayer = Assert.IsType<Canvas>(root.Children[1]);
                var breakerLayer = Assert.IsType<Canvas>(root.Children[2]);
                Assert.False(staticLayer.IsHitTestVisible);
                Assert.False(animLayer.IsHitTestVisible);
                Assert.False(breakerLayer.IsHitTestVisible);
                Assert.True(breakerLayer.Children.Count >= 13, $"Expected all 7 plant breaker groups in top layer, got {breakerLayer.Children.Count} shapes.");

                foreach (string targetId in new[] { "BES-AUX", "ATS-001", "UPS-001", "GEN-001" })
                {
                    var changedAssets = tx48Base.PlantBessGrid.ElectricalAssets!
                        .Select(a => string.Equals(a.AssetId, targetId, StringComparison.OrdinalIgnoreCase)
                            ? a with { BreakerClosed = false, LotoLocked = true }
                            : a)
                        .ToList();
                    var changedSnap = tx48Base with
                    {
                        PlantBessGrid = tx48Base.PlantBessGrid with { ElectricalAssets = changedAssets }
                    };
                    renderer.Render(host, changedSnap, txBundle.Map, "Texas High Plains", minNumericRebuildIntervalMs: 5000);
                    var nextRoot = Assert.IsType<Canvas>(Assert.Single(host.Children));
                    Assert.NotSame(root, nextRoot);
                    root = nextRoot;
                }

                // Helper capturing real PlantMimicWindow (with PlantMimicLegendBar footer) across topologies & themes.
                void CaptureScenario(string fileName, ScadaSnapshot snap, WindPark.UI.Audio.UiThemeMode theme, double winW, double winH, bool assertDark)
                {
                    WindPark.UI.Theme.ScadaThemeManager.ApplyTheme(theme);
                    var session = new FakeMimicSessionHost(snap);
                    var win = new PlantMimicWindow(session)
                    {
                        Width = winW,
                        Height = winH
                    };
                    try
                    {
                        string? outPath = string.IsNullOrWhiteSpace(captureDir)
                            ? null
                            : Path.Combine(captureDir, fileName);
                        var rtb = WpfVisualCaptureHelper.ShowAndCaptureWindow(win, outPath);
                        var legend = Assert.IsType<WindPark.UI.Controls.PlantMimicLegendBar>(win.FindName("WP_MIMIC_POPOUT_LEGEND"));
                        Assert.False(legend.IsHitTestVisible);
                        Assert.Equal(24.0, legend.ActualHeight, precision: 1);
                        if (assertDark)
                        {
                            WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb, fileName);
                        }
                    }
                    finally
                    {
                        win.Close();
                    }
                }

                // 1. Dark 48T Nominal Export
                CaptureScenario("wpf_bl121_dark_48t_nominal.png", tx48Base, WindPark.UI.Audio.UiThemeMode.GraphiteDark, 1280, 560, assertDark: true);

                // 2. Dark 48T Mixed Fault/LOTO/Comms
                var mixedAssets48 = tx48Base.PlantBessGrid.ElectricalAssets!
                    .Select(a => a.AssetId switch
                    {
                        "FDR-002" => a with { BreakerClosed = false },
                        "FDR-003" => a with { BreakerClosed = false, LotoLocked = true },
                        "FDR-004" => a with { Faulted = true },
                        "UPS-001" => a with { BreakerClosed = false },
                        "GEN-001" => a with { BreakerClosed = false, LotoLocked = true },
                        _ => a
                    })
                    .ToList();
                var tx48Mixed = tx48Base with
                {
                    PlantBessGrid = tx48Base.PlantBessGrid with
                    {
                        ElectricalAssets = mixedAssets48,
                        BessPcsMode = BessPcsMode.DISCHARGE_FIRM,
                        SystemAvgVoltageV = 1320.0,
                        SystemDischargeCurrentA = 2000.0
                    },
                    SystemHealth =
                    [
                        new PlayerSystemHealthRecord(PlantControllerIds.FeederIed("FDR-005"), EngineId.PLANT_BESS_GRID, SupervisionHealthState.COMMS_LOSS, 0, 10, 3, "Timeout")
                    ]
                };
                CaptureScenario("wpf_bl121_dark_48t_mixed.png", tx48Mixed, WindPark.UI.Audio.UiThemeMode.GraphiteDark, 1280, 560, assertDark: true);

                // 3. Dark Compact Blackout & Diesel Black-Start
                var compactSnap = CreateBaseSnapshot(turbineCount: 4);
                var blkAssets = compactSnap.PlantBessGrid.ElectricalAssets!
                    .Select(a => a.AssetId switch
                    {
                        "FDR-001" or "FDR-002" or "BES-001" or "ATS-001" => a with { BreakerClosed = false },
                        _ => a
                    })
                    .ToList();
                var compactBlackout = compactSnap with
                {
                    PlantBessGrid = compactSnap.PlantBessGrid with
                    {
                        UtilityBlackoutActive = true,
                        AuxBusSource = AuxBusSource.BACKUP_DIESEL_GENERATOR,
                        BessPcsMode = BessPcsMode.CHARGE_ARBITRAGE,
                        BessSocPct = 24.0,
                        SystemAvgVoltageV = 1320.0,
                        SystemChargeCurrentA = 833.0,
                        PoiExportMw = 0.0,
                        ElectricalAssets = blkAssets,
                        BessSubstationTelemetry = compactSnap.PlantBessGrid.SafeSubstationTelemetry with
                        {
                            DieselRunState = 1,
                            DieselActivePowerKw = 1450.0
                        }
                    }
                };
                CaptureScenario("wpf_bl121_dark_compact_blackout.png", compactBlackout, WindPark.UI.Audio.UiThemeMode.GraphiteDark, 1040, 500, assertDark: true);

                // 4. WinCC Light Offshore Mixed Fault/LOTO/Comms (narrow 980px stress test)
                var vaAssets = va32Base.PlantBessGrid.ElectricalAssets!
                    .Select(a => a.AssetId switch
                    {
                        "FDR-002" => a with { BreakerClosed = false },
                        "FDR-003" => a with { BreakerClosed = false, LotoLocked = true },
                        "FDR-004" => a with { Faulted = true },
                        "UPS-001" => a with { BreakerClosed = false },
                        "GEN-001" => a with { BreakerClosed = false, LotoLocked = true },
                        _ => a
                    })
                    .ToList();
                var va32Mixed = va32Base with
                {
                    PlantBessGrid = va32Base.PlantBessGrid with
                    {
                        ElectricalAssets = vaAssets,
                        BessPcsMode = BessPcsMode.DISCHARGE_FIRM,
                        SystemAvgVoltageV = 1320.0,
                        SystemDischargeCurrentA = 2000.0
                    }
                };
                CaptureScenario("wpf_bl121_light_offshore_narrow.png", va32Mixed, WindPark.UI.Audio.UiThemeMode.WinCcLight, 980, 480, assertDark: false);
            }
            finally
            {
                WindPark.UI.Theme.ScadaThemeManager.ApplyTheme(previousTheme);
            }
        });
    }
}
