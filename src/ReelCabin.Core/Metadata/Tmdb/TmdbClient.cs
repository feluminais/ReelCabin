using System.Globalization;
using System.Net;
using System.Text.Json;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;

namespace ReelCabin.Core.Metadata.Tmdb;

/// <summary>
/// The only place the app talks to TMDB. Failures become <see cref="MetadataUnavailableException"/> and a
/// matching <see cref="ActivityHub"/> state (online, a key that works or was rejected). Whether a key is missing is
/// for whoever knows both keys to say: titles can come from OMDb. Nothing here retries beyond the 429 back-off in
/// <see cref="RequestQueue"/>, and the API key never reaches a log line or an exception message.
/// </summary>
public sealed class TmdbClient : IMetadataProvider, IPosterSource, ITitleSource
{
    public const string BaseUrl = "https://api.themoviedb.org";

    /// <summary>More than anyone looks through. A popular film has a few hundred.</summary>
    private const int MaxPosters = 60;

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private readonly HttpClient _http;
    private readonly Func<string?> _keyAccessor;
    private readonly ActivityHub _hub;
    private readonly RequestQueue _queue;
    private readonly ServiceLog _log;

    private readonly ApiBudget? _budget;
    private readonly Lock _genreGate = new();
    private IReadOnlyList<GenreCandidate>? _genres;

    public TmdbClient(HttpClient http, Func<string?> keyAccessor, ActivityHub hub, TimeProvider? timeProvider = null,
        ApiBudget? budget = null)
    {
        _http = http;
        _keyAccessor = keyAccessor;
        _hub = hub;
        _budget = budget;
        _queue = new RequestQueue(timeProvider);
        _log = new ServiceLog(hub, ApiService.Tmdb, timeProvider);
    }

    public async Task<IReadOnlyList<SearchCandidate>> SearchAsync(string title, int? year, TitleKind kind,
        CancellationToken ct)
    {
        var query = new List<KeyValuePair<string, string>> { new("query", title) };
        if (year is { } y)
            query.Add(new(kind == TitleKind.Movie ? "year" : "first_air_date_year", y.ToString(CultureInfo.InvariantCulture)));

        var response = await GetAsync<TmdbSearchResponse>(
            kind == TitleKind.Movie ? "/3/search/movie" : "/3/search/tv", query, ct).ConfigureAwait(false);
        return (response.Results ?? []).Select(item => ToCandidate(item, kind)).ToList();
    }

    public async Task<IReadOnlyList<SearchCandidate>> SearchAnyAsync(string query, CancellationToken ct) =>
        (await SearchEverythingAsync(query, ct).ConfigureAwait(false)).Titles;

    public async Task<SearchEverything> SearchEverythingAsync(string query, CancellationToken ct)
    {
        var response = await GetAsync<TmdbSearchResponse>("/3/search/multi", [new("query", query)], ct)
            .ConfigureAwait(false);

        var results = response.Results ?? [];
        var people = results
            .Where(item => item.MediaType == "person" && !string.IsNullOrWhiteSpace(item.Name))
            .Select(item => new PersonCandidate(item.Id, item.Name!, NullIfEmpty(item.Department)) { ProfilePath = NullIfEmpty(item.ProfilePath) })
            .ToList();
        return new SearchEverything(Candidates(results), people);
    }

    public async Task<IReadOnlyList<GenreCandidate>> GetGenresAsync(CancellationToken ct)
    {
        lock (_genreGate)
        {
            if (_genres is { } known) return known;
        }

        var movies = await GetAsync<TmdbGenreResponse>("/3/genre/movie/list", [], ct).ConfigureAwait(false);
        var shows = await GetAsync<TmdbGenreResponse>("/3/genre/tv/list", [], ct).ConfigureAwait(false);
        var found = (movies.Genres ?? []).Where(g => !string.IsNullOrWhiteSpace(g.Name))
            .Select(g => new GenreCandidate(g.Id, TitleKind.Movie, g.Name!))
            .Concat((shows.Genres ?? []).Where(g => !string.IsNullOrWhiteSpace(g.Name))
                .Select(g => new GenreCandidate(g.Id, TitleKind.Show, g.Name!)))
            .ToList();

        lock (_genreGate) return _genres ??= found;
    }

