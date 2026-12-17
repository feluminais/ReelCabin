using System.Text.Json;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;

namespace ReelCabin.Core.Tests.Settings;

public sealed class RatingVisibilityTests
{
    private static AppSettings BothKeys(RatingVisibility ratings, RatingSource first = RatingSource.Tmdb) =>
        new() { TmdbKey = "t", OmdbKey = "o", Ratings = ratings, RatingSource = first };

    [Fact]
    public void SettingsWrittenBeforeTheSwitches_ShowEverything()
    {
        var settings = JsonSerializer.Deserialize<AppSettings>("""{ "tmdbKey": "t" }""", JsonSerializerOptions.Web)!;

        Assert.Equal(RatingVisibility.All, settings.VisibleRatings);
        foreach (var place in Enum.GetValues<RatingPlace>())
        {
            Assert.True(settings.VisibleRatings.Allows(RatingSource.Tmdb, place));
            Assert.True(settings.VisibleRatings.Allows(RatingSource.Imdb, place));
        }
    }

    [Theory]
    [InlineData(RatingPlace.ContinueWatching)]
    [InlineData(RatingPlace.RecentlyAdded)]
    [InlineData(RatingPlace.Movies)]
    [InlineData(RatingPlace.Shows)]
    public void APlaceSwitchedOff_HidesThatPlaceAlone(RatingPlace off)
    {
        var visible = off switch
        {
            RatingPlace.ContinueWatching => new RatingVisibility { ContinueWatching = false },
            RatingPlace.RecentlyAdded => new RatingVisibility { RecentlyAdded = false },
            RatingPlace.Movies => new RatingVisibility { Movies = false },
            _ => new RatingVisibility { Shows = false },
        };

        foreach (var place in Enum.GetValues<RatingPlace>()) Assert.Equal(place != off, visible.Allows(RatingSource.Tmdb, place));
    }

    [Fact]
    public void ASourceSwitchedOff_HidesItEverywhere_AndNoRecordedSourceCountsAsTmdb()
    {
        var visible = BothKeys(new RatingVisibility { Tmdb = false }).VisibleRatings;

        Assert.False(visible.Allows(RatingSource.Tmdb));
        Assert.False(visible.Allows(null, RatingPlace.Movies));
        Assert.True(visible.Allows(RatingSource.Imdb, RatingPlace.Movies));
        Assert.True(visible.ShowsAnySource);
        Assert.False((visible with { Imdb = false }).ShowsAnySource);
    }

    [Theory]
    [InlineData("t", null)]
    [InlineData(null, "o")]
    [InlineData(null, null)]
    public void WithoutBothKeys_TheSourceSwitchesDoNotApply_AndThePlaceSwitchesDo(string? tmdb, string? omdb)
    {
        var settings = new AppSettings
        {
            TmdbKey = tmdb,
            OmdbKey = omdb,
            Ratings = new RatingVisibility { Tmdb = false, Imdb = false, Movies = false },
        };

        Assert.Equal(new RatingVisibility { Movies = false }, settings.VisibleRatings);
    }

    [Fact]
    public void ARatingWithNoSourceRecorded_StaysWithoutAnIcon()
    {
        var picks = RatingProjection.Of(7.5, from: null, tmdb: null, imdb: null);

        Assert.Equal([new RatingPick(7.5, RatingSource.Tmdb, HideIcon: true)], RatingVisibility.All.Shown(picks));
    }

    [Fact]
    public void AModelWithBothValues_ListsThemWithTheShownOneFirst()
    {
        Assert.Equal(
            [new RatingPick(8.3, RatingSource.Imdb), new RatingPick(7.9, RatingSource.Tmdb)],
            RatingProjection.Of(8.3, RatingSource.Imdb, tmdb: 7.9, imdb: 8.3));
        Assert.Empty(RatingProjection.Of(null, from: null, tmdb: null, imdb: null));
    }

    [Fact]
    public void CardsAndTheRestOfTheApp_HaveTheirOwnSourceSwitches()
    {
        var visible = BothKeys(new RatingVisibility { Imdb = false, CardImdb = true, CardTmdb = false }).VisibleRatings;

        Assert.False(visible.Allows(RatingSource.Imdb));
        Assert.True(visible.Allows(RatingSource.Tmdb));
        foreach (var place in Enum.GetValues<RatingPlace>().Where(p => p != RatingPlace.Elsewhere))
        {
            Assert.True(visible.Allows(RatingSource.Imdb, place));
            Assert.False(visible.Allows(RatingSource.Tmdb, place));
        }

        Assert.True(visible.ShowsAnySourceIn(RatingPlace.Cards));
        Assert.False((visible with { CardImdb = false }).ShowsAnySourceIn(RatingPlace.Cards));
    }

