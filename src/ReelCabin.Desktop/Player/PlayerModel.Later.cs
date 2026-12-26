using System.Diagnostics;
using System.Globalization;
using ReelCabin.Core.Players.BuiltIn;

namespace ReelCabin.Desktop.Player;

/// <summary>When the film pauses by itself.</summary>
/// <param name="Minutes">After this long of watching. 0 is the end of the film.</param>
public sealed record SleepChoice(int? Minutes)
{
    public static readonly SleepChoice Off = new((int?)null);
    public static readonly SleepChoice AtEnd = new(0);
    public static readonly IReadOnlyList<SleepChoice> All = [Off, new(15), new(30), new(45), new(60), AtEnd];

    /// <param name="isEpisode">The film is an episode, so its end is called that.</param>
    public string Text(bool isEpisode) => Minutes switch
    {
        null => "Off",
        0 => isEpisode ? "End of episode" : "End of film",
        { } minutes => string.Create(CultureInfo.InvariantCulture, $"{minutes} min"),
    };
}

// What happens later in the film: the credits and the next episode, and the sleep timer.
public sealed partial class PlayerModel
{
    // Long enough to read and press, short enough to leave a scene after the credits clear.
    private static readonly TimeSpan CardStays = TimeSpan.FromSeconds(10);

    // The timer for a place and the player's clock never agree exactly.
    private const double PlaceSlackS = 0.3;

    private readonly UiTimer _cardDue;
    private readonly UiTimer _cardOver;
    private readonly UiTimer _sleepDue;
    private bool _cardWasDue;
    private SleepChoice _sleep = SleepChoice.Off;
    private TimeSpan _sleepLeft;
    private long _sleepSince;

    public bool IsEpisode => Facts is { Episodes.Count: > 0 } or { EpisodeLine: not null };

    /// <summary>Where the closing credits start. Null when that isn't known.</summary>
    public double? CreditsStartS =>
        Facts?.CreditsStartS is { } start && start > 0 && start < Duration.TotalSeconds ? start : null;

    /// <summary>The next episode is offered: the credits run, the film ended, or the host of a room can move everyone on.</summary>
    public bool CardIsDue
    {
        get
        {
            if (!IsOpen) return false;
            if (Room is { } room) return room.CanMoveOn && room.Members.Any(m => m.Id == room.You && m.IsHost);
            return Facts?.Next is not null && (State.Ended || CardPlaceS is { } place && Position.TotalSeconds >= place - PlaceSlackS);
        }
    }

    /// <summary>It was offered a moment ago, so it shows without the controls.</summary>
    public bool CardIsNew => _cardOver.IsRunning;

    public string? CardLine => InRoom ? null : Facts?.Next?.Line;

    public SleepChoice Sleep
    {
        get => _sleep;
        set
        {
            _sleep = value;
            _sleepDue.Stop();
            _sleepLeft = TimeSpan.FromMinutes(value.Minutes ?? 0);
            PlanSleep();
            Tell();
        }
    }

    /// <summary>The closing credits start where the film is now, or with null where they were found to.</summary>
    public async Task SetCreditsAsync(double? startS)
    {
        if (_parts.Credits is not { } store || Facts is not { } facts) return;
        (bool IsKept, double? StartS) now = default;
        try
        {
            now = await Task.Run(() => (store.SetOwn(facts.FileId, startS), store.StartOf(facts.FileId)));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The credits time wasn't kept: {e.GetType().Name}: {e.Message}");
        }

        if (Facts?.FileId != facts.FileId) return;
        if (!now.IsKept)
        {
            Say(new PlayerNews("Couldn't save where the credits start") { Always = true, Lasts = PlayerNews.ToRead });
            return;
        }

        Facts = Facts with { CreditsStartS = now.StartS, HasOwnCredits = startS is not null };
        Apply();
    }

    private double? CardPlaceS =>
        Duration <= TimeSpan.Zero ? null : CreditsStartS ?? Math.Max(0, (Duration - PlayerRules.NextEpisodeWindow).TotalSeconds);

    private void PlanCard()
    {
        var due = CardIsDue;
        if (due && !_cardWasDue) _cardOver.Start(CardStays);
        if (!due) _cardOver.Stop();
        _cardWasDue = due;
        Plan(_cardDue, due || InRoom || Facts?.Next is null ? null : CardPlaceS);
    }

    // Minutes of watching: a pause holds them.
    private void PlanSleep()
    {
        if (_sleep.Minutes is null) return;
        if (_sleep == SleepChoice.AtEnd)
        {
            if (State.Ended) Sleep = SleepChoice.Off;
            return;
        }

        if (State is { Playing: true })
        {
            if (_sleepDue.IsRunning) return;
            _sleepSince = _parts.Time.GetTimestamp();
            _sleepDue.Start(_sleepLeft);
        }
        else
        {
            PauseSleep();
        }
    }

    private void PauseSleep()
    {
        if (!_sleepDue.IsRunning) return;
        _sleepDue.Stop();
        _sleepLeft -= _parts.Time.GetElapsedTime(_sleepSince);
    }

    private void OnSleepDue()
    {
        _sleep = SleepChoice.Off;
        Pause();
        Tell();
    }
}
