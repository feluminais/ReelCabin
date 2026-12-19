using System.Globalization;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Metadata.Imdb;

namespace ReelCabin.Core.Tests.Metadata;

// Titles, numbers and scores from TMDB and IMDb's files of December 2026.
public sealed class ImdbSeriesMatchTests
{
    private static EpisodeDetails Tmdb(int season, int number, string name, string aired) =>
        new(season, number, name, 22, DateOnly.Parse(aired, CultureInfo.InvariantCulture));

    private static ImdbSeriesEpisode Imdb(int season, int episode, string? title, int year, double rating) =>
        new(season, episode, title, year, new ImdbRating(rating, 1000) { From = ImdbOrigin.File });

    private static SeasonDetails Rate(SeasonDetails season, params ImdbSeriesEpisode[] series) =>
        ImdbSeriesMatch.Apply(season, ImdbSeriesMatch.Place(season, series)!);

    [Fact]
    public void SpongeBobSegments_TakeTheHalfHourTheirTitleIsPartOf_WhereverIMDbNumbersIt()
    {
        var rated = Rate(new SeasonDetails(5,
            [
                Tmdb(5, 1, "Friend or Foe", "2007-04-13"),
                Tmdb(5, 2, "Spy Buddies", "2007-07-23"),
                Tmdb(5, 3, "Boat Smarts", "2007-07-23"),
                Tmdb(5, 13, "The Original Fry Cook", "2007-07-30"),
                Tmdb(5, 14, "Night Light", "2007-07-30"),
            ]),
            Imdb(5, 1, "Friend or Foe", 2007, 8.0),
            Imdb(5, 2, "The Original Fry Cook/Night Light", 2007, 7.1),
            Imdb(5, 3, "Rise and Shine/Waiting/Fungus Among Us", 2007, 6.2),
            Imdb(5, 8, "Spy Buddies/Boat Smarts", 2007, 6.9));

        Assert.Equal([8.0, 6.9, 6.9, 7.1, 7.1], rated.Episodes.Select(e => e.ImdbRating));
        Assert.Equal([1, 8, 8, 2, 2], rated.Episodes.Select(e => e.ImdbEpisode));
        Assert.All(rated.Episodes, e => Assert.Null(e.ImdbSeason));
    }

    [Fact]
    public void FuturamaSeason_IMDbFilesUnderAnotherSeason_IsRatedFromThere()
    {
        var rated = Rate(new SeasonDetails(6,
            [
                Tmdb(6, 1, "Rebirth", "2010-06-24"),
                Tmdb(6, 2, "In-A-Gadda-Da-Leela", "2010-06-24"),
                Tmdb(6, 3, "Attack of the Killer App", "2010-07-01"),
            ]),
            Imdb(6, 1, "Bender's Big Score: Part 1", 2008, 7.8),
            Imdb(6, 2, "Bender's Big Score: Part 2", 2008, 7.9),
            Imdb(7, 1, "Rebirth", 2010, 7.8),
            Imdb(7, 2, "In-A-Gadda-Da-Leela", 2010, 7.1),
            Imdb(7, 3, "Attack of the Killer App", 2010, 7.6));

        Assert.Equal([7.8, 7.1, 7.6], rated.Episodes.Select(e => e.ImdbRating));
        Assert.All(rated.Episodes, e => Assert.Equal(7, e.ImdbSeason));
    }

    [Fact]
    public void AnEpisodeTmdbMergesFromTwo_IsLeftUnrated_AndTheNextOnesMoveOn()
    {
        var stale = Tmdb(6, 4, "Niagara", "2009-10-08") with { ImdbRating = 9.2, ImdbVotes = 10628, ImdbFrom = ImdbOrigin.File };
        var rated = Rate(new SeasonDetails(6,
            [Tmdb(6, 3, "The Promotion", "2009-10-01"), stale, Tmdb(6, 5, "Mafia", "2009-10-15"), Tmdb(6, 6, "The Lover", "2009-10-22")]),
            Imdb(6, 3, "The Promotion", 2009, 7.8),
            Imdb(6, 4, "Niagara: Part 1", 2009, 9.2),
            Imdb(6, 5, "Niagara: Part 2", 2009, 9.4),
            Imdb(6, 6, "Mafia", 2009, 7.5),
            Imdb(6, 7, "The Lover", 2009, 8.5));

        Assert.Equal([7.8, null, 7.5, 8.5], rated.Episodes.Select(e => e.ImdbRating));
        Assert.Equal(0, rated.Episodes[1].ImdbEpisode);
    }

