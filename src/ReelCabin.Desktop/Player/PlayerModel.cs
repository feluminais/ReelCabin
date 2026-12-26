using System.Diagnostics;
using Avalonia.Threading;
using ReelCabin.Core.Party;
using ReelCabin.Core.Players;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Player;

/// <summary>
/// The film that plays, as the player's controls see it: what it is, what a press does, and what is kept from one film to the
/// next. It belongs to the UI thread, which never waits here: files, the database and the network are read on the thread pool.
/// Nothing runs while the film just plays. What happens at a place in it has a timer for that one moment.
/// </summary>
public sealed partial class PlayerModel
{
    private static readonly PlayerState Nothing = new();

    private readonly PlayerParts _parts;
    private int _applyWaits;
    private bool _wasOpen;
    private int? _fileId;
    private FilmProblem? _problem;
    private bool _retries;

    // The film whose page this is. It stays after a problem has ended its player.
    private BuiltInPlayer? _film;

    public PlayerModel(PlayerParts parts)
    {
        _parts = parts;
        var saved = parts.Settings.Load();
        (_settings, _isLowSpec) = (saved.Player.Kept(), saved.LowSpec.On);
        _save = new UiTimer(parts.Time, SaveNow);
        _cardDue = new UiTimer(parts.Time, Apply);
        _cardOver = new UiTimer(parts.Time, Tell);
        _subtitlesOver = new UiTimer(parts.Time, Apply);
        _sleepDue = new UiTimer(parts.Time, OnSleepDue);
        parts.Settings.Changed += OnSettingsSaved;
        if (parts.Party is { } party) party.Changed += Queue;
    }

    /// <summary>Anything but the position changed. On the UI thread, once for any number of changes that came together.</summary>
    public event Action? Changed;

    /// <summary>There is something to say over the picture for a moment.</summary>
    public event Action<PlayerNews>? Told;

    public PlayerParts Parts => _parts;

    /// <summary>The player of the film. Null when none is on, and once a problem ended it.</summary>
    public BuiltInPlayer? Player { get; private set; }

    /// <summary>The installed players besides this one.</summary>
    public IReadOnlyList<PlayerChoice> OtherPlayers { get; private set; } = [];

    /// <summary>What the library knows of the film. Null until it has answered, and for a file that isn't its own.</summary>
    public FilmFacts? Facts { get; private set; }

    public PlayerState State => Player?.State ?? Nothing;

    /// <summary>Where the film is. Once it ended that is its whole length, which its last frame is a little short of.</summary>
    public TimeSpan Position => State.Ended && Duration > TimeSpan.Zero ? Duration : Player?.Position ?? TimeSpan.Zero;

    public TimeSpan Duration => State.Duration;

    /// <summary>Why the film can't go on.</summary>
    public FilmProblem? Problem => _retries ? null : _problem;

    /// <summary>The film is open, so it can be played, paused and moved, unless a room says otherwise.</summary>
    public bool IsOpen => _wasOpen && Player is not null;

    /// <summary>The film hasn't opened yet.</summary>
    public bool IsLoading => _retries || Player is not null && !_wasOpen;

    /// <summary>The film stands still because it waits for data.</summary>
    public bool IsBuffering => IsOpen && State.Buffering;

    public PartyState? Room => _parts.Party?.State;

    public bool InRoom => Room is not null;

    /// <summary>The room hasn't started, so there is nothing to play yet.</summary>
    public bool IsBeforeStart => Room is { Started: false };

    public bool CanSteer => !InRoom || _parts.Party!.CanSteer;

    /// <summary>Someone else in the room decides when the film plays.</summary>
    public bool IsLocked => IsOpen && !CanSteer && !IsBeforeStart;

    /// <summary>Why the controls are locked in a room.</summary>
    public string LockedText =>
        Room is { } room && room.Members.FirstOrDefault(m => m.Id == room.You)?.PlaybackRestricted == true
            ? PartyReconciler.RestrictedNotice
            : PartyReconciler.HostOnlyNotice;

    /// <summary>What the viewer has to know for as long as it lasts: the higher speed, or what goes on in the room.</summary>
    public PlayerNews? StandingNews =>
        IsHeldFast ? NewsOfSpeed()
        : Room is not { Started: true } room ? null
        : _parts.Party!.OutOfSync ? new PlayerNews(PartyBarViewModel.OutOfSyncText)
        : room.WaitingFor is { } name && room.Members.FirstOrDefault(m => m.Id == room.You)?.Name != name
            ? new PlayerNews($"Waiting for {name}") { Waits = true }
        : null;

