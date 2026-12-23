using ReelCabin.Core.Remote;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ReelCabin.Server.Endpoints;

/// <summary>What is in a video file: its format, picture, sound and subtitles.</summary>
internal static class MediaInfo
{
    // Each answer runs ffprobe on the owner's PC, on a drive that may be streaming a film.
    private const int PerMinute = 30;
    private const int AtOnce = 2;

    public static void Map(IEndpointRouteBuilder api, SharedLibrary shared, TimeProvider time)
    {
        var budget = new RequestBudget(PerMinute, TimeSpan.FromMinutes(1), time);
        var running = new SemaphoreSlim(AtOnce);

        api.MapGet("files/{id:int}/media-info", async (HttpContext context, int id) =>
        {
            var device = DeviceAuth.Viewer(context);
            if (shared.Probe is not { } probe || shared.Access.File(device.Viewer, id) is not { } file)
                return ApiResults.Error(ApiErrorCode.NotFound);
            if (!budget.TryTake(device.Account.Id)) return ApiResults.Error(ApiErrorCode.Busy);

            await running.WaitAsync(context.RequestAborted);
            try
            {
                return await probe.ProbeAsync(file.FullPath, context.RequestAborted) is { } info
                    ? ApiResults.Ok(MediaInfoReply.Of(info))
                    : ApiResults.Error(FileStreamResult.ProblemWith(file.FullPath));
            }
            finally
            {
                running.Release();
            }
        });
    }
}
