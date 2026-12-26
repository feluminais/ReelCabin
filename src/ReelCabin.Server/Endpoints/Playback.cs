using System.Diagnostics;
using System.Net;
using ReelCabin.Core.Accounts;
using ReelCabin.Core.Credits;
using ReelCabin.Core.Library;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ReelCabin.Server.Endpoints;

/// <summary>
/// A file's details, its bytes and where the viewer got to. All take an id, and an id the viewer can't reach is simply
/// not found. A body is read inside its handler, after <see cref="DeviceAuth"/>: bound as a parameter, it would be
/// refused with a 415 or a 400 before a stranger reached the token check.
/// </summary>
internal static class Playback
{
    public static void Map(IEndpointRouteBuilder api, SharedLibrary shared, StreamRegistry streams, StreamWatch watch, SharingLog log,
        QualitySessions quality)
    {
        api.MapGet("files/{id:int}", async (HttpContext context, int id) =>
        {
            var viewer = DeviceAuth.Viewer(context).Viewer;
            if (Reachable(shared, viewer, id) is not { } file) return ApiResults.Error(ApiErrorCode.NotFound);

            // Spelled out field by field: ReachableFile holds the full path, which must never be serialised.
            var onDisk = new FileInfo(file.FullPath);
            var version = onDisk.Exists ? FileStreamResult.VersionOf(onDisk.Length, onDisk.LastWriteTimeUtc) : null;
            return ApiResults.Ok(new FileReply(
                file.FileId, file.FileName, file.TitleName, file.EpisodeLabel, file.DurationS,
                shared.Progress.Get(viewer.UserId, id), file.Missing || !onDisk.Exists,
                onDisk.Exists ? onDisk.Length : null,
                version,
                shared.Credits?.StartOf(id),
                version is null ? null : await quality.OfferAsync(file.FullPath, version, context.RequestAborted),
                file.TitleId));
        });

        api.MapPut("files/{id:int}/credits", async (HttpContext context, int id) =>
        {
            if (OwnCredits(context, shared, id) is not { } credits) return ApiResults.Error(ApiErrorCode.NotFound);

            var body = await ApiResults.ReadJson<CreditsRequest>(context);
            return body is { StartS: { } startS } && credits.SetOwn(id, startS) ? Results.NoContent() : ApiResults.Error(ApiErrorCode.BadRequest);
        });

        api.MapDelete("files/{id:int}/credits", (HttpContext context, int id) =>
        {
            if (OwnCredits(context, shared, id) is not { } credits) return ApiResults.Error(ApiErrorCode.NotFound);

            credits.SetOwn(id, null);
            return Results.NoContent();
        });

        api.MapGet("files/{id:int}/stream", (HttpContext context, int id) =>
        {
            return Stream(context, id, shared, streams, watch, isDownload: false);
        });

        api.MapGet("files/{id:int}/download", (HttpContext context, int id) =>
        {
            if (!DeviceAuth.Viewer(context).Account.CanDownload) return ApiResults.Error(ApiErrorCode.DownloadsOff);

            return Stream(context, id, shared, streams, watch, isDownload: true);
        });

        api.MapPut("files/{id:int}/progress", async (HttpContext context, int id) =>
        {
            var who = DeviceAuth.Viewer(context);
            if (shared.Access.File(who.Viewer, id) is not { } file) return ApiResults.Error(ApiErrorCode.NotFound);

            var entry = await ApiResults.ReadJson<ProgressEntry>(context);
            if (entry is null || !IsSound(entry)) return ApiResults.Error(ApiErrorCode.BadRequest);

            // Whether or not the entry is kept: a device whose clock runs slow is still playing, and a pause sends only this.
            streams.Heartbeat(who.Device.Id, id, entry.PositionS, entry.DurationS);
            try
            {
                // Only an entry that says watched needs the reads: most entries are a player's position. The flag is
                // read again after the save: a newer statement of it can refuse the flag while the position is stored.
                var wasWatched = entry.Watched == true && IsWatched(shared, who.Account.Id, id);
                var stored = shared.Progress.SaveIfNewer(who.Account.Id, id, entry);
                if (stored)
                {
                    shared.Owner.ForViewer(who.Viewer).NotifyProgressChanged();
                    if (entry.Watched == true && !wasWatched && IsWatched(shared, who.Account.Id, id))
                        LogFinished(log, who.Account.Id, file.Title);
                }

                return Results.NoContent();
            }
            catch (ArgumentException)
            {
                return ApiResults.Error(ApiErrorCode.NotFound);
            }
        });

        api.MapPut("files/{id:int}/watched", async (HttpContext context, int id) =>
        {
            var who = DeviceAuth.Viewer(context);
            var viewer = who.Viewer;
            if (shared.Access.File(viewer, id) is not { } file) return ApiResults.Error(ApiErrorCode.NotFound);

            var body = await ApiResults.ReadJson<WatchedRequest>(context);
            if (body is not { Watched: { } watched }) return ApiResults.Error(ApiErrorCode.BadRequest);

            try
            {
                var wasWatched = IsWatched(shared, who.Account.Id, id);
                bool stored;
                if (body.At is { } at)
                {
                    stored = shared.Progress.SetWatchedIfNewer(who.Account.Id, id, watched, at);
                    if (stored) shared.Owner.ForViewer(viewer).NotifyProgressChanged();
                }
                else
                {
                    shared.Owner.ForViewer(viewer).SetWatched(id, watched);
                    stored = true;
                }

                if (stored && watched && !wasWatched) LogFinished(log, who.Account.Id, file.Title);

                return Results.NoContent();
            }
            catch (Exception e) when (e is ArgumentException || ProgressStore.IsUnknownFile(e))
            {
                return ApiResults.Error(ApiErrorCode.NotFound);
            }
        });

        // One request for a whole show: a viewer marking one would otherwise wait out a round trip per file.
        api.MapPut("titles/{id:int}/watched", async (HttpContext context, int id) =>
        {
            var who = DeviceAuth.Viewer(context);
            if (!shared.Access.CanReachTitle(who.Viewer, id)) return ApiResults.Error(ApiErrorCode.NotFound);

            var body = await ApiResults.ReadJson<TitleWatchedRequest>(context);
            if (body is not { Watched: { } watched, FileIds: { } fileIds }) return ApiResults.Error(ApiErrorCode.BadRequest);

            try
            {
                var library = shared.Owner.ForViewer(who.Viewer);
                var changed = library.MarkTitle(id, fileIds, watched);
                if (watched && changed > 0 && library.Title(id) is { } title) LogFinished(log, who.Account.Id, title.Name);

                return Results.NoContent();
            }
            catch (Exception e) when (ProgressStore.IsUnknownFile(e))
            {
                return ApiResults.Error(ApiErrorCode.NotFound);
            }
        });

        // Forgets the watched flag and the position together. Unwatched alone keeps a position that isn't the end.
        api.MapDelete("files/{id:int}/progress", (HttpContext context, int id) =>
        {
            var viewer = DeviceAuth.Viewer(context).Viewer;
            if (shared.Access.File(viewer, id) is null) return ApiResults.Error(ApiErrorCode.NotFound);

            try
            {
                shared.Owner.ForViewer(viewer).ResetProgress(id);
                return Results.NoContent();
            }
            catch (ArgumentException)
            {
                return ApiResults.Error(ApiErrorCode.NotFound);
            }
        });

        // Everything the viewer watched of the title, the show's own mark and the marks with no file now included.
        api.MapDelete("titles/{id:int}/progress", (HttpContext context, int id) =>
        {
            var viewer = DeviceAuth.Viewer(context).Viewer;
            if (!shared.Access.CanReachTitle(viewer, id)) return ApiResults.Error(ApiErrorCode.NotFound);

            shared.Owner.ForViewer(viewer).ResetTitles([id]);
            return Results.NoContent();
        });

        // The show's own mark. No episode changes, so taking the mark back loses nothing.
        api.MapPut("titles/{id:int}/show-watched", async (HttpContext context, int id) =>
        {
            var who = DeviceAuth.Viewer(context);
            if (!shared.Access.CanReachTitle(who.Viewer, id)) return ApiResults.Error(ApiErrorCode.NotFound);

            var body = await ApiResults.ReadJson<WatchedRequest>(context);
            if (body is not { Watched: { } watched }) return ApiResults.Error(ApiErrorCode.BadRequest);

            try
            {
                var library = shared.Owner.ForViewer(who.Viewer);
                var changed = library.MarkShow(id, watched);
                if (watched && changed && library.Title(id) is { } title) LogFinished(log, who.Account.Id, title.Name);

                return Results.NoContent();
            }
            catch (Exception e) when (e is ArgumentException || ProgressStore.IsUnknownFile(e))
            {
                // A movie has no such mark, and a title can go at the moment the request gets here.
                return ApiResults.Error(ApiErrorCode.NotFound);
            }
        });

        // Every file of the show the viewer can reach, in one step. The show's own mark stays as it is.
        api.MapPut("titles/{id:int}/episodes-watched", async (HttpContext context, int id) =>
        {
            var who = DeviceAuth.Viewer(context);
            if (!shared.Access.CanReachTitle(who.Viewer, id)) return ApiResults.Error(ApiErrorCode.NotFound);

            var body = await ApiResults.ReadJson<WatchedRequest>(context);
            if (body is not { Watched: { } watched }) return ApiResults.Error(ApiErrorCode.BadRequest);

            try
            {
                var library = shared.Owner.ForViewer(who.Viewer);
                var changed = library.MarkShowEpisodes(id, watched);
                if (watched && changed > 0 && library.Title(id) is { } title) LogFinished(log, who.Account.Id, title.Name);

                return Results.NoContent();
            }
            catch (Exception e) when (e is ArgumentException || ProgressStore.IsUnknownFile(e))
            {
                return ApiResults.Error(ApiErrorCode.NotFound);
            }
        });
    }

