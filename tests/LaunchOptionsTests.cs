using WindPark.Adapters.Session;
using Xunit;

namespace WindPark.Tests;

public sealed class LaunchOptionsTests
{
    [Fact]
    public void Parse_DefaultsDebugTagsToOff()
    {
        var opts = LaunchOptions.Parse(Array.Empty<string>(), _ => null);
        Assert.False(opts.EnableDebugTags);
    }

    [Theory]
    [InlineData("-debug-ui")]
    [InlineData("--debug-ui")]
    [InlineData("--debug-tags")]
    [InlineData("--debug")]
    [InlineData("-d")]
    public void Parse_EnablesDebugTagsWhenCliFlagProvided(string flag)
    {
        var opts = LaunchOptions.Parse([flag], _ => null);
        Assert.True(opts.EnableDebugTags);
    }

    [Fact]
    public void Parse_EnablesDebugTagsFromEnvironmentVariable()
    {
        var opts = LaunchOptions.Parse(Array.Empty<string>(), name => name == "WINDPARK_DEBUG_UI" ? "1" : null);
        Assert.True(opts.EnableDebugTags);
        Assert.False(opts.CleanStart);
    }

    [Theory]
    [InlineData("--clean-start")]
    [InlineData("-clean-start")]
    [InlineData("--start-clean")]
    [InlineData("-start-clean")]
    public void Parse_EnablesCleanStartFromCliFlag(string flag)
    {
        var opts = LaunchOptions.Parse([flag], _ => null);
        Assert.True(opts.CleanStart);
        Assert.False(opts.EnableDebugTags);
    }

    [Fact]
    public void Parse_ComposesCleanStartAndDebugUi_AndSupportsEnvironmentVariable()
    {
        var combined = LaunchOptions.Parse(["--clean-start", "--debug-ui"], _ => null);
        Assert.True(combined.CleanStart);
        Assert.True(combined.EnableDebugTags);

        var envOnly = LaunchOptions.Parse(Array.Empty<string>(), name => name == "WINDPARK_CLEAN_START" ? "true" : null);
        Assert.True(envOnly.CleanStart);

        var overridden = LaunchOptions.Parse(["--clean-start", "--no-clean-start"], _ => null);
        Assert.False(overridden.CleanStart);

        var defaultOpts = LaunchOptions.Parse(Array.Empty<string>(), _ => null);
        Assert.Null(defaultOpts.DebugUiOverride);

        var explicitOff = LaunchOptions.Parse(["--no-debug-ui"], _ => null);
        Assert.False(explicitOff.EnableDebugTags);
        Assert.Equal(false, explicitOff.DebugUiOverride);

        var explicitOn = LaunchOptions.Parse(["--debug-ui"], _ => null);
        Assert.True(explicitOn.EnableDebugTags);
        Assert.Equal(true, explicitOn.DebugUiOverride);
    }

    [Fact]
    public void Parse_SupportsDemoModeAndScreenshotCaptureFlags()
    {
        var demo = LaunchOptions.Parse(["--demo-mode", "--save", "dist/demo-saves/texas.save.json"], _ => null);
        Assert.True(demo.DemoMode);
        Assert.Equal("dist/demo-saves/texas.save.json", demo.DemoSavePath);
        Assert.False(demo.CaptureScreenshots);
        Assert.Equal(1, demo.ScreenshotScale);

        var capture = LaunchOptions.Parse(
            [
                "--capture-screenshots",
                "--manifest", "tools/demo-screenshots/manifests",
                "--saves-dir", "dist/demo-saves",
                "--out", "dist/screenshots",
                "--dpi", "192",
                "--only", "readme"
            ],
            _ => null);
        Assert.True(capture.DemoMode);
        Assert.True(capture.CaptureScreenshots);
        Assert.Equal("tools/demo-screenshots/manifests", capture.ScreenshotManifestPath);
        Assert.Equal("dist/demo-saves", capture.DemoSavesDir);
        Assert.Equal("dist/screenshots", capture.ScreenshotOutputDir);
        Assert.Equal(2, capture.ScreenshotScale);
        Assert.Equal("readme", capture.ScreenshotOnlyFilter);

        var scaleClamped = LaunchOptions.Parse(["--capture-screenshots", "--scale", "99"], _ => null);
        Assert.Equal(2, scaleClamped.ScreenshotScale);

        var listTargets = LaunchOptions.Parse(["--list-targets"], _ => null);
        Assert.True(listTargets.ListCaptureTargets);
        Assert.True(listTargets.DemoMode);
    }

    [Fact]
    public void Parse_SupportsFixedScreenSizeWidthByHeightFlag()
    {
        var eqForm = LaunchOptions.Parse(["--fixed-screen-size=1600x900"], _ => null);
        Assert.True(eqForm.HasFixedScreenSize);
        Assert.Equal(1600, eqForm.FixedScreenWidth);
        Assert.Equal(900, eqForm.FixedScreenHeight);

        var upperX = LaunchOptions.Parse(["-fixed-screen-size=1920X1080"], _ => null);
        Assert.True(upperX.HasFixedScreenSize);
        Assert.Equal(1920, upperX.FixedScreenWidth);
        Assert.Equal(1080, upperX.FixedScreenHeight);

        var spaceForm = LaunchOptions.Parse(["--fixed-screen-size", "1440x900"], _ => null);
        Assert.True(spaceForm.HasFixedScreenSize);
        Assert.Equal(1440, spaceForm.FixedScreenWidth);
        Assert.Equal(900, spaceForm.FixedScreenHeight);

        var malformed = LaunchOptions.Parse(["--fixed-screen-size=not-a-size"], _ => null);
        Assert.False(malformed.HasFixedScreenSize);
        Assert.Null(malformed.FixedScreenWidth);
        Assert.Null(malformed.FixedScreenHeight);

        var negative = LaunchOptions.Parse(["--fixed-screen-size=-1600x900"], _ => null);
        Assert.False(negative.HasFixedScreenSize);

        var triple = LaunchOptions.Parse(["--fixed-screen-size=1920x1080x60"], _ => null);
        Assert.False(triple.HasFixedScreenSize);
    }