    [Fact]
    public void SettingsSavedBeforeCardsHadTheirOwnSwitches_HideASourceOnCardsToo()
    {
        var settings = JsonSerializer.Deserialize<AppSettings>(
            """{ "tmdbKey": "t", "omdbKey": "o", "ratings": { "tmdb": false, "showVoteCounts": true } }""", JsonSerializerOptions.Web)!;
        var visible = settings.VisibleRatings;

        Assert.False(visible.Allows(RatingSource.Tmdb, RatingPlace.Movies));
        Assert.False(visible.Allows(RatingSource.Tmdb, RatingPlace.Cards));
        Assert.True(visible.PagesShowVoteCounts);
    }

    [Fact]
    public void CardsAndPages_HaveTheirOwnIconAndVoteCountSwitches()
    {
        var visible = new RatingVisibility { ImdbIcon = false, PageImdbIcon = true, PageTmdbIcon = false, ShowVoteCounts = true, PageVoteCounts = false };
        RatingPick[] picks = [new(8.3, RatingSource.Imdb) { Votes = 1200 }, new(7.9, RatingSource.Tmdb) { Votes = 300 }];

        var onCards = visible.Shown(picks, RatingPlace.Movies);
        var onPages = visible.Shown(picks);

        Assert.Equal([(true, 1200), (false, 300)], onCards.Select(r => (r.HideIcon, r.Votes)));
        Assert.Equal([(false, 0), (true, 0)], onPages.Select(r => (r.HideIcon, r.Votes)));
    }

    [Fact]
    public void SettingsSavedBeforePagesHadTheirOwnIconAndVoteCountSwitches_FollowTheCardsOnes()
    {
        var visible = new RatingVisibility { ImdbIcon = false, ShowVoteCounts = true };
        RatingPick[] picks = [new(8.3, RatingSource.Imdb) { Votes = 1200 }];

        Assert.Equal([(true, 1200)], visible.Shown(picks).Select(r => (r.HideIcon, r.Votes)));
    }

    [Fact]
    public void AnIconSwitchedOff_LeavesTheRatingWithoutItsSource()
    {
        var visible = new RatingVisibility { ImdbIcon = false };

        Assert.Null(visible.Icon(RatingSource.Imdb));
        Assert.Equal(RatingSource.Tmdb, visible.Icon(RatingSource.Tmdb));
        Assert.Null(visible.Icon(null));
        Assert.True(visible.Allows(RatingSource.Imdb));
    }

    [Theory]
    [InlineData("t", null, false, true)]
    [InlineData(null, "o", true, false)]
    [InlineData("t", "o", false, false)]
    [InlineData(null, null, false, false)]
    public void WithOneKey_OnlyThatSourcesIconCanBeOff(string? tmdb, string? omdb, bool tmdbIcon, bool imdbIcon)
    {
        var settings = new AppSettings
        {
            TmdbKey = tmdb,
            OmdbKey = omdb,
            Ratings = new RatingVisibility { TmdbIcon = false, ImdbIcon = false },
        };

        Assert.Equal((tmdbIcon, imdbIcon), (settings.VisibleRatings.TmdbIcon, settings.VisibleRatings.ImdbIcon));
    }

    [Fact]
    public void OnAViewersPc_BothIconSwitchesApply()
    {
        var settings = new AppSettings { Mode = AppMode.Server, TmdbKey = "t", Ratings = new RatingVisibility { ImdbIcon = false } };

        Assert.False(settings.VisibleRatings.ImdbIcon);
    }

    [Fact]
    public void OnAViewersPc_TheSourceSwitchesSavedEarlierDoNotApply()
    {
        var settings = BothKeys(new RatingVisibility { Tmdb = false, Shows = false }) with { Mode = AppMode.Server };

        Assert.Equal(new RatingVisibility { Shows = false }, settings.VisibleRatings);
    }

    [Theory]
    [InlineData(false, true, RatingSource.Tmdb, RatingSource.Imdb)]
    [InlineData(true, false, RatingSource.Imdb, RatingSource.Tmdb)]
    [InlineData(true, true, RatingSource.Imdb, RatingSource.Imdb)]
    [InlineData(false, false, RatingSource.Imdb, RatingSource.Imdb)]
    public void TheOnlySourceThatIsOn_Leads(bool tmdb, bool imdb, RatingSource chosen, RatingSource leads) =>
        Assert.Equal(leads, BothKeys(new RatingVisibility { Tmdb = tmdb, Imdb = imdb }, chosen).LeadRating);

    [Fact]
    public void CardsAndPages_EachLeadWithTheirOwnSources()
    {
        var split = BothKeys(new RatingVisibility { Tmdb = false, CardTmdb = true, CardImdb = false }, RatingSource.Imdb);
        Assert.Equal((RatingSource.Tmdb, RatingSource.Imdb), (split.LeadRating, split.PageLeadRating));

        // Both on the pages: the choice leads there, whatever the cards show.
        var cardsImdbOnly = BothKeys(new RatingVisibility { CardTmdb = false }, RatingSource.Tmdb);
        Assert.Equal((RatingSource.Imdb, RatingSource.Tmdb), (cardsImdbOnly.LeadRating, cardsImdbOnly.PageLeadRating));
    }
}
