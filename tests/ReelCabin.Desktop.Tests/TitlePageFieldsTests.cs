using Avalonia.Headless.XUnit;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Players;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Tests;

/// <summary>The "Title page" part of Settings.</summary>
public sealed class TitlePageFieldsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("reelcabin-title-page-").FullName;
    private readonly ActivityHub _hub = new();

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private SettingsStore Store => new(Path.Combine(_dir, "settings.json"));

    private SettingsViewModel Create() => new(
        Store, new PlayerDetector(_ => false, () => [], _hub), _hub, () => Task.FromResult<string?>(null), _ => { });

    private static TitlePageField Field(TitlePageFieldsViewModel page, TitleFields field) =>
        page.Groups.SelectMany(g => g.Fields).Single(f => f.Field == field);

    [AvaloniaFact]
    public void ASwitch_IsSaved_ForItsOwnKind()
    {
        Store.Save(new AppSettings { TmdbKey = "a" });
        var vm = Create();
        Assert.False(vm.TitlePage.IsModified);
        Assert.True(Field(vm.TitlePage, TitleFields.Genres).IsOn);

        Field(vm.TitlePage, TitleFields.Genres).IsOn = false;
        vm.TitlePage.PickKindCommand.Execute(true);
        Field(vm.TitlePage, TitleFields.Status).IsOn = true;

        var saved = Store.Load().TitlePage;
        Assert.Equal(FieldCatalog.OnPage(TitleKind.Movie) & ~TitleFields.Genres, saved.Movies);
        Assert.Equal(FieldCatalog.OnPage(TitleKind.Show) | TitleFields.Status, saved.Shows);
        Assert.True(vm.TitlePage.IsModified);
        Assert.True(vm.CanResetToDefaults);
    }

    [AvaloniaFact]
    public void TheDefaultsPickedAgain_AreKeptAsDefaults()
    {
        var vm = Create();
        Field(vm.TitlePage, TitleFields.Genres).IsOn = false;
        Field(vm.TitlePage, TitleFields.Genres).IsOn = true;

        Assert.Null(Store.Load().TitlePage.Movies);
        Assert.False(vm.TitlePage.IsModified);
    }

    [AvaloniaTheory]
    [InlineData("a", null, "Needs an OMDb key", TitleFields.Awards)]
    [InlineData(null, "b", "Needs a TMDB key", TitleFields.Keywords)]
    [InlineData(null, null, "Needs a TMDB or OMDb key", TitleFields.Genres)]
    public void AFieldNoSourceGives_IsGreyed_UnderTheKeyItNeeds(string? tmdb, string? omdb, string needs, TitleFields field)
    {
        Store.Save(new AppSettings { TmdbKey = tmdb, OmdbKey = omdb });

        var group = Create().TitlePage.Groups.Single(g => g.Needs == needs);

        Assert.Contains(group.Fields, f => f.Field == field);
        Assert.All(group.Fields, f => Assert.False(f.CanShow));
    }

    [AvaloniaFact]
    public void WithBothKeys_EverythingCanBeShown_AndAMovieHasNoStatus()
    {
        Store.Save(new AppSettings { TmdbKey = "a", OmdbKey = "b" });
        var page = Create().TitlePage;

        Assert.Null(Assert.Single(page.Groups).Needs);
        Assert.DoesNotContain(page.Groups[0].Fields, f => f.Field == TitleFields.Status);
        page.PickKindCommand.Execute(true);
        Assert.DoesNotContain(page.Groups[0].Fields, f => f.Field == TitleFields.Collection);
        Assert.Equal("Creators", Field(page, TitleFields.Director).Label);
    }

    // It shows what the owner's sources bring, and does not know which those are.
    [Fact]
    public void OnAViewersPc_NothingIsGreyed()
    {
        var page = new TitlePageFieldsViewModel((_, _, _) => { }, knowsSources: false);
        page.Show(new AppSettings());

        Assert.Null(Assert.Single(page.Groups).Needs);
    }

    [AvaloniaFact]
    public void AKeySavedOnThePage_FreesItsFields()
    {
        Store.Save(new AppSettings { TmdbKey = "a" });
        var vm = Create();
        Assert.False(Field(vm.TitlePage, TitleFields.Awards).CanShow);

        vm.OmdbKey = "abcd1234";
        vm.SaveOmdbKeyCommand.Execute(null);

        Assert.True(Field(vm.TitlePage, TitleFields.Awards).CanShow);
    }

    [AvaloniaFact]
    public void ResettingTheSettings_BringsTheFieldsBack()
    {
        var vm = Create();
        Field(vm.TitlePage, TitleFields.Cast).IsOn = false;

        vm.ResetToDefaultsCommand.Execute(null);

        Assert.True(Field(vm.TitlePage, TitleFields.Cast).IsOn);
        Assert.Null(Store.Load().TitlePage.Movies);
    }

    [AvaloniaFact]
    public void TheSection_IsFoundByAFieldsName()
    {
        var vm = Create();
        vm.FilterQuery = "keywords";

        Assert.True(vm.ShowTitlePageSection);
        Assert.False(vm.ShowRatingsSection);
    }
}
