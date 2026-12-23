namespace ReelCabin.Core.Metadata;

/// <summary>Ids for people a source gives by name alone.</summary>
internal static class PersonIds
{
    /// <summary>A negative id made from the name, which keeps a person the same across titles and apart from TMDB's.</summary>
    public static int FromName(string name)
    {
        var hash = 2166136261u;
        foreach (var c in name.ToUpperInvariant())
        {
            hash ^= c;
            hash *= 16777619u;
        }

        return -(int)(hash & 0x3FFFFFFF) - 1;
    }
}
