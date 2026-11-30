using Bazaar.Server.Engines.Abstractions;
using Bazaar.Server.Godot.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Godot;

public static class GodotServiceCollectionExtensions
{
    /// <summary>
    /// The DI key of this engine's <see cref="IProcessRunner"/>. Keyed per engine so the Godot and Luau runners never share one slot.
    /// The host may register its own runner under this key before the component runs.
    /// </summary>
    public const string ProcessRunnerKey = "godot";

    /// <summary>
    /// Registers <see cref="GodotAdapterOptions"/> and the <see cref="IGodotAdapter"/> as singletons. A process-backed
    /// <see cref="IProcessRunner"/> is added under <see cref="ProcessRunnerKey"/> only when the host has not registered one there. Pass options to override the
    /// binary path, variant, pin or timeout; otherwise the defaults apply.
    /// </summary>
    public static IServiceCollection AddBazaarGodot(this IServiceCollection services, GodotAdapterOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        GodotAdapterOptions adapterOptions = options ?? new GodotAdapterOptions();
        services.AddSingleton(adapterOptions);
        services.TryAddKeyedSingleton<IProcessRunner>(ProcessRunnerKey, (_, _) => new SystemGodotProcessRunner(adapterOptions.MaxOutputCharacters));
        services.AddSingleton<IGodotAdapter>(sp => new GodotAdapter(adapterOptions, sp.GetRequiredKeyedService<IProcessRunner>(ProcessRunnerKey)));
        return services;
    }
}
