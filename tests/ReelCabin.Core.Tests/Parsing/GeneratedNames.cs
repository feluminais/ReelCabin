using System.Globalization;
using System.Text;
using FsCheck;
using FsCheck.Fluent;

namespace ReelCabin.Core.Tests.Parsing;

/// <summary>How the words of a name are joined.</summary>
internal enum Layout { Spaces, Dots, Underscores, Dashes }

/// <summary>How the season and episode are written.</summary>
internal enum Marker
{
    /// <summary>S01E02, with a range as S01E02-E03, S01E02E03 or S01E02-03.</summary>
    Joined,

    /// <summary>s1e2, with a range as s1e2-e3.</summary>
    Lower,

    /// <summary>S01 E02 (or S01.E02 between dots). No range.</summary>
    Apart,

    /// <summary>1x02, with a range as 1x02-03 or 1x02-1x03.</summary>
    Cross,

    /// <summary>E02 at the very start of the name, which names no season.</summary>
    EpisodeOnly,
}

internal enum YearForm { Round, Square, Bare }

/// <summary>
/// An episode file name built from its parts, so the parts can be compared with what the parser reads back. Only names
/// the parser is meant to read are valid (<see cref="IsValid"/>): a title of words the parser has no other use for,
/// release tags it knows, and a year only after a title.
/// </summary>
internal sealed record EpisodeName(
    string[] Title,
    int? Year,
    YearForm YearForm,
    int Season,
    int Episode,
    int? LastEpisode,
    int RangeForm,
    Marker Marker,
    string[] EpisodeTitle,
    string[] Tags,
    string? Group,
    Layout Layout)
{
    // Words the parser takes for nothing but title text: no release tag, year, season or episode marker, in several
    // scripts, with number groups, apostrophes and hyphens.
    private static readonly string[] Words =
    [
        "The", "Dark", "Better", "Call", "Saul", "Halt", "and", "Catch", "Fire", "Office", "Grey's", "Spider-Man", "Brassic",
        "Frasier", "Over", "Garden", "Wall", "Lost", "Fargo", "Severance", "Mob", "Land", "Bear", "Night", "of", "Kings",
        "24", "100", "911", "3000", "9-1-1", "2", "7", "007", "42",
        "Назва", "Тест", "Щедрик", "Café", "Señor", "Ærø", "naïve", "Straße", "進撃の巨人", "Leela’s", "Ünder", "🎬",
    ];

    // Release tags the parser knows as noise. Those holding a space fit only a name laid out with spaces.
    private static readonly string[] KnownTags =
    [
        "1080p", "2160p", "720p", "480p", "4K", "WEB-DL", "WEBRip", "BluRay", "BDRip", "BDRemux", "HDTV", "x264", "x265",
        "HEVC", "AVC", "H.264", "H.265", "HDR", "HDR10+", "SDR", "AMZN", "NF", "DSNP", "ATVP", "UkrEng", "[Hurtom]",
        "[Ukr.Eng]", "1080p-DVT", "(1080p BluRay x265)", "Dolby Vision",
    ];

    private static readonly string[] Groups = ["SubsPlease", "Hurtom", "FanVoxUA", "Toloka", "Ukr.Eng", "1080p"];

    public static Arbitrary<EpisodeName> Arbitrary { get; } = Arb.From(Generate(), Shrink);

    public int? ExpectedSeason => Marker == Marker.EpisodeOnly ? null : Season;

    public int[] ExpectedEpisodes =>
        LastEpisode is { } last ? Enumerable.Range(Episode, last - Episode + 1).ToArray() : [Episode];

    public string ExpectedTitle => string.Join(' ', Title);

    public string[] ExpectedEpisodeTitles => EpisodeTitle.Length == 0 ? [] : [string.Join(' ', EpisodeTitle)];

    private string Between => Layout switch { Layout.Dots => ".", Layout.Underscores => "_", _ => " " };

    public bool IsValid =>
        Season is >= 0 and <= 99 && Episode is >= 0 and <= 999
        && (LastEpisode is not { } last || (last > Episode && last <= 999 && Marker is not (Marker.Apart or Marker.EpisodeOnly)))
        && (Year is null || Title.Length > 0)
        && (Marker != Marker.EpisodeOnly || (Title.Length == 0 && Year is null && Group is null))
        && (Layout is Layout.Spaces or Layout.Dashes || !Tags.Any(t => t.Contains(' ', StringComparison.Ordinal)));

    public string Render()
    {
        var w = Between;
        var gap = Layout == Layout.Dashes ? " - " : w;
        var head = string.Join(w, Title);
        if (Year is { } year)
        {
            var text = year.ToString(CultureInfo.InvariantCulture);
            head += w + YearForm switch { YearForm.Round => $"({text})", YearForm.Square => $"[{text}]", _ => text };
        }

        var parts = new[] { head, MarkerText(w), string.Join(w, EpisodeTitle), string.Join(w, Tags) }.Where(p => p.Length > 0);
        var name = string.Join(gap, parts);
        return Group is null ? name : $"[{Group}]{w}{name}";
    }

    public override string ToString()
    {
        var text = new StringBuilder(Render()).Append(" (").Append(Layout).Append(", ").Append(Marker);
        return text.Append(')').ToString();
    }

    private string MarkerText(string w)
    {
        var (s, e) = (Season, Episode);
        var range = LastEpisode;
        return Marker switch
        {
            Marker.Joined => $"S{s:00}E{e:00}" + (range is { } l ? (RangeForm % 3) switch { 0 => $"-E{l:00}", 1 => $"E{l:00}", _ => $"-{l:00}" } : ""),
            Marker.Lower => $"s{s}e{e}" + (range is { } l ? $"-e{l}" : ""),
            Marker.Apart => $"S{s:00}{w}E{e:00}",
            Marker.Cross => $"{s}x{e:00}" + (range is { } l ? (RangeForm % 2 == 0 ? $"-{l:00}" : $"-{s}x{l:00}") : ""),
            _ => $"E{e:00}",
        };
    }

    private static Gen<EpisodeName> Generate()
    {
        var words = Gen.Elements(Words);
        var title = Gen.Frequency((1, Gen.Constant(Array.Empty<string>())), (6, Gen.Choose(1, 5).SelectMany(n => words.ArrayOf(n))));
        var year = Gen.Frequency((2, Gen.Constant<int?>(null)), (1, Gen.Choose(1900, 2099).Select(y => (int?)y)));
        var episode = Gen.Frequency((4, Gen.Choose(1, 30)), (1, Gen.Choose(0, 999)));
        var lastOffset = Gen.Frequency((3, Gen.Constant<int?>(null)), (1, Gen.Choose(1, 4).Select(n => (int?)n)));
        var tags = Gen.Choose(0, 4).SelectMany(n => Gen.Elements(KnownTags).ArrayOf(n));
        var groups = Gen.Frequency((4, Gen.Constant<string?>(null)), (1, Gen.Elements(Groups).Select(g => (string?)g)));
        var episodeTitle = Gen.Choose(0, 4).SelectMany(n => words.ArrayOf(n));

        var parts =
            from t in title
            from y in year
            from yf in Gen.Elements(YearForm.Round, YearForm.Square, YearForm.Bare)
            from s in Gen.Frequency((4, Gen.Choose(1, 12)), (1, Gen.Choose(0, 99)))
            from e in episode
            from l in lastOffset
            from rf in Gen.Choose(0, 2)
            from m in Gen.Elements(Marker.Joined, Marker.Joined, Marker.Lower, Marker.Apart, Marker.Cross, Marker.EpisodeOnly)
            from et in episodeTitle
            from tg in tags
            from g in groups
            from lay in Gen.Elements(Layout.Spaces, Layout.Dots, Layout.Underscores, Layout.Dashes)
            select new EpisodeName(t, y, yf, s, e, l is { } n ? Math.Min(e + n, 999) : null, rf, m, et, tg, g, lay);

        // An invalid draw becomes the nearest valid name instead of being thrown away, so every draw is an episode name.
        return parts.Select(Repair);
    }

    private static EpisodeName Repair(EpisodeName name)
    {
        if (name.Marker == Marker.EpisodeOnly && name.Title.Length > 0) name = name with { Marker = Marker.Joined };
        if (name.Marker == Marker.EpisodeOnly) name = name with { Year = null, Group = null, LastEpisode = null };
        if (name.Marker == Marker.Apart) name = name with { LastEpisode = null };
        if (name.LastEpisode <= name.Episode) name = name with { LastEpisode = null };
        if (name.Title.Length == 0) name = name with { Year = null };
        if (name.Layout is Layout.Dots or Layout.Underscores)
            name = name with { Tags = [.. name.Tags.Where(t => !t.Contains(' ', StringComparison.Ordinal))] };
        return name;
    }

    private static IEnumerable<EpisodeName> Shrink(EpisodeName name)
    {
        IEnumerable<EpisodeName> Candidates()
        {
            yield return name with { Group = null };
            yield return name with { Tags = [] };
            for (var i = 0; i < name.Tags.Length; i++) yield return name with { Tags = [.. name.Tags.Where((_, at) => at != i)] };
            yield return name with { EpisodeTitle = [] };
            if (name.EpisodeTitle.Length > 1) yield return name with { EpisodeTitle = name.EpisodeTitle[..^1] };
            yield return name with { Year = null };
            yield return name with { LastEpisode = null };
            for (var i = 0; i < name.Title.Length; i++) yield return name with { Title = [.. name.Title.Where((_, at) => at != i)] };
            yield return name with { Layout = Layout.Spaces };
            yield return name with { Marker = Marker.Joined };
            yield return name with { YearForm = YearForm.Round };
            yield return name with { RangeForm = 0 };
            yield return name with { Season = 1 };
            yield return name with { Season = name.Season / 2 };
            var shift = name.LastEpisode - name.Episode;
            yield return name with { Episode = 1, LastEpisode = shift is { } d ? 1 + d : null };
            yield return name with { Episode = name.Episode / 2, LastEpisode = shift is { } h ? name.Episode / 2 + h : null };
        }

        return Candidates().Where(c => c.IsValid && c != name && c.Render() != name.Render()).Distinct();
    }
}

