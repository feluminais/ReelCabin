using ReelCabin.Core.Metadata;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Tests;

public sealed class TitleFactsBlockTests
{
    private readonly List<BrowseTarget> _opened = [];
    private readonly TitleFactsBlock _block;

    public TitleFactsBlockTests() => _block = new TitleFactsBlock(_opened.Add);

    private static TitleFacts Facts(int actors, params string[] genres) =>
        new(genres, Enumerable.Range(1, actors).Select(i => new PersonRef(i, $"Actor {i}")).ToList(), []);

    private static List<CastMember> Cast(int count) =>
        Enumerable.Range(1, count).Select(i => new CastMember(i, $"Actor {i}", $"Role {i}")).ToList();

    [Fact]
    public void TheFirstBilledNames_ShowUntilTheWholeCastArrives()
    {
        _block.ShowFacts(949, TitleKind.Movie, Facts(5, "Crime", "Drama"));

        Assert.Equal(["Crime", "Drama"], _block.Genres.Select(g => g.Name));
        Assert.Equal([true, false], _block.Genres.Select(g => g.HasNext));
        Assert.Equal(5, _block.Cast.Count);
        Assert.All(_block.Cast, c => Assert.False(c.HasRole));
        Assert.False(_block.CanExpand);
    }

    [Fact]
    public void AShow_ShowsTheFirstEight_AndListsAllWhenExpanded()
    {
        _block.ShowFacts(1398, TitleKind.Show, Facts(3));
        _block.ShowCast(1398, TitleKind.Show, Cast(64));

        Assert.Equal(TitleFactsBlock.Shown, _block.Cast.Count);
        Assert.Equal("Role 1", _block.Cast[0].Role);
        Assert.True(_block.ShowToggle);
        Assert.True(_block.ShowsFirstNames);
        Assert.False(_block.ShowsFullCast);
        Assert.Empty(_block.FullCast);
        Assert.Equal("Show all 64", _block.ToggleText);

        _block.ToggleCommand.Execute(null);
        Assert.Equal(TitleFactsBlock.Shown, _block.Cast.Count);
        Assert.True(_block.ShowsFullCast);
        Assert.True(_block.ShowFilter);
        Assert.Equal(64, _block.FullCast.Count);
        Assert.Equal("Show less", _block.ToggleText);

        _block.ToggleCommand.Execute(null);
        Assert.False(_block.ShowsFullCast);
        Assert.Empty(_block.FullCast);
    }

    [Fact]
    public void AMovie_AlwaysShowsFullScrollableCast_WithNoToggle()
    {
        _block.ShowFacts(949, TitleKind.Movie, Facts(5));
        Assert.True(_block.ShowsFullCast);
        Assert.False(_block.ShowsFirstNames);
        Assert.False(_block.ShowToggle);
        Assert.False(_block.ShowFilter);
        Assert.False(_block.ShowCastHeader);
        Assert.Equal(5, _block.FullCast.Count);

        _block.ShowCast(949, TitleKind.Movie, Cast(64));
        Assert.True(_block.ShowsFullCast);
        Assert.False(_block.ShowsFirstNames);
        Assert.False(_block.ShowToggle);
        Assert.True(_block.ShowFilter);
        Assert.True(_block.ShowCastHeader);
        Assert.Equal(64, _block.FullCast.Count);

        _block.CastFilter = "Role 12";
        Assert.Equal(["Actor 12"], _block.FullCast.Select(c => c.Name));
    }

    [Fact]
    public void AShowsCast_LeadsWithTheMostEpisodes_KeepingBillingOrderOnATie()
    {
        Assert.False(_block.ShowEpisodes);
        _block.ShowFacts(1398, TitleKind.Show, Facts(0));
        _block.ShowCast(1398, TitleKind.Show,
        [
            new CastMember(1, "Guest", "Jockey", 1), new CastMember(2, "James Gandolfini", "Tony Soprano", 86),
            new CastMember(3, "Edie Falco", "Carmela Soprano", 86), new CastMember(4, "Robert Iler", "A.J. Soprano", 73),
        ]);

        Assert.Equal(["James Gandolfini", "Edie Falco", "Robert Iler", "Guest"], _block.Cast.Select(c => c.Name));
        Assert.All(_block.Cast, c => Assert.Null(c.EpisodesText));

        _block.ShowEpisodes = true;
        Assert.Equal("86 episodes", _block.Cast[0].EpisodesText);
        Assert.Equal("1 episode", _block.Cast[3].EpisodesText);
    }

