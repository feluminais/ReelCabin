using System.Net.Http.Headers;

namespace ReelCabin.Core.Metadata.Tmdb;

/// <summary>
/// TMDB issues two kinds of credentials. The v4 read access token is a JWT (starts with "eyJ") and goes
/// in an Authorization header. The v3 API key is a short hex string and goes in the api_key query parameter.
/// </summary>
public static class TmdbAuth
{
    public static string NormalizeKey(string? raw)
    {
        var key = (raw ?? "").Trim();
        if (key.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            key = key["Bearer ".Length..].Trim();
        return key;
    }

    public static bool IsValidFormat(string key) =>
        key.Length > 0
        && !key.Contains("://", StringComparison.Ordinal)
        && key.All(c => c is >= '!' and <= '~');

    internal static bool IsBearer(string key) => key.StartsWith("eyJ", StringComparison.Ordinal);

    /// <summary>Builds a GET request for <paramref name="path"/> with the query and credentials applied.</summary>
    internal static HttpRequestMessage CreateRequest(string baseUrl, string path, string key,
        IEnumerable<KeyValuePair<string, string>> query)
    {
        key = NormalizeKey(key);
        if (!IsValidFormat(key))
            throw new MetadataUnavailableException(UnavailableReason.KeyRejected, "TMDB API key has an invalid format.", service: ApiService.Tmdb);

        var pairs = query.Select(p => $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(p.Value)}").ToList();
        var bearer = IsBearer(key);
        if (!bearer) pairs.Add($"api_key={Uri.EscapeDataString(key)}");

        var uri = new Uri($"{baseUrl}{path}?{string.Join('&', pairs)}");
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (bearer) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }
}
