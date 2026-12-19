using ReelCabin.Core.Metadata;

namespace ReelCabin.Core.Tests.Metadata;

public class NumberingHintsTests
{
    [Theory]
    [InlineData("second series", 2)]
    [InlineData("second series hepburn romazination", 2)]
    [InlineData("s02", 2)]
    [InlineData("Season 3", 3)]
    [InlineData("2nd season", 2)]
    [InlineData("first series", 1)]
    [InlineData("", null)]
    [InlineData("Romaji", null)]
    [InlineData(null, null)]
    public void SeasonOf_ReadsTheSeasonAnAliasTypeNames(string? type, int? season) =>
        Assert.Equal(season, NumberingHints.SeasonOf(type));
}
