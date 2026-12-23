using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Storage;

namespace ReelCabin.Server.Tests;

/// <summary>The Saved routes: each account has its own list, and none can see or change another's, the owner's included.</summary>
public sealed class SavedEndpointTests : IAsyncLifetime
{
    private const string Dune = "saved/movie/438631";
    private const string Lost = "saved/tv/4607";

    private ServerFixture _fixture = null!;
    private string _sam = null!;
    private string _kim = null!;
    private string _owner = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _fixture = await ServerFixture.StartTestHostAsync();
        Add(438631, TitleKind.Movie, "Dune");
        Add(4607, TitleKind.Show, "Lost");
        _sam = Join("Sam");
        _kim = Join("Kim");
        _owner = _fixture.Devices.Issue(LibraryDatabase.OwnerId, "Phone", "198.51.100.1").Token;
    }

    public ValueTask DisposeAsync() => _fixture.DisposeAsync();

    private void Add(int id, TitleKind kind, string name) =>
        _fixture.Provider.Titles[(id, kind)] =
            new TitleDetails(id, kind, name, 2021, null, "About", 7.8, "/p.jpg", 100, kind == TitleKind.Show ? [1, 2] : [], Facts: new TitleFacts(["Drama"], [], []));

    private string Join(string name, IReadOnlyCollection<int>? folders = null) =>
        _fixture.Devices.Issue(_fixture.NewPerson(name, folders).Id, "Phone", "198.51.100.1").Token;

    private async Task<(HttpStatusCode Status, string Body)> SendAsync(string token, string method, string route, object? body = null)
    {
        using var request = _fixture.Request(method, "/api/v1/" + route, token);
        if (body is not null) request.Content = JsonContent.Create(body, options: ApiJson.Options);
        var response = await _fixture.Client.SendAsync(request, Ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    private async Task SaveAsync(string token, string route, SavedPlaces? places = null) =>
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(token, "PUT", route, places ?? new SavedPlaces())).Status);

    private async Task<SavedPlaces> RemoveAsync(string token, string route)
    {
        var (status, body) = await SendAsync(token, "DELETE", route);
        Assert.Equal(HttpStatusCode.OK, status);
        return JsonSerializer.Deserialize<SavedPlaces>(body, ApiJson.Options)!;
    }

    private async Task<List<WatchlistEntry>> ListAsync(string token)
    {
        var (status, body) = await SendAsync(token, "GET", "saved");
        Assert.Equal(HttpStatusCode.OK, status);
        return JsonSerializer.Deserialize<List<WatchlistEntry>>(body, ApiJson.Options)!;
    }

    private async Task<string> NamesAsync(string token) => string.Join(", ", (await ListAsync(token)).Select(e => e.Name));

    [Fact]
    public async Task EachAccount_SavesAndRemoves_InItsOwnList()
    {
        await SaveAsync(_sam, Dune);
        await SaveAsync(_owner, Lost);
        Assert.Equal(("Dune", "", "Lost"), (await NamesAsync(_sam), await NamesAsync(_kim), await NamesAsync(_owner)));

        // Removing what only someone else saved changes nothing.
        Assert.Equal(new SavedPlaces(), await RemoveAsync(_kim, Dune));
        Assert.Equal(new SavedPlaces(), await RemoveAsync(_sam, Lost));
        Assert.Equal(("Dune", "", "Lost"), (await NamesAsync(_sam), await NamesAsync(_kim), await NamesAsync(_owner)));

        await SaveAsync(_kim, Dune);
        await RemoveAsync(_sam, Dune);
        Assert.Equal(("", "Dune", "Lost"), (await NamesAsync(_sam), await NamesAsync(_kim), await NamesAsync(_owner)));
    }

    [Fact]
    public async Task TheOwnersPhone_SharesTheListOfTheOwnersPc()
    {
        await SaveAsync(_owner, Dune);

        var saved = Assert.Single(new WatchlistStore(_fixture.Db).All());
        Assert.Equal((438631, TitleKind.Movie), (saved.TmdbId, saved.Kind));
    }

    [Fact]
    public async Task Saving_FetchesTheDetailsAlone_AndOnce()
    {
        await SaveAsync(_sam, Lost);
        await SaveAsync(_kim, Lost);

        Assert.Single(_fixture.Provider.TitleFetches);
        Assert.Empty(_fixture.Provider.SeasonFetches);
        Assert.Equal(0, _fixture.ImageRequests);
    }

    [Fact]
    public async Task ASavedTitle_NamesTheLibrarysCopy_OnlyToAnAccountThatCanReachIt()
    {
        var open = _fixture.AddFolder("open");
        var closed = _fixture.AddFolder("closed");
        var dune = _fixture.Movie("Dune", 438631);
        await _fixture.AddFileAsync(closed, "Dune (2021).mkv", dune);
        var ann = Join("Ann", [open.Id]);
        var ben = Join("Ben", [closed.Id]);

        await SaveAsync(ann, Dune);
        await SaveAsync(ben, Dune);

        Assert.Null(Assert.Single(await ListAsync(ann)).LibraryTitleId);
        Assert.Equal(dune, Assert.Single(await ListAsync(ben)).LibraryTitleId);
    }

    [Fact]
    public async Task ARemovedTitle_ComesBack_WithItsDateAndCollections()
    {
        await SaveAsync(_owner, Dune);
        var added = Assert.Single(await ListAsync(_owner)).Added;
        var picks = _fixture.Owner.CreateCollection("Picks", []);
        _fixture.Owner.AddSavedToCollection(picks, 438631, TitleKind.Movie);

        var places = await RemoveAsync(_owner, Dune);
        Assert.Equal((added, picks), (places.Added, Assert.Single(places.Collections!).CollectionId));
        Assert.Empty(Assert.Single(_fixture.Owner.Collections(includeHidden: true)).Saved);

        await SaveAsync(_owner, Dune, places);
        Assert.Equal(added, Assert.Single(await ListAsync(_owner)).Added);
        Assert.Single(Assert.Single(_fixture.Owner.Collections(includeHidden: true)).Saved);

        // Named by someone else, the owner's collection takes nothing.
        await RemoveAsync(_owner, Dune);
        await SaveAsync(_sam, Dune, places);
        Assert.Empty(Assert.Single(_fixture.Owner.Collections(includeHidden: true)).Saved);
    }

    [Fact]
    public async Task ATitleTmdbDoesNotHave_AndAFullList_SaveNothing()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(_sam, "PUT", "saved/movie/404", new SavedPlaces())).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(_sam, "PUT", "saved/book/438631", new SavedPlaces())).Status);

        for (var id = 1; id <= ServerFixture.MaxSaved; id++)
        {
            Add(id, TitleKind.Movie, $"Movie {id}");
            await SaveAsync(_sam, $"saved/movie/{id}");
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(_sam, "PUT", Dune, new SavedPlaces())).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(_sam, "PUT", Dune, new SavedPlaces(DateTime.UtcNow))).Status);
        await SaveAsync(_sam, "saved/movie/1"); // saved already
        Assert.Equal(ServerFixture.MaxSaved, (await ListAsync(_sam)).Count);
        await SaveAsync(_kim, Dune);
    }
}