    // The time is one for the whole library, so only the owner sets it, and only on the PC the library is on. Anyone
    // else is told what they are told about a file that isn't there.
    private static CreditsStore? OwnCredits(HttpContext context, SharedLibrary shared, int id) =>
        DeviceAuth.Viewer(context).Account.Id == LibraryDatabase.OwnerId
        && context.Connection.RemoteIpAddress is { } caller && IPAddress.IsLoopback(caller)
        && shared.Files.Get(id) is not null
            ? shared.Credits
            : null;

    // The viewer's change is already saved, so a log that can't be written must not answer as if it failed.
    private static void LogFinished(SharingLog log, int userId, string title)
    {
        try
        {
            log.AddOncePerDay(SharingEvent.FinishedWatching, userId, title);
        }
        catch (Exception e)
        {
            // The type alone: a message can hold a path.
            Trace.TraceWarning($"Logging a finished title failed: {e.GetType().Name}");
        }
    }

    private static bool IsWatched(SharedLibrary shared, int userId, int fileId) => shared.Progress.Get(userId, fileId)?.Watched == true;

    private static bool IsSound(ProgressEntry entry) =>
        double.IsFinite(entry.PositionS) && entry.PositionS is >= 0 and <= ProgressEntry.MaxSeconds
        && double.IsFinite(entry.DurationS) && entry.DurationS is >= 0 and <= ProgressEntry.MaxSeconds;

