using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using ReelCabin.Addons;
using ReelCabin.Core.Accounts;
using ReelCabin.Core.Library;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Storage;
using ReelCabin.Tests;

namespace ReelCabin.Server.Tests;

/// <summary>Downloading at a lower quality over TestHost, with a module whose copies are ready when a test says so.</summary>
public sealed class SmallerCopyTests : IAsyncLifetime
{
    private readonly SteppedClock _clock = new();
    private readonly FakeQuality _module = new();
    private ServerFixture _fixture = null!;
    private LibraryFolder _open = null!;
    private int _file;
    private int _other;
    private int _forbidden;
    private Account _sam = null!;
    private IssuedDevice _phone = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string PathOfFile => Path.Combine(_open.Path, "Heat (1995).mkv");

    public async ValueTask InitializeAsync()
    {
        _fixture = await ServerFixture.StartTestHostAsync(_clock);
        _fixture.Quality = _module;
        _open = _fixture.AddFolder("open");
        _file = await _fixture.AddFileAsync(_open, "Heat (1995).mkv", _fixture.Movie("Heat", 101));
        _other = await _fixture.AddFileAsync(_open, "Alien (1979).mkv", _fixture.Movie("Alien", 103));
        _forbidden = await _fixture.AddFileAsync(_fixture.AddFolder("closed"), "Ronin (1998).mkv", _fixture.Movie("Ronin", 102));
        _sam = _fixture.NewPerson("Sam", [_open.Id]);
        _phone = NewDevice();
    }

    public ValueTask DisposeAsync() => _fixture.DisposeAsync();

    [Fact]
    public async Task ACopy_IsMadeThenDownloaded()
    {
        var begun = await BegunAsync();
        Assert.Equal((SmallerCopyProgress.Working, 25, null, "Heat (1995) (720p).mkv"), (begun.State, begun.Percent, begun.SizeBytes, begun.FileName));
        Assert.Equal((PathOfFile, "720p"), _module.Copies[0].Request);
        await AssertErrorAsync(HttpStatusCode.ServiceUnavailable, ApiErrorCode.QualityBusy, await GetAsync($"smaller/{begun.Copy}/file"));

        _module.Copies[0].State = SmallerCopyState.Ready;
        var ready = await StateAsync(begun);
        Assert.Equal((SmallerCopyProgress.Ready, 100, FakeCopy.Bytes.Length), (ready.State, ready.Percent, ready.SizeBytes));

        var response = await GetAsync($"smaller/{begun.Copy}/file");
        Assert.Equal($"\"{begun.Copy}\"", response.Headers.ETag!.Tag);
        Assert.Equal(FakeCopy.Bytes, await response.Content.ReadAsByteArrayAsync(Ct));
    }

    [Fact]
    public async Task ADownloadThatBrokeOff_GoesOn()
    {
        var copy = await ReadyAsync();

        var response = await GetAsync($"smaller/{copy.Copy}/file", range: "bytes=250000-", version: copy.Copy);

        Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
        Assert.Equal(FakeCopy.Bytes[250_000..], await response.Content.ReadAsByteArrayAsync(Ct));
    }

    [Fact]
    public async Task ARangeOfAnotherCopy_StartsOver()
    {
        var copy = await ReadyAsync();

        var response = await GetAsync($"smaller/{copy.Copy}/file", range: "bytes=250000-", version: "0123");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(FakeCopy.Bytes.Length, (await response.Content.ReadAsByteArrayAsync(Ct)).Length);
    }

    [Fact]
    public async Task AskingAgain_IsTheSameCopy_UntilTheFileOrTheChoiceChanges()
    {
        var first = await BegunAsync();
        Assert.Equal(first.Copy, (await BegunAsync()).Copy);

        var smaller = await BegunAsync("1080p");
        Assert.NotEqual(first.Copy, smaller.Copy);
        await Wait.UntilAsync(() => _module.Copies[0].Disposed);
        await AssertErrorAsync(HttpStatusCode.NotFound, ApiErrorCode.NotFound, await GetAsync($"smaller/{first.Copy}"));

        await File.WriteAllBytesAsync(PathOfFile, new byte[5000], Ct);
        Assert.NotEqual(smaller.Copy, (await BegunAsync("1080p")).Copy);
    }

    [Fact]
    public async Task AFailedCopy_SaysSo_AndAskingAgainTriesAgain()
    {
        var first = await BegunAsync();
        _module.Copies[0].State = SmallerCopyState.Failed;

        Assert.Equal(SmallerCopyProgress.Failed, (await StateAsync(first)).State);
        await AssertErrorAsync(HttpStatusCode.NotFound, ApiErrorCode.NotFound, await GetAsync($"smaller/{first.Copy}/file"));
        Assert.Equal(SmallerCopyProgress.Working, (await BegunAsync()).State);
    }

