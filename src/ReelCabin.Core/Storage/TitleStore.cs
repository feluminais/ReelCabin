using System.Globalization;
using Dapper;
using Microsoft.Data.Sqlite;
using ReelCabin.Core.Identification;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Parsing;
using ReelCabin.Core.Settings;

namespace ReelCabin.Core.Storage;

/// <param name="TmdbId">Null for a provisional title made from a file name. Below zero for one found without TMDB.</param>
/// <param name="Rating">The rating shown first. <see cref="RatingFrom"/> says whose it is.</param>
/// <param name="FetchedAt">When the details came from the source, in UTC. Null for a provisional title.</param>
public sealed record TitleRow(
    int Id,
    int? TmdbId,
    TitleKind Kind,
    string Name,
    int? Year,
    int? EndYear,
    string? Overview,
    double? Rating,
    string? PosterPath,
    DateTime? FetchedAt,
    TitleFacts? Facts = null,
    double? TmdbRating = null,
    double? ImdbRating = null,
    RatingSource? RatingFrom = null)
{
    public int TmdbVotes { get; init; }

    public int ImdbVotes { get; init; }

    /// <summary>The picture found beside or inside the title's files, shown when it has no other poster.</summary>
    public string? FilePoster { get; init; }

    /// <summary>When the title was archived, in UTC. Null for one that is not in the Archive.</summary>
    public DateTime? ArchivedAt { get; init; }
}

/// <summary>An episode as stored, with the row id that overrides and file links point at.</summary>
public sealed record StoredEpisode(int Id, int Season, int Number, string? Name, int? RuntimeMin, string? AirDate);

/// <summary>A provisional title and one parsed file linked to it.</summary>
public sealed record ProvisionalLink(int TitleId, TitleKind Kind, int FolderId, ParsedMedia Parsed);

/// <summary>Titles (movies and shows) and their episodes.</summary>
public sealed class TitleStore(LibraryDatabase db, TimeProvider? timeProvider = null)
{
    internal sealed class LocalSeasonName
    {
        public int TmdbId { get; set; }
        public string Name { get; set; } = "";
        public int Season { get; set; }
        public string Translation { get; set; } = "";
    }

    // Read only names, without deserializing the episode orders of every library show.
    internal IReadOnlyList<LocalSeasonName> SeasonNamesInLibrary()
    {
        using var connection = db.Open();
        return connection.Query<LocalSeasonName>(
            """
            SELECT t.tmdb_id AS TmdbId, t.name AS Name, json_extract(s.value, '$.season') AS Season, n.value AS Translation
            FROM titles t JOIN numbering_cache c ON c.tmdb_id = t.tmdb_id
            JOIN json_each(c.json, '$.seasons') s JOIN json_each(s.value, '$.names') n
            WHERE t.kind = 'show' AND EXISTS (SELECT 1 FROM file_titles ft WHERE ft.title_id = t.id)
            """).ToList();
    }

    private const string Select =
        "SELECT id, tmdb_id AS TmdbId, kind, name, year, end_year AS EndYear, overview, rating, " +
        "poster_path AS PosterPath, fetched_at AS FetchedAt, tmdb_rating AS TmdbRating, imdb_rating AS ImdbRating, " +
        "rating_source AS RatingSource FROM titles";

    private const string DateFormat = "yyyy-MM-dd";

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    /// <summary>
    /// Inserts the title, or refreshes the stored one with the same id and kind. Returns its row id. Details the cache
    /// handed out keep the rating it chose to show first. Details straight from a source show TMDB's first.
    /// </summary>
    public int Upsert(TitleDetails title)
    {
        using var connection = db.Open();
        return Upsert(connection, null, title, _time.GetUtcNow());
    }

