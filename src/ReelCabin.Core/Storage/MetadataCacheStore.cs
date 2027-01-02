using System.Text.Json;
using System.Text.Json.Serialization;
using ReelCabin.Core.Metadata;
using Dapper;

namespace ReelCabin.Core.Storage;

/// <summary>
/// Which cache a stored answer belongs to. <see cref="Library"/> holds titles that are in the library and is never
/// pruned. <see cref="Search"/> holds titles only looked at through search and expires after a day.
/// </summary>
public enum CacheScope { Library, Search }

/// <param name="FetchedAt">When the details came from TMDB.</param>
/// <param name="ImdbFetchedAt">When the IMDb rating was looked up, even if IMDb had none. Null if it never was.</param>
public sealed record CachedTitle(TitleDetails Details, DateTimeOffset FetchedAt, DateTimeOffset? ImdbFetchedAt);

public sealed record CachedSeason(SeasonDetails Details, DateTimeOffset FetchedAt, DateTimeOffset? ImdbFetchedAt);

/// <summary>Where the stored copy of a kept title, or of one season of a show, belongs.</summary>
/// <param name="Season">Null for the title itself.</param>
public sealed record StoredCopy(int TitleId, int Key, TitleKind Kind, int? Season);

/// <summary>
/// What TMDB and OMDb answered, kept as the models the app uses. These rows are separate from the library's
/// <c>titles</c> and <c>episodes</c>, so a title opened from search never shows up in the library.
/// </summary>
public sealed class MetadataCacheStore(LibraryDatabase db, TimeProvider? timeProvider = null)
{
    public static readonly TimeSpan SearchLifetime = TimeSpan.FromDays(1);

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    public CachedTitle? GetTitle(CacheScope scope, int tmdbId, TitleKind kind)
    {
        using var connection = db.Open();
        var row = connection.QuerySingleOrDefault<Row>(
            "SELECT json, fetched_at AS FetchedAt, imdb_fetched_at AS ImdbFetchedAt FROM title_cache " +
            "WHERE scope = @scope AND kind = @kind AND tmdb_id = @tmdbId",
            new { scope = ScopeText(scope), kind = TitleStore.KindText(kind), tmdbId });
        if (row is null) return null;

        var fetched = ParseTime(row.FetchedAt);
        var details = JsonSerializer.Deserialize<TitleDetails>(row.Json, Json)!;
        return new CachedTitle(details with { FetchedAt = fetched }, fetched, row.ImdbFetchedAt is null ? null : ParseTime(row.ImdbFetchedAt));
    }

    public void PutTitle(CacheScope scope, TitleDetails details, DateTimeOffset fetchedAt, DateTimeOffset? imdbFetchedAt)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction();
        if (scope == CacheScope.Search) DeleteExpiredSearch(connection, transaction);