    [Fact]
    public void BleachSingleSeason_FillsUntitledEpisodesBetweenNeighboursThatAgree()
    {
        // IMDb titles later episodes in romaji. Episode 18's neighbours sit in IMDb's season 1, so 18 does too. Episodes
        // 22 and 23 have no placed neighbour after them.
        var rated = Rate(new SeasonDetails(1,
            [
                Tmdb(1, 1, "The Day I Became a Shinigami", "2004-10-05"),
                Tmdb(1, 2, "A Shinigami's Work", "2004-10-12"),
                Tmdb(1, 18, "Back to Back, a Fight to the Death!", "2005-02-08"),
                Tmdb(1, 19, "Ichigo Becomes a Hollow!", "2005-02-15"),
                Tmdb(1, 20, "Ichimaru Gin's Shadow", "2005-02-22"),
                Tmdb(1, 21, "Enter! The World of the Shinigami", "2005-03-01"),
                Tmdb(1, 22, "The Man who Hates Shinigami", "2005-03-08"),
                Tmdb(1, 23, "Ganju Meets the Shinigami", "2005-03-15"),
            ]),
            Imdb(1, 1, "The Day I Became a Shinigami", 2004, 7.7),
            Imdb(1, 2, "A Shinigami's Work", 2004, 7.4),
            Imdb(1, 18, "Senaka awase no shitô", 2005, 7.9),
            Imdb(1, 19, "Ichigo Becomes a Hollow!", 2005, 8.1),
            Imdb(1, 20, "Ichimaru Gin no kage", 2005, 8.2),
            Imdb(2, 1, "Enter! The World of the Shinigami", 2005, 7.8),
            Imdb(2, 2, "Shinigami o nikumu otoko", 2005, 7.1),
            Imdb(2, 3, "Ganju no mita Shinigami", 2005, 8.4));

        Assert.Equal([7.7, 7.4, 7.9, 8.1, 8.2, 7.8, null, null], rated.Episodes.Select(e => e.ImdbRating));
        Assert.Equal([null, null, null, null, null, 2, null, null], rated.Episodes.Select(e => e.ImdbSeason));
    }

    [Fact]
    public void BleachEpisodesBetweenSeasons_AreFilledWhenTheyExactlyFillTheGap()
    {
        var tmdb = new SeasonDetails(1,
        [
            Tmdb(1, 19, "Ichigo Becomes a Hollow!", "2005-02-15"),
            Tmdb(1, 20, "Ichimaru Gin's Shadow", "2005-02-22"),
            Tmdb(1, 21, "Enter! The World of the Shinigami", "2005-03-01"),
            Tmdb(1, 22, "The Man who Hates Shinigami", "2005-03-08"),
            Tmdb(1, 23, "Ganju Meets the Shinigami", "2005-03-15"),
        ]);
        ImdbSeriesEpisode[] series =
        [
            Imdb(1, 19, "Ichigo Becomes a Hollow!", 2005, 8.1),
            Imdb(1, 20, "Ichimaru Gin no kage", 2005, 8.2),
            Imdb(2, 1, "Totsunyû! Shinigami no sekai", 2005, 7.8),
            Imdb(2, 2, "Shinigami o nikumu otoko", 2005, 7.1),
            Imdb(2, 3, "Ganju Meets the Shinigami", 2005, 8.4),
        ];

        Assert.Equal([8.1, 8.2, 7.8, 7.1, 8.4], Rate(tmdb, series).Episodes.Select(e => e.ImdbRating));

        // Across a whole IMDb season between the two.
        var wide = new SeasonDetails(1, [Tmdb(1, 20, "Ichigo Becomes a Hollow!", "2005-02-15"), Tmdb(1, 21, "A", "2005-02-22"),
            Tmdb(1, 22, "B", "2005-03-01"), Tmdb(1, 23, "C", "2005-03-08"), Tmdb(1, 24, "Ganju Meets the Shinigami", "2005-03-15")]);
        Assert.Equal([(1, 20), (1, 21), (2, 1), (3, 1), (3, 2)], Rate(wide,
            Imdb(1, 20, "Ichigo Becomes a Hollow!", 2005, 8.1), Imdb(1, 21, "x", 2005, 8.0), Imdb(2, 1, "y", 2005, 7.0),
            Imdb(3, 1, "z", 2005, 7.5), Imdb(3, 2, "Ganju Meets the Shinigami", 2005, 8.4)).Episodes.Select(e => (e.ImdbSeason ?? 1, e.ImdbEpisode ?? 0)));

        // One episode too many between them: no place is sure.
        Assert.Equal([8.1, null, null, null, 8.4], Rate(tmdb, [.. series.Where(e => e is not { Season: 2, Episode: 3 }),
            Imdb(2, 4, "Ganju Meets the Shinigami", 2005, 8.4)]).Episodes.Select(e => e.ImdbRating));
    }

