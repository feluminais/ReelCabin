using ReelCabin.Core.Party;

namespace ReelCabin.Core.Tests.Party;

/// <summary>What a room keeps of what its members write and do.</summary>
public sealed class PartyRoomChatTests
{
    private const long T0 = 1_800_000_000_000;

    private readonly PartyRoom _room = new("r1", new PartyFile(10, 20, "The Film", 8000), new PartySeat(1, 1, "Sam"), 100, T0);

    public PartyRoomChatTests()
    {
        _room.Join(new PartySeat(7, 7, "Anna"), T0);
        _room.Command(1, new PartyCommand(PartyCommandKind.Start, null, null), T0);
    }

    [Fact]
    public void Message_IsALineWithItsWriter_AndMovesNoSeq()
    {
        var before = _room.State(7, T0);

        var said = _room.Say(7, " Hi\nthere ", T0 + 5);

        Assert.Equal(SayOutcome.Said, said.Outcome);
        Assert.Equal(new PartyMessage(4, T0 + 5, "Hi there", 7, "Anna"), said.Message);
        Assert.Equal([said.Message!], _room.Messages(3));
        var after = _room.State(7, T0);
        Assert.Equal((before.Seq, 4), (after.Seq, after.LastMessageId));

        // A command sent before the message was heard is still good.
        Assert.Equal(CommandOutcome.Applied, _room.Command(7, new PartyCommand(PartyCommandKind.Pause, null, before.Seq), T0 + 10));
    }

    [Fact]
    public void WhatPeopleDo_IsInTheChat_AndHowTheirPlayersFareIsNot()
    {
        _room.Command(7, new PartyCommand(PartyCommandKind.Pause, null, _room.Seq), T0 + 1_000);
        _room.Command(7, new PartyCommand(PartyCommandKind.Play, null, _room.Seq), T0 + 2_000);
        _room.Command(7, new PartyCommand(PartyCommandKind.Seek, 2530, _room.Seq), T0 + 3_000);
        _room.Report(7, new PartyStatus(MemberState.Buffering, 2530), T0 + 4_000);
        _room.Tick(T0 + 8_000);
        _room.Command(1, new PartyCommand(PartyCommandKind.Continue, null, null), T0 + 9_000);
        _room.Command(1, new PartyCommand(PartyCommandKind.Seek, 3725, _room.Seq), T0 + 9_500);
        _room.MoveTo(1, new PartyFile(11, 20, "The Film", 8000), T0 + 9_800);
        _room.Leave(1, T0 + 10_000);

        Assert.Equal(
            [
                "Sam opened the room", "Anna joined", "Sam started playback", "Anna paused", "Anna resumed", "Anna went to 42:10",
                "Sam continued without waiting", "Sam went to 1:02:05", "Sam opened the next episode", "Sam left", "Anna became host",
            ],
            _room.Messages(0).Select(line => line.Text));
        Assert.All(_room.Messages(0), line => Assert.Null(line.Name));

        // The activity has the same words, and the rest too.
        var activity = _room.Details(7, null).Activity!.Select(entry => entry.Text).ToList();
        Assert.All(_room.Messages(0), line => Assert.Contains(line.Text, activity));
        Assert.Contains("Waiting for Anna", activity);
    }

    [Fact]
    public void SkipsInARow_AreOneLine()
    {
        Skip(7, 200, 1_000);
        Skip(7, 210, 2_000);
        Skip(7, 220, 6_000);
        Assert.Equal(["Anna went to 3:40"], _room.Messages(3).Select(line => line.Text));
        Assert.Equal((6L, 5L), (_room.Messages(3)[0].Id, _room.Messages(3)[0].Replaces!.Value));

        // Another member's, one after a message and one much later have lines of their own.
        Skip(1, 300, 6_500);
        _room.Say(7, "Hey", T0 + 6_600);
        Skip(1, 310, 6_700);
        Skip(1, 320, 12_000);
        Assert.Equal(
            ["Anna went to 3:40", "Sam went to 5:00", "Hey", "Sam went to 5:10", "Sam went to 5:20"], _room.Messages(3).Select(line => line.Text));
    }

    [Fact]
    public void OnlyMembersWrite_AndOnlyWhatCanBeShown()
    {
        Assert.Equal(SayOutcome.NotSeated, _room.Say(9, "Hi", T0).Outcome);
        Assert.Equal(SayOutcome.BadText, _room.Say(7, " \u200b\n", T0).Outcome);
        Assert.Equal(SayOutcome.BadText, _room.Say(7, new string('a', 501), T0).Outcome);
        Assert.Equal(SayOutcome.Said, _room.Say(7, new string('a', 500), T0).Outcome);

        _room.Moderate(1, 7, PartyModeration.Block, T0);
        Assert.Equal(SayOutcome.NotSeated, _room.Say(7, "Hi", T0).Outcome);
        Assert.Equal("Sam blocked Anna", _room.Messages(0)[^1].Text);
    }

    [Fact]
    public void TooManyMessagesAtOnce_AreRefused_WhateverTheSeatDoesMeanwhile()
    {
        for (var i = 0; i < 10; i++)
            Assert.Equal(SayOutcome.Said, _room.Say(7, "Hi", T0 + 100 * i).Outcome);
        Assert.Equal(SayOutcome.TooFast, _room.Say(7, "Hi", T0 + 1_000).Outcome);
        Assert.Equal(SayOutcome.Said, _room.Say(1, "Hi", T0 + 1_000).Outcome);

        _room.Leave(7, T0 + 1_100);
        _room.Join(new PartySeat(7, 7, "Anna"), T0 + 1_200);
        Assert.Equal(SayOutcome.TooFast, _room.Say(7, "Hi", T0 + 9_999).Outcome);
        Assert.Equal(SayOutcome.Said, _room.Say(7, "Hi", T0 + 10_000).Outcome);
    }

    [Fact]
    public void Chat_KeepsTheLastTwoHundredLines()
    {
        for (var i = 0; i < 250; i++)
            _room.Say(7, $"{i}", T0 + 2_000L * i);

        var lines = _room.Messages(0);
        Assert.Equal(200, lines.Count);
        Assert.Equal("249", lines[^1].Text);
        Assert.Equal(_room.LastMessageId, lines[^1].Id);
    }

    private void Skip(int seatId, double toS, long atMs) =>
        Assert.Equal(CommandOutcome.Applied, _room.Command(seatId, new PartyCommand(PartyCommandKind.Seek, toS, _room.Seq), T0 + atMs));
}
