using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Xunit;

namespace WindPark.UI.Tests;

/// <summary>
/// Reusable offscreen WPF visual capture &amp; dark-surface SCADA pixel verification utility.
/// Paints the real Window.Background under the content tree with exact Margin offsets so rendered
/// 96-DPI PNGs match live OS presentation with zero transparency artifacts or edge cropping.
/// </summary>
internal static class WpfVisualCaptureHelper
{
    public const string CaptureDirEnvVar = "WINDPARK_UI_CAPTURE_DIR";

    /// <summary>
    /// Returns the unified optional PNG capture directory (<c>WINDPARK_UI_CAPTURE_DIR</c>) if set,
    /// creating it once so visual tests always execute render/surface assertions even when unset.
    /// </summary>
    public static string? ResolveOptionalCaptureDir()
    {
        string? dir = Environment.GetEnvironmentVariable(CaptureDirEnvVar);
        if (string.IsNullOrWhiteSpace(dir))
        {
            return null;
        }
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string? OptionalOutputPath(string? captureDir, string fileName) =>
        string.IsNullOrWhiteSpace(captureDir) ? null : Path.Combine(captureDir, fileName);

    public static RenderTargetBitmap ShowAndCaptureWindow(Window win, string? outputPngPath = null)
    {
        win.WindowStartupLocation = WindowStartupLocation.Manual;
        win.Left = -3400;
        win.Top = 0;
        win.ShowInTaskbar = false;
        win.ShowActivated = false;
        win.Show();
        PumpLayoutAndRender(win);
        return CaptureRenderedWindow(win, outputPngPath);
    }

    public static RenderTargetBitmap CaptureRenderedWindow(Window win, string? outputPngPath = null)
    {
        PumpLayoutAndRender(win);
        var root = (FrameworkElement)win.Content;
        int w = Math.Max(1, (int)Math.Ceiling(root.ActualWidth + root.Margin.Left + root.Margin.Right));
        int h = Math.Max(1, (int)Math.Ceiling(root.ActualHeight + root.Margin.Top + root.Margin.Bottom));

        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var bg = win.Background ?? new SolidColorBrush(Color.FromRgb(13, 17, 23));
            dc.DrawRectangle(bg, null, new Rect(0, 0, w, h));
            var vb = new VisualBrush(root)
            {
                Stretch = Stretch.None,
                AlignmentX = AlignmentX.Left,
                AlignmentY = AlignmentY.Top
            };
            dc.DrawRectangle(vb, null, new Rect(root.Margin.Left, root.Margin.Top, root.ActualWidth, root.ActualHeight));
        }
        rtb.Render(dv);

        if (!string.IsNullOrWhiteSpace(outputPngPath))
        {
            string? dir = Path.GetDirectoryName(outputPngPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using var fs = File.Create(outputPngPath);
            enc.Save(fs);
        }

        return rtb;
    }

    public static RenderTargetBitmap ScrollElementIntoViewAndCapture(Window win, string elementName, string? outputPngPath = null)
    {
        if (win.FindName(elementName) is FrameworkElement target)
        {
            target.BringIntoView();
        }
        return CaptureRenderedWindow(win, outputPngPath);
    }

    public static void PumpLayoutAndRender(Window win)
    {
        PumpDispatcher(win.Dispatcher);
        win.UpdateLayout();
        PumpDispatcher(win.Dispatcher);
    }

    public static void PumpDispatcher(Dispatcher dispatcher)
    {
        var frame = new DispatcherFrame();
        dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new DispatcherOperationCallback(_ =>
        {
            frame.Continue = false;
            return null;
        }), null);
        Dispatcher.PushFrame(frame);
    }

    public static double ComputeBrightWhitePixelRatio(RenderTargetBitmap rtb)
    {
        int w = rtb.PixelWidth;
        int h = rtb.PixelHeight;
        int stride = w * 4;
        byte[] pixels = new byte[h * stride];
        rtb.CopyPixels(pixels, stride, 0);
        int brightCount = 0;
        int total = w * h;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            byte b = pixels[i];
            byte g = pixels[i + 1];
            byte r = pixels[i + 2];
            if (r > 225 && g > 225 && b > 225)
            {
                brightCount++;
            }
        }
        return total == 0 ? 0.0 : (double)brightCount / total;
    }

    public static void AssertDarkScadaSurface(RenderTargetBitmap rtb, string surfaceLabel, double maxBrightWhiteRatio = 0.05)
    {
        double ratio = ComputeBrightWhitePixelRatio(rtb);
        Assert.True(
            ratio < maxBrightWhiteRatio,
            $"[{surfaceLabel}] Rendered bright-white pixel ratio {ratio:P2} exceeded dark-SCADA threshold {maxBrightWhiteRatio:P2} (likely unstyled DataGrid RowBackground, Aero2 disabled Button, or CheckBox).");
    }

    public static double ComputeLightPixelRatio(RenderTargetBitmap rtb)
    {
        int w = rtb.PixelWidth;
        int h = rtb.PixelHeight;
        int stride = w * 4;
        byte[] pixels = new byte[h * stride];
        rtb.CopyPixels(pixels, stride, 0);
        int lightCount = 0;
        int total = w * h;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            byte b = pixels[i];
            byte g = pixels[i + 1];
            byte r = pixels[i + 2];
            if (r > 195 && g > 195 && b > 195)
            {
                lightCount++;
            }
        }
        return total == 0 ? 0.0 : (double)lightCount / total;
    }

    public static void AssertLightScadaSurface(RenderTargetBitmap rtb, string surfaceLabel, double minLightPixelRatio = 0.25)
    {
        double ratio = ComputeLightPixelRatio(rtb);
        Assert.True(
            ratio >= minLightPixelRatio,
            $"[{surfaceLabel}] Rendered light pixel ratio {ratio:P2} fell below WinCC Light threshold {minLightPixelRatio:P2}.");
    }

    public static (double WarmRatio, double StarkWhiteRatio) ComputeWarmPixelRatios(RenderTargetBitmap rtb)
    {
        int w = rtb.PixelWidth;
        int h = rtb.PixelHeight;
        int stride = w * 4;
        byte[] pixels = new byte[h * stride];
        rtb.CopyPixels(pixels, stride, 0);
        int warmCount = 0;
        int starkWhiteCount = 0;
        int total = w * h;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            byte b = pixels[i];
            byte g = pixels[i + 1];
            byte r = pixels[i + 2];
            if (r > 248 && g > 248 && b > 248)
            {
                starkWhiteCount++;
            }
            else if (r >= 175 && g >= 165 && b >= 150 && r >= b)
            {
                warmCount++;
            }
        }
        return total == 0 ? (0.0, 0.0) : ((double)warmCount / total, (double)starkWhiteCount / total);
    }

    public static void AssertWarmScadaSurface(RenderTargetBitmap rtb, string surfaceLabel, double minWarmRatio = 0.25, double maxStarkWhiteRatio = 0.05)
    {
        var (warmRatio, starkWhiteRatio) = ComputeWarmPixelRatios(rtb);
        Assert.True(
            warmRatio >= minWarmRatio,
            $"[{surfaceLabel}] Rendered warm stone/parchment pixel ratio {warmRatio:P2} fell below Warm theme threshold {minWarmRatio:P2}.");
        Assert.True(
            starkWhiteRatio < maxStarkWhiteRatio,
            $"[{surfaceLabel}] Rendered stark-white pixel ratio {starkWhiteRatio:P2} exceeded Warm theme limit {maxStarkWhiteRatio:P2} (likely Aero2 white control leak).");
    }
}
