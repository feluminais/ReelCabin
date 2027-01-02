using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Party;
using ReelCabin.Core.Probing;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;

namespace ReelCabin.Server.Tests;

/// <summary>
/// The JSON of every type the API sends or takes, as files another client's tests can read: tests/fixtures/api/&lt;Type&gt;.json.
/// A record's file is one sample with every member Android reads filled in. An enum's file maps each name to what is sent for it.
/// With REELCABIN_WRITE_FIXTURES=1 the files are written instead of compared.
/// </summary>
public sealed class ApiFixturesTests
{
    private static readonly DateTime When = new(2026, 12, 2, 18, 30, 0, DateTimeKind.Utc);
    private static readonly DateTimeOffset WhenOffset = new(When);

    // The files whose every type is part of the API.
    private static readonly string[] ApiSources = ["src/ReelCabin.Core/Remote/*Api.cs", "src/ReelCabin.Core/Party/PartyModels.cs"];

    // What the routes send or take from outside those files: errors, progress, and the library and search replies.
    private static readonly Type[] OtherRoots =
    [
        typeof(ApiErrorBody), typeof(ProgressEntry), typeof(ContinueItem), typeof(TitleCard), typeof(TitleDetailsView),
        typeof(SearchResults), typeof(TitleDetails), typeof(SeasonDetails), typeof(PersonCredits), typeof(PersonDetails),
        typeof(CollectionView), typeof(WatchlistEntry), typeof(UpcomingEpisode),
    ];

    // Android's tests want a class for every file in the folder, so what only the desktop app reads is one folder further in.
    private static readonly HashSet<Type> DesktopOnly =
    [
        typeof(TitleExtras), typeof(StudioRef), typeof(CreditsRequest), typeof(CollectionFilterRequest), typeof(TitleFilter), typeof(TitleTag),
        typeof(TitleFields), typeof(VoteRange), typeof(RuntimeBand), typeof(WatchState),
    ];

    // Names Android has no use for, and reads as Unknown. The source of a title is never sent as Wikidata.
    private static readonly HashSet<Enum> NotInFixtures = [ApiService.Wikimedia, TitleSource.Wikidata];

    private static readonly CardState Card = new(true, true, true, false, true, false, true, true, true);

    private static readonly TitleFacts Facts = new(["Crime", "Drama"], [new PersonRef(1158, "Al Pacino")], [new PersonRef(10, "Michael Mann")], "en", 170);

    private static readonly SearchCandidate Candidate = new(
        949, TitleKind.Movie, "Heat", "Heat", 1995, 52.5, 8.3, "/heat.jpg", "A thief and a detective.", 7000, 8.3, 7.9, RatingSource.Imdb, Role: "Neil McCauley");

    private static readonly TitleFilter Filter = new(
        "heat", TitleKind.Movie, "Crime", "Al Pacino", "Michael Mann", 1990, 7, RuntimeBand.Over120, "en", true, WatchState.Started, 1991, 1999)
    {
        Tags = [new TitleTag(TitleFields.Keywords, "heist")],
        Votes = new VoteRange(100, 200_000, RatingSource.Imdb),
    };

    private static readonly CollectionLook Look = new() { Color = "#1E8C8C", Blur = 30 };

    private static readonly TitleCard Card1 = new(
        7, TitleKind.Movie, "Heat", 1995, null, "/heat.jpg", 8.3, false, false, false, When, Facts, true, 949, Card, RatingSource.Imdb, 7.9, 8.3);

    private static readonly PartyMessage ChatLine = new(9, 1_796_236_200_000, "Hi", 3, "Anna", 8);

    private static readonly MediaVideoTrack Video = new("H.264", 1920, 1080, 23.976, 3_000_000, "yuv420p");

    private static readonly MediaAudioTrack Audio = new(0, "en", "Commentary", "AC3", 6, "5.1(side)", 448_000, true, false, "Heat (1995).en.ac3");

    private static readonly MediaSubtitleTrack Subtitle = new(0, "uk", "Forced", "SRT", true, true, true, "Heat (1995).uk.srt");

    private static readonly QualityOffer Offer = new(2160, 18_400_000, [new QualityOption("1080p", 1080, 8_000_000), new QualityOption("720p", 720, 4_000_000)]);

    private static readonly QualitySubtitleFile Embedded = new("0.ass", "eng", "Signs", true, false);

