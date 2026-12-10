using CommunityToolkit.Mvvm.ComponentModel;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>
/// The photo shown for a person: the picture chosen on this PC for that person id, else the source's photo. A chosen
/// picture applies wherever the same person is listed.
/// </summary>
/// <param name="pickImage">A picture from this PC as PNG, or null when none was picked. Throws <see cref="InvalidDataException"/> for a file that is no picture.</param>
/// <param name="message">Says why a picture could not be used.</param>
public sealed class PersonPhotos(
    PosterLoader posters, PersonPictures chosen, Func<Task<byte[]?>> pickImage, Func<string, Task> message, ActivityHub hub)
{
    // UI thread only. Read from disk once, then kept in step with every change made here.
    private Dictionary<int, string>? _chosen;

    /// <summary>Goes up with every change, so a photo shown before it knows to look again.</summary>
    public int Version { get; private set; }

    /// <summary>Whether a picture was chosen for the person on this PC. Call on the UI thread.</summary>
    public bool HasChosen(int personId) => Chosen().ContainsKey(personId);

    /// <summary>The local file to show for the person, or null when there is none. Call on the UI thread.</summary>
    public async Task<string?> LoadAsync(int personId, string? profilePath, CancellationToken ct)
    {
        if (Chosen().TryGetValue(personId, out var path)) return path;
        return profilePath is null ? null : await posters.LoadProfileAsync(profilePath, ct);
    }

    /// <summary>Asks for a picture from this PC and keeps it for the person. True when it changed. Call on the UI thread.</summary>
    public async Task<bool> ChangeAsync(int personId)
    {
        byte[]? picture;
        try
        {
            picture = await pickImage();
        }
        catch (Exception e)
        {
            hub.Log(ActivityLevel.Warning, $"Couldn't read the picture: {e.Message}");
            // The app's own refusals say why in words. Anything else is the system's.
            await message(e is InvalidDataException ? e.Message : "Couldn't read that picture. Choose a different file.");
            return false;
        }

        if (picture is null) return false;

        try
        {
            var path = await Task.Run(() => chosen.Save(personId, picture));
            Chosen()[personId] = path;
            Version++;
            return true;
        }
        catch (Exception e)
        {
            hub.Log(ActivityLevel.Error, $"Couldn't keep the picture: {e.Message}");
            return false;
        }
    }

    /// <summary>Goes back to the source's photo for the person. True when it changed. Call on the UI thread.</summary>
    public async Task<bool> ResetAsync(int personId)
    {
        try
        {
            await Task.Run(() => chosen.Delete(personId));
            Chosen().Remove(personId);
            Version++;
            return true;
        }
        catch (Exception e)
        {
            hub.Log(ActivityLevel.Error, $"Couldn't remove the picture: {e.Message}");
            return false;
        }
    }

    private Dictionary<int, string> Chosen()
    {
        if (_chosen is not null) return _chosen;

        try
        {
            _chosen = new Dictionary<int, string>(chosen.All());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            hub.Log(ActivityLevel.Warning, $"Couldn't read the chosen pictures of people: {e.Message}");
            _chosen = [];
        }

        return _chosen;
    }
}

/// <summary>
/// A person's photo for a name in a list: shown on hover, changed from the name's menu. It is fetched the first time the
/// pointer rests on the name, and again after a picture changed anywhere.
/// </summary>
public sealed partial class PersonPhoto(int id, string name, string? profilePath, PersonPhotos photos) : ObservableObject
{
    private int _loadedVersion = -1;
    private bool _missing;
    private Task _loading = Task.CompletedTask;

    public string Name => name;

    /// <summary>The file shown. Null while it loads.</summary>
    [ObservableProperty]
    public partial string? LocalPath { get; private set; }

    /// <summary>A picture was chosen for this person on this PC, so the menu offers to remove it.</summary>
    public bool HasChosen => photos.HasChosen(id);

    /// <summary>What the name's tooltip shows: this photo, or null when the person has none, so no empty card opens.</summary>
    public PersonPhoto? Tip => !_missing && (profilePath is not null || HasChosen) ? this : null;

    /// <summary>Fetches the photo unless the one shown is current. Completes when it is shown. Call on the UI thread.</summary>
    public Task Load()
    {
        if (_loadedVersion == photos.Version) return _loading;

        _loadedVersion = photos.Version;
        return _loading = LoadAsync();
    }

    private async Task LoadAsync()
    {
        var version = _loadedVersion;
        string? path;
        try
        {
            path = await photos.LoadAsync(id, profilePath, CancellationToken.None);
        }
        catch (OperationCanceledException)
        {
            path = null;
        }

        if (version != _loadedVersion) return; // a newer load is under way

        LocalPath = path;
        _missing = path is null;
        if (path is null) _loadedVersion = -1; // offline now, perhaps not on the next hover
        OnPropertyChanged(nameof(Tip));
        OnPropertyChanged(nameof(HasChosen));
    }

    public const string ChangeEntry = "Change picture";
    public const string ResetEntry = "Reset picture";

    /// <summary>The name's menu: a picture from this PC, and going back to the source's photo once one was chosen.</summary>
    public IReadOnlyList<MenuEntry> Menu() => HasChosen
        ? [new MenuEntry(ChangeEntry, ChangeAsync), new MenuEntry(ResetEntry, ResetAsync)]
        : [new MenuEntry(ChangeEntry, ChangeAsync)];

    private async Task ChangeAsync()
    {
        if (await photos.ChangeAsync(id)) await Reload();
    }

    private async Task ResetAsync()
    {
        if (await photos.ResetAsync(id)) await Reload();
    }

    private Task Reload()
    {
        _missing = false;
        OnPropertyChanged(nameof(HasChosen));
        OnPropertyChanged(nameof(Tip));
        return Load();
    }
}
