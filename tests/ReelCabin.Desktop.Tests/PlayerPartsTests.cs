using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Playback;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Core.Remote;
using ReelCabin.Desktop.Player;

namespace ReelCabin.Desktop.Tests;

/// <summary>The player's small parts, each on its own.</summary>
public sealed class PlayerPartsTests
{
    private static readonly CultureInfo Dutch = CultureInfo.GetCultureInfo("nl-NL");
    private static readonly DateTime Evening = new(2026, 12, 26, 22, 30, 0, DateTimeKind.Unspecified);

    [Fact]
    public void EndsAt_LeavesTheCreditsOut_UntilTheyRun()
    {
        var length = TimeSpan.FromHours(2);
        var known = EndTime.Of(Evening, TimeSpan.Zero, length, 1, 6600, leaveCredits: true, Dutch);
        Assert.Equal(("Ends at 00:20", "00:30 with credits"), (known.Text, known.Tip));
        var whole = EndTime.Of(Evening, TimeSpan.Zero, length, 1, 6600, leaveCredits: false, Dutch);
        Assert.Equal(("Ends at 00:30", "00:20 without credits"), (whole.Text, whole.Tip));
        var running = EndTime.Of(Evening, TimeSpan.FromSeconds(6700), length, 1, 6600, leaveCredits: true, Dutch);
        Assert.Null(running.Tip);
        Assert.Null(EndTime.Of(Evening, TimeSpan.Zero, length, 1, null, leaveCredits: true, Dutch).Tip);
        Assert.Equal("Ends at 23:30", EndTime.Of(Evening, TimeSpan.Zero, length, 2, null, true, Dutch).Text);
        Assert.Equal("Ends at 12:30 AM", EndTime.Of(Evening, TimeSpan.Zero, length, 1, null, true, CultureInfo.GetCultureInfo("en-US")).Text.Replace('\u202f', ' '));
    }

    [Theory]
    [InlineData("eng", null, 6, false, "English 5.1", null)]
    [InlineData("eng", "Director's commentary", 2, false, "English 2.0", "Director's commentary")]
    [InlineData("eng", "English 5.1", 6, false, "English 5.1", null)]
    [InlineData(null, "Isolated score", 2, false, "Isolated score 2.0", null)]
    [InlineData("und", null, null, false, "Track 3", null)]
    public void AnAudioTrack_IsCalledByItsLanguage(string? language, string? title, int? channels, bool forced, string name, string? detail)
    {
        var track = new PlayerTrack(1, TrackKind.Audio, language, title, "aac", false, channels, false, forced, false);
        Assert.Equal(name, TrackNames.Of(track, 3));
        Assert.Equal(detail, TrackNames.Detail(track));
    }

    [Theory]
    [InlineData(false, false, "Ukrainian")]
    [InlineData(true, false, "Ukrainian (forced)")]
    [InlineData(false, true, "Ukrainian (SDH)")]
    public void ASubtitleTrack_SaysWhatItIsFor(bool forced, bool hearing, string name) =>
        Assert.Equal(name, TrackNames.Of(new PlayerTrack(1, TrackKind.Subtitle, "ukr", null, "subrip", false, null, false, forced, hearing), 1));

    [Theory]
    [InlineData(4324, 8480, "1:12:04")]
    [InlineData(64, 8480, "0:01:04")]
    [InlineData(64, 1500, "1:04")]
    public void ATimeHasHours_WhereTheFilmDoes(double at, double length, string text) =>
        Assert.Equal(text, FilmTime.Text(TimeSpan.FromSeconds(at), TimeSpan.FromSeconds(length)));

