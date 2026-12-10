using System.Globalization;
using System.Net;

namespace ReelCabin.Core.Tests.RealPlayers;

/// <summary>
/// The lab's video at an address on this PC, as the app hands a film of a shared library to a player: plain HTTP on
/// 127.0.0.1, a random segment, a file name of plain letters, and byte ranges for seeking.
/// </summary>
public sealed class LabStreamServer : IDisposable
{
    private readonly string _file;
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _stop = new();

    public LabStreamServer(string file)
    {
        _file = file;
        var prefix = $"http://127.0.0.1:{PlayerLab.FreePort()}/";
        Url = $"{prefix}{Guid.NewGuid():N}/Lab.Film.2020.mkv";
        _listener.Prefixes.Add(prefix);
        _listener.Start();
        _ = Task.Run(AcceptAsync);
    }

    public string Url { get; }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Close();
        _stop.Dispose();
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                var context = await _listener.GetContextAsync();
                _ = Task.Run(() => ServeAsync(context));
            }
        }
        catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException)
        {
            // Closed.
        }
    }

    private async Task ServeAsync(HttpListenerContext context)
    {
        var response = context.Response;
        try
        {
            if (!string.Equals(context.Request.Url?.AbsoluteUri, Url, StringComparison.Ordinal))
            {
                response.StatusCode = 404;
                return;
            }

            await using var file = new FileStream(_file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var (from, to) = Range(context.Request.Headers["Range"], file.Length);
            response.ContentType = "video/x-matroska";
            response.AddHeader("Accept-Ranges", "bytes");
            if (context.Request.Headers["Range"] is not null)
            {
                response.StatusCode = 206;
                response.AddHeader("Content-Range", string.Create(CultureInfo.InvariantCulture, $"bytes {from}-{to}/{file.Length}"));
            }

            response.ContentLength64 = to - from + 1;
            if (context.Request.HttpMethod == "HEAD") return;

            file.Position = from;
            var buffer = new byte[64 * 1024];
            for (var left = to - from + 1; left > 0;)
            {
                var read = await file.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), _stop.Token);
                if (read == 0) break;
                await response.OutputStream.WriteAsync(buffer.AsMemory(0, read), _stop.Token);
                left -= read;
            }
        }
        catch (Exception e) when (e is HttpListenerException or IOException or ObjectDisposedException or OperationCanceledException)
        {
            // The player went elsewhere in the file, or closed.
        }
        finally
        {
            try
            {
                response.Close();
            }
            catch (Exception e) when (e is HttpListenerException or InvalidOperationException or ObjectDisposedException)
            {
                // Cut off by the player.
            }
        }
    }

    // "bytes=a-b", "bytes=a-" or "bytes=-n". Anything else is the whole file.
    private static (long From, long To) Range(string? header, long length)
    {
        var last = length - 1;
        if (header is null || !header.StartsWith("bytes=", StringComparison.Ordinal)) return (0, last);

        var parts = header["bytes=".Length..].Split(',')[0].Split('-');
        if (parts.Length != 2) return (0, last);

        var hasFrom = long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var from);
        var hasTo = long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var to);
        if (!hasFrom) return hasTo ? (Math.Max(0, length - to), last) : (0, last);

        return (Math.Min(from, last), hasTo ? Math.Min(to, last) : last);
    }
}
