using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using ReelCabin.Core.Parsing;
using ReelCabin.Core.Tests.Support;

namespace ReelCabin.Core.Tests.Parsing;

/// <summary>Rules of the file name parser, checked on generated names (see <see cref="AnyName"/> and <see cref="EpisodeName"/>).</summary>
[Properties(Replay = PropertySeed.Replay)]
public sealed class ParserProperties
{
    private static readonly string[] Extensions = ["mkv", "mp4", "avi", "srt", ""];

    // A library is whatever names people gave their files, and a name that throws would stop a scan.
    [Property(MaxTest = 1000)]
    public Property AnyName_ParsesWithoutThrowing() => Prop.ForAll(AnyName.Arbitrary, name =>
    {
        var parsed = ReleaseNameParser.Parse(name);
        Assert.NotNull(parsed.Title);
        Assert.NotNull(parsed.Episodes);
        Assert.NotNull(parsed.EpisodeTitles);
    });

    [Property(MaxTest = 300)]
    public Property AnyPath_WithAnySiblings_ParsesWithoutThrowing()
    {
        var segment = AnyName.Generate;
        var path =
            from folders in Gen.Choose(0, 3).SelectMany(n => segment.ArrayOf(n))
            from file in segment
            from extension in Gen.Elements(Extensions)
            from slash in Gen.Elements('\\', '/')
            select string.Join(slash, folders.Append(extension.Length == 0 ? file : $"{file}.{extension}"));
        var siblings =
            from n in Gen.Choose(0, 4)
            from names in segment.ArrayOf(n)
            from extension in Gen.Elements(Extensions)
            select names.Select(name => $"{name}.{extension}").ToArray();
        return Prop.ForAll(Arb.From(path, AnyName.Shrink), Arb.From(siblings), (relativePath, siblingNames) =>
        {
            var parsed = PathParser.Parse(relativePath, siblingNames);
            Assert.NotNull(parsed.Title);
            Assert.NotNull(parsed.Episodes);
        });
    }

    // Every generated name is an episode name: the share of episode-like inputs is all of them.
    [Property(MaxTest = 500)]
    public Property EpisodeName_ReadsBackItsParts() => Prop.ForAll(EpisodeName.Arbitrary, name =>
    {
        var text = name.Render();
        var parsed = ReleaseNameParser.Parse(text);

        Assert.Equal(name.ExpectedSeason, parsed.Season);
        Assert.Equal(name.ExpectedEpisodes, parsed.Episodes);
        Assert.Equal(name.ExpectedTitle, parsed.Title);
        Assert.Equal(name.Year, parsed.Year);
        Assert.Equal(name.ExpectedEpisodeTitles, parsed.EpisodeTitles);

        // As a file on its own the name is an episode, of season 1 when it names none.
        var media = PathParser.Parse(text + ".mkv", []);
        Assert.Equal(MediaKind.Episode, media.Kind);
        Assert.Equal(name.ExpectedSeason ?? 1, media.Season);
        Assert.Equal(name.ExpectedEpisodes, media.Episodes);
        Assert.Equal(name.ExpectedTitle, media.Title);
    });
}
