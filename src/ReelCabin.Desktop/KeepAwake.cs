using ReelCabin.Core.Playback;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Sharing;
using ReelCabin.Server;

namespace ReelCabin.Desktop;

/// <summary>
/// Holds the PC awake while one of the cases chosen in <see cref="KeepAwakeSettings"/> applies, and lets go as soon as
/// none does. <see cref="StreamRegistry"/> reports its streams as holds. Only sleep is held back: the players keep the
/// screen on themselves while a video plays, and <see cref="Player.FilmHost"/> does for the built-in one.
/// </summary>
public sealed class KeepAwake : ISleepBlocker
{
    private readonly SettingsStore _settings;
    private readonly ISleepBlocker _windows;
    private readonly Lock _gate = new();
    private KeepAwakeSettings _chosen;
    private PlaybackService? _playback;
    private SharingController? _sharing;
    private bool _streaming;
    private bool _stopped;
    private bool _held;

    /// <param name="settings">Holds the chosen cases. A change applies at once.</param>
    /// <param name="windows">What keeps the PC awake.</param>
    public KeepAwake(SettingsStore settings, ISleepBlocker windows)
    {
        _settings = settings;
        _windows = windows;
        _chosen = settings.Load().KeepAwake;
        settings.Changed += OnSettingsChanged;
    }

    /// <summary>The app is open from here, with or without a window.</summary>
    /// <param name="playback">Says whether a player plays.</param>
    /// <param name="sharing">Says whether sharing is on. Null on a viewer's PC, which shares nothing.</param>
    public void Start(PlaybackService playback, SharingController? sharing)
    {
        lock (_gate) (_playback, _sharing) = (playback, sharing);
        playback.PlayingChanged += Update;
        if (sharing is not null) sharing.Changed += Update;
        Update();
    }

    /// <summary>The app is closing: lets go for good.</summary>
    public void Stop()
    {
        _settings.Changed -= OnSettingsChanged;
        if (_playback is { } playback) playback.PlayingChanged -= Update;
        if (_sharing is { } sharing) sharing.Changed -= Update;
        lock (_gate) _stopped = true;
        Update();
    }

    /// <summary>The first stream started.</summary>
    void ISleepBlocker.Hold() => SetStreaming(true);

    /// <summary>The last stream ended.</summary>
    void ISleepBlocker.Release() => SetStreaming(false);

    private void SetStreaming(bool streaming)
    {
        lock (_gate) _streaming = streaming;
        Update();
    }

    private void OnSettingsChanged(AppSettings settings)
    {
        lock (_gate) _chosen = settings.KeepAwake;
        Update();
    }

    // Everything is read again under the lock, so events that cross on two threads end in the state that is true.
    private void Update()
    {
        lock (_gate)
        {
            var hold = !_stopped
                && ((_chosen.Streaming && _streaming)
                    || (_chosen.Sharing && _sharing is { Status: SharingStatus.On })
                    || (_chosen.Playback && _playback is { IsPlaying: true })
                    || (_chosen.AppOpen && _playback is not null));
            if (hold == _held) return;

            _held = hold;
            if (hold) _windows.Hold();
            else _windows.Release();
        }
    }
}
