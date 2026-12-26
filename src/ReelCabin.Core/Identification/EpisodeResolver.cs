using System.Globalization;
using System.Text.RegularExpressions;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Parsing;

namespace ReelCabin.Core.Identification;

/// <summary>The episodes a file holds, ordered by number.</summary>
/// <param name="Part">
/// Set when the file is one part of its single episode ("Bender's Big Score. Part 2" of a film TMDB lists whole): the
/// episode is in several files, and this is the one with that number. Null for a file that holds its episodes whole.
/// </param>
public sealed record EpisodeMatch(IReadOnlyList<EpisodeDetails> Episodes, int? Part = null)
{
    /// <summary>Why the file holds other episodes than its numbers say, for a person checking it. Null when nothing needs saying.</summary>
    public string? Reason { get; init; }

    public static EpisodeMatch None { get; } = new([]);
}

/// <summary>
/// Decides which TMDB episodes a file holds. TMDB's list is the reference: when the number in the file
/// name and TMDB disagree, the episode title wins.
/// </summary>
public static class EpisodeResolver
{
    private const string SegmentSeparator = " & ";
    private const double TieTolerance = 1e-9;

    // A file's "Title. Part 1", "Title Part II", "Title - part two": the title and the part.
    private static readonly Regex FilePart = new(
        @"^(?<whole>.*?\S)[\s.,:;\-–—]*\bpart\s*(?<n>\w+)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // A TMDB name with a part or sequel number: "Title (2)", "Title Part 2", "Title: Part Two", "Title, Episode II",
    // "Title II".
    private static readonly Regex NumberedName = new(
        @"^(?<whole>.*?\S)[\s.,:;\-–—]+(?:\(\s*(?<n>[^)\s]+)\s*\)|(?:part|episode|chapter|pt|ep)\.?\s*#?\s*(?<n>\w+)|(?<n>[ivx]+|\d+))\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // A file's "Story. Part 1 & Part 2", "Story Parts 1 and 2": the story and the first and last part.
    private static readonly Regex StoryPartsName = new(
        @"^(?<story>.*?\S)[\s.,:;\-–—]*\bparts?\s*(?<a>\w+)\s*(?:&|and|-|–)\s*(?:part\s*)?(?<b>\w+)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // What TMDB calls an episode before it knows the name.
    private static readonly Regex Placeholder = new(
        @"^\s*(?:episode\s*#?\s*\d+|tba|tbd)?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly string[] NumberWords =
    [
        "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten",
        "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen", "twenty",
    ];

    /// <summary>
    /// Tries the episode title (whole, then split on " &amp; " with every part matched to its own episode),
    /// then the parsed episode numbers. Returns the episodes ordered by number, or null when nothing fits.
    /// </summary>
    public static IReadOnlyList<EpisodeDetails>? Resolve(ParsedMedia parsed, SeasonDetails season, SeasonDetails? specials) =>
        ResolveInSeason(WithoutShowName(parsed), season, specials, EpisodeContext.None).Episodes;

    /// <summary>
    /// <see cref="Resolve"/>, then the whole show when the title names an episode the season does not hold at
    /// the file's number: a release numbered differently from TMDB (Amazon's Futurama "S04E13 Bend Her" is
    /// TMDB's S05E13), a file of episodes TMDB lists one by one (SpongeBob "A &amp; B &amp; C" or "A-B", see
    /// <see cref="JoinedNames"/>), or one part of a story ("Imaginationland. Part 2" is TMDB's "Imaginationland,
    /// Episode II"). A number the title agrees with is never replaced: the other episodes the title names are added
    /// to it. A part of a film TMDB lists whole ("Bender's Big Score. Part 1") is that episode with its part number.
    /// When the title names another episode and none is found, the file gets no episode (an empty list) rather than
    /// the wrong one. Null means the episodes cannot be told: a number TMDB does not have with no title found, or a
    /// title that fits several episodes equally.
    /// <paramref name="season"/> returns null for a season the show does not have.
    /// <paramref name="seasonNumbers"/> is asked only when the other seasons are needed.
    /// </summary>
    /// <remarks>
    /// With a <paramref name="context"/>, a file whose numbers do not fit (see <see cref="AlternativeOrders"/>) is also
    /// looked up in the show's other numberings: first for a file without an episode title, and only when the title
    /// found nothing for one with a title. Two different answers there send the file to review (null). A show
    /// without other numberings, or one no key can ask about, leaves the file to its plain numbers. Any other failure is
    /// thrown: the plain numbers are known not to fit, so they would be a guess.
    /// </remarks>
    public static async Task<EpisodeMatch?> ResolveAsync(
        ParsedMedia parsed, Func<int, Task<SeasonDetails?>> season, Func<Task<IReadOnlyList<int>>> seasonNumbers,
        EpisodeContext? context = null)
    {
        context ??= EpisodeContext.None;
        parsed = WithoutShowName(parsed);
        var number = parsed.Season ?? 1;
        var own = await season(number).ConfigureAwait(false);
        if (own is { IsUnlisted: true }) return parsed.Episodes.Count == 0 ? null : new EpisodeMatch(AsNumbered(parsed));

        if (!HasTitles(parsed) && await OtherOrderAsync().ConfigureAwait(false) is { } placed) return Placed(placed);

        var match = await ByNameAsync().ConfigureAwait(false);
        if (!HasTitles(parsed) || match is { Episodes.Count: > 0 }) return match;

        return await OtherOrderAsync().ConfigureAwait(false) is { } fallback ? Placed(fallback) : match;

        static EpisodeMatch? Placed(AlternativeOrders.Result result) =>
            result.Verdict == AlternativeOrders.Verdict.Found ? new EpisodeMatch(result.Episodes) { Reason = result.Reason } : null;

        // The show's other numberings, when the file's numbers give a reason to look. Null when they decide nothing.
        async Task<AlternativeOrders.Result?> OtherOrderAsync()
        {
            if (context.Numbering is null || !AlternativeOrders.Triggered(parsed, own, context)) return null;

            ShowNumbering? numbering;
            try
            {
                numbering = await context.Numbering().ConfigureAwait(false);
            }
            catch (MetadataUnavailableException e) when (e.Reason is UnavailableReason.NotFound or UnavailableReason.NoKey)
            {
                return null;
            }

            if (numbering is null) return null;
            var result = await AlternativeOrders.ResolveAsync(parsed, own, season, numbering, context).ConfigureAwait(false);
            return result.Verdict == AlternativeOrders.Verdict.None ? null : result;
        }

        async Task<EpisodeMatch?> ByNameAsync()
        {
            // Season 0 is read only to match an episode title, so a file without one never needs it.
            var specials = number != 0 && HasTitles(parsed) ? await season(0).ConfigureAwait(false) : null;

            if (own is null) return await ElsewhereAsync(specials).ConfigureAwait(false);

            var (episodes, byTitle) = ResolveInSeason(parsed, own, specials, context);
            if (episodes is null)
            {
                // Numbers TMDB has, with a title that ties or fits nothing: no sign of a different numbering.
                return parsed.Episodes.All(n => own.Episodes.Any(e => e.Number == n))
                    ? null
                    : await ElsewhereAsync(specials).ConfigureAwait(false);
            }

            if (byTitle || !TitleDisagrees(parsed, episodes))
            {
                // The episode at the number may be only one of those the title names, with the others in another season.
                if (!byTitle && NamesMore(parsed, episodes)
                    && ResolveJoined(parsed, own, await OthersAsync(specials).ConfigureAwait(false)) is { } all
                    && episodes.All(all.Contains))
                {
                    return new EpisodeMatch(all);
                }

                var merged = byTitle && episodes.Count < parsed.Episodes.Distinct().Count()
                             && episodes.All(e => e.Season == own.Season && parsed.Episodes.Contains(e.Number));
                return new EpisodeMatch(episodes) { Reason = merged ? MergedReason : null };
            }

            // The title names another episode: that one, or none rather than the wrong one at the number.
            return await ElsewhereAsync(specials).ConfigureAwait(false) ?? EpisodeMatch.None;
        }

        // The title in the whole show: as it is, else name by name, else as one part of a story.
        async Task<EpisodeMatch?> ElsewhereAsync(SeasonDetails? specials)
        {
            if (!HasTitles(parsed)) return null;

            var others = await OthersAsync(specials).ConfigureAwait(false);
            var named = ResolveAcrossSeasons(parsed, others) ?? ResolveJoined(parsed, own, others) ?? ResolveSegments(parsed, own, others);
            return named is not null
                ? new EpisodeMatch(named)
                : ResolvePart(parsed, own is null ? others : [own, .. others]);
        }

        // Every season but the file's own: the specials, then the rest in TMDB's order.
        async Task<List<SeasonDetails>> OthersAsync(SeasonDetails? specials)
        {
            var others = new List<SeasonDetails>();
            if (specials is not null) others.Add(specials);
            foreach (var other in await seasonNumbers().ConfigureAwait(false))
            {
                if (other == 0 || other == number) continue;
                try
                {
                    if (await season(other).ConfigureAwait(false) is { } details) others.Add(details);
                }
                catch (MetadataUnavailableException e) when (e.Reason == UnavailableReason.NotFound)
                {
                    // A season TMDB lists but does not have is left out.
                }
            }

            return others;
        }
    }

    /// <summary>
    /// The episodes as the file's name gives them, for a show whose source lists none to check them against
    /// (<see cref="SeasonDetails.IsUnlisted"/>). A title in the name is the episode's when there is one for each number.
    /// </summary>
    public static IReadOnlyList<EpisodeDetails> AsNumbered(ParsedMedia parsed)
    {
        parsed = WithoutShowName(parsed);
        var numbers = parsed.Episodes.Distinct().ToList();
        var titles = Titles(parsed);
        return numbers
            .Select((number, i) => new EpisodeDetails(parsed.Season ?? 1, number, titles.Count == numbers.Count ? titles[i] : "", null, null))
            .OrderBy(e => e.Number).ToList();
    }

    /// <summary>
    /// True when the file has an episode title and it is far from every one of <paramref name="episodes"/>
    /// (below <see cref="ScoringWeights.EpisodeTitleDisagreeThreshold"/>): it names some other episode. A title
    /// of segments ("A &amp; B") agrees when any segment does. Nothing can disagree unless both sides are real
    /// names to compare: a title that is only the show's name ("S24E01. South Park (2020)") or is not in Latin
    /// script (the client asks TMDB for English names) counts as no title, and TMDB's placeholder for a name it
    /// does not know yet ("Episode 5", "TBA") agrees with any title.
    /// </summary>
    public static bool TitleDisagrees(ParsedMedia parsed, IReadOnlyList<EpisodeDetails> episodes)
    {
        var titles = Titles(WithoutShowName(parsed)).Where(IsLatin).ToList();
        if (titles.Count == 0 || episodes.Any(e => Placeholder.IsMatch(e.Name))) return false;

        var names = titles
            .SelectMany(t => t.Split(SegmentSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Append(t))
            .ToList();
        return !episodes.Any(e => names.Any(n => Agrees(n, e.Name)));
    }

    /// <summary>
    /// Close enough, or one name holds the other word for word: a release adds words TMDB does not have
    /// ("Fire &amp; Ice (Extended Cut)" for "Fire &amp; Ice") and still names the same episode.
    /// </summary>
    private static bool Agrees(string title, string episodeName)
    {
        var (a, b) = (TitleNormalizer.Normalize(title), TitleNormalizer.Normalize(episodeName));
        return NameScore(a, b) >= ScoringWeights.EpisodeTitleDisagreeThreshold || Holds(a, b) || Holds(b, a);
    }

    /// <summary>One normalized name holds the other word for word.</summary>
    private static bool Holds(string name, string part) =>
        name.Length > 0 && part.Length > 0 && $" {name} ".Contains($" {part} ", StringComparison.Ordinal);

    /// <summary>The title holds the name of one of these episodes, and other words too.</summary>
    private static bool NamesMore(ParsedMedia parsed, IReadOnlyList<EpisodeDetails> episodes) =>
        Titles(parsed).Select(TitleNormalizer.Normalize).Any(title => episodes
            .Select(e => TitleNormalizer.Normalize(e.Name))
            .Any(name => name.Length < title.Length && Holds(title, name)));

    /// <summary>
    /// Similarity of two normalized episode names. Names that differ only in where the words are split are the same
    /// ("Pre-Hibernation Week" and "Prehibernation Week", "20000 Patties" and "20,000 Patties").
    /// </summary>
    private static double NameScore(string a, string b) => SameName(a, b) ? 1.0 : TitleSimilarity.ScoreNormalized(a, b);

    private static bool SameName(string a, string b) =>
        a.Length > 0 && a.Replace(" ", "", StringComparison.Ordinal) == b.Replace(" ", "", StringComparison.Ordinal);

    /// <summary>
    /// The title and part number of a file's "Story. Part 2" ("Part II", "part two"), or null when the title
    /// does not end in a part number.
    /// </summary>
    public static (string Whole, int Number)? PartOf(string title) =>
        FilePart.Match(title) is { Success: true } m && ParseNumber(m.Groups["n"].Value) is { } n
            ? (m.Groups["whole"].Value, n)
            : null;

    /// <summary>
    /// The story and part number in a file's name ("S05E03 Bender's Big Score. Part 3": "benders big score", 3), the
    /// story normalized. Null for a name with no part number or with several episode titles. A file read as a movie
    /// is named by its title.
    /// </summary>
    public static (string Story, int Number)? NamedPart(ParsedMedia parsed)
    {
        var titles = Titles(parsed);
        var title = titles.Count == 1 ? titles[0] : titles.Count == 0 && parsed.Kind == MediaKind.Movie ? parsed.Title : null;
        return title is not null && PartOf(title) is { } part ? (TitleNormalizer.Normalize(part.Whole), part.Number) : null;
    }

    private static List<string> Titles(ParsedMedia parsed) =>
        [.. parsed.EpisodeTitles.Where(t => !string.IsNullOrWhiteSpace(t))];

    private static bool HasTitles(ParsedMedia parsed) => Titles(parsed).Count > 0;

    /// <summary>The file without episode titles that are only the show's name: those name no episode.</summary>
    private static ParsedMedia WithoutShowName(ParsedMedia parsed)
    {
        var show = TitleNormalizer.Normalize(parsed.Title);
        return parsed.EpisodeTitles.Any(t => TitleNormalizer.Normalize(t) == show)
            ? parsed with { EpisodeTitles = [.. parsed.EpisodeTitles.Where(t => TitleNormalizer.Normalize(t) != show)] }
            : parsed;
    }

    /// <summary>Has letters, and every one of them is Latin.</summary>
    private static bool IsLatin(string title) =>
        title.Any(char.IsLetter)
        && title.Where(char.IsLetter).All(c => c <= 'ɏ' || c is >= 'Ḁ' and <= 'ỿ');

    /// <summary>
    /// The episodes a title names one after another (see <see cref="JoinedNames"/>), each found in the file's season,
    /// else in the others. Null unless the whole title is such names.
    /// </summary>
    private static IReadOnlyList<EpisodeDetails>? ResolveJoined(ParsedMedia parsed, SeasonDetails? own, IReadOnlyList<SeasonDetails> others) =>
        Titles(parsed) is [var title] ? ResolveJoined(title, own is null ? [others] : [[own], others]) : null;

    /// <param name="pools">Where a name is looked up: the first pool that has it decides.</param>
    private static IReadOnlyList<EpisodeDetails>? ResolveJoined(string title, IReadOnlyList<IReadOnlyList<SeasonDetails>> pools)
    {
        var names = pools.Select(NamesOf).ToList();
        return JoinedNames.Read(title, Find) is { } all ? Ordered([.. all]) : null;

        EpisodeDetails? Find(string name) =>
            names.Select(pool => NameMatches(name, pool)).FirstOrDefault(found => found.Count > 0) is [var only] ? only : null;
    }

    /// <summary>
    /// Each segment of the title ("A &amp; B") links the one episode its name matches: in the file's season, else in
    /// the others. A segment of several names links each of them ("A &amp; B, C"). One that finds nothing, or
    /// several, is left out. Null when the title has no segments or none finds anything.
    /// </summary>
    private static IReadOnlyList<EpisodeDetails>? ResolveSegments(
        ParsedMedia parsed, SeasonDetails? own, IReadOnlyList<SeasonDetails> others)
    {
        var segments = Titles(parsed)
            .SelectMany(t => t.Split(SegmentSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .ToList();
        if (segments.Count < 2) return null;

        var found = new List<EpisodeDetails>();
        foreach (var segment in segments)
        {
            if (Find(segment) is { } episode) found.Add(episode);
            else if (ResolveJoined(segment, own is null ? [others] : [[own], others]) is { } joined) found.AddRange(joined);
        }

        return found.Count == 0 ? null : Ordered([.. found.Distinct()]);

        EpisodeDetails? Find(string name)
        {
            if (own is not null)
            {
                var inSeason = SegmentMatches(name, [own]);
                if (inSeason.Count > 0) return inSeason.Count == 1 ? inSeason[0] : null;
            }

            var elsewhere = SegmentMatches(name, others);
            return elsewhere.Count == 1 ? elsewhere[0] : null;
        }
    }

    /// <summary>
    /// A file's "Story. Part N" in the whole show: the one episode with the same name and part number in any
    /// form ("Story (2)", "Story, Episode II"), or for part 1 the bare "Story" next to numbered later parts.
    /// When TMDB lists the story only whole and unnumbered (a film split into parts, like "Bender's Big
    /// Score"), the file is that episode's part. Several such stories give no episode (empty). Null when the
    /// title is no part title or nothing fits.
    /// </summary>
    private static EpisodeMatch? ResolvePart(ParsedMedia parsed, IReadOnlyList<SeasonDetails> show)
    {
        if (Titles(parsed) is not [var title] || PartOf(title) is not { } part) return null;

        var sameStory = show
            .SelectMany(s => s.Episodes)
            .Select(e => (Episode: e, Name: NumberOf(e.Name)))
            .Where(x => TitleSimilarity.Score(part.Whole, x.Name.Whole) >= ScoringWeights.OtherSeasonTitleThreshold)
            .ToList();

        var samePart = sameStory.Where(x => x.Name.Number == part.Number).Select(x => x.Episode).ToList();
        if (samePart.Count > 0) return samePart.Count == 1 ? new EpisodeMatch(samePart) : null;

        var whole = sameStory.Where(x => x.Name.Number is null).Select(x => x.Episode).ToList();
        if (part.Number == 1 && whole.Count == 1 && sameStory.Any(x => x.Name.Number > 1)) return new EpisodeMatch(whole);
        return whole.Count switch
        {
            0 => null,
            1 => new EpisodeMatch(whole, part.Number),
            _ => EpisodeMatch.None,
        };
    }

    /// <summary>
    /// A file with no episode number that lies among a show's episodes ("Futurama\Bender's Big Score (2007).mkv"):
    /// the one special with its name, or as a part of it ("Bender's Big Score Part 2"). The show's own name in front
    /// of either name does not count, and a year in the file name must be the special's, give or take one. Null when no
    /// special, or more than one, fits: the file is then a film of its own.
    /// </summary>
    public static EpisodeMatch? ResolveFilm(ParsedMedia parsed, string showName, SeasonDetails specials)
    {
        var show = TitleNormalizer.Normalize(showName);
        var title = Bare(parsed.Title);
        if (title.Length == 0 || title == show) return null;

        if (PartOf(title) is { } part)
        {
            var story = Named(TitleNormalizer.Normalize(part.Whole)).Where(e => NumberOf(e.Name).Number is null).ToList();
            return story.Count == 1 ? new EpisodeMatch(story, part.Number) : null;
        }

        var whole = Named(title).ToList();
        return whole.Count == 1 ? new EpisodeMatch(whole) : null;

        string Bare(string name)
        {
            var normalized = TitleNormalizer.Normalize(name);
            // Normalized again: what follows the show's name may open with "the".
            return show.Length > 0 && normalized.StartsWith(show + " ", StringComparison.Ordinal)
                ? TitleNormalizer.Normalize(normalized[(show.Length + 1)..])
                : normalized;
        }

        IEnumerable<EpisodeDetails> Named(string name) => specials.Episodes.Where(e =>
            TitleSimilarity.ScoreNormalized(name, Bare(e.Name)) >= ScoringWeights.OtherSeasonTitleThreshold
            && (parsed.Year is not { } year || e.AirDate is not { } aired || Math.Abs(aired.Year - year) <= 1));
    }

    /// <summary>A TMDB name split into its story and part number. The number is null for a name without one.</summary>
    private static (string Whole, int? Number) NumberOf(string name) =>
        NumberedName.Match(name) is { Success: true } m && ParseNumber(m.Groups["n"].Value) is { } n
            ? (m.Groups["whole"].Value, n)
            : (name, null);

    /// <summary>Digits, a Roman numeral up to XX, or a number word up to twenty.</summary>
    private static int? ParseNumber(string text)
    {
        var token = text.Trim().ToLowerInvariant();
        if (int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var digits)) return digits;

        var word = Array.IndexOf(NumberWords, token);
        if (word > 0) return word;

        if (token.Length == 0 || token.Any(c => c is not ('i' or 'v' or 'x'))) return null;
        int total = 0, previous = 0;
        foreach (var value in token.Reverse().Select(c => c switch { 'i' => 1, 'v' => 5, _ => 10 }))
        {
            total += value < previous ? -value : value;
            previous = Math.Max(previous, value);
        }

        return total is > 0 and <= 20 ? total : null;
    }

    private static List<(EpisodeDetails Episode, string Name)> NamesOf(IEnumerable<SeasonDetails> seasons) =>
        [.. seasons.SelectMany(s => s.Episodes).Select(e => (e, TitleNormalizer.Normalize(e.Name)))];

    /// <summary>Episodes whose name is at least <see cref="ScoringWeights.OtherSeasonTitleThreshold"/> like this normalized one.</summary>
    private static List<EpisodeDetails> CloseMatches(string name, IEnumerable<(EpisodeDetails Episode, string Name)> names) =>
        [.. names.Where(n => NameScore(name, n.Name) >= ScoringWeights.OtherSeasonTitleThreshold).Select(n => n.Episode)];

    /// <summary>
    /// The episodes with this normalized name, else its <see cref="CloseMatches"/>. One word ("Gone", "Fire") needs the
    /// exact name: a near miss on a short common word is too often another episode.
    /// </summary>
    private static List<EpisodeDetails> NameMatches(string name, IReadOnlyList<(EpisodeDetails Episode, string Name)> names)
    {
        List<EpisodeDetails> same = [.. names.Where(n => SameName(name, n.Name)).Select(n => n.Episode)];
        return same.Count > 0 || !name.Contains(' ', StringComparison.Ordinal) ? same : CloseMatches(name, names);
    }

    /// <summary><see cref="NameMatches"/> for one segment of a title, else the episodes whose name holds all its words.</summary>
    private static List<EpisodeDetails> SegmentMatches(string segment, IEnumerable<SeasonDetails> seasons)
    {
        var name = TitleNormalizer.Normalize(segment);
        var names = NamesOf(seasons);
        var matches = NameMatches(name, names);
        return matches.Count > 0 || !name.Contains(' ', StringComparison.Ordinal) ? matches : Containing(name, names);
    }

    /// <summary>
    /// Episodes whose name holds the segment word for word: a release that drops the show's name from a segment
    /// ("vs.The Patty Gadget" for "SpongeBob vs. The Patty Gadget").
    /// </summary>
    private static List<EpisodeDetails> Containing(string segment, IEnumerable<(EpisodeDetails Episode, string Name)> names) =>
        [.. names.Where(n => Holds(n.Name, segment)).Select(n => n.Episode)];

    private static bool IsOneWord(string title)
    {
        var normalized = TitleNormalizer.Normalize(title);
        return normalized.Length > 0 && !normalized.Contains(' ', StringComparison.Ordinal);
    }


    /// <summary>
    /// The episode title (whole, then every segment) in the season and its specials, else the numbers.
    /// ByTitle tells which of the two decided.
    /// </summary>
    private static (IReadOnlyList<EpisodeDetails>? Episodes, bool ByTitle) ResolveInSeason(
        ParsedMedia parsed, SeasonDetails season, SeasonDetails? specials, EpisodeContext context)
    {
        SeasonDetails[] pools = specials is null ? [season] : [season, specials];

        var byTitle = ResolveByTitles(parsed, pools);
        if (byTitle.Ambiguous) return (null, false);

        if (byTitle.Episodes is null) return (ResolveByNumbers(parsed, season), false);

        return KeepsWholeRange(byTitle.Episodes, parsed, season) && !MergedRange(byTitle.Episodes, parsed, season, context)
            ? (ResolveByNumbers(parsed, season), true)
            : (byTitle.Episodes, true);
    }

    /// <summary>
    /// A double file ("S04E01E02 Fun Run") whose title names one episode that TMDB lists merged, as one long entry
    /// for the whole story: the file holds that entry alone, not the next one too. True only when the title names
    /// a merged story (the entry runs well past the season's usual length, or the title says "Part 1 &amp; Part 2" of an
    /// entry TMDB does not split) and something confirms where it ends: another file of the folder names each left-out
    /// episode, or the file's length fits the entry and not the whole range. A real two-episode file keeps both.
    /// </summary>
    private static bool MergedRange(
        IReadOnlyList<EpisodeDetails> matched, ParsedMedia parsed, SeasonDetails season, EpisodeContext context)
    {
        var left = season.Episodes.Where(e => parsed.Episodes.Contains(e.Number) && !matched.Contains(e)).ToList();
        if (left.Count == 0) return false;

        var titles = Titles(parsed);
        var merged = matched.Any(e => IsLong(e, season)) || titles.Any(t => StoryParts(t) is not null);
        if (!merged) return false;

        if (context.DurationS is > 0 and var seconds)
        {
            var minutes = seconds / 60;
            var entry = matched.Sum(e => e.RuntimeMin ?? 0);
            var whole = entry + left.Sum(e => e.RuntimeMin ?? 0);
            if (entry > 0 && Near(minutes, entry) && !Near(minutes, whole)) return true;
        }

        if (context.Neighbors?.Invoke() is not { Count: > 0 } neighbors) return false;
        var named = neighbors
            .Where(n => n != parsed && (n.Season ?? 1) == season.Season)
            .SelectMany(n => Titles(WithoutShowName(n)))
            .ToList();
        return left.All(e => named.Any(t => Agrees(t, e.Name)));

        static bool Near(double minutes, int runtime) => Math.Abs(minutes - runtime) <= runtime * MergedRuntimeTolerance;
    }

    internal const string MergedReason = "TMDB lists this story as one episode";

    /// <summary>The share either way a file's length may differ from TMDB's runtime and still fit it.</summary>
    private const double MergedRuntimeTolerance = 0.2;

    /// <summary>How much longer than the season's usual episode a merged entry runs.</summary>
    private const double MergedLengthFactor = 1.6;

    private static bool IsLong(EpisodeDetails episode, SeasonDetails season)
    {
        var runtimes = season.Episodes.Select(e => e.RuntimeMin).OfType<int>().Where(r => r > 0).Order().ToList();
        return episode.RuntimeMin is > 0 and var runtime && runtimes.Count >= 3
               && runtime >= runtimes[runtimes.Count / 2] * MergedLengthFactor;
    }

    /// <summary>
    /// A title that names only part of a parsed range ("S01E01-E02 Pilot") does not disagree with the numbers:
    /// the file holds the whole range. True when every title match sits in the requested season, inside the
    /// parsed numbers, and every parsed number exists in that season.
    /// </summary>
    private static bool KeepsWholeRange(IReadOnlyList<EpisodeDetails> matched, ParsedMedia parsed, SeasonDetails season) =>
        matched.All(e => e.Season == season.Season && parsed.Episodes.Contains(e.Number))
        && parsed.Episodes.All(n => season.Episodes.Any(e => e.Number == n));

    private static TitleResult ResolveByTitles(ParsedMedia parsed, SeasonDetails[] pools)
    {
        var titles = parsed.EpisodeTitles.Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
        if (titles.Count == 0) return TitleResult.None;

        var matched = new List<EpisodeDetails>();
        foreach (var title in titles)
        {
            var result = ResolveTitle(title, parsed.Episodes, pools);
            if (result.Episodes is null) return result;
            foreach (var episode in result.Episodes)
            {
                if (!matched.Contains(episode)) matched.Add(episode);
            }
        }

        return new TitleResult(Ordered(matched), false);
    }

    /// <summary>
    /// The story and part range of a title that names several parts of one story ("The Delivery. Part 1 &amp; Part 2"),
    /// or null.
    /// </summary>
    internal static (string Story, int First, int Last)? StoryParts(string title) =>
        StoryPartsName.Match(title) is { Success: true } m
        && ParseNumber(m.Groups["a"].Value) is { } first && ParseNumber(m.Groups["b"].Value) is { } last && last > first
            ? (m.Groups["story"].Value, first, last)
            : null;

    private static TitleResult ResolveTitle(string title, IReadOnlyList<int> parsedNumbers, SeasonDetails[] pools)
    {
        // Several parts of one story: TMDB's own parts of it, else the story as one entry. The segments of the title are
        // left to the steps below.
        if (StoryParts(title) is { } story)
        {
            var parts = pools
                .SelectMany(p => p.Episodes)
                .Select(e => (Episode: e, Name: NumberOf(e.Name)))
                .Where(x => x.Name.Number is { } n && n >= story.First && n <= story.Last
                            && TitleSimilarity.Score(story.Story, x.Name.Whole) >= ScoringWeights.EpisodeTitleThreshold)
                .Select(x => x.Episode)
                .ToList();
            if (parts.Count == story.Last - story.First + 1) return new TitleResult(Ordered(parts), false);

            var entry = PickBest(story.Story, parsedNumbers, pools, []);
            if (entry.Ambiguous) return TitleResult.Tie;
            if (entry.Episode is not null) return new TitleResult([entry.Episode], false);
        }

        var whole = PickBest(title, parsedNumbers, pools, []);
        if (whole.Ambiguous) return TitleResult.Tie;

        // A long name and a short one together are close to the long one alone, so names that account for every word
        // go before a close match.
        var isName = whole.Episode is { } named && SameName(TitleNormalizer.Normalize(title), TitleNormalizer.Normalize(named.Name));
        if (!isName && ResolveJoined(title, [.. pools.Select(p => (IReadOnlyList<SeasonDetails>)[p])]) is { } joined)
            return new TitleResult(joined, false);
        if (whole.Episode is not null) return new TitleResult([whole.Episode], false);

        var segments = title.Split(SegmentSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (segments.Length < 2) return TitleResult.None;

        var used = new List<EpisodeDetails>();
        foreach (var part in segments)
        {
            var pick = PickBest(part, parsedNumbers, pools, used, exact: IsOneWord(part));
            if (pick.Episode is null) return pick.Ambiguous ? TitleResult.Tie : TitleResult.None;
            used.Add(pick.Episode);
        }

        return new TitleResult(used, false);
    }

    /// <summary>
    /// Best episode for a title in the first pool that has a match at or above the threshold. A tie for the
    /// top score goes to the episode whose number was parsed from the file name, else the title is ambiguous
    /// and the file stays unresolved. With <paramref name="exact"/> (a one-word segment) only the same name matches.
    /// </summary>
    private static Pick PickBest(
        string title, IReadOnlyList<int> parsedNumbers, SeasonDetails[] pools, List<EpisodeDetails> exclude, bool exact = false)
    {
        var name = TitleNormalizer.Normalize(title);
        foreach (var pool in pools)
        {
            var scored = NamesOf([pool])
                .Where(n => !exclude.Contains(n.Episode))
                .Select(n => (n.Episode, Score: !exact ? NameScore(name, n.Name) : SameName(name, n.Name) ? 1.0 : 0.0))
                .Where(x => x.Score >= ScoringWeights.EpisodeTitleThreshold)
                .ToList();
            if (scored.Count == 0) continue;

            var top = scored.Max(x => x.Score);
            var best = scored.Where(x => top - x.Score <= TieTolerance).Select(x => x.Episode).ToList();
            if (best.Count == 1) return new Pick(best[0], false);

            var byNumber = best.Where(e => parsedNumbers.Contains(e.Number)).ToList();
            return byNumber.Count == 1 ? new Pick(byNumber[0], false) : Pick.Tie;
        }

        return Pick.None;
    }

    /// <summary>
    /// For a file whose episode number TMDB does not have (a release numbered differently, such as Amazon's
    /// Futurama): each episode title must match exactly one episode in <paramref name="seasons"/> at
    /// <see cref="ScoringWeights.OtherSeasonTitleThreshold"/> or above. Returns the episodes ordered, or null.
    /// </summary>
    public static IReadOnlyList<EpisodeDetails>? ResolveAcrossSeasons(ParsedMedia parsed, IReadOnlyList<SeasonDetails> seasons)
    {
        var titles = parsed.EpisodeTitles.Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
        if (titles.Count == 0) return null;

        var names = NamesOf(seasons);
        var found = new List<EpisodeDetails>();
        foreach (var title in titles)
        {
            var matches = CloseMatches(TitleNormalizer.Normalize(title), names);
            if (matches.Count != 1) return null;
            if (!found.Contains(matches[0])) found.Add(matches[0]);
        }

        return Ordered(found);
    }

    private static IReadOnlyList<EpisodeDetails>? ResolveByNumbers(ParsedMedia parsed, SeasonDetails season)
    {
        if (parsed.Episodes.Count == 0) return null;

        var found = new List<EpisodeDetails>();
        foreach (var number in parsed.Episodes.Distinct())
        {
            var episode = season.Episodes.FirstOrDefault(e => e.Number == number);
            if (episode is null) return null;
            found.Add(episode);
        }

        return Ordered(found);
    }

    private static IReadOnlyList<EpisodeDetails> Ordered(List<EpisodeDetails> episodes) =>
        episodes.OrderBy(e => e.Season).ThenBy(e => e.Number).ToList();

    /// <summary>Titles matched (Episodes set), found nothing (None), or matched several episodes equally (Tie).</summary>
    private readonly record struct TitleResult(IReadOnlyList<EpisodeDetails>? Episodes, bool Ambiguous)
    {
        public static TitleResult None => new(null, false);
        public static TitleResult Tie => new(null, true);
    }

    private readonly record struct Pick(EpisodeDetails? Episode, bool Ambiguous)
    {
        public static Pick None => new(null, false);
        public static Pick Tie => new(null, true);
    }
}
