using WindPark.Persistence;
using Xunit;

namespace WindPark.Tests;

public sealed class LocalUserDataCleanerTests
{
    [Fact]
    public void Purge_WipesAllPlayerFilesAndSubdirectories_AndRecreatesCleanRoot()
    {
        string tempParent = Path.Combine(Path.GetTempPath(), $"wp-clean-test-{Guid.NewGuid():N}");
        string targetRoot = Path.Combine(tempParent, "WindPark");
        try
        {
            Directory.CreateDirectory(Path.Combine(targetRoot, "saves"));
            Directory.CreateDirectory(Path.Combine(targetRoot, "audio"));
            Directory.CreateDirectory(Path.Combine(targetRoot, "audio-cache"));
            File.WriteAllText(Path.Combine(targetRoot, "saves", "slot-1.json"), "{}");
            File.WriteAllText(Path.Combine(targetRoot, "feathering-profiles.json"), "[]");
            File.WriteAllText(Path.Combine(targetRoot, "user-settings.json"), "{}");
            File.WriteAllText(Path.Combine(targetRoot, "audio", "custom.wav"), "RIFF");
            File.WriteAllText(Path.Combine(targetRoot, "audio-cache", "beep.wav"), "RIFF");

            var result = LocalUserDataCleaner.Purge(targetRoot);

            Assert.True(result.Succeeded);
            Assert.Empty(result.SkippedWarnings);
            Assert.True(result.DeletedFiles >= 5);
            Assert.True(result.DeletedDirectories >= 3);
            Assert.True(Directory.Exists(targetRoot));
            Assert.Empty(Directory.EnumerateFileSystemEntries(targetRoot));
        }
        finally
        {
            if (Directory.Exists(tempParent))
            {
                Directory.Delete(tempParent, recursive: true);
            }
        }
    }

    [Fact]
    public void Purge_SucceedsGracefullyWhenDirectoryDoesNotExistYet()
    {
        string tempParent = Path.Combine(Path.GetTempPath(), $"wp-clean-missing-{Guid.NewGuid():N}");
        string targetRoot = Path.Combine(tempParent, "WindPark");
        try
        {
            var result = LocalUserDataCleaner.Purge(targetRoot);
            Assert.True(result.Succeeded);
            Assert.Equal(0, result.DeletedFiles);
            Assert.Equal(0, result.DeletedDirectories);
            Assert.True(Directory.Exists(targetRoot));
        }
        finally
        {
            if (Directory.Exists(tempParent))
            {
                Directory.Delete(tempParent, recursive: true);
            }
        }
    }

    [Fact]
    public void Purge_RefusesUnsafeNonWindParkOrRepositoryRootPaths()
    {
        string tempOther = Path.Combine(Path.GetTempPath(), $"wp-not-windpark-{Guid.NewGuid():N}");
        string fakeRepoParent = Path.Combine(Path.GetTempPath(), $"wp-repo-guard-{Guid.NewGuid():N}");
        string fakeRepoRoot = Path.Combine(fakeRepoParent, "WindPark");
        try
        {
            Directory.CreateDirectory(tempOther);
            File.WriteAllText(Path.Combine(tempOther, "keep.txt"), "safe");

            var nonWpResult = LocalUserDataCleaner.Purge(tempOther);
            Assert.False(nonWpResult.Succeeded);
            Assert.True(File.Exists(Path.Combine(tempOther, "keep.txt")));

            Directory.CreateDirectory(fakeRepoRoot);
            File.WriteAllText(Path.Combine(fakeRepoRoot, "WindPark.sln"), "sln");
            var repoResult = LocalUserDataCleaner.Purge(fakeRepoRoot);
            Assert.False(repoResult.Succeeded);
            Assert.True(File.Exists(Path.Combine(fakeRepoRoot, "WindPark.sln")));
        }
        finally
        {
            if (Directory.Exists(tempOther)) Directory.Delete(tempOther, recursive: true);
            if (Directory.Exists(fakeRepoParent)) Directory.Delete(fakeRepoParent, recursive: true);
        }
    }
}