    public async Task<IReadOnlyList<SearchCandidate>> DiscoverAsync(
        TitleKind kind, TitleFilter filter, int? personId, bool acting, bool directing, CancellationToken ct)
    {
        var query = new List<KeyValuePair<string, string>>();
        HashSet<int>? genreIds = null;
        if (filter.Genre is { } genre)
        {
            var genres = await GetGenresAsync(ct).ConfigureAwait(false);
            var ids = genres.Where(g => g.Kind == kind && string.Equals(g.Name, genre, StringComparison.OrdinalIgnoreCase))
                .Select(g => g.Id).ToHashSet();
            if (ids.Count == 0) return [];
            genreIds = ids;
            query.Add(new("with_genres", string.Join(',', ids.Select(id => id.ToString(CultureInfo.InvariantCulture)))));
        }

        if ((filter.Actor is not null || filter.Director is not null) && personId is not > 0) return [];

        bool Matches(TmdbSearchItem item)
        {
            var candidate = ToCandidate(item, kind);
            var basic = new TitleFilter(Text: filter.Text, Decade: filter.Decade, YearFrom: filter.YearFrom, YearTo: filter.YearTo);
            return (genreIds is null || item.GenreIds?.Any(genreIds.Contains) == true)
                && basic.Matches(new FilterSubject(candidate.Name, kind, candidate.Year, candidate.Rating, null));
        }

        if (personId is > 0)
        {
            var credits = await GetAsync<TmdbPersonCredits>(
                $"/3/person/{personId.Value.ToString(CultureInfo.InvariantCulture)}/combined_credits", [], ct).ConfigureAwait(false);
            var cast = acting || !directing ? credits.Cast ?? [] : [];
            var crew = directing || !acting ? (credits.Crew ?? []).Where(c => c.Job is "Director" or "Creator") : [];
            return cast.Concat(crew).Where(item => KindOf(item.MediaType) == kind && Matches(item))
                .Select(item => ToCandidate(item, kind)).DistinctBy(c => c.TmdbId).ToList();
        }

        if (!string.IsNullOrWhiteSpace(filter.Text))
        {
            var search = await GetAsync<TmdbSearchResponse>(kind == TitleKind.Movie ? "/3/search/movie" : "/3/search/tv",
                [new("query", filter.Text.Trim())], ct).ConfigureAwait(false);
            return (search.Results ?? []).Where(Matches).Select(item => ToCandidate(item, kind)).ToList();
        }

        var firstYear = filter.YearFrom;
        var lastYear = filter.YearTo;
        if (filter.Decade is { } decade)
        {
            firstYear = Math.Max(firstYear ?? decade, decade);
            lastYear = Math.Min(lastYear ?? decade + 9, decade + 9);
        }

        if (firstYear is { } lower && lastYear is { } upper && lower > upper) return [];
        var dateField = kind == TitleKind.Movie ? "primary_release_date" : "first_air_date";
        if (firstYear is { } from) query.Add(new($"{dateField}.gte", $"{from:0000}-01-01"));
        if (lastYear is { } to) query.Add(new($"{dateField}.lte", $"{to:0000}-12-31"));

        if (query.Count == 0) return [];
        query.Add(new("sort_by", "popularity.desc"));
        var response = await GetAsync<TmdbSearchResponse>(kind == TitleKind.Movie ? "/3/discover/movie" : "/3/discover/tv", query, ct)
            .ConfigureAwait(false);
        return (response.Results ?? []).Select(item => ToCandidate(item, kind)).ToList();
    }

    public async Task<PersonCredits> GetPersonCreditsAsync(int personId, CancellationToken ct)
    {
        var response = await GetAsync<TmdbPersonCredits>(
            $"/3/person/{personId.ToString(CultureInfo.InvariantCulture)}/combined_credits", [], ct).ConfigureAwait(false);

        return new PersonCredits(
            MostVoted(response.Cast ?? [], acting: true),
            MostVoted((response.Crew ?? []).Where(c => c.Job is "Director" or "Creator"), acting: false));
    }

    public async Task<PersonDetails?> GetPersonAsync(int personId, CancellationToken ct)
    {
        var person = await GetAsync<TmdbPerson>($"/3/person/{personId.ToString(CultureInfo.InvariantCulture)}", [], ct).ConfigureAwait(false);
        return new PersonDetails(personId, person.Name ?? "", NullIfEmpty(person.Department))
        {
            ProfilePath = NullIfEmpty(person.ProfilePath),
            Birthday = ParseDate(person.Birthday),
            Deathday = ParseDate(person.Deathday),
            Birthplace = NullIfEmpty(person.Birthplace),
            Biography = NullIfEmpty(person.Biography),
        };
    }

