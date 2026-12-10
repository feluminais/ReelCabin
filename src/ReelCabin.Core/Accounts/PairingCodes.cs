using System.Globalization;
using System.Security.Cryptography;

namespace ReelCabin.Core.Accounts;

public enum PairingState { Waiting, Paired, Expired, TooManyTries, Stopped }

/// <summary>One code shown for one account. <see cref="PairingCodes"/> says what has become of it.</summary>
public sealed class PairingTicket
{
    internal PairingTicket(int userId, string code, long started)
    {
        UserId = userId;
        Code = code;
        Started = started;
    }

    public int UserId { get; }

    /// <summary>Six digits.</summary>
    public string Code { get; }

    internal long Started { get; }

    // Both guarded by the owning PairingCodes. Expiry is not stored: it follows from the clock.
    internal PairingState State { get; set; } = PairingState.Waiting;

    internal int Tries { get; set; }

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"PairingTicket for account {UserId}");
}

/// <summary>
/// The 6-digit code a new device types to join from the local network. At most one is active: it lasts ten minutes,
/// works once and dies after three wrong tries, which keeps a guesser's chance at three in a million. Nothing is
/// stored, so a code dies with the app. Any thread may call this.
/// </summary>
/// <param name="time">The clock, or null for the real one.</param>
public sealed class PairingCodes(TimeProvider? time = null)
{
    public const int MaxTries = 3;
    private const int Codes = 1_000_000;

    public static readonly TimeSpan Life = TimeSpan.FromMinutes(10);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private PairingTicket? _latest;

    /// <summary>Raised on any thread after a code starts or ends. Running out of time raises nothing.</summary>
    public event Action? Changed;

    /// <summary>The code that would be accepted now, or null.</summary>
    public PairingTicket? Active
    {
        get
        {
            lock (_gate) return _latest is { } ticket && IsActive(ticket) ? ticket : null;
        }
    }

    /// <summary>Makes a new code, which ends the one before.</summary>
    public PairingTicket Start(int userId)
    {
        var code = RandomNumberGenerator.GetInt32(Codes).ToString("D6", CultureInfo.InvariantCulture);
        PairingTicket ticket;
        lock (_gate)
        {
            if (_latest is { } older && IsActive(older)) older.State = PairingState.Stopped;
            ticket = _latest = new PairingTicket(userId, code, _time.GetTimestamp());
        }

        Changed?.Invoke();
        return ticket;
    }

    public PairingState StateOf(PairingTicket ticket)
    {
        lock (_gate) return ticket.State == PairingState.Waiting && LeftOf(ticket) <= TimeSpan.Zero ? PairingState.Expired : ticket.State;
    }

    /// <summary>How long the code still lasts, or zero.</summary>
    public TimeSpan Left(PairingTicket ticket)
    {
        lock (_gate) return IsActive(ticket) ? LeftOf(ticket) : TimeSpan.Zero;
    }

    /// <summary>
    /// Takes the answer of one try. A match uses the code up. A mismatch counts against it. One step, so two tries at
    /// once can neither both succeed nor slip past the limit.
    /// </summary>
    /// <returns>True only for the match that used up an active code.</returns>
    public bool TryRedeem(PairingTicket ticket, bool matched)
    {
        bool redeemed;
        lock (_gate)
        {
            if (!IsActive(ticket)) return false;

            if (matched) ticket.State = PairingState.Paired;
            else if (++ticket.Tries >= MaxTries) ticket.State = PairingState.TooManyTries;
            else return false;

            redeemed = matched;
        }

        Changed?.Invoke();
        return redeemed;
    }

    public void Stop(PairingTicket ticket) => StopWhere(active => ReferenceEquals(active, ticket));

    public void StopFor(int userId) => StopWhere(active => active.UserId == userId);

    public void StopAll() => StopWhere(_ => true);

    private void StopWhere(Func<PairingTicket, bool> which)
    {
        lock (_gate)
        {
            if (_latest is not { } ticket || !IsActive(ticket) || !which(ticket)) return;

            ticket.State = PairingState.Stopped;
        }

        Changed?.Invoke();
    }

    // Called with _gate held.
    private bool IsActive(PairingTicket ticket) => ticket.State == PairingState.Waiting && LeftOf(ticket) > TimeSpan.Zero;

    private TimeSpan LeftOf(PairingTicket ticket)
    {
        var left = Life - _time.GetElapsedTime(ticket.Started);
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }
}
