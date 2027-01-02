using Avalonia.Threading;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Playback;
using ReelCabin.Core.Players;

namespace ReelCabin.Desktop.ViewModels;

public sealed record TrackStart(string PlayerId, PlaybackTracks Tracks);

/// <summary>
/// Starts files in the player for every page and answers a launch-only player's "did you finish?" question. Starting
/// runs on the thread pool (finding the player and the file can touch a slow drive), and a start while another one is
/// still starting is ignored, so a double click opens one player. A start lasts until the player is open, so the pressed
/// button stays disabled until then. Meanwhile the same start again is ignored, and another file or player takes over.
/// </summary>
public sealed class PlaybackLauncher
{
    private readonly IPlaybackService _playback;
    private readonly ActivityHub _hub;
    private readonly Func<string, Task<bool?>> _askFinished;
    private readonly Func<Task<TrackStart?>>? _chooseTracks;
    private int _starting;

    // The start whose player is not open yet. Used on the UI thread only.
    private Start? _opening;

    /// <param name="askFinished">Shows "Did you finish ...?" and answers yes or no. Null when the viewer closed it without answering.</param>
    public PlaybackLauncher(IPlaybackService playback, ActivityHub hub, Func<string, Task<bool?>> askFinished,
        Func<Task<TrackStart?>>? chooseTracks = null)
    {
        _playback = playback;
        _hub = hub;
        _askFinished = askFinished;
        _chooseTracks = chooseTracks;
        playback.AskFinished += OnAskFinished;
    }

    /// <summary>Call on the UI thread. Resumes the file where the viewer left it, or starts from the beginning when <paramref name="fromStart"/> is set. A failed start is logged, not thrown.</summary>
    /// <param name="playerId">The player for this one start. Null for the chosen one.</param>
    public Task PlayAsync(int fileId, string? playerId = null, bool fromStart = false) =>
        PlayAsync(fileId, playerId, prompt: false, fromStart);

    public Task PlayWithTracksAsync(int fileId) => PlayAsync(fileId, playerId: null, prompt: true, fromStart: false);

    /// <summary>Call on the UI thread. Opens the file to see what it is, keeping no progress (see <see cref="IPlaybackService.PreviewAsync"/>).</summary>
    public Task PreviewAsync(int fileId) => StartAsync(new Start(fileId, null, FromStart: true, Preview: true),
        () => Task.Run(() => _playback.PreviewAsync(fileId, CancellationToken.None)));

    private Task PlayAsync(int fileId, string? playerId, bool prompt, bool fromStart) =>
        StartAsync(new Start(fileId, playerId, fromStart, Preview: false), async () =>
    {
        TrackStart? choice = null;
        if (prompt)
        {
            if (_chooseTracks is null) return;
            choice = await _chooseTracks();
            if (choice is null) return;
        }

        await Task.Run(() => _playback.PlayAsync(fileId, fromStart, CancellationToken.None,
            choice?.PlayerId ?? playerId, choice?.Tracks));
    });

    private async Task StartAsync(Start what, Func<Task> start)
    {
        if (what == _opening || Interlocked.CompareExchange(ref _starting, 1, 0) != 0) return;

        try
        {
            try
            {
                await start();
                _opening = what;
            }
            finally
            {
                Volatile.Write(ref _starting, 0);
            }

            await _playback.WaitUntilOpenAsync(CancellationToken.None);
        }
        catch (Exception e)
        {
            _hub.Log(ActivityLevel.Error, $"Couldn't start playback: {e.Message}");
        }
        finally
        {
            if (ReferenceEquals(_opening, what)) _opening = null; // another start may have taken over
        }
    }

    // The service names the file that was playing. Raised on a player thread.
    private void OnAskFinished(int fileId, string title)
    {
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                if (await _askFinished(title) is { } finished) await Task.Run(() => _playback.AnswerFinished(fileId, finished));
            }
            catch (Exception e)
            {
                _hub.Log(ActivityLevel.Warning, $"Couldn't save your answer: {e.Message}");
            }
        });
    }

    private sealed record Start(int FileId, string? PlayerId, bool FromStart, bool Preview);
}
