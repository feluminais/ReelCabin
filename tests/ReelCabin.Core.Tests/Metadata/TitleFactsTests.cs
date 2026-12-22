using System.Net;
using System.Text;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Metadata.Tmdb;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Metadata;

public sealed class TitleFactsTests : IDisposable
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-facts-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new();
    private readonly TitleStore _titles;

    public TitleFactsTests()
    {
        Directory.CreateDirectory(_dir);
        var db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _titles = new TitleStore(db, _clock);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static readonly TitleFacts Drama = new(["Drama"], [new PersonRef(1, "Ann")], [new PersonRef(2, "Bo")], "en", 100);

    private static TitleDetails Movie(int id, TitleFacts? facts) =>
        new(id, TitleKind.Movie, $"Movie {id}", 2000, null, null, 7, null, 100, [], Ongoing: false, Facts: facts);

    private static TmdbClient Client(string json) => new(
        new HttpClient(new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        })),
        () => "0123456789abcdef0123456789abcdef",
        new ActivityHub(new FakeClock()));

    [Fact]
    public async Task AMovie_CarriesGenres_BilledCast_Directors_Language_AndRuntime()
    {
        var cast = string.Join(',', Enumerable.Range(0, 25).Reverse()
            .Select(i => $$"""{"id":{{100 + i}},"name":"Actor {{i}}","order":{{i}}}"""));
        var json = """
            {"id":1,"title":"M","runtime":116,"original_language":"fr","genres":[{"id":18,"name":"Drama"}],
             "credits":{"cast":[CAST],"crew":[{"id":7,"name":"Dee","job":"Director"},{"id":8,"name":"Pat","job":"Producer"}]}}
            """.Replace("CAST", cast, StringComparison.Ordinal);

        var facts = (await Client(json).GetTitleAsync(1, TitleKind.Movie, Ct)).Facts!;

        Assert.Equal(["Drama"], facts.Genres);
        Assert.Equal(TitleFacts.MaxCast, facts.Cast.Count);
        Assert.Equal(new PersonRef(100, "Actor 0"), facts.Cast[0]);
        Assert.Equal([new PersonRef(7, "Dee")], facts.Directors);
        Assert.Equal(("fr", 116), (facts.Language, facts.RuntimeMin));
    }

    [Fact]
    public async Task AShow_TakesItsCreators_AndTheCastOfEverySeason()
    {
        const string json = """
            {"id":2,"name":"S","episode_run_time":[45],"created_by":[{"id":9,"name":"Cris"}],
             "aggregate_credits":{"cast":[{"id":3,"name":"Lee","order":0},{"id":3,"name":"Lee","order":4}]}}
            """;

        var facts = (await Client(json).GetTitleAsync(2, TitleKind.Show, Ct)).Facts!;

        Assert.Equal([new PersonRef(9, "Cris")], facts.Directors);
        Assert.Equal([new PersonRef(3, "Lee")], facts.Cast);
        Assert.Equal(45, facts.RuntimeMin);
    }

    [Fact]
    public void AnUpsertWithoutFacts_KeepsTheStoredOnes()
    {
        _titles.Upsert(Movie(1, Drama));
        _titles.Upsert(Movie(1, null));

        Assert.Equal(Drama, _titles.Facts(1, TitleKind.Movie));
    }

    [Fact]
    public void Facts_CompareByContent() =>
        Assert.Equal(Drama, new TitleFacts(["Drama"], [new PersonRef(1, "Ann")], [new PersonRef(2, "Bo")], "en", 100));
}
