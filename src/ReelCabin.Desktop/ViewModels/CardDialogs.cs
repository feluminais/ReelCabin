using ReelCabin.Core.Metadata;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>The dialogs a card's menu opens. Each is a seam, so a test needs no window.</summary>
/// <param name="AskName">The name typed (trimmed), or null when cancelled.</param>
/// <param name="Confirm">Asks a question about something that removes. The second text is the button that goes ahead.</param>
/// <param name="ChoosePoster">Shows the poster picker. The task ends when it has closed.</param>
/// <param name="ChooseMatch">The "Fix match" search for a title (its name, kind, and whether to offer matching automatically): the answer, or null.</param>
/// <param name="Message">Tells the viewer something. The task ends when it has been read.</param>
/// <param name="PickImage">A picture from this PC as PNG, or null when none was picked. Throws <see cref="InvalidDataException"/> for a file that is no picture.</param>
public sealed record CardDialogs(
    Func<NamePrompt, Task<string?>> AskName,
    Func<string, string, Task<bool>> Confirm,
    Func<PosterPickerViewModel, Task> ChoosePoster,
    Func<string, TitleKind, bool, Task<MatchAnswer?>> ChooseMatch,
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

    /// <summary>"Folder look" for a collection. True when the viewer saved it.</summary>
    public Func<CollectionLookViewModel, Task<bool>> EditCollectionLook { get; init; } = _ => Task.FromResult(false);

    /// <summary>No window to ask in: every question goes unanswered.</summary>
    public static CardDialogs None { get; } = new(
        _ => Task.FromResult<string?>(null),
        (_, _) => Task.FromResult(false),
        _ => Task.CompletedTask,
        (_, _, _) => Task.FromResult<MatchAnswer?>(null),
        _ => Task.CompletedTask,
        () => Task.FromResult<byte[]?>(null));
}
