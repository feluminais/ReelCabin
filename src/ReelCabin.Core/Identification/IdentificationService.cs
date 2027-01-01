using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Parsing;
using ReelCabin.Core.Probing;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Identification;

/// <summary>
/// Identifies scanned files that are still pending or were left offline and stores the result: title,
/// episodes and status. A file nobody could place yet gets a provisional title named after the file, so it
/// stays playable and listed. A run stops asking at the first sign that the service cannot answer anyone (offline,
/// no key, key rejected, the request allowance used up) or after <see cref="MaxFailuresInARow"/> requests in a row
/// came back as errors. What stopped it, and when the next run starts, is published as
/// <see cref="StatusSnapshot.IdentificationPause"/>. It picks up again when the connection returns, the key changes or
/// works again, the allowance frees up, or the wait after the errors is over. An error for a single file sends that
/// file to review and the run goes on.
/// </summary>
public sealed class IdentificationService : IDisposable
{
    private static readonly TimeSpan DisposeWait = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long a run waits before it tries again, when nothing says when the service will answer: after the request
    /// limit stopped it without a time, and after errors in a row did.
    /// </summary>
    public static readonly TimeSpan ResumeAfterLimit = TimeSpan.FromMinutes(10);

    /// <summary>How many requests in a row may come back as server errors before a run stops asking.</summary>
    public const int MaxFailuresInARow = 3;

    // Past the time the allowance frees up, so the request that left the window is no longer counted.
    private static readonly TimeSpan ResumeMargin = TimeSpan.FromSeconds(1);

    private const string PauseKey = "identification-paused";

    private readonly LibraryDatabase _db;
    private readonly IMetadataProvider _provider;
    private readonly IFileProbe _probe;
    private readonly Connectivity _connectivity;
    private readonly SettingsStore _settings;
    private readonly ActivityHub _hub;
    private readonly FileStore _files;
    private readonly TitleStore _titles;
    private readonly MatchStore _matches;
    private readonly OverrideStore _overrides;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly HashSet<int> _returned = []; // by the run that is going: one runs at a time
    private readonly object _gate = new();
    private Task? _current;
    private bool _again;
    private bool _started;
    private bool _disposed;
    private MetadataProblem? _keyBlock;
    private (string? Tmdb, string? Omdb, bool Wikidata) _blockedKeys;
    private readonly Func<MetadataProblem?> _standIn;
    private readonly TimeProvider _time;
    private ITimer? _resumeTimer;

    /// <param name="standIn">Why the last search was answered by OMDb in TMDB's place. Null when it was not.</param>
    public IdentificationService(
        LibraryDatabase db,
        IMetadataProvider provider,
        IFileProbe probe,
        Connectivity connectivity,
        SettingsStore settings,
        ActivityHub hub,
        TimeProvider? timeProvider = null,
        Func<MetadataProblem?>? standIn = null)
    {
        _db = db;
        _provider = provider;
        _probe = probe;
        _connectivity = connectivity;
        _settings = settings;
        _hub = hub;
        _time = timeProvider ?? TimeProvider.System;
        _standIn = standIn ?? (() => null);
        _files = new FileStore(db);
        _titles = new TitleStore(db, timeProvider);
        _matches = new MatchStore(db, _time);
        _matches.TitleReturned += id => _returned.Add(id);
        _overrides = new OverrideStore(db);
    }

    /// <summary>Raised after a run with the archived titles its files brought back to the library.</summary>
    public event Action<IReadOnlyList<int>>? TitlesReturned;

    /// <summary>Starts reacting to the connection coming back and to a new TMDB key, and runs once.</summary>
    public void Start()
    {
        CancellationToken ct;
        lock (_gate)
        {
            if (_started || _disposed) return;
            _started = true;
            ct = _lifetime.Token;
        }

        _connectivity.Changed += OnConnectivityChanged;
        _settings.Changed += OnSettingsChanged;
        _hub.StatusChanged += OnStatusChanged;
        _ = RunPendingAsync(ct);
    }

    /// <summary>
    /// Tries the key again after it was rejected or found missing, and runs. For a key saved again as it was and for a
    /// rescan the person asked for: a key can start working without changing (OMDb activates one by e-mail).
    /// </summary>
    public void LiftKeyBlock()
    {
        CancellationToken ct;
        lock (_gate)
        {
            if (_disposed) return;
            _keyBlock = null;
            ct = _lifetime.Token;
        }

        _ = RunPendingAsync(ct);
    }

    /// <summary>
    /// Identifies every pending and offline file. One run at a time: a request made during a run schedules
    /// one more after it, and the returned task completes when both are done. Never throws. Problems go to
    /// the activity log.
    /// </summary>
    public Task RunPendingAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            if (_disposed) return Task.CompletedTask;
            if (_current is { } running)
            {
                _again = true;
                return running;
            }

