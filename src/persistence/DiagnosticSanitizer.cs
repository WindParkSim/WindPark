using System.Text.RegularExpressions;

namespace WindPark.Persistence;

/// <summary>
/// Offline PII, local-path, and Chaos-firewall sanitizer for playtester logs,
/// crash dumps, and exported diagnostic bundles (BL-091).
/// Strictly local with zero network calls.
/// </summary>
public static partial class DiagnosticSanitizer
{
    public const string IssuesUrl = "https://github.com/WindParkSim/WindPark/issues";
    public const string MaintainersEmail = "maintainers@windparksim.com";

    private static readonly string[] ForbiddenChaosTokens =
    [
        "chaosInternal",
        "domainInternal",
        "trueRootCause",
        "pacingBudget",
        "causalGraphId"
    ];

    [GeneratedRegex(@"[A-Za-z]:\\Users\\[^\\/:*?""<>|\r\n]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WindowsUserProfileBackslashRegex();

    [GeneratedRegex(@"[A-Za-z]:/Users/[^/:*?""<>|\r\n]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WindowsUserProfileSlashRegex();

    public static string SanitizeText(
        string? input,
        string? userProfileOverride = null,
        string? userNameOverride = null,
        string? machineNameOverride = null)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        string text = input;

        string userProfile = userProfileOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            string normalizedBackslash = userProfile.TrimEnd('\\', '/');
            string normalizedSlash = normalizedBackslash.Replace('\\', '/');
            text = text.Replace(normalizedBackslash, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
            text = text.Replace(normalizedSlash, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        }

        // Scrub any other C:\Users\<name> or D:/Users/<name> style local profile paths.
        text = WindowsUserProfileBackslashRegex().Replace(text, "%USERPROFILE%");
        text = WindowsUserProfileSlashRegex().Replace(text, "%USERPROFILE%");

        string userName = userNameOverride ?? Environment.UserName;
        if (!string.IsNullOrWhiteSpace(userName) && userName.Length >= 2)
        {
            text = ReplaceIdentifierToken(text, userName, "<USER>");
        }

        string machineName = machineNameOverride ?? Environment.MachineName;
        if (!string.IsNullOrWhiteSpace(machineName) && machineName.Length >= 2)
        {
            text = ReplaceIdentifierToken(text, machineName, "<HOST>");
        }

        return RedactForbiddenChaosLines(text);
    }

    public static bool ContainsForbiddenChaosToken(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        foreach (string token in ForbiddenChaosTokens)
        {
            if (text.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static string RedactForbiddenChaosLines(string text)
    {
        if (!ContainsForbiddenChaosToken(text))
        {
            return text;
        }

        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (ContainsForbiddenChaosToken(lines[i]))
            {
                lines[i] = lines[i].EndsWith('\r') ? "[REDACTED-INTERNAL]\r" : "[REDACTED-INTERNAL]";
            }
        }

        return string.Join('\n', lines);
    }

    /// <summary>
    /// Verifies that <paramref name="candidatePath"/> resolves strictly inside <paramref name="rootDirectory"/>
    /// (preventing path traversal via <c>..</c> or rooted overrides).
    /// </summary>
    public static bool IsPathContainedWithin(string rootDirectory, string candidatePath)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory) || string.IsNullOrWhiteSpace(candidatePath))
        {
            return false;
        }

        try
        {
            string fullRoot = Path.GetFullPath(rootDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string fullCandidate = Path.GetFullPath(candidatePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            if (string.Equals(fullRoot, fullCandidate, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            string prefix = fullRoot + Path.DirectorySeparatorChar;
            return fullCandidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Resolves a single-segment child folder or filename under <paramref name="rootDirectory"/>,
    /// throwing <see cref="InvalidOperationException"/> if traversal or containment checks fail.
    /// </summary>
    public static string ResolveContainedChildPath(string rootDirectory, string childName)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory))
        {
            throw new InvalidOperationException("Root directory must not be empty.");
        }

        if (string.IsNullOrWhiteSpace(childName)
            || childName.Contains("..", StringComparison.Ordinal)
            || childName.Contains(Path.DirectorySeparatorChar)
            || childName.Contains(Path.AltDirectorySeparatorChar)
            || Path.IsPathRooted(childName))
        {
            throw new InvalidOperationException($"Rejected unsafe child path segment '{childName}'.");
        }

        string fullRoot = Path.GetFullPath(rootDirectory);
        string candidate = Path.GetFullPath(Path.Combine(fullRoot, childName));
        if (!IsPathContainedWithin(fullRoot, candidate))
        {
            throw new InvalidOperationException($"Path '{candidate}' escapes root '{fullRoot}'.");
        }

        return candidate;
    }

    private static string ReplaceIdentifierToken(string text, string identifier, string replacement)
    {
        string escaped = Regex.Escape(identifier);
        return Regex.Replace(
            text,
            $@"(?<![A-Za-z0-9_]){escaped}(?![A-Za-z0-9_])",
            replacement,
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}
