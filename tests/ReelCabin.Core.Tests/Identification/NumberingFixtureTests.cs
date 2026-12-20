using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ReelCabin.Core.Identification;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Parsing;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Tests.Identification;

/// <summary>
/// The December 2026 library audit as regression cases: every file of six shows, with TMDB's seasons, season names and
/// episode groups as they were recorded, and the episodes each file holds, checked by hand. The files are matched the
/// way identification matches them (name, folders, length, the other files of the folder, the show's other orders)
/// and every one must land on its expected episodes. The report counts, by show, what the plain lookup (no folder
/// context, no other orders) got against what the full lookup gets.
/// </summary>
public class NumberingFixtureTests(ITestOutputHelper output)
{
    public static TheoryData<string> Shows => ["the-office", "bleach", "attack-on-titan", "futurama", "south-park", "spongebob"];

    [Theory]
    [MemberData(nameof(Shows))]
    public async Task EveryFile_LandsOnItsExpectedEpisodes(string show)
    {
        var fixture = Load(show);
        var report = await RunAsync(fixture);

        output.WriteLine(report.Summary);
        Assert.True(report.Wrong.Count == 0, $"{show}: {report.Wrong.Count} wrong\n{string.Join('\n', report.Wrong)}");
    }

    [Fact]
    public async Task Bleach_PartThreeFirstEpisode_IsSeasonTwoEpisode27()
    {
        var fixture = Load("bleach");
        var file = fixture.Files.Single(f => f.Path.Normalize(NormalizationForm.FormC).EndsWith("війна 3 - 01.mkv", StringComparison.Ordinal));

        Assert.Equal(["2x27"], await ResolveAsync(fixture, file, withContext: true));
    }

    [Fact]
    public async Task Bleach_WithoutTheShowsOtherOrders_StaysOnItsNumbers()
    {
        // The plain lookup keeps the file where its name puts it: nothing switches without the show's numbering.
        var fixture = Load("bleach");
        var file = fixture.Files.First(f => f.Path.EndsWith("S01E01 - 1080p.mkv", StringComparison.Ordinal));

        Assert.Equal(["1x1"], await ResolveAsync(fixture, file, withContext: false));
    }

    [Fact]
    public async Task Bleach_FolderYearAlone_DoesNotSwitchTheSeason()
    {
        // A year inside season 2's run is one clue. Without the season's name there is no second one.
        var fixture = Load("bleach");
        fixture = fixture with { Numbering = fixture.Numbering with { Seasons = [] } };
        var file = fixture.Files.First(f => f.Path.EndsWith("S01E01 - 1080p.mkv", StringComparison.Ordinal));

        Assert.Equal(["1x1"], await ResolveAsync(fixture, file, withContext: true));
    }

    [Fact]
    public async Task Office_FunRun_WithoutTheNextFile_KeepsTheWholeRange()
    {
        // Nothing confirms where the merged entry ends: the file keeps both numbers, as a real double would.
        var fixture = Load("the-office");
        var file = fixture.Files.Single(f => f.Path.Contains("S04E01E02.Fun Run", StringComparison.Ordinal));
        var alone = fixture with { Files = [file] };

        Assert.Equal(["4x1", "4x2"], await ResolveAsync(alone, file, withContext: true));
    }

    [Fact]
    public async Task Office_FunRun_LengthOfTheMergedEntry_EndsTheRange()
    {
        var fixture = Load("the-office");
        var file = fixture.Files.Single(f => f.Path.Contains("S04E01E02.Fun Run", StringComparison.Ordinal)) with { DurationS = 42 * 60 };
        var alone = fixture with { Files = [file] };

        Assert.Equal(["4x1"], await ResolveAsync(alone, file, withContext: true));
    }

    [Fact]
    public async Task AttackOnTitan_OverrunWithoutGroups_FindsNothing()
    {
        // E29 is past season 4's end. Without an order that lists more, it is not guessed to be a special.
        var fixture = Load("attack-on-titan");
        fixture = fixture with { Numbering = fixture.Numbering with { Orders = [] } };
        var file = fixture.Files.Single(f => f.Path.Contains("S04 Part 3 E29", StringComparison.Ordinal));

        Assert.Empty(await ResolveAsync(fixture, file, withContext: true));
    }

