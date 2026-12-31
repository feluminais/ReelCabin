using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Tests;

public sealed class SourceAddsTests
{
    private const string TmdbOnly =
        "TMDB ratings, full cast, episode pictures, online filters, tagline, producers, status, studios, networks, movie series, keywords, trailer";

    private static AppSettings With(bool tmdb = false, bool omdb = false, bool pack = false, bool wikidata = false) =>
        new() { TmdbKey = tmdb ? "t" : null, OmdbKey = omdb ? "o" : null, ImdbData = pack, Wikidata = wikidata };

    [Fact]
    public void WithNoKey_EachSaysWhatItWouldBring()
    {
        Assert.Equal($"Would add titles, posters, episodes, {TmdbOnly}", SourceAdds.Line(TitleSource.Tmdb, With()));
        Assert.Equal("Would add titles, posters, episodes, IMDb ratings, Rotten Tomatoes and Metacritic, awards", SourceAdds.Line(TitleSource.Omdb, With()));
    }

    [Fact]
    public void WithOneKey_TheOtherSaysOnlyWhatIsMissing()
    {
        Assert.Equal($"Adds titles, posters, episodes, {TmdbOnly}", SourceAdds.Line(TitleSource.Tmdb, With(tmdb: true)));
        Assert.Equal("Would add IMDb ratings, Rotten Tomatoes and Metacritic, awards", SourceAdds.Line(TitleSource.Omdb, With(tmdb: true)));
        Assert.Equal($"Would add {TmdbOnly}", SourceAdds.Line(TitleSource.Tmdb, With(omdb: true)));
    }

    [Fact]
    public void WithBothKeys_NeitherClaimsWhatBothGive()
    {
        Assert.Equal($"Adds {TmdbOnly}", SourceAdds.Line(TitleSource.Tmdb, With(tmdb: true, omdb: true)));
        Assert.Equal("Adds IMDb ratings, Rotten Tomatoes and Metacritic, awards", SourceAdds.Line(TitleSource.Omdb, With(tmdb: true, omdb: true)));
    }

    [Fact]
    public void WithoutAKey_WikidataBringsTitles_AndTheKeysTheRest()
    {
        Assert.Equal("Would add titles, cast, descriptions", SourceAdds.Line(TitleSource.Wikidata, With()));
        Assert.Equal("Adds titles, cast, descriptions", SourceAdds.Line(TitleSource.Wikidata, With(wikidata: true)));
        Assert.StartsWith("Would add posters, episodes, IMDb ratings", SourceAdds.Line(TitleSource.Omdb, With(wikidata: true)), StringComparison.Ordinal);
    }

    [Fact]
    public void WikidataHasNothingOfItsOwn_WithATmdbKey()
    {
        Assert.Null(SourceAdds.Line(TitleSource.Wikidata, With(tmdb: true)));
        Assert.Equal("Would add producers, studios, networks, movie series", SourceAdds.Line(TitleSource.Wikidata, With(omdb: true)));
    }

    [Fact]
    public void WithTheImdbPack_OmdbDoesNotClaimItsRatings() =>
        Assert.Equal("Adds Rotten Tomatoes and Metacritic, awards", SourceAdds.Line(TitleSource.Omdb, With(tmdb: true, omdb: true, pack: true)));
}
