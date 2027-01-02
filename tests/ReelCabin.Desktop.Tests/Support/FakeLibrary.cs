using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Parsing;
using ReelCabin.Core.Playback;

namespace ReelCabin.Desktop.Tests.Support;

/// <summary>An in-memory <see cref="IOwnerLibrary"/>: tests set the lists and raise <see cref="Changed"/> themselves.</summary>
internal sealed class FakeLibrary : IOwnerLibrary
{
    public int LinkedFiles { get; set; }

    public int FilesBehindLinks() => LinkedFiles;

    public Dictionary<int, string> FilePathsById { get; } = [];

    public IReadOnlyList<string> FilePaths(IReadOnlyCollection<int> fileIds) =>
        fileIds.Where(FilePathsById.ContainsKey).Select(id => FilePathsById[id]).ToList();

    public List<FolderRow> FolderRows { get; } = [];

    public List<ReviewItem> Review { get; } = [];

    public List<TitleCard> Recent { get; } = [];

    public List<ContinueItem> Continue { get; } = [];

    /// <summary>What <see cref="Upcoming"/> answers with, from the day it is asked from.</summary>
    public List<UpcomingEpisode> Coming { get; } = [];

    /// <summary>The titles of both kinds. <see cref="Titles"/> filters and sorts them the way the real library does.</summary>
    public List<TitleCard> TitleCards { get; } = [];

    /// <summary>The limit of each ContinueWatching and RecentlyAdded call, in order.</summary>
    public List<(string Query, int Limit)> Limits { get; } = [];

    public List<(TitleKind Kind, TitleSort Sort, bool IncludeHidden)> TitleQueries { get; } = [];

    /// <summary>Runs on the querying thread at the start of each read query, with its name: a test can block or throw.</summary>
    public Action<string>? OnQuery { get; set; }

    /// <summary>Thrown by <see cref="DismissRecent"/> and <see cref="DismissContinue"/>, as a viewer's library does when the server doesn't answer.</summary>
    public Exception? DismissFailure { get; set; }

    public event Action? Changed;

    public void RaiseChanged() => Changed?.Invoke();

    public static FolderRow Folder(int id, string path) => new(id, path, true, false, false, 0, []);

    public static TitleCard Card(int id, string name, TitleKind kind = TitleKind.Movie, int? year = 2000, string? poster = null,
        DateTime? added = null, bool hidden = false, bool offline = false) =>
        new(id, kind, name, year, null, poster, null, offline, hidden, false, added ?? new DateTime(2026, 1, 1).AddMinutes(id),
            State: new CardState(CanPlay: true, Resumes: false, AnyWatched: false, AllWatched: false, OnDisk: true, HiddenByEdit: hidden));

    public static ContinueItem Resume(int titleId, string name, string? episode = null, string? poster = null, double position = 600, double duration = 6000) =>
        new(titleId, titleId * 10, TitleKind.Movie, name, episode, null, poster, position, duration, false, false, new DateTime(2026, 2, 1).AddMinutes(titleId));

    public static UpcomingEpisode Airs(int titleId, string name, DateOnly day, string episode = "S02E05", string? poster = null) =>
        new(Card(titleId, name, TitleKind.Show, 2020, poster), episode, day);

    public static ReviewItem ReviewFile(int fileId, string name) =>
        new(fileId, name, name, name, null, MediaKind.Movie, null, [], false, []);

    public IReadOnlyList<ContinueItem> ContinueWatching(int limit, TitleKind? kind = null)
    {
        OnQuery?.Invoke(nameof(ContinueWatching));
        lock (Limits) Limits.Add((nameof(ContinueWatching), limit));
        return Continue.Where(i => kind is null || i.Kind == kind).OrderByDescending(i => i.LastPlayed).Take(limit).ToList();
    }

    /// <summary>Removes the title from <see cref="Continue"/> and raises <see cref="Changed"/>, as the real library does.</summary>
    public void DismissContinue(int titleId)
    {
        if (DismissFailure is { } failure) throw failure;

        lock (Edits) Edits.Add($"dismisscontinue:{titleId}");
        Continue.RemoveAll(i => i.TitleId == titleId);
        RaiseChanged();
    }

    /// <summary>Logs "restorecontinue:3" and raises <see cref="Changed"/>.</summary>
    public void RestoreContinue(int titleId)
    {
        lock (Edits) Edits.Add($"restorecontinue:{titleId}");
        RaiseChanged();
    }

    /// <summary>Removes the title from <see cref="Recent"/> and raises <see cref="Changed"/>, as the real library does.</summary>
    public void DismissRecent(int titleId)
    {
        if (DismissFailure is { } failure) throw failure;

        lock (Edits) Edits.Add($"dismiss:{titleId}");
        Recent.RemoveAll(c => c.TitleId == titleId);
        RaiseChanged();
    }

    /// <summary>Logs "restore:3" and raises <see cref="Changed"/>.</summary>
    public void RestoreRecent(int titleId)
    {
        lock (Edits) Edits.Add($"restore:{titleId}");
        RaiseChanged();
    }

