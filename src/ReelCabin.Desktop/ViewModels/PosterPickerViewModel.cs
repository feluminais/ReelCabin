using System.Diagnostics.CodeAnalysis;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using SkiaSharp;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>
/// "Change poster": the poster shown, the default (TMDB's, or one found with the files) and TMDB's other posters, a
/// picture of the viewer's own (the Upload menu: a file, a drop or a paste), and a way back to the default. Choosing
/// one applies it and closes. A failure stays in the dialog.
/// </summary>
[SuppressMessage("Design", "CA1001", Justification = "A cancellation source with no timer or linked token holds nothing to release.")]
public sealed partial class PosterPickerViewModel : ObservableObject
{
    public const string DefaultCaption = "Default";
    public const string CurrentCaption = "Current";

    private readonly PosterState _state;
    private readonly IPosterSource? _source;
    private readonly PosterLoader _posters;
    private readonly IOwnerLibrary _library;
    private readonly ActivityHub _hub;
    private readonly Func<Task<byte[]?>> _pickImage;
    private readonly CancellationTokenSource _closed = new();
    private Task? _loading;

    public PosterPickerViewModel(
        string name, PosterState state, IOwnerLibrary library, IPosterSource? source, PosterLoader posters, ActivityHub hub,
        Func<Task<byte[]?>> pickImage)
    {
        Name = name;
        _state = state;
        _library = library;
        _source = source;
        _posters = posters;
        _hub = hub;
        _pickImage = pickImage;
        Choices = ChoicesOf([]);
    }

    /// <summary>The title whose poster this is.</summary>
    public string Name { get; }

    [ObservableProperty]
    public partial IReadOnlyList<PosterCardViewModel> Choices { get; private set; }

    /// <summary>"Loading…", why there is nothing else to pick, or what went wrong. Null when there is nothing to say.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; private set; }

    public bool HasMessage => Message is not null;

    /// <summary>A poster other than the default is shown.</summary>
    public bool CanReset => _state.IsChosen;

    /// <summary>A choice is being read or saved: the buttons wait for it.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ChooseFileCommand), nameof(ResetCommand))]
    public partial bool IsBusy { get; private set; }

    /// <summary>The Upload menu is open over the posters.</summary>
    [ObservableProperty]
    public partial bool IsUploadOpen { get; private set; }

    /// <summary>Why the last picture could not be used, shown in the Upload menu. Null when there is nothing to say.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUploadMessage))]
    public partial string? UploadMessage { get; private set; }

    public bool HasUploadMessage => UploadMessage is not null;

    private bool IsIdle => !IsBusy;

    private bool CanResetNow => !IsBusy && CanReset;

    /// <summary>The poster changed.</summary>
    public bool Changed { get; private set; }

    /// <summary>The dialog is done.</summary>
    public event Action? CloseRequested;

    /// <summary>Asks TMDB for the other posters, once. The ones already known show meanwhile.</summary>
    public Task LoadAsync() => _loading ??= LoadOnceAsync();

    private async Task LoadOnceAsync()
    {
        if (_state.TmdbId is not { } tmdbId || _source is null)
        {
            Message = "Not identified, so no TMDB posters";
            return;
        }

        Message = "Loading…";
        var ct = _closed.Token;
        try
        {
            var found = await Task.Run(() => _source.GetPostersAsync(tmdbId, _state.Kind, ct), ct);
            if (ct.IsCancellationRequested) return;

            var choices = ChoicesOf(found);
            var more = choices.Count > Choices.Count;
            if (more) Choices = choices;
            Message = more ? null : "TMDB has no other posters";
        }
        catch (OperationCanceledException)
        {
        }
        catch (MetadataUnavailableException e)
        {
            Message = e.Reason == UnavailableReason.Offline
                ? "Connect to the internet to see more posters"
                : ProblemText.Line(e.Problem);
        }
        catch (Exception e)
        {
            Message = "Couldn't load the posters";
            _hub.Log(ActivityLevel.Warning, $"Couldn't load the posters: {e.Message}");
        }
    }

    // The poster in use first, then TMDB's default, then the rest. A card already made is kept, with its picture.
    private IReadOnlyList<PosterCardViewModel> ChoicesOf(IReadOnlyList<string> found)
    {
        var paths = new[] { _state.Path, _state.DefaultPath }.OfType<string>().Concat(found).Distinct(StringComparer.Ordinal);
        var known = (Choices ?? []).ToDictionary(c => c.PosterPath!, StringComparer.Ordinal);
        return paths.Select(path => known.GetValueOrDefault(path) ?? Choice(path)).ToList();
    }

