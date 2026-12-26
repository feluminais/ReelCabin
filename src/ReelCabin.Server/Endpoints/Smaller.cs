using ReelCabin.Addons;
using ReelCabin.Core.Library;
using ReelCabin.Core.Remote;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ReelCabin.Server.Endpoints;

/// <summary>
/// Downloading a file at a lower quality. The copy is made whole before its first byte goes out, because only then is its
/// length known and can a download that broke off go on. Every route checks what one for the file itself does.
/// </summary>
internal static class Smaller
{
    public static void Map(
        IEndpointRouteBuilder api, SharedLibrary shared, StreamRegistry streams, StreamWatch watch, QualitySessions quality, SmallerCopies copies)
    {
        api.MapPost("files/{id:int}/smaller", async (HttpContext context, int id) =>
        {
            var who = DeviceAuth.Viewer(context);
            if (!who.Account.CanDownload) return ApiResults.Error(ApiErrorCode.DownloadsOff);
            if (quality.Module is not { } module || Playback.Reachable(shared, who.Viewer, id) is not { } file)
                return ApiResults.Error(ApiErrorCode.NotFound);
            if (await ApiResults.ReadJson<SmallerCopyRequest>(context) is not { Choice: { Length: > 0 and <= Quality.LongestChoice } choice })
                return ApiResults.Error(ApiErrorCode.BadRequest);

            var onDisk = new FileInfo(file.FullPath);
            if (!onDisk.Exists) return ApiResults.Error(FileStreamResult.ProblemWith(file.FullPath));

            var version = FileStreamResult.VersionOf(onDisk.Length, onDisk.LastWriteTimeUtc);
            try
            {
                if (copies.Find(who.Device.Id, id, version, choice, module) is { } same) return Reply(same, file);

                // It is held for as long as the copy is being made, whatever becomes of this request.
                if (Quality.Enter(CancellationToken.None, who, file, choice, streams, watch, isDownload: true, out var lease, out _) is { } refused)
                    return refused;

                return Reply(await copies.BeginAsync(who, file, version, choice, module, lease, context.RequestAborted), file);
            }
            catch (AddonException e)
            {
                return ApiResults.Error(Quality.CodeOf(e.Error, file.FullPath));
            }
        });

        api.MapGet("smaller/{copy}", (HttpContext context, string copy) =>
            Find(context, copy, shared, quality, copies, out var found, out var file) ?? Reply(found, file));

        api.MapGet("smaller/{copy}/file", (HttpContext context, string copy) =>
        {
            if (Find(context, copy, shared, quality, copies, out var found, out var file) is { } problem) return problem;

            try
            {
                if (found.Copy!.State != SmallerCopyState.Ready)
                    return ApiResults.Error(found.Copy.State == SmallerCopyState.Working ? ApiErrorCode.QualityBusy : ApiErrorCode.NotFound);

                var length = found.Copy.Length;
                return Quality.Enter(
                    context.RequestAborted, DeviceAuth.Viewer(context), file, found.Choice, streams, watch, isDownload: true, out var lease, out var stop)
                    ?? new SmallerCopyResult(copies, found, length, streams, lease, stop);
            }
            catch (AddonException)
            {
                return ApiResults.Error(ApiErrorCode.NotFound);
            }
        });

        api.MapDelete("smaller/{copy}", (HttpContext context, string copy) =>
        {
            if (copies.Find(copy, DeviceAuth.Viewer(context).Device.Id, quality.Module) is not { } found) return ApiResults.Error(ApiErrorCode.NotFound);

            copies.End(found);
            return Results.NoContent();
        });
    }

    /// <returns>Why not, or null when the caller may have the copy.</returns>
    private static IResult? Find(
        HttpContext context, string id, SharedLibrary shared, QualitySessions quality, SmallerCopies copies, out DeviceCopy copy, out ReachableFile file)
    {
        var who = DeviceAuth.Viewer(context);
        (copy, file) = (null!, null!);
        if (!who.Account.CanDownload) return ApiResults.Error(ApiErrorCode.DownloadsOff);
        if (copies.Find(id, who.Device.Id, quality.Module) is not { } found || Playback.Reachable(shared, who.Viewer, found.FileId) is not { } reachable)
            return ApiResults.Error(ApiErrorCode.NotFound);

        (copy, file) = (found, reachable);
        return null;
    }

    private static IResult Reply(DeviceCopy copy, ReachableFile file)
    {
        try
        {
            var made = copy.Copy!;
            var state = made.State;
            return ApiResults.Ok(new SmallerCopyReply(
                copy.Id,
                state switch
                {
                    SmallerCopyState.Working => SmallerCopyProgress.Working,
                    SmallerCopyState.Ready => SmallerCopyProgress.Ready,
                    _ => SmallerCopyProgress.Failed,
                },
                state == SmallerCopyState.Ready ? 100 : (int)(made.Done * 100),
                state == SmallerCopyState.Ready ? made.Length : null,
                $"{Path.GetFileNameWithoutExtension(file.FileName)} ({copy.Choice}).{made.Extension}"));
        }
        catch (AddonException)
        {
            return ApiResults.Error(ApiErrorCode.NotFound);
        }
    }
}
