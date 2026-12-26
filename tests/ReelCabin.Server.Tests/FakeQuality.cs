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

    public List<FakeCopy> Copies { get; } = [];

    public Task<ISmallerCopy> CopyAsync(string path, string choice, CancellationToken ct)
    {
        if (Problem is { } problem) throw problem;

        var copy = new FakeCopy(path, choice);
        Copies.Add(copy);
        return Task.FromResult<ISmallerCopy>(copy);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>A copy that is ready when a test says so.</summary>
internal sealed class FakeCopy(string path, string choice) : ISmallerCopy
{
    public static readonly byte[] Bytes = [.. Enumerable.Range(0, 300_000).Select(i => (byte)(i % 251))];

    public (string Path, string Choice) Request { get; } = (path, choice);

    public SmallerCopyState State { get; set; }

    public double Done { get; set; } = 0.25;

    public string Extension => "mkv";

    public long Length => State == SmallerCopyState.Ready ? Bytes.Length : 0;

    public bool Disposed { get; private set; }

    /// <summary>Holds every read past the first 100,000 bytes up until it is set.</summary>
    public TaskCompletionSource? ReadsHang { get; set; }

    public async ValueTask<int> ReadAsync(long offset, Memory<byte> buffer, CancellationToken ct)
    {
        if (offset >= 100_000 && ReadsHang is { } hang) await hang.Task.WaitAsync(ct);

        var count = Math.Min(Math.Min(buffer.Length, 100_000), Bytes.Length - (int)offset);
        Bytes.AsMemory((int)offset, count).CopyTo(buffer);
        return count;
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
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
