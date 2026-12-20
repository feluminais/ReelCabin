using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Parsing;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>Moving a title to the TMDB title picked in "Fix match", for the title page and a card's menu.</summary>
internal static class MatchMover
{
    /// <summary>Asks in the "Fix match" window what a title's files are: the answer, or null.</summary>
    public static async Task<MatchAnswer?> AskAsync(TitleServices services, IReadOnlyList<int> fileIds, string name, TitleKind kind, bool automatic)
    {
        var paths = await Task.Run(() => services.Edits.FilePaths(fileIds));
        var file = paths.Count == 0 ? null : Path.GetFileName(paths[0]);
        if (paths.Count > 1) file = $"{file} and {Plural.Of(paths.Count - 1, "more file")}";
        var answer = await services.Dialogs.ChooseMatch(new MatchQuestion(name, kind, file, Automatic: automatic));
        return answer is { Pick.Kind: TitleKind.Movie } && !await FilmFitsAsync(services, paths) ? null : answer;
    }

    /// <summary>
    /// A film holds no episodes: files named like episodes ("S01E02") are put on one only after a question. True when
    /// none is named so, or the viewer went ahead.
    /// </summary>
    private static async Task<bool> FilmFitsAsync(TitleServices services, IReadOnlyList<string> paths)
    {
        var episodes = paths.Count(p => PathParser.Parse(p, []) is { Kind: MediaKind.Episode, Episodes.Count: > 0 });
        return episodes == 0 || await services.Confirm(new ConfirmPrompt(
            "Match episodes to a film?",
            episodes == paths.Count
                ? "The files are named like episodes and won't appear under any show."
                : $"{episodes} of {paths.Count} files are named like episodes and won't appear under any show.",
            "Match to film"));
    }

    /// <summary>
    /// The library fixes one file at a time, so every file is moved, one after the other. The first failure stops the
    /// run. What already moved stays moved, and the problem says how many did.
    /// </summary>
    /// <param name="alone">The files move on their own: nothing is remembered for the other files of their show folder.</param>
    /// <param name="showOnly">Keep the files under the selected show without guessing episode numbers.</param>
    /// <returns>How many files moved, and why not all of them. A null problem means all did.</returns>
    public static async Task<(int Moved, string? Problem)> MoveAsync(
        IOwnerLibrary library, ActivityHub hub, IReadOnlyList<int> fileIds, SearchCandidate choice, bool alone = false, bool showOnly = false)
    {
        var moved = 0;
        string? problem = null;
        try
        {
            await Task.Run(async () =>
            {
                foreach (var fileId in fileIds)
                {
                    if (showOnly) await library.KeepUnderShowAsync(fileId, choice.TmdbId, CancellationToken.None);
                    else if (alone) await library.FixFileMatchAsync(fileId, choice.TmdbId, choice.Kind, CancellationToken.None);
                    else await library.FixMatchAsync(fileId, choice.TmdbId, choice.Kind, CancellationToken.None);
                    moved++;
                }
            });
        }
        catch (MetadataUnavailableException e)
        {
            problem = MatchProblems.Of(e.Problem);
        }
        catch (Exception e)
        {
            hub.Log(ActivityLevel.Error, $"Couldn't fix the match: {e.Message}");
            problem = $"Couldn't fix the match: {e.Message}";
        }

        if (problem is not null && moved > 0) problem = $"{problem.TrimEnd('.')}. Moved {moved} of {Plural.Of(fileIds.Count, "file")}.";
        return (moved, problem);
    }

    /// <summary>
    /// Takes back the picks behind a title and queues its files, unless identification can't ask right now: the pick
    /// stays while the files would only wait.
    /// </summary>
    /// <returns>The files queued, and why none were. A null problem means nothing went wrong.</returns>
    public static async Task<(IReadOnlyList<int> Files, string? Problem)> ForgetAsync(IOwnerLibrary library, ActivityHub hub, int titleId)
    {
        if (MatchProblems.OfAutomatic(hub.Current) is { } unreachable) return ([], unreachable);

        try
        {
            return (await Task.Run(() => library.ForgetMatch(titleId)), null);
        }
        catch (Exception e)
        {
            var problem = $"Couldn't match automatically: {e.Message}";
            hub.Log(ActivityLevel.Error, problem);
            return ([], problem);
        }
    }

    /// <summary>
    /// A fix stores the match and requeues the folder's other files. The new matches show up as identification
    /// finishes and the library announces it.
    /// </summary>
    public static async Task IdentifyRestAsync(TitleServices services)
    {
        try
        {
            await services.IdentifyPending();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            services.Hub.Log(ActivityLevel.Warning, $"Couldn't identify the rest: {e.Message}");
        }
    }
}
