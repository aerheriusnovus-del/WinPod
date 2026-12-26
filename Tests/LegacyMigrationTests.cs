using AirToss.Core;
using Xunit;

namespace AirToss.Tests;

public sealed class LegacyMigrationTests : IDisposable
{
    readonly string tempRoot = Path.Combine(Path.GetTempPath(), "airtoss-migration-test-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
        catch
        {
        }
    }

    [Fact]
    public void MigrateFromWinPod_CopiesUserDataAndDpapiCredentialsWithoutOverwriting()
    {
        var legacyRoot = Path.Combine(tempRoot, "WinPod");
        var targetRoot = Path.Combine(tempRoot, "AirToss");
        Directory.CreateDirectory(legacyRoot);
        Directory.CreateDirectory(targetRoot);

        File.WriteAllText(Path.Combine(legacyRoot, "config.json"), """{"master_volume":42}""");
        File.WriteAllText(Path.Combine(legacyRoot, "appearance.json"), """{"Mode":"dark"}""");
        File.WriteAllText(Path.Combine(legacyRoot, "audio-studio.json"), """{"rules":[]}""");
        File.WriteAllText(Path.Combine(legacyRoot, "window.json"), """{"w":1}""");
        File.WriteAllText(Path.Combine(legacyRoot, "window-wide.json"), """{"w":2}""");

        // Pre-existing AirToss config must NOT be overwritten.
        File.WriteAllText(Path.Combine(targetRoot, "config.json"), """{"master_volume":88}""");

        var legacyCredDir = Path.Combine(legacyRoot, "engine-profile", "WinPod", "native-credentials");
        Directory.CreateDirectory(legacyCredDir);
        File.WriteAllBytes(Path.Combine(legacyCredDir, "abc.dpapi"), [1, 2, 3, 4]);

        var airFlashCredDir = Path.Combine(legacyRoot, "engine-profile", "AirFlash", "native-credentials");
        Directory.CreateDirectory(airFlashCredDir);
        File.WriteAllBytes(Path.Combine(airFlashCredDir, "def.dpapi"), [5, 6, 7]);
        File.WriteAllBytes(Path.Combine(airFlashCredDir, "abc.dpapi"), [9, 9, 9]);

        LegacyMigration.MigrateFromWinPod(legacyRoot, targetRoot);

        // Existing target file preserved; missing legacy files migrated.
        Assert.Equal("""{"master_volume":88}""", File.ReadAllText(Path.Combine(targetRoot, "config.json")));
        Assert.Equal("""{"Mode":"dark"}""", File.ReadAllText(Path.Combine(targetRoot, "appearance.json")));
        Assert.Equal("""{"rules":[]}""", File.ReadAllText(Path.Combine(targetRoot, "audio-studio.json")));
        Assert.Equal("""{"w":1}""", File.ReadAllText(Path.Combine(targetRoot, "window.json")));
        Assert.Equal("""{"w":2}""", File.ReadAllText(Path.Combine(targetRoot, "window-wide.json")));

        // WinPod credentials win over older AirFlash duplicate, and unique AirFlash cred is also copied.
        var targetCredDir = Path.Combine(targetRoot, "engine-profile", "AirToss", "native-credentials");
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(Path.Combine(targetCredDir, "abc.dpapi")));
        Assert.Equal(new byte[] { 5, 6, 7 }, File.ReadAllBytes(Path.Combine(targetCredDir, "def.dpapi")));

        // Legacy originals are never deleted.
        Assert.True(File.Exists(Path.Combine(legacyRoot, "config.json")));
        Assert.True(File.Exists(Path.Combine(legacyCredDir, "abc.dpapi")));
    }

    [Fact]
    public void MigrateFromWinPod_HandlesMissingLegacyRootGracefully()
    {
        var missingLegacy = Path.Combine(tempRoot, "does-not-exist");
        var targetRoot = Path.Combine(tempRoot, "AirToss-empty");

        LegacyMigration.MigrateFromWinPod(missingLegacy, targetRoot);

        Assert.False(Directory.Exists(targetRoot));
    }

    [Fact]
    public void MigrateCredentials_CopiesLegacyDirsInsideSameEngineProfile()
    {
        var engineProfile = Path.Combine(tempRoot, "engine-profile");
        var oldDir = Path.Combine(engineProfile, "WinPod", "native-credentials");
        Directory.CreateDirectory(oldDir);
        File.WriteAllBytes(Path.Combine(oldDir, "speaker.dpapi"), [10, 20, 30]);

        LegacyMigration.MigrateCredentials(engineProfile);

        var newFile = Path.Combine(engineProfile, "AirToss", "native-credentials", "speaker.dpapi");
        Assert.True(File.Exists(newFile));
        Assert.Equal(new byte[] { 10, 20, 30 }, File.ReadAllBytes(newFile));
    }
}
