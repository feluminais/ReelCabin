using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop;

/// <summary>
/// The Activity lines for titles that moved to the Archive or came back on their own: one per title, or one for all of
/// them when many moved together. A hidden title is counted but not named.
/// </summary>
internal sealed class ArchiveReport(ActivityHub hub)
{
    private const int MostNamed = 3;

    public void Add(ArchiveMove move)
    {
        if (move.Titles.Count > MostNamed)
        {
            LogCount(move.Reason, move.Titles.Count, "title");
            return;
        }

        foreach (var title in move.Titles.Where(t => !t.Hidden))
        {
            var lead = move.Reason == ArchiveReason.FileFound ? "Back in the library" : "Moved to Archive";
            Log($"{lead}: {title.Name}. {Why(move.Reason, one: true)}", new ActivityTarget.LibraryTitle(title.Id).Link("Go to title"));
        }

        if (move.Titles.Count(t => t.Hidden) is > 0 and var hidden) LogCount(move.Reason, hidden, "hidden title");
    }

    private void LogCount(ArchiveReason reason, int count, string noun)
    {
        var moved = reason != ArchiveReason.FileFound ? "moved to Archive"
            : count == 1 ? "is back in the library"
            : "are back in the library";
        ActivityLink[] links = reason == ArchiveReason.FileFound ? [] : [new ActivityTarget.Archive().Link("Open Archive")];
        Log($"{Plural.Of(count, noun)} {moved}. {Why(reason, count == 1)}", links);
    }

    private void Log(string message, params ActivityLink[] links) =>
        hub.Log(ActivityLevel.Info, message, links: links.Length == 0 ? null : links);

    private static string Why(ArchiveReason reason, bool one) => (reason, one) switch
    {
        (ArchiveReason.FolderRemoved, true) => "Its folder was removed.",
        (ArchiveReason.FolderRemoved, false) => "Their folder was removed.",
        (ArchiveReason.FileFound, true) => "A file for it was found.",
        (ArchiveReason.FileFound, false) => "Files for them were found.",
        (_, true) => "Its files were deleted.",
        _ => "Their files were deleted.",
    };
}
