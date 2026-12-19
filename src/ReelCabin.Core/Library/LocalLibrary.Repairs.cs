using System.Globalization;
using ReelCabin.Core.Identification;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Parsing;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Library;

/// <summary>
/// Reading a show's matched files again with the episode resolver, and storing the corrections the viewer confirms.
/// The scan writes nothing. A file the resolver cannot read with certainty, or finds nothing for, keeps its links.
/// </summary>
public sealed partial class LocalLibrary
{
    private const string AutoSource = "auto";

    public async Task<EpisodeRepairProposal> ProposeEpisodeRepairsAsync(int titleId, CancellationToken ct)
    {
        var show = _titles.Get(titleId) is { Kind: TitleKind.Show, TmdbId: { } tmdbId } row
            ? row
            : throw new ArgumentException($"Title {titleId} is not a show identified with TMDB.", nameof(titleId));
        var details = await _provider.GetTitleAsync(tmdbId, TitleKind.Show, ct).ConfigureAwait(false);
        var stored = _titles.Episodes(titleId).ToDictionary(e => e.Id);
        var seasons = new Dictionary<int, SeasonDetails?>();
        var own = _files.OfTitle(titleId)
            .Where(f => _viewer.CanReach(f.FolderId))
            .Select(f => _files.Get(f.Id))
            .OfType<MediaFileRow>()
            .Where(f => !f.Missing)
            .ToList();

        // The show's folders, where a file placed on a film may be one of the show's episodes or specials.
        var folders = own
            .Where(f => f.Parsed.ShowFolder is { Length: > 0 })
            .Select(f => (f.FolderId, Folder: f.Parsed.ShowFolder!))
            .Distinct()
            .ToList();
        var below = folders.ToDictionary(f => f, f => _files.Below(f.FolderId, f.Folder));
        var ownIds = own.Select(f => f.Id).ToHashSet();
        var onFilms = below.Values.SelectMany(files => files)
            .Where(f => !f.Missing && !ownIds.Contains(f.Id) && f.Status == "matched")
            .DistinctBy(f => f.Id)
            .ToList();

        var changes = new List<EpisodeRepair>();
        var skipped = new List<EpisodeRepairSkipped>();
        var unchanged = 0;
        foreach (var file in own.Concat(onFilms).OrderBy(f => f.RelPath, StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            if (_matches.MatchOf(file.Id) is not { Status: "matched" } seen) continue;

            var film = seen.TitleId != titleId ? _titles.Get(seen.TitleId) : null;
            if (seen.TitleId != titleId && film is not { Kind: TitleKind.Movie }) continue;

            var showFolder = file.Parsed.ShowFolder is { Length: > 0 } sf ? below.GetValueOrDefault((file.FolderId, sf)) : null;
            var read = await ReadAgainAsync(file, details, seasons, showFolder, ct).ConfigureAwait(false);
            if (read is null)
            {
                // A film whose name is no episode of the show stays a film, and needs no line.
                if (film is null) skipped.Add(new EpisodeRepairSkipped(file.Id, file.RelPath, WhyUnread(file.Parsed, seasons)));
                continue;
            }

            if (read.Episodes.Count == 0)
            {
                if (film is null && seen.EpisodeIds.Count > 0) skipped.Add(new EpisodeRepairSkipped(file.Id, file.RelPath, WhyNone(file.Parsed)));
                else if (film is null) unchanged++;
                continue;
            }

            var current = seen.EpisodeIds.Select(id => stored.GetValueOrDefault(id)).OfType<StoredEpisode>().ToList();
            var proposed = read.Episodes.Select(e => new EpisodeNumber(e.Season, e.Number)).ToList();
            if (film is null && current.Count == seen.EpisodeIds.Count && read.Part == seen.Part
                && current.Select(e => (e.Season, e.Number)).Order().SequenceEqual(proposed.Select(e => (e.Season, e.Number)).Order()))
            {
                unchanged++;
                continue;
            }

            var kind = film is not null ? RepairKind.Move : seen.Source == AutoSource ? RepairKind.Correction : RepairKind.Override;
            changes.Add(new EpisodeRepair(
                file.Id, file.RelPath, seen.Source,
                film is not null ? FilmLabel(film) : CurrentLabel(current),
                proposed, EpisodeLabel(read.Episodes), read.Part, kind, read.Reason ?? DefaultReason(file.Parsed))
            {
                Seen = seen,
            });
        }

        return new EpisodeRepairProposal(titleId, show.Name, changes, skipped, unchanged);
    }

    /// <summary>
    /// Stores the chosen rows of a proposal. The seasons they need are stored first, then every file is read again and
    /// written in one transaction: a file changed since the scan is left as it is. Returns what was written and
    /// what was not, with the reason.
    /// </summary>
    public async Task<EpisodeRepairOutcome> ApplyEpisodeRepairsAsync(
        EpisodeRepairProposal proposal, IReadOnlyCollection<int> fileIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        ArgumentNullException.ThrowIfNull(fileIds);
        var show = _titles.Get(proposal.TitleId) is { Kind: TitleKind.Show, TmdbId: { } tmdbId } row
            ? row
            : throw new ArgumentException($"Title {proposal.TitleId} is not a show identified with TMDB.", nameof(proposal));
        var chosen = proposal.Changes.Where(c => fileIds.Contains(c.FileId)).ToList();
        if (chosen.Count == 0) return new EpisodeRepairOutcome([], []);

        foreach (var number in chosen.SelectMany(c => c.Proposed).Select(e => e.Season).Distinct())
        {
            if (await TryGetSeasonAsync(tmdbId, number, ct).ConfigureAwait(false) is { } season) _titles.UpsertEpisodes(show.Id, season);
        }

        var skipped = new List<EpisodeRepairSkipped>();
        var writes = new List<RepairWrite>();
        foreach (var change in chosen)
        {
            var ids = _titles.EpisodeIds(show.Id, change.Proposed.Select(e => (e.Season, e.Number)));
            if (ids.Count != change.Proposed.Count) skipped.Add(new EpisodeRepairSkipped(change.FileId, change.RelPath, "TMDB no longer lists these episodes"));
            else writes.Add(new RepairWrite(change.FileId, change.Seen, show.Id, ids, change.Part));
        }

        var changed = _matches.ApplyRepairs(writes).ToHashSet();
        skipped.AddRange(chosen
            .Where(c => changed.Contains(c.FileId))
            .Select(c => new EpisodeRepairSkipped(c.FileId, c.RelPath, "Changed since the preview")));
        var applied = writes.Select(w => w.FileId).Where(id => !changed.Contains(id)).ToList();

        _titles.DeleteOrphanProvisional();
        if (applied.Count > 0) RaiseChanged();
        return new EpisodeRepairOutcome(applied, skipped);
    }

    /// <summary>
    /// The resolver's own reading of the file, without the fallback to the parsed numbers a match uses: null when it
    /// cannot decide, no episodes when it finds none. An OVA is placed among the specials by its folders, a film
    /// among them by its name.
    /// </summary>
    private async Task<EpisodeMatch?> ReadAgainAsync(
        MediaFileRow file, TitleDetails show, Dictionary<int, SeasonDetails?> seasons, IReadOnlyList<MediaFileRow>? showFolder,
        CancellationToken ct)
    {
        var parsed = file.Parsed;
        if (OvaSpecials.IsOva(parsed))
        {
            if (showFolder is null || await SeasonAsync(0).ConfigureAwait(false) is not { } specials) return null;
            return OvaSpecials.Assign(file.Id, OvaSpecials.GroupsOf(showFolder, parsed.Title), specials) is { } special
                ? new EpisodeMatch([special]) { Reason = "Its place among the OVA folders" }
                : null;
        }

        if (parsed.Kind == MediaKind.Movie)
        {
            if (parsed.TmdbId is not null || parsed.ImdbId is not null || await SeasonAsync(0).ConfigureAwait(false) is not { } specials) return null;
            return EpisodeResolver.ResolveFilm(parsed, show.Name, specials) is { } film
                ? film with { Reason = film.Reason ?? "TMDB lists a special by this name" }
                : null;
        }

        if (parsed.Episodes.Count == 0 && parsed.EpisodeTitles.Count == 0) return EpisodeMatch.None;

        return await EpisodeResolver.ResolveAsync(parsed, SeasonAsync, () => Task.FromResult(show.SeasonNumbers), ContextFor(file, show, ct))
            .ConfigureAwait(false);

        async Task<SeasonDetails?> SeasonAsync(int number)
        {
            if (!seasons.TryGetValue(number, out var season))
            {
                season = await TryGetSeasonAsync(show.TmdbId, number, ct).ConfigureAwait(false);
                seasons[number] = season;
            }

            return season;
        }
    }

    private EpisodeContext ContextFor(MediaFileRow file, TitleDetails show, CancellationToken ct) => new()
    {
        Folders = EpisodeContext.FoldersOf(file.RelPath),
        DurationS = file.DurationS,
        Neighbors = file.Parsed.ShowFolder is { Length: > 0 } showFolder
            ? () => [.. _files.Below(file.FolderId, showFolder).Where(f => f.Id != file.Id).Select(f => f.Parsed)]
            : null,
        ShowName = show.Name,
        ShowYear = show.Year,
        Numbering = () => _provider.GetNumberingAsync(show.TmdbId, ct),
    };

    // The resolver gives no answer both for a number TMDB lacks and for readings that disagree.
    private static string WhyUnread(ParsedMedia parsed, Dictionary<int, SeasonDetails?> seasons) =>
        parsed.Episodes.Count > 0 && parsed.Season is not 0
        && seasons.GetValueOrDefault(parsed.Season ?? 1) is var season
        && parsed.Episodes.Any(n => season?.Episodes.Any(e => e.Number == n) != true)
            ? WhyNone(parsed)
            : "More than one episode fits";

    private static string DefaultReason(ParsedMedia parsed) =>
        parsed.EpisodeTitles.Count > 0 ? "The episode title in the name" : "The season and episode numbers in the name";

    private static string FilmLabel(TitleRow film) =>
        film.Year is { } year ? $"{film.Name} ({year.ToString(CultureInfo.InvariantCulture)})" : film.Name;

    // The same form as the proposed side: "S01E03 · Pilot", "S01E03-E04", or "No episode".
    private static string CurrentLabel(IReadOnlyList<StoredEpisode> episodes) =>
        episodes.Count == 0
            ? "No episode"
            : EpisodeLabel([.. episodes.OrderBy(e => e.Season).ThenBy(e => e.Number)
                .Select(e => new EpisodeDetails(e.Season, e.Number, e.Name ?? "", e.RuntimeMin, null))]);
}
