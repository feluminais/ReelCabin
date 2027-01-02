using System.Collections.Concurrent;
using System.Diagnostics;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Players;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Playback;

public interface IPlaybackService
{
    /// <summary>
    /// Plays a library file in the chosen player, resuming at the saved position unless the file is watched or
    /// <paramref name="fromStart"/> is set. Problems are logged to the activity hub, not thrown.
    /// </summary>
    /// <param name="playerId">The player for this one start (see <see cref="PlayerDetector.Installed"/>). Null for the chosen one.</param>
    /// <param name="tracks">Track preferences for this start, or null to use Settings.</param>
    Task PlayAsync(int fileId, bool fromStart, CancellationToken ct, string? playerId = null, PlaybackTracks? tracks = null);

    /// <summary>
    /// Opens a file from the start in the chosen player, to see what it is. Nothing of it is kept: no progress, no watched
    /// mark, no question at the end. The same goes for a player found running with the file later, for as long as the file is
    /// outside the library (in Needs review, an extra, or not a movie or show) and until <see cref="PlayAsync"/> plays it.
    /// </summary>
    Task PreviewAsync(int fileId, CancellationToken ct);

    /// <summary>
    /// Completes when the player started last has shown that it is up, by its first report, or has left. Starting one only
    /// waits for its process, which is there a while before its window. A player that says nothing is waited for
    /// <see cref="WatchRules.SilentGrace"/>, and a program that never reports <see cref="WatchRules.ProgramOpens"/>, both
    /// from its start. Completes at once when nothing plays.
    /// </summary>
    Task WaitUntilOpenAsync(CancellationToken ct);

    /// <summary>
    /// A launch-only player closed, or a player that reports progress closed without having reported anything, so
    /// nobody knows whether the viewer finished the file: the arguments are the file that was playing and its title.
    /// Raised on a background thread. Answer with <see cref="AnswerFinished"/>.
    /// </summary>
    event Action<int, string>? AskFinished;

    /// <summary>Records the viewer's answer to <see cref="AskFinished"/>.</summary>
    void AnswerFinished(int fileId, bool finished);

    /// <summary>
    /// Saved progress changed in a way the pages show: a session ended or was stopped (its last position is saved),
    /// a file became watched, or <see cref="AnswerFinished"/> recorded an answer. Raised on a background thread.
    /// </summary>
    event Action? ProgressChanged;

    /// <summary>The name of the player running the current file, or null when nothing plays.</summary>
    string? CurrentPlayer { get; }

    /// <summary>Asks the current player where it is and saves that position. The file keeps playing.</summary>
    Task SavePositionAsync(CancellationToken ct);

    /// <summary>
    /// Saves the current file's position and ends its session. <paramref name="closePlayer"/> false leaves the
    /// player running, and from then on nothing it does is saved.
    /// </summary>
    Task StopAsync(bool closePlayer, CancellationToken ct);

    /// <summary>
    /// Whether the chosen player is one the app can drive: any but a program picked by its exe. Resolving it logs a missing player,
    /// as Play does.
    /// </summary>
    bool CanControlChosenPlayer { get; }

    /// <summary>
    /// Plays a library file as <see cref="PlayAsync"/> does, in the chosen player, from <paramref name="startAt"/> in place
    /// of the saved position and, with <paramref name="paused"/>, without starting to play. Progress saves as in any other
    /// session.
    /// </summary>
    /// <returns>
    /// The player, or null when the chosen one can't be driven (the current session then plays on) or didn't start.
    /// </returns>
    Task<IControllablePlayer?> PlayControlledAsync(int fileId, TimeSpan startAt, bool paused, CancellationToken ct);

    /// <summary>
    /// The library file the current session is on: raised when a session starts, when its player moves to another file,
    /// and with null when the session ends or its player moves to a file outside the library. Raised only on a change, on
    /// whichever thread made it. Handlers must not wait on the service.
    /// </summary>
    event Action<int?>? NowPlayingChanged;
}

/// <summary>
/// Plays files in external players and keeps the viewer's progress. One file plays at a time: starting another
/// saves and closes the first. Player events arrive on background threads. Each session's state is guarded by its
/// own lock, and every save is one short upsert.
/// </summary>
public sealed class PlaybackService : IPlaybackService, IAsyncDisposable
{
    // A position at or below this is the player still sitting at the start, not the viewer's progress.
    private const double RealPositionS = 1;
    private static readonly TimeSpan PositionTimeout = TimeSpan.FromSeconds(2);