    /// <summary><see cref="Upsert(TitleDetails)"/> inside the caller's transaction.</summary>
    internal static int Upsert(SqliteConnection connection, SqliteTransaction? transaction, TitleDetails title, DateTimeOffset now)
    {
        var shown = title.RatingFrom is { } from && title.Rating is { } value
            ? new RatingPick(value, from)
            : RatingProjection.Pick(title.TmdbValue, title.ImdbRating, RatingSource.Tmdb);

        return connection.ExecuteScalar<int>(
            """
            INSERT INTO titles(tmdb_id, kind, name, year, end_year, overview, rating, poster_path, fetched_at, facts,
                               tmdb_rating, imdb_rating, rating_source)
            VALUES (@TmdbId, @kind, @Name, @Year, @EndYear, @Overview, @rating, @PosterPath, @fetchedAt, @facts,
                    @tmdbRating, @ImdbRating, @ratingSource)
            ON CONFLICT(kind, tmdb_id) WHERE tmdb_id IS NOT NULL DO UPDATE SET
                name = excluded.name, year = excluded.year, end_year = excluded.end_year,
                overview = excluded.overview, rating = excluded.rating, poster_path = excluded.poster_path,
                fetched_at = excluded.fetched_at, facts = COALESCE(excluded.facts, titles.facts),
                tmdb_rating = excluded.tmdb_rating, imdb_rating = excluded.imdb_rating, rating_source = excluded.rating_source
            RETURNING id
            """,
            new
            {
                title.TmdbId,
                kind = KindText(title.Kind),
                title.Name,
                title.Year,
                title.EndYear,
                title.Overview,
                rating = shown?.Value,
                title.PosterPath,
                fetchedAt = FileStore.FormatTime(now),
                facts = FactsJson.Write(title.Facts),
                tmdbRating = title.TmdbValue,
                title.ImdbRating,
                ratingSource = SourceText(shown?.Source),
            },
            transaction);
    }

    /// <summary>
    /// The library title with this source key and kind: one with a file (<see cref="HasFile"/>) that is not archived. Null
    /// when the title is not stored, or is kept for another reason (saved, archived, in a collection).
    /// </summary>
    public int? LibraryId(int key, TitleKind kind)
    {
        using var connection = db.Open();
        return connection.ExecuteScalar<int?>(
            $"SELECT id FROM titles WHERE tmdb_id = @key AND kind = @kind AND archived_at IS NULL AND {HasFile}",
            new { key, kind = KindText(kind) });
    }

    /// <summary>The archived title with this source key and kind. Null when there is none.</summary>
    public int? ArchivedId(int key, TitleKind kind)
    {
        using var connection = db.Open();
        return connection.ExecuteScalar<int?>(
            "SELECT id FROM titles WHERE tmdb_id = @key AND kind = @kind AND archived_at IS NOT NULL", new { key, kind = KindText(kind) });
    }

    /// <summary>The titles keyed by their IMDb number: the ones a source other than TMDB found.</summary>
    public IReadOnlyList<(int Key, TitleKind Kind)> ImdbKeyed()
    {
        using var connection = db.Open();
        return connection.Query<(long TmdbId, string Kind)>("SELECT tmdb_id, kind FROM titles WHERE tmdb_id < 0 ORDER BY id")
            .Select(r => ((int)r.TmdbId, ParseKind(r.Kind)))
            .ToList();
    }

    /// <summary>Every kept title that has a source key (TMDB's, or an IMDb number), the ones without files too.</summary>
    public IReadOnlyList<(int Key, TitleKind Kind)> Keyed()
    {
        using var connection = db.Open();
        return connection.Query<(long TmdbId, string Kind)>("SELECT tmdb_id, kind FROM titles WHERE tmdb_id IS NOT NULL ORDER BY id")
            .Select(r => ((int)r.TmdbId, ParseKind(r.Kind)))
            .ToList();
    }

    /// <summary>The library shows that have a source key (TMDB's, or an IMDb number), with their library ids.</summary>
    public IReadOnlyList<(int TitleId, int Key)> KeyedShows()
    {
        using var connection = db.Open();
        return connection.Query<(long Id, long Key)>(
                "SELECT id, tmdb_id FROM titles WHERE kind = 'show' AND tmdb_id IS NOT NULL ORDER BY id")
            .Select(r => ((int)r.Id, (int)r.Key))
            .ToList();
    }

    /// <summary>The stored genres and people of a title. Null when it has none or is not stored.</summary>
    public TitleFacts? Facts(int tmdbId, TitleKind kind)
    {
        using var connection = db.Open();
        return FactsJson.Read(connection.QuerySingleOrDefault<string?>(
            "SELECT facts FROM titles WHERE tmdb_id = @tmdbId AND kind = @kind", new { tmdbId, kind = KindText(kind) }));
    }

    /// <summary>
    /// Adds a title that has no TMDB id yet, named after the file. Always a new row: the caller decides which
    /// files share one, because only it knows the folder and show folder they came from.
    /// </summary>
    public int UpsertProvisional(string name, TitleKind kind, int? year)
    {
        using var connection = db.Open();
        return connection.ExecuteScalar<int>(
            "INSERT INTO titles(tmdb_id, kind, name, year) VALUES (NULL, @kind, @name, @year) RETURNING id",
            new { kind = KindText(kind), name, year });
    }

