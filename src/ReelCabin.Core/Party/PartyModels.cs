using System.Text.Json.Serialization;

namespace ReelCabin.Core.Party;

// Every enum here is sent by name, so a value keeps its meaning if the list changes.

/// <summary>Who may play, pause and seek. Starting, continuing and moving on are always the host's.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PartyControl>))]
public enum PartyControl
{
    Anyone,
    HostOnly,
}

/// <summary>What a member's player is doing, as its last status said.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MemberState>))]
public enum MemberState
{
    /// <summary>Opening the file.</summary>
    Loading,

    /// <summary>The file is open and paused.</summary>
    Ready,

    Playing,

    /// <summary>Playing, but waiting for data.</summary>
    Buffering,

    /// <summary>Reached the end of the file.</summary>
    Ended,
}

[JsonConverter(typeof(JsonStringEnumConverter<PartyCommandKind>))]
public enum PartyCommandKind
{
    Play,
    Pause,
    Seek,

    /// <summary>The host starts playback for everyone.</summary>
    Start,

    /// <summary>The host stops waiting for a stalled member.</summary>
    Continue,

    /// <summary>The host moves everyone to the next episode.</summary>
    Next,
}

/// <param name="Id">The member's device id; 0 is the sharing PC itself.</param>
public sealed record PartyMember(int Id, string Name, MemberState State, bool IsHost,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool PlaybackRestricted = false);

public sealed record PartyMemberStats(int Id, double? PositionS, double? DriftS, long? ReportedAtMs, string? DeviceName = null);

public sealed record PartyBlockedMember(int Id, string Name);

public sealed record PartyActivity(long AtMs, string Text);

public sealed record PartyDetails(
    double? DurationS, IReadOnlyList<PartyMemberStats> MemberStats, long ActivityVersion,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<PartyActivity>? Activity,
    IReadOnlyList<int>? ModerationTargets, IReadOnlyList<PartyBlockedMember>? BlockedMembers);

[JsonConverter(typeof(JsonStringEnumConverter<PartyModeration>))]
public enum PartyModeration
{
    RestrictPlayback,
    AllowPlayback,
    Block,
    Unblock,
}

public sealed record PartyModerationRequest(PartyModeration? Action);

/// <summary>A room as one member sees it.</summary>
/// <param name="Started">The host has pressed Start since the room opened or moved to this file.</param>
/// <param name="PositionS">Where playback was at <paramref name="AtMs"/>, in seconds. While <paramref name="Playing"/> it has
/// run on by the time since. Otherwise it is where playback stands.</param>
/// <param name="AtMs">Server time of <paramref name="PositionS"/>, in Unix milliseconds.</param>
/// <param name="Seq">Goes up by one with each change to anything here but <paramref name="NowMs"/>. Commands carry the one
/// they were based on.</param>
/// <param name="WaitingFor">The name of the member everyone waits for, or null when no one is.</param>
/// <param name="Ended">Playback reached the end of the file.</param>
/// <param name="Members">In the order they joined.</param>
/// <param name="You">The caller's member id, or -1 for someone not in the room.</param>
/// <param name="NowMs">Server time of this reply, in Unix milliseconds.</param>
/// <param name="CanMoveOn">The room has <paramref name="Ended"/>, and the host's Next would move it to a file that follows
/// this one and is there to play. False from a server that doesn't send it.</param>
/// <param name="LastActionBy">Name of the member who last changed playback (start, play, pause, seek, continue, next), or null.</param>
/// <param name="LastAction">The last playback command applied to the room, or null.</param>
/// <param name="LastMessageId">The id of the newest line in the room's chat. It moves without <paramref name="Seq"/>. 0 is a
/// server without a chat.</param>
public sealed record PartyState(
    string Id, int FileId, int TitleId, string Title, PartyControl Control, bool Started, bool Playing,
    double PositionS, long AtMs, long Seq, string? WaitingFor, bool Ended,
    IReadOnlyList<PartyMember> Members, int You, long NowMs, bool CanMoveOn = false,
    string? LastActionBy = null, PartyCommandKind? LastAction = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Blocked = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long LastMessageId = 0)
{
    public bool CanSteer(int memberId) => Members.Any(m => m.Id == memberId &&
        (m.IsHost || Control == PartyControl.Anyone && !m.PlaybackRestricted));

    /// <summary>Whether <paramref name="other"/> asks the same of a player: it differs in who is in the room at most.</summary>
    internal bool SamePlayback(PartyState other) =>
        (Id, FileId, Started, Playing, PositionS, AtMs, Ended)
        == (other.Id, other.FileId, other.Started, other.Playing, other.PositionS, other.AtMs, other.Ended);
}

/// <summary>A room as the list of rooms shows it.</summary>
/// <param name="People">How many are in it.</param>
public sealed record PartySummary(string Id, int FileId, int TitleId, string Title, string HostName, int People);

/// <summary>Fields are nullable so a missing one can be told from a default. The room refuses what it lacks.</summary>
/// <param name="PositionS">Where to seek to, in seconds. Only a seek reads it.</param>
/// <param name="Seq">The room's <see cref="PartyState.Seq"/> the sender saw. Play, pause and seek on any other are stale.</param>
public sealed record PartyCommand(PartyCommandKind? Kind, double? PositionS, long? Seq);

/// <summary>What a member's player does, sent every <see cref="PartyRules.StatusEvery"/>.</summary>
/// <param name="PositionS">Where the player is, in seconds, or null when it doesn't know yet.</param>
/// <param name="Exact">The player is one inside the app, which knows for itself when it waits for data. Left out when
/// false, as by a sender from before this.</param>
public sealed record PartyStatus(MemberState? State, double? PositionS,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Exact = false);

/// <summary>A line of a room's chat: what a member wrote, or an event such as "Anna paused".</summary>
/// <param name="Id">Goes up by one with each line in the room, from 1.</param>
/// <param name="AtMs">Server time of the line, in Unix milliseconds.</param>
/// <param name="From">The member who wrote it, or whose doing the event is.</param>
/// <param name="Name">The writer's name, or null for an event.</param>
/// <param name="Replaces">The line that this one takes the place of, or null: a member who skips again right after a skip
/// has one line for both.</param>
public sealed record PartyMessage(long Id, long AtMs, string Text,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? From = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? Replaces = null);

/// <summary>New lines in the chat of room <paramref name="Id"/>, oldest first, as its members are told of them.</summary>
public sealed record PartyLines(string Id, IReadOnlyList<PartyMessage> Messages);

public sealed record PartyMessageRequest(string? Text);

public sealed record CreatePartyRequest(int? FileId);

public sealed record PartyControlRequest(PartyControl? Control);