    public IReadOnlyList<TitleCard> RecentlyAdded(int limit, TitleKind? kind = null)
    {
        OnQuery?.Invoke(nameof(RecentlyAdded));
        lock (Limits) Limits.Add((nameof(RecentlyAdded), limit));
        return Recent.Where(c => kind is null || c.Kind == kind).OrderByDescending(c => c.DateAdded).Take(limit).ToList();
    }

    public IReadOnlyList<UpcomingEpisode> Upcoming(DateOnly from, int limit)
    {
        OnQuery?.Invoke(nameof(Upcoming));
        return Coming.Where(u => u.AirDate >= from && u.AirDate <= from.AddDays(UpcomingEpisode.Days)).OrderBy(u => u.AirDate).Take(limit).ToList();
    }

    public IReadOnlyList<TitleCard> Titles(TitleKind kind, TitleSort sort, bool includeHidden)
    {
        OnQuery?.Invoke(nameof(Titles));
        lock (TitleQueries) TitleQueries.Add((kind, sort, includeHidden));
        var cards = TitleCards.Where(c => c.Kind == kind && (includeHidden || !c.Hidden));
        return (sort switch
        {
            TitleSort.Year => cards.OrderByDescending(c => c.Year ?? int.MinValue).ThenBy(c => c.Name, StringComparer.Ordinal),
            TitleSort.DateAdded => cards.OrderByDescending(c => c.DateAdded).ThenBy(c => c.Name, StringComparer.Ordinal),
            TitleSort.Custom => cards.OrderBy(c => TitlePlaces.TryGetValue(c.TitleId, out var place) ? place : int.MinValue)
                .ThenByDescending(c => c.DateAdded).ThenBy(c => c.Name, StringComparer.Ordinal),
            _ => cards.OrderBy(c => c.Name, StringComparer.Ordinal),
        }).ToList();
    }

    /// <summary>The title pages, by title id. <see cref="Title"/> answers from here.</summary>
    public Dictionary<int, TitleDetailsView> Details { get; } = [];

    /// <summary>What <see cref="NextEpisodeFileId"/> answers, by title id.</summary>
    public Dictionary<int, int?> Next { get; } = [];

    /// <summary>
    /// Every edit the page made, as "rename:Episode:7:Pilot", "hidden:Title:1:True", "watched:12:True", "reset:12",
    /// "showwatched:2:True", "episodeswatched:2:True", "fix:12:603:Movie", "delete".
    /// </summary>
    public List<string> Edits { get; } = [];

    public DeletePreview? Preview { get; set; }

    public DeleteResult DeleteResult { get; set; } = new([], []);

    /// <summary>Runs inside <see cref="FixMatchAsync"/> with the file id, before it moves the file: a test can throw.</summary>
    public Action<int>? OnFixMatch { get; set; }

    public TitleDetailsView? Title(int titleId)
    {
        OnQuery?.Invoke(nameof(Title));
        return Details.GetValueOrDefault(titleId);
    }

    /// <summary>The ids of the titles like a title, best first. <see cref="SimilarTo"/> finds their <see cref="TitleCards"/>.</summary>
    public Dictionary<int, int[]> Similar { get; } = [];

    public IReadOnlyList<TitleCard> SimilarTo(int titleId, int limit)
    {
        OnQuery?.Invoke(nameof(SimilarTo));
        lock (Limits) Limits.Add((nameof(SimilarTo), limit));
        return Similar.GetValueOrDefault(titleId, []).SelectMany(id => TitleCards.Where(c => c.TitleId == id && !c.Hidden)).Take(limit).ToList();
    }

    public static TitleDetailsView Movie(int id, string name, double position = 0, bool watched = false, bool missing = false, int fileId = 0) =>
        new(id, TitleKind.Movie, name, 100 + id, 1999, null, "About " + name, 7.4, "/p.jpg", false, false, missing, [],
            [new FileView(fileId == 0 ? id * 10 : fileId, name + ".mkv", name + ".mkv", false, watched, position, 6000, missing)],
            Watched: watched);

    public static EpisodeRow Episode(int id, int season, int number, string name, int? fileId, bool watched = false, double position = 0,
        bool missing = false, bool hidden = false) =>
        new(id, season, number, name, null, 45, hidden, fileId, watched, position, position > 0 ? 2700 : 0, missing);

    public static TitleDetailsView Show(int id, string name, params SeasonView[] seasons) =>
        new(id, TitleKind.Show, name, 100 + id, 2015, 2022, "About " + name, 8.4, "/p.jpg", false, false,
            seasons.SelectMany(s => s.Episodes).All(e => e.FileId is null || e.Missing), seasons, []);

    public static SeasonView Season(int titleId, int number, params EpisodeRow[] episodes) =>
        new(LibraryIds.Season(titleId, number), number, number == 0 ? "Specials" : $"Season {number}", false, episodes);

    private void Edit(string log, Func<TitleDetailsView, TitleDetailsView> change)
    {
        lock (Edits) Edits.Add(log);
        foreach (var (id, details) in Details.ToList()) Details[id] = change(details);
    }

    public IReadOnlyList<ReviewItem> NeedsReview()
    {
        OnQuery?.Invoke(nameof(NeedsReview));
        lock (Review) return Review.ToList();
    }

