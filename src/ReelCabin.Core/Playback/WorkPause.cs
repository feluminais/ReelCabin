namespace ReelCabin.Core.Playback;

/// <summary>
/// Holds the app's own work back while a player plays, so the film gets the processor, the drive and the connection. Work
/// that nobody waits for asks here between two pieces of it. It goes on while the film is paused, and after it.
/// </summary>
public sealed class WorkPause
{
    private readonly Lock _gate = new();
    private PlaybackService? _playback;
    private TaskCompletionSource? _over;

    /// <summary>Holds work back whenever this service plays, from now on.</summary>
    public void Follow(PlaybackService playback)
    {
        lock (_gate) _playback = playback;
        playback.PlayingChanged += Update;
        Update();
    }

    /// <summary>Completes at once, or when nothing plays any more.</summary>
    public Task WaitAsync(CancellationToken ct)
    {
        Task over;
        lock (_gate) over = _over?.Task ?? Task.CompletedTask;
        return over.WaitAsync(ct);
    }

    // Read under the lock, so events that cross on two threads end in the state that is true.
    private void Update()
    {
        lock (_gate)
        {
            if (_playback is { IsPlaying: true })
            {
                _over ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            else
            {
                _over?.TrySetResult();
                _over = null;
            }
        }
    }
}
