using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Playback;
using ReelCabin.Core.Players;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Tests.Support;

/// <summary>Records what the UI asked it to play, and on which thread.</summary>
internal sealed class FakePlayback : IPlaybackService
{
    private readonly List<(int FileId, bool FromStart, int ThreadId)> _played = [];

    public IReadOnlyList<(int FileId, bool FromStart, int ThreadId)> Played
    {
        get
        {
            lock (_played) return _played.ToList();
        }
    }

    public event Action<int, string>? AskFinished;

    /// <summary>The ids passed to <see cref="AnswerFinished"/>, with the answer.</summary>
    public List<(int FileId, bool Finished)> Answers { get; } = [];

    /// <summary>When set, PlayAsync waits for it: a test can keep a start "in progress".</summary>
    public Task? PlayGate { get; set; }

    /// <summary>Raised on the calling thread. The real service raises it on a player thread.</summary>
    public void RaiseAskFinished(int fileId, string title) => AskFinished?.Invoke(fileId, title);

    /// <summary>The player each start asked for, in order. Null for the chosen one.</summary>
    public List<string?> Players { get; } = [];

    public Task PlayAsync(int fileId, bool fromStart, CancellationToken ct, string? playerId = null, PlaybackTracks? tracks = null)
    {
        lock (_played)
        {
            _played.Add((fileId, fromStart, Environment.CurrentManagedThreadId));
            Players.Add(playerId);
        }

        return PlayGate ?? Task.CompletedTask;
    }

    /// <summary>The files opened to see what they are, in order.</summary>
    public List<int> Previewed { get; } = [];

    public Task PreviewAsync(int fileId, CancellationToken ct)
    {
        lock (Previewed) Previewed.Add(fileId);
        return PlayGate ?? Task.CompletedTask;
    }

    /// <summary>When set, WaitUntilOpenAsync waits for it: a test can keep a started player from showing.</summary>
    public Task? OpenGate { get; set; }

    /// <summary>How many starts have got as far as waiting for their player to open.</summary>
    public int Waits { get; private set; }

    public Task WaitUntilOpenAsync(CancellationToken ct)
    {
        Waits++;
        return OpenGate ?? Task.CompletedTask;
    }

    public void AnswerFinished(int fileId, bool finished)
    {
        lock (Answers) Answers.Add((fileId, finished));
    }

    public event Action? ProgressChanged;

    public void RaiseProgressChanged() => ProgressChanged?.Invoke();

    /// <summary>The player a test says is running. Null when nothing plays.</summary>
    public string? CurrentPlayer { get; set; }

    /// <summary>Every SavePositionAsync and StopAsync call, in order: "save", "stop:close" or "stop:leave".</summary>
    public List<string> Calls { get; } = [];

    public Task SavePositionAsync(CancellationToken ct)
    {
        lock (Calls) Calls.Add("save");
        return Task.CompletedTask;
    }

    public Task StopAsync(bool closePlayer, CancellationToken ct)
    {
        lock (Calls) Calls.Add(closePlayer ? "stop:close" : "stop:leave");
        CurrentPlayer = null;
        return Task.CompletedTask;
    }

    public bool CanControlChosenPlayer { get; set; } = true;

    /// <summary>Every PlayControlledAsync call, in order.</summary>
    public List<(int FileId, TimeSpan StartAt, bool Paused)> ControlledPlays { get; } = [];

    /// <summary>What PlayControlledAsync answers. Null by default, as for a player that didn't start.</summary>
    public IControllablePlayer? ControlledPlayer { get; set; }

    /// <summary>When set, PlayControlledAsync answers what it completes with: a test can keep a start "in progress".</summary>
    public Task<IControllablePlayer?>? ControlledGate { get; set; }

    /// <summary>Like the real service, a player that starts is first said to play the file.</summary>
    public async Task<IControllablePlayer?> PlayControlledAsync(int fileId, TimeSpan startAt, bool paused, CancellationToken ct)
    {
        lock (ControlledPlays) ControlledPlays.Add((fileId, startAt, paused));
        var player = ControlledGate is { } gate ? await gate : ControlledPlayer;
        if (player is not null) NowPlayingChanged?.Invoke(fileId);
        return player;
    }

    public event Action<int?>? NowPlayingChanged;

    /// <summary>Raised on the calling thread. The real service raises it on a player thread or the caller's.</summary>
    public void RaiseNowPlayingChanged(int? fileId) => NowPlayingChanged?.Invoke(fileId);
}

