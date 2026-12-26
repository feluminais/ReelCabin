namespace ReelCabin.Core.Credits;

/// <param name="AtS">When it shows, in seconds.</param>
/// <param name="Position">Where it starts in the file, in bytes from the same point for every keyframe.</param>
public readonly record struct Keyframe(double AtS, long Position);

/// <summary>When a line of any subtitle track shows, in seconds.</summary>
public readonly record struct SubtitleLine(double StartS, double EndS);

/// <param name="Name">Empty when it has none.</param>
public sealed record ChapterMark(double StartS, string Name);

/// <summary>
/// What a video file says about itself without any of its picture or sound being read: its length, where its keyframes
/// are, when its subtitles show and its chapters.
/// </summary>
/// <param name="Keyframes">Of its first video track, in order of time.</param>
/// <param name="Lines">In order of time. Empty when the file doesn't list them.</param>
/// <param name="Chapters">In order of time.</param>
public sealed record VideoIndex(
    double DurationS, IReadOnlyList<Keyframe> Keyframes, IReadOnlyList<SubtitleLine> Lines, IReadOnlyList<ChapterMark> Chapters);