    // The count is read before the hook runs, so a blocked query returns what was true when it started.
    public int NeedsReviewCount()
    {
        var count = Review.Count;
        OnQuery?.Invoke(nameof(NeedsReviewCount));
        return count;
    }

    /// <summary>Hook for tests checking that opening Needs review checks disk presence.</summary>
    public Func<int>? OnMarkMissingReviewFiles { get; set; }

    public int MarkMissingReviewFiles()
    {
        OnQuery?.Invoke(nameof(MarkMissingReviewFiles));
        return OnMarkMissingReviewFiles?.Invoke() ?? 0;
    }

    public IReadOnlyList<FolderRow> Folders()
    {
        OnQuery?.Invoke(nameof(Folders));
        return FolderRows.ToList();
    }

    /// <summary>What <see cref="SearchLocal"/> answers. By default every title page the fake holds.</summary>
    public Func<string, IReadOnlyList<TitleCard>>? LocalSearch { get; set; }

    public IReadOnlyList<TitleCard> SearchLocal(string query, int limit) =>
        LocalSearch?.Invoke(query) ?? Details.Values.Select(d => Card(d.TitleId, d.Name, d.Kind)).ToList();

    public int? NextEpisodeFileId(int titleId) => Next.GetValueOrDefault(titleId);

    public void Rename(TargetKind kind, int id, string? displayName)
    {
        Edit($"rename:{kind}:{id}:{displayName}", d => kind switch
        {
            TargetKind.Title => d.TitleId == id ? d with { Name = displayName ?? "Original" } : d,
            TargetKind.Season => d with { Seasons = d.Seasons.Select(s => s.Id == id ? s with { Name = displayName ?? $"Season {s.Number}" } : s).ToList() },
            TargetKind.Episode => d with
            {
                Seasons = d.Seasons.Select(s => s with { Episodes = s.Episodes.Select(e => e.EpisodeId == id ? e with { Name = displayName ?? "Original" } : e).ToList() }).ToList(),
            },
            _ => d,
        });
        if (kind == TargetKind.Title)
        {
            var index = TitleCards.FindIndex(c => c.TitleId == id);
            if (index >= 0) TitleCards[index] = TitleCards[index] with { Name = displayName ?? "Original" };
        }
    }

    public void SetHidden(TargetKind kind, int id, bool hidden)
    {
        Edit($"hidden:{kind}:{id}:{hidden}", d => kind switch
        {
            TargetKind.Title => d.TitleId == id ? d with { Hidden = hidden } : d,
            TargetKind.Season => d with { Seasons = d.Seasons.Select(s => s.Id == id ? s with { Hidden = hidden } : s).ToList() },
            TargetKind.Episode => d with
            {
                Seasons = d.Seasons.Select(s => s with { Episodes = s.Episodes.Select(e => e.EpisodeId == id ? e with { Hidden = hidden } : e).ToList() }).ToList(),
            },
            _ => d,
        });
        if (kind == TargetKind.Title)
        {
            var index = TitleCards.FindIndex(c => c.TitleId == id);
            if (index >= 0) TitleCards[index] = TitleCards[index] with { Hidden = hidden };
        }
    }

    public void SetWatched(int fileId, bool watched) =>
        Edit($"watched:{fileId}:{watched}", d => WithFiles(d, id => id == fileId, watched, reset: false));

    public void ResetProgress(int fileId) => Edit($"reset:{fileId}", d => WithFiles(d, id => id == fileId, false, reset: true));

    /// <summary>Sets the show's own mark on its page and its card. The episodes are not touched, as in the real library.</summary>
    public void SetShowWatched(int titleId, bool watched)
    {
        Edit($"showwatched:{titleId}:{watched}", d => d.TitleId == titleId ? d with { ShowMarkedWatched = watched } : d);
        var at = TitleCards.FindIndex(c => c.TitleId == titleId);
        if (at >= 0 && TitleCards[at].State is { } state)
            TitleCards[at] = TitleCards[at] with { Watched = watched || state.AllWatched, State = state with { ShowMarkedWatched = watched } };
    }

    public void SetShowEpisodesWatched(int titleId, bool watched) =>
        Edit($"episodeswatched:{titleId}:{watched}", d => d.TitleId == titleId ? WithFiles(d, _ => true, watched, reset: false) : d);

    // The real library's rule: unwatched keeps the position unless it counts as finished, and a reset forgets it.
    private static TitleDetailsView WithFiles(TitleDetailsView details, Func<int, bool> which, bool watched, bool reset)
    {
        double Position(double positionS, double durationS) =>
            reset || (!watched && WatchRules.IsWatched(positionS, durationS)) ? 0 : positionS;

        return details with
        {
            // A movie's mark goes with its files, as in the real library.
            Watched = details.Kind == TitleKind.Movie && details.Files.Any(f => which(f.FileId)) ? watched : details.Watched,
            Seasons = details.Seasons.Select(s => s with
            {
                Episodes = s.Episodes
                    .Select(e => e.FileId is { } id && which(id) ? e with { Watched = watched, PositionS = Position(e.PositionS, e.DurationS) } : e)
                    .ToList(),
            }).ToList(),
            Files = details.Files
                .Select(f => which(f.FileId) ? f with { Watched = watched, PositionS = Position(f.PositionS, f.DurationS) } : f)
                .ToList(),
        };
    }

