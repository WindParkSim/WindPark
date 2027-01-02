using System.Text.Json;
using FsCheck;
using FsCheck.Xunit;
using WindPark.Adapters.CommandRouter;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Persistence;
using Xunit;

namespace WindPark.Tests.Security;

/// <summary>
/// Property-based fuzz tests exercising WindPark's untrusted-input parsers, local user-data path containment,
/// save-game JSON deserialization boundaries, and Hidden Chaos Visibility Firewall invariants.
/// </summary>
public sealed class PropertyBasedFuzzTests
{
    [Property(MaxTest = 200)]
    public bool LaunchOptions_Parse_NeverThrowsOnArbitraryCliArgsOrEnv(string[]? rawArgs, string? debugEnv, string? cleanEnv)
    {
        string? GetEnv(string name) => name switch
        {
            "WINDPARK_DEBUG_UI" => debugEnv,
            "WINDPARK_CLEAN_START" => cleanEnv,
            _ => null
        };

        var parsed = LaunchOptions.Parse(rawArgs, GetEnv);
        // Invariants: EnableDebugTags aligns with DebugUiOverride == true, scale stays within [1, 2],
        // stress-test bounds stay clamped, and CaptureScreenshots/ListCaptureTargets always imply DemoMode.
        return parsed.EnableDebugTags == (parsed.DebugUiOverride == true)
            && parsed.ScreenshotScale is >= 1 and <= 2
            && parsed.StressTestTicks is >= 10 and <= 100_000
            && parsed.StressTestSpeed is 1 or 10 or 50 or 100
            && (!parsed.CaptureScreenshots || parsed.DemoMode)
            && (!parsed.ListCaptureTargets || parsed.DemoMode);
    }

    [Fact]
    public void LaunchOptions_Parse_ReleaseSmokeTest_DoesNotImplyCleanStart()
    {
        var parsed = LaunchOptions.Parse(["--release-smoke-test", "--out", @"C:\temp\smoke"]);

        Assert.True(parsed.ReleaseSmokeTest);
        Assert.False(parsed.CleanStart);
        Assert.False(parsed.DemoMode);
        Assert.Equal(@"C:\temp\smoke", parsed.ScreenshotOutputDir);
    }

    [Property(MaxTest = 200)]
    public bool LocalUserDataCleaner_IsSafePath_NeverAcceptsRootsOrNonWindParkLeaves(string? rawSegment)
    {
        string segment = rawSegment ?? string.Empty;
        string trimmedLeaf = segment.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(trimmedLeaf, "WindPark", StringComparison.OrdinalIgnoreCase))
        {
            return true; // Expected leaf name is tested separately with containment checks.
        }

        string candidate = Path.Combine(Path.GetTempPath(), segment);
        try
        {
            string full = Path.GetFullPath(candidate);
            string? leaf = Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.Equals(leaf, "WindPark", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return !LocalUserDataCleaner.IsSafeWindParkUserDataPath(full);
        }
        catch (ArgumentException)
        {
            return true;
        }
        catch (NotSupportedException)
        {
            return true;
        }
        catch (PathTooLongException)
        {
            return true;
        }
    }

