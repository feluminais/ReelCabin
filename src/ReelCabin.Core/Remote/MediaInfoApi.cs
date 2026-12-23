using ReelCabin.Core.Probing;

namespace ReelCabin.Core.Remote;

/// <summary>What is in a file (<see cref="MediaFileInfo"/>) without where it is: the path holds the owner's folders.</summary>
/// <param name="ProbedWithFfprobe">False when the PC has no ffprobe: then only the size, format and side files are known.</param>
public sealed record MediaInfoReply(
    string FileName,
    long SizeBytes,
    string? ContainerFormat,
    double? DurationSeconds,
    long? BitRate,
    IReadOnlyList<MediaVideoTrack> VideoTracks,
    IReadOnlyList<MediaAudioTrack> AudioTracks,
    IReadOnlyList<MediaSubtitleTrack> SubtitleTracks,
    bool ProbedWithFfprobe)
{
    public static MediaInfoReply Of(MediaFileInfo info) => new(
        info.FileName, info.SizeBytes, info.ContainerFormat, info.DurationSeconds, info.BitRate,
        info.VideoTracks, info.AudioTracks, info.SubtitleTracks, info.ProbedWithFfprobe);
}
