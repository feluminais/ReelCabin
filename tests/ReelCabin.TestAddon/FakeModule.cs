using System.Globalization;
using System.Text;
using ReelCabin.Addons;

namespace ReelCabin.TestAddon;

/// <summary>Behaves as <c>behaviour.txt</c> in its package says, and answers with what the app gave it.</summary>
public sealed class FakeModule : IQualityAddon, IRatingsAddon, IOtherMediaAddon
{
    private readonly Dictionary<RatingKey, Rating> _ratings = [];
    private readonly Dictionary<int, VideoGroup> _groups = [];
    private readonly Dictionary<int, OtherVideo> _videos = [];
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

    public Task<IReadOnlyList<Rating>> AllAsync(CancellationToken ct) => _behaviour == "unreadable-ratings"
        ? throw new AddonException(AddonError.Unreadable)
        : Task.FromResult<IReadOnlyList<Rating>>([.. File.Exists(RatingsFile) ? File.ReadAllLines(RatingsFile).Select(Parse) : []]);

    public Task SaveAsync(Rating rating, CancellationToken ct)
    {
        if (_behaviour == "throw-rate") throw new InvalidOperationException("The test module breaks.");
        if (_behaviour == "full-disk") throw new AddonException(AddonError.Unavailable);
        _ratings[rating.Key] = rating;
        return KeepAsync(ct);
    }

    public Task RemoveAsync(RatingKey key, CancellationToken ct)
    {
        _ratings.Remove(key);
        return KeepAsync(ct);
    }

    private string RatingsFile => Path.Combine(_host!.DataFolder, "ratings.txt");

    private Task KeepAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(_host!.DataFolder);
        return File.WriteAllLinesAsync(RatingsFile, _ratings.Values.Select(r => $"{r.Key.Kind},{r.Key.TitleId},{r.Value}"), ct);
    }

    private static Rating Parse(string line) => line.Split(',') is [var kind, var id, var value]
        ? new Rating(new RatingKey(Enum.Parse<RatedKind>(kind), int.Parse(id, CultureInfo.InvariantCulture)),
            int.Parse(value, CultureInfo.InvariantCulture), DateTimeOffset.UnixEpoch) { Name = "" }
        : throw new FormatException(line);

    public Task<OtherMediaShelf> ArrangeAsync(IReadOnlyList<OtherVideoFile> files, CancellationToken ct)
    {
        if (_behaviour == "throw-arrange") throw new InvalidOperationException("The test module breaks.");
        foreach (var file in files) _videos.TryAdd(file.Id, new OtherVideo(file.Id, $"Video {file.Id}"));
        return Task.FromResult(new OtherMediaShelf([.. _groups.Values], [.. _videos.Values]));
    }

    public Task RenameAsync(int fileId, string? name, CancellationToken ct) => EditAsync(fileId, v => v with { Name = name ?? $"Video {fileId}" });

    public Task SetPictureAsync(int fileId, VideoPicture? picture, CancellationToken ct) => EditAsync(fileId, v => v with { Picture = picture });

    public async Task<int> AddGroupAsync(string name, IReadOnlyList<int> fileIds, CancellationToken ct)
    {
        var number = _groups.Count + 1;
        _groups[number] = new VideoGroup(number, name);
        await MoveAsync(fileIds, number, ct);
        return number;
    }

    public async Task MoveAsync(IReadOnlyList<int> fileIds, int? groupId, CancellationToken ct)
    {
        foreach (var id in fileIds) await EditAsync(id, v => v with { GroupId = groupId });
    }

    public Task RenameGroupAsync(int groupId, string name, CancellationToken ct)
    {
        _groups[groupId] = _groups[groupId] with { Name = name };
        return Task.CompletedTask;
    }

    public Task SetGroupPictureAsync(int groupId, VideoPicture? picture, CancellationToken ct)
    {
        _groups[groupId] = _groups[groupId] with { Picture = picture };
        return Task.CompletedTask;
    }

    public Task RemoveGroupAsync(int groupId, CancellationToken ct)
    {
        _groups.Remove(groupId);
        foreach (var video in _videos.Values.Where(v => v.GroupId == groupId).ToList()) _videos[video.FileId] = video with { GroupId = null };
        return Task.CompletedTask;
    }

    private Task EditAsync(int fileId, Func<OtherVideo, OtherVideo> change)
    {
        if (!_videos.TryGetValue(fileId, out var video)) throw new AddonException(AddonError.NotOffered);
        _videos[fileId] = change(video);
        return Task.CompletedTask;
    }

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
