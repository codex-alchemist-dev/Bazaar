using System.Globalization;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Wire.Connection;
using Cdax.Blob;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Blobs.Http;

/// <summary>
/// The blob routes of the authenticated HTTP surface (doc 02 WP10). <c>POST /blobs</c> opens a resumable upload
/// (<c>Upload-Length</c>, optional <c>Upload-Sha256</c>), <c>HEAD|PATCH /blobs/uploads/{id}</c> reports the offset or appends a chunk
/// at <c>Upload-Offset</c>, and <c>GET /blobs/{hash}</c> serves a blob with range support; a non-viewer gets 404. Errors never carry
/// paths or internal detail.
/// </summary>
public static class BlobEndpoints
{
    /// <summary>
    /// Maps the blob routes behind the host's own guard (<c>HttpCallerGuard.Guarded</c>: plaintext refusal, bearer check, rate
    /// bucket), which runs each route with the signed-in principal. Services are looked up per request, so a missing one answers 500
    /// as any unregistered service does.
    /// </summary>
    public static IEndpointRouteBuilder MapBazaarBlobRoutes(
        this IEndpointRouteBuilder routes,
        Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>> guard)
    {
        ArgumentNullException.ThrowIfNull(guard);
        routes.MapPost("/blobs", Route(guard, CreateUploadAsync));
        routes.MapMethods("/blobs/uploads/{id}", ["HEAD"], Route(guard, UploadStatusAsync));
        routes.MapMethods("/blobs/uploads/{id}", ["PATCH"], Route(guard, AppendAsync));
        routes.MapGet("/blobs/{hash}", Route(guard, DownloadAsync));
        return routes;
    }

    // A RequestDelegate keeps the routes free of reflection (the project is AOT compatible).
    private static RequestDelegate Route(
        Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>> guard,
        Func<HttpContext, PrincipalRef, Task<IResult>> run) =>
        async http => await (await guard(http, run).ConfigureAwait(false)).ExecuteAsync(http).ConfigureAwait(false);

