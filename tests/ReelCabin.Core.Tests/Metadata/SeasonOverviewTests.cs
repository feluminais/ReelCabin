using System.Net;
using System.Text;
using Microsoft.Data.Sqlite;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Metadata.Omdb;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;

namespace ReelCabin.Core.Tests.Metadata;

/// <summary>A season from OMDb comes without descriptions, and each one is a request of its own.</summary>
public sealed class SeasonOverviewTests : IDisposable
{
    private const int Show = -10;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _dir = Directory.CreateTempSubdirectory("reelcabin-overviews-").FullName;
    private readonly FakeClock _clock = new();
    private readonly List<string> _asked = [];
    private readonly Dictionary<string, string> _plots = new() { ["tt0000011"] = "The pilot.", ["tt0000012"] = "N/A" };
    private readonly MetadataCache _cache;
    private string? _down;

    public SeasonOverviewTests()
    {
        var omdb = new OmdbClient(new HttpClient(new StubHandler((_, request) => Answer(request.RequestUri!.Query))), () => "a1b2c3d4", new ActivityHub(), null, _clock);
        var store = new MetadataCacheStore(new LibraryDatabase(Path.Combine(_dir, "library.db")), _clock);
        _cache = new MetadataCache(omdb, store, (_, _) => true, () => RatingSource.Imdb, time: _clock);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private HttpResponseMessage Answer(string query)
    {
        if (query.Contains("Season=", StringComparison.Ordinal))
        {
            return Json("""
                {"Season":"1","Episodes":[{"Title":"One","Episode":"1","imdbRating":"8.0","imdbID":"tt0000011"},
                {"Title":"Two","Episode":"2","imdbRating":"8.0","imdbID":"tt0000012"}],"Response":"True"}
                """);
        }

        if (_plots.Keys.FirstOrDefault(id => query.Contains($"i={id}", StringComparison.Ordinal)) is not { } episode)
            return Json("""{"Title":"Show","Type":"series","totalSeasons":"1","imdbID":"tt0000010","Response":"True"}""");

        _asked.Add(episode);
        return episode == _down
            ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
            : Json($$"""{"Title":"An episode","Plot":"{{_plots[episode]}}","Type":"episode","Response":"True"}""");
    }

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private async Task<IEnumerable<string?>> Open() =>
        (await _cache.GetSeasonWithOverviewsAsync(Show, 1, Ct)).Episodes.Select(e => e.Overview);

    [Fact]
    public async Task AnEpisodeWithoutADescription_IsAskedForOnce()
    {
        Assert.Equal(["The pilot.", null], await Open());
        Assert.Equal(["The pilot.", null], await Open());

        Assert.Equal(["tt0000011", "tt0000012"], _asked);
    }

    [Fact]
    public async Task AnEpisodeOmdbFailedOn_IsAskedForAgain()
    {
        _down = "tt0000011";
        Assert.Equal([null, null], await Open());
        _down = null;

        Assert.Equal(["The pilot.", null], await Open());
        Assert.Equal(["tt0000011", "tt0000011", "tt0000012"], _asked);
    }
}
