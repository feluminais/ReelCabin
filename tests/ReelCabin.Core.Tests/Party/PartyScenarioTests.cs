using System.Text.Json;
using System.Text.Json.Nodes;
using ReelCabin.Core.Party;
using ReelCabin.Core.Players;
using ReelCabin.Core.Tests.Support;

namespace ReelCabin.Core.Tests.Party;

/// <summary>
/// The reconciler's scenarios in tests/fixtures/party, which the Android app's follower runs too, so both follow a room
/// alike. Each file is { about, steps }. A step is { state?, player, nowMs, expect, reported?, fresh? }: state is the room
/// as the member heard it, the previous step's when left out. Player is { playing, positionS } or null. Expect lists the
/// actions in order, each { action: Play | Pause | Seek (positionS) | Send (command) | Notice (notice: HostOnly) }.
/// Reported is the state the next status says. Fresh starts a new reconciler before the step.
/// </summary>
public sealed class PartyScenarioTests
{
    // Positions are sums of seconds and milliseconds: a different order of the same sum may differ in the last bit.
    private const double Precision = 1e-9;

    private static readonly string Folder = Path.GetFullPath(Path.Combine(SourceTree.ProjectDirectory, "..", "fixtures", "party"));

    public static TheoryData<string> Scenarios() =>
        [.. Directory.GetFiles(Folder, "*.json").Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal)];

    [Fact]
    public void TheScenariosAreThere() => Assert.NotEmpty(Scenarios());

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void EveryPartyScenarioPasses(string file)
    {
        var scenario = JsonNode.Parse(File.ReadAllText(Path.Combine(Folder, file)))!;
        var reconciler = new PartyReconciler();
        PartyState? state = null;
        var steps = scenario["steps"]!.AsArray();
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i]!;
            if (step["fresh"]?.GetValue<bool>() == true) reconciler = new PartyReconciler();
            if (step["state"] is { } room) state = room.Deserialize<PartyState>(JsonSerializerOptions.Web);
            Assert.True(state is not null, $"{file}, step {i}: no state yet");

            var player = step["player"] is { } p
                ? new PlayerSnapshot(p["playing"]!.GetValue<bool>(), TimeSpan.FromSeconds(p["positionS"]!.GetValue<double>()))
                : (PlayerSnapshot?)null;
            var actual = reconciler.Step(state, player, step["nowMs"]!.GetValue<long>());

            var expected = step["expect"]!.AsArray().Select(a => ActionOf(a!)).ToList();
            Assert.True(Same(expected, actual), $"{file}, step {i}: expected [{string.Join(", ", expected)}], got [{string.Join(", ", actual)}]");
            if (step["reported"] is { } reported)
                Assert.True(reported.GetValue<string>() == reconciler.Reported.ToString(), $"{file}, step {i}: reported {reconciler.Reported}");
        }
    }

    private static PartyAction ActionOf(JsonNode node) => node["action"]!.GetValue<string>() switch
    {
        "Play" => new PartyAction.Play(),
        "Pause" => new PartyAction.Pause(),
        "Seek" => new PartyAction.Seek(node["positionS"]!.GetValue<double>()),
        "Send" => new PartyAction.Send(node["command"].Deserialize<PartyCommand>(JsonSerializerOptions.Web)!),
        "Notice" when node["notice"]!.GetValue<string>() == "HostOnly" => new PartyAction.Notice(PartyReconciler.HostOnlyNotice),
        var other => throw new InvalidDataException($"No action is called {other}."),
    };

    private static bool Same(IReadOnlyList<PartyAction> expected, IReadOnlyList<PartyAction> actual) =>
        expected.Count == actual.Count && expected.Zip(actual).All(pair => Same(pair.First, pair.Second));

    private static bool Same(PartyAction expected, PartyAction actual) => (expected, actual) switch
    {
        (PartyAction.Seek e, PartyAction.Seek a) => Close(e.PositionS, a.PositionS),
        (PartyAction.Send e, PartyAction.Send a) => e.Command.Kind == a.Command.Kind && e.Command.Seq == a.Command.Seq
            && (e.Command.PositionS is null ? a.Command.PositionS is null : a.Command.PositionS is { } at && Close(e.Command.PositionS.Value, at)),
        _ => expected == actual,
    };

    private static bool Close(double expected, double actual) => Math.Abs(expected - actual) <= Precision;
}
