using System.Collections.Concurrent;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;

namespace ReelCabin.Core.Remote;

/// <summary>
/// Poster files kept on disk for a viewer, fetched from the server once and read from disk after that. It has the shape
/// of <c>ImageCache</c> and keeps its files in a folder of its own, so nothing here mixes with images this PC fetched itself.
/// </summary>
/// <param name="client">The server to fetch from.</param>
/// <param name="imagesDir">The images folder (<c>AppPaths.ImagesDir</c>). The cache lives in a folder below it.</param>
/// <param name="time">The clock, or null for the real one.</param>
/// <param name="hub">Told while the folder can't be written to.</param>
/// <param name="maxFolderBytes">
/// Past this the oldest files are deleted, down to four fifths of it. Every file here can be fetched again, and a large
/// library seen at both poster sizes would otherwise stay on the viewer's disk for good.
/// </param>
public sealed class RemoteImages(
    ApiClient client, string imagesDir, TimeProvider? time = null, ActivityHub? hub = null, long maxFolderBytes = 2L * 1024 * 1024 * 1024)
{
    // The server answers 404 for "TMDB can't be reached right now" as well, so a miss is only remembered for a while.
    private static readonly TimeSpan MissMemory = TimeSpan.FromMinutes(5);

    private const int MaxBytes = 10 * 1024 * 1024;
    private const int MaxRememberedMisses = 1_000;

    // The folder is measured on the first new file, so a folder that was full already shrinks, and then this often.
    private const int MeasureEvery = 200;

    private int _newFiles = -1;

    private readonly string _dir = Path.GetFullPath(Path.Combine(imagesDir, "remote"));
    private readonly ConcurrentDictionary<string, Lazy<Task<string?>>> _downloads = new();
    private readonly ConcurrentDictionary<string, long> _failed = new();
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly PosterWrites _writes = new(hub, Path.GetFullPath(Path.Combine(imagesDir, "remote")), time ?? TimeProvider.System);

    /// <summary>
    /// The local file for a TMDB poster path such as <c>/abc123.jpg</c>, fetching it when it is missing and the server can
    /// be reached. Returns null when the file is missing and can't be had now: the server is out of reach, it has no such
    /// image (not asked again for five minutes), the folder refused a write (nothing is fetched for a minute, and the
    /// activity log says so), or the path is not a plain TMDB file name. Cancelling stops the wait, not a
    /// fetch other callers share.
    /// </summary>
    /// <param name="width">342 or 780 for a poster, 300 for an episode still, 185 for a person's photo.</param>
    public async Task<string?> GetAsync(string posterPath, int width, CancellationToken ct)
    {
        if (width == ImageCache.OriginalWidth) width = 780; // the largest the server hands out
        if (width is not (185 or 300 or 342 or 780)) throw new ArgumentOutOfRangeException(nameof(width), width, "Only 185, 300, 342 and 780 are cached.");

        if (FileNameOf(posterPath) is not { } file) return null;

        var name = $"w{width}{file}";
        var path = Path.GetFullPath(Path.Combine(_dir, name));

        // The name is checked already. This holds the line if that ever changes.
        if (!path.StartsWith(_dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return null;

        if (File.Exists(path)) return path;
        if (RecentlyMissed(name) || _writes.Paused) return null;

        // One fetch per file, shared by everyone who asks meanwhile, and not tied to the first caller's token.
        var created = new Lazy<Task<string?>>(() => FetchAsync(name, file, width, path), LazyThreadSafetyMode.ExecutionAndPublication);
        var entry = _downloads.GetOrAdd(name, created);
        if (ReferenceEquals(entry, created))
        {
            _ = entry.Value.ContinueWith(
                _ => _downloads.TryRemove(new KeyValuePair<string, Lazy<Task<string?>>>(name, entry)),
                TaskScheduler.Default);
        }

        return await entry.Value.WaitAsync(ct).ConfigureAwait(false);
    }

    private async Task<string?> FetchAsync(string name, string file, int width, string path)
    {
        await Task.Yield();

        if (File.Exists(path)) return path;

        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            try
            {
                Directory.CreateDirectory(_dir);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _writes.Failed(e);
                return null;
            }

            var bytes = await client.GetBytesAsync($"images/{width}/{file}", MaxBytes, CancellationToken.None).ConfigureAwait(false);
            try
            {
                await File.WriteAllBytesAsync(temp, bytes).ConfigureAwait(false);

                // A crash before this line leaves only the temp file, never a half image under the final name.
                File.Move(temp, path, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _writes.Failed(e);
                return null;
            }

            _writes.Worked();
            if (Interlocked.Increment(ref _newFiles) % MeasureEvery == 0) MakeRoom(keep: path);
            return path;
        }
        catch (ApiException e) when (e.Code == ApiErrorCode.NotFound)
        {
            if (_failed.Count >= MaxRememberedMisses) _failed.Clear();
            _failed[name] = _time.GetTimestamp();
            return null;
        }
        catch (Exception e) when (e is ServerUnreachableException or ApiException or IdentityChangedException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
        finally
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A leftover temp file is harmless. Nothing reads it.
            }
        }
    }

    // A file a card is reading right now can't be deleted on Windows. It stays and goes on a later round.
    private void MakeRoom(string keep)
    {
        try
        {
            var files = new DirectoryInfo(_dir).GetFiles("*", SearchOption.TopDirectoryOnly);
            var size = files.Sum(f => f.Length);
            if (size <= maxFolderBytes) return;

            var target = maxFolderBytes / 5 * 4;
            foreach (var file in files.OrderBy(f => f.LastWriteTimeUtc))
            {
                if (size <= target) break;
                if (file.FullName.Equals(keep, StringComparison.OrdinalIgnoreCase)) continue;

                try
                {
                    var length = file.Length;
                    file.Delete();
                    size -= length;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // In use, or gone already.
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The folder can't be listed now. The next round measures it again.
        }
    }

    private bool RecentlyMissed(string name)
    {
        if (!_failed.TryGetValue(name, out var at)) return false;
        if (_time.GetElapsedTime(at) < MissMemory) return true;

        _failed.TryRemove(name, out _);
        return false;
    }

    // The path comes over the network, so it must be "/" and one plain TMDB file name before it goes into a file name.
    private static string? FileNameOf(string posterPath) =>
        posterPath is ['/', .. var file] && TmdbImageName.IsValid(file) ? file : null;
}
