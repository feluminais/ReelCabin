namespace ReelCabin.Core.Credits;

/// <summary>What the players and the API ask.</summary>
public interface ICreditsLookup
{
    /// <summary>
    /// Where the closing credits of a file start, in seconds. It answers from the database and never opens the video.
    /// Null when that isn't known, or not surely enough: a time that is too early would give away an ending.
    /// </summary>
    double? StartOf(int fileId);
}
