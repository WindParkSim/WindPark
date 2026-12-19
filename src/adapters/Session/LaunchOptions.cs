using System.Globalization;

namespace WindPark.Adapters.Session;

/// <summary>
/// Parsed application startup flags controlling optional diagnostic/debug, developer reset,
/// interactive demo-save inspection, and automated WPF screenshot capture modes.
/// </summary>
public sealed record LaunchOptions(
    bool EnableDebugTags,
    bool CleanStart = false,
    bool? DebugUiOverride = null,
    bool DemoMode = false,
    string? DemoSavePath = null,
    bool CaptureScreenshots = false,
    string? ScreenshotManifestPath = null,
    string? DemoSavesDir = null,
    string? ScreenshotOutputDir = null,
    int ScreenshotScale = 1,
    string? ScreenshotOnlyFilter = null,
    bool ListCaptureTargets = false)
{
    public static LaunchOptions Parse(
        IEnumerable<string>? args,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        bool? debugOverride = null;
        bool cleanStart = false;
        bool demoMode = false;
        string? demoSavePath = null;
        bool captureScreenshots = false;
        string? manifestPath = null;
        string? savesDir = null;
        string? outputDir = null;
        int scale = 1;
        string? onlyFilter = null;
        bool listTargets = false;

        if (args is not null)
        {
            var argList = args.ToList();
            for (int i = 0; i < argList.Count; i++)
            {
                string? arg = argList[i];
                if (string.IsNullOrWhiteSpace(arg))
                {
                    continue;
                }

                string? NextValue()
                {
                    if (i + 1 >= argList.Count)
                    {
                        return null;
                    }

                    string? candidate = argList[i + 1];
                    if (string.IsNullOrWhiteSpace(candidate) || candidate.StartsWith('-'))
                    {
                        return null;
                    }

                    i++;
                    return candidate.Trim();
                }

                if (string.Equals(arg, "-debug-ui", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(arg, "--debug-ui", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(arg, "--debug-tags", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(arg, "--debug", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(arg, "-d", StringComparison.OrdinalIgnoreCase))
                {
                    debugOverride = true;
                }
                else if (string.Equals(arg, "-no-debug-ui", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(arg, "--no-debug-ui", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(arg, "--no-debug-tags", StringComparison.OrdinalIgnoreCase))
                {
                    debugOverride = false;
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
                else if (string.Equals(arg, "--demo-mode", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(arg, "-demo-mode", StringComparison.OrdinalIgnoreCase))
                {
                    demoMode = true;
                }
                else if (string.Equals(arg, "--save", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(arg, "-save", StringComparison.OrdinalIgnoreCase))
                {
                    demoSavePath = NextValue();
                }
                else if (string.Equals(arg, "--capture-screenshots", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(arg, "-capture-screenshots", StringComparison.OrdinalIgnoreCase))
                {
                    captureScreenshots = true;
                    demoMode = true;
                }
                else if (string.Equals(arg, "--manifest", StringComparison.OrdinalIgnoreCase))
                {
                    manifestPath = NextValue();
                }
                else if (string.Equals(arg, "--saves-dir", StringComparison.OrdinalIgnoreCase))
                {
                    savesDir = NextValue();
                }
                else if (string.Equals(arg, "--out", StringComparison.OrdinalIgnoreCase))
                {
                    outputDir = NextValue();
                }
                else if (string.Equals(arg, "--only", StringComparison.OrdinalIgnoreCase))
                {
                    onlyFilter = NextValue();
                }
                else if (string.Equals(arg, "--list-targets", StringComparison.OrdinalIgnoreCase))
                {
                    listTargets = true;
                    demoMode = true;
                }
                else if (string.Equals(arg, "--scale", StringComparison.OrdinalIgnoreCase))
                {
                    string? rawScale = NextValue();
                    if (int.TryParse(rawScale, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedScale))
                    {
                        scale = Math.Clamp(parsedScale, 1, 2);
                    }
                }
                else if (string.Equals(arg, "--dpi", StringComparison.OrdinalIgnoreCase))
                {
                    string? rawDpi = NextValue();
                    if (int.TryParse(rawDpi, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedDpi))
                    {
                        scale = parsedDpi >= 144 ? 2 : 1;
                    }
                }
            }
        }

        var envGetter = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        if (debugOverride is null)
        {
            string? envVal = envGetter("WINDPARK_DEBUG_UI");
            if (string.Equals(envVal, "1", StringComparison.OrdinalIgnoreCase)
                || string.Equals(envVal, "true", StringComparison.OrdinalIgnoreCase))
            {
                debugOverride = true;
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

        return new LaunchOptions(
            EnableDebugTags: debugOverride == true,
            CleanStart: cleanStart,
            DebugUiOverride: debugOverride,
            DemoMode: demoMode,
            DemoSavePath: demoSavePath,
            CaptureScreenshots: captureScreenshots,
            ScreenshotManifestPath: manifestPath,
            DemoSavesDir: savesDir,
            ScreenshotOutputDir: outputDir,
            ScreenshotScale: scale,
            ScreenshotOnlyFilter: onlyFilter,
            ListCaptureTargets: listTargets);
    }
}