    // Show one card per title, keeping both kinds of acting credits when a person did both.
    private static List<SearchCandidate> MostVoted(IEnumerable<TmdbSearchItem> items, bool acting) =>
        items
            .Where(item => KindOf(item.MediaType) is not null)
            .Select(item => ToCandidate(item, KindOf(item.MediaType)!.Value) with
            {
                Role = NullIfEmpty(acting ? item.Character : item.Job),
                Billing = acting ? item.Order : null,
                Episodes = acting ? item.EpisodeCount : null,
            })
            .GroupBy(c => (c.Kind, c.TmdbId))
            .Select(roles => (roles.FirstOrDefault(c => c.IsVoice) is { } voice
                ? voice with { AlsoOnScreen = roles.Any(c => c.IsOnScreen) }
                : roles.FirstOrDefault(c => c.Role is not null) ?? roles.First()) with
            {
                // The biggest of their parts in the title.
                Billing = roles.Min(c => c.Billing),
                Episodes = roles.Max(c => c.Episodes),
            })
            .OrderByDescending(c => c.VoteCount)
            .ToList();

    private static TitleKind? KindOf(string? mediaType) => mediaType switch
    {
        "movie" => TitleKind.Movie,
        "tv" => TitleKind.Show,
        _ => null,
    };

    // The movies and shows among items that say what they are. A person, or a kind we do not know, is left out.
    private static List<SearchCandidate> Candidates(IEnumerable<TmdbSearchItem> items)
    {
        var candidates = new List<SearchCandidate>();
        foreach (var item in items)
        {
            if (KindOf(item.MediaType) is { } kind) candidates.Add(ToCandidate(item, kind));
        }

        return candidates;
    }

    public async Task<(int TmdbId, TitleKind Kind)?> FindByImdbIdAsync(string imdbId, CancellationToken ct)
    {
        var response = await GetAsync<TmdbFindResponse>(
            $"/3/find/{Uri.EscapeDataString(imdbId)}", [new("external_source", "imdb_id")], ct).ConfigureAwait(false);

        if (response.MovieResults is { Count: > 0 } movies) return (movies[0].Id, TitleKind.Movie);
        if (response.TvResults is { Count: > 0 } shows) return (shows[0].Id, TitleKind.Show);
        return null;
    }