    private PosterCardViewModel Choice(string path)
    {
        var caption = path == _state.Path ? CurrentCaption : path == _state.DefaultPath ? DefaultCaption : null;
        var card = PosterCardViewModel.Picture(path, caption, _posters, chosen => _ = ChooseAsync(chosen));
        card.IsSelected = path == _state.Path;
        return card;
    }

    private Task ChooseAsync(PosterCardViewModel choice)
    {
        if (IsBusy) return Task.CompletedTask;
        if (choice.PosterPath != _state.Path) return SetPosterAsync(choice.PosterPath);

        Close();
        return Task.CompletedTask;
    }

    // TMDB's poster at path, or the default for null.
    private async Task SetPosterAsync(string? path)
    {
        if (await ApplyAsync(() => _library.SetPoster(_state.TitleId, path)) is { } failed) Message = failed;
    }

    [RelayCommand]
    private void OpenUpload()
    {
        UploadMessage = null;
        IsUploadOpen = true;
    }

    /// <summary>Closes the Upload menu, back to the posters.</summary>
    [RelayCommand]
    public void CloseUpload() => IsUploadOpen = false;

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private Task ChooseFileAsync() => UsePictureAsync(_pickImage);

    /// <summary>
    /// Keeps the picture on the clipboard as <paramref name="place"/> places it (null: cancelled). With none there,
    /// the Upload menu says so.
    /// </summary>
    public Task PasteAsync(Func<Task<SKBitmap?>> read, Func<SKBitmap, Task<byte[]?>> place) =>
        UsePictureAsync(() => PlaceAsync(read, place, "The clipboard has no picture"));

    /// <summary>Keeps the picture dropped on the dialog as <paramref name="place"/> places it (null: cancelled).</summary>
    public Task DropAsync(Func<Task<SKBitmap?>> read, Func<SKBitmap, Task<byte[]?>> place) =>
        UsePictureAsync(() => PlaceAsync(read, place, "That isn't a picture"));

    private async Task<byte[]?> PlaceAsync(Func<Task<SKBitmap?>> read, Func<SKBitmap, Task<byte[]?>> place, string none)
    {
        using var photo = await read();
        if (photo is not null) return await place(photo);

        SayInUpload(none);
        return null;
    }

    // Reads the picture and keeps it as the poster. Null from read means there is nothing to keep (cancelled, or
    // already said why). A problem shows in the Upload menu, opened for it.
    private async Task UsePictureAsync(Func<Task<byte[]?>> read)
    {
        if (IsBusy) return;

        byte[]? picture;
        IsBusy = true;
        try
        {
            picture = await read();
        }
        catch (Exception e)
        {
            // The app's own refusals say why in words. Anything else is the system's.
            SayInUpload(e is InvalidDataException ? e.Message : "Couldn't read that picture");
            _hub.Log(ActivityLevel.Warning, $"Couldn't read the picture: {e.Message}");
            return;
        }
        finally
        {
            IsBusy = false;
        }

        if (picture is null) return;

        if (await ApplyAsync(() => _library.SetPosterImage(_state.TitleId, picture)) is { } failed) SayInUpload(failed);
    }

    private void SayInUpload(string message)
    {
        UploadMessage = message;
        IsUploadOpen = true;
    }

    [RelayCommand(CanExecute = nameof(CanResetNow))]
    private Task ResetAsync() => SetPosterAsync(null);

    // Saves the change and closes. What went wrong when it could not be saved, or null.
    private async Task<string?> ApplyAsync(Action change)
    {
        IsBusy = true;
        try
        {
            await Task.Run(change);
        }
        catch (Exception e)
        {
            _hub.Log(ActivityLevel.Error, $"Couldn't change the poster: {e.Message}");
            return $"Couldn't change the poster: {e.Message}";
        }
        finally
        {
            IsBusy = false;
        }

        Changed = true;
        Close();
        return null;
    }

    /// <summary>Stops looking for posters and closes the dialog.</summary>
    [RelayCommand]
    public void Close()
    {
        _closed.Cancel();
        CloseRequested?.Invoke();
    }
}
