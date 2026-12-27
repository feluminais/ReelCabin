using System.Net;
using System.Net.Http.Json;
using ReelCabin.Addons;
using ReelCabin.Core.Accounts;
using ReelCabin.Core.Library;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Storage;
using ReelCabin.Tests;

namespace ReelCabin.Server.Tests;

/// <summary>
/// Playing at a lower quality over TestHost, with a module that converts nothing: who may, for how long, how many at
/// once, and what a name in a route can reach.
/// </summary>
public sealed class QualityEndpointTests : IAsyncLifetime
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
        _phone = NewDevice("Phone");
    }

    public ValueTask DisposeAsync() => _fixture.DisposeAsync();

    // ---- What a file offers ----

    [Fact]
    public async Task File_OffersTheQualitiesBelowItsOwn()
    {
        var offer = (await FileAsync()).Quality!;

        Assert.Equal((2160, 18_400_000L), (offer.SourceHeight, offer.SourceBitsPerSecond));
        Assert.Equal([new QualityOption("1080p", 1080, 8_000_000), new QualityOption("720p", 720, 4_000_000)], offer.Choices);
    }

    [Fact]
    public async Task File_IsLookedAtOnceUntilItChanges()
    {
        await FileAsync();
        await FileAsync();
        Assert.Equal(1, _module.Inspections);

        await File.WriteAllBytesAsync(PathOfFile, new byte[5000], Ct);
        await FileAsync();
        Assert.Equal(2, _module.Inspections);
    }

    [Fact]
    public async Task File_AnswersWithoutTheOffer_WhenTheModuleIsSlow_AndHasItNextTime()
    {
        _module.InspectionHangs = new TaskCompletionSource();
        var asked = FileAsync();
        await Wait.UntilAsync(() => _module.Inspections == 1);

        while (!asked.IsCompleted)
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(5, Ct);
        }

        Assert.Null((await asked).Quality);

        _module.InspectionHangs.SetResult();
        Assert.NotNull((await FileAsync()).Quality);
    }

    [Theory]
    [InlineData(AddonError.Unreadable, 1)]
    [InlineData(AddonError.Unavailable, 2)]
    public async Task File_TheModuleCannotUse_HasNoOffer(AddonError error, int inspections)
    {
        _module.Problem = new AddonException(error);

        Assert.Null((await FileAsync()).Quality);
        Assert.Null((await FileAsync()).Quality);
        Assert.Equal(inspections, _module.Inspections);
    }

    [Fact]
    public async Task WithoutAModule_NothingIsOffered_AndTheRoutesAreNotFound()
    {
        var session = await OpenedAsync();
        _fixture.Quality = null;

        Assert.Null((await FileAsync()).Quality);
        await AssertErrorAsync(HttpStatusCode.NotFound, ApiErrorCode.NotFound, await OpenAsync());
        await AssertErrorAsync(HttpStatusCode.NotFound, ApiErrorCode.NotFound, await GetAsync(session.Playlist));
        await AssertErrorAsync(HttpStatusCode.NotFound, ApiErrorCode.NotFound, await GetAsync("speedtest"));
    }

    // ---- Playing ----

    [Fact]
    public async Task Open_HandsTheModuleTheFileAndTheRequest()
    {
        var session = await OpenedAsync(new OpenQualityRequest("720p", 600.5, 1));

        Assert.Equal(new QualityRequest(PathOfFile, "720p", 600.5, 1), Assert.Single(_module.Playbacks).Request);
        Assert.Equal($"quality/{session.Session}/index.m3u8", session.Playlist);
        Assert.Equal(
            [new QualitySubtitleFile("0.ass", "eng", "Signs", true, false), new QualitySubtitleFile("1.srt", "ukr", null, false, false)], session.Subtitles);
    }

    [Fact]
    public async Task Playlist_PartsAndSubtitles_AreServed()
    {
        var session = (await OpenedAsync()).Session;

        var playlist = await GetAsync($"quality/{session}/index.m3u8");
        Assert.Equal(_module.Playbacks[0].Playlist, await playlist.Content.ReadAsStringAsync(Ct));
        Assert.Equal("application/vnd.apple.mpegurl", playlist.Content.Headers.ContentType!.MediaType);
        Assert.Equal([1, 2, 3], await BytesAsync($"quality/{session}/init.mp4"));
        Assert.Equal([9, 1], await BytesAsync($"quality/{session}/1.srt"));

        var part = await GetAsync($"quality/{session}/3.m4s");
        Assert.Equal("video/mp4", part.Content.Headers.ContentType!.MediaType);
        Assert.Equal(Enumerable.Repeat((byte)3, FakeQuality.PartBytes), await part.Content.ReadAsByteArrayAsync(Ct));
    }

    [Theory]
    [InlineData("99.m4s")]
    [InlineData("00.m4s")]
    [InlineData("-1.m4s")]
    [InlineData("+1.m4s")]
    [InlineData("1.M4S")]
    [InlineData("1.m4s.exe")]
    [InlineData("1234567.m4s")]
    [InlineData("%D9%A1.m4s")]
    [InlineData("init.mp4%20")]
    [InlineData("INIT.MP4")]
    [InlineData("0.srt")]
    [InlineData("7.ass")]
    [InlineData("0.vtt")]
    [InlineData("..")]
    [InlineData("..%2F..%2Findex.m3u8")]
    [InlineData("..%5C..%5Clibrary.db")]
    [InlineData("C:%5CWindows%5Cwin.ini")]
    [InlineData("Heat%20(1995).mkv")]
    public async Task ANameThePlaylistDoesNotHave_IsNotFound(string name)
    {
        var session = (await OpenedAsync()).Session;

        await AssertErrorAsync(HttpStatusCode.NotFound, ApiErrorCode.NotFound, await GetAsync($"quality/{session}/{name}"));
    }

    [Fact]
    public async Task WatchingNow_NamesTheQualityAndCountsTheBytes()
    {
        var session = (await OpenedAsync()).Session;
        await BytesAsync($"quality/{session}/0.m4s");

        var row = Assert.Single(_fixture.Streams.Current);
        Assert.Equal(("Heat", "720p", false), (row.Title, row.Quality, row.IsDownload));
        Assert.True(row.MbitPerSecond > 0);
    }

    [Theory]
    [InlineData("{\"choice\":\"\"}")]
    [InlineData("{\"choice\":\"a name much longer than any\"}")]
    [InlineData("{\"startS\":5}")]
    [InlineData("{\"choice\":\"720p\",\"startS\":-1}")]
    [InlineData("{\"choice\":\"720p\",\"startS\":1e300}")]
    [InlineData("{\"choice\":\"720p\",\"audioTrack\":-1}")]
    [InlineData("{\"choice\":\"720p\",\"audioTrack\":100}")]
    [InlineData("not json")]
    public async Task Open_ABodyThatMakesNoSense_IsRefused(string body)
    {
        using var request = _fixture.Request("POST", $"/api/v1/files/{_file}/quality", _phone.Token);
        request.Content = new StringContent(body);

        await AssertErrorAsync(HttpStatusCode.BadRequest, ApiErrorCode.BadRequest, await _fixture.Client.SendAsync(request, Ct));
        Assert.Empty(_module.Playbacks);
    }

    [Theory]
    [InlineData(AddonError.NotOffered, HttpStatusCode.BadRequest, ApiErrorCode.BadRequest)]
    [InlineData(AddonError.Unreadable, HttpStatusCode.BadRequest, ApiErrorCode.BadRequest)]
    [InlineData(AddonError.Busy, HttpStatusCode.ServiceUnavailable, ApiErrorCode.QualityBusy)]
    [InlineData(AddonError.Unavailable, HttpStatusCode.NotFound, ApiErrorCode.NotFound)]
    public async Task Open_TheModulesRefusal_BecomesACode_AndLeavesThePlaceFree(AddonError error, HttpStatusCode status, ApiErrorCode code)
    {
        _module.Problem = new AddonException(error);
        for (var i = 0; i < 3; i++) await AssertErrorAsync(status, code, await OpenAsync());

        _module.Problem = null;
        await OpenedAsync();
        await OpenedAsync(token: NewDevice("Tablet").Token);
    }

    [Fact]
    public async Task Open_AFileThatIsGone_IsMissing()
    {
        File.Delete(PathOfFile);

        await AssertErrorAsync(HttpStatusCode.NotFound, ApiErrorCode.FileMissing, await OpenAsync());
    }

    // ---- Whose it is ----

    [Fact]
    public async Task Open_AFileOutOfReach_IsNotFound()
    {
        await AssertErrorAsync(HttpStatusCode.NotFound, ApiErrorCode.NotFound, await OpenAsync(file: _forbidden));
        await AssertErrorAsync(HttpStatusCode.NotFound, ApiErrorCode.NotFound, await OpenAsync(file: 999));
        Assert.Empty(_module.Playbacks);
    }

    [Fact]
    public async Task ASession_AnswersOnlyTheDeviceThatOpenedIt()
    {
        var session = await OpenedAsync();
        var tablet = NewDevice("Tablet").Token;

        await AssertErrorAsync(HttpStatusCode.NotFound, ApiErrorCode.NotFound, await GetAsync(session.Playlist, tablet));
        await AssertErrorAsync(HttpStatusCode.NotFound, ApiErrorCode.NotFound, await GetAsync($"quality/{session.Session}/0.m4s", tablet));
        await AssertErrorAsync(HttpStatusCode.NotFound, ApiErrorCode.NotFound, await CloseAsync(session, tablet));
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(session.Playlist)).StatusCode);
    }

    [Fact]
    public async Task AccessTakenAway_EndsItMidPlay()
    {
        var session = await OpenedAsync();
        await BytesAsync($"quality/{session.Session}/0.m4s");

        _fixture.Service.SetFolders(_sam.Id, []);
        await Wait.UntilAsync(() => _module.Playbacks[0].Rested == 1);

        await AssertErrorAsync(HttpStatusCode.NotFound, ApiErrorCode.NotFound, await GetAsync($"quality/{session.Session}/1.m4s"));
        Assert.Empty(_fixture.Streams.Current);
    }

    [Fact]
    public async Task TheOwnersStop_EndsIt_AndSaysSo()
    {
        var session = await OpenedAsync();
        await BytesAsync($"quality/{session.Session}/0.m4s");

        Assert.True(_fixture.Streams.Stop(Assert.Single(_fixture.Streams.Current).Id));

        Assert.Equal(1, _module.Playbacks[0].Rested);
        await AssertErrorAsync(HttpStatusCode.Forbidden, ApiErrorCode.StreamStopped, await GetAsync($"quality/{session.Session}/1.m4s"));
        await AssertErrorAsync(HttpStatusCode.Forbidden, ApiErrorCode.StreamStopped, await OpenAsync());
        Assert.Single(_module.Playbacks);
    }

    [Fact]
    public async Task TheOwnersStop_AnswersARequestThatWaits()
    {
        var session = await OpenedAsync();
        _module.Playbacks[0].PartsHang = new TaskCompletionSource();
        var waiting = GetAsync($"quality/{session.Session}/1.m4s");
        await Wait.UntilAsync(() => _module.Playbacks[0].PartsAsked == 1);

        _fixture.Streams.Stop(Assert.Single(_fixture.Streams.Current).Id);

        await AssertErrorAsync(HttpStatusCode.Forbidden, ApiErrorCode.StreamStopped, await waiting);
    }

    [Fact]
    public async Task SigningTheDeviceOut_EndsIt()
    {
        var session = await OpenedAsync();

        _fixture.Service.SignOutDevice(_phone.Device.Id);

        await Wait.UntilAsync(() => _module.Playbacks[0].Disposed);
        await AssertErrorAsync(HttpStatusCode.Unauthorized, ApiErrorCode.Unauthorized, await GetAsync(session.Playlist));
    }

    [Fact]
    public async Task DisablingTheAccount_EndsIt()
    {
        await OpenedAsync();

        _fixture.Service.Disable(_sam.Id, disabled: true);

        await Wait.UntilAsync(() => _module.Playbacks[0].Disposed);
    }

    [Fact]
    public async Task Close_EndsItAtOnce()
    {
        var session = await OpenedAsync();

        Assert.Equal(HttpStatusCode.NoContent, (await CloseAsync(session)).StatusCode);

        await Wait.UntilAsync(() => _module.Playbacks[0].Disposed);
        await AssertErrorAsync(HttpStatusCode.NotFound, ApiErrorCode.NotFound, await GetAsync(session.Playlist));
        await AssertErrorAsync(HttpStatusCode.NotFound, ApiErrorCode.NotFound, await CloseAsync(session));
    }

    [Fact]
    public async Task StoppingTheServer_EndsEverything()
    {
        await OpenedAsync();
        await OpenedAsync(token: NewDevice("Tablet").Token);

        await _fixture.App.StopAsync(Ct);

        await Wait.UntilAsync(() => _module.Playbacks.All(playback => playback.Disposed));
    }

    // ---- How many ----

    [Fact]
    public async Task ChangingTheQuality_ConvertsOnlyTheNewest_AndKeepsTheOneBefore()
    {
        var first = await OpenedAsync();
        _module.Playbacks[0].PartsHang = new TaskCompletionSource();
        var waiting = GetAsync($"quality/{first.Session}/1.m4s");
        await Wait.UntilAsync(() => _module.Playbacks[0].PartsAsked == 1);

        var second = await OpenedAsync(new OpenQualityRequest("1080p", 30));

        // The player still reads the first while it opens the second, and is told to wait.
        await AssertErrorAsync(HttpStatusCode.ServiceUnavailable, ApiErrorCode.QualityBusy, await waiting);
        await AssertErrorAsync(HttpStatusCode.ServiceUnavailable, ApiErrorCode.QualityBusy, await GetAsync($"quality/{first.Session}/1.m4s"));
        Assert.Equal((1, 1, false), (_module.Playbacks[0].Rested, _module.Playbacks[0].PartsAsked, _module.Playbacks[0].Disposed));
        Assert.Equal(FakeQuality.PartBytes, (await BytesAsync($"quality/{second.Session}/1.m4s")).Length);

        // A device still takes one place, so there is room for another.
        await OpenedAsync(token: NewDevice("Tablet").Token);

        await OpenedAsync(new OpenQualityRequest("720p", 60));
        await Wait.UntilAsync(() => _module.Playbacks[0].Disposed);
        Assert.Equal([true, false, false, false], _module.Playbacks.Select(playback => playback.Disposed));
    }

    [Fact]
    public async Task AChangeOfQualityThatFails_LeavesTheOneBeforePlaying()
    {
        var first = await OpenedAsync();
        _module.Problem = new AddonException(AddonError.NotOffered);
        await AssertErrorAsync(HttpStatusCode.BadRequest, ApiErrorCode.BadRequest, await OpenAsync(new OpenQualityRequest("1080p")));
        _module.Problem = null;

        Assert.Equal(FakeQuality.PartBytes, (await BytesAsync($"quality/{first.Session}/1.m4s")).Length);
    }

    [Fact]
    public async Task ClosingTheNewest_LetsTheOneBeforeGoOn()
    {
        var first = await OpenedAsync();
        await CloseAsync(await OpenedAsync(new OpenQualityRequest("1080p")));

        Assert.Equal(FakeQuality.PartBytes, (await BytesAsync($"quality/{first.Session}/1.m4s")).Length);
    }

    [Fact]
    public async Task TwoAreConvertedAtOnce_AndAQuietOneMakesRoom()
    {
        var phone = await OpenedAsync();
        var tablet = NewDevice("Tablet").Token;
        var tv = NewDevice("TV").Token;
        await OpenedAsync(token: tablet);
        await AssertErrorAsync(HttpStatusCode.ServiceUnavailable, ApiErrorCode.QualityBusy, await OpenAsync(token: tv));

        // The refusal took nothing: both still play, and only the phone goes on asking.
        for (var i = 0; i < 8; i++)
        {
            await BytesAsync($"quality/{phone.Session}/0.m4s");
            _clock.Advance(TimeSpan.FromSeconds(5));
        }

        Assert.Equal([0, 1], _module.Playbacks.Select(playback => playback.Rested));
        await OpenedAsync(new OpenQualityRequest("720p"), tv, _other);
    }

    [Fact]
    public async Task AfterALongPause_ItGoesOn_WhenThereIsRoom()
    {
        var phone = await OpenedAsync();
        _clock.Advance(TimeSpan.FromMinutes(90));
        Assert.Equal(1, _module.Playbacks[0].Rested);
        Assert.Empty(_fixture.Streams.Current);

        Assert.Equal(FakeQuality.PartBytes, (await BytesAsync($"quality/{phone.Session}/2.m4s")).Length);

        _clock.Advance(TimeSpan.FromMinutes(5));
        await OpenedAsync(token: NewDevice("Tablet").Token);
        await OpenedAsync(token: NewDevice("TV").Token);
        await AssertErrorAsync(HttpStatusCode.ServiceUnavailable, ApiErrorCode.QualityBusy, await GetAsync($"quality/{phone.Session}/3.m4s"));
        Assert.False(_module.Playbacks[0].Disposed);
    }

    [Fact]
    public async Task ASessionNobodyComesBackTo_IsForgotten()
    {
        await OpenedAsync();

        _clock.Advance(TimeSpan.FromHours(13));

        await Wait.UntilAsync(() => _module.Playbacks[0].Disposed);
    }

    [Fact]
    public async Task APartThatTakesTooLong_IsRefusedInTime()
    {
        var session = await OpenedAsync();
        _module.Playbacks[0].PartsHang = new TaskCompletionSource();
        var waiting = GetAsync($"quality/{session.Session}/1.m4s");
        await Wait.UntilAsync(() => _module.Playbacks[0].PartsAsked == 1);

        _clock.Advance(TimeSpan.FromSeconds(26));

        await AssertErrorAsync(HttpStatusCode.ServiceUnavailable, ApiErrorCode.QualityBusy, await waiting);
    }

    // ---- The connection test ----

    [Theory]
    [InlineData("speedtest?bytes=1", 1)]
    [InlineData("speedtest?bytes=100000", 100_000)]
    [InlineData("speedtest", 8 * 1024 * 1024)]
    public async Task SpeedTest_SendsWhatWasAsked(string route, int bytes) => Assert.Equal(bytes, (await BytesAsync(route)).Length);

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("8388609")]
    [InlineData("99999999999")]
    [InlineData("many")]
    public async Task SpeedTest_SendsNoMoreThanItsLimit(string bytes) =>
        await AssertErrorAsync(HttpStatusCode.BadRequest, ApiErrorCode.BadRequest, await GetAsync($"speedtest?bytes={bytes}"));

    [Fact]
    public async Task SpeedTest_RunsOneAtATimeForEachDevice_AndIsNoStream()
    {
        using var running = await _fixture.Client.SendAsync(
            _fixture.Request("GET", "/api/v1/speedtest", _phone.Token), HttpCompletionOption.ResponseHeadersRead, Ct);

        await AssertErrorAsync(HttpStatusCode.ServiceUnavailable, ApiErrorCode.Busy, await GetAsync("speedtest?bytes=1"));
        Assert.Single(await BytesAsync("speedtest?bytes=1", NewDevice("Tablet").Token));
        Assert.Empty(_fixture.Streams.Current);

        Assert.Equal(8 * 1024 * 1024, (await running.Content.ReadAsByteArrayAsync(Ct)).Length);
        // The client can have the last byte a moment before the server is done with the request.
        while (!(await GetAsync("speedtest?bytes=1")).IsSuccessStatusCode) await Task.Delay(10, Ct);
    }

    [Fact]
    public async Task SpeedTest_HasAShareForEachAccount()
    {
        for (var i = 0; i < 20; i++) await BytesAsync("speedtest?bytes=1");

        await AssertErrorAsync(HttpStatusCode.ServiceUnavailable, ApiErrorCode.Busy, await GetAsync("speedtest?bytes=1"));
    }

    // ---- Helpers ----

    private IssuedDevice NewDevice(string name) => _fixture.Devices.Issue(_sam.Id, name, "198.51.100.1");

    private Task<HttpResponseMessage> GetAsync(string route, string? token = null) =>
        _fixture.Client.SendAsync(_fixture.Request("GET", $"/api/v1/{route}", token ?? _phone.Token), Ct);

    private async Task<byte[]> BytesAsync(string route, string? token = null)
    {
        var response = await GetAsync(route, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsByteArrayAsync(Ct);
    }

    private async Task<FileReply> FileAsync() =>
        (await (await GetAsync($"files/{_file}")).Content.ReadFromJsonAsync<FileReply>(ApiJson.Options, Ct))!;

    private Task<HttpResponseMessage> OpenAsync(OpenQualityRequest? body = null, string? token = null, int? file = null)
    {
        var request = _fixture.Request("POST", $"/api/v1/files/{file ?? _file}/quality", token ?? _phone.Token);
        request.Content = JsonContent.Create(body ?? new OpenQualityRequest("720p"), options: ApiJson.Options);
        return _fixture.Client.SendAsync(request, Ct);
    }

    private async Task<OpenQualityReply> OpenedAsync(OpenQualityRequest? body = null, string? token = null, int? file = null)
    {
        var response = await OpenAsync(body, token, file);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<OpenQualityReply>(ApiJson.Options, Ct))!;
    }

    private Task<HttpResponseMessage> CloseAsync(OpenQualityReply session, string? token = null) =>
        _fixture.Client.SendAsync(_fixture.Request("DELETE", $"/api/v1/quality/{session.Session}", token ?? _phone.Token), Ct);

    private static async Task AssertErrorAsync(HttpStatusCode status, ApiErrorCode code, HttpResponseMessage response)
    {
        Assert.Equal((status, code), (response.StatusCode, await ServerFixture.CodeOf(response)));
    }
}