    [Fact]
    public void AProblem_OffersToTryAgain_OnlyWhereThatCanHelp()
    {
        Assert.All((ApiErrorCode[])[ApiErrorCode.FileMissing, ApiErrorCode.NotFound, ApiErrorCode.Unauthorized], code => Assert.False(FilmProblem.Of(code).CanRetry));
        Assert.All((ApiErrorCode[])[ApiErrorCode.StreamStopped, ApiErrorCode.TooManyStreams, ApiErrorCode.Unreachable, ApiErrorCode.DriveUnavailable],
            code => Assert.True(FilmProblem.Of(code) is { CanRetry: true, Step: not null }));
        Assert.Same(FilmProblem.FileMissing, FilmProblem.OfFile(Path.Combine(Path.GetTempPath(), "no such film.mkv")));
        Assert.Same(FilmProblem.CantPlay, FilmProblem.OfFile(typeof(PlayerPartsTests).Assembly.Location));
        var free = "QWERTYUIOPASDFGHJKLZXCVBNM".First(letter => !Directory.Exists($@"{letter}:\"));
        Assert.Same(FilmProblem.DriveMissing, FilmProblem.OfFile($@"{free}:\Films\Film.mkv"));
    }

    [AvaloniaFact]
    public void TheRow_LetsGoOfOneControlAtATime_AndTakesThemBack()
    {
        var row = new RowPanel { Height = 40 };
        var all = new List<Control>();
        foreach (var (order, right, shortens) in ((int, bool, bool)[])[(0, false, false), (3, false, false), (2, false, true), (1, false, false), (0, true, false), (4, true, false)])
        {
            var control = new Meter(shortens ? 60 : 0) { Tag = order };
            RowPanel.SetOrder(control, order);
            RowPanel.SetRight(control, right);
            RowPanel.SetShortens(control, shortens);
            all.Add(control);
            row.Children.Add(control);
        }

        // Six of 100, four gaps of 2 and one of 20.
        Assert.Equal([0, 3, 2, 1, 0, 4], Fit(628));
        Assert.Equal([0, 3, 2, 0, 4], Fit(627));
        Assert.Equal(100, all[2].Bounds.Width);
        Assert.Equal([0, 3, 2, 0, 4], Fit(500)); // the third got shorter
        Assert.Equal(60, all[2].Bounds.Width);
        Assert.Equal([0, 2, 0, 4], Fit(400));
        Assert.Equal([0, 2, 0], Fit(300));
        Assert.Equal([0, 2, 0], Fit(50));
        Assert.Equal([0, 3, 2, 1, 0, 4], Fit(1000));
        Assert.Equal(1000, all[^1].Bounds.Right);

        List<int> Fit(double width)
        {
            row.Measure(new Size(width, 40));
            row.Arrange(new Rect(0, 0, width, 40));
            return row.InView.Select(c => (int)c.Tag!).ToList();
        }
    }

    [Fact]
    public void AnEpisode_KnowsTheNextOne_PastThoseInTheSameFile()
    {
        var title = Show(Row(1, "One", 10), Row(2, "Two", 11), Row(3, "Three", 11), Row(4, "Four", 12) with { Missing = true }, Row(5, "Five", 13));
        var facts = new FilmFacts(11, "file").Of(title);
        Assert.Equal("S1 E2–3", facts.EpisodeLine);
        Assert.Equal(13, facts.Next?.FileId); // the fourth isn't there
        Assert.Equal("S1 E5 · Five", facts.Next?.Line);
        Assert.Equal(1, facts.Current);
        Assert.Equal([10, 11, 11, 13], facts.Episodes.Select(e => e.FileId));
        Assert.Null(new FilmFacts(13, "file").Of(title).Next);
        Assert.Equal(-1, new FilmFacts(99, "file").Of(title).Current);
    }

    private static EpisodeRow Row(int number, string name, int fileId) =>
        new(number, 1, number, name, null, 40, false, fileId, false, 0, 2400, false);

    private static TitleDetailsView Show(params EpisodeRow[] rows) =>
        new(1, TitleKind.Show, "Show", null, null, null, null, null, null, false, false, false, [new SeasonView(1, 1, "Season 1", false, rows)], []);

    private sealed class Meter(double least) : Control
    {
        protected override Size MeasureOverride(Size availableSize) =>
            new(least > 0 && availableSize.Width < 100 ? least : 100, 20);
    }
}
