using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Parsing;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Library;

/// <summary>A poster-grid entry.</summary>
/// <param name="PosterPath">The poster shown: TMDB's, or the one chosen for the title. The UI resolves it through the image cache. Null when there is none.</param>
/// <param name="Offline">The title has no TMDB match (yet): it is named after the file and shows as "Not identified (offline)".</param>
/// <param name="Missing">Every file of the title is missing from disk.</param>
/// <param name="DateAdded">When the most recently added file of the title was first seen, in UTC.</param>
/// <param name="Facts">Genres and people, for the filters. Null until fetched.</param>
/// <param name="Watched">A watched movie, or a show marked watched or with every aired episode watched (every file, when no aired episode is known).</param>
/// <param name="TmdbId">Null for a title TMDB does not know.</param>
/// <param name="State">What can be done with the title from its card.</param>
/// <param name="Rating">The rating shown first. <see cref="RatingFrom"/> says whose it is.</param>
/// <param name="Archive">Null for a title that is not archived. The Archive is the owner's, so no viewer is sent it.</param>
/// <param name="NoFile">The library has no file for it, not even a missing one: only the Archive or a collection keeps it.</param>
public sealed record TitleCard(
    int TitleId,
    TitleKind Kind,
    string Name,
    int? Year,
    int? EndYear,
    string? PosterPath,
    double? Rating,
    bool Offline,
    bool Hidden,
    bool Missing,
    DateTime DateAdded,
    TitleFacts? Facts = null,
    bool Watched = false,
    int? TmdbId = null,
    CardState? State = null,
    RatingSource? RatingFrom = null,
    double? TmdbRating = null,
    double? ImdbRating = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int TmdbVotes = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int ImdbVotes = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool LeftUnmatched = false,
    [property: JsonIgnore] ArchiveState? Archive = null,
    [property: JsonIgnore] bool NoFile = false);

/// <summary>What the Archive holds of a title.</summary>
/// <param name="Since">When it was archived, in UTC.</param>
/// <param name="CanReturn">
/// It has a file that is there or only out of reach, so it can go back to the library. With none it can be removed from
/// the Archive instead.
/// </param>
public sealed record ArchiveState(DateTime Since, bool CanReturn);

/// <summary>A title on the Archive page.</summary>
/// <param name="WatchedEpisodes">Of a show, how many of <paramref name="AiredEpisodes"/> were watched.</param>
/// <param name="AiredEpisodes">Of a show, how many regular episodes are known to have aired. 0 for a movie.</param>
public sealed record ArchivedTitle(TitleCard Card, int WatchedEpisodes, int AiredEpisodes);

/// <summary>What a card's menu needs to know about its title, so it offers only what applies.</summary>
/// <param name="CanPlay">A file of the title can be started.</param>
/// <param name="Resumes">Starting it picks up where it was left.</param>
/// <param name="AnyWatched">A file of the title is watched, or the title is a watched movie.</param>
/// <param name="AllWatched">Every file of the title is watched, or the title is a watched movie.</param>
/// <param name="OnDisk">A file of the title is on disk, so there is something to delete.</param>
/// <param name="HiddenByEdit">The title itself was hidden. A title can also be out of sight because its folder or files are.</param>
/// <param name="ShowMarkedWatched">The show is marked watched as a whole (see <see cref="ILibrary.SetShowWatched"/>).</param>
/// <param name="HiddenFiles">A file of the title was hidden on its own, which showing the title undoes.</param>
/// <param name="CanRemoveMissing">Every file is missing from a folder the last scan could read, so <see cref="ILibrary.RemoveMissing"/> applies.</param>
public sealed record CardState(
    bool CanPlay,
    bool Resumes,
    bool AnyWatched,
    bool AllWatched,
    bool OnDisk,
    bool HiddenByEdit,
    bool ShowMarkedWatched = false,
    bool HiddenFiles = false,
    bool CanRemoveMissing = false);

/// <summary>
/// A collection with the titles of it that are in the library or the Archive, movies and shows together. An archived one
/// says so (<see cref="TitleCard.Archive"/>).
/// </summary>
/// <param name="Saved">Its other titles, by their source keys.</param>
public sealed record CollectionView(int Id, string Name, IReadOnlyList<TitleCard> Titles, IReadOnlyList<SavedRef>? Saved = null)
{
    public IReadOnlyList<SavedRef> Saved { get; init; } = Saved ?? [];

