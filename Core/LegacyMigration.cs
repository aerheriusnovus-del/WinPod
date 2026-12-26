namespace AirToss.Core;

public static class LegacyMigration
{
    static readonly string[] UserDataFiles =
    [
        "config.json",
        "appearance.json",
        "audio-studio.json",
        "window.json",
        "window-wide.json"
    ];

    public static void MigrateFromWinPodIfNeeded(string targetRoot)
    {
        if (string.IsNullOrWhiteSpace(targetRoot)) return;
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData)) return;
        var legacyRoot = Path.Combine(localAppData, "WinPod");
        MigrateFromWinPod(legacyRoot, targetRoot);
    }

    public static void MigrateFromWinPod(string legacyRoot, string targetRoot)
    {
        if (string.IsNullOrWhiteSpace(legacyRoot) || string.IsNullOrWhiteSpace(targetRoot)) return;

        var fullLegacy = Path.GetFullPath(legacyRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullTarget = Path.GetFullPath(targetRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(fullLegacy, fullTarget, StringComparison.OrdinalIgnoreCase)) return;

        if (Directory.Exists(fullLegacy))
        {
            TryCreateDirectory(fullTarget);
            foreach (var fileName in UserDataFiles)
            {
                TryCopyIfMissing(
                    Path.Combine(fullLegacy, fileName),
                    Path.Combine(fullTarget, fileName));
            }

            var legacyEngineProfile = Path.Combine(fullLegacy, "engine-profile");
            var targetEngineProfile = Path.Combine(fullTarget, "engine-profile");
            MigrateCredentialsTo(legacyEngineProfile, targetEngineProfile);
        }

        MigrateCredentials(Path.Combine(fullTarget, "engine-profile"));
    }

    public static void MigrateCredentials(string engineProfile)
    {
        MigrateCredentialsTo(engineProfile, engineProfile);
    }

    static void MigrateCredentialsTo(string sourceEngineProfile, string targetEngineProfile)
    {
        if (string.IsNullOrWhiteSpace(sourceEngineProfile) || string.IsNullOrWhiteSpace(targetEngineProfile)) return;

        var targetCreds = Path.Combine(targetEngineProfile, "AirToss", "native-credentials");
        foreach (var legacyBrand in new[] { "WinPod", "AirFlash" })
        {
            var sourceCreds = Path.Combine(sourceEngineProfile, legacyBrand, "native-credentials");
            if (!Directory.Exists(sourceCreds)) continue;
            if (string.Equals(
                Path.GetFullPath(sourceCreds).TrimEnd(Path.DirectorySeparatorChar),
                Path.GetFullPath(targetCreds).TrimEnd(Path.DirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            TryCreateDirectory(targetCreds);
            try
            {
                foreach (var file in Directory.EnumerateFiles(sourceCreds))
                {
                    TryCopyIfMissing(file, Path.Combine(targetCreds, Path.GetFileName(file)));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    static void TryCreateDirectory(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    static void TryCopyIfMissing(string source, string destination)
    {
        try
        {
            if (File.Exists(source) && !File.Exists(destination))
            {
                File.Copy(source, destination, overwrite: false);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}
