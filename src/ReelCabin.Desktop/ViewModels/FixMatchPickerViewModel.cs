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

/// <summary>One TMDB title the viewer can pick.</summary>
public sealed class MatchChoice(SearchCandidate candidate, RatingVisibility? ratings = null)
{
    public SearchCandidate Candidate { get; } = candidate;

    public string Name => Candidate.Name;

    /// <summary>"2019 · Movie · 8.1": year, kind and rating, whichever TMDB knows.</summary>
    public string Detail { get; } = DetailOf(candidate.Year, candidate.Kind, candidate.Rating, candidate.RatingFrom,
        ratings, candidate.TmdbRating, candidate.ImdbRating);

    /// <summary>The same line for any title: the picker's results and the candidates on the Needs review page.</summary>
    /// <param name="ratings">Which ratings are shown. Null shows all.</param>
    public static string DetailOf(
        int? year, TitleKind kind, double? rating, RatingSource? from = null, RatingVisibility? ratings = null,
        double? tmdb = null, double? imdb = null)
    {
        var shown = (ratings ?? RatingVisibility.All).Shown(RatingProjection.Of(rating, from, tmdb, imdb));
        return string.Join(" · ", new[]
        {
            year?.ToString(CultureInfo.InvariantCulture),
            kind == TitleKind.Movie ? "Movie" : "Show",
            shown.Count > 0
                ? shown[0].Value.ToString("0.0", CultureInfo.InvariantCulture)
                    + (shown[0].Icon is { } source ? " " + SourcePill.Name(source) : "")
                : null,
        }.Where(part => part is not null));
    }
}

/// <summary>What "Fix match" was answered with: a TMDB title, or no pick for matching automatically.</summary>
public sealed record MatchAnswer(SearchCandidate? Pick)
{
    /// <summary>Takes back the earlier pick and searches again.</summary>
    public static MatchAnswer Automatic { get; } = new((SearchCandidate?)null);
}

/// <summary>
/// The "Fix match" search: a box, a kind filter and the TMDB hits (online results only). It searches a short while
/// after the last keystroke, through a <see cref="BackgroundQuery"/>. Picking a result hands it to the page. The
/// kind filter only narrows the hits already found.
/// </summary>
[SuppressMessage("Design", "CA1001", Justification = "A cancellation source with no timer or linked token holds nothing to release.")]
public sealed partial class FixMatchPickerViewModel : ObservableObject
{
    public const int TypingPauseMs = 300;

    private readonly ISearchService _search;
    private readonly Func<SearchCandidate, Task> _pick;
    private readonly Action _cancel;
    private readonly Func<Task>? _automatic;
    private readonly RatingVisibility? _ratings;
    private readonly BackgroundQuery _query;
    private IReadOnlyList<SearchCandidate> _found = [];
    private OnlineState _state = OnlineState.TooShort;
    private MetadataProblem? _problem;
    private bool _searched;
    private CancellationTokenSource? _pause;
    private CancellationTokenSource? _searchCancel;

    /// <param name="automatic">Takes back the earlier pick. Null when the title wasn't picked by hand.</param>
    /// <param name="ratings">Which ratings the results show. Null shows all.</param>
    public FixMatchPickerViewModel(
        ISearchService search, ActivityHub hub, string query, TitleKind kind, Func<SearchCandidate, Task> pick, Action cancel,
        Func<Task>? automatic = null, RatingVisibility? ratings = null)
    {
        _ratings = ratings;
        _automatic = automatic;
        _search = search;
        _pick = pick;
        _cancel = cancel;
        _query = new BackgroundQuery(hub, "TMDB results");
        Query = query;
        Filter = kind == TitleKind.Movie ? MatchFilter.Movies : MatchFilter.Shows;
        _ = SearchAsync();
    }

    [ObservableProperty]
    public partial string Query { get; set; } = "";

    [ObservableProperty]
    public partial MatchFilter Filter { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<MatchChoice> Results { get; private set; } = [];

    /// <summary>Why there is nothing to pick ("No matches", "Offline", ...). Null while there are results or before the first search.</summary>
    [ObservableProperty]
    public partial string? Message { get; private set; }

    public bool CanMatchAutomatically => _automatic is not null;

    public IReadOnlyList<MatchFilter> Filters { get; } = [MatchFilter.All, MatchFilter.Movies, MatchFilter.Shows];

    public static string FilterText(MatchFilter filter) => filter switch
    {
        MatchFilter.Movies => "Movies",
        MatchFilter.Shows => "Shows",
        _ => "All",
    };

    partial void OnQueryChanged(string value)
    {
        _pause?.Cancel();
        _pause = new CancellationTokenSource();
        _ = SearchAfterPauseAsync(_pause.Token);
    }

    partial void OnFilterChanged(MatchFilter value) => Show();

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

    /// <summary>Searches TMDB for the text now. The task ends once the results are shown (or dropped for a newer search).</summary>
    public Task SearchAsync()
    {
        _pause?.Cancel();
        _searchCancel?.Cancel(); // a newer search makes the one in flight pointless: stop its request
        var cancel = _searchCancel = new CancellationTokenSource();
        var text = Query;
        return _query.RunAsync(
            _ => _search.SearchAsync(text, cancel.Token),
            results =>
            {
                _found = results.Online.Select(o => o.Candidate).ToList();
                _state = results.State;
                _problem = results.Failure;
                _searched = true;
                Show();
            });
    }

    private void Show()
    {
        if (!_searched) return;

        var shown = _found.Where(c => Filter switch
        {
            MatchFilter.Movies => c.Kind == TitleKind.Movie,
            MatchFilter.Shows => c.Kind == TitleKind.Show,
            _ => true,
        }).Select(c => new MatchChoice(c, _ratings)).ToList();
        Results = shown;
        Message = shown.Count > 0 ? null : _state switch
        {
            OnlineState.Ok => "No matches",
            OnlineState.Offline => "Connect to the internet to search",
            OnlineState.TooShort => "Type to search",
            _ => ProblemText.Line(_problem ?? new MetadataProblem(UnavailableReason.ServerError)),
        };
    }

    [RelayCommand]
    private Task PickAsync(MatchChoice? choice) => choice is null ? Task.CompletedTask : _pick(choice.Candidate);

    [RelayCommand]
    private Task MatchAutomaticallyAsync()
    {
        if (_automatic is null) return Task.CompletedTask;

        StopSearching();
        return _automatic();
    }

    [RelayCommand]
    private void Cancel()
    {
        StopSearching();
        _cancel();
    }

    private void StopSearching()
    {
        _pause?.Cancel();
        _searchCancel?.Cancel();
        _query.Discard(); // the cancelled request is not a failure to report
    }
}
