using System.Text;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Probing;

namespace ReelCabin.Core.Tests.Probing;

public class FfprobeFileProbeTests
{
    // Trimmed from `ffprobe -v quiet -print_format json -show_format -show_streams` on an MP4.
    private const string FormatDurationJson = """
        {
          "streams": [
            { "index": 0, "codec_type": "video", "codec_name": "h264", "width": 1920, "height": 1080, "duration": "5400.040000" },
            { "index": 1, "codec_type": "audio", "codec_name": "aac" }
          ],
          "format": { "filename": "movie.mp4", "nb_streams": 2, "format_name": "mov,mp4,m4a,3gp,3g2,mj2", "duration": "5400.064000", "size": "4123456789" }
        }
        """;

    // Matroska files often carry no format duration. The stream tags have it.
    private const string StreamTagJson = """
        {
          "streams": [
            { "index": 0, "codec_type": "video", "codec_name": "hevc", "tags": { "DURATION": "01:30:15.123456789", "NUMBER_OF_FRAMES": "129780" } },
            { "index": 1, "codec_type": "audio", "codec_name": "ac3", "tags": { "language": "eng", "DURATION": "01:30:14.000000000" } }
          ],
          "format": { "filename": "movie.mkv", "nb_streams": 2, "format_name": "matroska,webm", "size": "9876543210" }
        }
        """;

    // An MKV as mkvmerge writes one with Matroska's cover names: the landscape and small covers come first.
    private const string MkvTagsJson = """
        {
          "streams": [
            { "index": 0, "codec_type": "video", "codec_name": "h264", "disposition": { "attached_pic": 0 } },
            { "index": 1, "codec_type": "audio", "codec_name": "aac", "disposition": { "attached_pic": 0 } },
            { "index": 2, "codec_type": "attachment", "codec_name": "ttf", "tags": { "filename": "font.ttf", "mimetype": "font/ttf" } },
            { "index": 3, "codec_type": "video", "codec_name": "mjpeg", "disposition": { "attached_pic": 1 }, "tags": { "filename": "cover_land.jpg", "mimetype": "image/jpeg" } },
            { "index": 4, "codec_type": "video", "codec_name": "mjpeg", "disposition": { "attached_pic": 1 }, "tags": { "filename": "small_cover.jpg", "mimetype": "image/jpeg" } },
            { "index": 5, "codec_type": "video", "codec_name": "png", "disposition": { "attached_pic": 1 }, "tags": { "filename": "cover.png", "mimetype": "image/png" } }
          ],
          "format": { "duration": "6000.5", "tags": { "title": "  The Matrix  ", "IMDB": "tt0133093", "TMDB": "movie/603", "DATE_RELEASED": "1999-03-31" } }
        }
        """;

    // An MP4 tagged the way iTunes tags a TV episode.
    private const string Mp4EpisodeJson = """
        {
          "streams": [
            { "index": 0, "codec_type": "video", "codec_name": "h264", "disposition": { "attached_pic": 0 } },
            { "index": 1, "codec_type": "video", "codec_name": "mjpeg", "disposition": { "attached_pic": 1 } }
          ],
          "format": { "duration": "1320", "tags": { "title": "Pilot", "show": "Mystery", "season_number": "1", "episode_sort": "2", "date": "2001-09-04T07:00:00Z" } }
        }
        """;

    [Fact]
    public void Ffprobe_ParsesFormatDuration()
    {
        Assert.Equal(5400.064, FfprobeFileProbe.ParseDuration(FormatDurationJson)!.Value, 6);
    }

    [Fact]
    public void Ffprobe_FallsBackToStreamTagDuration()
    {
        Assert.Equal(90 * 60 + 15.123456789, FfprobeFileProbe.ParseDuration(StreamTagJson)!.Value, 6);
    }