    // One entry while a player has stopped reporting. It leaves when a player is heard again.
    private const string SilentKey = "player-silent";

    private readonly IPlaybackSource _source;
    private readonly IProgressSink _progress;
    private readonly PlayerDetector _detector;
    private readonly SettingsStore _settings;
    private readonly ActivityHub _hub;
    private readonly Func<PlayerInfo, PlaybackTracks, IPlayerSession> _createSession;
    private readonly TimeProvider _time;

    private readonly SemaphoreSlim _playGate = new(1, 1);
    private readonly Lock _stateGate = new();
    private Playing? _current;

    // A session on its way out, still waiting for its final position: a stream that fails now must still stop that save.
    private Playing? _stopping;

    // A launch-only program's locator after it exited. Some hand the file to a running instance and exit at once, so its
    // exit says nothing about whether the locator is still being read. The next Play or the end of the app gives it back.
    private string? _lingering;
    private volatile bool _endedWithNews;

    // The files opened with PreviewAsync. Read under a session's gate, so it takes no other lock.
    private readonly ConcurrentDictionary<int, bool> _previewed = new();

    // The file NowPlayingChanged last named. Guarded by _stateGate.
    private int? _nowPlaying;

    public PlaybackService(
        IPlaybackSource source,
        IProgressSink progress,
        PlayerDetector detector,
        SettingsStore settings,
        ActivityHub hub,
        Func<PlayerInfo, PlaybackTracks, IPlayerSession>? createSession = null,
        TimeProvider? time = null)
    {
        _source = source;
        _progress = progress;
        _detector = detector;
        _settings = settings;
        _hub = hub;
        _createSession = createSession ?? ((player, tracks) => PlayerSessionFactory.Create(player, tracks));
        _time = time ?? TimeProvider.System;
    }

    public event Action<int, string>? AskFinished;

    public event Action? ProgressChanged;

    public event Action<int?>? NowPlayingChanged;

    /// <summary>
    /// <see cref="IsPlaying"/> may have changed: read it again. Raised on whichever thread changed it, under no lock of
    /// the service.
    /// </summary>
    public event Action? PlayingChanged;

    /// <summary>
    /// The current session's player is playing: it is open, and as far as it says not paused, at the end or without a
    /// file. A file outside the library counts. A program that reports nothing counts for as long as it is open.
    /// </summary>
    public bool IsPlaying
    {
        get
        {
            Playing? playing;
            lock (_stateGate) playing = _current;
            if (playing is null) return false;

            lock (playing.Gate) return !playing.Final && (playing.Runs || !playing.Session.TracksProgress);
        }
    }

    public bool CanControlChosenPlayer => _detector.Resolve(_settings.Load()) is { } player && PlayerSessionFactory.CanControl(player.Id);

    public string? CurrentPlayer
    {
        get
        {
            lock (_stateGate) return _current?.PlayerName;
        }
    }

    /// <summary>
    /// The last session ended with something still to tell the viewer: this app cut it off, or a player that reports
    /// nothing was closed, so "did you finish?" is on its way. Whoever waits on the player to leave must stay for that.
    /// </summary>
    public bool EndedWithNews => _endedWithNews;

    public Task PlayAsync(int fileId, bool fromStart, CancellationToken ct, string? playerId = null, PlaybackTracks? tracks = null) =>
        PlayGatedAsync(fileId, fromStart, playerId, tracks, null, ct);

    public Task PreviewAsync(int fileId, CancellationToken ct) =>
        PlayGatedAsync(fileId, fromStart: true, playerId: null, tracks: null, controlled: null, ct, preview: true);

