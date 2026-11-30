using Bazaar.Server.GeneticMemory.Abstractions;
using Bazaar.Server.Http.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.GeneticMemory;

/// <summary>
/// Wiring of Genetic Memory Transfer's review routes (docs/design/25-company-systems-knowledge.md, PROPOSED review routes): binds the module's
/// reviewer resolver and session context, and runs the HTTP surface's caller authentication (<see cref="IHttpCallerAuthenticator"/>:
/// transport, bearer, expiry, rate limit) in front of the review routes. Without an authenticator every review route answers 503.
/// </summary>
public static class GeneticMemoryReviewExtensions
{
    /// <summary>Registers the module's owner-only reviewer resolver and session lookup. Both use TryAdd, so a host can replace them.</summary>
    public static IServiceCollection AddBazaarGeneticMemoryReview(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IGmtReviewerResolver, OwnerOnlyReviewerResolver>();
        services.TryAddSingleton<IGmtChildContext, SessionChildContext>();
        return services;
    }

    /// <summary>Maps the review routes. Each runs the HTTP surface's authentication (transport, bearer, expiry, rate limit) first.</summary>
    public static IEndpointRouteBuilder MapBazaarGeneticMemoryReview(this IEndpointRouteBuilder routes) =>
        routes.MapBazaarGeneticMemory(route => route.AddEndpointFilter(async (context, next) =>
        {
            var (principal, failure) = await HttpCallerGuard.AuthenticateAsync(context.HttpContext);
            if (failure is not null)
            {
                return failure;
            }

            context.HttpContext.Items[GmtReviewerPrincipal.ItemKey] = principal;
            return await next(context);
        }));
}