    [Fact]
    public void HidingEpisodeCounts_ClearsEpisodesText_WhileKeepingOrder()
    {
        _block.ShowEpisodes = false;
        _block.ShowFacts(1398, TitleKind.Show, Facts(0));
        _block.ShowCast(1398, TitleKind.Show,
        [
            new CastMember(1, "Guest", "Jockey", 1),
            new CastMember(2, "James Gandolfini", "Tony Soprano", 86),
            .. Cast(10),
        ]);
        _block.ToggleCommand.Execute(null);

        Assert.Equal("James Gandolfini", _block.FullCast[0].Name);
        Assert.All(_block.FullCast, c =>
        {
            Assert.False(c.HasEpisodes);
            Assert.Null(c.EpisodesText);
        });

        _block.ShowEpisodes = true;
        Assert.True(_block.FullCast[0].HasEpisodes);
        Assert.Equal("86 episodes", _block.FullCast[0].EpisodesText);
    }

    [Fact]
    public void TheWholeCast_FiltersByActorOrRole_AndClearsWhenClosed()
    {
        _block.ShowFacts(1398, TitleKind.Show, Facts(0));
        _block.ShowCast(1398, TitleKind.Show,
        [
            .. Cast(10), new CastMember(20, "Isaach de Bankolé", "Father Obosi"), new CastMember(21, "Edie Falco", "Carmela Soprano"),
        ]);
        _block.ToggleCommand.Execute(null);

        _block.CastFilter = "bankole";
        Assert.Equal(["Isaach de Bankolé"], _block.FullCast.Select(c => c.Name));

        _block.CastFilter = "SOPRANO";
        Assert.Equal(["Edie Falco"], _block.FullCast.Select(c => c.Name));

        _block.CastFilter = "Nobody";
        Assert.Empty(_block.FullCast);
        Assert.True(_block.NoMatch);

        _block.ToggleCommand.Execute(null);
        Assert.Equal("", _block.CastFilter);
        Assert.False(_block.NoMatch);
        _block.ToggleCommand.Execute(null);
        Assert.Equal(12, _block.FullCast.Count);
    }

    [Fact]
    public void ShowAll_SwapsTheInlineNamesForTheBox_SoEachNameShowsOnce()
    {
        _block.ShowFacts(1398, TitleKind.Show, Facts(3));
        _block.ShowCast(1398, TitleKind.Show, Cast(20));
        Assert.True(_block.ShowsFirstNames);
        Assert.Empty(_block.FullCast);

        _block.ToggleCommand.Execute(null);
        Assert.False(_block.ShowsFirstNames);
        Assert.Equal(20, _block.FullCast.Count);

        _block.ToggleCommand.Execute(null);
        Assert.True(_block.ShowsFirstNames);
        Assert.Empty(_block.FullCast);
    }

    [Fact]
    public void ARefreshOfTheSameTitle_KeepsTheWholeCast_AndItsExpansion()
    {
        _block.ShowFacts(1398, TitleKind.Show, Facts(3));
        _block.ShowCast(1398, TitleKind.Show, Cast(20));
        _block.ToggleCommand.Execute(null);

        _block.ShowFacts(1398, TitleKind.Show, Facts(3));

        Assert.Equal(20, _block.FullCast.Count);
        Assert.True(_block.Expanded);
    }

    [Fact]
    public void AnotherTitle_DropsTheCastOfTheLast_AndALateAnswerForItIsIgnored()
    {
        _block.ShowFacts(949, TitleKind.Movie, Facts(3));
        _block.ShowCast(949, TitleKind.Movie, Cast(20));

        _block.ShowFacts(1399, TitleKind.Show, Facts(2));
        _block.ShowCast(949, TitleKind.Movie, Cast(30));

        Assert.Equal(2, _block.Cast.Count);
        Assert.False(_block.Expanded);
    }

