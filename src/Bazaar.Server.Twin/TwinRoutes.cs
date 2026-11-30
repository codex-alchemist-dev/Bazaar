using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Matching;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Twin;

/// <summary>
/// The host's authentication wrapper: runs <paramref name="run"/> with the authenticated caller, or answers the refusal itself
/// (401, 403, 429). The principal id and kind come from the connection, never from the request.
/// </summary>
public delegate Task<IResult> TwinGuard(HttpContext http, Func<HttpContext, Guid, string, Task<IResult>> run);

/// <summary>
/// HTTP route of the Twin (doc 25 "Pane models"): <c>GET /twin</c> returns the <c>bazaar.twin</c> pane descriptor as
/// <c>{ "kind", "title", "capability", "model" }</c>, the same envelope as <c>GET /analytics</c>. What the caller sees depends on who
/// they are: the owner sees every project, an agent or member only their projects, any other principal none.
/// </summary>
public static class TwinRoutes
{
    /// <summary>Principal kind text the host's connection authenticator uses for the owner.</summary>
    public const string OwnerKind = "owner";

    /// <summary>Principal kind text for an agent.</summary>
    public const string AgentKind = "agent";

    /// <summary>Principal kind text for a human member who is not the owner.</summary>
    public const string HumanKind = "human";

    /// <summary>Maps <c>GET /twin</c> onto <paramref name="routes"/>.</summary>
    public static IEndpointRouteBuilder MapTwin(this IEndpointRouteBuilder routes, TwinGuard guarded)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(guarded);

        // A RequestDelegate with method metadata keeps the route free of reflection (AOT-safe).
        RequestDelegate pane = async http =>
        {
            var result = await guarded(http, PaneAsync);
            await result.ExecuteAsync(http);
        };
        routes.Map("/twin", pane).WithMetadata(new HttpMethodMetadata(["GET"]));
        return routes;
    }

    /// <summary>The viewer for a principal kind and id. An unknown kind sees nothing.</summary>
    public static TwinViewer ViewerOf(Guid principalId, string kind) => kind switch
    {
        OwnerKind => TwinViewer.Owner,
        AgentKind => new TwinViewer(TwinViewerKind.Agent, principalId.ToString("D")),
        HumanKind => new TwinViewer(TwinViewerKind.Member, principalId.ToString("D")),
        _ => TwinViewer.None,
    };

    private static async Task<IResult> PaneAsync(HttpContext http, Guid principalId, string kind)
    {
        var pane = http.RequestServices.GetRequiredService<ITwinPane>();
        var descriptor = await pane.BuildAsync(ViewerOf(principalId, kind), http.RequestAborted);

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("kind", descriptor.Kind);
            writer.WriteString("title", descriptor.Title);
            writer.WriteString("capability", descriptor.Capability);
            writer.WritePropertyName("model");
            descriptor.Model.WriteTo(writer);
            writer.WriteEndObject();
        }

        return Results.Bytes(stream.ToArray(), "application/json");
    }
}
