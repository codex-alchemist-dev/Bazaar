using System.Text;
using System.Text.Json;
using Bazaar.Degradation;
using Bazaar.Host.Endpoints;
using Bazaar.Secrets;
using Bazaar.Server.Http.Auth;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.CredentialBroker.Rotation.Postgres;

/// <summary>
/// The owner-only routes of the manual GitHub App key upload (doc 48 section 10). Registered by this module, so a host without the seams maps
/// nothing. The caller is authenticated by <see cref="HttpCallerGuard"/> and must be the owner principal; every other principal gets 403 before the
/// body is read. The key is read from the request body only, validated and stored by <see cref="IGitHubAppKeyUploads"/>, and never logged, audited,
/// echoed or put in a URL. Answers carry a short code only.
/// <list type="bullet">
/// <item><c>POST /api/broker/v1/rotation/github-app-key/{agentId}</c> with <c>{"privateKeyPem":"..."}</c>: 200 stored; 400 invalid_key; 404 no_pending_rotation or unknown_app; 409 key_unchanged; 413 too_large; 503 unavailable.</item>
/// <item><c>GET /api/broker/v1/rotation/github-app-key/pending</c>: the agent ids that wait for a key.</item>
/// </list>
/// </summary>
internal sealed class GitHubAppKeyUploadEndpoints : IModuleEndpoints
{
    /// <summary>Route of the upload; <c>{agentId}</c> names the App's agent.</summary>
    internal const string UploadTemplate = "/api/broker/v1/rotation/github-app-key/{agentId}";

    /// <summary>Route of the list of pending uploads.</summary>
    internal const string PendingRoute = "/api/broker/v1/rotation/github-app-key/pending";

    /// <summary>Largest accepted body, in bytes (an RSA 4096 key in PEM is under 4 KiB).</summary>
    internal const int MaxBodyBytes = 16 * 1024;

    private const string _ownerKind = "owner";

    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        routes.MapGet(PendingRoute, Route(PendingAsync));
        routes.MapPost(UploadTemplate, Route(UploadAsync));
    }

    // A RequestDelegate keeps the routes free of reflection (the project is AOT compatible).
    private static RequestDelegate Route(Func<HttpContext, Task<IResult>> run) =>
        async http => await (await HttpCallerGuard.Guarded(http, async (h, principal) =>
        {
            if (!string.Equals(principal.Kind, _ownerKind, StringComparison.Ordinal))
            {
                return Error(StatusCodes.Status403Forbidden, "denied");
            }

            try
            {
                return await run(h).ConfigureAwait(false);
            }
            catch (PartUnavailableException)
            {
                return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
            }
        }).ConfigureAwait(false)).ExecuteAsync(http).ConfigureAwait(false);

    private static async Task<IResult> PendingAsync(HttpContext http)
    {
        if (http.RequestServices.GetService<IGitHubAppKeyUploads>() is not { } uploads)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }

        var agents = await uploads.ListPendingAsync(http.RequestAborted).ConfigureAwait(false);
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteStartArray("agents");
            foreach (var agent in agents)
            {
                w.WriteStringValue(agent);
            }

            w.WriteEndArray();
            w.WriteEndObject();
        }

        return Results.Text(Encoding.UTF8.GetString(stream.ToArray()), "application/json; charset=utf-8");
    }

    private static async Task<IResult> UploadAsync(HttpContext http)
    {
        if (http.RequestServices.GetService<IGitHubAppKeyUploads>() is not { } uploads)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }

        var agentId = http.Request.RouteValues["agentId"] as string ?? string.Empty;
        if (http.Request.ContentLength > MaxBodyBytes)
        {
            return Error(StatusCodes.Status413PayloadTooLarge, "too_large");
        }

        string? pem;
        try
        {
            using var limited = new MemoryStream();
            var buffer = new byte[4096];
            int read;
            while ((read = await http.Request.Body.ReadAsync(buffer, http.RequestAborted).ConfigureAwait(false)) > 0)
            {
                if (limited.Length + read > MaxBodyBytes)
                {
                    return Error(StatusCodes.Status413PayloadTooLarge, "too_large");
                }

                limited.Write(buffer, 0, read);
            }

            using var document = JsonDocument.Parse(limited.ToArray());
            pem = document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("privateKeyPem", out var value)
                && value.ValueKind == JsonValueKind.String
                    ? value.GetString()
                    : null;
        }
        catch (JsonException)
        {
            pem = null;
        }

        if (string.IsNullOrWhiteSpace(pem))
        {
            return Error(StatusCodes.Status400BadRequest, "invalid_key");
        }

        return await uploads.SubmitAsync(agentId, pem, http.RequestAborted).ConfigureAwait(false) switch
        {
            GitHubAppKeyUploadResult.Stored => Results.Text("{\"status\":\"stored\"}", "application/json; charset=utf-8"),
            GitHubAppKeyUploadResult.InvalidKey => Error(StatusCodes.Status400BadRequest, "invalid_key"),
            GitHubAppKeyUploadResult.KeyUnchanged => Error(StatusCodes.Status409Conflict, "key_unchanged"),
            GitHubAppKeyUploadResult.UnknownApp => Error(StatusCodes.Status404NotFound, "unknown_app"),
            _ => Error(StatusCodes.Status404NotFound, "no_pending_rotation"),
        };
    }

    private static IResult Error(int status, string code) =>
        Results.Text("{\"error\":\"" + code + "\"}", "application/json; charset=utf-8", statusCode: status);
}
