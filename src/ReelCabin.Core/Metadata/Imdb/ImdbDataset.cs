using System.Globalization;
using System.IO.Compression;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Metadata.Imdb;

/// <param name="DataDate">When IMDb last changed the files the data was read from.</param>
/// <param name="Titles">Rated titles that are not episodes.</param>
/// <param name="Episodes">Rated episodes with a season and an episode number.</param>
public sealed record ImdbDatasetInfo(DateTimeOffset DataDate, int Titles, int Episodes);

/// <summary>
/// IMDb's ratings on this PC, read from the files IMDb publishes for personal and non-commercial use
/// (<c>title.ratings.tsv.gz</c>, <c>title.episode.tsv.gz</c> and <c>title.basics.tsv.gz</c>). Kept in a database of its
/// own, so it can be loaded again or removed without touching the library. Only what has a rating is kept: a title by
/// its IMDb number, an episode by its show's number, season and episode with its title and year. Asking it costs no
/// request and it has no limit.
/// </summary>
public sealed class ImdbDataset : IRatingLookup
{
    /// <summary>The line IMDb asks to be shown wherever its data is used.</summary>
    public const string Credit = "Information courtesy of IMDb (https://www.imdb.com). Used with permission.";

    private const string DateKey = "data_date";
    private const string TitlesKey = "titles";
    private const string EpisodesKey = "episodes";

    private readonly string _path;
    private readonly string _connection;
    private readonly Lock _gate = new();
    private ImdbDatasetInfo? _info;
    private bool _read;
    private bool _created;

    public ImdbDataset(string path)
    {
        _path = path;
        _connection = new SqliteConnectionStringBuilder { DataSource = path }.ToString();
    }

    /// <summary>Raised after the data was loaded or removed, on the thread that did it.</summary>
    public event Action? Changed;

    /// <summary>What is loaded. Null when nothing is.</summary>
    public ImdbDatasetInfo? Info
    {
        get
        {
            lock (_gate)
            {
                if (_read) return _info;
            }

            var info = ReadInfo();
            lock (_gate)
            {
                _info = info;
                _read = true;
                return info;
            }
        }
    }

    public bool IsLoaded => Info is not null;

    /// <summary>The rating of a title. Null when the data has none for it or nothing is loaded.</summary>
    public ImdbRating? Title(string imdbId)
    {
        if (!IsLoaded || Number(imdbId) is not { } id) return null;

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT rating, votes FROM titles WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        using var reader = command.ExecuteReader();
        return reader.Read() ? new ImdbRating(reader.GetDouble(0), reader.GetInt32(1)) { From = ImdbOrigin.File } : null;
    }

