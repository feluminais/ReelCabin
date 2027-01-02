using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>One entry of a filter list. The "Any" entry has no value.</summary>
public sealed record FilterChoice(string Label, object? Value);

/// <summary>One button of the watch-state switch; "Any" has no value.</summary>
public sealed partial class SeenOption(string label, WatchState? value) : ObservableObject
{
    public string Label { get; } = label;

    public WatchState? Value { get; } = value;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>What is picked in the Filters panel, to put on another page. The text stays with the page it was typed on.</summary>
public sealed record FilterPicks(
    FilterChoice? Type,
    FilterChoice? Genre,
    string? Actor,
    string? Director,
    FilterChoice? Decade,
    FilterChoice? Rating,
    FilterChoice? Runtime,
    FilterChoice? Language,
    bool DownloadedOnly,
    WatchState? Seen)
{
    /// <summary>What is picked under "More filters".</summary>
    public IReadOnlyList<TitleTag> Tags { get; init; } = [];

    public static FilterPicks None { get; } = new(null, null, "", "", null, null, null, null, false, null);
}

/// <summary>What the filter lists offer for a set of titles: only values that some title has.</summary>
public sealed record FilterOptions(
    IReadOnlyList<FilterChoice> Genres,
    IReadOnlyList<string> Actors,
    IReadOnlyList<string> Directors,
    IReadOnlyList<FilterChoice> Decades,
    IReadOnlyList<FilterChoice> Languages)
{
    /// <summary>The filters under "More filters".</summary>
    public IReadOnlyList<TagOptions> Tags { get; init; } = [];

    public static FilterOptions None { get; } = From([]);

    /// <summary>Cheap enough for a few thousand titles, but not for the UI thread.</summary>
    public static FilterOptions From(IEnumerable<FilterSubject> titles)
    {
        var subjects = titles as IReadOnlyCollection<FilterSubject> ?? titles.ToList();
        var genres = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var actors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var directors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var decades = new HashSet<int>();
        var languages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var subject in subjects)
        {
            if (TitleFilter.DecadeOf(subject.Year) is { } decade) decades.Add(decade);
            if (subject.Facts is not { } facts) continue;

            genres.UnionWith(facts.Genres);
            actors.UnionWith(facts.Cast.Select(p => p.Name));
            directors.UnionWith(facts.Directors.Select(p => p.Name));
            if (facts.Language is { } language && !language.Equals("ru", StringComparison.OrdinalIgnoreCase)) languages.Add(language);
        }

        return new FilterOptions(
            Choices("Any", genres.Order(StringComparer.CurrentCultureIgnoreCase).Select(g => new FilterChoice(g, g))),
            actors.Order(StringComparer.CurrentCultureIgnoreCase).ToList(),
            directors.Order(StringComparer.CurrentCultureIgnoreCase).ToList(),
            Choices("Any", decades.OrderDescending()
                .Select(d => new FilterChoice(FilterBarViewModel.DecadeText(d), d))),
            Choices("Any", languages.Select(code => new FilterChoice(TitleFilter.LanguageName(code), code))
                .OrderBy(c => c.Label, StringComparer.CurrentCultureIgnoreCase)))
        {
            Tags = TagOptions.From(subjects),
        };
    }

    private static List<FilterChoice> Choices(string any, IEnumerable<FilterChoice> values) => [new(any, null), .. values];
}

/// <summary>
/// The filter box and the Filters panel of a poster grid. The page gives it the options its titles have
/// (<see cref="Offer"/>), reads <see cref="Current"/>, and filters again when <see cref="Changed"/> is raised.
/// </summary>
public sealed partial class FilterBarViewModel : ObservableObject
{
    private static readonly FilterChoice[] TypeChoices =
        [new("Any", null), new("Movies", TitleKind.Movie), new("Shows", TitleKind.Show)];

    private static readonly FilterChoice[] RatingChoices =
        [new("Any", null), new("★ 5+", 5.0), new("★ 6+", 6.0), new("★ 7+", 7.0), new("★ 8+", 8.0), new("★ 9+", 9.0)];

    private static readonly FilterChoice[] RuntimeChoices =
    [
        new("Any", null),
        new("Up to 30 min", RuntimeBand.UpTo30),
        new("Up to 60 min", RuntimeBand.UpTo60),
        new("Up to 90 min", RuntimeBand.UpTo90),
        new("Up to 120 min", RuntimeBand.UpTo120),
        new("Over 120 min", RuntimeBand.Over120),
    ];

    private bool _quiet;

