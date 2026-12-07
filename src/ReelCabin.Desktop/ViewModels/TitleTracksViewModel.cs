using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using ReelCabin.Core.Library;
using ReelCabin.Core.Players;
using ReelCabin.Core.Probing;

namespace ReelCabin.Desktop.ViewModels;

public sealed record TitleTrackChoice(string? Code, string Label, string? Detail, bool IsGlobalDefault)
{
    public bool HasDetail => !string.IsNullOrWhiteSpace(Detail);
}

/// <summary>
/// Builds per-title audio and subtitle choices from the file's real tracks (when available) and marks whichever option
/// would run under the current global Settings with a subtle "default" tag.
/// </summary>
public sealed partial class TitleTracksViewModel : ObservableObject
{
    public TitleTracksViewModel(string titleName, MediaFileInfo? info, PlaybackTracks? savedOverride, PlaybackTracks globalDefaults)
    {
        TitleName = titleName;
        var (audioOptions, audioFallback) = BuildAudioOptions(info, globalDefaults);
        var (subOptions, subFallback) = BuildSubtitleOptions(info, globalDefaults);

        AudioOptions = audioOptions;
        SubtitleOptions = subOptions;
        FallbackNote = audioFallback && subFallback
            ? "Couldn't read tracks from this file — showing all languages."
            : null;

        SelectedAudio = PickInitial(AudioOptions, savedOverride?.AudioLanguage);
        SelectedSubtitle = PickInitial(SubtitleOptions, savedOverride?.Subtitles);
        HasSavedOverride = savedOverride is { IsEmpty: false };
    }

    public string TitleName { get; }

    public IReadOnlyList<TitleTrackChoice> AudioOptions { get; }

    public IReadOnlyList<TitleTrackChoice> SubtitleOptions { get; }

    public string? FallbackNote { get; }

    public bool HasFallbackNote => FallbackNote is not null;

    public bool HasSavedOverride { get; }

    [ObservableProperty]
    public partial TitleTrackChoice? SelectedAudio { get; set; }

    [ObservableProperty]
    public partial TitleTrackChoice? SelectedSubtitle { get; set; }

    public bool CanReset => SelectedAudio?.IsGlobalDefault == false || SelectedSubtitle?.IsGlobalDefault == false;

    partial void OnSelectedAudioChanged(TitleTrackChoice? value) => OnPropertyChanged(nameof(CanReset));

    partial void OnSelectedSubtitleChanged(TitleTrackChoice? value) => OnPropertyChanged(nameof(CanReset));

    public void ResetToDefaults()
    {
        SelectedAudio = AudioOptions.FirstOrDefault(o => o.IsGlobalDefault) ?? AudioOptions.FirstOrDefault();
        SelectedSubtitle = SubtitleOptions.FirstOrDefault(o => o.IsGlobalDefault) ?? SubtitleOptions.FirstOrDefault();
    }

    /// <summary>
    /// The override to save for this title. Any field left on the current global default is stored as null so it keeps
    /// following global Settings if those change later.
    /// </summary>
    public PlaybackTracks? ResultToSave()
    {
        var audio = SelectedAudio is { IsGlobalDefault: false } a ? a.Code : null;
        var subs = SelectedSubtitle is { IsGlobalDefault: false } s ? s.Code : null;
        return audio is null && subs is null ? null : new PlaybackTracks(audio, subs);
    }

