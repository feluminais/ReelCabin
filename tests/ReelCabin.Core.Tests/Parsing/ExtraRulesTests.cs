using ReelCabin.Core.Parsing;

namespace ReelCabin.Core.Tests.Parsing;

public class ExtraRulesTests
{
    private static string[] Found(params string[] paths) => [.. ExtraRules.Find(paths).Order(StringComparer.Ordinal)];

    [Theory]
    // In a folder for them, beside the film or the show.
    [InlineData(@"Heat (1995)\Extras\Deleted Scenes.mkv", @"Heat (1995)\Heat (1995).mkv")]
    [InlineData(@"Heat (1995)\Trailers\Heat.mkv", @"Heat (1995)\Heat (1995).mkv")]
    [InlineData(@"Heat (1995)\behind the scenes\Making of.mkv", @"Heat (1995)\Heat (1995).mkv")]
    [InlineData(@"Heat (1995)\Extras\Interviews\Michael Mann.mkv", @"Heat (1995)\Heat (1995).mkv")]
    [InlineData(@"Breaking Bad\Extras\Making of Season 1.mkv", @"Breaking Bad\Season 1\Breaking.Bad.S01E01.mkv")]
    [InlineData(@"Breaking Bad\Season 1\Featurettes\S01E01 - Pilot.mkv", @"Breaking Bad\Season 1\Breaking.Bad.S01E01.mkv")]
    [InlineData(@"Movies\Trailers\Heat.mkv", @"Movies\Heat (1995).mkv")]
    // By the end of the name, in the folder of the film.
    [InlineData(@"Heat (1995)\Heat (1995)-trailer.mkv", @"Heat (1995)\Heat (1995).mkv")]
    [InlineData(@"Heat (1995)\Heat.1995.Trailer.mkv", @"Heat (1995)\Heat.1995.mkv")]
    [InlineData(@"Heat (1995)\Heat_trailer.mp4", @"Heat (1995)\Heat.mkv")]
    [InlineData(@"Heat (1995)\The Heist-featurette.mkv", @"Heat (1995)\Heat (1995).mkv")]
    [InlineData(@"Heat (1995)\Diner-behindthescenes.mkv", @"Heat (1995)\Heat (1995).mkv")]
    [InlineData(@"Heat (1995)\Diner-deleted.mkv", @"Heat (1995)\Heat (1995).mkv")]
    [InlineData(@"Heat (1995)\Diner-deletedscene.mkv", @"Heat (1995)\Heat (1995).mkv")]
    [InlineData(@"Heat (1995)\Michael Mann-interview.mkv", @"Heat (1995)\Heat (1995).mkv")]
    [InlineData("Heat (1995)-trailer.mkv", "Heat (1995).mkv")]
    // Creditless openings and endings.
    [InlineData(@"Bleach\NC\Bleach NCOP1.mkv", @"Bleach\Bleach - 001.mkv")]
    [InlineData(@"Bleach\[Group] Bleach - NCED02a [1080p].mkv", @"Bleach\Bleach - 001.mkv")]
    [InlineData(@"Bleach\Bleach_NCOP_v2.mkv", @"Bleach\Bleach - 001.mkv")]
    public void Find_TellsAnExtraFromWhatItGoesWith(string extra, string video)
    {
        Assert.Equal([extra], Found(extra, video));
        Assert.True(ExtraRules.LooksLikeExtra(extra));
        Assert.False(ExtraRules.LooksLikeExtra(video));
    }

    [Theory]
    // The show "Extras", beside loose films too.
    [InlineData(@"TV\Extras\Season 1\Extras.S01E01.mkv", @"TV\Heat (1995).mkv")]
    [InlineData(@"TV\Extras\Extras.S01E01.mkv", @"TV\Heat (1995).mkv")]
    [InlineData(@"Extras\Extras.S01E01.mkv", "Heat (1995).mkv")]
    // A folder in the library folder itself may be a collection of its own.
    [InlineData(@"Interviews\Michael Mann.mkv", "Heat (1995).mkv")]
    // The film is not there, so these may be all there is.
    [InlineData(@"Heat (1995)\Extras\Deleted Scenes.mkv", @"Ronin (1998)\Ronin (1998).mkv")]
    [InlineData(@"Heat (1995)\Heat (1995)-trailer.mkv", @"Ronin (1998)\Ronin (1998).mkv")]
    // Folders that are often ones of films, and films whose names only hold the word.
    [InlineData(@"Pixar\Shorts\Bao (2018).mkv", @"Pixar\Up (2009).mkv")]
    [InlineData(@"Films\The Interview.mkv", @"Films\Heat (1995).mkv")]
    [InlineData(@"Films\Trailer Park Boys.mkv", @"Films\Heat (1995).mkv")]
    [InlineData(@"Films\Deleted.mkv", @"Films\Heat (1995).mkv")]
    [InlineData(@"Films\Concoped.mkv", @"Films\Heat (1995).mkv")]
    public void Find_LeavesEverythingElse(string path, string other) => Assert.Empty(Found(path, other));

    [Fact]
    public void Find_TwoExtrasDoNotVouchForEachOther() =>
        Assert.Empty(Found(@"Heat\Heat-trailer.mkv", @"Heat\Diner-deleted.mkv", @"Ronin\Extras\One.mkv", @"Ronin\Trailers\Two.mkv"));
}