/// <summary>Folder actions for a shell whose test adds or removes no folder: the pages only need something to call.</summary>
internal sealed class IdleFolderActions : IFolderActions
{
    public Task<FolderOutcome> AddAsync(string path, FolderContents contents = FolderContents.Titles) => Task.FromResult(FolderOutcome.Done);

    public Task<FolderOutcome> RemoveAsync(int folderId) => Task.FromResult(FolderOutcome.Done);

    public Task<FolderOutcome> SetEnabledAsync(int folderId, bool enabled) => Task.FromResult(FolderOutcome.Done);

    public Task<FolderOutcome> RepointAsync(int folderId, string newPath) => Task.FromResult(FolderOutcome.Done);

    public Task<FolderOutcome> RestoreFilesAsync(IReadOnlyCollection<int> fileIds) => Task.FromResult(FolderOutcome.Done);

    public Task<IgnoredLook> LookAtIgnoredAsync(IgnoredEntry entry) => Task.FromResult(new IgnoredLook(null, "Nothing is there."));

    public Task<FolderOutcome> DeleteIgnoredAsync(IgnoredPreview preview) => Task.FromResult(FolderOutcome.Done);

    public Task<FolderOutcome> MoveIgnoredAsync(IgnoredEntry entry, string targetFolder) => Task.FromResult(FolderOutcome.Done);

    public Task WhenIdleAsync() => Task.CompletedTask;
}

internal static class Posters
{
    /// <summary>A loader for a machine with no posters on disk and no network.</summary>
    public static PosterLoader None() => new((_, _, _) => Task.FromResult<string?>(null));

    /// <summary>A loader that answers <c>local:{path}</c> for every poster and records what it was asked for.</summary>
    public static PosterLoader Local(List<string> asked) => new((path, _, _) =>
    {
        lock (asked) asked.Add(path);
        return Task.FromResult<string?>($"local:{path}");
    });

    /// <summary>Writes a plain PNG of the given size and returns its path.</summary>
    public static string WritePng(string directory, string name, int width, int height)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, name);
        using var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using (var frame = bitmap.Lock())
        {
            var pixels = new byte[frame.RowBytes * height];
            for (var i = 0; i < pixels.Length; i += 4) { pixels[i] = 200; pixels[i + 1] = 80; pixels[i + 2] = 40; pixels[i + 3] = 255; }
            System.Runtime.InteropServices.Marshal.Copy(pixels, 0, frame.Address, pixels.Length);
        }

        bitmap.Save(path, new PngBitmapEncoderOptions());
        return path;
    }
}

/// <summary>An <see cref="ISearchService"/> that answers from lists the test sets.</summary>
internal sealed class FakeSearch : ISearchService
{
    public List<SearchCandidate> Candidates { get; } = [];

    public IReadOnlyList<PersonCandidate> People { get; set; } = [];

    public IReadOnlyList<string> Genres { get; set; } = [];

    public IReadOnlyList<SearchCandidate>? Discoveries { get; set; }

    public Func<CancellationToken, Task<OnlineAnswer<IReadOnlyList<SearchCandidate>>>>? OnDiscover { get; set; }

    /// <summary>Every DiscoverAsync call, in order.</summary>
    public List<DiscoverQuery> Discovered { get; } = [];

    public OnlineState State { get; set; } = OnlineState.Ok;

    public TitleDetails? Details { get; set; }

    public List<string> Queries { get; } = [];

    /// <summary>TMDB ids the library already holds, with the local title id SearchAsync reports for them.</summary>
    public Dictionary<int, int> LibraryIds { get; } = [];

    /// <summary>Answers SearchAsync instead of <see cref="Candidates"/>. A test can hold a search open or look at its token.</summary>
    public Func<string, CancellationToken, Task<SearchResults>>? OnSearch { get; set; }

    public Task<SearchResults> SearchAsync(string query, CancellationToken ct)
    {
        lock (Queries) Queries.Add(query);
        if (OnSearch is not null) return OnSearch(query, ct);

        var online = State == OnlineState.Ok
            ? Candidates.Select(c => new OnlineResult(c, LibraryIds.TryGetValue(c.TmdbId, out var id) ? id : null)).ToList()
            : [];
        return Task.FromResult(new SearchResults([], online, State, People, State == OnlineState.Ok ? null : Problem, Genres));
    }

    /// <summary>Every SearchTitlesAsync call: the text and the kind asked for.</summary>
    public List<(string Query, TitleKind? Kind)> TitleSearches { get; } = [];

