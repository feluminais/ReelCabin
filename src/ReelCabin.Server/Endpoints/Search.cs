using System.Globalization;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Remote;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ReelCabin.Server.Endpoints;

/// <summary>
/// Search, TMDB details and posters. TMDB is asked with the owner's key on the viewer's behalf: the key stays in
/// <see cref="SharedLibrary.SearchFor"/>'s provider and no reply carries it.
/// </summary>
internal static class Search
{
    // Every request here goes out on the owner's key and connection. A person typing and opening titles stays far below
    // these, and one image miss adds a file to the owner's drive. The hourly shares keep one account to a small part of
    // the owner's own allowance (ApiBudget: 2,000 TMDB and 150 OMDb calls an hour), so a looping client can't leave the
    // owner's search and identification answering "limited".
    private const int TmdbCallsPerMinute = 120;
    private const int TmdbCallsPerHour = 300;
    private const int OmdbCallsPerHour = 20;
    private const int ImageDownloadsPerHour = 1_000;

    // Each name in a filter can cost a request of its own.
    private const int MaxTags = 8;

    public static void Map(IEndpointRouteBuilder api, SharedLibrary shared, TimeProvider time)
    {
        var minute = new RequestBudget(TmdbCallsPerMinute, TimeSpan.FromMinutes(1), time);
        var hour = new RequestBudget(TmdbCallsPerHour, TimeSpan.FromHours(1), time);
        var omdbHour = new RequestBudget(OmdbCallsPerHour, TimeSpan.FromHours(1), time);
        var downloads = new RequestBudget(ImageDownloadsPerHour, TimeSpan.FromHours(1), time);
        var tmdb = new Shares(minute, hour);
        Saved.Map(api, shared, context => tmdb.TryTake(UserOf(context))); // saving a title asks TMDB for it

        api.MapGet("search/local", (HttpContext context) =>
            Library.Limited(context, SearchService.MaxLibraryResults, limit =>
                ApiResults.Ok(Library.ViewerLibrary(context, shared).SearchLocal(context.Request.Query["q"].ToString(), limit))));

        api.MapGet("search", async (HttpContext context) =>
        {
            if (!tmdb.TryTake(UserOf(context))) return ApiResults.Error(ApiErrorCode.Busy);

            var results = await SearchFor(context, shared).SearchAsync(context.Request.Query["q"].ToString(), context.RequestAborted);
            return ApiResults.Ok(results);
        });

        api.MapGet("search/people/{personId:int}", async (HttpContext context, int personId) =>
        {
            if (!tmdb.TryTake(UserOf(context))) return ApiResults.Error(ApiErrorCode.Busy);

            var answer = await SearchFor(context, shared).GetPersonCreditsAsync(personId, context.RequestAborted);
            return answer.Value is { } credits ? ApiResults.Ok(credits) : ApiResults.NoAnswer(answer.Problem);
        });

        // Who the person is. search/people/{id} has their titles.
        api.MapGet("search/people/{personId:int}/details", async (HttpContext context, int personId) =>
        {
            if (!tmdb.TryTake(UserOf(context))) return ApiResults.Error(ApiErrorCode.Busy);

            var answer = await SearchFor(context, shared).GetPersonAsync(personId, context.RequestAborted);
            return answer.Value is { } person ? ApiResults.Ok(person) : ApiResults.NoAnswer(answer.Problem);
        });

        api.MapGet("search/discover", async (HttpContext context) =>
        {
            if (!tmdb.TryTake(UserOf(context))) return ApiResults.Error(ApiErrorCode.Busy);

            var query = context.Request.Query;
            var filter = new TitleFilter(
                Text: Value(query["text"]), Genre: Value(query["genre"]), Actor: Value(query["actor"]), Director: Value(query["director"]),
                Decade: Number(query["decade"]), YearFrom: Number(query["yearFrom"]), YearTo: Number(query["yearTo"]),
                Kind: Named<TitleKind>(query["kind"]), Runtime: Named<RuntimeBand>(query["runtime"]), Language: Value(query["language"]),
                MinRating: double.TryParse(query["minRating"], NumberStyles.Float, CultureInfo.InvariantCulture, out var min) ? min : null)
            {
                Tags = query["tag"].Take(MaxTags).Select(TagOf).OfType<TitleTag>().ToList() is { Count: > 0 } tags ? tags : [],
            };
            var answer = await SearchFor(context, shared).DiscoverAsync(
                new DiscoverQuery(filter, Number(query["personId"]),
                    bool.TryParse(query["acting"], out var acting) && acting,
                    bool.TryParse(query["directing"], out var directing) && directing,
                    Named<DiscoverOrder>(query["order"]) ?? DiscoverOrder.Popular),
                context.RequestAborted);
            return answer.Value is { } titles ? ApiResults.Ok(titles) : ApiResults.NoAnswer(answer.Problem);
        });

        // cast=true: the title page's call, with every actor the source lists (ISearchService.GetDetailsWithCastAsync).
        api.MapGet("online/{kind}/{tmdbId:int}", async (HttpContext context, string kind, int tmdbId, bool? cast) =>
        {
            if (KindOf(kind) is not { } titleKind) return ApiResults.Error(ApiErrorCode.NotFound);
            if (!tmdb.TryTake(UserOf(context))) return ApiResults.Error(ApiErrorCode.Busy);

            var search = SearchFor(context, shared);
            var answer = cast == true
                ? await search.GetDetailsWithCastAsync(tmdbId, titleKind, context.RequestAborted)
                : await search.GetOnlineDetailsAsync(tmdbId, titleKind, context.RequestAborted);
            return answer.Value is { } details ? ApiResults.Ok(details with { From = Sent(details.From) }) : ApiResults.NoAnswer(answer.Problem);
        });

        // omdb=true asks for IMDb's scores as OMDb's API has them beside the IMDb pack's.
        api.MapGet("online/tv/{tmdbId:int}/seasons/{season:int}", async (HttpContext context, int tmdbId, int season, bool? omdb) =>
        {
            if (!tmdb.TryTake(UserOf(context))) return ApiResults.Error(ApiErrorCode.Busy);

            // Past its OMDb share the season comes without OMDb's scores. The IMDb pack's still show.
            var withOmdb = omdb == true && omdbHour.TryTake(UserOf(context));
            var answer = await SearchFor(context, shared).GetOnlineSeasonAsync(tmdbId, season, withOmdb, context.RequestAborted);
            return answer.Value is { } details ? ApiResults.Ok(details with { From = Sent(details.From) }) : ApiResults.NoAnswer(answer.Problem);
        });

        api.MapGet("images/{width:int}/{name}", async (HttpContext context, int width, string name) =>
        {
            // Only a TMDB file name and a width the cache keeps. The cache turns the name into a path of its own.
            if (width is not (185 or 300 or 342 or 780) || !TmdbImageName.IsValid(name)) return ApiResults.Error(ApiErrorCode.NotFound);

            // What's on disk costs nothing. A miss is a download, so it needs room and a share of the budget.
            var cached = shared.Images.Has("/" + name, width);
            if (!cached && (!shared.Images.HasRoom() || !downloads.TryTake(UserOf(context)))) return ApiResults.Error(ApiErrorCode.NotFound);

            if (await shared.Images.GetAsync("/" + name, width, context.RequestAborted) is not { } path) return ApiResults.Error(ApiErrorCode.NotFound);

            try
            {
                var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: true);
                return Results.Stream(stream, name.EndsWith(".png", StringComparison.Ordinal) ? "image/png" : "image/jpeg");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return ApiResults.Error(ApiErrorCode.NotFound);
            }
        });
    }

    private static int UserOf(HttpContext context) => DeviceAuth.Viewer(context).Account.Id;

    // A request needs room in the minute and in the hour.
    private sealed class Shares(RequestBudget minute, RequestBudget hour)
    {
        public bool TryTake(int userId) => minute.TryTake(userId) && hour.TryTake(userId);
    }

    // A viewer's PC from before Wikidata was a source can't read its name.
    private static TitleSource Sent(TitleSource from) => from & ~TitleSource.Wikidata;

    private static string? Value(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static int? Number(string? value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;

    private static T? Named<T>(string? value)
        where T : struct, Enum => Enum.TryParse<T>(value, out var named) && Enum.IsDefined(named) ? named : null;

    // "Keywords:heist"
    private static TitleTag? TagOf(string? text) =>
        text?.Split(':', 2) is [var field, var value] && Named<TitleFields>(field) is { } known && value.Length > 0 ? new TitleTag(known, value) : null;

    // Built for this viewer: its library and the viewer it filters by must be the same one.
    private static ISearchService SearchFor(HttpContext context, SharedLibrary shared) =>
        shared.SearchFor(DeviceAuth.Viewer(context).Viewer);

    internal static TitleKind? KindOf(string kind) => kind switch
    {
        "movie" => TitleKind.Movie,
        "tv" => TitleKind.Show,
        _ => null,
    };

}
