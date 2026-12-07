using System.Collections.Frozen;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using ReelCabin.Core.Library;
using ReelCabin.Core.Remote;

namespace ReelCabin.Core.Probing;

/// <summary>
/// Reads media container, video, audio and subtitle details with ffprobe and merges sidecar files found beside the
/// video. Without ffprobe it still returns file size, extension format and sidecar tracks.
/// </summary>
public sealed class FfprobeMediaInfoProbe(Func<string?> ffprobePath) : IMediaInfoProbe
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private static readonly Lazy<FrozenDictionary<string, string>> ThreeToTwo = new(BuildThreeToTwo);

    public async Task<MediaFileInfo?> ProbeAsync(string path, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;

        long sizeBytes = 0;
        try
        {
            sizeBytes = new FileInfo(path).Length;
        }
        catch (IOException)
        {
        }

        var extras = FileExtras.Beside(path);
        var json = await RunFfprobeAsync(path, ct).ConfigureAwait(false);
        return Parse(path, sizeBytes, json, extras);
    }

    public static MediaFileInfo Parse(string path, long sizeBytes, string? json,
        IReadOnlyList<(string Path, ExtraKind Kind)>? extras = null)
    {
        var fileName = Path.GetFileName(path);
        string? container = FormatFromExtension(Path.GetExtension(path));
        double? duration = null;
        long? bitRate = null;
        var video = new List<MediaVideoTrack>();
        var audio = new List<MediaAudioTrack>();
        var subtitles = new List<MediaSubtitleTrack>();
        var probed = false;

        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    probed = true;
                    if (root.TryGetProperty("format", out var format) && format.ValueKind == JsonValueKind.Object)
                    {
                        container = FormatName(format, Path.GetExtension(path));
                        duration = ParseDouble(format, "duration");
                        bitRate = ParseLong(format, "bit_rate");
                        if (sizeBytes <= 0 && ParseLong(format, "size") is { } s) sizeBytes = s;
                    }

                    if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
                    {
                        var audioIdx = 0;
                        var subIdx = 0;
                        foreach (var stream in streams.EnumerateArray())
                        {
                            if (stream.ValueKind != JsonValueKind.Object) continue;
                            var type = GetString(stream, "codec_type");
                            if (string.Equals(type, "video", StringComparison.OrdinalIgnoreCase))
                            {
                                if (HasDisposition(stream, "attached_pic")) continue;
                                video.Add(new MediaVideoTrack(
                                    NormalizeCodec(GetString(stream, "codec_name")),
                                    ParseInt(stream, "width"),
                                    ParseInt(stream, "height"),
                                    ParseFrameRate(GetString(stream, "avg_frame_rate"))
                                        ?? ParseFrameRate(GetString(stream, "r_frame_rate")),
                                    ParseLong(stream, "bit_rate"),
                                    GetString(stream, "pix_fmt")));
                            }
                            else if (string.Equals(type, "audio", StringComparison.OrdinalIgnoreCase))
                            {
                                audio.Add(new MediaAudioTrack(
                                    audioIdx++,
                                    NormalizeLanguage(GetTag(stream, "language")),
                                    GetTag(stream, "title"),
                                    NormalizeCodec(GetString(stream, "codec_name")),
                                    ParseInt(stream, "channels"),
                                    GetString(stream, "channel_layout"),
                                    ParseLong(stream, "bit_rate"),
                                    HasDisposition(stream, "default"),
                                    IsExternal: false));
                            }
                            else if (string.Equals(type, "subtitle", StringComparison.OrdinalIgnoreCase))
                            {
                                subtitles.Add(new MediaSubtitleTrack(
                                    subIdx++,
                                    NormalizeLanguage(GetTag(stream, "language")),
                                    GetTag(stream, "title"),
                                    NormalizeCodec(GetString(stream, "codec_name")),
                                    HasDisposition(stream, "default"),
                                    HasDisposition(stream, "forced"),
                                    IsExternal: false));
                            }
                        }
                    }

                    if (duration is null) duration = FfprobeDurationProbe.ParseDuration(json);
                    if (bitRate is null && sizeBytes > 0 && duration is > 0)
                        bitRate = (long)(sizeBytes * 8.0 / duration.Value);
                }
            }
            catch (JsonException)
            {
            }
        }

        if (extras is { Count: > 0 })
        {
            var stem = Path.GetFileNameWithoutExtension(path);
            foreach (var (extraPath, kind) in extras)
            {
                var extraName = Path.GetFileName(extraPath);
                var (lang, title, forced) = ParseSidecarTags(stem, extraName);
                var codec = Path.GetExtension(extraName).TrimStart('.').ToUpperInvariant();
                if (kind == ExtraKind.Audio)
                {
                    audio.Add(new MediaAudioTrack(
                        audio.Count, lang, title, codec, null, null, null,
                        IsDefault: false, IsExternal: true, FileName: extraName));
                }
                else if (kind == ExtraKind.Subtitle)
                {
                    subtitles.Add(new MediaSubtitleTrack(
                        subtitles.Count, lang, title, codec,
                        IsDefault: false, IsForced: forced, IsExternal: true, FileName: extraName));
                }
            }
        }

        return new MediaFileInfo(path, fileName, sizeBytes, container, duration, bitRate, video, audio, subtitles, probed);
    }

    /// <summary>Converts an ISO 639-1 or 639-2 code ("eng", "ukr", "en") to a lowercase two-letter code, or null if unknown.</summary>
    public static string? NormalizeLanguage(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var token = raw.Trim().ToLowerInvariant();
        var dash = token.IndexOfAny(['-', '_']);
        if (dash > 0) token = token[..dash];
        if (token is "und" or "unk" or "zxx" or "mul") return null;
        if (token.Length == 2 && token.All(char.IsAsciiLetter)) return token;
        if (token.Length == 3 && ThreeToTwo.Value.TryGetValue(token, out var two)) return two;
        return null;
    }

    private static (string? Language, string? Title, bool Forced) ParseSidecarTags(string videoStem, string extraFileName)
    {
        var withoutExt = Path.GetFileNameWithoutExtension(extraFileName);
        var rest = withoutExt.StartsWith(videoStem + ".", StringComparison.OrdinalIgnoreCase)
            ? withoutExt[(videoStem.Length + 1)..]
            : "";
        if (rest.Length == 0) return (null, null, false);

        string? language = null;
        var forced = false;
        var notes = new List<string>();
        foreach (var part in rest.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.Equals("forced", StringComparison.OrdinalIgnoreCase))
            {
                forced = true;
            }
            else if (language is null && NormalizeLanguage(part) is { } code)
            {
                language = code;
            }
            else
            {
                notes.Add(part);
            }
        }

        var title = notes.Count > 0 ? string.Join(" ", notes) : null;
        return (language, title, forced);
    }

    private async Task<string?> RunFfprobeAsync(string path, CancellationToken ct)
    {
        var configured = ffprobePath();
        var info = new ProcessStartInfo(string.IsNullOrWhiteSpace(configured) ? "ffprobe" : configured)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in new[] { "-v", "quiet", "-print_format", "json", "-show_format", "-show_streams", path })
            info.ArgumentList.Add(arg);

        Process process;
        try
        {
            process = Process.Start(info) ?? throw new Win32Exception();
        }
        catch (Exception ex) when (ex is Win32Exception or FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }

        using (process)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(Timeout);
            try
            {
                var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
                var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                var json = await stdout.ConfigureAwait(false);
                await stderr.ConfigureAwait(false);
                return process.ExitCode == 0 ? json : null;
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

    private static string? FormatName(JsonElement format, string extension)
    {
        var ext = FormatFromExtension(extension);
        if (ext is not null) return ext;
        return GetString(format, "format_long_name") ?? GetString(format, "format_name");
    }

    private static string? FormatFromExtension(string ext) => ext.ToLowerInvariant() switch
    {
        ".mkv" => "Matroska (MKV)",
        ".mp4" => "MP4",
        ".m4v" => "M4V",
        ".avi" => "AVI",
        ".mov" => "QuickTime (MOV)",
        ".wmv" => "WMV",
        ".webm" => "WebM",
        ".ts" or ".m2ts" => "MPEG-TS",
        ".mpg" or ".mpeg" => "MPEG",
        ".flv" => "FLV",
        _ => string.IsNullOrWhiteSpace(ext) ? null : ext.TrimStart('.').ToUpperInvariant(),
    };

    private static string? NormalizeCodec(string? codec) => codec?.ToLowerInvariant() switch
    {
        null or "" => null,
        "h264" or "avc" => "H.264",
        "hevc" or "h265" => "HEVC (H.265)",
        "av1" => "AV1",
        "vp9" => "VP9",
        "mpeg2video" => "MPEG-2",
        "mpeg4" => "MPEG-4",
        "aac" => "AAC",
        "ac3" => "AC-3",
        "eac3" => "E-AC-3",
        "dts" => "DTS",
        "truehd" => "TrueHD",
        "flac" => "FLAC",
        "opus" => "Opus",
        "vorbis" => "Vorbis",
        "mp3" => "MP3",
        "subrip" or "srt" => "SRT",
        "ass" => "ASS",
        "ssa" => "SSA",
        "hdmv_pgs_subtitle" => "PGS",
        "dvd_subtitle" => "VobSub",
        "webvtt" => "WebVTT",
        "mov_text" => "Timed Text",
        _ => codec.ToUpperInvariant(),
    };

    private static string? GetString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static string? GetTag(JsonElement stream, string key)
    {
        if (!stream.TryGetProperty("tags", out var tags) || tags.ValueKind != JsonValueKind.Object) return null;
        foreach (var prop in tags.EnumerateObject())
        {
            if (prop.Name.Equals(key, StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == JsonValueKind.String)
                return prop.Value.GetString();
        }
        return null;
    }

    private static bool HasDisposition(JsonElement stream, string key) =>
        stream.TryGetProperty("disposition", out var disp)
        && disp.ValueKind == JsonValueKind.Object
        && disp.TryGetProperty(key, out var val)
        && val.ValueKind == JsonValueKind.Number
        && val.TryGetInt32(out var num)
        && num != 0;

    private static int? ParseInt(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var prop)) return null;
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var n) && n > 0) return n;
        if (prop.ValueKind == JsonValueKind.String && int.TryParse(prop.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out n) && n > 0) return n;
        return null;
    }

    private static long? ParseLong(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var prop)) return null;
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt64(out var n) && n > 0) return n;
        if (prop.ValueKind == JsonValueKind.String && long.TryParse(prop.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out n) && n > 0) return n;
        return null;
    }

    private static double? ParseDouble(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var prop)) return null;
        if (prop.ValueKind == JsonValueKind.Number)
        {
            var d = prop.GetDouble();
            return double.IsFinite(d) && d > 0 ? d : null;
        }
        if (prop.ValueKind == JsonValueKind.String
            && double.TryParse(prop.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            && double.IsFinite(parsed) && parsed > 0)
        {
            return parsed;
        }
        return null;
    }

    private static double? ParseFrameRate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var slash = text.IndexOf('/');
        if (slash <= 0 || slash == text.Length - 1) return null;
        if (!double.TryParse(text.AsSpan(0, slash), NumberStyles.Float, CultureInfo.InvariantCulture, out var num)
            || !double.TryParse(text.AsSpan(slash + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out var den)
            || den <= 0)
        {
            return null;
        }

        var fps = num / den;
        return double.IsFinite(fps) && fps is > 1 and < 1000 ? fps : null;
    }

    private static FrozenDictionary<string, string> BuildThreeToTwo()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // Bibliographic ISO 639-2/B codes that differ from terminological 639-2/T codes
            ["fre"] = "fr", ["ger"] = "de", ["dut"] = "nl", ["chi"] = "zh", ["cze"] = "cs",
            ["gre"] = "el", ["rum"] = "ro", ["slo"] = "sk", ["alb"] = "sq", ["arm"] = "hy",
            ["baq"] = "eu", ["bur"] = "my", ["geo"] = "ka", ["ice"] = "is", ["mac"] = "mk",
            ["may"] = "ms", ["per"] = "fa", ["wel"] = "cy",
        };
        foreach (var culture in CultureInfo.GetCultures(CultureTypes.NeutralCultures))
        {
            if (culture.TwoLetterISOLanguageName.Length == 2 && culture.ThreeLetterISOLanguageName.Length == 3)
                map.TryAdd(culture.ThreeLetterISOLanguageName, culture.TwoLetterISOLanguageName);
        }
        return map.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
        }
    }
}
