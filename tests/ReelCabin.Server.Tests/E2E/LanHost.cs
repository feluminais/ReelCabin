using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using ReelCabin.Core.Accounts;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Party;
using ReelCabin.Core.Playback;
using ReelCabin.Core.Players;
using ReelCabin.Core.Scanning;

namespace ReelCabin.Server.Tests.E2E;

/// <summary>
/// Not part of a normal run: the PC side of the end-to-end tests that <c>scripts/Test-E2E.ps1</c> runs. It starts the real
/// sharing server over TLS on 127.0.0.1, which stands in for the home network, with one film on disk and one account
/// signed in on a phone, and a desktop seat: this PC's own <see cref="PartySession"/> over <see cref="LocalPartyService"/>
/// with a player that only pretends. The seat joins any room someone else opens, as a person pressing Join would.
/// <para>
/// What a phone needs to connect goes to <c>server.json</c> in <c>REELCABIN_E2E_DIR</c>, and an invite for the app on an
/// Android emulator to <c>emulator-invite.txt</c>. What the desktop seat did goes to <c>desktop.log</c> there. It serves
/// until a file named <c>stop</c> appears there, or for 15 minutes.
/// </para>
/// <para>
/// The film is random bytes, which a download checks just as well as a video. <c>scripts/Test-SmokeAndroid.ps1</c> also
/// plays it in the app, so it sets <c>REELCABIN_E2E_FILM</c> to <c>smoke-film.mkv</c> beside this file: 25 s of
/// FFmpeg's test pattern and a sine tone, 320x180, H.264 Constrained Baseline and mono AAC in Matroska, 478 KB. Made with
/// FFmpeg 9.0.2:
/// <code>
/// ffmpeg -f lavfi -i "testsrc2=size=320x180:rate=24:duration=25"
///   -f lavfi -i "sine=frequency=440:sample_rate=44100:duration=25"
///   -c:v libx264 -profile:v baseline -pix_fmt yuv420p -preset veryslow -crf 32 -g 48 -c:a aac -b:a 48k -ac 1 -shortest
///   -fflags +bitexact -flags:v +bitexact -flags:a +bitexact -map_metadata -1 smoke-film.mkv
/// </code>
/// </para>
/// </summary>
[Trait("Category", "E2E")]
public sealed class LanHost
{
    public const string DirVariable = "REELCABIN_E2E_DIR";
    public const string FilmVariable = "REELCABIN_E2E_FILM";
    public const string FilmMbVariable = "REELCABIN_E2E_FILM_MB";
    private const int FilmBytes = 6 * 1024 * 1024 + 123;
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(15);

