using ReelCabin.Core.Metadata;
using ReelCabin.Core.Parsing;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Identification;

/// <summary>Exact combinations of a library show's name and a translated season title, scoped to one scan.</summary>
internal sealed class LocalShowNames(TitleStore titles)
{
    private readonly Dictionary<int, (HashSet<string> Names, Dictionary<string, HashSet<int>> Seasons)> _shows = [];
    private bool _loaded;

    public void Add(int id, string name, IReadOnlyList<SeasonNames> seasons)
    {
        if (_shows.ContainsKey(id)) return;
        var names = new HashSet<string>(StringComparer.Ordinal) { TitleNormalizer.Normalize(name) };
        var subtitles = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        foreach (var season in seasons)
        {
            foreach (var translation in season.Names)
            {
                var text = TitleNormalizer.Normalize(translation);
                if (text.Length == 0) continue;
                if (season.Season == 1) names.Add(text);
                if (season.Season < 1 || text.Count(char.IsLetter) < 5) continue;
                if (!subtitles.TryGetValue(text, out var numbers)) subtitles[text] = numbers = [];
                numbers.Add(season.Season);
            }
        }

        _shows.Add(id, (names, subtitles));
    }

    public IReadOnlyList<(int Id, int Season)> Find(ParsedMedia parsed)
    {
        var text = TitleNormalizer.Normalize(parsed.Title);
        if (!text.Contains(' ', StringComparison.Ordinal)) return [];
        if (!_loaded)
        {
            foreach (var group in titles.SeasonNamesInLibrary().GroupBy(r => (r.TmdbId, r.Name)))
                Add((int)group.Key.TmdbId, group.Key.Name, group.GroupBy(r => r.Season)
                    .Select(s => new SeasonNames((int)s.Key, s.Select(r => r.Translation).ToList())).ToList());
            _loaded = true;
        }

        var matches = new HashSet<(int, int)>();
        var last = text.LastIndexOf(' ');
        var stem = AlternativeOrders.PartOf(parsed, EpisodeContext.None) is not null && text[(last + 1)..].All(char.IsAsciiDigit)
            ? text[..last] : text;
        foreach (var (id, show) in _shows)
        {
            foreach (var name in show.Names)
            {
                if (name.Length == 0 || !stem.StartsWith(name + " ", StringComparison.Ordinal)) continue;
                var subtitle = stem[(name.Length + 1)..];
                if (show.Seasons.TryGetValue(subtitle, out var seasons) || show.Seasons.TryGetValue(stem, out seasons))
                    foreach (var season in seasons) matches.Add((id, season));
            }
        }

        return matches.ToList();
    }
}
