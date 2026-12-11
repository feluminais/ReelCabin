using ReelCabin.Core.Library;

namespace ReelCabin.Core.Metadata;

/// <summary>How big a part a person had in a title.</summary>
public enum PartSize { Unknown, Main, Secondary }

/// <summary>
/// Tells main characters from secondary ones by what TMDB's person credits say. In a movie the first
/// <see cref="MainBilling"/> names of the cast list are main. In a show it is whoever is in at least a third of the
/// episodes. Where the show's length isn't known, <see cref="ManyEpisodes"/> or more is main, up to
/// <see cref="FewEpisodes"/> is secondary, and between them the size is unknown: it may be a whole short series or a few
/// episodes of a long one. People who appear as themselves, as on a talk show, play no character.
/// </summary>
public static class PartSizes
{
    public const int MainBilling = 3;
    public const int ManyEpisodes = 10;
    public const int FewEpisodes = 2;

    private static readonly string[] Themselves = ["Self", "Himself", "Herself", "Themselves", "Themself"];

    public static PartSize Of(SearchCandidate credit)
    {
        ArgumentNullException.ThrowIfNull(credit);

        if (credit.Role is not { } role || PlaysThemselves(role)) return PartSize.Unknown;
        if (credit.Kind == TitleKind.Movie)
            return credit.Billing is { } place ? place < MainBilling ? PartSize.Main : PartSize.Secondary : PartSize.Unknown;

        return (credit.Episodes, credit.ShowEpisodes) switch
        {
            (null or <= 0, _) => PartSize.Unknown,
            ({ } count, > 0 and var all) => count * 3 >= all ? PartSize.Main : PartSize.Secondary,
            ( >= ManyEpisodes, _) => PartSize.Main,
            ( <= FewEpisodes, _) => PartSize.Secondary,
            _ => PartSize.Unknown,
        };
    }

    // "Self", "Self - Guest", "Himself (voice)".
    private static bool PlaysThemselves(string role) =>
        Themselves.Contains(role.Split([' ', '-', '(', ',', '/'], 2)[0], StringComparer.OrdinalIgnoreCase);
}