    public void SetTitleWatched(int titleId, IReadOnlyCollection<int> fileIds, bool watched)
    {
        if (fileIds.Count == 0) Log($"titlewatched:{titleId}:{watched}");
        foreach (var fileId in fileIds) SetWatched(fileId, watched);
    }

    /// <summary>The id of the title a fix match moves files to, for a TMDB id.</summary>
    public static int MatchedTitleId(int tmdbId) => 1000 + tmdbId;

    /// <summary>Moves the file to the title for <paramref name="tmdbId"/> (made on first use). A title left with no file goes away.</summary>
    public Task FixMatchAsync(int fileId, int tmdbId, TitleKind kind, CancellationToken ct) => MoveAsync("fix", fileId, tmdbId, kind);

    /// <summary>What <see cref="ShowsWithLooseFiles"/> answers. Null makes it throw.</summary>
    public IReadOnlyList<ShowLooseFiles>? LooseFiles { get; set; } = [];

    public IReadOnlyList<ShowLooseFiles> ShowsWithLooseFiles() => LooseFiles ?? throw new InvalidOperationException("The library is closed.");

    /// <summary>What <see cref="PartsNamedLike"/> answers for every file.</summary>
    public NamedParts NamedParts { get; set; } = NamedParts.None;

    public NamedParts PartsNamedLike(int fileId) => NamedParts;

    /// <summary>The same move, logged as "fixfile".</summary>
    public Task KeepUnderShowAsync(int fileId, int tmdbId, CancellationToken ct) => MoveAsync("showonly", fileId, tmdbId, TitleKind.Show);

    public Task FixFileMatchAsync(int fileId, int tmdbId, TitleKind kind, CancellationToken ct) => MoveAsync("fixfile", fileId, tmdbId, kind);

    /// <summary>What <see cref="ProposeFolderMatchAsync"/> answers. By default a proposal for the chosen file alone.</summary>
    public Func<int, int, FolderMatchProposal>? Proposal { get; set; }

    public Task<FolderMatchProposal> ProposeFolderMatchAsync(int fileId, int tmdbId, CancellationToken ct)
    {
        lock (Edits) Edits.Add($"propose:{fileId}:{tmdbId}");
        return Task.FromResult(Proposal?.Invoke(fileId, tmdbId)
                               ?? new FolderMatchProposal(fileId, tmdbId, "Match " + tmdbId, null, "", [new FolderMatchFile(fileId, "", [], null)], []));
    }

    /// <summary>Logs "applyfolder:12:3" (chosen file, files matched) and takes the matched files off the review list.</summary>
    public Task<IReadOnlyList<int>> ApplyFolderMatchAsync(FolderMatchProposal proposal, CancellationToken ct)
    {
        lock (Edits) Edits.Add($"applyfolder:{proposal.FileId}:{proposal.Matches.Count}");
        lock (Review) Review.RemoveAll(r => proposal.Matches.Any(m => m.FileId == r.FileId));
        return Task.FromResult<IReadOnlyList<int>>([.. proposal.Matches.Select(m => m.FileId)]);
    }

    /// <summary>What <see cref="ProposeEpisodeRepairsAsync"/> answers, by title. By default nothing to change.</summary>
    public Func<int, EpisodeRepairProposal>? Repairs { get; set; }

    public Task<EpisodeRepairProposal> ProposeEpisodeRepairsAsync(int titleId, CancellationToken ct)
    {
        lock (Edits) Edits.Add($"proposerepair:{titleId}");
        return Task.FromResult(Repairs?.Invoke(titleId) ?? new EpisodeRepairProposal(titleId, "Show", [], [], 0));
    }

    public Task<EpisodeRepairOutcome> ApplyEpisodeRepairsAsync(EpisodeRepairProposal proposal, IReadOnlyCollection<int> fileIds, CancellationToken ct)
    {
        lock (Edits) Edits.Add($"applyrepair:{proposal.TitleId}:{string.Join(",", fileIds.Order())}");
        return Task.FromResult(new EpisodeRepairOutcome([.. fileIds], []));
    }

    /// <summary>Logs "forgetfiles:3,4" and answers with those files.</summary>
    public IReadOnlyList<int> ForgetFileMatches(IReadOnlyCollection<int> fileIds)
    {
        lock (Edits) Edits.Add($"forgetfiles:{string.Join(',', fileIds)}");
        return [.. fileIds];
    }

    /// <summary>Logs "episode:31:302:2" (file, episode, part) and moves nothing.</summary>
    public void SetEpisode(int fileId, int episodeId, int? part)
    {
        lock (Edits) Edits.Add($"episode:{fileId}:{episodeId}:{part}");
    }

