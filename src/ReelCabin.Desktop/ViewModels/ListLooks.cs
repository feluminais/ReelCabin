using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>
/// Whether the Continue watching and Recently added pages show tiles or rows, kept in settings.json. Without a store
/// the choice lasts as long as this object.
/// </summary>
public sealed class ListLooks(SettingsStore? settings = null)
{
    private ListLook? _continueWatching;
    private ListLook? _recentlyAdded;

    public ListLook For(ListKind kind)
    {
        var kept = kind == ListKind.ContinueWatching ? _continueWatching : _recentlyAdded;
        if (kept is { } look) return look;
        if (settings is null) return ListLook.List;

        try
        {
            var current = settings.Load();
            return kind == ListKind.ContinueWatching ? current.ContinueWatchingLook : current.RecentlyAddedLook;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SettingsUnreadableException)
        {
            return ListLook.List;
        }
    }

    /// <summary>Keeps the choice for the next visit. It holds for this run even when settings.json can't be written.</summary>
    public void Save(ListKind kind, ListLook look)
    {
        if (For(kind) == look) return;

        if (kind == ListKind.ContinueWatching) _continueWatching = look;
        else _recentlyAdded = look;
        if (settings is null) return;

        try
        {
            settings.Update(s => kind == ListKind.ContinueWatching ? s with { ContinueWatchingLook = look } : s with { RecentlyAddedLook = look });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SettingsUnreadableException)
        {
            // The page shows the choice. Only the next run forgets it.
        }
    }
}
