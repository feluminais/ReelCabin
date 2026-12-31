using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Metadata;

/// <summary>
/// Reads a title from the sources that are on, whichever of them found it first. A title keeps the key it was stored
/// under. What changes is who answers for it. <paramref name="sources"/> are in order of preference: the first one
/// that is on and knows the title by one of its ids answers, and the ones after it fill what its answer lacks
/// (<see cref="TitleMerge"/>). One of those is asked when the title has a gap, or when it gives a field that is
/// <paramref name="wanted"/> and that no source before it gives (<see cref="FieldCatalog"/>): a request is never spent
/// on a field nobody uses. Its answer is kept in <paramref name="answers"/>, so it is asked for a title once in
/// <see cref="SourceAnswerStore.Lifetime"/>.
/// </summary>
/// <param name="wanted">The fields that are used: the title page shows them, or the library filters by them. None when null.</param>
public sealed class TitleAssembler(
    IReadOnlyList<ITitleSource> sources, TitleIdStore ids, SourceAnswerStore answers, Func<TitleKind, TitleFields>? wanted = null)
{
    /// <summary>Asks the sources that are on for ids the title is not yet known by, and keeps what they find.</summary>
    /// <returns>The ids the title is known by now.</returns>
    /// <exception cref="MetadataUnavailableException">A source could not look.</exception>
    public Task<TitleIds> LinkAsync(int key, TitleKind kind, CancellationToken ct) => ResolveAsync(ids.Get(key, kind), ct);

    /// <summary>The title under <paramref name="key"/>, whichever source answers.</summary>
    /// <exception cref="MetadataUnavailableException">The source that was asked could not answer.</exception>
    public async Task<TitleDetails> GetTitleAsync(int key, TitleKind kind, CancellationToken ct)
    {
        var known = ids.Get(key, kind);
        TitleIds found;
        try
        {
            found = await ResolveAsync(known, ct).ConfigureAwait(false);
        }
        catch (MetadataUnavailableException) when (sources.Any(s => s.IsOn && s.Knows(known)))
        {
            found = known; // a source that cannot look now leaves the title with the one that has it
        }

        var first = SourceOf(found);
        var answer = await first.GetTitleAsync(found, ct).ConfigureAwait(false);
        var title = answer with { TmdbId = key, ImdbId = answer.ImdbId ?? found.ImdbId };

        // The answer may name the IMDb id, which is how a later source knows the title.
        var withImdbId = found with { ImdbId = title.ImdbId };
        var asked = first.Id;
        foreach (var source in After(first))
        {
            if (!source.IsOn || !source.Knows(withImdbId) || (!TitleMerge.HasGaps(title, source.Id) && !Adds(source.Id, asked, kind))) continue;

            asked |= source.Id;
            try
            {
                title = TitleMerge.Fill(title, await AnswerOfAsync(source, withImdbId, ct).ConfigureAwait(false));
            }
            catch (MetadataUnavailableException e)
            {
                title = title with { Unfilled = e.Problem }; // never the reason a title cannot be read
            }
        }

        return title;
    }

    /// <summary>
    /// The stored title was read before its fields were collected, or without a source that is on now and gives a
    /// wanted field the ones that answered don't. Reading it again would add to it.
    /// </summary>
    public bool Lacks(TitleDetails stored)
    {
        var known = ids.Get(stored.TmdbId, stored.Kind) is var kept && kept.ImdbId is null ? kept with { ImdbId = stored.ImdbId } : kept;
        var reachable = sources.Where(s => s.IsOn && s.Knows(known)).ToList();
        if (stored.Extras is null) return reachable.Count > 0;
        if (stored.PredatesProducers && reachable.Exists(s => s.Id == TitleSource.Tmdb)) return true;

        // Wikidata alone answers only while nothing else can: any other source has a poster and more.
        var answered = stored.From.Or(stored.TmdbId);
        if (answered == TitleSource.Wikidata) return reachable.Exists(s => s.Id != TitleSource.Wikidata);

        // Any other source ahead of the one that answered is the link job's, which gives the title that source's data.
        return sources.FirstOrDefault(s => stored.AnsweredBy(s.Id)) is { } first
               && After(first).Any(s => reachable.Contains(s) && !stored.AnsweredBy(s.Id) && Adds(s.Id, answered, stored.Kind));
    }

    private IEnumerable<ITitleSource> After(ITitleSource first) => sources.SkipWhile(s => s != first).Skip(1);

    private bool Adds(TitleSource source, TitleSource asked, TitleKind kind) =>
        wanted is not null
        && (wanted(kind) & FieldCatalog.GivenBy(source, kind) & ~FieldCatalog.GivenBy(asked, kind)) != TitleFields.None;

    /// <summary>A season of the show under <paramref name="showKey"/>, from one source. Looks up no ids.</summary>
    /// <exception cref="MetadataUnavailableException">The source that was asked could not answer.</exception>
    public Task<SeasonDetails> GetSeasonAsync(int showKey, int season, CancellationToken ct)
    {
        var known = ids.Get(showKey, TitleKind.Show);
        return SourceOf(known).GetSeasonAsync(known, season, ct);
    }

    // A source that says it has no such title is not asked for it again until the answer is as old as any other.
    private async Task<TitleDetails> AnswerOfAsync(ITitleSource source, TitleIds title, CancellationToken ct)
    {
        // One stored without extras is from before they were collected.
        if (answers.Get(title.Key, title.Kind, source.Id) is { Extras: not null } stored) return stored;

        TitleDetails fresh;
        try
        {
            fresh = await source.GetTitleAsync(title, ct).ConfigureAwait(false);
        }
        catch (MetadataUnavailableException e) when (e.Reason == UnavailableReason.NotFound)
        {
            fresh = new TitleDetails(title.Key, title.Kind, "", null, null, null, null, null, null, [], From: source.Id) { Extras = new TitleExtras() };
        }

        answers.Put(title.Key, title.Kind, source.Id, fresh);
        return fresh;
    }

    private async Task<TitleIds> ResolveAsync(TitleIds known, CancellationToken ct)
    {
        var found = known;
        foreach (var source in sources.Where(s => s.IsOn))
        {
            found = await source.ResolveAsync(found, ct).ConfigureAwait(false);
        }

        if (known.TmdbId is null && found.TmdbId is { } tmdbId) ids.Link(known.Key, known.Kind, tmdbId);
        return found;
    }

    // With no source on that knows the title, one that is off is asked: it fails naming the key that is missing.
    private ITitleSource SourceOf(TitleIds title) =>
        sources.FirstOrDefault(s => s.IsOn && s.Knows(title))
        ?? sources.FirstOrDefault(s => s.Knows(title))
        ?? throw new MetadataUnavailableException(UnavailableReason.NotFound, "No source has this title.");
}
