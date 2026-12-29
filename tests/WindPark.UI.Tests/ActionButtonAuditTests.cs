using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using WindPark.Contracts.Common;
using Xunit;

namespace WindPark.UI.Tests;

/// <summary>
/// Structural XAML and theme parity audit for the locked Rev 7 ACTION_BTN master reference
/// (docs/ui/action-btn-reference.html). Enforces canonical ACTION_BTN tag syntax,
/// single unified button template (zero legacy ScadaControlState/ScadaButtonVisualState,
/// zero hardcoded hex on button definitions, max 5 bespoke structural templates),
/// button-only motion (zero pulsing storyboards outside ScadaTheme.xaml), fixed-height
/// anti-jitter status banners, and Rev 7 dual-theme semantic tokens.
/// </summary>
public sealed class ActionButtonAuditTests
{
    private static readonly HashSet<string> ApprovedBespokeButtonTemplates = new(StringComparer.OrdinalIgnoreCase)
    {
        "StickyMemoToggleButtonStyle",       // AlarmStickyNoteWindow.xaml — sticky-note pin/memo toggle
        "SystemTabButtonStyle",              // FarmExpansionWindow.xaml — matrix category tab strip
        "MatrixPinButtonStyle",              // FarmExpansionWindow.xaml — matrix pin header button
        "MatrixHeaderButtonStyle",           // FarmExpansionWindow.xaml — matrix column header button
        "ScadaAlarmCounterFilterButtonStyle" // MainWindow.xaml — flat ISA-18.2 severity counter pill
    };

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
    public void MasterReferenceMockup_ExistsOnDisk_AndIsLockedRev7()
    {
        string root = LocateRepoRoot();
        string mockupPath = Path.Combine(root, "docs", "ui", "action-btn-reference.html");
        string draftPath = Path.Combine(root, "docs", "ui", "action-btn-reference-draft.html");
        Assert.True(File.Exists(mockupPath), $"Frozen master reference missing at {mockupPath}");
        Assert.False(File.Exists(draftPath), $"Temporary draft mockup should be removed after promotion: {draftPath}");

        string html = File.ReadAllText(mockupPath);
        Assert.Contains("REV 7", html, StringComparison.Ordinal);
        Assert.Contains("SYS ARM", html, StringComparison.Ordinal);
        Assert.Contains("LOTO_SELECTED", html, StringComparison.Ordinal);
        Assert.Contains("ScadaUnifiedButtonTemplate", html, StringComparison.Ordinal);
        Assert.Contains("ScadaSysArmButtonStyle", html, StringComparison.Ordinal);
        Assert.DoesNotContain("SYS RESET", html, StringComparison.Ordinal);
        Assert.DoesNotContain("#2DD4BF", html, StringComparison.OrdinalIgnoreCase);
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
        Assert.Contains("FleetAutomationWindow.xaml", windowsWithTags);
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
    public void ScadaThemeXaml_ContainsLockedRev7UnifiedTemplate_AndRemovesRetiredTemplates()
    {
        string root = LocateRepoRoot();
        string themePath = Path.Combine(root, "src", "ui", "Theme", "ScadaTheme.xaml");
        string xaml = File.ReadAllText(themePath);

        // Must NOT contain retired pre-Rev-7 overlays or blink storyboards
        Assert.DoesNotContain("ExecutingLockInBar", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("ErrorFlashOverlay", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("SubtleTealOverlay", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("OneShotOutlineOverlay", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("RepeatBehavior=\"3x\"", xaml, StringComparison.Ordinal);

        // Must contain locked Rev 7 unified template, overlays, states, and semantic styles
        Assert.Contains("ScadaUnifiedButtonTemplate", xaml, StringComparison.Ordinal);
        Assert.Contains("LeftKeylineBar", xaml, StringComparison.Ordinal);
        Assert.Contains("AccentPulseOverlay", xaml, StringComparison.Ordinal);
        Assert.Contains("RedPulseOverlay", xaml, StringComparison.Ordinal);
        Assert.Contains("QUEUED_PAUSED", xaml, StringComparison.Ordinal);
        Assert.Contains("CONFIRMED_SELECTED", xaml, StringComparison.Ordinal);
        Assert.Contains("LOTO_SELECTED", xaml, StringComparison.Ordinal);
        Assert.Contains("CONFIRMED_COMPLETE", xaml, StringComparison.Ordinal);
        Assert.Contains("REJECTED", xaml, StringComparison.Ordinal);
        Assert.Contains("LOCKED_RED", xaml, StringComparison.Ordinal);
        Assert.Contains("ScadaButtonStyle", xaml, StringComparison.Ordinal);
        Assert.Contains("ScadaCompactButtonStyle", xaml, StringComparison.Ordinal);
        Assert.Contains("ScadaDispatchButtonStyle", xaml, StringComparison.Ordinal);
        Assert.Contains("ScadaProceedButtonStyle", xaml, StringComparison.Ordinal);
        Assert.Contains("ScadaSoftDangerButtonStyle", xaml, StringComparison.Ordinal);
        Assert.Contains("ScadaDangerButtonStyle", xaml, StringComparison.Ordinal);
        Assert.Contains("ScadaSysArmButtonStyle", xaml, StringComparison.Ordinal);
        Assert.Contains("ScadaChipLinkButtonStyle", xaml, StringComparison.Ordinal);
        Assert.Contains("ScadaEntityLinkButtonStyle", xaml, StringComparison.Ordinal);
        Assert.Contains("ScadaPopOutIconButtonStyle", xaml, StringComparison.Ordinal);
        Assert.Contains("ScadaFlatCardButtonStyle", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void UiCodebase_HasZeroLegacyButtonStateEnums_ZeroHardcodedButtonHex_AndOnlyApprovedBespokeTemplates()
    {
        string root = LocateRepoRoot();
        string uiDir = Path.Combine(root, "src", "ui");
        var sourceFiles = Directory.GetFiles(uiDir, "*.*", SearchOption.AllDirectories)
            .Where(static f =>
                (f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var legacyViolations = new List<string>();
        var hexViolations = new List<string>();
        var templateViolations = new List<string>();
        var hexRegex = new Regex(@"#[0-9A-Fa-f]{6,8}\b", RegexOptions.Compiled);
        var buttonTagRegex = new Regex(@"<Button\b[^>]*>", RegexOptions.Compiled | RegexOptions.Singleline);

        foreach (string file in sourceFiles)
        {
            string rel = Path.GetRelativePath(uiDir, file).Replace('\\', '/');
            string text = File.ReadAllText(file);

            if (text.Contains("ScadaControlState", StringComparison.Ordinal)
                || text.Contains("ScadaButtonVisualState", StringComparison.Ordinal)
                || text.Contains("WP_ACT_FARM_EXPANSION_FRAME", StringComparison.Ordinal))
            {
                legacyViolations.Add(rel);
            }

            if (!file.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            bool isTheme = rel.StartsWith("Theme/", StringComparison.OrdinalIgnoreCase);
            if (isTheme)
            {
                continue;
            }

            foreach (Match m in buttonTagRegex.Matches(text))
            {
                if (hexRegex.IsMatch(m.Value))
                {
                    hexViolations.Add($"{rel}: {m.Value.ReplaceLineEndings(" ")}");
                }
            }

            var doc = XDocument.Parse(text);
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            foreach (var style in doc.Descendants().Where(static e => e.Name.LocalName == "Style"))
            {
                string? targetType = style.Attribute("TargetType")?.Value;
                if (!string.Equals(targetType, "Button", StringComparison.Ordinal)
                    && !string.Equals(targetType, "{x:Type Button}", StringComparison.Ordinal))
                {
                    continue;
                }

                bool hasControlTemplate = style.Descendants().Any(static e => e.Name.LocalName == "ControlTemplate");
                if (!hasControlTemplate)
                {
                    continue;
                }

                string key = style.Attribute(x + "Key")?.Value ?? "<implicit>";
                if (!ApprovedBespokeButtonTemplates.Contains(key))
                {
                    templateViolations.Add($"{rel}: {key}");
                }
            }
        }

        Assert.Empty(legacyViolations);
        Assert.Empty(hexViolations);
        Assert.Empty(templateViolations);
    }

    [Fact]
    public void ScadaThemeXaml_ButtonTemplateAndStyles_ContainZeroHardcodedHex()
    {
        string root = LocateRepoRoot();
        string themePath = Path.Combine(root, "src", "ui", "Theme", "ScadaTheme.xaml");
        string xaml = File.ReadAllText(themePath);
        int start = xaml.IndexOf("x:Key=\"ScadaUnifiedButtonTemplate\"", StringComparison.Ordinal);
        int end = xaml.IndexOf("x:Key=\"ScadaFlatCardButtonStyle\"", StringComparison.Ordinal);
        Assert.True(start > 0 && end > start, "Could not locate ScadaUnifiedButtonTemplate..ScadaFlatCardButtonStyle block.");

        int styleEnd = xaml.IndexOf("</Style>", end, StringComparison.Ordinal);
        string block = xaml[start..styleEnd];
        var hexMatches = Regex.Matches(block, @"#[0-9A-Fa-f]{6,8}\b");
        Assert.Empty(hexMatches);
    }

    [Fact]
    public void ScadaActionButtonTracker_EnforcesRev7HoldDurations_AndLotoSelected()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(1400), WindPark.Adapters.Session.ScadaActionButtonTracker.OneShotConfirmHoldDuration);
        Assert.Equal(TimeSpan.FromMilliseconds(1000), WindPark.Adapters.Session.ScadaActionButtonTracker.RejectionHoldDuration);

        using var tracker = new WindPark.Adapters.Session.ScadaActionButtonTracker();
        var lotoState = tracker.ResolveState(
            "ACTION_BTN:SWITCHYARD:LOTO:ON",
            "FDR-001",
            isConfirmedOnSnapshot: true,
            isLockedRed: false,
            isLotoSelectedStyle: true);
        Assert.Equal(ActionButtonLifecycleState.LOTO_SELECTED, lotoState);

        var rejCmd = new CommandEnvelope(
            CommandId: "cmd-rej-test",
            IssuedAtTick: 10,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: "WTG-001",
            CommandType: CommandType.SET_TURBINE_DERATE_CAP,
            ActionBtnTag: "ACTION_BTN:TURBINE:DERATE:70",
            Payload: new Dictionary<string, string> { ["derateCapPct"] = "70" });
        tracker.RecordImmediateRejection(rejCmd, "Test rejection");

        var rejState = tracker.ResolveState(
            "ACTION_BTN:TURBINE:DERATE:70",
            "WTG-001",
            isConfirmedOnSnapshot: false,
            isLockedRed: false);
        Assert.Equal(ActionButtonLifecycleState.REJECTED, rejState);
    }

    /// <summary>
    /// Ratchet guard preventing any new XAML &lt;Button&gt; with theme:ActionButton.Tag from omitting
    /// theme:ActionButton.State binding. Pre-existing modal-submit / code-behind controls are frozen
    /// below so legacy screens do not churn while all new windows (including FleetAutomationWindow.xaml)
    /// must wire ScadaActionButtonTracker from day one.
    /// </summary>
    [Fact]
    public void AllTaggedActionButtons_MustBindLifecycleState_WithZeroNewExceptions()
    {
        var legacyExceptions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CrewDetailWindow.xaml|ACTION_BTN:CREW:RENAME",
            "CrewResourceStatusWindow.xaml|ACTION_BTN:CREW:HIRE",
            "CrewResourceStatusWindow.xaml|ACTION_BTN:CREW:DISMISS",
            "DispatchOrderWindow.xaml|ACTION_BTN:DISPATCH:ORDER:SUBMIT",
            "FarmExpansionWindow.xaml|ACTION_BTN:EXPANSION:ORDER_TURBINE",
            "FarmExpansionWindow.xaml|ACTION_BTN:EXPANSION:REPOWER_TURBINE",
            "GlobalFeatheringWindow.xaml|ACTION_BTN:FLEET:APPLY_PROFILE",
            "InspectionTrackerDialog.xaml|ACTION_BTN:INSPECTION:LOG_DONE",
            "InspectionTrackerDialog.xaml|ACTION_BTN:INSPECTION:TYPE:SAFETY",
            "InspectionTrackerDialog.xaml|ACTION_BTN:INSPECTION:TYPE:MAINT",
            "InspectionTrackerDialog.xaml|ACTION_BTN:INSPECTION:TYPE:OTHER",
            "InspectionTrackerDialog.xaml|ACTION_BTN:INSPECTION:BASELINE:TODAY",
            "InspectionTrackerDialog.xaml|ACTION_BTN:INSPECTION:BASELINE:NEVER",
            "LinkWorkOrderDialog.xaml|ACTION_BTN:WORK_ORDER:LINK_MODE:PARENT",
            "LinkWorkOrderDialog.xaml|ACTION_BTN:WORK_ORDER:LINK_MODE:CHILD",
            "LogisticsStatusWindow.xaml|ACTION_BTN:WORK_ORDER:EXPEDITE",
            "MainWindow.xaml|ACTION_BTN:ALARMS:ACK",
            "NewProjectWalkthroughWindow.xaml|ACTION_BTN:EXPANSION:ORDER_UPGRADE",
            "PlantDashboardsWindow.xaml|ACTION_BTN:DASHBOARD:RANGE:2H",
            "PlantDashboardsWindow.xaml|ACTION_BTN:DASHBOARD:RANGE:24H",
            "PlantDashboardsWindow.xaml|ACTION_BTN:DASHBOARD:RANGE:7D",
            "PlantDashboardsWindow.xaml|ACTION_BTN:DASHBOARD:RANGE:30D",
            "PlantDashboardsWindow.xaml|ACTION_BTN:DASHBOARD:TAB:GEN",
            "PlantDashboardsWindow.xaml|ACTION_BTN:DASHBOARD:TAB:DEMAND",
            "PlantDashboardsWindow.xaml|ACTION_BTN:DASHBOARD:TAB:MARKET",
            "PlantDashboardsWindow.xaml|ACTION_BTN:DASHBOARD:TAB:FIN",
            "SensorDetailWindow.xaml|ACTION_BTN:SENSOR:OEM_SILENCE",
            "SensorDetailWindow.xaml|ACTION_BTN:SENSOR:ADD_ALERT",
            "WorkOrderDetailWindow.xaml|ACTION_BTN:WORK_ORDER:UPDATE",
            "Controls/ScadaAlarmLongCard.xaml|ACTION_BTN:ALARMS:REACTIVATE",
            "Controls/WorkTicketView.xaml|ACTION_BTN:WORK_ORDER:EXPEDITE"
        };

        Assert.DoesNotContain(legacyExceptions, e => e.StartsWith("FleetAutomationWindow.xaml|", StringComparison.OrdinalIgnoreCase));

        string root = LocateRepoRoot();
        string uiDir = Path.Combine(root, "src", "ui");
        var xamlFiles = Directory.GetFiles(uiDir, "*.xaml", SearchOption.AllDirectories);
        var buttonTagRegex = new Regex(@"<Button\b[^>]*theme:ActionButton\.Tag=""([^""]+)""[^>]*>", RegexOptions.Compiled | RegexOptions.Singleline);

        var violations = new List<string>();
        foreach (string file in xamlFiles)
        {
            string rel = Path.GetRelativePath(uiDir, file).Replace('\\', '/');
            string content = File.ReadAllText(file);
            foreach (Match m in buttonTagRegex.Matches(content))
            {
                if (m.Value.Contains("theme:ActionButton.State=", StringComparison.Ordinal))
                {
                    continue;
                }

                string key = $"{rel}|{m.Groups[1].Value}";
                if (!legacyExceptions.Contains(key))
                {
                    violations.Add(key);
                }
            }
        }

        Assert.Empty(violations);
    }
}
