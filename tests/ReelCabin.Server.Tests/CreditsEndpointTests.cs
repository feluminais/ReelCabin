using System.Net;
using System.Text;
using ReelCabin.Core.Storage;

namespace ReelCabin.Server.Tests;

/// <summary>Where a file's credits start: read by anyone who can reach the file, set by the owner on this PC only.</summary>
public sealed class CreditsEndpointTests : IAsyncLifetime
{
    private static readonly IPAddress ThisPc = IPAddress.Loopback;
    private static readonly IPAddress Elsewhere = IPAddress.Parse("192.168.1.40");

    private ServerFixture _fixture = null!;
    private int _file;
    private string _owner = null!;
    private string _viewer = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _fixture = await ServerFixture.StartTestHostAsync();
        var open = _fixture.AddFolder("open");
        _file = await _fixture.AddFileAsync(open, "Heat (1995).mkv", _fixture.Movie("Heat", 101));
        _owner = _fixture.Devices.Issue(LibraryDatabase.OwnerId, "PC", "127.0.0.1").Token;
        _viewer = _fixture.Devices.Issue(_fixture.NewPerson("Sam", [open.Id]).Id, "Phone", "198.51.100.1").Token;
        _fixture.RemoteAddress = ThisPc;
    }

    public ValueTask DisposeAsync() => _fixture.DisposeAsync();

    [Fact]
    public async Task File_WithoutAKnownStart_LeavesTheFieldOut()
    {
        Assert.DoesNotContain("creditsStartS", await FileAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Owner_OnThisPc_SetsAndClearsTheTime_AndViewersReadIt()
    {
        Assert.Equal(HttpStatusCode.NoContent, await PutAsync("""{"startS":61.5}""", _owner));
        Assert.Contains("\"creditsStartS\":61.5", await FileAsync(), StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.NoContent, await SendAsync("DELETE", _owner));
        Assert.DoesNotContain("creditsStartS", await FileAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Viewer_CantChangeTheTime()
    {
        _fixture.Credits.SetOwn(_file, 61.5);

        Assert.Equal(HttpStatusCode.NotFound, await PutAsync("""{"startS":5}""", _viewer));
        Assert.Equal(HttpStatusCode.NotFound, await SendAsync("DELETE", _viewer));
        Assert.Equal(61.5, _fixture.Credits.StartOf(_file));
    }

    [Fact]
    public async Task Owner_OnAnotherDevice_CantChangeTheTime()
    {
        _fixture.Credits.SetOwn(_file, 61.5);
        _fixture.RemoteAddress = Elsewhere;

        Assert.Equal(HttpStatusCode.NotFound, await PutAsync("""{"startS":5}""", _owner));
        Assert.Equal(HttpStatusCode.NotFound, await SendAsync("DELETE", _owner));
        Assert.Equal(61.5, _fixture.Credits.StartOf(_file));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{"startS":null}""")]
    [InlineData("""{"startS":-1}""")]
    [InlineData("""{"startS":0}""")]
    [InlineData("""{"startS":1e12}""")]
    public async Task ATimeThatIsNone_IsRefused(string body)
    {
        Assert.Equal(HttpStatusCode.BadRequest, await PutAsync(body, _owner));
        Assert.Null(_fixture.Credits.StartOf(_file));
    }

    [Fact]
    public async Task AFileThatIsntThere_IsNotFound()
    {
        Assert.Equal(HttpStatusCode.NotFound, await PutAsync("""{"startS":5}""", _owner, file: 999));
        Assert.Equal(HttpStatusCode.NotFound, await SendAsync("DELETE", _owner, file: 999));
    }

    private async Task<string> FileAsync()
    {
        var response = await _fixture.Client.SendAsync(_fixture.Request("GET", $"/api/v1/files/{_file}", _viewer), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync(Ct);
    }

    private Task<HttpStatusCode> PutAsync(string body, string token, int? file = null) =>
        SendAsync("PUT", token, new StringContent(body, Encoding.UTF8, "application/json"), file);

    private async Task<HttpStatusCode> SendAsync(string method, string token, HttpContent? content = null, int? file = null)
    {
        using var request = _fixture.Request(method, $"/api/v1/files/{file ?? _file}/credits", token);
        request.Content = content;
        return (await _fixture.Client.SendAsync(request, Ct)).StatusCode;
    }
}
