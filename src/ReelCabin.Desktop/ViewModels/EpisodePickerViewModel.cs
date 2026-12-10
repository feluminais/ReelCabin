using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using ReelCabin.Core.Library;

namespace ReelCabin.Desktop.ViewModels;

/// <param name="Label">"E04 Bend Her".</param>
public sealed record EpisodeChoice(int EpisodeId, string Label);

public sealed record SeasonChoice(string Name, IReadOnlyList<EpisodeChoice> Episodes);

/// <param name="Part">Which part of the episode the file is, from 1. Null for the whole episode.</param>
public sealed record EpisodeAnswer(int EpisodeId, int? Part);

/// <summary>
/// "Set episode" for one file: a season of its show, an episode of that season, and whether the file is the whole
/// episode or one part of it. It opens on the episode the file has now, or on the season the page lists with the
/// part number from the file's name, on the episode that holds the story's other parts when one does. A file named
/// as one part of a story can take the story's parts that have no episode along.
/// </summary>
public sealed partial class EpisodePickerViewModel : ObservableObject
{
    /// <summary>The highest part number offered.</summary>
    public const int MaxParts = 20;

    /// <param name="fileId">The file the episode is set for.</param>
    private readonly IReadOnlyList<PartFile> _others;

    /// <param name="listedSeason">The season the page lists, where the file has no episode yet.</param>
    /// <param name="named">What the file's name says about parts. Null when nothing is known.</param>
    public EpisodePickerViewModel(string fileName, TitleDetailsView show, int fileId, int? listedSeason, NamedParts? named = null)
    {
        FileName = fileName;
        _others = named?.Others ?? [];
        OthersText = _others.Count == 1
            ? "Also set the other part"
            : string.Create(CultureInfo.InvariantCulture, $"Also set the other {_others.Count} parts");
        var seasons = show.Seasons.Where(s => s.Episodes.Count > 0).ToList();
        Seasons = [.. seasons.Select(s => new SeasonChoice(
            s.Name, [.. s.Episodes.Select(e => new EpisodeChoice(e.EpisodeId, string.Create(CultureInfo.InvariantCulture, $"E{e.Number:00} {e.Name}")))]))];

        var current = seasons.SelectMany(s => s.Episodes)
            .FirstOrDefault(e => e.FileId == fileId || e.Parts?.Any(p => p.FileId == fileId) == true);
        var opened = current ?? seasons.SelectMany(s => s.Episodes).FirstOrDefault(e => e.EpisodeId == named?.EpisodeId);
        var at = seasons.FindIndex(s => opened is not null ? s.Episodes.Contains(opened) : s.Number == listedSeason);
        if (Seasons.Count > 0) SelectedSeason = Seasons[Math.Max(at, 0)];
        if (opened is not null) SelectedEpisode = SelectedSeason?.Episodes.FirstOrDefault(e => e.EpisodeId == opened.EpisodeId);
        if (current is not null) PartIndex = Math.Clamp(current.Parts?.FirstOrDefault(p => p.FileId == fileId)?.Part ?? 0, 0, MaxParts);
        else if (named?.Part is { } part and <= MaxParts) PartIndex = part;
    }

    public string FileName { get; }

    public IReadOnlyList<SeasonChoice> Seasons { get; }

    /// <summary>"Whole episode", then "Part 1" to "Part 20": the index is the part number.</summary>
    public IReadOnlyList<string> Parts { get; } =
        [.. Enumerable.Range(1, MaxParts).Select(n => string.Create(CultureInfo.InvariantCulture, $"Part {n}")).Prepend("Whole episode")];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Episodes))]
    public partial SeasonChoice? SelectedSeason { get; set; }

    public IReadOnlyList<EpisodeChoice> Episodes => SelectedSeason?.Episodes ?? [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    public partial EpisodeChoice? SelectedEpisode { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOthers))]
    public partial int PartIndex { get; set; }

    /// <summary>The file is set as a part, and other files are named as parts of the same story.</summary>
    public bool HasOthers => _others.Count > 0 && PartIndex > 0;

    /// <summary>"Also set the other 3 parts".</summary>
    public string OthersText { get; }

    [ObservableProperty]
    public partial bool IncludeOthers { get; set; } = true;

    /// <summary>The other parts to link to the same episode, each as the part its name says. Empty when not asked for.</summary>
    public IReadOnlyList<PartFile> OthersToSet => HasOthers && IncludeOthers ? _others : [];

    public bool CanSave => SelectedEpisode is not null;

    public EpisodeAnswer? Answer => SelectedEpisode is { } episode ? new(episode.EpisodeId, PartIndex > 0 ? PartIndex : null) : null;

    // The first episode of the season picked, so Save always has one.
    partial void OnSelectedSeasonChanged(SeasonChoice? value) => SelectedEpisode = value?.Episodes.FirstOrDefault();
}
