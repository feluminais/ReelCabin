using System.Diagnostics;
using Windows.Media;
using Windows.Storage;
using Windows.Storage.Streams;

namespace ReelCabin.Desktop.Player;

/// <summary>What Windows shows of the film, beside the volume and on the lock screen.</summary>
/// <param name="Title">The film or the show.</param>
/// <param name="Line">The episode. Null for a film.</param>
/// <param name="Picture">A file with its picture. Null for none.</param>
/// <param name="Plays">False while it is paused.</param>
/// <param name="HasNext">The next episode can be played.</param>
public sealed record MediaKeysLook(string Title, string? Line, string? Picture, bool Plays, bool HasNext);

public enum MediaKeyPress { Play, Pause, Next }

/// <summary>The media keys, which work from any window while a film is open.</summary>
public interface IMediaKeys : IDisposable
{
    /// <summary>On any thread.</summary>
    event Action<MediaKeyPress>? Pressed;

    /// <summary>Takes the keys and says what plays, or gives them back with null. Returns at once.</summary>
    void Show(MediaKeysLook? look);
}

/// <summary>
/// The keys as Windows gives them to one window. Windows answers each call from another process, so they run one after the
/// other on the thread pool.
/// </summary>
public sealed class WindowsMediaKeys(nint window) : IMediaKeys
{
    private readonly Lock _gate = new();
    private Task _last = Task.CompletedTask;
    private MediaKeysLook? _shown;
    private SystemMediaTransportControls? _controls;

    public event Action<MediaKeyPress>? Pressed;

    public void Show(MediaKeysLook? look)
    {
        lock (_gate)
        {
            if (look == _shown) return;
            var before = _shown;
            _shown = look;
            _last = _last.ContinueWith(_ => ApplyAsync(before, look), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
        }
    }

    public void Dispose() => Show(null);

    private async Task ApplyAsync(MediaKeysLook? before, MediaKeysLook? look)
    {
        try
        {
            if (look is null)
            {
                if (_controls is not { } used) return;
                used.PlaybackStatus = MediaPlaybackStatus.Closed;
                used.DisplayUpdater.ClearAll();
                used.DisplayUpdater.Update();
                used.IsEnabled = false;
                return;
            }

            if (_controls is not { } controls)
            {
                _controls = controls = SystemMediaTransportControlsInterop.GetForWindow(window);
                controls.ButtonPressed += OnPressed;
            }

            controls.IsEnabled = controls.IsPlayEnabled = controls.IsPauseEnabled = true;
            controls.IsNextEnabled = look.HasNext;
            controls.PlaybackStatus = look.Plays ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
            if (before is not null && (before.Title, before.Line, before.Picture) == (look.Title, look.Line, look.Picture)) return;

            var shown = controls.DisplayUpdater;
            shown.ClearAll();
            shown.Type = MediaPlaybackType.Video;
            shown.VideoProperties.Title = look.Title;
            shown.VideoProperties.Subtitle = look.Line ?? "";
            if (look.Picture is { } picture) shown.Thumbnail = RandomAccessStreamReference.CreateFromFile(await StorageFile.GetFileFromPathAsync(picture));
            shown.Update();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // A Windows without its media parts (the N editions) plays the film all the same.
            Trace.TraceWarning($"The media keys didn't take the film: {e.GetType().Name}: {e.Message}");
        }
    }

    private void OnPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs e)
    {
        MediaKeyPress? press = e.Button switch
        {
            SystemMediaTransportControlsButton.Play => MediaKeyPress.Play,
            SystemMediaTransportControlsButton.Pause => MediaKeyPress.Pause,
            SystemMediaTransportControlsButton.Next => MediaKeyPress.Next,
            _ => null,
        };
        if (press is { } known) Pressed?.Invoke(known);
    }
}
