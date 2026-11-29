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
    ILogger<VolatileStoreGuard>? logger = null,
    IServiceProvider? services = null) : IHostedService
{
    public const string AllowKey = "Bazaar:Host:AllowVolatileStores";

    /// <summary>
    /// The service types whose active registration is an in-memory store. A service counts as a candidate when any registration of it
    /// (keyed or not) is an <see cref="IVolatileStore"/>; the default registration is then checked by its type, or, for a factory,
    /// by resolving it through <paramref name="resolve"/>.
    /// </summary>
    public static IReadOnlyList<string> Find(IEnumerable<ServiceDescriptor> descriptors, Func<Type, object?>? resolve = null)
    {
        ArgumentNullException.ThrowIfNull(descriptors);
        var all = descriptors.ToList();
        var found = new List<string>();
        foreach (var group in all.GroupBy(d => d.ServiceType))
        {
            if (!group.Any(d => IsVolatile(ImplementationTypeOf(d))))
            {
                continue;
            }

            var active = group.LastOrDefault(d => !d.IsKeyedService);
            if (active is null)
            {
                continue;
            }

            var type = ImplementationTypeOf(active);
            if (type is not null)
            {
                if (IsVolatile(type))
                {
                    found.Add($"{group.Key.FullName} -> {type.FullName}");
                }
            }
            else if (resolve?.Invoke(group.Key) is IVolatileStore instance)
            {
                found.Add($"{group.Key.FullName} -> {instance.GetType().FullName}");
            }
        }

        return [.. found.Order(StringComparer.Ordinal)];
    }

    private static bool IsVolatile(Type? type) => type is not null && typeof(IVolatileStore).IsAssignableFrom(type);

    private static Type? ImplementationTypeOf(ServiceDescriptor d) =>
        d.IsKeyedService
            ? d.KeyedImplementationType ?? d.KeyedImplementationInstance?.GetType()
            : d.ImplementationType ?? d.ImplementationInstance?.GetType();

    private static readonly Action<ILogger, string, string, Exception?> _runningVolatile = LoggerMessage.Define<string, string>(
        LogLevel.Warning, new EventId(1, "VolatileStores"), "Running with in-memory stores (Development or {Key}): {Stores}");

    public Task StartAsync(CancellationToken cancellationToken)
    {
        var volatileStores = Find(descriptors, services is null ? null : services.GetService);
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

        if (logger is not null)
        {
            _runningVolatile(logger, AllowKey, string.Join("; ", volatileStores), null);
        }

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
            sp.GetService<ILogger<VolatileStoreGuard>>(),
            sp));
        return services;
    }
}
