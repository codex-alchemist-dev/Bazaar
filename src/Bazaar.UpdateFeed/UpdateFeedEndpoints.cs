using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.UpdateFeed;

/// <summary>
/// The read-only feed routes (doc 37 sections 4b and 4e): <c>GET /updates/latest?os=</c> returns that OS's manifest and
/// <c>GET /updates/files/{name}</c> the archives it names. With no published manifest the manifest route is 404 and clients stay on
/// their build. The routes map only when the module registered a feed folder.
/// </summary>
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

        routes.MapGet("/updates/latest", (string? os) =>
        {
            if (os is not ("linux" or "windows"))
            {
                return Results.BadRequest();
            }

            var path = layout.ManifestPath(os);
            return File.Exists(path) ? Results.File(path, "application/json") : Results.NotFound();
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
        return routes;
    }
}
