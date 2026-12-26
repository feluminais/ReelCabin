namespace ReelCabin.Core.Credits;

/// <summary>
/// What one read of a video's index says about its credits. It is kept, so that deciding again with a new episode
/// beside it opens no file. Times are in seconds from the start.
/// </summary>
/// <param name="Named">Where a chapter named as the credits starts.</param>
/// <param name="Dropped">Where the last chapter starts, when the bit rate falls to that of text on black there.</param>
/// <param name="Quiet">Where the bit rate falls to that of text on black and stays there to the end.</param>
/// <param name="Chapters">Where the chapters near the end start.</param>
/// <param name="Pattern">The last minutes, to compare with other episodes. Null for a film.</param>
public sealed record CreditsMeasurement(
    double DurationS, double? Named, double? Dropped, double? Quiet, IReadOnlyList<double> Chapters, EndPattern? Pattern);
