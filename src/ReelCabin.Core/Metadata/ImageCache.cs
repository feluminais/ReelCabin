using System.Collections.Concurrent;
using ReelCabin.Core.Activity;

namespace ReelCabin.Core.Metadata;

/// <summary>
/// Poster files kept on disk, so the library looks complete offline. A poster is downloaded once, the first
/// time it is asked for while online, and read from disk after that.
/// </summary>
/// <param name="http">Fetches from TMDB.</param>
/// <param name="connectivity">Says whether to try.</param>
/// <param name="imagesDir">The folder.</param>
/// <param name="time">The clock, or null for the real one.</param>
/// <param name="maxBytes">Past this the folder has no room for viewers' requests. This PC's own posters still download.</param>
/// <param name="custom">The pictures chosen as posters, which are served from their own folder and never downloaded.</param>
/// <param name="hub">Told while the folder can't be written to.</param>
/// <param name="bodyTimeout">How long one picture may take to arrive once its headers are in. A minute when null.</param>
public sealed class ImageCache(
    HttpClient http, Connectivity connectivity, string imagesDir, TimeProvider? time = null, long maxBytes = 5L * 1024 * 1024 * 1024,
    CustomPosters? custom = null, ActivityHub? hub = null, TimeSpan? bodyTimeout = null)
{
    /// <summary>Asks <see cref="GetAsync"/> for a poster at the size it was uploaded in.</summary>
    public const int OriginalWidth = int.MaxValue;

    // What an OMDb poster is asked for at its largest. Amazon sends a smaller one as it is.
    private const int OmdbOriginalWidth = 2000;

    private const string BaseUrl = "https://image.tmdb.org/t/p/";
    private const int MaxRememberedFailures = 1_000;

    // A poster at a listed width is well under a megabyte, an original a few.
    private const long MaxImageBytes = 20 * 1024 * 1024;

    // The client's own timeout ends with the headers, and a download nobody stops would hold its name for good.
    private readonly TimeSpan _bodyTimeout = bodyTimeout ?? TimeSpan.FromMinutes(1);

    private static readonly TimeSpan FailureMemory = TimeSpan.FromMinutes(5);
    private static readonly char[] InvalidNameChars = Path.GetInvalidFileNameChars();

    private static readonly TimeSpan SizeMeasureEvery = TimeSpan.FromMinutes(1);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly PosterWrites _writes = new(hub, imagesDir, time ?? TimeProvider.System);
    private readonly Lock _sizeGate = new();
    private long _size;
    private long _sizeMeasuredAt;
    private bool _sizeMeasured;
    private readonly ConcurrentDictionary<string, Lazy<Task<string?>>> _downloads = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _failed = new();
    private readonly ImageHost _tmdb = new(time ?? TimeProvider.System);
    private readonly ImageHost _amazon = new(time ?? TimeProvider.System); // OMDb's posters

    /// <summary>Whether this poster is on disk already, so handing it out costs nothing.</summary>
    public bool Has(string posterPath, int width) =>
        CustomPosters.IsCustom(posterPath)
            ? custom?.PathOf(posterPath) is not null
            : LocalName(posterPath, width) is { } name && File.Exists(Path.Combine(imagesDir, name));

    /// <summary>Whether the folder is under its limit. Measured at most once a minute, since it walks every file.</summary>
    public bool HasRoom()
    {
        var now = _time.GetTimestamp();
        lock (_sizeGate)
        {
            if (_sizeMeasured && _time.GetElapsedTime(_sizeMeasuredAt, now) < SizeMeasureEvery) return _size < maxBytes;

            try
            {
                _size = Directory.Exists(imagesDir) ? new DirectoryInfo(imagesDir).EnumerateFiles().Sum(file => file.Length) : 0;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The folder went as it was read. The last size stands until the next measure.
            }

            _sizeMeasured = true;
            _sizeMeasuredAt = now;
            return _size < maxBytes;
        }
    }

    /// <summary>When the host of this picture may be asked again. Null when it may be now.</summary>
    public DateTimeOffset? PausedUntil(string posterPath) => HostOf(posterPath).Pause.Until;

    /// <summary>How many failed names are held. A viewer can ask for any name, so this has a limit.</summary>
    internal int RememberedFailures => _failed.Count;

    /// <summary>
    /// The local file for a TMDB poster path such as <c>/abc123.jpg</c>, downloading it when it is missing and
    /// TMDB is reachable. Returns null when the file is missing and cannot be had now: offline, a network failure or
    /// a non-success answer (either is not asked again for five minutes), a host that asked to be left alone or keeps
    /// failing (<see cref="PausedUntil"/>), a folder that refused a write (nothing is fetched for a minute, and the
    /// activity log says so), or a path that is not a plain file name.
    /// A chosen picture has one size, whatever width is asked for.
    /// </summary>
    /// <param name="width">342, 780 or <see cref="OriginalWidth"/> for a poster, 300 for an episode still, 185 for a person's photo.</param>
    public async Task<string?> GetAsync(string posterPath, int width, CancellationToken ct)
    {
        if (width is not (185 or 300 or 342 or 780 or OriginalWidth)) throw new ArgumentOutOfRangeException(nameof(width), width, "Only 185, 300, 342 and 780 are cached.");

        if (CustomPosters.IsCustom(posterPath)) return custom?.PathOf(posterPath);

        var name = LocalName(posterPath, width);
        if (name is null) return null;

        var path = Path.Combine(imagesDir, name);
        if (File.Exists(path)) return path;
        if (!connectivity.IsOnline || PausedUntil(posterPath) is not null || RecentlyFailed(name) || _writes.Paused) return null;

        // One download per file, shared by everyone who asks meanwhile. Racing threads may each build an entry,
        // but only the one stored wins, and only the winner starts the download (the entry is lazy, so a
        // discarded one never runs). The download does not take the first caller's token, so that caller
        // giving up does not fail the others.
        var created = new Lazy<Task<string?>>(
            () => DownloadAsync(name, posterPath, width, path), LazyThreadSafetyMode.ExecutionAndPublication);
        var entry = _downloads.GetOrAdd(name, created);
        if (ReferenceEquals(entry, created))
        {
            // Forget the entry once it is done, so a later miss (say, the file was deleted) downloads again.
            // Removing by pair leaves any newer entry for the same name alone.
            _ = entry.Value.ContinueWith(
                _ => _downloads.TryRemove(new KeyValuePair<string, Lazy<Task<string?>>>(name, entry)),
                TaskScheduler.Default);
        }

        return await entry.Value.WaitAsync(ct).ConfigureAwait(false);
    }

    private async Task<string?> DownloadAsync(string name, string posterPath, int width, string path)
    {
        // Run off the caller's context.
        await Task.Yield();

        // A caller can pass the first File.Exists check just before an earlier download lands.
        if (File.Exists(path)) return path;

        var host = HostOf(posterPath);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await OnDiskAsync(() =>
            {
                Directory.CreateDirectory(imagesDir);
                return ValueTask.CompletedTask;
            }).ConfigureAwait(false);

            using var response = await http
                .GetAsync(OmdbPosters.UrlOf(posterPath[1..], width == OriginalWidth ? OmdbOriginalWidth : width)
                        ?? new Uri($"{BaseUrl}{SizeName(width)}{posterPath}"),
                    HttpCompletionOption.ResponseHeadersRead)
                .ConfigureAwait(false);
            if (host.Pause.StartIfAsked(response)) return null; // nothing was said about this picture

            if (!response.IsSuccessStatusCode)
            {
                if ((int)response.StatusCode >= 500) host.Failed();
                else host.Answered();
                RememberFailure(name);
                return null;
            }

            using var deadline = new CancellationTokenSource(_bodyTimeout);
            await using (var source = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false))
            {
                await SaveAsync(source, temp, path, deadline.Token).ConfigureAwait(false);
            }

            host.Answered();
            _writes.Worked();
            return path;
        }
        catch (WriteFailedException e)
        {
            _writes.Failed(e.InnerException!);
            return null;
        }
        catch (InvalidDataException)
        {
            RememberFailure(name);
            return null;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        {
            // The image host is not the metadata service: this picture failed, and whether the app is online is for
            // the probe to say.
            host.Failed();
            RememberFailure(name);
            connectivity.CheckSoon();
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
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
                // A leftover temp file is harmless. The next run does not read it.
            }
        }
    }

    // Reads and writes in turn, so a failure is known to be the disk's or the network's: both throw IOException.
    private static async Task SaveAsync(Stream source, string temp, string path, CancellationToken ct)
    {
        FileStream? target = null;
        await OnDiskAsync(() =>
        {
            target = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            return ValueTask.CompletedTask;
        }).ConfigureAwait(false);

        await using (target)
        {
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > MaxImageBytes) throw new InvalidDataException("The picture is larger than any poster.");

                var chunk = buffer.AsMemory(0, read);
                await OnDiskAsync(() => target!.WriteAsync(chunk)).ConfigureAwait(false);
            }

            await OnDiskAsync(() => new ValueTask(target!.FlushAsync())).ConfigureAwait(false);
        }

        // A crash before this line leaves only the temp file, never a half image under the final name.
        await OnDiskAsync(() =>
        {
            File.Move(temp, path, overwrite: true);
            return ValueTask.CompletedTask;
        }).ConfigureAwait(false);
    }

    private static async Task OnDiskAsync(Func<ValueTask> write)
    {
        try
        {
            await write().ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new WriteFailedException(e);
        }
    }

    private ImageHost HostOf(string posterPath) => OmdbPosters.UrlOf(posterPath.TrimStart('/'), OmdbOriginalWidth) is null ? _tmdb : _amazon;

    // The posters of a page are fetched together, so several requests may end here at once.
    private sealed class ImageHost(TimeProvider time)
    {
        private int _errorsInARow;

        public ServicePause Pause { get; } = new(TimeSpan.FromSeconds(5), time);

        public void Answered()
        {
            Volatile.Write(ref _errorsInARow, 0);
            Pause.Answered();
        }

        // A host that is down gets the wait of one that asked for it, so a library's worth of pictures does not try each.
        public void Failed()
        {
            if (Interlocked.Increment(ref _errorsInARow) >= ErrorStreak.Most) Pause.Start();
        }
    }

    private sealed class WriteFailedException(Exception inner) : Exception(inner.Message, inner);

    private bool RecentlyFailed(string name)
    {
        if (!_failed.TryGetValue(name, out var failedAt)) return false;
        if (_time.GetUtcNow() - failedAt < FailureMemory) return true;

        _failed.TryRemove(name, out _);
        return false;
    }

    // Forgetting them all at the limit costs one more request per name, and nothing has to sort them.
    private void RememberFailure(string name)
    {
        if (_failed.Count >= MaxRememberedFailures) _failed.Clear();
        _failed[name] = _time.GetUtcNow();
    }

    // What TMDB calls a width.
    private static string SizeName(int width) => width == OriginalWidth ? "original" : $"w{width}";

    // "w342" + the file name, or null when the path is anything but "/" followed by one plain file name.
    private static string? LocalName(string posterPath, int width)
    {
        if (posterPath is not ['/', .. var file] || file.Length == 0) return null;
        if (file.Contains("..", StringComparison.Ordinal) || file.IndexOfAny(InvalidNameChars) >= 0) return null;

        return SizeName(width) + file;
    }
}
