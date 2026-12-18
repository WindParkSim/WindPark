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
    }
}
