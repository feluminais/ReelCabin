using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using ReelCabin.Addons;
using ReelCabin.Core.Library;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ReelCabin.Server.Endpoints;

/// <summary>
/// Playing a file at a lower quality, and the connection test. The module behind them converts and nothing else: every
/// request is checked here as one for the file itself is, and a name in a route becomes a number before the module hears of it.
/// </summary>
internal static class Quality
{
    private const int MostTestBytes = 8 * 1024 * 1024;
    private const int TestsPerMinute = 20;
    private const int MostAudioTracks = 100;
    internal const int LongestChoice = 16;

    public static void Map(
        IEndpointRouteBuilder api, SharedLibrary shared, StreamRegistry streams, StreamWatch watch, QualitySessions sessions, TimeProvider time)
    {
        api.MapPost("files/{id:int}/quality", async (HttpContext context, int id) =>
        {
            var who = DeviceAuth.Viewer(context);
            if (sessions.Module is not { } module || Playback.Reachable(shared, who.Viewer, id) is not { } file)
                return ApiResults.Error(ApiErrorCode.NotFound);

            var body = await ApiResults.ReadJson<OpenQualityRequest>(context);
            if (body is not { Choice: { Length: > 0 and <= LongestChoice } choice } || !IsSound(body)) return ApiResults.Error(ApiErrorCode.BadRequest);
            if (!File.Exists(file.FullPath)) return ApiResults.Error(FileStreamResult.ProblemWith(file.FullPath));

            // The place among the streams comes first, so a device the owner has just stopped starts no conversion.
            if (Enter(context.RequestAborted, who, file, choice, streams, watch, isDownload: false, out var lease, out var stop) is { } refused) return refused;

            using (lease)
            {
                try
                {
                    var session = await sessions.OpenAsync(who, file, module, new QualityRequest(file.FullPath, choice, body.StartS, body.AudioTrack), stop);
                    return ApiResults.Ok(new OpenQualityReply(
                        session.Id, $"quality/{session.Id}/{QualityNames.Playlist}",
                        [.. session.Playback!.Subtitles.Select((subtitle, number) => new QualitySubtitleFile(
                            QualityNames.SubtitleName(number, subtitle.Format), subtitle.Language, subtitle.Title, subtitle.Default, subtitle.Forced))]));
                }
                catch (AddonException e)
                {
                    return ApiResults.Error(CodeOf(e.Error, file.FullPath));
                }
                catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested)
                {
                    return ApiResults.Error(ApiErrorCode.StreamStopped);
                }
            }
        });

        api.MapGet("quality/{session}/{name}", async (HttpContext context, string session, string name) =>
        {
            // A stream that ends while a part is being made is asked about once more, and that answer says why it ended.
            return await SendAsync(context, session, name, shared, streams, watch, sessions)
                ?? await SendAsync(context, session, name, shared, streams, watch, sessions)
                ?? ApiResults.Error(ApiErrorCode.QualityBusy);
        });

        api.MapDelete("quality/{session}", (HttpContext context, string session) =>
        {
            if (sessions.Find(session, DeviceAuth.Viewer(context).Device.Id) is not { } found) return ApiResults.Error(ApiErrorCode.NotFound);

            sessions.End(found);
            return Results.NoContent();
        });

