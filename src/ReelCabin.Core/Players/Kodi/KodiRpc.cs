using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace ReelCabin.Core.Players.Kodi;

/// <summary>
/// The part of Kodi's JSON-RPC a session uses: the methods, the parameters it sends and the answers it reads.
/// Kodi listens for it on TCP port 9090 of the local machine while "Allow remote control from applications on this
/// system" is on, which it is by default.
/// </summary>
public static class KodiRpc
{
    public const int DefaultPort = 9090;

    public const string Ping = "JSONRPC.Ping";
    public const string ActivePlayers = "Player.GetActivePlayers";
    public const string Open = "Player.Open";
    public const string Properties = "Player.GetProperties";
    public const string Item = "Player.GetItem";
    public const string PlayPause = "Player.PlayPause";
    public const string Seek = "Player.Seek";
    public const string Stop = "Player.Stop";

    /// <summary>
    /// Notifications: a file started, a file stopped (<c>end</c> says whether it played to its end), and the file
    /// paused or played on.
    /// </summary>
    public const string OnPlay = "Player.OnPlay";
    public const string OnStop = "Player.OnStop";
    public const string OnPause = "Player.OnPause";
    public const string OnResume = "Player.OnResume";

    /// <summary>One request as Kodi reads it. <paramref name="parameters"/> is a JSON object or null for none.</summary>
    public static string Request(long id, string method, string? parameters) =>
        string.Create(CultureInfo.InvariantCulture, $"{{\"jsonrpc\":\"2.0\",\"id\":{id},\"method\":\"{method}\",\"params\":{parameters ?? "{}"}}}");

    /// <summary>Opens a file, at <paramref name="startAt"/> when that is past the start.</summary>
    public static string OpenParams(string file, TimeSpan? startAt) => Write(json =>
    {
        json.WriteStartObject("item");
        json.WriteString("file", file);
        json.WriteEndObject();
        if (startAt is not { } at || at <= TimeSpan.Zero) return;

        json.WriteStartObject("options");
        WriteTime(json, "resume", at);
        json.WriteEndObject();
    });

    public static string PlayerParams(int playerId) => Write(json => json.WriteNumber("playerid", playerId));

    /// <summary>Asks for the position, the length and the speed (0 when paused).</summary>
    public static string PropertiesParams(int playerId) => WithProperties(playerId, "time", "totaltime", "speed");

    /// <summary>Asks for the path of the file that plays.</summary>
    public static string ItemParams(int playerId) => WithProperties(playerId, "file");

    public static string PlayPauseParams(int playerId, bool play) => Write(json =>
    {
        json.WriteNumber("playerid", playerId);
        json.WriteBoolean("play", play);
    });

    public static string SeekParams(int playerId, TimeSpan at) => Write(json =>
    {
        json.WriteNumber("playerid", playerId);
        json.WriteStartObject("value");
        WriteTime(json, "time", at);
        json.WriteEndObject();
    });

    /// <summary>The id of the player that shows a video, from the answer to <see cref="ActivePlayers"/>. Null when none does.</summary>
    public static int? VideoPlayer(JsonElement players)
    {
        if (players.ValueKind != JsonValueKind.Array) return null;

        foreach (var player in players.EnumerateArray())
        {
            if (player.ValueKind == JsonValueKind.Object
                && player.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() == "video"
                && player.TryGetProperty("playerid", out var id) && id.TryGetInt32(out var playerId))
            {
                return playerId;
            }
        }

        return null;
    }

    /// <summary>A time Kodi wrote as hours, minutes, seconds and milliseconds under <paramref name="name"/>. Null when it is not there.</summary>
    public static TimeSpan? Time(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(name, out var time) || time.ValueKind != JsonValueKind.Object) return null;

        return Part(time, "hours") is { } hours && Part(time, "minutes") is { } minutes && Part(time, "seconds") is { } seconds
            ? new TimeSpan(0, hours, minutes, seconds, Part(time, "milliseconds") ?? 0)
            : null;
    }

    /// <summary>The <c>speed</c> of the answer to <see cref="Properties"/>: 0 is paused. Null when it is not there.</summary>
    public static int? Speed(JsonElement properties) => Part(properties, "speed");

    /// <summary>The path in the answer to <see cref="Item"/>. Null when Kodi named none.</summary>
    public static string? File(JsonElement answer) =>
        answer.ValueKind == JsonValueKind.Object
        && answer.TryGetProperty("item", out var item) && item.ValueKind == JsonValueKind.Object
        && item.TryGetProperty("file", out var file) && file.ValueKind == JsonValueKind.String
        && file.GetString() is { Length: > 0 } path
            ? path
            : null;

    /// <summary>Whether an <see cref="OnStop"/> notification says the file played to its end.</summary>
    public static bool StoppedAtEnd(JsonElement data) =>
        data.ValueKind == JsonValueKind.Object && data.TryGetProperty("end", out var end) && end.ValueKind == JsonValueKind.True;

    private static int? Part(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number
            : null;

    private static string WithProperties(int playerId, params string[] properties) => Write(json =>
    {
        json.WriteNumber("playerid", playerId);
        json.WriteStartArray("properties");
        foreach (var property in properties) json.WriteStringValue(property);
        json.WriteEndArray();
    });

    private static void WriteTime(Utf8JsonWriter json, string name, TimeSpan at)
    {
        json.WriteStartObject(name);
        json.WriteNumber("hours", (int)at.TotalHours);
        json.WriteNumber("minutes", at.Minutes);
        json.WriteNumber("seconds", at.Seconds);
        json.WriteNumber("milliseconds", at.Milliseconds);
        json.WriteEndObject();
    }

    private static string Write(Action<Utf8JsonWriter> writeMembers)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            json.WriteStartObject();
            writeMembers(json);
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}

/// <summary>
/// Cuts Kodi's stream into JSON objects. Kodi writes one after another with nothing between them, and an answer can
/// arrive in pieces or together with notifications.
/// </summary>
public sealed class JsonFramer
{
    private const int MaxObjectBytes = 1024 * 1024;

    private readonly ArrayBufferWriter<byte> _object = new();
    private int _depth;
    private bool _inString;
    private bool _escaped;

    /// <summary>Takes the next bytes of the stream and gives back the objects they complete, in order.</summary>
    public IReadOnlyList<byte[]> Push(ReadOnlySpan<byte> bytes)
    {
        var complete = new List<byte[]>();
        foreach (var b in bytes)
        {
            if (_depth == 0 && b != (byte)'{') continue; // between objects

            _object.GetSpan(1)[0] = b;
            _object.Advance(1);

            if (_inString)
            {
                if (_escaped) _escaped = false;
                else if (b == (byte)'\\') _escaped = true;
                else if (b == (byte)'"') _inString = false;
            }
            else if (b == (byte)'"')
            {
                _inString = true;
            }
            else if (b == (byte)'{')
            {
                _depth++;
            }
            else if (b == (byte)'}' && --_depth == 0)
            {
                complete.Add(_object.WrittenSpan.ToArray());
                _object.Clear();
            }

            // Nothing Kodi sends a session comes near this. Whatever does is dropped up to the next object.
            if (_object.WrittenCount > MaxObjectBytes)
            {
                _object.Clear();
                (_depth, _inString, _escaped) = (0, false, false);
            }
        }

        return complete;
    }
}
