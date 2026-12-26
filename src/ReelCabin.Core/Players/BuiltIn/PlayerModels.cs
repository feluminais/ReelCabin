namespace ReelCabin.Core.Players.BuiltIn;

public enum TrackKind { Video, Audio, Subtitle }

/// <summary>How the picture fills the window: whole with bars, cropped to fill it, or stretched to fill it.</summary>
public enum VideoFit { Fit, Crop, Stretch }

/// <summary>A track of the open file.</summary>
/// <param name="Id">The player's number for it within its <paramref name="Kind"/>.</param>
/// <param name="Kind">What it holds.</param>
/// <param name="Language">Its language code, as the file has it.</param>
/// <param name="Title">Its own name, such as "Commentary".</param>
/// <param name="Codec">FFmpeg's name for its codec.</param>
/// <param name="Selected">It plays now.</param>
/// <param name="Channels">Audio channels, when known.</param>
/// <param name="External">It comes from a file beside the video, or one the viewer added.</param>
/// <param name="Forced">Subtitles for signs and foreign speech only.</param>
/// <param name="HearingImpaired">Subtitles that also describe sounds.</param>
public sealed record PlayerTrack(
    int Id,
    TrackKind Kind,
    string? Language = null,
    string? Title = null,
    string? Codec = null,
    bool Selected = false,
    int? Channels = null,
    bool External = false,
    bool Forced = false,
    bool HearingImpaired = false);

/// <summary>A chapter marker. <paramref name="Title"/> is null when the file has none, or only the time as a title.</summary>
public sealed record PlayerChapter(string? Title, double TimeS);

/// <summary>
/// What the player is doing, without the position, which moves with every frame and is read from
/// <see cref="BuiltInPlayer.Position"/>.
/// </summary>
public sealed record PlayerState
{
    /// <summary>The file is open: its length and tracks are known, and it can be played, paused and moved.</summary>
    public bool Open { get; init; }

    public bool Playing { get; init; }

    /// <summary>It wants to play and waits for data, or for the file to open.</summary>
    public bool Buffering { get; init; }

    /// <summary>It reached the end and holds the last picture.</summary>
    public bool Ended { get; init; }

    /// <summary>The file couldn't be opened or played at all. Nothing more happens in this player.</summary>
    public bool Failed { get; init; }

    /// <summary>The player got as far as opening the file. When it <see cref="Failed"/> without this, the fault isn't the file's.</summary>
    public bool Tried { get; init; }

    public TimeSpan Duration { get; init; }

    public IReadOnlyList<PlayerTrack> Tracks { get; init; } = [];

    public IReadOnlyList<PlayerChapter> Chapters { get; init; } = [];

    /// <summary>The film's shape, width over height, as it should show. Null until the first picture is decoded.</summary>
    public double? Shape { get; init; }
}

/// <summary>
/// How the film plays: what a viewer sets while watching. The next film starts with the same values.
/// </summary>
public sealed record PlayerTuning
{
    public const double MinSpeed = 0.25;
    public const double MaxSpeed = 4;
    public const double MinSubtitleScale = 0.5;
    public const double MaxSubtitleScale = 2;
    public const int MaxSubtitlePosition = 100;
    public const int NormalVolume = 100;
    public const int MaxVolume = 200;
    public const double MaxZoom = 4;

    /// <summary>1 is normal. The pitch stays.</summary>
    public double Speed { get; init; } = 1;

    public VideoFit Fit { get; init; }

    /// <summary>How many times larger the picture is than <see cref="Fit"/> makes it. No effect when stretched.</summary>
    public double Zoom { get; init; } = 1;

    /// <summary>Seconds the sound plays later than the picture. Negative is earlier.</summary>
    public double AudioDelayS { get; init; }

    /// <summary>Seconds subtitles show later. Negative is earlier.</summary>
    public double SubtitleDelayS { get; init; }

    public double SubtitleScale { get; init; } = 1;

    /// <summary>Where subtitles sit: 100 is their own place at the bottom, 0 the top.</summary>
    public int SubtitlePosition { get; init; } = MaxSubtitlePosition;

    /// <summary>In percent. Above 100 is a boost.</summary>
    public int Volume { get; init; } = NormalVolume;

    public bool Muted { get; init; }

    /// <summary>Quiet speech is raised and loud action held down.</summary>
    public bool ReduceLoudSounds { get; init; }

    /// <summary>The sound device's id, from <see cref="BuiltInPlayer.AudioDevicesAsync"/>. Null follows Windows.</summary>
    public string? AudioDevice { get; init; }

    /// <summary>The same values, kept within what the player takes. Delays are rounded to 0.01 s, so steps of 0.1 come back to 0.</summary>
    internal PlayerTuning Kept() => this with
    {
        Speed = Within(Speed, MinSpeed, MaxSpeed, 1),
        Zoom = Within(Zoom, 1, MaxZoom, 1),
        AudioDelayS = Delay(AudioDelayS),
        SubtitleDelayS = Delay(SubtitleDelayS),
        SubtitleScale = Within(SubtitleScale, MinSubtitleScale, MaxSubtitleScale, 1),
        SubtitlePosition = Math.Clamp(SubtitlePosition, 0, MaxSubtitlePosition),
        Volume = Math.Clamp(Volume, 0, MaxVolume),
    };

    private static double Within(double value, double least, double most, double otherwise) =>
        double.IsFinite(value) ? Math.Clamp(value, least, most) : otherwise;

    // Adding 0 turns a rounded -0 into 0, which is what "no delay" compares with.
    private static double Delay(double seconds) => double.IsFinite(seconds) ? Math.Round(seconds, 2) + 0 : 0;
}

/// <summary>A sound device: the id to give back in <see cref="PlayerTuning.AudioDevice"/>, and its name in Windows.</summary>
public sealed record AudioDevice(string Id, string Name);

/// <summary>What an information panel shows. Null is unknown, or not there (a film without sound).</summary>
public sealed record PlayerStats
{
    public string? VideoCodec { get; init; }

    public int? Width { get; init; }

    public int? Height { get; init; }

    public double? FramesPerSecond { get; init; }

    /// <summary>The graphics card's decoder, such as "d3d11va". Null when the processor decodes.</summary>
    public string? HardwareDecoder { get; init; }

    /// <summary>The film is HDR and shown in SDR.</summary>
    public bool Hdr { get; init; }

    /// <summary>Frames that came too late to show, and frames the decoder skipped to catch up.</summary>
    public int DroppedFrames { get; init; }

    public long? VideoBitsPerSecond { get; init; }

    public string? AudioCodec { get; init; }

    public int? AudioChannels { get; init; }

    public long? AudioBitsPerSecond { get; init; }
}
