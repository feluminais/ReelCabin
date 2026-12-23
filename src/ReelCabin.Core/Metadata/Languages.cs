using System.Collections.Frozen;
using System.Globalization;

namespace ReelCabin.Core.Metadata;

/// <summary>Languages by ISO 639-1 code, the way TMDB names them and the app stores them.</summary>
internal static class Languages
{
    private static readonly Lazy<FrozenDictionary<string, string>> Codes = new(BuildCodes);

    /// <summary>The code of a language given by its English name. Null for a name nothing has.</summary>
    public static string? Code(string name) => Codes.Value.GetValueOrDefault(name.Trim());

    private static FrozenDictionary<string, string> BuildCodes()
    {
        var codes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var culture in CultureInfo.GetCultures(CultureTypes.NeutralCultures))
        {
            if (culture.TwoLetterISOLanguageName.Length == 2) codes.TryAdd(culture.EnglishName, culture.TwoLetterISOLanguageName);
        }

        return codes.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }
}
