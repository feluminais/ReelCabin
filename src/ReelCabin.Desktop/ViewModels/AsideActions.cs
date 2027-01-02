using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;

namespace ReelCabin.Desktop.ViewModels;

internal enum AsideOutcome
{
    Cancelled,
    Done,
    Failed,
}

/// <summary>Taking videos that are no movies or shows out of the library, one by one or by the folder, and putting them back.</summary>
internal static class AsideActions
{
    public const string One = "Not a movie or show";
    public const string Many = "Not movies or shows";
    public const string Problem = "Couldn't move it out of the library.";

    /// <summary>Asks which videos and where to, does it, and says so with an Undo. A failure is logged.</summary>
    /// <param name="name">What the videos are called in the question: a file, a title, or how many.</param>
    /// <param name="wholeFolder">The question is about the folder the videos are in.</param>
    public static async Task<AsideOutcome> AskAsync(TitleServices services, string name, IReadOnlyCollection<int> fileIds, bool wholeFolder = false)
    {
        if (fileIds.Count == 0) return AsideOutcome.Cancelled;

        try
        {
            var folders = await Task.Run(() => services.Edits.FoldersAround(fileIds));
            var question = new SetAsideViewModel(name, fileIds.Count, folders, services.HasOtherMedia, wholeFolder);
            if (await services.Dialogs.SetAside(question) is not { } answer) return AsideOutcome.Cancelled;

            if (answer.Folder is { } folder)
            {
                await SetFolderAsync(services, folder.FolderId, folder.RelPath, answer.Other ? FolderContents.Other : FolderContents.Ignored);
                return AsideOutcome.Done;
            }

            var change = await Task.Run(() => services.Edits.SetAside(fileIds, answer.Other));
            Tell(services, change, $"{Plural.Of(change.Count, "video")} {(answer.Other ? "moved to Other media" : "ignored")}");
            return AsideOutcome.Done;
        }
        catch (Exception e)
        {
            services.Hub.Log(ActivityLevel.Error, $"Couldn't move the videos out of the library: {e.Message}");
            return AsideOutcome.Failed;
        }
    }

    /// <summary>Says what a folder holds, and tells what that moved with an Undo.</summary>
    public static async Task SetFolderAsync(TitleServices services, int folderId, string relPath, FolderContents contents)
    {
        var change = await Task.Run(() => services.Edits.SetFolderContents(folderId, relPath, contents));
        if (contents == FolderContents.Titles && change.Count > 0) _ = MatchMover.IdentifyRestAsync(services);
        Tell(services, change, $"{Plural.Of(change.Count, "video")} " + contents switch
        {
            FolderContents.Other => "moved to Other media",
            FolderContents.Ignored => "ignored",
            _ => "moved to Movies and shows",
        });
    }

    /// <summary>Puts videos back among the movies and shows, where they are identified.</summary>
    public static async Task AddBackAsync(TitleServices services, IReadOnlyCollection<int> fileIds)
    {
        var change = await Task.Run(() => services.Edits.AddBack(fileIds));
        _ = MatchMover.IdentifyRestAsync(services);
        Tell(services, change, $"{Plural.Of(change.Count, "video")} moved to Movies and shows");
    }

    private static void Tell(TitleServices services, AsideChange change, string text)
    {
        if (change.Count == 0) return; // an empty folder, or one with only files matched by hand

        services.Notice.Show(text, async () =>
        {
            if (await BackgroundWrite.RunAsync(services.Hub, "undo the change", () => services.Edits.Undo(change)))
                _ = MatchMover.IdentifyRestAsync(services);
        }, isLarge: change.Count > 1);
    }
}