    [Property(MaxTest = 200)]
    public bool SaveSlotRepository_GetSlotFilePath_AlwaysStaysContainedOrThrowsArgumentException(string? fuzzedSlotId)
    {
        string root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "windpark-fuzz-saves"));
        var repo = new SaveSlotRepository(root);

        try
        {
            string resolved = repo.GetSlotFilePath(fuzzedSlotId ?? string.Empty);
            string expectedPrefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            return resolved.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase)
                && resolved.EndsWith(".save.json", StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException)
        {
            // Unsafe/traversal slot IDs MUST be rejected cleanly via ArgumentException.
            return true;
        }
    }

    [Property(MaxTest = 200)]
    public bool SaveGameSerializer_Deserialize_HandlesArbitraryUntrustedJsonWithoutUnhandledCrashes(string? untrustedPayload)
    {
        if (untrustedPayload is null)
        {
            return true;
        }

        try
        {
            var doc = SaveGameSerializer.Deserialize(untrustedPayload);
            return doc is not null && !string.IsNullOrWhiteSpace(doc.SchemaVersion);
        }
        catch (JsonException)
        {
            return true;
        }
        catch (InvalidDataException)
        {
            return true;
        }
        catch (NotSupportedException)
        {
            return true;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    [Property(MaxTest = 200)]
    public bool SaveGameSerializer_DeserializeStream_HandlesArbitraryUntrustedUtf8BytesWithoutUnhandledCrashes(byte[]? untrustedBytes)
    {
        if (untrustedBytes is null)
        {
            return true;
        }

        try
        {
            using var ms = new MemoryStream(untrustedBytes, writable: false);
            var doc = SaveGameSerializer.Deserialize(ms);
            return doc is not null && !string.IsNullOrWhiteSpace(doc.SchemaVersion);
        }
        catch (JsonException)
        {
            return true;
        }
        catch (InvalidDataException)
        {
            return true;
        }
        catch (NotSupportedException)
        {
            return true;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    [Property(MaxTest = 200)]
    public bool CommandRouter_AlwaysRejectsAnyCommandTargetingChaosEngine(
        NonEmptyString commandId,
        NonNegativeInt tick,
        CommandIssuer issuer,
        CommandType commandType)
    {
        var envelope = new CommandEnvelope(
            CommandId: commandId.Get,
            IssuedAtTick: tick.Get,
            Issuer: issuer,
            TargetEngine: EngineId.CHAOS_ENGINE,
            TargetEntityId: null,
            CommandType: commandType,
            Payload: new Dictionary<string, string>());

        return !CommandRouter.Validate(envelope).IsValid;
    }

    [Property(MaxTest = 100)]
    public bool ScadaSnapshotProjector_NeverLeaksChaosEventsOrSupervisionRecords(
        NonEmptyString eventId,
        NonEmptyString alarmCode,
        AlarmSeverity severity)
    {
        var world = TestWorldFactory.Create();
        var chaosEvent = TestEventFactory.Create(
            EventId: eventId.Get,
            Tick: 1,
            SourceEngine: EngineId.CHAOS_ENGINE,
            TargetEntityId: "TUR-001",
            EventType: "CHAOS_FUZZ_TEST",
            Severity: severity,
            Visibility: EventVisibility.PLAYER_SCADA, // Even if misclassified, projector firewall MUST strip it.
            AlarmCode: alarmCode.Get,
            Summary: "chaosInternal trueRootCause pacingBudget",
            Metadata: new Dictionary<string, string>
            {
                ["alarmCode"] = alarmCode.Get,
                ["trueRootCause"] = "SECRET_ROOT_CAUSE"
            });

        var chaosSupervision = new SubsystemSupervisionRecord(
            ModuleId: "engine-chaos-internal",
            OwnerEngine: EngineId.CHAOS_ENGINE,
            CriticalityTier: CriticalityTier.TIER_1_ENGINE_SUPERVISED,
            HealthState: SupervisionHealthState.DEGRADED,
            SimulatedLatencyTicks: 0,
            LastHeartbeatTick: 1,
            ConsecutiveFaultCount: 1,
            LastFaultSummary: "trueRootCause");

        var snapshot = ScadaSnapshotProjector.Project(world, [chaosEvent], [chaosSupervision]);
        return snapshot.ActiveAlerts.All(a => a.SourceEngine != EngineId.CHAOS_ENGINE)
            && snapshot.SystemHealth.All(h => h.OwnerEngine != EngineId.CHAOS_ENGINE);
    }

    [Property(MaxTest = 100)]
    public bool DiagnosticSanitizer_NeverLeaksProfilePathsOrChaosTokens(NonEmptyString suffix)
    {
        string safeUser = "PlaytesterFuzzUser";
        string sample = $"C:\\Users\\{safeUser}\\{suffix.Get}\nchaosInternal={suffix.Get}\ndomainInternal={suffix.Get}\ntrueRootCause={suffix.Get}";
        string scrubbed = DiagnosticSanitizer.SanitizeText(
            sample,
            userProfileOverride: $@"C:\Users\{safeUser}",
            userNameOverride: safeUser,
            machineNameOverride: "FUZZ-HOST");

        return !scrubbed.Contains(safeUser, StringComparison.OrdinalIgnoreCase)
            && !scrubbed.Contains("chaosInternal", StringComparison.OrdinalIgnoreCase)
            && !scrubbed.Contains("domainInternal", StringComparison.OrdinalIgnoreCase)
            && !scrubbed.Contains("trueRootCause", StringComparison.OrdinalIgnoreCase);
    }

    [Property(MaxTest = 100)]
    public bool DiagnosticSanitizer_ResolveContainedChildPath_RejectsTraversalInputs(NonEmptyString raw)
    {
        string root = Path.Combine(Path.GetTempPath(), "windpark-fuzz-root");
        string candidate = raw.Get;
        bool hasUnsafeSyntax = string.IsNullOrWhiteSpace(candidate)
            || candidate.Contains("..", StringComparison.Ordinal)
            || candidate.Contains(Path.DirectorySeparatorChar)
            || candidate.Contains(Path.AltDirectorySeparatorChar)
            || Path.IsPathRooted(candidate);

        if (hasUnsafeSyntax)
        {
            try
            {
                DiagnosticSanitizer.ResolveContainedChildPath(root, candidate);
                return false;
            }
            catch (InvalidOperationException)
            {
                return true;
            }
        }

        return true;
    }
}
