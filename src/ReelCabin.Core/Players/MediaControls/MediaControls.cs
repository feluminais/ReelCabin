using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Media.Control;

namespace ReelCabin.Core.Players.MediaControls;

/// <summary>What an app publishes through Windows media controls at one moment.</summary>
/// <param name="Open">A file is open: the app says it is playing or paused.</param>
/// <param name="Title">
/// The app's name for the file, never a path: its file name without the extension, or in Media Player the title tag
/// of a file that has one.
/// </param>
/// <param name="Position">Where the app was when it last told Windows, which it does every few seconds.</param>
/// <param name="Length">The length of the file. Zero while the app does not know it.</param>
/// <param name="Update">Identifies the moment <paramref name="Position"/> is from. A later moment has a larger value.</param>
/// <param name="Age">How long ago that moment was.</param>
public sealed record MediaControlsState(bool Open, bool Playing, string Title, TimeSpan Position, TimeSpan Length, long Update, TimeSpan Age);

/// <summary>Windows media controls, for one app at a time: the app is named by its app user model id.</summary>
public interface IMediaControls
{
    /// <summary>What the app publishes now. Null when it publishes nothing (it is closed, or has no file).</summary>
    Task<MediaControlsState?> ReadAsync(string appId, CancellationToken ct);

    /// <summary>False when the app did not take it.</summary>
    Task<bool> PlayAsync(string appId, CancellationToken ct);

    /// <inheritdoc cref="PlayAsync"/>
    Task<bool> PauseAsync(string appId, CancellationToken ct);

    /// <inheritdoc cref="PlayAsync"/>
    Task<bool> SeekAsync(string appId, TimeSpan at, CancellationToken ct);
}

/// <summary>The real <see cref="IMediaControls"/>, over <see cref="GlobalSystemMediaTransportControlsSessionManager"/>.</summary>
public sealed class WindowsMediaControls : IMediaControls
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;

    public static WindowsMediaControls Shared { get; } = new();

    public async Task<MediaControlsState?> ReadAsync(string appId, CancellationToken ct)
    {
        try
        {
            if (await FindAsync(appId, ct).ConfigureAwait(false) is not { } session) return null;

            var info = session.GetPlaybackInfo();
            var timeline = session.GetTimelineProperties();
            var media = await session.TryGetMediaPropertiesAsync().AsTask(ct).ConfigureAwait(false);
            if (info is null || timeline is null) return null;

            var status = info.PlaybackStatus;
            return new MediaControlsState(
                status is GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing or GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused,
                status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                media?.Title ?? "",
                timeline.Position,
                timeline.EndTime - timeline.StartTime,
                timeline.LastUpdatedTime.UtcTicks,
                DateTimeOffset.UtcNow - timeline.LastUpdatedTime);
        }
        catch (Exception e) when (IsAppGone(e))
        {
            return null;
        }
    }

    public Task<bool> PlayAsync(string appId, CancellationToken ct) =>
        SendAsync(appId, session => session.TryPlayAsync().AsTask(ct), ct);

    public Task<bool> PauseAsync(string appId, CancellationToken ct) =>
        SendAsync(appId, session => session.TryPauseAsync().AsTask(ct), ct);

    public Task<bool> SeekAsync(string appId, TimeSpan at, CancellationToken ct) =>
        SendAsync(appId, session => session.TryChangePlaybackPositionAsync(at.Ticks).AsTask(ct), ct);

    private async Task<bool> SendAsync(string appId, Func<GlobalSystemMediaTransportControlsSession, Task<bool>> send, CancellationToken ct)
    {
        try
        {
            return await FindAsync(appId, ct).ConfigureAwait(false) is { } session && await send(session).ConfigureAwait(false);
        }
        catch (Exception e) when (IsAppGone(e))
        {
            return false;
        }
    }

    private async Task<GlobalSystemMediaTransportControlsSession?> FindAsync(string appId, CancellationToken ct)
    {
        // Two first callers at once each get a manager. Either one serves.
        var manager = _manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask(ct).ConfigureAwait(false);
        foreach (var session in manager.GetSessions())
        {
            if (string.Equals(session.SourceAppUserModelId, appId, StringComparison.OrdinalIgnoreCase)) return session;
        }

        return null;
    }

    // An app that closes while it is asked answers with a COM error.
    private static bool IsAppGone(Exception e)
    {
        if (e is not (COMException or InvalidOperationException or InvalidCastException)) return false;

        Trace.TraceInformation($"Media controls: {e.GetType().Name}: {e.Message}");
        return true;
    }
}

/// <summary>
/// Where the player is between the moments it tells Windows, which lie about five seconds apart: the last position it
/// gave, plus the time it has played since.
/// </summary>
public sealed class TimelineClock(TimeProvider time)
{
    private readonly Lock _gate = new();
    private long _seenUpdate = long.MinValue;
    private TimeSpan _anchor;
    private long _anchorStamp;
    private bool _running;

    /// <summary>Takes one reading and gives the position now, within the file.</summary>
    public TimeSpan Observe(MediaControlsState state)
    {
        lock (_gate)
        {
            var now = time.GetTimestamp();
            if (state.Update > _seenUpdate)
            {
                // The player said where it is. It did so a moment ago, and has played on since if it plays now.
                _seenUpdate = state.Update;
                _anchor = state.Playing && state.Age > TimeSpan.Zero ? state.Position + state.Age : state.Position;
                (_anchorStamp, _running) = (now, state.Playing);
            }
            else if (state.Playing != _running)
            {
                // It paused or went on without saying where. This look is the best guess at when.
                (_anchor, _anchorStamp, _running) = (At(now), now, state.Playing);
            }

            var at = At(now);
            return at < TimeSpan.Zero ? TimeSpan.Zero : state.Length > TimeSpan.Zero && at > state.Length ? state.Length : at;
        }
    }

    /// <summary>
    /// The session moved the player to <paramref name="at"/>. What the player told Windows before <paramref name="update"/>
    /// no longer counts. A player that is paused may not tell Windows about the jump at all.
    /// </summary>
    public void Moved(TimeSpan at, long update)
    {
        lock (_gate)
        {
            (_anchor, _anchorStamp) = (at, time.GetTimestamp());
            if (update > _seenUpdate) _seenUpdate = update;
        }
    }

    private TimeSpan At(long now) => _running ? _anchor + time.GetElapsedTime(_anchorStamp, now) : _anchor;
}
