using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Parsing;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>One TMDB title the library guessed for a file. The rating and poster arrive later, from TMDB, when it answers.</summary>
public sealed partial class ReviewCandidateViewModel : ObservableObject
{
    private readonly ReviewViewModel _page;
    private readonly ReviewRowViewModel _row;

    internal ReviewCandidateViewModel(ReviewCandidate candidate, ReviewRowViewModel row, ReviewViewModel page)
    {
        Candidate = candidate;
        _row = row;
        _page = page;
        Detail = MatchChoice.DetailOf(candidate.Year, candidate.Kind, null);
    }

    public ReviewCandidate Candidate { get; }

    public string Name => Candidate.Name;

    public bool CanKeepUnderShow => Candidate.Kind == TitleKind.Show && _row.Item.KnownShow is null;

    [RelayCommand]
    private Task KeepUnderShowAsync() => _page.KeepUnderShowAsync(_row, Candidate.TmdbId, Candidate.Name);

    internal (int TmdbId, TitleKind Kind) Key => (Candidate.TmdbId, Candidate.Kind);

    /// <summary>"1995 · Movie · 8.3": year and kind from the library, the rating once TMDB has told.</summary>
    [ObservableProperty]
    public partial string Detail { get; private set; }

    /// <summary>The cached poster file, once found. Null shows the placeholder.</summary>
    [ObservableProperty]
    public partial string? PosterLocalPath { get; private set; }

    internal string? PosterPath { get; private set; }

    /// <summary>TMDB's answer has been applied.</summary>
    internal bool HasInfo { get; private set; }

    internal void Apply(OnlineInfo info)
    {
        HasInfo = true;
        ShowDetail(info);
        PosterPath = info.PosterPath;
    }

    /// <summary>Writes the line again: other ratings may be switched on now.</summary>
    internal void ShowDetail(OnlineInfo info) =>
        Detail = MatchChoice.DetailOf(Candidate.Year, Candidate.Kind, info.Rating, info.RatingFrom, _page.VisibleRatings,
            info.TmdbRating, info.ImdbRating);

    internal void ShowPoster(string? localPath) => PosterLocalPath = localPath;

    [RelayCommand]
    private Task PickAsync() => _page.PickAsync(_row, Candidate.TmdbId, Candidate.Kind);
}

/// <summary>What TMDB said about a candidate.</summary>
internal sealed record OnlineInfo(double? Rating, string? PosterPath, RatingSource? RatingFrom, double? TmdbRating, double? ImdbRating);

/// <summary>One file waiting for a decision: where it is, what the name says and its best guesses.</summary>
public sealed partial class ReviewRowViewModel : ObservableObject
{
    public const int CandidateLimit = 3;

    private readonly ReviewViewModel _page;

    internal ReviewRowViewModel(ReviewItem item, ReviewViewModel page)
    {
        Item = item;
        _page = page;
        Candidates = item.Candidates.Take(CandidateLimit).Select(c => new ReviewCandidateViewModel(c, this, page)).ToList();
        Summary = SummaryOf(item);
    }

    internal ReviewItem Item { get; }

    public int FileId => Item.FileId;

    /// <summary>The path inside the library folder.</summary>
    public string Path => Item.RelPath;

    public bool HasKnownShow => Item.KnownShow is not null;

    public string LeaveHint => Item.KnownShow is { } show
        ? $"Keep in Other files under {show}" : "Keep in the library under the file name";

    [RelayCommand]
    private Task KeepSeparateAsync() => _page.LeaveUnmatchedAsync(this, separate: true);

    /// <summary>"Mystery S01E02", or "Heat (1995)": what the file name says it is.</summary>
    public string Summary { get; }

    public IReadOnlyList<ReviewCandidateViewModel> Candidates { get; }

    public bool HasCandidates => Candidates.Count > 0;

    /// <summary>A short message under the file ("Connect to the internet to fix this match").</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    public partial string? Notice { get; internal set; }

