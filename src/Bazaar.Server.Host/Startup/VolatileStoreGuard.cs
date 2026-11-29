using Bazaar.Contracts.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Host.Startup;

/// <summary>
/// Refuses to start when a store that keeps data in process memory only (<see cref="IVolatileStore"/>) is the registered
/// implementation of a service, unless the host runs in Development or <c>Bazaar:Host:AllowVolatileStores</c> is true.
/// A host that forgot a feature's Postgres registration would otherwise run and lose that data on restart.
/// </summary>
public sealed class VolatileStoreGuard(
    IReadOnlyList<ServiceDescriptor> descriptors,
    IConfiguration configuration,
    IHostEnvironment? environment = null,
    ILogger<VolatileStoreGuard>? logger = null) : IHostedService
{
    public const string AllowKey = "Bazaar:Host:AllowVolatileStores";

    /// <summary>The service types whose final registration is an in-memory store. Factory registrations are not inspected.</summary>
    public static IReadOnlyList<string> Find(IEnumerable<ServiceDescriptor> descriptors)
    {
        ArgumentNullException.ThrowIfNull(descriptors);
        return [.. descriptors
            .GroupBy(d => d.ServiceType)
            .Select(g => g.Last())
            .Where(d => (d.ImplementationType ?? d.ImplementationInstance?.GetType()) is { } t && typeof(IVolatileStore).IsAssignableFrom(t))
            .Select(d => $"{d.ServiceType.FullName} -> {(d.ImplementationType ?? d.ImplementationInstance!.GetType()).FullName}")
            .Order(StringComparer.Ordinal)];
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        var volatileStores = Find(descriptors);
        if (volatileStores.Count == 0)
        {
            return Task.CompletedTask;
        }

        var allowed = environment?.IsDevelopment() == true || configuration.GetValue<bool>(AllowKey);
        if (!allowed)
        {
            throw new InvalidOperationException(
                "These services run on in-memory stores, so their data would be lost on restart: "
                + string.Join("; ", volatileStores)
                + $". Register the feature's Postgres provider (its Add...Postgres extension), or set {AllowKey}=true for a throwaway instance.");
        }

        logger?.LogWarning("Running with in-memory stores (Development or {Key}): {Stores}", AllowKey, string.Join("; ", volatileStores));
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Registration of <see cref="VolatileStoreGuard"/>.</summary>
public static class VolatileStoreGuardExtensions
{
    /// <summary>Snapshots the registrations made so far and checks them at host start. Call last, after every module registered.</summary>
    public static IServiceCollection AddVolatileStoreGuard(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var snapshot = services.ToList();
        services.AddSingleton<IHostedService>(sp => new VolatileStoreGuard(
            snapshot,
            sp.GetRequiredService<IConfiguration>(),
            sp.GetService<IHostEnvironment>(),
            sp.GetService<ILogger<VolatileStoreGuard>>()));
        return services;
    }
}
