using Bazaar.Server.Engines.Abstractions;
using Bazaar.Server.Godot.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Godot;

public static class GodotServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="GodotAdapterOptions"/> and the <see cref="IGodotAdapter"/> as singletons. The adapter uses the host's
    /// <see cref="IProcessRunner"/> when one is registered, and otherwise its own process runner. The runner is not registered
    /// as a service, so other engine modules composed beside this one (the Luau checks) never share it. Pass options to override the
    /// binary path, variant, pin or timeout; otherwise the defaults apply.
    /// </summary>
    public static IServiceCollection AddBazaarGodot(this IServiceCollection services, GodotAdapterOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        GodotAdapterOptions adapterOptions = options ?? new GodotAdapterOptions();
        services.AddSingleton(adapterOptions);
        services.AddSingleton<IGodotAdapter>(sp => new GodotAdapter(
            adapterOptions,
            sp.GetService<IProcessRunner>() ?? new SystemGodotProcessRunner(adapterOptions.MaxOutputCharacters)));
        return services;
    }
}