    public bool HasNotice => Notice is not null;

    /// <summary>Whether a refreshed list can keep this row for the new record.</summary>
    internal bool Matches(ReviewItem item) =>
        Item.FileId == item.FileId && Item.ReviewTitleId == item.ReviewTitleId && Item.KnownShow == item.KnownShow
        && Item.RelPath == item.RelPath && Item.ParsedTitle == item.ParsedTitle
        && Item.Candidates.Take(CandidateLimit).SequenceEqual(item.Candidates.Take(CandidateLimit));

    [RelayCommand]
    private Task SearchAsync() => _page.SearchAsync(this);

    [RelayCommand]
    private Task PlayAsync() => _page.PlayAsync(this);

    [RelayCommand]
    private Task LeaveUnmatchedAsync() => _page.LeaveUnmatchedAsync(this);

    [RelayCommand]
    private Task NotMediaAsync() => _page.NotMediaAsync(this);

    private static string SummaryOf(ReviewItem item)
    {
        if (item.Kind == MediaKind.Episode && EpisodeLabel(item) is { } label) return $"{item.ParsedTitle} {label}".TrimStart();

        return item.Year is { } year ? $"{item.ParsedTitle} ({year.ToString(CultureInfo.InvariantCulture)})" : item.ParsedTitle;
    }

    // "S01E02", "S01E02-E03", "S01" or "E05": whatever the file name gave.
    private static string? EpisodeLabel(ReviewItem item)
    {
        static string Two(int number) => number.ToString("00", CultureInfo.InvariantCulture);

        var season = item.Season is { } s ? "S" + Two(s) : "";
        var episodes = item.Episodes.Count switch
        {
            0 => "",
            1 => "E" + Two(item.Episodes[0]),
            _ => $"E{Two(item.Episodes[0])}-E{Two(item.Episodes[^1])}",
        };
        var label = season + episodes;
        return label.Length == 0 ? null : label;
    }
}

/// <summary>The files of one show folder (one decision for all of them), or the files that sit on their own.</summary>
public sealed class ReviewGroup : ObservableObject
{
    internal ReviewGroup(string? header)
    {
        Header = header;
        Rows.CollectionChanged += (_, _) => OnPropertyChanged(nameof(CountText));
    }

    /// <summary>The show folder. Null for files that belong to no show folder.</summary>
    public string? Header { get; }

    public bool HasHeader => Header is not null;

    /// <summary>Kept across refreshes: a refresh adds and removes rows, it does not rebuild them.</summary>
    public ObservableCollection<ReviewRowViewModel> Rows { get; } = [];

    public string CountText => Plural.Of(Rows.Count, "file");
}

/// <summary>
/// Needs review: the files the app could not identify with confidence, each with its best guesses, a search, "Leave
/// unmatched" and "Not a movie or show". Episodes of one show folder are listed together, because one pick covers them all: the
/// library stores a rule for the folder and puts its other waiting files back in the identification queue.
/// Every library read goes through a <see cref="BackgroundQuery"/>.
/// </summary>
[SuppressMessage("Design", "CA1001", Justification = "A cancellation source with no timer or linked token holds nothing to release.")]
public sealed partial class ReviewViewModel : PageViewModel
{
    /// <summary>How many of the first rows get a rating and poster from TMDB.</summary>
    public const int EnrichRowLimit = 30;

    private readonly TitleServices _s;
    private readonly BackgroundQuery _query;
    private readonly BackgroundQuery _details;
    private readonly Dictionary<(int TmdbId, TitleKind Kind), OnlineInfo> _online = [];
    private readonly HashSet<(int TmdbId, TitleKind Kind)> _unanswered = [];
    private readonly Dictionary<string, ReviewGroup> _groups = new(StringComparer.OrdinalIgnoreCase);
    private ReviewGroup? _loose;
    private IReadOnlyDictionary<int, ReviewRowViewModel> _rows = new Dictionary<int, ReviewRowViewModel>();
    private CancellationTokenSource _lifetime = new();
    private bool _enriching;
    private bool _picking;

