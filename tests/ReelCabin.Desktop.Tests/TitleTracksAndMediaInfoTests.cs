using ReelCabin.Core.Players;
using ReelCabin.Core.Probing;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Storage;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Tests;

public sealed class TitleTracksAndMediaInfoTests
{
    [Fact]
    public void FfprobeMediaInfoProbe_ParsesVideoAudioSubtitlesAndSidecars()
    {
        const string json = """
            {
              "format": {
                "format_name": "matroska,webm",
                "duration": "6480.5",
                "size": "4598123456",
                "bit_rate": "5676000"
              },
              "streams": [
                {
                  "codec_type": "video",
                  "codec_name": "hevc",
                  "width": 1920,
                  "height": 1080,
                  "avg_frame_rate": "24000/1001",
                  "bit_rate": "5000000",
                  "pix_fmt": "yuv420p10le"
                },
                {
                  "codec_type": "audio",
                  "codec_name": "ac3",
                  "channels": 6,
                  "channel_layout": "5.1(side)",
                  "bit_rate": "640000",
                  "disposition": { "default": 1 },
                  "tags": { "language": "jpn", "title": "Original" }
                },
                {
                  "codec_type": "audio",
                  "codec_name": "aac",
                  "channels": 2,
                  "disposition": { "default": 0 },
                  "tags": { "language": "eng" }
                },
                {
                  "codec_type": "subtitle",
                  "codec_name": "subrip",
                  "disposition": { "default": 0, "forced": 0 },
                  "tags": { "language": "eng" }
                }
              ]
            }
            """;

        var info = FfprobeMediaInfoProbe.Parse(
            @"D:\Movies\Spirited Away.mkv",
            4598123456,
            json,
            [(@"D:\Movies\Spirited Away.uk.ass", ExtraKind.Subtitle)]);

        Assert.True(info.ProbedWithFfprobe);
        Assert.Equal("Matroska (MKV)", info.ContainerFormat);
        Assert.Single(info.VideoTracks);
        Assert.Equal((1920, 1080, "HEVC (H.265)"), (info.VideoTracks[0].Width, info.VideoTracks[0].Height, info.VideoTracks[0].Codec));
        Assert.Equal(["ja", "en"], info.AudioTracks.Select(a => a.Language));
        Assert.Equal(["en", "uk"], info.SubtitleTracks.Select(s => s.Language));
        Assert.True(info.SubtitleTracks[1].IsExternal);

        var vm = new MediaInfoViewModel("Spirited Away", info);
        Assert.Contains(vm.Summary, r => r.Label == "Size" && r.Value.Contains("GB"));
        Assert.Contains(vm.Summary, r => r.Label == "Video" && r.Value.Contains("1920 × 1080"));
        Assert.Equal(2, vm.AudioTracks.Count);
        Assert.Equal(2, vm.SubtitleTracks.Count);
    }

    [Fact]
    public void TitleTracksViewModel_OffersOnlyFileTracks_ExcludesRussian_AndMovesDefaultWithGlobalSettings()
    {
        var info = new MediaFileInfo(
            @"D:\Movies\Film.mkv", "Film.mkv", 1_000_000, "Matroska (MKV)", 6000, 5_000_000,
            [new("H.264", 1920, 1080, 23.976, 4_500_000, "yuv420p")],
            [
                new(0, "en", null, "AC-3", 6, "5.1", 640_000, IsDefault: true, IsExternal: false),
                new(1, "ja", "Original", "AAC", 2, "stereo", 192_000, IsDefault: false, IsExternal: false),
                new(2, "ru", null, "AC-3", 6, "5.1", 384_000, IsDefault: false, IsExternal: false),
            ],
            [
                new(0, "en", null, "SRT", IsDefault: false, IsForced: false, IsExternal: false),
                new(1, "uk", null, "ASS", IsDefault: false, IsForced: false, IsExternal: true, "Film.uk.ass"),
                new(2, "ru", null, "SRT", IsDefault: false, IsForced: false, IsExternal: false),
            ],
            ProbedWithFfprobe: true);

        // Global: English audio, Off subtitles -> those two carry IsGlobalDefault = true.
        var vm1 = new TitleTracksViewModel("Film", info, savedOverride: null, new PlaybackTracks("en", PlaybackTracks.Off));
        Assert.Equal(["en", "ja"], vm1.AudioOptions.Select(o => o.Code));
        Assert.Equal([PlaybackTracks.Off, "en", "uk"], vm1.SubtitleOptions.Select(o => o.Code));
        Assert.Equal("en", vm1.AudioOptions.Single(o => o.IsGlobalDefault).Code);
        Assert.Equal(PlaybackTracks.Off, vm1.SubtitleOptions.Single(o => o.IsGlobalDefault).Code);
        Assert.Null(vm1.ResultToSave()); // untouched -> follows global default

        // Pick Japanese audio & Ukrainian subtitles -> saved as per-title override.
        vm1.SelectedAudio = vm1.AudioOptions.Single(o => o.Code == "ja");
        vm1.SelectedSubtitle = vm1.SubtitleOptions.Single(o => o.Code == "uk");
        Assert.Equal(new PlaybackTracks("ja", "uk"), vm1.ResultToSave());

        // When global Settings change to Japanese audio & Ukrainian subtitles, the "default" tag moves automatically!
        var vm2 = new TitleTracksViewModel("Film", info, savedOverride: null, new PlaybackTracks("ja", "uk"));
        Assert.Equal("ja", vm2.AudioOptions.Single(o => o.IsGlobalDefault).Code);
        Assert.Equal("uk", vm2.SubtitleOptions.Single(o => o.IsGlobalDefault).Code);
    }

    [Fact]
    public void PlaybackTracks_Resolve_AppliesPerTitleOverridesFieldByField()
    {
        var global = new PlaybackTracks("en", PlaybackTracks.Off);
        var title = new PlaybackTracks("ja", null);

        Assert.Equal(new PlaybackTracks("ja", PlaybackTracks.Off), PlaybackTracks.Resolve(title, global));
        Assert.Equal(global, PlaybackTracks.Resolve(null, global));
    }
}