        connection.Execute(
            """
            INSERT INTO title_cache(scope, kind, tmdb_id, json, fetched_at, imdb_fetched_at)
            VALUES (@scope, @kind, @tmdbId, @json, @fetchedAt, @imdbFetchedAt)
            ON CONFLICT(scope, kind, tmdb_id) DO UPDATE SET
                json = excluded.json, fetched_at = excluded.fetched_at, imdb_fetched_at = excluded.imdb_fetched_at
            """,
            new
            {
                scope = ScopeText(scope),
                kind = TitleStore.KindText(details.Kind),
                tmdbId = details.TmdbId,
                json = JsonSerializer.Serialize(details with { FetchedAt = null }, Json),
                fetchedAt = FileStore.FormatTime(fetchedAt),
                imdbFetchedAt = imdbFetchedAt is { } at ? FileStore.FormatTime(at) : null,
            },
            transaction);
        transaction.Commit();
    }

    public CachedSeason? GetSeason(CacheScope scope, int showTmdbId, int season)
    {
        using var connection = db.Open();
        var row = connection.QuerySingleOrDefault<Row>(
            "SELECT json, fetched_at AS FetchedAt, imdb_fetched_at AS ImdbFetchedAt FROM season_cache " +
            "WHERE scope = @scope AND tmdb_id = @showTmdbId AND season = @season",
            new { scope = ScopeText(scope), showTmdbId, season });
        if (row is null) return null;

        return new CachedSeason(
            JsonSerializer.Deserialize<SeasonDetails>(row.Json, Json)!,
            ParseTime(row.FetchedAt),
            row.ImdbFetchedAt is null ? null : ParseTime(row.ImdbFetchedAt));
    }

    public void PutSeason(CacheScope scope, int showTmdbId, SeasonDetails details, DateTimeOffset fetchedAt, DateTimeOffset? imdbFetchedAt)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction();
        if (scope == CacheScope.Search) DeleteExpiredSearch(connection, transaction);

        connection.Execute(
            """
            INSERT INTO season_cache(scope, tmdb_id, season, json, fetched_at, imdb_fetched_at)
            VALUES (@scope, @showTmdbId, @season, @json, @fetchedAt, @imdbFetchedAt)
            ON CONFLICT(scope, tmdb_id, season) DO UPDATE SET
                json = excluded.json, fetched_at = excluded.fetched_at, imdb_fetched_at = excluded.imdb_fetched_at
            """,
            new
            {
                scope = ScopeText(scope),
                showTmdbId,
                season = details.Season,
                json = JsonSerializer.Serialize(details with { RatingsIssue = null }, Json),
                fetchedAt = FileStore.FormatTime(fetchedAt),
                imdbFetchedAt = imdbFetchedAt is { } at ? FileStore.FormatTime(at) : null,
            },
            transaction);
        transaction.Commit();
    }

    /// <summary>The show's stored numbering and when it was fetched, or null.</summary>
    public (ShowNumbering Numbering, DateTimeOffset FetchedAt)? GetNumbering(int showTmdbId)
    {
        using var connection = db.Open();
        var row = connection.QuerySingleOrDefault<Row>(
            "SELECT json, fetched_at AS FetchedAt FROM numbering_cache WHERE tmdb_id = @showTmdbId", new { showTmdbId });
        return row is null ? null : (JsonSerializer.Deserialize<ShowNumbering>(row.Json, Json)!, ParseTime(row.FetchedAt));
    }

    public void PutNumbering(int showTmdbId, ShowNumbering numbering, DateTimeOffset fetchedAt)
    {
        using var connection = db.Open();
        connection.Execute(
            """
            INSERT INTO numbering_cache(tmdb_id, json, fetched_at) VALUES (@showTmdbId, @json, @fetchedAt)
            ON CONFLICT(tmdb_id) DO UPDATE SET json = excluded.json, fetched_at = excluded.fetched_at
            """,
            new { showTmdbId, json = JsonSerializer.Serialize(numbering, Json), fetchedAt = FileStore.FormatTime(fetchedAt) });
    }

    /// <summary>The cached season numbers of a show, ascending.</summary>
    public IReadOnlyList<int> CachedSeasonNumbers(CacheScope scope, int showTmdbId)
    {
        using var connection = db.Open();
        return connection.Query<int>(
            "SELECT season FROM season_cache WHERE scope = @scope AND tmdb_id = @showTmdbId ORDER BY season",
            new { scope = ScopeText(scope), showTmdbId }).ToList();
    }

    public IReadOnlyList<CachedTitle> AllTitles(CacheScope scope)
    {
        using var connection = db.Open();
        return connection.Query<Row>(
                "SELECT json, fetched_at AS FetchedAt, imdb_fetched_at AS ImdbFetchedAt FROM title_cache WHERE scope = @scope",
                new { scope = ScopeText(scope) })
            .Select(row =>
            {
                var fetched = ParseTime(row.FetchedAt);
                return new CachedTitle(JsonSerializer.Deserialize<TitleDetails>(row.Json, Json)! with { FetchedAt = fetched },
                    fetched, row.ImdbFetchedAt is null ? null : ParseTime(row.ImdbFetchedAt));
            })
            .ToList();
    }

    /// <summary>The kept titles, and the seasons of kept shows, whose copy is from before <paramref name="cutoff"/>, oldest first.</summary>
    public IReadOnlyList<StoredCopy> FetchedBefore(DateTimeOffset cutoff)
    {
        using var connection = db.Open();
        return connection.Query<(long TitleId, long Key, string Kind, long? Season)>(
                """
                SELECT t.id, c.tmdb_id, c.kind, NULL AS season, c.fetched_at AS fetched
                FROM title_cache c JOIN titles t ON t.tmdb_id = c.tmdb_id AND t.kind = c.kind
                WHERE c.scope = 'library' AND c.fetched_at < @cutoff
                UNION ALL
                SELECT t.id, s.tmdb_id, t.kind, s.season, s.fetched_at
                FROM season_cache s JOIN titles t ON t.tmdb_id = s.tmdb_id AND t.kind = 'show'
                WHERE s.scope = 'library' AND s.fetched_at < @cutoff
                ORDER BY fetched
                """,
                new { cutoff = FileStore.FormatTime(cutoff) })
            .Select(r => new StoredCopy((int)r.TitleId, (int)r.Key, TitleStore.ParseKind(r.Kind), (int?)r.Season))
            .ToList();
    }

    /// <summary>
    /// The library's shows (with a file, not archived) that had not ended when they were last read, and when that was,
    /// oldest first.
    /// </summary>
    public IReadOnlyList<(int Key, DateTimeOffset FetchedAt)> RunningShows()
    {
        using var connection = db.Open();
        return connection.Query<(long Key, string FetchedAt)>(
                """
                SELECT c.tmdb_id, c.fetched_at
                FROM title_cache c JOIN titles t ON t.tmdb_id = c.tmdb_id AND t.kind = c.kind
                WHERE c.scope = 'library' AND c.kind = 'show' AND t.archived_at IS NULL
                  AND EXISTS (SELECT 1 FROM file_titles f WHERE f.title_id = t.id)
                  AND json_valid(c.json) AND COALESCE(json_extract(c.json, '$.ongoing'), 1)
                ORDER BY c.fetched_at
                """)
            .Select(r => ((int)r.Key, ParseTime(r.FetchedAt)))
            .ToList();
    }

    /// <summary>How many titles and seasons the library scope holds, and how many of them were fetched since.</summary>
    public (int All, int Recent) CountFetchedSince(DateTimeOffset since)
    {
        using var connection = db.Open();
        var (all, recent) = connection.QuerySingle<(long, long)>(
            """
            SELECT COUNT(*), COALESCE(SUM(fetched_at >= @since), 0) FROM (
                SELECT fetched_at FROM title_cache WHERE scope = 'library'
                UNION ALL
                SELECT fetched_at FROM season_cache WHERE scope = 'library')
            """,
            new { since = FileStore.FormatTime(since) });
        return ((int)all, (int)recent);
    }

    /// <summary>
    /// Deletes the library-scope copies from before <paramref name="cutoff"/> that no kept title uses any more, and the
    /// numberings from before it, which are fetched again when a show needs one.
    /// </summary>
    public void DeleteUnusedBefore(DateTimeOffset cutoff)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction();
        connection.Execute(
            """
            DELETE FROM title_cache WHERE scope = 'library' AND fetched_at < @cutoff
                AND NOT EXISTS (SELECT 1 FROM titles t WHERE t.tmdb_id = title_cache.tmdb_id AND t.kind = title_cache.kind);
            DELETE FROM season_cache WHERE scope = 'library' AND fetched_at < @cutoff
                AND NOT EXISTS (SELECT 1 FROM titles t WHERE t.tmdb_id = season_cache.tmdb_id AND t.kind = 'show');
            DELETE FROM numbering_cache WHERE fetched_at < @cutoff
            """,
            new { cutoff = FileStore.FormatTime(cutoff) }, transaction);
        transaction.Commit();
    }

    /// <summary>
    /// A title joined the library: its search-scope row, and its seasons when it is a show, move to the library scope
    /// and replace whatever the library scope held for it.
    /// </summary>
    public void Promote(int tmdbId, TitleKind kind)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction();
        var kindText = TitleStore.KindText(kind);

        connection.Execute(
            """
            INSERT OR REPLACE INTO title_cache(scope, kind, tmdb_id, json, fetched_at, imdb_fetched_at)
                SELECT 'library', kind, tmdb_id, json, fetched_at, imdb_fetched_at FROM title_cache
                WHERE scope = 'search' AND kind = @kindText AND tmdb_id = @tmdbId;
            DELETE FROM title_cache WHERE scope = 'search' AND kind = @kindText AND tmdb_id = @tmdbId
            """,
            new { kindText, tmdbId }, transaction);

        if (kind == TitleKind.Show)
        {
            connection.Execute(
                """
                INSERT OR REPLACE INTO season_cache(scope, tmdb_id, season, json, fetched_at, imdb_fetched_at)
                    SELECT 'library', tmdb_id, season, json, fetched_at, imdb_fetched_at FROM season_cache
                    WHERE scope = 'search' AND tmdb_id = @tmdbId;
                DELETE FROM season_cache WHERE scope = 'search' AND tmdb_id = @tmdbId
                """,
                new { tmdbId }, transaction);
        }

        transaction.Commit();
    }

    private void DeleteExpiredSearch(Microsoft.Data.Sqlite.SqliteConnection connection, Microsoft.Data.Sqlite.SqliteTransaction transaction)
    {
        var cutoff = FileStore.FormatTime(_time.GetUtcNow() - SearchLifetime);
        connection.Execute("DELETE FROM title_cache WHERE scope = 'search' AND fetched_at < @cutoff", new { cutoff }, transaction);
        connection.Execute("DELETE FROM season_cache WHERE scope = 'search' AND fetched_at < @cutoff", new { cutoff }, transaction);
    }

    private static string ScopeText(CacheScope scope) => scope == CacheScope.Library ? "library" : "search";

    private static DateTimeOffset ParseTime(string text) => new(FileStore.ParseTime(text), TimeSpan.Zero);

    private sealed class Row
    {
        public string Json { get; set; } = "";
        public string FetchedAt { get; set; } = "";
        public string? ImdbFetchedAt { get; set; }
    }
}