    /// <summary>The picture its tile shows. Null shows its titles' posters.</summary>
    public string? PosterPath { get; init; }

    /// <summary>How its tile is drawn where that differs from the app's setting.</summary>
    public CollectionLook Look { get; init; } = new();

    /// <summary>Counts the changes of its name and titles. An edit names the one it was made on.</summary>
    public int Revision { get; init; } = 1;

    /// <summary>The library titles that match it are in the collection too (Auto-add). Null when none are added that way.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TitleFilter? Filter { get; init; }
}

/// <summary>
/// How a collection's tile is drawn. The app has one for every collection, and a collection can have its own color,
/// blur or both. Null is what comes before it: the app's for a collection, the theme's color and no blur for the app.
/// </summary>
public sealed partial record CollectionLook
{
    /// <summary>The <see cref="Color"/> that follows the theme.</summary>
    public const string ThemeColor = "theme";

    /// <summary>The folder's color, "#RRGGBB" or <see cref="ThemeColor"/>.</summary>
    public string? Color { get; init; }

    /// <summary>How much the photo on the folder is blurred, 0 to 100.</summary>
    public int? Blur { get; init; }

    [JsonIgnore]
    public bool IsValid => (Color is null or ThemeColor || HexColor().IsMatch(Color)) && Blur is null or (>= 0 and <= 100);

    /// <summary>This look with what it leaves open taken from <paramref name="app"/>.</summary>
    public CollectionLook Over(CollectionLook app) => new() { Color = Color ?? app.Color, Blur = Blur ?? app.Blur };

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$", RegexOptions.None, matchTimeoutMilliseconds: 100)]
    private static partial Regex HexColor();
}

/// <summary>A watchlist title, by its TMDB id.</summary>
public sealed record SavedRef(int TmdbId, TitleKind Kind);

/// <summary>The poster of a title, for choosing another one.</summary>
/// <param name="Path">The poster the title shows.</param>
/// <param name="DefaultPath">The poster TMDB gave it, else the picture found in its files.</param>
public sealed record PosterState(int TitleId, TitleKind Kind, int? TmdbId, string? Path, string? DefaultPath)
{
    /// <summary>A poster was chosen in place of the default one.</summary>
    public bool IsChosen => Path != DefaultPath;
}

/// <summary>A Continue watching entry: a file left half-way, or the episode that follows a finished one.</summary>
/// <param name="EpisodeLabel">"S01E04", or "S01E01-E02" for a file that holds several. Null for a movie or a file with no episode.</param>
/// <param name="IsNext">The file has not been started: it follows an episode that was finished.</param>
/// <param name="LastPlayed">When the title was last played, in UTC.</param>
/// <param name="State">What can be done with the title from its card.</param>
/// <param name="Rating">The movie's or the show's rating (never an episode's). <see cref="RatingFrom"/> says whose it is.</param>
public sealed record ContinueItem(
    int TitleId,
    int FileId,
    TitleKind Kind,
    string TitleName,
    string? EpisodeLabel,
    string? EpisodeName,
    string? PosterPath,
    double PositionS,
    double DurationS,
    bool IsNext,
    bool Missing,
    DateTime LastPlayed,
    CardState? State = null,
    double? Rating = null,
    RatingSource? RatingFrom = null,
    double? TmdbRating = null,
    double? ImdbRating = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? EpisodeCount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int TmdbVotes = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int ImdbVotes = 0)
{
    /// <summary>The title's id at the source. A viewer isn't told it.</summary>
    [JsonIgnore]
    public int? TmdbId { get; init; }

    /// <summary>The title's year. A viewer isn't told it.</summary>
    [JsonIgnore]
    public int? Year { get; init; }
}

/// <summary>A show of the library with its next episode to come out, for Home's Upcoming row.</summary>
/// <param name="EpisodeLabel">"S02E05", or "S02E05-E06" when several come out that day.</param>
/// <param name="AirDate">A calendar day, as the source gives it, with no time and no time zone.</param>
public sealed record UpcomingEpisode(TitleCard Show, string EpisodeLabel, DateOnly AirDate)
{
    /// <summary>How many days ahead the row looks.</summary>
    public const int Days = 14;
}

