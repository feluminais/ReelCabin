using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Activity;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>
/// "Choose poster from collection": the posters of the titles in a collection. The one clicked is copied as the
/// collection's photo, so it stays when its title leaves, and the dialog closes. A failure stays in the dialog.
/// </summary>
public sealed partial class CollectionPosterPickerViewModel : ObservableObject
{
    private readonly PosterLoader _posters;
    private readonly ActivityHub _hub;
    private readonly Func<byte[], Task<bool>> _save;
    private bool _busy;

    /// <param name="titles">The collection's titles that have a poster. One that several share is offered once.</param>
    /// <param name="save">Keeps the picture (PNG) as the collection's. False when it could not.</param>
    public CollectionPosterPickerViewModel(
        string name, IEnumerable<PosterCardViewModel> titles, PosterLoader posters, ActivityHub hub, Func<byte[], Task<bool>> save)
    {
        Name = name;
        _posters = posters;
        _hub = hub;
        _save = save;
        Choices = titles.Where(t => t.PosterPath is not null).DistinctBy(t => t.PosterPath, StringComparer.Ordinal)
            .Select(t => PosterCardViewModel.Picture(t.PosterPath!, t.Name, posters, chosen => _ = ChooseAsync(chosen)))
            .ToList();
    }

    /// <summary>The collection.</summary>
    public string Name { get; }

    public IReadOnlyList<PosterCardViewModel> Choices { get; }

    /// <summary>What went wrong. Null when there is nothing to say.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; private set; }

    public bool HasMessage => Message is not null;

    public event Action? CloseRequested;

    [RelayCommand]
    public void Close() => CloseRequested?.Invoke();

    internal async Task ChooseAsync(PosterCardViewModel choice)
    {
        if (_busy) return;

        _busy = true;
        Message = null;
        try
        {
            if (await PictureAsync(choice.PosterPath!) is not { } picture) Message = "Couldn't load that poster. Choose a different one.";
            else if (await _save(picture)) Close();
            else Message = "Couldn't save that poster. See the status panel.";
        }
        finally
        {
            _busy = false;
        }
    }

    // The large size where it can be had, else the one the card shows.
    private async Task<byte[]?> PictureAsync(string path)
    {
        try
        {
            if ((await _posters.LoadLargeAsync(path, CancellationToken.None) ?? await _posters.LoadAsync(path, CancellationToken.None)) is not { } file)
                return null;

            return await Task.Run(() => PosterPhoto.FromPicture(File.ReadAllBytes(file)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _hub.Log(ActivityLevel.Warning, $"Couldn't read the poster: {e.Message}");
            return null;
        }
    }
}