    private Task MoveAsync(string what, int fileId, int tmdbId, TitleKind kind)
    {
        OnFixMatch?.Invoke(fileId);
        lock (Edits) Edits.Add($"{what}:{fileId}:{tmdbId}:{kind}");
        lock (Review) Review.RemoveAll(r => r.FileId == fileId); // only the file itself: the rule for its siblings is the real library's job

        var destinationId = MatchedTitleId(tmdbId);
        foreach (var (id, source) in Details.ToList())
        {
            if (id == destinationId) continue;
            var loose = source.Files.FirstOrDefault(f => f.FileId == fileId);
            if (loose is null && !source.Seasons.Any(s => s.Episodes.Any(e => e.FileId == fileId))) continue;

            var left = source with
            {
                Files = source.Files.Where(f => f.FileId != fileId).ToList(),
                Seasons = source.Seasons.Select(s => s with
                {
                    Episodes = s.Episodes.Select(e => e.FileId == fileId ? e with { FileId = null, Watched = false } : e).ToList(),
                }).ToList(),
            };
            if (left.Files.Count > 0 || left.Seasons.Any(s => s.Episodes.Any(e => e.FileId is not null))) Details[id] = left;
            else Details.Remove(id);

            var destination = Details.GetValueOrDefault(destinationId)
                              ?? Movie(destinationId, "Match " + tmdbId) with { TmdbId = tmdbId, Kind = kind, Files = [] };
            var moved = loose ?? new FileView(fileId, $"File {fileId}.mkv", $"File {fileId}.mkv", false, false, 0, 0, false);
            Details[destinationId] = destination with { Files = destination.Files.Append(moved).ToList() };
            break;
        }

        return Task.CompletedTask;
    }

    /// <summary>Logs "forget:1" and answers with the files the title page holds.</summary>
    public IReadOnlyList<int> ForgetMatch(int titleId)
    {
        lock (Edits) Edits.Add($"forget:{titleId}");
        return Details.GetValueOrDefault(titleId) is { } title ? FilesOf(title).ToList() : [];
    }

    public int? TitleOfFile(int fileId) =>
        Details.Values.FirstOrDefault(d => FilesOf(d).Contains(fileId))?.TitleId;

    private static IEnumerable<int> FilesOf(TitleDetailsView title) => title.Files.Select(f => f.FileId)
        .Concat(title.Seasons.SelectMany(s => s.Episodes).Where(e => e.FileId is not null).Select(e => e.FileId!.Value));

    /// <summary>What <see cref="FoldersAround"/> answers, whatever files it is asked about.</summary>
    public List<FolderAround> Around { get; } = [];

    /// <summary>What <see cref="OtherVideos"/> answers.</summary>
    public List<OwnVideo> Others { get; } = [];

    public IReadOnlyList<FolderAround> FoldersAround(IReadOnlyCollection<int> fileIds) => Around.ToList();

    public IReadOnlyList<OwnVideo> OtherVideos()
    {
        OnQuery?.Invoke(nameof(OtherVideos));
        lock (Others) return Others.ToList();
    }

    public void SetOthersWatched(IReadOnlyCollection<int> fileIds, bool watched)
    {
        lock (Others)
        {
            for (var i = 0; i < Others.Count; i++)
                if (fileIds.Contains(Others[i].FileId)) Others[i] = Others[i] with { Watched = watched };
        }

        Log($"otherswatched:{Ids(fileIds)}:{watched}");
        RaiseChanged();
    }

    public void SetLength(int fileId, double seconds) => Log($"length:{fileId}:{seconds}");

    public AsideChange SetAside(IReadOnlyCollection<int> fileIds, bool other)
    {
        lock (Review) Review.RemoveAll(r => fileIds.Contains(r.FileId));
        return Changing($"aside:{Ids(fileIds)}:{(other ? "other" : "ignored")}", fileIds.Count);
    }

    public AsideChange AddBack(IReadOnlyCollection<int> fileIds)
    {
        for (var i = 0; i < FolderRows.Count; i++)
            FolderRows[i] = FolderRows[i] with { NotMedia = FolderRows[i].NotMedia?.Where(f => !fileIds.Contains(f.FileId)).ToList() };
        lock (Others) Others.RemoveAll(v => fileIds.Contains(v.FileId));
        return Changing($"addback:{Ids(fileIds)}", fileIds.Count);
    }

    public AsideChange SetFolderContents(int folderId, string relPath, FolderContents contents) =>
        Changing($"folder:{folderId}:{relPath}:{contents}", Around.FirstOrDefault(f => f.RelPath == relPath)?.FileCount ?? 1);

    public void Undo(AsideChange change)
    {
        Log($"undo:{change.Count}");
        RaiseChanged();
    }

    private AsideChange Changing(string edit, int count)
    {
        Log(edit);
        RaiseChanged();
        return new AsideChange([.. Enumerable.Range(1, count).Select(id => new AsideChange.FileBefore(id, false, null, false))]);
    }

    public IReadOnlyList<int> LeaveUnmatched(int fileId, IReadOnlyCollection<int>? include = null, bool separate = false)
    {
        int[] left = [fileId, .. include ?? []];
        lock (Edits) Edits.Add($"unmatched:{fileId}");
        lock (Review) Review.RemoveAll(r => left.Contains(r.FileId));
        return left;
    }

    /// <summary>Files of a title that its page does not list: a second version of an episode, a missing duplicate.</summary>
    public Dictionary<int, int[]> UnlistedFiles { get; } = [];