    public async Task<TitleDetails> GetTitleAsync(int tmdbId, TitleKind kind, CancellationToken ct)
    {
        var id = tmdbId.ToString(CultureInfo.InvariantCulture);
        if (kind == TitleKind.Movie)
        {
            var movie = await GetAsync<TmdbMovieDetails>($"/3/movie/{id}",
                    [new("append_to_response", "credits,keywords,release_dates,videos")], ct)
                .ConfigureAwait(false);
            return new TitleDetails(movie.Id, TitleKind.Movie, movie.Title ?? "", ParseYear(movie.ReleaseDate), null,
                NullIfEmpty(movie.Overview), RatingOf(movie.VoteAverage, movie.VoteCount),
                NullIfEmpty(movie.PosterPath), movie.Runtime is > 0 ? movie.Runtime : null, [],
                Ongoing: false, ImdbId: NullIfEmpty(movie.ImdbId),
                Facts: FactsOf(movie.Genres, movie.Credits?.Cast,
                    movie.Credits?.Crew?.Where(c => c.Job == "Director").Select(c => (c.Id, c.Name)),
                    movie.OriginalLanguage, movie.Runtime) with
                {
                    Keywords = KeywordsOf(movie.Keywords?.OfMovie),
                    Writers = WritersOf(movie.Credits?.Crew?.Where(c => IsWriting(c.Job))),
                    Studios = StudiosOf(movie.Companies),
                    Countries = CountriesOf(movie.ProductionCountries, movie.OriginCountries),
                    AgeRating = AgeRatingOf(movie.ReleaseDates),
                    Collection = NullIfEmpty(movie.Collection?.Name),
                },
                From: TitleSource.Tmdb,
                Cast: CastOf(movie.Credits?.Cast))
            {
                TmdbVotes = movie.VoteCount,
                Extras = new TitleExtras
                {
                    Tagline = NullIfEmpty(movie.Tagline),
                    Released = ParseDate(movie.ReleaseDate),
                    Budget = movie.Budget > 0 ? movie.Budget : null, // TMDB says 0 when it does not know
                    BoxOffice = movie.Revenue > 0 ? movie.Revenue : null,
                    TrailerUrl = TrailerOf(movie.Videos),
                    Website = WebAddress.Of(movie.Homepage),
                },
            };
        }

        var show = await GetAsync<TmdbTvDetails>($"/3/tv/{id}",
                [new("append_to_response", "external_ids,aggregate_credits,keywords,content_ratings,videos")], ct)
            .ConfigureAwait(false);
        var ended = show.Status is "Ended" or "Canceled";
        var runtime = show.EpisodeRunTime is { Count: > 0 } runtimes && runtimes[0] > 0 ? runtimes[0] : (int?)null;
        var seasonNames = new Dictionary<int, string>();
        foreach (var s in show.Seasons ?? [])
        {
            if (SeasonDetails.CustomSeasonName(s.SeasonNumber, s.Name) is { } name)
                seasonNames[s.SeasonNumber] = name;
        }

        return new TitleDetails(show.Id, TitleKind.Show, show.Name ?? "", ParseYear(show.FirstAirDate),
            ended ? ParseYear(show.LastAirDate) : null, NullIfEmpty(show.Overview),
            RatingOf(show.VoteAverage, show.VoteCount), NullIfEmpty(show.PosterPath),
            runtime, (show.Seasons ?? []).Select(s => s.SeasonNumber).ToList(),
            Ongoing: !ended, ImdbId: NullIfEmpty(show.ExternalIds?.ImdbId),
            Facts: FactsOf(show.Genres, show.AggregateCredits?.Cast, show.CreatedBy?.Select(c => (c.Id, c.Name)),
                show.OriginalLanguage, runtime) with
            {
                EpisodeCount = show.NumberOfEpisodes is > 0 ? show.NumberOfEpisodes : null,
                Keywords = KeywordsOf(show.Keywords?.OfShow),
                Writers = WritersOf(show.AggregateCredits?.Crew?.Where(c => c.Jobs?.Exists(j => IsWriting(j.Job)) == true)
                    .OrderByDescending(c => c.Jobs!.Where(j => IsWriting(j.Job)).Sum(j => j.EpisodeCount))),
                Studios = StudiosOf(show.Networks),
                Countries = CountriesOf(show.ProductionCountries, show.OriginCountries),
                AgeRating = AgeRatings.Known(show.ContentRatings?.Results?.Find(r => r.Country == AgeRatings.Country)?.Rating),
                Status = NullIfEmpty(show.Status),
            },
            From: TitleSource.Tmdb,
            Cast: CastOf(show.AggregateCredits?.Cast))
        {
            TmdbVotes = show.VoteCount,
            SeasonNames = seasonNames,
            Extras = new TitleExtras
            {
                Tagline = NullIfEmpty(show.Tagline),
                Released = ParseDate(show.FirstAirDate),
                ShowType = NullIfEmpty(show.Type),
                TrailerUrl = TrailerOf(show.Videos),
                Website = WebAddress.Of(show.Homepage),
            },
        };
    }

    public async Task<SeasonDetails> GetSeasonAsync(int showTmdbId, int season, CancellationToken ct)
    {
        var path = $"/3/tv/{showTmdbId.ToString(CultureInfo.InvariantCulture)}/season/{season.ToString(CultureInfo.InvariantCulture)}";
        var dto = await GetAsync<TmdbSeason>(path, [], ct).ConfigureAwait(false);

        var episodes = (dto.Episodes ?? [])
            .Select(e => new EpisodeDetails(e.SeasonNumber, e.EpisodeNumber, e.Name ?? "",
                e.Runtime is > 0 ? e.Runtime : null, ParseDate(e.AirDate),
                NullIfEmpty(e.Overview), RatingOf(e.VoteAverage, e.VoteCount), e.VoteCount, NullIfEmpty(e.StillPath)))
            .ToList();
        return new SeasonDetails(dto.SeasonNumber, episodes)
        {
            From = TitleSource.Tmdb,
            Name = SeasonDetails.CustomSeasonName(dto.SeasonNumber, dto.Name),
        };
    }