    // Only use the absolute numbers supplied by the provider. Never infer an offset from
    // episode counts: specials, missing episodes and split seasons make that unsafe.
    public IReadOnlyDictionary<int, ImdbRating>? AbsoluteRatings(string showImdbId, SeasonDetails details)
    {
        if (details.Season <= 1 || details.Episodes.Count == 0 || !IsLoaded || Number(showImdbId) is not { } show) return null;
        var first = details.Episodes.Min(e => e.Number);
        if (first <= 1 || details.Episodes.Any(e => e.ImdbEpisode is not null || e.Season != details.Season)) return null;

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT episode, rating, votes FROM episodes
            WHERE show = $show AND season = 1 AND episode BETWEEN $first AND $last
              AND NOT EXISTS (SELECT 1 FROM episodes WHERE show = $show AND season > 1)
              AND EXISTS (SELECT 1 FROM episodes WHERE show = $show AND season = 1 AND episode = $first - 1)
            """;
        command.Parameters.AddWithValue("$show", show);
        command.Parameters.AddWithValue("$first", first);
        command.Parameters.AddWithValue("$last", details.Episodes.Max(e => e.Number));
        using var reader = command.ExecuteReader();
        var found = new Dictionary<int, ImdbRating>();
        while (reader.Read()) found[reader.GetInt32(0)] = new ImdbRating(reader.GetDouble(1), reader.GetInt32(2)) { From = ImdbOrigin.File };
        return details.Episodes.Any(e => found.ContainsKey(e.Number)) ? found : null;
    }

    /// <summary>The rated episodes of one season, by episode number. Empty when there are none or nothing is loaded.</summary>
    public IReadOnlyDictionary<int, ImdbRating> Season(string showImdbId, int season)
    {
        var found = new Dictionary<int, ImdbRating>();
        if (!IsLoaded || Number(showImdbId) is not { } show) return found;

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT episode, rating, votes FROM episodes WHERE show = $show AND season = $season";
        command.Parameters.AddWithValue("$show", show);
        command.Parameters.AddWithValue("$season", season);
        using var reader = command.ExecuteReader();
        while (reader.Read()) found[reader.GetInt32(0)] = new ImdbRating(reader.GetDouble(1), reader.GetInt32(2)) { From = ImdbOrigin.File };

        return found;
    }

    /// <summary>
    /// The season with each episode placed on IMDb's by title across the whole show, and rated from there (see
    /// <see cref="ImdbSeriesMatch"/>). Null when the data holds no episode titles for the show or none matches the
    /// season, and IMDb's numbers are then taken as TMDB's.
    /// </summary>
    public SeasonDetails? Rate(string showImdbId, SeasonDetails details)
    {
        if (details.Episodes.Count == 0 || !IsLoaded || Number(showImdbId) is not { } show) return null;

        var series = SeriesEpisodes(show);
        return series.All(e => e.Title is null) || ImdbSeriesMatch.Place(details, series) is not { } placed ? null : ImdbSeriesMatch.Apply(details, placed);
    }

    // The show's rated episodes. A pack loaded before titles were kept has no titles.
    private List<ImdbSeriesEpisode> SeriesEpisodes(int show)
    {
        var found = new List<ImdbSeriesEpisode>();
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT season, episode, title, year, rating, votes FROM episodes WHERE show = $show";
        command.Parameters.AddWithValue("$show", show);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            found.Add(new ImdbSeriesEpisode(
                reader.GetInt32(0), reader.GetInt32(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetInt32(3),
                new ImdbRating(reader.GetDouble(4), reader.GetInt32(5)) { From = ImdbOrigin.File }));
        }

        return found;
    }

    Task<ImdbRating?> IRatingLookup.GetTitleAsync(string imdbId, CancellationToken ct) => Task.FromResult(Title(imdbId));

    Task<IReadOnlyDictionary<int, ImdbRating>> IRatingLookup.GetSeasonAsync(string showImdbId, int season, CancellationToken ct) =>
        Task.FromResult(Season(showImdbId, season));

    /// <summary>
    /// Replaces what is loaded with the files, in one step: a failure or a cancel part-way leaves the earlier data as it
    /// was. The streams are the gzipped files as IMDb serves them.
    /// </summary>
    /// <param name="episodesRead">Told how many bytes of the episode file were read so far.</param>
    /// <param name="basics">
    /// Opens <c>title.basics.tsv.gz</c>, which gives the episodes their titles, once the episode file is read. Without it
    /// episodes are kept by number alone.
    /// </param>
    /// <param name="basicsRead">Told how many bytes of the basics file were read so far. It is the longest.</param>
    /// <exception cref="InvalidDataException">A file is not what IMDb publishes under that name.</exception>
    public ImdbDatasetInfo Import(
        Stream ratingsGz, Stream episodesGz, DateTimeOffset dataDate, IProgress<long>? episodesRead = null, CancellationToken ct = default,
        Func<Stream>? basics = null, IProgress<long>? basicsRead = null)
    {
        var ratings = ReadRatings(ratingsGz, ct);

        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        Run(connection, transaction, "DELETE FROM titles; DELETE FROM episodes; DELETE FROM meta;");

        var (episodes, kept) = WriteEpisodes(connection, transaction, episodesGz, ratings, episodesRead, ct);
        WriteTitles(connection, transaction, ratings, ct);
        if (basics is not null)
        {
            using var basicsGz = basics();
            WriteEpisodeTitles(connection, transaction, basicsGz, kept, basicsRead, ct);
        }

        var info = new ImdbDatasetInfo(dataDate, ratings.Count, episodes);
        SetMeta(connection, transaction, DateKey, dataDate.ToString("O", CultureInfo.InvariantCulture));
        SetMeta(connection, transaction, TitlesKey, info.Titles.ToString(CultureInfo.InvariantCulture));
        SetMeta(connection, transaction, EpisodesKey, info.Episodes.ToString(CultureInfo.InvariantCulture));
        ct.ThrowIfCancellationRequested();
        transaction.Commit();

        Set(info);
        return info;
    }

    /// <summary>Forgets the loaded data and gives its disk space back.</summary>
    public void Remove()
    {
        using (var connection = Open())
        {
            using (var transaction = connection.BeginTransaction())
            {
                Run(connection, transaction, "DELETE FROM titles; DELETE FROM episodes; DELETE FROM meta;");
                transaction.Commit();
            }

            Run(connection, null, "VACUUM;");
        }

        Set(null);
    }

    private void Set(ImdbDatasetInfo? info)
    {
        lock (_gate)
        {
            _info = info;
            _read = true;
        }

        Changed?.Invoke();
    }

    // "tt0903747" is 903747. Null for anything else, which no rating is stored for.
    internal static int? Number(ReadOnlySpan<char> imdbId) =>
        imdbId.Length > 2 && imdbId.StartsWith("tt", StringComparison.Ordinal)
        && int.TryParse(imdbId[2..], NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            ? number
            : null;

    // title.ratings: tconst, averageRating, numVotes. A few megabytes unpacked into memory, so the episode file can be
    // read once against it.
    private static Dictionary<int, (double Rating, int Votes)> ReadRatings(Stream gz, CancellationToken ct)
    {
        var ratings = new Dictionary<int, (double, int)>(2_000_000);
        using var reader = Lines(gz);
        RequireHeader(reader, "tconst\taverageRating\tnumVotes", "title.ratings");
        while (reader.ReadLine() is { } line)
        {
            if ((ratings.Count & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();

            var span = line.AsSpan();
            var first = span.IndexOf('\t');
            var second = first < 0 ? -1 : span[(first + 1)..].IndexOf('\t');
            if (second < 0) continue;

            if (Number(span[..first]) is { } id
                && double.TryParse(span.Slice(first + 1, second), NumberStyles.Float, CultureInfo.InvariantCulture, out var rating)
                && int.TryParse(span[(first + second + 2)..], NumberStyles.None, CultureInfo.InvariantCulture, out var votes))
            {
                ratings[id] = (rating, votes);
            }
        }

        if (ratings.Count == 0) throw new InvalidDataException("The ratings file holds no ratings.");

        return ratings;
    }

    // title.episode: tconst, parentTconst, seasonNumber, episodeNumber, with \N for a number IMDb does not know. An
    // episode that is written leaves the ratings, so what stays in them is the titles. Two episodes filed under one
    // number: the one with more votes is kept. Returns the count and the place of each episode kept, by its number.
    private static (int Count, Dictionary<int, (int Show, int Season, int Episode)> Kept) WriteEpisodes(
        SqliteConnection connection, SqliteTransaction transaction, Stream gz, Dictionary<int, (double Rating, int Votes)> ratings,
        IProgress<long>? read, CancellationToken ct)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            INSERT INTO episodes(show, season, episode, rating, votes) VALUES ($show, $season, $episode, $rating, $votes)
            ON CONFLICT(show, season, episode) DO UPDATE SET rating = excluded.rating, votes = excluded.votes
            WHERE excluded.votes > episodes.votes
            """;
        var show = command.Parameters.Add("$show", SqliteType.Integer);
        var season = command.Parameters.Add("$season", SqliteType.Integer);
        var episode = command.Parameters.Add("$episode", SqliteType.Integer);
        var rating = command.Parameters.Add("$rating", SqliteType.Real);
        var votes = command.Parameters.Add("$votes", SqliteType.Integer);

        var counted = new CountingStream(gz);
        using var reader = Lines(counted);
        RequireHeader(reader, "tconst\tparentTconst\tseasonNumber\tepisodeNumber", "title.episode");
        long lines = 0;
        var winners = new Dictionary<(int Show, int Season, int Episode), (int Id, int Votes)>();
        while (reader.ReadLine() is { } line)
        {
            if ((++lines & 0xFFFF) == 0)
            {
                ct.ThrowIfCancellationRequested();
                read?.Report(counted.Count);
            }

            var parts = line.Split('\t');
            if (parts.Length < 4 || Number(parts[0]) is not { } id || Number(parts[1]) is not { } parent
                || !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var seasonNumber)
                || !int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var episodeNumber)
                || !ratings.Remove(id, out var found))
            {
                continue;
            }

