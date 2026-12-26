using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ReelCabin.Core.Remote;
using Microsoft.AspNetCore.Http;

namespace ReelCabin.Desktop.Remote;

/// <summary>
/// The playbacks at a lower quality. A player gets a playlist here that this checked line by line, and nothing beside it
/// but the parts and subtitles <see cref="QualityNames"/> knows. No name from the player or the server becomes a URL or a path.
/// </summary>
public sealed partial class StreamProxy
{
    // A film of twelve hours has 300 KB.
    private const int MostPlaylistBytes = 2 * 1024 * 1024;

    private static readonly TimeSpan AskAgainAfter = TimeSpan.FromSeconds(1);

    // Inside the minute a player waits for an answer.
    private static readonly TimeSpan BusyLimit = TimeSpan.FromSeconds(50);

    private readonly ConcurrentDictionary<string, QualityFolder> _folders = new(StringComparer.Ordinal);

    public string QualityUrlFor(string url, string session, OpenQualityRequest request)
    {
        // It listens for as long as the file's own URL is out.
        if (!QualityNames.IsSession(session) || !_files.TryGetValue(url, out var file)) throw new StreamUnavailableException();

        var segment = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        var address = string.Create(CultureInfo.InvariantCulture, $"{_origin}/{segment}/{file.Id}/");
        _folders[address] = new QualityFolder(address, url, file.Id, session, request);
        return address;
    }

    public Task ReleaseQualityAsync(string folder) =>
        _folders.TryRemove(folder, out var gone) ? Task.Run(() => CloseAsync(gone.Session)) : Task.CompletedTask;

    private static string FolderOf(string url) => url[..(url.LastIndexOf('/') + 1)];

    /// <returns>Null for a name no playback has.</returns>
    private static string? TypeOf(string name) => name switch
    {
        QualityNames.Init => "video/mp4",
        _ when QualityNames.PartOf(name) is not null => "video/mp4",
        _ when QualityNames.SubtitleOf(name) is not null => "application/octet-stream",
        _ => null,
    };

    private async Task CloseAsync(string session)
    {
        try
        {
            await api.SendAsync(HttpMethod.Delete, $"quality/{session}", null, CancellationToken.None);
        }
        catch (Exception e) when (e is ApiException or ServerUnreachableException or IdentityChangedException or ObjectDisposedException or OperationCanceledException)
        {
            // The server ends one by itself when nobody asks for more of it.
        }
    }

