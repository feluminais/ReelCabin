using ReelCabin.Core.Identification;
using ReelCabin.Core.Metadata;

namespace ReelCabin.Core.Tests.Identification;

public class OvaSpecialsTests
{
    private const double Half = 25 * 60;

    private static EpisodeDetails Special(int number, string name, int minutes, string aired) =>
        new(0, number, name, minutes, DateOnly.Parse(aired, System.Globalization.CultureInfo.InvariantCulture));

    private static SeasonDetails Specials(params EpisodeDetails[] episodes) => new(0, episodes);

    private static OvaSpecials.Group Folder(string name, int? year, params (int Id, string File, double? Seconds)[] files) =>
        new(name, year, [.. files.Select(f => new OvaSpecials.Member(f.Id, f.File, f.Seconds))]);

    private static readonly SeasonDetails Aot = Specials(
        Special(1, "Ilse's Notebook", 25, "2013-12-09"),
        Special(2, "The Sudden Visitor", 25, "2014-04-09"),
        Special(3, "Chibi Theater 1", 3, "2014-06-01"),
        Special(4, "Distress", 25, "2014-06-09"),
        Special(5, "No Regrets 1", 25, "2014-12-09"),
        Special(6, "No Regrets 2", 25, "2015-01-09"));

    [Fact]
    public void Folders_TakeTheSpecialsInAirOrder_ShortsLeftOut()
    {
        IReadOnlyList<OvaSpecials.Group> groups =
        [
            Folder(@"Show\OVA-2 2014", 2014, (4, "E02.mkv", Half), (3, "E01.mkv", Half)),
            Folder(@"Show\OVA-1 2013", 2013, (1, "E01.mkv", Half), (2, "E02.mkv", Half), (5, "E03.mkv", Half)),
        ];

        var names = new[] { 1, 2, 5, 3, 4 }.Select(id => OvaSpecials.Assign(id, groups, Aot)?.Name ?? "none").ToArray();

        Assert.Equal(["Ilse's Notebook", "The Sudden Visitor", "Distress", "No Regrets 1", "No Regrets 2"], names);
    }

    [Fact]
    public void FoldersAreOrderedByNumber_NotByText()
    {
        var specials = Specials(
            Special(1, "First", 25, "2014-01-01"), Special(2, "Second", 25, "2014-02-01"));
        IReadOnlyList<OvaSpecials.Group> groups =
        [
            Folder(@"Show\OVA-10 2014", 2014, (10, "E01.mkv", null)),
            Folder(@"Show\OVA-2 2014", 2014, (2, "E01.mkv", null)),
        ];

        Assert.Equal("First", OvaSpecials.Assign(2, groups, specials)?.Name);
        Assert.Equal("Second", OvaSpecials.Assign(10, groups, specials)?.Name);
    }

    [Fact]
    public void TwoRunsThatFit_AssignNothing()
    {
        // One folder of one file and two specials that both fit it: which one is it?
        IReadOnlyList<OvaSpecials.Group> groups = [Folder(@"Show\OVA-1 2014", 2014, (1, "E01.mkv", Half))];
        var specials = Specials(Special(1, "A", 25, "2014-01-01"), Special(2, "B", 25, "2014-03-01"));

        Assert.Null(OvaSpecials.Assign(1, groups, specials));
    }

    [Fact]
    public void FewerSpecialsThanFiles_AssignNothing()
    {
        IReadOnlyList<OvaSpecials.Group> groups =
            [Folder(@"Show\OVA-1 2014", 2014, (1, "E01.mkv", Half), (2, "E02.mkv", Half))];

        Assert.Null(OvaSpecials.Assign(1, groups, Specials(Special(1, "A", 25, "2014-01-01"))));
    }

    [Fact]
    public void ASpecialOfAnotherYear_DoesNotFit()
    {
        IReadOnlyList<OvaSpecials.Group> groups = [Folder(@"Show\OVA-1 2013", 2013, (1, "E01.mkv", Half))];

        Assert.Null(OvaSpecials.Assign(1, groups, Specials(Special(1, "Late", 25, "2017-01-01"))));
        Assert.Equal("Close", OvaSpecials.Assign(1, groups, Specials(Special(1, "Close", 25, "2014-01-01")))?.Name);
    }

    [Fact]
    public void ASpecialOfAnotherLength_DoesNotFit()
    {
        IReadOnlyList<OvaSpecials.Group> groups = [Folder(@"Show\OVA-1 2013", 2013, (1, "E01.mkv", Half))];

        Assert.Null(OvaSpecials.Assign(1, groups, Specials(Special(1, "Feature", 60, "2013-01-01"))));
    }

    [Fact]
    public void UnknownLengthsAndYears_FitAnything()
    {
        IReadOnlyList<OvaSpecials.Group> groups = [Folder(@"Show\OVA-1", null, (1, "E01.mkv", null))];
        var special = new EpisodeDetails(0, 1, "Only", null, new DateOnly(2001, 1, 1));

        Assert.Equal("Only", OvaSpecials.Assign(1, groups, Specials(special))?.Name);
    }

    [Fact]
    public void SpecialsWithoutAirDate_AreNotPlaced()
    {
        IReadOnlyList<OvaSpecials.Group> groups = [Folder(@"Show\OVA-1 2013", 2013, (1, "E01.mkv", Half))];

        Assert.Null(OvaSpecials.Assign(1, groups, Specials(new EpisodeDetails(0, 1, "Undated", 25, null))));
    }

    [Fact]
    public void AFileOutsideTheFolders_GetsNothing()
    {
        IReadOnlyList<OvaSpecials.Group> groups = [Folder(@"Show\OVA-1 2013", 2013, (1, "E01.mkv", Half))];

        Assert.Null(OvaSpecials.Assign(99, groups, Specials(Special(1, "A", 25, "2013-01-01"))));
    }
}