    private static readonly object[] Samples =
    [
        // Core/Remote/*Api.cs
        new NextReply(12),
        new WatchedRequest(true, WhenOffset),
        new TitleWatchedRequest(true, [12, 13]),
        new FileReply(12, "Heat (1995).mkv", "Heat", "S01E02", 6120.5, new Progress(12, 600.25, 6120.5, false, When), false, 4_294_967_296, "100000000-8dd31d0f0c4a000",
            5710.25,
            Offer),
        new CreditsRequest(5710.25),
        new CollectionFilterRequest(Filter),
        Filter,
        Filter.Tags[0],
        Filter.Votes!,
        Offer,
        Offer.Choices[0],
        new OpenQualityRequest("720p", 600.25, 1),
        new OpenQualityReply("session-id", "quality/session-id/index.m3u8", [Embedded]),
        Embedded,
        new SmallerCopyRequest("720p"),
        new SmallerCopyReply("copy-id", SmallerCopyProgress.Ready, 100, 2_147_483_648, "Heat (1995) (720p).mkv"),
        new CreateCollectionRequest("Heists", [7, 9]),
        new RenameCollectionRequest("Heists", 4),
        new CollectionTitlesRequest([7, 9], 4),
        new CollectionOrderRequest([3, 1, 2]),
        new CollectionLookRequest("#1E8C8C"),
        new SavedPlaces(When, [new CollectionPlace(3, 2)]),
        new CollectionPlace(3, 2),
        new ExtraReply(0, ExtraKind.Subtitle, "Heat (1995).en.srt", 98_304),
        new MediaInfoReply("Heat (1995).mkv", 4_294_967_296, "Matroska (MKV)", 10_200.5, 3_500_000, [Video], [Audio], [Subtitle], true),
        Video,
        Audio,
        Subtitle,
        new PingReply(ApiVersion.Current),
        new RedeemRequest { Code = "invite-code", Password = "correct horse battery", DeviceName = "Pixel 8" },
        new SignInRequest { Name = "Anna", Password = "correct horse battery", DeviceName = "Pixel 8" },
        new ChangePasswordRequest { Current = "correct horse battery", Next = "a different long one" },
        new RenameAccountRequest { Name = "Anna" },
        new SessionReply { Token = "device-token", Name = "Anna" },
        new MeReply("Anna", "Owner", false),
        new PairRound1Request(new PairRound1("gx1", "gx2", ["v1", "r1"], ["v2", "r2"])),
        new PairRound1Reply("session-id", new PairRound1("gx3", "gx4", ["v3", "r3"], ["v4", "r4"])),
        new PairRound2Request("session-id", new PairRound2("a", ["v", "r"])),
        new PairRound2Reply(new PairRound2("b", ["v", "r"])),
        new PairConfirmRequest("session-id", "tag"),
        new PairConfirmReply { Tag = "tag", Invite = "invite-string" },
        new PairRound1("gx1", "gx2", ["v1", "r1"], ["v2", "r2"]),
        new PairRound2("a", ["v", "r"]),

        // Core/Party/PartyModels.cs
        new PartyMember(3, "Anna", MemberState.Playing, false, PlaybackRestricted: true),
        new PartyState(
            "room-id", 12, 7, "Heat", PartyControl.HostOnly, true, true, 600.25, 1_796_236_200_000, 5, "Sam", false,
            [new PartyMember(3, "Anna", MemberState.Playing, true), new PartyMember(0, "Owner", MemberState.Buffering, false, PlaybackRestricted: true)],
            3, 1_796_236_200_500, true, "Anna", PartyCommandKind.Pause, LastMessageId: 9),
        new PartySummary("room-id", 12, 7, "Heat", "Anna", 2),
        new PartyCommand(PartyCommandKind.Seek, 610.5, 5),
        new PartyStatus(MemberState.Ready, 600.25, Exact: true),
        ChatLine,
        new PartyLines("room-id", [ChatLine]),
        new PartyMessageRequest("Hi"),
        new CreatePartyRequest(12),
        new PartyControlRequest(PartyControl.Anyone),
        new PartyModerationRequest(PartyModeration.Block),
        new PartyMemberStats(3, 600.25, -0.5, WhenOffset.ToUnixTimeMilliseconds(), "Phone"),
        new PartyActivity(WhenOffset.ToUnixTimeMilliseconds(), "Anna paused"),
        new PartyBlockedMember(5, "Sam"),
        new PartyDetails(6120.5, [new PartyMemberStats(3, 600.25, -0.5, WhenOffset.ToUnixTimeMilliseconds(), "Phone")], 2,
            [new PartyActivity(WhenOffset.ToUnixTimeMilliseconds(), "Anna paused")], [3], [new PartyBlockedMember(5, "Sam")]),

        // Errors and progress
        new ApiErrorBody(ApiErrorCode.NotFound, true, new MetadataProblem(UnavailableReason.RateLimited, ApiService.Tmdb, WhenOffset)),
        new MetadataProblem(UnavailableReason.RateLimited, ApiService.Tmdb, WhenOffset),
        new ProgressEntry(600.25, 6120.5, true, WhenOffset),
        new Progress(12, 600.25, 6120.5, false, When),

        // The library and search replies
        new UpcomingEpisode(Card1, "S02E01-E03", new DateOnly(2026, 12, 9)),
        new ContinueItem(7, 12, TitleKind.Show, "The Wire", "S01E02", "The Detail", "/wire.jpg", 600.25, 3480, true, false, When, Card, 9.3, RatingSource.Imdb, 8.6, 9.3),
        Card1,
        new WatchlistEntry(949, TitleKind.Movie, "Heat", 1995, 1996, "/heat.jpg", 8.3, When, 7, Facts, RatingSource.Imdb, 7.9, 8.3, 7000, 700_000, "A thief and a detective."),
        new CollectionView(3, "Heists", [Card1], [new SavedRef(949, TitleKind.Movie)]) { PosterPath = "/customposter0.png", Revision = 4, Look = Look },
        Look,
        new SavedRef(949, TitleKind.Movie),
        Card,
        Facts,
        new PersonRef(1158, "Al Pacino"),
        new TitleDetailsView(
            7, TitleKind.Show, "The Wire", 1438, 2002, 2008, "Baltimore.", 9.3, "/wire.jpg", false, false, false,
            [new SeasonView(7001, 1, "Season 1", false, [new EpisodeRow(40, 1, 2, "The Detail", "2002-06-09", 60, false, 12, true, 600.25, 3480, false, true)])],
            [new FileView(13, "Extra.mkv", "Extra.mkv", false, true, 30.5, 900, false, true)],
            WhenOffset, 8.6, 9.3, RatingSource.Imdb, true, true, true) { Facts = Facts },
        new SeasonView(7001, 1, "Season 1", false, [new EpisodeRow(40, 1, 2, "The Detail", "2002-06-09", 60, false, 12, true, 600.25, 3480, false, true)]),
        new EpisodeRow(40, 1, 2, "The Detail", "2002-06-09", 60, false, 12, true, 600.25, 3480, false, true),
        new FileView(13, "Extra.mkv", "Extra.mkv", false, true, 30.5, 900, false, true),
        new SearchResults(
            [Card1], [new OnlineResult(Candidate, 7)], OnlineState.Ok, [new PersonCandidate(1158, "Al Pacino", "Acting") { ProfilePath = "/al.jpg" }],
            new MetadataProblem(UnavailableReason.Offline, ApiService.Omdb, WhenOffset), ["Crime", "Drama"]),
        new OnlineResult(Candidate, 7),
        Candidate,
        new PersonCandidate(1158, "Al Pacino", "Acting") { ProfilePath = "/al.jpg" },
        new PersonCredits([Candidate], [Candidate]),
        new PersonDetails(1158, "Al Pacino", "Acting")
        {
            ProfilePath = "/al.jpg",
            Birthday = new DateOnly(1940, 4, 25),
            Deathday = new DateOnly(2040, 4, 25),
            Birthplace = "New York City",
            Biography = "An American actor.",
        },
        new TitleDetails(
            1438, TitleKind.Show, "The Wire", 2002, 2008, "Baltimore.", 9.3, "/wire.jpg", 60, [1, 2], false, "tt0306414", 9.3, 400_000,
            WhenOffset, Facts, 8.6, RatingSource.Imdb) { Cast = [new CastMember(1158, "Al Pacino", "Vincent Hanna", 62, "/al.jpg")] },
        new CastMember(1158, "Al Pacino", "Vincent Hanna", 62, "/al.jpg"),
        new TitleExtras
        {
            Tagline = "Listen carefully.",
            Released = new DateOnly(2002, 6, 2),
            ShowType = "Miniseries",
            RottenTomatoes = 94,
            Metacritic = 91,
            Awards = "Nominated for 2 Emmys.",
            Budget = 60_000_000,
            BoxOffice = 187_436_818,
            TrailerUrl = "https://www.youtube.com/watch?v=abc",
            Website = "https://www.hbo.com/the-wire",
        },
        new StudioRef("HBO", 49),
        new SeasonDetails(1, [Episode()]) { ShowImdbId = "tt0306414", RatingsIssue = SeasonRatingsIssue.ImdbUnavailable },
        Episode(),
    ];

