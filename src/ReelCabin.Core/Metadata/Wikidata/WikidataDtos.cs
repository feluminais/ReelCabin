using System.Text.Json;
using System.Text.Json.Serialization;

namespace ReelCabin.Core.Metadata.Wikidata;

/// <summary>What every answer of Wikidata's API can be instead: it reports most errors with status 200.</summary>
internal abstract class WikiAnswer
{
    [JsonPropertyName("error")] public WikiError? Error { get; set; }
}

internal sealed class WikiError
{
    [JsonPropertyName("code")] public string? Code { get; set; }
}

internal sealed class WikiSearch : WikiAnswer
{
    [JsonPropertyName("query")] public WikiFound? Query { get; set; }
}

internal sealed class WikiFound
{
    [JsonPropertyName("search")] public List<WikiHit>? Search { get; set; }
}

internal sealed class WikiHit
{
    /// <summary>The item's id ("Q42198").</summary>
    [JsonPropertyName("title")] public string? Title { get; set; }
}

internal sealed class WikiEntities : WikiAnswer
{
    [JsonPropertyName("entities")] public Dictionary<string, WikiEntity>? Entities { get; set; }
}

internal sealed class WikiEntity
{
    [JsonPropertyName("id")] public string? Id { get; set; }

    /// <summary>By language. A name that is the same everywhere may be under "mul" alone.</summary>
    [JsonPropertyName("labels")] public Dictionary<string, WikiText>? Labels { get; set; }

    [JsonPropertyName("claims")] public Dictionary<string, List<WikiClaim>>? Claims { get; set; }

    /// <summary>The articles about it, by site ("enwiki").</summary>
    [JsonPropertyName("sitelinks")] public Dictionary<string, WikiArticle>? Sitelinks { get; set; }
}

internal sealed class WikiText
{
    [JsonPropertyName("value")] public string? Value { get; set; }
}

internal sealed class WikiArticle
{
    [JsonPropertyName("title")] public string? Title { get; set; }
}

internal sealed class WikiClaim
{
    [JsonPropertyName("mainsnak")] public WikiValue? Main { get; set; }

    /// <summary>"preferred", "normal" or "deprecated".</summary>
    [JsonPropertyName("rank")] public string? Rank { get; set; }

    [JsonPropertyName("qualifiers")] public Dictionary<string, List<WikiValue>>? Qualifiers { get; set; }
}

internal sealed class WikiValue
{
    /// <summary>Null when the value is unknown or there is none.</summary>
    [JsonPropertyName("datavalue")] public WikiData? Data { get; set; }

    /// <summary>A text or an id.</summary>
    public string? Text => Data?.Value is { ValueKind: JsonValueKind.String } text ? text.GetString() : null;

    /// <summary>One part of a value with several: the id of an item, the time of a date.</summary>
    public string? Part(string name) =>
        Data?.Value is { ValueKind: JsonValueKind.Object } value && value.TryGetProperty(name, out var part)
            ? part.ValueKind == JsonValueKind.String ? part.GetString() : part.GetRawText()
            : null;
}

internal sealed class WikiData
{
    [JsonPropertyName("value")] public JsonElement Value { get; set; }
}

/// <summary>Wikipedia's summary of an article.</summary>
internal sealed class WikiSummary
{
    /// <summary>"standard" for an article. A list of meanings is "disambiguation".</summary>
    [JsonPropertyName("type")] public string? Type { get; set; }

    [JsonPropertyName("wikibase_item")] public string? Item { get; set; }

    [JsonPropertyName("extract")] public string? Extract { get; set; }

    [JsonPropertyName("content_urls")] public WikiAddresses? Addresses { get; set; }
}

internal sealed class WikiAddresses
{
    [JsonPropertyName("desktop")] public WikiAddress? Desktop { get; set; }
}

internal sealed class WikiAddress
{
    [JsonPropertyName("page")] public string? Page { get; set; }
}
