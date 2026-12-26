using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using ReelCabin.Core.Players;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Core.Remote;
using ReelCabin.Desktop.Remote;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Time.Testing;

namespace ReelCabin.Server.Tests.ClientTests;

/// <summary>
/// The built-in player on a joined PC: the real libmpv reads a film through the loopback proxy from a <see cref="FakeApi"/>. It uses
/// the processor alone and no sound device. Skipped until scripts/Get-Libmpv.ps1 has fetched the DLL. The film is the 40 s one Core's
/// tests use.
/// </summary>
public sealed class BuiltInStreamTests : IAsyncDisposable
{
    private const int FileId = 7;

    private static readonly string Root = Path.GetFullPath(Path.Combine(Folder(), "..", "..", ".."));
    private static readonly byte[] Film = File.ReadAllBytes(Path.Combine(Root, "tests", "ReelCabin.Core.Tests", "Fixtures", "Media", "player.mkv"));

    private readonly ServerFixture _fixture = new();
    private readonly FakeTimeProvider _clock = new();
    private readonly ConcurrentQueue<PlaybackEvent> _events = new();
    private readonly ConcurrentQueue<ApiErrorCode> _gaveUp = new();
    private FakeApi _api = null!;
    private ApiClient _client = null!;
    private StreamProxy _proxy = null!;
    private BuiltInPlayers _players = null!;
    private int _cutAfter;
    private volatile bool _away;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Plays_a_stream_with_the_subtitle_file_beside_it()
    {
        await using var player = await OpenAsync(new PlaybackTracks(Subtitles: "pl"));

        await Wait.UntilAsync(() => player.State.Tracks.Any(t => t is { External: true, Selected: true, Language: "pl" }));
        Assert.Equal(40, player.State.Duration.TotalSeconds, 0.1);
        player.Seek(TimeSpan.FromSeconds(30));
        await Wait.UntilAsync(() => player.Position.TotalSeconds is > 30.2 and < 35);
    }

    [Fact]
    public async Task Goes_on_where_it_was_once_the_server_is_back()
    {
        _cutAfter = 60_000;
        await using var player = await OpenAsync(new PlaybackTracks());
        await Wait.UntilAsync(() => _api.Count($"files/{FileId}") == 1 && player.Feed.Buffering);

        _cutAfter = 0;
        _away = false;
        await Wait.UntilAsync(() =>
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
            return player is { State.Open: true, Feed.Buffering: false };
        });
        var at = player.Position;
        await Wait.UntilAsync(() => player.Position > at + TimeSpan.FromSeconds(0.5));

