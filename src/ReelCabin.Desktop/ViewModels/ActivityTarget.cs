using System.Globalization;
using ReelCabin.Core.Activity;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>
/// Where a link on an Activity entry leads. An <see cref="ActivityLink"/> carries it as <see cref="Text"/>. The panel
/// reads it back with <see cref="Parse"/> and the shell opens it.
/// </summary>
public abstract record ActivityTarget
{
    private const string TitlePrefix = "title:";
    private const string ShowPrefix = "show:";
    private const string GuidePrefix = "guide:";
    private const string ArchiveText = "archive";

    /// <summary>A page in the browser.</summary>
    public sealed record Web(string Url) : ActivityTarget;

    /// <summary>The page of a title in the library, by its library id.</summary>
    public sealed record LibraryTitle(int TitleId) : ActivityTarget;

    /// <summary>The page of a show that is not in the library, by its TMDB id (below zero for one found through OMDb).</summary>
    public sealed record OnlineShow(int TmdbId) : ActivityTarget;

    public sealed record Guide(GuidePage Page) : ActivityTarget;

    /// <summary>The Archive page.</summary>
    public sealed record Archive : ActivityTarget;

    public string Text => this switch
    {
        Web web => web.Url,
        LibraryTitle title => TitlePrefix + title.TitleId.ToString(CultureInfo.InvariantCulture),
        OnlineShow show => ShowPrefix + show.TmdbId.ToString(CultureInfo.InvariantCulture),
        Guide guide => GuidePrefix + guide.Page,
        Archive => ArchiveText,
        _ => throw new NotSupportedException(GetType().Name),
    };

    public ActivityLink Link(string label) => new(label, Text);

    /// <summary>Null for text that names no place this app knows.</summary>
    public static ActivityTarget? Parse(string text)
    {
        if (text.StartsWith("https://", StringComparison.Ordinal)) return new Web(text);
        if (Number(text, TitlePrefix) is { } title) return new LibraryTitle(title);
        if (Number(text, ShowPrefix) is { } show) return new OnlineShow(show);
        if (text == ArchiveText) return new Archive();

        return text.StartsWith(GuidePrefix, StringComparison.Ordinal)
               && Enum.TryParse<GuidePage>(text[GuidePrefix.Length..], out var page) && Enum.IsDefined(page)
            ? new Guide(page)
            : null;
    }

    private static int? Number(string text, string prefix) =>
        text.StartsWith(prefix, StringComparison.Ordinal)
        && int.TryParse(text.AsSpan(prefix.Length), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)
            ? number
            : null;
}
