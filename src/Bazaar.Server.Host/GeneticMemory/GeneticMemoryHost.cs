using Bazaar.Server.GeneticMemory;
using Bazaar.Server.GeneticMemory.Abstractions;
using Bazaar.Server.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Host.GeneticMemory;

/// <summary>
/// Host glue for Genetic Memory Transfer (docs/design/25-company-systems-knowledge.md, PROPOSED review routes): binds the module's reviewer
/// resolver and session context, and runs the host's HTTP authentication (transport, bearer, expiry, rate limit) in front of the review
/// routes. The resolver and context types live in Bazaar.Server.GeneticMemory; only the kernel's authentication filter is host-side.
/// </summary>
public static class GeneticMemoryHost
{
    /// <summary>Registers the module's owner-only reviewer resolver and session lookup. Both use TryAdd, so a host can replace them.</summary>
    public static IServiceCollection AddBazaarGeneticMemoryHost(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IGmtReviewerResolver, OwnerOnlyReviewerResolver>();
        services.TryAddSingleton<IGmtChildContext, SessionChildContext>();
        return services;
    }

    /// <summary>Maps the review routes. Each runs the HTTP surface's authentication (transport, bearer, expiry, rate limit) first.</summary>
    public static IEndpointRouteBuilder MapBazaarGeneticMemoryHost(this IEndpointRouteBuilder routes) =>
        routes.MapBazaarGeneticMemory(route => route.AddEndpointFilter(async (context, next) =>
        {
            var (principal, failure) = await HttpSurfaceEndpoints.AuthenticateAsync(context.HttpContext);
            if (failure is not null)
            {
                return failure;
            }

            context.HttpContext.Items[GmtReviewerPrincipal.ItemKey] = principal;
            return await next(context);
        }));
}
