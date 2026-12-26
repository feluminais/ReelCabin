using System.Text.Json;
using System.Text.RegularExpressions;

namespace ReelCabin.Core.Players.BuiltIn;

/// <summary>
/// Reads mpv's lists, which arrive as JSON text. The phone's player reads the same ones (tracksOf and chaptersOf in
/// MpvPlayer.kt), and tests/fixtures/player holds both to the same answers.
/// </summary>
internal static partial class MpvLists
{
    /// <summary>mpv's <c>track-list</c>. What isn't a track list has no tracks.</summary>
    public static IReadOnlyList<PlayerTrack> Tracks(string? json) => Read(json, entry =>
    {
        var id = entry.GetProperty("id").GetInt32();
        TrackKind? kind = entry.GetProperty("type").GetString() switch
        {
            "video" => TrackKind.Video,
            "audio" => TrackKind.Audio,
            "sub" => TrackKind.Subtitle,
            _ => null,
        };
        if (kind is not { } known) return null;

        return new PlayerTrack(
            id,
            known,
            Text(entry, "lang"),
            Text(entry, "title"),
            Text(entry, "codec"),
            Flag(entry, "selected"),
            (int?)Number(entry, "demux-channel-count"),
            Flag(entry, "external"),
            Flag(entry, "forced"),
            Flag(entry, "hearing-impaired"));
    });

    /// <summary>
    /// mpv's <c>chapter-list</c>, by start time. A title that is only a time ("00:07:12.015", which muxers write for
    /// unnamed chapters) counts as none, and so does "(unnamed)", which mpv itself gives a chapter of an .mkv without one.
    /// </summary>
    public static IReadOnlyList<PlayerChapter> Chapters(string? json)
    {
        var chapters = Read(json, entry =>
        {
            var time = Number(entry, "time") ?? 0;
            var title = Text(entry, "title")?.Trim();
            return time < 0 ? null : new PlayerChapter(title is null or "" or "(unnamed)" || TimeOnly().IsMatch(title) ? null : title, time);
        });
        return [.. chapters.OrderBy(chapter => chapter.TimeS)];
    }

    /// <summary>mpv's <c>audio-device-list</c>, without "auto", which is no device.</summary>
    public static IReadOnlyList<AudioDevice> AudioDevices(string? json) => Read(json, entry =>
        Text(entry, "name") is { Length: > 0 } name && name != "auto" ? new AudioDevice(name, Text(entry, "description") ?? name) : null);

    /// <summary>The audio and subtitle tracks playing, or null when there are no tracks, so none can be known.</summary>
    public static PickedTracks? Picked(IReadOnlyList<PlayerTrack> tracks)
    {
        if (tracks.Count == 0) return null;
        int? Playing(TrackKind kind) => tracks.FirstOrDefault(t => t.Kind == kind && t.Selected)?.Id;
        return new PickedTracks(Playing(TrackKind.Audio), Playing(TrackKind.Subtitle));
    }

    // One entry that can't be read spoils the list, as it does on the phone.
    private static IReadOnlyList<T> Read<T>(string? json, Func<JsonElement, T?> read) where T : class
    {
        if (string.IsNullOrEmpty(json)) return [];
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array) return [];
            return [.. document.RootElement.EnumerateArray().Select(read).OfType<T>()];
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            return [];
        }
    }

    private static string? Text(JsonElement entry, string name) =>
        entry.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value.GetString() : null;

    private static double? Number(JsonElement entry, string name) =>
        entry.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value.GetDouble() : null;

    private static bool Flag(JsonElement entry, string name) => entry.TryGetProperty(name, out var value) && value.GetBoolean();

    [GeneratedRegex(@"^[0-9]{1,2}(:[0-9]{2}){1,2}([.,][0-9]+)?$", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex TimeOnly();
}

/// <summary>The tracks playing. A null <paramref name="Subtitle"/> is subtitles turned off.</summary>
internal sealed record PickedTracks(int? Audio, int? Subtitle);
