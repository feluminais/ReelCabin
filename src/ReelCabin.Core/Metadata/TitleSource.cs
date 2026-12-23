using System.Text.Json.Serialization;

namespace ReelCabin.Core.Metadata;

/// <summary>
/// The sources a title or a season was answered by. A title can have more than one: the source it was read from, and
/// any that filled what that one left out. <see cref="None"/> is what was stored before this was recorded.
/// </summary>
[Flags]
[JsonConverter(typeof(JsonStringEnumConverter<TitleSource>))]
public enum TitleSource
{
    None = 0,
    Tmdb = 1,
    Omdb = 2,

    /// <summary>With Wikipedia's descriptions.</summary>
    Wikidata = 4,
}

internal static class TitleSources
{
    /// <summary>What <see cref="TitleSource.None"/> stands for: before sources were recorded, the key alone said it.</summary>
    public static TitleSource Or(this TitleSource from, int key) =>
        from != TitleSource.None ? from : ImdbKeys.IsImdbKey(key) ? TitleSource.Omdb : TitleSource.Tmdb;
}
