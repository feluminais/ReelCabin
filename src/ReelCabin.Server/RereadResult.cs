using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using ReelCabin.Core.Remote;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;

namespace ReelCabin.Server;

/// <summary>
/// JSON a viewer reads again after each change, such as the list of movies, which can be megabytes. It goes out
/// compressed to a viewer that reads gzip, and one that names the tag of the very same answer is told 304 instead.
/// </summary>
internal sealed class RereadResult<T>(T value) : IResult
{
    private const int TagBytes = 16;

    public async Task ExecuteAsync(HttpContext httpContext)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(value, ApiJson.Options);

        // Weak: the same answer has one tag, compressed or not.
        var tag = new EntityTagHeaderValue($"\"{Convert.ToHexStringLower(SHA256.HashData(body).AsSpan(0, TagBytes))}\"", isWeak: true);
        var request = httpContext.Request.GetTypedHeaders();
        var response = httpContext.Response;
        response.GetTypedHeaders().ETag = tag;
        if (request.IfNoneMatch.Any(has => has.Compare(tag, useStrongComparison: false)))
        {
            response.StatusCode = StatusCodes.Status304NotModified;
            return;
        }

        response.ContentType = "application/json; charset=utf-8";
        response.Headers.Vary = HeaderNames.AcceptEncoding;
        if (!request.AcceptEncoding.Any(encoding => encoding.Value.Equals("gzip", StringComparison.OrdinalIgnoreCase) && encoding.Quality is not 0))
        {
            response.ContentLength = body.Length;
            await response.Body.WriteAsync(body, httpContext.RequestAborted);
            return;
        }

        response.Headers.ContentEncoding = "gzip";
        await using var packed = new GZipStream(response.Body, CompressionLevel.Fastest, leaveOpen: true);
        await packed.WriteAsync(body, httpContext.RequestAborted);
    }
}
