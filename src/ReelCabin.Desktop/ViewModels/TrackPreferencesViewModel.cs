using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using ReelCabin.Core.Players;

namespace ReelCabin.Desktop.ViewModels;

public sealed record TrackOption(string? Code, string Name);

public sealed partial class TrackPreferencesViewModel : ObservableObject
{
    private static readonly TrackOption PlayerDefault = new(null, "Player default");
    private static readonly string[] TopLanguageCodes = ["en", "uk", "es", "fr", "de", "ja", "ko", "zh", "it", "pt", "pl"];
    private static readonly IReadOnlyList<TrackOption> Languages = BuildLanguages();

    private static List<TrackOption> BuildLanguages()
    {
        var byCode = CultureInfo.GetCultures(CultureTypes.NeutralCultures)
            .Where(c => c.Name.Equals(c.TwoLetterISOLanguageName, StringComparison.OrdinalIgnoreCase)
                && !c.TwoLetterISOLanguageName.Equals("ru", StringComparison.OrdinalIgnoreCase))
            .DistinctBy(c => c.TwoLetterISOLanguageName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(c => c.TwoLetterISOLanguageName, c => new TrackOption(c.TwoLetterISOLanguageName, c.DisplayName),
                StringComparer.OrdinalIgnoreCase);

        var result = new List<TrackOption>(byCode.Count);
        foreach (var code in TopLanguageCodes)
        {
            if (byCode.Remove(code, out var option)) result.Add(option);
        }

        result.AddRange(byCode.Values.OrderBy(option => option.Name, StringComparer.CurrentCulture));
        return result;
    }

    private readonly Action<Func<PlaybackTracks, PlaybackTracks>, Action<TrackOption?>, TrackOption?, TrackOption?>? _save;

    public TrackPreferencesViewModel(PlaybackTracks tracks,
        Action<Func<PlaybackTracks, PlaybackTracks>, Action<TrackOption?>, TrackOption?, TrackOption?>? save = null)
    {
        Audio = AudioOptions.FirstOrDefault(o => o.Code == tracks.AudioLanguage) ?? PlayerDefault;
        Subtitles = SubtitleOptions.FirstOrDefault(o => o.Code == tracks.Subtitles) ?? PlayerDefault;
        _save = save;
    }

    public IReadOnlyList<TrackOption> AudioOptions { get; } = [PlayerDefault, .. Languages];

    public IReadOnlyList<TrackOption> SubtitleOptions { get; } =
        [PlayerDefault, new(PlaybackTracks.Off, "Off"), new(PlaybackTracks.On, "On"), .. Languages];

    [ObservableProperty]
    public partial TrackOption? Audio { get; set; }

    [ObservableProperty]
    public partial TrackOption? Subtitles { get; set; }

    public PlaybackTracks Choice => new(Audio?.Code, Subtitles?.Code);

    partial void OnAudioChanged(TrackOption? oldValue, TrackOption? newValue)
    {
        if (newValue is not null) _save?.Invoke(s => s with { AudioLanguage = newValue.Code }, v => Audio = v, newValue, oldValue);
    }

    partial void OnSubtitlesChanged(TrackOption? oldValue, TrackOption? newValue)
    {
        if (newValue is not null) _save?.Invoke(s => s with { Subtitles = newValue.Code }, v => Subtitles = v, newValue, oldValue);
    }
}