/// <summary>
/// Names of every shape, for the parser to read without throwing: any UTF-16 text (lone surrogates and control
/// characters included), soups of the tokens a release name is made of (number groups, years, resolutions, markers and
/// broken markers, brackets, ids, Unicode words, dots and underscores), episode names, and very long names.
/// </summary>
internal static class AnyName
{
    private static readonly string[] Tokens =
    [
        "S", "E", "x", "S01", "E02", "1x02", "S01E01", "s1e1", "S01E01-E03", "S01E01E02", "6x23-6x24", "8x15a", "E01",
        "S04 Part 2 E17", "OVA 1 E01", "OVA", "Season 2", "Series 1-6", "Seasons 1-3", "S02,E11", "01.", "Part",
        "1080p", "2160p", "720p", "4k", "8K", "WEB-DL", "x265", "H.264", "HDR10+", "2xUkr", "Ukr.Eng", "AMZN",
        "[", "]", "(", ")", "{", "}", "[Hurtom]", "(2019)", "[2020]", "(1080p)", "tmdbid-123", "[tmdbid-65567]",
        "tmdb=99999999999999999999", "imdbid-tt0106145", "{imdb-tt1}", "imdb-tt", "1999-2005", "2019–2021",
        "Назва", "進撃", "Café", "🎬", "’", "..", "__", "--", "–", " ", "\t", " ", "\0",
    ];

