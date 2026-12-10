using ReelCabin.Core.Activity;

namespace ReelCabin.Core.Metadata;

/// <summary>
/// What a poster folder that refuses writes means for the caches that fill it: one entry in the activity log while it
/// lasts, and a pause, so the cards on screen don't each fetch a picture that can't be kept.
/// </summary>
/// <param name="hub">Where the entry goes. Null says nothing.</param>
/// <param name="folder">The folder the posters are written to, named in the entry.</param>
/// <param name="time">The clock.</param>
internal sealed class PosterWrites(ActivityHub? hub, string folder, TimeProvider time)
{
    /// <summary>How long after a failed write no poster is fetched.</summary>
    public static readonly TimeSpan Pause = TimeSpan.FromMinutes(1);

    // Both caches write posters, and a PC runs one of them.
    private const string Key = "posters-unsaved";

    private readonly Lock _gate = new();
    private long _failedAt;
    private bool _failed;

    /// <summary>True for <see cref="Pause"/> after a write failed. The first fetch after it tries the folder again.</summary>
    public bool Paused
    {
        get
        {
            lock (_gate) return _failed && time.GetElapsedTime(_failedAt) < Pause;
        }
    }

    public void Failed(Exception e)
    {
        lock (_gate) (_failed, _failedAt) = (true, time.GetTimestamp());

        hub?.Log(
            ActivityLevel.Warning,
            $"Couldn't save posters: {e.Message}",
            $"Check that you can write to {folder} and that its disk has free space. The next try is in a minute.",
            Key);
    }

    public void Worked()
    {
        lock (_gate)
        {
            if (!_failed) return;
            _failed = false;
        }

        hub?.Resolve(Key);
    }
}