    public async Task WaitUntilOpenAsync(CancellationToken ct)
    {
        Playing? playing;
        lock (_stateGate) playing = _current;
        if (playing is null) return;

        var limit = playing.Session.TracksProgress ? WatchRules.SilentGrace : WatchRules.ProgramOpens;
        var left = limit - _time.GetElapsedTime(playing.StartStamp);
        if (left <= TimeSpan.Zero) return;

        try
        {
            await playing.OpenOrGone.WaitAsync(left, _time, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // It says nothing. Whether it opened is for the viewer to see.
        }
    }

    public Task<IControllablePlayer?> PlayControlledAsync(int fileId, TimeSpan startAt, bool paused, CancellationToken ct) =>
        PlayGatedAsync(fileId, fromStart: false, playerId: null, tracks: null, new ControlledStart(startAt, paused), ct);

    /// <summary>
    /// Follows a player the viewer started without ReelCabin (see <see cref="IAttachableSession"/>): from then on the
    /// library files it plays keep their progress, as if ReelCabin had launched them. Returns false, and disposes
    /// the session, when a session already runs or no player answers.
    /// </summary>
    public async Task<bool> AttachAsync(IAttachableSession session, CancellationToken ct)
    {
        await _playGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            bool busy;
            lock (_stateGate) busy = _current is not null;
            if (busy)
            {
                await DisposeQuietlyAsync(session).ConfigureAwait(false);
                return false;
            }

            var playing = new Playing(null, "", session.PlayerName, session, startStamp: _time.GetTimestamp());
            session.Event += e => OnEvent(playing, e);

            var attached = false;
            try
            {
                attached = await session.AttachAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                await EndAsync(playing).ConfigureAwait(false);
                throw;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning($"{session.PlayerName} could not be followed: {ex}");
            }

            if (!attached)
            {
                await EndAsync(playing).ConfigureAwait(false);
                return false;
            }

            lock (_stateGate)
            {
                lock (playing.Gate)
                {
                    if (playing.Final) return true; // the player was gone again before this point
                }

                _current = playing;
                _hub.SetPlayer(session.PlayerName);
            }

            PlayingChanged?.Invoke();

            return true;
        }
        finally
        {
            _playGate.Release();
        }
    }

    public void AnswerFinished(int fileId, bool finished)
    {
        _progress.SetWatched(fileId, finished);
        ProgressChanged?.Invoke();
    }