    [Fact]
    public void OnePieceContinuousNumbers_FollowTheShiftEveryTitleAgreesOn()
    {
        var rated = Rate(new SeasonDetails(2,
            [Tmdb(2, 62, "The First Line of Defense? The Giant Whale Laboon Appears!", "2001-04-25"), Tmdb(2, 63, "Episode 63", "2001-05-02"),
                Tmdb(2, 64, "Reach the Grand Line! The Town of Welcome", "2001-05-09")]),
            Imdb(1, 62, "The First Line of Defense? The Giant Whale Laboon Appears!", 2001, 7.3),
            Imdb(1, 63, "A Promise Between Men! Luffy and the Whale Vow to Meet Again", 2001, 7.6),
            Imdb(1, 64, "Reach the Grand Line! The Town of Welcome", 2001, 7.2));

        Assert.Equal([7.3, 7.6, 7.2], rated.Episodes.Select(e => e.ImdbRating));
        Assert.All(rated.Episodes, e => Assert.Equal(1, e.ImdbSeason));
    }

    [Fact]
    public void OneMatchAtItsOwnNumber_KeepsTheOthersOnTheirNumbers()
    {
        // The Blacklist: IMDb adds each blacklister's number to the title. Hunter x Hunter: IMDb writes "×".
        var rated = Rate(new SeasonDetails(1, [Tmdb(1, 1, "Pilot", "2013-09-23"), Tmdb(1, 2, "The Freelancer", "2013-09-30"),
                Tmdb(1, 3, "A x Hard x Master?", "2013-10-07")]),
            Imdb(1, 1, "Pilot", 2013, 8.2), Imdb(1, 2, "The Freelancer (No. 145)", 2013, 7.9), Imdb(1, 3, "A × Hard × Master?", 2013, 8.0));

        Assert.Equal([8.2, 7.9, 8.0], rated.Episodes.Select(e => e.ImdbRating));
    }

    [Fact]
    public void ANameJoiningTwoIMDbEpisodes_TakesNeither()
    {
        var rated = Rate(new SeasonDetails(3, [Tmdb(3, 1, "Loved to Death / Carrion Death", "1991-05-01"), Tmdb(3, 2, "The Trap", "1991-05-08"),
                Tmdb(3, 3, "Abra Cadaver", "1991-05-15")]),
            Imdb(3, 1, "Loved to Death", 1991, 7.0), Imdb(3, 2, "Carrion Death", 1991, 7.6), Imdb(3, 3, "The Trap", 1991, 7.1),
            Imdb(3, 4, "Abra Cadaver", 1991, 7.4));

        Assert.Equal([null, 7.1, 7.4], rated.Episodes.Select(e => e.ImdbRating));
    }

    [Fact]
    public void ANameJoiningAHostAndAGuest_MatchesTheEpisodeWithBoth()
    {
        // Saturday Night Live: the host's other episode holds only one of the two names.
        var rated = Rate(new SeasonDetails(2, [Tmdb(2, 1, "Steve Martin / Paul Simon", "1977-10-08"), Tmdb(2, 2, "Lily Tomlin", "1977-10-15")]),
            Imdb(1, 9, "Steve Martin/Joan Baez", 1976, 7.0), Imdb(2, 2, "Steve Martin/Paul Simon", 1977, 7.8), Imdb(2, 3, "Lily Tomlin", 1977, 7.2));

        Assert.Equal([7.8, 7.2], rated.Episodes.Select(e => e.ImdbRating));
    }

