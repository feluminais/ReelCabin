namespace ReelCabin.Core.Probing;

public sealed record MediaVideoTrack(
    string? Codec,
    int? Width,
    int? Height,
    double? FrameRate,
    long? BitRate,
    string? PixelFormat);

public sealed record MediaAudioTrack(
    int Index,
    string? Language,
    string? Title,
    string? Codec,
    int? Channels,
    string? ChannelLayout,
    long? BitRate,
    bool IsDefault,
    bool IsExternal,
    string? FileName = null);

public sealed record MediaSubtitleTrack(
    int Index,
    string? Language,
    string? Title,
    string? Codec,
    bool IsDefault,
    bool IsForced,
    bool IsExternal,
    string? FileName = null);

public sealed record MediaFileInfo(
    string FilePath,
    string FileName,
    long SizeBytes,
    string? ContainerFormat,
    double? DurationSeconds,
    long? BitRate,
    IReadOnlyList<MediaVideoTrack> VideoTracks,
    IReadOnlyList<MediaAudioTrack> AudioTracks,
    IReadOnlyList<MediaSubtitleTrack> SubtitleTracks,
    bool ProbedWithFfprobe);

/// <summary>Reads media container, video, audio and subtitle details for a file on disk.</summary>
public interface IMediaInfoProbe
{
    Task<MediaFileInfo?> ProbeAsync(string path, CancellationToken ct);
}