    /// <summary>Follows a film that opens. The one before it is left.</summary>
    public void Show(BuiltInPlayer player)
    {
        Unfollow();
        (_film, Player, _problem, Facts, _fileId, _wasOpen) = (player, player, null, null, null, false);
        ResetTracks();
        _tracksOf = new QualityPlayer(player);
        player.Changed += Queue;
        _ = FindFactsAsync(player);
        _ = FindQualityAsync(player, _tracksOf);
        Apply();
    }

    /// <summary>The player is gone, and another film may follow. What the viewer set for this sitting stays.</summary>
    public void Unfollow()
    {
        if (Player is not { } player) return;
        player.Changed -= Queue;
        LeaveQuality();
        EndHold();
        _cardDue.Stop();
        _cardOver.Stop();
        _cardWasDue = false;
        _subtitlesOver.Stop();
        PauseSleep();
        Player = null;
        SaveNow();
    }

    /// <summary>The sitting is over: the viewer went back to the library.</summary>
    public void Leave()
    {
        Unfollow();
        (_film, _problem, Facts, _fileId) = (null, null, null, null);
        _sleep = SleepChoice.Off;
        (_sitting, _pickedQuality) = (null, null);
        Tell();
    }

    /// <summary>The PC with the files ended the film. On any thread.</summary>
    public void Lose(ApiErrorCode code) => Dispatcher.UIThread.Post(() =>
    {
        // Without a player there is nothing to lose, and what the engine says about the broken stream afterwards is no news.
        if (Player is not null) Fail(FilmProblem.Of(code));
    });

    public void PlayOrPause()
    {
        if (MaySteer()) Press(State.Playing ? PartyCommandKind.Pause : PartyCommandKind.Play);
    }

    public void Play()
    {
        if (!State.Playing) PlayOrPause();
    }

    public void Pause()
    {
        if (IsOpen && CanSteer && State.Playing) Press(PartyCommandKind.Pause);
    }

    /// <summary>Goes to a place in the film.</summary>
    /// <param name="at">Kept within the film.</param>
    /// <param name="exact">False for a picture that follows a dragged seek bar, which a room never gets.</param>
    public void SeekTo(TimeSpan at, bool exact = true)
    {
        if (!MaySteer()) return;
        var to = TimeSpan.FromSeconds(Math.Clamp(at.TotalSeconds, 0, Duration.TotalSeconds));
        if (InRoom) Press(PartyCommandKind.Seek, to);
        else Player!.Seek(to, exact);
    }

    /// <summary>Back or forward by the chosen length. After a short way back, subtitles show until the film is where it was.</summary>
    public void SkipBy(int steps)
    {
        if (!MaySteer()) return;
        var from = Position;
        SeekTo(from + steps * TimeSpan.FromSeconds(_settings.SkipSeconds));
        if (steps < 0) ShowSubtitlesUntil(from);
    }

    /// <summary>To the chapter before or after. False when there is none.</summary>
    public bool StepChapter(bool forward)
    {
        if (!IsOpen) return false;
        var place = forward ? PlayerRules.NextChapter(State.Chapters, Position) : PlayerRules.PreviousChapter(State.Chapters, Position);
        if (place is not { } at || !MaySteer()) return false;
        SeekTo(at);
        return true;
    }

    /// <summary>One frame on or back, while the film is paused. A room keeps everyone at one place, so there is none in it.</summary>
    public bool StepFrame(bool forward)
    {
        if (!IsOpen || State.Playing || InRoom) return false;
        Player!.Step(forward);
        return true;
    }

    public bool CanPlayNext => !InRoom && Facts?.Next is not null;

    public void PlayNext()
    {
        if (!InRoom && Facts?.Next is { } next) PlayFile(next.FileId);
        else if (InRoom && CardIsDue) Watch(_parts.Party!.SendAsync(PartyCommandKind.Next), "The room didn't move on");
    }

    public void PlayEpisode(FilmEpisode episode)
    {
        if (episode.FileId != _fileId && !InRoom) PlayFile(episode.FileId);
    }

    /// <summary>The next film was asked for here, in the player, and not in the library.</summary>
    public bool IsStarting { get; private set; }

    /// <summary>Pictures for the seek bar. Null where there are none: they cost a second decoder.</summary>
    public Func<string, PreviewFrames>? Previews => _isLowSpec ? null : _parts.Previews;

    /// <summary>The library knows the file, so it can be started again or in another player.</summary>
    public bool CanPlayAgain => _fileId is not null;

    /// <summary>Plays the film again from where it was left, after a problem.</summary>
    public async Task RetryAsync()
    {
        if (_problem is not { } problem || _retries) return;
        _retries = true;
        Tell();
        await StartAsync(_fileId);
        _retries = false;
        if (_problem == problem) Tell(); // it didn't start, so the page is back
    }

