using System.Globalization;
using System.Text.Json;
using ReelCabin.Core.Metadata;
using Dapper;

namespace ReelCabin.Core.Storage;

/// <summary>
/// What a source other than the one a title is read from answered for it. Kept for <see cref="Lifetime"/>, so a
/// source that fills a gap in a title is asked once in that time and not at every refresh.
/// </summary>
public sealed class SourceAnswerStore(LibraryDatabase db, TimeProvider? timeProvider = null)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(30);

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    /// <summary>The source's answer for the title. Null when there is none or it is older than <see cref="Lifetime"/>.</summary>
    public TitleDetails? Get(int key, TitleKind kind, TitleSource source)
    {
        using var connection = db.Open();
        var json = connection.ExecuteScalar<string?>(
            "SELECT json FROM source_answers WHERE kind = @kind AND key = @key AND source = @source AND fetched_at >= @cutoff",
            new { kind = TitleStore.KindText(kind), key, source = source.ToString(), cutoff = Cutoff() });
        return json is null ? null : JsonSerializer.Deserialize<TitleDetails>(json, MetadataCacheStore.Json);
    }

    /// <summary>Stores the answer in place of the one before, and removes every answer older than <see cref="Lifetime"/>.</summary>
    public void Put(int key, TitleKind kind, TitleSource source, TitleDetails answer) =>
        Write(TitleStore.KindText(kind), key, source.ToString(),
            JsonSerializer.Serialize(answer with { FetchedAt = null }, MetadataCacheStore.Json));

    /// <summary>
    /// The episode ratings the source sent for one season of a show, by episode number. Null when there is no answer
    /// younger than <paramref name="maxAge"/> (at most <see cref="Lifetime"/>).
    /// </summary>
    public IReadOnlyDictionary<int, double>? GetSeason(int showKey, int season, TitleSource source, TimeSpan maxAge)
    {
        using var connection = db.Open();
        var cutoff = FileStore.FormatTime(_time.GetUtcNow() - (maxAge < Lifetime ? maxAge : Lifetime));
        var json = connection.ExecuteScalar<string?>(
            "SELECT json FROM source_answers WHERE kind = @kind AND key = @key AND source = @source AND fetched_at >= @cutoff",
            new { kind = SeasonKind, key = showKey, source = SeasonSource(source, season), cutoff });
        return json is null ? null : JsonSerializer.Deserialize<Dictionary<int, double>>(json, MetadataCacheStore.Json);
    }

    /// <summary>Stores a season's episode ratings as the source sent them, an empty answer included.</summary>
    public void PutSeason(int showKey, int season, TitleSource source, IReadOnlyDictionary<int, double> ratings) =>
        Write(SeasonKind, showKey, SeasonSource(source, season), JsonSerializer.Serialize(ratings, MetadataCacheStore.Json));

    // Season answers share the table with title answers under a kind of their own.
    private const string SeasonKind = "season";

    private static string SeasonSource(TitleSource source, int season) =>
        string.Create(CultureInfo.InvariantCulture, $"{source}:{season}");

    private void Write(string kind, int key, string source, string json)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction();
        connection.Execute("DELETE FROM source_answers WHERE fetched_at < @cutoff", new { cutoff = Cutoff() }, transaction);
        connection.Execute(
            """
            INSERT INTO source_answers(kind, key, source, json, fetched_at) VALUES (@kind, @key, @source, @json, @fetchedAt)
            ON CONFLICT(kind, key, source) DO UPDATE SET json = excluded.json, fetched_at = excluded.fetched_at
            """,
            new { kind, key, source, json, fetchedAt = FileStore.FormatTime(_time.GetUtcNow()) },
            transaction);
        transaction.Commit();
    }

    private string Cutoff() => FileStore.FormatTime(_time.GetUtcNow() - Lifetime);
}
