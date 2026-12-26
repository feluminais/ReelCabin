using ReelCabin.Addons;

namespace ReelCabin.Server.Tests;

/// <summary>A quality module that converts nothing: each part is its own number, over and over.</summary>
internal sealed class FakeQuality : IQualityAddon
{
    public const int Parts = 5;
    public const int PartBytes = 200_000;

    private readonly List<FakePlayback> _playbacks = [];

    public static QualitySource Film { get; } = new(2160, 18_400_000, [new("1080p", 1080, 8_000_000), new("720p", 720, 4_000_000)]);

    public QualitySource? Source { get; set; } = Film;

    /// <summary>Held up by a test, as by a drive that is spinning up.</summary>
    public TaskCompletionSource? InspectionHangs { get; set; }

    public int Inspections { get; private set; }

    /// <summary>What the next call throws.</summary>
    public Exception? Problem { get; set; }

    public IReadOnlyList<FakePlayback> Playbacks
    {
        get
        {
            lock (_playbacks) return [.. _playbacks];
        }
    }

    public ReadOnlyMemory<byte> SpeedTestData { get; set; } = new byte[64 * 1024];

    public Task StartAsync(IAddonHost host, CancellationToken ct) => Task.CompletedTask;

    public async Task<QualitySource?> InspectAsync(string path, CancellationToken ct)
    {
        Inspections++;
        if (Problem is { } problem) throw problem;
        if (InspectionHangs is { } hangs) await hangs.Task.WaitAsync(ct);
        return Source;
    }

    public Task<IQualityPlayback> OpenAsync(QualityRequest request, CancellationToken ct)
    {
        if (Problem is { } problem) throw problem;

        var playback = new FakePlayback(request);
        lock (_playbacks) _playbacks.Add(playback);
        return Task.FromResult<IQualityPlayback>(playback);
    }

    public Task<ISmallerCopy> CopyAsync(string path, string choice, CancellationToken ct) => throw new NotSupportedException();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class FakePlayback(QualityRequest request) : IQualityPlayback
{
    public QualityRequest Request { get; } = request;

    public int Rested { get; private set; }

    public bool Disposed { get; private set; }

    public int PartsAsked { get; private set; }

    /// <summary>Holds every part up until it is set.</summary>
    public TaskCompletionSource? PartsHang { get; set; }

    public string Playlist => "#EXTM3U\n#EXT-X-MAP:URI=\"init.mp4\"\n#EXTINF:4,\n0.m4s\n#EXT-X-ENDLIST\n";

    public IReadOnlyList<QualitySubtitle> Subtitles { get; } = [new("ass", "eng", "Signs", true, false), new("srt", "ukr", null, false, false)];

    public Task<ReadOnlyMemory<byte>> InitAsync(CancellationToken ct) => Task.FromResult<ReadOnlyMemory<byte>>(new byte[] { 1, 2, 3 });

    public async Task<ReadOnlyMemory<byte>?> PartAsync(int number, CancellationToken ct)
    {
        PartsAsked++;
        if (PartsHang is { } hang) await hang.Task.WaitAsync(ct);
        // Not as "? :", where null would turn into an empty part.
        if (number >= FakeQuality.Parts) return null;

        return new ReadOnlyMemory<byte>([.. Enumerable.Repeat((byte)number, FakeQuality.PartBytes)]);
    }

    public Task<ReadOnlyMemory<byte>?> SubtitleAsync(int number, CancellationToken ct) => Task.FromResult<ReadOnlyMemory<byte>?>(new byte[] { 9, (byte)number });

    public void Rest() => Rested++;

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
}
