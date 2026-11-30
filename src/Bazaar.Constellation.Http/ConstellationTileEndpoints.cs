using System.Text.Json;
using Bazaar.Contracts.Graph;
using Bazaar.Server.Constellation.Tiles;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Constellation.Http;

/// <summary>
/// The Constellation tile route (doc 19): <c>POST /constellation/tiles</c> returns the binary tile for one viewport. The route
/// only decodes the request and hands it to <see cref="IConstellationTileHandler"/>, which does the work. Errors are
/// <c>{"error": code}</c> with the statuses the core HTTP surface used before this route moved here.
/// </summary>
public static class ConstellationTileEndpoints
{
    private const int _maxTileBodyBytes = 4096;

    /// <summary>
    /// Maps the route behind the host's own guard (<c>HttpCallerGuard.Guarded</c>: plaintext refusal, bearer check, rate
    /// bucket), which runs the route with the signed-in principal. The module never references the core HTTP surface.
    /// </summary>
    public static IEndpointRouteBuilder MapBazaarConstellationRoutes(
        this IEndpointRouteBuilder routes,
        Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>> guard)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(guard);
        routes.MapPost("/constellation/tiles", Route(guard, TileAsync));
        routes.MapPost("/constellation/graph", Route(guard, GraphAsync));
        return routes;
    }

    // A RequestDelegate keeps the route free of reflection (the project is AOT compatible).
    private static RequestDelegate Route(
        Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>> guard,
        Func<HttpContext, PrincipalRef, Task<IResult>> run) =>
        async http => await (await guard(http, run)).ExecuteAsync(http).ConfigureAwait(false);

    /// <summary>
    /// The viewer for a principal (doc 19, "Visibility"): the owner sees the whole graph, an agent what the Vault grants it, and
    /// anyone else nothing. Without an <see cref="IGraphViewerFactory"/> an agent reads nothing.
    /// </summary>
    private static GraphViewer ViewerFor(PrincipalRef principal, IServiceProvider services) => principal.Kind switch
    {
        "owner" => GraphViewer.Owner,
        "agent" => services.GetService<IGraphViewerFactory>()?.ForAgent(principal.Id) ?? new GraphViewer(IsOwner: false, AgentOwner: null),
        _ => new GraphViewer(IsOwner: false, AgentOwner: null),
    };

    private static async Task<IResult> TileAsync(HttpContext http, PrincipalRef principal)
    {
        var length = http.Request.ContentLength;
        if (length is null or < 1) return Error(StatusCodes.Status400BadRequest, "bad_request");
        if (length > _maxTileBodyBytes) return Error(StatusCodes.Status413PayloadTooLarge, "too_large");

        ConstellationTileRequestBody? body;
        try
        {
            body = await JsonSerializer.DeserializeAsync(http.Request.Body, ConstellationTileJsonContext.Default.ConstellationTileRequestBody, http.RequestAborted);
        }
        catch (JsonException)
        {
            return Error(StatusCodes.Status400BadRequest, "bad_request");
        }

        if (body is null || string.IsNullOrWhiteSpace(body.ViewId)
            || !Enum.TryParse<ZoomTier>(body.Tier, ignoreCase: false, out var tier) || !Enum.IsDefined(tier))
            return Error(StatusCodes.Status400BadRequest, "bad_request");

        ViewportRequest request;
        try
        {
            request = new ViewportRequest(body.ViewId, body.GraphVersion, tier, body.MinX, body.MinY, body.MinZ, body.MaxX, body.MaxY, body.MaxZ, body.MaxNodes);
        }
        catch (ArgumentException)
        {
            return Error(StatusCodes.Status400BadRequest, "bad_request");
        }

        var viewer = ViewerFor(principal, http.RequestServices);
        var response = await http.RequestServices.GetRequiredService<IConstellationTileHandler>().HandleAsync(request, viewer, http.RequestAborted);
        http.Response.StatusCode = response.StatusCode;
        http.Response.ContentType = response.ContentType;
        await http.Response.Body.WriteAsync(response.Body, http.RequestAborted);
        return Results.Empty;
    }

    // The graph read: the pane's first paint (nodes and edges, or the clusters-only counts) for the signed-in viewer. No body is read.
    private static async Task<IResult> GraphAsync(HttpContext http, PrincipalRef principal)
    {
        var viewer = ViewerFor(principal, http.RequestServices);
        var handler = http.RequestServices.GetRequiredService<IConstellationGraphReadHandler>();
        var read = await handler.ReadAsync(viewer, http.RequestAborted);
        var response = new ConstellationGraphResponse(
            read.GraphVersion,
            read.ClustersOnly,
            read.NodeCount,
            [.. read.Nodes.Select(n => new ConstellationGraphNodeDto(n.Id, string.IsNullOrWhiteSpace(n.Label) ? n.Id : n.Label, n.Kind.ToString()))],
            [.. read.Edges.Select(e => new ConstellationGraphEdgeDto(e.From, e.To, e.Kind.ToString()))]);
        return Results.Json(response, ConstellationTileJsonContext.Default.ConstellationGraphResponse);
    }

    private static IResult Error(int status, string code) =>
        Results.Json(new ConstellationTileError(code), ConstellationTileJsonContext.Default.ConstellationTileError, statusCode: status);
}
