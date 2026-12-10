using ReelCabin.Core.Players;
using ReelCabin.Core.Players.Kodi;
using ReelCabin.Core.Players.MediaControls;
using ReelCabin.Core.Players.MpcHc;
using ReelCabin.Core.Players.Mpv;
using ReelCabin.Core.Players.PotPlayer;
using ReelCabin.Core.Players.Vlc;

namespace ReelCabin.Core.Tests.RealPlayers;

/// <summary>
/// Follow a player the viewer opened without the app. The player is set up to listen the way docs/players.md tells a
/// viewer to: mpv with <c>input-ipc-server</c>, VLC and MPC with their web interface on, PotPlayer, Kodi and the
/// Microsoft Store players as they come.
/// </summary>
public sealed class FollowFlowTests : RealPlayerTests
{
    private const string VlcPassword = "lab";

    [Theory, MemberData(nameof(PlayerLab.Copies), MemberType = typeof(PlayerLab))]
    public async Task FollowsAPlayerTheViewerOpenedAndLeavesItOpen(string player, string version)
    {
        var copy = Open(player, version);
        using var process = StartListening(copy, out var attach);

        await using (var session = await AttachAsync(attach))
        {
            var file = await Log.WaitFor<PlaybackEvent.FileChanged>(TimeSpan.FromSeconds(10));
            Assert.Equal(copy.Video, file.Path, ignoreCase: true);
            var loaded = await Log.WaitFor<PlaybackEvent.Loaded>(TimeSpan.FromSeconds(10));
            Assert.InRange(loaded.Duration.TotalSeconds, 59, 61);

            var first = await Log.WaitFor<PlaybackEvent.Position>(TimeSpan.FromSeconds(15), p => p.At > TimeSpan.Zero);
            await Log.WaitFor<PlaybackEvent.Position>(TimeSpan.FromSeconds(15), p => p.At > first.At);
        }

        // The viewer's player is theirs: the app stops listening and the player plays on.
        await Task.Delay(1500, Ct);
        Assert.False(process.HasExited);
        Assert.Empty(Log.OfType<PlaybackEvent.Failed>());
    }

    [Theory, MemberData(nameof(PlayerLab.Copies), MemberType = typeof(PlayerLab))]
    public async Task SeesAFollowedPlayerClose(string player, string version)
    {
        var copy = Open(player, version);
        using var process = StartListening(copy, out var attach);
        await using var session = await AttachAsync(attach);
        await Log.WaitFor<PlaybackEvent.Loaded>(TimeSpan.FromSeconds(10));

        await copy.CloseWindowsAsync();

        await Log.WaitFor<PlaybackEvent.Closed>(TimeSpan.FromSeconds(15));
        Assert.Empty(Log.OfType<PlaybackEvent.Failed>());
    }

    // The player starts by itself, playing the lab's video and listening where the returned session will look.
    private static LabProcess StartListening(LabCopy copy, out Func<IAttachableSession> attach)
    {
        switch (copy.Id)
        {
            case "mpv" or "mpv.net":
                var pipe = "reelcabin-lab-" + Guid.NewGuid().ToString("N");
                attach = () => MpvSession.CreateAttached(pipe, mpvNet: copy.Id == "mpv.net");
                return copy.StartAlone(@"--input-ipc-server=\\.\pipe\" + pipe, copy.Video);
            case "vlc":
                var vlcPort = PlayerLab.FreePort();
                attach = () => VlcSession.CreateAttached(vlcPort, VlcPassword);
                return copy.StartAlone(
                    "--extraintf", "http", "--http-host", "127.0.0.1", "--http-port", vlcPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    "--http-password", VlcPassword, copy.Video);
            case "mpc-hc" or "mpc-be":
                var mpcPort = PlayerLab.FreePort();
                copy.ResetSettings(webPort: mpcPort);
                attach = () => MpcHcWebSession.CreateAttached(copy.Player.Name, mpcPort);
                return copy.StartAlone("/new", copy.Video);
            case "potplayer":
                attach = PotPlayerSession.CreateAttached;
                return copy.StartAlone(copy.Video);
            case "kodi":
                attach = () => KodiSession.CreateAttached();
                return copy.StartAlone("-p", copy.Video);
            case PlayerLab.StoreKodi:
                attach = () => KodiSession.CreateAttached();
                return copy.StartAlone(copy.Video);
            case var id when StoreApp.ById(id) is { } app:
                // The app names the file by its title, which the library turns back into the file.
                var title = Path.GetFileNameWithoutExtension(copy.Video);
                attach = () => MediaControlsSession.CreateAttached(app, named => named == title ? copy.Video : null);
                return copy.StartAlone(copy.Video);
            default:
                throw new InvalidOperationException($"No way to follow {copy.Id} is known");
        }
    }

    // The app looks every few seconds with a new session each time. This does the same, faster.
    private async Task<IAttachableSession> AttachAsync(Func<IAttachableSession> create)
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            var session = create();
            session.Event += Log.Add;
            if (await session.AttachAsync(Ct))
            {
                Log.Note($"attached after {waited.Elapsed.TotalSeconds:0.00} s");
                return session;
            }

            await session.DisposeAsync();
            if (waited.Elapsed > Startup) Assert.Fail($"The player did not answer within {Startup.TotalSeconds:0} s");
            await Task.Delay(250, Ct);
        }
    }
}
