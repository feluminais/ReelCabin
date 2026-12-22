using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Desktop.Controls;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.ViewModels;

public enum MatchFilter { All, Movies, Shows }

/// <summary>What "Fix match" is opened for.</summary>
/// <param name="Name">The text the search starts with.</param>
/// <param name="Kind">The kind the search starts on.</param>
/// <param name="File">The file being matched, or what stands for several. Null when nothing names it.</param>
/// <param name="Year">The year in the file's name: titles of that year are listed first.</param>
/// <param name="Automatic">Offers to take back an earlier pick.</param>
public sealed record MatchQuestion(string Name, TitleKind Kind, string? File = null, int? Year = null, bool Automatic = false);

/// <summary>
/// One title the viewer can pick, with what helps to recognise it. The poster, the people and the length arrive after the
/// search's own answer.
/// </summary>
public sealed partial class MatchChoice : ObservableObject
{
    private const int MaxCast = 4;
    private const int MaxDirectors = 2;
    private const int MaxGenres = 2;

    private readonly RatingVisibility? _ratings;

    public MatchChoice(SearchCandidate candidate, RatingVisibility? ratings = null)
    {
        Candidate = candidate;
        _ratings = ratings;
        Detail = DetailOf(candidate.Year, candidate.Kind, candidate.Rating, candidate.RatingFrom, ratings, candidate.TmdbRating, candidate.ImdbRating);
        Overview = Text(candidate.Overview);
    }

    public SearchCandidate Candidate { get; }

    public string Name => Candidate.Name;

    /// <summary>The name in the title's own language, where it has another.</summary>
    public string? OriginalName =>
        string.Equals(Candidate.OriginalName, Candidate.Name, StringComparison.OrdinalIgnoreCase) ? null : Text(Candidate.OriginalName);

    /// <summary>"2019 · Movie · 8.1", and "2008–2013 · Show · 5 seasons, 62 episodes · Drama · 8.9" once the details are there.</summary>
    [ObservableProperty]
    public partial string Detail { get; private set; }

    [ObservableProperty]
    public partial string? Overview { get; private set; }

    /// <summary>"Al Pacino, Robert De Niro · Director: Michael Mann". Null until the details are there.</summary>
    [ObservableProperty]
    public partial string? People { get; private set; }

    /// <summary>The cached poster file, once found. Null shows the placeholder.</summary>
    [ObservableProperty]
    public partial string? PosterLocalPath { get; internal set; }

    [ObservableProperty]
    public partial bool IsSelected { get; internal set; }

    /// <summary>The poster was asked for. Taken back when the request was cancelled.</summary>
    internal bool PosterAsked { get; set; }

    /// <summary>The source answered about this title, even if with nothing.</summary>
    internal bool DetailsAsked { get; set; }

    internal void Apply(TitleDetails details)
    {
        var facts = details.Facts;
        var genres = string.Join(", ", (facts?.Genres ?? []).Take(MaxGenres));
        Detail = Join(
            TitleViewModel.YearOf(details.Year ?? Candidate.Year, details.EndYear),
            KindText(details.Kind),
            details.Kind == TitleKind.Movie ? TitleViewModel.LengthOf(details.Kind, details.RuntimeMin ?? facts?.RuntimeMin) : ExtentOf(details),
            Text(genres),
            RatingText(details.Rating, details.RatingFrom, _ratings, details.TmdbRating, details.ImdbRating));
        Overview = Text(details.Overview) ?? Overview;

        var cast = details.Cast?.Select(c => c.Name) ?? facts?.Cast.Select(p => p.Name) ?? [];
        var directors = string.Join(", ", (facts?.Directors ?? []).Take(MaxDirectors).Select(p => p.Name));
        var lead = details.Kind == TitleKind.Movie ? "Director" : "Creator";
        People = Text(Join(Text(string.Join(", ", cast.Take(MaxCast))), directors.Length == 0 ? null : $"{lead}: {directors}"));
    }