    /// <summary>The most seasons whose names are asked for, and the most episode groups read, for one show.</summary>
    internal const int MaxNumberingSeasons = 40;
    internal const int MaxEpisodeGroups = 24;

    /// <summary>
    /// One request for the show's seasons, aliases and list of episode groups, then one for each regular season's
    /// translated names and one for each episode group. A group or a season TMDB cannot serve is left out.
    /// </summary>
    public async Task<ShowNumbering?> GetNumberingAsync(int showTmdbId, CancellationToken ct)
    {
        var id = showTmdbId.ToString(CultureInfo.InvariantCulture);
        var show = await GetAsync<TmdbNumberingDetails>($"/3/tv/{id}",
            [new("append_to_response", "alternative_titles,episode_groups")], ct).ConfigureAwait(false);

        var seasons = new List<SeasonNames>();
        var regular = (show.Seasons ?? []).Where(s => s.SeasonNumber > 0).Take(MaxNumberingSeasons).ToList();
        foreach (var season in regular)
        {
            var names = new List<string>();
            if (SeasonDetails.CustomSeasonName(season.SeasonNumber, season.Name) is { } own) names.Add(own);
            try
            {
                var translations = await GetAsync<TmdbSeasonTranslations>(
                    $"/3/tv/{id}/season/{season.SeasonNumber.ToString(CultureInfo.InvariantCulture)}/translations", [], ct)
                    .ConfigureAwait(false);
                names.AddRange((translations.Translations ?? [])
                    .Select(t => t.Data?.Name)
                    .OfType<string>()
                    .Where(n => SeasonDetails.CustomSeasonName(season.SeasonNumber, n) is not null));
            }
            catch (MetadataUnavailableException e) when (e.IsAboutOneEntry)
            {
                // A season without translations keeps its own name.
            }

            names.AddRange((show.AlternativeTitles?.Results ?? [])
                .Where(a => NumberingHints.SeasonOf(a.Type) == season.SeasonNumber)
                .Select(a => a.Title)
                .OfType<string>());
            var distinct = names.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.Ordinal).ToList();
            if (distinct.Count > 0) seasons.Add(new SeasonNames(season.SeasonNumber, distinct));
        }

        var orders = new List<EpisodeOrder>();
        foreach (var group in (show.EpisodeGroups?.Results ?? []).Where(g => !string.IsNullOrEmpty(g.Id)).Take(MaxEpisodeGroups))
        {
            try
            {
                var detail = await GetAsync<TmdbEpisodeGroup>($"/3/tv/episode_group/{group.Id}", [], ct).ConfigureAwait(false);
                var parts = (detail.Groups ?? [])
                    .Select(p => new EpisodeOrderPart(p.Name ?? "", p.Order,
                        [.. (p.Episodes ?? []).Select(e => new EpisodeKey(e.SeasonNumber, e.EpisodeNumber))]))
                    .Where(p => p.Episodes.Count > 0)
                    .OrderBy(p => p.Order)
                    .ToList();
                if (parts.Count > 0) orders.Add(new EpisodeOrder(detail.Name ?? group.Name ?? "", detail.Type, parts));
            }
            catch (MetadataUnavailableException e) when (e.IsAboutOneEntry)
            {
                // A group TMDB cannot serve is left out.
            }
        }

