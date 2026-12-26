namespace ReelCabin.Core.Credits;

/// <summary>How the start of the credits was found. Stored by name.</summary>
public enum CreditsMethod
{
    /// <summary>A chapter named as the credits.</summary>
    NamedChapter,

    /// <summary>The last chapter, and the bit rate falls there.</summary>
    LastChapter,

    /// <summary>The end is the same in several episodes.</summary>
    Repeat,

    /// <summary>The bit rate falls to that of text on black and stays there.</summary>
    Quiet,
}

/// <summary>Stored by name.</summary>
public enum CreditsConfidence
{
    /// <summary>One sign that nothing else backs up. Kept, and not given to a player.</summary>
    Low,

    High,
}

/// <param name="StartS">In seconds from the start of the video.</param>
public sealed record CreditsAnswer(double StartS, CreditsMethod Method, CreditsConfidence Confidence);