    /// <param name="notice">The message with Undo that the main window shows. A page of its own gets its own.</param>
    public ReviewViewModel(TitleServices services, UndoNoticeViewModel? notice = null)
        : base("Needs review")
    {
        _s = services;
        Notice = notice ?? new UndoNoticeViewModel();
        _query = new BackgroundQuery(services.Hub, "Needs review");
        _details = new BackgroundQuery(services.Hub, "TMDB details");
    }

    internal RatingVisibility VisibleRatings => _s.VisibleRatings;

    /// <summary>Says how many files a folder match matched, with an Undo.</summary>
    public UndoNoticeViewModel Notice { get; }

    public string EmptyText => "Nothing to review";

    /// <summary>The groups in order, each with its rows. The objects stay the same across refreshes.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty))]
    public partial IReadOnlyList<ReviewGroup> Groups { get; private set; } = [];

    /// <summary>What the list shows, flat so it can be virtualized: a <see cref="ReviewGroup"/> for each header, then its rows.</summary>
    public ObservableCollection<object> Items { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty))]
    public partial bool IsLoaded { get; private set; }

    public bool ShowEmpty => IsLoaded && Groups.Count == 0;

    /// <summary>What the last pick set in motion ("Saved for Mystery. Identifying 19 more files."). Null when there is nothing to add.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHint))]
    public partial string? Hint { get; private set; }

    public bool HasHint => Hint is not null;

    /// <summary>The identification run the last pick started. It ends with the queue.</summary>
    public Task Identification { get; private set; } = Task.CompletedTask;

    /// <summary>The run that looks up ratings and posters of the listed candidates. It ends when none is left to ask about.</summary>
    public Task Enrichment { get; private set; } = Task.CompletedTask;

    // The page is costly to load on a big library and the sidebar badge counts on its own, so it loads when opened.
    public override bool RefreshesWhileHidden => false;

    public override void Opened()
    {
        if (_lifetime.IsCancellationRequested) _lifetime = new CancellationTokenSource();
        _unanswered.Clear(); // reopening is the retry for titles TMDB could not answer
        ArriveAfter(IsLoaded, LoadAsync(checkDisk: true));
    }

    public override void Closed() => _lifetime.Cancel();

    public override Task RefreshAsync() => LoadAsync(checkDisk: false);

    private Task LoadAsync(bool checkDisk) =>
        _query.RunAsync(
            () =>
            {
                if (checkDisk) _s.Owner?.MarkMissingReviewFiles();
                return _s.Library.NeedsReview();
            },
            items =>
            {
                Apply(items);
                IsLoaded = true;
            });

    private void Apply(IReadOnlyList<ReviewItem> items)
    {
        var rows = new Dictionary<int, ReviewRowViewModel>();
        var wanted = new Dictionary<ReviewGroup, List<ReviewRowViewModel>>();
        var order = new List<ReviewGroup>();
        foreach (var item in items)
        {
            _rows.TryGetValue(item.FileId, out var old);
            var row = old is not null && old.Matches(item) ? old : new ReviewRowViewModel(item, this);
            if (old is not null && !ReferenceEquals(old, row))
            {
                row.Notice = old.Notice;
            }

            rows[item.FileId] = row;
            var group = GroupFor(item.ShowFolder);
            if (!wanted.TryGetValue(group, out var list))
            {
                wanted[group] = list = [];
                order.Add(group);
            }

            list.Add(row);
        }

        _rows = rows;

        // Everything below keeps the objects it can: a removal takes one row out of the collections, and the list
        // control only drops that one item instead of rebuilding.
        order = order.Where(g => g.HasHeader).Concat(order.Where(g => !g.HasHeader)).ToList(); // files without a show folder last
        foreach (var group in _groups.Values.Concat(_loose is null ? [] : [_loose]).ToList())
        {
            if (wanted.ContainsKey(group)) continue;

            group.Rows.Clear();
            if (group.HasHeader) _groups.Remove(group.Header!);
            else _loose = null;
        }

        foreach (var (group, list) in wanted) CollectionSync.Sync(group.Rows, list);
        if (!Groups.SequenceEqual(order, ReferenceEqualityComparer.Instance)) Groups = order;

        var flat = new List<object>();
        foreach (var group in order)
        {
            if (group.HasHeader) flat.Add(group);
            flat.AddRange(group.Rows);
        }

        CollectionSync.Sync(Items, flat);
        StartEnrichment();
    }

    private ReviewGroup GroupFor(string? showFolder)
    {
        if (showFolder is null) return _loose ??= new ReviewGroup(null);
        if (!_groups.TryGetValue(showFolder, out var group)) _groups[showFolder] = group = new ReviewGroup(showFolder);
        return group;
    }

    // ---- Search ----

    // In the Fix match window, which starts from what the file name says.
    internal async Task SearchAsync(ReviewRowViewModel row)
    {
        Hint = null;
        row.Notice = null;
        if (MatchProblems.Of(_s.Hub.Current) is { } problem)
        {
            row.Notice = problem;
            return;
        }

        var item = row.Item;
        var question = new MatchQuestion(item.ParsedTitle, item.Kind == MediaKind.Movie ? TitleKind.Movie : TitleKind.Show, item.RelPath, item.Year);
        if (await _s.Dialogs.ChooseMatch(question) is not { Pick: { } choice } answer) return;
        if (answer.ShowOnly)
        {
            await KeepUnderShowAsync(row, choice.TmdbId, choice.Name);
            return;
        }

        // A refresh while the window was open may have replaced the row.
        await PickAsync(_rows.GetValueOrDefault(row.FileId, row), choice.TmdbId, choice.Kind);
    }

    internal async Task KeepUnderShowAsync(ReviewRowViewModel row, int tmdbId, string name)
    {
        if (_picking) return;
        _picking = true;
        try
        {
            await Task.Run(() => _s.Edits.KeepUnderShowAsync(row.FileId, tmdbId, CancellationToken.None));
            Notice.Show($"Kept in Other files under {name}.", () => UndoPickAsync([row.FileId]));
            await RefreshAsync();
        }
        catch (Exception e)
        {
            _s.Hub.Log(ActivityLevel.Error, $"Couldn't keep the file under {name}: {e.Message}");
            row.Notice = "Couldn't save the match.";
        }
        finally
        {
            _picking = false;
        }
    }

    // ---- Pick ----

    // A show that would match more waiting files of the folder is previewed in the Match folder dialog, and the files
    // confirmed there are matched at once. Otherwise the library stores the match and, for an episode in a show folder,
    // a rule that puts the folder's other waiting files back in the queue. Identification then applies the rule. So the
    // siblings leave the list as soon as the fix is stored, and the hint counts them.
    internal async Task PickAsync(ReviewRowViewModel row, int tmdbId, TitleKind kind)
    {
        Hint = null;
        row.Notice = null;
        if (_picking) return; // one question at a time

        var before = _rows.Count;
        var folder = row.Item.ShowFolder;
        string? matched = null;

        _picking = true;
        try
        {
            var proposal = kind == TitleKind.Show
                ? await Task.Run(() => _s.Edits.ProposeFolderMatchAsync(row.FileId, tmdbId, CancellationToken.None))
                : null;
            if (proposal is { CoversMore: true })
            {
                if (await _s.ConfirmFolderMatch(proposal) is not { } chosen) return;

                var files = await Task.Run(() => _s.Edits.ApplyFolderMatchAsync(chosen, CancellationToken.None));
                matched = $"Matched {Plural.Of(files.Count, "file")} to {chosen.ShowName}.";
                Notice.Show(matched, () => UndoPickAsync(files));
            }
            else
            {
                await Task.Run(() => _s.Edits.FixMatchAsync(row.FileId, tmdbId, kind, CancellationToken.None));
            }
        }
        catch (MetadataUnavailableException e)
        {
            row.Notice = MatchProblems.Of(e.Problem);
            return;
        }
        catch (Exception e)
        {
            // The row keeps to plain words. The log has the database's or the network's own.
            _s.Hub.Log(ActivityLevel.Error, $"Couldn't fix the match: {e.Message}");
            row.Notice = "Couldn't fix the match.";
            return;
        }
        finally
        {
            _picking = false;
        }

        Identification = MatchMover.IdentifyRestAsync(_s);
        await RefreshAsync();

        var followed = before - _rows.Count - 1;
        // A folder match says what it matched in the Undo notice.
        Hint = matched is null && folder is not null && followed > 0 ? $"Saved for {folder}. Identifying {Plural.Of(followed, "more file")}." : null;
    }

    // The files go back to identification, which puts those it still can't decide back on this page.
    private async Task UndoPickAsync(IReadOnlyList<int> files)
    {
        Hint = null;
        try
        {
            await Task.Run(() => _s.Edits.ForgetFileMatches(files));
        }
        catch (Exception e)
        {
            _s.Hub.Log(ActivityLevel.Error, $"Couldn't undo the change: {e.Message}");
            return;
        }

        Identification = MatchMover.IdentifyRestAsync(_s);
        await RefreshAsync();
    }

    // ---- Play ----

    // To see what a file is before deciding, so no progress is kept. The launcher logs a failed start and ignores a
    // start while another is starting.
    internal Task PlayAsync(ReviewRowViewModel row) => _s.Launcher.PreviewAsync(row.FileId);

    // ---- Leave unmatched ----

    internal async Task LeaveUnmatchedAsync(ReviewRowViewModel row, bool separate = false)
    {
        Hint = null;
        row.Notice = null;
        if (_picking) return;
        _picking = true;
        var item = row.Item;
        IReadOnlyList<int> files;
        try
        {
            int[] include = [];
            if (!separate && item.Kind == MediaKind.Episode && item.ReviewTitleId is { } show)
            {
                var others = _rows.Values.Where(r => r.FileId != row.FileId && r.Item.Kind == MediaKind.Episode
                    && r.Item.ReviewTitleId == show).Select(r => r.FileId).ToArray();
                if (others.Length > 0)
                {
                    if (!_s.UnmatchedChoices.TryGetValue(show, out var saved)
                        || _s.Time.GetElapsedTime(saved.Since) >= TimeSpan.FromMinutes(10))
                    {
                        if (await _s.ConfirmUnmatched(item, others.Length + 1) is not { } choice) return;
                        saved = (choice.All, _s.Time.GetTimestamp());
                        if (choice.Remember) _s.UnmatchedChoices[show] = saved;
                    }

                    if (saved.All) include = others;
                }
            }

            files = await Task.Run(() => _s.Edits.LeaveUnmatched(row.FileId, include, separate));
        }
        catch (Exception e)
        {
            _s.Hub.Log(ActivityLevel.Error, $"Couldn't leave the file unmatched: {e.Message}");
            row.Notice = "Couldn't leave it unmatched.";
            return;
        }
        finally
        {
            _picking = false;
        }

        if (files.Count == 0)
        {
            await RefreshAsync();
            return;
        }

        var what = files.Count > 1 ? Plural.Of(files.Count, "file")
            : string.IsNullOrWhiteSpace(item.ParsedTitle) ? item.FileName
            : item.ParsedTitle;
        var message = !separate && item.KnownShow is { } known
            ? $"Kept {Plural.Of(files.Count, "file")} in Other files under {known}."
            : $"Kept {what} in {(item.Kind == MediaKind.Episode ? "Shows" : "Movies")} without a match.";
        Notice.Show(message, () =>
        {
            if (item.ReviewTitleId is { } id) _s.UnmatchedChoices.Remove(id);
            return UndoPickAsync(files);
        });
        await RefreshAsync();
    }

    // ---- Not a movie or show ----

    internal async Task NotMediaAsync(ReviewRowViewModel row)
    {
        Hint = null;
        row.Notice = null;
        if (!await _s.ConfirmNotMedia(row.Item.FileName)) return;

        try
        {
            await Task.Run(() => _s.Edits.MarkNotMedia(row.FileId));
        }
        catch (Exception e)
        {
            _s.Hub.Log(ActivityLevel.Error, $"Couldn't mark it as not a movie or show: {e.Message}");
            row.Notice = "Couldn't mark it as not a movie or show.";
            return;
        }

        await RefreshAsync();
    }

    // ---- Ratings and posters ----

    // The library stores only name, year and kind of a guess. TMDB gives the rating and poster, one title at a time
    // (the client paces its requests). To keep the volume small: only the first rows are looked up, a title several
    // files guessed is asked about once, nothing is asked while TMDB can't answer (offline, no key, rejected key), the
    // run stops at the first sign of that, a title that failed is not asked again until the page is reopened, and
    // leaving the page stops the run.
    private void StartEnrichment()
    {
        foreach (var candidate in Candidates())
        {
            if (!_online.TryGetValue(candidate.Key, out var info)) continue;

            if (candidate.HasInfo)
            {
                candidate.ShowDetail(info);
            }
            else
            {
                candidate.Apply(info);
                _ = ShowPosterAsync(candidate);
            }
        }

        if (_enriching || _lifetime.IsCancellationRequested || MatchProblems.Of(_s.Hub.Current) is not null) return;

        _enriching = true;
        Enrichment = EnrichAsync(_lifetime.Token);
    }

    private IEnumerable<ReviewCandidateViewModel> Candidates() =>
        Items.OfType<ReviewRowViewModel>().Take(EnrichRowLimit).SelectMany(r => r.Candidates);

    private (int TmdbId, TitleKind Kind)? NextUnasked()
    {
        foreach (var candidate in Candidates())
        {
            if (!_online.ContainsKey(candidate.Key) && !_unanswered.Contains(candidate.Key)) return candidate.Key;
        }

        return null;
    }

    // Thread pool. Leaving the page cancels the request, which is no failure: it answers null and the loop ends.
    private async Task<TitleDetails?> AskTmdbAsync((int TmdbId, TitleKind Kind) key, CancellationToken ct)
    {
        try
        {
            return (await _s.Search.GetOnlineDetailsAsync(key.TmdbId, key.Kind, ct)).Value;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    private async Task EnrichAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && NextUnasked() is { } key)
            {
                OnlineInfo? found = null;
                await _details.RunAsync(
                    _ => AskTmdbAsync(key, ct),
                    details => found = details is null ? null : new OnlineInfo(details.Rating, details.PosterPath, details.RatingFrom,
                        details.TmdbRating, details.ImdbRating));
                if (ct.IsCancellationRequested) break;

                if (found is null)
                {
                    if (MatchProblems.Of(_s.Hub.Current) is not null) break; // TMDB can't answer right now: not this title's fault
                    _unanswered.Add(key);
                    continue;
                }

                _online[key] = found;
                foreach (var candidate in Candidates().Where(c => c.Key == key))
                {
                    candidate.Apply(found);
                    _ = ShowPosterAsync(candidate);
                }
            }
        }
        finally
        {
            _enriching = false;

            // The page was left and opened again while the last request was still in flight: carry on for the new visit.
            if (ct.IsCancellationRequested && !_lifetime.IsCancellationRequested) StartEnrichment();
        }
    }

    private async Task ShowPosterAsync(ReviewCandidateViewModel candidate)
    {
        if (candidate.PosterPath is not { } path) return;

        var local = await _s.Posters.LoadAsync(path, CancellationToken.None); // resumes on the UI thread
        if (candidate.PosterPath == path) candidate.ShowPoster(local);
    }
}
