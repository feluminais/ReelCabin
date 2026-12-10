namespace ReelCabin.Core.Probing;

/// <summary>Picks the ffprobe to run: the one set in settings, else the one that ships with the app, else PATH's.</summary>
public static class FfprobeLocation
{
    /// <param name="configured">The FfprobePath setting. Null or blank when not set.</param>
    /// <param name="appFolder">The folder the app runs from. The installer and the portable zip put ffprobe in its
    /// ffprobe subfolder.</param>
    public static string Resolve(string? configured, string appFolder)
    {
        if (!string.IsNullOrWhiteSpace(configured)) return configured;
        var bundled = Path.Combine(appFolder, "ffprobe", "ffprobe.exe");
        return File.Exists(bundled) ? bundled : "ffprobe";
    }
}
