using System.Text.Json;
using System.Text.Json.Nodes;
using ReelCabin.Core.Party;
using ReelCabin.Core.Players;
using ReelCabin.Core.Tests.Support;

namespace ReelCabin.Core.Tests.Party;

/// <summary>
/// The follower's scenarios in tests/fixtures/party-owned, which the Android app's follower runs too. Each file is
/// { about, steps }. A step is { state?, player, feed?, pressed?, ended?, settled?, nowMs, expect, reported? }: state is the
/// room as the member heard it, and feed is { buffering, aheadS }, both the previous step's when left out. Player is
/// { playing, positionS } or null. Before the step, a person pressed { kind, positionS? }, the player ended a file of
/// { durationS? }, and the room had answered what was pressed (settled), in that order. Expect lists the actions in order,
/// each { action: Play | Pause | Seek (positionS) | Nudge (factor) }. Reported is the state the next status says.
/// </summary>
public sealed class PartyFollowerScenarioTests
{
    // Positions are sums of seconds and milliseconds: a different order of the same sum may differ in the last bit.
    private const double Precision = 1e-9;

    private static readonly string Folder = Path.GetFullPath(Path.Combine(SourceTree.ProjectDirectory, "..", "fixtures", "party-owned"));

    public static TheoryData<string> Scenarios() =>
        [.. Directory.GetFiles(Folder, "*.json").Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal)];

    [Fact]
    public void TheScenariosAreThere() => Assert.NotEmpty(Scenarios());

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void EveryScenarioPasses(string file)
    {
        var scenario = JsonNode.Parse(File.ReadAllText(Path.Combine(Folder, file)))!;
        var follower = new PartyFollower();
        PartyState? state = null;
        var feed = new PlayerFeed(Buffering: false, AheadS: 60, BytesPerSecond: 0);
        var steps = scenario["steps"]!.AsArray();
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i]!;
            var nowMs = step["nowMs"]!.GetValue<long>();
            if (step["state"] is { } room) state = room.Deserialize<PartyState>(JsonSerializerOptions.Web);
            Assert.True(state is not null, $"{file}, step {i}: no state yet");
            if (step["feed"] is { } fed) feed = new PlayerFeed(fed["buffering"]!.GetValue<bool>(), fed["aheadS"]!.GetValue<double>(), 0);
            if (step["pressed"] is { } pressed)
                follower.Pressed(Enum.Parse<PartyCommandKind>(pressed["kind"]!.GetValue<string>()), pressed["positionS"]?.GetValue<double>(), nowMs);
            if (step["ended"] is { } ended) follower.PlayerEnded(ended["durationS"]?.GetValue<double>());
            if (step["settled"]?.GetValue<bool>() == true) follower.Settled();

            var player = step["player"] is { } p
                ? new PlayerSnapshot(p["playing"]!.GetValue<bool>(), TimeSpan.FromSeconds(p["positionS"]!.GetValue<double>()))
                : (PlayerSnapshot?)null;
            var actual = follower.Step(state, player, feed, nowMs);

            var expected = step["expect"]!.AsArray().Select(a => ActionOf(a!)).ToList();
            Assert.True(Same(expected, actual), $"{file}, step {i}: expected [{string.Join(", ", expected)}], got [{string.Join(", ", actual)}]");
            if (step["reported"] is { } reported)
                Assert.True(reported.GetValue<string>() == follower.Reported.ToString(), $"{file}, step {i}: reported {follower.Reported}");
        }
    }

    private static PartyAction ActionOf(JsonNode node) => node["action"]!.GetValue<string>() switch
    {
        "Play" => new PartyAction.Play(),
        "Pause" => new PartyAction.Pause(),
        "Seek" => new PartyAction.Seek(node["positionS"]!.GetValue<double>()),
        "Nudge" => new PartyAction.Nudge(node["factor"]!.GetValue<double>()),
        var other => throw new InvalidDataException($"No action is called {other}."),
    };

    private static bool Same(IReadOnlyList<PartyAction> expected, IReadOnlyList<PartyAction> actual) =>
        expected.Count == actual.Count && expected.Zip(actual).All(pair => (pair.First, pair.Second) switch
        {
            (PartyAction.Seek e, PartyAction.Seek a) => Math.Abs(e.PositionS - a.PositionS) <= Precision,
            var (e, a) => e == a,
        });
}