    public async Task SavePositionAsync(CancellationToken ct)
    {
        await _playGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Playing? playing;
            lock (_stateGate) playing = _current;
            if (playing is null) return;

            var position = await FreshPositionAsync(playing, ct).ConfigureAwait(false);
            SaveAt(playing, position, final: false);
        }
        finally
        {
            _playGate.Release();
        }
    }

    public async Task StopAsync(bool closePlayer, CancellationToken ct)
    {
        await _playGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await StopCurrentAsync(ct, closePlayer).ConfigureAwait(false);
        }
        finally
        {
            _playGate.Release();
        }
    }

    /// <summary>
    /// Ends the session on <paramref name="fileId"/> because its stream failed. A player left without its stream raises no
    /// error: it plays out its buffer, then reports Ended and the file's full length. So from here nothing it says counts,
    /// the position saved before the failure stands, and the player is closed. Doesn't wait for a Play in progress, so the
    /// session stops listening at once. Does nothing unless <paramref name="url"/> is what the session playing that file
    /// started on: an old session's URL can fail late, while the same file plays again on a new one.
    /// </summary>
    /// <param name="fileId">The file whose stream failed.</param>
    /// <param name="url">The URL it failed on.</param>
    /// <param name="reason">What to tell the viewer.</param>
    public Task AbandonAsync(int fileId, string url, string reason)
    {
        Playing? playing;
        lock (_stateGate) playing = _current ?? _stopping;
        return playing is null || playing.Locator != url ? Task.CompletedTask : AbandonAsync(playing, fileId, reason);
    }

    /// <summary>
    /// <see cref="AbandonAsync(int, string, string)"/> for whatever plays now, for news that names no file. A paused player
    /// reads nothing, so no failed stream speaks for it: the owner's stop and a server that has gone arrive this way. The
    /// session has stopped listening by the time this returns, on any thread.
    /// </summary>
    /// <param name="reason">What to tell the viewer.</param>
    public Task AbandonCurrentAsync(string reason)
    {
        Playing? playing;
        lock (_stateGate) playing = _current ?? _stopping;
        return playing is null ? Task.CompletedTask : AbandonAsync(playing, null, reason);
    }

    /// <summary>Saves the open session's position and closes its player.</summary>
    public async ValueTask DisposeAsync()
    {
        await _playGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopCurrentAsync(CancellationToken.None).ConfigureAwait(false);
            ReleaseLingering();
        }
        finally
        {
            _playGate.Release();
        }
    }

    /// <param name="controlled">How to start a player the app drives, or null to start as Play does.</param>
    /// <returns>The player when <paramref name="controlled"/> is set and it started. Otherwise null.</returns>
    private async Task<IControllablePlayer?> PlayGatedAsync(int fileId, bool fromStart, string? playerId, PlaybackTracks? tracks,
        ControlledStart? controlled, CancellationToken ct, bool preview = false)
    {
        await _playGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await PlayCoreAsync(fileId, fromStart, playerId, tracks, controlled, preview, ct).ConfigureAwait(false);
        }
        catch (ServerUnreachableException)
        {
            _hub.Log(ActivityLevel.Warning, "Can't reach the server", "Their PC may be off or asleep, or sharing is off");
        }
        catch (StreamUnavailableException)
        {
            _hub.Log(ActivityLevel.Warning, "Couldn't start the stream", "Try again");
        }
        catch (Exception e) when (e is ApiException or IdentityChangedException)
        {
            // Signed out and a new certificate each have their own panel. This is for whoever pressed Play.
            Trace.TraceWarning($"Asking for a file failed: {e.GetType().Name}");
            _hub.Log(ActivityLevel.Warning, "Couldn't open this file", (e as ApiException)?.Message);
        }
        finally
        {
            _playGate.Release();
        }

        return null;
    }

    /// <param name="playing">The session.</param>
    /// <param name="fileId">The file it must be on, or null for whichever. With none, it isn't playing anything of ours.</param>
    /// <param name="reason">What to tell the viewer.</param>
    private async Task AbandonAsync(Playing playing, int? fileId, string reason)
    {
        lock (playing.Gate)
        {
            if (playing.Final || playing.FileId is not { } current || (fileId is not null && fileId != current)) return;

            playing.Final = true;
            _progress.Finished(current);
        }

        _endedWithNews = true;
        ClearCurrent(playing);
        _hub.Log(ActivityLevel.Warning, reason);
        await DisposeQuietlyAsync(playing.Session).ConfigureAwait(false);
        Release(playing);
        ProgressChanged?.Invoke();
    }

    private async Task<IControllablePlayer?> PlayCoreAsync(int fileId, bool fromStart, string? playerId, PlaybackTracks? tracks,
        ControlledStart? controlled, bool preview, CancellationToken ct)
    {
        var target = await _source.ResolveAsync(fileId, ct).ConfigureAwait(false);
        if (target is null)
        {
            LogFileMissing(null);
            return null;
        }

        if (target.Missing)
        {
            LogFileMissing(Path.GetFileName(target.Locator));
            return null;
        }

        var settings = _settings.Load();
        var player = playerId is null ? _detector.Resolve(settings) : _detector.Installed(settings).FirstOrDefault(p => p.Id == playerId);
        if (player is null)
        {
            // Resolve logs its own reason. A player picked for this one start has only this.
            if (playerId is not null) _hub.Log(ActivityLevel.Warning, "Player not found", "Choose another player in Settings");
            _source.Released(target.Locator);
            return null;
        }

        if (controlled is not null && !PlayerSessionFactory.CanControl(player.Id))
        {
            _source.Released(target.Locator);
            return null;
        }

        // The old session is closed only now: a file or player that cannot start leaves it playing.
        var stoppedFileId = await StopCurrentAsync(ct).ConfigureAwait(false);

        // Stopping saved a fresher position and may have marked the file watched, so the resolved progress is stale.
        if (stoppedFileId == target.FileId)
        {
            var stale = target;
            try
            {
                target = await _source.ResolveAsync(fileId, ct).ConfigureAwait(false);
            }
            finally
            {
                _source.Released(stale.Locator);
            }

            if (target is null)
            {
                LogFileMissing(null);
                return null;
            }

            if (target.Missing)
            {
                LogFileMissing(Path.GetFileName(target.Locator));
                return null;
            }
        }

        var saved = target.Saved;
        var startAt = controlled is { } given
            ? given.StartAt > TimeSpan.Zero ? given.StartAt : (TimeSpan?)null
            : !fromStart && saved is { Watched: false, PositionS: > 0 and <= ProgressEntry.MaxSeconds }
                ? TimeSpan.FromSeconds(saved.PositionS)
                : (TimeSpan?)null;

        IPlayerSession session;
        try
        {
            session = _createSession(player, tracks ?? PlaybackTracks.Resolve(target.TitleTracks, settings.PlaybackTracks));
        }
        catch (ArgumentException)
        {
            _source.Released(target.Locator);
            LogCouldNotStart(player);
            return null;
        }

        var controllable = session as IControllablePlayer;
        if (controlled is not null && controllable is null)
        {
            await DisposeQuietlyAsync(session).ConfigureAwait(false);
            _source.Released(target.Locator);
            LogCouldNotStart(player);
            return null;
        }

        var playing = new Playing(preview ? null : fileId, target.Title, player.Name, session, target.Locator, player.Id, _time.GetTimestamp())
        {
            Preview = preview,
            Duration = target.DurationS ?? saved?.DurationS ?? 0,
            StartPosition = startAt?.TotalSeconds ?? 0,
            Marked = saved?.Watched ?? false,
            // With a saved or given position, the player's first positions may still be 0 (the start seek has not landed).
            CanSave = controlled is null ? saved is null || saved.PositionS <= RealPositionS : controlled.Value.StartAt.TotalSeconds <= RealPositionS,
        };
        if (preview) _previewed[fileId] = true;
        else _previewed.TryRemove(fileId, out _);
        session.Event += e => OnEvent(playing, e);

        lock (_stateGate)
        {
            _current = playing;
            _hub.SetPlayer(player.Name);
        }

        TellNowPlaying(playing.FileId);
        PlayingChanged?.Invoke();
        ReleaseLingering();

        try
        {
            if (controlled is null)
                await session.StartAsync(target.Locator, startAt, ct).ConfigureAwait(false);
            else
                await controllable!.StartAsync(target.Locator, startAt, controlled.Value.Paused, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await EndAsync(playing).ConfigureAwait(false);
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"{player.Name} did not start: {ex}");
            LogCouldNotStart(player);
            await EndAsync(playing).ConfigureAwait(false);
            return null;
        }

        return controlled is null ? null : controllable;
    }

    private void OnEvent(Playing playing, PlaybackEvent e)
    {
        if (e is PlaybackEvent.ReportingStopped)
        {
            LogReportingStopped(playing);
            return;
        }

        NoteHeard(playing, e);
        NoteRuns(playing, e);
        if (e is PlaybackEvent.FileChanged changed)
        {
            OnFileChanged(playing, changed.Path);
            return;
        }

        var end = e switch
        {
            PlaybackEvent.Closed => EndKind.Closed,
            PlaybackEvent.Failed => EndKind.Failed,
            _ => EndKind.None,
        };
        bool markedNow;
        bool silent;
        bool couldHaveFinished;
        lock (playing.Gate)
        {
            if (playing.Final) return;
            playing.Final = end != EndKind.None;

            var elapsed = end == EndKind.Closed ? _time.GetElapsedTime(playing.StartStamp) : TimeSpan.Zero;
            // A launched player that reports progress closed after enough time to have connected, and not one report
            // came: what it played is unknown. Closing sooner means the viewer shut it right after opening.
            silent = end == EndKind.Closed
                && playing.Session.TracksProgress
                && !playing.Preview
                && playing.Locator is not null
                && !playing.Heard
                && elapsed >= WatchRules.SilentGrace;
            couldHaveFinished = end == EndKind.Closed
                && WatchRules.CouldHaveFinished(elapsed, playing.StartPosition, playing.Duration);

            var wasMarked = playing.Marked;
            try
            {
                Apply(playing, e);
            }
            catch (Exception ex) when (IsSaveFailure(ex))
            {
                // The player keeps playing. Say so once instead of on every position.
                Trace.TraceWarning($"Could not save progress: {ex}");
                LogSaveFailureOnce(playing);
            }

            markedNow = playing.Marked && !wasMarked;
        }

        if (end == EndKind.None)
        {
            if (markedNow) ProgressChanged?.Invoke();
            return;
        }

        if (e is PlaybackEvent.Failed failed)
        {
            _hub.Log(ActivityLevel.Warning, failed.Message, "Try again or choose another player in Settings");
        }

        if (silent)
        {
            _hub.Log(ActivityLevel.Warning, $"{playing.PlayerName} reported no progress", SilentHint(playing));
        }

        var lingers = end == EndKind.Closed && !playing.Session.TracksProgress;
        var asks = (lingers || silent) && couldHaveFinished && playing.FileId is not null;
        _endedWithNews = end == EndKind.Failed || silent || asks;
        ClearCurrent(playing);
        if (lingers) Linger(playing);

        // Not awaited: this runs on the player's event thread, which must not wait on the session.
        _ = Task.Run(async () =>
        {
            await DisposeQuietlyAsync(playing.Session).ConfigureAwait(false);
            if (!lingers) Release(playing);
        });

        ProgressChanged?.Invoke();
        if (asks && playing.FileId is { } fileId) AskFinished?.Invoke(fileId, playing.Title);
    }

    // The first report of a session. A final event is the player leaving, which says nothing about the file.
    private void NoteHeard(Playing playing, PlaybackEvent e)
    {
        if (e is PlaybackEvent.Closed or PlaybackEvent.Failed) return;

        lock (playing.Gate)
        {
            if (playing.Heard || playing.Final) return;
            playing.Heard = true;
        }

        _hub.Resolve(SilentKey);
    }

    // A player moving on to its next file says nothing of playing when it wasn't paused (mpv), so a new file plays unless
    // the player was paused. One that says it plays has a file, whether or not it named one.
    private void NoteRuns(Playing playing, PlaybackEvent e)
    {
        lock (playing.Gate)
        {
            switch (e)
            {
                case PlaybackEvent.Playing:
                    (playing.Runs, playing.Unpaused) = (true, true);
                    break;
                case PlaybackEvent.Paused:
                    (playing.Runs, playing.Unpaused) = (false, false);
                    break;
                case PlaybackEvent.Ended or PlaybackEvent.FileChanged { Path: null }:
                    playing.Runs = false;
                    break;
                case PlaybackEvent.FileChanged:
                    playing.Runs = playing.Unpaused;
                    break;
                default:
                    return;
            }
        }

        PlayingChanged?.Invoke();
    }

    // The session lost the player while it may still be playing. What was saved stands. Nothing more comes.
    private void LogReportingStopped(Playing playing)
    {
        lock (playing.Gate)
        {
            if (playing.Final || playing is { Preview: true, FileId: null }) return;
        }

        var hint = playing.Locator is null
            ? $"Your position is saved up to this point. ReelCabin looks for {playing.PlayerName} again in a few seconds."
            : $"Your position is saved up to this point. To save the rest, close {playing.PlayerName} and press Play again.";
        _hub.Log(ActivityLevel.Warning, $"{playing.PlayerName} stopped reporting progress", hint, SilentKey);
    }

    private static string SilentHint(Playing playing) => playing.PlayerId switch
    {
        "mpc-hc" or "mpc-be" =>
            $"Your position wasn't saved. Run {playing.PlayerName} and ReelCabin with the same rights (both as administrator, or both without), or choose another player in Settings.",
        "vlc" =>
            "Your position wasn't saved. Check that security software lets VLC's web interface listen on this PC, or choose another player in Settings.",
        _ => "Your position wasn't saved. Choose another player in Settings.",
    };

    /// <summary>
    /// The player moved to another file (or closed its file). The file it leaves keeps the position it had reached,
    /// and marked watched when that counts as watched. From here on the positions belong to the new file, or to
    /// nothing when the new file is not in the library.
    /// </summary>
    private void OnFileChanged(Playing playing, string? path)
    {
        int? nowOn;
        lock (playing.Gate)
        {
            // Under the gate on the player's event thread: the source must answer without blocking.
            var next = path is null ? null : _source.FindByLocator(path);
            if (next is { OutsideLibrary: true } && (playing.Preview || _previewed.ContainsKey(next.FileId))) next = null;
            if (playing.Final || next?.FileId == playing.FileId) return;

            try
            {
                SaveLastPosition(playing);
            }
            catch (Exception ex) when (IsSaveFailure(ex))
            {
                Trace.TraceWarning($"Could not save progress: {ex}");
                LogSaveFailureOnce(playing);
            }

            Finish(playing);
            Rebind(playing, next);
            nowOn = playing.FileId;
        }

        bool current;
        lock (_stateGate) current = ReferenceEquals(_current, playing);
        if (current) TellNowPlaying(nowOn);
        ProgressChanged?.Invoke();
    }

    // Called with playing.Gate held.
    private void LogSaveFailureOnce(Playing playing)
    {
        if (playing.SaveFailureLogged) return;

        playing.SaveFailureLogged = true;
        _hub.Log(ActivityLevel.Warning, "Couldn't save progress", "Check that the library database is writable");
    }

    // Called with playing.Gate held.
    private static void Rebind(Playing playing, PlayTarget? target)
    {
        var saved = target?.Saved;
        playing.FileId = target?.FileId;
        playing.Title = target?.Title ?? "";
        playing.Duration = target?.DurationS ?? saved?.DurationS ?? 0;
        playing.LastPosition = null;
        playing.EndedEarly = false;
        playing.Marked = saved?.Watched ?? false;
        // The player starts a file it opened itself at the start, so a saved position stays until it is passed.
        playing.CanSave = saved is null || saved.PositionS <= RealPositionS;
    }

    // A local database or file failed, or a remote sink could not reach its server. The player keeps playing.
    private static bool IsSaveFailure(Exception ex) => ex is SqliteException or IOException or HttpRequestException;

    // Called with playing.Gate held. Closed and Failed are already marked final, so Closed's save is the last one.
    private void Apply(Playing playing, PlaybackEvent e)
    {
        switch (e)
        {
            case PlaybackEvent.Loaded loaded:
                if (loaded.Duration > TimeSpan.Zero) playing.Duration = loaded.Duration.TotalSeconds;
                break;

            case PlaybackEvent.Playing:
                playing.EndedEarly = false;
                break;

            case PlaybackEvent.Position position:
                // MPC-HC's answer to asking for the position comes this way too, so the claim would get in here.
                if (playing.EndedEarly) break;

                playing.LastPosition = position.At.TotalSeconds;
                if (playing.LastPosition > RealPositionS) playing.CanSave = true;
                SaveLastPosition(playing);
                break;

            case PlaybackEvent.Paused:
                SaveLastPosition(playing);
                if (playing.FileId is { } paused) _progress.Paused(paused);
                break;

            case PlaybackEvent.Ended:
                SaveLastPosition(playing);

                // A player that lost its stream without anyone hearing of it now claims the whole file, for as long as it
                // sits here. Without a position and a length there's no telling how far it got, so that proves nothing.
                var canLose = _source.PlayerCanLoseItsStream;
                var unmeasured = playing.LastPosition is null || playing.Duration <= 0;
                var counts = WatchRules.EndedCountsAsWatched(playing.LastPosition, playing.Duration) && !(canLose && unmeasured);
                if (counts && !playing.Marked) MarkWatched(playing);

                playing.EndedEarly = !counts && canLose;
                Finish(playing);
                break;

            case PlaybackEvent.Closed:
                SaveLastPosition(playing);
                Finish(playing);
                break;

            // Whatever the player reported before failing is not progress, so nothing is saved.
            case PlaybackEvent.Failed:
                Finish(playing);
                break;
        }
    }

    // Called with playing.Gate held.
    private void Finish(Playing playing)
    {
        if (playing.FileId is { } fileId) _progress.Finished(fileId);
    }

    private void SaveLastPosition(Playing playing)
    {
        if (playing.FileId is not { } fileId || playing.LastPosition is not { } position || !playing.CanSave) return;

        _progress.Save(fileId, position, playing.Duration);
        if (!playing.Marked && WatchRules.IsWatched(position, playing.Duration)) MarkWatched(playing);
    }

    private void MarkWatched(Playing playing)
    {
        if (playing.FileId is not { } fileId) return;

        _progress.SetWatched(fileId, true);
        playing.Marked = true;
    }

    /// <summary>
    /// Saves the current session's last position (asking the player for a fresher one) and ends it: closes the
    /// player, or with <paramref name="closePlayer"/> false leaves it running.
    /// </summary>
    /// <returns>The file the stopped session was on, or null when nothing ran or the player had no library file.</returns>
    private async Task<int?> StopCurrentAsync(CancellationToken ct, bool closePlayer = true)
    {
        Playing? playing;
        lock (_stateGate)
        {
            playing = _current;
            _current = null;
            _stopping = playing;
            if (playing is not null) _hub.SetPlayer(null);
        }

        if (playing is null) return null;

        TellNowPlaying(null);
        PlayingChanged?.Invoke();

        var position = await FreshPositionAsync(playing, ct).ConfigureAwait(false);
        var saved = SaveAt(playing, position, final: true);
        lock (_stateGate) _stopping = null;
        if (saved) ProgressChanged?.Invoke();

        int? fileId;
        lock (playing.Gate) fileId = playing.FileId;

        if (!closePlayer) playing.Session.Detach();
        await DisposeQuietlyAsync(playing.Session).ConfigureAwait(false);
        Release(playing);
        return fileId;
    }

    /// <summary>Where the player is now, or null when it can't tell (the last reported position then stands).</summary>
    private static async Task<TimeSpan?> FreshPositionAsync(Playing playing, CancellationToken ct)
    {
        if (!playing.Session.TracksProgress) return null;

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(PositionTimeout);
            return await playing.Session.GetPositionAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The player may be gone already. The last reported position stands.
            Trace.TraceInformation($"No final position from {playing.Title}: {ex.Message}");
            return null;
        }
    }

    /// <summary>Saves <paramref name="position"/> (or the last reported one). <paramref name="final"/> ends the session's saving.</summary>
    /// <returns>False when the session had already ended.</returns>
    private bool SaveAt(Playing playing, TimeSpan? position, bool final)
    {
        lock (playing.Gate)
        {
            if (playing.Final) return false;
            playing.Final = final;
            try
            {
                if (position is { } at && !playing.EndedEarly)
                {
                    playing.LastPosition = at.TotalSeconds;
                    if (at.TotalSeconds > RealPositionS) playing.CanSave = true;
                }

                SaveLastPosition(playing);
                if (final) Finish(playing);
            }
            catch (Exception ex) when (IsSaveFailure(ex))
            {
                Trace.TraceWarning($"Could not save progress: {ex}");
                _hub.Log(ActivityLevel.Warning, "Couldn't save progress", "Check that the library database is writable");
            }

            return true;
        }
    }

    /// <summary>Gives up on a session that never got going.</summary>
    private async Task EndAsync(Playing playing)
    {
        lock (playing.Gate) playing.Final = true;
        ClearCurrent(playing);
        await DisposeQuietlyAsync(playing.Session).ConfigureAwait(false);
        Release(playing);
    }

    private void Release(Playing playing)
    {
        if (playing.Locator is { } locator) _source.Released(locator);
    }

    private void Linger(Playing playing)
    {
        string? older;
        lock (_stateGate)
        {
            older = _lingering;
            _lingering = playing.Locator;
        }

        if (older is not null) _source.Released(older);
    }

    private void ReleaseLingering()
    {
        string? lingering;
        lock (_stateGate)
        {
            lingering = _lingering;
            _lingering = null;
        }

        if (lingering is not null) _source.Released(lingering);
    }

    private void ClearCurrent(Playing playing)
    {
        lock (_stateGate)
        {
            if (!ReferenceEquals(_current, playing)) return;
            _current = null;
            _hub.SetPlayer(null);
        }

        TellNowPlaying(null);
        PlayingChanged?.Invoke();
    }

    private void TellNowPlaying(int? fileId)
    {
        lock (_stateGate)
        {
            if (_nowPlaying == fileId) return;
            _nowPlaying = fileId;
        }

        NowPlayingChanged?.Invoke(fileId);
    }

    private static async Task DisposeQuietlyAsync(IPlayerSession session)
    {
        try
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Closing a player session failed: {ex}");
        }
    }

    private void LogFileMissing(string? name) =>
        _hub.Log(ActivityLevel.Warning, name is null ? "File missing" : $"File missing: {name}", _source.MissingFileHint);

    private void LogCouldNotStart(PlayerInfo player) =>
        _hub.Log(ActivityLevel.Warning, $"Couldn't start {player.Name}", "Choose another player in Settings");

    private enum EndKind { None, Closed, Failed }

    /// <summary>Where and how to start a player the app drives.</summary>
    private readonly record struct ControlledStart(TimeSpan StartAt, bool Paused);

    private sealed class Playing(
        int? fileId, string title, string playerName, IPlayerSession session, string? locator = null, string? playerId = null, long startStamp = 0)
    {
        private readonly TaskCompletionSource _openOrGone = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public readonly Lock Gate = new();

        /// <summary>Completes when <see cref="Heard"/> or <see cref="Final"/> is set.</summary>
        public Task OpenOrGone => _openOrGone.Task;

        public string PlayerName => playerName;

        // Null for a player it attached to.
        public string? PlayerId => playerId;
        public IPlayerSession Session => session;

        // What the session started on, and gives back at its end. Null for a player it attached to.
        public string? Locator => locator;
        public long StartStamp => startStamp;

        /// <summary>Opened with <see cref="PreviewAsync"/>: files outside the library keep nothing in this session.</summary>
        public bool Preview { get; init; }

        // Everything below is guarded by Gate. The file changes when the player moves on to another one. It is
        // null while the player has a file that is not in the library, or none.
        public int? FileId = fileId;
        public string Title = title;
        public double Duration;
        public double StartPosition;
        public double? LastPosition;

        // Set by an Ended that didn't count, when the player can lose its stream. Until it plays again, it isn't believed.
        public bool EndedEarly;
        public bool CanSave;
        public bool Marked;

        public bool Final
        {
            get;
            set
            {
                field = value;
                if (value) _openOrGone.TrySetResult();
            }
        }

        public bool SaveFailureLogged;

        // The session reported something: the file loading, a position, a state.
        public bool Heard
        {
            get;
            set
            {
                field = value;
                if (value) _openOrGone.TrySetResult();
            }
        }

        // The player plays, by its last report. Unpaused is kept through the end of a file, for the one after it.
        public bool Runs;
        public bool Unpaused;
    }
}