    [Fact]
    public async Task AttackOnTitan_OrdersThatDisagree_SendTheFileToReview()
    {
        var fixture = Load("attack-on-titan");
        var file = fixture.Files.Single(f => f.Path.Contains("S04 Part 3 E29", StringComparison.Ordinal));
        var rival = new EpisodeOrder("Rival", 6, [new EpisodeOrderPart("Season 4", 1,
            [.. Enumerable.Range(1, 28).Select(n => new EpisodeKey(4, n)), new EpisodeKey(0, 35)])]);
        fixture = fixture with { Numbering = fixture.Numbering with { Orders = [.. fixture.Numbering.Orders, rival] } };

        Assert.Null(await MatchAsync(fixture, file, withContext: true));
    }

    // ---- running ----

    private sealed record Report(string Summary, List<string> Wrong);

    private static async Task<Report> RunAsync(Fixture fixture)
    {
        int correct = 0, corrected = 0, newlyWrong = 0, skipped = 0, plainCorrect = 0;
        var wrong = new List<string>();
        foreach (var file in fixture.Files)
        {
            if (file.Expected is not { } expected)
            {
                skipped++;
                continue;
            }

            var got = await ResolveAsync(fixture, file, withContext: true);
            var plain = await ResolveAsync(fixture, file, withContext: false);
            var ok = got.SequenceEqual(expected);
            var wasOk = file.Stored == "show" && file.StoredEpisodes.SequenceEqual(expected);
            if (plain.SequenceEqual(expected)) plainCorrect++;
            if (ok) correct++;
            else wrong.Add($"  {Name(file)}: expected [{string.Join(' ', expected)}], got [{string.Join(' ', got)}]");
            if (ok && !wasOk) corrected++;
            if (!ok && wasOk) newlyWrong++;
        }

        var total = fixture.Files.Count;
        var summary = string.Create(CultureInfo.InvariantCulture,
            $"{fixture.Name}: {total} files, {skipped} skipped, plain lookup {plainCorrect} right, full lookup {correct} right, " +
            $"{corrected} corrected against the stored match, {newlyWrong} newly wrong, {wrong.Count} wrong");
        return new Report(summary, wrong);
    }

    private static async Task<IReadOnlyList<string>> ResolveAsync(Fixture fixture, FixtureFile file, bool withContext) =>
        (await MatchAsync(fixture, file, withContext))?.Episodes.OrderBy(e => e.Season).ThenBy(e => e.Number)
            .Select(e => $"{e.Season}x{e.Number}").ToList() ?? [];

    /// <summary>Episodes as "SxN", in TMDB order.</summary>
    private static List<string> Sorted(IEnumerable<string> keys) =>
        [.. keys.OrderBy(k => int.Parse(k[..k.IndexOf('x')], CultureInfo.InvariantCulture))
            .ThenBy(k => int.Parse(k[(k.IndexOf('x') + 1)..], CultureInfo.InvariantCulture))];

    private static async Task<EpisodeMatch?> MatchAsync(Fixture fixture, FixtureFile file, bool withContext)
    {
        var parsed = Parse(fixture, file);
        var seasons = fixture.Seasons.ToDictionary(s => s.Season);

        if (OvaSpecials.IsOva(parsed))
        {
            var rows = fixture.Files.Select((f, i) => Row(i + 1, fixture, f)).ToList();
            var own = rows[fixture.Files.IndexOf(file)];
            var groups = OvaSpecials.GroupsOf(rows.Where(r => r.Parsed.ShowFolder == parsed.ShowFolder), parsed.Title);
            return OvaSpecials.Assign(own.Id, groups, seasons[0]) is { } special ? new EpisodeMatch([special]) : null;
        }

        if (parsed.Kind == MediaKind.Movie) return EpisodeResolver.ResolveFilm(parsed, fixture.Name, seasons[0]);

        var context = withContext
            ? new EpisodeContext
            {
                Folders = EpisodeContext.FoldersOf(file.Path),
                DurationS = file.DurationS,
                Neighbors = () => [.. fixture.Files.Where(f => f != file && SameShowFolder(f)).Select(f => Parse(fixture, f))],
                ShowName = fixture.Name,
                ShowYear = fixture.Year,
                Numbering = () => Task.FromResult<ShowNumbering?>(fixture.Numbering),
            }
            : null;
        return await EpisodeResolver.ResolveAsync(
            parsed,
            n => Task.FromResult(seasons.GetValueOrDefault(n)),
            () => Task.FromResult<IReadOnlyList<int>>([.. seasons.Keys.Order()]),
            context);

        bool SameShowFolder(FixtureFile other) => Parse(fixture, other).ShowFolder == parsed.ShowFolder;
    }

