using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Core.Remote;
using ReelCabin.Desktop.Player;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Tests;

/// <summary>Draws the player's states to look at. They are saved only into the folder that REELCABIN_SHOTS names.</summary>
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
        rig.MoveTo(width / 2, height / 2);
        rig.Press(PhysicalKey.Tab);
        rig.Press(PhysicalKey.Tab);
        await Save("focus");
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

    private static async Task<FilmRig> RigAsync(double width, double height, double scale, bool open = true)
    {
        var rig = new FilmRig(width, height, parts => parts with
        {
            OtherPlayers = () => [new PlayerChoice("mpc", "MPC-HC", false, null), new PlayerChoice("vlc", "VLC", false, null)],
        }) { Facts = Episode, Chapters = Chapters };
        rig.View.Resources["UiScale"] = scale;
        if (!open) return rig;
        await rig.OpenAsync();
        rig.PlayTo(2200);
        rig.MoveTo(width / 2, height / 2);
        return rig;
    }
}