            return _current = Task.Run(() => RunLoopAsync(ct), CancellationToken.None);
        }
    }

    /// <summary>Completes when no run is going (including any run scheduled behind it).</summary>
    public Task WhenIdleAsync()
    {
        lock (_gate) return _current ?? Task.CompletedTask;
    }

    public void Dispose()
    {
        Task? running;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            running = _current;
        }

        _connectivity.Changed -= OnConnectivityChanged;
        _settings.Changed -= OnSettingsChanged;
        _hub.StatusChanged -= OnStatusChanged;
        _lifetime.Cancel();
        _resumeTimer?.Dispose();
        running?.Wait(DisposeWait);
        _lifetime.Dispose();
    }

    private void OnConnectivityChanged(bool online)
    {
        if (!online) return;

        CancellationToken ct;
        lock (_gate)
        {
            if (_disposed) return;
            ct = _lifetime.Token;
        }

        _ = RunPendingAsync(ct);
    }

    private void OnSettingsChanged(AppSettings settings)
    {
        CancellationToken ct;
        lock (_gate)
        {
            if (_disposed || _keyBlock is null || KeysOf(settings) == _blockedKeys) return;
            ct = _lifetime.Token;
        }

        _ = RunPendingAsync(ct);
    }

    // A request made outside the run got an answer with the key that was rejected: the client marks it as working.
    private void OnStatusChanged(StatusSnapshot status)
    {
        CancellationToken ct;
        lock (_gate)
        {
            if (_disposed || _keyBlock is not { Reason: UnavailableReason.KeyRejected } block) return;
            if ((block.Service == ApiService.Omdb ? status.RatingsKeyState : status.KeyState) != KeyState.Ok) return;

            _keyBlock = null;
            ct = _lifetime.Token;
        }

        _ = RunPendingAsync(ct);
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        while (true)
        {
            try
            {
                await RunOnceAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                lock (_gate)
                {
                    _current = null;
                    _again = false;
                }

                return;
            }

            lock (_gate)
            {
                if (!_again)
                {
                    _current = null;
                    return;
                }

                _again = false;
            }
        }
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        try
        {
            // A scan is background work: it leaves part of each request budget for what the person asks for.
            using (ApiBudget.BackgroundScope()) await ProcessAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e)
        {
            _hub.Log(ActivityLevel.Error, "Identification stopped on an error.", e.Message);
        }
    }

    // ---- One run ----

    private sealed class Run
    {
        public Run(IMetadataProvider provider, TitleStore titles)
        {
            Provider = new CachingProvider(provider);
            var names = new LocalShowNames(titles);
            Identifier = new Identifier(Provider) { LocalShows = names.Find };
            Names = names;
        }

        public CachingProvider Provider { get; }

        public Identifier Identifier { get; }

        public LocalShowNames Names { get; }

        public Dictionary<ProvisionalKey, int> Provisional { get; } = [];

        public HashSet<(int TitleId, int Season)> StoredSeasons { get; } = [];

        public int Waiting { get; set; }

        /// <summary>
        /// The limit that made OMDb answer in TMDB's place at some point of the run. It stays for the rest of the run,
        /// whose searches are answered once.
        /// </summary>
        public MetadataProblem? StandingInFor { get; set; }

        /// <summary>The limit that files OMDb could not place in TMDB's stead wait for. Null when none do.</summary>
        public MetadataProblem? WaitsForLimit { get; set; }

        /// <summary>How many missing files the run's matches replaced with a new copy.</summary>
        public int Replaced { get; set; }

        /// <summary>The files sent to review for a server error since the provider last answered a request.</summary>
        public List<MediaFileRow> Unanswered { get; } = [];

        /// <summary><see cref="CachingProvider.Answered"/> when the last of <see cref="Unanswered"/> was added.</summary>
        public int AnsweredAtFailure { get; set; }
    }

    private readonly record struct ProvisionalKey(string Title, TitleKind Kind, int FolderId, string ShowFolder);

    private async Task ProcessAsync(CancellationToken ct)
    {
        // Parses stored by an older parser are redone first, and the files they may have misled are queued again.
        ParseUpgrade.Run(_db);

        var edited = EditedPlaceholders();
        // Disabled folders wait until they are switched on again. Removed ones have no files left.
        var work = _files.ByStatusInEnabledFolders("pending").Concat(_files.ByStatusInEnabledFolders("offline"))
            .Where(f => !f.Missing)
            .OrderBy(f => f.FolderId)
            // Episodes first: a film in a show's folder is placed by the show its neighbours turned out to be.
            .ThenBy(f => f.Parsed.Kind != MediaKind.Episode)
            // An OVA is placed among the specials of the show its neighbours turned out to be.
            .ThenBy(f => OvaSpecials.IsOva(f.Parsed))
            .ThenBy(f => f.RelPath, StringComparer.OrdinalIgnoreCase)
            .ToList();

        Run? run = null;
        try
        {
            _hub.SetPendingIdentification(work.Count);
            if (work.Count == 0)
            {
                ShowPause(null, 0);
                return;
            }

            run = NewRun();
            var stop = StopBeforeStart(_settings.Load());
            run.Waiting = work.Count;
            if (stop is null) _hub.SetIdentificationPause(null); // the run is working on them

            foreach (var file in work)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    // The user may have removed or switched off the folder while the pass ran.
                    if (!_files.IsActive(file.Id))
                    {
                        run.Waiting--;
                        _hub.SetPendingIdentification(run.Waiting);
                        continue;
                    }

                    if (RestoreUserMatch(file, run)) continue;

                    if (stop is not null) MarkUnreachable(file, run);
                    else stop = await IdentifyAsync(file, run, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception) when (!_files.IsActive(file.Id))
                {
                    // Its folder was removed or switched off while the file was being identified.
                    run.Waiting--;
                    _hub.SetPendingIdentification(run.Waiting);
                }
                catch (Exception e)
                {
                    _hub.Log(ActivityLevel.Error, $"Couldn't identify {Path.GetFileName(file.RelPath)}.", e.Message);
                }
            }

            _hub.SetPendingIdentification(run.Waiting);
            ShowPause(stop ?? run.WaitsForLimit, run.Waiting);
        }
        finally
        {
            CarryPlaceholderEdits(edited);
            _titles.DeleteUnkeptProvisional();
            if (run is { Replaced: > 0 }) LogReplaced(run.Replaced);
            ReportReturned();
        }
    }

    private void ReportReturned()
    {
        if (_returned.Count == 0) return;

        int[] titles = [.. _returned];
        _returned.Clear();
        TitlesReturned?.Invoke(titles);
    }

    // One line for the run, however many files it was.
    private void LogReplaced(int count) => _hub.Log(
        ActivityLevel.Info,
        count == 1
            ? "1 new copy took the place of a missing file"
            : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{count} new copies took the place of missing files"),
        count == 1 ? "It kept the watch progress and match of the file it replaced." : "They kept the watch progress and matches of the files they replaced.");

    private sealed record EditedPlaceholder(int TitleId, ProvisionalKey Key);

    /// <summary>
    /// Placeholder titles the user renamed, chose a poster for or marked watched, with the key that says which files are
    /// theirs.
    /// </summary>
    private List<EditedPlaceholder> EditedPlaceholders()
    {
        var edited = _overrides.All()
            .Where(o => o.Kind == TargetKind.Title && (o.DisplayName is not null || o.PosterPath is not null))
            .Select(o => o.TargetId)
            .Concat(_titles.MarkedProvisional())
            .ToHashSet();
        if (edited.Count == 0) return [];

        return _titles.ProvisionalLinks()
            .Where(l => edited.Contains(l.TitleId))
            .DistinctBy(l => l.TitleId)
            .Select(l => new EditedPlaceholder(l.TitleId, KeyOf(l.Parsed.Title, l.Kind, l.FolderId, l.Parsed.ShowFolder)))
            .ToList();
    }

    /// <summary>
    /// An edited placeholder whose files all went to one title hands that title its name and its poster (each when
    /// the title has none) and its watched mark.
    /// </summary>
    private void CarryPlaceholderEdits(List<EditedPlaceholder> edited)
    {
        foreach (var placeholder in edited)
        {
            var files = _files.ByFolder(placeholder.Key.FolderId)
                .Where(f => KeyOf(f.Parsed.Title, f.Parsed.Kind == MediaKind.Episode ? TitleKind.Show : TitleKind.Movie,
                    f.FolderId, f.Parsed.ShowFolder) == placeholder.Key)
                .Select(f => f.Id)
                .ToList();
            _matches.CarryPlaceholderEdits(placeholder.TitleId, files);
        }
    }

    private Run NewRun()
    {
        var run = new Run(_provider, _titles);
        foreach (var link in _titles.ProvisionalLinks())
        {
            run.Provisional[KeyOf(link.Parsed.Title, link.Kind, link.FolderId, link.Parsed.ShowFolder)] = link.TitleId;
        }

        return run;
    }

    /// <summary>
    /// Nothing is asked of the service when we already know it cannot answer: offline, or the key that failed
    /// is still the saved one. A key that changed since the failure lifts the pause.
    /// </summary>
    private MetadataProblem? StopBeforeStart(AppSettings settings)
    {
        var keys = KeysOf(settings);
        lock (_gate)
        {
            if (_keyBlock is not null && keys != _blockedKeys) _keyBlock = null;
            if (_keyBlock is { } block) return block;
        }

        return _connectivity.IsOnline ? null : new MetadataProblem(UnavailableReason.Offline, ServiceInUse(settings));
    }

    // The service titles are found with, as MetadataSources picks it. Null when none is on.
    private static ApiService? ServiceInUse(AppSettings settings) => settings.TitleService;

    /// <summary>
    /// Publishes why the files left over wait, as the status bar's state and as one log entry that follows it, or
    /// takes both away when the run asked about every file.
    /// </summary>
    private void ShowPause(MetadataProblem? stop, int waiting)
    {
        if (stop is null || waiting == 0)
        {
            _hub.SetIdentificationPause(null);
            _hub.Resolve(PauseKey);
            return;
        }

        _hub.SetIdentificationPause(stop);
        var left = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{waiting} left to identify.");
        var (message, hint) = stop switch
        {
            { Reason: UnavailableReason.Offline } => ("Identification paused.", "Offline. It resumes when the connection is back."),
            { Reason: UnavailableReason.NoKey } => ("Identification paused.", ProblemText.Line(stop, _time) + "."),
            { Reason: UnavailableReason.KeyRejected } => ("Identification paused.", ProblemText.Line(stop, _time)),
            { RetryAt: { } at } => ($"Identification paused until {ProblemText.Clock(at, _time)}.", $"{ProblemText.Title(stop)}. {left}"),
            _ => ("Identification paused.", $"{ProblemText.Title(stop)}. {left}"),
        };
        _hub.Log(ActivityLevel.Warning, message, hint, PauseKey);
    }

    /// <summary>
    /// A file the user matched is never identified again. A rescan may have reset it to pending, so its
    /// status goes back to matched, with no call to TMDB and whatever state the run is in.
    /// </summary>
    private bool RestoreUserMatch(MediaFileRow file, Run run)
    {
        if (!_matches.HasUserMatch(file.Id)) return false;

        _matches.RestoreMatched(file.Id);
        run.Waiting--;
        _hub.SetPendingIdentification(run.Waiting);
        return true;
    }

    /// <summary>Identifies one file. Returns why the run must stop, or null.</summary>
    private async Task<MetadataProblem?> IdentifyAsync(MediaFileRow file, Run run, CancellationToken ct)
    {
        if (_files.TryFullPath(file) is not { } fullPath)
        {
            // Its folder was just removed: the file is done with, so it stops counting as waiting.
            run.Waiting--;
            _hub.SetPendingIdentification(run.Waiting);
            return null;
        }

        // One read gives both, and each is kept so the file is read once.
        var (duration, tags) = (file.DurationS, file.Tags);
        if ((duration is null || tags is null) && await _probe.ProbeAsync(fullPath, ct).ConfigureAwait(false) is { } read)
        {
            if (duration is null && read.DurationS is > 0 and var seconds)
            {
                duration = seconds;
                _files.SetDuration(file.Id, seconds);
            }

            if (tags is null)
            {
                tags = read.Tags;
                _files.SetTags(file.Id, read.Tags);
            }
        }

        var context = EpisodeContext.Of(file, duration, _files);
        var outcome = await TryOvaSpecialAsync(file, run, ct).ConfigureAwait(false)
                      ?? await TryRuleAsync(file, run, context, ct).ConfigureAwait(false)
                      ?? await TryShowFolderFilmAsync(file, run, ct).ConfigureAwait(false)
                      ?? new Outcome(await run.Identifier.IdentifyAsync(file.Parsed, fullPath, duration, tags, ct, context).ConfigureAwait(false));
        var result = outcome.Result;
        if (_standIn() is { Reason: UnavailableReason.RateLimited } standIn) run.StandingInFor = standIn;

        switch (result.Status)
        {
            case IdentificationStatus.Matched:
                await StoreMatchAsync(file, outcome, run, ct).ConfigureAwait(false);
                break;
            case IdentificationStatus.NeedsReview when run.StandingInFor is { } limit:
                // OMDb was asked in TMDB's place and gave no sure answer. TMDB may, once its limit frees up.
                _matches.SetProvisional(file.Id, ProvisionalFor(file, run));
                run.WaitsForLimit = WaitForLimit(limit, ResumeAfterLimit);
                return null;
            case IdentificationStatus.NeedsReview:
                var reviewTitle = outcome.TitleId ?? (result.Title is { Kind: TitleKind.Show } known
                    ? _titles.Upsert(known) : ProvisionalFor(file, run));
                _matches.SetReview(file.Id, result.Candidates, reviewTitle);
                break;
            case IdentificationStatus.Failed:
                if (ServiceStoppedAnswering(file, run)) return StopNotAnswering(run, result.Problem);

                _matches.SetReview(file.Id, [], ProvisionalFor(file, run));
                break;
            case IdentificationStatus.NoKey when IsAboutFile(result.Problem):
                _matches.SetReview(file.Id, [], ProvisionalFor(file, run));
                break;
            default:
                _matches.SetProvisional(file.Id, ProvisionalFor(file, run));
                return StopFor(result);
        }

        run.Waiting--;
        _hub.SetPendingIdentification(run.Waiting);
        return null;
    }

    // A key is missing for the service this one title belongs to (a TMDB title in a library found with OMDb's key, or
    // the other way round) while the key titles are found with is set: the other files can still be asked about.
    private bool IsAboutFile(MetadataProblem? problem) =>
        problem is { Service: not null } && _settings.Load().CanFindTitles;

    /// <summary>
    /// Counts a server error for a file. True once <see cref="MaxFailuresInARow"/> requests failed with no answer in
    /// between: the errors are then the service's, whatever was asked.
    /// </summary>
    private static bool ServiceStoppedAnswering(MediaFileRow file, Run run)
    {
        if (run.Provider.Answered != run.AnsweredAtFailure) run.Unanswered.Clear();
        run.AnsweredAtFailure = run.Provider.Answered;
        run.Unanswered.Add(file);
        return run.Provider.FailedInARow >= MaxFailuresInARow;
    }

    // The files the errors sent to review since the service last answered go back to waiting, with the file that hit
    // the limit: the next run asks about them again.
    private MetadataProblem StopNotAnswering(Run run, MetadataProblem? problem)
    {
        foreach (var file in run.Unanswered) _matches.SetProvisional(file.Id, ProvisionalFor(file, run));
        run.Waiting += run.Unanswered.Count - 1;
        run.Unanswered.Clear();

        ScheduleResume(ResumeAfterLimit);
        return new MetadataProblem(
            UnavailableReason.ServerError, problem?.Service ?? ServiceInUse(_settings.Load()), _time.GetUtcNow() + ResumeAfterLimit);
    }

    private MetadataProblem StopFor(IdentificationResult result)
    {
        var problem = result.Problem ?? new MetadataProblem(UnavailableReason.Offline);
        var service = problem.Service ?? ServiceInUse(_settings.Load());
        switch (result.Status)
        {
            case IdentificationStatus.NoKey:
            case IdentificationStatus.KeyRejected:
                var block = new MetadataProblem(
                    result.Status == IdentificationStatus.NoKey ? UnavailableReason.NoKey : UnavailableReason.KeyRejected,
                    result.Status == IdentificationStatus.NoKey ? problem.Service : service);
                BlockKey(block);
                return block;
            case IdentificationStatus.Limited:
                // The connection is fine. The app has used up the requests it allows itself for now.
                return WaitForLimit(problem with { Service = service }, ResumeMargin);
            default:
                _connectivity.ReportOffline();
                return new MetadataProblem(UnavailableReason.Offline, service);
        }
    }

    private MetadataProblem WaitForLimit(MetadataProblem limit, TimeSpan atLeast)
    {
        var now = _time.GetUtcNow();
        var wait = limit.RetryAt is { } at ? at + ResumeMargin - now : ResumeAfterLimit;
        if (wait < atLeast) wait = atLeast;
        ScheduleResume(wait);
        return new MetadataProblem(UnavailableReason.RateLimited, limit.Service, now + wait);
    }

    // The files left over wait with the status they have when the service is out of reach, and one timer starts the
    // next run. A later stop moves the timer to its own time.
    private void ScheduleResume(TimeSpan wait)
    {
        lock (_gate)
        {
            if (_disposed) return;

            var ct = _lifetime.Token;
            _resumeTimer?.Dispose();
            _resumeTimer = _time.CreateTimer(_ => _ = RunPendingAsync(ct), null, wait, Timeout.InfiniteTimeSpan);
        }
    }

    private void BlockKey(MetadataProblem block)
    {
        var keys = KeysOf(_settings.Load());
        lock (_gate)
        {
            _keyBlock = block;
            _blockedKeys = keys;
        }
    }

    /// <summary>A file the run will not ask about keeps (or gets) a provisional title and the status offline.</summary>
    private void MarkUnreachable(MediaFileRow file, Run run)
    {
        // Already offline with its provisional title: a rescan would have reset it to pending if the name changed.
        if (file.Status == "offline") return;

        _matches.SetProvisional(file.Id, ProvisionalFor(file, run));
    }

    // ---- Match rules ----

    private sealed record Outcome(
        IdentificationResult Result, int? TitleId = null, IReadOnlyList<SeasonDetails>? FetchedSeasons = null);

    /// <summary>
    /// An episode inside a show folder that has a rule for its parsed title goes to the rule's show without
    /// asking TMDB which show it is. Movies and loose files never use rules.
    /// </summary>
    private async Task<Outcome?> TryRuleAsync(MediaFileRow file, Run run, EpisodeContext context, CancellationToken ct)
    {
        var parsed = file.Parsed;
        if (parsed.Kind != MediaKind.Episode || string.IsNullOrEmpty(parsed.ShowFolder)) return null;
        if (_matches.FindRule(file.FolderId, parsed.ShowFolder, parsed.Title) is not { } titleId) return null;
        if (_titles.Get(titleId) is not { Kind: TitleKind.Show, TmdbId: not null } show) return null;

        try
        {
            var fetched = new List<SeasonDetails>();
            context = context.ForShow(show.Name, show.Year, () => run.Provider.GetNumberingAsync(show.TmdbId.Value, ct));
            var match = await ResolveRuleEpisodesAsync(show, parsed, preferStored: true, fetched, run, context, ct).ConfigureAwait(false);

            // The file's own season came from storage and may be stale (a new episode, or a name TMDB has filled in
            // since): ask TMDB once more when it gave no episode. Other seasons the lookup fetched say nothing about that.
            var number = parsed.Season ?? 1;
            if (match is not { Episodes.Count: > 0 } && fetched.All(s => s.Season != number))
            {
                match = await ResolveRuleEpisodesAsync(show, parsed, preferStored: false, fetched, run, context, ct).ConfigureAwait(false);
            }

            if (match is null)
            {
                var candidate = new SearchCandidate(
                    show.TmdbId!.Value, TitleKind.Show, show.Name, null, show.Year, 0, show.Rating, show.PosterPath, show.Overview);
                return new Outcome(new IdentificationResult(IdentificationStatus.NeedsReview, DetailsOf(show), [], 1.0, [candidate], "rule"), show.Id);
            }

            // Other seasons read only to look a title up are not stored unless the file landed in one.
            var episodes = match.Episodes;
            var keep = fetched.Where(s => s.Season == number || s.Season == 0 || episodes.Any(e => e.Season == s.Season)).ToList();
            return new Outcome(
                new IdentificationResult(IdentificationStatus.Matched, DetailsOf(show), episodes, 1.0, [], "rule", Part: match.Part), show.Id, keep);
        }
        catch (MetadataUnavailableException e)
        {
            return new Outcome(Identifier.Unavailable(e));
        }
    }

    /// <summary>
    /// A file of an OVA folder lying among a show's episodes is placed among the show's specials by position (see
    /// <see cref="OvaSpecials"/>). Null leaves the file to the rule or the search, which send it to review.
    /// </summary>
    private async Task<Outcome?> TryOvaSpecialAsync(MediaFileRow file, Run run, CancellationToken ct)
    {
        var parsed = file.Parsed;
        if (!OvaSpecials.IsOva(parsed)) return null;

        var titleId = _matches.FindRule(file.FolderId, parsed.ShowFolder!, parsed.Title) ?? _matches.ShowAround(file.FolderId, file.RelPath);
        if (titleId is not { } id || _titles.Get(id) is not { Kind: TitleKind.Show, TmdbId: not null } show) return null;

        try
        {
            var groups = OvaSpecials.GroupsOf(await WithLengthsAsync(_files.Below(file.FolderId, parsed.ShowFolder!), ct).ConfigureAwait(false), parsed.Title);
            var fetched = new List<SeasonDetails>();
            var special = await SpecialIn(preferStored: true).ConfigureAwait(false);
            if (special is null && fetched.Count == 0) special = await SpecialIn(preferStored: false).ConfigureAwait(false);
            return special is null
                ? null
                : new Outcome(
                    new IdentificationResult(IdentificationStatus.Matched, DetailsOf(show), [special], 1.0, [], "auto"), show.Id, fetched);

            async Task<EpisodeDetails?> SpecialIn(bool preferStored) =>
                await RuleSeasonAsync(show, 0, preferStored, fetched, run, ct).ConfigureAwait(false) is { } specials
                    ? OvaSpecials.Assign(file.Id, groups, specials)
                    : null;
        }
        catch (MetadataUnavailableException e)
        {
            // An error about the specials alone would let the search take the file for something else. The search that
            // follows meets any other problem too, and reports it.
            return e.Reason is UnavailableReason.ServerError or UnavailableReason.Refused ? new Outcome(Identifier.Unavailable(e)) : null;
        }
    }

    // The lengths tell the specials that are episodes from the shorts, so every file of the folders must have its own.
    private async Task<IReadOnlyList<MediaFileRow>> WithLengthsAsync(IReadOnlyList<MediaFileRow> files, CancellationToken ct)
    {
        var all = new List<MediaFileRow>(files.Count);
        foreach (var file in files)
        {
            if (file.DurationS is null && OvaSpecials.IsOva(file.Parsed) && _files.TryFullPath(file) is { } path
                && await _probe.ProbeAsync(path, ct).ConfigureAwait(false) is { DurationS: > 0 and var seconds } read)
            {
                _files.SetDuration(file.Id, seconds);
                if (file.Tags is null) _files.SetTags(file.Id, read.Tags);
                all.Add(file with { DurationS = seconds, Tags = file.Tags ?? read.Tags });
            }
            else
            {
                all.Add(file);
            }
        }

        return all;
    }

    private static TitleDetails DetailsOf(TitleRow show) => new(
        show.TmdbId!.Value, TitleKind.Show, show.Name, show.Year, show.EndYear, show.Overview, show.Rating, show.PosterPath, null, [],
        ImdbRating: show.ImdbRating, TmdbRating: show.TmdbRating, RatingFrom: show.RatingFrom);

    /// <summary>
    /// A file with no episode number and no id of its own, lying among the episodes of one show, is that show's
    /// special when exactly one has its name (see <see cref="EpisodeResolver.ResolveFilm"/>). The specials stored
    /// with the show are read first and TMDB is asked once when they give nothing. Null leaves the file to be
    /// identified as a film.
    /// </summary>
    private async Task<Outcome?> TryShowFolderFilmAsync(MediaFileRow file, Run run, CancellationToken ct)
    {
        var parsed = file.Parsed;
        if (parsed.Kind != MediaKind.Movie || parsed.TmdbId is not null || parsed.ImdbId is not null) return null;
        if (_matches.ShowAround(file.FolderId, file.RelPath) is not { } titleId) return null;
        if (_titles.Get(titleId) is not { Kind: TitleKind.Show, TmdbId: not null } show) return null;

        try
        {
            var fetched = new List<SeasonDetails>();
            var match = await FilmIn(preferStored: true).ConfigureAwait(false);
            if (match is null && fetched.Count == 0) match = await FilmIn(preferStored: false).ConfigureAwait(false);
            return match is null
                ? null
                : new Outcome(
                    new IdentificationResult(IdentificationStatus.Matched, DetailsOf(show), match.Episodes, 1.0, [], "auto", Part: match.Part),
                    show.Id, fetched);

            async Task<EpisodeMatch?> FilmIn(bool preferStored) =>
                await RuleSeasonAsync(show, 0, preferStored, fetched, run, ct).ConfigureAwait(false) is { } specials
                    ? EpisodeResolver.ResolveFilm(parsed, show.Name, specials)
                    : null;
        }
        catch (MetadataUnavailableException e)
        {
            // An error about the specials alone would let the search take the file for something else. The search that
            // follows meets any other problem too, and reports it.
            return e.Reason is UnavailableReason.ServerError or UnavailableReason.Refused ? new Outcome(Identifier.Unavailable(e)) : null;
        }
    }

    /// <summary>
    /// The same episode lookup as the identifier's, other seasons included, reading stored seasons first when
    /// <paramref name="preferStored"/> is set. The show's season list is asked of TMDB only when a title has
    /// to be looked up in the other seasons.
    /// </summary>
    private Task<EpisodeMatch?> ResolveRuleEpisodesAsync(
        TitleRow show, ParsedMedia parsed, bool preferStored, List<SeasonDetails> fetched, Run run, EpisodeContext context,
        CancellationToken ct) =>
        EpisodeResolver.ResolveAsync(
            parsed,
            number => RuleSeasonAsync(show, number, preferStored, fetched, run, ct),
            () => RuleSeasonNumbersAsync(show, run, ct),
            context);

    private static async Task<IReadOnlyList<int>> RuleSeasonNumbersAsync(TitleRow show, Run run, CancellationToken ct)
    {
        try
        {
            return (await run.Provider.GetTitleAsync(show.TmdbId!.Value, TitleKind.Show, ct).ConfigureAwait(false)).SeasonNumbers;
        }
        catch (MetadataUnavailableException e) when (e.Reason == UnavailableReason.NotFound)
        {
            return [];
        }
    }

    private async Task<SeasonDetails?> RuleSeasonAsync(
        TitleRow show, int season, bool preferStored, List<SeasonDetails> fetched, Run run, CancellationToken ct)
    {
        if (preferStored && _titles.GetSeason(show.Id, season) is { } stored) return stored;

        try
        {
            var details = await run.Provider.GetSeasonAsync(show.TmdbId!.Value, season, ct).ConfigureAwait(false);
            fetched.Add(details);
            return details;
        }
        catch (MetadataUnavailableException e) when (e.Reason == UnavailableReason.NotFound)
        {
            return null;
        }
    }

    // ---- Storing ----

    private async Task StoreMatchAsync(MediaFileRow file, Outcome outcome, Run run, CancellationToken ct)
    {
        var result = outcome.Result;
        var title = result.Title!;
        var titleId = outcome.TitleId ?? _titles.Upsert(title);
        var episodeIds = new List<int>();

        if (title.Kind == TitleKind.Show)
        {
            if (run.Provider.ReadNumbering(title.TmdbId) is { } numbering)
                run.Names.Add(title.TmdbId, title.Name, numbering.Seasons);

            var seasons = outcome.FetchedSeasons;
            if (seasons is null)
            {
                // The identifier read these seasons through the cache, so asking again costs nothing.
                var list = new List<SeasonDetails>();
                foreach (var number in result.Episodes.Select(e => e.Season).Distinct())
                {
                    list.Add(await run.Provider.GetSeasonAsync(title.TmdbId, number, ct).ConfigureAwait(false));
                }

                seasons = list;
            }

            foreach (var season in seasons)
            {
                if (run.StoredSeasons.Add((titleId, season.Season)) || season.IsUnlisted) _titles.StoreSeason(titleId, season, result.Episodes);
            }

            episodeIds.AddRange(_titles.EpisodeIds(titleId, result.Episodes.Select(e => (e.Season, e.Number))));
        }

        _matches.SetMatch(file.Id, titleId, episodeIds, result.Confidence, result.Source, out var replaced, result.Part);
        run.Replaced += replaced;
    }

    private int ProvisionalFor(MediaFileRow file, Run run)
    {
        var parsed = file.Parsed;
        var kind = parsed.Kind == MediaKind.Episode ? TitleKind.Show : TitleKind.Movie;
        var name = string.IsNullOrWhiteSpace(parsed.Title) ? Path.GetFileNameWithoutExtension(file.RelPath) : parsed.Title;
        var key = KeyOf(name, kind, file.FolderId, parsed.ShowFolder);
        if (run.Provisional.TryGetValue(key, out var existing)) return existing;

        var year = kind == TitleKind.Movie ? parsed.Year : null;
        var id = _titles.ArchivedProvisional(name, kind, year) ?? _titles.UpsertProvisional(name, kind, year);
        run.Provisional[key] = id;
        return id;
    }

    private static ProvisionalKey KeyOf(string title, TitleKind kind, int folderId, string? showFolder) =>
        new(TitleNormalizer.Normalize(title), kind, folderId, showFolder ?? "");

    private static (string? Tmdb, string? Omdb, bool Wikidata) KeysOf(AppSettings settings) =>
        (NormalizeKey(settings.TmdbKey), NormalizeKey(settings.OmdbKey), settings.Wikidata);

    private static string? NormalizeKey(string? key) => string.IsNullOrWhiteSpace(key) ? null : key.Trim();

    // ---- Per-run cache ----

    /// <summary>
    /// Answers repeated questions from memory for the length of one run, so a show's details and each of
    /// its seasons are fetched once however many episodes are identified. A run is sequential, so there is
    /// no locking. A failure is kept only when TMDB answered with an error for that id. Being offline or
    /// having a bad key is not remembered. It also counts what the source said to the requests it sent on: a kept
    /// answer or failure handed out again is no new request and counts for nothing.
    /// </summary>
    private sealed class CachingProvider(IMetadataProvider inner) : IMetadataProvider
    {
        /// <summary>How many requests failed with a server error since the last one that was answered.</summary>
        public int FailedInARow { get; private set; }

        /// <summary>How many requests were answered, "no such title" included.</summary>
        public int Answered { get; private set; }

        private readonly Dictionary<(int, TitleKind), Task<TitleDetails>> _titles = [];
        private readonly Dictionary<(int, int), Task<SeasonDetails>> _seasons = [];
        private readonly Dictionary<int, Task<ShowNumbering?>> _numbering = [];
        private readonly Dictionary<(string, int?, TitleKind), Task<IReadOnlyList<SearchCandidate>>> _searches = [];

        public Task<IReadOnlyList<SearchCandidate>> SearchAsync(string title, int? year, TitleKind kind, CancellationToken ct) =>
            Cached(_searches, (title.ToUpperInvariant(), year, kind), () => inner.SearchAsync(title, year, kind, ct));

        public Task<IReadOnlyList<SearchCandidate>> SearchAnyAsync(string query, CancellationToken ct) =>
            Counted(() => inner.SearchAnyAsync(query, ct));

        public Task<(int TmdbId, TitleKind Kind)?> FindByImdbIdAsync(string imdbId, CancellationToken ct) =>
            Counted(() => inner.FindByImdbIdAsync(imdbId, ct));

        public Task<TitleDetails> GetTitleAsync(int tmdbId, TitleKind kind, CancellationToken ct) =>
            Cached(_titles, (tmdbId, kind), () => inner.GetTitleAsync(tmdbId, kind, ct));

        public Task<SeasonDetails> GetSeasonAsync(int showTmdbId, int season, CancellationToken ct) =>
            Cached(_seasons, (showTmdbId, season), () => inner.GetSeasonAsync(showTmdbId, season, ct));

        public ShowNumbering? ReadNumbering(int id) =>
            _numbering.GetValueOrDefault(id) is { IsCompletedSuccessfully: true } task ? task.Result : null;

        public Task<ShowNumbering?> GetNumberingAsync(int showTmdbId, CancellationToken ct) =>
            Cached(_numbering, showTmdbId, () => inner.GetNumberingAsync(showTmdbId, ct));

        private async Task<T> Counted<T>(Func<Task<T>> ask)
        {
            try
            {
                var answer = await ask().ConfigureAwait(false);
                FailedInARow = 0;
                Answered++;
                return answer;
            }
            catch (MetadataUnavailableException e) when (e.Reason == UnavailableReason.NotFound)
            {
                FailedInARow = 0;
                Answered++;
                throw;
            }
            catch (MetadataUnavailableException e) when (e.Reason is UnavailableReason.ServerError or UnavailableReason.Refused)
            {
                FailedInARow++;
                throw;
            }
        }

        private async Task<T> Cached<TKey, T>(Dictionary<TKey, Task<T>> cache, TKey key, Func<Task<T>> fetch)
            where TKey : notnull
        {
            if (!cache.TryGetValue(key, out var task))
            {
                task = Counted(fetch);
                cache[key] = task;
            }

            try
            {
                return await task.ConfigureAwait(false);
            }
            catch (Exception e) when (e is not MetadataUnavailableException { IsAboutOneEntry: true })
            {
                cache.Remove(key);
                throw;
            }
        }
    }
}
