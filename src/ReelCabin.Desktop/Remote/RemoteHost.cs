using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Playback;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Updates;

namespace ReelCabin.Desktop.Remote;

/// <summary>
/// Runs a viewer's background work, the counterpart of <see cref="AppHost"/>. <see cref="Start"/> returns at once: the
/// monitor connects on the thread pool, and the first connection loads the pages. Everything that can end a stream ends
/// the player here, because a player left without its stream goes on to report the file as finished.
/// </summary>
/// <param name="time">Times the grace after losing the server.</param>
/// <param name="reconnect">Opens the film in the built-in player again after a dropout. Without it, every broken stream ends its session.</param>
[SuppressMessage("Design", "CA1001", Justification = "A cancellation source with no timer or linked token holds nothing to release.")]
public sealed class RemoteHost(
    ActivityHub hub,
    ConnectionMonitor monitor,
    RemoteLibrary library,
    RemotePlaybackSource source,
    PlaybackService playback,
    StreamProxy proxy,
    ProgressOutbox outbox,
    TimeProvider time,
    UpdateChecker? updates = null,
    ViewerAccount? account = null,
    KeepAwake? awake = null,
    StreamReconnect? reconnect = null)
{
    private const string StreamStoppedEvent = "stream-stopped";
    private const string AccountChangedEvent = "account-changed";

    // A player can go on from its buffer through a short dropout, and the outbox catches up after, so a blip costs nothing.
    // A stream that breaks in that time is heard at once through StreamFailed.
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(60);

    private readonly CancellationTokenSource _stopping = new();
    private readonly Lock _graceGate = new();
    private ITimer? _grace;
    private bool _noGrace;
    private Task _watching = Task.CompletedTask;

    /// <summary>A film can't go on, and why. On the thread that found out, before the player ends.</summary>
    public event Action<ApiErrorCode>? GaveUp;

    /// <summary>Call once, from the UI thread, after the window was created.</summary>
    public void Start()
    {
        // TMDB answers through the owner's key, so the status bar has nothing to ask a viewer for.
        hub.SetKeyState(KeyState.Ok);

        proxy.StreamFailed += OnStreamFailed;
        monitor.EventReceived += OnEvent;
        monitor.Changed += OnConnectionChanged;
        playback.ProgressChanged += OnProgressChanged;

        updates?.Start();
        awake?.Start(playback, sharing: null);
        outbox.Start();
        _watching = Task.Run(() => monitor.RunAsync(_stopping.Token));
    }

    /// <summary>
    /// Saves the position and closes the player while its stream still works, since a player that sees a drop saves the
    /// file's whole length. Then the proxy, the monitor, and last the outbox with that position. A failed stream is still
    /// heard until the proxy has gone. The caller bounds the wait.
    /// </summary>
    public async Task StopAsync()
    {
        awake?.Stop();
        lock (_graceGate)
        {
            _noGrace = true;
            _grace?.Dispose();
            _grace = null;
        }

        playback.ProgressChanged -= OnProgressChanged;
        await playback.DisposeAsync().ConfigureAwait(false);
        await proxy.DisposeAsync().ConfigureAwait(false);

        proxy.StreamFailed -= OnStreamFailed;
        monitor.EventReceived -= OnEvent;
        monitor.Changed -= OnConnectionChanged;
        await _stopping.CancelAsync().ConfigureAwait(false);
        await _watching.ConfigureAwait(false); // never throws: the monitor catches everything

        await outbox.DisposeAsync().ConfigureAwait(false);
        if (updates is not null) await updates.DisposeAsync().ConfigureAwait(false);
    }

    // On the raiser's thread, not the UI's: the session must stop listening before the stream's failure can reach the
    // player, or its claim to have finished the file gets in first.
    private void OnStreamFailed(int fileId, string url, ApiErrorCode code)
    {
        if (code == ApiErrorCode.Unreachable && reconnect?.TryTake(fileId, url, GiveUp) == true) return;
        GiveUp(code);

        void GiveUp(ApiErrorCode problem)
        {
            GaveUp?.Invoke(problem);
            _ = playback.AbandonAsync(fileId, url, source.ReasonFor(problem, fileId));
        }
    }

    // Paused players don't read, so without this one hears nothing until they press play.
    private void OnEvent(ServerEvent happened)
    {
        if (happened.Name == StreamStoppedEvent) Abandon(ApiErrorCode.StreamStopped);
        else if (happened.Name == AccountChangedEvent) _ = Task.Run(SyncAccountAsync);
    }

    // Only the monitor's own state counts here. A slow request doesn't change it, so it can't cost a viewer the player.
    private void OnConnectionChanged()
    {
        var state = monitor.State;
        hub.SetOnline(state == ConnectionState.Connected);
        if (state == ConnectionState.Unreachable)
        {
            StartGrace();
        }
        else if (state == ConnectionState.Connected)
        {
            EndGrace();
            _ = Task.Run(SendProgressAsync);
            _ = Task.Run(SyncAccountAsync);
        }
    }

    private async Task SyncAccountAsync()
    {
        if (account is null) return;

        try
        {
            await account.SyncAsync(_stopping.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException)
        {
            Debug.Assert(_stopping.IsCancellationRequested, "Only stopping cancels account sync.");
        }
        catch (Exception e)
        {
            Trace.TraceWarning($"Syncing account details failed: {e.GetType().Name}");
        }
    }

    // Only the first loss arms it. A Retry that fails reports Unreachable again, and that must not push the end back.
    private void StartGrace()
    {
        lock (_graceGate)
        {
            if (!_noGrace) _grace ??= time.CreateTimer(_ => OnGraceOver(), null, Grace, Timeout.InfiniteTimeSpan);
        }
    }

    private void EndGrace()
    {
        lock (_graceGate)
        {
            _grace?.Dispose();
            _grace = null;
        }
    }

    // The server can return in the moment before this runs.
    private void OnGraceOver()
    {
        EndGrace();
        if (monitor.State != ConnectionState.Connected) Abandon(ApiErrorCode.Unreachable);
    }

    private void Abandon(ApiErrorCode problem)
    {
        GaveUp?.Invoke(problem);
        _ = playback.AbandonCurrentAsync(source.ReasonFor(problem));
    }

    private void OnProgressChanged() => _ = Task.Run(SendProgressAsync);

    /// <summary>The pages show what the server says, so they reload only once it has what this PC was holding.</summary>
    private async Task SendProgressAsync()
    {
        try
        {
            await outbox.FlushAsync(_stopping.Token).ConfigureAwait(false);
            if (monitor.State == ConnectionState.Connected) library.NotifyChanged();
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException)
        {
            Debug.Assert(_stopping.IsCancellationRequested, "Only stopping ends a send this way.");
        }
    }
}
