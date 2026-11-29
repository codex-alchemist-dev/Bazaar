using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.RepoMap.Roslyn;

/// <summary>Registers the Roslyn C# extractor for the repo map.</summary>
public static class RepoMapRoslynServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="RoslynCSharpSymbolExtractor"/> as an <see cref="ISymbolExtractor"/>. Call it after <c>AddBazaarRepoMap</c>.
    /// TryAdd, so a host registration made first wins.
    /// </summary>
    public static IServiceCollection AddBazaarRepoMapRoslyn(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<ISymbolExtractor, RoslynCSharpSymbolExtractor>();
        return services;
    }
}
