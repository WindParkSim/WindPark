using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using WindPark.UI.Audio;
using WindPark.UI.Controls;
using WindPark.UI.Theme;
using Xunit;

namespace WindPark.UI.Tests;

/// <summary>
/// Regression tests for UI-only gauge smoothing math (circular shortest-arc wrap and linear pitch convergence)
/// and concentric ScadaMenu RadioDot template alignment.
/// </summary>
public sealed class TurbineGaugeSmoothingTests
{
    [Fact]
    public void SmoothedChannel_CircularWrap_UsesShortestArcAndConverges()
    {
        SmoothedChannel ch = default;
        ch.Snap(350.0, isCircularAngle: true);
        Assert.True(ch.SetTarget(10.0, isCircularAngle: true));

        // First step must move clockwise through 0° (e.g., 350 -> 354), NOT counter-clockwise through 180°.
        Assert.True(ch.Step(0.033, isCircularAngle: true));
        double deltaFromStart = SmoothedChannel.ShortestAngleDelta(350.0, ch.Current);
        Assert.InRange(deltaFromStart, 0.5, 19.9);

        for (int i = 0; i < 60; i++)
        {
            if (!ch.Step(0.033, isCircularAngle: true)) break;
        }
        Assert.Equal(10.0, ch.Current, precision: 2);

        // Reverse wrap: 10° -> 350° moves counter-clockwise through 0°.
        Assert.True(ch.SetTarget(350.0, isCircularAngle: true));
        ch.Step(0.033, isCircularAngle: true);
        double reverseDelta = SmoothedChannel.ShortestAngleDelta(10.0, ch.Current);
        Assert.InRange(reverseDelta, -19.9, -0.5);
    }

    [Fact]
    public void SmoothedChannel_LinearPitch_ConvergesSmoothlyToTarget()
    {
        SmoothedChannel ch = default;
        ch.Snap(2.0, isCircularAngle: false);
        Assert.True(ch.SetTarget(88.0, isCircularAngle: false));

        Assert.True(ch.Step(0.033, isCircularAngle: false));
        Assert.InRange(ch.Current, 2.5, 87.5);

        for (int i = 0; i < 60; i++)
        {
            if (!ch.Step(0.033, isCircularAngle: false)) break;
        }
        Assert.Equal(88.0, ch.Current, precision: 2);
    }

    [Fact]
    public void MenuItemRadioDot_UsesConcentricSiblingEllipses_AndCapturesCleanPreview()
    {
        string? captureDir = Environment.GetEnvironmentVariable("WINDPARK_CAPTURE_VERIFY_DIR");

        WpfTestStaRunner.Run(() =>
        {
            ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);

            var radioChecked = ScadaWindowMenuBar.CreateActionItem(
                "Balanced Nominal", () => { }, selectionKind: ScadaMenuSelectionKind.RadioDot, isChecked: true);
            var radioUnchecked = ScadaWindowMenuBar.CreateActionItem(
                "Power Boost", () => { }, selectionKind: ScadaMenuSelectionKind.RadioDot, isChecked: false);
            var checkChecked = ScadaWindowMenuBar.CreateActionItem(
                "Callout Cards", () => { }, selectionKind: ScadaMenuSelectionKind.Check, isChecked: true);

            var panel = new StackPanel
            {
                Width = 260,
                Background = (Brush)Application.Current.FindResource("ScadaPanelBrush")
            };
            panel.Children.Add(radioChecked);
            panel.Children.Add(radioUnchecked);
            panel.Children.Add(checkChecked);

            // Host inside an off-screen Window so template parts load & DynamicResource resolves identically to live menus.
            var host = new Window
            {
                Width = 280,
                Height = 140,
                WindowStyle = WindowStyle.None,
                ShowInTaskbar = false,
                Content = panel
            };
            host.Content = panel;
            radioChecked.ApplyTemplate();
            host.Measure(new Size(280, 140));
            host.Arrange(new Rect(0, 0, 280, 140));
            host.UpdateLayout();
            panel.UpdateLayout();

            var radioRing = Assert.IsType<Grid>(radioChecked.Template.FindName("RadioRing", radioChecked));
            var radioRingStroke = Assert.IsType<Ellipse>(radioChecked.Template.FindName("RadioRingStroke", radioChecked));
            var radioDot = Assert.IsType<Ellipse>(radioChecked.Template.FindName("RadioDot", radioChecked));

            Assert.False(radioRing.UseLayoutRounding);
            Assert.Equal(12.0, radioRing.Width);
            Assert.Equal(12.0, radioRing.Height);
            Assert.Equal(10.0, radioRingStroke.Width);
            Assert.Equal(4.0, radioDot.Width);
            Assert.Equal(Visibility.Visible, radioDot.Visibility);

            // Re-run layout once template children are visible so TranslatePoint uses realized slot offsets.
            radioRing.Measure(new Size(12, 12));
            radioRing.Arrange(new Rect(0, 0, 12, 12));
            radioRing.UpdateLayout();

            Point ringCenter = radioRingStroke.TranslatePoint(new Point(radioRingStroke.Width * 0.5, radioRingStroke.Height * 0.5), radioRing);
            Point dotCenter = radioDot.TranslatePoint(new Point(radioDot.Width * 0.5, radioDot.Height * 0.5), radioRing);
            Assert.Equal(ringCenter.X, dotCenter.X, precision: 3);
            Assert.Equal(ringCenter.Y, dotCenter.Y, precision: 3);

            if (!string.IsNullOrWhiteSpace(captureDir))
            {
                Directory.CreateDirectory(captureDir);
                var rtb = new RenderTargetBitmap(280, 140, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(panel);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                using var fs = File.Create(System.IO.Path.Combine(captureDir, "radio-dot-verify.png"));
                enc.Save(fs);
            }

            host.Close();
        });
    }
}
