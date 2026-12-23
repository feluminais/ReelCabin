using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Tests;

public sealed class SourceAddsTests
{
    private const string TmdbOnly =
        "TMDB ratings, full cast, episode pictures, online filters, tagline, status, networks, movie series, keywords, trailer";

    private static AppSettings With(bool tmdb = false, bool omdb = false, bool pack = false) =>
        new() { TmdbKey = tmdb ? "t" : null, OmdbKey = omdb ? "o" : null, ImdbData = pack };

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
    public void WithTheImdbPack_OmdbDoesNotClaimItsRatings() =>
        Assert.Equal("Adds Rotten Tomatoes and Metacritic, awards", SourceAdds.Line(TitleSource.Omdb, With(tmdb: true, omdb: true, pack: true)));
}