    public IReadOnlyList<int> FileIdsOf(int titleId) =>
        (Details.GetValueOrDefault(titleId) is { } title ? FilesOf(title) : []).Concat(UnlistedFiles.GetValueOrDefault(titleId) ?? []).ToList();

    /// <summary>How many files <see cref="RemoveMissing"/> says it removed. A title it removed from leaves the fake.</summary>
    public int RemoveMissingResult { get; set; } = 1;

    public int RemoveMissing(TargetKind kind, int id)
    {
        Log($"removemissing:{kind}:{id}");
        if (RemoveMissingResult > 0 && kind == TargetKind.Title)
        {
            Details.Remove(id);
            TitleCards.RemoveAll(c => c.TitleId == id);
        }

        return RemoveMissingResult;
    }

    /// <summary>What <see cref="AfterRemovingMissing"/> answers.</summary>
    public AfterFiles After { get; set; } = new(Archived: 1, Forgotten: 0);

    public AfterFiles AfterRemovingMissing(TargetKind kind, IReadOnlyCollection<int> ids) => After;

    // ---- The Archive: titles here are not in TitleCards. ----

    public bool ArchivesDeleted { get; set; } = true;

    public List<ArchivedTitle> ArchivedTitles { get; } = [];

    public IReadOnlyList<ArchivedTitle> Archived(bool includeHidden)
    {
        OnQuery?.Invoke(nameof(Archived));
        lock (ArchivedTitles) return ArchivedTitles.Where(t => includeHidden || !t.Card.Hidden).ToList();
    }

    public IReadOnlyList<TitleCard> SearchArchive(string query, int limit) => Archived(includeHidden: false)
        .Select(t => t.Card).Where(c => c.Name.Contains(query, StringComparison.OrdinalIgnoreCase)).Take(limit).ToList();

    public int? ArchivedId(int key, TitleKind kind) =>
        Archived(includeHidden: true).FirstOrDefault(t => t.Card.TmdbId == key && t.Card.Kind == kind)?.Card.TitleId;

    public AfterFiles AfterRemovingFromArchive(IReadOnlyCollection<int> titleIds) => After;

    /// <summary>Logs "archive:3" and moves the cards from <see cref="TitleCards"/> to <see cref="ArchivedTitles"/>.</summary>
    public void MoveToArchive(IReadOnlyCollection<int> titleIds)
    {
        Log($"archive:{Ids(titleIds)}");
        lock (ArchivedTitles)
        {
            foreach (var card in TitleCards.Where(c => titleIds.Contains(c.TitleId)).ToList())
            {
                TitleCards.Remove(card);
                ArchivedTitles.Add(new ArchivedTitle(card with { Archive = new ArchiveState(new DateTime(2026, 5, 1), true) }, 0, 0));
            }
        }

        RaiseChanged();
    }

    /// <summary>Logs "unarchive:3" and moves the cards back.</summary>
    public void BackToLibrary(IReadOnlyCollection<int> titleIds)
    {
        Log($"unarchive:{Ids(titleIds)}");
        lock (ArchivedTitles)
        {
            foreach (var title in ArchivedTitles.Where(t => titleIds.Contains(t.Card.TitleId)).ToList())
            {
                ArchivedTitles.Remove(title);
                TitleCards.Add(title.Card with { Archive = null });
            }
        }

        RaiseChanged();
    }

    /// <summary>Logs "forget:3" and drops the cards that have no file.</summary>
    public int RemoveFromArchive(IReadOnlyCollection<int> titleIds)
    {
        Log($"forget:{Ids(titleIds)}");
        int removed;
        lock (ArchivedTitles)
            removed = ArchivedTitles.RemoveAll(t => titleIds.Contains(t.Card.TitleId) && !t.Card.Archive!.CanReturn);
        RaiseChanged();
        return removed;
    }

    public DeletePreview PreviewDelete(int titleId) => Preview ?? new DeletePreview(titleId, "", []);

    public DeletePreview PreviewDelete(IReadOnlyCollection<int> titleIds)
    {
        Log($"preview:{Ids(titleIds)}");
        return Preview ?? new DeletePreview(0, "", []);
    }

    public DeletePreview PreviewDeleteFiles(IReadOnlyCollection<int> fileIds, string name)
    {
        Log($"previewfiles:{Ids(fileIds)}");
        return Preview ?? new DeletePreview(0, name, []);
    }

    public Task<DeleteResult> DeleteFromDiskAsync(DeletePreview preview)
    {
        lock (Edits) Edits.Add("delete");
        return Task.FromResult(DeleteResult);
    }

    // ---- Collections, bulk edits and posters. Edits are logged and applied to the lists the pages read. ----

    /// <summary>The collections, as the id, the name and the ids of the member titles in <see cref="TitleCards"/>.</summary>
    public List<(int Id, string Name, int[] TitleIds)> CollectionRows { get; } = [];

    /// <summary>The picture each collection's tile shows.</summary>
    public Dictionary<int, string> CollectionPosters { get; } = [];

    /// <summary>The watchlist titles of each collection, by collection id.</summary>
    public Dictionary<int, List<SavedRef>> SavedRows { get; } = [];

