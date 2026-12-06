using System.Globalization;
using Bazaar.Server.Vault.Search;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Vault.Http;

/// <summary>
/// The Vault's HTTP routes (doc 02 WP10, doc 18 "Search"): <c>GET /vault/search?vault=&amp;q=&amp;project=&amp;type=&amp;limit=</c> and
/// <c>GET /vault/doc?vault=&amp;doc=&amp;ordinal=</c>. The host passes its own guard (bearer, rate bucket), so this module never
/// references the server. Access is decided by the Vault's caller factory; a document the caller cannot read answers 404.
/// </summary>
public static class VaultEndpoints
{
    private const int _maxQueryLength = 200;

    /// <summary>
    /// Maps both routes behind the host's guard (<c>HttpCallerGuard.Guarded</c>: plaintext refusal, bearer check, rate
    /// bucket), which runs the route with the signed-in principal. Services are looked up per request, so a missing one answers 503.
    /// </summary>
    public static IEndpointRouteBuilder MapBazaarVaultRoutes(
        this IEndpointRouteBuilder routes,
        Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>> guard)
    {
        ArgumentNullException.ThrowIfNull(guard);
        routes.MapGet("/vault/search", Route(guard, SearchVaultAsync));
        routes.MapGet("/vault/doc", Route(guard, ReadVaultDocAsync));
        return routes;
    }

    /// <summary>
    /// The Vault the request names, or this instance's own Vault (<c>Memory:Vault:VaultId</c>) when it names none or the empty id (doc 18:
    /// the search route takes no vault). Clients have no other way to learn the id, so an unset one is the normal case for them.
    /// </summary>
    private static bool TryVaultId(HttpContext http, out Guid vaultId)
    {
        var asked = http.Request.Query["vault"].ToString();
        if (asked.Length > 0 && Guid.TryParse(asked, out vaultId) && vaultId != Guid.Empty) return true;
        if (asked.Length > 0 && !Guid.TryParse(asked, out _))
        {
            vaultId = Guid.Empty;
            return false;
        }

        var configured = http.RequestServices.GetService<Microsoft.Extensions.Configuration.IConfiguration>()?["Memory:Vault:VaultId"];
        return Guid.TryParse(configured, out vaultId) && vaultId != Guid.Empty;
    }

    // A RequestDelegate maps each route to the guard and the run without a lambda per route in the host.
    private static RequestDelegate Route(
        Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>> guard,
        Func<HttpContext, PrincipalRef, Task<IResult>> run) =>
        async http => await (await guard(http, run).ConfigureAwait(false)).ExecuteAsync(http).ConfigureAwait(false);

    /// <summary>
    /// Returns one card per matching document. Access is decided in SQL before ranking (doc 18, "Access"): the owner reads
    /// everything, an agent reads <c>company/</c>, <c>shared/</c>, its own area and private memory, and the project areas of its
    /// projects, and anyone else reads nothing.
    /// </summary>
    private static async Task<IResult> SearchVaultAsync(HttpContext http, PrincipalRef principal)
    {
        var services = http.RequestServices;
        var options = services.GetRequiredService<VaultHttpOptions>();
        var q = http.Request.Query;
        if (!TryVaultId(http, out var vaultId)) return Error(StatusCodes.Status400BadRequest, "bad_request");
        var text = q["q"].ToString();
        var project = q["project"].ToString();
        var type = q["type"].ToString();
        // Postgres text cannot hold a NUL character, so a parameter with one is refused here rather than failing in the database.
        if (text.Length is 0 or > _maxQueryLength || project.Length > _maxQueryLength || type.Length > _maxQueryLength
            || text.Contains('\0') || project.Contains('\0') || type.Contains('\0'))
            return Error(StatusCodes.Status400BadRequest, "bad_request");
        var limit = int.TryParse(q["limit"].ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var asked)
            ? Math.Clamp(asked, 1, options.SearchMaxResults)
            : Math.Min(10, options.SearchMaxResults);

        var search = services.GetService<IVaultSearchService>();
        if (search is null) return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");

        var caller = VaultCallerFor(principal, services);
        var result = await search.SearchAsync(
            new VaultSearchQuery(
                vaultId,
                text,
                caller,
                project.Length == 0 ? null : project,
                type.Length == 0 ? null : type,
                limit),
            http.RequestAborted);

        var cards = result.Cards.Select(c => new
        {
            doc_id = c.DocId,
            ordinal = c.Ordinal,
            path = c.Path,
            title = c.Title,
            type = c.Type,
            project = c.Project,
            heading_path = c.HeadingPath,
            basis = c.Basis.ToString(),
            score = c.Score,
            gist = c.Gist,
            approx_tokens = c.ApproxTokens,
        });
        return Results.Json(new { cards, lexical_only = result.LexicalOnly, indexed_commit = result.IndexedCommit });
    }

    /// <summary>
    /// Returns one block's body. The same access rule as search applies, so a document the caller cannot read answers 404, like
    /// one that does not exist.
    /// </summary>
    private static async Task<IResult> ReadVaultDocAsync(HttpContext http, PrincipalRef principal)
    {
        var q = http.Request.Query;
        if (!TryVaultId(http, out var vaultId)
            || !Guid.TryParse(q["doc"].ToString(), out var docId)
            || !int.TryParse(q["ordinal"].ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var ordinal))
            return Error(StatusCodes.Status400BadRequest, "bad_request");

        var services = http.RequestServices;
        var search = services.GetService<IVaultSearchService>();
        if (search is null) return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");

        var body = await search.FetchBodyAsync(vaultId, docId, ordinal, VaultCallerFor(principal, services), http.RequestAborted);
        if (body is null) return Error(StatusCodes.Status404NotFound, "not_found");
        return Results.Json(new { body });
    }

    /// <summary>
    /// Owner reads everything; an agent gets the caller the Vault's <see cref="IVaultCallerFactory"/> builds for it. With no
    /// factory an agent carries no projects and reads only what the Vault grants without them. Anyone else reads nothing.
    /// </summary>
    private static VaultCaller VaultCallerFor(PrincipalRef principal, IServiceProvider services) => principal.Kind switch
    {
        "owner" => VaultCaller.Owner,
        "agent" => services.GetService<IVaultCallerFactory>()?.ForAgent(principal.Id)
            ?? new VaultCaller(IsOwner: false, AgentOwner: null),
        _ => new VaultCaller(IsOwner: false, AgentOwner: null),
    };

    private static IResult Error(int status, string code) => Results.Json(new { error = code }, statusCode: status);
}
