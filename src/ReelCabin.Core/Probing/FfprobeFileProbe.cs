using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;

namespace ReelCabin.Core.Probing;

/// <summary>Reads lengths, tags and cover pictures by running ffprobe. Without ffprobe every call returns null.</summary>
/// <param name="ffprobePath">Configured ffprobe location. Null or blank looks "ffprobe" up on PATH.</param>
public sealed partial class FfprobeFileProbe(Func<string?> ffprobePath, ActivityHub hub) : IFileProbe
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    /// <summary>A larger cover is left alone: a poster is far smaller, and its text dump would take memory for nothing.</summary>
    public const int MaxCoverBytes = 8 * 1024 * 1024;

    private const string MissingMessage = "Durations unavailable: ffprobe not found";

    // A file with dozens of tracks gives tens of kilobytes. More than this is not ffprobe's answer about a video.
    private const int MaxProbeChars = 4 * 1024 * 1024;

    // ffprobe's dump spends 68 characters on every 16 bytes.
    private const int MaxCoverChars = (MaxCoverBytes / 16 * 68) + 4096;

    // The pictures a poster can be made from. Other attached pictures (TIFF, say) are left out.
    private static readonly HashSet<string> PictureCodecs = new(StringComparer.OrdinalIgnoreCase) { "mjpeg", "png", "webp", "bmp", "gif" };

    private int _missingLogged;

    public async Task<FileProbe?> ProbeAsync(string path, CancellationToken ct)
    {
        var json = await RunAsync(["-v", "quiet", "-print_format", "json", "-show_format", "-show_streams", path], MaxProbeChars, ct)
            .ConfigureAwait(false);
        return json is null ? null : new FileProbe(ParseDuration(json), ParseTags(json));
    }

    public async Task<byte[]?> ReadCoverAsync(string path, int stream, CancellationToken ct)
    {
        // A cover is the stream's one packet, and the demuxer hands it out first, so one packet is all that is read.
        var json = await RunAsync(
            [
                "-v", "quiet", "-print_format", "json", "-select_streams", stream.ToString(CultureInfo.InvariantCulture),
                "-show_entries", "packet=size,data", "-show_data", "-read_intervals", "%+#1", path,
            ],
            MaxCoverChars,
            ct).ConfigureAwait(false);
        if (json is null) return null;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("packets", out var packets)
                || packets.ValueKind != JsonValueKind.Array
                || packets.GetArrayLength() == 0)
            {
                return null;
            }

            var packet = packets[0];
            return GetString(packet, "data") is { } data
                   && ParseHexDump(data) is { } bytes
                   && ParseLong(packet, "size") == bytes.Length
                ? bytes
                : null;
        }
        catch (JsonException)
        {
        }

        return null;
    }

    /// <summary>
    /// Duration in seconds from <c>ffprobe -print_format json -show_format -show_streams</c> output:
    /// format.duration, else a stream's DURATION or DURATION-eng tag (HH:MM:SS.fffffffff).
    /// Null when neither gives a positive number.
    /// </summary>
    public static double? ParseDuration(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            if (root.TryGetProperty("format", out var format)
                && format.ValueKind == JsonValueKind.Object
                && format.TryGetProperty("duration", out var value)
                && ParseSeconds(value) is { } fromFormat)
            {
                return fromFormat;
            }

            if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
            {
                foreach (var stream in streams.EnumerateArray())
                {
                    if (stream.ValueKind != JsonValueKind.Object
                        || !stream.TryGetProperty("tags", out var tags)
                        || tags.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    foreach (var tag in tags.EnumerateObject())
                    {
                        if (tag.Name.Equals("DURATION", StringComparison.OrdinalIgnoreCase)
                            || tag.Name.Equals("DURATION-eng", StringComparison.OrdinalIgnoreCase))
                        {
                            if (ParseClock(tag.Value) is { } fromTag) return fromTag;
                        }
                    }
                }
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    /// <summary>
    /// The tags of the same ffprobe output as <see cref="ParseDuration"/>: the container's title, date, MP4 TV tags,
    /// IMDb and TMDB ids, and the stream of its cover. Matroska names its covers cover, small_cover, cover_land and
    /// small_cover_land: the large portrait one is preferred.
    /// </summary>
    public static FileTags ParseTags(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return FileTags.None;

            var tags = root.TryGetProperty("format", out var format) && format.ValueKind == JsonValueKind.Object
                       && format.TryGetProperty("tags", out var t) && t.ValueKind == JsonValueKind.Object
                ? t
                : default;
            var (tmdbId, tmdbKind) = TmdbOf(Tag(tags, "TMDB", "TMDB_ID", "TMDBID"));
            return new FileTags(
                Title: Text(Tag(tags, "title")),
                Year: YearOf(Tag(tags, "date", "DATE_RELEASED", "year")),
                Show: Text(Tag(tags, "show")),
                Season: Count(Tag(tags, "season_number")),
                Episode: Count(Tag(tags, "episode_sort")),
                ImdbId: Tag(tags, "IMDB", "IMDB_ID", "IMDBID") is { } imdb && ImdbPattern().Match(imdb) is { Success: true } m ? m.Value : null,
                TmdbId: tmdbId,
                TmdbKind: tmdbKind,
                CoverStream: CoverOf(root));
        }
        catch (JsonException)
        {
            return FileTags.None;
        }
    }

    /// <summary>The bytes of a packet as ffprobe's <c>-show_data</c> prints them, or null when the text is not such a dump.</summary>
    public static byte[]? ParseHexDump(string dump)
    {
        // Each line: "00000010: " then the bytes in hex pairs over 41 columns, then the same bytes as text.
        const int HexStart = 10;
        const int HexWidth = 41;
        var bytes = new List<byte>();
        foreach (var raw in dump.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0) continue;
            if (line.Length <= HexStart || line[8] != ':') return null;

            var hex = line.Substring(HexStart, Math.Min(HexWidth, line.Length - HexStart)).Replace(" ", "", StringComparison.Ordinal);
            if (hex.Length == 0 || hex.Length % 2 != 0) return null;

            try
            {
                bytes.AddRange(Convert.FromHexString(hex));
            }
            catch (FormatException)
            {
                return null;
            }
        }

        return bytes.Count > 0 ? [.. bytes] : null;
    }

    private async Task<string?> RunAsync(IReadOnlyList<string> args, int maxChars, CancellationToken ct)
    {
        var configured = ffprobePath();
        var info = new ProcessStartInfo(string.IsNullOrWhiteSpace(configured) ? "ffprobe" : configured)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);

        Process process;
        try
        {
            process = Process.Start(info) ?? throw new Win32Exception();
        }
        catch (Exception ex) when (ex is Win32Exception or FileNotFoundException or DirectoryNotFoundException)
        {
            if (Interlocked.Exchange(ref _missingLogged, 1) == 0)
            {
                hub.Log(ActivityLevel.Warning, MissingMessage);
            }

            return null;
        }

        using (process)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(Timeout);
            try
            {
                var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
                var output = await ReadUpToAsync(process.StandardOutput, maxChars, timeout.Token).ConfigureAwait(false);
                if (output is null)
                {
                    Kill(process);
                    return null;
                }

                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                await stderr.ConfigureAwait(false);
                return process.ExitCode == 0 ? output : null;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                Kill(process);
                return null;
            }
            catch (OperationCanceledException)
            {
                Kill(process);
                throw;
            }
        }
    }

    // Null once the text grows past the limit.
    private static async Task<string?> ReadUpToAsync(StreamReader reader, int maxChars, CancellationToken ct)
    {
        var text = new StringBuilder();
        var buffer = new char[81920];
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false)) > 0)
        {
            if (text.Length + read > maxChars) return null;
            text.Append(buffer, 0, read);
        }

        return text.ToString();
    }

    private static string? Tag(JsonElement tags, params string[] keys)
    {
        if (tags.ValueKind != JsonValueKind.Object) return null;

        foreach (var key in keys)
        {
            foreach (var prop in tags.EnumerateObject())
            {
                if (prop.Name.Equals(key, StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == JsonValueKind.String)
                {
                    return prop.Value.GetString();
                }
            }
        }

        return null;
    }

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static int? YearOf(string? date)
    {
        var text = date?.Trim();
        return text is { Length: >= 4 }
               && int.TryParse(text.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var year)
               && year is >= 1880 and <= 2100
            ? year
            : null;
    }

    private static int? Count(string? value) =>
        int.TryParse(value?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is > 0 and < 10_000 ? n : null;

    private static (int? Id, TitleKind? Kind) TmdbOf(string? value)
    {
        if (value is null || TmdbPattern().Match(value) is not { Success: true } m) return (null, null);
        if (!int.TryParse(m.Groups["id"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0) return (null, null);

        TitleKind? kind = m.Groups["kind"].Value.ToLowerInvariant() switch
        {
            "movie" => TitleKind.Movie,
            "tv" => TitleKind.Show,
            _ => null,
        };
        return (id, kind);
    }

    private static int? CoverOf(JsonElement root)
    {
        if (!root.TryGetProperty("streams", out var streams) || streams.ValueKind != JsonValueKind.Array) return null;

        var position = 0;
        (int Rank, int Index)? best = null;
        foreach (var stream in streams.EnumerateArray())
        {
            var index = stream.ValueKind == JsonValueKind.Object && stream.TryGetProperty("index", out var i) && i.TryGetInt32(out var n) ? n : position;
            position++;
            if (stream.ValueKind != JsonValueKind.Object
                || !string.Equals(GetString(stream, "codec_type"), "video", StringComparison.OrdinalIgnoreCase)
                || !IsAttachedPicture(stream)
                || GetString(stream, "codec_name") is not { } codec || !PictureCodecs.Contains(codec))
            {
                continue;
            }

            var name = stream.TryGetProperty("tags", out var tags) ? Tag(tags, "filename") ?? "" : "";
            var rank = (name.Contains("land", StringComparison.OrdinalIgnoreCase) ? 2 : 0)
                       + (name.StartsWith("small", StringComparison.OrdinalIgnoreCase) ? 1 : 0);
            if (best is null || rank < best.Value.Rank) best = (rank, index);
        }

        return best?.Index;
    }

    private static bool IsAttachedPicture(JsonElement stream) =>
        stream.TryGetProperty("disposition", out var disposition)
        && disposition.ValueKind == JsonValueKind.Object
        && disposition.TryGetProperty("attached_pic", out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out var flag)
        && flag != 0;

    private static string? GetString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String ? prop.GetString() : null;

    private static long? ParseLong(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var prop)) return null;
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt64(out var n)) return n;
        return prop.ValueKind == JsonValueKind.String
               && long.TryParse(prop.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out n)
            ? n
            : null;
    }

    private static double? ParseSeconds(JsonElement value)
    {
        double seconds;
        switch (value.ValueKind)
        {
            case JsonValueKind.String
                when double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out seconds):
                break;
            case JsonValueKind.Number:
                seconds = value.GetDouble();
                break;
            default:
                return null;
        }

        return double.IsFinite(seconds) && seconds > 0 ? seconds : null;
    }

    private static double? ParseClock(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String) return null;

        var parts = value.GetString()?.Split(':');
        if (parts is not { Length: 3 }
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var hours)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minutes)
            || !double.TryParse(parts[2], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds))
        {
            return null;
        }

        var total = hours * 3600.0 + minutes * 60.0 + seconds;
        return double.IsFinite(total) && total > 0 ? total : null;
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            // Already gone.
        }
    }

    // IMDb ids have seven or eight digits today. A link to the title page holds one too.
    [GeneratedRegex(@"tt[0-9]{7,10}(?![0-9])", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ImdbPattern();

    // "movie/603", "tv/1399" or a bare "603".
    [GeneratedRegex(@"^\s*(?:(?<kind>movie|tv)\s*/\s*)?(?<id>[0-9]{1,9})\s*\z", RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 1000)]
    private static partial Regex TmdbPattern();
}
