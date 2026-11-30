using System.Globalization;
using Bazaar.Contracts.Gc;
using Bazaar.Search;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Bazaar.Search.Http;

/// <summary>
/// The search route (doc 02 WP10): <c>GET /search?gc=&amp;q=&amp;limit=</c> searches one GC and answers only the hits the caller
/// may read. The module maps the route behind the host's own guard (<c>HttpSurfaceEndpoints.Guarded</c>: plaintext refusal,
/// bearer check, rate bucket), which runs the route with the signed-in principal. Errors never carry internal detail.
/// </summary>
public static class SearchEndpoints
{
    private const int _maxQueryLength = 200;

    /// <summary>
    /// Maps <c>GET /search</c> behind the host's guard. Services are looked up per request, so a missing one answers 503.
    /// </summary>
    public static IEndpointRouteBuilder MapBazaarSearchRoutes(
        this IEndpointRouteBuilder routes,
        Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>> guard)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(guard);
        routes.MapGet("/search", Route(guard, SearchAsync));
        return routes;
    }

    // A RequestDelegate keeps the route free of reflection (the project is AOT compatible).
    private static RequestDelegate Route(
        Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>> guard,
        Func<HttpContext, PrincipalRef, Task<IResult>> run) =>
        async http => await (await guard(http, run).ConfigureAwait(false)).ExecuteAsync(http).ConfigureAwait(false);

    private static async Task<IResult> SearchAsync(HttpContext http, PrincipalRef principal)
    {
        var services = http.RequestServices;
        var options = services.GetRequiredService<IOptions<SearchHttpOptions>>().Value;
        var query = http.Request.Query["q"].ToString();
        // Postgres text cannot hold a NUL character, so a query with one is refused here rather than failing in the database.
        if (!Guid.TryParse(http.Request.Query["gc"].ToString(), out var gcId) || query.Length is 0 or > _maxQueryLength || query.Contains('\0'))
            return Error(StatusCodes.Status400BadRequest, "bad_request");
        var limit = int.TryParse(http.Request.Query["limit"].ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var asked)
            ? Math.Clamp(asked, 1, options.SearchMaxResults)
            : Math.Min(20, options.SearchMaxResults);

        var access = services.GetService<IGcReadAccess>();
        var search = services.GetService<ISearchService>();
        if (access is null || search is null || !search.Available) return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");

        // A GC the caller cannot read looks exactly like one that does not exist.
        var grant = await access.GetGrantAsync(gcId, ToViewer(principal), http.RequestAborted);
        if (!grant.Allowed) return Error(StatusCodes.Status404NotFound, "not_found");

        // Documents are indexed with scope "gc:<gc id>" and the entry seq as id. Over-fetch, then drop what is past the viewer's left_seq.
        var hits = await search.QueryAsync(new SearchQuery(GcSearchScope(gcId), query, options.SearchMaxResults * 4), http.RequestAborted);
        var results = new List<object>();
        foreach (var hit in hits)
        {
            if (!long.TryParse(hit.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var seq)) continue;
            if (!grant.Covers(seq)) continue;
            results.Add(new { gc = gcId, seq, score = hit.Score });
            if (results.Count == limit) break;
        }

        return Results.Json(new { results });
    }

    /// <summary>The search scope under which a GC's documents are indexed.</summary>
    private static string GcSearchScope(Guid gcId) => "gc:" + gcId.ToString("D");

    private static GcPrincipal ToViewer(PrincipalRef principal) => new(
        principal.Id,
        principal.Kind switch
        {
            "owner" => PrincipalKind.Owner,
            "agent" => PrincipalKind.Agent,
            _ => PrincipalKind.Human,
        },
        string.Empty);

    private static IResult Error(int status, string code) => Results.Json(new { error = code }, statusCode: status);
}
