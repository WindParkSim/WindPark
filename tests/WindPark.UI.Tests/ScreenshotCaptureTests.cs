using System.IO;
using WindPark.Adapters.Demo;
using WindPark.UI.Capture;
using Xunit;

namespace WindPark.UI.Tests;

public sealed class ScreenshotCaptureTests
{
    [Fact]
    public void ResolveContainedPath_RejectsDirectoryTraversal()
    {
        string root = Path.Combine(Path.GetTempPath(), $"wp-cap-test-{Guid.NewGuid():N}");
        Assert.Throws<ArgumentException>(() => ScreenshotOutputManager.ResolveContainedPath(root, "../escape", "shot.png"));
        Assert.Throws<ArgumentException>(() => ScreenshotOutputManager.ResolveContainedPath(root, "promo", "../escape.png"));
        Assert.Throws<ArgumentException>(() => ScreenshotOutputManager.ResolveContainedPath(root, "promo", "sub/shot.png"));

        string valid = ScreenshotOutputManager.ResolveContainedPath(root, "promo/overview", "hero.png");
        Assert.StartsWith(Path.GetFullPath(root), valid, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("hero.png", valid, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PruneStaleAssets_RemovesOrphanedPngTxtAndEmptyDirectories_PreservingExpectedAndIndex()
    {
        string root = Path.Combine(Path.GetTempPath(), $"wp-prune-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(root, "promo"));
        Directory.CreateDirectory(Path.Combine(root, "retired-category"));

        try
        {
            File.WriteAllText(Path.Combine(root, "INDEX.txt"), "index");
            File.WriteAllText(Path.Combine(root, "promo", "keep.png"), "png");
            File.WriteAllText(Path.Combine(root, "promo", "keep.txt"), "txt");
            File.WriteAllText(Path.Combine(root, "promo", "stale.png"), "old");
            File.WriteAllText(Path.Combine(root, "promo", "stale.txt"), "old");
            File.WriteAllText(Path.Combine(root, "retired-category", "gone.png"), "old");

            var expected = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "promo/keep.png",
                "promo/keep.txt"
            };

            var summary = ScreenshotOutputManager.PruneStaleAssets(root, expected);

            Assert.Equal(3, summary.DeletedFileCount);
            Assert.Equal(1, summary.DeletedDirectoryCount);
            Assert.True(File.Exists(Path.Combine(root, "INDEX.txt")));
            Assert.True(File.Exists(Path.Combine(root, "promo", "keep.png")));
            Assert.True(File.Exists(Path.Combine(root, "promo", "keep.txt")));
            Assert.False(File.Exists(Path.Combine(root, "promo", "stale.png")));
            Assert.False(Directory.Exists(Path.Combine(root, "retired-category")));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void BuildSidecarAndIndex_ContainStructuredMetadataAndAnnotations()
    {
        var spec = new ScreenshotShotSpec(
            Id: "tutorial-top-bar",
            DemoScenarioId: "texas-day-shift-nominal",
            CategoryFolder: "tutorial",
            Filename: "top-bar.png",
            TargetKind: ScreenshotTargetKind.ELEMENT,
            Description: "Highlights the simulation clock and speed buttons.",
            Tags: ["tutorial", "bl-055-m02"],
            ElementName: "WP_TOP_BAR",
            Annotations:
            [
                new ScreenshotAnnotationSpec("WP_TOP_SPEED_10X", "BOX", "ACCENT_TEAL", "1", "Speed Controls")
            ],
            FeaturedControls: ["Speed Controls (1X-100X)", "Global Posture"],
            ReadmeOutputPath: "docs/images/windpark-top-bar.png");

        var rec = new CapturedAssetRecord(
            Spec: spec,
            RelativePngPath: "tutorial/top-bar.png",
            RelativeTxtPath: "tutorial/top-bar.txt",
            PixelWidth: 1900,
            PixelHeight: 68,
            ScaleFactor: 1,
            MapTitle: "Amarillo Plains Wind Station",
            DayNumber: 3,
            MinuteOfDay: 810,
            Tick: 3200,
            TurbineCount: 12,
            PoiExportMw: 42.6,
            ActiveAlarmCount: 2);

        string sidecar = ScreenshotOutputManager.BuildSidecarText(rec);
        Assert.Contains("Shot ID          : tutorial-top-bar", sidecar);
        Assert.Contains("1900x68 (1x / 96 DPI)", sidecar);
        Assert.Contains("[1] Speed Controls (WP_TOP_SPEED_10X)", sidecar);
        Assert.Contains("README Sync Path : docs/images/windpark-top-bar.png", sidecar);

        string index = ScreenshotOutputManager.BuildIndexText([rec], scaleFactor: 1);
        Assert.Contains("Total Assets : 1", index);
        Assert.Contains("tutorial/top-bar.png", index);
    }

    [Fact]
    public void SupportedDialogKeys_CoversCoreOperationalWindows()
    {
        Assert.Contains("TURBINE_DETAIL", CaptureDialogFactory.SupportedDialogKeys);
        Assert.Contains("BESS_GRID_CONTROL", CaptureDialogFactory.SupportedDialogKeys);
        Assert.Contains("BESS_CONTROLS", CaptureDialogFactory.SupportedDialogKeys);
        Assert.Contains("DISPATCH_ORDER", CaptureDialogFactory.SupportedDialogKeys);
        Assert.Contains("FINANCIAL_REPORT", CaptureDialogFactory.SupportedDialogKeys);
        Assert.Contains("FARM_EXPANSION", CaptureDialogFactory.SupportedDialogKeys);
        Assert.Contains("TURBINE_UPGRADE", CaptureDialogFactory.SupportedDialogKeys);
        Assert.Contains("NEW_PROJECT_WALKTHROUGH", CaptureDialogFactory.SupportedDialogKeys);
        Assert.Contains("PROJECT_CATALOG", CaptureDialogFactory.SupportedDialogKeys);
        Assert.Contains("PLANT_DASHBOARDS", CaptureDialogFactory.SupportedDialogKeys);
        Assert.Contains("PLANT_MIMIC_POPOUT", CaptureDialogFactory.SupportedDialogKeys);
        Assert.Contains("CREW_RESOURCE_STATUS", CaptureDialogFactory.SupportedDialogKeys);
        Assert.Contains("POST_OPEN_POSITION", CaptureDialogFactory.SupportedDialogKeys);
        Assert.Contains("CREW_DETAIL", CaptureDialogFactory.SupportedDialogKeys);
        Assert.Contains("GLOBAL_FEATHERING", CaptureDialogFactory.SupportedDialogKeys);
        Assert.Contains("ALERTS_MANAGEMENT", CaptureDialogFactory.SupportedDialogKeys);
        Assert.Contains("MAP_SELECTOR", CaptureDialogFactory.SupportedDialogKeys);
        Assert.Contains("OT_CONTROLLERS", CaptureDialogFactory.SupportedDialogKeys);
        Assert.Contains("FLEET_AUTOMATION", CaptureDialogFactory.SupportedDialogKeys);
        Assert.Contains("OT_CONTROLLER_DETAIL", CaptureDialogFactory.SupportedDialogKeys);
        Assert.Contains("INSPECTION_DETAIL", CaptureDialogFactory.SupportedDialogKeys);
        Assert.Contains("SITE_MAP_POPOUT", CaptureDialogFactory.SupportedDialogKeys);
        Assert.Contains("SWITCHYARD_ONELINE_POPOUT", CaptureDialogFactory.SupportedDialogKeys);
        Assert.Contains("TURBINE_VISUAL_POPOUT", CaptureDialogFactory.SupportedDialogKeys);
    }

    [Fact]
    public void ManifestLoader_DeserializesThemeAndSiteOutputPath()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"wp-manifest-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(tempFile, """
                {
                  "schemaVersion": "1.0.0",
                  "manifestId": "test-manifest",
                  "description": "Test manifest deserialization.",
                  "shots": [
                    {
                      "id": "light-overview",
                      "demoScenarioId": "texas-day-shift-nominal",
                      "categoryFolder": "promo/overview",
                      "filename": "light-overview.png",
                      "targetKind": "MAIN_WINDOW",
                      "windowSetup": {
                        "width": 1920,
                        "height": 1080,
                        "theme": "LIGHT"
                      },
                      "description": "Light mode overview test shot.",
                      "tags": ["promo"],
                      "siteOutputPath": "site/assets/images/hero-scada-overview-light.webp"
                    }
                  ]
                }
                """);

            var doc = ScreenshotManifestLoader.LoadFile(tempFile);
            Assert.Single(doc.Shots);
            Assert.Equal("LIGHT", doc.Shots[0].WindowSetup?.Theme);
            Assert.Equal("site/assets/images/hero-scada-overview-light.webp", doc.Shots[0].SiteOutputPath);
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }
}
