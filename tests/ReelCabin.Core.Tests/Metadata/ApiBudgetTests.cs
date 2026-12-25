using System.Net;
using System.Net.Http.Headers;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Metadata.Tmdb;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Metadata;

public sealed class ApiBudgetTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-budget-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new();
    private readonly LibraryDatabase _db;
    private readonly ApiBudget _budget;

    public ApiBudgetTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _budget = new ApiBudget(_db, _clock);
    }

    public void Dispose()
    {
        // Pooled connections keep the file locked on Windows.
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private int Take(ApiService service, int count) => Enumerable.Range(0, count).Count(_ => _budget.TryTake(service));

    [Fact]
    public void Omdb_AllowsAnHourlyAllowance_ThenRefuses_AndSaysWhenItFrees()
    {
        var first = _clock.GetUtcNow();

        Assert.Equal(ApiBudget.OmdbPerHour, Take(ApiService.Omdb, ApiBudget.OmdbPerHour));

        Assert.False(_budget.TryTake(ApiService.Omdb));
        Assert.Equal(first + TimeSpan.FromHours(1), _budget.NextAvailable(ApiService.Omdb));
    }

    [Fact]
    public void Omdb_AllowsAgainOnceTheHourHasPassed()
    {
        Take(ApiService.Omdb, ApiBudget.OmdbPerHour);

        _clock.Advance(TimeSpan.FromHours(1) + TimeSpan.FromSeconds(1));

        Assert.True(_budget.TryTake(ApiService.Omdb));
        Assert.Null(_budget.NextAvailable(ApiService.Omdb));
    }

    [Fact]
    public void Omdb_DailyCap_IsARollingWindow()
    {
        var first = _clock.GetUtcNow();
        var taken = 0;
        for (var hour = 0; hour < 6; hour++)
        {
            taken += Take(ApiService.Omdb, ApiBudget.OmdbPerHour);
            _clock.Advance(TimeSpan.FromHours(1) + TimeSpan.FromSeconds(1));
        }

        Assert.Equal(ApiBudget.OmdbPerDay, taken);

        // Within the same 24 hours the daily cap holds even though the hour is free.
        Assert.False(_budget.TryTake(ApiService.Omdb));
        Assert.Equal(first + TimeSpan.FromHours(24), _budget.NextAvailable(ApiService.Omdb));

        _clock.Advance(TimeSpan.FromHours(18));
        Assert.True(_budget.TryTake(ApiService.Omdb));
    }

    [Fact]
    public void Tmdb_AllowsItsHourlyAllowance()
    {
        Assert.Equal(ApiBudget.TmdbPerHour, Take(ApiService.Tmdb, ApiBudget.TmdbPerHour));

        Assert.False(_budget.TryTake(ApiService.Tmdb));
    }

    [Fact]
    public void TheServicesAreCountedSeparately()
    {
        Take(ApiService.Omdb, ApiBudget.OmdbPerHour);

        Assert.True(_budget.TryTake(ApiService.Tmdb));
    }

    [Fact]
    public void BackgroundRequests_StopAt80PercentOfTheHour_ButForegroundOnesGoOn()
    {
        var limit = (int)(ApiBudget.OmdbPerHour * ApiBudget.BackgroundShare);

        using (ApiBudget.BackgroundScope())
        {
            Assert.Equal(limit, Take(ApiService.Omdb, ApiBudget.OmdbPerHour));
            Assert.False(_budget.TryTake(ApiService.Omdb));
        }

        Assert.True(_budget.TryTake(ApiService.Omdb));
    }

    [Fact]
    public void ANewBudgetOverTheSameDatabase_SeesEarlierUsage()
    {
        Take(ApiService.Omdb, ApiBudget.OmdbPerHour);

        var restarted = new ApiBudget(_db, _clock);

        Assert.False(restarted.TryTake(ApiService.Omdb));
    }

    [Fact]
    public void UsageOlderThanADay_DoesNotCount_AndIsForgotten()
    {
        Take(ApiService.Omdb, ApiBudget.OmdbPerHour);
        _clock.Advance(TimeSpan.FromHours(25));

        Assert.True(_budget.TryTake(ApiService.Omdb));

        using var connection = _db.Open();
        Assert.Equal(1, Dapper.SqlMapper.ExecuteScalar<int>(connection, "SELECT COUNT(*) FROM api_usage"));
    }

    [Fact]
    public async Task TwoCallersCannotBothTakeTheLastSlot()
    {
        Take(ApiService.Omdb, ApiBudget.OmdbPerHour - 1);
        var other = new ApiBudget(_db, _clock);

        var results = await Task.WhenAll(
            Task.Run(() => _budget.TryTake(ApiService.Omdb)),
            Task.Run(() => other.TryTake(ApiService.Omdb)));

        Assert.Equal(1, results.Count(taken => taken));
    }

    [Fact]
    public void BackgroundWork_LeavesAShareOfTheDailyLimit_ForWhatThePersonAsksFor()
    {
        var perHour = (int)(ApiBudget.OmdbPerHour * ApiBudget.BackgroundShare);
        var perDay = (int)(ApiBudget.OmdbPerDay * ApiBudget.BackgroundShare);
        var first = _clock.GetUtcNow();
        var taken = 0;
        using (ApiBudget.BackgroundScope())
        {
            // Hour after hour a scan takes all it may. The daily share stops it long before the day's allowance is gone.
            for (var hour = 0; hour < 12; hour++)
            {
                taken += Take(ApiService.Omdb, perHour + 5);
                _clock.Advance(TimeSpan.FromHours(1) + TimeSpan.FromSeconds(1));
            }

            Assert.Equal(perDay, taken);
            Assert.False(_budget.TryTake(ApiService.Omdb));
            Assert.Equal(first + TimeSpan.FromHours(24), _budget.NextAvailable(ApiService.Omdb));
        }

        // A search, a Fix match or a rating the person opens still has requests today.
        Assert.Null(_budget.NextAvailable(ApiService.Omdb));
        Assert.True(_budget.TryTake(ApiService.Omdb));
    }

    [Fact]
    public void NextAvailable_ForBackgroundWork_IsMeasuredAgainstItsShare()
    {
        var first = _clock.GetUtcNow();
        Take(ApiService.Tmdb, (int)(ApiBudget.TmdbPerHour * ApiBudget.BackgroundShare));

        using (ApiBudget.BackgroundScope())
        {
            Assert.False(_budget.TryTake(ApiService.Tmdb));
            Assert.Equal(first + TimeSpan.FromHours(1), _budget.NextAvailable(ApiService.Tmdb));
        }

        Assert.Null(_budget.NextAvailable(ApiService.Tmdb)); // the person's own requests still fit
    }

    // Pages keep what they read until something is written, and a job that sends a request a second would have them read
    // the whole library again each time.
    [Fact]
    public void ACountedRequest_IsNoChangeToTheLibrary_AndTheNextWriteIsOne()
    {
        var titles = new TitleStore(_db, _clock);
        titles.Upsert(Heat);
        var before = _db.Writes;

        Take(ApiService.Tmdb, 3);
        _budget.NextAvailable(ApiService.Tmdb);

        Assert.Equal(before, _db.Writes);
        Assert.False(_db.HasOpenWriter);

        titles.Upsert(Heat); // on a pooled connection the budget had
        Assert.NotEqual(before, _db.Writes);
    }

    private static readonly TitleDetails Heat = new(949, TitleKind.Movie, "Heat", 1995, null, null, 7.9, null, 170, []);

    [Fact]
    public void ARequestOlderThanADay_IsForgotten()
    {
        Take(ApiService.Tmdb, 5);
        _clock.Advance(TimeSpan.FromHours(25));

        Take(ApiService.Tmdb, 1);

        using var connection = _db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM api_usage";
        Assert.Equal(1L, command.ExecuteScalar());
    }

    // A request TMDB turned down was still a request. One the app holds back while TMDB wants to be left alone was not.
    [Fact]
    public async Task ARequestSentAgain_CountsAgain_AndOneThatIsNotSentDoesNot()
    {
        var handler = new StubHandler((call, _) => new HttpResponseMessage(HttpStatusCode.TooManyRequests)
        {
            Headers = { RetryAfter = new RetryConditionHeaderValue(call <= 2 ? TimeSpan.FromSeconds(1) : TimeSpan.FromHours(1)) },
        });
        var client = new TmdbClient(new HttpClient(handler), () => "0123456789abcdef0123456789abcdef", new ActivityHub(), _clock, _budget);

        for (var i = 0; i < 5; i++)
            await Assert.ThrowsAsync<MetadataUnavailableException>(() => client.SearchAsync("Heat", null, TitleKind.Movie, CancellationToken.None));

        Assert.Equal(3, handler.Calls);
        Assert.Equal(ApiBudget.TmdbPerHour - 3, Take(ApiService.Tmdb, ApiBudget.TmdbPerHour));
    }
}
