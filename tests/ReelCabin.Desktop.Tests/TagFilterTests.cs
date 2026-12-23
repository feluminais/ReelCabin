using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Sizing;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Tests;

/// <summary>The filters under "More filters", and the page of a tag.</summary>
public sealed class TagFilterTests
{
    private readonly ActivityHub _hub = new();
    private readonly FakeLibrary _library = new();

    private static readonly TitleFacts Heist = new([], [], [])
    {
        Keywords = ["heist", "detective"], Studios = [new StudioRef("Regency", 508)], AgeRating = "R", Countries = ["US"],
    };

    private static readonly TitleFacts Family = new([], [], []) { Keywords = ["island"], AgeRating = "PG", Countries = ["US", "FR"] };

    private static FilterSubject Subject(TitleFacts? facts, TitleKind kind = TitleKind.Movie) => new("Name", kind, 2000, null, facts);

    private static TagFilter Tag(FilterBarViewModel filter, TitleFields field) => filter.MoreFilters.Single(t => t.Field == field);

    [Fact]
    public void OnlyTagsSomeTitleHas_AreOffered()
    {
        var filter = new FilterBarViewModel();
        filter.Offer(FilterOptions.From([Subject(null)]));
        Assert.False(filter.HasMore);

        filter.Offer(FilterOptions.From([Subject(Heist), Subject(Family)]));

        Assert.Equal(["Age rating", "Country", "Studio", "Keyword"], filter.MoreFilters.Select(t => t.Label));
        Assert.Equal(["Any", "PG", "R"], Tag(filter, TitleFields.AgeRating).Choices.Select(c => c.Label));
        Assert.Equal(["Any", "France", "United States"], Tag(filter, TitleFields.Countries).Choices.Select(c => c.Label));
        Assert.Equal(["detective", "heist", "island"], Tag(filter, TitleFields.Keywords).Names);
        Assert.False(filter.ShowsMore);
    }

    [Fact]
    public void AShowsStudio_IsANetwork()
    {
        var network = new TitleFacts([], [], []) { Studios = [new StudioRef("HBO", 49)] };

        Assert.Equal("Network", Assert.Single(FilterOptions.From([Subject(network, TitleKind.Show), Subject(null)]).Tags).Label);
        Assert.Equal("Studio or network", FilterOptions.From([Subject(network, TitleKind.Show), Subject(Heist)]).Tags.Single(t => t.Field == TitleFields.Studios).Label);
    }

    [AvaloniaFact]
    public async Task ATag_NarrowsTheGrid_CountsAsAFilter_AndClears()
    {
        _library.TitleCards.Add(FakeLibrary.Card(1, "Heat") with { Facts = Heist });
        _library.TitleCards.Add(FakeLibrary.Card(2, "Coco") with { Facts = Family });
        var grid = new TitleGridViewModel(TitleKind.Movie, _library, _hub, Posters.None(), new PageActions(_ => { }, _ => { }, _ => { }));
        await grid.RefreshAsync();
        var filter = grid.Filter;

        Tag(filter, TitleFields.Keywords).Text = "hei";
        Assert.Equal(2, grid.Items.Count);
        Tag(filter, TitleFields.Keywords).Text = "Heist";
        Assert.Equal(["Heat"], grid.Items.Select(i => i.Name));

        var rating = Tag(filter, TitleFields.AgeRating);
        rating.Selected = rating.Choices.Single(c => c.Label == "PG");
        Assert.Empty(grid.Items);
        Assert.Equal((2, "Filters (2)"), (filter.ActiveCount, filter.ButtonText));

        filter.ClearCommand.Execute(null);
        Assert.Equal(2, grid.Items.Count);
        Assert.Equal((0, "", "Any"), (filter.ActiveCount, Tag(filter, TitleFields.Keywords).Text, rating.Selected!.Label));
    }

