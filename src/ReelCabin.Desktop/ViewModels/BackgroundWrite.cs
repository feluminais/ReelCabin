using ReelCabin.Core.Activity;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>
/// Runs a library write on the thread pool, because a viewer's library waits for the server and the caller is a click.
/// A page that already shows the change, or reloads from the library's change event, need not await the task.
/// </summary>
internal static class BackgroundWrite
{
    /// <summary>False when the write failed. The failure is logged as "Couldn't <paramref name="what"/>: …".</summary>
    public static Task<bool> RunAsync(ActivityHub hub, string what, Action write) => Task.Run(() =>
    {
        try
        {
            write();
            return true;
        }
        catch (Exception e)
        {
            hub.Log(ActivityLevel.Error, $"Couldn't {what}: {e.Message}");
            return false;
        }
    });
}
