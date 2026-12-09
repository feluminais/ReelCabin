using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using ReelCabin.Core.Accounts;

namespace ReelCabin.Core.Remote;

/// <summary>"Who is sharing here?"</summary>
/// <param name="Nonce">Comes back in the reply, so an old or made-up one is told apart.</param>
/// <param name="Fingerprint">Only the server with this certificate answers, or every server when null.</param>
/// <remarks>
/// Nothing else is allowed in it. A reply has every field of a probe, and two servers that took each other's replies for
/// questions would answer back and forth.
/// </remarks>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DiscoveryProbe(string App, int V, string Nonce, string? Fingerprint);

/// <param name="Port">Where the server's HTTPS listens. Its address is whatever the reply came from.</param>
/// <param name="Name">The library's name, sent only while the server waits for a new device.</param>
public sealed record DiscoveryReply(string App, int V, string Nonce, int Port, string Fingerprint, int Api, string? Name);

/// <summary>
/// The datagrams that find a server on a local network: one JSON object each, over UDP. Both readers take bytes from
/// anyone on the network, and give null for whatever isn't exactly one of these.
/// </summary>
public static class Discovery
{
    /// <summary>Fixed, whatever TCP port is configured: a device that is looking can't know that one.</summary>
    public const int Port = 47880;

    public const int MaxBytes = 512;

    private const string App = "reelcabin";
    private const int Version = 1;
    private const int MaxNonce = 64;
    private const int MaxName = 64;

    // The strict default writes every letter outside ASCII as six bytes, and nothing here lands in a web page.
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static byte[] Probe(string nonce, string? fingerprint) =>
        JsonSerializer.SerializeToUtf8Bytes(new DiscoveryProbe(App, Version, nonce, fingerprint), Json);

    /// <summary>A name too long for the datagram is cut short.</summary>
    public static byte[] Reply(string nonce, int port, string fingerprint, string? name)
    {
        var kept = CleanName(name);
        while (true)
        {
            var data = JsonSerializer.SerializeToUtf8Bytes(
                new DiscoveryReply(App, Version, nonce, port, fingerprint, ApiVersion.Current, kept), Json);
            if (data.Length <= MaxBytes || kept is null) return data;

            // By rune: half of a surrogate pair is no character.
            var runes = kept.EnumerateRunes().ToList();
            kept = runes.Count > 1 ? string.Concat(runes.Take(runes.Count - 1)) : null;
        }
    }

    public static DiscoveryProbe? ReadProbe(ReadOnlySpan<byte> data) =>
        Read<DiscoveryProbe>(data) is { App: App, V: Version, Nonce.Length: > 0 and <= MaxNonce } probe
        && (probe.Fingerprint is null || ServerEndpoint.IsFingerprint(probe.Fingerprint))
            ? probe
            : null;

    public static DiscoveryReply? ReadReply(ReadOnlySpan<byte> data) =>
        Read<DiscoveryReply>(data) is { App: App, V: Version, Nonce.Length: > 0 and <= MaxNonce, Port: > 0 and <= 65535 } reply
        && ServerEndpoint.IsFingerprint(reply.Fingerprint)
            ? reply with { Name = CleanName(reply.Name) }
            : null;

    private static T? Read<T>(ReadOnlySpan<byte> data)
        where T : class
    {
        if (data.Length is 0 or > MaxBytes) return null;

        try
        {
            return JsonSerializer.Deserialize<T>(data, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Whoever is on the network wrote it, and it lands on screen.
    private static string? CleanName(string? name)
    {
        if (name is null) return null;

        var kept = string.Concat(PlainName.Strip(name).EnumerateRunes().Take(MaxName)).Trim();
        return kept.Length > 0 ? kept : null;
    }
}
