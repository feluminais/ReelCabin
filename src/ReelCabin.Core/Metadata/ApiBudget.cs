using System.Globalization;
using ReelCabin.Core.Storage;
using Dapper;

namespace ReelCabin.Core.Metadata;

public enum ApiService { Tmdb, Omdb, Wikimedia }

/// <summary>
/// How many requests the app lets itself send to each metadata service: a rolling hour for each, and for OMDb (whose
/// free key allows 1,000 a day) a rolling 24 hours as well. Every request is a row in <c>api_usage</c>, so a restart
/// does not start the count over. A request the person asked for may use the whole allowance. One made in a
/// <see cref="BackgroundScope"/> (an identification run) stops at <see cref="BackgroundShare"/> of each limit, the
/// daily one included, so a big scan cannot leave the person's own searches without requests.
/// </summary>
public sealed class ApiBudget(LibraryDatabase db, TimeProvider? timeProvider = null)
{
    public const int OmdbPerDay = 900;
    public const int OmdbPerHour = 150;
    public const int TmdbPerHour = 2000;
    public const int WikimediaPerHour = 6000;
    public const double BackgroundShare = 0.8;

    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);
    private static readonly TimeSpan Day = TimeSpan.FromHours(24);
    private static readonly AsyncLocal<bool> InBackground = new();

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    /// <summary>True inside <see cref="BackgroundScope"/>.</summary>
    public static bool IsBackground => InBackground.Value;

    /// <summary>Marks the requests made until the result is disposed as background work.</summary>
    public static IDisposable BackgroundScope()
    {
        var before = InBackground.Value;
        InBackground.Value = true;
        return new Restore(before);
    }

    /// <summary>Records a request and returns true when the service's limits allow one now. False records nothing.</summary>
    public bool TryTake(ApiService service)
    {
        var now = _time.GetUtcNow();
        using var connection = db.OpenUncounted();
        using var transaction = connection.BeginTransaction(deferred: false); // two callers must not share the last slot

        // By service too, which is what the index starts with.
        var name = Name(service);
        connection.Execute("DELETE FROM api_usage WHERE service = @name AND at < @cutoff", new { name, cutoff = Format(now - Day) }, transaction);

        var allowed = Count(connection, transaction, name, now - Hour) < Allowance(HourlyLimit(service))
                      && (DailyLimit(service) is not { } daily || Count(connection, transaction, name, now - Day) < Allowance(daily));
        if (allowed)
            connection.Execute("INSERT INTO api_usage(service, at) VALUES (@name, @at)", new { name, at = Format(now) }, transaction);

        transaction.Commit();
        return allowed;
    }

    /// <summary>
    /// When a request like the caller's would next be allowed: against the background share inside a
    /// <see cref="BackgroundScope"/>, against the whole allowance otherwise. Null when one is allowed now.
    /// </summary>
    public DateTimeOffset? NextAvailable(ApiService service)
    {
        var now = _time.GetUtcNow();
        using var connection = db.OpenUncounted();
        var name = Name(service);

        var free = FreeAt(connection, name, now, Hour, Allowance(HourlyLimit(service)));
        if (DailyLimit(service) is { } daily && FreeAt(connection, name, now, Day, Allowance(daily)) is { } dayFree)
            free = free is { } hourFree && hourFree > dayFree ? hourFree : dayFree;

        return free;
    }

    // The time the oldest request inside the window leaves it, when the window is full. Null while it has room.
    private static DateTimeOffset? FreeAt(Microsoft.Data.Sqlite.SqliteConnection connection, string name, DateTimeOffset now,
        TimeSpan window, int cap)
    {
        var times = connection.Query<string>(
                "SELECT at FROM api_usage WHERE service = @name AND at >= @since ORDER BY at",
                new { name, since = Format(now - window) })
            .ToList();
        if (times.Count < cap) return null;

        var oldest = DateTimeOffset.Parse(times[times.Count - cap], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        return oldest + window;
    }

    private static int Count(Microsoft.Data.Sqlite.SqliteConnection connection, Microsoft.Data.Sqlite.SqliteTransaction transaction,
        string name, DateTimeOffset since) =>
        connection.ExecuteScalar<int>(
            "SELECT COUNT(*) FROM api_usage WHERE service = @name AND at >= @since",
            new { name, since = Format(since) }, transaction);

    private static int Allowance(int limit) => IsBackground ? (int)(limit * BackgroundShare) : limit;

    private static int HourlyLimit(ApiService service) => service switch
    {
        ApiService.Omdb => OmdbPerHour,
        ApiService.Wikimedia => WikimediaPerHour,
        _ => TmdbPerHour,
    };

    private static int? DailyLimit(ApiService service) => service == ApiService.Omdb ? OmdbPerDay : null;

    internal static string Name(ApiService service) => service switch
    {
        ApiService.Omdb => "omdb",
        ApiService.Wikimedia => "wikimedia",
        _ => "tmdb",
    };

    private static string Format(DateTimeOffset time) => time.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    private sealed class Restore(bool before) : IDisposable
    {
        public void Dispose() => InBackground.Value = before;
    }
}