    /// <summary>Opens the film in another installed player, from where it is.</summary>
    public void PlayIn(string playerId) => PlayFile(_fileId, playerId);

    /// <summary>Whether the film may be played, paused and moved now. When a room is why not, that is said over the picture.</summary>
    private bool MaySteer()
    {
        if (!IsOpen) return false;
        if (CanSteer) return true;
        if (IsLocked) Say(new PlayerNews(LockedText, FilmIcon.Lock) { Always = true, Lasts = PlayerNews.ToRead });
        return false;
    }

    // In a room every press goes through it: this player moves at once, and the others with it.
    private void Press(PartyCommandKind kind, TimeSpan? at = null)
    {
        if (InRoom) Watch(_parts.Party!.PressAsync(kind, at, CancellationToken.None), "A press in a room failed");
        else if (kind == PartyCommandKind.Play) Player!.Play();
        else Player!.Pause();
    }

    private void PlayFile(int? fileId, string playerId = PlayerDetector.BuiltInId) => _ = StartAsync(fileId, playerId);

    // Here unless another player is asked for: the one chosen in Settings may not be this one.
    private async Task StartAsync(int? fileId, string playerId = PlayerDetector.BuiltInId)
    {
        if (fileId is not { } id) return;
        SaveNow(); // the next film starts with it
        var playback = _parts.Playback;
        IsStarting = true;
        await WatchAsync(Task.Run(() => playback.PlayAsync(id, fromStart: false, CancellationToken.None, playerId)), "The film didn't start");
        IsStarting = false;
    }

    // On any thread. One update waits at a time, however many changes come before it runs.
    private void Queue()
    {
        if (Interlocked.Exchange(ref _applyWaits, 1) == 0) Dispatcher.UIThread.Post(ApplyQueued, DispatcherPriority.Input);
    }

    private void ApplyQueued()
    {
        Volatile.Write(ref _applyWaits, 0);
        Apply();
    }

    private void Apply()
    {
        if (Player is not { } player) return;
        var state = player.State;
        if (state.Failed)
        {
            _ = FailAsync(player, state);
            return;
        }

        if (state.Open && !_wasOpen)
        {
            _wasOpen = true;
            PickAsBefore();
        }

        if (_wasOpen)
        {
            // A room keeps one pace for everyone.
            if (InRoom && player.Tuning.Speed != 1)
            {
                _speedBeforeHold = null;
                player.Tune(player.Tuning with { Speed = 1 });
            }

            BeginQuality();
            PlanCard();
            PlanSubtitles();
            PlanSleep();
        }

        Tell();
    }

    private async Task FailAsync(BuiltInPlayer player, PlayerState state)
    {
        var problem = !state.Tried ? FilmProblem.CantStart
            : _parts.HasFiles ? await Task.Run(() => FilmProblem.OfFile(player.Film))
            : FilmProblem.CantPlay;
        if (_film == player) Fail(problem);
    }

    private void Fail(FilmProblem problem)
    {
        _problem = problem;
        Unfollow();
        Tell();
    }

    /// <summary>How long until the film is at a place. Null while it stands still, and once it is past.</summary>
    private TimeSpan? Until(double placeS)
    {
        if (State is not { Playing: true, Buffering: false }) return null;
        var left = (placeS - Position.TotalSeconds) / Tuning.Speed;
        return left > 0 ? TimeSpan.FromSeconds(left) : null;
    }

    // A timer for a place in the film, worked out again after every pause, seek and change of speed.
    private void Plan(UiTimer timer, double? placeS)
    {
        if (placeS is { } place && Until(place) is { } wait) timer.Start(wait);
        else timer.Stop();
    }

    private void Tell() => Changed?.Invoke();

    private void Say(PlayerNews news) => Told?.Invoke(news);

    private async Task FindFactsAsync(BuiltInPlayer player)
    {
        try
        {
            var (facts, usual, others) = await Task.Run(() => (_parts.Find(player.Film), _parts.UsualTracks(), _parts.OtherPlayers()));
            if (_film != player) return;
            (_usual, Facts, _fileId, OtherPlayers) = (usual, facts, facts?.FileId, others);
            PickAsBefore();
            if (Player is null) Tell(); // it ended with a problem, and its page can offer more now
            else Apply();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // The film plays without its name.
            Trace.TraceWarning($"The film wasn't found in the library: {e.GetType().Name}: {e.Message}");
        }
    }

    private static void Watch(Task work, string failed) => _ = WatchAsync(work, failed);

    private static async Task WatchAsync(Task work, string failed)
    {
        try
        {
            await work;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"{failed}: {e.GetType().Name}: {e.Message}");
        }
    }
}
