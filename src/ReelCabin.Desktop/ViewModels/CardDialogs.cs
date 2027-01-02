using ReelCabin.Core.Library;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>A title's poster, to look at and save.</summary>
/// <param name="Preview">The file the page shows, if it has one.</param>
/// <param name="Load">Finds the file of the largest one. Null when there is none to have now.</param>
/// <param name="Save">Asks where and saves it there. Answers what went wrong, or null.</param>
public sealed record PosterPicture(string? Preview, Func<CancellationToken, Task<string?>> Load, Func<Task<string?>> Save)
{
    public const string NotLoaded = "Couldn't load the poster";
}

/// <summary>The dialogs a card's menu opens. Each is a seam, so a test needs no window.</summary>
/// <param name="AskName">The name typed (trimmed), or null when cancelled.</param>
/// <param name="Confirm">Asks a question about something that removes. The second text is the button that goes ahead.</param>
/// <param name="ChoosePoster">Shows the poster picker. The task ends when it has closed.</param>
/// <param name="ChooseMatch">The "Fix match" window for a title or a file: the answer, or null.</param>
/// <param name="Message">Tells the viewer something. The task ends when it has been read.</param>
/// <param name="PickImage">A picture from this PC as PNG, or null when none was picked. Throws <see cref="InvalidDataException"/> for a file that is no picture.</param>
public sealed record CardDialogs(
    Func<NamePrompt, Task<string?>> AskName,
    Func<string, string, Task<bool>> Confirm,
    Func<PosterPickerViewModel, Task> ChoosePoster,
    Func<MatchQuestion, Task<MatchAnswer?>> ChooseMatch,
    Func<string, Task> Message,
    Func<Task<byte[]?>> PickImage)
{
    /// <summary>"Set episode" for one file: the episode and part picked, or null.</summary>
    public Func<EpisodePickerViewModel, Task<EpisodeAnswer?>> ChooseEpisode { get; init; } = _ => Task.FromResult<EpisodeAnswer?>(null);

    /// <summary>"Set audio &amp; subtitles" for a title: the saved tracks, or null when cancelled.</summary>
    public Func<TitleTracksViewModel, Task<TitleTracksDialogResult?>> EditTitleTracks { get; init; } = _ => Task.FromResult<TitleTracksDialogResult?>(null);

    /// <summary>"Media info" for a file on disk.</summary>
    public Func<MediaInfoViewModel, Task> ShowMediaInfo { get; init; } = _ => Task.CompletedTask;

    /// <summary>"Choose poster from collection". The task ends when it has closed.</summary>
    public Func<CollectionPosterPickerViewModel, Task> ChooseCollectionPoster { get; init; } = _ => Task.CompletedTask;

    /// <summary>Shows "Choose drawing". Finishes when it has closed.</summary>
    public Func<DrawingPickerViewModel, Task> ChooseDrawing { get; init; } = _ => Task.CompletedTask;

    /// <summary>"Not a movie or show": which videos and where to, or null when cancelled.</summary>
    public Func<SetAsideViewModel, Task<SetAsideAnswer?>> SetAside { get; init; } = _ => Task.FromResult<SetAsideAnswer?>(null);

    /// <summary>What a folder holds that is being added, by its path. Null when cancelled.</summary>
    public Func<string, Task<FolderContents?>> AskFolderKind { get; init; } = _ => Task.FromResult<FolderContents?>(null);

    /// <summary>The path of a picture on this PC, or null when none was picked. Throws <see cref="InvalidDataException"/> for a file that is no picture.</summary>
    public Func<Task<string?>> PickPicture { get; init; } = () => Task.FromResult<string?>(null);

    /// <summary>"Folder colour" for a collection. True when the viewer saved it.</summary>
    public Func<CollectionLookViewModel, Task<bool>> EditCollectionLook { get; init; } = _ => Task.FromResult(false);

    /// <summary>Shows a poster large.</summary>
    public Func<PosterPicture, Task> ViewPoster { get; init; } = _ => Task.CompletedTask;

    /// <summary>Where to save a picture, given the file name to suggest. Null when cancelled.</summary>
    public Func<string, Task<string?>> PickSavePicture { get; init; } = _ => Task.FromResult<string?>(null);

    /// <summary>"Rate": the stars and the number in a popup where the pointer is.</summary>
    public Action<MyRatingViewModel> Rate { get; init; } = _ => { };

    /// <summary>No window to ask in: every question goes unanswered.</summary>
    public static CardDialogs None { get; } = new(
        _ => Task.FromResult<string?>(null),
        (_, _) => Task.FromResult(false),
        _ => Task.CompletedTask,
        _ => Task.FromResult<MatchAnswer?>(null),
        _ => Task.CompletedTask,
        () => Task.FromResult<byte[]?>(null));
}
