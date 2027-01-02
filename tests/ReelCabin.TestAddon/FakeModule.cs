using System.Text;
using ReelCabin.Addons;

namespace ReelCabin.TestAddon;

/// <summary>Behaves as <c>behaviour.txt</c> in its package says, and answers with what the app gave it.</summary>
public sealed class FakeModule : IQualityAddon
{
    private IAddonHost? _host;
    private string _behaviour = "";

    public ReadOnlyMemory<byte> SpeedTestData => Encoding.UTF8.GetBytes(_host?.Option("greeting") ?? "");

    public async Task StartAsync(IAddonHost host, CancellationToken ct)
    {
        _host = host;
        _behaviour = await File.ReadAllTextAsync(Path.Combine(host.Folder, "behaviour.txt"), ct);
        if (_behaviour == "throw-start") throw new InvalidOperationException("The test module does not start.");
        if (_behaviour == "hang-start") await Task.Delay(Timeout.Infinite, CancellationToken.None);
        Directory.CreateDirectory(host.TempFolder);
        await File.WriteAllTextAsync(Path.Combine(host.TempFolder, "left-behind.txt"), "", ct);
    }

    public Task<QualitySource?> InspectAsync(string path, CancellationToken ct) => _behaviour switch
    {
        "throw-inspect" => throw new InvalidOperationException("The test module breaks."),
        "known-problem" => throw new AddonException(AddonError.Unreadable),
        _ => Task.FromResult<QualitySource?>(new QualitySource(1080, 9_000_000, [new QualityChoice("720p", 720, 4_000_000)])),
    };

    public Task<IQualityPlayback> OpenAsync(QualityRequest request, CancellationToken ct) =>
        Task.FromResult<IQualityPlayback>(new BrokenPlayback());

    public Task<ISmallerCopy> CopyAsync(string path, string choice, CancellationToken ct) => _behaviour == "throw-copy-state"
        ? Task.FromResult<ISmallerCopy>(new BrokenCopy())
        : throw new AddonException(AddonError.Busy);

    public async ValueTask DisposeAsync()
    {
        if (_behaviour == "throw-dispose") throw new InvalidOperationException("The test module does not stop.");
        if (_behaviour == "slow-stop") await Task.Delay(300);
        if (_host is { } host) await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(host.TempFolder)!, "stopped.txt"), "");
    }

    private sealed class BrokenCopy : ISmallerCopy
    {
        public SmallerCopyState State => throw new InvalidOperationException("The test copy breaks.");

        public double Done => 0;

        public string Extension => "mkv";

        public long Length => 0;

        public ValueTask<int> ReadAsync(long offset, Memory<byte> buffer, CancellationToken ct) => ValueTask.FromResult(0);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class BrokenPlayback : IQualityPlayback
    {
        public string Playlist => "";

        public IReadOnlyList<QualitySubtitle> Subtitles => [];

        public Task<ReadOnlyMemory<byte>> InitAsync(CancellationToken ct) => Task.FromResult(ReadOnlyMemory<byte>.Empty);

        public Task<ReadOnlyMemory<byte>?> PartAsync(int number, CancellationToken ct) =>
            throw new InvalidOperationException("The test stream breaks.");

        public Task<ReadOnlyMemory<byte>?> SubtitleAsync(int number, CancellationToken ct) =>
            Task.FromResult<ReadOnlyMemory<byte>?>(null);

        public void Rest()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
