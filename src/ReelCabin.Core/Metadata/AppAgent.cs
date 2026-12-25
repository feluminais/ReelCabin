using System.Reflection;

namespace ReelCabin.Core.Metadata;

/// <summary>
/// How the app names itself to the services it asks: its version and where to reach its makers. Wikimedia requires both,
/// and the others can tell a version that misbehaves from one that does not.
/// </summary>
public static class AppAgent
{
    /// <summary>Such as "ReelCabin/0.9.0-beta (https://github.com/feluminais/ReelCabin)".</summary>
    public static string Name { get; } = $"ReelCabin/{Version()} (https://github.com/feluminais/ReelCabin)";

    private static string Version()
    {
        var assembly = typeof(AppAgent).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "1.0.0";
        var plus = version.IndexOf('+', StringComparison.Ordinal); // the commit, which the SDK appends
        return plus > 0 ? version[..plus] : version;
    }
}
