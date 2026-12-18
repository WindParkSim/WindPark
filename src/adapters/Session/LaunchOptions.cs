namespace WindPark.Adapters.Session;

/// <summary>
/// Parsed application startup flags controlling optional diagnostic/debug features.
/// </summary>
public sealed record LaunchOptions(bool EnableDebugTags)
{
    public static LaunchOptions Parse(
        IEnumerable<string>? args,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        bool debugTags = false;

        if (args is not null)
        {
            foreach (string arg in args)
            {
                if (string.Equals(arg, "-debug-ui", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(arg, "--debug-ui", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(arg, "--debug-tags", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(arg, "--debug", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(arg, "-d", StringComparison.OrdinalIgnoreCase))
                {
                    debugTags = true;
                }
                else if (string.Equals(arg, "-no-debug-ui", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(arg, "--no-debug-ui", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(arg, "--no-debug-tags", StringComparison.OrdinalIgnoreCase))
                {
                    debugTags = false;
                }
            }
        }

        if (!debugTags)
        {
            var envGetter = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
            string? envVal = envGetter("WINDPARK_DEBUG_UI");
            if (string.Equals(envVal, "1", StringComparison.OrdinalIgnoreCase)
                || string.Equals(envVal, "true", StringComparison.OrdinalIgnoreCase))
            {
                debugTags = true;
            }
        }

        return new LaunchOptions(EnableDebugTags: debugTags);
    }
}
