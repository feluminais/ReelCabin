using System.Globalization;
using System.Text;

namespace ReelCabin.Core.Accounts;

/// <summary>
/// A name someone else wrote that lands on screen: an account, a device or a server. Control, format and line
/// characters go, since a direction override or a zero-width space could make it read as another name.
/// </summary>
public static class PlainName
{
    /// <summary>The name without those characters, trimmed; empty when nothing else was in it.</summary>
    public static string Strip(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return string.Concat(name.EnumerateRunes().Where(IsPlain)).Trim();
    }

    private static bool IsPlain(Rune rune) => Rune.GetUnicodeCategory(rune)
        is not (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);
}