    [Fact]
    public async Task OneIsMadeAtATime_AndAReadyCopyStaysWhenTheNextHasToWait()
    {
        var mine = await ReadyAsync();
        var tablet = NewDevice();
        await BegunAsync(token: tablet.Token);

        await AssertErrorAsync(HttpStatusCode.ServiceUnavailable, ApiErrorCode.QualityBusy, await BeginAsync(file: _other));

        Assert.Equal(HttpStatusCode.OK, (await GetAsync($"smaller/{mine.Copy}/file")).StatusCode);
    }

    [Fact]
    public async Task ACopy_LeavesAPlaceForSomeoneWhoPlays()
    {
        await BegunAsync();
        var tv = NewDevice();

        Assert.Equal(HttpStatusCode.OK, (await PlayAsync(tv.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await PlayAsync(NewDevice().Token)).StatusCode);

        _module.Copies[0].State = SmallerCopyState.Ready;
        _clock.Advance(TimeSpan.FromSeconds(6));
        Assert.Equal(HttpStatusCode.OK, (await PlayAsync(NewDevice().Token)).StatusCode);
    }

    [Fact]
    public async Task WatchingNow_ShowsItWhileItIsMade_ForAsLongAsThatTakes()
    {
        await BegunAsync();

        for (var i = 0; i < 24; i++) _clock.Advance(TimeSpan.FromSeconds(5));

        var row = Assert.Single(_fixture.Streams.Current);
        Assert.Equal((_file, true, "720p"), (row.FileId, row.IsDownload, row.Quality));
    }

    [Fact]
    public async Task TheOwnersStop_EndsIt_AndKeepsTheDeviceOffForAMinute()
    {
        var copy = await BegunAsync();

        _fixture.Streams.Stop(_fixture.Streams.Current[0].Id);

        await Wait.UntilAsync(() => _module.Copies[0].Disposed);
        await AssertErrorAsync(HttpStatusCode.NotFound, ApiErrorCode.NotFound, await GetAsync($"smaller/{copy.Copy}"));
        await AssertErrorAsync(HttpStatusCode.Forbidden, ApiErrorCode.StreamStopped, await BeginAsync());
    }

    [Fact]
    public async Task TheOwnersStop_CutsADownload()
    {
        var copy = await ReadyAsync();
        _module.Copies[0].ReadsHang = new TaskCompletionSource();
        var response = await GetAsync($"smaller/{copy.Copy}/file", completion: HttpCompletionOption.ResponseHeadersRead);

        _fixture.Streams.Stop(_fixture.Streams.Current[0].Id);

        await Assert.ThrowsAnyAsync<Exception>(() => response.Content.ReadAsByteArrayAsync(Ct));
        await AssertErrorAsync(HttpStatusCode.Forbidden, ApiErrorCode.StreamStopped, await GetAsync($"smaller/{copy.Copy}/file"));
    }

    [Fact]
    public async Task WithoutThePermission_EveryRouteSaysSo()
    {
        var copy = await ReadyAsync();
        _fixture.Service.SetCanDownload(_sam.Id, false);

        await AssertErrorAsync(HttpStatusCode.Forbidden, ApiErrorCode.DownloadsOff, await BeginAsync());
        await AssertErrorAsync(HttpStatusCode.Forbidden, ApiErrorCode.DownloadsOff, await GetAsync($"smaller/{copy.Copy}"));
        await AssertErrorAsync(HttpStatusCode.Forbidden, ApiErrorCode.DownloadsOff, await GetAsync($"smaller/{copy.Copy}/file"));
    }

    [Fact]
    public async Task AFileTheViewerCannotSee_IsNotFound()
    {
        await AssertErrorAsync(HttpStatusCode.NotFound, ApiErrorCode.NotFound, await BeginAsync(file: _forbidden));
        Assert.Empty(_module.Copies);
    }

    [Fact]
    public async Task AccessTakenAway_EndsTheCopyThatIsBeingMade_AndTheOneThatIsReady()
    {
        var ready = await ReadyAsync();
        var tablet = NewDevice();
        await BegunAsync(token: tablet.Token);

        _fixture.Service.SetFolders(_sam.Id, []);

        await AssertErrorAsync(HttpStatusCode.NotFound, ApiErrorCode.NotFound, await GetAsync($"smaller/{ready.Copy}/file"));
        await Wait.UntilAsync(() => _module.Copies[1].Disposed);
    }

    [Fact]
    public async Task AnotherDevice_CannotReachIt()
    {
        var copy = await ReadyAsync();
        var tablet = NewDevice();

        await AssertErrorAsync(HttpStatusCode.NotFound, ApiErrorCode.NotFound, await GetAsync($"smaller/{copy.Copy}", tablet.Token));
        await AssertErrorAsync(HttpStatusCode.NotFound, ApiErrorCode.NotFound, await GetAsync($"smaller/{copy.Copy}/file", tablet.Token));
        await AssertErrorAsync(HttpStatusCode.NotFound, ApiErrorCode.NotFound, await DeleteAsync(copy, tablet.Token));
        Assert.False(_module.Copies[0].Disposed);
    }

    [Fact]
    public async Task ItGoes_WhenTheDeviceClosesIt_IsSignedOut_OrAsksForNothing()
    {
        var closed = await ReadyAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync(closed)).StatusCode);
        await Wait.UntilAsync(() => _module.Copies[0].Disposed);

