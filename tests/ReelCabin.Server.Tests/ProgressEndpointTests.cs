using System.Net;
using System.Net.Http.Json;
using System.Text;
using Dapper;
using ReelCabin.Core.Accounts;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Storage;
using Microsoft.Extensions.Time.Testing;

namespace ReelCabin.Server.Tests;

/// <summary>Saving where a viewer got to, on a clock the test moves by hand.</summary>
public sealed class ProgressEndpointTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 5, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class World : IAsyncDisposable
    {
        private World(ServerFixture fixture, FakeTimeProvider clock)
        {
            Fixture = fixture;
            Clock = clock;
        }

        public ServerFixture Fixture { get; }

        public FakeTimeProvider Clock { get; }

        public int Movie { get; private set; }

        public int File { get; private set; }

        public int ForbiddenFile { get; private set; }

        public Account Sam { get; private set; } = null!;

        public IssuedDevice Phone { get; private set; } = null!;

        public IssuedDevice Laptop { get; private set; } = null!;

        public Progress? Saved => Fixture.Progress.Get(Sam.Id, File);

        public static async Task<World> StartAsync()
        {
            var clock = new FakeTimeProvider(Start);
            var fixture = await ServerFixture.StartTestHostAsync(clock);
            var world = new World(fixture, clock);
            var open = fixture.AddFolder("open");
            var closed = fixture.AddFolder("closed");
            world.Movie = fixture.Movie("Heat", 101);
            world.File = await fixture.AddFileAsync(open, "Heat (1995).mkv", world.Movie);
            world.ForbiddenFile = await fixture.AddFileAsync(closed, "Ronin (1998).mkv", fixture.Movie("Ronin", 102));
            world.Sam = fixture.NewPerson("Sam", [open.Id]);
            world.Phone = fixture.Devices.Issue(world.Sam.Id, "Phone", "198.51.100.1");
            world.Laptop = fixture.Devices.Issue(world.Sam.Id, "Laptop", "198.51.100.1");
            return world;
        }

        public Task<HttpResponseMessage> PutProgressAsync(ProgressEntry entry, string? token = null, int? fileId = null) =>
            PutAsync($"/api/v1/files/{fileId ?? File}/progress", JsonContent.Create(entry, options: ApiJson.Options), token);

        public Task<HttpResponseMessage> PutRawProgressAsync(string json) =>
            PutAsync($"/api/v1/files/{File}/progress", new StringContent(json, Encoding.UTF8, "application/json"), null);

        public Task<HttpResponseMessage> PutWatchedAsync(string json, int? fileId = null) =>
            PutAsync($"/api/v1/files/{fileId ?? File}/watched", new StringContent(json, Encoding.UTF8, "application/json"), null);

        public Task<HttpResponseMessage> PutTitleWatchedAsync(int titleId, string json) =>
            PutAsync($"/api/v1/titles/{titleId}/watched", new StringContent(json, Encoding.UTF8, "application/json"), null);

        /// <summary>The route that sets a show's own mark ("show-watched") or marks its every episode ("episodes-watched").</summary>
        public Task<HttpResponseMessage> PutShowAsync(string route, int titleId, string json) =>
            PutAsync($"/api/v1/titles/{titleId}/{route}", new StringContent(json, Encoding.UTF8, "application/json"), null);

        public async Task<HttpResponseMessage> DeleteProgressAsync(int? fileId = null)
        {
            using var request = Fixture.Request("DELETE", $"/api/v1/files/{fileId ?? File}/progress", Phone.Token);
            return await Fixture.Client.SendAsync(request, Ct);
        }

        public async Task<T> GetAsync<T>(string route)
        {
            using var request = Fixture.Request("GET", $"/api/v1/{route}", Phone.Token);
            var response = await Fixture.Client.SendAsync(request, Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<T>(ApiJson.Options, Ct))!;
        }

        /// <summary>A show of three episodes in the folder Sam may reach: the first watched, the second left half-way.</summary>
        public async Task<(int Show, int First, int Second, int Third)> AddStartedShowAsync()
        {
            var folder = Fixture.Folders.All().Single(f => f.Path.EndsWith("open", StringComparison.Ordinal));
            var show = Fixture.Show("Severance", 201, 3);
            var first = await Fixture.AddFileAsync(folder, "s1e1.mkv", show, (1, 1));
            var second = await Fixture.AddFileAsync(folder, "s1e2.mkv", show, (1, 2));
            var third = await Fixture.AddFileAsync(folder, "s1e3.mkv", show, (1, 3));
            Fixture.Progress.SaveIfNewer(Sam.Id, first, new ProgressEntry(2900, 3000, true, Start.AddMinutes(-20)));
            Fixture.Progress.SaveIfNewer(Sam.Id, second, new ProgressEntry(600, 3000, false, Start.AddMinutes(-10)));
            return (show, first, second, third);
        }

        /// <summary>The file's row goes in the moment a write reaches it, after the access check passed.</summary>
        public void DeleteTheFileAsTheWriteLands()
        {
            using var connection = Fixture.Db.Open();
            connection.Execute("CREATE TRIGGER vanish BEFORE INSERT ON progress BEGIN DELETE FROM files WHERE id = NEW.file_id; END");
        }

        public ValueTask DisposeAsync() => Fixture.DisposeAsync();

        private async Task<HttpResponseMessage> PutAsync(string route, HttpContent body, string? token)
        {
            using var request = Fixture.Request("PUT", route, token ?? Phone.Token);
            request.Content = body;
            return await Fixture.Client.SendAsync(request, Ct);
        }
    }

    private static ProgressEntry Entry(double positionS, DateTimeOffset at, bool? watched = null) => new(positionS, 3000, watched, at);

    private static IEnumerable<SharingLogEntry> Finished(World world) =>
        world.Fixture.Log.Recent(50).Where(e => e.Kind == SharingEvent.FinishedWatching);

    [Fact]
    public async Task TitleWatched_ChangesOnlyTheNamedFiles_AllAtOnce_AndLogsOnce()
    {
        await using var world = await World.StartAsync();
        var folder = world.Fixture.Folders.All().First();
        var show = world.Fixture.Show("Severance", 201, 3);
        var first = await world.Fixture.AddFileAsync(folder, "s1e1.mkv", show, (1, 1));
        var second = await world.Fixture.AddFileAsync(folder, "s1e2.mkv", show, (1, 2));
        var third = await world.Fixture.AddFileAsync(folder, "s1e3.mkv", show, (1, 3));

        var response = await world.PutTitleWatchedAsync(show, $$"""{"watched":true,"fileIds":[{{first}},{{second}}]}""");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.True(world.Fixture.Progress.Get(world.Sam.Id, first)!.Watched);
        Assert.True(world.Fixture.Progress.Get(world.Sam.Id, second)!.Watched);
        Assert.Null(world.Fixture.Progress.Get(world.Sam.Id, third));
        Assert.Equal("Severance", Assert.Single(Finished(world)).Detail);

        await world.PutTitleWatchedAsync(show, $$"""{"watched":true,"fileIds":[{{first}},{{second}}]}""");
        Assert.Single(Finished(world));
    }

    [Fact]
    public async Task TitleWatched_AFileOfAnotherTitle_IsLeftAlone()
    {
        await using var world = await World.StartAsync();

        await world.PutTitleWatchedAsync(world.Movie, $$"""{"watched":true,"fileIds":[{{world.ForbiddenFile}}]}""");

        Assert.Null(world.Fixture.Progress.Get(world.Sam.Id, world.ForbiddenFile));
        Assert.Empty(Finished(world));
    }

    [Fact]
    public async Task TitleWatched_Unreachable_404_LikeUnknown()
    {
        await using var world = await World.StartAsync();
        var ronin = world.Fixture.Movie("Ronin", 102);

        var forbidden = await world.PutTitleWatchedAsync(ronin, $$"""{"watched":true,"fileIds":[{{world.ForbiddenFile}}]}""");
        var unknown = await world.PutTitleWatchedAsync(99999, """{"watched":true,"fileIds":[]}""");

        Assert.Equal(HttpStatusCode.NotFound, forbidden.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Theory]
    [InlineData("""{"fileIds":[1]}""")]
    [InlineData("""{"watched":true}""")]
    [InlineData("not json")]
    public async Task TitleWatched_BadBody_400(string body)
    {
        await using var world = await World.StartAsync();

        var response = await world.PutTitleWatchedAsync(world.Movie, body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Watched_Put_LogsFinished_OnlyOnARealChange()
    {
        await using var world = await World.StartAsync();

        await world.PutWatchedAsync("{\"watched\":false}");
        Assert.Empty(Finished(world));

        await world.PutWatchedAsync("{\"watched\":true}");
        await world.PutWatchedAsync("{\"watched\":true}");

        var entry = Assert.Single(Finished(world));
        Assert.Equal(world.Sam.Id, entry.UserId);
        Assert.Equal("Heat", entry.Detail);
    }

    [Fact]
    public async Task Progress_CarryingWatched_LogsFinished_OnlyOnARealChange()
    {
        await using var world = await World.StartAsync();

        await world.PutProgressAsync(Entry(100, Start));
        Assert.Empty(Finished(world));

        await world.PutProgressAsync(Entry(2990, Start.AddMinutes(1), watched: true));
        await world.PutProgressAsync(Entry(2995, Start.AddMinutes(1).AddSeconds(5), watched: true));

        Assert.Single(Finished(world));
    }

    private static void BreakTheLog(World world)
    {
        using var connection = world.Fixture.Db.Open();
        connection.Execute("CREATE TRIGGER no_log BEFORE INSERT ON sharing_log BEGIN SELECT RAISE(ABORT, 'No log today.'); END");
    }

    [Fact]
    public async Task Watched_Put_LogWriteFails_TheRequestStillSucceeds()
    {
        await using var world = await World.StartAsync();
        BreakTheLog(world);

        var response = await world.PutWatchedAsync("{\"watched\":true}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.True(world.Saved!.Watched);
    }

    [Fact]
    public async Task Progress_CarryingWatched_LogWriteFails_TheRequestStillSucceeds()
    {
        await using var world = await World.StartAsync();
        BreakTheLog(world);

        var response = await world.PutProgressAsync(Entry(2990, Start, watched: true));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.True(world.Saved!.Watched);
    }

    [Fact]
    public async Task Watched_InAnOlderEntry_LogsNothing()
    {
        await using var world = await World.StartAsync();
        await world.PutProgressAsync(Entry(100, Start, watched: false));

        await world.PutProgressAsync(Entry(50, Start.AddMinutes(-5), watched: true));

        Assert.Empty(Finished(world));
    }

    // An unwatch or a reset of a file never played leaves a row the merge needs. The file's reply must stay what it is
    // for a file with no progress, which installed apps read as "nothing saved".
    [Fact]
    public async Task FileReply_AfterAnUnwatchOrAResetOfAFileNeverPlayed_IsTheReplyOfAFileWithNoProgress()
    {
        await using var world = await World.StartAsync();
        var before = await RawReplyAsync(world);
        Assert.Contains("\"saved\":null", before, StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.NoContent, (await world.PutWatchedAsync($$"""{"watched":false,"at":"{{Start:O}}"}""")).StatusCode);
        Assert.Equal(before, await RawReplyAsync(world));

        Assert.Equal(HttpStatusCode.NoContent, (await world.DeleteProgressAsync()).StatusCode);
        Assert.Equal(before, await RawReplyAsync(world));
        Assert.Null(world.Saved);
    }

    private static async Task<string> RawReplyAsync(World world)
    {
        using var request = world.Fixture.Request("GET", $"/api/v1/files/{world.File}", world.Phone.Token);
        var response = await world.Fixture.Client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync(Ct);
    }

    // Finished on one device, while another's newer position that says nothing of watched got here first: the place
    // stays the newer one, the episode is watched, and that counts as finishing it.
    [Fact]
    public async Task Watched_InAnOlderEntry_AfterAPositionAlone_IsTaken_KeepsTheNewerPlace_AndLogsFinished()
    {
        await using var world = await World.StartAsync();
        await world.PutProgressAsync(Entry(100, Start));

        await world.PutProgressAsync(Entry(2900, Start.AddMinutes(-1), watched: true), world.Laptop.Token);

        Assert.Equal((100, true), (world.Saved!.PositionS, world.Saved.Watched));
        Assert.Single(Finished(world));
    }

    [Fact]
    public async Task Watched_WithOlderTimestampAfterReset_IsIgnoredAndLogsNothing()
    {
        await using var world = await World.StartAsync();
        await world.PutProgressAsync(Entry(600, Start));

        world.Clock.Advance(TimeSpan.FromHours(2));
        var reset = await world.Fixture.Client.SendAsync(world.Fixture.Request("DELETE", $"/api/v1/files/{world.File}/progress", world.Phone.Token), Ct);
        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);

        var stale = await world.PutWatchedAsync(System.Text.Json.JsonSerializer.Serialize(new WatchedRequest(true, Start.AddHours(1)), ApiJson.Options));
        Assert.Equal(HttpStatusCode.NoContent, stale.StatusCode);
        Assert.False(world.Saved!.Watched);
        Assert.Empty(Finished(world));

        world.Clock.Advance(TimeSpan.FromMinutes(10));
        var fresh = await world.PutWatchedAsync(System.Text.Json.JsonSerializer.Serialize(new WatchedRequest(true, world.Clock.GetUtcNow()), ApiJson.Options));
        Assert.Equal(HttpStatusCode.NoContent, fresh.StatusCode);
        Assert.True(world.Saved!.Watched);
        Assert.Single(Finished(world));
    }

    [Fact]
    public async Task Progress_IsPerAccount()
    {
        await using var world = await World.StartAsync();
        var anna = world.Fixture.NewPerson("Anna");
        var annasPhone = world.Fixture.Devices.Issue(anna.Id, "Phone", "198.51.100.2");

        Assert.Equal(HttpStatusCode.NoContent, (await world.PutProgressAsync(Entry(100, Start))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await world.PutProgressAsync(Entry(200, Start), annasPhone.Token)).StatusCode);

        Assert.Equal(100, world.Saved!.PositionS);
        Assert.Equal(200, world.Fixture.Progress.Get(anna.Id, world.File)!.PositionS);
        Assert.Null(world.Fixture.Progress.Get(LibraryDatabase.OwnerId, world.File));
    }

    [Fact]
    public async Task Progress_IsReadBackFromTheFile()
    {
        await using var world = await World.StartAsync();

        await world.PutProgressAsync(Entry(100, Start));

        var response = await world.Fixture.Client.SendAsync(world.Fixture.Request("GET", $"/api/v1/files/{world.File}", world.Phone.Token), Ct);
        var reply = await response.Content.ReadFromJsonAsync<FileReply>(ApiJson.Options, Ct);
        Assert.Equal(100, reply!.Saved!.PositionS);
        Assert.Equal(3000, reply.Saved.DurationS);
    }

    [Fact]
    public async Task Progress_OlderEntry_Ignored()
    {
        await using var world = await World.StartAsync();
        await world.PutProgressAsync(Entry(200, Start));

        var response = await world.PutProgressAsync(Entry(100, Start.AddMinutes(-1)), world.Laptop.Token);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(200, world.Saved!.PositionS);
        Assert.Equal(Start.UtcDateTime, world.Saved.LastPlayed);
    }

    [Fact]
    public async Task Progress_TwoDevices_NewestWins_InEitherArrivalOrder()
    {
        await using var world = await World.StartAsync();
        world.Clock.Advance(TimeSpan.FromMinutes(5));

        await world.PutProgressAsync(Entry(300, Start.AddMinutes(2)));
        await world.PutProgressAsync(Entry(100, Start.AddMinutes(1)), world.Laptop.Token);
        Assert.Equal(300, world.Saved!.PositionS);

        await world.PutProgressAsync(Entry(400, Start.AddMinutes(3)), world.Laptop.Token);
        Assert.Equal(400, world.Saved!.PositionS);
    }

    // A phone an hour ahead: taken at its word it would beat every honest entry for the next hour.
    [Fact]
    public async Task Progress_FutureAt_ClampedToServerNow()
    {
        await using var world = await World.StartAsync();

        await world.PutProgressAsync(Entry(1000, Start.AddHours(1)));

        Assert.Equal(1000, world.Saved!.PositionS);
        Assert.Equal(Start.UtcDateTime, world.Saved.LastPlayed);

        world.Clock.Advance(TimeSpan.FromSeconds(10));
        await world.PutProgressAsync(Entry(50, world.Clock.GetUtcNow()), world.Laptop.Token);

        Assert.Equal(50, world.Saved!.PositionS);
        Assert.Equal(Start.AddSeconds(10).UtcDateTime, world.Saved.LastPlayed);
    }

    [Fact]
    public async Task Progress_ClockAhead_StillMovesForward_OnItsOwn()
    {
        await using var world = await World.StartAsync();
        await world.PutProgressAsync(Entry(1000, Start.AddHours(1)));

        world.Clock.Advance(TimeSpan.FromSeconds(10));
        await world.PutProgressAsync(Entry(1010, Start.AddHours(1).AddSeconds(10)));

        Assert.Equal(1010, world.Saved!.PositionS);
        Assert.Equal(Start.AddSeconds(10).UtcDateTime, world.Saved.LastPlayed);
    }

    [Theory]
    [InlineData("progress")]
    [InlineData("watched")]
    public async Task Progress_OnlyForReachableFile(string route)
    {
        await using var world = await World.StartAsync();
        var hiddenTitle = world.Fixture.Movie("Alien", 103);
        var open = world.Fixture.Folders.All().Single(f => f.Path.EndsWith("open", StringComparison.Ordinal));
        var hidden = await world.Fixture.AddFileAsync(open, "Alien (1979).mkv", hiddenTitle);
        world.Fixture.Owner.SetHidden(TargetKind.Title, hiddenTitle, hidden: true);
        var notMedia = await world.Fixture.AddFileAsync(open, "Trailer (2001).mkv", world.Fixture.Movie("Trailer", 104));
        world.Fixture.Owner.SetAside([notMedia], other: false);

        foreach (var id in new[] { world.ForbiddenFile, hidden, notMedia, 99999 })
        {
            var response = route == "progress"
                ? await world.PutProgressAsync(Entry(100, Start), fileId: id)
                : await world.PutWatchedAsync("{\"watched\":true}", id);

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal(ApiErrorCode.NotFound, await ServerFixture.CodeOf(response));
            Assert.Null(world.Fixture.Progress.Get(world.Sam.Id, id));
        }
    }

    [Theory]
    [InlineData("progress")]
    [InlineData("watched")]
    public async Task Progress_FileDeletedAfterTheCheck_404(string route)
    {
        await using var world = await World.StartAsync();
        world.DeleteTheFileAsTheWriteLands();

        var response = route == "progress"
            ? await world.PutProgressAsync(Entry(100, Start))
            : await world.PutWatchedAsync("{\"watched\":true}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(ApiErrorCode.NotFound, await ServerFixture.CodeOf(response));
    }

    [Fact]
    public async Task Watched_CarriedInEntry()
    {
        await using var world = await World.StartAsync();

        await world.PutProgressAsync(Entry(2900, Start, watched: true));
        Assert.True(world.Saved!.Watched);

        // No word on watched in this one, so it stays as it is.
        await world.PutProgressAsync(Entry(2950, Start));
        Assert.True(world.Saved!.Watched);
        Assert.Equal(2950, world.Saved.PositionS);
    }

    [Fact]
    public async Task Watched_InAnOlderEntry_Ignored()
    {
        await using var world = await World.StartAsync();
        await world.PutProgressAsync(Entry(100, Start, watched: false));

        await world.PutProgressAsync(Entry(2900, Start.AddMinutes(-1), watched: true), world.Laptop.Token);

        Assert.False(world.Saved!.Watched);
    }

    [Fact]
    public async Task Progress_Put_NotifiesProgressChanged_OnlyWhenEntryIsNewer()
    {
        await using var world = await World.StartAsync();
        var notified = new List<int>();
        world.Fixture.Owner.ProgressChanged += notified.Add;
        try
        {
            await world.PutProgressAsync(Entry(200, Start));
            Assert.Equal([world.Sam.Id], notified);

            // Older timestamp from another device loses to Start and raises no spurious change.
            await world.PutProgressAsync(Entry(50, Start.AddMinutes(-5)), world.Laptop.Token);
            Assert.Equal([world.Sam.Id], notified);
            Assert.Equal(200, world.Saved!.PositionS);

            // Newer timestamp wins and notifies listeners.
            await world.PutProgressAsync(Entry(900, Start.AddMinutes(5)), world.Laptop.Token);
            Assert.Equal([world.Sam.Id, world.Sam.Id], notified);
            Assert.Equal(900, world.Saved!.PositionS);
        }
        finally
        {
            world.Fixture.Owner.ProgressChanged -= notified.Add;
        }
    }

    [Fact]
    public async Task Watched_Put_SetsTheFlag_AndClearingKeepsAMidwayPosition()
    {
        await using var world = await World.StartAsync();
        await world.PutProgressAsync(Entry(100, Start));

        Assert.Equal(HttpStatusCode.NoContent, (await world.PutWatchedAsync("{\"watched\":true}")).StatusCode);
        Assert.True(world.Saved!.Watched);
        Assert.Equal(100, world.Saved.PositionS);

        Assert.Equal(HttpStatusCode.NoContent, (await world.PutWatchedAsync("{\"watched\":false}")).StatusCode);
        Assert.False(world.Saved!.Watched);
        Assert.Equal(100, world.Saved.PositionS);
    }

    [Fact]
    public async Task Watched_Put_Clearing_StartsAFinishedFileOver()
    {
        await using var world = await World.StartAsync();
        await world.PutProgressAsync(Entry(2900, Start, watched: true));

        Assert.Equal(HttpStatusCode.NoContent, (await world.PutWatchedAsync("{\"watched\":false}")).StatusCode);

        Assert.False(world.Saved!.Watched);
        Assert.Equal(0, world.Saved.PositionS);
    }

    // ---- Reset progress ----

    [Fact]
    public async Task Progress_Delete_ForgetsTheFlagAndThePosition()
    {
        await using var world = await World.StartAsync();
        await world.PutProgressAsync(Entry(100, Start, watched: true));

        var response = await world.DeleteProgressAsync();

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal((false, 0.0, 3000.0), (world.Saved!.Watched, world.Saved.PositionS, world.Saved.DurationS));
        Assert.Equal(HttpStatusCode.NoContent, (await world.DeleteProgressAsync()).StatusCode); // nothing left to forget
    }

    [Fact]
    public async Task Progress_Delete_OnlyForAReachableFile_AndOnlyTheViewersOwn()
    {
        await using var world = await World.StartAsync();
        world.Fixture.Progress.SaveIfNewer(world.Sam.Id, world.ForbiddenFile, Entry(100, Start, watched: true));
        world.Fixture.Progress.SaveIfNewer(LibraryDatabase.OwnerId, world.File, Entry(700, Start, watched: true));

        foreach (var id in new[] { world.ForbiddenFile, 99999 })
        {
            var response = await world.DeleteProgressAsync(id);

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal(ApiErrorCode.NotFound, await ServerFixture.CodeOf(response));
        }

        await world.DeleteProgressAsync();

        Assert.Equal(100, world.Fixture.Progress.Get(world.Sam.Id, world.ForbiddenFile)!.PositionS);
        Assert.Equal((true, 700.0), (world.Fixture.Progress.Get(LibraryDatabase.OwnerId, world.File)!.Watched,
            world.Fixture.Progress.Get(LibraryDatabase.OwnerId, world.File)!.PositionS));
    }

    // ---- A show's own mark, and its every episode ----

    private static int MarkedShows(World world, int userId)
    {
        using var connection = world.Fixture.Db.Open();
        return connection.ExecuteScalar<int>("SELECT COUNT(*) FROM title_watched WHERE user_id = @userId", new { userId });
    }

    [Fact]
    public async Task ShowWatched_SetsTheShowsOwnMark_LeavesItsEpisodesAlone_AndClearingGivesEverythingBack()
    {
        await using var world = await World.StartAsync();
        var (show, first, second, third) = await world.AddStartedShowAsync();
        var before = new[] { first, second, third }.Select(id => world.Fixture.Progress.Get(world.Sam.Id, id)).ToList();
        Assert.Equal(second, Assert.Single(await world.GetAsync<List<ContinueItem>>("continue")).FileId);

        var response = await world.PutShowAsync("show-watched", show, """{"watched":true}""");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(before, new[] { first, second, third }.Select(id => world.Fixture.Progress.Get(world.Sam.Id, id)));
        Assert.Equal((1, 0), (MarkedShows(world, world.Sam.Id), MarkedShows(world, LibraryDatabase.OwnerId)));

        // What the viewer's app is sent carries the mark, and each episode still says what it is.
        var page = await world.GetAsync<TitleDetailsView>($"titles/{show}");
        Assert.True(page.ShowMarkedWatched);
        Assert.Equal([(true, 2900.0), (false, 600.0), (false, 0.0)], page.Seasons[0].Episodes.Select(e => (e.Watched, e.PositionS)));
        var card = Assert.Single(await world.GetAsync<List<TitleCard>>("titles?kind=Show"));
        Assert.Equal((true, true, false), (card.Watched, card.State!.ShowMarkedWatched, card.State.AllWatched));
        Assert.Empty(await world.GetAsync<List<ContinueItem>>("continue"));

        Assert.Equal(HttpStatusCode.NoContent, (await world.PutShowAsync("show-watched", show, """{"watched":false}""")).StatusCode);

        Assert.Equal(before, new[] { first, second, third }.Select(id => world.Fixture.Progress.Get(world.Sam.Id, id)));
        Assert.False((await world.GetAsync<TitleDetailsView>($"titles/{show}")).ShowMarkedWatched);
        Assert.False(Assert.Single(await world.GetAsync<List<TitleCard>>("titles?kind=Show")).Watched);
        Assert.Equal(second, Assert.Single(await world.GetAsync<List<ContinueItem>>("continue")).FileId);
    }

    [Fact]
    public async Task ShowWatched_ComesBackToContinueWatching_OnceSomethingIsPlayedAfterTheMark()
    {
        await using var world = await World.StartAsync();
        var (show, _, second, _) = await world.AddStartedShowAsync();
        await world.PutShowAsync("show-watched", show, """{"watched":true}""");

        // The fixture's library stamps the mark by the real clock, so the play is dated after that.
        world.Clock.SetUtcNow(DateTimeOffset.UtcNow.AddMinutes(1));
        await world.PutProgressAsync(Entry(900, world.Clock.GetUtcNow()), fileId: second);

        var resume = Assert.Single(await world.GetAsync<List<ContinueItem>>("continue"));
        Assert.Equal((second, 900.0), (resume.FileId, resume.PositionS));
        Assert.True((await world.GetAsync<TitleDetailsView>($"titles/{show}")).ShowMarkedWatched);
    }

    [Fact]
    public async Task ShowWatched_LogsFinished_OnlyWhenTheMarkIsNewlySet()
    {
        await using var world = await World.StartAsync();
        var (show, _, _, _) = await world.AddStartedShowAsync();

        await world.PutShowAsync("show-watched", show, """{"watched":false}""");
        Assert.Empty(Finished(world));

        await world.PutShowAsync("show-watched", show, """{"watched":true}""");
        await world.PutShowAsync("show-watched", show, """{"watched":true}""");

        var entry = Assert.Single(Finished(world));
        Assert.Equal((world.Sam.Id, "Severance"), (entry.UserId, entry.Detail));
    }

    [Fact]
    public async Task EpisodesWatched_MarksEveryFileOfTheShow_AllAtOnce_AndLeavesTheShowsOwnMark()
    {
        await using var world = await World.StartAsync();
        var (show, first, second, third) = await world.AddStartedShowAsync();
        await world.PutShowAsync("show-watched", show, """{"watched":true}""");
        var finishes = Finished(world).Count();

        var response = await world.PutShowAsync("episodes-watched", show, """{"watched":true}""");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.All(new[] { first, second, third }, id => Assert.True(world.Fixture.Progress.Get(world.Sam.Id, id)!.Watched));
        Assert.Null(world.Fixture.Progress.Get(LibraryDatabase.OwnerId, first));
        Assert.Equal(finishes, Finished(world).Count()); // once a day per title, and the show's mark logged it

        Assert.Equal(HttpStatusCode.NoContent, (await world.PutShowAsync("episodes-watched", show, """{"watched":false}""")).StatusCode);

        // The finished file starts over, the one left half-way keeps its place, and the show is still marked.
        Assert.Equal(
            [(false, 0.0), (false, 600.0), (false, 0.0)],
            new[] { first, second, third }.Select(id => world.Fixture.Progress.Get(world.Sam.Id, id)!).Select(p => (p.Watched, p.PositionS)));
        Assert.True((await world.GetAsync<TitleDetailsView>($"titles/{show}")).ShowMarkedWatched);
    }

    [Fact]
    public async Task EpisodesWatched_LogsFinished_OnlyWhenSomethingChanged()
    {
        await using var world = await World.StartAsync();
        var (show, _, _, _) = await world.AddStartedShowAsync();

        await world.PutShowAsync("episodes-watched", show, """{"watched":true}""");
        await world.PutShowAsync("episodes-watched", show, """{"watched":true}""");

        Assert.Equal("Severance", Assert.Single(Finished(world)).Detail);
    }

    [Theory]
    [InlineData("show-watched")]
    [InlineData("episodes-watched")]
    public async Task ShowRoutes_Unreachable_Unknown_OrAMovie_404(string route)
    {
        await using var world = await World.StartAsync();
        var closed = world.Fixture.Folders.All().Single(f => f.Path.EndsWith("closed", StringComparison.Ordinal));
        var elsewhere = world.Fixture.Show("Elsewhere", 202, 1);
        var hidden = await world.Fixture.AddFileAsync(closed, "e1.mkv", elsewhere, (1, 1));

        foreach (var id in new[] { elsewhere, 99999, world.Movie })
        {
            var response = await world.PutShowAsync(route, id, """{"watched":true}""");

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal(ApiErrorCode.NotFound, await ServerFixture.CodeOf(response));
        }

        Assert.Equal(0, MarkedShows(world, world.Sam.Id));
        Assert.Null(world.Fixture.Progress.Get(world.Sam.Id, hidden));
        Assert.Null(world.Saved);
        Assert.Empty(Finished(world));
    }

    [Theory]
    [InlineData("show-watched", "{}")]
    [InlineData("show-watched", "null")]
    [InlineData("show-watched", "not json")]
    [InlineData("episodes-watched", "{}")]
    [InlineData("episodes-watched", "{\"watched\":\"maybe\"}")]
    [InlineData("episodes-watched", "not json")]
    public async Task ShowRoutes_BadBody_400(string route, string json)
    {
        await using var world = await World.StartAsync();
        var (show, _, second, _) = await world.AddStartedShowAsync();

        var response = await world.PutShowAsync(route, show, json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ApiErrorCode.BadRequest, await ServerFixture.CodeOf(response));
        Assert.Equal(0, MarkedShows(world, world.Sam.Id));
        Assert.False(world.Fixture.Progress.Get(world.Sam.Id, second)!.Watched);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("not json")]
    [InlineData("{\"watched\":\"maybe\"}")]
    public async Task Watched_BadBody_400(string json)
    {
        await using var world = await World.StartAsync();

        var response = await world.PutWatchedAsync(json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ApiErrorCode.BadRequest, await ServerFixture.CodeOf(response));
        Assert.Null(world.Saved);
    }

    [Fact]
    public async Task Progress_FeedsHeartbeat()
    {
        await using var world = await World.StartAsync();
        var stream = world.Fixture.Request("GET", $"/api/v1/files/{world.File}/stream", world.Phone.Token);
        await (await world.Fixture.Client.SendAsync(stream, Ct)).Content.ReadAsByteArrayAsync(Ct);

        // Past the 30 s quiet limit twice over, on nothing but reports. A paused player sends no bytes.
        world.Clock.Advance(TimeSpan.FromSeconds(25));
        await world.PutProgressAsync(Entry(100, world.Clock.GetUtcNow()));
        world.Clock.Advance(TimeSpan.FromSeconds(25));
        await world.PutProgressAsync(Entry(100, world.Clock.GetUtcNow()));
        world.Clock.Advance(TimeSpan.FromSeconds(25));

        var session = Assert.Single(world.Fixture.Streams.Current);
        Assert.Equal(100, session.PositionS);
        Assert.Equal(3000, session.DurationS);

        world.Clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Empty(world.Fixture.Streams.Current);
    }

    // A slow clock makes every report older than what is saved. The player is still there.
    [Fact]
    public async Task Progress_OlderEntry_StillFeedsHeartbeat()
    {
        await using var world = await World.StartAsync();
        await world.PutProgressAsync(Entry(500, Start));
        var stream = world.Fixture.Request("GET", $"/api/v1/files/{world.File}/stream", world.Phone.Token);
        await (await world.Fixture.Client.SendAsync(stream, Ct)).Content.ReadAsByteArrayAsync(Ct);

        world.Clock.Advance(TimeSpan.FromSeconds(25));
        await world.PutProgressAsync(Entry(100, Start.AddHours(-1)));
        world.Clock.Advance(TimeSpan.FromSeconds(25));

        Assert.Single(world.Fixture.Streams.Current);
        Assert.Equal(500, world.Saved!.PositionS);
    }

    [Theory]
    [InlineData("{\"positionS\":-1,\"durationS\":3000,\"at\":\"2026-11-05T12:00:00Z\"}")]
    [InlineData("{\"positionS\":1,\"durationS\":-1,\"at\":\"2026-11-05T12:00:00Z\"}")]
    [InlineData("{\"positionS\":\"NaN\",\"durationS\":3000,\"at\":\"2026-11-05T12:00:00Z\"}")]
    [InlineData("{\"positionS\":1,\"durationS\":\"NaN\",\"at\":\"2026-11-05T12:00:00Z\"}")]
    [InlineData("{\"positionS\":\"Infinity\",\"durationS\":3000,\"at\":\"2026-11-05T12:00:00Z\"}")]
    [InlineData("{\"positionS\":1e999,\"durationS\":3000,\"at\":\"2026-11-05T12:00:00Z\"}")]
    [InlineData("{\"positionS\":1,\"durationS\":1e999,\"at\":\"2026-11-05T12:00:00Z\"}")]
    [InlineData("{\"positionS\":1e12,\"durationS\":3000,\"at\":\"2026-11-05T12:00:00Z\"}")]
    [InlineData("{\"positionS\":1,\"durationS\":1e12,\"at\":\"2026-11-05T12:00:00Z\"}")]
    [InlineData("{\"positionS\":1,\"durationS\":3000}")]
    [InlineData("{\"durationS\":3000,\"at\":\"2026-11-05T12:00:00Z\"}")]
    [InlineData("{\"positionS\":1,\"at\":\"2026-11-05T12:00:00Z\"}")]
    [InlineData("{\"at\":\"2026-11-05T12:00:00Z\"}")]
    [InlineData("{\"positionS\":1,\"durationS\":3000,\"at\":\"yesterday\"}")]
    [InlineData("null")]
    [InlineData("not json")]
    public async Task Progress_NaNOrNegative_Rejected(string json)
    {
        await using var world = await World.StartAsync();

        var response = await world.PutRawProgressAsync(json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ApiErrorCode.BadRequest, await ServerFixture.CodeOf(response));
        Assert.Null(world.Saved);
    }

    [Fact]
    public async Task Progress_NoPosition_KeepsTheSavedOne()
    {
        await using var world = await World.StartAsync();
        await world.PutProgressAsync(Entry(500, Start));

        await world.PutRawProgressAsync("{\"durationS\":3000,\"at\":\"2026-11-05T12:00:00Z\"}");

        Assert.Equal(500, world.Saved!.PositionS);
    }

    [Fact]
    public async Task Progress_NoWordOnWatched_IsFine()
    {
        await using var world = await World.StartAsync();

        var response = await world.PutRawProgressAsync("{\"positionS\":1,\"durationS\":3000,\"at\":\"2026-11-05T12:00:00Z\"}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task Progress_BadBody_FeedsNoHeartbeat()
    {
        await using var world = await World.StartAsync();
        var stream = world.Fixture.Request("GET", $"/api/v1/files/{world.File}/stream", world.Phone.Token);
        await (await world.Fixture.Client.SendAsync(stream, Ct)).Content.ReadAsByteArrayAsync(Ct);

        await world.PutRawProgressAsync("{\"positionS\":1e999,\"durationS\":3000,\"at\":\"2026-11-05T12:00:00Z\"}");

        Assert.Equal(0, Assert.Single(world.Fixture.Streams.Current).PositionS);
    }
}
