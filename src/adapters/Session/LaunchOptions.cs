namespace WindPark.Adapters.Session;

/// <summary>
/// Parsed application startup flags controlling optional diagnostic/debug and developer reset features.
/// </summary>
public sealed record LaunchOptions(bool EnableDebugTags, bool CleanStart = false)
{
    public static LaunchOptions Parse(
        IEnumerable<string>? args,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        bool debugTags = false;
        bool cleanStart = false;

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
                else if (string.Equals(arg, "--clean-start", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(arg, "-clean-start", StringComparison.OrdinalIgnoreCase))
                {
                    cleanStart = true;
                }
                else if (string.Equals(arg, "--no-clean-start", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(arg, "-no-clean-start", StringComparison.OrdinalIgnoreCase))
                {
                    cleanStart = false;
                }
            }
        }

        var envGetter = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        if (!debugTags)
        {
            string? envVal = envGetter("WINDPARK_DEBUG_UI");
            if (string.Equals(envVal, "1", StringComparison.OrdinalIgnoreCase)
                || string.Equals(envVal, "true", StringComparison.OrdinalIgnoreCase))
            {
                debugTags = true;
            }
        }

        if (!cleanStart)
        {
            string? cleanEnv = envGetter("WINDPARK_CLEAN_START");
            if (string.Equals(cleanEnv, "1", StringComparison.OrdinalIgnoreCase)
                || string.Equals(cleanEnv, "true", StringComparison.OrdinalIgnoreCase))
            {
                cleanStart = true;
            }
        }

        return new LaunchOptions(EnableDebugTags: debugTags, CleanStart: cleanStart);
    }
}
