namespace ReelCabin.Core;

public static class AppPaths
{
    public const string DataDirEnvVar = "REELCABIN_DATA_DIR";

    // Read on every access so a test can override the root per run.
    public static string DataDir
    {
        get
        {
            var dir = ResolveDataDir(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetEnvironmentVariable(DataDirEnvVar));
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    internal static string ResolveDataDir(string localAppData, string? dataDirOverride)
    {
        if (!string.IsNullOrWhiteSpace(dataDirOverride)) return dataDirOverride;

        return Path.Combine(localAppData, "ReelCabin");
    }

    public static string DatabasePath => Path.Combine(DataDir, "library.db");

    public static string ImagesDir => Path.Combine(DataDir, "images");

    public static string SettingsPath => Path.Combine(DataDir, "settings.json");

    /// <summary>Where unhandled exceptions are written, for a bug report.</summary>
    public static string ErrorLogPath => Path.Combine(DataDir, "error.log");
}
