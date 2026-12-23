using System.Net;
using System.Net.Http.Json;
using ReelCabin.Core.Accounts;
using ReelCabin.Core.Remote;

namespace ReelCabin.Server.Tests;

/// <summary>files/{id}/media-info: what is in a video the account can reach, without the owner's folders.</summary>
public sealed class MediaInfoEndpointTests : IAsyncLifetime
{
    private const string Name = "Heat (1995).mkv";

    private ServerFixture _fixture = null!;
    private int _file;
    private int _forbidden;
    private string _token = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _fixture = await ServerFixture.StartTestHostAsync();
        var open = _fixture.AddFolder("open");
        _file = await _fixture.AddFileAsync(open, Name, _fixture.Movie("Heat", 101));
        _forbidden = await _fixture.AddFileAsync(_fixture.AddFolder("closed"), "Ronin (1998).mkv", _fixture.Movie("Ronin", 102));
        _token = _fixture.Devices.Issue(_fixture.NewPerson("Sam", [open.Id]).Id, "Phone", "198.51.100.1").Token;
    }

    public ValueTask DisposeAsync() => _fixture.DisposeAsync();

    private Task<HttpResponseMessage> GetAsync(int file) =>
        _fixture.Client.SendAsync(_fixture.Request("GET", $"/api/v1/files/{file}/media-info", _token), Ct);

    [Fact]
    public async Task WithoutFfprobe_TellsTheSizeAndFormat_AndNoFolder()
    {
        var response = await GetAsync(_file);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("open", text);
        var info = (await response.Content.ReadFromJsonAsync<MediaInfoReply>(ApiJson.Options, Ct))!;
        Assert.Equal((Name, "Matroska (MKV)", false), (info.FileName, info.ContainerFormat, info.ProbedWithFfprobe));
        Assert.True(info.SizeBytes > 0);
    }

    [Fact]
    public async Task AFileOutOfReach_IsNotFound()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(_forbidden)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(999)).StatusCode);
    }

    [Fact]
    public async Task AnAccountPastItsShare_IsToldToWait()
    {
        for (var i = 0; i < 30; i++) Assert.Equal(HttpStatusCode.OK, (await GetAsync(_file)).StatusCode);

        Assert.Equal(ApiErrorCode.Busy, (await (await GetAsync(_file)).Content.ReadFromJsonAsync<ApiErrorBody>(ApiJson.Options, Ct))!.Code);
    }
}
