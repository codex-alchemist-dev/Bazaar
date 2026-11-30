using Bazaar.Resilience;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;

namespace Bazaar.Resilience;

/// <summary>
/// Wraps every client registered through <c>AddBazaarHttpClient</c> with the guard chain. It is the outermost additional handler, so
/// the total deadline covers retries made by any handler inside it.
/// </summary>
internal sealed class ResilienceHandlerFilter : IHttpMessageHandlerBuilderFilter
{
    private readonly HashSet<string> _declared;
    private readonly ResilienceRegistry _registry;
    private readonly IOptionsMonitor<HttpResilienceProfile> _options;

    public ResilienceHandlerFilter(
        IEnumerable<HttpResilienceClientDeclaration> declarations, ResilienceRegistry registry, IOptionsMonitor<HttpResilienceProfile> options)
    {
        _declared = declarations.Select(d => d.Name).ToHashSet(StringComparer.Ordinal);
        _registry = registry;
        _options = options;
    }

    public Action<HttpMessageHandlerBuilder> Configure(Action<HttpMessageHandlerBuilder> next) =>
        builder =>
        {
            next(builder);
            if (builder.Name is { } name && _declared.Contains(name))
            {
                builder.AdditionalHandlers.Insert(0, new ResilientHandler(name, () => _options.Get(name), _registry));
            }
        };
}
