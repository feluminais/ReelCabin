using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Globalization;

namespace ReelCabin.Core.Metadata;

/// <summary>Countries by ISO 3166-1 code, the way TMDB names them and the app stores them.</summary>
public static class Countries
{
    // Codes for countries that no longer exist, which Windows has no name for, and the names Windows words in full.
    private static readonly FrozenDictionary<string, string> Names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["SU"] = "Soviet Union",
        ["XC"] = "Czechoslovakia",
        ["XG"] = "East Germany",
        ["YU"] = "Yugoslavia",
        ["CS"] = "Serbia and Montenegro",
        ["HK"] = "Hong Kong",
        ["MO"] = "Macau",
        ["PS"] = "Palestine",
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    // What OMDb and Wikidata call a country where Windows has another name for it.
    private static readonly (string Name, string Code)[] OtherNames =
    [
        ("USA", "US"), ("UK", "GB"), ("West Germany", "DE"), ("Czech Republic", "CZ"), ("Turkey", "TR"), ("Russia", "RU"),
        ("South Korea", "KR"), ("Macao", "MO"), ("Federal Republic of Yugoslavia", "YU"),
        ("People's Republic of China", "CN"), ("Kingdom of the Netherlands", "NL"), ("German Democratic Republic", "XG"), ("British Hong Kong", "HK"),
        ("Socialist Federal Republic of Yugoslavia", "YU"), ("State of Palestine", "PS"), ("Republic of Ireland", "IE"),
    ];

    private static readonly Lazy<FrozenDictionary<string, string>> Codes = new(BuildCodes);

    // The filters and the search name the countries of every title, and Windows builds a whole region for each answer.
    private static readonly ConcurrentDictionary<string, string> Asked = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The English name of a country, or the code itself when neither the app nor Windows knows it.</summary>
    public static string Name(string code) => Asked.GetOrAdd(code, NameOf);

    private static string NameOf(string code)
    {
        if (Names.TryGetValue(code, out var known)) return known;

        try
        {
            return new RegionInfo(code).EnglishName;
        }
        catch (ArgumentException)
        {
            return code;
        }
    }

    /// <summary>The code of a country given by its English name. Null for a name nothing has.</summary>
    public static string? Code(string name) => Codes.Value.GetValueOrDefault(name.Trim());

    private static FrozenDictionary<string, string> BuildCodes()
    {
        var codes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, code) in OtherNames) codes[name] = code;
        foreach (var (code, name) in Names) codes[name] = code;
        foreach (var culture in CultureInfo.GetCultures(CultureTypes.SpecificCultures))
        {
            var region = new RegionInfo(culture.Name);
            if (region.TwoLetterISORegionName.Length == 2) codes.TryAdd(region.EnglishName, region.TwoLetterISORegionName);
        }

        return codes.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }
}
