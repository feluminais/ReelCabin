using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ReelCabin.Server.Endpoints;

/// <summary>
/// The account's own watchlist, shown as Saved. No route takes an account: whose list it is comes from the token alone.
/// </summary>
internal static class Saved
{
    /// <param name="api">The group behind <see cref="DeviceAuth"/>.</param>
    /// <param name="shared">Where the lists come from.</param>
    /// <param name="tryAsk">Takes a share of the account's TMDB calls. False when it has none left.</param>
    public static void Map(IEndpointRouteBuilder api, SharedLibrary shared, Func<HttpContext, bool> tryAsk)
    {
        // Newest first.
        api.MapGet("saved", (HttpContext context) => ApiResults.Reread(ListOf(context, shared).Entries()));

        api.MapPut("saved/{kind}/{tmdbId:int}", async (HttpContext context, string kind, int tmdbId) =>
        {
            if (Search.KindOf(kind) is not { } titleKind) return ApiResults.Error(ApiErrorCode.NotFound);
            if (await ApiResults.ReadJson<SavedPlaces>(context) is not { } body) return ApiResults.Error(ApiErrorCode.BadRequest);
            if (!tryAsk(context)) return ApiResults.Error(ApiErrorCode.Busy);

            var list = ListOf(context, shared);
            try
            {
                if (body.Added is { } added)
                {
                    var places = (body.Collections ?? []).Select(c => (c.CollectionId, c.Position)).ToList();
                    await list.RestoreAsync(tmdbId, titleKind, new RemovedPlaces(added.ToUniversalTime(), places), context.RequestAborted);
                }
                else
                {
                    await list.AddAsync(tmdbId, titleKind, context.RequestAborted);
                }

                return Results.NoContent();
            }
            catch (MetadataUnavailableException e)
            {
                return ApiResults.NoAnswer(e.Problem);
            }
            catch (InvalidOperationException)
            {
                // The account has as many as it can.
                return ApiResults.Error(ApiErrorCode.BadRequest);
            }
        });

        // One that is gone already is what was asked for.
        api.MapDelete("saved/{kind}/{tmdbId:int}", (HttpContext context, string kind, int tmdbId) =>
        {
            if (Search.KindOf(kind) is not { } titleKind) return ApiResults.Error(ApiErrorCode.NotFound);

            var places = ListOf(context, shared).Remove(tmdbId, titleKind)?.Places;
            return ApiResults.Ok(new SavedPlaces(places?.Added, places?.Collections.Select(c => new CollectionPlace(c.CollectionId, c.Position)).ToList()));
        });
    }

    private static Watchlist ListOf(HttpContext context, SharedLibrary shared) => shared.SavedFor(DeviceAuth.Viewer(context).Viewer);
}