    private static JsonSerializerOptions FileOptions { get; } = new() { WriteIndented = true, NewLine = "\n" };

    [Fact]
    public void EveryApiTypeHasAFixture_AndMatchesIt()
    {
        var types = ApiTypes();
        var samples = Samples.ToDictionary(sample => sample.GetType());
        Assert.Equal(types.Count, types.Select(type => type.Name).Distinct(StringComparer.Ordinal).Count());
        Assert.Empty(types.Where(type => !type.IsEnum && !samples.ContainsKey(type)).Select(type => type.Name));
        Assert.Empty(samples.Keys.Where(type => !types.Contains(type)).Select(type => type.Name));

        var expected = types.ToDictionary(
            type => DesktopOnly.Contains(type) ? "desktop/" + type.Name : type.Name, type => FixtureOf(type, samples), StringComparer.Ordinal);
        var folder = Path.Combine(RepoRoot(), "tests", "fixtures", "api");
        if (Environment.GetEnvironmentVariable("REELCABIN_WRITE_FIXTURES") == "1")
        {
            Directory.CreateDirectory(Path.Combine(folder, "desktop"));
            foreach (var stale in Written(folder).Where(name => !expected.ContainsKey(name))) File.Delete(Path.Combine(folder, stale + ".json"));
            foreach (var (name, json) in expected) File.WriteAllText(Path.Combine(folder, name + ".json"), json.ToJsonString(FileOptions) + "\n");
            return;
        }

        Assert.Equal(expected.Keys.Order(StringComparer.Ordinal), Written(folder).Order(StringComparer.Ordinal));
        foreach (var (name, json) in expected)
        {
            var onDisk = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, name + ".json")));
            Assert.True(JsonNode.DeepEquals(json, onDisk), $"{name}.json is out of date. Run with REELCABIN_WRITE_FIXTURES=1 to write it.");
        }
    }

    // The files of the folder, named as they are in it: "PersonRef", "desktop/StudioRef".
    private static List<string> Written(string folder) =>
        Directory.GetFiles(folder, "*.json", SearchOption.AllDirectories)
            .Select(path => Path.ChangeExtension(Path.GetRelativePath(folder, path), null).Replace('\\', '/')).ToList();

    private static EpisodeDetails Episode() => new(
        1, 2, "The Detail", 60, new DateOnly(2002, 6, 9), "Kima looks into a lead.", 8.1, 1200, "/still.jpg", 8.4, 9000, 8.1,
        RatingSource.Imdb, "tt0749454", ImdbOrigin.File);

    private static JsonNode FixtureOf(Type type, Dictionary<Type, object> samples)
    {
        if (!type.IsEnum) return JsonSerializer.SerializeToNode(samples[type], type, ApiJson.Options)!;

        var names = new JsonObject();
        foreach (var value in Enum.GetValues(type).Cast<Enum>().Where(value => !NotInFixtures.Contains(value)))
            names[value.ToString()] = JsonSerializer.SerializeToNode(value, type, ApiJson.Options);
        return names;
    }

    // The types named in the API's own files and the other roots, with every type of ours their JSON carries.
    private static HashSet<Type> ApiTypes()
    {
        var core = typeof(ApiJson).Assembly;
        var root = RepoRoot();
        var declared = ApiSources
            .SelectMany(pattern => Directory.GetFiles(Path.Combine(root, Path.GetDirectoryName(pattern)!), Path.GetFileName(pattern)))
            .SelectMany(path => Regex.Matches(
                File.ReadAllText(path), @"^public (sealed )?(record|class|enum) (?<name>\w+)", RegexOptions.Multiline | RegexOptions.ExplicitCapture,
                TimeSpan.FromSeconds(1)))
            .Select(match => core.GetTypes().Single(type => type.Name == match.Groups["name"].Value && type.IsPublic));

        var found = new HashSet<Type>();
        var waiting = new Queue<Type>(declared.Concat(OtherRoots));
        while (waiting.TryDequeue(out var type))
        {
            if (!found.Add(type) || type.IsEnum) continue;

            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (property.GetCustomAttribute<JsonIgnoreAttribute>() is { Condition: JsonIgnoreCondition.Always }) continue;
                foreach (var inner in OursIn(property.PropertyType)) waiting.Enqueue(inner);
            }
        }

        return found;
    }

    private static IEnumerable<Type> OursIn(Type type)
    {
        if (type.IsArray) return OursIn(type.GetElementType()!);
        if (type.IsGenericType) return type.GetGenericArguments().SelectMany(OursIn);
        return type.Namespace?.StartsWith("ReelCabin.", StringComparison.Ordinal) == true ? [type] : [];
    }

    internal static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir.FullName, "ReelCabin.sln"))) dir = dir.Parent ?? throw new DirectoryNotFoundException("ReelCabin.sln is above no test folder.");
        return dir.FullName;
    }
}