        return new ShowNumbering(seasons, orders);
    }

    // ---- as one of the title sources: asked with the ids a title is known by ---------------------

    TitleSource ITitleSource.Id => TitleSource.Tmdb;

    bool ITitleSource.IsOn => !string.IsNullOrWhiteSpace(_keyAccessor());

    bool ITitleSource.Knows(TitleIds ids) => ids.TmdbId is not null;

    /// <summary>Finds the TMDB id of a title known only by its IMDb id. A title TMDB has as the other kind stays as it is.</summary>
    async Task<TitleIds> ITitleSource.ResolveAsync(TitleIds ids, CancellationToken ct)
    {
        if (ids.TmdbId is not null || ids.ImdbId is null) return ids;

        var found = await FindByImdbIdAsync(ids.ImdbId, ct).ConfigureAwait(false);
        return found is { } title && title.Kind == ids.Kind ? ids with { TmdbId = title.TmdbId } : ids;
    }

    Task<TitleDetails> ITitleSource.GetTitleAsync(TitleIds ids, CancellationToken ct) =>
        GetTitleAsync(OwnId(ids), ids.Kind, ct);

    Task<SeasonDetails> ITitleSource.GetSeasonAsync(TitleIds ids, int season, CancellationToken ct) =>
        GetSeasonAsync(OwnId(ids), season, ct);

    private static int OwnId(TitleIds ids) =>
        ids.TmdbId ?? throw new ArgumentException("No TMDB id is known for this title.", nameof(ids));

    /// <summary>English posters and the ones without a language, in TMDB's order.</summary>
    public async Task<IReadOnlyList<string>> GetPostersAsync(int tmdbId, TitleKind kind, CancellationToken ct)
    {
        var id = tmdbId.ToString(CultureInfo.InvariantCulture);
        var response = await GetAsync<TmdbImages>(
            kind == TitleKind.Movie ? $"/3/movie/{id}/images" : $"/3/tv/{id}/images",
            [new("include_image_language", "en,null")], ct).ConfigureAwait(false);

        // The name goes into a file name and a URL, so anything that is not a plain TMDB image name is left out.
        return (response.Posters ?? [])
            .Select(p => p.FilePath)
            .OfType<string>()
            .Where(path => path is ['/', .. var name] && TmdbImageName.IsValid(name))
            .Distinct(StringComparer.Ordinal)
            .Take(MaxPosters)
            .ToList();
    }

    /// <summary>Tests a key against TMDB without changing saved settings.</summary>
    public async Task<KeyCheckResult> VerifyKeyAsync(string rawKey, CancellationToken ct)
    {
        var key = TmdbAuth.NormalizeKey(rawKey);
        if (!TmdbAuth.IsValidFormat(key))
            return new KeyCheckResult(KeyCheckStatus.InvalidFormat);

        HttpResponseMessage response;
        try
        {
            response = await _queue.SendAsync(_http, () => TmdbAuth.CreateRequest(BaseUrl, "/3/authentication", key, []), ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (MetadataUnavailableException ex) when (ex.Reason == UnavailableReason.RateLimited)
        {
            return new KeyCheckResult(KeyCheckStatus.Error, "TMDB is rate limiting requests.");
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            return new KeyCheckResult(KeyCheckStatus.Offline);
        }

        using (response)
        {
            if (response.IsSuccessStatusCode)
            {
                _hub.SetOnline(true);
                _hub.SetKeyState(KeyState.Ok);
                _log.Reached();
                _log.Answered();
                return new KeyCheckResult(KeyCheckStatus.Valid);
            }

            var error = await ReadErrorAsync(response, ct).ConfigureAwait(false);
            if (IsAuthFailure(response.StatusCode, error?.StatusCode))
            {
                _hub.SetKeyState(KeyState.Rejected);
                return error?.StatusCode == 10
                    ? new KeyCheckResult(KeyCheckStatus.Suspended)
                    : new KeyCheckResult(KeyCheckStatus.Rejected);
            }

            return new KeyCheckResult(KeyCheckStatus.Error, $"TMDB answered {(int)response.StatusCode}.");
        }
    }

    private async Task<T> GetAsync<T>(string path, List<KeyValuePair<string, string>> query, CancellationToken ct)
        where T : class
    {
        var raw = _keyAccessor();
        if (string.IsNullOrWhiteSpace(raw))
            throw new MetadataUnavailableException(UnavailableReason.NoKey, "No TMDB key is set.", service: ApiService.Tmdb);

        var key = TmdbAuth.NormalizeKey(raw);
        if (!TmdbAuth.IsValidFormat(key))
        {
            _hub.SetKeyState(KeyState.Rejected);
            _log.KeyRejected("Paste the TMDB API key or read access token on its own in Settings.");
            throw new MetadataUnavailableException(UnavailableReason.KeyRejected, "TMDB API key has an invalid format.", service: ApiService.Tmdb);
        }

        if (_budget is not null && !_budget.TryTake(ApiService.Tmdb))
        {
            var retryAt = _budget.NextAvailable(ApiService.Tmdb);
            _log.Limited(retryAt);
            throw new MetadataUnavailableException(UnavailableReason.RateLimited, "TMDB request limit reached.", retryAt, ApiService.Tmdb);
        }

        _log.Allowed();

        query.Add(new("language", "en-US"));

        HttpResponseMessage response;
        try
        {
            response = await _queue.SendAsync(_http, () => TmdbAuth.CreateRequest(BaseUrl, path, key, query), ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            // No HTTP status means we never reached TMDB. The inner message is dropped on purpose.
            _hub.SetOnline(false);
            _log.Unreachable(ex);
            throw new MetadataUnavailableException(UnavailableReason.Offline, "TMDB is unreachable.", service: ApiService.Tmdb);
        }
        catch (MetadataUnavailableException ex) when (ex.Reason == UnavailableReason.RateLimited)
        {
            _hub.SetOnline(true); // rate limited: the server answered
            _log.Reached();
            _log.Limited(ex.RetryAt);
            throw;
        }

        using (response)
        {
            _hub.SetOnline(true);
            _log.Reached();

            if (!response.IsSuccessStatusCode)
            {
                var error = await ReadErrorAsync(response, ct).ConfigureAwait(false);
                if (IsAuthFailure(response.StatusCode, error?.StatusCode))
                {
                    _hub.SetKeyState(KeyState.Rejected);
                    if (error?.StatusCode == 10)
                    {
                        _log.KeyRejected("TMDB suspended this key. Check your TMDB account.");
                        throw new MetadataUnavailableException(UnavailableReason.KeyRejected, "TMDB suspended this API key.", service: ApiService.Tmdb);
                    }

                    _log.KeyRejected();
                    throw new MetadataUnavailableException(UnavailableReason.KeyRejected, "TMDB rejected the API key.", service: ApiService.Tmdb);
                }

                if (response.StatusCode == HttpStatusCode.NotFound || error?.StatusCode == 34)
                    throw new MetadataUnavailableException(UnavailableReason.NotFound, "TMDB had no entry for this request.", service: ApiService.Tmdb);

                var message = (int)response.StatusCode >= 500
                    ? "TMDB is temporarily unavailable."
                    : $"TMDB answered {(int)response.StatusCode}.";
                _log.Failed(message);
                throw new MetadataUnavailableException(UnavailableReason.ServerError, message, service: ApiService.Tmdb);
            }

            _hub.SetKeyState(KeyState.Ok);
            try
            {
                var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                var dto = JsonSerializer.Deserialize<T>(body, Json)
                          ?? throw new JsonException("Empty response.");
                _log.Answered();
                return dto;
            }
            catch (JsonException)
            {
                _log.Failed("TMDB sent an unreadable response.");
                throw new MetadataUnavailableException(UnavailableReason.ServerError, "TMDB sent an unreadable response.", service: ApiService.Tmdb);
            }
        }
    }

    private static bool IsAuthFailure(HttpStatusCode statusCode, int? tmdbStatusCode) =>
        statusCode == HttpStatusCode.Unauthorized
        || tmdbStatusCode is 3 or 7 or 10 or 14 or 17 or 30 or 31 or 32 or 33 or 35 or 36 or 38 or 39;

    private static async Task<TmdbErrorBody?> ReadErrorAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(body) ? null : JsonSerializer.Deserialize<TmdbErrorBody>(body, Json);
        }
        catch (Exception e) when (e is JsonException or HttpRequestException or IOException)
        {
            return null;
        }
    }

    private sealed record TmdbErrorBody(
        [property: System.Text.Json.Serialization.JsonPropertyName("status_code")] int? StatusCode,
        [property: System.Text.Json.Serialization.JsonPropertyName("status_message")] string? StatusMessage);

    private static SearchCandidate ToCandidate(TmdbSearchItem item, TitleKind kind)
    {
        var movie = kind == TitleKind.Movie;
        return new SearchCandidate(item.Id, kind,
            (movie ? item.Title : item.Name) ?? "",
            NullIfEmpty(movie ? item.OriginalTitle : item.OriginalName),
            ParseYear(movie ? item.ReleaseDate : item.FirstAirDate),
            item.Popularity,
            RatingOf(item.VoteAverage, item.VoteCount),
            NullIfEmpty(item.PosterPath),
            NullIfEmpty(item.Overview),
            item.VoteCount);
    }

    private static TitleFacts FactsOf(List<TmdbNamed>? genres, List<TmdbCredit>? cast,
        IEnumerable<(int Id, string? Name)>? directors, string? language, int? runtime) =>
        new(
            (genres ?? []).Select(g => g.Name).OfType<string>().ToList(),
            People((cast ?? []).OrderBy(c => c.Order).Select(c => (c.Id, c.Name))).Take(TitleFacts.MaxCast).ToList(),
            People(directors ?? []).ToList(),
            NullIfEmpty(language),
            runtime is > 0 ? runtime : null);

    // A show's actor gets the role with the most episodes. TMDB lists those first, and the sort keeps it so.
    private static List<CastMember> CastOf(List<TmdbCredit>? cast) =>
        (cast ?? []).Where(c => !string.IsNullOrWhiteSpace(c.Name)).OrderBy(c => c.Order).DistinctBy(c => c.Id)
            .Select(c => new CastMember(
                c.Id, c.Name!,
                NullIfEmpty(c.Roles is { Count: > 0 } roles
                    ? roles.OrderByDescending(r => r.EpisodeCount).First().Character
                    : c.Character),
                c.TotalEpisodeCount is > 0 ? c.TotalEpisodeCount : null,
                NullIfEmpty(c.ProfilePath)))
            .ToList();

    // Null for an empty list: it is stored and sent with every card, and the next source may have one.
    private static IReadOnlyList<T>? Some<T>(IEnumerable<T>? items, int most) =>
        items?.Take(most).ToList() is { Count: > 0 } some ? some : null;

    private static IReadOnlyList<string>? KeywordsOf(List<TmdbNamed>? keywords) =>
        Some(keywords?.Select(k => NullIfEmpty(k.Name)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase), TitleFacts.MaxKeywords);

    private static IReadOnlyList<StudioRef>? StudiosOf(List<TmdbNamed>? studios) =>
        Some(studios?.Where(s => !string.IsNullOrWhiteSpace(s.Name)).Select(s => new StudioRef(s.Name!, s.Id)).DistinctBy(s => s.Name),
            TitleFacts.MaxStudios);

    private static bool IsWriting(string? job) => job is "Screenplay" or "Writer" or "Story" or "Teleplay";

    private static IReadOnlyList<PersonRef>? WritersOf(IEnumerable<TmdbCredit>? crew) =>
        Some(People((crew ?? []).Select(c => (c.Id, c.Name))), TitleFacts.MaxWriters);

    private static IReadOnlyList<string>? CountriesOf(List<TmdbCountry>? production, List<string>? origin) =>
        Some(production?.Select(c => NullIfEmpty(c.Code)).OfType<string>().Distinct(StringComparer.Ordinal), int.MaxValue)
        ?? Some(origin?.Where(c => !string.IsNullOrWhiteSpace(c)), int.MaxValue);

    // The rating of the cinema release goes first. An unrated cut on disc often has another.
    private static string? AgeRatingOf(TmdbReleaseDates? dates) =>
        dates?.Results?.Find(r => r.Country == AgeRatings.Country)?.Releases?
            .OrderBy(r => r.Type is 3 ? 0 : r.Type is 2 ? 1 : 2)
            .Select(r => AgeRatings.Known(r.Certification))
            .FirstOrDefault(rating => rating is not null);

    // TMDB lists the videos in no useful order. An official trailer goes before a fan's upload.
    private static string? TrailerOf(TmdbVideos? videos) =>
        videos?.Results?.Where(v => v is { Type: "Trailer", Site: "YouTube", Key: { } key } && IsVideoKey(key))
            .OrderByDescending(v => v.Official)
            .Select(v => $"https://www.youtube.com/watch?v={v.Key}")
            .FirstOrDefault();

    // The key goes into an address as it is.
    private static bool IsVideoKey(string key) => key.Length > 0 && key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static IEnumerable<PersonRef> People(IEnumerable<(int Id, string? Name)> credits) =>
        credits.Where(c => !string.IsNullOrWhiteSpace(c.Name)).Select(c => new PersonRef(c.Id, c.Name!)).DistinctBy(p => p.Id);

    /// <summary>TMDB reports 0.0 for titles nobody has rated. That is "no rating", not a zero.</summary>
    private static double? RatingOf(double average, int votes) => votes > 0 ? average : null;

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static int? ParseYear(string? date) =>
        date is { Length: >= 4 } && int.TryParse(date.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var year) && year > 0
            ? year
            : null;

    private static DateOnly? ParseDate(string? date) =>
        DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
}
