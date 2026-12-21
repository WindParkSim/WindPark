using System.IO.Compression;
using System.Text;
using WindPark.Persistence;
using Xunit;

namespace WindPark.Tests.Persistence;

public sealed class DiagnosticBundlerTests
{
    [Fact]
    public void DiagnosticSanitizer_ScrubsProfilePathsUsernamesHostsAndChaosFields()
    {
        const string sample =
            "Loaded C:\\Users\\JaneDoe\\AppData\\Local\\WindPark\\saves\\slot-1.json\n" +
            "Also D:/Users/AnotherPerson/Desktop/test.txt for JaneDoe on WORKSTATION-99\n" +
            "chaosInternalState: {\"trueRootCause\": \"RAIN_SEAL_LEAK\"}\n" +
            "Normal SCADA line: TUR-001 active power 2.8 MW";

        string scrubbed = DiagnosticSanitizer.SanitizeText(
            sample,
            userProfileOverride: @"C:\Users\JaneDoe",
            userNameOverride: "JaneDoe",
            machineNameOverride: "WORKSTATION-99");

        Assert.DoesNotContain("JaneDoe", scrubbed, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("AnotherPerson", scrubbed, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("WORKSTATION-99", scrubbed, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("chaosInternal", scrubbed, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("trueRootCause", scrubbed, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("%USERPROFILE%", scrubbed, StringComparison.Ordinal);
        Assert.Contains("<USER>", scrubbed, StringComparison.Ordinal);
        Assert.Contains("<HOST>", scrubbed, StringComparison.Ordinal);
        Assert.Contains("[REDACTED-INTERNAL]", scrubbed, StringComparison.Ordinal);
        Assert.Contains("TUR-001 active power 2.8 MW", scrubbed, StringComparison.Ordinal);
    }

    [Fact]
    public void DiagnosticLogger_EnforcesBoundedRollingFileLimitAndSanitizesCrashReports()
    {
        string tempRoot = CreateTempWindParkRoot();
        try
        {
            string logsDir = Path.Combine(tempRoot, "logs");
            var logger = new DiagnosticLogger(
                logsDir,
                maxRollingFiles: 3,
                maxFileBytes: 4096,
                maxCrashFiles: 2,
                userProfileOverride: @"C:\Users\PlaytesterAlpha",
                userNameOverride: "PlaytesterAlpha",
                machineNameOverride: "PLAYTEST-PC");

            // Write enough lines to force multiple rotations beyond maxRollingFiles (3).
            string filler = new('X', 350);
            for (int i = 0; i < 60; i++)
            {
                logger.LogInfo("SIM", $"Entry {i:D2} path=C:\\Users\\PlaytesterAlpha\\file.txt pacingBudget=999 {filler}");
            }

            var sessionLogs = Directory.GetFiles(logsDir, "windpark-session*.log");
            Assert.InRange(sessionLogs.Length, 1, 3);

            foreach (string file in sessionLogs)
            {
                string content = File.ReadAllText(file, Encoding.UTF8);
                Assert.DoesNotContain("PlaytesterAlpha", content, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("pacingBudget", content, StringComparison.OrdinalIgnoreCase);
            }

            // Write 3 crash reports and verify pruning keeps at most 2.
            string? lastCrash = null;
            for (int c = 0; c < 3; c++)
            {
                Thread.Sleep(15);
                lastCrash = logger.WriteCrashReport(
                    "UnitTest",
                    new InvalidOperationException(@"Failed opening C:\Users\PlaytesterAlpha\secret.dat on PLAYTEST-PC"),
                    new DiagnosticSessionMetadata("0.6.3-test", "texas-high-plains", "Texas High Plains", 424242, 120, "slot-1", "1920x1080"));
            }

            Assert.NotNull(lastCrash);
            var crashFiles = Directory.GetFiles(logsDir, "crash-*.log");
            Assert.Equal(2, crashFiles.Length);

            string crashContent = File.ReadAllText(lastCrash!, Encoding.UTF8);
            Assert.DoesNotContain("PlaytesterAlpha", crashContent, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("PLAYTEST-PC", crashContent, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("%USERPROFILE%", crashContent, StringComparison.Ordinal);
            Assert.Contains(DiagnosticSanitizer.IssuesUrl, crashContent, StringComparison.Ordinal);
            Assert.Contains(DiagnosticSanitizer.MaintainersEmail, crashContent, StringComparison.Ordinal);
        }
        finally
        {
            CleanupTempDir(tempRoot);
        }
    }

    [Fact]
    public void DiagnosticBundleExporter_CreatesSanitizedZip_WithOptInSaveSlotAndPathContainment()
    {
        string tempRoot = CreateTempWindParkRoot();
        try
        {
            string logsDir = Path.Combine(tempRoot, "logs");
            string savesDir = Path.Combine(tempRoot, "saves");
            Directory.CreateDirectory(logsDir);
            Directory.CreateDirectory(savesDir);

            File.WriteAllText(
                Path.Combine(logsDir, "windpark-session.log"),
                "2026-12-21T00:00:00Z [INFO] [STARTUP] Started from C:\\Users\\TesterBob\\WindPark on BOB-LAPTOP\n" +
                "2026-12-21T00:00:01Z [DEBUG] [HIDDEN] trueRootCause=SECRET\n");
            File.WriteAllText(
                Path.Combine(tempRoot, "user-settings.json"),
                "{\"audio\":{\"customPackPath\":\"C:\\\\Users\\\\TesterBob\\\\audio\"}}");
            File.WriteAllText(
                Path.Combine(savesDir, "slot-1.json"),
                "{\"saveId\":\"slot-1\",\"mapId\":\"texas-high-plains\"}");

            var meta = new DiagnosticSessionMetadata(
                AppVersion: "0.6.3-playtest",
                ActiveMapId: "texas-high-plains",
                ActiveMapTitle: "Texas High Plains",
                MasterSeed: 123456,
                CurrentTick: 480,
                ActiveSaveSlotId: "slot-1",
                DisplaySummary: "1920x1080 logical px");

            // 1. Default export excludes active save slot.
            var withoutSave = DiagnosticBundleExporter.ExportBundle(new DiagnosticBundleOptions(
                UserDataRoot: tempRoot,
                SessionMetadata: meta,
                IncludeActiveSaveSlot: false,
                UserProfileOverride: @"C:\Users\TesterBob",
                UserNameOverride: "TesterBob",
                MachineNameOverride: "BOB-LAPTOP"));

            Assert.True(withoutSave.Succeeded, withoutSave.ErrorMessage);
            Assert.NotNull(withoutSave.ZipFilePath);
            Assert.True(File.Exists(withoutSave.ZipFilePath));
            Assert.Contains(DiagnosticSanitizer.IssuesUrl, withoutSave.SummaryMessage, StringComparison.Ordinal);
            Assert.Contains(DiagnosticSanitizer.MaintainersEmail, withoutSave.SummaryMessage, StringComparison.Ordinal);

            using (var zip = ZipFile.OpenRead(withoutSave.ZipFilePath!))
            {
                var names = zip.Entries.Select(e => e.FullName.Replace('\\', '/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
                Assert.Contains("README-DIAGNOSTICS.txt", names);
                Assert.Contains("system-info.json", names);
                Assert.Contains("user-settings.json", names);
                Assert.Contains("logs/windpark-session.log", names);
                Assert.DoesNotContain("saves/slot-1.json", names);

                string logText = ReadEntry(zip, "logs/windpark-session.log");
                Assert.DoesNotContain("TesterBob", logText, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("BOB-LAPTOP", logText, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("trueRootCause", logText, StringComparison.OrdinalIgnoreCase);

                string readmeText = ReadEntry(zip, "README-DIAGNOSTICS.txt");
                Assert.Contains(DiagnosticSanitizer.IssuesUrl, readmeText, StringComparison.Ordinal);
                Assert.Contains(DiagnosticSanitizer.MaintainersEmail, readmeText, StringComparison.Ordinal);
            }

            // 2. Opt-in export includes active save slot.
            var withSave = DiagnosticBundleExporter.ExportBundle(new DiagnosticBundleOptions(
                UserDataRoot: tempRoot,
                SessionMetadata: meta,
                IncludeActiveSaveSlot: true,
                UserProfileOverride: @"C:\Users\TesterBob",
                UserNameOverride: "TesterBob",
                MachineNameOverride: "BOB-LAPTOP"));

            Assert.True(withSave.Succeeded, withSave.ErrorMessage);
            using (var zip = ZipFile.OpenRead(withSave.ZipFilePath!))
            {
                var names = zip.Entries.Select(e => e.FullName.Replace('\\', '/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
                Assert.Contains("saves/slot-1.json", names);
            }

            // 3. Unsafe non-WindPark user data root is rejected.
            var rejected = DiagnosticBundleExporter.ExportBundle(new DiagnosticBundleOptions(
                UserDataRoot: Path.GetTempPath(),
                SessionMetadata: meta));
            Assert.False(rejected.Succeeded);
        }
        finally
        {
            CleanupTempDir(tempRoot);
        }
    }

    [Fact]
    public void DiagnosticSanitizer_RejectsTraversalChildPaths()
    {
        string tempRoot = CreateTempWindParkRoot();
        try
        {
            Assert.Throws<InvalidOperationException>(() => DiagnosticSanitizer.ResolveContainedChildPath(tempRoot, "..\\escape"));
            Assert.Throws<InvalidOperationException>(() => DiagnosticSanitizer.ResolveContainedChildPath(tempRoot, "sub/nested"));
            Assert.Throws<InvalidOperationException>(() => DiagnosticSanitizer.ResolveContainedChildPath(tempRoot, Path.Combine(tempRoot, "abs")));
            Assert.False(DiagnosticSanitizer.IsPathContainedWithin(tempRoot, Path.GetFullPath(Path.Combine(tempRoot, "..", "outside.txt"))));
        }
        finally
        {
            CleanupTempDir(tempRoot);
        }
    }

    private static string ReadEntry(ZipArchive zip, string entryName)
    {
        var entry = zip.Entries.First(e => string.Equals(e.FullName.Replace('\\', '/'), entryName, StringComparison.OrdinalIgnoreCase));
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static string CreateTempWindParkRoot()
    {
        string parent = Path.Combine(Path.GetTempPath(), $"wp-diag-test-{Guid.NewGuid():N}");
        string root = Path.Combine(parent, "WindPark");
        Directory.CreateDirectory(root);
        return root;
    }

    private static void CleanupTempDir(string windParkRoot)
    {
        string? parent = Directory.GetParent(windParkRoot)?.FullName;
        if (!string.IsNullOrWhiteSpace(parent) && Directory.Exists(parent))
        {
            Directory.Delete(parent, recursive: true);
        }
    }
}