        await ReadyAsync();
        _clock.Advance(TimeSpan.FromMinutes(29));
        Assert.False(_module.Copies[1].Disposed);
        _clock.Advance(TimeSpan.FromMinutes(2));
        await Wait.UntilAsync(() => _module.Copies[1].Disposed);

        await BegunAsync();
        _fixture.Service.SignOutDevice(_phone.Device.Id);
        await Wait.UntilAsync(() => _module.Copies[2].Disposed);
    }

    [Theory]
    [InlineData(AddonError.Busy, HttpStatusCode.ServiceUnavailable, ApiErrorCode.QualityBusy)]
    [InlineData(AddonError.NotOffered, HttpStatusCode.BadRequest, ApiErrorCode.BadRequest)]
    [InlineData(AddonError.Unavailable, HttpStatusCode.NotFound, ApiErrorCode.NotFound)]
    public async Task ARefusalOfTheModule_LeavesNoStreamAndNoPlaceTaken(AddonError error, HttpStatusCode status, ApiErrorCode code)
    {
        _module.Problem = new AddonException(error);
        await AssertErrorAsync(status, code, await BeginAsync());

        _module.Problem = null;
        Assert.Equal(HttpStatusCode.OK, (await BeginAsync()).StatusCode);
    }

    private IssuedDevice NewDevice() => _fixture.Devices.Issue(_sam.Id, "Phone", "198.51.100.1");

    private static async Task AssertErrorAsync(HttpStatusCode status, ApiErrorCode code, HttpResponseMessage response) =>
        Assert.Equal((status, code), (response.StatusCode, await ServerFixture.CodeOf(response)));

    private Task<HttpResponseMessage> BeginAsync(string choice = "720p", string? token = null, int? file = null)
    {
        var request = _fixture.Request("POST", $"/api/v1/files/{file ?? _file}/smaller", token ?? _phone.Token);
        request.Content = JsonContent.Create(new SmallerCopyRequest(choice), options: ApiJson.Options);
        return _fixture.Client.SendAsync(request, Ct);
    }

    private async Task<SmallerCopyReply> BegunAsync(string choice = "720p", string? token = null)
    {
        var response = await BeginAsync(choice, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<SmallerCopyReply>(ApiJson.Options, Ct))!;
    }

    private async Task<SmallerCopyReply> ReadyAsync()
    {
        var copy = await BegunAsync();
        _module.Copies[^1].State = SmallerCopyState.Ready;
        // The next look finds it done and gives its place away.
        _clock.Advance(TimeSpan.FromSeconds(6));
        return copy;
    }

    private async Task<SmallerCopyReply> StateAsync(SmallerCopyReply copy) =>
        (await (await GetAsync($"smaller/{copy.Copy}")).Content.ReadFromJsonAsync<SmallerCopyReply>(ApiJson.Options, Ct))!;

    private Task<HttpResponseMessage> PlayAsync(string token)
    {
        var request = _fixture.Request("POST", $"/api/v1/files/{_file}/quality", token);
        request.Content = JsonContent.Create(new OpenQualityRequest("720p"), options: ApiJson.Options);
        return _fixture.Client.SendAsync(request, Ct);
    }

    private Task<HttpResponseMessage> DeleteAsync(SmallerCopyReply copy, string? token = null) =>
        _fixture.Client.SendAsync(_fixture.Request("DELETE", $"/api/v1/smaller/{copy.Copy}", token ?? _phone.Token), Ct);

    private Task<HttpResponseMessage> GetAsync(
        string route, string? token = null, string? range = null, string? version = null, HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead)
    {
        var request = _fixture.Request("GET", $"/api/v1/{route}", token ?? _phone.Token);
        if (range is not null) request.Headers.Range = RangeHeaderValue.Parse(range);
        if (version is not null) request.Headers.IfRange = new RangeConditionHeaderValue($"\"{version}\"");
        return _fixture.Client.SendAsync(request, completion, Ct);
    }
}