    private static IResult Stream(
        HttpContext context, int id, SharedLibrary shared, StreamRegistry streams, StreamWatch watch, bool isDownload)
    {
        var who = DeviceAuth.Viewer(context);
        if (Reachable(shared, who.Viewer, id) is not { } file) return ApiResults.Error(ApiErrorCode.NotFound);

        FileStream? opened = null;
        long length;
        string version;
        try
        {
            opened = FileStreamResult.OpenFile(file.FullPath);
            length = opened.Length;
            version = FileStreamResult.VersionOf(length, File.GetLastWriteTimeUtc(opened.SafeFileHandle));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            opened?.Dispose();
            return ApiResults.Error(FileStreamResult.ProblemWith(file.FullPath));
        }

        var source = opened;

        StreamLease lease;
        CancellationToken stop;
        try
        {
            lease = streams.Open(who, file, context.RequestAborted, out stop, isDownload);
        }
        catch (StreamRefusedException e)
        {
            source.Dispose();
            return ApiResults.Error(e.Code);
        }

        var started = false;
        try
        {
            // A token can die or access change after the checks above but before the session appeared, where neither
            // an event nor a re-check would have found this stream.
            if (!watch.IsSignedIn(who.Device.Id)) return ApiResults.Error(ApiErrorCode.Unauthorized);
            if (!watch.Reachable(who.Account.Id, id)) return ApiResults.Error(ApiErrorCode.NotFound);

            started = true;
            return new FileStreamResult(source, length, version, file.FullPath, streams, lease, stop);
        }
        finally
        {
            if (!started)
            {
                streams.Close(lease.Session);
                lease.Dispose();
                source.Dispose();
            }
        }
    }

    // The saved progress has the length only once this viewer has played the file. The probed one covers the rest.
    internal static ReachableFile? Reachable(SharedLibrary shared, Viewer viewer, int id)
    {
        if (shared.Access.File(viewer, id) is not { } file) return null;

        return file.DurationS is null ? file with { DurationS = shared.Files.Get(id)?.DurationS } : file;
    }
}
