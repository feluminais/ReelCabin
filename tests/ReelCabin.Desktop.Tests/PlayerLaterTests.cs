using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Microsoft.Data.Sqlite;
using ReelCabin.Core.Credits;
using ReelCabin.Core.Players;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Storage;
using ReelCabin.Desktop.Player;
using ReelCabin.Desktop.Player.Panels;
using ReelCabin.Desktop.Tests.Support;

namespace ReelCabin.Desktop.Tests;

/// <summary>What comes up later in a film: the next episode, the sleep timer, the playback info, and the media keys.</summary>
public sealed class PlayerLaterTests
{
    private static readonly FilmEpisode Sixth = new(8, "Season 1", 6, "S1 E6", "The Trap", false);

    private static readonly FilmFacts Fifth = new(7, "Fallout")
    {
        TitleId = 3,
        EpisodeLine = "S1 E5 · The Past",
        Episodes = [new(7, "Season 1", 5, "S1 E5", "The Past", false), Sixth],
        Current = 0,
        Next = Sixth,
        CreditsStartS = 5700,
    };

    private static NextCard? Card(FilmRig rig) =>
        rig.View.Area.Children.OfType<NextCard>().FirstOrDefault(card => card is { IsVisible: true, IsHitTestVisible: true });

    [AvaloniaFact]
    public async Task TheNextEpisode_IsOfferedAtTheCredits_ForTenSeconds_AndThenWithTheControls()
    {
        using var rig = await new FilmRig { Facts = Fifth }.OpenAsync();
        rig.MoveTo(300, 300);
        rig.GoTo(5690);
        rig.LetControlsGo();
        Assert.False(rig.View.Overlay.IsVisible);
        Assert.Null(Card(rig));

        rig.PlayTo(5700, tookS: 10);
        Assert.NotNull(Card(rig));
        Assert.False(rig.View.Overlay.IsVisible); // it needs no controls around it
        rig.Pass(9);
        Assert.NotNull(Card(rig));
        rig.Pass(1.5);
        rig.Pass(0.5);
        Assert.Null(Card(rig));

        rig.MoveTo(400, 300);
        Assert.NotNull(Card(rig));
        rig.Click(Card(rig)!.Press);
        await Ui.WaitUntil(() => rig.Playback.Played.Count == 1);
        Assert.Equal((8, PlayerDetector.BuiltInId), (rig.Playback.Played[0].FileId, rig.Playback.Players[0]));
    }

    [AvaloniaFact]
    public async Task WithoutKnownCredits_ItIsOfferedNinetySecondsBeforeTheEnd_AndAfterIt()
    {
        using var rig = await new FilmRig { Facts = Fifth with { CreditsStartS = null } }.OpenAsync();
        rig.GoTo(5900);
        rig.MoveTo(300, 300);
        Assert.Null(Card(rig));
        rig.PlayTo(5910, tookS: 10);
        Assert.NotNull(Card(rig));

        rig.Pass(30);
        rig.Mpv.Listener.Flag(MpvProperty.EofReached, true);
        rig.Settle();
        rig.Pass(60);
        Assert.NotNull(Card(rig));
    }

    [AvaloniaFact]
    public async Task ItStaysWhereItIs_WhenTheControlsComeAndGo_AndKeepsClearOfTheRow()
    {
        using var rig = await new FilmRig(720, 480) { Facts = Fifth }.OpenAsync();
        rig.GoTo(5690);
        rig.LetControlsGo();
        rig.PlayTo(5700, tookS: 10);
        var alone = Card(rig)!.TranslatePoint(default, rig.View);
        rig.MoveTo(200, 200);
        Assert.True(rig.View.Bottom.IsEffectivelyVisible);
        Assert.Equal(alone, Card(rig)!.TranslatePoint(default, rig.View));
        Assert.True(alone!.Value.Y + Card(rig)!.Bounds.Height <= rig.View.Bottom.TranslatePoint(default, rig.View)!.Value.Y);
        Assert.Equal(720 - 16, alone.Value.X + Card(rig)!.Bounds.Width);
    }

    [AvaloniaFact]
    public async Task AMovieOffersNothing()
    {
        using var rig = await new FilmRig { Facts = new FilmFacts(7, "Heat") { CreditsStartS = 5700 } }.OpenAsync();
        rig.GoTo(5800);
        rig.MoveTo(300, 300);
        Assert.Null(Card(rig));
    }