    /// <summary>Answers SearchTitlesAsync instead of <see cref="Candidates"/>.</summary>
    public Func<string, CancellationToken, Task<OnlineAnswer<IReadOnlyList<SearchCandidate>>>>? OnSearchTitles { get; set; }

    public Task<OnlineAnswer<IReadOnlyList<SearchCandidate>>> SearchTitlesAsync(string query, TitleKind? kind, CancellationToken ct)
    {
        lock (TitleSearches) TitleSearches.Add((query, kind));
        if (OnSearchTitles is not null) return OnSearchTitles(query, ct);

        IReadOnlyList<SearchCandidate>? found = Problem is null ? Candidates.Where(c => kind is null || c.Kind == kind).ToList() : null;
        return Task.FromResult(Answer(found));
    }

    /// <summary>What GetPersonCreditsAsync answers.</summary>
    public PersonCredits? Credits { get; set; }

    /// <summary>Why an online question gets no answer, when the fake has none to give. Null says nothing.</summary>
    public MetadataProblem? Problem { get; set; }

    private OnlineAnswer<T> Answer<T>(T? value)
        where T : class => new(value, value is null ? Problem : null);

    public Task<OnlineAnswer<PersonCredits>> GetPersonCreditsAsync(int personId, CancellationToken ct) => Task.FromResult(Answer(Credits));

    public Task<OnlineAnswer<IReadOnlyList<SearchCandidate>>> DiscoverAsync(DiscoverQuery query, CancellationToken ct)
    {
        lock (Discovered) Discovered.Add(query);
        return OnDiscover is { } discover ? discover(ct) : Task.FromResult(Answer(Discoveries));
    }

    /// <summary>What GetDetailsWithCastAsync answers. A title not here gets no answer.</summary>
    public Dictionary<(int TmdbId, TitleKind Kind), TitleDetails> WithCast { get; } = [];

    /// <summary>Answers GetDetailsWithCastAsync instead of <see cref="WithCast"/>.</summary>
    public Func<int, CancellationToken, Task<OnlineAnswer<TitleDetails>>>? OnDetailsWithCast { get; set; }

    /// <summary>Every GetDetailsWithCastAsync call, in order.</summary>
    public List<(int TmdbId, TitleKind Kind)> CastRequests { get; } = [];

    public Task<OnlineAnswer<TitleDetails>> GetDetailsWithCastAsync(int tmdbId, TitleKind kind, CancellationToken ct)
    {
        lock (CastRequests) CastRequests.Add((tmdbId, kind));
        if (OnDetailsWithCast is not null) return OnDetailsWithCast(tmdbId, ct);

        return Task.FromResult(new OnlineAnswer<TitleDetails>(WithCast.GetValueOrDefault((tmdbId, kind))));
    }

    /// <summary>Every GetOnlineDetailsAsync call, in order.</summary>
    public List<(int TmdbId, TitleKind Kind)> DetailRequests { get; } = [];

    /// <summary>Answers GetOnlineDetailsAsync (on the calling thread) instead of <see cref="Details"/>. A test can block or flip the hub offline.</summary>
    public Func<int, TitleKind, TitleDetails?>? OnDetails { get; set; }

    public Task<OnlineAnswer<TitleDetails>> GetOnlineDetailsAsync(int tmdbId, TitleKind kind, CancellationToken ct)
    {
        lock (DetailRequests) DetailRequests.Add((tmdbId, kind));
        var answer = OnDetails is null ? Details : OnDetails(tmdbId, kind);
        ct.ThrowIfCancellationRequested(); // like the real client, a request cancelled while it waits ends with the cancellation
        return Task.FromResult(Answer(answer));
    }

    /// <summary>The online seasons this fake knows, by (TMDB id, season). GetOnlineSeasonAsync answers null for the rest.</summary>
    public Dictionary<(int TmdbId, int Season), SeasonDetails> Seasons { get; } = [];

    /// <summary>Every GetOnlineSeasonAsync call, in order.</summary>
    public List<(int TmdbId, int Season)> SeasonRequests { get; } = [];

    /// <summary>Answers GetOnlineSeasonAsync instead of <see cref="Seasons"/>. A test can hold a season open.</summary>
    public Func<int, int, CancellationToken, Task<SeasonDetails?>>? OnSeason { get; set; }

    /// <summary>The seasons as they come when OMDb's scores are asked for too. One that is not here comes from <see cref="Seasons"/>.</summary>
    public Dictionary<(int TmdbId, int Season), SeasonDetails> SeasonsWithOmdb { get; } = [];