    /// <summary>Thrown by the next edit that goes through <see cref="Log"/>.</summary>
    public Exception? EditFailure { get; set; }

    /// <summary>The poster of each title, for <see cref="Poster"/>.</summary>
    public Dictionary<int, PosterState> Posters { get; } = [];

    public IReadOnlyList<CollectionView> Collections(bool includeHidden)
    {
        OnQuery?.Invoke(nameof(Collections));
        lock (CollectionRows)
        {
            return CollectionRows
                .Select(c => new CollectionView(c.Id, c.Name, TitleCards.Concat(ArchivedTitles.Select(t => t.Card))
                    .Where(t => (c.TitleIds.Contains(t.TitleId) || Matches(c.Id, t)) && (includeHidden || !t.Hidden))
                    .OrderBy(t => (uint)Array.IndexOf(c.TitleIds, t.TitleId)).ToList(), SavedRows.GetValueOrDefault(c.Id)?.ToList())
                {
                    Filter = CollectionFilters.GetValueOrDefault(c.Id),
                    PosterPath = CollectionPosters.GetValueOrDefault(c.Id),
                    Look = CollectionLooks.GetValueOrDefault(c.Id, new()),
                })
                .ToList(); // the rows and each row's ids are in the custom order
        }
    }

    /// <summary>Clears every mark and place of the titles' pages and takes them off <see cref="Continue"/>, as the real library does.</summary>
    public void ResetTitles(IReadOnlyCollection<int> titleIds)
    {
        Log($"resettitles:{Ids(titleIds)}");
        foreach (var (id, details) in Details.Where(d => titleIds.Contains(d.Key)).ToList())
        {
            var reset = WithFiles(details, _ => true, watched: false, reset: true);
            Details[id] = reset with
            {
                Watched = false,
                ShowMarkedWatched = false,
                Seasons = reset.Seasons.Select(s => s with { Episodes = s.Episodes.Select(e => e with { Watched = false }).ToList() }).ToList(),
            };
        }

        Continue.RemoveAll(i => titleIds.Contains(i.TitleId));
        RaiseChanged();
    }

    public void MarkWatched(IReadOnlyCollection<int> titleIds, IReadOnlyCollection<int> fileIds, bool watched)
    {
        Log($"markwatched:{Ids(titleIds)}:{Ids(fileIds)}:{watched}");
        RaiseChanged();
    }

    public void SetTitlesHidden(IReadOnlyCollection<int> titleIds, bool hidden)
    {
        Log($"titleshidden:{Ids(titleIds)}:{hidden}");
        foreach (var id in titleIds)
        {
            var at = TitleCards.FindIndex(c => c.TitleId == id);
            if (at >= 0) TitleCards[at] = TitleCards[at] with { Hidden = hidden, State = TitleCards[at].State! with { HiddenByEdit = hidden } };
        }

        RaiseChanged();
    }

    /// <summary>The filter each collection keeps, by collection id.</summary>
    public Dictionary<int, TitleFilter> CollectionFilters { get; } = [];

    /// <summary>The matches taken out of a collection by hand, which stay out.</summary>
    public HashSet<(int CollectionId, int TitleId)> LeftOut { get; } = [];

    private bool Matches(int collectionId, TitleCard title) =>
        CollectionFilters.GetValueOrDefault(collectionId) is { } filter && title.Archive is null
        && !LeftOut.Contains((collectionId, title.TitleId)) && filter.Matches(FilterSubject.Of(title));

    public void SetCollectionFilter(int collectionId, TitleFilter? filter)
    {
        Log($"filter:{collectionId}:{filter?.ToJson() ?? "off"}");
        lock (CollectionRows)
        {
            if (filter is { IsEmpty: false }) CollectionFilters[collectionId] = filter;
            else CollectionFilters.Remove(collectionId);
        }

        RaiseChanged();
    }

    public int CreateCollection(string name, IReadOnlyCollection<int> titleIds, TitleFilter? filter = null)
    {
        Log(filter is null ? $"create:{name}:{Ids(titleIds)}" : $"create:{name}:{Ids(titleIds)}:{filter.ToJson()}");
        int id;
        lock (CollectionRows)
        {
            id = CollectionRows.Count == 0 ? 1 : CollectionRows.Max(c => c.Id) + 1;
            CollectionRows.Add((id, name, []));
            if (filter is not null) CollectionFilters[id] = filter;
        }

        Put(id, titleIds, member: true);
        RaiseChanged();
        return id;
    }

    public void RenameCollection(int collectionId, string name, int? revision = null)
    {
        Log($"renamecollection:{collectionId}:{name}");
        lock (CollectionRows)
        {
            var at = CollectionRows.FindIndex(c => c.Id == collectionId);
            CollectionRows[at] = CollectionRows[at] with { Name = name };
        }

        RaiseChanged();
    }

    public void DeleteCollection(int collectionId, int? revision = null)
    {
        Log($"deletecollection:{collectionId}");
        lock (CollectionRows) CollectionRows.RemoveAll(c => c.Id == collectionId);
        RaiseChanged();
    }