    /// <summary>
    /// Stores the season for files matched to <paramref name="matched"/>: every episode its source lists, or the matched
    /// ones themselves when it lists none (<see cref="SeasonDetails.IsUnlisted"/>). One of those that is already stored
    /// keeps what it has, and takes the name when it has none.
    /// </summary>
    public void StoreSeason(int titleId, SeasonDetails season, IEnumerable<EpisodeDetails> matched)
    {
        if (!season.IsUnlisted)
        {
            UpsertEpisodes(titleId, season);
            return;
        }

        using var connection = db.Open();
        using var transaction = connection.BeginTransaction();
        foreach (var e in matched.Where(e => e.Season == season.Season))
        {
            connection.Execute(
                """
                INSERT INTO episodes(title_id, season, number, name) VALUES (@titleId, @Season, @Number, @Name)
                ON CONFLICT(title_id, season, number) DO UPDATE SET name = excluded.name WHERE coalesce(episodes.name, '') = ''
                """,
                new { titleId, e.Season, e.Number, e.Name },
                transaction);
        }

        transaction.Commit();
    }

    /// <summary>
    /// The archived provisional title with no file that has this name (compared normalized), kind and year. It has no
    /// source key a new file could be matched to it by. Null when there is none.
    /// </summary>
    public int? ArchivedProvisional(string name, TitleKind kind, int? year)
    {
        var wanted = TitleNormalizer.Normalize(name);
        using var connection = db.Open();
        return connection.Query<(long Id, string Name)>(
                """
                SELECT id, name FROM titles t
                WHERE tmdb_id IS NULL AND archived_at IS NOT NULL AND kind = @kind AND year IS @year
                  AND NOT EXISTS (SELECT 1 FROM file_titles f WHERE f.title_id = t.id)
                ORDER BY archived_at DESC
                """,
                new { kind = KindText(kind), year })
            .Where(t => TitleNormalizer.Normalize(t.Name) == wanted)
            .Select(t => (int?)t.Id)
            .FirstOrDefault();
    }

    /// <summary>The provisional shows some account marked watched as a whole.</summary>
    public IReadOnlyList<int> MarkedProvisional()
    {
        using var connection = db.Open();
        return connection.Query<int>(
            "SELECT DISTINCT t.id FROM titles t JOIN title_watched w ON w.title_id = t.id WHERE t.tmdb_id IS NULL AND t.kind = 'show'").ToList();
    }

    /// <summary>Stores every episode of the season, refreshing the ones already there.</summary>
    public void UpsertEpisodes(int titleId, SeasonDetails season)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction();
        foreach (var e in season.Episodes)
        {
            connection.Execute(
                """
                INSERT INTO episodes(title_id, season, number, name, runtime_min, air_date)
                VALUES (@titleId, @Season, @Number, @Name, @RuntimeMin, @airDate)
                ON CONFLICT(title_id, season, number) DO UPDATE SET
                    name = excluded.name, runtime_min = excluded.runtime_min, air_date = excluded.air_date
                """,
                new
                {
                    titleId,
                    e.Season,
                    e.Number,
                    e.Name,
                    e.RuntimeMin,
                    airDate = e.AirDate?.ToString(DateFormat, CultureInfo.InvariantCulture),
                },
                transaction);
        }

