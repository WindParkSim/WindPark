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
}