/// <param name="PickedByHand">A file is on this title because of a "Fix match" pick, which <see cref="ILibrary.ForgetMatch"/> takes back.</param>
/// <param name="ShowMarkedWatched">The show is marked watched as a whole. The episodes say what each of them is.</param>
/// <param name="CanRemoveMissing">Every file is missing from a folder the last scan could read, so <see cref="ILibrary.RemoveMissing"/> applies.</param>
/// <param name="Watched">The title is watched, as <see cref="TitleCard.Watched"/> says.</param>
/// <param name="RuntimeMin">A movie's length in minutes: what the source lists, else the length of its file once played. Null for a show.</param>
/// <param name="Archive">Null for a title that is not archived. The Archive is the owner's, so no viewer is sent it.</param>
/// <param name="Extras">The extras on disk that go with the title. Null for a viewer: what a scan set aside is not shared.</param>
public sealed record TitleDetailsView(
    int TitleId,
    TitleKind Kind,
    string Name,
    int? TmdbId,
    int? Year,
    int? EndYear,
    string? Overview,
    double? Rating,
    string? PosterPath,
    bool Offline,
    bool Hidden,
    bool Missing,
    IReadOnlyList<SeasonView> Seasons,
    IReadOnlyList<FileView> Files,
    DateTimeOffset? UpdatedAt = null,
    double? TmdbRating = null,
    double? ImdbRating = null,
    RatingSource? RatingFrom = null,
    bool PickedByHand = false,
    bool ShowMarkedWatched = false,
    bool CanRemoveMissing = false,
    bool Watched = false,
    int? RuntimeMin = null,
    TitleFacts? Facts = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int TmdbVotes = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int ImdbVotes = 0,
    [property: JsonIgnore] ArchiveState? Archive = null,
    [property: JsonIgnore] IReadOnlyList<ExtraVideo>? Extras = null);

/// <summary>A trailer, featurette or other extra that a scan set aside from the library.</summary>
public sealed record ExtraVideo(int FileId, string Name, string RelPath);

/// <param name="Id">The target id for <see cref="TargetKind.Season"/> edits.</param>
public sealed record SeasonView(int Id, int Number, string Name, bool Hidden, IReadOnlyList<EpisodeRow> Episodes);

/// <param name="EpisodeId">The target id for <see cref="TargetKind.Episode"/> edits.</param>
/// <param name="FileId">The file that holds the episode. Null when the library has no file for it.</param>
/// <param name="Watched">
/// The viewer watched the episode, whether or not a file holds it now (for an episode in parts, every part was watched).
/// </param>
/// <param name="CanRemove">Every file of the episode is missing from a folder the last scan could read.</param>
/// <param name="Parts">
/// The files of an episode that is in several ("Part 1" to "Part 4" of a film), in order, each with its
/// <see cref="FileView.Part"/>. Null or empty for an episode in one file. <paramref name="FileId"/> is then the part to play next.
/// </param>
public sealed record EpisodeRow(
    int EpisodeId,
    int Season,
    int Number,
    string Name,
    string? AirDate,
    int? RuntimeMin,
    bool Hidden,
    int? FileId,
    bool Watched,
    double PositionS,
    double DurationS,
    bool Missing,
    bool CanRemove = false,
    IReadOnlyList<FileView>? Parts = null);

/// <summary>What a file's name says about parts, for "Set episode".</summary>
/// <param name="Part">The part number in the file's own name. Null when it has none.</param>
/// <param name="Others">
/// The other parts of the same story: files of the same title and folder that are linked to no episode and whose
/// names differ from this file's only in the part number, in part order. A number two files claim is left out.
/// </param>
/// <param name="EpisodeId">The episode that holds parts of the same story from the same folder already. Null when none or several do.</param>
public sealed record NamedParts(int? Part, IReadOnlyList<PartFile> Others, int? EpisodeId = null)
{
    public static NamedParts None { get; } = new(null, []);
}

public sealed record PartFile(int FileId, int Part);

/// <param name="Count">How many files of the show are linked to no episode.</param>
public sealed record ShowLooseFiles(int TitleId, string Name, int Count);

/// <summary>
/// A file of the title listed on its own: one that is not linked to an episode (a movie, or an episode nobody could
/// place), or one part of an episode.
/// </summary>
/// <param name="CanRemove">The file is missing from a folder the last scan could read.</param>
/// <param name="Part">The part of its episode the file is. Null for a file with no episode.</param>
public sealed record FileView(
    int FileId,
    string Name,
    string RelPath,
    bool Hidden,
    bool Watched,
    double PositionS,
    double DurationS,
    bool Missing,
    bool CanRemove = false,
    int? Part = null);

