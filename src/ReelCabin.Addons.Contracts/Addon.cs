namespace ReelCabin.Addons;

/// <summary>The version of these contracts. A module names the one it was built for in its manifest.</summary>
public static class AddonApi
{
    /// <summary>Goes up when a member changes or goes away. A module built for another version is not loaded.</summary>
    public const int Version = 1;
}

/// <summary>
/// A module's way in: the one public class of its entry assembly that implements this, with a constructor without
/// parameters. What else it implements (<see cref="IQualityAddon"/>, <see cref="IRatingsAddon"/>, <see cref="IOtherMediaAddon"/>) is what it adds to the
/// app.
/// </summary>
/// <remarks>
/// Members are called on background threads, several at once after <see cref="StartAsync"/> returned. A problem the
/// module knows is thrown as <see cref="AddonException"/>. Any other exception, apart from a cancellation that was asked
/// for, turns the module off until someone turns it on again. An exception on a thread the module started itself ends the
/// whole app, so the module catches those.
/// </remarks>
public interface IAddon : IAsyncDisposable
{
    /// <summary>
    /// Called once, before anything else. The app gives it half a minute. <see cref="IAsyncDisposable.DisposeAsync"/>
    /// follows when the module is turned off, removed or replaced, when the app closes, and after a failed start.
    /// </summary>
    Task StartAsync(IAddonHost host, CancellationToken ct);
}

/// <summary>What the app gives a module.</summary>
public interface IAddonHost
{
    /// <summary>Where the package was unpacked, for the files that came with it. Nothing is written there.</summary>
    string Folder { get; }

    /// <summary>For temporary files. The app empties it before each start, and it may not exist yet.</summary>
    string TempFolder { get; }

    /// <summary>
    /// For what the module keeps between starts. It stays when the module is removed, so adding it again brings everything
    /// back. It may not exist yet.
    /// </summary>
    string DataFolder { get; }

    /// <summary>A value from <c>addons.{id}.options</c> in settings.json, or null.</summary>
    string? Option(string name);

    /// <summary>A line for the debug trace. It holds no file names, addresses or keys.</summary>
    void Log(string message);
}

/// <summary>Why a module could not do what it was asked.</summary>
public enum AddonError
{
    /// <summary>The file can't be read or holds nothing the module can work with.</summary>
    Unreadable,

    /// <summary>The request names something that was not offered.</summary>
    NotOffered,

    /// <summary>All of the module's places are taken. Trying again later can work.</summary>
    Busy,

    /// <summary>This PC lacks something the module needs: a program, a device, or space on the disk.</summary>
    Unavailable,
}

/// <summary>A problem the module knows about. The request fails and the module stays on.</summary>
public sealed class AddonException(AddonError error, string? message = null, Exception? inner = null)
    : Exception(message ?? error.ToString(), inner)
{
    public AddonError Error { get; } = error;
}
