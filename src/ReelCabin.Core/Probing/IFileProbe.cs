namespace ReelCabin.Core.Probing;

/// <summary>Reads what a video file says about itself.</summary>
public interface IFileProbe
{
    /// <summary>The file's length and tags, or null when the file can't be read (no ffprobe, too slow, not a video).</summary>
    Task<FileProbe?> ProbeAsync(string path, CancellationToken ct);

    /// <summary>The picture held in a stream of the file (<see cref="FileTags.CoverStream"/>), or null when there is none.</summary>
    Task<byte[]?> ReadCoverAsync(string path, int stream, CancellationToken ct);
}

/// <param name="DurationS">Length in seconds. Null when the file doesn't say.</param>
public sealed record FileProbe(double? DurationS, FileTags Tags);