    [Theory]
    [InlineData("--start-muted")]
    [InlineData("-start-muted")]
    public void Parse_EnablesStartMutedFromCliFlag(string flag)
    {
        var opts = LaunchOptions.Parse([flag], _ => null);
        Assert.True(opts.StartMuted);
    }

    [Fact]
    public void Parse_SupportsStartMutedEnvVarAndExplicitNoStartMutedOverride()
    {
        var defaultOpts = LaunchOptions.Parse(Array.Empty<string>(), _ => null);
        Assert.False(defaultOpts.StartMuted);

        var envOne = LaunchOptions.Parse(Array.Empty<string>(), name => name == "WINDPARK_START_MUTED" ? "1" : null);
        Assert.True(envOne.StartMuted);

        var envTrue = LaunchOptions.Parse(Array.Empty<string>(), name => name == "WINDPARK_START_MUTED" ? "true" : null);
        Assert.True(envTrue.StartMuted);

        var cliOverridesEnv = LaunchOptions.Parse(["--no-start-muted"], name => name == "WINDPARK_START_MUTED" ? "1" : null);
        Assert.False(cliOverridesEnv.StartMuted);

        var cliLastFlagWins = LaunchOptions.Parse(["--start-muted", "-no-start-muted"], _ => null);
        Assert.False(cliLastFlagWins.StartMuted);
    }

    [Fact]
    public void Parse_SupportsLoadSlotAndExplicitSpeedOverride()
    {
        var eqForm = LaunchOptions.Parse(["--load-slot=slot-2", "--speed=50"], _ => null);
        Assert.True(eqForm.HasLoadSlot);
        Assert.Equal("slot-2", eqForm.LoadSlotId);
        Assert.Equal(50, eqForm.RequestedSpeed);
        Assert.Equal(50, eqForm.StressTestSpeed);

        var bareNumberNormalized = LaunchOptions.Parse(["--load-slot", "3", "--speed", "10"], _ => null);
        Assert.True(bareNumberNormalized.HasLoadSlot);
        Assert.Equal("slot-3", bareNumberNormalized.LoadSlotId);
        Assert.Equal(10, bareNumberNormalized.RequestedSpeed);

        var customName = LaunchOptions.Parse(["-load-slot=Benchmark_Nebraska-01"], _ => null);
        Assert.True(customName.HasLoadSlot);
        Assert.Equal("benchmark_nebraska-01", customName.LoadSlotId);
        Assert.Null(customName.RequestedSpeed);
    }

    [Theory]
    [InlineData("../slot-1")]
    [InlineData("..\\slot-1")]
    [InlineData("../../etc/passwd")]
    [InlineData("slot/1")]
    [InlineData("C:\\temp\\slot-1")]
    [InlineData("slot 1")]
    [InlineData("slot.1")]
    [InlineData("")]
    public void Parse_RejectsPathTraversalAndUnsafeLoadSlotIds(string badSlot)
    {
        var opts = LaunchOptions.Parse([$"--load-slot={badSlot}"], _ => null);
        Assert.False(opts.HasLoadSlot);
        Assert.Null(opts.LoadSlotId);

        Assert.False(LaunchOptions.TryParseSafeSlotId(badSlot, out _));
    }

    [Fact]
    public void Parse_SupportsStressProfileDurationAndWarmup_WithClamping()
    {
        var defaults = LaunchOptions.Parse(["--stress-test"], _ => null);
        Assert.Equal("phased", defaults.StressTestProfile);
        Assert.True(defaults.IsPhasedStressProfile);
        Assert.Equal(30, defaults.StressTestDurationSeconds);
        Assert.Equal(5, defaults.StressTestWarmupSeconds);

        var eqForm = LaunchOptions.Parse(
            ["--stress-test", "--stress-profile=steady", "--stress-duration=45", "--stress-warmup=8"],
            _ => null);
        Assert.Equal("steady", eqForm.StressTestProfile);
        Assert.False(eqForm.IsPhasedStressProfile);
        Assert.Equal(45, eqForm.StressTestDurationSeconds);
        Assert.Equal(8, eqForm.StressTestWarmupSeconds);

        var spaceAndClamp = LaunchOptions.Parse(
            ["--stress-test", "--stress-profile", "phased", "--stress-duration", "2", "--stress-warmup", "999"],
            _ => null);
        Assert.Equal("phased", spaceAndClamp.StressTestProfile);
        Assert.Equal(10, spaceAndClamp.StressTestDurationSeconds);
        Assert.Equal(120, spaceAndClamp.StressTestWarmupSeconds);

        var unknownProfile = LaunchOptions.Parse(["--stress-profile=unknown"], _ => null);
        Assert.Equal("phased", unknownProfile.StressTestProfile);
    }
}
