using System.Globalization;
using ReelCabin.Core.Library;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ReelCabin.Server.Endpoints;

/// <summary>
/// The account's own collections. The viewer's <see cref="LocalLibrary"/> knows no others, so another account's id
/// answers as one that isn't there. An edit names the revision it was made on and is refused with
/// <see cref="ApiErrorCode.CollectionChanged"/> when <see cref="CollectionStore"/> finds it out of date. The store
/// decides that inside the transaction that writes, so of two devices racing one is told.
/// </summary>
internal static class Collections
{
    public static void Map(IEndpointRouteBuilder api, SharedLibrary shared)
    {
        api.MapGet("collections", (HttpContext context) =>
            ApiResults.Reread(Library.ViewerLibrary(context, shared).Collections(includeHidden: false)));

        api.MapPost("collections", async (HttpContext context) =>
        {
            if (await ApiResults.ReadJson<CreateCollectionRequest>(context) is not { } body || !IsName(body.Name) || body.Filter is { IsValid: false })
                return ApiResults.Error(ApiErrorCode.BadRequest);

            var library = Library.ViewerLibrary(context, shared);
            try
            {
                return Now(library, library.CreateCollection(body.Name!, Reachable(context, shared, body.TitleIds ?? []), body.Filter));
            }
            catch (InvalidOperationException)
            {
                // The account has as many as it can.
                return ApiResults.Error(ApiErrorCode.BadRequest);
            }
        });

        api.MapPut("collections/order", async (HttpContext context) =>
        {
            if (await ApiResults.ReadJson<CollectionOrderRequest>(context) is not { Ids: { } ids }) return ApiResults.Error(ApiErrorCode.BadRequest);

            Library.ViewerLibrary(context, shared).ReorderCollections(ids);
            return Results.NoContent();
        });

        api.MapPut("collections/{id:int}", async (HttpContext context, int id) =>
            await ApiResults.ReadJson<RenameCollectionRequest>(context) is { Revision: { } revision } body && IsName(body.Name)
                ? Edit(context, shared, id, library => library.RenameCollection(id, body.Name!, revision))
                : ApiResults.Error(ApiErrorCode.BadRequest));

        // One that is gone already is what was asked for.
        api.MapDelete("collections/{id:int}", (HttpContext context, int id) =>
        {
            if (!int.TryParse(context.Request.Query["revision"], NumberStyles.None, CultureInfo.InvariantCulture, out var revision))
                return ApiResults.Error(ApiErrorCode.BadRequest);

            try
            {
                Library.ViewerLibrary(context, shared).DeleteCollection(id, revision);
                return Results.NoContent();
            }
            catch (CollectionChangedException)
            {
                return ApiResults.Error(ApiErrorCode.CollectionChanged);
            }
        });

        api.MapPost("collections/{id:int}/titles", (HttpContext context, int id) =>
            EditTitles(context, shared, id, (library, titleIds, revision) => library.AddToCollection(id, titleIds, revision)));

        api.MapPost("collections/{id:int}/titles/remove", (HttpContext context, int id) =>
            EditTitles(context, shared, id, (library, titleIds, revision) => library.RemoveFromCollection(id, titleIds, revision)));

        api.MapPut("collections/{id:int}/order", async (HttpContext context, int id) =>
            await ApiResults.ReadJson<CollectionOrderRequest>(context) is { Ids: { } ids }
                ? Edit(context, shared, id, library => library.ReorderCollection(id, ids))
                : ApiResults.Error(ApiErrorCode.BadRequest));

        api.MapPut("collections/{id:int}/filter", async (HttpContext context, int id) =>
            await ApiResults.ReadJson<CollectionFilterRequest>(context) is { Filter: null or { IsValid: true } } body
                ? Edit(context, shared, id, library => library.SetCollectionFilter(id, body.Filter))
                : ApiResults.Error(ApiErrorCode.BadRequest));

        api.MapPut("collections/{id:int}/look", async (HttpContext context, int id) =>
            await ApiResults.ReadJson<CollectionLookRequest>(context) is { } body && new CollectionLook { Color = body.Color } is { IsValid: true } look
                ? Edit(context, shared, id, library => library.SetCollectionLook(id, look))
                : ApiResults.Error(ApiErrorCode.BadRequest));
    }

    private static async Task<IResult> EditTitles(
        HttpContext context, SharedLibrary shared, int id, Action<LocalLibrary, IReadOnlyCollection<int>, int> edit) =>
        await ApiResults.ReadJson<CollectionTitlesRequest>(context) is { TitleIds: { } titleIds, Revision: { } revision }
            ? Edit(context, shared, id, library => edit(library, Reachable(context, shared, titleIds), revision))
            : ApiResults.Error(ApiErrorCode.BadRequest);

    private static IResult Edit(HttpContext context, SharedLibrary shared, int id, Action<LocalLibrary> edit)
    {
        var library = Library.ViewerLibrary(context, shared);
        try
        {
            edit(library);
        }
        catch (CollectionChangedException)
        {
            return ApiResults.Error(ApiErrorCode.CollectionChanged);
        }
        catch (ArgumentException)
        {
            // The body was checked before this, so the collection is what's unknown.
            return ApiResults.Error(ApiErrorCode.NotFound);
        }

        return Now(library, id);
    }

    private static IResult Now(LocalLibrary library, int id) =>
        library.Collections(includeHidden: false).FirstOrDefault(c => c.Id == id) is { } collection
            ? ApiResults.Ok(collection)
            : ApiResults.Error(ApiErrorCode.NotFound);

    private static List<int> Reachable(HttpContext context, SharedLibrary shared, IReadOnlyList<int> titleIds)
    {
        var viewer = DeviceAuth.Viewer(context).Viewer;
        return titleIds.Distinct().Where(id => shared.Access.CanReachTitle(viewer, id)).ToList();
    }

    private static bool IsName(string? name) => !string.IsNullOrWhiteSpace(name) && name.Trim().Length <= CollectionStore.MaxNameLength;
}
