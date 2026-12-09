using System.Text.Json;
using Bazaar.Contracts.Releases;
using Bazaar.Contracts.Wire;
using Bazaar.Server.Rollout;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.UpdateFeed;

/// <summary>
/// The read-only feed routes (doc 37 sections 4b and 4e): <c>GET /updates/latest?os=</c> returns that OS's manifest and
/// <c>GET /updates/files/{name}</c> the archives it names. <c>GET /updates/sbom/{name}</c> serves the release's SBOM and signed attestation when the SBOM module wrote them. With no published manifest the manifest route is 404 and clients stay on
/// their build. The routes map only when the module registered a feed folder.
/// </summary>
/// <remarks>
/// With the rollout module composed (<see cref="IRolloutOfferFilter"/>, doc 49 sections 6 and 7) the manifest route also needs the caller's
/// <c>install</c> id and answers 404 for a halted build or an install outside the build's current ring, so the client stays on its build.
/// The archive route is not filtered: a file name is only known from a manifest the install was offered.
/// </remarks>
public static class UpdateFeedEndpoints
{
    /// <summary>Maps the routes when an <see cref="UpdateFeedLayout"/> is registered; otherwise maps nothing.</summary>
    public static IEndpointRouteBuilder MapBazaarUpdateFeed(this IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        if (routes.ServiceProvider.GetService<UpdateFeedLayout>() is not { } layout)
        {
            return routes;
        }

        routes.MapGet("/updates/latest", async (string? os, string? install, HttpContext context) =>
        {
            if (os is not ("linux" or "windows"))
            {
                return Results.BadRequest();
            }

            var path = layout.ManifestPath(os);
            if (!File.Exists(path))
            {
                return Results.NotFound();
            }

            if (context.RequestServices.GetService<IRolloutOfferFilter>() is { } filter)
            {
                if (string.IsNullOrEmpty(install))
                {
                    return Results.BadRequest();
                }

                ReleaseManifest? manifest;
                try
                {
                    manifest = JsonSerializer.Deserialize(await File.ReadAllBytesAsync(path, context.RequestAborted).ConfigureAwait(false), WireJsonContext.Default.ReleaseManifest);
                }
                catch (Exception e) when (e is JsonException or IOException or ArgumentException)
                {
                    return Results.NotFound();
                }

                if (manifest is null)
                {
                    return Results.NotFound();
                }

                var decision = await filter.DecideAsync(install, manifest.Channel.ToLowerInvariant(), manifest.AppVersion, context.RequestAborted).ConfigureAwait(false);
                if (!decision.Offered)
                {
                    return Results.NotFound();
                }
            }

            return Results.File(path, "application/json");
        });

        routes.MapGet("/updates/files/{name}", (string name) =>
        {
            if (!UpdateFeedLayout.IsSafeFileName(name))
            {
                return Results.NotFound();
            }

            var path = Path.Combine(layout.FilesDirectory, name);
            return File.Exists(path) ? Results.File(path, "application/octet-stream") : Results.NotFound();
        });

        routes.MapGet("/updates/sbom/{name}", (string name) =>
        {
            if (!UpdateFeedLayout.IsSafeFileName(name))
            {
                return Results.NotFound();
            }

            var path = Path.Combine(layout.SbomDirectory, name);
            return File.Exists(path) ? Results.File(path, "application/json") : Results.NotFound();
        });
        return routes;
    }
}