        var budget = new RequestBudget(TestsPerMinute, TimeSpan.FromMinutes(1), time);
        var running = new ConcurrentDictionary<int, bool>();
        api.MapGet("speedtest", (HttpContext context) =>
        {
            var who = DeviceAuth.Viewer(context);
            var asked = context.Request.Query["bytes"].ToString();
            var bytes = MostTestBytes;
            if (asked.Length > 0 && !int.TryParse(asked, NumberStyles.None, CultureInfo.InvariantCulture, out bytes)
                || bytes is < 1 or > MostTestBytes)
            {
                return ApiResults.Error(ApiErrorCode.BadRequest);
            }

            try
            {
                if (sessions.Module?.SpeedTestData is not { Length: > 0 } data) return ApiResults.Error(ApiErrorCode.NotFound);

                return budget.TryTake(who.Account.Id)
                    ? new SpeedTestResult(running, who.Device.Id, data, bytes)
                    : ApiResults.Error(ApiErrorCode.Busy);
            }
            catch (AddonException)
            {
                return ApiResults.Error(ApiErrorCode.NotFound);
            }
        });
    }

    /// <returns>Null when the stream ended while the answer was being made.</returns>
    private static async Task<IResult?> SendAsync(
        HttpContext context, string id, string name, SharedLibrary shared, StreamRegistry streams, StreamWatch watch, QualitySessions sessions)
    {
        var who = DeviceAuth.Viewer(context);
        if (TypeOf(name) is not { } type
            || sessions.Find(id, who.Device.Id) is not { } session
            || Playback.Reachable(shared, who.Viewer, session.FileId) is not { } file)
        {
            return ApiResults.Error(ApiErrorCode.NotFound);
        }

        if (!string.Equals(file.FullPath, session.Path, StringComparison.Ordinal))
        {
            // The file moved, and the module is still reading it where it was.
            sessions.End(session);
            return ApiResults.Error(ApiErrorCode.NotFound);
        }

        if (!File.Exists(file.FullPath)) return ApiResults.Error(FileStreamResult.ProblemWith(file.FullPath));
        if (Enter(context.RequestAborted, who, file, session.Choice, streams, watch, isDownload: false, out var lease, out var stop) is { } refused)
            return refused;

        var sending = false;
        try
        {
            if (await ReadAsync(sessions, session, name, stop) is not { } bytes) return ApiResults.Error(ApiErrorCode.NotFound);

            sending = true;
            return new QualityBytesResult(bytes, type, streams, lease, stop);
        }
        catch (AddonException e)
        {
            return ApiResults.Error(CodeOf(e.Error, file.FullPath));
        }
        catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            if (!sending) lease.Dispose();
        }
    }

    /// <summary>Takes a place among the streams, with the checks one for the file itself makes.</summary>
    /// <returns>The refusal, or null when the caller has the lease and disposes it.</returns>
    internal static IResult? Enter(
        CancellationToken aborted, RequestViewer who, ReachableFile file, string choice, StreamRegistry streams, StreamWatch watch, bool isDownload,
        out StreamLease lease, out CancellationToken stop)
    {
        try
        {
            lease = streams.Open(who, file, aborted, out stop, isDownload, choice);
        }
        catch (StreamRefusedException e)
        {
            lease = null!;
            stop = default;
            return ApiResults.Error(e.Code);
        }

        // As in Playback.Stream: neither an event nor a re-check would have found a stream that was not there yet.
        ApiErrorCode? gone = !watch.IsSignedIn(who.Device.Id) ? ApiErrorCode.Unauthorized
            : !watch.Reachable(who.Account.Id, file.FileId) ? ApiErrorCode.NotFound
            : null;
        if (gone is not { } code) return null;

        streams.Close(lease.Session);
        lease.Dispose();
        return ApiResults.Error(code);
    }

    private static async Task<ReadOnlyMemory<byte>?> ReadAsync(QualitySessions sessions, QualitySession session, string name, CancellationToken stop)
    {
        if (name == QualityNames.Playlist) return Encoding.UTF8.GetBytes(session.Playback!.Playlist);

        if (name == QualityNames.Init)
            return await sessions.UseAsync<ReadOnlyMemory<byte>?>(session, async (playback, ct) => await playback.InitAsync(ct), stop);

        if (QualityNames.PartOf(name) is { } part) return await sessions.UseAsync(session, (playback, ct) => playback.PartAsync(part, ct), stop);

        if (QualityNames.SubtitleOf(name) is not { } subtitle || session.Playback!.Subtitles.ElementAtOrDefault(subtitle.Number)?.Format != subtitle.Format)
            return null;

        return await sessions.UseAsync(session, (playback, ct) => playback.SubtitleAsync(subtitle.Number, ct), stop);
    }

    /// <returns>Null for a name no playback has.</returns>
    private static string? TypeOf(string name) => name switch
    {
        QualityNames.Playlist => "application/vnd.apple.mpegurl",
        QualityNames.Init => "video/mp4",
        _ when QualityNames.PartOf(name) is not null => "video/mp4",
        _ when QualityNames.SubtitleOf(name) is not null => "application/octet-stream",
        _ => null,
    };

    internal static ApiErrorCode CodeOf(AddonError error, string path) => error switch
    {
        AddonError.Busy => ApiErrorCode.QualityBusy,
        AddonError.Unavailable => ApiErrorCode.NotFound,
        AddonError.Unreadable when !File.Exists(path) => FileStreamResult.ProblemWith(path),
        _ => ApiErrorCode.BadRequest,
    };

    private static bool IsSound(OpenQualityRequest body) =>
        double.IsFinite(body.StartS) && body.StartS is >= 0 and <= ProgressEntry.MaxSeconds && body.AudioTrack is null or >= 0 and < MostAudioTracks;
}
