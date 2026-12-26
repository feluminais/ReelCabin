using System.Text.Json;
using System.Text.Json.Nodes;
using ReelCabin.Core.Playback;
using ReelCabin.Core.Players;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Core.Tests.Support;

namespace ReelCabin.Core.Tests.Players.BuiltIn;

/// <summary>
/// The built-in player against tests/fixtures/player, which PlayerSpecTest.kt checks the phone's player against, so the two
/// don't drift apart.
/// </summary>
public sealed class PlayerSpecTests
{
    private static readonly JsonNode Spec = Read("player-spec.json");
    private static readonly JsonNode Lists = Read("mpv-parse-fixtures.json");

    private static JsonNode Read(string file) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(SourceTree.ProjectDirectory, "..", "fixtures", "player", file)))!;

    private static Dictionary<string, string> Options(JsonNode node) => node.Deserialize<Dictionary<string, string>>()!;

    [Fact]
    public void Libmpv_is_set_up_the_same()
    {
        var options = MpvOptions.ForFilm(new PlaybackTracks(), paused: false, new PlayerTuning());
        Assert.All(Options(Spec["options"]!), option => Assert.Equal(option.Value, options[option.Key]));
        var followed = MpvCore.Observed.Select(property => property.Name).ToList();
        Assert.All(Spec["observed"].Deserialize<string[]>()!, property => Assert.Contains(property, followed));
    }

    [Fact]
    public void Tracks_are_preferred_the_same() => Assert.All(Spec["trackOptions"]!.AsArray(), wish => Assert.Equal(
        Options(wish!["options"]!),
        MpvOptions.TracksToPrefer(new PlaybackTracks((string?)wish["audioLanguage"], (string?)wish["subtitles"]))));

    [Fact]
    public void Values_have_the_same_text_and_range()
    {
        Assert.All(Spec["seconds"]!.AsArray(), s => Assert.Equal((string?)s!["text"], MpvOptions.Seconds((double)s["value"]!)));
        Assert.Equal(PlayerTuning.MinSubtitleScale, (double)Spec["subtitleScale"]!["min"]!);
        Assert.Equal(PlayerTuning.MaxSubtitleScale, (double)Spec["subtitleScale"]!["max"]!);
        Assert.Equal(PlayerTuning.MaxSubtitlePosition, (int)Spec["maxSubtitlePosition"]!);
        Assert.Equal(PlayerTuning.NormalVolume, (int)Spec["volume"]!["normal"]!);
        Assert.Equal(PlayerTuning.MaxVolume, (int)Spec["volume"]!["max"]!);
        Assert.Equal(Spec["speeds"].Deserialize<double[]>()!, PlayerRules.Speeds);
        Assert.Equal((double)Spec["nextEpisodeWindowS"]!, PlayerRules.NextEpisodeWindow.TotalSeconds);
    }

    // The phone shows that name so far, so it isn't in the shared answers.
    [Fact]
    public void A_chapter_mpv_calls_unnamed_has_no_name() =>
        Assert.Equal([new PlayerChapter(null, 0)], MpvLists.Chapters("""[{"title":"(unnamed)","time":0}]"""));

    [Fact]
    public void Chapters_are_stepped_through_the_same()
    {
        var chapters = Spec["chapterStartsS"].Deserialize<double[]>()!.Select(start => new PlayerChapter(null, start)).ToList();
        Assert.All(Spec["chapterMoves"]!.AsArray(), move =>
        {
            var at = TimeSpan.FromSeconds((double)move!["positionS"]!);
            Assert.Equal((int)move["index"]!, PlayerRules.ChapterAt(chapters, at));
            Assert.Equal((double?)move["previousS"], PlayerRules.PreviousChapter(chapters, at)?.TotalSeconds);
            Assert.Equal((double?)move["nextS"], PlayerRules.NextChapter(chapters, at)?.TotalSeconds);
        });
        Assert.Null(PlayerRules.PreviousChapter([], TimeSpan.FromSeconds(5)));
        Assert.Null(PlayerRules.NextChapter([], TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void A_film_counts_as_watched_at_the_same_place()
    {
        Assert.All(Spec["watched"]!.AsArray(), film =>
            Assert.Equal((bool)film!["watched"]!, WatchRules.IsWatched((double)film["positionS"]!, (double)film["durationS"]!)));
        Assert.All(Spec["endedCountsAsWatched"]!.AsArray(), film =>
            Assert.Equal((bool)film!["watched"]!, WatchRules.EndedCountsAsWatched((double?)film["positionS"], (double)film["durationS"]!)));
    }

    [Fact]
    public void Track_lists_are_read_the_same() => Assert.All(Lists["trackLists"]!.AsArray(), list =>
    {
        var tracks = MpvLists.Tracks((string?)list!["text"]);
        var expected = list["tracks"]!.AsArray().Select(track => (
            (int)track!["id"]!, (string)track["kind"]!, (string?)track["language"], (string?)track["title"], (string?)track["codec"], (bool)track["selected"]!));
        Assert.Equal(expected, tracks.Select(track => (track.Id, track.Kind.ToString(), track.Language, track.Title, track.Codec, track.Selected)));
        Assert.Equal(
            list["picked"] is { } picked ? new PickedTracks((int?)picked["audio"], (int?)picked["subtitle"]) : null,
            MpvLists.Picked(tracks));
    });

    [Fact]
    public void Chapter_lists_are_read_the_same() => Assert.All(Lists["chapterLists"]!.AsArray(), list => Assert.Equal(
        list!["chapters"]!.AsArray().Select(chapter => new PlayerChapter((string?)chapter!["title"], (double)chapter["timeS"]!)),
        MpvLists.Chapters((string?)list["text"])));

    // What only the desktop reads from the same lists.
    [Fact]
    public void Tracks_say_where_they_come_from_and_what_they_are_for()
    {
        var tracks = MpvLists.Tracks("""
            [{"id":1,"type":"audio","demux-channel-count":6},
             {"id":1,"type":"sub","external":true,"forced":true,"hearing-impaired":true}]
            """);
        Assert.Equal(
            [
                new PlayerTrack(1, TrackKind.Audio, Channels: 6),
                new PlayerTrack(1, TrackKind.Subtitle, External: true, Forced: true, HearingImpaired: true),
            ],
            tracks);
        Assert.Equal(
            [new AudioDevice("wasapi/{1}", "Speakers"), new AudioDevice("null", "null")],
            MpvLists.AudioDevices("""[{"name":"auto","description":"Autoselect device"},{"name":"wasapi/{1}","description":"Speakers"},{"name":"null"}]"""));
    }
}