    /// <summary>The GetOnlineSeasonAsync calls that asked for OMDb's scores, in order.</summary>
    public List<(int TmdbId, int Season)> OmdbScoreRequests { get; } = [];

    public Task<OnlineAnswer<SeasonDetails>> GetOnlineSeasonAsync(int tmdbId, int season, CancellationToken ct) =>
        GetOnlineSeasonAsync(tmdbId, season, omdbScores: false, ct);

    public async Task<OnlineAnswer<SeasonDetails>> GetOnlineSeasonAsync(int tmdbId, int season, bool omdbScores, CancellationToken ct)
    {
        lock (SeasonRequests)
        {
            SeasonRequests.Add((tmdbId, season));
            if (omdbScores) OmdbScoreRequests.Add((tmdbId, season));
        }

        if (OnSeason is not null) return Answer(await OnSeason(tmdbId, season, ct));

        ct.ThrowIfCancellationRequested();
        if (omdbScores && SeasonsWithOmdb.TryGetValue((tmdbId, season), out var withOmdb)) return Answer(withOmdb);

        return Answer(Seasons.TryGetValue((tmdbId, season), out var hit) ? hit : null);
    }

    public bool CanRefresh { get; set; } = true;

    /// <summary>What the refresh calls answer. A test scripts it.</summary>
    public RefreshOutcome Outcome { get; set; } = new(RefreshState.Updated);

    /// <summary>Every refresh call, as "refresh", "due" or "confirm" with the TMDB id, in order.</summary>
    public List<string> RefreshCalls { get; } = [];

    /// <summary>Runs inside every refresh call with its description, before the outcome comes back. A test changes what the library says here.</summary>
    public Action<string>? OnRefresh { get; set; }

    public Task<RefreshOutcome> RefreshTitleAsync(int tmdbId, TitleKind kind, CancellationToken ct) => Refresh("refresh", tmdbId);

    public Task<RefreshOutcome> RefreshIfDueAsync(int tmdbId, TitleKind kind, CancellationToken ct) => Refresh("due", tmdbId);

    public Task<RefreshOutcome> ConfirmTitleAsync(int tmdbId, TitleKind kind, CancellationToken ct) => Refresh("confirm", tmdbId);

    private Task<RefreshOutcome> Refresh(string call, int tmdbId)
    {
        lock (RefreshCalls) RefreshCalls.Add($"{call}:{tmdbId}");
        OnRefresh?.Invoke(call);
        return Task.FromResult(Outcome);
    }

    /// <summary>What <see cref="RecentSearches"/> answers. A test sets it to show a history.</summary>
    public List<string> Recent { get; } = [];

    /// <summary>Every RememberSearch call, in order.</summary>
    public List<string> Remembered { get; } = [];

    public IReadOnlyList<string> RecentSearches() => Recent.ToList();

    public void RememberSearch(string query) => Remembered.Add(query);

    /// <summary>The palette commands this fake offers. <see cref="Commands"/> filters them like the real service.</summary>
    public List<PaletteCommand> CommandList { get; } = [];

    public IReadOnlyList<PaletteCommand> Commands(string filter) => CommandList
        .Where(c => filter.Length == 0 || c.Label.Split(' ').Any(w => w.StartsWith(filter.Trim(), StringComparison.OrdinalIgnoreCase)))
        .ToList();
}

/// <summary>Builds the title page's collaborators for a test. Every seam is a field the test can read or replace.</summary>
internal sealed class Titles
{
    public Titles(FakeLibrary library, ActivityHub hub, FakePlayback? playback = null)
    {
        Library = library;
        Hub = hub;
        Playback = playback ?? new FakePlayback();
        Search = new FakeSearch();
    }

    public FakeLibrary Library { get; }

    public ActivityHub Hub { get; }

    public FakePlayback Playback { get; }

    public FakeSearch Search { get; }

    public PosterLoader Posters { get; set; } = Support.Posters.None();

    /// <summary>People's photos under a description. None unless a test sets them.</summary>
    public PersonPhotos? People { get; set; }

    public string? Player { get; set; } = "MPC-HC";

    /// <summary>Every player "Play in" can offer. Empty unless a test adds some.</summary>
    public List<PlayerChoice> Players { get; } = [];

    public Func<DeletePreview, Task<bool>> ConfirmDelete { get; set; } = _ => Task.FromResult(true);

    /// <summary>Every "Not a movie or show" question, and what each is answered. By default the dialog is confirmed as it opens.</summary>
    public List<SetAsideViewModel> AsideAsked { get; } = [];

