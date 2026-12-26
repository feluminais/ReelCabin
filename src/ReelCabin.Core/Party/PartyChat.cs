using System.Diagnostics;

namespace ReelCabin.Core.Party;

/// <summary>What became of something written into a room's chat.</summary>
public enum SayOutcome
{
    Said,

    /// <summary>The writer isn't in the room.</summary>
    NotSeated,

    /// <summary>Nothing of it can be shown, or it is longer than <see cref="PartyText.LongestMessage"/>.</summary>
    BadText,

    /// <summary>The device wrote too much in a short time. In a few seconds it can write again.</summary>
    TooFast,

    /// <summary>The server can't be reached.</summary>
    Unreachable,
}

/// <param name="Message">The line it became. Null unless it was said.</param>
public sealed record PartySaid(SayOutcome Outcome, PartyMessage? Message = null);

/// <summary>The chat of a room as one device knows it, oldest line first.</summary>
/// <param name="HistoryEnd">The newest line there was when the device came in. What follows is news to it.</param>
public sealed record PartyChatState(string RoomId, long HistoryEnd, IReadOnlyList<PartyMessage> Messages);

/// <summary>
/// The chat of the room a session is in, as this device has heard it. It lives in memory only and goes with the room.
/// </summary>
/// <remarks>
/// Lines arrive by themselves and are taken in by id, so one that comes twice is one line. When one is missing, after a
/// lost connection for example, everything since the last known line is asked for.
/// </remarks>
/// <param name="fetch">The lines of a room after an id, or null when this device isn't in it.</param>
public sealed class PartyChat(Func<string, long, CancellationToken, Task<IReadOnlyList<PartyMessage>?>> fetch, TimeProvider time)
{
    private const int Kept = 200;

    // New lines are told of just before the state that counts them, so only a lag this long means that they got lost.
    private static readonly TimeSpan LagLimit = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(5);

    private readonly Lock _gate = new();
    private string? _roomId;
    private volatile PartyChatState? _state;
    private long _lastId;
    private long _serversLastId;
    private long? _behindSince;
    private long? _failedAt;
    private bool _fetching;
    private bool _fetchAgain;

    /// <summary><see cref="State"/> changed. On a background thread.</summary>
    public event Action? Changed;

    /// <summary>A new one with each change. Null outside a room, and in one on a server from before the chat.</summary>
    public PartyChatState? State => _state;

    /// <summary>The session took a seat in this room. Rejoining the same one keeps what is known of it.</summary>
    internal void Open(PartyState room, CancellationToken ct)
    {
        lock (_gate)
        {
            if (string.Equals(_roomId, room.Id, StringComparison.Ordinal))
                return;

            Forget();
            _roomId = room.Id;
            _serversLastId = room.LastMessageId;
            _state = room.LastMessageId > 0 ? new PartyChatState(room.Id, room.LastMessageId, []) : null;
        }

        RaiseChanged();
        if (room.LastMessageId > 0)
            CatchUp(ct);
    }

    internal void Close()
    {
        lock (_gate)
        {
            if (_roomId is null)
                return;

            Forget();
        }

        RaiseChanged();
    }

    /// <summary>Lines that came by themselves, or the one this device wrote.</summary>
    internal void Take(PartyLines lines, CancellationToken ct)
    {
        bool added;
        bool missing;
        lock (_gate)
        {
            if (!string.Equals(_roomId, lines.Id, StringComparison.Ordinal))
                return;

            var next = lines.Messages.SkipWhile(line => line.Id <= _lastId).ToList();
            missing = next.Count > 0 && next[0].Id != _lastId + 1;
            added = !missing && Add(next);
        }

        if (added)
            RaiseChanged();
        if (missing)
            CatchUp(ct);
    }

    /// <summary>Looks whether the room has lines that never arrived here. The session calls it every tick.</summary>
    internal void Follow(PartyState room, CancellationToken ct)
    {
        lock (_gate)
        {
            if (!string.Equals(_roomId, room.Id, StringComparison.Ordinal))
                return;

            _serversLastId = Math.Max(_serversLastId, room.LastMessageId);
            if (_lastId >= _serversLastId)
            {
                _behindSince = null;
                return;
            }

            _behindSince ??= time.GetTimestamp();
            if (time.GetElapsedTime(_behindSince.Value) < LagLimit || (_failedAt is { } failed && time.GetElapsedTime(failed) < RetryAfter))
                return;
        }

        CatchUp(ct);
    }

    private void CatchUp(CancellationToken ct)
    {
        lock (_gate)
        {
            _fetchAgain = true;
            if (_fetching)
                return;

            _fetching = true;
        }

        _ = Task.Run(() => FetchAsync(ct), CancellationToken.None);
    }

    private async Task FetchAsync(CancellationToken ct)
    {
        while (true)
        {
            string room;
            long after;
            lock (_gate)
            {
                if (!_fetchAgain || _roomId is not { } id)
                {
                    _fetching = false;
                    return;
                }

                _fetchAgain = false;
                (room, after) = (id, _lastId);
            }

            IReadOnlyList<PartyMessage>? lines = null;
            try
            {
                lines = await fetch(room, after, ct);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                if (!ct.IsCancellationRequested)
                    Trace.TraceInformation($"A room's chat couldn't be fetched: {e.GetType().Name}");
            }

            var added = false;
            lock (_gate)
            {
                if (string.Equals(_roomId, room, StringComparison.Ordinal))
                {
                    _behindSince = null;
                    _failedAt = lines is null ? time.GetTimestamp() : null;
                    added = lines is not null && Add(lines);
                }
            }

            if (added)
                RaiseChanged();
        }
    }

    private void RaiseChanged()
    {
        try
        {
            Changed?.Invoke();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"A chat listener failed: {e.GetType().Name}");
        }
    }

    // Called with _gate held.
    private bool Add(IReadOnlyList<PartyMessage> lines)
    {
        var known = _state ?? new PartyChatState(_roomId!, 0, []);
        var all = known.Messages.ToList();
        var before = _lastId;
        foreach (var line in lines.Where(line => line.Id > _lastId))
        {
            if (line.Replaces is { } replaced)
                all.RemoveAll(old => old.Id == replaced);
            all.Add(line);
            _lastId = line.Id;
        }

        if (_lastId == before)
            return false;

        _serversLastId = Math.Max(_serversLastId, _lastId);
        _state = known with { Messages = all[Math.Max(0, all.Count - Kept)..] };
        return true;
    }

    // Called with _gate held.
    private void Forget()
    {
        _roomId = null;
        _state = null;
        _lastId = 0;
        _serversLastId = 0;
        _behindSince = null;
        _failedAt = null;
        _fetchAgain = false;
    }
}
