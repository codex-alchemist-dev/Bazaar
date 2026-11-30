using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Dashboard;

/// <summary>
/// Runs <paramref name="run"/> for an authenticated caller, or returns the failure (403, 401, 429) itself. The host implements it over its
/// HTTP guard, so this module never references Bazaar.Server.
/// </summary>
public delegate Task<IResult> DashboardGuard(HttpContext http, Func<HttpContext, DashboardViewer, Task<IResult>> run);

/// <summary>
/// <c>GET /dashboard/since-last-seen?since=&lt;ISO-8601&gt;</c> [PROPOSED, docs/design/02]. Returns
/// <c>{ "sections": [ { "title": "...", "items": [ { "label": "...", "value": "..." } ] } ] }</c>, the model the client's
/// <c>DashboardPaneViewModel</c> reads. A bad <c>since</c> is 400 <c>bad_since</c>.
/// </summary>
public static class DashboardRoutes
{
    public const string Path = "/dashboard/since-last-seen";

    public static IEndpointRouteBuilder MapBazaarDashboard(this IEndpointRouteBuilder app, DashboardGuard guarded)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(guarded);

        app.MapGet(Path, async (HttpContext http) =>
        {
            var result = await guarded(http, HandleAsync).ConfigureAwait(false);
            await result.ExecuteAsync(http).ConfigureAwait(false);
        });
        return app;
    }

    private static async Task<IResult> HandleAsync(HttpContext http, DashboardViewer viewer)
    {
        DateTimeOffset? since = null;
        if (http.Request.Query.TryGetValue("since", out var raw) && raw.ToString() is { Length: > 0 } text)
        {
            if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind | DateTimeStyles.AssumeUniversal, out var parsed))
            {
                return Results.Json(new { error = "bad_since" }, statusCode: StatusCodes.Status400BadRequest);
            }

            since = parsed;
        }

        var assembler = http.RequestServices.GetRequiredService<DashboardAssembler>();
        var sections = await assembler.AssembleAsync(viewer, since, http.RequestAborted).ConfigureAwait(false);
        return Results.Json(new
        {
            sections = sections.Select(s => new { title = s.Title, items = s.Items.Select(i => new { label = i.Label, value = i.Value }) }),
        });
    }
}