    public void AddToCollection(int collectionId, IReadOnlyCollection<int> titleIds, int? revision = null)
    {
        Log($"add:{collectionId}:{Ids(titleIds)}");
        Put(collectionId, titleIds, member: true);
        RaiseChanged();
    }

    public void RemoveFromCollection(int collectionId, IReadOnlyCollection<int> titleIds, int? revision = null)
    {
        Log($"remove:{collectionId}:{Ids(titleIds)}");
        Put(collectionId, titleIds, member: false);
        RaiseChanged();
    }

    public void AddSavedToCollection(int collectionId, int tmdbId, TitleKind kind)
    {
        Log($"addsaved:{collectionId}:{kind}:{tmdbId}");
        lock (CollectionRows)
        {
            if (!SavedRows.TryGetValue(collectionId, out var saved)) SavedRows[collectionId] = saved = [];
            if (!saved.Contains(new SavedRef(tmdbId, kind))) saved.Add(new SavedRef(tmdbId, kind));
        }

        RaiseChanged();
    }

    public void ReorderCollections(IReadOnlyList<int> collectionIds)
    {
        Log($"order:{string.Join(',', collectionIds)}");
        lock (CollectionRows)
        {
            var rows = CollectionRows.OrderBy(c => collectionIds.ToList().IndexOf(c.Id)).ToList();
            CollectionRows.Clear();
            CollectionRows.AddRange(rows);
        }

        Changed?.Invoke();
    }

    /// <summary>The custom order <see cref="ReorderTitles"/> stored, by title id.</summary>
    public Dictionary<int, int> TitlePlaces { get; } = [];

    public void ReorderTitles(IReadOnlyList<int> titleIds)
    {
        Log($"titles:{string.Join(',', titleIds)}");
        for (var i = 0; i < titleIds.Count; i++) TitlePlaces[titleIds[i]] = i + 1;
        RaiseChanged();
    }

    public void ReorderCollection(int collectionId, IReadOnlyList<int> titleIds)
    {
        Log($"order:{collectionId}:{string.Join(',', titleIds)}");
        lock (CollectionRows)
        {
            var at = CollectionRows.FindIndex(c => c.Id == collectionId);
            CollectionRows[at] = CollectionRows[at] with { TitleIds = [.. titleIds] };
        }

        Changed?.Invoke();
    }

    public void ReorderSavedInCollection(int collectionId, IReadOnlyList<SavedRef> saved)
    {
        Log($"ordersaved:{collectionId}:{string.Join(',', saved.Select(s => s.TmdbId))}");
        lock (CollectionRows) SavedRows[collectionId] = [.. saved];
        Changed?.Invoke();
    }

    public void RemoveSavedFromCollection(int collectionId, int tmdbId, TitleKind kind)
    {
        Log($"removesaved:{collectionId}:{kind}:{tmdbId}");
        lock (CollectionRows) SavedRows.GetValueOrDefault(collectionId)?.Remove(new SavedRef(tmdbId, kind));
        RaiseChanged();
    }

    public PosterState? Poster(int titleId) => Posters.GetValueOrDefault(titleId);

    public void SetPoster(int titleId, string? posterPath)
    {
        Log($"poster:{titleId}:{posterPath}");
        RaiseChanged();
    }

    public void SetCollectionImage(int collectionId, byte[]? png)
    {
        Log($"collectionimage:{collectionId}:{png?.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"}");
        lock (CollectionRows)
        {
            if (png is null) CollectionPosters.Remove(collectionId);
            else CollectionPosters[collectionId] = $"/customposter{collectionId:D32}.png";
        }

        RaiseChanged();
    }

    /// <summary>The look each collection has of its own, by collection id.</summary>
    public Dictionary<int, CollectionLook> CollectionLooks { get; } = [];

    public void SetCollectionLook(int collectionId, CollectionLook look)
    {
        Log($"collectionlook:{collectionId}:{look.Color ?? "-"}:{look.Blur?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"}");
        lock (CollectionRows) CollectionLooks[collectionId] = look;
        RaiseChanged();
    }

    public void SetPosterImage(int titleId, byte[] png)
    {
        Log($"posterimage:{titleId}:{png.Length}");
        RaiseChanged();
    }

    private void Log(string edit)
    {
        if (EditFailure is { } failure)
        {
            EditFailure = null;
            throw failure;
        }

        lock (Edits) Edits.Add(edit);
    }

    private static string Ids(IEnumerable<int> ids) => string.Join(',', ids);

    // Puts the titles in the collection, or takes them out. A title stays in its other collections.
    private void Put(int collectionId, IReadOnlyCollection<int> titleIds, bool member)
    {
        lock (CollectionRows)
        {
            var at = CollectionRows.FindIndex(c => c.Id == collectionId);
            if (at < 0) return;

            foreach (var titleId in titleIds)
            {
                if (member) LeftOut.Remove((collectionId, titleId));
                else if (CollectionFilters.ContainsKey(collectionId)) LeftOut.Add((collectionId, titleId));
            }

            var row = CollectionRows[at];
            var members = row.TitleIds.Except(titleIds).ToList();
            if (member) members.AddRange(titleIds);
            CollectionRows[at] = row with { TitleIds = [.. members] };
        }
    }
}
