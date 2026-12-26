using System.Text.Json.Serialization;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Remote;

/// <param name="FileId">The file Play or Resume starts. Null when nothing can be played.</param>
public sealed record NextReply(int? FileId);

/// <param name="Watched">Null only in a body that left it out, which is refused.</param>
/// <param name="At">When a queued mark was made, by the reporting device's clock. Null for a live edit.</param>
public sealed record WatchedRequest(bool? Watched, DateTimeOffset? At = null);

/// <param name="Watched">Null only in a body that left it out, which is refused.</param>
/// <param name="FileIds">The title's files to mark. The server leaves alone any that aren't.</param>
public sealed record TitleWatchedRequest(bool? Watched, IReadOnlyList<int>? FileIds);

/// <summary>What a viewer's app needs to play a file. It carries no path: <see cref="FileName"/> is the name alone.</summary>
/// <param name="DurationS">Null until the file has been played or probed.</param>
/// <param name="Saved">This account's progress. Null when it hasn't played the file.</param>
/// <param name="Missing">The file isn't on disk right now.</param>
/// <param name="SizeBytes">Null when the file isn't on disk, and from a server that doesn't send it.</param>
/// <param name="Version">
/// The file's size and last write time, as <c>"{size:x}-{lastWriteUtcTicks:x}"</c>: the stream sends it as its ETag, so a
/// download can tell whether the bytes it kept are still this file's. Null as <paramref name="SizeBytes"/> is.
/// </param>
/// <param name="CreditsStartS">Where the closing credits start. Left out when that isn't known for certain.</param>
/// <param name="Quality">Null from a server that can't play it at a lower quality.</param>
/// <param name="TitleId">The movie or show it belongs to. Left out by a server that doesn't send it.</param>
public sealed record FileReply(
    int FileId, string FileName, string Title, string? EpisodeLabel, double? DurationS, Progress? Saved, bool Missing,
    long? SizeBytes = null, string? Version = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? CreditsStartS = null,
    QualityOffer? Quality = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? TitleId = null);

/// <summary>Sets a person's own time for where a file's closing credits start.</summary>
public sealed record CreditsRequest(double? StartS);

/// <summary>Sent by name, so a kind keeps its meaning if the list changes.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ExtraKind>))]
public enum ExtraKind
{
    Subtitle,
    Audio,
}

/// <summary>A subtitle or audio file beside a video, which a player can load with it.</summary>
/// <param name="N">Its place in the video's list, which <c>files/{id}/extras/{n}</c> serves.</param>
/// <param name="Name">The file's name alone.</param>
public sealed record ExtraReply(int N, ExtraKind Kind, string Name, long SizeBytes);