    [Fact]
    public void Ffprobe_FallsBackToDurationEngTag()
    {
        const string json = """{ "streams": [ { "tags": { "DURATION-eng": "00:22:30.500000000" } } ], "format": { "duration": "N/A" } }""";
        Assert.Equal(22 * 60 + 30.5, FfprobeFileProbe.ParseDuration(json)!.Value, 6);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{ "format": { "duration": "0.000000" } }""")]
    [InlineData("""{ "format": { "duration": "N/A" }, "streams": [ { "tags": { "DURATION": "garbage" } } ] }""")]
    public void Ffprobe_NoUsableDuration_IsNull(string json)
    {
        Assert.Null(FfprobeFileProbe.ParseDuration(json));
    }

    [Fact]
    public void Tags_FromAnMkv_ReadTheTitleIdsYearAndThePortraitCover()
    {
        var tags = FfprobeFileProbe.ParseTags(MkvTagsJson);

        Assert.Equal(
            new FileTags(Title: "The Matrix", Year: 1999, ImdbId: "tt0133093", TmdbId: 603, TmdbKind: TitleKind.Movie, CoverStream: 5),
            tags);
    }

    [Fact]
    public void Tags_FromAnItunesEpisode_ReadTheShowSeasonAndEpisode()
    {
        var tags = FfprobeFileProbe.ParseTags(Mp4EpisodeJson);

        Assert.Equal(new FileTags(Title: "Pilot", Year: 2001, Show: "Mystery", Season: 1, Episode: 2, CoverStream: 1), tags);
    }

    [Theory]
    [InlineData("tv/1399", 1399, TitleKind.Show)]
    [InlineData("movie/603", 603, TitleKind.Movie)]
    [InlineData("603", 603, null)]
    [InlineData("TV/1399", 1399, TitleKind.Show)]
    public void Tags_TmdbId_ReadsTheKindWhenTheTagSaysIt(string value, int id, TitleKind? kind)
    {
        var tags = FfprobeFileProbe.ParseTags($$"""{ "format": { "tags": { "TMDB": "{{value}}" } } }""");

        Assert.Equal((id, kind), (tags.TmdbId, tags.TmdbKind));
    }

    [Theory]
    [InlineData("IMDB", "https://www.imdb.com/title/tt0133093/", "tt0133093")]
    [InlineData("imdb_id", "tt0944947", "tt0944947")]
    [InlineData("IMDB", "0133093", null)]
    [InlineData("IMDB", "tt12", null)]
    public void Tags_ImdbId_IsTheTtNumberInTheTag(string key, string value, string? expected)
    {
        var tags = FfprobeFileProbe.ParseTags($$"""{ "format": { "tags": { "{{key}}": "{{value}}" } } }""");

        Assert.Equal(expected, tags.ImdbId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{ "format": { "tags": { "title": "   ", "TMDB": "movie/abc", "season_number": "0", "episode_sort": "x", "date": "N/A" } } }""")]
    public void Tags_NothingUsable_IsNone(string json)
    {
        Assert.Equal(FileTags.None, FfprobeFileProbe.ParseTags(json));
    }

    [Fact]
    public void Tags_AnAttachedPictureFfprobeCannotShow_IsNoCover()
    {
        const string json = """{ "streams": [ { "index": 1, "codec_type": "video", "codec_name": "tiff", "disposition": { "attached_pic": 1 } } ] }""";

        Assert.Null(FfprobeFileProbe.ParseTags(json).CoverStream);
    }

    [Fact]
    public void HexDump_GivesBackTheBytes()
    {
        // ffprobe's -show_data layout: offset, 16 bytes in pairs, padding, then the bytes as text.
        var dump = "\n00000000: ffd8 ffe0 0010 4a46 4946 0001 0200 0001  ......JFIF......\n"
                   + "00000010: 0102 03" + new string(' ', 34) + "...\n";

        Assert.Equal(
            Convert.FromHexString("ffd8ffe000104a464946000102000001010203"),
            FfprobeFileProbe.ParseHexDump(dump));
    }

    [Theory]
    [InlineData("")]
    [InlineData("\n00000000: zz12 3456                                 ...\n")]
    public void HexDump_Unreadable_IsNull(string dump)
    {
        Assert.Null(FfprobeFileProbe.ParseHexDump(dump));
    }

    [Fact]
    public async Task Ffprobe_Missing_ReturnsNullAndLogsOnce()
    {
        var hub = new ActivityHub();
        var missing = Path.Combine(Path.GetTempPath(), "reelcabin-no-such-dir", "ffprobe.exe");
        var probe = new FfprobeFileProbe(() => missing, hub);

        Assert.Null(await probe.ProbeAsync("a.mkv", CancellationToken.None));
        Assert.Null(await probe.ProbeAsync("b.mkv", CancellationToken.None));
        Assert.Null(await probe.ReadCoverAsync("b.mkv", 1, CancellationToken.None));

        var entry = Assert.Single(hub.Recent);
        Assert.Equal("Durations unavailable: ffprobe not found", entry.Message);
    }

    [Theory]
    [InlineData("cover.mkv", "Heat (1995)", 949, 1)]
    [InlineData("cover.mp4", "Pilot", null, 1)]
    public async Task RealFfprobe_ReadsTheTagsAndTheCover(string name, string title, int? tmdbId, int coverStream)
    {
        var probe = new FfprobeFileProbe(() => Ffprobe(), new ActivityHub());
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Media", name);
        var ct = TestContext.Current.CancellationToken;

        var read = await probe.ProbeAsync(path, ct);
        if (read is null) Assert.Skip("No ffprobe on this PC.");

        Assert.Equal(1.0, read.DurationS!.Value, 1);
        Assert.Equal((title, tmdbId, coverStream), (read.Tags.Title, read.Tags.TmdbId, read.Tags.CoverStream));
        var cover = await probe.ReadCoverAsync(path, coverStream, ct);
        Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Media", "cover.jpg"), ct), cover);
    }

    [Fact]
    public async Task RealFfprobe_AStreamThatIsNoPicture_GivesNoCover()
    {
        var probe = new FfprobeFileProbe(() => Ffprobe(), new ActivityHub());
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Media", "cover.mp4");
        var ct = TestContext.Current.CancellationToken;
        if (await probe.ProbeAsync(path, ct) is null) Assert.Skip("No ffprobe on this PC.");

        Assert.Null(await probe.ReadCoverAsync(path, 7, ct));
    }

    // The test runner has a UTF-8 console, where any process is read as UTF-8, so the setting is checked as well.
    [Fact]
    public void Ffprobe_IsReadAsUtf8() =>
        Assert.Equal(Encoding.UTF8, FfprobeCommand.StartInfo(null, []).StandardOutputEncoding);

    [Fact]
    public async Task RealFfprobe_ReadsCyrillicNames()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Media", "cyrillic.mkv");
        var ct = TestContext.Current.CancellationToken;

        var read = await new FfprobeFileProbe(() => Ffprobe(), new ActivityHub()).ProbeAsync(path, ct);
        if (read is null) Assert.Skip("No ffprobe on this PC.");
        var info = await new FfprobeMediaInfoProbe(() => Ffprobe()).ProbeAsync(path, ct);

        Assert.Equal("Клаус", read.Tags.Title);
        Assert.Equal("Дубляж Netflix", Assert.Single(info!.AudioTracks).Title);
    }

    // The build the app ships when this checkout has made one, else the one on PATH.
    private static string Ffprobe()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var bundled = Path.Combine(dir.FullName, "artifacts", "ffprobe", "ffprobe.exe");
            if (File.Exists(bundled)) return bundled;
        }

        return "ffprobe";
    }
}