    private static ParsedMedia Parse(Fixture fixture, FixtureFile file)
    {
        var folder = Folder(file.Path);
        var siblings = fixture.Files.Where(f => Folder(f.Path) == folder).Select(Name).ToList();
        return PathParser.Parse(file.Path, siblings);
    }

    private static MediaFileRow Row(int id, Fixture fixture, FixtureFile file) =>
        new(id, 1, file.Path, 0, DateTime.UnixEpoch, false, Parse(fixture, file), file.Status, file.DurationS);

    private static string Folder(string path) => path[..Math.Max(0, path.LastIndexOf('\\'))];

    private static string Name(FixtureFile file) => file.Path[(file.Path.LastIndexOf('\\') + 1)..];

    // ---- fixtures ----

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal sealed record Fixture(
        string Name, int Year, IReadOnlyList<SeasonDetails> Seasons, ShowNumbering Numbering, List<FixtureFile> Files);

    internal sealed record FixtureFile(
        string Path, double? DurationS, string Status, string? Stored, IReadOnlyList<string> StoredEpisodes, IReadOnlyList<string>? Expected);

    internal static Fixture Load(string show)
    {
        var path = System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures", "numbering", show + ".json");
        var raw = JsonSerializer.Deserialize<RawShow>(File.ReadAllText(path), Json)!;
        var seasons = raw.Seasons.Select(s => new SeasonDetails(s.Season, [.. s.Episodes.Select(e => new EpisodeDetails(
            s.Season,
            e[0].GetInt32(),
            e[1].GetString() ?? "",
            e[2].ValueKind == JsonValueKind.Number ? e[2].GetInt32() : null,
            e[3].ValueKind == JsonValueKind.String ? DateOnly.Parse(e[3].GetString()!, CultureInfo.InvariantCulture) : null))])
        {
            Name = s.Name,
        }).ToList();
        var numbering = new ShowNumbering(
            [.. raw.Numbering.Seasons.Select(s => new SeasonNames(s.Season, s.Names))],
            [.. raw.Numbering.Orders.Select(o => new EpisodeOrder(o.Name, o.Type,
                [.. o.Parts.Select(p => new EpisodeOrderPart(p.Name, p.Order, [.. p.Episodes.Select(e => new EpisodeKey(e[0], e[1]))]))]))]);
        var files = raw.Files
            .Select(f => new FixtureFile(f.Path, f.DurationS, f.Status, f.Stored, Sorted(f.StoredEpisodes), f.Expected is null ? null : Sorted(f.Expected)))
            .ToList();
        return new Fixture(raw.Name, raw.Year, seasons, numbering, files);
    }

    private sealed record RawShow(string Name, int Year, List<RawSeason> Seasons, RawNumbering Numbering, List<RawFile> Files);

    private sealed record RawSeason(int Season, string? Name, List<JsonElement[]> Episodes);

    private sealed record RawNumbering(List<RawNames> Seasons, List<RawOrder> Orders);

    private sealed record RawNames(int Season, List<string> Names);

    private sealed record RawOrder(string Name, int Type, List<RawPart> Parts);

    private sealed record RawPart(string Name, int Order, List<int[]> Episodes);

    private sealed record RawFile(
        string Path,
        double? DurationS,
        string Status,
        string? Source,
        string? Stored,
        List<string> StoredEpisodes,
        List<string>? Expected,
        [property: JsonPropertyName("why")] string? Why);
}
