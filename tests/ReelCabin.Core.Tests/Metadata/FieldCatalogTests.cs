using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;

namespace ReelCabin.Core.Tests.Metadata;

public sealed class FieldCatalogTests
{
    [Fact]
    public void EveryField_IsInTheCatalogOnce_WithASource()
    {
        Assert.Equal(Enum.GetValues<TitleFields>().Where(f => f != TitleFields.None).Order(), FieldCatalog.All.Select(f => f.Field).Order());
        Assert.All(FieldCatalog.All, f => Assert.NotEqual(TitleSource.None, f.Movie | f.Show));
    }

    [Fact]
    public void ATitlePage_StartsWithTheFieldsPeopleLookFor()
    {
        const TitleFields expected = TitleFields.Description | TitleFields.Genres | TitleFields.Runtime | TitleFields.Director
            | TitleFields.Writers | TitleFields.Producers | TitleFields.Cast | TitleFields.AgeRating | TitleFields.Countries | TitleFields.Studios;

        Assert.Equal(expected, FieldCatalog.OnPage(TitleKind.Movie));
        Assert.Equal(expected, FieldCatalog.OnPage(TitleKind.Show));
    }

    [Fact]
    public void AMovieHasNoStatus_AndAShowNoCollection()
    {
        Assert.Equal(TitleFields.None, FieldCatalog.Filters(TitleKind.Movie) & TitleFields.Status);
        Assert.Equal(TitleFields.None, FieldCatalog.Filters(TitleKind.Show) & TitleFields.Collection);
    }

    [Fact]
    public void OnlyOmdb_GivesCriticScoresAndAwards() => Assert.Equal(
        TitleFields.CriticScores | TitleFields.Awards,
        FieldCatalog.GivenBy(TitleSource.Omdb, TitleKind.Movie) & ~FieldCatalog.GivenBy(TitleSource.Tmdb, TitleKind.Movie));

    // Settings would offer a switch that shows nothing.
    [Fact]
    public void Omdb_GivesNoStudios() => Assert.False(FieldCatalog.GivenBy(TitleSource.Omdb, TitleKind.Movie).HasFlag(TitleFields.Studios));

    // Nothing OMDb alone has is on until someone switches it on, so a TMDB title costs no OMDb request.
    [Theory]
    [InlineData(TitleKind.Movie)]
    [InlineData(TitleKind.Show)]
    public void WhatIsWantedFromTheStart_ComesFromTmdb(TitleKind kind) => Assert.Equal(
        TitleFields.None, new AppSettings().WantedFields(kind) & ~FieldCatalog.GivenBy(TitleSource.Tmdb, kind));

    [Fact]
    public void AChosenSet_IsForItsOwnKind()
    {
        var settings = new AppSettings { TitlePage = new TitlePageSettings { Movies = TitleFields.Awards } };

        Assert.Equal(TitleFields.Awards, settings.TitlePage.Shown(TitleKind.Movie));
        Assert.Equal(FieldCatalog.OnPage(TitleKind.Show), settings.TitlePage.Shown(TitleKind.Show));
        Assert.True(settings.WantedFields(TitleKind.Movie).HasFlag(TitleFields.Awards));
        Assert.True(settings.WantedFields(TitleKind.Movie).HasFlag(TitleFields.Keywords)); // a filter
    }

    [Theory]
    [InlineData("United States", "US")]
    [InlineData("USA", "US")]
    [InlineData("United Kingdom", "GB")]
    [InlineData("South Korea", "KR")]
    [InlineData("Czech Republic", "CZ")]
    [InlineData("Turkey", "TR")]
    [InlineData("Hong Kong", "HK")]
    [InlineData("Soviet Union", "SU")]
    [InlineData("Germany", "DE")]
    [InlineData("Atlantis", null)]
    public void ACountry_IsFoundByItsName(string name, string? code) => Assert.Equal(code, Countries.Code(name));

    [Theory]
    [InlineData("US", "United States")]
    [InlineData("HK", "Hong Kong")]
    [InlineData("SU", "Soviet Union")]
    [InlineData("ZZ9", "ZZ9")]
    public void ACountryCode_HasAnEnglishName(string code, string name) => Assert.Equal(name, Countries.Name(code));
}
