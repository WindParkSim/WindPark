using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WindPark.Adapters.Demo;
using WindPark.Adapters.Session;
using WindPark.Persistence;
using WindPark.UI.Audio;
using WindPark.UI.Debug;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.Capture;

public sealed record ScreenshotRunReport(
    IReadOnlyList<CapturedAssetRecord> CapturedAssets,
    PruneSummary Pruned,
    bool WasFilteredRun);

/// <summary>
/// In-process WPF screenshot capture harness for BL-053.
/// Renders full windows (1080p / 4K), native operational dialogs, cropped WP_* UI elements,
/// and optional auto-tracked tutorial callouts via RenderTargetBitmap without external UIA dependencies.
/// </summary>
public static class ScreenshotCaptureHarness
{
    public static async Task<ScreenshotRunReport> RunAsync(
        IReadOnlyList<ScreenshotShotSpec> shots,
        string savesDir,
        string outputDir,
        string dataDir,
        int scaleFactor,
        bool isFilteredRun,
        Func<SaveGameDocument, ISimulationSessionHost> createSessionFromSave,
        ScadaAudioService audioService,
        Action<string>? log = null)
    {
        int clampedScale = Math.Clamp(scaleFactor, 1, 2);
        Directory.CreateDirectory(outputDir);

        var captured = new List<CapturedAssetRecord>(shots.Count);
        var expectedRelPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        bool prevSuspended = DialogSizeMemory.IsSuspended;
        DialogSizeMemory.IsSuspended = true;
        try
        {
            foreach (var group in shots.GroupBy(static s => s.DemoScenarioId, StringComparer.OrdinalIgnoreCase))
            {
                string scenarioId = group.Key;
                string savePath = Path.Combine(savesDir, $"{scenarioId}.save.json");
                if (!File.Exists(savePath))
                {
                    throw new FileNotFoundException(
                        $"Generated demo save '{savePath}' not found for scenario '{scenarioId}'. " +
                        "Run WindPark.Headless --generate-demo-saves first.");
                }

                log?.Invoke($"Loading demo scenario '{scenarioId}' from '{savePath}'...");
                string rawJson = await File.ReadAllTextAsync(savePath);
                var saveDoc = SaveGameSerializer.Deserialize(rawJson);

                await using var session = createSessionFromSave(saveDoc);
                session.SetPaused(true);
                audioService.ResetSessionTracking();

                var mainWindow = new MainWindow(
                    session,
                    enableDebugTags: false,
                    saveRepository: null,
                    onMenuSelectionRequested: null,
                    audioService: audioService)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -3200,
                    Top = 0,
                    ShowInTaskbar = false,
                    ShowActivated = false
                };

                try
                {
                    mainWindow.Show();
                    await WaitForRenderAsync(mainWindow.Dispatcher);

                    foreach (var shot in group)
                    {
                        var setup = shot.WindowSetup ?? new ScreenshotWindowSetup();
                        UiThemeMode targetTheme = (setup.Theme ?? string.Empty).Trim().ToUpperInvariant() switch
                        {
                            "LIGHT" => UiThemeMode.WinCcLight,
                            "WARM" => UiThemeMode.Warm,
                            _ => UiThemeMode.GraphiteDark
                        };
                        if (ScadaThemeManager.CurrentMode != targetTheme)
                        {
                            ScadaThemeManager.ApplyTheme(targetTheme, forceBroadcast: true);
                            await WaitForRenderAsync(mainWindow.Dispatcher);
                        }

                        DebugTag.SetEnabled(setup.EnableDebugTags);
                        mainWindow.ApplyCaptureWindowSetup(setup);
                        await WaitForRenderAsync(mainWindow.Dispatcher);

                        Window? openDialog = null;
                        try
                        {
                            Visual captureRoot = mainWindow;
                            if (!string.IsNullOrWhiteSpace(shot.DialogKey))
                            {
                                openDialog = CaptureDialogFactory.CreateDialog(
                                    dialogKey: shot.DialogKey,
                                    session: session,
                                    mainWindow: mainWindow,
                                    mainViewModel: mainWindow.CaptureViewModel,
                                    audioService: audioService,
                                    saveRepo: null,
                                    dataDir: dataDir,
                                    setup: setup);
                                openDialog.ShowInTaskbar = false;
                                openDialog.Show();
                                await WaitForRenderAsync(openDialog.Dispatcher);

                                if (!string.IsNullOrWhiteSpace(setup.DialogSubTab))
                                {
                                    CaptureDialogFactory.ApplyDialogSubTab(openDialog, setup.DialogSubTab);
                                    await WaitForRenderAsync(openDialog.Dispatcher);
                                }

                                captureRoot = openDialog;
                            }

                            int effectiveScale = shot.RenderScaleOverride.HasValue
                                ? Math.Clamp(shot.RenderScaleOverride.Value, 1, 6)
                                : clampedScale;
                            var (bitmap, widthPx, heightPx) = CaptureVisual(captureRoot, shot, effectiveScale);
                            string pngPath = ScreenshotOutputManager.ResolveContainedPath(outputDir, shot.CategoryFolder, shot.Filename);
                            Directory.CreateDirectory(Path.GetDirectoryName(pngPath)!);
                            SavePng(bitmap, pngPath);

                            var record = ScreenshotOutputManager.CreateRecord(
                                spec: shot,
                                pixelWidth: widthPx,
                                pixelHeight: heightPx,
                                scaleFactor: effectiveScale,
                                snapshot: session.CurrentSnapshot,
                                mapTitle: session.EffectivePlantName);

                            ScreenshotOutputManager.WriteSidecar(pngPath, record);
                            captured.Add(record);
                            expectedRelPaths.Add(record.RelativePngPath);
                            expectedRelPaths.Add(record.RelativeTxtPath);

                            log?.Invoke($"  [CAPTURED] {shot.Id,-34} -> {record.RelativePngPath} ({widthPx}x{heightPx})");
                        }
                        finally
                        {
                            if (openDialog is not null)
                            {
                                openDialog.Close();
                                await WaitForRenderAsync(mainWindow.Dispatcher);
                            }
                        }
                    }
                }
                finally
                {
                    DebugTag.SetEnabled(false);
                    mainWindow.Close();
                }
            }

            PruneSummary pruned = new(0, 0);
            if (!isFilteredRun)
            {
                ScreenshotOutputManager.WriteIndex(outputDir, captured, clampedScale);
                pruned = ScreenshotOutputManager.PruneStaleAssets(outputDir, expectedRelPaths);
                log?.Invoke($"Pruned {pruned.DeletedFileCount} stale file(s) and {pruned.DeletedDirectoryCount} empty folder(s).");
            }

            return new ScreenshotRunReport(captured, pruned, isFilteredRun);
        }
        finally
        {
            ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: false);
            DialogSizeMemory.IsSuspended = prevSuspended;
        }
    }

    private static (RenderTargetBitmap Bitmap, int WidthPx, int HeightPx) CaptureVisual(
        Visual rootVisual,
        ScreenshotShotSpec shot,
        int scaleFactor)
    {
        double dpi = 96.0 * scaleFactor;
        var rootElement = (FrameworkElement)rootVisual;

        // Use the zero-margin visual host directly wrapping Window.Content (AdornerDecorator / Border)
        // so VisualBrush(renderRoot) and TransformToAncestor(renderRoot) share the exact same (0,0) origin
        // with zero Margin shift and zero edge clipping on full windows or dialogs.
        FrameworkElement renderRoot = rootElement;
        if (rootElement is Window win && win.Content is FrameworkElement contentFe)
        {
            renderRoot = VisualTreeHelper.GetParent(contentFe) as FrameworkElement ?? contentFe;
        }

        renderRoot.UpdateLayout();

        Rect cropRect;
        double topGutter = 0;
        double bottomGutter = 0;
        if (shot.TargetKind == ScreenshotTargetKind.ELEMENT && !string.IsNullOrWhiteSpace(shot.ElementName))
        {
            var targetEl = ScreenshotCalloutOverlay.FindNamedElement(renderRoot, shot.ElementName!)
                ?? throw new InvalidOperationException(
                    $"Shot '{shot.Id}': element '{shot.ElementName}' was not found in active visual tree.");
            targetEl.UpdateLayout();
            var pt = targetEl.TransformToAncestor(renderRoot).Transform(new Point(0, 0));
            double pad = Math.Clamp(shot.PaddingPx, 0, 64);
            double left = Math.Max(0, pt.X - pad);
            double top = Math.Max(0, pt.Y - pad);
            double right = Math.Min(renderRoot.ActualWidth, pt.X + targetEl.ActualWidth + pad);
            double bottom = Math.Min(renderRoot.ActualHeight, pt.Y + targetEl.ActualHeight + pad);
            cropRect = new Rect(left, top, Math.Max(16, right - left), Math.Max(16, bottom - top));

            // Add crisp SCADA canvas gutters on compact ELEMENT crops when callout badges/labels are present
            // so numbered pills never obscure button text.
            if (shot.Annotations is { Count: > 0 } && cropRect.Height < 220)
            {
                bool hasTop = shot.Annotations.Any(static a => (a.LabelPosition ?? "TOP_LEFT").StartsWith("TOP", StringComparison.OrdinalIgnoreCase));
                bool hasBottom = shot.Annotations.Any(static a => (a.LabelPosition ?? "TOP_LEFT").StartsWith("BOTTOM", StringComparison.OrdinalIgnoreCase));
                topGutter = hasTop ? 34 : 6;
                bottomGutter = hasBottom ? 34 : 6;
            }
        }
        else
        {
            cropRect = new Rect(0, 0, Math.Max(64, renderRoot.ActualWidth), Math.Max(64, renderRoot.ActualHeight));
        }

        double totalW = cropRect.Width;
        double totalH = cropRect.Height + topGutter + bottomGutter;
        int widthPx = Math.Max(16, (int)Math.Round(totalW * scaleFactor));
        int heightPx = Math.Max(16, (int)Math.Round(totalH * scaleFactor));
        var rtb = new RenderTargetBitmap(widthPx, heightPx, dpi, dpi, PixelFormats.Pbgra32);

        // Render base UI via VisualBrush clipped to cropRect (preserves exact vector sharpness at 2x / 192 DPI).
        var baseVisual = new DrawingVisual();
        using (var dc = baseVisual.RenderOpen())
        {
            var bgBrush = rootElement is Window w && w.Background is Brush b
                ? b
                : new SolidColorBrush(Color.FromRgb(11, 16, 22));
            dc.DrawRectangle(bgBrush, null, new Rect(0, 0, totalW, totalH));

            var vb = new VisualBrush(renderRoot)
            {
                Viewbox = cropRect,
                ViewboxUnits = BrushMappingMode.Absolute,
                Stretch = Stretch.None
            };
            dc.DrawRectangle(vb, null, new Rect(0, topGutter, cropRect.Width, cropRect.Height));
        }

        rtb.Render(baseVisual);

        // Render optional auto-tracked tutorial/feature callout overlay directly on top.
        var overlayVisual = ScreenshotCalloutOverlay.BuildOverlayVisual(
            captureRoot: renderRoot,
            captureSize: new Size(totalW, totalH),
            originOffset: new Vector(cropRect.Left, cropRect.Top - topGutter),
            annotations: shot.Annotations,
            pixelsPerDip: scaleFactor);
        if (overlayVisual is not null)
        {
            rtb.Render(overlayVisual);
        }

        rtb.Freeze();
        return (rtb, widthPx, heightPx);
    }

    private static void SavePng(BitmapSource bitmap, string outputPath)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None);
        encoder.Save(fs);
    }

    private static async Task WaitForRenderAsync(Dispatcher dispatcher)
    {
        await dispatcher.InvokeAsync(static () => { }, DispatcherPriority.Loaded);
        await dispatcher.InvokeAsync(static () => { }, DispatcherPriority.Render);
        await Task.Delay(60);
        await dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ApplicationIdle);
    }
}