    private static async Task<IResult> CreateUploadAsync(HttpContext http, PrincipalRef principal)
    {
        var options = http.RequestServices.GetRequiredService<BlobHttpOptions>();
        if (!long.TryParse(http.Request.Headers["Upload-Length"].ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var length) || length < 1)
            return Error(StatusCodes.Status400BadRequest, "bad_upload_length");
        var max = options.MaxBlobBytes;
        try
        {
            if (http.RequestServices.GetService<IBlobSizeLimit>() is { } limit
                && await limit.GetMaxBytesAsync(http.RequestAborted).ConfigureAwait(false) is { } configured)
                max = Math.Clamp(configured, 1, BlobHttpOptions.BlobCeilingBytes);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A limit source that cannot answer (or is not resolvable) leaves the module's own option in force.
        }
        if (length > max) return Error(StatusCodes.Status413PayloadTooLarge, "too_large");

        string? declared = null;
        var declaredHeader = http.Request.Headers["Upload-Sha256"].ToString();
        if (declaredHeader.Length > 0)
        {
            if (!BlobIds.TryNormalizeHash(declaredHeader, out var normalized)) return Error(StatusCodes.Status400BadRequest, "bad_hash");
            declared = normalized;
        }

        UploadSession? session;
        try
        {
            session = await http.RequestServices.GetRequiredService<IBlobStore>()
                .CreateUploadAsync(principal.Id, length, declared, http.RequestAborted);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return StorageUnavailable(http);
        }
        if (session is null) return Error(StatusCodes.Status429TooManyRequests, "too_many_uploads");
        return Results.Json(new { upload_id = session.Id, offset = 0L, length }, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> UploadStatusAsync(HttpContext http, PrincipalRef principal)
    {
        var session = await http.RequestServices.GetRequiredService<IBlobStore>().GetUploadAsync(principal.Id, RouteId(http), http.RequestAborted);
        if (session is null) return Error(StatusCodes.Status404NotFound, "not_found");
        http.Response.Headers["Upload-Offset"] = session.Offset.ToString(CultureInfo.InvariantCulture);
        http.Response.Headers["Upload-Length"] = session.Length.ToString(CultureInfo.InvariantCulture);
        return Results.NoContent();
    }

    private static async Task<IResult> AppendAsync(HttpContext http, PrincipalRef principal)
    {
        var options = http.RequestServices.GetRequiredService<BlobHttpOptions>();
        if (!long.TryParse(http.Request.Headers["Upload-Offset"].ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var offset))
            return Error(StatusCodes.Status400BadRequest, "bad_offset");

        // The size is checked from the header before a byte of the body is read.
        if (http.Request.ContentLength is not { } count) return Error(StatusCodes.Status411LengthRequired, "length_required");
        if (count < 1) return Error(StatusCodes.Status400BadRequest, "empty_chunk");
        if (count > options.MaxChunkBytes) return Error(StatusCodes.Status413PayloadTooLarge, "chunk_too_large");
        var limit = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (limit is { IsReadOnly: false }) limit.MaxRequestBodySize = count;

        var result = await http.RequestServices.GetRequiredService<IBlobStore>()
            .AppendAsync(principal.Id, RouteId(http), offset, http.Request.Body, count, http.RequestAborted);
        http.Response.Headers["Upload-Offset"] = result.Offset.ToString(CultureInfo.InvariantCulture);
        return result.Status switch
        {
            AppendStatus.Accepted => Results.NoContent(),
            AppendStatus.Completed => Results.Json(new { hash = result.Hash, size = result.Offset }),
            AppendStatus.OffsetMismatch => Error(StatusCodes.Status409Conflict, "offset_mismatch"),
            AppendStatus.HashMismatch => Error(StatusCodes.Status422UnprocessableEntity, "hash_mismatch"),
            AppendStatus.BadChunk => Error(StatusCodes.Status400BadRequest, "bad_chunk"),
            AppendStatus.StorageUnavailable => StorageUnavailable(http),
            _ => Error(StatusCodes.Status404NotFound, "not_found"),
        };
    }

    private static async Task<IResult> DownloadAsync(HttpContext http, PrincipalRef principal)
    {
        if (!BlobIds.TryNormalizeHash(RouteId(http, "hash"), out var id)) return Error(StatusCodes.Status404NotFound, "not_found");
        var services = http.RequestServices;
        if (!await services.GetRequiredService<IBlobReadAccess>().CanReadAsync(id, ToViewer(principal), http.RequestAborted))
            return Error(StatusCodes.Status404NotFound, "not_found");
        var blob = await services.GetRequiredService<IBlobStore>().OpenAsync(id, http.RequestAborted);
        if (blob is null) return Error(StatusCodes.Status404NotFound, "not_found");

        http.Response.Headers.XContentTypeOptions = "nosniff";
        http.Response.Headers.CacheControl = "private, no-store";
        return Results.Stream(blob.Content, "application/octet-stream", fileDownloadName: id, entityTag: new Microsoft.Net.Http.Headers.EntityTagHeaderValue($"\"{id}\""), enableRangeProcessing: true);
    }

    private static string RouteId(HttpContext http, string key = "id") => http.Request.RouteValues[key]?.ToString() ?? string.Empty;

    private static GcPrincipal ToViewer(PrincipalRef principal) => new(
        principal.Id,
        principal.Kind switch
        {
            "owner" => PrincipalKind.Owner,
            "agent" => PrincipalKind.Agent,
            _ => PrincipalKind.Human,
        },
        string.Empty);

    // A full, missing or unwritable volume is a retryable server condition, not a client error.
    private static IResult StorageUnavailable(HttpContext http)
    {
        http.Response.Headers.RetryAfter = "30";
        return Error(StatusCodes.Status507InsufficientStorage, "storage_unavailable");
    }

    private static IResult Error(int status, string code) => Results.Json(new { error = code }, statusCode: status);
}