    /// <param name="minimumVotes">Where the vote range starts. Online lists start at 20 to keep titles almost nobody
    /// rated out. A library shows every title it has.</param>
    public FilterBarViewModel(
        bool showType = false, bool showDownloaded = false, bool showSeen = false, bool showHiddenSwitch = false, string? minimumVotes = "20",
        bool isAutoAdd = false)
    {
        MinimumVotesText = minimumVotes;
        ShowType = showType;
        ShowDownloaded = showDownloaded;
        ShowSeen = showSeen;
        ShowHiddenSwitch = showHiddenSwitch;
        IsAutoAdd = isAutoAdd;
        SeenOptions =
        [
            new("Any", null) { IsSelected = true },
            new("Unwatched", WatchState.Unwatched),
            new("Started", WatchState.Started),
            new("Watched", WatchState.Watched),
        ];
        var none = FilterOptions.None;
        Genres = none.Genres;
        ActorNames = none.Actors;
        DirectorNames = none.Directors;
        Decades = none.Decades;
        Languages = none.Languages;
        SelectedType = TypeChoices[0];
        SelectedGenre = Genres[0];
        SelectedDecade = Decades[0];
        SelectedRating = RatingChoices[0];
        SelectedRuntime = RuntimeChoices[0];
        SelectedLanguage = Languages[0];
    }

    /// <summary>Anything typed or picked changed.</summary>
    public event Action? Changed;

    public bool ShowType { get; }

    public bool ShowDownloaded { get; }

    public bool ShowSeen { get; }

    public bool ShowHiddenSwitch { get; }

    /// <summary>A box or the watch-state switch is shown, so the panel has a part above the lists.</summary>
    public bool ShowStatePart => ShowDownloaded || ShowSeen || ShowHiddenSwitch;

    /// <summary>The watch-state switch: Any, Unwatched, Started, Watched.</summary>
    public IReadOnlyList<SeenOption> SeenOptions { get; }

    public IReadOnlyList<FilterChoice> Types => TypeChoices;

    public IReadOnlyList<FilterChoice> Ratings => RatingChoices;

    public IReadOnlyList<FilterChoice> Runtimes => RuntimeChoices;