public sealed record ReviewCandidate(int TmdbId, TitleKind Kind, string Name, int? Year);

/// <param name="Candidates">The best TMDB matches found for the file, best first.</param>
/// <param name="ShowFolder">Relative path of the show root folder for an episode inside one. Null otherwise.</param>
/// <param name="ReviewTitleId">The show or provisional title holding the file during review.</param>
/// <param name="KnownShow">The identified show to keep when leaving the episode unmatched.</param>
public sealed record ReviewItem(
    int FileId,
    string FileName,
    string RelPath,
    string ParsedTitle,
    int? Year,
    MediaKind Kind,
    int? Season,
    IReadOnlyList<int> Episodes,
    bool Missing,
    IReadOnlyList<ReviewCandidate> Candidates,
    string? ShowFolder = null,
    int? ReviewTitleId = null,
    string? KnownShow = null)
{
    /// <summary>The whole path of the folder on disk the file is in.</summary>
    public string Directory { get; init; } = "";
}

public sealed record EpisodeNumber(int Season, int Number);

/// <param name="Label">The episodes as the viewer reads them ("S01E03 · Pilot"). Null when no episode was found for the file.</param>
/// <param name="Part">The file is this part of its one episode. Null when it holds its episodes whole.</param>
public sealed record FolderMatchFile(int FileId, string RelPath, IReadOnlyList<EpisodeNumber> Episodes, string? Label, int? Part = null);

public sealed record FolderMatchSkipped(int FileId, string RelPath, string Reason);

/// <summary>
/// What choosing a show for one waiting file would do to the files around it: the files that get an episode of the
/// show, and the ones that stay in review, each with the reason. <see cref="Matches"/> starts with the chosen file.
/// </summary>
/// <param name="FileId">The file the viewer chose the show for.</param>
/// <param name="Folder">The folder the files were looked for in: the show folder, or the chosen file's own folder.</param>
public sealed record FolderMatchProposal(
    int FileId,
    int TmdbId,
    string ShowName,
    int? Year,
    string Folder,
    IReadOnlyList<FolderMatchFile> Matches,
    IReadOnlyList<FolderMatchSkipped> Skipped)
{
    /// <summary>
    /// Whether applying also stores the folder rule, which sends the folder's other and later files to the show. Off when
    /// the viewer left a file out, so the rule does not match it after all.
    /// </summary>
    public bool Remember { get; init; } = true;

    /// <summary>Files other than the chosen one: when none, there is nothing to ask the viewer about.</summary>
    public bool CoversMore => Matches.Count > 1 || Skipped.Count > 0;
}

/// <param name="Unavailable">The folder could not be read (a drive that is not connected).</param>
/// <param name="IgnoredFolders">Top-level folders with no video below them ("Ignored: no video"), as relative paths.</param>
/// <param name="ShowCount">Shows the folder's files belong to. A show spread over several folders counts in each.</param>
/// <param name="MovieCount">Movies the folder's files belong to.</param>
/// <param name="NotMedia">Its files that were set aside one by one, by path. Those a marked folder holds are not listed.</param>
/// <param name="Marked">The folders in it that were marked as something else than movies and shows, itself included.</param>
public sealed record FolderRow(
    int Id,
    string Path,
    bool Enabled,
    bool Hidden,
    bool Unavailable,
    int FileCount,
    IReadOnlyList<string> IgnoredFolders,
    int ShowCount = 0,
    int MovieCount = 0,
    IReadOnlyList<NotMediaFile>? NotMedia = null,
    IReadOnlyList<MarkedFolder>? Marked = null)
{
    /// <summary>How many of its files wait in Needs review. They are in none of the counts above.</summary>
    public int WaitingCount { get; init; }

    /// <summary>What the library folder as a whole holds.</summary>
    public FolderContents Contents => Marked?.FirstOrDefault(m => m.RelPath.Length == 0)?.Contents ?? FolderContents.Titles;
}

/// <summary>
/// A file marked "not a movie or show", or one a scan set aside. <see cref="IOwnerLibrary.AddBack"/> puts it back in
/// the library.
/// </summary>
/// <param name="IsFromCamera">A scan set it aside by its name, which only a camera or phone gives.</param>
/// <param name="IsOther">The Other media page lists it.</param>
public sealed record NotMediaFile(int FileId, string RelPath, bool IsExtra = false, bool IsFromCamera = false, bool IsOther = false);

