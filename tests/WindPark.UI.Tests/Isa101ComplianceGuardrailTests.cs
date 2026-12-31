using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml.Linq;
using WindPark.Contracts.Common;
using WindPark.UI.Audio;
using WindPark.UI.Controls;
using WindPark.UI.Theme;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class Isa101ComplianceGuardrailTests
{
    private static string RepoRoot => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    [Fact]
    public void PriorityBadges_MeetWcagAaContrast_AndConsistentRuleAcrossAllThreeThemes()
    {
        static double Luminance(Color c)
        {
            static double Lin(byte ch)
            {
                double s = ch / 255.0;
                return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
            }
            return (0.2126 * Lin(c.R)) + (0.7152 * Lin(c.G)) + (0.0722 * Lin(c.B));
        }

        static double Contrast(Color a, Color b)
        {
            double l1 = Luminance(a);
            double l2 = Luminance(b);
            return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
        }

        foreach (var (name, p) in new[]
        {
            ("Dark", ScadaThemePalette.GraphiteDark),
            ("Warm", ScadaThemePalette.WarmSoft),
            ("Light", ScadaThemePalette.WinCcLight)
        })
        {
            double cr1 = Contrast(p.Priority1Bg.Color, p.Priority1Fg.Color);
            double cr2 = Contrast(p.Priority2Bg.Color, p.Priority2Fg.Color);
            double cr3 = Contrast(p.Priority3Bg.Color, p.Priority3Fg.Color);
            double cr4 = Contrast(p.Priority4Bg.Color, p.Priority4Fg.Color);

            Assert.True(cr1 >= 4.5, $"{name} P1 contrast {cr1:F2}:1 < 4.5:1");
            Assert.True(cr2 >= 4.5, $"{name} P2 contrast {cr2:F2}:1 < 4.5:1");
            Assert.True(cr3 >= 4.5, $"{name} P3 contrast {cr3:F2}:1 < 4.5:1");
            Assert.True(cr4 >= 4.5, $"{name} P4 contrast {cr4:F2}:1 < 4.5:1");

            // Locked consistent 2-rule across all 3 themes:
            // P1 & P4 use light ink (>0.8 lum); P2 & P3 use dark ink (<0.05 lum).
            Assert.True(Luminance(p.Priority1Fg.Color) > 0.80, $"{name} P1 must use light numeral ink.");
            Assert.True(Luminance(p.Priority4Fg.Color) > 0.80, $"{name} P4 must use light numeral ink.");
            Assert.True(Luminance(p.Priority2Fg.Color) < 0.05, $"{name} P2 must use dark numeral ink.");
            Assert.True(Luminance(p.Priority3Fg.Color) < 0.05, $"{name} P3 must use dark numeral ink.");
        }
    }

    [Fact]
    public void ButtonLabels_MeetWcagAaContrast_AcrossAllThreeThemes_AndNoDoubleDimming()
    {
        static double Luminance(Color c)
        {
            static double Lin(byte ch)
            {
                double s = ch / 255.0;
                return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
            }
            return (0.2126 * Lin(c.R)) + (0.7152 * Lin(c.G)) + (0.0722 * Lin(c.B));
        }

        static double Contrast(Color a, Color b)
        {
            double l1 = Luminance(a);
            double l2 = Luminance(b);
            return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
        }

        static Dictionary<string, Color> LoadColors(string fileName)
        {
            string path = Path.Combine(RepoRoot, "src", "ui", "Theme", fileName);
            var doc = XDocument.Load(path);
            XNamespace ns = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var map = new Dictionary<string, Color>(StringComparer.Ordinal);
            foreach (var el in doc.Descendants(ns + "SolidColorBrush"))
            {
                string? key = el.Attribute(x + "Key")?.Value;
                string? hex = el.Attribute("Color")?.Value;
                if (!string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(hex))
                {
                    map[key] = (Color)ColorConverter.ConvertFromString(hex);
                }
            }
            return map;
        }

        foreach (var (name, file) in new[]
        {
            ("Dark", "ScadaTheme.Dark.xaml"),
            ("Warm", "ScadaTheme.Warm.xaml"),
            ("Light", "ScadaTheme.Light.xaml")
        })
        {
            var c = LoadColors(file);
            (string Label, string Fg, string Bg)[] pairs =
            [
                ("Primary button", "ScadaTextBrush", "ScadaNeutralButtonBgBrush"),
                ("Silence Horn resting", "ScadaSecondaryTextBrush", "ScadaNeutralButtonBgBrush"),
                ("Disabled button", "ScadaDisabledTextBrush", "ScadaDisabledBgBrush"),
                ("Chip link", "ScadaChipLinkTextBrush", "ScadaChipLinkBgBrush"),
                ("Danger rest", "ScadaDangerRestTextBrush", "ScadaNeutralButtonBgBrush"),
                ("SoftDanger rest", "ScadaSoftDangerRestTextBrush", "ScadaNeutralButtonBgBrush"),
                ("SysArm rest", "ScadaSysArmRestTextBrush", "ScadaNeutralButtonBgBrush"),
                ("Muted on toolbar", "ScadaMutedBrush", "ScadaToolbarBrush"),
                ("Muted on panel", "ScadaMutedBrush", "ScadaPanelBrush")
            ];

            foreach (var (label, fgKey, bgKey) in pairs)
            {
                double cr = Contrast(c[fgKey], c[bgKey]);
                Assert.True(cr >= 4.5, $"{name} {label} ({fgKey} on {bgKey}) contrast {cr:F2}:1 < 4.5:1");
            }
        }

        string themeXaml = File.ReadAllText(Path.Combine(RepoRoot, "src", "ui", "Theme", "ScadaTheme.xaml"));
        Assert.DoesNotContain("ScadaBtnHoverBrush", themeXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("<Setter Property=\"Opacity\" Value=\"0.68\" />", themeXaml, StringComparison.Ordinal);
    }

    [Fact]
    public void Phase1_ExportHighResIconographyPack_WhenRequested()
    {
        if (!string.Equals(Environment.GetEnvironmentVariable("WINDPARK_EXPORT_ICON_PACK"), "1", StringComparison.Ordinal))
        {
            return;
        }

        string pngDir = Path.Combine(RepoRoot, "docs", "ui", "assets", "png");
        Directory.CreateDirectory(pngDir);
        var prev = ScadaThemeManager.CurrentMode;

        WpfTestStaRunner.Run(() =>
        {
            var iconsDict = new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/WindPark.UI;component/Theme/ScadaIcons.xaml", UriKind.Absolute)
            };

            static void SaveTransparentPng(FrameworkElement el, double logicalW, double logicalH, int pixelW, int pixelH, string outPath)
            {
                el.Width = logicalW;
                el.Height = logicalH;
                el.Measure(new Size(logicalW, logicalH));
                el.Arrange(new Rect(0, 0, logicalW, logicalH));
                el.UpdateLayout();

                double dpiX = 96.0 * (pixelW / logicalW);
                double dpiY = 96.0 * (pixelH / logicalH);
                var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(pixelW, pixelH, dpiX, dpiY, PixelFormats.Pbgra32);
                rtb.Render(el);

                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                using var fs = File.Create(outPath);
                enc.Save(fs);
            }

            try
            {
                foreach (var (mode, suffix) in new[]
                {
                    (UiThemeMode.GraphiteDark, "dark"),
                    (UiThemeMode.Warm, "warm"),
                    (UiThemeMode.WinCcLight, "light")
                })
                {
                    ScadaThemeManager.ApplyTheme(mode, forceBroadcast: true);
                    var p = ScadaThemeManager.CurrentPalette;

                    foreach (var (tier, slug) in new[]
                    {
                        (ScadaPriorityTier.Critical, "p1"),
                        (ScadaPriorityTier.Warning, "p2"),
                        (ScadaPriorityTier.Advisory, "p3"),
                        (ScadaPriorityTier.Info, "p4"),
                        (ScadaPriorityTier.Loto, "loto")
                    })
                    {
                        var b256 = new ScadaPriorityBadge { Tier = tier, BadgeSize = 24 };
                        SaveTransparentPng(b256, 24, 24, 256, 256, Path.Combine(pngDir, $"priority-{slug}-{suffix}-256.png"));
                        var b512 = new ScadaPriorityBadge { Tier = tier, BadgeSize = 24 };
                        SaveTransparentPng(b512, 24, 24, 512, 512, Path.Combine(pngDir, $"priority-{slug}-{suffix}-512.png"));
                    }

                    // UI vector icons
                    var iconSpecs = new (string Slug, string Key, bool Filled, Brush Brush, double Stroke, double Box)[]
                    {
                        ("open-in-new", "IconOpenInNewGeometry", false, p.TextPrimary, 1.6, 16),
                        ("eye-off", "IconEyeOffGeometry", false, p.TextMuted, 1.4, 16),
                        ("eye-on", "IconEyeOnGeometry", true, p.TextPrimary, 0, 16),
                        ("envelope-closed", "IconEnvelopeClosedGeometry", false, p.TextPrimary, 1.4, 16),
                        ("envelope-open", "IconEnvelopeOpenGeometry", false, p.TextPrimary, 1.3, 16),
                        ("all-clear-check", "IconAllClearCheckGeometry", false, p.NominalBar, 1.8, 24)
                    };
                    foreach (var (slug, key, filled, brush, stroke, box) in iconSpecs)
                    {
                        var geom = (Geometry)iconsDict[key];
                        var path = new System.Windows.Shapes.Path
                        {
                            Data = geom,
                            Fill = filled ? brush : Brushes.Transparent,
                            Stroke = filled ? null : brush,
                            StrokeThickness = stroke,
                            StrokeStartLineCap = PenLineCap.Round,
                            StrokeEndLineCap = PenLineCap.Round,
                            StrokeLineJoin = PenLineJoin.Round
                        };
                        var c = new Canvas { Width = box, Height = box };
                        c.Children.Add(path);
                        SaveTransparentPng(c, box, box, 256, 256, Path.Combine(pngDir, $"icon-{slug}-{suffix}-256.png"));
                    }

                    // MAI 4x strips
                    var maiCrit = new ScadaMovingAnalogIndicator
                    {
                        Label = "OIL LVL", MinValue = 20, MaxValue = 100, NormalLow = 60, NormalHigh = 95,
                        WarnThreshold = 50, CritThreshold = 40, CurrentValue = 38.4, Unit = "%",
                        Trend = ScadaMaiTrend.Down, IsCritical = true, Foreground = p.TextPrimary,
                        Margin = new Thickness(8, 0, 8, 0)
                    };
                    SaveTransparentPng(maiCrit, 326, 28, 1304, 112, Path.Combine(pngDir, $"mai-crit-{suffix}-4x.png"));

                    var maiWarn = new ScadaMovingAnalogIndicator
                    {
                        Label = "RH", MinValue = 0, MaxValue = 100, NormalLow = 20, NormalHigh = 65,
                        WarnThreshold = 75, CritThreshold = 92, CurrentValue = 88.0, Unit = "%",
                        Trend = ScadaMaiTrend.Up, IsCritical = false, Foreground = p.TextPrimary,
                        Margin = new Thickness(8, 0, 8, 0)
                    };
                    SaveTransparentPng(maiWarn, 326, 28, 1304, 112, Path.Combine(pngDir, $"mai-warn-{suffix}-4x.png"));
                }
            }
            finally
            {
                ScadaThemeManager.ApplyTheme(prev, forceBroadcast: true);
            }
        });
    }

    [Fact]
    public void ThemeDictionaries_DarkWarmLight_HaveIdenticalResourceKeys()
    {
        XNamespace xamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";
        string themeDir = Path.Combine(RepoRoot, "src", "ui", "Theme");

        HashSet<string> ReadKeys(string filename)
        {
            var doc = XDocument.Load(Path.Combine(themeDir, filename));
            return doc.Root!
                .Elements()
                .Select(e => e.Attribute(xamlNs + "Key")?.Value)
                .Where(k => !string.IsNullOrWhiteSpace(k))
                .Select(k => k!)
                .ToHashSet(StringComparer.Ordinal);
        }

        var dark = ReadKeys("ScadaTheme.Dark.xaml");
        var warm = ReadKeys("ScadaTheme.Warm.xaml");
        var light = ReadKeys("ScadaTheme.Light.xaml");

        Assert.NotEmpty(dark);
        Assert.Equal(dark.OrderBy(x => x), warm.OrderBy(x => x));
        Assert.Equal(dark.OrderBy(x => x), light.OrderBy(x => x));
    }

    [Fact]
    public void ThemePalettes_AllBrushesAreFrozen_AndAllThreeModesResolve()
    {
        var props = typeof(ScadaThemePalette)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.PropertyType == typeof(SolidColorBrush))
            .ToList();

        Assert.NotEmpty(props);
        foreach (var palette in new[] { ScadaThemePalette.GraphiteDark, ScadaThemePalette.WarmSoft, ScadaThemePalette.WinCcLight })
        {
            foreach (var prop in props)
            {
                var brush = prop.GetValue(palette) as SolidColorBrush;
                Assert.NotNull(brush);
                Assert.True(brush!.IsFrozen, $"Brush '{prop.Name}' must be pre-frozen.");
            }
        }

        var prev = ScadaThemeManager.CurrentMode;
        try
        {
            foreach (var mode in new[] { UiThemeMode.GraphiteDark, UiThemeMode.Warm, UiThemeMode.WinCcLight })
            {
                ScadaThemeManager.ApplyTheme(mode, forceBroadcast: false);
                foreach (var sev in new[] { AlarmSeverity.EMERGENCY, AlarmSeverity.CRITICAL, AlarmSeverity.WARNING, AlarmSeverity.ADVISORY, AlarmSeverity.INFO })
                {
                    var tp = ScadaAlarmPalette.Resolve(sev, isLoto: false);
                    Assert.True(tp.UnreadBorder.IsFrozen);
                    Assert.True(tp.UnreadBackground.IsFrozen);
                }
                var loto = ScadaAlarmPalette.Resolve(AlarmSeverity.INFO, isLoto: true);
                Assert.True(loto.UnreadBorder.IsFrozen);
            }
        }
        finally
        {
            ScadaThemeManager.ApplyTheme(prev, forceBroadcast: true);
        }
    }

    [Theory]
    [InlineData("\"GraphiteDark\"", UiThemeMode.GraphiteDark)]
    [InlineData("\"Dark\"", UiThemeMode.GraphiteDark)]
    [InlineData("\"Warm\"", UiThemeMode.Warm)]
    [InlineData("\"WarmSoft\"", UiThemeMode.Warm)]
    [InlineData("\"warm-soft\"", UiThemeMode.Warm)]
    [InlineData("\"WinCcLight\"", UiThemeMode.WinCcLight)]
    [InlineData("\"Light\"", UiThemeMode.WinCcLight)]
    [InlineData("0", UiThemeMode.GraphiteDark)]
    [InlineData("1", UiThemeMode.WinCcLight)]
    [InlineData("2", UiThemeMode.Warm)]
    public void UiThemeMode_JsonDeserialization_SupportsLegacyAndRev6Names(string json, UiThemeMode expected)
    {
        var actual = JsonSerializer.Deserialize<UiThemeMode>(json);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void InboxMessageAudio_SynthesizesValidWarmRisingFifthWav()
    {
        var def = ScadaAudioCatalog.Get(ScadaAudioSoundId.INBOX_MESSAGE);
        Assert.Equal("inbox_message", def.Key);
        Assert.False(def.RepeatsWhenActive);

        byte[] wav = ScadaPcmToneSynthesizer.SynthesizeWavBytes(ScadaAudioSoundId.INBOX_MESSAGE);
        Assert.True(wav.Length > 44);
        Assert.Equal((byte)'R', wav[0]);
        Assert.Equal((byte)'I', wav[1]);
        Assert.Equal((byte)'F', wav[2]);
        Assert.Equal((byte)'F', wav[3]);
        Assert.Equal((byte)'W', wav[8]);
        Assert.Equal((byte)'A', wav[9]);
        Assert.Equal((byte)'V', wav[10]);
        Assert.Equal((byte)'E', wav[11]);

        int expectedDataBytes = (int)Math.Round(0.48 * ScadaPcmToneSynthesizer.SampleRateHz) * 2;
        Assert.Equal(44 + expectedDataBytes, wav.Length);
    }

    [Fact]
    public void Phase1ControlsAndThemes_ZeroBareUpRightArrows_AndZeroLegacyTeal()
    {
        string[] files =
        [
            "src/ui/Theme/ScadaIcons.xaml",
            "src/ui/Theme/ScadaTheme.Dark.xaml",
            "src/ui/Theme/ScadaTheme.Warm.xaml",
            "src/ui/Theme/ScadaTheme.Light.xaml",
            "src/ui/Controls/ScadaPriorityBadge.xaml",
            "src/ui/Controls/ScadaPriorityBadge.xaml.cs",
            "src/ui/Controls/ScadaMovingAnalogIndicator.xaml",
            "src/ui/Controls/ScadaMovingAnalogIndicator.xaml.cs",
            "src/ui/Controls/ScadaWatchToggleButton.xaml",
            "src/ui/Controls/ScadaWatchToggleButton.xaml.cs",
            "src/ui/Controls/ScadaOpenWindowLink.xaml",
            "src/ui/Controls/ScadaOpenWindowLink.xaml.cs",
            "src/ui/Controls/ScadaTriageAccordionRow.xaml",
            "src/ui/Controls/ScadaTriageAccordionRow.xaml.cs"
        ];

        foreach (string rel in files)
        {
            string full = Path.Combine(RepoRoot, rel.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(full), $"Expected Phase 1 file missing: {rel}");
            string content = File.ReadAllText(full);
            Assert.DoesNotContain("\u2197", content, StringComparison.Ordinal);
            Assert.DoesNotContain("#2DD4BF", content, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Phase1_CentralizedComponentShowcase_RendersCleanlyInAllThreeThemes()
    {
        string? captureDir = Environment.GetEnvironmentVariable("WINDPARK_CAPTURE_VERIFY_DIR");
        var prev = ScadaThemeManager.CurrentMode;

        WpfTestStaRunner.Run(() =>
        {
            try
            {
                foreach (var (mode, suffix) in new[]
                {
                    (UiThemeMode.GraphiteDark, "dark"),
                    (UiThemeMode.Warm, "warm"),
                    (UiThemeMode.WinCcLight, "light")
                })
                {
                    ScadaThemeManager.ApplyTheme(mode, forceBroadcast: true);
                    var win = BuildShowcaseWindow(mode);
                    try
                    {
                        string? outPath = string.IsNullOrWhiteSpace(captureDir)
                            ? null
                            : Path.Combine(captureDir, $"phase1-showcase-{suffix}.png");
                        var rtb = WpfVisualCaptureHelper.ShowAndCaptureWindow(win, outPath);
                        if (mode == UiThemeMode.GraphiteDark)
                            WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb, $"Phase1 Showcase ({suffix})");
                        else if (mode == UiThemeMode.Warm)
                            WpfVisualCaptureHelper.AssertWarmScadaSurface(rtb, $"Phase1 Showcase ({suffix})");
                        else
                            WpfVisualCaptureHelper.AssertLightScadaSurface(rtb, $"Phase1 Showcase ({suffix})");
                    }
                    finally
                    {
                        win.Close();
                    }
                }
            }
            finally
            {
                ScadaThemeManager.ApplyTheme(prev, forceBroadcast: true);
            }
        });
    }

    private static Window BuildShowcaseWindow(UiThemeMode mode)
    {
        var win = new Window
        {
            Title = $"WindPark Phase 1 Showcase — {mode}",
            Width = 1040,
            Height = 760,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            SnapsToDevicePixels = true,
            UseLayoutRounding = true
        };
        win.SetResourceReference(Control.BackgroundProperty, "ScadaCanvasBrush");
        win.SetResourceReference(Control.ForegroundProperty, "ScadaTextBrush");

        var root = new StackPanel { Margin = new Thickness(18) };

        // Header
        var title = new TextBlock
        {
            Text = $"REV 6 CENTRALIZED COMPONENT SHOWCASE — {mode.ToString().ToUpperInvariant()}",
            FontSize = 14,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 12)
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "ScadaHeaderTextBrush");
        root.Children.Add(title);

        // Priority Badges row
        var badgeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14) };
        foreach (var tier in new[] { ScadaPriorityTier.Critical, ScadaPriorityTier.Warning, ScadaPriorityTier.Advisory, ScadaPriorityTier.Info, ScadaPriorityTier.Loto })
        {
            foreach (double sz in new[] { 22.0, 18.0, 14.0 })
            {
                badgeRow.Children.Add(new ScadaPriorityBadge { Tier = tier, BadgeSize = sz, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            }
        }
        root.Children.Add(Section("1. GEOMETRIC PRIORITY BADGES (P1-P4 + LOTO, 22 / 18 / 14 PX)", badgeRow));

        // MAI row
        var maiRow = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };
        maiRow.Children.Add(new ScadaMovingAnalogIndicator
        {
            Label = "OIL LVL", MinValue = 20, MaxValue = 100, NormalLow = 60, NormalHigh = 95,
            WarnThreshold = 50, CritThreshold = 40, CurrentValue = 38.4, Unit = "%",
            Trend = ScadaMaiTrend.Down, IsCritical = true, Margin = new Thickness(0, 0, 0, 6)
        });
        maiRow.Children.Add(new ScadaMovingAnalogIndicator
        {
            Label = "RH", MinValue = 0, MaxValue = 100, NormalLow = 20, NormalHigh = 65,
            WarnThreshold = 75, CritThreshold = 92, CurrentValue = 88.0, Unit = "%",
            Trend = ScadaMaiTrend.Up, IsCritical = false
        });
        root.Children.Add(Section("2. INLINE FLAT MOVING ANALOG INDICATORS (MAI)", maiRow));

        // Buttons, Eye Watch Toggle, OpenInNew Link, CheckBox
        var ctrlRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        ctrlRow.Children.Add(new ScadaWatchToggleButton { IsWatched = false, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
        ctrlRow.Children.Add(new ScadaWatchToggleButton { IsWatched = true, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center });
        ctrlRow.Children.Add(new ScadaOpenWindowLink { Text = "TUR-004", UseMonospace = true, IsBold = true, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center });
        ctrlRow.Children.Add(new ScadaOpenWindowLink { Text = "Gearbox Oil Lvl", IconSize = 11, Margin = new Thickness(0, 0, 18, 0), VerticalAlignment = VerticalAlignment.Center });

        var stdBtn = new Button { Content = "Switchyard...", Margin = new Thickness(0, 0, 8, 0) };
        stdBtn.SetResourceReference(FrameworkElement.StyleProperty, "ScadaButtonStyle");
        ctrlRow.Children.Add(stdBtn);

        var launchBtn = new Button { Content = "DISPATCH & TICKETING...", Margin = new Thickness(0, 0, 8, 0) };
        launchBtn.SetResourceReference(FrameworkElement.StyleProperty, "ScadaDispatchButtonStyle");
        ctrlRow.Children.Add(launchBtn);

        var estopBtn = new Button { Content = "PLANT EMERGENCY", Margin = new Thickness(0, 0, 12, 0) };
        estopBtn.SetResourceReference(FrameworkElement.StyleProperty, "ScadaEstopFixedToolbarButtonStyle");
        ctrlRow.Children.Add(estopBtn);

        var chk = new CheckBox { Content = "Watched", IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
        chk.SetResourceReference(FrameworkElement.StyleProperty, "ScadaCheckBoxStyle");
        ctrlRow.Children.Add(chk);
        root.Children.Add(Section("3. WATCH TOGGLE, OPTION A OPENINNEW, NEUTRAL BUTTONS & 176PX E-STOP", ctrlRow));

        // Status Bars
        var sbStack = new StackPanel();
        sbStack.Children.Add(new ScadaStatusBar { Variant = ScadaStatusBarVariant.CompactInline, Severity = ScadaStatusSeverity.Nominal, BadgeText = "NOMINAL", MessageText = "All systems nominal • 138 kV POI closed", Margin = new Thickness(0, 0, 0, 6) });
        sbStack.Children.Add(new ScadaStatusBar { Variant = ScadaStatusBarVariant.CompactInline, Severity = ScadaStatusSeverity.Warning, BadgeText = "WARNING", MessageText = "TUR-004 gearbox oil at 38.4% (cap 70%) • FDR-002 collector breaker OPEN", Margin = new Thickness(0, 0, 0, 6) });
        sbStack.Children.Add(new ScadaStatusBar { Variant = ScadaStatusBarVariant.CompactInline, Severity = ScadaStatusSeverity.Critical, BadgeText = "EMERGENCY", MessageText = "PLANT EMERGENCY TRIP ACTIVE // SAFETY INSPECTION IN PROGRESS" });
        root.Children.Add(Section("4. QUIET CANONICAL STATUS STRIPS (NEVER SOLID-FLOODED)", sbStack));

        // Triage Accordion Rows
        var triStack = new StackPanel();
        var chips = new StackPanel { Orientation = Orientation.Horizontal };
        chips.Children.Add(new ScadaOpenWindowLink { Text = "ASSET: TUR-004", UseMonospace = true, IsBold = true, Margin = new Thickness(0, 0, 12, 0) });
        chips.Children.Add(new ScadaOpenWindowLink { Text = "TIER-3: TUR-004-IO-DRVT", UseMonospace = true, Margin = new Thickness(0, 0, 12, 0) });
        chips.Children.Add(new ScadaOpenWindowLink { Text = "TUR-004-OIL-LVL", UseMonospace = true });

        triStack.Children.Add(new ScadaTriageAccordionRow
        {
            Tier = ScadaPriorityTier.Critical, TimestampText = "14:16", AssetText = "TUR-004",
            SummaryText = "Gearbox sump oil level at 38.4% (below 40.0% critical limit). Active power capped at 70%.",
            IsRead = false, IsExpanded = true, HasMai = true,
            MaiContent = new ScadaMovingAnalogIndicator
            {
                Label = "OIL LVL", MinValue = 20, MaxValue = 100, NormalLow = 60, NormalHigh = 95,
                WarnThreshold = 50, CritThreshold = 40, CurrentValue = 38.4, Unit = "%",
                Trend = ScadaMaiTrend.Down, IsCritical = true
            },
            ChipsContent = chips
        });
        triStack.Children.Add(new ScadaTriageAccordionRow
        {
            Tier = ScadaPriorityTier.Warning, TimestampText = "14:09", AssetText = "FDR-002",
            SummaryText = "Collector breaker FDR-002 is OPEN. Downstream unit TUR-005 isolated from 138 kV bus.",
            IsRead = false, IsExpanded = false
        });
        triStack.Children.Add(new ScadaTriageAccordionRow
        {
            Tier = ScadaPriorityTier.Advisory, TimestampText = "13:30", AssetText = "MET-001",
            SummaryText = "Free-stream wind backing from 268° to 295°. Gusts 13.8 m/s across row B.",
            IsRead = true, IsExpanded = false
        });
        triStack.Children.Add(new ScadaTriageAccordionRow
        {
            Tier = ScadaPriorityTier.Loto, TimestampText = "09:30", AssetText = "TUR-006",
            SummaryText = "Lockout tag active on TUR-006. Breaker-close and restart commands interlocked.",
            IsRead = true, IsExpanded = false
        });
        triStack.Children.Add(new ScadaTriageAccordionRow
        {
            Tier = ScadaPriorityTier.Info, TimestampText = "14:04", AssetText = "PLT-01",
            SummaryText = "Crew PLT-01 on site at SUB-001 gate. Feeder B protective relay flag latched.",
            IsRead = false, IsExpanded = false, IsMessageLayout = true, PrimaryActionLabel = "Archive"
        });
        root.Children.Add(Section("5. FLAT TRIAGE ACCORDION ROWS (EXPANDED CRIT + MAI, WARN, READ ADV, LOTO, MESSAGE)", triStack));

        win.Content = root;
        return win;
    }

    private static Border Section(string heading, UIElement content)
    {
        var border = new Border
        {
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 8, 10, 10),
            Margin = new Thickness(0, 0, 0, 10)
        };
        border.SetResourceReference(Border.BackgroundProperty, "ScadaPanelBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "ScadaBorderMajorBrush");
        var stack = new StackPanel();
        var lbl = new TextBlock
        {
            Text = heading,
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 6)
        };
        lbl.SetResourceReference(TextBlock.ForegroundProperty, "ScadaSecondaryTextBrush");
        stack.Children.Add(lbl);
        stack.Children.Add(content);
        border.Child = stack;
        return border;
    }

    [Fact]
    public void OperationalChildWindows_UseCenterOwnerAndNoManualCodeBehindPositioning()
    {
        var nonCenterOwnerAllowlist = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "MainWindow.xaml",
            "AlarmStickyNoteWindow.xaml",
            "PlantMimicWindow.xaml",
            "SiteMapPopoutWindow.xaml",
            "SwitchyardOneLinePopoutWindow.xaml",
            "TurbineVisualPopoutWindow.xaml"
        };

        string uiDir = Path.Combine(RepoRoot, "src", "ui");
        var seenAllowlist = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var violations = new List<string>();

        foreach (string xamlPath in Directory.EnumerateFiles(uiDir, "*.xaml", SearchOption.TopDirectoryOnly).OrderBy(static p => p, StringComparer.OrdinalIgnoreCase))
        {
            string fileName = Path.GetFileName(xamlPath);
            string xaml = File.ReadAllText(xamlPath);
            if (!xaml.Contains("<Window", StringComparison.Ordinal)) continue;

            if (nonCenterOwnerAllowlist.Contains(fileName))
            {
                seenAllowlist.Add(fileName);
                continue;
            }

            if (!xaml.Contains("WindowStartupLocation=\"CenterOwner\"", StringComparison.Ordinal))
            {
                violations.Add($"{fileName}: must declare WindowStartupLocation=\"CenterOwner\" (mirror TurbineDetailWindow.xaml / ReportsDetailWindow.xaml).");
            }

            string csPath = xamlPath + ".cs";
            if (File.Exists(csPath))
            {
                string code = File.ReadAllText(csPath);
                if (code.Contains("WindowStartupLocation.Manual", StringComparison.Ordinal))
                {
                    violations.Add($"{Path.GetFileName(csPath)}: must not override positioning with WindowStartupLocation.Manual (mirror TurbineDetailWindow.xaml.cs / ReportsDetailWindow.xaml.cs).");
                }
                if (code.Contains("ComputeInitialBounds", StringComparison.Ordinal)
                    && !string.Equals(fileName, "DispatchOrderWindow.xaml", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(fileName, "WorkOrderDetailWindow.xaml", StringComparison.OrdinalIgnoreCase))
                {
                    violations.Add($"{Path.GetFileName(csPath)}: must not call ComputeInitialBounds; rely on CenterOwner + DialogSizeMemory.Attach (mirror TurbineDetailWindow.xaml.cs / ReportsDetailWindow.xaml.cs).");
                }
            }
        }

        foreach (string stale in nonCenterOwnerAllowlist.Except(seenAllowlist, StringComparer.OrdinalIgnoreCase))
        {
            violations.Add($"Remove stale entry '{stale}' from nonCenterOwnerAllowlist.");
        }

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void OperationalWindowsAndDialogs_UseCanonicalHeaderAndFooterChromeStyles()
    {
        var permanentExempt = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "MainWindow.xaml",
            "AlarmStickyNoteWindow.xaml",
            "ScadaMessageDialog.xaml",
            "ConfirmActionDialog.xaml",
            "AuthorityFineDialog.xaml",
            "CopyUserRulePreviewDialog.xaml",
            "TurbineDetailWindow.xaml"
        };

        var wallboardPopoutsNoFooter = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "PlantMimicWindow.xaml",
            "SiteMapPopoutWindow.xaml",
            "SwitchyardOneLinePopoutWindow.xaml",
            "TurbineVisualPopoutWindow.xaml"
        };

        // Shrinking Phase 5-6 migration allowlists: remove each file as soon as it adopts the canonical style.
        var headerMigrationAllowlist = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "AddLogNoteWindow.xaml",
            "BessControlsWindow.xaml",
            "CrewDetailWindow.xaml",
            "LinkWorkOrderDialog.xaml",
            "NewProjectWalkthroughWindow.xaml",
            "OtControllerDetailWindow.xaml",
            "ProjectCatalogBrowserWindow.xaml",
            "SensorDetailWindow.xaml"
        };

        var footerMigrationAllowlist = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "AddLogNoteWindow.xaml",
            "AlertsManagementWindow.xaml",
            "BessControlsWindow.xaml",
            "BessGridControlWindow.xaml",
            "ContractsWindow.xaml",
            "ControlRoomHelpWindow.xaml",
            "DebugControlsWindow.xaml",
            "FinancialReportWindow.xaml",
            "FleetAutomationWindow.xaml",
            "LinkWorkOrderDialog.xaml",
            "LogisticsStatusWindow.xaml",
            "NewProjectWalkthroughWindow.xaml",
            "OtControllerDetailWindow.xaml",
            "OtControllersWindow.xaml",
            "PlantDashboardsWindow.xaml",
            "PlantPoliciesWindow.xaml",
            "PostOpenPositionDialog.xaml",
            "ProjectCatalogBrowserWindow.xaml",
            "SensorDetailWindow.xaml",
            "SettingsWindow.xaml"
        };

        string uiDir = Path.Combine(RepoRoot, "src", "ui");
        var windowFiles = Directory.EnumerateFiles(uiDir, "*.xaml", SearchOption.TopDirectoryOnly)
            .OrderBy(static p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var existingWindowNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var violations = new List<string>();

        foreach (string xamlPath in windowFiles)
        {
            string fileName = Path.GetFileName(xamlPath);
            string xaml = File.ReadAllText(xamlPath);
            if (!xaml.Contains("<Window", StringComparison.Ordinal)) continue;
            existingWindowNames.Add(fileName);

            if (permanentExempt.Contains(fileName)) continue;

            bool hasHeader = xaml.Contains("ScadaWindowHeaderCardStyle", StringComparison.Ordinal);
            bool hasFooter = xaml.Contains("ScadaDialogFooterCardStyle", StringComparison.Ordinal);

            if (headerMigrationAllowlist.Contains(fileName))
            {
                if (hasHeader)
                {
                    violations.Add($"Remove '{fileName}' from headerMigrationAllowlist — it now uses ScadaWindowHeaderCardStyle!");
                }
            }
            else if (!hasHeader)
            {
                violations.Add($"{fileName}: must use ScadaWindowHeaderCardStyle (mirror ReportsDetailWindow.xaml / SensorsSummaryDefaultViewDialog.xaml).");
            }

            if (!wallboardPopoutsNoFooter.Contains(fileName))
            {
                if (footerMigrationAllowlist.Contains(fileName))
                {
                    if (hasFooter)
                    {
                        violations.Add($"Remove '{fileName}' from footerMigrationAllowlist — it now uses ScadaDialogFooterCardStyle!");
                    }
                }
                else if (!hasFooter)
                {
                    violations.Add($"{fileName}: must use ScadaDialogFooterCardStyle (mirror ReportsDetailWindow.xaml / SensorsSummaryDefaultViewDialog.xaml).");
                }
            }
        }

        foreach (string stale in headerMigrationAllowlist.Except(existingWindowNames, StringComparer.OrdinalIgnoreCase))
        {
            violations.Add($"Remove stale entry '{stale}' from headerMigrationAllowlist.");
        }
        foreach (string stale in footerMigrationAllowlist.Except(existingWindowNames, StringComparer.OrdinalIgnoreCase))
        {
            violations.Add($"Remove stale entry '{stale}' from footerMigrationAllowlist.");
        }

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void DebugVisibilityBindings_AlwaysSpecifyCollapsedFallback_WhenUsingRelativeSource()
    {
        string uiDir = Path.Combine(RepoRoot, "src", "ui");
        var violations = new List<string>();
        var rxVis = new System.Text.RegularExpressions.Regex(
            @"Visibility=""\{Binding[^""]*(?:DebugUiVisibility|DebugControlsVisibility)[^""]*RelativeSource[^""]*\}""",
            System.Text.RegularExpressions.RegexOptions.Compiled);
        var rxBool = new System.Text.RegularExpressions.Regex(
            @"ShowDebugMetadata=""\{Binding[^""]*RelativeSource[^""]*\}""",
            System.Text.RegularExpressions.RegexOptions.Compiled);

        foreach (string xamlPath in Directory.EnumerateFiles(uiDir, "*.xaml", SearchOption.AllDirectories)
            .Where(static p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                             && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)))
        {
            string[] lines = File.ReadAllLines(xamlPath);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                foreach (System.Text.RegularExpressions.Match m in rxVis.Matches(line))
                {
                    if (!m.Value.Contains("FallbackValue=Collapsed", StringComparison.Ordinal))
                    {
                        violations.Add($"{Path.GetFileName(xamlPath)}:{i + 1}: debug Visibility RelativeSource binding must specify FallbackValue=Collapsed.");
                    }
                }
                foreach (System.Text.RegularExpressions.Match m in rxBool.Matches(line))
                {
                    if (!m.Value.Contains("FallbackValue=False", StringComparison.Ordinal))
                    {
                        violations.Add($"{Path.GetFileName(xamlPath)}:{i + 1}: ShowDebugMetadata RelativeSource binding must specify FallbackValue=False.");
                    }
                }
            }
        }

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }
}