        transaction.Commit();
    }

    public TitleRow? Get(int id)
    {
        using var connection = db.Open();
        return connection.QuerySingleOrDefault<Row>($"{Select} WHERE id = @id", new { id })?.ToRow();
    }

    public TitleRow? ByTmdb(int tmdbId, TitleKind kind)
    {
        using var connection = db.Open();
        return connection.QuerySingleOrDefault<Row>(
            $"{Select} WHERE tmdb_id = @tmdbId AND kind = @kind", new { tmdbId, kind = KindText(kind) })?.ToRow();
    }

    /// <summary>The stored episodes of one season, or null when none were stored.</summary>
    public SeasonDetails? GetSeason(int titleId, int season)
    {
        using var connection = db.Open();
        var rows = connection.Query<EpisodeRow>(
            "SELECT season, number, name, runtime_min AS RuntimeMin, air_date AS AirDate FROM episodes " +
            "WHERE title_id = @titleId AND season = @season ORDER BY number",
            new { titleId, season }).ToList();
        if (rows.Count == 0) return null;

        return new SeasonDetails(season, rows.Select(r => new EpisodeDetails(
            (int)r.Season,
            (int)r.Number,
            r.Name ?? "",
            (int?)r.RuntimeMin,
            r.AirDate is null ? null : DateOnly.ParseExact(r.AirDate, DateFormat, CultureInfo.InvariantCulture))).ToList());
    }

    /// <summary>Every stored episode of a title, by season and number.</summary>
    public IReadOnlyList<StoredEpisode> Episodes(int titleId)
    {
        using var connection = db.Open();
        return connection.Query<EpisodeRow>(
                "SELECT id, season, number, name, runtime_min AS RuntimeMin, air_date AS AirDate FROM episodes " +
                "WHERE title_id = @titleId ORDER BY season, number", new { titleId })
            .Select(r => new StoredEpisode((int)r.Id, (int)r.Season, (int)r.Number, r.Name, (int?)r.RuntimeMin, r.AirDate))
            .ToList();
    }

    /// <summary>
    /// The regular episodes (season above 0) of every title that come out from the first day to the last, both
    /// included, by day, season and number.
    /// </summary>
    public IReadOnlyList<(int TitleId, int Id, int Season, int Number, DateOnly Day)> EpisodesBetween(DateOnly first, DateOnly last)
    {
        using var connection = db.Open();
        return connection.Query<(long TitleId, long Id, long Season, long Number, string AirDate)>(
                "SELECT title_id, id, season, number, air_date FROM episodes " +
                "WHERE season > 0 AND air_date BETWEEN @first AND @last ORDER BY air_date, season, number",
                new
                {
                    first = first.ToString(DateFormat, CultureInfo.InvariantCulture),
                    last = last.ToString(DateFormat, CultureInfo.InvariantCulture),
                })
            .Select(r => ((int)r.TitleId, (int)r.Id, (int)r.Season, (int)r.Number,
                DateOnly.ParseExact(r.AirDate, DateFormat, CultureInfo.InvariantCulture)))
            .ToList();
    }

    /// <summary>The stored season numbers of a title, ascending.</summary>
    public IReadOnlyList<int> StoredSeasons(int titleId)
    {
        using var connection = db.Open();
        return connection.Query<int>(
            "SELECT DISTINCT season FROM episodes WHERE title_id = @titleId ORDER BY season", new { titleId }).ToList();
    }

    /// <summary>
    /// Sets both ratings of the stored titles with these ids and kinds, and which one is shown first under
    /// <paramref name="lead"/>. A title that is not stored is skipped.
    /// </summary>
    public void SetRatings(IEnumerable<(int TmdbId, TitleKind Kind, double? Tmdb, double? Imdb)> ratings, RatingSource lead)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction();
        foreach (var (tmdbId, kind, tmdb, imdb) in ratings)
        {
            var shown = RatingProjection.Pick(tmdb, imdb, lead);
            connection.Execute(
                """
                UPDATE titles SET rating = @rating, rating_source = @source, tmdb_rating = @tmdb, imdb_rating = @imdb
                WHERE tmdb_id = @tmdbId AND kind = @kind
                """,
                new { rating = shown?.Value, source = SourceText(shown?.Source), tmdb, imdb, tmdbId, kind = KindText(kind) },
                transaction);
        }

        transaction.Commit();
    }

    internal static string? SourceText(RatingSource? source) => source switch
    {
        RatingSource.Tmdb => "tmdb",
        RatingSource.Imdb => "imdb",
        _ => null,
    };

    internal static RatingSource? ParseSource(string? text) => text switch
    {
        "tmdb" => RatingSource.Tmdb,
        "imdb" => RatingSource.Imdb,
        _ => null,
    };

    /// <summary>Row ids of the given (season, number) episodes of a title. Ones that are not stored are left out.</summary>
    public IReadOnlyList<int> EpisodeIds(int titleId, IEnumerable<(int Season, int Number)> episodes)
    {
        using var connection = db.Open();
        var ids = new List<int>();
        foreach (var (season, number) in episodes)
        {
            var id = connection.ExecuteScalar<long?>(
                "SELECT id FROM episodes WHERE title_id = @titleId AND season = @season AND number = @number",
                new { titleId, season, number });
            if (id is { } found) ids.Add((int)found);
        }

        return ids;
    }

    /// <summary>Every provisional title with each file linked to it, so a run can share them again.</summary>
    public IReadOnlyList<ProvisionalLink> ProvisionalLinks()
    {
        using var connection = db.Open();
        return connection.Query<LinkRow>(
                """
                SELECT t.id AS TitleId, t.kind AS Kind, f.folder_id AS FolderId, f.parsed_json AS ParsedJson
                FROM titles t
                JOIN file_titles ft ON ft.title_id = t.id
                JOIN files f ON f.id = ft.file_id
                WHERE t.tmdb_id IS NULL
                """)
            .Select(r => new ProvisionalLink((int)r.TitleId, ParseKind(r.Kind), (int)r.FolderId, ParsedJson.Deserialize(r.ParsedJson)))
            .ToList();
    }

    /// <summary>The links from titles (<c>ft</c>) to their files (<c>f</c>), without the files that wait in Needs review.</summary>
    internal const string ReviewedFiles = $"file_titles ft JOIN files f ON f.id = ft.file_id AND NOT {FileStore.Waits}";

    /// <summary>A title the library or the Archive has a file of. One whose files all wait in Needs review isn't in the library yet.</summary>
    internal const string HasFile = $"EXISTS (SELECT 1 FROM {ReviewedFiles} WHERE ft.title_id = titles.id)";

    /// <summary>A title that is neither saved nor in a collection, by any account.</summary>
    internal const string Unlisted =
        """
        NOT EXISTS (SELECT 1 FROM watchlist WHERE title_id = titles.id)
          AND NOT EXISTS (SELECT 1 FROM collection_titles WHERE title_id = titles.id)
        """;

    /// <summary><see cref="Unlisted"/>, and with no file: nowhere but in the Archive would it show.</summary>
    private const string Unplaced =
        $"""
        NOT EXISTS (SELECT 1 FROM file_titles WHERE title_id = titles.id)
          AND {Unlisted}
        """;

    /// <summary>
    /// <see cref="Unplaced"/>, and with no match rule and no watch history of any account either. Changes that say
    /// nothing about history leave a title that has some. What asks first and says the history goes
    /// (<see cref="ArchiveStore"/>) deletes it before.
    /// </summary>
    internal const string Unused =
        $"""
        {Unplaced}
          AND NOT EXISTS (SELECT 1 FROM match_rules WHERE title_id = titles.id)
          AND NOT EXISTS (SELECT 1 FROM title_watched WHERE title_id = titles.id)
          AND NOT EXISTS (SELECT 1 FROM episode_watched w JOIN episodes e ON e.id = w.episode_id WHERE e.title_id = titles.id)
        """;

    private const string Unkept = $"archived_at IS NULL AND {Unused}";

    /// <summary>
    /// Deletes the provisional titles nothing keeps any more. Its episodes, order, dismissals and track choices go with
    /// it. A title with a source key is deleted only by <see cref="DeleteUnkept"/>, for the titles that just lost a
    /// place: identification stores such a title before it links the file, so a sweep could delete it in between.
    /// </summary>
    public void DeleteUnkeptProvisional()
    {
        using var connection = db.Open();
        DeleteUnkeptProvisional(connection, null);
    }

    /// <summary><see cref="DeleteUnkeptProvisional()"/> inside the caller's transaction.</summary>
    internal static void DeleteUnkeptProvisional(SqliteConnection connection, SqliteTransaction? transaction) =>
        connection.Execute($"DELETE FROM titles WHERE tmdb_id IS NULL AND {Unkept}", transaction: transaction);

    /// <summary>Deletes those of the titles that nothing keeps any more, inside the caller's transaction.</summary>
    internal static void DeleteUnkept(SqliteConnection connection, SqliteTransaction transaction, IEnumerable<int> titleIds) =>
        connection.Execute($"DELETE FROM titles WHERE id IN @titleIds AND {Unkept}", new { titleIds }, transaction);

    internal static string KindText(TitleKind kind) => kind == TitleKind.Show ? "show" : "movie";

    internal static TitleKind ParseKind(string text) => text == "show" ? TitleKind.Show : TitleKind.Movie;

    private sealed class Row
    {
        public long Id { get; set; }
        public long? TmdbId { get; set; }
        public string Kind { get; set; } = "";
        public string Name { get; set; } = "";
        public long? Year { get; set; }
        public long? EndYear { get; set; }
        public string? Overview { get; set; }
        public double? Rating { get; set; }
        public string? PosterPath { get; set; }
        public string? FetchedAt { get; set; }
        public double? TmdbRating { get; set; }
        public double? ImdbRating { get; set; }
        public string? RatingSource { get; set; }

        public TitleRow ToRow() => new(
            (int)Id, (int?)TmdbId, ParseKind(Kind), Name, (int?)Year, (int?)EndYear, Overview, Rating, PosterPath,
            FetchedAt is null ? null : FileStore.ParseTime(FetchedAt),
            TmdbRating: TmdbRating, ImdbRating: ImdbRating, RatingFrom: ParseSource(RatingSource));
    }

    private sealed class EpisodeRow
    {
        public long Id { get; set; }
        public long Season { get; set; }
        public long Number { get; set; }
        public string? Name { get; set; }
        public long? RuntimeMin { get; set; }
        public string? AirDate { get; set; }
    }

    private sealed class LinkRow
    {
        public long TitleId { get; set; }
        public string Kind { get; set; } = "";
        public long FolderId { get; set; }
        public string ParsedJson { get; set; } = "";
    }
}
