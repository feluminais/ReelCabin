namespace ReelCabin.Addons;

/// <summary>
/// A module that plays a video at a lower quality and makes smaller copies of it. The app decides who may ask, how many
/// may ask at once and when it ends. The module gets the path of a file the app has checked.
/// </summary>
public interface IQualityAddon : IAddon
{
    /// <summary>What a file is and what can be had of it, or null when the module can't work with it. Asked often: it is quick.</summary>
    Task<QualitySource?> InspectAsync(string path, CancellationToken ct);

    /// <summary>Starts playing a file at a lower quality. The caller disposes the playback when its viewer has gone.</summary>
    /// <exception cref="AddonException">The choice was not offered, or the file or this PC does not allow it.</exception>
    Task<IQualityPlayback> OpenAsync(QualityRequest request, CancellationToken ct);

    /// <summary>Starts making a smaller copy of a file. Returns at once. <see cref="ISmallerCopy.State"/> tells how far it is.</summary>
    /// <exception cref="AddonException">The choice was not offered, or the file or this PC does not allow it.</exception>
    Task<ISmallerCopy> CopyAsync(string path, string choice, CancellationToken ct);

    /// <summary>What a connection test sends, over and over. The same bytes each time.</summary>
    ReadOnlyMemory<byte> SpeedTestData { get; }
}

/// <param name="Height">The picture's height in pixels.</param>
/// <param name="BitsPerSecond">The whole file's average.</param>
/// <param name="Choices">Best first. Empty when a lower quality would save nothing.</param>
public sealed record QualitySource(int Height, long BitsPerSecond, IReadOnlyList<QualityChoice> Choices);

/// <param name="Id">Names the choice in a request, such as "720p". Letters and digits.</param>
/// <param name="Height">At most this many pixels high.</param>
/// <param name="BitsPerSecond">About what it takes, picture and sound.</param>
public sealed record QualityChoice(string Id, int Height, long BitsPerSecond);

/// <param name="Path">The video.</param>
/// <param name="Choice">One of its <see cref="QualityChoice.Id"/>s.</param>
/// <param name="StartS">Where the viewer starts, in seconds, so that part is ready first.</param>
/// <param name="AudioTrack">Counted from 0 among the file's audio tracks. Null for the file's own choice.</param>
public sealed record QualityRequest(string Path, string Choice, double StartS, int? AudioTrack);

/// <summary>
/// A file being played at a lower quality, as an HLS playlist over the whole length and the numbered parts it names.
/// The playlist names nothing but <c>init.mp4</c> and <c>0.m4s</c>, <c>1.m4s</c> and so on. The app hands out the parts
/// by number, so a name never reaches the module.
/// </summary>
public interface IQualityPlayback : IAsyncDisposable
{
    string Playlist { get; }

    /// <summary>The subtitles inside the file. They are never drawn into the picture.</summary>
    IReadOnlyList<QualitySubtitle> Subtitles { get; }

    /// <summary><c>init.mp4</c>: what a player reads before any part.</summary>
    Task<ReadOnlyMemory<byte>> InitAsync(CancellationToken ct);

    /// <summary>
    /// One part, or null when the playlist has no such number. Any number can be asked for at any time, also long after
    /// the one before: a viewer seeks, pauses for an hour, or closes the PC's lid.
    /// </summary>
    Task<ReadOnlyMemory<byte>?> PartAsync(int number, CancellationToken ct);

    /// <summary>One of <see cref="Subtitles"/> as a file of its format, or null when there is no such number.</summary>
    Task<ReadOnlyMemory<byte>?> SubtitleAsync(int number, CancellationToken ct);

    /// <summary>
    /// The viewer has been quiet for a while. The module lets go of what costs the PC something, and
    /// <see cref="PartAsync"/> still works afterwards.
    /// </summary>
    void Rest();
}

/// <param name="Format">A file extension without the dot: "ass", "srt", "sup" or "mks".</param>
/// <param name="Language">As the file gives it, such as "eng".</param>
/// <param name="Title">The track's name in the file.</param>
/// <param name="Default">The file marks it to be shown.</param>
/// <param name="Forced">It covers only foreign speech and signs.</param>
public sealed record QualitySubtitle(string Format, string? Language, string? Title, bool Default, bool Forced);

public enum SmallerCopyState
{
    Working,
    Ready,
    Failed,
}

/// <summary>A smaller copy of a file: made first, then read. Disposing it stops the work and deletes the copy.</summary>
public interface ISmallerCopy : IAsyncDisposable
{
    SmallerCopyState State { get; }

    /// <summary>How much is done, from 0 to 1.</summary>
    double Done { get; }

    /// <summary>The copy's file extension without the dot, such as "mkv".</summary>
    string Extension { get; }

    /// <summary>In bytes. 0 until <see cref="State"/> is <see cref="SmallerCopyState.Ready"/>.</summary>
    long Length { get; }

    /// <summary>Reads from a copy that is ready. Several readers can be at different places. 0 at the end.</summary>
    ValueTask<int> ReadAsync(long offset, Memory<byte> buffer, CancellationToken ct);
}
