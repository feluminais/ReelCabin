using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Player;
using ReelCabin.Desktop.Player.Panels;
using ReelCabin.Desktop.Tests.Support;

namespace ReelCabin.Desktop.Tests;

/// <summary>The quality of a film that comes from another PC: its button, its panel, and what a film begins with.</summary>
public sealed class PlayerQualityTests
{
    private readonly FakeFilmQuality _quality = new();

    [AvaloniaFact]
    public async Task AFilmOnThisPc_HasNoQualities()
    {
        using var rig = await new FilmRig().OpenAsync();
        rig.Press(PhysicalKey.Q);
        Assert.False(rig.View.QualityButton.IsVisible);
        Assert.Empty(Rows(rig));
    }

    [AvaloniaFact]
    public async Task ThePanelNamesEveryQuality_AndTheButtonTheOneThatArrives()
    {
        _quality.Best = "1080p";
        using var rig = await OpenAsync(QualityPick.Original);
        Assert.Equal("2160p", rig.View.QualityButton.Content);

        rig.Press(PhysicalKey.Q);
        Assert.Equal(["Auto, 1080p", "Original, 18.4 Mbps", "1080p, 8.0 Mbps, Recommended", "720p, 4.0 Mbps", "480p, 1.5 Mbps"], Rows(rig).Select(AutomationProperties.GetName));
        Assert.Equal("Original", On(rig));
        Assert.True(Rows(rig)[1].IsFocused);

        // The film goes on until the new one is there.
        rig.Click(Row(rig, "720p"));
        await SentAsync(rig, FakeFilmQuality.UrlOf("720p", 0));
        Assert.Equal("720p", On(rig));
        Assert.Equal("2160p", rig.View.QualityButton.Content);
        rig.Mpv.Load(rig.Length);
        await UntilAsync(rig, () => (string)rig.View.QualityButton.Content! == "720p");
        Assert.NotEmpty(Rows(rig));
    }

    [AvaloniaFact]
    public async Task AtALowerQuality_TheFilmsOwnTracksAreListed_AndAnotherAudioIsAskedFor()
    {
        using var rig = await OpenAsync("720p");
        await SentAsync(rig, FakeFilmQuality.UrlOf("720p", 0));
        rig.Mpv.TrackList = """[{"type":"video","id":1,"selected":true},{"type":"audio","id":1,"selected":true},{"type":"sub","id":1,"lang":"eng","external":true}]""";
        rig.Mpv.Load(rig.Length);
        await UntilAsync(rig, () => rig.Model.QualityText == "720p");

        Assert.Equal(2, rig.Model.AudioTracks.Count);
        Assert.Equal(1, rig.Model.Audio!.Id);
        Assert.Equal(3, rig.Model.SubtitleTracks.Count);

        rig.Model.PickAudio(rig.Model.AudioTracks[1]);
        Assert.Equal(2, rig.Model.Audio!.Id);
        await SentAsync(rig, FakeFilmQuality.UrlOf("720p", 1));
        rig.Mpv.Load(rig.Length);
        await UntilAsync(rig, () => rig.Model.IsOpen && rig.Player.State.Open);

        // The film itself comes back with the same one.
        rig.Mpv.Clear();
        _ = rig.Model.PickQualityAsync(QualityPick.Original);
        await SentAsync(rig, FilmRig.Film);
        rig.Mpv.Load(rig.Length);
        await SentAsync(rig, "aid=2");
        Assert.Equal(["720p", "audio 1", "original"], _quality.Asked);
    }

    [AvaloniaFact]
    public async Task AnAudioTheServerRefuses_LeavesTheOldOneOn()
    {
        using var rig = await OpenAsync("720p");
        await SentAsync(rig, FakeFilmQuality.UrlOf("720p", 0));
        rig.Mpv.Load(rig.Length);
        await UntilAsync(rig, () => rig.Model.QualityText == "720p");
        _quality.Problem = new ApiException(ApiErrorCode.QualityBusy);

        rig.Model.PickAudio(rig.Model.AudioTracks[1]);
        await UntilAsync(rig, () => rig.View.News.Text == PlayerModel.TooManyConverted);
        Assert.Equal(1, rig.Model.Audio!.Id);
    }

    [AvaloniaFact]
    public async Task ARefusal_IsSaidInThePanel_AndOverThePictureOnceItIsClosed()
    {
        using var rig = await OpenAsync(QualityPick.Original);
        _quality.Problem = new ApiException(ApiErrorCode.QualityBusy);
        rig.Press(PhysicalKey.Q);
        rig.Click(Row(rig, "720p"));
        await UntilAsync(rig, () => Warning(rig).IsVisible);
        Assert.Equal("Too many videos are being converted. Try again later.", Warning(rig).Text);
        Assert.Equal("Original", On(rig));
        Assert.False(rig.View.News.IsVisible);

        _quality.Problem = new ServerUnreachableException();
        var answers = new TaskCompletionSource();
        _quality.Answers = answers.Task;
        rig.Click(Row(rig, "480p"));
        rig.Press(PhysicalKey.Escape);
        answers.SetResult();
        await UntilAsync(rig, () => rig.View.News.IsVisible);
        Assert.Equal("Can't reach the server. Try again.", rig.View.News.Text);
    }