        Assert.Empty(_gaveUp);
        Assert.Single(_events.OfType<PlaybackEvent.Loaded>());
        Assert.Empty(_events.OfType<PlaybackEvent.Ended>());
        Assert.Empty(_events.OfType<PlaybackEvent.Failed>());
    }

    [Fact]
    public async Task Goes_on_at_another_quality_too()
    {
        await using var player = await OpenAsync(new PlaybackTracks());
        var film = player.File;
        await player.ReopenAsync(_proxy.UrlFor(FileId, "Smaller.mkv"), null, [], Ct);

        // The break is told for the film's own address, whichever version of it plays.
        Assert.True(new StreamReconnect(_players, _client, _clock).TryTake(FileId, film, _gaveUp.Enqueue));

        await Wait.UntilAsync(() => player is { State.Open: true, Feed.Buffering: false });
        Assert.Empty(_gaveUp);
    }

    [Fact]
    public async Task Gives_up_when_the_server_stays_away()
    {
        _cutAfter = 60_000;
        await using var player = await OpenAsync(new PlaybackTracks());

        await Wait.UntilAsync(() =>
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
            return !_gaveUp.IsEmpty;
        }, TimeSpan.FromSeconds(20));
        Assert.Equal(ApiErrorCode.Unreachable, Assert.Single(_gaveUp));
        Assert.Equal(10, _api.Count($"files/{FileId}"));
        Assert.Empty(_events.OfType<PlaybackEvent.Ended>());
    }

    [Fact]
    public void Leaves_the_stream_of_any_other_player_alone()
    {
        using var client = new ApiClient(new ServerEndpoint("Library", ["127.0.0.1:1"], new string('a', 64)), () => "token", _ => { });
        var reconnect = new StreamReconnect(new BuiltInPlayers("."), client, _clock);

        Assert.False(reconnect.TryTake(FileId, "http://127.0.0.1:1/a/film.mkv", _ => { }));
    }

    public async ValueTask DisposeAsync()
    {
        if (_proxy is not null) await _proxy.DisposeAsync();
        _client?.Dispose();
        if (_api is not null) await _api.DisposeAsync();
        await _fixture.DisposeAsync();
    }

    private static string Folder([CallerFilePath] string file = "") => Path.GetDirectoryName(file)!;

    private async Task<BuiltInPlayer> OpenAsync(PlaybackTracks tracks)
    {
        _api = await FakeApi.StartAsync(_fixture.NewCertificate(), AnswerAsync);
        _client = new ApiClient(
            new ServerEndpoint("Library", [_api.Address], CertificateStore.Fingerprint(_fixture.NewCertificate())), () => "token", _ => { });
        _proxy = new StreamProxy(_client);
        await _proxy.StartAsync();
        _players = new BuiltInPlayers(
            Path.Combine(Root, "artifacts"),
            _proxy.SubtitlesOfAsync,
            overrides: new Dictionary<string, string>(StringComparer.Ordinal) { ["hwdec"] = "no", ["ao"] = "null" });
        _players.PictureWanted += OpenPicture;
        Assert.SkipUnless(_players.IsAvailable, "scripts/Get-Libmpv.ps1 hasn't fetched libmpv.");
        var reconnect = new StreamReconnect(_players, _client, _clock);
        _proxy.StreamFailed += (file, url, code) =>
        {
            if (code != ApiErrorCode.Unreachable || !reconnect.TryTake(file, url, _gaveUp.Enqueue)) _gaveUp.Enqueue(code);
        };

        var player = _players.Create(tracks);
        player.Event += _events.Enqueue;
        await player.StartAsync(_proxy.UrlFor(FileId, "Film (2024).mkv"), null, Ct);
        await Wait.UntilAsync(() => player.State.Open);
        return player;
    }

    // Nobody looks at it, so nothing is drawn.
    private static void OpenPicture(BuiltInPlayer player)
    {
        MpvPicture? picture = null;
        picture = player.OpenPicture(device: 0, () => { }, () =>
        {
            picture!.Dispose();
            return Task.CompletedTask;
        });
    }

    private async Task AnswerAsync(HttpContext context)
    {
        var route = context.Request.Path.Value!;
        if (_away)
        {
            context.Abort();
        }
        else if (route.EndsWith($"/files/{FileId}", StringComparison.Ordinal))
        {
            await Results.Json(new FileReply(FileId, "Film (2024).mkv", "Film", null, 40, null, Missing: false), ApiJson.Options).ExecuteAsync(context);
        }
        else if (route.EndsWith("/extras", StringComparison.Ordinal))
        {
            await Results.Json(new ExtraReply[] { new(0, ExtraKind.Subtitle, "Film (2024).pl.srt", 60) }, ApiJson.Options).ExecuteAsync(context);
        }
        else if (route.Contains("/extras/", StringComparison.Ordinal))
        {
            await Results.Bytes("1\n00:00:01,000 --> 00:00:39,000\nDzień dobry\n"u8.ToArray()).ExecuteAsync(context);
        }
        else if (_cutAfter > 0 && context.Request.Headers.Range.ToString() is "" or "bytes=0-")
        {
            // Promises the whole film, sends the start of it, then is gone.
            context.Response.StatusCode = StatusCodes.Status206PartialContent;
            context.Response.ContentLength = Film.Length;
            context.Response.Headers.ContentRange = $"bytes 0-{Film.Length - 1}/{Film.Length}";
            await context.Response.Body.WriteAsync(Film.AsMemory(0, _cutAfter), context.RequestAborted);
            await context.Response.Body.FlushAsync(context.RequestAborted);
            await Task.Delay(100, context.RequestAborted);
            _away = true;
            context.Abort();
        }
        else
        {
            await Results.Bytes(Film, "video/x-matroska", enableRangeProcessing: true).ExecuteAsync(context);
        }
    }
}
