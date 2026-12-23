using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>The palette's Archive group: the owner's archived titles, after every other section.</summary>
public sealed partial class SearchPaletteViewModel
{
    public const string ArchiveHeader = "Archive";

    private readonly IOwnerLibrary? _owner;
    private IReadOnlyList<TitleCard> _archiveHits = [];

    // The archived titles among what was found online, by source key. They are listed here, not as titles nobody has.
    private IReadOnlyDictionary<(int Key, TitleKind Kind), int> _archivedOnline = NoneArchived;

    private static readonly Dictionary<(int Key, TitleKind Kind), int> NoneArchived = [];

    // Thread pool.
    private Dictionary<(int Key, TitleKind Kind), int> ArchivedAmong(IReadOnlyList<OnlineResult> online)
    {
        var found = new Dictionary<(int, TitleKind), int>();
        if (_owner is not { } owner) return found;

        foreach (var hit in online.Where(h => h.LibraryTitleId is null))
        {
            var key = (hit.Candidate.TmdbId, hit.Candidate.Kind);
            if (!found.ContainsKey(key) && owner.ArchivedId(key.TmdbId, key.Kind) is { } id) found.Add(key, id);
        }

        return found;
    }

    private void AddArchive(List<PaletteRow> rows)
    {
        var shown = new HashSet<int>();
        var titles = new List<PaletteRow>();
        foreach (var card in _archiveHits.Where(c => InScope(c.Kind)))
        {
            if (!shown.Add(card.TitleId)) continue;
            titles.Add(ArchiveItem(card.TitleId, card.Name, card.Year, card.PosterPath, RatingProjection.Of(card.Rating, card.RatingFrom,
                card.TmdbRating, card.ImdbRating, card.TmdbVotes, card.ImdbVotes), card.Facts?.EpisodeCount));
        }

        foreach (var c in _onlineHits.Select(h => h.Candidate).Where(c => InScope(c.Kind)))
        {
            if (!_archivedOnline.TryGetValue((c.TmdbId, c.Kind), out var id) || !shown.Add(id)) continue;
            titles.Add(ArchiveItem(id, c.Name, c.Year, c.PosterPath,
                RatingProjection.Of(c.Rating, c.RatingFrom, c.TmdbRating, c.ImdbRating, c.VoteCount, c.ImdbVotes), c.ShowEpisodes));
        }

        if (titles.Count == 0) return;

        rows.Add(Header(ArchiveHeader));
        var whole = _expanded.Contains(PaletteSection.Archive) || titles.Count <= SectionSize + 1;
        rows.AddRange(titles.Take(whole ? titles.Count : SectionSize));
        if (!whole) rows.Add(MoreRow(PaletteSection.Archive, titles.Count - SectionSize));
    }

    private bool InScope(TitleKind kind) => _scope is not { } scope || scope == SectionOf(kind);

    private PaletteRow ArchiveItem(int titleId, string name, int? year, string? posterPath, IReadOnlyList<RatingPick> ratings, int? episodes) =>
        Item($"title:{titleId}", name, Describe(year, ratings, false, episodes), Remembering(() => _actions.OpenTitle(titleId)),
            PosterOf(name, posterPath));
}
