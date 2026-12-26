using System.Text.Json;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Remote;
using Microsoft.AspNetCore.Http;

namespace ReelCabin.Server;

internal static class ApiResults
{
    public static IResult Ok<T>(T value) => Results.Json(value, ApiJson.Options);

    /// <inheritdoc cref="RereadResult{T}"/>
    public static IResult Reread<T>(T value) => new RereadResult<T>(value);

    public static IResult Error(ApiErrorCode code) => Results.Json(ApiErrorBody.For(code), ApiJson.Options, statusCode: StatusOf(code));

    /// <summary>The answer when the owner's metadata source gave none: not found, with the reason for a viewer that reads it.</summary>
    public static IResult NoAnswer(MetadataProblem? problem) => Results.Json(
        ApiErrorBody.For(ApiErrorCode.NotFound) with { Problem = problem }, ApiJson.Options, statusCode: StatusOf(ApiErrorCode.NotFound));

    /// <returns>Null for a body that isn't the JSON of a <typeparamref name="T"/>.</returns>
    /// <exception cref="BadHttpRequestException">The body broke a limit. <see cref="SharingServer.MapTo"/> answers it.</exception>
    public static async Task<T?> ReadJson<T>(HttpContext context)
        where T : class
    {
        try
        {
            return await JsonSerializer.DeserializeAsync<T>(context.Request.Body, ApiJson.Options, context.RequestAborted);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // 401 means only "this token is no good", which a client takes as being signed out. A wrong password isn't that.
    private static int StatusOf(ApiErrorCode code) => code switch
    {
        ApiErrorCode.NotFound or ApiErrorCode.FileMissing => StatusCodes.Status404NotFound,
        ApiErrorCode.Unauthorized => StatusCodes.Status401Unauthorized,
        ApiErrorCode.InviteDead => StatusCodes.Status410Gone,
        ApiErrorCode.WrongPassword or ApiErrorCode.WrongCode or ApiErrorCode.Disabled or ApiErrorCode.StreamStopped
            or ApiErrorCode.DownloadsOff => StatusCodes.Status403Forbidden,
        ApiErrorCode.NameTaken or ApiErrorCode.CollectionChanged => StatusCodes.Status409Conflict,
        ApiErrorCode.Locked or ApiErrorCode.TooManyStreams => StatusCodes.Status429TooManyRequests,
        ApiErrorCode.DriveUnavailable or ApiErrorCode.Busy or ApiErrorCode.QualityBusy => StatusCodes.Status503ServiceUnavailable,
        ApiErrorCode.TooLarge => StatusCodes.Status413PayloadTooLarge,
        _ => StatusCodes.Status400BadRequest,
    };
}