            show.Value = parent;
            season.Value = seasonNumber;
            episode.Value = episodeNumber;
            rating.Value = found.Rating;
            votes.Value = found.Votes;
            command.ExecuteNonQuery();

            var place = (parent, seasonNumber, episodeNumber);
            if (!winners.TryGetValue(place, out var held) || found.Votes > held.Votes) winners[place] = (id, found.Votes);
        }

        read?.Report(counted.Count);
        using var count = connection.CreateCommand();
        count.Transaction = transaction;
        count.CommandText = "SELECT COUNT(*) FROM episodes";
        var kept = winners.ToDictionary(w => w.Value.Id, w => w.Key);
        return (Convert.ToInt32(count.ExecuteScalar(), CultureInfo.InvariantCulture), kept);
    }

    // title.basics: tconst, titleType, primaryTitle, originalTitle, isAdult, startYear, ... Only the kept episodes'
    // rows are read past the first column.
    private static void WriteEpisodeTitles(
        SqliteConnection connection, SqliteTransaction transaction, Stream gz, Dictionary<int, (int Show, int Season, int Episode)> kept,
        IProgress<long>? read, CancellationToken ct)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE episodes SET title = $title, year = $year WHERE show = $show AND season = $season AND episode = $episode";
        var title = command.Parameters.Add("$title", SqliteType.Text);
        var year = command.Parameters.Add("$year", SqliteType.Integer);
        var show = command.Parameters.Add("$show", SqliteType.Integer);
        var season = command.Parameters.Add("$season", SqliteType.Integer);
        var episode = command.Parameters.Add("$episode", SqliteType.Integer);

        var counted = new CountingStream(gz);
        using var reader = Lines(counted);
        RequireHeader(reader, "tconst\ttitleType\tprimaryTitle\toriginalTitle\tisAdult\tstartYear\tendYear\truntimeMinutes\tgenres", "title.basics");
        long lines = 0;
        while (reader.ReadLine() is { } line)
        {
            if ((++lines & 0xFFFF) == 0)
            {
                ct.ThrowIfCancellationRequested();
                read?.Report(counted.Count);
            }

            var span = line.AsSpan();
            var tab = span.IndexOf('\t');
            if (tab < 0 || Number(span[..tab]) is not { } id || !kept.TryGetValue(id, out var place)) continue;

            var parts = line.Split('\t');
            if (parts.Length < 6 || parts[2].Length == 0) continue;

            title.Value = parts[2];
            year.Value = int.TryParse(parts[5], NumberStyles.None, CultureInfo.InvariantCulture, out var started) ? started : DBNull.Value;
            show.Value = place.Show;
            season.Value = place.Season;
            episode.Value = place.Episode;
            command.ExecuteNonQuery();
        }

        read?.Report(counted.Count);
    }

    private static void WriteTitles(
        SqliteConnection connection, SqliteTransaction transaction, Dictionary<int, (double Rating, int Votes)> ratings, CancellationToken ct)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO titles(id, rating, votes) VALUES ($id, $rating, $votes)";
        var id = command.Parameters.Add("$id", SqliteType.Integer);
        var rating = command.Parameters.Add("$rating", SqliteType.Real);
        var votes = command.Parameters.Add("$votes", SqliteType.Integer);
        var written = 0;
        foreach (var (number, found) in ratings)
        {
            if ((++written & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();

            id.Value = number;
            rating.Value = found.Rating;
            votes.Value = found.Votes;
            command.ExecuteNonQuery();
        }
    }

    private static StreamReader Lines(Stream gz) => new(new GZipStream(gz, CompressionMode.Decompress, leaveOpen: true));

    private static void RequireHeader(StreamReader reader, string header, string file)
    {
        string? first;
        try
        {
            first = reader.ReadLine();
        }
        catch (InvalidDataException e)
        {
            throw new InvalidDataException($"The {file} file is not a gzip file.", e);
        }

        if (first != header) throw new InvalidDataException($"The {file} file does not start with the columns IMDb publishes.");
    }

    // A PC that never loaded the file has no database, and asking what is loaded does not make one.
    private ImdbDatasetInfo? ReadInfo()
    {
        if (!File.Exists(_path)) return null;

        using var connection = Open();
        var meta = new Dictionary<string, string>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT key, value FROM meta";
            using var reader = command.ExecuteReader();
            while (reader.Read()) meta[reader.GetString(0)] = reader.GetString(1);
        }

        return meta.TryGetValue(DateKey, out var date)
               && DateTimeOffset.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)
               && meta.TryGetValue(TitlesKey, out var titles) && int.TryParse(titles, CultureInfo.InvariantCulture, out var titleCount)
               && meta.TryGetValue(EpisodesKey, out var episodes) && int.TryParse(episodes, CultureInfo.InvariantCulture, out var episodeCount)
            ? new ImdbDatasetInfo(at, titleCount, episodeCount)
            : null;
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connection);
        connection.Open();
        if (Volatile.Read(ref _created)) return connection;

        Run(connection, null,
            """
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS titles (
                id     INTEGER PRIMARY KEY,
                rating REAL    NOT NULL,
                votes  INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS episodes (
                show    INTEGER NOT NULL,
                season  INTEGER NOT NULL,
                episode INTEGER NOT NULL,
                rating  REAL    NOT NULL,
                votes   INTEGER NOT NULL,
                title   TEXT,
                year    INTEGER,
                PRIMARY KEY (show, season, episode)
            ) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
            """);
        AddTitleColumns(connection);
        Volatile.Write(ref _created, true);
        return connection;
    }

    // A pack loaded before episode titles were kept gets the columns empty, and the next download fills them.
    private static void AddTitleColumns(SqliteConnection connection)
    {
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT COUNT(*) FROM pragma_table_info('episodes') WHERE name = 'title'";
            if (Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture) > 0) return;
        }

        Run(connection, null, "ALTER TABLE episodes ADD COLUMN title TEXT; ALTER TABLE episodes ADD COLUMN year INTEGER;");
    }

    private static void SetMeta(SqliteConnection connection, SqliteTransaction transaction, string key, string value)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT OR REPLACE INTO meta(key, value) VALUES ($key, $value)";
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", value);
        command.ExecuteNonQuery();
    }

    private static void Run(SqliteConnection connection, SqliteTransaction? transaction, string sql)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    // Counts the packed bytes as they are read, which is what a download's length is given in.
    private sealed class CountingStream(Stream inner) : Stream
    {
        public long Count { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => Count;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = inner.Read(buffer, offset, count);
            Count += read;
            return read;
        }

        public override int Read(Span<byte> buffer)
        {
            var read = inner.Read(buffer);
            Count += read;
            return read;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