    /// <summary>The same line for any title: the picker's results and the candidates on the Needs review page.</summary>
    /// <param name="ratings">Which ratings are shown. Null shows all.</param>
    public static string DetailOf(
        int? year, TitleKind kind, double? rating, RatingSource? from = null, RatingVisibility? ratings = null,
        double? tmdb = null, double? imdb = null) =>
        Join(year?.ToString(CultureInfo.InvariantCulture), KindText(kind), RatingText(rating, from, ratings, tmdb, imdb));

    private static string KindText(TitleKind kind) => kind == TitleKind.Movie ? "Movie" : "Show";

    private static string? RatingText(double? rating, RatingSource? from, RatingVisibility? ratings, double? tmdb, double? imdb)
    {
        var shown = (ratings ?? RatingVisibility.All).Shown(RatingProjection.Of(rating, from, tmdb, imdb));
        return shown.Count == 0 ? null
            : shown[0].Value.ToString("0.0", CultureInfo.InvariantCulture) + (shown[0].Icon is { } source ? " " + SourcePill.Name(source) : "");
    }

    // "5 seasons, 62 episodes". Season 0 holds the specials.
    private static string? ExtentOf(TitleDetails show)
    {
        var seasons = show.SeasonNumbers.Count(n => n > 0);
        var parts = new List<string>(2);
        if (seasons > 0) parts.Add(Plural.Of(seasons, "season"));
        if (show.Facts?.EpisodeCount is { } episodes and > 0) parts.Add(Plural.Of(episodes, "episode"));
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    private static string Join(params string?[] parts) => string.Join(" · ", parts.Where(part => part is not null));

    private static string? Text(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;
}

/// <summary>What "Fix match" was answered with: a title, or no pick for matching automatically.</summary>
public sealed record MatchAnswer(SearchCandidate? Pick, bool ShowOnly = false)
{
    /// <summary>Takes back the earlier pick and searches again.</summary>
    public static MatchAnswer Automatic { get; } = new((SearchCandidate?)null);
}

/// <summary>
/// The "Fix match" window: a box, a kind filter and the titles found online. It searches a short while after the last
/// keystroke, through a <see cref="BackgroundQuery"/>, and shows what the search returned at once. The rows in view then
/// get their posters, and after a pause their people and length, which take a request a title. Nothing more is asked
/// once the text changes, the window closes or the source says it can't answer.
/// </summary>
[SuppressMessage("Design", "CA1001", Justification = "A cancellation source with no timer or linked token holds nothing to release.")]
public sealed partial class FixMatchPickerViewModel : ObservableObject
{
    public const int TypingPauseMs = 300;

    /// <summary>How long results stand before their details are asked for, so typing on costs no requests.</summary>
    public const int DetailsPauseMs = 400;

    private readonly ISearchService _search;
    private readonly PosterLoader _posters;
    private readonly ActivityHub _hub;
    private readonly MatchQuestion _question;
    private readonly Action<MatchAnswer?> _answer;
    private readonly RatingVisibility? _ratings;
    private readonly BackgroundQuery _query;

    // A title found again keeps its row, with what was loaded for it.
    private readonly Dictionary<(int TmdbId, TitleKind Kind), MatchChoice> _known = [];
    private (int First, int Last) _inView = (0, -1);
    private CancellationTokenSource? _pause;
    private CancellationTokenSource _rows = new();
    private bool _unreachable;

    /// <param name="answer">Told once what was picked, or null when cancelled.</param>
    /// <param name="ratings">Which ratings the results show. Null shows all.</param>
    public FixMatchPickerViewModel(
        ISearchService search, PosterLoader posters, ActivityHub hub, MatchQuestion question, Action<MatchAnswer?> answer,
        RatingVisibility? ratings = null)
    {
        _search = search;
        _posters = posters;
        _hub = hub;
        _question = question;
        _answer = answer;
        _ratings = ratings;
        _query = new BackgroundQuery(hub, "the titles found");
        Query = question.Name;
        Filter = question.Kind == TitleKind.Movie ? MatchFilter.Movies : MatchFilter.Shows; // the change searches
    }

    /// <summary>What is being matched: the file, or the title's name.</summary>
    public string Subject => _question.File ?? _question.Name;

    [ObservableProperty]
    public partial string Query { get; set; } = "";

    [ObservableProperty]
    public partial MatchFilter Filter { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<MatchChoice> Results { get; private set; } = [];

    /// <summary>The row Enter and "Use this" take. Null while there are no results.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PickSelectedCommand))]
    [NotifyPropertyChangedFor(nameof(CanKeepUnderShow))]
    public partial MatchChoice? Selected { get; private set; }

    public bool CanKeepUnderShow => Selected?.Candidate.Kind == TitleKind.Show;

    [RelayCommand]
    private void KeepUnderShow()
    {
        if (Selected is { Candidate.Kind: TitleKind.Show } choice) Answer(new MatchAnswer(choice.Candidate, ShowOnly: true));
    }

    /// <summary>Why there is nothing to pick ("No matches", "Offline", ...). Null while there are results.</summary>
    [ObservableProperty]
    public partial string? Message { get; private set; }

    /// <summary>The results are for an older text.</summary>
    public bool IsSearching { get; private set; }

    /// <summary>The details being asked for, for tests.</summary>
    internal Task Details { get; private set; } = Task.CompletedTask;

    public bool CanMatchAutomatically => _question.Automatic;

    public IReadOnlyList<MatchFilter> Filters { get; } = [MatchFilter.All, MatchFilter.Movies, MatchFilter.Shows];

    // ---- Search ----

    partial void OnQueryChanged(string value)
    {
        IsSearching = true;
        StopRows();
        _pause?.Cancel();
        _pause = new CancellationTokenSource();
        _ = SearchAfterPauseAsync(_pause.Token);
    }

    partial void OnFilterChanged(MatchFilter value) => _ = SearchAsync();

    private async Task SearchAfterPauseAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(TypingPauseMs, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        await SearchAsync();
    }

    /// <summary>Searches for the text now. The task ends once the results are shown (or dropped for a newer search).</summary>
    public Task SearchAsync()
    {
        _pause?.Cancel();
        StopRows();
        IsSearching = true;
        var text = Query.Trim();
        if (text.Length == 0)
        {
            _query.Discard();
            Show([], "Type to search", text);
            return Task.CompletedTask;
        }

        if (Results.Count == 0) Message = "Searching…";
        TitleKind? kind = Filter switch
        {
            MatchFilter.Movies => TitleKind.Movie,
            MatchFilter.Shows => TitleKind.Show,
            _ => null,
        };
        return _query.RunAsync(
            ct => _search.SearchTitlesAsync(text, kind, ct),
            found =>
            {
                var titles = found.Value ?? [];
                Show(titles, titles.Count > 0 ? null : found.Problem switch
                {
                    { Reason: UnavailableReason.Offline } => "Connect to the internet to search",
                    { } problem => ProblemText.Line(problem),
                    null => "No matches",
                }, text);
            });
    }

    private void Show(IReadOnlyList<SearchCandidate> titles, string? message, string searched)
    {
        // A search that lands after newer text was typed still shows, but Enter searches for the text instead of
        // taking one of its results.
        IsSearching = searched != Query.Trim();
        _unreachable = false;
        _inView = (0, -1);
        if (_question.Year is { } year) titles = titles.OrderByDescending(t => t.Year == year).ToList();
        Results = titles.Select(ChoiceOf).ToList();
        Message = message;
        Select(Results.FirstOrDefault());
    }

    private MatchChoice ChoiceOf(SearchCandidate title)
    {
        if (!_known.TryGetValue((title.TmdbId, title.Kind), out var choice))
            _known[(title.TmdbId, title.Kind)] = choice = new MatchChoice(title, _ratings);
        return choice;
    }

    // ---- The rows in view ----

    /// <summary>Loads what the rows in view still lack. The view calls it when its results or its scroll position change.</summary>
    public void ShowRows(int first, int last)
    {
        _inView = (first, last);
        foreach (var choice in InView()) _ = LoadPosterAsync(choice, _rows.Token);
        if (Details.IsCompleted) Details = AskDetailsAsync(_rows.Token);
    }

    private IEnumerable<MatchChoice> InView() => Results.Skip(_inView.First).Take(_inView.Last - _inView.First + 1);

    private void StopRows()
    {
        _rows.Cancel();
        _rows = new CancellationTokenSource();
        Details = Task.CompletedTask;
    }

    private async Task LoadPosterAsync(MatchChoice choice, CancellationToken ct)
    {
        if (choice.PosterAsked || choice.Candidate.PosterPath is not { } path) return;

        choice.PosterAsked = true;
        try
        {
            choice.PosterLocalPath = await _posters.LoadAsync(path, ct);
        }
        catch (OperationCanceledException)
        {
            choice.PosterAsked = false;
        }
    }

    // One title at a time, the selected one first, then down the rows in view at that moment.
    private async Task AskDetailsAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(DetailsPauseMs, ct);
            while (!_unreachable && NextUnasked() is { } choice)
            {
                var title = choice.Candidate;
                var answer = await Task.Run(() => _search.GetDetailsWithCastAsync(title.TmdbId, title.Kind, ct), ct);
                if (ct.IsCancellationRequested) return;

                if (answer.Value is { } details) choice.Apply(details);
                // Only an error about this one title leaves the others worth asking about.
                _unreachable = answer is { Value: null, Problem.Reason: not (UnavailableReason.ServerError or UnavailableReason.NotFound) };
                choice.DetailsAsked = !_unreachable;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            _unreachable = true;
            _hub.Log(ActivityLevel.Warning, $"Couldn't load a title's details: {e.Message}");
        }
    }

    private MatchChoice? NextUnasked() =>
        InView().OrderByDescending(c => c.IsSelected).FirstOrDefault(c => !c.DetailsAsked);

    // ---- Pick ----

    public void Select(MatchChoice? choice)
    {
        if (Selected is { } old) old.IsSelected = false;
        Selected = choice;
        if (choice is not null) choice.IsSelected = true;
    }

    /// <summary>The selected row's place in the list, or -1.</summary>
    public int SelectedIndex => Selected is null ? -1 : Results.ToList().IndexOf(Selected);

    [RelayCommand]
    private void MoveDown() => Move(1);

    [RelayCommand]
    private void MoveUp() => Move(-1);

    private void Move(int by)
    {
        if (Results.Count > 0) Select(Results[(SelectedIndex + by + Results.Count) % Results.Count]);
    }

    /// <summary>Enter. While the results are for an older text it searches instead of picking one of those.</summary>
    [RelayCommand]
    private Task EnterAsync()
    {
        if (IsSearching) return SearchAsync();

        PickSelected();
        return Task.CompletedTask;
    }

    [RelayCommand(CanExecute = nameof(HasSelected))]
    private void PickSelected()
    {
        if (Selected is { } choice) Answer(new MatchAnswer(choice.Candidate));
    }

    private bool HasSelected => Selected is not null;

    [RelayCommand]
    private void MatchAutomatically() => Answer(MatchAnswer.Automatic);

    [RelayCommand]
    private void Cancel() => Answer(null);

    /// <summary>Escape peels one layer: the typed text first, then the window.</summary>
    [RelayCommand]
    private void Escape()
    {
        if (Query.Length > 0) Query = "";
        else Cancel();
    }

    private void Answer(MatchAnswer? answer)
    {
        Stop();
        _answer(answer);
    }

    /// <summary>The window closed: nothing is asked for any more.</summary>
    public void Stop()
    {
        _pause?.Cancel();
        StopRows();
        _query.Discard(); // the cancelled request is not a failure to report
    }
}
