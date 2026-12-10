using System.Text.Json;
using System.Text.Json.Serialization;
using ReelCabin.Core.Probing;

namespace ReelCabin.Core.Storage;

/// <summary>How <see cref="FileTags"/> is stored in files.tags. Parts the file doesn't give are left out.</summary>
internal static class FileTagsJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Serialize(FileTags tags) => JsonSerializer.Serialize(tags, Options);

    /// <summary>Null for a file not read yet. Text this version can't read counts as not read, so the file is read again.</summary>
    public static FileTags? Deserialize(string? json)
    {
        if (json is null) return null;

        try
        {
            return JsonSerializer.Deserialize<FileTags>(json, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