    [Fact]
    public void NoTitleMatches_LeavesTheSeasonToNumbers()
    {
        var season = new SeasonDetails(1, [Tmdb(1, 1, "Your Pony's A C...", "2019-08-22")]);

        Assert.Null(ImdbSeriesMatch.Place(season, [Imdb(1, 1, "Episode #1.1", 2019, 7.9)]));
    }

    [Fact]
    public void ATitleIMDbGaveAnEpisodeYearsLater_IsNotAMatch()
    {
        // Last Week Tonight: "Border Wall" of 2016 and of 2020.
        var rated = Rate(new SeasonDetails(3, [Tmdb(3, 5, "Encryption", "2016-03-13"), Tmdb(3, 6, "Border Wall", "2016-03-20"),
                Tmdb(3, 7, "Congressional Fundraising", "2016-04-03")]),
            Imdb(3, 5, "Encryption", 2016, 8.4), Imdb(3, 6, "The Wall", 2016, 8.5), Imdb(3, 7, "Congressional Fundraising", 2016, 8.1),
            Imdb(7, 22, "Border Wall", 2020, 7.8));

        Assert.Equal([8.4, 8.5, 8.1], rated.Episodes.Select(e => e.ImdbRating));
    }

    [Fact]
    public void ATitleReusedInAnotherSeason_IsNotAMatchOnItsOwn()
    {
        // Hell's Kitchen: IMDb spells season 3's "Day Five", and season 2 has a "Day 5" of the year before.
        var rated = Rate(new SeasonDetails(3, [Tmdb(3, 4, "Day 4", "2007-06-25"), Tmdb(3, 5, "Day 5", "2007-07-02"), Tmdb(3, 6, "Day 6", "2007-07-09")]),
            Imdb(2, 5, "Day 5", 2006, 7.0), Imdb(3, 4, "Day 4", 2007, 7.4), Imdb(3, 5, "Day Five", 2007, 7.6), Imdb(3, 6, "Day 6", 2007, 7.5));

        Assert.Equal([7.4, 7.6, 7.5], rated.Episodes.Select(e => e.ImdbRating));
    }

    [Fact]
    public void AnEpisodeIMDbSplitsInParts_TakesNeitherPart()
    {
        var rated = Rate(new SeasonDetails(2, [Tmdb(2, 18, "The Mystery of Chopper Base", "2016-03-23"),
                Tmdb(2, 19, "Twilight of the Apprentice", "2016-03-30")]),
            Imdb(2, 17, "Legends of the Lasat", 2016, 8.0), Imdb(2, 20, "The Mystery of Chopper Base", 2016, 7.0),
            Imdb(2, 21, "Twilight of the Apprentice: Part 1", 2016, 9.3), Imdb(2, 22, "Twilight of the Apprentice: Part 2", 2016, 9.8));

        Assert.Equal([7.0, null], rated.Episodes.Select(e => e.ImdbRating));
    }

    [Fact]
    public void ASeasonWithNoTitleMatch_DropsScoresOfIMDbEpisodesYearsApart()
    {
        // Bleach: Thousand-Year Blood War is TMDB's season 2 of 2022, IMDb's season 2 aired in 2005.
        var season = new SeasonDetails(2, [Tmdb(2, 1, "The Blood Warfare", "2022-10-11")]);

        var rated = Rate(season, Imdb(2, 1, "Totsunyû! Shinigami no sekai", 2005, 7.8), Imdb(1, 1, "The Day I Became a Shinigami", 2004, 7.7));

        Assert.Null(Assert.Single(rated.Episodes).ImdbRating);
        Assert.Null(ImdbSeriesMatch.Place(season with { Episodes = [Tmdb(2, 1, "The Blood Warfare", "2005-10-11")] },
            [Imdb(2, 1, "Totsunyû! Shinigami no sekai", 2005, 7.8)]));
    }

    [Fact]
    public void ATitleShownInTwoYears_TakesTheOneOfItsAirYear()
    {
        var rated = Rate(new SeasonDetails(3, [Tmdb(3, 1, "Pilot", "2012-01-01")]),
            Imdb(1, 1, "Pilot", 2005, 7.0), Imdb(3, 1, "Pilot", 2012, 8.0));

        Assert.Equal(8.0, Assert.Single(rated.Episodes).ImdbRating);
    }
}
