using System.Globalization;

namespace ReelCabin.Core.Players.BuiltIn;

/// <summary>Reads <see cref="PlayerStats"/> from mpv's properties, which answer as text.</summary>
internal static class MpvStats
{
    public static readonly string[] Properties =
    [
        "current-tracks/video/codec", "video-params/w", "video-params/h", "container-fps", "hwdec-current", "video-params/gamma",
        "frame-drop-count", "decoder-frame-drop-count", "video-bitrate",
        "current-tracks/audio/codec", "audio-params/channel-count", "audio-bitrate",
    ];

    public static PlayerStats Read(IReadOnlyDictionary<string, string?> values)
    {
        string? Text(string property) => values.GetValueOrDefault(property) is { Length: > 0 } text ? text : null;
        double? Number(string property) =>
            double.TryParse(Text(property), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : null;

        return new PlayerStats
        {
            VideoCodec = Text("current-tracks/video/codec"),
            Width = (int?)Number("video-params/w"),
            Height = (int?)Number("video-params/h"),
            FramesPerSecond = Number("container-fps"),
            HardwareDecoder = Text("hwdec-current") is { } decoder && decoder != "no" ? decoder : null,
            Hdr = Text("video-params/gamma") is "pq" or "hlg",
            DroppedFrames = (int)((Number("frame-drop-count") ?? 0) + (Number("decoder-frame-drop-count") ?? 0)),
            VideoBitsPerSecond = (long?)Number("video-bitrate"),
            AudioCodec = Text("current-tracks/audio/codec"),
            AudioChannels = (int?)Number("audio-params/channel-count"),
            AudioBitsPerSecond = (long?)Number("audio-bitrate"),
        };
    }
}
