using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Metadata.Imdb;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>
/// Settings › Edited ratings: every rating entered by hand, editable in place, beside what each rating source on this
/// PC has for the same episode (TMDB, OMDb, the IMDb pack), and a reset to the score the episode shows without the edit.
/// </summary>
/// <remarks>
/// Opening the list costs no request for what is stored. A show or season never stored is fetched once, through the
/// cache, and OMDb is asked once a week per season (<see cref="OmdbAnswerAge"/>), as background work. The IMDb pack is
/// on this PC. "Check providers" asks every source again whatever is stored.
/// </remarks>
public sealed partial class EditedRatingsViewModel(
    EpisodeRatingStore store,
    MetadataCache metadata,
    ActivityHub hub,
    Func<GridSources>? sources = null,
    ImdbDataset? pack = null,
    IRatingLookup? omdb = null,
    SourceAnswerStore? answers = null,
    UndoNoticeViewModel? notice = null) : ObservableObject
{
    /// <summary>How long OMDb's answer for a season is used before OMDb is asked again.</summary>
    public static readonly TimeSpan OmdbAnswerAge = TimeSpan.FromDays(7);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    [NotifyCanExecuteChangedFor(nameof(CheckProvidersCommand), nameof(ResetCommand))]
    public partial IReadOnlyList<EditedRatingRow> Rows { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(CanEdit))]
    [NotifyCanExecuteChangedFor(nameof(CheckProvidersCommand), nameof(ResetCommand))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool HasLoaded { get; private set; }

    /// <summary>How the last action ended. Null when there is nothing to say.</summary>
    [ObservableProperty]
    public partial string? Status { get; private set; }

    public bool IsEmpty => HasLoaded && !IsBusy && Rows.Count == 0;

    public bool CanEdit => !IsBusy;

    private CancellationTokenSource? _load;

    private GridSources On => sources?.Invoke() ?? new GridSources(Tmdb: true, Omdb: false, Pack: false);

    /// <summary>
    /// Reads the edits and what is stored for them, shows that, then fetches what was never stored. Does nothing while
    /// another action runs.
    /// </summary>
    public async Task LoadAsync()
    {
        if (IsBusy) return;

        IsBusy = true;
        Status = null;
        var cts = new CancellationTokenSource();
        _load = cts;
        try
        {
            Rows = await Task.Run(ReadRows);
            HasLoaded = true;

            if (await Task.Run(() => FillAsync(cts.Token)) > 0) Status = "Some ratings couldn't be loaded.";
            Rows = await Task.Run(ReadRows, cts.Token);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (Exception e)
        {
            Status = "Couldn't load the edited ratings.";
            hub.Log(ActivityLevel.Error, Status, e.Message);
        }
        finally
        {
            _load = null;
            cts.Dispose();
            IsBusy = false;
        }
    }

    /// <summary>The page was left: a load or check in progress stops asking.</summary>
    public void Stop()
    {
        _load?.Cancel();
        CheckProvidersCommand.Cancel();
    }

    private List<(int Show, int Season)> Seasons() =>
        Rows.Select(row => (row.Edit.ShowId, row.Edit.Episode.Season)).Distinct().ToList();

    // Thread pool. What a load needs that is not stored: the show and season, and OMDb's answer. Returns how many
    // seasons a source couldn't answer.
    private async Task<int> FillAsync(CancellationToken ct)
    {
        var failed = 0;
        var omdbDown = false;
        using (ApiBudget.BackgroundScope())
        {
            foreach (var (show, season) in Seasons())
            {
                ct.ThrowIfCancellationRequested();
                var missed = false;
                try
                {
                    if (metadata.Stored(show, TitleKind.Show) is null) await metadata.GetTitleAsync(show, TitleKind.Show, ct);
                    if (metadata.StoredSeason(show, season) is null) await metadata.GetSeasonAsync(show, season, ct);
                }
                catch (Exception e) when (e is MetadataUnavailableException or HttpRequestException)
                {
                    missed = true;
                }

                if (!omdbDown && OmdbWanted() && StoredOmdb(show, season) is null && ShowImdbId(show) is { } imdbId
                    && !await AskOmdbAsync(show, season, imdbId, ct))
                {
                    omdbDown = true; // the other seasons wait for the next look instead of failing one by one
                    missed = true;
                }

                if (missed) failed++;
            }
        }

        return failed;
    }

    private bool OmdbWanted() => omdb is not null && answers is not null && On.Omdb;

    private IReadOnlyDictionary<int, double>? StoredOmdb(int show, int season) =>
        answers?.GetSeason(show, season, TitleSource.Omdb, OmdbAnswerAge);

    private string? ShowImdbId(int show) => metadata.Stored(show, TitleKind.Show)?.ImdbId;

    private async Task<bool> AskOmdbAsync(int show, int season, string imdbId, CancellationToken ct)
    {
        try
        {
            var sent = await omdb!.GetSeasonAsync(imdbId, season, ct);
            answers!.PutSeason(show, season, TitleSource.Omdb, sent.ToDictionary(p => p.Key, p => p.Value.Value));
            return true;
        }
        catch (MetadataUnavailableException)
        {
            return false;
        }
    }

    // Thread pool.
    private List<EditedRatingRow> ReadRows()
    {
        var on = On;
        return store.All().GroupBy(edit => edit.ShowId).SelectMany(show =>
        {
            var title = metadata.Stored(show.Key, TitleKind.Show);
            var name = title?.Name ?? $"Show {show.Key.ToString(CultureInfo.InvariantCulture)}";
            return show.GroupBy(edit => edit.Episode.Season).SelectMany(season =>
            {
                var stored = metadata.StoredSeason(show.Key, season.Key);
                var imdbId = stored?.ShowImdbId ?? title?.ImdbId;
                var fromOmdb = on.Omdb ? answers?.GetSeason(show.Key, season.Key, TitleSource.Omdb, SourceAnswerStore.Lifetime) : null;
                var packSeasons = new Dictionary<int, IReadOnlyDictionary<int, ImdbRating>?>();
                IReadOnlyDictionary<int, ImdbRating>? FromPack(int imdbSeason) =>
                    packSeasons.TryGetValue(imdbSeason, out var known) ? known
                    : packSeasons[imdbSeason] = on.Pack && imdbId is not null ? pack?.Season(imdbId, imdbSeason) : null;
                return season.Select(edit =>
                {
                    var number = edit.Episode.Episode;
                    var episode = stored?.Episodes.FirstOrDefault(e => e.Number == number);
                    var imdbNumber = episode?.ImdbNumber ?? number; // IMDb's own number where it numbers the season differently
                    var scores = new List<SourceScore>(3);
                    if (on.Tmdb) scores.Add(new("TMDB", episode?.TmdbValue is > 0 and var tmdb ? tmdb : null));
                    var elsewhere = episode?.ImdbSeason; // IMDb files it in another season, which OMDb's reply for this one doesn't hold
                    if (on.Omdb && omdb is not null)
                        scores.Add(new("OMDb", elsewhere is null && fromOmdb?.GetValueOrDefault(imdbNumber) is > 0 and var fromApi ? fromApi : null));
                    if (on.Pack && pack is not null)
                        scores.Add(new("IMDb pack", FromPack(elsewhere ?? season.Key)?.GetValueOrDefault(imdbNumber)?.Value is > 0 and var fromFile ? fromFile : null));
                    return new EditedRatingRow(edit, name, episode?.Name, ScoreOf(stored, edit.Episode), scores);
                });
            });
        })
        .OrderBy(row => row.Show, StringComparer.CurrentCultureIgnoreCase)
        .ThenBy(row => row.Edit.Episode.Season)
        .ThenBy(row => row.Edit.Episode.Episode)
        .ThenBy(row => row.Edit.Episode.Source)
        .ToList();
    }

    // The score the episode shows without the edit. A provider's zero means nobody voted.
    private static double? ScoreOf(SeasonDetails? season, EpisodeRatingKey key)
    {
        var episode = season?.Episodes.FirstOrDefault(e => e.Number == key.Episode);
        return (key.Source == RatingSource.Imdb ? episode?.ImdbRating : episode?.TmdbValue) is > 0 and var score ? score : null;
    }

    private bool CanCheckProviders() => !IsBusy && Rows.Count > 0;

    /// <summary>Asks every source again for each season that has an edit, one season at a time.</summary>
    [RelayCommand(CanExecute = nameof(CanCheckProviders))]
    private async Task CheckProvidersAsync(CancellationToken ct)
    {
        if (!CanCheckProviders()) return;

        IsBusy = true;
        try
        {
            var failed = 0;
            string? reason = null;
            var seasons = Seasons();
            var done = 0;
            foreach (var (show, season) in seasons)
            {
                Status = string.Create(CultureInfo.CurrentCulture, $"Checking {++done} of {seasons.Count}…");
                var (ok, why) = await Task.Run(() => CheckSeasonAsync(show, season, ct), ct);
                if (!ok) failed++;
                reason ??= why;
                ct.ThrowIfCancellationRequested();
            }

            Rows = await Task.Run(ReadRows, ct);
            Status = failed switch
            {
                0 => "Providers checked.",
                1 => "1 season couldn't be checked.",
                _ => string.Create(CultureInfo.CurrentCulture, $"{failed} seasons couldn't be checked."),
            };
            if (failed > 0) hub.Log(ActivityLevel.Warning, "Couldn't check every edited rating with its provider.", reason, CheckKey);
            else hub.Resolve(CheckKey);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Status = null;
        }
        catch (Exception e)
        {
            Status = "Couldn't check the providers.";
            hub.Log(ActivityLevel.Error, Status, e.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    // Thread pool. The season through the cache, then OMDb, unless OMDb already answered that refresh.
    private async Task<(bool Ok, string? Why)> CheckSeasonAsync(int show, int season, CancellationToken ct)
    {
        SeasonDetails? sent = null;
        string? why = null;
        try
        {
            sent = await metadata.RefreshEpisodeRatingsAsync(show, season, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            why = e.Message;
        }

        var ok = sent is { RatingsIssue: null };
        if (!OmdbWanted() || ShowImdbId(show) is not { } imdbId) return (ok, why);

        // OMDb sent the season itself, or the IMDb scores of a season the pack doesn't cover.
        var omdbSent = sent is not null
            && (sent.AnsweredBy(TitleSource.Omdb, show)
                || (sent.RatingsIssue is null && (pack is null || pack.Season(imdbId, season).Count == 0)
                    && sent.Episodes.All(e => e.ImdbRating is null || e.ImdbFrom != ImdbOrigin.File)));
        if (omdbSent)
        {
            answers!.PutSeason(show, season, TitleSource.Omdb, sent!.Episodes
                .Where(e => e.ImdbRating is > 0).GroupBy(e => e.Number).ToDictionary(g => g.Key, g => g.First().ImdbRating!.Value));
            return (ok, why);
        }

        return await AskOmdbAsync(show, season, imdbId, ct) ? (ok, why) : (false, why ?? "OMDb didn't answer.");
    }

    private const string CheckKey = "edited-ratings-check";

    /// <summary>Saves the row's typed rating. One that isn't a rating from 1 to 10 goes back to the saved one.</summary>
    public async Task SaveDraftAsync(EditedRatingRow row)
    {
        if (IsBusy || !Rows.Contains(row)) return;

        if (EpisodeGraphViewModel.ParseRating(row.Draft) is not { } value)
        {
            row.Draft = row.ManualScore;
            Status = "Enter a number from 1 to 10.";
            return;
        }

        row.Draft = EditedRatingRow.Format(value);
        if (value == row.Edit.Rating) return;

        try
        {
            await Task.Run(() => store.Set(row.Edit.ShowId, row.Edit.Episode, value));
            row.Edit = row.Edit with { Rating = value };
            Status = $"{row.Show} {row.EpisodeCode} saved.";
        }
        catch (Exception e)
        {
            row.Draft = row.ManualScore;
            Status = "Couldn't save the rating.";
            hub.Log(ActivityLevel.Error, Status, e.Message);
        }
    }

    private bool CanReset(EditedRatingRow? row) => !IsBusy && row is not null && Rows.Contains(row);

    /// <summary>Takes the row's edit away, so the episode shows the provider's score again, or none.</summary>
    [RelayCommand(CanExecute = nameof(CanReset))]
    private async Task ResetAsync(EditedRatingRow? row)
    {
        if (row is null || !CanReset(row)) return;

        IsBusy = true;
        try
        {
            // Both are read again at the press: the row may be minutes old, and a title page can change either meanwhile.
            var removed = await Task.Run(() =>
                ScoreOf(metadata.StoredSeason(row.Edit.ShowId, row.Edit.Episode.Season), row.Edit.Episode) == row.ResetTo
                && store.RemoveIfUnchanged(row.Edit));
            if (removed)
            {
                Rows = Rows.Where(item => item != row).ToArray();
                Status = row.ResetTo is null
                    ? $"{row.Show} {row.EpisodeCode} has no {row.Provider} rating now."
                    : $"{row.Show} {row.EpisodeCode} now shows the {row.Provider} rating.";
                notice?.Show($"{row.Show} {row.EpisodeCode} edit removed", () => RestoreAsync(row.Edit));
            }
            else
            {
                Rows = await Task.Run(ReadRows);
                Status = "That rating changed. The list is up to date now.";
            }
        }
        catch (Exception e)
        {
            Status = "Couldn't remove the edit.";
            hub.Log(ActivityLevel.Error, Status, e.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RestoreAsync(EditedEpisodeRating edit)
    {
        try
        {
            await Task.Run(() => store.Set(edit.ShowId, edit.Episode, edit.Rating));
            Rows = await Task.Run(ReadRows);
            Status = null;
        }
        catch (Exception e)
        {
            Status = "Couldn't save the rating.";
            hub.Log(ActivityLevel.Error, Status, e.Message);
        }
    }
}

/// <summary>What one rating source has for an episode. <see cref="Value"/> is null when it has nothing.</summary>
public sealed record SourceScore(string Name, double? Value)
{
    public override string ToString() => $"{Name} {(Value is { } value ? EditedRatingRow.Format(value) : "N/A")}";
}

/// <param name="resetTo">The score the episode shows once the edit is gone. Null when it then shows none.</param>
/// <param name="sources">What each rating source on this PC has for the episode.</param>
public sealed partial class EditedRatingRow(
    EditedEpisodeRating edit, string show, string? episodeTitle, double? resetTo, IReadOnlyList<SourceScore> sources)
    : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ManualScore))]
    public partial EditedEpisodeRating Edit { get; set; } = edit;

    /// <summary>The rating in the row's text box, as typed.</summary>
    [ObservableProperty]
    public partial string Draft { get; set; } = Format(edit.Rating);

    public string Show { get; } = show;

    public string? EpisodeTitle { get; } = episodeTitle;

    public double? ResetTo { get; } = resetTo;

    public IReadOnlyList<SourceScore> Sources { get; } = sources;

    public string EpisodeCode => string.Create(CultureInfo.InvariantCulture, $"S{Edit.Episode.Season:00}E{Edit.Episode.Episode:00}");

    public string Episode => string.IsNullOrWhiteSpace(EpisodeTitle) ? EpisodeCode : $"{EpisodeCode} · {EpisodeTitle}";

    public string Provider => ProviderLinks.Name(Edit.Episode.Source);

    public string ManualScore => Format(Edit.Rating);

    /// <summary>"Reset to 8.6", or "Reset" when the episode then shows no rating.</summary>
    public string ResetLabel => ResetTo is { } value ? $"Reset to {Format(value)}" : "Reset";

    public bool HasSources => Sources.Count > 0;

    /// <summary>"TMDB 7.9 · OMDb 8.6 · IMDb pack N/A".</summary>
    public string SourceLine => string.Join(" · ", Sources);

    internal static string Format(double value) => value.ToString("0.0", CultureInfo.InvariantCulture);
}