    private static TitleTrackChoice? PickInitial(IReadOnlyList<TitleTrackChoice> options, string? savedCode)
    {
        if (savedCode is not null)
        {
            var match = options.FirstOrDefault(o => string.Equals(o.Code, savedCode, StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match;
        }

        return options.FirstOrDefault(o => o.IsGlobalDefault) ?? options.FirstOrDefault();
    }

    private static (List<TitleTrackChoice> Options, bool UsedFallback) BuildAudioOptions(
        MediaFileInfo? info, PlaybackTracks globalDefaults)
    {
        var tracks = info?.AudioTracks
            .Where(t => t.Language is { Length: > 0 } lang && !lang.Equals("ru", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (tracks is null || tracks.Count == 0)
        {
            var fallback = new TrackPreferencesViewModel(globalDefaults).AudioOptions
                .Select(o => new TitleTrackChoice(o.Code, o.Name, null,
                    string.Equals(o.Code, globalDefaults.AudioLanguage, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            return (fallback, true);
        }

        var distinct = tracks
            .GroupBy(t => t.Language!, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();

        var defaultCode = ResolveDefaultAudioCode(distinct, globalDefaults.AudioLanguage);
        var options = distinct.Select(t =>
        {
            var code = t.Language!.ToLowerInvariant();
            return new TitleTrackChoice(code, DisplayLanguage(code), AudioDetail(t),
                string.Equals(code, defaultCode, StringComparison.OrdinalIgnoreCase));
        }).ToList();
        return (options, false);
    }

    private static (List<TitleTrackChoice> Options, bool UsedFallback) BuildSubtitleOptions(
        MediaFileInfo? info, PlaybackTracks globalDefaults)
    {
        if (info is null || (!info.ProbedWithFfprobe && info.SubtitleTracks.Count == 0))
        {
            var fallback = new TrackPreferencesViewModel(globalDefaults).SubtitleOptions
                .Select(o => new TitleTrackChoice(o.Code, o.Name, null,
                    string.Equals(o.Code, globalDefaults.Subtitles, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            return (fallback, true);
        }

        var tracks = info.SubtitleTracks
            .Where(t => t.Language is { Length: > 0 } lang && !lang.Equals("ru", StringComparison.OrdinalIgnoreCase))
            .GroupBy(t => t.Language!, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();

        var defaultCode = ResolveDefaultSubtitleCode(tracks, globalDefaults.Subtitles);
        var options = new List<TitleTrackChoice>(tracks.Count + 1)
        {
            new(PlaybackTracks.Off, "Off", null, string.Equals(PlaybackTracks.Off, defaultCode, StringComparison.OrdinalIgnoreCase)),
        };

        foreach (var t in tracks)
        {
            var code = t.Language!.ToLowerInvariant();
            options.Add(new TitleTrackChoice(code, DisplayLanguage(code), SubtitleDetail(t),
                string.Equals(code, defaultCode, StringComparison.OrdinalIgnoreCase)));
        }

        return (options, false);
    }

    private static string? ResolveDefaultAudioCode(IReadOnlyList<MediaAudioTrack> tracks, string? globalAudio)
    {
        if (globalAudio is not null
            && tracks.FirstOrDefault(t => string.Equals(t.Language, globalAudio, StringComparison.OrdinalIgnoreCase)) is { } matched)
        {
            return matched.Language;
        }

        return (tracks.FirstOrDefault(t => t.IsDefault) ?? tracks[0]).Language;
    }

    private static string ResolveDefaultSubtitleCode(IReadOnlyList<MediaSubtitleTrack> tracks, string? globalSubs)
    {
        if (string.Equals(globalSubs, PlaybackTracks.Off, StringComparison.OrdinalIgnoreCase))
            return PlaybackTracks.Off;

        if (string.Equals(globalSubs, PlaybackTracks.On, StringComparison.OrdinalIgnoreCase))
            return (tracks.FirstOrDefault(t => t.IsDefault) ?? tracks.FirstOrDefault())?.Language ?? PlaybackTracks.Off;

        if (globalSubs is not null
            && tracks.FirstOrDefault(t => string.Equals(t.Language, globalSubs, StringComparison.OrdinalIgnoreCase)) is { } matched)
        {
            return matched.Language!;
        }

        return tracks.FirstOrDefault(t => t.IsDefault)?.Language ?? PlaybackTracks.Off;
    }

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

    private static string? AudioDetail(MediaAudioTrack track)
    {
        var parts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(track.Title)) parts.Add(track.Title);
        if (FormatChannels(track.Channels, track.ChannelLayout) is { } ch) parts.Add(ch);
        if (track.IsExternal) parts.Add("external");
        return parts.Count > 0 ? string.Join(" · ", parts) : null;
    }

    private static string? SubtitleDetail(MediaSubtitleTrack track)
    {
        var parts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(track.Title)) parts.Add(track.Title);
        if (track.IsForced) parts.Add("forced");
        if (track.IsExternal) parts.Add("external");
        return parts.Count > 0 ? string.Join(" · ", parts) : null;
    }

    internal static string? FormatChannels(int? channels, string? layout) => channels switch
    {
        1 => "Mono",
        2 => "Stereo",
        6 => "5.1",
        8 => "7.1",
        > 0 => string.Create(CultureInfo.InvariantCulture, $"{channels} ch"),
        _ => string.IsNullOrWhiteSpace(layout) ? null : layout,
    };
}
