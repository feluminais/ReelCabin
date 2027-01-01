using System.Globalization;

namespace ReelCabin.Core.Players.BuiltIn;

/// <summary>
/// What the built-in player tells libmpv, as names and values. The phone's player does the same in MpvPlayer.kt, and
/// tests/fixtures/player/player-spec.json holds both to it.
/// </summary>
internal static class MpvOptions
{
    /// <summary>Whether a file may make libmpv open the others it names. One that is open keeps what it was opened with.</summary>
    public const string FollowsReferences = "access-references";

    /// <summary>The label of the sound filter behind <see cref="PlayerTuning.ReduceLoudSounds"/>, by which it is taken out again.</summary>
    private const string LoudnessLabel = "@loudness";

    // Speech is about 20 dB under an explosion. What is over -26 dB is squeezed four times and everything is raised by 8 dB,
    // which brings speech up. The limiter keeps a sudden bang from clipping. Neither looks ahead, so it goes in and out while
    // the film plays.
    private const string LoudnessFilter = "lavfi=[acompressor=threshold=0.05:ratio=4:attack=20:release=300:makeup=2.5,alimiter=limit=0.95]";

    /// <summary>Set before the player starts, for a film as for previews.</summary>
    private static readonly Dictionary<string, string> Base = new(StringComparer.Ordinal)
    {
        // No config files, scripts, key bindings or terminal: everything mpv does is set here.
        ["config"] = "no",
        ["terminal"] = "no",
        ["load-scripts"] = "no",
        ["osc"] = "no",
        ["input-default-bindings"] = "no",
        ["media-controls"] = "no",
        ["msg-level"] = "all=warn",
        // Without it a file that fails to open spends seconds trying to start yt-dlp.
        ["ytdl"] = "no",
        ["vo"] = "libmpv",
        ["idle"] = "yes",
        ["force-window"] = "no",
    };

    public static Dictionary<string, string> ForFilm(PlaybackTracks tracks, bool paused, PlayerTuning tuning)
    {
        var options = new Dictionary<string, string>(Base, StringComparer.Ordinal)
        {
            ["hwdec"] = "auto-safe",
            // Subtitle files named after the film, as the mpv the app starts by itself finds them.
            ["sub-auto"] = "exact",
            // Holds the last picture at the end, so the end is a state the interface can show and offer the next episode from.
            ["keep-open"] = "yes",
            ["volume-max"] = Whole(PlayerTuning.MaxVolume),
            // The name in Windows' volume mixer.
            ["audio-client-name"] = "ReelCabin",
            // A PC without a sound device still shows the film.
            ["audio-fallback-to-null"] = "yes",
            // Half a minute of a film on this PC is read ahead, so a hard drive that downloads use as well may leave the film
            // waiting for that long. A 4K film stops at mpv's own limit of 150 MiB, a little earlier.
            ["demuxer-readahead-secs"] = "30",
            // For a file on a drive this is off by default. A seek while mpv still reads a track that was just picked then loses
            // its first full picture and ends up at the next one, seconds later.
            ["demuxer-seekable-cache"] = "yes",
            ["pause"] = paused ? "yes" : "no",
        };
        foreach (var (name, value) in TracksToPrefer(tracks)) options[name] = value;
        foreach (var (name, value) in Tuned(tuning, coveredBottom: 0)) options[name] = value;
        if (tuning.ReduceLoudSounds) options["af"] = $"{LoudnessLabel}:{LoudnessFilter}";
        return options;
    }

    /// <summary>For seek bar pictures: one small picture at a time, no sound, no subtitles, and as little work as it takes.</summary>
    public static Dictionary<string, string> ForPreviews() => new(Base, StringComparer.Ordinal)
    {
        ["pause"] = "yes",
        ["keep-open"] = "yes",
        ["aid"] = "no",
        ["sid"] = "no",
        ["sub-auto"] = "no",
        ["audio-file-auto"] = "no",
        [FollowsReferences] = "no",
        // The graphics card's decoder is the film's. One picture from the processor doesn't disturb it.
        ["hwdec"] = "no",
        ["hr-seek"] = "no",
        ["vd-lavc-threads"] = "2",
        ["vd-lavc-fast"] = "yes",
        ["vd-lavc-skiploopfilter"] = "all",
        ["vd-lavc-skipframe"] = "nokey",
        ["sws-scaler"] = "fast-bilinear",
        ["cache"] = "no",
        ["demuxer-readahead-secs"] = "0",
        ["demuxer-max-bytes"] = "16MiB",
        ["demuxer-max-back-bytes"] = "0",
    };

