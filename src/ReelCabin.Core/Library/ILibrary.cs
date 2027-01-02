using ReelCabin.Core.Metadata;

namespace ReelCabin.Core.Library;

public enum TargetKind { Title, Season, Episode, File, Folder }

public enum TitleSort
{
    Name,
    Year,
    DateAdded,

    /// <summary>The order made by dragging. Titles that were never placed go first, newest first.</summary>
    Custom,
}

/// <summary>
/// What the UI reads from a library, on this PC or another one, and the watch progress it sets. Everything it returns is
/// display-ready: overrides are applied (a display name wins over the TMDB name) and hidden items are left out unless
/// asked for. <see cref="IOwnerLibrary"/> adds the edits that only this PC's own library takes.
/// </summary>
public interface ILibrary
{
    /// <summary>
    /// In-progress files and the next episode of shows that were being watched, most recently played first. A title that
    /// was only opened for a moment is left out, and so is one taken off with <see cref="DismissContinue"/>.
    /// </summary>
    IReadOnlyList<ContinueItem> ContinueWatching(int limit, TitleKind? kind = null);

    /// <summary>
    /// Takes the title off <see cref="ContinueWatching"/> for this viewer. It returns once it is played again. Where it was
    /// left and what was watched stay. A title not on the list is left alone.
    /// </summary>
    void DismissContinue(int titleId);

    /// <summary>Takes back <see cref="DismissContinue"/> for this viewer.</summary>
    void RestoreContinue(int titleId);

    /// <summary>
    /// Newest first by the date a file of the title was first seen, without the titles taken off with
    /// <see cref="DismissRecent"/>. <c>int.MaxValue</c> returns the whole library.
    /// </summary>
    IReadOnlyList<TitleCard> RecentlyAdded(int limit, TitleKind? kind = null);

    /// <summary>
    /// Takes the title off <see cref="RecentlyAdded"/> for this viewer. It returns once a file of the title is added
    /// later. A title not on the list is left alone.
    /// </summary>
    void DismissRecent(int titleId);

    /// <summary>Takes back <see cref="DismissRecent"/> for this viewer.</summary>
    void RestoreRecent(int titleId);

    /// <summary>
    /// The library's shows with an episode out on <paramref name="from"/> or in the <see cref="UpcomingEpisode.Days"/>
    /// days after it, soonest first, each with its next one only. Specials are left out, and so are episodes that are
    /// hidden or have a file already.
    /// </summary>
    /// <param name="from">Today where the row is shown: the day changes there at its own midnight.</param>
    IReadOnlyList<UpcomingEpisode> Upcoming(DateOnly from, int limit);

    IReadOnlyList<TitleCard> Titles(TitleKind kind, TitleSort sort, bool includeHidden);

    /// <summary>
    /// Every collection, each with its titles, in their custom order: what was never reordered goes newest first, and
    /// what is added goes last. An empty collection is listed too. Each account has its own and sees
    /// no other's.
    /// </summary>
    IReadOnlyList<CollectionView> Collections(bool includeHidden);

    /// <summary>The title page, or null when the title has no file in the library.</summary>
    TitleDetailsView? Title(int titleId);

    /// <summary>
    /// The titles of the library most like this one, by the people, genres, keywords and studios they share. The other
    /// movies of its series go first. Empty when nothing is close enough, and for a title that is not in the library.
    /// </summary>
    IReadOnlyList<TitleCard> SimilarTo(int titleId, int limit);

    IReadOnlyList<ReviewItem> NeedsReview();

    /// <summary>How many items <see cref="NeedsReview"/> would list, without building them (the sidebar badge).</summary>
    int NeedsReviewCount();

    /// <summary>Library folders with the non-media folders the last scan skipped and whether each can be read.</summary>
    IReadOnlyList<FolderRow> Folders();

    /// <summary>Instant, offline search over the titles in the library.</summary>
    IReadOnlyList<TitleCard> SearchLocal(string query, int limit);

    /// <summary>The file the Play or Resume button starts for a title, or null when nothing can be played.</summary>
    int? NextEpisodeFileId(int titleId);

    /// <summary>
    /// Marks one file watched or unwatched. Its position stays, except that unwatched forgets a position that counts
    /// as finished, so the next play starts at the beginning.
    /// </summary>
    void SetWatched(int fileId, bool watched);

    /// <summary>Forgets that the file was watched and where it was left.</summary>
    void ResetProgress(int fileId);

    /// <summary>
    /// Forgets everything watched of these titles, as if none was ever played: every file's watched flag and place, a
    /// show's own mark, and the marks of episodes and movies with no file now. The titles leave
    /// <see cref="ContinueWatching"/>.
    /// </summary>
    void ResetTitles(IReadOnlyCollection<int> titleIds);

    /// <summary>
    /// Sets or clears the watched mark of a show as a whole. The mark is separate from the episodes: their watched flags
    /// and positions stay as they are, so clearing it gives back what was there before. A marked show counts as watched
    /// and leaves <see cref="ContinueWatching"/> until something of it is played again.
    /// </summary>
    void SetShowWatched(int titleId, bool watched);

    /// <summary>Marks every file of the show in one step, as <see cref="SetWatched"/> would each. The show's own mark stays as it is.</summary>
    void SetShowEpisodesWatched(int titleId, bool watched);

    /// <summary>
    /// Marks these files of the title in one step, so a whole title is one change, and all of it or none of it lands. A
    /// movie with no file gets its own mark set or cleared.
    /// </summary>
    void SetTitleWatched(int titleId, IReadOnlyCollection<int> fileIds, bool watched);

    /// <summary>
    /// Marks every file of these movies, and the files named besides, watched or not. A show among the titles gets its
    /// own mark set or cleared (see <see cref="SetShowWatched"/>) and its episodes are left alone. So does a movie with no
    /// file.
    /// </summary>
    void MarkWatched(IReadOnlyCollection<int> titleIds, IReadOnlyCollection<int> fileIds, bool watched);

    /// <summary>Raised after every edit and after <see cref="LocalLibrary.NotifyChanged"/>, on the thread that made the change (a thread-pool thread for a delete). The UI marshals to its own thread.</summary>
    event Action? Changed;
}