    [Fact]
    public async Task ServeUntilStopped()
    {
        var dir = Environment.GetEnvironmentVariable(DirVariable);
        Assert.SkipWhen(string.IsNullOrEmpty(dir), $"Run by scripts/Test-E2E.ps1, which sets {DirVariable}.");
        Directory.CreateDirectory(dir!);
        var ct = TestContext.Current.CancellationToken;

        await using var fixture = new ServerFixture();
        var folder = fixture.AddFolder("Films");
        const string title = "Dune";
        var titleId = fixture.Movie(title, 438631);
        var fileId = await fixture.AddFileAsync(folder, "Dune (2021).mkv", titleId);
        // The scan saw the placeholder. It sees the film's own size now. REELCABIN_E2E_FILM_MB makes it as big as a real one.
        var film = Path.Combine(folder.Path, "Dune (2021).mkv");
        if (Environment.GetEnvironmentVariable(FilmVariable) is { Length: > 0 } playable)
            File.Copy(playable, film, overwrite: true);
        else
            await File.WriteAllBytesAsync(film, RandomNumberGenerator.GetBytes(FilmBytes), ct);
        if (int.TryParse(Environment.GetEnvironmentVariable(FilmMbVariable), CultureInfo.InvariantCulture, out var mb) && mb > 0)
        {
            await using var grown = File.OpenWrite(film);
            grown.SetLength(mb * 1024L * 1024 + 123);
        }
        await new LibraryScanner(fixture.Db, new ActivityHub()).ScanAsync(folder, ct);
        fixture.Owner.ForgetSnapshot();
        var anna = fixture.NewPerson("Anna", [folder.Id]);
        var phone = fixture.Join(anna);

        var certificate = fixture.NewCertificate();
        var port = (await fixture.StartOnFreePortAsync(
            free => new SharingOptions(free, certificate) { LoopbackOnly = true }, ct)).Port;

        string sha256;
        await using (var read = File.OpenRead(film))
            sha256 = Convert.ToHexStringLower(await SHA256.HashDataAsync(read, ct));

        await using var desktop = new DesktopSeat(fixture.Parties, Path.Combine(dir!, "desktop.log"));
        var info = new
        {
            address = $"127.0.0.1:{port}",
            fingerprint = CertificateStore.Fingerprint(certificate),
            serverName = ServerFixture.ServerName,
            account = "Anna",
            // The app on an emulator redeems the invite with the password the phone account already has.
            password = ServerFixture.Password,
            token = phone.Token,
            title,
            titleId,
            fileId,
            sizeBytes = new FileInfo(film).Length,
            sha256,
            desktopName = DesktopSeat.Name,
        };
        // For the app itself on an Android emulator, which reaches this PC's 127.0.0.1 as 10.0.2.2.
        var invite = InviteString.Encode(new InvitePayload(
            ServerFixture.ServerName, [$"10.0.2.2:{port}"], info.fingerprint, fixture.Invites.Create(anna.Id)));
        await File.WriteAllTextAsync(Path.Combine(dir!, "emulator-invite.txt"), invite, ct);
        var ready = Path.Combine(dir!, "server.json");
        await File.WriteAllTextAsync(ready + ".tmp", JsonSerializer.Serialize(info), ct);
        File.Move(ready + ".tmp", ready, overwrite: true);

        var stop = Path.Combine(dir!, "stop");
        var until = DateTime.UtcNow + Longest;
        while (!File.Exists(stop) && DateTime.UtcNow < until)
            await Task.Delay(200, ct);
    }

    /// <summary>The desktop app's seat in rooms, minus its window: joins any room it isn't in, and writes down what happened.</summary>
    private sealed class DesktopSeat : IAsyncDisposable
    {
        public const string Name = "PC";

        private readonly LocalPartyService _service;
        private readonly PretendPlayback _playback;
        private readonly PartySession _session;
        private readonly StreamWriter _log;
        private readonly Lock _logGate = new();
        private int _joining;

        public DesktopSeat(PartyHub hub, string logPath)
        {
            _log = new StreamWriter(logPath, append: false) { AutoFlush = true };
            _service = new LocalPartyService(hub, () => true, () => Name);
            _playback = new PretendPlayback(Log);
            _session = new PartySession(_service, _playback, TimeProvider.System);
            _session.Changed += () => Log($"room {Describe(_session.State)}");
            _service.Changed += () => _ = JoinAnyAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await _session.DisposeAsync();
            _service.Dispose();
            await _log.DisposeAsync();
        }

        private async Task JoinAnyAsync()
        {
            if (_session.State is not null || Interlocked.Exchange(ref _joining, 1) == 1) return;
            try
            {
                var rooms = await _service.ListAsync(CancellationToken.None);
                if (rooms.FirstOrDefault() is not { } room) return;
                Log($"join {room.Id} ({room.HostName} is watching {room.Title})");
                var reason = await _session.JoinAsync(room.Id, CancellationToken.None);
                Log(reason is null ? "joined" : $"not joined: {reason}");
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Log($"join failed: {e}");
            }
            finally
            {
                Volatile.Write(ref _joining, 0);
            }
        }

