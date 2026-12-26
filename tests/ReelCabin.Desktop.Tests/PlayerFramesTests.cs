using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using ReelCabin.Core.Party;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Core.Remote;
using ReelCabin.Desktop.Player;
using ReelCabin.Desktop.Player.Panels;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Tests;

/// <summary>
/// Draws the player's states to look at. They are saved only into the folder that REELCABIN_SHOTS names. A 4K window takes a lot of
/// memory, so it is drawn only when REELCABIN_SHOT_SIZE asks for it, as "3840x2160-150", and then nothing else is.
/// </summary>
public sealed class PlayerFramesTests
{
    internal static readonly IBrush Bright = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
        GradientStops = { new GradientStop(Colors.White, 0), new GradientStop(Color.Parse("#E8F0F8"), 0.6), new GradientStop(Color.Parse("#F8E8C8"), 1) },
    };

    internal static readonly IBrush Dark = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
        GradientStops = { new GradientStop(Color.Parse("#0B1420"), 0), new GradientStop(Color.Parse("#23384C"), 0.6), new GradientStop(Color.Parse("#3A2C1C"), 1) },
    };

    private static readonly FilmFacts Episode = new(7, "Fallout")
    {
        TitleId = 3,
        EpisodeLine = "S1 E5 · The Past",
        Episodes = Enumerable.Range(1, 8).Select(n => new FilmEpisode(n + 2, "Season 1", n, $"S1 E{n}", n == 6 ? "The Trap" : $"Episode name {n}", n < 5)).ToList(),
        Current = 4,
        Next = new FilmEpisode(8, "Season 1", 6, "S1 E6", "The Trap", false),
        CreditsStartS = 5700,
    };

    public static TheoryData<double, double, double> Sizes => new()
    {
        { 720, 480, 1 }, { 720, 480, 1.5 }, { 1200, 760, 1 }, { 1200, 760, 1.5 }, { 3840, 2160, 1 }, { 3840, 2160, 1.5 },
    };

    private const string Chapters =
        """[{"title":"Cold open","time":0},{"title":"The Vault","time":420},{"time":1900},{"title":"A name that is a good deal longer than the room there is for it","time":3300}]""";

    private static readonly (string Name, string Value)[] Numbers =
    [
        ("current-tracks/video/codec", "hevc"), ("video-params/w", "3840"), ("video-params/h", "1606"), ("container-fps", "23.976"),
        ("hwdec-current", "d3d11va"), ("video-params/gamma", "pq"), ("frame-drop-count", "2"), ("video-bitrate", "17000000"),
        ("current-tracks/audio/codec", "eac3"), ("audio-params/channel-count", "6"), ("audio-bitrate", "640000"),
    ];

    [AvaloniaTheory]
    [MemberData(nameof(Sizes))]
    public async Task States(double width, double height, double scale)
    {
        using var rig = await RigAsync(width, height, scale, open: false);
        await rig.StartAsync();
        rig.Pass(0.4);
        await Save("loading");
        await rig.LoadAsync();
        rig.PlayTo(2200);
        rig.MoveTo(width / 2, height / 2);
        rig.Paint(Bright);
        await Save("playing-bright");
        rig.Paint(Dark);
        await Save("playing-dark");
        rig.Mpv.Listener.Flag(MpvProperty.PausedForCache, true);
        rig.Settle();
        rig.Pass(0.6);
        await Save("buffering");
        rig.Mpv.Listener.Flag(MpvProperty.PausedForCache, false);
        rig.Pass(4);
        rig.Press(PhysicalKey.ArrowRight);
        await Save("skipped-by-key");
        rig.Pass(2);
        rig.Press(PhysicalKey.ArrowUp);
        await Save("news");
        rig.Pass(2);
        rig.Press(PhysicalKey.Space);
        await Save("paused");
        rig.MoveTo(width / 2, height - 62 * scale);
        await Save("pointing-at-the-line");
        rig.View.Draw(new PreviewPicture(320, 134, Enumerable.Range(0, 320 * 134 * 4).Select(i => (byte)(i / 4 % 320 / 2 + i % 4 * 30)).ToArray()));
        await Save("preview");
        rig.MoveTo(width / 2, height / 2);
        rig.Press(PhysicalKey.Tab);
        rig.Press(PhysicalKey.Tab);
        await Save("focus");
        rig.Paint(Bright);
        rig.View.Focus();
        rig.Press(PhysicalKey.Space);
        rig.GoTo(5695);
        rig.LetControlsGo();
        rig.PlayTo(5701, tookS: 6);
        await Save("next-episode-alone");
        rig.MoveTo(width / 2 + 9, height / 2);
        rig.Model.Sleep = new SleepChoice(30);
        await Save("next-episode");
        foreach (var (name, value) in Numbers) rig.Mpv.Answers[name] = value;
        rig.Click(rig.View.MoreButton);
        var info = rig.View.PanelLayer.GetVisualDescendants().OfType<PanelRow>().Single(row => AutomationProperties.GetName(row) == "Playback info");
        info.BringIntoView();
        rig.Settle();
        rig.Click(info);
        rig.Press(PhysicalKey.Escape);
        rig.LetControlsGo();
        rig.Press(PhysicalKey.ArrowUp);
        await Save("playback-info");
        rig.Paint(Brushes.Black);
        rig.Mpv.Listener.Flag(MpvProperty.EofReached, true);
        rig.Settle();
        await Save("finished");
        rig.Model.Lose(ApiErrorCode.Unreachable);
        rig.Settle();
        await Save("problem");

        Task Save(string state) => rig.SaveAsync($"{width}x{height}-{scale * 100}-{state}");
    }

    [AvaloniaTheory]
    [MemberData(nameof(Sizes))]
    public async Task Panels(double width, double height, double scale)
    {
        using var rig = await RigAsync(width, height, scale);
        rig.Paint(Bright);
        await Open(rig.View.TracksButton, "tracks");
        rig.PlayTracks(1, 1);
        await Save("tracks-subtitles");
        rig.Press(PhysicalKey.Escape);
        if (!rig.View.Row.IsDropped(rig.View.SpeedButton)) await Open(rig.View.SpeedButton, "speed");
        if (!rig.View.Row.IsDropped(rig.View.EpisodesButton)) await Open(rig.View.EpisodesButton, "episodes");
        if (!rig.View.Row.IsDropped(rig.View.ChapterButton)) await Open(rig.View.ChapterButton, "chapters");
        await Open(rig.View.MoreButton, "more");
        rig.Press(PhysicalKey.Escape);
        rig.Click(new Point(width / 2, height / 3), MouseButton.Right);
        await Save("more-at-the-pointer");
        rig.Press(PhysicalKey.Escape);
        rig.Press(PhysicalKey.A);
        await Save("tracks-by-key");

        async Task Open(Control button, string state)
        {
            rig.Click(button);
            await Save(state);
        }

        Task Save(string state) => rig.SaveAsync($"{width}x{height}-{scale * 100}-{state}");
    }

    [AvaloniaTheory]
    [MemberData(nameof(Sizes))]
    public async Task Quality(double width, double height, double scale)
    {
        var quality = new FakeFilmQuality { Best = "1080p", Finds = new ConnectionSpeed(42_500_000, TimeSpan.FromMilliseconds(4), DateTimeOffset.UtcNow) };
        using var rig = await RigAsync(width, height, scale, change: parts => parts with { Quality = quality });
        await Ui.WaitUntil(() =>
        {
            rig.Settle();
            return rig.Mpv.Sent.Exists(sent => sent.Contains(FakeFilmQuality.UrlOf("1080p", 0), StringComparison.Ordinal));
        });
        rig.Mpv.Answers["video-bitrate"] = "7700000";
        rig.Mpv.Load(rig.Length);
        await Ui.WaitUntil(() =>
        {
            rig.Settle();
            return rig.Model.QualityText == "1080p";
        });
        rig.PlayTo(2200);
        rig.MoveTo(width / 2, height / 2);
        rig.Paint(Bright);
        await Save("quality-in-the-row");
        rig.Paint(Dark);
        rig.Click(rig.View.QualityButton);
        await Save("quality");
        quality.Problem = new ApiException(ApiErrorCode.QualityBusy);
        var last = rig.View.PanelLayer.GetVisualDescendants().OfType<PanelRow>().Last();
        last.BringIntoView();
        rig.Settle();
        rig.Click(last);
        await Save("quality-refused");

        Task Save(string shown) => rig.SaveAsync($"{width}x{height}-{scale * 100}-{shown}");
    }

    [AvaloniaTheory]
    [MemberData(nameof(Sizes))]
    public async Task Rooms(double width, double height, double scale)
    {
        SkipUnlessAsked(width, height, scale);
        using var room = new RoomRig(width, height);
        var rig = room.Film;
        rig.Facts = Episode;
        rig.View.Resources["UiScale"] = scale;
        var state = PartyWorld.Room(host: true);
        await room.JoinAsync(state with { Members = [.. state.Members, new PartyMember(6, "A person with a name that is longer than the room for it", MemberState.Ready, false)] });
        await rig.LoadAsync();
        await Save("room-before-the-start");
        await room.ChangeAsync(r => r with { Started = true, Playing = true, PositionS = 2200, Members = [.. r.Members.Select(m => m with { State = MemberState.Playing })] });
        rig.PlayTo(2200);
        rig.Paint(Bright);
        rig.MoveTo(width / 3, height / 2);
        await room.HearAsync("Is that the same bridge?");
        await room.HearAsync("Anna paused", isEvent: true);
        await room.HearAsync("It is, look at the lamps on both sides. They are the ones from the first film, and nobody has cleaned them since.");
        await Save("room-bubbles");
        rig.LetControlsGo();
        await Save("room-bubbles-alone");
        await room.ChangeAsync(r => r with { WaitingFor = "Anna" });
        rig.Paint(Dark);
        rig.Press(PhysicalKey.C);
        await Save("room-chat");
        rig.Press(PhysicalKey.Enter);
        rig.Window.KeyTextInput("No spoilers from people who read the book");
        room.World.Parties.Refusal = SayOutcome.TooFast;
        rig.Press(PhysicalKey.Enter);
        await room.UntilAsync(() => room.Chat.HasProblem);
        await Save("room-chat-problem");
        rig.Press(PhysicalKey.Escape);
        rig.Press(PhysicalKey.Escape);
        await room.ChangeAsync(r => r with { WaitingFor = null, Control = PartyControl.HostOnly, Members = [.. r.Members.Select(m => m with { IsHost = m.Id == 5 })] });
        rig.Press(PhysicalKey.Space);
        rig.MoveTo(width / 3, height / 2);
        await Save("room-locked");
        if (room.Pane is not null) rig.Press(PhysicalKey.C);
        rig.Click(rig.View.MoreButton);
        await Save("room-more");

        Task Save(string shown) => rig.SaveAsync($"{width}x{height}-{scale * 100}-{shown}");
    }

    [AvaloniaTheory]
    [InlineData(Appearance.LightId)]
    [InlineData(Appearance.DarkId)]
    [InlineData(Appearance.HazeId)]
    [InlineData(Appearance.StarPlatinumId)]
    [InlineData(Appearance.GruvboxId)]
    public async Task Themes(string theme)
    {
        SkipUnlessAsked(1200, 760, 1);
        using var room = new RoomRig();
        var rig = room.Film;
        rig.Facts = Episode;
        rig.Chapters = Chapters;
        rig.Window.RequestedThemeVariant = Appearance.Resolve(theme);
        await room.JoinAsync(PartyWorld.Room(host: true));
        await rig.LoadAsync();
        await Save("before-the-start");
        await room.ChangeAsync(r => r with { Started = true, Playing = true, PositionS = 2200, Members = [.. r.Members.Select(m => m with { State = MemberState.Playing })] });
        rig.PlayTo(2200);
        rig.Paint(Bright);
        rig.Press(PhysicalKey.C);
        await room.HearAsync("Is that the same bridge?");
        await room.HearAsync("Anna paused", isEvent: true);
        rig.MoveTo(400, 300);
        rig.PlayTracks(1, 1);
        rig.Click(rig.View.TracksButton);
        var pointedAt = rig.Centre(rig.View.PanelLayer.GetVisualDescendants().OfType<PanelRow>().ElementAt(1));
        rig.MoveTo(pointedAt.X, pointedAt.Y);
        await Save("panel-and-chat");
        rig.Press(PhysicalKey.Escape);
        rig.Paint(Brushes.Black);
        rig.Model.Lose(ApiErrorCode.Unreachable);
        rig.Settle();
        await Save("problem");

        Task Save(string shown) => rig.SaveAsync($"1200x760-100-theme-{theme}-{shown}");
    }

    // The picture of the next episode.
    private static readonly Lazy<string> StillFile = new(() =>
    {
        var path = Path.Combine(Path.GetTempPath(), "rc-still.png");
        using var still = new RenderTargetBitmap(new PixelSize(320, 180));
        using (var context = still.CreateDrawingContext()) context.FillRectangle(Dark, new Rect(0, 0, 320, 180));
        still.Save(path, PngBitmapEncoderOptions.Default);
        return path;
    });

    private static void SkipUnlessAsked(double width, double height, double scale)
    {
        var asked = Environment.GetEnvironmentVariable("REELCABIN_SHOT_SIZE");
        Assert.SkipUnless(string.IsNullOrEmpty(asked) ? width < 3000 : asked == $"{width}x{height}-{scale * 100}", "This size wasn't asked for.");
    }

    private static async Task<FilmRig> RigAsync(
        double width, double height, double scale, bool open = true, Func<PlayerParts, PlayerParts>? change = null)
    {
        SkipUnlessAsked(width, height, scale);
        var still = StillFile.Value;
        var rig = new FilmRig(width, height, parts =>
        {
            parts = parts with
            {
                Still = (_, _) => Task.FromResult<string?>(still),
                OtherPlayers = () => [new PlayerChoice("mpc", "MPC-HC", false, null), new PlayerChoice("vlc", "VLC", false, null)],
            };
            return change?.Invoke(parts) ?? parts;
        }) { Facts = Episode, Chapters = Chapters };
        rig.View.Resources["UiScale"] = scale;
        if (!open) return rig;
        await rig.OpenAsync();
        rig.PlayTo(2200);
        rig.MoveTo(width / 2, height / 2);
        return rig;
    }
}
