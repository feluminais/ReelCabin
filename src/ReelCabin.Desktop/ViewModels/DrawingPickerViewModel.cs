using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>
/// "Choose drawing": the pictures that come with the app. A click takes one and closes the dialog. A failure stays in it.
/// As "Change picture" it also has pictures from a video, a photo from the PC and the way back to the default one.
/// </summary>
[SuppressMessage("Design", "CA1001", Justification = "A cancellation source with no timer or linked token holds nothing to release.")]
public sealed partial class DrawingPickerViewModel : ObservableObject
{
    private const string NotSaved = "Couldn't save that picture. See the status panel.";

    private readonly Func<Drawing, Task<bool>> _save;
    private readonly CancellationTokenSource _closed = new();

    /// <param name="name">What the drawing is for.</param>
    /// <param name="wide">It fills a wide tile. Otherwise a poster.</param>
    /// <param name="save">Keeps the one chosen. False when it could not.</param>
    public DrawingPickerViewModel(string name, bool wide, Func<Drawing, Task<bool>> save)
    {
        Name = name;
        IsWide = wide;
        _save = save;
        Sets = [.. Drawings.All.GroupBy(d => d.Set, (set, drawings) => new DrawingSet(set, [.. drawings.Select(d => new DrawingChoice(d, this))]))];
    }

    public string Title { get; init; } = "Choose drawing";

    public string Name { get; }

    public bool IsWide { get; }

    public IReadOnlyList<DrawingSet> Sets { get; }

    /// <summary>How many pictures to look for in the video, and how: it hands each over as it is found. Null offers none.</summary>
    public (int Count, Func<Action<FoundPicture>, CancellationToken, Task> Run)? FindPictures { get; init; }

    /// <summary>The heading over <see cref="Found"/>.</summary>
    public string FoundTitle { get; init; } = "From the video";

    /// <summary>A place for each picture of the video. One stays empty until its picture is found, and goes when there is none.</summary>
    public ObservableCollection<PicturePlace> Found { get; } = [];

    public bool HasFound => Found.Count > 0;

    /// <summary>"Choose a photo": null when none was picked, false when it could not be kept. Null for no such thing.</summary>
    public Func<Task<bool?>>? PickPhoto { get; init; }

    public bool CanPickPhoto => PickPhoto is not null;

    /// <summary>"Use default picture". Null when it shows that one already.</summary>
    public Func<Task<bool>>? UseDefault { get; init; }

    public bool CanUseDefault => UseDefault is not null;

    /// <summary>What went wrong. Null when there is nothing to say.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; private set; }

    public bool HasMessage => Message is not null;

    public event Action? CloseRequested;

    /// <summary>The dialog opened: looks for the pictures of the video.</summary>
    public async Task OpenedAsync()
    {
        if (FindPictures is not { } find) return;

        for (var i = 0; i < find.Count; i++) Found.Add(new PicturePlace(this));
        OnPropertyChanged(nameof(HasFound));
        try
        {
            await find.Run(picture => Found.FirstOrDefault(p => p.Picture is null)?.Fill(picture), _closed.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        foreach (var empty in Found.Where(p => p.Picture is null).ToList()) Found.Remove(empty);
        OnPropertyChanged(nameof(HasFound));
    }

    /// <summary>The dialog is gone.</summary>
    public void Closed() => _closed.Cancel();

    [RelayCommand]
    public void Close() => CloseRequested?.Invoke();

    [RelayCommand]
    internal Task ChooseAsync(Drawing drawing) => TakeAsync(async () => await _save(drawing));

    [RelayCommand]
    internal Task ChooseFoundAsync(PicturePlace place) => place.Picture is { } picture ? TakeAsync(async () => await picture.Take()) : Task.CompletedTask;

    [RelayCommand]
    private Task ChoosePhotoAsync() => PickPhoto is { } pick ? TakeAsync(pick) : Task.CompletedTask;

    [RelayCommand]
    private Task ChooseDefaultAsync() => UseDefault is { } use ? TakeAsync(async () => await use()) : Task.CompletedTask;

    private async Task TakeAsync(Func<Task<bool?>> save)
    {
        Message = null;
        try
        {
            if (await save() is not { } saved) return;

            if (saved) Close();
            else Message = NotSaved;
        }
        catch (InvalidDataException e)
        {
            Message = e.Message; // the file picked is no picture
        }
    }
}

/// <summary>A heading of the dialog with its drawings.</summary>
public sealed record DrawingSet(string Name, IReadOnlyList<DrawingChoice> Choices);

/// <summary>A drawing to click.</summary>
public sealed record DrawingChoice(Drawing Drawing, DrawingPickerViewModel Picker);

/// <param name="Path">The picture's file.</param>
/// <param name="Take">Keeps it. False when it could not.</param>
public sealed record FoundPicture(string Path, Func<Task<bool>> Take);

/// <summary>A place for a picture of the video, which is found after the dialog opened.</summary>
public sealed partial class PicturePlace(DrawingPickerViewModel picker) : ObservableObject
{
    public DrawingPickerViewModel Picker => picker;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Path), nameof(IsFound))]
    public partial FoundPicture? Picture { get; private set; }

    public string? Path => Picture?.Path;

    public bool IsFound => Picture is not null;

    internal void Fill(FoundPicture picture) => Picture = picture;
}