    [AvaloniaFact]
    public async Task TheSleepTimer_IsNamedInTheStrip_CountsOnlyWhileItPlays_AndPausesTheFilm()
    {
        using var rig = await new FilmRig { Facts = Fifth }.OpenAsync();
        rig.PlayTo(10);
        rig.MoveTo(300, 300);
        Assert.False(rig.View.SleepBadge.IsVisible);
        rig.Model.Sleep = new SleepChoice(15);
        rig.Settle();
        Assert.True(rig.View.SleepBadge.IsVisible);
        Assert.Equal("15 min", rig.View.SleepText.Text);

        rig.Pass(14 * 60);
        rig.Press(PhysicalKey.Space);
        rig.Pass(3600);
        rig.Press(PhysicalKey.Space);
        Assert.True(rig.Player.State.Playing);
        rig.Pass(61);
        Assert.False(rig.Player.State.Playing);
        rig.Settle();
        Assert.False(rig.View.SleepBadge.IsVisible);
    }

    [AvaloniaFact]
    public async Task ThePlaybackInfo_StaysWithoutTheControls_AndAsksNothingOnceItIsOff()
    {
        using var rig = await new FilmRig().OpenAsync();
        rig.PlayTo(10);
        rig.Mpv.Answers["current-tracks/video/codec"] = "h264";
        rig.Mpv.Answers["current-tracks/audio/codec"] = "aac";
        Toggle();
        await Ui.WaitUntil(() => Info() is { IsVisible: true });
        Assert.Equal(["Video", "Decoder", "Dropped frames", "Audio"], Texts().Take(4));
        rig.MoveTo(300, 300);
        rig.LetControlsGo();
        Assert.False(rig.View.Overlay.IsVisible);
        Assert.True(Info()!.IsVisible);

        rig.Model.Lose(ApiErrorCode.Unreachable);
        rig.Settle();
        Assert.False(Info()!.IsVisible); // nothing plays
        await rig.OpenAsync();
        rig.Mpv.Answers["current-tracks/audio/codec"] = "aac";
        rig.Pass(1);
        await Ui.WaitUntil(() => Info() is { IsVisible: true });

        rig.MoveTo(400, 300);
        Toggle();
        Assert.False(Info()!.IsVisible);
        rig.LetControlsGo();
        Assert.Equal(0, rig.Clock.PendingTimers);

        void Toggle()
        {
            rig.Click(rig.View.MoreButton);
            rig.Click(rig.View.PanelLayer.GetVisualDescendants().OfType<PanelRow>()
                .Single(row => Avalonia.Automation.AutomationProperties.GetName(row) == "Playback info"));
            rig.Press(PhysicalKey.Escape);
        }

        FilmInfo? Info() => rig.View.Area.Children.OfType<FilmInfo>().FirstOrDefault();
        IEnumerable<string?> Texts() => Info()!.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text);
    }

    [AvaloniaFact]
    public async Task TheNews_LiesOverNothing_InASmallWindow()
    {
        using var rig = new FilmRig(720, 480) { Facts = Fifth };
        rig.View.Resources["UiScale"] = 1.5;
        await rig.OpenAsync();
        (string, string)[] answers =
        [
            ("current-tracks/video/codec", "hevc"), ("video-params/w", "3840"), ("video-params/h", "1606"), ("container-fps", "23.976"),
            ("current-tracks/audio/codec", "eac3"), ("audio-params/channel-count", "6"), ("audio-bitrate", "640000"),
        ];
        foreach (var (name, value) in answers) rig.Mpv.Answers[name] = value;
        rig.PlayTo(10);
        rig.Click(rig.View.MoreButton);
        var row = rig.View.PanelLayer.GetVisualDescendants().OfType<PanelRow>()
            .Single(row => Avalonia.Automation.AutomationProperties.GetName(row) == "Playback info");
        row.BringIntoView();
        rig.Settle();
        rig.Click(row);
        rig.Press(PhysicalKey.Escape);
        FilmInfo info = null!;
        await Ui.WaitUntil(() => (info = rig.View.Area.Children.OfType<FilmInfo>().FirstOrDefault()!) is { IsVisible: true });
        rig.LetControlsGo();
        rig.Press(PhysicalKey.ArrowUp);
        Assert.False(rig.View.News.Bounds.Intersects(info.Bounds));
        Assert.Equal(1, info.Opacity);

        rig.GoTo(5695);
        rig.PlayTo(5701, tookS: 6);
        rig.Press(PhysicalKey.ArrowUp);
        Assert.False(rig.View.News.Bounds.Intersects(Card(rig)!.Bounds));
        Assert.Equal(0, info.Opacity); // the news is in its place for a moment
        rig.Pass(1);
        rig.Pass(1); // it fades out
        Assert.Equal(1, info.Opacity);
    }

    [Fact]
    public void ThePlaybackInfo_LeavesOutWhatIsNotKnown()
    {
        var stats = new PlayerStats
        {
            VideoCodec = "hevc", Width = 3840, Height = 1606, FramesPerSecond = 23.976, HardwareDecoder = "d3d11va", DroppedFrames = 2,
            VideoBitsPerSecond = 17_000_000, AudioCodec = "eac3", AudioChannels = 6, AudioBitsPerSecond = 640_000,
        };

        Assert.Equal(
        [
            ("Video", "3840×1606 · HEVC · 23.976 fps"), ("Decoder", "Graphics card"), ("Dropped frames", "2"), ("Audio", "E-AC-3 5.1"),
            ("Bitrate", "17.6 Mbps"), ("Buffer", "34 s"),
        ], FilmInfo.Lines(stats, 34.2));
        Assert.Equal([("Audio", "AAC")], FilmInfo.Lines(new PlayerStats { AudioCodec = "aac" }, null));
        Assert.Contains(("Decoder", "Processor"), FilmInfo.Lines(stats with { HardwareDecoder = null }, null));
    }

    [AvaloniaFact]
    public async Task TheMediaKeys_HaveTheFilm_AndWorkOnIt()
    {
        var keys = new Keys();
        using var rig = new FilmRig(change: parts => parts with { Cover = (film, _) => Task.FromResult<string?>($@"C:\stills\{film.FileId}.jpg") }) { Facts = Fifth };
        _ = new FilmOnKeys(rig.Model, keys);
        await rig.StartAsync();
        Assert.Null(keys.Look); // nothing yet that a key could play
        await rig.LoadAsync();
        rig.PlayTo(10);
        await Ui.WaitUntil(() => keys.Look?.Picture is not null);
        Assert.Equal(new MediaKeysLook("Fallout", "S1 E5 · The Past", @"C:\stills\7.jpg", Plays: true, HasNext: true), keys.Look);

        keys.Press(MediaKeyPress.Pause);
        rig.Settle();
        Assert.False(rig.Player.State.Playing);
        Assert.False(keys.Look!.Plays);
        keys.Press(MediaKeyPress.Play);
        rig.Settle();
        Assert.True(rig.Player.State.Playing);
        keys.Press(MediaKeyPress.Next);
        rig.Settle();
        await Ui.WaitUntil(() => rig.Playback.Played.Count == 1);

        rig.Model.Leave();
        Assert.Null(keys.Look);
    }

    [AvaloniaFact]
    public async Task CreditsStartHere_KeepsThePlace_AndSaysWhenItCouldNot()
    {
        var folder = Path.Combine(Path.GetTempPath(), "rc-credits-" + Guid.NewGuid().ToString("N"));
        var library = new LibraryDatabase(Path.Combine(folder, "library.db"));
        using (var connection = library.Open())
        {
            using var add = connection.CreateCommand();
            add.CommandText = """
                INSERT INTO folders(id, path, enabled, added_at) VALUES (1, 'D:\Films', 1, '2026-01-01');
                INSERT INTO files(id, folder_id, rel_path, size, mtime, duration_s, first_seen, missing, parsed_json) VALUES
                    (7, 1, 'Film (2024).mkv', 100, 1, 6000, '2026-01-05', 0, '{}');
                """;
            add.ExecuteNonQuery();
        }

        using (var rig = new FilmRig(change: parts => parts with { Credits = new CreditsStore(library) }))
        {
            await rig.OpenAsync();
            await rig.Model.SetCreditsAsync(0);
            Assert.Equal("Couldn't save where the credits start", rig.View.News.Text);
            Assert.Equal((null, false), (rig.Model.CreditsStartS, rig.Model.Facts!.HasOwnCredits));

            await rig.Model.SetCreditsAsync(5400);
            Assert.Equal((5400, true), (rig.Model.CreditsStartS, rig.Model.Facts!.HasOwnCredits));
            Assert.Contains(rig.Model.Marks, mark => mark is { Name: "Credits", TimeS: 5400 });

            await rig.Model.SetCreditsAsync(null);
            Assert.Equal((null, false), (rig.Model.CreditsStartS, rig.Model.Facts!.HasOwnCredits));
        }

        SqliteConnection.ClearAllPools();
        Directory.Delete(folder, recursive: true);
    }

    private sealed class Keys : IMediaKeys
    {
        public event Action<MediaKeyPress>? Pressed;

        public MediaKeysLook? Look { get; private set; }

        public void Show(MediaKeysLook? look) => Look = look;

        public void Press(MediaKeyPress press) => Pressed?.Invoke(press);
    }
}
