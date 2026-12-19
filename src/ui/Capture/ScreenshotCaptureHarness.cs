using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WindPark.Adapters.Demo;
using WindPark.Adapters.Presets;
using WindPark.Adapters.Session;
using WindPark.Persistence;
using WindPark.UI.Audio;
using WindPark.UI.Debug;
using WindPark.UI.Helpers;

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
        var featheringStore = new FeatheringProfileStore();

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
                                    featheringStore: featheringStore,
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

                            var (bitmap, widthPx, heightPx) = CaptureVisual(captureRoot, shot, clampedScale);
                            string pngPath = ScreenshotOutputManager.ResolveContainedPath(outputDir, shot.CategoryFolder, shot.Filename);
                            Directory.CreateDirectory(Path.GetDirectoryName(pngPath)!);
                            SavePng(bitmap, pngPath);

                            var record = ScreenshotOutputManager.CreateRecord(
                                spec: shot,
                                pixelWidth: widthPx,
                                pixelHeight: heightPx,
                                scaleFactor: clampedScale,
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

        // Render full window content (excluding Win32 non-client window border for crisp frameless shots)
        // when capturing a Window directly; or exact Visual bounds for ELEMENT crops.
        FrameworkElement renderRoot = rootElement is Window win && win.Content is FrameworkElement contentFe
            ? contentFe
            : rootElement;

        renderRoot.UpdateLayout();

        Rect cropRect;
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
        }
        else
        {
            cropRect = new Rect(0, 0, Math.Max(64, renderRoot.ActualWidth), Math.Max(64, renderRoot.ActualHeight));
        }

        int widthPx = Math.Max(16, (int)Math.Round(cropRect.Width * scaleFactor));
        int heightPx = Math.Max(16, (int)Math.Round(cropRect.Height * scaleFactor));
        var rtb = new RenderTargetBitmap(widthPx, heightPx, dpi, dpi, PixelFormats.Pbgra32);

        // Render base UI via VisualBrush clipped to cropRect (gives crisp vector scaling at 2x / 192 DPI!).
        var baseVisual = new DrawingVisual();
        using (var dc = baseVisual.RenderOpen())
        {
            var bgBrush = rootElement is Window w && w.Background is Brush b
                ? b
                : new SolidColorBrush(Color.FromRgb(11, 16, 22));
            dc.DrawRectangle(bgBrush, null, new Rect(0, 0, cropRect.Width, cropRect.Height));

            var vb = new VisualBrush(renderRoot)
            {
                Viewbox = cropRect,
                ViewboxUnits = BrushMappingMode.Absolute,
                Stretch = Stretch.None
            };
            dc.DrawRectangle(vb, null, new Rect(0, 0, cropRect.Width, cropRect.Height));
        }

        rtb.Render(baseVisual);

        // Render optional auto-tracked tutorial/feature callout overlay directly on top.
        var overlayVisual = ScreenshotCalloutOverlay.BuildOverlayVisual(
            captureRoot: renderRoot,
            captureSize: new Size(cropRect.Width, cropRect.Height),
            originOffset: new Vector(cropRect.Left, cropRect.Top),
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