/// <param name="MayDeletePermanently">
/// The file is not on a fixed local disk (network or removable drive), where Windows may delete for good instead of
/// using the Recycle Bin. The confirmation should say so.
/// </param>
public sealed record DeleteFile(int FileId, string Path, long Size, bool MayDeletePermanently = false, DateTime? LastWriteUtc = null);

/// <summary>
/// What becomes of the titles that lose their last file. One that keeps a file, is in the Archive already, or stays in
/// Saved or a collection with its watch history, is in neither count.
/// </summary>
/// <param name="Archived">How many move to the Archive.</param>
/// <param name="Forgotten">How many are deleted with their watch history.</param>
public sealed record AfterFiles(int Archived, int Forgotten);

/// <param name="After">What becomes of the titles once these files are gone.</param>
public sealed record DeletePreview(int TitleId, string TitleName, IReadOnlyList<DeleteFile> Files, AfterFiles? After = null)
{
    public long TotalSize => Files.Sum(f => f.Size);
}

/// <param name="Declined">Windows asked whether to delete the file for good (no Recycle Bin for it) and the answer was no.</param>
public sealed record DeleteFailure(string Path, string Reason, bool Declined = false);

/// <param name="Deleted">Paths sent to the Recycle Bin. Their rows are removed from the library at once.</param>
/// <param name="Failed">Files that stayed where they were, and why. Their rows stay in the library.</param>
public sealed record DeleteResult(IReadOnlyList<string> Deleted, IReadOnlyList<DeleteFailure> Failed);

/// <summary>Overrides point at one id, so a season (which has no row of its own) gets one made of its title and number.</summary>
public static class LibraryIds
{
    private const int SeasonsPerTitle = 1000;

    public static int Season(int titleId, int season)
    {
        if (season is < 0 or >= SeasonsPerTitle) throw new ArgumentOutOfRangeException(nameof(season));
        return checked(titleId * SeasonsPerTitle + season);
    }

    /// <summary>The id of a season, or null for a season number the id scheme cannot hold.</summary>
    internal static int? TrySeason(int titleId, int season) =>
        season is < 0 or >= SeasonsPerTitle ? null : Season(titleId, season);

    internal static (int TitleId, int Season) SplitSeason(int id) => (id / SeasonsPerTitle, id % SeasonsPerTitle);
}

/// <summary>How a repair row changes a file, which decides whether it is ticked by default.</summary>
public enum RepairKind
{
    /// <summary>An automatic match the resolver now reads differently: ticked by default.</summary>
    Correction,

    /// <summary>A match the viewer chose (Fix match, a folder rule): changed only when ticked on its own.</summary>
    Override,

    /// <summary>A file of the show's folder that is on a film and is one of the show's episodes or specials.</summary>
    Move,
}

/// <summary>One file whose stored episodes differ from what the episode resolver reads now.</summary>
/// <param name="Source">How the current match was made: "auto", "rule", "user" or "folder".</param>
/// <param name="CurrentLabel">The current title and episodes, such as "S04E01-E02" or a film's name.</param>
/// <param name="Proposed">The episodes the file would hold, in the repair's show.</param>
/// <param name="Reason">What the proposal rests on, in a few words.</param>
public sealed record EpisodeRepair(
    int FileId,
    string RelPath,
    string Source,
    string CurrentLabel,
    IReadOnlyList<EpisodeNumber> Proposed,
    string ProposedLabel,
    int? Part,
    RepairKind Kind,
    string Reason)
{
    /// <summary>The match as the scan read it. Applying skips the file when it has changed since.</summary>
    public required CurrentMatch Seen { get; init; }
}

/// <summary>A file of the show left as it is, with the reason.</summary>
public sealed record EpisodeRepairSkipped(int FileId, string RelPath, string Reason);

/// <summary>
/// What reading a show's files again would change: the files whose episodes differ, the ones that cannot be read
/// with certainty, and how many already hold the episodes the resolver finds. Nothing is stored.
/// </summary>
public sealed record EpisodeRepairProposal(
    int TitleId,
    string ShowName,
    IReadOnlyList<EpisodeRepair> Changes,
    IReadOnlyList<EpisodeRepairSkipped> Skipped,
    int Unchanged);

/// <param name="Applied">The files that now hold their proposed episodes.</param>
/// <param name="Skipped">The files left as they were, with the reason (such as a change since the preview).</param>
public sealed record EpisodeRepairOutcome(IReadOnlyList<int> Applied, IReadOnlyList<EpisodeRepairSkipped> Skipped);