    [Fact]
    public void WhatIsPicked_StaysPicked_WhenNoTitleHasItAnyMore()
    {
        var filter = new FilterBarViewModel();
        filter.Offer(FilterOptions.From([Subject(Heist)]));
        var changes = 0;
        filter.Changed += () => changes++;
        var rating = Tag(filter, TitleFields.AgeRating);
        rating.Selected = rating.Choices.Single(c => c.Label == "R");
        Tag(filter, TitleFields.Keywords).Text = "detec";

        filter.Offer(FilterOptions.From([Subject(Family)]));

        Assert.Equal(2, changes); // the two picks, and nothing for the new lists
        Assert.Equal([new TitleTag(TitleFields.AgeRating, "R")], filter.Current.Tags);
        Assert.Equal(["Any", "PG", "R"], rating.Choices.Select(c => c.Label));
        Assert.Equal("detec", Tag(filter, TitleFields.Keywords).Text);
        Assert.DoesNotContain(filter.MoreFilters, t => t.Field == TitleFields.Studios);
    }

    [Fact]
    public void PicksPutOnAnotherPage_KeepTheirTags_AndShowThem()
    {
        var first = new FilterBarViewModel();
        first.Offer(FilterOptions.From([Subject(Heist)]));
        Tag(first, TitleFields.Keywords).Text = "heist";

        var second = new FilterBarViewModel { Picks = first.Picks };
        second.Offer(FilterOptions.From([Subject(Family)]));

        Assert.Equal([new TitleTag(TitleFields.Keywords, "heist")], second.Current.Tags);
        Assert.True(second.ShowsMore);
        Assert.Equal("Fewer filters", second.MoreText);
    }

    [AvaloniaTheory]
    [InlineData(100, 1200)]
    [InlineData(150, 3840)]
    public void TheMoreFilters_FitThePanel_InTheColumnOfTheOthers(int uiSize, double windowWidth)
    {
        var filter = new FilterBarViewModel(showType: true, showDownloaded: true, showSeen: true);
        filter.Offer(FilterOptions.From(
        [
            Subject(Heist with { Collection = "The Heat Collection", Writers = [new PersonRef(1, "Ann")] }),
            Subject(new TitleFacts([], [], []) { Status = "Ended", Studios = [new StudioRef("HBO", 49)] }, TitleKind.Show),
        ]));
        filter.ToggleMoreCommand.Execute(null);
        var bar = new FilterBar { DataContext = filter };
        var window = new Window { Width = 1800, Height = 1600, Content = bar };
        UiSizes.For(new AppSettings { UiSizePercent = uiSize }, windowWidth, animations: false).Apply(window.Resources, 1);
        window.Show();
        try
        {
            var button = bar.FindControl<Button>("FiltersButton")!;
            button.Flyout!.ShowAt(button);
            Ui.Flush();
            var panel = bar.FindControl<StackPanel>("Panel")!;
            panel.UpdateLayout();
            Frames.Save(TopLevel.GetTopLevel(panel)!, $"filters-{uiSize}");

            Assert.Empty(Overflow.In(panel));
            var rows = panel.GetVisualDescendants().OfType<TagFilters>().Single();
            var labels = rows.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Classes.Contains("label")).Select(t => t.Text);
            Assert.Equal(["Age rating", "Country", "Status", "Studio or network", "Writer", "Movie series", "Keyword"], labels);
            double Left(Visual c) => c.TranslatePoint(default, panel)!.Value.X;
            var boxes = panel.GetVisualDescendants().OfType<ComboBox>().Where(c => c.IsEffectivelyVisible && c.Name is null).ToList();
            Assert.Single(boxes.Select(c => Math.Round(Left(c))).Distinct());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ATagsPage_ListsItsTitles_WithoutAskingOnline()
    {
        _library.TitleCards.Add(FakeLibrary.Card(1, "Heat") with { Facts = Heist });
        _library.TitleCards.Add(FakeLibrary.Card(2, "Coco") with { Facts = Family });
        var titles = new Titles(_library, _hub);
        var page = new BrowseViewModel(
            BrowseTarget.Of(new Facet(FacetKind.Keyword, "heist", 1)), titles.Services(), null, _ => { }, (_, _) => { }, () => { });

        await page.RefreshAsync();
        await page.DiscoveryTask;

        Assert.Equal(["Heat"], page.Items.Select(i => i.Name));
        Assert.Null(page.Note);
    }
}