    [AvaloniaFact]
    public async Task TheSpeedTest_ShowsWhatItFound_AndEndsWithThePanel()
    {
        using var rig = await OpenAsync(QualityPick.Original);
        rig.Press(PhysicalKey.Q);
        var test = Test(rig);
        Assert.Equal("Test speed", test.Content);
        rig.Click(test);
        Assert.Equal(("Cancel", "Testing…"), (test.Content, Numbers(rig)));
        rig.Click(test);
        await UntilAsync(rig, () => (string)test.Content! == "Test speed" && _quality.TestWasCancelled);
        Assert.NotEqual("Testing…", Numbers(rig));

        _quality.Finds = new ConnectionSpeed(42_500_000, TimeSpan.FromMilliseconds(4), DateTimeOffset.UnixEpoch);
        rig.Click(test);
        await UntilAsync(rig, () => Numbers(rig) == "42.5 Mbps · 4 ms");
        Assert.EndsWith("Recommended", AutomationProperties.GetName(Row(rig, "1080p")), StringComparison.Ordinal);

        _quality.Finds = null;
        rig.Click(test);
        rig.Press(PhysicalKey.Escape);
        await UntilAsync(rig, () => _quality.TestWasCancelled);
    }

    [AvaloniaFact]
    public async Task TheNumbersMoveOnlyWhileThePanelIsOpen()
    {
        using var rig = await OpenAsync(QualityPick.Original);
        rig.Mpv.Answers["video-bitrate"] = "7700000";
        rig.Mpv.Answers["audio-bitrate"] = "400000";
        rig.Press(PhysicalKey.Q);
        await UntilAsync(rig, () => Numbers(rig).StartsWith("8.1 Mbps · Buffer", StringComparison.Ordinal));
        rig.Mpv.Answers["video-bitrate"] = "8700000";
        rig.Pass(1);
        await UntilAsync(rig, () => Numbers(rig).StartsWith("9.1 Mbps", StringComparison.Ordinal));

        rig.Press(PhysicalKey.Escape);
        rig.LetControlsGo();
        Assert.Equal(0, rig.Clock.PendingTimers);
    }

    [AvaloniaTheory]
    [InlineData(QualityPick.Original, null)]
    [InlineData("480p", "480p")]
    [InlineData(QualityPick.Auto, "1080p")]
    public async Task AFilmBeginsWithWhatSettingsSay(string kept, string? opened)
    {
        _quality.Best = "1080p";
        using var rig = await OpenAsync(kept);
        if (opened is not null) await SentAsync(rig, FakeFilmQuality.UrlOf(opened, 0));
        else Assert.Empty(_quality.Asked);
    }

    [AvaloniaFact]
    public async Task TheNextFilmBeginsWithWhatWasPicked_UntilThePlayerIsLeft()
    {
        using var rig = await OpenAsync(QualityPick.Original);
        var pick = rig.Model.PickQualityAsync("480p");
        await SentAsync(rig, FakeFilmQuality.UrlOf("480p", 0));
        rig.Mpv.Load(rig.Length);
        Assert.Null(await pick);

        rig.Model.Unfollow();
        await rig.OpenAsync();
        await SentAsync(rig, FakeFilmQuality.UrlOf("480p", 0));

        rig.Model.Leave();
        _quality.Asked.Clear();
        await rig.OpenAsync();
        Assert.Empty(_quality.Asked);
    }

    private async Task<FilmRig> OpenAsync(string kept)
    {
        var rig = new FilmRig(change: parts => parts with { Quality = _quality });
        rig.Settings.Update(s => s with { Player = s.Player with { Quality = kept } });
        rig.Settle();
        await rig.OpenAsync();
        await UntilAsync(rig, () => rig.Model.Quality is not null);
        return rig;
    }

    private static List<PanelRow> Rows(FilmRig rig) => rig.View.PanelLayer.GetVisualDescendants().OfType<PanelRow>().ToList();

    private static PanelRow Row(FilmRig rig, string name) => Rows(rig).Single(row => AutomationProperties.GetName(row)!.Split(", ")[0] == name);

    private static string On(FilmRig rig) => AutomationProperties.GetName(Rows(rig).Single(row => row.IsOnNow))!.Split(", ")[0];

    private static Button Test(FilmRig rig) => rig.View.PanelLayer.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("filmSmall"));

    private static string Numbers(FilmRig rig) => ((DockPanel)Test(rig).Parent!).Children.OfType<TextBlock>().Single().Text ?? "";

    private static TextBlock Warning(FilmRig rig) => rig.View.PanelLayer.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("filmWarning"));

    private static Task SentAsync(FilmRig rig, string part) => UntilAsync(rig, () => rig.Mpv.Sent.Exists(sent => sent.Contains(part, StringComparison.Ordinal)));

    private static Task UntilAsync(FilmRig rig, Func<bool> met) => Ui.WaitUntil(() =>
    {
        rig.Settle();
        return met();
    });
}
