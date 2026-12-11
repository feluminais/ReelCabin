using System.Globalization;
using ReelCabin.Core.Library;
using ReelCabin.Core.Probing;
using ReelCabin.Desktop.Controls;

namespace ReelCabin.Desktop.ViewModels;

public sealed record MediaInfoRow(string Label, string Value);

/// <param name="Flag">The track's language when it has a flag (see <see cref="LanguageFlag"/>), else null.</param>
/// <param name="KeepsFlagPlace">Another track of the file has a flag, so this one's name lines up with theirs.</param>
public sealed record MediaTrackLine(string Primary, string? Details, string? Badge, string? Flag = null, bool KeepsFlagPlace = false);

public sealed class MediaInfoViewModel
{
    public MediaInfoViewModel(string titleName, MediaFileInfo info)
    {
        TitleName = titleName;
        FileName = info.FileName;
        FilePath = info.FilePath;
        MissingFfprobeNote = info.ProbedWithFfprobe
            ? null
            : "Install ffprobe to view video details and embedded audio/subtitle tracks.";

        var summary = new List<MediaInfoRow>
        {
            new("Size", FormatSize(info.SizeBytes)),
        };
        if (info.ContainerFormat is { Length: > 0 } fmt) summary.Add(new("Format", fmt));
        if (info.DurationSeconds is > 0) summary.Add(new("Duration", FormatDuration(info.DurationSeconds.Value)));
        if (info.BitRate is > 0) summary.Add(new("Bitrate", FormatBitRate(info.BitRate.Value)));

        foreach (var v in info.VideoTracks)
        {
            var parts = new List<string>(5);
            if (v.Width is > 0 && v.Height is > 0)
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"{v.Width} × {v.Height}"));
            if (v.Codec is { Length: > 0 }) parts.Add(v.Codec);
            if (v.FrameRate is > 0) parts.Add(string.Create(CultureInfo.InvariantCulture, $"{v.FrameRate:0.##} fps"));
            if (v.BitRate is > 0) parts.Add(FormatBitRate(v.BitRate.Value));
            if (parts.Count > 0) summary.Add(new("Video", string.Join(" · ", parts)));
        }

        Summary = summary;

        var anyFlag = info.AudioTracks.Select(a => a.Language).Concat(info.SubtitleTracks.Select(s => s.Language)).Any(LanguageFlag.Has);
        AudioTracks = info.AudioTracks.Select(a =>
        {
            var primary = a.Language is { Length: > 0 } lang ? DisplayLanguage(lang) : $"Track {a.Index + 1}";
            var details = new List<string>(4);
            if (!string.IsNullOrWhiteSpace(a.Title)) details.Add(a.Title);
            if (a.Codec is { Length: > 0 }) details.Add(a.Codec);
            if (TitleTracksViewModel.FormatChannels(a.Channels, a.ChannelLayout) is { } ch) details.Add(ch);
            if (a.BitRate is > 0) details.Add(FormatBitRate(a.BitRate.Value));
            var badge = a.IsExternal ? "external" : a.IsDefault ? "default" : null;
            return new MediaTrackLine(primary, details.Count > 0 ? string.Join(" · ", details) : null, badge, FlagOf(a.Language), anyFlag);
        }).ToList();

        SubtitleTracks = info.SubtitleTracks.Select(s =>
        {
            var primary = s.Language is { Length: > 0 } lang ? DisplayLanguage(lang) : $"Track {s.Index + 1}";
            var details = new List<string>(3);
            if (!string.IsNullOrWhiteSpace(s.Title)) details.Add(s.Title);
            if (s.Codec is { Length: > 0 }) details.Add(s.Codec);
            if (s.IsForced) details.Add("forced");
            var badge = s.IsExternal ? "external" : s.IsDefault ? "default" : null;
            return new MediaTrackLine(primary, details.Count > 0 ? string.Join(" · ", details) : null, badge, FlagOf(s.Language), anyFlag);
        }).ToList();
    }

    public string TitleName { get; }
    public string FileName { get; }
    public string FilePath { get; }
    public string? MissingFfprobeNote { get; }
    public bool HasMissingFfprobeNote => MissingFfprobeNote is not null;

    public IReadOnlyList<MediaInfoRow> Summary { get; }
    public IReadOnlyList<MediaTrackLine> AudioTracks { get; }
    public IReadOnlyList<MediaTrackLine> SubtitleTracks { get; }
    public bool HasAudioTracks => AudioTracks.Count > 0;
    public bool HasSubtitleTracks => SubtitleTracks.Count > 0;

    private static string? FlagOf(string? language) => LanguageFlag.Has(language) ? language : null;

    private static string DisplayLanguage(string code)
    {
        try
        {
            return CultureInfo.GetCultureInfo(code, predefinedOnly: true).DisplayName;
        }
        catch (CultureNotFoundException)
        {
            return TitleFilter.LanguageName(code);
        }
    }

    public static string FormatSize(long bytes)
    {
        if (bytes <= 0) return "0 B";
        const double kb = 1024.0;
        const double mb = kb * 1024.0;
        const double gb = mb * 1024.0;
        return bytes switch
        {
            >= (long)gb => string.Create(CultureInfo.InvariantCulture, $"{bytes / gb:0.00} GB"),
            >= (long)mb => string.Create(CultureInfo.InvariantCulture, $"{bytes / mb:0.0} MB"),
            >= (long)kb => string.Create(CultureInfo.InvariantCulture, $"{bytes / kb:0.#} KB"),
            _ => string.Create(CultureInfo.InvariantCulture, $"{bytes} B"),
        };
    }

    public static string FormatBitRate(long bps)
    {
        if (bps >= 1_000_000) return string.Create(CultureInfo.InvariantCulture, $"{bps / 1_000_000.0:0.0} Mbps");
        if (bps >= 1_000) return string.Create(CultureInfo.InvariantCulture, $"{bps / 1_000.0:0} kbps");
        return string.Create(CultureInfo.InvariantCulture, $"{bps} bps");
    }

    public static string FormatDuration(double seconds)
    {
        var totalMin = (int)Math.Round(seconds / 60.0);
        if (totalMin < 60) return string.Create(CultureInfo.InvariantCulture, $"{Math.Max(1, totalMin)} min");
        var h = totalMin / 60;
        var m = totalMin % 60;
        return m == 0
            ? string.Create(CultureInfo.InvariantCulture, $"{h} h")
            : string.Create(CultureInfo.InvariantCulture, $"{h} h {m} min");
    }
}
