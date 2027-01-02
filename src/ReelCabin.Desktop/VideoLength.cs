using Windows.Storage;

namespace ReelCabin.Desktop;

/// <summary>A video's length as Windows reads it from the file, without playing it.</summary>
internal static class VideoLength
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <returns>Seconds. Null for a format Windows can't read, and for a file that is gone.</returns>
    public static async Task<double?> ReadAsync(string path, CancellationToken ct)
    {
        try
        {
            return await ReadCoreAsync().WaitAsync(Timeout, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return null;
        }

        async Task<double?> ReadCoreAsync()
        {
            var file = await StorageFile.GetFileFromPathAsync(path).AsTask(ct).ConfigureAwait(false);
            var video = await file.Properties.GetVideoPropertiesAsync().AsTask(ct).ConfigureAwait(false);
            return video.Duration > TimeSpan.Zero ? video.Duration.TotalSeconds : null;
        }
    }
}