    public Func<SetAsideViewModel, SetAsideAnswer?> AsideAnswer { get; set; } = question => question.Answer();

    /// <summary>Every question asked before a change that can't be taken back, and what each is answered.</summary>
    public List<ConfirmPrompt> Confirmations { get; } = [];

    public bool ConfirmAnswer { get; set; } = true;

    public Func<string, Task<bool?>> AskFinished { get; set; } = _ => Task.FromResult<bool?>(null);

    /// <summary>The dialogs the page asks through. Every question but "Fix match" goes unanswered unless a test sets some.</summary>
    public CardDialogs Dialogs
    {
        get => field ??= CardDialogs.None with { ChooseMatch = AnswerMatch, SetAside = AnswerAside };
        set => field = (value.ChooseMatch == CardDialogs.None.ChooseMatch ? value with { ChooseMatch = AnswerMatch } : value) with { SetAside = AnswerAside };
    }

    private Task<SetAsideAnswer?> AnswerAside(SetAsideViewModel question)
    {
        AsideAsked.Add(question);
        return Task.FromResult(AsideAnswer(question));
    }

    /// <summary>Every time the "Fix match" window was asked for.</summary>
    public List<MatchQuestion> MatchesAsked { get; } = [];

    /// <summary>What the "Fix match" window answers. Null for cancelled.</summary>
    public MatchAnswer? MatchAnswer { get; set; }

    private Task<MatchAnswer?> AnswerMatch(MatchQuestion question)
    {
        MatchesAsked.Add(question);
        return Task.FromResult(MatchAnswer);
    }

    /// <summary>What "Check episodes" answers, given its model. By default the window is cancelled.</summary>
    public Func<ConfirmEpisodeRepairViewModel, ConfirmEpisodeRepairViewModel?> RepairAnswer { get; set; } = _ => null;

    public int Identified { get; private set; }

    /// <summary>What an identification run does and how long it takes.</summary>
    public Func<Task>? OnIdentify { get; set; }

    public int SettingsOpened { get; private set; }

    public int WentBack { get; private set; }

    public List<int> Replaced { get; } = [];

    public PlaybackLauncher Launcher => _launcher ??= new PlaybackLauncher(Playback, Hub, title => AskFinished(title));

    private PlaybackLauncher? _launcher;

    /// <summary>The page's clock: the "Updated 5 min ago" text moves only when a test advances it.</summary>
    public ManualClock Clock { get; } = new();

    /// <summary>The session bar the pages start and join rooms through. Null for a run without watch together.</summary>
    public PartyBarViewModel? Party { get; set; }

    /// <summary>The rating settings the pages follow. Null shows every rating, without vote counts.</summary>
    public RatingSwitches? Ratings { get; set; }

    /// <summary>The fields the pages show.</summary>
    public Func<TitleKind, TitleFields> PageFields { get; set; } = FieldCatalog.OnPage;

    /// <summary>Every show whose missing seasons a page asked for, as (title id, TMDB id).</summary>
    public List<(int TitleId, int TmdbId)> SeasonFills { get; } = [];

    /// <summary>Runs inside every such request: true when seasons were stored. A test changes what the library says here.</summary>
    public Func<int, bool> OnFillSeasons { get; set; } = _ => false;

    public TitleServices Services() => new(
        Library, Search, Hub, Posters, Launcher, () => Player, preview => ConfirmDelete(preview),
        () => { Identified++; return OnIdentify?.Invoke() ?? Task.CompletedTask; })
    {
        Time = Clock,
        Players = () => Players.ToList(),
        Confirm = prompt => { Confirmations.Add(prompt); return Task.FromResult(ConfirmAnswer); },
        ConfirmEpisodeRepair = model => Task.FromResult(RepairAnswer(model)),
        Party = Party,
        Ratings = Ratings,
        PageFields = kind => PageFields(kind),
        Dialogs = Dialogs,
        Owner = Library,
        People = People,
        FillSeasons = (titleId, tmdbId) =>
        {
            lock (SeasonFills) SeasonFills.Add((titleId, tmdbId));
            return Task.FromResult(OnFillSeasons(titleId));
        },
    };

    public TitleNavigation Navigation() => new(() => WentBack++, () => SettingsOpened++, Replaced.Add);

    public TitleViewModel Page(int titleId, bool confirmOnOpen = false) =>
        new(titleId, Services(), Navigation()) { ConfirmOnOpen = confirmOnOpen };

    public TitleViewModel OnlinePage(int tmdbId, TitleKind kind) => TitleViewModel.Online(tmdbId, kind, Services(), Navigation());
}