    /// <summary>The tracks mpv picks when the file opens. The same rules as in the mpv the app starts by itself.</summary>
    public static Dictionary<string, string> TracksToPrefer(PlaybackTracks tracks) => new(StringComparer.Ordinal)
    {
        ["aid"] = "auto",
        ["alang"] = tracks.AudioCode ?? "",
        ["sid"] = tracks.Subtitles == PlaybackTracks.Off ? "no" : "auto",
        ["slang"] = tracks.SubtitleCode ?? "",
        ["subs-fallback"] = tracks.Subtitles == PlaybackTracks.On || tracks.SubtitleCode is not null ? "yes" : "default",
    };

    /// <summary>The properties behind a tuning, but the sound filter, which is a command.</summary>
    /// <param name="tuning">What the viewer set.</param>
    /// <param name="coveredBottom">The part of the picture's height that controls cover at the bottom, 0 to 1.</param>
    /// <param name="nudge">A room's correction of the speed.</param>
    public static Dictionary<string, string> Tuned(PlayerTuning tuning, double coveredBottom, double nudge = 1) => new(StringComparer.Ordinal)
    {
        ["speed"] = Decimals(tuning.Speed * nudge, "0.####"),
        ["keepaspect"] = tuning.Fit == VideoFit.Stretch ? "no" : "yes",
        ["panscan"] = tuning.Fit == VideoFit.Crop ? "1.0" : "0.0",
        ["video-zoom"] = Decimals(Math.Log2(tuning.Zoom), "0.####"),
        ["audio-delay"] = Decimals(tuning.AudioDelayS, "0.00"),
        ["sub-delay"] = Decimals(tuning.SubtitleDelayS, "0.00"),
        ["sub-scale"] = Decimals(tuning.SubtitleScale, "0.00"),
        ["sub-pos"] = Whole(SubtitlePosition(tuning.SubtitlePosition, coveredBottom)),
        ["volume"] = Whole(tuning.Volume),
        ["mute"] = tuning.Muted ? "yes" : "no",
        ["audio-device"] = tuning.AudioDevice ?? "auto",
    };

    /// <summary>The command that puts the sound filter in or takes it out.</summary>
    public static string[] LoudSounds(bool reduced) =>
        reduced ? ["af", "add", $"{LoudnessLabel}:{LoudnessFilter}"] : ["af", "remove", LoudnessLabel];

    /// <summary>
    /// mpv's sub-pos that keeps subtitles above controls covering the bottom of the picture. It moves styled and picture
    /// subtitles too, where a larger margin moves plain text alone.
    /// </summary>
    public static int SubtitlePosition(int chosen, double coveredBottom) =>
        Math.Clamp(chosen - (int)Math.Ceiling(Math.Clamp(coveredBottom, 0, 1) * 100), 0, PlayerTuning.MaxSubtitlePosition);

    /// <summary>
    /// The command that opens a file. What comes over HTTP is a server's word for a film: it can't make the player open
    /// other files or addresses. An HLS playlist has to, and is told by its name. The subtitles added to it later must not,
    /// so <see cref="FollowsReferences"/> is set to no once it is open. What has played of a file on a drive isn't kept in
    /// memory: reading it again is as fast. It is read in large pieces, because a busy hard drive spends its time moving
    /// between them.
    /// </summary>
    public static string[] Open(string file, double startS)
    {
        var options = new List<string>();
        if (startS > 0) options.Add($"start={Seconds(startS)}");
        if (!IsStream(file))
        {
            options.Add("demuxer-max-back-bytes=0");
            options.Add("stream-buffer-size=4MiB");
        }
        else
        {
            var isPlaylist = new Uri(file).AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase);
            options.Add($"{FollowsReferences}={(isPlaylist ? "yes" : "no")}");
        }

        return ["loadfile", file, "replace", "-1", string.Join(',', options)];
    }

    /// <summary>Whether the file comes over HTTP.</summary>
    public static bool IsStream(string file) =>
        Uri.TryCreate(file, UriKind.Absolute, out var address) && (address.Scheme == Uri.UriSchemeHttp || address.Scheme == Uri.UriSchemeHttps);

    /// <summary>A place in the film, never before its start.</summary>
    public static string Seconds(double seconds) => Decimals(Math.Max(0, seconds), "0.000");

    private static string Decimals(double value, string format) => value.ToString(format, CultureInfo.InvariantCulture);

    private static string Whole(int value) => value.ToString(CultureInfo.InvariantCulture);
}