        private static string Describe(PartyState? state) => state is null
            ? "none"
            : string.Create(CultureInfo.InvariantCulture,
                $"{state.Id} started={state.Started} playing={state.Playing} position={state.PositionS:0.0} members={string.Join(',', state.Members.Select(m => $"{m.Name}:{m.State}"))}");

        private void Log(string line)
        {
            lock (_logGate)
                _log.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{DateTime.UtcNow:HH:mm:ss.fff} {line}"));
        }
    }

    /// <summary>Opens every file in a <see cref="PretendPlayer"/> and says so, as the playback service does.</summary>
    private sealed class PretendPlayback(Action<string> log) : IPlaybackService
    {
        public event Action<int, string>? AskFinished { add { } remove { } }

        public event Action? ProgressChanged { add { } remove { } }

        public event Action<int?>? NowPlayingChanged;

        public string? CurrentPlayer => "Pretend";

        public bool CanControlChosenPlayer => true;

        public Task PlayAsync(int fileId, bool fromStart, CancellationToken ct, string? playerId = null, PlaybackTracks? tracks = null) =>
            Task.CompletedTask;

        public Task PreviewAsync(int fileId, CancellationToken ct) => Task.CompletedTask;

        public void AnswerFinished(int fileId, bool finished)
        {
        }

        public Task SavePositionAsync(CancellationToken ct) => Task.CompletedTask;

        public Task StopAsync(bool closePlayer, CancellationToken ct) => Task.CompletedTask;

        public Task<IControllablePlayer?> PlayControlledAsync(int fileId, TimeSpan startAt, bool paused, CancellationToken ct)
        {
            log(string.Create(CultureInfo.InvariantCulture, $"player opens file {fileId} at {startAt.TotalSeconds:0.0}s paused={paused}"));
            NowPlayingChanged?.Invoke(fileId);
            return Task.FromResult<IControllablePlayer?>(new PretendPlayer(startAt, playing: !paused, log));
        }
    }

    /// <summary>A player that keeps time the way a real one would, and writes down what it was told.</summary>
    private sealed class PretendPlayer(TimeSpan start, bool playing, Action<string> log) : IControllablePlayer
    {
        private readonly Lock _gate = new();
        private TimeSpan _at = start;
        private DateTime _since = DateTime.UtcNow;
        private bool _playing = playing;

        public bool TracksProgress => true;

        public event Action<PlaybackEvent>? Event;

        public Task StartAsync(string filePath, TimeSpan? startAt, CancellationToken ct) => Task.CompletedTask;

        public Task StartAsync(string filePath, TimeSpan? startAt, bool paused, CancellationToken ct) => Task.CompletedTask;

        public Task<TimeSpan?> GetPositionAsync(CancellationToken ct) => Task.FromResult<TimeSpan?>(Now().Position);

        public Task PlayAsync(CancellationToken ct) => Set(true, null, "play");

        public Task PauseAsync(CancellationToken ct) => Set(false, null, "pause");

        public Task SeekAsync(TimeSpan at, CancellationToken ct) =>
            Set(null, at, string.Create(CultureInfo.InvariantCulture, $"seek {at.TotalSeconds:0.0}s"));

        public Task<PlayerSnapshot?> SnapshotAsync(CancellationToken ct) => Task.FromResult<PlayerSnapshot?>(Now());

        public void Detach()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private PlayerSnapshot Now()
        {
            lock (_gate)
                return new PlayerSnapshot(_playing, _playing ? _at + (DateTime.UtcNow - _since) : _at);
        }

        private Task Set(bool? playing, TimeSpan? at, string what)
        {
            log($"player {what}");
            lock (_gate)
            {
                _at = at ?? Now().Position;
                _since = DateTime.UtcNow;
                if (playing is { } now) _playing = now;
            }

            if (playing is { } raised) Event?.Invoke(raised ? new PlaybackEvent.Playing() : new PlaybackEvent.Paused());
            return Task.CompletedTask;
        }
    }
}
