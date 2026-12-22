using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using WindPark.Contracts.Common;
using Xunit;

namespace WindPark.UI.Tests;

/// <summary>
/// Structural XAML and theme parity audit for the locked ACTION_BTN master reference
/// (docs/ui/action-btn-reference.html). Enforces canonical ACTION_BTN tag syntax,
/// button-only motion (zero pulsing storyboards outside ScadaTheme.xaml), fixed-height
/// anti-jitter status banners, Subtle Teal / One-Shot / Red Emergency / SYS ARM theme
/// tokens, and absence of retired lock-in bar or red-error-flash templates.
/// </summary>
public sealed class ActionButtonAuditTests
{
    private static string LocateRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "WindPark.sln")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate WindPark.sln from test base directory.");
    }

    [Fact]
    public void MasterReferenceMockup_ExistsOnDisk()
    {
        string root = LocateRepoRoot();
        string mockupPath = Path.Combine(root, "docs", "ui", "action-btn-reference.html");
        Assert.True(File.Exists(mockupPath), $"Frozen master reference missing at {mockupPath}");
        string html = File.ReadAllText(mockupPath);
        Assert.Contains("SYS ARM", html, StringComparison.Ordinal);
        Assert.DoesNotContain("SYS RESET", html, StringComparison.Ordinal);
    }

    [Fact]
    public void AllXamlActionButtonTags_ConformToCanonicalSchemaPattern_AndCoverOperationalWindows()
    {
        string root = LocateRepoRoot();
        string uiDir = Path.Combine(root, "src", "ui");
        var xamlFiles = Directory.GetFiles(uiDir, "*.xaml", SearchOption.AllDirectories);
        Assert.NotEmpty(xamlFiles);

        var tagRegex = new Regex(@"theme:ActionButton\.Tag=""([^""]+)""", RegexOptions.Compiled);
        var kindRegex = new Regex(@"theme:ActionButton\.Kind=""([^""]+)""", RegexOptions.Compiled);
        var validKinds = new HashSet<string>(Enum.GetNames<ActionButtonKind>(), StringComparer.Ordinal);

        int totalTaggedButtons = 0;
        var invalidTags = new List<string>();
        var invalidKinds = new List<string>();
        var windowsWithTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string file in xamlFiles)
        {
            string content = File.ReadAllText(file);
            string rel = Path.GetRelativePath(uiDir, file);

            foreach (Match m in tagRegex.Matches(content))
            {
                string tag = m.Groups[1].Value;
                totalTaggedButtons++;
                windowsWithTags.Add(rel);
                if (!ActionButtonTagValidator.IsValid(tag))
                {
                    invalidTags.Add($"{rel}: {tag}");
                }
            }

            foreach (Match m in kindRegex.Matches(content))
            {
                string kind = m.Groups[1].Value;
                if (!validKinds.Contains(kind))
                {
                    invalidKinds.Add($"{rel}: {kind}");
                }
            }
        }

        Assert.Empty(invalidTags);
        Assert.Empty(invalidKinds);
        Assert.True(totalTaggedButtons >= 90, $"Expected >= 90 ACTION_BTN tagged controls across operational XAML windows, found {totalTaggedButtons}.");
        Assert.Contains("TurbineDetailWindow.xaml", windowsWithTags);
        Assert.Contains("BessGridControlWindow.xaml", windowsWithTags);
        Assert.Contains("MainWindow.xaml", windowsWithTags);
        Assert.Contains("GlobalFeatheringWindow.xaml", windowsWithTags);
        Assert.Contains("CrewResourceStatusWindow.xaml", windowsWithTags);
        Assert.Contains("CrewDetailWindow.xaml", windowsWithTags);
        Assert.Contains("SensorDetailWindow.xaml", windowsWithTags);
        Assert.Contains("WorkOrderDetailWindow.xaml", windowsWithTags);
        Assert.Contains("FarmExpansionWindow.xaml", windowsWithTags);
        Assert.Contains("LogisticsStatusWindow.xaml", windowsWithTags);
        Assert.Contains("NewProjectWalkthroughWindow.xaml", windowsWithTags);
        Assert.Contains("DispatchOrderWindow.xaml", windowsWithTags);
    }

    [Fact]
    public void ButtonOnlyMotionInvariant_ZeroBeginStoryboardOutsideScadaThemeXaml()
    {
        string root = LocateRepoRoot();
        string uiDir = Path.Combine(root, "src", "ui");
        var xamlFiles = Directory.GetFiles(uiDir, "*.xaml", SearchOption.AllDirectories);

        var forbiddenStoryboardNames = new[]
        {
            "TurbineDetailTransitionPulseStoryboard",
            "TransitionPulseStoryboard",
            "FeatherBlinkStoryboard",
            "PulseAlgoFillStoryboard",
            "WP_TDET_STATUS_PULSE_OVERLAY",
            "WP_DETAIL_STATUS_PULSE_OVERLAY"
        };

        var violations = new List<string>();
        foreach (string file in xamlFiles)
        {
            string rel = Path.GetRelativePath(uiDir, file).Replace('\\', '/');
            string content = File.ReadAllText(file);

            foreach (string forbidden in forbiddenStoryboardNames)
            {
                if (content.Contains(forbidden, StringComparison.Ordinal))
                {
                    violations.Add($"{rel} still references retired non-button motion artifact '{forbidden}'.");
                }
            }

            bool isTheme = string.Equals(rel, "Theme/ScadaTheme.xaml", StringComparison.OrdinalIgnoreCase);
            if (!isTheme && content.Contains("<BeginStoryboard", StringComparison.Ordinal))
            {
                violations.Add($"{rel} contains <BeginStoryboard> outside Theme/ScadaTheme.xaml (violates Button-Only Motion invariant).");
            }
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void StatusBanners_UseFixedHeight48_ForZeroJitterLayout()
    {
        string root = LocateRepoRoot();
        string[] bannerPairs =
        [
            Path.Combine(root, "src", "ui", "TurbineDetailWindow.xaml"),
            Path.Combine(root, "src", "ui", "MainWindow.xaml")
        ];
        string[] bannerNames = ["WP_TDET_STATUS_BAR", "WP_DETAIL_STATUS_BAR"];

        for (int i = 0; i < bannerPairs.Length; i++)
        {
            var doc = XDocument.Load(bannerPairs[i]);
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var banner = doc.Descendants().FirstOrDefault(e =>
                string.Equals(e.Attribute(x + "Name")?.Value, bannerNames[i], StringComparison.Ordinal));
            Assert.NotNull(banner);
            Assert.Equal("48", banner!.Attribute("Height")?.Value);
            Assert.Null(banner.Attribute("MinHeight"));
        }
    }

    [Fact]
    public void ScadaThemeXaml_ContainsLockedRev6ActionButtonTemplates_AndRemovesRetiredTemplates()
    {
        string root = LocateRepoRoot();
        string themePath = Path.Combine(root, "src", "ui", "Theme", "ScadaTheme.xaml");
        string xaml = File.ReadAllText(themePath);

        // Must NOT contain retired pre-refactor overlays
        Assert.DoesNotContain("ExecutingLockInBar", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("ErrorFlashOverlay", xaml, StringComparison.Ordinal);

        // Must contain locked Rev 6 overlays, states, and SYS ARM emergency style
        Assert.Contains("SubtleTealOverlay", xaml, StringComparison.Ordinal);
        Assert.Contains("OneShotOutlineOverlay", xaml, StringComparison.Ordinal);
        Assert.Contains("RedPulseOverlay", xaml, StringComparison.Ordinal);
        Assert.Contains("QUEUED_PAUSED", xaml, StringComparison.Ordinal);
        Assert.Contains("CONFIRMED_SELECTED", xaml, StringComparison.Ordinal);
        Assert.Contains("CONFIRMED_COMPLETE", xaml, StringComparison.Ordinal);
        Assert.Contains("LOCKED_RED", xaml, StringComparison.Ordinal);
        Assert.Contains("ScadaSysArmButtonStyle", xaml, StringComparison.Ordinal);
        Assert.Contains("RepeatBehavior=\"3x\"", xaml, StringComparison.Ordinal);
    }
}