    [Fact]
    public void NothingKnown_ShowsNothing()
    {
        _block.ShowFacts(949, TitleKind.Movie, null);

        Assert.False(_block.HasAny);
    }

    [Fact]
    public void Names_OpenTheirBrowsePage_WithTmdbsPersonIdOnly()
    {
        _block.ShowFacts(949, TitleKind.Movie, Facts(0, "Crime"));
        _block.ShowCast(949, TitleKind.Movie, [new CastMember(1158, "Al Pacino", "Vincent Hanna"), new CastMember(-77, "Omdb Name")]);

        _block.Genres[0].Open!.Execute(null);
        _block.Cast[0].Open!.Execute(null);
        _block.Cast[1].Open!.Execute(null);

        Assert.Equal(["Crime", "Al Pacino", "Omdb Name"], _opened.Select(t => t.Name));
        Assert.Equal([0, 1158, 0], _opened.Select(t => t.PersonId));
        Assert.True(_opened[1].Acting);
    }

    // ---- which fields the page shows --------------------------------------------------------------

    private static TitleDetails Details(string rating) => new(949, TitleKind.Movie, "Heat", 1995, null, "x", 7.9, null, 170, [],
        Facts: Facts(2, "Crime") with { AgeRating = rating }, Cast: Cast(3)) { Extras = new TitleExtras { Tagline = "A Los Angeles crime saga." } };

    [Fact]
    public void AFieldSwitchedOff_LeavesThePage_WithItsLabel()
    {
        _block.Fields = TitleFields.AgeRating;
        _block.ShowFacts(949, TitleKind.Movie, Facts(2, "Crime") with { AgeRating = "R" });
        _block.ShowDetails(949, TitleKind.Movie, Details("R"));

        Assert.False(_block.HasGenres);
        Assert.False(_block.HasCast);
        Assert.False(_block.HasTagline);
        Assert.Equal("Age rating", _block.Rows.Single().Label);
    }

    [Fact]
    public void ADescriptionFromWikipedia_OpensItsArticle_WhileTheDescriptionShows()
    {
        var opened = new List<(string, string)>();
        var block = new TitleFactsBlock(null, openSite: (site, url) => opened.Add((site, url))) { Fields = TitleFields.Description };
        block.ShowFacts(949, TitleKind.Movie, Facts(2));
        block.ShowDetails(949, TitleKind.Movie, Details("R"));
        Assert.False(block.HasArticle);

        var details = Details("R") with { OverviewUrl = "https://en.wikipedia.org/wiki/Heat_(1995_film)" };
        block.ShowDetails(949, TitleKind.Movie, details);
        block.OpenArticle!.Execute(null);
        Assert.Equal([("Wikipedia", "https://en.wikipedia.org/wiki/Heat_(1995_film)")], opened);

        block.Fields = TitleFields.AgeRating;
        block.ShowDetails(949, TitleKind.Movie, details);
        Assert.False(block.HasArticle);
    }

    [Fact]
    public void TheDetails_FillInWhatTheLibraryLeftOut_AndStayThroughARefresh()
    {
        _block.Fields = TitleFields.AgeRating | TitleFields.Tagline | TitleFields.Cast;
        _block.ShowFacts(949, TitleKind.Movie, Facts(2));
        Assert.False(_block.HasRows);

        _block.ShowDetails(949, TitleKind.Movie, Details("R"));
        _block.ShowFacts(949, TitleKind.Movie, Facts(2));
        Assert.Equal(["R"], _block.Rows.Single().Values.Select(v => v.Name));
        Assert.Equal("A Los Angeles crime saga.", _block.Tagline);
        Assert.Equal(3, _block.Cast.Count);

        _block.ShowFacts(550, TitleKind.Movie, Facts(2)); // another title
        Assert.False(_block.HasRows);
        Assert.False(_block.HasTagline);

        _block.ShowDetails(949, TitleKind.Movie, Details("R")); // the answer about the one that was left
        Assert.False(_block.HasRows);
    }
}
