using System.Globalization;
using System.Text;

namespace ReelCabin.Core.Party;

/// <summary>Chat text as the members of a room get to see it: plain, and on one line.</summary>
public static class PartyText
{
    /// <summary>The longest message, in UTF-16 units.</summary>
    public const int LongestMessage = 500;

    private const int ZeroWidthNonJoiner = 0x200C;
    private const int ZeroWidthJoiner = 0x200D;

    /// <summary>
    /// The text without the characters that show nothing themselves: control characters, and those that hide text or turn
    /// the direction of what follows, which could make one member's words read as another's. Line breaks and runs of spaces
    /// become one space. The joiners stay, as emoji and several scripts are written with them.
    /// </summary>
    public static string Clean(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var clean = new StringBuilder(text.Length);
        var gap = false;
        var shows = false;
        foreach (var rune in text.EnumerateRunes())
        {
            var joiner = rune.Value is ZeroWidthNonJoiner or ZeroWidthJoiner;
            if (Rune.IsWhiteSpace(rune))
            {
                gap = true;
                continue;
            }

            // Half of a character reads as the replacement character.
            if (rune == Rune.ReplacementChar || (!joiner && Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format))
                continue;

            if (gap && clean.Length > 0)
                clean.Append(' ');
            gap = false;
            shows |= !joiner;
            clean.Append(rune.ToString());
        }

        return shows ? clean.ToString() : "";
    }
}
