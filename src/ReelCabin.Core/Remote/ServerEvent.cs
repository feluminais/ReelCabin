using System.Diagnostics;
using System.Text.Json;

namespace ReelCabin.Core.Remote;

/// <summary>Something the server said on the events connection.</summary>
/// <param name="Data">What it sent along, as one line of JSON. Empty for an event that only says something happened.</param>
public sealed record ServerEvent(string Name, string Data)
{
    /// <summary>What it sent along, or null when that is nothing, or nothing this version can read.</summary>
    internal T? Read<T>() where T : class
    {
        if (Data.Length == 0) return null;

        try
        {
            return JsonSerializer.Deserialize<T>(Data, ApiJson.Options);
        }
        catch (JsonException e)
        {
            Trace.TraceInformation($"The event {Name} couldn't be read: {e.GetType().Name}");
            return null;
        }
    }
}
