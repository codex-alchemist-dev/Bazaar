using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Degradation;

/// <summary>
/// The one way a module uses a service another module owns (docs/design/BAZAAR-COMPONENTS.md section 4.3). A module never calls
/// <c>GetRequiredService</c> for a type another module owns unless it declares that module in <c>DependsOn</c>. Otherwise it
/// declares the need, builds the part only when every service is there, and falls back to an "unavailable" stand-in when not.
/// Soft edges set no start order, so the check runs when the service is first resolved, not when it is registered.
/// </summary>
public static class DegradationExtensions
{
    /// <summary>Declares what a part needs, so health can say whether it is available. Changes no behaviour.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="module">The id of the owning module.</param>
    /// <param name="part">The part's name.</param>
    /// <param name="needs">The service types the part resolves from other modules.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection AddDegradationNeed(this IServiceCollection services, string module, string part, params Type[] needs)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(module);
        ArgumentException.ThrowIfNullOrWhiteSpace(part);
        ArgumentNullException.ThrowIfNull(needs);
        services.AddSingleton(new DegradationNeed(module, part, needs));
        return services;
    }

    /// <summary>
    /// Registers <typeparamref name="TService"/> built by <paramref name="create"/> when every type in <paramref name="needs"/> is
    /// registered, and the stand-in from <paramref name="unavailable"/> when not. The need is declared for health as well.
    /// </summary>
    /// <typeparam name="TService">The service the module offers.</typeparam>
    /// <param name="services">The service collection.</param>
    /// <param name="module">The id of the owning module.</param>
    /// <param name="part">The part's name.</param>
    /// <param name="needs">The service types <paramref name="create"/> resolves from other modules.</param>
    /// <param name="create">Builds the real service. May use <c>GetRequiredService</c> for the types in <paramref name="needs"/>.</param>
    /// <param name="unavailable">Builds the stand-in. It should answer "unavailable" or an empty result, and throw <see cref="PartUnavailableException"/> for anything else.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection TryAddSingletonOrUnavailable<TService>(
        this IServiceCollection services,
        string module,
        string part,
        Type[] needs,
        Func<IServiceProvider, TService> create,
        Func<DegradedPart, TService> unavailable)
        where TService : class
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(create);
        ArgumentNullException.ThrowIfNull(unavailable);
        services.AddDegradationNeed(module, part, needs);
        services.TryAddSingleton(sp => sp.Missing(module, part, needs) is { } degraded ? unavailable(degraded) : create(sp));
        return services;
    }

    /// <summary>
    /// Like <see cref="TryAddSingletonOrUnavailable{TService}"/>, but the service resolves to <c>null</c> when a need is missing, so
    /// <c>GetService&lt;TService&gt;()</c> is null and the caller shows the part as unavailable. Use it where every consumer already
    /// treats the service as optional.
    /// </summary>
    /// <typeparam name="TService">The service the module offers.</typeparam>
    /// <param name="services">The service collection.</param>
    /// <param name="module">The id of the owning module.</param>
    /// <param name="part">The part's name.</param>
    /// <param name="needs">The service types <paramref name="create"/> resolves from other modules.</param>
    /// <param name="create">Builds the real service.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection TryAddSingletonOrNull<TService>(
        this IServiceCollection services,
        string module,
        string part,
        Type[] needs,
        Func<IServiceProvider, TService> create)
        where TService : class
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(create);
        services.AddDegradationNeed(module, part, needs);
        services.TryAddSingleton<TService>(sp => sp.Missing(module, part, needs) is null ? create(sp) : null!);
        return services;
    }

    /// <summary>
    /// Registers a hosted service that is built by <paramref name="create"/> when every type in <paramref name="needs"/> is registered
    /// and is an idle no-op when not, so a missing module never stops the host from starting. The need is declared for health.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="module">The id of the owning module.</param>
    /// <param name="part">The part's name.</param>
    /// <param name="needs">The service types <paramref name="create"/> resolves from other modules.</param>
    /// <param name="create">Builds the real hosted service.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection AddHostedServiceOrIdle(
        this IServiceCollection services,
        string module,
        string part,
        Type[] needs,
        Func<IServiceProvider, IHostedService> create)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(create);
        services.AddDegradationNeed(module, part, needs);
        services.AddSingleton<IHostedService>(sp => sp.Missing(module, part, needs) is null ? create(sp) : IdleHostedService.Instance);
        return services;
    }

    /// <summary>
    /// Resolves an optional service from another module. A missing service is reported as a degraded part and the result is null.
    /// Use it in place of <c>GetRequiredService</c> for a type another module owns.
    /// </summary>
    /// <typeparam name="T">The service type.</typeparam>
    /// <param name="provider">The service provider.</param>
    /// <param name="module">The id of the owning module.</param>
    /// <param name="part">The part that wanted the service.</param>
    /// <returns>The service, or null when it is not registered.</returns>
    public static T? GetOptional<T>(this IServiceProvider provider, string module, string part)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(provider);
        var service = provider.GetService(typeof(T)) as T;
        if (service is null)
        {
            provider.Report(module, part, [typeof(T).Name]);
        }

        return service;
    }

    /// <summary>The degraded part when any type in <paramref name="needs"/> has no registration, otherwise null. A found gap is reported.</summary>
    /// <param name="provider">The service provider.</param>
    /// <param name="module">The id of the owning module.</param>
    /// <param name="part">The part's name.</param>
    /// <param name="needs">The service types to look for.</param>
    /// <returns>The degraded part, or null when nothing is missing.</returns>
    public static DegradedPart? Missing(this IServiceProvider provider, string module, string part, IReadOnlyList<Type> needs)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(needs);
        var isService = provider.GetService<IServiceProviderIsService>();
        var missing = needs
            .Where(t => isService is null ? provider.GetService(t) is null : !isService.IsService(t))
            .Select(t => t.Name)
            .ToArray();
        if (missing.Length == 0)
        {
            return null;
        }

        provider.Report(module, part, missing);
        return new DegradedPart(module, part, missing);
    }

    private static void Report(this IServiceProvider provider, string module, string part, IReadOnlyList<string> missing) =>
        provider.GetService<IDegradedParts>()?.Report(module, part, missing);
}

/// <summary>A hosted service that does nothing. It stands in for one whose services are missing.</summary>
internal sealed class IdleHostedService : IHostedService
{
    internal static IdleHostedService Instance { get; } = new();

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
