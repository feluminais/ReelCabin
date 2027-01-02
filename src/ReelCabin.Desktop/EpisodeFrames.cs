using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Media.Imaging;
using ReelCabin.Core.Playback;
using Windows.Media.Editing;
using Windows.Storage;
using FileAttributes = System.IO.FileAttributes;

namespace ReelCabin.Desktop;

/// <summary>
/// A picture of an episode, taken from its own video file, for an episode no source has a still of. Windows' own video
/// reader takes it, so a file only shows one when Windows can play its format. The frame is the one a tenth into the
/// file (where Jellyfin takes it too), or further in when that one is black. Each is kept as a file, so a video is read
/// once, and one video is read at a time.
/// </summary>
/// <param name="dir">The folder the pictures are kept in.</param>
/// <param name="grab">Takes the frame at a share of the file's length (0 to 1), as a picture file's bytes. Null when it can't. A test gives its own.</param>
/// <param name="most">How many pictures are kept, about 30 KB each. Those shown longest ago are deleted first, and taken again when needed.</param>
/// <param name="pause">Where a picture that has to be taken waits while something plays.</param>
[SuppressMessage("Design", "CA1001", Justification = "A semaphore whose wait handle is never taken holds nothing to release.")]
public sealed class EpisodeFrames(string dir, Func<string, double, CancellationToken, Task<byte[]?>>? grab = null, int most = 5000,
    WorkPause? pause = null)
{
    private const int Width = 480;

    // Offline, recall on open and recall on data access: a cloud drive downloads such a file once it is read.
    private const FileAttributes NotOnDisk = FileAttributes.Offline | (FileAttributes)0x40000 | (FileAttributes)0x400000;

    private static readonly double[] Places = [0.1, 0.3];
    private static readonly TimeSpan GrabTimeout = TimeSpan.FromSeconds(20);

    private readonly Func<string, double, CancellationToken, Task<byte[]?>> _grab = grab ?? GrabAsync;
    private readonly SemaphoreSlim _one = new(1);
    private readonly ConcurrentDictionary<string, bool> _without = new(StringComparer.OrdinalIgnoreCase); // videos that gave none this run

    /// <summary>
    /// The picture's file, taking it from the video first when there is none yet. Null when the video can't give one, or
    /// isn't on a connected drive. Runs off the caller's thread.
    /// </summary>
    public Task<string?> GetAsync(string video, CancellationToken ct) => Task.Run(() => FindOrTakeAsync(video, "", Places, ct), ct);

    /// <summary>The same for one moment of the video. Null also when the picture there is black.</summary>
    /// <param name="length">The video's length in seconds.</param>
    public Task<string?> GetAtAsync(string video, double seconds, double length, CancellationToken ct) => Task.Run(
        () => FindOrTakeAsync(video, string.Create(CultureInfo.InvariantCulture, $"-{seconds:0.0}"), [Math.Clamp(seconds / Math.Max(length, 0.1), 0, 1)], ct), ct);

    private async Task<string?> FindOrTakeAsync(string video, string moment, IReadOnlyList<double> places, CancellationToken ct)
    {
        var name = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(video.ToUpperInvariant())))[..32];
        var picture = Path.Combine(dir, $"{name}{moment}.jpg");
        if (IsKept(picture)) return picture;
        if (_without.ContainsKey(video + moment)) return null;

        if (pause is not null) await pause.WaitAsync(ct).ConfigureAwait(false);
        await _one.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (File.Exists(picture)) return picture;
            if (!IsOnDisk(video)) return null;

            foreach (var place in places)
            {
                if (await _grab(video, place, ct).ConfigureAwait(false) is not { } bytes) break;
                if (IsBlack(bytes)) continue;

                Directory.CreateDirectory(dir);
                var temp = picture + ".tmp";
                await File.WriteAllBytesAsync(temp, bytes, CancellationToken.None).ConfigureAwait(false);
                File.Move(temp, picture, overwrite: true);
                DeleteOldest();
                return picture;
            }

            _without[video + moment] = true;
            return null;
        }
        finally
        {
            _one.Release();
        }
    }

    // The time on the file is when the picture last showed, to the day.
    private static bool IsKept(string picture)
    {
        var file = new FileInfo(picture);
        if (!file.Exists) return false;
        try
        {
            if (DateTime.UtcNow - file.LastWriteTimeUtc > TimeSpan.FromDays(1)) file.LastWriteTimeUtc = DateTime.UtcNow;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Another row is reading it. The picture is as good with its old time.
        }

        return true;
    }

    private void DeleteOldest()
    {
        var pictures = new DirectoryInfo(dir).GetFiles("*.jpg");
        if (pictures.Length <= most) return;
        foreach (var picture in pictures.OrderByDescending(p => p.LastWriteTimeUtc).Skip(most))
        {
            try
            {
                picture.Delete();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // On screen right now. It goes with a later one.
            }
        }
    }

    private static bool IsOnDisk(string video)
    {
        var file = new FileInfo(video);
        return file.Exists && (file.Attributes & NotOnDisk) == FileAttributes.None;
    }

    // Nothing in a small copy of it is brighter than nearly black.
    private static bool IsBlack(byte[] picture)
    {
        using var stream = new MemoryStream(picture);
        using var small = Bitmap.DecodeToWidth(stream, 16);
        var pixels = new byte[small.PixelSize.Width * small.PixelSize.Height * 4];
        var pinned = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            small.CopyPixels(new PixelRect(small.PixelSize), pinned.AddrOfPinnedObject(), pixels.Length, small.PixelSize.Width * 4);
        }
        finally
        {
            pinned.Free();
        }

        return !pixels.Where((_, i) => i % 4 != 3).Any(channel => channel > 32);
    }

    private static async Task<byte[]?> GrabAsync(string video, double place, CancellationToken ct)
    {
        try
        {
            return await TakeAsync().WaitAsync(GrabTimeout, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return null; // a format Windows has no codec for, a damaged file, or one that takes too long
        }

        async Task<byte[]?> TakeAsync()
        {
            var file = await StorageFile.GetFileFromPathAsync(video).AsTask(ct).ConfigureAwait(false);
            var clip = await MediaClip.CreateFromFileAsync(file).AsTask(ct).ConfigureAwait(false);
            var film = new MediaComposition();
            film.Clips.Add(clip);
            using var image = await film.GetThumbnailAsync(clip.OriginalDuration * place, Width, 0, VideoFramePrecision.NearestKeyFrame)
                .AsTask(ct).ConfigureAwait(false);
            using var bytes = new MemoryStream();
            await image.AsStreamForRead().CopyToAsync(bytes, ct).ConfigureAwait(false);
            return bytes.ToArray();
        }
    }
}