    private async Task ServeQualityAsync(HttpContext context, QualityFolder folder, string name, CancellationToken stopping)
    {
        var player = context.RequestAborted;
        if (name == QualityNames.Playlist)
        {
            var bytes = await AskAsync(folder, name, ct => api.GetBytesAsync(folder.Route(name), MostPlaylistBytes, ct), player);
            var playlist = bytes is null ? null : QualityPlaylist.Check(Encoding.UTF8.GetString(bytes));
            if (playlist is null)
            {
                if (bytes is not null) Fail(folder, ApiErrorCode.BadRequest);
                context.Response.StatusCode = StatusCodes.Status502BadGateway;
                return;
            }

            context.Response.ContentType = "application/vnd.apple.mpegurl";
            await context.Response.WriteAsync(playlist, player);
        }
        else if (TypeOf(name) is not { } type)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
        }
        else if (await AskAsync(folder, name, ct => api.OpenAsync(folder.Route(name), ct), player) is { } first)
        {
            using (first) await RelayPieceAsync(context, folder, name, type, first, stopping);
        }
        else
        {
            context.Response.StatusCode = StatusCodes.Status502BadGateway;
        }
    }

    private async Task RelayPieceAsync(
        HttpContext context, QualityFolder folder, string name, string type, HttpResponseMessage first, CancellationToken stopping)
    {
        var player = context.RequestAborted;
        var length = first.Content.Headers.ContentLength;
        context.Response.ContentType = type;
        context.Response.Headers.XContentTypeOptions = "nosniff";
        context.Response.ContentLength = length;

        var buffer = new byte[BufferBytes];
        var (sent, cut) = await CopyAsync(first, context.Response, buffer, player);
        if (!cut) return;

        // As for the file itself: a cut has no reason with it, and asking again gets one.
        using var again = await AskAsync(folder, name, ct => api.OpenAsync(folder.Route(name), ct), stopping);
        if (again is not null)
        {
            if (again.Content.Headers.ContentLength == length && !(await CopyAsync(again, context.Response, buffer, player, skip: sent)).Cut) return;

            Fail(folder, ApiErrorCode.Unreachable);
        }

        context.Abort();
    }

    /// <summary>
    /// Asks the server, and goes on asking while it has no place free: a viewer who comes back from a long pause waits a
    /// little for one. A playback the server lost is opened again first.
    /// </summary>
    /// <returns>The answer, or null when there is none: a failure, already raised, or <paramref name="ct"/> ending the wait.</returns>
    private async Task<T?> AskAsync<T>(QualityFolder folder, string name, Func<CancellationToken, Task<T>> ask, CancellationToken ct)
        where T : class
    {
        var started = _time.GetTimestamp();
        ApiErrorCode code;
        var isNew = false;
        while (true)
        {
            var session = folder.Session;
            try
            {
                return await ask(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return null;
            }
            catch (ApiException e)
            {
                code = e.Code;
            }
            catch (Exception e) when (e is ServerUnreachableException or IdentityChangedException)
            {
                code = ApiErrorCode.Unreachable;
            }

            if (code == ApiErrorCode.NotFound && !isNew && QualityNames.SubtitleOf(name) is null)
            {
                if (await OpenAgainAsync(folder, session) is { } problem)
                {
                    code = problem;
                }
                else
                {
                    isNew = true;
                    continue;
                }
            }

            if (code != ApiErrorCode.QualityBusy || !_folders.ContainsKey(folder.Address) || _time.GetElapsedTime(started) >= BusyLimit) break;

            try
            {
                await Task.Delay(AskAgainAfter, _time, ct);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
        }

        // A film goes on without one of its subtitles.
        if (QualityNames.SubtitleOf(name) is null) Fail(folder, code);
        return null;
    }

    /// <returns>Null once the playback is there again, or why it can't be.</returns>
    private async Task<ApiErrorCode?> OpenAgainAsync(QualityFolder folder, string lost)
    {
        try
        {
            await folder.ReplaceAsync(lost, async () =>
            {
                var session = (await api.OpenQualityAsync(folder.FileId, folder.Request, CancellationToken.None)).Session;
                return QualityNames.IsSession(session) ? session : throw new ServerUnreachableException();
            });
        }
        catch (ApiException e)
        {
            return e.Code;
        }
        catch (Exception e) when (e is ServerUnreachableException or IdentityChangedException)
        {
            return ApiErrorCode.Unreachable;
        }

        // The viewer may have left it meanwhile, which closed the one before.
        if (!_folders.ContainsKey(folder.Address)) await CloseAsync(folder.Session);
        return null;
    }

    // One already released belongs to a quality the viewer has left. The failure is the session's, which knows the file's own URL.
    private void Fail(QualityFolder folder, ApiErrorCode code)
    {
        if (_folders.ContainsKey(folder.Address)) Fail(folder.Url, folder.FileId, code);
    }

    /// <param name="address">What the player sees, ending in a slash.</param>
    /// <param name="url">The file's own URL.</param>
    /// <param name="fileId">The file.</param>
    /// <param name="session">The server's name for the playback, checked to be nothing but letters and digits.</param>
    /// <param name="request">What opened it.</param>
    private sealed class QualityFolder(string address, string url, int fileId, string session, OpenQualityRequest request)
    {
        private readonly Lock _gate = new();
        private volatile string _session = session;
        private Task? _opening;

        public string Address => address;

        public string Url => url;

        public int FileId => fileId;

        public OpenQualityRequest Request => request;

        public string Session => _session;

        /// <summary>Puts another playback in the place of one that is lost. Whoever asks first opens it, and the others wait for that.</summary>
        public Task ReplaceAsync(string lost, Func<Task<string>> open)
        {
            lock (_gate)
            {
                if (_session != lost) return Task.CompletedTask;
                if (_opening is null or { IsCompleted: true }) _opening = Task.Run(async () => _session = await open());
                return _opening;
            }
        }

        /// <param name="name">One that <see cref="QualityNames"/> knows.</param>
        public string Route(string name) => $"quality/{Session}/{name}";
    }
}
