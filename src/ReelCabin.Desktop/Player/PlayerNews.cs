namespace ReelCabin.Desktop.Player;

/// <summary>One line over the picture, for a moment.</summary>
public sealed record PlayerNews(string Text, FilmIcon? Icon = null)
{
    public static readonly TimeSpan AtAGlance = TimeSpan.FromSeconds(0.9);
    public static readonly TimeSpan ToRead = TimeSpan.FromSeconds(1.8);

    /// <summary>It shows while the controls show too, because no control says the same.</summary>
    public bool Always { get; init; }

    /// <summary>What a screen reader says, where the icon tells a part of it.</summary>
    public string Spoken { get; init; } = Text;

    /// <summary>It is about a wait, so something turns beside it.</summary>
    public bool Waits { get; init; }

    public TimeSpan Lasts { get; init; } = AtAGlance;
}
