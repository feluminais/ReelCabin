using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Players;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Tests.Players.BuiltIn;
using ReelCabin.Desktop.Player;

namespace ReelCabin.Desktop.Tests.Support;

/// <summary>
/// The player's controls over a film that a test plays by hand, on a clock that only the test moves. There is no libmpv and no
/// picture in it.
/// </summary>
internal sealed class FilmRig : IDisposable
{
    public const string Film = @"D:\Films\Film (2024).mkv";

    /// <summary>Two audio tracks and three of subtitles, as mpv lists them. The id that plays has an asterisk.</summary>
    private static readonly (string Type, int Id, string Facts)[] AllTracks =
    [
        ("video", 1, "\"codec\":\"hevc\""),
        ("audio", 1, "\"lang\":\"eng\",\"codec\":\"eac3\",\"demux-channel-count\":6"),
        ("audio", 2, "\"lang\":\"deu\",\"codec\":\"aac\",\"demux-channel-count\":2"),
        ("sub", 1, "\"lang\":\"eng\",\"codec\":\"subrip\""),
        ("sub", 2, "\"lang\":\"eng\",\"title\":\"SDH\",\"hearing-impaired\":true,\"codec\":\"subrip\""),
        ("sub", 3, "\"lang\":\"spa\",\"codec\":\"hdmv_pgs_subtitle\""),
    ];

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "rc-film-" + Guid.NewGuid().ToString("N"));
    private Border? _picture;

    public FilmRig(double width = 1200, double height = 760, Func<PlayerParts, PlayerParts>? change = null)
    {
        Settings = new SettingsStore(Path.Combine(_folder, "settings.json"));
        Hub = new ActivityHub(Clock);
        var parts = new PlayerParts(Settings, Playback, Hub, Clock) { Find = _ => Facts };
        Model = new PlayerModel(change?.Invoke(parts) ?? parts);
        View = new PlayerView();
        View.Attach(Model);
        Window = new Window { Width = width, Height = height, Content = View };
    }

    public ManualClock Clock { get; } = new();

    public FakeMpv Mpv { get; private set; } = new();

    public FakePlayback Playback { get; } = new();

    public SettingsStore Settings { get; }

    public ActivityHub Hub { get; }

    public PlayerModel Model { get; }

    public PlayerView View { get; }

    public Window Window { get; }

    public BuiltInPlayer Player { get; private set; } = null!;

    /// <summary>What the library says about the film.</summary>
    public FilmFacts? Facts { get; set; } = new(7, "Big Buck Bunny");

    public double Length { get; set; } = 6000;

    /// <summary>Chapters as mpv lists them.</summary>
    public string? Chapters { get; set; }

    /// <summary>False for a film with sound alone.</summary>
    public bool HasSubtitles { get; set; } = true;

    /// <summary>Starts a film, which stays unopened until <see cref="Load"/>.</summary>
    public async Task StartAsync(double startS = 0)
    {
        if (!Window.IsVisible) Window.Show();
        Mpv = new FakeMpv { TrackList = ListOf(1, null) };
        Player = new BuiltInPlayer(new PlaybackTracks(), Model.Kept(new PlayerTuning()), Mpv.Connect, time: Clock);
        Model.Show(Player);
        View.Show();
        await Player.StartAsync(Film, startS > 0 ? TimeSpan.FromSeconds(startS) : null, TestContext.Current.CancellationToken);
        await Ui.WaitUntil(() => Mpv.Sent.Exists(sent => sent.StartsWith("loadfile", StringComparison.Ordinal)));
        Settle();
    }

    public async Task<FilmRig> OpenAsync(double startS = 0)
    {
        await StartAsync(startS);
        await LoadAsync();
        return this;
    }

    public async Task LoadAsync()
    {
        Mpv.Listener.Text(MpvProperty.TrackList, Mpv.TrackList);
        Mpv.Listener.Text(MpvProperty.ChapterList, Chapters);
        Mpv.Load(Length);
        await Ui.WaitUntil(() => Model.IsOpen && (Facts is null || Model.Facts is not null));
        Settle();
    }

    /// <summary>mpv plays these tracks now, as after a pick.</summary>
    public void PlayTracks(int audio, int? subtitle)
    {
        Mpv.TrackList = ListOf(audio, subtitle);
        Mpv.Listener.Text(MpvProperty.TrackList, Mpv.TrackList);
        Settle();
    }

    private string ListOf(int audio, int? subtitle) => "[" + string.Join(',', AllTracks.Where(t => HasSubtitles || t.Type != "sub").Select(t =>
        $"{{\"type\":\"{t.Type}\",\"id\":{t.Id},\"selected\":{(t.Type == "video" || t.Id == (t.Type == "audio" ? audio : subtitle) ? "true" : "false")},{t.Facts}}}")) + "]";

    /// <summary>The film plays on to a place, and the clock with it.</summary>
    public void PlayTo(double placeS, double? tookS = null)
    {
        Clock.Advance(TimeSpan.FromSeconds(tookS ?? 1));
        Mpv.Listener.Number(MpvProperty.TimePos, placeS);
        Settle();
    }

    /// <summary>Goes to a place, as a press on the seek bar does.</summary>
    public void GoTo(double placeS)
    {
        Model.SeekTo(TimeSpan.FromSeconds(placeS));
        Mpv.FinishSeek(placeS);
        Settle();
    }

    /// <summary>Nobody touches anything until the controls are gone.</summary>
    public void LetControlsGo()
    {
        Pass(4);
        Pass(0.5);
    }

    public void Pass(double seconds)
    {
        Clock.Advance(TimeSpan.FromSeconds(seconds));
        Settle();
    }

    /// <summary>Saves the window for a person to look at, once everything that fades or slides has come to its end.</summary>
    public async Task SaveAsync(string name, Window? window = null)
    {
        if (Environment.GetEnvironmentVariable("REELCABIN_SHOTS") is not { Length: > 0 }) return;
        for (var i = 0; i < 12; i++)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            await Task.Delay(25);
            Settle();
        }

        Frames.Save(window ?? Window, "player-" + name);
    }

    public void Settle()
    {
        Ui.Flush();
        Window.UpdateLayout();
        Ui.Flush();
    }

    /// <summary>Puts a still picture where the film is.</summary>
    public void Paint(IBrush film)
    {
        var root = (Panel)View.Surface.Parent!;
        if (_picture is null)
        {
            _picture = new Border { IsHitTestVisible = false };
            root.Children.Insert(1, _picture);
        }

        _picture.Background = film;
    }

    public void Press(PhysicalKey key, RawInputModifiers with = RawInputModifiers.None)
    {
        Window.KeyPressQwerty(key, with);
        Window.KeyReleaseQwerty(key, with);
        Settle();
    }

    public void MoveTo(double x, double y)
    {
        Window.MouseMove(new Point(x, y), RawInputModifiers.None);
        Settle();
    }

    public void Click(Control control) => Click(Centre(control));

    public void Click(Point at, MouseButton button = MouseButton.Left)
    {
        Window.MouseMove(at, RawInputModifiers.None);
        Window.MouseDown(at, button);
        Window.MouseUp(at, button);
        Settle();
    }

    public Point Centre(Control control) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), Window) ?? throw new InvalidOperationException("Not in the window.");

    /// <summary>
    /// Whether each icon in view is in the middle of its button, by the button's name. It goes by what the icon draws, which is its
    /// whole size even in less room. Half a pixel is left to the rounding of the layout.
    /// </summary>
    public static Dictionary<string, bool> CentredIcons(Visual under)
    {
        var icons = from button in under.GetVisualDescendants().OfType<Button>()
                    where button.IsEffectivelyVisible && button.Classes.Contains("film")
                    from icon in button.GetVisualDescendants().OfType<Glyph>()
                    select (Button: button, Icon: icon);
        return icons.ToDictionary(pair => pair.Button.Name!, pair =>
        {
            var off = pair.Icon.TranslatePoint(new Point(pair.Icon.Size / 2, pair.Icon.Size / 2), pair.Button)!.Value - new Rect(pair.Button.Bounds.Size).Center;
            return Math.Abs(off.X) <= 0.5 && Math.Abs(off.Y) <= 0.5;
        });
    }

    public void Dispose()
    {
        View.Hide();
        Model.Leave();
        Window.Close();
        Player?.Close();
        Ui.Flush();
        Model.Saving.Wait();
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }
}