    private static readonly string[] Joints = ["", " ", ".", "_", "-", " - ", ",", "/", "\\"];

    public static Gen<string> Generate { get; } = Gen.Frequency(
        (3, Text(Gen.Choose(0, 64))),
        (3, Soup(Gen.Choose(0, 20))),
        (2, EpisodeName.Arbitrary.Generator.Select(n => n.Render())),
        (1, Soup(Gen.Choose(200, 800))));

    public static Arbitrary<string> Arbitrary { get; } = Arb.From(Generate, Shrink);

    public static IEnumerable<string> Shrink(string text)
    {
        if (text.Length == 0) yield break;

        yield return "";
        if (text.Length > 1)
        {
            yield return text[..(text.Length / 2)];
            yield return text[(text.Length / 2)..];
        }

        var step = Math.Max(1, text.Length / 16);
        for (var at = 0; at < text.Length; at += step) yield return text.Remove(at, Math.Min(step, text.Length - at));
    }

    private static Gen<string> Text(Gen<int> length)
    {
        var unit = Gen.Frequency(
            (6, Gen.Choose(32, 126).Select(c => (char)c)),
            (2, Gen.Choose(0, 0xFFFF).Select(c => (char)c)),
            (1, Gen.Elements(' ', '.', '_', '-', '[', ']', '(', ')')));
        return length.SelectMany(n => unit.ArrayOf(n)).Select(chars => new string(chars));
    }

    private static Gen<string> Soup(Gen<int> count)
    {
        var piece = Gen.Frequency(
            (4, Gen.Elements(Tokens)),
            (2, Gen.Choose(0, 99999).Select(n => n.ToString(CultureInfo.InvariantCulture))),
            (1, Gen.Choose(1880, 2120).Select(n => n.ToString(CultureInfo.InvariantCulture))));
        var joined = from p in piece from j in Gen.Elements(Joints) select p + j;
        return count.SelectMany(n => joined.ArrayOf(n)).Select(string.Concat);
    }
}
