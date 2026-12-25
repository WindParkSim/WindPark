using System.Globalization;
using WindPark.Persistence;

namespace WindPark.Adapters.Session;

/// <summary>
/// Parsed application startup flags controlling optional diagnostic/debug, developer reset,
/// interactive demo-save inspection, reproducible save-slot profiling, and automated WPF screenshot capture modes.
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
    bool ListCaptureTargets = false,
    bool StressTestMode = false,
    int StressTestTicks = 1440,
    ulong? StressTestSeed = null,
    int StressTestSpeed = 100,
    bool StressTestOpenMimic = false,
    int? FixedScreenWidth = null,
    int? FixedScreenHeight = null,
    bool StartMuted = false,
    string? LoadSlotId = null,
    int? RequestedSpeed = null,
    bool ReleaseSmokeTest = false,
    string StressTestProfile = "phased",
    int StressTestDurationSeconds = 30,
    int StressTestWarmupSeconds = 5)
{
    public bool HasFixedScreenSize => FixedScreenWidth.HasValue && FixedScreenHeight.HasValue;
    public bool HasLoadSlot => !string.IsNullOrWhiteSpace(LoadSlotId);
    public bool IsPhasedStressProfile => !string.Equals(StressTestProfile, "steady", StringComparison.OrdinalIgnoreCase);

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
        bool stressTestMode = false;
        int stressTicks = 1440;
        ulong? stressSeed = null;
        int stressSpeed = 100;
        bool stressOpenMimic = false;
        int? fixedScreenWidth = null;
        int? fixedScreenHeight = null;
        bool? startMutedOverride = null;
        string? loadSlotId = null;
        int? requestedSpeed = null;
        bool releaseSmokeTest = false;
        string stressProfile = "phased";
        int stressDurationSeconds = 30;
        int stressWarmupSeconds = 5;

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
                    || string.Equals(arg, "-clean-start", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(arg, "--start-clean", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(arg, "-start-clean", StringComparison.OrdinalIgnoreCase))
                {
                    cleanStart = true;
                }
                else if (string.Equals(arg, "--no-clean-start", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(arg, "-no-clean-start", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(arg, "--no-start-clean", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(arg, "-no-start-clean", StringComparison.OrdinalIgnoreCase))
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
                else if (string.Equals(arg, "--stress-test", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(arg, "-stress-test", StringComparison.OrdinalIgnoreCase))
                {
                    stressTestMode = true;
                }
                else if (string.Equals(arg, "--stress-mimic", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(arg, "-stress-mimic", StringComparison.OrdinalIgnoreCase))
                {
                    stressOpenMimic = true;
                }
                else if (arg.StartsWith("--stress-profile=", StringComparison.OrdinalIgnoreCase)
                    || arg.StartsWith("-stress-profile=", StringComparison.OrdinalIgnoreCase))
                {
                    int eqIdx = arg.IndexOf('=');
                    string rawProfile = eqIdx >= 0 ? arg[(eqIdx + 1)..] : string.Empty;
                    stressProfile = NormalizeStressProfile(rawProfile);
                }
                else if (string.Equals(arg, "--stress-profile", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(arg, "-stress-profile", StringComparison.OrdinalIgnoreCase))
                {
                    stressProfile = NormalizeStressProfile(NextValue());
                }
                else if (arg.StartsWith("--stress-duration=", StringComparison.OrdinalIgnoreCase)
                    || arg.StartsWith("-stress-duration=", StringComparison.OrdinalIgnoreCase))
                {
                    int eqIdx = arg.IndexOf('=');
                    string rawDur = eqIdx >= 0 ? arg[(eqIdx + 1)..] : string.Empty;
                    if (int.TryParse(rawDur, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedDur))
                    {
                        stressDurationSeconds = Math.Clamp(parsedDur, 10, 3600);
                    }
                }
                else if (string.Equals(arg, "--stress-duration", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(arg, "-stress-duration", StringComparison.OrdinalIgnoreCase))
                {
                    string? rawDur = NextValue();
                    if (int.TryParse(rawDur, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedDur))
                    {
                        stressDurationSeconds = Math.Clamp(parsedDur, 10, 3600);
                    }
                }
                else if (arg.StartsWith("--stress-warmup=", StringComparison.OrdinalIgnoreCase)
                    || arg.StartsWith("-stress-warmup=", StringComparison.OrdinalIgnoreCase))
                {
                    int eqIdx = arg.IndexOf('=');
                    string rawWarm = eqIdx >= 0 ? arg[(eqIdx + 1)..] : string.Empty;
                    if (int.TryParse(rawWarm, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedWarm))
                    {
                        stressWarmupSeconds = Math.Clamp(parsedWarm, 0, 120);
                    }
                }
                else if (string.Equals(arg, "--stress-warmup", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(arg, "-stress-warmup", StringComparison.OrdinalIgnoreCase))
                {
                    string? rawWarm = NextValue();
                    if (int.TryParse(rawWarm, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedWarm))
                    {
                        stressWarmupSeconds = Math.Clamp(parsedWarm, 0, 120);
                    }
                }
                else if (string.Equals(arg, "--ticks", StringComparison.OrdinalIgnoreCase))
                {
                    string? rawTicks = NextValue();
                    if (int.TryParse(rawTicks, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedTicks))
                    {
                        stressTicks = Math.Clamp(parsedTicks, 10, 100_000);
                    }
                }
                else if (string.Equals(arg, "--seed", StringComparison.OrdinalIgnoreCase))
                {
                    string? rawSeed = NextValue();
                    if (ulong.TryParse(rawSeed, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong parsedSeed))
                    {
                        stressSeed = parsedSeed;
                    }
                }
                else if (arg.StartsWith("--speed=", StringComparison.OrdinalIgnoreCase)
                    || arg.StartsWith("-speed=", StringComparison.OrdinalIgnoreCase))
                {
                    int eqIdx = arg.IndexOf('=');
                    string rawSpeed = eqIdx >= 0 ? arg[(eqIdx + 1)..] : string.Empty;
                    if (int.TryParse(rawSpeed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedSpeed))
                    {
                        stressSpeed = ClampSpeedMultiplier(parsedSpeed);
                        requestedSpeed = stressSpeed;
                    }
                }
                else if (string.Equals(arg, "--speed", StringComparison.OrdinalIgnoreCase))
                {
                    string? rawSpeed = NextValue();
                    if (int.TryParse(rawSpeed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedSpeed))
                    {
                        stressSpeed = ClampSpeedMultiplier(parsedSpeed);
                        requestedSpeed = stressSpeed;
                    }
                }
                else if (arg.StartsWith("--load-slot=", StringComparison.OrdinalIgnoreCase)
                    || arg.StartsWith("-load-slot=", StringComparison.OrdinalIgnoreCase))
                {
                    int eqIdx = arg.IndexOf('=');
                    string rawSlot = eqIdx >= 0 ? arg[(eqIdx + 1)..] : string.Empty;
                    if (TryParseSafeSlotId(rawSlot, out string safeSlot))
                    {
                        loadSlotId = safeSlot;
                    }
                }
                else if (string.Equals(arg, "--load-slot", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(arg, "-load-slot", StringComparison.OrdinalIgnoreCase))
                {
                    string? rawSlot = NextValue();
                    if (TryParseSafeSlotId(rawSlot, out string safeSlot))
                    {
                        loadSlotId = safeSlot;
                    }
                }
                else if (arg.StartsWith("--fixed-screen-size=", StringComparison.OrdinalIgnoreCase)
                    || arg.StartsWith("-fixed-screen-size=", StringComparison.OrdinalIgnoreCase))
                {
                    int eqIdx = arg.IndexOf('=');
                    string rawSize = eqIdx >= 0 ? arg[(eqIdx + 1)..] : string.Empty;
                    if (TryParseWidthByHeight(rawSize, out int parsedW, out int parsedH))
                    {
                        fixedScreenWidth = parsedW;
                        fixedScreenHeight = parsedH;
                    }
                }
                else if (string.Equals(arg, "--fixed-screen-size", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(arg, "-fixed-screen-size", StringComparison.OrdinalIgnoreCase))
                {
                    string? rawSize = NextValue();
                    if (TryParseWidthByHeight(rawSize, out int parsedW, out int parsedH))
                    {
                        fixedScreenWidth = parsedW;
                        fixedScreenHeight = parsedH;
                    }
                }
                else if (string.Equals(arg, "--start-muted", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(arg, "-start-muted", StringComparison.OrdinalIgnoreCase))
                {
                    startMutedOverride = true;
                }
                else if (string.Equals(arg, "--no-start-muted", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(arg, "-no-start-muted", StringComparison.OrdinalIgnoreCase))
                {
                    startMutedOverride = false;
                }
                else if (string.Equals(arg, "--release-smoke-test", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(arg, "-release-smoke-test", StringComparison.OrdinalIgnoreCase))
                {
                    releaseSmokeTest = true;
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

        if (startMutedOverride is null)
        {
            string? mutedEnv = envGetter("WINDPARK_START_MUTED");
            if (string.Equals(mutedEnv, "1", StringComparison.OrdinalIgnoreCase)
                || string.Equals(mutedEnv, "true", StringComparison.OrdinalIgnoreCase))
            {
                startMutedOverride = true;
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
            ListCaptureTargets: listTargets,
            StressTestMode: stressTestMode,
            StressTestTicks: stressTicks,
            StressTestSeed: stressSeed,
            StressTestSpeed: stressSpeed,
            StressTestOpenMimic: stressOpenMimic,
            FixedScreenWidth: fixedScreenWidth,
            FixedScreenHeight: fixedScreenHeight,
            StartMuted: startMutedOverride == true,
            LoadSlotId: loadSlotId,
            RequestedSpeed: requestedSpeed,
            ReleaseSmokeTest: releaseSmokeTest,
            StressTestProfile: stressProfile,
            StressTestDurationSeconds: stressDurationSeconds,
            StressTestWarmupSeconds: stressWarmupSeconds);
    }

    private static string NormalizeStressProfile(string? raw) =>
        string.Equals(raw?.Trim(), "steady", StringComparison.OrdinalIgnoreCase)
            ? "steady"
            : "phased";

    private static int ClampSpeedMultiplier(int parsedSpeed) => parsedSpeed switch
    {
        <= 1 => 1,
        <= 10 => 10,
        <= 50 => 50,
        _ => 100
    };

    /// <summary>
    /// Sanitizes a developer <c>--load-slot</c> identifier through <see cref="SaveSlotRepository.NormalizeSlotId"/>
    /// and rejects path-traversal segments, separators, or invalid characters.
    /// </summary>
    public static bool TryParseSafeSlotId(string? raw, out string normalizedSlotId)
    {
        normalizedSlotId = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string normalized = SaveSlotRepository.NormalizeSlotId(raw);
        if (!SaveSlotRepository.IsSafeSlotId(normalized))
        {
            return false;
        }

        normalizedSlotId = normalized;
        return true;
    }

    /// <summary>
    /// Parses standard Width x Height notation (e.g. "1600x900" or "1920X1080").
    /// Rejects non-positive or malformed dimensions cleanly.
    /// </summary>
    public static bool TryParseWidthByHeight(string? raw, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string trimmed = raw.Trim();
        int sepIdx = trimmed.IndexOfAny(['x', 'X']);
        if (sepIdx <= 0 || sepIdx >= trimmed.Length - 1)
        {
            return false;
        }

        // Reject multiple separators such as "1920x1080x60".
        if (trimmed.IndexOfAny(['x', 'X'], sepIdx + 1) >= 0)
        {
            return false;
        }

        string rawW = trimmed[..sepIdx].Trim();
        string rawH = trimmed[(sepIdx + 1)..].Trim();
        if (!int.TryParse(rawW, NumberStyles.Integer, CultureInfo.InvariantCulture, out int w)
            || !int.TryParse(rawH, NumberStyles.Integer, CultureInfo.InvariantCulture, out int h)
            || w <= 0
            || h <= 0)
        {
            return false;
        }

        width = w;
        height = h;
        return true;
    }
}