    [ObservableProperty]
    public partial IReadOnlyList<FilterChoice> Genres { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<string> ActorNames { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<string> DirectorNames { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<FilterChoice> Decades { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<FilterChoice> Languages { get; private set; }

    [ObservableProperty]
    public partial string? Text { get; set; } = "";

    // A list can push null while its entries are replaced. Null filters nothing, and Offer puts the pick back.
    [ObservableProperty]
    public partial FilterChoice? SelectedType { get; set; }

    [ObservableProperty]
    public partial FilterChoice? SelectedGenre { get; set; }

    [ObservableProperty]
    public partial string? Actor { get; set; } = "";

    [ObservableProperty]
    public partial string? Director { get; set; } = "";

    [ObservableProperty]
    public partial FilterChoice? SelectedDecade { get; set; }

    [ObservableProperty]
    public partial FilterChoice? SelectedRating { get; set; }

    [ObservableProperty]
    public partial FilterChoice? SelectedRuntime { get; set; }

    [ObservableProperty]
    public partial FilterChoice? SelectedLanguage { get; set; }

    [ObservableProperty]
    public partial bool DownloadedOnly { get; set; }

    /// <summary>Also list the titles the user hid. The page loads them, so it is not part of <see cref="Current"/>.</summary>
    [ObservableProperty]
    public partial bool ShowHidden { get; set; }

    /// <summary>The watch state picked. Null is Any.</summary>
    [ObservableProperty]
    public partial WatchState? Seen { get; set; }

    /// <summary>The filter as picked. A half-typed name filters nothing until it is a name some title has.</summary>
    public TitleFilter Current => new(
        Text,
        SelectedType?.Value as TitleKind?,
        SelectedGenre?.Value as string,
        Known(ActorNames, Actor),
        Known(DirectorNames, Director),
        SelectedDecade?.Value as int?,
        SelectedRating?.Value as double?,
        SelectedRuntime?.Value as RuntimeBand?,
        SelectedLanguage?.Value as string,
        DownloadedOnly,
        Seen)
    {
        Tags = PickedTags,
    };

    /// <summary>How many filters of the panel are on. The text box beside it is not one.</summary>
    public int ActiveCount
    {
        get
        {
            var filter = Current;
            object?[] picked =
            [
                filter.Kind, filter.Genre, filter.Actor, filter.Director, filter.Decade, filter.MinRating, filter.Runtime,
                filter.Language, filter.DownloadedOnly ? true : null, filter.Seen,
            ];
            return picked.Count(value => value is not null) + filter.Tags.Count + (ShowHidden ? 1 : 0)
                + (ShowPartFilters && (MainOnly || SecondaryOnly) ? 1 : 0)
                + (HasVoteRange ? 1 : 0) + (MinimumOfMine is not null ? 1 : 0)
                + (IsAutoAdd && !string.IsNullOrWhiteSpace(Text) ? 1 : 0);
        }
    }

    public bool HasActive => ActiveCount > 0;

    public string ButtonText => ActiveCount is > 0 and var count
        ? string.Create(CultureInfo.InvariantCulture, $"{PanelName} ({count})")
        : PanelName;

    private string PanelName => IsAutoAdd ? "Auto-add" : "Filters";

    /// <summary>The picks of the panel. Setting them adds a pick this page's titles don't have to its list.</summary>
    public FilterPicks Picks
    {
        get => new(SelectedType, SelectedGenre, Actor, Director, SelectedDecade, SelectedRating, SelectedRuntime, SelectedLanguage,
            DownloadedOnly, Seen) { Tags = PickedTags };
        set
        {
            ArgumentNullException.ThrowIfNull(value);

            _quiet = true;
            Pick(value);
            _quiet = false;
            Raise();
        }
    }

    private void Pick(FilterPicks picks)
    {
        Genres = Keeping(Genres, picks.Genre);
        Decades = Keeping(Decades, picks.Decade);
        Languages = Keeping(Languages, picks.Language);
        SelectedType = picks.Type ?? Types[0];
        SelectedGenre = picks.Genre ?? Genres[0];
        Actor = picks.Actor;
        Director = picks.Director;
        SelectedDecade = picks.Decade ?? Decades[0];
        SelectedRating = picks.Rating ?? Ratings[0];
        SelectedRuntime = picks.Runtime ?? Runtimes[0];
        SelectedLanguage = picks.Language ?? Languages[0];
        DownloadedOnly = picks.DownloadedOnly;
        Seen = picks.Seen;
        PickTags(picks.Tags);
    }

    /// <summary>Takes the options of the titles now listed, keeping what is picked even if no title has it any more.</summary>
    public void Offer(FilterOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        _quiet = true;
        try
        {
            var genre = SelectedGenre;
            var decade = SelectedDecade;
            var language = SelectedLanguage;
            var actor = Actor;
            var director = Director;

            if (!Genres.SequenceEqual(options.Genres)) Genres = Keeping(options.Genres, genre);
            // A collection goes on asking for a person no title has any more.
            var actors = Keeping(options.Actors, IsAutoAdd ? Known(ActorNames, actor) : null);
            var directors = Keeping(options.Directors, IsAutoAdd ? Known(DirectorNames, director) : null);
            if (!ActorNames.SequenceEqual(actors)) ActorNames = actors;
            if (!DirectorNames.SequenceEqual(directors)) DirectorNames = directors;
            if (!Decades.SequenceEqual(options.Decades)) Decades = Keeping(options.Decades, decade);
            if (!Languages.SequenceEqual(options.Languages)) Languages = Keeping(options.Languages, language);

            SelectedGenre = genre ?? Genres[0];
            SelectedDecade = decade ?? Decades[0];
            SelectedLanguage = language ?? Languages[0];
            Actor = actor;
            Director = director;
            OfferTags(options.Tags);
        }
        finally
        {
            _quiet = false;
        }

        RaiseSummary();
    }

    [RelayCommand]
    private void PickSeen(SeenOption option) => Seen = option.Value;

    /// <summary>Lists what is online with the same picks. Null on a page that has online titles itself.</summary>
    public Action? FindOnline { get; init; }

    public bool CanFindOnline => FindOnline is not null;

    [RelayCommand]
    private void OpenOnline() => FindOnline?.Invoke();

    /// <summary>Turns every filter of the panel off. The text beside it stays.</summary>
    [RelayCommand]
    private void Clear()
    {
        _quiet = true;
        ShowHidden = false;
        if (IsAutoAdd) Text = "";
        if (ShowPartFilters) MainOnly = SecondaryOnly = false;
        if (ShowVoteFilter) MinimumVotesText = MaximumVotesText = null;
        SelectedMyRating = MyRatingChoices[0];
        Picks = FilterPicks.None;
    }

    partial void OnTextChanged(string? value) => Raise();

    partial void OnSelectedTypeChanged(FilterChoice? value) => Raise();

    partial void OnSelectedGenreChanged(FilterChoice? value) => Raise();

    partial void OnActorChanged(string? value) => Raise();

    partial void OnDirectorChanged(string? value) => Raise();

    partial void OnSelectedDecadeChanged(FilterChoice? value) => Raise();

    partial void OnSelectedRatingChanged(FilterChoice? value) => Raise();

    partial void OnSelectedRuntimeChanged(FilterChoice? value) => Raise();

    partial void OnSelectedLanguageChanged(FilterChoice? value) => Raise();

    partial void OnDownloadedOnlyChanged(bool value) => Raise();

    partial void OnShowHiddenChanged(bool value) => Raise();

    partial void OnSeenChanged(WatchState? value)
    {
        foreach (var option in SeenOptions) option.IsSelected = option.Value == value;
        Raise();
    }

    private void Raise()
    {
        if (_quiet) return;

        RaiseSummary();
        Changed?.Invoke();
    }

    private void RaiseSummary()
    {
        OnPropertyChanged(nameof(ActiveCount));
        OnPropertyChanged(nameof(HasActive));
        OnPropertyChanged(nameof(ButtonText));
        OnPropertyChanged(nameof(HasFilter));
        OnPropertyChanged(nameof(CanSaveNow));
        OnPropertyChanged(nameof(SaveProblem));
    }

    private static IReadOnlyList<FilterChoice> Keeping(IReadOnlyList<FilterChoice> options, FilterChoice? picked) =>
        picked?.Value is null || options.Contains(picked) ? options : [.. options, picked];

    internal static string? Known(IReadOnlyList<string> names, string? typed) =>
        string.IsNullOrWhiteSpace(typed)
            ? null
            : names.FirstOrDefault(n => string.Equals(n, typed.Trim(), StringComparison.OrdinalIgnoreCase));
}
