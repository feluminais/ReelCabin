namespace ReelCabin.Core.Activity;

public enum ActivityLevel { Info, Warning, Error }

/// <summary>Something the reader of an entry can open.</summary>
/// <param name="Target">A web address, or a place in the app as the app's shell names it. The log only carries it.</param>
public sealed record ActivityLink(string Label, string Target);

/// <param name="Key">Names the condition the entry reports, when it can change or end. See <see cref="ActivityHub.Log"/>.</param>
public sealed record ActivityEntry(
    DateTime At, ActivityLevel Level, string Message, string? Hint, string? Key = null, IReadOnlyList<ActivityLink>? Links = null);
